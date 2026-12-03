// DEAL-05 r1 — порядок: профессия, возраст, здоровье, хобби, фобия, факт, багаж, багаж
using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;


public sealed class GeneratedCardHand
{
    public int TestSlot { get; }
    public CardContentLoader.CardDefinition[] Cards { get; }
    public int InitialHp { get; }
    public BunkerInventoryItem[] StartingItems { get; }


    public GeneratedCardHand(int testSlot, CardContentLoader.CardDefinition[] cards,
        int initialHp, BunkerInventoryItem[] startingItems)
    {
        if (testSlot < 1) throw new ArgumentOutOfRangeException(nameof(testSlot));
        if (cards == null || cards.Length != CardDealGenerator.CardsPerHand)
            throw new ArgumentException("Нужны восемь карт.", nameof(cards));
        if (initialHp < 6 || initialHp > BunkerHealthModel.MaxHp)
            throw new ArgumentOutOfRangeException(nameof(initialHp));
        if (startingItems == null || startingItems.Length != BunkerInventoryModel.SlotCount ||
            startingItems[0] == null || startingItems[1] == null)
            throw new ArgumentException("Нужны два стартовых предмета.", nameof(startingItems));
        TestSlot = testSlot;
        Cards = cards;
        InitialHp = initialHp;
        StartingItems = startingItems;
    }
}


public static class CardDealGenerator
{
    public const int CardsPerHand = 8;


    public static readonly IReadOnlyList<string> Categories = Array.AsReadOnly(new[]
    {
        "profession", "age", "health", "hobby", "phobia", "fact", "baggage"
    });


    public static readonly IReadOnlyList<string> CharacteristicCategories = Array.AsReadOnly(new[]
    {
        "profession", "age", "health", "hobby", "phobia", "fact"
    });


    public static readonly IReadOnlyList<string> HandSlotTypes = Array.AsReadOnly(new[]
    {
        "profession", "age", "health", "hobby", "phobia", "fact", "baggage", "baggage"
    });


    public static GeneratedCardHand[] Generate(
        CardContentLoader.CardDefinition[] source, int participantCount, int seed)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        if (participantCount < 1) throw new ArgumentOutOfRangeException(nameof(participantCount));


        var pools = new Dictionary<string, List<CardContentLoader.CardDefinition>>(StringComparer.Ordinal);
        foreach (string category in Categories)
            pools.Add(category, new List<CardContentLoader.CardDefinition>());


        var ids = new HashSet<string>(StringComparer.Ordinal);
        var ordinaryItems = new List<CardContentLoader.CardDefinition>();
        var healingItems = new List<CardContentLoader.CardDefinition>();


        foreach (CardContentLoader.CardDefinition card in source)
        {
            if (card == null || string.IsNullOrWhiteSpace(card.id) ||
                !ids.Add(card.id) || card.type == null || !pools.ContainsKey(card.type))
                throw new InvalidOperationException("Раздача отменена: некорректное или повторное определение карты.");
            if (card.visibility != "hidden")
                throw new InvalidOperationException("Раздача отменена: все карты должны начинать скрытыми.");
            if (card.tier < 1 || card.tier > 3 || string.IsNullOrWhiteSpace(card.title) ||
                string.IsNullOrWhiteSpace(card.text) || card.associations == null || card.associations.Length == 0)
                throw new InvalidOperationException("Раздача отменена: неполные данные карты " + card.id);
            if (card.type == "age" && card.age_years <= 0)
                throw new InvalidOperationException("Раздача отменена: отсутствует положительный age_years у " + card.id);
            if (card.type != "age" && card.age_years != 0)
                throw new InvalidOperationException("Раздача отменена: возраст указан у другой категории " + card.id);


            pools[card.type].Add(card);
            if (card.type == "health" &&
                card.initial_hp_mode != CardContentLoader.HpModeFull &&
                card.initial_hp_mode != CardContentLoader.HpModeRandom)
                throw new InvalidOperationException("Не задан режим начального HP: " + card.id);


            if (card.type != "baggage") continue;
            if (card.effect == CardContentLoader.EffectNone) ordinaryItems.Add(card);
            else if (card.effect == CardContentLoader.EffectHeal) healingItems.Add(card);
            else throw new InvalidOperationException("Неизвестный эффект предмета: " + card.id);
        }


        foreach (string category in CharacteristicCategories)
            if (pools[category].Count < participantCount)
                throw new InvalidOperationException(
                    $"Раздача отменена: для '{category}' нужно минимум {participantCount} карт, есть {pools[category].Count}.");
        if (ordinaryItems.Count == 0 || healingItems.Count == 0)
            throw new InvalidOperationException("Нужны обычные и лечебные предметы.");


        var random = new System.Random(seed);
        foreach (string category in CharacteristicCategories)
            Shuffle(pools[category], random);


        var result = new GeneratedCardHand[participantCount];
        for (int participant = 0; participant < participantCount; participant++)
        {
            var hand = new CardContentLoader.CardDefinition[CardsPerHand];
            int initialHp = 0;


            for (int slot = 0; slot < CharacteristicCategories.Count; slot++)
            {
                string category = CharacteristicCategories[slot];
                var card = Clone(pools[category][participant]);
                hand[slot] = card;


                if (card.type == "health")
                {
                    initialHp = card.initial_hp_mode == CardContentLoader.HpModeFull
                        ? BunkerHealthModel.MaxHp
                        : random.Next(6, BunkerHealthModel.MaxHp + 1);
                }
            }


            bool receivesHealingItem = random.Next(2) == 0;
            var firstDefinition = ordinaryItems[random.Next(ordinaryItems.Count)];
            CardContentLoader.CardDefinition secondDefinition;


            if (receivesHealingItem)
            {
                secondDefinition = healingItems[random.Next(healingItems.Count)];
            }
            else
            {
                secondDefinition = PickDifferentOrdinaryItem(
                    ordinaryItems, firstDefinition, random);
            }


            if (random.Next(2) == 1)
            {
                var temporary = firstDefinition;
                firstDefinition = secondDefinition;
                secondDefinition = temporary;
            }


            var firstItemCard = Clone(firstDefinition);
            var secondItemCard = Clone(secondDefinition);
            hand[CharacteristicCategories.Count] = firstItemCard;
            hand[CharacteristicCategories.Count + 1] = secondItemCard;


            var startingItems = new BunkerInventoryItem[BunkerInventoryModel.SlotCount];
            startingItems[0] = CreateItem(firstItemCard, seed, participant + 1, 0);
            startingItems[1] = CreateItem(secondItemCard, seed, participant + 1, 1);
            result[participant] = new GeneratedCardHand(participant + 1, hand, initialHp, startingItems);
        }


        return result;
    }


    private static CardContentLoader.CardDefinition PickDifferentOrdinaryItem(
        List<CardContentLoader.CardDefinition> ordinaryItems,
        CardContentLoader.CardDefinition excluded,
        System.Random random)
    {
        if (ordinaryItems.Count <= 1)
            return ordinaryItems[random.Next(ordinaryItems.Count)];


        CardContentLoader.CardDefinition selected;


        do
        {
            selected = ordinaryItems[random.Next(ordinaryItems.Count)];
        }
        while (selected.id == excluded.id);


        return selected;
    }


    private static BunkerInventoryItem CreateItem(CardContentLoader.CardDefinition definition,
        int seed, int handNumber, int slot)
    {
        string instanceId = $"starting_{seed}_{handNumber}_{slot}";
        return new BunkerInventoryItem(instanceId, definition.id, definition.title, definition.tier,
            false, definition.associations, definition.effect == CardContentLoader.EffectHeal);
    }


    private static CardContentLoader.CardDefinition Clone(CardContentLoader.CardDefinition source)
    {
        return new CardContentLoader.CardDefinition
        {
            id = source.id,
            title = source.title,
            type = source.type,
            visibility = "hidden",
            tier = source.tier,
            associations = (string[])source.associations.Clone(),
            text = source.text,
            initial_hp_mode = source.initial_hp_mode,
            effect = source.effect,
            age_years = source.age_years
        };
    }


    private static void Shuffle(List<CardContentLoader.CardDefinition> pool, System.Random random)
    {
        for (int i = pool.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            var temporary = pool[i];
            pool[i] = pool[j];
            pool[j] = temporary;
        }
    }
}


public class CardDealTest : MonoBehaviour
{
    [SerializeField] private CardContentLoader contentLoader;
    [SerializeField] private int testSeed = 12345;
    private const int TestParticipants = LobbyParticipantRegistry.TotalParticipants;


    [ContextMenu("Test Deal For Six")]
    public void TestDealForSix()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("Этот автономный тест запускайте вне Play. Он не раздаёт карты реальным участникам.", this);
            return;
        }
        if (contentLoader == null)
        {
            Debug.LogError("В CardDealTest не назначено поле Content Loader.", this);
            return;
        }
        if (!contentLoader.TryLoad()) return;


        try
        {
            var source = contentLoader.GetCardsSnapshot();
            var sourceById = new Dictionary<string, CardContentLoader.CardDefinition>(StringComparer.Ordinal);
            foreach (var card in source) sourceById.Add(card.id, card);
            var hands = CardDealGenerator.Generate(source, TestParticipants, testSeed);
            var repeated = CardDealGenerator.Generate(source, TestParticipants, testSeed);
            var usedCharacteristicIds = new HashSet<string>(StringComparer.Ordinal);
            var usedInstanceIds = new HashSet<string>(StringComparer.Ordinal);
            var cardObjects = new HashSet<CardContentLoader.CardDefinition>();
            var summary = new StringBuilder();
            summary.AppendLine($"ТЕСТ РАЗДАЧИ: {TestParticipants} наборов без привязки к участникам лобби.");
            int totalHealingItems = 0;
            int checkedAges = 0;


            for (int h = 0; h < hands.Length; h++)
            {
                var hand = hands[h];
                if (hand.Cards.Length != CardDealGenerator.CardsPerHand)
                    throw new InvalidOperationException("В наборе должно быть восемь карт.");
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                CardContentLoader.CardDefinition healthCard = null;
                int itemCards = 0;


                for (int slot = 0; slot < hand.Cards.Length; slot++)
                {
                    var card = hand.Cards[slot];


                    if (card == null || card.visibility != "hidden")
                        throw new InvalidOperationException("Все восемь карт должны быть скрытыми.");
                    if (!cardObjects.Add(card))
                        throw new InvalidOperationException("Карты разных слотов используют один объект данных.");
                    if (card.type != CardDealGenerator.HandSlotTypes[slot])
                        throw new InvalidOperationException(
                            $"Слот {slot} должен содержать '{CardDealGenerator.HandSlotTypes[slot]}', " +
                            $"а содержит '{card.type}'.");


                    counts.TryGetValue(card.type, out int existingCount);
                    counts[card.type] = existingCount + 1;


                    if (card.type == "baggage")
                    {
                        itemCards++;
                    }
                    else
                    {
                        if (!usedCharacteristicIds.Add(card.id))
                            throw new InvalidOperationException("Характеристика повторилась у разных персонажей.");


                        if (card.type == "age")
                        {
                            if (card.age_years != sourceById[card.id].age_years)
                                throw new InvalidOperationException("Числовой возраст потерян при копировании " + card.id);
                            if (card.age_years <= 0)
                                throw new InvalidOperationException("В выданной карте нет числового возраста.");
                            checkedAges++;
                        }
                    }


                    if (card.type == "health")
                        healthCard = card;
                }


                foreach (string category in CardDealGenerator.CharacteristicCategories)
                    if (!counts.TryGetValue(category, out int categoryCount) || categoryCount != 1)
                        throw new InvalidOperationException("Нужна одна характеристика категории " + category);
                if (itemCards != 2 || hand.StartingItems.Length != 2)
                    throw new InvalidOperationException("Нужны два стартовых предмета.");
                if (healthCard == null || hand.InitialHp < 6 || hand.InitialHp > 10 ||
                    (healthCard.initial_hp_mode == CardContentLoader.HpModeFull && hand.InitialHp != 10))
                    throw new InvalidOperationException("Неверное начальное HP.");


                int healingCount = 0;
                for (int slot = 0; slot < hand.StartingItems.Length; slot++)
                {
                    var item = hand.StartingItems[slot];
                    var itemCard = hand.Cards[CardDealGenerator.CharacteristicCategories.Count + slot];
                    if (item == null || item.IsPublic || !usedInstanceIds.Add(item.InstanceId))
                        throw new InvalidOperationException("Неверный или повторный экземпляр предмета.");
                    if (item.DefinitionId != itemCard.id ||
                        item.IsHealing != (itemCard.effect == CardContentLoader.EffectHeal))
                        throw new InvalidOperationException("Предмет не соответствует своей карточке.");
                    if (item.IsHealing) healingCount++;
                    if (item.InstanceId != repeated[h].StartingItems[slot].InstanceId)
                        throw new InvalidOperationException("Один seed создал разные идентификаторы.");
                }


                if (healingCount > 1)
                    throw new InvalidOperationException("Нельзя выдавать две лечебные карты одному персонажу.");
                totalHealingItems += healingCount;


                if (hand.InitialHp != repeated[h].InitialHp)
                    throw new InvalidOperationException("Один seed создал разное HP.");
                for (int i = 0; i < hand.Cards.Length; i++)
                    if (hand.Cards[i].id != repeated[h].Cards[i].id ||
                        hand.Cards[i].age_years != repeated[h].Cards[i].age_years)
                        throw new InvalidOperationException("Один seed создал разную раздачу или возраст.");


                summary.AppendLine(
                    $"Набор {hand.TestSlot}: 8 скрытых карт; предметов 2; " +
                    $"HP {hand.InitialHp}/10; лечебных {healingCount}.");
            }


            if (usedCharacteristicIds.Count != TestParticipants * CardDealGenerator.CharacteristicCategories.Count ||
                usedInstanceIds.Count != TestParticipants * BunkerInventoryModel.SlotCount ||
                cardObjects.Count != TestParticipants * CardDealGenerator.CardsPerHand ||
                checkedAges != TestParticipants)
                throw new InvalidOperationException("Неверное итоговое количество характеристик, предметов, карточек или возрастов.");
            summary.AppendLine($"Проверка пройдена: {usedCharacteristicIds.Count} уникальных характеристик, " +
                $"{usedInstanceIds.Count} экземпляров предметов, всего {cardObjects.Count} карточек.");
            summary.AppendLine("Порядок руки: профессия, возраст, здоровье, хобби, фобия, факт, багаж, багаж.");
            summary.AppendLine("Лечебная карта может занимать только один из двух багажных слотов.");
            summary.AppendLine($"Лечебных предметов в этой тестовой раздаче: {totalHealingItems}. Ровно три не гарантируются.");
            summary.AppendLine("Повторная раздача с тем же seed совпала. Это тестовые данные, не секреты текущей партии.");
            Debug.Log(summary.ToString(), this);
        }
        catch (Exception exception)
        {
            Debug.LogError("Тест раздачи не пройден:\n" + exception.Message, this);
        }
    }
}