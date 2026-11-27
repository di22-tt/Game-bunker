// PROLOGUE-01 r2 — отображение выбранной катастрофы
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;


namespace Bunker.UI
{
    [DisallowMultipleComponent]
    public sealed class PrologueController : MonoBehaviour
    {
        [Header("UI References")]
        [SerializeField] private TextMeshProUGUI titleText;
        [SerializeField] private TextMeshProUGUI bodyText;
        [SerializeField] private Image illustrationImage;


        [Header("Illustrations")]
        [SerializeField] private Sprite acidRainSprite;
        [SerializeField] private Sprite blackoutSprite;
        [SerializeField] private Sprite nuclearSprite;
        [SerializeField] private Sprite pandemicSprite;
        [SerializeField] private Sprite volcanoSprite;
        [SerializeField] private Sprite zombieSprite;


        private readonly Dictionary<string, Sprite> illustrations =
            new Dictionary<string, Sprite>();


        private void Awake()
        {
            BuildIllustrationMap();
        }


        public void Show(CatastropheDefinition catastrophe)
        {
            if (catastrophe == null)
            {
                Debug.LogError(
                    "[PrologueController] Катастрофа не выбрана.",
                    this);
                return;
            }


            if (titleText != null)
            {
                titleText.text = catastrophe.title;
            }


            if (bodyText != null)
            {
                bodyText.text = catastrophe.prologue;
            }


            ApplyIllustration(catastrophe.illustrationId);
        }


        private void BuildIllustrationMap()
        {
            illustrations.Clear();


            AddIllustration("ill_acid_rain", acidRainSprite);
            AddIllustration("ill_blackout", blackoutSprite);
            AddIllustration("ill_nuclear", nuclearSprite);
            AddIllustration("ill_pandemic", pandemicSprite);
            AddIllustration("ill_volcano", volcanoSprite);
            AddIllustration("ill_zombie", zombieSprite);
        }


        private void AddIllustration(string id, Sprite sprite)
        {
            if (string.IsNullOrWhiteSpace(id) || sprite == null)
            {
                return;
            }


            illustrations[id] = sprite;
        }


        private void ApplyIllustration(string illustrationId)
        {
            if (illustrationImage == null)
            {
                Debug.LogError(
                    "[PrologueController] Illustration Image is not assigned.",
                    this);
                return;
            }


            if (string.IsNullOrWhiteSpace(illustrationId) ||
                !illustrations.TryGetValue(
                    illustrationId,
                    out Sprite sprite))
            {
                Debug.LogError(
                    "[PrologueController] Иллюстрация не найдена: " +
                    illustrationId,
                    this);
                return;
            }


            illustrationImage.sprite = sprite;
        }
    }
}