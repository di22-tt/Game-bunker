// SOLO-01 r1
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

[RequireComponent(typeof(NetworkManager))]
public class LobbyConnectionApproval : MonoBehaviour
{
    private const ushort ProtocolVersion = 1;

    [SerializeField] private BunkerSession session;
    private readonly HashSet<ulong> admittedClients = new();
    private readonly Dictionary<Guid, ulong> clientsByKey = new();
    private readonly Dictionary<ulong, Guid> keysByClient = new();
    private readonly Dictionary<ulong, ulong> pendingReturns = new();

    internal static byte[] LocalReconnectKey()
    {
        const string preference = "BunkerReconnectKey";
        if (!Guid.TryParseExact(PlayerPrefs.GetString(preference), "N", out Guid key) || key == Guid.Empty)
        {
            key = Guid.NewGuid();
            PlayerPrefs.SetString(preference, key.ToString("N"));
            PlayerPrefs.Save();
        }

        return key.ToByteArray();
    }
    private NetworkManager manager;
    private bool initialized;
    public int ReservedHumanCount
    {
        get
        {
            if (manager == null || !manager.IsServer) return 0;
            var ids = new HashSet<ulong>(admittedClients);
            ids.Add(NetworkManager.ServerClientId);
            foreach (ulong id in manager.ConnectedClientsIds) ids.Add(id);
            return ids.Count;
        }
    }
    private void Awake()
    {
        manager = GetComponent<NetworkManager>();
        var current = NetworkManager.Singleton;
        if (current != null && current != manager && current.IsListening)
        {
            Destroy(gameObject);
            return;
        }
        manager.NetworkConfig.ProtocolVersion = ProtocolVersion;
        if (manager.ConnectionApprovalCallback != null)
        { Debug.LogError("Обработчик Connection Approval уже назначен. Второй не добавлен.", this); return; }
        manager.ConnectionApprovalCallback = CheckConnection;
        manager.OnClientDisconnectCallback += OnClientDisconnected;
        manager.OnServerStopped += OnServerStopped;
        initialized = true;
        if (!manager.NetworkConfig.ConnectionApproval)
            Debug.LogError("В NetworkManager выключен Connection Approval.", this);
        if (session == null) Debug.LogError("В LobbyConnectionApproval не назначено поле Session.", this);
    }
    private void CheckConnection(NetworkManager.ConnectionApprovalRequest request, NetworkManager.ConnectionApprovalResponse response)
    {
        response.Pending = false; response.CreatePlayerObject = false; response.Approved = false; response.Reason = "";
        if (manager.ShutdownInProgress) { response.Reason = "Хост закрывает сессию."; return; }
        if (TryGetComponent<BunkerFinaleNavigation>(out var navigation) && navigation.IsRestarting)
        { response.Reason = "Хост начинает новую партию."; return; }
        if (session == null)
            session = FindAnyObjectByType<BunkerSession>();
        if (session == null) { response.Reason = "Хост не готов: отсутствует компонент сессии."; return; }
        var registry = session.GetComponent<LobbyParticipantRegistry>();
        if (registry == null) { response.Reason = "Хост не готов: отсутствует реестр персонажей."; return; }
        ulong requestedId = request.ClientNetworkId;
        Guid key = request.Payload?.Length == 16 ? new Guid(request.Payload) : Guid.Empty;
        if (session.HasStarted)
        {
            if (!session.CanRestoreConnection || key == Guid.Empty ||
                !clientsByKey.TryGetValue(key, out ulong former) ||
                !registry.ServerHasDisconnectedOwner(former))
            {
                response.Reason = "В этой партии нет места для вашего возвращения.";
                return;
            }

            foreach (var pending in pendingReturns)
            {
                if (pending.Value == former)
                {
                    response.Reason = "Подключение этого игрока уже восстанавливается.";
                    return;
                }
            }

            pendingReturns.Add(requestedId, former);
            response.Approved = true;
            return;
        }

        if (key != Guid.Empty && clientsByKey.ContainsKey(key))
        {
            response.Reason = "Этот экземпляр игры уже подключён.";
            return;
        }

        admittedClients.Add(NetworkManager.ServerClientId);
        foreach (ulong id in manager.ConnectedClientsIds) admittedClients.Add(id);
        if (admittedClients.Contains(requestedId)) { response.Approved = true; return; }
        int capacity = registry.HumanCapacity;
        if (admittedClients.Count >= capacity)
        { response.Reason = $"Нет свободных мест: ботов {registry.BotCount}. Хост может убрать бота кнопкой −."; return; }
        admittedClients.Add(requestedId);
        if (requestedId != NetworkManager.ServerClientId && key != Guid.Empty)
        {
            keysByClient.Add(requestedId, key);
            clientsByKey.Add(key, requestedId);
        }

        response.Approved = true;
    }

    internal bool TryGetReturningOwner(ulong client, out ulong former) =>
        pendingReturns.TryGetValue(client, out former);

    internal void CompleteReturn(ulong client, ulong former)
    {
        pendingReturns.Remove(client);
        if (keysByClient.Remove(former, out Guid key))
        {
            keysByClient.Add(client, key);
            clientsByKey[key] = client;
        }
    }

    internal void ForgetOwner(ulong client)
    {
        if (keysByClient.Remove(client, out Guid key))
            clientsByKey.Remove(key);
    }

    private void OnClientDisconnected(ulong id)
    {
        pendingReturns.Remove(id);
        admittedClients.Remove(id);
        if (session == null || !session.HasStarted)
            ForgetOwner(id);
        if (manager != null && !manager.IsServer && !string.IsNullOrWhiteSpace(manager.DisconnectReason))
            Debug.LogWarning("Подключение завершено: " + manager.DisconnectReason, this);
    }
    private void OnServerStopped(bool wasHost)
    {
        admittedClients.Clear();
        pendingReturns.Clear();
        keysByClient.Clear();
        clientsByKey.Clear();
    }
    private void OnDestroy()
    {
        if (!initialized || manager == null) return;
        manager.ConnectionApprovalCallback -= CheckConnection;
        manager.OnClientDisconnectCallback -= OnClientDisconnected;
        manager.OnServerStopped -= OnServerStopped;
    }
}
