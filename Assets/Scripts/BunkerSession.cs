// SOLO-01 r7 — безопасный переход к подготовке недели 2
using Bunker.UI;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

public enum BunkerPhase
{
    Lobby = 0,
    Prologue = 1,
    Preparing = 2,
    CardStudy = 3,
    RoundOneEvent = 4,
    BetweenWeeks = 5
}

[RequireComponent(typeof(LobbyRoster))]
[RequireComponent(typeof(LobbyParticipantRegistry))]
[RequireComponent(typeof(ServerCardDealer))]
public class BunkerSession : NetworkBehaviour
{
    private int ExpectedHumans =>
        GetComponent<LobbyParticipantRegistry>().HumanCount;

    [Header("Prologue")]
    [SerializeField] private GameObject prologuePanel;
    [SerializeField] private Button confirmPrologueButton;
    [SerializeField] private TMP_Text prologueReadyText;
    [SerializeField] private CatastropheContentLoader catastropheLoader;

    [Header("Round 1 — Card Study")]
    [SerializeField] private Button readyForEventButton;
    [SerializeField] private TMP_Text readyForEventButtonText;
    [SerializeField] private TMP_Text roundProgressText;

    [Header("Game timers")]
    [SerializeField] private bool enablePlayerTimers = true;

    private readonly NetworkVariable<bool> playerTimersEnabled = new(true);

    public bool PlayerTimersEnabled =>
        IsSpawned ? playerTimersEnabled.Value : enablePlayerTimers;

    public void SetPlayerTimersEnabled(bool enabled)
    {
        if (IsSpawned && IsHost && Phase == BunkerPhase.Lobby)
            playerTimersEnabled.Value = enabled;
    }

    private NetworkVariable<BunkerPhase> phase = new(
        BunkerPhase.Lobby,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    // 0 — партия ещё не началась; 1–5 — номер игровой недели.
    // Изменять значение может только сервер.
    private NetworkVariable<int> currentWeek = new(
        0,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private NetworkVariable<int> selectedCatastropheIndex = new(
        -1,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private NetworkVariable<bool> roundHasEvent = new(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private NetworkVariable<int> roundEventDamageRoll = new(
        0,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    // Только сервер. Характеры никогда не помещаются в NetworkVariable/RPC.
    private ServerBotPersonalityModel serverBotPersonalities;

    private bool allDeadTransitionReported;
    private bool weekTwoStartErrorReported;
#if BUNKER_TEST_MODE
    private bool testModeEnabled;
#endif

    private NetworkList<ulong> prologueReadyClients;
    private NetworkList<ulong> studyReadyClients;
    private TopStatusBar studyTopBar;
    private bool showedStudyStatus;

    public BunkerPhase Phase =>
        IsSpawned ? phase.Value : BunkerPhase.Lobby;

    public bool HasStarted =>
        IsSpawned && phase.Value != BunkerPhase.Lobby;

    public int CurrentWeek =>
        IsSpawned ? currentWeek.Value : 0;

    public bool RoundHasEvent =>
        IsSpawned && roundHasEvent.Value;

    public int RoundEventDamage =>
        RoundHasEvent ? roundEventDamageRoll.Value switch
        {
            1 => 2,
            2 => 4,
            3 => 6,
            _ => 0
        } : 0;

    public CatastropheDefinition SelectedCatastrophe =>
        catastropheLoader != null &&
        selectedCatastropheIndex.Value >= 0 &&
        catastropheLoader.TryGetCatastrophe(
            selectedCatastropheIndex.Value,
            out CatastropheDefinition catastrophe)
            ? catastrophe
            : null;

    private bool IsPrologueUIConfigured =>
        prologuePanel != null &&
        confirmPrologueButton != null &&
        prologueReadyText != null &&
        catastropheLoader != null;

    private bool IsStudyUIConfigured =>
        readyForEventButton != null &&
        readyForEventButtonText != null &&
        roundProgressText != null;

    private void Awake()
    {
        prologueReadyClients = new NetworkList<ulong>();
        studyReadyClients = new NetworkList<ulong>();

        if (confirmPrologueButton != null)
        {
            confirmPrologueButton.onClick.AddListener(
                RequestConfirmPrologue);
        }

        if (readyForEventButton != null)
        {
            readyForEventButton.onClick.AddListener(
                RequestReadyForEvent);
        }

        studyTopBar = StudyWelcomeLayout.Install(
            this, roundProgressText, readyForEventButton, readyForEventButtonText);
        RefreshSessionUI();
    }

    public override void OnNetworkSpawn()
    {
        phase.OnValueChanged += OnPhaseChanged;
        currentWeek.OnValueChanged += OnCurrentWeekChanged;
        selectedCatastropheIndex.OnValueChanged += OnCatastropheChanged;
        roundHasEvent.OnValueChanged += OnRoundEventChanged;
        roundEventDamageRoll.OnValueChanged += OnRoundDamageChanged;
        prologueReadyClients.OnListChanged += OnPrologueReadyChanged;
        studyReadyClients.OnListChanged += OnStudyReadyChanged;

        if (IsServer)
        {
            playerTimersEnabled.Value = enablePlayerTimers;
            prologueReadyClients.Clear();
            studyReadyClients.Clear();
            selectedCatastropheIndex.Value = -1;
            serverBotPersonalities = null;
            roundHasEvent.Value = false;
            roundEventDamageRoll.Value = 0;
            currentWeek.Value = 0;
            allDeadTransitionReported = false;
            weekTwoStartErrorReported = false;
            phase.Value = BunkerPhase.Lobby;
        }

        if (!IsPrologueUIConfigured)
        {
            Debug.LogError(
                "В BunkerSession назначьте Prologue Panel, " +
                "Confirm Prologue Button, Prologue Ready Text " +
                "и Catastrophe Loader.",
                this);
        }

        if (!IsStudyUIConfigured)
        {
            Debug.LogError(
                "В BunkerSession назначьте Ready For Event Button, " +
                "Ready For Event Button Text и Round Progress Text.",
                this);
        }

        RefreshSessionUI();
    }

    private Button hostSettingsButton;
    private Button timerToggleButton;
    private TMP_Text timerToggleLabel;

    private void RefreshHostTimerSettings()
    {
        bool visible = IsSpawned && IsHost && Phase == BunkerPhase.Lobby;
        if (visible && hostSettingsButton == null && readyForEventButtonText != null)
        {
            Canvas canvas = readyForEventButtonText.GetComponentInParent<Canvas>(true);
            if (canvas == null)
                return;

            hostSettingsButton = CreateHostSettingsButton(
                canvas.rootCanvas.transform, "Настройки", -24f, out _);
            timerToggleButton = CreateHostSettingsButton(
                canvas.rootCanvas.transform, "", -80f, out timerToggleLabel);
            timerToggleButton.gameObject.SetActive(false);
            hostSettingsButton.onClick.AddListener(() =>
                timerToggleButton.gameObject.SetActive(!timerToggleButton.gameObject.activeSelf));
            timerToggleButton.onClick.AddListener(() =>
                SetPlayerTimersEnabled(!PlayerTimersEnabled));
        }

        if (hostSettingsButton == null)
            return;

        hostSettingsButton.gameObject.SetActive(visible);
        if (!visible)
            timerToggleButton.gameObject.SetActive(false);

        string label = PlayerTimersEnabled ? "Таймеры · вкл" : "Таймеры · выкл";
        if (timerToggleLabel.text != label)
            timerToggleLabel.text = label;
    }

    private Button CreateHostSettingsButton(Transform parent, string caption,
        float y, out TMP_Text label)
    {
        var item = new GameObject("HostSettings", typeof(RectTransform), typeof(Image), typeof(Button));
        var rect = (RectTransform)item.transform;
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(24f, y);
        rect.sizeDelta = new Vector2(220f, 48f);

        var surface = item.GetComponent<Image>();
        surface.color = new Color32(38, 33, 63, 255);
        Button button = item.GetComponent<Button>();
        button.targetGraphic = surface;

        var textObject = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
        label = textObject.GetComponent<TextMeshProUGUI>();
        label.rectTransform.SetParent(rect, false);
        label.rectTransform.anchorMin = Vector2.zero;
        label.rectTransform.anchorMax = Vector2.one;
        label.rectTransform.offsetMin = label.rectTransform.offsetMax = Vector2.zero;
        label.font = readyForEventButtonText.font;
        label.fontSize = 20f;
        label.color = new Color32(240, 237, 248, 255);
        label.alignment = TextAlignmentOptions.Center;
        label.raycastTarget = false;
        label.text = caption;
        return button;
    }

    private void Update()
    {
        RefreshHostTimerSettings();
        if (!IsSpawned)
            return;

        if (IsServer)
        {
            if (Phase == BunkerPhase.Prologue)
                TryBeginPreparation();

            if (Phase == BunkerPhase.CardStudy)
                TryBeginRoundOneEvent();

            if (Phase == BunkerPhase.RoundOneEvent && CurrentWeek == 1)
                TryEnterWeekTwoPreparation();

            if (Phase == BunkerPhase.RoundOneEvent && CurrentWeek == 2)
                TryEnterWeekThreePreparation();

            if (Phase == BunkerPhase.RoundOneEvent && CurrentWeek == 3)
                TryEnterWeekFourPreparation();

            if (Phase == BunkerPhase.RoundOneEvent && CurrentWeek == 4)
                TryEnterWeekFivePreparation();

            if (Phase == BunkerPhase.BetweenWeeks &&
                (CurrentWeek == 2 || CurrentWeek == 3 || CurrentWeek == 4 ||
                 CurrentWeek == 5))
                TryStartNextWeek();
        }

        if (IsClient &&
            (Phase == BunkerPhase.Prologue ||
             Phase == BunkerPhase.CardStudy))
        {
    #if BUNKER_TEST_MODE
        ProcessTestModeReady();
#endif

        RefreshSessionUI();
        }
    }

    // Вызов доступен только серверным контроллерам. Клиенты не получают
    // ни тип характера, ни его параметры; наружу выходит только голос.
    public bool ServerTrySelectBotEventOption(
        int participantId,
        int availableMask,
        int[] publicChancePercents,
        int originalOption,
        out int selectedOption)
    {
        selectedOption = originalOption;
        return IsSpawned && IsServer &&
            serverBotPersonalities != null &&
            serverBotPersonalities.TryChooseEventOption(
                participantId, availableMask, publicChancePercents,
                originalOption, out selectedOption);
    }

    // Выбор кандидата на изгнание полностью серверный.
    // Клиенту не отправляется характер, скрытые веса или симпатии.
    public bool ServerTrySelectBotExileTarget(
        int participantId,
        int[] candidateIds,
        int[] publicRevealCounts,
        out int selectedTarget)
    {
        selectedTarget = 0;
        return IsSpawned && IsServer &&
            serverBotPersonalities != null &&
            serverBotPersonalities.TryChooseExileTarget(
                participantId, candidateIds, publicRevealCounts,
                out selectedTarget);
    }

    [ContextMenu("BOT-PERSONA-01: проверить модель")]
    private void TestBotPersonalities()
    {
        if (ServerBotPersonalityModel.RunSelfTest(out string error))
            Debug.Log("BOT-PERSONA-02: проверки характера и выбора изгнания пройдены.", this);
        else
            Debug.LogError(
                "BOT-PERSONA-01: проверка не пройдена: " + error, this);
    }

#if BUNKER_TEST_MODE
    public void EnableTestMode()
    {
        testModeEnabled = true;
    }

    private void ProcessTestModeReady()
    {
        if (!testModeEnabled || !IsSpawned || !IsClient)
            return;

        if (Phase == BunkerPhase.Prologue)
            ConfirmPrologueRpc();
        else if (Phase == BunkerPhase.CardStudy)
            ConfirmCardStudyRpc();
    }

#endif

    public bool TryStartFromHost()
    {
        if (!IsSpawned || !IsHost || Phase != BunkerPhase.Lobby)
        {
            Debug.LogWarning(
                "Старт доступен только хосту в лобби.",
                this);
            return false;
        }

        LobbyRoster roster = GetComponent<LobbyRoster>();

        if (!roster.CanStartGame(out string reason))
        {
            Debug.LogWarning(
                "Старт отменён: " + reason,
                this);
            return false;
        }

        if (!IsPrologueUIConfigured)
        {
            Debug.LogError(
                "Старт отменён: не настроены поля прелюдии " +
                "в BunkerSession.",
                this);
            return false;
        }

        if (!IsStudyUIConfigured)
        {
            Debug.LogError(
                "Старт отменён: не назначены поля экрана " +
                "изучения карт в BunkerSession.",
                this);
            return false;
        }

        prologueReadyClients.Clear();
        studyReadyClients.Clear();
        selectedCatastropheIndex.Value = -1;
        roundHasEvent.Value = false;
        roundEventDamageRoll.Value = 0;

        if (!catastropheLoader.IsLoaded &&
            !catastropheLoader.TryLoad())
        {
            Debug.LogError(
                "Старт отменён: катастрофы не загружены.",
                this);
            return false;
        }

        if (catastropheLoader.CatastropheCount == 0)
        {
            Debug.LogError(
                "Старт отменён: в catastrophes.json нет катастроф.",
                this);
            return false;
        }

        // Реестр уже проверен в roster.CanStartGame(). Тем не менее
        // отдельно проверяем состав ботов до смены фазы: при ошибке
        // партия остаётся в лобби, не раскрывая скрытые данные.
        var registry = GetComponent<LobbyParticipantRegistry>();
        if (!registry.TryGetServerSnapshot(out var participants))
        {
            Debug.LogError(
                "BOT-PERSONA-01: не получен серверный состав.", this);
            return false;
        }

        var botIds = new System.Collections.Generic.List<int>();
        foreach (var participant in participants)
        {
            if (participant.Kind ==
                LobbyParticipantRegistry.ParticipantKind.Bot)
                botIds.Add(participant.ParticipantId);
        }

        if (!ServerBotPersonalityModel.TryCreate(
                botIds.ToArray(),
                UnityEngine.Random.Range(1, int.MaxValue),
                out var newPersonalities,
                out string personalityError))
        {
            Debug.LogError(
                "BOT-PERSONA-01: партия не запущена: " +
                personalityError, this);
            return false;
        }

        serverBotPersonalities = newPersonalities;

        selectedCatastropheIndex.Value = UnityEngine.Random.Range(
            0,
            catastropheLoader.CatastropheCount);

        Debug.Log(
            $"BOT-PERSONA-01: скрытые характеры назначены " +
            $"{serverBotPersonalities.Count} ботам. " +
            "Типы не публикуются и сохраняются до конца партии.", this);

        currentWeek.Value = 1;
        phase.Value = BunkerPhase.Prologue;

        Debug.Log(
            "Партия запущена. Прелюдия: ожидаем подтверждение " +
            "всех подключённых людей.",
            this);

        return true;
    }

    private void RequestConfirmPrologue()
    {
        if (!IsSpawned ||
            !IsClient ||
            Phase != BunkerPhase.Prologue)
        {
            return;
        }

        if (prologueReadyClients.Contains(
                NetworkManager.LocalClientId))
        {
            return;
        }

        ConfirmPrologueRpc();
    }

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Everyone)]
    private void ConfirmPrologueRpc(
        RpcParams rpcParams = default)
    {
        if (!IsServer || Phase != BunkerPhase.Prologue)
            return;

        ulong senderId = rpcParams.Receive.SenderClientId;

        if (!NetworkManager.ConnectedClients.ContainsKey(senderId))
            return;

        LobbyParticipantRegistry registry =
            GetComponent<LobbyParticipantRegistry>();

        if (!registry.TryGetServerSnapshot(out var participants))
            return;

        bool isConnectedHuman = false;

        foreach (var participant in participants)
        {
            if (participant.Kind !=
                LobbyParticipantRegistry.ParticipantKind.Human)
            {
                continue;
            }

            if (participant.IsConnected &&
                participant.OwnerClientId.HasValue &&
                participant.OwnerClientId.Value == senderId)
            {
                isConnectedHuman = true;
                break;
            }
        }

        if (!isConnectedHuman ||
            prologueReadyClients.Contains(senderId))
        {
            return;
        }

        prologueReadyClients.Add(senderId);

        Debug.Log(
            $"Прелюдия подтверждена: " +
            $"{prologueReadyClients.Count}/{ExpectedHumans}.",
            this);

        TryBeginPreparation();
    }

    private void TryBeginPreparation()
    {
        if (!IsSpawned ||
            !IsServer ||
            Phase != BunkerPhase.Prologue)
        {
            return;
        }

        var registry = GetComponent<LobbyParticipantRegistry>();

        if (!registry.TryValidateServerComposition(
                out int humans, out _) ||
            humans != ExpectedHumans)
        {
            return;
        }

        foreach (ulong clientId in NetworkManager.ConnectedClientsIds)
        {
            if (!prologueReadyClients.Contains(clientId))
                return;
        }

        phase.Value = BunkerPhase.Preparing;

        ServerCardDealer dealer = GetComponent<ServerCardDealer>();

        if (!dealer.IsConfigured)
        {
            CancelPrologueAndReturnToLobby(
                "ServerCardDealer не настроен.");
            return;
        }

        if (!dealer.TryPrepareHands() ||
            !dealer.TryDeliverHands())
        {
            dealer.CancelPreparedHands();
            CancelPrologueAndReturnToLobby(
                "Подготовка или выдача карт не завершена.");
            return;
        }

        studyReadyClients.Clear();
        phase.Value = BunkerPhase.CardStudy;

        Debug.Log(
            "Прелюдия завершена. Карты выданы. " +
            "Начинается изучение карт.",
            this);
    }

    private void CancelPrologueAndReturnToLobby(string reason)
    {
        serverBotPersonalities = null;
        prologueReadyClients.Clear();
        studyReadyClients.Clear();
        selectedCatastropheIndex.Value = -1;
        roundHasEvent.Value = false;
        roundEventDamageRoll.Value = 0;
        currentWeek.Value = 0;
        phase.Value = BunkerPhase.Lobby;

        Debug.LogError(
            "Прелюдия отменена. Сессия возвращена в лобби. " +
            "Причина: " + reason,
            this);
    }

    private void RequestReadyForEvent()
    {
        if (!IsSpawned ||
            !IsClient ||
            Phase != BunkerPhase.CardStudy)
        {
            return;
        }

        if (studyReadyClients.Contains(NetworkManager.LocalClientId))
            return;

        ConfirmCardStudyRpc();
    }

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Everyone)]
    private void ConfirmCardStudyRpc(
        RpcParams rpcParams = default)
    {
        if (!IsServer || Phase != BunkerPhase.CardStudy)
            return;

        ulong senderId = rpcParams.Receive.SenderClientId;

        if (!NetworkManager.ConnectedClients.ContainsKey(senderId))
            return;

        LobbyParticipantRegistry registry =
            GetComponent<LobbyParticipantRegistry>();

        if (!registry.TryGetServerSnapshot(out var participants))
            return;

        bool isConnectedHuman = false;

        foreach (var participant in participants)
        {
            if (participant.Kind !=
                LobbyParticipantRegistry.ParticipantKind.Human)
            {
                continue;
            }

            if (participant.IsConnected &&
                participant.OwnerClientId.HasValue &&
                participant.OwnerClientId.Value == senderId)
            {
                isConnectedHuman = true;
                break;
            }
        }

        if (!isConnectedHuman ||
            studyReadyClients.Contains(senderId))
        {
            return;
        }

        studyReadyClients.Add(senderId);

        Debug.Log(
            $"Изучение карт подтверждено: " +
            $"{studyReadyClients.Count}/{ExpectedHumans}.",
            this);

        TryBeginRoundOneEvent();
    }

    private void TryBeginRoundOneEvent()
    {
        if (!IsSpawned ||
            !IsServer ||
            Phase != BunkerPhase.CardStudy)
        {
            return;
        }

        var registry = GetComponent<LobbyParticipantRegistry>();

        if (!registry.TryValidateServerComposition(
                out int humans, out _) ||
            humans != ExpectedHumans)
        {
            return;
        }

        foreach (ulong clientId in NetworkManager.ConnectedClientsIds)
        {
            if (!studyReadyClients.Contains(clientId))
                return;
        }

        int eventRoll = UnityEngine.Random.Range(1, 3);
        bool hasEvent = eventRoll == 1;
        int damageRoll = hasEvent
            ? UnityEngine.Random.Range(1, 4)
            : 0;

        roundHasEvent.Value = hasEvent;
        roundEventDamageRoll.Value = damageRoll;

        phase.Value = BunkerPhase.RoundOneEvent;

        Debug.Log(
            hasEvent
                ? $"Раунд 1: скрыто выбрано событие. " +
                  $"Скрытый урон зафиксирован: {RoundEventDamage} HP."
                : "Раунд 1: скрыто выбрана спокойная неделя. " +
                  "Событие и урон не назначены.",
            this);

        Debug.Log(
            "Раунд 1: все люди текущего состава завершили изучение карт. " +
            "Открыта фаза первого события. " +
            "Запускаются личные действия и голосование.",
            this);
    }

    // Только фиксирует окончание первой недели и готовность к подготовке второй.
    // Саму вторую неделю не запускаем, пока контроллеры ходов и событий
    // не научатся сбрасывать своё временное состояние.
    private void TryEnterWeekTwoPreparation()
    {
        var result = GetComponent<RoundOneResultController>();

        if (result == null || !result.ServerRoundCompleted)
            return;

        var inventories = GetComponent<ServerInventoryController>();
        var registry = GetComponent<LobbyParticipantRegistry>();

        if (inventories == null ||
            !inventories.TryGetServerHealthModel(out var health) ||
            registry == null ||
            !registry.TryGetServerSnapshot(out var participants))
        {
            return;
        }

        bool anyoneAlive = false;
        foreach (var participant in participants)
        {
            if (health.IsAlive(participant.ParticipantId))
            {
                anyoneAlive = true;
                break;
            }
        }

        if (!anyoneAlive)
        {
            if (!allDeadTransitionReported)
            {
                allDeadTransitionReported = true;
                Debug.Log("Переход ко второй неделе отменён: " +
                    "все персонажи погибли. Общее поражение.", this);
            }
            return;
        }

        currentWeek.Value = 2;
        phase.Value = BunkerPhase.BetweenWeeks;

        Debug.Log("Первая неделя подтверждена. " +
            "Начата подготовка второй недели. " +
            "Новые ходы и событие пока не запускаются.", this);
    }

    // Нельзя перейти к третьей неделе, пока не завершено изгнание.
    // HP и публичная история сохраняются; изгнание остаётся отдельным статусом.
    private void TryEnterWeekThreePreparation()
    {
        var result = GetComponent<RoundOneResultController>();
        var exile = GetComponent<ServerExileVoteController>();
        if (result == null || !result.ServerRoundCompleted ||
            exile == null || !exile.ServerWeekTwoVoteCompleted)
            return;

        var inventories = GetComponent<ServerInventoryController>();
        var registry = GetComponent<LobbyParticipantRegistry>();
        if (inventories == null ||
            !inventories.TryGetServerHealthModel(out var health) ||
            registry == null ||
            !registry.TryGetServerSnapshot(out var participants))
            return;

        bool anyoneActive = false;
        foreach (var participant in participants)
        {
            int id = participant.ParticipantId;
            if (health.IsAlive(id) && !exile.ServerIsExiled(id))
            {
                anyoneActive = true;
                break;
            }
        }

        if (!anyoneActive)
        {
            if (!allDeadTransitionReported)
            {
                allDeadTransitionReported = true;
                Debug.Log("EXILE-05: переход к неделе 3 отменён — " +
                    "не осталось живых неизгнанных персонажей.", this);
            }
            return;
        }

        currentWeek.Value = 3;
        phase.Value = BunkerPhase.BetweenWeeks;
        Debug.Log("EXILE-05: голосование недели 2 завершено. " +
            "Подготовка недели 3 разрешена.", this);
    }

    // EXILE-08: неделя 4 начинается только после окончательного решения
    // по событию и завершения (или законного пропуска) изгнания недели 3.
    private void TryEnterWeekFourPreparation()
    {
        var result = GetComponent<RoundOneResultController>();
        var exile = GetComponent<ServerExileVoteController>();
        if (result == null || !result.ServerRoundCompleted ||
            exile == null || !exile.ServerWeekThreeVoteCompleted)
            return;

        var inventories = GetComponent<ServerInventoryController>();
        var registry = GetComponent<LobbyParticipantRegistry>();
        if (inventories == null ||
            !inventories.TryGetServerHealthModel(out var health) ||
            registry == null ||
            !registry.TryGetServerSnapshot(out var participants))
            return;

        bool anyoneActive = false;
        foreach (var participant in participants)
        {
            int id = participant.ParticipantId;
            if (health.IsAlive(id) && !exile.ServerIsExiled(id))
            {
                anyoneActive = true;
                break;
            }
        }

        if (!anyoneActive)
        {
            if (!allDeadTransitionReported)
            {
                allDeadTransitionReported = true;
                Debug.Log("EXILE-08: переход к неделе 4 отменён — " +
                    "не осталось живых неизгнанных персонажей.", this);
            }
            return;
        }

        currentWeek.Value = 4;
        phase.Value = BunkerPhase.BetweenWeeks;
        Debug.Log("EXILE-08: голосование недели 3 завершено. " +
            "Подготовка недели 4 разрешена.", this);
    }

    // EXILE-10: пятая неделя начинается только после подтверждения
    // результата события и завершения или законного пропуска изгнания недели 4.
    // Социального голосования на пятой неделе нет.
    private void TryEnterWeekFivePreparation()
    {
        var result = GetComponent<RoundOneResultController>();
        var exile = GetComponent<ServerExileVoteController>();
        if (result == null || !result.ServerRoundCompleted ||
            exile == null || !exile.ServerWeekFourVoteCompleted)
            return;

        var inventories = GetComponent<ServerInventoryController>();
        var registry = GetComponent<LobbyParticipantRegistry>();
        if (inventories == null ||
            !inventories.TryGetServerHealthModel(out var health) ||
            registry == null ||
            !registry.TryGetServerSnapshot(out var participants))
            return;

        bool anyoneActive = false;
        foreach (var participant in participants)
        {
            int id = participant.ParticipantId;
            if (health.IsAlive(id) && !exile.ServerIsExiled(id))
            {
                anyoneActive = true;
                break;
            }
        }

        if (!anyoneActive)
        {
            if (!allDeadTransitionReported)
            {
                allDeadTransitionReported = true;
                Debug.Log("EXILE-10: переход к неделе 5 отменён — " +
                    "не осталось живых неизгнанных персонажей.", this);
            }
            return;
        }

        currentWeek.Value = 5;
        phase.Value = BunkerPhase.BetweenWeeks;
        Debug.Log("EXILE-10: голосование недели 4 завершено. " +
            "Подготовка недели 5 разрешена.", this);
    }

    // Сброс между неделями 2–5: без повторной раздачи карт и сброса HP.

    // Новых карт не раздаём, HP не сбрасываем.
    private void TryStartNextWeek()
    {
        if (!IsSpawned || !IsServer ||
            Phase != BunkerPhase.BetweenWeeks ||
            (CurrentWeek != 2 && CurrentWeek != 3 &&
             CurrentWeek != 4 && CurrentWeek != 5))
            return;

        var inventories = GetComponent<ServerInventoryController>();
        var queue = GetComponent<ServerPersonalTurnQueue>();
        var screen = GetComponent<RoundOneEventScreen>();
        var result = GetComponent<RoundOneResultController>();

        if (inventories == null ||
            !inventories.TryGetServerModel(out var model) ||
            queue == null || screen == null || result == null ||
            !result.ServerRoundCompleted || model.Week != CurrentWeek - 1)
        {
            if (!weekTwoStartErrorReported)
            {
                weekTwoStartErrorReported = true;
                Debug.LogError(
                    "Неделя " + CurrentWeek +
                    " не запущена: контроллеры или инвентарь не готовы.",
                    this);
            }
            return;
        }

        try
        {
            // Сначала завершаем сетевое отображение предыдущей недели.
            result.ServerPrepareNextWeek();
            screen.ServerPrepareNextWeek();
            queue.ServerPrepareNextWeek();

            // Сбрасываем только использованное действие. Карты, раскрытия и HP
            // остаются в прежних серверных моделях.
            model.AdvanceWeek();
            inventories.ServerRefreshOwnerViews();

            int eventRoll = UnityEngine.Random.Range(1, 3);
            bool hasEvent = eventRoll == 1;
            roundHasEvent.Value = hasEvent;
            roundEventDamageRoll.Value = hasEvent
                ? UnityEngine.Random.Range(1, 4)
                : 0;

            phase.Value = BunkerPhase.RoundOneEvent;
            Debug.Log(
                "EXILE-10: неделя " + CurrentWeek +
                ": личные ходы и событие запущены. " +
                "HP, карты и история ленты сохранены.", this);
        }
        catch (System.Exception exception)
        {
            if (!weekTwoStartErrorReported)
            {
                weekTwoStartErrorReported = true;
                Debug.LogError(
                    "Неделя " + CurrentWeek +
                    " не запущена: " + exception.Message,
                    this);
            }
        }
    }

    private void OnPrologueReadyChanged(
        NetworkListEvent<ulong> change)
    {
        RefreshSessionUI();
    }

    private void OnStudyReadyChanged(
        NetworkListEvent<ulong> change)
    {
        RefreshSessionUI();
    }

    private void OnCatastropheChanged(
        int previousIndex,
        int currentIndex)
    {
        RefreshSessionUI();
    }

    private void OnRoundEventChanged(
        bool previousHasEvent,
        bool currentHasEvent)
    {
        Debug.Log(
            $"Скрытое состояние раунда обновлено. " +
            $"Событие: {currentHasEvent}. " +
            $"Урон: {RoundEventDamage}.",
            this);
    }

    private void OnRoundDamageChanged(
        int previousDamageRoll,
        int currentDamageRoll)
    {
        Debug.Log(
            $"Скрытый бросок урона раунда: {currentDamageRoll}. " +
            $"Применяемый урон: {RoundEventDamage}.",
            this);
    }

    private void OnCurrentWeekChanged(int previousWeek, int currentWeekNumber)
    {
        Debug.Log(
            $"Номер недели: {previousWeek} → {currentWeekNumber}.",
            this);

        RefreshSessionUI();
    }

    private void OnPhaseChanged(
        BunkerPhase previous,
        BunkerPhase current)
    {
        Debug.Log(
            $"Фаза сессии: {previous} → {current}.",
            this);

        RefreshSessionUI();
    }

    private void RefreshSessionUI()
    {
        bool connected = IsSpawned && IsClient;
        bool inPrologue = connected && Phase == BunkerPhase.Prologue;
        bool studying = connected && Phase == BunkerPhase.CardStudy;
        if (studying && !showedStudyStatus && studyTopBar != null)
            studyTopBar.SetStatus("Знакомство");

        showedStudyStatus = studying;

        if (prologuePanel != null)
        {
            bool showPrologue = inPrologue;

            if (prologuePanel.activeSelf != showPrologue)
                prologuePanel.SetActive(showPrologue);
        }

        if (inPrologue)
        {
            CatastropheDefinition catastrophe = SelectedCatastrophe;

            if (catastrophe != null)
            {
                var controller = prologuePanel != null
                    ? prologuePanel.GetComponent<PrologueController>()
                    : null;

                if (controller != null)
                {
                    controller.Show(catastrophe);
                }
                else
                {
                    Debug.LogError(
                        "На Prologue Panel отсутствует " +
                        "PrologueController.",
                        this);
                }
            }
        }

        bool localPrologueReady = inPrologue &&
            prologueReadyClients != null &&
            prologueReadyClients.Contains(
                NetworkManager.LocalClientId);

        if (confirmPrologueButton != null)
        {
            confirmPrologueButton.interactable =
                inPrologue && !localPrologueReady;
        }

        if (prologueReadyText != null)
        {
            prologueReadyText.text = !inPrologue
                ? ""
                : localPrologueReady
                    ? $"Вы подтвердили прелюдию. Ожидаем остальных: " +
                      $"{prologueReadyClients.Count}/{ExpectedHumans}."
                    : $"Ожидаем подтверждения участников: " +
                      $"{prologueReadyClients.Count}/{ExpectedHumans}.";
        }

        bool localReady = studying &&
            studyReadyClients != null &&
            studyReadyClients.Contains(
                NetworkManager.LocalClientId);

        if (readyForEventButton != null)
        {
            readyForEventButton.interactable =
                studying && !localReady;
        }

        if (readyForEventButtonText != null)
        {
            readyForEventButtonText.text = localReady
                ? "Готовность подтверждена"
                : "Готов к первой неделе";
        }

        if (roundProgressText == null)
            return;

        if (!connected)
        {
            roundProgressText.text = "Ожидание запуска партии.";
            return;
        }

        switch (Phase)
        {
            case BunkerPhase.Lobby:
                roundProgressText.text =
                    "Ожидание запуска партии.";
                break;

            case BunkerPhase.Prologue:
                roundProgressText.text =
                    "Прелюдия\n" +
                    "Ознакомьтесь с катастрофой.\n" +
                    $"Подтвердили: " +
                    $"{prologueReadyClients.Count}/{ExpectedHumans}";
                break;

            case BunkerPhase.Preparing:
                roundProgressText.text =
                    "Подготовка персонажей и карт…";
                break;

            case BunkerPhase.CardStudy:
                roundProgressText.text =
                    (localReady ? "Вы готовы. Ждём остальных · " : "Подтвердили готовность: ") +
                    $"{studyReadyClients.Count} из {ExpectedHumans}";
                break;

            case BunkerPhase.RoundOneEvent:
                roundProgressText.text =
                    $"Неделя {CurrentWeek} — личные ходы и событие\n" +
                    "Ожидайте своей очереди и голосования.";
                break;

            case BunkerPhase.BetweenWeeks:
                roundProgressText.text =
                    $"Неделя {CurrentWeek} — подготовка\n" +
                    "Предыдущая неделя завершена.\n" +
                    "Ожидание запуска новых личных ходов и события.";
                break;
        }
    }

    [ContextMenu("Print Session Status")]
    private void PrintSessionStatus()
    {
        if (!IsSpawned)
        {
            Debug.Log("Сессия не запущена в сети.", this);
            return;
        }

        Debug.Log(
            $"Неделя: {CurrentWeek}. " +
            $"Фаза: {Phase}. " +
            $"Сервер: {IsServer}. " +
            $"Состав зафиксирован: {HasStarted}. " +
            $"Катастрофа: {selectedCatastropheIndex.Value}. " +
            $"Событие раунда: {RoundHasEvent}. " +
            $"Скрытый урон: {RoundEventDamage}. " +
            $"Прелюдию подтвердили: " +
            $"{prologueReadyClients.Count}/{ExpectedHumans}. " +
            $"Изучили карты: " +
            $"{studyReadyClients.Count}/{ExpectedHumans}.",
            this);
    }

    public override void OnNetworkDespawn()
    {
        serverBotPersonalities = null;
        phase.OnValueChanged -= OnPhaseChanged;
        currentWeek.OnValueChanged -= OnCurrentWeekChanged;
        selectedCatastropheIndex.OnValueChanged -= OnCatastropheChanged;
        roundHasEvent.OnValueChanged -= OnRoundEventChanged;
        roundEventDamageRoll.OnValueChanged -= OnRoundDamageChanged;
        prologueReadyClients.OnListChanged -= OnPrologueReadyChanged;
        studyReadyClients.OnListChanged -= OnStudyReadyChanged;

        RefreshSessionUI();
    }

    public override void OnDestroy()
    {
        if (confirmPrologueButton != null)
        {
            confirmPrologueButton.onClick.RemoveListener(
                RequestConfirmPrologue);
        }

        if (readyForEventButton != null)
        {
            readyForEventButton.onClick.RemoveListener(
                RequestReadyForEvent);
        }

        base.OnDestroy();
    }
}