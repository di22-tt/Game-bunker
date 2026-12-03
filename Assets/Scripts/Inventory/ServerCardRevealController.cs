// R1-04F r4
using System;
using System.Collections.Generic;
using System.Text;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(ServerPersonalTurnQueue))]
[RequireComponent(typeof(ServerInventoryController))]
[RequireComponent(typeof(ServerCardDealer))]
[RequireComponent(typeof(LobbyParticipantRegistry))]
public class ServerCardRevealController : NetworkBehaviour
{
    [Serializable]
    private class RevealOptionsPayload
    {
        public int[] codes;
        public string[] labels;
    }

    [Header("Reveal UI")]
    [SerializeField] private GameObject revealPanel;
    [SerializeField] private Button openRevealButton;
    [SerializeField] private Button closeRevealButton;
    [SerializeField] private TMP_Dropdown revealDropdown;
    [SerializeField] private Button confirmRevealButton;
    [SerializeField] private TMP_Text revealStatusText;

    private ServerPersonalTurnQueue queue;
    private ServerInventoryController inventories;
    private ServerCardDealer dealer;
    private LobbyParticipantRegistry registry;

    private int lastOwner = int.MinValue;
    private int generation;
    private int localGeneration;
    private bool localAllowed;
    private bool bound;
    private string inventorySignature;

    private readonly List<int> localOptionCodes = new();

    private bool Configured => revealPanel != null && openRevealButton != null && closeRevealButton != null &&
        revealDropdown != null && confirmRevealButton != null && revealStatusText != null &&
        !openRevealButton.transform.IsChildOf(revealPanel.transform);

    private void Awake()
    {
        queue = GetComponent<ServerPersonalTurnQueue>();
        inventories = GetComponent<ServerInventoryController>();
        dealer = GetComponent<ServerCardDealer>();
        registry = GetComponent<LobbyParticipantRegistry>();

        if (Configured)
        {
            openRevealButton.onClick.AddListener(Open);
            closeRevealButton.onClick.AddListener(Close);
            confirmRevealButton.onClick.AddListener(RequestReveal);
            bound = true;

            revealDropdown.ClearOptions();
        }

        ResetLocal();
    }

    public override void OnNetworkSpawn()
    {
        lastOwner = int.MinValue;
        generation = 0;
        inventorySignature = null;
        ResetLocal();

        if (!Configured)
            Debug.LogError("ServerCardRevealController: назначьте шесть полей UI.", this);
    }

    private void Update()
    {
        if (!IsSpawned || !IsServer || !inventories.TryGetServerModel(out var model))
            return;

        RefreshPublicViewsIfInventoryChanged(model);

        var service = queue.ServerTradeService;
        int owner = service != null && service.IsTurnOpen ? service.TurnOwnerId : -1;

        if (owner == lastOwner)
            return;

        lastOwner = owner;
        generation++;

        if (!registry.TryGetServerSnapshot(out var participants))
            return;

        int[] optionCodes = Array.Empty<int>();
        string[] optionLabels = Array.Empty<string>();
        bool hasOptions = false;

        if (owner >= 0)
            hasOptions = dealer.TryGetRevealOptions(owner, out optionCodes, out optionLabels);

        string optionsJson = JsonUtility.ToJson(new RevealOptionsPayload
        {
            codes = optionCodes,
            labels = optionLabels
        });

        foreach (var participant in participants)
        {
            if (participant.Kind != LobbyParticipantRegistry.ParticipantKind.Human ||
                !participant.IsConnected || !participant.OwnerClientId.HasValue ||
                !NetworkManager.ConnectedClients.ContainsKey(participant.OwnerClientId.Value))
                continue;

            bool allowed = participant.ParticipantId == owner && hasOptions;

            SetOptionsRpc(
                allowed,
                generation,
                optionsJson,
                RpcTarget.Single(participant.OwnerClientId.Value, RpcTargetUse.Temp));
        }
    }

    private void RefreshPublicViewsIfInventoryChanged(BunkerInventoryModel model)
    {
        if (!registry.TryGetServerSnapshot(out var records))
            return;

        var signature = new StringBuilder();

        foreach (var participant in records)
        {
            for (int slot = 0; slot < BunkerInventoryModel.SlotCount; slot++)
            {
                model.TryGetItem(participant.ParticipantId, slot, out var item);

                signature.Append(participant.ParticipantId).Append(':').Append(slot).Append(':');

                if (item != null)
                    signature.Append(item.InstanceId).Append(':').Append(item.IsPublic);

                signature.Append(';');
            }
        }

        string value = signature.ToString();

        if (value != inventorySignature)
        {
            dealer.ServerRefreshCardViews();
            inventorySignature = value;
        }
    }

    private void Open()
    {
        if (!IsSpawned || !IsClient || !localAllowed || !Configured)
            return;

        revealStatusText.text = "Выбранная карта станет публичной. Раскрытие расходует одно личное действие и не отменяется.";
        revealPanel.SetActive(true);
        revealPanel.transform.SetAsLastSibling();
    }

    private void Close()
    {
        if (revealPanel != null)
            revealPanel.SetActive(false);
    }

    private void RequestReveal()
    {
        if (!IsSpawned || !IsClient || !localAllowed || !Configured)
            return;

        int dropdownIndex = revealDropdown.value;

        if (dropdownIndex < 0 || dropdownIndex >= localOptionCodes.Count)
        {
            revealStatusText.text = "Выберите доступную карту.";
            return;
        }

        confirmRevealButton.interactable = false;
        RevealRpc(localGeneration, localOptionCodes[dropdownIndex]);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RevealRpc(int token, int selectionCode, RpcParams rpcParams = default)
    {
        ulong client = rpcParams.Receive.SenderClientId;

        if (!IsServer || GetComponent<BunkerSession>().IsPaused ||
            !NetworkManager.ConnectedClients.ContainsKey(client) ||
            !registry.TryGetServerSnapshot(out var records))
            return;

        int actor = -1;

        foreach (var participant in records)
            if (participant.Kind == LobbyParticipantRegistry.ParticipantKind.Human &&
                participant.IsConnected && participant.OwnerClientId.HasValue &&
                participant.OwnerClientId.Value == client)
                actor = participant.ParticipantId;

        if (actor < 0)
            return;

        var service = queue.ServerTradeService;

        if (service != null)
            service.Tick();

        if (service == null || !service.IsTurnOpen || actor != service.TurnOwnerId ||
            actor != lastOwner || token != generation)
        {
            Reply(client, "Сейчас не ваш ход или запрос устарел.");
            return;
        }

        if (service.PendingOffer != null)
        {
            Reply(client, "Сначала завершите текущее предложение.");
            return;
        }

        if (!dealer.TryRevealServerCard(actor, selectionCode, out string reason))
        {
            Reply(client, string.IsNullOrEmpty(reason) ? "Это раскрытие недоступно." : reason);
            return;
        }

        inventories.ServerRefreshOwnerViews();
        dealer.ServerRefreshCardViews();
        Reply(client, "Карта раскрыта. Личное действие завершено.");
    }

    private void Reply(ulong client, string text)
    {
        ResultRpc(text, RpcTarget.Single(client, RpcTargetUse.Temp));
    }

    [Rpc(SendTo.SpecifiedInParams)]
    private void ResultRpc(string text, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != NetworkManager.ServerClientId || !Configured)
            return;

        revealStatusText.text = text;
        confirmRevealButton.interactable = localAllowed;
    }

    [Rpc(SendTo.SpecifiedInParams)]
    private void SetOptionsRpc(bool allowed, int token, string optionsJson, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != NetworkManager.ServerClientId)
            return;

        localAllowed = allowed;
        localGeneration = token;
        localOptionCodes.Clear();
        revealDropdown.ClearOptions();

        if (allowed && !string.IsNullOrEmpty(optionsJson))
        {
            var payload = JsonUtility.FromJson<RevealOptionsPayload>(optionsJson);

            if (payload != null && payload.codes != null && payload.labels != null &&
                payload.codes.Length == payload.labels.Length)
            {
                for (int i = 0; i < payload.codes.Length; i++)
                {
                    localOptionCodes.Add(payload.codes[i]);
                    revealDropdown.options.Add(new TMP_Dropdown.OptionData(payload.labels[i]));
                }
            }
        }

        revealDropdown.RefreshShownValue();

        if (openRevealButton != null)
            openRevealButton.gameObject.SetActive(allowed);

        if (confirmRevealButton != null)
            confirmRevealButton.interactable = allowed;

        if (!allowed)
            Close();
    }

    private void ResetLocal()
    {
        localAllowed = false;
        localOptionCodes.Clear();
        Close();

        if (revealDropdown != null)
        {
            revealDropdown.ClearOptions();
            revealDropdown.RefreshShownValue();
        }

        if (openRevealButton != null)
            openRevealButton.gameObject.SetActive(false);

        if (confirmRevealButton != null)
            confirmRevealButton.interactable = false;
    }

    public override void OnNetworkDespawn()
    {
        ResetLocal();
        lastOwner = int.MinValue;
        inventorySignature = null;
    }

    public override void OnDestroy()
    {
        if (bound)
        {
            if (openRevealButton != null)
                openRevealButton.onClick.RemoveListener(Open);

            if (closeRevealButton != null)
                closeRevealButton.onClick.RemoveListener(Close);

            if (confirmRevealButton != null)
                confirmRevealButton.onClick.RemoveListener(RequestReveal);
        }

        base.OnDestroy();
    }
}