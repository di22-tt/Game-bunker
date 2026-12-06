using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[DefaultExecutionOrder(100)]
public sealed class BunkerGameplayView : MonoBehaviour
{
    [Header("Session")]
    [SerializeField] private BunkerSession session;

    [Header("Gameplay Panels")]
    [SerializeField] private GameObject participantsPanel;
    [SerializeField] private GameObject feedPanel;
    [SerializeField] private GameObject bottomCardsPanel;

    private const float FadeDuration = 0.65f;
    private const float StageInterval = 0.90f;

    private GameObject lobbyPanel;
    private CardScreenView cardScreen;
    private TopStatusBar topBar;
    private CanvasGroup topGroup;
    private CanvasGroup feedGroup;
    private CanvasGroup bottomGroup;
    private CanvasGroup participantsGroup;
    private readonly List<CanvasGroup> remainingParticipantsGroups = new();
    private bool enteredGameplay;
    private bool lobbyHiddenForGame;
    private int revealAfterFrame = -1;
    private float revealElapsed;

    private void Awake()
    {
        if (session == null)
            session = GetComponent<BunkerSession>();

        if (session == null || participantsPanel == null ||
            feedPanel == null || bottomCardsPanel == null)
        {
            Debug.LogError("BunkerGameplayView: проверьте ссылки на игровые панели.", this);
            return;
        }

        Transform canvas = bottomCardsPanel.transform.parent;
        var top = canvas.Find("TopBar");
        var lobby = canvas.Find("LobbyPanel");
        cardScreen = session.GetComponent<CardScreenView>();
        var phases = participantsPanel.transform.Find(
            "ParticipantsScrollView/Viewport/Content/PhasesBlock");
        if (top == null || !top.TryGetComponent(out topBar) || phases == null ||
            lobby == null || cardScreen == null)
        {
            Debug.LogError("BunkerGameplayView: проверьте TopBar, LobbyPanel, PhasesBlock и CardScreenView в Lobby.", this);
            return;
        }

        lobbyPanel = lobby.gameObject;
        topGroup = GetCanvasGroup(top);
        topBar.BindEconomy(session);
        feedGroup = GetCanvasGroup(feedPanel.transform);
        bottomGroup = GetCanvasGroup(bottomCardsPanel.transform);
        participantsGroup = GetCanvasGroup(participantsPanel.transform);

        foreach (Transform child in phases.parent)
        {
            if (child != phases)
                remainingParticipantsGroups.Add(GetCanvasGroup(child));
        }
    }

    private void OnEnable() => RefreshVisibility();

    private void LateUpdate() => RefreshVisibility();

    private void OnDisable()
    {
        SetPanelActive(participantsPanel, false);
        SetPanelActive(feedPanel, false);
        SetPanelActive(bottomCardsPanel, false);

        if (enteredGameplay && topBar != null)
            SetPanelActive(topBar.gameObject, false);

        ResetReveal();
    }

    private void RefreshVisibility()
    {
        if (session == null)
            return;

        bool connected = session.IsSpawned && session.IsClient;
        BunkerPhase phase = session.Phase;
        bool gameplay = connected &&
            (phase == BunkerPhase.CardStudy ||
             phase == BunkerPhase.RoundOneEvent ||
             phase == BunkerPhase.BetweenWeeks);

        if (topGroup != null)
        {
            if (connected && (phase == BunkerPhase.Preparing || gameplay))
            {
                SetPanelActive(lobbyPanel, false);
                lobbyHiddenForGame = true;
            }
            else if (lobbyHiddenForGame)
            {
                if (connected && phase == BunkerPhase.Lobby)
                    SetPanelActive(lobbyPanel, true);

                lobbyHiddenForGame = false;
            }

            if (gameplay)
            {
                if (!enteredGameplay)
                {
                    enteredGameplay = true;

                    // Панели раскладываются в Canvas, пока они прозрачны.
                    ApplyReveal(0f, false);
                    topBar.SetWeek(session.CurrentWeek);
                }

                if (phase != BunkerPhase.CardStudy)
                    ApplyReveal(float.PositiveInfinity, true);
                else
                    RefreshStudyReveal();
            }
            else if (enteredGameplay)
            {
                SetPanelActive(topBar.gameObject, false);
                ResetReveal();
            }
        }

        SetPanelActive(participantsPanel, gameplay);
        SetPanelActive(feedPanel, gameplay);
        SetPanelActive(bottomCardsPanel, gameplay);
    }

    private void RefreshStudyReveal()
    {
        // Карты могут прийти до фазы CardStudy или после неё.
        if (!cardScreen.HasPayload)
            return;

        if (revealAfterFrame < 0)
            revealAfterFrame = Time.frameCount + 2;

        if (Time.frameCount < revealAfterFrame)
            return;

        const float totalDuration = 3 * StageInterval + FadeDuration;
        if (revealElapsed >= totalDuration)
            return;

        // Длинный кадр не должен пропускать появление целой панели.
        revealElapsed = Mathf.Min(totalDuration,
            revealElapsed + Mathf.Min(Time.unscaledDeltaTime, 0.05f));
        ApplyReveal(revealElapsed, revealElapsed >= totalDuration);
    }

    private void ApplyReveal(float elapsed, bool interactive)
    {
        SetGroup(topGroup, Fade(elapsed, 0), interactive);
        SetGroup(participantsGroup, Fade(elapsed, 1), interactive);
        SetGroup(feedGroup, Fade(elapsed, 2), interactive);
        SetGroup(bottomGroup, Fade(elapsed, 3), interactive);

        foreach (CanvasGroup group in remainingParticipantsGroups)
            SetGroup(group, interactive ? 1f : 0f, interactive);
    }

    private void ResetReveal()
    {
        enteredGameplay = false;
        revealAfterFrame = -1;
        revealElapsed = 0f;
    }

    private static CanvasGroup GetCanvasGroup(Transform target)
    {
        if (target.TryGetComponent<CanvasGroup>(out var group))
            return group;

        return target.gameObject.AddComponent<CanvasGroup>();
    }

    private static float Fade(float elapsed, int stage)
    {
        return Mathf.SmoothStep(0f, 1f, (elapsed - stage * StageInterval) / FadeDuration);
    }

    private static void SetGroup(CanvasGroup group, float alpha, bool interactive)
    {
        if (group.alpha != alpha)
            group.alpha = alpha;
        if (group.interactable != interactive)
            group.interactable = interactive;
        if (group.blocksRaycasts != interactive)
            group.blocksRaycasts = interactive;
    }

    private static void SetPanelActive(GameObject panel, bool active)
    {
        if (panel != null && panel.activeSelf != active)
            panel.SetActive(active);
    }
}
