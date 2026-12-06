using TMPro;
using UnityEngine;
using UnityEngine.UI;

[DisallowMultipleComponent]
internal sealed class BunkerConditionView : MonoBehaviour
{
    private BunkerSession session;
    private GameObject row;
    private TMP_Text food;
    private TMP_Text water;
    private TMP_Text morale;
    private TMP_Text reserves;
    private TMP_Text demand;

    internal void Initialize(BunkerSession source, TMP_Text weekText, TMP_Text healthText, TMP_Text statusText)
    {
        session = source;
        PlaceStatus(weekText, 0f, 0.21f, 20f, 0f);
        PlaceStatus(healthText, 0.21f, 0.62f, 0f, 0f);
        PlaceStatus(statusText, 0.62f, 1f, 0f, 20f);

        var rect = CreateRect(transform, "BunkerCondition");
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = new Vector2(1f, 0f);
        rect.offsetMin = new Vector2(10f, 8f);
        rect.offsetMax = new Vector2(-10f, 56f);
        row = rect.gameObject;
        var grid = row.AddComponent<HorizontalLayoutGroup>();
        grid.spacing = 8f;
        grid.childControlWidth = grid.childControlHeight = true;
        grid.childForceExpandWidth = false;
        grid.childForceExpandHeight = true;

        var surface = GetComponent<Image>();
        Sprite sprite = surface != null ? surface.sprite : null;
        TMP_FontAsset font = weekText.font;
        food = AddMetric(rect, font, sprite, "FoodStock", "Еда", 1f);
        water = AddMetric(rect, font, sprite, "WaterStock", "Вода", 1f);
        morale = AddMetric(rect, font, sprite, "GroupMorale", "Мораль", 1f);
        reserves = AddMetric(rect, font, sprite, "ClosedReserves", "Закрытые резервы", 1.45f);
        demand = AddMetric(rect, font, sprite, "WeeklyDemand", "Расход за неделю", 1.45f);
        row.SetActive(false);

        if (isActiveAndEnabled)
            Subscribe();
    }

    private void OnEnable()
    {
        if (session != null)
            Subscribe();
    }

    private void OnDisable()
    {
        if (session != null)
            session.PublicEconomyChanged -= Render;
    }

    private void Subscribe()
    {
        session.PublicEconomyChanged += Render;
        Render(session.CurrentPublicEconomy);
    }

    private void Render(BunkerSession.PublicEconomySnapshot state)
    {
        row.SetActive(state.Available);
        if (!state.Available)
            return;

        food.text = $"{state.Food} / {state.FoodCapacity}";
        water.text = $"{state.Water} / {state.WaterCapacity}";
        morale.text = $"{state.Morale} / {state.MoraleCapacity}";
        reserves.text = $"Еда {state.FoodReserves} · Вода {state.WaterReserves}";
        demand.text = $"Еда {state.WeeklyFood} · Вода {state.WeeklyWater}";
    }

    private static void PlaceStatus(TMP_Text label, float minX, float maxX, float left, float right)
    {
        RectTransform rect = label.rectTransform;
        rect.anchorMin = new Vector2(minX, 1f);
        rect.anchorMax = new Vector2(maxX, 1f);
        rect.offsetMin = new Vector2(left, -40f);
        rect.offsetMax = new Vector2(-right, -3f);
        label.enableAutoSizing = true;
        label.fontSizeMax = Mathf.Min(label.fontSize, BunkerUiTokens.T6);
        label.fontSizeMin = BunkerUiTokens.T2;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.overflowMode = TextOverflowModes.Truncate;
    }

    private static TMP_Text AddMetric(RectTransform row, TMP_FontAsset font, Sprite sprite,
        string name, string title, float width)
    {
        RectTransform rect = CreateRect(row, name);
        rect.gameObject.AddComponent<LayoutElement>().flexibleWidth = width;
        Image background = rect.gameObject.AddComponent<Image>();
        background.color = BunkerUiTokens.SurfaceRaised;
        background.sprite = sprite;
        background.type = sprite != null && sprite.border.sqrMagnitude > 0 ? Image.Type.Sliced : Image.Type.Simple;
        background.raycastTarget = false;

        TMP_Text caption = AddText(rect, font, "Caption", BunkerUiTokens.T2, BunkerUiTokens.TextSubtle, 24f, 44f);
        caption.text = title;
        TMP_Text amount = AddText(rect, font, "Value", BunkerUiTokens.T5, BunkerUiTokens.TextPrimary, 2f, 27f);
        amount.fontStyle = FontStyles.Bold;
        return amount;
    }

    private static TMP_Text AddText(RectTransform parent, TMP_FontAsset font, string name, float size, Color color,
        float bottom, float top)
    {
        RectTransform rect = CreateRect(parent, name);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = new Vector2(1f, 0f);
        rect.offsetMin = new Vector2(12f, bottom);
        rect.offsetMax = new Vector2(-12f, top);
        var text = rect.gameObject.AddComponent<TextMeshProUGUI>();
        text.font = font;
        text.fontSize = size;
        text.enableAutoSizing = true;
        text.fontSizeMin = BunkerUiTokens.T1;
        text.fontSizeMax = size;
        text.color = color;
        text.alignment = TextAlignmentOptions.MidlineLeft;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.overflowMode = TextOverflowModes.Truncate;
        text.raycastTarget = false;
        return text;
    }

    private static RectTransform CreateRect(Transform parent, string name)
    {
        var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
        rect.gameObject.layer = parent.gameObject.layer;
        rect.SetParent(parent, false);
        return rect;
    }
}
