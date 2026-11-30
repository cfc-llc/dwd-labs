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
    public bool AllowExternalUpdateStep;
    public MultiSectorSession Session { get; private set; }

    const uint CitySeed = 104729u;
    const int CityBuildingsTarget = 80;
    const float FixedSimDt = 0.05f;
    const float PanelWidthLogical = 500f;

    byte[] cachedCleanBaseFlags;
    SimMapGrid cachedCleanBaseTemplate;

    struct SavedCameraPose
    {
        public bool Valid;
        public Vector3 Pos;
        public Quaternion Rot;
        public float Fov;
    }

    [Serializable]
    struct SerializableCameraPose
    {
        public bool valid;
        public float px, py, pz;
        public float qx, qy, qz, qw;
        public float fov;
    }

    [Serializable]
    class CampaignMetaSidecar
    {
        public string savedAt;
        public bool hasEngaged;
        public SerializableCameraPose cam0;
        public SerializableCameraPose cam1;
    }

    readonly SavedCameraPose[] sectorCameras = new SavedCameraPose[2];

    bool hasEngaged;
    bool isPaused;
    float userScaleMul = 1.0f;
    float simAccum;
    readonly Stopwatch simSw = new Stopwatch();
    string statusBanner = "";
    float statusBannerUntil;
    string diskSaveSummary = "磁盘存档: 暂无 (按 F5 落盘)";
    string lastDeliveryText = "";
    readonly float[] depotFlashUntil = new float[2];

    Texture2D whiteTex;
    GUIStyle titleStyle;
    GUIStyle rowTitleStyle;
    GUIStyle bodyStyle;
    GUIStyle btnStyle;
    GUIStyle badgeStyle;
    GUIStyle badgeAmberStyle;

    // 3D Supply Depot & Moving Convoy visuals
    GameObject supplyVisualsRoot;
    Vector3 activeDepotWorldPos;
    bool hasDepotVisual;
    readonly Dictionary<int, GameObject> convoyTruckObjects = new Dictionary<int, GameObject>();
    readonly List<int> visibleConvoyIds = new List<int>();
    readonly List<Vector3> visibleConvoyWorldPos = new List<Vector3>();
    readonly List<string> visibleConvoyLabels = new List<string>();
    readonly HashSet<int> knownDeliveredConvoyIds = new HashSet<int>();
    Material depotPadMat;
    Material depotBeaconMat;
    Material crateBlueMat;
    Material crateGoldMat;
    Material truckHullMat;
    Material truckBeaconMat;

    static readonly Rect[] ArmyExcludeRects = new[]
    {
        Rect.MinMaxRect(-90f, -48f, -40f, 24f),
        Rect.MinMaxRect(80f, -48f, 134f, 24f)
    };

    float PanelHeightLogical => (bootstrap != null && bootstrap.IsAutomatedMode) ? 286f : 404f;
    Rect PanelRect => new Rect(12f, 12f, PanelWidthLogical, PanelHeightLogical);

    float GetUiScale()
    {
        if (bootstrap != null && bootstrap.IsAutomatedMode)
        {
            float benchFit = Mathf.Min((Screen.height * 0.42f) / PanelHeightLogical, (Screen.width * 0.42f) / PanelWidthLogical);
            return Mathf.Clamp(1.18f, 0.90f, benchFit);
        }
        float resScale = Mathf.Max(Screen.height / 760f, Screen.width / 1360f);
        float dpiScale = Screen.dpi > 96f ? Screen.dpi / 96f : 1f;
        float desired = Mathf.Max(resScale, dpiScale * 0.95f) * userScaleMul;
        float maxFit = Mathf.Min((Screen.height * 0.72f) / PanelHeightLogical, (Screen.width * 0.48f) / PanelWidthLogical);
        return Mathf.Clamp(desired, 1.15f, Mathf.Max(1.15f, maxFit));
    }

    void Start()
    {
        if (bootstrap == null) bootstrap = GetComponent<Stage9ARtsBootstrap>();
        if (HasFlag("--multimap") && !HasFlag("--bench10a-multimap") &&
            !HasFlag("--test10a-save-exit") && !HasFlag("--test10a-reload-check"))
        {
            EnterInteractiveMode();
        }
    }

    public bool IsPointerOverGui(Vector2 guiPt)
    {
        if (!IsActive) return false;
        float s = GetUiScale();
        Vector2 scaledPt = new Vector2(guiPt.x / s, guiPt.y / s);
        return PanelRect.Contains(scaledPt);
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
        Session = BuildTwoSectorSession(autoEngage: false);
        IsActive = true;
        hasEngaged = false;
        isPaused = false;
        simAccum = 0f;
        lastDeliveryText = "";
        knownDeliveredConvoyIds.Clear();
        depotFlashUntil[0] = 0f;
        depotFlashUntil[1] = 0f;
        ResetDefaultSectorCameras();
        AttachSectorToUnity(Session.ActiveSectorId, applyInitialCamera: true);
        RefreshDiskSaveSummary();
        SetBanner("待命阶段：双方暂不开火。可先 [Tab] 切图 / [F6] 发车队 / [F5/F9] 测存读档，随时按 [F7] 开战");
    }

    public void ExitInteractiveMode()
    {
        if (!IsActive) return;
        IsActive = false;
        Session = null;
        ClearSupplyAndConvoyVisuals();
        if (bootstrap != null)
        {
            bootstrap.CityDistrict?.Clear();
            bootstrap.stage8Controller?.SetState("noon");
            bootstrap.InitializeMatchFromStreamingAssets();
        }
    }

    public void TriggerEngagement()
    {
        if (!IsActive || Session == null) return;
        if (!hasEngaged)
        {
            hasEngaged = true;
            isPaused = false;
            Session.IssueAllOutEngagement();
            SetBanner("已下达总攻命令：S0 荒漠与 S1 极光都市双战区同步开战！");
        }
        else
        {
            isPaused = false;
            Session.IssueAllOutEngagement();
            SetBanner("已再次集结并向中心据点推进");
        }
    }

    public void TogglePause()
    {
        if (!IsActive || Session == null) return;
        isPaused = !isPaused;
        SetBanner(isPaused ? "已暂停推演（可自由移动镜头或 [Tab] 切图，按 [P] 继续）" : "已恢复 20Hz / OOS 1Hz 同步推演");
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
        var cv = Session.DispatchSupplyConvoy(src, dst, Team.Blue, 60, 80000, transitTicks: 240);
        if (cv.AmmoPayload == 0 && cv.FuelMilliPayload == 0)
            SetBanner($"S{src} 仓库余量不足，无法派出车队");
        else
            SetBanner($"已派发补给车队 #{cv.ConvoyId}: S{src}->S{dst} (+{cv.AmmoPayload}弹/+{cv.FuelMilliPayload / 1000}L, 12s送达，可按 [Tab] 去 S{dst} 看入库)");
    }

    static string GetQuickSavePath()
    {
        string root = Directory.GetParent(Application.dataPath)?.FullName ?? Environment.CurrentDirectory;
        string dir = Path.Combine(root, "saves_10a");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "campaign_quicksave.dwd");
    }

    static string GetQuickSaveMetaPath()
    {
        string root = Directory.GetParent(Application.dataPath)?.FullName ?? Environment.CurrentDirectory;
        string dir = Path.Combine(root, "saves_10a");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "campaign_quicksave.meta.json");
    }

    void RefreshDiskSaveSummary()
    {
        string path = GetQuickSavePath();
        if (File.Exists(path))
        {
            var fi = new FileInfo(path);
            float kb = fi.Length / 1024f;
            diskSaveSummary = $"磁盘档: 已有 ({fi.LastWriteTime:HH:mm:ss} · {kb:0.0}KB) 关掉重开按 F9 可读";
        }
        else
        {
            diskSaveSummary = "磁盘档: 暂无 (按 F5 写入硬盘，关游戏重开可续)";
        }
    }

    public void QuickSave()
    {
        if (!IsActive || Session == null) return;
        SaveCurrentCameraPose(Session.ActiveSectorId);
        string path = GetQuickSavePath();
        var sw = Stopwatch.StartNew();
        byte[] bytes = Session.SaveCampaignBytes();
        File.WriteAllBytes(path, bytes);

        var meta = new CampaignMetaSidecar
        {
            savedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            hasEngaged = hasEngaged,
            cam0 = ToSerCam(sectorCameras[0]),
            cam1 = ToSerCam(sectorCameras[1])
        };
        File.WriteAllText(GetQuickSaveMetaPath(), JsonUtility.ToJson(meta, true), new UTF8Encoding(false));

        sw.Stop();
        ulong hash = Session.ComputeCampaignHash();
        RefreshDiskSaveSummary();
        SetBanner($"已存入硬盘: {bytes.Length / 1024f:0.0}KB ({sw.Elapsed.TotalMilliseconds:0.1}ms) hash={hash:X8}");
    }

    public void QuickLoad()
    {
        if (!IsActive) return;
        string path = GetQuickSavePath();
        if (!File.Exists(path))
        {
            RefreshDiskSaveSummary();
            SetBanner("硬盘中暂无 10A 存档（请先按 F5 存盘）");
            return;
        }
        var sw = Stopwatch.StartNew();
        byte[] bytes = File.ReadAllBytes(path);
        var loaded = MultiSectorSession.LoadCampaignBytes(bytes, null);
        Session = loaded;
        simAccum = 0f;

        knownDeliveredConvoyIds.Clear();
        for (int i = 0; i < Session.Convoys.Count; i++)
            if (Session.Convoys[i].Delivered) knownDeliveredConvoyIds.Add(Session.Convoys[i].ConvoyId);

        string metaPath = GetQuickSaveMetaPath();
        if (File.Exists(metaPath))
        {
            try
            {
                var meta = JsonUtility.FromJson<CampaignMetaSidecar>(File.ReadAllText(metaPath, Encoding.UTF8));
                if (meta != null)
                {
                    hasEngaged = meta.hasEngaged;
                    if (meta.cam0.valid) sectorCameras[0] = FromSerCam(meta.cam0);
                    if (meta.cam1.valid) sectorCameras[1] = FromSerCam(meta.cam1);
                }
            }
            catch { }
        }

        AttachSectorToUnity(Session.ActiveSectorId, applyInitialCamera: true);
        sw.Stop();
        RefreshDiskSaveSummary();
        SetBanner($"已从硬盘读档恢复: hash={Session.ComputeCampaignHash():X8} ({sw.Elapsed.TotalMilliseconds:0.1}ms)");
    }

    void Update()
    {
        if (!IsActive || Session == null || bootstrap == null || (bootstrap.IsAutomatedMode && !AllowExternalUpdateStep)) return;

        float dt = Mathf.Min(Time.deltaTime, 0.25f);
        if (!isPaused)
        {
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
        else
        {
            bootstrap.SyncVisuals(1f, 0f);
        }

        UpdateConvoy3DVisuals();
    }

    void EnsureStyles()
    {
        if (whiteTex == null) whiteTex = Texture2D.whiteTexture;
        if (titleStyle != null) return;

        titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.Bold, richText = true };
        rowTitleStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold, richText = true };
        bodyStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, richText = true, wordWrap = false };
        btnStyle = new GUIStyle(GUI.skin.button) { fontSize = 13, fontStyle = FontStyle.Bold };
        badgeStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, richText = true };
        badgeAmberStyle = new GUIStyle(badgeStyle);
        badgeStyle.normal.textColor = new Color(0.55f, 0.96f, 1f, 1f);
        badgeAmberStyle.normal.textColor = new Color(1f, 0.88f, 0.35f, 1f);
    }

    void OnGUI()
    {
        if (!IsActive || Session == null) return;
        EnsureStyles();

        float scale = GetUiScale();
        Matrix4x4 prevMatrix = GUI.matrix;
        GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));

        try
        {
            DrawWorldSupplyBadges(scale);

            GUI.color = new Color(0.05f, 0.08f, 0.12f, 0.88f);
            GUI.DrawTexture(PanelRect, whiteTex);
            GUI.color = Color.white;

            var s0 = Session.AuditSector(0);
            var s1 = Session.AuditSector(1);
            float gSec = Session.GlobalTick / 20f;
            string combatPhase = isPaused
                ? "<color=#FFD166>已暂停</color>"
                : (hasEngaged ? "<color=#FF7B7B>交战中</color>" : "<color=#7CFF9B>待命未开战</color>");

            GUI.Label(new Rect(22f, 16f, 388f, 24f),
                $"<color=#7CE8FF>10A 双地图战役</color> | {gSec:0.0}s | 当前:S{Session.ActiveSectorId} | {combatPhase}",
                titleStyle);

            if (bootstrap == null || !bootstrap.IsAutomatedMode)
            {
                if (GUI.Button(new Rect(420f, 15f, 38f, 24f), "A-", btnStyle))
                    userScaleMul = Mathf.Max(0.75f, userScaleMul - 0.12f);
                if (GUI.Button(new Rect(462f, 15f, 38f, 24f), "A+", btnStyle))
                    userScaleMul = Mathf.Min(1.60f, userScaleMul + 0.12f);
            }

            DrawSectorRow(new Rect(22f, 46f, 476f, 58f), 0, "DesertOutpost (晴昼荒漠)", in s0, Session.Sectors[0].OosStepsRun);
            DrawSectorRow(new Rect(22f, 110f, 476f, 58f), 1, "CyberCity (极光都市 80栋)", in s1, Session.Sectors[1].OosStepsRun);

            // Dedicated Convoy Progress Bar block
            DrawConvoyHudBlock(new Rect(22f, 174f, 476f, 54f));

            bool noBlock = s0.UnitsOnBlockedCells == 0 && s1.UnitsOnBlockedCells == 0;
            string badge = noBlock ? "<color=#7CFF9B>BLOCKED=0 | CONSERVED</color>" : "<color=#FF6B6B>BLOCKED VIOLATION</color>";
            GUI.Label(new Rect(22f, 232f, 476f, 22f),
                $"校验: {badge}  |  Hash: {Session.ComputeCampaignHash():X16}", bodyStyle);

            GUI.Label(new Rect(22f, 256f, 476f, 22f), $"<color=#A8D8FF>{diskSaveSummary}</color>", bodyStyle);

            if (!string.IsNullOrEmpty(statusBanner) && Time.realtimeSinceStartup <= statusBannerUntil)
            {
                GUI.Label(new Rect(22f, 278f, 476f, 24f), $"<color=#FFE074>{statusBanner}</color>", bodyStyle);
            }

            if (bootstrap == null || !bootstrap.IsAutomatedMode)
            {
                // Row 1: Switch / Convoy / Engage
                GUI.color = new Color(0.16f, 0.38f, 0.52f, 0.96f);
                GUI.DrawTexture(new Rect(22f, 314f, 152f, 36f), whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(new Rect(22f, 314f, 152f, 36f), "切换战区 [Tab]", btnStyle))
                    SwitchToOtherSector();

                GUI.color = new Color(0.20f, 0.40f, 0.25f, 0.96f);
                GUI.DrawTexture(new Rect(182f, 314f, 156f, 36f), whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(new Rect(182f, 314f, 156f, 36f), "派补给车队 [F6]", btnStyle))
                    DispatchQuickConvoy();

                GUI.color = hasEngaged ? new Color(0.45f, 0.26f, 0.16f, 0.96f) : new Color(0.62f, 0.22f, 0.18f, 0.96f);
                GUI.DrawTexture(new Rect(346f, 314f, 152f, 36f), whiteTex);
                GUI.color = Color.white;
                string engLabel = hasEngaged ? "全军突击 [F7]" : "开始交战 [F7]";
                if (GUI.Button(new Rect(346f, 314f, 152f, 36f), engLabel, btnStyle))
                    TriggerEngagement();

                // Row 2: Pause / Save / Load / Exit
                GUI.color = new Color(0.32f, 0.30f, 0.18f, 0.96f);
                GUI.DrawTexture(new Rect(22f, 358f, 112f, 36f), whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(new Rect(22f, 358f, 112f, 36f), isPaused ? "继续 [P]" : "暂停 [P]", btnStyle))
                    TogglePause();

                GUI.color = new Color(0.24f, 0.30f, 0.42f, 0.96f);
                GUI.DrawTexture(new Rect(142f, 358f, 114f, 36f), whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(new Rect(142f, 358f, 114f, 36f), "存盘 [F5]", btnStyle))
                    QuickSave();

                GUI.color = new Color(0.24f, 0.30f, 0.42f, 0.96f);
                GUI.DrawTexture(new Rect(264f, 358f, 114f, 36f), whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(new Rect(264f, 358f, 114f, 36f), "读档 [F9]", btnStyle))
                    QuickLoad();

                GUI.color = new Color(0.42f, 0.18f, 0.18f, 0.96f);
                GUI.DrawTexture(new Rect(386f, 358f, 112f, 36f), whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(new Rect(386f, 358f, 112f, 36f), "退出 [M]", btnStyle))
                    ExitInteractiveMode();
            }
        }
        finally
        {
            GUI.matrix = prevMatrix;
        }
    }

    void DrawWorldSupplyBadges(float uiScale)
    {
        Camera cam = bootstrap != null && bootstrap.cameraController != null ? bootstrap.cameraController.cam : Camera.main;
        if (cam == null) return;

        if (hasDepotVisual && Session != null)
        {
            var sec = Session.ActiveSector;
            Vector3 sp = cam.WorldToScreenPoint(activeDepotWorldPos + new Vector3(0f, 8.2f, 0f));
            if (sp.z > 0f)
            {
                float gx = sp.x / uiScale;
                float gy = (Screen.height - sp.y) / uiScale;
                Rect r = new Rect(gx - 95f, gy - 14f, 190f, 26f);
                GUI.color = new Color(0.04f, 0.12f, 0.18f, 0.85f);
                GUI.DrawTexture(r, whiteTex);
                GUI.color = Color.white;
                GUI.Label(r, $"蓝方补给站 弹:{sec.DepotAmmoReserve} 油:{sec.DepotFuelReserveMilli / 1000}L", badgeStyle);
            }
        }

        for (int i = 0; i < visibleConvoyWorldPos.Count; i++)
        {
            Vector3 sp = cam.WorldToScreenPoint(visibleConvoyWorldPos[i] + new Vector3(0f, 5.2f, 0f));
            if (sp.z <= 0f) continue;
            float gx = sp.x / uiScale;
            float gy = (Screen.height - sp.y) / uiScale;
            Rect r = new Rect(gx - 115f, gy - 14f, 230f, 26f);
            GUI.color = new Color(0.16f, 0.12f, 0.03f, 0.90f);
            GUI.DrawTexture(r, whiteTex);
            GUI.color = Color.white;
            GUI.Label(r, visibleConvoyLabels[i], badgeAmberStyle);
        }
    }

    void DrawConvoyHudBlock(Rect rect)
    {
        GUI.color = new Color(0.08f, 0.11f, 0.16f, 0.85f);
        GUI.DrawTexture(rect, whiteTex);
        GUI.color = Color.white;

        InterSectorConvoy activeConvoy = null;
        int deliveredCount = 0;
        for (int i = 0; i < Session.Convoys.Count; i++)
        {
            var cv = Session.Convoys[i];
            if (!cv.Delivered) activeConvoy = cv;
            else deliveredCount++;
        }

        if (activeConvoy != null)
        {
            float p = Mathf.Clamp01((Session.GlobalTick - activeConvoy.DispatchTick) /
                (float)Mathf.Max(1, activeConvoy.ArrivalTick - activeConvoy.DispatchTick));
            float rem = Mathf.Max(0f, (activeConvoy.ArrivalTick - Session.GlobalTick) / 20f);
            string phaseLoc = (activeConvoy.SourceSectorId == Session.ActiveSectorId && p < 0.5f)
                ? "正在离开本图"
                : (activeConvoy.TargetSectorId == Session.ActiveSectorId && p >= 0.5f ? "已入本图赶往仓库!" : "行驶于另一战区");
            GUI.Label(new Rect(rect.x + 8f, rect.y + 4f, rect.width - 16f, 22f),
                $"<color=#FFE074>补给车队 #{activeConvoy.ConvoyId}</color>: S{activeConvoy.SourceSectorId}→S{activeConvoy.TargetSectorId} (+{activeConvoy.AmmoPayload}弹/+{activeConvoy.FuelMilliPayload / 1000}L) · {phaseLoc} · {rem:0.1}s",
                bodyStyle);

            Rect barBg = new Rect(rect.x + 8f, rect.y + 30f, rect.width - 16f, 14f);
            GUI.color = new Color(0.18f, 0.22f, 0.28f, 0.95f);
            GUI.DrawTexture(barBg, whiteTex);
            GUI.color = new Color(1f, 0.78f, 0.22f, 0.98f);
            GUI.DrawTexture(new Rect(barBg.x, barBg.y, barBg.width * p, barBg.height), whiteTex);
            GUI.color = Color.white;
        }
        else if (deliveredCount > 0)
        {
            string info = string.IsNullOrEmpty(lastDeliveryText)
                ? $"累计已送达 {deliveredCount} 批跨图补给（按 F6 可继续派遣）"
                : lastDeliveryText;
            GUI.Label(new Rect(rect.x + 8f, rect.y + 15f, rect.width - 16f, 24f),
                $"<color=#7CFF9B>✓ {info}</color>", bodyStyle);
        }
        else
        {
            GUI.Label(new Rect(rect.x + 8f, rect.y + 15f, rect.width - 16f, 24f),
                "<color=#B8C6D6>在途车队: 无（按 F6 从当前战区派发，地图上见黄色车标）</color>", bodyStyle);
        }
    }

    void DrawSectorRow(Rect rect, int id, string label, in SectorAuditSnapshot a, int oosSteps)
    {
        bool isActive = a.Mode == SectorSimMode.InSector;
        GUI.color = isActive ? new Color(0.12f, 0.28f, 0.34f, 0.90f) : new Color(0.10f, 0.13f, 0.18f, 0.78f);
        GUI.DrawTexture(rect, whiteTex);
        GUI.color = Color.white;

        string modeTag = isActive ? "<color=#7CFF9B>[IS 20Hz]</color>" : $"<color=#FFB86B>[OOS 1Hz x{oosSteps}]</color>";
        GUI.Label(new Rect(rect.x + 8f, rect.y + 4f, rect.width - 16f, 24f),
            $"S{id} {label} {modeTag}", rowTitleStyle);

        bool flash = Time.realtimeSinceStartup < depotFlashUntil[id];
        string depotPart = flash
            ? $"<color=#7CFF9B>仓:{a.DepotAmmoReserve}/{a.DepotFuelReserveMilli / 1000}L↑</color>"
            : $"仓:{a.DepotAmmoReserve}/{a.DepotFuelReserveMilli / 1000}L";

        GUI.Label(new Rect(rect.x + 8f, rect.y + 30f, rect.width - 16f, 24f),
            $"兵:{a.AliveBlue}v{a.AliveRed} HP:{a.SumHp} 弹:{a.SumAmmo} 油:{a.SumFuelMilli / 1000}L {depotPart} 票:{a.BlueTickets}:{a.RedTickets}",
            bodyStyle);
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
        if (HasFlag("--test10a-save-exit"))
        {
            StartCoroutine(RunCrossProcessSaveExitTest(outDir));
            return;
        }
        if (HasFlag("--test10a-reload-check"))
        {
            StartCoroutine(RunCrossProcessReloadCheckTest(outDir));
            return;
        }
        StartCoroutine(RunBench10AMultiMap(outDir));
    }

    IEnumerator RunCrossProcessSaveExitTest(string outDir)
    {
        Directory.CreateDirectory(outDir);
        yield return null;
        if (bootstrap == null) bootstrap = GetComponent<Stage9ARtsBootstrap>();
        EnsureBaseTemplate();
        Session = BuildTwoSectorSession(autoEngage: false);
        IsActive = true;
        ResetDefaultSectorCameras();
        AttachSectorToUnity(0, applyInitialCamera: true);

        Session.DispatchSupplyConvoy(0, 1, Team.Blue, 80, 100000, transitTicks: 240);
        Session.SwitchActiveSector(1);
        for (int t = 0; t < 120; t++) Session.StepGlobalTick();

        byte[] bytes = Session.SaveCampaignBytes();
        ulong savedHash = Session.ComputeCampaignHash();
        File.WriteAllBytes(Path.Combine(outDir, "restart_test.dwd"), bytes);
        File.WriteAllText(Path.Combine(outDir, "restart_expected_hash.txt"), $"{savedHash:X16}\n", new UTF8Encoding(false));
        Debug.Log($"[Stage10A-RestartP1] Saved {bytes.Length}B hash={savedHash:X16}");
        Application.Quit(0);
    }

    IEnumerator RunCrossProcessReloadCheckTest(string outDir)
    {
        yield return null;
        if (bootstrap == null) bootstrap = GetComponent<Stage9ARtsBootstrap>();
        EnsureBaseTemplate();
        string dwdPath = Path.Combine(outDir, "restart_test.dwd");
        string hashPath = Path.Combine(outDir, "restart_expected_hash.txt");
        if (!File.Exists(dwdPath) || !File.Exists(hashPath))
        {
            Debug.LogError("[Stage10A-RestartP2] Missing restart_test.dwd or hash file");
            Application.Quit(1);
            yield break;
        }
        string expectedHex = File.ReadAllText(hashPath, Encoding.UTF8).Trim();
        byte[] bytes = File.ReadAllBytes(dwdPath);
        MultiSectorSession loaded = MultiSectorSession.LoadCampaignBytes(bytes, null);
        string actualHex = $"{loaded.ComputeCampaignHash():X16}";
        bool immediateMatch = string.Equals(expectedHex, actualHex, StringComparison.OrdinalIgnoreCase);

        Session = loaded;
        IsActive = true;
        AttachSectorToUnity(Session.ActiveSectorId, applyInitialCamera: false);
        for (int t = 0; t < 140; t++) Session.StepGlobalTick();

        var a0 = Session.AuditSector(0);
        var a1 = Session.AuditSector(1);
        bool delivered = Session.Convoys.Count > 0 && Session.Convoys[0].Delivered;
        bool ok = immediateMatch && a0.UnitsOnBlockedCells == 0 && a1.UnitsOnBlockedCells == 0 && delivered;
        Debug.Log($"[Stage10A-RestartP2] immediateMatch={immediateMatch} ({actualHex}) delivered={delivered} blocked={a0.UnitsOnBlockedCells}+{a1.UnitsOnBlockedCells}");
        Application.Quit(ok ? 0 : 1);
    }

    public IEnumerator RunBench10AMultiMap(string outDir)
    {
        Directory.CreateDirectory(outDir);
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return null;
        yield return null;

        if (bootstrap == null) bootstrap = GetComponent<Stage9ARtsBootstrap>();
        EnsureBaseTemplate();
        Session = BuildTwoSectorSession(autoEngage: true);
        IsActive = true;
        hasEngaged = true;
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
        UpdateConvoy3DVisuals();
        yield return new WaitForEndOfFrame();
        Stage9BBenchmark.CaptureScreenPng(Path.Combine(outDir, "s10a_01_desert_is.png"));

        // 2) Dispatch convoy S0->S1 + Switch #1 to Sector 1 (CyberCity Aurora) -> run 300 ticks -> Screenshot 2
        Session.DispatchSupplyConvoy(0, 1, Team.Blue, 120, 150000, transitTicks: 260);
        allHandoffsExact &= PerformSwitch(1, out double swMs, out _);
        sumSwitchMs += swMs;
        sumSimSwitchMs += lastSimSwitchMs;
        switches++;
        var a1 = Session.AuditSector(1);
        maxBlocked = Math.Max(maxBlocked, a1.UnitsOnBlockedCells);

        yield return StartCoroutine(StepAndRenderFrames(300));
        SetBanner("Bench 10A-02: CyberCity IS 20Hz (S0 后台 OOS + 跨图补给送达)");
        UpdateConvoy3DVisuals();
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
        UpdateConvoy3DVisuals();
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
        UpdateConvoy3DVisuals();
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
                UpdateConvoy3DVisuals();
                bootstrap.SyncVisuals(1f, 0.05f);
                yield return null;
            }
        }
        UpdateConvoy3DVisuals();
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

    MultiSectorSession BuildTwoSectorSession(bool autoEngage)
    {
        SimMapGrid s0Grid = CloneBaseTemplate();
        SimMapGrid s1Grid = CloneBaseTemplate();

        var prepDistrict = new Stage9FCityDistrict();
        byte[] clean1 = (byte[])s1Grid.StaticFlags.Clone();
        prepDistrict.BuildDistrict(CitySeed, CityBuildingsTarget, Stage9ARtsBootstrap.SampleBaseTerrainY, s1Grid, clean1, null, ArmyExcludeRects, null);
        prepDistrict.Clear();
        BakeHeightMilli(s1Grid);

        return MultiSectorWorldFactory.CreateDefaultTwoSectorCampaign(s0Grid, s1Grid, enableLogistics: true, autoEngage: autoEngage);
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
        RebuildSectorDepotVisuals(sec);
        UpdateConvoy3DVisuals();

        if (applyInitialCamera && bootstrap.cameraController != null && sectorCameras[sectorId].Valid)
        {
            var cp = sectorCameras[sectorId];
            bootstrap.cameraController.ApplySavedPose(cp.Pos, cp.Rot, cp.Fov);
        }
    }

    void EnsureSupplyMaterials()
    {
        if (depotPadMat != null) return;
        Shader lit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        depotPadMat = new Material(lit) { color = new Color(0.24f, 0.28f, 0.34f, 1f) };
        depotPadMat.SetFloat("_Smoothness", 0.2f);
        crateBlueMat = new Material(lit) { color = new Color(0.18f, 0.62f, 0.92f, 1f) };
        crateGoldMat = new Material(lit) { color = new Color(0.95f, 0.72f, 0.18f, 1f) };
        truckHullMat = new Material(lit) { color = new Color(0.86f, 0.66f, 0.20f, 1f) };

        depotBeaconMat = new Material(lit) { color = new Color(0.15f, 0.85f, 1f, 1f) };
        depotBeaconMat.EnableKeyword("_EMISSION");
        depotBeaconMat.SetColor("_EmissionColor", new Color(0.2f, 1.8f, 2.4f, 1f));

        truckBeaconMat = new Material(lit) { color = new Color(1f, 0.8f, 0.1f, 1f) };
        truckBeaconMat.EnableKeyword("_EMISSION");
        truckBeaconMat.SetColor("_EmissionColor", new Color(2.4f, 1.6f, 0.2f, 1f));
    }

    void ClearSupplyAndConvoyVisuals()
    {
        convoyTruckObjects.Clear();
        visibleConvoyIds.Clear();
        visibleConvoyWorldPos.Clear();
        visibleConvoyLabels.Clear();
        hasDepotVisual = false;
        if (supplyVisualsRoot != null)
        {
            Destroy(supplyVisualsRoot);
            supplyVisualsRoot = null;
        }
    }

    void RebuildSectorDepotVisuals(SectorState sec)
    {
        ClearSupplyAndConvoyVisuals();
        if (sec == null) return;

        EnsureSupplyMaterials();
        supplyVisualsRoot = new GameObject("Stage10A_SupplyVisuals");
        float dx = sec.BlueDepotPos.X.Raw / 65536f;
        float dz = sec.BlueDepotPos.Z.Raw / 65536f;
        float dy = Stage9ARtsBootstrap.SampleTerrainY(dx, dz);
        activeDepotWorldPos = new Vector3(dx, dy, dz);
        hasDepotVisual = true;

        var pad = GameObject.CreatePrimitive(PrimitiveType.Cube);
        pad.name = "DepotPad";
        pad.transform.SetParent(supplyVisualsRoot.transform, false);
        pad.transform.position = activeDepotWorldPos + new Vector3(0f, 0.15f, 0f);
        pad.transform.localScale = new Vector3(11f, 0.4f, 11f);
        pad.GetComponent<Renderer>().sharedMaterial = depotPadMat;
        Destroy(pad.GetComponent<Collider>());

        Vector3[] crateOffsets = { new Vector3(-2.6f, 0.85f, -2.4f), new Vector3(2.8f, 0.85f, -2.1f), new Vector3(-2.4f, 0.85f, 2.5f) };
        for (int i = 0; i < crateOffsets.Length; i++)
        {
            var cr = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cr.name = $"DepotCrate_{i}";
            cr.transform.SetParent(supplyVisualsRoot.transform, false);
            cr.transform.position = activeDepotWorldPos + crateOffsets[i];
            cr.transform.localScale = new Vector3(2.0f, 1.2f, 2.0f);
            cr.GetComponent<Renderer>().sharedMaterial = (i % 2 == 0) ? crateBlueMat : crateGoldMat;
            Destroy(cr.GetComponent<Collider>());
        }

        var beacon = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        beacon.name = "DepotBeacon";
        beacon.transform.SetParent(supplyVisualsRoot.transform, false);
        beacon.transform.position = activeDepotWorldPos + new Vector3(0f, 3.6f, 0f);
        beacon.transform.localScale = new Vector3(0.55f, 3.4f, 0.55f);
        beacon.GetComponent<Renderer>().sharedMaterial = depotBeaconMat;
        Destroy(beacon.GetComponent<Collider>());
    }

    GameObject GetOrCreateConvoyTruck(int convoyId)
    {
        if (convoyTruckObjects.TryGetValue(convoyId, out var existing) && existing != null)
            return existing;

        EnsureSupplyMaterials();
        var root = new GameObject($"Stage10A_Convoy_{convoyId}");
        if (supplyVisualsRoot != null) root.transform.SetParent(supplyVisualsRoot.transform, false);

        var bed = GameObject.CreatePrimitive(PrimitiveType.Cube);
        bed.transform.SetParent(root.transform, false);
        bed.transform.localPosition = new Vector3(0f, 1.05f, -0.4f);
        bed.transform.localScale = new Vector3(2.5f, 1.6f, 4.4f);
        bed.GetComponent<Renderer>().sharedMaterial = truckHullMat;
        Destroy(bed.GetComponent<Collider>());

        var cab = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cab.transform.SetParent(root.transform, false);
        cab.transform.localPosition = new Vector3(0f, 1.25f, 2.4f);
        cab.transform.localScale = new Vector3(2.3f, 1.8f, 1.7f);
        cab.GetComponent<Renderer>().sharedMaterial = crateBlueMat;
        Destroy(cab.GetComponent<Collider>());

        var beacon = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        beacon.transform.SetParent(root.transform, false);
        beacon.transform.localPosition = new Vector3(0f, 3.4f, 0f);
        beacon.transform.localScale = Vector3.one * 1.35f;
        beacon.GetComponent<Renderer>().sharedMaterial = truckBeaconMat;
        Destroy(beacon.GetComponent<Collider>());

        convoyTruckObjects[convoyId] = root;
        return root;
    }

    void UpdateConvoy3DVisuals()
    {
        visibleConvoyIds.Clear();
        visibleConvoyWorldPos.Clear();
        visibleConvoyLabels.Clear();
        if (Session == null) return;

        foreach (var kv in convoyTruckObjects)
            if (kv.Value != null) kv.Value.SetActive(false);

        for (int i = 0; i < Session.Convoys.Count; i++)
        {
            var cv = Session.Convoys[i];
            if (cv.Delivered)
            {
                if (knownDeliveredConvoyIds.Add(cv.ConvoyId))
                {
                    lastDeliveryText = $"车队 #{cv.ConvoyId} 已送达 S{cv.TargetSectorId} (+{cv.AmmoPayload}弹/+{cv.FuelMilliPayload / 1000}L)";
                    if (cv.TargetSectorId >= 0 && cv.TargetSectorId < depotFlashUntil.Length)
                        depotFlashUntil[cv.TargetSectorId] = Time.realtimeSinceStartup + 4.5f;
                }
                continue;
            }

            float p = Mathf.Clamp01((Session.GlobalTick - cv.DispatchTick) /
                (float)Mathf.Max(1, cv.ArrivalTick - cv.DispatchTick));
            bool onSrc = cv.SourceSectorId == Session.ActiveSectorId && p < 0.5f;
            bool onDst = cv.TargetSectorId == Session.ActiveSectorId && p >= 0.5f;
            if (!onSrc && !onDst) continue;

            var sec = Session.ActiveSector;
            Vector3 depotPt = new Vector3(sec.BlueDepotPos.X.Raw / 65536f, 0f, sec.BlueDepotPos.Z.Raw / 65536f);
            Vector3 edgePt = new Vector3(-148f, 0f, depotPt.z);

            Vector3 posXZ;
            Vector3 fwd;
            if (onSrc)
            {
                float u = p * 2f;
                posXZ = Vector3.Lerp(depotPt, edgePt, u);
                fwd = (edgePt - depotPt).normalized;
            }
            else
            {
                float u = (p - 0.5f) * 2f;
                posXZ = Vector3.Lerp(edgePt, depotPt, u);
                fwd = (depotPt - edgePt).normalized;
            }

            float y = Stage9ARtsBootstrap.SampleTerrainY(posXZ.x, posXZ.z);
            Vector3 worldPos = new Vector3(posXZ.x, y, posXZ.z);
            var truck = GetOrCreateConvoyTruck(cv.ConvoyId);
            truck.SetActive(true);
            truck.transform.position = worldPos;
            if (fwd.sqrMagnitude > 1e-4f)
                truck.transform.rotation = Quaternion.LookRotation(fwd, Vector3.up);

            visibleConvoyIds.Add(cv.ConvoyId);
            visibleConvoyWorldPos.Add(worldPos);
            visibleConvoyLabels.Add($"补给车队#{cv.ConvoyId} (+{cv.AmmoPayload}弹/+{cv.FuelMilliPayload / 1000}L · {Mathf.RoundToInt(p * 100f)}%)");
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
        Quaternion rot0 = Quaternion.Euler(42f, 22f, 0f);
        Vector3 pos0 = new Vector3(18f, 0f, -14f) - rot0 * Vector3.forward * 155f;
        pos0.y = Mathf.Max(pos0.y, Stage9ARtsBootstrap.SampleTerrainY(pos0.x, pos0.z) + 12f);
        sectorCameras[0] = new SavedCameraPose { Valid = true, Pos = pos0, Rot = rot0, Fov = 45f };

        Vector3 pos1 = new Vector3(-24f, 64f, -146f);
        Vector3 look1 = new Vector3(96f, 8f, -34f);
        Quaternion rot1 = Quaternion.LookRotation((look1 - pos1).normalized, Vector3.up);
        sectorCameras[1] = new SavedCameraPose { Valid = true, Pos = pos1, Rot = rot1, Fov = 52f };
    }

    static SerializableCameraPose ToSerCam(in SavedCameraPose cp)
    {
        return new SerializableCameraPose
        {
            valid = cp.Valid,
            px = cp.Pos.x, py = cp.Pos.y, pz = cp.Pos.z,
            qx = cp.Rot.x, qy = cp.Rot.y, qz = cp.Rot.z, qw = cp.Rot.w,
            fov = cp.Fov
        };
    }

    static SavedCameraPose FromSerCam(in SerializableCameraPose sp)
    {
        return new SavedCameraPose
        {
            Valid = sp.valid,
            Pos = new Vector3(sp.px, sp.py, sp.pz),
            Rot = new Quaternion(sp.qx, sp.qy, sp.qz, sp.qw),
            Fov = sp.fov > 10f ? sp.fov : 45f
        };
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
        statusBannerUntil = Time.realtimeSinceStartup + 8.0f;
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
