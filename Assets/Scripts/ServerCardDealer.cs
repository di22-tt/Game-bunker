// DEAL-SERVER-03 r3 — публикация подтверждённых раскрытий в фид
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;


[RequireComponent(typeof(LobbyParticipantRegistry))]
public class ServerCardDealer : NetworkBehaviour
{
    private const int CharacterCount = LobbyParticipantRegistry.TotalParticipants;
    private static readonly string[] RevealTypes =
        { "profession", "age", "health", "phobia", "fact", "hobby" };


    [SerializeField] private CardContentLoader contentLoader;
    [SerializeField] private CardScreenView cardScreen;


    private readonly Dictionary<int, CardContentLoader.CardDefinition[]> serverHands = new();
    private readonly Dictionary<int, BunkerInventoryItem[]> startingItems = new();
    private readonly Dictionary<int, int> startingHp = new();
    private readonly Dictionary<int, bool[]> consumedBaggageSlots = new();
    private readonly HashSet<string> usedFoodItemIds = new(StringComparer.Ordinal);
    private LobbyParticipantRegistry registry;
    private BunkerSession session;
    private int preparedRevision = -1;
    private bool delivered;


    public bool IsConfigured => contentLoader != null && cardScreen != null && cardScreen.IsConfigured;
    public bool HasPreparedHands => IsSpawned && IsServer && registry != null &&
        preparedRevision == registry.ServerRevision && serverHands.Count == CharacterCount &&
        startingItems.Count == CharacterCount && startingHp.Count == CharacterCount;
    public bool ServerHandsDelivered => IsSpawned && IsServer && delivered;


    private void Awake()
    {
        registry = GetComponent<LobbyParticipantRegistry>();
        session = GetComponent<BunkerSession>();
    }


    private void Update()
    {
        if (!IsSpawned || !IsServer || serverHands.Count == 0) return;
        if (session != null && session.HasStarted) return;
        if (registry.ServerRevision != preparedRevision)
        {
            CancelPreparedHands();
            Debug.Log("Состав лобби изменился. Предварительные наборы сброшены.", this);
        }
    }


    [ContextMenu("Prepare Hands On Host")]
    public void PrepareHandsOnHost()
    {
        if (session != null && session.HasStarted)
        {
            Debug.LogWarning("Диагностическая перераздача после старта запрещена.", this);
            return;
        }
        TryPrepareHands();
    }


    public bool TryPrepareHands()
    {
        if (!Application.isPlaying || !IsSpawned || !IsServer) return false;
        if (HasPreparedHands) return true;
        if (session != null && session.HasStarted && session.Phase != BunkerPhase.Preparing)
        {
            Debug.LogWarning("Новая раздача после подготовки запрещена.", this);
            return false;
        }
        if (!IsConfigured || registry == null)
        {
            Debug.LogError("Не настроены ссылки ServerCardDealer или CardScreenView.", this);
            return false;
        }
        CancelPreparedHands();
        if (!registry.TryValidateServerComposition(out int humans, out string reason))
        {
            Debug.LogWarning("Подготовка карт: " + reason, this);
            return false;
        }
        if (!registry.TryGetServerSnapshot(out var records) || records.Length != CharacterCount) return false;
        if (!TryLoadCardDefinitions(out var source)) return false;
        try
        {
            int seed = BitConverter.ToInt32(Guid.NewGuid().ToByteArray(), 0);
            var sourceById = new Dictionary<string, CardContentLoader.CardDefinition>(StringComparer.Ordinal);
            foreach (var definition in source) sourceById.Add(definition.id, definition);
            var generated = CardDealGenerator.Generate(source, records.Length, seed);
            if (generated == null || generated.Length != records.Length)
                throw new InvalidOperationException("Число наборов не соответствует составу.");


            var pendingHands = new Dictionary<int, CardContentLoader.CardDefinition[]>();
            var pendingItems = new Dictionary<int, BunkerInventoryItem[]>();
            var pendingHp = new Dictionary<int, int>();
            var usedCharacteristics = new HashSet<string>(StringComparer.Ordinal);
            var usedInstances = new HashSet<string>(StringComparer.Ordinal);
            var usedGeneratorInstances = new HashSet<string>(StringComparer.Ordinal);
            var usedOwners = new HashSet<ulong>();
            int humanRecords = 0;


            for (int i = 0; i < records.Length; i++)
            {
                var participant = records[i];
                if (participant.ParticipantId <= 0 || pendingHands.ContainsKey(participant.ParticipantId))
                    throw new InvalidOperationException("Повторный или неверный ParticipantId.");
                if (participant.Kind == LobbyParticipantRegistry.ParticipantKind.Human)
                {
                    if (!participant.IsConnected || !participant.OwnerClientId.HasValue ||
                        !NetworkManager.ConnectedClients.ContainsKey(participant.OwnerClientId.Value) ||
                        !usedOwners.Add(participant.OwnerClientId.Value))
                        throw new InvalidOperationException("Неверный владелец человеческого персонажа.");
                    humanRecords++;
                }
                else if (participant.OwnerClientId.HasValue)
                    throw new InvalidOperationException("У бота не должно быть сетевого владельца.");


                var hand = generated[i];
                if (hand == null || hand.Cards == null || hand.Cards.Length != CardDealGenerator.CardsPerHand ||
                    hand.StartingItems == null || hand.StartingItems.Length != BunkerInventoryModel.SlotCount)
                    throw new InvalidOperationException("Нужны восемь карт и два предмета в каждом наборе.");
                var copiedCards = new CardContentLoader.CardDefinition[hand.Cards.Length];
                var types = new HashSet<string>(StringComparer.Ordinal);
                var itemDefinitions = new List<CardContentLoader.CardDefinition>();
                CardContentLoader.CardDefinition healthCard = null;


                for (int c = 0; c < hand.Cards.Length; c++)
                {
                    var card = hand.Cards[c];
                    if (card == null || string.IsNullOrWhiteSpace(card.id) || card.visibility != "hidden")
                        throw new InvalidOperationException("Все стартовые карты должны быть скрытыми.");
                    if (!sourceById.TryGetValue(card.id, out var original))
                        throw new InvalidOperationException("Определение выданной карты отсутствует в контенте.");
                    if (card.age_years != original.age_years)
                        throw new InvalidOperationException("Числовой возраст потерян при генерации.");
                    if (card.type == "age")
                    {
                        if (card.age_years <= 0)
                            throw new InvalidOperationException("В выданной карте возраста отсутствует age_years.");
                    }
                    else if (card.age_years != 0)
                        throw new InvalidOperationException("Числовой возраст указан у другой категории.");


                    if (card.type == "baggage") itemDefinitions.Add(card);
                    else
                    {
                        bool known = false;
                        foreach (string type in CardDealGenerator.CharacteristicCategories)
                            if (card.type == type) { known = true; break; }
                        if (!known || !types.Add(card.type) || !usedCharacteristics.Add(card.id))
                            throw new InvalidOperationException("Неверная или повторная характеристика.");
                    }
                    if (card.type == "health") healthCard = card;
                    copiedCards[c] = CloneDefinition(card);
                    if (copiedCards[c].age_years != original.age_years)
                        throw new InvalidOperationException("Числовой возраст потерян в серверной копии.");
                }


                if (types.Count != 6 || itemDefinitions.Count != 2 || healthCard == null)
                    throw new InvalidOperationException("Нужны шесть разных характеристик и два предмета.");
                if (hand.InitialHp < 6 || hand.InitialHp > BunkerHealthModel.MaxHp ||
                    (healthCard.initial_hp_mode != CardContentLoader.HpModeFull &&
                     healthCard.initial_hp_mode != CardContentLoader.HpModeRandom) ||
                    (healthCard.initial_hp_mode == CardContentLoader.HpModeFull && hand.InitialHp != BunkerHealthModel.MaxHp))
                    throw new InvalidOperationException("Начальное HP не соответствует карте здоровья.");


                var copiedItems = new BunkerInventoryItem[BunkerInventoryModel.SlotCount];
                int healingCount = 0;
                for (int slot = 0; slot < copiedItems.Length; slot++)
                {
                    var item = hand.StartingItems[slot];
                    var definition = itemDefinitions[slot];
                    if (item == null || item.IsPublic || !usedGeneratorInstances.Add(item.InstanceId) ||
                        item.DefinitionId != definition.id || item.Title != definition.title || item.Tier != definition.tier ||
                        item.IsHealing != (definition.effect == CardContentLoader.EffectHeal))
                        throw new InvalidOperationException("Неверный или повторный экземпляр стартового предмета.");
                    if (item.IsHealing) healingCount++;
                    copiedItems[slot] = CreateOpaqueStartingItem(item, usedInstances);
                }
                if (healingCount > 1)
                    throw new InvalidOperationException("Выданы две лечебные карты одному персонажу.");
                pendingHands.Add(participant.ParticipantId, copiedCards);
                pendingItems.Add(participant.ParticipantId, copiedItems);
                pendingHp.Add(participant.ParticipantId, hand.InitialHp);
            }


            if (humanRecords != humans || usedCharacteristics.Count != CharacterCount * CardDealGenerator.CharacteristicCategories.Count ||
                usedInstances.Count != CharacterCount * BunkerInventoryModel.SlotCount)
                throw new InvalidOperationException("Неверные итоговые количества при подготовке.");
            foreach (var pair in pendingHands) serverHands.Add(pair.Key, pair.Value);
            foreach (var pair in pendingItems)
            {
                startingItems.Add(pair.Key, pair.Value);
                consumedBaggageSlots.Add(pair.Key, new bool[BunkerInventoryModel.SlotCount]);
            }
            foreach (var pair in pendingHp) startingHp.Add(pair.Key, pair.Value);
            preparedRevision = registry.ServerRevision;
            Debug.Log($"Подготовлены карты, предметы и HP для {CharacterCount} персонажей. Числовой возраст сохранён в серверных копиях. Секреты не выведены.", this);
            return true;
        }
        catch (Exception exception)
        {
            ClearHands();
            Debug.LogError("Подготовка отменена:\n" + exception.Message, this);
            return false;
        }
    }


    internal bool TryLoadCardDefinitions(out CardContentLoader.CardDefinition[] definitions)
    {
        definitions = Array.Empty<CardContentLoader.CardDefinition>();
        if (contentLoader == null || !contentLoader.TryLoad())
            return false;

        definitions = contentLoader.GetCardsSnapshot();
        return true;
    }


    [ContextMenu("Deliver Prepared Hands")]
    public void DeliverPreparedHands()
    {
        if (session != null && session.HasStarted)
        {
            Debug.LogWarning("Повторная диагностическая выдача во время партии запрещена.", this);
            return;
        }
        TryDeliverHands();
    }


    public bool TryDeliverHands()
    {
        if (!Application.isPlaying || !IsSpawned || !IsServer || !HasPreparedHands) return false;
        if (delivered) return true;
        if (!IsConfigured || !registry.TryValidateServerComposition(out int expectedRecipients, out _)) return false;
        if (!registry.TryGetServerSnapshot(out var records) || records.Length != CharacterCount) return false;
        try
        {
            var publicRecords = BuildPublicRecords(records, null);
            var recipients = new List<ulong>();
            var messages = new List<string>();
            foreach (var participant in records)
            {
                if (participant.Kind != LobbyParticipantRegistry.ParticipantKind.Human) continue;
                if (!participant.IsConnected || !participant.OwnerClientId.HasValue ||
                    !NetworkManager.ConnectedClients.ContainsKey(participant.OwnerClientId.Value))
                    throw new InvalidOperationException("Владелец персонажа отключился до выдачи.");
                recipients.Add(participant.OwnerClientId.Value);
                messages.Add(JsonUtility.ToJson(BuildOwnerPayload(participant, publicRecords, null)));
            }
            if (recipients.Count != expectedRecipients)
                throw new InvalidOperationException("Число получателей не соответствует числу людей.");
            for (int i = 0; i < recipients.Count; i++)
                ReceiveCardViewRpc(messages[i], RpcTarget.Single(recipients[i], RpcTargetUse.Temp));
            delivered = true;
            Debug.Log($"Личные карты и собственное HP адресно отправлены людям: {recipients.Count}.", this);
            return true;
        }
        catch (Exception exception)
        {
            Debug.LogError("Ошибка выдачи карт:\n" + exception.Message, this);
            return false;
        }
    }


    public bool TryGetStartingItemsSnapshot(int participantId, out BunkerInventoryItem[] items)
    {
        items = Array.Empty<BunkerInventoryItem>();
        if (!ServerHandsDelivered || !startingItems.TryGetValue(participantId, out var stored)) return false;
        items = new BunkerInventoryItem[stored.Length];
        for (int slot = 0; slot < stored.Length; slot++) items[slot] = CloneItem(stored[slot]);
        return true;
    }


    public bool TryGetStartingHealthSnapshot(int participantId, out int initialHp)
    {
        initialHp = 0;
        return ServerHandsDelivered && startingHp.TryGetValue(participantId, out initialHp);
    }


    public bool TryGetStartingBaggageSnapshot(int participantId, out CardContentLoader.CardDefinition baggage)
    {
        baggage = null;
        if (!ServerHandsDelivered || !serverHands.TryGetValue(participantId, out var cards)) return false;
        foreach (var card in cards)
            if (card.type == "baggage") { baggage = CloneDefinition(card); return true; }
        return false;
    }


    public bool TryGetServerSkillSnapshot(int participantId, string type, out BunkerChanceSkill skill)
    {
        skill = null;
        if (!ServerHandsDelivered ||
            (type != "profession" && type != "hobby" && type != "fact" && type != "phobia") ||
            !serverHands.TryGetValue(participantId, out var cards)) return false;
        foreach (var card in cards)
        {
            if (card.type != type) continue;
            bool visible = card.visibility == "public";
            skill = new BunkerChanceSkill(visible,
                visible ? (card.associations ?? Array.Empty<string>()) : Array.Empty<string>());
            return true;
        }
        return false;
    }


    public bool TryGetServerAgeContribution(int participantId, out BunkerAgeContribution contribution)
    {
        contribution = BunkerAgeContribution.None;
        if (!ServerHandsDelivered || !serverHands.TryGetValue(participantId, out var cards)) return false;


        foreach (var card in cards)
        {
            if (card.type != "age") continue;
            if (card.visibility != "public") return true;
            contribution = card.age_years >= 53
                ? BunkerAgeContribution.Unfavorable
                : BunkerAgeContribution.Favorable;
            return true;
        }


        return false;
    }

    internal bool TryGetPublicPhobia(int participantId, out string id, out string title)
    {
        id = title = "";
        if (!ServerHandsDelivered || !serverHands.TryGetValue(participantId, out var cards))
            return false;

        foreach (var card in cards)
        {
            if (card.type != "phobia" || card.visibility != "public")
                continue;

            id = card.id;
            title = card.title;
            return true;
        }

        return false;
    }

    internal Bunker.Economy.BunkerSupplyBonuses GetSupplyBonuses(int participantId,
        BunkerInventoryModel inventory, Bunker.Economy.BunkerEconomyConfig config)
    {
        var bonuses = Bunker.Economy.BunkerSupplyBonuses.None;
        if (!ServerHandsDelivered || !serverHands.TryGetValue(participantId, out var cards))
            return bonuses;

        foreach (var card in cards)
        {
            if (card.type != "baggage" && card.visibility == "public")
                bonuses |= config.GetSupplyBonus(card.id);
        }

        for (int slot = 0; slot < BunkerInventoryModel.SlotCount; slot++)
        {
            if (inventory.TryGetItem(participantId, slot, out var item) && item?.IsPublic == true)
                bonuses |= config.GetSupplyBonus(item.DefinitionId);
        }

        return bonuses;
    }


    public bool TryGetServerHealthContribution(int participantId, out BunkerHealthContribution contribution)
    {
        contribution = BunkerHealthContribution.None;
        if (!ServerHandsDelivered || !serverHands.TryGetValue(participantId, out var cards)) return false;


        foreach (var card in cards)
        {
            if (card.type != "health") continue;
            if (card.visibility != "public") return true;
            contribution = card.initial_hp_mode == CardContentLoader.HpModeFull
                ? BunkerHealthContribution.Favorable
                : BunkerHealthContribution.Unfavorable;
            return true;
        }


        return false;
    }


    // Только публичные карты, уже доступные всем в интерфейсе.
    // Не отдавать здесь содержимое скрытой руки или HP персонажа.
    // Используется серверной стратегией выбора изгнания.
    public bool TryGetPublicRevealCount(int participantId, out int count)
    {
        count = 0;
        if (!ServerHandsDelivered ||
            !serverHands.TryGetValue(participantId, out var cards))
            return false;

        var controller = GetComponent<ServerInventoryController>();
        if (controller == null || !controller.TryGetServerModel(out var inventory))
            return false;

        int publicCount = 0;
        foreach (var card in cards)
        {
            if (card.type != "baggage" && card.visibility == "public")
                publicCount++;
        }

        for (int slot = 0; slot < BunkerInventoryModel.SlotCount; slot++)
        {
            if (!inventory.TryGetItem(participantId, slot, out var item))
                return false;
            if ((item != null && item.IsPublic) || usedFoodItemIds.Contains(startingItems[participantId][slot].InstanceId))
                publicCount++;
        }

        if (publicCount < 0 || publicCount > 8)
            return false;

        count = publicCount;
        return true;
    }

    public bool TryGetRevealOptions(int participantId, out int[] codes, out string[] labels)
    {
        codes = Array.Empty<int>();
        labels = Array.Empty<string>();
        if (!ServerHandsDelivered || session == null || session.Phase != BunkerPhase.RoundOneEvent) return false;
        var controller = GetComponent<ServerInventoryController>();
        if (controller == null || !controller.TryGetServerModel(out var model) ||
            !controller.TryGetServerHealthModel(out var health)) return false;
        var exile = GetComponent<ServerExileVoteController>();
        if ((exile != null && exile.ServerIsExiled(participantId)) ||
            !health.IsAlive(participantId) ||
            !serverHands.TryGetValue(participantId, out var cards)) return false;
        var optionCodes = new List<int>();
        var optionLabels = new List<string>();
        for (int i = 0; i < RevealTypes.Length; i++)
            foreach (var card in cards)
                if (card.type == RevealTypes[i] && card.visibility == "hidden")
                {
                    optionCodes.Add(i);
                    optionLabels.Add("Раскрыть: " + card.title);
                    break;
                }
        for (int slot = 0; slot < BunkerInventoryModel.SlotCount; slot++)
        {
            if (!model.TryGetItem(participantId, slot, out var item) || item == null || item.IsPublic) continue;
            if (item.IsHealing && (!health.TryGetHealth(participantId, out int hp) || hp >= BunkerHealthModel.MaxHp)) continue;
            int food = session.FoodConsumableAmount(item.DefinitionId);
            var stock = session.CurrentPublicEconomy;
            if (food > 0 && food > stock.FoodCapacity - stock.Food) continue;
            optionCodes.Add(6 + slot);
            optionLabels.Add((item.IsHealing || food > 0 ? "Использовать: " : "Раскрыть предмет: ") + item.Title);
        }
        codes = optionCodes.ToArray();
        labels = optionLabels.ToArray();
        return true;
    }


    public bool TryRevealServerCard(int participantId, int selectionCode, out string reason)
    {
        reason = "Раскрытие недоступно.";
        if (!ServerHandsDelivered || session == null || session.IsPaused || session.Phase != BunkerPhase.RoundOneEvent) return false;
        var controller = GetComponent<ServerInventoryController>();
        if (controller == null || !controller.TryGetServerModel(out var model) ||
            !controller.TryGetServerHealthModel(out var health) || model.Week != session.CurrentWeek) return false;
        if (!health.IsAlive(participantId))
        {
            reason = "Погибший персонаж не раскрывает карты.";
            return false;
        }
        var exile = GetComponent<ServerExileVoteController>();
        if (exile != null && exile.ServerIsExiled(participantId))
        {
            reason = "Изгнанный персонаж не раскрывает карты.";
            return false;
        }
        var queue = GetComponent<ServerPersonalTurnQueue>();
        var turns = queue == null ? null : queue.ServerTradeService;
        if (turns == null) return false;
        turns.Tick();
        if (!turns.IsTurnOpen || turns.TurnOwnerId != participantId || turns.PendingOffer != null)
        {
            reason = "Сейчас не ваш ход.";
            return false;
        }
        if (selectionCode >= 0 && selectionCode < RevealTypes.Length)
        {
            string type = RevealTypes[selectionCode];
            bool characteristicRevealed = RevealCharacteristic(participantId, type, model, out reason);
            if (characteristicRevealed && serverHands.TryGetValue(participantId, out var hand))
            {
                foreach (var card in hand)
                {
                    if (card.type == type && card.visibility == "public")
                    {
                        PublishRevealToFeed(participantId, card.id, card.title, card.type, false);
                        break;
                    }
                }
            }
            return characteristicRevealed;
        }
        if (selectionCode != 6 && selectionCode != 7)
        {
            reason = "Неизвестный тип раскрытия.";
            return false;
        }
        int slot = selectionCode - 6;
        if (!model.TryGetItem(participantId, slot, out var item) || item == null || item.IsPublic)
        {
            reason = "Предмет недоступен.";
            return false;
        }
        string itemId = item.DefinitionId;
        string itemTitle = item.Title;
        bool isHealing = item.IsHealing;
        int food = session.FoodConsumableAmount(itemId);

        if (!isHealing && food == 0)
        {
            bool revealed = model.TryRevealItem(participantId, slot, out reason);
            if (revealed)
                PublishRevealToFeed(participantId, itemId, itemTitle, "baggage", false);
            return revealed;
        }

        bool success = isHealing
            ? model.TryRevealHealingItem(participantId, slot, health, out _, out _, out reason)
            : model.TryConsumeItem(participantId, slot, consumable =>
            {
                bool applied = session.TryApplyFoodConsumable(consumable.DefinitionId, out string failure);
                return (applied, failure);
            }, out _, out reason);
        if (!success)
            return false;

        consumedBaggageSlots[participantId][slot] = true;
        if (isHealing)
        {
            PublishRevealToFeed(participantId, itemId, itemTitle, "baggage", true);
            controller.ServerRefreshOwnerViews();
        }
        else
        {
            usedFoodItemIds.Add(item.InstanceId);
            session.ServerRefreshEconomy();
            GetComponent<BunkerChatFeed>()?.ServerPublishCardReveal(participantId, itemId, itemTitle,
                "baggage", false, item.InstanceId, food);
        }
        return true;
    }


    private void PublishRevealToFeed(int participantId, string definitionId,
        string cardTitle, string cardType, bool usedHealing)
    {
        // Публикуем только результат успешного серверного действия.
        // Это не дополнительное раскрытие и не передача скрытой руки.
        var feed = GetComponent<BunkerChatFeed>();
        if (feed != null)
            feed.ServerPublishCardReveal(participantId, definitionId,
                cardTitle, cardType, usedHealing);
    }


    public bool TryRevealServerCharacteristic(int participantId, string type, out string reason)
    {
        reason = "Неизвестный тип раскрытия.";
        for (int i = 0; i < RevealTypes.Length; i++)
            if (RevealTypes[i] == type) return TryRevealServerCard(participantId, i, out reason);
        return false;
    }


    private bool RevealCharacteristic(int participantId, string type, BunkerInventoryModel model, out string reason)
    {
        reason = "Карта недоступна.";
        if (!serverHands.TryGetValue(participantId, out var cards)) return false;
        foreach (var card in cards)
        {
            if (card.type != type) continue;
            if (card.visibility != "hidden")
            {
                reason = "Карта уже раскрыта.";
                return false;
            }
            if (!model.TrySpendAction(participantId, out reason)) return false;
            card.visibility = "public";
            reason = "";
            return true;
        }
        return false;
    }


    internal void ServerRestoreHand(ulong client)
    {
        if (!ServerHandsDelivered || !registry.TryGetServerSnapshot(out var records))
            return;

        var controller = GetComponent<ServerInventoryController>();
        controller.TryGetServerModel(out var model);
        if (model != null)
            CaptureConsumedHealingSlots(model);
        var publicRecords = BuildPublicRecords(records, model);

        foreach (var participant in records)
        {
            if (participant.OwnerClientId != client)
                continue;

            var view = BuildOwnerPayload(participant, publicRecords, model);
            ReceiveCardViewRpc(JsonUtility.ToJson(view), RpcTarget.Single(client, RpcTargetUse.Temp));
            return;
        }
    }

    public void ServerRefreshCardViews()
    {
        if (!ServerHandsDelivered || !registry.TryGetServerSnapshot(out var records) || records.Length != CharacterCount) return;
        var controller = GetComponent<ServerInventoryController>();
        if (controller == null || !controller.TryGetServerModel(out var model)) return;
        try
        {
            CaptureConsumedHealingSlots(model);
            var publicRecords = BuildPublicRecords(records, model);
            var recipients = new List<ulong>();
            var messages = new List<string>();
            foreach (var participant in records)
            {
                if (participant.Kind != LobbyParticipantRegistry.ParticipantKind.Human || !participant.IsConnected ||
                    !participant.OwnerClientId.HasValue ||
                    !NetworkManager.ConnectedClients.ContainsKey(participant.OwnerClientId.Value)) continue;
                recipients.Add(participant.OwnerClientId.Value);
                messages.Add(JsonUtility.ToJson(BuildOwnerPayload(participant, publicRecords, model)));
            }
            for (int i = 0; i < recipients.Count; i++)
                RefreshCardViewRpc(messages[i], RpcTarget.Single(recipients[i], RpcTargetUse.Temp));
        }
        catch (Exception exception)
        {
            Debug.LogError("Обзор карт не подготовлен:\n" + exception.Message, this);
        }
    }


    private void CaptureConsumedHealingSlots(BunkerInventoryModel model)
    {
        foreach (var pair in startingItems)
        {
            if (!consumedBaggageSlots.TryGetValue(pair.Key, out var consumed)) continue;
            for (int slot = 0; slot < pair.Value.Length; slot++)
            {
                if (consumed[slot] || !pair.Value[slot].IsHealing) continue;
                if (model.TryGetItem(pair.Key, slot, out var current) && current == null)
                    consumed[slot] = true;
            }
        }
    }


    private PublicParticipantCards[] BuildPublicRecords(
        LobbyParticipantRegistry.ParticipantRecord[] records, BunkerInventoryModel model)
    {
        var result = new List<PublicParticipantCards>();
        foreach (var participant in records)
        {
            if (!serverHands.TryGetValue(participant.ParticipantId, out var cards))
                throw new InvalidOperationException("Нет набора персонажа.");
            var visibleCards = new List<CardDisplayData>();
            foreach (var card in cards)
                if (card.type != "baggage" && card.visibility == "public") visibleCards.Add(ToDisplay(card));
            var visibleItems = new List<CardDisplayData>();
            if (model != null)
                for (int slot = 0; slot < BunkerInventoryModel.SlotCount; slot++)
                {
                    if (!model.TryGetItem(participant.ParticipantId, slot, out var item))
                        throw new InvalidOperationException("Нет слота инвентаря персонажа.");
                    if (item != null && item.IsPublic) visibleItems.Add(ToItemDisplay(item, slot));
                }
            result.Add(new PublicParticipantCards
            {
                participantId = participant.ParticipantId,
                isBot = participant.Kind == LobbyParticipantRegistry.ParticipantKind.Bot,
                cards = visibleCards.ToArray(),
                inventory = visibleItems.ToArray(),
                consumedBaggageSlots = (bool[])consumedBaggageSlots[participant.ParticipantId].Clone()
            });
        }
        return result.ToArray();
    }


    private CardViewPayload BuildOwnerPayload(LobbyParticipantRegistry.ParticipantRecord participant,
        PublicParticipantCards[] publicRecords, BunkerInventoryModel model)
    {
        if (!participant.OwnerClientId.HasValue || !serverHands.TryGetValue(participant.ParticipantId, out var cards))
            throw new InvalidOperationException("Нет владельца или набора персонажа.");
        var own = new List<CardDisplayData>();
        foreach (var card in cards) if (card.type != "baggage") own.Add(ToDisplay(card));
        for (int slot = 0; slot < BunkerInventoryModel.SlotCount; slot++)
        {
            BunkerInventoryItem item;
            if (model != null)
            {
                if (!model.TryGetItem(participant.ParticipantId, slot, out item))
                    throw new InvalidOperationException("Не удалось прочитать собственный слот.");
            }
            else item = startingItems[participant.ParticipantId][slot];
            own.Add(item == null ? EmptySlotDisplay(slot) : ToItemDisplay(item, slot));
        }
        int currentHp = startingHp[participant.ParticipantId];
        var controller = GetComponent<ServerInventoryController>();
        if (controller != null && controller.TryGetServerHealthModel(out var health))
            if (!health.TryGetHealth(participant.ParticipantId, out currentHp))
                throw new InvalidOperationException("Нет текущего HP владельца.");
        return new CardViewPayload
        {
            ownerClientId = participant.OwnerClientId.Value,
            ownParticipantId = participant.ParticipantId,
            ownCards = own.ToArray(),
            ownCurrentHp = currentHp,
            ownMaxHp = BunkerHealthModel.MaxHp,
            publicParticipants = publicRecords
        };
    }


    private static CardDisplayData ToDisplay(CardContentLoader.CardDefinition card)
    {
        return new CardDisplayData
        {
            definitionId = card.id, title = card.title, type = card.type,
            visibility = card.visibility, tier = card.tier, text = card.text, inventorySlot = -1
        };
    }


    private CardDisplayData ToItemDisplay(BunkerInventoryItem item, int slot)
    {
        string description = "";
        foreach (var cards in serverHands.Values)
        {
            foreach (var definition in cards)
                if (definition.type == "baggage" && definition.id == item.DefinitionId)
                {
                    description = definition.text;
                    break;
                }
            if (!string.IsNullOrEmpty(description)) break;
        }
        int food = session.FoodConsumableAmount(item.DefinitionId);
        if (food > 0)
            description += $"\nДобавляет {food} еды в общий запас. Тратит личный ход.";
        return new CardDisplayData
        {
            definitionId = item.DefinitionId, instanceId = item.InstanceId, title = item.Title,
            type = "baggage", visibility = item.IsPublic ? "public" : "hidden", tier = item.Tier,
            text = description, inventorySlot = slot, isHealing = item.IsHealing,
            foodRestored = food
        };
    }


    private static CardDisplayData EmptySlotDisplay(int slot)
    {
        return new CardDisplayData
        {
            definitionId = "", instanceId = "", title = "Свободный слот", type = "baggage",
            visibility = "hidden", tier = 0, text = "", inventorySlot = slot, isEmptySlot = true
        };
    }


    private static CardContentLoader.CardDefinition CloneDefinition(CardContentLoader.CardDefinition card)
    {
        return new CardContentLoader.CardDefinition
        {
            id = card.id, title = card.title, type = card.type, visibility = card.visibility,
            tier = card.tier,
            associations = card.associations == null ? Array.Empty<string>() : (string[])card.associations.Clone(),
            text = card.text, initial_hp_mode = card.initial_hp_mode, effect = card.effect,
            age_years = card.age_years
        };
    }


    private static BunkerInventoryItem CreateOpaqueStartingItem(BunkerInventoryItem item, HashSet<string> usedIds)
    {
        string id;
        do { id = "item_" + Guid.NewGuid().ToString("N"); } while (!usedIds.Add(id));
        return new BunkerInventoryItem(id, item.DefinitionId, item.Title, item.Tier,
            item.IsPublic, item.GetAssociationsSnapshot(), item.IsHealing);
    }


    private static BunkerInventoryItem CloneItem(BunkerInventoryItem item)
    {
        return new BunkerInventoryItem(item.InstanceId, item.DefinitionId, item.Title, item.Tier,
            item.IsPublic, item.GetAssociationsSnapshot(), item.IsHealing);
    }


    [Rpc(SendTo.SpecifiedInParams)]
    private void ReceiveCardViewRpc(string json, RpcParams rpcParams = default)
    {
        if (!IsClient || rpcParams.Receive.SenderClientId != Unity.Netcode.NetworkManager.ServerClientId) return;
        if (cardScreen == null)
        {
            Debug.LogError("Не назначен Card Screen.", this);
            return;
        }
        try { cardScreen.Show(JsonUtility.FromJson<CardViewPayload>(json)); }
        catch (Exception exception) { Debug.LogError("Не удалось прочитать набор:\n" + exception.Message, this); }
    }


    [Rpc(SendTo.SpecifiedInParams)]
    private void RefreshCardViewRpc(string json, RpcParams rpcParams = default)
    {
        if (!IsClient || rpcParams.Receive.SenderClientId != Unity.Netcode.NetworkManager.ServerClientId || cardScreen == null) return;
        try { cardScreen.Refresh(JsonUtility.FromJson<CardViewPayload>(json)); }
        catch (Exception exception) { Debug.LogError("Обзор карт не обновлён:\n" + exception.Message, this); }
    }


    [Rpc(SendTo.ClientsAndHost)]
    private void ClearCardViewsRpc(RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != Unity.Netcode.NetworkManager.ServerClientId) return;
        if (cardScreen != null) cardScreen.Clear();
    }


    public void CancelPreparedHands()
    {
        if (!IsSpawned || !IsServer) return;
        bool wasDelivered = delivered;
        ClearHands();
        if (wasDelivered) ClearCardViewsRpc();
    }


    [ContextMenu("Print Hand Counts")]
    private void PrintHandCounts()
    {
        if (!IsSpawned || !IsServer)
        {
            Debug.LogWarning("Команда доступна на хосте.", this);
            return;
        }
        foreach (var pair in serverHands)
            Debug.Log($"ParticipantId {pair.Key}: {pair.Value.Length} карточек.", this);
        Debug.Log($"Наборов: {serverHands.Count}. Предметных наборов: {startingItems.Count}. HP: {startingHp.Count}. Выданы: {delivered}.", this);
    }


    private void ClearHands()
    {
        serverHands.Clear();
        startingItems.Clear();
        startingHp.Clear();
        consumedBaggageSlots.Clear();
        usedFoodItemIds.Clear();
        preparedRevision = -1;
        delivered = false;
    }


    public override void OnNetworkDespawn()
    {
        ClearHands();
        if (cardScreen != null) cardScreen.Clear();
    }
}
