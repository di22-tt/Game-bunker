using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Bunker.UI
{
    [DisallowMultipleComponent]
    public sealed class PrologueVisuals : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private Image illustrationImage;
        [SerializeField] private Image infoPanelImage;

        [Header("Info Panel")]
        [SerializeField, Range(0f, 64f)] private float cornerRadius = 24f;
        [SerializeField, Range(1, 8)] private int cornerSegments = 6;
        private static readonly Color Surface = new Color32(28, 24, 57, 250);
        private static readonly Color Accent = new Color32(68, 161, 215, 255);
        private static readonly Color Lavender = new Color32(160, 150, 210, 255);
        private static readonly Color LightText = new Color32(240, 237, 248, 255);

        private const float PanelStart = 0.65f;
        private const float PanelDuration = 0.55f;
        private const float TextStart = 1.25f;
        private const float TextDuration = 0.40f;
        private const float ControlsStart = TextStart + TextDuration + 5f;
        private const float ControlsDuration = 0.30f;

        private CanvasGroup panelGroup;
        private CanvasGroup eyebrowGroup;
        private CanvasGroup titleGroup;
        private CanvasGroup bodyGroup;
        private CanvasGroup buttonGroup;
        private CanvasGroup readyGroup;
        private float revealStartedAt;
        private bool revealing;
        private Sprite fittedIllustration;
        private Vector2 fittedParentSize;

        private Texture2D roundedTexture;
        private Sprite roundedSprite;

        private void OnEnable()
        {
            ApplyVisuals();
            if (panelGroup == null && !ConfigureLayout())
                return;

            revealStartedAt = Time.unscaledTime;
            revealing = true;
            UpdateReveal(0f);
        }

        private void LateUpdate()
        {
            if (illustrationImage != null &&
                illustrationImage.rectTransform.parent is RectTransform parent &&
                (illustrationImage.sprite != fittedIllustration ||
                 parent.rect.size != fittedParentSize))
            {
                ApplyCoverFit();
            }

            if (revealing)
                UpdateReveal(Time.unscaledTime - revealStartedAt);
        }

        private bool ConfigureLayout()
        {
            if (infoPanelImage == null)
                return false;

            RectTransform panel = infoPanelImage.rectTransform;
            var eyebrow = panel.Find("PrologueEyebrowText")?.GetComponent<TMP_Text>();
            var title = panel.Find("PrologueTitleText")?.GetComponent<TMP_Text>();
            var body = panel.Find("PrologueBodyText")?.GetComponent<TMP_Text>();
            var ready = panel.Find("PrologueReadyText")?.GetComponent<TMP_Text>();
            var button = GetComponentInChildren<Button>(true);
            var buttonLabel = button != null ? button.GetComponentInChildren<TMP_Text>(true) : null;

            if (eyebrow == null || title == null || body == null ||
                ready == null || button == null || buttonLabel == null ||
                !(button.transform is RectTransform buttonRect))
            {
                Debug.LogError("[PrologueVisuals] Проверьте состав ProloguePanel в Lobby.", this);
                return false;
            }

            panel.anchoredPosition = Vector2.zero;
            panel.sizeDelta = new Vector2(960f, 540f);
            body.rectTransform.offsetMin = new Vector2(40f, 137f);
            body.rectTransform.offsetMax = new Vector2(-40f, -162f);
            body.enableAutoSizing = true;
            body.fontSizeMin = 22f;
            body.fontSizeMax = 25f;

            buttonRect.SetParent(panel, false);
            buttonRect.anchorMin = buttonRect.anchorMax = new Vector2(0.5f, 0f);
            buttonRect.anchoredPosition = new Vector2(0f, 93f);
            buttonRect.SetSiblingIndex(ready.transform.GetSiblingIndex());

            ready.rectTransform.anchorMin = new Vector2(0f, 0f);
            ready.rectTransform.anchorMax = new Vector2(1f, 0f);
            ready.rectTransform.sizeDelta = new Vector2(-80f, 30f);
            ready.rectTransform.anchoredPosition = new Vector2(0f, 39f);

            eyebrow.color = Lavender;
            title.color = LightText;
            body.color = LightText;
            ready.color = Lavender;
            buttonLabel.color = Surface;
            if (button.targetGraphic != null)
                button.targetGraphic.color = Color.white;

            ColorBlock colors = button.colors;
            colors.normalColor = Accent;
            colors.highlightedColor = new Color32(115, 192, 236, 255);
            colors.selectedColor = colors.highlightedColor;
            colors.pressedColor = new Color32(58, 137, 188, 255);
            colors.disabledColor = Lavender;
            button.colors = colors;

            panelGroup = GetCanvasGroup(panel);
            eyebrowGroup = GetCanvasGroup(eyebrow.transform);
            titleGroup = GetCanvasGroup(title.transform);
            bodyGroup = GetCanvasGroup(body.transform);
            buttonGroup = GetCanvasGroup(buttonRect);
            readyGroup = GetCanvasGroup(ready.transform);
            return true;
        }

        private static CanvasGroup GetCanvasGroup(Transform target)
        {
            if (target.TryGetComponent<CanvasGroup>(out var group))
                return group;

            return target.gameObject.AddComponent<CanvasGroup>();
        }

        private void UpdateReveal(float elapsed)
        {
            float panelProgress = RevealProgress(elapsed, PanelStart, PanelDuration);
            panelGroup.alpha = panelProgress;
            infoPanelImage.rectTransform.anchoredPosition =
                new Vector2(0f, Mathf.Lerp(-28f, 0f, panelProgress));

            float textProgress = RevealProgress(elapsed, TextStart, TextDuration);
            eyebrowGroup.alpha = titleGroup.alpha = bodyGroup.alpha = textProgress;

            float controlsProgress = RevealProgress(elapsed, ControlsStart, ControlsDuration);
            buttonGroup.alpha = readyGroup.alpha = controlsProgress;
            bool controlsVisible = controlsProgress >= 1f;
            buttonGroup.interactable = controlsVisible;
            buttonGroup.blocksRaycasts = controlsVisible;
            revealing = !controlsVisible;
        }

        private static float RevealProgress(float elapsed, float start, float duration)
        {
            return Mathf.SmoothStep(0f, 1f, (elapsed - start) / duration);
        }

        private void OnDestroy()
        {
            if (roundedSprite != null)
            {
                Destroy(roundedSprite);
                roundedSprite = null;
            }

            if (roundedTexture != null)
            {
                Destroy(roundedTexture);
                roundedTexture = null;
            }
        }

        public void ApplyVisuals()
        {
            ApplyRoundedPanel();
            ApplyCoverFit();
        }

        private void ApplyRoundedPanel()
        {
            if (infoPanelImage == null)
            {
                Debug.LogError("[PrologueVisuals] Info Panel Image is not assigned.", this);
                return;
            }

            if (roundedSprite == null)
            {
                int textureSize = Mathf.Max(64, Mathf.CeilToInt(cornerRadius * 4f));
                roundedTexture = CreateRoundedTexture(
                    textureSize, textureSize, cornerRadius, cornerSegments);

                roundedSprite = Sprite.Create(
                    roundedTexture,
                    new Rect(0f, 0f, textureSize, textureSize),
                    new Vector2(0.5f, 0.5f),
                    100f,
                    0,
                    SpriteMeshType.FullRect,
                    new Vector4(cornerRadius, cornerRadius, cornerRadius, cornerRadius));
            }

            infoPanelImage.sprite = roundedSprite;
            infoPanelImage.type = Image.Type.Sliced;
            infoPanelImage.color = Surface;
            infoPanelImage.raycastTarget = true;
        }

        private void ApplyCoverFit()
        {
            if (illustrationImage == null)
            {
                Debug.LogError("[PrologueVisuals] Illustration Image is not assigned.", this);
                return;
            }

            Sprite sprite = illustrationImage.sprite;
            RectTransform rect = illustrationImage.rectTransform;

            if (sprite == null || rect == null)
            {
                return;
            }

            RectTransform parent = rect.parent as RectTransform;
            if (parent == null)
            {
                return;
            }

            float parentWidth = parent.rect.width;
            float parentHeight = parent.rect.height;

            if (parentWidth <= 0f || parentHeight <= 0f)
            {
                return;
            }

            float spriteWidth = sprite.rect.width;
            float spriteHeight = sprite.rect.height;

            if (spriteWidth <= 0f || spriteHeight <= 0f)
            {
                return;
            }

            float scale = Mathf.Max(parentWidth / spriteWidth, parentHeight / spriteHeight);
            float width = spriteWidth * scale;
            float height = spriteHeight * scale;

            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.localPosition = Vector3.zero;
            rect.sizeDelta = new Vector2(width, height);

            fittedIllustration = sprite;
            fittedParentSize = parent.rect.size;
            illustrationImage.preserveAspect = false;
            illustrationImage.raycastTarget = false;
        }

        private static Texture2D CreateRoundedTexture(
            int width,
            int height,
            float radius,
            int segments)
        {
            Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;

            Color32[] pixels = new Color32[width * height];
            float innerWidth = width - radius * 2f;
            float innerHeight = height - radius * 2f;

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    float localX = x - radius;
                    float localY = y - radius;

                    bool inside;

                    if (localX < 0f && localY < 0f)
                    {
                        inside = IsInsideCorner(localX, localY, radius, segments);
                    }
                    else if (localX > innerWidth && localY < 0f)
                    {
                        inside = IsInsideCorner(localX - innerWidth, localY, radius, segments);
                    }
                    else if (localX < 0f && localY > innerHeight)
                    {
                        inside = IsInsideCorner(localX, localY - innerHeight, radius, segments);
                    }
                    else if (localX > innerWidth && localY > innerHeight)
                    {
                        inside = IsInsideCorner(localX - innerWidth, localY - innerHeight, radius, segments);
                    }
                    else
                    {
                        inside = true;
                    }

                    pixels[y * width + x] = inside
                        ? new Color32(255, 255, 255, 255)
                        : new Color32(255, 255, 255, 0);
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            return texture;
        }

        private static bool IsInsideCorner(
            float x,
            float y,
            float radius,
            int segments)
        {
            float distance = Mathf.Sqrt(x * x + y * y);

            if (distance <= radius)
            {
                return true;
            }

            if (segments <= 1)
            {
                return false;
            }

            float angle = Mathf.Atan2(y, x);
            float step = Mathf.PI * 0.5f / segments;
            int index = Mathf.Clamp(Mathf.FloorToInt(angle / step), 0, segments - 1);
            float segmentAngle = (index + 0.5f) * step;

            float segmentX = Mathf.Cos(segmentAngle) * radius;
            float segmentY = Mathf.Sin(segmentAngle) * radius;
            float segmentDistance = Mathf.Sqrt(segmentX * segmentX + segmentY * segmentY);

            return distance <= segmentDistance;
        }
    }
}
