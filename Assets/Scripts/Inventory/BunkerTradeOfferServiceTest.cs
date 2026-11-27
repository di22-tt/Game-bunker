// R1-04C r1
using System;
using System.Collections.Generic;
using UnityEngine;

public class BunkerTradeOfferServiceTest : MonoBehaviour
{
    private sealed class Fixture
    {
        public double Now;
        public readonly HashSet<int> Eligible = new() { 1, 2, 3 };
        public readonly BunkerInventoryModel Model = new();
        public readonly BunkerTradeOfferService Service;

        public Fixture()
        {
            for (int i = 1; i <= 3; i++)
                Model.AddStartingInventory(i, new BunkerInventoryItem(
                    "item_" + i, "definition_" + i, "test_" + i,
                    i, false, new[] { "test" }));
            Model.CompleteInitialization();
            Service = new BunkerTradeOfferService(Model,
                () => Now, id => Eligible.Contains(id));
            Require(Service.TryBeginTurn(1, out _), "Не открыт тестовый ход.");
        }
    }

    [ContextMenu("Run Trade Offers Test")]
    public void RunTradeOffersTest()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("Проверку запускайте вне Play Mode.", this);
            return;
        }
        try
        {
            TestPendingDoesNotChangeInventory();
            TestOnlyReceiverCanAccept();
            TestAcceptOnlyOnce();
            TestDeclineDoesNotSpend();
            TestCancelInvalidatesOldId();
            TestDeadline();
            TestDisconnect();
            TestSwap();
            TestSpentReceiver();
            TestOnlyTurnOwner();
            Debug.Log("Предложения сделок: 10 проверок пройдены. " +
                "Это автономная проверка, не сетевой тест.", this);
        }
        catch (Exception exception)
        {
            Debug.LogError("Проверка предложений не пройдена:\n" +
                exception.Message, this);
        }
    }

    private static BunkerTradeOffer Gift(Fixture f)
    {
        Require(f.Service.TryCreateGift(1, 2, 0, out var offer, out var reason), reason);
        return offer;
    }

    private static void TestPendingDoesNotChangeInventory()
    {
        var f = new Fixture(); Gift(f);
        f.Model.TryGetItem(1, 0, out var item);
        Require(item != null && !item.IsPublic, "Предложение изменило предмет.");
        Require(!f.Model.HasSpentAction(1), "Предложение потратило действие.");
    }

    private static void TestOnlyReceiverCanAccept()
    {
        var f = new Fixture(); var offer = Gift(f);
        Require(!f.Service.TryAccept(3, offer.OfferId, out _), "Посторонний подтвердил сделку.");
        Require(f.Service.TryAccept(2, offer.OfferId, out _), "Получатель не смог подтвердить.");
    }

    private static void TestAcceptOnlyOnce()
    {
        var f = new Fixture(); var offer = Gift(f);
        Require(f.Service.TryAccept(2, offer.OfferId, out _), "Первое подтверждение не принято.");
        Require(!f.Service.TryAccept(2, offer.OfferId, out _), "Повторное подтверждение принято.");
        Require(f.Model.GetOccupiedSlotCount(2) == 2, "Неверное число предметов.");
        Require(!f.Model.HasSpentAction(2), "Подарок потратил действие получателя.");
    }

    private static void TestDeclineDoesNotSpend()
    {
        var f = new Fixture(); var offer = Gift(f);
        Require(f.Service.TryDecline(2, offer.OfferId, out _), "Отказ не принят.");
        Require(!f.Model.HasSpentAction(1) && f.Service.IsTurnOpen, "Отказ завершил ход.");
        Require(!f.Service.TryAccept(2, offer.OfferId, out _), "Отклонённое предложение исполнено.");
    }

    private static void TestCancelInvalidatesOldId()
    {
        var f = new Fixture(); var first = Gift(f);
        Require(f.Service.TryCancel(1, first.OfferId, out _), "Отмена не выполнена.");
        var second = Gift(f);
        Require(first.OfferId != second.OfferId, "Идентификатор использован повторно.");
        Require(!f.Service.TryAccept(2, first.OfferId, out _), "Принят старый ответ.");
        Require(f.Service.TryAccept(2, second.OfferId, out _), "Новое предложение не принято.");
    }

    private static void TestDeadline()
    {
        var f = new Fixture(); var offer = Gift(f); f.Now = 25;
        Require(!f.Service.TryAccept(2, offer.OfferId, out _), "Принят просроченный ответ.");
        Require(f.Model.HasSpentAction(1), "Тайм-аут не зафиксировал пропуск.");
        Require(f.Model.GetOccupiedSlotCount(1) == 1, "Тайм-аут переместил предмет.");
    }

    private static void TestDisconnect()
    {
        var f = new Fixture(); var offer = Gift(f);
        f.Eligible.Remove(2); f.Service.Tick();
        Require(f.Service.PendingOffer == null, "Предложение отключённому не отменено.");
        Require(!f.Service.TryAccept(2, offer.OfferId, out _), "Отключённый принял предложение.");
        Require(!f.Model.HasSpentAction(1), "Отключение получателя потратило действие отправителя.");
    }

    private static void TestSwap()
    {
        var f = new Fixture();
        Require(f.Service.TryCreateSwap(1, 2, 0, 0, out var offer, out var reason), reason);
        Require(f.Service.TryAccept(2, offer.OfferId, out reason), reason);
        f.Model.TryGetItem(1, 0, out var first);
        f.Model.TryGetItem(2, 0, out var second);
        Require(first.InstanceId == "item_2" && second.InstanceId == "item_1", "Обмен неверен.");
        Require(first.IsPublic && second.IsPublic, "Обмен не раскрыл предметы.");
        Require(f.Model.HasSpentAction(1) && f.Model.HasSpentAction(2), "Не потрачены оба действия.");
    }

    private static void TestSpentReceiver()
    {
        var f = new Fixture();
        f.Model.TrySpendAction(2, out _);
        Require(!f.Service.TryCreateSwap(1, 2, 0, 0, out _, out _), "Обмен после действия разрешён.");
        var gift = Gift(f);
        Require(f.Service.TryAccept(2, gift.OfferId, out _), "Получение подарка ошибочно заблокировано.");
    }

    private static void TestOnlyTurnOwner()
    {
        var f = new Fixture();
        Require(!f.Service.TryCreateGift(3, 2, 0, out _, out _), "Сделка создана вне своего хода.");
        Gift(f);
        Require(!f.Service.TryCreateGift(1, 3, 0, out _, out _), "Создано второе параллельное предложение.");
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
