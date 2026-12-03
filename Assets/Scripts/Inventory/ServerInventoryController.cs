// INVENTORY-SERVER-02 r3
using System;
using System.Collections.Generic;
using TMPro;
using Unity.Netcode;
using UnityEngine;

[RequireComponent(typeof(BunkerSession))]
[RequireComponent(typeof(LobbyParticipantRegistry))]
[RequireComponent(typeof(ServerCardDealer))]
public class ServerInventoryController : NetworkBehaviour
{
    [Serializable] private class ItemView
    {
        public string title;
        public string definitionId;
        public string instanceId;
        public int tier;
        public bool isPublic;
        public bool isHealing;
    }

    [Serializable] private class OwnerInventoryView
    {
        public ulong ownerClientId;
        public int participantId;
        public int week;
        public int currentHp;
        public int maxHp;
        public ItemView[] slots;
    }

    [Header("Top Status Bar")]
    [SerializeField] private TopStatusBar topStatusBar;

    private BunkerSession session;
    private LobbyParticipantRegistry registry;
    private ServerCardDealer dealer;
    private BunkerInventoryModel serverModel;
    private BunkerHealthModel serverHealth;
    private bool initializationAttempted;

    public bool IsServerInventoryReady => IsSpawned && IsServer &&
        serverModel != null && serverModel.IsInitialized &&
        serverHealth != null && serverHealth.IsInitialized;

    private void Awake()
    {
        session = GetComponent<BunkerSession>();
        registry = GetComponent<LobbyParticipantRegistry>();
        dealer = GetComponent<ServerCardDealer>();
        ResetLocalUI();
    }

    public override void OnNetworkSpawn()
    {
        serverModel = null;
        serverHealth = null;
        initializationAttempted = false;

        ResetLocalUI();

    }

    private void Update()
    {
        if (!IsSpawned ||
            !IsServer ||
            initializationAttempted ||
            !dealer.ServerHandsDelivered)
        {
            return;
        }

        if (session.Phase == BunkerPhase.Lobby ||
            session.Phase == BunkerPhase.Preparing)
        {
            return;
        }

        initializationAttempted = true;

        try
        {
            if (!registry.TryGetServerSnapshot(out var participants) ||
                participants.Length != LobbyParticipantRegistry.TotalParticipants)
            {
                throw new InvalidOperationException(
                    $"Нужны {LobbyParticipantRegistry.TotalParticipants} записей персонажей.");
            }

            var pendingInventory = new BunkerInventoryModel();
            var pendingHealth = new BunkerHealthModel();
            int humans = 0;
            int bots = 0;

            foreach (var participant in participants)
            {
                if (!dealer.TryGetStartingItemsSnapshot(
                        participant.ParticipantId, out var items) ||
                    items.Length != BunkerInventoryModel.SlotCount ||
                    items[0] == null ||
                    items[1] == null)
                {
                    throw new InvalidOperationException(
                        "Нет двух стартовых предметов персонажа.");
                }

                if (!dealer.TryGetStartingHealthSnapshot(
                        participant.ParticipantId, out int initialHp))
                {
                    throw new InvalidOperationException(
                        "Нет сохранённого начального HP персонажа.");
                }

                pendingInventory.AddStartingInventory(
                    participant.ParticipantId, items[0], items[1]);

                pendingHealth.AddStartingHealth(
                    participant.ParticipantId, initialHp);

                if (participant.Kind ==
                    LobbyParticipantRegistry.ParticipantKind.Human)
                {
                    humans++;
                }
                else
                {
                    bots++;
                }
            }

            if (humans < 1 || humans > LobbyParticipantRegistry.MaximumHumans ||
                bots < LobbyParticipantRegistry.MinimumBots || bots > LobbyParticipantRegistry.MaximumBots)
            {
                throw new InvalidOperationException(
                    "Неверное соотношение людей и ботов.");
            }

            pendingInventory.CompleteInitialization();
            pendingHealth.CompleteInitialization();

            serverModel = pendingInventory;
            serverHealth = pendingHealth;

            ServerRefreshOwnerViews();
            dealer.ServerRefreshCardViews();

            Debug.Log(
                $"Инвентари и HP созданы для {participants.Length} персонажей. " +
                "Два предмета каждому; HP не перебрасывалось. " +
                "Секреты не выведены.",
                this);
        }
        catch (Exception exception)
        {
            serverModel = null;
            serverHealth = null;

            Debug.LogError(
                "Инвентари и HP не подготовлены:\n" + exception.Message,
                this);
        }
    }

    public bool TryGetServerModel(out BunkerInventoryModel model)
    {
        model = IsServerInventoryReady ? serverModel : null;
        return model != null;
    }

    public bool TryGetServerHealthModel(out BunkerHealthModel health)
    {
        health = IsServerInventoryReady ? serverHealth : null;
        return health != null;
    }

    public void ServerRefreshOwnerViews()
    {
        if (!IsServerInventoryReady ||
            !registry.TryGetServerSnapshot(out var participants))
        {
            return;
        }

        var recipients = new List<ulong>();
        var messages = new List<string>();

        foreach (var participant in participants)
        {
            if (participant.Kind !=
                    LobbyParticipantRegistry.ParticipantKind.Human ||
                !participant.IsConnected ||
                !participant.OwnerClientId.HasValue ||
                !NetworkManager.ConnectedClients.ContainsKey(
                    participant.OwnerClientId.Value))
            {
                continue;
            }

            if (!serverHealth.TryGetHealth(
                    participant.ParticipantId, out int currentHp))
            {
                throw new InvalidOperationException(
                    "Не удалось прочитать HP владельца.");
            }

            var view = new OwnerInventoryView
            {
                ownerClientId = participant.OwnerClientId.Value,
                participantId = participant.ParticipantId,
                week = serverModel.Week,
                currentHp = currentHp,
                maxHp = BunkerHealthModel.MaxHp,
                slots = new ItemView[BunkerInventoryModel.SlotCount]
            };

            for (int slot = 0;
                 slot < BunkerInventoryModel.SlotCount;
                 slot++)
            {
                if (!serverModel.TryGetItem(
                        participant.ParticipantId, slot, out var item))
                {
                    throw new InvalidOperationException(
                        "Не удалось прочитать слот инвентаря.");
                }

                view.slots[slot] = item == null
                    ? new ItemView
                    {
                        title = "",
                        definitionId = "",
                        instanceId = "",
                        tier = 0
                    }
                    : new ItemView
                    {
                        title = item.Title,
                        definitionId = item.DefinitionId,
                        instanceId = item.InstanceId,
                        tier = item.Tier,
                        isPublic = item.IsPublic,
                        isHealing = item.IsHealing
                    };
            }

            recipients.Add(participant.OwnerClientId.Value);
            messages.Add(JsonUtility.ToJson(view));
        }

        for (int i = 0; i < recipients.Count; i++)
        {
            ReceiveOwnInventoryRpc(
                messages[i],
                RpcTarget.Single(recipients[i], RpcTargetUse.Temp));
        }
    }

    // Секретные предметы по-прежнему отправляются строго владельцу.
    // Старое окно "Мой инвентарь" удалено: оно больше не нужно.
    // Оставляем валидацию адресного сообщения и обновление собственного HP.
    [Rpc(SendTo.SpecifiedInParams)]
    private void ReceiveOwnInventoryRpc(
        string json, RpcParams rpcParams = default)
    {
        if (!IsClient ||
            rpcParams.Receive.SenderClientId !=
                Unity.Netcode.NetworkManager.ServerClientId)
            return;

        try
        {
            var view = JsonUtility.FromJson<OwnerInventoryView>(json);

            if (view == null ||
                view.ownerClientId != NetworkManager.LocalClientId ||
                view.participantId <= 0 ||
                view.week < 1 ||
                view.slots == null ||
                view.slots.Length != BunkerInventoryModel.SlotCount ||
                view.maxHp != BunkerHealthModel.MaxHp ||
                view.currentHp < 0 ||
                view.currentHp > view.maxHp)
            {
                throw new InvalidOperationException(
                    "Неверное адресное описание инвентаря или HP.");
            }

            var instanceIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in view.slots)
            {
                if (item == null || item.tier < 0 || item.tier > 3)
                    throw new InvalidOperationException("Неверный слот.");

                if (item.tier == 0)
                {
                    if (!string.IsNullOrEmpty(item.instanceId) ||
                        !string.IsNullOrEmpty(item.definitionId) ||
                        item.isHealing || item.isPublic)
                    {
                        throw new InvalidOperationException(
                            "Неверное описание пустого слота.");
                    }
                }
                else if (string.IsNullOrWhiteSpace(item.title) ||
                         string.IsNullOrWhiteSpace(item.definitionId) ||
                         string.IsNullOrWhiteSpace(item.instanceId) ||
                         !instanceIds.Add(item.instanceId))
                {
                    throw new InvalidOperationException(
                        "Неверный экземпляр предмета.");
                }
            }

            if (topStatusBar != null)
            {
                topStatusBar.SetWeek(view.week);
                topStatusBar.SetHealth(view.currentHp, view.maxHp);
            }
        }
        catch (Exception exception)
        {
            Debug.LogError(
                "Инвентарь владельца не обработан:\n" + exception.Message,
                this);
        }
    }

    private void ResetLocalUI()
    {
        if (topStatusBar != null)
            topStatusBar.ClearHealth();
    }

    public override void OnNetworkDespawn()
    {
        serverModel = null;
        serverHealth = null;
        initializationAttempted = false;

        ResetLocalUI();
    }

}
