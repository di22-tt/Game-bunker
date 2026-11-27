// SOLO-01 r1
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

[RequireComponent(typeof(NetworkManager))]
public class LobbyConnectionApproval : MonoBehaviour
{
    [SerializeField] private BunkerSession session;
    private readonly HashSet<ulong> admittedClients = new();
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
        if (session.HasStarted)
        { response.Reason = "Партия уже началась. Новые подключения и реконнект недоступны."; return; }
        var registry = session.GetComponent<LobbyParticipantRegistry>();
        if (registry == null) { response.Reason = "Хост не готов: отсутствует реестр персонажей."; return; }
        admittedClients.Add(NetworkManager.ServerClientId);
        foreach (ulong id in manager.ConnectedClientsIds) admittedClients.Add(id);
        ulong requestedId = request.ClientNetworkId;
        if (admittedClients.Contains(requestedId)) { response.Approved = true; return; }
        int capacity = registry.HumanCapacity;
        if (admittedClients.Count >= capacity)
        { response.Reason = $"Нет свободных мест: ботов {registry.BotCount}. Хост может убрать бота кнопкой −."; return; }
        admittedClients.Add(requestedId); response.Approved = true;
    }
    private void OnClientDisconnected(ulong id)
    {
        admittedClients.Remove(id);
        if (manager != null && !manager.IsServer && !string.IsNullOrWhiteSpace(manager.DisconnectReason))
            Debug.LogWarning("Подключение завершено: " + manager.DisconnectReason, this);
    }
    private void OnServerStopped(bool wasHost) { admittedClients.Clear(); }
    private void OnDestroy()
    {
        if (!initialized || manager == null) return;
        manager.ConnectionApprovalCallback -= CheckConnection;
        manager.OnClientDisconnectCallback -= OnClientDisconnected;
        manager.OnServerStopped -= OnServerStopped;
    }
}
