// OWN-HAND-INPUT-03 r2 — выбор в руке и повторный клик
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif


[DisallowMultipleComponent]
public sealed class OwnHandRevealInput : MonoBehaviour
{
    [Header("Own Hand")]
    [SerializeField] private CardScreenView cardScreen;
    [SerializeField] private ServerPersonalTurnQueue turnQueue;
    [SerializeField] private Image[] cardImages = new Image[8];

    private Outline dossierHighlight;

    public void SetDossierHighlight(int slot)
    {
        if (dossierHighlight != null)
        {
            dossierHighlight.enabled = false;
            Destroy(dossierHighlight);
            dossierHighlight = null;
        }

        if (cardImages == null || slot < 0 || slot >= cardImages.Length ||
            cardImages[slot] == null)
            return;

        dossierHighlight = cardImages[slot].gameObject.AddComponent<Outline>();
        dossierHighlight.effectColor = new Color32(68, 161, 215, 255);
        dossierHighlight.effectDistance = new Vector2(4f, 4f);
    }

    [Header("Selection Visual")]
    [SerializeField] private float selectedScale = 1.12f;
    [SerializeField] private float selectedLift = 32f;
    [SerializeField] private TMP_FontAsset hintFont;

    private readonly bool[] hoveredCards = new bool[8];
    private readonly Color[] originalColors = new Color[8];
    private readonly GameObject[] stateOverlays = new GameObject[8];
    private readonly Image[] stateOverlayBackgrounds = new Image[8];
    private readonly TMP_Text[] stateOverlayTexts = new TMP_Text[8];
    private readonly List<RaycastResult> raycastResults = new();
    private readonly Vector3[] corners = new Vector3[4];

    private bool configured;
    private int selectedIndex = -1;
    private int selectedFrame;
    private string selectedDefinitionId;
    private string selectedInstanceId;

    private RectTransform overlayRoot;
    private Image selectionFrame;
    private float feedbackUntil;

    private static Sprite roundedSprite;
    private static readonly Color ActionBlue = FromHex("#A096D2");
    private static readonly Color Lavender = FromHex("#A096D2");
    private static readonly Color SurfaceBase = FromHex("#1C1839");
    private static readonly Color BrandPink = FromHex("#F73785");
    private static readonly Color BackgroundDeep = FromHex("#020206");
    private static readonly Color TextLight = FromHex("#F0EDF8");

    private static Color FromHex(string hex)
    {
        return ColorUtility.TryParseHtmlString(hex, out Color result)
            ? result
            : Color.white;
    }


    private void Awake()
    {
        configured =
            cardScreen != null &&
            turnQueue != null &&
            cardImages != null &&
            cardImages.Length == 8 &&
            hintFont != null;

        var unique = new HashSet<Image>();

        if (configured)
        {
            foreach (Image image in cardImages)
            {
                if (image == null || !unique.Add(image))
                {
                    configured = false;
                    break;
                }
            }
        }

        Canvas parentCanvas = GetComponentInParent<Canvas>();
        Canvas rootCanvas = parentCanvas != null
            ? parentCanvas.rootCanvas
            : null;

        if (!configured || rootCanvas == null)
        {
            configured = false;

            Debug.LogError(
                "OwnHandRevealInput: назначьте Card Screen, " +
                "Turn Queue, восемь разных Card Images и Hint Font. " +
                "Компонент должен находиться внутри Canvas.",
                this);

            return;
        }

        for (int i = 0; i < cardImages.Length; i++)
        {
            Image image = cardImages[i];

            originalColors[i] = image.color;
            image.raycastTarget = true;


            var click = image.GetComponent<OwnHandCardClick>();

            if (click == null)
                click = image.gameObject.AddComponent<OwnHandCardClick>();

            click.Initialize(this, i);
        }

        ApplyUiSurfaceTheme(rootCanvas.transform);
        if (GetComponent<UiSurfaceTheme>() == null)
            gameObject.AddComponent<UiSurfaceTheme>();
        CreateCardStateOverlays();
        CreateSelectionVisual(rootCanvas.transform);
    }


    private void OnEnable()
    {
        if (turnQueue != null)
            turnQueue.LocalRevealResult += OnRevealResult;
    }


    private void ApplyUiSurfaceTheme(Transform canvasTransform)
    {
        Image[] images = canvasTransform.GetComponentsInChildren<Image>(true);

        foreach (Image image in images)
        {
            if (image == null || IsOwnCardImage(image))
                continue;

            string objectName = image.gameObject.name;
            bool isSurface =
                objectName.Contains("Panel") ||
                objectName.Contains("Bar") ||
                objectName.Contains("Feed") ||
                objectName.Contains("Chat") ||
                objectName.Contains("Input") ||
                objectName.Contains("Entry");

            if (!isSurface)
                continue;

            image.sprite = GetRoundedSprite();
            image.type = Image.Type.Sliced;
            image.preserveAspect = false;
            image.color = SurfaceBase;
        }
    }

    private bool IsOwnCardImage(Image image)
    {
        for (int i = 0; i < cardImages.Length; i++)
        {
            if (cardImages[i] == image)
                return true;
        }

        return image.transform.GetComponentInParent<OwnHandCardClick>() != null;
    }


    private void CreateSelectionVisual(Transform canvasTransform)
    {
        var root = new GameObject(
            "OwnHandSelectionOverlay",
            typeof(RectTransform));

        overlayRoot = root.GetComponent<RectTransform>();
        overlayRoot.SetParent(canvasTransform, false);
        overlayRoot.anchorMin = Vector2.zero;
        overlayRoot.anchorMax = Vector2.one;
        overlayRoot.offsetMin = Vector2.zero;
        overlayRoot.offsetMax = Vector2.zero;
        overlayRoot.pivot = new Vector2(0.5f, 0.5f);

        // Выделение отображается внутри самой карты через CardStateOverlay.
        // Отдельная рамка поверх Canvas перекрывала иллюстрацию синим прямоугольником.
        selectionFrame = null;
    }

    private void LateUpdate()
    {
        if (!configured)
            return;

        RefreshCardAppearance();

        if (selectedIndex < 0)
            return;

        if (!TryGetSelectedCard(
                out _,
                out _,
                out _))
        {
            ClearSelection();
            return;
        }

        UpdateSelectionPosition();

        if (!turnQueue.IsLocalRevealPending &&
            Time.frameCount > selectedFrame &&
            TryGetMousePress(out Vector2 pointerPosition) &&
            !PointerIsOverCard(pointerPosition))
        {
            ClearSelection();
        }
    }


    private void RefreshCardAppearance()
    {
        if (!cardScreen.TryGetOwnCardsSnapshot(
                out CardDisplayData[] cards,
                out int hp,
                out int maxHp) ||
            cards.Length != cardImages.Length)
        {
            return;
        }

        for (int index = 0; index < cards.Length; index++)
        {
            CardDisplayData card = cards[index];
            Color color = originalColors[index];

            if (card == null || card.isEmptySlot)
            {
                color.a = 0.18f;
            }
            else if (card.visibility != "hidden")
            {
                // Раскрытая карта использует тот же принцип, что и первый клик,
                // но затемнение вдвое сильнее. Исходный радиус карты не меняется.
                color.r *= 0.30f;
                color.g *= 0.30f;
                color.b *= 0.30f;
                color.a = 1f;
            }
            else if (card.isHealing && hp >= maxHp)
            {
                color.a = 1f;
            }

            if (index == selectedIndex)
            {
                color.r *= 0.55f;
                color.g *= 0.55f;
                color.b *= 0.55f;
            }
            else if (hoveredCards[index] && card != null && !card.isEmptySlot)
            {
                color.r *= 0.72f;
                color.g *= 0.72f;
                color.b *= 0.72f;
            }

            cardImages[index].color = Color.Lerp(
                cardImages[index].color,
                color,
                1f - Mathf.Exp(-18f * Time.unscaledDeltaTime));
            RefreshCardStateOverlay(index, card, hp, maxHp);
        }
    }


    private void CreateCardStateOverlays()
    {
        for (int index = 0; index < cardImages.Length; index++)
        {
            var overlayObject = new GameObject(
                "CardStateOverlay",
                typeof(RectTransform),
                typeof(CanvasRenderer),
                typeof(Image));

            RectTransform overlayRect =
                overlayObject.GetComponent<RectTransform>();
            overlayRect.SetParent(cardImages[index].transform, false);
            overlayRect.anchorMin = Vector2.zero;
            overlayRect.anchorMax = Vector2.one;
            overlayRect.offsetMin = Vector2.zero;
            overlayRect.offsetMax = Vector2.zero;

            Image background = overlayObject.GetComponent<Image>();
            background.sprite = GetRoundedSprite();
            background.type = Image.Type.Simple;
            background.raycastTarget = false;

            var textObject = new GameObject(
                "Text",
                typeof(RectTransform),
                typeof(CanvasRenderer),
                typeof(TextMeshProUGUI));

            RectTransform textRect =
                textObject.GetComponent<RectTransform>();
            textRect.SetParent(overlayRect, false);
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = new Vector2(6f, 4f);
            textRect.offsetMax = new Vector2(-6f, -4f);

            TMP_Text text = textObject.GetComponent<TMP_Text>();
            text.font = hintFont;
            text.fontSize = 14f;
            text.fontStyle = FontStyles.Bold;
            text.alignment = TextAlignmentOptions.Center;
            text.overflowMode = TextOverflowModes.Truncate;
            text.color = TextLight;
            text.raycastTarget = false;
            text.richText = false;

            stateOverlays[index] = overlayObject;
            stateOverlayBackgrounds[index] = background;
            stateOverlayTexts[index] = text;
            overlayObject.SetActive(false);
        }
    }


    private void RefreshCardStateOverlay(
        int index,
        CardDisplayData card,
        int hp,
        int maxHp)
    {
        GameObject overlayObject = stateOverlays[index];

        if (overlayObject == null)
            return;

        bool empty = card == null || card.isEmptySlot;
        bool revealed = !empty && card.visibility != "hidden";
        string blockedReason = empty ? null : CardBlockedReason(card, hp, maxHp);
        bool selectedHiddenCard =
            !empty &&
            !revealed &&
            blockedReason == null &&
            index == selectedIndex;
        bool rejectedSelection =
            selectedHiddenCard &&
            !turnQueue.IsLocalRevealPending &&
            Time.unscaledTime < feedbackUntil;

        if (!empty &&
            !revealed &&
            blockedReason == null &&
            !selectedHiddenCard)
        {
            overlayObject.SetActive(false);
            return;
        }

        RectTransform rect = overlayObject.GetComponent<RectTransform>();
        overlayObject.SetActive(true);

        if (empty)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = Vector2.zero;
            stateOverlayBackgrounds[index].color =
                new Color(SurfaceBase.r, SurfaceBase.g, SurfaceBase.b, 0.96f);
            stateOverlayTexts[index].text = "Использовано";
            stateOverlayTexts[index].fontSize = 16f;
            stateOverlayTexts[index].color = TextLight;
        }
        else if (selectedHiddenCard)
        {
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.offsetMin = new Vector2(6f, -38f);
            rect.offsetMax = new Vector2(-6f, -6f);
            stateOverlayBackgrounds[index].color =
                rejectedSelection
                    ? BrandPink
                    : turnQueue.IsLocalRevealPending
                        ? Lavender
                        : ActionBlue;
            stateOverlayTexts[index].text = rejectedSelection
                ? "Отклонено"
                : turnQueue.IsLocalRevealPending
                    ? "Ожидание"
                    : card.foodRestored > 0 ? $"Еда +{card.foodRestored}\nЕщё клик" : "Ещё клик";
            stateOverlayTexts[index].fontSize = 14f;
            stateOverlayTexts[index].color = BackgroundDeep;
        }
        else if (blockedReason != null)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = Vector2.zero;
            stateOverlayBackgrounds[index].color =
                new Color(SurfaceBase.r, SurfaceBase.g, SurfaceBase.b, 0.86f);
            stateOverlayTexts[index].text = "Недоступно\n" + blockedReason;
            stateOverlayTexts[index].fontSize = 13f;
            stateOverlayTexts[index].color = TextLight;
        }
        else
        {
            rect.anchorMin = new Vector2(1f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(1f, 1f);
            rect.anchoredPosition = new Vector2(-6f, -6f);
            rect.sizeDelta = new Vector2(82f, 24f);
            stateOverlayBackgrounds[index].color = Lavender;
            stateOverlayTexts[index].text = "Раскрыта";
            stateOverlayTexts[index].fontSize = 12f;
            stateOverlayTexts[index].color = BackgroundDeep;
        }
    }


    private void UpdateSelectionPosition()
    {
        if (selectionFrame == null)
            return;

        Image source = cardImages[selectedIndex];

        source.rectTransform.GetWorldCorners(corners);

        Vector3 bottomLeft =
            overlayRoot.InverseTransformPoint(corners[0]);

        Vector3 topRight =
            overlayRoot.InverseTransformPoint(corners[2]);

        Vector2 center = (bottomLeft + topRight) * 0.5f;
        Vector2 size = topRight - bottomLeft;

        selectionFrame.rectTransform.anchoredPosition =
            center + new Vector2(0f, selectedLift);

        selectionFrame.rectTransform.sizeDelta =
            size * Mathf.Max(1f, selectedScale) + new Vector2(12f, 12f);

    }


    public void SetHovered(int index, bool hovered)
    {
        if (!configured ||
            !isActiveAndEnabled ||
            index < 0 ||
            index >= hoveredCards.Length)
        {
            return;
        }

        hoveredCards[index] = hovered;
    }


    public void RequestCard(int index)
    {
        if (!configured ||
            !isActiveAndEnabled ||
            turnQueue.IsLocalRevealPending ||
            index < 0 ||
            index >= cardImages.Length)
        {
            return;
        }

        if (selectedIndex == index)
        {
            ConfirmSelected();
            return;
        }

        if (!cardScreen.TryGetOwnCardsSnapshot(
                out CardDisplayData[] cards,
                out _,
                out _) ||
            cards.Length != cardImages.Length)
        {
            return;
        }

        CardDisplayData card = cards[index];

        if (card == null ||
            card.isEmptySlot ||
            cardImages[index].sprite == null)
        {
            return;
        }

        ClearSelection();
        feedbackUntil = 0f;

        selectedIndex = index;
        selectedFrame = Time.frameCount;
        selectedDefinitionId = card.definitionId;
        selectedInstanceId = card.instanceId;

        Color dimmed = originalColors[index];
        dimmed.r *= 0.55f;
        dimmed.g *= 0.55f;
        dimmed.b *= 0.55f;

        cardImages[index].color = dimmed;

        overlayRoot.SetAsLastSibling();
        UpdateSelectionPosition();
    }


    private void ConfirmSelected()
    {
        if (!TryGetSelectedCard(
                out CardDisplayData card,
                out int hp,
                out int maxHp) ||
            !turnQueue.CanRequestLocalReveal ||
            card.visibility != "hidden" || CardBlockedReason(card, hp, maxHp) != null)
        {
            return;
        }

        int code = GetSelectionCode(card);

        if (code < 0)
            return;

        string instanceId = card.instanceId;

        turnQueue.RequestRevealCard(code, instanceId);
    }


    private string CardBlockedReason(CardDisplayData card, int hp, int maxHp)
    {
        if (card.isHealing && hp >= maxHp)
            return "Здоровье уже восстановлено";
        if (card.foodRestored > 0)
        {
            var stock = turnQueue.GetComponent<BunkerSession>().CurrentPublicEconomy;
            if (stock.Available && card.foodRestored > stock.FoodCapacity - stock.Food)
                return $"Нужно {card.foodRestored} места на складе";
        }
        return null;
    }

    private void OnRevealResult(bool accepted, string message)
    {
        if (accepted)
        {
            feedbackUntil = 0f;
            ClearSelection();
            return;
        }

        feedbackUntil = Time.unscaledTime + 3f;
    }


    private bool TryGetSelectedCard(
        out CardDisplayData card,
        out int hp,
        out int maxHp)
    {
        card = null;
        hp = 0;
        maxHp = 0;

        if (selectedIndex < 0 ||
            !cardScreen.TryGetOwnCardsSnapshot(
                out CardDisplayData[] cards,
                out hp,
                out maxHp) ||
            selectedIndex >= cards.Length)
        {
            return false;
        }

        card = cards[selectedIndex];

        return card != null &&
            !card.isEmptySlot &&
            card.definitionId == selectedDefinitionId &&
            card.instanceId == selectedInstanceId;
    }


    private bool PointerIsOverCard(Vector2 pointerPosition)
    {
        if (EventSystem.current == null)
            return false;

        var pointer = new PointerEventData(EventSystem.current)
        {
            position = pointerPosition
        };

        raycastResults.Clear();
        EventSystem.current.RaycastAll(pointer, raycastResults);

        if (raycastResults.Count == 0)
            return false;

        OwnHandCardClick hit =
            raycastResults[0].gameObject
                .GetComponentInParent<OwnHandCardClick>();

        return hit != null && hit.BelongsTo(this);
    }


    private static bool TryGetMousePress(out Vector2 position)
    {
#if ENABLE_INPUT_SYSTEM
        if (Mouse.current == null)
        {
            position = Vector2.zero;
            return false;
        }

        position = Mouse.current.position.ReadValue();
        return Mouse.current.leftButton.wasPressedThisFrame;
#elif ENABLE_LEGACY_INPUT_MANAGER
        position = Input.mousePosition;
        return Input.GetMouseButtonDown(0);
#else
        position = Vector2.zero;
        return false;
#endif
    }


    private static Sprite GetRoundedSprite()
    {
        if (roundedSprite != null)
            return roundedSprite;

        const int size = 64;
        const float radius = 7f;
        Texture2D texture = new Texture2D(
            size,
            size,
            TextureFormat.RGBA32,
            false);

        texture.name = "UI02 Rounded Surface (runtime)";
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.filterMode = FilterMode.Bilinear;

        var pixels = new Color32[size * size];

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
                float distance = Mathf.Sqrt(
                    outsideX * outsideX + outsideY * outsideY) +
                    Mathf.Min(Mathf.Max(px, py), 0f) - radius;
                byte alpha = (byte)Mathf.RoundToInt(
                    255f * Mathf.Clamp01(0.5f - distance));
                pixels[y * size + x] = new Color32(255, 255, 255, alpha);
            }
        }

        texture.SetPixels32(pixels);
        texture.Apply(false, true);

        roundedSprite = Sprite.Create(
            texture,
            new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f),
            100f,
            0,
            SpriteMeshType.FullRect,
            new Vector4(9f, 9f, 9f, 9f));

        roundedSprite.name = "UI02 Rounded Sliced (runtime)";
        return roundedSprite;
    }


    private void ClearSelection()
    {
        if (configured && selectedIndex >= 0)
        {
            Image source = cardImages[selectedIndex];

            if (source != null)
                source.color = originalColors[selectedIndex];
        }

        selectedIndex = -1;
        selectedDefinitionId = null;
        selectedInstanceId = null;

        if (selectionFrame != null)
            selectionFrame.gameObject.SetActive(false);

        for (int i = 0; i < hoveredCards.Length; i++)
            hoveredCards[i] = false;
    }


    private static int GetSelectionCode(CardDisplayData card)
    {
        switch (card.type)
        {
            case "profession": return 0;
            case "age": return 1;
            case "health": return 2;
            case "phobia": return 3;
            case "fact": return 4;
            case "hobby": return 5;

            case "baggage":
                return card.inventorySlot >= 0 &&
                       card.inventorySlot < 2
                    ? 6 + card.inventorySlot
                    : -1;

            default: return -1;
        }
    }


    private void OnDisable()
    {
        if (turnQueue != null)
            turnQueue.LocalRevealResult -= OnRevealResult;

        ClearSelection();
    }


    private void OnDestroy()
    {
        if (overlayRoot != null)
            Destroy(overlayRoot.gameObject);
    }
}


public sealed class OwnHandCardClick :
    MonoBehaviour,
    IPointerClickHandler,
    IPointerEnterHandler,
    IPointerExitHandler
{
    private OwnHandRevealInput owner;
    private int cardIndex;


    public void Initialize(
        OwnHandRevealInput source,
        int index)
    {
        owner = source;
        cardIndex = index;
    }


    public bool BelongsTo(OwnHandRevealInput source)
    {
        return owner == source;
    }


    public void OnPointerEnter(PointerEventData eventData)
    {
        if (owner != null)
            owner.SetHovered(cardIndex, true);
    }


    public void OnPointerExit(PointerEventData eventData)
    {
        if (owner != null)
            owner.SetHovered(cardIndex, false);
    }


    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData.button ==
                PointerEventData.InputButton.Left &&
            owner != null)
        {
            owner.RequestCard(cardIndex);
        }
    }
}
