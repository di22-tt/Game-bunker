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
    private int week;
    private int votingRound;
    private bool isOpen;
    private int survivors;
    private int firstRoundOfBallot;

    public bool IsFinalVote { get; private set; }
    public bool RequiresFinalVote => week == BunkerSession.TotalWeeks && !isOpen &&
        !IsFinalVote && survivors == BunkerSession.FinalSurvivorTarget + 1;

    public int Week => week;
    public int VotingRound => votingRound;
    public int BallotRound => isOpen ? votingRound - firstRoundOfBallot + 1 : 0;

    public bool IsWeekComplete(int currentWeek) =>
        !BunkerSession.IsExileWeek(currentWeek) ||
        (week == currentWeek && !isOpen && !RequiresFinalVote);
    public bool IsOpen => isOpen;
    public int VotesReceived => votes.Count;
    public int EligibleVoters => voterIds.Count;
    public int ExiledCount => exiledIds.Count;

    public bool IsExiled(int participantId)
    {
        return exiledIds.Contains(participantId);
    }

    public bool HasVoted(int participantId) => votes.ContainsKey(participantId);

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
        if (!BunkerSession.IsExileWeek(currentWeek))
            return Fail("Изгнания разрешены только в чётные недели.", out reason);

        if (isOpen || currentWeek <= week || RequiresFinalVote)
            return Fail("Эту неделю нельзя открыть для голосования.", out reason);

        return TryBeginVote(currentWeek, voters, aliveCandidates, false, out votingRequired, out reason);
    }

    public bool TryBeginFinalVote(
        IEnumerable<int> voters,
        IEnumerable<int> aliveCandidates,
        out bool votingRequired,
        out string reason)
    {
        votingRequired = false;
        if (!RequiresFinalVote)
            return Fail("Условия последнего изгнания не выполнены.", out reason);

        return TryBeginVote(week, voters, aliveCandidates, true, out votingRequired, out reason);
    }

    private bool TryBeginVote(
        int currentWeek,
        IEnumerable<int> voters,
        IEnumerable<int> aliveCandidates,
        bool isFinalVote,
        out bool votingRequired,
        out string reason)
    {
        votingRequired = false;
        reason = "";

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
        IsFinalVote = isFinalVote;
        if (!isFinalVote)
            votingRound = 0;
        survivors = nextCandidates.Count;
        votes.Clear();
        voterIds.Clear();
        candidateIds.Clear();

        if (survivors <= BunkerSession.FinalSurvivorTarget)
            return true;

        voterIds.UnionWith(nextVoters);
        candidateIds.UnionWith(nextCandidates);
        // Номер сетевого тура уникален даже между двумя голосованиями недели 8.
        firstRoundOfBallot = ++votingRound;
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
            survivors--;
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
