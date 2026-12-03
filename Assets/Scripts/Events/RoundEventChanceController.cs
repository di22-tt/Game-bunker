// R1-05C r4 — суммирующий расчёт шансов по fields варианта
using System;
using System.Collections.Generic;
using UnityEngine;

[Serializable]
public class RoundOptionChanceView
{
    public string optionId;
    public bool available;
    public int chance;
    public string reason;
}

[Serializable]
public class RoundChanceViewPayload
{
    public RoundOptionChanceView[] options;
}

public class RoundEventChanceController : MonoBehaviour
{
    private RoundOneEventScreen screen;
    private ServerCardDealer dealer;
    private ServerInventoryController inventories;
    private LobbyParticipantRegistry registry;
    private BunkerEventChanceResult[] snapshot;

    public int AvailableMask { get; private set; }

    private void Awake()
    {
        screen = GetComponent<RoundOneEventScreen>();
        dealer = GetComponent<ServerCardDealer>();
        inventories = GetComponent<ServerInventoryController>();
        registry = GetComponent<LobbyParticipantRegistry>();
    }

    public bool TryPrepareForVoting(out string reason)
    {
        snapshot = null;
        AvailableMask = 0;

        if (!TryCalculate(out var results, out reason))
            return false;

        Store(results);
        return true;
    }

    public bool TryRefreshSnapshot(out bool changed, out string reason)
    {
        changed = false;

        if (snapshot == null)
        {
            reason = "Снимок шансов ещё не подготовлен.";
            return false;
        }

        if (!TryCalculate(out var results, out reason))
            return false;

        for (int i = 0; i < 3; i++)
        {
            if (snapshot[i].IsAvailable != results[i].IsAvailable ||
                snapshot[i].ChancePercent != results[i].ChancePercent ||
                snapshot[i].Reason != results[i].Reason)
            {
                changed = true;
                break;
            }
        }

        if (changed)
            Store(results);

        return true;
    }

    private bool TryCalculate(
        out BunkerEventChanceResult[] results,
        out string reason)
    {
        results = null;
        reason = "";

        try
        {
            if (screen == null || dealer == null || inventories == null ||
                registry == null || !screen.IsSpawned || !screen.IsServer ||
                !screen.ServerEventReady || screen.ServerEvent == null)
            {
                throw new InvalidOperationException(
                    "Событие или серверные компоненты не готовы.");
            }

            if (!inventories.TryGetServerModel(out var model) ||
                !registry.TryGetServerSnapshot(out var records) ||
                records.Length != LobbyParticipantRegistry.TotalParticipants)
            {
                throw new InvalidOperationException(
                    "Не готовы инвентари или состав.");
            }

            if (!inventories.TryGetServerHealthModel(out var serverHealth))
            {
                throw new InvalidOperationException(
                    "Не готова серверная модель здоровья.");
            }

            var exile = GetComponent<ServerExileVoteController>();
            var candidates = new List<BunkerExecutorCandidate>();

            foreach (var participant in records)
            {
                if (!dealer.TryGetServerSkillSnapshot(
                        participant.ParticipantId, "profession", out var profession) ||
                    !dealer.TryGetServerSkillSnapshot(
                        participant.ParticipantId, "hobby", out var hobby) ||
                    !dealer.TryGetServerSkillSnapshot(
                        participant.ParticipantId, "fact", out var fact) ||
                    !dealer.TryGetServerSkillSnapshot(
                        participant.ParticipantId, "phobia", out var phobia))
                {
                    throw new InvalidOperationException(
                        "Нет профессии, хобби, факта или фобии персонажа #" +
                        participant.ParticipantId);
                }

                if (!dealer.TryGetServerAgeContribution(
                        participant.ParticipantId, out var age) ||
                    !dealer.TryGetServerHealthContribution(
                        participant.ParticipantId, out var health))
                {
                    throw new InvalidOperationException(
                        "Нет возраста или здоровья персонажа #" +
                        participant.ParticipantId);
                }

                var items = new List<BunkerInventoryItem>();

                for (int slot = 0;
                     slot < BunkerInventoryModel.SlotCount;
                     slot++)
                {
                    if (!model.TryGetItem(
                            participant.ParticipantId, slot, out var item))
                    {
                        throw new InvalidOperationException(
                            "Нет инвентаря персонажа #" +
                            participant.ParticipantId);
                    }

                    if (item != null)
                        items.Add(item);
                }

                bool isBot = participant.Kind ==
                    LobbyParticipantRegistry.ParticipantKind.Bot;

                bool connected = !isBot &&
                    participant.IsConnected &&
                    participant.OwnerClientId.HasValue &&
                    Unity.Netcode.NetworkManager.Singleton
                        .ConnectedClients.ContainsKey(
                            participant.OwnerClientId.Value);

                candidates.Add(new BunkerExecutorCandidate(
                    participant.ParticipantId,
                    serverHealth.IsAlive(participant.ParticipantId) &&
                    (exile == null ||
                     !exile.ServerIsExiled(participant.ParticipantId)),
                    connected,
                    isBot,
                    profession,
                    hobby,
                    fact,
                    phobia,
                    age,
                    health,
                    items));
            }

            results = new BunkerEventChanceResult[3];

            for (int i = 0; i < 3; i++)
            {
                var option = screen.ServerEvent.options[i];

                if (option == null)
                    throw new InvalidOperationException(
                        "Вариант " + i + " отсутствует.");

                var rule = new BunkerEventChanceRule(
                    option.id,
                    option.requires_any ?? Array.Empty<string>(),
                    option.matching_tags ?? Array.Empty<string>(),
                    option.negative_tags ?? Array.Empty<string>());

                results[i] = BunkerEventChanceCalculator.Evaluate(
                    rule, candidates);
            }

            return true;
        }
        catch (Exception exception)
        {
            reason = exception.Message;
            return false;
        }
    }

    private void Store(BunkerEventChanceResult[] results)
    {
        snapshot = results;
        AvailableMask = 0;

        for (int i = 0; i < 3; i++)
        {
            if (results[i].IsAvailable)
                AvailableMask |= 1 << i;
        }
    }

    public string GetPublicSnapshotJson()
    {
        if (screen == null || !screen.IsServer || snapshot == null)
            throw new InvalidOperationException("Нет серверного снимка.");

        var payload = new RoundChanceViewPayload
        {
            options = new RoundOptionChanceView[3]
        };

        for (int i = 0; i < 3; i++)
        {
            payload.options[i] = new RoundOptionChanceView
            {
                optionId = snapshot[i].OptionId,
                available = snapshot[i].IsAvailable,
                chance = snapshot[i].ChancePercent,
                reason = snapshot[i].Reason
            };
        }

        return JsonUtility.ToJson(payload);
    }

    public bool TryGetServerResult(
        int optionIndex, out BunkerEventChanceResult result)
    {
        result = null;

        if (screen == null || !screen.IsServer || !screen.IsSpawned ||
            snapshot == null || optionIndex < 0 || optionIndex >= 3)
        {
            return false;
        }

        result = snapshot[optionIndex];
        return true;
    }

    [ContextMenu("Print Server Chance Snapshot")]
    private void PrintServerChanceSnapshot()
    {
        if (screen == null || !screen.IsServer || !screen.IsSpawned ||
            snapshot == null)
        {
            Debug.LogWarning(
                "Снимок доступен на хосте после личных действий.",
                this);
            return;
        }

        foreach (var result in snapshot)
        {
            if (!result.IsAvailable)
            {
                Debug.Log(
                    result.OptionId + ": недоступно. " + result.Reason,
                    this);
                continue;
            }

            string details = "";

            foreach (var contribution in result.Contributions)
            {
                if (details.Length > 0)
                    details += ", ";

                details += contribution.Label + " " +
                    (contribution.Points >= 0 ? "+" : "") +
                    contribution.Points;
            }

            Debug.Log(
                $"{result.OptionId}: шанс {result.ChancePercent}%. " +
                $"Вклады: {details}.",
                this);
        }
    }
}