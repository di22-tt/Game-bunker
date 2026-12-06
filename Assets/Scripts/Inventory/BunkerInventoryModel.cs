// INVENTORY-02 r1
using System;
using System.Collections.Generic;

public sealed class BunkerInventoryItem
{
    private readonly string[] associations;

    public string InstanceId { get; }
    public string DefinitionId { get; }
    public string Title { get; }
    public int Tier { get; }
    public bool IsPublic { get; }
    public bool IsHealing { get; }

    public BunkerInventoryItem(
        string instanceId,
        string definitionId,
        string title,
        int tier,
        bool isPublic,
        string[] associations,
        bool isHealing = false)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            throw new ArgumentException("Нужен InstanceId.");

        if (string.IsNullOrWhiteSpace(definitionId))
            throw new ArgumentException("Нужен DefinitionId.");

        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("Нужно название предмета.");

        if (tier < 1 || tier > 3)
            throw new ArgumentOutOfRangeException(nameof(tier));

        InstanceId = instanceId;
        DefinitionId = definitionId;
        Title = title;
        Tier = tier;
        IsPublic = isPublic;
        IsHealing = isHealing;

        this.associations = associations == null
            ? Array.Empty<string>()
            : (string[])associations.Clone();
    }

    public string[] GetAssociationsSnapshot()
    {
        return (string[])associations.Clone();
    }

    public BunkerInventoryItem AsPublic()
    {
        if (IsPublic)
            return this;

        return new BunkerInventoryItem(
            InstanceId,
            DefinitionId,
            Title,
            Tier,
            true,
            associations,
            IsHealing);
    }
}

public sealed class BunkerInventoryModel
{
    public const int SlotCount = 2;

    private readonly Dictionary<int, BunkerInventoryItem[]> inventories =
        new();

    private readonly HashSet<string> registeredItemIds =
        new(StringComparer.Ordinal);

    private readonly HashSet<int> spentActions = new();

    private bool initializationComplete;

    public int Week { get; private set; } = 1;
    public int ParticipantCount => inventories.Count;
    public bool IsInitialized => initializationComplete;

    // Временная совместимость с текущей раздачей одного предмета.
    public void AddStartingInventory(
        int participantId,
        BunkerInventoryItem startingItem)
    {
        AddStartingInventoryCore(
            participantId,
            startingItem,
            null);
    }

    // Новая раздача: оба стартовых слота заняты.
    public void AddStartingInventory(
        int participantId,
        BunkerInventoryItem firstItem,
        BunkerInventoryItem secondItem)
    {
        if (secondItem == null)
            throw new ArgumentNullException(nameof(secondItem));

        AddStartingInventoryCore(
            participantId,
            firstItem,
            secondItem);
    }

    private void AddStartingInventoryCore(
        int participantId,
        BunkerInventoryItem firstItem,
        BunkerInventoryItem secondItem)
    {
        if (initializationComplete)
            throw new InvalidOperationException(
                "Инициализация инвентарей завершена.");

        if (participantId <= 0)
            throw new ArgumentOutOfRangeException(nameof(participantId));

        if (inventories.ContainsKey(participantId))
            throw new InvalidOperationException("Повтор персонажа.");

        if (firstItem == null)
            throw new ArgumentNullException(nameof(firstItem));

        if (registeredItemIds.Contains(firstItem.InstanceId))
            throw new InvalidOperationException(
                "Повтор экземпляра первого предмета.");

        if (secondItem != null)
        {
            if (firstItem.InstanceId == secondItem.InstanceId)
                throw new InvalidOperationException(
                    "Два слота не могут содержать один экземпляр.");

            if (registeredItemIds.Contains(secondItem.InstanceId))
                throw new InvalidOperationException(
                    "Повтор экземпляра второго предмета.");
        }

        var slots = new BunkerInventoryItem[]
        {
            firstItem,
            secondItem
        };

        inventories.Add(participantId, slots);
        registeredItemIds.Add(firstItem.InstanceId);

        if (secondItem != null)
            registeredItemIds.Add(secondItem.InstanceId);
    }

    public void CompleteInitialization()
    {
        if (initializationComplete || inventories.Count == 0)
            throw new InvalidOperationException(
                "Некорректное завершение инициализации инвентарей.");

        initializationComplete = true;
    }

    public bool TryGetItem(
        int participantId,
        int slot,
        out BunkerInventoryItem item)
    {
        item = null;

        if (slot < 0 || slot >= SlotCount)
            return false;

        if (!inventories.TryGetValue(participantId, out var items))
            return false;

        item = items[slot];
        return true;
    }

    public int GetOccupiedSlotCount(int participantId)
    {
        if (!inventories.TryGetValue(participantId, out var items))
            throw new ArgumentException("Неизвестный персонаж.");

        int count = 0;

        foreach (var item in items)
        {
            if (item != null)
                count++;
        }

        return count;
    }

    public bool HasSpentAction(int participantId)
    {
        return spentActions.Contains(participantId);
    }

    // Сохранено для совместимости со старым сервисом сделок.
    public bool WasTradedThisWeek(string instanceId)
    {
        return false;
    }

    public bool TrySpendAction(
        int participantId,
        out string reason)
    {
        if (!initializationComplete)
            return Fail("Инвентарь ещё не готов.", out reason);

        if (!inventories.ContainsKey(participantId))
            return Fail("Неизвестный персонаж.", out reason);

        if (!spentActions.Add(participantId))
            return Fail("Действие уже потрачено.", out reason);

        reason = "";
        return true;
    }

    public bool TryRevealItem(
        int participantId,
        int slot,
        out string reason)
    {
        if (!initializationComplete)
            return Fail("Инвентарь ещё не готов.", out reason);

        if (!TryGetItem(participantId, slot, out var item) ||
            item == null)
        {
            return Fail("В слоте нет предмета.", out reason);
        }

        if (item.IsPublic)
            return Fail("Предмет уже публичный.", out reason);

        if (spentActions.Contains(participantId))
            return Fail("Действие уже потрачено.", out reason);

        if (item.IsHealing)
        {
            return Fail(
                "Лечебная карта раскрывается через применение лечения.",
                out reason);
        }

        inventories[participantId][slot] = item.AsPublic();
        spentActions.Add(participantId);

        reason = "";
        return true;
    }

    public bool TryRevealHealingItem(
        int participantId,
        int slot,
        BunkerHealthModel health,
        out BunkerInventoryItem revealedItem,
        out int restoredHp,
        out string reason)
    {
        int restored = 0;
        bool used = TryConsumeItem(participantId, slot, item =>
        {
            if (!item.IsHealing || health == null)
                return (false, "Лечение недоступно.");
            bool healed = health.TryHealTwoHp(participantId, out restored, out string failure);
            return (healed, failure);
        }, out revealedItem, out reason);
        restoredHp = restored;
        return used;
    }

    internal bool TryConsumeItem(int participantId, int slot,
        Func<BunkerInventoryItem, (bool Applied, string Reason)> apply,
        out BunkerInventoryItem consumedItem, out string reason)
    {
        consumedItem = null;
        if (!initializationComplete)
            return Fail("Инвентарь ещё не готов.", out reason);

        if (!TryGetItem(participantId, slot, out var item) ||
            item == null)
        {
            return Fail("В слоте нет предмета.", out reason);
        }

        if (item.IsPublic)
            return Fail("Карта уже раскрыта.", out reason);

        if (spentActions.Contains(participantId))
            return Fail("Действие уже потрачено.", out reason);

        BunkerInventoryItem publicItem = item.AsPublic();

        var effect = apply(item);
        if (!effect.Applied)
            return Fail(effect.Reason, out reason);

        inventories[participantId][slot] = null;
        spentActions.Add(participantId);
        consumedItem = publicItem;

        reason = "";
        return true;
    }

    // Обмены и передачи отключены в новой версии правил.
    // Сигнатуры временно сохранены для существующих зависимостей.
    public bool TryGift(
        int senderId,
        int receiverId,
        int senderSlot,
        out string reason)
    {
        return Fail(
            "Передача предметов отключена в этой версии правил.",
            out reason);
    }

    public bool TrySwap(
        int firstId,
        int firstSlot,
        int secondId,
        int secondSlot,
        out string reason)
    {
        return Fail(
            "Обмен предметами отключён в этой версии правил.",
            out reason);
    }

    public void AdvanceWeek()
    {
        if (!initializationComplete)
            throw new InvalidOperationException(
                "Инвентарь ещё не готов.");

        Week++;
        spentActions.Clear();
    }

    private static bool Fail(string message, out string reason)
    {
        reason = message;
        return false;
    }
}