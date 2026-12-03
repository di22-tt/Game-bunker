using System;
using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public sealed class EventVotingPopup : MonoBehaviour
{
    private const float EnterSeconds = 0.32f;
    private const float ExitSeconds = 0.22f;
    private const int Padding = 28;
    private const int Gap = 14;
    private const float HeadingHeight = 32f;

    private RectTransform backdrop;
    private RectTransform dialog;
    private CanvasGroup visibility;
    private RectTransform content;
    private RectTransform footer;
    private VerticalLayoutGroup contentLayout;
    private RectOffset feedPadding;
    private Image feedSurface;
    private bool feedSurfaceEnabled;
    private Placement contentInFeed;
    private Placement footerInFeed;
    private Button[] options;
    private Navigation[] feedNavigation;
    private Vector2 lastScreenSize;
    private Coroutine animation;
    private Action dismissed;
    private bool closing;

    public static EventVotingPopup Show(RectTransform content, RectTransform footer,
        TMP_FontAsset font, Sprite surface, Button[] options, Action onDismissed)
    {
        Canvas canvas = content.GetComponentInParent<Canvas>(true);
        VerticalLayoutGroup layout = content.GetComponent<VerticalLayoutGroup>();
        if (canvas == null || layout == null || footer == null)
            return null;

        var root = new GameObject("EventVotingPopup", typeof(RectTransform),
            typeof(Canvas), typeof(GraphicRaycaster), typeof(CanvasGroup), typeof(Image));
        var popup = root.AddComponent<EventVotingPopup>();
        popup.Build(canvas.rootCanvas, content, footer, layout, font, surface, options);
        popup.dismissed = onDismissed;
        popup.animation = popup.StartCoroutine(popup.Appear());
        return popup;
    }

    private void Build(Canvas canvas, RectTransform eventContent, RectTransform voteStatus,
        VerticalLayoutGroup layout, TMP_FontAsset font, Sprite surface, Button[] buttons)
    {
        backdrop = (RectTransform)transform;
        backdrop.SetParent(canvas.transform, false);
        Stretch(backdrop);
        backdrop.SetAsLastSibling();
        var overlayCanvas = GetComponent<Canvas>();
        overlayCanvas.overrideSorting = true;
        overlayCanvas.sortingOrder = 100;
        GetComponent<Image>().color = new Color32(2, 2, 6, 215);
        visibility = GetComponent<CanvasGroup>();
        visibility.alpha = 0f;
        visibility.interactable = false;

        var cardObject = new GameObject("VotingDialog", typeof(RectTransform),
            typeof(Image), typeof(VerticalLayoutGroup));
        dialog = (RectTransform)cardObject.transform;
        dialog.SetParent(backdrop, false);
        dialog.anchorMin = dialog.anchorMax = new Vector2(0.5f, 0.5f);
        dialog.anchoredPosition = Vector2.zero;
        Image card = cardObject.GetComponent<Image>();
        card.sprite = surface;
        card.type = Image.Type.Sliced;
        card.color = new Color32(28, 24, 57, 255);
        var stack = cardObject.GetComponent<VerticalLayoutGroup>();
        stack.padding = new RectOffset(Padding, Padding, Padding, Padding);
        stack.spacing = Gap;
        stack.childControlWidth = stack.childControlHeight = true;
        stack.childForceExpandWidth = true;
        stack.childForceExpandHeight = false;

        var headingObject = new GameObject("Heading", typeof(RectTransform),
            typeof(TextMeshProUGUI), typeof(LayoutElement));
        headingObject.transform.SetParent(dialog, false);
        headingObject.GetComponent<LayoutElement>().preferredHeight = HeadingHeight;
        var heading = headingObject.GetComponent<TextMeshProUGUI>();
        heading.font = font;
        heading.text = "ГОЛОСОВАНИЕ ЗА СОБЫТИЕ";
        heading.fontSize = 21f;
        heading.fontStyle = FontStyles.Bold;
        heading.alignment = TextAlignmentOptions.MidlineLeft;
        heading.color = new Color32(120, 209, 250, 255);
        heading.raycastTarget = false;

        var scrollObject = new GameObject("VotingScroll", typeof(RectTransform),
            typeof(ScrollRect), typeof(LayoutElement));
        scrollObject.transform.SetParent(dialog, false);
        scrollObject.GetComponent<LayoutElement>().flexibleHeight = 1f;
        var scroll = scrollObject.GetComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 28f;

        var viewportObject = new GameObject("VotingViewport", typeof(RectTransform),
            typeof(Image), typeof(RectMask2D));
        var viewport = (RectTransform)viewportObject.transform;
        viewport.SetParent(scrollObject.transform, false);
        Stretch(viewport);
        viewportObject.GetComponent<Image>().color = Color.clear;

        content = eventContent;
        footer = voteStatus;
        contentInFeed = new Placement(content);
        footerInFeed = new Placement(footer);
        contentLayout = layout;
        feedPadding = layout.padding;
        layout.padding = new RectOffset();
        feedSurface = content.GetComponent<Image>();
        if (feedSurface != null)
        {
            feedSurfaceEnabled = feedSurface.enabled;
            feedSurface.enabled = false;
        }

        footer.SetParent(dialog, false);
        content.SetParent(viewport, false);
        content.anchorMin = new Vector2(0f, 1f);
        content.anchorMax = Vector2.one;
        content.pivot = new Vector2(0.5f, 1f);
        content.anchoredPosition = Vector2.zero;
        content.sizeDelta = Vector2.zero;
        scroll.viewport = viewport;
        scroll.content = content;

        options = buttons;
        feedNavigation = new Navigation[options.Length];
        for (int i = 0; i < options.Length; i++)
            feedNavigation[i] = options[i].navigation;
        EventSystem.current?.SetSelectedGameObject(null);
        FitToScreen();
    }

    private static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
    }

    private void LateUpdate()
    {
        if (backdrop.rect.size != lastScreenSize)
            FitToScreen();
    }

    private void FitToScreen()
    {
        lastScreenSize = backdrop.rect.size;
        float width = Mathf.Min(1150f, lastScreenSize.x * 0.88f);
        dialog.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
        LayoutRebuilder.ForceRebuildLayoutImmediate(dialog);
        float contentHeight = LayoutUtility.GetPreferredHeight(content);
        content.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, contentHeight);
        float preferredHeight = contentHeight + LayoutUtility.GetPreferredHeight(footer) +
            HeadingHeight + 2f * (Padding + Gap);
        dialog.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical,
            Mathf.Min(preferredHeight, lastScreenSize.y * 0.86f));
    }

    private IEnumerator Appear()
    {
        dialog.localScale = new Vector3(0.97f, 0.97f, 1f);
        float elapsed = 0f;
        while (elapsed < EnterSeconds)
        {
            yield return null;
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / EnterSeconds));
            visibility.alpha = t;
            float scale = Mathf.Lerp(0.97f, 1f, t);
            dialog.localScale = new Vector3(scale, scale, 1f);
        }

        visibility.alpha = 1f;
        dialog.localScale = Vector3.one;
        visibility.interactable = true;
        animation = null;
        RefreshNavigation();
    }

    public void RefreshNavigation()
    {
        Button first = null;
        Button previous = null;
        for (int i = 0; i < options.Length; i++)
        {
            Button button = options[i];
            var navigation = new Navigation { mode = Navigation.Mode.Explicit };
            if (button.interactable)
            {
                first ??= button;
                navigation.selectOnUp = previous;
                for (int j = i + 1; j < options.Length; j++)
                {
                    if (!options[j].interactable)
                        continue;

                    navigation.selectOnDown = options[j];
                    break;
                }
                previous = button;
            }
            button.navigation = navigation;
        }

        var events = EventSystem.current;
        if (!visibility.interactable || events == null)
            return;

        GameObject selected = events.currentSelectedGameObject;
        if (selected == null || !selected.transform.IsChildOf(backdrop) ||
            !selected.TryGetComponent(out Button active) || !active.interactable)
            events.SetSelectedGameObject(first != null ? first.gameObject : null);
    }

    public void Close(bool animate)
    {
        if (closing && animate)
            return;

        closing = true;
        if (animation != null)
            StopCoroutine(animation);
        visibility.interactable = false;

        if (animate)
            animation = StartCoroutine(Disappear());
        else
            FinishClose();
    }

    private IEnumerator Disappear()
    {
        float from = visibility.alpha;
        for (float elapsed = 0f; elapsed < ExitSeconds; elapsed += Time.unscaledDeltaTime)
        {
            float t = Mathf.SmoothStep(0f, 1f, elapsed / ExitSeconds);
            visibility.alpha = Mathf.Lerp(from, 0f, t);
            dialog.localScale = Vector3.one * Mathf.Lerp(0.97f, 1f, visibility.alpha);
            yield return null;
        }

        FinishClose();
    }

    private void FinishClose()
    {
        var events = EventSystem.current;
        if (events != null && events.currentSelectedGameObject != null &&
            events.currentSelectedGameObject.transform.IsChildOf(backdrop))
            events.SetSelectedGameObject(null);

        for (int i = 0; i < options.Length; i++)
        {
            if (options[i] != null)
                options[i].navigation = feedNavigation[i];
        }
        if (contentLayout != null)
            contentLayout.padding = feedPadding;
        if (feedSurface != null)
            feedSurface.enabled = feedSurfaceEnabled;
        contentInFeed.Restore();
        footerInFeed.Restore();
        Action onDismissed = dismissed;
        dismissed = null;
        gameObject.SetActive(false);
        Destroy(gameObject);
        onDismissed?.Invoke();
    }

    private readonly struct Placement
    {
        private readonly RectTransform rect;
        private readonly Transform parent;
        private readonly int siblingIndex;
        private readonly Vector2 anchorMin;
        private readonly Vector2 anchorMax;
        private readonly Vector2 pivot;
        private readonly Vector2 position;
        private readonly Vector2 size;

        public Placement(RectTransform rect)
        {
            this.rect = rect;
            parent = rect.parent;
            siblingIndex = rect.GetSiblingIndex();
            anchorMin = rect.anchorMin;
            anchorMax = rect.anchorMax;
            pivot = rect.pivot;
            position = rect.anchoredPosition;
            size = rect.sizeDelta;
        }

        public void Restore()
        {
            if (rect == null || parent == null)
                return;

            rect.SetParent(parent, false);
            rect.SetSiblingIndex(siblingIndex);
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.pivot = pivot;
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
        }
    }
}
