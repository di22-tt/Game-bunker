// CONTENT-03 r1 — числовой возраст
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

public class CardContentLoader : MonoBehaviour
{
    public const string HpModeFull = "full";
    public const string HpModeRandom = "random";
    public const string EffectNone = "none";
    public const string EffectHeal = "heal";
    private const string HealthyTitle = "Абсолютно здоров";
    private const int RequiredCharacters = LobbyParticipantRegistry.TotalParticipants;

    [Serializable]
    public class CardDefinition
    {
        public string id;
        public string title;
        public string type;
        public string visibility;
        public int tier;
        public string[] associations;
        public string text;
        public string initial_hp_mode;
        public string effect;
        public int age_years;
    }

    [Serializable]
    private class CardFile
    {
        public CardDefinition[] cards;
    }

    private static readonly string[] RequiredTypes =
    {
        "profession", "age", "health", "baggage", "phobia", "fact", "hobby"
    };

    private CardDefinition[] loadedCards = Array.Empty<CardDefinition>();
    public bool IsLoaded { get; private set; }
    public int LoadedCardCount => loadedCards.Length;

    public CardDefinition[] GetCardsSnapshot()
    {
        if (!IsLoaded)
            throw new InvalidOperationException("Сначала успешно загрузите карты.");

        var result = new CardDefinition[loadedCards.Length];
        for (int i = 0; i < loadedCards.Length; i++)
        {
            CardDefinition source = loadedCards[i];
            result[i] = new CardDefinition
            {
                id = source.id,
                title = source.title,
                type = source.type,
                visibility = source.visibility,
                tier = source.tier,
                associations = (string[])source.associations.Clone(),
                text = source.text,
                initial_hp_mode = source.initial_hp_mode,
                effect = source.effect,
                age_years = source.age_years
            };
        }
        return result;
    }

    [ContextMenu("Validate Card Content")]
    public void ValidateCardContent()
    {
        TryLoad();
    }

    public bool TryLoad()
    {
        IsLoaded = false;
        loadedCards = Array.Empty<CardDefinition>();
        string path = Path.Combine(Application.streamingAssetsPath, "Content", "cards.json");
        if (!File.Exists(path))
        {
            Debug.LogError($"Карты не загружены: файл не найден.\n{path}", this);
            return false;
        }

        CardFile file;
        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
            {
                Debug.LogError("Карты не загружены: cards.json пуст.", this);
                return false;
            }
            file = JsonUtility.FromJson<CardFile>(json);
        }
        catch (Exception exception)
        {
            Debug.LogError("Не удалось прочитать cards.json:\n" + exception.Message, this);
            return false;
        }

        if (file == null || file.cards == null || file.cards.Length == 0)
        {
            Debug.LogError("Карты не загружены: нужен непустой массив cards.", this);
            return false;
        }

        var errors = new List<string>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var typeCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string type in RequiredTypes)
            typeCounts.Add(type, 0);

        int healthyCards = 0;
        int healingItems = 0;
        int ordinaryItems = 0;

        for (int index = 0; index < file.cards.Length; index++)
        {
            CardDefinition card = file.cards[index];
            string location = $"cards[{index}]";
            if (card == null)
            {
                errors.Add(location + ": запись карты отсутствует.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(card.id))
                errors.Add(location + ": отсутствует id.");
            else
            {
                location += $" (id: {card.id})";
                if (card.id != card.id.Trim())
                    errors.Add(location + ": пробелы по краям id запрещены.");
                if (!ids.Add(card.id))
                    errors.Add(location + ": повторяется id.");
            }

            if (string.IsNullOrWhiteSpace(card.title))
                errors.Add(location + ": отсутствует title.");

            bool knownType = card.type != null && typeCounts.ContainsKey(card.type);
            if (!knownType)
                errors.Add(location + $": неизвестный или пустой type '{card.type}'.");
            else
                typeCounts[card.type]++;

            if (card.visibility != "hidden")
                errors.Add(location + ": начальная visibility должна быть 'hidden'.");
            if (card.tier < 1 || card.tier > 3)
                errors.Add(location + ": tier должен быть от 1 до 3.");

            if (card.associations == null || card.associations.Length == 0)
                errors.Add(location + ": нужен непустой массив associations.");
            else
            {
                var tags = new HashSet<string>(StringComparer.Ordinal);
                foreach (string tag in card.associations)
                {
                    if (string.IsNullOrWhiteSpace(tag))
                        errors.Add(location + ": пустая ассоциация.");
                    else
                    {
                        if (tag != tag.Trim())
                            errors.Add(location + $": пробелы по краям ассоциации '{tag}'.");
                        if (!tags.Add(tag))
                            errors.Add(location + $": повторяется ассоциация '{tag}'.");
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(card.text))
                errors.Add(location + ": отсутствует text.");

            if (knownType && card.type == "age")
            {
                if (card.age_years <= 0)
                    errors.Add(location + ": нужен age_years — положительное целое число. Возраст из title не вычисляется.");
            }
            else if (card.age_years != 0)
            {
                errors.Add(location + ": ненулевой age_years разрешён только для age.");
            }

            if (knownType && card.type == "health")
            {
                bool healthy = string.Equals(
                    card.title == null ? null : card.title.Trim(),
                    HealthyTitle,
                    StringComparison.OrdinalIgnoreCase);
                string expectedMode = healthy ? HpModeFull : HpModeRandom;
                if (card.initial_hp_mode != expectedMode)
                    errors.Add(location + $": initial_hp_mode должен быть '{expectedMode}'.");
                if (healthy && card.initial_hp_mode == HpModeFull)
                    healthyCards++;
            }
            else if (!string.IsNullOrEmpty(card.initial_hp_mode))
            {
                errors.Add(location + ": initial_hp_mode разрешён только для health.");
            }

            if (knownType && card.type == "baggage")
            {
                if (card.effect == EffectNone)
                    ordinaryItems++;
                else if (card.effect == EffectHeal)
                    healingItems++;
                else
                    errors.Add(location + ": для baggage нужен effect 'none' или 'heal'.");
            }
            else if (!string.IsNullOrEmpty(card.effect))
            {
                errors.Add(location + ": effect разрешён только для baggage.");
            }
        }

        foreach (string type in RequiredTypes)
        {
            if (type == "baggage") continue;
            if (typeCounts[type] < RequiredCharacters)
                errors.Add($"Категория '{type}': нужно минимум {RequiredCharacters} определений для уникальной раздачи характеристик на полный состав.");
        }
        if (healthyCards == 0)
            errors.Add("Нужна хотя бы одна карта здоровья 'Абсолютно здоров' с initial_hp_mode: full.");
        if (ordinaryItems == 0)
            errors.Add("Нужен хотя бы один обычный предмет baggage с effect: none.");
        if (healingItems == 0)
            errors.Add("Нужен хотя бы один лечебный предмет baggage с effect: heal.");

        if (errors.Count > 0)
        {
            Debug.LogError("Карты не загружены. Ошибки проверки:\n- " + string.Join("\n- ", errors), this);
            return false;
        }

        loadedCards = file.cards;
        IsLoaded = true;
        var summary = new StringBuilder();
        summary.AppendLine($"Карты проверены и загружены: {LoadedCardCount}.");
        foreach (string type in RequiredTypes)
            summary.AppendLine($"{type}: {typeCounts[type]}");
        summary.AppendLine($"Обычных предметов: {ordinaryItems}; лечебных: {healingItems}.");
        summary.AppendLine("Все определения карт имеют начальную видимость hidden.");
        summary.AppendLine("Числовой возраст проверен и сохраняется в снимке контента.");
        Debug.Log(summary.ToString(), this);
        return true;
    }
}
