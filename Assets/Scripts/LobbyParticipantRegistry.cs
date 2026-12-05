// SOLO-01 r1
using System;
using System.Collections.Generic;
using TMPro;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

public class LobbyParticipantRegistry : NetworkBehaviour
{
    public const int TotalParticipants = 8;
    public const int MaximumHumans = TotalParticipants;
    public const int MinimumBots = 0;
    public const int MaximumBots = TotalParticipants - 1;

    [Header("UI")]
    [SerializeField] private TMP_Text compositionText;
    public enum ParticipantKind { Human, Bot }

    public sealed class ParticipantRecord
    {
        public int ParticipantId { get; }
        public ParticipantKind Kind { get; internal set; }
        public ulong? OwnerClientId { get; internal set; }
        public bool IsConnected { get; internal set; }
        public ParticipantRecord(int id, ParticipantKind kind, ulong? owner)
        {
            ParticipantId = id;
            Kind = kind;
            OwnerClientId = owner;
            IsConnected = kind == ParticipantKind.Human;
        }
    }

    private readonly Dictionary<int, ParticipantRecord> participants = new();
    private readonly Dictionary<ulong, int> humanParticipantIds = new();
    private readonly Dictionary<int, string> botNames = new();

    [Serializable]
    private sealed class BotNamesConfig
    {
        public string[] names;
    }

    private static readonly string[] FallbackBotNames =
    {
        "Марк", "Соня", "Профессор Пельмень", "Вадимыч", "Лера",
        "Гриша", "Тётя Зина", "Даня", "Капитан Очевидность", "Мира"
    };
    private NetworkVariable<int> botCount = new(MinimumBots,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private NetworkVariable<int> humanCount = new(0,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private NetworkVariable<FixedString512Bytes> composition = new(
        new FixedString512Bytes("Ожидание подключения"),
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private NetworkManager subscribedManager;
    private BunkerSession session;
    public int ServerRevision { get; private set; }
    public int BotCount => IsSpawned ? botCount.Value : MinimumBots;
    public int HumanCount => IsSpawned ? humanCount.Value : 0;
    public int HumanCapacity => TotalParticipants - BotCount;

    private void Awake() { session = GetComponent<BunkerSession>(); }

    public bool TryGetServerSnapshot(out ParticipantRecord[] snapshot)
    {
        snapshot = Array.Empty<ParticipantRecord>();
        if (!IsSpawned || !IsServer) return false;
        var records = new List<ParticipantRecord>(participants.Values);
        records.Sort((a, b) => a.ParticipantId.CompareTo(b.ParticipantId));
        snapshot = records.ToArray();
        return true;
    }

    // Имена создаются только на сервере и закрепляются за ParticipantId
    // на всю текущую сетевую сессию. Клиентам передаётся лишь готовое имя
    // через существующую публичную панель/ленту.
    public bool TryGetServerBotName(int participantId, out string nickname)
    {
        nickname = null;
        if (!IsSpawned || !IsServer || session == null ||
            !session.HasStarted ||
            !participants.TryGetValue(participantId, out var record) ||
            record.Kind != ParticipantKind.Bot)
            return false;

        if (!botNames.ContainsKey(participantId))
            AssignBotNames();

        return botNames.TryGetValue(participantId, out nickname);
    }

    private void AssignBotNames()
    {
        if (botNames.Count > 0)
            return;

        var roster = GetComponent<LobbyRoster>();
        if (roster == null ||
            !TryGetServerSnapshot(out var snapshot) ||
            snapshot.Length != TotalParticipants)
            return;

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var botIds = new List<int>();
        foreach (var participant in snapshot)
        {
            if (participant.Kind == ParticipantKind.Bot)
            {
                botIds.Add(participant.ParticipantId);
                continue;
            }

            if (!participant.OwnerClientId.HasValue ||
                !roster.TryGetServerNickname(participant.OwnerClientId.Value,
                    out string humanName))
                return; // Дождаться регистрации всех человеческих ников.

            used.Add(humanName.Trim());
        }

        var pool = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        TextAsset asset = Resources.Load<TextAsset>("BotNames");
        if (asset != null)
        {
            try
            {
                var config = JsonUtility.FromJson<BotNamesConfig>(asset.text);
                if (config != null && config.names != null)
                {
                    foreach (string rawName in config.names)
                    {
                        string name = (rawName ?? "").Trim();
                        if (name.Length > 0 && name.Length <= 32 &&
                            seen.Add(name) && !used.Contains(name))
                            pool.Add(name);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning(
                    "BOT-NAMES-01: ошибка чтения BotNames.json: " +
                    ex.Message, this);
            }
        }
        else
        {
            Debug.LogWarning(
                "BOT-NAMES-01: Resources/BotNames.json не найден, " +
                "используются запасные имена.", this);
        }

        foreach (string fallback in FallbackBotNames)
            if (seen.Add(fallback) && !used.Contains(fallback))
                pool.Add(fallback);

        // Перемешиваем на сервере, без изменения общей игровой случайности
        // правил; результат живёт в локальном состоянии реестра.
        for (int i = pool.Count - 1; i > 0; i--)
        {
            int j = UnityEngine.Random.Range(0, i + 1);
            (pool[i], pool[j]) = (pool[j], pool[i]);
        }

        foreach (int id in botIds)
        {
            string chosen;
            if (pool.Count > 0)
            {
                chosen = pool[pool.Count - 1];
                pool.RemoveAt(pool.Count - 1);
            }
            else
            {
                chosen = "Бот " + id;
                while (used.Contains(chosen))
                    chosen += "_";
            }
            botNames.Add(id, chosen);
            used.Add(chosen);
        }

        Debug.Log("BOT-NAMES-01: назначены имена " +
            botNames.Count + " ботам (без публикации служебных ID).", this);
    }

    public bool TryValidateServerComposition(out int humans, out string reason)
    {
        humans = 0;
        reason = "";
        if (!IsSpawned || !IsServer)
        { reason = "Состав доступен только на запущенном хосте."; return false; }
        if (participants.Count != TotalParticipants)
        { reason = $"Нужно {TotalParticipants} персонажей. Сейчас: {participants.Count}/{TotalParticipants}. Добавьте ботов или подключите людей."; return false; }
        int bots = 0;
        var owners = new HashSet<ulong>();
        foreach (var p in participants.Values)
        {
            if (p.Kind == ParticipantKind.Bot)
            {
                if (p.OwnerClientId.HasValue)
                { reason = "У бота не должно быть сетевого владельца."; return false; }
                bots++;
                continue;
            }
            humans++;
            if (!p.IsConnected || !p.OwnerClientId.HasValue ||
                !NetworkManager.ConnectedClients.ContainsKey(p.OwnerClientId.Value) ||
                !owners.Add(p.OwnerClientId.Value))
            { reason = "Не все человеческие персонажи имеют уникального подключённого владельца."; return false; }
        }
        if (humans < 1 || humans > MaximumHumans || bots < MinimumBots || bots > MaximumBots ||
            humans + bots != TotalParticipants || bots != BotCount || humans != HumanCount ||
            humans != NetworkManager.ConnectedClientsIds.Count)
        { reason = $"Нужен хотя бы один человек и всего {TotalParticipants} персонажей."; return false; }
        return true;
    }

    public bool CanChangeBotCount(int delta, out string reason)
    {
        reason = "";
        if (!IsSpawned || !IsHost || session == null || session.HasStarted)
        { reason = "Количество ботов меняет только хост до старта."; return false; }
        if (delta != -1 && delta != 1)
        { reason = "Допустимое изменение: -1 или +1."; return false; }
        int target = BotCount + delta;
        if (target < MinimumBots || target > MaximumBots)
        { reason = $"Допустимо от {MinimumBots} до {MaximumBots} ботов."; return false; }
        int reservedHumans = humanParticipantIds.Count;
        var approval = NetworkManager.GetComponent<LobbyConnectionApproval>();
        if (approval != null) reservedHumans = Math.Max(reservedHumans, approval.ReservedHumanCount);
        if (target + reservedHumans > TotalParticipants)
        { reason = "Место уже занято человеком или одобренным подключением."; return false; }
        return true;
    }

    public bool TryChangeBotCount(int delta, out string reason)
    {
        if (!CanChangeBotCount(delta, out reason)) return false;
        if (delta > 0)
        {
            int id = FindFreeId();
            if (id < 0) { reason = "Нет свободного места."; return false; }
            participants.Add(id, new ParticipantRecord(id, ParticipantKind.Bot, null));
        }
        else
        {
            int removeId = -1;
            foreach (var p in participants.Values)
                if (p.Kind == ParticipantKind.Bot && p.ParticipantId > removeId) removeId = p.ParticipantId;
            if (removeId < 0) { reason = "Бот для удаления не найден."; return false; }
            participants.Remove(removeId);
        }
        botCount.Value += delta;
        ServerRevision++;
        PublishComposition();
        return true;
    }

    public override void OnNetworkSpawn()
    {
        composition.OnValueChanged += OnCompositionChanged;
        if (compositionText == null) Debug.LogError("Не назначено поле Composition Text.", this);
        if (IsServer)
        {
            participants.Clear(); humanParticipantIds.Clear(); botNames.Clear(); ServerRevision = 0;
            botCount.Value = MinimumBots; humanCount.Value = 0;
            subscribedManager = NetworkManager;
            subscribedManager.OnClientConnectedCallback += OnClientConnected;
            subscribedManager.OnClientDisconnectCallback += OnClientDisconnected;
            foreach (ulong id in subscribedManager.ConnectedClientsIds) AddHuman(id);
            PublishComposition();
        }
        ShowComposition(composition.Value);
    }

    private int FindFreeId()
    {
        for (int id = 1; id <= TotalParticipants; id++)
            if (!participants.ContainsKey(id)) return id;
        return -1;
    }

    private bool AddHuman(ulong clientId)
    {
        if (humanParticipantIds.ContainsKey(clientId)) return true;
        int id = FindFreeId();
        if (humanParticipantIds.Count >= HumanCapacity || humanParticipantIds.Count >= MaximumHumans || id < 0)
        { Debug.LogWarning("Нет свободного места для человеческого персонажа.", this); return false; }
        participants.Add(id, new ParticipantRecord(id, ParticipantKind.Human, clientId));
        humanParticipantIds.Add(clientId, id);
        humanCount.Value = humanParticipantIds.Count;
        ServerRevision++;
        return true;
    }

    internal bool ServerHasDisconnectedOwner(ulong clientId) =>
        TryGetDisconnectedOwner(clientId, out _);

    private bool TryGetDisconnectedOwner(ulong clientId, out ParticipantRecord participant)
    {
        participant = null;
        return IsSpawned && IsServer && humanParticipantIds.TryGetValue(clientId, out int id) &&
            participants.TryGetValue(id, out participant) && !participant.IsConnected;
    }

    private void OnClientConnected(ulong clientId)
    {
        if (!IsServer)
            return;

        if (session != null && session.HasStarted)
        {
            var approval = NetworkManager.GetComponent<LobbyConnectionApproval>();
            if (session.CanRestoreConnection && approval != null &&
                approval.TryGetReturningOwner(clientId, out ulong former) &&
                TryGetDisconnectedOwner(former, out var participant))
            {
                humanParticipantIds.Remove(former);
                humanParticipantIds.Add(clientId, participant.ParticipantId);
                participant.OwnerClientId = clientId;
                participant.IsConnected = true;
                approval.CompleteReturn(clientId, former);
                PublishComposition();
                session.RestoreParticipant(clientId, former, participant.ParticipantId);
                return;
            }
        }
        else if (AddHuman(clientId))
        {
            PublishComposition();
            return;
        }

        if (clientId != Unity.Netcode.NetworkManager.ServerClientId)
            NetworkManager.DisconnectClient(clientId, "Место больше недоступно.");
    }

    internal bool ServerReplaceWithBot(ulong former, string nickname, out int participantId)
    {
        participantId = 0;
        if (!TryGetDisconnectedOwner(former, out var participant))
            return false;

        AssignBotNames();
        participantId = participant.ParticipantId;
        participant.OwnerClientId = null;
        participant.Kind = ParticipantKind.Bot;
        humanParticipantIds.Remove(former);
        botNames[participantId] = nickname;
        humanCount.Value--;
        botCount.Value++;
        PublishComposition();
        return true;
    }

    private void OnClientDisconnected(ulong clientId)
    {
        if (!IsServer || !humanParticipantIds.TryGetValue(clientId, out int id)) return;
        if (session != null && session.HasStarted)
        {
            participants[id].IsConnected = false;
            session.MarkParticipantDisconnected(clientId);
            Debug.Log($"Персонаж #{id} сохранён: статус «отключён».", this);
        }
        else
        {
            humanParticipantIds.Remove(clientId); participants.Remove(id);
            humanCount.Value = humanParticipantIds.Count;
            ServerRevision++;
        }
        PublishComposition();
    }

    private void PublishComposition()
    {
        int bots = 0, connected = 0;
        foreach (var p in participants.Values)
            if (p.Kind == ParticipantKind.Bot) bots++; else if (p.IsConnected) connected++;
        composition.Value = new FixedString512Bytes(
            "СОСТАВ\n\n" +
            $"Людей подключено: {connected}/{HumanCapacity}\n" +
            $"Персонажей людей: {humanParticipantIds.Count}\nБотов: {bots}\n" +
            $"Всего персонажей: {participants.Count}/{TotalParticipants}\n\n" +
            $"Постоянных мест в бункере: {BunkerSession.FinalSurvivorTarget}");
    }

    [ContextMenu("Print Server Participants")]
    private void PrintServerParticipants()
    {
        if (!TryGetServerSnapshot(out var records)) return;
        foreach (var p in records)
            Debug.Log($"ParticipantId {p.ParticipantId}: {p.Kind}, подключён: {p.IsConnected}.", this);
    }
    private void OnCompositionChanged(FixedString512Bytes oldValue, FixedString512Bytes newValue) { ShowComposition(newValue); }
    private void ShowComposition(FixedString512Bytes value) { if (compositionText != null) compositionText.text = value.ToString(); }
    private void Unsubscribe()
    {
        if (subscribedManager == null) return;
        subscribedManager.OnClientConnectedCallback -= OnClientConnected;
        subscribedManager.OnClientDisconnectCallback -= OnClientDisconnected;
        subscribedManager = null;
    }
    public override void OnNetworkDespawn()
    {
        composition.OnValueChanged -= OnCompositionChanged; Unsubscribe();
        participants.Clear(); humanParticipantIds.Clear(); botNames.Clear(); ServerRevision = 0;
        if (compositionText != null) compositionText.text = "Ожидание подключения";
    }
    public override void OnDestroy() { Unsubscribe(); base.OnDestroy(); }
}
