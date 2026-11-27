// R1-05C r5 — суммирующий расчёт шансов по формату events-3.json
using System;
using System.Collections.Generic;

public sealed class BunkerEventChanceRule
{
    public string OptionId { get; }
    internal HashSet<string> RequiresAnyTags { get; }
    internal HashSet<string> MatchingTags { get; }
    internal HashSet<string> NegativeTags { get; }

    public BunkerEventChanceRule(string optionId,
        string[] requiresAnyTags, string[] matchingTags, string[] negativeTags)
    {
        if (string.IsNullOrWhiteSpace(optionId))
            throw new ArgumentException("Нужен идентификатор варианта.");

        OptionId = optionId;
        RequiresAnyTags = ValidateTags(requiresAnyTags, "requires_any");
        MatchingTags = ValidateTags(matchingTags, "matching_tags");
        NegativeTags = ValidateTags(negativeTags, "negative_tags");
    }

    private static HashSet<string> ValidateTags(string[] tags, string location)
    {
        if (tags == null) throw new ArgumentNullException(location);

        var result = new HashSet<string>(StringComparer.Ordinal);

        foreach (string tag in tags)
        {
            if (string.IsNullOrWhiteSpace(tag) || !result.Add(tag))
                throw new ArgumentException(
                    "Пустой или повторяющийся тег: " + location);
        }

        return result;
    }
}

public sealed class BunkerChanceSkill
{
    private readonly string[] associations;

    public bool IsPublic { get; }

    public BunkerChanceSkill(bool isPublic, string[] associations)
    {
        if (associations == null)
            throw new ArgumentNullException(nameof(associations));

        IsPublic = isPublic;
        this.associations = (string[])associations.Clone();

        foreach (string tag in this.associations)
        {
            if (string.IsNullOrWhiteSpace(tag))
                throw new ArgumentException("Пустой тег навыка.");
        }
    }

    internal bool Matches(HashSet<string> tags)
    {
        if (!IsPublic) return false;

        foreach (string tag in associations)
        {
            if (tags.Contains(tag)) return true;
        }

        return false;
    }
}

public enum BunkerAgeContribution
{
    None = 0,
    Favorable = 1,
    Unfavorable = 2
}

public enum BunkerHealthContribution
{
    None = 0,
    Favorable = 1,
    Unfavorable = 2
}

public sealed class BunkerExecutorCandidate
{
    public int ParticipantId { get; }
    public bool IsActive { get; }
    public bool IsConnected { get; }
    public bool IsBot { get; }
    public BunkerChanceSkill Profession { get; }
    public BunkerChanceSkill Hobby { get; }
    public BunkerChanceSkill Fact { get; }
    public BunkerChanceSkill Phobia { get; }
    public BunkerAgeContribution Age { get; }
    public BunkerHealthContribution Health { get; }
    public IReadOnlyList<BunkerInventoryItem> Items { get; }

    public BunkerExecutorCandidate(int participantId, bool isActive,
        bool isConnected, bool isBot, BunkerChanceSkill profession,
        BunkerChanceSkill hobby, BunkerChanceSkill fact,
        BunkerChanceSkill phobia, BunkerAgeContribution age,
        BunkerHealthContribution health, IEnumerable<BunkerInventoryItem> items)
    {
        if (participantId <= 0)
            throw new ArgumentOutOfRangeException(nameof(participantId));

        ParticipantId = participantId;
        IsActive = isActive;
        IsConnected = isConnected;
        IsBot = isBot;
        Profession = profession;
        Hobby = hobby;
        Fact = fact;
        Phobia = phobia;
        Age = age;
        Health = health;

        var itemList = new List<BunkerInventoryItem>();

        if (items != null)
        {
            foreach (BunkerInventoryItem item in items)
            {
                if (item != null)
                    itemList.Add(item);
            }
        }

        Items = itemList.AsReadOnly();
    }
}

public sealed class BunkerChanceContribution
{
    public string Label { get; }
    public int Points { get; }

    public BunkerChanceContribution(string label, int points)
    {
        if (string.IsNullOrWhiteSpace(label))
            throw new ArgumentException("Нужно описание вклада.");

        Label = label;
        Points = points;
    }
}

public sealed class BunkerEventChanceResult
{
    public string OptionId { get; }
    public bool IsAvailable { get; }
    public int ChancePercent { get; }
    public IReadOnlyList<BunkerChanceContribution> Contributions { get; }
    public string Reason { get; }

    internal BunkerEventChanceResult(string optionId, bool available,
        int chance, List<BunkerChanceContribution> contributions, string reason)
    {
        OptionId = optionId;
        IsAvailable = available;
        ChancePercent = chance;
        Contributions = contributions.AsReadOnly();
        Reason = reason ?? string.Empty;
    }
}

public static class BunkerEventChanceCalculator
{
    public const int MinimumChancePercent = 0;
    public const int MaximumChancePercent = 95;

    private const int ProfessionBonus = 15;
    private const int HobbyBonus = 10;
    private const int FactBonus = 10;
    private const int ItemBonus = 12;
    private const int PhobiaPenalty = -10;
    private const int FavorableAgeBonus = 3;
    private const int UnfavorableAgePenalty = -3;
    private const int FullHealthBonus = 5;
    private const int OtherHealthPenalty = -3;

    public static BunkerEventChanceResult Evaluate(
        BunkerEventChanceRule rule,
        IEnumerable<BunkerExecutorCandidate> candidates)
    {
        if (rule == null) throw new ArgumentNullException(nameof(rule));
        if (candidates == null) throw new ArgumentNullException(nameof(candidates));

        var ids = new HashSet<int>();
        var contributions = new List<BunkerChanceContribution>();
        bool hasEligibleParticipant = false;
        bool hasRequiredTag = false;

        foreach (BunkerExecutorCandidate candidate in candidates)
        {
            if (candidate == null || !ids.Add(candidate.ParticipantId))
                throw new ArgumentException(
                    "Пустой или повторяющийся кандидат.");

            if (!candidate.IsActive ||
                (!candidate.IsBot && !candidate.IsConnected))
            {
                continue;
            }

            hasEligibleParticipant = true;

            if (candidate.Profession != null &&
                candidate.Profession.Matches(rule.RequiresAnyTags))
            {
                hasRequiredTag = true;
            }

            if (candidate.Hobby != null &&
                candidate.Hobby.Matches(rule.RequiresAnyTags))
            {
                hasRequiredTag = true;
            }

            if (candidate.Fact != null &&
                candidate.Fact.Matches(rule.RequiresAnyTags))
            {
                hasRequiredTag = true;
            }

            if (candidate.Phobia != null &&
                candidate.Phobia.Matches(rule.RequiresAnyTags))
            {
                hasRequiredTag = true;
            }

            if (candidate.Profession != null &&
                candidate.Profession.Matches(rule.MatchingTags))
            {
                contributions.Add(new BunkerChanceContribution(
                    "Подходящая профессия", ProfessionBonus));
            }

            if (candidate.Hobby != null &&
                candidate.Hobby.Matches(rule.MatchingTags))
            {
                contributions.Add(new BunkerChanceContribution(
                    "Подходящее хобби", HobbyBonus));
            }

            if (candidate.Fact != null &&
                candidate.Fact.Matches(rule.MatchingTags))
            {
                contributions.Add(new BunkerChanceContribution(
                    "Подходящий факт", FactBonus));
            }

            if (candidate.Phobia != null &&
                candidate.Phobia.Matches(rule.NegativeTags))
            {
                contributions.Add(new BunkerChanceContribution(
                    "Мешающая фобия", PhobiaPenalty));
            }

            if (candidate.Age == BunkerAgeContribution.Favorable)
            {
                contributions.Add(new BunkerChanceContribution(
                    "Подходящий возраст", FavorableAgeBonus));
            }
            else if (candidate.Age == BunkerAgeContribution.Unfavorable)
            {
                contributions.Add(new BunkerChanceContribution(
                    "Неблагоприятный возраст", UnfavorableAgePenalty));
            }

            if (candidate.Health == BunkerHealthContribution.Favorable)
            {
                contributions.Add(new BunkerChanceContribution(
                    "Абсолютное здоровье", FullHealthBonus));
            }
            else if (candidate.Health == BunkerHealthContribution.Unfavorable)
            {
                contributions.Add(new BunkerChanceContribution(
                    "Проблемы со здоровьем", OtherHealthPenalty));
            }

            foreach (BunkerInventoryItem item in candidate.Items)
            {
                if (!item.IsPublic) continue;

                if (MatchesItem(item, rule.RequiresAnyTags))
                    hasRequiredTag = true;

                if (MatchesItem(item, rule.MatchingTags))
                {
                    contributions.Add(new BunkerChanceContribution(
                        "Подходящий предмет: " + item.Title, ItemBonus));
                }
            }
        }

        if (!hasEligibleParticipant)
        {
            return new BunkerEventChanceResult(
                rule.OptionId,
                false,
                0,
                contributions,
                "Нет доступного исполнителя.");
        }

        if (rule.RequiresAnyTags.Count > 0 && !hasRequiredTag)
        {
            return new BunkerEventChanceResult(
                rule.OptionId,
                false,
                0,
                contributions,
                "Нет подходящей раскрытой карты или предмета.");
        }

        int total = 0;

        foreach (BunkerChanceContribution contribution in contributions)
            total += contribution.Points;

        int chance = Math.Clamp(
            total, MinimumChancePercent, MaximumChancePercent);

        return new BunkerEventChanceResult(
            rule.OptionId,
            true,
            chance,
            contributions,
            string.Empty);
    }

    private static bool MatchesItem(
        BunkerInventoryItem item, HashSet<string> tags)
    {
        foreach (string tag in item.GetAssociationsSnapshot())
        {
            if (tags.Contains(tag)) return true;
        }

        return false;
    }
}