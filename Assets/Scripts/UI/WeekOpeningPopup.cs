using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using TMPro;

public class WeekOpeningPopup : MonoBehaviour
{
    private const string CalmWeekImageId = "calm_week";

    [Serializable]
    public class EventImageBinding
    {
        public string eventId;
        public Sprite image;
    }

    [Header("Images")]
    [SerializeField] private Sprite calmWeekImage;
    [SerializeField] private EventImageBinding[] eventImages;

    [Header("Timing")]
    [SerializeField] private float revealDelay = 0.9f;
    [SerializeField] private float animationDuration = 0.65f;

    private Canvas canvas;
    private GameObject root;
    private CanvasGroup group;
    private RectTransform card;
    private Image image;
    private Sprite loadedSprite;
    private Texture2D loadedTexture;
    private TMP_Text eyebrow;
    private TMP_Text title;
    private TMP_Text description;
    private Button confirm;
    private Coroutine routine;
    private Action dismissed;

    private static Color Deep = FromHex("#020206");
    private static Color Surface = FromHex("#1C1839");
    private static Color Blue = FromHex("#44A1D7");
    private static Color Text = FromHex("#F0EDF8");
    private static Color Muted = FromHex("#C2BAD9");

    public void ShowEvent(int week, string eventId, string eventTitle, string eventDescription, Action onDismissed)
    {
        Show(week, eventId, eventTitle, eventDescription, false, onDismissed);
    }

    public void ShowCalmWeek(int week, Action onDismissed)
    {
        Show(week, string.Empty, "Спокойная неделя",
            "Непредвиденных происшествий нет. Бункер получает короткую передышку.",
            true, onDismissed);
    }

    private void Show(int week, string eventId, string eventTitle, string eventDescription,
        bool calm, Action onDismissed)
    {
        EnsureBuilt();
        if (root == null)
        {
            onDismissed?.Invoke();
            return;
        }

        dismissed = onDismissed;
        routine = StartCoroutine(Reveal(week, eventId, eventTitle, eventDescription, calm));
    }

    private IEnumerator Reveal(int week, string eventId, string eventTitle, string eventDescription, bool calm)
    {
        root.SetActive(true);
        group.alpha = 0f;
        card.localScale = new Vector3(0.96f, 0.96f, 1f);
        eyebrow.text = "НЕДЕЛЯ " + week + " · ОБСТАНОВКА";
        title.text = "Проверяем обстановку…";
        description.text = "Скоро станет ясно, что произошло за стенами бункера.";
        ReleaseLoadedImage();
        image.sprite = null;
        image.color = Surface;
        confirm.interactable = false;
        EventSystem.current?.SetSelectedGameObject(null);

        yield return Animate(0f, 1f, 0.96f, 1f, animationDuration);
        yield return new WaitForSecondsRealtime(revealDelay);

        Sprite illustration = FindImage(eventId, calm);
        image.sprite = illustration;
        image.color = illustration == null ? Surface : Color.white;
        title.text = eventTitle;
        description.text = eventDescription;
        confirm.interactable = true;
        routine = null;
    }

    private IEnumerator Animate(float fromAlpha, float toAlpha, float fromScale, float toScale, float duration)
    {
        float elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            t = t * t * (3f - 2f * t);
            group.alpha = Mathf.Lerp(fromAlpha, toAlpha, t);
            float scale = Mathf.Lerp(fromScale, toScale, t);
            card.localScale = new Vector3(scale, scale, 1f);
            yield return null;
        }
        group.alpha = toAlpha;
        card.localScale = new Vector3(toScale, toScale, 1f);
    }

    private void Close()
    {
        if (!confirm.interactable)
            return;

        confirm.interactable = false;
        routine = StartCoroutine(CloseRoutine());
    }

    private IEnumerator CloseRoutine()
    {
        yield return Animate(1f, 0f, 1f, 0.98f, animationDuration);
        Action onDismissed = dismissed;
        routine = null;
        ResetPopup();
        onDismissed?.Invoke();
    }

    internal void ResetPopup()
    {
        if (routine != null)
            StopCoroutine(routine);
        routine = null;
        dismissed = null;

        if (root != null)
            root.SetActive(false);
        ReleaseLoadedImage();
    }

    private Sprite FindImage(string eventId, bool calm)
    {
        if (calm) return LoadEventPng(CalmWeekImageId) ?? calmWeekImage;
        Sprite fileImage = LoadEventPng(eventId);
        if (fileImage != null) return fileImage;
        if (eventImages == null) return null;
        foreach (EventImageBinding binding in eventImages)
        {
            if (binding != null && string.Equals(binding.eventId, eventId, StringComparison.Ordinal))
                return binding.image;
        }
        return null;
    }

    private Sprite LoadEventPng(string eventId)
    {
        if (string.IsNullOrEmpty(eventId)) return null;
        foreach (char c in eventId)
        {
            if (!char.IsLetterOrDigit(c) && c != '_' && c != '-')
                return null;
        }

        string path = Path.Combine(Application.streamingAssetsPath,
            "Content", "EventIllustrations", eventId + ".png");
        if (!File.Exists(path)) return null;

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            Debug.LogWarning($"Не удалось прочитать иллюстрацию «{eventId}»: {error.Message}", this);
            return null;
        }

        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!texture.LoadImage(bytes, markNonReadable: true))
        {
            Destroy(texture);
            Debug.LogWarning($"Не удалось декодировать PNG события «{eventId}».", this);
            return null;
        }

        texture.wrapMode = TextureWrapMode.Clamp;
        loadedTexture = texture;
        loadedSprite = Sprite.Create(texture,
            new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f));
        return loadedSprite;
    }

    private void ReleaseLoadedImage()
    {
        if (loadedSprite != null)
        {
            if (image != null && image.sprite == loadedSprite)
                image.sprite = null;
            Destroy(loadedSprite);
            loadedSprite = null;
        }

        if (loadedTexture != null)
        {
            Destroy(loadedTexture);
            loadedTexture = null;
        }
    }

    private void OnDestroy()
    {
        ResetPopup();
        if (root != null)
            Destroy(root);
    }

    private void EnsureBuilt()
    {
        if (root != null) return;
        canvas = GetComponentInParent<Canvas>();
        if (canvas == null) canvas = FindAnyObjectByType<Canvas>();
        if (canvas == null) return;

        root = new GameObject("WeekOpeningPopup", typeof(RectTransform), typeof(CanvasGroup), typeof(Image));
        root.transform.SetParent(canvas.transform, false);
        RectTransform rootRect = root.GetComponent<RectTransform>();
        rootRect.anchorMin = Vector2.zero;
        rootRect.anchorMax = Vector2.one;
        rootRect.offsetMin = Vector2.zero;
        rootRect.offsetMax = Vector2.zero;
        Image veil = root.GetComponent<Image>();
        veil.color = new Color(0.01f, 0.01f, 0.03f, 0.94f);
        veil.raycastTarget = true;
        group = root.GetComponent<CanvasGroup>();

        GameObject cardObject = new GameObject("Card", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
        cardObject.transform.SetParent(root.transform, false);
        card = cardObject.GetComponent<RectTransform>();
        card.anchorMin = new Vector2(0.5f, 0.5f);
        card.anchorMax = new Vector2(0.5f, 0.5f);
        card.sizeDelta = new Vector2(1120f, 820f);
        Image cardImage = cardObject.GetComponent<Image>();
        cardImage.color = Surface;
        cardImage.raycastTarget = true;

        VerticalLayoutGroup layout = cardObject.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(34, 34, 30, 28);
        layout.spacing = 16f;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        eyebrow = MakeText(card, "Week", 16f, FontStyles.Bold, Muted, 30f);
        GameObject imageObject = new GameObject("EventImage", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
        imageObject.transform.SetParent(card, false);
        image = imageObject.GetComponent<Image>();
        image.preserveAspect = true;
        imageObject.GetComponent<LayoutElement>().preferredHeight = 360f;
        title = MakeText(card, "Title", 32f, FontStyles.Bold, Text, 64f);
        description = MakeText(card, "Description", 23f, FontStyles.Normal, Muted, 170f);

        GameObject buttonObject = new GameObject("Confirm", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
        buttonObject.transform.SetParent(card, false);
        buttonObject.GetComponent<Image>().color = Blue;
        buttonObject.GetComponent<LayoutElement>().preferredHeight = 52f;
        confirm = buttonObject.GetComponent<Button>();
        confirm.onClick.AddListener(Close);
        TMP_Text buttonText = MakeText(buttonObject.transform, "ButtonText", 18f, FontStyles.Bold, Deep, 52f);
        buttonText.text = "ПОНЯТНО";
        buttonText.alignment = TextAlignmentOptions.Center;
    }

    private static TMP_Text MakeText(Transform parent, string name, float size, FontStyles style, Color color, float height)
    {
        GameObject go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
        go.transform.SetParent(parent, false);
        TMP_Text text = go.GetComponent<TMP_Text>();
        text.fontSize = size;
        text.fontStyle = style;
        text.color = color;
        text.enableAutoSizing = false;
        text.textWrappingMode = TextWrappingModes.Normal;
        text.overflowMode = TextOverflowModes.Overflow;
        text.raycastTarget = false;
        go.GetComponent<LayoutElement>().preferredHeight = height;
        return text;
    }

    private static Color FromHex(string hex)
    {
        return ColorUtility.TryParseHtmlString(hex, out Color color) ? color : Color.white;
    }
}
