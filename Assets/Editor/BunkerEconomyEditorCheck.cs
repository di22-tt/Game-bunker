using System;
using System.IO;
using System.Text.RegularExpressions;
using Bunker.Economy;
using UnityEditor;
using UnityEngine;

public static class BunkerEconomyEditorCheck
{
    [MenuItem("Bunker/Проверить модель экономики")]
    public static void Run()
    {
        var source = new GameObject("Проверка каталога экономики");
        try
        {
            var loader = source.AddComponent<CardContentLoader>();
            Require(loader.TryLoad(), "Загрузка каталога карт");
            var cards = loader.GetCardsSnapshot();
            var config = BunkerEconomyConfig.Load(cards);
            CheckConfiguration(config, cards);
            CheckConsumption(config);
            CheckSupply(config);
            CheckConsumables(config);
            CheckEightWeeks(config);
            Debug.Log("ECON-01 PASS: конфигурация, формулы, границы и расход за 8 недель.");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(source);
        }
    }

    private static void CheckConfiguration(BunkerEconomyConfig config, CardContentLoader.CardDefinition[] cards)
    {
        var start = config.StartingCondition;
        Require(start.Food == 36 && start.Water == 40 && start.Morale == 70 &&
            start.FoodReserves == 2 && start.WaterReserves == 2, "Стартовый снимок");
        Require(config.SupplyVoteSeconds == 20 && config.EventFailureMoraleLoss == 8 &&
            config.FirstDeathMoraleLoss == 8, "Настройки продолжительности и штрафов");
        Require(config.GetSupplyBonus("profession_test_05") == BunkerSupplyBonuses.FoodSpecialist &&
            config.GetSupplyBonus("profession_ground_01") == BunkerSupplyBonuses.WaterSpecialist &&
            config.GetSupplyBonus("hobby_ground_03") == BunkerSupplyBonuses.RestSpecialist &&
            config.GetSupplyBonus("baggage_meme_06") == BunkerSupplyBonuses.RestItem &&
            config.GetSupplyBonus("profession_test_01") == BunkerSupplyBonuses.None, "Явные эффекты по ID");
        Require(!config.PhobiaPenaltiesEnabled && config.GetPhobiaMoralePenalty("phobia_test_03", 8) == 0,
            "Предлагаемые штрафы выключены в конфигурации");

        string path = Path.Combine(Application.streamingAssetsPath, "Content", "bunker_economy.json");
        string json = File.ReadAllText(path);
        var withPhobias = BunkerEconomyConfig.Parse(JsonField(json, "phobiaPenaltiesEnabled", "true"), cards);
        Require(withPhobias.GetPhobiaMoralePenalty("phobia_test_03", 8) == 2 &&
            withPhobias.GetPhobiaMoralePenalty("phobia_ground_04", 2) == 0 &&
            withPhobias.GetPhobiaMoralePenalty("phobia_ground_04", 1) == 2 &&
            withPhobias.GetPhobiaMoralePenalty("phobia_ground_05", 0) == 0, "Условия предложенных фобий");
        Require(At(withPhobias, 10, 10, 1).ApplyResourceChange(0, 0,
            -withPhobias.GetPhobiaMoralePenalty("phobia_test_03", 1)).Morale == 0, "Штраф за фобию ограничен нулём");

        ExpectInvalid(() => BunkerEconomyConfig.Load(cards, path + ".missing"), "отсутствующий файл");
        ExpectInvalid(() => BunkerEconomyConfig.Parse("{}", cards), "отсутствующие настройки");
        ExpectInvalid(() => BunkerEconomyConfig.Parse(JsonField(json, "startingFood", "65"), cards), "запас за пределами склада");
        ExpectInvalid(() => BunkerEconomyConfig.Parse(json.Replace("hobby_ground_02", "missing_economy_card"), cards), "неизвестный ID");
        ExpectInvalid(() => BunkerEconomyConfig.Parse(json.Replace("hobby_ground_02", "hobby_test_04"), cards), "повтор ID");
        ExpectInvalid(() => BunkerEconomyConfig.Parse(json.Replace("hobby_ground_02", "age_test_01"), cards), "неверная категория");
        ExpectInvalid(() => BunkerEconomyConfig.Parse(json.Replace("baggage_ground_04", "baggage_heal_01"), cards), "хилка в настройках еды");
        ExpectInvalid(() => BunkerEconomyConfig.Parse(json.Replace("restoreFood", "unknownEffect"), cards), "неизвестный эффект расходника");
    }

    private static void CheckConsumption(BunkerEconomyConfig config)
    {
        var model = At(config, 3, 2, 14);
        var forecast = model.PreviewConsumption(6);
        Require(forecast.FoodDeficit == 3 && forecast.WaterDeficit == 4 && forecast.After.Food == 0 &&
            forecast.After.Water == 0 && forecast.After.Morale == 5 && forecast.DamagePerSurvivor == 2,
            "Контрольный пример дефицита на шестерых");
        Require(model.Current.Food == 3 && model.Current.Water == 2 && model.Current.Morale == 14, "Прогноз сохраняет состояние");
        var result = model.ConsumeWeek(6);
        Require(result.After.Equals(forecast.After) && model.Current.Equals(forecast.After) &&
            result.FoodRequired == 6 && result.WaterRequired == 6, "Расход применяет точный результат прогноза");
        Require(model.ConsumeWeek(0).After.Equals(model.Current) && model.Current.Equals(forecast.After), "При нуле выживших расход отсутствует");

        Require(At(config, 6, 6, 70).ConsumeWeek(6).DamagePerSurvivor == 0, "Полное снабжение");
        Require(At(config, 4, 6, 70).ConsumeWeek(6).DamagePerSurvivor == 0, "Нехватка еды меньше половины");
        Require(At(config, 3, 6, 70).ConsumeWeek(6).DamagePerSurvivor == 1, "Нехватка ровно половины еды");
        Require(At(config, 5, 6, 3).ConsumeWeek(6).DamagePerSurvivor == 1, "Еда наносит урон при нулевой морали после штрафа");
        Require(At(config, 6, 3, 70).ConsumeWeek(6).DamagePerSurvivor == 1, "Нехватка ровно половины воды");
        Require(At(config, 6, 2, 70).ConsumeWeek(6).DamagePerSurvivor == 2, "Нехватка воды больше половины");
        Require(At(config, 0, 0, 1).ConsumeWeek(1).DamagePerSurvivor == 2, "Ограничение суммарного урона");
        Require(At(config, 1, 1, 1).ConsumeWeek(1).DamagePerSurvivor == 0, "Полное снабжение одного человека");

        var max = model.ApplyResourceChange(int.MaxValue, int.MaxValue, int.MaxValue);
        Require(max.Food == 64 && max.Water == 64 && max.Morale == 100, "Ограничение верхних границ");
        var zero = model.ApplyResourceChange(int.MinValue, int.MinValue, int.MinValue);
        Require(zero.Food == 0 && zero.Water == 0 && zero.Morale == 0 &&
            zero.FoodReserves == 2 && zero.WaterReserves == 2, "Ограничение нижних границ и независимость резервов");
        model.Reset();
        Require(model.Current.Equals(config.StartingCondition), "Сброс состояния новой партии");
    }

    private static void CheckSupply(BunkerEconomyConfig config)
    {
        const BunkerSupplyBonuses none = BunkerSupplyBonuses.None;
        const BunkerSupplyAction food = BunkerSupplyAction.OpenFoodReserve;
        const BunkerSupplyAction water = BunkerSupplyAction.OpenWaterReserve;
        const BunkerSupplyAction rest = BunkerSupplyAction.Rest;
        var model = At(config, 56, 56, 12);
        Require(!model.TryApplySupply(food, false, none, out _), "Резерв заблокирован в неделю события даже при дефиците");
        Require(!At(config, 0, 0, 70).TryApplySupply(water, false, none, out _), "Дефицит не открывает обеспечение");
        Require(model.TryPreviewSupply(food, true, none, out var forecast, out _) && forecast.Food == 64 &&
            forecast.Morale == 0 && forecast.FoodReserves == 1 && model.Current.Food == 56, "Прогноз открытия полного резерва еды");
        Require(model.TryApplySupply(food, true, none, out _) && model.Current.Equals(forecast), "Эффект резерва совпадает с прогнозом");
        Require(!At(config, 57, 57, 12).TryApplySupply(food, true, none, out _) &&
            !At(config, 57, 57, 12).TryApplySupply(water, true, none, out _), "Резерв не открывается частично");
        Require(!At(config, 56, 56, 11).TryApplySupply(food, true, none, out _), "Стоимость обычного резерва");
        Require(!At(config, 56, 56, 5).TryApplySupply(water, true, BunkerSupplyBonuses.WaterSpecialist, out _), "Граница скидки на воду");
        var discount = At(config, 56, 56, 6);
        var bonus = config.GetSupplyBonus("profession_ground_01") | config.GetSupplyBonus("fact_test_01");
        Require(discount.TryApplySupply(water, true, bonus, out _) && discount.Current.Water == 64 &&
            discount.Current.Morale == 0 && discount.Current.FoodReserves == 2 && discount.Current.WaterReserves == 1,
            "Два специалиста дают одну скидку");
        Require(!At(config, 36, 40, 71).TryApplySupply(rest, true, none, out _), "Отдых при морали выше 70");
        Require(At(config, 36, 40, 70).TryPreviewSupply(rest, true, none, out var plain, out _) &&
            plain.Morale == 82, "Обычный отдых");
        var resting = At(config, 36, 40, 70);
        Require(resting.TryPreviewSupply(rest, true, BunkerSupplyBonuses.RestItem, out var item, out _) &&
            item.Morale == 85, "Отдых с предметом");
        Require(resting.TryApplySupply(rest, true, BunkerSupplyBonuses.RestItem | BunkerSupplyBonuses.RestSpecialist, out _) &&
            resting.Current.Morale == 88, "Отдых выбирает максимальный эффект");
        Require(resting.TryApplySupply(BunkerSupplyAction.None, true, none, out _) && resting.Current.Morale == 88, "Бездействие");
    }

    private static void CheckConsumables(BunkerEconomyConfig config)
    {
        const string canned = "baggage_ground_04";
        var model = At(config, 56, 40, 70);
        Require(model.TryApplyFoodConsumable(canned, out _) && model.Current.Food == 60, "Первый запас консервов");
        Require(model.TryPreviewFoodConsumable(canned, out var preview, out _) && preview.Food == 64 &&
            model.Current.Food == 60, "На 60 хватает места для второго запаса");
        Require(model.TryApplyFoodConsumable(canned, out _) && model.Current.Equals(preview), "Второй запас консервов");
        Require(!model.TryApplyFoodConsumable(canned, out _) && model.Current.Equals(preview), "Полный склад сохраняет состояние");
        Require(!At(config, 61, 40, 70).TryApplyFoodConsumable(canned, out _), "На 61 нельзя тратить консервы частично");
        Require(!model.TryApplyFoodConsumable("baggage_heal_01", out _), "Хилка не даёт еду");
    }

    private static void CheckEightWeeks(BunkerEconomyConfig config)
    {
        int[] survivors = { 8, 8, 7, 7, 6, 6, 5, 5 };
        var model = new BunkerConditionModel(config);
        int totalFood = 0;
        int totalWater = 0;
        for (int week = 0; week < survivors.Length; week++)
        {
            if (week < 4)
            {
                var action = week % 2 == 0 ? BunkerSupplyAction.OpenFoodReserve : BunkerSupplyAction.OpenWaterReserve;
                Require(model.TryApplySupply(action, true, BunkerSupplyBonuses.None, out _), "Открытие резерва за восемь недель");
            }

            var result = model.ConsumeWeek(survivors[week]);
            totalFood += result.FoodRequired;
            totalWater += result.WaterRequired;
            Require(result.FoodDeficit == 0 && result.WaterDeficit == 0, "Сценарий полного снабжения");
        }

        Require(totalFood == 52 && totalWater == 52 && model.Current.Food == 0 && model.Current.Water == 4 &&
            model.Current.FoodReserves == 0 && model.Current.WaterReserves == 0, "Общий расход и остаток за восемь недель");
        Require(!model.TryApplySupply(BunkerSupplyAction.OpenFoodReserve, true, BunkerSupplyBonuses.None, out _) &&
            !model.TryApplySupply(BunkerSupplyAction.OpenWaterReserve, true, BunkerSupplyBonuses.None, out _), "Исчерпанные резервы");
    }

    private static BunkerConditionModel At(BunkerEconomyConfig config, int food, int water, int morale)
    {
        var model = new BunkerConditionModel(config);
        model.ApplyResourceChange(food - model.Current.Food, water - model.Current.Water, morale - model.Current.Morale);
        return model;
    }

    private static string JsonField(string json, string field, string value) =>
        Regex.Replace(json, $"(\"{field}\"\\s*:\\s*)[^,\\r\\n]+", match => match.Groups[1].Value + value);

    private static void ExpectInvalid(Action action, string message)
    {
        try
        {
            action();
        }
        catch (InvalidDataException)
        {
            return;
        }
        throw new InvalidOperationException("Приняты неверные настройки: " + message);
    }

    private static void Require(bool expected, string message)
    {
        if (!expected)
            throw new InvalidOperationException("ECON-01: " + message);
    }
}
