using System;
using Bunker.Economy;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

internal sealed class BunkerSupplyVoteView : MonoBehaviour
{
    private const float Width = 760f;
    private readonly Button[] choices = new Button[BunkerSupplyBallot.OptionCount];
    private readonly TMP_Text[] descriptions = new TMP_Text[BunkerSupplyBallot.OptionCount];
    private BunkerSession session;
    private int week;
    private int selected = -1;
    private TMP_Text counter;
    private TMP_Text hint;
    private Action closed;

    internal static BunkerSupplyVoteView Create(Canvas canvas, TMP_FontAsset font, Sprite surface, BunkerSession session,
        int week, Action closed)
    {
        var root = Rect(canvas.transform, "BunkerSupplyVote");
        root.anchorMin = Vector2.zero;
        root.anchorMax = Vector2.one;
        root.offsetMin = root.offsetMax = Vector2.zero;
        var layer = root.gameObject.AddComponent<Canvas>();
        layer.overrideSorting = true;
        layer.sortingOrder = 105;
        root.gameObject.AddComponent<GraphicRaycaster>();
        root.gameObject.AddComponent<CanvasGroup>().ignoreParentGroups = true;
        root.gameObject.AddComponent<Image>().color = new Color32(2, 2, 6, 215);

        var view = root.gameObject.AddComponent<BunkerSupplyVoteView>();
        view.session = session;
        view.week = week;
        view.closed = closed;
        view.Build(root, font, surface);
        view.Refresh();
        return view;
    }

    private void Build(RectTransform root, TMP_FontAsset font, Sprite surface)
    {
        var dialog = Rect(root, "SupplyDialog");
        dialog.anchorMin = new Vector2(0.20f, 0.5f);
        dialog.anchorMax = new Vector2(0.80f, 0.5f);
        dialog.sizeDelta = new Vector2(0f, 0f);
        if (root.rect.width > Width / 0.6f)
        {
            dialog.anchorMin = dialog.anchorMax = new Vector2(0.5f, 0.5f);
            dialog.sizeDelta = new Vector2(Width, 0f);
        }
        AddBackground(dialog, surface, BunkerUiTokens.SurfaceBase);

        var stack = dialog.gameObject.AddComponent<VerticalLayoutGroup>();
        stack.padding = new RectOffset(26, 26, 22, 24);
        stack.spacing = 8f;
        stack.childControlWidth = stack.childControlHeight = true;
        stack.childForceExpandWidth = true;
        stack.childForceExpandHeight = false;
        dialog.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        var title = Text(dialog, font, "Heading", "Обеспечение · неделя " + week, BunkerUiTokens.T6, BunkerUiTokens.TextPrimary);
        title.fontStyle = FontStyles.Bold;
        AddHeight(title.gameObject, 36f);
        counter = Text(dialog, font, "VoteCount", "", BunkerUiTokens.T3, BunkerUiTokens.TextSecondary);
        AddHeight(counter.gameObject, 28f);

        for (int i = 1; i <= choices.Length; i++)
        {
            // Put deliberate inaction below the interventions.
            int choice = i % choices.Length;
            var row = Rect(dialog, "SupplyChoice" + choice);
            AddHeight(row.gameObject, 68f);
            var button = row.gameObject.AddComponent<Button>();
            button.targetGraphic = AddBackground(row, surface, BunkerUiTokens.SurfaceRaised);
            ColorBlock colors = button.colors;
            colors.highlightedColor = new Color32(218, 234, 255, 255);
            colors.pressedColor = new Color32(164, 184, 225, 255);
            colors.disabledColor = new Color32(196, 184, 205, 255);
            button.colors = colors;
            button.onClick.AddListener(() => Select(choice));
            choices[choice] = button;

            var label = Text(row, font, "Label", BunkerSession.SupplyTitle((BunkerSupplyAction)choice),
                BunkerUiTokens.T4, BunkerUiTokens.TextPrimary);
            label.fontStyle = FontStyles.Bold;
            PlaceRowLabel(label.rectTransform, 32f, 5f);
            descriptions[choice] = Text(row, font, "Effect", "", BunkerUiTokens.T3, BunkerUiTokens.TextSecondary);
            PlaceRowLabel(descriptions[choice].rectTransform, 6f, 33f);
        }

        hint = Text(dialog, font, "VoteHint", "", BunkerUiTokens.T3, BunkerUiTokens.TextSecondary);
        AddHeight(hint.gameObject, 40f);
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void Update() => RefreshCounter();

    private void Select(int choice)
    {
        if (!choices[choice].IsInteractable() || session.IsPaused)
            return;

        if (selected == choice)
        {
            session.RequestSupplyVote(week, choice);
            return;
        }
        selected = choice;
        Refresh();
    }

    internal void Refresh()
    {
        var state = session.CurrentSupply;
        if (state.Week != week)
            return;

        int choice = session.LocalSupplyChoice(week);
        bool canVote = session.IsLocalSupplyEligible(week);
        bool waiting = session.LocalSupplyPending;
        for (int i = 0; i < choices.Length; i++)
        {
            bool available = state.IsAvailable(i);
            choices[i].interactable = available && canVote && choice < 0 && !waiting;
            choices[i].targetGraphic.color = i == (choice >= 0 ? choice : selected)
                ? new Color32(49, 90, 134, 255) : BunkerUiTokens.SurfaceRaised;
            descriptions[i].text = state.Description(i);
        }
        hint.text = choice >= 0 ? "Голос принят · " + BunkerSession.SupplyTitle((BunkerSupplyAction)choice)
            : waiting ? "Отправляем голос…"
            : !canVote ? "Дождитесь решения группы."
            : selected >= 0 ? "Нажмите выбранный вариант ещё раз, чтобы отправить голос."
            : "Выберите вариант, затем подтвердите его повторным нажатием.";
        RefreshCounter();
    }

    private void RefreshCounter()
    {
        var state = session.CurrentSupply;
        if (state.Week != week)
            return;

        string timing = session.IsPaused ? "Пауза" : double.IsPositiveInfinity(state.Deadline) ? "Без таймера"
            : $"{Mathf.Max(0, Mathf.CeilToInt((float)(state.Deadline - session.GameTime)))} с";
        string next = $"Проголосовали {state.Votes} из {state.Eligible} · {timing}";
        if (counter.text != next)
            counter.text = next;
    }

    internal void Close()
    {
        var callback = closed;
        closed = null;
        if (callback == null)
            return;

        gameObject.SetActive(false);
        Destroy(gameObject);
        callback();
    }

    private static RectTransform Rect(Transform parent, string name)
    {
        var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
        rect.gameObject.layer = parent.gameObject.layer;
        rect.SetParent(parent, false);
        return rect;
    }

    private static Image AddBackground(RectTransform rect, Sprite surface, Color color)
    {
        var image = rect.gameObject.AddComponent<Image>();
        image.sprite = surface;
        image.type = surface != null && surface.border.sqrMagnitude > 0 ? Image.Type.Sliced : Image.Type.Simple;
        image.color = color;
        return image;
    }

    private static TMP_Text Text(RectTransform parent, TMP_FontAsset font, string name, string content, float size, Color color)
    {
        var text = Rect(parent, name).gameObject.AddComponent<TextMeshProUGUI>();
        text.font = font;
        text.fontSize = size;
        text.color = color;
        text.text = content;
        text.richText = false;
        text.raycastTarget = false;
        text.alignment = TextAlignmentOptions.MidlineLeft;
        return text;
    }

    private static void AddHeight(GameObject target, float height) =>
        target.AddComponent<LayoutElement>().preferredHeight = height;

    private static void PlaceRowLabel(RectTransform rect, float bottom, float top)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(14f, bottom);
        rect.offsetMax = new Vector2(-14f, -top);
    }
}
