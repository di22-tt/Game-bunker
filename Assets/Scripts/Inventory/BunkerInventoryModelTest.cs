// R1-04A r1
using System;
using UnityEngine;

public class BunkerInventoryModelTest : MonoBehaviour
{
    [ContextMenu("Run Inventory Rules Test")]
    public void RunInventoryRulesTest()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning(
                "Автономную проверку запускайте вне Play Mode.",
                this);
            return;
        }

        try
        {
            TestStartingSlots();
            TestGift();
            TestFullInventory();
            TestSwap();
            TestFailedSwapIsUnchanged();
            TestSpentActionBlocksSwap();
            TestRepeatedTradeAndNextWeek();
            TestSelfTrade();

            Debug.Log(
                "Инвентарь: 8 проверок пройдены. " +
                "Это проверка правил модели, не сетевой тест.",
                this);
        }
        catch (Exception exception)
        {
            Debug.LogError(
                "Проверка инвентаря не пройдена:\n" +
                exception.Message,
                this);
        }
    }

    private static BunkerInventoryModel CreateModel()
    {
        var model = new BunkerInventoryModel();

        model.AddStartingInventory(
            1,
            CreateItem("item_a", "tools", 2));

        model.AddStartingInventory(
            2,
            CreateItem("item_b", "medkit", 1));

        model.AddStartingInventory(
            3,
            CreateItem("item_c", "filter", 3));

        model.CompleteInitialization();
        return model;
    }

    private static BunkerInventoryItem CreateItem(
        string instanceId,
        string definitionId,
        int tier)
    {
        return new BunkerInventoryItem(
            instanceId,
            definitionId,
            definitionId,
            tier,
            false,
            new[] { definitionId });
    }

    private static void TestStartingSlots()
    {
        var model = CreateModel();

        Check(model.ParticipantCount == 3,
            "Неверное число тестовых персонажей.");

        Check(model.GetOccupiedSlotCount(1) == 1,
            "На старте должен быть один предмет.");

        Check(model.TryGetItem(1, 1, out var freeSlot) &&
              freeSlot == null,
            "Второй слот должен быть свободен.");
    }

    private static void TestGift()
    {
        var model = CreateModel();

        Check(model.TryGift(1, 2, 0, out string reason),
            "Передача не выполнена: " + reason);

        Check(model.GetOccupiedSlotCount(1) == 0,
            "Предмет остался у отправителя.");

        Check(model.GetOccupiedSlotCount(2) == 2,
            "Получатель не получил предмет.");

        Check(model.TryGetItem(2, 1, out var item) &&
              item.InstanceId == "item_a" &&
              item.IsPublic,
            "Переданный предмет неверен или не раскрыт.");

        Check(model.HasSpentAction(1),
            "Действие отправителя не потрачено.");

        Check(!model.HasSpentAction(2),
            "Получение подарка потратило действие получателя.");
    }

    private static void TestFullInventory()
    {
        var model = CreateModel();

        Check(model.TryGift(1, 2, 0, out _),
            "Не удалось заполнить второй слот.");

        Check(!model.TryGift(3, 2, 0, out _),
            "Предмет помещён в полный инвентарь.");

        Check(model.GetOccupiedSlotCount(3) == 1,
            "При отказе отправитель потерял предмет.");

        Check(!model.HasSpentAction(3),
            "Неудачная сделка потратила действие.");
    }

    private static void TestSwap()
    {
        var model = CreateModel();

        Check(model.TrySwap(1, 0, 2, 0, out string reason),
            "Обмен не выполнен: " + reason);

        model.TryGetItem(1, 0, out var first);
        model.TryGetItem(2, 0, out var second);

        Check(first.InstanceId == "item_b" &&
              second.InstanceId == "item_a",
            "Предметы не поменялись владельцами.");

        Check(first.IsPublic && second.IsPublic,
            "Обменянные предметы не раскрылись.");

        Check(model.HasSpentAction(1) &&
              model.HasSpentAction(2),
            "Обмен должен расходовать оба действия.");
    }

    private static void TestFailedSwapIsUnchanged()
    {
        var model = CreateModel();

        Check(!model.TrySwap(1, 0, 2, 1, out _),
            "Удалось обменять предмет на пустой слот.");

        model.TryGetItem(1, 0, out var first);
        model.TryGetItem(2, 0, out var second);

        Check(first.InstanceId == "item_a" &&
              second.InstanceId == "item_b",
            "Неудачная сделка изменила владельцев.");

        Check(!first.IsPublic && !second.IsPublic,
            "Неудачная сделка раскрыла предметы.");

        Check(!model.HasSpentAction(1) &&
              !model.HasSpentAction(2),
            "Неудачная сделка потратила действия.");
    }

    private static void TestSpentActionBlocksSwap()
    {
        var model = CreateModel();

        Check(model.TrySpendAction(2, out _),
            "Не удалось потратить тестовое действие.");

        Check(!model.TrySwap(1, 0, 2, 0, out _),
            "Обмен разрешён после потраченного действия.");

        Check(!model.HasSpentAction(1),
            "Отменённый обмен потратил действие инициатора.");
    }

    private static void TestRepeatedTradeAndNextWeek()
    {
        var model = CreateModel();

        Check(model.TryGift(1, 2, 0, out _),
            "Первая передача не выполнена.");

        Check(!model.TryGift(2, 3, 1, out _),
            "Предмет передан повторно за одну неделю.");

        Check(!model.HasSpentAction(2),
            "Отказ повторной передачи потратил действие.");

        model.AdvanceWeek();

        Check(model.Week == 2,
            "Номер недели не увеличился.");

        Check(model.TryGift(2, 3, 1, out _),
            "На новой неделе передача осталась заблокирована.");
    }

    private static void TestSelfTrade()
    {
        var model = CreateModel();

        Check(!model.TryGift(1, 1, 0, out _),
            "Разрешена передача самому себе.");

        Check(!model.TrySwap(1, 0, 1, 0, out _),
            "Разрешён обмен с самим собой.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}