using System;

namespace Bunker.Economy
{
    public readonly struct BunkerCondition
    {
        public int Food { get; }
        public int Water { get; }
        public int Morale { get; }
        public int FoodReserves { get; }
        public int WaterReserves { get; }

        internal BunkerCondition(int food, int water, int morale, int foodReserves, int waterReserves)
        {
            Food = food;
            Water = water;
            Morale = morale;
            FoodReserves = foodReserves;
            WaterReserves = waterReserves;
        }
    }

    public readonly struct BunkerConsumption
    {
        public BunkerCondition After { get; }
        public int Survivors { get; }
        public int FoodRequired { get; }
        public int WaterRequired { get; }
        public int FoodDeficit { get; }
        public int WaterDeficit { get; }
        public int DamagePerSurvivor { get; }

        internal BunkerConsumption(BunkerCondition after, int survivors, int foodRequired, int waterRequired,
            int foodDeficit, int waterDeficit, int damagePerSurvivor)
        {
            After = after;
            Survivors = survivors;
            FoodRequired = foodRequired;
            WaterRequired = waterRequired;
            FoodDeficit = foodDeficit;
            WaterDeficit = waterDeficit;
            DamagePerSurvivor = damagePerSurvivor;
        }
    }

    public enum BunkerSupplyAction
    {
        None,
        OpenFoodReserve,
        OpenWaterReserve,
        Rest
    }

    public sealed class BunkerConditionModel
    {
        private readonly BunkerEconomyConfig config;
        public BunkerCondition Current { get; private set; }

        public BunkerConditionModel(BunkerEconomyConfig config)
        {
            this.config = config ?? throw new ArgumentNullException(nameof(config));
            Current = config.StartingCondition;
        }

        public void Reset() => Current = config.StartingCondition;

        public BunkerCondition ApplyResourceChange(int food, int water, int morale)
        {
            Current = PreviewChange(Current, food, water, morale);
            return Current;
        }

        // The caller supplies the number of living, non-exiled characters before damage.
        public BunkerConsumption PreviewConsumption(int survivors) => PreviewConsumption(Current, survivors);

        internal BunkerConsumption PreviewConsumption(BunkerCondition state, int survivors)
        {
            if (survivors < 0 || survivors > LobbyParticipantRegistry.TotalParticipants)
                throw new ArgumentOutOfRangeException(nameof(survivors));
            if (survivors == 0)
                return new BunkerConsumption(state, 0, 0, 0, 0, 0, 0);

            int foodRequired = config.FoodPerSurvivor * survivors;
            int waterRequired = config.WaterPerSurvivor * survivors;
            int foodDeficit = Math.Max(0, foodRequired - state.Food);
            int waterDeficit = Math.Max(0, waterRequired - state.Water);
            var after = PreviewChange(state, -foodRequired, -waterRequired, -(long)foodDeficit * config.MoraleLossPerMissingFood);

            int foodDamage = foodDeficit > 0 && (2L * foodDeficit >= foodRequired || after.Morale == 0)
                ? config.FoodShortageDamage : 0;
            int waterDamage = waterDeficit == 0 ? 0 : 2L * waterDeficit <= waterRequired
                ? config.MinorWaterShortageDamage : config.MajorWaterShortageDamage;
            int damage = Math.Min(config.MaxShortageDamage, foodDamage + waterDamage);

            return new BunkerConsumption(after, survivors, foodRequired, waterRequired, foodDeficit, waterDeficit, damage);
        }

        public BunkerConsumption ConsumeWeek(int survivors)
        {
            var result = PreviewConsumption(survivors);
            Current = result.After;
            return result;
        }

        // Bonuses have already been filtered to eligible public cards by the caller.
        public bool TryPreviewSupply(BunkerSupplyAction action, bool calmWeek, BunkerSupplyBonuses bonuses,
            out BunkerCondition after, out string reason)
        {
            after = Current;
            reason = "";
            if (!calmWeek)
                return Fail("Обеспечение доступно только в спокойную неделю.", out reason);

            switch (action)
            {
                case BunkerSupplyAction.None:
                    return true;
                case BunkerSupplyAction.OpenFoodReserve:
                    return TryPreviewReserve(true, (bonuses & BunkerSupplyBonuses.FoodSpecialist) != 0, out after, out reason);
                case BunkerSupplyAction.OpenWaterReserve:
                    return TryPreviewReserve(false, (bonuses & BunkerSupplyBonuses.WaterSpecialist) != 0, out after, out reason);
                case BunkerSupplyAction.Rest:
                    if (Current.Morale > config.RestMoraleThreshold || Current.Morale == config.MoraleCapacity)
                        return Fail("Мораль слишком высокая для отдыха.", out reason);

                    int gain = (bonuses & BunkerSupplyBonuses.RestSpecialist) != 0
                        ? config.RestSpecialistMoraleGain
                        : (bonuses & BunkerSupplyBonuses.RestItem) != 0 ? config.RestItemMoraleGain : config.RestMoraleGain;
                    after = PreviewChange(Current, 0, 0, gain);
                    return true;
                default:
                    return Fail("Неизвестный вариант обеспечения.", out reason);
            }
        }

        public bool TryApplySupply(BunkerSupplyAction action, bool calmWeek, BunkerSupplyBonuses bonuses, out string reason)
        {
            if (!TryPreviewSupply(action, calmWeek, bonuses, out var after, out reason))
                return false;

            Current = after;
            return true;
        }

        public bool TryPreviewFoodConsumable(string cardId, out BunkerCondition after, out string reason)
        {
            after = Current;
            if (!config.TryGetFoodConsumableAmount(cardId, out int amount))
                return Fail("У карты нет эффекта пополнения еды.", out reason);
            if (amount > config.FoodCapacity - Current.Food)
                return Fail("На складе мало места для всего запаса еды.", out reason);

            after = PreviewChange(Current, amount, 0, 0);
            reason = "";
            return true;
        }

        public bool TryApplyFoodConsumable(string cardId, out string reason)
        {
            if (!TryPreviewFoodConsumable(cardId, out var after, out reason))
                return false;

            Current = after;
            return true;
        }

        private bool TryPreviewReserve(bool food, bool specialist, out BunkerCondition after, out string reason)
        {
            after = Current;
            int reserves = food ? Current.FoodReserves : Current.WaterReserves;
            int availableSpace = food ? config.FoodCapacity - Current.Food : config.WaterCapacity - Current.Water;
            int amount = food ? config.FoodReserveAmount : config.WaterReserveAmount;
            int cost = specialist ? config.SpecialistReserveMoraleCost : config.ReserveMoraleCost;

            if (reserves == 0)
                return Fail("Закрытые резервы закончились.", out reason);
            if (availableSpace < amount)
                return Fail("На складе мало места для всего резерва.", out reason);
            if (Current.Morale < cost)
                return Fail("Недостаточно морали для открытия резерва.", out reason);

            after = new BunkerCondition(Current.Food + (food ? amount : 0), Current.Water + (food ? 0 : amount),
                Current.Morale - cost, Current.FoodReserves - (food ? 1 : 0), Current.WaterReserves - (food ? 0 : 1));
            reason = "";
            return true;
        }

        private BunkerCondition PreviewChange(BunkerCondition state, int food, int water, long morale) => new(
            Clamp((long)state.Food + food, config.FoodCapacity),
            Clamp((long)state.Water + water, config.WaterCapacity),
            Clamp(state.Morale + morale, config.MoraleCapacity),
            state.FoodReserves, state.WaterReserves);

        private static int Clamp(long value, int capacity) => (int)Math.Max(0L, Math.Min(value, capacity));

        private static bool Fail(string message, out string reason)
        {
            reason = message;
            return false;
        }
    }
}
