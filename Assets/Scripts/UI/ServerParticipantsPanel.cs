// UI-PARTICIPANTS-NET-01 r2 — публичный статус жизни
using System;
using System.Collections.Generic;
using TMPro;
using Unity.Netcode;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(LobbyParticipantRegistry))]
[RequireComponent(typeof(LobbyRoster))]
[RequireComponent(typeof(BunkerSession))]
[RequireComponent(typeof(ServerPersonalTurnQueue))]
[RequireComponent(typeof(ServerCardDealer))]
[RequireComponent(typeof(ServerInventoryController))]
public class ServerParticipantsPanel : NetworkBehaviour
{
    [Serializable]
    private class PublicParticipantIdentity
    {
        public int participantId;
        public string nickname;
        public bool isBot;
        public bool isHost;
        public bool isConnected;
        public bool isAlive;
        public bool isExiled;
        public ulong ownerClientId;
    }

    [Serializable]
    private class PublicRosterPayload
    {
        public int currentTurnParticipantId;
        public PublicParticipantIdentity[] participants;
    }

    [Header("Participants UI")]
    [SerializeField] private RectTransform content;
    [SerializeField] private ParticipantRowView rowPrefab;

    [Header("Refresh")]
    [SerializeField, Min(0.05f)] private float refreshInterval = 0.2f;

    private LobbyParticipantRegistry registry;
    private LobbyRoster roster;
    private BunkerSession session;
    private ServerPersonalTurnQueue queue;
    private ServerCardDealer dealer;
    private ServerInventoryController inventories;
    private ServerExileVoteController exile;

    private readonly Dictionary<int, ParticipantRowView> rows = new();

    private double nextRefreshTime;
    private string lastPublishedJson;
    private bool reportedError;

    private bool Configured =>
        content != null &&
        rowPrefab != null &&
        rowPrefab.IsConfigured;

    private void Awake()
    {
        registry = GetComponent<LobbyParticipantRegistry>();
        roster = GetComponent<LobbyRoster>();
        session = GetComponent<BunkerSession>();
        queue = GetComponent<ServerPersonalTurnQueue>();
        dealer = GetComponent<ServerCardDealer>();
        inventories = GetComponent<ServerInventoryController>();
        exile = GetComponent<ServerExileVoteController>();
    }

    public override void OnNetworkSpawn()
    {
        ClearRows();

        nextRefreshTime = 0;
        lastPublishedJson = null;
        reportedError = false;

        if (!Configured)
        {
            Debug.LogError(
                "ServerParticipantsPanel: назначьте Content и настроенный Row Prefab.",
                this);
        }
    }

    private void Update()
    {
        if (!IsSpawned || !IsServer)
            return;

        if (session == null || !session.HasStarted ||
            dealer == null || !dealer.ServerHandsDelivered)
            return;

        double now = NetworkManager.ServerTime.Time;

        if (now < nextRefreshTime)
            return;

        nextRefreshTime = now + Math.Max(0.05f, refreshInterval);

        try
        {
            PublishRosterIfChanged();
        }
        catch (Exception exception)
        {
            if (reportedError)
                return;

            reportedError = true;

            Debug.LogError(
                "ServerParticipantsPanel: не удалось подготовить состав:\n" +
                exception.Message,
                this);
        }
    }

    private void PublishRosterIfChanged()
    {
        if (!registry.TryGetServerSnapshot(out var records) ||
            records.Length != LobbyParticipantRegistry.TotalParticipants ||
            inventories == null ||
            !inventories.TryGetServerHealthModel(out var health))
            return;

        var identities = new PublicParticipantIdentity[records.Length];

        for (int i = 0; i < records.Length; i++)
        {
            var record = records[i];
            bool isBot =
                record.Kind == LobbyParticipantRegistry.ParticipantKind.Bot;

            string nickname;
            ulong ownerClientId = 0;
            bool isHost = false;

            if (isBot)
            {
                if (!registry.TryGetServerBotName(
                        record.ParticipantId, out nickname))
                    return; // Подождать назначения имён на сервере.
            }
            else
            {
                if (!record.OwnerClientId.HasValue)
                {
                    throw new InvalidOperationException(
                        "У человеческого персонажа отсутствует владелец.");
                }

                ownerClientId = record.OwnerClientId.Value;

                if (!roster.TryGetServerNickname(ownerClientId, out nickname))
                {
                    throw new InvalidOperationException(
                        "Не найден зарегистрированный ник персонажа " +
                        record.ParticipantId + ".");
                }

                isHost =
                    ownerClientId == Unity.Netcode.NetworkManager.ServerClientId;
            }

            identities[i] = new PublicParticipantIdentity
            {
                participantId = record.ParticipantId,
                nickname = nickname,
                isBot = isBot,
                isHost = isHost,
                isConnected = !isBot && record.IsConnected,
                isAlive = health.IsAlive(record.ParticipantId),
                isExiled = exile != null && exile.ServerIsExiled(record.ParticipantId),
                ownerClientId = ownerClientId
            };
        }

        var turn = queue.ServerTradeService;

        int currentTurnId =
            turn != null && turn.IsTurnOpen
                ? turn.TurnOwnerId
                : -1;

        var payload = new PublicRosterPayload
        {
            currentTurnParticipantId = currentTurnId,
            participants = identities
        };

        string json = JsonUtility.ToJson(payload);

        if (json == lastPublishedJson)
            return;

        ReceiveRosterRpc(json);

        lastPublishedJson = json;
        reportedError = false;
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ReceiveRosterRpc(
        string json,
        RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId !=
            Unity.Netcode.NetworkManager.ServerClientId)
            return;

        if (!Configured)
            return;

        try
        {
            var payload = JsonUtility.FromJson<PublicRosterPayload>(json);

            if (!ValidatePayload(payload))
            {
                Debug.LogError(
                    "ServerParticipantsPanel: получено неверное описание состава.",
                    this);
                return;
            }

            ApplyRoster(payload);
        }
        catch (Exception exception)
        {
            Debug.LogError(
                "ServerParticipantsPanel: ошибка отображения состава:\n" +
                exception.Message,
                this);
        }
    }

    private static bool ValidatePayload(PublicRosterPayload payload)
    {
        if (payload == null ||
            payload.participants == null ||
            payload.participants.Length !=
                LobbyParticipantRegistry.TotalParticipants)
            return false;

        var ids = new HashSet<int>();
        bool currentTurnFound = payload.currentTurnParticipantId == -1;

        foreach (var participant in payload.participants)
        {
            if (participant == null ||
                participant.participantId <= 0 ||
                !ids.Add(participant.participantId) ||
                string.IsNullOrWhiteSpace(participant.nickname))
                return false;

            if (participant.isBot && participant.isHost)
                return false;

            if (participant.participantId ==
                payload.currentTurnParticipantId)
                currentTurnFound = true;
        }

        return currentTurnFound;
    }

    private void ApplyRoster(PublicRosterPayload payload)
    {
        foreach (var participant in payload.participants)
        {
            if (!rows.TryGetValue(
                    participant.participantId,
                    out ParticipantRowView row) ||
                row == null)
            {
                row = Instantiate(rowPrefab, content, false);
                row.name = "Participant_" + participant.participantId;
                row.gameObject.SetActive(true);
                row.ResetPublicCards();

                rows[participant.participantId] = row;
            }

            bool isOwn =
                !participant.isBot &&
                participant.ownerClientId ==
                    NetworkManager.LocalClientId;

            row.SetIdentity(
                participant.participantId,
                participant.nickname,
                isOwn,
                participant.isHost,
                participant.isBot,
                participant.isConnected,
                participant.participantId ==
                    payload.currentTurnParticipantId,
                participant.isAlive,
                participant.isExiled);

            row.transform.SetAsLastSibling();
        }
    }

    private void ClearRows()
    {
        foreach (var pair in rows)
        {
            ParticipantRowView row = pair.Value;

            if (row == null)
                continue;

            row.gameObject.SetActive(false);
            Destroy(row.gameObject);
        }

        rows.Clear();
    }

    public override void OnNetworkDespawn()
    {
        ClearRows();

        lastPublishedJson = null;
        nextRefreshTime = 0;
        reportedError = false;
    }
}