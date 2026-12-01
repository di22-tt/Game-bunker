// OWN-CARD-IMAGE-01 r1 — PNG собственных карт по DefinitionId
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;


[DisallowMultipleComponent]
public sealed class OwnCardImageView : MonoBehaviour
{
    [Header("Local Data Source")]
    [SerializeField] private CardScreenView cardScreen;

    [Header("Card Images — exactly 8")]
    [SerializeField] private Image[] cardImages = new Image[8];

    private const string CardsResourceFolder = "UI/Cards";
    private const int CardsPerHand = 8;

    private readonly Dictionary<string, Sprite> spriteCache = new();
    private GridLayoutGroup cardGrid;
    private Vector2 preferredCellSize;
    private bool gridSizeDirty;
    private float nextRefreshTime;
    private bool configurationErrorReported;

    private void Awake()
    {
        if (cardImages == null || cardImages.Length == 0 || cardImages[0] == null)
            return;

        cardGrid = cardImages[0].transform.parent?.GetComponent<GridLayoutGroup>();
        if (cardGrid != null)
            preferredCellSize = cardGrid.cellSize;
    }


    private void OnEnable()
    {
        gridSizeDirty = true;
        nextRefreshTime = 0f;
        RefreshImages();
    }

    private void OnRectTransformDimensionsChange()
    {
        gridSizeDirty = true;
    }

    private void LateUpdate()
    {
        if (!gridSizeDirty)
            return;

        gridSizeDirty = false;
        if (cardGrid != null)
            FitCardGrid(cardGrid, preferredCellSize);
    }

    private static void FitCardGrid(GridLayoutGroup grid, Vector2 preferredSize)
    {
        Rect bounds = ((RectTransform)grid.transform).rect;
        float width = bounds.width - grid.padding.horizontal -
            grid.spacing.x * (CardsPerHand - 1);
        float height = bounds.height - grid.padding.vertical;
        float scale = Mathf.Clamp01(Mathf.Min(
            width / (CardsPerHand * preferredSize.x), height / preferredSize.y));
        grid.cellSize = preferredSize * scale;
    }


    private void Update()
    {
        if (Time.unscaledTime < nextRefreshTime)
        {
            return;
        }

        nextRefreshTime = Time.unscaledTime + 0.2f;
        RefreshImages();
    }


    private bool CheckConfiguration()
    {
        bool configured =
            cardScreen != null &&
            cardImages != null &&
            cardImages.Length == CardsPerHand;

        if (configured)
        {
            foreach (Image image in cardImages)
            {
                if (image == null)
                {
                    configured = false;
                    break;
                }
            }
        }

        if (!configured && !configurationErrorReported)
        {
            Debug.LogError(
                "OwnCardImageView: назначьте Card Screen и восемь разных Card Images.",
                this);

            configurationErrorReported = true;
        }

        if (configured)
        {
            configurationErrorReported = false;
        }

        return configured;
    }


    private void RefreshImages()
    {
        if (!CheckConfiguration())
        {
            return;
        }

        if (!cardScreen.TryGetOwnCardsSnapshot(
                out CardDisplayData[] cards,
                out int currentHp,
                out int maxHp))
        {
            ClearAllImages();
            return;
        }

        if (cards.Length != cardImages.Length)
        {
            Debug.LogError(
                "OwnCardImageView: получено не восемь собственных карт.",
                this);

            ClearAllImages();
            return;
        }

        for (int index = 0; index < cards.Length; index++)
        {
            CardDisplayData card = cards[index];
            Image target = cardImages[index];

            if (card == null || card.isEmptySlot)
            {
                SetSprite(target, null);
                continue;
            }

            Sprite sprite = LoadCardSprite(card);

            if (sprite == null)
            {
                Debug.LogError(
                    "OwnCardImageView: не найден PNG для карты \"" +
                    card.definitionId +
                    "\". Ожидаемый путь: Assets/Resources/" +
                    CardsResourceFolder + "/" +
                    GetCategoryFolder(card.type) + "/" +
                    card.definitionId + ".png",
                    this);

                SetSprite(target, null);
                continue;
            }

            SetSprite(target, sprite);
        }
    }


    internal Sprite LoadCardSprite(CardDisplayData card)
    {
        if (card == null ||
            string.IsNullOrWhiteSpace(card.definitionId) ||
            string.IsNullOrWhiteSpace(card.type))
        {
            return null;
        }

        string resourcePath =
            CardsResourceFolder + "/" +
            GetCategoryFolder(card.type) + "/" +
            card.definitionId;

        if (spriteCache.TryGetValue(resourcePath, out Sprite cached))
        {
            return cached;
        }

        Sprite loaded = Resources.Load<Sprite>(resourcePath);
        spriteCache[resourcePath] = loaded;
        return loaded;
    }


    private static string GetCategoryFolder(string type)
    {
        switch (type)
        {
            case "profession":
                return "Professions";

            case "age":
                return "Ages";

            case "health":
                return "Health";

            case "phobia":
                return "Phobias";

            case "fact":
                return "Facts";

            case "hobby":
                return "Hobbies";

            case "baggage":
                return "Baggage";

            default:
                return "Unknown";
        }
    }


    private void SetSprite(Image target, Sprite sprite)
    {
        if (target.sprite != sprite)
        {
            target.sprite = sprite;
        }

        bool enabled = sprite != null;

        if (target.enabled != enabled)
        {
            target.enabled = enabled;
        }
    }


    private void ClearAllImages()
    {
        foreach (Image image in cardImages)
        {
            if (image != null)
            {
                SetSprite(image, null);
            }
        }
    }
}
