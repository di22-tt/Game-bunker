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
    private NetworkSceneManager restartSceneManager;
    private string sceneName;
    private bool timersEnabled;
    private readonly Dictionary<ulong, string> restartNames = new();

    public bool IsRestarting => restarting;
    public bool IsLeaving => leaving;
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

    private void Update()
    {
        if (watchingSession && !leaving && !manager.IsListening &&
            !manager.IsClient && !manager.IsServer && !manager.ShutdownInProgress)
        {
            ReturnToMenu();
        }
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
