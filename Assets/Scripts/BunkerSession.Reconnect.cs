using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;

public partial class BunkerSession
{
    private struct ConnectionPause : INetworkSerializeByMemcpy
    {
        public bool Active;
        public double StartedAt;
        public double Elapsed;
        public FixedString512Bytes Names;
        public FixedString128Bytes FirstDisconnected;
    }

    private readonly NetworkVariable<ConnectionPause> connectionPause = new();
    private readonly Dictionary<ulong, double> restoringClients = new();
    private const double RestoreAckSeconds = 15;

    public bool IsPaused => IsSpawned && connectionPause.Value.Active;
    public string DisconnectedPlayers => connectionPause.Value.Names.ToString();
    internal string FirstDisconnectedPlayer => connectionPause.Value.FirstDisconnected.ToString();

    public double GameTime
    {
        get
        {
            var pause = connectionPause.Value;
            return (pause.Active ? pause.StartedAt : NetworkManager.ServerTime.Time) - pause.Elapsed;
        }
    }

    internal bool CanRestoreConnection => IsSpawned && HasStarted &&
        !GetComponent<RoundOneResultController>().ServerFinalePublished &&
        (!NetworkManager.TryGetComponent(out BunkerFinaleNavigation navigation) || !navigation.IsLeaving);

    internal void RefreshConnectionPause()
    {
        if (!IsServer || !CanRestoreConnection || NetworkManager.ShutdownInProgress)
            return;

        var registry = GetComponent<LobbyParticipantRegistry>();
        if (!registry.TryGetServerSnapshot(out var participants))
            return;

        var roster = GetComponent<LobbyRoster>();
        var missing = new List<string>();
        string firstDisconnected = null;
        foreach (var participant in participants)
        {
            if (participant.OwnerClientId is ulong owner &&
                (!participant.IsConnected || restoringClients.ContainsKey(owner)))
            {
                string name = roster.TryGetServerNickname(owner, out string nickname)
                    ? nickname : $"Игрок {participant.ParticipantId}";
                missing.Add(name);
                if (!participant.IsConnected)
                    firstDisconnected ??= name;
            }
        }

        ConnectionPause state = connectionPause.Value;
        state.FirstDisconnected = new FixedString128Bytes(firstDisconnected ?? "");
        if (missing.Count > 0)
        {
            if (!state.Active)
                state.StartedAt = NetworkManager.ServerTime.Time;

            state.Active = true;
            state.Names = new FixedString512Bytes(string.Join(", ", missing));
        }
        else if (state.Active)
        {
            state.Elapsed += NetworkManager.ServerTime.Time - state.StartedAt;
            state.Active = false;
            state.Names = default;
        }

        connectionPause.Value = state;
    }

    internal void MarkParticipantDisconnected(ulong client)
    {
        restoringClients.Remove(client);
        RefreshConnectionPause();
    }

    private void UpdateConnectionPause()
    {
        if (restoringClients.Count == 0)
            return;

        // Не держим партию на паузе из-за клиента, который не закончил восстановление.
        var expired = new List<ulong>();
        foreach (var restoring in restoringClients)
        {
            if (NetworkManager.ServerTime.Time >= restoring.Value ||
                !NetworkManager.ConnectedClients.ContainsKey(restoring.Key))
                expired.Add(restoring.Key);
        }

        foreach (ulong client in expired)
        {
            if (NetworkManager.ConnectedClients.ContainsKey(client))
                NetworkManager.DisconnectClient(client, "Подключение не успело восстановить состояние.");
            else
                restoringClients.Remove(client);
        }

        if (expired.Count > 0)
            RefreshConnectionPause();
    }

    internal void RestoreParticipant(ulong client, ulong former, int participant)
    {
        restoringClients.Remove(former);
        restoringClients[client] = NetworkManager.ServerTime.Time + RestoreAckSeconds;
        TransferReady(prologueReadyClients, former, client);
        TransferReady(studyReadyClients, former, client);
        GetComponent<LobbyRoster>().ServerRestoreNickname(client, former);
        var screen = GetComponent<RoundOneEventScreen>();
        screen.ServerRestoreClient(client, former, participant);
        GetComponent<ServerCardDealer>().ServerRestoreHand(client);
        GetComponent<BunkerChatFeed>().ServerRestoreFoodUses(client);
        GetComponent<ServerInventoryController>().ServerRefreshOwnerViews();
        GetComponent<ServerPersonalTurnQueue>().ServerRestoreTurn(client);
        GetComponent<RoundOneResultController>().ServerRestoreResult(client, former, participant);
        GetComponent<ServerExileVoteController>().ServerRestoreVote(client, participant);
        ServerRestoreSupply(client, participant);
        RefreshConnectionPause();
        FinishRestoringRpc(RpcTarget.Single(client, RpcTargetUse.Temp));
    }

    private static void TransferReady(NetworkList<ulong> ready, ulong former, ulong client)
    {
        if (ready.Contains(former))
        {
            ready.Remove(former);
            ready.Add(client);
        }
    }

    [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
    private void FinishRestoringRpc(RpcParams rpcParams = default)
    {
        if (!IsClient || rpcParams.Receive.SenderClientId != Unity.Netcode.NetworkManager.ServerClientId)
            return;

        RefreshSessionUI();
        BunkerFinaleNavigation.Get(NetworkManager).MarkRestored();
        ConfirmRestorationRpc();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void ConfirmRestorationRpc(RpcParams rpcParams = default)
    {
        if (IsServer && restoringClients.Remove(rpcParams.Receive.SenderClientId))
            RefreshConnectionPause();
    }

    internal void ServerNotifyClosing()
    {
        if (IsServer)
            HostClosingRpc();
    }

    [Rpc(SendTo.NotServer, InvokePermission = RpcInvokePermission.Server)]
    private void HostClosingRpc(RpcParams rpcParams = default)
    {
        if (IsClient && rpcParams.Receive.SenderClientId == Unity.Netcode.NetworkManager.ServerClientId)
            BunkerFinaleNavigation.Get(NetworkManager).MarkHostClosed();
    }

    internal void ReplaceDisconnectedPlayer()
    {
        if (!IsHost || !IsPaused || !CanRestoreConnection ||
            !GetComponent<LobbyParticipantRegistry>().TryGetServerSnapshot(out var participants))
            return;

        var roster = GetComponent<LobbyRoster>();
        var registry = GetComponent<LobbyParticipantRegistry>();
        foreach (var participant in participants)
        {
            if (participant.IsConnected || participant.OwnerClientId is not ulong former)
                continue;

            if (!roster.TryGetServerNickname(former, out string nickname))
                nickname = $"Игрок {participant.ParticipantId}";

            if (!registry.ServerReplaceWithBot(former, nickname, out int id))
                continue;

            NetworkManager.GetComponent<LobbyConnectionApproval>()?.ForgetOwner(former);
            roster.ServerRemoveNickname(former);
            prologueReadyClients.Remove(former);
            studyReadyClients.Remove(former);
            restoringClients.Remove(former);

            GetComponent<RoundOneEventScreen>().ServerReplaceVoter(former, id);
            GetComponent<ServerPersonalTurnQueue>().ServerReplaceTurnOwner(id);
            GetComponent<ServerExileVoteController>().ServerReplaceVoter();
            GetComponent<ServerCardDealer>().ServerRefreshCardViews();
            RefreshConnectionPause();
            return;
        }
    }
}
