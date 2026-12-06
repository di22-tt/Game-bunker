using System;
using System.Collections.Generic;
using System.Text;

public partial class BunkerSession
{
    internal sealed class WeeklyEconomyResult
    {
        public string Summary { get; }
        public int Deaths { get; }
        public bool HasPersonalLosses => losses.Count > 0;

        private readonly Dictionary<int, (int Lost, int Remaining)> losses;

        public WeeklyEconomyResult(string summary, int deaths, Dictionary<int, (int Lost, int Remaining)> losses)
        {
            Summary = summary;
            Deaths = deaths;
            this.losses = losses;
        }

        public string FormatPersonalLoss(int participant)
        {
            if (!losses.TryGetValue(participant, out var health))
                return "";

            return $"От дефицита ваш персонаж потерял {health.Lost} HP. " +
                $"Осталось {health.Remaining}/{BunkerHealthModel.MaxHp} HP.\n";
        }
    }

    private int economyOutcomeWeek;
    private int firstEconomyDeathWeek;
    private int preparedEconomyWeek;
    private string phobiaSummary;
    private int settledEconomyWeek;
    private WeeklyEconomyResult settledEconomy;

    internal bool WeeklyEconomyEnabled => economyConfig?.WeeklyConsequencesEnabled == true;

    internal string FormatWeeklyEconomyLoss(int participant) =>
        settledEconomyWeek == CurrentWeek ? settledEconomy?.FormatPersonalLoss(participant) ?? "" : "";

    private void ResetWeeklyEconomy()
    {
        economyOutcomeWeek = 0;
        firstEconomyDeathWeek = 0;
        preparedEconomyWeek = 0;
        phobiaSummary = null;
        settledEconomyWeek = 0;
        settledEconomy = null;
    }

    internal (int Food, int Water, int Morale) PreviewEventEffects(RoundEventDefinition definition, int index, bool success) =>
        WeeklyEconomyEnabled ? RoundEventEffects.Resolve(definition, index, success, economyConfig.EventFailureMoraleLoss) : default;

    internal string ServerRecordEconomyOutcome(RoundEventDefinition definition, int index, bool success, int deaths)
    {
        if (!WeeklyEconomyEnabled || !IsSpawned || !IsServer || IsPaused ||
            Phase != BunkerPhase.RoundOneEvent || economyOutcomeWeek == CurrentWeek)
            return "";

        economyOutcomeWeek = CurrentWeek;
        var before = economyModel.Current;
        var effect = PreviewEventEffects(definition, index, success);
        economyModel.ApplyResourceChange(effect.Food, effect.Water, effect.Morale);
        ApplyFirstDeathPenalty(deaths);
        var after = economyModel.Current;
        ServerRefreshEconomy();
        return RoundEventEffects.Describe((after.Food - before.Food, after.Water - before.Water, after.Morale - before.Morale));
    }

    internal void ServerUseCalmWeekFallback()
    {
        if (!IsServer || Phase != BunkerPhase.RoundOneEvent)
            return;
        roundHasEvent.Value = false;
        roundEventDamageRoll.Value = 0;
    }

    internal bool TrySettleWeeklyEconomy(LobbyParticipantRegistry.ParticipantRecord[] records,
        BunkerHealthModel health, out WeeklyEconomyResult settlement)
    {
        settlement = null;
        if (!WeeklyEconomyEnabled)
            return true;
        if (!IsSpawned || !IsServer || IsPaused || Phase != BunkerPhase.RoundOneEvent ||
            economyOutcomeWeek != CurrentWeek)
            return false;

        if (settledEconomyWeek == CurrentWeek)
        {
            settlement = settledEconomy;
            return true;
        }

        var exile = GetComponent<ServerExileVoteController>();
        var survivors = new List<(int Id, int Hp)>(records.Length);
        foreach (var record in records)
        {
            if (!health.TryGetHealth(record.ParticipantId, out int hp))
                return false;
            if (hp > 0 && !exile.ServerIsExiled(record.ParticipantId))
                survivors.Add((record.ParticipantId, hp));
        }

        string supplySummary = "";
        if (survivors.Count > 0)
        {
            if (preparedEconomyWeek != CurrentWeek)
            {
                var preparation = new StringBuilder();
                ApplyWeeklyPhobias(survivors, preparation);
                phobiaSummary = preparation.ToString();
                preparedEconomyWeek = CurrentWeek;
                if (phobiaSummary.Length > 0)
                    ServerRefreshEconomy();
            }

            if (!TryFinishWeeklySupply(records, survivors, out supplySummary))
                return false;
        }

        var losses = new Dictionary<int, (int Lost, int Remaining)>();
        var summary = new StringBuilder();
        int deaths = 0;
        if (survivors.Count > 0)
        {
            summary.Append(phobiaSummary).Append(supplySummary);
            var before = economyModel.Current;
            var consumed = economyModel.ConsumeWeek(survivors.Count);
            summary.AppendLine($"Расход запасов · еда {before.Food - consumed.After.Food} из {consumed.FoodRequired} · " +
                $"вода {before.Water - consumed.After.Water} из {consumed.WaterRequired}.");

            int damage = consumed.DamagePerSurvivor;
            int shortageMoraleLoss = before.Morale - consumed.After.Morale;
            if (consumed.FoodDeficit > 0 || consumed.WaterDeficit > 0)
                summary.AppendLine($"Дефицит · еда {consumed.FoodDeficit} · вода {consumed.WaterDeficit}." +
                    (shortageMoraleLoss > 0 ? $" Мораль −{shortageMoraleLoss}." : "") +
                    (damage > 0 ? $" Урон до {damage} HP каждому живому в бункере." : ""));

            if (damage > 0)
            {
                // The roster and HP were captured before consumption. All losses share that snapshot.
                foreach (var survivor in survivors)
                {
                    if (!health.TryApplyDamage(survivor.Id, damage, out bool died, out string reason))
                        throw new InvalidOperationException(reason);

                    int lost = Math.Min(survivor.Hp, damage);
                    losses.Add(survivor.Id, (lost, survivor.Hp - lost));
                    if (died)
                        deaths++;
                }
            }

            int deathPenalty = ApplyFirstDeathPenalty(deaths);
            if (deaths > 0)
                summary.AppendLine($"Погибло от дефицита — {deaths}." +
                    (deathPenalty > 0 ? $" Мораль −{deathPenalty} за первую гибель недели." : ""));
        }

        settledEconomy = settlement = new WeeklyEconomyResult(summary.ToString(), deaths, losses);
        settledEconomyWeek = CurrentWeek;
        if (settlement.HasPersonalLosses)
            GetComponent<ServerInventoryController>().ServerRefreshOwnerViews();
        ServerRefreshEconomy();
        return true;
    }

    private void ApplyWeeklyPhobias(List<(int Id, int Hp)> survivors, StringBuilder summary)
    {
        if (!economyConfig.PhobiaPenaltiesEnabled)
            return;

        var dealer = GetComponent<ServerCardDealer>();
        var reasons = new List<string>();
        int before = economyModel.Current.Morale;
        foreach (var survivor in survivors)
        {
            if (!dealer.TryGetPublicPhobia(survivor.Id, out string id, out string title))
                continue;
            int penalty = economyConfig.GetPhobiaMoralePenalty(id, survivors.Count);
            if (penalty == 0)
                continue;

            DecreaseMorale(penalty);
            reasons.Add(title);
        }

        int moraleLoss = before - economyModel.Current.Morale;
        if (reasons.Count > 0)
            summary.AppendLine($"Фобии · {string.Join(", ", reasons)}." +
                (moraleLoss > 0 ? $" Мораль −{moraleLoss}." : ""));
    }

    private int ApplyFirstDeathPenalty(int deaths)
    {
        if (deaths <= 0 || firstEconomyDeathWeek == CurrentWeek)
            return 0;

        firstEconomyDeathWeek = CurrentWeek;
        return DecreaseMorale(economyConfig.FirstDeathMoraleLoss);
    }

    private int DecreaseMorale(int amount)
    {
        int before = economyModel.Current.Morale;
        return before - economyModel.ApplyResourceChange(0, 0, -amount).Morale;
    }
}
