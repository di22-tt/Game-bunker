using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

namespace Bunker.UI
{
    internal sealed class StudyWelcomeLayout : MonoBehaviour
    {
        private static readonly Color Surface = new Color32(28, 24, 57, 255);
        private static readonly Color Raised = new Color32(55, 53, 93, 255);
        private static readonly Color Text = new Color32(240, 237, 248, 255);
        private static readonly Color Secondary = new Color32(213, 208, 229, 255);
        private static readonly Color Lavender = new Color32(160, 150, 210, 255);
        private static readonly Color Blue = new Color32(68, 161, 215, 255);

        private RectTransform viewport;
        private LayoutElement entrySize;
        private VerticalLayoutGroup feedLayout;
        private TMP_Text template;
        private Sprite panelSprite;
        private BunkerSession session;
        private LobbyRoster roster;
        private CardScreenView cardScreen;
        private OwnHandRevealInput hand;
        private OwnCardImageView artSource;
        private readonly Image[] illustrations = new Image[8];
        private TMP_Text playerName;
        private TMP_Text catastropheTitle;
        private TMP_Text catastropheBody;
        private readonly TMP_Text[] cardValues = new TMP_Text[8];
        private bool cardsLoaded;
        private CatastropheDefinition displayedCatastrophe;

        internal static TopStatusBar Install(BunkerSession session, TMP_Text counter, Button button, TMP_Text caption)
        {
            if (counter == null || button == null || caption == null)
                return null;

            var entry = counter.transform.parent;
            var scroll = entry.GetComponentInParent<ScrollRect>(true);
            if (entry.name != "StudyFeedEntry" || scroll == null ||
                scroll.viewport == null || !entry.TryGetComponent<LayoutElement>(out var size) ||
                !entry.TryGetComponent<Image>(out var background))
                return null;

            var layout = entry.gameObject.AddComponent<StudyWelcomeLayout>();
            layout.viewport = scroll.viewport;
            layout.entrySize = size;
            layout.feedLayout = entry.parent.GetComponent<VerticalLayoutGroup>();
            layout.template = counter;
            layout.panelSprite = background.sprite;
            var canvas = scroll.GetComponentInParent<Canvas>(true);
            layout.session = session;
            layout.roster = session.GetComponent<LobbyRoster>();
            layout.cardScreen = session.GetComponent<CardScreenView>();
            layout.hand = canvas != null ? canvas.GetComponentInChildren<OwnHandRevealInput>(true) : null;
            layout.artSource = canvas != null ? canvas.GetComponentInChildren<OwnCardImageView>(true) : null;
            layout.Build(background, counter, button, caption);
            return canvas != null ? canvas.transform.Find("TopBar")?.GetComponent<TopStatusBar>() : null;
        }

        private void Build(Image background, TMP_Text counter, Button button, TMP_Text caption)
        {
            background.color = Raised;
            entrySize.preferredHeight = -1f;

            var root = gameObject.AddComponent<VerticalLayoutGroup>();
            root.padding = new RectOffset(40, 40, 32, 32);

            root.childControlWidth = true;
            root.childControlHeight = true;
            root.childForceExpandHeight = false;
            root.childForceExpandWidth = false;
            root.childAlignment = TextAnchor.UpperCenter;

            var content = AddStack(transform, "Dossier", 0);
            var contentSize = content.gameObject.AddComponent<LayoutElement>();
            contentSize.minWidth = 0;
            contentSize.preferredWidth = 1000;
            content.GetComponent<VerticalLayoutGroup>().spacing = 16;

            var header = Columns(content, "Header", 680);
            var identityPanel = AddPanel(header, "IdentityPanel", 3);
            var identity = Columns(identityPanel, "Identity", 0);
            AddArt(identity, 0, 100);
            var bio = AddStack(identity, "IdentityText", 0);
            SetColumnWeight(bio, 1);
            AddText(bio, "Неделя 1 · Личная анкета · Только вам", 16, Lavender);
            playerName = AddText(bio, "Ваш персонаж", 27, Text, true);
            AddCard(bio, 0, 23);
            AddCard(bio, 1, 18);

            var outside = AddPanel(header, "Outside", 2);
            AddText(outside, "Обстановка снаружи", 16, Lavender);
            catastropheTitle = AddText(outside, "", 23, Text, true);
            catastropheBody = AddText(outside, "", 18, Secondary);

            var middle = Columns(content, "DossierBody", 680);
            var profile = AddPanel(middle, "Profile", 3);
            AddText(profile, "О персонаже", 20, Text, true);
            var first = Columns(profile, "HealthAndFear", 320);
            AddField(first, "Здоровье", 2);
            AddField(first, "Фобия", 4);
            var second = Columns(profile, "HobbyAndFact", 320);
            AddField(second, "Хобби", 3);
            AddField(second, "Факт", 5);

            var bag = AddPanel(middle, "Baggage", 2);
            AddText(bag, "С чем пришли", 20, Text, true);
            for (int slot = 6; slot < 8; slot++)
            {
                var itemPanel = AddStack(bag, "ItemPanel", 10);
                AddSurface(itemPanel, Raised);
                var item = Columns(itemPanel, "Item", 0);
                AddArt(item, slot, 44);
                item.GetComponent<DossierColumnsLayout>().childAlignment = TextAnchor.MiddleLeft;
                var value = AddCard(item, slot, 20);
                SetColumnWeight(value.rectTransform, 1);
            }

            var readiness = AddStack(content, "ReadinessPanel", 18);
            AddSurface(readiness, Surface);
            var action = Columns(readiness, "Readiness", 640);
            action.GetComponent<DossierColumnsLayout>().childAlignment = TextAnchor.MiddleLeft;
            var prompt = AddStack(action, "FirstTurn", 0);
            SetColumnWeight(prompt, 1);
            AddText(prompt, "Что вы расскажете о себе первым?", 20, Text, true);
            AddText(prompt, "Когда все будут готовы, начнутся личные ходы.", 18, Secondary);

            var footer = AddStack(action, "Confirmation", 0);
            var footerSize = GetLayoutElement(footer.gameObject);
            footerSize.minWidth = 0;
            footerSize.preferredWidth = 270;
            footerSize.flexibleWidth = 0;
            MoveTo(button.transform, footer);
            var buttonSize = GetLayoutElement(button.gameObject);
            buttonSize.preferredWidth = 270;
            buttonSize.minHeight = 48;
            buttonSize.preferredHeight = 48;
            if (button.targetGraphic != null)
                button.targetGraphic.color = Color.white;
            var colors = button.colors;
            colors.normalColor = Blue;
            colors.highlightedColor = new Color32(123, 195, 235, 255);
            colors.selectedColor = colors.highlightedColor;
            colors.pressedColor = Lavender;
            colors.disabledColor = Lavender;
            button.colors = colors;
            caption.fontSize = 20;
            caption.enableAutoSizing = false;
            caption.color = Surface;
            caption.raycastTarget = false;

            MoveTo(counter.transform, footer);
            ConfigureText(counter, 16, Lavender, false);
        }

        private void LateUpdate()
        {
            if (roster != null && !string.IsNullOrEmpty(roster.LocalNickname))
                playerName.text = roster.LocalNickname;

            var catastrophe = session.SelectedCatastrophe;
            if (catastrophe != displayedCatastrophe)
            {
                displayedCatastrophe = catastrophe;
                catastropheTitle.text = catastrophe != null
                    ? catastrophe.title : "Обстановка снаружи";
                catastropheBody.text = catastrophe?.short_description ?? "";
            }

            if (!cardsLoaded && cardScreen != null &&
                cardScreen.TryGetOwnCardsSnapshot(out var cards, out _, out _) &&
                cards.Length == cardValues.Length)
            {
                for (int index = 0; index < cards.Length; index++)
                {
                    cardValues[index].text = cards[index]?.title ?? "—";
                    if (illustrations[index] != null)
                    {
                        var sprite = artSource != null ? artSource.LoadCardSprite(cards[index]) : null;
                        illustrations[index].sprite = sprite;
                        if (sprite != null)
                            illustrations[index].GetComponent<AspectRatioFitter>().aspectRatio =
                                sprite.rect.width / sprite.rect.height;
                        illustrations[index].transform.parent.gameObject.SetActive(sprite != null);
                    }
                }

                cardsLoaded = true;
            }

            int padding = feedLayout != null ? feedLayout.padding.vertical : 0;
            float height = Mathf.Max(0f, viewport.rect.height - padding);
            if (!Mathf.Approximately(entrySize.minHeight, height))
                entrySize.minHeight = height;
        }

        private static void SetColumnWeight(RectTransform column, float weight)
        {
            var size = column.gameObject.AddComponent<LayoutElement>();
            size.minWidth = 0;
            size.preferredWidth = 0;
            size.flexibleWidth = weight;
        }

        private static RectTransform Columns(Transform parent, string name, float stackBelow)
        {
            var rect = CreateRect(parent, name);
            var group = rect.gameObject.AddComponent<DossierColumnsLayout>();
            group.stackBelow = stackBelow;
            group.spacing = 20;
            group.childControlWidth = group.childControlHeight = true;
            group.childForceExpandWidth = false;
            group.childForceExpandHeight = false;
            group.childAlignment = TextAnchor.UpperLeft;
            return rect;
        }

        private void AddArt(Transform parent, int slot, int size)
        {
            var rect = CreateRect(parent, "CardArt");
            rect.gameObject.AddComponent<RectMask2D>();
            var element = rect.gameObject.AddComponent<LayoutElement>();
            element.minWidth = element.preferredWidth = size;
            element.flexibleWidth = 0;
            element.preferredHeight = size;

            var art = CreateRect(rect, "Illustration");
            art.anchorMin = new Vector2(0, 1);
            art.anchorMax = Vector2.one;
            art.pivot = new Vector2(0.5f, 1);
            art.sizeDelta = Vector2.zero;
            var image = art.gameObject.AddComponent<Image>();
            image.raycastTarget = false;
            var aspect = art.gameObject.AddComponent<AspectRatioFitter>();
            aspect.aspectMode = AspectRatioFitter.AspectMode.WidthControlsHeight;
            illustrations[slot] = image;
            rect.gameObject.SetActive(false);
        }

        private void AddField(Transform parent, string category, int slot)
        {
            var field = AddStack(parent, category, 12);
            AddSurface(field, Raised);
            SetColumnWeight(field, 1);
            field.GetComponent<VerticalLayoutGroup>().spacing = 4;
            AddText(field, category, 16, Lavender);
            AddCard(field, slot, 23);
        }

        private TMP_Text AddCard(Transform parent, int slot, int size)
        {
            var label = AddText(parent, "—", size, Text, slot == 0);
            cardValues[slot] = label;
            label.raycastTarget = true;
            var trigger = label.gameObject.AddComponent<EventTrigger>();
            var enter = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
            enter.callback.AddListener(_ => Highlight(cardsLoaded ? slot : -1));
            var exit = new EventTrigger.Entry { eventID = EventTriggerType.PointerExit };
            exit.callback.AddListener(_ => Highlight(-1));
            trigger.triggers.Add(enter);
            trigger.triggers.Add(exit);
            return label;
        }

        private void Highlight(int slot)
        {
            if (hand != null)
                hand.SetDossierHighlight(slot);
        }

        private void OnDisable()
        {
            Highlight(-1);
            cardsLoaded = false;
        }

        private RectTransform AddPanel(Transform parent, string name, float weight)
        {
            var panel = AddStack(parent, name, 18);
            AddSurface(panel, Surface);
            SetColumnWeight(panel, weight);
            panel.GetComponent<VerticalLayoutGroup>().spacing = 12;
            return panel;
        }

        private void AddSurface(RectTransform rect, Color color)
        {
            var image = rect.gameObject.AddComponent<Image>();
            image.sprite = panelSprite;
            image.type = Image.Type.Sliced;
            image.color = color;
            image.raycastTarget = false;
        }

        private static RectTransform AddStack(Transform parent, string name, int padding)
        {
            var rect = CreateRect(parent, name);
            var group = rect.gameObject.AddComponent<VerticalLayoutGroup>();
            group.padding = new RectOffset(padding, padding, padding, padding);
            group.spacing = 8f;
            group.childControlWidth = true;
            group.childControlHeight = true;
            group.childForceExpandWidth = true;
            group.childForceExpandHeight = false;
            return rect;
        }

        private TMP_Text AddText(Transform parent, string value, int size, Color color, bool bold = false)
        {
            var label = CreateRect(parent, "Text").gameObject.AddComponent<TextMeshProUGUI>();
            label.font = template.font;
            ConfigureText(label, size, color, bold);
            label.richText = false;
            label.text = value;
            return label;
        }

        private static void ConfigureText(TMP_Text label, int size, Color color, bool bold)
        {
            label.enableAutoSizing = false;
            label.textWrappingMode = TextWrappingModes.Normal;
            label.fontSize = size;
            label.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
            label.alignment = TextAlignmentOptions.TopLeft;
            label.color = color;
            label.raycastTarget = false;
        }

        private static RectTransform CreateRect(Transform parent, string name)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            MoveTo(rect, parent);
            return rect;
        }

        private static void MoveTo(Transform item, Transform parent)
        {
            item.SetParent(parent, false);
            item.gameObject.layer = parent.gameObject.layer;
        }

        private static LayoutElement GetLayoutElement(GameObject item)
        {
            return item.TryGetComponent<LayoutElement>(out var element)
                ? element : item.AddComponent<LayoutElement>();
        }
    }
}
