// EXILE-01 r1 — ручная самопроверка чистой модели в Unity Editor.
// Меню: Bunker / Проверить серверные правила изгнания.
#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;

public static class ExileVoteModelEditorCheck
{
    [MenuItem("Bunker/Проверить серверные правила изгнания")]
    private static void Run()
    {
        try
        {
            CheckVotingAndTie();
            CheckSkipAndRestrictions();
            Debug.Log("EXILE-01: все проверки серверной модели изгнания пройдены.");
        }
        catch (Exception exception)
        {
            Debug.LogError("EXILE-01: проверка не пройдена: " + exception);
        }
    }

    private static void CheckVotingAndTie()
    {
        var model = new ServerExileVoteModel();
        // Избиратель 6 погиб (голосует), кандидаты 1–5 живы.
        Require(model.TryBeginWeekVote(
            2, new[] { 1, 2, 3, 4, 5, 6 },
            new[] { 1, 2, 3, 4, 5 },
            out bool required, out _) && required,
            "Не удалось начать голосование недели 2.");
        Require(!model.CanBeCandidate(6) && model.CanVote(6),
            "Погибший должен голосовать, но не быть кандидатом.");
        Require(model.TryCastVote(1, 1, out _),
            "Самоголосование должно быть допустимо.");
        Require(!model.TryCastVote(1, 2, out _),
            "Повторный голос принят.");
        Require(model.TryCastVote(2, 2, out _) &&
                model.TryCastVote(3, 1, out _) &&
                model.TryCastVote(4, 2, out _) &&
                model.TryCastVote(5, 3, out _) &&
                model.TryCastVote(6, 3, out _),
            "Не удалось собрать голоса, включая голос погибшего.");
        Require(model.TryResolve(false, out var outcome, out _, out _) &&
                outcome == ServerExileVoteModel.VoteOutcome.RepeatRequired &&
                model.GetCandidateIds().Length == 3 &&
                model.VotingRound == 2,
            "При ничьей не открыто повторное голосование лидеров.");
        Require(!model.TryCastVote(1, 4, out _),
            "В повторном голосовании принят голос за выбывшего из списка лидеров.");
        Require(model.TryCastVote(1, 2, out _) &&
                model.TryCastVote(2, 2, out _) &&
                model.TryCastVote(3, 2, out _) &&
                model.TryCastVote(4, 2, out _) &&
                model.TryCastVote(5, 1, out _) &&
                model.TryCastVote(6, 1, out _),
            "Не удалось провести повторное голосование.");
        Require(model.TryResolve(false, out outcome, out int exiled, out _) &&
                outcome == ServerExileVoteModel.VoteOutcome.Exiled &&
                exiled == 2 && model.IsExiled(2),
            "Победитель голосования не изгнан.");
        Require(model.TryBeginWeekVote(
            3, new[] { 1, 3, 4, 5, 6 },
            new[] { 1, 3, 4, 5 },
            out required, out _) && required,
            "Не открылось голосование недели 3.");
        Require(!model.CanVote(2) && !model.CanBeCandidate(2),
            "Изгнанный участвует в следующем голосовании.");
    }

    private static void CheckSkipAndRestrictions()
    {
        var model = new ServerExileVoteModel();
        Require(!model.TryBeginWeekVote(
            1, new[] { 1, 2, 3 }, new[] { 1, 2, 3 },
            out _, out _), "Нельзя изгонять в первую неделю.");
        Require(model.TryBeginWeekVote(
            2, new[] { 1, 2, 3, 4, 5, 6 },
            new[] { 1, 2, 3 }, out bool required, out _) &&
            !required && !model.IsOpen,
            "При трёх живых изгнание должно пропускаться.");
        Require(!model.TryBeginWeekVote(
            2, new[] { 1, 2, 3, 4, 5, 6 },
            new[] { 1, 2, 3, 4 }, out _, out _),
            "Повторный запуск завершённой недели разрешён.");
        Require(!model.TryBeginWeekVote(
            5, new[] { 1, 2, 3, 4 }, new[] { 1, 2, 3, 4 },
            out _, out _), "Нельзя изгонять в финальную неделю.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
#endif
