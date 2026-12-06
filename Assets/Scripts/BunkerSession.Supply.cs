using System;
using System.Collections.Generic;
using Bunker.Economy;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

public partial class BunkerSession
{
    internal struct SupplySnapshot : INetworkSerializeByMemcpy
    {
        public int Week;
        public int AvailableMask;
        public int Votes;
        public int Eligible;
        public double Deadline;
        public FixedString128Bytes Food;
        public FixedString128Bytes Water;
        public FixedString128Bytes Rest;
        public bool IsOpen => Week > 0;

        public bool IsAvailable(int choice) => (AvailableMask & (1 << choice)) != 0;

        public string Description(int choice) => (BunkerSupplyAction)choice switch
        {
            BunkerSupplyAction.OpenFoodReserve => Food.ToString(),
            BunkerSupplyAction.OpenWaterReserve => Water.ToString(),
            BunkerSupplyAction.Rest => Rest.ToString(),
            _ => "Текущие запасы сохранятся до недельного расхода."
        };
    }

    private readonly NetworkVariable<SupplySnapshot> supplySnapshot = new(default,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly Dictionary<int, double> supplyBotTimes = new();
    private BunkerSupplyBallot supplyBallot;
    private BunkerSupplyBonuses supplyBonuses;
    private int supplyWeek;
    private int supplyBotChoice;
    private string supplyOutcome;

    private int localSupplyWeek;
    private bool localSupplyEligible;
    private int localSupplyChoice = -1;
    private bool localSupplyPending;

    internal SupplySnapshot CurrentSupply => IsSpawned && IsClient ? supplySnapshot.Value : default;
    internal event Action SupplyChanged;
    internal bool IsLocalSupplyEligible(int week) => localSupplyWeek == week && localSupplyEligible;
    internal int LocalSupplyChoice(int week) => localSupplyWeek == week ? localSupplyChoice : -1;
    internal bool LocalSupplyPending => localSupplyPending;

    private void SpawnSupply()
    {
        if (IsServer)
            supplySnapshot.Value = default;
        supplySnapshot.OnValueChanged += OnSupplyChanged;
    }

    private void DespawnSupply()
    {
        supplySnapshot.OnValueChanged -= OnSupplyChanged;
        localSupplyWeek = 0;
        localSupplyEligible = false;
        localSupplyChoice = -1;
        localSupplyPending = false;
        supplyWeek = 0;
        supplyBallot = null;
        supplyOutcome = null;
        supplyBotTimes.Clear();
    }

    private bool TryFinishWeeklySupply(LobbyParticipantRegistry.ParticipantRecord[] records,
        List<(int Id, int Hp)> survivors, out string summary)
    {
        summary = "";
        if (RoundHasEvent || survivors.Count == 0)
            return true;

        if (supplyWeek != CurrentWeek)
            OpenSupply(records, survivors);

        if (supplyBallot != null)
        {
            double now = GameTime;
            if (!supplyBallot.HasClosed(now))
                SubmitDueSupplyBots(records, now);
            if (!supplyBallot.HasClosed(now))
                return false;

            var action = supplyBallot.Winner();
            var before = economyModel.Current;
            if (economyModel.TryApplySupply(action, true, supplyBonuses, out string reason))
            {
                supplyOutcome = action == BunkerSupplyAction.None
                    ? "Обеспечение · ничего не делать.\n"
                    : $"Обеспечение · {SupplyTitle(action)}. {DescribeSupplyEffect(before, economyModel.Current)}.\n";
            }
            else
            {
                supplyOutcome = $"Обеспечение · {reason}\n";
            }

            supplyBallot = null;
            supplyBotTimes.Clear();
            supplySnapshot.Value = default;
        }

        summary = supplyOutcome;
        return true;
    }

    private void OpenSupply(LobbyParticipantRegistry.ParticipantRecord[] records, List<(int Id, int Hp)> survivors)
    {
        supplyWeek = CurrentWeek;
        supplyOutcome = "Обеспечение · доступных действий нет.\n";
        supplyBonuses = BunkerSupplyBonuses.None;
        if (!GetComponent<ServerInventoryController>().TryGetServerModel(out var inventory))
            return;

        var dealer = GetComponent<ServerCardDealer>();
        var eligible = new List<int>(survivors.Count);
        foreach (var survivor in survivors)
        {
            eligible.Add(survivor.Id);
            supplyBonuses |= dealer.GetSupplyBonuses(survivor.Id, inventory, economyConfig);
        }

        var before = economyModel.Current;
        var snapshot = new SupplySnapshot
        {
            Week = supplyWeek,
            AvailableMask = 1,
            Eligible = survivors.Count,
            Deadline = PlayerTimersEnabled ? GameTime + economyConfig.SupplyVoteSeconds : double.PositiveInfinity
        };
        int chosen = 0;
        var best = ScoreSupply(before, survivors.Count, false);
        for (int i = 1; i < BunkerSupplyBallot.OptionCount; i++)
        {
            var action = (BunkerSupplyAction)i;
            bool allowed = economyModel.TryPreviewSupply(action, true, supplyBonuses, out var after, out string reason);
            string description = allowed ? DescribeSupplyEffect(before, after) : reason;
            switch (action)
            {
                case BunkerSupplyAction.OpenFoodReserve: snapshot.Food = new FixedString128Bytes(description); break;
                case BunkerSupplyAction.OpenWaterReserve: snapshot.Water = new FixedString128Bytes(description); break;
                case BunkerSupplyAction.Rest: snapshot.Rest = new FixedString128Bytes(description); break;
            }
            if (!allowed)
                continue;

            snapshot.AvailableMask |= 1 << i;
            var score = ScoreSupply(after, survivors.Count, action != BunkerSupplyAction.Rest);
            if (score.CompareTo(best) < 0)
            {
                chosen = i;
                best = score;
            }
        }

        if (snapshot.AvailableMask == 1)
            return;

        supplyBotChoice = chosen;
        supplyBallot = new BunkerSupplyBallot(supplyWeek, eligible, snapshot.AvailableMask, snapshot.Deadline);
        supplySnapshot.Value = snapshot;
        foreach (var record in records)
        {
            if (record.OwnerClientId is ulong owner && NetworkManager.ConnectedClients.ContainsKey(owner))
                SendSupplyReceipt(owner, record.ParticipantId);
        }
    }

    private (int Damage, long Deficit, long NextDeficit, int ReservesUsed, int MoraleOrder) ScoreSupply(
        BunkerCondition after, int survivors, bool usedReserve)
    {
        var current = economyModel.PreviewConsumption(after, survivors);
        var next = CurrentWeek < TotalWeeks ? economyModel.PreviewConsumption(current.After, survivors) : default;
        return (current.DamagePerSurvivor, current.FoodDeficit + 2L * current.WaterDeficit,
            next.FoodDeficit + 2L * next.WaterDeficit, usedReserve ? 1 : 0, -current.After.Morale);
    }

    private void SubmitDueSupplyBots(LobbyParticipantRegistry.ParticipantRecord[] records, double now)
    {
        int previous = supplyBallot.VoteCount;
        foreach (var record in records)
        {
            int id = record.ParticipantId;
            if (record.Kind != LobbyParticipantRegistry.ParticipantKind.Bot ||
                !supplyBallot.IsEligible(id) || supplyBallot.ChoiceFor(id) >= 0)
                continue;

            if (!supplyBotTimes.TryGetValue(id, out double due))
                supplyBotTimes.Add(id, now + UnityEngine.Random.Range(1f, 5f));
            else if (now >= due)
                supplyBallot.TryVote(id, supplyBotChoice, now);
        }
        if (supplyBallot.VoteCount != previous)
            PublishSupplyVotes();
    }

    internal void RequestSupplyVote(int week, int choice)
    {
        if (!IsClient || IsPaused || localSupplyPending || !IsLocalSupplyEligible(week) ||
            LocalSupplyChoice(week) >= 0 || !CurrentSupply.IsOpen || CurrentSupply.Week != week)
            return;

        localSupplyPending = true;
        SupplyChanged?.Invoke();
        SubmitSupplyVoteRpc(week, choice);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SubmitSupplyVoteRpc(int week, int choice, RpcParams rpc = default)
    {
        ulong sender = rpc.Receive.SenderClientId;
        if (!IsServer || supplyBallot == null || supplyBallot.Week != week || week != CurrentWeek ||
            !NetworkManager.ConnectedClients.ContainsKey(sender) ||
            !GetComponent<LobbyParticipantRegistry>().TryGetServerSnapshot(out var records))
            return;

        foreach (var record in records)
        {
            if (record.Kind != LobbyParticipantRegistry.ParticipantKind.Human ||
                !record.IsConnected || record.OwnerClientId != sender)
                continue;

            if (!IsPaused && supplyBallot.TryVote(record.ParticipantId, choice, GameTime))
                PublishSupplyVotes();
            SendSupplyReceipt(sender, record.ParticipantId);
            return;
        }
    }

    internal void ServerRestoreSupply(ulong client, int participant)
    {
        if (IsServer && supplyBallot != null)
            SendSupplyReceipt(client, participant);
    }

    private void SendSupplyReceipt(ulong owner, int participant)
    {
        SupplyReceiptRpc(supplyBallot.Week, supplyBallot.IsEligible(participant), supplyBallot.ChoiceFor(participant),
            RpcTarget.Single(owner, RpcTargetUse.Temp));
    }

    [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
    private void SupplyReceiptRpc(int week, bool eligible, int choice, RpcParams rpc = default)
    {
        if (!IsClient || rpc.Receive.SenderClientId != Unity.Netcode.NetworkManager.ServerClientId || week < localSupplyWeek)
            return;

        localSupplyWeek = week;
        localSupplyEligible = eligible;
        localSupplyChoice = choice;
        localSupplyPending = false;
        SupplyChanged?.Invoke();
    }

    private void PublishSupplyVotes()
    {
        var state = supplySnapshot.Value;
        state.Votes = supplyBallot.VoteCount;
        supplySnapshot.Value = state;
    }

    private void OnSupplyChanged(SupplySnapshot previous, SupplySnapshot next)
    {
        if (!next.IsOpen)
            localSupplyPending = false;
        SupplyChanged?.Invoke();
    }

    internal static string SupplyTitle(BunkerSupplyAction action) => action switch
    {
        BunkerSupplyAction.OpenFoodReserve => "Открыть резерв еды",
        BunkerSupplyAction.OpenWaterReserve => "Открыть резерв воды",
        BunkerSupplyAction.Rest => "Организовать отдых",
        _ => "Ничего не делать"
    };

    private static string DescribeSupplyEffect(BunkerCondition before, BunkerCondition after)
    {
        const string signed = "+0;−0;0";
        int food = after.Food - before.Food;
        int water = after.Water - before.Water;
        int morale = after.Morale - before.Morale;
        if (food != 0)
            return $"Еда {food.ToString(signed)} · мораль {morale.ToString(signed)}";
        if (water != 0)
            return $"Вода {water.ToString(signed)} · мораль {morale.ToString(signed)}";
        return $"Мораль {morale.ToString(signed)}";
    }
}
