// UI-PARTICIPANT-VIEW-01 r3 — плашка жизни рядом с ником
using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

[DisallowMultipleComponent]
[RequireComponent(typeof(ParticipantChipsLayout))]
public class ParticipantRowView : MonoBehaviour
{
    [Serializable]
    private class ChipBinding
    {
        public Image background;
        public TMP_Text label;

        public bool IsConfigured => background != null && label != null;
    }

    [Header("Header")]
    [SerializeField] private TMP_Text nicknameText;
    [SerializeField] private TMP_Text participantMetaText;
    [SerializeField] private TMP_Text participantStatusText;
    [SerializeField] private GameObject turnAccent;

    [Header("Characteristic chips")]
    [SerializeField] private ChipBinding profession = new();
    [SerializeField] private ChipBinding age = new();
    [SerializeField] private ChipBinding health = new();
    [SerializeField] private ChipBinding phobia = new();
    [SerializeField] private ChipBinding fact = new();
    [SerializeField] private ChipBinding hobby = new();

    [Header("Baggage chips")]
    [SerializeField] private ChipBinding baggageOne = new();
    [SerializeField] private ChipBinding baggageTwo = new();

    private ParticipantChipsLayout chipsLayout;
    private Image lifeStatusBackground;
    private static Sprite roundedSprite;

    [Header("Inspector Style")]
    [SerializeField] private Sprite rowSurfaceSprite;
    [SerializeField] private Sprite chipSurfaceSprite;
    [SerializeField] private Color rowSurfaceColor = Hex("25213F");
    [SerializeField] private Color hiddenChipColor = Hex("35314B");
    [SerializeField] private Color hiddenTextColor = Hex("C4BED4");
    [SerializeField] private Color professionColor = Hex("302B4A");
    [SerializeField] private Color ageColor = Hex("5A403A");
    [SerializeField] private Color healthColor = Hex("28533F");
    [SerializeField] private Color phobiaColor = Hex("5A3043");
    [SerializeField] private Color factColor = Hex("4B4658");
    [SerializeField] private Color hobbyColor = Hex("51345A");
    [SerializeField] private Color baggageColor = Hex("3B4E8A");
    [SerializeField] private Color aliveStatusColor = Hex("176B39");
    [SerializeField] private Color deadStatusColor = Hex("8A252A");
    [SerializeField] private Color exiledStatusColor = Hex("69517C");

    private static readonly Color RevealedText = Color.white;
    private static readonly Color NormalNickname = Hex("F2EFF4");
    private static readonly Color ActiveNickname = Hex("F1B928");

    public int ParticipantId { get; private set; }

    public bool IsConfigured =>
        nicknameText != null &&
        participantMetaText != null &&
        participantStatusText != null &&
        turnAccent != null &&
        profession != null && profession.IsConfigured &&
        age != null && age.IsConfigured &&
        health != null && health.IsConfigured &&
        phobia != null && phobia.IsConfigured &&
        fact != null && fact.IsConfigured &&
        hobby != null && hobby.IsConfigured &&
        baggageOne != null && baggageOne.IsConfigured &&
        baggageTwo != null && baggageTwo.IsConfigured;

    private void Awake()
    {
        chipsLayout = GetComponent<ParticipantChipsLayout>();
        ApplyRoundedSurfaces();

        if (nicknameText != null && participantStatusText != null)
            ConfigureLifeStatusBadge();

        if (!IsConfigured)
            Debug.LogError(
                "ParticipantRowView: назначьте заголовок и все восемь плашек.",
                this);
    }

    private void ApplyRoundedSurfaces()
    {
        Image rowBackground = GetComponent<Image>();
        ApplyRoundedImage(rowBackground, rowSurfaceColor, rowSurfaceSprite);

        ChipBinding[] chips =
        {
            profession, age, health, phobia, fact, hobby,
            baggageOne, baggageTwo
        };

        foreach (ChipBinding chip in chips)
        {
            if (chip != null)
                ApplyRoundedImage(chip.background, hiddenChipColor, chipSurfaceSprite);
        }
    }

    private static void ApplyRoundedImage(Image image, Color color, Sprite configuredSprite)
    {
        if (image == null)
            return;

        image.sprite = configuredSprite != null
            ? configuredSprite
            : GetRoundedSprite();
        image.type = Image.Type.Sliced;
        image.color = color;
        image.preserveAspect = false;
    }

    private static Sprite GetRoundedSprite()
    {
        if (roundedSprite != null)
            return roundedSprite;

        const int size = 64;
        const float radius = 12f;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear
        };
        var pixels = new Color32[size * size];

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float px = Mathf.Abs(x + 0.5f - size * 0.5f) - (size * 0.5f - radius);
                float py = Mathf.Abs(y + 0.5f - size * 0.5f) - (size * 0.5f - radius);
                float outsideX = Mathf.Max(px, 0f);
                float outsideY = Mathf.Max(py, 0f);
                float distance = Mathf.Sqrt(outsideX * outsideX + outsideY * outsideY) +
                    Mathf.Min(Mathf.Max(px, py), 0f) - radius;
                byte alpha = (byte)Mathf.RoundToInt(255f * Mathf.Clamp01(0.5f - distance));
                pixels[y * size + x] = new Color32(255, 255, 255, alpha);
            }
        }

        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        roundedSprite = Sprite.Create(texture, new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect,
            new Vector4(14f, 14f, 14f, 14f));
        return roundedSprite;
    }

    public void SetIdentity(
        int participantId,
        string nickname,
        bool isOwn,
        bool isHost,
        bool isBot,
        bool isConnected,
        bool isCurrentTurn,
        bool isAlive,
        bool isExiled)
    {
        ParticipantId = participantId;

        if (!IsConfigured)
            return;

        nicknameText.richText = false;
        nicknameText.text = string.IsNullOrWhiteSpace(nickname)
            ? "Имя недоступно"
            : nickname;

        nicknameText.color = isCurrentTurn
            ? ActiveNickname
            : NormalNickname;

        string metadata = "";

        if (isOwn)
            AppendTag(ref metadata, "вы");

        if (isHost)
            AppendTag(ref metadata, "хост");

        if (isBot)
            AppendTag(ref metadata, "бот");

        if (isCurrentTurn)
            AppendTag(ref metadata, "ход игрока");

        participantMetaText.richText = false;
        participantMetaText.text = metadata;
        participantMetaText.color = ActiveNickname;

        // Статус жизни публичен, числовое HP чужих персонажей не показываем.
        participantStatusText.richText = false;
        participantStatusText.text = isExiled ? "Изгнан" : (isAlive ? "Жив" : "Погиб");
        participantStatusText.color = Color.white;

        if (lifeStatusBackground != null)
            lifeStatusBackground.color = isExiled
                ? exiledStatusColor
                : (isAlive ? aliveStatusColor : deadStatusColor);

        if (!isBot && !isConnected)
            AppendTag(ref metadata, "не в сети");

        participantMetaText.text = metadata;

        turnAccent.SetActive(isCurrentTurn);
    }

    // Перестраиваем только уже существующую строку статуса.
    // Плашка создаётся внутри экземпляра строки во время игры;
    // в сцену и prefab ничего добавлять не требуется.
    private void ConfigureLifeStatusBadge()
    {
        RectTransform nicknameRect = nicknameText.rectTransform;
        RectTransform statusRect = participantStatusText.rectTransform;

        // Оставляем справа от ника место для плашки.
        nicknameRect.anchorMin = new Vector2(0f, 1f);
        nicknameRect.anchorMax = new Vector2(1f, 1f);
        nicknameRect.offsetMin = new Vector2(14f, nicknameRect.offsetMin.y);
        nicknameRect.offsetMax = new Vector2(-112f, nicknameRect.offsetMax.y);
        nicknameText.overflowMode = TextOverflowModes.Ellipsis;
        nicknameText.textWrappingMode = TextWrappingModes.NoWrap;

        statusRect.anchorMin = new Vector2(1f, 1f);
        statusRect.anchorMax = new Vector2(1f, 1f);
        statusRect.pivot = new Vector2(1f, 1f);
        statusRect.anchoredPosition = new Vector2(-14f, -14f);
        statusRect.sizeDelta = new Vector2(88f, 26f);

        participantStatusText.alignment = TextAlignmentOptions.Center;
        participantStatusText.fontSize = 13f;
        participantStatusText.fontStyle = FontStyles.Bold;
        participantStatusText.textWrappingMode = TextWrappingModes.NoWrap;
        participantStatusText.raycastTarget = false;

        if (lifeStatusBackground != null)
            return;

        var badgeObject = new GameObject(
            "LifeStatusBadgeBackground",
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(Image));
        badgeObject.layer = participantStatusText.gameObject.layer;
        RectTransform badgeRect = badgeObject.GetComponent<RectTransform>();
        badgeRect.SetParent(statusRect.parent, false);
        badgeRect.anchorMin = statusRect.anchorMin;
        badgeRect.anchorMax = statusRect.anchorMax;
        badgeRect.pivot = statusRect.pivot;
        badgeRect.anchoredPosition = statusRect.anchoredPosition;
        badgeRect.sizeDelta = statusRect.sizeDelta;
        badgeRect.SetSiblingIndex(statusRect.GetSiblingIndex());

        lifeStatusBackground = badgeObject.GetComponent<Image>();
        lifeStatusBackground.sprite = chipSurfaceSprite != null ? chipSurfaceSprite : GetRoundedSprite();
        lifeStatusBackground.type = Image.Type.Sliced;
        lifeStatusBackground.raycastTarget = false;
        lifeStatusBackground.color = aliveStatusColor;
    }

    public void ResetPublicCards()
    {
        if (!IsConfigured)
            return;

        SetHidden(profession, "Профессия");
        SetHidden(age, "Возраст");
        SetHidden(health, "Здоровье");
        SetHidden(phobia, "Фобия");
        SetHidden(fact, "Факт");
        SetHidden(hobby, "Хобби");
        SetHidden(baggageOne, "Багаж 1");
        SetHidden(baggageTwo, "Багаж 2");

        RefreshGeometry();
    }

    public bool SetPublicCharacteristic(string type, string title)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(title))
            return false;

        ChipBinding chip;
        Color background;

        switch (type)
        {
            case "profession":
                chip = profession;
                background = professionColor;
                break;

            case "age":
                chip = age;
                background = ageColor;
                break;

            case "health":
                chip = health;
                background = healthColor;
                break;

            case "phobia":
                chip = phobia;
                background = phobiaColor;
                break;

            case "fact":
                chip = fact;
                background = factColor;
                break;

            case "hobby":
                chip = hobby;
                background = hobbyColor;
                break;

            default:
                return false;
        }

        SetRevealed(chip, title, background);
        RefreshGeometry();
        return true;
    }

    public bool SetPublicBaggage(int slot, string title)
    {
        if (!IsConfigured ||
            slot < 0 || slot > 1 ||
            string.IsNullOrWhiteSpace(title))
            return false;

        ChipBinding chip = slot == 0 ? baggageOne : baggageTwo;

        SetRevealed(chip, title, baggageColor);
        RefreshGeometry();
        return true;
    }

    public bool SetPublicBaggageConsumed(int slot)
    {
        if (!IsConfigured || slot < 0 || slot > 1)
            return false;

        ChipBinding chip = slot == 0 ? baggageOne : baggageTwo;

        SetHidden(chip, $"Багаж {slot + 1}: использован");
        RefreshGeometry();
        return true;
    }

    private void RefreshGeometry()
    {
        if (chipsLayout == null)
            chipsLayout = GetComponent<ParticipantChipsLayout>();

        if (chipsLayout != null)
            chipsLayout.RefreshLayout();
    }

    private void SetHidden(ChipBinding chip, string title)
    {
        chip.background.color = hiddenChipColor;
        chip.label.richText = false;
        chip.label.text = title;
        chip.label.color = hiddenTextColor;
    }

    private void SetRevealed(
        ChipBinding chip,
        string title,
        Color background)
    {
        chip.background.color = background;
        chip.label.richText = false;
        chip.label.text = title;
        chip.label.color = RevealedText;
    }

    private static void AppendTag(ref string text, string tag)
    {
        if (text.Length > 0)
            text += " · ";

        text += tag;
    }

    private static Color Hex(string value)
    {
        return ColorUtility.TryParseHtmlString("#" + value, out Color color)
            ? color
            : Color.white;
    }

    [ContextMenu("Preview/Reset To Hidden Cards")]
    private void PreviewHiddenCards()
    {
        if (Application.isPlaying)
            return;

        ResetPublicCards();
    }

    [ContextMenu("Preview/Show Sample Participant")]
    private void PreviewSampleParticipant()
    {
        if (Application.isPlaying)
            return;

        if (!IsConfigured)
        {
            Debug.LogWarning(
                "Сначала назначьте все поля ParticipantRowView.",
                this);
            return;
        }

        SetIdentity(
            0,
            "Игрок_Александр",
            true,
            true,
            false,
            true,
            true,
            true,
            false);

        ResetPublicCards();

        SetPublicCharacteristic("profession", "Врач");
        SetPublicCharacteristic("phobia", "Боязнь высоты");
        SetPublicCharacteristic("hobby", "Садоводство");
        SetPublicBaggage(0, "Переносная электростанция");
    }
}