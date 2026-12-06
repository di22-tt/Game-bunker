// R1-06 r8 — результат первой недели в ленте, подтверждения людей, 90 секунд
using System;
using System.Collections.Generic;
using System.Text;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(RoundOneEventScreen))]
[RequireComponent(typeof(RoundEventChanceController))]
[RequireComponent(typeof(ServerInventoryController))]
[RequireComponent(typeof(LobbyParticipantRegistry))]
public class RoundOneResultController : NetworkBehaviour
{
    [Serializable]
    private class PublicResult
    {
        public string eventTitle;
        public string optionText;
        public string outcome;
        public BunkerEventResultKind kind;
        public string narrative;
        public bool noAction;
        public bool calmWeek;
        public int week;
        public int chance;
        public int roll;
        public int damage;
        public int deaths;
        public int totalHpLost;
        public string eventStockChanges;
        public int shortageDeaths;
        public string economyDetails;
        public string[] exiles;
    }

    private const double ResultReadSeconds = 90.0;
    private const double FinaleVoteSeconds = 60.0;
    private const double FinaleDecisionDisplaySeconds = 1.5;

    [Header("Feed — существующие объекты сцены Lobby")]
    [SerializeField] private GameObject roundResultFeedEntry;
    [SerializeField] private TMP_Text roundResultText;
    [SerializeField] private Button confirmResultButton;
    [SerializeField] private TMP_Text confirmResultButtonText;
    [SerializeField] private ScrollRect feedScroll;
    [SerializeField] private RectTransform feedContent;

    [Header("Старая панель — только скрыть, не удалять")]
    [SerializeField] private GameObject resultPanel;

    private BunkerSession session;
    private RoundOneEventScreen screen;
    private RoundEventChanceController chances;
    private ServerInventoryController inventories;
    private LobbyParticipantRegistry registry;
    private BunkerEventResolutionJournal journal;
    private BunkerEventResultRecord serverRecord;
    private Dictionary<ulong, (int Lost, int Remaining)> ownerResultHealth;
    private string serverRoundSummary;
    private PublicResult localResult;
    private string localHealthSummary;
    private readonly Queue<Action<Action>> pendingPopups = new();
    private bool popupOpen;
    private int popupGeneration;
    private readonly List<PublicResult> completedResults = new();
    private readonly Dictionary<int, string> participantNames = new();
    private readonly HashSet<int> reportedExiles = new();
    private RoundOutcomePopup outcomePopup;
    private BunkerSupplyVoteView supplyPopup;
    private int queuedSupplyWeek;
    private BunkerFinalePopup finalePopup;
    private bool finalePublished;
    private readonly Dictionary<ulong, bool> finaleVotes = new();
    private double finaleVoteDeadline;
    private double finaleTransitionAt;
    private bool? finaleReplayDecision;
    private int lastFinaleVoteCount;
    private int lastFinaleVoterCount;

    private readonly HashSet<ulong> confirmedClientIds = new();
    private bool attempted;
    private bool localConfirmed;
    private double resultDeadline;
    private int lastReportedConfirmed = -1;
    private int lastReportedExpected = -1;

    private static readonly Color ResultSurface = Hex("#26213F");
    private static readonly Color ActionBlue = Hex("#44A1D7");
    private static readonly Color ActionBlueHover = Hex("#66B9E5");
    private static readonly Color TextLight = Hex("#F0EDF8");
    private static readonly Color TextDark = Hex("#020206");
    private static readonly Color SuccessAccent = Hex("#79E5CD");
    private static readonly Color FailureAccent = Hex("#FF94B7");

    public bool ServerRoundCompleted { get; private set; }
    internal bool ServerFinalePublished => finalePublished;
    public bool HasLocalFinale => finalePopup != null;
    public bool CanRequestFinaleVote => IsSpawned && IsClient && HasLocalFinale && finalePopup.CanVote;
    public BunkerEventResultRecord ServerResult =>
        IsSpawned && IsServer ? serverRecord : null;

    private bool Configured =>
        roundResultFeedEntry != null &&
        roundResultText != null &&
        confirmResultButton != null &&
        confirmResultButtonText != null &&
        feedScroll != null &&
        feedContent != null &&
        roundResultFeedEntry.transform.parent == feedContent &&
        feedScroll.content == feedContent;

    private void Awake()
    {
        session = GetComponent<BunkerSession>();
        screen = GetComponent<RoundOneEventScreen>();
        chances = GetComponent<RoundEventChanceController>();
        inventories = GetComponent<ServerInventoryController>();
        registry = GetComponent<LobbyParticipantRegistry>();

        if (confirmResultButton != null)
            confirmResultButton.onClick.AddListener(RequestConfirmResult);

        StyleResultEntry();
        ResetLocalUI();
    }

    public override void OnNetworkSpawn()
    {
        attempted = false;
        serverRecord = null;
        ownerResultHealth = null;
        serverRoundSummary = null;
        journal = IsServer
            ? new BunkerEventResolutionJournal()
            : null;
        ServerRoundCompleted = false;
        confirmedClientIds.Clear();
        resultDeadline = 0;
        lastReportedConfirmed = -1;
        lastReportedExpected = -1;

        ResetLocalUI();

        session.SupplyChanged += RefreshSupplyPopup;
        RefreshSupplyPopup();

        if (!Configured)
        {
            Debug.LogError(
                "RoundOneResultController: назначьте RoundResultFeedEntry, " +
                "RoundResultText, ConfirmResultButton, его Text (TMP), " +
                "FeedScrollView (ScrollRect) и Content (RectTransform).",
                this);
        }
    }

    private void Update()
    {
        if (!IsSpawned || !IsServer || session.IsPaused)
            return;

        if (ServerRoundCompleted && !finalePublished &&
            session.Phase == BunkerPhase.RoundOneEvent)
            TryPublishFinale();

        if (!attempted && screen.ServerHasDecision)
        {
            attempted = true;

            try
            {
                ResolveDecision();
            }
            catch (Exception exception)
            {
                Debug.LogError(
                    "Результат события не применён:\n" + exception.Message,
                    this);

                ShowErrorRpc();
            }
        }

        if (serverRecord != null &&
            !ServerRoundCompleted &&
            resultDeadline > 0)
        {
            CheckConfirmationsAndDeadline();
        }

        if (finalePublished)
            UpdateFinaleVote();
    }

    private void ResolveDecision()
    {
        if (!inventories.IsServerInventoryReady)
            throw new InvalidOperationException(
                "Инвентарь не готов.");

        string instanceKey;
        bool ok;
        bool created;
        string reason;
        BunkerEventResultRecord result;
        string eventTitle;
        string optionText;
        int chance = 0;
        int roll = 0;
        int damage = 0;

        if (!session.RoundHasEvent)
        {
            instanceKey = $"round_{session.CurrentWeek}:calm_week";
            eventTitle = "Спокойная неделя";
            optionText = "Событие не назначено";

            ok = journal.TryResolveNoAction(
                instanceKey,
                "calm_week",
                "Неделя прошла без чрезвычайного события.",
                out result,
                out created,
                out reason);
        }
        else if (screen.ServerNoAction)
        {
            var definition = screen.ServerEvent;

            if (definition == null)
                throw new InvalidOperationException(
                    "Нет события для бездействия.");

            instanceKey = $"round_{session.CurrentWeek}:" + definition.id;
            eventTitle = definition.title;
            optionText = "Бездействие";
            damage = session.RoundEventDamage;

            ok = journal.TryResolveNoAction(
                instanceKey,
                definition.id,
                "Группа не смогла согласовать решение. " +
                "Неделя завершилась провалом.",
                out result,
                out created,
                out reason);
        }
        else
        {
            var definition = screen.ServerEvent;

            if (definition == null)
                throw new InvalidOperationException(
                    "Нет события для результата.");

            int index = screen.ServerSelectedOptionIndex;

            if (index < 0 ||
                index >= definition.options.Length ||
                !chances.TryGetServerResult(index, out var snapshot) ||
                !snapshot.IsAvailable ||
                snapshot.OptionId != definition.options[index].id)
            {
                throw new InvalidOperationException(
                    "Нет допустимого зафиксированного решения.");
            }

            var option = definition.options[index];
            instanceKey = $"round_{session.CurrentWeek}:" + definition.id;
            eventTitle = definition.title;
            optionText = option.text;
            chance = snapshot.ChancePercent;

            ok = journal.TryResolveAttempt(
                instanceKey,
                definition.id,
                option.id,
                snapshot.ChancePercent,
                option.success_text,
                option.fail_text,
                () => UnityEngine.Random.Range(1, 101),
                out result,
                out created,
                out reason);

            roll = result?.Roll ?? 0;

            if (result != null &&
                result.Kind == BunkerEventResultKind.Failure)
            {
                damage = session.RoundEventDamage;
            }
        }

        if (!ok)
            throw new InvalidOperationException(reason);

        serverRecord = result;

        RememberParticipantNames();
        int deaths = ApplyRoundDamage(damage, out int totalHpLost, out var ownerHealth);
        string eventStockChanges = session.ServerRecordEconomyOutcome(screen.ServerEvent,
            screen.ServerNoAction ? -1 : screen.ServerSelectedOptionIndex,
            result.Kind == BunkerEventResultKind.Success, deaths);

        var payload = new PublicResult
        {
            eventTitle = eventTitle,
            optionText = optionText,
            kind = result.Kind,
            outcome = result.Kind == BunkerEventResultKind.Success
                ? "Успех"
                : result.Kind == BunkerEventResultKind.Failure
                    ? "Провал"
                    : session.RoundHasEvent
                        ? "Провал: решение не принято"
                        : "Спокойная неделя",
            narrative = result.Narrative,
            noAction = result.Kind == BunkerEventResultKind.NoAction,
            calmWeek = !session.RoundHasEvent,
            week = session.CurrentWeek,
            chance = chance,
            roll = roll,
            damage = damage,
            deaths = deaths,
            totalHpLost = totalHpLost,
            eventStockChanges = eventStockChanges
        };

        confirmedClientIds.Clear();
        resultDeadline = session.GameTime + ResultReadSeconds;
        lastReportedConfirmed = -1;
        lastReportedExpected = -1;
        completedResults.Add(payload);
        ownerResultHealth = ownerHealth;
        string json = JsonUtility.ToJson(payload);
        foreach (var owner in ownerHealth)
            ShowResultRpc(json, owner.Value.Lost, owner.Value.Remaining, true, false,
                RpcTarget.Single(owner.Key, RpcTargetUse.Temp));

        Debug.Log(
            damage > 0
                ? $"Неделя {session.CurrentWeek}: результат {result.Kind}. " +
                  $"Применён урон {damage} HP всем живым. " +
                  $"Погибло: {deaths}."
                : $"Неделя {session.CurrentWeek}: результат {result.Kind}. Урон не применён.",
            this);

        if (session.WeeklyEconomyEnabled && session.CurrentPublicEconomy.WeeklyFood == 0)
            FinishRoundOnServer();
    }

    private int ApplyRoundDamage(int damage, out int totalHpLost,
        out Dictionary<ulong, (int Lost, int Remaining)> ownerHealth)
    {
        if (!inventories.TryGetServerHealthModel(out var health))
            throw new InvalidOperationException("Модель здоровья не готова.");

        if (!registry.TryGetServerSnapshot(out var records))
            throw new InvalidOperationException("Нет состава участников.");

        totalHpLost = 0;
        ownerHealth = new Dictionary<ulong, (int Lost, int Remaining)>();
        int deaths = 0;
        var exile = GetComponent<ServerExileVoteController>();

        foreach (var participant in records)
        {
            int id = participant.ParticipantId;
            if (!health.TryGetHealth(id, out int before))
                throw new InvalidOperationException($"Не найдено здоровье персонажа #{id}.");

            int after = before;
            if (damage > 0 && before > 0 && (exile == null || !exile.ServerIsExiled(id)))
            {
                if (!health.TryApplyDamage(id, damage, out bool died, out string reason))
                    throw new InvalidOperationException($"Не удалось применить урон персонажу #{id}: {reason}");

                health.TryGetHealth(id, out after);
                if (died)
                {
                    deaths++;
                    Debug.Log($"Персонаж #{id} погиб после урона {damage} HP.", this);
                }
            }

            int lost = before - after;
            totalHpLost += lost;
            if (participant.OwnerClientId is ulong owner && NetworkManager.ConnectedClients.ContainsKey(owner))
                ownerHealth.Add(owner, (lost, after));
        }

        if (damage > 0)
            inventories.ServerRefreshOwnerViews();

        if (deaths > 0 && !session.WeeklyEconomyEnabled)
            session.ServerRefreshEconomy();

        return deaths;
    }

    internal void ServerRestoreResult(ulong client, ulong former, int participant)
    {
        bool confirmed = confirmedClientIds.Remove(former);
        if (confirmed)
            confirmedClientIds.Add(client);

        if (serverRecord == null || completedResults.Count == 0 ||
            ownerResultHealth == null || !ownerResultHealth.Remove(former, out var personalHealth))
            return;

        ownerResultHealth[client] = personalHealth;
        PublicResult last = completedResults[completedResults.Count - 1];
        var target = RpcTarget.Single(client, RpcTargetUse.Persistent);
        try
        {
            ShowResultRpc(JsonUtility.ToJson(last), personalHealth.Lost, personalHealth.Remaining,
                !confirmed && !ServerRoundCompleted, confirmed || ServerRoundCompleted, target);

            if (ServerRoundCompleted && serverRoundSummary != null)
                ShowRoundSummaryRpc(DescribeRoundSummary(participant), target);
            else
                UpdateConfirmationsRpc(lastReportedConfirmed, lastReportedExpected, target);
        }
        finally
        {
            target.Dispose();
        }
    }

    [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
    private void ShowResultRpc(string json, int hpLost, int hpRemaining, bool showNotice, bool confirmed,
        RpcParams rpcParams = default)
    {
        if (!FromServer(rpcParams) || !Configured)
            return;

        localResult = JsonUtility.FromJson<PublicResult>(json);
        if (localResult == null)
            return;

        string loss = hpLost > 0 ? $"Ваш персонаж потерял {hpLost} HP" : "Ваш персонаж не потерял HP";
        localHealthSummary = $"{loss}\nОсталось {hpRemaining}/{BunkerHealthModel.MaxHp} HP";
        localConfirmed = confirmed;
        roundResultText.richText = true;
        roundResultText.text = DescribeResult(localResult) +
            "\n\n<color=#C2BAD9>Ожидаем подтверждения участников.</color>";
        confirmResultButton.gameObject.SetActive(true);
        confirmResultButton.interactable = !confirmed;
        confirmResultButtonText.text = confirmed ? "Подтверждено" : "Прочитано";
        roundResultFeedEntry.SetActive(true);
        roundResultFeedEntry.transform.SetAsLastSibling();
        ScrollFeedToBottom();

        if (showNotice && !localResult.calmWeek)
            ShowEventOutcome(localResult);
    }

    private void ShowEventOutcome(PublicResult value)
    {
        bool success = value.kind == BunkerEventResultKind.Success;
        string context = value.noAction ? value.eventTitle :
            $"{value.eventTitle}\nВыбор группы — {value.optionText}";
        string body = value.narrative;
        if (!string.IsNullOrEmpty(value.eventStockChanges))
            body += $"\nЗапасы и мораль · {value.eventStockChanges}.";
        QueueOutcome(value.week, success ? "Успех" : "Провал", context, body,
            localHealthSummary, success ? SuccessAccent : FailureAccent, () =>
            {
                if (localResult?.week == value.week)
                    RequestConfirmResult();
            });
    }

    public void ShowExileOutcome(int week, string nickname, bool localPlayer)
    {
        string title = localPlayer ? "Вас изгнали" : $"Из бункера изгнали «{nickname}»";
        string body = localPlayer ? "Вы можете следить за партией в ленте."
            : "Персонаж больше не участвует в личных ходах и голосованиях.";
        QueueOutcome(week, title, null, body, null, FailureAccent);
    }

    private void QueueOutcome(int week, string title, string context, string body,
        string health, Color accent, Action acknowledge = null)
    {
        QueuePopup(closed =>
        {
            var popup = GetOutcomePopup();
            if (popup == null)
            {
                closed();
                return;
            }

            popup.Show(week, title, context, body, health, accent, () =>
            {
                acknowledge?.Invoke();
                closed();
            });
        });
    }

    internal void QueuePopup(Action<Action> present)
    {
        pendingPopups.Enqueue(present);
        ShowNextPopup();
    }

    internal void ClearPopupQueue()
    {
        popupGeneration++;
        pendingPopups.Clear();
        popupOpen = false;
        queuedSupplyWeek = 0;
        if (supplyPopup != null)
            supplyPopup.Close();
    }

    private void RefreshSupplyPopup()
    {
        var state = session.CurrentSupply;
        if (!state.IsOpen)
        {
            if (supplyPopup != null)
                supplyPopup.Close();
            return;
        }

        if (supplyPopup != null)
        {
            supplyPopup.Refresh();
            return;
        }

        if (!Configured || queuedSupplyWeek == state.Week)
            return;

        queuedSupplyWeek = state.Week;
        QueuePopup(closed =>
        {
            var canvas = roundResultText.GetComponentInParent<Canvas>(true);
            if (session.CurrentSupply.Week != state.Week || canvas == null)
            {
                closed();
                return;
            }

            var surface = roundResultFeedEntry.GetComponent<Image>();
            supplyPopup = BunkerSupplyVoteView.Create(canvas.rootCanvas, roundResultText.font,
                surface != null ? surface.sprite : null, session, state.Week, () =>
                {
                    supplyPopup = null;
                    closed();
                });
        });
    }

    private void ShowNextPopup()
    {
        if (popupOpen || !pendingPopups.TryDequeue(out var present))
            return;

        popupOpen = true;
        int generation = popupGeneration;
        present(() =>
        {
            if (generation != popupGeneration)
                return;

            popupOpen = false;
            ShowNextPopup();
        });
    }

    private RoundOutcomePopup GetOutcomePopup()
    {
        if (outcomePopup == null && roundResultText != null && roundResultFeedEntry != null)
        {
            var surface = roundResultFeedEntry.GetComponent<Image>();
            outcomePopup = RoundOutcomePopup.Create(roundResultText, surface != null ? surface.sprite : null);
        }
        return outcomePopup;
    }

    // Размеры записи обновляем здесь; прокруткой к новому блоку
    // централизованно управляет BunkerChatFeed. Обновление текста
    // результата и подтверждений больше не двигает историю.
    private void ScrollFeedToBottom()
    {
        if (!Configured || !roundResultFeedEntry.activeSelf)
            return;

        UpdateResultEntryLayout();
    }

    private void UpdateResultEntryLayout()
    {
        if (!Configured || !roundResultFeedEntry.activeSelf)
            return;

        var root = roundResultFeedEntry.GetComponent<RectTransform>();
        var layout = roundResultFeedEntry.GetComponent<LayoutElement>();
        var textRect = roundResultText.rectTransform;
        var buttonRect = confirmResultButton.GetComponent<RectTransform>();
        if (root == null || layout == null || buttonRect == null)
            return;

        float availableWidth = Mathf.Max(200f, feedContent.rect.width - 72f);
        roundResultText.textWrappingMode = TextWrappingModes.Normal;
        float textHeight = Mathf.Ceil(
            roundResultText.GetPreferredValues(
                roundResultText.text, availableWidth, 0f).y);
        textHeight = Mathf.Max(90f, textHeight + 8f);

        textRect.anchorMin = new Vector2(0f, 1f);
        textRect.anchorMax = new Vector2(1f, 1f);
        textRect.pivot = new Vector2(0.5f, 1f);
        textRect.anchoredPosition = new Vector2(0f, -14f);
        textRect.sizeDelta = new Vector2(-40f, textHeight);

        buttonRect.anchorMin = new Vector2(0.5f, 0f);
        buttonRect.anchorMax = new Vector2(0.5f, 0f);
        buttonRect.pivot = new Vector2(0.5f, 0f);
        buttonRect.anchoredPosition = new Vector2(0f, 14f);
        buttonRect.sizeDelta = new Vector2(220f, 44f);

        LayoutElement buttonLayout = confirmResultButton.GetComponent<LayoutElement>();
        if (buttonLayout == null)
            buttonLayout = confirmResultButton.gameObject.AddComponent<LayoutElement>();
        buttonLayout.preferredWidth = 220f;
        buttonLayout.minWidth = 180f;
        buttonLayout.preferredHeight = 44f;
        buttonLayout.minHeight = 44f;

        layout.preferredHeight = textHeight + 76f;
        layout.flexibleHeight = 0f;
    }

    private void RememberParticipantNames()
    {
        if (!registry.TryGetServerSnapshot(out var participants))
            return;

        var roster = GetComponent<LobbyRoster>();
        foreach (var participant in participants)
        {
            int id = participant.ParticipantId;
            if (participantNames.ContainsKey(id))
                continue;

            string name = null;
            if (participant.Kind == LobbyParticipantRegistry.ParticipantKind.Bot)
                registry.TryGetServerBotName(id, out name);
            else if (roster != null && participant.OwnerClientId.HasValue)
                roster.TryGetServerNickname(participant.OwnerClientId.Value, out name);

            if (!string.IsNullOrWhiteSpace(name))
                participantNames[id] = name.Replace("\r", " ").Replace("\n", " ");
        }
    }

    private string FinaleName(int id)
    {
        return participantNames.TryGetValue(id, out string name)
            ? name : $"Персонаж №{id}";
    }

    internal void RecordWeekExiles()
    {
        var exile = GetComponent<ServerExileVoteController>();
        if (exile == null || completedResults.Count == 0 ||
            !registry.TryGetServerSnapshot(out var participants))
            return;

        var names = new List<string>();
        foreach (var participant in participants)
        {
            int id = participant.ParticipantId;
            if (exile.ServerIsExiled(id) && reportedExiles.Add(id))
                names.Add(FinaleName(id));
        }

        if (names.Count > 0)
        {
            PublicResult week = completedResults[completedResults.Count - 1];
            var allExiles = new List<string>(week.exiles ?? Array.Empty<string>());
            allExiles.AddRange(names);
            week.exiles = allExiles.ToArray();
        }
    }

    public bool RequestFinaleVote(bool replay)
    {
        if (!CanRequestFinaleVote)
            return false;

        finalePopup.MarkVotePending();
        SubmitFinaleVoteRpc(replay);
        return true;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SubmitFinaleVoteRpc(bool replay, RpcParams rpcParams = default)
    {
        ulong sender = rpcParams.Receive.SenderClientId;
        if (!IsServer || !finalePublished || finaleReplayDecision.HasValue ||
            NetworkManager.ServerTime.Time >= finaleVoteDeadline ||
            !NetworkManager.ConnectedClients.ContainsKey(sender))
            return;

        finaleVotes.TryAdd(sender, replay);
        ConfirmFinaleVoteRpc(finaleVotes[sender], RpcTarget.Single(sender, RpcTargetUse.Temp));
    }

    [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
    private void ConfirmFinaleVoteRpc(bool replay, RpcParams rpcParams = default)
    {
        if (FromServer(rpcParams) && finalePopup != null)
            finalePopup.ConfirmVote(replay);
    }

    private void UpdateFinaleVote()
    {
        if (!IsHost || NetworkManager.ShutdownInProgress)
            return;

        double now = NetworkManager.ServerTime.Time;
        if (finaleReplayDecision is bool replay)
        {
            if (finaleTransitionAt > 0 && now >= finaleTransitionAt)
            {
                finaleTransitionAt = 0;
                var navigation = BunkerFinaleNavigation.Get(NetworkManager);
                if (!navigation.IsLeaving &&
                    (!replay || !navigation.Restart(GetComponent<LobbyRoster>(), session.PlayerTimersEnabled)))
                    navigation.ReturnToMenu();
            }
            return;
        }

        int connected = NetworkManager.ConnectedClientsIds.Count;
        int votes = 0;
        int replayVotes = 0;
        foreach (ulong clientId in NetworkManager.ConnectedClientsIds)
        {
            if (!finaleVotes.TryGetValue(clientId, out bool choice))
                continue;

            votes++;
            if (choice)
                replayVotes++;
        }

        if (votes != lastFinaleVoteCount || connected != lastFinaleVoterCount)
        {
            lastFinaleVoteCount = votes;
            lastFinaleVoterCount = connected;
            UpdateFinaleVoteCountRpc(votes, connected);
        }

        if (votes == connected || now >= finaleVoteDeadline)
        {
            bool restart = replayVotes > connected / 2;
            finaleReplayDecision = restart;
            finaleTransitionAt = now + FinaleDecisionDisplaySeconds;
            ShowFinaleDecisionRpc(restart);
        }
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    private void UpdateFinaleVoteCountRpc(int votes, int connected, RpcParams rpcParams = default)
    {
        if (FromServer(rpcParams) && finalePopup != null)
            finalePopup.SetVoteCount(votes, connected);
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    private void ShowFinaleDecisionRpc(bool replay, RpcParams rpcParams = default)
    {
        if (FromServer(rpcParams) && finalePopup != null)
            finalePopup.ShowDecision(replay);
    }

    private void TryPublishFinale()
    {
        if (completedResults.Count == 0 ||
            completedResults[completedResults.Count - 1].week != session.CurrentWeek ||
            !registry.TryGetServerSnapshot(out var participants) ||
            !inventories.TryGetServerHealthModel(out var health))
            return;

        var exile = GetComponent<ServerExileVoteController>();
        var inside = new List<string>();
        var outside = new List<string>();
        var dead = new List<string>();
        foreach (var participant in participants)
        {
            int id = participant.ParticipantId;
            if (!health.IsAlive(id))
                dead.Add(FinaleName(id));
            else if (exile != null && exile.ServerIsExiled(id))
                outside.Add(FinaleName(id));
            else
                inside.Add(FinaleName(id));
        }

        if (inside.Count > 0 &&
            (session.CurrentWeek < BunkerSession.TotalWeeks ||
             exile == null || !exile.ServerExilePhaseCompleted(session.CurrentWeek)))
            return;

        RecordWeekExiles();
        var report = new BunkerFinalePopup.Report
        {
            subtitle = $"Неделя {session.CurrentWeek} из {BunkerSession.TotalWeeks} · {session.SelectedCatastrophe?.title}",
            headline = inside.Count == 0
                ? "Бункер опустел"
                : $"Остались в бункере — {inside.Count} из {participants.Length}",
            inside = inside.ToArray(),
            outside = outside.ToArray(),
            dead = dead.ToArray()
        };

        PublicResult hardest = null;
        var weeks = new List<string>();
        int calmWeeks = 0;
        foreach (var week in completedResults)
        {
            string entry;
            if (week.calmWeek)
            {
                calmWeeks++;
                entry = "Спокойная неделя";
            }
            else
            {
                entry = $"{week.eventTitle} • {week.outcome}";
                if (!week.noAction && !string.IsNullOrWhiteSpace(week.optionText))
                    entry += $"\nВыбор группы — {week.optionText}";
                if (!string.IsNullOrWhiteSpace(week.narrative))
                    entry += $"\n{week.narrative}";
            }

            if (week.totalHpLost > 0)
                entry += $"\nПотеряно здоровья — {week.totalHpLost} HP";
            if (week.deaths > 0)
                entry += $" · Погибло — {week.deaths}";
            if (!string.IsNullOrEmpty(week.eventStockChanges))
                entry += $"\nИтог события · {week.eventStockChanges}.";
            if (!string.IsNullOrEmpty(week.economyDetails))
                entry += "\n" + week.economyDetails.TrimEnd();
            if (week.exiles != null && week.exiles.Length > 0)
                entry += $"\nИзгнаны — {string.Join(", ", week.exiles)}";

            weeks.Add(entry);
            if (week.totalHpLost > 0 &&
                (hardest == null || week.totalHpLost > hardest.totalHpLost))
                hardest = week;
        }

        report.verdict = inside.Count == 0
            ? "В бункере не осталось живых персонажей. Партия завершилась общим поражением."
            : "Группа продержалась до конца партии.";
        report.highlight = hardest != null
            ? $"Самое тяжёлое событие — «{hardest.eventTitle}». На неделе {hardest.week} группа потеряла {hardest.totalHpLost} HP."
            : $"Спокойных недель — {calmWeeks} из {completedResults.Count}. Урона от событий не было.";
        report.weeks = weeks.ToArray();
        report.epilogue = BuildEpilogue(inside.Count, dead.Count);

        finalePublished = true;
        finaleVoteDeadline = NetworkManager.ServerTime.Time + FinaleVoteSeconds;
        lastFinaleVoterCount = NetworkManager.ConnectedClientsIds.Count;
        ShowFinaleRpc(JsonUtility.ToJson(report), finaleVoteDeadline, lastFinaleVoterCount);
    }

    private string BuildEpilogue(int survivorsInside, int totalDeaths)
    {
        PublicResult last = completedResults[completedResults.Count - 1];
        var lines = new List<string>();
        foreach (var week in completedResults)
        {
            string when = WeekInEpilogue(week.week);
            var paragraph = new List<string>();
            if (!week.calmWeek)
            {
                string title = week.eventTitle;
                string incident = week.kind switch
                {
                    BunkerEventResultKind.Success => $"{when} группа справилась с событием «{title}»",
                    BunkerEventResultKind.Failure => $"{when} группа не справилась с событием «{title}»",
                    _ => $"{when}, когда произошло событие «{title}», группа так и не приняла решение"
                };
                string consequence = week.deaths switch
                {
                    0 => ". Событие обошлось без новых жертв.",
                    1 => ". От события погиб один персонаж.",
                    >= 2 and <= 4 => $". От события погибли {week.deaths} персонажа.",
                    _ => $". От события погибло {week.deaths} персонажей."
                };
                paragraph.Add(incident + consequence);
            }

            if (week.shortageDeaths > 0)
                paragraph.Add($"{(paragraph.Count == 0 ? when + " от" : "От")} дефицита погибло {week.shortageDeaths}.");

            if (week.exiles != null)
            {
                foreach (string name in week.exiles)
                {
                    string opening = paragraph.Count == 0 ? when : "После голосования";
                    paragraph.Add($"{opening} «{name}» был(а) вынужден(а) покинуть бункер.");
                }
            }

            if (paragraph.Count > 0)
                lines.Add(string.Join(" ", paragraph));
        }

        if (survivorsInside == 0)
        {
            lines.Add(last.week < BunkerSession.TotalWeeks
                ? "Партия завершилась досрочно. В бункере не осталось живых."
                : "К концу партии в бункере не осталось живых.");
        }
        else if (lines.Count > 0)
        {
            lines.Add(totalDeaths > 0
                ? "Группа добралась до конца партии с потерями."
                : "За всю партию никто не погиб.");
        }

        else
        {
            lines.Add("Все недели прошли спокойно. Все, кто вошёл в бункер, встретили конец партии вместе.");
        }

        return string.Join("\n\n", lines);
    }

    private static string WeekInEpilogue(int week)
    {
        return week switch
        {
            1 => "На первой неделе",
            2 => "На второй неделе",
            3 => "На третьей неделе",
            4 => "На четвёртой неделе",
            5 => "На пятой неделе",
            6 => "На шестой неделе",
            7 => "На седьмой неделе",
            8 => "На восьмой неделе",
            _ => $"На неделе №{week}"
        };
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ShowFinaleRpc(string json, double deadline, int connected, RpcParams rpcParams = default)
    {
        if (!FromServer(rpcParams) || !Configured || finalePopup != null)
            return;

        var canvas = roundResultText.GetComponentInParent<Canvas>();
        if (canvas == null)
            return;

        var report = JsonUtility.FromJson<BunkerFinalePopup.Report>(json);
        var navigation = BunkerFinaleNavigation.Get(NetworkManager);
        navigation.WatchSession();
        finalePopup = BunkerFinalePopup.Create(canvas.rootCanvas, roundResultText.font, report,
            RequestFinaleVote, () => deadline - NetworkManager.ServerTime.Time, connected);
        QueuePopup(_ => finalePopup.Present());
    }

    private string DescribeResult(PublicResult value)
    {
        string text = $"<size=23><b>Результат недели {value.week}</b></size>\n\n" +
            $"<color=#A096D2><b>{value.eventTitle}</b></color>\n";

        if (value.calmWeek)
            return text + $"\n<color=#D5D0E5>{value.narrative}</color>";

        text += $"\n<color=#C2BAD9>Выбор</color>\n{value.optionText}\n";

        if (!value.noAction)
        {
            text += $"\n<color=#C2BAD9>Проверка</color>\n" +
                $"Шанс {value.chance}%  ·  бросок {value.roll}/100\n";
        }

        text += $"\n<color=#C2BAD9>Итог</color>\n" +
            $"<b>{value.outcome}</b>\n{value.narrative}";

        if (!string.IsNullOrEmpty(value.eventStockChanges))
            text += $"\nЗапасы и мораль · {value.eventStockChanges}.";

        return text + "\n\n<b>" + localHealthSummary + "</b>";
    }

    private void StyleResultEntry()
    {
        if (roundResultFeedEntry != null)
        {
            Image background = roundResultFeedEntry.GetComponent<Image>();
            if (background != null)
                background.color = ResultSurface;
        }

        if (roundResultText != null)
        {
            roundResultText.color = TextLight;
            roundResultText.fontSize = 18f;
            roundResultText.alignment = TextAlignmentOptions.TopLeft;
            roundResultText.textWrappingMode = TextWrappingModes.Normal;
            roundResultText.overflowMode = TextOverflowModes.Overflow;
        }

        if (confirmResultButton == null || confirmResultButtonText == null)
            return;

        Image image = confirmResultButton.targetGraphic as Image;
        if (image == null)
            image = confirmResultButton.GetComponent<Image>();
        if (image != null)
        {
            image.color = ActionBlue;
            image.raycastTarget = true;
        }

        ColorBlock colors = confirmResultButton.colors;
        colors.normalColor = ActionBlue;
        colors.highlightedColor = ActionBlueHover;
        colors.pressedColor = Hex("#2C83B3");
        colors.selectedColor = ActionBlueHover;
        colors.disabledColor = new Color(0.25f, 0.28f, 0.38f, 0.65f);
        colors.colorMultiplier = 1f;
        confirmResultButton.colors = colors;
        confirmResultButton.transition = Selectable.Transition.ColorTint;

        confirmResultButtonText.fontSize = 18f;
        confirmResultButtonText.color = TextDark;
        confirmResultButtonText.alignment = TextAlignmentOptions.Center;
        confirmResultButtonText.enableAutoSizing = false;
    }

    private static Color Hex(string value)
    {
        return ColorUtility.TryParseHtmlString(value, out Color color)
            ? color
            : Color.white;
    }

    private void RequestConfirmResult()
    {
        if (!IsSpawned || !IsClient ||
            localResult == null || localConfirmed || !confirmResultButton.interactable)
            return;

        localConfirmed = true;
        confirmResultButton.interactable = false;
        confirmResultButtonText.text = "Подтверждено";
        ConfirmResultRpc(localResult.week);
    }

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Everyone)]
    private void ConfirmResultRpc(
        int requestedWeek, RpcParams rpcParams = default)
    {
        if (!IsServer || serverRecord == null ||
            requestedWeek != session.CurrentWeek ||
            ServerRoundCompleted || resultDeadline <= 0)
            return;

        ulong sender = rpcParams.Receive.SenderClientId;
        if (!NetworkManager.ConnectedClients.ContainsKey(sender) ||
            !registry.TryGetServerSnapshot(out var records))
            return;

        bool allowed = false;
        foreach (var participant in records)
        {
            if (participant.Kind ==
                    LobbyParticipantRegistry.ParticipantKind.Human &&
                participant.IsConnected &&
                participant.OwnerClientId.HasValue &&
                participant.OwnerClientId.Value == sender)
            {
                allowed = true;
                break;
            }
        }

        if (allowed)
        {
            confirmedClientIds.Add(sender);
            if (!session.IsPaused)
                CheckConfirmationsAndDeadline();
        }
    }

    private void CheckConfirmationsAndDeadline()
    {
        if (!registry.TryGetServerSnapshot(out var participants))
            return;

        var expectedIds = new HashSet<ulong>();
        foreach (var participant in participants)
        {
            if (participant.Kind ==
                    LobbyParticipantRegistry.ParticipantKind.Human &&
                participant.IsConnected &&
                participant.OwnerClientId.HasValue &&
                NetworkManager.ConnectedClients.ContainsKey(
                    participant.OwnerClientId.Value))
            {
                expectedIds.Add(participant.OwnerClientId.Value);
            }
        }

        int confirmed = 0;
        foreach (ulong id in expectedIds)
        {
            if (confirmedClientIds.Contains(id))
                confirmed++;
        }

        if (confirmed != lastReportedConfirmed ||
            expectedIds.Count != lastReportedExpected)
        {
            lastReportedConfirmed = confirmed;
            lastReportedExpected = expectedIds.Count;
            UpdateConfirmationsRpc(confirmed, expectedIds.Count);
        }

        if (confirmed == expectedIds.Count ||
            session.GameTime >= resultDeadline)
        {
            FinishRoundOnServer();
        }
    }

    [Rpc(SendTo.ClientsAndHost, AllowTargetOverride = true)]
    private void UpdateConfirmationsRpc(
        int confirmed, int expected, RpcParams rpcParams = default)
    {
        if (!FromServer(rpcParams) || !Configured ||
            localResult == null)
            return;

        roundResultText.text = DescribeResult(localResult) +
            $"\n\n<color=#C2BAD9>Подтверждения  {confirmed}/{expected}</color>\n" +
            "<color=#C2BAD9>Ожидание — не более 90 секунд.</color>";
        UpdateResultEntryLayout();
    }

    private void FinishRoundOnServer()
    {
        if (!IsServer || session.IsPaused || serverRecord == null || ServerRoundCompleted)
            return;

        if (!registry.TryGetServerSnapshot(out var records) ||
            !inventories.TryGetServerHealthModel(out var health) ||
            !session.TrySettleWeeklyEconomy(records, health, out var economy))
            return;

        int alive = 0;
        int dead = 0;
        int connectedHumans = 0;
        int bots = 0;

        foreach (var participant in records)
        {
            if (participant.Kind ==
                LobbyParticipantRegistry.ParticipantKind.Bot)
            {
                bots++;
            }
            else if (participant.IsConnected &&
                participant.OwnerClientId.HasValue &&
                NetworkManager.ConnectedClients.ContainsKey(
                    participant.OwnerClientId.Value))
            {
                connectedHumans++;
            }

            if (health.IsAlive(participant.ParticipantId))
                alive++;
            else
                dead++;
        }

        var summary = new StringBuilder();
        summary.AppendLine($"\n\nИтог недели {session.CurrentWeek}");
        if (economy != null)
        {
            var week = completedResults[completedResults.Count - 1];
            week.economyDetails = economy.Summary;
            week.shortageDeaths = economy.Deaths;
            summary.Append(economy.Summary);
        }
        summary.AppendLine(
            $"Живых персонажей: {alive}. Погибших: {dead}.");
        summary.AppendLine(
            $"Людей на связи: {connectedHumans}. Ботов: {bots}.");
        ServerRoundCompleted = true;
        serverRoundSummary = summary.ToString();
        if (economy?.HasPersonalLosses == true)
        {
            foreach (var record in records)
            {
                if (record.OwnerClientId is ulong owner && NetworkManager.ConnectedClients.ContainsKey(owner))
                    ShowRoundSummaryRpc(DescribeRoundSummary(record.ParticipantId), RpcTarget.Single(owner, RpcTargetUse.Temp));
            }
        }
        else
        {
            ShowRoundSummaryRpc(DescribeRoundSummary());
        }

        TryPublishFinale();
    }

    private string DescribeRoundSummary(int participant = 0) =>
        serverRoundSummary + session.FormatWeeklyEconomyLoss(participant) + "Неделя завершена.\n";

    [Rpc(SendTo.ClientsAndHost, AllowTargetOverride = true)]
    private void ShowRoundSummaryRpc(
        string summary, RpcParams rpcParams = default)
    {
        if (!FromServer(rpcParams) || !Configured ||
            localResult == null)
            return;

        // До появления результата сохраняем завершённое событие в истории.
        BunkerChatFeed feed = GetComponent<BunkerChatFeed>();
        if (feed != null)
            feed.ArchiveCompletedEvent(localResult.week);

        roundResultText.text = DescribeResult(localResult) + summary;
        confirmResultButton.interactable = false;
        confirmResultButtonText.text = "Неделя завершена";
        roundResultFeedEntry.SetActive(true);
        ScrollFeedToBottom();
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ShowErrorRpc(RpcParams rpcParams = default)
    {
        if (!FromServer(rpcParams) || !Configured)
            return;

        roundResultText.richText = false;
        roundResultText.text =
            "Ошибка обработки результата. " +
            "Проверьте Console хоста. " +
            "Автоматического повторного броска не будет.";

        confirmResultButton.interactable = false;
        confirmResultButton.gameObject.SetActive(false);
        roundResultFeedEntry.SetActive(true);
        roundResultFeedEntry.transform.SetAsLastSibling();
        ScrollFeedToBottom();
    }

    [ContextMenu("Print Server Event Journal")]
    private void PrintServerEventJournal()
    {
        if (!IsSpawned || !IsServer || journal == null)
        {
            Debug.LogWarning(
                "Журнал доступен только на запущенном хосте.",
                this);
            return;
        }

        Debug.Log(
            "Записей в журнале события: " +
            journal.RecordCount + ".",
            this);
    }

    public void ServerPrepareNextWeek()
    {
        if (!IsSpawned || !IsServer || !ServerRoundCompleted ||
            !session.IsPreparingNextWeek)
            throw new InvalidOperationException(
                "Результат первой недели ещё не подтверждён.");

        RecordWeekExiles();

        // Оставляем единый журнал событий на всю партию.
        serverRecord = null;
        ownerResultHealth = null;
        serverRoundSummary = null;
        ServerRoundCompleted = false;
        attempted = false;
        confirmedClientIds.Clear();
        resultDeadline = 0;
        lastReportedConfirmed = -1;
        lastReportedExpected = -1;
        ArchiveResultEntryRpc();
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ArchiveResultEntryRpc(RpcParams rpcParams = default)
    {
        if (!FromServer(rpcParams))
            return;

        if (Configured && localResult != null &&
            roundResultFeedEntry.activeSelf)
        {
            // Снимок результата в той же ленте. Клонируется готовая
            // запись без новых префабов и без участия сервера в UI.
            var archived = Instantiate(
                roundResultFeedEntry, feedContent, false);
            archived.name = $"Week{localResult.week}ResultHistory";
            var oldButton = archived.GetComponentInChildren<Button>(true);
            if (oldButton != null)
                oldButton.gameObject.SetActive(false);
            archived.SetActive(true);
            archived.transform.SetSiblingIndex(
                roundResultFeedEntry.transform.GetSiblingIndex());
        }

        ResetLocalUI();
    }

    private void ResetLocalUI()
    {
        localResult = null;
        localHealthSummary = null;
        localConfirmed = false;

        if (resultPanel != null)
            resultPanel.SetActive(false);

        if (roundResultFeedEntry != null)
            roundResultFeedEntry.SetActive(false);

        if (confirmResultButton != null)
            confirmResultButton.interactable = false;
    }

    private static bool FromServer(RpcParams value) =>
        value.Receive.SenderClientId ==
            Unity.Netcode.NetworkManager.ServerClientId;

    public override void OnNetworkDespawn()
    {
        session.SupplyChanged -= RefreshSupplyPopup;
        ClearPopupQueue();
        DestroyOutcomePopup();
        completedResults.Clear();
        participantNames.Clear();
        reportedExiles.Clear();
        finalePublished = false;
        finaleVotes.Clear();
        finaleReplayDecision = null;
        finaleVoteDeadline = finaleTransitionAt = 0;
        lastFinaleVoteCount = lastFinaleVoterCount = 0;
        if (finalePopup != null)
        {
            finalePopup.gameObject.SetActive(false);
            Destroy(finalePopup.gameObject);
            finalePopup = null;
        }
        attempted = false;
        serverRecord = null;
        ownerResultHealth = null;
        serverRoundSummary = null;
        journal = null;
        ServerRoundCompleted = false;
        confirmedClientIds.Clear();
        resultDeadline = 0;

        ResetLocalUI();
    }

    public override void OnDestroy()
    {
        if (session != null)
            session.SupplyChanged -= RefreshSupplyPopup;
        ClearPopupQueue();
        DestroyOutcomePopup();
        if (confirmResultButton != null)
        {
            confirmResultButton.onClick.RemoveListener(
                RequestConfirmResult);
        }

        base.OnDestroy();
    }

    private void DestroyOutcomePopup()
    {
        if (outcomePopup == null)
            return;

        outcomePopup.gameObject.SetActive(false);
        Destroy(outcomePopup.gameObject);
        outcomePopup = null;
    }
}
