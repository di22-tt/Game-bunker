using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Единый визуальный слой поверхностей Lobby. Обновляет также динамические
/// записи Feed, которые создаются уже после загрузки сцены.
/// </summary>
public sealed class UiSurfaceTheme : MonoBehaviour
{
    private static readonly Color Surface = Hex("1C1839");
    private static readonly Color SurfaceRaised = Hex("37355D");
    private static Sprite roundedSprite;
    private Canvas rootCanvas;
    private GameObject backgroundShade;
    private float nextRefresh;

    private void Awake()
    {
        rootCanvas = GetComponentInParent<Canvas>()?.rootCanvas;
        EnsureBackgroundShade();
        Refresh();
    }

    private void Update()
    {
        if (Time.unscaledTime < nextRefresh)
            return;

        nextRefresh = Time.unscaledTime + 0.5f;
        Refresh();
    }

    private void EnsureBackgroundShade()
    {
        if (rootCanvas == null)
            return;

        Transform existing = rootCanvas.transform.Find("BunkerBackgroundShade");
        if (existing != null)
        {
            backgroundShade = existing.gameObject;
            return;
        }

        backgroundShade = new GameObject("BunkerBackgroundShade",
            typeof(RectTransform), typeof(Image));
        RectTransform shadeRect = (RectTransform)backgroundShade.transform;
        shadeRect.SetParent(rootCanvas.transform, false);
        shadeRect.anchorMin = Vector2.zero;
        shadeRect.anchorMax = Vector2.one;
        shadeRect.offsetMin = Vector2.zero;
        shadeRect.offsetMax = Vector2.zero;

        Image shade = backgroundShade.GetComponent<Image>();
        shade.color = new Color(0.01f, 0.008f, 0.025f, 0.48f);
        shade.raycastTarget = false;

        Transform background = rootCanvas.transform.Find("Background");
        int index = background == null ? 0 : background.GetSiblingIndex() + 1;
        shadeRect.SetSiblingIndex(Mathf.Clamp(index, 0, rootCanvas.transform.childCount - 1));
    }

    private void Refresh()
    {
        if (rootCanvas == null)
            return;

        foreach (Image image in rootCanvas.GetComponentsInChildren<Image>(true))
        {
            if (image == null || IsCardImage(image))
                continue;

            string name = image.gameObject.name;
            if (!IsSurfaceName(name))
                continue;

            image.sprite = GetRoundedSprite();
            image.type = Image.Type.Sliced;
            image.preserveAspect = false;
            bool isResultEntry = name.Contains("RoundResultFeedEntry");
            image.color = isResultEntry
                ? Hex("26213F")
                : name.Contains("Entry") || name.Contains("Chat") ||
                  name.Contains("Feed")
                    ? SurfaceRaised
                    : Surface;
        }
    }

    private static bool IsSurfaceName(string name)
    {
        return name.Contains("Panel") ||
               name.Contains("Bar") ||
               name.Contains("Feed") ||
               name.Contains("Chat") ||
               name.Contains("Input") ||
               name.Contains("Entry");
    }

    private static bool IsCardImage(Image image)
    {
        return image.gameObject.name.Contains("CardImage") ||
               image.GetComponentInParent<OwnHandCardClick>() != null;
    }

    private static Color Hex(string value)
    {
        return ColorUtility.TryParseHtmlString("#" + value, out Color color)
            ? color
            : Color.white;
    }

    private static Sprite GetRoundedSprite()
    {
        if (roundedSprite != null)
            return roundedSprite;

        const int size = 64;
        const float radius = 14f;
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
            new Vector4(16f, 16f, 16f, 16f));
        return roundedSprite;
    }
}
