// R1-05C r3 — загрузка случайного события из пула выбранной катастрофы
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

[Serializable]
public sealed class RoundEventEffects
{
    private const int Unspecified = int.MinValue;
    public int food = Unspecified;
    public int water = Unspecified;
    public int morale = Unspecified;

    internal bool IsValid => InRange(food, 64) && InRange(water, 64) && InRange(morale, 100);

    private static bool InRange(int value, int limit) => value == Unspecified || (value >= -limit && value <= limit);
    private static int Choose(int? value, int fallback) => value.HasValue && value != Unspecified ? value.Value : fallback;

    internal static (int Food, int Water, int Morale) Resolve(RoundEventDefinition definition, int index,
        bool succeeded, int defaultFailureMorale)
    {
        if (definition == null)
            return default;
        var option = index >= 0 ? definition.options[index] : null;
        var specific = succeeded ? option?.success_effects : option?.fail_effects;
        var common = succeeded ? null : definition.fail_effects;
        return (Choose(specific?.food, Choose(common?.food, 0)),
            Choose(specific?.water, Choose(common?.water, 0)),
            Choose(specific?.morale, Choose(common?.morale, succeeded ? 0 : -defaultFailureMorale)));
    }

    internal static string Describe((int Food, int Water, int Morale) changes)
    {
        var values = new List<string>(3);
        if (changes.Food != 0) values.Add("еда " + Signed(changes.Food));
        if (changes.Water != 0) values.Add("вода " + Signed(changes.Water));
        if (changes.Morale != 0) values.Add("мораль " + Signed(changes.Morale));
        return string.Join(" · ", values);
    }

    private static string Signed(int value) => value.ToString("+0;−0;0");
}

[Serializable]
public class RoundEventOption
{
    public string id;
    public string text;
    public string[] requires_any;
    public string[] matching_tags;
    public string[] negative_tags;
    public string success_text;
    public string fail_text;
    public RoundEventEffects success_effects;
    public RoundEventEffects fail_effects;
}

[Serializable]
public class RoundEventDefinition
{
    public string id;
    public string[] catastrophe_ids;
    public string title;
    public string description;
    public RoundEventOption[] options;
    public RoundEventEffects fail_effects;
    public bool requires_food_stock;
    public bool requires_water_stock;
}

[Serializable]
public class RoundEventFile
{
    public RoundEventDefinition[] events;
}

public class RoundEventLoader : MonoBehaviour
{
    [SerializeField] private BunkerSession session;

    private void Awake()
    {
        if (session == null)
            session = GetComponent<BunkerSession>();
    }

    [ContextMenu("Validate Events Content")]
    public void ValidateEventsContent()
    {
        if (TryLoad(out var definition) && definition != null)
            Debug.Log($"Событие выбрано и проверено: {definition.id}.", this);
    }

    public bool TryLoad(out RoundEventDefinition definition)
    {
        return TryLoad(out definition, null);
    }

    public bool TryLoad(out RoundEventDefinition definition, HashSet<string> usedEventIds)
    {
        definition = null;

        try
        {
            if (session == null)
                session = GetComponent<BunkerSession>();

            if (session == null)
                throw new InvalidOperationException("Не найден BunkerSession.");

            var catastrophe = session.SelectedCatastrophe;

            if (catastrophe == null || string.IsNullOrWhiteSpace(catastrophe.id))
                throw new InvalidOperationException("Катастрофа партии не выбрана.");

            string path = Path.Combine(
                Application.streamingAssetsPath,
                "Content",
                "events-3.json");

            if (!File.Exists(path))
                throw new InvalidOperationException("Файл событий не найден:\n" + path);

            string json = File.ReadAllText(path, Encoding.UTF8);

            if (string.IsNullOrWhiteSpace(json))
                throw new InvalidOperationException("Файл событий пуст.");

            var file = JsonUtility.FromJson<RoundEventFile>(json);

            if (file == null || file.events == null || file.events.Length == 0)
                throw new InvalidOperationException("В events-3.json нет событий.");

            var errors = new List<string>();
            var eventIds = new HashSet<string>(StringComparer.Ordinal);
            var compatible = new List<RoundEventDefinition>();

            foreach (var current in file.events)
            {
                ValidateEvent(current, eventIds, errors);

                if (current?.catastrophe_ids == null)
                    continue;

                foreach (string catastropheId in current.catastrophe_ids)
                {
                    if (string.Equals(
                            catastropheId,
                            catastrophe.id,
                            StringComparison.Ordinal))
                    {
                        compatible.Add(current);
                        break;
                    }
                }
            }

            if (errors.Count > 0)
                throw new InvalidOperationException(
                    "Ошибки events-3.json:\n- " +
                    string.Join("\n- ", errors));

            if (compatible.Count == 0)
                throw new InvalidOperationException(
                    "Для катастрофы '" + catastrophe.id +
                    "' нет совместимых событий.");

            var stock = session.CurrentPublicEconomy;
            if (session.WeeklyEconomyEnabled && stock.Available)
            {
                compatible.RemoveAll(candidate => (candidate.requires_food_stock && stock.Food == 0) ||
                    (candidate.requires_water_stock && stock.Water == 0));
                // A valid catastrophe can temporarily have no compatible incident at these stock levels.
                if (compatible.Count == 0)
                    return true;
            }

            var unused = usedEventIds == null
                ? compatible
                : compatible.FindAll(candidate => !usedEventIds.Contains(candidate.id));
            var pool = unused.Count > 0 ? unused : compatible;
            definition = pool[UnityEngine.Random.Range(0, pool.Count)];
            return true;
        }
        catch (Exception exception)
        {
            Debug.LogError("Событие не загружено:\n" + exception.Message, this);
            return false;
        }
    }

    private static void ValidateEvent(
        RoundEventDefinition value,
        HashSet<string> eventIds,
        List<string> errors)
    {
        if (value == null)
        {
            errors.Add("Событие отсутствует.");
            return;
        }

        string location = string.IsNullOrWhiteSpace(value.id)
            ? "событие без id"
            : "событие " + value.id;

        if (string.IsNullOrWhiteSpace(value.id))
            errors.Add(location + ": отсутствует id.");
        else if (!eventIds.Add(value.id))
            errors.Add(location + ": повторяется id.");

        if (value.catastrophe_ids == null || value.catastrophe_ids.Length == 0)
            errors.Add(location + ": нужен непустой catastrophe_ids.");

        if (string.IsNullOrWhiteSpace(value.title))
            errors.Add(location + ": отсутствует title.");

        if (string.IsNullOrWhiteSpace(value.description))
            errors.Add(location + ": отсутствует description.");

        if (value.options == null || value.options.Length != 3)
        {
            errors.Add(location + ": нужно ровно три варианта.");
            return;
        }

        if (value.fail_effects?.IsValid == false)
            errors.Add(location + ": неверный профиль провала.");

        var optionIds = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < value.options.Length; i++)
        {
            var option = value.options[i];
            string optionLocation = location + ", вариант " + i;

            if (option == null)
            {
                errors.Add(optionLocation + ": отсутствует.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(option.id))
                errors.Add(optionLocation + ": отсутствует id.");
            else if (!optionIds.Add(option.id))
                errors.Add(optionLocation + ": повторяется id.");

            if (string.IsNullOrWhiteSpace(option.text))
                errors.Add(optionLocation + ": отсутствует text.");

            if (string.IsNullOrWhiteSpace(option.success_text))
                errors.Add(optionLocation + ": отсутствует success_text.");

            if (string.IsNullOrWhiteSpace(option.fail_text))
                errors.Add(optionLocation + ": отсутствует fail_text.");

            if (option.success_effects?.IsValid == false || option.fail_effects?.IsValid == false)
                errors.Add(optionLocation + ": неверные последствия.");

            ValidateTags(
                option.requires_any,
                optionLocation + ".requires_any",
                true,
                errors);

            ValidateTags(
                option.matching_tags,
                optionLocation + ".matching_tags",
                true,
                errors);

            ValidateTags(
                option.negative_tags,
                optionLocation + ".negative_tags",
                true,
                errors);
        }
    }

    private static void ValidateTags(
        string[] tags,
        string location,
        bool allowEmpty,
        List<string> errors)
    {
        if (tags == null)
        {
            if (!allowEmpty)
                errors.Add(location + ": нужен массив.");
            return;
        }

        var unique = new HashSet<string>(StringComparer.Ordinal);

        foreach (string tag in tags)
        {
            if (string.IsNullOrWhiteSpace(tag) || !unique.Add(tag))
                errors.Add(location + ": пустой или повторяющийся тег.");
        }
    }
}
