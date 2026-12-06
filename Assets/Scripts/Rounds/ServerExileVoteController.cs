// Изгнание хранится отдельно от HP.
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

[RequireComponent(typeof(BunkerSession))]
[RequireComponent(typeof(LobbyParticipantRegistry))]
[RequireComponent(typeof(ServerInventoryController))]
[RequireComponent(typeof(RoundOneResultController))]
public sealed class ServerExileVoteController : NetworkBehaviour
{
    private const float BotDelayMinSeconds = 1f;
    private const float BotDelayMaxSeconds = 5f;

    private struct PendingBotVote
    {
        public int Target;
        public double DueAt;
        public int Round;
    }

    private readonly Dictionary<int, PendingBotVote> pendingBotVotes = new();

    private readonly NetworkVariable<int> openedWeek = new(
        0, NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> votingOpen = new(
        false, NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> votingRound = new(
        0, NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private BunkerSession session;
    private LobbyParticipantRegistry registry;
    private ServerInventoryController inventories;
    private RoundOneResultController results;
    private LobbyRoster roster;
    private ServerExileVoteModel model;
    private int lastAttemptedVoteWeek;
    private bool attemptedFinalVote;

    public int OpenedWeek => IsSpawned ? openedWeek.Value : 0;
    public bool IsVotingOpen => IsSpawned && votingOpen.Value;
    public int VotingRound => IsSpawned ? votingRound.Value : 0;

    public bool ServerExilePhaseCompleted(int week) =>
        IsSpawned && IsServer && model != null && model.IsWeekComplete(week);

    // Авторитетная проверка статуса изгнания. Не зависит от HP.
    // Доступна только на сервере: клиенты не решают, кто изгнан.
    public bool ServerIsExiled(int participantId)
    {
        return IsSpawned && IsServer && model != null &&
               model.IsExiled(participantId);
    }

    private void Awake()
    {
        session = GetComponent<BunkerSession>();
        registry = GetComponent<LobbyParticipantRegistry>();
        inventories = GetComponent<ServerInventoryController>();
        results = GetComponent<RoundOneResultController>();
        roster = GetComponent<LobbyRoster>();
    }

    public override void OnNetworkSpawn()
    {
        if (!IsServer)
            return;

        model = new ServerExileVoteModel();
        lastAttemptedVoteWeek = 0;
        attemptedFinalVote = false;
        pendingBotVotes.Clear();
        openedWeek.Value = 0;
        votingOpen.Value = false;
        votingRound.Value = 0;
    }

    public override void OnNetworkDespawn()
    {
        if (IsServer)
        {
            model = null;
            pendingBotVotes.Clear();
            lastAttemptedVoteWeek = 0;
        }
    }

    private void Update()
    {
        if (!IsSpawned || !IsServer || session == null || session.IsPaused || results == null)
            return;

        if (model == null || results.ServerFinalePublished || session.Phase != BunkerPhase.RoundOneEvent ||
            !BunkerSession.IsExileWeek(session.CurrentWeek) || !results.ServerRoundCompleted)
            return;

        if (model.IsOpen)
        {
            SubmitDueBotVotes();
            return;
        }

        bool finalVote = model.RequiresFinalVote;
        if (finalVote ? attemptedFinalVote : lastAttemptedVoteWeek == session.CurrentWeek)
            return;

        TryOpenWeekVote(session.CurrentWeek, finalVote);
    }

    private void TryOpenWeekVote(int week, bool finalVote)
    {
        if (finalVote)
            attemptedFinalVote = true;
        else
            lastAttemptedVoteWeek = week;

        if (model == null || registry == null || inventories == null ||
            !registry.TryGetServerSnapshot(out var participants) ||
            !inventories.TryGetServerHealthModel(out var health))
        {
            Debug.LogError(
                "EXILE-07: невозможно открыть голосование недели " + week +
                " — не готовы серверные участники или здоровье.", this);
            return;
        }

        var voters = new List<int>();
        var candidates = new List<int>();
        foreach (var participant in participants)
        {
            int id = participant.ParticipantId;
            if (model.IsExiled(id))
                continue;
            voters.Add(id);
            if (health.IsAlive(id))
                candidates.Add(id);
        }

        bool started = finalVote
            ? model.TryBeginFinalVote(voters, candidates, out bool required, out string reason)
            : model.TryBeginWeekVote(week, voters, candidates, out required, out reason);
        if (!started)
        {
            Debug.LogError(
                "EXILE-07: запуск отклонён: " + reason, this);
            return;
        }

        openedWeek.Value = week;
        votingOpen.Value = required;
        votingRound.Value = model.VotingRound;

        if (!required)
        {
            PublishHistoryRpc("Неделя " + week +
                $": изгнание пропущено — в бункере осталось не больше {BunkerSession.FinalSurvivorTarget} живых персонажей.");
            Debug.Log("EXILE-07: изгнание недели " + week + " пропущено.", this);
            return;
        }

        Debug.Log("EXILE-07: голосование недели " + week + " ОТКРЫТО. " +
            "Избирателей: " + model.EligibleVoters +
            ", кандидатов: " + model.GetCandidateIds().Length + ".", this);
        PublishVoteRound();
        ScheduleBotVotes();
        TryFinishRound();
    }

    public void RequestVote(int candidateParticipantId, int requestedWeek, int requestedRound)
    {
        if (!IsSpawned || !IsClient)
            return;

        SubmitVoteRpc(candidateParticipantId, requestedWeek, requestedRound);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SubmitVoteRpc(
        int candidateParticipantId, int requestedWeek, int requestedRound,
        RpcParams rpcParams = default)
    {
        if (!IsServer || NetworkManager == null)
            return;

        ulong sender = rpcParams.Receive.SenderClientId;
        if (!NetworkManager.ConnectedClients.ContainsKey(sender))
            return;

        if (session == null || session.IsPaused || model == null || !model.IsOpen ||
            openedWeek.Value != requestedWeek || model.VotingRound != requestedRound ||
            session.CurrentWeek != requestedWeek ||
            registry == null || !registry.TryGetServerSnapshot(out var participants))
        {
            ExileVoteReceiptRpc(requestedWeek, requestedRound, false,
                "Тур уже закрыт или изменился.", RpcTarget.Single(sender, RpcTargetUse.Temp));
            return;
        }

        int voterId = 0;
        foreach (var participant in participants)
        {
            if (participant.Kind !=
                    LobbyParticipantRegistry.ParticipantKind.Human ||
                !participant.IsConnected || !participant.OwnerClientId.HasValue ||
                participant.OwnerClientId.Value != sender)
                continue;

            voterId = participant.ParticipantId;
            break;
        }

        string reason = "У вас нет права голоса в этом туре.";
        if (voterId == 0 || !model.TryCastVote(voterId, candidateParticipantId, out reason))
        {
            Debug.LogWarning(
                "EXILE-02: голос отвергнут: " + reason, this);
            ExileVoteReceiptRpc(requestedWeek, requestedRound, false, reason,
                RpcTarget.Single(sender, RpcTargetUse.Temp));
            return;
        }

        ExileVoteReceiptRpc(requestedWeek, requestedRound, true, "",
            RpcTarget.Single(sender, RpcTargetUse.Temp));
        Debug.Log("EXILE-03: принят голос персонажа #" + voterId +
            ". Голосов " + model.VotesReceived +
            "/" + model.EligibleVoters + ".", this);
        TryFinishRound();
    }

    [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
    private void ExileVoteReceiptRpc(int week, int round, bool accepted, string reason,
        RpcParams rpcParams = default)
    {
        if (!IsClient || !IsSpawned ||
            rpcParams.Receive.SenderClientId != Unity.Netcode.NetworkManager.ServerClientId)
            return;

        GetComponent<BunkerChatFeed>()?.ShowExileVoteReceipt(week, round, accepted, reason);
    }

    private string ParticipantName(int participantId)
    {
        if (registry == null ||
            !registry.TryGetServerSnapshot(out var participants))
            return "Персонаж #" + participantId;

        int botIndex = 0;
        foreach (var participant in participants)
        {
            if (participant.Kind == LobbyParticipantRegistry.ParticipantKind.Bot)
                botIndex++;
            if (participant.ParticipantId != participantId)
                continue;
            if (participant.Kind == LobbyParticipantRegistry.ParticipantKind.Bot)
            {
                if (registry.TryGetServerBotName(participantId, out string botName) &&
                    !string.IsNullOrWhiteSpace(botName))
                    return botName.Replace("\n", " ").Replace("\r", " ");
                return "Бот " + botIndex;
            }
            if (participant.OwnerClientId.HasValue && roster != null &&
                roster.TryGetServerNickname(participant.OwnerClientId.Value,
                    out string nickname))
                return nickname.Replace("\n", " ").Replace("\r", " ");
            return "Игрок #" + participantId;
        }
        return "Персонаж #" + participantId;
    }

    private void PublishVoteRound()
    {
        if (!IsServer || model == null || !model.IsOpen)
            return;

        votingOpen.Value = true;
        votingRound.Value = model.VotingRound;
        SendVoteRound(0);
    }

    private void SendVoteRound(int localParticipant, RpcParams target = default)
    {
        int[] candidates = model.GetCandidateIds();
        string[] names = new string[candidates.Length];
        for (int i = 0; i < candidates.Length; i++)
            names[i] = ParticipantName(candidates[i]);

        bool observer = localParticipant != 0 && !model.CanVote(localParticipant);
        bool hasVoted = localParticipant != 0 && model.HasVoted(localParticipant);
        ShowVoteRoundRpc(openedWeek.Value, model.VotingRound, model.BallotRound, model.IsFinalVote,
            candidates, string.Join("\n", names), observer, hasVoted, target);
    }

    internal void ServerRestoreVote(ulong client, int participant)
    {
        if (IsServer && model != null && model.IsOpen)
            SendVoteRound(participant, RpcTarget.Single(client, RpcTargetUse.Temp));
    }

    internal void ServerReplaceVoter()
    {
        if (IsServer && model != null && model.IsOpen)
            ScheduleBotVotes(retainPending: true);
    }

    [Rpc(SendTo.ClientsAndHost, AllowTargetOverride = true, InvokePermission = RpcInvokePermission.Server)]
    private void ShowVoteRoundRpc(int week, int round, int ballotRound,
        bool finalVote, int[] candidateIds, string namesJoined, bool observer, bool hasVoted,
        RpcParams rpcParams = default)
    {
        if (!IsClient || !IsSpawned ||
            rpcParams.Receive.SenderClientId != Unity.Netcode.NetworkManager.ServerClientId)
            return;

        var feed = GetComponent<BunkerChatFeed>();
        if (feed == null)
            return;

        feed.ShowExileVote(week, round, candidateIds, namesJoined.Split('\n'), this, finalVote, ballotRound);
        if (observer)
            feed.RestoreExileObservation(hasVoted);
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    private void PublishHistoryRpc(string message, RpcParams rpcParams = default)
    {
        if (!IsClient || !IsSpawned ||
            rpcParams.Receive.SenderClientId !=
                Unity.Netcode.NetworkManager.ServerClientId)
            return;
        BunkerChatFeed feed = GetComponent<BunkerChatFeed>();
        if (feed != null)
            feed.CloseExileVote(message);
    }

    private void PublishExileOutcome(int participantId)
    {
        int week = openedWeek.Value;
        string nickname = ParticipantName(participantId);
        var observers = new List<ulong>(NetworkManager.ConnectedClientsIds);
        if (registry != null && registry.TryGetServerSnapshot(out var participants))
        {
            foreach (var participant in participants)
            {
                if (participant.ParticipantId == participantId && participant.OwnerClientId is ulong owner &&
                    observers.Remove(owner))
                {
                    ShowExileOutcomeRpc(week, nickname, true, RpcTarget.Single(owner, RpcTargetUse.Temp));
                    break;
                }
            }
        }

        if (observers.Count > 0)
            ShowExileOutcomeRpc(week, nickname, false, RpcTarget.Group(observers, RpcTargetUse.Temp));
    }

    [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
    private void ShowExileOutcomeRpc(int week, string nickname, bool localPlayer, RpcParams rpcParams = default)
    {
        if (!IsClient || !IsSpawned ||
            rpcParams.Receive.SenderClientId != Unity.Netcode.NetworkManager.ServerClientId)
            return;

        GetComponent<BunkerChatFeed>()?.CloseExileVote(
            $"Неделя {week} · Изгнание\nИз бункера изгнали «{nickname}».");
        results?.ShowExileOutcome(week, nickname, localPlayer);
    }

    private void ScheduleBotVotes(bool retainPending = false)
    {
        if (!retainPending)
            pendingBotVotes.Clear();

        if (!IsServer || model == null || !model.IsOpen ||
            registry == null ||
            !registry.TryGetServerSnapshot(out var participants))
            return;

        int[] candidates = model.GetCandidateIds();
        if (candidates.Length == 0)
            return;

        // Публичные раскрытия можно подсчитывать один раз на тур.
        // Если данные не готовы, используем прежний случайный выбор.
        int[] publicCounts = new int[candidates.Length];
        var cardDealer = GetComponent<ServerCardDealer>();
        bool countsAvailable = cardDealer != null;
        for (int i = 0; i < candidates.Length && countsAvailable; i++)
            countsAvailable = cardDealer.TryGetPublicRevealCount(
                candidates[i], out publicCounts[i]);

        double now = session.GameTime;
        int personalizedVotes = 0;
        int scheduledVotes = 0;
        foreach (var participant in participants)
        {
            if (participant.Kind != LobbyParticipantRegistry.ParticipantKind.Bot ||
                !model.CanVote(participant.ParticipantId) ||
                pendingBotVotes.ContainsKey(participant.ParticipantId))
                continue;

            int target;
            if (countsAvailable && session != null &&
                session.ServerTrySelectBotExileTarget(
                    participant.ParticipantId, candidates,
                    publicCounts, out int personalityTarget))
            {
                target = personalityTarget;
                personalizedVotes++;
            }
            else
            {
                // Fallback не потребляет случайность Unity, если
                // персональная стратегия сработала штатно.
                target = candidates[
                    UnityEngine.Random.Range(0, candidates.Length)];
            }

            scheduledVotes++;
            pendingBotVotes.Add(participant.ParticipantId, new PendingBotVote
            {
                Target = target,
                DueAt = now + UnityEngine.Random.Range(
                    BotDelayMinSeconds, BotDelayMaxSeconds),
                Round = model.VotingRound
            });
        }

        if (scheduledVotes > 0)
        {
            Debug.Log(
                $"BOT-PERSONA-02: сервер запланировал {scheduledVotes} " +
                $"голосов ботов в туре {model.VotingRound}, " +
                $"по характерам: {personalizedVotes}. " +
                "Типы характеров и выбранные кандидаты скрыты.", this);
        }
    }

    private void SubmitDueBotVotes()
    {
        if (!IsServer || model == null || !model.IsOpen ||
            pendingBotVotes.Count == 0)
            return;

        double now = session.GameTime;
        var due = new List<int>();
        foreach (var pair in pendingBotVotes)
        {
            if (pair.Value.DueAt <= now)
                due.Add(pair.Key);
        }

        due.Sort();
        foreach (int participantId in due)
        {
            if (!pendingBotVotes.TryGetValue(
                    participantId, out PendingBotVote vote))
                continue;

            pendingBotVotes.Remove(participantId);
            if (vote.Round != model.VotingRound ||
                !model.CanVote(participantId))
                continue;

            if (!model.TryCastVote(participantId, vote.Target,
                    out string reason))
            {
                Debug.LogError(
                    "BOT-DELAY-01: голос бота отклонён: " + reason, this);
                continue;
            }

            Debug.Log(
                $"BOT-DELAY-01: бот #{participantId} проголосовал " +
                $"в туре {vote.Round}. Голосов " +
                $"{model.VotesReceived}/{model.EligibleVoters}.", this);
        }

        TryFinishRound();
    }

    private void TryFinishRound()
    {
        if (!IsServer || model == null || !model.IsOpen ||
            model.VotesReceived < model.EligibleVoters)
            return;

        int finishedRound = model.BallotRound;
        if (!model.TryResolve(false, out var outcome,
            out int exiledId, out string reason))
        {
            Debug.LogError("EXILE-03: подсчёт голосов: " + reason, this);
            return;
        }
        if (outcome == ServerExileVoteModel.VoteOutcome.RepeatRequired)
        {
            PublishHistoryRpc("Неделя " + openedWeek.Value +
                ": ничья в туре " + finishedRound +
                ". Повторное голосование только между лидерами.");
            PublishVoteRound();
            ScheduleBotVotes();
            return;
        }
        if (outcome == ServerExileVoteModel.VoteOutcome.Exiled)
        {
            votingOpen.Value = false;
            pendingBotVotes.Clear();
            session.ServerRefreshEconomy();
            results.RecordWeekExiles();
            PublishExileOutcome(exiledId);
            Debug.Log("EXILE-04: изгнание #" + exiledId +
                " подтверждено сервером: " + ServerIsExiled(exiledId) +
                ". Запреты на раскрытия, личные действия и бонусы событий подключены.",
                this);
        }
    }

    [ContextMenu("EXILE-02: показать серверный статус")]
    private void PrintServerStatus()
    {
        if (!IsSpawned || !IsServer || model == null)
        {
            Debug.LogWarning(
                "EXILE-02: статус доступен только на запущенном хосте.",
                this);
            return;
        }

        Debug.Log(
            "EXILE-02: неделя=" + openedWeek.Value +
            ", открыто=" + votingOpen.Value +
            ", тур=" + votingRound.Value +
            ", голосов=" + model.VotesReceived +
            ", избирателей=" + model.EligibleVoters +
            ", кандидатов=" + model.GetCandidateIds().Length + ".",
            this);
    }
}
