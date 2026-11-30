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

    public bool IsActive { get; private set; }
    public string LlmBaseUrl { get; private set; } = "http://127.0.0.1:18080";
    public string ModelName { get; private set; } = "gemma-4-e2b";
    public string BackendLabel { get; private set; } = "llama-vulkan";

    const float PanelWidthLogical = 468f;
    float PanelHeightLogical => (bootstrap != null && bootstrap.IsAutomatedMode) ? 316f : 388f;

    bool llmEnabled = true;
    int maxTokensPref = 96;
    int timeoutMsPref = 8000;
    bool autoLoopEnabled;
    float autoLoopIntervalSec = 8.0f;
    float nextAutoJudgeAt;
    float userScaleMul = 1.0f;

    Task<AlphaDirectorJudgment> inFlightTask;
    CancellationTokenSource inFlightCts;
    bool isRequestBusy;
    double pendingDispatchMs;
    readonly Stopwatch reqWallSw = new Stopwatch();
    AlphaDirectorJudgment lastJudgment;
    string actionBanner = "";
    float actionBannerUntil;

    // Live interactive frame telemetry
    float liveFps = 60f;
    float liveMaxFrameMs = 16.6f;
    int liveHitchFrames;
    float liveTelemetryWindowStart;
    int liveTelemetryFrames;
    float liveWindowMaxMs;

    // Cached Windows Accessibility scale
    static float? cachedWinTextScale;

    Texture2D whiteTex;
    GUIStyle titleStyle;
    GUIStyle bodyStyle;
    GUIStyle wrapStyle;
    GUIStyle btnStyle;
    GUIStyle badgeStyle;

    // Active world source (9B benchmark overrides bootstrap.World during heavy500 bench)
    SimWorld externalWorldOverride;
    string externalSectorNameOverride;
    string externalWeatherOverride;

    // Bench tracking fields
    bool benchActive;
    bool benchScreenshotRequested;
    bool benchScreenshotCaptured;
    string benchScreenshotPath;
    readonly List<double> benchFrameDtsMs = new List<double>(4096);
    readonly List<bool> benchFrameBusy = new List<bool>(4096);
    readonly List<AlphaDirectorJudgment> benchJudgments = new List<AlphaDirectorJudgment>(16);
    double benchMaxMainThreadMs;
    float benchLastFps;
    float benchLastBusyFps;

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

        // Apply half weight of TextScaleFactor above 1.0 + display DPI so HUD scales cleanly without blowing off 1080p bounds.
        float textBoost = 1.0f + (cachedWinTextScale.Value - 1.0f) * 0.5f;
        return Mathf.Max(dpiScale, textBoost);
    }

    float GetUiScale()
    {
        if (bootstrap != null && bootstrap.IsAutomatedMode)
        {
            float benchFit = Mathf.Min((Screen.height * 0.56f) / PanelHeightLogical, (Screen.width * 0.44f) / PanelWidthLogical);
            return Mathf.Clamp(1.16f, 0.90f, benchFit);
        }
        float resScale = Mathf.Max(Screen.height / 760f, Screen.width / 1360f);
        float winScale = ReadWindowsUiScaleMultiplier();
        float desired = Mathf.Max(resScale, winScale * 0.95f) * userScaleMul;
        float maxFit = Mathf.Min((Screen.height * 0.78f) / PanelHeightLogical, (Screen.width * 0.45f) / PanelWidthLogical);
        return Mathf.Clamp(desired, 1.12f, Mathf.Max(1.12f, maxFit));
    }

    Rect GetPanelRect(float uiScale)
    {
        float logicalW = Screen.width / Mathf.Max(0.5f, uiScale);
        float topY = ((bootstrap != null && (bootstrap.IsMultiMapActive || bootstrap.IsAutomatedMode))) ? 12f : 150f;
        return new Rect(Mathf.Max(520f, logicalW - PanelWidthLogical - 12f), topY, PanelWidthLogical, PanelHeightLogical);
    }

    void Start()
    {
        if (bootstrap == null) bootstrap = GetComponent<Stage9ARtsBootstrap>();
        var args = Environment.GetCommandLineArgs();
        string urlArg = GetArg(args, "--llm-url", null);
        if (!string.IsNullOrEmpty(urlArg)) LlmBaseUrl = urlArg;
        string lblArg = GetArg(args, "--llm-label", null);
        if (!string.IsNullOrEmpty(lblArg)) BackendLabel = lblArg;

        if (HasFlag(args, "--llm-director") && !HasFlag(args, "--bench10b-llm"))
        {
            IsActive = true;
            liveTelemetryWindowStart = Time.realtimeSinceStartup;
            TriggerJudgmentNow();
        }
    }

    public void ToggleActive()
    {
        IsActive = !IsActive;
        if (IsActive)
        {
            liveTelemetryWindowStart = Time.realtimeSinceStartup;
            liveTelemetryFrames = 0;
            liveWindowMaxMs = 0f;
            if (lastJudgment == null)
                TriggerJudgmentNow();
        }
    }

    public bool IsPointerOverGui(Vector2 guiPt)
    {
        if (!IsActive) return false;
        float scale = GetUiScale();
        Rect r = GetPanelRect(scale);
        Rect screenRect = new Rect(r.x * scale, r.y * scale, r.width * scale, r.height * scale);
        return screenRect.Contains(guiPt);
    }

    void Update()
    {
        if (inFlightTask != null && inFlightTask.IsCompleted)
        {
            var sw = Stopwatch.StartNew();
            AlphaDirectorJudgment res;
            try
            {
                res = inFlightTask.Result;
            }
            catch (Exception ex)
            {
                var c = BuildCurrentChronicle();
                res = RuleBasedFallbackProvider.Evaluate(in c, "FALLBACK_UNREACHABLE", BackendLabel, reqWallSw.Elapsed.TotalMilliseconds, ex.Message);
            }
            lastJudgment = res;
            inFlightTask = null;
            isRequestBusy = false;
            if (inFlightCts != null) { inFlightCts.Dispose(); inFlightCts = null; }
            sw.Stop();
            double completeCost = sw.Elapsed.TotalMilliseconds + pendingDispatchMs;
            if (benchActive && completeCost > benchMaxMainThreadMs)
                benchMaxMainThreadMs = completeCost;
            if (benchActive)
                benchJudgments.Add(res);
        }

        if (!IsActive) return;

        // Track interactive frame health
        float dtMs = Time.unscaledDeltaTime * 1000f;
        liveTelemetryFrames++;
        if (dtMs > liveWindowMaxMs) liveWindowMaxMs = dtMs;
        if (dtMs > 33.3f) liveHitchFrames++;
        float elapsed = Time.realtimeSinceStartup - liveTelemetryWindowStart;
        if (elapsed >= 0.75f && liveTelemetryFrames > 0)
        {
            liveFps = liveTelemetryFrames / elapsed;
            liveMaxFrameMs = liveWindowMaxMs;
            liveTelemetryWindowStart = Time.realtimeSinceStartup;
            liveTelemetryFrames = 0;
            liveWindowMaxMs = 0f;
        }

        if (!benchActive && autoLoopEnabled && !isRequestBusy && Time.realtimeSinceStartup >= nextAutoJudgeAt)
        {
            nextAutoJudgeAt = Time.realtimeSinceStartup + autoLoopIntervalSec;
            TriggerJudgmentNow();
        }
    }

    public void TriggerJudgmentNow(int? overrideMaxTokens = null, int? overrideTimeoutMs = null)
    {
        if (isRequestBusy) return;
        var sw = Stopwatch.StartNew();
        BattleChronicle chronicle = BuildCurrentChronicle();
        int maxTok = overrideMaxTokens ?? maxTokensPref;
        int timeoutMs = overrideTimeoutMs ?? timeoutMsPref;

        if (!llmEnabled || string.IsNullOrEmpty(LlmBaseUrl) || string.Equals(LlmBaseUrl, "none", StringComparison.OrdinalIgnoreCase))
        {
            var fb = RuleBasedFallbackProvider.Evaluate(in chronicle, "FALLBACK_OFF", BackendLabel, 0.05);
            sw.Stop();
            pendingDispatchMs = sw.Elapsed.TotalMilliseconds;
            if (benchActive && pendingDispatchMs > benchMaxMainThreadMs) benchMaxMainThreadMs = pendingDispatchMs;
            lastJudgment = fb;
            if (benchActive) benchJudgments.Add(fb);
            return;
        }

        inFlightCts = new CancellationTokenSource();
        var provider = new LlamaServerHttpProvider(LlmBaseUrl, ModelName, BackendLabel);
        reqWallSw.Restart();
        inFlightTask = provider.EvaluateAsync(chronicle, maxTok, timeoutMs, inFlightCts.Token);
        isRequestBusy = true;
        sw.Stop();
        pendingDispatchMs = sw.Elapsed.TotalMilliseconds;
        if (benchActive && pendingDispatchMs > benchMaxMainThreadMs) benchMaxMainThreadMs = pendingDispatchMs;
    }

    BattleChronicle BuildCurrentChronicle()
    {
        SimWorld world = externalWorldOverride;
        string sectorName = externalSectorNameOverride;
        string weather = externalWeatherOverride;
        int convoysActive = 0;
        int convoysDelivered = 0;
        bool autoEngage = true;

        var mm = bootstrap != null ? bootstrap.MultiMapController : null;
        if (world == null && mm != null && mm.IsActive && mm.Session != null)
        {
            var ses = mm.Session;
            world = ses.ActiveSector?.LiveWorld;
            sectorName = ses.ActiveSectorId == 1 ? "CyberCity极光都市" : "DesertOutpost晴昼荒漠";
            weather = ses.ActiveSectorId == 1 ? "aurora" : "noon";
            autoEngage = ses.ActiveSectorId == 1 || (bootstrap != null && bootstrap.AutoBattleEnabled);
            for (int i = 0; i < ses.Convoys.Count; i++)
            {
                if (ses.Convoys[i].Delivered) convoysDelivered++;
                else convoysActive++;
            }
        }
        else if (world == null && bootstrap != null)
        {
            world = bootstrap.World;
            sectorName = bootstrap.CityDistrict != null && bootstrap.CityDistrict.BuildingCount > 0
                ? $"CyberCity({bootstrap.CityDistrict.BuildingCount}栋)"
                : "DesertOutpost";
            weather = bootstrap.stage8Controller != null ? bootstrap.stage8Controller.currentState : "noon";
            autoEngage = bootstrap.AutoBattleEnabled;
        }

        if (string.IsNullOrEmpty(sectorName)) sectorName = "Battlefield";
        if (string.IsNullOrEmpty(weather)) weather = "noon";

        int bT = 0, rT = 0, bI = 0, rI = 0, bD = 0, rD = 0, wrecks = 0;
        if (world != null)
        {
            for (int i = 0; i < world.TankCount; i++)
            {
                ref readonly TankState u = ref world.Tanks[i];
                if (u.Alive == 0) { wrecks++; continue; }
                bool blue = u.Team == Team.Blue;
                if (u.Kind == UnitKind.Tank) { if (blue) bT++; else rT++; }
                else if (u.Kind == UnitKind.Rifleman || u.Kind == UnitKind.Sniper) { if (blue) bI++; else rI++; }
                else if (u.Kind == UnitKind.Drone) { if (blue) bD++; else rD++; }
            }
        }

        return new BattleChronicle
        {
            SectorName = sectorName,
            Weather = weather,
            SimSeconds = world != null ? world.CurrentTick / 20f : 0f,
            BlueTanks = bT,
            RedTanks = rT,
            BlueInfantry = bI,
            RedInfantry = rI,
            BlueDrones = bD,
            RedDrones = rD,
            Wrecks = wrecks,
            Craters = world != null ? world.CraterCount : 0,
            BlueTickets = world != null ? world.BlueTickets : 500,
            RedTickets = world != null ? world.RedTickets : 500,
            AmmoBurned = world != null ? (int)world.TotalAmmoFired : 0,
            FuelBurnedL = world != null ? (int)(world.TotalFuelBurnedMilli / 1000L) : 0,
            ConvoysActive = convoysActive,
            ConvoysDelivered = convoysDelivered,
            AutoEngage = autoEngage,
            RecentEvents = wrecks > 20 ? "主力正面剧烈交火" : (convoysActive > 0 ? "跨战区补给车队在途" : "前沿侦察对峙")
        };
    }

    public void ApplyLastSuggestedAction()
    {
        if (lastJudgment == null) return;
        string act = lastJudgment.AlphaAction;
        if (act == "DISPATCH_CONVOY")
        {
            if (bootstrap != null && bootstrap.IsMultiMapActive)
            {
                bootstrap.MultiMapController.DispatchQuickConvoy();
                SetActionBanner("导演介入：已命令补给车队出发");
            }
            else
            {
                SetActionBanner("导演介入：记录补给拨付（切入10A模式可见3D车队）");
            }
        }
        else if (act == "WEATHER_SHIFT" && bootstrap != null && bootstrap.stage8Controller != null)
        {
            string cur = bootstrap.stage8Controller.currentState;
            string next = cur == "noon" ? "rain" : (cur == "rain" ? "aurora" : "noon");
            bootstrap.stage8Controller.SetState(next);
            SetActionBanner($"导演介入：天象切换 -> {next}");
        }
        else if (act == "REINFORCE_UNDERDOG")
        {
            SimWorld w = (bootstrap != null && bootstrap.IsMultiMapActive && bootstrap.MultiMapController.Session != null)
                ? bootstrap.MultiMapController.Session.ActiveSector?.LiveWorld
                : bootstrap?.World;
            if (w != null)
            {
                int bAlive = w.CountAlive(Team.Blue);
                int rAlive = w.CountAlive(Team.Red);
                Team underdog = bAlive <= rAlive ? Team.Blue : Team.Red;
                float spawnX = underdog == Team.Blue ? -55f : 55f;
                Fix32 facing = underdog == Team.Blue ? Fix32.Zero : Fix32.Pi;
                for (int k = 0; k < 2; k++)
                {
                    FixVec2 pos = new FixVec2(Fix32.FromMilli((int)(spawnX * 1000f)), Fix32.FromMilli((k * 14 - 7) * 1000));
                    w.SpawnTank(underdog, pos, facing);
                }
                bootstrap?.RefreshTankVisualsForNewUnits();
                SetActionBanner($"导演介入：已为弱势方 ({underdog}) 空投 2 辆重坦增援");
            }
        }
        else
        {
            SetActionBanner("导演判定当前局势无需额外干预 (NONE)");
        }
    }

    void SetActionBanner(string msg)
    {
        actionBanner = msg;
        actionBannerUntil = Time.realtimeSinceStartup + 5f;
    }

    void EnsureStyles()
    {
        if (whiteTex == null)
        {
            whiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            whiteTex.SetPixel(0, 0, Color.white);
            whiteTex.Apply();
        }
        if (titleStyle != null) return;
        titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.Bold, richText = true };
        bodyStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, richText = true, wordWrap = false };
        wrapStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, richText = true, wordWrap = true };
        btnStyle = new GUIStyle(GUI.skin.button) { fontSize = 12, fontStyle = FontStyle.Bold };
        badgeStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, richText = true };
    }

    void OnGUI()
    {
        if (!IsActive) return;
        EnsureStyles();
        float scale = GetUiScale();
        Matrix4x4 prev = GUI.matrix;
        GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
        try
        {
            Rect pr = GetPanelRect(scale);
            GUI.color = new Color(0.05f, 0.07f, 0.11f, 0.90f);
            GUI.DrawTexture(pr, whiteTex);
            GUI.color = Color.white;

            float x = pr.x + 12f;
            float y = pr.y + 10f;
            float w = pr.width - 24f;

            string statusTag;
            if (!llmEnabled) statusTag = "<color=#B0BEC5>[已关闭/规则兜底]</color>";
            else if (isRequestBusy) statusTag = "<color=#FFD166>[推理中...]</color>";
            else if (lastJudgment != null && lastJudgment.Source == "LIVE_LLM") statusTag = "<color=#7CFF9B>[LIVE 本地模型]</color>";
            else statusTag = $"<color=#FFAB6B>[{lastJudgment?.Source ?? "READY"}]</color>";

            GUI.Label(new Rect(x, y, w - 82f, 24f),
                $"<color=#8BE9FD>10B 阿尔法/贝塔导演</color> {statusTag}", titleStyle);

            if (bootstrap == null || !bootstrap.IsAutomatedMode)
            {
                if (GUI.Button(new Rect(x + w - 78f, y, 36f, 22f), "A-", btnStyle))
                    userScaleMul = Mathf.Max(0.75f, userScaleMul - 0.12f);
                if (GUI.Button(new Rect(x + w - 38f, y, 36f, 22f), "A+", btnStyle))
                    userScaleMul = Mathf.Min(1.55f, userScaleMul + 0.12f);
            }
            y += 28f;

            var j = lastJudgment;
            int score = j != null ? j.InterestScore : 0;
            string verdict = j != null ? j.Verdict : "WAITING";
            string action = j != null ? j.AlphaAction : "NONE";

            // Spectacle score bar
            GUI.color = new Color(0.11f, 0.15f, 0.22f, 0.95f);
            GUI.DrawTexture(new Rect(x, y, w, 30f), whiteTex);
            float fillRatio = Mathf.Clamp01(score / 10f);
            GUI.color = score >= 7 ? new Color(0.95f, 0.40f, 0.28f, 0.85f)
                      : (score >= 4 ? new Color(0.22f, 0.72f, 0.92f, 0.85f) : new Color(0.45f, 0.52f, 0.60f, 0.85f));
            GUI.DrawTexture(new Rect(x + 2f, y + 24f, (w - 4f) * fillRatio, 4f), whiteTex);
            GUI.color = Color.white;
            GUI.Label(new Rect(x + 8f, y + 3f, w - 16f, 22f),
                $"观赏热度: <b>{score}/10</b>  |  评级: <color=#FFE074>{verdict}</color>  |  建议: <color=#7CE8FF>{action}</color>", bodyStyle);
            y += 36f;

            // Beta commentary box
            GUI.color = new Color(0.08f, 0.11f, 0.17f, 0.95f);
            GUI.DrawTexture(new Rect(x, y, w, 98f), whiteTex);
            GUI.color = Color.white;
            string comment = j != null ? j.BetaCommentary : "等待首次本地 Gemma 4 E2B 战况点评...";
            GUI.Label(new Rect(x + 8f, y + 6f, w - 16f, 86f),
                $"<color=#9BE7FF>【贝塔摄制组电文】</color>\n{comment}", wrapStyle);
            y += 104f;

            // Telemetry box
            GUI.color = new Color(0.09f, 0.13f, 0.18f, 0.92f);
            GUI.DrawTexture(new Rect(x, y, w, 58f), whiteTex);
            GUI.color = Color.white;
            double wallMs = j != null ? j.WallLatencyMs : 0.0;
            double tokSec = j != null ? j.TokensPerSec : 0.0;
            int cacheTok = j != null ? j.CachedTokens : 0;
            int outTok = j != null ? j.CompletionTokens : 0;
            float dispFps = benchActive && benchLastFps > 0f ? benchLastFps : liveFps;
            GUI.Label(new Rect(x + 8f, y + 4f, w - 16f, 22f),
                $"模型: {ModelName} ({BackendLabel})  |  延迟: <b>{wallMs:0} ms</b>  ({tokSec:0.0} tok/s)", bodyStyle);
            GUI.Label(new Rect(x + 8f, y + 28f, w - 16f, 22f),
                $"KV缓存: {cacheTok}t  生成:{outTok}t  |  画面: <b>{dispFps:0.0} FPS</b>  峰值:{liveMaxFrameMs:0.0}ms", bodyStyle);
            y += 64f;

            if (!string.IsNullOrEmpty(actionBanner) && Time.realtimeSinceStartup <= actionBannerUntil)
            {
                GUI.Label(new Rect(x, y, w, 22f), $"<color=#7CFF9B>{actionBanner}</color>", bodyStyle);
                y += 24f;
            }
            else
            {
                y += 24f;
            }

            if (bootstrap == null || !bootstrap.IsAutomatedMode)
            {
                float bw = (w - 12f) / 3f;
                GUI.color = new Color(0.16f, 0.42f, 0.56f, 0.96f);
                GUI.DrawTexture(new Rect(x, y, bw, 32f), whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(new Rect(x, y, bw, 32f), "立即评判 [J]", btnStyle))
                    TriggerJudgmentNow();

                GUI.color = new Color(0.22f, 0.44f, 0.26f, 0.96f);
                GUI.DrawTexture(new Rect(x + bw + 6f, y, bw, 32f), whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(new Rect(x + bw + 6f, y, bw, 32f), "执行导演建议", btnStyle))
                    ApplyLastSuggestedAction();

                GUI.color = llmEnabled ? new Color(0.22f, 0.36f, 0.28f, 0.96f) : new Color(0.45f, 0.22f, 0.22f, 0.96f);
                GUI.DrawTexture(new Rect(x + (bw + 6f) * 2f, y, bw, 32f), whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(new Rect(x + (bw + 6f) * 2f, y, bw, 32f), llmEnabled ? "LLM: 开" : "LLM: 关(兜底)", btnStyle))
                    llmEnabled = !llmEnabled;

                y += 38f;
                GUI.color = new Color(0.26f, 0.28f, 0.38f, 0.96f);
                GUI.DrawTexture(new Rect(x, y, bw, 30f), whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(new Rect(x, y, bw, 30f), $"预算: {maxTokensPref}t", btnStyle))
                    maxTokensPref = maxTokensPref <= 110 ? 220 : 96;

                GUI.color = new Color(0.44f, 0.32f, 0.16f, 0.96f);
                GUI.DrawTexture(new Rect(x + bw + 6f, y, bw, 30f), whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(new Rect(x + bw + 6f, y, bw, 30f), "模拟超时 150ms", btnStyle))
                    TriggerJudgmentNow(overrideTimeoutMs: 150);

                GUI.color = autoLoopEnabled ? new Color(0.18f, 0.40f, 0.44f, 0.96f) : new Color(0.24f, 0.26f, 0.32f, 0.96f);
                GUI.DrawTexture(new Rect(x + (bw + 6f) * 2f, y, bw, 30f), whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(new Rect(x + (bw + 6f) * 2f, y, bw, 30f), autoLoopEnabled ? "自动8s: 开" : "自动8s: 关", btnStyle))
                {
                    autoLoopEnabled = !autoLoopEnabled;
                    nextAutoJudgeAt = Time.realtimeSinceStartup + 0.5f;
                }
            }
        }
        finally
        {
            GUI.matrix = prev;
        }
    }

    // -------------------------------------------------------------------------
    // Automated Stage 10B Benchmark Harness (--bench10b-llm)
    // -------------------------------------------------------------------------
    public void StartBenchFromArgs(string[] args)
    {
        StartCoroutine(RunBench10BCoroutine(args));
    }

    IEnumerator RunBench10BCoroutine(string[] args)
    {
        if (bootstrap == null) bootstrap = GetComponent<Stage9ARtsBootstrap>();
        string outDir = GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, "out_10b_llm"));
        string scene = GetArg(args, "--scene", "heavy500").ToLowerInvariant();
        string llmUrl = GetArg(args, "--llm-url", "http://127.0.0.1:18080");
        string label = GetArg(args, "--llm-label", "test");
        int maxTokens = int.TryParse(GetArg(args, "--max-tokens", "96"), out int mt) ? mt : 96;
        int timeoutMs = int.TryParse(GetArg(args, "--timeout-ms", "8000"), out int tm) ? tm : 8000;
        int targetRequests = int.TryParse(GetArg(args, "--requests", "6"), out int rq) ? rq : 6;
        int vsync = int.TryParse(GetArg(args, "--vsync", "0"), out int vs) ? Mathf.Clamp(vs, 0, 1) : 0;
        bool isBaseline = (targetRequests <= 0);
        bool llmOff = string.IsNullOrEmpty(llmUrl) || string.Equals(llmUrl, "none", StringComparison.OrdinalIgnoreCase);
        bool captureShots = HasFlag(args, "--capture-shots");

        Directory.CreateDirectory(outDir);
        LlmBaseUrl = llmUrl;
        BackendLabel = label;
        maxTokensPref = maxTokens;
        timeoutMsPref = timeoutMs;
        llmEnabled = !llmOff;
        IsActive = true;
        benchActive = true;
        benchFrameDtsMs.Clear();
        benchFrameBusy.Clear();
        benchJudgments.Clear();
        benchMaxMainThreadMs = 0.0;
        benchScreenshotPath = captureShots ? Path.Combine(outDir, $"s10b_{label}.png") : null;
        benchScreenshotCaptured = false;
        benchScreenshotRequested = false;

        if (scene == "heavy500")
        {
            yield return RunHeavy500Bench(args, outDir, label, vsync, isBaseline, maxTokens, timeoutMs, targetRequests, captureShots);
        }
        else
        {
            yield return RunCity10ABench(outDir, label, vsync, isBaseline, maxTokens, timeoutMs, targetRequests, captureShots);
        }

        Application.Quit(0);
    }

    IEnumerator RunHeavy500Bench(
        string[] args,
        string outDir,
        string label,
        int vsync,
        bool isBaseline,
        int maxTokens,
        int timeoutMs,
        int targetRequests,
        bool captureShots)
    {
        var bench9b = GetComponent<Stage9BBenchmark>() ?? gameObject.AddComponent<Stage9BBenchmark>();
        bench9b.bootstrap = bootstrap;

        bool started = false;
        bool finished = false;
        bool pauseRecording = false;
        double fixedSimAccum = 0.0;
        var frameSw = new Stopwatch();
        var totalSw = new Stopwatch();
        int issued = 0;
        double nextIssueSec = 1.5;

        bench9b.ExternalManagedExit = true;
        bench9b.ExternalVSyncOverride = vsync;
        bench9b.ExternalOnStart = w =>
        {
            externalWorldOverride = w;
            externalSectorNameOverride = "CyberCity极光重压500坦";
            externalWeatherOverride = "aurora";
            started = true;
            frameSw.Restart();
            totalSw.Restart();
        };
        bench9b.ExternalShouldContinue = () => !finished;
        bench9b.ExternalOnFrame = (w, wallDtSec) =>
        {
            if (!started || finished) return;
            double dtMs = wallDtSec * 1000.0;
            if (!pauseRecording)
            {
                benchFrameDtsMs.Add(dtMs);
                benchFrameBusy.Add(isRequestBusy);
            }

            if (!isBaseline && issued < targetRequests && !isRequestBusy && totalSw.Elapsed.TotalSeconds >= nextIssueSec)
            {
                TriggerJudgmentNow(maxTokens, timeoutMs);
                issued++;
                nextIssueSec = totalSw.Elapsed.TotalSeconds + 2.6;
            }
            bool readyToFinish = false;
            if (!isBaseline && issued == targetRequests && !isRequestBusy && totalSw.Elapsed.TotalSeconds >= nextIssueSec - 0.6)
                readyToFinish = true;
            if (isBaseline && totalSw.Elapsed.TotalSeconds >= 20.0)
                readyToFinish = true;
            if (totalSw.Elapsed.TotalSeconds >= 90.0)
                finished = true;

            if (benchFrameDtsMs.Count > 30 && benchFrameDtsMs.Count % 20 == 0)
            {
                double sum = 0.0;
                int start = Math.Max(0, benchFrameDtsMs.Count - 40);
                for (int i = start; i < benchFrameDtsMs.Count; i++) sum += benchFrameDtsMs[i];
                benchLastFps = (float)((benchFrameDtsMs.Count - start) / (sum / 1000.0));
            }
            if (captureShots && readyToFinish && !benchScreenshotCaptured && !benchScreenshotRequested)
            {
                pauseRecording = true;
                benchScreenshotRequested = true;
                StartCoroutine(CaptureBenchScreenshotCoroutine());
            }
            if (readyToFinish && (!captureShots || benchScreenshotCaptured))
                finished = true;
            fixedSimAccum += dtMs;
        };

        string[] bArgs = new[]
        {
            "--bench9b",
            "--out", outDir,
            "--tag", $"raw9b_{label}",
            "--scene", "city",
            "--weather", "night",
            "--quality", "high",
            "--tanks", "500",
            "--seconds", "2",
            "--vsync", vsync.ToString(CultureInfo.InvariantCulture)
        };
        bench9b.StartFromArgs(bArgs);

        while (!finished)
            yield return null;

        if (captureShots && !benchScreenshotCaptured)
        {
            yield return CaptureBenchScreenshotCoroutine();
        }

        ulong finalHash = externalWorldOverride != null ? externalWorldOverride.LastStateHash : 0UL;
        int finalTick = externalWorldOverride != null ? externalWorldOverride.CurrentTick : 0;
        WriteBenchOutputs(outDir, label, "heavy500", isBaseline, maxTokens, timeoutMs, vsync, finalHash, finalTick);
        externalWorldOverride = null;
        bench9b.ExternalOnStart = null;
        bench9b.ExternalOnFrame = null;
        bench9b.ExternalShouldContinue = null;
    }

    IEnumerator RunCity10ABench(
        string outDir,
        string label,
        int vsync,
        bool isBaseline,
        int maxTokens,
        int timeoutMs,
        int targetRequests,
        bool captureShots)
    {
        QualitySettings.vSyncCount = vsync;
        Application.targetFrameRate = -1;
        Application.runInBackground = true;
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return null;
        yield return null;

        var mm = bootstrap != null ? bootstrap.MultiMapController : null;
        if (mm != null)
        {
            mm.AllowExternalUpdateStep = true;
            mm.EnterInteractiveMode();
            yield return null;
            mm.PerformSwitch(1, out _, out _);
            mm.TriggerEngagement();
            mm.DispatchQuickConvoy();
        }
        yield return new WaitForSecondsRealtime(2.0f);

        var frameSw = Stopwatch.StartNew();
        var totalSw = Stopwatch.StartNew();
        int issued = 0;
        double nextIssueSec = 1.2;

        while (true)
        {
            yield return null;
            frameSw.Stop();
            double dtMs = frameSw.Elapsed.TotalMilliseconds;
            frameSw.Restart();

            benchFrameDtsMs.Add(dtMs);
            benchFrameBusy.Add(isRequestBusy);

            if (!isBaseline && issued < targetRequests && !isRequestBusy && totalSw.Elapsed.TotalSeconds >= nextIssueSec)
            {
                TriggerJudgmentNow(maxTokens, timeoutMs);
                issued++;
                nextIssueSec = totalSw.Elapsed.TotalSeconds + 2.4;
            }

            if (isBaseline && totalSw.Elapsed.TotalSeconds >= 16.0) break;
            if (!isBaseline && issued >= targetRequests && !isRequestBusy && totalSw.Elapsed.TotalSeconds >= nextIssueSec - 0.8) break;
            if (totalSw.Elapsed.TotalSeconds >= 75.0) break;

            if (benchFrameDtsMs.Count > 20 && benchFrameDtsMs.Count % 20 == 0)
            {
                double sum = 0.0;
                int start = Math.Max(0, benchFrameDtsMs.Count - 40);
                for (int i = start; i < benchFrameDtsMs.Count; i++) sum += benchFrameDtsMs[i];
                benchLastFps = (float)((benchFrameDtsMs.Count - start) / (sum / 1000.0));
            }
        }

        if (captureShots && !benchScreenshotCaptured)
        {
            yield return CaptureBenchScreenshotCoroutine();
        }

        ulong hash = (mm != null && mm.Session != null) ? mm.Session.ComputeCampaignHash() : (bootstrap?.World?.LastStateHash ?? 0UL);
        int finalTick = (mm != null && mm.Session != null) ? mm.Session.GlobalTick : (bootstrap?.World?.CurrentTick ?? 0);
        WriteBenchOutputs(outDir, label, "city10a", isBaseline, maxTokens, timeoutMs, vsync, hash, finalTick);
    }

    IEnumerator CaptureBenchScreenshotCoroutine()
    {
        if (string.IsNullOrEmpty(benchScreenshotPath))
        {
            benchScreenshotCaptured = true;
            yield break;
        }
        yield return new WaitForEndOfFrame();
        var tex = ScreenCapture.CaptureScreenshotAsTexture();
        if (tex != null)
        {
            File.WriteAllBytes(benchScreenshotPath, tex.EncodeToPNG());
            Destroy(tex);
        }
        benchScreenshotCaptured = true;
    }

    void WriteBenchOutputs(
        string outDir,
        string label,
        string scene,
        bool isBaseline,
        int maxTokens,
        int timeoutMs,
        int vsync,
        ulong finalHash,
        int finalTick)
    {
        // CSV frame trace
        var csv = new StringBuilder(benchFrameDtsMs.Count * 20);
        csv.Append("frame_idx,dt_ms,llm_busy\n");
        for (int i = 0; i < benchFrameDtsMs.Count; i++)
        {
            csv.AppendFormat(CultureInfo.InvariantCulture, "{0},{1:0.000},{2}\n", i, benchFrameDtsMs[i], benchFrameBusy[i] ? 1 : 0);
        }
        File.WriteAllText(Path.Combine(outDir, $"frame_trace_{label}.csv"), csv.ToString(), new UTF8Encoding(false));

        ComputeWindowStats(benchFrameDtsMs, benchFrameBusy, null, out double allAvgFps, out double allLow1Fps, out double allP95Ms, out double allP99Ms, out double allMaxMs, out int allHitch33, out int allHitch50, out int allCount);
        ComputeWindowStats(benchFrameDtsMs, benchFrameBusy, false, out double idleAvgFps, out double idleLow1Fps, out double idleP95Ms, out double idleP99Ms, out double idleMaxMs, out int idleHitch33, out int idleHitch50, out int idleCount);
        ComputeWindowStats(benchFrameDtsMs, benchFrameBusy, true, out double busyAvgFps, out double busyLow1Fps, out double busyP95Ms, out double busyP99Ms, out double busyMaxMs, out int busyHitch33, out int busyHitch50, out int busyCount);

        double fpsDropPct = (!isBaseline && idleAvgFps > 0.1 && busyCount > 0)
            ? (idleAvgFps - busyAvgFps) / idleAvgFps * 100.0
            : 0.0;

        double coldLatencyMs = benchJudgments.Count > 0 ? benchJudgments[0].WallLatencyMs : 0.0;
        double warmLatSum = 0.0, promptSum = 0.0, predSum = 0.0, tokSecSum = 0.0, cacheSum = 0.0;
        var warmLats = new List<double>();
        int liveCount = 0, fbCount = 0;
        for (int i = 0; i < benchJudgments.Count; i++)
        {
            var r = benchJudgments[i];
            if (r.Source == "LIVE_LLM") liveCount++; else fbCount++;
            if (i > 0 || benchJudgments.Count == 1)
            {
                warmLats.Add(r.WallLatencyMs);
                warmLatSum += r.WallLatencyMs;
                promptSum += r.PromptMs;
                predSum += r.PredictMs;
                tokSecSum += r.TokensPerSec;
                cacheSum += r.CachedTokens;
            }
        }
        int warmN = Math.Max(1, warmLats.Count);
        warmLats.Sort();
        double warmAvgLat = warmLats.Count > 0 ? warmLatSum / warmN : 0.0;
        double warmP95Lat = warmLats.Count > 0 ? warmLats[Math.Min(warmLats.Count - 1, (int)(warmLats.Count * 0.95))] : 0.0;
        double avgPromptMs = warmLats.Count > 0 ? promptSum / warmN : 0.0;
        double avgPredictMs = warmLats.Count > 0 ? predSum / warmN : 0.0;
        double avgTokPerSec = warmLats.Count > 0 ? tokSecSum / warmN : 0.0;
        double avgCachedTok = warmLats.Count > 0 ? cacheSum / warmN : 0.0;

        string sampleCommentary = benchJudgments.Count > 0 ? benchJudgments[benchJudgments.Count - 1].BetaCommentary : "";
        string sampleSource = benchJudgments.Count > 0 ? benchJudgments[benchJudgments.Count - 1].Source : "NONE";

        var jsb = new StringBuilder(1024);
        jsb.Append("{\n");
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"label\": \"{0}\",\n", label);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"scene\": \"{0}\",\n", scene);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"vsync\": {0},\n", vsync);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"max_tokens\": {0},\n", maxTokens);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"timeout_ms\": {0},\n", timeoutMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"overall_frames\": {0},\n", allCount);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"overall_avg_fps\": {0:0.00},\n", allAvgFps);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"overall_low1_fps\": {0:0.00},\n", allLow1Fps);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"overall_p95_ms\": {0:0.00},\n", allP95Ms);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"overall_p99_ms\": {0:0.00},\n", allP99Ms);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"overall_max_ms\": {0:0.00},\n", allMaxMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"overall_hitch_33ms\": {0},\n", allHitch33);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"overall_hitch_50ms\": {0},\n", allHitch50);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"idle_frames\": {0},\n", idleCount);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"idle_avg_fps\": {0:0.00},\n", idleAvgFps);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"idle_low1_fps\": {0:0.00},\n", idleLow1Fps);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"busy_frames\": {0},\n", busyCount);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"busy_avg_fps\": {0:0.00},\n", busyAvgFps);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"busy_low1_fps\": {0:0.00},\n", busyLow1Fps);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"busy_p99_ms\": {0:0.00},\n", busyP99Ms);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"busy_max_ms\": {0:0.00},\n", busyMaxMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"fps_drop_pct\": {0:0.00},\n", fpsDropPct);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"requests_total\": {0},\n", benchJudgments.Count);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"live_llm_count\": {0},\n", liveCount);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"fallback_count\": {0},\n", fbCount);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"cold_latency_ms\": {0:0.00},\n", coldLatencyMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"warm_avg_latency_ms\": {0:0.00},\n", warmAvgLat);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"warm_p95_latency_ms\": {0:0.00},\n", warmP95Lat);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"avg_prompt_ms\": {0:0.00},\n", avgPromptMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"avg_predict_ms\": {0:0.00},\n", avgPredictMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"avg_tok_per_sec\": {0:0.00},\n", avgTokPerSec);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"warm_cached_tokens_avg\": {0:0.0},\n", avgCachedTok);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"max_main_thread_cost_ms\": {0:0.000},\n", benchMaxMainThreadMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"final_sim_tick\": {0},\n", finalTick);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"final_sim_hash\": \"{0:X16}\",\n", finalHash);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"last_source\": \"{0}\",\n", sampleSource);
        jsb.Append("  \"sample_commentary\": \"");
        LlamaServerHttpProvider.AppendJsonEscaped(jsb, sampleCommentary);
        jsb.Append("\"\n}\n");

        File.WriteAllText(Path.Combine(outDir, $"bench10b_{label}.json"), jsb.ToString(), new UTF8Encoding(false));
        Debug.Log($"[Stage10B] {label}: overallFPS={allAvgFps:0.0} (idle={idleAvgFps:0.0} busy={busyAvgFps:0.0} drop={fpsDropPct:0.1}%) cold={coldLatencyMs:0}ms warm={warmAvgLat:0}ms live={liveCount}/{benchJudgments.Count} mainMax={benchMaxMainThreadMs:0.00}ms");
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
