// CHAT-FEED-01 r4 — публичные раскрытия с изображениями в истории
using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;


[DisallowMultipleComponent]
[RequireComponent(typeof(BunkerSession))]
[RequireComponent(typeof(LobbyRoster))]
[RequireComponent(typeof(LobbyParticipantRegistry))]
public sealed class BunkerChatFeed : NetworkBehaviour
{
    private const int MaxMessageLength = 1000;
    private const double MessageIntervalSeconds = 1.0;

    [Header("Bottom Input")]
    [SerializeField] private TMP_InputField messageInput;
    [SerializeField] private Button sendMessageButton;

    [Header("Feed")]
    [SerializeField] private ScrollRect feedScroll;
    [SerializeField] private RectTransform feedContent;
    [SerializeField] private TMP_Text feedEntryTemplate;

    private BunkerSession session;
    private LobbyRoster roster;
    private LobbyParticipantRegistry registry;

    private readonly Dictionary<ulong, double> lastAcceptedTimes = new();
    private readonly List<GameObject> createdEntries = new();
    private sealed class PublicRevealTag
    {
        public string Type;
        public string Title;
    }

    private readonly Dictionary<int, List<PublicRevealTag>> publicRevealTags = new();
    private readonly Dictionary<string, (int Week, int Participant, string Name, string Definition,
        string Title, int Food)> usedFoodHistory = new(StringComparer.Ordinal);
    private readonly HashSet<string> shownFoodUses = new(StringComparer.Ordinal);

    private bool configurationErrorReported;
    private string lastSubmittedText;

    // Уже существующие элементы Content в Lobby.unity.
    private Transform studyFeedEntry;
    private Transform eventFeedEntry;
    private Transform resultFeedEntry;
    private Transform lastActiveAction;
    private int lastLayoutWeek = -1;

    private RectTransform personalTurnPanel;
    private float feedBottomInset;
    private const float PersonalTurnPanelHeight = 84f;
    private const float PersonalTurnPanelGap = 8f;

    // Одна анимация только при появлении нового игрового блока.
    // При ручном изменении прокрутки анимация прекращается.
    private Coroutine anchorScrollRoutine;
    private const float AnchorScrollSeconds = 0.32f;
    private const float ScrollInterruptionTolerance = 0.015f;

    // UI-02: единый стиль для текстовых записей ленты.
    private static readonly Color FeedSurface = FromHex("#26213F");
    private static readonly Color FeedText = FromHex("#F0EDF8");
    private static readonly Color FeedSecondaryText = FromHex("#D5D0E5");
    private static Sprite feedRoundedSprite;
    private static Sprite candidateIconSprite;



    private void Awake()
    {
        session = GetComponent<BunkerSession>();
        roster = GetComponent<LobbyRoster>();
        registry = GetComponent<LobbyParticipantRegistry>();

        if (feedEntryTemplate != null)
        {
            feedEntryTemplate.richText = false;
            feedEntryTemplate.textWrappingMode = TextWrappingModes.Normal;
            feedEntryTemplate.overflowMode = TextOverflowModes.Overflow;
            feedEntryTemplate.gameObject.SetActive(false);
        }

        ConfigureFeedLayout();

        if (sendMessageButton != null)
        {
            sendMessageButton.onClick.AddListener(
                RequestSendMessage);
        }
    }


    private void ConfigureFeedLayout()
    {
        if (feedContent == null)
            return;

        VerticalLayoutGroup layout = feedContent.GetComponent<VerticalLayoutGroup>();
        if (layout != null)
        {
            layout.spacing = 10f;
            layout.padding = new RectOffset(8, 8, 8, 8);
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
        }

        ContentSizeFitter fitter = feedContent.GetComponent<ContentSizeFitter>();
        if (fitter != null)
        {
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        }
    }

    public void PinPersonalTurnPanel(RectTransform panel)
    {
        if (panel == null || feedScroll == null || feedScroll.transform.parent == null)
            return;

        personalTurnPanel = panel;
        RectTransform scrollRect = (RectTransform)feedScroll.transform;
        Vector2 left = scrollRect.offsetMin;
        feedBottomInset = left.y;

        panel.SetParent(scrollRect.parent, false);
        // Статус окрашивает очередь ходов, а не общая тема ленты.
        panel.name = "PersonalTurnStatus";
        panel.SetAsLastSibling();
        panel.anchorMin = Vector2.zero;
        panel.anchorMax = new Vector2(1f, 0f);
        panel.offsetMin = new Vector2(left.x + PersonalTurnPanelGap, feedBottomInset);
        panel.offsetMax = new Vector2(scrollRect.offsetMax.x - PersonalTurnPanelGap,
            feedBottomInset + PersonalTurnPanelHeight);

        if (panel.TryGetComponent(out Image surface))
        {
            surface.sprite = GetFeedRoundedSprite();
            surface.type = Image.Type.Sliced;
            surface.raycastTarget = false;
        }
    }

    public void ReservePersonalTurnSpace(bool visible)
    {
        if (personalTurnPanel == null)
            return;

        RectTransform scrollRect = (RectTransform)feedScroll.transform;
        Vector2 inset = scrollRect.offsetMin;
        inset.y = feedBottomInset + (visible ? PersonalTurnPanelHeight + PersonalTurnPanelGap : 0f);
        if (scrollRect.offsetMin != inset)
            scrollRect.offsetMin = inset;
    }

    public override void OnNetworkSpawn()
    {
        lastAcceptedTimes.Clear();
        publicRevealTags.Clear();
        usedFoodHistory.Clear();
        shownFoodUses.Clear();
        lastSubmittedText = null;
        ClearCreatedEntries();
        DisableExileButtons();
        displayedExileWeek = -1;
        displayedExileRound = -1;
        exileVoteSubmitted = false;
        CloseCardPreview();
        CheckConfiguration();
        CacheFeedElements();
        lastActiveAction = null;
        lastLayoutWeek = -1;
        StopAnchorScroll();
    }


    private void CacheFeedElements()
    {
        if (feedContent == null)
            return;

        studyFeedEntry = feedContent.Find("StudyFeedEntry");
        eventFeedEntry = feedContent.Find("EventFeedEntry");
        resultFeedEntry = feedContent.Find("RoundResultFeedEntry");
    }


    private void LateUpdate()
    {
        if (!IsSpawned || !IsClient || feedContent == null ||
            session == null)
            return;

        // Блок первоначального изучения карт нужен только в CardStudy.
        // После подтверждения готовности всеми людьми он полностью скрыт,
        // а в последующих неделях не занимает место в истории ленты.
        if (studyFeedEntry != null)
        {
            bool showStudy = session.Phase == BunkerPhase.CardStudy;
            if (studyFeedEntry.gameObject.activeSelf != showStudy)
                studyFeedEntry.gameObject.SetActive(showStudy);
        }

        // Приоритет у текущего действия. Результат недели остаётся
        // исторической записью; блок первоначальной готовности не закрепляем.
        Transform action = null;

        if (resultFeedEntry != null && resultFeedEntry.gameObject.activeSelf)
            action = resultFeedEntry;
        else if (session.Phase == BunkerPhase.RoundOneEvent &&
                 eventFeedEntry != null &&
                 eventFeedEntry.gameObject.activeSelf)
            action = eventFeedEntry;

        int week = session.CurrentWeek;
        bool newAction = action != null &&
            (action != lastActiveAction || week != lastLayoutWeek);

        if (!newAction && action == lastActiveAction &&
            week == lastLayoutWeek)
            return;

        lastActiveAction = action;
        lastLayoutWeek = week;

        if (newAction && action.parent == feedContent)
        {
            // Перестановка только при открытии нового блока, не при
            // обновлении текста голосов и таймеров.
            action.SetAsLastSibling();
            StartAnchorScroll(action as RectTransform);
        }
    }


    // EXILE-03: UI социального голосования строится из существующего
    // шаблона ленты. Никаких новых ссылок в Inspector не требуется.
    private readonly List<Button> exileVoteButtons = new();
    private int displayedExileWeek = -1;
    private int displayedExileRound = -1;
    private bool exileVoteSubmitted;
    private Button exileVoteSelection;
    private TMP_Text exileVoteHint;

    public void ShowExileVote(int week, int round, int[] candidateIds,
        string[] candidateNames, ServerExileVoteController controller,
        bool finalVote, int ballotRound)
    {
        if (!IsClient || !CheckConfiguration() || controller == null ||
            candidateIds == null || candidateNames == null ||
            candidateIds.Length != candidateNames.Length ||
            candidateIds.Length == 0 ||
            (displayedExileWeek == week && displayedExileRound == round))
            return;

        DisableExileButtons();
        displayedExileWeek = week;
        displayedExileRound = round;
        exileVoteSubmitted = false;

        int count = candidateIds.Length;
        GameObject panel = new GameObject("ExileVote_Week" + week +
            "_Round" + round, typeof(RectTransform), typeof(Image),
            typeof(VerticalLayoutGroup), typeof(LayoutElement));
        panel.SetActive(false);
        RectTransform root = (RectTransform)panel.transform;
        root.SetParent(feedContent, false);
        root.localScale = Vector3.one;
        Image background = panel.GetComponent<Image>();
        background.sprite = GetFeedRoundedSprite();
        background.type = Image.Type.Sliced;
        background.color = FromHex("#1C1839");
        background.raycastTarget = false;
        VerticalLayoutGroup group = panel.GetComponent<VerticalLayoutGroup>();
        group.padding = new RectOffset(14, 14, 12, 12);
        group.spacing = 8;
        group.childAlignment = TextAnchor.UpperCenter;
        group.childControlWidth = true;
        group.childControlHeight = true;
        group.childForceExpandHeight = false;
        group.childForceExpandWidth = true;
        LayoutElement layout = panel.GetComponent<LayoutElement>();
        const float headerHeight = 48f;
        const float hintHeight = 48f;
        const float rowHeight = 64f;
        const float sectionSpacing = 8f;
        float panelHeight = group.padding.top + group.padding.bottom +
            headerHeight + hintHeight + count * rowHeight + (count + 1) * sectionSpacing;
        layout.preferredHeight = panelHeight;
        layout.minHeight = panelHeight;
        layout.flexibleHeight = 0f;

        CreateExileVoteHeader(root, week, ballotRound, finalVote, headerHeight);
        exileVoteHint = Instantiate(feedEntryTemplate, root, false);
        exileVoteHint.name = "ExileVoteHint";
        exileVoteHint.text = "Выберите персонажа. Повторное нажатие отправит голос.";
        exileVoteHint.fontSize = 18f;
        exileVoteHint.color = FeedText;
        exileVoteHint.alignment = TextAlignmentOptions.MidlineLeft;
        exileVoteHint.richText = false;
        exileVoteHint.raycastTarget = false;
        LayoutElement hintLayout = exileVoteHint.gameObject.AddComponent<LayoutElement>();
        hintLayout.minHeight = hintHeight;
        hintLayout.preferredHeight = hintHeight;
        exileVoteHint.gameObject.SetActive(true);

        exileVoteButtons.Clear();
        var entranceVisuals = new List<ExileVoteButtonVisual>(count);
        for (int index = 0; index < count; index++)
        {
            int candidateId = candidateIds[index];
            string candidateName = candidateNames[index];
            GameObject buttonObject = new GameObject("VoteFor_" + candidateId,
                typeof(RectTransform), typeof(Image), typeof(Button),
                typeof(LayoutElement), typeof(Outline),
                typeof(HorizontalLayoutGroup), typeof(ExileVoteButtonVisual));
            RectTransform buttonRect = (RectTransform)buttonObject.transform;
            buttonRect.SetParent(root, false);
            Image image = buttonObject.GetComponent<Image>();
            image.sprite = GetFeedRoundedSprite();
            image.type = Image.Type.Sliced;
            image.color = Color.white;
            Button button = buttonObject.GetComponent<Button>();
            HorizontalLayoutGroup buttonGroup = buttonObject.GetComponent<HorizontalLayoutGroup>();
            buttonGroup.padding = new RectOffset(14, 14, 8, 8);
            buttonGroup.spacing = 10f;
            buttonGroup.childAlignment = TextAnchor.MiddleLeft;
            buttonGroup.childControlWidth = true;
            buttonGroup.childControlHeight = true;
            buttonGroup.childForceExpandWidth = false;
            buttonGroup.childForceExpandHeight = false;
            ExileVoteButtonVisual visual = buttonObject.GetComponent<ExileVoteButtonVisual>();
            visual.Initialize(image, buttonObject.GetComponent<Outline>());
            button.targetGraphic = image;
            button.transition = Selectable.Transition.None;
            Outline selectionOutline = buttonObject.GetComponent<Outline>();
            selectionOutline.effectColor = FromHex("#44A1D7");
            selectionOutline.effectDistance = new Vector2(2f, 2f);
            selectionOutline.enabled = false;
            ColorBlock voteColors = button.colors;
            voteColors.normalColor = FromHex("#26213F");
            voteColors.highlightedColor = FromHex("#26213F");
            voteColors.pressedColor = FromHex("#26213F");
            voteColors.selectedColor = FromHex("#26213F");
            voteColors.disabledColor = FromHex("#26213F");
            voteColors.colorMultiplier = 1f;
            button.colors = voteColors;
            button.onClick.AddListener(() =>
            {
                if (!button.interactable || exileVoteSubmitted || controller == null ||
                    displayedExileWeek != week || displayedExileRound != round)
                    return;

                if (exileVoteSelection != button)
                {
                    if (exileVoteSelection != null)
                        exileVoteSelection.GetComponent<ExileVoteButtonVisual>().SetSelected(false);
                    exileVoteSelection = button;
                    visual.SetSelected(true);
                    exileVoteHint.text = "Выбрано: «" + candidateName +
                        "». Нажмите ещё раз, чтобы отправить голос.";
                    return;
                }

                exileVoteSubmitted = true;
                exileVoteHint.text = "Отправляем голос…";
                foreach (Button candidate in exileVoteButtons)
                {
                    candidate.interactable = false;
                    candidate.GetComponent<ExileVoteButtonVisual>().SetDisabled();
                }
                controller.RequestVote(candidateId, week, round);
            });
            LayoutElement buttonLayout = buttonObject.GetComponent<LayoutElement>();
            buttonLayout.preferredWidth = -1f;
            buttonLayout.minWidth = 0f;
            buttonLayout.flexibleWidth = 1f;
            buttonLayout.preferredHeight = rowHeight;
            buttonLayout.minHeight = rowHeight;
            GameObject icon = new GameObject("CandidateIcon",
                typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            icon.transform.SetParent(buttonRect, false);
            Image iconImage = icon.GetComponent<Image>();
            iconImage.sprite = LoadCandidateIcon();
            iconImage.color = Color.white;
            iconImage.preserveAspect = true;
            iconImage.raycastTarget = false;
            LayoutElement iconLayout = icon.GetComponent<LayoutElement>();
            iconLayout.preferredWidth = 22f;
            iconLayout.minWidth = 22f;
            iconLayout.preferredHeight = 22f;
            iconLayout.minHeight = 22f;

            TMP_Text caption = Instantiate(feedEntryTemplate, buttonRect, false);
            caption.name = "VoteLabel";
            caption.gameObject.SetActive(true);
            caption.text = candidateName;
            caption.fontSize = 18f;
            caption.fontStyle = FontStyles.Bold;
            caption.color = FeedText;
            caption.alignment = TextAlignmentOptions.MidlineLeft;
            caption.overflowMode = TextOverflowModes.Truncate;
            caption.raycastTarget = false;
            LayoutElement captionLayout = caption.gameObject.AddComponent<LayoutElement>();
            captionLayout.preferredWidth = 190f;
            captionLayout.minWidth = 130f;
            captionLayout.preferredHeight = 24f;
            captionLayout.minHeight = 24f;

            GameObject tagsRow = CreateExileRevealTagsRow(buttonRect, candidateId);
            LayoutElement tagsLayout = tagsRow.GetComponent<LayoutElement>();
            tagsLayout.flexibleWidth = 1f;
            tagsLayout.minWidth = 120f;
            exileVoteButtons.Add(button);
            entranceVisuals.Add(visual);
        }

        panel.SetActive(true);
        panel.transform.SetAsLastSibling();
        createdEntries.Add(panel);

        // Сначала включаем готовую иерархию, затем запускаем корутины
        // появления. Так ни одна строка не остаётся в промежуточном состоянии.
        for (int index = 0; index < entranceVisuals.Count; index++)
            entranceVisuals[index].PlayEntrance(index * 0.045f);

        StartAnchorScroll(root);
    }

    private void CreateExileVoteHeader(Transform parent, int week, int round,
        bool finalVote, float height)
    {
        GameObject headerObject = new GameObject("ExileVoteHeader",
            typeof(RectTransform), typeof(Image), typeof(LayoutElement));
        RectTransform headerRect = (RectTransform)headerObject.transform;
        headerRect.SetParent(parent, false);

        Image background = headerObject.GetComponent<Image>();
        background.sprite = GetFeedRoundedSprite();
        background.type = Image.Type.Sliced;
        background.color = FromHex("#44A1D7");
        background.raycastTarget = false;

        LayoutElement layout = headerObject.GetComponent<LayoutElement>();
        layout.minHeight = height;
        layout.preferredHeight = height;
        layout.flexibleWidth = 1f;

        TMP_Text header = Instantiate(feedEntryTemplate, headerRect, false);
        header.name = "Label";
        header.gameObject.SetActive(true);
        header.richText = false;
        header.textWrappingMode = TextWrappingModes.NoWrap;
        header.overflowMode = TextOverflowModes.Truncate;
        string title = finalVote ? "Последнее изгнание" : "Изгнание";
        header.text = $"Неделя {week} · {title}" +
            (round > 1 ? " · Повторный тур " + round : "");
        header.fontSize = 18f;
        header.fontStyle = FontStyles.Bold;
        header.color = FromHex("#020206");
        header.alignment = TextAlignmentOptions.MidlineLeft;
        header.raycastTarget = false;

        RectTransform textRect = header.rectTransform;
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(16f, 0f);
        textRect.offsetMax = new Vector2(-16f, 0f);
    }

    public void ShowExileVoteReceipt(int week, int round, bool accepted, string reason)
    {
        if (displayedExileWeek != week || displayedExileRound != round ||
            exileVoteHint == null || !exileVoteSubmitted)
            return;

        if (accepted)
        {
            exileVoteHint.text = "Голос принят. Ожидаем остальных.";
            return;
        }

        exileVoteSubmitted = false;
        exileVoteSelection = null;
        exileVoteHint.text = "Голос не принят: " + reason;
        foreach (Button button in exileVoteButtons)
        {
            button.interactable = true;
            button.GetComponent<ExileVoteButtonVisual>().SetSelected(false);
        }
    }

    internal void RestoreExileObservation(bool hasVoted)
    {
        if (exileVoteHint == null)
            return;

        exileVoteSubmitted = hasVoted;
        TMP_Text hint = exileVoteHint;
        DisableExileButtons();
        hint.text = hasVoted
            ? "Голос принят. Ожидаем остальных."
            : "Вы наблюдаете за голосованием.";
    }

    public void CloseExileVote(string message)
    {
        if (!IsClient || !CheckConfiguration())
            return;
        DisableExileButtons();
        TMP_Text entry = CreateStyledFeedText(feedContent, "ExileVoteHistory", 18f, FeedText);
        entry.richText = false;
        entry.raycastTarget = false;
        entry.overflowMode = TextOverflowModes.Overflow;
        entry.text = message;
        entry.gameObject.SetActive(true);
        entry.transform.SetAsLastSibling();
        TrackCreatedFeedText(entry);
        StartAnchorScroll(entry.rectTransform);
    }

    private void DisableExileButtons()
    {
        if (exileVoteHint != null)
            exileVoteHint.text = exileVoteSubmitted
                ? "Голосование завершено." : "Голосование закрыто.";

        foreach (Button button in exileVoteButtons)
        {
            if (button == null)
                continue;
            button.interactable = false;
            ExileVoteButtonVisual visual = button.GetComponent<ExileVoteButtonVisual>();
            if (visual != null && !exileVoteSubmitted)
                visual.SetDisabled();
            Outline outline = button.GetComponent<Outline>();
            if (outline != null && !exileVoteSubmitted)
                outline.enabled = false;
        }
        exileVoteButtons.Clear();
        exileVoteSelection = null;
        exileVoteHint = null;
    }

    // FLOW-01: первая публичная запись новой недели. Создаётся из уже
    // существующего шаблона Feed и остаётся в истории. Позднее сюда можно
    // подать атмосферный текст, не меняя сетевые фазы и очередь ходов.
    // Вызывать только после серверного RPC об объявлении обстановки.
    public void ShowWeekOpening(int week, bool hasEvent, string atmosphereText = null)
    {
        if (!IsSpawned || !IsClient || !CheckConfiguration() ||
            session == null || session.CurrentWeek != week || week < 1)
            return;

        string entryName = "Week" + week + "Opening";
        if (feedContent.Find(entryName) != null)
            return; // Одно объявление на неделю даже при повторном RPC.

        string situation = hasEvent
            ? "Обнаружено происшествие. Голосование откроется после личных ходов."
            : "Спокойная неделя. Непредвиденных происшествий нет. " +
              "Начинаются личные ходы.";

        string message = "НЕДЕЛЯ " + week + " · ОБСТАНОВКА\n" + situation;
        if (!string.IsNullOrWhiteSpace(atmosphereText))
            message += "\n" + atmosphereText.Trim();

        TMP_Text entry = CreateStyledFeedText(feedContent, entryName, 20f, FeedText);
        entry.richText = false;
        entry.raycastTarget = false;
        entry.alignment = TextAlignmentOptions.TopLeft;
        entry.textWrappingMode = TextWrappingModes.Normal;
        entry.overflowMode = TextOverflowModes.Overflow;
        entry.text = message;
        entry.gameObject.SetActive(true);
        entry.transform.SetAsLastSibling();
        TrackCreatedFeedText(entry);
        StartAnchorScroll(entry.rectTransform);
    }

    // Сохраняем завершённые этапы как неподвижные записи ленты.
    // Вызывается из клиентских RPC существующих контроллеров.
    public void ArchivePersonalTurns(int week)
    {
        if (!IsSpawned || !IsClient || !CheckConfiguration())
            return;

        string entryName = "Week" + week + "PersonalTurnsHistory";
        if (feedContent.Find(entryName) != null)
            return;

        TMP_Text entry = CreateStyledFeedText(feedContent, entryName, 18f, FeedSecondaryText);
        entry.richText = false;
        entry.raycastTarget = false;
        entry.text = "Неделя " + week + " · Личные ходы завершены.";
        entry.gameObject.SetActive(true);
        TrackCreatedFeedText(entry);
    }

    public void ShowEventVoting()
    {
        if (!IsSpawned || !IsClient || feedContent == null ||
            eventFeedEntry == null || eventFeedEntry.parent != feedContent ||
            !eventFeedEntry.gameObject.activeInHierarchy)
            return;

        eventFeedEntry.SetAsLastSibling();
        lastActiveAction = eventFeedEntry;
        lastLayoutWeek = session.CurrentWeek;
        StartAnchorScroll(eventFeedEntry as RectTransform, alignBottom: true);
    }

    public void ArchiveCompletedEvent(int week)
    {
        if (!IsSpawned || !IsClient || feedContent == null ||
            eventFeedEntry == null || eventFeedEntry.parent != feedContent ||
            !eventFeedEntry.gameObject.activeSelf)
            return;

        string entryName = "Week" + week + "EventHistory";
        if (feedContent.Find(entryName) != null)
            return;

        // Берём уже показанное событие с итоговым текстом голосования.
        // Оригинальный блок остаётся управляемым контроллером события.
        GameObject archived = Instantiate(
            eventFeedEntry.gameObject, feedContent, false);
        archived.name = entryName;

        foreach (Selectable selectable in
                 archived.GetComponentsInChildren<Selectable>(true))
        {
            selectable.interactable = false;
        }

        foreach (Graphic graphic in
                 archived.GetComponentsInChildren<Graphic>(true))
        {
            graphic.raycastTarget = false;
        }

        archived.SetActive(true);
        archived.transform.SetSiblingIndex(
            eventFeedEntry.GetSiblingIndex());
        createdEntries.Add(archived);
        eventFeedEntry.gameObject.SetActive(false);
    }


    private void TrackCreatedFeedText(TMP_Text text)
    {
        if (text == null)
            return;

        GameObject owner = text.transform.parent != null &&
            text.transform.parent != feedContent
            ? text.transform.parent.gameObject
            : text.gameObject;
        createdEntries.Add(owner);
    }

    private GameObject CreateExileRevealTagsRow(Transform parent, int participantId)
    {
        if (!publicRevealTags.TryGetValue(
                participantId, out List<PublicRevealTag> tags) ||
            tags.Count == 0)
        {
            TMP_Text empty = CreateRevealMetaLabel(parent,
                "Публичных раскрытий нет");
            empty.gameObject.SetActive(true);
            LayoutElement emptyLayout = empty.GetComponent<LayoutElement>();
            emptyLayout.flexibleWidth = 1f;
            return empty.gameObject;
        }

        GameObject tagsRow = new GameObject("PublicRevealTags",
            typeof(RectTransform), typeof(HorizontalLayoutGroup),
            typeof(LayoutElement));
        tagsRow.transform.SetParent(parent, false);
        HorizontalLayoutGroup row = tagsRow.GetComponent<HorizontalLayoutGroup>();
        row.spacing = 6f;
        row.childAlignment = TextAnchor.MiddleLeft;
        row.childControlWidth = true;
        row.childControlHeight = true;
        row.childForceExpandWidth = false;
        row.childForceExpandHeight = false;
        LayoutElement rowLayout = tagsRow.GetComponent<LayoutElement>();
        rowLayout.minHeight = 24f;
        rowLayout.preferredHeight = 24f;
        rowLayout.flexibleWidth = 1f;

        foreach (PublicRevealTag tag in tags)
        {
            CreateRevealTag(tagsRow.transform,
                GetCardCategoryName(tag.Type),
                FromHex("#37355D"));
            CreateRevealTag(tagsRow.transform, tag.Title,
                GetCardAccent(tag.Type));
        }
        return tagsRow;
    }

    private TMP_Text CreateRevealMetaLabel(Transform parent, string value)
    {
        TMP_Text label = Instantiate(feedEntryTemplate, parent, false);
        label.name = "PublicRevealInfo";
        label.gameObject.SetActive(true);
        label.text = value;
        label.fontSize = 13f;
        label.color = FeedSecondaryText;
        label.alignment = TextAlignmentOptions.MidlineLeft;
        label.overflowMode = TextOverflowModes.Truncate;
        label.raycastTarget = false;
        LayoutElement layout = label.gameObject.AddComponent<LayoutElement>();
        layout.preferredHeight = 18f;
        layout.minHeight = 18f;
        return label;
    }

    private void CreateRevealTag(Transform parent, string value, Color accent)
    {
        GameObject pill = new GameObject("PublicRevealTag",
            typeof(RectTransform), typeof(Image), typeof(LayoutElement));
        pill.transform.SetParent(parent, false);
        Image background = pill.GetComponent<Image>();
        background.sprite = GetFeedRoundedSprite();
        background.type = Image.Type.Sliced;
        background.color = new Color(accent.r, accent.g, accent.b, 0.30f);
        background.raycastTarget = false;

        LayoutElement layout = pill.GetComponent<LayoutElement>();
        layout.minHeight = 22f;
        layout.preferredHeight = 22f;
        layout.minWidth = 26f;
        layout.flexibleWidth = 0f;

        TMP_Text label = Instantiate(feedEntryTemplate, pill.transform, false);
        label.name = "TagLabel";
        label.gameObject.SetActive(true);
        label.text = value;
        label.fontSize = 13f;
        label.color = FeedText;
        label.alignment = TextAlignmentOptions.Center;
        label.overflowMode = TextOverflowModes.Truncate;
        label.raycastTarget = false;
        layout.preferredWidth = Mathf.Clamp(
            label.GetPreferredValues(value, 280f, 22f).x + 16f, 48f, 260f);
        RectTransform rect = label.rectTransform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(8f, 0f);
        rect.offsetMax = new Vector2(-8f, 0f);
        LayoutElement textLayout = label.gameObject.AddComponent<LayoutElement>();
        textLayout.preferredWidth = Mathf.Clamp(
            label.GetPreferredValues(value, 280f, 22f).x + 16f, 48f, 260f);
        textLayout.minHeight = 22f;
    }

    private static Sprite LoadCandidateIcon()
    {
        if (candidateIconSprite != null)
            return candidateIconSprite;

        // PNG может быть импортирован Unity как Sprite, а не Texture2D.
        // Сначала пробуем готовый Sprite, затем сохраняем поддержку старого
        // варианта импорта через Texture2D.
        Sprite importedSprite = Resources.Load<Sprite>(
            "UI/VoteIcons/candidate");
        if (importedSprite != null)
        {
            candidateIconSprite = importedSprite;
            return candidateIconSprite;
        }

        Texture2D texture = Resources.Load<Texture2D>(
            "UI/VoteIcons/candidate");
        if (texture == null)
        {
            Debug.LogWarning(
                "Иконка голосования не найдена: " +
                "Resources/UI/VoteIcons/candidate.png. " +
                "Используется встроенная иконка кандидата.");
            candidateIconSprite = CreateFallbackCandidateIcon();
            return candidateIconSprite;
        }

        candidateIconSprite = Sprite.Create(texture,
            new Rect(0f, 0f, texture.width, texture.height),
            new Vector2(0.5f, 0.5f), 100f);
        return candidateIconSprite;
    }

    private static Sprite CreateFallbackCandidateIcon()
    {
        const int size = 32;
        Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        texture.name = "Candidate icon fallback";
        texture.filterMode = FilterMode.Bilinear;
        Color32[] pixels = new Color32[size * size];
        Color32 blue = new Color32(68, 161, 215, 255);
        Color32 clear = new Color32(0, 0, 0, 0);

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = x - 15.5f;
                float dy = y - 9.5f;
                bool head = dx * dx + dy * dy <= 5.5f * 5.5f;
                bool body = x >= 7 && x <= 24 && y >= 16 && y <= 28;
                pixels[y * size + x] = head || body ? blue : clear;
            }
        }

        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        return Sprite.Create(texture,
            new Rect(0f, 0f, size, size),
            new Vector2(0.5f, 0.5f), 100f);
    }

    private TMP_Text CreateStyledFeedText(Transform parent, string objectName,
        float fontSize, Color textColor)
    {
        GameObject card = new GameObject(objectName,
            typeof(RectTransform), typeof(Image), typeof(LayoutElement),
            typeof(ContentSizeFitter), typeof(VerticalLayoutGroup));
        RectTransform cardRect = (RectTransform)card.transform;
        cardRect.SetParent(parent, false);
        cardRect.localScale = Vector3.one;

        Image background = card.GetComponent<Image>();
        background.sprite = GetFeedRoundedSprite();
        background.type = Image.Type.Sliced;
        background.color = FeedSurface;
        background.raycastTarget = false;

        LayoutElement layout = card.GetComponent<LayoutElement>();
        layout.minHeight = 42f;
        layout.flexibleWidth = 1f;

        ContentSizeFitter fitter = card.GetComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        VerticalLayoutGroup group = card.GetComponent<VerticalLayoutGroup>();
        group.padding = new RectOffset(14, 14, 10, 10);
        group.spacing = 0f;
        group.childAlignment = TextAnchor.UpperLeft;
        group.childControlWidth = true;
        group.childControlHeight = true;
        group.childForceExpandWidth = true;
        group.childForceExpandHeight = false;

        TMP_Text text = Instantiate(feedEntryTemplate, cardRect, false);
        text.gameObject.name = "Text";
        text.gameObject.SetActive(true);
        text.richText = false;
        text.enableAutoSizing = false;
        text.fontSize = fontSize;
        text.color = textColor;
        text.alignment = TextAlignmentOptions.TopLeft;
        text.textWrappingMode = TextWrappingModes.Normal;
        text.overflowMode = TextOverflowModes.Overflow;
        text.raycastTarget = false;

        LayoutElement textLayout = text.GetComponent<LayoutElement>();
        if (textLayout == null)
            textLayout = text.gameObject.AddComponent<LayoutElement>();
        textLayout.minHeight = fontSize + 8f;
        textLayout.flexibleWidth = 1f;
        return text;
    }

    private static Sprite GetFeedRoundedSprite()
    {
        if (feedRoundedSprite != null)
            return feedRoundedSprite;

        const int size = 64;
        const float radius = 14f;
        Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear
        };
        Color32[] pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float px = Mathf.Abs(x + 0.5f - size * 0.5f) -
                    (size * 0.5f - radius);
                float py = Mathf.Abs(y + 0.5f - size * 0.5f) -
                    (size * 0.5f - radius);
                float outsideX = Mathf.Max(px, 0f);
                float outsideY = Mathf.Max(py, 0f);
                float distance = Mathf.Sqrt(outsideX * outsideX + outsideY * outsideY) +
                    Mathf.Min(Mathf.Max(px, py), 0f) - radius;
                byte alpha = (byte)Mathf.RoundToInt(
                    255f * Mathf.Clamp01(0.5f - distance));
                pixels[y * size + x] = new Color32(255, 255, 255, alpha);
            }
        }
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        feedRoundedSprite = Sprite.Create(texture, new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect,
            new Vector4(16f, 16f, 16f, 16f));
        return feedRoundedSprite;
    }

    private static Color FromHex(string hex)
    {
        return ColorUtility.TryParseHtmlString(hex, out Color color)
            ? color
            : Color.white;
    }

    private void StartAnchorScroll(RectTransform target, bool alignBottom = false)
    {
        StopAnchorScroll();

        if (target == null || feedScroll == null ||
            !feedScroll.gameObject.activeInHierarchy)
            return;

        anchorScrollRoutine = StartCoroutine(ScrollToAnchor(target, alignBottom));
    }


    private IEnumerator ScrollToAnchor(RectTransform target, bool alignBottom)
    {
        // Дать Canvas один кадр на включение панели и изменение текста.
        yield return null;

        if (target == null || !target.gameObject.activeInHierarchy ||
            feedScroll == null || feedContent == null ||
            !feedScroll.gameObject.activeInHierarchy)
        {
            anchorScrollRoutine = null;
            yield break;
        }

        Canvas.ForceUpdateCanvases();
        LayoutRebuilder.ForceRebuildLayoutImmediate(feedContent);

        RectTransform viewport = feedScroll.viewport != null
            ? feedScroll.viewport
            : feedScroll.GetComponent<RectTransform>();

        if (viewport == null)
        {
            anchorScrollRoutine = null;
            yield break;
        }

        float scrollableHeight = feedContent.rect.height - viewport.rect.height;
        if (scrollableHeight <= 0.5f)
        {
            anchorScrollRoutine = null;
            yield break;
        }

        // У голосования выравниваем нижнюю грань, чтобы варианты и статус
        // были видны при ограниченной высоте ленты.
        int edge = alignBottom ? 0 : 1;
        Vector3[] corners = new Vector3[4];
        target.GetWorldCorners(corners);
        float targetEdge = feedContent.InverseTransformPoint(corners[edge]).y;
        viewport.GetWorldCorners(corners);
        float viewportEdge = feedContent.InverseTransformPoint(corners[edge]).y;
        float offsetDown = viewportEdge - targetEdge;

        float start = feedScroll.verticalNormalizedPosition;
        float destination = Mathf.Clamp01(start - offsetDown / scrollableHeight);
        if (Mathf.Abs(start - destination) < 0.005f)
        {
            anchorScrollRoutine = null;
            yield break;
        }

        feedScroll.StopMovement();
        float elapsed = 0f;
        float lastAssigned = start;

        while (elapsed < AnchorScrollSeconds)
        {
            if (target == null || !target.gameObject.activeInHierarchy ||
                feedScroll == null || !feedScroll.gameObject.activeInHierarchy)
                break;

            // Пользователь двинул скролл колесом, тачпадом или перетаскиванием:
            // больше не перехватываем управление.
            if (Mathf.Abs(feedScroll.verticalNormalizedPosition -
                          lastAssigned) > ScrollInterruptionTolerance)
                break;

            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / AnchorScrollSeconds);
            t = t * t * (3f - 2f * t);
            lastAssigned = Mathf.Lerp(start, destination, t);
            feedScroll.verticalNormalizedPosition = lastAssigned;
            yield return null;
        }

        anchorScrollRoutine = null;
    }


    private void StopAnchorScroll()
    {
        if (anchorScrollRoutine == null)
            return;

        StopCoroutine(anchorScrollRoutine);
        anchorScrollRoutine = null;
    }

    private void ScrollToBottomIfVisible()
    {
        if (feedScroll == null || feedContent == null ||
            !feedScroll.gameObject.activeInHierarchy)
            return;

        Canvas.ForceUpdateCanvases();
        LayoutRebuilder.ForceRebuildLayoutImmediate(feedContent);
        feedScroll.StopMovement();
        feedScroll.verticalNormalizedPosition = 0f;
    }


    private bool CheckConfiguration()
    {
        bool configured =
            session != null &&
            roster != null &&
            registry != null &&
            messageInput != null &&
            sendMessageButton != null &&
            feedScroll != null &&
            feedContent != null &&
            feedEntryTemplate != null &&
            feedScroll.content == feedContent &&
            feedEntryTemplate.transform.parent == feedContent;

        if (!configured && !configurationErrorReported)
        {
            Debug.LogError(
                "BunkerChatFeed: назначьте Message Input, " +
                "Send Message Button, Feed Scroll, Feed Content " +
                "и Feed Entry Template. Шаблон должен быть " +
                "непосредственно внутри Feed Content.",
                this);

            configurationErrorReported = true;
        }

        if (configured)
        {
            configurationErrorReported = false;
        }

        return configured;
    }


    private bool IsChatPhase()
    {
        return session != null &&
            (session.Phase == BunkerPhase.CardStudy ||
             session.Phase == BunkerPhase.RoundOneEvent ||
             session.Phase == BunkerPhase.BetweenWeeks);
    }


    private void RequestSendMessage()
    {
        if (!CheckConfiguration() ||
            !IsSpawned ||
            !IsClient ||
            !IsChatPhase())
        {
            return;
        }

        if (!TryNormalizeMessage(
                messageInput.text,
                out string message))
        {
            Debug.LogWarning(
                "Сообщение не отправлено: введите от 1 до " +
                MaxMessageLength +
                " символов без управляющих символов.",
                this);

            return;
        }

        lastSubmittedText = message;
        SubmitMessageRpc(message);
    }


    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Everyone)]
    private void SubmitMessageRpc(
        string requestedMessage,
        RpcParams rpcParams = default)
    {
        if (!IsSpawned ||
            !IsServer ||
            !IsChatPhase())
        {
            return;
        }

        ulong senderId = rpcParams.Receive.SenderClientId;

        if (!NetworkManager.ConnectedClients.ContainsKey(senderId))
        {
            return;
        }

        if (!registry.TryGetServerSnapshot(out var participants))
        {
            return;
        }

        bool registeredHuman = false;

        foreach (var participant in participants)
        {
            if (participant.Kind ==
                    LobbyParticipantRegistry.ParticipantKind.Human &&
                participant.IsConnected &&
                participant.OwnerClientId.HasValue &&
                participant.OwnerClientId.Value == senderId)
            {
                registeredHuman = true;
                break;
            }
        }

        if (!registeredHuman ||
            !roster.TryGetServerNickname(
                senderId,
                out string nickname) ||
            !TryNormalizeMessage(
                requestedMessage,
                out string message))
        {
            return;
        }

        double now = Time.realtimeSinceStartupAsDouble;

        if (lastAcceptedTimes.TryGetValue(
                senderId,
                out double previousTime) &&
            now - previousTime < MessageIntervalSeconds)
        {
            return;
        }

        lastAcceptedTimes[senderId] = now;

        DeliverMessageRpc(senderId, nickname, message);
    }


    [Rpc(
        SendTo.ClientsAndHost,
        InvokePermission = RpcInvokePermission.Server)]
    private void DeliverMessageRpc(
        ulong authorClientId,
        string nickname,
        string message,
        RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId !=
                Unity.Netcode.NetworkManager.ServerClientId ||
            !IsClient ||
            !CheckConfiguration())
        {
            return;
        }

        bool wasAtBottom = feedScroll.verticalNormalizedPosition <= 0.08f;

        TMP_Text entry = CreateStyledFeedText(feedContent, "FeedMessage", 18f, FeedText);
        entry.richText = false;
        entry.raycastTarget = false;
        entry.text = nickname + " · " + message;
        entry.gameObject.SetActive(true);

        TrackCreatedFeedText(entry);

        if (authorClientId == NetworkManager.LocalClientId &&
            lastSubmittedText == message)
        {
            if (TryNormalizeMessage(
                    messageInput.text,
                    out string currentText) &&
                currentText == message)
            {
                messageInput.SetTextWithoutNotify("");
            }

            lastSubmittedText = null;
        }

        // Сообщение остаётся в хронологической ленте.
        // Блок первоначальной готовности больше не переставляем.
        if (wasAtBottom && anchorScrollRoutine == null)
            ScrollToBottomIfVisible();
    }


    private static bool TryNormalizeMessage(
        string source,
        out string message)
    {
        message = "";

        if (string.IsNullOrWhiteSpace(source) ||
            source.Length > MaxMessageLength)
        {
            return false;
        }

        string normalized = source
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Trim();

        if (normalized.Length == 0)
        {
            return false;
        }

        foreach (char character in normalized)
        {
            if (char.IsControl(character) && character != '\n')
            {
                return false;
            }
        }

        message = normalized;
        return true;
    }


    // Вызывается только сервером после подтверждённого действия в ServerCardDealer.
    // Отправляем минимальные публичные сведения именно о раскрытой карте.
    public void ServerPublishCardReveal(int participantId, string definitionId,
        string cardTitle, string cardType, bool usedHealing, string usedInstanceId = "", int food = 0)
    {
        if (!IsSpawned || !IsServer || session == null ||
            session.Phase != BunkerPhase.RoundOneEvent ||
            string.IsNullOrWhiteSpace(definitionId) ||
            string.IsNullOrWhiteSpace(cardTitle) ||
            !registry.TryGetServerSnapshot(out var participants))
            return;

        string name = null;
        foreach (var participant in participants)
        {
            if (participant.ParticipantId != participantId)
                continue;

            if (participant.Kind == LobbyParticipantRegistry.ParticipantKind.Bot)
            {
                if (!registry.TryGetServerBotName(participantId, out name))
                    return;
            }
            else if (participant.OwnerClientId.HasValue &&
                     roster.TryGetServerNickname(participant.OwnerClientId.Value,
                         out string nickname))
                name = nickname;
            break;
        }

        if (string.IsNullOrEmpty(name))
            return;

        if (food > 0 && !usedFoodHistory.TryAdd(usedInstanceId,
            (session.CurrentWeek, participantId, name, definitionId, cardTitle, food)))
            return;

        ShowCardRevealRpc(session.CurrentWeek, participantId, name,
            definitionId, cardTitle, cardType, usedHealing, usedInstanceId, food);
    }

    internal void ServerRestoreFoodUses(ulong client)
    {
        if (!IsServer)
            return;
        foreach (var entry in usedFoodHistory)
        {
            var use = entry.Value;
            ShowCardRevealRpc(use.Week, use.Participant, use.Name, use.Definition, use.Title,
                "baggage", false, entry.Key, use.Food, RpcTarget.Single(client, RpcTargetUse.Temp));
        }
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server, AllowTargetOverride = true)]
    private void ShowCardRevealRpc(int week, int participantId, string nickname,
        string definitionId, string cardTitle, string cardType,
        bool usedHealing, string usedInstanceId, int food, RpcParams rpcParams = default)
    {
        if (!IsClient || !IsSpawned || !CheckConfiguration() ||
            rpcParams.Receive.SenderClientId != Unity.Netcode.NetworkManager.ServerClientId)
            return;

        if (food > 0)
        {
            if (!shownFoodUses.Add(usedInstanceId))
                return;
        }
        else
        {
            if (!publicRevealTags.TryGetValue(participantId, out List<PublicRevealTag> tags))
                publicRevealTags[participantId] = tags = new List<PublicRevealTag>();
            if (!tags.Exists(tag => tag.Type == cardType && tag.Title == cardTitle))
                tags.Add(new PublicRevealTag { Type = cardType, Title = cardTitle });
        }

        // Каждый вызов — отдельное подтверждённое сервером действие.
        // Историю не перезаписываем и не сортируем повторно на клиенте.
        GameObject entry = new GameObject(
            "CardReveal_Week" + week + "_Participant" + participantId,
            typeof(RectTransform), typeof(Image),
            typeof(LayoutElement));
        RectTransform root = (RectTransform)entry.transform;
        root.SetParent(feedContent, false);
        root.localScale = Vector3.one;
        root.anchorMin = new Vector2(0f, 1f);
        root.anchorMax = new Vector2(1f, 1f);
        root.pivot = new Vector2(0.5f, 1f);
        root.sizeDelta = new Vector2(0f, 154f);

        Image background = entry.GetComponent<Image>();
        background.sprite = GetFeedRoundedSprite();
        background.type = Image.Type.Sliced;
        background.color = new Color(0.1098f, 0.0941f, 0.2235f, 0.98f);
        background.raycastTarget = false;
        LayoutElement element = entry.GetComponent<LayoutElement>();
        element.preferredHeight = 154f;
        element.minHeight = 154f;
        element.preferredWidth = feedContent != null && feedContent.rect.width > 0f
            ? Mathf.Min(1100f, feedContent.rect.width - 16f)
            : 900f;
        element.minWidth = 420f;
        element.flexibleWidth = 0f;

        string imagePath = GetRevealedCardPath(cardType, definitionId);
        Sprite sprite = imagePath == null ? null : Resources.Load<Sprite>(imagePath);

        GameObject imageObject = new GameObject("CardPreview",
            typeof(RectTransform), typeof(Image), typeof(Button));
        RectTransform imageRect = (RectTransform)imageObject.transform;
        imageRect.SetParent(root, false);
        imageRect.anchorMin = new Vector2(0f, 0.5f);
        imageRect.anchorMax = new Vector2(0f, 0.5f);
        imageRect.pivot = new Vector2(0f, 0.5f);
        imageRect.anchoredPosition = new Vector2(12f, 0f);
        imageRect.sizeDelta = new Vector2(93f, 132f);
        Image thumbnail = imageObject.GetComponent<Image>();
        thumbnail.sprite = sprite;
        thumbnail.preserveAspect = true;
        thumbnail.color = sprite == null
            ? new Color(0.28f, 0.31f, 0.37f, 1f)
            : Color.white;
        Button previewButton = imageObject.GetComponent<Button>();
        previewButton.transition = Selectable.Transition.None;
        previewButton.interactable = sprite != null;
        if (sprite != null)
            previewButton.onClick.AddListener(() => OpenCardPreview(sprite));

        string verb = food > 0 ? $"пополнил запас еды на {food}"
            : usedHealing ? "использовал лечебную карту" : "раскрыл карту";
        CreateCardRevealLayout(root, nickname, verb, cardType, cardTitle,
            week, sprite != null);

        entry.SetActive(true);
        entry.transform.SetAsLastSibling();
        createdEntries.Add(entry);
        StartAnchorScroll(root);
    }


    private void CreateCardRevealLayout(RectTransform root, string nickname,
        string verb, string cardType, string cardTitle, int week,
        bool hasPreview)
    {
        GameObject columnObject = new GameObject("CardRevealInfo",
            typeof(RectTransform), typeof(VerticalLayoutGroup),
            typeof(LayoutElement));
        RectTransform column = (RectTransform)columnObject.transform;
        column.SetParent(root, false);
        column.anchorMin = new Vector2(0f, 0f);
        column.anchorMax = new Vector2(1f, 1f);
        column.offsetMin = new Vector2(118f, 12f);
        column.offsetMax = new Vector2(-12f, -12f);

        VerticalLayoutGroup group = columnObject.GetComponent<VerticalLayoutGroup>();
        group.padding = new RectOffset(0, 0, 0, 0);
        group.spacing = 5f;
        group.childAlignment = TextAnchor.UpperLeft;
        group.childControlWidth = true;
        group.childControlHeight = true;
        group.childForceExpandWidth = true;
        group.childForceExpandHeight = false;

        LayoutElement columnLayout = columnObject.GetComponent<LayoutElement>();
        columnLayout.flexibleWidth = 1f;
        columnLayout.flexibleHeight = 1f;

        TMP_Text title = CreateRevealLabel(column, "RevealTitle", 20f,
            FeedText, nickname + "  ·  " + verb, true);
        title.gameObject.SetActive(true);

        Color accent = GetCardAccent(cardType);
        CreateRevealPill(column, "RevealCategory", accent,
            GetCardCategoryName(cardType) + "  ·  " + cardTitle);
        CreateRevealPill(column, "RevealWeek", FromHex("#37355D"),
            "Неделя " + week);

        string hint = hasPreview
            ? "Нажмите на изображение, чтобы открыть карту"
            : "Изображение карты недоступно";
        TMP_Text hintText = CreateRevealLabel(column, "RevealHint", 16f,
            FromHex("#C2BAD9"), hint, false);
        hintText.gameObject.SetActive(true);
    }

    private TMP_Text CreateRevealLabel(Transform parent, string objectName,
        float fontSize, Color color, string value, bool bold)
    {
        TMP_Text label = Instantiate(feedEntryTemplate, parent, false);
        label.gameObject.name = objectName;
        label.gameObject.SetActive(true);
        label.richText = false;
        label.fontSize = fontSize;
        label.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
        label.color = color;
        label.alignment = TextAlignmentOptions.MidlineLeft;
        label.textWrappingMode = TextWrappingModes.Normal;
        label.overflowMode = TextOverflowModes.Ellipsis;
        label.text = value;
        label.raycastTarget = false;

        LayoutElement layout = label.GetComponent<LayoutElement>();
        if (layout == null)
            layout = label.gameObject.AddComponent<LayoutElement>();
        layout.minHeight = fontSize + 7f;
        layout.preferredHeight = fontSize + 7f;
        layout.flexibleWidth = 1f;
        return label;
    }

    private void CreateRevealPill(Transform parent, string objectName,
        Color accent, string value)
    {
        GameObject pill = new GameObject(objectName, typeof(RectTransform),
            typeof(Image), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
        pill.transform.SetParent(parent, false);
        Image background = pill.GetComponent<Image>();
        background.sprite = GetFeedRoundedSprite();
        background.type = Image.Type.Sliced;
        background.color = new Color(accent.r, accent.g, accent.b, 0.22f);
        background.raycastTarget = false;

        HorizontalLayoutGroup group = pill.GetComponent<HorizontalLayoutGroup>();
        group.padding = new RectOffset(10, 10, 4, 4);
        group.spacing = 8f;
        group.childAlignment = TextAnchor.MiddleLeft;
        group.childControlWidth = true;
        group.childControlHeight = true;
        group.childForceExpandWidth = false;
        group.childForceExpandHeight = false;

        LayoutElement layout = pill.GetComponent<LayoutElement>();
        layout.minHeight = 30f;
        layout.preferredHeight = 30f;
        layout.flexibleWidth = 1f;

        GameObject icon = new GameObject("Icon", typeof(RectTransform),
            typeof(Image), typeof(LayoutElement));
        icon.transform.SetParent(pill.transform, false);
        Image iconImage = icon.GetComponent<Image>();
        iconImage.color = accent;
        iconImage.raycastTarget = false;
        LayoutElement iconLayout = icon.GetComponent<LayoutElement>();
        iconLayout.preferredWidth = 8f;
        iconLayout.preferredHeight = 8f;
        iconLayout.minWidth = 8f;
        iconLayout.minHeight = 8f;

        TMP_Text label = CreateRevealLabel(pill.transform, "Label", 16f,
            FeedText, value, false);
        label.overflowMode = TextOverflowModes.Truncate;
        label.GetComponent<LayoutElement>().preferredHeight = 22f;
    }

    private static Color GetCardAccent(string cardType)
    {
        switch (cardType)
        {
            case "profession": return FromHex("#5A5650");
            case "age": return FromHex("#9A6236");
            case "health": return FromHex("#4D9635");
            case "phobia": return FromHex("#C13C3A");
            case "fact": return FromHex("#9B9995");
            case "hobby": return FromHex("#A13D83");
            case "baggage": return FromHex("#4F6FC2");
            default: return FromHex("#A096D2");
        }
    }

    private static string GetRevealedCardPath(string type, string definitionId)
    {
        if (string.IsNullOrEmpty(definitionId)) return null;
        string folder;
        switch (type)
        {
            case "profession": folder = "Professions"; break;
            case "age": folder = "Ages"; break;
            case "health": folder = "Health"; break;
            case "phobia": folder = "Phobias"; break;
            case "fact": folder = "Facts"; break;
            case "hobby": folder = "Hobbies"; break;
            case "baggage": folder = "Baggage"; break;
            default: return null;
        }
        return "UI/Cards/" + folder + "/" + definitionId;
    }


    private static string GetCardCategoryName(string type)
    {
        switch (type)
        {
            case "profession": return "Профессия";
            case "age": return "Возраст";
            case "health": return "Здоровье";
            case "phobia": return "Фобия";
            case "fact": return "Факт";
            case "hobby": return "Хобби";
            case "baggage": return "Багаж";
            default: return "Карта";
        }
    }


    private GameObject currentCardPreview;

    private void OpenCardPreview(Sprite sprite)
    {
        if (sprite == null || feedScroll == null) return;
        CloseCardPreview();
        Canvas canvas = feedScroll.GetComponentInParent<Canvas>();
        if (canvas == null) return;

        GameObject overlay = new GameObject("CardPreviewOverlay",
            typeof(RectTransform), typeof(Image), typeof(Button));
        overlay.transform.SetParent(canvas.transform, false);
        RectTransform overlayRect = (RectTransform)overlay.transform;
        overlayRect.anchorMin = Vector2.zero;
        overlayRect.anchorMax = Vector2.one;
        overlayRect.offsetMin = Vector2.zero;
        overlayRect.offsetMax = Vector2.zero;
        Image backdrop = overlay.GetComponent<Image>();
        backdrop.color = new Color(0f, 0f, 0f, 0.86f);
        Button close = overlay.GetComponent<Button>();
        close.transition = Selectable.Transition.None;
        close.onClick.AddListener(CloseCardPreview);

        GameObject cardObject = new GameObject("FullCardImage",
            typeof(RectTransform), typeof(Image));
        RectTransform cardRect = (RectTransform)cardObject.transform;
        cardRect.SetParent(overlayRect, false);
        cardRect.anchorMin = new Vector2(0.5f, 0.5f);
        cardRect.anchorMax = new Vector2(0.5f, 0.5f);
        cardRect.pivot = new Vector2(0.5f, 0.5f);
        RectTransform canvasRect = (RectTransform)canvas.transform;
        float maxHeight = canvasRect.rect.height * 0.82f;
        float maxWidth = canvasRect.rect.width * 0.75f;
        float ratio = (float)sprite.rect.width / sprite.rect.height;
        float height = Mathf.Min(maxHeight, maxWidth / ratio);
        cardRect.sizeDelta = new Vector2(height * ratio, height);
        Image cardImage = cardObject.GetComponent<Image>();
        cardImage.sprite = sprite;
        cardImage.preserveAspect = true;
        cardImage.raycastTarget = false;
        currentCardPreview = overlay;
    }


    private void CloseCardPreview()
    {
        if (currentCardPreview != null)
        {
            Destroy(currentCardPreview);
            currentCardPreview = null;
        }
    }


    private void ClearCreatedEntries()
    {
        foreach (GameObject entry in createdEntries)
        {
            if (entry != null)
            {
                entry.SetActive(false);
                Destroy(entry);
            }
        }

        createdEntries.Clear();
    }


    public override void OnNetworkDespawn()
    {
        StopAnchorScroll();
        lastAcceptedTimes.Clear();
        usedFoodHistory.Clear();
        shownFoodUses.Clear();
        lastSubmittedText = null;
        ClearCreatedEntries();
        DisableExileButtons();
        displayedExileWeek = -1;
        displayedExileRound = -1;
        exileVoteSubmitted = false;
        CloseCardPreview();

        if (messageInput != null)
        {
            messageInput.SetTextWithoutNotify("");
        }
    }


    public override void OnDestroy()
    {
        if (sendMessageButton != null)
        {
            sendMessageButton.onClick.RemoveListener(
                RequestSendMessage);
        }

        base.OnDestroy();
    }
}

internal sealed class ExileVoteButtonVisual : MonoBehaviour,
    IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler,
    IPointerUpHandler
{
    private Image background;
    private Outline outline;
    private Color targetColor;
    private bool selected;
    private bool disabled;
    private bool pressed;
    private CanvasGroup canvasGroup;
    private RectTransform rectTransform;
    private Coroutine entranceRoutine;

    private static readonly Color NormalColor = FromHex("#26213F");
    private static readonly Color HoverColor = FromHex("#37355D");
    private static readonly Color SelectedColor = FromHex("#1C1839");
    private static readonly Color DisabledColor = FromHex("#211D36");
    private static readonly Color Accent = FromHex("#44A1D7");
    private static readonly Color Transparent = new Color(0f, 0f, 0f, 0f);

    public void Initialize(Image image, Outline border)
    {
        background = image;
        outline = border;
        rectTransform = transform as RectTransform;
        canvasGroup = gameObject.GetComponent<CanvasGroup>();
        if (canvasGroup == null)
            canvasGroup = gameObject.AddComponent<CanvasGroup>();
        targetColor = NormalColor;
        if (background != null)
            background.color = NormalColor;
        canvasGroup.alpha = 1f;
        rectTransform.localScale = Vector3.one;
    }

    public void SetSelected(bool value)
    {
        selected = value;
        disabled = false;
        targetColor = value ? SelectedColor : NormalColor;
        if (outline != null)
        {
            outline.enabled = value;
            outline.effectColor = Accent;
        }
    }

    public void SetDisabled()
    {
        if (selected)
            return;
        disabled = true;
        targetColor = DisabledColor;
    }

    public void PlayEntrance(float delay)
    {
        if (entranceRoutine != null)
            StopCoroutine(entranceRoutine);
        entranceRoutine = StartCoroutine(EntranceRoutine(delay));
    }

    private IEnumerator EntranceRoutine(float delay)
    {
        if (canvasGroup == null || rectTransform == null)
            yield break;
        canvasGroup.alpha = 0f;
        rectTransform.localScale = new Vector3(0.96f, 0.96f, 1f);
        float elapsed = 0f;
        while (elapsed < delay)
        {
            elapsed += Time.unscaledDeltaTime;
            yield return null;
        }
        float duration = 0.24f;
        elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            t = 1f - Mathf.Pow(1f - t, 3f);
            canvasGroup.alpha = t;
            rectTransform.localScale = Vector3.Lerp(
                new Vector3(0.96f, 0.96f, 1f), Vector3.one, t);
            yield return null;
        }
        canvasGroup.alpha = 1f;
        rectTransform.localScale = Vector3.one;
        entranceRoutine = null;
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        if (selected || disabled)
            return;
        targetColor = HoverColor;
        if (outline != null)
        {
            outline.enabled = true;
            outline.effectColor = Accent;
        }
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        if (selected || disabled)
            return;
        targetColor = NormalColor;
        if (outline != null)
            outline.enabled = false;
    }

    public void OnPointerDown(PointerEventData eventData)
    {
        if (selected || disabled)
            return;

        pressed = true;
        targetColor = SelectedColor;
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        if (!pressed)
            return;

        pressed = false;
        if (!selected && !disabled)
            targetColor = HoverColor;
    }

    private void Update()
    {
        if (background == null)
            return;
        float speed = 1f - Mathf.Exp(-16f * Time.unscaledDeltaTime);
        background.color = Color.Lerp(background.color, targetColor, speed);
        if (rectTransform != null)
        {
            Vector3 targetScale = pressed && !selected && !disabled
                ? new Vector3(0.985f, 0.985f, 1f)
                : Vector3.one;
            rectTransform.localScale = Vector3.Lerp(
                rectTransform.localScale, targetScale, speed);
        }
    }

    private static Color FromHex(string hex)
    {
        return ColorUtility.TryParseHtmlString(hex, out Color result)
            ? result
            : Color.white;
    }
}
