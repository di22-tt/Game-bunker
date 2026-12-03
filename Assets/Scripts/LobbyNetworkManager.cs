using System.Net;
using System.Net.Sockets;
using TMPro;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.UI;

public class LobbyNetworkManager : MonoBehaviour
{
    [Header("Screens")]
    public GameObject connectionPanel;
    public GameObject lobbyPanel;

    [Header("UI")]
    public TMP_InputField hostIpInput;
    public TMP_InputField nicknameInput;
    public Button hostButton;
    public Button clientButton;

    [Header("Network")]
    public UnityTransport transport;

    private const ushort Port = 7777;
    private const int DisconnectTimeoutMs = 6000;

    private NetworkManager manager;
    private BunkerSession session;
    private LobbyRoster roster;
    private LobbyParticipantRegistry participants;
    private BunkerFinaleNavigation navigation;
    private LanGameDiscovery discovery;
    private LanGameBrowser browser;
    private bool initialized;
    private bool controlsLocked;
    private bool lobbyVisible;
#if BUNKER_TEST_MODE
    private bool testModeRequested;
    private Button testButton;
#endif

    private void Start()
    {
        manager = NetworkManager.Singleton;
        if (manager != null)
            transport = manager.GetComponent<UnityTransport>();

        if (manager == null ||
            transport == null ||
            connectionPanel == null ||
            lobbyPanel == null ||
            hostIpInput == null ||
            nicknameInput == null ||
            hostButton == null ||
            clientButton == null)
        {
            Debug.LogError(
                "Не заполнены ссылки LobbyNetworkManager " +
                "или отсутствует NetworkManager."
            );

            return;
        }

        transport.DisconnectTimeoutMS = DisconnectTimeoutMs;
        hostButton.onClick.AddListener(StartHost);
        clientButton.onClick.AddListener(StartClient);
        gameObject.AddComponent<BunkerGameMenu>().Initialize(manager,
            (RectTransform)connectionPanel.transform, clientButton, nicknameInput.textComponent.font);
        navigation = BunkerFinaleNavigation.Get(manager);
        session = FindAnyObjectByType<BunkerSession>();
        if (session != null)
        {
            roster = session.GetComponent<LobbyRoster>();
            participants = session.GetComponent<LobbyParticipantRegistry>();
        }

        discovery = new LanGameDiscovery();
        browser = gameObject.AddComponent<LanGameBrowser>();
        browser.Initialize(discovery, (RectTransform)connectionPanel.transform, hostIpInput, clientButton);
#if BUNKER_TEST_MODE
        CreateTestButton();
#endif

        manager.OnClientConnectedCallback += OnClientConnected;
        manager.OnClientDisconnectCallback += OnClientDisconnected;

        initialized = true;

        SetConnectionControlsLocked(IsNetworkActive());
        ShowLobby(manager.IsConnectedClient);
    }

    private void Update()
    {
        if (!initialized || manager == null)
            return;

        bool networkActive = IsNetworkActive();

        if (networkActive != controlsLocked)
        {
            SetConnectionControlsLocked(networkActive);
        }

        if (lobbyVisible && !networkActive)
        {
            ShowLobby(false);
        }

        UpdateLanHosting();
    }

    private void UpdateLanHosting()
    {
        if (!manager.IsHost || !manager.IsListening || manager.ShutdownInProgress ||
            navigation.IsLeaving || navigation.IsRestarting ||
            session == null || !session.IsSpawned || session.HasStarted ||
            roster == null || participants == null)
        {
            discovery.StopHosting();
            return;
        }

        if (participants.HumanCount == 0 ||
            !roster.TryGetServerNickname(NetworkManager.ServerClientId, out string hostName))
            return;

        discovery.StartHosting();
        discovery.UpdateHost(hostName, participants.HumanCount, participants.HumanCapacity);
    }

    private bool IsNetworkActive()
    {
        return manager.IsListening ||
               manager.IsClient ||
               manager.IsServer;
    }

    private void ShowLobby(bool show)
    {
        lobbyVisible = show;

        connectionPanel.SetActive(!show);
        lobbyPanel.SetActive(show);
    }

    private void SetConnectionControlsLocked(bool locked)
    {
        controlsLocked = locked;

        hostButton.interactable = !locked;
        clientButton.interactable = !locked;
        hostIpInput.interactable = !locked;
        nicknameInput.interactable = !locked;
        browser.SetConnectionLocked(locked);
    }

    private bool HasValidNickname()
    {
        string nickname = nicknameInput.text.Trim();

        if (string.IsNullOrWhiteSpace(nickname) ||
            nickname.Length > 20)
        {
            Debug.LogWarning(
                "Введите ник длиной от 1 до 20 символов."
            );

            return false;
        }

        foreach (char character in nickname)
        {
            if (char.IsControl(character) ||
                character == '<' ||
                character == '>')
            {
                Debug.LogWarning(
                    "Ник не должен содержать переносы строк, " +
                    "служебные символы или знаки < и >."
                );

                return false;
            }
        }

        nicknameInput.text = nickname;
        return true;
    }

#if BUNKER_TEST_MODE
    private void CreateTestButton()
    {
        if (connectionPanel == null || testButton != null)
            return;

        var objectRoot = new GameObject(
            "TestButton",
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(Image),
            typeof(Button));
        objectRoot.transform.SetParent(connectionPanel.transform, false);

        RectTransform rect = objectRoot.GetComponent<RectTransform>();
        rect.anchorMin = new Vector2(0.5f, 0f);
        rect.anchorMax = new Vector2(0.5f, 0f);
        rect.pivot = new Vector2(0.5f, 0f);
        rect.anchoredPosition = new Vector2(0f, 28f);
        rect.sizeDelta = new Vector2(240f, 52f);

        Image image = objectRoot.GetComponent<Image>();
        image.color = new Color(0.63f, 0.59f, 0.82f, 1f);
        image.raycastTarget = true;

        testButton = objectRoot.GetComponent<Button>();
        testButton.onClick.AddListener(StartTestMode);

        var textObject = new GameObject(
            "Text",
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(TextMeshProUGUI));
        textObject.transform.SetParent(objectRoot.transform, false);

        RectTransform textRect = textObject.GetComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = Vector2.zero;
        textRect.offsetMax = Vector2.zero;

        TMP_Text label = textObject.GetComponent<TMP_Text>();
        label.text = "Тест";
        label.alignment = TextAlignmentOptions.Center;
        label.fontSize = 22f;
        label.color = new Color(0.04f, 0.03f, 0.09f, 1f);
        label.raycastTarget = false;
    }

    private void StartTestMode()
    {
        if (IsNetworkActive())
            return;

        testModeRequested = true;
        nicknameInput.text = "тест";
        StartHost();
    }

#endif

    private void StartHost()
    {
        if (IsNetworkActive())
        {
            Debug.LogWarning("Сеть уже запущена.");
            return;
        }

        if (!HasValidNickname())
            return;

        SetConnectionControlsLocked(true);

        transport.SetConnectionData(
            "127.0.0.1",
            Port,
            "0.0.0.0"
        );

        manager.NetworkConfig.ConnectionData = System.Array.Empty<byte>();
        if (manager.StartHost())
        {
            Debug.Log(
                $"Хост запущен. Порт: {Port}. " +
                "Другие игроки подключаются по IP Wi-Fi хоста."
            );
        }
        else
        {
            SetConnectionControlsLocked(false);
            ShowLobby(false);

            Debug.LogError("Не удалось запустить хост.");
        }
    }

    private void StartClient()
    {
        if (IsNetworkActive())
        {
            Debug.LogWarning("Сеть уже запущена.");
            return;
        }

        if (!HasValidNickname())
            return;

        string hostIp = hostIpInput.text.Trim();

        if (!IPAddress.TryParse(hostIp, out IPAddress address) ||
            address.AddressFamily != AddressFamily.InterNetwork)
        {
            Debug.LogWarning(
                "Введите IPv4 хоста, например 192.168.1.42."
            );

            return;
        }

        SetConnectionControlsLocked(true);

        transport.SetConnectionData(hostIp, Port);
        manager.NetworkConfig.ConnectionData = LobbyConnectionApproval.LocalReconnectKey();

        if (manager.StartClient())
        {
            Debug.Log(
                $"Попытка подключения к {hostIp}:{Port}..."
            );
        }
        else
        {
            SetConnectionControlsLocked(false);
            ShowLobby(false);

            Debug.LogError("Не удалось запустить клиент.");
        }
    }

    private void OnClientConnected(ulong clientId)
    {
        if (manager.IsServer)
        {
            Debug.Log(
                $"Подключён участник ID {clientId}. " +
                "Всего участников вместе с хостом: " +
                manager.ConnectedClientsIds.Count
            );
        }

        if (clientId == manager.LocalClientId)
        {
            ShowLobby(true);

            Debug.Log("Локальное подключение установлено.");

#if BUNKER_TEST_MODE
            if (testModeRequested)
                Invoke(nameof(PrepareTestLobby), 0.25f);
#endif
        }
    }

#if BUNKER_TEST_MODE
    private void PrepareTestLobby()
    {
        if (!testModeRequested || manager == null || !manager.IsHost)
            return;

        LobbyRoster roster = FindAnyObjectByType<LobbyRoster>();
        if (roster == null)
        {
            Debug.LogError("Тестовый запуск: отсутствует LobbyRoster.");
            return;
        }

        BunkerSession session = FindAnyObjectByType<BunkerSession>();
        if (session != null)
            session.EnableTestMode();

        roster.StartTestGame();
        testModeRequested = false;
    }

#endif

    private void OnClientDisconnected(ulong clientId)
    {
        Debug.Log($"Участник ID {clientId} отключён.");

        if (!manager.IsServer ||
            clientId == manager.LocalClientId)
        {
            ShowLobby(false);
        }
    }

    private void OnDestroy()
    {
        if (!initialized)
            return;

        discovery.Dispose();

        if (hostButton != null)
        {
            hostButton.onClick.RemoveListener(StartHost);
        }

        if (clientButton != null)
        {
            clientButton.onClick.RemoveListener(StartClient);
        }

#if BUNKER_TEST_MODE
        if (testButton != null)
            testButton.onClick.RemoveListener(StartTestMode);
#endif

        if (manager != null)
        {
            manager.OnClientConnectedCallback -= OnClientConnected;
            manager.OnClientDisconnectCallback -= OnClientDisconnected;
        }
    }
}
