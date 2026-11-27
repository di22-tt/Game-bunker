using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

public class LobbyExitController : MonoBehaviour
{
    [Header("UI")]
    [SerializeField] private Button leaveLobbyButton;
    [SerializeField] private TMP_Text leaveLobbyButtonText;

    private bool initialized;
    private bool exitRequested;

    private void Awake()
    {
        if (leaveLobbyButton == null ||
            leaveLobbyButtonText == null)
        {
            Debug.LogError(
                "В LobbyExitController не назначены " +
                "Leave Lobby Button или Leave Lobby Button Text."
            );

            return;
        }

        leaveLobbyButton.onClick.AddListener(LeaveLobby);
        initialized = true;

        UpdateButton();
    }

    private void Update()
    {
        if (!initialized)
            return;

        NetworkManager manager = NetworkManager.Singleton;

        if (exitRequested &&
            manager != null &&
            !manager.ShutdownInProgress &&
            !IsNetworkActive(manager))
        {
            exitRequested = false;
        }

        UpdateButton();
    }

    private static bool IsNetworkActive(NetworkManager manager)
    {
        return manager.IsListening ||
               manager.IsClient ||
               manager.IsServer;
    }

    private void UpdateButton()
    {
        NetworkManager manager = NetworkManager.Singleton;

        bool stopping =
            exitRequested ||
            (manager != null && manager.ShutdownInProgress);

        bool connected =
            manager != null &&
            manager.IsConnectedClient;

        leaveLobbyButton.interactable = connected && !stopping;

        if (stopping)
        {
            leaveLobbyButtonText.text = "Отключение...";
        }
        else if (manager != null && manager.IsHost)
        {
            leaveLobbyButtonText.text = "Закрыть лобби";
        }
        else
        {
            leaveLobbyButtonText.text = "Выйти из лобби";
        }
    }

    private void LeaveLobby()
    {
        NetworkManager manager = NetworkManager.Singleton;

        if (manager == null ||
            exitRequested ||
            manager.ShutdownInProgress ||
            !manager.IsConnectedClient)
        {
            return;
        }

        bool wasHost = manager.IsHost;

        exitRequested = true;
        UpdateButton();

        Debug.Log(
            wasHost
                ? "Хост закрывает лобби. Все участники будут отключены."
                : "Локальный игрок выходит из лобби."
        );

        manager.Shutdown();
    }

    private void OnDestroy()
    {
        if (initialized && leaveLobbyButton != null)
        {
            leaveLobbyButton.onClick.RemoveListener(LeaveLobby);
        }
    }
}