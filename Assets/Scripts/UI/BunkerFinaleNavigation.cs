using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

public sealed class BunkerFinaleNavigation : MonoBehaviour
{
    private NetworkManager manager;
    private bool watchingSession;
    private bool leaving;
    private bool restarting;
    private bool canReconnect;
    private bool hostClosed;
    private bool recovering;
    private bool retrying;
    private byte[] reconnectKey;
    private double reconnectDeadline;
    private NetworkSceneManager restartSceneManager;
    private string sceneName;
    private bool timersEnabled;
    private readonly Dictionary<ulong, string> restartNames = new();

    public bool IsRestarting => restarting;
    public bool IsLeaving => leaving;
    internal bool IsRecovering => recovering;
    internal bool IsRetrying => retrying;
    internal string ReconnectStatus { get; private set; }
    public string LocalNicknameBeforeReload { get; private set; }

    public static BunkerFinaleNavigation Get(NetworkManager manager)
    {
        var navigation = manager.GetComponent<BunkerFinaleNavigation>();
        if (navigation == null)
            navigation = manager.gameObject.AddComponent<BunkerFinaleNavigation>();
        navigation.manager = manager;
        return navigation;
    }

    public void WatchSession()
    {
        var roster = FindAnyObjectByType<LobbyRoster>();
        LocalNicknameBeforeReload = roster != null ? roster.LocalNickname : null;

        DontDestroyOnLoad(manager.gameObject);
        watchingSession = true;
    }

    internal void ObserveConnection(BunkerSession session, RoundOneResultController results)
    {
        if (hostClosed || manager.IsHost || !manager.IsConnectedClient || session == null || !session.HasStarted)
            return;

        if (results != null && results.HasLocalFinale)
        {
            canReconnect = false;
            return;
        }

        if (reconnectKey == null && manager.NetworkConfig.ConnectionData?.Length == 16)
            reconnectKey = (byte[])manager.NetworkConfig.ConnectionData.Clone();
        canReconnect = reconnectKey != null;
    }

    private void Update()
    {
        if (!watchingSession || leaving)
            return;

        bool offline = !manager.IsListening && !manager.IsClient &&
            !manager.IsServer && !manager.ShutdownInProgress;
        if (retrying)
        {
            if (offline)
            {
                retrying = false;
                ReconnectStatus = string.IsNullOrWhiteSpace(manager.DisconnectReason)
                    ? "Не удалось связаться с хостом. Можно попробовать ещё раз."
                    : manager.DisconnectReason;
            }
            else if (!manager.ShutdownInProgress && Time.realtimeSinceStartupAsDouble >= reconnectDeadline)
            {
                manager.Shutdown();
            }
            return;
        }

        if (!offline || recovering)
            return;

        if (canReconnect)
        {
            recovering = true;
            ReconnectStatus = "Связь с хостом потеряна. Попробуйте вернуться в эту партию.";
        }
        else
        {
            ReturnToMenu();
        }
    }

    internal void RetryConnection()
    {
        if (!recovering || retrying || leaving || manager.ShutdownInProgress || manager.IsListening)
            return;

        manager.NetworkConfig.ConnectionData = (byte[])reconnectKey.Clone();
        retrying = manager.StartClient();
        reconnectDeadline = Time.realtimeSinceStartupAsDouble + 20;
        ReconnectStatus = retrying ? "Восстанавливаем подключение…" : "Не удалось запустить подключение.";
    }

    internal void MarkRestored()
    {
        retrying = recovering = false;
        ReconnectStatus = null;
    }

    internal void MarkHostClosed()
    {
        hostClosed = true;
        canReconnect = false;
        MarkRestored();
    }

    public void ReturnToMenu()
    {
        if (leaving || restarting)
            return;

        leaving = true;
        StartCoroutine(LeaveSession(quit: false));
    }

    public void QuitGame()
    {
        if (leaving)
            return;

        leaving = true;
        ClearRestart();
        StartCoroutine(LeaveSession(quit: true));
    }

    private IEnumerator LeaveSession(bool quit)
    {
        string lobby = SceneManager.GetActiveScene().name;
        if (manager.IsHost && !manager.ShutdownInProgress)
        {
            var session = FindAnyObjectByType<BunkerSession>();
            if (session != null && session.HasStarted)
            {
                session.ServerNotifyClosing();
                yield return new WaitForSecondsRealtime(0.15f);
            }
        }

        if (!manager.ShutdownInProgress &&
            (manager.IsListening || manager.IsServer || manager.IsClient))
            manager.Shutdown();

        yield return null;
        while (manager.ShutdownInProgress || manager.IsListening ||
               manager.IsServer || manager.IsClient)
            yield return null;

        if (quit)
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
            yield break;
        }

        // Сцена содержит собственный NetworkManager. Удаляем завершённый
        // экземпляр перед загрузкой, чтобы он не пережил новую сцену.
        Destroy(manager.gameObject);
        SceneManager.LoadSceneAsync(lobby, LoadSceneMode.Single);
    }

    public bool Restart(LobbyRoster roster, bool useTimers)
    {
        if (!manager.IsHost || leaving || restarting || roster == null ||
            manager.ShutdownInProgress || manager.SceneManager == null)
            return false;

        restartNames.Clear();
        foreach (ulong id in manager.ConnectedClientsIds)
        {
            if (roster.TryGetServerNickname(id, out string nickname))
                restartNames.Add(id, nickname);
        }

        timersEnabled = useTimers;
        sceneName = roster.gameObject.scene.name;
        restarting = true;
        restartSceneManager = manager.SceneManager;
        restartSceneManager.OnSceneEvent += OnRestartSceneEvent;
        var status = restartSceneManager.LoadScene(sceneName, LoadSceneMode.Single);
        if (status == SceneEventProgressStatus.Started)
            return true;

        ClearRestart();
        Debug.LogWarning($"Не удалось перезагрузить сцену для новой партии: {status}.", this);
        return false;
    }

    private void OnRestartSceneEvent(SceneEvent sceneEvent)
    {
        if (sceneEvent.SceneEventType == SceneEventType.LoadEventCompleted &&
            sceneEvent.SceneName == sceneName)
        {
            restartSceneManager.OnSceneEvent -= OnRestartSceneEvent;
            StartCoroutine(StartFreshParty(
                sceneEvent.ClientsThatTimedOut != null && sceneEvent.ClientsThatTimedOut.Count > 0));
        }
    }

    private IEnumerator StartFreshParty(bool clientsTimedOut)
    {
        yield return null;
        if (!manager.IsHost || manager.ShutdownInProgress)
        {
            ClearRestart();
            yield break;
        }

        var session = FindAnyObjectByType<BunkerSession>();
        var roster = session != null ? session.GetComponent<LobbyRoster>() : null;
        if (!clientsTimedOut && roster != null)
        {
            session.SetPlayerTimersEnabled(timersEnabled);
            if (roster.PrepareRestartRoster(restartNames) && session.TryStartFromHost())
            {
                ClearRestart();
                yield break;
            }
        }

        ClearRestart();
        Debug.LogWarning("Новая партия не запустилась. Возвращаем группу в меню.", this);
        ReturnToMenu();
    }

    private void ClearRestart()
    {
        if (restartSceneManager != null)
            restartSceneManager.OnSceneEvent -= OnRestartSceneEvent;
        restartSceneManager = null;
        restartNames.Clear();
        restarting = false;
    }

    private void OnDestroy()
    {
        ClearRestart();
    }
}
