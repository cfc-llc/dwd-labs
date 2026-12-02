using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Dwd.SimCore;
using UnityEngine;
using UnityEngine.InputSystem;
using Debug = UnityEngine.Debug;

/// <summary>
/// Stage 16: Physical Explosions (4-layer procedural synth + 343 m/s speed-of-sound + material debris)
/// & Real-Time Tactical Radio Voice Lab (Kokoro CPU + Qwen3-TTS GPU + Local LLM -> Radio DSP).
/// Entry: Play_16_AudioLab.bat / --audiolab / --bench16-audio / [F7].
/// </summary>
public class Stage16AudioLabController : MonoBehaviour
{
    public Stage9ARtsBootstrap bootstrap;
    public bool IsActive { get; private set; }
    public AcousticPhysicsWorld World { get; private set; }

    public enum TtsEngineMode
    {
        PhraseBankZeroVram = 0,
        Qwen3BaseCloneStream = 1,
        Qwen3VoiceDesignStream = 2,
        KokoroCpu = 3
    }
    public enum TextSourceMode { RuleTemplate = 0, LocalLlm = 1 }

    const float WorldOffsetX = -185f;
    const float WorldOffsetY = 30f;
    const float WorldOffsetZ = -185f;
    const float FixedSimDt = 0.05f;
    const int TtsPort = 18160;
    const int LlmPort = 18161;

    static readonly string[] RoleNames =
    {
        "洞幺·铁锤排长",
        "洞两·红隼观察",
        "拐两·猎犬突击",
        "拐四·牦牛车长"
    };

    static readonly string[] EmotionNames =
    {
        "冷静·巡逻",
        "警戒·发现敌军",
        "惊恐·遭遇突袭",
        "绝境·残血求援",
        "狂喜·击毁目标"
    };

    static readonly string[] EmotionKeys = { "calm", "alert", "panic", "desperate", "victory" };

    // Runtime controls
    BlastAudioSourceMode blastSourceMode = BlastAudioSourceMode.HybridRealDry;
    RadioPresetMode radioPreset = RadioPresetMode.AnalogVhfFm;
    TtsEngineMode voiceEngine = TtsEngineMode.Qwen3BaseCloneStream;
    TextSourceMode textSource = TextSourceMode.RuleTemplate;
    bool englishRadioMode;
    bool radioTonesEnabled = true;
    bool combatAmbienceEnabled = true;
    AudioOrdnanceKind selectedOrdnance = AudioOrdnanceKind.Howitzer155mm;
    AudioSurfaceMaterial selectedMaterial = AudioSurfaceMaterial.Steel;
    int selectedRoleId = 0;
    RadioEmotionState selectedEmotion = RadioEmotionState.Alert;
    float jammingLevel = 0f;
    readonly DrySampleBank dryBank = new DrySampleBank();
    readonly TacticalPhraseBank phraseBank = new TacticalPhraseBank();
    readonly CombatAmbienceBank ambienceBank = new CombatAmbienceBank();

    // Telemetry & sidecar status
    Process ownedTtsProc;
    Process ownedLlmProc;
    static readonly HttpClient SharedHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(75) };
    bool lastLineFromLlm;
    bool ttsOnline;
    bool qwenReady;
    bool llmOnline;
    string ttsStatusText = "检测中...";
    string llmStatusText = "按需启动 (0显存CPU)";
    double lastLlmMs;
    double lastTtfaMs;
    double lastTtsMs;
    double lastTtsRtf;
    double lastAudioSec;
    double lastTtsVramMb;
    string lastSpeakerTag = "-";
    string lastBroadcastLine = "等待无线电呼入...";
    string lastBlastTelemetry = "155mm | 钢靶 | 等待开火";
    bool isSynthesizing;
    float synthStartRealtime;
    float activeSpeakerRingTimer;
    int activeSpeakerUnit = -1;

    // Audio components
    GameObject labRoot;
    GameObject audioBusRoot;
    AudioSource radioSource;
    AudioSource pttSource;
    MilitaryRadioDspFilter radioFilter;
    readonly List<AudioSource> blastPool = new List<AudioSource>(12);
    int blastPoolCursor;
    readonly AudioClip[] pttClipCache = new AudioClip[12]; // [preset * 4 + tones * 2 + (on ? 1 : 0)]
    AudioClip lastVoiceClip;
    float lastVoiceAudioSec;
    int lastVoiceRoleId;
    float carrierReleaseAt;
    readonly List<AudioClip> runtimeClips = new List<AudioClip>(64);
    float sidechainDuckMul = 1f;
    float blastBusRms;
    readonly List<string> radioLog = new List<string>(24);

    // 3D visuals
    Material sandMat, padMat, steelMat, concreteMat, waterMat, ringCyanMat, fireballMat, yellowMat, speakerBeaconMat;
    readonly List<MeshRenderer> speakerBeacons = new List<MeshRenderer>(4);
    readonly Vector3[] speakerLocalPos =
    {
        new Vector3(-11f, 0.8f, -10f),
        new Vector3(-11f, 0.8f, -3.5f),
        new Vector3(-11f, 0.8f,  3.5f),
        new Vector3(-11f, 0.8f, 10f)
    };
    readonly List<WavefrontRingVis> wavefronts = new List<WavefrontRingVis>(24);
    readonly List<FireballVis> fireballs = new List<FireballVis>(24);
    Mesh ringMesh;

    // Simulation & Camera
    float simAccum;
    float smoothedFps = 60f;
    float fpsAccumTime;
    int fpsAccumFrames;
    float orbitYaw = 68f;
    float orbitPitch = 22f;
    float orbitDist = 36f;
    Vector3 focusLocal = new Vector3(12f, 2f, 0f);
    bool rmbDraggingCam;
    Vector2 rmbLastPos;
    string savedAtmosphereState = "noon";

    // GUI
    Texture2D whiteTex, btnNormTex, btnHoverTex, btnActiveTex, btnPrimaryTex, btnPrimaryHoverTex, btnBusyTex, btnReplayTex, btnReplayHoverTex;
    GUIStyle titleStyle, bodyStyle, smallStyle, btnStyle, btnSmallStyle, btnActiveStyle, btnPrimaryStyle, btnBusyStyle, btnReplayStyle, badgeStyle;
    Rect topBarRect, leftPanelRect, rightPanelRect, scopeRect;
    Vector2 logScroll;
    bool pendingSpeakQueueDone;

    class WavefrontRingVis
    {
        public GameObject Go;
        public Vector3 Origin;
        public float SpeedMps;
        public float Radius;
        public float MaxRadius;
        public float ExpireAt;
    }

    class FireballVis
    {
        public GameObject Go;
        public float Age;
        public float MaxLife;
        public float PeakScale;
    }

    float GetUiScale()
    {
        if (bootstrap != null && bootstrap.IsAutomatedMode)
            return Mathf.Clamp(Screen.height / 980f, 0.95f, 1.15f);
        return Mathf.Clamp(Mathf.Min(Screen.width / 1540f, Screen.height / 900f), 0.90f, 1.30f);
    }

    public bool IsPointerOverGui(Vector2 guiPt)
    {
        if (!IsActive) return false;
        return topBarRect.Contains(guiPt) || leftPanelRect.Contains(guiPt) || rightPanelRect.Contains(guiPt) || scopeRect.Contains(guiPt);
    }

    void Start()
    {
        if (!bootstrap) bootstrap = FindFirstObjectByType<Stage9ARtsBootstrap>();
        if (HasFlag("--audiolab") && !HasFlag("--bench16-audio"))
            EnterLab();
    }

    public void ToggleActive()
    {
        if (IsActive) ExitLab();
        else EnterLab();
    }

    public void EnterLab()
    {
        if (IsActive) return;
        IsActive = true;
        if (bootstrap != null && bootstrap.stage8Controller != null)
            savedAtmosphereState = bootstrap.stage8Controller.currentState ?? "noon";

        EnsureAudioInfrastructure();
        EnsureMaterials();
        if (bootstrap != null && bootstrap.stage8Controller != null)
            bootstrap.stage8Controller.SetState("noon");

        World = new AcousticPhysicsWorld { SpeedOfSoundEnabled = true, ListenerXMm = 0, ListenerZMm = 0 };
        BuildRangeEnvironment();
        UpdateCamera();
        StartCoroutine(BootTtsSidecarRoutine(preloadQwen: true));
    }

    public void ExitLab()
    {
        if (!IsActive) return;
        IsActive = false;
        ShutdownSidecars();
        DestroyLabObjects();
        if (bootstrap != null && bootstrap.stage8Controller != null)
            bootstrap.stage8Controller.SetState(string.IsNullOrEmpty(savedAtmosphereState) ? "noon" : savedAtmosphereState);
    }

    void OnDestroy()
    {
        ShutdownSidecars();
        DestroyLabObjects();
        void DestroyTex(ref Texture2D t) { if (t != null) { Destroy(t); t = null; } }
        for (int i = 0; i < pttClipCache.Length; i++)
        {
            if (pttClipCache[i] != null) { Destroy(pttClipCache[i]); pttClipCache[i] = null; }
        }
        if (ringMesh != null) { Destroy(ringMesh); ringMesh = null; }
        DestroyTex(ref whiteTex);
        DestroyTex(ref btnNormTex); DestroyTex(ref btnHoverTex); DestroyTex(ref btnActiveTex);
        DestroyTex(ref btnPrimaryTex); DestroyTex(ref btnPrimaryHoverTex);
        DestroyTex(ref btnBusyTex); DestroyTex(ref btnReplayTex); DestroyTex(ref btnReplayHoverTex);
    }

    void EnsureAudioInfrastructure()
    {
        dryBank.EnsureLoaded();
        phraseBank.EnsureLoaded();
        ambienceBank.EnsureLoaded();
        Camera cam = (bootstrap != null && bootstrap.cameraController != null && bootstrap.cameraController.cam != null)
            ? bootstrap.cameraController.cam
            : Camera.main;
        if (cam != null && cam.GetComponent<AudioListener>() == null)
            cam.gameObject.AddComponent<AudioListener>();
        AudioListener.pause = false;
        AudioListener.volume = 1f;

        if (audioBusRoot == null)
        {
            audioBusRoot = new GameObject("Stage16_AudioBusRoot");
            audioBusRoot.transform.SetParent(transform, false);

            var radioGo = new GameObject("RadioChannelSource");
            radioGo.transform.SetParent(audioBusRoot.transform, false);
            radioSource = radioGo.AddComponent<AudioSource>();
            radioSource.spatialBlend = 0f;
            radioSource.playOnAwake = false;
            radioSource.volume = 0.95f;
            radioFilter = radioGo.AddComponent<MilitaryRadioDspFilter>();
            radioFilter.CarrierOpen = false;
            radioFilter.JammingLevel = jammingLevel;
            radioFilter.PresetIndex = (int)radioPreset;
            radioFilter.AmbienceBank = ambienceBank;
            radioFilter.CombatAmbienceEnabled = combatAmbienceEnabled;
            radioFilter.AmbienceMood = 0;

            var pttGo = new GameObject("PttClickSource");
            pttGo.transform.SetParent(audioBusRoot.transform, false);
            pttSource = pttGo.AddComponent<AudioSource>();
            pttSource.spatialBlend = 0f;
            pttSource.playOnAwake = false;
            pttSource.volume = 0.65f;

            for (int p = 0; p < 3; p++)
            {
                for (int t = 0; t < 2; t++)
                {
                    for (int o = 0; o < 2; o++)
                        pttClipCache[p * 4 + t * 2 + o] = ProceduralAudioDsp.BuildPttClickClip(o == 1, (RadioPresetMode)p, t == 1);
                }
            }

            blastPool.Clear();
            for (int i = 0; i < 12; i++)
            {
                var bg = new GameObject($"BlastSource_{i}");
                bg.transform.SetParent(audioBusRoot.transform, false);
                var src = bg.AddComponent<AudioSource>();
                src.spatialBlend = 0f; // We synthesize azimuth stereo panning & physical attenuation explicitly!
                src.playOnAwake = false;
                blastPool.Add(src);
            }
        }
    }

    void EnsureMaterials()
    {
        Shader litSh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        Material MakeLit(Color c, float sm = 0.25f, float mt = 0.05f, Color? em = null)
        {
            var m = new Material(litSh) { enableInstancing = true };
            m.color = c;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", sm);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", mt);
            if (em.HasValue) { m.EnableKeyword("_EMISSION"); m.SetColor("_EmissionColor", em.Value); }
            return m;
        }
        if (sandMat == null)
        {
            sandMat = MakeLit(new Color(0.56f, 0.44f, 0.30f), 0.08f, 0f);
            padMat = MakeLit(new Color(0.22f, 0.24f, 0.27f), 0.16f, 0.04f);
            steelMat = MakeLit(new Color(0.44f, 0.50f, 0.58f), 0.65f, 0.85f);
            concreteMat = MakeLit(new Color(0.52f, 0.50f, 0.47f), 0.12f, 0f);
            waterMat = MakeLit(new Color(0.10f, 0.34f, 0.46f), 0.85f, 0.05f);
            ringCyanMat = MakeLit(new Color(0.18f, 0.90f, 1.0f), 0.6f, 0f, new Color(0.35f, 2.2f, 2.8f));
            fireballMat = MakeLit(new Color(1.0f, 0.58f, 0.16f), 0.2f, 0f, new Color(2.8f, 1.1f, 0.15f));
            yellowMat = MakeLit(new Color(0.95f, 0.78f, 0.16f), 0.2f, 0f);
            speakerBeaconMat = MakeLit(new Color(0.20f, 0.86f, 0.45f), 0.5f, 0f, new Color(0.25f, 1.6f, 0.55f));
        }
        if (ringMesh == null) ringMesh = BuildAnnulusMesh(48, 0.94f, 1.0f);
    }

    static Mesh BuildAnnulusMesh(int segs, float innerR, float outerR)
    {
        var m = new Mesh { name = "Stage16_RingMesh" };
        var v = new Vector3[segs * 2];
        var t = new int[segs * 6];
        for (int i = 0; i < segs; i++)
        {
            float a = i * Mathf.PI * 2f / segs;
            float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
            v[i * 2] = new Vector3(ca * innerR, 0.12f, sa * innerR);
            v[i * 2 + 1] = new Vector3(ca * outerR, 0.12f, sa * outerR);
            int nx = (i + 1) % segs;
            int b = i * 6;
            t[b] = i * 2; t[b + 1] = nx * 2 + 1; t[b + 2] = i * 2 + 1;
            t[b + 3] = i * 2; t[b + 4] = nx * 2; t[b + 5] = nx * 2 + 1;
        }
        m.vertices = v;
        m.triangles = t;
        m.RecalculateNormals();
        m.RecalculateBounds();
        return m;
    }

    void DestroyLabObjects()
    {
        speakerBeacons.Clear();
        wavefronts.Clear();
        fireballs.Clear();
        for (int i = 0; i < runtimeClips.Count; i++)
            if (runtimeClips[i] != null) Destroy(runtimeClips[i]);
        runtimeClips.Clear();
        if (labRoot != null) { Destroy(labRoot); labRoot = null; }
        if (audioBusRoot != null) { Destroy(audioBusRoot); audioBusRoot = null; }
    }

    void BuildRangeEnvironment()
    {
        if (labRoot != null) Destroy(labRoot);
        labRoot = new GameObject("Stage16_AudioLab_Root");
        labRoot.transform.position = new Vector3(WorldOffsetX, WorldOffsetY, WorldOffsetZ);

        // Desert terrain plane (large enough for 260m shots)
        var sand = GameObject.CreatePrimitive(PrimitiveType.Plane);
        sand.name = "AcousticDesertTerrain";
        sand.transform.SetParent(labRoot.transform, false);
        sand.transform.localPosition = new Vector3(110f, -0.05f, 0f);
        sand.transform.localScale = new Vector3(60f, 1f, 35f);
        sand.GetComponent<MeshRenderer>().sharedMaterial = sandMat;

        // Command Post Platform at listener (0,0,0)
        var cmdPad = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cmdPad.transform.SetParent(labRoot.transform, false);
        cmdPad.transform.localPosition = new Vector3(-6f, -0.15f, 0f);
        cmdPad.transform.localScale = new Vector3(18f, 0.35f, 26f);
        cmdPad.GetComponent<MeshRenderer>().sharedMaterial = padMat;

        // 4 Material & Distance Targets along East range (+X = 18m, 85m, 180m, 260m)
        void MakeTarget(string n, float x, float z, Vector3 ls, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = n;
            go.transform.SetParent(labRoot.transform, false);
            go.transform.localPosition = new Vector3(x, ls.y * 0.5f, z);
            go.transform.localScale = ls;
            go.GetComponent<MeshRenderer>().sharedMaterial = mat;
        }
        MakeTarget("Target_18m_Steel", 18f, -4f, new Vector3(3.6f, 3.2f, 5.5f), steelMat);
        MakeTarget("Target_85m_Concrete", 85f, 4f, new Vector3(5.5f, 4.2f, 7.2f), concreteMat);
        MakeTarget("Target_180m_SandDune", 180f, -5f, new Vector3(10f, 3.8f, 12f), sandMat);

        // 260m Water basin & steel buoy
        var pond = GameObject.CreatePrimitive(PrimitiveType.Cube);
        pond.name = "WaterBasin_260m";
        pond.transform.SetParent(labRoot.transform, false);
        pond.transform.localPosition = new Vector3(260f, 0.02f, 6f);
        pond.transform.localScale = new Vector3(24f, 0.1f, 22f);
        pond.GetComponent<MeshRenderer>().sharedMaterial = waterMat;
        MakeTarget("Target_260m_WaterBuoy", 260f, 6f, new Vector3(3.2f, 2.8f, 3.2f), steelMat);

        // Distance Arc Markers at 18m, 85m, 180m
        float[] arcDists = { 18f, 85f, 180f };
        for (int i = 0; i < arcDists.Length; i++)
        {
            var bar = GameObject.CreatePrimitive(PrimitiveType.Cube);
            bar.name = $"DistLine_{arcDists[i]}m";
            bar.transform.SetParent(labRoot.transform, false);
            bar.transform.localPosition = new Vector3(arcDists[i], 0.03f, 0f);
            bar.transform.localScale = new Vector3(0.35f, 0.05f, 26f);
            Destroy(bar.GetComponent<Collider>());
            bar.GetComponent<MeshRenderer>().sharedMaterial = yellowMat;
        }

        // 4 Soldier/Vehicle Radio Posts near command line
        speakerBeacons.Clear();
        for (int i = 0; i < 4; i++)
        {
            var post = new GameObject($"RadioUnit_{i}");
            post.transform.SetParent(labRoot.transform, false);
            post.transform.localPosition = new Vector3(speakerLocalPos[i].x, 0f, speakerLocalPos[i].z);

            var body = GameObject.CreatePrimitive(PrimitiveType.Cube);
            body.transform.SetParent(post.transform, false);
            body.transform.localPosition = new Vector3(0f, 0.7f, 0f);
            body.transform.localScale = i == 3 ? new Vector3(3.2f, 1.4f, 2.2f) : new Vector3(0.95f, 1.45f, 0.95f);
            body.GetComponent<MeshRenderer>().sharedMaterial = i % 2 == 0 ? steelMat : concreteMat;

            var ring = new GameObject("SpeakerRing");
            ring.transform.SetParent(post.transform, false);
            ring.transform.localPosition = new Vector3(0f, 2.1f, 0f);
            ring.transform.localScale = new Vector3(1.8f, 1f, 1.8f);
            ring.AddComponent<MeshFilter>().sharedMesh = ringMesh;
            var rmr = ring.AddComponent<MeshRenderer>();
            rmr.sharedMaterial = speakerBeaconMat;
            rmr.enabled = false;
            speakerBeacons.Add(rmr);
        }
    }

    // ==================== Sidecar Process Management ====================

    static void KillProcessTree(Process proc)
    {
        if (proc == null) return;
        try
        {
            if (!proc.HasExited)
            {
                try
                {
                    using (var killer = Process.Start(new ProcessStartInfo
                    {
                        FileName = "taskkill.exe",
                        Arguments = $"/F /T /PID {proc.Id}",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    }))
                    {
                        killer?.WaitForExit(1500);
                    }
                }
                catch { }
                if (!proc.HasExited) proc.Kill();
            }
            proc.Dispose();
        }
        catch { }
    }

    public void ShutdownSidecars()
    {
        KillProcessTree(ownedTtsProc);
        ownedTtsProc = null;
        KillProcessTree(ownedLlmProc);
        ownedLlmProc = null;
        ttsOnline = false;
        llmOnline = false;
    }

    IEnumerator BootTtsSidecarRoutine(bool preloadQwen)
    {
        ttsStatusText = "正在检查本地 TTS 服务...";
        Task<string> probe = TryGetHealthJsonAsync($"http://127.0.0.1:{TtsPort}/health");
        while (!probe.IsCompleted) yield return null;

        if (!string.IsNullOrEmpty(probe.Result))
        {
            ParseTtsHealth(probe.Result);
            if (preloadQwen && ttsOnline && !qwenReady)
                StartCoroutine(PollQwenWarmupRoutine());
            yield break;
        }

        string pyExe = @"C:\Dwd\audio_runtime\venv\Scripts\python.exe";
        string srvPy = @"C:\Dwd\audio_runtime\tts_server.py";
        if (!File.Exists(pyExe) || !File.Exists(srvPy))
        {
            ttsStatusText = "未找到 C:\\Dwd\\audio_runtime";
            ttsOnline = false;
            yield break;
        }

        ttsStatusText = preloadQwen ? "正在启动后端并预热 Qwen3-1.7B (CUDA图约18s)..." : "启动 Kokoro CPU 语音服务中...";
        try
        {
            int selfPid = Process.GetCurrentProcess().Id;
            var psi = new ProcessStartInfo
            {
                FileName = pyExe,
                Arguments = $"\"{srvPy}\" --port {TtsPort} --parent-pid {selfPid}" + (preloadQwen ? " --preload-qwen" : ""),
                WorkingDirectory = @"C:\Dwd\audio_runtime",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = false,
                RedirectStandardError = false
            };
            ownedTtsProc = Process.Start(psi);
        }
        catch (Exception ex)
        {
            ttsStatusText = "TTS 启动失败: " + ex.Message;
            yield break;
        }

        float deadline = Time.realtimeSinceStartup + 25f;
        while (Time.realtimeSinceStartup < deadline)
        {
            Task<string> poll = TryGetHealthJsonAsync($"http://127.0.0.1:{TtsPort}/health");
            while (!poll.IsCompleted) yield return null;
            if (!string.IsNullOrEmpty(poll.Result))
            {
                ParseTtsHealth(poll.Result);
                if (preloadQwen && ttsOnline && !qwenReady)
                    StartCoroutine(PollQwenWarmupRoutine());
                yield break;
            }
            yield return new WaitForSecondsRealtime(0.4f);
        }
        ttsStatusText = "TTS 启动超时";
    }

    bool qwenWarmupPolling;
    IEnumerator PollQwenWarmupRoutine()
    {
        if (qwenWarmupPolling) yield break;
        qwenWarmupPolling = true;
        float deadline = Time.realtimeSinceStartup + 75f;
        while (IsActive && ttsOnline && !qwenReady && Time.realtimeSinceStartup < deadline)
        {
            yield return new WaitForSecondsRealtime(0.8f);
            Task<string> poll = TryGetHealthJsonAsync($"http://127.0.0.1:{TtsPort}/health");
            while (!poll.IsCompleted) yield return null;
            if (!string.IsNullOrEmpty(poll.Result))
                ParseTtsHealth(poll.Result);
        }
        qwenWarmupPolling = false;
    }

    IEnumerator EnsureLocalLlmRunningRoutine()
    {
        if (llmOnline) yield break;
        Task<string> probe = TryGetHealthJsonAsync($"http://127.0.0.1:{LlmPort}/health");
        while (!probe.IsCompleted) yield return null;
        if (!string.IsNullOrEmpty(probe.Result))
        {
            llmOnline = true;
            llmStatusText = "Qwen3-0.6B 就绪 (CPU · 0显存)";
            yield break;
        }

        string exe = @"C:\Dwd\llm_runtime\llama-b12855-vulkan\llama-server.exe";
        string model = @"C:\Dwd\llm_runtime\models\Qwen3-0.6B-Q4_K_M.gguf";
        if (!File.Exists(exe) || !File.Exists(model))
        {
            llmStatusText = "缺少 Qwen3-0.6B GGUF";
            yield break;
        }

        llmStatusText = "启动本地 Qwen3-0.6B 战报生成中...";
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"-m \"{model}\" --host 127.0.0.1 --port {LlmPort} --ctx-size 1024 -ngl 0 --reasoning-budget 0 -np 1",
                WorkingDirectory = Path.GetDirectoryName(exe),
                UseShellExecute = false,
                CreateNoWindow = true
            };
            ownedLlmProc = Process.Start(psi);
        }
        catch (Exception ex)
        {
            llmStatusText = "LLM 启动失败: " + ex.Message;
            yield break;
        }

        float deadline = Time.realtimeSinceStartup + 25f;
        while (Time.realtimeSinceStartup < deadline)
        {
            Task<string> poll = TryGetHealthJsonAsync($"http://127.0.0.1:{LlmPort}/health");
            while (!poll.IsCompleted) yield return null;
            if (!string.IsNullOrEmpty(poll.Result))
            {
                llmOnline = true;
                llmStatusText = "Qwen3-0.6B 就绪 (CPU · 0显存)";
                yield break;
            }
            yield return new WaitForSecondsRealtime(0.4f);
        }
        llmStatusText = "LLM 启动超时 (退回规则模板)";
    }

    static async Task<string> TryGetHealthJsonAsync(string url)
    {
        try
        {
            using (var resp = await SharedHttp.GetAsync(url))
            {
                if (!resp.IsSuccessStatusCode) return null;
                return await resp.Content.ReadAsStringAsync();
            }
        }
        catch { return null; }
    }

    void ParseTtsHealth(string json)
    {
        ttsOnline = json.Contains("\"kokoro_ready\": true") || json.Contains("\"kokoro_ready\":true");
        qwenReady = json.Contains("\"qwen_ready\": true") || json.Contains("\"qwen_ready\":true");
        bool qLoading = json.Contains("\"qwen_loading\": true") || json.Contains("\"qwen_loading\":true");
        ttsStatusText = ttsOnline
            ? (qwenReady ? $"Qwen3-1.7B流式(<0.5s首包) + 词库({phraseBank.LoadedCount}条) 就绪"
                : (qLoading ? "正在预热 Qwen3-1.7B 流式CUDA图 (~14s，可先用0显存词库)..."
                    : $"词库({phraseBank.LoadedCount}条)/Kokoro就绪 | GPU模型按需首载"))
            : $"离线模式 (0显存词库={phraseBank.LoadedCount}条)";
    }

    // ==================== Explosion Triggering & Visual/Audio Sync ====================

    public void FireBlastAt(AudioOrdnanceKind ord, AudioSurfaceMaterial mat, float distMeters, float zOffsetMeters)
    {
        var ev = World.TriggerBlast(ord, mat, Mathf.RoundToInt(distMeters * 1000f), Mathf.RoundToInt(zOffsetMeters * 1000f));
        SpawnExplosionFlash(ev);
        lastBlastTelemetry = $"{ord} | {mat} | 距离={distMeters:0}m | 延迟={(ev.ArrivalTick - ev.TriggerTick) * 50}ms | 低通={ev.LowPassCutoffHz}Hz | 超压={ev.OverpressureKpa}kPa";
    }

    public void FireBarrageBurst()
    {
        FireBlastAt(AudioOrdnanceKind.Howitzer155mm, AudioSurfaceMaterial.Steel, 18f, -4f);
        FireBlastAt(AudioOrdnanceKind.TankApfsds125mm, AudioSurfaceMaterial.Concrete, 85f, 4f);
        FireBlastAt(AudioOrdnanceKind.Howitzer155mm, AudioSurfaceMaterial.Sand, 180f, -5f);
        FireBlastAt(AudioOrdnanceKind.FuelDepotCookOff, AudioSurfaceMaterial.Water, 260f, 6f);
    }

    void SpawnExplosionFlash(in AcousticPropagationEvent ev)
    {
        if (labRoot == null) return;
        Vector3 origin = new Vector3(ev.OriginXMm / 1000f, 1.2f, ev.OriginZMm / 1000f);

        float peakScale = ev.Ordnance == AudioOrdnanceKind.FuelDepotCookOff ? 9.5f
                        : (ev.Ordnance == AudioOrdnanceKind.Howitzer155mm ? 6.5f : 4.2f);
        var fb = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        fb.transform.SetParent(labRoot.transform, false);
        fb.transform.localPosition = origin;
        fb.transform.localScale = Vector3.one * (peakScale * 0.4f);
        Destroy(fb.GetComponent<Collider>());
        fb.GetComponent<MeshRenderer>().sharedMaterial = fireballMat;
        fireballs.Add(new FireballVis { Go = fb, MaxLife = 0.72f, PeakScale = peakScale });

        if (World.SpeedOfSoundEnabled)
        {
            var wf = new GameObject("SoundWavefrontRing");
            wf.transform.SetParent(labRoot.transform, false);
            wf.transform.localPosition = new Vector3(origin.x, 0.15f, origin.z);
            wf.transform.localScale = Vector3.one * 1.5f;
            wf.AddComponent<MeshFilter>().sharedMesh = ringMesh;
            wf.AddComponent<MeshRenderer>().sharedMaterial = ringCyanMat;
            float distM = ev.DistanceMm / 1000f;
            wavefronts.Add(new WavefrontRingVis
            {
                Go = wf,
                Origin = origin,
                SpeedMps = 343f,
                Radius = 1.5f,
                MaxRadius = distM + 14f,
                ExpireAt = Time.realtimeSinceStartup + Mathf.Min(2.4f, (distM + 14f) / 343f + 0.15f)
            });
        }
    }

    void PlayArrivedBlastAudio(in AcousticPropagationEvent ev)
    {
        AudioClip clip = ProceduralAudioDsp.SynthesizeBlastClip(in ev, blastSourceMode, dryBank, World.ListenerXMm, World.ListenerZMm);
        runtimeClips.Add(clip);
        if (runtimeClips.Count > 48)
        {
            if (runtimeClips[0] != null) Destroy(runtimeClips[0]);
            runtimeClips.RemoveAt(0);
        }

        if (blastPool.Count > 0)
        {
            var src = blastPool[blastPoolCursor];
            blastPoolCursor = (blastPoolCursor + 1) % blastPool.Count;
            src.Stop();
            src.clip = clip;
            src.volume = Mathf.Clamp(0.95f * sidechainDuckMul, 0.28f, 1f);
            src.Play();
            blastBusRms = Mathf.Max(blastBusRms, ev.GainPermille / 1000f);
        }

        if (ev.DuckingPermille > 0 && radioFilter != null)
            radioFilter.TriggerBlastMicBleed(ev.DuckingPermille / 1000f);
    }

    // ==================== Real-Time Tactical Voice Synthesis ====================

    static int ComputeAmbienceMood(RadioEmotionState emo, RadioPresetMode preset)
    {
        if (preset == RadioPresetMode.VehicleIntercom) return 2;
        if (emo == RadioEmotionState.Panic || emo == RadioEmotionState.Desperate) return 1;
        return 0;
    }

    AudioClip GetPttClip(bool on)
    {
        int idx = Mathf.Clamp((int)radioPreset, 0, 2) * 4 + (radioTonesEnabled ? 2 : 0) + (on ? 1 : 0);
        return pttClipCache[idx];
    }

    public static string BuildTemplateReport(int roleId, RadioEmotionState emo, int variantIdx = -1)
    {
        bool stutter = variantIdx == 1 || (variantIdx < 0 && UnityEngine.Random.value < 0.42f);
        switch (emo)
        {
            case RadioEmotionState.Calm:
                if (roleId == 0) return "洞幺呼叫，东侧阵地正常，目前无敌情，弹药基数满，完毕。";
                if (roleId == 1) return "洞两观察位，前沿视野清楚，没发现敌方动静，完毕。";
                if (roleId == 2) return "拐两就位，沙丘北侧安静，未见异常目标，完毕。";
                return "拐四车况正常，动力和火控稳，随时可以前出，完毕。";
            case RadioEmotionState.Alert:
                if (roleId == 0) return "注意注意，洞幺发现情况，两点钟两百米有敌装甲纵队，正在逼近，完毕。";
                if (roleId == 1) return "洞两发现目标，北侧洼地有敌炮兵阵地，立即核对坐标，完毕。";
                if (roleId == 2) return "前方坡顶起烟，疑似敌侦察车前出，拐两准备接敌，完毕。";
                return "拐四收到，炮塔已转向两点钟，穿甲弹上膛，请示开火，完毕。";
            case RadioEmotionState.Panic:
                if (roleId == 0) return stutter
                    ? "呼叫呼叫呼叫！我们遭遇袭击！这边，呃，重坦，大批敌重坦冲过来了，快打拦截炮，完毕！"
                    : "呼叫呼叫呼叫！我们遭遇袭击！大批敌重坦向我阵地突进，请求炮火拦截，完毕！";
                if (roleId == 1) return stutter
                    ? "洞两急呼！我们……呃，观测点暴露了，对面重炮砸过来了，快反制，完毕！"
                    : "洞两急呼！我们遭遇袭击，坐标暴露，敌炮火压过来了，重复，立即反制，完毕！";
                if (roleId == 2) return stutter
                    ? "左翼！我们遭遇袭击，这边……呃，至少四辆重坦，压不住了，快打烟，完毕！"
                    : "呼叫呼叫！左翼遭遇袭击，沙坡全是敌战车，压不住了，快打烟掩护，完毕！";
                return stutter
                    ? "拐四中弹！这边……呃，履带断了，车体进烟，附近战车赶紧过来拉一把，完毕！"
                    : "拐四中弹！右侧履带打断，动不了，呼叫附近战车支援，重复，请求掩护，完毕！";
            case RadioEmotionState.Desperate:
                if (roleId == 0) return stutter
                    ? "洞幺，信号快断了！我们，呃，撑不住了，友军听见没有，快派人上来！"
                    : "洞幺急呼！一线快顶不住了，弹药告急，请求立即派预备队增援，完毕！";
                if (roleId == 1) return stutter
                    ? "洞两受损！敌军……呃，冲进百米了，听见就朝我这边压炮火，快！"
                    : "洞两受损！敌步战摸到百米内了，重复，向我方坐标急促射，完毕！";
                if (roleId == 2) return stutter
                    ? "拐两快没弹了！左翼……呃，真顶不住了，只剩最后几发，快给支援！"
                    : "拐两弹药打空！就剩最后一个弹匣，左翼防线快破了，快增援，完毕！";
                return stutter
                    ? "拐四趴窝了！车里……呃，兄弟负伤了，快打发烟弹过来，掩护我们出来！"
                    : "拐四趴窝！车内有人负伤，火控失效，请求打烟掩护乘员撤出，完毕！";
            default: // Victory
                if (roleId == 0) return "命中目标！敌指挥车起火殉爆，前沿防线稳住了，完毕。";
                if (roleId == 1) return "洞两确认摧毁，敌炮兵阵地哑火，重复，威胁解除，完毕。";
                if (roleId == 2) return "敲掉两辆，残敌正在后撤，左翼压力解除，完毕。";
                return "目标彻底瘫痪，拐四车组安全，请示是否继续前压，完毕。";
        }
    }

    public static string BuildEnglishReport(RadioEmotionState emo, int variantIdx = -1)
    {
        bool stutter = variantIdx == 1 || (variantIdx < 0 && UnityEngine.Random.value < 0.42f);
        switch (emo)
        {
            case RadioEmotionState.Calm: return "Hammer One, sector east is quiet, ammo status green, over.";
            case RadioEmotionState.Alert: return "Contact! Two o'clock, two hundred meters, armored column moving north, over.";
            case RadioEmotionState.Panic: return stutter
                ? "Break, break, break! Taking heavy fire, uh, heavy armor pushing right on top of us, send artillery, over!"
                : "Break, break, break! Contact front! Enemy heavy tanks pushing our line, need artillery now, over!";
            case RadioEmotionState.Desperate: return stutter
                ? "Break, break! Hammer Two, out of ammo, uh, enemy inside one hundred meters, send support now, out!"
                : "Break, break! Hammer Two, ammo critical, enemy inside one hundred meters, need immediate support, out!";
            default: return "Splash! Command vehicle burning, enemy pulling back, sector clear, out.";
        }
    }

    static void PickRuleSlots(int roleId, RadioEmotionState emo, out bool urgent, out string sector, out string target, out string action)
    {
        urgent = emo == RadioEmotionState.Panic || emo == RadioEmotionState.Desperate;
        if (emo == RadioEmotionState.Calm) { sector = "mid"; target = "clear"; action = "hold"; }
        else if (emo == RadioEmotionState.Alert) { sector = "mid"; target = "arty"; action = "fire"; }
        else if (emo == RadioEmotionState.Panic) { sector = "close"; target = "armor"; action = "smoke"; }
        else if (emo == RadioEmotionState.Desperate) { sector = "flank"; target = "clear"; action = "push"; }
        else { sector = "close"; target = "kill"; action = "push"; }
        if (roleId == 2 && emo == RadioEmotionState.Panic) sector = "flank";
    }

    public void TriggerSoldierRadioSpeech(int roleId, RadioEmotionState emo, string overrideText = null)
    {
        StartCoroutine(SynthesizeAndPlayRadioRoutine(roleId, emo, overrideText, exportWavBasePath: null));
    }

    public void ReplayLastRadioClip()
    {
        if (lastVoiceClip == null)
        {
            TriggerSoldierRadioSpeech(selectedRoleId, selectedEmotion);
            return;
        }
        PlayClipThroughRadioBus(lastVoiceClip, lastVoiceRoleId, lastVoiceAudioSec);
    }

    IEnumerator SynthesizeAndPlayRadioRoutine(int roleId, RadioEmotionState emo, string overrideText, string exportWavBasePath, int variantIdx = -1)
    {
        if (isSynthesizing) yield break;
        isSynthesizing = true;
        synthStartRealtime = Time.realtimeSinceStartup;
        selectedRoleId = roleId;
        selectedEmotion = emo;
        pendingSpeakQueueDone = false;
        lastLineFromLlm = false;
        lastLlmMs = 0;

        // Track B: Zero-VRAM Structured PhraseBank (<20ms rule or ~250ms CPU LLM JSON slot-filling)
        if (voiceEngine == TtsEngineMode.PhraseBankZeroVram && string.IsNullOrEmpty(overrideText))
        {
            PickRuleSlots(roleId, emo, out bool urgent, out string sec, out string tgt, out string act);
            if (textSource == TextSourceMode.LocalLlm)
            {
                yield return EnsureLocalLlmRunningRoutine();
                if (llmOnline)
                {
                    var llmSw = Stopwatch.StartNew();
                    Task<string> slotTask = RequestLlmJsonSlotsRawAsync(roleId, emo);
                    while (!slotTask.IsCompleted) yield return null;
                    llmSw.Stop();
                    lastLlmMs = llmSw.Elapsed.TotalMilliseconds;
                    if (TryParseLlmSlotJson(ParseLlmChatCompletionJson(slotTask.Result, stripPrefix: false), ref urgent, ref sec, ref tgt, ref act))
                        lastLineFromLlm = true;
                }
            }

            var pbSw = Stopwatch.StartNew();
            float[] mono = phraseBank.SynthesizeSpliced(roleId, urgent, sec, tgt, act, out string assembledText);
            pbSw.Stop();

            double stitchMs = pbSw.Elapsed.TotalMilliseconds;
            lastAudioSec = mono.Length / (double)TacticalPhraseBank.BankSampleRate;
            lastTtfaMs = lastLlmMs + stitchMs;
            lastTtsMs = stitchMs;
            lastTtsRtf = stitchMs / 1000.0 / Math.Max(0.05, lastAudioSec);
            lastTtsVramMb = 0.0;
            lastSpeakerTag = $"phrasebank_r{roleId}_{(urgent ? "urg" : "norm")}";
            lastBroadcastLine = $"[{RoleNames[roleId]} · {EmotionNames[(int)emo]}] {assembledText}";
            World.EnqueueRadioReport(roleId, emo, assembledText, EmotionKeys[(int)emo]);

            if (!string.IsNullOrEmpty(exportWavBasePath))
            {
                ProceduralAudioDsp.ExportWavFile(exportWavBasePath + "_dry.wav", mono, TacticalPhraseBank.BankSampleRate, 1);
                float[] radioOut = ProceduralAudioDsp.ProcessVoiceThroughRadioOffline(
                    mono, TacticalPhraseBank.BankSampleRate, radioPreset, jammingLevel, true,
                    ambienceBank, ComputeAmbienceMood(emo, radioPreset), combatAmbienceEnabled, radioTonesEnabled);
                ProceduralAudioDsp.ExportWavFile(exportWavBasePath + "_radio.wav", radioOut, TacticalPhraseBank.BankSampleRate, 1);
            }

            var clip = AudioClip.Create($"PhraseBank_{roleId}_{emo}", mono.Length, 1, TacticalPhraseBank.BankSampleRate, false);
            clip.SetData(mono, 0);
            runtimeClips.Add(clip);
            lastVoiceClip = clip;
            lastVoiceRoleId = roleId;
            lastVoiceAudioSec = (float)lastAudioSec;
            PlayClipThroughRadioBus(clip, roleId, (float)lastAudioSec);
            string tag = lastLineFromLlm ? "[LLM填槽]" : "[规则填槽]";
            AddRadioLog($"{tag} {RoleNames[roleId]} [{EmotionNames[(int)emo]}] ({lastSpeakerTag}, 拼接{stitchMs:0.0}ms, 0MB显存): {assembledText}");

            isSynthesizing = false;
            pendingSpeakQueueDone = true;
            yield break;
        }

        // Track A / Kokoro: Free-Form Voice (Rule template or Local CPU LLM text generation)
        string lineText = overrideText;
        if (string.IsNullOrEmpty(lineText))
        {
            if (textSource == TextSourceMode.LocalLlm)
            {
                yield return EnsureLocalLlmRunningRoutine();
                if (llmOnline)
                {
                    var llmSw = Stopwatch.StartNew();
                    Task<string> genTask = RequestLlmTacticalLineRawAsync(roleId, emo, englishRadioMode);
                    while (!genTask.IsCompleted) yield return null;
                    llmSw.Stop();
                    lastLlmMs = llmSw.Elapsed.TotalMilliseconds;
                    string parsedLine = ParseLlmChatCompletionJson(genTask.Result, stripPrefix: true);
                    if (!string.IsNullOrEmpty(parsedLine))
                    {
                        lineText = parsedLine;
                        lastLineFromLlm = true;
                    }
                }
            }
            if (string.IsNullOrEmpty(lineText))
                lineText = englishRadioMode ? BuildEnglishReport(emo, variantIdx) : BuildTemplateReport(roleId, emo, variantIdx);
        }

        lastBroadcastLine = $"[{RoleNames[roleId]} · {EmotionNames[(int)emo]}] {lineText}";
        World.EnqueueRadioReport(roleId, emo, lineText, EmotionKeys[(int)emo]);

        bool isStreamEngine = voiceEngine == TtsEngineMode.Qwen3BaseCloneStream || voiceEngine == TtsEngineMode.Qwen3VoiceDesignStream;
        if (isStreamEngine && !qwenReady)
            ttsStatusText = "正在加载/预热 Qwen3-1.7B 流式模型 (首次约15s，后续TTFA<0.5s)...";

        if (!ttsOnline)
            yield return BootTtsSidecarRoutine(isStreamEngine);

        string engStr = voiceEngine == TtsEngineMode.Qwen3BaseCloneStream ? "qwen_clone"
                      : (voiceEngine == TtsEngineMode.Qwen3VoiceDesignStream ? "qwen_vd" : "kokoro");
        string langStr = englishRadioMode ? "English" : "Chinese";

        if (ttsOnline && isStreamEngine)
        {
            // True Chunked Streaming over HTTP -> Radio DSP StreamBuffer (sub-second TTFA!)
            int unityOutSr = AudioSettings.outputSampleRate > 0 ? AudioSettings.outputSampleRate : 48000;
            if (radioFilter != null)
            {
                radioFilter.UseStreamFeed = false;
                radioFilter.CarrierOpen = false;
                radioFilter.StreamBuffer.Reset(24000, unityOutSr);
            }

            var captured24k = new List<float>(24000 * 10);
            var streamSw = Stopwatch.StartNew();
            Task<StreamTtsResult> streamTask = StreamTtsAudioAsync(engStr, roleId, EmotionKeys[(int)emo], lineText, langStr, captured24k);

            bool pttStarted = false;
            double firstAudioMs = 0;
            while (!streamTask.IsCompleted)
            {
                if (!pttStarted && radioFilter != null && radioFilter.StreamBuffer.BufferedCount >= Mathf.RoundToInt(0.22f * unityOutSr))
                {
                    pttStarted = true;
                    firstAudioMs = streamSw.Elapsed.TotalMilliseconds;
                    BeginStreamingRadioPlayback(roleId, firstAudioMs);
                }
                if (pttStarted && radioFilter != null && radioFilter.UseStreamFeed)
                    carrierReleaseAt = Time.realtimeSinceStartup + 0.30f;
                yield return null;
            }

            StreamTtsResult srRes = streamTask.Result;
            streamSw.Stop();
            if (srRes.Success && captured24k.Count > 1200)
            {
                if (!pttStarted && radioFilter != null)
                {
                    pttStarted = true;
                    firstAudioMs = srRes.TtfaMs > 0 ? srRes.TtfaMs : streamSw.Elapsed.TotalMilliseconds;
                    BeginStreamingRadioPlayback(roleId, firstAudioMs);
                }

                // Wait for streaming ring buffer to drain on audio thread (up to audio duration + 1.5s)
                float drainDeadline = Time.realtimeSinceStartup + Mathf.Max(2f, (float)srRes.AudioSec + 1.5f);
                while (radioFilter != null && !radioFilter.StreamBuffer.IsFinishedAndEmpty && Time.realtimeSinceStartup < drainDeadline)
                {
                    carrierReleaseAt = Time.realtimeSinceStartup + 0.25f;
                    yield return null;
                }

                AudioClip offClip = GetPttClip(false);
                if (pttSource != null && offClip != null && IsActive) pttSource.PlayOneShot(offClip);

                lastTtfaMs = srRes.TtfaMs > 0 ? srRes.TtfaMs : firstAudioMs;
                lastTtsMs = srRes.TotalMs;
                lastAudioSec = srRes.AudioSec;
                lastTtsRtf = srRes.TotalMs / 1000.0 / Math.Max(0.05, srRes.AudioSec);
                lastTtsVramMb = srRes.VramMb;
                lastSpeakerTag = srRes.SpeakerTag;
                qwenReady = true;
                ttsStatusText = $"Qwen3-1.7B流式(<0.5s首包) + 词库({phraseBank.LoadedCount}条) 就绪";

                float[] fullMono = captured24k.ToArray();
                if (!string.IsNullOrEmpty(exportWavBasePath))
                {
                    ProceduralAudioDsp.ExportWavFile(exportWavBasePath + "_dry.wav", fullMono, 24000, 1);
                    float[] radioOut = ProceduralAudioDsp.ProcessVoiceThroughRadioOffline(
                        fullMono, 24000, radioPreset, jammingLevel, true,
                        ambienceBank, ComputeAmbienceMood(emo, radioPreset), combatAmbienceEnabled, radioTonesEnabled);
                    ProceduralAudioDsp.ExportWavFile(exportWavBasePath + "_radio.wav", radioOut, 24000, 1);
                }

                var replayClip = AudioClip.Create($"StreamVoice_{roleId}_{emo}", fullMono.Length, 1, 24000, false);
                replayClip.SetData(fullMono, 0);
                runtimeClips.Add(replayClip);
                lastVoiceClip = replayClip;
                lastVoiceRoleId = roleId;
                lastVoiceAudioSec = (float)lastAudioSec;

                string srcTag = lastLineFromLlm ? "[LLM流式]" : "[模板流式]";
                AddRadioLog($"{srcTag} {RoleNames[roleId]} [{EmotionNames[(int)emo]}] ({srRes.Engine}/{srRes.SpeakerTag}, 首字{lastTtfaMs:0}ms, 总{lastTtsMs:0}ms, RTF={lastTtsRtf:0.00}): {lineText}");
            }
            else
            {
                if (radioFilter != null) { radioFilter.UseStreamFeed = false; radioFilter.CarrierOpen = false; }
                AddRadioLog($"[StreamError] {RoleNames[roleId]}: {lineText} ({srRes.Error})");
            }
        }
        else if (ttsOnline)
        {
            // Synchronous Kokoro CPU baseline
            Task<TtsHttpResult> ttsTask = RequestTtsAudioAsync("kokoro", roleId, EmotionKeys[(int)emo], lineText, langStr);
            while (!ttsTask.IsCompleted) yield return null;

            var res = ttsTask.Result;
            if (res.Success && res.WavBytes != null && ProceduralAudioDsp.TryDecodeWav(res.WavBytes, out float[] pcm, out int ch, out int sr))
            {
                lastTtfaMs = res.LatencyMs;
                lastTtsMs = res.LatencyMs;
                lastTtsRtf = res.Rtf;
                lastAudioSec = res.AudioSec;
                lastTtsVramMb = res.VramMb;
                lastSpeakerTag = res.SpeakerTag;
                ttsStatusText = qwenReady
                    ? $"Qwen3-1.7B流式(<0.5s首包) + 词库({phraseBank.LoadedCount}条) 就绪"
                    : $"词库({phraseBank.LoadedCount}条)/Kokoro就绪 | GPU模型按需首载";

                float[] mono = pcm;
                if (ch > 1)
                {
                    int frames = pcm.Length / ch;
                    mono = new float[frames];
                    for (int i = 0; i < frames; i++) mono[i] = pcm[i * ch];
                }

                if (!string.IsNullOrEmpty(exportWavBasePath))
                {
                    ProceduralAudioDsp.ExportWavFile(exportWavBasePath + "_dry.wav", mono, sr, 1);
                    float[] radioOut = ProceduralAudioDsp.ProcessVoiceThroughRadioOffline(
                        mono, sr, radioPreset, jammingLevel, true,
                        ambienceBank, ComputeAmbienceMood(emo, radioPreset), combatAmbienceEnabled, radioTonesEnabled);
                    ProceduralAudioDsp.ExportWavFile(exportWavBasePath + "_radio.wav", radioOut, sr, 1);
                }

                var clip = AudioClip.Create($"RadioVoice_{roleId}_{emo}", mono.Length, 1, sr, false);
                clip.SetData(mono, 0);
                runtimeClips.Add(clip);

                lastVoiceClip = clip;
                lastVoiceRoleId = roleId;
                lastVoiceAudioSec = (float)res.AudioSec;
                PlayClipThroughRadioBus(clip, roleId, (float)res.AudioSec);
                string srcTag = lastLineFromLlm ? "[LLM]" : "[模板]";
                AddRadioLog($"{srcTag} {RoleNames[roleId]} [{EmotionNames[(int)emo]}] ({res.Engine}/{res.SpeakerTag}, {res.LatencyMs:0}ms, RTF={res.Rtf:0.00}): {lineText}");
            }
            else
            {
                AddRadioLog($"[Fallback] {RoleNames[roleId]}: {lineText} (HTTP Error: {res.Error})");
            }
        }
        else
        {
            AddRadioLog($"[Offline] {RoleNames[roleId]}: {lineText}");
        }

        isSynthesizing = false;
        pendingSpeakQueueDone = true;
    }

    void BeginStreamingRadioPlayback(int roleId, double ttfaMs)
    {
        lastTtfaMs = ttfaMs;
        if (radioSource != null && radioSource.isPlaying) radioSource.Stop();
        AudioClip onClip = GetPttClip(true);
        if (pttSource != null && onClip != null) pttSource.PlayOneShot(onClip);
        if (radioFilter != null)
        {
            radioFilter.PresetIndex = (int)radioPreset;
            radioFilter.JammingLevel = jammingLevel;
            radioFilter.AmbienceBank = ambienceBank;
            radioFilter.CombatAmbienceEnabled = combatAmbienceEnabled;
            radioFilter.AmbienceMood = ComputeAmbienceMood(selectedEmotion, radioPreset);
            radioFilter.CarrierOpen = true;
            radioFilter.UseStreamFeed = true;
        }
        carrierReleaseAt = Time.realtimeSinceStartup + 0.5f;
        activeSpeakerUnit = Mathf.Clamp(roleId, 0, 3);
        activeSpeakerRingTimer = 2.5f;
    }

    void PlayClipThroughRadioBus(AudioClip clip, int roleId, float audioSec)
    {
        AudioClip onClip = GetPttClip(true);
        if (pttSource != null && onClip != null) pttSource.PlayOneShot(onClip);
        if (radioFilter != null)
        {
            radioFilter.UseStreamFeed = false;
            radioFilter.PresetIndex = (int)radioPreset;
            radioFilter.JammingLevel = jammingLevel;
            radioFilter.AmbienceBank = ambienceBank;
            radioFilter.CombatAmbienceEnabled = combatAmbienceEnabled;
            radioFilter.AmbienceMood = ComputeAmbienceMood(selectedEmotion, radioPreset);
            radioFilter.CarrierOpen = true;
        }
        carrierReleaseAt = Time.realtimeSinceStartup + Mathf.Max(0.25f, audioSec) + 0.14f;
        if (radioSource != null)
        {
            radioSource.Stop();
            radioSource.clip = clip;
            radioSource.Play();
        }
        activeSpeakerUnit = Mathf.Clamp(roleId, 0, 3);
        activeSpeakerRingTimer = Mathf.Max(0.8f, audioSec + 0.15f);
        StopCoroutine(nameof(PlayEndSquelchRoutine));
        StartCoroutine(PlayEndSquelchRoutine(Mathf.Max(0.2f, audioSec)));
    }

    IEnumerator PlayEndSquelchRoutine(float delay)
    {
        yield return new WaitForSecondsRealtime(delay);
        AudioClip offClip = GetPttClip(false);
        if (pttSource != null && offClip != null && IsActive)
            pttSource.PlayOneShot(offClip);
    }

    void AddRadioLog(string entry)
    {
        radioLog.Insert(0, entry);
        if (radioLog.Count > 14) radioLog.RemoveAt(radioLog.Count - 1);
    }

    static string EscapeJsonStr(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "");
    }

    [Serializable] class LlmMsgDto { public string content; }
    [Serializable] class LlmChoiceDto { public LlmMsgDto message; }
    [Serializable] class LlmRespDto { public LlmChoiceDto[] choices; }
    [Serializable] class LlmSlotDto { public string mood; public string sector; public string target; public string action; }

    static string ParseLlmChatCompletionJson(string rawJson, bool stripPrefix = true)
    {
        if (string.IsNullOrEmpty(rawJson)) return null;
        try
        {
            var resp = JsonUtility.FromJson<LlmRespDto>(rawJson);
            if (resp == null || resp.choices == null || resp.choices.Length == 0 || resp.choices[0] == null || resp.choices[0].message == null)
                return null;
            string txt = (resp.choices[0].message.content ?? "").Trim();
            int thEnd = txt.IndexOf("</think>", StringComparison.Ordinal);
            if (thEnd >= 0) txt = txt.Substring(thEnd + 8).Trim();
            if (stripPrefix)
            {
                txt = txt.Replace("\"", "").Replace("\n", " ").Replace("\r", "").Trim();
                int cIdx = txt.IndexOf('：');
                if (cIdx < 0) cIdx = txt.IndexOf(':');
                if (cIdx > 0 && cIdx <= 12) txt = txt.Substring(cIdx + 1).Trim();
            }
            return txt;
        }
        catch { return null; }
    }

    static bool TryParseLlmSlotJson(string txt, ref bool urgent, ref string sector, ref string target, ref string action)
    {
        if (string.IsNullOrEmpty(txt)) return false;
        try
        {
            int l = txt.IndexOf('{');
            int r = txt.LastIndexOf('}');
            if (l < 0 || r <= l) return false;
            var dto = JsonUtility.FromJson<LlmSlotDto>(txt.Substring(l, r - l + 1));
            if (dto == null) return false;
            if (dto.mood == "urgent") urgent = true;
            else if (dto.mood == "normal") urgent = false;
            if (dto.sector == "close" || dto.sector == "mid" || dto.sector == "flank") sector = dto.sector;
            if (dto.target == "armor" || dto.target == "arty" || dto.target == "clear" || dto.target == "kill") target = dto.target;
            if (dto.action == "hold" || dto.action == "smoke" || dto.action == "fire" || dto.action == "push") action = dto.action;
            return true;
        }
        catch { return false; }
    }

    async Task<string> RequestLlmJsonSlotsRawAsync(int roleId, RadioEmotionState emo)
    {
        try
        {
            string sys = "你是战术电台槽位决策器。仅输出一行合法JSON，字段固定：{\"mood\":\"normal|urgent\",\"sector\":\"close|mid|flank\",\"target\":\"armor|arty|clear|kill\",\"action\":\"hold|smoke|fire|push\"}，不要解释。";
            string user = $"角色:{RoleNames[roleId]}, 状态:{EmotionNames[(int)emo]}。根据状态选出最合理的4个槽位值JSON：";
            string body = $"{{\"model\":\"qwen3\",\"messages\":[{{\"role\":\"system\",\"content\":\"{EscapeJsonStr(sys)}\"}},{{\"role\":\"user\",\"content\":\"{EscapeJsonStr(user)}\"}}],\"max_tokens\":48,\"temperature\":0.30,\"chat_template_kwargs\":{{\"enable_thinking\":false}}}}";
            using (var content = new StringContent(body, Encoding.UTF8, "application/json"))
            using (var resp = await SharedHttp.PostAsync($"http://127.0.0.1:{LlmPort}/v1/chat/completions", content))
            {
                if (!resp.IsSuccessStatusCode) return null;
                return await resp.Content.ReadAsStringAsync();
            }
        }
        catch { return null; }
    }

    async Task<string> RequestLlmTacticalLineRawAsync(int roleId, RadioEmotionState emo, bool useEnglish)
    {
        try
        {
            string situation = emo == RadioEmotionState.Calm ? "阵地暂无敌情，例行巡逻警戒。"
                             : (emo == RadioEmotionState.Alert ? "前方两百米发现敌方装甲车辆靠近。"
                             : (emo == RadioEmotionState.Panic ? "敌方重坦抵近并有重炮落弹，情况危急。"
                             : (emo == RadioEmotionState.Desperate ? "附近刚有重炮爆炸，己方受损严重、弹药快见底。"
                             : "敌方主力车辆已被击毁，防线暂时稳住。")));
            string sys = useEnglish
                ? "You are a modern combat radio operator. Output ONLY 1 terse spoken English NATO radio callout (8-18 words) using real prowords (Break break, Contact, Over, Out). Urgent reports can repeat 'Break, break!' or hesitate briefly ('uh'). No role prefixes or explanations."
                : "你是现代化战场一线无线电通信模拟生成器。输出1句极其地道紧迫的12到26字军事无线电通话，符合真实PLA通话习惯（可用洞幺、拐两、完毕、重复）。严禁用‘遭遇袭击了’这种事后完成时态，紧急时必须用现时短促语序如‘呼叫呼叫呼叫！我们遭遇袭击！大批敌重坦向我阵地突进！’（极急时允许简短‘呃’字停顿卡壳或重复呼号）。严禁角色名前缀、引号、解释或英文参数。";
            string user = $"发言人：{RoleNames[roleId]}。情绪状态：{EmotionNames[(int)emo]}。战况：{situation} 直接输出台词本身：";
            string body = $"{{\"model\":\"qwen3\",\"messages\":[{{\"role\":\"system\",\"content\":\"{EscapeJsonStr(sys)}\"}},{{\"role\":\"user\",\"content\":\"{EscapeJsonStr(user)}\"}}],\"max_tokens\":64,\"temperature\":0.55,\"chat_template_kwargs\":{{\"enable_thinking\":false}}}}";
            using (var content = new StringContent(body, Encoding.UTF8, "application/json"))
            using (var resp = await SharedHttp.PostAsync($"http://127.0.0.1:{LlmPort}/v1/chat/completions", content))
            {
                if (!resp.IsSuccessStatusCode) return null;
                return await resp.Content.ReadAsStringAsync();
            }
        }
        catch { }
        return null;
    }

    struct StreamTtsResult
    {
        public bool Success;
        public double TtfaMs;
        public double TotalMs;
        public double AudioSec;
        public double VramMb;
        public string SpeakerTag;
        public string Engine;
        public string Error;
    }

    async Task<StreamTtsResult> StreamTtsAudioAsync(string engine, int roleId, string emoKey, string text, string lang, List<float> capture24k)
    {
        var r = new StreamTtsResult { Engine = engine, SpeakerTag = "-" };
        try
        {
            string body = $"{{\"engine\":\"{engine}\",\"role_id\":{roleId},\"emotion\":\"{emoKey}\",\"lang\":\"{lang}\",\"text\":\"{EscapeJsonStr(text)}\"}}";
            var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{TtsPort}/synthesize_stream")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            var sw = Stopwatch.StartNew();
            using (req)
            using (var resp = await SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead))
            {
                if (!resp.IsSuccessStatusCode)
                {
                    r.Error = $"HTTP {(int)resp.StatusCode}";
                    return r;
                }
                string GetHdr(string n, string d = "-")
                {
                    if (resp.Headers.TryGetValues(n, out var vs)) foreach (var v in vs) return v;
                    return d;
                }
                int srcSr = int.TryParse(GetHdr("X-Sample-Rate", "24000"), out int sri) ? sri : 24000;
                r.SpeakerTag = GetHdr("X-Tts-Speaker");
                r.Engine = GetHdr("X-Tts-Engine", engine);
                r.VramMb = double.TryParse(GetHdr("X-Tts-Vram-Mb", "0"), NumberStyles.Float, CultureInfo.InvariantCulture, out double vm) ? vm : 0;

                using (var net = await resp.Content.ReadAsStreamAsync())
                {
                    byte[] buf = new byte[8192];
                    int carry = 0;
                    byte carryByte = 0;
                    bool gotFirst = false;
                    while (true)
                    {
                        int nRead = await net.ReadAsync(buf, carry, buf.Length - carry);
                        if (nRead <= 0) break;
                        int totalBytes = carry + nRead;
                        int evenBytes = totalBytes & ~1;
                        if (evenBytes > 0)
                        {
                            if (!gotFirst)
                            {
                                gotFirst = true;
                                r.TtfaMs = sw.Elapsed.TotalMilliseconds;
                            }
                            if (radioFilter != null)
                                radioFilter.StreamBuffer.PushPcm16Bytes(buf, evenBytes, capture24k);
                        }
                        if ((totalBytes & 1) != 0)
                        {
                            carryByte = buf[evenBytes];
                            buf[0] = carryByte;
                            carry = 1;
                        }
                        else carry = 0;
                    }
                }
                if (radioFilter != null) radioFilter.StreamBuffer.MarkEndOfStream();
                sw.Stop();
                r.TotalMs = sw.Elapsed.TotalMilliseconds;
                r.AudioSec = capture24k.Count / (double)Math.Max(8000, srcSr);
                r.Success = capture24k.Count > 1200;
                return r;
            }
        }
        catch (Exception ex)
        {
            if (radioFilter != null) radioFilter.StreamBuffer.MarkEndOfStream();
            r.Error = ex.Message;
            return r;
        }
    }

    struct TtsHttpResult
    {
        public bool Success;
        public byte[] WavBytes;
        public double LatencyMs;
        public double Rtf;
        public double AudioSec;
        public double VramMb;
        public string SpeakerTag;
        public string Engine;
        public string Error;
    }

    async Task<TtsHttpResult> RequestTtsAudioAsync(string engine, int roleId, string emoKey, string text, string lang)
    {
        var r = new TtsHttpResult { Engine = engine };
        try
        {
            string body = $"{{\"engine\":\"{engine}\",\"role_id\":{roleId},\"emotion\":\"{emoKey}\",\"lang\":\"{lang}\",\"text\":\"{EscapeJsonStr(text)}\"}}";
            using (var content = new StringContent(body, Encoding.UTF8, "application/json"))
            using (var resp = await SharedHttp.PostAsync($"http://127.0.0.1:{TtsPort}/synthesize", content))
            {
                if (!resp.IsSuccessStatusCode)
                {
                    r.Error = $"HTTP {(int)resp.StatusCode}";
                    return r;
                }
                r.WavBytes = await resp.Content.ReadAsByteArrayAsync();
                double ParseHdr(string name, double def = 0)
                {
                    if (resp.Headers.TryGetValues(name, out var vals))
                        foreach (string v in vals)
                            if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;
                    return def;
                }
                string ParseHdrStr(string name, string def = "-")
                {
                    if (resp.Headers.TryGetValues(name, out var vals))
                        foreach (string v in vals) return v;
                    return def;
                }
                r.LatencyMs = ParseHdr("X-Tts-Latency-Ms");
                r.Rtf = ParseHdr("X-Tts-Rtf");
                r.AudioSec = ParseHdr("X-Tts-Audio-Sec");
                r.VramMb = ParseHdr("X-Tts-Vram-Mb");
                r.SpeakerTag = ParseHdrStr("X-Tts-Speaker");
                r.Success = r.WavBytes != null && r.WavBytes.Length > 44;
                return r;
            }
        }
        catch (Exception ex)
        {
            r.Error = ex.Message;
            return r;
        }
    }

    // ==================== Update & Camera ====================

    void UpdateCamera()
    {
        Camera cam = (bootstrap != null && bootstrap.cameraController != null && bootstrap.cameraController.cam != null)
            ? bootstrap.cameraController.cam
            : Camera.main;
        if (cam == null) return;

        Vector3 center = new Vector3(WorldOffsetX, WorldOffsetY, WorldOffsetZ) + focusLocal;
        Quaternion rot = Quaternion.Euler(orbitPitch, orbitYaw, 0f);
        Vector3 pos = center - rot * Vector3.forward * orbitDist;
        cam.transform.SetPositionAndRotation(pos, rot);
        cam.fieldOfView = 46f;
        Shader.SetGlobalVector("_Stage8ActiveCamPos", pos);
    }

    void Update()
    {
        if (!IsActive || World == null) return;

        float udt = Time.unscaledDeltaTime;
        fpsAccumTime += udt;
        fpsAccumFrames++;
        if (fpsAccumTime >= 0.30f)
        {
            smoothedFps = fpsAccumFrames / Mathf.Max(0.0001f, fpsAccumTime);
            fpsAccumTime = 0f;
            fpsAccumFrames = 0;
        }

        // Ducking & visual beacon animations
        float targetDuck = 1f - World.CurrentDuckingPermille / 1000f * 0.65f;
        bool streamPlaying = radioFilter != null && radioFilter.UseStreamFeed;
        if ((radioSource != null && radioSource.isPlaying) || streamPlaying)
            targetDuck = Mathf.Min(targetDuck, 0.45f);
        sidechainDuckMul = Mathf.Lerp(sidechainDuckMul, targetDuck, Mathf.Clamp01(udt * 14f));
        blastBusRms = Mathf.Max(0f, blastBusRms - udt * 1.1f);

        if (activeSpeakerRingTimer > 0f) activeSpeakerRingTimer -= udt;
        else activeSpeakerUnit = -1;

        // Sync live radio DSP parameters and enforce strict carrier Squelch gate
        if (radioFilter != null)
        {
            radioFilter.PresetIndex = (int)radioPreset;
            radioFilter.JammingLevel = jammingLevel;
            radioFilter.AmbienceBank = ambienceBank;
            radioFilter.CombatAmbienceEnabled = combatAmbienceEnabled;
            radioFilter.AmbienceMood = ComputeAmbienceMood(selectedEmotion, radioPreset);
            bool playing = (radioSource != null && radioSource.isPlaying) || radioFilter.UseStreamFeed;
            if (radioFilter.CarrierOpen && !playing && Time.realtimeSinceStartup >= carrierReleaseAt)
                radioFilter.CarrierOpen = false;
        }

        for (int i = 0; i < speakerBeacons.Count; i++)
        {
            if (speakerBeacons[i] == null) continue;
            bool speaking = (i == activeSpeakerUnit);
            speakerBeacons[i].enabled = speaking;
            if (speaking)
            {
                float pulse = 1.6f + 0.55f * Mathf.Sin(Time.realtimeSinceStartup * 14f);
                speakerBeacons[i].transform.localScale = new Vector3(pulse, 1f, pulse);
            }
        }

        // Expand 343 m/s visual wavefront rings & fade fireballs
        for (int i = wavefronts.Count - 1; i >= 0; i--)
        {
            var wf = wavefronts[i];
            wf.Radius += wf.SpeedMps * udt;
            if (wf.Radius >= wf.MaxRadius || Time.realtimeSinceStartup >= wf.ExpireAt || wf.Go == null)
            {
                if (wf.Go != null) Destroy(wf.Go);
                wavefronts.RemoveAt(i);
            }
            else
            {
                wf.Go.transform.localScale = new Vector3(wf.Radius, 1f, wf.Radius);
            }
        }

        for (int i = fireballs.Count - 1; i >= 0; i--)
        {
            var fb = fireballs[i];
            fb.Age += udt;
            if (fb.Age >= fb.MaxLife || fb.Go == null)
            {
                if (fb.Go != null) Destroy(fb.Go);
                fireballs.RemoveAt(i);
            }
            else
            {
                float t = fb.Age / fb.MaxLife;
                float s = fb.PeakScale * Mathf.Sin(Mathf.Min(1f, t * 1.4f) * Mathf.PI * 0.5f) * (1f - t * 0.65f);
                fb.Go.transform.localScale = Vector3.one * Mathf.Max(0.4f, s);
            }
        }

        // Fixed 20 Hz acoustic propagation step
        simAccum += Mathf.Min(udt, 0.2f);
        int steps = 0;
        while (simAccum >= FixedSimDt && steps < 4)
        {
            World.Step();
            for (int a = 0; a < World.ArrivedThisTick.Count; a++)
                PlayArrivedBlastAudio(World.ArrivedThisTick[a]);
            simAccum -= FixedSimDt;
            steps++;
        }

        if (bootstrap != null && bootstrap.IsAutomatedMode) return;

        var kb = Keyboard.current;
        var mouse = Mouse.current;
        if (kb != null)
        {
            if (kb.f7Key.wasPressedThisFrame) { ExitLab(); return; }
            if (kb.spaceKey.wasPressedThisFrame) FireBarrageBurst();
            if (kb.eKey.wasPressedThisFrame && radioFilter != null) radioFilter.RadioFilterEnabled = !radioFilter.RadioFilterEnabled;
            if (kb.rKey.wasPressedThisFrame) ReplayLastRadioClip();
            if (kb.jKey.wasPressedThisFrame)
            {
                if (jammingLevel < 0.20f) jammingLevel = 0.45f;
                else if (jammingLevel < 0.60f) jammingLevel = 0.75f;
                else if (jammingLevel < 0.88f) jammingLevel = 0.95f;
                else jammingLevel = 0f;
            }
            if (kb.digit1Key.wasPressedThisFrame) TriggerSoldierRadioSpeech(selectedRoleId, RadioEmotionState.Calm);
            if (kb.digit2Key.wasPressedThisFrame) TriggerSoldierRadioSpeech(selectedRoleId, RadioEmotionState.Alert);
            if (kb.digit3Key.wasPressedThisFrame) TriggerSoldierRadioSpeech(selectedRoleId, RadioEmotionState.Panic);
            if (kb.digit4Key.wasPressedThisFrame) TriggerSoldierRadioSpeech(selectedRoleId, RadioEmotionState.Desperate);
            if (kb.digit5Key.wasPressedThisFrame) TriggerSoldierRadioSpeech(selectedRoleId, RadioEmotionState.Victory);

            Vector3 fwd = Quaternion.Euler(0f, orbitYaw, 0f) * Vector3.forward;
            Vector3 right = Quaternion.Euler(0f, orbitYaw, 0f) * Vector3.right;
            float mv = 35f * udt;
            if (kb.wKey.isPressed) focusLocal += fwd * mv;
            if (kb.sKey.isPressed) focusLocal -= fwd * mv;
            if (kb.dKey.isPressed) focusLocal += right * mv;
            if (kb.aKey.isPressed) focusLocal -= right * mv;
        }

        if (mouse != null)
        {
            Vector2 mp = mouse.position.ReadValue();
            Vector2 guiPt = new Vector2(mp.x, Screen.height - mp.y);
            bool overHud = IsPointerOverGui(guiPt);

            // LMB click anywhere on 3D desert fires blast right there!
            if (mouse.leftButton.wasPressedThisFrame && !overHud)
            {
                Camera cam = (bootstrap != null && bootstrap.cameraController != null && bootstrap.cameraController.cam != null)
                    ? bootstrap.cameraController.cam : Camera.main;
                if (cam != null && Physics.Raycast(cam.ScreenPointToRay(mp), out RaycastHit hit, 800f))
                {
                    float lx = hit.point.x - WorldOffsetX;
                    float lz = hit.point.z - WorldOffsetZ;
                    FireBlastAt(selectedOrdnance, selectedMaterial, Mathf.Max(8f, lx), lz);
                }
            }

            if (mouse.rightButton.wasPressedThisFrame && !overHud) { rmbDraggingCam = true; rmbLastPos = mp; }
            else if (rmbDraggingCam && mouse.rightButton.isPressed)
            {
                Vector2 d = mp - rmbLastPos; rmbLastPos = mp;
                orbitYaw += d.x * 0.25f;
                orbitPitch = Mathf.Clamp(orbitPitch - d.y * 0.22f, 8f, 75f);
            }
            else if (mouse.rightButton.wasReleasedThisFrame) rmbDraggingCam = false;

            float scroll = mouse.scroll.ReadValue().y;
            if (Mathf.Abs(scroll) > 0.01f && !overHud)
                orbitDist = Mathf.Clamp(orbitDist - scroll * 0.04f, 16f, 220f);
        }

        UpdateCamera();
    }

    // ==================== HUD & Live Oscilloscope ====================

    static Texture2D MakeSolidTex(Color c)
    {
        var t = new Texture2D(1, 1);
        t.SetPixel(0, 0, c);
        t.Apply();
        return t;
    }

    static GUIStyle BuildStyledButton(int fontSize, Texture2D norm, Texture2D hover, Color textCol, FontStyle fs = FontStyle.Bold)
    {
        var st = new GUIStyle(GUI.skin.button)
        {
            fontSize = fontSize,
            fontStyle = fs,
            alignment = TextAnchor.MiddleCenter,
            wordWrap = false
        };
        st.normal.background = norm;
        st.hover.background = hover;
        st.active.background = hover;
        st.focused.background = norm;
        st.normal.textColor = textCol;
        st.hover.textColor = Color.white;
        st.active.textColor = Color.white;
        st.focused.textColor = textCol;
        st.padding = new RectOffset(6, 6, 3, 3);
        return st;
    }

    void EnsureGuiStyles()
    {
        if (whiteTex == null)
        {
            whiteTex = MakeSolidTex(Color.white);
            btnNormTex = MakeSolidTex(new Color(0.20f, 0.25f, 0.33f, 0.96f));
            btnHoverTex = MakeSolidTex(new Color(0.28f, 0.36f, 0.48f, 1.00f));
            btnActiveTex = MakeSolidTex(new Color(0.22f, 0.48f, 0.76f, 1.00f));
            btnPrimaryTex = MakeSolidTex(new Color(0.16f, 0.56f, 0.34f, 1.00f));
            btnPrimaryHoverTex = MakeSolidTex(new Color(0.22f, 0.68f, 0.42f, 1.00f));
            btnBusyTex = MakeSolidTex(new Color(0.68f, 0.45f, 0.12f, 1.00f));
            btnReplayTex = MakeSolidTex(new Color(0.14f, 0.44f, 0.58f, 1.00f));
            btnReplayHoverTex = MakeSolidTex(new Color(0.20f, 0.56f, 0.72f, 1.00f));
        }
        float sc = GetUiScale();
        int fT = Mathf.RoundToInt(14f * sc);
        int fB = Mathf.RoundToInt(12f * sc);
        int fS = Mathf.RoundToInt(11f * sc);
        if (titleStyle == null || titleStyle.fontSize != fT)
        {
            titleStyle = new GUIStyle(GUI.skin.label) { fontSize = fT, fontStyle = FontStyle.Bold, wordWrap = true };
            titleStyle.normal.textColor = new Color(0.95f, 0.98f, 1f);
            bodyStyle = new GUIStyle(GUI.skin.label) { fontSize = fB, wordWrap = true };
            bodyStyle.normal.textColor = new Color(0.88f, 0.92f, 0.96f);
            smallStyle = new GUIStyle(GUI.skin.label) { fontSize = fS, wordWrap = true };
            smallStyle.normal.textColor = new Color(0.76f, 0.85f, 0.94f);
            btnStyle = BuildStyledButton(fB, btnNormTex, btnHoverTex, new Color(0.94f, 0.97f, 1f));
            btnSmallStyle = BuildStyledButton(fS, btnNormTex, btnHoverTex, new Color(0.92f, 0.96f, 1f), FontStyle.Normal);
            btnActiveStyle = BuildStyledButton(fS, btnActiveTex, btnActiveTex, Color.white);
            btnPrimaryStyle = BuildStyledButton(fB, btnPrimaryTex, btnPrimaryHoverTex, Color.white);
            btnBusyStyle = BuildStyledButton(fB, btnBusyTex, btnBusyTex, Color.white);
            btnReplayStyle = BuildStyledButton(fS, btnReplayTex, btnReplayHoverTex, Color.white);
            badgeStyle = new GUIStyle(GUI.skin.label) { fontSize = fS, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            badgeStyle.normal.textColor = Color.white;
        }
    }

    void DrawBox(Rect r, Color c)
    {
        GUI.color = c;
        GUI.DrawTexture(r, whiteTex);
        GUI.color = Color.white;
    }

    void OnGUI()
    {
        if (!IsActive || World == null) return;
        EnsureGuiStyles();
        float sc = GetUiScale();

        // Top Bar
        float topH = 38f * sc;
        topBarRect = new Rect(10f, 8f, Screen.width - 20f, topH);
        DrawBox(topBarRect, new Color(0.06f, 0.08f, 0.12f, 0.90f));
        string engName = voiceEngine == TtsEngineMode.PhraseBankZeroVram ? "槽位拼接(0显存·<20ms)"
                       : (voiceEngine == TtsEngineMode.Qwen3BaseCloneStream ? "Qwen3-Base克隆流式"
                       : (voiceEngine == TtsEngineMode.Qwen3VoiceDesignStream ? "VoiceDesign流式" : "Kokoro-82M(CPU)"));
        string blastName = blastSourceMode == BlastAudioSourceMode.HybridRealDry ? "真实干声+物理声学" : "纯程序化(无正弦)";
        string presetName = radioPreset == RadioPresetMode.AnalogVhfFm ? "VHF模拟电台" : (radioPreset == RadioPresetMode.DigitalPrc152 ? "PRC-152数字加密" : "车载内通");
        GUI.Label(new Rect(20f, 13f, topBarRect.width - 20f, 26f * sc),
            $"Stage 16 物理音效与双上限无线电 | 爆炸: {blastName} | 语音: {engName} | 干扰: {jammingLevel * 100f:0}% | 首字TTFA: {lastTtfaMs:0}ms (总:{lastTtsMs:0}ms, RTF:{lastTtsRtf:0.00}) | VRAM: {lastTtsVramMb:0}MB | FPS: {smoothedFps:0}",
            titleStyle);

        float panelTop = topH + 16f;
        float panelH = Screen.height - panelTop - 12f;
        float lpW = 352f * sc;
        float rpW = 438f * sc;

        // Left Panel: Physics Explosions & Acoustics
        leftPanelRect = new Rect(10f, panelTop, lpW, panelH);
        DrawBox(leftPanelRect, new Color(0.06f, 0.08f, 0.12f, 0.88f));
        float lx = leftPanelRect.x + 10f, ly = leftPanelRect.y + 10f, lw = lpW - 20f;

        GUI.Label(new Rect(lx, ly, lw, 22f * sc), "一、物理爆炸声学对比 (左键点地开炮)", titleStyle);
        ly += 24f * sc;

        float halfL = (lw - 6f) * 0.5f;
        if (GUI.Button(new Rect(lx, ly, halfL, 26f * sc), $"真实干声+物理 ({dryBank.LoadedCount}档)", blastSourceMode == BlastAudioSourceMode.HybridRealDry ? btnActiveStyle : btnSmallStyle))
            blastSourceMode = BlastAudioSourceMode.HybridRealDry;
        if (GUI.Button(new Rect(lx + halfL + 6f, ly, halfL, 26f * sc), "纯程序化(去正弦)", blastSourceMode == BlastAudioSourceMode.PureProcedural ? btnActiveStyle : btnSmallStyle))
            blastSourceMode = BlastAudioSourceMode.PureProcedural;
        ly += 30f * sc;

        GUI.Label(new Rect(lx, ly, lw, 18f * sc), "1. 弹药当量:", smallStyle); ly += 18f * sc;
        string[] ordLabels = { "30mm机炮", "125mm穿甲", "155mm重炮", "油罐殉爆" };
        float oW = (lw - 12f) / 4f;
        for (int i = 0; i < 4; i++)
        {
            if (GUI.Button(new Rect(lx + i * (oW + 4f), ly, oW, 25f * sc), ordLabels[i], (int)selectedOrdnance == i ? btnActiveStyle : btnSmallStyle))
                selectedOrdnance = (AudioOrdnanceKind)i;
        }
        ly += 29f * sc;

        GUI.Label(new Rect(lx, ly, lw, 18f * sc), "2. 命中物理介质:", smallStyle); ly += 18f * sc;
        string[] matLabels = { "钢板破片", "混凝土块", "沙漠闷响", "水面水柱" };
        for (int i = 0; i < 4; i++)
        {
            if (GUI.Button(new Rect(lx + i * (oW + 4f), ly, oW, 25f * sc), matLabels[i], (int)selectedMaterial == i ? btnActiveStyle : btnSmallStyle))
                selectedMaterial = (AudioSurfaceMaterial)i;
        }
        ly += 31f * sc;

        GUI.Label(new Rect(lx, ly, lw, 18f * sc), "3. 分距实测 (343m/s 声速延迟 + 空气滤波):", smallStyle); ly += 20f * sc;
        float[] testDists = { 18f, 85f, 180f, 260f };
        string[] distBtns = { "18m 贴脸(50ms)", "85m 混凝土(200ms)", "180m 沙地(500ms)", "260m 水库(750ms)" };
        for (int i = 0; i < 4; i++)
        {
            if (GUI.Button(new Rect(lx, ly, lw, 26f * sc), distBtns[i], btnStyle))
                FireBlastAt(selectedOrdnance, (AudioSurfaceMaterial)i, testDists[i], i == 0 ? -4f : (i == 1 ? 4f : (i == 2 ? -5f : 6f)));
            ly += 30f * sc;
        }

        if (GUI.Button(new Rect(lx, ly, lw, 30f * sc), "四距离密集齐射 [Space] (测混音优先级)", btnStyle))
            FireBarrageBurst();
        ly += 34f * sc;

        World.SpeedOfSoundEnabled = GUI.Toggle(new Rect(lx, ly, lw, 22f * sc), World.SpeedOfSoundEnabled, " 开启 343 m/s 声速传播延迟与波前环");
        ly += 24f * sc;

        DrawBox(new Rect(lx, ly, lw, 86f * sc), new Color(0.10f, 0.14f, 0.20f, 0.92f));
        GUI.Label(new Rect(lx + 8f, ly + 6f, lw - 16f, 74f * sc),
            $"最新遥测: {lastBlastTelemetry}\n" +
            $"声部上限防爆音(<=6/拍): 已发射 {World.TotalBlastsFired} | 已到达 {World.TotalBlastsArrived} | 裁剪 {World.TotalBlastsCulledByVoiceLimit}\n" +
            $"闪避系数: {(1f - sidechainDuckMul) * 100f:0}% (爆炸与语音混音避让)",
            smallStyle);

        if (GUI.Button(new Rect(lx, leftPanelRect.yMax - 36f * sc, lw, 28f * sc), "退出音频实验室 [F7]", btnStyle))
            ExitLab();

        // Right Panel: Dual-Tier Voice + True Squelched Military Radio + EW Jamming
        rightPanelRect = new Rect(Screen.width - rpW - 10f, panelTop, rpW, panelH);
        DrawBox(rightPanelRect, new Color(0.06f, 0.08f, 0.12f, 0.88f));
        float rx = rightPanelRect.x + 10f, ry = rightPanelRect.y + 8f, rw = rpW - 20f;

        GUI.Label(new Rect(rx, ry, rw, 22f * sc), "二、战地无线电语音 (先选角色/情绪，点绿键发报)", titleStyle);
        ry += 22f * sc;
        DrawBox(new Rect(rx, ry, rw, 22f * sc), ttsOnline ? new Color(0.10f, 0.26f, 0.18f, 0.92f) : new Color(0.32f, 0.16f, 0.12f, 0.92f));
        GUI.Label(new Rect(rx + 6f, ry + 2f, rw - 12f, 18f * sc), $"语音后端: {ttsStatusText}", smallStyle);
        ry += 26f * sc;

        float halfW = (rw - 6f) * 0.5f;
        if (GUI.Button(new Rect(rx, ry, halfW, 24f * sc), "Qwen3-Base克隆流式(<1s)", voiceEngine == TtsEngineMode.Qwen3BaseCloneStream ? btnActiveStyle : btnSmallStyle))
            voiceEngine = TtsEngineMode.Qwen3BaseCloneStream;
        if (GUI.Button(new Rect(rx + halfW + 6f, ry, halfW, 24f * sc), $"槽位拼接(0显存·<20ms)", voiceEngine == TtsEngineMode.PhraseBankZeroVram ? btnActiveStyle : btnSmallStyle))
            voiceEngine = TtsEngineMode.PhraseBankZeroVram;
        ry += 26f * sc;

        if (GUI.Button(new Rect(rx, ry, halfW, 23f * sc), "VoiceDesign流式(<1s)", voiceEngine == TtsEngineMode.Qwen3VoiceDesignStream ? btnActiveStyle : btnSmallStyle))
            voiceEngine = TtsEngineMode.Qwen3VoiceDesignStream;
        if (GUI.Button(new Rect(rx + halfW + 6f, ry, halfW, 23f * sc), "Kokoro-82M (CPU对照)", voiceEngine == TtsEngineMode.KokoroCpu ? btnActiveStyle : btnSmallStyle))
            voiceEngine = TtsEngineMode.KokoroCpu;
        ry += 26f * sc;

        float thirdW = (rw - 10f) / 3f;
        if (GUI.Button(new Rect(rx, ry, thirdW, 23f * sc), "规则模板/填槽", textSource == TextSourceMode.RuleTemplate ? btnActiveStyle : btnSmallStyle))
            textSource = TextSourceMode.RuleTemplate;
        if (GUI.Button(new Rect(rx + thirdW + 5f, ry, thirdW, 23f * sc), "本地LLM写/填词", textSource == TextSourceMode.LocalLlm ? btnActiveStyle : btnSmallStyle))
            textSource = TextSourceMode.LocalLlm;
        if (GUI.Button(new Rect(rx + (thirdW + 5f) * 2f, ry, thirdW, 23f * sc), englishRadioMode ? "英文电台 [ON]" : "中文电台 [CN]", englishRadioMode ? btnActiveStyle : btnSmallStyle))
            englishRadioMode = !englishRadioMode;
        ry += 26f * sc;

        // 4 Speakers selector (real bordered buttons)
        GUI.Label(new Rect(rx, ry, rw, 17f * sc), "1. 选择发言士兵 (4 独立声线):", smallStyle); ry += 17f * sc;
        for (int i = 0; i < 4; i++)
        {
            int col = i % 2, row = i / 2;
            Rect rr = new Rect(rx + col * (halfW + 6f), ry + row * 25f * sc, halfW, 23f * sc);
            if (GUI.Button(rr, RoleNames[i], selectedRoleId == i ? btnActiveStyle : btnSmallStyle))
                selectedRoleId = i;
        }
        ry += 53f * sc;

        // 5 Emotions buttons (clicking selects AND immediately fires!)
        GUI.Label(new Rect(rx, ry, rw, 17f * sc), "2. 选择战况情绪 [1-5] (点击立刻合成发报):", smallStyle); ry += 17f * sc;
        string[] emoShort = { "[1] 冷静", "[2] 警戒", "[3] 惊恐", "[4] 绝境", "[5] 狂喜" };
        float eW = (rw - 16f) / 5f;
        for (int e = 0; e < 5; e++)
        {
            Rect er = new Rect(rx + e * (eW + 4f), ry, eW, 26f * sc);
            if (GUI.Button(er, emoShort[e], (int)selectedEmotion == e ? btnActiveStyle : btnSmallStyle) && !isSynthesizing)
                TriggerSoldierRadioSpeech(selectedRoleId, (RadioEmotionState)e);
        }
        ry += 30f * sc;

        // Giant unmistakable primary CTA + Instant Replay [R]
        float mainBtnW = rw * 0.62f;
        float replayBtnW = rw - mainBtnW - 6f;
        string speakLabel = isSynthesizing
            ? $"⏳ 合成中 (已耗时 {Time.realtimeSinceStartup - synthStartRealtime:0.0}s)..."
            : $"▶ 让 {RoleNames[selectedRoleId].Split('·')[0]} 立刻喊话";
        if (GUI.Button(new Rect(rx, ry, mainBtnW, 32f * sc), speakLabel, isSynthesizing ? btnBusyStyle : btnPrimaryStyle) && !isSynthesizing)
            TriggerSoldierRadioSpeech(selectedRoleId, selectedEmotion);
        if (GUI.Button(new Rect(rx + mainBtnW + 6f, ry, replayBtnW, 32f * sc), "↻ 重放对比 [R]", btnReplayStyle))
            ReplayLastRadioClip();
        ry += 37f * sc;

        // 3. Real Military Radio Presets + EW Jamming (0%-100%)
        GUI.Label(new Rect(rx, ry, rw, 17f * sc), "3. 战地电台制式与电磁干扰 (EW):", smallStyle); ry += 17f * sc;
        float pW = (rw - 8f) / 3f;
        string[] pLabels = { "模拟野战VHF", "数字PRC-152", "装甲车内通" };
        for (int p = 0; p < 3; p++)
        {
            if (GUI.Button(new Rect(rx + p * (pW + 4f), ry, pW, 24f * sc), pLabels[p], (int)radioPreset == p ? btnActiveStyle : btnSmallStyle))
                radioPreset = (RadioPresetMode)p;
        }
        ry += 27f * sc;

        if (radioFilter != null)
        {
            radioFilter.RadioFilterEnabled = GUI.Toggle(new Rect(rx, ry, rw * 0.56f, 20f * sc), radioFilter.RadioFilterEnabled, " [E] 军用窄带电台 (共振+静噪)");
            radioFilter.BlastBleedEnabled = GUI.Toggle(new Rect(rx + rw * 0.58f, ry, rw * 0.42f, 20f * sc), radioFilter.BlastBleedEnabled, " 近爆电磁耦合");
            ry += 20f * sc;
            radioTonesEnabled = GUI.Toggle(new Rect(rx, ry, rw * 0.54f, 20f * sc), radioTonesEnabled, " 真实电台信令 (MDC/哗声)");
            combatAmbienceEnabled = GUI.Toggle(new Rect(rx + rw * 0.56f, ry, rw * 0.44f, 20f * sc), combatAmbienceEnabled, " 交火与队友背景音");
            ry += 21f * sc;
        }

        int clarityPct = Mathf.RoundToInt((1f - jammingLevel) * 100f);
        GUI.Label(new Rect(rx, ry, rw, 18f * sc), $"电磁干扰(EW): {jammingLevel * 100f:0}%  (语音可懂度≈{clarityPct}% | 无人说话时静噪=0dB)", smallStyle);
        ry += 18f * sc;
        jammingLevel = GUI.HorizontalSlider(new Rect(rx, ry + 2f, rw, 16f * sc), jammingLevel, 0f, 1f);
        ry += 20f * sc;

        float qW = (rw - 12f) / 4f;
        float[] jVals = { 0f, 0.45f, 0.75f, 0.95f };
        string[] jTags = { "0% 清晰", "45% 衰落", "75% 强压制", "95% 难听清" };
        for (int j = 0; j < 4; j++)
        {
            bool near = Mathf.Abs(jammingLevel - jVals[j]) < 0.08f;
            if (GUI.Button(new Rect(rx + j * (qW + 4f), ry, qW, 22f * sc), jTags[j], near ? btnActiveStyle : btnSmallStyle))
                jammingLevel = jVals[j];
        }
        ry += 26f * sc;

        // Live Broadcast Box (strict Squelch indicator!)
        bool txOpen = radioFilter != null && radioFilter.CarrierOpen;
        string squelchTag = txOpen ? "TX 信道开启" : "静噪待机(0dB静音)";
        string jamNotice = jammingLevel >= 0.75f ? " [强干扰·信号几近淹没]" : (jammingLevel >= 0.40f ? " [信号衰落断续]" : "");
        DrawBox(new Rect(rx, ry, rw, 74f * sc), new Color(0.08f, 0.14f, 0.18f, 0.94f));
        GUI.Label(new Rect(rx + 6f, ry + 4f, rw - 12f, 66f * sc),
            $"[{squelchTag}{jamNotice}] ({lastSpeakerTag}): {lastBroadcastLine}\n" +
            $"LLM={lastLlmMs:0}ms | 首字TTFA={lastTtfaMs:0}ms | TTS总={lastTtsMs:0}ms (时长={lastAudioSec:0.00}s, RTF={lastTtsRtf:0.00})",
            smallStyle);
        ry += 78f * sc;

        float logH = Mathf.Max(60f, rightPanelRect.yMax - ry - 8f);
        logScroll = GUI.BeginScrollView(new Rect(rx, ry, rw, logH), logScroll, new Rect(0f, 0f, rw - 18f, Mathf.Max(logH, radioLog.Count * 58f * sc)));
        for (int i = 0; i < radioLog.Count; i++)
        {
            DrawBox(new Rect(0f, i * 58f * sc, rw - 20f, 54f * sc), new Color(0.10f, 0.12f, 0.17f, 0.88f));
            GUI.Label(new Rect(6f, i * 58f * sc + 3f, rw - 30f, 48f * sc), radioLog[i], smallStyle);
        }
        GUI.EndScrollView();

        // Bottom-Center Live Oscilloscope & Blast Meter
        float scopeW = Screen.width - lpW - rpW - 44f;
        float scopeH = 88f * sc;
        scopeRect = new Rect(lpW + 22f, Screen.height - scopeH - 12f, scopeW, scopeH);
        DrawBox(scopeRect, new Color(0.04f, 0.06f, 0.09f, 0.90f));
        GUI.Label(new Rect(scopeRect.x + 10f, scopeRect.y + 4f, 430f * sc, 20f * sc),
            $"实时电台示波器 ({squelchTag}, RMS:{(radioFilter != null ? radioFilter.LiveOutputRms : 0f):0.000}) | 爆炸总线峰值:{blastBusRms:0.00}",
            smallStyle);

        if (radioFilter != null)
        {
            int bars = 96;
            float baseX = scopeRect.x + 12f;
            float midY = scopeRect.y + scopeH * 0.62f;
            float barStep = (scopeW - 24f) / bars;
            int wIdx = radioFilter.ScopeWriteIdx;
            for (int b = 0; b < bars; b++)
            {
                float smp = radioFilter.ScopeRing[(wIdx + b * 5) & 511];
                float h = Mathf.Clamp(Mathf.Abs(smp) * 52f * sc, 2f, 30f * sc);
                DrawBox(new Rect(baseX + b * barStep, midY - h, Mathf.Max(2f, barStep - 1.5f), h * 2f),
                    radioFilter.RadioFilterEnabled ? new Color(0.24f, 0.96f, 0.56f, 0.90f) : new Color(0.35f, 0.78f, 1.0f, 0.90f));
            }
        }
    }

    // ==================== Automated Benchmark + Visual/WAV Capture (--bench16-audio) ====================

    public void StartBenchFromArgs(string[] args)
    {
        StartCoroutine(RunBenchRoutine(args));
    }

    IEnumerator RunBenchRoutine(string[] args)
    {
        string outDir = GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, "out_16_audio"));
        bool captureShots = HasFlag("--capture-shots");
        string samplesDir = Path.Combine(outDir, "samples");
        Directory.CreateDirectory(samplesDir);

        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = 120;
        Application.runInBackground = true;
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return null;
        yield return null;

        IsActive = true;
        EnsureAudioInfrastructure();
        EnsureMaterials();
        if (bootstrap != null && bootstrap.stage8Controller != null)
            bootstrap.stage8Controller.SetState("noon");
        World = new AcousticPhysicsWorld { SpeedOfSoundEnabled = true };
        BuildRangeEnvironment();

        // Warm up idle FPS + verify strict Squelch silence (idle_radio_rms == 0.0)
        var fpsSw = Stopwatch.StartNew();
        for (int f = 0; f < 45; f++) yield return null;
        fpsSw.Stop();
        double idleFps = 45.0 / Math.Max(0.001, fpsSw.Elapsed.TotalSeconds);
        smoothedFps = Mathf.Min(240f, (float)idleFps);
        float idleRadioRms = radioFilter != null ? radioFilter.LiveOutputRms : 99f;

        // Start TTS sidecar with async Qwen3-1.7B CUDA-Graph warmup + start CPU Local LLM server
        yield return BootTtsSidecarRoutine(preloadQwen: true);
        yield return EnsureLocalLlmRunningRoutine();
        float qwenWaitDeadline = Time.realtimeSinceStartup + 75f;
        while (ttsOnline && !qwenReady && Time.realtimeSinceStartup < qwenWaitDeadline)
        {
            yield return new WaitForSecondsRealtime(0.5f);
            Task<string> pollQ = TryGetHealthJsonAsync($"http://127.0.0.1:{TtsPort}/health");
            while (!pollQ.IsCompleted) yield return null;
            if (!string.IsNullOrEmpty(pollQ.Result)) ParseTtsHealth(pollQ.Result);
        }

        IEnumerator Capture(string fileName)
        {
            UpdateCamera();
            yield return null;
            if (captureShots)
            {
                yield return new WaitForEndOfFrame();
                var tex = ScreenCapture.CaptureScreenshotAsTexture();
                if (tex != null)
                {
                    File.WriteAllBytes(Path.Combine(outDir, fileName), tex.EncodeToPNG());
                    Destroy(tex);
                }
            }
        }

        // Export Hybrid CC0 real-dry + Pure Procedural (de-sined) explosion WAV samples & verify Shot 1
        blastSourceMode = BlastAudioSourceMode.HybridRealDry;
        AudioSurfaceMaterial[] mats = { AudioSurfaceMaterial.Steel, AudioSurfaceMaterial.Concrete, AudioSurfaceMaterial.Sand, AudioSurfaceMaterial.Water };
        float[] dists = { 18f, 85f, 180f, 260f };
        for (int i = 0; i < 4; i++)
        {
            var ev = World.TriggerBlast(AudioOrdnanceKind.Howitzer155mm, mats[i], Mathf.RoundToInt(dists[i] * 1000f), (i - 1) * 4000, (uint)(1600 + i));
            float[] stereoH = ProceduralAudioDsp.SynthesizeHybridBlastStereoPcm(in ev, dryBank, 0, 0);
            ProceduralAudioDsp.ExportWavFile(Path.Combine(samplesDir, $"blast_hybrid_{(int)dists[i]}m_{mats[i].ToString().ToLowerInvariant()}.wav"), stereoH, ProceduralAudioDsp.SynthSampleRate, 2);
            if (i == 0 || i == 3)
            {
                float[] stereoP = ProceduralAudioDsp.SynthesizeBlastStereoPcm(in ev, 0, 0);
                ProceduralAudioDsp.ExportWavFile(Path.Combine(samplesDir, $"blast_proc_{(int)dists[i]}m_{mats[i].ToString().ToLowerInvariant()}.wav"), stereoP, ProceduralAudioDsp.SynthSampleRate, 2);
            }
            SpawnExplosionFlash(ev);
        }
        // Step a few ticks so wavefronts & 18m/85m blasts are actively playing
        for (int t = 0; t < 5; t++)
        {
            World.Step();
            for (int a = 0; a < World.ArrivedThisTick.Count; a++) PlayArrivedBlastAudio(World.ArrivedThisTick[a]);
            yield return new WaitForSecondsRealtime(0.05f);
        }
        orbitYaw = 68f; orbitPitch = 20f; orbitDist = 38f; focusLocal = new Vector3(14f, 2f, 0f);
        lastBlastTelemetry = "混合CC0实录+物理声学 | 18m(+50ms/16kHz)..260m(+750ms/820Hz)";
        yield return Capture("s16_01_physics_explosion_wavefront.png");

        // Shot 2: Track B Zero-VRAM PhraseBank Ceiling (<20ms rule splice + ~250ms CPU LLM JSON slot-fill)
        voiceEngine = TtsEngineMode.PhraseBankZeroVram;
        textSource = TextSourceMode.RuleTemplate;
        englishRadioMode = false;
        radioPreset = RadioPresetMode.AnalogVhfFm;
        jammingLevel = 0f;
        StartCoroutine(SynthesizeAndPlayRadioRoutine(0, RadioEmotionState.Panic, null, Path.Combine(samplesDir, "trackB_phrasebank_rule_urgent")));
        while (!pendingSpeakQueueDone) yield return null;
        double phraseBankRuleMs = lastTtsMs;

        textSource = TextSourceMode.LocalLlm;
        StartCoroutine(SynthesizeAndPlayRadioRoutine(2, RadioEmotionState.Panic, null, Path.Combine(samplesDir, "trackB_phrasebank_llm_urgent")));
        while (!pendingSpeakQueueDone) yield return null;
        double phraseBankLlmMs = lastLlmMs;
        double phraseBankLlmTotalMs = lastTtfaMs;
        yield return new WaitForSecondsRealtime(0.35f);
        orbitYaw = 64f; orbitPitch = 22f; orbitDist = 32f; focusLocal = new Vector3(-2f, 1.8f, 0f);
        yield return Capture("s16_02_trackB_phrasebank_hud.png");

        // Kokoro CPU control measurement
        voiceEngine = TtsEngineMode.KokoroCpu;
        textSource = TextSourceMode.RuleTemplate;
        StartCoroutine(SynthesizeAndPlayRadioRoutine(1, RadioEmotionState.Alert, null, Path.Combine(samplesDir, "kokoro_cpu_role1_alert")));
        double kokoroFpsAccum = 0; int kokoroFrames = 0;
        while (!pendingSpeakQueueDone)
        {
            var fsw = Stopwatch.StartNew();
            yield return null;
            fsw.Stop();
            kokoroFpsAccum += fsw.Elapsed.TotalSeconds;
            kokoroFrames++;
        }
        double kokoroMs = lastTtsMs;
        double kokoroRtf = lastTtsRtf;
        double kokoroConcurrentFps = kokoroFpsAccum > 0.001 ? kokoroFrames / kokoroFpsAccum : idleFps;

        // Shot 3: Track A Free-Form Streaming Ceiling
        // 3A. Qwen3-1.7B-Base Clone (runs first on preloaded clone model -> zero cold swap inside metrics)
        voiceEngine = TtsEngineMode.Qwen3BaseCloneStream;
        textSource = TextSourceMode.RuleTemplate;
        englishRadioMode = false;
        radioPreset = RadioPresetMode.AnalogVhfFm;
        jammingLevel = 0f;
        StartCoroutine(SynthesizeAndPlayRadioRoutine(0, RadioEmotionState.Calm, null, Path.Combine(samplesDir, "trackA_clone_calm"), variantIdx: 0));
        while (!pendingSpeakQueueDone) yield return null;
        double qwenCalmTtfaMs = lastTtfaMs;
        double qwenCalmTotalMs = lastTtsMs;

        string panicBase = Path.Combine(samplesDir, "trackA_clone_panic");
        StartCoroutine(SynthesizeAndPlayRadioRoutine(0, RadioEmotionState.Panic, null, panicBase, variantIdx: 0));
        double qwenFpsAccum = 0; int qwenFrames = 0;
        while (!pendingSpeakQueueDone)
        {
            var fsw = Stopwatch.StartNew();
            yield return null;
            fsw.Stop();
            qwenFpsAccum += fsw.Elapsed.TotalSeconds;
            qwenFrames++;
        }
        double qwenPanicTtfaMs = lastTtfaMs;
        double qwenPanicTotalMs = lastTtsMs;
        double qwenRtf = lastTtsRtf;
        double qwenVramMb = lastTtsVramMb;
        double qwenConcurrentFps = qwenFpsAccum > 0.001 ? qwenFrames / qwenFpsAccum : idleFps;

        StartCoroutine(SynthesizeAndPlayRadioRoutine(2, RadioEmotionState.Desperate, null, Path.Combine(samplesDir, "trackA_clone_desperate"), variantIdx: 0));
        while (!pendingSpeakQueueDone) yield return null;
        double qwenDesperateTtfaMs = lastTtfaMs;

        StartCoroutine(SynthesizeAndPlayRadioRoutine(3, RadioEmotionState.Victory, null, Path.Combine(samplesDir, "trackA_clone_victory"), variantIdx: 0));
        while (!pendingSpeakQueueDone) yield return null;
        double qwenVictoryTtfaMs = lastTtfaMs;

        // Multinational tactical contrast: real English NATO speaker clone
        englishRadioMode = true;
        StartCoroutine(SynthesizeAndPlayRadioRoutine(0, RadioEmotionState.Panic, null, Path.Combine(samplesDir, "trackA_clone_en_panic"), variantIdx: 0));
        while (!pendingSpeakQueueDone) yield return null;
        double qwenEnTtfaMs = lastTtfaMs;
        englishRadioMode = false;

        smoothedFps = Mathf.Min(240f, (float)qwenConcurrentFps);

        if (File.Exists(panicBase + "_dry.wav") &&
            ProceduralAudioDsp.TryDecodeWav(File.ReadAllBytes(panicBase + "_dry.wav"), out float[] pDry, out int pCh, out int pSr))
        {
            ProceduralAudioDsp.ExportWavFile(panicBase + "_radio_jam00.wav",
                ProceduralAudioDsp.ProcessVoiceThroughRadioOffline(pDry, pSr, RadioPresetMode.AnalogVhfFm, 0.00f, true, ambienceBank, 1, true, true), pSr, 1);
            ProceduralAudioDsp.ExportWavFile(panicBase + "_radio_jam55.wav",
                ProceduralAudioDsp.ProcessVoiceThroughRadioOffline(pDry, pSr, RadioPresetMode.AnalogVhfFm, 0.55f, true, ambienceBank, 1, true, true), pSr, 1);
            ProceduralAudioDsp.ExportWavFile(panicBase + "_radio_jam90.wav",
                ProceduralAudioDsp.ProcessVoiceThroughRadioOffline(pDry, pSr, RadioPresetMode.AnalogVhfFm, 0.90f, true, ambienceBank, 1, true, true), pSr, 1);
            ProceduralAudioDsp.ExportWavFile(panicBase + "_prc152_jam75.wav",
                ProceduralAudioDsp.ProcessVoiceThroughRadioOffline(pDry, pSr, RadioPresetMode.DigitalPrc152, 0.75f, true, ambienceBank, 1, true, true), pSr, 1);
        }

        // 3B. Qwen3-VoiceDesign (unmeasured warmup ping isolates model-swap CUDA Graph capture cost)
        voiceEngine = TtsEngineMode.Qwen3VoiceDesignStream;
        StartCoroutine(SynthesizeAndPlayRadioRoutine(0, RadioEmotionState.Calm, "洞幺收到，完毕。", null, variantIdx: 0));
        while (!pendingSpeakQueueDone) yield return null;

        radioPreset = RadioPresetMode.AnalogVhfFm;
        jammingLevel = 0f;
        StartCoroutine(SynthesizeAndPlayRadioRoutine(0, RadioEmotionState.Calm, null, Path.Combine(samplesDir, "trackA_vd_calm_vhf"), variantIdx: 0));
        while (!pendingSpeakQueueDone) yield return null;

        StartCoroutine(SynthesizeAndPlayRadioRoutine(0, RadioEmotionState.Panic, null, Path.Combine(samplesDir, "trackA_vd_panic_vhf"), variantIdx: 0));
        while (!pendingSpeakQueueDone) yield return null;
        double vdPanicTtfaMs = lastTtfaMs;
        double vdPanicTotalMs = lastTtsMs;
        double vdRtf = lastTtsRtf;

        radioPreset = RadioPresetMode.DigitalPrc152;
        StartCoroutine(SynthesizeAndPlayRadioRoutine(0, RadioEmotionState.Panic, null, Path.Combine(samplesDir, "trackA_vd_panic_stutter_prc152"), variantIdx: 1));
        while (!pendingSpeakQueueDone) yield return null;

        radioPreset = RadioPresetMode.VehicleIntercom;
        StartCoroutine(SynthesizeAndPlayRadioRoutine(3, RadioEmotionState.Desperate, null, Path.Combine(samplesDir, "trackA_vd_desperate_intercom"), variantIdx: 1));
        while (!pendingSpeakQueueDone) yield return null;

        // Showcase 55% EW Jamming live on screen with stabilized VoiceDesign
        radioPreset = RadioPresetMode.AnalogVhfFm;
        jammingLevel = 0.55f;
        StartCoroutine(SynthesizeAndPlayRadioRoutine(0, RadioEmotionState.Panic, null, null, variantIdx: 0));
        while (!pendingSpeakQueueDone) yield return null;
        yield return new WaitForSecondsRealtime(0.25f);
        yield return Capture("s16_03_qwen_gpu_emotion_panic.png");

        // Shot 4: End-to-End Local LLM (Qwen3-0.6B CPU) -> Qwen3-1.7B VoiceDesign Streaming -> PRC-152 Digital (75% Jamming)
        textSource = TextSourceMode.LocalLlm;
        voiceEngine = TtsEngineMode.Qwen3VoiceDesignStream;
        radioPreset = RadioPresetMode.DigitalPrc152;
        jammingLevel = 0.75f;
        StartCoroutine(SynthesizeAndPlayRadioRoutine(2, RadioEmotionState.Desperate, null, Path.Combine(samplesDir, "trackA_e2e_llm")));
        while (!pendingSpeakQueueDone) yield return null;
        yield return new WaitForSecondsRealtime(0.25f);
        yield return Capture("s16_04_llm_to_tts_end2end.png");

        bool allPassed = ttsOnline && kokoroMs > 0 && qwenReady && phraseBank.IsReady &&
                         phraseBankRuleMs < 50.0 && qwenPanicTtfaMs > 0 && qwenPanicTtfaMs < 2500.0 &&
                         qwenRtf < 1.0 && vdPanicTtfaMs > 0 && vdPanicTtfaMs < 2500.0 && vdRtf < 1.0 &&
                         idleRadioRms < 0.0001f && dryBank.IsReady &&
                         File.Exists(Path.Combine(samplesDir, "trackB_phrasebank_rule_urgent_radio.wav")) &&
                         File.Exists(panicBase + "_radio_jam90.wav") &&
                         File.Exists(Path.Combine(samplesDir, "trackA_vd_panic_vhf_radio.wav")) &&
                         File.Exists(Path.Combine(samplesDir, "trackA_vd_panic_stutter_prc152_radio.wav")) &&
                         File.Exists(Path.Combine(samplesDir, "trackA_vd_desperate_intercom_radio.wav")) &&
                         File.Exists(Path.Combine(samplesDir, "trackA_clone_en_panic_radio.wav")) &&
                         File.Exists(Path.Combine(samplesDir, "trackA_e2e_llm_radio.wav"));

        string json = string.Format(CultureInfo.InvariantCulture,
            "{{\n" +
            "  \"all_passed\": {0},\n" +
            "  \"tts_online\": {1},\n" +
            "  \"qwen_ready\": {2},\n" +
            "  \"llm_online\": {3},\n" +
            "  \"llm_live_text_ok\": {4},\n" +
            "  \"idle_radio_rms\": {5:0.0000},\n" +
            "  \"dry_bank_count\": {6},\n" +
            "  \"phrasebank_count\": {7},\n" +
            "  \"phrasebank_rule_ms\": {8:0.00},\n" +
            "  \"phrasebank_llm_ms\": {9:0.0},\n" +
            "  \"phrasebank_llm_total_ms\": {10:0.0},\n" +
            "  \"idle_fps\": {11:0.0},\n" +
            "  \"kokoro_cpu_ms\": {12:0.0},\n" +
            "  \"kokoro_rtf\": {13:0.000},\n" +
            "  \"kokoro_concurrent_fps\": {14:0.0},\n" +
            "  \"qwen_clone_calm_ttfa_ms\": {15:0.0},\n" +
            "  \"qwen_clone_calm_total_ms\": {16:0.0},\n" +
            "  \"qwen_clone_panic_ttfa_ms\": {17:0.0},\n" +
            "  \"qwen_clone_panic_total_ms\": {18:0.0},\n" +
            "  \"qwen_clone_desperate_ttfa_ms\": {19:0.0},\n" +
            "  \"qwen_clone_victory_ttfa_ms\": {20:0.0},\n" +
            "  \"qwen_clone_en_ttfa_ms\": {21:0.0},\n" +
            "  \"qwen_rtf\": {22:0.000},\n" +
            "  \"qwen_vram_mb\": {23:0.0},\n" +
            "  \"qwen_concurrent_fps\": {24:0.0},\n" +
            "  \"qwen_vd_panic_ttfa_ms\": {25:0.0},\n" +
            "  \"qwen_vd_panic_total_ms\": {26:0.0},\n" +
            "  \"qwen_vd_rtf\": {27:0.000},\n" +
            "  \"e2e_llm_ms\": {28:0.0},\n" +
            "  \"e2e_tts_ttfa_ms\": {29:0.0},\n" +
            "  \"e2e_tts_total_ms\": {30:0.0},\n" +
            "  \"last_line\": \"{31}\"\n" +
            "}}\n",
            allPassed ? "true" : "false",
            ttsOnline ? "true" : "false",
            qwenReady ? "true" : "false",
            llmOnline ? "true" : "false",
            lastLineFromLlm ? "true" : "false",
            idleRadioRms,
            dryBank.LoadedCount,
            phraseBank.LoadedCount,
            phraseBankRuleMs,
            phraseBankLlmMs,
            phraseBankLlmTotalMs,
            idleFps,
            kokoroMs,
            kokoroRtf,
            kokoroConcurrentFps,
            qwenCalmTtfaMs,
            qwenCalmTotalMs,
            qwenPanicTtfaMs,
            qwenPanicTotalMs,
            qwenDesperateTtfaMs,
            qwenVictoryTtfaMs,
            qwenEnTtfaMs,
            qwenRtf,
            qwenVramMb,
            qwenConcurrentFps,
            vdPanicTtfaMs,
            vdPanicTotalMs,
            vdRtf,
            lastLlmMs,
            lastTtfaMs,
            lastTtsMs,
            EscapeJsonStr(lastBroadcastLine));
        File.WriteAllText(Path.Combine(outDir, "bench16_audio_summary.json"), json, new UTF8Encoding(false));
        Debug.Log($"[Stage16Bench] DONE all_passed={allPassed} phraseRule={phraseBankRuleMs:0.0}ms cloneTTFA={qwenPanicTtfaMs:0}ms cloneRTF={qwenRtf:0.000} vdTTFA={vdPanicTtfaMs:0}ms vdRTF={vdRtf:0.000} vram={qwenVramMb:0}MB");

        ShutdownSidecars();
        Application.Quit(allPassed ? 0 : 1);
    }

    static bool HasFlag(string flag)
    {
        var args = Environment.GetCommandLineArgs();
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
