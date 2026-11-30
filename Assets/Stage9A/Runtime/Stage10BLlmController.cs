using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Dwd.SimCore;
using UnityEngine;
using Debug = UnityEngine.Debug;

public class Stage10BLlmController : MonoBehaviour
{
    public Stage9ARtsBootstrap bootstrap;

    public enum BlueControlMode
    {
        Llm = 0,
        RuleAi = 1,
        Manual = 2
    }

    public enum RedControlMode
    {
        RuleAi = 0,
        Llm = 1
    }

    struct PendingLlmReq
    {
        public Team Side;
        public LlmTaskType Task;
        public bool ApplyOrders;
        public bool? OverrideIncludePlan;
        public bool? OverrideThinking;
        public int? OverrideTimeoutMs;
        public bool IsOpening;
    }

    sealed class ChatLogEntry
    {
        public int TurnNo;
        public float SimSec;
        public bool IsBlueTeam;
        public LlmTaskType TaskType;
        public string LayerTag;
        public PromptPayload Prompt;
        public string ThinkingText;
        public string RawOutput;
        public string DisplaySummary;
        public string FormattedDecision;
        public string Telemetry;
        public bool ExpandPrompt;
        public bool ExpandThinking = true;
    }

    public bool IsArenaActive { get; private set; }
    public bool IsActive => IsArenaActive || benchActive;
    public bool IsTextInputFocused { get; private set; }

    public string LlmBaseUrl { get; private set; } = "http://127.0.0.1:18080";
    public string ModelName { get; private set; } = "gemma-4-e2b";
    public string BackendLabel { get; private set; } = "llama-vulkan";

    const float FixedSimDt = 0.05f;
    const uint ArenaCitySeed = 104731u;
    const int ArenaCityBuildings = 38;
    const float RightPanelW = 472f;
    const float LeftPanelW = 440f;

    // Arena world & symmetric squad tracking
    readonly List<int>[] blueSquadIds = { new List<int>(8), new List<int>(16), new List<int>(6) };
    readonly List<int>[] redSquadIds = { new List<int>(8), new List<int>(16), new List<int>(6) };
    readonly string[] blueSquadOrders = { "IDLE", "IDLE", "IDLE" };
    readonly string[] redSquadOrders = { "IDLE", "IDLE", "IDLE" };
    readonly string[] blueSquadVia = { "", "", "" };
    readonly bool[] blueViaPending = { false, false, false };
    readonly FixVec2[] blueViaTarget = new FixVec2[3];
    readonly double[] blueOrderIssuedSimSec = { 0.0, 0.0, 0.0 };
    readonly string[] blueEffectiveTargetKey = { "", "", "" };
    int debugBlueOrderFlips;
    int debugBlueViaBacktracksBlocked;
    readonly string[] redSquadVia = { "", "", "" };
    readonly bool[] redViaPending = { false, false, false };
    readonly FixVec2[] redViaTarget = new FixVec2[3];
    readonly double[] redOrderIssuedSimSec = { 0.0, 0.0, 0.0 };
    readonly string[] redEffectiveTargetKey = { "", "", "" };
    int debugRedOrderFlips;
    int debugRedViaBacktracksBlocked;

    FixVec2 blueDepotPos;
    FixVec2 redDepotPos;
    int blueDepotAmmo = 400;
    int blueDepotFuelMilli = 600000;
    int redDepotAmmo = 400;
    int redDepotFuelMilli = 600000;
    int blueResupplyTicksCount;
    int redResupplyTicksCount;

    bool battleStarted;
    bool isPaused;
    float simAccum;
    readonly Stopwatch simSw = new Stopwatch();
    double redAiNextSimSec = 0.2;
    double blueRuleNextSimSec = 0.2;
    int lastOutpostSteppedTick = -1;
    uint lastMatchSeed = 0x10B2026u;

    // 3D visuals for Outposts, Depots, 4x3 Grid & Squad Routes
    GameObject arenaMarkersRoot;
    GameObject gridLinesRoot;
    readonly List<MeshRenderer> outpostFlagRenderers = new List<MeshRenderer>(3);
    readonly List<LineRenderer> outpostRingRenderers = new List<LineRenderer>(3);
    readonly List<LineRenderer> squadRouteLines = new List<LineRenderer>(3);

    // Dual-layer Scheduler & Task 1/2/3 UI state
    LlmTaskType currentTab = LlmTaskType.MultiSquadChoice;
    BlueControlMode blueMode = BlueControlMode.Llm;
    RedControlMode redMode = RedControlMode.RuleAi;
    ReasoningLayerMode reasoningMode = ReasoningLayerMode.DualHierarchical;
    bool llmEnabled = true;
    bool includePlanInChoice = true;
    bool autoExecuteChoiceOrders = true;
    bool autoLoopEnabled = true;
    bool newsAutoLoopEnabled = false;
    float tacticalIntervalSec = 6.5f;
    float strategyIntervalSec = 25.0f;
    float newsIntervalSec = 8.0f;
    float nextNewsAutoAt;
    double nextTacticalSimSec = 0.2;
    double nextStrategySimSec = 0.0;
    double lastStrategySimSec = -99.0;
    bool pendingStrategyRefresh;
    double redNextTacticalSimSec = 0.2;
    double redNextStrategySimSec = 14.0;
    double redLastStrategySimSec = -99.0;
    bool redPendingStrategyRefresh;
    int tacticalTurnParity;
    bool openingLlmPrepPending;
    int openingPrepDone;
    int openingPrepTotal;
    bool bufferedBlueOpeningValid;
    LlmCallResult bufferedBlueOpening;
    bool bufferedRedOpeningValid;
    LlmCallResult bufferedRedOpening;
    bool forceOpeningSyncInBench;
    bool matchEvalAutoLoop;
    int prevOwnedMask = -1;
    int prevAliveSquadMask = -1;

    bool fixedSeedMode = true;
    int fixedSeedValue = 42;
    int redFixedSeedOverride = -1;
    StrategicDoctrine forcedDoctrine = StrategicDoctrine.Auto;
    StrategicDoctrine redForcedDoctrine = StrategicDoctrine.Auto;
    bool freeTaskThinkingEnabled = false;
    bool lowSpecNewsMode = false;
    NewsHeadlineStyle headlineStyle = NewsHeadlineStyle.BreakingNews;
    int headlineMaxTokens = 160;
    int timeoutMsPref = 24000;
    bool showInspector = true;
    bool showSystemInInspector = false;
    int chatFactionFilter = 0; // 0=All(4AI), 1=Blue, 2=Red
    bool defaultExpandPrompt = false;
    bool defaultExpandThinking = false;
    bool expandStandbyPreview = false;
    bool showGridOverlay = true;
    bool showPerUnitNumbers = true;
    int selectedProbeSquadIdx = 0;
    float userScaleMul = 1.0f;
    float matchEvalSimSpeed = 1.0f;
    string chatInputText = "复盘总结本局经过与胜负原因";
    string activeDoctrineName = "";
    string activeStrategyText = "";
    float activeStrategySimSec = -1f;
    string redActiveDoctrineName = "";
    string redActiveStrategyText = "";
    float redActiveStrategySimSec = -1f;
    string lastBluePlanText = "";
    string lastRedPlanText = "";
    string lastSentUserQuestion = "";
    readonly List<string> battleChronicle = new List<string>(160);
    bool matchEndRecorded;
    string lastSavedMatchLogPath = "";
    Dictionary<string, string> lastPromptFieldSnapshot;
    Dictionary<string, string> lastRedPromptFieldSnapshot;

    // In-flight, Serialized Mirror Queue & Multi-turn Chat History
    readonly Queue<PendingLlmReq> llmQueue = new Queue<PendingLlmReq>(16);
    Team activeRequestSide = Team.Blue;
    bool activeRequestIsOpening;
    Task<LlmCallResult> inFlightTask;
    Task<PermutationTestResult> inFlightPermTask;
    CancellationTokenSource inFlightCts;
    bool isRequestBusy;
    bool pendingApplyOrders;
    double pendingDispatchMs;
    readonly Stopwatch reqWallSw = new Stopwatch();
    readonly object streamLock = new object();
    string liveStreamingThinking = "";
    string liveStreamingText = "";
    double liveStreamingTtftMs = -1.0;

    readonly List<ChatLogEntry> chatLog = new List<ChatLogEntry>(96);
    readonly List<KeyValuePair<string, string>> chatHistoryPairs = new List<KeyValuePair<string, string>>(12);
    int chatTurnCounter;
    Vector2 chatLogScrollPos;
    Vector2 systemPromptScrollPos;
    bool chatAutoScrollPending;
    string pendingInFlightLayerTag = "";

    LlmCallResult lastResult;
    LlmCallResult lastChoiceResult;
    LlmCallResult lastRedChoiceResult;
    LlmCallResult lastHeadlineResult;
    LlmCallResult lastChatResult;
    PermutationTestResult lastPermResult;
    PromptPayload currentInspectPrompt;
    int totalLlmCalls;
    int validFormatCalls;

    string actionBanner = "";
    float actionBannerUntil;
    bool selfCheckRunning;
    string selfCheckReportPath = "";

    // Live FPS telemetry
    float liveFps = 60f;
    float liveMaxFrameMs = 16.6f;
    float liveTelemetryWindowStart;
    int liveTelemetryFrames;
    float liveWindowMaxMs;

    // OS font & IMGUI styles
    static float? cachedWinTextScale;
    Font dynamicCjkFont;
    Texture2D whiteTex;
    GUIStyle titleStyle;
    GUIStyle bodyStyle;
    GUIStyle boldBodyStyle;
    GUIStyle wrapStyle;
    GUIStyle smallRichStyle;
    GUIStyle btnStyle;
    GUIStyle badgeStyle;
    GUIStyle gridLabelStyle;
    GUIStyle microTextStyle;
    GUIStyle textFieldStyle;

    // Benchmark harness state
    bool benchActive;
    SimWorld externalWorldOverride;
    bool benchScreenshotRequested;
    bool benchScreenshotCaptured;
    readonly List<double> benchFrameDtsMs = new List<double>(8192);
    readonly List<bool> benchFrameBusy = new List<bool>(8192);
    readonly List<LlmCallResult> benchResults = new List<LlmCallResult>(32);
    double benchMaxMainThreadMs;
    float benchLastFps;

    static readonly string[] QuickChatQuestions =
    {
        "谁占优？下一步怎么破局？",
        "哪支小队最该回中1补给？",
        "红军阵型与航路弱点在哪？",
        "复盘总结本局经过与胜负原因"
    };

    [DllImport("user32.dll")]
    static extern IntPtr GetActiveWindow();

    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern int RegGetValueW(
        IntPtr hkey,
        string lpSubKey,
        string lpValue,
        uint dwFlags,
        out uint pdwType,
        out int pvData,
        ref int pcbData);

    public static float ReadWindowsUiScaleMultiplier()
    {
        float dpiScale = Screen.dpi > 96f ? Screen.dpi / 96f : 1.0f;
        try
        {
            IntPtr hwnd = GetActiveWindow();
            if (hwnd != IntPtr.Zero)
            {
                uint winDpi = GetDpiForWindow(hwnd);
                if (winDpi >= 96u && winDpi <= 480u)
                    dpiScale = Mathf.Max(dpiScale, winDpi / 96f);
            }
        }
        catch { }

        if (!cachedWinTextScale.HasValue)
        {
            float ts = 1.0f;
            try
            {
                IntPtr hkcu = new IntPtr(unchecked((int)0x80000001));
                int sz = 4;
                if (RegGetValueW(hkcu, @"Software\Microsoft\Accessibility", "TextScaleFactor", 0x00000010u, out _, out int iv, ref sz) == 0
                    && iv >= 100 && iv <= 250)
                {
                    ts = iv / 100f;
                }
            }
            catch { }
            cachedWinTextScale = ts;
        }

        float textBoost = 1.0f + (cachedWinTextScale.Value - 1.0f) * 0.5f;
        return Mathf.Max(dpiScale, textBoost);
    }

    float GetUiScale()
    {
        float minReqLogicalW = showInspector ? 1280f : 800f;
        float maxWFit = Screen.width / minReqLogicalW;
        float maxHFit = Screen.height / 660f;
        float maxFit = Mathf.Max(0.70f, Mathf.Min(maxWFit, maxHFit));

        if (bootstrap != null && bootstrap.IsAutomatedMode)
            return Mathf.Clamp(1.10f, 0.75f, maxFit);

        float resScale = Mathf.Max(Screen.height / 820f, Screen.width / 1500f);
        float winScale = ReadWindowsUiScaleMultiplier() * 0.92f;
        float desired = Mathf.Max(resScale, winScale) * userScaleMul;
        return Mathf.Clamp(desired, 0.78f, Mathf.Max(0.78f, maxFit));
    }

    Rect GetRightPanelRect(float scale)
    {
        float logicalW = Screen.width / Mathf.Max(0.5f, scale);
        float logicalH = Screen.height / Mathf.Max(0.5f, scale);
        float h = Mathf.Clamp(logicalH - 22f, 610f, 760f);
        return new Rect(Mathf.Max(10f, logicalW - RightPanelW - 10f), 10f, RightPanelW, h);
    }

    Rect GetLeftInspectorRect(float scale)
    {
        float logicalH = Screen.height / Mathf.Max(0.5f, scale);
        float h = showInspector ? Mathf.Clamp(logicalH - 66f, 480f, 780f) : 32f;
        float w = showInspector ? LeftPanelW : 178f;
        return new Rect(10f, 54f, w, h);
    }

    Rect GetTopMatchBarRect(float scale)
    {
        float logicalW = Screen.width / Mathf.Max(0.5f, scale);
        float w = Mathf.Max(420f, logicalW - RightPanelW - 30f);
        return new Rect(10f, 10f, w, 38f);
    }

    void Start()
    {
        if (bootstrap == null) bootstrap = GetComponent<Stage9ARtsBootstrap>();
        var args = Environment.GetCommandLineArgs();
        string urlArg = GetArg(args, "--llm-url", null);
        if (!string.IsNullOrEmpty(urlArg)) LlmBaseUrl = urlArg;
        string lblArg = GetArg(args, "--llm-label", null);
        if (!string.IsNullOrEmpty(lblArg)) BackendLabel = lblArg;
        string mdlArg = GetArg(args, "--llm-model", null);
        if (!string.IsNullOrEmpty(mdlArg)) ModelName = mdlArg;
        if (HasFlag(args, "--low-spec-news"))
        {
            lowSpecNewsMode = true;
            headlineMaxTokens = 120;
            blueMode = BlueControlMode.RuleAi;
            redMode = RedControlMode.RuleAi;
            currentTab = LlmTaskType.NewsHeadlines;
        }
        string qualArg = GetArg(args, "--quality", "").ToLowerInvariant();
        if (qualArg == "low" || qualArg == "high")
            ApplyQualityPreset(qualArg);

        if ((HasFlag(args, "--llm-arena") || HasFlag(args, "--llm-director")) && !HasFlag(args, "--bench10b-llm"))
        {
            EnterTacticalArena();
        }
    }

    void ApplyQualityPreset(string quality)
    {
        var s8 = bootstrap != null ? bootstrap.stage8Controller : FindFirstObjectByType<Stage8Controller>();
        if (s8 == null) return;
        bool isHigh = quality == "high";
        s8.optSurfaceCacheGI = isHigh;
        s8.optMicroOptics = isHigh;
        s8.optSeamBevel = isHigh;
        s8.optHeavyAtmos = isHigh;
        s8.SetQualityIndex(isHigh ? 2 : 0);
        s8.SetState("noon");
    }

    public void ToggleActive()
    {
        if (IsArenaActive) ExitTacticalArena();
        else EnterTacticalArena();
    }

    public bool IsPointerOverGui(Vector2 guiPt)
    {
        if (!IsActive) return false;
        float scale = GetUiScale();
        Vector2 pt = new Vector2(guiPt.x / scale, guiPt.y / scale);
        if (GetRightPanelRect(scale).Contains(pt)) return true;
        if (IsArenaActive && GetLeftInspectorRect(scale).Contains(pt)) return true;
        if (IsArenaActive && GetTopMatchBarRect(scale).Contains(pt)) return true;
        return false;
    }

    // -------------------------------------------------------------------------
    // Symmetrical 3-Outpost + 3-Squad Tactical Arena Lifecycle
    // -------------------------------------------------------------------------
    public void EnterTacticalArena()
    {
        if (bootstrap == null) bootstrap = GetComponent<Stage9ARtsBootstrap>();
        if (bootstrap == null || bootstrap.IsLockstepActive) return;
        if (bootstrap.IsMultiMapActive)
            bootstrap.MultiMapController.ExitInteractiveMode();

        CancelInFlight();
        IsArenaActive = true;
        ClearConversationState();
        SetupArenaWorld(seed: lastMatchSeed, startEngaged: false);
        liveTelemetryWindowStart = Time.realtimeSinceStartup;
        liveTelemetryFrames = 0;
        liveWindowMaxMs = 0f;

        TacticalSnapshot snap = BuildTacticalSnapshot();
        currentInspectPrompt = BuildPromptForCurrentTab(in snap);
        if (lowSpecNewsMode)
        {
            blueMode = BlueControlMode.RuleAi;
            redMode = RedControlMode.RuleAi;
            currentTab = LlmTaskType.NewsHeadlines;
            SetActionBanner("10B 低配新闻档已就绪（规则AI接管指挥，轻量LLM专责低频战地新闻/推特）。点 [开始推演 F7] 开战！");
        }
        else
        {
            SetActionBanner("10B v3 公平战术沙盒已就绪（4×3网格+24摩托+双层思考）。点 [开始推演 F7] 开战！");
        }
    }

    public void ResetTacticalArena()
    {
        if (!IsArenaActive) return;
        CancelInFlight();
        ClearConversationState();
        SetupArenaWorld(seed: lastMatchSeed, startEngaged: false);
        TacticalSnapshot snap = BuildTacticalSnapshot();
        currentInspectPrompt = BuildPromptForCurrentTab(in snap);
        SetActionBanner("战场已重置为对称公平开局（待命状态），对话记录已清空。");
    }

    void ClearConversationState()
    {
        lastResult = null;
        lastChoiceResult = null;
        lastRedChoiceResult = null;
        lastHeadlineResult = null;
        lastChatResult = null;
        lastPermResult = null;
        activeDoctrineName = "";
        activeStrategyText = "";
        activeStrategySimSec = -1f;
        redActiveDoctrineName = "";
        redActiveStrategyText = "";
        redActiveStrategySimSec = -1f;
        lastBluePlanText = "";
        lastRedPlanText = "";
        lastPromptFieldSnapshot = null;
        lastRedPromptFieldSnapshot = null;
        chatLog.Clear();
        chatHistoryPairs.Clear();
        battleChronicle.Clear();
        matchEndRecorded = false;
        lastSavedMatchLogPath = "";
        chatTurnCounter = 0;
    }

    public void ExitTacticalArena()
    {
        if (!IsArenaActive) return;
        CancelInFlight();
        IsArenaActive = false;
        IsTextInputFocused = false;
        CleanupArenaMarkers();
        bootstrap?.ResetMatch();
    }

    public void StartBattle()
    {
        if (!IsArenaActive) return;
        if (isPaused) isPaused = false;
        if (battleStarted || openingLlmPrepPending) return;

        double s0 = (bootstrap?.World?.CurrentTick ?? 0) / 20.0;
        bool blueUsesLlm = blueMode == BlueControlMode.Llm;
        bool redUsesLlm = redMode == RedControlMode.Llm;
        if ((!benchActive || forceOpeningSyncInBench) &&
            (blueUsesLlm || redUsesLlm) &&
            currentTab == LlmTaskType.MultiSquadChoice &&
            llmEnabled &&
            !isRequestBusy)
        {
            openingLlmPrepPending = true;
            openingPrepDone = 0;
            bufferedBlueOpeningValid = false;
            bufferedRedOpeningValid = false;
            llmQueue.Clear();

            if (blueUsesLlm && reasoningMode == ReasoningLayerMode.DualHierarchical)
                llmQueue.Enqueue(new PendingLlmReq { Side = Team.Blue, Task = LlmTaskType.StrategicPlan, IsOpening = true });
            if (redUsesLlm && reasoningMode == ReasoningLayerMode.DualHierarchical)
                llmQueue.Enqueue(new PendingLlmReq { Side = Team.Red, Task = LlmTaskType.StrategicPlan, IsOpening = true });
            if (blueUsesLlm)
                llmQueue.Enqueue(new PendingLlmReq { Side = Team.Blue, Task = LlmTaskType.MultiSquadChoice, ApplyOrders = true, IsOpening = true });
            if (redUsesLlm)
                llmQueue.Enqueue(new PendingLlmReq { Side = Team.Red, Task = LlmTaskType.MultiSquadChoice, ApplyOrders = true, IsOpening = true });

            openingPrepTotal = llmQueue.Count;
            PumpLlmQueue();
            SetActionBanner($"开局布阵 [0/{openingPrepTotal}]：等待参谋与战术AI完成首次思考后红蓝同步开战...");
            return;
        }

        battleStarted = true;
        redAiNextSimSec = s0 + 0.2;
        blueRuleNextSimSec = s0 + 0.2;
        nextTacticalSimSec = s0 + tacticalIntervalSec;
        nextStrategySimSec = s0 + strategyIntervalSec;
        lastStrategySimSec = s0;
        pendingStrategyRefresh = false;
        redNextTacticalSimSec = s0 + tacticalIntervalSec;
        redNextStrategySimSec = s0 + 14.0;
        redLastStrategySimSec = s0;
        redPendingStrategyRefresh = false;
        openingLlmPrepPending = false;
        openingPrepDone = 0;
        openingPrepTotal = 0;
        UpdateBattleEventMasks(bootstrap?.World, out prevOwnedMask, out prevAliveSquadMask);
        SetActionBanner("推演开始：双方已进入对抗节奏！");
    }

    public void TogglePause()
    {
        if (!IsArenaActive) return;
        isPaused = !isPaused;
        SetActionBanner(isPaused ? "推演已暂停（自动推理已冻结）" : "推演继续");
    }

    void SetupArenaWorld(uint seed, bool startEngaged)
    {
        string gridPath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "stage8f_map_grid.bytes");
        var raw = SimMapGrid.LoadFromBytes(File.ReadAllBytes(gridPath));
        SimMapGrid grid = Stage9ARtsBootstrap.CreateExpandedPlayableGrid(raw);

        var excludeRects = new List<Rect>
        {
            Rect.MinMaxRect(-130f, -85f, -45f, 55f),  // Blue deployment & depot
            Rect.MinMaxRect(85f, -85f, 170f, 55f),    // Red deployment & depot
            Rect.MinMaxRect(-12f, 40f, 32f, 84f),     // Outpost A pad
            Rect.MinMaxRect(36f, -32f, 80f, 12f),     // Outpost B pad
            Rect.MinMaxRect(-16f, -88f, 28f, -44f)    // Outpost C pad
        };

        byte[] cleanCells = (byte[])grid.StaticFlags.Clone();
        if (bootstrap.CityDistrict == null) bootstrap.CityDistrict = new Stage9FCityDistrict();
        bootstrap.CityDistrict.BuildDistrict(ArenaCitySeed, ArenaCityBuildings, Stage9ARtsBootstrap.SampleBaseTerrainY, grid, cleanCells, null, excludeRects, null);
        BakeHeightMilli(grid);

        var cfg = SimConfig.CreateDefault();
        cfg.AllowTankWading = true;
        cfg.EnableParallel = true;
        cfg.EnableOutpostMode = true;
        cfg.EnableLogisticsState = true;

        blueDepotAmmo = 400;
        blueDepotFuelMilli = 600000;
        redDepotAmmo = 400;
        redDepotFuelMilli = 600000;
        blueResupplyTicksCount = 0;
        redResupplyTicksCount = 0;

        for (int s = 0; s < 3; s++)
        {
            blueSquadIds[s].Clear();
            redSquadIds[s].Clear();
            blueSquadOrders[s] = "IDLE";
            redSquadOrders[s] = "IDLE";
            blueSquadVia[s] = "";
            blueViaPending[s] = false;
            blueOrderIssuedSimSec[s] = 0.0;
            blueEffectiveTargetKey[s] = "";
            redSquadVia[s] = "";
            redViaPending[s] = false;
            redOrderIssuedSimSec[s] = 0.0;
            redEffectiveTargetKey[s] = "";
        }
        debugBlueOrderFlips = 0;
        debugBlueViaBacktracksBlocked = 0;
        debugRedOrderFlips = 0;
        debugRedViaBacktracksBlocked = 0;

        bootstrap.InitializeLockstepWorld(grid, cfg, seed, maxTanks: 128, maxProjectiles: 1024, w =>
        {
            PopulateSymmetricArenaArmies(w, grid);
        }, Team.Blue);

        if (bootstrap.stage8Controller != null)
            bootstrap.stage8Controller.SetState("noon");

        BuildArena3DMarkers(bootstrap.World);
        if (bootstrap.cameraController != null)
            bootstrap.cameraController.FocusPoint(new Vector3(22f, 0f, -8f), 366f, 0f);

        battleStarted = startEngaged;
        isPaused = false;
        simAccum = 0f;
        lastOutpostSteppedTick = -1;
        redAiNextSimSec = 0.2;
        blueRuleNextSimSec = 0.2;
        nextTacticalSimSec = tacticalIntervalSec;
        nextStrategySimSec = strategyIntervalSec;
        lastStrategySimSec = -99.0;
        pendingStrategyRefresh = false;
        redNextTacticalSimSec = tacticalIntervalSec;
        redNextStrategySimSec = 14.0;
        redLastStrategySimSec = -99.0;
        redPendingStrategyRefresh = false;
        tacticalTurnParity = 0;
        openingLlmPrepPending = false;
        openingPrepDone = 0;
        openingPrepTotal = 0;
        bufferedBlueOpeningValid = false;
        bufferedRedOpeningValid = false;
        matchEndRecorded = false;
        UpdateBattleEventMasks(bootstrap.World, out prevOwnedMask, out prevAliveSquadMask);
    }

    static FixVec2 SnapWalkable(SimMapGrid map, int x, int z)
    {
        int cx = map.WorldToCellX(Fix32.FromInt(x));
        int cz = map.WorldToCellZ(Fix32.FromInt(z));
        if (map.IsBlocked(cx, cz) && map.FindNearestWalkableCell(cx, cz, 24, false, out int nx, out int nz))
            return map.CellCenterWorld(nx, nz);
        return FixVec2.FromInts(x, z);
    }

    static void SpawnMountedBike(SimWorld w, int uid, FixVec2 pos, Fix32 facing)
    {
        int bid = w.SpawnBike(pos, facing);
        if (bid >= 0)
        {
            w.Tanks[uid].MountedBikeId = bid;
            w.Bikes[bid].RiderUnitId = uid;
            w.Bikes[bid].ReservedByUnitId = uid;
        }
    }

    void PopulateSymmetricArenaArmies(SimWorld w, SimMapGrid grid)
    {
        blueDepotPos = SnapWalkable(grid, -82, -10);
        redDepotPos = SnapWalkable(grid, 126, -10);

        // S1 / R1: 6 Heavy Tanks (Armor Mainline)
        for (int i = 0; i < 6; i++)
        {
            int r = i / 2, c = i % 2;
            int bz = -20 + r * 10;
            int bx = -86 + c * 9;
            int rx = 122 + c * 9;
            blueSquadIds[0].Add(w.SpawnTank(Team.Blue, FixVec2.FromInts(bx, bz), Fix32.Zero));
            redSquadIds[0].Add(w.SpawnTank(Team.Red, FixVec2.FromInts(rx, bz), Fix32.Pi));
        }

        // S2 / R2: 8 Riflemen + 4 Snipers per side, ALL 12 per side pre-mounted on 12 E-Motos (24 <= MaxBikes 32)
        for (int i = 0; i < 8; i++)
        {
            int r = i / 4, c = i % 4;
            int bz = 14 + r * 7;
            int bx = -78 + c * 5;
            int rx = 104 + c * 5;
            FixVec2 bPos = FixVec2.FromInts(bx, bz);
            FixVec2 rPos = FixVec2.FromInts(rx, bz);

            int bUid = w.SpawnUnit(UnitKind.Rifleman, Team.Blue, bPos, Fix32.Zero);
            blueSquadIds[1].Add(bUid);
            SpawnMountedBike(w, bUid, bPos, Fix32.Zero);

            int rUid = w.SpawnUnit(UnitKind.Rifleman, Team.Red, rPos, Fix32.Pi);
            redSquadIds[1].Add(rUid);
            SpawnMountedBike(w, rUid, rPos, Fix32.Pi);
        }
        for (int i = 0; i < 4; i++)
        {
            int bx = -84 + i * 4;
            int rx = 112 + i * 4;
            FixVec2 bPos = FixVec2.FromInts(bx, 30);
            FixVec2 rPos = FixVec2.FromInts(rx, 30);

            int bUid = w.SpawnUnit(UnitKind.Sniper, Team.Blue, bPos, Fix32.Zero);
            blueSquadIds[1].Add(bUid);
            SpawnMountedBike(w, bUid, bPos, Fix32.Zero);

            int rUid = w.SpawnUnit(UnitKind.Sniper, Team.Red, rPos, Fix32.Pi);
            redSquadIds[1].Add(rUid);
            SpawnMountedBike(w, rUid, rPos, Fix32.Pi);
        }

        // S3 / R3: 3 Pure Aerial Bombing Drones per side
        for (int d = 0; d < 3; d++)
        {
            int dz = -46 + d * 8;
            blueSquadIds[2].Add(w.SpawnUnit(UnitKind.Drone, Team.Blue, FixVec2.FromInts(-88, dz), Fix32.Zero));
            redSquadIds[2].Add(w.SpawnUnit(UnitKind.Drone, Team.Red, FixVec2.FromInts(128, dz), Fix32.Pi));
        }

        w.FormInfantrySquads(6);
        w.ConfigureDefaultOutposts(startingTickets: 500);
        w.SyncAllSnapshotsToCurrent();
    }

    static void BakeHeightMilli(SimMapGrid grid)
    {
        var heights = new short[grid.Width * grid.Height];
        for (int cz = 0; cz < grid.Height; cz++)
        {
            for (int cx = 0; cx < grid.Width; cx++)
            {
                FixVec2 c = grid.CellCenterWorld(cx, cz);
                float wx = c.X.Raw / 65536f;
                float wz = c.Z.Raw / 65536f;
                float y = Stage9ARtsBootstrap.SampleBaseTerrainY(wx, wz);
                int milli = Mathf.Clamp(Mathf.RoundToInt(y * 1000f), short.MinValue, short.MaxValue);
                heights[cz * grid.Width + cx] = (short)milli;
            }
        }
        grid.SetHeightMilli(heights);
    }

    void CleanupArenaMarkers()
    {
        if (arenaMarkersRoot != null) Destroy(arenaMarkersRoot);
        arenaMarkersRoot = null;
        gridLinesRoot = null;
        outpostFlagRenderers.Clear();
        outpostRingRenderers.Clear();
        squadRouteLines.Clear();
    }

    void BuildArena3DMarkers(SimWorld w)
    {
        CleanupArenaMarkers();
        if (w == null) return;

        arenaMarkersRoot = new GameObject("Stage10B_ArenaMarkers");
        Shader unlitSh = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");

        // 1) Outposts A/B/C
        for (int i = 0; i < w.OutpostCount; i++)
        {
            ref readonly OutpostState op = ref w.Outposts[i];
            float ox = Stage9ARtsBootstrap.ToFloat(op.Pos.X);
            float oz = Stage9ARtsBootstrap.ToFloat(op.Pos.Z);
            float oy = Stage9ARtsBootstrap.SampleBaseTerrainY(ox, oz);
            float rad = Stage9ARtsBootstrap.ToFloat(op.CaptureRadius);

            var node = new GameObject($"Outpost_{(char)('A' + i)}");
            node.transform.SetParent(arenaMarkersRoot.transform, false);
            node.transform.position = new Vector3(ox, oy, oz);

            var pole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Destroy(pole.GetComponent<Collider>());
            pole.transform.SetParent(node.transform, false);
            pole.transform.localPosition = new Vector3(0f, 5.2f, 0f);
            pole.transform.localScale = new Vector3(0.45f, 5.2f, 0.45f);
            pole.GetComponent<MeshRenderer>().sharedMaterial = new Material(unlitSh) { color = new Color(0.24f, 0.27f, 0.32f, 1f) };

            var flag = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(flag.GetComponent<Collider>());
            flag.transform.SetParent(node.transform, false);
            flag.transform.localPosition = new Vector3(0f, 11.0f, 0f);
            flag.transform.localScale = new Vector3(2.8f, 1.8f, 2.8f);
            var fMr = flag.GetComponent<MeshRenderer>();
            fMr.sharedMaterial = new Material(unlitSh) { color = new Color(0.84f, 0.84f, 0.84f, 1f) };
            outpostFlagRenderers.Add(fMr);

            var ringGo = new GameObject("CaptureRing");
            ringGo.layer = Stage8Layers.FX;
            ringGo.transform.SetParent(node.transform, false);
            var lr = ringGo.AddComponent<LineRenderer>();
            lr.useWorldSpace = false;
            lr.loop = true;
            lr.positionCount = 48;
            lr.startWidth = 0.42f;
            lr.endWidth = 0.42f;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.material = new Material(unlitSh) { color = new Color(0.90f, 0.90f, 0.90f, 0.85f), renderQueue = 3140 };
            for (int k = 0; k < 48; k++)
            {
                float ang = k * Mathf.PI * 2f / 48f;
                float lx = Mathf.Cos(ang) * rad;
                float lz = Mathf.Sin(ang) * rad;
                float ly = Stage9ARtsBootstrap.SampleBaseTerrainY(ox + lx, oz + lz) - oy + 0.45f;
                lr.SetPosition(k, new Vector3(lx, ly, lz));
            }
            outpostRingRenderers.Add(lr);
        }

        // 2) Depots
        CreateDepotRingVisual("BlueDepot", blueDepotPos, new Color(0.20f, 0.78f, 1.0f, 0.90f), unlitSh);
        CreateDepotRingVisual("RedDepot", redDepotPos, new Color(1.0f, 0.34f, 0.28f, 0.90f), unlitSh);

        // 3) 4x3 Tactical Grid Lines on terrain
        gridLinesRoot = new GameObject("TacticalGrid4x3");
        gridLinesRoot.transform.SetParent(arenaMarkersRoot.transform, false);
        var gridMat = new Material(unlitSh) { color = new Color(0.95f, 0.92f, 0.65f, 0.42f), renderQueue = 3132 };
        float[] xs = TacticalGridMap.ColEdgesX;
        float[] zs = TacticalGridMap.RowEdgesZ;
        for (int xi = 0; xi < xs.Length; xi++)
            CreateTerrainPolyline(gridLinesRoot.transform, $"GridX_{xi}", new Vector2(xs[xi], zs[0]), new Vector2(xs[xi], zs[zs.Length - 1]), 24, gridMat, 0.30f);
        for (int zi = 0; zi < zs.Length; zi++)
            CreateTerrainPolyline(gridLinesRoot.transform, $"GridZ_{zi}", new Vector2(xs[0], zs[zi]), new Vector2(xs[xs.Length - 1], zs[zi]), 32, gridMat, 0.30f);
        gridLinesRoot.SetActive(showGridOverlay);

        // 4) Blue S1 / S2 / S3 Live Route Polylines
        Color[] routeCols =
        {
            new Color(0.25f, 0.88f, 1.0f, 0.92f), // S1 Cyan
            new Color(0.45f, 1.0f, 0.55f, 0.92f), // S2 Lime
            new Color(1.0f, 0.78f, 0.28f, 0.92f)  // S3 Amber
        };
        for (int s = 0; s < 3; s++)
        {
            var rGo = new GameObject($"Route_S{s + 1}");
            rGo.layer = Stage8Layers.FX;
            rGo.transform.SetParent(arenaMarkersRoot.transform, false);
            var lr = rGo.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.loop = false;
            lr.positionCount = 0;
            lr.startWidth = 0.62f;
            lr.endWidth = 0.62f;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.material = new Material(unlitSh) { color = routeCols[s], renderQueue = 3145 };
            squadRouteLines.Add(lr);
        }
    }

    static void CreateTerrainPolyline(Transform parent, string nm, Vector2 p0, Vector2 p1, int segs, Material mat, float width)
    {
        var go = new GameObject(nm);
        go.layer = Stage8Layers.FX;
        go.transform.SetParent(parent, false);
        var lr = go.AddComponent<LineRenderer>();
        lr.useWorldSpace = true;
        lr.loop = false;
        lr.positionCount = segs + 1;
        lr.startWidth = width;
        lr.endWidth = width;
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        lr.receiveShadows = false;
        lr.material = mat;
        for (int i = 0; i <= segs; i++)
        {
            float t = i / (float)segs;
            float x = Mathf.Lerp(p0.x, p1.x, t);
            float z = Mathf.Lerp(p0.y, p1.y, t);
            float y = Stage9ARtsBootstrap.SampleBaseTerrainY(x, z) + 0.35f;
            lr.SetPosition(i, new Vector3(x, y, z));
        }
    }

    void UpdateSquadRouteLines(SimWorld w)
    {
        if (w == null || squadRouteLines.Count < 3) return;
        for (int s = 0; s < 3; s++)
        {
            var lr = squadRouteLines[s];
            string ord = (blueSquadOrders[s] ?? "IDLE").ToUpperInvariant();
            if (ord == "IDLE" || ord == "D" || !TryGetSquadCentroid(w, blueSquadIds[s], out Vector2 cur))
            {
                lr.positionCount = 0;
                continue;
            }

            Vector2 finalTarget;
            if (ord == "E")
                finalTarget = new Vector2(Stage9ARtsBootstrap.ToFloat(blueDepotPos.X), Stage9ARtsBootstrap.ToFloat(blueDepotPos.Z));
            else
            {
                int opIdx = ord == "A" ? 0 : (ord == "C" ? 2 : 1);
                if (opIdx < w.OutpostCount)
                    finalTarget = new Vector2(Stage9ARtsBootstrap.ToFloat(w.Outposts[opIdx].Pos.X), Stage9ARtsBootstrap.ToFloat(w.Outposts[opIdx].Pos.Z));
                else
                {
                    lr.positionCount = 0;
                    continue;
                }
            }

            if (blueViaPending[s])
            {
                Vector2 wp = new Vector2(Stage9ARtsBootstrap.ToFloat(blueViaTarget[s].X), Stage9ARtsBootstrap.ToFloat(blueViaTarget[s].Z));
                lr.positionCount = 3;
                lr.SetPosition(0, SampleRoutePt(cur, s == 2 ? 7.0f : 1.0f));
                lr.SetPosition(1, SampleRoutePt(wp, s == 2 ? 7.0f : 1.0f));
                lr.SetPosition(2, SampleRoutePt(finalTarget, s == 2 ? 7.0f : 1.0f));
            }
            else
            {
                lr.positionCount = 2;
                lr.SetPosition(0, SampleRoutePt(cur, s == 2 ? 7.0f : 1.0f));
                lr.SetPosition(1, SampleRoutePt(finalTarget, s == 2 ? 7.0f : 1.0f));
            }
        }
    }

    static Vector3 SampleRoutePt(Vector2 p, float hOffset)
    {
        return new Vector3(p.x, Stage9ARtsBootstrap.SampleBaseTerrainY(p.x, p.y) + hOffset, p.y);
    }

    static bool TryGetSquadCentroid(SimWorld w, List<int> ids, out Vector2 centroid)
    {
        centroid = Vector2.zero;
        if (w == null || ids == null) return false;
        int alive = 0;
        float sx = 0f, sz = 0f;
        for (int i = 0; i < ids.Count; i++)
        {
            int id = ids[i];
            if (id < 0 || id >= w.TankCount || w.Tanks[id].Alive == 0) continue;
            sx += Stage9ARtsBootstrap.ToFloat(w.Tanks[id].Pos.X);
            sz += Stage9ARtsBootstrap.ToFloat(w.Tanks[id].Pos.Z);
            alive++;
        }
        if (alive == 0) return false;
        centroid = new Vector2(sx / alive, sz / alive);
        return true;
    }

    void CreateDepotRingVisual(string nm, FixVec2 centerPos, Color col, Shader unlitSh)
    {
        float dx = Stage9ARtsBootstrap.ToFloat(centerPos.X);
        float dz = Stage9ARtsBootstrap.ToFloat(centerPos.Z);
        float dy = Stage9ARtsBootstrap.SampleBaseTerrainY(dx, dz);

        var go = new GameObject(nm);
        go.transform.SetParent(arenaMarkersRoot.transform, false);
        go.transform.position = new Vector3(dx, dy, dz);

        var crate = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(crate.GetComponent<Collider>());
        crate.transform.SetParent(go.transform, false);
        crate.transform.localPosition = new Vector3(0f, 2.0f, 0f);
        crate.transform.localScale = new Vector3(3.6f, 2.2f, 3.6f);
        crate.GetComponent<MeshRenderer>().sharedMaterial = new Material(unlitSh) { color = col };

        var ringGo = new GameObject("DepotRing");
        ringGo.layer = Stage8Layers.FX;
        ringGo.transform.SetParent(go.transform, false);
        var lr = ringGo.AddComponent<LineRenderer>();
        lr.useWorldSpace = false;
        lr.loop = true;
        lr.positionCount = 56;
        lr.startWidth = 0.45f;
        lr.endWidth = 0.45f;
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        lr.receiveShadows = false;
        lr.material = new Material(unlitSh) { color = col, renderQueue = 3138 };
        const float radius = 36f;
        for (int k = 0; k < 56; k++)
        {
            float ang = k * Mathf.PI * 2f / 56f;
            float lx = Mathf.Cos(ang) * radius;
            float lz = Mathf.Sin(ang) * radius;
            float ly = Stage9ARtsBootstrap.SampleBaseTerrainY(dx + lx, dz + lz) - dy + 0.40f;
            lr.SetPosition(k, new Vector3(lx, ly, lz));
        }
    }

    void UpdateOutpostBeaconVisuals(SimWorld w)
    {
        if (w == null) return;
        for (int i = 0; i < w.OutpostCount && i < outpostFlagRenderers.Count; i++)
        {
            ref readonly OutpostState op = ref w.Outposts[i];
            Color col = op.Contested != 0
                ? new Color(1.0f, 0.68f, 0.12f, 1f)
                : (op.Owner == 1
                    ? new Color(0.18f, 0.68f, 1.0f, 1f)
                    : (op.Owner == 2
                        ? new Color(1.0f, 0.28f, 0.22f, 1f)
                        : new Color(0.82f, 0.82f, 0.82f, 1f)));
            outpostFlagRenderers[i].material.color = col;
            outpostRingRenderers[i].material.color = new Color(col.r, col.g, col.b, 0.85f);
        }
    }

    // -------------------------------------------------------------------------
    // Update & Fair Simulation Step
    // -------------------------------------------------------------------------
    void Update()
    {
        if (inFlightTask != null && inFlightTask.IsCompleted)
        {
            var sw = Stopwatch.StartNew();
            LlmCallResult res;
            try
            {
                res = inFlightTask.Result;
            }
            catch (Exception ex)
            {
                TacticalSnapshot s = BuildTacticalSnapshot(activeRequestSide);
                PromptPayload p = BuildPromptForCurrentTab(in s);
                res = TraditionalRtsAi.BuildFallback(currentTab, in p, in s, "FALLBACK_UNREACHABLE", BackendLabel, reqWallSw.Elapsed.TotalMilliseconds, ex.Message);
            }
            sw.Stop();
            OnLlmTaskCompleted(res, sw.Elapsed.TotalMilliseconds);
        }

        if (!isRequestBusy && llmQueue.Count > 0)
            PumpLlmQueue();

        if (inFlightPermTask != null && inFlightPermTask.IsCompleted)
        {
            try { lastPermResult = inFlightPermTask.Result; }
            catch (Exception ex)
            {
                lastPermResult = new PermutationTestResult { DetailSummary = $"乱序检测异常: {ex.Message}" };
            }
            inFlightPermTask = null;
            isRequestBusy = false;
            if (lastPermResult != null) SetActionBanner(lastPermResult.DetailSummary);
        }

        if (IsArenaActive && bootstrap != null && bootstrap.World != null && !bootstrap.IsAutomatedMode)
        {
            StepArenaSimulation(Time.deltaTime);
        }

        if (!IsActive) return;

        float dtMs = Time.unscaledDeltaTime * 1000f;
        liveTelemetryFrames++;
        if (dtMs > liveWindowMaxMs) liveWindowMaxMs = dtMs;
        float elapsed = Time.realtimeSinceStartup - liveTelemetryWindowStart;
        if (elapsed >= 0.75f && liveTelemetryFrames > 0)
        {
            liveFps = liveTelemetryFrames / elapsed;
            liveMaxFrameMs = liveWindowMaxMs;
            liveTelemetryWindowStart = Time.realtimeSinceStartup;
            liveTelemetryFrames = 0;
            liveWindowMaxMs = 0f;
        }

        if (IsArenaActive && !benchActive && !selfCheckRunning && newsAutoLoopEnabled && !isRequestBusy &&
            currentTab == LlmTaskType.NewsHeadlines && Time.realtimeSinceStartup >= nextNewsAutoAt)
        {
            nextNewsAutoAt = Time.realtimeSinceStartup + newsIntervalSec;
            TriggerCurrentTaskNow(applyOrders: false);
        }
    }

    void StepArenaSimulation(float dt)
    {
        SimWorld w = bootstrap.World;
        if (!isPaused)
        {
            float spdMul = (matchEvalAutoLoop && !isRequestBusy && llmQueue.Count == 0 && matchEvalSimSpeed > 1.0f) ? matchEvalSimSpeed : 1.0f;
            int maxSteps = spdMul > 1.5f ? 24 : 5;
            simAccum += Mathf.Min(dt, 0.25f) * spdMul;
            int steps = 0;
            while (simAccum >= FixedSimDt && steps < maxSteps)
            {
                if (battleStarted)
                {
                    simSw.Restart();
                    w.Step();
                    simSw.Stop();
                    bootstrap.FlushExternalStepMetrics(simSw.Elapsed.TotalMilliseconds);
                    if (w.CurrentTick != lastOutpostSteppedTick && (w.CurrentTick % 20) == 0)
                    {
                        lastOutpostSteppedTick = w.CurrentTick;
                        StepSymmetricDepotResupply(w);
                    }
                    StepArenaCommanders(w);
                    if (w.WinnerTeam != 0 && !matchEndRecorded)
                    {
                        matchEndRecorded = true;
                        float endSec = w.CurrentTick / 20f;
                        AppendBattleChronicle($"[{endSec:0.0}s 终局] {(w.WinnerTeam == 1 ? "蓝军" : "红军")}获胜! 票数 蓝{w.BlueTickets}:红{w.RedTickets}");
                        SaveMatchDecisionLogToDisk(autoSaved: true);
                    }
                }
                else
                {
                    w.SyncAllSnapshotsToCurrent();
                }
                simAccum -= FixedSimDt;
                steps++;
            }
            UpdateOutpostBeaconVisuals(w);
            UpdateSquadRouteLines(w);
            bootstrap.SyncVisuals(Mathf.Clamp01(simAccum / FixedSimDt), dt);
        }
        else
        {
            UpdateSquadRouteLines(w);
            bootstrap.SyncVisuals(1f, 0f);
        }
    }

    void StepSymmetricDepotResupply(SimWorld w)
    {
        const long rSq = (36L * 65536L) * (36L * 65536L);
        for (int i = 0; i < w.TankCount; i++)
        {
            ref readonly TankState u = ref w.Tanks[i];
            if (u.Alive == 0) continue;

            if (u.Team == Team.Blue && (blueDepotAmmo > 0 || blueDepotFuelMilli > 0))
            {
                long dx = u.Pos.X.Raw - blueDepotPos.X.Raw;
                long dz = u.Pos.Z.Raw - blueDepotPos.Z.Raw;
                if (dx * dx + dz * dz <= rSq)
                {
                    int addA = blueDepotAmmo > 0 && u.Ammo < u.MaxAmmo ? Math.Min(4, Math.Min(u.MaxAmmo - u.Ammo, blueDepotAmmo)) : 0;
                    int addF = blueDepotFuelMilli > 0 && u.MaxFuelMilli > 0 && u.FuelMilli < u.MaxFuelMilli
                        ? Math.Min(12000, Math.Min(u.MaxFuelMilli - u.FuelMilli, blueDepotFuelMilli)) : 0;
                    int repHp = u.Hp < u.MaxHp ? 5 : 0;
                    if (addA > 0 || addF > 0 || repHp > 0)
                    {
                        w.ResupplyUnit(i, addA, addF, repHp);
                        blueDepotAmmo -= addA;
                        blueDepotFuelMilli -= addF;
                        blueResupplyTicksCount++;
                    }
                }
            }
            else if (u.Team == Team.Red && (redDepotAmmo > 0 || redDepotFuelMilli > 0))
            {
                long dx = u.Pos.X.Raw - redDepotPos.X.Raw;
                long dz = u.Pos.Z.Raw - redDepotPos.Z.Raw;
                if (dx * dx + dz * dz <= rSq)
                {
                    int addA = redDepotAmmo > 0 && u.Ammo < u.MaxAmmo ? Math.Min(4, Math.Min(u.MaxAmmo - u.Ammo, redDepotAmmo)) : 0;
                    int addF = redDepotFuelMilli > 0 && u.MaxFuelMilli > 0 && u.FuelMilli < u.MaxFuelMilli
                        ? Math.Min(12000, Math.Min(u.MaxFuelMilli - u.FuelMilli, redDepotFuelMilli)) : 0;
                    int repHp = u.Hp < u.MaxHp ? 5 : 0;
                    if (addA > 0 || addF > 0 || repHp > 0)
                    {
                        w.ResupplyUnit(i, addA, addF, repHp);
                        redDepotAmmo -= addA;
                        redDepotFuelMilli -= addF;
                        redResupplyTicksCount++;
                    }
                }
            }
        }
    }

    void StepArenaCommanders(SimWorld w)
    {
        if (!battleStarted || w.WinnerTeam != 0) return;
        double simSec = w.CurrentTick / 20.0;

        // Advance two-stage detour waypoints symmetrically for Blue & Red
        AdvanceSideWaypoints(w, Team.Blue, blueSquadIds, blueSquadOrders, blueSquadVia, blueViaPending, blueViaTarget, blueEffectiveTargetKey);
        AdvanceSideWaypoints(w, Team.Red,  redSquadIds,  redSquadOrders,  redSquadVia,  redViaPending,  redViaTarget,  redEffectiveTargetKey);

        if (redMode == RedControlMode.RuleAi && simSec >= redAiNextSimSec)
        {
            redAiNextSimSec = simSec + 6.5;
            TacticalSnapshot snap = BuildTacticalSnapshot(Team.Red);
            TraditionalRtsAi.DecideOrders(in snap, isBlue: false, out string r1, out string r2, out string r3);
            ApplyTeamOrders(w, Team.Red, r1, r2, r3);
        }

        if (blueMode == BlueControlMode.RuleAi && simSec >= blueRuleNextSimSec)
        {
            blueRuleNextSimSec = simSec + 6.5;
            TacticalSnapshot snap = BuildTacticalSnapshot(Team.Blue);
            TraditionalRtsAi.DecideOrders(in snap, isBlue: true, out string b1, out string b2, out string b3);
            ApplyTeamOrders(w, Team.Blue, b1, b2, b3);
        }

        UpdateBattleEventMasks(w, out int curOwned, out int curAlive);
        if (curOwned != prevOwnedMask || curAlive != prevAliveSquadMask)
        {
            bool squadWipedEvent = curAlive != prevAliveSquadMask;
            prevOwnedMask = curOwned;
            prevAliveSquadMask = curAlive;
            if (squadWipedEvent && reasoningMode == ReasoningLayerMode.DualHierarchical)
            {
                if (blueMode == BlueControlMode.Llm && simSec - lastStrategySimSec >= 18.0)
                    pendingStrategyRefresh = true;
                if (redMode == RedControlMode.Llm && simSec - redLastStrategySimSec >= 18.0)
                    redPendingStrategyRefresh = true;
            }
            RecordBattleTransitionChronicle(w, simSec);
        }

        // Fair Mirror Dual-LLM / Single-LLM Scheduler (freezes when paused!)
        if ((!benchActive || matchEvalAutoLoop) && !selfCheckRunning && !isPaused && autoLoopEnabled &&
            (blueMode == BlueControlMode.Llm || redMode == RedControlMode.Llm) &&
            currentTab == LlmTaskType.MultiSquadChoice)
        {
            bool bStratDue = blueMode == BlueControlMode.Llm && reasoningMode == ReasoningLayerMode.DualHierarchical &&
                             (pendingStrategyRefresh || simSec >= nextStrategySimSec);
            bool rStratDue = redMode == RedControlMode.Llm && reasoningMode == ReasoningLayerMode.DualHierarchical &&
                             (redPendingStrategyRefresh || simSec >= redNextStrategySimSec);
            if (bStratDue)
            {
                pendingStrategyRefresh = false;
                nextStrategySimSec = simSec + strategyIntervalSec;
                lastStrategySimSec = simSec;
                EnqueueLlmReq(new PendingLlmReq { Side = Team.Blue, Task = LlmTaskType.StrategicPlan });
            }
            if (rStratDue)
            {
                redPendingStrategyRefresh = false;
                redNextStrategySimSec = simSec + strategyIntervalSec;
                redLastStrategySimSec = simSec;
                EnqueueLlmReq(new PendingLlmReq { Side = Team.Red, Task = LlmTaskType.StrategicPlan });
            }

            bool bTactDue = blueMode == BlueControlMode.Llm && simSec >= nextTacticalSimSec;
            bool rTactDue = redMode == RedControlMode.Llm && simSec >= redNextTacticalSimSec;
            if (bTactDue || rTactDue)
            {
                bool blueFirst = (tacticalTurnParity++ % 2) == 0;
                if (blueFirst)
                {
                    if (bTactDue) { nextTacticalSimSec = simSec + tacticalIntervalSec; EnqueueLlmReq(new PendingLlmReq { Side = Team.Blue, Task = LlmTaskType.MultiSquadChoice, ApplyOrders = true }); }
                    if (rTactDue) { redNextTacticalSimSec = simSec + tacticalIntervalSec; EnqueueLlmReq(new PendingLlmReq { Side = Team.Red, Task = LlmTaskType.MultiSquadChoice, ApplyOrders = true }); }
                }
                else
                {
                    if (rTactDue) { redNextTacticalSimSec = simSec + tacticalIntervalSec; EnqueueLlmReq(new PendingLlmReq { Side = Team.Red, Task = LlmTaskType.MultiSquadChoice, ApplyOrders = true }); }
                    if (bTactDue) { nextTacticalSimSec = simSec + tacticalIntervalSec; EnqueueLlmReq(new PendingLlmReq { Side = Team.Blue, Task = LlmTaskType.MultiSquadChoice, ApplyOrders = true }); }
                }
            }
            PumpLlmQueue();
        }
    }

    void AdvanceSideWaypoints(SimWorld w, Team team, List<int>[] squads, string[] orders, string[] vias, bool[] viaPending, FixVec2[] viaTargets, string[] effKeys)
    {
        for (int s = 0; s < 3; s++)
        {
            if (!viaPending[s]) continue;
            if (!TryGetSquadCentroid(w, squads[s], out Vector2 cur))
            {
                viaPending[s] = false;
                vias[s] = "";
                effKeys[s] = "";
                continue;
            }
            float wx = Stage9ARtsBootstrap.ToFloat(viaTargets[s].X);
            float wz = Stage9ARtsBootstrap.ToFloat(viaTargets[s].Z);
            if ((cur - new Vector2(wx, wz)).sqrMagnitude <= 18f * 18f)
            {
                viaPending[s] = false;
                vias[s] = "";
                effKeys[s] = $"{orders[s]}|";
                ExecuteSquadOrder(w, team, squads[s], orders[s]);
                string tag = team == Team.Blue ? $"S{s + 1}" : $"R{s + 1}";
                SetActionBanner($"{tag} 已完成绕路途经点，直扑目标 {orders[s]} 点！");
            }
        }
    }

    void RecordBattleTransitionChronicle(SimWorld w, double simSec)
    {
        if (w == null || w.OutpostCount < 3) return;
        string[] opTxt = new string[3];
        for (int o = 0; o < 3; o++)
        {
            ref readonly OutpostState op = ref w.Outposts[o];
            opTxt[o] = op.Contested != 0 ? "争" : (op.Owner == 1 ? "蓝" : (op.Owner == 2 ? "红" : "中"));
        }
        int s1 = CountSquadAlive(w, blueSquadIds[0]), s2 = CountSquadAlive(w, blueSquadIds[1]), s3 = CountSquadAlive(w, blueSquadIds[2]);
        int r1 = CountSquadAlive(w, redSquadIds[0]), r2 = CountSquadAlive(w, redSquadIds[1]), r3 = CountSquadAlive(w, redSquadIds[2]);
        AppendBattleChronicle($"[{simSec:0.0}s 战况] 票{w.BlueTickets}:{w.RedTickets} 据点A:{opTxt[0]}/B:{opTxt[1]}/C:{opTxt[2]} | 存活 蓝({s1}/{s2}/{s3}) 红({r1}/{r2}/{r3})");
    }

    void UpdateBattleEventMasks(SimWorld w, out int ownedMask, out int aliveMask)
    {
        ownedMask = 0;
        aliveMask = 0;
        if (w == null) return;
        for (int o = 0; o < 3 && o < w.OutpostCount; o++)
        {
            ownedMask |= (w.Outposts[o].Owner & 3) << (o * 2);
        }
        for (int s = 0; s < 3; s++)
        {
            if (CountSquadAlive(w, blueSquadIds[s]) > 0) aliveMask |= (1 << s);
            if (CountSquadAlive(w, redSquadIds[s]) > 0) aliveMask |= (1 << (s + 3));
        }
    }

    static int CountSquadAlive(SimWorld w, List<int> ids)
    {
        int c = 0;
        for (int i = 0; i < ids.Count; i++)
        {
            int id = ids[i];
            if (id >= 0 && id < w.TankCount && w.Tanks[id].Alive != 0) c++;
        }
        return c;
    }

    static bool SegmentIntersectsM2Lake(Vector2 a, Vector2 b)
    {
        for (int i = 0; i <= 8; i++)
        {
            float t = i / 8f;
            float x = Mathf.Lerp(a.x, b.x, t);
            float z = Mathf.Lerp(a.y, b.y, t);
            if (x >= -38f && x <= 22f && z >= -30f && z <= 30f)
                return true;
        }
        return false;
    }

    bool TryResolveOrderWorldPos(SimWorld w, Team team, string ord, out Vector2 pos)
    {
        if (ord == "E")
        {
            FixVec2 dp = team == Team.Blue ? blueDepotPos : redDepotPos;
            pos = new Vector2(Stage9ARtsBootstrap.ToFloat(dp.X), Stage9ARtsBootstrap.ToFloat(dp.Z));
            return true;
        }
        if (ord == "A" || ord == "B" || ord == "C")
        {
            int opIdx = ord == "A" ? 0 : (ord == "C" ? 2 : 1);
            if (w != null && opIdx < w.OutpostCount)
            {
                pos = new Vector2(Stage9ARtsBootstrap.ToFloat(w.Outposts[opIdx].Pos.X), Stage9ARtsBootstrap.ToFloat(w.Outposts[opIdx].Pos.Z));
                return true;
            }
        }
        pos = Vector2.zero;
        return false;
    }

    static bool IsSquadAllIdle(SimWorld w, List<int> ids)
    {
        for (int i = 0; i < ids.Count; i++)
        {
            int id = ids[i];
            if (id < 0 || id >= w.TankCount || w.Tanks[id].Alive == 0) continue;
            ref readonly TankState u = ref w.Tanks[id];
            if (u.OrderType != OrderType.None || u.Vel.X.Raw != 0 || u.Vel.Z.Raw != 0 || u.IsFiring != 0)
                return false;
        }
        return true;
    }

    void ApplyTeamOrders(SimWorld w, Team team, string o1, string o2, string o3, string v1 = "", string v2 = "", string v3 = "")
    {
        bool isBlue = team == Team.Blue;
        string[] orders = { o1, o2, o3 };
        string[] vias = { v1, v2, v3 };
        string[] store = isBlue ? blueSquadOrders : redSquadOrders;
        List<int>[] squads = isBlue ? blueSquadIds : redSquadIds;
        string[] squadVia = isBlue ? blueSquadVia : redSquadVia;
        bool[] viaPending = isBlue ? blueViaPending : redViaPending;
        FixVec2[] viaTargets = isBlue ? blueViaTarget : redViaTarget;
        double[] issuedSec = isBlue ? blueOrderIssuedSimSec : redOrderIssuedSimSec;
        string[] effKeys = isBlue ? blueEffectiveTargetKey : redEffectiveTargetKey;
        double simSec = w != null ? w.CurrentTick / 20.0 : 0.0;

        for (int s = 0; s < 3; s++)
        {
            if (CountSquadAlive(w, squads[s]) <= 0)
            {
                store[s] = "D";
                squadVia[s] = "";
                viaPending[s] = false;
                effKeys[s] = "D|";
                continue;
            }

            string prevOrd = store[s] ?? "IDLE";
            string ord = string.IsNullOrEmpty(orders[s]) ? "D" : orders[s].ToUpperInvariant();
            store[s] = ord;

            if (ord != prevOrd)
            {
                issuedSec[s] = simSec;
                if (!string.Equals(prevOrd, "IDLE", StringComparison.OrdinalIgnoreCase))
                {
                    if (isBlue) debugBlueOrderFlips++; else debugRedOrderFlips++;
                }
            }

            bool applySmartVia = isBlue || redMode == RedControlMode.Llm;
            if (applySmartVia)
            {
                string via = (s < 2 && (ord == "A" || ord == "B" || ord == "C")) ? TacticalGridMap.NormalizeViaCode(vias[s]) : "";
                if (!string.IsNullOrEmpty(via) && TacticalGridMap.TryGetSafeWaypoint(via, out float wx, out float wz))
                {
                    Vector2 wp = new Vector2(wx, wz);
                    bool nearTarget = TryResolveOrderWorldPos(w, team, ord, out Vector2 targetPos);
                    bool redundantTargetVia = (ord == "A" && via == "北2") || (ord == "C" && via == "南2");
                    if (redundantTargetVia)
                    {
                        via = "";
                    }
                    else if (TryGetSquadCentroid(w, squads[s], out Vector2 cur))
                    {
                        float dWaypoint = Vector2.Distance(cur, wp);
                        float dTarget = nearTarget ? Vector2.Distance(cur, targetPos) : 999f;
                        float dWayToTarget = nearTarget ? Vector2.Distance(wp, targetPos) : 0f;
                        string curGrid = TacticalGridMap.WorldToGridCode(cur.x, cur.y);
                        bool wrongNorthToSouth = cur.y > 18f && nearTarget && targetPos.y >= -15f && wp.y < -25f;
                        bool wrongSouthToNorth = cur.y < -18f && nearTarget && targetPos.y <= 15f && wp.y > 25f;
                        if (dWaypoint <= 22f || string.Equals(curGrid, via, StringComparison.Ordinal) || (nearTarget && dTarget <= 46f))
                        {
                            via = "";
                        }
                        else if (wrongNorthToSouth || wrongSouthToNorth)
                        {
                            via = "";
                            if (isBlue) debugBlueViaBacktracksBlocked++; else debugRedViaBacktracksBlocked++;
                        }
                        else if (nearTarget && dTarget <= dWayToTarget + 12f)
                        {
                            via = "";
                            if (isBlue) debugBlueViaBacktracksBlocked++; else debugRedViaBacktracksBlocked++;
                        }
                        else if (nearTarget && !SegmentIntersectsM2Lake(cur, targetPos) && (dWaypoint + dWayToTarget > dTarget * 1.65f))
                        {
                            via = "";
                            if (isBlue) debugBlueViaBacktracksBlocked++; else debugRedViaBacktracksBlocked++;
                        }
                    }
                }
                else
                {
                    via = "";
                }

                string effKey = ord + "|" + via;
                bool sameEff = string.Equals(effKey, effKeys[s], StringComparison.Ordinal);
                bool farFromGoal = TryResolveOrderWorldPos(w, team, ord, out Vector2 destPos)
                                && TryGetSquadCentroid(w, squads[s], out Vector2 curPos)
                                && Vector2.Distance(curPos, destPos) > 30f;
                if (sameEff && ord != "D" && !(farFromGoal && IsSquadAllIdle(w, squads[s])))
                {
                    continue; // Avoid re-issuing identical route mid-march
                }

                effKeys[s] = effKey;
                if (!string.IsNullOrEmpty(via) && TacticalGridMap.TryGetSafeWaypoint(via, out float tx, out float tz))
                {
                    squadVia[s] = via;
                    viaPending[s] = true;
                    viaTargets[s] = new FixVec2(Fix32.FromMilli((int)(tx * 1000f)), Fix32.FromMilli((int)(tz * 1000f)));
                    EnqueueAttackMoveToPos(w, team, squads[s], viaTargets[s]);
                    continue;
                }
                squadVia[s] = "";
                viaPending[s] = false;
            }

            ExecuteSquadOrder(w, team, squads[s], ord);
        }
    }

    static void EnqueueAttackMoveToPos(SimWorld w, Team team, List<int> unitIds, FixVec2 targetPos)
    {
        var alive = new List<int>(unitIds.Count);
        for (int i = 0; i < unitIds.Count; i++)
        {
            int id = unitIds[i];
            if (id >= 0 && id < w.TankCount && w.Tanks[id].Alive != 0) alive.Add(id);
        }
        if (alive.Count == 0) return;
        w.EnqueueCommand(new SimCommand
        {
            ExecuteTick = w.CurrentTick + w.Config.CommandDelayTicks,
            Type = CommandType.AttackMove,
            Team = team,
            TargetPos = targetPos,
            TargetUnitId = -1,
            UnitIds = alive.ToArray()
        });
    }

    void ExecuteSquadOrder(SimWorld w, Team team, List<int> unitIds, string orderCode)
    {
        if (w == null || unitIds == null || unitIds.Count == 0) return;
        var groundIds = new List<int>(unitIds.Count);
        var droneIds = new List<int>(unitIds.Count);
        for (int i = 0; i < unitIds.Count; i++)
        {
            int id = unitIds[i];
            if (id < 0 || id >= w.TankCount || w.Tanks[id].Alive == 0) continue;
            if (w.Tanks[id].Kind == UnitKind.Drone) droneIds.Add(id);
            else groundIds.Add(id);
        }
        if (groundIds.Count == 0 && droneIds.Count == 0) return;

        int execTick = w.CurrentTick + w.Config.CommandDelayTicks;
        if (orderCode == "D")
        {
            var all = new List<int>(groundIds.Count + droneIds.Count);
            all.AddRange(groundIds);
            all.AddRange(droneIds);
            w.EnqueueCommand(new SimCommand { ExecuteTick = execTick, Type = CommandType.Stop, Team = team, TargetUnitId = -1, UnitIds = all.ToArray() });
            return;
        }

        FixVec2 targetPos;
        CommandType cmdType;
        if (orderCode == "E")
        {
            targetPos = team == Team.Blue ? blueDepotPos : redDepotPos;
            cmdType = CommandType.Move;
        }
        else
        {
            int opIdx = orderCode == "A" ? 0 : (orderCode == "C" ? 2 : 1);
            targetPos = opIdx < w.OutpostCount ? w.Outposts[opIdx].Pos : FixVec2.Zero;
            cmdType = CommandType.AttackMove;
        }

        if (groundIds.Count > 0)
            w.EnqueueCommand(new SimCommand { ExecuteTick = execTick, Type = cmdType, Team = team, TargetPos = targetPos, TargetUnitId = -1, UnitIds = groundIds.ToArray() });
        if (droneIds.Count > 0)
            w.EnqueueCommand(new SimCommand { ExecuteTick = execTick, Type = cmdType, Team = team, TargetPos = targetPos, TargetUnitId = -1, UnitIds = droneIds.ToArray() });
    }

    // -------------------------------------------------------------------------
    // LLM Dispatch & Snapshot Builder
    // -------------------------------------------------------------------------
    LlmCallOptions BuildCallOptions(LlmTaskType task, string layerTag, bool? overrideThinking = null, Team side = Team.Blue)
    {
        bool think;
        if (overrideThinking.HasValue)
            think = overrideThinking.Value;
        else if (task == LlmTaskType.StrategicPlan)
            think = true;
        else if (task == LlmTaskType.MultiSquadChoice)
            think = reasoningMode == ReasoningLayerMode.SingleDeep;
        else
            think = freeTaskThinkingEnabled;

        bool isLowSpecNews = lowSpecNewsMode && task == LlmTaskType.NewsHeadlines;
        if (isLowSpecNews) think = false;

        bool isBlue = side == Team.Blue;
        int seed = fixedSeedMode ? (isBlue ? fixedSeedValue : (redFixedSeedOverride >= 0 ? redFixedSeedOverride : fixedSeedValue + 101)) : -1;
        double temp;
        if (isLowSpecNews)
            temp = fixedSeedMode ? 0.35 : 0.72;
        else if (fixedSeedMode)
            temp = think ? 0.20 : 0.05;
        else
            temp = task == LlmTaskType.StrategicPlan
                ? 0.80
                : ((task == LlmTaskType.NewsHeadlines || task == LlmTaskType.FreeChat) ? 0.72 : 0.65);

        return new LlmCallOptions
        {
            EnableThinking = think,
            Seed = seed,
            Temperature = temp,
            ChatHistory = task == LlmTaskType.FreeChat ? new List<KeyValuePair<string, string>>(chatHistoryPairs) : null,
            LayerTag = layerTag,
            ForcedDoctrine = isBlue ? forcedDoctrine : redForcedDoctrine,
            IsBlueTeam = isBlue,
            LowSpecNews = isLowSpecNews
        };
    }

    void EnqueueLlmReq(PendingLlmReq req)
    {
        foreach (var existing in llmQueue)
        {
            if (existing.Side == req.Side && existing.Task == req.Task)
                return;
        }
        if (isRequestBusy && activeRequestSide == req.Side &&
            pendingInFlightLayerTag.Contains(req.Task == LlmTaskType.StrategicPlan ? "战略" : "战术") &&
            !req.IsOpening)
        {
            return;
        }
        llmQueue.Enqueue(req);
    }

    void PumpLlmQueue()
    {
        if (isRequestBusy || llmQueue.Count == 0) return;
        PendingLlmReq next = llmQueue.Dequeue();
        DispatchPendingReq(next);
    }

    void DispatchPendingReq(PendingLlmReq req)
    {
        if (isRequestBusy) return;
        if (req.Task == LlmTaskType.StrategicPlan)
        {
            TriggerStrategicPlanForSide(req.Side, req.OverrideThinking, req.OverrideTimeoutMs, req.IsOpening);
            return;
        }
        TriggerTaskForSide(req.Side, req.Task, req.ApplyOrders, req.OverrideTimeoutMs, req.OverrideIncludePlan, req.OverrideThinking, req.IsOpening);
    }

    public void TriggerStrategicPlanNow(bool? overrideThinking = null, int? overrideTimeoutMs = null)
    {
        if (isRequestBusy) return;
        TriggerStrategicPlanForSide(Team.Blue, overrideThinking, overrideTimeoutMs, isOpening: false);
    }

    void TriggerStrategicPlanForSide(Team side, bool? overrideThinking, int? overrideTimeoutMs, bool isOpening)
    {
        if (isRequestBusy) return;
        var sw = Stopwatch.StartNew();
        bool isBlue = side == Team.Blue;
        activeRequestSide = side;
        activeRequestIsOpening = isOpening;

        TacticalSnapshot snap = BuildTacticalSnapshot(side);
        Dictionary<string, string> lastDiff = isBlue ? lastPromptFieldSnapshot : lastRedPromptFieldSnapshot;
        var prevDiffCopy = lastDiff != null ? new Dictionary<string, string>(lastDiff) : null;
        var nextDiff = new Dictionary<string, string>(48);
        StrategicDoctrine doc = isBlue ? forcedDoctrine : redForcedDoctrine;
        string lTag = (isBlue ? "蓝" : "红") + "·战略·高思";
        LlmCallOptions opts = BuildCallOptions(LlmTaskType.StrategicPlan, lTag, overrideThinking, side);
        opts.EnableThinking = true;
        string[] docOrder = LlamaServerHttpProvider.GetDoctrineOrderForCall(in opts, snap.SimSeconds);
        PromptPayload prompt = PromptBuilder.BuildStrategicPrompt(in snap, doc, prevDiffCopy, nextDiff, docOrder);
        if (isBlue) lastPromptFieldSnapshot = nextDiff; else lastRedPromptFieldSnapshot = nextDiff;
        if (isBlue || currentInspectPrompt.UserPlain == null) currentInspectPrompt = prompt;

        pendingInFlightLayerTag = opts.LayerTag;

        if (!llmEnabled || string.IsNullOrEmpty(LlmBaseUrl) || string.Equals(LlmBaseUrl, "none", StringComparison.OrdinalIgnoreCase))
        {
            var fb = TraditionalRtsAi.BuildFallback(LlmTaskType.StrategicPlan, in prompt, in snap, "FALLBACK_OFF", BackendLabel, 0.05, opts: opts);
            sw.Stop();
            pendingDispatchMs = sw.Elapsed.TotalMilliseconds;
            pendingApplyOrders = false;
            OnLlmTaskCompleted(fb, 0.0);
            return;
        }

        ResetStreamingBuffers();
        inFlightCts = new CancellationTokenSource();
        var provider = new LlamaServerHttpProvider(LlmBaseUrl, ModelName, BackendLabel);
        pendingApplyOrders = false;
        reqWallSw.Restart();
        inFlightTask = provider.EvaluateStrategicPlanAsync(snap, 520, overrideTimeoutMs ?? timeoutMsPref, opts, inFlightCts.Token, prevDiffCopy, null);
        isRequestBusy = true;
        sw.Stop();
        pendingDispatchMs = sw.Elapsed.TotalMilliseconds;
        if (benchActive && pendingDispatchMs > benchMaxMainThreadMs) benchMaxMainThreadMs = pendingDispatchMs;
    }

    public void TriggerCurrentTaskNow(
        bool? applyOrders = null,
        int? overrideTimeoutMs = null,
        LlmTaskType? overrideTask = null,
        bool? overrideIncludePlan = null,
        bool? overrideThinking = null)
    {
        if (isRequestBusy) return;
        LlmTaskType task = overrideTask ?? currentTab;
        if (task == LlmTaskType.StrategicPlan)
        {
            TriggerStrategicPlanForSide(Team.Blue, overrideThinking, overrideTimeoutMs, isOpening: false);
            return;
        }
        TriggerTaskForSide(Team.Blue, task, applyOrders, overrideTimeoutMs, overrideIncludePlan, overrideThinking, isOpening: false);
    }

    void TriggerTaskForSide(
        Team side,
        LlmTaskType task,
        bool? applyOrders,
        int? overrideTimeoutMs,
        bool? overrideIncludePlan,
        bool? overrideThinking,
        bool isOpening)
    {
        if (isRequestBusy) return;
        bool isBlue = side == Team.Blue;
        activeRequestSide = side;
        activeRequestIsOpening = isOpening;

        bool incPlan = overrideIncludePlan ?? includePlanInChoice;
        bool doApply = applyOrders ?? (task == LlmTaskType.MultiSquadChoice && autoExecuteChoiceOrders);
        if (!benchActive && doApply && task == LlmTaskType.MultiSquadChoice && isPaused)
            isPaused = false;

        var sw = Stopwatch.StartNew();
        TacticalSnapshot snap = BuildTacticalSnapshot(side);
        Dictionary<string, string> lastDiff = isBlue ? lastPromptFieldSnapshot : lastRedPromptFieldSnapshot;
        var prevDiffCopy = lastDiff != null ? new Dictionary<string, string>(lastDiff) : null;
        var nextDiff = new Dictionary<string, string>(48);
        PromptPayload prompt = task == LlmTaskType.MultiSquadChoice
            ? PromptBuilder.BuildTask1ChoicePrompt(in snap, incPlan, prevDiffCopy, nextDiff)
            : (task == LlmTaskType.NewsHeadlines
                ? (lowSpecNewsMode
                    ? PromptBuilder.BuildLowSpecNewsPrompt(in snap, headlineStyle, prevDiffCopy, nextDiff)
                    : PromptBuilder.BuildTask2HeadlinesPrompt(in snap, headlineStyle, prevDiffCopy, nextDiff))
                : PromptBuilder.BuildTask3ChatPrompt(in snap, chatInputText, prevDiffCopy, nextDiff));
        if (isBlue || task != LlmTaskType.MultiSquadChoice)
        {
            lastPromptFieldSnapshot = nextDiff;
            currentInspectPrompt = prompt;
        }
        else
        {
            lastRedPromptFieldSnapshot = nextDiff;
        }

        if (task == LlmTaskType.FreeChat)
            lastSentUserQuestion = string.IsNullOrWhiteSpace(chatInputText) ? "当前哪边占优？双方下一步怎么破局？" : chatInputText.Trim();

        string pfx = isBlue ? "蓝" : "红";
        string layerTag = task == LlmTaskType.MultiSquadChoice
            ? (reasoningMode == ReasoningLayerMode.DualHierarchical ? $"{pfx}·战术·低思" : (reasoningMode == ReasoningLayerMode.SingleDeep ? $"{pfx}·战术·深思" : $"{pfx}·战术·快思"))
            : (task == LlmTaskType.NewsHeadlines ? FormatHeadlineStyle(headlineStyle) : "参谋问答");
        LlmCallOptions opts = BuildCallOptions(task, layerTag, overrideThinking, side);
        pendingInFlightLayerTag = opts.LayerTag;

        int timeoutMs = overrideTimeoutMs ?? timeoutMsPref;
        int maxTok = task == LlmTaskType.MultiSquadChoice
            ? (incPlan ? 220 : 76)
            : (task == LlmTaskType.NewsHeadlines ? (lowSpecNewsMode ? 120 : headlineMaxTokens) : 380);

        if (!llmEnabled || string.IsNullOrEmpty(LlmBaseUrl) || string.Equals(LlmBaseUrl, "none", StringComparison.OrdinalIgnoreCase))
        {
            var fb = TraditionalRtsAi.BuildFallback(task, in prompt, in snap, "FALLBACK_OFF", BackendLabel, 0.05, opts: opts);
            sw.Stop();
            pendingDispatchMs = sw.Elapsed.TotalMilliseconds;
            pendingApplyOrders = doApply;
            OnLlmTaskCompleted(fb, 0.0);
            return;
        }

        ResetStreamingBuffers();
        inFlightCts = new CancellationTokenSource();
        var provider = new LlamaServerHttpProvider(LlmBaseUrl, ModelName, BackendLabel);
        pendingApplyOrders = doApply;
        reqWallSw.Restart();

        if (task == LlmTaskType.MultiSquadChoice)
        {
            inFlightTask = provider.EvaluateChoiceAsync(snap, incPlan, maxTok, timeoutMs, opts, inFlightCts.Token, prevDiffCopy, null);
        }
        else
        {
            inFlightTask = provider.StreamFreeTextAsync(snap, task, chatInputText, maxTok, timeoutMs, opts, (tk, ct, ttft) =>
            {
                lock (streamLock) { liveStreamingThinking = tk; liveStreamingText = ct; liveStreamingTtftMs = ttft; }
            }, inFlightCts.Token, headlineStyle, prevDiffCopy, null);
        }

        isRequestBusy = true;
        sw.Stop();
        pendingDispatchMs = sw.Elapsed.TotalMilliseconds;
        if (benchActive && pendingDispatchMs > benchMaxMainThreadMs) benchMaxMainThreadMs = pendingDispatchMs;
    }

    public void TriggerSingleProbeNow(int squadIdx, bool applyOrder = true)
    {
        if (isRequestBusy) return;
        TacticalSnapshot snap = BuildTacticalSnapshot();
        PromptPayload prompt = PromptBuilder.BuildSingleProbePrompt(in snap, squadIdx, permuted: false);
        currentInspectPrompt = prompt;
        pendingApplyOrders = applyOrder;
        LlmCallOptions opts = BuildCallOptions(LlmTaskType.MultiSquadChoice, "1-Tok·探针", overrideThinking: false);
        pendingInFlightLayerTag = opts.LayerTag;

        if (!llmEnabled || string.IsNullOrEmpty(LlmBaseUrl) || string.Equals(LlmBaseUrl, "none", StringComparison.OrdinalIgnoreCase))
        {
            var fb = TraditionalRtsAi.BuildFallback(LlmTaskType.MultiSquadChoice, in prompt, in snap, "FALLBACK_OFF", BackendLabel, 0.05, probeSquadIdx: squadIdx, opts: opts);
            OnLlmTaskCompleted(fb, 0.0);
            return;
        }

        ResetStreamingBuffers();
        inFlightCts = new CancellationTokenSource();
        var provider = new LlamaServerHttpProvider(LlmBaseUrl, ModelName, BackendLabel);
        reqWallSw.Restart();
        inFlightTask = provider.ProbeSingleSquadAsync(snap, squadIdx, timeoutMsPref, opts, inFlightCts.Token, permuted: false);
        isRequestBusy = true;
    }

    public void TriggerPermutationTestNow(int squadIdx)
    {
        if (isRequestBusy) return;
        TacticalSnapshot snap = BuildTacticalSnapshot();
        currentInspectPrompt = PromptBuilder.BuildSingleProbePrompt(in snap, squadIdx, permuted: true);
        if (!llmEnabled || string.IsNullOrEmpty(LlmBaseUrl) || string.Equals(LlmBaseUrl, "none", StringComparison.OrdinalIgnoreCase))
        {
            SetActionBanner("请先开启本地 LLM 再执行选项乱序偏置检测。");
            return;
        }

        LlmCallOptions opts = BuildCallOptions(LlmTaskType.MultiSquadChoice, "1-Tok·乱序", overrideThinking: false);
        inFlightCts = new CancellationTokenSource();
        var provider = new LlamaServerHttpProvider(LlmBaseUrl, ModelName, BackendLabel);
        reqWallSw.Restart();
        inFlightPermTask = provider.RunOptionPermutationTestAsync(snap, squadIdx, timeoutMsPref, opts, inFlightCts.Token);
        isRequestBusy = true;
    }

    void ResetStreamingBuffers()
    {
        lock (streamLock)
        {
            liveStreamingThinking = "";
            liveStreamingText = "";
            liveStreamingTtftMs = -1.0;
        }
    }

    void OnLlmTaskCompleted(LlmCallResult res, double handleMs)
    {
        lastResult = res;
        if (res.IsBlueTeam || (res.TaskType != LlmTaskType.MultiSquadChoice && res.TaskType != LlmTaskType.StrategicPlan))
            currentInspectPrompt = res.Prompt;
        inFlightTask = null;
        isRequestBusy = false;
        if (inFlightCts != null) { inFlightCts.Dispose(); inFlightCts = null; }

        bool wasOpening = activeRequestIsOpening;
        activeRequestIsOpening = false;
        bool isBlue = (res.TaskType == LlmTaskType.MultiSquadChoice || res.TaskType == LlmTaskType.StrategicPlan)
            ? res.IsBlueTeam
            : true;
        string campPfx = isBlue ? "蓝" : "红";

        if (res.Source == "LIVE_LLM" || res.Source == "FALLBACK_PARSE_ERROR")
        {
            totalLlmCalls++;
            if (res.FormatValid) validFormatCalls++;
        }

        SimWorld curW = externalWorldOverride ?? bootstrap?.World;
        double curSimSec = curW != null ? curW.CurrentTick / 20.0 : 0.0;

        if (res.TaskType == LlmTaskType.StrategicPlan)
        {
            if (res.Source == "LIVE_LLM" || (isBlue ? string.IsNullOrEmpty(activeStrategyText) : string.IsNullOrEmpty(redActiveStrategyText)))
            {
                if (isBlue)
                {
                    activeDoctrineName = res.SelectedDoctrine ?? "";
                    activeStrategyText = res.DisplaySummary;
                    activeStrategySimSec = (float)curSimSec;
                }
                else
                {
                    redActiveDoctrineName = res.SelectedDoctrine ?? "";
                    redActiveStrategyText = res.DisplaySummary;
                    redActiveStrategySimSec = (float)curSimSec;
                }
            }
            string docTag = string.IsNullOrEmpty(res.SelectedDoctrine) ? "" : $"[{res.SelectedDoctrine}] ";
            AppendBattleChronicle($"[{curSimSec:0.0}s {campPfx}·战略] {docTag}{TruncateStr(res.DisplaySummary, 60)}");
            SetActionBanner($"{campPfx}方战略({res.SelectedDoctrine}): {TruncateStr(res.DisplaySummary, 30)}");
        }
        else if (res.TaskType == LlmTaskType.MultiSquadChoice)
        {
            if (isBlue)
            {
                lastChoiceResult = res;
                if (res.Source == "LIVE_LLM") lastBluePlanText = res.DisplaySummary;
            }
            else
            {
                lastRedChoiceResult = res;
                if (res.Source == "LIVE_LLM") lastRedPlanText = res.DisplaySummary;
            }

            if (openingLlmPrepPending && wasOpening)
            {
                if (isBlue) { bufferedBlueOpening = res; bufferedBlueOpeningValid = true; }
                else { bufferedRedOpening = res; bufferedRedOpeningValid = true; }
            }
            else
            {
                if (pendingApplyOrders && IsArenaActive && curW != null)
                {
                    if (isPaused && (!benchActive || matchEvalAutoLoop)) isPaused = false;
                    if (!battleStarted && !openingLlmPrepPending) StartBattle();
                    ApplyTeamOrders(curW, isBlue ? Team.Blue : Team.Red, res.OrderS1, res.OrderS2, res.OrderS3, res.ViaS1, res.ViaS2, res.ViaS3);
                    string pfxU = isBlue ? "S" : "R";
                    string ordTxt = $"{pfxU}1->{PromptBuilder.FormatOrderAndVia(res.OrderS1, res.ViaS1)} | {pfxU}2->{PromptBuilder.FormatOrderAndVia(res.OrderS2, res.ViaS2)} | {pfxU}3->{res.OrderS3}";
                    SetActionBanner($"{campPfx}方指令: {ordTxt}");
                }
            }

            if (!res.IsSingleProbe && curW != null)
            {
                int bo = 0, ro = 0;
                for (int o = 0; o < 3 && o < curW.OutpostCount; o++)
                {
                    if (curW.Outposts[o].Contested == 0)
                    {
                        if (curW.Outposts[o].Owner == 1) bo++;
                        else if (curW.Outposts[o].Owner == 2) ro++;
                    }
                }
                string pfxU = isBlue ? "S" : "R";
                AppendBattleChronicle($"[{curSimSec:0.0}s {campPfx}·决策] 票{curW.BlueTickets}:{curW.RedTickets} 占{bo}:{ro} | {pfxU}1→{PromptBuilder.FormatOrderAndVia(res.OrderS1, res.ViaS1)} {pfxU}2→{PromptBuilder.FormatOrderAndVia(res.OrderS2, res.ViaS2)} {pfxU}3→{res.OrderS3} | {TruncateStr(res.DisplaySummary, 52)}");
            }
        }
        else if (res.TaskType == LlmTaskType.NewsHeadlines)
        {
            lastHeadlineResult = res;
        }
        else if (res.TaskType == LlmTaskType.FreeChat)
        {
            lastChatResult = res;
            if (res.Source == "LIVE_LLM" && !string.IsNullOrWhiteSpace(lastSentUserQuestion) && !string.IsNullOrWhiteSpace(res.RawOutput))
            {
                chatHistoryPairs.Add(new KeyValuePair<string, string>(lastSentUserQuestion, res.RawOutput));
                if (chatHistoryPairs.Count > 6) chatHistoryPairs.RemoveAt(0);
            }
        }

        AppendToChatLog(res);

        double mainCost = handleMs + pendingDispatchMs;
        if (benchActive && mainCost > benchMaxMainThreadMs) benchMaxMainThreadMs = mainCost;
        if (benchActive) benchResults.Add(res);

        // Opening Barrier: launch BOTH Blue & Red simultaneously at exact curSimSec == 0 once ALL opening AIs finish!
        if (openingLlmPrepPending && wasOpening)
        {
            openingPrepDone++;
            if (llmQueue.Count > 0)
            {
                SetActionBanner($"开局布阵 [{openingPrepDone}/{openingPrepTotal}]：思考同步中（红蓝冻结）...");
                PumpLlmQueue();
                return;
            }

            openingLlmPrepPending = false;
            battleStarted = true;
            if (isPaused && (!benchActive || matchEvalAutoLoop)) isPaused = false;
            nextTacticalSimSec = curSimSec + tacticalIntervalSec;
            redNextTacticalSimSec = curSimSec + tacticalIntervalSec;
            nextStrategySimSec = curSimSec + strategyIntervalSec;
            redNextStrategySimSec = curSimSec + 14.0;
            lastStrategySimSec = curSimSec;
            redLastStrategySimSec = curSimSec;
            pendingStrategyRefresh = false;
            redPendingStrategyRefresh = false;
            redAiNextSimSec = curSimSec + 6.5;
            blueRuleNextSimSec = curSimSec + 6.5;
            UpdateBattleEventMasks(curW, out prevOwnedMask, out prevAliveSquadMask);

            if (curW != null)
            {
                if (blueMode == BlueControlMode.Llm && bufferedBlueOpeningValid && bufferedBlueOpening != null)
                {
                    ApplyTeamOrders(curW, Team.Blue, bufferedBlueOpening.OrderS1, bufferedBlueOpening.OrderS2, bufferedBlueOpening.OrderS3,
                        bufferedBlueOpening.ViaS1, bufferedBlueOpening.ViaS2, bufferedBlueOpening.ViaS3);
                }
                else if (blueMode == BlueControlMode.RuleAi)
                {
                    TacticalSnapshot bs = BuildTacticalSnapshot(Team.Blue);
                    TraditionalRtsAi.DecideOrders(in bs, isBlue: true, out string bo1, out string bo2, out string bo3);
                    ApplyTeamOrders(curW, Team.Blue, bo1, bo2, bo3);
                }

                if (redMode == RedControlMode.Llm && bufferedRedOpeningValid && bufferedRedOpening != null)
                {
                    ApplyTeamOrders(curW, Team.Red, bufferedRedOpening.OrderS1, bufferedRedOpening.OrderS2, bufferedRedOpening.OrderS3,
                        bufferedRedOpening.ViaS1, bufferedRedOpening.ViaS2, bufferedRedOpening.ViaS3);
                }
                else
                {
                    TacticalSnapshot rs = BuildTacticalSnapshot(Team.Red);
                    TraditionalRtsAi.DecideOrders(in rs, isBlue: false, out string ro1, out string ro2, out string ro3);
                    ApplyTeamOrders(curW, Team.Red, ro1, ro2, ro3);
                }
            }
            bufferedBlueOpeningValid = false;
            bufferedRedOpeningValid = false;
            SetActionBanner("双方AI首次输出全部就绪！红蓝同帧开战！");
        }
        else if (llmQueue.Count > 0)
        {
            PumpLlmQueue();
        }
    }

    void AppendToChatLog(LlmCallResult res)
    {
        chatTurnCounter++;
        SimWorld w = externalWorldOverride ?? bootstrap?.World;
        float simSec = w != null ? w.CurrentTick / 20f : 0f;
        string seedStr = res.UsedSeed >= 0 ? $"Seed:{res.UsedSeed}" : "Seed:随机";
        string telem = $"{res.Source} | TTFT:{res.TtftMs:0}ms 总:{res.WallLatencyMs:0}ms | {res.PromptTokens}p(缓{res.CachedTokens})->{res.CompletionTokens}t ({res.TokensPerSec:0.0}t/s) | {seedStr}";
        bool isBlue = (res.TaskType == LlmTaskType.MultiSquadChoice || res.TaskType == LlmTaskType.StrategicPlan)
            ? res.IsBlueTeam
            : true;
        string pfxU = isBlue ? "S" : "R";

        string decision = "";
        if (res.TaskType == LlmTaskType.StrategicPlan)
        {
            string dName = string.IsNullOrEmpty(res.SelectedDoctrine) ? "自主策略" : res.SelectedDoctrine;
            string whyPart = string.IsNullOrEmpty(res.DoctrineReason) ? "" : $"\n选因: {res.DoctrineReason}";
            decision = $"【{(isBlue ? "蓝军" : "红军")}作战思想: {dName}】{whyPart}\n细化方案: {res.DisplaySummary}";
        }
        else if (res.TaskType == LlmTaskType.MultiSquadChoice && !res.IsSingleProbe)
        {
            decision = $"指令: {pfxU}1→{PromptBuilder.FormatOrderAndVia(res.OrderS1, res.ViaS1)} | {pfxU}2→{PromptBuilder.FormatOrderAndVia(res.OrderS2, res.ViaS2)} | {pfxU}3→{res.OrderS3}\n理由: {res.DisplaySummary}";
        }

        chatLog.Add(new ChatLogEntry
        {
            TurnNo = chatTurnCounter,
            SimSec = simSec,
            IsBlueTeam = isBlue,
            TaskType = res.TaskType,
            LayerTag = string.IsNullOrEmpty(res.LayerTag) ? res.TaskType.ToString() : res.LayerTag,
            Prompt = res.Prompt,
            ThinkingText = res.ThinkingText ?? "",
            RawOutput = res.RawOutput ?? "",
            DisplaySummary = res.DisplaySummary ?? "",
            FormattedDecision = decision,
            Telemetry = telem,
            ExpandPrompt = defaultExpandPrompt,
            ExpandThinking = defaultExpandThinking
        });
        if (chatLog.Count > 80) chatLog.RemoveAt(0);
        chatAutoScrollPending = true;
    }

    void CancelInFlight()
    {
        if (inFlightCts != null)
        {
            try { inFlightCts.Cancel(); } catch { }
            inFlightCts.Dispose();
            inFlightCts = null;
        }
        llmQueue.Clear();
        inFlightTask = null;
        inFlightPermTask = null;
        isRequestBusy = false;
        activeRequestIsOpening = false;
        bufferedBlueOpeningValid = false;
        bufferedRedOpeningValid = false;
        openingLlmPrepPending = false;
        openingPrepDone = 0;
        openingPrepTotal = 0;
    }

    void AppendBattleChronicle(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        battleChronicle.Add(line);
        if (battleChronicle.Count > 140) battleChronicle.RemoveAt(0);
    }

    string BuildCompactChronicleSummary(int maxLines = 18)
    {
        if (battleChronicle.Count == 0) return "";
        if (battleChronicle.Count <= maxLines)
        {
            var sbAll = new StringBuilder(1200);
            for (int i = 0; i < battleChronicle.Count; i++)
            {
                if (i > 0) sbAll.Append('\n');
                sbAll.Append(TruncateStr(battleChronicle[i], 68));
            }
            return sbAll.ToString();
        }

        const int headKeep = 3;
        int tailStart = Math.Max(headKeep, battleChronicle.Count - (maxLines - headKeep));
        var sb = new StringBuilder(1200);
        for (int i = 0; i < headKeep; i++)
        {
            if (i > 0) sb.Append('\n');
            sb.Append(TruncateStr(battleChronicle[i], 68));
        }
        sb.Append("\n... [中盘快进] ...");
        for (int i = tailStart; i < battleChronicle.Count; i++)
            sb.Append('\n').Append(TruncateStr(battleChronicle[i], 68));
        return sb.ToString();
    }

    string SaveMatchDecisionLogToDisk(bool autoSaved)
    {
        try
        {
            string logDir = Path.Combine(Environment.CurrentDirectory, "out_10b_logs");
            Directory.CreateDirectory(logDir);
            string path = Path.Combine(logDir, $"match_log_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
            var sb = new StringBuilder(4096);
            SimWorld w = externalWorldOverride ?? bootstrap?.World;
            float sec = w != null ? w.CurrentTick / 20f : 0f;
            sb.AppendLine($"Stage 10B v4 Battle & Decision Log | {DateTime.Now:yyyy-MM-dd HH:mm:ss} | SimSec={sec:0.0}s");
            if (w != null)
                sb.AppendLine($"Tickets Blue={w.BlueTickets} Red={w.RedTickets} WinnerTeam={w.WinnerTeam} | BlueFlips={debugBlueOrderFlips} RedFlips={debugRedOrderFlips} BacktracksBlocked={debugBlueViaBacktracksBlocked + debugRedViaBacktracksBlocked}");
            sb.AppendLine("\n=== BATTLE CHRONICLE ===");
            for (int i = 0; i < battleChronicle.Count; i++)
                sb.AppendLine(battleChronicle[i]);
            sb.AppendLine("\n=== FULL LLM TURNS ===");
            for (int i = 0; i < chatLog.Count; i++)
            {
                var e = chatLog[i];
                sb.AppendLine($"--- #{e.TurnNo} [{e.SimSec:0.0}s] {e.LayerTag} ---");
                if (!string.IsNullOrEmpty(e.FormattedDecision)) sb.AppendLine(e.FormattedDecision);
                if (!string.IsNullOrEmpty(e.ThinkingText)) sb.AppendLine("[THINKING] " + e.ThinkingText);
                sb.AppendLine("[RAW] " + e.RawOutput);
                sb.AppendLine(e.Telemetry);
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            lastSavedMatchLogPath = path;
            if (!autoSaved)
                SetActionBanner($"战报与决策记录已存盘: {Path.GetFileName(path)}");
            return path;
        }
        catch (Exception ex)
        {
            if (!autoSaved) SetActionBanner($"存盘失败: {TruncateStr(ex.Message, 28)}");
            return "";
        }
    }

    TacticalSnapshot BuildTacticalSnapshot() => BuildTacticalSnapshot(Team.Blue);

    TacticalSnapshot BuildTacticalSnapshot(Team perspectiveTeam)
    {
        SimWorld w = externalWorldOverride ?? bootstrap?.World;
        bool isBluePersp = perspectiveTeam == Team.Blue;
        var outposts = new OutpostBrief[3];
        int blueOwned = 0, redOwned = 0;

        if (w != null && w.OutpostCount >= 3)
        {
            string[] dirs = { "北", "中", "南" };
            string[] gCodes = { "北2", "中3", "南2" };
            for (int o = 0; o < 3; o++)
            {
                ref readonly OutpostState op = ref w.Outposts[o];
                if (op.Contested == 0)
                {
                    if (op.Owner == 1) blueOwned++;
                    else if (op.Owner == 2) redOwned++;
                }

                float ox = Stage9ARtsBootstrap.ToFloat(op.Pos.X);
                float oz = Stage9ARtsBootstrap.ToFloat(op.Pos.Z);
                float radSq = 32f * 32f;
                int bT = 0, bI = 0, bD = 0, rT = 0, rI = 0, rD = 0;
                for (int i = 0; i < w.TankCount; i++)
                {
                    ref readonly TankState u = ref w.Tanks[i];
                    if (u.Alive == 0) continue;
                    float dx = Stage9ARtsBootstrap.ToFloat(u.Pos.X) - ox;
                    float dz = Stage9ARtsBootstrap.ToFloat(u.Pos.Z) - oz;
                    if (dx * dx + dz * dz > radSq) continue;
                    bool b = u.Team == Team.Blue;
                    if (u.Kind == UnitKind.Tank) { if (b) bT++; else rT++; }
                    else if (u.Kind == UnitKind.Drone) { if (b) bD++; else rD++; }
                    else { if (b) bI++; else rI++; }
                }

                outposts[o] = new OutpostBrief
                {
                    Label = (char)('A' + o),
                    Direction = dirs[o],
                    GridCode = gCodes[o],
                    Owner = op.Owner,
                    CapturePct = op.CaptureProgress,
                    Contested = op.Contested != 0,
                    BlueTanks = bT,
                    BlueInf = bI,
                    BlueDrones = bD,
                    RedTanks = rT,
                    RedInf = rI,
                    RedDrones = rD,
                    BlueSummary = FormatForceSummary(bT, bI, bD),
                    RedSummary = FormatForceSummary(rT, rI, rD)
                };
            }
        }
        else
        {
            outposts[0] = new OutpostBrief { Label = 'A', Direction = "北", GridCode = "北2", BlueSummary = "6坦", RedSummary = "2坦" };
            outposts[1] = new OutpostBrief { Label = 'B', Direction = "中", GridCode = "中3", Contested = true, BlueSummary = "12步狙", RedSummary = "6坦" };
            outposts[2] = new OutpostBrief { Label = 'C', Direction = "南", GridCode = "南2", BlueSummary = "3机", RedSummary = "12步狙" };
        }

        var blueSquads = new SquadBrief[3];
        var redSquads = new SquadBrief[3];
        if (IsArenaActive && w != null)
        {
            string[] names = { "装甲主力", "摩托步狙", "投弹机队" };
            string[] comps = { "6重坦", "8步4狙全摩托", "3投弹无人机" };
            for (int s = 0; s < 3; s++)
            {
                blueSquads[s] = SummarizeSquad(w, $"S{s + 1}", names[s], comps[s], blueSquadIds[s], blueSquadOrders[s], blueSquadVia[s], Team.Blue, s);
                redSquads[s] = SummarizeSquad(w, $"R{s + 1}", names[s], comps[s], redSquadIds[s], redSquadOrders[s], redSquadVia[s], Team.Red, s);
            }
        }
        else
        {
            BuildSyntheticSquadsFromWorld(w, blueSquads, redSquads);
        }

        string events = BuildRecentEvents(w, perspectiveTeam, outposts, blueOwned, redOwned, blueSquads, redSquads);
        string phase = (w != null && w.WinnerTeam != 0)
            ? (w.WinnerTeam == 1 ? "蓝军胜" : "红军胜")
            : (openingLlmPrepPending ? "开局思考冻结" : (battleStarted || externalWorldOverride != null ? "交战中" : "待命未开战"));
        float simSec = w != null ? w.CurrentTick / 20f : 0f;

        string sideStrategy = isBluePersp ? activeStrategyText : redActiveStrategyText;
        string sideDoctrine = isBluePersp ? activeDoctrineName : redActiveDoctrineName;
        float sideStratSec = isBluePersp ? activeStrategySimSec : redActiveStrategySimSec;
        string homeTerrain = ComputeHomeTerrainSummary(w, perspectiveTeam);

        return new TacticalSnapshot
        {
            SimSeconds = simSec,
            PerspectiveIsBlue = isBluePersp,
            BlueTickets = w != null ? w.BlueTickets : 500,
            RedTickets = w != null ? w.RedTickets : 500,
            BlueOwned = blueOwned,
            RedOwned = redOwned,
            BlueDepotAmmo = blueDepotAmmo,
            BlueDepotFuelL = blueDepotFuelMilli / 1000,
            RedDepotAmmo = redDepotAmmo,
            RedDepotFuelL = redDepotFuelMilli / 1000,
            Outposts = outposts,
            BlueSquads = blueSquads,
            RedSquads = redSquads,
            RecentEvents = events,
            BattlePhase = phase,
            ActiveStrategy = sideStrategy,
            ActiveDoctrine = sideDoctrine,
            StrategySimSec = sideStratSec,
            StrategyAgeSec = sideStratSec >= 0f ? Mathf.Max(0f, simSec - sideStratSec) : 0f,
            LastBluePlan = isBluePersp ? lastBluePlanText : lastRedPlanText,
            BattleHistoryLog = BuildCompactChronicleSummary(18),
            HomeTerrainSummary = homeTerrain
        };
    }

    string ComputeHomeTerrainSummary(SimWorld w, Team perspectiveTeam)
    {
        bool isBlue = perspectiveTeam == Team.Blue;
        Vector2 depot = isBlue
            ? (w != null ? new Vector2(Stage9ARtsBootstrap.ToFloat(blueDepotPos.X), Stage9ARtsBootstrap.ToFloat(blueDepotPos.Z)) : new Vector2(-82f, -10f))
            : (w != null ? new Vector2(Stage9ARtsBootstrap.ToFloat(redDepotPos.X), Stage9ARtsBootstrap.ToFloat(redDepotPos.Z)) : new Vector2(126f, -10f));
        Vector2[] opPos = new Vector2[3];
        if (w != null && w.OutpostCount >= 3)
        {
            for (int o = 0; o < 3; o++)
                opPos[o] = new Vector2(Stage9ARtsBootstrap.ToFloat(w.Outposts[o].Pos.X), Stage9ARtsBootstrap.ToFloat(w.Outposts[o].Pos.Z));
        }
        else
        {
            opPos[0] = new Vector2(10f, 62f);
            opPos[1] = new Vector2(58f, -10f);
            opPos[2] = new Vector2(6f, -66f);
        }

        double[] d = new double[3];
        double minD = double.MaxValue;
        for (int o = 0; o < 3; o++)
        {
            d[o] = Math.Round(Vector2.Distance(depot, opPos[o]));
            if (d[o] < minD) minD = d[o];
        }
        string[] gridLbl = { "北2", "中3", "南2" };
        string[] detourHint = isBlue
            ? new[] { "", ",经南2/南3绕湖", "" }
            : new[] { ",经北3绕湖", "", ",经南3绕" };
        var nearPts = new List<string>(2);
        var farPts = new List<string>(2);
        for (int o = 0; o < 3; o++)
        {
            char c = (char)('A' + o);
            if (d[o] <= minD + 22.0) nearPts.Add($"{c}({gridLbl[o]},{d[o]:0}m)");
            else farPts.Add($"{c}({gridLbl[o]},{d[o]:0}m{detourHint[o]})");
        }
        return $"己侧近点={string.Join("/", nearPts)} | 远点={string.Join("/", farPts)}";
    }

    static string FormatForceSummary(int t, int inf, int dr)
    {
        if (t == 0 && inf == 0 && dr == 0) return "空";
        var sb = new StringBuilder(24);
        if (t > 0) sb.Append($"{t}坦");
        if (inf > 0) { if (sb.Length > 0) sb.Append('+'); sb.Append($"{inf}步狙"); }
        if (dr > 0) { if (sb.Length > 0) sb.Append('+'); sb.Append($"{dr}机"); }
        return sb.ToString();
    }

    SquadBrief SummarizeSquad(SimWorld w, string code, string name, string comp, List<int> ids, string currentOrder, string currentVia, Team team, int squadSlot)
    {
        int alive = 0;
        double hpSum = 0, ammoSum = 0, fuelSum = 0;
        int fuelUnits = 0, zeroAmmo = 0;
        float cx = 0f, cz = 0f, vxSum = 0f, vzSum = 0f;
        int firingCnt = 0;

        for (int i = 0; i < ids.Count; i++)
        {
            int id = ids[i];
            if (id < 0 || id >= w.TankCount) continue;
            ref readonly TankState u = ref w.Tanks[id];
            if (u.Alive == 0) continue;
            alive++;
            cx += Stage9ARtsBootstrap.ToFloat(u.Pos.X);
            cz += Stage9ARtsBootstrap.ToFloat(u.Pos.Z);
            vxSum += Stage9ARtsBootstrap.ToFloat(u.Vel.X);
            vzSum += Stage9ARtsBootstrap.ToFloat(u.Vel.Z);
            if (u.IsFiring != 0) firingCnt++;
            hpSum += (u.Hp * 100.0) / Math.Max(1, u.MaxHp);
            ammoSum += (u.Ammo * 100.0) / Math.Max(1, u.MaxAmmo);
            if (u.Ammo <= 0) zeroAmmo++;
            if (u.MaxFuelMilli > 0)
            {
                fuelUnits++;
                fuelSum += (u.FuelMilli * 100.0) / u.MaxFuelMilli;
            }
        }

        if (alive == 0)
        {
            return new SquadBrief
            {
                Code = code,
                Name = name,
                Composition = comp,
                AliveCount = 0,
                TotalCount = ids.Count,
                GridCode = "-",
                NearestLandmark = "全灭",
                ObservableStatus = "全灭",
                CurrentOrder = "D",
                CurrentVia = ""
            };
        }

        cx /= alive;
        cz /= alive;
        float avx = vxSum / alive;
        float avz = vzSum / alive;
        float avgSpd = Mathf.Sqrt(avx * avx + avz * avz);
        string gridCode = TacticalGridMap.WorldToGridCode(cx, cz);
        Vector2 c2 = new Vector2(cx, cz);
        float dA = w.OutpostCount > 0 ? Vector2.Distance(c2, new Vector2(Stage9ARtsBootstrap.ToFloat(w.Outposts[0].Pos.X), Stage9ARtsBootstrap.ToFloat(w.Outposts[0].Pos.Z))) : 90f;
        float dB = w.OutpostCount > 1 ? Vector2.Distance(c2, new Vector2(Stage9ARtsBootstrap.ToFloat(w.Outposts[1].Pos.X), Stage9ARtsBootstrap.ToFloat(w.Outposts[1].Pos.Z))) : 90f;
        float dC = w.OutpostCount > 2 ? Vector2.Distance(c2, new Vector2(Stage9ARtsBootstrap.ToFloat(w.Outposts[2].Pos.X), Stage9ARtsBootstrap.ToFloat(w.Outposts[2].Pos.Z))) : 90f;
        FixVec2 basePos = team == Team.Blue ? blueDepotPos : redDepotPos;
        float dBase = Vector2.Distance(c2, new Vector2(Stage9ARtsBootstrap.ToFloat(basePos.X), Stage9ARtsBootstrap.ToFloat(basePos.Z)));

        bool isDroneSquad = squadSlot == 2;
        float spdMps = squadSlot == 0 ? 9f : (squadSlot == 1 ? 12f : 14f);
        double simSec = w != null ? w.CurrentTick / 20.0 : 0.0;
        double issuedAt = team == Team.Blue ? blueOrderIssuedSimSec[squadSlot] : redOrderIssuedSimSec[squadSlot];
        float holdSec = battleStarted ? (float)Math.Max(0.0, simSec - issuedAt) : 0f;

        string obsStatus;
        if (firingCnt > 0) obsStatus = "交战中";
        else if (avgSpd > 1.2f)
        {
            string hDir = Mathf.Abs(avx) > Mathf.Abs(avz)
                ? (avx > 0 ? "东进" : "西进")
                : (avz > 0 ? "北进" : "南进");
            obsStatus = $"行军中({hDir})";
        }
        else if (dBase <= 36f) obsStatus = "基地休整";
        else obsStatus = "静止驻守";

        string landmark = gridCode == "中2" ? (isDroneSquad ? "中2大湖上空" : "中2大湖涉水区!") : (isDroneSquad ? "空中巡航" : "前线行军");
        float minD = dBase;
        if (dBase <= 36f) landmark = team == Team.Blue ? "蓝基地补给圈" : "红基地补给圈";
        if (dA < minD && dA <= 36f) { minD = dA; landmark = "A点附近"; }
        if (dB < minD && dB <= 36f) { minD = dB; landmark = "B点附近"; }
        if (dC < minD && dC <= 36f) { minD = dC; landmark = "C点附近"; }

        return new SquadBrief
        {
            Code = code,
            Name = name,
            Composition = comp,
            AliveCount = alive,
            TotalCount = ids.Count,
            AvgHpPct = Mathf.RoundToInt((float)(hpSum / alive)),
            AvgAmmoPct = Mathf.RoundToInt((float)(ammoSum / alive)),
            AvgFuelPct = fuelUnits > 0 ? Mathf.RoundToInt((float)(fuelSum / fuelUnits)) : 100,
            UsesFuel = fuelUnits > 0,
            ZeroAmmoCount = zeroAmmo,
            GridCode = gridCode,
            NearestLandmark = landmark,
            DistToA = dA,
            DistToB = dB,
            DistToC = dC,
            DistToBase = dBase,
            CurrentOrder = currentOrder,
            CurrentVia = currentVia,
            ObservableStatus = obsStatus,
            InDepot = dBase <= 36f,
            OrderHoldSec = holdSec,
            MoveSpeedMps = spdMps
        };
    }

    static void BuildSyntheticSquadsFromWorld(SimWorld w, SquadBrief[] blue, SquadBrief[] red)
    {
        int bt = 0, rt = 0;
        if (w != null)
        {
            for (int i = 0; i < w.TankCount; i++)
            {
                if (w.Tanks[i].Alive == 0) continue;
                if (w.Tanks[i].Team == Team.Blue) bt++; else rt++;
            }
        }
        blue[0] = new SquadBrief { Code = "S1", Name = "装甲主力", Composition = "6重坦", AliveCount = Math.Max(1, bt / 2), TotalCount = Math.Max(1, bt / 2), AvgHpPct = 82, AvgAmmoPct = 68, AvgFuelPct = 74, UsesFuel = true, GridCode = "南2", NearestLandmark = "C点绕湖行军", DistToA = 65, DistToB = 48, DistToC = 18, DistToBase = 95, CurrentOrder = "B", CurrentVia = "南3" };
        blue[1] = new SquadBrief { Code = "S2", Name = "摩托步狙", Composition = "8步4狙全摩托", AliveCount = Math.Max(1, bt / 3), TotalCount = Math.Max(1, bt / 3), AvgHpPct = 75, AvgAmmoPct = 54, AvgFuelPct = 100, GridCode = "北2", NearestLandmark = "A点附近", DistToA = 18, DistToB = 60, DistToC = 115, DistToBase = 95, CurrentOrder = "A" };
        blue[2] = new SquadBrief { Code = "S3", Name = "投弹机队", Composition = "3投弹无人机", AliveCount = 3, TotalCount = 3, AvgHpPct = 64, AvgAmmoPct = 25, AvgFuelPct = 35, UsesFuel = true, ZeroAmmoCount = 1, GridCode = "中2", NearestLandmark = "大湖上空", DistToA = 60, DistToB = 45, DistToC = 50, DistToBase = 65, CurrentOrder = "B" };

        red[0] = new SquadBrief { Code = "R1", Name = "装甲主力", Composition = "6重坦", AliveCount = Math.Max(1, rt / 2), TotalCount = Math.Max(1, rt / 2), AvgHpPct = 78, AvgAmmoPct = 60, AvgFuelPct = 70, UsesFuel = true, GridCode = "中3", NearestLandmark = "B点附近", CurrentOrder = "B" };
        red[1] = new SquadBrief { Code = "R2", Name = "摩托步狙", Composition = "8步4狙全摩托", AliveCount = Math.Max(1, rt / 3), TotalCount = Math.Max(1, rt / 3), AvgHpPct = 70, AvgAmmoPct = 62, GridCode = "南3", NearestLandmark = "南路行军", CurrentOrder = "C" };
        red[2] = new SquadBrief { Code = "R3", Name = "投弹机队", Composition = "3投弹无人机", AliveCount = 3, TotalCount = 3, AvgHpPct = 65, AvgAmmoPct = 50, AvgFuelPct = 55, UsesFuel = true, GridCode = "中3", NearestLandmark = "B点上空", CurrentOrder = "B" };
    }

    string BuildRecentEvents(SimWorld w, Team perspectiveTeam, OutpostBrief[] outposts, int blueOwned, int redOwned, SquadBrief[] blue, SquadBrief[] red)
    {
        bool isBlue = perspectiveTeam == Team.Blue;
        SquadBrief[] my = isBlue ? blue : red;
        SquadBrief[] en = isBlue ? red : blue;
        List<int>[] myIds = isBlue ? blueSquadIds : redSquadIds;
        List<int>[] enIds = isBlue ? redSquadIds : blueSquadIds;
        int myOwned = isBlue ? blueOwned : redOwned;
        int enOwned = isBlue ? redOwned : blueOwned;
        byte myOwnerCode = isBlue ? (byte)1 : (byte)2;
        string myBase = isBlue ? "中1" : "中4";
        var sb = new StringBuilder(256);

        // 1. Strictly observable enemy locations (ZERO access to enemy CurrentOrder!)
        string en1Loc = (en.Length > 0 && en[0].AliveCount > 0) ? (en[0].NearestLandmark ?? en[0].GridCode) : "";
        bool en2Alive = en.Length > 1 && en[1].AliveCount > 0;
        char en1Op = '\0';
        char en2Op = '\0';
        if (outposts != null)
        {
            for (int o = 0; o < outposts.Length; o++)
            {
                int enT = isBlue ? outposts[o].RedTanks : outposts[o].BlueTanks;
                int enI = isBlue ? outposts[o].RedInf : outposts[o].BlueInf;
                if (enT > 0) en1Op = outposts[o].Label;
                if (enI > 0) en2Op = outposts[o].Label;
            }
        }
        if (en1Op == '\0' && en.Length > 0 && en[0].AliveCount > 0)
        {
            if (en[0].DistToA <= 42f) en1Op = 'A';
            else if (en[0].DistToB <= 42f) en1Op = 'B';
            else if (en[0].DistToC <= 42f) en1Op = 'C';
        }
        if (en2Op == '\0' && en.Length > 1 && en[1].AliveCount > 0)
        {
            if (en[1].DistToA <= 42f) en2Op = 'A';
            else if (en[1].DistToB <= 42f) en2Op = 'B';
            else if (en[1].DistToC <= 42f) en2Op = 'C';
        }

        // Precompute observable empty targets once for both depot-sortie and deficit cues
        string emptyMyOwned = "";
        string emptyTargets = "";
        char bestEmpty = '\0';
        float bestEmptyDist = float.MaxValue;
        SquadBrief mover = my[1].AliveCount > 0 ? my[1] : my[0];
        if (outposts != null)
        {
            for (int o = 0; o < outposts.Length; o++)
            {
                int enNear = isBlue ? (outposts[o].RedTanks + outposts[o].RedInf) : (outposts[o].BlueTanks + outposts[o].BlueInf);
                if (outposts[o].Owner == myOwnerCode && !outposts[o].Contested && enNear == 0)
                    emptyMyOwned += outposts[o].Label;
                else if (outposts[o].Owner != myOwnerCode && enNear == 0)
                {
                    emptyTargets += outposts[o].Label;
                    float dEmpty = o == 0 ? mover.DistToA : (o == 1 ? mover.DistToB : mover.DistToC);
                    if (dEmpty < bestEmptyDist)
                    {
                        bestEmptyDist = dEmpty;
                        bestEmpty = outposts[o].Label;
                    }
                }
            }
        }

        // 2. Per-squad survival, ready-to-sortie, and symmetric tactical matchup cues
        for (int s = 0; s < my.Length; s++)
        {
            string sLabel = "S" + (s + 1);
            if (my[s].AliveCount <= 0)
            {
                sb.Append($"{sLabel}已全灭(固定填D); ");
                continue;
            }
            if (my[s].GridCode == "中2" && s == 0)
                sb.Append($"⚠️{sLabel}重坦正位于中2大湖涉水减速!; ");

            bool lowHp = (s < 2 && my[s].AvgHpPct < 45)
                      || (s == 2 && my[s].AvgHpPct < 55);
            if (!my[s].InDepot && lowHp)
                sb.Append($"⚠️仅{sLabel}残血(活{my[s].AliveCount}/{my[s].TotalCount},血{my[s].AvgHpPct}%)阵亡不可复活,仅{sLabel}撤E回{myBase}维修(健康队友严禁陪撤E!); ");

            if (s == 2 && !my[s].InDepot)
            {
                if (en2Alive && w != null &&
                    TryGetSquadCentroid(w, myIds[2], out Vector2 s3Pos) &&
                    TryGetSquadCentroid(w, enIds[1], out Vector2 e2Pos))
                {
                    float dE2 = Vector2.Distance(s3Pos, e2Pos);
                    if (dE2 <= 78f || string.Equals(my[2].GridCode, en[1].GridCode, StringComparison.Ordinal))
                        sb.Append($"⚠️仅S3处敌2队防空圈({dE2:0}m,4.1s即被击落!),仅S3撤E或转攻无防空目标(健康S1/S2严禁陪撤E!); ");
                }
                if (string.Equals(my[2].CurrentOrder, "D", StringComparison.OrdinalIgnoreCase))
                    sb.Append($"⚠️仅S3前线悬停极易被击落,无目标仅S3选E回{myBase}; ");
                if (my[2].AvgAmmoPct < 100 && my[2].AvgFuelPct < 55 && my[2].AvgFuelPct >= 40)
                    sb.Append($"⚠️仅S3投弹后油{my[2].AvgFuelPct}%/弹{my[2].AvgAmmoPct}%,仅S3选E回{myBase}(健康S1/S2严禁陪撤E!); ");
            }

            bool lowSup = my[s].AvgAmmoPct < 25 || my[s].ZeroAmmoCount > 0 || (my[s].UsesFuel && my[s].AvgFuelPct < (s == 2 ? 40 : 24));
            if (lowSup)
                sb.Append($"⚠️仅{sLabel}低弹/油(弹{my[s].AvgAmmoPct}%,油{my[s].AvgFuelPct}%)须选E回{myBase}(健康队友严禁陪撤E!); ");
            else if (my[s].InDepot && my[s].AvgHpPct >= 75 && my[s].AvgAmmoPct >= 80 && (!my[s].UsesFuel || my[s].AvgFuelPct >= 80))
            {
                if (s == 2)
                {
                    string safeEn1Hint = (en1Op != '\0' && en1Op != en2Op)
                        ? $"敌1队重坦在{en1Op}点无敌步狙防空,S3速飞{en1Op}空袭!"
                        : (en2Op == '\0' && (w == null || w.CurrentTick < 20 * 14)
                            ? "开局敌2队行向未明,S3禁独飞远点送死,宜协同己方S1/S2共赴之己侧近点或待敌坦显形再炸!"
                            : (en1Op != '\0' ? $"敌1队在{en1Op}附近({en1Loc}),S3可出击支援!" : "S3可立即出击支援前线或突袭空点!"));
                    string stayWarn = (string.Equals(my[s].CurrentOrder, "E", StringComparison.OrdinalIgnoreCase) ||
                                       string.Equals(my[s].CurrentOrder, "D", StringComparison.OrdinalIgnoreCase))
                        ? "【⚠️上轮在基地选E/D,现已满载禁继续挂机!】"
                        : "(禁选E/D挂机!)";
                    sb.Append($"✅S3已在{myBase}满油弹待命{stayWarn},{safeEn1Hint}; ");
                }
                else
                {
                    if (s == 1 && myOwned < 2 && bestEmpty != '\0' && (w == null || w.CurrentTick >= 20 * 14))
                        sb.Append($"✅S2已在{myBase}满血弹待命(禁选E/D挂机!),速出击直扑无敌军空点{bestEmpty}!; ");
                    else
                        sb.Append($"✅{sLabel}已在{myBase}满血弹待命(禁选E/D挂机!),速选A/B/C出击!; ");
                }
            }
        }

        // 3. Anti-1v1 warning & Point-deficit expansion cues (reads ONLY own CurrentOrder + observable enemy pos)
        if (my[0].AliveCount > 0 && my[1].AliveCount > 0 &&
            (my[0].CurrentOrder == "A" || my[0].CurrentOrder == "B" || my[0].CurrentOrder == "C") &&
            !string.Equals(my[0].CurrentOrder, my[1].CurrentOrder, StringComparison.Ordinal) &&
            en2Op != '\0' && my[0].CurrentOrder[0] == en2Op)
        {
            sb.Append($"⚠️S1重坦正单独在{en2Op}点对阵敌2队步狙(1v1必败!),急需S2支援或转线!; ");
        }

        bool earlyNeutralOpen = (w == null || w.CurrentTick < 20 * 14) && myOwned == 0 && enOwned == 0;
        if (earlyNeutralOpen)
        {
            Vector2 depot = isBlue
                ? (w != null ? new Vector2(Stage9ARtsBootstrap.ToFloat(blueDepotPos.X), Stage9ARtsBootstrap.ToFloat(blueDepotPos.Z)) : new Vector2(-82f, -10f))
                : (w != null ? new Vector2(Stage9ARtsBootstrap.ToFloat(redDepotPos.X), Stage9ARtsBootstrap.ToFloat(redDepotPos.Z)) : new Vector2(126f, -10f));
            double[] d = new double[3];
            double minD = double.MaxValue;
            for (int o = 0; o < 3; o++)
            {
                Vector2 opP = (w != null && o < w.OutpostCount)
                    ? new Vector2(Stage9ARtsBootstrap.ToFloat(w.Outposts[o].Pos.X), Stage9ARtsBootstrap.ToFloat(w.Outposts[o].Pos.Z))
                    : (o == 0 ? new Vector2(10f, 62f) : (o == 1 ? new Vector2(58f, -10f) : new Vector2(6f, -66f)));
                d[o] = Vector2.Distance(depot, opP);
                if (d[o] < minD) minD = d[o];
            }
            string[] gNames = { "北2", "中3", "南2" };
            var nearNames = new List<string>(2);
            for (int o = 0; o < 3; o++)
                if (d[o] <= minD + 22.0) nearNames.Add($"{(char)('A' + o)}({gNames[o]})");
            string nearestOpen = string.Join("/", nearNames);
            sb.Append($"📌开局三点均中立（距我方基地最近点={nearestOpen}）：优先先控己侧近点站稳阵脚，忌0s孤军长途送死!; ");
        }
        else if (myOwned >= 2)
        {
            sb.Append($"✅占点{myOwned}:{enOwned}领先(持续扣敌票中)! 稳守已占2点即可赢局,严禁全军弃守乱追第3点(残血/低弹队仍优先单独撤E,健康队分守/协防受袭点)!; ");
        }
        else if (myOwned < enOwned || (myOwned < 2 && myOwned <= enOwned))
        {
            bool s1Healthy = my[0].AliveCount > 0 && my[0].AvgHpPct >= 45 && my[0].AvgAmmoPct >= 25 && my[0].ZeroAmmoCount == 0 && (!my[0].UsesFuel || my[0].AvgFuelPct >= 24);
            bool s2Healthy = my[1].AliveCount > 0 && my[1].AvgHpPct >= 45 && my[1].AvgAmmoPct >= 25 && my[1].ZeroAmmoCount == 0;
            bool someoneAlreadyPushingUnowned = false;
            if (outposts != null)
            {
                for (int g = 0; g < 2; g++)
                {
                    if ((g == 0 && !s1Healthy) || (g == 1 && !s2Healthy)) continue;
                    string gOrd = (my[g].CurrentOrder ?? "").ToUpperInvariant();
                    int gIdx = gOrd == "A" ? 0 : (gOrd == "B" ? 1 : (gOrd == "C" ? 2 : -1));
                    if (gIdx >= 0 && gIdx < outposts.Length && (outposts[gIdx].Owner != myOwnerCode || outposts[gIdx].Contested))
                    {
                        someoneAlreadyPushingUnowned = true;
                        break;
                    }
                }
            }

            if (someoneAlreadyPushingUnowned)
            {
                sb.Append($"📌占点{myOwned}:{enOwned}追分中,已在夺取未占点的健康小队保持原令勿中途折返(残血/低弹队优先单独选E回补)!; ");
            }
            else if (bestEmpty != '\0' && !string.IsNullOrEmpty(emptyMyOwned))
            {
                if (s2Healthy)
                    sb.Append($"🚨占点{myOwned}:{enOwned}掉票! 己占{emptyMyOwned}已无敌军,留S1守/牵制,仅派健康S2(12m/s)单队速抢【无敌军空点{bestEmpty}】(严禁双队一起弃守{emptyMyOwned},残血队仍优先单撤E)!; ");
                else if (s1Healthy)
                    sb.Append($"🚨占点{myOwned}:{enOwned}掉票! {bestEmpty}点无敌军驻守,健康S1可稳推夺取{bestEmpty}(残血队友优先单撤E)!; ");
                else
                    sb.Append($"🚨占点{myOwned}:{enOwned}落后,伤残小队先单撤E修满再出击夺第2点!; ");
            }
            else if (bestEmpty != '\0')
            {
                sb.Append($"🚨占点{myOwned}:{enOwned}掉票! {bestEmpty}点(备选{emptyTargets})当前【无敌军驻守】可速抢,派健康队夺取{bestEmpty}(残血队优先单撤E)!; ");
            }
            else
            {
                sb.Append($"🚨占点{myOwned}:{enOwned}落后,须协同稳控2点(残血队仍优先单独撤E)!; ");
            }
        }

        if (en1Op != '\0' && en1Op != en2Op && my[2].AliveCount > 0 && !my[2].InDepot && my[2].AvgFuelPct >= 50)
            sb.Append($"🎯敌1队重坦在{en1Op}点无防空,适合S3空袭!; ");

        if (outposts != null)
        {
            for (int o = 0; o < outposts.Length; o++)
                if (outposts[o].Contested)
                    sb.Append($"{outposts[o].Label}点争夺中; ");
        }
        return sb.Length > 0 ? sb.ToString().Trim() : "阵线对峙中";
    }

    PromptPayload BuildPromptForCurrentTab(in TacticalSnapshot snap)
    {
        if (currentTab == LlmTaskType.MultiSquadChoice)
            return PromptBuilder.BuildTask1ChoicePrompt(in snap, includePlanInChoice, lastPromptFieldSnapshot, null);
        if (currentTab == LlmTaskType.NewsHeadlines)
            return lowSpecNewsMode
                ? PromptBuilder.BuildLowSpecNewsPrompt(in snap, headlineStyle, lastPromptFieldSnapshot, null)
                : PromptBuilder.BuildTask2HeadlinesPrompt(in snap, headlineStyle, lastPromptFieldSnapshot, null);
        return PromptBuilder.BuildTask3ChatPrompt(in snap, chatInputText, lastPromptFieldSnapshot, null);
    }

    void SetActionBanner(string msg)
    {
        actionBanner = msg;
        actionBannerUntil = Time.realtimeSinceStartup + 6f;
    }

    static string TruncateStr(string s, int maxLen)
    {
        if (string.IsNullOrEmpty(s) || s.Length <= maxLen) return s ?? "";
        return s.Substring(0, maxLen) + "...";
    }

    // -------------------------------------------------------------------------
    // Dynamic CJK Font & IMGUI Styles
    // -------------------------------------------------------------------------
    void EnsureStyles()
    {
        if (whiteTex == null)
        {
            whiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            whiteTex.SetPixel(0, 0, Color.white);
            whiteTex.Apply();
        }
        if (titleStyle != null) return;

        if (dynamicCjkFont == null)
        {
            try
            {
                dynamicCjkFont = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei", "SimHei", "Segoe UI" }, 13);
            }
            catch { }
        }

        Font f = dynamicCjkFont != null ? dynamicCjkFont : GUI.skin.font;
        titleStyle = new GUIStyle(GUI.skin.label) { font = f, fontSize = 15, fontStyle = FontStyle.Bold, richText = true };
        bodyStyle = new GUIStyle(GUI.skin.label) { font = f, fontSize = 12, richText = true, wordWrap = false };
        boldBodyStyle = new GUIStyle(GUI.skin.label) { font = f, fontSize = 12, fontStyle = FontStyle.Bold, richText = true, wordWrap = false };
        wrapStyle = new GUIStyle(GUI.skin.label) { font = f, fontSize = 13, richText = true, wordWrap = true };
        smallRichStyle = new GUIStyle(GUI.skin.label) { font = f, fontSize = 12, richText = true, wordWrap = true };
        btnStyle = new GUIStyle(GUI.skin.button) { font = f, fontSize = 12, fontStyle = FontStyle.Bold };
        badgeStyle = new GUIStyle(GUI.skin.label) { font = f, fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, richText = true, wordWrap = false };
        gridLabelStyle = new GUIStyle(GUI.skin.label) { font = f, fontSize = 10, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, richText = true, wordWrap = false };
        microTextStyle = new GUIStyle(GUI.skin.label) { font = f, fontSize = 10, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, richText = true };
        textFieldStyle = new GUIStyle(GUI.skin.textField) { font = f, fontSize = 13 };
    }

    // -------------------------------------------------------------------------
    // OnGUI: World Overlays (Grid + Bars + Badges) + Chat Log + Segmented Panel
    // -------------------------------------------------------------------------
    void OnGUI()
    {
        if (!IsActive) return;
        EnsureStyles();

        if (IsArenaActive && !Stage8Capture.IsCapturing)
        {
            DrawTacticalWorldOverlays();
        }

        float scale = GetUiScale();
        Matrix4x4 prev = GUI.matrix;
        GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
        try
        {
            if (IsArenaActive)
            {
                DrawTopMatchBar(scale);
                DrawLeftChatHistoryPanel(scale);
            }
            DrawRightControlPanel(scale);
            IsTextInputFocused = IsArenaActive && currentTab == LlmTaskType.FreeChat &&
                                 string.Equals(GUI.GetNameOfFocusedControl(), "Stage10B_ChatInput", StringComparison.Ordinal);
        }
        finally
        {
            GUI.matrix = prev;
        }
    }

    void DrawTacticalWorldOverlays()
    {
        if (bootstrap == null || bootstrap.World == null) return;
        SimWorld w = bootstrap.World;
        Camera cam = bootstrap.cameraController != null ? bootstrap.cameraController.cam : Camera.main;
        if (cam == null) return;

        // 0) 4x3 Grid Cell Labels (all 12 cells prominently labeled with 北1~南4)
        if (showGridOverlay)
        {
            for (int i = 0; i < TacticalGridMap.Cells.Length; i++)
            {
                ref readonly TacticalGridMap.GridCellInfo c = ref TacticalGridMap.Cells[i];
                float lx = c.CenterX;
                float lz = c.CenterZ;
                if (c.Code == "北2") lz -= 14f;
                else if (c.Code == "中3") lz -= 16f;
                else if (c.Code == "南2") lz += 16f;
                float wy = Stage9ARtsBootstrap.SampleBaseTerrainY(lx, lz) + 1.0f;
                Vector3 sp = cam.WorldToScreenPoint(new Vector3(lx, wy, lz));
                if (sp.z <= 0f || sp.z > 420f) continue;
                float gx = sp.x, gy = Screen.height - sp.y;
                if (gx < 20f || gx > Screen.width - 20f || gy < 20f || gy > Screen.height - 20f) continue;
                string bodyPart = c.ShortLabel.Length > c.Code.Length ? c.ShortLabel.Substring(c.Code.Length).Trim() : "";
                string txt = c.IsHazard
                    ? $"<color=#FFB74D><b>[{c.Code}]</b> {bodyPart}</color>"
                    : $"<color=#8BE9FD><b>[{c.Code}]</b></color> <color=#E2ECF5>{bodyPart}</color>";
                float pw = Mathf.Max(78f, gridLabelStyle.CalcSize(new GUIContent(txt)).x + 12f);
                Rect pr = new Rect(gx - pw * 0.5f, gy - 10f, pw, 20f);
                GUI.color = new Color(0.02f, 0.04f, 0.08f, 0.68f);
                GUI.DrawTexture(pr, whiteTex);
                GUI.color = Color.white;
                GUI.Label(pr, txt, gridLabelStyle);
            }
        }

        // 1) Per-unit stacked HP + Ammo + Fuel bars for EVERY alive unit
        for (int i = 0; i < bootstrap.TankVisuals.Count && i < w.TankCount; i++)
        {
            var tv = bootstrap.TankVisuals[i];
            ref readonly TankSnapshot snap = ref w.CurrTankSnapshots[i];
            if (snap.Alive == 0) continue;

            Vector3 worldTop = tv.Kind == UnitKind.Drone
                ? tv.DroneWorldPos + new Vector3(0f, 1.35f, 0f)
                : tv.Root.transform.position + new Vector3(0f, tv.Kind == UnitKind.Tank ? 3.2f : 2.5f, 0f);
            Vector3 sp = cam.WorldToScreenPoint(worldTop);
            if (sp.z <= 0f || sp.z > 320f) continue;

            float gx = sp.x;
            float gy = Screen.height - sp.y;
            float bw = tv.Kind == UnitKind.Tank ? 36f : 26f;
            bool hasFuel = snap.MaxFuelMilli > 0;
            float totalH = hasFuel ? 15f : 11f;

            GUI.color = new Color(0f, 0f, 0f, 0.78f);
            GUI.DrawTexture(new Rect(gx - bw * 0.5f - 1.5f, gy - 1.5f, bw + 3f, totalH + 3f), whiteTex);

            float hpFrac = Mathf.Clamp01((float)snap.Hp / Math.Max(1, snap.MaxHp));
            GUI.color = hpFrac < 0.35f
                ? new Color(1f, 0.65f, 0.18f, 0.96f)
                : (snap.Team == Team.Blue ? new Color(0.22f, 0.84f, 1f, 0.96f) : new Color(1f, 0.34f, 0.28f, 0.96f));
            GUI.DrawTexture(new Rect(gx - bw * 0.5f, gy, bw * hpFrac, 4f), whiteTex);

            float ammoFrac = Mathf.Clamp01((float)snap.Ammo / Math.Max(1, snap.MaxAmmo));
            GUI.color = snap.Ammo <= 0 ? new Color(1f, 0.22f, 0.22f, 0.96f) : new Color(1f, 0.82f, 0.32f, 0.96f);
            GUI.DrawTexture(new Rect(gx - bw * 0.5f, gy + 5f, bw * Math.Max(snap.Ammo <= 0 ? 1f : 0f, ammoFrac), 3f), whiteTex);

            if (hasFuel)
            {
                float fuelFrac = Mathf.Clamp01((float)snap.FuelMilli / Math.Max(1, snap.MaxFuelMilli));
                GUI.color = fuelFrac < 0.22f ? new Color(1f, 0.45f, 0.20f, 0.96f) : new Color(0.30f, 1f, 0.72f, 0.96f);
                GUI.DrawTexture(new Rect(gx - bw * 0.5f, gy + 9f, bw * fuelFrac, 3f), whiteTex);
            }

            GUI.color = Color.white;
            if (snap.Ammo <= 0)
            {
                GUI.Label(new Rect(gx - 26f, gy - 14f, 52f, 14f), "<color=#FF5555>空弹!</color>", microTextStyle);
            }
            else if (hasFuel && snap.FuelMilli * 5 < snap.MaxFuelMilli)
            {
                GUI.Label(new Rect(gx - 26f, gy - 14f, 52f, 14f), "<color=#FF9E40>缺油!</color>", microTextStyle);
            }
            else if (showPerUnitNumbers && (tv.Kind == UnitKind.Tank || tv.Kind == UnitKind.Drone || sp.z < 120f))
            {
                string txt = hasFuel
                    ? $"弹{snap.Ammo} 油{(snap.FuelMilli * 100 / Math.Max(1, snap.MaxFuelMilli))}%"
                    : $"弹{snap.Ammo}";
                GUI.Label(new Rect(gx - 34f, gy + totalH, 68f, 14f), $"<color=#E2ECF5>{txt}</color>", microTextStyle);
            }
        }

        // 2) Outpost A/B/C Floating Labels
        string[] dirs = { "北·北2", "中·中3", "南·南2" };
        for (int o = 0; o < w.OutpostCount; o++)
        {
            ref readonly OutpostState op = ref w.Outposts[o];
            float ox = Stage9ARtsBootstrap.ToFloat(op.Pos.X);
            float oz = Stage9ARtsBootstrap.ToFloat(op.Pos.Z);
            float oy = Stage9ARtsBootstrap.SampleBaseTerrainY(ox, oz) + 13.0f;
            Vector3 sp = cam.WorldToScreenPoint(new Vector3(ox, oy, oz));
            if (sp.z <= 0f) continue;

            string ownerTxt = op.Contested != 0 ? "<color=#FFB74D>争夺中</color>"
                : (op.Owner == 1 ? "<color=#5CE1FF>蓝方</color>" : (op.Owner == 2 ? "<color=#FF6B6B>红方</color>" : "中立"));
            DrawFloatingPill(sp.x, Screen.height - sp.y, 136f, $"<b>{(char)('A' + o)}点({dirs[o]})</b> {ownerTxt}");
        }

        // 3) Depots
        DrawDepotBadge(cam, blueDepotPos, $"<color=#64E3FF>蓝基地(中1)</color> 弹{blueDepotAmmo} 油{blueDepotFuelMilli / 1000}L");
        DrawDepotBadge(cam, redDepotPos, $"<color=#FF7E75>红基地(中4)</color> 弹{redDepotAmmo} 油{redDepotFuelMilli / 1000}L");

        // 4) Squad Centroid Floating Badges
        DrawSquadBadgesForTeam(cam, w, blueSquadIds, blueSquadOrders, blueSquadVia, isBlue: true);
        DrawSquadBadgesForTeam(cam, w, redSquadIds, redSquadOrders, redMode == RedControlMode.Llm ? redSquadVia : null, isBlue: false);
    }

    void DrawDepotBadge(Camera cam, FixVec2 pos, string text)
    {
        float x = Stage9ARtsBootstrap.ToFloat(pos.X);
        float z = Stage9ARtsBootstrap.ToFloat(pos.Z);
        float y = Stage9ARtsBootstrap.SampleBaseTerrainY(x, z) + 6.5f;
        Vector3 sp = cam.WorldToScreenPoint(new Vector3(x, y, z));
        if (sp.z <= 0f) return;
        DrawFloatingPill(sp.x, Screen.height - sp.y, 184f, text);
    }

    void DrawSquadBadgesForTeam(Camera cam, SimWorld w, List<int>[] squads, string[] orders, string[] vias, bool isBlue)
    {
        string prefix = isBlue ? "S" : "R";
        string[] names = { "装甲", "步狙", "投弹机" };
        string colorHex = isBlue ? "#6BE4FF" : "#FF857D";
        var placedY = new List<Vector2>(3);

        for (int s = 0; s < 3; s++)
        {
            List<int> ids = squads[s];
            int alive = 0;
            Vector3 avgPos = Vector3.zero;
            double hp = 0, ammo = 0, fuel = 0;
            int fuelCnt = 0;
            for (int i = 0; i < ids.Count; i++)
            {
                int id = ids[i];
                if (id < 0 || id >= w.TankCount || w.Tanks[id].Alive == 0) continue;
                ref readonly TankState u = ref w.Tanks[id];
                alive++;
                float ux = Stage9ARtsBootstrap.ToFloat(u.Pos.X);
                float uz = Stage9ARtsBootstrap.ToFloat(u.Pos.Z);
                avgPos += new Vector3(ux, Stage9ARtsBootstrap.SampleBaseTerrainY(ux, uz), uz);
                hp += u.Hp * 100.0 / Math.Max(1, u.MaxHp);
                ammo += u.Ammo * 100.0 / Math.Max(1, u.MaxAmmo);
                if (u.MaxFuelMilli > 0) { fuelCnt++; fuel += u.FuelMilli * 100.0 / u.MaxFuelMilli; }
            }
            if (alive == 0) continue;

            avgPos /= alive;
            string gCode = TacticalGridMap.WorldToGridCode(avgPos.x, avgPos.z);
            Vector3 sp = cam.WorldToScreenPoint(avgPos + Vector3.up * 7.5f);
            if (sp.z <= 0f) continue;

            float sx = sp.x;
            float sy = Screen.height - sp.y;
            for (int p = 0; p < placedY.Count; p++)
            {
                if (Mathf.Abs(sx - placedY[p].x) < 120f && Mathf.Abs(sy - placedY[p].y) < 22f)
                    sy -= 22f;
            }
            placedY.Add(new Vector2(sx, sy));

            int hpP = Mathf.RoundToInt((float)(hp / alive));
            int amP = Mathf.RoundToInt((float)(ammo / alive));
            string fuPart = fuelCnt > 0 ? $" 油{Mathf.RoundToInt((float)(fuel / fuelCnt))}%" : "";
            string viaTag = (vias != null && !string.IsNullOrEmpty(vias[s]) && (isBlue ? blueViaPending[s] : redViaPending[s])) ? $"(经{vias[s]})" : "";
            DrawFloatingPill(sx, sy, 224f,
                $"<color={colorHex}><b>[{gCode}] {prefix}{s + 1} {names[s]}</b></color>({alive}/{ids.Count}) 血{hpP}% 弹{amP}%{fuPart} → <b>{orders[s]}{viaTag}</b>");
        }
    }

    void DrawFloatingPill(float cx, float cy, float w, string richText)
    {
        float pillW = Mathf.Max(w, badgeStyle.CalcSize(new GUIContent(richText)).x + 14f);
        Rect r = new Rect(cx - pillW * 0.5f, cy - 11f, pillW, 22f);
        GUI.color = new Color(0.03f, 0.05f, 0.09f, 0.80f);
        GUI.DrawTexture(r, whiteTex);
        GUI.color = Color.white;
        GUI.Label(r, richText, badgeStyle);
    }

    void DrawTopMatchBar(float scale)
    {
        Rect r = GetTopMatchBarRect(scale);
        GUI.color = new Color(0.04f, 0.06f, 0.11f, 0.90f);
        GUI.DrawTexture(r, whiteTex);
        GUI.color = Color.white;

        SimWorld w = bootstrap?.World;
        float sec = w != null ? w.CurrentTick / 20f : 0f;
        int bt = w != null ? w.BlueTickets : 500;
        int rt = w != null ? w.RedTickets : 500;
        string opStr = "";
        if (w != null && w.OutpostCount >= 3)
        {
            for (int i = 0; i < 3; i++)
            {
                string tag = w.Outposts[i].Contested != 0 ? "<color=#FFB74D>争</color>"
                    : (w.Outposts[i].Owner == 1 ? "<color=#5CE1FF>蓝</color>" : (w.Outposts[i].Owner == 2 ? "<color=#FF6B6B>红</color>" : "中"));
                opStr += $" {(char)('A' + i)}[{tag}]";
            }
        }
        string modeStr = blueMode == BlueControlMode.Llm ? "<color=#7CFF9B>蓝:LLM</color>"
            : (blueMode == BlueControlMode.RuleAi ? "<color=#FFE074>蓝:规则AI</color>" : "<color=#9BE7FF>蓝:手动</color>");
        string redStr = redMode == RedControlMode.Llm ? "<color=#FF9E94>红:LLM</color>" : "<color=#FF887B>红:6.5sAI</color>";
        string phase = (w != null && w.WinnerTeam != 0)
            ? (w.WinnerTeam == 1 ? "<color=#5CE1FF><b>蓝军胜利!</b></color>" : "<color=#FF6B6B><b>红军胜利!</b></color>")
            : (openingLlmPrepPending ? $"<color=#C7A6FF><b>开局思考{openingPrepDone}/{Math.Max(1, openingPrepTotal)}</b></color>" : (isPaused ? "<color=#FFD166>暂停</color>" : (battleStarted ? "<color=#FF887B>交战中</color>" : "<color=#7CFF9B>待命</color>")));

        float dispFps = benchActive && benchLastFps > 0f ? benchLastFps : liveFps;
        GUI.Label(new Rect(r.x + 10f, r.y + 8f, r.width - 20f, 24f),
            $"<color=#5CE1FF><b>蓝票 {bt}</b></color> vs <color=#FF6B6B><b>红票 {rt}</b></color> |{opStr} | {sec:0.0}s [{phase}] | {modeStr} vs {redStr} | 补给 蓝{blueResupplyTicksCount}:红{redResupplyTicksCount} | <b>{dispFps:0.0} FPS</b>",
            bodyStyle);
    }

    // -------------------------------------------------------------------------
    // Left Panel: Multi-Turn Conversation History + Live Thinking Stream
    // -------------------------------------------------------------------------
    void DrawLeftChatHistoryPanel(float scale)
    {
        Rect lr = GetLeftInspectorRect(scale);
        GUI.color = new Color(0.05f, 0.07f, 0.12f, 0.92f);
        GUI.DrawTexture(lr, whiteTex);
        GUI.color = Color.white;

        if (!showInspector)
        {
            if (GUI.Button(lr, "展开 多轮对话与思考", btnStyle))
                showInspector = true;
            return;
        }

        float x = lr.x + 10f;
        float y = lr.y + 8f;
        float w = lr.width - 20f;

        bool anyPromptOpen = showSystemInInspector || defaultExpandPrompt || expandStandbyPreview || chatLog.Exists(e => e.ExpandPrompt);
        bool anyThinkOpen = defaultExpandThinking || chatLog.Exists(e => !string.IsNullOrEmpty(e.ThinkingText) && e.ExpandThinking);

        // Header Row 1: 4-AI Group Chat Title + Clear + Collapse Panel
        GUI.Label(new Rect(x, y, w - 94f, 22f), $"<color=#8BE9FD>4-AI 群聊与思考 ({chatLog.Count}轮)</color>", titleStyle);
        if (GUI.Button(new Rect(x + w - 88f, y, 42f, 22f), "清空", btnStyle))
        {
            ClearConversationState();
        }
        if (GUI.Button(new Rect(x + w - 42f, y, 42f, 22f), "收起", btnStyle))
            showInspector = false;
        y += 24f;

        // Header Row 2: Sys + One-Click Collapse All Prompts + One-Click Collapse All Thinking + Copy + Save Log
        if (GUI.Button(new Rect(x, y, 48f, 22f), showSystemInInspector ? "Sys▼" : "Sys▶", btnStyle))
            showSystemInInspector = !showSystemInInspector;
        DrawColoredButton(new Rect(x + 52f, y, 96f, 22f),
            anyPromptOpen ? "一键全折P" : "一键全展P",
            anyPromptOpen ? new Color(0.46f, 0.24f, 0.20f) : new Color(0.18f, 0.28f, 0.40f),
            () =>
            {
                bool target = !anyPromptOpen;
                defaultExpandPrompt = target;
                expandStandbyPreview = target;
                if (!target) showSystemInInspector = false;
                for (int i = 0; i < chatLog.Count; i++) chatLog[i].ExpandPrompt = target;
            });
        DrawColoredButton(new Rect(x + 152f, y, 96f, 22f),
            anyThinkOpen ? "一键全折思" : "一键全展思",
            anyThinkOpen ? new Color(0.36f, 0.22f, 0.50f) : new Color(0.20f, 0.18f, 0.30f),
            () =>
            {
                bool target = !anyThinkOpen;
                defaultExpandThinking = target;
                for (int i = 0; i < chatLog.Count; i++) chatLog[i].ExpandThinking = target;
            });
        if (GUI.Button(new Rect(x + 252f, y, 54f, 22f), "复制", btnStyle))
            CopyAllChatLogToClipboard();
        if (GUI.Button(new Rect(x + 310f, y, w - 310f, 22f), "保存战报", btnStyle))
            SaveMatchDecisionLogToDisk(autoSaved: false);
        y += 24f;

        // Header Row 3: Faction Filter (全部4AI / 仅看蓝军 / 仅看红军)
        DrawSegmentedBar(new Rect(x, y, w, 20f),
            new[] { "全部4AI(互盲)", "仅看蓝军(2AI)", "仅看红军(2AI)" },
            chatFactionFilter,
            idx => chatFactionFilter = idx,
            new Color(0.22f, 0.34f, 0.52f, 0.96f));
        y += 23f;

        if (showSystemInInspector)
        {
            float sysH = 128f;
            Rect sBox = new Rect(x, y, w, sysH);
            GUI.color = new Color(0.02f, 0.04f, 0.07f, 0.94f);
            GUI.DrawTexture(sBox, whiteTex);
            GUI.color = Color.white;
            string sysTxt = "<color=#90CAF9><b>[当前 System Prompt · KV 缓存复用]</b></color>\n<color=#B0BEC5>" +
                            PromptBuilder.EscapeRich(currentInspectPrompt.SystemPlain ?? "") + "</color>";
            float cw = w - 20f;
            float sh = Mathf.Max(sysH - 8f, smallRichStyle.CalcHeight(new GUIContent(sysTxt), cw) + 10f);
            systemPromptScrollPos = GUI.BeginScrollView(sBox, systemPromptScrollPos, new Rect(0f, 0f, cw, sh));
            GUI.Label(new Rect(6f, 4f, cw - 6f, sh), sysTxt, smallRichStyle);
            GUI.EndScrollView();
            y += sysH + 6f;
        }

        float logH = lr.yMax - y - 8f;
        Rect logBox = new Rect(x, y, w, logH);
        GUI.color = new Color(0.02f, 0.04f, 0.07f, 0.94f);
        GUI.DrawTexture(logBox, whiteTex);
        GUI.color = Color.white;

        float innerW = w - 22f;
        float totalContentH = CalculateChatLogContentHeight(innerW);
        if (chatAutoScrollPending)
        {
            chatLogScrollPos.y = Mathf.Max(0f, totalContentH - logH + 20f);
            chatAutoScrollPending = false;
        }

        chatLogScrollPos = GUI.BeginScrollView(logBox, chatLogScrollPos, new Rect(0f, 0f, innerW, Mathf.Max(logH - 6f, totalContentH)));
        float cy = 6f;

        if (chatLog.Count == 0 && !isRequestBusy)
        {
            string tip = "<color=#B0BEC5>尚未开始对话。点 [开始推演 F7] / [立即下令 J] / [生成内容] 后，此处将清晰显示每一步战略思想与战术决策因果（Prompt 与思考过程默认折叠，上方可一键全展/全折）。</color>";
            float tipH = smallRichStyle.CalcHeight(new GUIContent(tip), innerW - 10f) + 8f;
            GUI.Label(new Rect(6f, cy, innerW - 10f, tipH), tip, smallRichStyle);
            cy += tipH + 4f;

            if (GUI.Button(new Rect(6f, cy, 176f, 22f), expandStandbyPreview ? "收起待发Prompt预览 ▲" : "展开待发Prompt预览 ▼", btnStyle))
                expandStandbyPreview = !expandStandbyPreview;
            cy += 26f;

            if (expandStandbyPreview)
            {
                string preview = "<color=#FFD54F><b>[实时待发快照预览]</b></color>\n" + (currentInspectPrompt.UserRich ?? "");
                float eh = smallRichStyle.CalcHeight(new GUIContent(preview), innerW - 10f) + 12f;
                GUI.Label(new Rect(6f, cy, innerW - 10f, eh), preview, smallRichStyle);
            }
        }
        else
        {
            for (int i = 0; i < chatLog.Count; i++)
            {
                ChatLogEntry e = chatLog[i];
                if (chatFactionFilter == 1 && !e.IsBlueTeam) continue;
                if (chatFactionFilter == 2 && e.IsBlueTeam) continue;
                // Turn Header Strip (Faction + Strategic/Tactical color coded)
                Rect hdr = new Rect(4f, cy, innerW - 8f, 22f);
                if (e.IsBlueTeam)
                    GUI.color = e.TaskType == LlmTaskType.StrategicPlan ? new Color(0.19f, 0.17f, 0.40f, 0.95f) : new Color(0.10f, 0.20f, 0.30f, 0.95f);
                else
                    GUI.color = e.TaskType == LlmTaskType.StrategicPlan ? new Color(0.38f, 0.14f, 0.28f, 0.95f) : new Color(0.30f, 0.14f, 0.14f, 0.95f);
                GUI.DrawTexture(hdr, whiteTex);
                GUI.color = Color.white;
                bool hasThink = !string.IsNullOrEmpty(e.ThinkingText);
                string hdrColor = e.IsBlueTeam ? "#8BE9FD" : "#FF9E94";
                GUI.Label(new Rect(8f, cy + 2f, innerW - (hasThink ? 186f : 96f), 20f),
                    $"<color={hdrColor}><b>#{e.TurnNo} [{e.SimSec:0.0}s] {e.LayerTag}</b></color>", bodyStyle);
                if (hasThink)
                {
                    string thBtnLbl = e.ExpandThinking ? "思考▼" : $"思考▶({e.ThinkingText.Length})";
                    if (GUI.Button(new Rect(innerW - 178f, cy + 1f, 90f, 20f), thBtnLbl, btnStyle))
                        e.ExpandThinking = !e.ExpandThinking;
                }
                if (GUI.Button(new Rect(innerW - 84f, cy + 1f, 76f, 20f), e.ExpandPrompt ? "收起P" : "展开P", btnStyle))
                    e.ExpandPrompt = !e.ExpandPrompt;
                cy += 25f;

                if (e.ExpandPrompt)
                {
                    string pRich = "<color=#B0BEC5>[输入 Prompt · </color><color=#FF6B6B><b>红=变化</b></color><color=#B0BEC5> | </color><color=#FFD54F><b>金=实时</b></color><color=#B0BEC5>]</color>\n" + (e.Prompt.UserRich ?? "");
                    float ph = smallRichStyle.CalcHeight(new GUIContent(pRich), innerW - 14f) + 6f;
                    GUI.Label(new Rect(8f, cy, innerW - 14f, ph), pRich, smallRichStyle);
                    cy += ph + 4f;
                }

                if (hasThink && e.ExpandThinking)
                {
                    string tRich = "<color=#C7A6FF><b>[Thinking 思考过程]</b>\n" + PromptBuilder.EscapeRich(e.ThinkingText) + "</color>";
                    float th = smallRichStyle.CalcHeight(new GUIContent(tRich), innerW - 18f) + 8f;
                    GUI.color = new Color(0.11f, 0.08f, 0.19f, 0.92f);
                    GUI.DrawTexture(new Rect(6f, cy, innerW - 12f, th), whiteTex);
                    GUI.color = Color.white;
                    GUI.Label(new Rect(10f, cy + 4f, innerW - 18f, th - 4f), tRich, smallRichStyle);
                    cy += th + 4f;
                }

                string outTxt = FormatTurnOutputRich(e);
                float oh = smallRichStyle.CalcHeight(new GUIContent(outTxt), innerW - 14f) + 8f;
                if (e.IsBlueTeam)
                    GUI.color = e.TaskType == LlmTaskType.StrategicPlan ? new Color(0.09f, 0.08f, 0.19f, 0.92f) : new Color(0.06f, 0.11f, 0.15f, 0.90f);
                else
                    GUI.color = e.TaskType == LlmTaskType.StrategicPlan ? new Color(0.18f, 0.07f, 0.14f, 0.92f) : new Color(0.16f, 0.08f, 0.08f, 0.90f);
                GUI.DrawTexture(new Rect(6f, cy, innerW - 12f, oh), whiteTex);
                GUI.color = Color.white;
                GUI.Label(new Rect(10f, cy + 4f, innerW - 18f, oh - 4f), outTxt, smallRichStyle);
                cy += oh + 8f;
            }

            // Live streaming card at bottom
            if (isRequestBusy)
            {
                string tkCopy, txtCopy;
                double ttft;
                lock (streamLock) { tkCopy = liveStreamingThinking; txtCopy = liveStreamingText; ttft = liveStreamingTtftMs; }

                Rect lHdr = new Rect(4f, cy, innerW - 8f, 22f);
                GUI.color = new Color(0.32f, 0.24f, 0.08f, 0.95f);
                GUI.DrawTexture(lHdr, whiteTex);
                GUI.color = Color.white;
                string ttftTag = ttft >= 0 ? $"TTFT {ttft:0}ms" : $"{reqWallSw.ElapsedMilliseconds}ms 思考/推理中...";
                GUI.Label(new Rect(8f, cy + 2f, innerW - 16f, 20f),
                    $"<color=#FFD166><b>#{chatTurnCounter + 1} [{pendingInFlightLayerTag}] 生成中 ({ttftTag})</b></color>", bodyStyle);
                cy += 25f;

                if (defaultExpandPrompt)
                {
                    string curPr = "<color=#FFD54F><b>[本次输入]</b></color>\n" + (currentInspectPrompt.UserRich ?? "");
                    float cph = smallRichStyle.CalcHeight(new GUIContent(curPr), innerW - 14f) + 4f;
                    GUI.Label(new Rect(8f, cy, innerW - 14f, cph), curPr, smallRichStyle);
                    cy += cph + 4f;
                }

                if (!string.IsNullOrEmpty(tkCopy))
                {
                    if (defaultExpandThinking)
                    {
                        string ltk = "<color=#C7A6FF><b>[Thinking 实时思考中...]</b>\n" + PromptBuilder.EscapeRich(tkCopy) + "</color>";
                        float lth = smallRichStyle.CalcHeight(new GUIContent(ltk), innerW - 18f) + 6f;
                        GUI.Label(new Rect(10f, cy, innerW - 18f, lth), ltk, smallRichStyle);
                        cy += lth + 4f;
                    }
                    else
                    {
                        GUI.Label(new Rect(10f, cy, innerW - 18f, 18f), $"<color=#C7A6FF>[Thinking 思考中... 已生成 {tkCopy.Length} 字（已折叠）]</color>", smallRichStyle);
                        cy += 20f;
                    }
                }
                if (!string.IsNullOrEmpty(txtCopy))
                {
                    string lct = "<color=#7CFF9B><b>[正文输出中...]</b>\n" + PromptBuilder.EscapeRich(txtCopy) + "</color>";
                    float lch = smallRichStyle.CalcHeight(new GUIContent(lct), innerW - 18f) + 6f;
                    GUI.Label(new Rect(10f, cy, innerW - 18f, lch), lct, smallRichStyle);
                }
            }
        }
        GUI.EndScrollView();
    }

    static string FormatTurnOutputRich(ChatLogEntry e)
    {
        if (!string.IsNullOrEmpty(e.FormattedDecision))
        {
            string headCol = e.IsBlueTeam
                ? (e.TaskType == LlmTaskType.StrategicPlan ? "#D7B4FF" : "#7CFF9B")
                : (e.TaskType == LlmTaskType.StrategicPlan ? "#FF9EC4" : "#FFAB91");
            return $"<color={headCol}><b>{PromptBuilder.EscapeRich(e.FormattedDecision)}</b></color>" +
                   $"\n<color=#8FA4B8>{PromptBuilder.EscapeRich(e.RawOutput)}</color>" +
                   $"\n<color=#90CAF9>{e.Telemetry}</color>";
        }
        return "<color=#7CFF9B><b>[回复]</b></color> " + PromptBuilder.EscapeRich(e.RawOutput) +
               $"\n<color=#90CAF9>{e.Telemetry}</color>";
    }

    float CalculateChatLogContentHeight(float innerW)
    {
        float h = 16f;
        if (chatLog.Count == 0 && !isRequestBusy)
        {
            h += 120f;
            if (expandStandbyPreview)
            {
                string preview = "<color=#FFD54F><b>[实时待发快照预览]</b></color>\n" + (currentInspectPrompt.UserRich ?? "");
                h += smallRichStyle.CalcHeight(new GUIContent(preview), innerW - 10f) + 20f;
            }
            return h;
        }

        for (int i = 0; i < chatLog.Count; i++)
        {
            var e = chatLog[i];
            if (chatFactionFilter == 1 && !e.IsBlueTeam) continue;
            if (chatFactionFilter == 2 && e.IsBlueTeam) continue;
            h += 25f;
            if (e.ExpandPrompt)
            {
                string pRich = "<color=#B0BEC5>[输入 Prompt · </color><color=#FF6B6B><b>红=变化</b></color><color=#B0BEC5> | </color><color=#FFD54F><b>金=实时</b></color><color=#B0BEC5>]</color>\n" + (e.Prompt.UserRich ?? "");
                h += smallRichStyle.CalcHeight(new GUIContent(pRich), innerW - 14f) + 10f;
            }
            if (!string.IsNullOrEmpty(e.ThinkingText) && e.ExpandThinking)
            {
                string tRich = "<color=#C7A6FF><b>[Thinking 思考过程]</b>\n" + PromptBuilder.EscapeRich(e.ThinkingText) + "</color>";
                h += smallRichStyle.CalcHeight(new GUIContent(tRich), innerW - 18f) + 12f;
            }
            string outTxt = FormatTurnOutputRich(e);
            h += smallRichStyle.CalcHeight(new GUIContent(outTxt), innerW - 14f) + 16f;
        }
        if (isRequestBusy) h += (defaultExpandPrompt ? 340f : 140f);
        return h;
    }

    void CopyAllChatLogToClipboard()
    {
        var sb = new StringBuilder(4096);
        sb.AppendLine("=== SYSTEM PROMPT ===").AppendLine(currentInspectPrompt.SystemPlain ?? "");
        for (int i = 0; i < chatLog.Count; i++)
        {
            var e = chatLog[i];
            sb.AppendLine($"\n--- #{e.TurnNo} [{e.SimSec:0.0}s] {e.LayerTag} ---");
            sb.AppendLine("[USER]").AppendLine(e.Prompt.UserPlain ?? "");
            if (!string.IsNullOrEmpty(e.ThinkingText))
                sb.AppendLine("[THINKING]").AppendLine(e.ThinkingText);
            sb.AppendLine("[OUTPUT]").AppendLine(e.RawOutput);
            sb.AppendLine(e.Telemetry);
        }
        GUIUtility.systemCopyBuffer = sb.ToString();
        SetActionBanner($"已复制全部 {chatLog.Count} 轮完整对话与思考记录到剪贴板。");
    }

    // -------------------------------------------------------------------------
    // Right Panel: Zero-Ambiguity Segmented Controls
    // -------------------------------------------------------------------------
    void DrawRightControlPanel(float scale)
    {
        Rect pr = GetRightPanelRect(scale);
        GUI.color = new Color(0.05f, 0.07f, 0.12f, 0.93f);
        GUI.DrawTexture(pr, whiteTex);
        GUI.color = Color.white;

        float x = pr.x + 12f;
        float y = pr.y + 10f;
        float w = pr.width - 24f;

        string statusTag = !llmEnabled ? "<color=#B0BEC5>[兜底AI]</color>"
            : (isRequestBusy ? "<color=#FFD166>[推理中...]</color>"
            : (lastResult != null && lastResult.Source == "LIVE_LLM" ? "<color=#7CFF9B>[LIVE]</color>" : "<color=#FFAB6B>[READY]</color>"));

        GUI.Label(new Rect(x, y, w - 172f, 24f), $"<color=#8BE9FD>10B v4 战术与性能测试</color> {statusTag}", titleStyle);
        {
            DrawColoredButton(new Rect(x + w - 168f, y, 44f, 22f), "网格",
                showGridOverlay ? new Color(0.18f, 0.44f, 0.52f) : new Color(0.18f, 0.20f, 0.26f),
                () => { showGridOverlay = !showGridOverlay; if (gridLinesRoot != null) gridLinesRoot.SetActive(showGridOverlay); });
            DrawColoredButton(new Rect(x + w - 120f, y, 44f, 22f), "数字",
                showPerUnitNumbers ? new Color(0.18f, 0.44f, 0.52f) : new Color(0.18f, 0.20f, 0.26f),
                () => showPerUnitNumbers = !showPerUnitNumbers);
            if (GUI.Button(new Rect(x + w - 72f, y, 34f, 22f), "A-", btnStyle))
                userScaleMul = Mathf.Max(0.75f, userScaleMul - 0.10f);
            if (GUI.Button(new Rect(x + w - 34f, y, 34f, 22f), "A+", btnStyle))
                userScaleMul = Mathf.Min(1.50f, userScaleMul + 0.10f);
        }
        y += 28f;

        if (IsArenaActive)
        {
            float bw3 = (w - 10f) / 3f;
            string startBtnTxt = openingLlmPrepPending ? $"开局思考({openingPrepDone}/{Math.Max(1, openingPrepTotal)})" : (battleStarted ? "已开战(F7)" : "开始推演 [F7]");
            Color startBtnCol = openingLlmPrepPending ? new Color(0.42f, 0.24f, 0.54f) : (battleStarted ? new Color(0.22f, 0.36f, 0.24f) : new Color(0.62f, 0.24f, 0.18f));
            DrawColoredButton(new Rect(x, y, bw3, 26f), startBtnTxt, startBtnCol, StartBattle);
            DrawColoredButton(new Rect(x + (bw3 + 5f), y, bw3, 26f), isPaused ? "继续推演 [P]" : "暂停推演 [P]",
                isPaused ? new Color(0.56f, 0.38f, 0.14f) : new Color(0.24f, 0.27f, 0.34f), TogglePause);
            DrawColoredButton(new Rect(x + (bw3 + 5f) * 2f, y, bw3, 26f), "重置开局 [R]",
                new Color(0.24f, 0.28f, 0.38f), ResetTacticalArena);
            y += 29f;

            // Blue Control Segmented Bar
            DrawSegmentedBar(new Rect(x, y, w, 22f), new[] { "蓝军: LLM指挥", "蓝军: 规则AI", "蓝军: 手动控制" }, (int)blueMode, idx =>
            {
                blueMode = (BlueControlMode)idx;
                if (blueMode == BlueControlMode.Llm) autoLoopEnabled = true;
            }, new Color(0.16f, 0.46f, 0.38f, 0.98f));
            y += 25f;

            // Red Control Segmented Bar (Symmetric Mirror LLM Switch!)
            DrawSegmentedBar(new Rect(x, y, w, 22f), new[] { "红军: 规则AI(6.5s)", "红军: LLM指挥(镜像)" }, (int)redMode, idx =>
            {
                redMode = (RedControlMode)idx;
                if (redMode == RedControlMode.Llm) autoLoopEnabled = true;
            }, new Color(0.54f, 0.18f, 0.22f, 0.98f));
            y += 25f;
        }

        // Task Tab Segmented Bar
        DrawSegmentedBar(new Rect(x, y, w, 26f), new[] { "1.多小队决策", "2.新闻/推特(流)", "3.自由问答(流)" }, (int)currentTab, idx =>
        {
            currentTab = (LlmTaskType)idx;
            TacticalSnapshot s = BuildTacticalSnapshot();
            currentInspectPrompt = BuildPromptForCurrentTab(in s);
        });
        y += 30f;

        float tabBodyH = pr.yMax - y - 122f;
        if (currentTab == LlmTaskType.MultiSquadChoice) DrawTab1MultiSquad(x, y, w, tabBodyH);
        else if (currentTab == LlmTaskType.NewsHeadlines) DrawTab2Headlines(x, y, w, tabBodyH);
        else DrawTab3FreeChat(x, y, w, tabBodyH);
        y += tabBodyH + 6f;

        // Shared Telemetry Footer
        GUI.color = new Color(0.08f, 0.12f, 0.18f, 0.94f);
        GUI.DrawTexture(new Rect(x, y, w, 54f), whiteTex);
        GUI.color = Color.white;
        var cur = lastResult;
        double lat = cur != null ? cur.WallLatencyMs : 0.0;
        double ttft = cur != null ? cur.TtftMs : 0.0;
        double tps = cur != null ? cur.TokensPerSec : 0.0;
        int pt = cur != null ? cur.PromptTokens : 0;
        int ct = cur != null ? cur.CachedTokens : 0;
        int ot = cur != null ? cur.CompletionTokens : 0;
        float dispFps = benchActive && benchLastFps > 0f ? benchLastFps : liveFps;
        string fmtRate = totalLlmCalls > 0 ? $"{validFormatCalls}/{totalLlmCalls}" : "-";

        GUI.Label(new Rect(x + 8f, y + 4f, w - 16f, 22f),
            $"模型:{ModelName} ({BackendLabel}) | 合法:{fmtRate} | <b>{dispFps:0.0} FPS</b> (峰{liveMaxFrameMs:0}ms)", bodyStyle);
        GUI.Label(new Rect(x + 8f, y + 26f, w - 16f, 22f),
            $"TTFT: <b>{ttft:0}ms</b> | 总:{lat:0}ms({tps:0.0}t/s) | {pt}p(缓{ct})->{ot}t", bodyStyle);
        y += 58f;

        if (!string.IsNullOrEmpty(actionBanner) && Time.realtimeSinceStartup <= actionBannerUntil)
            GUI.Label(new Rect(x, y, w, 20f), $"<color=#7CFF9B>{actionBanner}</color>", bodyStyle);
        else if (!string.IsNullOrEmpty(selfCheckReportPath))
            GUI.Label(new Rect(x, y, w, 20f), $"<color=#9BE7FF>自测报告: {Path.GetFileName(selfCheckReportPath)}</color>", bodyStyle);
        y += 22f;

        {
            float bw3 = (w - 10f) / 3f;
            DrawColoredButton(new Rect(x, y, bw3 * 1.35f, 28f),
                selfCheckRunning ? "自测跑分中..." : "一键自测并导出",
                new Color(0.20f, 0.44f, 0.28f),
                () => { if (!selfCheckRunning) StartCoroutine(RunInGameSelfBenchmarkCoroutine()); });
            DrawColoredButton(new Rect(x + bw3 * 1.35f + 5f, y, bw3 * 0.90f, 28f), "模拟超时150ms",
                new Color(0.46f, 0.30f, 0.16f), () => TriggerCurrentTaskNow(overrideTimeoutMs: 150));
            DrawColoredButton(new Rect(x + bw3 * 2.25f + 10f, y, bw3 * 0.75f, 28f), "退出10B",
                new Color(0.42f, 0.18f, 0.18f), ExitTacticalArena);
        }
    }

    void DrawSegmentedBar(Rect rect, string[] labels, int selectedIdx, Action<int> onSelect, Color? activeCol = null)
    {
        int n = labels.Length;
        float gap = 4f;
        float bw = (rect.width - gap * (n - 1)) / n;
        Color hi = activeCol ?? new Color(0.16f, 0.48f, 0.68f, 0.98f);
        Color lo = new Color(0.12f, 0.15f, 0.21f, 0.88f);
        for (int i = 0; i < n; i++)
        {
            bool sel = i == selectedIdx;
            Rect r = new Rect(rect.x + i * (bw + gap), rect.y, bw, rect.height);
            GUI.color = sel ? hi : lo;
            GUI.DrawTexture(r, whiteTex);
            GUI.color = Color.white;
            string lbl = sel ? $"<b>{labels[i]}</b>" : $"<color=#A8B4C2>{labels[i]}</color>";
            if (GUI.Button(r, lbl, badgeStyle))
            {
                if (i != selectedIdx) onSelect?.Invoke(i);
            }
        }
    }

    void DrawTab1MultiSquad(float x, float y, float w, float h)
    {
        TacticalSnapshot snap = BuildTacticalSnapshot();
        var r = lastChoiceResult;

        // High-Level Strategy Boxes + 6-Doctrine Selectors (when DualHierarchical)
        if (reasoningMode == ReasoningLayerMode.DualHierarchical)
        {
            GUI.color = new Color(0.12f, 0.09f, 0.21f, 0.94f);
            GUI.DrawTexture(new Rect(x, y, w, 56f), whiteTex);
            GUI.color = Color.white;
            string docTag = string.IsNullOrEmpty(activeDoctrineName) ? "" : $" · {activeDoctrineName}";
            string ageTag = activeStrategySimSec >= 0f && bootstrap?.World != null
                ? $" · {Mathf.Max(0f, bootstrap.World.CurrentTick / 20f - activeStrategySimSec):0}s前"
                : "";
            string st = string.IsNullOrEmpty(activeStrategyText)
                ? "<color=#C7A6FF><b>[蓝方战略参考]</b></color> 开战同步完成后下达首轮指令 →"
                : $"<color=#C7A6FF><b>[蓝战略{ageTag}{docTag}]</b></color> {PromptBuilder.EscapeRich(TruncateStr(activeStrategyText, 44))}";
            GUI.Label(new Rect(x + 8f, y + 3f, w - 88f, 50f), st, smallRichStyle);
            DrawColoredButton(new Rect(x + w - 76f, y + 13f, 68f, 30f), "重算蓝略", new Color(0.32f, 0.20f, 0.48f), () => TriggerStrategicPlanNow());
            y += 59f;

            DrawSegmentedBar(new Rect(x, y, w, 20f),
                new[] { "AI自选", "合围", "避实", "防空", "缓推", "伏击", "绝境" },
                (int)forcedDoctrine,
                idx => forcedDoctrine = (StrategicDoctrine)idx,
                new Color(0.42f, 0.24f, 0.56f, 0.98f));
            y += 23f;

            if (redMode == RedControlMode.Llm)
            {
                GUI.color = new Color(0.20f, 0.08f, 0.14f, 0.94f);
                GUI.DrawTexture(new Rect(x, y, w, 50f), whiteTex);
                GUI.color = Color.white;
                string rDocTag = string.IsNullOrEmpty(redActiveDoctrineName) ? "" : $" · {redActiveDoctrineName}";
                string rAgeTag = redActiveStrategySimSec >= 0f && bootstrap?.World != null
                    ? $" · {Mathf.Max(0f, bootstrap.World.CurrentTick / 20f - redActiveStrategySimSec):0}s前"
                    : "";
                string rst = string.IsNullOrEmpty(redActiveStrategyText)
                    ? "<color=#FF9EC4><b>[红方镜像战略]</b></color> 与蓝方共享同模板，互盲对抗中..."
                    : $"<color=#FF9EC4><b>[红战略{rAgeTag}{rDocTag}]</b></color> {PromptBuilder.EscapeRich(TruncateStr(redActiveStrategyText, 44))}";
                GUI.Label(new Rect(x + 8f, y + 3f, w - 88f, 44f), rst, smallRichStyle);
                DrawColoredButton(new Rect(x + w - 76f, y + 11f, 68f, 28f), "重算红略", new Color(0.48f, 0.18f, 0.26f),
                    () => EnqueueLlmReq(new PendingLlmReq { Side = Team.Red, Task = LlmTaskType.StrategicPlan }));
                y += 53f;

                DrawSegmentedBar(new Rect(x, y, w, 20f),
                    new[] { "红自选", "合围", "避实", "防空", "缓推", "伏击", "绝境" },
                    (int)redForcedDoctrine,
                    idx => redForcedDoctrine = (StrategicDoctrine)idx,
                    new Color(0.56f, 0.20f, 0.30f, 0.98f));
                y += 23f;
            }
        }

        // 3 Squad Status Cards (compact when Red LLM active)
        float cardH = (redMode == RedControlMode.Llm && reasoningMode == ReasoningLayerMode.DualHierarchical) ? 26f : 33f;
        for (int s = 0; s < 3; s++)
        {
            ref readonly SquadBrief sq = ref snap.BlueSquads[s];
            GUI.color = new Color(0.08f, 0.12f, 0.19f, 0.95f);
            GUI.DrawTexture(new Rect(x, y, w, cardH), whiteTex);
            GUI.color = Color.white;
            string ord = s == 0 ? (r?.OrderS1 ?? blueSquadOrders[0]) : (s == 1 ? (r?.OrderS2 ?? blueSquadOrders[1]) : (r?.OrderS3 ?? blueSquadOrders[2]));
            string via = s == 0 ? (r?.ViaS1 ?? blueSquadVia[0]) : (s == 1 ? (r?.ViaS2 ?? blueSquadVia[1]) : "");
            string fuelTxt = sq.UsesFuel ? $" 油{sq.AvgFuelPct}%" : "";
            string statusLine = sq.AliveCount <= 0
                ? $"<color=#90A4AE><b>{sq.Code} {sq.Name}</b> 【已全灭】</color>"
                : $"<color=#6BE4FF><b>[{sq.GridCode}] {sq.Code} {sq.Name}</b></color> {sq.AliveCount}/{sq.TotalCount} 血{sq.AvgHpPct}% 弹{sq.AvgAmmoPct}%{fuelTxt} → <color=#FFE074><b>{PromptBuilder.FormatOrderAndVia(ord, via)}</b></color>";
            GUI.Label(new Rect(x + 8f, y + (cardH < 30f ? 4f : 7f), w - 16f, 22f), statusLine, bodyStyle);
            y += cardH + 3f;
        }

        // Current Plan & Permutation Box
        float planBoxH = (redMode == RedControlMode.Llm && reasoningMode == ReasoningLayerMode.DualHierarchical) ? 38f : 48f;
        GUI.color = new Color(0.08f, 0.11f, 0.17f, 0.95f);
        GUI.DrawTexture(new Rect(x, y, w, planBoxH), whiteTex);
        GUI.color = Color.white;
        string planStr = r != null ? PromptBuilder.EscapeRich(r.DisplaySummary) : "等待指令... 点 [开始推演 F7]，左侧4-AI群聊实时显示红蓝双方思考与决策。";
        if (lastPermResult != null && !string.IsNullOrEmpty(lastPermResult.DetailSummary))
            planStr += $"\n<color=#FFE074>{lastPermResult.DetailSummary}</color>";
        GUI.Label(new Rect(x + 8f, y + 3f, w - 16f, planBoxH - 6f), planStr, smallRichStyle);
        y += planBoxH + 4f;

        // Reasoning Mode Segmented Bar
        DrawSegmentedBar(new Rect(x, y, w, 24f), new[] { "双层分层(25s+6.5s)", "单层快思(无思考)", "单层深思(含思考)" }, (int)reasoningMode,
            idx => reasoningMode = (ReasoningLayerMode)idx, new Color(0.34f, 0.22f, 0.52f, 0.98f));
        y += 28f;

        // Seed & Output Format Segmented Bars side-by-side
        float halfW = (w - 8f) * 0.5f;
        DrawSegmentedBar(new Rect(x, y, halfW, 24f), new[] { "固定种子42", "随机种子" }, fixedSeedMode ? 0 : 1,
            idx => fixedSeedMode = (idx == 0));
        DrawSegmentedBar(new Rect(x + halfW + 8f, y, halfW, 24f), new[] { "JSON含简评", "纯JSON" }, includePlanInChoice ? 0 : 1,
            idx => includePlanInChoice = (idx == 0));
        y += 28f;

        // Action Buttons Row 1
        float bw3 = (w - 10f) / 3f;
        DrawColoredButton(new Rect(x, y, bw3, 28f), "立即下令 [J]", new Color(0.16f, 0.42f, 0.56f),
            () => TriggerCurrentTaskNow(applyOrders: true));
        DrawColoredButton(new Rect(x + bw3 + 5f, y, bw3, 28f), autoLoopEnabled ? "自动6.5s: 开" : "自动6.5s: 关",
            autoLoopEnabled ? new Color(0.18f, 0.46f, 0.32f) : new Color(0.24f, 0.26f, 0.34f),
            () => { autoLoopEnabled = !autoLoopEnabled; if (bootstrap?.World != null) nextTacticalSimSec = bootstrap.World.CurrentTick / 20.0 + 0.3; });
        DrawColoredButton(new Rect(x + (bw3 + 5f) * 2f, y, bw3, 28f), llmEnabled ? "后端: 本地LLM" : "后端: 规则兜底",
            llmEnabled ? new Color(0.22f, 0.38f, 0.28f) : new Color(0.46f, 0.22f, 0.22f),
            () => llmEnabled = !llmEnabled);
        y += 32f;

        // Probe Row 2
        DrawColoredButton(new Rect(x, y, halfW, 26f), $"S{selectedProbeSquadIdx + 1} 1-Tok概率",
            new Color(0.22f, 0.36f, 0.48f), () => TriggerSingleProbeNow(selectedProbeSquadIdx));
        DrawColoredButton(new Rect(x + halfW + 8f, y, halfW, 26f), $"S{selectedProbeSquadIdx + 1} 选项乱序检偏",
            new Color(0.38f, 0.28f, 0.44f), () =>
            {
                TriggerPermutationTestNow(selectedProbeSquadIdx);
                selectedProbeSquadIdx = (selectedProbeSquadIdx + 1) % 3;
            });
    }

    static string FormatHeadlineStyle(NewsHeadlineStyle s)
    {
        switch (s)
        {
            case NewsHeadlineStyle.Tabloid: return "毒舌小报";
            case NewsHeadlineStyle.SoldierTweets: return "士兵推特";
            default: return "战地头条";
        }
    }

    void DrawTab2Headlines(float x, float y, float w, float h)
    {
        // Style Segmented Bar (Clear Selected Highlight!)
        DrawSegmentedBar(new Rect(x, y, w, 26f), new[] { "战地头条", "毒舌小报", "士兵推特" }, (int)headlineStyle, idx =>
        {
            headlineStyle = (NewsHeadlineStyle)idx;
            TacticalSnapshot s = BuildTacticalSnapshot();
            currentInspectPrompt = BuildPromptForCurrentTab(in s);
        });
        y += 30f;

        float halfW = (w - 8f) * 0.5f;
        DrawSegmentedBar(new Rect(x, y, halfW, 22f), new[] { "思考: 关", "思考: 开" }, freeTaskThinkingEnabled ? 1 : 0,
            idx => freeTaskThinkingEnabled = (idx == 1), new Color(0.34f, 0.22f, 0.52f, 0.98f));
        DrawSegmentedBar(new Rect(x + halfW + 8f, y, halfW, 22f), new[] { "固定42", "随机" }, fixedSeedMode ? 0 : 1,
            idx => fixedSeedMode = (idx == 0));
        y += 26f;

        float boxH = Mathf.Max(140f, h - 98f);
        GUI.color = new Color(0.08f, 0.11f, 0.17f, 0.95f);
        GUI.DrawTexture(new Rect(x, y, w, boxH), whiteTex);
        GUI.color = Color.white;

        string txt;
        if (isRequestBusy && currentTab == LlmTaskType.NewsHeadlines)
        {
            string s; double ttft;
            lock (streamLock) { s = liveStreamingText; ttft = liveStreamingTtftMs; }
            txt = string.IsNullOrEmpty(s) ? "战地频道拟稿中（思考或等待首字）..." : $"<color=#FFD166>[首字 {ttft:0}ms]</color>\n{PromptBuilder.EscapeRich(s)}";
        }
        else if (lastHeadlineResult != null)
        {
            txt = $"<color=#9BE7FF>【{FormatHeadlineStyle(headlineStyle)} · 流式生成】</color>\n{PromptBuilder.EscapeRich(lastHeadlineResult.DisplaySummary)}";
        }
        else
        {
            txt = "题型 2：流式生成战地头条 / 毒舌小报 / 士兵推特（测试概括、戏剧反讽与前线角色代入）。上方直接点选当前激活风格。";
        }
        GUI.Label(new Rect(x + 10f, y + 6f, w - 20f, boxH - 12f), txt, wrapStyle);
        y += boxH + 6f;

        DrawColoredButton(new Rect(x, y, halfW, 30f), "生成内容 [J]", new Color(0.16f, 0.42f, 0.56f), () => TriggerCurrentTaskNow());
        DrawColoredButton(new Rect(x + halfW + 8f, y, halfW, 30f), newsAutoLoopEnabled ? "自动8s刷新: 开" : "自动8s刷新: 关",
            newsAutoLoopEnabled ? new Color(0.18f, 0.46f, 0.32f) : new Color(0.24f, 0.26f, 0.34f),
            () => { newsAutoLoopEnabled = !newsAutoLoopEnabled; nextNewsAutoAt = Time.realtimeSinceStartup + 0.3f; });
    }

    void DrawTab3FreeChat(float x, float y, float w, float h)
    {
        float halfW = (w - 8f) * 0.5f;
        DrawSegmentedBar(new Rect(x, y, halfW, 22f), new[] { "思考: 关", "思考: 开" }, freeTaskThinkingEnabled ? 1 : 0,
            idx => freeTaskThinkingEnabled = (idx == 1), new Color(0.34f, 0.22f, 0.52f, 0.98f));
        GUI.Label(new Rect(x + halfW + 8f, y + 1f, halfW - 60f, 22f), $"多轮记忆: {Math.Min(3, chatHistoryPairs.Count)}/3轮", bodyStyle);
        if (GUI.Button(new Rect(x + w - 54f, y, 54f, 22f), "清记忆", btnStyle))
            chatHistoryPairs.Clear();
        y += 26f;

        float boxH = Mathf.Max(118f, h - 124f);
        GUI.color = new Color(0.08f, 0.11f, 0.17f, 0.95f);
        GUI.DrawTexture(new Rect(x, y, w, boxH), whiteTex);
        GUI.color = Color.white;

        string ans;
        if (isRequestBusy && currentTab == LlmTaskType.FreeChat)
        {
            string s; double ttft;
            lock (streamLock) { s = liveStreamingText; ttft = liveStreamingTtftMs; }
            ans = string.IsNullOrEmpty(s) ? "战术参谋思考中（等待首字）..." : $"<color=#FFD166>[首字 {ttft:0}ms]</color>\n{PromptBuilder.EscapeRich(s)}";
        }
        else if (lastChatResult != null)
        {
            ans = $"<color=#7CFF9B>【参谋回答】</color>\n{PromptBuilder.EscapeRich(lastChatResult.DisplaySummary)}";
        }
        else
        {
            ans = "题型 3：多轮战术自由问答（带近 3 轮记忆，流式输出）。在下方输入问题或点快捷提问按钮。";
        }
        GUI.Label(new Rect(x + 10f, y + 6f, w - 20f, boxH - 12f), ans, wrapStyle);
        y += boxH + 6f;

        GUI.SetNextControlName("Stage10B_ChatInput");
        chatInputText = GUI.TextField(new Rect(x, y, w - 76f, 28f), chatInputText ?? "", 180, textFieldStyle);
        DrawColoredButton(new Rect(x + w - 70f, y, 70f, 28f), "发送", new Color(0.16f, 0.46f, 0.60f),
            () => { GUI.FocusControl(null); TriggerCurrentTaskNow(); });
        y += 32f;

        float qw = (w - 6f) * 0.5f;
        for (int q = 0; q < QuickChatQuestions.Length; q++)
        {
            float qx = x + (q % 2) * (qw + 6f);
            float qy = y + (q / 2) * 28f;
            int idx = q;
            DrawColoredButton(new Rect(qx, qy, qw, 24f), QuickChatQuestions[idx], new Color(0.20f, 0.25f, 0.34f), () =>
            {
                chatInputText = QuickChatQuestions[idx];
                GUI.FocusControl(null);
                TriggerCurrentTaskNow();
            });
        }
    }

    void DrawColoredButton(Rect r, string label, Color bg, Action onClick)
    {
        GUI.color = bg;
        GUI.DrawTexture(r, whiteTex);
        GUI.color = Color.white;
        if (GUI.Button(r, label, btnStyle))
            onClick?.Invoke();
    }

    // -------------------------------------------------------------------------
    // In-Game 1-Click Self-Benchmark
    // -------------------------------------------------------------------------
    IEnumerator RunInGameSelfBenchmarkCoroutine()
    {
        selfCheckRunning = true;
        benchActive = true;
        if (!battleStarted) StartBattle();

        string baseDir = Directory.GetParent(Application.dataPath)?.FullName ?? Environment.CurrentDirectory;
        string outDir = Path.Combine(baseDir, "out_10b_selfcheck");
        Directory.CreateDirectory(outDir);
        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var reportSb = new StringBuilder(4096);

        reportSb.AppendLine("=== Stage 10B v3 本地模型三题型自测报告 ===");
        reportSb.AppendLine($"时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        reportSb.AppendLine($"GPU: {SystemInfo.graphicsDeviceName} ({SystemInfo.graphicsMemorySize} MB) | CPU: {SystemInfo.processorType} | 分辨率: {Screen.width}x{Screen.height} VSync={QualitySettings.vSyncCount}");
        reportSb.AppendLine($"模型: {ModelName} | 后端: {BackendLabel} | URL: {LlmBaseUrl}");
        reportSb.AppendLine();

        yield return RunSelfPhaseCoroutine("Baseline_空闲基准", 4.0f, 0, LlmTaskType.MultiSquadChoice, false, false, reportSb);
        currentTab = LlmTaskType.MultiSquadChoice;
        yield return RunSelfPhaseCoroutine("Strategic_高层高思规划", 0f, 2, LlmTaskType.StrategicPlan, false, true, reportSb);
        yield return RunSelfPhaseCoroutine("Task1A_多小队低思含简评+绕路", 0f, 3, LlmTaskType.MultiSquadChoice, true, false, reportSb);
        yield return RunSelfPhaseCoroutine("Task1Deep_多小队深思+Schema", 0f, 2, LlmTaskType.MultiSquadChoice, true, true, reportSb);
        yield return RunSelfProbePhaseCoroutine(reportSb);
        currentTab = LlmTaskType.NewsHeadlines;
        headlineStyle = NewsHeadlineStyle.SoldierTweets;
        yield return RunSelfPhaseCoroutine("Task2_流式士兵推特", 0f, 2, LlmTaskType.NewsHeadlines, false, false, reportSb);
        currentTab = LlmTaskType.FreeChat;
        yield return RunSelfPhaseCoroutine("Task3_流式多轮自由问答", 0f, 3, LlmTaskType.FreeChat, false, false, reportSb);

        string txtPath = Path.Combine(outDir, $"report_10b_{stamp}.txt");
        File.WriteAllText(txtPath, reportSb.ToString(), new UTF8Encoding(false));
        selfCheckReportPath = txtPath;
        selfCheckRunning = false;
        benchActive = false;
        SetActionBanner($"自测完成！报告已导出: {txtPath}");
    }

    IEnumerator RunSelfPhaseCoroutine(string phaseName, float idleSec, int calls, LlmTaskType task, bool incPlan, bool thinkOn, StringBuilder reportSb)
    {
        benchFrameDtsMs.Clear();
        benchFrameBusy.Clear();
        benchResults.Clear();
        var sw = Stopwatch.StartNew();

        if (calls <= 0)
        {
            while (sw.Elapsed.TotalSeconds < idleSec)
            {
                yield return null;
                benchFrameDtsMs.Add(Time.unscaledDeltaTime * 1000.0);
                benchFrameBusy.Add(false);
            }
        }
        else
        {
            for (int c = 0; c < calls; c++)
            {
                if (task == LlmTaskType.FreeChat)
                    chatInputText = QuickChatQuestions[c % QuickChatQuestions.Length];
                TriggerCurrentTaskNow(applyOrders: task == LlmTaskType.MultiSquadChoice, overrideTask: task, overrideIncludePlan: incPlan, overrideThinking: thinkOn);
                while (isRequestBusy)
                {
                    yield return null;
                    benchFrameDtsMs.Add(Time.unscaledDeltaTime * 1000.0);
                    benchFrameBusy.Add(true);
                }
                double settleUntil = sw.Elapsed.TotalSeconds + 0.5;
                while (sw.Elapsed.TotalSeconds < settleUntil)
                {
                    yield return null;
                    benchFrameDtsMs.Add(Time.unscaledDeltaTime * 1000.0);
                    benchFrameBusy.Add(false);
                }
            }
        }

        ComputeWindowStats(benchFrameDtsMs, benchFrameBusy, null, out double allFps, out double allLow1, out _, out double allP99, out double allMax, out _, out _, out _);
        ComputeWindowStats(benchFrameDtsMs, benchFrameBusy, false, out double idleFps, out _, out _, out _, out _, out _, out _, out int idleN);
        ComputeWindowStats(benchFrameDtsMs, benchFrameBusy, true, out double busyFps, out _, out _, out _, out double busyMax, out _, out _, out int busyN);
        double drop = (idleFps > 0.1 && busyN > 0) ? (idleFps - busyFps) / idleFps * 100.0 : 0.0;

        SummarizeResults(benchResults, out int live, out double coldMs, out double warmMs, out _, out double ttftMs, out _, out _, out double tps, out double cached, out double validRate, out double thinkChars);
        reportSb.AppendLine($"[{phaseName}] FPS={allFps:0.0}(1%low {allLow1:0.0}) | BusyFPS={busyFps:0.0}(Drop {drop:0.1}%) | p99={allP99:0.0}ms max={Math.Max(allMax, busyMax):0.0}ms | TTFT={ttftMs:0}ms Warm={warmMs:0}ms Cold={coldMs:0}ms | {tps:0.0}t/s | ThinkChars={thinkChars:0} | Cache={cached:0}t | Valid={validRate:0}% ({live}/{benchResults.Count})");
        if (benchResults.Count > 0)
            reportSb.AppendLine($"  样本: {benchResults[benchResults.Count - 1].DisplaySummary}");
    }

    IEnumerator RunSelfProbePhaseCoroutine(StringBuilder reportSb)
    {
        for (int s = 0; s < 3; s++)
        {
            TriggerSingleProbeNow(s, applyOrder: false);
            while (isRequestBusy) yield return null;
            if (lastResult != null)
                reportSb.AppendLine($"[Task1C_1Tok_S{s + 1}] 延迟={lastResult.WallLatencyMs:0}ms | {lastResult.DisplaySummary}");
        }
        TriggerPermutationTestNow(0);
        while (isRequestBusy) yield return null;
        if (lastPermResult != null)
            reportSb.AppendLine($"[Task1C_选项乱序偏置检] {lastPermResult.DetailSummary} ({lastPermResult.LatNormalMs:0}ms / {lastPermResult.LatPermutedMs:0}ms)");
    }

    // -------------------------------------------------------------------------
    // Automated CLI Benchmark Harness (--bench10b-llm)
    // -------------------------------------------------------------------------
    public void StartBenchFromArgs(string[] args)
    {
        StartCoroutine(RunBench10BCoroutine(args));
    }

    IEnumerator RunBench10BCoroutine(string[] args)
    {
        if (bootstrap == null) bootstrap = GetComponent<Stage9ARtsBootstrap>();
        string outDir = GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, "out_10b_v4"));
        string scene = GetArg(args, "--scene", "arena").ToLowerInvariant();
        string mode = GetArg(args, "--mode", "all").ToLowerInvariant();
        string llmUrl = GetArg(args, "--llm-url", "http://127.0.0.1:18080");
        string label = GetArg(args, "--label", GetArg(args, "--llm-label", "test"));
        int vsync = int.TryParse(GetArg(args, "--vsync", "0"), out int vs) ? Mathf.Clamp(vs, 0, 1) : 0;
        int timeoutMs = int.TryParse(GetArg(args, "--timeout-ms", "24000"), out int tm) ? tm : 24000;
        int requests = int.TryParse(GetArg(args, "--requests", "3"), out int rq) ? rq : 3;
        bool captureShots = HasFlag(args, "--capture-shots");
        string mdlArg = GetArg(args, "--llm-model", null);
        if (!string.IsNullOrEmpty(mdlArg)) ModelName = mdlArg;
        if (HasFlag(args, "--low-spec-news") || mode == "lowspec_news")
        {
            lowSpecNewsMode = true;
            headlineMaxTokens = 120;
        }
        string benchQuality = GetArg(args, "--quality", "").ToLowerInvariant();
        if (benchQuality == "low" || benchQuality == "high")
            ApplyQualityPreset(benchQuality);

        string rModeArg = GetArg(args, "--reasoning-mode", "dual").ToLowerInvariant();
        if (rModeArg == "fast" || rModeArg == "single_fast") reasoningMode = ReasoningLayerMode.SingleFast;
        else if (rModeArg == "deep" || rModeArg == "single_deep") reasoningMode = ReasoningLayerMode.SingleDeep;
        else reasoningMode = ReasoningLayerMode.DualHierarchical;

        string bModeArg = GetArg(args, "--blue-mode", "llm").ToLowerInvariant();
        blueMode = bModeArg == "rule" ? BlueControlMode.RuleAi : (bModeArg == "manual" ? BlueControlMode.Manual : BlueControlMode.Llm);
        string rSideArg = GetArg(args, "--red-mode", "rule").ToLowerInvariant();
        redMode = rSideArg == "llm" ? RedControlMode.Llm : RedControlMode.RuleAi;

        forcedDoctrine = TacticalGridMap.ParseDoctrineArg(GetArg(args, "--doctrine", "auto"));
        redForcedDoctrine = TacticalGridMap.ParseDoctrineArg(GetArg(args, "--red-doctrine", "auto"));

        string seedArg = GetArg(args, "--llm-seed", "");
        if (int.TryParse(seedArg, out int parsedSeed))
        {
            if (parsedSeed >= 0) { fixedSeedMode = true; fixedSeedValue = parsedSeed; }
            else { fixedSeedMode = false; }
        }
        redFixedSeedOverride = int.TryParse(GetArg(args, "--red-seed", "-1"), out int rSeed) ? rSeed : -1;

        float simSpeed = float.TryParse(GetArg(args, "--sim-speed", "4.0"), NumberStyles.Float, CultureInfo.InvariantCulture, out float spd)
            ? Mathf.Clamp(spd, 1f, 8f) : 4.0f;
        float maxSimSec = float.TryParse(GetArg(args, "--max-sim-sec", "175.0"), NumberStyles.Float, CultureInfo.InvariantCulture, out float mss)
            ? Mathf.Clamp(mss, 30f, 360f) : 175.0f;

        Directory.CreateDirectory(outDir);
        LlmBaseUrl = llmUrl;
        BackendLabel = label;
        timeoutMsPref = timeoutMs;
        llmEnabled = !string.IsNullOrEmpty(llmUrl) && !string.Equals(llmUrl, "none", StringComparison.OrdinalIgnoreCase);
        benchActive = true;

        if (scene == "arena")
        {
            if (mode == "match_eval")
                yield return RunArenaMatchEvalBench(outDir, label, vsync, timeoutMs, simSpeed, maxSimSec, captureShots);
            else
                yield return RunArenaSuiteBench(outDir, label, mode, vsync, timeoutMs, requests, captureShots);
        }
        else
        {
            yield return RunHeavy500Bench(outDir, label, mode, vsync, timeoutMs, requests, captureShots);
        }

        Application.Quit(0);
    }

    IEnumerator RunArenaMatchEvalBench(string outDir, string label, int vsync, int timeoutMs, float simSpeed, float maxSimSec, bool captureShots)
    {
        QualitySettings.vSyncCount = vsync;
        Application.targetFrameRate = -1;
        Application.runInBackground = true;
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return null;
        yield return null;

        IsArenaActive = true;
        ClearConversationState();
        SetupArenaWorld(seed: 0x10B2026u, startEngaged: false);
        currentTab = LlmTaskType.MultiSquadChoice;
        autoLoopEnabled = true;
        includePlanInChoice = true;
        forceOpeningSyncInBench = true;
        matchEvalAutoLoop = true;
        matchEvalSimSpeed = simSpeed;
        defaultExpandPrompt = false;
        defaultExpandThinking = false;
        expandStandbyPreview = false;

        var wallSw = Stopwatch.StartNew();
        StartBattle();

        double openWaitStart = wallSw.Elapsed.TotalSeconds;
        int openingSyncTick = -1;
        while (wallSw.Elapsed.TotalSeconds - openWaitStart < 70.0)
        {
            if (!openingLlmPrepPending && battleStarted)
            {
                openingSyncTick = bootstrap?.World != null ? bootstrap.World.CurrentTick : 0;
                break;
            }
            yield return null;
            if (openingLlmPrepPending || !battleStarted)
                StepArenaSimulation(Time.deltaTime);
        }
        if (openingSyncTick < 0)
            openingSyncTick = bootstrap?.World != null ? bootstrap.World.CurrentTick : -1;
        bool midShotsDone = false;

        while (wallSw.Elapsed.TotalSeconds < 340.0)
        {
            yield return null;
            StepArenaSimulation(Time.deltaTime);
            SimWorld w = bootstrap?.World;
            if (w == null) break;
            float simSec = w.CurrentTick / 20f;

            if (captureShots && !midShotsDone && simSec >= 45f && chatLog.Count >= 4)
            {
                midShotsDone = true;
                yield return CaptureShotCoroutine(Path.Combine(outDir, $"s10b_{label}_match_mid.png"));
                int pickIdx = chatLog.Count - 1;
                if (redMode == RedControlMode.Llm)
                {
                    for (int k = chatLog.Count - 1; k >= 0; k--)
                    {
                        if (!chatLog[k].IsBlueTeam) { pickIdx = k; break; }
                    }
                }
                bool prevEx = chatLog[pickIdx].ExpandPrompt;
                chatLog[pickIdx].ExpandPrompt = true;
                yield return null;
                yield return null;
                yield return CaptureShotCoroutine(Path.Combine(outDir, $"s10b_{label}_prompt_diff.png"));
                chatLog[pickIdx].ExpandPrompt = prevEx;
            }

            if (w.WinnerTeam != 0 || simSec >= maxSimSec)
                break;
        }

        llmQueue.Clear();
        double settleStart = wallSw.Elapsed.TotalSeconds;
        while (isRequestBusy && wallSw.Elapsed.TotalSeconds - settleStart < 20.0)
            yield return null;

        matchEvalAutoLoop = false;
        matchEvalSimSpeed = 1.0f;
        forceOpeningSyncInBench = false;

        if (!matchEndRecorded)
        {
            matchEndRecorded = true;
            SimWorld ew = bootstrap?.World;
            float endSec = ew != null ? ew.CurrentTick / 20f : 0f;
            string endWin = ew != null && ew.WinnerTeam == 1 ? "蓝军胜" : (ew != null && ew.WinnerTeam == 2 ? "红军胜" : "限时结算");
            AppendBattleChronicle($"[{endSec:0.0}s 终局] {endWin}! 票数 蓝{(ew != null ? ew.BlueTickets : 0)}:红{(ew != null ? ew.RedTickets : 0)}");
            SaveMatchDecisionLogToDisk(autoSaved: true);
        }
        else if (string.IsNullOrEmpty(lastSavedMatchLogPath))
        {
            SaveMatchDecisionLogToDisk(autoSaved: true);
        }

        // Run Tab 3 FreeChat recap grounded in the saved battle chronicle
        currentTab = LlmTaskType.FreeChat;
        chatInputText = "复盘总结本局经过与胜负原因";
        TriggerCurrentTaskNow(applyOrders: false, overrideTimeoutMs: timeoutMs, overrideTask: LlmTaskType.FreeChat, overrideThinking: false);
        double chatWaitStart = wallSw.Elapsed.TotalSeconds;
        while (isRequestBusy && wallSw.Elapsed.TotalSeconds - chatWaitStart < 25.0)
            yield return null;

        if (captureShots)
            yield return CaptureShotCoroutine(Path.Combine(outDir, $"s10b_{label}_match_recap.png"));

        SimWorld fw = bootstrap?.World;
        int bt = fw != null ? fw.BlueTickets : 0;
        int rt = fw != null ? fw.RedTickets : 0;
        byte winTeam = fw != null ? fw.WinnerTeam : (byte)0;
        if (winTeam == 0 && bt != rt) winTeam = (byte)(bt > rt ? 1 : 2);
        string winName = winTeam == 1 ? "Blue" : (winTeam == 2 ? "Red" : "Draw");

        int bOwned = 0, rOwned = 0;
        if (fw != null)
        {
            for (int o = 0; o < 3 && o < fw.OutpostCount; o++)
            {
                if (fw.Outposts[o].Contested != 0) continue;
                if (fw.Outposts[o].Owner == 1) bOwned++;
                else if (fw.Outposts[o].Owner == 2) rOwned++;
            }
        }

        int stratCalls = 0, tactCalls = 0, liveCalls = 0, fbCalls = 0, validCalls = 0;
        var blueDoctrines = new List<string>(8);
        var redDoctrines = new List<string>(8);
        for (int i = 0; i < benchResults.Count; i++)
        {
            var r = benchResults[i];
            if (r.TaskType == LlmTaskType.StrategicPlan)
            {
                stratCalls++;
                if (!string.IsNullOrEmpty(r.SelectedDoctrine))
                {
                    var dst = r.IsBlueTeam ? blueDoctrines : redDoctrines;
                    if (!dst.Contains(r.SelectedDoctrine)) dst.Add(r.SelectedDoctrine);
                }
            }
            else if (r.TaskType == LlmTaskType.MultiSquadChoice)
            {
                tactCalls++;
            }
            if (r.Source == "LIVE_LLM") liveCalls++; else fbCalls++;
            if (r.FormatValid) validCalls++;
        }

        var js = new StringBuilder(2048);
        js.Append("{\n");
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"label\": \"{0}\",\n", label);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"reasoning_mode\": \"{0}\",\n", reasoningMode.ToString());
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"blue_mode\": \"{0}\",\n", blueMode.ToString());
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"red_mode\": \"{0}\",\n", redMode.ToString());
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"blue_forced_doctrine\": \"{0}\",\n", TacticalGridMap.GetDoctrineName(forcedDoctrine));
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"red_forced_doctrine\": \"{0}\",\n", TacticalGridMap.GetDoctrineName(redForcedDoctrine));
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"llm_seed\": {0},\n", fixedSeedMode ? fixedSeedValue : -1);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"opening_sync_tick\": {0},\n", openingSyncTick);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"winner_team\": {0},\n", winTeam);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"winner_name\": \"{0}\",\n", winName);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"final_sim_sec\": {0:0.0},\n", fw != null ? fw.CurrentTick / 20.0 : 0.0);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"wall_sec\": {0:0.0},\n", wallSw.Elapsed.TotalSeconds);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"blue_tickets\": {0},\n", bt);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"red_tickets\": {0},\n", rt);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"blue_owned\": {0},\n", bOwned);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"red_owned\": {0},\n", rOwned);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"blue_s1_alive\": {0},\n", fw != null ? CountSquadAlive(fw, blueSquadIds[0]) : 0);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"blue_s2_alive\": {0},\n", fw != null ? CountSquadAlive(fw, blueSquadIds[1]) : 0);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"blue_s3_alive\": {0},\n", fw != null ? CountSquadAlive(fw, blueSquadIds[2]) : 0);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"red_r1_alive\": {0},\n", fw != null ? CountSquadAlive(fw, redSquadIds[0]) : 0);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"red_r2_alive\": {0},\n", fw != null ? CountSquadAlive(fw, redSquadIds[1]) : 0);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"red_r3_alive\": {0},\n", fw != null ? CountSquadAlive(fw, redSquadIds[2]) : 0);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"strategic_calls\": {0},\n", stratCalls);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"tactical_calls\": {0},\n", tactCalls);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"live_calls\": {0},\n", liveCalls);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"fallback_calls\": {0},\n", fbCalls);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"valid_calls\": {0},\n", validCalls);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"blue_order_flips\": {0},\n", debugBlueOrderFlips);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"red_order_flips\": {0},\n", debugRedOrderFlips);
        js.AppendFormat(CultureInfo.InvariantCulture, "  \"via_backtracks_blocked\": {0},\n", debugBlueViaBacktracksBlocked + debugRedViaBacktracksBlocked);
        js.Append("  \"blue_doctrines\": [");
        for (int i = 0; i < blueDoctrines.Count; i++)
        {
            if (i > 0) js.Append(", ");
            js.Append('"'); LlamaServerHttpProvider.AppendJsonEscaped(js, blueDoctrines[i]); js.Append('"');
        }
        js.Append("],\n  \"red_doctrines\": [");
        for (int i = 0; i < redDoctrines.Count; i++)
        {
            if (i > 0) js.Append(", ");
            js.Append('"'); LlamaServerHttpProvider.AppendJsonEscaped(js, redDoctrines[i]); js.Append('"');
        }
        js.Append("],\n  \"match_log_path\": \"");
        LlamaServerHttpProvider.AppendJsonEscaped(js, lastSavedMatchLogPath ?? "");
        js.Append("\",\n  \"recap_source\": \"");
        LlamaServerHttpProvider.AppendJsonEscaped(js, lastChatResult != null ? lastChatResult.Source : "NONE");
        js.Append("\",\n  \"recap_answer\": \"");
        LlamaServerHttpProvider.AppendJsonEscaped(js, lastChatResult != null ? lastChatResult.DisplaySummary : "");
        js.Append("\"\n}\n");

        File.WriteAllText(Path.Combine(outDir, $"bench10b_{label}_match_eval.json"), js.ToString(), new UTF8Encoding(false));
        Debug.Log($"[Stage10B MATCH] {label}: Winner={winName} ({bt}:{rt}) @ {(fw != null ? fw.CurrentTick / 20.0 : 0.0):0.0}s | openTick={openingSyncTick} | S={CountSquadAlive(fw, blueSquadIds[0])}/{CountSquadAlive(fw, blueSquadIds[1])}/{CountSquadAlive(fw, blueSquadIds[2])} R={CountSquadAlive(fw, redSquadIds[0])}/{CountSquadAlive(fw, redSquadIds[1])}/{CountSquadAlive(fw, redSquadIds[2])} | bFlips={debugBlueOrderFlips} rFlips={debugRedOrderFlips} live={liveCalls}/{benchResults.Count}");
    }

    IEnumerator RunArenaSuiteBench(string outDir, string label, string mode, int vsync, int timeoutMs, int requests, bool captureShots)
    {
        redMode = RedControlMode.RuleAi;
        QualitySettings.vSyncCount = vsync;
        Application.targetFrameRate = -1;
        Application.runInBackground = true;
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return null;
        yield return null;

        IsArenaActive = true;
        ClearConversationState();
        SetupArenaWorld(seed: 0x10B2026u, startEngaged: false);
        TacticalSnapshot initSnap = BuildTacticalSnapshot();
        currentInspectPrompt = PromptBuilder.BuildTask1ChoicePrompt(in initSnap, includePlan: true);
        yield return new WaitForSecondsRealtime(1.0f);

        if (captureShots)
            yield return CaptureShotCoroutine(Path.Combine(outDir, $"s10b_{label}_standby.png"));

        if (mode == "lowspec_news")
        {
            lowSpecNewsMode = true;
            headlineMaxTokens = 120;
            blueMode = BlueControlMode.RuleAi;
            redMode = RedControlMode.RuleAi;
            battleStarted = true;
            yield return RunArenaPhaseBench(outDir, $"{label}_baseline", LlmTaskType.MultiSquadChoice, false, false, vsync, isBaseline: true, requests: 0, captureShotPath: null);
            ClearConversationState();
            SetupArenaWorld(seed: 0x10B2026u, startEngaged: true);
            blueMode = BlueControlMode.RuleAi;
            redMode = RedControlMode.RuleAi;
            battleStarted = true;

            headlineStyle = NewsHeadlineStyle.BreakingNews;
            yield return RunArenaPhaseBench(outDir, $"{label}_breaking", LlmTaskType.NewsHeadlines, false, false, vsync, isBaseline: false, requests: requests,
                captureShotPath: captureShots ? Path.Combine(outDir, $"s10b_{label}_breaking.png") : null);

            headlineStyle = NewsHeadlineStyle.Tabloid;
            yield return RunArenaPhaseBench(outDir, $"{label}_tabloid", LlmTaskType.NewsHeadlines, false, false, vsync, isBaseline: false, requests: requests,
                captureShotPath: null);

            headlineStyle = NewsHeadlineStyle.SoldierTweets;
            yield return RunArenaPhaseBench(outDir, $"{label}_tweets", LlmTaskType.NewsHeadlines, false, false, vsync, isBaseline: false, requests: requests,
                captureShotPath: captureShots ? Path.Combine(outDir, $"s10b_{label}_tweets.png") : null);
            yield break;
        }

        if (mode == "all" || mode == "baseline")
        {
            blueMode = BlueControlMode.RuleAi;
            battleStarted = true;
            yield return RunArenaPhaseBench(outDir, $"{label}_baseline", LlmTaskType.MultiSquadChoice, false, false, vsync, isBaseline: true, requests: 0, captureShotPath: null);
            ClearConversationState();
            SetupArenaWorld(seed: 0x10B2026u, startEngaged: true);
        }

        blueMode = BlueControlMode.Llm;
        battleStarted = true;
        reasoningMode = ReasoningLayerMode.DualHierarchical;

        if (mode == "all" || mode == "strategy_think")
            yield return RunArenaPhaseBench(outDir, $"{label}_strategy_think", LlmTaskType.StrategicPlan, false, true, vsync, isBaseline: false, requests: Math.Min(2, requests), captureShotPath: null);

        if (mode == "all" || mode == "choice_plan" || mode == "choice")
            yield return RunArenaPhaseBench(outDir, $"{label}_choice_plan", LlmTaskType.MultiSquadChoice, true, false, vsync, isBaseline: false, requests: requests,
                captureShotPath: captureShots ? Path.Combine(outDir, $"s10b_{label}_tab1.png") : null);

        if (mode == "all" || mode == "choice_deep")
        {
            reasoningMode = ReasoningLayerMode.SingleDeep;
            yield return RunArenaPhaseBench(outDir, $"{label}_choice_deep", LlmTaskType.MultiSquadChoice, true, true, vsync, isBaseline: false, requests: Math.Min(2, requests), captureShotPath: null);
            reasoningMode = ReasoningLayerMode.DualHierarchical;
        }

        if (mode == "all" || mode == "choice_pure")
            yield return RunArenaPhaseBench(outDir, $"{label}_choice_pure", LlmTaskType.MultiSquadChoice, false, false, vsync, isBaseline: false, requests: requests, captureShotPath: null);

        if (mode == "all" || mode == "probe")
            yield return RunArenaProbeBench(outDir, $"{label}_probe");

        if (mode == "all" || mode == "tweets" || mode == "headlines")
        {
            headlineStyle = NewsHeadlineStyle.SoldierTweets;
            yield return RunArenaPhaseBench(outDir, $"{label}_tweets", LlmTaskType.NewsHeadlines, false, false, vsync, isBaseline: false, requests: requests,
                captureShotPath: captureShots ? Path.Combine(outDir, $"s10b_{label}_tab2.png") : null);
        }

        if (mode == "all" || mode == "chat")
            yield return RunArenaPhaseBench(outDir, $"{label}_chat", LlmTaskType.FreeChat, false, false, vsync, isBaseline: false, requests: requests,
                captureShotPath: captureShots ? Path.Combine(outDir, $"s10b_{label}_tab3.png") : null);

        if (mode == "fallback_timeout" || mode == "fallback_off")
        {
            yield return RunArenaPhaseBench(outDir, label, LlmTaskType.MultiSquadChoice, true, false, vsync, isBaseline: false, requests: requests,
                captureShotPath: captureShots ? Path.Combine(outDir, $"s10b_{label}.png") : null);
        }
    }

    IEnumerator RunArenaPhaseBench(string outDir, string phaseLabel, LlmTaskType task, bool includePlan, bool enableThink, int vsync, bool isBaseline, int requests, string captureShotPath)
    {
        if (task != LlmTaskType.StrategicPlan)
            currentTab = task;
        else
            currentTab = LlmTaskType.MultiSquadChoice;

        includePlanInChoice = includePlan;
        benchFrameDtsMs.Clear();
        benchFrameBusy.Clear();
        benchResults.Clear();
        benchMaxMainThreadMs = 0.0;

        var sw = Stopwatch.StartNew();
        var frameSw = Stopwatch.StartNew();
        int issued = 0;
        double nextIssueSec = 1.0;
        bool shotDone = string.IsNullOrEmpty(captureShotPath);

        while (true)
        {
            yield return null;
            frameSw.Stop();
            double dtMs = frameSw.Elapsed.TotalMilliseconds;
            frameSw.Restart();

            StepArenaSimulation(Time.deltaTime);
            benchFrameDtsMs.Add(dtMs);
            benchFrameBusy.Add(isRequestBusy);

            if (!isBaseline && issued < requests && !isRequestBusy && sw.Elapsed.TotalSeconds >= nextIssueSec)
            {
                if (task == LlmTaskType.FreeChat)
                    chatInputText = QuickChatQuestions[issued % QuickChatQuestions.Length];
                TriggerCurrentTaskNow(applyOrders: task == LlmTaskType.MultiSquadChoice, overrideTask: task, overrideIncludePlan: includePlan, overrideThinking: enableThink);
                issued++;
                nextIssueSec = sw.Elapsed.TotalSeconds + 2.4;
            }

            if (benchFrameDtsMs.Count > 20 && benchFrameDtsMs.Count % 20 == 0)
            {
                double sum = 0.0;
                int st = Math.Max(0, benchFrameDtsMs.Count - 40);
                for (int i = st; i < benchFrameDtsMs.Count; i++) sum += benchFrameDtsMs[i];
                benchLastFps = (float)((benchFrameDtsMs.Count - st) / (sum / 1000.0));
            }

            bool ready = (isBaseline && sw.Elapsed.TotalSeconds >= 10.0)
                      || (!isBaseline && issued >= requests && !isRequestBusy && sw.Elapsed.TotalSeconds >= nextIssueSec - 0.8)
                      || sw.Elapsed.TotalSeconds >= 75.0;
            if (ready)
            {
                if (!shotDone)
                {
                    shotDone = true;
                    if (task == LlmTaskType.MultiSquadChoice)
                    {
                        float endT = Time.realtimeSinceStartup + 2.0f;
                        while (Time.realtimeSinceStartup < endT)
                        {
                            yield return null;
                            StepArenaSimulation(Time.deltaTime);
                        }
                    }
                    yield return CaptureShotCoroutine(captureShotPath);
                }
                break;
            }
        }

        WriteBenchJsonAndCsv(outDir, phaseLabel, "arena", task.ToString() + (enableThink ? "_think" : "") + (includePlan ? "_plan" : ""), isBaseline, vsync, bootstrap?.World);
    }

    IEnumerator RunArenaProbeBench(string outDir, string probeLabel)
    {
        currentTab = LlmTaskType.MultiSquadChoice;
        var probes = new List<LlmCallResult>(3);
        for (int s = 0; s < 3; s++)
        {
            TriggerSingleProbeNow(s, applyOrder: false);
            var waitSw = Stopwatch.StartNew();
            while (isRequestBusy && waitSw.Elapsed.TotalSeconds < 20.0)
            {
                yield return null;
                StepArenaSimulation(Time.deltaTime);
            }
            if (lastResult != null) probes.Add(lastResult);
        }

        TriggerPermutationTestNow(0);
        var pSw = Stopwatch.StartNew();
        while (isRequestBusy && pSw.Elapsed.TotalSeconds < 25.0)
        {
            yield return null;
            StepArenaSimulation(Time.deltaTime);
        }

        var sb = new StringBuilder(1024);
        sb.Append("{\n");
        sb.AppendFormat(CultureInfo.InvariantCulture, "  \"label\": \"{0}\",\n", probeLabel);
        sb.Append("  \"probes\": [\n");
        for (int i = 0; i < probes.Count; i++)
        {
            var r = probes[i];
            sb.AppendFormat(CultureInfo.InvariantCulture, "    {{\"squad\": \"{0}\", \"choice\": \"{1}\", \"source\": \"{2}\", \"wall_ms\": {3:0.00}, \"prompt_ms\": {4:0.00}, \"cached\": {5}, \"summary\": \"",
                r.ProbeSquad, r.ProbeChoice, r.Source, r.WallLatencyMs, r.PromptMs, r.CachedTokens);
            LlamaServerHttpProvider.AppendJsonEscaped(sb, r.DisplaySummary);
            sb.Append("\"}");
            if (i + 1 < probes.Count) sb.Append(',');
            sb.Append('\n');
        }
        sb.Append("  ],\n");
        sb.AppendFormat(CultureInfo.InvariantCulture, "  \"perm_consistent\": {0},\n", (lastPermResult != null && lastPermResult.Consistent) ? "true" : "false");
        sb.Append("  \"perm_detail\": \"");
        LlamaServerHttpProvider.AppendJsonEscaped(sb, lastPermResult?.DetailSummary ?? "");
        sb.Append("\"\n}\n");
        File.WriteAllText(Path.Combine(outDir, $"bench10b_{probeLabel}.json"), sb.ToString(), new UTF8Encoding(false));
    }

    IEnumerator RunHeavy500Bench(string outDir, string label, string mode, int vsync, int timeoutMs, int targetRequests, bool captureShots)
    {
        var bench9b = GetComponent<Stage9BBenchmark>() ?? gameObject.AddComponent<Stage9BBenchmark>();
        bench9b.bootstrap = bootstrap;

        LlmTaskType task = (mode == "headlines" || mode == "tweets") ? LlmTaskType.NewsHeadlines : (mode == "chat" ? LlmTaskType.FreeChat : LlmTaskType.MultiSquadChoice);
        bool incPlan = mode == "choice_plan" || mode == "choice_deep";
        bool enableThink = mode == "choice_deep";
        bool isBaseline = targetRequests <= 0 || mode == "baseline";
        currentTab = task;
        includePlanInChoice = incPlan;
        headlineStyle = NewsHeadlineStyle.SoldierTweets;

        benchFrameDtsMs.Clear();
        benchFrameBusy.Clear();
        benchResults.Clear();
        benchMaxMainThreadMs = 0.0;

        bool started = false, finished = false, pauseRec = false;
        int issued = 0;
        double nextIssueSec = 1.5;
        var totalSw = new Stopwatch();

        bench9b.ExternalManagedExit = true;
        bench9b.ExternalVSyncOverride = vsync;
        bench9b.ExternalOnStart = w =>
        {
            externalWorldOverride = w;
            started = true;
            totalSw.Restart();
        };
        bench9b.ExternalShouldContinue = () => !finished;
        bench9b.ExternalOnFrame = (w, wallDtSec) =>
        {
            if (!started || finished) return;
            double dtMs = wallDtSec * 1000.0;
            if (!pauseRec)
            {
                benchFrameDtsMs.Add(dtMs);
                benchFrameBusy.Add(isRequestBusy);
            }

            if (!isBaseline && issued < targetRequests && !isRequestBusy && totalSw.Elapsed.TotalSeconds >= nextIssueSec)
            {
                if (task == LlmTaskType.FreeChat) chatInputText = QuickChatQuestions[issued % QuickChatQuestions.Length];
                TriggerCurrentTaskNow(applyOrders: false, overrideTimeoutMs: timeoutMs, overrideTask: task, overrideIncludePlan: incPlan, overrideThinking: enableThink);
                issued++;
                nextIssueSec = totalSw.Elapsed.TotalSeconds + 2.6;
            }

            bool ready = (isBaseline && totalSw.Elapsed.TotalSeconds >= 16.0)
                      || (!isBaseline && issued >= targetRequests && !isRequestBusy && totalSw.Elapsed.TotalSeconds >= nextIssueSec - 0.6)
                      || totalSw.Elapsed.TotalSeconds >= 85.0;

            if (benchFrameDtsMs.Count > 25 && benchFrameDtsMs.Count % 20 == 0)
            {
                double sum = 0.0;
                int st = Math.Max(0, benchFrameDtsMs.Count - 40);
                for (int i = st; i < benchFrameDtsMs.Count; i++) sum += benchFrameDtsMs[i];
                benchLastFps = (float)((benchFrameDtsMs.Count - st) / (sum / 1000.0));
            }

            if (captureShots && ready && !benchScreenshotCaptured && !benchScreenshotRequested)
            {
                pauseRec = true;
                benchScreenshotRequested = true;
                StartCoroutine(CaptureShotAndMarkCoroutine(Path.Combine(outDir, $"s10b_{label}.png")));
            }
            if (ready && (!captureShots || benchScreenshotCaptured))
                finished = true;
        };

        string[] bArgs =
        {
            "--bench9b", "--out", outDir, "--tag", $"raw9b_{label}", "--scene", "city",
            "--weather", "night", "--quality", "high", "--tanks", "500", "--seconds", "2",
            "--vsync", vsync.ToString(CultureInfo.InvariantCulture)
        };
        bench9b.StartFromArgs(bArgs);
        while (!finished) yield return null;

        WriteBenchJsonAndCsv(outDir, label, "heavy500", mode, isBaseline, vsync, externalWorldOverride);
        externalWorldOverride = null;
        bench9b.ExternalOnStart = null;
        bench9b.ExternalOnFrame = null;
        bench9b.ExternalShouldContinue = null;
    }

    IEnumerator CaptureShotCoroutine(string path)
    {
        yield return new WaitForEndOfFrame();
        var tex = ScreenCapture.CaptureScreenshotAsTexture();
        if (tex != null)
        {
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Destroy(tex);
        }
    }

    IEnumerator CaptureShotAndMarkCoroutine(string path)
    {
        yield return CaptureShotCoroutine(path);
        benchScreenshotCaptured = true;
    }

    void WriteBenchJsonAndCsv(string outDir, string label, string scene, string taskMode, bool isBaseline, int vsync, SimWorld w)
    {
        var csv = new StringBuilder(benchFrameDtsMs.Count * 20);
        csv.Append("frame_idx,dt_ms,llm_busy\n");
        for (int i = 0; i < benchFrameDtsMs.Count; i++)
            csv.AppendFormat(CultureInfo.InvariantCulture, "{0},{1:0.000},{2}\n", i, benchFrameDtsMs[i], benchFrameBusy[i] ? 1 : 0);
        File.WriteAllText(Path.Combine(outDir, $"frame_trace_{label}.csv"), csv.ToString(), new UTF8Encoding(false));

        ComputeWindowStats(benchFrameDtsMs, benchFrameBusy, null, out double allFps, out double allLow1, out double allP95, out double allP99, out double allMax, out int h33, out int h50, out int allN);
        ComputeWindowStats(benchFrameDtsMs, benchFrameBusy, false, out double idleFps, out double idleLow1, out _, out _, out _, out _, out _, out int idleN);
        ComputeWindowStats(benchFrameDtsMs, benchFrameBusy, true, out double busyFps, out double busyLow1, out _, out double busyP99, out double busyMax, out _, out _, out int busyN);
        double dropPct = (!isBaseline && idleFps > 0.1 && busyN > 0) ? (idleFps - busyFps) / idleFps * 100.0 : 0.0;

        SummarizeResults(benchResults, out int liveCnt, out double coldMs, out double warmMs, out double warmP95, out double avgTtft, out double avgPromptMs, out double avgPredMs, out double avgTps, out double avgCache, out double validRate, out double thinkCharsAvg);
        string sampleOut = benchResults.Count > 0 ? benchResults[benchResults.Count - 1].DisplaySummary : "";
        string sampleThink = benchResults.Count > 0 ? (benchResults[benchResults.Count - 1].ThinkingText ?? "") : "";
        string lastRaw = benchResults.Count > 0 ? (benchResults[benchResults.Count - 1].RawOutput ?? "") : "";
        string lastSrc = benchResults.Count > 0 ? benchResults[benchResults.Count - 1].Source : "BASELINE";

        var jsb = new StringBuilder(1600);
        jsb.Append("{\n");
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"label\": \"{0}\",\n", label);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"scene\": \"{0}\",\n", scene);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"task_mode\": \"{0}\",\n", taskMode);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"vsync\": {0},\n", vsync);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"overall_frames\": {0},\n", allN);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"overall_avg_fps\": {0:0.00},\n", allFps);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"overall_low1_fps\": {0:0.00},\n", allLow1);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"overall_p95_ms\": {0:0.00},\n", allP95);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"overall_p99_ms\": {0:0.00},\n", allP99);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"overall_max_ms\": {0:0.00},\n", allMax);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"overall_hitch_33ms\": {0},\n", h33);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"overall_hitch_50ms\": {0},\n", h50);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"idle_avg_fps\": {0:0.00},\n", idleFps);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"idle_low1_fps\": {0:0.00},\n", idleLow1);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"busy_frames\": {0},\n", busyN);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"busy_avg_fps\": {0:0.00},\n", busyFps);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"busy_low1_fps\": {0:0.00},\n", busyLow1);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"busy_p99_ms\": {0:0.00},\n", busyP99);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"busy_max_ms\": {0:0.00},\n", busyMax);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"fps_drop_pct\": {0:0.00},\n", dropPct);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"requests_total\": {0},\n", benchResults.Count);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"live_llm_count\": {0},\n", liveCnt);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"format_valid_pct\": {0:0.0},\n", validRate);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"cold_latency_ms\": {0:0.00},\n", coldMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"warm_avg_latency_ms\": {0:0.00},\n", warmMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"warm_p95_latency_ms\": {0:0.00},\n", warmP95);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"avg_ttft_ms\": {0:0.00},\n", avgTtft);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"avg_prompt_ms\": {0:0.00},\n", avgPromptMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"avg_predict_ms\": {0:0.00},\n", avgPredMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"avg_tok_per_sec\": {0:0.00},\n", avgTps);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"warm_cached_tokens_avg\": {0:0.0},\n", avgCache);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"thinking_chars_avg\": {0:0.0},\n", thinkCharsAvg);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"max_main_thread_cost_ms\": {0:0.000},\n", benchMaxMainThreadMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"blue_tickets\": {0},\n", w != null ? w.BlueTickets : 0);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"red_tickets\": {0},\n", w != null ? w.RedTickets : 0);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"blue_resupply_ticks\": {0},\n", blueResupplyTicksCount);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"red_resupply_ticks\": {0},\n", redResupplyTicksCount);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"final_sim_tick\": {0},\n", w != null ? w.CurrentTick : 0);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"final_sim_hash\": \"{0:X16}\",\n", w != null ? w.LastStateHash : 0UL);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"last_source\": \"{0}\",\n", lastSrc);
        jsb.Append("  \"sample_output\": \"");
        LlamaServerHttpProvider.AppendJsonEscaped(jsb, sampleOut);
        jsb.Append("\",\n  \"last_raw_output\": \"");
        LlamaServerHttpProvider.AppendJsonEscaped(jsb, TruncateStr(lastRaw, 220));
        jsb.Append("\",\n  \"sample_thinking\": \"");
        LlamaServerHttpProvider.AppendJsonEscaped(jsb, TruncateStr(sampleThink, 240));
        jsb.Append("\"\n}\n");

        File.WriteAllText(Path.Combine(outDir, $"bench10b_{label}.json"), jsb.ToString(), new UTF8Encoding(false));
        Debug.Log($"[Stage10B] {label}: FPS={allFps:0.0} (idle={idleFps:0.0} busy={busyFps:0.0} drop={dropPct:0.1}%) ttft={avgTtft:0}ms warm={warmMs:0}ms thinkChars={thinkCharsAvg:0} live={liveCnt}/{benchResults.Count} valid={validRate:0}%");
    }

    static void SummarizeResults(
        List<LlmCallResult> list,
        out int liveCount,
        out double coldMs,
        out double warmAvgMs,
        out double warmP95Ms,
        out double avgTtftMs,
        out double avgPromptMs,
        out double avgPredictMs,
        out double avgTps,
        out double avgCached,
        out double validRatePct,
        out double thinkCharsAvg)
    {
        liveCount = 0; coldMs = 0.0; warmAvgMs = 0.0; warmP95Ms = 0.0; avgTtftMs = 0.0;
        avgPromptMs = 0.0; avgPredictMs = 0.0; avgTps = 0.0; avgCached = 0.0; validRatePct = 0.0; thinkCharsAvg = 0.0;
        if (list == null || list.Count == 0) return;

        coldMs = list[0].WallLatencyMs;
        int validCnt = 0;
        var warmLats = new List<double>();
        double wSum = 0, ttftSum = 0, pSum = 0, prSum = 0, tpsSum = 0, cSum = 0, thinkSum = 0;
        for (int i = 0; i < list.Count; i++)
        {
            var r = list[i];
            if (r.Source == "LIVE_LLM") liveCount++;
            if (r.FormatValid) validCnt++;
            thinkSum += (r.ThinkingText ?? "").Length;
            if (i > 0 || list.Count == 1)
            {
                warmLats.Add(r.WallLatencyMs);
                wSum += r.WallLatencyMs;
                ttftSum += r.TtftMs;
                pSum += r.PromptMs;
                prSum += r.PredictMs;
                tpsSum += r.TokensPerSec;
                cSum += r.CachedTokens;
            }
        }
        int wn = Math.Max(1, warmLats.Count);
        warmLats.Sort();
        warmAvgMs = wSum / wn;
        warmP95Ms = warmLats[Math.Min(warmLats.Count - 1, (int)(warmLats.Count * 0.95))];
        avgTtftMs = ttftSum / wn;
        avgPromptMs = pSum / wn;
        avgPredictMs = prSum / wn;
        avgTps = tpsSum / wn;
        avgCached = cSum / wn;
        validRatePct = validCnt * 100.0 / list.Count;
        thinkCharsAvg = thinkSum / list.Count;
    }

    static void ComputeWindowStats(
        List<double> dtsMs,
        List<bool> busyFlags,
        bool? filterBusy,
        out double avgFps,
        out double low1Fps,
        out double p95Ms,
        out double p99Ms,
        out double maxMs,
        out int hitch33,
        out int hitch50,
        out int count)
    {
        var list = new List<double>(dtsMs.Count);
        double sum = 0.0;
        hitch33 = 0;
        hitch50 = 0;
        for (int i = 0; i < dtsMs.Count; i++)
        {
            if (filterBusy.HasValue && busyFlags[i] != filterBusy.Value) continue;
            double v = dtsMs[i];
            if (v <= 0.001) continue;
            list.Add(v);
            sum += v;
            if (v > 33.333) hitch33++;
            if (v > 50.0) hitch50++;
        }
        count = list.Count;
        if (count == 0 || sum <= 0.0)
        {
            avgFps = low1Fps = p95Ms = p99Ms = maxMs = 0.0;
            return;
        }
        avgFps = count / (sum / 1000.0);
        list.Sort();
        p95Ms = list[Math.Min(count - 1, (int)(count * 0.95))];
        p99Ms = list[Math.Min(count - 1, (int)(count * 0.99))];
        maxMs = list[count - 1];

        int top1Count = Math.Max(1, count / 100);
        double slowSum = 0.0;
        for (int i = count - top1Count; i < count; i++) slowSum += list[i];
        low1Fps = (slowSum > 0.0) ? (top1Count / (slowSum / 1000.0)) : 0.0;
    }

    static bool HasFlag(string[] args, string flag)
    {
        for (int i = 0; i < args.Length; i++)
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    static string GetArg(string[] args, string flag, string def)
    {
        for (int i = 0; i + 1 < args.Length; i++)
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return def;
    }
}
