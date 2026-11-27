// EXILE-01 r1 — независимая логика серверного голосования.
// Не хранит HP и не выполняет сетевые запросы: эти проверки выполняет
// серверный контроллер, который будет подключён на следующем этапе.
using System;
using System.Collections.Generic;

public sealed class ServerExileVoteModel
{
    public enum VoteOutcome
    {
        NotReady,
        Skipped,
        RepeatRequired,
        Exiled
    }

    private readonly HashSet<int> exiledIds = new HashSet<int>();
    private readonly HashSet<int> voterIds = new HashSet<int>();
    private readonly HashSet<int> candidateIds = new HashSet<int>();
    private readonly Dictionary<int, int> votes = new Dictionary<int, int>();
    private readonly HashSet<int> completedWeeks = new HashSet<int>();
    private int week;
    private int votingRound;
    private bool isOpen;

    public int Week => week;
    public int VotingRound => votingRound;
    public bool IsOpen => isOpen;
    public int VotesReceived => votes.Count;
    public int EligibleVoters => voterIds.Count;
    public int ExiledCount => exiledIds.Count;

    public bool IsExiled(int participantId)
    {
        return exiledIds.Contains(participantId);
    }

    public bool CanVote(int participantId)
    {
        return isOpen && voterIds.Contains(participantId) &&
               !votes.ContainsKey(participantId);
    }

    public bool CanBeCandidate(int participantId)
    {
        return isOpen && candidateIds.Contains(participantId);
    }

    public int[] GetCandidateIds()
    {
        return SortedIds(candidateIds);
    }

    public int[] GetExiledIds()
    {
        return SortedIds(exiledIds);
    }

    // Вызывается сервером после расчёта урона и смертей в конце недели.
    // voters: все НЕ изгнанные персонажи, включая погибших.
    // aliveCandidates: только живые НЕ изгнанные персонажи.
    // Важно: эти наборы сервер получает из реестра и модели здоровья,
    // а не из данных, присланных клиентом.
    public bool TryBeginWeekVote(
        int currentWeek,
        IEnumerable<int> voters,
        IEnumerable<int> aliveCandidates,
        out bool votingRequired,
        out string reason)
    {
        votingRequired = false;
        reason = "";

        if (currentWeek < 2 || currentWeek > 4)
            return Fail("Изгнания разрешены только в неделях 2–4.", out reason);

        if (isOpen || completedWeeks.Contains(currentWeek) ||
            (week > 0 && currentWeek <= week))
            return Fail("Голосование этой недели уже начато или завершено.", out reason);

        if (voters == null || aliveCandidates == null)
            return Fail("Не переданы серверные списки участников.", out reason);

        HashSet<int> nextVoters = new HashSet<int>();
        HashSet<int> nextCandidates = new HashSet<int>();

        foreach (int id in voters)
        {
            if (id <= 0 || exiledIds.Contains(id) || !nextVoters.Add(id))
                return Fail("Недопустимый или повторяющийся избиратель.", out reason);
        }

        foreach (int id in aliveCandidates)
        {
            if (id <= 0 || exiledIds.Contains(id) ||
                !nextVoters.Contains(id) || !nextCandidates.Add(id))
                return Fail("Кандидаты должны быть живыми неизгнанными участниками.", out reason);
        }

        if (nextVoters.Count == 0)
            return Fail("В игре не осталось участников для голосования.", out reason);

        week = currentWeek;
        votingRound = 0;
        votes.Clear();
        voterIds.Clear();
        candidateIds.Clear();

        if (nextCandidates.Count <= 3)
        {
            // Пропуск означает завершение социального этапа этой недели.
            completedWeeks.Add(week);
            isOpen = false;
            return true;
        }

        voterIds.UnionWith(nextVoters);
        candidateIds.UnionWith(nextCandidates);
        votingRound = 1;
        isOpen = true;
        votingRequired = true;
        return true;
    }

    // Вызывать только после проверки сервером сетевого отправителя
    // и соответствия senderClientId -> participantId.
    public bool TryCastVote(int voterId, int candidateId, out string reason)
    {
        if (!isOpen)
            return Fail("Голосование не открыто.", out reason);
        if (!voterIds.Contains(voterId))
            return Fail("Персонаж не имеет права голоса.", out reason);
        if (votes.ContainsKey(voterId))
            return Fail("Повторный голос не принимается.", out reason);
        if (!candidateIds.Contains(candidateId))
            return Fail("Кандидат не участвует в текущем голосовании.", out reason);

        // Голос за себя разрешён.
        votes.Add(voterId, candidateId);
        reason = "";
        return true;
    }

    // Вызывается сервером, когда проголосовали все либо истёк таймер.
    // Неотданные голоса в подсчёт не входят.
    public bool TryResolve(
        bool deadlineReached,
        out VoteOutcome outcome,
        out int exiledParticipantId,
        out string reason)
    {
        outcome = VoteOutcome.NotReady;
        exiledParticipantId = 0;

        if (!isOpen)
            return Fail("Активного голосования нет.", out reason);
        if (!deadlineReached && votes.Count < voterIds.Count)
            return Fail("Не все проголосовали, таймер ещё не истёк.", out reason);

        Dictionary<int, int> tally = new Dictionary<int, int>();
        foreach (int candidateId in candidateIds)
            tally.Add(candidateId, 0);
        foreach (int selectedId in votes.Values)
            tally[selectedId]++;

        int maximum = -1;
        List<int> leaders = new List<int>();
        foreach (int candidateId in candidateIds)
        {
            int count = tally[candidateId];
            if (count > maximum)
            {
                maximum = count;
                leaders.Clear();
                leaders.Add(candidateId);
            }
            else if (count == maximum)
            {
                leaders.Add(candidateId);
            }
        }

        if (leaders.Count == 1)
        {
            exiledParticipantId = leaders[0];
            exiledIds.Add(exiledParticipantId);
            completedWeeks.Add(week);
            isOpen = false;
            votes.Clear();
            outcome = VoteOutcome.Exiled;
            reason = "";
            return true;
        }

        // Ничья, включая 0 голосов: новый тур только между лидерами.
        // Ни один кандидат не изгоняется случайным образом.
        candidateIds.Clear();
        candidateIds.UnionWith(leaders);
        votes.Clear();
        votingRound++;
        outcome = VoteOutcome.RepeatRequired;
        reason = "";
        return true;
    }

    private static int[] SortedIds(HashSet<int> ids)
    {
        int[] copy = new int[ids.Count];
        ids.CopyTo(copy);
        Array.Sort(copy);
        return copy;
    }

    private static bool Fail(string message, out string reason)
    {
        reason = message;
        return false;
    }
}
