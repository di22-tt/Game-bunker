using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public sealed class RoundOutcomePopup : MonoBehaviour
{
    public const int SortingOrder = short.MaxValue - 1;

    private const float EnterSeconds = 0.28f;
    private const int Padding = 30;
    private const int Gap = 14;
    private const float ButtonHeight = 58f;
    private static readonly Color TextLight = new Color32(240, 237, 248, 255);
    private static readonly Color TextMuted = new Color32(199, 193, 221, 255);
    private static readonly Color Surface = new Color32(28, 24, 57, 255);

    private sealed class Notice
    {
        public int Week;
        public string Title;
        public string Context;
        public string Body;
        public string Consequences;
        public Color Accent;
        public Action Acknowledge;
    }

    private readonly Queue<Notice> notices = new();
    private RectTransform backdrop;
    private RectTransform dialog;
    private CanvasGroup visibility;
    private TMP_FontAsset font;
    private TMP_Text weekText;
    private TMP_Text titleText;
    private TMP_Text contextText;
    private TMP_Text bodyText;
    private TMP_Text consequencesText;
    private ScrollRect scroll;
    private Button confirm;
    private Vector2 lastScreenSize;

    public static RoundOutcomePopup Create(TMP_Text anchor, Sprite surface)
    {
        Canvas canvas = anchor.GetComponentInParent<Canvas>(true);
        if (canvas == null)
            return null;

        RectTransform root = CreateRect(canvas.rootCanvas.transform, "RoundOutcomePopup");
        var overlayCanvas = root.gameObject.AddComponent<Canvas>();
        overlayCanvas.overrideSorting = true;
        overlayCanvas.sortingOrder = SortingOrder;
        root.gameObject.AddComponent<GraphicRaycaster>();
        var popup = root.gameObject.AddComponent<RoundOutcomePopup>();
        popup.Build(root, anchor.font, surface);
        root.gameObject.SetActive(false);
        return popup;
    }

    public void Enqueue(int week, string title, string context, string body,
        string consequences, Color accent, Action acknowledge = null)
    {
        notices.Enqueue(new Notice
        {
            Week = week,
            Title = title,
            Context = context,
            Body = body,
            Consequences = consequences,
            Accent = accent,
            Acknowledge = acknowledge
        });
        if (notices.Count == 1)
            ShowCurrent();
    }

    private void Build(RectTransform root, TMP_FontAsset sourceFont, Sprite surface)
    {
        backdrop = root;
        Stretch(backdrop);
        backdrop.gameObject.AddComponent<Image>().color = new Color32(2, 2, 6, 215);
        visibility = backdrop.gameObject.AddComponent<CanvasGroup>();
        font = sourceFont;

        dialog = CreateRect(backdrop, "OutcomeDialog");
        dialog.anchorMin = dialog.anchorMax = new Vector2(0.5f, 0.5f);
        dialog.anchoredPosition = Vector2.zero;
        Image card = dialog.gameObject.AddComponent<Image>();
        card.sprite = surface;
        card.type = surface == null ? Image.Type.Simple : Image.Type.Sliced;
        card.color = Surface;
        var stack = AddStack(dialog, Gap);
        stack.padding = new RectOffset(Padding, Padding, Padding, Padding);

        weekText = AddText(dialog, "Week", 19f, TextMuted, true);
        titleText = AddText(dialog, "Title", 43f, TextLight, true);

        RectTransform scrollArea = CreateRect(dialog, "OutcomeScroll");
        scrollArea.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1f;
        scroll = scrollArea.gameObject.AddComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 28f;

        RectTransform viewport = CreateRect(scrollArea, "OutcomeViewport");
        Stretch(viewport);
        viewport.gameObject.AddComponent<Image>().color = Color.clear;
        viewport.gameObject.AddComponent<RectMask2D>();
        scroll.viewport = viewport;

        RectTransform details = CreateRect(viewport, "OutcomeDetails");
        details.anchorMin = new Vector2(0f, 1f);
        details.anchorMax = Vector2.one;
        details.pivot = new Vector2(0.5f, 1f);
        details.sizeDelta = details.anchoredPosition = Vector2.zero;
        AddStack(details, Gap);
        details.gameObject.AddComponent<ContentSizeFitter>().verticalFit =
            ContentSizeFitter.FitMode.PreferredSize;
        scroll.content = details;

        contextText = AddText(details, "Context", 23f, TextMuted, true);
        bodyText = AddText(details, "Details", 23f, TextLight);
        consequencesText = AddText(details, "Consequences", 22f, TextLight, true);

        RectTransform buttonRect = CreateRect(dialog, "Acknowledge");
        buttonRect.gameObject.AddComponent<LayoutElement>().preferredHeight = ButtonHeight;
        Image buttonImage = buttonRect.gameObject.AddComponent<Image>();
        buttonImage.sprite = surface;
        buttonImage.type = card.type;
        buttonImage.color = new Color32(120, 209, 250, 255);
        confirm = buttonRect.gameObject.AddComponent<Button>();
        confirm.targetGraphic = buttonImage;
        confirm.navigation = new Navigation { mode = Navigation.Mode.Explicit };
        confirm.onClick.AddListener(Acknowledge);

        TMP_Text buttonText = AddText(buttonRect, "Label", 22f, Surface, true);
        Stretch(buttonText.rectTransform);
        buttonText.alignment = TextAlignmentOptions.Center;
        buttonText.text = "Понятно";
    }

    private void ShowCurrent()
    {
        Notice notice = notices.Peek();
        weekText.text = $"НЕДЕЛЯ {notice.Week}";
        titleText.text = notice.Title;
        titleText.color = notice.Accent;
        SetOptionalText(contextText, notice.Context);
        SetOptionalText(bodyText, notice.Body);
        SetOptionalText(consequencesText, notice.Consequences);

        bool opening = !gameObject.activeSelf;
        if (opening)
        {
            visibility.alpha = 0f;
            visibility.interactable = false;
            EventSystem.current?.SetSelectedGameObject(null);
            gameObject.SetActive(true);
        }

        FitToScreen();
        LayoutRebuilder.ForceRebuildLayoutImmediate(dialog);
        scroll.StopMovement();
        scroll.verticalNormalizedPosition = 1f;
        if (opening)
            StartCoroutine(Appear());
    }

    private void Acknowledge()
    {
        if (!visibility.interactable || notices.Count == 0)
            return;

        Action acknowledge = notices.Dequeue().Acknowledge;
        if (notices.Count == 0)
        {
            if (EventSystem.current?.currentSelectedGameObject == confirm.gameObject)
                EventSystem.current.SetSelectedGameObject(null);
            gameObject.SetActive(false);
        }
        else
        {
            ShowCurrent();
        }
        acknowledge?.Invoke();
    }

    private IEnumerator Appear()
    {
        float elapsed = 0f;
        while (elapsed < EnterSeconds)
        {
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / EnterSeconds));
            visibility.alpha = t;
            float scale = Mathf.Lerp(0.97f, 1f, t);
            dialog.localScale = new Vector3(scale, scale, 1f);
            yield return null;
            elapsed += Time.unscaledDeltaTime;
        }
        visibility.alpha = 1f;
        dialog.localScale = Vector3.one;
        visibility.interactable = true;
        EventSystem.current?.SetSelectedGameObject(confirm.gameObject);
    }

    private void LateUpdate()
    {
        if (backdrop.rect.size != lastScreenSize)
            FitToScreen();
    }

    private void FitToScreen()
    {
        lastScreenSize = backdrop.rect.size;
        float width = Mathf.Min(970f, lastScreenSize.x * 0.89f);
        float textWidth = Mathf.Max(1f, width - 2f * Padding);
        float detailsHeight = 0f;
        foreach (TMP_Text detail in new[] { contextText, bodyText, consequencesText })
        {
            if (!detail.gameObject.activeSelf)
                continue;
            if (detailsHeight > 0f)
                detailsHeight += Gap;
            detailsHeight += TextHeight(detail, textWidth);
        }
        float height = TextHeight(weekText, textWidth) + TextHeight(titleText, textWidth) +
            detailsHeight + ButtonHeight + 3f * Gap + 2f * Padding;
        dialog.sizeDelta = new Vector2(width, Mathf.Min(height, lastScreenSize.y * 0.86f));
    }

    private static float TextHeight(TMP_Text text, float width) =>
        Mathf.Ceil(text.GetPreferredValues(text.text, width, 0f).y);

    private static void SetOptionalText(TMP_Text text, string value)
    {
        text.text = value;
        text.gameObject.SetActive(!string.IsNullOrWhiteSpace(value));
    }

    private TMP_Text AddText(Transform parent, string name, float size, Color color, bool bold = false)
    {
        var text = CreateRect(parent, name).gameObject.AddComponent<TextMeshProUGUI>();
        text.font = font;
        text.fontSize = size;
        text.color = color;
        text.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
        text.richText = false;
        text.raycastTarget = false;
        text.textWrappingMode = TextWrappingModes.Normal;
        return text;
    }

    private static VerticalLayoutGroup AddStack(RectTransform rect, float spacing)
    {
        var layout = rect.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.spacing = spacing;
        layout.childControlWidth = layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        return layout;
    }

    private static RectTransform CreateRect(Transform parent, string name)
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        return rect;
    }

    private static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
    }
}
