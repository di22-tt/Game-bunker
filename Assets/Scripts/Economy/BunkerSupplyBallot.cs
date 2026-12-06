using System.Collections.Generic;

namespace Bunker.Economy
{
    internal sealed class BunkerSupplyBallot
    {
        public const int OptionCount = 4;
        private readonly HashSet<int> voters;
        private readonly Dictionary<int, BunkerSupplyAction> votes = new();
        private readonly int[] totals = new int[OptionCount];

        public int Week { get; }
        public double Deadline { get; }
        public int AvailableMask { get; }
        public int EligibleCount => voters.Count;
        public int VoteCount => votes.Count;

        public BunkerSupplyBallot(int week, IEnumerable<int> eligible, int availableMask, double deadline)
        {
            Week = week;
            voters = new HashSet<int>(eligible);
            AvailableMask = availableMask;
            Deadline = deadline;
        }

        public bool IsEligible(int participant) => voters.Contains(participant);
        public int ChoiceFor(int participant) => votes.TryGetValue(participant, out var vote) ? (int)vote : -1;
        public bool HasClosed(double now) => votes.Count >= voters.Count || now >= Deadline;

        public bool TryVote(int participant, int choice, double now)
        {
            if (choice < 0 || choice >= OptionCount || (AvailableMask & (1 << choice)) == 0 ||
                !IsEligible(participant) || HasClosed(now) || votes.ContainsKey(participant))
                return false;

            votes.Add(participant, (BunkerSupplyAction)choice);
            totals[choice]++;
            return true;
        }

        public BunkerSupplyAction Winner()
        {
            int mostVotes = 0;
            var winner = BunkerSupplyAction.None;
            for (int i = 0; i < totals.Length; i++)
            {
                int count = totals[i];
                if (count > mostVotes)
                {
                    mostVotes = count;
                    winner = (BunkerSupplyAction)i;
                }
                else if (count == mostVotes)
                {
                    winner = BunkerSupplyAction.None;
                }
            }
            return winner;
        }
    }
}
