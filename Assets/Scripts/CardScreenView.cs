// CARD-VIEW-03 r1 — приём данных без обязательного старого обзора
using System;
using System.Collections.Generic;
using TMPro;
using Unity.Netcode;
using UnityEngine;

[Serializable]
public class CardDisplayData
{
    public string title;
    public string type;
    public string visibility;
    public int tier;
    public string text;
    public string definitionId;
    public string instanceId;
    public int inventorySlot;
    public bool isHealing;
    public int foodRestored;
    public bool isEmptySlot;
}

[Serializable]
public class PublicParticipantCards
{
    public int participantId;
    public bool isBot;
    public CardDisplayData[] cards;
    public CardDisplayData[] inventory;
    public bool[] consumedBaggageSlots;
}

[Serializable]
public class CardViewPayload
{
    public ulong ownerClientId;
    public int ownParticipantId;
    public CardDisplayData[] ownCards;
    public PublicParticipantCards[] publicParticipants;
    public int ownCurrentHp;
    public int ownMaxHp;
}

public class CardScreenView : MonoBehaviour
{
    [Header("Legacy UI — no longer required")]
    [SerializeField] private GameObject cardsPanel;
    [SerializeField] private GameObject lobbyPanel;
    [SerializeField] private TMP_Text cardsText;
    [SerializeField] private UnityEngine.UI.Button openCardsButton;
    [SerializeField] private UnityEngine.UI.Button closeCardsButton;

    [Header("Participants public cards")]
    [SerializeField] private RectTransform participantsContent;

    private CardViewPayload currentPayload;
    private PublicParticipantCards[] publicCardsSnapshot;
    private int publicCardsRevision;
    private float nextParticipantsRefresh;

    private readonly Dictionary<ParticipantRowView, int> appliedRevisions = new();
    private readonly HashSet<ParticipantRowView> currentRows = new();
    private readonly List<ParticipantRowView> staleRows = new();

    public bool IsConfigured => participantsContent != null;

    public bool HasPayload => currentPayload != null;

    // Локальные собственные данные для последующего подключения нижней руки.
    // Этот метод ничего не отправляет по сети.
    public bool TryGetOwnCardsSnapshot(
        out CardDisplayData[] cards,
        out int currentHp,
        out int maxHp)
    {
        cards = Array.Empty<CardDisplayData>();
        currentHp = 0;
        maxHp = BunkerHealthModel.MaxHp;

        if (currentPayload == null)
            return false;

        cards = new CardDisplayData[currentPayload.ownCards.Length];

        for (int i = 0; i < cards.Length; i++)
            cards[i] = CloneCard(currentPayload.ownCards[i]);

        currentHp = currentPayload.ownCurrentHp;
        maxHp = currentPayload.ownMaxHp;
        return true;
    }

    private void Awake()
    {
        HideLegacyCardsUI();

        if (cardsText != null)
        {
            cardsText.richText = false;
            cardsText.text = "";
        }
    }

    private void Update()
    {
        if (Time.unscaledTime < nextParticipantsRefresh)
            return;

        nextParticipantsRefresh = Time.unscaledTime + 0.2f;
        RefreshParticipantRows();
    }

    public void Show(CardViewPayload payload)
    {
        if (!Refresh(payload))
            return;

        HideLegacyCardsUI();

        // Не выключаем родителя нового игрового интерфейса.
        if (lobbyPanel != null &&
            participantsContent != null &&
            !participantsContent.IsChildOf(lobbyPanel.transform) &&
            participantsContent.gameObject != lobbyPanel)
        {
            lobbyPanel.SetActive(false);
        }
    }

    public bool Refresh(CardViewPayload payload)
    {
        if (!IsConfigured)
        {
            Debug.LogError(
                "CardScreenView: назначьте Participants Content.",
                this);
            return false;
        }

        if (!ValidatePayload(payload, out string reason))
        {
            Debug.LogError("CardScreenView: " + reason, this);
            return false;
        }

        currentPayload = payload;
        publicCardsSnapshot = payload.publicParticipants;
        publicCardsRevision++;

        RefreshParticipantRows();
        return true;
    }

    private void HideLegacyCardsUI()
    {
        HideUnlessContainsParticipants(cardsPanel);

        if (openCardsButton != null)
            HideUnlessContainsParticipants(openCardsButton.gameObject);

        if (closeCardsButton != null)
            HideUnlessContainsParticipants(closeCardsButton.gameObject);
    }

    private void HideUnlessContainsParticipants(GameObject target)
    {
        if (target == null)
            return;

        if (participantsContent != null &&
            (participantsContent.gameObject == target ||
             participantsContent.IsChildOf(target.transform)))
        {
            Debug.LogWarning(
                "CardScreenView: не скрываю старый объект \"" +
                target.name +
                "\", потому что он содержит новую панель участников.",
                this);
            return;
        }

        target.SetActive(false);
    }

    private void RefreshParticipantRows()
    {
        if (currentPayload == null ||
            publicCardsSnapshot == null ||
            participantsContent == null)
            return;

        var manager = NetworkManager.Singleton;

        if (manager == null || !manager.IsConnectedClient)
            return;

        var views =
            participantsContent.GetComponentsInChildren<ParticipantRowView>(
                false);

        currentRows.Clear();

        foreach (var row in views)
        {
            if (row == null ||
                !row.IsConfigured ||
                row.ParticipantId <= 0)
                continue;

            currentRows.Add(row);

            if (appliedRevisions.TryGetValue(row, out int revision) &&
                revision == publicCardsRevision)
                continue;

            PublicParticipantCards participant = null;

            foreach (var record in publicCardsSnapshot)
            {
                if (record.participantId == row.ParticipantId)
                {
                    participant = record;
                    break;
                }
            }

            if (participant == null)
                continue;

            row.ResetPublicCards();

            foreach (var card in participant.cards)
                row.SetPublicCharacteristic(card.type, card.title);

            foreach (var item in participant.inventory)
                row.SetPublicBaggage(item.inventorySlot, item.title);

            for (int slot = 0;
                 slot < participant.consumedBaggageSlots.Length;
                 slot++)
            {
                if (participant.consumedBaggageSlots[slot])
                    row.SetPublicBaggageConsumed(slot);
            }

            appliedRevisions[row] = publicCardsRevision;
        }

        staleRows.Clear();

        foreach (var pair in appliedRevisions)
        {
            if (pair.Key == null || !currentRows.Contains(pair.Key))
                staleRows.Add(pair.Key);
        }

        foreach (var row in staleRows)
            appliedRevisions.Remove(row);
    }

    private static bool ValidatePayload(
        CardViewPayload payload,
        out string reason)
    {
        reason = "";
        var manager = NetworkManager.Singleton;

        if (manager == null ||
            !manager.IsConnectedClient ||
            payload == null ||
            payload.ownerClientId != manager.LocalClientId ||
            payload.ownParticipantId <= 0)
        {
            reason = "Неверный адресат описания карт.";
            return false;
        }

        if (payload.ownCards == null ||
            payload.ownCards.Length != CardDealGenerator.CardsPerHand ||
            payload.publicParticipants == null ||
            payload.publicParticipants.Length !=
                LobbyParticipantRegistry.TotalParticipants)
        {
            reason = "Нужны восемь собственных карт и шесть участников.";
            return false;
        }

        if (payload.ownMaxHp != BunkerHealthModel.MaxHp ||
            payload.ownCurrentHp < 0 ||
            payload.ownCurrentHp > payload.ownMaxHp)
        {
            reason = "Неверное собственное HP.";
            return false;
        }

        var ownTypes = new HashSet<string>(StringComparer.Ordinal);
        var ownSlots = new HashSet<int>();
        var ownInstances = new HashSet<string>(StringComparer.Ordinal);

        foreach (var card in payload.ownCards)
        {
            if (card == null ||
                (card.visibility != "hidden" &&
                 card.visibility != "public"))
            {
                reason = "Неверная собственная карта.";
                return false;
            }

            if (card.type == "baggage")
            {
                if (card.inventorySlot < 0 ||
                    card.inventorySlot >= BunkerInventoryModel.SlotCount ||
                    !ownSlots.Add(card.inventorySlot))
                {
                    reason = "Неверный или повторный собственный слот.";
                    return false;
                }

                if (card.isEmptySlot)
                {
                    if (card.tier != 0 ||
                        card.visibility != "hidden" ||
                        card.isHealing ||
                        !string.IsNullOrEmpty(card.instanceId) ||
                        !string.IsNullOrEmpty(card.definitionId))
                    {
                        reason = "Неверное описание пустого слота.";
                        return false;
                    }
                }
                else if (!ValidCardData(card) ||
                         string.IsNullOrWhiteSpace(card.instanceId) ||
                         !ownInstances.Add(card.instanceId))
                {
                    reason = "Неверный экземпляр собственного предмета.";
                    return false;
                }
            }
            else if (!IsCharacteristic(card.type) ||
                     !ownTypes.Add(card.type) ||
                     !ValidCardData(card) ||
                     card.isEmptySlot ||
                     card.isHealing)
            {
                reason = "Неверная или повторная характеристика.";
                return false;
            }
        }

        if (ownTypes.Count != 6 || ownSlots.Count != 2)
        {
            reason = "Нужны шесть характеристик и два предметных слота.";
            return false;
        }

        var participantIds = new HashSet<int>();
        bool ownerFound = false;

        foreach (var participant in payload.publicParticipants)
        {
            if (participant == null ||
                participant.participantId <= 0 ||
                !participantIds.Add(participant.participantId) ||
                participant.cards == null ||
                participant.inventory == null ||
                participant.consumedBaggageSlots == null ||
                participant.consumedBaggageSlots.Length !=
                    BunkerInventoryModel.SlotCount)
            {
                reason = "Неверная публичная запись участника.";
                return false;
            }

            if (participant.participantId == payload.ownParticipantId)
                ownerFound = true;

            var publicTypes = new HashSet<string>(StringComparer.Ordinal);

            foreach (var card in participant.cards)
            {
                if (card == null ||
                    card.visibility != "public" ||
                    !IsCharacteristic(card.type) ||
                    !publicTypes.Add(card.type) ||
                    !ValidCardData(card) ||
                    card.isEmptySlot ||
                    card.isHealing)
                {
                    reason = "Неверная или скрытая публичная характеристика.";
                    return false;
                }
            }

            if (participant.inventory.Length >
                BunkerInventoryModel.SlotCount)
            {
                reason = "В публичном инвентаре больше двух предметов.";
                return false;
            }

            var publicSlots = new HashSet<int>();
            var publicInstances = new HashSet<string>(StringComparer.Ordinal);

            foreach (var item in participant.inventory)
            {
                if (item == null ||
                    item.type != "baggage" ||
                    item.visibility != "public" ||
                    item.isEmptySlot ||
                    !ValidCardData(item) ||
                    string.IsNullOrWhiteSpace(item.instanceId) ||
                    !publicInstances.Add(item.instanceId) ||
                    item.inventorySlot < 0 ||
                    item.inventorySlot >= BunkerInventoryModel.SlotCount ||
                    !publicSlots.Add(item.inventorySlot))
                {
                    reason = "Неверный публичный предмет или его слот.";
                    return false;
                }

                if (participant.consumedBaggageSlots[item.inventorySlot])
                {
                    reason = "Публичный слот одновременно занят и использован.";
                    return false;
                }
            }

            if (participant.participantId == payload.ownParticipantId)
            {
                foreach (var card in payload.ownCards)
                {
                    if (card.type == "baggage" &&
                        participant.consumedBaggageSlots[card.inventorySlot] &&
                        !card.isEmptySlot)
                    {
                        reason = "Использованный собственный слот не пуст.";
                        return false;
                    }
                }
            }
        }

        if (!ownerFound)
        {
            reason = "Владелец отсутствует в составе.";
            return false;
        }

        return true;
    }

    private static bool ValidCardData(CardDisplayData card)
    {
        return card.tier >= 1 &&
            card.tier <= 3 &&
            !string.IsNullOrWhiteSpace(card.definitionId) &&
            !string.IsNullOrWhiteSpace(card.title);
    }

    private static bool IsCharacteristic(string type)
    {
        foreach (string category in
                 CardDealGenerator.CharacteristicCategories)
        {
            if (category == type)
                return true;
        }

        return false;
    }

    private static CardDisplayData CloneCard(CardDisplayData card)
    {
        return new CardDisplayData
        {
            title = card.title,
            type = card.type,
            visibility = card.visibility,
            tier = card.tier,
            text = card.text,
            definitionId = card.definitionId,
            instanceId = card.instanceId,
            inventorySlot = card.inventorySlot,
            isHealing = card.isHealing,
            isEmptySlot = card.isEmptySlot
        };
    }

    public void Clear()
    {
        currentPayload = null;
        publicCardsSnapshot = null;
        publicCardsRevision = 0;
        nextParticipantsRefresh = 0f;

        appliedRevisions.Clear();
        currentRows.Clear();
        staleRows.Clear();

        if (cardsText != null)
            cardsText.text = "";
    }
}