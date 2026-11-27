// R1-04C r1
using System;

public enum BunkerTradeKind
{
    Gift,
    Swap
}

public sealed class BunkerTradeOffer
{
    public long OfferId { get; }
    public BunkerTradeKind Kind { get; }
    public int SenderId { get; }
    public int ReceiverId { get; }
    public int SenderSlot { get; }
    public int ReceiverSlot { get; }
    public string SenderItemId { get; }
    public string ReceiverItemId { get; }
    public int Week { get; }
    public double Deadline { get; }

    internal BunkerTradeOffer(
        long id, BunkerTradeKind kind, int sender, int receiver,
        int senderSlot, int receiverSlot, string senderItem,
        string receiverItem, int week, double deadline)
    {
        OfferId = id;
        Kind = kind;
        SenderId = sender;
        ReceiverId = receiver;
        SenderSlot = senderSlot;
        ReceiverSlot = receiverSlot;
        SenderItemId = senderItem;
        ReceiverItemId = receiverItem;
        Week = week;
        Deadline = deadline;
    }
}

// Обычный C#-класс. В игре экземпляр создаётся только хостом.
// ParticipantId передаёт доверенный серверный контроллер,
// сопоставив отправителя RPC с реестром персонажей.
public sealed class BunkerTradeOfferService
{
    private readonly BunkerInventoryModel model;
    private readonly Func<double> clock;
    private readonly Func<int, bool> canTrade;
    private long nextOfferId = 1;
    private bool turnOpen;
    private int turnOwner;
    private int turnWeek;
    private double turnDeadline;
    private BunkerTradeOffer pending;

    public bool IsTurnOpen => turnOpen;
    public int TurnOwnerId => turnOpen ? turnOwner : -1;
    public BunkerTradeOffer PendingOffer => pending;

    public BunkerTradeOfferService(
        BunkerInventoryModel model,
        Func<double> serverClock,
        Func<int, bool> canParticipantTrade)
    {
        this.model = model ?? throw new ArgumentNullException(nameof(model));
        clock = serverClock ?? throw new ArgumentNullException(nameof(serverClock));
        canTrade = canParticipantTrade ??
            throw new ArgumentNullException(nameof(canParticipantTrade));
    }

    public bool TryBeginTurn(int participantId, out string reason)
    {
        Tick();
        if (turnOpen)
            return Fail("Предыдущий личный ход ещё не завершён.", out reason);
        if (!model.IsInitialized || !model.TryGetItem(participantId, 0, out _))
            return Fail("Инвентарь персонажа не готов.", out reason);
        if (!canTrade(participantId))
            return Fail("Персонаж сейчас не может действовать.", out reason);
        if (model.HasSpentAction(participantId))
            return Fail("Личное действие уже потрачено.", out reason);

        double now = clock();
        if (double.IsNaN(now) || double.IsInfinity(now))
            return Fail("Некорректное серверное время.", out reason);

        turnOwner = participantId;
        turnWeek = model.Week;
        turnDeadline = now + 25.0;
        turnOpen = true;
        pending = null;
        reason = "";
        return true;
    }

    public bool TryCreateGift(
        int senderId, int receiverId, int senderSlot,
        out BunkerTradeOffer offer, out string reason)
    {
        return TryCreate(senderId, receiverId, senderSlot, -1,
            BunkerTradeKind.Gift, out offer, out reason);
    }

    public bool TryCreateSwap(
        int senderId, int receiverId, int senderSlot, int receiverSlot,
        out BunkerTradeOffer offer, out string reason)
    {
        return TryCreate(senderId, receiverId, senderSlot, receiverSlot,
            BunkerTradeKind.Swap, out offer, out reason);
    }

    private bool TryCreate(
        int senderId, int receiverId, int senderSlot, int receiverSlot,
        BunkerTradeKind kind, out BunkerTradeOffer offer, out string reason)
    {
        offer = null;
        Tick();
        if (!turnOpen || turnOwner != senderId)
            return Fail("Сейчас не личный ход отправителя.", out reason);
        if (pending != null)
            return Fail("Сначала отмените текущее предложение.", out reason);
        if (senderId == receiverId)
            return Fail("Нельзя предложить сделку самому себе.", out reason);
        if (!canTrade(senderId) || !canTrade(receiverId))
            return Fail("Один из участников недоступен для сделки.", out reason);
        if (model.HasSpentAction(senderId))
            return Fail("Действие отправителя уже потрачено.", out reason);
        if (!model.TryGetItem(senderId, senderSlot, out var senderItem) ||
            senderItem == null)
            return Fail("Нет выбранного предмета отправителя.", out reason);
        if (model.WasTradedThisWeek(senderItem.InstanceId))
            return Fail("Предмет уже передавался на этой неделе.", out reason);
        if (!model.TryGetItem(receiverId, 0, out _))
            return Fail("Получатель не найден.", out reason);

        string receiverItemId = null;
        if (kind == BunkerTradeKind.Gift)
        {
            if (model.GetOccupiedSlotCount(receiverId) >= BunkerInventoryModel.SlotCount)
                return Fail("У получателя нет свободного слота.", out reason);
        }
        else
        {
            if (model.HasSpentAction(receiverId))
                return Fail("Получатель уже потратил личное действие.", out reason);
            if (!model.TryGetItem(receiverId, receiverSlot, out var receiverItem) ||
                receiverItem == null)
                return Fail("Нет выбранного встречного предмета.", out reason);
            if (model.WasTradedThisWeek(receiverItem.InstanceId))
                return Fail("Встречный предмет уже передавался на неделе.", out reason);
            receiverItemId = receiverItem.InstanceId;
        }

        pending = new BunkerTradeOffer(
            nextOfferId++, kind, senderId, receiverId,
            senderSlot, receiverSlot, senderItem.InstanceId,
            receiverItemId, model.Week, turnDeadline);
        offer = pending;
        reason = "";
        return true;
    }

    public bool TryAccept(int actorId, long offerId, out string reason)
    {
        Tick();
        BunkerTradeOffer offer = pending;
        if (!turnOpen || offer == null || offer.OfferId != offerId)
            return Fail("Предложение уже недействительно.", out reason);
        if (offer.ReceiverId != actorId)
            return Fail("Подтвердить может только получатель.", out reason);
        if (!canTrade(offer.SenderId) || !canTrade(offer.ReceiverId))
        {
            pending = null;
            return Fail("Один из участников недоступен.", out reason);
        }
        if (offer.Week != model.Week ||
            !Matches(offer.SenderId, offer.SenderSlot, offer.SenderItemId) ||
            (offer.Kind == BunkerTradeKind.Swap &&
             !Matches(offer.ReceiverId, offer.ReceiverSlot, offer.ReceiverItemId)))
        {
            pending = null;
            return Fail("Состав сделки изменился. Создайте новое предложение.", out reason);
        }

        bool completed = offer.Kind == BunkerTradeKind.Gift
            ? model.TryGift(offer.SenderId, offer.ReceiverId,
                offer.SenderSlot, out reason)
            : model.TrySwap(offer.SenderId, offer.SenderSlot,
                offer.ReceiverId, offer.ReceiverSlot, out reason);

        pending = null;
        if (completed)
            turnOpen = false;
        return completed;
    }

    public bool TryDecline(int actorId, long offerId, out string reason)
    {
        Tick();
        if (pending == null || pending.OfferId != offerId)
            return Fail("Предложение уже недействительно.", out reason);
        if (pending.ReceiverId != actorId)
            return Fail("Отказать может только получатель.", out reason);
        pending = null;
        reason = "";
        return true;
    }

    public bool TryCancel(int actorId, long offerId, out string reason)
    {
        Tick();
        if (pending == null || pending.OfferId != offerId)
            return Fail("Предложение уже недействительно.", out reason);
        if (pending.SenderId != actorId)
            return Fail("Отменить может только отправитель.", out reason);
        pending = null;
        reason = "";
        return true;
    }

    public void Tick()
    {
        if (!turnOpen) return;
        if (model.Week != turnWeek || !canTrade(turnOwner))
        {
            CloseWithoutSpending();
            return;
        }
        if (clock() >= turnDeadline)
        {
            model.TrySpendAction(turnOwner, out _);
            CloseWithoutSpending();
            return;
        }
        if (model.HasSpentAction(turnOwner))
        {
            CloseWithoutSpending();
            return;
        }
        if (pending != null && !canTrade(pending.ReceiverId))
            pending = null;
    }

    // Вызывает сервер при завершении фазы, не клиент.
    public void CloseWithoutSpending()
    {
        pending = null;
        turnOpen = false;
    }

    private bool Matches(int participantId, int slot, string instanceId)
    {
        return model.TryGetItem(participantId, slot, out var item) &&
            item != null && item.InstanceId == instanceId;
    }

    private static bool Fail(string message, out string reason)
    {
        reason = message;
        return false;
    }
}
