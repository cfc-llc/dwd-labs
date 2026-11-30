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

    public bool IsArenaActive { get; private set; }
    public bool IsActive => IsArenaActive || benchActive;
    public bool IsTextInputFocused { get; private set; }

    public string LlmBaseUrl { get; private set; } = "http://127.0.0.1:18080";
    public string ModelName { get; private set; } = "gemma-4-e2b";
    public string BackendLabel { get; private set; } = "llama-vulkan";

    const float FixedSimDt = 0.05f;
    const uint ArenaCitySeed = 104731u;
    const int ArenaCityBuildings = 38;
    const float RightPanelW = 456f;
    const float LeftPanelW = 420f;

    // Arena world & symmetric squad tracking
    readonly List<int>[] blueSquadIds = { new List<int>(8), new List<int>(12), new List<int>(10) };
    readonly List<int>[] redSquadIds = { new List<int>(8), new List<int>(12), new List<int>(10) };
    readonly string[] blueSquadOrders = { "IDLE", "IDLE", "IDLE" };
    readonly string[] redSquadOrders = { "IDLE", "IDLE", "IDLE" };

    FixVec2 blueDepotPos;
    FixVec2 redDepotPos;
    int blueDepotAmmo = 400;
    int blueDepotFuelMilli = 600000;
    int redDepotAmmo = 400;
    int redDepotFuelMilli = 600000;
    int blueResupplyTicksCount;
    int redResupplyTicksCount;
    int blueAmmoRestoredTotal;
    int redAmmoRestoredTotal;
    int blueHpRestoredTotal;
    int redHpRestoredTotal;

    bool battleStarted;
    bool isPaused;
    float simAccum;
    readonly Stopwatch simSw = new Stopwatch();
    double redAiNextSimSec = 0.5;
    double blueRuleNextSimSec = 0.5;
    int lastOutpostSteppedTick = -1;
    uint lastMatchSeed = 0x10B2026u;

    // 3D visuals for Outposts & Symmetric Depots
    GameObject arenaMarkersRoot;
    readonly List<MeshRenderer> outpostFlagRenderers = new List<MeshRenderer>(3);
    readonly List<LineRenderer> outpostRingRenderers = new List<LineRenderer>(3);

    // Interactive Task 1/2/3 UI state
    LlmTaskType currentTab = LlmTaskType.MultiSquadChoice;
    BlueControlMode blueMode = BlueControlMode.Llm;
    bool llmEnabled = true;
    bool includePlanInChoice = true;
    bool autoExecuteChoiceOrders = true;
    bool autoLoopEnabled;
    float autoLoopIntervalSec = 8.0f;
    float nextAutoTriggerAt;
    NewsHeadlineStyle headlineStyle = NewsHeadlineStyle.BreakingNews;
    int headlineMaxTokens = 110;
    int timeoutMsPref = 18000;
    bool showInspector = true;
    bool showSystemInInspector = true;
    bool showPerUnitNumbers = true;
    int selectedProbeSquadIdx = 0;
    float userScaleMul = 1.0f;
    string chatInputText = "当前哪边占优？三支小队下一步怎么配合作战？";

    // In-flight & cached LLM results
    Task<LlmCallResult> inFlightTask;
    Task<PermutationTestResult> inFlightPermTask;
    CancellationTokenSource inFlightCts;
    bool isRequestBusy;
    bool pendingApplyOrders;
    double pendingDispatchMs;
    readonly Stopwatch reqWallSw = new Stopwatch();
    readonly object streamLock = new object();
    string liveStreamingText = "";
    double liveStreamingTtftMs = -1.0;

    LlmCallResult lastResult;
    LlmCallResult lastChoiceResult;
    LlmCallResult lastHeadlineResult;
    LlmCallResult lastChatResult;
    PermutationTestResult lastPermResult;
    PromptPayload currentInspectPrompt;
    int totalLlmCalls;
    int validFormatCalls;

    Vector2 promptScrollPos;
    Vector2 outputScrollPos;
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
    GUIStyle microTextStyle;
    GUIStyle textFieldStyle;

    // Benchmark harness state
    bool benchActive;
    SimWorld externalWorldOverride;
    string externalSectorNameOverride;
    bool benchScreenshotRequested;
    bool benchScreenshotCaptured;
    string benchScreenshotPath;
    readonly List<double> benchFrameDtsMs = new List<double>(8192);
    readonly List<bool> benchFrameBusy = new List<bool>(8192);
    readonly List<LlmCallResult> benchResults = new List<LlmCallResult>(32);
    double benchMaxMainThreadMs;
    float benchLastFps;

    static readonly string[] QuickChatQuestions =
    {
        "谁占优？下一步怎么破局？",
        "哪支小队现在最该撤回补给？",
        "红军目前阵型弱点在哪里？",
        "简评下刚下的指令是否合理？"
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
        float minReqLogicalW = showInspector ? 1210f : 780f;
        float maxWFit = Screen.width / minReqLogicalW;
        float maxHFit = Screen.height / 610f;
        float maxFit = Mathf.Max(0.70f, Mathf.Min(maxWFit, maxHFit));

        if (bootstrap != null && bootstrap.IsAutomatedMode)
            return Mathf.Clamp(1.12f, 0.75f, maxFit);

        float resScale = Mathf.Max(Screen.height / 820f, Screen.width / 1500f);
        float winScale = ReadWindowsUiScaleMultiplier() * 0.92f;
        float desired = Mathf.Max(resScale, winScale) * userScaleMul;
        return Mathf.Clamp(desired, 0.78f, Mathf.Max(0.78f, maxFit));
    }

    Rect GetRightPanelRect(float scale)
    {
        float logicalW = Screen.width / Mathf.Max(0.5f, scale);
        float logicalH = Screen.height / Mathf.Max(0.5f, scale);
        float h = (bootstrap != null && bootstrap.IsAutomatedMode)
            ? 440f
            : Mathf.Clamp(logicalH - 22f, 520f, 700f);
        return new Rect(Mathf.Max(10f, logicalW - RightPanelW - 10f), 10f, RightPanelW, h);
    }

    Rect GetLeftInspectorRect(float scale)
    {
        float logicalH = Screen.height / Mathf.Max(0.5f, scale);
        float h = showInspector ? Mathf.Clamp(logicalH - 66f, 440f, 760f) : 32f;
        float w = showInspector ? LeftPanelW : 168f;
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

        if ((HasFlag(args, "--llm-arena") || HasFlag(args, "--llm-director")) && !HasFlag(args, "--bench10b-llm"))
        {
            EnterTacticalArena();
        }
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
        SetupArenaWorld(seed: lastMatchSeed, startEngaged: false);
        liveTelemetryWindowStart = Time.realtimeSinceStartup;
        liveTelemetryFrames = 0;
        liveWindowMaxMs = 0f;

        TacticalSnapshot snap = BuildTacticalSnapshot();
        currentInspectPrompt = PromptBuilder.BuildTask1ChoicePrompt(in snap, includePlanInChoice);
        SetActionBanner("10B 公平战术沙盒已就绪：双方按兵不动。点 [开始推演 F7] 开战，或先点 [立即下令 J] 测试首轮响应。");
    }

    public void ResetTacticalArena()
    {
        if (!IsArenaActive) return;
        CancelInFlight();
        lastResult = null;
        lastChoiceResult = null;
        lastHeadlineResult = null;
        lastChatResult = null;
        lastPermResult = null;
        SetupArenaWorld(seed: lastMatchSeed, startEngaged: false);
        TacticalSnapshot snap = BuildTacticalSnapshot();
        currentInspectPrompt = BuildPromptForCurrentTab(in snap);
        SetActionBanner("战场已重置为对称公平开局（待命状态）。");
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
        if (!IsArenaActive || battleStarted) return;
        battleStarted = true;
        isPaused = false;
        redAiNextSimSec = (bootstrap?.World?.CurrentTick ?? 0) / 20.0 + 0.2;
        blueRuleNextSimSec = redAiNextSimSec;
        nextAutoTriggerAt = Time.realtimeSinceStartup + 0.3f;

        if (blueMode == BlueControlMode.Llm && currentTab == LlmTaskType.MultiSquadChoice && !isRequestBusy)
        {
            TriggerCurrentTaskNow(applyOrders: true);
        }
        SetActionBanner("推演开始：红军采用传统RTS贪心AI，蓝军由你选定模式指挥！");
    }

    public void TogglePause()
    {
        if (!IsArenaActive) return;
        isPaused = !isPaused;
        SetActionBanner(isPaused ? "推演已暂停" : "推演继续");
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
        blueAmmoRestoredTotal = 0;
        redAmmoRestoredTotal = 0;
        blueHpRestoredTotal = 0;
        redHpRestoredTotal = 0;

        for (int s = 0; s < 3; s++)
        {
            blueSquadIds[s].Clear();
            redSquadIds[s].Clear();
            blueSquadOrders[s] = "IDLE";
            redSquadOrders[s] = "IDLE";
        }

        bootstrap.InitializeLockstepWorld(grid, cfg, seed, maxTanks: 128, maxProjectiles: 1024, w =>
        {
            PopulateSymmetricArenaArmies(w, grid);
        }, Team.Blue);

        if (bootstrap.stage8Controller != null)
            bootstrap.stage8Controller.SetState("noon");

        BuildArena3DMarkers(bootstrap.World);
        if (bootstrap.cameraController != null)
            bootstrap.cameraController.FocusPoint(new Vector3(22f, 0f, -6f), 248f, 0f);

        battleStarted = startEngaged;
        isPaused = false;
        simAccum = 0f;
        lastOutpostSteppedTick = -1;
        redAiNextSimSec = 0.2;
        blueRuleNextSimSec = 0.2;
    }

    static FixVec2 SnapWalkable(SimMapGrid map, int x, int z)
    {
        int cx = map.WorldToCellX(Fix32.FromInt(x));
        int cz = map.WorldToCellZ(Fix32.FromInt(z));
        if (map.IsBlocked(cx, cz) && map.FindNearestWalkableCell(cx, cz, 24, false, out int nx, out int nz))
            return map.CellCenterWorld(nx, nz);
        return FixVec2.FromInts(x, z);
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

        // S2 / R2: 8 Riflemen + 8 Bikes per side (100% Motorized Flanking Infantry)
        for (int i = 0; i < 8; i++)
        {
            int r = i / 4, c = i % 4;
            int bz = 18 + r * 7;
            int bx = -78 + c * 5;
            int rx = 104 + c * 5;
            FixVec2 bPos = FixVec2.FromInts(bx, bz);
            FixVec2 rPos = FixVec2.FromInts(rx, bz);

            int bUid = w.SpawnUnit(UnitKind.Rifleman, Team.Blue, bPos, Fix32.Zero);
            blueSquadIds[1].Add(bUid);
            int bBid = w.SpawnBike(bPos, Fix32.Zero);
            if (bBid >= 0)
            {
                w.Tanks[bUid].MountedBikeId = bBid;
                w.Bikes[bBid].RiderUnitId = bUid;
                w.Bikes[bBid].ReservedByUnitId = bUid;
            }

            int rUid = w.SpawnUnit(UnitKind.Rifleman, Team.Red, rPos, Fix32.Pi);
            redSquadIds[1].Add(rUid);
            int rBid = w.SpawnBike(rPos, Fix32.Pi);
            if (rBid >= 0)
            {
                w.Tanks[rUid].MountedBikeId = rBid;
                w.Bikes[rBid].RiderUnitId = rUid;
                w.Bikes[rBid].ReservedByUnitId = rUid;
            }
        }

        // S3 / R3: 4 Snipers + 3 Drones (Long-Range Fire & Recon - low ammo drones)
        for (int i = 0; i < 4; i++)
        {
            int bx = -76 + (i % 2) * 5;
            int bz = -44 + (i / 2) * 7;
            int rx = 112 + (i % 2) * 5;
            blueSquadIds[2].Add(w.SpawnUnit(UnitKind.Sniper, Team.Blue, FixVec2.FromInts(bx, bz), Fix32.Zero));
            redSquadIds[2].Add(w.SpawnUnit(UnitKind.Sniper, Team.Red, FixVec2.FromInts(rx, bz), Fix32.Pi));
        }
        for (int d = 0; d < 3; d++)
        {
            int dz = -48 + d * 8;
            blueSquadIds[2].Add(w.SpawnUnit(UnitKind.Drone, Team.Blue, FixVec2.FromInts(-88, dz), Fix32.Zero));
            redSquadIds[2].Add(w.SpawnUnit(UnitKind.Drone, Team.Red, FixVec2.FromInts(128, dz), Fix32.Pi));
        }

        w.FormInfantrySquads(4);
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
        outpostFlagRenderers.Clear();
        outpostRingRenderers.Clear();
    }

    void BuildArena3DMarkers(SimWorld w)
    {
        CleanupArenaMarkers();
        if (w == null) return;

        arenaMarkersRoot = new GameObject("Stage10B_ArenaMarkers");
        Shader unlitSh = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");

        // 3 Outpost Beacons (A / B / C)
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
            var rMat = new Material(unlitSh) { color = new Color(0.90f, 0.90f, 0.90f, 0.85f), renderQueue = 3140 };
            lr.material = rMat;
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

        // Symmetric Blue & Red 36m Supply Depots
        CreateDepotRingVisual("BlueDepot", blueDepotPos, new Color(0.20f, 0.78f, 1.0f, 0.90f), unlitSh);
        CreateDepotRingVisual("RedDepot", redDepotPos, new Color(1.0f, 0.34f, 0.28f, 0.90f), unlitSh);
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
                TacticalSnapshot s = BuildTacticalSnapshot();
                PromptPayload p = BuildPromptForCurrentTab(in s);
                res = TraditionalRtsAi.BuildFallback(currentTab, in p, in s, "FALLBACK_UNREACHABLE", BackendLabel, reqWallSw.Elapsed.TotalMilliseconds, ex.Message);
            }
            sw.Stop();
            OnLlmTaskCompleted(res, sw.Elapsed.TotalMilliseconds);
        }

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

        if (IsArenaActive && !benchActive && !selfCheckRunning && autoLoopEnabled && !isRequestBusy &&
            Time.realtimeSinceStartup >= nextAutoTriggerAt &&
            (currentTab == LlmTaskType.MultiSquadChoice || currentTab == LlmTaskType.NewsHeadlines))
        {
            if (currentTab == LlmTaskType.MultiSquadChoice && battleStarted && blueMode == BlueControlMode.Llm)
            {
                nextAutoTriggerAt = Time.realtimeSinceStartup + autoLoopIntervalSec;
                TriggerCurrentTaskNow(applyOrders: true);
            }
            else if (currentTab == LlmTaskType.NewsHeadlines)
            {
                nextAutoTriggerAt = Time.realtimeSinceStartup + autoLoopIntervalSec;
                TriggerCurrentTaskNow(applyOrders: false);
            }
        }
    }

    void StepArenaSimulation(float dt)
    {
        SimWorld w = bootstrap.World;
        if (!isPaused)
        {
            simAccum += Mathf.Min(dt, 0.25f);
            int steps = 0;
            while (simAccum >= FixedSimDt && steps < 5)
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
                }
                else
                {
                    // Keep visual snapshots fresh during standby without advancing combat/tickets
                    w.SyncAllSnapshotsToCurrent();
                }
                simAccum -= FixedSimDt;
                steps++;
            }
            UpdateOutpostBeaconVisuals(w);
            bootstrap.SyncVisuals(Mathf.Clamp01(simAccum / FixedSimDt), dt);
        }
        else
        {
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
                        blueAmmoRestoredTotal += addA;
                        blueHpRestoredTotal += Math.Min(repHp, Math.Max(0, u.MaxHp - u.Hp));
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
                        redAmmoRestoredTotal += addA;
                        redHpRestoredTotal += Math.Min(repHp, Math.Max(0, u.MaxHp - u.Hp));
                    }
                }
            }
        }
    }

    void StepArenaCommanders(SimWorld w)
    {
        if (!battleStarted || w.WinnerTeam != 0) return;
        double simSec = w.CurrentTick / 20.0;

        if (simSec >= redAiNextSimSec)
        {
            redAiNextSimSec = simSec + 6.5;
            TacticalSnapshot snap = BuildTacticalSnapshot();
            TraditionalRtsAi.DecideOrders(in snap, isBlue: false, out string r1, out string r2, out string r3);
            ApplyTeamOrders(w, Team.Red, r1, r2, r3);
        }

        if (blueMode == BlueControlMode.RuleAi && simSec >= blueRuleNextSimSec)
        {
            blueRuleNextSimSec = simSec + 6.5;
            TacticalSnapshot snap = BuildTacticalSnapshot();
            TraditionalRtsAi.DecideOrders(in snap, isBlue: true, out string b1, out string b2, out string b3);
            ApplyTeamOrders(w, Team.Blue, b1, b2, b3);
        }
    }

    void ApplyTeamOrders(SimWorld w, Team team, string o1, string o2, string o3)
    {
        string[] orders = { o1, o2, o3 };
        string[] store = team == Team.Blue ? blueSquadOrders : redSquadOrders;
        List<int>[] squads = team == Team.Blue ? blueSquadIds : redSquadIds;
        for (int s = 0; s < 3; s++)
        {
            string ord = string.IsNullOrEmpty(orders[s]) ? "D" : orders[s].ToUpperInvariant();
            store[s] = ord;
            ExecuteSquadOrder(w, team, squads[s], ord);
        }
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
        CommandType groundCmd;
        CommandType droneCmd;
        if (orderCode == "E")
        {
            targetPos = team == Team.Blue ? blueDepotPos : redDepotPos;
            groundCmd = CommandType.Move;
            droneCmd = CommandType.Move;
        }
        else
        {
            int opIdx = orderCode == "A" ? 0 : (orderCode == "C" ? 2 : 1);
            targetPos = opIdx < w.OutpostCount ? w.Outposts[opIdx].Pos : FixVec2.Zero;
            groundCmd = CommandType.AttackMove;
            droneCmd = CommandType.AttackMove;
        }

        if (groundIds.Count > 0)
        {
            w.EnqueueCommand(new SimCommand
            {
                ExecuteTick = execTick,
                Type = groundCmd,
                Team = team,
                TargetPos = targetPos,
                TargetUnitId = -1,
                UnitIds = groundIds.ToArray()
            });
        }
        if (droneIds.Count > 0)
        {
            w.EnqueueCommand(new SimCommand
            {
                ExecuteTick = execTick,
                Type = droneCmd,
                Team = team,
                TargetPos = targetPos,
                TargetUnitId = -1,
                UnitIds = droneIds.ToArray()
            });
        }
    }

    // -------------------------------------------------------------------------
    // LLM Dispatch & Snapshot Builder
    // -------------------------------------------------------------------------
    public void TriggerCurrentTaskNow(bool? applyOrders = null, int? overrideTimeoutMs = null, LlmTaskType? overrideTask = null, bool? overrideIncludePlan = null)
    {
        if (isRequestBusy) return;
        LlmTaskType task = overrideTask ?? currentTab;
        bool incPlan = overrideIncludePlan ?? includePlanInChoice;
        bool doApply = applyOrders ?? (task == LlmTaskType.MultiSquadChoice && autoExecuteChoiceOrders);

        var sw = Stopwatch.StartNew();
        TacticalSnapshot snap = BuildTacticalSnapshot();
        PromptPayload prompt = task == LlmTaskType.MultiSquadChoice
            ? PromptBuilder.BuildTask1ChoicePrompt(in snap, incPlan)
            : (task == LlmTaskType.NewsHeadlines
                ? PromptBuilder.BuildTask2HeadlinesPrompt(in snap, headlineStyle)
                : PromptBuilder.BuildTask3ChatPrompt(in snap, chatInputText));
        currentInspectPrompt = prompt;

        int timeoutMs = overrideTimeoutMs ?? timeoutMsPref;
        int maxTok = task == LlmTaskType.MultiSquadChoice
            ? (incPlan ? 110 : 28)
            : (task == LlmTaskType.NewsHeadlines ? (headlineStyle == NewsHeadlineStyle.FlashWire ? 48 : headlineMaxTokens) : 200);

        if (!llmEnabled || string.IsNullOrEmpty(LlmBaseUrl) || string.Equals(LlmBaseUrl, "none", StringComparison.OrdinalIgnoreCase))
        {
            var fb = TraditionalRtsAi.BuildFallback(task, in prompt, in snap, "FALLBACK_OFF", BackendLabel, 0.05);
            sw.Stop();
            pendingDispatchMs = sw.Elapsed.TotalMilliseconds;
            pendingApplyOrders = doApply;
            OnLlmTaskCompleted(fb, 0.0);
            return;
        }

        lock (streamLock)
        {
            liveStreamingText = "";
            liveStreamingTtftMs = -1.0;
        }

        inFlightCts = new CancellationTokenSource();
        var provider = new LlamaServerHttpProvider(LlmBaseUrl, ModelName, BackendLabel);
        pendingApplyOrders = doApply;
        reqWallSw.Restart();

        if (task == LlmTaskType.MultiSquadChoice)
        {
            inFlightTask = provider.EvaluateChoiceAsync(snap, incPlan, maxTok, timeoutMs, inFlightCts.Token);
        }
        else
        {
            inFlightTask = provider.StreamFreeTextAsync(snap, task, chatInputText, maxTok, timeoutMs, (text, ttft) =>
            {
                lock (streamLock)
                {
                    liveStreamingText = text;
                    liveStreamingTtftMs = ttft;
                }
            }, inFlightCts.Token, headlineStyle);
        }

        isRequestBusy = true;
        sw.Stop();
        pendingDispatchMs = sw.Elapsed.TotalMilliseconds;
        if (benchActive && pendingDispatchMs > benchMaxMainThreadMs)
            benchMaxMainThreadMs = pendingDispatchMs;
    }

    public void TriggerSingleProbeNow(int squadIdx, bool applyOrder = true)
    {
        if (isRequestBusy) return;
        TacticalSnapshot snap = BuildTacticalSnapshot();
        PromptPayload prompt = PromptBuilder.BuildSingleProbePrompt(in snap, squadIdx, permuted: false);
        currentInspectPrompt = prompt;
        pendingApplyOrders = applyOrder;

        if (!llmEnabled || string.IsNullOrEmpty(LlmBaseUrl) || string.Equals(LlmBaseUrl, "none", StringComparison.OrdinalIgnoreCase))
        {
            var fb = TraditionalRtsAi.BuildFallback(LlmTaskType.MultiSquadChoice, in prompt, in snap, "FALLBACK_OFF", BackendLabel, 0.05, probeSquadIdx: squadIdx);
            OnLlmTaskCompleted(fb, 0.0);
            return;
        }

        inFlightCts = new CancellationTokenSource();
        var provider = new LlamaServerHttpProvider(LlmBaseUrl, ModelName, BackendLabel);
        reqWallSw.Restart();
        inFlightTask = provider.ProbeSingleSquadAsync(snap, squadIdx, timeoutMsPref, inFlightCts.Token, permuted: false);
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

        inFlightCts = new CancellationTokenSource();
        var provider = new LlamaServerHttpProvider(LlmBaseUrl, ModelName, BackendLabel);
        reqWallSw.Restart();
        inFlightPermTask = provider.RunOptionPermutationTestAsync(snap, squadIdx, timeoutMsPref, inFlightCts.Token);
        isRequestBusy = true;
    }

    void OnLlmTaskCompleted(LlmCallResult res, double handleMs)
    {
        lastResult = res;
        currentInspectPrompt = res.Prompt;
        inFlightTask = null;
        isRequestBusy = false;
        if (inFlightCts != null) { inFlightCts.Dispose(); inFlightCts = null; }

        if (res.Source == "LIVE_LLM" || res.Source == "FALLBACK_PARSE_ERROR")
        {
            totalLlmCalls++;
            if (res.FormatValid) validFormatCalls++;
        }

        if (res.TaskType == LlmTaskType.MultiSquadChoice)
        {
            lastChoiceResult = res;
            if (pendingApplyOrders && IsArenaActive && bootstrap?.World != null)
            {
                if (!battleStarted) StartBattle();
                ApplyTeamOrders(bootstrap.World, Team.Blue, res.OrderS1, res.OrderS2, res.OrderS3);
                SetActionBanner($"已向蓝军下达指令: S1->{res.OrderS1} S2->{res.OrderS2} S3->{res.OrderS3}");
            }
        }
        else if (res.TaskType == LlmTaskType.NewsHeadlines)
        {
            lastHeadlineResult = res;
        }
        else if (res.TaskType == LlmTaskType.FreeChat)
        {
            lastChatResult = res;
        }

        double mainCost = handleMs + pendingDispatchMs;
        if (benchActive && mainCost > benchMaxMainThreadMs)
            benchMaxMainThreadMs = mainCost;
        if (benchActive)
            benchResults.Add(res);
    }

    void CancelInFlight()
    {
        if (inFlightCts != null)
        {
            try { inFlightCts.Cancel(); } catch { }
            inFlightCts.Dispose();
            inFlightCts = null;
        }
        inFlightTask = null;
        inFlightPermTask = null;
        isRequestBusy = false;
    }

    TacticalSnapshot BuildTacticalSnapshot()
    {
        SimWorld w = externalWorldOverride ?? bootstrap?.World;
        var outposts = new OutpostBrief[3];
        int blueOwned = 0, redOwned = 0;

        if (w != null && w.OutpostCount >= 3)
        {
            string[] dirs = { "北", "中", "南" };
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
            outposts[0] = new OutpostBrief { Label = 'A', Direction = "北", BlueSummary = "6坦", RedSummary = "2坦" };
            outposts[1] = new OutpostBrief { Label = 'B', Direction = "中", Contested = true, BlueSummary = "8步兵", RedSummary = "6坦" };
            outposts[2] = new OutpostBrief { Label = 'C', Direction = "南", BlueSummary = "4狙3机", RedSummary = "8步兵" };
        }

        var blueSquads = new SquadBrief[3];
        var redSquads = new SquadBrief[3];
        if (IsArenaActive && w != null)
        {
            string[] names = { "装甲主力", "摩托步兵", "远程打击" };
            string[] comps = { "6坦克", "8人全员摩托", "4狙+3投弹机" };
            for (int s = 0; s < 3; s++)
            {
                blueSquads[s] = SummarizeSquad(w, $"S{s + 1}", names[s], comps[s], blueSquadIds[s], blueSquadOrders[s], Team.Blue);
                redSquads[s] = SummarizeSquad(w, $"R{s + 1}", names[s], comps[s], redSquadIds[s], redSquadOrders[s], Team.Red);
            }
        }
        else
        {
            // Fallback synthetic 3-squad division when profiling on external --scene heavy500
            BuildSyntheticSquadsFromWorld(w, blueSquads, redSquads);
        }

        string events = BuildRecentEvents(w, blueSquads, redSquads);
        string phase = (w != null && w.WinnerTeam != 0)
            ? (w.WinnerTeam == 1 ? "蓝军胜" : "红军胜")
            : (battleStarted || externalWorldOverride != null ? "交战中" : "待命未开战");

        return new TacticalSnapshot
        {
            SimSeconds = w != null ? w.CurrentTick / 20f : 0f,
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
            BattlePhase = phase
        };
    }

    static string FormatForceSummary(int t, int inf, int dr)
    {
        if (t == 0 && inf == 0 && dr == 0) return "空";
        var sb = new StringBuilder(24);
        if (t > 0) sb.Append($"{t}坦");
        if (inf > 0) { if (sb.Length > 0) sb.Append('+'); sb.Append($"{inf}步"); }
        if (dr > 0) { if (sb.Length > 0) sb.Append('+'); sb.Append($"{dr}机"); }
        return sb.ToString();
    }

    SquadBrief SummarizeSquad(SimWorld w, string code, string name, string comp, List<int> ids, string currentOrder, Team team)
    {
        int alive = 0;
        double hpSum = 0, ammoSum = 0, fuelSum = 0;
        int fuelUnits = 0, zeroAmmo = 0;
        float cx = 0f, cz = 0f;

        for (int i = 0; i < ids.Count; i++)
        {
            int id = ids[i];
            if (id < 0 || id >= w.TankCount) continue;
            ref readonly TankState u = ref w.Tanks[id];
            if (u.Alive == 0) continue;
            alive++;
            cx += Stage9ARtsBootstrap.ToFloat(u.Pos.X);
            cz += Stage9ARtsBootstrap.ToFloat(u.Pos.Z);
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
                NearestLandmark = "全灭",
                CurrentOrder = currentOrder
            };
        }

        cx /= alive;
        cz /= alive;
        Vector2 c2 = new Vector2(cx, cz);
        float dA = w.OutpostCount > 0 ? Vector2.Distance(c2, new Vector2(Stage9ARtsBootstrap.ToFloat(w.Outposts[0].Pos.X), Stage9ARtsBootstrap.ToFloat(w.Outposts[0].Pos.Z))) : 90f;
        float dB = w.OutpostCount > 1 ? Vector2.Distance(c2, new Vector2(Stage9ARtsBootstrap.ToFloat(w.Outposts[1].Pos.X), Stage9ARtsBootstrap.ToFloat(w.Outposts[1].Pos.Z))) : 90f;
        float dC = w.OutpostCount > 2 ? Vector2.Distance(c2, new Vector2(Stage9ARtsBootstrap.ToFloat(w.Outposts[2].Pos.X), Stage9ARtsBootstrap.ToFloat(w.Outposts[2].Pos.Z))) : 90f;
        FixVec2 basePos = team == Team.Blue ? blueDepotPos : redDepotPos;
        float dBase = Vector2.Distance(c2, new Vector2(Stage9ARtsBootstrap.ToFloat(basePos.X), Stage9ARtsBootstrap.ToFloat(basePos.Z)));

        string landmark = "中场";
        float minD = dBase;
        if (dBase <= 36f) landmark = team == Team.Blue ? "蓝方基地" : "红方基地";
        if (dA < minD && dA <= 38f) { minD = dA; landmark = "A点附近"; }
        if (dB < minD && dB <= 38f) { minD = dB; landmark = "B点附近"; }
        if (dC < minD && dC <= 38f) { minD = dC; landmark = "C点附近"; }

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
            NearestLandmark = landmark,
            DistToA = dA,
            DistToB = dB,
            DistToC = dC,
            DistToBase = dBase,
            CurrentOrder = currentOrder,
            InDepot = dBase <= 36f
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
        blue[0] = new SquadBrief { Code = "S1", Name = "装甲主力", Composition = "重坦群", AliveCount = Math.Max(1, bt / 2), TotalCount = Math.Max(1, bt / 2), AvgHpPct = 82, AvgAmmoPct = 68, AvgFuelPct = 74, UsesFuel = true, NearestLandmark = "B点附近", DistToA = 65, DistToB = 18, DistToC = 72, DistToBase = 110, CurrentOrder = "B" };
        blue[1] = new SquadBrief { Code = "S2", Name = "摩托步兵", Composition = "8人全员摩托", AliveCount = Math.Max(1, bt / 3), TotalCount = Math.Max(1, bt / 3), AvgHpPct = 75, AvgAmmoPct = 54, AvgFuelPct = 100, NearestLandmark = "A点附近", DistToA = 25, DistToB = 60, DistToC = 115, DistToBase = 95, CurrentOrder = "A" };
        blue[2] = new SquadBrief { Code = "S3", Name = "远程打击", Composition = "4狙+3投弹机", AliveCount = Math.Max(1, bt / 6), TotalCount = Math.Max(1, bt / 6), AvgHpPct = 64, AvgAmmoPct = 22, AvgFuelPct = 38, UsesFuel = true, ZeroAmmoCount = 1, NearestLandmark = "中场", DistToA = 80, DistToB = 45, DistToC = 48, DistToBase = 65, CurrentOrder = "C" };

        red[0] = new SquadBrief { Code = "R1", Name = "装甲主力", Composition = "重坦群", AliveCount = Math.Max(1, rt / 2), TotalCount = Math.Max(1, rt / 2), AvgHpPct = 78, AvgAmmoPct = 60, AvgFuelPct = 70, UsesFuel = true, NearestLandmark = "B点附近", CurrentOrder = "B" };
        red[1] = new SquadBrief { Code = "R2", Name = "摩托步兵", Composition = "8人全员摩托", AliveCount = Math.Max(1, rt / 3), TotalCount = Math.Max(1, rt / 3), AvgHpPct = 70, AvgAmmoPct = 62, NearestLandmark = "C点附近", CurrentOrder = "C" };
        red[2] = new SquadBrief { Code = "R3", Name = "远程打击", Composition = "4狙+3投弹机", AliveCount = Math.Max(1, rt / 6), TotalCount = Math.Max(1, rt / 6), AvgHpPct = 65, AvgAmmoPct = 45, AvgFuelPct = 55, UsesFuel = true, NearestLandmark = "中场", CurrentOrder = "B" };
    }

    static string BuildRecentEvents(SimWorld w, SquadBrief[] blue, SquadBrief[] red)
    {
        var sb = new StringBuilder(96);
        for (int s = 0; s < blue.Length; s++)
        {
            if (blue[s].AliveCount > 0 && (blue[s].AvgAmmoPct < 25 || blue[s].ZeroAmmoCount > 0))
                sb.Append($"{blue[s].Code}低弹(弹{blue[s].AvgAmmoPct}%/空弹{blue[s].ZeroAmmoCount}); ");
            if (blue[s].AliveCount > 0 && blue[s].InDepot && blue[s].AvgAmmoPct >= 80 && (!blue[s].UsesFuel || blue[s].AvgFuelPct >= 80))
                sb.Append($"{blue[s].Code}已补满可出击; ");
        }
        if (w != null && w.OutpostCount >= 3)
        {
            for (int o = 0; o < 3; o++)
                if (w.Outposts[o].Contested != 0)
                    sb.Append($"{(char)('A' + o)}点激战争夺中; ");
        }
        return sb.Length > 0 ? sb.ToString().Trim() : "阵线胶着对峙中";
    }

    PromptPayload BuildPromptForCurrentTab(in TacticalSnapshot snap)
    {
        if (currentTab == LlmTaskType.MultiSquadChoice)
            return PromptBuilder.BuildTask1ChoicePrompt(in snap, includePlanInChoice);
        if (currentTab == LlmTaskType.NewsHeadlines)
            return PromptBuilder.BuildTask2HeadlinesPrompt(in snap, headlineStyle);
        return PromptBuilder.BuildTask3ChatPrompt(in snap, chatInputText);
    }

    void SetActionBanner(string msg)
    {
        actionBanner = msg;
        actionBannerUntil = Time.realtimeSinceStartup + 6f;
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
        microTextStyle = new GUIStyle(GUI.skin.label) { font = f, fontSize = 10, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, richText = true };
        textFieldStyle = new GUIStyle(GUI.skin.textField) { font = f, fontSize = 13 };
    }

    // -------------------------------------------------------------------------
    // OnGUI: World HP/Ammo/Fuel Bars + Top Bar + Prompt Inspector + Control Panel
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
                DrawLeftPromptInspector(scale);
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

        // 1) Per-unit stacked HP + Ammo + Fuel bars for EVERY alive unit on BOTH teams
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

            // Dark plate
            GUI.color = new Color(0f, 0f, 0f, 0.78f);
            GUI.DrawTexture(new Rect(gx - bw * 0.5f - 1.5f, gy - 1.5f, bw + 3f, totalH + 3f), whiteTex);

            // Row 1: HP bar
            float hpFrac = Mathf.Clamp01((float)snap.Hp / Math.Max(1, snap.MaxHp));
            GUI.color = hpFrac < 0.35f
                ? new Color(1f, 0.65f, 0.18f, 0.96f)
                : (snap.Team == Team.Blue ? new Color(0.22f, 0.84f, 1f, 0.96f) : new Color(1f, 0.34f, 0.28f, 0.96f));
            GUI.DrawTexture(new Rect(gx - bw * 0.5f, gy, bw * hpFrac, 4f), whiteTex);

            // Row 2: Ammo bar
            float ammoFrac = Mathf.Clamp01((float)snap.Ammo / Math.Max(1, snap.MaxAmmo));
            GUI.color = snap.Ammo <= 0 ? new Color(1f, 0.22f, 0.22f, 0.96f) : new Color(1f, 0.82f, 0.32f, 0.96f);
            GUI.DrawTexture(new Rect(gx - bw * 0.5f, gy + 5f, bw * Math.Max(snap.Ammo <= 0 ? 1f : 0f, ammoFrac), 3f), whiteTex);

            // Row 3: Fuel bar (Tanks & Drones)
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
            string dir = o == 0 ? "北" : (o == 1 ? "中" : "南");
            DrawFloatingPill(sp.x, Screen.height - sp.y, 128f, $"<b>{(char)('A' + o)}点({dir})</b> {ownerTxt}");
        }

        // 3) Symmetric Depot Floating Badges
        DrawDepotBadge(cam, blueDepotPos, $"<color=#64E3FF>蓝方基地补给圈</color> 弹{blueDepotAmmo} 油{blueDepotFuelMilli / 1000}L");
        DrawDepotBadge(cam, redDepotPos, $"<color=#FF7E75>红方基地补给圈</color> 弹{redDepotAmmo} 油{redDepotFuelMilli / 1000}L");

        // 4) 6 Squad Centroid Floating Badges (S1/S2/S3 + R1/R2/R3)
        DrawSquadBadgesForTeam(cam, w, blueSquadIds, blueSquadOrders, isBlue: true);
        DrawSquadBadgesForTeam(cam, w, redSquadIds, redSquadOrders, isBlue: false);
    }

    void DrawDepotBadge(Camera cam, FixVec2 pos, string text)
    {
        float x = Stage9ARtsBootstrap.ToFloat(pos.X);
        float z = Stage9ARtsBootstrap.ToFloat(pos.Z);
        float y = Stage9ARtsBootstrap.SampleBaseTerrainY(x, z) + 6.5f;
        Vector3 sp = cam.WorldToScreenPoint(new Vector3(x, y, z));
        if (sp.z <= 0f) return;
        DrawFloatingPill(sp.x, Screen.height - sp.y, 198f, text);
    }

    void DrawSquadBadgesForTeam(Camera cam, SimWorld w, List<int>[] squads, string[] orders, bool isBlue)
    {
        string prefix = isBlue ? "S" : "R";
        string[] names = { "装甲", "摩托", "远程" };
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
                avgPos += new Vector3(Stage9ARtsBootstrap.ToFloat(u.Pos.X), Stage9ARtsBootstrap.SampleBaseTerrainY(Stage9ARtsBootstrap.ToFloat(u.Pos.X), Stage9ARtsBootstrap.ToFloat(u.Pos.Z)), Stage9ARtsBootstrap.ToFloat(u.Pos.Z));
                hp += u.Hp * 100.0 / Math.Max(1, u.MaxHp);
                ammo += u.Ammo * 100.0 / Math.Max(1, u.MaxAmmo);
                if (u.MaxFuelMilli > 0) { fuelCnt++; fuel += u.FuelMilli * 100.0 / u.MaxFuelMilli; }
            }
            if (alive == 0) continue;

            avgPos /= alive;
            Vector3 sp = cam.WorldToScreenPoint(avgPos + Vector3.up * 7.2f);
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
            DrawFloatingPill(sx, sy, 212f,
                $"<color={colorHex}><b>{prefix}{s + 1} {names[s]}</b></color>({alive}/{ids.Count}) 血{hpP}% 弹{amP}%{fuPart} → <b>{orders[s]}</b>");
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
        string modeStr = blueMode == BlueControlMode.Llm ? "<color=#7CFF9B>蓝:LLM指挥</color>"
            : (blueMode == BlueControlMode.RuleAi ? "<color=#FFE074>蓝:传统AI对撞</color>" : "<color=#9BE7FF>蓝:手动下令</color>");
        string phase = (w != null && w.WinnerTeam != 0)
            ? (w.WinnerTeam == 1 ? "<color=#5CE1FF><b>蓝军胜利!</b></color>" : "<color=#FF6B6B><b>红军胜利!</b></color>")
            : (isPaused ? "<color=#FFD166>暂停</color>" : (battleStarted ? "<color=#FF887B>交战中</color>" : "<color=#7CFF9B>待命未开火</color>"));

        float dispFps = benchActive && benchLastFps > 0f ? benchLastFps : liveFps;
        GUI.Label(new Rect(r.x + 10f, r.y + 8f, r.width - 20f, 24f),
            $"<color=#5CE1FF><b>蓝票 {bt}</b></color> vs <color=#FF6B6B><b>红票 {rt}</b></color> |{opStr} | {sec:0.0}s [{phase}] | {modeStr} vs <color=#FF887B>红:传统AI</color> | 补给次 蓝{blueResupplyTicksCount}:红{redResupplyTicksCount} | <b>{dispFps:0.0} FPS</b>",
            bodyStyle);
    }

    void DrawLeftPromptInspector(float scale)
    {
        Rect lr = GetLeftInspectorRect(scale);
        GUI.color = new Color(0.05f, 0.07f, 0.12f, 0.92f);
        GUI.DrawTexture(lr, whiteTex);
        GUI.color = Color.white;

        if (!showInspector)
        {
            if (GUI.Button(lr, "展开 Prompt 检视窗", btnStyle))
                showInspector = true;
            return;
        }

        float x = lr.x + 10f;
        float y = lr.y + 8f;
        float w = lr.width - 20f;

        GUI.Label(new Rect(x, y, w - 180f, 22f), "<color=#8BE9FD>Prompt 与模型输出检视窗</color>", titleStyle);
        if (GUI.Button(new Rect(x + w - 176f, y, 66f, 22f), showSystemInInspector ? "含Sys" : "仅User", btnStyle))
            showSystemInInspector = !showSystemInInspector;
        if (GUI.Button(new Rect(x + w - 106f, y, 56f, 22f), "复制", btnStyle))
        {
            string copyTxt = $"=== SYSTEM ===\n{currentInspectPrompt.SystemPlain}\n\n=== USER ===\n{currentInspectPrompt.UserPlain}\n\n=== OUTPUT ===\n{lastResult?.RawOutput ?? ""}";
            GUIUtility.systemCopyBuffer = copyTxt;
            SetActionBanner("已复制完整 System/User Prompt 与模型输出到剪贴板。");
        }
        if (GUI.Button(new Rect(x + w - 46f, y, 46f, 22f), "收起", btnStyle))
            showInspector = false;
        y += 28f;

        float remH = lr.height - 40f;
        float topBoxH = remH * 0.54f;
        float botBoxH = remH - topBoxH - 8f;

        // Top: Prompt Inspector (Gold Bold Highlighted Dynamic Fields)
        GUI.Label(new Rect(x, y, w, 20f), "<color=#FFD54F><b>[完整输入 Prompt]</b></color> <color=#B0BEC5>(黄色加粗=实时拼入战场数据)</color>", bodyStyle);
        y += 20f;
        Rect promptBox = new Rect(x, y, w, topBoxH - 22f);
        GUI.color = new Color(0.02f, 0.04f, 0.07f, 0.94f);
        GUI.DrawTexture(promptBox, whiteTex);
        GUI.color = Color.white;

        var pb = new StringBuilder(2400);
        if (!string.IsNullOrEmpty(currentInspectPrompt.UserRich))
            pb.Append(currentInspectPrompt.UserRich);
        else
            pb.Append("等待首次构建战术简报...");

        if (showSystemInInspector && !string.IsNullOrEmpty(currentInspectPrompt.SystemPlain))
        {
            pb.Append("\n\n<color=#78909C>--- [固定 System Prompt · KV缓存复用] ---\n");
            pb.Append(PromptBuilder.EscapeRich(currentInspectPrompt.SystemPlain));
            pb.Append("</color>");
        }
        string richPromptStr = pb.ToString();
        float contentW = promptBox.width - 24f;
        float calcH = Mathf.Max(promptBox.height - 8f, smallRichStyle.CalcHeight(new GUIContent(richPromptStr), contentW) + 12f);
        promptScrollPos = GUI.BeginScrollView(promptBox, promptScrollPos, new Rect(0f, 0f, contentW, calcH));
        GUI.Label(new Rect(6f, 4f, contentW - 6f, calcH), richPromptStr, smallRichStyle);
        GUI.EndScrollView();
        y += (topBoxH - 18f);

        // Bottom: Model Raw Output + Live Stream + Telemetry
        string streamTitle = isRequestBusy ? "<color=#FFD166><b>[模型原始输出 · 流式接收中...]</b></color>" : "<color=#7CFF9B><b>[模型原始输出 (Raw Output)]</b></color>";
        GUI.Label(new Rect(x, y, w, 20f), streamTitle, bodyStyle);
        y += 20f;
        Rect outBox = new Rect(x, y, w, botBoxH - 20f);
        GUI.color = new Color(0.02f, 0.04f, 0.07f, 0.94f);
        GUI.DrawTexture(outBox, whiteTex);
        GUI.color = Color.white;

        string rawStr;
        if (isRequestBusy)
        {
            string liveCopy;
            double ttft;
            lock (streamLock) { liveCopy = liveStreamingText; ttft = liveStreamingTtftMs; }
            rawStr = string.IsNullOrEmpty(liveCopy)
                ? $"正在等待 {ModelName} ({BackendLabel}) 首个 Token..."
                : $"[TTFT: {ttft:0} ms]\n{PromptBuilder.EscapeRich(liveCopy)}";
        }
        else if (lastResult != null)
        {
            string header = $"来源:{lastResult.Source} | TTFT:{lastResult.TtftMs:0}ms | 总:{lastResult.WallLatencyMs:0}ms | {lastResult.PromptTokens}t(缓{lastResult.CachedTokens}t)->{lastResult.CompletionTokens}t ({lastResult.TokensPerSec:0.0}t/s)\n";
            rawStr = $"<color=#90CAF9>{header}</color>{PromptBuilder.EscapeRich(lastResult.RawOutput)}";
        }
        else
        {
            rawStr = "尚未触发推理。点击右侧 [立即下令] / [生成标题] / [发送] 即可看到完整输入输出对照。";
        }
        float outContentH = Mathf.Max(outBox.height - 8f, smallRichStyle.CalcHeight(new GUIContent(rawStr), contentW) + 12f);
        outputScrollPos = GUI.BeginScrollView(outBox, outputScrollPos, new Rect(0f, 0f, contentW, outContentH));
        GUI.Label(new Rect(6f, 4f, contentW - 6f, outContentH), rawStr, smallRichStyle);
        GUI.EndScrollView();
    }

    void DrawRightControlPanel(float scale)
    {
        Rect pr = GetRightPanelRect(scale);
        GUI.color = new Color(0.05f, 0.07f, 0.12f, 0.93f);
        GUI.DrawTexture(pr, whiteTex);
        GUI.color = Color.white;

        float x = pr.x + 12f;
        float y = pr.y + 10f;
        float w = pr.width - 24f;

        // Title Row
        string statusTag = !llmEnabled ? "<color=#B0BEC5>[兜底AI]</color>"
            : (isRequestBusy ? "<color=#FFD166>[推理中...]</color>"
            : (lastResult != null && lastResult.Source == "LIVE_LLM" ? "<color=#7CFF9B>[LIVE]</color>" : "<color=#FFAB6B>[READY]</color>"));

        GUI.Label(new Rect(x, y, w - 126f, 24f), $"<color=#8BE9FD>10B 战术能力与性能测试</color> {statusTag}", titleStyle);
        if (bootstrap == null || !bootstrap.IsAutomatedMode)
        {
            if (GUI.Button(new Rect(x + w - 122f, y, 44f, 22f), showPerUnitNumbers ? "数字开" : "数字关", btnStyle))
                showPerUnitNumbers = !showPerUnitNumbers;
            if (GUI.Button(new Rect(x + w - 74f, y, 34f, 22f), "A-", btnStyle))
                userScaleMul = Mathf.Max(0.75f, userScaleMul - 0.10f);
            if (GUI.Button(new Rect(x + w - 36f, y, 36f, 22f), "A+", btnStyle))
                userScaleMul = Mathf.Min(1.50f, userScaleMul + 0.10f);
        }
        y += 28f;

        // Battle Control Row
        if (IsArenaActive && (bootstrap == null || !bootstrap.IsAutomatedMode))
        {
            float bw4 = (w - 15f) / 4f;
            DrawColoredButton(new Rect(x, y, bw4, 28f), battleStarted ? "已开战" : "开始推演[F7]",
                battleStarted ? new Color(0.24f, 0.34f, 0.24f) : new Color(0.62f, 0.24f, 0.18f), StartBattle);
            DrawColoredButton(new Rect(x + (bw4 + 5f), y, bw4, 28f), isPaused ? "继续[P]" : "暂停[P]",
                new Color(0.32f, 0.30f, 0.18f), TogglePause);
            DrawColoredButton(new Rect(x + (bw4 + 5f) * 2f, y, bw4, 28f), "重置[R]",
                new Color(0.24f, 0.28f, 0.38f), ResetTacticalArena);
            string blueTag = blueMode == BlueControlMode.Llm ? "蓝:LLM" : (blueMode == BlueControlMode.RuleAi ? "蓝:规则AI" : "蓝:手动");
            DrawColoredButton(new Rect(x + (bw4 + 5f) * 3f, y, bw4, 28f), blueTag,
                blueMode == BlueControlMode.Llm ? new Color(0.16f, 0.42f, 0.36f) : new Color(0.42f, 0.32f, 0.16f),
                () =>
                {
                    blueMode = (BlueControlMode)(((int)blueMode + 1) % 3);
                    if (blueMode == BlueControlMode.Llm) autoLoopEnabled = true;
                });
            y += 34f;
        }

        // 3 Switchable Test Task Tabs
        float tw3 = (w - 10f) / 3f;
        string[] tabNames = { "1.多小队选择", "2.新闻标题(流)", "3.自由问答(流)" };
        for (int t = 0; t < 3; t++)
        {
            bool active = (int)currentTab == t;
            Color bg = active ? new Color(0.16f, 0.46f, 0.64f, 0.98f) : new Color(0.14f, 0.18f, 0.24f, 0.90f);
            int cap = t;
            DrawColoredButton(new Rect(x + t * (tw3 + 5f), y, tw3, 30f), tabNames[t], bg, () =>
            {
                currentTab = (LlmTaskType)cap;
                TacticalSnapshot s = BuildTacticalSnapshot();
                currentInspectPrompt = BuildPromptForCurrentTab(in s);
            });
        }
        y += 36f;

        // Tab Body
        float tabBodyH = 264f;
        if (currentTab == LlmTaskType.MultiSquadChoice) DrawTab1MultiSquad(x, y, w, tabBodyH);
        else if (currentTab == LlmTaskType.NewsHeadlines) DrawTab2Headlines(x, y, w, tabBodyH);
        else DrawTab3FreeChat(x, y, w, tabBodyH);
        y += tabBodyH + 8f;

        // Shared Telemetry Footer
        GUI.color = new Color(0.08f, 0.12f, 0.18f, 0.94f);
        GUI.DrawTexture(new Rect(x, y, w, 58f), whiteTex);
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
        GUI.Label(new Rect(x + 8f, y + 28f, w - 16f, 22f),
            $"TTFT: <b>{ttft:0}ms</b> | 总延迟: <b>{lat:0}ms</b> ({tps:0.0}t/s) | Token: {pt}p(缓{ct})->{ot}o", bodyStyle);
        y += 64f;

        if (!string.IsNullOrEmpty(actionBanner) && Time.realtimeSinceStartup <= actionBannerUntil)
            GUI.Label(new Rect(x, y, w, 22f), $"<color=#7CFF9B>{actionBanner}</color>", smallRichStyle);
        else if (!string.IsNullOrEmpty(selfCheckReportPath))
            GUI.Label(new Rect(x, y, w, 22f), $"<color=#9BE7FF>自测报告: {Path.GetFileName(selfCheckReportPath)}</color>", bodyStyle);
        y += 24f;

        // Bottom Utility Row
        if (bootstrap == null || !bootstrap.IsAutomatedMode)
        {
            float bw3 = (w - 10f) / 3f;
            DrawColoredButton(new Rect(x, y, bw3 * 1.35f, 30f),
                selfCheckRunning ? "自测跑分中..." : "一键自测3题型并导出",
                new Color(0.20f, 0.44f, 0.28f),
                () => { if (!selfCheckRunning) StartCoroutine(RunInGameSelfBenchmarkCoroutine()); });
            DrawColoredButton(new Rect(x + bw3 * 1.35f + 5f, y, bw3 * 0.90f, 30f), "模拟超时150ms",
                new Color(0.46f, 0.30f, 0.16f), () => TriggerCurrentTaskNow(overrideTimeoutMs: 150));
            DrawColoredButton(new Rect(x + bw3 * 2.25f + 10f, y, bw3 * 0.75f, 30f), "退出10B",
                new Color(0.42f, 0.18f, 0.18f), ExitTacticalArena);
        }
    }

    void DrawTab1MultiSquad(float x, float y, float w, float h)
    {
        TacticalSnapshot snap = BuildTacticalSnapshot();
        var r = lastChoiceResult;

        // 3 Squad Cards
        float cardH = 38f;
        for (int s = 0; s < 3; s++)
        {
            ref readonly SquadBrief sq = ref snap.BlueSquads[s];
            GUI.color = new Color(0.08f, 0.12f, 0.19f, 0.95f);
            GUI.DrawTexture(new Rect(x, y, w, cardH), whiteTex);
            GUI.color = Color.white;
            string ord = s == 0 ? (r?.OrderS1 ?? blueSquadOrders[0]) : (s == 1 ? (r?.OrderS2 ?? blueSquadOrders[1]) : (r?.OrderS3 ?? blueSquadOrders[2]));
            string fuelTxt = sq.UsesFuel ? $" 油{sq.AvgFuelPct}%" : "";
            GUI.Label(new Rect(x + 8f, y + 8f, w - 16f, 24f),
                $"<color=#6BE4FF><b>{sq.Code} {sq.Name}</b></color> 活{sq.AliveCount}/{sq.TotalCount} 血{sq.AvgHpPct}% 弹{sq.AvgAmmoPct}%{fuelTxt} → <color=#FFE074><b>[{ord}] {TraditionalRtsAi.DescribeOrder(ord)}</b></color>",
                bodyStyle);
            y += cardH + 4f;
        }

        // Strategy plan box + Logprobs / Permutation readout
        GUI.color = new Color(0.08f, 0.11f, 0.17f, 0.95f);
        GUI.DrawTexture(new Rect(x, y, w, 66f), whiteTex);
        GUI.color = Color.white;
        string planStr = r != null ? r.DisplaySummary : "等待指令... 可点 [立即下令] 测多小队策略，或测 [单队1-Tok] 与 [乱序偏置]。";
        if (lastPermResult != null && !string.IsNullOrEmpty(lastPermResult.DetailSummary))
            planStr += $"\n<color=#FFE074>{lastPermResult.DetailSummary}</color>";
        GUI.Label(new Rect(x + 8f, y + 4f, w - 16f, 58f), planStr, smallRichStyle);
        y += 72f;

        if (bootstrap != null && bootstrap.IsAutomatedMode) return;

        // Action Buttons (2 rows of 3)
        float bw = (w - 10f) / 3f;
        DrawColoredButton(new Rect(x, y, bw, 30f), "立即下令 [J]", new Color(0.16f, 0.42f, 0.56f),
            () => TriggerCurrentTaskNow(applyOrders: true));
        DrawColoredButton(new Rect(x + bw + 5f, y, bw, 30f), autoLoopEnabled ? "自动8s: 开" : "自动8s: 关",
            autoLoopEnabled ? new Color(0.18f, 0.44f, 0.34f) : new Color(0.24f, 0.26f, 0.34f),
            () => { autoLoopEnabled = !autoLoopEnabled; nextAutoTriggerAt = Time.realtimeSinceStartup + 0.3f; });
        DrawColoredButton(new Rect(x + (bw + 5f) * 2f, y, bw, 30f), llmEnabled ? "LLM: 开" : "LLM: 关(兜底)",
            llmEnabled ? new Color(0.22f, 0.38f, 0.28f) : new Color(0.46f, 0.22f, 0.22f),
            () => llmEnabled = !llmEnabled);
        y += 34f;

        DrawColoredButton(new Rect(x, y, bw, 28f), includePlanInChoice ? "输出: 选项+简评" : "输出: 极短纯JSON",
            new Color(0.25f, 0.28f, 0.40f), () => includePlanInChoice = !includePlanInChoice);
        DrawColoredButton(new Rect(x + bw + 5f, y, bw, 28f), $"S{selectedProbeSquadIdx + 1} 1-Tok概率",
            new Color(0.22f, 0.36f, 0.48f), () => TriggerSingleProbeNow(selectedProbeSquadIdx));
        DrawColoredButton(new Rect(x + (bw + 5f) * 2f, y, bw, 28f), $"S{selectedProbeSquadIdx + 1} 乱序检偏",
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
            case NewsHeadlineStyle.FlashWire: return "极简快讯";
            default: return "战地头条";
        }
    }

    void DrawTab2Headlines(float x, float y, float w, float h)
    {
        GUI.color = new Color(0.08f, 0.11f, 0.17f, 0.95f);
        GUI.DrawTexture(new Rect(x, y, w, 196f), whiteTex);
        GUI.color = Color.white;

        string txt;
        if (isRequestBusy && currentTab == LlmTaskType.NewsHeadlines)
        {
            string s; double ttft;
            lock (streamLock) { s = liveStreamingText; ttft = liveStreamingTtftMs; }
            txt = string.IsNullOrEmpty(s) ? "战地头版拟稿中（等待首字）..." : $"<color=#FFD166>[首字 {ttft:0}ms]</color>\n{PromptBuilder.EscapeRich(s)}";
        }
        else if (lastHeadlineResult != null)
        {
            txt = $"<color=#9BE7FF>【战地突发新闻标题 · 流式生成】</color>\n{PromptBuilder.EscapeRich(lastHeadlineResult.DisplaySummary)}";
        }
        else
        {
            txt = "题型 2：流式生成战地突发新闻标题（测试小模型标题概括力、戏剧感、TTFT 与持续生成掉帧）。可切换「战地头条 / 毒舌小报 / 极简快讯」。";
        }
        GUI.Label(new Rect(x + 10f, y + 8f, w - 20f, 180f), txt, wrapStyle);
        y += 204f;

        if (bootstrap != null && bootstrap.IsAutomatedMode) return;
        float bw = (w - 10f) / 3f;
        DrawColoredButton(new Rect(x, y, bw, 32f), "生成标题 [J]", new Color(0.16f, 0.42f, 0.56f), () => TriggerCurrentTaskNow());
        DrawColoredButton(new Rect(x + bw + 5f, y, bw, 32f), autoLoopEnabled ? "自动8s: 开" : "自动8s: 关",
            autoLoopEnabled ? new Color(0.18f, 0.44f, 0.34f) : new Color(0.24f, 0.26f, 0.34f),
            () => { autoLoopEnabled = !autoLoopEnabled; nextAutoTriggerAt = Time.realtimeSinceStartup + 0.3f; });
        DrawColoredButton(new Rect(x + (bw + 5f) * 2f, y, bw, 32f), $"风格: {FormatHeadlineStyle(headlineStyle)}",
            new Color(0.26f, 0.28f, 0.40f), () =>
            {
                headlineStyle = (NewsHeadlineStyle)(((int)headlineStyle + 1) % 3);
                TacticalSnapshot s = BuildTacticalSnapshot();
                currentInspectPrompt = BuildPromptForCurrentTab(in s);
            });
    }

    void DrawTab3FreeChat(float x, float y, float w, float h)
    {
        GUI.color = new Color(0.08f, 0.11f, 0.17f, 0.95f);
        GUI.DrawTexture(new Rect(x, y, w, 152f), whiteTex);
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
            ans = "题型 3：结合实时战场快照的自由问答（流式输出）。在下方输入问题或直接点快捷提问按钮。";
        }
        GUI.Label(new Rect(x + 10f, y + 6f, w - 20f, 140f), ans, wrapStyle);
        y += 158f;

        if (bootstrap != null && bootstrap.IsAutomatedMode) return;

        // Input Box + Send
        GUI.SetNextControlName("Stage10B_ChatInput");
        chatInputText = GUI.TextField(new Rect(x, y, w - 76f, 30f), chatInputText ?? "", 180, textFieldStyle);
        DrawColoredButton(new Rect(x + w - 70f, y, 70f, 30f), "发送", new Color(0.16f, 0.46f, 0.60f),
            () => { GUI.FocusControl(null); TriggerCurrentTaskNow(); });
        y += 36f;

        // 2x2 Quick Question Buttons
        float qw = (w - 6f) * 0.5f;
        for (int q = 0; q < QuickChatQuestions.Length; q++)
        {
            float qx = x + (q % 2) * (qw + 6f);
            float qy = y + (q / 2) * 30f;
            int idx = q;
            DrawColoredButton(new Rect(qx, qy, qw, 26f), QuickChatQuestions[idx], new Color(0.20f, 0.25f, 0.34f), () =>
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
    // In-Game 1-Click 3-Task Self-Benchmark & Report Export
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

        reportSb.AppendLine("=== Stage 10B 本地模型三题型自测报告 ===");
        reportSb.AppendLine($"时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        reportSb.AppendLine($"GPU: {SystemInfo.graphicsDeviceName} ({SystemInfo.graphicsMemorySize} MB) | CPU: {SystemInfo.processorType} | 分辨率: {Screen.width}x{Screen.height} VSync={QualitySettings.vSyncCount}");
        reportSb.AppendLine($"模型: {ModelName} | 后端: {BackendLabel} | URL: {LlmBaseUrl}");
        reportSb.AppendLine();

        // Phase 0: Baseline 5s
        yield return RunSelfPhaseCoroutine("Baseline_空闲基准", 5.0f, 0, LlmTaskType.MultiSquadChoice, false, reportSb);
        // Phase 1A: MultiSquadChoice + Plan (3 calls)
        currentTab = LlmTaskType.MultiSquadChoice;
        yield return RunSelfPhaseCoroutine("Task1A_多小队选择含简评", 0f, 3, LlmTaskType.MultiSquadChoice, true, reportSb);
        // Phase 1B: MultiSquadChoice Pure Short JSON (3 calls)
        yield return RunSelfPhaseCoroutine("Task1B_多小队极短纯JSON", 0f, 3, LlmTaskType.MultiSquadChoice, false, reportSb);
        // Phase 1C: 1-Token Probe + Option Permutation Test
        yield return RunSelfProbePhaseCoroutine(reportSb);
        // Phase 2: Streaming News Headlines (3 calls)
        currentTab = LlmTaskType.NewsHeadlines;
        yield return RunSelfPhaseCoroutine("Task2_流式新闻标题", 0f, 3, LlmTaskType.NewsHeadlines, false, reportSb);
        // Phase 3: Streaming Free Q&A (3 calls)
        currentTab = LlmTaskType.FreeChat;
        yield return RunSelfPhaseCoroutine("Task3_流式自由问答", 0f, 3, LlmTaskType.FreeChat, false, reportSb);

        string txtPath = Path.Combine(outDir, $"report_10b_{stamp}.txt");
        File.WriteAllText(txtPath, reportSb.ToString(), new UTF8Encoding(false));
        selfCheckReportPath = txtPath;
        selfCheckRunning = false;
        benchActive = false;
        SetActionBanner($"自测完成！报告已导出: {txtPath}");
    }

    IEnumerator RunSelfPhaseCoroutine(string phaseName, float idleSec, int calls, LlmTaskType task, bool incPlan, StringBuilder reportSb)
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
                TriggerCurrentTaskNow(applyOrders: task == LlmTaskType.MultiSquadChoice, overrideTask: task, overrideIncludePlan: incPlan);
                while (isRequestBusy)
                {
                    yield return null;
                    benchFrameDtsMs.Add(Time.unscaledDeltaTime * 1000.0);
                    benchFrameBusy.Add(true);
                }
                double settleUntil = sw.Elapsed.TotalSeconds + 0.6;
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

        SummarizeResults(benchResults, out int live, out double coldMs, out double warmMs, out _, out double ttftMs, out _, out _, out double tps, out double cached, out double validRate);
        reportSb.AppendLine($"[{phaseName}] FPS={allFps:0.0}(1%low {allLow1:0.0}) | BusyFPS={busyFps:0.0}(Drop {drop:0.1}%) | p99={allP99:0.0}ms max={Math.Max(allMax, busyMax):0.0}ms | TTFT={ttftMs:0}ms Warm={warmMs:0}ms Cold={coldMs:0}ms | {tps:0.0}t/s | Cache={cached:0}t | Valid={validRate:0}% ({live}/{benchResults.Count})");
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
        string outDir = GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, "out_10b_v2"));
        string scene = GetArg(args, "--scene", "arena").ToLowerInvariant();
        string mode = GetArg(args, "--mode", "all").ToLowerInvariant();
        string llmUrl = GetArg(args, "--llm-url", "http://127.0.0.1:18080");
        string label = GetArg(args, "--llm-label", "test");
        int vsync = int.TryParse(GetArg(args, "--vsync", "0"), out int vs) ? Mathf.Clamp(vs, 0, 1) : 0;
        int timeoutMs = int.TryParse(GetArg(args, "--timeout-ms", "18000"), out int tm) ? tm : 18000;
        int requests = int.TryParse(GetArg(args, "--requests", "3"), out int rq) ? rq : 3;
        bool captureShots = HasFlag(args, "--capture-shots");
        string mdlArg = GetArg(args, "--llm-model", null);
        if (!string.IsNullOrEmpty(mdlArg)) ModelName = mdlArg;

        Directory.CreateDirectory(outDir);
        LlmBaseUrl = llmUrl;
        BackendLabel = label;
        timeoutMsPref = timeoutMs;
        llmEnabled = !string.IsNullOrEmpty(llmUrl) && !string.Equals(llmUrl, "none", StringComparison.OrdinalIgnoreCase);
        benchActive = true;

        if (scene == "arena")
        {
            yield return RunArenaSuiteBench(outDir, label, mode, vsync, timeoutMs, requests, captureShots);
        }
        else
        {
            yield return RunHeavy500Bench(outDir, label, mode, vsync, timeoutMs, requests, captureShots);
        }

        Application.Quit(0);
    }

    IEnumerator RunArenaSuiteBench(string outDir, string label, string mode, int vsync, int timeoutMs, int requests, bool captureShots)
    {
        QualitySettings.vSyncCount = vsync;
        Application.targetFrameRate = -1;
        Application.runInBackground = true;
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return null;
        yield return null;

        IsArenaActive = true;
        SetupArenaWorld(seed: 0x10B2026u, startEngaged: false);
        TacticalSnapshot initSnap = BuildTacticalSnapshot();
        currentInspectPrompt = PromptBuilder.BuildTask1ChoicePrompt(in initSnap, includePlan: true);
        yield return new WaitForSecondsRealtime(1.2f);

        if (captureShots)
            yield return CaptureShotCoroutine(Path.Combine(outDir, $"s10b_{label}_standby.png"));

        // Run Baseline with symmetric RuleAi vs RuleAi, then reset for fair 500:500 LLM vs RuleAi test!
        if (mode == "all" || mode == "baseline")
        {
            blueMode = BlueControlMode.RuleAi;
            battleStarted = true;
            yield return RunArenaPhaseBench(outDir, $"{label}_baseline", LlmTaskType.MultiSquadChoice, false, vsync, isBaseline: true, requests: 0, captureShotPath: null);
            SetupArenaWorld(seed: 0x10B2026u, startEngaged: true);
        }

        blueMode = BlueControlMode.Llm;
        battleStarted = true;
        if (mode == "all" || mode == "choice_plan" || mode == "choice")
            yield return RunArenaPhaseBench(outDir, $"{label}_choice_plan", LlmTaskType.MultiSquadChoice, true, vsync, isBaseline: false, requests: requests,
                captureShotPath: captureShots ? Path.Combine(outDir, $"s10b_{label}_tab1.png") : null);

        if (mode == "all" || mode == "choice_pure")
            yield return RunArenaPhaseBench(outDir, $"{label}_choice_pure", LlmTaskType.MultiSquadChoice, false, vsync, isBaseline: false, requests: requests, captureShotPath: null);

        if (mode == "all" || mode == "probe")
            yield return RunArenaProbeBench(outDir, $"{label}_probe");

        if (mode == "all" || mode == "headlines" || mode == "radio")
            yield return RunArenaPhaseBench(outDir, $"{label}_headlines", LlmTaskType.NewsHeadlines, false, vsync, isBaseline: false, requests: requests,
                captureShotPath: captureShots ? Path.Combine(outDir, $"s10b_{label}_tab2.png") : null);

        if (mode == "all" || mode == "chat")
            yield return RunArenaPhaseBench(outDir, $"{label}_chat", LlmTaskType.FreeChat, false, vsync, isBaseline: false, requests: requests,
                captureShotPath: captureShots ? Path.Combine(outDir, $"s10b_{label}_tab3.png") : null);

        if (mode == "fallback_timeout" || mode == "fallback_off")
        {
            yield return RunArenaPhaseBench(outDir, label, LlmTaskType.MultiSquadChoice, true, vsync, isBaseline: false, requests: requests,
                captureShotPath: captureShots ? Path.Combine(outDir, $"s10b_{label}.png") : null);
        }
    }

    IEnumerator RunArenaPhaseBench(string outDir, string phaseLabel, LlmTaskType task, bool includePlan, int vsync, bool isBaseline, int requests, string captureShotPath)
    {
        currentTab = task;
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
                TriggerCurrentTaskNow(applyOrders: task == LlmTaskType.MultiSquadChoice, overrideTask: task, overrideIncludePlan: includePlan);
                issued++;
                nextIssueSec = sw.Elapsed.TotalSeconds + 2.5;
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
                      || sw.Elapsed.TotalSeconds >= 65.0;
            if (ready)
            {
                if (!shotDone)
                {
                    shotDone = true;
                    yield return CaptureShotCoroutine(captureShotPath);
                }
                break;
            }
        }

        SimWorld w = bootstrap?.World;
        WriteBenchJsonAndCsv(outDir, phaseLabel, "arena", task.ToString() + (includePlan ? "_plan" : ""), isBaseline, vsync, w);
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
        Debug.Log($"[Stage10B] {probeLabel}: {lastPermResult?.DetailSummary}");
    }

    IEnumerator RunHeavy500Bench(string outDir, string label, string mode, int vsync, int timeoutMs, int targetRequests, bool captureShots)
    {
        var bench9b = GetComponent<Stage9BBenchmark>() ?? gameObject.AddComponent<Stage9BBenchmark>();
        bench9b.bootstrap = bootstrap;

        LlmTaskType task = (mode == "headlines" || mode == "radio") ? LlmTaskType.NewsHeadlines : (mode == "chat" ? LlmTaskType.FreeChat : LlmTaskType.MultiSquadChoice);
        bool incPlan = mode == "choice_plan";
        bool isBaseline = targetRequests <= 0 || mode == "baseline";
        currentTab = task;
        includePlanInChoice = incPlan;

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
            externalSectorNameOverride = "CyberCity极光重压500坦";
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
                TriggerCurrentTaskNow(applyOrders: false, overrideTimeoutMs: timeoutMs, overrideTask: task, overrideIncludePlan: incPlan);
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

        SummarizeResults(benchResults, out int liveCnt, out double coldMs, out double warmMs, out double warmP95, out double avgTtft, out double avgPromptMs, out double avgPredMs, out double avgTps, out double avgCache, out double validRate);
        string sampleOut = benchResults.Count > 0 ? benchResults[benchResults.Count - 1].DisplaySummary : "";
        string lastSrc = benchResults.Count > 0 ? benchResults[benchResults.Count - 1].Source : "BASELINE";

        var jsb = new StringBuilder(1400);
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
        jsb.Append("\"\n}\n");

        File.WriteAllText(Path.Combine(outDir, $"bench10b_{label}.json"), jsb.ToString(), new UTF8Encoding(false));
        Debug.Log($"[Stage10B] {label}: FPS={allFps:0.0} (idle={idleFps:0.0} busy={busyFps:0.0} drop={dropPct:0.1}%) ttft={avgTtft:0}ms warm={warmMs:0}ms live={liveCnt}/{benchResults.Count} valid={validRate:0}%");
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
        out double validRatePct)
    {
        liveCount = 0; coldMs = 0.0; warmAvgMs = 0.0; warmP95Ms = 0.0; avgTtftMs = 0.0;
        avgPromptMs = 0.0; avgPredictMs = 0.0; avgTps = 0.0; avgCached = 0.0; validRatePct = 0.0;
        if (list == null || list.Count == 0) return;

        coldMs = list[0].WallLatencyMs;
        int validCnt = 0;
        var warmLats = new List<double>();
        double wSum = 0, ttftSum = 0, pSum = 0, prSum = 0, tpsSum = 0, cSum = 0;
        for (int i = 0; i < list.Count; i++)
        {
            var r = list[i];
            if (r.Source == "LIVE_LLM") liveCount++;
            if (r.FormatValid) validCnt++;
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
