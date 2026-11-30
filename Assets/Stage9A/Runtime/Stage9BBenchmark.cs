using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Dwd.SimCore;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Debug = UnityEngine.Debug;

/// <summary>
/// Automated Stage 9B vehicle scale & bottleneck benchmark harness for Unity 6.7.
/// Supports:
///   --bench9b-sim : Pure headless Dwd.SimCore CPU rule-cap sweep (works in -batchmode -nographics).
///   --bench9b     : Full 1080p visual + combat sweep across scenes (forest/city/both), weather (noon/rain/night),
///                   quality (high/low), render mode (instanced/gameobject), LOD mode (auto/lod0), SCGI & headlights.
/// </summary>
public class Stage9BBenchmark : MonoBehaviour
{
    public Stage9ARtsBootstrap bootstrap;

    public bool ExternalManagedExit;
    public int? ExternalVSyncOverride;
    public Action<SimWorld> ExternalOnStart;
    public Action<SimWorld, double> ExternalOnFrame;
    public Func<bool> ExternalShouldContinue;

    const float FixInv = Stage9ARtsBootstrap.FixInv;
    const float FixedSimDt = 0.05f; // 20 Hz rule tick

    // -------------------------------------------------------------------------
    // Entry point
    // -------------------------------------------------------------------------
    public void StartFromArgs(string[] args)
    {
        if (!bootstrap) bootstrap = FindFirstObjectByType<Stage9ARtsBootstrap>();
        if (HasArg(args, "--bench9b-sim"))
        {
            RunSimOnlySweep(args);
            return;
        }
        StartCoroutine(RunVisualBenchCoroutine(args));
    }

    internal static bool HasArg(string[] args, string flag)
    {
        for (int i = 0; i < args.Length; i++)
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    internal static string GetArg(string[] args, string flag, string def)
    {
        for (int i = 0; i + 1 < args.Length; i++)
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return def;
    }

    // -------------------------------------------------------------------------
    // Mode 1: Pure SimCore Headless CPU Rule-Cap Sweep (--bench9b-sim)
    // -------------------------------------------------------------------------
    void RunSimOnlySweep(string[] args)
    {
        try
        {
            string tanksCsv = GetArg(args, "--tanks", "500,1000,2000,3000,4000,5000,7500,10000");
            int ticks = Math.Max(20, int.TryParse(GetArg(args, "--ticks", "200"), out int tk) ? tk : 200);
            int warmupTicks = Math.Max(5, int.TryParse(GetArg(args, "--warmup", "30"), out int wt) ? wt : 30);
            double stopMs = double.TryParse(GetArg(args, "--stop-ms", "65"), NumberStyles.Float, CultureInfo.InvariantCulture, out double sm) ? sm : 65.0;
            string outJson = GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, "bench9b_sim.json"));

            string gridPath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "stage8f_map_grid.bytes");
            var baseRaw = SimMapGrid.LoadFromBytes(File.ReadAllBytes(gridPath));
            var baseGrid = CreateBenchExpandedGrid(baseRaw, stampCity: true, stampExtraForest: true, forestPositions: null);

            var counts = ParseIntList(tanksCsv);
            var rows = new List<string>(counts.Count);
            int max20HzAvg = 0;
            int max20HzP99 = 0;

            foreach (int n in counts)
            {
                var grid = CloneGrid(baseGrid);
                var cfg = SimConfig.CreateDefault();
                cfg.AllowTankWading = true;
                var world = new SimWorld(grid, cfg, 0x9B9B0001u ^ (uint)n, maxTanks: n + 16, maxProjectiles: Math.Max(1024, n));
                SpawnOpposingArmies(world, grid, n, spreadWide: true);
                IssueSweepBattleOrders(world, n);

                // Warmup
                for (int w = 0; w < warmupTicks; w++)
                    world.Step();

                var stepMs = new double[ticks];
                var sw = new Stopwatch();
                var evs = new List<SimEvent>(256);
                int firedCount = 0;
                double sumMs = 0.0;
                double maxSingle = 0.0;
                for (int t = 0; t < ticks; t++)
                {
                    sw.Restart();
                    world.Step();
                    sw.Stop();
                    double ms = sw.Elapsed.TotalMilliseconds;
                    stepMs[t] = ms;
                    sumMs += ms;
                    if (ms > maxSingle) maxSingle = ms;
                    evs.Clear();
                    world.DrainEvents(evs);
                    for (int e = 0; e < evs.Count; e++)
                        if (evs[e].Type == SimEventType.Fired) firedCount++;
                }

                Array.Sort(stepMs);
                double avgMs = sumMs / ticks;
                double p95Ms = stepMs[Mathf.Clamp((int)(ticks * 0.95), 0, ticks - 1)];
                double p99Ms = stepMs[Mathf.Clamp((int)(ticks * 0.99), 0, ticks - 1)];
                double effHz = avgMs > 1e-6 ? 1000.0 / avgMs : 99999.0;
                bool okAvg = avgMs <= 50.0;
                bool okP99 = p99Ms <= 50.0;
                if (okAvg && n > max20HzAvg) max20HzAvg = n;
                if (okP99 && n > max20HzP99) max20HzP99 = n;

                int blueAlive = world.CountAlive(Team.Blue);
                int redAlive = world.CountAlive(Team.Red);
                int wrecks = n - (blueAlive + redAlive);

                string rowJson = string.Format(CultureInfo.InvariantCulture,
                    "{{\"tanks\":{0},\"ticks\":{1},\"avg_sim_ms\":{2:0.000},\"p95_sim_ms\":{3:0.000},\"p99_sim_ms\":{4:0.000},\"max_sim_ms\":{5:0.000},\"effective_hz\":{6:0.0},\"within_20hz_avg\":{7},\"within_20hz_p99\":{8},\"fired\":{9},\"blue_alive\":{10},\"red_alive\":{11},\"wrecks\":{12},\"final_hash\":\"{13:X16}\"}}",
                    n, ticks, avgMs, p95Ms, p99Ms, maxSingle, effHz,
                    okAvg ? "true" : "false", okP99 ? "true" : "false",
                    firedCount, blueAlive, redAlive, wrecks, world.LastStateHash);
                rows.Add(rowJson);
                Debug.Log($"[Stage9B-Sim] tanks={n} avg={avgMs:0.000}ms p95={p95Ms:0.000}ms p99={p99Ms:0.000}ms hz={effHz:0.0} wrecks={wrecks} hash={world.LastStateHash:X16}");

                if (avgMs > stopMs)
                {
                    Debug.Log($"[Stage9B-Sim] Early stop at tanks={n} because avg_sim_ms={avgMs:0.000} > {stopMs:0.0} ms");
                    break;
                }
            }

            string dir = Path.GetDirectoryName(outJson);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"cpu\": \"{0}\",\n", EscapeJson(SystemInfo.processorType));
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"cpu_cores\": {0},\n", SystemInfo.processorCount);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"ram_mb\": {0},\n", SystemInfo.systemMemorySize);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"max_20hz_avg_tanks\": {0},\n", max20HzAvg);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"max_20hz_p99_tanks\": {0},\n", max20HzP99);
            sb.Append("  \"runs\": [\n    ").Append(string.Join(",\n    ", rows)).Append("\n  ]\n}\n");
            File.WriteAllText(outJson, sb.ToString(), new UTF8Encoding(false));
            Debug.Log($"[Stage9B-Sim] Complete. max20HzAvg={max20HzAvg}, max20HzP99={max20HzP99}. Output={outJson}");
            Application.Quit(0);
        }
        catch (Exception ex)
        {
            Debug.LogError($"[Stage9B-Sim] FAIL: {ex}");
            Application.Quit(1);
        }
    }

    // -------------------------------------------------------------------------
    // Mode 2: Full 1080p Visual + Combat Benchmark (--bench9b)
    // -------------------------------------------------------------------------
    struct CachedTankPose
    {
        public float X, Y, Z;
        public float HullYawDeg;
        public Quaternion GroundTilt;
        public float PitchDeg;
        public float TurretYawDeg;
        public float BurnAmount;
        public float TrackScroll;
        public bool Alive;
        public int Lod; // 0=LOD0, 1=LOD1, 2=LOD2 proxy, -1=culled
        public float DistSq;
    }

    struct ForestInstanceItem
    {
        public int MeshGroupIdx;
        public Matrix4x4 Matrix;
    }

    IEnumerator RunVisualBenchCoroutine(string[] args)
    {
        string outDir = GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, "bench9b_out"));
        string tag = GetArg(args, "--tag", "run");
        string sceneMode = GetArg(args, "--scene", "both").ToLowerInvariant();      // forest | city | both
        string weather = GetArg(args, "--weather", "noon").ToLowerInvariant();     // noon | rain | night
        string quality = GetArg(args, "--quality", "high").ToLowerInvariant();     // high | low
        string renderMode = GetArg(args, "--render-mode", "instanced").ToLowerInvariant(); // instanced | gameobject
        string lodMode = GetArg(args, "--lod-mode", "auto").ToLowerInvariant();    // auto | lod0
        string scgiArg = GetArg(args, "--scgi", "auto").ToLowerInvariant();        // auto | on | off
        int tankCount = Math.Max(2, int.TryParse(GetArg(args, "--tanks", "500"), out int tc) ? tc : 500);
        float seconds = float.TryParse(GetArg(args, "--seconds", "8"), NumberStyles.Float, CultureInfo.InvariantCulture, out float sec) ? Mathf.Max(2f, sec) : 8f;
        int realLightsDefault = quality == "low" ? 6 : 24;
        int realLightsCount = int.TryParse(GetArg(args, "--real-lights", realLightsDefault.ToString()), out int rlc) ? Math.Max(0, rlc) : realLightsDefault;
        bool captureShots = HasArg(args, "--capture-shots");
        bool wantCity = sceneMode == "city" || sceneMode == "both";
        bool wantForest = sceneMode == "forest" || sceneMode == "both";
        bool wantScgi = scgiArg == "on" || (scgiArg == "auto" && quality == "high");

        Directory.CreateDirectory(outDir);
        QualitySettings.vSyncCount = ExternalVSyncOverride ?? 0;
        Application.targetFrameRate = -1;
        Application.runInBackground = true;
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return null;
        yield return null;

        // Clear any leftover Stage9A units cleanly
        var existingUnits = GameObject.Find("Stage9A_Units");
        if (existingUnits != null) Destroy(existingUnits);
        var s8 = bootstrap != null ? bootstrap.stage8Controller : FindFirstObjectByType<Stage8Controller>();
        if (s8 == null) s8 = FindFirstObjectByType<Stage8Controller>();

        // Collect 8A-1F tree archetypes BEFORE optionally hiding scene trees
        var forestBatches = BuildDenseForest(wantForest, wantCity, out List<Vector3> forestTreePositions);

        // Configure quality & weather
        string controllerState = weather == "night" ? "aurora" : (weather == "rain" ? "rain" : "noon");
        ConfigureQualityAndWeather(s8, quality, controllerState, wantScgi);

        // Build expanded SimMapGrid (matching 9F 270x220 = 540m x 440m)
        string gridPath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "stage8f_map_grid.bytes");
        var baseRaw = SimMapGrid.LoadFromBytes(File.ReadAllBytes(gridPath));
        var grid = CreateBenchExpandedGrid(baseRaw, stampCity: false, stampExtraForest: wantForest, forestPositions: forestTreePositions);
        byte[] cleanCells = (byte[])grid.StaticFlags.Clone();

        // Build procedural Cyberpunk city when requested (direct reuse of 9F generator)
        Stage9FCityDistrict cityDistrict = new Stage9FCityDistrict();
        double cityBuildMs = 0.0;
        int cityBuildingsCount = 0;
        int cityTris = 0;
        if (wantCity)
        {
            var excludeRects = new List<Rect>
            {
                Rect.MinMaxRect(-210f, -195f, -35f, 195f), // Blue wide deployment lane
                Rect.MinMaxRect(175f, -195f, 320f, 195f)   // Red wide eastern flank lane
            };
            var swCity = Stopwatch.StartNew();
            cityDistrict.BuildDistrict(104729u, 140, Stage9ARtsBootstrap.SampleBaseTerrainY, grid, cleanCells, null, excludeRects, null);
            swCity.Stop();
            cityBuildMs = swCity.Elapsed.TotalMilliseconds;
            cityBuildingsCount = cityDistrict.BuildingCount;
            cityTris = cityDistrict.TotalTriangles;
        }

        // Create SimWorld scaled to N tanks + N projectiles
        var cfg = SimConfig.CreateDefault();
        cfg.AllowTankWading = true;
        var world = new SimWorld(grid, cfg, 0x9B000001u ^ (uint)tankCount, maxTanks: tankCount + 16, maxProjectiles: Math.Max(1024, tankCount));
        SpawnOpposingArmies(world, grid, tankCount, spreadWide: true);
        IssueSweepBattleOrders(world, tankCount);

        // Camera framing: wide tactical battlefield overlooking center/east corridor
        var camCtrl = bootstrap != null ? bootstrap.cameraController : FindFirstObjectByType<Stage9ACameraController>();
        Camera mainCam = camCtrl != null && camCtrl.cam != null ? camCtrl.cam : Camera.main;
        if (mainCam != null)
        {
            mainCam.gameObject.SetActive(true);
            mainCam.enabled = true;
            if (wantCity && !wantForest)
                PositionCamera(mainCam, new Vector3(45f, 0f, -15f), 220f, 45f, 16f);
            else
                PositionCamera(mainCam, new Vector3(15f, 0f, -10f), 235f, 45f, 14f);
        }

        // Initialize visual renderer (instanced+LOD vs GameObject 1-by-1)
        GameObject goContainer = null;
        Material[] instLod0Mats = null;
        Material[] instLod1Mats = null;
        Material instLod2Mat = null;
        Mesh lod2Mesh = null;
        Mesh coneMesh = null;
        Mesh flareMesh = null;
        Material coneMat = null;
        Material tracerBlueMat = null;
        Material tracerRedMat = null;
        Mesh tracerCubeMesh = null;
        Light[] headlightPool = null;
        GameObject[] goTankRoots = null;
        Transform[] goTurrets = null;
        Transform[] goHullPivots = null;
        MeshRenderer[][] goArmorRenderers = null;

        if (renderMode == "gameobject")
        {
            BuildGameObjectTanks(world, out goContainer, out goTankRoots, out goHullPivots, out goTurrets, out goArmorRenderers);
        }
        else
        {
            BuildInstancedResources(
                out instLod0Mats, out instLod1Mats, out instLod2Mat, out lod2Mesh,
                out coneMesh, out flareMesh, out coneMat,
                out tracerBlueMat, out tracerRedMat, out tracerCubeMesh);
        }

        if (weather == "night" && realLightsCount > 0)
            headlightPool = BuildHeadlightPool(realLightsCount * 2);

        // Build per-tank cosmetic diversity (6 camo palettes + unique seed)
        float[] tankCamoSeed = new float[tankCount];
        Vector4[] tankTeamColors = new Vector4[tankCount];
        for (int i = 0; i < tankCount; i++)
        {
            uint h = HashU((uint)i * 747796405u + 2891336453u);
            int palette = (int)(h % 6u);
            tankCamoSeed[i] = (h & 0xFFFFu) * 0.013f;
            bool isBlue = world.Tanks[i].Team == Team.Blue;
            tankTeamColors[i] = isBlue
                ? new Vector4(0.18f, 0.44f, 0.86f, palette)
                : new Vector4(0.76f, 0.17f, 0.20f, palette);
        }

        // Precompute terrain pose cache (refreshed sparsely when tanks move significantly!)
        var poseCache = new CachedTankPose[tankCount];
        for (int i = 0; i < tankCount; i++)
        {
            TankSnapshot snap = world.CurrTankSnapshots[i];
            float wx = snap.Pos.X.Raw * FixInv;
            float wz = snap.Pos.Z.Raw * FixInv;
            float hullYaw = Stage9ARtsBootstrap.SimAngleToUnityYaw(snap.HullAngle);
            Stage9ARtsBootstrap.SampleTankSupportPose(wx, wz, hullYaw, out float gy, out Vector3 gn);
            poseCache[i] = new CachedTankPose
            {
                X = wx,
                Y = gy,
                Z = wz,
                HullYawDeg = hullYaw,
                GroundTilt = Quaternion.FromToRotation(Vector3.up, gn),
                TurretYawDeg = Stage9ARtsBootstrap.SimAngleToUnityYaw(snap.TurretAngle),
                Alive = snap.Alive != 0
            };
        }

        // Preallocate batch submission buffers & MPB pools (zero per-frame GC, safe across multi-batch > 1023!)
        const int BatchMax = 1023;
        const int MpbPoolSize = 16;
        MaterialPropertyBlock[] AllocMpbPool()
        {
            var pool = new MaterialPropertyBlock[MpbPoolSize];
            for (int k = 0; k < MpbPoolSize; k++) pool[k] = new MaterialPropertyBlock();
            return pool;
        }

        var lod0Matrices = new Matrix4x4[BatchMax];
        var lod0TurretMatrices = new Matrix4x4[BatchMax];
        var lod0BarrelMatrices = new Matrix4x4[BatchMax];
        var lod0TeamArr = new Vector4[BatchMax];
        var lod0ParamArr = new Vector4[BatchMax];
        var lod0Mpbs = AllocMpbPool();

        var lod1Matrices = new Matrix4x4[BatchMax];
        var lod1TurretMatrices = new Matrix4x4[BatchMax];
        var lod1BarrelMatrices = new Matrix4x4[BatchMax];
        var lod1TeamArr = new Vector4[BatchMax];
        var lod1ParamArr = new Vector4[BatchMax];
        var lod1Mpbs = AllocMpbPool();

        var lod2Matrices = new Matrix4x4[BatchMax];
        var lod2TeamArr = new Vector4[BatchMax];
        var lod2ParamArr = new Vector4[BatchMax];
        var lod2Mpbs = AllocMpbPool();

        var coneMatrices = new Matrix4x4[BatchMax];
        var coneColors = new Vector4[BatchMax];
        var coneMpbs = AllocMpbPool();
        var flareMatrices = new Matrix4x4[BatchMax];
        var flareColors = new Vector4[BatchMax];
        var flareMpbs = AllocMpbPool();

        var tracerBlueMatrices = new Matrix4x4[BatchMax];
        var tracerRedMatrices = new Matrix4x4[BatchMax];
        var frustumPlanes = new Plane[6];

        // Track LOD & render counts across measured frames
        int lastLod0Count = 0, lastLod1Count = 0, lastLod2Count = 0, lastCulledCount = 0;
        int lastRealLightTanks = 0, lastGlowConeTanks = 0;

        // Profilers
        using var recMainThread = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 15);
        using var recDrawCalls = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count", 15);
        using var recSetPass = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count", 15);
        using var recTriangles = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count", 15);
        using var recVertices = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Vertices Count", 15);

        void RenderFrame9B(float alpha, float simStepDt)
        {
            Vector3 camPos = mainCam != null ? mainCam.transform.position : Vector3.zero;
            if (mainCam != null) GeometryUtility.CalculateFrustumPlanes(mainCam, frustumPlanes);

            // Render dense forest first via instancing
            if (wantForest && forestBatches != null)
            {
                for (int b = 0; b < forestBatches.Count; b++)
                {
                    var fb = forestBatches[b];
                    if (fb.Mesh == null || fb.Materials == null) continue;
                    for (int sm = 0; sm < Mathf.Min(fb.Mesh.subMeshCount, fb.Materials.Length); sm++)
                    {
                        Material m = fb.Materials[sm];
                        if (m == null) continue;
                        var rp = new RenderParams(m)
                        {
                            shadowCastingMode = quality == "high" ? ShadowCastingMode.On : ShadowCastingMode.Off,
                            receiveShadows = true
                        };
                        for (int c = 0; c < fb.Chunks.Length; c++)
                            Graphics.RenderMeshInstanced(rp, fb.Mesh, sm, fb.Chunks[c], fb.Chunks[c].Length);
                    }
                }
            }

            float lod0CutoffSq = lodMode == "lod0" ? 1e12f : (quality == "high" ? 95f * 95f : 45f * 45f);
            float lod1CutoffSq = lodMode == "lod0" ? 1e12f : (quality == "high" ? 260f * 260f : 165f * 165f);
            float shadowCutoffSq = quality == "high" ? 360f * 360f : 120f * 120f;

            // Update poseCache for all tanks (sample terrain height only when XZ changed > 0.45m!)
            for (int i = 0; i < tankCount; i++)
            {
                TankSnapshot prev = world.PrevTankSnapshots[i];
                TankSnapshot curr = world.CurrTankSnapshots[i];
                float wx = Mathf.Lerp(prev.Pos.X.Raw * FixInv, curr.Pos.X.Raw * FixInv, alpha);
                float wz = Mathf.Lerp(prev.Pos.Z.Raw * FixInv, curr.Pos.Z.Raw * FixInv, alpha);
                float hullYaw = Mathf.LerpAngle(
                    Stage9ARtsBootstrap.SimAngleToUnityYaw(prev.HullAngle),
                    Stage9ARtsBootstrap.SimAngleToUnityYaw(curr.HullAngle), alpha);
                float turYaw = Mathf.LerpAngle(
                    Stage9ARtsBootstrap.SimAngleToUnityYaw(prev.TurretAngle),
                    Stage9ARtsBootstrap.SimAngleToUnityYaw(curr.TurretAngle), alpha);

                CachedTankPose pc = poseCache[i];
                float moveDx = wx - pc.X;
                float moveDz = wz - pc.Z;
                if (moveDx * moveDx + moveDz * moveDz > 0.20f)
                {
                    Stage9ARtsBootstrap.SampleTankSupportPose(wx, wz, hullYaw, out float gy, out Vector3 gn);
                    pc.Y = gy;
                    pc.GroundTilt = Quaternion.FromToRotation(Vector3.up, gn);
                }
                pc.X = wx;
                pc.Z = wz;
                pc.HullYawDeg = hullYaw;
                pc.TurretYawDeg = turYaw;
                pc.TrackScroll = curr.TrackDist.Raw * FixInv;
                pc.Alive = curr.Alive != 0;
                if (!pc.Alive) pc.BurnAmount = Mathf.Min(1f, pc.BurnAmount + simStepDt * 0.25f);

                float dx = wx - camPos.x;
                float dz = wz - camPos.z;
                float d2 = dx * dx + dz * dz;
                pc.DistSq = d2;

                if (!IsSphereInFrustum(frustumPlanes, new Vector3(wx, pc.Y + 1.4f, wz), 5.6f))
                {
                    pc.Lod = -1;
                }
                else if (d2 <= lod0CutoffSq) pc.Lod = 0;
                else if (d2 <= lod1CutoffSq) pc.Lod = 1;
                else pc.Lod = 2;
                poseCache[i] = pc;
            }

            if (renderMode == "gameobject")
            {
                for (int i = 0; i < tankCount; i++)
                {
                    CachedTankPose pc = poseCache[i];
                    var go = goTankRoots[i];
                    if (go == null) continue;
                    go.transform.position = new Vector3(pc.X, pc.Y, pc.Z);
                    if (goHullPivots[i] != null)
                        goHullPivots[i].rotation = pc.GroundTilt * Quaternion.Euler(0f, pc.HullYawDeg, 0f);
                    if (goTurrets[i] != null)
                        goTurrets[i].rotation = pc.GroundTilt * Quaternion.Euler(0f, pc.TurretYawDeg, 0f);
                }
            }
            else
            {
                Vector3 turLocal = bootstrap != null ? bootstrap.turretLocalPos : new Vector3(0f, 1.56f, -0.22f);
                Vector3 barLocal = bootstrap != null ? bootstrap.barrelLocalPos : new Vector3(0f, 0.28f, -1.36f);
                Quaternion barTiltRot = Quaternion.Euler(1.5f, 0f, 0f);

                Mesh hull0 = bootstrap.hullMesh;
                Mesh trk0 = bootstrap.tracksMesh;
                Mesh tur0 = bootstrap.turretMesh;
                Mesh bar0 = bootstrap.barrelMesh;
                Mesh hull1 = bootstrap.hullMeshLod1 != null ? bootstrap.hullMeshLod1 : hull0;
                Mesh trk1 = bootstrap.tracksMeshLod1 != null ? bootstrap.tracksMeshLod1 : trk0;
                Mesh tur1 = bootstrap.turretMeshLod1 != null ? bootstrap.turretMeshLod1 : tur0;
                Mesh bar1 = bootstrap.barrelMeshLod1 != null ? bootstrap.barrelMeshLod1 : bar0;

                int c0 = 0, c1 = 0, c2 = 0, culled = 0;
                int tot0 = 0, tot1 = 0, tot2 = 0;
                int b0 = 0, b1 = 0, b2 = 0;

                void FlushLod0()
                {
                    if (c0 == 0) return;
                    var mpb = lod0Mpbs[b0++ & (MpbPoolSize - 1)];
                    mpb.Clear();
                    mpb.SetVectorArray("_InstTeamColor", lod0TeamArr);
                    mpb.SetVectorArray("_InstParams", lod0ParamArr);
                    SubmitTankPart(hull0, instLod0Mats, bootstrap.hullSubmeshRoles, lod0Matrices, c0, mpb, ShadowCastingMode.On);
                    SubmitTankPart(trk0, instLod0Mats, bootstrap.tracksSubmeshRoles, lod0Matrices, c0, mpb, ShadowCastingMode.Off);
                    SubmitTankPart(tur0, instLod0Mats, bootstrap.turretSubmeshRoles, lod0TurretMatrices, c0, mpb, ShadowCastingMode.On);
                    SubmitTankPart(bar0, instLod0Mats, bootstrap.barrelSubmeshRoles, lod0BarrelMatrices, c0, mpb, ShadowCastingMode.Off);
                    c0 = 0;
                }

                void FlushLod1()
                {
                    if (c1 == 0) return;
                    var mpb = lod1Mpbs[b1++ & (MpbPoolSize - 1)];
                    mpb.Clear();
                    mpb.SetVectorArray("_InstTeamColor", lod1TeamArr);
                    mpb.SetVectorArray("_InstParams", lod1ParamArr);
                    ShadowCastingMode sc = quality == "high" ? ShadowCastingMode.On : ShadowCastingMode.Off;
                    SubmitTankPart(hull1, instLod1Mats, bootstrap.hullSubmeshRolesLod1 ?? bootstrap.hullSubmeshRoles, lod1Matrices, c1, mpb, sc);
                    SubmitTankPart(trk1, instLod1Mats, bootstrap.tracksSubmeshRolesLod1 ?? bootstrap.tracksSubmeshRoles, lod1Matrices, c1, mpb, ShadowCastingMode.Off);
                    SubmitTankPart(tur1, instLod1Mats, bootstrap.turretSubmeshRolesLod1 ?? bootstrap.turretSubmeshRoles, lod1TurretMatrices, c1, mpb, ShadowCastingMode.Off);
                    SubmitTankPart(bar1, instLod1Mats, bootstrap.barrelSubmeshRolesLod1 ?? bootstrap.barrelSubmeshRoles, lod1BarrelMatrices, c1, mpb, ShadowCastingMode.Off);
                    c1 = 0;
                }

                void FlushLod2()
                {
                    if (c2 == 0 || lod2Mesh == null || instLod2Mat == null) { c2 = 0; return; }
                    var mpb = lod2Mpbs[b2++ & (MpbPoolSize - 1)];
                    mpb.Clear();
                    mpb.SetVectorArray("_InstTeamColor", lod2TeamArr);
                    mpb.SetVectorArray("_InstParams", lod2ParamArr);
                    var rp = new RenderParams(instLod2Mat)
                    {
                        shadowCastingMode = ShadowCastingMode.Off,
                        receiveShadows = true,
                        matProps = mpb
                    };
                    Graphics.RenderMeshInstanced(rp, lod2Mesh, 0, lod2Matrices, c2);
                    c2 = 0;
                }

                for (int i = 0; i < tankCount; i++)
                {
                    CachedTankPose pc = poseCache[i];
                    if (pc.Lod < 0) { culled++; continue; }

                    Vector3 wPos = new Vector3(pc.X, pc.Y, pc.Z);
                    Quaternion hullRot = pc.GroundTilt * Quaternion.Euler(0f, pc.HullYawDeg, 0f);
                    Matrix4x4 hullM = Matrix4x4.TRS(wPos, hullRot, Vector3.one);

                    if (pc.Lod == 0)
                    {
                        Quaternion turRot = pc.GroundTilt * Quaternion.Euler(0f, pc.TurretYawDeg, 0f);
                        Matrix4x4 turM = Matrix4x4.TRS(wPos + hullRot * turLocal, turRot, Vector3.one);
                        Matrix4x4 barM = Matrix4x4.TRS(turM.MultiplyPoint3x4(barLocal), turRot * barTiltRot, Vector3.one);
                        lod0Matrices[c0] = hullM;
                        lod0TurretMatrices[c0] = turM;
                        lod0BarrelMatrices[c0] = barM;
                        lod0TeamArr[c0] = tankTeamColors[i];
                        lod0ParamArr[c0] = new Vector4(tankCamoSeed[i], pc.BurnAmount, tankCamoSeed[i], pc.TrackScroll);
                        c0++; tot0++;
                        if (c0 == BatchMax) FlushLod0();
                    }
                    else if (pc.Lod == 1)
                    {
                        Quaternion turRot = pc.GroundTilt * Quaternion.Euler(0f, pc.TurretYawDeg, 0f);
                        Matrix4x4 turM = Matrix4x4.TRS(wPos + hullRot * turLocal, turRot, Vector3.one);
                        Matrix4x4 barM = Matrix4x4.TRS(turM.MultiplyPoint3x4(barLocal), turRot * barTiltRot, Vector3.one);
                        lod1Matrices[c1] = hullM;
                        lod1TurretMatrices[c1] = turM;
                        lod1BarrelMatrices[c1] = barM;
                        lod1TeamArr[c1] = tankTeamColors[i];
                        lod1ParamArr[c1] = new Vector4(tankCamoSeed[i], pc.BurnAmount, tankCamoSeed[i], pc.TrackScroll);
                        c1++; tot1++;
                        if (c1 == BatchMax) FlushLod1();
                    }
                    else
                    {
                        lod2Matrices[c2] = hullM;
                        lod2TeamArr[c2] = tankTeamColors[i];
                        lod2ParamArr[c2] = new Vector4(tankCamoSeed[i], pc.BurnAmount, tankCamoSeed[i], 0f);
                        c2++; tot2++;
                        if (c2 == BatchMax) FlushLod2();
                    }
                }
                FlushLod0();
                FlushLod1();
                FlushLod2();
                lastLod0Count = tot0;
                lastLod1Count = tot1;
                lastLod2Count = tot2;
                lastCulledCount = culled;

                // Render active projectile tracers via instancing
                int bc = 0, rc = 0;
                var projs = world.CurrProjectileSnapshots;
                Vector3 tracerScale = new Vector3(0.24f, 0.24f, 2.9f);
                for (int p = 0; p < projs.Length; p++)
                {
                    ProjectileSnapshot ps = projs[p];
                    if (ps.Active == 0) continue;
                    float px = ps.Pos.X.Raw * FixInv;
                    float pz = ps.Pos.Z.Raw * FixInv;
                    float vx = ps.Vel.X.Raw * FixInv;
                    float vz = ps.Vel.Z.Raw * FixInv;
                    float py = Stage9ARtsBootstrap.SampleTerrainY(px, pz) + 1.85f;
                    Vector3 dir = new Vector3(vx, 0f, vz);
                    Quaternion q = dir.sqrMagnitude > 0.01f ? Quaternion.LookRotation(dir.normalized, Vector3.up) : Quaternion.identity;
                    Matrix4x4 pm = Matrix4x4.TRS(new Vector3(px, py, pz), q, tracerScale);
                    if (ps.Team == Team.Blue)
                    {
                        tracerBlueMatrices[bc++] = pm;
                        if (bc == BatchMax)
                        {
                            Graphics.RenderMeshInstanced(new RenderParams(tracerBlueMat), tracerCubeMesh, 0, tracerBlueMatrices, bc);
                            bc = 0;
                        }
                    }
                    else
                    {
                        tracerRedMatrices[rc++] = pm;
                        if (rc == BatchMax)
                        {
                            Graphics.RenderMeshInstanced(new RenderParams(tracerRedMat), tracerCubeMesh, 0, tracerRedMatrices, rc);
                            rc = 0;
                        }
                    }
                }
                if (bc > 0) Graphics.RenderMeshInstanced(new RenderParams(tracerBlueMat), tracerCubeMesh, 0, tracerBlueMatrices, bc);
                if (rc > 0) Graphics.RenderMeshInstanced(new RenderParams(tracerRedMat), tracerCubeMesh, 0, tracerRedMatrices, rc);
            }

            // Night lighting: nearest realLightsCount alive tanks get real URP SpotLights; remaining visible alive tanks get instanced ground cones + lens flares
            if (weather == "night")
            {
                var nearest = new List<(float d2, int idx)>(tankCount);
                for (int i = 0; i < tankCount; i++)
                {
                    CachedTankPose pc = poseCache[i];
                    if (!pc.Alive || pc.Lod < 0) continue;
                    nearest.Add((pc.DistSq, i));
                }
                nearest.Sort((a, b) => a.d2.CompareTo(b.d2));

                int realUsed = Math.Min(realLightsCount, nearest.Count);
                if (headlightPool != null)
                {
                    for (int k = 0; k < headlightPool.Length; k++)
                        if (headlightPool[k] != null) headlightPool[k].enabled = false;

                    int li = 0;
                    for (int n = 0; n < realUsed && li + 1 < headlightPool.Length; n++)
                    {
                        CachedTankPose pc = poseCache[nearest[n].idx];
                        Quaternion hullRot = pc.GroundTilt * Quaternion.Euler(0f, pc.HullYawDeg, 0f);
                        Vector3 basePos = new Vector3(pc.X, pc.Y, pc.Z);
                        for (int side = -1; side <= 1; side += 2)
                        {
                            Light sp = headlightPool[li++];
                            sp.transform.position = basePos + hullRot * new Vector3(side * 0.92f, 1.48f, -2.58f);
                            Vector3 dir = (hullRot * new Vector3(side * 0.06f, -0.22f, -1.0f)).normalized;
                            sp.transform.rotation = Quaternion.LookRotation(dir, Vector3.up);
                            sp.enabled = true;
                        }
                    }
                }
                lastRealLightTanks = realUsed;

                if (coneMesh != null && flareMesh != null && coneMat != null)
                {
                    int cc = 0, fc = 0, glowTotal = 0;
                    int bcMpb = 0, bfMpb = 0;
                    void FlushCones()
                    {
                        if (cc == 0) return;
                        var mpb = coneMpbs[bcMpb++ & (MpbPoolSize - 1)];
                        mpb.Clear();
                        mpb.SetVectorArray("_InstBeamColor", coneColors);
                        Graphics.RenderMeshInstanced(new RenderParams(coneMat) { matProps = mpb }, coneMesh, 0, coneMatrices, cc);
                        cc = 0;
                    }
                    void FlushFlares()
                    {
                        if (fc == 0) return;
                        var mpb = flareMpbs[bfMpb++ & (MpbPoolSize - 1)];
                        mpb.Clear();
                        mpb.SetVectorArray("_InstBeamColor", flareColors);
                        Graphics.RenderMeshInstanced(new RenderParams(coneMat) { matProps = mpb }, flareMesh, 0, flareMatrices, fc);
                        fc = 0;
                    }

                    for (int n = realUsed; n < nearest.Count; n++)
                    {
                        CachedTankPose pc = poseCache[nearest[n].idx];
                        Quaternion hullRot = pc.GroundTilt * Quaternion.Euler(0f, pc.HullYawDeg, 0f);
                        Vector3 basePos = new Vector3(pc.X, pc.Y, pc.Z);
                        Vector4 coneCol = new Vector4(1.05f, 0.88f, 0.58f, pc.Lod == 2 ? 0.60f : 0.82f);
                        Vector4 flareCol = new Vector4(1.65f, 1.45f, 1.05f, 1.0f);

                        // Ground beam cone projecting forward (-Z in tank local space)
                        if (pc.DistSq < 360f * 360f)
                        {
                            coneMatrices[cc] = Matrix4x4.TRS(basePos + hullRot * new Vector3(0f, 0.25f, -3.2f), hullRot, Vector3.one);
                            coneColors[cc] = coneCol;
                            cc++;
                            if (cc == BatchMax) FlushCones();
                        }

                        // Twin warm headlight flare points for all distant night tanks
                        flareMatrices[fc] = Matrix4x4.TRS(basePos + hullRot * new Vector3(-0.92f, 1.50f, -2.62f), hullRot, Vector3.one);
                        flareColors[fc] = flareCol;
                        fc++;
                        if (fc == BatchMax) FlushFlares();

                        flareMatrices[fc] = Matrix4x4.TRS(basePos + hullRot * new Vector3(0.92f, 1.50f, -2.62f), hullRot, Vector3.one);
                        flareColors[fc] = flareCol;
                        fc++;
                        if (fc == BatchMax) FlushFlares();

                        glowTotal++;
                    }
                    FlushCones();
                    FlushFlares();
                    lastGlowConeTanks = glowTotal;
                }
            }
        }

        // Warmup (live combat + rendering for 2.0s and >= 25 frames)
        var swWall = new Stopwatch();
        double warmAccum = 0.0;
        swWall.Start();
        int warmFrames = 0;
        while (swWall.Elapsed.TotalSeconds < 2.0 || warmFrames < 25)
        {
            float frameDt = (float)Math.Min(0.15, Math.Max(0.0005, Time.unscaledDeltaTime));
            warmAccum += frameDt;
            int steps = 0;
            while (warmAccum >= FixedSimDt && steps < 2)
            {
                world.Step();
                warmAccum -= FixedSimDt;
                steps++;
            }
            if (warmAccum >= FixedSimDt) warmAccum = 0.0;
            RenderFrame9B((float)(warmAccum / FixedSimDt), frameDt);
            warmFrames++;
            yield return null;
        }
        ExternalOnStart?.Invoke(world);

        // Optional clean screenshots BEFORE measured loop (yield null -> RenderFrame9B -> WaitForEndOfFrame on SAME frame!)
        if (captureShots && mainCam != null)
        {
            yield return null;
            RenderFrame9B(0.5f, 0.016f);
            yield return new WaitForEndOfFrame();
            CaptureScreenPng(Path.Combine(outDir, $"{tag}_overview.png"));

            // Closeup inside active tank vanguard / city edge
            Vector3 blueC = ComputeTeamCentroid(world, Team.Blue);
            Vector3 savedPos = mainCam.transform.position;
            Quaternion savedRot = mainCam.transform.rotation;
            yield return null;
            PositionCamera(mainCam, blueC + new Vector3(8f, 0f, 0f), 44f, 26f, 32f);
            RenderFrame9B(0.5f, 0.016f);
            yield return new WaitForEndOfFrame();
            CaptureScreenPng(Path.Combine(outDir, $"{tag}_closeup.png"));

            if (weather == "night")
            {
                // Frame specifically across the near-real-light vs far-glow-cone boundary
                yield return null;
                PositionCamera(mainCam, blueC + new Vector3(18f, 0f, 0f), 108f, 24f, 68f);
                RenderFrame9B(0.5f, 0.016f);
                yield return new WaitForEndOfFrame();
                CaptureScreenPng(Path.Combine(outDir, $"{tag}_headlight_boundary.png"));
            }

            mainCam.transform.SetPositionAndRotation(savedPos, savedRot);
            Shader.SetGlobalVector("_Stage8ActiveCamPos", savedPos);
        }

        // Measured Window (pure real wall-clock FPS + CPU Sim/Submit split + GPU FrameTiming + Profiler)
        var frameDts = new List<double>(4096);
        var simSamplesMs = new List<double>(512);
        var swFrame = new Stopwatch();
        var swSim = new Stopwatch();
        var swSubmit = new Stopwatch();
        double submitMsAccum = 0.0;
        double simPerFrameMsAccum = 0.0;
        double simStepAccum = 0.0;
        int frames = 0;

        long drawCallsSum = 0, setPassSum = 0, trisSum = 0, vertsSum = 0;
        int profSamples = 0;
        double gpuMsSum = 0.0;
        int gpuSamples = 0;
        FrameTiming[] ftArr = new FrameTiming[4];

        var swTotal = Stopwatch.StartNew();
        swFrame.Start();
        while ((ExternalShouldContinue != null ? ExternalShouldContinue() : (swTotal.Elapsed.TotalSeconds < seconds)) || frames < 20)
        {
            yield return null;
            swFrame.Stop();
            double wallDt = swFrame.Elapsed.TotalSeconds;
            swFrame.Restart();
            if (wallDt > 0.0) frameDts.Add(wallDt);

            simStepAccum += wallDt;
            int simSteps = 0;
            swSim.Restart();
            while (simStepAccum >= FixedSimDt && simSteps < 2)
            {
                var stepSw = Stopwatch.StartNew();
                world.Step();
                stepSw.Stop();
                simSamplesMs.Add(stepSw.Elapsed.TotalMilliseconds);
                simStepAccum -= FixedSimDt;
                simSteps++;
            }
            if (simStepAccum >= FixedSimDt) simStepAccum = 0.0;
            swSim.Stop();
            simPerFrameMsAccum += swSim.Elapsed.TotalMilliseconds;

            swSubmit.Restart();
            RenderFrame9B((float)(simStepAccum / FixedSimDt), (float)wallDt);
            swSubmit.Stop();
            submitMsAccum += swSubmit.Elapsed.TotalMilliseconds;

            if (recDrawCalls.Valid && recDrawCalls.LastValue > 0)
            {
                drawCallsSum += recDrawCalls.LastValue;
                setPassSum += recSetPass.LastValue;
                trisSum += recTriangles.LastValue;
                vertsSum += recVertices.LastValue;
                profSamples++;
            }
            FrameTimingManager.CaptureFrameTimings();
            uint got = FrameTimingManager.GetLatestTimings((uint)ftArr.Length, ftArr);
            for (uint fi = 0; fi < got; fi++)
            {
                if (ftArr[fi].gpuFrameTime > 0.01 && ftArr[fi].gpuFrameTime < 500.0)
                {
                    gpuMsSum += ftArr[fi].gpuFrameTime;
                    gpuSamples++;
                }
            }
            ExternalOnFrame?.Invoke(world, wallDt);
            frames++;
        }
        swTotal.Stop();

        double totalSec = swTotal.Elapsed.TotalSeconds;
        double wallFps = frames / Math.Max(0.001, totalSec);
        frameDts.Sort();
        int top1Start = Math.Max(0, (int)Math.Floor(frameDts.Count * 0.99));
        double slow1Sum = 0.0;
        int slow1Cnt = 0;
        for (int i = top1Start; i < frameDts.Count; i++)
        {
            slow1Sum += frameDts[i];
            slow1Cnt++;
        }
        double low1Fps = (slow1Cnt > 0 && slow1Sum > 0.0) ? (slow1Cnt / slow1Sum) : wallFps;
        double p99FrameMs = frameDts.Count > 0 ? frameDts[Mathf.Clamp((int)(frameDts.Count * 0.99), 0, frameDts.Count - 1)] * 1000.0 : 0.0;
        double avgFrameMs = (totalSec * 1000.0) / Math.Max(1, frames);

        double avgSingleSimMs = 0.0, p99SimMs = 0.0;
        if (simSamplesMs.Count > 0)
        {
            double s = 0.0;
            for (int i = 0; i < simSamplesMs.Count; i++) s += simSamplesMs[i];
            avgSingleSimMs = s / simSamplesMs.Count;
            simSamplesMs.Sort();
            p99SimMs = simSamplesMs[Mathf.Clamp((int)(simSamplesMs.Count * 0.99), 0, simSamplesMs.Count - 1)];
        }
        double avgSimPerFrameMs = simPerFrameMsAccum / Math.Max(1, frames);
        double avgSubmitMs = submitMsAccum / Math.Max(1, frames);
        double avgGpuMs = gpuSamples > 0 ? (gpuMsSum / gpuSamples) : -1.0;
        double avgDrawCalls = profSamples > 0 ? (double)drawCallsSum / profSamples : 0.0;
        double avgSetPass = profSamples > 0 ? (double)setPassSum / profSamples : 0.0;
        double avgTris = profSamples > 0 ? (double)trisSum / profSamples : 0.0;

        string bottleneck = "Balanced";
        if (avgSingleSimMs > 30.0) bottleneck = "SimCore_CPU";
        else if (avgSubmitMs > avgFrameMs * 0.45) bottleneck = "CPU_Submit";
        else if (avgGpuMs > 0.0 && avgGpuMs >= avgFrameMs * 0.65) bottleneck = "GPU_Bound";
        else if (wallFps < (quality == "high" ? 60.0 : 30.0)) bottleneck = avgSubmitMs > 6.0 ? "CPU_Submit_or_Render" : "GPU_Bound";

        string jsonOut = Path.Combine(outDir, $"{tag}.json");
        var jsb = new StringBuilder();
        jsb.Append("{\n");
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"tag\": \"{0}\",\n", EscapeJson(tag));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"scene\": \"{0}\",\n", EscapeJson(sceneMode));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"weather\": \"{0}\",\n", EscapeJson(weather));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"quality\": \"{0}\",\n", EscapeJson(quality));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"render_mode\": \"{0}\",\n", EscapeJson(renderMode));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"lod_mode\": \"{0}\",\n", EscapeJson(lodMode));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"scgi_enabled\": {0},\n", wantScgi ? "true" : "false");
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"supports_raytracing\": {0},\n", SystemInfo.supportsRayTracing ? "true" : "false");
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"gpu\": \"{0}\",\n", EscapeJson(SystemInfo.graphicsDeviceName));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"vram_mb\": {0},\n", SystemInfo.graphicsMemorySize);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"cpu\": \"{0}\",\n", EscapeJson(SystemInfo.processorType));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"tanks\": {0},\n", tankCount);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"forest_trees\": {0},\n", forestTreePositions != null ? forestTreePositions.Count : 0);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"city_buildings\": {0},\n", cityBuildingsCount);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"city_tris\": {0},\n", cityTris);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"city_build_ms\": {0:0.00},\n", cityBuildMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"frames\": {0},\n", frames);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"wall_seconds\": {0:0.000},\n", totalSec);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"wall_fps\": {0:0.00},\n", wallFps);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"low1_fps\": {0:0.00},\n", low1Fps);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"avg_frame_ms\": {0:0.00},\n", avgFrameMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"p99_frame_ms\": {0:0.00},\n", p99FrameMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"avg_sim_step_ms\": {0:0.000},\n", avgSingleSimMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"p99_sim_step_ms\": {0:0.000},\n", p99SimMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"avg_sim_frame_ms\": {0:0.000},\n", avgSimPerFrameMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"avg_submit_ms\": {0:0.000},\n", avgSubmitMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"avg_gpu_ms\": {0:0.000},\n", avgGpuMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"draw_calls\": {0:0.0},\n", avgDrawCalls);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"setpass_calls\": {0:0.0},\n", avgSetPass);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"triangles\": {0:0},\n", avgTris);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"lod0_tanks\": {0},\n", lastLod0Count);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"lod1_tanks\": {0},\n", lastLod1Count);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"lod2_tanks\": {0},\n", lastLod2Count);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"culled_tanks\": {0},\n", lastCulledCount);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"real_light_tanks\": {0},\n", lastRealLightTanks);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"glow_cone_tanks\": {0},\n", lastGlowConeTanks);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"blue_alive_end\": {0},\n", world.CountAlive(Team.Blue));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"red_alive_end\": {0},\n", world.CountAlive(Team.Red));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"bottleneck\": \"{0}\",\n", bottleneck);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"final_hash\": \"{0:X16}\"\n", world.LastStateHash);
        jsb.Append("}\n");
        File.WriteAllText(jsonOut, jsb.ToString(), new UTF8Encoding(false));

        Debug.Log($"[Stage9B] {tag}: FPS={wallFps:0.0} (1%low={low1Fps:0.0}) sim={avgSingleSimMs:0.00}ms submit={avgSubmitMs:0.00}ms dc={avgDrawCalls:0} tris={avgTris:0} bot={bottleneck}");
        if (goContainer != null) Destroy(goContainer);
        if (!ExternalManagedExit) Application.Quit(0);
    }

    // -------------------------------------------------------------------------
    // Helpers: Expanded Grid, Opposing Armies, Forest & City, Instancing, Weather/Quality
    // -------------------------------------------------------------------------
    internal static SimMapGrid CreateBenchExpandedGrid(SimMapGrid rawGrid, bool stampCity, bool stampExtraForest, List<Vector3> forestPositions)
    {
        var exp = Stage9ARtsBootstrap.CreateExpandedPlayableGrid(rawGrid);
        if (stampCity)
        {
            // Minimal deterministic city obstacle approximation for pure headless --bench9b-sim
            uint rng = 104729u;
            for (int b = 0; b < 140; b++)
            {
                rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                float bx = 45f + ((rng & 0xFFFFu) / 65536f) * 125f;
                rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                float bz = -155f + ((rng & 0xFFFFu) / 65536f) * 300f;
                int minX = Mathf.Max(2, exp.WorldToCellX(Fix32.FromMilli((int)((bx - 5f) * 1000f))));
                int maxX = Mathf.Min(exp.Width - 3, exp.WorldToCellX(Fix32.FromMilli((int)((bx + 5f) * 1000f))));
                int minZ = Mathf.Max(2, exp.WorldToCellZ(Fix32.FromMilli((int)((bz - 5f) * 1000f))));
                int maxZ = Mathf.Min(exp.Height - 3, exp.WorldToCellZ(Fix32.FromMilli((int)((bz + 5f) * 1000f))));
                for (int cz = minZ; cz <= maxZ; cz++)
                    for (int cx = minX; cx <= maxX; cx++)
                        exp.StaticFlags[cz * exp.Width + cx] |= (byte)(SimMapGrid.FlagSolidObstacle | SimMapGrid.FlagBuilding);
            }
            exp.BakeStaticClearance(Fix32.FromMilli(3500));
        }

        if (stampExtraForest)
        {
            if (forestPositions != null && forestPositions.Count > 0)
            {
                for (int i = 0; i < forestPositions.Count; i++)
                {
                    Vector3 p = forestPositions[i];
                    int cx = exp.WorldToCellX(Fix32.FromMilli((int)(p.x * 1000f)));
                    int cz = exp.WorldToCellZ(Fix32.FromMilli((int)(p.z * 1000f)));
                    for (int dz = -1; dz <= 1; dz++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = cx + dx, nz = cz + dz;
                            if (exp.InBounds(nx, nz) && !exp.IsBlocked(nx, nz))
                                exp.StaticFlags[nz * exp.Width + nx] |= SimMapGrid.FlagForest;
                        }
                }
            }
            else
            {
                // Headless forest zones covering central/west woods
                for (int cz = 0; cz < exp.Height; cz++)
                {
                    for (int cx = 0; cx < exp.Width; cx++)
                    {
                        if (exp.IsBlocked(cx, cz)) continue;
                        FixVec2 wp = exp.CellCenterWorld(cx, cz);
                        float wx = wp.X.Raw * FixInv;
                        float wz = wp.Z.Raw * FixInv;
                        if (wx > -105f && wx < 32f && wz > -160f && wz < 160f && ((cx + cz * 3) % 5 == 0))
                            exp.StaticFlags[cz * exp.Width + cx] |= SimMapGrid.FlagForest;
                    }
                }
            }
        }
        return exp;
    }

    internal static SimMapGrid CloneGrid(SimMapGrid src)
    {
        var copy = new SimMapGrid(src.Width, src.Height, src.OriginX, src.OriginZ, src.CellSize);
        Buffer.BlockCopy(src.StaticFlags, 0, copy.StaticFlags, 0, src.StaticFlags.Length);
        copy.HasBuildings = src.HasBuildings;
        return copy;
    }

    internal static void SpawnOpposingArmies(SimWorld world, SimMapGrid grid, int totalTanks, bool spreadWide)
    {
        int blueTarget = totalTanks / 2;
        int redTarget = totalTanks - blueTarget;

        void SpawnSide(Team team, int count, float startX, int dirX, Fix32 facing)
        {
            int spawned = 0;
            // Spiral / banded scan across open playable cells on team's side of battlefield
            int cols = Math.Max(8, (int)Math.Ceiling(count / 36.0));
            for (int col = 0; col < 60 && spawned < count; col++)
            {
                float x = startX + col * dirX * 7.8f;
                for (int zRow = -22; zRow <= 22 && spawned < count; zRow++)
                {
                    float z = zRow * 7.8f;
                    int cx = grid.WorldToCellX(Fix32.FromMilli((int)(x * 1000f)));
                    int cz = grid.WorldToCellZ(Fix32.FromMilli((int)(z * 1000f)));
                    if (!grid.InBounds(cx, cz) || grid.IsBlocked(cx, cz, allowWading: true)) continue;
                    FixVec2 pos = new FixVec2(Fix32.FromMilli((int)(x * 1000f)), Fix32.FromMilli((int)(z * 1000f)));
                    world.SpawnTank(team, pos, facing);
                    spawned++;
                }
            }
            // Fallback fill any walkable cells if dense obstacles trimmed flanks
            for (int cz = 2; cz < grid.Height - 2 && spawned < count; cz += 3)
            {
                for (int cx = 2; cx < grid.Width - 2 && spawned < count; cx += 3)
                {
                    int xIdx = team == Team.Blue ? cx : (grid.Width - 1 - cx);
                    if (grid.IsBlocked(xIdx, cz, allowWading: true)) continue;
                    world.SpawnTank(team, grid.CellCenterWorld(xIdx, cz), facing);
                    spawned++;
                }
            }
        }

        SpawnSide(Team.Blue, blueTarget, -125f, -1, Fix32.Zero);
        SpawnSide(Team.Red, redTarget, 165f, +1, Fix32.Pi);
    }

    internal static void IssueSweepBattleOrders(SimWorld world, int totalTanks)
    {
        var blueIds = new List<int>(totalTanks / 2 + 8);
        var redIds = new List<int>(totalTanks / 2 + 8);
        for (int i = 0; i < world.TankCount; i++)
        {
            if (world.Tanks[i].Alive == 0) continue;
            if (world.Tanks[i].Team == Team.Blue) blueIds.Add(i);
            else redIds.Add(i);
        }
        if (blueIds.Count > 0)
        {
            world.EnqueueCommand(new SimCommand
            {
                ExecuteTick = 1,
                Type = CommandType.AttackMove,
                Team = Team.Blue,
                TargetPos = FixVec2.FromInts(85, -10),
                TargetUnitId = -1,
                UnitIds = blueIds.ToArray()
            });
        }
        if (redIds.Count > 0)
        {
            world.EnqueueCommand(new SimCommand
            {
                ExecuteTick = 1,
                Type = CommandType.AttackMove,
                Team = Team.Red,
                TargetPos = FixVec2.FromInts(-45, -10),
                TargetUnitId = -1,
                UnitIds = redIds.ToArray()
            });
        }
    }

    internal sealed class ForestBatch
    {
        public Mesh Mesh;
        public Material[] Materials;
        public Matrix4x4[][] Chunks;
    }

    internal List<ForestBatch> BuildDenseForest(bool wantForest, bool wantCity, out List<Vector3> outPositions)
    {
        outPositions = new List<Vector3>(1600);
        var batches = new List<ForestBatch>();

        // Find all existing 8A-1F Tree_* objects in scene
        var allTransforms = FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        var archetypes = new List<(Mesh mesh, Material[] mats)>();
        var seenMeshes = new HashSet<Mesh>();
        var existingTreeRoots = new List<GameObject>();

        for (int i = 0; i < allTransforms.Length; i++)
        {
            GameObject go = allTransforms[i].gameObject;
            if (go.name.StartsWith("Tree_", StringComparison.Ordinal))
            {
                existingTreeRoots.Add(go);
                if (!wantForest) go.SetActive(false);
                var mf = go.GetComponent<MeshFilter>();
                var mr = go.GetComponent<MeshRenderer>();
                if (mf != null && mf.sharedMesh != null && mr != null && mr.sharedMaterials != null)
                {
                    if (seenMeshes.Add(mf.sharedMesh))
                    {
                        var mats = (Material[])mr.sharedMaterials.Clone();
                        for (int m = 0; m < mats.Length; m++)
                            if (mats[m] != null) mats[m].enableInstancing = true;
                        archetypes.Add((mf.sharedMesh, mats));
                    }
                }
            }
        }

        if (!wantForest || archetypes.Count == 0)
            return batches;

        int targetTrees = wantCity ? 1200 : 1800;
        var listsPerArch = new List<Matrix4x4>[archetypes.Count];
        for (int a = 0; a < archetypes.Count; a++) listsPerArch[a] = new List<Matrix4x4>(400);

        uint rng = 0x51A9F0E5u;
        int attempts = 0;
        while (outPositions.Count < targetTrees && attempts < targetTrees * 8)
        {
            attempts++;
            rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
            float rx = -118f + ((rng & 0xFFFFu) / 65536f) * (wantCity ? 165f : 310f);
            rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
            float rz = -175f + ((rng & 0xFFFFu) / 65536f) * 350f;

            // Skip lake water basin center
            float ldx = rx + 11f, ldz = rz + 6.7f;
            if (ldx * ldx + ldz * ldz < 44f * 44f) continue;

            Stage9ARtsBootstrap.SampleGroundSurface(rx, rz, out float gy, out _, out bool isRoad);
            if (isRoad || gy > 6.5f || gy < -1.1f) continue;

            int arch = (int)(rng % (uint)archetypes.Count);
            float yaw = ((rng >> 8) & 0xFFu) * (360f / 256f);
            float scale = 0.82f + ((rng >> 16) & 0xFFu) * (0.46f / 255f);
            listsPerArch[arch].Add(Matrix4x4.TRS(new Vector3(rx, gy - 0.12f, rz), Quaternion.Euler(0f, yaw, 0f), Vector3.one * scale));
            outPositions.Add(new Vector3(rx, gy, rz));
        }

        for (int a = 0; a < archetypes.Count; a++)
        {
            var src = listsPerArch[a];
            if (src.Count == 0) continue;
            const int maxPerCall = 1023;
            int nChunks = (src.Count + maxPerCall - 1) / maxPerCall;
            var chunks = new Matrix4x4[nChunks][];
            int off = 0;
            for (int c = 0; c < nChunks; c++)
            {
                int cnt = Math.Min(maxPerCall, src.Count - off);
                chunks[c] = new Matrix4x4[cnt];
                src.CopyTo(off, chunks[c], 0, cnt);
                off += cnt;
            }
            batches.Add(new ForestBatch { Mesh = archetypes[a].mesh, Materials = archetypes[a].mats, Chunks = chunks });
        }
        return batches;
    }

    internal void ConfigureQualityAndWeather(Stage8Controller s8, string quality, string state, bool wantScgi)
    {
        if (s8 == null) return;
        bool isHigh = quality == "high";
        s8.optSurfaceCacheGI = wantScgi;
        s8.optMicroOptics = isHigh;
        s8.optSeamBevel = isHigh;
        s8.optHeavyAtmos = isHigh;
        s8.SetQualityIndex(isHigh ? 2 : 0);
        s8.SetState(state);

        // Enforce strict 1080p Low/High shadows, MSAA, SSAO, and SCGI overrides without saving .asset files
        var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        if (urp != null)
        {
            urp.renderScale = 1.0f;
            urp.msaaSampleCount = isHigh ? 4 : 1;
            urp.shadowDistance = isHigh ? 360f : 120f;
            ToggleUrpRendererFeatures(urp, allowSsao: isHigh, allowScgi: wantScgi, allowVolFog: true);
        }

        if (s8.planarReflCam != null)
        {
            s8.planarReflCam.enabled = isHigh;
        }
    }

    static void ToggleUrpRendererFeatures(UniversalRenderPipelineAsset urp, bool allowSsao, bool allowScgi, bool allowVolFog)
    {
        try
        {
            var field = typeof(UniversalRenderPipelineAsset).GetField("m_RendererDataList", BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) return;
            var dataList = field.GetValue(urp) as ScriptableRendererData[];
            if (dataList == null) return;
            for (int i = 0; i < dataList.Length; i++)
            {
                var rd = dataList[i];
                if (rd == null || rd.rendererFeatures == null) continue;
                for (int f = 0; f < rd.rendererFeatures.Count; f++)
                {
                    var rf = rd.rendererFeatures[f];
                    if (rf == null) continue;
                    string n = rf.GetType().Name;
                    if (n.IndexOf("AmbientOcclusion", StringComparison.OrdinalIgnoreCase) >= 0)
                        rf.SetActive(allowSsao);
                    else if (n.IndexOf("SurfaceCacheGI", StringComparison.OrdinalIgnoreCase) >= 0)
                        rf.SetActive(allowScgi);
                    else if (n.IndexOf("VolumetricFog", StringComparison.OrdinalIgnoreCase) >= 0)
                        rf.SetActive(allowVolFog);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[Stage9B] URP feature toggle fallback: {ex.Message}");
        }
    }

    internal void BuildInstancedResources(
        out Material[] lod0Mats, out Material[] lod1Mats, out Material lod2Mat, out Mesh lod2Mesh,
        out Mesh coneMesh, out Mesh flareMesh, out Material coneMat,
        out Material tracerBlueMat, out Material tracerRedMat, out Mesh tracerCubeMesh)
    {
        Material tankTpl = Resources.Load<Material>("Stage9B_TankInstanced_Template");
        Shader instSh = tankTpl != null ? tankTpl.shader : (Resources.Load<Shader>("Stage9B_TankInstanced") ?? Shader.Find("Stage9B/TankInstanced"));
        if (instSh == null) throw new Exception("[Stage9B] Missing shader Stage9B/TankInstanced");

        // Role indices: 0=Armor, 1=Tracks, 2=DarkMetal, 3=Headlight, 4=Optics, 5=BoreBlack
        Material MakeInstMat(string name, Material template, float paintMode, float isHeadlight, float isTracks, float metal, float rough, Color baseCol, float emStrength)
        {
            var m = tankTpl != null ? new Material(tankTpl) : new Material(instSh);
            m.name = name;
            m.enableInstancing = true;
            if (template != null && template.HasProperty("_SandPatinaTex"))
                m.SetTexture("_SandPatinaTex", template.GetTexture("_SandPatinaTex"));
            m.SetColor("_BaseColor", baseCol);
            m.SetFloat("_Metallic", metal);
            m.SetFloat("_Roughness", rough);
            m.SetFloat("_PaintMode", paintMode);
            m.SetFloat("_IsHeadlight", isHeadlight);
            m.SetFloat("_IsTracks", isTracks);
            m.SetFloat("_EmissiveStrength", emStrength);
            m.SetFloat("_TeamColorAlpha", 0.75f);
            m.SetFloat("_IgnoreVertexColor", 1f);
            return m;
        }

        lod0Mats = new Material[6];
        lod0Mats[0] = MakeInstMat("Inst_Armor", bootstrap.blueArmorMaterial, 1f, 0f, 0f, 0.08f, 0.60f, new Color(0.55f, 0.48f, 0.36f), 1.1f);
        lod0Mats[1] = MakeInstMat("Inst_Tracks", bootstrap.tracksMaterial, 0f, 0f, 1f, 0.15f, 0.78f, new Color(0.14f, 0.13f, 0.12f), 0f);
        lod0Mats[2] = MakeInstMat("Inst_DarkMetal", bootstrap.darkMetalMaterial, 0f, 0f, 0f, 0.55f, 0.46f, new Color(0.12f, 0.13f, 0.14f), 0f);
        lod0Mats[3] = MakeInstMat("Inst_Headlight", bootstrap.headlightMaterial, 0f, 1f, 0f, 0.10f, 0.12f, new Color(0.95f, 0.92f, 0.82f), 4.5f);
        lod0Mats[4] = MakeInstMat("Inst_Optics", bootstrap.opticsMaterial, 0f, 0f, 0f, 0.18f, 0.10f, new Color(0.08f, 0.22f, 0.20f), 0f);
        lod0Mats[5] = MakeInstMat("Inst_BoreBlack", bootstrap.boreBlackMaterial, 0f, 0f, 0f, 0.0f, 0.95f, new Color(0.02f, 0.02f, 0.02f), 0f);
        lod1Mats = lod0Mats;

        lod2Mat = MakeInstMat("Inst_LOD2Proxy", bootstrap.blueArmorMaterial, 1f, 0f, 0f, 0.12f, 0.68f, new Color(0.45f, 0.40f, 0.32f), 0f);
        lod2Mesh = BuildLod2ProxyMesh();

        Material beamTpl = Resources.Load<Material>("Stage9B_HeadlightBeam_Template");
        Shader beamSh = beamTpl != null ? beamTpl.shader : (Resources.Load<Shader>("Stage9B_HeadlightBeam") ?? Shader.Find("Stage9B/HeadlightBeam"));
        coneMat = beamTpl != null ? new Material(beamTpl) { enableInstancing = true } : (beamSh != null ? new Material(beamSh) { enableInstancing = true } : null);
        coneMesh = BuildHeadlightConeMesh();
        flareMesh = BuildHeadlightFlareMesh();

        Material tracerTpl = Resources.Load<Material>("Stage9B_Tracer_Template");
        Shader unlitSh = tracerTpl != null ? tracerTpl.shader : (Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default"));
        tracerBlueMat = tracerTpl != null ? new Material(tracerTpl) : new Material(unlitSh);
        tracerBlueMat.color = new Color(0.45f, 1.15f, 1.45f, 1f);
        tracerBlueMat.enableInstancing = true;
        if (tracerBlueMat.HasProperty("_BaseColor")) tracerBlueMat.SetColor("_BaseColor", new Color(0.45f, 1.15f, 1.45f, 1f));
        tracerRedMat = tracerTpl != null ? new Material(tracerTpl) : new Material(unlitSh);
        tracerRedMat.color = new Color(1.45f, 0.55f, 0.18f, 1f);
        tracerRedMat.enableInstancing = true;
        if (tracerRedMat.HasProperty("_BaseColor")) tracerRedMat.SetColor("_BaseColor", new Color(1.45f, 0.55f, 0.18f, 1f));

        var tmpCube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        tracerCubeMesh = tmpCube.GetComponent<MeshFilter>().sharedMesh;
        DestroyImmediate(tmpCube);
    }

    internal static void SubmitTankPart(Mesh mesh, Material[] roleMats, string[] roles, Matrix4x4[] matrices, int count, MaterialPropertyBlock mpb, ShadowCastingMode shadowMode)
    {
        if (mesh == null || count <= 0) return;
        int smCount = mesh.subMeshCount;
        for (int sm = 0; sm < smCount; sm++)
        {
            string role = (roles != null && sm < roles.Length) ? roles[sm] : "DarkMetal";
            int idx = 2;
            if (role == "Armor") idx = 0;
            else if (role == "Tracks") idx = 1;
            else if (role == "Headlight") idx = 3;
            else if (role == "Optics") idx = 4;
            else if (role == "BoreBlack") idx = 5;

            var rp = new RenderParams(roleMats[idx])
            {
                shadowCastingMode = shadowMode,
                receiveShadows = true,
                matProps = mpb
            };
            Graphics.RenderMeshInstanced(rp, mesh, sm, matrices, count);
        }
    }

    void BuildGameObjectTanks(SimWorld world, out GameObject container, out GameObject[] roots, out Transform[] hullPivots, out Transform[] turrets, out MeshRenderer[][] armorRenderers)
    {
        container = new GameObject("Stage9B_GameObjectTanks");
        int n = world.TankCount;
        roots = new GameObject[n];
        hullPivots = new Transform[n];
        turrets = new Transform[n];
        armorRenderers = new MeshRenderer[n][];

        Material[] BuildPartMats(string[] roles, Material armorMat)
        {
            if (roles == null || roles.Length == 0) return new[] { armorMat };
            var res = new Material[roles.Length];
            for (int i = 0; i < roles.Length; i++)
            {
                string r = roles[i];
                if (r == "Armor") res[i] = armorMat;
                else if (r == "Tracks") res[i] = bootstrap.tracksMaterial;
                else if (r == "Headlight") res[i] = bootstrap.headlightMaterial;
                else if (r == "Optics") res[i] = bootstrap.opticsMaterial;
                else if (r == "BoreBlack") res[i] = bootstrap.boreBlackMaterial;
                else res[i] = bootstrap.darkMetalMaterial;
            }
            return res;
        }

        GameObject MakePart(string name, Transform parent, Mesh mesh, Material[] mats, Vector3 pos, Quaternion rot)
        {
            var g = new GameObject(name);
            g.transform.SetParent(parent, false);
            g.transform.localPosition = pos;
            g.transform.localRotation = rot;
            g.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = g.AddComponent<MeshRenderer>();
            mr.sharedMaterials = mats;
            return g;
        }

        for (int i = 0; i < n; i++)
        {
            var root = new GameObject($"T9B_{i}");
            root.transform.SetParent(container.transform, false);
            var hp = new GameObject("Hull").transform;
            hp.SetParent(root.transform, false);
            Material armorMat = world.Tanks[i].Team == Team.Blue ? bootstrap.blueArmorMaterial : bootstrap.redArmorMaterial;
            MakePart("HullMesh", hp, bootstrap.hullMesh, BuildPartMats(bootstrap.hullSubmeshRoles, armorMat), Vector3.zero, Quaternion.identity);
            MakePart("Tracks", hp, bootstrap.tracksMesh, BuildPartMats(bootstrap.tracksSubmeshRoles, bootstrap.tracksMaterial), Vector3.zero, Quaternion.identity);
            var tp = new GameObject("Turret").transform;
            tp.SetParent(hp, false);
            tp.localPosition = bootstrap.turretLocalPos;
            MakePart("TurretMesh", tp, bootstrap.turretMesh, BuildPartMats(bootstrap.turretSubmeshRoles, armorMat), Vector3.zero, Quaternion.identity);
            MakePart("BarrelMesh", tp, bootstrap.barrelMesh, BuildPartMats(bootstrap.barrelSubmeshRoles, armorMat), bootstrap.barrelLocalPos, Quaternion.Euler(1.5f, 0f, 0f));

            roots[i] = root;
            hullPivots[i] = hp;
            turrets[i] = tp;
        }
    }

    internal Light[] BuildHeadlightPool(int count)
    {
        var arr = new Light[count];
        var holder = new GameObject("Stage9B_HeadlightPool");
        holder.transform.SetParent(transform, false);
        for (int i = 0; i < count; i++)
        {
            var go = new GameObject($"HL_{i}");
            go.transform.SetParent(holder.transform, false);
            var sp = go.AddComponent<Light>();
            sp.type = LightType.Spot;
            sp.color = new Color(1.0f, 0.94f, 0.78f);
            sp.range = 48f;
            sp.spotAngle = 26f;
            sp.innerSpotAngle = 12f;
            sp.shadows = LightShadows.None;
            sp.intensity = 140f;
            sp.enabled = false;
            arr[i] = sp;
        }
        return arr;
    }

    internal static Mesh BuildLod2ProxyMesh()
    {
        // 20-tri low-poly Object 279 hull + turret proxy (faces -Z)
        var verts = new List<Vector3>(64);
        var norms = new List<Vector3>(64);
        var cols = new List<Color>(64);
        var tris = new List<int>(96);

        void AddBox(Vector3 c, Vector3 half, Color col)
        {
            Vector3[] p =
            {
                c + new Vector3(-half.x, -half.y, -half.z), c + new Vector3( half.x, -half.y, -half.z),
                c + new Vector3( half.x,  half.y, -half.z), c + new Vector3(-half.x,  half.y, -half.z),
                c + new Vector3(-half.x, -half.y,  half.z), c + new Vector3( half.x, -half.y,  half.z),
                c + new Vector3( half.x,  half.y,  half.z), c + new Vector3(-half.x,  half.y,  half.z),
            };
            int[,] faces =
            {
                {0,3,2,1}, {5,6,7,4}, {4,7,3,0}, {1,2,6,5}, {3,7,6,2}
            };
            for (int f = 0; f < 5; f++)
            {
                Vector3 a = p[faces[f, 0]], b = p[faces[f, 1]], cc = p[faces[f, 2]], d = p[faces[f, 3]];
                Vector3 n = Vector3.Cross(b - a, cc - a).normalized;
                int baseIdx = verts.Count;
                verts.Add(a); verts.Add(b); verts.Add(cc); verts.Add(d);
                norms.Add(n); norms.Add(n); norms.Add(n); norms.Add(n);
                cols.Add(col); cols.Add(col); cols.Add(col); cols.Add(col);
                tris.Add(baseIdx); tris.Add(baseIdx + 1); tris.Add(baseIdx + 2);
                tris.Add(baseIdx); tris.Add(baseIdx + 2); tris.Add(baseIdx + 3);
            }
        }

        // Green G >= 0.7 on turret/hull upper deck to preserve team-color Scheme B accent even on LOD2
        AddBox(new Vector3(0f, 0.72f, 0f), new Vector3(1.85f, 0.70f, 3.10f), new Color(0.4f, 0.0f, 0f, 1f));
        AddBox(new Vector3(0f, 1.72f, -0.2f), new Vector3(1.15f, 0.46f, 1.35f), new Color(0.4f, 1.0f, 0f, 1f));

        var m = new Mesh { name = "Obj279_LOD2_Proxy" };
        m.SetVertices(verts);
        m.SetNormals(norms);
        m.SetColors(cols);
        m.SetTriangles(tris, 0);
        m.RecalculateBounds();
        return m;
    }

    internal static Mesh BuildHeadlightConeMesh()
    {
        // Forward wedge fan (-Z) hovering cleanly above terrain slope
        var m = new Mesh { name = "HeadlightGroundCone" };
        m.vertices = new[]
        {
            new Vector3(-1.1f, 0.55f, 0f),
            new Vector3( 1.1f, 0.55f, 0f),
            new Vector3( 6.8f, 0.45f, -34f),
            new Vector3(-6.8f, 0.45f, -34f)
        };
        m.uv = new[] { new Vector2(-0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(1f, 1f), new Vector2(-1f, 1f) };
        m.colors = new[]
        {
            new Color(1, 1, 1, 0.52f), new Color(1, 1, 1, 0.52f),
            new Color(1, 1, 1, 0.02f), new Color(1, 1, 1, 0.02f)
        };
        m.triangles = new[] { 0, 1, 2, 0, 2, 3 };
        m.RecalculateBounds();
        return m;
    }

    internal static Mesh BuildHeadlightFlareMesh()
    {
        // Crossed billboard quad glint at headlight bezel
        var m = new Mesh { name = "HeadlightFlareGlint" };
        const float r = 0.48f;
        m.vertices = new[]
        {
            new Vector3(-r, -r, 0), new Vector3(r, -r, 0), new Vector3(r, r, 0), new Vector3(-r, r, 0),
            new Vector3(-r, 0, -r), new Vector3(r, 0, -r), new Vector3(r, 0, r), new Vector3(-r, 0, r)
        };
        m.uv = new[]
        {
            new Vector2(-1, 0), new Vector2(1, 0), new Vector2(1, 0.25f), new Vector2(-1, 0.25f),
            new Vector2(-1, 0), new Vector2(1, 0), new Vector2(1, 0.25f), new Vector2(-1, 0.25f)
        };
        var c = new Color(1, 1, 1, 0.9f);
        m.colors = new[] { c, c, c, c, c, c, c, c };
        m.triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 };
        m.RecalculateBounds();
        return m;
    }

    internal static bool IsSphereInFrustum(Plane[] planes, Vector3 center, float radius)
    {
        for (int i = 0; i < 6; i++)
            if (planes[i].GetDistanceToPoint(center) < -radius)
                return false;
        return true;
    }

    internal static void PositionCamera(Camera cam, Vector3 target, float dist, float pitchDeg, float yawDeg)
    {
        Quaternion rot = Quaternion.Euler(pitchDeg, yawDeg, 0f);
        Vector3 pos = target - rot * Vector3.forward * dist;
        float minY = Stage9ARtsBootstrap.SampleTerrainY(pos.x, pos.z) + 5f;
        if (pos.y < minY) pos.y = minY;
        cam.transform.SetPositionAndRotation(pos, rot);
        cam.fieldOfView = 45f;
        Shader.SetGlobalVector("_Stage8ActiveCamPos", pos);
    }

    internal static Vector3 ComputeTeamCentroid(SimWorld world, Team team)
    {
        Vector3 sum = Vector3.zero;
        int cnt = 0;
        for (int i = 0; i < world.TankCount; i++)
        {
            if (world.Tanks[i].Alive == 0 || world.Tanks[i].Team != team) continue;
            sum += new Vector3(world.Tanks[i].Pos.X.Raw * FixInv, 0f, world.Tanks[i].Pos.Z.Raw * FixInv);
            cnt++;
        }
        return cnt > 0 ? sum / cnt : Vector3.zero;
    }

    internal static void CaptureScreenPng(string path)
    {
        var tex = ScreenCapture.CaptureScreenshotAsTexture();
        if (tex == null) return;
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Destroy(tex);
    }

    internal static List<int> ParseIntList(string csv)
    {
        var list = new List<int>();
        foreach (string part in csv.Split(','))
            if (int.TryParse(part.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v > 0)
                list.Add(v);
        return list;
    }

    internal static uint HashU(uint x)
    {
        x ^= x >> 16; x *= 0x7feb352du;
        x ^= x >> 15; x *= 0x846ca68bu;
        x ^= x >> 16;
        return x;
    }

    internal static string EscapeJson(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
    }
}
