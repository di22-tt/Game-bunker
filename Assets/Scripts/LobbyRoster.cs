// SOLO-01 r2 — серверный доступ к зарегистрированным никам
using System.Collections.Generic;
using System.Text;
using TMPro;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

public class LobbyRoster : NetworkBehaviour
{
    [Header("UI")]
    [SerializeField] private TMP_InputField nicknameInput;
    [SerializeField] private TMP_Text playersListText;
    [SerializeField] private Button readyButton;
    [SerializeField] private TMP_Text readyButtonText;

    [Header("Start UI")]
    [SerializeField] private Button startGameButton;
    [SerializeField] private TMP_Text startConditionsText;

    public string LocalNickname { get; private set; }

    private readonly Dictionary<ulong, string> nicknames = new();
    private NetworkList<ulong> readyPlayers;

    private NetworkVariable<FixedString4096Bytes> rosterText = new(
        new FixedString4096Bytes("Нет подключения"),
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private BunkerSession session;
    private NetworkManager subscribedManager;

    private bool InLobby => session != null && !session.HasStarted;

    private void Awake()
    {
        session = GetComponent<BunkerSession>();
        readyPlayers = new NetworkList<ulong>();

        if (playersListText != null)
        {
            playersListText.richText = false;
            playersListText.fontSizeMax = playersListText.fontSize;
            playersListText.enableAutoSizing = true;
        }

        if (readyButton != null)
            readyButton.onClick.AddListener(RequestReadyChange);

        if (startGameButton != null)
            startGameButton.onClick.AddListener(RequestStartGame);

        UpdateReadyButton();
        UpdateStartControls();
    }

    private void Update()
    {
        UpdateReadyButton();
        UpdateStartControls();
    }

    public bool TryGetServerNickname(ulong clientId, out string nickname)
    {
        nickname = "";

        if (!IsSpawned || !IsServer)
            return false;

        if (!nicknames.TryGetValue(clientId, out string stored) ||
            string.IsNullOrWhiteSpace(stored))
            return false;

        nickname = stored;
        return true;
    }

    public override void OnNetworkSpawn()
    {
        rosterText.OnValueChanged += OnRosterChanged;
        readyPlayers.OnListChanged += OnReadyListChanged;

        if (IsServer)
        {
            nicknames.Clear();
            readyPlayers.Clear();
            PublishRoster();

            subscribedManager = NetworkManager;
            subscribedManager.OnClientDisconnectCallback += OnClientDisconnected;
        }

        ShowRoster(rosterText.Value);
        UpdateReadyButton();
        UpdateStartControls();

        if (IsClient)
        {
            if (nicknameInput == null)
            {
                Debug.LogError("В LobbyRoster не назначен Nickname Input.", this);
                return;
            }

            string requested = nicknameInput.text.Trim();
            if (NetworkManager.TryGetComponent<BunkerFinaleNavigation>(out var navigation) &&
                IsNicknameValid(navigation.LocalNicknameBeforeReload))
            {
                requested = navigation.LocalNicknameBeforeReload;
            }

            LocalNickname = IsNicknameValid(requested)
                ? requested : $"Игрок {NetworkManager.LocalClientId}";
            RegisterNicknameRpc(requested);
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RegisterNicknameRpc(
        string requestedNickname,
        RpcParams rpcParams = default)
    {
        if (!InLobby)
            return;

        ulong senderId = rpcParams.Receive.SenderClientId;

        if (!NetworkManager.ConnectedClients.ContainsKey(senderId) ||
            nicknames.ContainsKey(senderId))
            return;

        string nickname = (requestedNickname ?? "").Trim();

        if (!IsNicknameValid(nickname))
            nickname = $"Игрок {senderId}";

        if (nicknames.Count >= LobbyParticipantRegistry.MaximumHumans)
            return;

        nicknames.Add(senderId, nickname);

        if (readyPlayers.Contains(senderId))
            readyPlayers.Remove(senderId);

        PublishRoster();
    }

#if BUNKER_TEST_MODE
    public void StartTestGame()
    {
        if (!IsSpawned || !IsHost || !InLobby)
            return;

        LobbyParticipantRegistry registry =
            GetComponent<LobbyParticipantRegistry>();

        if (registry == null)
        {
            Debug.LogError("Тестовый запуск: отсутствует реестр участников.", this);
            return;
        }

        int seatsToFill = LobbyParticipantRegistry.TotalParticipants - NetworkManager.ConnectedClientsIds.Count;
        while (registry.BotCount < seatsToFill)
        {
            if (!registry.TryChangeBotCount(1, out string reason))
            {
                Debug.LogError("Тестовый запуск: " + reason, this);
                return;
            }
        }

        ulong localId = NetworkManager.LocalClientId;
        if (nicknames.ContainsKey(localId) && !readyPlayers.Contains(localId))
        {
            readyPlayers.Add(localId);
            PublishRoster();
        }

        Invoke(nameof(StartTestGameAfterRosterUpdate), 0.15f);
    }

    private void StartTestGameAfterRosterUpdate()
    {
        if (session == null || !session.TryStartFromHost())
            Debug.LogError("Тестовый запуск: обычный старт игры не прошёл.", this);
    }

#endif

    private void RequestReadyChange()
    {
        if (IsSpawned && IsClient && InLobby)
            ToggleReadyRpc();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void ToggleReadyRpc(RpcParams rpcParams = default)
    {
        if (!InLobby)
            return;

        ulong id = rpcParams.Receive.SenderClientId;

        if (!NetworkManager.ConnectedClients.ContainsKey(id) ||
            !nicknames.ContainsKey(id))
            return;

        if (readyPlayers.Contains(id))
            readyPlayers.Remove(id);
        else
            readyPlayers.Add(id);

        PublishRoster();
    }

    public bool PrepareRestartRoster(IReadOnlyDictionary<ulong, string> previousNames)
    {
        if (!IsSpawned || !IsHost || !InLobby)
            return false;

        var registry = GetComponent<LobbyParticipantRegistry>();
        if (registry == null)
            return false;

        int requiredBots = LobbyParticipantRegistry.TotalParticipants - NetworkManager.ConnectedClientsIds.Count;
        while (registry.BotCount < requiredBots)
        {
            if (!registry.TryChangeBotCount(1, out string reason))
            {
                Debug.LogWarning($"Новая партия не запущена: {reason}", this);
                return false;
            }
        }

        nicknames.Clear();
        readyPlayers.Clear();
        foreach (ulong id in NetworkManager.ConnectedClientsIds)
        {
            nicknames[id] = previousNames.TryGetValue(id, out string name)
                ? name : $"Игрок {id}";
            readyPlayers.Add(id);
        }

        PublishRoster();
        return true;
    }

    public bool CanStartGame(out string reason)
    {
        if (!IsSpawned || !IsServer)
        {
            reason = "Запуск доступен только хосту.";
            return false;
        }

        if (session == null)
        {
            reason = "На LobbyState отсутствует BunkerSession.";
            return false;
        }

        if (!InLobby)
        {
            reason = "Партия уже запускается или идёт.";
            return false;
        }

        var registry = GetComponent<LobbyParticipantRegistry>();

        if (registry == null)
        {
            reason = "Нет реестра персонажей.";
            return false;
        }

        if (!registry.TryValidateServerComposition(out int humans, out reason))
            return false;

        var approval = NetworkManager.GetComponent<LobbyConnectionApproval>();

        if (approval != null && approval.ReservedHumanCount != humans)
        {
            reason = "Ожидаем завершения одобренных подключений.";
            return false;
        }

        if (nicknames.Count != humans)
        {
            reason = "Ожидаем регистрацию всех участников.";
            return false;
        }

        int ready = 0;

        foreach (ulong id in NetworkManager.ConnectedClientsIds)
        {
            if (!nicknames.ContainsKey(id))
            {
                reason = "Ожидаем регистрацию всех участников.";
                return false;
            }

            if (readyPlayers.Contains(id))
                ready++;
        }

        if (ready != humans)
        {
            reason = $"Ожидаем готовность: {ready}/{humans}.";
            return false;
        }

        reason =
            $"Все готовы. Состав: {humans} чел. + {registry.BotCount} ботов. Можно начинать.";

        return true;
    }

    private void RequestStartGame()
    {
        if (session == null)
        {
            Debug.LogError("На LobbyState отсутствует BunkerSession.", this);
            return;
        }

        session.TryStartFromHost();
    }

    private void UpdateStartControls()
    {
        bool connected = IsSpawned && IsClient;
        bool show = connected && IsHost && InLobby;

        if (startGameButton != null)
        {
            if (startGameButton.gameObject.activeSelf != show)
                startGameButton.gameObject.SetActive(show);

            startGameButton.interactable = show && CanStartGame(out _);
        }

        if (startConditionsText == null)
            return;

        if (!connected)
        {
            startConditionsText.text = "Ожидание подключения";
        }
        else if (!InLobby)
        {
            startConditionsText.text = "Партия запущена. Состав зафиксирован.";
        }
        else if (!IsHost)
        {
            startConditionsText.text =
                "После готовности подключённых людей партию запускает хост.";
        }
        else
        {
            bool ready = CanStartGame(out string reason);
            startConditionsText.text = ready ? session.EconomyStartError ?? reason : reason;
        }
    }

    private bool IsNicknameValid(string nickname)
    {
        if (string.IsNullOrWhiteSpace(nickname) || nickname.Length > 20)
            return false;

        foreach (char c in nickname)
            if (char.IsControl(c) || c == '<' || c == '>')
                return false;

        return true;
    }

    internal void ServerRestoreNickname(ulong client, ulong former)
    {
        string nickname = nicknames.Remove(former, out string stored) ? stored : $"Игрок {client}";
        nicknames[client] = nickname;
        RestoreNicknameRpc(nickname, RpcTarget.Single(client, RpcTargetUse.Temp));
        PublishRoster();
    }

    internal void ServerRemoveNickname(ulong client)
    {
        nicknames.Remove(client);
        PublishRoster();
    }

    [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
    private void RestoreNicknameRpc(string nickname, RpcParams rpcParams = default)
    {
        if (IsClient && rpcParams.Receive.SenderClientId == Unity.Netcode.NetworkManager.ServerClientId)
            LocalNickname = nickname;
    }

    private void OnClientDisconnected(ulong id)
    {
        if (readyPlayers.Contains(id))
            readyPlayers.Remove(id);

        if (InLobby)
            nicknames.Remove(id);

        PublishRoster();
    }

    private void PublishRoster()
    {
        var text = new StringBuilder();

        text.AppendLine($"Людей зарегистрировано: {nicknames.Count} (максимум {LobbyParticipantRegistry.MaximumHumans})");
        text.AppendLine();

        var ids = new List<ulong>(nicknames.Keys);
        ids.Sort();

        foreach (ulong id in ids)
        {
            text.Append(nicknames[id]);

            if (id == Unity.Netcode.NetworkManager.ServerClientId)
                text.Append(" (хост)");

            text.Append(" — ");
            text.AppendLine(readyPlayers.Contains(id) ? "Готов" : "Не готов");
        }

        text.AppendLine();
        text.Append($"Готовы: {readyPlayers.Count}/{nicknames.Count}");

        rosterText.Value = new FixedString4096Bytes(text.ToString());
    }

    private void OnRosterChanged(
        FixedString4096Bytes oldValue,
        FixedString4096Bytes newValue)
    {
        ShowRoster(newValue);
    }

    private void OnReadyListChanged(NetworkListEvent<ulong> change)
    {
        UpdateReadyButton();
        UpdateStartControls();
    }

    private void ShowRoster(FixedString4096Bytes value)
    {
        if (playersListText != null)
            playersListText.text = value.ToString();
    }

    private void UpdateReadyButton()
    {
        bool connected = IsSpawned && IsClient;
        bool ready = connected &&
            readyPlayers != null &&
            readyPlayers.Contains(NetworkManager.LocalClientId);

        if (readyButtonText != null)
        {
            readyButtonText.text = !connected
                ? "Войдите в лобби"
                : !InLobby
                    ? "Партия началась"
                    : ready
                        ? "Готов — отменить"
                        : "Не готов — нажми";

            readyButtonText.color = connected
                ? Color.white
                : new Color(.75f, .75f, .75f, 1f);
        }

        if (readyButton == null)
            return;

        readyButton.transition = Selectable.Transition.ColorTint;

        if (readyButton.targetGraphic != null)
            readyButton.targetGraphic.color = Color.white;

        Color normal = ready
            ? new Color(.12f, .55f, .32f, 1f)
            : new Color(.28f, .33f, .40f, 1f);

        ColorBlock colors = readyButton.colors;
        colors.normalColor = normal;
        colors.highlightedColor = Color.Lerp(normal, Color.white, .15f);
        colors.pressedColor = Color.Lerp(normal, Color.black, .22f);
        colors.selectedColor = normal;
        colors.disabledColor = new Color(.22f, .24f, .27f, 1f);
        colors.colorMultiplier = 1f;
        colors.fadeDuration = .1f;

        readyButton.colors = colors;
        readyButton.interactable = connected && InLobby;
    }

    public override void OnNetworkDespawn()
    {
        rosterText.OnValueChanged -= OnRosterChanged;
        readyPlayers.OnListChanged -= OnReadyListChanged;

        if (subscribedManager != null)
            subscribedManager.OnClientDisconnectCallback -= OnClientDisconnected;

        subscribedManager = null;
        nicknames.Clear();

        if (playersListText != null)
            playersListText.text = "Нет подключения";

        if (readyButton != null)
            readyButton.interactable = false;

        if (readyButtonText != null)
        {
            readyButtonText.text = "Войдите в лобби";
            readyButtonText.color = new Color(.75f, .75f, .75f, 1f);
        }

        if (startGameButton != null)
        {
            startGameButton.interactable = false;
            startGameButton.gameObject.SetActive(false);
        }

        if (startConditionsText != null)
            startConditionsText.text = "Ожидание подключения";
    }

    public override void OnDestroy()
    {
        if (readyButton != null)
            readyButton.onClick.RemoveListener(RequestReadyChange);

        if (startGameButton != null)
            startGameButton.onClick.RemoveListener(RequestStartGame);

        if (subscribedManager != null)
            subscribedManager.OnClientDisconnectCallback -= OnClientDisconnected;

        base.OnDestroy();
    }
}
