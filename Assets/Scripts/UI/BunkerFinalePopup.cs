using System;
using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public sealed class BunkerFinalePopup : MonoBehaviour
{
    [Serializable]
    public sealed class Report
    {
        public string subtitle;
        public string headline;
        public string verdict;
        public string epilogue;
        public string highlight;
        public string[] inside;
        public string[] outside;
        public string[] dead;
        public string[] weeks;
    }

    private static readonly Color Surface = new Color32(28, 24, 57, 255);
    private static readonly Color Card = new Color32(55, 53, 93, 255);
    private static readonly Color Pink = new Color32(247, 55, 133, 255);
    private static readonly Color Blue = new Color32(68, 161, 215, 255);
    private static readonly Color Muted = new Color32(180, 171, 219, 255);
    private static readonly Color Light = new Color32(244, 240, 254, 255);

    private TMP_FontAsset font;
    private CanvasGroup visibility;
    private RectTransform panel;

    public static GameObject Show(Canvas root, TMP_FontAsset font, Report report,
        BunkerFinaleNavigation navigation, Func<bool> restart)
    {
        var overlay = CreateRect(root.transform, "BunkerFinale");
        Stretch(overlay, Vector2.zero, Vector2.one);
        overlay.SetAsLastSibling();

        var canvas = overlay.gameObject.AddComponent<Canvas>();
        canvas.overrideSorting = true;
        canvas.sortingOrder = RoundOutcomePopup.SortingOrder - 1;
        overlay.gameObject.AddComponent<GraphicRaycaster>();
        var popup = overlay.gameObject.AddComponent<BunkerFinalePopup>();
        popup.font = font;
        popup.Build(overlay, report, navigation, restart);
        popup.StartCoroutine(popup.Appear());
        return overlay.gameObject;
    }

    private void Build(RectTransform overlay, Report report,
        BunkerFinaleNavigation navigation, Func<bool> restart)
    {
        overlay.gameObject.AddComponent<Image>().color = new Color32(2, 2, 6, 240);
        visibility = overlay.gameObject.AddComponent<CanvasGroup>();
        visibility.alpha = 0;
        visibility.interactable = false;

        panel = CreateRect(overlay, "Итоги партии");
        Stretch(panel, new Vector2(0.10f, 0.07f), new Vector2(0.90f, 0.93f));
        panel.gameObject.AddComponent<Image>().color = Surface;
        AddVerticalLayout(panel, 12, new RectOffset(20, 20, 16, 16));

        AddText(panel, "ЖУРНАЛ БУНКЕРА ЗАКРЫТ", 26, Pink, true);
        AddText(panel, report.subtitle, 17, Muted);

        var scrollArea = CreateRect(panel, "Прокрутка отчёта");
        scrollArea.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1;
        var scroll = scrollArea.gameObject.AddComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;

        var viewport = CreateRect(scrollArea, "Область просмотра");
        Stretch(viewport, Vector2.zero, Vector2.one);
        viewport.gameObject.AddComponent<Image>().color = Surface;
        viewport.gameObject.AddComponent<RectMask2D>();
        scroll.viewport = viewport;

        var content = CreateRect(viewport, "Отчёт");
        Stretch(content, new Vector2(0, 1), Vector2.one);
        content.pivot = new Vector2(0.5f, 1);
        AddVerticalLayout(content, 10, new RectOffset(0, 0, 0, 8));
        content.gameObject.AddComponent<ContentSizeFitter>().verticalFit =
            ContentSizeFitter.FitMode.PreferredSize;
        scroll.content = content;

        AddText(content, report.headline, 30, Light, true);
        AddText(content, string.IsNullOrWhiteSpace(report.epilogue)
            ? report.verdict : report.epilogue, 19, Light);

        var roster = CreateRect(content, "Судьбы персонажей");
        var columns = roster.gameObject.AddComponent<HorizontalLayoutGroup>();
        columns.spacing = 8;
        columns.childControlWidth = true;
        columns.childControlHeight = true;
        columns.childForceExpandWidth = true;
        AddRosterColumn(roster, "В бункере", report.inside, Blue);
        AddRosterColumn(roster, "Изгнаны", report.outside, Muted);
        AddRosterColumn(roster, "Погибли", report.dead, Pink);

        AddText(content, report.highlight, 18, Light);
        var toggle = AddButton(content, "Показать хронику", Card, out var toggleText);
        var timeline = CreateRect(content, "Хроника партии");
        AddVerticalLayout(timeline, 10, new RectOffset(0, 0, 0, 0));
        for (int i = 0; i < report.weeks.Length; i++)
        {
            var week = CreateRect(timeline, $"Неделя {i + 1}");
            week.gameObject.AddComponent<Image>().color = Card;
            AddVerticalLayout(week, 4, new RectOffset(12, 12, 10, 10));
            AddText(week, $"НЕДЕЛЯ {i + 1}", 16, Muted, true);
            AddText(week, report.weeks[i], 18, Light);
        }

        timeline.gameObject.SetActive(false);
        toggle.onClick.AddListener(() =>
        {
            bool expanded = !timeline.gameObject.activeSelf;
            timeline.gameObject.SetActive(expanded);
            toggleText.text = expanded ? "Свернуть хронику" : "Показать хронику";
        });

        if (restart != null)
        {
            var replay = AddButton(panel, "Начать заново", Blue, out var replayText);
            replayText.color = Surface;
            replay.onClick.AddListener(() =>
            {
                if (restart())
                    replay.interactable = false;
            });
        }

        var leave = AddButton(panel, "В главное меню", Card, out _);
        leave.onClick.AddListener(navigation.ReturnToMenu);
        navigation.WatchFinale();

        scroll.verticalNormalizedPosition = 1;
    }

    private IEnumerator Appear()
    {
        const float duration = 0.65f;
        float elapsed = 0;
        while (elapsed < duration)
        {
            float progress = Mathf.Clamp01(elapsed / duration);
            float eased = progress * progress * (3f - 2f * progress);
            visibility.alpha = eased;
            float scale = Mathf.Lerp(0.96f, 1f, eased);
            panel.localScale = new Vector3(scale, scale, 1f);
            yield return null;
            elapsed += Time.unscaledDeltaTime;
        }

        visibility.alpha = 1;
        panel.localScale = Vector3.one;
        visibility.interactable = true;
    }

    private void AddRosterColumn(RectTransform parent, string title, string[] names, Color accent)
    {
        var column = CreateRect(parent, title);
        column.gameObject.AddComponent<Image>().color = Card;
        column.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
        AddVerticalLayout(column, 5, new RectOffset(10, 10, 10, 10));
        AddText(column, $"{title} · {names.Length}", 17, accent, true);
        AddText(column, names.Length == 0 ? "—" : string.Join("\n", names), 17, Light);
    }

    private Button AddButton(RectTransform parent, string label, Color color, out TMP_Text title)
    {
        var rect = CreateRect(parent, label);
        rect.gameObject.AddComponent<LayoutElement>().preferredHeight = 42;
        var image = rect.gameObject.AddComponent<Image>();
        image.color = color;
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;

        title = AddText(rect, label, 18, Light, true);
        Stretch((RectTransform)title.transform, Vector2.zero, Vector2.one);
        title.alignment = TextAlignmentOptions.Center;
        return button;
    }

    private TMP_Text AddText(RectTransform parent, string value, float size, Color color, bool bold = false)
    {
        var rect = CreateRect(parent, "Текст");
        var text = rect.gameObject.AddComponent<TextMeshProUGUI>();
        text.font = font;
        text.fontSize = size;
        text.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
        text.color = color;
        text.richText = false;
        text.textWrappingMode = TextWrappingModes.Normal;
        text.raycastTarget = false;
        text.text = value;
        return text;
    }

    private static void AddVerticalLayout(RectTransform parent, float spacing, RectOffset padding)
    {
        var layout = parent.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.padding = padding;
        layout.spacing = spacing;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
    }

    private static RectTransform CreateRect(Transform parent, string name)
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        return rect;
    }

    private static void Stretch(RectTransform rect, Vector2 min, Vector2 max)
    {
        rect.anchorMin = min;
        rect.anchorMax = max;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }
}
