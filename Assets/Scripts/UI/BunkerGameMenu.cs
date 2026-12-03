using System;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

public sealed class BunkerGameMenu : MonoBehaviour
{
    private static readonly Color Surface = new Color32(28, 24, 57, 255);
    private static readonly Color ButtonFill = new Color32(55, 53, 93, 255);
    private static readonly Color Accent = new Color32(120, 209, 250, 255);
    private static readonly Color Light = new Color32(240, 237, 248, 255);
    private static readonly Color Muted = new Color32(199, 193, 221, 255);

    private NetworkManager manager;
    private BunkerFinaleNavigation navigation;
    private BunkerSession session;
    private RoundOneResultController results;
    private TMP_FontAsset font;
    private RectTransform overlay;
    private CanvasGroup backgroundInteraction;
    private Button resume;
    private Button returnToMenu;
    private TMP_Text hint;
    private bool watchingSession;

    public void Initialize(NetworkManager network, RectTransform connection, Button join, TMP_FontAsset textFont)
    {
        manager = network;
        navigation = BunkerFinaleNavigation.Get(manager);
        font = textFont;
        session = FindAnyObjectByType<BunkerSession>();
        results = session != null ? session.GetComponent<RoundOneResultController>() : null;

        Button quit = AddButton(connection, "QuitGame", "Выйти из игры", ButtonFill, Light, navigation.QuitGame);
        RectTransform anchor = (RectTransform)join.transform;
        RectTransform quitRect = (RectTransform)quit.transform;
        quitRect.anchorMin = anchor.anchorMin;
        quitRect.anchorMax = anchor.anchorMax;
        quitRect.pivot = anchor.pivot;
        quitRect.anchoredPosition = anchor.anchoredPosition - new Vector2(0f, anchor.sizeDelta.y + 24f);
        quitRect.sizeDelta = new Vector2(anchor.sizeDelta.x, 62f);

        var canvas = connection.GetComponentInParent<Canvas>(true);
        if (canvas != null)
            BuildOverlay(canvas.rootCanvas);
    }

    private void Update()
    {
        if (manager == null || overlay == null)
            return;

        if (!watchingSession && session != null && session.HasStarted && manager.IsConnectedClient)
        {
            navigation.WatchSession();
            watchingSession = true;
        }

        if (!manager.IsConnectedClient || navigation.IsLeaving || navigation.IsRestarting)
        {
            Close();
            return;
        }

        if (Keyboard.current?.escapeKey.wasPressedThisFrame == true)
        {
            if (overlay.gameObject.activeSelf)
                Close();
            else
                Open();
        }

        if (overlay.gameObject.activeSelf)
            RefreshActions();
    }

    private void BuildOverlay(Canvas root)
    {
        backgroundInteraction = root.gameObject.AddComponent<CanvasGroup>();
        overlay = CreateRect(root.transform, "BunkerGameMenu");
        Stretch(overlay);
        var canvas = overlay.gameObject.AddComponent<Canvas>();
        canvas.overrideSorting = true;
        canvas.sortingOrder = short.MaxValue;
        overlay.gameObject.AddComponent<GraphicRaycaster>();
        overlay.gameObject.AddComponent<CanvasGroup>().ignoreParentGroups = true;
        overlay.gameObject.AddComponent<Image>().color = new Color32(2, 2, 6, 215);

        var dialog = CreateRect(overlay, "GameMenuDialog");
        dialog.anchorMin = dialog.anchorMax = new Vector2(0.5f, 0.5f);
        dialog.sizeDelta = new Vector2(480f, 0f);
        dialog.gameObject.AddComponent<Image>().color = Surface;
        var stack = dialog.gameObject.AddComponent<VerticalLayoutGroup>();
        stack.padding = new RectOffset(26, 26, 22, 24);
        stack.spacing = 12f;
        stack.childControlWidth = stack.childControlHeight = true;
        stack.childForceExpandWidth = true;
        stack.childForceExpandHeight = false;
        dialog.gameObject.AddComponent<ContentSizeFitter>().verticalFit =
            ContentSizeFitter.FitMode.PreferredSize;

        AddText(dialog, "Меню игры", 33f, Light, FontStyles.Bold);
        resume = AddButton(dialog, "Resume", "Продолжить", Accent, Surface, Close);
        returnToMenu = AddButton(dialog, "ReturnToMenu", "В главное меню", ButtonFill, Light, RequestMainMenu);
        Button quit = AddButton(dialog, "QuitGame", "Выйти из игры", ButtonFill, Light, navigation.QuitGame);
        hint = AddText(dialog, "", 18f, Muted);
        LinkMenuButtons(resume, returnToMenu, quit);
        overlay.gameObject.SetActive(false);
    }

    private void Open()
    {
        RefreshActions();
        backgroundInteraction.interactable = false;
        overlay.gameObject.SetActive(true);
        EventSystem.current?.SetSelectedGameObject(resume.gameObject);
    }

    private void Close()
    {
        if (overlay == null || !overlay.gameObject.activeSelf)
            return;

        overlay.gameObject.SetActive(false);
        if (backgroundInteraction != null)
            backgroundInteraction.interactable = true;
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void RefreshActions()
    {
        bool finale = results != null && results.HasLocalFinale;
        returnToMenu.interactable = !finale || results.CanRequestFinaleVote;
        string message = finale
            ? "В финале «В главное меню» отправляет голос."
            : manager.IsHost ? "Если хост покинет игру, сессия завершится." : "";
        hint.text = message;
        hint.gameObject.SetActive(message.Length > 0);
    }

    private void RequestMainMenu()
    {
        Close();
        if (results != null && results.HasLocalFinale)
            results.RequestFinaleVote(replay: false);
        else
            navigation.ReturnToMenu();
    }

    private void OnDestroy()
    {
        Close();
        if (backgroundInteraction != null)
            Destroy(backgroundInteraction);
        if (overlay != null)
            Destroy(overlay.gameObject);
    }

    private Button AddButton(Transform parent, string name, string label, Color background, Color color, Action click)
    {
        var rect = CreateRect(parent, name);
        rect.gameObject.AddComponent<LayoutElement>().preferredHeight = 62f;
        var image = rect.gameObject.AddComponent<Image>();
        image.color = background;
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        button.onClick.AddListener(() => click());

        var text = AddText(rect, label, 23f, color, FontStyles.Bold);
        Stretch(text.rectTransform);
        text.alignment = TextAlignmentOptions.Center;
        return button;
    }

    private TMP_Text AddText(Transform parent, string value, float size, Color color,
        FontStyles style = FontStyles.Normal)
    {
        var text = CreateRect(parent, "Label").gameObject.AddComponent<TextMeshProUGUI>();
        text.font = font;
        text.text = value;
        text.fontSize = size;
        text.fontStyle = style;
        text.color = color;
        text.richText = false;
        text.raycastTarget = false;
        return text;
    }

    private static void LinkMenuButtons(params Button[] options)
    {
        for (int i = 0; i < options.Length; i++)
        {
            options[i].navigation = new Navigation
            {
                mode = Navigation.Mode.Explicit,
                selectOnUp = options[(i + options.Length - 1) % options.Length],
                selectOnDown = options[(i + 1) % options.Length]
            };
        }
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
