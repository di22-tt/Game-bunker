// R1-05C r3 — автономные проверки суммирующего расчёта шансов
using System;
using UnityEngine;

public class BunkerEventChanceCalculatorTest : MonoBehaviour
{
    [ContextMenu("Run Event Chance Tests")]
    public void RunEventChanceTests()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("Автономные проверки запускайте вне Play Mode.", this);
            return;
        }

        Action[] tests =
        {
            TestMatchingItem,
            TestProfession,
            TestHobby,
            TestFact,
            TestPhobia,
            TestAge,
            TestHealth,
            TestGroupContributions,
            TestHiddenCards,
            TestRequiresAny,
            TestNoMatchingCards,
            TestUpperLimit,
            TestEligibility,
            TestInvalidRule
        };

        int passed = 0;

        try
        {
            foreach (Action test in tests)
            {
                test();
                passed++;
            }

            Debug.Log(
                $"Расчёт шансов: {passed}/{tests.Length} проверок пройдены. " +
                "Это автономный расчёт, не сетевой тест и не бросок успеха.",
                this);
        }
        catch (Exception exception)
        {
            Debug.LogError(
                "Расчёт шансов: пройдено " + passed + "/" + tests.Length +
                ". Ошибка:\n" + exception.Message,
                this);
        }
    }

    private static BunkerEventChanceRule Rule(
        string[] requiresAny = null,
        string[] matching = null,
        string[] negative = null)
    {
        return new BunkerEventChanceRule(
            "test_option",
            requiresAny ?? Array.Empty<string>(),
            matching ?? new[] { "repair" },
            negative ?? Array.Empty<string>());
    }

    private static BunkerInventoryItem Item(
        string id,
        bool visible = true,
        string tag = "repair")
    {
        return new BunkerInventoryItem(
            id,
            id,
            id,
            1,
            visible,
            new[] { tag });
    }

    private static BunkerExecutorCandidate Person(
        int id,
        bool profession = false,
        bool hobby = false,
        bool fact = false,
        bool phobia = false,
        BunkerAgeContribution age = BunkerAgeContribution.None,
        BunkerHealthContribution health = BunkerHealthContribution.None,
        bool skillPublic = true,
        bool active = true,
        bool connected = true,
        bool bot = false,
        params BunkerInventoryItem[] items)
    {
        return new BunkerExecutorCandidate(
            id,
            active,
            connected,
            bot,
            profession
                ? new BunkerChanceSkill(skillPublic, new[] { "repair" })
                : null,
            hobby
                ? new BunkerChanceSkill(skillPublic, new[] { "repair" })
                : null,
            fact
                ? new BunkerChanceSkill(skillPublic, new[] { "repair" })
                : null,
            phobia
                ? new BunkerChanceSkill(skillPublic, new[] { "fear_darkness" })
                : null,
            age,
            health,
            items);
    }

    private static void Require(bool value, string reason)
    {
        if (!value)
            throw new InvalidOperationException(reason);
    }

    private static void TestMatchingItem()
    {
        var result = BunkerEventChanceCalculator.Evaluate(
            Rule(),
            new[] { Person(1, items: Item("item_a")) });

        Require(
            result.IsAvailable && result.ChancePercent == 12,
            "Подходящий предмет должен давать +12.");
    }

    private static void TestProfession()
    {
        var result = BunkerEventChanceCalculator.Evaluate(
            Rule(),
            new[] { Person(1, profession: true) });

        Require(
            result.ChancePercent == 15,
            "Подходящая профессия должна давать +15.");
    }

    private static void TestHobby()
    {
        var result = BunkerEventChanceCalculator.Evaluate(
            Rule(),
            new[] { Person(1, hobby: true) });

        Require(
            result.ChancePercent == 10,
            "Подходящее хобби должно давать +10.");
    }

    private static void TestFact()
    {
        var result = BunkerEventChanceCalculator.Evaluate(
            Rule(),
            new[] { Person(1, fact: true) });

        Require(
            result.ChancePercent == 10,
            "Подходящий факт должен давать +10.");
    }

    private static void TestPhobia()
    {
        var rule = Rule(
            negative: new[] { "fear_darkness" });

        var result = BunkerEventChanceCalculator.Evaluate(
            rule,
            new[] { Person(1, phobia: true) });

        Require(
            result.ChancePercent == 0,
            "Мешающая фобия должна давать −10 и не может сделать шанс отрицательным.");
    }

    private static void TestAge()
    {
        var favorable = BunkerEventChanceCalculator.Evaluate(
            Rule(),
            new[] { Person(1, age: BunkerAgeContribution.Favorable) });

        var unfavorable = BunkerEventChanceCalculator.Evaluate(
            Rule(),
            new[] { Person(1, age: BunkerAgeContribution.Unfavorable) });

        Require(
            favorable.ChancePercent == 3,
            "Подходящий возраст должен давать +3.");

        Require(
            unfavorable.ChancePercent == 0,
            "Неблагоприятный возраст должен давать −3 и не может сделать шанс отрицательным.");
    }

    private static void TestHealth()
    {
        var full = BunkerEventChanceCalculator.Evaluate(
            Rule(),
            new[] { Person(1, health: BunkerHealthContribution.Favorable) });

        var other = BunkerEventChanceCalculator.Evaluate(
            Rule(),
            new[] { Person(1, health: BunkerHealthContribution.Unfavorable) });

        Require(
            full.ChancePercent == 5,
            "Абсолютное здоровье должно давать +5.");

        Require(
            other.ChancePercent == 0,
            "Другое здоровье должно давать −3 и не может сделать шанс отрицательным.");
    }

    private static void TestGroupContributions()
    {
        var candidates = new[]
        {
            Person(1, profession: true, items: Item("item_a")),
            Person(2, hobby: true),
            Person(3, fact: true)
        };

        var result = BunkerEventChanceCalculator.Evaluate(
            Rule(),
            candidates);

        Require(
            result.ChancePercent == 47,
            "Вклады разных участников должны складываться: 15 + 12 + 10 + 10.");
    }

    private static void TestHiddenCards()
    {
        var hiddenItem = Item("item_a", visible: false);

        var hiddenSkillPerson = Person(
            1,
            profession: true,
            hobby: true,
            fact: true,
            skillPublic: false,
            items: hiddenItem);

        var result = BunkerEventChanceCalculator.Evaluate(
            Rule(),
            new[] { hiddenSkillPerson });

        Require(
            result.ChancePercent == 0,
            "Скрытые карты не должны давать вклад.");
    }

    private static void TestRequiresAny()
    {
        var rule = Rule(
            requiresAny: new[] { "repair" },
            matching: new[] { "repair" });

        var withoutItem = BunkerEventChanceCalculator.Evaluate(
            rule,
            new[] { Person(1, profession: true) });

        var withItem = BunkerEventChanceCalculator.Evaluate(
            rule,
            new[] { Person(1, profession: true, items: Item("item_a")) });

        Require(
            !withoutItem.IsAvailable,
            "Без требуемого раскрытого предмета вариант должен быть недоступен.");

        Require(
            withItem.IsAvailable && withItem.ChancePercent == 27,
            "С требуемым предметом вариант должен быть доступен: 15 + 12.");
    }

    private static void TestNoMatchingCards()
    {
        var result = BunkerEventChanceCalculator.Evaluate(
            Rule(),
            new[] { Person(1) });

        Require(
            result.IsAvailable && result.ChancePercent == 0,
            "Без подходящих раскрытых карт шанс должен быть 0%.");
    }

    private static void TestUpperLimit()
    {
        var candidates = new[]
        {
            Person(1, profession: true, health: BunkerHealthContribution.Favorable),
            Person(2, profession: true, health: BunkerHealthContribution.Favorable),
            Person(3, profession: true, health: BunkerHealthContribution.Favorable),
            Person(4, profession: true, health: BunkerHealthContribution.Favorable),
            Person(5, profession: true, health: BunkerHealthContribution.Favorable),
            Person(6, profession: true, health: BunkerHealthContribution.Favorable),
            Person(7, profession: true, health: BunkerHealthContribution.Favorable)
        };

        var result = BunkerEventChanceCalculator.Evaluate(
            Rule(),
            candidates);

        Require(
            result.ChancePercent == 95,
            "Итоговый шанс не должен превышать 95%.");
    }

    private static void TestEligibility()
    {
        var inactive = BunkerEventChanceCalculator.Evaluate(
            Rule(),
            new[] { Person(1, profession: true, active: false) });

        var disconnectedHuman = BunkerEventChanceCalculator.Evaluate(
            Rule(),
            new[] { Person(1, profession: true, connected: false) });

        var bot = BunkerEventChanceCalculator.Evaluate(
            Rule(),
            new[] { Person(1, profession: true, connected: false, bot: true) });

        Require(
            !inactive.IsAvailable,
            "Неактивный персонаж не должен участвовать.");

        Require(
            !disconnectedHuman.IsAvailable,
            "Отключённый человек не должен участвовать.");

        Require(
            bot.IsAvailable && bot.ChancePercent == 15,
            "Бот является серверным персонажем и должен участвовать без подключения.");
    }

    private static void TestInvalidRule()
    {
        bool rejected = false;

        try
        {
            _ = new BunkerEventChanceRule(
                "bad_option",
                null,
                Array.Empty<string>(),
                Array.Empty<string>());
        }
        catch (ArgumentNullException)
        {
            rejected = true;
        }

        Require(
            rejected,
            "Правило без массива тегов должно быть отклонено.");
    }
}