using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

internal sealed class LanGameDiscovery : IDisposable
{
    private const int DiscoveryPort = 7778;
    private const int HeaderSize = 5;
    private const int IdSize = 16;
    private const int QuerySize = HeaderSize + IdSize;
    private const int ReplyPrefixSize = QuerySize + IdSize + 2;
    private const int MaxNameBytes = 80;
    private const int MaxRooms = 32;
    private const double SearchInterval = 1.25;
    private const double RoomLifetime = 5;

    private static readonly byte[] QueryHeader = { (byte)'G', (byte)'B', (byte)'L', 1, 0 };
    private static readonly byte[] ReplyHeader = { (byte)'G', (byte)'B', (byte)'L', 1, 1 };
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    internal sealed class Room
    {
        public IPAddress Address { get; internal set; }
        public string Name { get; internal set; }
        public int Players { get; internal set; }
        public int Capacity { get; internal set; }
        public bool IsFull => Players >= Capacity;
        internal double LastSeen;
        internal double AddressLastSeen;
    }

    private readonly Dictionary<Guid, Room> rooms = new();
    private readonly List<Guid> expired = new();
    private readonly List<IPEndPoint> searchTargets = new();
    private readonly byte[] incoming = new byte[256];
    private readonly byte[] query = new byte[QuerySize];
    private readonly byte[] reply = new byte[ReplyPrefixSize + MaxNameBytes];
    private Socket hostSocket;
    private Socket searchSocket;
    private EndPoint sender = new IPEndPoint(IPAddress.Any, 0);
    private bool hosting;
    private int replyLength;
    private string hostName;
    private double nextSearch;
    private double nextInterfaceRefresh;

    public IEnumerable<Room> Rooms => rooms.Values;
    public int Revision { get; private set; }

    public void StartHosting()
    {
        if (hosting)
            return;

        hosting = true;
        ReplyHeader.CopyTo(reply, 0);
        Guid.NewGuid().ToByteArray().CopyTo(reply, QuerySize);
        hostName = null;
        try
        {
            hostSocket = OpenSocket(DiscoveryPort, false);
        }
        catch (SocketException error)
        {
            UnityEngine.Debug.LogWarning($"Поиск по Wi-Fi недоступен для этого хоста ({error.SocketErrorCode}).");
        }
    }

    public void StopHosting()
    {
        hostSocket?.Dispose();
        hostSocket = null;
        hosting = false;
    }

    public void UpdateHost(string name, int players, int capacity)
    {
        if (hostSocket == null)
            return;

        if (hostName != name)
        {
            hostName = name;
            replyLength = ReplyPrefixSize + Encoding.UTF8.GetBytes(name, 0, name.Length, reply, ReplyPrefixSize);
        }

        reply[ReplyPrefixSize - 2] = (byte)Math.Min(players, capacity);
        reply[ReplyPrefixSize - 1] = (byte)capacity;
        for (int i = 0; i < MaxRooms && TryReceive(hostSocket, out int size); i++)
        {
            if (size != QuerySize || !Matches(incoming, QueryHeader, HeaderSize))
                continue;

            Buffer.BlockCopy(incoming, HeaderSize, reply, HeaderSize, IdSize);
            Send(hostSocket, reply, replyLength, sender);
        }
    }

    public bool StartSearch()
    {
        StopSearch();
        try
        {
            searchSocket = OpenSocket(0, true);
        }
        catch (SocketException)
        {
            return false;
        }

        QueryHeader.CopyTo(query, 0);
        Guid.NewGuid().ToByteArray().CopyTo(query, HeaderSize);
        nextInterfaceRefresh = nextSearch = 0;
        return true;
    }

    public void StopSearch()
    {
        searchSocket?.Dispose();
        searchSocket = null;
        rooms.Clear();
        Revision++;
    }

    public void UpdateSearch(double time)
    {
        if (searchSocket == null)
            return;

        if (time >= nextInterfaceRefresh)
        {
            RefreshSearchTargets();
            nextInterfaceRefresh = time + RoomLifetime;
        }

        if (time >= nextSearch)
        {
            foreach (IPEndPoint target in searchTargets)
                Send(searchSocket, query, query.Length, target);
            nextSearch = time + SearchInterval;
        }

        for (int i = 0; i < MaxRooms && TryReceive(searchSocket, out int size); i++)
        {
            if (sender is IPEndPoint endpoint && endpoint.Port == DiscoveryPort)
                ReadRoom(endpoint.Address, size, time);
        }

        expired.Clear();
        foreach (var room in rooms)
        {
            if (time - room.Value.LastSeen >= RoomLifetime)
                expired.Add(room.Key);
        }

        foreach (Guid id in expired)
        {
            rooms.Remove(id);
            Revision++;
        }
    }

    private void ReadRoom(IPAddress address, int size, double time)
    {
        if (size <= ReplyPrefixSize || size > reply.Length ||
            !Matches(incoming, ReplyHeader, HeaderSize) || !Matches(incoming, query, IdSize, HeaderSize))
            return;

        int players = incoming[ReplyPrefixSize - 2];
        int capacity = incoming[ReplyPrefixSize - 1];
        if (players < 1 || players > capacity || capacity > LobbyParticipantRegistry.TotalParticipants)
            return;

        string name;
        try
        {
            name = Utf8.GetString(incoming, ReplyPrefixSize, size - ReplyPrefixSize);
        }
        catch (DecoderFallbackException)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(name) || name.Length > 20)
            return;
        foreach (char character in name)
        {
            if (char.IsControl(character) || character == '<' || character == '>')
                return;
        }

        var id = new Guid(new ReadOnlySpan<byte>(incoming, QuerySize, IdSize));
        if (!rooms.TryGetValue(id, out Room room))
        {
            if (rooms.Count >= MaxRooms)
                return;

            room = new Room { Address = address };
            rooms.Add(id, room);
        }

        // Prefer the first reachable address when the host has several interfaces.
        bool addressChanged = !room.Address.Equals(address) &&
            time - room.AddressLastSeen >= 2 * SearchInterval;
        if (addressChanged)
            room.Address = address;
        if (room.Address.Equals(address))
            room.AddressLastSeen = time;

        room.LastSeen = time;
        if (!addressChanged && room.Name == name && room.Players == players && room.Capacity == capacity)
            return;

        room.Name = name;
        room.Players = players;
        room.Capacity = capacity;
        Revision++;
    }

    private void RefreshSearchTargets()
    {
        searchTargets.Clear();
        searchTargets.Add(new IPEndPoint(IPAddress.Broadcast, DiscoveryPort));
        try
        {
            foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    adapter.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                    continue;

                foreach (UnicastIPAddressInformation ip in adapter.GetIPProperties().UnicastAddresses)
                {
                    if (ip.Address.AddressFamily != AddressFamily.InterNetwork || ip.IPv4Mask == null)
                        continue;

                    byte[] address = ip.Address.GetAddressBytes();
                    byte[] mask = ip.IPv4Mask.GetAddressBytes();
                    if (mask[3] >= 254 || (mask[0] | mask[1] | mask[2] | mask[3]) == 0)
                        continue;

                    for (int i = 0; i < address.Length; i++)
                        address[i] |= (byte)~mask[i];
                    var target = new IPEndPoint(new IPAddress(address), DiscoveryPort);
                    if (!searchTargets.Contains(target))
                        searchTargets.Add(target);
                }
            }
        }
        catch (NetworkInformationException)
        {
            // Limited broadcast remains available if interface enumeration fails.
        }
        catch (NotSupportedException)
        {
            // Some runtimes do not expose interface properties.
        }
    }

    private static Socket OpenSocket(int port, bool broadcast)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.Blocking = false;
            if (broadcast)
                socket.EnableBroadcast = true;
            socket.Bind(new IPEndPoint(IPAddress.Any, port));
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private bool TryReceive(Socket socket, out int size)
    {
        try
        {
            if (socket.Poll(0, SelectMode.SelectRead))
            {
                size = socket.ReceiveFrom(incoming, ref sender);
                return true;
            }
        }
        catch (SocketException)
        {
            // Failed reads are retried on the next frame.
        }

        size = 0;
        return false;
    }

    private static void Send(Socket socket, byte[] payload, int length, EndPoint destination)
    {
        try
        {
            socket.SendTo(payload, 0, length, SocketFlags.None, destination);
        }
        catch (SocketException)
        {
            // An interface or peer can go offline between broadcasts. Retry on the next scan.
        }
    }

    private static bool Matches(byte[] left, byte[] right, int count, int start = 0)
    {
        for (int i = start; i < start + count; i++)
        {
            if (left[i] != right[i])
                return false;
        }
        return true;
    }

    public void Dispose()
    {
        StopSearch();
        StopHosting();
    }
}
