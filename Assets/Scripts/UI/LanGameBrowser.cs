using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

internal sealed class LanGameBrowser : MonoBehaviour
{
    private static readonly Color Surface = new Color32(28, 24, 57, 255);
    private static readonly Color RowFill = new Color32(55, 53, 93, 255);
    private static readonly Color Accent = new Color32(120, 209, 250, 255);
    private static readonly Color Light = new Color32(240, 237, 248, 255);
    private static readonly Color Muted = new Color32(199, 193, 221, 255);

    private readonly List<LanGameDiscovery.Room> visibleRooms = new();
    private LanGameDiscovery discovery;
    private TMP_InputField address;
    private Button join;
    private Button launcher;
    private Button manual;
    private CanvasGroup menuInteraction;
    private RectTransform overlay;
    private RectTransform rows;
    private ScrollRect scroll;
    private TMP_Text status;
    private TMP_FontAsset font;
    private double searchStarted;
    private bool searchAvailable;
    private int shownRevision;

    public void Initialize(LanGameDiscovery service, RectTransform menu, TMP_InputField ip, Button connect)
    {
        Canvas canvas = menu.GetComponentInParent<Canvas>(true);
        if (canvas == null)
            return;

        discovery = service;
        address = ip;
        join = connect;
        font = ip.textComponent.font;
        menuInteraction = menu.gameObject.AddComponent<CanvasGroup>();

        RectTransform ipRect = (RectTransform)ip.transform;
        float halfWidth = (ipRect.sizeDelta.x - 12f) / 2f;
        ipRect.sizeDelta = new Vector2(halfWidth, ipRect.sizeDelta.y);
        ipRect.anchoredPosition -= new Vector2((halfWidth + 12f) / 2f, 0f);
        if (ip.placeholder is TMP_Text placeholder)
            placeholder.text = "IP хоста";

        launcher = AddButton((RectTransform)ipRect.parent, "FindLanGames", "Найти по Wi-Fi", Accent, Surface);
        RectTransform launcherRect = (RectTransform)launcher.transform;
        launcherRect.anchorMin = ipRect.anchorMin;
        launcherRect.anchorMax = ipRect.anchorMax;
        launcherRect.pivot = ipRect.pivot;
        launcherRect.anchoredPosition = ipRect.anchoredPosition + new Vector2(halfWidth + 12f, 0f);
        launcherRect.sizeDelta = ipRect.sizeDelta;
        launcher.onClick.AddListener(Open);

        BuildDialog(canvas.rootCanvas);
    }

    private void BuildDialog(Canvas root)
    {
        overlay = CreateRect(root.transform, "LanGameBrowser");
        Stretch(overlay, 0f, 0f, 0f, 0f);
        Canvas canvas = overlay.gameObject.AddComponent<Canvas>();
        canvas.overrideSorting = true;
        canvas.sortingOrder = short.MaxValue - 1;
        overlay.gameObject.AddComponent<GraphicRaycaster>();
        overlay.gameObject.AddComponent<Image>().color = new Color32(2, 2, 6, 215);

        RectTransform dialog = CreateRect(overlay, "Dialog");
        dialog.anchorMin = new Vector2(0.5f, 0.19f);
        dialog.anchorMax = new Vector2(0.5f, 0.81f);
        dialog.sizeDelta = new Vector2(780f, 0f);
        dialog.gameObject.AddComponent<Image>().color = Surface;

        TMP_Text title = AddText(dialog, "Игры по Wi-Fi", 42f, Light);
        title.fontStyle = FontStyles.Bold;
        PlaceAtEdge((RectTransform)title.transform, true, 28f, 58f);

        RectTransform listRect = CreateRect(dialog, "GamesList");
        Stretch(listRect, 28f, 28f, 86f, 102f);
        scroll = listRect.gameObject.AddComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 36f;

        RectTransform viewport = CreateRect(listRect, "Viewport");
        Stretch(viewport, 0f, 0f, 0f, 0f);
        viewport.gameObject.AddComponent<RectMask2D>();
        viewport.gameObject.AddComponent<Image>().color = new Color32(22, 18, 46, 255);
        scroll.viewport = viewport;

        rows = CreateRect(viewport, "Rooms");
        rows.anchorMin = new Vector2(0f, 1f);
        rows.anchorMax = Vector2.one;
        rows.pivot = new Vector2(0.5f, 1f);
        rows.sizeDelta = Vector2.zero;
        var layout = rows.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(10, 10, 10, 10);
        layout.spacing = 8f;
        layout.childControlWidth = layout.childControlHeight = true;
        layout.childForceExpandHeight = false;
        rows.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        scroll.content = rows;

        status = AddText(viewport, "", 28f, Muted);
        status.alignment = TextAlignmentOptions.Center;
        status.textWrappingMode = TextWrappingModes.Normal;
        Stretch((RectTransform)status.transform, 28f, 28f, 16f, 16f);

        manual = AddButton(dialog, "ManualLanAddress", "Ввести IP вручную", RowFill, Light);
        PlaceAtEdge((RectTransform)manual.transform, false, 24f, 60f);
        manual.onClick.AddListener(() =>
        {
            Close();
            address.ActivateInputField();
        });
        overlay.gameObject.SetActive(false);
    }

    public void SetConnectionLocked(bool locked)
    {
        if (launcher == null)
            return;

        launcher.interactable = !locked;
        if (locked)
            Close();
    }

    private void Open()
    {
        searchAvailable = discovery.StartSearch();
        searchStarted = Time.unscaledTimeAsDouble;
        shownRevision = -1;
        overlay.gameObject.SetActive(true);
        menuInteraction.interactable = false;
        EventSystem.current?.SetSelectedGameObject(manual.gameObject);
        Refresh(searchStarted);
    }

    private void Close()
    {
        if (overlay == null || !overlay.gameObject.activeSelf)
            return;

        discovery.StopSearch();
        overlay.gameObject.SetActive(false);
        menuInteraction.interactable = true;
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void Update()
    {
        if (overlay == null || !overlay.gameObject.activeSelf)
            return;

        if (Keyboard.current?.escapeKey.wasPressedThisFrame == true)
        {
            Close();
            EventSystem.current?.SetSelectedGameObject(launcher.gameObject);
            return;
        }

        double now = Time.unscaledTimeAsDouble;
        discovery.UpdateSearch(now);
        Refresh(now);
    }

    private void Refresh(double now)
    {
        if (shownRevision != discovery.Revision)
        {
            shownRevision = discovery.Revision;
            RebuildRows();
        }

        status.gameObject.SetActive(visibleRooms.Count == 0);
        if (visibleRooms.Count != 0)
            return;

        if (!searchAvailable)
            status.text = "Поиск по Wi-Fi недоступен.\nПодключиться можно по IP хоста.";
        else if (now - searchStarted < 3d)
            status.text = "Ищем открытые игры в локальной сети…";
        else
            status.text = "Пока игр не видно.\nПодключитесь к одной сети и попросите хоста открыть лобби.";
    }

    private void RebuildRows()
    {
        foreach (Transform child in rows)
        {
            child.gameObject.SetActive(false);
            Destroy(child.gameObject);
        }

        visibleRooms.Clear();
        visibleRooms.AddRange(discovery.Rooms);
        visibleRooms.Sort((a, b) =>
        {
            int byName = System.StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            return byName != 0 ? byName : System.StringComparer.Ordinal.Compare(a.Address.ToString(), b.Address.ToString());
        });

        foreach (LanGameDiscovery.Room room in visibleRooms)
        {
            string ip = room.Address.ToString();
            Button row = AddButton(rows, "LanRoom", room.Name, RowFill, Light);
            row.gameObject.AddComponent<LayoutElement>().preferredHeight = 86f;
            TMP_Text name = row.GetComponentInChildren<TMP_Text>();
            name.fontSize = 31f;
            name.fontStyle = FontStyles.Bold;
            name.alignment = TextAlignmentOptions.Left;
            Stretch((RectTransform)name.transform, 18f, 18f, 32f, 6f);

            string occupancy = room.IsFull ? "мест нет" : $"игроки {room.Players}/{room.Capacity}";
            TMP_Text detail = AddText((RectTransform)row.transform, $"{ip}   ·   {occupancy}", 23f, Muted);
            detail.alignment = TextAlignmentOptions.Left;
            Stretch((RectTransform)detail.transform, 18f, 18f, 6f, 51f);
            row.interactable = !room.IsFull;
            row.onClick.AddListener(() =>
            {
                address.text = ip;
                Close();
                EventSystem.current?.SetSelectedGameObject(join.gameObject);
            });
        }
    }

    private Button AddButton(RectTransform parent, string name, string label, Color fill, Color textColor)
    {
        RectTransform rect = CreateRect(parent, name);
        Image image = rect.gameObject.AddComponent<Image>();
        image.color = fill;
        Button button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        ColorBlock colors = button.colors;
        colors.highlightedColor = new Color32(224, 237, 255, 255);
        colors.selectedColor = colors.highlightedColor;
        colors.pressedColor = new Color32(183, 197, 221, 255);
        colors.disabledColor = new Color32(168, 161, 185, 255);
        button.colors = colors;
        TMP_Text text = AddText(rect, label, 28f, textColor);
        text.alignment = TextAlignmentOptions.Center;
        Stretch((RectTransform)text.transform, 10f, 10f, 0f, 0f);
        return button;
    }

    private TMP_Text AddText(RectTransform parent, string value, float size, Color color)
    {
        TMP_Text text = CreateRect(parent, "Label").gameObject.AddComponent<TextMeshProUGUI>();
        text.font = font;
        text.text = value;
        text.fontSize = size;
        text.color = color;
        text.richText = false;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.overflowMode = TextOverflowModes.Ellipsis;
        text.raycastTarget = false;
        return text;
    }

    private static RectTransform CreateRect(Transform parent, string name)
    {
        var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
        rect.SetParent(parent, false);
        return rect;
    }

    private static void Stretch(RectTransform rect, float left, float right, float bottom, float top)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(left, bottom);
        rect.offsetMax = new Vector2(-right, -top);
    }

    private static void PlaceAtEdge(RectTransform rect, bool top, float inset, float height)
    {
        rect.anchorMin = new Vector2(0f, top ? 1f : 0f);
        rect.anchorMax = new Vector2(1f, top ? 1f : 0f);
        float bottom = top ? -inset - height : inset;
        rect.offsetMin = new Vector2(28f, bottom);
        rect.offsetMax = new Vector2(-28f, bottom + height);
    }

    private void OnDestroy()
    {
        if (overlay != null)
            Destroy(overlay.gameObject);
    }
}
