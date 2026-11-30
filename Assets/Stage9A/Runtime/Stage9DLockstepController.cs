using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using UnityEngine;
using Dwd.SimCore;
using Debug = UnityEngine.Debug;

/// <summary>
/// Stage 9D Two-Machine Deterministic Lockstep & Outpost Skirmish Controller:
/// - Interactive LAN Host (Blue) / Join (Red) via [N] or --lan-host / --lan-join
/// - 3D Outpost Capture Points (A/B/C), Ticket Scoreboard & Sync Telemetry HUD
/// - Headless/1080p Automated --bench9d-marathon (30,000 + 5,000 ticks) & --bench9d-lan-auto E2E
/// </summary>
public class Stage9DLockstepController : MonoBehaviour
{
    public Stage9ARtsBootstrap bootstrap;

    public bool IsActive { get; private set; }
    public bool ShowLobby { get; private set; }

    private LockstepSession session;
    private LockstepHello activeHello;
    private Stage9FCityDistrict clientVisualCity;
    private bool useVisualBootstrap;
    private bool matchOverHandled;
    private string savedReplayPath = "";
    private double simRateKbPerSec;
    private float rateSampleTimer;
    private long lastRateBytes;

    // Lobby UI state
    private string targetIpInput = "192.168.2.65";
    private string portInput = "27015";
    private string ticketsInput = "300";
    private string cityCountInput = "80";
    private string cachedLocalIp = "127.0.0.1";
    private string lobbyStatus = "准备就绪：幻14点左侧开房，XPS输入幻14 IP后点右侧加入。";
    private bool waitingHandshakeInUi;
    private Team pendingLocalTeam = Team.Blue;
    private bool pendingCityVisualBuilt;

    // Outpost 3D beacons
    private GameObject outpostContainer;
    private readonly List<MeshRenderer> outpostFlagRenderers = new List<MeshRenderer>();
    private readonly List<LineRenderer> outpostRingRenderers = new List<LineRenderer>();

    // Cached UI textures
    private static Texture2D uiTex;
    private bool autoCliMode;

    public void ToggleLobby()
    {
        if (IsActive) return;
        ShowLobby = !ShowLobby;
        if (ShowLobby) cachedLocalIp = DetectLocalLanIp();
    }

    public bool IsPointerOverLanGui(Vector2 guiPt)
    {
        if (ShowLobby)
        {
            Rect panel = GetLobbyRect();
            if (panel.Contains(guiPt)) return true;
        }
        if (IsActive && session != null && session.HandshakeCompleted && bootstrap != null && bootstrap.World != null)
        {
            if (bootstrap.World.WinnerTeam != 0 || session.DesyncDetected)
            {
                Rect winBox = GetVictoryRect();
                if (winBox.Contains(guiPt)) return true;
            }
            else if (!session.IsConnected)
            {
                Rect discBox = GetDisconnectRect();
                if (discBox.Contains(guiPt)) return true;
            }
        }
        return false;
    }

    static Rect GetLobbyRect() => new Rect(Screen.width * 0.5f - 230f, Screen.height * 0.5f - 155f, 460f, 310f);
    static Rect GetVictoryRect() => new Rect(Screen.width * 0.5f - 200f, Screen.height * 0.5f - 90f, 400f, 180f);
    static Rect GetDisconnectRect() => new Rect(Screen.width * 0.5f - 230f, 108f, 460f, 66f);

    void Start()
    {
        if (!bootstrap) bootstrap = GetComponent<Stage9ARtsBootstrap>() ?? FindFirstObjectByType<Stage9ARtsBootstrap>();
        cachedLocalIp = DetectLocalLanIp();

        if (autoCliMode) return;

        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--lan-host", StringComparison.OrdinalIgnoreCase))
            {
                int port = int.TryParse(Stage9BBenchmark.GetArg(args, "--port", "27015"), out int p) ? p : 27015;
                int tickets = int.TryParse(Stage9BBenchmark.GetArg(args, "--tickets", "300"), out int tk) ? tk : 300;
                int buildings = int.TryParse(Stage9BBenchmark.GetArg(args, "--buildings", "80"), out int bld) ? bld : 80;
                string quality = Stage9BBenchmark.GetArg(args, "--quality", "high").ToLowerInvariant();
                ApplyQualityPreset(quality);
                StartInteractiveHost(port, tickets, buildings);
                return;
            }
            if (string.Equals(args[i], "--lan-join", StringComparison.OrdinalIgnoreCase))
            {
                string ip = (i + 1 < args.Length && !args[i + 1].StartsWith("--")) ? args[i + 1] : Stage9BBenchmark.GetArg(args, "--host", "127.0.0.1");
                int port = int.TryParse(Stage9BBenchmark.GetArg(args, "--port", "27015"), out int p) ? p : 27015;
                string quality = Stage9BBenchmark.GetArg(args, "--quality", "low").ToLowerInvariant();
                targetIpInput = ip;
                ApplyQualityPreset(quality);
                StartInteractiveClient(ip, port);
                return;
            }
        }
    }

    public void StartFromArgs(string[] args)
    {
        autoCliMode = true;
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--bench9d-marathon", StringComparison.OrdinalIgnoreCase))
            {
                string outDir = Stage9BBenchmark.GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, "bench9d_marathon"));
                string refDir = Stage9BBenchmark.GetArg(args, "--ref-dir", "");
                int ticks = int.TryParse(Stage9BBenchmark.GetArg(args, "--ticks", "30000"), out int t) ? Math.Max(100, t) : 30000;
                int massTicks = int.TryParse(Stage9BBenchmark.GetArg(args, "--mass-ticks", "5000"), out int mt) ? Math.Max(100, mt) : 5000;
                RunMarathonCli(outDir, refDir, ticks, massTicks);
                return;
            }
            if (string.Equals(args[i], "--bench9d-lan-auto", StringComparison.OrdinalIgnoreCase))
            {
                StartCoroutine(RunLanAutoCoroutine(args));
                return;
            }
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

    // =========================================================================
    // Interactive LAN Host / Join
    // =========================================================================
    public void StartInteractiveHost(int port, int startingTickets, int cityBuildings)
    {
        CleanupSession();
        Application.runInBackground = true;
        Screen.sleepTimeout = SleepTimeout.NeverSleep;
        IsActive = true;
        ShowLobby = false;
        useVisualBootstrap = true;
        matchOverHandled = false;
        pendingLocalTeam = Team.Blue;
        waitingHandshakeInUi = true;
        lobbyStatus = $"主机监听 {cachedLocalIp}:{port}（蓝军），等待对方加入...";

        uint worldSeed = 0x9D88001u;
        uint citySeed = 104729u;
        SimMapGrid grid = BuildHostGridAndCity(citySeed, cityBuildings, buildVisuals: true, out _);

        var cfg = CreateOutpostConfig(enableParallel: true);
        bootstrap.InitializeLockstepWorld(grid, cfg, worldSeed, maxTanks: 128, maxProjectiles: 1024, w =>
        {
            PopulateOutpost88Armies(w, startingTickets);
        }, Team.Blue);

        BuildOutpostBeacons(bootstrap.World);
        FocusCameraForTeam(Team.Blue);

        activeHello = new LockstepHello
        {
            ProtocolVersion = 1,
            WorldSeed = worldSeed,
            MapStaticHash = grid.StaticHash(),
            StartingTickets = startingTickets,
            CitySeed = citySeed,
            CityBuildings = cityBuildings,
            UnitCount = bootstrap.World.TankCount,
            EnableParallel = cfg.EnableParallel,
            EnableOutpostMode = cfg.EnableOutpostMode,
            StaticFlagsRle = grid.EncodeStaticFlagsRle(),
            HeightMilliBytes = grid.EncodeHeightMilli()
        };

        session = new LockstepSession(isHost: true, new LockstepConfig { TurnLengthTicks = 3, DelayTurns = 2, DefaultPort = port });
        session.StartHost(port, activeHello);
    }

    public void StartInteractiveClient(string hostIp, int port)
    {
        CleanupSession();
        Application.runInBackground = true;
        Screen.sleepTimeout = SleepTimeout.NeverSleep;
        IsActive = true;
        ShowLobby = false;
        useVisualBootstrap = true;
        matchOverHandled = false;
        pendingLocalTeam = Team.Red;
        waitingHandshakeInUi = true;
        pendingCityVisualBuilt = false;
        lobbyStatus = $"正在连接主机 {hostIp}:{port}（红军）...";

        session = new LockstepSession(isHost: false, new LockstepConfig { TurnLengthTicks = 3, DelayTurns = 2, DefaultPort = port });
        session.StartClient(hostIp, port);
    }

    public void SubmitLocalCommand(SimCommand cmd)
    {
        session?.SubmitLocalCommand(cmd);
    }

    void Update()
    {
        if (autoCliMode || !IsActive || session == null) return;

        if (!session.HandshakeCompleted)
        {
            session.PumpNetworkOnly(bootstrap != null ? bootstrap.World : null);
            if (session.HandshakeCompleted)
            {
                if (pendingLocalTeam == Team.Red && !pendingCityVisualBuilt)
                {
                    InitClientWorldFromHello(session.RemoteHello, buildVisuals: true);
                    pendingCityVisualBuilt = true;
                }
                waitingHandshakeInUi = false;
                lobbyStatus = $"已连接（{(pendingLocalTeam == Team.Blue ? "主机·蓝军" : "客户端·红军")}）";
            }
            return;
        }

        if (bootstrap == null || bootstrap.World == null) return;

        int prevTick = bootstrap.World.CurrentTick;
        var sw = Stopwatch.StartNew();
        int stepped = session.PollAndAdvance(bootstrap.World, Time.unscaledDeltaTime, out float alpha);
        sw.Stop();

        if (stepped > 0)
        {
            double perStepMs = sw.Elapsed.TotalMilliseconds / stepped;
            for (int k = 0; k < stepped; k++)
                bootstrap.FlushExternalStepMetrics(perStepMs);
            UpdateOutpostBeaconVisuals(bootstrap.World);
        }

        bootstrap.SyncVisuals(alpha, Time.deltaTime);

        rateSampleTimer += Time.unscaledDeltaTime;
        if (rateSampleTimer >= 1.0f)
        {
            var st = session.GetStats();
            long curBytes = st.GameplayBytesSent + st.GameplayBytesReceived;
            simRateKbPerSec = (curBytes - lastRateBytes) / Math.Max(0.1, rateSampleTimer) / 1024.0;
            lastRateBytes = curBytes;
            rateSampleTimer = 0f;
        }

        if ((bootstrap.World.WinnerTeam != 0 || session.DesyncDetected) && !matchOverHandled)
        {
            matchOverHandled = true;
            SaveInteractiveReplayFile();
        }
    }

    void SaveInteractiveReplayFile()
    {
        if (session == null || activeHello == null || bootstrap == null || bootstrap.World == null) return;
        try
        {
            string baseDir = Directory.GetParent(Application.dataPath)?.FullName ?? Application.persistentDataPath;
            string dir = Path.Combine(baseDir, "replays_9d");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"match9d_{DateTime.Now:yyyyMMdd_HHmmss}.json");
            File.WriteAllText(path, session.BuildReplayJson(activeHello.WorldSeed, activeHello.MapStaticHash, bootstrap.World.CurrentTick), new UTF8Encoding(false));
            savedReplayPath = path;
            Debug.Log($"[Stage9D] Saved lockstep replay to {path}");
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[Stage9D] Replay save warning: {ex.Message}");
        }
    }

    // =========================================================================
    // Shared Outpost Map, Height Bake, & Symmetric Army Population
    // =========================================================================
    static SimConfig CreateOutpostConfig(bool enableParallel)
    {
        var cfg = SimConfig.CreateDefault();
        cfg.AllowTankWading = true;
        cfg.EnableParallel = enableParallel;
        cfg.EnableOutpostMode = true;
        return cfg;
    }

    static List<Rect> BuildOutpostExclusionRects()
    {
        return new List<Rect>
        {
            Rect.MinMaxRect(-130f, -135f, -35f, 55f),  // Blue deployment flank
            Rect.MinMaxRect(55f, -135f, 175f, 55f),    // Red deployment flank
            Rect.MinMaxRect(-12f, 40f, 32f, 84f),      // Outpost A clear pad
            Rect.MinMaxRect(36f, -32f, 80f, 12f),      // Outpost B clear pad
            Rect.MinMaxRect(-16f, -88f, 28f, -44f)     // Outpost C clear pad
        };
    }

    SimMapGrid BuildHostGridAndCity(uint citySeed, int cityBuildings, bool buildVisuals, out Stage9FCityDistrict cityOut)
    {
        string gridPath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "stage8f_map_grid.bytes");
        var baseRaw = SimMapGrid.LoadFromBytes(File.ReadAllBytes(gridPath));
        SimMapGrid grid = Stage9ARtsBootstrap.CreateExpandedPlayableGrid(baseRaw);

        cityOut = null;
        if (cityBuildings > 0)
        {
            byte[] cleanCells = (byte[])grid.StaticFlags.Clone();
            var excludeRects = BuildOutpostExclusionRects();
            if (buildVisuals && bootstrap != null)
            {
                var district = bootstrap.CityDistrict ?? (clientVisualCity ?? (clientVisualCity = new Stage9FCityDistrict()));
                district.BuildDistrict(citySeed, cityBuildings, Stage9ARtsBootstrap.SampleBaseTerrainY, grid, cleanCells, null, excludeRects, null);
                cityOut = district;
            }
            else
            {
                cityOut = new Stage9FCityDistrict();
                cityOut.BuildDistrict(citySeed, cityBuildings, Stage9ARtsBootstrap.SampleBaseTerrainY, grid, cleanCells, null, excludeRects, null);
            }
        }

        BakeHeightMilli(grid);
        return grid;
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

    void InitClientWorldFromHello(LockstepHello hello, bool buildVisuals)
    {
        activeHello = hello;
        SimMapGrid clientGrid = SimMapGrid.DecodeStaticFlagsRle(hello.StaticFlagsRle);
        clientGrid.DecodeHeightMilli(hello.HeightMilliBytes);
        if (clientGrid.StaticHash() != hello.MapStaticHash)
            throw new InvalidOperationException($"MapStaticHash mismatch after RLE decode: local={clientGrid.StaticHash():X8} host={hello.MapStaticHash:X8}");

        if (buildVisuals && hello.CityBuildings > 0 && bootstrap != null)
        {
            if (clientVisualCity == null) clientVisualCity = new Stage9FCityDistrict();
            // Pass grid=null so client builds exact identical 3D buildings without mutating Host's decoded StaticFlags
            clientVisualCity.BuildDistrict(hello.CitySeed, hello.CityBuildings, Stage9ARtsBootstrap.SampleBaseTerrainY, null, null, null, BuildOutpostExclusionRects(), null);
        }

        var cfg = CreateOutpostConfig(hello.EnableParallel);
        bootstrap.InitializeLockstepWorld(clientGrid, cfg, hello.WorldSeed, maxTanks: 128, maxProjectiles: 1024, w =>
        {
            PopulateOutpost88Armies(w, hello.StartingTickets);
        }, Team.Red);

        if (buildVisuals)
        {
            BuildOutpostBeacons(bootstrap.World);
            FocusCameraForTeam(Team.Red);
        }
    }

    static void PopulateOutpost88Armies(SimWorld w, int startingTickets)
    {
        // Symmetric 44 units/side = 88 combined-arms units: 16 Tanks + 24 Riflemen (3x 8-man squads) + 2 Drones + 2 E-Motos
        for (int i = 0; i < 16; i++)
        {
            int r = i / 4, c = i % 4;
            w.SpawnTank(Team.Blue, FixVec2.FromInts(-106 + c * 9, -36 + r * 12), Fix32.Zero);
            w.SpawnTank(Team.Red, FixVec2.FromInts(134 + c * 9, -36 + r * 12), Fix32.Pi);
        }
        for (int s = 0; s < 24; s++)
        {
            int r = s / 4, c = s % 4;
            w.SpawnUnit(UnitKind.Rifleman, Team.Blue, FixVec2.FromInts(-64 + c * 3, -32 + r * 8), Fix32.Zero);
            w.SpawnUnit(UnitKind.Rifleman, Team.Red, FixVec2.FromInts(106 + c * 3, -32 + r * 8), Fix32.Pi);
        }
        for (int d = 0; d < 2; d++)
        {
            w.SpawnUnit(UnitKind.Drone, Team.Blue, FixVec2.FromInts(-78, -22 + d * 24), Fix32.Zero);
            w.SpawnUnit(UnitKind.Drone, Team.Red, FixVec2.FromInts(118, -22 + d * 24), Fix32.Pi);
        }
        for (int b = 0; b < 2; b++)
        {
            w.SpawnBike(FixVec2.FromInts(-60, -24 + b * 24), Fix32.Zero);
            w.SpawnBike(FixVec2.FromInts(104, -24 + b * 24), Fix32.Pi);
        }

        w.FormInfantrySquads(8);
        w.ConfigureDefaultOutposts(startingTickets);
    }

    void FocusCameraForTeam(Team tm)
    {
        if (bootstrap == null || bootstrap.cameraController == null) return;
        if (tm == Team.Blue)
            bootstrap.cameraController.FocusPoint(new Vector3(-35f, 0f, -14f), 145f, 38f);
        else
            bootstrap.cameraController.FocusPoint(new Vector3(68f, 0f, -14f), 145f, -38f);
    }

    // =========================================================================
    // 3D Outpost Beacons + HUD / Lobby OnGUI
    // =========================================================================
    void BuildOutpostBeacons(SimWorld w)
    {
        if (outpostContainer != null) Destroy(outpostContainer);
        outpostFlagRenderers.Clear();
        outpostRingRenderers.Clear();
        if (w == null || w.OutpostCount <= 0) return;

        outpostContainer = new GameObject("Stage9D_OutpostBeacons");
        Shader unlitSh = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
        for (int i = 0; i < w.OutpostCount; i++)
        {
            ref readonly OutpostState op = ref w.Outposts[i];
            float ox = Stage9ARtsBootstrap.ToFloat(op.Pos.X);
            float oz = Stage9ARtsBootstrap.ToFloat(op.Pos.Z);
            float oy = Stage9ARtsBootstrap.SampleBaseTerrainY(ox, oz);
            float rad = Stage9ARtsBootstrap.ToFloat(op.CaptureRadius);

            var node = new GameObject($"Outpost_{(char)('A' + i)}");
            node.transform.SetParent(outpostContainer.transform, false);
            node.transform.position = new Vector3(ox, oy, oz);

            var pole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Destroy(pole.GetComponent<Collider>());
            pole.name = "Pole";
            pole.transform.SetParent(node.transform, false);
            pole.transform.localPosition = new Vector3(0f, 5.5f, 0f);
            pole.transform.localScale = new Vector3(0.45f, 5.5f, 0.45f);
            pole.GetComponent<MeshRenderer>().sharedMaterial = new Material(unlitSh) { color = new Color(0.24f, 0.27f, 0.32f, 1f) };

            var flag = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(flag.GetComponent<Collider>());
            flag.name = "BeaconHead";
            flag.transform.SetParent(node.transform, false);
            flag.transform.localPosition = new Vector3(0f, 11.4f, 0f);
            flag.transform.localScale = new Vector3(2.8f, 1.8f, 2.8f);
            var fMr = flag.GetComponent<MeshRenderer>();
            fMr.sharedMaterial = new Material(unlitSh) { color = new Color(0.85f, 0.85f, 0.85f, 1f) };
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
            var rMat = new Material(unlitSh) { color = new Color(0.90f, 0.90f, 0.90f, 0.85f) };
            rMat.renderQueue = 3140;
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

    void OnGUI()
    {
        if (Stage8Capture.IsCapturing) return;
        if (uiTex == null)
        {
            uiTex = new Texture2D(1, 1);
            uiTex.SetPixel(0, 0, Color.white);
            uiTex.Apply();
        }

        if (ShowLobby && !IsActive)
        {
            Rect r = GetLobbyRect();
            GUI.color = new Color(0.05f, 0.08f, 0.12f, 0.94f);
            GUI.DrawTexture(r, uiTex);
            GUI.color = Color.white;
            GUI.BeginGroup(r);
            GUI.Label(new Rect(18f, 12f, 424f, 24f), "9D 双机锁步对战大厅（纯 C# TCP · 每拍哈希实时核验）");
            GUI.Label(new Rect(18f, 42f, 424f, 22f), $"本机局域网 IP：{cachedLocalIp}    |    状态：{lobbyStatus}");

            GUI.Label(new Rect(18f, 76f, 120f, 22f), "目标主机 IP：");
            targetIpInput = GUI.TextField(new Rect(140f, 76f, 170f, 22f), targetIpInput);
            GUI.Label(new Rect(320f, 76f, 50f, 22f), "端口：");
            portInput = GUI.TextField(new Rect(372f, 76f, 68f, 22f), portInput);

            GUI.Label(new Rect(18f, 108f, 120f, 22f), "初始票数：");
            ticketsInput = GUI.TextField(new Rect(140f, 108f, 75f, 22f), ticketsInput);
            GUI.Label(new Rect(230f, 108f, 100f, 22f), "城区建筑数：");
            cityCountInput = GUI.TextField(new Rect(335f, 108f, 105f, 22f), cityCountInput);

            GUI.Label(new Rect(18f, 144f, 424f, 38f),
                "规则：地图分布 A / B / C 三个前哨据点，占点每秒消耗敌方票数；票数先归零或全歼敌军获胜。仅传输玩家指令，与同屏单位数量无关。");

            int port = int.TryParse(portInput, out int pVal) ? pVal : 27015;
            int tk = int.TryParse(ticketsInput, out int tVal) ? Math.Max(50, tVal) : 300;
            int bld = int.TryParse(cityCountInput, out int bVal) ? Math.Clamp(bVal, 0, 200) : 80;

            GUI.color = new Color(0.20f, 0.55f, 0.90f, 1f);
            if (GUI.Button(new Rect(18f, 198f, 204f, 42f), "开房当主机（蓝军）"))
                StartInteractiveHost(port, tk, bld);

            GUI.color = new Color(0.88f, 0.30f, 0.24f, 1f);
            if (GUI.Button(new Rect(238f, 198f, 204f, 42f), "加入主机（红军）"))
                StartInteractiveClient(targetIpInput.Trim(), port);

            GUI.color = Color.white;
            if (GUI.Button(new Rect(160f, 256f, 140f, 32f), "关闭 [N]"))
                ShowLobby = false;

            GUI.EndGroup();
            return;
        }

        if (!IsActive || session == null) return;

        bool hideHud = bootstrap != null && bootstrap.debugOverlay != null && !bootstrap.debugOverlay.showHud;
        if (hideHud) return;

        if (!session.HandshakeCompleted)
        {
            Rect waitR = new Rect(Screen.width * 0.5f - 230f, 54f, 460f, 58f);
            GUI.color = new Color(0.06f, 0.09f, 0.14f, 0.90f);
            GUI.DrawTexture(waitR, uiTex);
            GUI.color = Color.white;
            GUI.Label(new Rect(waitR.x + 14f, waitR.y + 8f, waitR.width - 28f, 42f),
                $"[{pendingLocalTeam}] 锁步等待握手：{lobbyStatus}\n若首次联机弹窗提示 Windows 防火墙，请允许「专用网络」访问。");
            return;
        }

        if (bootstrap == null || bootstrap.World == null) return;
        SimWorld w = bootstrap.World;

        // Top-center Scoreboard + Outposts + Lockstep Sync Bar
        float sbW = 690f;
        Rect sbRect = new Rect(Screen.width * 0.5f - sbW * 0.5f, 44f, sbW, 56f);
        GUI.color = new Color(0.04f, 0.06f, 0.10f, 0.84f);
        GUI.DrawTexture(sbRect, uiTex);
        GUI.color = Color.white;

        var st = session.GetStats();
        string roleTag = bootstrap.LocalPlayerTeam == Team.Blue ? "主机·蓝军" : "客机·红军";
        string opStr = "";
        for (int i = 0; i < w.OutpostCount; i++)
        {
            ref readonly OutpostState op = ref w.Outposts[i];
            string stTxt = op.Contested != 0 ? "争夺" : (op.Owner == 1 ? "蓝" : (op.Owner == 2 ? "红" : "中立"));
            opStr += $" [{(char)('A' + i)}:{stTxt}({op.CaptureProgress:+0;-0;0})]";
        }
        string syncBadge = session.DesyncDetected
            ? $"DESYNC @{session.DesyncTick} (L:{session.DesyncLocalHash:X8} != R:{session.DesyncRemoteHash:X8})"
            : $"SYNC OK ({st.HashesVerified}拍)";

        GUI.Label(new Rect(sbRect.x + 12f, sbRect.y + 5f, sbRect.width - 24f, 22f),
            $"[{roleTag}]   蓝军票数: {w.BlueTickets}   vs   红军票数: {w.RedTickets}   |{opStr}");
        GUI.Label(new Rect(sbRect.x + 12f, sbRect.y + 29f, sbRect.width - 24f, 22f),
            $"Tick:{w.CurrentTick} | Hash:0x{w.LastStateHash:X16} | RTT:{st.LastRttMs:0.0}ms | 流量:{simRateKbPerSec:0.0}KB/s | 停顿:{st.StallCount}次 | {syncBadge}");

        // World-space floating outpost progress markers
        Camera cam = bootstrap.cameraController != null ? bootstrap.cameraController.cam : Camera.main;
        if (cam != null)
        {
            for (int i = 0; i < w.OutpostCount; i++)
            {
                ref readonly OutpostState op = ref w.Outposts[i];
                float ox = Stage9ARtsBootstrap.ToFloat(op.Pos.X);
                float oz = Stage9ARtsBootstrap.ToFloat(op.Pos.Z);
                float oy = Stage9ARtsBootstrap.SampleBaseTerrainY(ox, oz) + 14.0f;
                Vector3 sp = cam.WorldToScreenPoint(new Vector3(ox, oy, oz));
                if (sp.z <= 0f) continue;
                float gx = sp.x - 42f;
                float gy = Screen.height - sp.y - 12f;
                Rect lblRect = new Rect(gx, gy, 84f, 22f);
                if (gx < 8f || gx > Screen.width - 92f || gy < 8f || gy > Screen.height - 30f || sbRect.Overlaps(lblRect))
                    continue;
                GUI.color = new Color(0.04f, 0.06f, 0.1f, 0.78f);
                GUI.DrawTexture(lblRect, uiTex);
                GUI.color = op.Owner == 1 ? new Color(0.35f, 0.85f, 1f) : (op.Owner == 2 ? new Color(1f, 0.35f, 0.3f) : Color.white);
                GUI.Label(new Rect(gx + 6f, gy + 2f, 76f, 18f), $"据点{(char)('A' + i)} {op.CaptureProgress:+0;-0;0}%");
                GUI.color = Color.white;
            }
        }

        if (!autoCliMode && w.WinnerTeam == 0 && !session.DesyncDetected)
        {
            if (!session.IsConnected)
            {
                Rect dR = GetDisconnectRect();
                GUI.color = new Color(0.24f, 0.06f, 0.06f, 0.94f);
                GUI.DrawTexture(dR, uiTex);
                GUI.color = Color.white;
                string errTxt = string.IsNullOrEmpty(session.TransportError) ? "对端已退出或网络中断" : session.TransportError;
                GUI.Label(new Rect(dR.x + 14f, dR.y + 8f, dR.width - 130f, 48f),
                    $"连接已断开（{errTxt}），锁步对局已暂停");
                if (GUI.Button(new Rect(dR.x + dR.width - 112f, dR.y + 17f, 96f, 32f), "退出联机"))
                {
                    CleanupSession();
                    IsActive = false;
                    bootstrap.LocalPlayerTeam = Team.Blue;
                    bootstrap.ResetMatch();
                }
            }
            else if (session.CurrentStallMs >= 1000.0)
            {
                Rect stR = new Rect(Screen.width * 0.5f - 220f, 108f, 440f, 32f);
                GUI.color = new Color(0.24f, 0.16f, 0.03f, 0.92f);
                GUI.DrawTexture(stR, uiTex);
                GUI.color = new Color(1f, 0.92f, 0.65f, 1f);
                GUI.Label(new Rect(stR.x + 14f, stR.y + 5f, stR.width - 28f, 22f),
                    $"正在等待对方同步（已等待 {session.CurrentStallMs / 1000.0:0.0} 秒）...");
                GUI.color = Color.white;
            }
        }

        if (w.WinnerTeam != 0 || session.DesyncDetected)
        {
            Rect vR = GetVictoryRect();
            GUI.color = new Color(0.04f, 0.06f, 0.10f, 0.94f);
            GUI.DrawTexture(vR, uiTex);
            GUI.color = Color.white;
            string headline = session.DesyncDetected
                ? $"检测到不同步（Tick {session.DesyncTick}）"
                : (w.WinnerTeam == 1 ? "蓝军胜利！（主机方）" : "红军胜利！（客机方）");
            string reason = session.DesyncDetected
                ? $"L={session.DesyncLocalHash:X16} vs R={session.DesyncRemoteHash:X16}"
                : (w.WinReason == 1 ? "原因：敌方前哨票数归零" : "原因：全歼敌军");
            GUI.Label(new Rect(vR.x + 18f, vR.y + 18f, vR.width - 36f, 28f), headline);
            GUI.Label(new Rect(vR.x + 18f, vR.y + 50f, vR.width - 36f, 24f), $"{reason} | 结尾哈希: 0x{w.LastStateHash:X16}");
            GUI.Label(new Rect(vR.x + 18f, vR.y + 78f, vR.width - 36f, 44f),
                $"回放已存：{savedReplayPath}");
            if (!autoCliMode && GUI.Button(new Rect(vR.x + 130f, vR.y + 132f, 140f, 32f), "退出联机"))
            {
                CleanupSession();
                IsActive = false;
                bootstrap.LocalPlayerTeam = Team.Blue;
                bootstrap.ResetMatch();
            }
        }
    }

    // =========================================================================
    // CLI 1: --bench9d-marathon (30,000 + 5,000 ticks + optional reference diff)
    // =========================================================================
    void RunMarathonCli(string outDir, string refDir, int ticks30k, int ticks5k)
    {
        try
        {
            Directory.CreateDirectory(outDir);
            string gridPath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "stage8f_map_grid.bytes");
            byte[] gridBytes = File.ReadAllBytes(gridPath);

            SimMapGrid MakeExpGrid()
            {
                return LockstepMarathon.CreateMarathonMap(gridBytes);
            }

            Debug.Log($"[Stage9D-Marathon] Starting 30,000-tick Combined-Arms MT vs 1T + 5,000-tick Mass 1000u...");
            MarathonRunResult res30kMT = LockstepMarathon.RunCombinedArms30k(MakeExpGrid(), enableParallel: true, ticks: ticks30k, capturePerTickHashes: true);
            MarathonRunResult res30k1T = LockstepMarathon.RunCombinedArms30k(MakeExpGrid(), enableParallel: false, ticks: ticks30k, capturePerTickHashes: true);

            HashCompareSummary parCmp = LockstepMarathon.CompareHashes(res30k1T.PerTickHashes, res30kMT.PerTickHashes);
            if (!parCmp.AllExact)
                throw new Exception($"Marathon 1T vs MT diverged at tick {parCmp.FirstDivergeTick}: {parCmp.HashA:X16} vs {parCmp.HashB:X16}");

            MarathonRunResult res5kMass = LockstepMarathon.RunMassScale5k(MakeExpGrid(), enableParallel: true, ticks: ticks5k, capturePerTickHashes: true);

            string bin30k = Path.Combine(outDir, "marathon_30k_hashes.bin");
            string bin5k = Path.Combine(outDir, "marathon_5k_mass_hashes.bin");
            LockstepMarathon.WriteHashBinaryFile(bin30k, res30kMT.PerTickHashes);
            LockstepMarathon.WriteHashBinaryFile(bin5k, res5kMass.PerTickHashes);

            int ref30kMatched = -1, ref30kTotal = 0, ref30kDiverge = -1;
            int ref5kMatched = -1, ref5kTotal = 0, ref5kDiverge = -1;
            bool refComparePass = true;

            if (!string.IsNullOrEmpty(refDir) && Directory.Exists(refDir))
            {
                string r30Path = Path.Combine(refDir, "marathon_30k_hashes.bin");
                if (File.Exists(r30Path))
                {
                    ulong[] ref30 = LockstepMarathon.ReadHashBinaryFile(r30Path);
                    var c30 = LockstepMarathon.CompareHashes(ref30, res30kMT.PerTickHashes);
                    ref30kMatched = c30.MatchedTicks;
                    ref30kTotal = c30.ComparedTicks;
                    ref30kDiverge = c30.FirstDivergeTick;
                    if (!c30.AllExact) refComparePass = false;
                }
                string r5Path = Path.Combine(refDir, "marathon_5k_mass_hashes.bin");
                if (File.Exists(r5Path))
                {
                    ulong[] ref5 = LockstepMarathon.ReadHashBinaryFile(r5Path);
                    var c5 = LockstepMarathon.CompareHashes(ref5, res5kMass.PerTickHashes);
                    ref5kMatched = c5.MatchedTicks;
                    ref5kTotal = c5.ComparedTicks;
                    ref5kDiverge = c5.FirstDivergeTick;
                    if (!c5.AllExact) refComparePass = false;
                }
            }

            string summaryJson = Path.Combine(outDir, "marathon_summary.json");
            var sb = new StringBuilder(1024);
            sb.Append("{\n");
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"cpu\": \"{0}\",\n", Stage9BBenchmark.EscapeJson(SystemInfo.processorType));
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"cpu_cores\": {0},\n", SystemInfo.processorCount);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"m30k_ticks\": {0},\n", res30kMT.Ticks);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"m30k_units\": {0},\n", res30kMT.UnitCount);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"m30k_1t_mt_matched\": {0},\n", parCmp.MatchedTicks);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"m30k_final_hash\": \"{0:X16}\",\n", res30kMT.FinalHash);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"m30k_hashes_sha256\": \"{0}\",\n", res30kMT.HashesSha256);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"m30k_mt_avg_ms\": {0:0.000},\n", res30kMT.AvgStepMs);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"m30k_1t_avg_ms\": {0:0.000},\n", res30k1T.AvgStepMs);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"m30k_craters\": {0},\n", res30kMT.CratersEnd);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"m5k_ticks\": {0},\n", res5kMass.Ticks);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"m5k_units\": {0},\n", res5kMass.UnitCount);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"m5k_final_hash\": \"{0:X16}\",\n", res5kMass.FinalHash);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"m5k_hashes_sha256\": \"{0}\",\n", res5kMass.HashesSha256);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"m5k_mt_avg_ms\": {0:0.000},\n", res5kMass.AvgStepMs);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"ref_compared\": {0},\n", (ref30kTotal > 0 || ref5kTotal > 0) ? "true" : "false");
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"ref_30k_matched\": {0},\n", ref30kMatched);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"ref_30k_total\": {0},\n", ref30kTotal);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"ref_30k_diverge_tick\": {0},\n", ref30kDiverge);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"ref_5k_matched\": {0},\n", ref5kMatched);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"ref_5k_total\": {0},\n", ref5kTotal);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"ref_5k_diverge_tick\": {0},\n", ref5kDiverge);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"all_pass\": {0}\n", refComparePass ? "true" : "false");
            sb.Append("}\n");
            File.WriteAllText(summaryJson, sb.ToString(), new UTF8Encoding(false));

            Debug.Log($"[Stage9D-Marathon] PASS 30k={res30kMT.FinalHash:X16} sha={res30kMT.HashesSha256.Substring(0, 16)} ({res30kMT.AvgStepMs:0.00}ms/step) | 5kMass={res5kMass.FinalHash:X16} sha={res5kMass.HashesSha256.Substring(0, 16)} ({res5kMass.AvgStepMs:0.00}ms/step) | refPass={refComparePass}");
            Application.Quit(refComparePass ? 0 : 2);
        }
        catch (Exception ex)
        {
            Debug.LogError($"[Stage9D-Marathon] FAIL: {ex}");
            Application.Quit(1);
        }
    }

    // =========================================================================
    // CLI 2: --bench9d-lan-auto (Real 2-Process Unity Standalone TCP Lockstep)
    // =========================================================================
    IEnumerator RunLanAutoCoroutine(string[] args)
    {
        string role = Stage9BBenchmark.GetArg(args, "--role", "host").ToLowerInvariant();
        string hostIp = Stage9BBenchmark.GetArg(args, "--host", "127.0.0.1");
        int port = int.TryParse(Stage9BBenchmark.GetArg(args, "--port", "27015"), out int p) ? p : 27015;
        int targetUnits = int.TryParse(Stage9BBenchmark.GetArg(args, "--units", "88"), out int u) ? u : 88;
        int totalTicks = int.TryParse(Stage9BBenchmark.GetArg(args, "--ticks", "600"), out int tk) ? Math.Max(60, tk) : 600;
        string quality = Stage9BBenchmark.GetArg(args, "--quality", role == "host" ? "high" : "low").ToLowerInvariant();
        string outDir = Stage9BBenchmark.GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, "lan9d_out"));
        int latMs = int.TryParse(Stage9BBenchmark.GetArg(args, "--latency-ms", "0"), out int lm) ? Math.Max(0, lm) : 0;
        int jitMs = int.TryParse(Stage9BBenchmark.GetArg(args, "--jitter-ms", "0"), out int jm) ? Math.Max(0, jm) : 0;
        bool captureShots = Stage9BBenchmark.HasArg(args, "--capture-shots");
        bool isHost = role == "host";
        bool visualMode = targetUnits < 256 && !Application.isBatchMode;

        Directory.CreateDirectory(outDir);
        if (visualMode)
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            Application.runInBackground = true;
            Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
            ApplyQualityPreset(quality);
            yield return null;
            yield return null;
        }
        else
        {
            Application.runInBackground = true;
        }

        var imp = (latMs > 0 || jitMs > 0)
            ? new SimulatedNetImpairment { BaseOneWayMs = latMs, JitterMs = jitMs, SpikeMs = jitMs * 3, SpikeEveryPackets = 35 }
            : null;
        var lCfg = new LockstepConfig { TurnLengthTicks = 3, DelayTurns = 2, DefaultPort = port };
        session = new LockstepSession(isHost, lCfg, imp);
        IsActive = true;
        ShowLobby = false;
        pendingLocalTeam = isHost ? Team.Blue : Team.Red;

        SimWorld localWorld = null;
        SimMapGrid decodedMapForReplay = null;
        uint worldSeed = targetUnits >= 256 ? 0x9D10001u : 0x9D88001u;
        uint citySeed = 104729u;
        int cityBuildings = targetUnits < 256 ? 80 : 0;

        if (isHost)
        {
            SimMapGrid hGrid;
            if (targetUnits >= 256)
            {
                string gp = Path.Combine(Application.streamingAssetsPath, "Stage9A", "stage8f_map_grid.bytes");
                hGrid = Stage9ARtsBootstrap.CreateExpandedPlayableGrid(SimMapGrid.LoadFromBytes(File.ReadAllBytes(gp)));
                BakeHeightMilli(hGrid);
                var sc = CreateOutpostConfig(true);
                localWorld = new SimWorld(hGrid, sc, worldSeed, maxTanks: targetUnits + 32, maxProjectiles: 2048);
                localWorld.GroundHeightSampler = hGrid.SampleFixedHeight;
                PopulateMass1000Armies(localWorld);
            }
            else
            {
                hGrid = BuildHostGridAndCity(citySeed, cityBuildings, buildVisuals: visualMode, out _);
                var sc = CreateOutpostConfig(true);
                if (visualMode && bootstrap != null)
                {
                    bootstrap.InitializeLockstepWorld(hGrid, sc, worldSeed, maxTanks: 128, maxProjectiles: 1024, w => PopulateOutpost88Armies(w, 300), Team.Blue);
                    localWorld = bootstrap.World;
                    BuildOutpostBeacons(localWorld);
                    FocusCameraForTeam(Team.Blue);
                }
                else
                {
                    localWorld = new SimWorld(hGrid, sc, worldSeed, maxTanks: 128, maxProjectiles: 1024);
                    localWorld.GroundHeightSampler = hGrid.SampleFixedHeight;
                    PopulateOutpost88Armies(localWorld, 300);
                }
            }

            activeHello = new LockstepHello
            {
                ProtocolVersion = 1,
                WorldSeed = worldSeed,
                MapStaticHash = hGrid.StaticHash(),
                StartingTickets = 300,
                CitySeed = citySeed,
                CityBuildings = cityBuildings,
                UnitCount = localWorld.TankCount,
                EnableParallel = true,
                EnableOutpostMode = true,
                StaticFlagsRle = hGrid.EncodeStaticFlagsRle(),
                HeightMilliBytes = hGrid.EncodeHeightMilli()
            };
            decodedMapForReplay = SimMapGrid.DecodeStaticFlagsRle(activeHello.StaticFlagsRle);
            decodedMapForReplay.DecodeHeightMilli(activeHello.HeightMilliBytes);
            session.StartHost(port, activeHello);
        }
        else
        {
            session.StartClient(hostIp, port);
        }

        // Wait up to 20s for TCP handshake
        var hsSw = Stopwatch.StartNew();
        while (!session.HandshakeCompleted && hsSw.Elapsed.TotalSeconds < 20.0)
        {
            session.PumpNetworkOnly(localWorld);
            if (!isHost && session.HandshakeCompleted && localWorld == null)
            {
                activeHello = session.RemoteHello;
                decodedMapForReplay = SimMapGrid.DecodeStaticFlagsRle(activeHello.StaticFlagsRle);
                decodedMapForReplay.DecodeHeightMilli(activeHello.HeightMilliBytes);

                if (targetUnits >= 256)
                {
                    var sc = CreateOutpostConfig(true);
                    localWorld = new SimWorld(decodedMapForReplay, sc, activeHello.WorldSeed, maxTanks: targetUnits + 32, maxProjectiles: 2048);
                    localWorld.GroundHeightSampler = decodedMapForReplay.SampleFixedHeight;
                    PopulateMass1000Armies(localWorld);
                }
                else if (visualMode && bootstrap != null)
                {
                    InitClientWorldFromHello(activeHello, buildVisuals: true);
                    localWorld = bootstrap.World;
                }
                else
                {
                    var sc = CreateOutpostConfig(true);
                    localWorld = new SimWorld(decodedMapForReplay, sc, activeHello.WorldSeed, maxTanks: 128, maxProjectiles: 1024);
                    localWorld.GroundHeightSampler = decodedMapForReplay.SampleFixedHeight;
                    PopulateOutpost88Armies(localWorld, activeHello.StartingTickets);
                }
            }
            yield return null;
        }

        if (!session.HandshakeCompleted || localWorld == null)
        {
            Debug.LogError($"[Stage9D-LAN-Auto] {role} handshake FAILED err={session.TransportError}");
            Application.Quit(1);
            yield break;
        }

        if (isHost)
        {
            // Keep clean snapshot of initial decoded map for offline replay verification
            decodedMapForReplay = SimMapGrid.DecodeStaticFlagsRle(activeHello.StaticFlagsRle);
            decodedMapForReplay.DecodeHeightMilli(activeHello.HeightMilliBytes);
        }

        Team myTeam = isHost ? Team.Blue : Team.Red;
        var myAll = CollectTeamIds(localWorld, myTeam, dronesOnly: false);
        var myDrones = CollectTeamIds(localWorld, myTeam, dronesOnly: true);

        bool capOverview = false;
        bool capMid = false;
        int lastCmdTick = -100;
        int cmdWave = 0;

        var wallSw = Stopwatch.StartNew();
        var frameFpsDts = new List<double>(2048);
        var frameSw = Stopwatch.StartNew();

        while (localWorld.CurrentTick < totalTicks && !session.DesyncDetected && wallSw.Elapsed.TotalSeconds < 60.0)
        {
            // Scripted deterministic-by-tick AI commander orders sent OVER REAL TCP LOCKSTEP!
            if (localWorld.CurrentTick != lastCmdTick &&
                (localWorld.CurrentTick == 6 || (localWorld.CurrentTick - lastCmdTick >= 90 && localWorld.CurrentTick < totalTicks - 24)))
            {
                lastCmdTick = localWorld.CurrentTick;
                int opIdx = (myTeam == Team.Blue ? cmdWave : (cmdWave + 2)) % Math.Max(1, localWorld.OutpostCount);
                FixVec2 goal = localWorld.OutpostCount > 0 ? localWorld.Outposts[opIdx].Pos : FixVec2.FromInts(myTeam == Team.Blue ? 58 : -30, -10);
                session.SubmitLocalCommand(new SimCommand { Type = CommandType.AttackMove, Team = myTeam, TargetPos = goal, TargetUnitId = -1, UnitIds = myAll });
                if (myDrones.Length > 0)
                    session.SubmitLocalCommand(new SimCommand { Type = CommandType.AttackGround, Team = myTeam, TargetPos = goal, TargetUnitId = -1, UnitIds = myDrones });
                cmdWave++;
            }

            if (visualMode)
            {
                yield return null;
                frameSw.Stop();
                double dt = frameSw.Elapsed.TotalSeconds;
                frameSw.Restart();
                if (dt > 0.0) frameFpsDts.Add(dt);

                var stepSw = Stopwatch.StartNew();
                int stepped = session.PollAndAdvance(localWorld, Math.Max(dt, 0.05), out float alpha, totalTicks);
                stepSw.Stop();
                if (stepped > 0)
                {
                    double perMs = stepSw.Elapsed.TotalMilliseconds / stepped;
                    for (int k = 0; k < stepped; k++) bootstrap.FlushExternalStepMetrics(perMs);
                    UpdateOutpostBeaconVisuals(localWorld);
                    var liveSt = session.GetStats();
                    simRateKbPerSec = (liveSt.GameplayBytesSent + liveSt.GameplayBytesReceived) / Math.Max(0.5, localWorld.CurrentTick / 20.0) / 1024.0;
                }
                bootstrap.SyncVisuals(alpha, (float)dt);

                if (captureShots && !capOverview && localWorld.CurrentTick >= Math.Min(90, totalTicks / 3))
                {
                    capOverview = true;
                    yield return new WaitForEndOfFrame();
                    Stage9BBenchmark.CaptureScreenPng(Path.Combine(outDir, $"s9d_{role}_{targetUnits}u_overview.png"));
                }
                if (captureShots && !capMid && localWorld.CurrentTick >= (totalTicks * 2) / 3)
                {
                    capMid = true;
                    if (bootstrap.cameraController != null)
                        bootstrap.cameraController.FocusPoint(new Vector3(58f, 0f, -10f), 110f, isHost ? 28f : -28f);
                    bootstrap.SyncVisuals(1f, 0f);
                    yield return null;
                    yield return new WaitForEndOfFrame();
                    Stage9BBenchmark.CaptureScreenPng(Path.Combine(outDir, $"s9d_{role}_{targetUnits}u_midbattle.png"));
                }
            }
            else
            {
                session.StepOneLockstepTick(localWorld);
                yield return null;
            }
        }
        wallSw.Stop();

        // Pump extra frames for up to 1.5s so trailing verified hashes settle cleanly over TCP
        double settleStart = wallSw.Elapsed.TotalSeconds;
        var tailSw = Stopwatch.StartNew();
        while (tailSw.Elapsed.TotalMilliseconds < 800 && !session.DesyncDetected)
        {
            session.PumpNetworkOnly(localWorld);
            yield return null;
        }

        ulong liveHash = localWorld.LastStateHash;
        int finalTick = localWorld.CurrentTick;
        var stats = session.GetStats();
        bool desynced = session.DesyncDetected;

        // Verify offline replay from recorded TCP lockstep command tape!
        bool replayExact = false;
        ulong replayHash = 0UL;
        if (!desynced && decodedMapForReplay != null)
        {
            decodedMapForReplay.ClearDynamic();
            var rCfg = CreateOutpostConfig(true);
            var rw = new SimWorld(decodedMapForReplay, rCfg, activeHello.WorldSeed, maxTanks: Math.Max(128, targetUnits + 32), maxProjectiles: 2048);
            rw.GroundHeightSampler = decodedMapForReplay.SampleFixedHeight;
            if (targetUnits >= 256) PopulateMass1000Armies(rw);
            else PopulateOutpost88Armies(rw, activeHello.StartingTickets);

            var rec = session.RecordedCommands;
            for (int c = 0; c < rec.Count; c++)
                rw.EnqueueLockedCommand(rec[c]);
            for (int t = 0; t < finalTick; t++)
                rw.Step();
            replayHash = rw.LastStateHash;
            replayExact = (replayHash == liveHash);
        }

        double fps = (frameFpsDts.Count > 0 && wallSw.Elapsed.TotalSeconds > 0.01) ? frameFpsDts.Count / wallSw.Elapsed.TotalSeconds : 0.0;
        double gameplayKbPerSec = (stats.GameplayBytesSent + stats.GameplayBytesReceived) / Math.Max(0.1, finalTick / 20.0) / 1024.0;
        double totalKbPerSec = (stats.BytesSent + stats.BytesReceived) / Math.Max(0.1, finalTick / 20.0) / 1024.0;

        string resJson = Path.Combine(outDir, $"lan9d_{role}_{targetUnits}u.json");
        var jsb = new StringBuilder(1024);
        jsb.Append("{\n");
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"role\": \"{0}\",\n", role);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"quality\": \"{0}\",\n", quality);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"units\": {0},\n", localWorld.TankCount);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"squads\": {0},\n", localWorld.SquadCount);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"ticks\": {0},\n", finalTick);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"blue_alive\": {0},\n", localWorld.CountAlive(Team.Blue));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"red_alive\": {0},\n", localWorld.CountAlive(Team.Red));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"blue_tickets\": {0},\n", localWorld.BlueTickets);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"red_tickets\": {0},\n", localWorld.RedTickets);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"outpost_a_owner\": {0},\n", localWorld.OutpostCount > 0 ? localWorld.Outposts[0].Owner : 0);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"outpost_b_owner\": {0},\n", localWorld.OutpostCount > 1 ? localWorld.Outposts[1].Owner : 0);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"outpost_c_owner\": {0},\n", localWorld.OutpostCount > 2 ? localWorld.Outposts[2].Owner : 0);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"desync_detected\": {0},\n", desynced ? "true" : "false");
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"hashes_verified\": {0},\n", stats.HashesVerified);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"final_hash\": \"{0:X16}\",\n", liveHash);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"replay_hash\": \"{0:X16}\",\n", replayHash);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"replay_exact\": {0},\n", replayExact ? "true" : "false");
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"handshake_bytes_sent\": {0},\n", stats.HandshakeBytesSent);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"handshake_bytes_received\": {0},\n", stats.HandshakeBytesReceived);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"gameplay_bytes_sent\": {0},\n", stats.GameplayBytesSent);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"gameplay_bytes_received\": {0},\n", stats.GameplayBytesReceived);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"bytes_sent\": {0},\n", stats.BytesSent);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"bytes_received\": {0},\n", stats.BytesReceived);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"sim_kb_per_sec\": {0:0.00},\n", gameplayKbPerSec);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"total_kb_per_sec\": {0:0.00},\n", totalKbPerSec);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"avg_rtt_ms\": {0:0.00},\n", stats.AvgRttMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"stalls\": {0},\n", stats.StallCount);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"wall_fps\": {0:0.0}\n", fps);
        jsb.Append("}\n");
        File.WriteAllText(resJson, jsb.ToString(), new UTF8Encoding(false));

        if (!desynced && activeHello != null)
        {
            string repFile = Path.Combine(outDir, $"replay_{role}_{targetUnits}u.json");
            File.WriteAllText(repFile, session.BuildReplayJson(activeHello.WorldSeed, activeHello.MapStaticHash, finalTick), new UTF8Encoding(false));
        }

        Debug.Log($"[Stage9D-LAN-Auto] {role} ({targetUnits}u, q={quality}) ticks={finalTick} hash={liveHash:X16} replayExact={replayExact} desync={desynced} hs={stats.HandshakeBytesSent}B gpSent={stats.GameplayBytesSent}B rate={gameplayKbPerSec:0.00}KB/s rtt={stats.AvgRttMs:0.0}ms fps={fps:0.0}");
        CleanupSession();
        bool ok = !desynced && replayExact && finalTick >= totalTicks;
        Application.Quit(ok ? 0 : 2);
    }

    static void PopulateMass1000Armies(SimWorld w)
    {
        for (int t = 0; t < 100; t++)
        {
            int r = t / 5, c = t % 5;
            w.SpawnTank(Team.Blue, FixVec2.FromInts(-105 + c * 7, -75 + r * 8), Fix32.Zero);
            w.SpawnTank(Team.Red, FixVec2.FromInts(75 + c * 7, -75 + r * 8), Fix32.Pi);
        }
        for (int i = 0; i < 400; i++)
        {
            int r = i / 8, c = i % 8;
            w.SpawnUnit(UnitKind.Rifleman, Team.Blue, FixVec2.FromInts(-65 + c * 3, -95 + r * 4), Fix32.Zero);
            w.SpawnUnit(UnitKind.Rifleman, Team.Red, FixVec2.FromInts(45 + c * 3, -95 + r * 4), Fix32.Pi);
        }
        w.FormInfantrySquads(8);
        w.ConfigureDefaultOutposts(startingTickets: 5000);
    }

    static int[] CollectTeamIds(SimWorld w, Team tm, bool dronesOnly)
    {
        var list = new List<int>(w.TankCount);
        for (int i = 0; i < w.TankCount; i++)
        {
            if (w.Tanks[i].Team != tm) continue;
            if (dronesOnly && w.Tanks[i].Kind == UnitKind.Drone) list.Add(i);
            else if (!dronesOnly && w.Tanks[i].Kind != UnitKind.Drone) list.Add(i);
        }
        return list.ToArray();
    }

    static string DetectLocalLanIp()
    {
        try
        {
            var host = Dns.GetHostEntry(Dns.GetHostName());
            string fallback = null;
            for (int i = 0; i < host.AddressList.Length; i++)
            {
                IPAddress ip = host.AddressList[i];
                if (ip.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ip)) continue;
                string s = ip.ToString();
                if (s.StartsWith("169.254.") || s.StartsWith("172.28.") || s.StartsWith("172.18.")) continue;
                if (s.StartsWith("192.168.") || s.StartsWith("10.")) return s;
                if (fallback == null) fallback = s;
            }
            if (fallback != null) return fallback;
        }
        catch { }
        return "127.0.0.1";
    }

    void CleanupSession()
    {
        Screen.sleepTimeout = SleepTimeout.SystemSetting;
        session?.Dispose();
        session = null;
        lastRateBytes = 0;
        rateSampleTimer = 0f;
        simRateKbPerSec = 0.0;
        clientVisualCity?.Clear();
        if (outpostContainer != null) Destroy(outpostContainer);
        outpostContainer = null;
        outpostFlagRenderers.Clear();
        outpostRingRenderers.Clear();
    }

    void OnDestroy()
    {
        CleanupSession();
    }
}
