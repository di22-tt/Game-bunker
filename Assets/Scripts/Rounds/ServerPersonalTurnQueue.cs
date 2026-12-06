// PERSONAL-TURN-05 r3 — пропуск запрещён, статус в верхней панели
using System;
using System.Collections.Generic;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(BunkerSession))]
[RequireComponent(typeof(LobbyParticipantRegistry))]
[RequireComponent(typeof(ServerInventoryController))]
[RequireComponent(typeof(RoundOneEventScreen))]
[RequireComponent(typeof(ServerCardDealer))]
public class ServerPersonalTurnQueue : NetworkBehaviour
{
    private const double PersonalTurnSeconds = 50.0;
    private const float BotDelayMinSeconds = 1f;
    private const float BotDelayMaxSeconds = 5f;
    private static readonly Color32 OwnTurnSurface = new(23, 77, 103, 255);
    private static readonly Color32 OtherTurnSurface = new(33, 28, 58, 255);

    [Header("Personal actions UI")]
    [SerializeField] private GameObject personalActionsPanel;
    [SerializeField] private TMP_Text personalTurnText;

    [Header("Top status bar")]
    [SerializeField] private TopStatusBar topStatusBar;

    [Header("Legacy — hidden, no skip action")]
    [SerializeField] private Button skipTurnButton;

    private BunkerSession session;
    private LobbyParticipantRegistry registry;
    private LobbyRoster roster;
    private ServerInventoryController inventories;
    private RoundOneEventScreen screen;
    private ServerCardDealer dealer;
    private BunkerChatFeed feed;
    private Image personalTurnSurface;
    private BunkerInventoryModel model;
    private BunkerHealthModel health;

    private readonly List<int> order = new();
    private readonly ServerTurnGate turnGate = new();

    private int cursor;
    private int generation;
    private int localGeneration;
    private string localTurnNickname;
    private int displayedTurnSeconds;
    private bool attempted;
    private bool running;
    private bool localActive;
    private bool localOwnTurn;
    private double localDeadline;
    private double serverDeadline;
    private bool waitingForBot;
    private double botActionAt;
    private bool localRevealPending;
    private int localPendingGeneration;

    public event Action<bool, string> LocalRevealResult;

    public bool ServerFinished { get; private set; }

    public ServerTurnGate ServerTradeService =>
        IsSpawned && IsServer && running ? turnGate : null;

    public bool CanRequestLocalReveal =>
        IsSpawned &&
        IsClient &&
        localActive &&
        !localRevealPending &&
        session != null &&
        session.Phase == BunkerPhase.RoundOneEvent &&
        !session.IsPaused &&
        localOwnTurn &&
        session.GameTime < localDeadline;

    public bool IsLocalRevealPending => localRevealPending;

    public bool IsLocalTurnVisible => localActive;

    private bool Configured =>
        personalActionsPanel != null &&
        personalTurnText != null;

    private void Awake()
    {
        session = GetComponent<BunkerSession>();
        registry = GetComponent<LobbyParticipantRegistry>();
        roster = GetComponent<LobbyRoster>();
        inventories = GetComponent<ServerInventoryController>();
        screen = GetComponent<RoundOneEventScreen>();
        dealer = GetComponent<ServerCardDealer>();
        feed = GetComponent<BunkerChatFeed>();

        if (Configured)
        {
            personalTurnSurface = personalActionsPanel.GetComponent<Image>();
            if (feed != null)
                feed.PinPersonalTurnPanel((RectTransform)personalActionsPanel.transform);

            RectTransform textRect = personalTurnText.rectTransform;
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = new Vector2(18f, 8f);
            textRect.offsetMax = new Vector2(-18f, -8f);
            personalTurnText.color = Color.white;
            personalTurnText.fontSize = 21f;
            personalTurnText.alignment = TextAlignmentOptions.MidlineLeft;
            personalTurnText.richText = false;
            personalTurnText.raycastTarget = false;
        }

        HideLegacySkip();
        HideLocal();
    }

    public override void OnNetworkSpawn()
    {
        attempted = false;
        running = false;
        ServerFinished = false;
        cursor = 0;
        generation = 0;
        localGeneration = 0;
        localRevealPending = false;
        localPendingGeneration = 0;
        order.Clear();
        model = null;
        health = null;
        turnGate.Close();
        waitingForBot = false;
        botActionAt = 0;

        HideLegacySkip();
        HideLocal();

        if (!Configured)
        {
            Debug.LogError(
                "ServerPersonalTurnQueue: назначьте " +
                "Personal Actions Panel и Personal Turn Text.",
                this);
        }
    }

    private void Update()
    {
        if (!IsSpawned)
            return;

        if (IsServer && !session.IsPaused)
        {
            try
            {
                if (!attempted &&
                    screen.ServerEventReady &&
                    inventories.IsServerInventoryReady &&
                    session.Phase == BunkerPhase.RoundOneEvent &&
                    screen.ServerWeekOpeningConfirmed)
                {
                    attempted = true;
                    StartQueue();
                }

                if (running)
                    ServerTick();
            }
            catch (Exception exception)
            {
                running = false;
                turnGate.Close();

                Debug.LogError(
                    "Личные ходы остановлены:\n" + exception.Message,
                    this);

                QueueErrorRpc();
            }
        }

        if (IsClient && localActive)
            RefreshLocalTurnUI();
    }

    private void RefreshLocalTurnUI(bool force = false)
    {
        if (!Configured)
            return;

        bool timersEnabled = session.PlayerTimersEnabled;
        int seconds = timersEnabled ? Math.Max(0,
            (int)Math.Ceiling(localDeadline - session.GameTime)) : 0;
        if (!force && seconds == displayedTurnSeconds)
            return;

        displayedTurnSeconds = seconds;
        string status = FormatTurnStatus(localTurnNickname, localOwnTurn,
            timersEnabled, seconds);
        string hint = localOwnTurn
            ? "Выберите скрытую карту и нажмите её ещё раз."
            : "Ожидаем раскрытие карты.";
        if (localOwnTurn && timersEnabled)
            hint += " По тайм-ауту карта выберется автоматически.";

        personalTurnText.text = status + "\n" + hint;
        if (topStatusBar != null)
            topStatusBar.SetStatus(status);
    }

    private static string FormatTurnStatus(
        string nickname, bool own, bool timersEnabled, int seconds)
    {
        string actor = string.IsNullOrWhiteSpace(nickname)
            ? "участника" : $"«{nickname}»";
        string status = own ? "Ваш ход" : $"Ход {actor}";
        return timersEnabled ? $"{status} · {seconds} сек." : status;
    }

    private void StartQueue()
    {
        if (!inventories.TryGetServerModel(out model))
            throw new InvalidOperationException("Инвентарь не готов.");

        if (!inventories.TryGetServerHealthModel(out health))
            throw new InvalidOperationException(
                "Модель здоровья не готова.");

        if (!registry.TryGetServerSnapshot(out var records) ||
            records.Length != LobbyParticipantRegistry.TotalParticipants)
        {
            throw new InvalidOperationException(
                $"Нужны {LobbyParticipantRegistry.TotalParticipants} персонажей.");
        }

        order.Clear();

        foreach (var participant in records)
            order.Add(participant.ParticipantId);

        // FLOW-02: перемешиваем очередь один раз при старте каждой недели.
        // Алгоритм Фишера — Йетса: каждый участник встречается ровно один раз.
        // Перемешивание выполняется только сервером; текущую неделю
        // порядок больше не меняется.
        for (int index = order.Count - 1; index > 0; index--)
        {
            int randomIndex = UnityEngine.Random.Range(0, index + 1);
            (order[index], order[randomIndex]) =
                (order[randomIndex], order[index]);
        }

        running = true;
        cursor = 0;

        Debug.Log(
            "Личные ходы начаты. Порядок: " +
            string.Join(", ", order),
            this);

        AdvanceQueue();
    }

    private void ServerTick()
    {
        if (!turnGate.IsTurnOpen)
            return;

        int participantId = turnGate.TurnOwnerId;

        if (!CanAct(participantId))
        {
            CloseTurn();
            AdvanceQueue();
            return;
        }

        if (model.HasSpentAction(participantId))
        {
            dealer.ServerRefreshCardViews();
            CloseTurn();
            AdvanceQueue();
            return;
        }

        if (waitingForBot)
        {
            if (session.GameTime < botActionAt)
                return;

            waitingForBot = false;
            PerformBotAction(participantId);
            dealer.ServerRefreshCardViews();
            CloseTurn();
            AdvanceQueue();
            return;
        }

        if (session.GameTime >= serverDeadline)
        {
            AutoReveal(participantId);
            dealer.ServerRefreshCardViews();
            CloseTurn();
            AdvanceQueue();
        }
    }

    private void AdvanceQueue()
    {
        turnGate.Close();

        while (cursor < order.Count)
        {
            int participantId = order[cursor++];

            if (model.HasSpentAction(participantId) ||
                !CanAct(participantId))
            {
                continue;
            }

            if (!registry.TryGetServerSnapshot(out var records))
                throw new InvalidOperationException("Нет состава.");

            LobbyParticipantRegistry.ParticipantRecord record = null;

            foreach (var participant in records)
            {
                if (participant.ParticipantId == participantId)
                {
                    record = participant;
                    break;
                }
            }

            if (record == null)
                continue;

            if (dealer.TryGetRevealOptions(participantId, out int[] codes, out _) &&
                codes.Length == 0)
            {
                FinishWithoutReveal(participantId);
                continue;
            }

            if (record.Kind ==
                LobbyParticipantRegistry.ParticipantKind.Bot)
            {
                generation++;
                turnGate.Open(participantId);

                // Не раскрываем карту мгновенно: решение бота
                // выполняется сервером через 1–5 секунд.
                waitingForBot = true;
                botActionAt = session.GameTime +
                    UnityEngine.Random.Range(
                        BotDelayMinSeconds, BotDelayMaxSeconds);
                serverDeadline = botActionAt + 1.0;
                registry.TryGetServerBotName(participantId, out string botName);
                ShowTurnRpc(botName ?? "", 0, false, botActionAt, generation);
                return;
            }

            OpenTurn(participantId, record.OwnerClientId.Value);
            return;
        }

        running = false;
        ServerFinished = true;
        FinishQueueRpc();

        if (!screen.StartVotingFromServer())
        {
            Debug.LogError(
                "Очередь завершена, но голосование не запущено.",
                this);
        }
    }

    private void OpenTurn(int participantId, ulong ownerClientId)
    {
        generation++;
        turnGate.Open(participantId);

        serverDeadline =
            session.PlayerTimersEnabled
                ? session.GameTime + PersonalTurnSeconds
                : double.PositiveInfinity;

        string nickname = "";
        if (roster != null)
            roster.TryGetServerNickname(ownerClientId, out nickname);
        ShowTurnRpc(nickname ?? "", ownerClientId, true, serverDeadline, generation);
    }

    private void CloseTurn()
    {
        waitingForBot = false;
        botActionAt = 0;
        turnGate.Close();
    }

    private bool CanAct(int participantId)
    {
        if (!IsSpawned ||
            !IsServer ||
            !running ||
            session.Phase != BunkerPhase.RoundOneEvent ||
            ServerFinished ||
            model == null ||
            health == null ||
            !health.IsAlive(participantId))
        {
            return false;
        }

        var exile = GetComponent<ServerExileVoteController>();
        if (exile != null && exile.ServerIsExiled(participantId))
            return false;

        if (!registry.TryGetServerSnapshot(out var records))
            return false;

        foreach (var participant in records)
        {
            if (participant.ParticipantId != participantId)
                continue;

            if (participant.Kind ==
                LobbyParticipantRegistry.ParticipantKind.Bot)
            {
                return true;
            }

            return participant.IsConnected &&
                participant.OwnerClientId.HasValue &&
                NetworkManager.ConnectedClients.ContainsKey(
                    participant.OwnerClientId.Value);
        }

        return false;
    }

    private void PerformBotAction(int participantId)
    {
        if (!CanAct(participantId))
        {
            Debug.LogWarning(
                $"Бот #{participantId}: действие недоступно.",
                this);
            return;
        }

        if (health.TryGetHealth(participantId, out int hp) && hp <= 8)
        {
            for (int slot = 0;
                 slot < BunkerInventoryModel.SlotCount;
                 slot++)
            {
                if (!model.TryGetItem(
                        participantId, slot, out var item) ||
                    item == null ||
                    item.IsPublic ||
                    !item.IsHealing)
                {
                    continue;
                }

                if (dealer.TryRevealServerCard(
                        participantId, 6 + slot, out string healingReason))
                {
                    Debug.Log(
                        $"Бот #{participantId}: использовал лечебную карту " +
                        $"{item.Title} (HP было {hp}).",
                        this);
                    return;
                }

                Debug.LogWarning(
                    $"Бот #{participantId}: лечение отклонено. {healingReason}",
                    this);
            }
        }

        if (!dealer.TryGetRevealOptions(
                participantId, out int[] codes, out _))
        {
            FinishWithoutReveal(participantId);
            return;
        }

        var characteristics = new List<int>();
        var ordinaryItems = new List<int>();
        var healing = new List<int>();
        int food = -1;
        foreach (int code in codes)
        {
            if (code < 6)
            {
                characteristics.Add(code);
                continue;
            }
            model.TryGetItem(participantId, code - 6, out var item);
            if (session.FoodConsumableAmount(item.DefinitionId) > 0)
            {
                if (food < 0)
                    food = code;
            }
            else if (item.IsHealing)
                healing.Add(code);
            else
                ordinaryItems.Add(code);
        }

        if (food >= 0 && session.FoodShortageForecast() && dealer.TryRevealServerCard(participantId, food, out _))
            return;

        ordinaryItems.AddRange(healing);
        RevealFromAvailableOrFinish(participantId, characteristics.Count > 0 ? characteristics : ordinaryItems);
    }

    private void AutoReveal(int participantId)
    {
        if (!CanAct(participantId) || !dealer.TryGetRevealOptions(participantId, out int[] codes, out _))
            return;

        var automatic = new List<int>(codes.Length);
        foreach (int code in codes)
        {
            if (code < 6 || (model.TryGetItem(participantId, code - 6, out var item) &&
                session.FoodConsumableAmount(item.DefinitionId) == 0))
                automatic.Add(code);
        }
        RevealFromAvailableOrFinish(participantId, automatic);
    }

    private void RevealFromAvailableOrFinish(int participantId, List<int> codes)
    {
        if (codes.Count > 0)
        {
            int selected = codes[UnityEngine.Random.Range(0, codes.Count)];
            if (dealer.TryRevealServerCard(participantId, selected, out string reason))
                return;
            Debug.LogWarning($"Автоматическое действие отклонено: {reason}", this);
        }
        FinishWithoutReveal(participantId);
    }

    private void FinishWithoutReveal(int participantId)
    {
        model.TrySpendAction(participantId, out _);
        Debug.Log(
            $"Участник #{participantId}: нет доступных действий. Ход завершён.",
            this);
    }

    public void RequestRevealCard(
        int selectionCode,
        string expectedInstanceId)
    {
        if (!CanRequestLocalReveal ||
            selectionCode < 0 ||
            selectionCode > 7)
        {
            return;
        }

        localRevealPending = true;
        localPendingGeneration = localGeneration;

        RevealCardRpc(
            localGeneration,
            selectionCode,
            expectedInstanceId ?? "");
    }

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Everyone)]
    private void RevealCardRpc(
        int requestedGeneration,
        int selectionCode,
        string expectedInstanceId,
        RpcParams rpcParams = default)
    {
        ulong sender = rpcParams.Receive.SenderClientId;

        if (!IsServer || session.IsPaused ||
            !running ||
            !turnGate.IsTurnOpen ||
            requestedGeneration != generation ||
            session.Phase != BunkerPhase.RoundOneEvent ||
            session.GameTime >= serverDeadline ||
            selectionCode < 0 ||
            selectionCode > 7)
        {
            SendRevealResult(sender, requestedGeneration, false,
                "Запрос устарел или личный ход уже завершён.");
            return;
        }

        int participantId = turnGate.TurnOwnerId;

        if (!CanAct(participantId) ||
            model.HasSpentAction(participantId) ||
            !IsCurrentHumanOwner(participantId, sender))
        {
            SendRevealResult(sender, requestedGeneration, false,
                "Сервер не подтвердил это действие.");
            return;
        }

        if (selectionCode >= 6)
        {
            int slot = selectionCode - 6;

            if (!model.TryGetItem(
                    participantId, slot, out var item) ||
                item == null ||
                item.InstanceId != expectedInstanceId)
            {
                SendRevealResult(sender, requestedGeneration, false,
                    "Выбранная карта уже изменилась.");
                return;
            }
        }

        if (!dealer.TryRevealServerCard(participantId, selectionCode, out string reason))
        {
            SendRevealResult(sender, requestedGeneration, false, reason);
            if (dealer.TryGetRevealOptions(participantId, out int[] remaining, out _) && remaining.Length == 0)
            {
                FinishWithoutReveal(participantId);
                CloseTurn();
                AdvanceQueue();
            }
            return;
        }

        dealer.ServerRefreshCardViews();
        SendRevealResult(sender, requestedGeneration, true,
            "Действие принято сервером.");
        CloseTurn();
        AdvanceQueue();
    }

    private void SendRevealResult(
        ulong clientId,
        int requestGeneration,
        bool accepted,
        string message)
    {
        if (!IsServer ||
            NetworkManager == null ||
            !NetworkManager.ConnectedClients.ContainsKey(clientId))
        {
            return;
        }

        RevealResultRpc(
            accepted,
            requestGeneration,
            message ?? "",
            RpcTarget.Single(clientId, RpcTargetUse.Temp));
    }

    [Rpc(SendTo.SpecifiedInParams)]
    private void RevealResultRpc(
        bool accepted,
        int requestGeneration,
        string message,
        RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId !=
            Unity.Netcode.NetworkManager.ServerClientId ||
            !localRevealPending ||
            requestGeneration != localPendingGeneration)
        {
            return;
        }

        localRevealPending = false;
        localPendingGeneration = 0;
        LocalRevealResult?.Invoke(accepted, message ?? "");
    }

    private bool IsCurrentHumanOwner(
        int participantId,
        ulong sender)
    {
        if (!NetworkManager.ConnectedClients.ContainsKey(sender) ||
            !registry.TryGetServerSnapshot(out var records))
        {
            return false;
        }

        foreach (var participant in records)
        {
            if (participant.ParticipantId == participantId &&
                participant.Kind ==
                    LobbyParticipantRegistry.ParticipantKind.Human &&
                participant.IsConnected &&
                participant.OwnerClientId.HasValue &&
                participant.OwnerClientId.Value == sender)
            {
                return true;
            }
        }

        return false;
    }

    internal void ServerRestoreTurn(ulong client)
    {
        if (ServerFinished)
        {
            FinishQueueRpc(RpcTarget.Single(client, RpcTargetUse.Temp));
            return;
        }

        PublishCurrentTurn(RpcTarget.Single(client, RpcTargetUse.Temp));
    }

    internal void ServerReplaceTurnOwner(int participant)
    {
        if (!running || !turnGate.IsTurnOpen || turnGate.TurnOwnerId != participant)
            return;

        waitingForBot = true;
        botActionAt = session.GameTime + BotDelayMinSeconds;
        PublishCurrentTurn();
    }

    private void PublishCurrentTurn(RpcParams target = default)
    {
        if (!running || !turnGate.IsTurnOpen || !registry.TryGetServerSnapshot(out var records))
            return;

        foreach (var record in records)
        {
            if (record.ParticipantId != turnGate.TurnOwnerId)
                continue;

            ulong owner = record.OwnerClientId.GetValueOrDefault();
            string nickname;
            if (record.OwnerClientId.HasValue)
                roster.TryGetServerNickname(owner, out nickname);
            else
                registry.TryGetServerBotName(record.ParticipantId, out nickname);

            ShowTurnRpc(nickname ?? "", owner, record.OwnerClientId.HasValue,
                waitingForBot ? botActionAt : serverDeadline, generation, target);
            return;
        }
    }

    [Rpc(SendTo.ClientsAndHost, AllowTargetOverride = true)]
    private void ShowTurnRpc(
        string nickname,
        ulong owner,
        bool hasOwner,
        double deadline,
        int turnGeneration,
        RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId !=
            Unity.Netcode.NetworkManager.ServerClientId)
        {
            return;
        }

        localActive = true;
        localTurnNickname = nickname;
        localOwnTurn = hasOwner && NetworkManager.LocalClientId == owner;
        localDeadline = deadline;
        localGeneration = turnGeneration;

        HideLegacySkip();
        if (personalTurnSurface != null)
            personalTurnSurface.color = localOwnTurn ? OwnTurnSurface : OtherTurnSurface;
        if (personalTurnText != null)
            personalTurnText.fontStyle = localOwnTurn ? FontStyles.Bold : FontStyles.Normal;
        RefreshLocalTurnUI(force: true);
        SetPersonalActionsVisible(true);
    }

    [Rpc(SendTo.ClientsAndHost, AllowTargetOverride = true)]
    private void FinishQueueRpc(RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId !=
            Unity.Netcode.NetworkManager.ServerClientId)
            return;

        if (feed != null && session != null)
            feed.ArchivePersonalTurns(session.CurrentWeek);
        HideLocal();
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void QueueErrorRpc(RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId !=
            Unity.Netcode.NetworkManager.ServerClientId)
        {
            return;
        }

        localActive = false;
        localRevealPending = false;
        localPendingGeneration = 0;
        HideLegacySkip();

        if (personalTurnSurface != null)
            personalTurnSurface.color = OtherTurnSurface;
        if (personalTurnText != null)
        {
            personalTurnText.fontStyle = FontStyles.Normal;
            personalTurnText.text =
                "Ошибка подготовки личных ходов. " +
                "Проверьте Console хоста.";
        }
        SetPersonalActionsVisible(true);

        if (topStatusBar != null)
            topStatusBar.SetStatus("Ошибка личных ходов");
    }

    private void HideLegacySkip()
    {
        if (skipTurnButton == null)
            return;

        skipTurnButton.interactable = false;
        skipTurnButton.gameObject.SetActive(false);
    }

    private void HideLocal()
    {
        localActive = false;
        localOwnTurn = false;
        localTurnNickname = null;
        HideLegacySkip();

        SetPersonalActionsVisible(false);
    }

    private void SetPersonalActionsVisible(bool visible)
    {
        if (personalActionsPanel != null)
            personalActionsPanel.SetActive(visible);
        if (feed != null)
            feed.ReservePersonalTurnSpace(visible);
    }

    public void ServerPrepareNextWeek()
    {
        if (!IsSpawned || !IsServer || running ||
            !ServerFinished || !session.IsPreparingNextWeek)
            throw new InvalidOperationException(
                "Нельзя перезапустить незавершённую очередь личных ходов.");

        turnGate.Close();
        waitingForBot = false;
        botActionAt = 0;
        order.Clear();
        cursor = 0;
        attempted = false;
        ServerFinished = false;
        model = null;
        health = null;
        // generation НЕ сбрасываем: старый RPC с прошлого круга
        // не должен подходить к новой генерации хода.
        ResetQueueUIRpc();
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ResetQueueUIRpc(RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId !=
            Unity.Netcode.NetworkManager.ServerClientId)
            return;

        HideLocal();
        localDeadline = 0;
        localRevealPending = false;
        localPendingGeneration = 0;
    }

    public override void OnNetworkDespawn()
    {
        waitingForBot = false;
        botActionAt = 0;
        turnGate.Close();
        model = null;
        health = null;
        running = false;
        ServerFinished = false;
        attempted = false;
        localRevealPending = false;
        localPendingGeneration = 0;
        HideLocal();
    }

    public class ServerTurnGate
    {
        public bool IsTurnOpen { get; private set; }
        public int TurnOwnerId { get; private set; }
        public object PendingOffer => null;

        public void Open(int participantId)
        {
            IsTurnOpen = true;
            TurnOwnerId = participantId;
        }

        public void Close()
        {
            IsTurnOpen = false;
            TurnOwnerId = -1;
        }

        public void Tick()
        {
        }
    }
}
