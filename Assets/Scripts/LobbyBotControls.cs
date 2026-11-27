// SOLO-01 r1
using TMPro;
using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(LobbyParticipantRegistry))]
[RequireComponent(typeof(BunkerSession))]
public class LobbyBotControls : MonoBehaviour
{
    [SerializeField] private GameObject controlsPanel;
    [SerializeField] private Button minusButton;
    [SerializeField] private Button plusButton;
    [SerializeField] private TMP_Text countText;
    private LobbyParticipantRegistry registry;
    private BunkerSession session;
    private bool configured;

    private void Awake()
    {
        registry = GetComponent<LobbyParticipantRegistry>();
        session = GetComponent<BunkerSession>();
        configured = controlsPanel != null && minusButton != null && plusButton != null && countText != null &&
            !transform.IsChildOf(controlsPanel.transform);
        if (!configured)
        { Debug.LogError("LobbyBotControls: назначьте панель, две кнопки и текст. Компонент должен быть на LobbyState, вне UI-панели.", this); return; }
        minusButton.onClick.AddListener(RemoveBot);
        plusButton.onClick.AddListener(AddBot);
        countText.richText = false;
        Refresh();
    }
    private void Update() { if (configured) Refresh(); }
    private void Refresh()
    {
        bool show = registry.IsSpawned && registry.IsClient && !session.HasStarted;
        if (controlsPanel.activeSelf != show) controlsPanel.SetActive(show);
        if (!show) return;
        minusButton.interactable = registry.CanChangeBotCount(-1, out _);
        plusButton.interactable = registry.CanChangeBotCount(1, out _);
        countText.text = $"Боты: {registry.BotCount} · Люди: {registry.HumanCount}/{registry.HumanCapacity}" +
            (registry.IsHost ? "" : " · меняет хост");
    }
    private void RemoveBot() { Change(-1); }
    private void AddBot() { Change(1); }
    private void Change(int delta)
    {
        if (!registry.TryChangeBotCount(delta, out string reason)) Debug.LogWarning(reason, this);
        Refresh();
    }
    private void OnDestroy()
    {
        if (!configured) return;
        if (minusButton != null) minusButton.onClick.RemoveListener(RemoveBot);
        if (plusButton != null) plusButton.onClick.RemoveListener(AddBot);
    }
}
