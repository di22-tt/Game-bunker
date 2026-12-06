// SOLO-01 r6 — событие или спокойная неделя
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

[RequireComponent(typeof(BunkerSession))]
[RequireComponent(typeof(LobbyParticipantRegistry))]
[RequireComponent(typeof(ServerInventoryController))]
public class RoundOneEventScreen : NetworkBehaviour
{
    [Serializable]
    private class PublicOption
    {
        public string id;
        public string text;
        public string successEffects;
        public string failureEffects;
    }

    [Serializable]
    private class PublicEvent
    {
        public string id;
        public string title;
        public string text;
        public PublicOption[] options;
    }

    [Serializable]
    private class BotRule
    {
        public int bot_order = -1;
        public string strategy;
    }

    [Serializable]
    private class BotRuleFile
    {
        public BotRule[] bots;
    }

    [Header("Content")]
    [SerializeField] private RoundEventLoader eventLoader;
    private readonly HashSet<string> usedEventIds = new(StringComparer.Ordinal);

    [Header("Panels")]
    [SerializeField] private GameObject eventPanel;
    [SerializeField] private GameObject cardsPanel;

    [Header("Texts")]
    [SerializeField] private TMP_Text eventTitleText;
    [SerializeField] private TMP_Text eventBodyText;
    [SerializeField] private TMP_Text eventStatusText;

    [Header("Options — exactly 3")]
    [SerializeField] private Button[] optionButtons;
    [SerializeField] private TMP_Text[] optionTexts;

    [Header("Top status bar")]
    [SerializeField] private TopStatusBar topStatusBar;

    [Header("Week opening presentation")]
    [SerializeField] private WeekOpeningPopup weekOpeningPopup;

    private BunkerSession session;
    private LobbyParticipantRegistry registry;
    private RoundEventChanceController chances;
    private ServerInventoryController inventories;
    private ServerExileVoteController exile;

    private const float BotDelayMinSeconds = 1f;
    private const float BotDelayMaxSeconds = 5f;

    private struct PendingBotVote
    {
        public int Option;
        public double DueAt;
    }

    private readonly Dictionary<int, PendingBotVote> pendingBotVotes = new();
    private readonly Dictionary<int, int> serverVotes = new();
    private readonly Dictionary<ulong, int> humanParticipants = new();
    private readonly List<int> botParticipants = new();
    private readonly Dictionary<int, string> strategiesByBotOrder = new();

    private UnityAction[] handlers;

    private bool attemptedToOpen;
    private bool serverVoting;
    private int serverTurn;
    private int serverMask;
    private int serverExpectedVotes;
    private int serverRevision;
    private const double NoVotingDeadline = -1.0;
    private double serverDeadline;
    private bool ServerVotingExpired => serverDeadline != NoVotingDeadline &&
        session.GameTime >= serverDeadline;

    private PublicEvent localEvent;
    private string serverEventJson;
    private int[] completedVoteCounts;
    private int completedVoteCause;
    private bool localVoting;
    private bool localCanVote;
    private bool localSubmitted;
    private bool localConfirmed;
    private int localSelectedOption = -1;
    private string localRejection = "";
    private bool localRestarted;

    // Сервер не запускает личные ходы, пока все подключённые люди
    // не закроют вступительный попап недели.
    private NetworkList<ulong> weekOpeningReadyClients;

    // UI-01: только визуальные состояния. Правила голосования не меняются.
    private static readonly Color VoteBlue = FromHex("#44A1D7");
    private static readonly Color VoteLavender = FromHex("#A096D2");
    private static readonly Color VotePink = FromHex("#F73785");
    private static readonly Color VoteMuted = FromHex("#37355D");
    private static readonly Color VoteTextDark = FromHex("#020206");
    private static readonly Color VoteTextLight = FromHex("#F0EDF8");
    private static readonly Color VoteTextSecondary = FromHex("#D5D0E5");
    private static readonly Color VoteTextSubtle = FromHex("#C2BAD9");
    private static readonly Color VoteOptionFill = FromHex("#26213F");

    private ColorBlock[] originalButtonColors;
    private Color[] originalOptionTextColors;
    private Color originalStatusTextColor;

    // UI-01 r2: видимая плашка внутри существующего EventFeedEntry.
    // Создаётся только в Play Mode и не требует новых ссылок Inspector.
    private Image voteFeedbackBackground;
    private Image voteFeedbackIcon;
    private EventVotingPopup votingPopup;
    private RoundOneResultController results;
    private static readonly Dictionary<string, Sprite> voteFeedbackIcons = new();
    private Image[] optionInnerBackgrounds = new Image[3];
    private Image[] optionLetterBackgrounds = new Image[3];
    private TMP_Text[] optionLetterBadges = new TMP_Text[3];
    private static Sprite roundedSprite;
    private static readonly Color VoteDeep = FromHex("#020206");
    private static readonly Color VoteSurface = FromHex("#1C1839");
    private static readonly Color VoteSoft = FromHex("#A775AE");

    private static Color FromHex(string hex)
    {
        return ColorUtility.TryParseHtmlString(hex, out Color result)
            ? result : Color.white;
    }
    private int localTurn;
    private int localMask;
    private int localVoteCount;
    private int localExpectedVotes;
    private int localRevision;
    private double localDeadline;
    private int displayedVotingSeconds;

    public RoundEventDefinition ServerEvent { get; private set; }
    public bool ServerEventReady { get; private set; }
    public bool ServerHasDecision { get; private set; }
    public bool ServerNoAction { get; private set; }
    public int ServerSelectedOptionIndex { get; private set; } = -1;

    public bool ServerWeekOpeningConfirmed
    {
        get
        {
            if (!IsSpawned || !IsServer ||
                session == null ||
                session.Phase != BunkerPhase.RoundOneEvent ||
                !ServerEventReady ||
                weekOpeningReadyClients == null)
            {
                return false;
            }

            foreach (ulong clientId in NetworkManager.ConnectedClientsIds)
            {
                if (!weekOpeningReadyClients.Contains(clientId))
                    return false;
            }

            return true;
        }
    }

    private void Awake()
    {
        weekOpeningReadyClients = new NetworkList<ulong>();
        session = GetComponent<BunkerSession>();
        registry = GetComponent<LobbyParticipantRegistry>();
        chances = GetComponent<RoundEventChanceController>();
        results = GetComponent<RoundOneResultController>();
        inventories = GetComponent<ServerInventoryController>();
        exile = GetComponent<ServerExileVoteController>();
        if (weekOpeningPopup == null)
            weekOpeningPopup = GetComponent<WeekOpeningPopup>();

        if (eventStatusText != null)
            originalStatusTextColor = eventStatusText.color;

        // В текущей Lobby.unity EventStatusText находится отдельным
        // элементом Content, вне EventFeedEntry. Поэтому сообщения r1
        // были визуально оторваны от кнопок голосования.
        AttachVoteFeedbackToEvent();
        BuildEventPresentation();

        if (optionButtons != null && optionButtons.Length == 3 &&
            optionTexts != null && optionTexts.Length == 3)
        {
            originalButtonColors = new ColorBlock[3];
            originalOptionTextColors = new Color[3];
            for (int i = 0; i < 3; i++)
            {
                if (optionButtons[i] != null)
                    originalButtonColors[i] = optionButtons[i].colors;
                if (optionTexts[i] != null)
                    originalOptionTextColors[i] = optionTexts[i].color;
            }
        }

        handlers = new UnityAction[3];

        if (optionButtons != null && optionButtons.Length == 3)
        {
            for (int i = 0; i < 3; i++)
            {
                int index = i;
                handlers[i] = () => RequestVote(index);

                if (optionButtons[i] != null)
                    optionButtons[i].onClick.AddListener(handlers[i]);
            }
        }

        if (eventPanel != null)
            eventPanel.SetActive(false);

        DisableButtons();
    }

    // UI-01 r3: 9-slice создаётся из белой закруглённой текстуры.
    // Рамка образуется двумя вложенными Image, а не Outline,
    // поэтому не исчезает по краям при маскировании ScrollRect.
    private static Sprite GetRoundedSprite()
    {
        if (roundedSprite != null)
            return roundedSprite;

        const int size = 64;
        const float radius = 16f;
        Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        texture.name = "UI01 Rounded Surface (runtime)";
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.filterMode = FilterMode.Bilinear;
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float px = Mathf.Abs(x + 0.5f - size * 0.5f) - (size * 0.5f - radius);
                float py = Mathf.Abs(y + 0.5f - size * 0.5f) - (size * 0.5f - radius);
                float distance = Mathf.Sqrt(Mathf.Max(px, 0) * Mathf.Max(px, 0) +
                    Mathf.Max(py, 0) * Mathf.Max(py, 0)) +
                    Mathf.Min(Mathf.Max(px, py), 0) - radius;
                byte alpha = (byte)Mathf.RoundToInt(255f * Mathf.Clamp01(0.5f - distance));
                pixels[y * size + x] = new Color32(255, 255, 255, alpha);
            }
        }
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        roundedSprite = Sprite.Create(texture, new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect,
            new Vector4(18, 18, 18, 18));
        roundedSprite.name = "UI01 Rounded Sliced (runtime)";
        return roundedSprite;
    }

    private static void FillRect(RectTransform rect, float inset)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(inset, inset);
        rect.offsetMax = new Vector2(-inset, -inset);
    }

    private static Image AddSurface(Transform parent, string name, Color color,
        float inset, bool firstSibling)
    {
        var item = new GameObject(name, typeof(RectTransform), typeof(Image));
        RectTransform rect = (RectTransform)item.transform;
        rect.SetParent(parent, false);
        FillRect(rect, inset);
        if (firstSibling) rect.SetAsFirstSibling();
        Image image = item.GetComponent<Image>();
        image.sprite = GetRoundedSprite();
        image.type = Image.Type.Sliced;
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    private void AttachVoteFeedbackToEvent()
    {
        if (eventPanel == null || eventStatusText == null)
            return;
        RectTransform eventRect = eventPanel.GetComponent<RectTransform>();
        RectTransform statusRect = eventStatusText.rectTransform;
        if (eventRect == null || statusRect == null)
            return;

        // Общая тема периодически перекрашивает объекты с Panel и Feed
        // в имени. Рамку, фон и иконку здесь оформляет само голосование.
        const string feedbackName = "EventVoteStatus";
        Transform existing = eventRect.Find(feedbackName) ?? eventRect.Find("VoteFeedbackPanel");
        GameObject feedback;
        if (existing == null)
        {
            feedback = new GameObject(feedbackName, typeof(RectTransform),
                typeof(Image), typeof(LayoutElement));
            feedback.transform.SetParent(eventRect, false);
        }
        else
        {
            feedback = existing.gameObject;
            feedback.name = feedbackName;
        }

        RectTransform feedbackRect = feedback.GetComponent<RectTransform>();
        if (feedbackRect != null)
        {
            feedbackRect.anchorMin = new Vector2(0f, 1f);
            feedbackRect.anchorMax = new Vector2(1f, 1f);
            feedbackRect.pivot = new Vector2(0.5f, 1f);
            feedbackRect.anchoredPosition = Vector2.zero;
            feedbackRect.sizeDelta = new Vector2(0f, 94f);
        }
        feedback.transform.SetAsLastSibling();

        // Не используем Outline: при работе с ScrollRect края обрезались.
        Outline oldOutline = feedback.GetComponent<Outline>();
        if (oldOutline != null)
            oldOutline.enabled = false;
        voteFeedbackBackground = feedback.GetComponent<Image>();
        if (voteFeedbackBackground == null)
            voteFeedbackBackground = feedback.AddComponent<Image>();
        voteFeedbackBackground.sprite = GetRoundedSprite();
        voteFeedbackBackground.type = Image.Type.Sliced;
        voteFeedbackBackground.color = VoteBlue;
        voteFeedbackBackground.raycastTarget = false;

        const string fillName = "EventVoteStatusFill";
        Transform inner = feedback.transform.Find(fillName) ?? feedback.transform.Find("VoteFeedbackInner");
        Image feedbackInner = inner != null
            ? inner.GetComponent<Image>()
            : AddSurface(feedback.transform, fillName, VoteSurface, 2f, true);
        if (feedbackInner != null)
        {
            feedbackInner.name = fillName;
            feedbackInner.color = VoteSurface;
        }

        const string iconName = "EventVoteStatusIcon";
        Transform iconTransform = feedback.transform.Find(iconName) ?? feedback.transform.Find("VoteFeedbackIcon");
        if (iconTransform == null)
        {
            GameObject iconObject = new GameObject(iconName,
                typeof(RectTransform), typeof(Image));
            iconObject.transform.SetParent(feedback.transform, false);
            iconTransform = iconObject.transform;
        }
        iconTransform.name = iconName;
        voteFeedbackIcon = iconTransform.GetComponent<Image>();
        RectTransform iconRect = (RectTransform)iconTransform;
        iconRect.anchorMin = new Vector2(0f, 0.5f);
        iconRect.anchorMax = new Vector2(0f, 0.5f);
        iconRect.pivot = new Vector2(0f, 0.5f);
        iconRect.anchoredPosition = new Vector2(18f, 0f);
        iconRect.sizeDelta = new Vector2(30f, 30f);
        voteFeedbackIcon.preserveAspect = true;
        voteFeedbackIcon.raycastTarget = false;
        voteFeedbackIcon.color = Color.white;

        LayoutElement layout = feedback.GetComponent<LayoutElement>();
        if (layout == null) layout = feedback.AddComponent<LayoutElement>();
        layout.minHeight = 94f;
        layout.preferredHeight = 94f;
        layout.flexibleHeight = 0f;

        // Родительский Content уже раскладывает элементы ленты. Размер
        // EventFeedEntry должен определяться суммой дочерних блоков, а не
        // жёсткими 640 px: иначе LayoutGroup растягивает пустые области.
        LayoutElement eventLayout = eventPanel.GetComponent<LayoutElement>();
        if (eventLayout != null)
        {
            eventLayout.minHeight = -1f;
            eventLayout.preferredHeight = -1f;
            eventLayout.flexibleHeight = 0f;
        }

        // Текст живёт поверх внутренней заливки, не становится частью layout.
        statusRect.SetParent(feedback.transform, false);
        FillRect(statusRect, 14f);
        statusRect.offsetMin = new Vector2(64f, 12f);
        statusRect.offsetMax = new Vector2(-22f, -12f);
        LayoutElement statusLayout = eventStatusText.GetComponent<LayoutElement>();
        if (statusLayout != null) statusLayout.ignoreLayout = true;
        eventStatusText.raycastTarget = false;
        eventStatusText.enableAutoSizing = false;
        eventStatusText.fontSize = 18f;
        eventStatusText.richText = true;
        eventStatusText.alignment = TextAlignmentOptions.MidlineLeft;
        eventStatusText.textWrappingMode = TextWrappingModes.Normal;
        eventStatusText.overflowMode = TextOverflowModes.Truncate;
    }

    private static TMP_Text CreateBadge(TMP_Text source, Transform parent,
        string name, float left, float right, float top, float bottom,
        TextAlignmentOptions align, float size)
    {
        GameObject go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
        RectTransform rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        rect.anchorMin = new Vector2(left, bottom);
        rect.anchorMax = new Vector2(right, top);
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        TMP_Text label = go.GetComponent<TMP_Text>();
        label.font = source.font;
        label.fontSharedMaterial = source.fontSharedMaterial;
        label.fontSize = size;
        label.fontStyle = FontStyles.Bold;
        label.alignment = align;
        label.enableAutoSizing = false;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.overflowMode = TextOverflowModes.Truncate;
        label.raycastTarget = false;
        return label;
    }

    private void BuildEventPresentation()
    {
        if (eventPanel == null || optionButtons == null || optionTexts == null ||
            optionButtons.Length != 3 || optionTexts.Length != 3)
            return;

        // Заголовок и описание имеют разную роль и размер.
        if (eventTitleText != null)
        {
            eventTitleText.enableAutoSizing = false;
            eventTitleText.fontSize = 27f;
            eventTitleText.fontStyle = FontStyles.Bold;
            eventTitleText.color = VoteTextLight;
            eventTitleText.characterSpacing = 0f;
            eventTitleText.alignment = TextAlignmentOptions.MidlineLeft;
            eventTitleText.overflowMode = TextOverflowModes.Overflow;
            LayoutElement titleLayout = eventTitleText.GetComponent<LayoutElement>();
            if (titleLayout != null)
            {
                titleLayout.minHeight = 44f;
                titleLayout.preferredHeight = -1f;
                titleLayout.flexibleHeight = 0f;
            }
        }
        if (eventBodyText != null)
        {
            eventBodyText.enableAutoSizing = false;
            // Суть события — первая информация, которую игрок должен прочесть.
            // Не уменьшаем текст до размера служебной подписи.
            eventBodyText.fontSize = 23f;
            eventBodyText.fontStyle = FontStyles.Normal;
            eventBodyText.color = VoteTextLight;
            eventBodyText.textWrappingMode = TextWrappingModes.Normal;
            eventBodyText.lineSpacing = 5f;
            eventBodyText.alignment = TextAlignmentOptions.TopLeft;
            eventBodyText.overflowMode = TextOverflowModes.Overflow;
            LayoutElement bodyLayout = eventBodyText.GetComponent<LayoutElement>();
            if (bodyLayout != null)
            {
                bodyLayout.minHeight = 90f;
                bodyLayout.preferredHeight = -1f;
                bodyLayout.flexibleHeight = 0f;
            }
        }
        // Правило вертикальной раскладки: контент определяет высоту.
        // Прежний ChildForceExpandHeight растягивал пустое место между
        // описанием и вариантами, а минимум 640 px усугублял проблему.
        VerticalLayoutGroup eventGroup = eventPanel.GetComponent<VerticalLayoutGroup>();
        if (eventGroup != null)
        {
            eventGroup.padding = new RectOffset(24, 24, 22, 22);
            eventGroup.spacing = 12f;
            eventGroup.childControlHeight = true;
            eventGroup.childForceExpandHeight = false;
            eventGroup.childControlWidth = true;
            eventGroup.childForceExpandWidth = true;
        }

        Image eventImage = eventPanel.GetComponent<Image>();
        if (eventImage != null)
        {
            eventImage.sprite = GetRoundedSprite();
            eventImage.type = Image.Type.Sliced;
            eventImage.color = VoteSurface;
        }
        for (int i = 0; i < 3; i++)
        {
            if (optionButtons[i] == null || optionTexts[i] == null)
                continue;
            Button button = optionButtons[i];
            Image outer = button.GetComponent<Image>();
            if (outer == null) continue;
            outer.sprite = GetRoundedSprite();
            outer.type = Image.Type.Sliced;
            // Selectable tint задаёт рамку; белый Image не умножает цвет дважды.
            outer.color = Color.white;

            Transform existing = button.transform.Find("UI01OptionFill");
            optionInnerBackgrounds[i] = existing != null
                ? existing.GetComponent<Image>()
                : AddSurface(button.transform, "UI01OptionFill", VoteOptionFill, 2f, true);
            optionInnerBackgrounds[i].color = VoteOptionFill;

            TMP_Text text = optionTexts[i];
            RectTransform body = text.rectTransform;
            body.anchorMin = Vector2.zero;
            body.anchorMax = Vector2.one;
            body.offsetMin = new Vector2(92f, 12f);
            body.offsetMax = new Vector2(-24f, -12f);
            text.alignment = TextAlignmentOptions.MidlineLeft;
            text.fontSize = 19f;
            text.fontStyle = FontStyles.Normal;
            text.enableAutoSizing = false;
            text.textWrappingMode = TextWrappingModes.Normal;
            text.overflowMode = TextOverflowModes.Truncate;
            text.raycastTarget = false;

            // Левый буквенный маркер отделён от описания.
            string letter = i == 0 ? "А" : i == 1 ? "Б" : "В";
            optionLetterBackgrounds[i] = AddSurface(button.transform,
                "UI01LetterBackground", VoteMuted, 0f, false);
            RectTransform letterBg = optionLetterBackgrounds[i].rectTransform;
            letterBg.anchorMin = letterBg.anchorMax = new Vector2(0f, 0.5f);
            letterBg.sizeDelta = new Vector2(42f, 46f);
            letterBg.anchoredPosition = new Vector2(37f, 0f);
            letterBg.SetSiblingIndex(Mathf.Min(1, button.transform.childCount - 1));

            optionLetterBadges[i] = CreateBadge(text, button.transform,
                "UI01OptionLetter", 0f, 0f, 0f, 0f,
                TextAlignmentOptions.Center, 22f);
            RectTransform letterRect = optionLetterBadges[i].rectTransform;
            letterRect.anchorMin = new Vector2(0f, 0.5f);
            letterRect.anchorMax = new Vector2(0f, 0.5f);
            letterRect.sizeDelta = new Vector2(42f, 46f);
            letterRect.anchoredPosition = new Vector2(37f, 0f);
            optionLetterBadges[i].text = letter;
            optionLetterBadges[i].color = VoteBlue;

            LayoutElement optionLayout = button.GetComponent<LayoutElement>();
            if (optionLayout == null) optionLayout = button.gameObject.AddComponent<LayoutElement>();
            optionLayout.minHeight = 94f;
            optionLayout.preferredHeight = 94f;
            optionLayout.flexibleHeight = 0f;
        }
    }

    private void SetFeedbackAppearance(Color accent, string iconId)
    {
        if (voteFeedbackBackground != null)
            voteFeedbackBackground.color = accent;
        if (voteFeedbackIcon != null)
            voteFeedbackIcon.sprite = LoadVoteFeedbackIcon(iconId);
    }

    private static Sprite LoadVoteFeedbackIcon(string id)
    {
        if (voteFeedbackIcons.TryGetValue(id, out Sprite cached))
            return cached;

        Texture2D texture = Resources.Load<Texture2D>(
            "UI/VoteIcons/" + id);
        if (texture == null)
            return null;

        Sprite sprite = Sprite.Create(texture,
            new Rect(0f, 0f, texture.width, texture.height),
            new Vector2(0.5f, 0.5f), 100f);
        voteFeedbackIcons[id] = sprite;
        return sprite;
    }

    public override void OnNetworkSpawn()
    {
        usedEventIds.Clear();
        ResetState();

        if (eventPanel != null)
            eventPanel.SetActive(false);

        DisableButtons();

        if (!Configured())
            Debug.LogError(
                "RoundOneEventScreen: проверьте ссылки UI.",
                this);

        if (chances == null)
            Debug.LogError(
                "Не найден RoundEventChanceController.",
                this);
    }

    private void Update()
    {
        if (!IsSpawned)
            return;

        if (IsServer && !session.IsPaused)
        {
            if (!attemptedToOpen &&
                session.Phase == BunkerPhase.RoundOneEvent)
            {
                attemptedToOpen = true;
                OpenServerEvent();
            }

            if (serverVoting && EnsureCurrentSnapshot())
            {
                SubmitDueBotVotes();
                if (serverVoting && (ServerVotingExpired || AllServerVotesReceived()))
                {
                    ResolveServerTurn();
                }
            }
        }

        if (IsClient && localVoting && localDeadline != NoVotingDeadline &&
            GetLocalVotingSeconds() != displayedVotingSeconds)
            RefreshVotingUI();
    }

    private void RefreshTopStatus(int seconds)
    {
        if (topStatusBar == null)
            return;

        string status = !localCanVote
            ? "Наблюдение за голосованием"
            : localConfirmed
                ? "Голос принят"
                : localSubmitted
                    ? "Отправка голоса…"
                    : localSelectedOption >= 0
                        ? "Нажмите ещё раз для голоса"
                        : "Голосование: выберите вариант";

        topStatusBar.SetStatus(status + (localDeadline == NoVotingDeadline
            ? " · Без таймера" : $" · {seconds} сек."));
    }

    private void LoadBotStrategies()
    {
        string path = Path.Combine(
            Application.streamingAssetsPath,
            "Content",
            "Bots",
            "bot_voting.json");

        if (!File.Exists(path))
        {
            throw new InvalidOperationException(
                "Не найден файл стратегий ботов:\n" + path);
        }

        string json = File.ReadAllText(path, Encoding.UTF8);

        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException(
                "bot_voting.json пуст.");
        }

        var file = JsonUtility.FromJson<BotRuleFile>(json);

        if (file == null ||
            file.bots == null ||
            file.bots.Length < 1 ||
            file.bots.Length > LobbyParticipantRegistry.MaximumBots)
        {
            throw new InvalidOperationException(
                $"bot_voting.json: нужны от 1 до {LobbyParticipantRegistry.MaximumBots} записей bots.");
        }

        strategiesByBotOrder.Clear();

        foreach (var rule in file.bots)
        {
            if (rule == null ||
                rule.bot_order < 0 ||
                rule.bot_order >= file.bots.Length ||
                strategiesByBotOrder.ContainsKey(rule.bot_order))
            {
                throw new InvalidOperationException(
                    "bot_voting.json: неверный или повторный bot_order.");
            }

            if (rule.strategy != "highest_chance" &&
                rule.strategy != "random_available" &&
                rule.strategy != "first_available" &&
                rule.strategy != "last_available")
            {
                throw new InvalidOperationException(
                    "Неизвестная стратегия бота: " + rule.strategy);
            }

            strategiesByBotOrder.Add(rule.bot_order, rule.strategy);
        }

        Debug.Log(
            "Загружены общие стратегии голосования ботов. " +
            "Привязки к event_id нет.",
            this);
    }

    private void OpenServerEvent()
    {
        try
        {
            weekOpeningReadyClients.Clear();

            RoundEventDefinition definition = null;
            if (session.RoundHasEvent && (eventLoader == null || !eventLoader.TryLoad(out definition, usedEventIds)))
                throw new InvalidOperationException("Событие не загружено.");

            ServerEvent = definition;
            if (definition == null)
            {
                if (session.RoundHasEvent)
                    session.ServerUseCalmWeekFallback();
                ServerEventReady = true;
                ShowCalmWeekRpc(session.CurrentWeek);
                return;
            }

            if (!registry.TryGetServerSnapshot(out var records) ||
                records.Length != LobbyParticipantRegistry.TotalParticipants)
            {
                throw new InvalidOperationException(
                    $"Нужны {LobbyParticipantRegistry.TotalParticipants} персонажей.");
            }

            botParticipants.Clear();

            foreach (var participant in records)
            {
                if (participant.Kind ==
                    LobbyParticipantRegistry.ParticipantKind.Bot)
                {
                    botParticipants.Add(participant.ParticipantId);
                }
            }

            botParticipants.Sort();

            if (botParticipants.Count > 0)
                LoadBotStrategies();

            var payload = new PublicEvent
            {
                id = definition.id,
                title = definition.title,
                text = definition.description,
                options = new PublicOption[3]
            };

            for (int i = 0; i < 3; i++)
            {
                payload.options[i] = new PublicOption
                {
                    id = definition.options[i].id,
                    text = definition.options[i].text,
                    successEffects = RoundEventEffects.Describe(session.PreviewEventEffects(definition, i, true)),
                    failureEffects = RoundEventEffects.Describe(session.PreviewEventEffects(definition, i, false))
                };
            }

            usedEventIds.Add(definition.id);
            ServerEventReady = true;
            serverEventJson = JsonUtility.ToJson(payload);
            ShowEventRpc(session.CurrentWeek, serverEventJson);
        }
        catch (Exception exception)
        {
            ServerEventReady = false;
            FailEvent(exception.Message);
        }
    }

    public bool StartVotingFromServer()
    {
        var queue = GetComponent<ServerPersonalTurnQueue>();

        if (!IsSpawned ||
            !IsServer ||
            !ServerEventReady ||
            ServerHasDecision ||
            serverVoting ||
            serverTurn != 0 ||
            session.Phase != BunkerPhase.RoundOneEvent ||
            queue == null ||
            !queue.ServerFinished)
        {
            return false;
        }

        if (!session.RoundHasEvent)
        {
            CompleteServerVoting(-1, true, new int[3], 3);
            return true;
        }

        if (chances == null)
        {
            FailEvent("Не найден компонент расчёта шансов.");
            return false;
        }

        if (!chances.TryPrepareForVoting(out string reason))
        {
            FailEvent(reason);
            return false;
        }

        if (chances.AvailableMask == 0)
        {
            CompleteServerVoting(-1, true, new int[3], 2);
            return true;
        }

        BeginServerTurn(1, chances.AvailableMask, false);
        return serverVoting;
    }

    private bool EnsureCurrentSnapshot()
    {
        if (!chances.TryRefreshSnapshot(
                out bool changed, out string reason))
        {
            FailEvent(reason);
            return false;
        }

        if (!changed)
            return true;

        int mask = serverTurn == 1
            ? chances.AvailableMask
            : serverMask & chances.AvailableMask;

        if (mask == 0)
        {
            CompleteServerVoting(-1, true, new int[3], 2);
        }
        else
        {
            BeginServerTurn(serverTurn, mask, true);
        }

        return false;
    }

    private int SelectBotOption(string strategy, int mask)
    {
        var available = new List<int>();
        var leaders = new List<int>();
        int maximum = -1;

        for (int i = 0; i < 3; i++)
        {
            if ((mask & (1 << i)) == 0)
                continue;

            if (!chances.TryGetServerResult(i, out var result) ||
                !result.IsAvailable)
            {
                throw new InvalidOperationException(
                    "Нет публичного снимка доступного варианта.");
            }

            available.Add(i);

            if (result.ChancePercent > maximum)
            {
                maximum = result.ChancePercent;
                leaders.Clear();
                leaders.Add(i);
            }
            else if (result.ChancePercent == maximum)
            {
                leaders.Add(i);
            }
        }

        if (available.Count == 0)
        {
            throw new InvalidOperationException(
                "Нет доступных вариантов для голосования бота.");
        }

        switch (strategy)
        {
            case "highest_chance":
                return leaders[
                    UnityEngine.Random.Range(0, leaders.Count)];

            case "random_available":
                return available[
                    UnityEngine.Random.Range(0, available.Count)];

            case "first_available":
                return available[0];

            case "last_available":
                return available[available.Count - 1];

            default:
                throw new InvalidOperationException(
                    "Неизвестная стратегия: " + strategy);
        }
    }

    private void BeginServerTurn(int turn, int mask, bool restarted)
    {
        try
        {
            serverVoting = false;
            serverTurn = turn;
            serverMask = mask;
            serverVotes.Clear();
            pendingBotVotes.Clear();
            humanParticipants.Clear();
            serverRevision++;

            if (!registry.TryGetServerSnapshot(out var records) ||
                !inventories.TryGetServerHealthModel(out var health) ||
                exile == null || !exile.IsSpawned)
            {
                throw new InvalidOperationException(
                    "Не готовы состав, модель HP или сервер изгнания.");
            }

            foreach (var participant in records)
            {
                if (!CanVoteForEvent(participant.ParticipantId, health) ||
                    participant.Kind !=
                        LobbyParticipantRegistry.ParticipantKind.Human ||
                    !participant.IsConnected ||
                    !participant.OwnerClientId.HasValue ||
                    !NetworkManager.ConnectedClients.ContainsKey(
                        participant.OwnerClientId.Value))
                {
                    continue;
                }

                humanParticipants.Add(
                    participant.OwnerClientId.Value,
                    participant.ParticipantId);
            }

            int votingBots = 0;

            for (int botOrder = 0;
                 botOrder < botParticipants.Count;
                 botOrder++)
            {
                int participantId = botParticipants[botOrder];
                if (!CanVoteForEvent(participantId, health))
                    continue;

                ScheduleEventBot(participantId, botOrder);
                votingBots++;
            }

            serverExpectedVotes = humanParticipants.Count + votingBots;

            if (serverExpectedVotes == 0)
            {
                CompleteServerVoting(-1, true, new int[3], 2);
                return;
            }

            serverDeadline = session.PlayerTimersEnabled
                ? session.GameTime + (turn == 1 ? 90.0 : 60.0)
                : NoVotingDeadline;

            serverVoting = true;

            BeginVotingRpc(
                turn,
                mask,
                serverDeadline,
                serverVotes.Count,
                serverExpectedVotes,
                serverRevision,
                restarted,
                string.Join(",", humanParticipants.Keys));
        }
        catch (Exception exception)
        {
            FailEvent(exception.Message);
        }
    }

    private void ScheduleEventBot(int participantId, int botOrder)
    {
        string strategy = strategiesByBotOrder.Count == 0 ? "highest_chance"
            : strategiesByBotOrder[botOrder % strategiesByBotOrder.Count];
        int selected = SelectBotOption(strategy, serverMask);

        // Характер влияет только на выбор из уже публичных
        // доступных вариантов. Старый JSON остаётся базовой
        // стратегией, а при ошибке используется прежнее решение.
        var publicChances = new int[3];
        bool chanceSnapshotValid = true;
        for (int i = 0; i < 3; i++)
        {
            if ((serverMask & (1 << i)) == 0)
            {
                publicChances[i] = -1;
                continue;
            }

            if (!chances.TryGetServerResult(i, out var chance) ||
                !chance.IsAvailable)
            {
                chanceSnapshotValid = false;
                break;
            }

            publicChances[i] = chance.ChancePercent;
        }

        if (chanceSnapshotValid &&
            session.ServerTrySelectBotEventOption(
                participantId, serverMask, publicChances, selected,
                out int personalityChoice))
        {
            selected = personalityChoice;
        }
        else
        {
            // Не ломаем голосование, если характер недоступен.
            Debug.LogWarning(
                $"BOT-PERSONA-01: бот #{participantId} " +
                "использует исходную стратегию голосования.", this);
        }

        pendingBotVotes.Add(participantId, new PendingBotVote
        {
            Option = selected,
            DueAt = session.GameTime +
                UnityEngine.Random.Range(
                    BotDelayMinSeconds, BotDelayMaxSeconds)
        });
    }

    internal void ServerReplaceVoter(ulong former, int participant)
    {
        weekOpeningReadyClients.Remove(former);
        botParticipants.Add(participant);
        botParticipants.Sort();
        if (serverVoting && humanParticipants.Remove(former) && !serverVotes.ContainsKey(participant))
            ScheduleEventBot(participant, botParticipants.IndexOf(participant));
    }

    internal void ServerRestoreClient(ulong client, ulong former, int participant)
    {
        bool sawOpening = weekOpeningReadyClients.Contains(former);
        if (sawOpening)
        {
            weekOpeningReadyClients.Remove(former);
            weekOpeningReadyClients.Add(client);
        }

        if (humanParticipants.Remove(former))
            humanParticipants.Add(client, participant);

        if (!ServerEventReady || session.Phase != BunkerPhase.RoundOneEvent)
            return;

        int week = session.CurrentWeek;
        if (session.RoundHasEvent)
            ShowEventRpc(week, serverEventJson, !sawOpening, RpcTarget.Single(client, RpcTargetUse.Temp));
        else
            ShowCalmWeekRpc(week, !sawOpening, RpcTarget.Single(client, RpcTargetUse.Temp));

        if (serverVoting)
        {
            BeginVotingRpc(serverTurn, serverMask, serverDeadline, serverVotes.Count, serverExpectedVotes,
                serverRevision, false, string.Join(",", humanParticipants.Keys), RpcTarget.Single(client, RpcTargetUse.Temp));

            if (serverVotes.TryGetValue(participant, out int choice))
                ReplyToVote(client, serverRevision, choice, true, "");
        }
        else if (ServerHasDecision && completedVoteCounts != null)
        {
            FinishVotingRpc(ServerSelectedOptionIndex, ServerNoAction, completedVoteCounts[0], completedVoteCounts[1],
                completedVoteCounts[2], completedVoteCause, RpcTarget.Single(client, RpcTargetUse.Temp));
        }
    }

    // Отложенные голоса применяются только сервером и только
    // в текущем туре. При повторном голосовании очередь очищается.
    private void SubmitDueBotVotes()
    {
        if (!serverVoting || pendingBotVotes.Count == 0)
            return;

        double now = session.GameTime;
        var due = new List<int>();
        foreach (var pair in pendingBotVotes)
        {
            if (pair.Value.DueAt <= now)
                due.Add(pair.Key);
        }

        if (due.Count == 0)
            return;

        due.Sort();
        foreach (int participantId in due)
        {
            if (!pendingBotVotes.TryGetValue(
                    participantId, out PendingBotVote vote))
                continue;

            pendingBotVotes.Remove(participantId);
            if (!inventories.TryGetServerHealthModel(out var health) ||
                !CanVoteForEvent(participantId, health) ||
                serverVotes.ContainsKey(participantId))
                continue;

            serverVotes.Add(participantId, vote.Option);
            Debug.Log(
                $"BOT-DELAY-01: бот #{participantId} проголосовал " +
                $"за вариант {ServerEvent.options[vote.Option].id}.", this);
            UpdateVoteCountRpc(serverRevision, serverVotes.Count, serverExpectedVotes);
        }
    }

    private bool AllServerVotesReceived()
    {
        if (serverDeadline != NoVotingDeadline)
            return serverVotes.Count >= serverExpectedVotes;

        if (!inventories.TryGetServerHealthModel(out var health))
            return false;

        // Уже принятые голоса остаются в подсчёте при отключении игрока.
        int expected = serverVotes.Count;
        foreach (var participant in humanParticipants)
        {
            if (!serverVotes.ContainsKey(participant.Value) &&
                NetworkManager.ConnectedClients.ContainsKey(participant.Key) &&
                CanVoteForEvent(participant.Value, health))
            {
                expected++;
            }
        }

        foreach (int participantId in pendingBotVotes.Keys)
        {
            if (CanVoteForEvent(participantId, health))
                expected++;
        }

        if (serverExpectedVotes != expected)
        {
            serverExpectedVotes = expected;
            UpdateVoteCountRpc(serverRevision, serverVotes.Count, expected);
        }

        return serverVotes.Count == expected;
    }

    private bool CanVoteForEvent(int participantId, BunkerHealthModel health)
    {
        return health != null && health.IsAlive(participantId) &&
               exile != null && !exile.ServerIsExiled(participantId);
    }

    private static bool IsEligibleClient(string clientIds, ulong clientId)
    {
        if (string.IsNullOrEmpty(clientIds))
            return false;

        foreach (string value in clientIds.Split(','))
        {
            if (ulong.TryParse(value, out ulong parsed) && parsed == clientId)
                return true;
        }

        return false;
    }

    private void RequestVote(int index)
    {
        if (!IsSpawned ||
            !IsClient ||
            index < 0 ||
            index >= 3 ||
            !localVoting ||
            session.IsPaused ||
            !localCanVote ||
            localSubmitted ||
            (localDeadline != NoVotingDeadline && GetLocalVotingSeconds() == 0) ||
            (localMask & (1 << index)) == 0)
        {
            return;
        }

        bool confirmSelection = localSelectedOption == index;
        localSelectedOption = index;
        localSubmitted = confirmSelection;
        localRejection = "";
        RefreshVotingUI();
        if (confirmSelection)
            SubmitVoteRpc(localRevision, index);
    }

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Everyone)]
    private void SubmitVoteRpc(
        int revision,
        int index,
        RpcParams rpcParams = default)
    {
        if (!IsServer)
            return;

        ulong sender = rpcParams.Receive.SenderClientId;
        // Сетевая ошибка или новый тур не должны подтверждать старый голос.
        if (session.IsPaused || !serverVoting ||
            session.Phase != BunkerPhase.RoundOneEvent)
        {
            ReplyToVote(sender, revision, index, false,
                "Голосование уже завершилось.");
            return;
        }

        if (!EnsureCurrentSnapshot())
        {
            ReplyToVote(sender, revision, index, false,
                "Условия изменились. Дождитесь обновления тура.");
            return;
        }

        if (revision != serverRevision)
        {
            ReplyToVote(sender, revision, index, false,
                "Начался другой тур. Выберите вариант заново.");
            return;
        }

        if (!NetworkManager.ConnectedClients.ContainsKey(sender) ||
            !humanParticipants.TryGetValue(sender, out int id))
        {
            ReplyToVote(sender, revision, index, false,
                "У вас нет права голоса в этом туре.");
            return;
        }

        if (serverVotes.TryGetValue(id, out int previousIndex))
        {
            // Повторный сетевой запрос не создаёт дополнительный голос.
            ReplyToVote(sender, revision, previousIndex, true, "");
            return;
        }

        if (index < 0 || index >= 3 ||
            (serverMask & (1 << index)) == 0)
        {
            ReplyToVote(sender, revision, index, false,
                "Этот вариант недоступен в текущем туре.");
            return;
        }

        if (ServerVotingExpired)
        {
            ReplyToVote(sender, revision, index, false,
                "Время голосования истекло.");
            return;
        }

        if (!inventories.TryGetServerHealthModel(out var health) ||
            !CanVoteForEvent(id, health))
        {
            ReplyToVote(sender, revision, index, false,
                "Этот персонаж больше не может голосовать за событие.");
            return;
        }

        serverVotes.Add(id, index);
        Debug.Log(
            $"UI-01: голос человека #{id} принят: " +
            $"тур {serverTurn}, вариант {ServerEvent.options[index].id}.", this);

        // Персональное подтверждение отправляем до общего подсчёта,
        // иначе последний проголосовавший может увидеть только итог.
        ReplyToVote(sender, revision, index, true, "");
        UpdateVoteCountRpc(serverRevision, serverVotes.Count, serverExpectedVotes);

        if (AllServerVotesReceived())
            ResolveServerTurn();
    }

    private void ReplyToVote(
        ulong clientId, int revision, int index,
        bool accepted, string reason)
    {
        if (!NetworkManager.ConnectedClients.ContainsKey(clientId))
            return;

        VoteReceiptRpc(revision, index, accepted, reason,
            RpcTarget.Single(clientId, RpcTargetUse.Temp));
    }

    [Rpc(SendTo.SpecifiedInParams)]
    private void VoteReceiptRpc(
        int revision, int index, bool accepted, string reason,
        RpcParams rpcParams = default)
    {
        if (!FromServer(rpcParams) ||
            !localVoting || revision != localRevision)
            return;

        if (accepted)
        {
            localConfirmed = true;
            localSubmitted = true;
            localSelectedOption = index;
            localRejection = "";
        }
        else
        {
            localSubmitted = false;
            localConfirmed = false;
            localSelectedOption = -1;
            localRejection = string.IsNullOrEmpty(reason)
                ? "Сервер отклонил голос." : reason;
        }

        RefreshVotingUI();
    }

    private void ResolveServerTurn()
    {
        if (!serverVoting)
            return;

        serverVoting = false;
        pendingBotVotes.Clear();

        int[] counts = new int[3];

        foreach (int index in serverVotes.Values)
            counts[index]++;

        int maximum = -1;
        int mask = 0;
        int leaders = 0;
        int winner = -1;

        for (int i = 0; i < 3; i++)
        {
            if ((serverMask & (1 << i)) == 0)
                continue;

            if (counts[i] > maximum)
            {
                maximum = counts[i];
                mask = 1 << i;
                leaders = 1;
                winner = i;
            }
            else if (counts[i] == maximum)
            {
                mask |= 1 << i;
                leaders++;
            }
        }

        if (maximum > 0 && leaders == 1)
        {
            CompleteServerVoting(winner, false, counts, 0);
            return;
        }

        if (serverTurn == 1)
        {
            BeginServerTurn(
                2,
                maximum > 0 ? mask : serverMask,
                false);
            return;
        }

        CompleteServerVoting(-1, true, counts, 1);
    }

    private void CompleteServerVoting(
        int selected,
        bool noAction,
        int[] counts,
        int cause)
    {
        serverVoting = false;
        ServerHasDecision = true;
        ServerNoAction = noAction;
        ServerSelectedOptionIndex = selected;
        completedVoteCounts = counts;
        completedVoteCause = cause;

        FinishVotingRpc(
            selected,
            noAction,
            counts[0],
            counts[1],
            counts[2],
            cause);
    }

    private void FailEvent(string reason)
    {
        serverVoting = false;
        Debug.LogError(
            "Событие остановлено:\n" + reason,
            this);

        ShowErrorRpc();
    }

    [Rpc(SendTo.ClientsAndHost, AllowTargetOverride = true)]
    private void ShowCalmWeekRpc(int week, bool showOpening = true, RpcParams rpcParams = default)
    {
        if (!FromServer(rpcParams))
            return;

        if (showOpening)
            QueueWeekOpening(week, null);
        else
            DisplayWeek(week, null);
    }

    public void ConfirmWeekOpening()
    {
        if (!IsSpawned || !IsClient ||
            session == null ||
            session.Phase != BunkerPhase.RoundOneEvent ||
            weekOpeningReadyClients.Contains(NetworkManager.LocalClientId))
        {
            return;
        }

        ConfirmWeekOpeningServerRpc(session.CurrentWeek);
    }

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Everyone)]
    private void ConfirmWeekOpeningServerRpc(
        int week,
        RpcParams rpcParams = default)
    {
        if (!IsServer || session == null ||
            session.Phase != BunkerPhase.RoundOneEvent ||
            session.CurrentWeek != week ||
            !ServerEventReady)
        {
            return;
        }

        ulong senderId = rpcParams.Receive.SenderClientId;
        if (!NetworkManager.ConnectedClients.ContainsKey(senderId))
            return;

        if (!weekOpeningReadyClients.Contains(senderId))
            weekOpeningReadyClients.Add(senderId);
    }

    [Rpc(SendTo.ClientsAndHost, AllowTargetOverride = true)]
    private void ShowEventRpc(int week, string json, bool showOpening = true, RpcParams rpcParams = default)
    {
        if (!FromServer(rpcParams) || !Configured())
            return;

        localEvent = JsonUtility.FromJson<PublicEvent>(json);
        if (localEvent?.options == null || localEvent.options.Length != 3)
            return;

        if (showOpening)
            QueueWeekOpening(week, localEvent);
        else
            DisplayWeek(week, localEvent);
    }

    private void QueueWeekOpening(int week, PublicEvent incident)
    {
        if (eventPanel != null)
            eventPanel.SetActive(false);
        if (cardsPanel != null)
            cardsPanel.SetActive(false);
        if (topStatusBar != null)
            topStatusBar.SetStatus("Обстановка недели");

        results.QueuePopup(closed =>
        {
            void Complete()
            {
                if (IsSpawned && session.CurrentWeek == week && session.Phase == BunkerPhase.RoundOneEvent)
                {
                    DisplayWeek(week, incident);
                    ConfirmWeekOpening();
                }

                closed();
            }

            if (weekOpeningPopup == null)
                Complete();
            else if (incident == null)
                weekOpeningPopup.ShowCalmWeek(week, Complete);
            else
                weekOpeningPopup.ShowEvent(week, incident.id, incident.title, incident.text, Complete);
        });
    }

    private void DisplayWeek(int week, PublicEvent incident)
    {
        GetComponent<BunkerChatFeed>()?.ShowWeekOpening(week, incident != null);
        if (incident != null)
        {
            eventTitleText.text = incident.title;
            eventBodyText.text = incident.text;
            RenderOptions();
            SetVotingControlsVisible(false);
            eventPanel.SetActive(true);
            DisableButtons();
        }

        if (topStatusBar != null)
            topStatusBar.SetStatus(incident == null ? "Спокойная неделя" : "Личные раскрытия");
    }

    private void SetVotingControlsVisible(bool visible)
    {
        foreach (Button button in optionButtons)
            button.gameObject.SetActive(visible);
        if (voteFeedbackBackground != null)
            voteFeedbackBackground.gameObject.SetActive(visible);
    }

    private void RenderOptions(int availableMask = 7)
    {
        if (localEvent == null || !Configured())
            return;

        for (int i = 0; i < 3; i++)
        {
            var option = localEvent.options[i];
            bool available = (availableMask & (1 << i)) != 0;
            string text = available ? option.text : option.text + " · Недоступно";
            if (available && (!string.IsNullOrEmpty(option.successEffects) || !string.IsNullOrEmpty(option.failureEffects)))
            {
                string success = string.IsNullOrEmpty(option.successEffects) ? "без изменений" : option.successEffects;
                string failure = string.IsNullOrEmpty(option.failureEffects) ? "без изменений" : option.failureEffects;
                text += $"\n<size=85%>Успех · {success}   |   Провал · {failure}</size>";
            }
            optionTexts[i].text = text;
        }
    }

    [Rpc(SendTo.ClientsAndHost, AllowTargetOverride = true)]
    private void BeginVotingRpc(
        int turn,
        int mask,
        double deadline,
        int votes,
        int expected,
        int revision,
        bool restarted,
        string eligibleClientIds,
        RpcParams rpcParams = default)
    {
        if (!FromServer(rpcParams) || !Configured() || localEvent == null)
            return;

        bool openingVote = !localVoting;
        localTurn = turn;
        localMask = mask;
        localDeadline = deadline;
        localVoteCount = votes;
        localExpectedVotes = expected;
        localRevision = revision;
        localRestarted = restarted;
        localCanVote = IsEligibleClient(
            eligibleClientIds, NetworkManager.LocalClientId);
        localSubmitted = false;
        localConfirmed = false;
        localSelectedOption = -1;
        localRejection = "";
        localVoting = true;

        RenderOptions(mask);
        SetVotingControlsVisible(true);
        RefreshVotingUI();
        if (!openingVote)
            return;

        results.QueuePopup(closed =>
        {
            if (localVoting && voteFeedbackBackground != null)
            {
                votingPopup = EventVotingPopup.Show((RectTransform)eventPanel.transform,
                    voteFeedbackBackground.rectTransform, eventTitleText.font,
                    GetRoundedSprite(), optionButtons, () =>
                    {
                        votingPopup = null;
                        if (eventPanel != null && isActiveAndEnabled)
                            eventPanel.transform.SetAsLastSibling();
                        closed();
                    });
                if (votingPopup != null)
                    return;
            }

            if (localVoting)
                GetComponent<BunkerChatFeed>()?.ShowEventVoting();
            closed();
        });
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void UpdateVoteCountRpc(
        int revision,
        int votes,
        int expected,
        RpcParams rpcParams = default)
    {
        if (!FromServer(rpcParams) ||
            revision != localRevision ||
            !localVoting)
        {
            return;
        }

        localVoteCount = votes;
        localExpectedVotes = expected;
        RefreshVotingUI();
    }

    [Rpc(SendTo.ClientsAndHost, AllowTargetOverride = true)]
    private void FinishVotingRpc(
        int selected,
        bool noAction,
        int a,
        int b,
        int c,
        int cause,
        RpcParams rpcParams = default)
    {
        if (!FromServer(rpcParams))
            return;

        localVoting = false;
        RestoreVotingColors();
        DisableButtons();
        CloseVotingPopup(animate: true);

        if (topStatusBar != null)
        {
            topStatusBar.SetStatus(cause == 3
                ? "Спокойная неделя"
                : "Результат события");
        }

        if (!Configured() || localEvent == null)
            return;

        SetVotingControlsVisible(true);
        string title = cause == 3
            ? "Спокойная неделя — решение не требовалось."
            : noAction
                ? (cause == 2
                    ? "Нет доступного решения."
                    : "Повторная ничья — решение не принято.")
                : "Выбран вариант " +
                    localEvent.options[selected].id + ".";

        // После завершения выделяем решение группы, а не локальный голос.
        if (!noAction && selected >= 0 && selected < 3)
            MarkFinalOption(selected);
        eventStatusText.text = "<size=20><b>" + title + "</b></size>" +
            $"\nГолоса: А — {a}  ·  Б — {b}  ·  В — {c}.  Проверяем результат.";
        eventStatusText.color = noAction ? VotePink : VoteTextLight;
        SetFeedbackAppearance(noAction ? VotePink : VoteLavender,
            noAction ? "vote_error" : "vote_confirmed");
    }

    // UI-01 r5: итоговое решение видно даже после блокировки кнопок.
    // Не влияет на серверное голосование или расчёт успеха.
    private void MarkFinalOption(int selected)
    {
        if (optionButtons == null) return;
        for (int i = 0; i < Math.Min(3, optionButtons.Length); i++)
        {
            if (optionButtons[i] == null) continue;
            bool winner = i == selected;
            ColorBlock colors = optionButtons[i].colors;
            colors.normalColor = winner ? VoteBlue : VoteSurface;
            colors.disabledColor = colors.normalColor;
            colors.highlightedColor = colors.normalColor;
            colors.selectedColor = colors.normalColor;
            optionButtons[i].colors = colors;
            if (optionInnerBackgrounds[i] != null)
                optionInnerBackgrounds[i].color = winner ? VoteSurface : VoteOptionFill;
            if (optionLetterBackgrounds[i] != null)
                optionLetterBackgrounds[i].color = winner ? VoteBlue : VoteMuted;
            if (optionLetterBadges[i] != null)
                optionLetterBadges[i].color = winner ? VoteTextDark : VoteTextSubtle;
        }
    }

    private int GetLocalVotingSeconds()
    {
        if (localDeadline == NoVotingDeadline)
            return 0;

        return Math.Max(0, (int)Math.Ceiling(
            localDeadline - session.GameTime));
    }

    private void RefreshVotingUI()
    {
        if (!Configured() || !localVoting)
            return;

        int seconds = GetLocalVotingSeconds();
        displayedVotingSeconds = seconds;

        for (int i = 0; i < 3; i++)
        {
            bool available = (localMask & (1 << i)) != 0;
            bool selected = localSelectedOption == i;
            bool canClick = localCanVote && !localSubmitted &&
                (localDeadline == NoVotingDeadline || seconds > 0) && available;
            optionButtons[i].interactable = canClick;

            // У hover — голубая рамка. Выбранный вариант получает
            // стабильный акцент, пока ждём ответ сервера.
            ColorBlock colors = optionButtons[i].colors;
            Color normal = selected ? VoteBlue : (canClick ? VoteMuted : VoteSurface);
            colors.normalColor = normal;
            colors.highlightedColor = canClick ? VoteBlue : normal;
            colors.selectedColor = canClick ? VoteBlue : normal;
            colors.pressedColor = VoteBlue;
            colors.disabledColor = normal;
            colors.colorMultiplier = 1f;
            colors.fadeDuration = 0.12f;
            optionButtons[i].colors = colors;
            if (optionInnerBackgrounds[i] != null)
                optionInnerBackgrounds[i].color = selected ? VoteSurface : VoteOptionFill;
            if (optionLetterBackgrounds[i] != null)
                optionLetterBackgrounds[i].color = selected ? VoteBlue : VoteMuted;
            if (optionTexts[i] != null)
                optionTexts[i].color = available ? VoteTextLight : VoteTextSecondary;
            if (optionLetterBadges[i] != null)
                optionLetterBadges[i].color = selected ? VoteTextDark :
                    canClick ? VoteTextLight : VoteTextSubtle;
        }

        bool rejected = !string.IsNullOrEmpty(localRejection);
        eventStatusText.color = rejected ? VotePink : localConfirmed ? VoteLavender : VoteTextLight;
        string icon = rejected ? "vote_error" : localConfirmed ? "vote_confirmed"
            : localTurn > 1 || localRestarted ? "vote_repeat" : "vote_active";
        SetFeedbackAppearance(rejected ? VotePink : localConfirmed ? VoteLavender : VoteBlue, icon);

        string explanation = rejected
            ? "Голос не принят: " + localRejection
            : !localCanVote
                ? "Вы наблюдаете: погибшие и изгнанные не голосуют за событие."
                : localConfirmed
                    ? "Ваш голос за " + OptionLabel(localSelectedOption) +
                      " принят сервером. Ожидаем остальных."
                    : localSubmitted
                        ? "Отправляем голос за " +
                          OptionLabel(localSelectedOption) + "…"
                        : localDeadline != NoVotingDeadline && seconds == 0
                            ? "Время голосования истекло."
                            : localSelectedOption >= 0
                                ? "Выбран вариант " + OptionLabel(localSelectedOption) +
                                  ". Нажмите ещё раз, чтобы отправить голос."
                                : "Выберите вариант. Повторное нажатие отправит голос.";

        string heading = localTurn == 1
            ? "ТУР 1/2"
            : "НИЧЬЯ  ·  ПОВТОРНЫЙ ТУР 2/2";
        string note = localRestarted
            ? "Тур перезапущен. Выберите вариант заново. "
            : localTurn == 2
                ? "В голосовании остались лидеры первого тура. "
                : "";
        eventStatusText.text = "<size=20><b>" + heading + "</b></size>" +
            (localDeadline == NoVotingDeadline ? "  ·  Без таймера"
                : "  ·  " + seconds + " сек.") + "\n" +
            note + "Проголосовали: " + localVoteCount + "/" + localExpectedVotes +
            ". " + explanation;
        RefreshTopStatus(seconds);
        if (votingPopup != null)
            votingPopup.RefreshNavigation();
    }

    private string OptionLabel(int index)
    {
        return localEvent != null && localEvent.options != null &&
            index >= 0 && index < localEvent.options.Length
            ? localEvent.options[index].id
            : "?";
    }

    private void RestoreVotingColors()
    {
        if (optionButtons != null)
        {
            for (int i = 0; i < Math.Min(3, optionButtons.Length); i++)
            {
                if (optionButtons[i] == null) continue;
                ColorBlock colors = optionButtons[i].colors;
                colors.normalColor = VoteSurface;
                colors.highlightedColor = VoteSurface;
                colors.selectedColor = VoteSurface;
                colors.disabledColor = VoteSurface;
                optionButtons[i].colors = colors;
                if (optionInnerBackgrounds[i] != null)
                    optionInnerBackgrounds[i].color = VoteOptionFill;
                if (optionLetterBackgrounds[i] != null)
                    optionLetterBackgrounds[i].color = VoteMuted;
                if (optionTexts != null && i < optionTexts.Length && optionTexts[i] != null)
                    optionTexts[i].color = VoteTextLight;
                if (optionLetterBadges[i] != null)
                    optionLetterBadges[i].color = VoteLavender;
            }
        }
        if (eventStatusText != null)
            eventStatusText.color = VoteTextLight;
        SetFeedbackAppearance(VoteBlue, "vote_active");
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ShowErrorRpc(RpcParams rpcParams = default)
    {
        if (!FromServer(rpcParams))
            return;

        localVoting = false;
        RestoreVotingColors();
        DisableButtons();
        CloseVotingPopup();

        if (!Configured())
            return;

        SetVotingControlsVisible(true);
        eventTitleText.text = "Ошибка подготовки события";
        eventBodyText.text = "Причина указана в Console хоста.";
        eventStatusText.text =
            "Событие остановлено без применения последствий.";
        SetFeedbackAppearance(VotePink, "vote_error");

        foreach (var text in optionTexts)
            text.text = "Недоступно";

        if (topStatusBar != null)
            topStatusBar.SetStatus("Ошибка события");

        cardsPanel.SetActive(false);
        eventPanel.SetActive(true);
    }

    private static bool FromServer(RpcParams value)
    {
        return value.Receive.SenderClientId ==
            Unity.Netcode.NetworkManager.ServerClientId;
    }

    private bool Configured()
    {
        if (eventPanel == null ||
            cardsPanel == null ||
            eventPanel == cardsPanel ||
            eventTitleText == null ||
            eventBodyText == null ||
            eventStatusText == null ||
            optionButtons == null ||
            optionButtons.Length != 3 ||
            optionTexts == null ||
            optionTexts.Length != 3)
        {
            return false;
        }

        for (int i = 0; i < 3; i++)
        {
            if (optionButtons[i] == null || optionTexts[i] == null)
                return false;
        }

        return true;
    }

    private void DisableButtons()
    {
        if (optionButtons == null)
            return;

        foreach (var button in optionButtons)
        {
            if (button != null)
                button.interactable = false;
        }
    }

    private void ResetState()
    {
        CloseVotingPopup();

        if (IsServer && weekOpeningReadyClients != null)
            weekOpeningReadyClients.Clear();

        attemptedToOpen = false;
        serverVoting = false;
        localVoting = false;
        localCanVote = false;
        localSubmitted = false;
        localConfirmed = false;
        localSelectedOption = -1;
        localRejection = "";
        localRestarted = false;

        serverTurn = 0;
        serverMask = 0;
        serverExpectedVotes = 0;
        serverRevision = 0;
        serverDeadline = 0;

        localTurn = 0;
        localMask = 0;
        localVoteCount = 0;
        localExpectedVotes = 0;
        localRevision = 0;
        localDeadline = 0;

        serverVotes.Clear();
        pendingBotVotes.Clear();
        humanParticipants.Clear();
        botParticipants.Clear();
        strategiesByBotOrder.Clear();

        localEvent = null;
        serverEventJson = null;
        completedVoteCounts = null;
        ServerEvent = null;
        ServerEventReady = false;
        ServerHasDecision = false;
        ServerNoAction = false;
        ServerSelectedOptionIndex = -1;
    }

    private void CloseVotingPopup(bool animate = false)
    {
        if (votingPopup != null)
            votingPopup.Close(animate);
    }

    public void ServerPrepareNextWeek()
    {
        if (!IsSpawned || !IsServer ||
            !session.IsPreparingNextWeek || !ServerHasDecision)
            throw new InvalidOperationException(
                "Событие предыдущей недели ещё не завершено.");

        int previousRevision = serverRevision;
        RestoreVotingColors();
        ResetState();
        // Не переиспользуем revision прошлой недели для старых RPC.
        serverRevision = previousRevision;
        ResetEventUIRpc();
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ResetEventUIRpc(RpcParams rpcParams = default)
    {
        if (!FromServer(rpcParams))
            return;

        // Сетевой RPC возвращает клиентов к исходному состоянию.
        // Это не влияет на ленту и публичные карточки персонажей.
        if (!IsServer)
            ResetState();
        RestoreVotingColors();
        DisableButtons();
        if (eventPanel != null)
            eventPanel.SetActive(false);
    }

    public override void OnNetworkDespawn()
    {
        results.ClearPopupQueue();
        if (weekOpeningPopup != null)
            weekOpeningPopup.ResetPopup();
        RestoreVotingColors();
        ResetState();
        DisableButtons();

        if (eventPanel != null)
            eventPanel.SetActive(false);
    }

    public override void OnDestroy()
    {
        if (results != null)
            results.ClearPopupQueue();
        CloseVotingPopup();
        if (optionButtons != null && handlers != null)
        {
            for (int i = 0;
                 i < Math.Min(optionButtons.Length, handlers.Length);
                 i++)
            {
                if (optionButtons[i] != null && handlers[i] != null)
                {
                    optionButtons[i].onClick.RemoveListener(handlers[i]);
                }
            }
        }

        if (weekOpeningReadyClients != null)
            weekOpeningReadyClients.Dispose();

        base.OnDestroy();
    }
}
