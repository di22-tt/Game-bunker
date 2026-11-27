// R1-06 r2 — автономные проверки журнала события
using System;
using UnityEngine;


public class BunkerEventResolutionJournalTest : MonoBehaviour
{
    [ContextMenu("Run Event Resolution Tests")]
    public void RunEventResolutionTests()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("Проверки запускайте вне Play Mode.", this);
            return;
        }

        Action[] tests =
        {
            TestExactPercentages,
            TestRepeatedAttempt,
            TestFailureNarrative,
            TestNoAction,
            TestConflictingDecision,
            TestInvalidOutcome,
            TestInvalidRoll,
            TestRepeatedNoAction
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
                $"Результат события: {passed}/{tests.Length} проверок пройдены. " +
                "Это автономная проверка, не LAN-тест.",
                this);
        }
        catch (Exception exception)
        {
            Debug.LogError(
                $"Результат события: пройдено {passed}/{tests.Length}.\n" +
                exception.Message,
                this);
        }
    }


    private static void Check(bool condition, string reason)
    {
        if (!condition)
            throw new InvalidOperationException(reason);
    }


    private static void TestExactPercentages()
    {
        int[] chances = { 20, 25, 40, 50, 60, 75, 80, 95 };

        foreach (int chance in chances)
        {
            var journal = new BunkerEventResolutionJournal();
            int successCount = 0;

            for (int value = 1; value <= 100; value++)
            {
                int roll = value;

                Check(journal.TryResolveAttempt(
                    "test:" + value,
                    "event",
                    "option",
                    chance,
                    "Успех.",
                    "Провал.",
                    () => roll,
                    out var record,
                    out bool created,
                    out var reason), reason);

                Check(created, "Новая проверка не записана.");

                if (record.Kind == BunkerEventResultKind.Success)
                    successCount++;
            }

            Check(successCount == chance, "Ошибочная граница вероятности.");
        }
    }


    private static void TestRepeatedAttempt()
    {
        var journal = new BunkerEventResolutionJournal();
        int calls = 0;

        Func<int> draw = () =>
        {
            calls++;
            return 50;
        };

        Check(journal.TryResolveAttempt(
            "key", "event", "option", 80,
            "Успех.", "Провал.", draw,
            out var first, out _, out _), "Первый вызов не принят.");

        Check(journal.TryResolveAttempt(
            "key", "event", "option", 80,
            "Успех.", "Провал.", draw,
            out var second, out bool created, out _), "Повтор не распознан.");

        Check(!created && calls == 1 &&
            ReferenceEquals(first, second) &&
            journal.RecordCount == 1,
            "Повтор создал новую попытку.");
    }


    private static void TestFailureNarrative()
    {
        var journal = new BunkerEventResolutionJournal();

        Check(journal.TryResolveAttempt(
            "key", "event", "option", 20,
            "Успех.", "Провал.",
            () => 100,
            out var record, out _, out _), "Не записан провал.");

        Check(record.Kind == BunkerEventResultKind.Failure &&
            record.Narrative == "Провал.",
            "Применён текст не того исхода.");
    }


    private static void TestNoAction()
    {
        var journal = new BunkerEventResolutionJournal();

        Check(journal.TryResolveNoAction(
            "key", "event", "Бездействие.",
            out var first, out bool created, out _), "Нет бездействия.");

        Check(created && first.Roll == 0 &&
            first.ChancePercent == 0 &&
            first.OptionId == "no_action",
            "Бездействие содержит неверные данные.");

        Check(journal.TryResolveNoAction(
            "key", "event", "Бездействие.",
            out _, out created, out _) && !created &&
            journal.RecordCount == 1,
            "Повторено бездействие.");
    }


    private static void TestConflictingDecision()
    {
        var journal = new BunkerEventResolutionJournal();

        journal.TryResolveNoAction(
            "key", "event", "Бездействие.",
            out _, out _, out _);

        int calls = 0;

        bool accepted = journal.TryResolveAttempt(
            "key", "event", "other", 80,
            "Успех.", "Провал.",
            () => { calls++; return 1; },
            out _, out _, out _);

        Check(!accepted && calls == 0 && journal.RecordCount == 1,
            "Записано второе решение для того же события.");
    }


    private static void TestInvalidOutcome()
    {
        var journal = new BunkerEventResolutionJournal();
        int calls = 0;

        bool accepted = journal.TryResolveAttempt(
            "key", "event", "option", 80,
            null, "Провал.",
            () => { calls++; return 1; },
            out _, out _, out _);

        Check(!accepted && calls == 0 && journal.RecordCount == 0,
            "Ошибка контента обнаружена после броска.");
    }


    private static void TestInvalidRoll()
    {
        var journal = new BunkerEventResolutionJournal();

        Check(!journal.TryResolveAttempt(
            "key", "event", "option", 80,
            "Успех.", "Провал.",
            () => 101,
            out _, out _, out _) && journal.RecordCount == 0,
            "Принят результат вне 1–100.");
    }


    private static void TestRepeatedNoAction()
    {
        var journal = new BunkerEventResolutionJournal();

        Check(journal.TryResolveNoAction(
            "key", "event", "Бездействие.",
            out var first, out _, out _), "Первое бездействие не записано.");

        Check(journal.TryResolveNoAction(
            "key", "event", "Бездействие.",
            out var second, out bool created, out _), "Повтор бездействия не распознан.");

        Check(!created && ReferenceEquals(first, second) &&
            journal.RecordCount == 1,
            "Повтор бездействия создал новую запись.");
    }
}