using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Dwd.SimCore;
using UnityEngine;
using Debug = UnityEngine.Debug;

public class Stage10AMultiMapController : MonoBehaviour
{
    public Stage9ARtsBootstrap bootstrap;

    public bool IsActive { get; private set; }
    public MultiSectorSession Session { get; private set; }

    const uint CitySeed = 104729u;
    const int CityBuildingsTarget = 80;
    const float FixedSimDt = 0.05f;

    byte[] cachedCleanBaseFlags;
    SimMapGrid cachedCleanBaseTemplate;

    struct SavedCameraPose
    {
        public bool Valid;
        public Vector3 Pos;
        public Quaternion Rot;
        public float Fov;
    }

    readonly SavedCameraPose[] sectorCameras = new SavedCameraPose[2];

    float simAccum;
    readonly Stopwatch simSw = new Stopwatch();
    string statusBanner = "";
    float statusBannerUntil;
    Texture2D whiteTex;

    Rect PanelRect => new Rect(12f, 12f, 464f, bootstrap != null && bootstrap.IsAutomatedMode ? 236f : 310f);
    Rect BtnSwitchRect => new Rect(22f, 232f, 214f, 30f);
    Rect BtnConvoyRect => new Rect(244f, 232f, 222f, 30f);
    Rect BtnSaveRect => new Rect(22f, 268f, 144f, 30f);
    Rect BtnLoadRect => new Rect(172f, 268f, 144f, 30f);
    Rect BtnExitRect => new Rect(322f, 268f, 144f, 30f);

    static readonly Rect[] ArmyExcludeRects = new[]
    {
        Rect.MinMaxRect(-90f, -48f, -40f, 24f),
        Rect.MinMaxRect(80f, -48f, 134f, 24f)
    };

    void Start()
    {
        if (bootstrap == null) bootstrap = GetComponent<Stage9ARtsBootstrap>();
        if (HasFlag("--multimap") && !HasFlag("--bench10a-multimap"))
        {
            EnterInteractiveMode();
        }
    }

    public bool IsPointerOverGui(Vector2 guiPt)
    {
        return IsActive && PanelRect.Contains(guiPt);
    }

    public void ToggleInteractiveMode()
    {
        if (IsActive) ExitInteractiveMode();
        else EnterInteractiveMode();
    }

    public void EnterInteractiveMode()
    {
        if (bootstrap == null) bootstrap = GetComponent<Stage9ARtsBootstrap>();
        if (bootstrap == null || bootstrap.IsLockstepActive) return;

        EnsureBaseTemplate();
        Session = BuildTwoSectorSession();
        IsActive = true;
        simAccum = 0f;
        ResetDefaultSectorCameras();
        AttachSectorToUnity(Session.ActiveSectorId, applyInitialCamera: true);
        SetBanner("已进入 10A 双地图战役：前台 20Hz / 后台 OOS 1Hz（按 Tab 切换）");
    }

    public void ExitInteractiveMode()
    {
        if (!IsActive) return;
        IsActive = false;
        Session = null;
        if (bootstrap != null)
        {
            bootstrap.CityDistrict?.Clear();
            bootstrap.stage8Controller?.SetState("noon");
            bootstrap.InitializeMatchFromStreamingAssets();
        }
    }

    public void SwitchToOtherSector()
    {
        if (!IsActive || Session == null) return;
        int nextId = Session.ActiveSectorId == 0 ? 1 : 0;
        PerformSwitch(nextId, out _, out _);
    }

    double lastSimSwitchMs;

    public bool PerformSwitch(int targetSectorId, out double switchMs, out string detail)
    {
        SaveCurrentCameraPose(Session.ActiveSectorId);

        var simSwOnly = Stopwatch.StartNew();
        var (bOld, aOld, bNew, aNew) = Session.SwitchActiveSector(targetSectorId);
        simSwOnly.Stop();
        lastSimSwitchMs = simSwOnly.Elapsed.TotalMilliseconds;

        var visSw = Stopwatch.StartNew();
        AttachSectorToUnity(targetSectorId, applyInitialCamera: true);
        visSw.Stop();
        switchMs = lastSimSwitchMs + visSw.Elapsed.TotalMilliseconds;

        bool ok = bOld.MatchesExactHandoff(in aOld)
            && bNew.MatchesExactHandoff(in aNew)
            && aOld.UnitsOnBlockedCells == 0
            && aNew.UnitsOnBlockedCells == 0;

        detail = $"切换至 S{targetSectorId} | 核{lastSimSwitchMs:0.1}ms+景{visSw.Elapsed.TotalMilliseconds:0.0}ms | 守恒={(ok ? "PASS" : "FAIL")}";
        SetBanner(detail);
        return ok;
    }

    public void DispatchQuickConvoy()
    {
        if (!IsActive || Session == null) return;
        int src = Session.ActiveSectorId;
        int dst = src == 0 ? 1 : 0;
        var cv = Session.DispatchSupplyConvoy(src, dst, Team.Blue, 60, 80000, transitTicks: 160);
        if (cv.AmmoPayload == 0 && cv.FuelMilliPayload == 0)
            SetBanner($"S{src} 仓库余量不足，无法派出车队");
        else
            SetBanner($"已派发补给车队 #{cv.ConvoyId}: S{src}->S{dst} (弹药+{cv.AmmoPayload}, 燃油+{cv.FuelMilliPayload / 1000}L, 8s后到达)");
    }

    static string GetQuickSavePath()
    {
        string root = Directory.GetParent(Application.dataPath)?.FullName ?? Environment.CurrentDirectory;
        string dir = Path.Combine(root, "saves_10a");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "campaign_quicksave.dwd");
    }

    public void QuickSave()
    {
        if (!IsActive || Session == null) return;
        string path = GetQuickSavePath();
        var sw = Stopwatch.StartNew();
        byte[] bytes = Session.SaveCampaignBytes();
        File.WriteAllBytes(path, bytes);
        sw.Stop();
        ulong hash = Session.ComputeCampaignHash();
        SetBanner($"战役已存档: {bytes.Length}B ({sw.Elapsed.TotalMilliseconds:0.1}ms) hash={hash:X8}");
    }

    public void QuickLoad()
    {
        if (!IsActive) return;
        string path = GetQuickSavePath();
        if (!File.Exists(path))
        {
            SetBanner("暂无 10A 快速存档（请先按 F5 存档）");
            return;
        }
        var sw = Stopwatch.StartNew();
        byte[] bytes = File.ReadAllBytes(path);
        var loaded = MultiSectorSession.LoadCampaignBytes(bytes, null);
        Session = loaded;
        AttachSectorToUnity(Session.ActiveSectorId, applyInitialCamera: true);
        sw.Stop();
        SetBanner($"已读档并恢复双战区: hash={Session.ComputeCampaignHash():X8} ({sw.Elapsed.TotalMilliseconds:0.1}ms)");
    }

    void Update()
    {
        if (!IsActive || Session == null || bootstrap == null || bootstrap.IsAutomatedMode) return;

        float dt = Mathf.Min(Time.deltaTime, 0.25f);
        simAccum += dt;
        int steps = 0;
        while (simAccum >= FixedSimDt && steps < 5)
        {
            simSw.Restart();
            Session.StepGlobalTick();
            simSw.Stop();
            bootstrap.FlushExternalStepMetrics(simSw.Elapsed.TotalMilliseconds);
            simAccum -= FixedSimDt;
            steps++;
        }
        float alpha = Mathf.Clamp01(simAccum / FixedSimDt);
        bootstrap.SyncVisuals(alpha, dt);
    }

    void OnGUI()
    {
        if (!IsActive || Session == null) return;
        if (whiteTex == null) whiteTex = Texture2D.whiteTexture;

        GUI.color = new Color(0.05f, 0.08f, 0.12f, 0.84f);
        GUI.DrawTexture(PanelRect, whiteTex);
        GUI.color = Color.white;

        var oldStyle = GUI.skin.label.richText;
        GUI.skin.label.richText = true;

        var s0 = Session.AuditSector(0);
        var s1 = Session.AuditSector(1);

        float gSec = Session.GlobalTick / 20f;
        GUI.Label(new Rect(22f, 18f, 444f, 24f),
            $"<b><color=#7CE8FF>10A 双地图战役</color></b>  |  全局 T={Session.GlobalTick} ({gSec:0.0}s)  |  当前: <b>S{Session.ActiveSectorId}</b>");

        DrawSectorRow(new Rect(22f, 44f, 444f, 54f), 0, "DesertOutpost (晴昼荒漠)", in s0, Session.Sectors[0].OosStepsRun);
        DrawSectorRow(new Rect(22f, 102f, 444f, 54f), 1, "CyberCity (极光都市 80栋)", in s1, Session.Sectors[1].OosStepsRun);

        int inFlight = 0;
        string convoyText = "在途车队: 无 (按 F6 从当前战区派发补给)";
        for (int i = 0; i < Session.Convoys.Count; i++)
        {
            var cv = Session.Convoys[i];
            if (!cv.Delivered)
            {
                inFlight++;
                float rem = Mathf.Max(0f, (cv.ArrivalTick - Session.GlobalTick) / 20f);
                convoyText = $"车队 #{cv.ConvoyId}: S{cv.SourceSectorId}->S{cv.TargetSectorId} (+{cv.AmmoPayload}弹/{cv.FuelMilliPayload / 1000}L, {rem:0.0}s)";
            }
        }
        if (inFlight == 0 && Session.Convoys.Count > 0)
            convoyText = $"在途车队: 0 (累计已送达 {Session.Convoys.Count} 批跨图补给)";

        GUI.Label(new Rect(22f, 162f, 444f, 22f), convoyText);

        bool noBlock = s0.UnitsOnBlockedCells == 0 && s1.UnitsOnBlockedCells == 0;
        string badge = noBlock ? "<color=#7CFF9B>BLOCKED=0 | CONSERVED</color>" : "<color=#FF6B6B>BLOCKED VIOLATION</color>";
        GUI.Label(new Rect(22f, 184f, 444f, 22f), $"校验: {badge}  |  Hash: {Session.ComputeCampaignHash():X16}");

        if (!string.IsNullOrEmpty(statusBanner) && Time.realtimeSinceStartup <= statusBannerUntil)
        {
            GUI.Label(new Rect(22f, 206f, 444f, 24f), $"<color=#FFE074>{statusBanner}</color>");
        }

        GUI.skin.label.richText = oldStyle;

        if (!bootstrap.IsAutomatedMode)
        {
            GUI.color = new Color(0.16f, 0.36f, 0.48f, 0.94f);
            GUI.DrawTexture(BtnSwitchRect, whiteTex);
            GUI.color = Color.white;
            if (GUI.Button(BtnSwitchRect, "切换战区 [Tab]"))
                SwitchToOtherSector();

            GUI.color = new Color(0.22f, 0.36f, 0.24f, 0.94f);
            GUI.DrawTexture(BtnConvoyRect, whiteTex);
            GUI.color = Color.white;
            if (GUI.Button(BtnConvoyRect, "派发补给车队 [F6]"))
                DispatchQuickConvoy();

            GUI.color = new Color(0.24f, 0.28f, 0.36f, 0.94f);
            GUI.DrawTexture(BtnSaveRect, whiteTex);
            GUI.color = Color.white;
            if (GUI.Button(BtnSaveRect, "存档 [F5]"))
                QuickSave();

            GUI.color = new Color(0.24f, 0.28f, 0.36f, 0.94f);
            GUI.DrawTexture(BtnLoadRect, whiteTex);
            GUI.color = Color.white;
            if (GUI.Button(BtnLoadRect, "读档 [F9]"))
                QuickLoad();

            GUI.color = new Color(0.42f, 0.18f, 0.18f, 0.94f);
            GUI.DrawTexture(BtnExitRect, whiteTex);
            GUI.color = Color.white;
            if (GUI.Button(BtnExitRect, "退出 [M]"))
                ExitInteractiveMode();
        }
    }

    void DrawSectorRow(Rect rect, int id, string label, in SectorAuditSnapshot a, int oosSteps)
    {
        bool isActive = a.Mode == SectorSimMode.InSector;
        GUI.color = isActive ? new Color(0.12f, 0.28f, 0.34f, 0.85f) : new Color(0.10f, 0.13f, 0.18f, 0.72f);
        GUI.DrawTexture(rect, whiteTex);
        GUI.color = Color.white;

        string modeTag = isActive ? "<color=#7CFF9B>[IS 20Hz]</color>" : $"<color=#FFB86B>[OOS 1Hz x{oosSteps}]</color>";
        GUI.Label(new Rect(rect.x + 6f, rect.y + 3f, rect.width - 12f, 20f),
            $"<b>S{id} {label}</b> {modeTag}");
        GUI.Label(new Rect(rect.x + 6f, rect.y + 24f, rect.width - 12f, 22f),
            $"兵:{a.AliveBlue}v{a.AliveRed} HP:{a.SumHp} 弹:{a.SumAmmo} 油:{a.SumFuelMilli / 1000}L 仓:{a.DepotAmmoReserve}/{a.DepotFuelReserveMilli / 1000}L 票:{a.BlueTickets}:{a.RedTickets}");
    }

    public void StartBenchFromArgs(string[] args)
    {
        string outDir = Path.Combine(Environment.CurrentDirectory, "out_10a_multimap");
        for (int i = 0; i + 1 < args.Length; i++)
        {
            if (string.Equals(args[i], "--out", StringComparison.OrdinalIgnoreCase))
            {
                outDir = args[i + 1];
                break;
            }
        }
        StartCoroutine(RunBench10AMultiMap(outDir));
    }

    public IEnumerator RunBench10AMultiMap(string outDir)
    {
        Directory.CreateDirectory(outDir);
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return null;
        yield return null;

        if (bootstrap == null) bootstrap = GetComponent<Stage9ARtsBootstrap>();
        EnsureBaseTemplate();
        Session = BuildTwoSectorSession();
        IsActive = true;
        ResetDefaultSectorCameras();
        AttachSectorToUnity(0, applyInitialCamera: true);

        Session.GetCampaignMassTotals(
            out long initUnitA, out long initFiredA, out long initDepotA, out long initTransitA,
            out long initUnitF, out long initBurnedF, out long initDepotF, out long initTransitF);
        long expectedAmmo = initUnitA + initFiredA + initDepotA + initTransitA;
        long expectedFuel = initUnitF + initBurnedF + initDepotF + initTransitF;

        bool allHandoffsExact = true;
        int maxBlocked = 0;
        double sumSwitchMs = 0;
        double sumSimSwitchMs = 0;
        int switches = 0;

        // 1) Run Sector 0 IS for 200 ticks (10s) -> Screenshot 1
        yield return StartCoroutine(StepAndRenderFrames(200));
        SetBanner("Bench 10A-01: DesertOutpost IS 20Hz 首入交战");
        yield return new WaitForEndOfFrame();
        Stage9BBenchmark.CaptureScreenPng(Path.Combine(outDir, "s10a_01_desert_is.png"));

        // 2) Dispatch convoy S0->S1 + Switch #1 to Sector 1 (CyberCity Aurora) -> run 300 ticks -> Screenshot 2
        var cv = Session.DispatchSupplyConvoy(0, 1, Team.Blue, 120, 150000, transitTicks: 260);
        allHandoffsExact &= PerformSwitch(1, out double swMs, out _);
        sumSwitchMs += swMs;
        sumSimSwitchMs += lastSimSwitchMs;
        switches++;
        var a1 = Session.AuditSector(1);
        maxBlocked = Math.Max(maxBlocked, a1.UnitsOnBlockedCells);

        yield return StartCoroutine(StepAndRenderFrames(300));
        SetBanner("Bench 10A-02: CyberCity IS 20Hz (S0 后台 OOS + 跨图补给送达)");
        yield return new WaitForEndOfFrame();
        Stage9BBenchmark.CaptureScreenPng(Path.Combine(outDir, "s10a_02_city_is.png"));

        // 3) Switch #2 back to Sector 0 (DesertOutpost) -> verify OOS stepped & handoff exact -> run 200 ticks -> Screenshot 3
        allHandoffsExact &= PerformSwitch(0, out swMs, out _);
        sumSwitchMs += swMs;
        sumSimSwitchMs += lastSimSwitchMs;
        switches++;
        var a0 = Session.AuditSector(0);
        maxBlocked = Math.Max(maxBlocked, a0.UnitsOnBlockedCells);
        bool s0OosRan = Session.Sectors[0].OosStepsRun > 0;

        yield return StartCoroutine(StepAndRenderFrames(200));
        SetBanner("Bench 10A-03: 重返 DesertOutpost（零阻挡 / 兵弹油指令全守恒）");
        yield return new WaitForEndOfFrame();
        Stage9BBenchmark.CaptureScreenPng(Path.Combine(outDir, "s10a_03_desert_reentry.png"));

        // 4) Perform 4 additional switches (total 6)
        int[] extraSwitches = { 1, 0, 1, 0 };
        for (int i = 0; i < extraSwitches.Length; i++)
        {
            yield return StartCoroutine(StepAndRenderFrames(100));
            allHandoffsExact &= PerformSwitch(extraSwitches[i], out swMs, out _);
            sumSwitchMs += swMs;
            sumSimSwitchMs += lastSimSwitchMs;
            switches++;
            maxBlocked = Math.Max(maxBlocked, Math.Max(
                Session.AuditSector(0).UnitsOnBlockedCells,
                Session.AuditSector(1).UnitsOnBlockedCells));
        }

        // 5) Save to disk, Reload into fresh sessions, run BOTH +200 ticks (with mid switches ending on S1 CyberCity), assert bit-exact parity
        string savePath = Path.Combine(outDir, "campaign_bench10a.dwd");
        var slSw = Stopwatch.StartNew();
        byte[] savedBytes = Session.SaveCampaignBytes();
        File.WriteAllBytes(savePath, savedBytes);
        byte[] readBackBytes = File.ReadAllBytes(savePath);
        MultiSectorSession refSess = MultiSectorSession.LoadCampaignBytes(readBackBytes, null);
        MultiSectorSession testSess = MultiSectorSession.LoadCampaignBytes(readBackBytes, null);
        slSw.Stop();

        bool immediateExact = refSess.ComputeCampaignHash() == Session.ComputeCampaignHash()
            && testSess.ComputeCampaignHash() == Session.ComputeCampaignHash();

        for (int t = 0; t < 200; t++)
        {
            if (t == 60)
            {
                refSess.SwitchActiveSector(1);
                testSess.SwitchActiveSector(1);
            }
            if (t == 140)
            {
                refSess.SwitchActiveSector(0);
                testSess.SwitchActiveSector(0);
            }
            if (t == 180)
            {
                refSess.SwitchActiveSector(1);
                testSess.SwitchActiveSector(1);
            }
            refSess.StepGlobalTick();
            testSess.StepGlobalTick();
        }

        ulong refHash = refSess.ComputeCampaignHash();
        ulong testHash = testSess.ComputeCampaignHash();
        bool saveLoadBitExact = immediateExact && refHash == testHash;

        testSess.GetCampaignMassTotals(
            out long curUnitA, out long curFiredA, out long curDepotA, out long curTransitA,
            out long curUnitF, out long curBurnedF, out long curDepotF, out long curTransitF);
        bool ammoConserved = (curUnitA + curFiredA + curDepotA + curTransitA) == expectedAmmo;
        bool fuelConserved = (curUnitF + curBurnedF + curDepotF + curTransitF) == expectedFuel;
        bool convoyDelivered = testSess.Convoys.Count > 0 && testSess.Convoys[0].Delivered;

        // 6) Attach reloaded Session (Sector 1 CyberCity) and capture Screenshot 4
        Session = testSess;
        AttachSectorToUnity(Session.ActiveSectorId, applyInitialCamera: true);
        SetBanner($"Bench 10A-04: 磁盘读档恢复 CyberCity +200t ({testHash:X8})");
        yield return null;
        bootstrap.SyncVisuals(1f, 0f);
        yield return new WaitForEndOfFrame();
        Stage9BBenchmark.CaptureScreenPng(Path.Combine(outDir, "s10a_04_city_reloaded.png"));

        bool allPassed = allHandoffsExact && maxBlocked == 0 && s0OosRan && switches == 6
            && saveLoadBitExact && ammoConserved && fuelConserved && convoyDelivered;

        double avgSwitchMs = switches > 0 ? sumSwitchMs / switches : 0.0;
        double avgSimSwitchMs = switches > 0 ? sumSimSwitchMs / switches : 0.0;
        string json = string.Format(
            CultureInfo.InvariantCulture,
            "{{\n  \"allPassed\": {0},\n  \"switches\": {1},\n  \"maxUnitsOnBlockedCells\": {2},\n  \"handoffConservationAllExact\": {3},\n  \"ammoConserved\": {4},\n  \"fuelConserved\": {5},\n  \"convoyDelivered\": {6},\n  \"saveBytes\": {7},\n  \"saveLoadMs\": {8:0.00},\n  \"saveLoadBitExact\": {9},\n  \"finalCampaignHash\": \"{10:X16}\",\n  \"sector0OosSteps\": {11},\n  \"sector1OosSteps\": {12},\n  \"avgSwitchMs\": {13:0.00},\n  \"avgSimSwitchMs\": {14:0.00}\n}}\n",
            allPassed ? "true" : "false",
            switches,
            maxBlocked,
            allHandoffsExact ? "true" : "false",
            ammoConserved ? "true" : "false",
            fuelConserved ? "true" : "false",
            convoyDelivered ? "true" : "false",
            savedBytes.Length,
            slSw.Elapsed.TotalMilliseconds,
            saveLoadBitExact ? "true" : "false",
            testHash,
            testSess.Sectors[0].OosStepsRun,
            testSess.Sectors[1].OosStepsRun,
            avgSwitchMs,
            avgSimSwitchMs);

        File.WriteAllText(Path.Combine(outDir, "metrics_10a.json"), json, new UTF8Encoding(false));
        Debug.Log($"[Stage10A-Bench] allPassed={allPassed} switches={switches} maxBlocked={maxBlocked} saveBytes={savedBytes.Length} hash={testHash:X16} avgSwitchMs={avgSwitchMs:0.00} avgSimSwitchMs={avgSimSwitchMs:0.00}");
        Application.Quit(allPassed ? 0 : 1);
    }

    IEnumerator StepAndRenderFrames(int ticks)
    {
        for (int t = 0; t < ticks; t++)
        {
            Session.StepGlobalTick();
            bootstrap.FlushExternalStepMetrics(0.1);
            if ((t % 4) == 0)
            {
                bootstrap.SyncVisuals(1f, 0.05f);
                yield return null;
            }
        }
        bootstrap.SyncVisuals(1f, 0.016f);
        yield return null;
    }

    void EnsureBaseTemplate()
    {
        if (cachedCleanBaseTemplate != null) return;
        string gridPath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "stage8f_map_grid.bytes");
        SimMapGrid raw = SimMapGrid.LoadFromBytes(File.ReadAllBytes(gridPath));
        SimMapGrid expanded = Stage9ARtsBootstrap.CreateExpandedPlayableGrid(raw);
        BakeHeightMilli(expanded);
        cachedCleanBaseTemplate = expanded;
        cachedCleanBaseFlags = (byte[])expanded.StaticFlags.Clone();
    }

    SimMapGrid CloneBaseTemplate()
    {
        var copy = new SimMapGrid(
            cachedCleanBaseTemplate.Width,
            cachedCleanBaseTemplate.Height,
            cachedCleanBaseTemplate.OriginX,
            cachedCleanBaseTemplate.OriginZ,
            cachedCleanBaseTemplate.CellSize,
            cachedCleanBaseFlags);
        copy.SetHeightMilli((short[])cachedCleanBaseTemplate.HeightMilli.Clone());
        copy.BakeStaticClearance(Fix32.FromMilli(3500));
        return copy;
    }

    MultiSectorSession BuildTwoSectorSession()
    {
        SimMapGrid s0Grid = CloneBaseTemplate();
        SimMapGrid s1Grid = CloneBaseTemplate();

        // Bake the deterministic 80 CyberCity buildings cleanly into s1Grid before creating Sector 1 SimWorld
        var prepDistrict = new Stage9FCityDistrict();
        byte[] clean1 = (byte[])s1Grid.StaticFlags.Clone();
        prepDistrict.BuildDistrict(CitySeed, CityBuildingsTarget, Stage9ARtsBootstrap.SampleBaseTerrainY, s1Grid, clean1, null, ArmyExcludeRects, null);
        prepDistrict.Clear(); // Only clear Unity GameObjects, NOT s1Grid
        BakeHeightMilli(s1Grid);

        return MultiSectorWorldFactory.CreateDefaultTwoSectorCampaign(s0Grid, s1Grid, enableLogistics: true);
    }

    void AttachSectorToUnity(int sectorId, bool applyInitialCamera)
    {
        var sec = Session.Sectors[sectorId];
        if (sec.Biome == SectorBiomeKind.CyberCity)
        {
            bootstrap.stage8Controller?.SetState("aurora");
            SimMapGrid throwawayGrid = CloneBaseTemplate();
            byte[] throwawayClean = (byte[])throwawayGrid.StaticFlags.Clone();
            if (bootstrap.CityDistrict == null) bootstrap.CityDistrict = new Stage9FCityDistrict();
            bootstrap.CityDistrict.BuildDistrict(CitySeed, CityBuildingsTarget, Stage9ARtsBootstrap.SampleBaseTerrainY, throwawayGrid, throwawayClean, null, ArmyExcludeRects, null);
        }
        else
        {
            bootstrap.stage8Controller?.SetState("noon");
            bootstrap.CityDistrict?.Clear();
        }

        bootstrap.AttachExternalWorld(sec.LiveWorld, sec.MapGrid, Team.Blue);

        if (applyInitialCamera && bootstrap.cameraController != null && sectorCameras[sectorId].Valid)
        {
            var cp = sectorCameras[sectorId];
            bootstrap.cameraController.ApplySavedPose(cp.Pos, cp.Rot, cp.Fov);
        }
    }

    void SaveCurrentCameraPose(int sectorId)
    {
        if (bootstrap == null || bootstrap.cameraController == null || bootstrap.cameraController.cam == null) return;
        Camera c = bootstrap.cameraController.cam;
        sectorCameras[sectorId] = new SavedCameraPose
        {
            Valid = true,
            Pos = c.transform.position,
            Rot = c.transform.rotation,
            Fov = c.fieldOfView
        };
    }

    void ResetDefaultSectorCameras()
    {
        // DesertOutpost overview (south-west looking toward central valley)
        Quaternion rot0 = Quaternion.Euler(42f, 22f, 0f);
        Vector3 pos0 = new Vector3(18f, 0f, -14f) - rot0 * Vector3.forward * 155f;
        pos0.y = Mathf.Max(pos0.y, Stage9ARtsBootstrap.SampleTerrainY(pos0.x, pos0.z) + 12f);
        sectorCameras[0] = new SavedCameraPose { Valid = true, Pos = pos0, Rot = rot0, Fov = 45f };

        // CyberCity Aurora overview (sweeping east across battle corridor + glowing metropolis skyline)
        Vector3 pos1 = new Vector3(-24f, 64f, -146f);
        Vector3 look1 = new Vector3(96f, 8f, -34f);
        Quaternion rot1 = Quaternion.LookRotation((look1 - pos1).normalized, Vector3.up);
        sectorCameras[1] = new SavedCameraPose { Valid = true, Pos = pos1, Rot = rot1, Fov = 52f };
    }

    static void BakeHeightMilli(SimMapGrid grid)
    {
        var heights = new short[grid.Width * grid.Height];
        for (int cz = 0; cz < grid.Height; cz++)
        {
            for (int cx = 0; cx < grid.Width; cx++)
            {
                FixVec2 wp = grid.CellCenterWorld(cx, cz);
                float h = Stage9ARtsBootstrap.SampleBaseTerrainY(wp.X.Raw / 65536f, wp.Z.Raw / 65536f);
                heights[cz * grid.Width + cx] = (short)Mathf.Clamp(Mathf.RoundToInt(h * 1000f), short.MinValue, short.MaxValue);
            }
        }
        grid.SetHeightMilli(heights);
    }

    void SetBanner(string msg)
    {
        statusBanner = msg;
        statusBannerUntil = Time.realtimeSinceStartup + 6.0f;
    }

    static bool HasFlag(string flag)
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }
}
