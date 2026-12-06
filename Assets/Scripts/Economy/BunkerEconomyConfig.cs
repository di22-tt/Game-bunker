using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace Bunker.Economy
{
    [Flags]
    public enum BunkerSupplyBonuses
    {
        None = 0,
        FoodSpecialist = 1,
        WaterSpecialist = 2,
        RestSpecialist = 4,
        RestItem = 8
    }

    [Serializable]
    public sealed class BunkerEconomyConfig
    {
        [Serializable]
        private class Consumable
        {
            public string cardId;
            public string effect;
            public int amount;
        }

        [Serializable]
        private class PhobiaPenalty
        {
            public string cardId;
            public int morale;
            public bool onlyWhenAlone;
        }

        [SerializeField] private bool weeklyConsequencesEnabled;
        [SerializeField] private int foodCapacity = -1;
        [SerializeField] private int waterCapacity = -1;
        [SerializeField] private int moraleCapacity = -1;
        [SerializeField] private int startingFood = -1;
        [SerializeField] private int startingWater = -1;
        [SerializeField] private int startingMorale = -1;
        [SerializeField] private int startingFoodReserves = -1;
        [SerializeField] private int startingWaterReserves = -1;
        [SerializeField] private int foodPerSurvivor = -1;
        [SerializeField] private int waterPerSurvivor = -1;
        [SerializeField] private int moraleLossPerMissingFood = -1;
        [SerializeField] private int foodShortageDamage = -1;
        [SerializeField] private int minorWaterShortageDamage = -1;
        [SerializeField] private int majorWaterShortageDamage = -1;
        [SerializeField] private int maxShortageDamage = -1;
        [SerializeField] private int foodReserveAmount = -1;
        [SerializeField] private int waterReserveAmount = -1;
        [SerializeField] private int reserveMoraleCost = -1;
        [SerializeField] private int specialistReserveMoraleCost = -1;
        [SerializeField] private int restMoraleThreshold = -1;
        [SerializeField] private int restMoraleGain = -1;
        [SerializeField] private int restItemMoraleGain = -1;
        [SerializeField] private int restSpecialistMoraleGain = -1;
        [SerializeField] private int supplyVoteSeconds = -1;
        [SerializeField] private int eventFailureMoraleLoss = -1;
        [SerializeField] private int firstDeathMoraleLoss = -1;
        [SerializeField] private string[] foodSpecialistCardIds;
        [SerializeField] private string[] waterSpecialistCardIds;
        [SerializeField] private string[] restSpecialistCardIds;
        [SerializeField] private string[] restItemCardIds;
        [SerializeField] private Consumable[] consumables;
        [SerializeField] private bool phobiaPenaltiesEnabled;
        [SerializeField] private PhobiaPenalty[] phobiaPenalties;

        private readonly Dictionary<string, BunkerSupplyBonuses> supplyBonuses = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> foodConsumables = new(StringComparer.Ordinal);
        private readonly Dictionary<string, PhobiaPenalty> penalties = new(StringComparer.Ordinal);

        public bool WeeklyConsequencesEnabled => weeklyConsequencesEnabled;
        public int FoodCapacity => foodCapacity;
        public int WaterCapacity => waterCapacity;
        public int MoraleCapacity => moraleCapacity;
        public BunkerCondition StartingCondition => new(startingFood, startingWater, startingMorale,
            startingFoodReserves, startingWaterReserves);
        public int FoodPerSurvivor => foodPerSurvivor;
        public int WaterPerSurvivor => waterPerSurvivor;
        public int MoraleLossPerMissingFood => moraleLossPerMissingFood;
        public int FoodShortageDamage => foodShortageDamage;
        public int MinorWaterShortageDamage => minorWaterShortageDamage;
        public int MajorWaterShortageDamage => majorWaterShortageDamage;
        public int MaxShortageDamage => maxShortageDamage;
        public int FoodReserveAmount => foodReserveAmount;
        public int WaterReserveAmount => waterReserveAmount;
        public int ReserveMoraleCost => reserveMoraleCost;
        public int SpecialistReserveMoraleCost => specialistReserveMoraleCost;
        public int RestMoraleThreshold => restMoraleThreshold;
        public int RestMoraleGain => restMoraleGain;
        public int RestItemMoraleGain => restItemMoraleGain;
        public int RestSpecialistMoraleGain => restSpecialistMoraleGain;
        public int SupplyVoteSeconds => supplyVoteSeconds;
        public int EventFailureMoraleLoss => eventFailureMoraleLoss;
        public int FirstDeathMoraleLoss => firstDeathMoraleLoss;
        public bool PhobiaPenaltiesEnabled => phobiaPenaltiesEnabled;

        private BunkerEconomyConfig() { }

        public static BunkerEconomyConfig Load(IEnumerable<CardContentLoader.CardDefinition> cards, string path = null)
        {
            path ??= Path.Combine(Application.streamingAssetsPath, "Content", "bunker_economy.json");
            try
            {
                return Parse(File.ReadAllText(path, Encoding.UTF8), cards);
            }
            catch (Exception error) when (error is IOException || error is InvalidDataException ||
                error is UnauthorizedAccessException || error is ArgumentException)
            {
                throw new InvalidDataException($"Не удалось загрузить настройки экономики из {path}\n{error.Message}", error);
            }
        }

        public static BunkerEconomyConfig Parse(string json, IEnumerable<CardContentLoader.CardDefinition> cards)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new InvalidDataException("Настройки экономики пусты.");
            if (cards == null)
                throw new ArgumentNullException(nameof(cards));

            var config = new BunkerEconomyConfig();
            JsonUtility.FromJsonOverwrite(json, config);
            config.Validate(cards);
            return config;
        }

        public BunkerSupplyBonuses GetSupplyBonus(string publicCardId) =>
            publicCardId != null && supplyBonuses.TryGetValue(publicCardId, out var bonus) ? bonus : BunkerSupplyBonuses.None;

        public bool TryGetFoodConsumableAmount(string cardId, out int amount)
        {
            amount = 0;
            return cardId != null && foodConsumables.TryGetValue(cardId, out amount);
        }

        public int GetPhobiaMoralePenalty(string eligiblePhobiaId, int survivors)
        {
            if (!phobiaPenaltiesEnabled || survivors <= 0 || eligiblePhobiaId == null ||
                !penalties.TryGetValue(eligiblePhobiaId, out var penalty))
                return 0;

            return !penalty.onlyWhenAlone || survivors == 1 ? penalty.morale : 0;
        }

        private void Validate(IEnumerable<CardContentLoader.CardDefinition> cards)
        {
            InRange(foodCapacity, 1, int.MaxValue, nameof(foodCapacity));
            InRange(waterCapacity, 1, int.MaxValue, nameof(waterCapacity));
            InRange(moraleCapacity, 1, int.MaxValue, nameof(moraleCapacity));
            InRange(startingFood, 0, foodCapacity, nameof(startingFood));
            InRange(startingWater, 0, waterCapacity, nameof(startingWater));
            InRange(startingMorale, 0, moraleCapacity, nameof(startingMorale));
            InRange(startingFoodReserves, 0, int.MaxValue, nameof(startingFoodReserves));
            InRange(startingWaterReserves, 0, int.MaxValue, nameof(startingWaterReserves));

            const int MaxRate = int.MaxValue / LobbyParticipantRegistry.TotalParticipants;
            InRange(foodPerSurvivor, 1, Math.Min(MaxRate, foodCapacity), nameof(foodPerSurvivor));
            InRange(waterPerSurvivor, 1, Math.Min(MaxRate, waterCapacity), nameof(waterPerSurvivor));
            InRange(moraleLossPerMissingFood, 0, moraleCapacity, nameof(moraleLossPerMissingFood));
            InRange(maxShortageDamage, 0, BunkerHealthModel.MaxHp, nameof(maxShortageDamage));
            InRange(foodShortageDamage, 0, maxShortageDamage, nameof(foodShortageDamage));
            InRange(minorWaterShortageDamage, 0, maxShortageDamage, nameof(minorWaterShortageDamage));
            InRange(majorWaterShortageDamage, minorWaterShortageDamage, maxShortageDamage, nameof(majorWaterShortageDamage));

            InRange(foodReserveAmount, 1, foodCapacity, nameof(foodReserveAmount));
            InRange(waterReserveAmount, 1, waterCapacity, nameof(waterReserveAmount));
            InRange(reserveMoraleCost, 0, moraleCapacity, nameof(reserveMoraleCost));
            InRange(specialistReserveMoraleCost, 0, reserveMoraleCost, nameof(specialistReserveMoraleCost));
            InRange(restMoraleThreshold, 0, moraleCapacity, nameof(restMoraleThreshold));
            InRange(restMoraleGain, 1, moraleCapacity, nameof(restMoraleGain));
            InRange(restItemMoraleGain, restMoraleGain, moraleCapacity, nameof(restItemMoraleGain));
            InRange(restSpecialistMoraleGain, restItemMoraleGain, moraleCapacity, nameof(restSpecialistMoraleGain));
            InRange(supplyVoteSeconds, 1, int.MaxValue, nameof(supplyVoteSeconds));
            InRange(eventFailureMoraleLoss, 0, moraleCapacity, nameof(eventFailureMoraleLoss));
            InRange(firstDeathMoraleLoss, 0, moraleCapacity, nameof(firstDeathMoraleLoss));

            var catalog = new Dictionary<string, CardContentLoader.CardDefinition>(StringComparer.Ordinal);
            foreach (var card in cards)
            {
                if (card == null || string.IsNullOrWhiteSpace(card.id) || !catalog.TryAdd(card.id, card))
                    throw new InvalidDataException("Для настроек экономики нужен проверенный каталог карт с уникальными ID.");
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            AddBonuses(foodSpecialistCardIds, BunkerSupplyBonuses.FoodSpecialist, nameof(foodSpecialistCardIds));
            AddBonuses(waterSpecialistCardIds, BunkerSupplyBonuses.WaterSpecialist, nameof(waterSpecialistCardIds));
            AddBonuses(restSpecialistCardIds, BunkerSupplyBonuses.RestSpecialist, nameof(restSpecialistCardIds));
            AddBonuses(restItemCardIds, BunkerSupplyBonuses.RestItem, nameof(restItemCardIds), true);

            foreach (var item in RequiredArray(consumables, nameof(consumables)))
            {
                var card = RequireCard(item?.cardId, nameof(consumables));
                if (card.type != "baggage" || card.effect != CardContentLoader.EffectNone || item.effect != "restoreFood")
                    throw new InvalidDataException($"Некорректный расходник экономики {card.id}.");
                InRange(item.amount, 1, foodCapacity, $"{card.id}.amount");
                foodConsumables.Add(card.id, item.amount);
            }

            foreach (var penalty in RequiredArray(phobiaPenalties, nameof(phobiaPenalties)))
            {
                var card = RequireCard(penalty?.cardId, nameof(phobiaPenalties));
                if (card.type != "phobia")
                    throw new InvalidDataException($"Штраф морали задан для карты {card.id} другой категории.");
                InRange(penalty.morale, 1, moraleCapacity, $"{card.id}.morale");
                penalties.Add(card.id, penalty);
            }

            void AddBonuses(string[] ids, BunkerSupplyBonuses bonus, string field, bool baggage = false)
            {
                foreach (string id in RequiredArray(ids, field))
                {
                    var card = RequireCard(id, field);
                    bool valid = baggage
                        ? card.type == "baggage" && card.effect == CardContentLoader.EffectNone
                        : card.type == "profession" || card.type == "fact" || card.type == "hobby";
                    if (!valid)
                        throw new InvalidDataException($"{field}: карта {id} относится к другой категории.");
                    supplyBonuses.Add(id, bonus);
                }
            }

            CardContentLoader.CardDefinition RequireCard(string id, string field)
            {
                if (string.IsNullOrWhiteSpace(id) || !catalog.TryGetValue(id, out var card))
                    throw new InvalidDataException($"{field}: неизвестный или пустой ID карты '{id}'.");
                if (!seen.Add(id))
                    throw new InvalidDataException($"{field}: повторяется ID карты '{id}'.");
                return card;
            }
        }

        private static T[] RequiredArray<T>(T[] values, string name) =>
            values ?? throw new InvalidDataException($"В настройках экономики нужен массив {name}.");

        private static void InRange(int value, int min, int max, string field)
        {
            if (value < min || value > max)
                throw new InvalidDataException($"{field}: ожидалось значение от {min} до {max}, получено {value}.");
        }
    }
}
