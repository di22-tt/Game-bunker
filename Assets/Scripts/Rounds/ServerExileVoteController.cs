// EXILE-05 r1 — голосование недели 2 и серверный допуск к неделе 3.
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

    public int OpenedWeek => IsSpawned ? openedWeek.Value : 0;
    public bool IsVotingOpen => IsSpawned && votingOpen.Value;
    public int VotingRound => IsSpawned ? votingRound.Value : 0;

    // Только сервер решает, разрешён ли переход после социального этапа.
    // Значение true при успешном изгнании ИЛИ законном пропуске голосования.
    public bool ServerWeekTwoVoteCompleted =>
        IsSpawned && IsServer && model != null &&
        openedWeek.Value == 2 && !model.IsOpen &&
        model.Week == 2 && !votingOpen.Value;

    // Третья неделя может завершиться как изгнанием, так и пропуском
    // голосования при числе живых неизгнанных <= 3.
    public bool ServerWeekThreeVoteCompleted =>
        IsSpawned && IsServer && model != null &&
        openedWeek.Value == 3 && !model.IsOpen &&
        model.Week == 3 && !votingOpen.Value;

    // Завершение или законный пропуск изгнания четвёртой недели.
    // Доступно только серверу, исключает преждевременный переход к неделе 5.
    public bool ServerWeekFourVoteCompleted =>
        IsSpawned && IsServer && model != null &&
        openedWeek.Value == 4 && !model.IsOpen &&
        model.Week == 4 && !votingOpen.Value;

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
        if (!IsSpawned || !IsServer || session == null || results == null)
            return;

        // Сервер обрабатывает отложенные голоса каждый кадр,
        // даже если голосование уже было открыто ранее.
        if (model != null && model.IsOpen && votingOpen.Value &&
            session.CurrentWeek == openedWeek.Value)
        {
            SubmitDueBotVotes();
        }

        if ((session.CurrentWeek != 2 && session.CurrentWeek != 3 &&
             session.CurrentWeek != 4) ||
            lastAttemptedVoteWeek == session.CurrentWeek ||
            session.Phase != BunkerPhase.RoundOneEvent ||
            !results.ServerRoundCompleted)
            return;

        TryOpenWeekVote(session.CurrentWeek);
    }

    private void TryOpenWeekVote(int week)
    {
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

        if (!model.TryBeginWeekVote(
            week, voters, candidates, out bool required, out string reason))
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
                ": изгнание пропущено — живых неизгнанных персонажей не больше трёх.");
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

        if (model == null || !model.IsOpen ||
            openedWeek.Value != requestedWeek || model.VotingRound != requestedRound ||
            session == null || session.CurrentWeek != requestedWeek ||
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
        int[] candidates = model.GetCandidateIds();
        string[] names = new string[candidates.Length];
        for (int i = 0; i < candidates.Length; i++)
            names[i] = ParticipantName(candidates[i]);
        votingOpen.Value = true;
        votingRound.Value = model.VotingRound;
        ShowVoteRoundRpc(openedWeek.Value, model.VotingRound,
            candidates, string.Join("\n", names));
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    private void ShowVoteRoundRpc(int week, int round, int[] candidateIds,
        string namesJoined, RpcParams rpcParams = default)
    {
        if (!IsClient || !IsSpawned ||
            rpcParams.Receive.SenderClientId !=
                Unity.Netcode.NetworkManager.ServerClientId)
            return;
        BunkerChatFeed feed = GetComponent<BunkerChatFeed>();
        if (feed != null)
            feed.ShowExileVote(week, round, candidateIds,
                namesJoined.Split('\n'), this);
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

    private void ScheduleBotVotes()
    {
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

        double now = NetworkManager.ServerTime.Time;
        int personalizedVotes = 0;
        int scheduledVotes = 0;
        foreach (var participant in participants)
        {
            if (participant.Kind != LobbyParticipantRegistry.ParticipantKind.Bot ||
                !model.CanVote(participant.ParticipantId))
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

        double now = NetworkManager.ServerTime.Time;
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

        int finishedRound = model.VotingRound;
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
