using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Dwd.SimCore;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

/// <summary>
/// Automated Stage 9C infantry scale, animation method comparison, and combined-arms benchmark harness.
/// Supports:
///   --bench9c-sim : Headless pure Dwd.SimCore CPU rule-cap sweep (--mode infantry|tank|mixed).
///   --bench9c     : 1080p visual benchmark (--anim-mode skinned|baked_mesh|vat|hybrid, --sim-freeze, --infantry N, --tanks M).
/// </summary>
public class Stage9CBenchmark : MonoBehaviour
{
    public Stage9ARtsBootstrap bootstrap;

    const float FixInv = Stage9ARtsBootstrap.FixInv;
    const float FixedSimDt = 0.05f;
    const int BatchMax = 1023;
    const int MpbPoolSize = 16;

    public void StartFromArgs(string[] args)
    {
        if (!bootstrap) bootstrap = FindFirstObjectByType<Stage9ARtsBootstrap>();
        if (Stage9BBenchmark.HasArg(args, "--bench9c-sim"))
        {
            RunSimOnlySweep(args);
            return;
        }
        StartCoroutine(RunVisualBenchCoroutine(args));
    }

    // -------------------------------------------------------------------------
    // Mode 1: Pure SimCore Headless CPU Rule-Cap Sweep (--bench9c-sim)
    // -------------------------------------------------------------------------
    void RunSimOnlySweep(string[] args)
    {
        try
        {
            string mode = Stage9BBenchmark.GetArg(args, "--mode", "infantry").ToLowerInvariant(); // infantry | tank | mixed
            string countsCsv = Stage9BBenchmark.GetArg(args, "--units",
                Stage9BBenchmark.GetArg(args, "--tanks", mode == "tank" ? "500,1000,2000" : "500,1000,2000,3000,5000"));
            int ticks = Math.Max(20, int.TryParse(Stage9BBenchmark.GetArg(args, "--ticks", "200"), out int tk) ? tk : 200);
            int warmupTicks = Math.Max(5, int.TryParse(Stage9BBenchmark.GetArg(args, "--warmup", "30"), out int wt) ? wt : 30);
            double stopMs = double.TryParse(Stage9BBenchmark.GetArg(args, "--stop-ms", "65"), NumberStyles.Float, CultureInfo.InvariantCulture, out double sm) ? sm : 65.0;
            int squadSize = int.TryParse(Stage9BBenchmark.GetArg(args, "--squad-size", "0"), out int ss) ? Math.Max(0, ss) : 0;
            bool singleThread = Stage9BBenchmark.HasArg(args, "--single-thread");
            string outJson = Stage9BBenchmark.GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, $"bench9c_sim_{mode}.json"));

            string gridPath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "stage8f_map_grid.bytes");
            var baseRaw = SimMapGrid.LoadFromBytes(File.ReadAllBytes(gridPath));
            var baseGrid = Stage9BBenchmark.CreateBenchExpandedGrid(baseRaw, stampCity: true, stampExtraForest: true, forestPositions: null);

            var counts = Stage9BBenchmark.ParseIntList(countsCsv);
            var rows = new List<string>(counts.Count);
            int max20HzAvg = 0;
            int max20HzP99 = 0;

            foreach (int n in counts)
            {
                var grid = Stage9BBenchmark.CloneGrid(baseGrid);
                var cfg = SimConfig.CreateDefault();
                cfg.AllowTankWading = true;
                cfg.EnableParallel = !singleThread;
                var world = new SimWorld(grid, cfg, 0x9C9C0001u ^ (uint)n, maxTanks: n + 16, maxProjectiles: Math.Max(2048, n));

                int tanksN, infN;
                if (mode == "tank")
                {
                    tanksN = n;
                    infN = 0;
                }
                else if (mode == "mixed")
                {
                    tanksN = Math.Max(2, (n / 5) & ~1); // 20% Tanks + 80% Infantry (1:4)
                    infN = n - tanksN;
                }
                else
                {
                    tanksN = 0;
                    infN = n;
                }

                SpawnBench9CArmies(world, grid, tanksN, infN);
                if (world.TankCount < Math.Max(2, n / 2))
                    throw new Exception($"[Stage9C-Sim/{mode}] Spawned only {world.TankCount}/{n} units!");
                if (squadSize > 1 && infN > 0)
                    world.FormInfantrySquads(squadSize);
                IssueBench9CBattleOrders(world, world.TankCount);

                for (int w = 0; w < warmupTicks; w++)
                    world.Step();

                var times = new double[ticks];
                int firedCount = 0;
                var eventsScratch = new List<SimEvent>(256);
                var sw = new Stopwatch();
                for (int t = 0; t < ticks; t++)
                {
                    sw.Restart();
                    world.Step();
                    sw.Stop();
                    times[t] = sw.Elapsed.TotalMilliseconds;
                    world.DrainEvents(eventsScratch);
                    for (int e = 0; e < eventsScratch.Count; e++)
                        if (eventsScratch[e].Type == SimEventType.Fired)
                            firedCount++;
                }

                double sum = 0.0, maxSingle = 0.0;
                for (int t = 0; t < ticks; t++)
                {
                    sum += times[t];
                    if (times[t] > maxSingle) maxSingle = times[t];
                }
                Array.Sort(times);
                double avgMs = sum / ticks;
                double p95Ms = times[Mathf.Clamp((int)(ticks * 0.95), 0, ticks - 1)];
                double p99Ms = times[Mathf.Clamp((int)(ticks * 0.99), 0, ticks - 1)];
                double effHz = avgMs > 1e-6 ? 1000.0 / avgMs : 99999.0;
                bool okAvg = avgMs <= 50.0;
                bool okP99 = p99Ms <= 50.0;
                if (okAvg && n > max20HzAvg) max20HzAvg = n;
                if (okP99 && n > max20HzP99) max20HzP99 = n;

                int blueAlive = world.CountAlive(Team.Blue);
                int redAlive = world.CountAlive(Team.Red);
                int wrecks = world.TankCount - (blueAlive + redAlive);

                rows.Add(string.Format(CultureInfo.InvariantCulture,
                    "{{\"units\":{0},\"tanks\":{1},\"infantry\":{2},\"ticks\":{3},\"avg_sim_ms\":{4:0.000},\"p95_sim_ms\":{5:0.000},\"p99_sim_ms\":{6:0.000},\"max_sim_ms\":{7:0.000},\"effective_hz\":{8:0.0},\"within_20hz_avg\":{9},\"within_20hz_p99\":{10},\"fired\":{11},\"blue_alive\":{12},\"red_alive\":{13},\"wrecks\":{14},\"final_hash\":\"{15:X16}\",\"squads\":{16},\"parallel\":{17}}}",
                    n, tanksN, infN, ticks, avgMs, p95Ms, p99Ms, maxSingle, effHz,
                    okAvg ? "true" : "false", okP99 ? "true" : "false",
                    firedCount, blueAlive, redAlive, wrecks, world.LastStateHash, world.SquadCount, !singleThread ? "true" : "false"));

                Debug.Log($"[Stage9C-Sim/{mode}] units={n} (T={tanksN},I={infN},sq={world.SquadCount},mt={!singleThread}) avg={avgMs:0.000}ms p99={p99Ms:0.000}ms hz={effHz:0.0} fired={firedCount} hash={world.LastStateHash:X16}");

                if (avgMs > stopMs)
                {
                    Debug.Log($"[Stage9C-Sim/{mode}] Early stop at units={n} (avg={avgMs:0.000}ms > {stopMs:0.0}ms)");
                    break;
                }
            }

            string dir = Path.GetDirectoryName(outJson);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"mode\": \"{0}\",\n", Stage9BBenchmark.EscapeJson(mode));
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"cpu\": \"{0}\",\n", Stage9BBenchmark.EscapeJson(SystemInfo.processorType));
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"cpu_cores\": {0},\n", SystemInfo.processorCount);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"ram_mb\": {0},\n", SystemInfo.systemMemorySize);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"max_20hz_avg_units\": {0},\n", max20HzAvg);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"max_20hz_p99_units\": {0},\n", max20HzP99);
            sb.Append("  \"runs\": [\n    ").Append(string.Join(",\n    ", rows)).Append("\n  ]\n}\n");
            File.WriteAllText(outJson, sb.ToString(), new UTF8Encoding(false));
            Application.Quit(0);
        }
        catch (Exception ex)
        {
            Debug.LogError($"[Stage9C-Sim] FAIL: {ex}");
            Application.Quit(1);
        }
    }

    // -------------------------------------------------------------------------
    // Mode 2: 1080p Visual + Animation Method Comparison (--bench9c)
    // -------------------------------------------------------------------------
    struct CachedSoldierPose
    {
        public float X, Y, Z;
        public float YawDeg;
        public int ClipIdx; // 0=Idle, 1=Run, 2=Fire, 3=Death
        public float LoopTime;
        public float FireTime;
        public float DeathTime;
        public bool WasAlive;
        public float DistSq;
        public sbyte Zone; // -1=culled, 0=skinned, 1=vat, 2=baked_mesh, 3=lod2_proxy
    }

    struct CachedTankPose9C
    {
        public float X, Y, Z;
        public float HullYawDeg;
        public Quaternion GroundTilt;
        public float TurretYawDeg;
        public float BurnAmount;
        public float TrackScroll;
        public bool Alive;
        public int Lod;
        public float DistSq;
    }

    IEnumerator RunVisualBenchCoroutine(string[] args)
    {
        string outDir = Stage9BBenchmark.GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, "bench9c_out"));
        string tag = Stage9BBenchmark.GetArg(args, "--tag", "run9c");
        string sceneMode = Stage9BBenchmark.GetArg(args, "--scene", "both").ToLowerInvariant();
        string weather = Stage9BBenchmark.GetArg(args, "--weather", "noon").ToLowerInvariant();
        string quality = Stage9BBenchmark.GetArg(args, "--quality", "high").ToLowerInvariant();
        string animMode = Stage9BBenchmark.GetArg(args, "--anim-mode", "vat").ToLowerInvariant(); // skinned | baked_mesh | vat | hybrid
        string scgiArg = Stage9BBenchmark.GetArg(args, "--scgi", "auto").ToLowerInvariant();
        int infCount = Math.Max(0, int.TryParse(Stage9BBenchmark.GetArg(args, "--infantry", "500"), out int ic) ? ic : 500);
        int tankCount = Math.Max(0, int.TryParse(Stage9BBenchmark.GetArg(args, "--tanks", "0"), out int tc) ? tc : 0);
        if (infCount == 0 && tankCount == 0) infCount = 500;
        float seconds = float.TryParse(Stage9BBenchmark.GetArg(args, "--seconds", "8"), NumberStyles.Float, CultureInfo.InvariantCulture, out float sec) ? Mathf.Max(2f, sec) : 8f;
        int realLightsDefault = quality == "low" ? 6 : 24;
        int realLightsCount = int.TryParse(Stage9BBenchmark.GetArg(args, "--real-lights", realLightsDefault.ToString()), out int rlc) ? Math.Max(0, rlc) : realLightsDefault;
        bool simFreeze = Stage9BBenchmark.HasArg(args, "--sim-freeze");
        bool captureShots = Stage9BBenchmark.HasArg(args, "--capture-shots");
        int squadSize = int.TryParse(Stage9BBenchmark.GetArg(args, "--squad-size", "0"), out int ss) ? Math.Max(0, ss) : 0;
        bool singleThread = Stage9BBenchmark.HasArg(args, "--single-thread");
        bool wantCity = sceneMode == "city" || sceneMode == "both";
        bool wantForest = sceneMode == "forest" || sceneMode == "both";
        bool wantScgi = scgiArg == "on" || (scgiArg == "auto" && quality == "high");

        Directory.CreateDirectory(outDir);
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        Application.runInBackground = true;
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return null;
        yield return null;

        var existingUnits = GameObject.Find("Stage9A_Units");
        if (existingUnits != null) Destroy(existingUnits);
        var s8 = bootstrap != null ? bootstrap.stage8Controller : FindFirstObjectByType<Stage8Controller>();
        if (s8 == null) s8 = FindFirstObjectByType<Stage8Controller>();

        var b9bHelper = gameObject.GetComponent<Stage9BBenchmark>() ?? gameObject.AddComponent<Stage9BBenchmark>();
        b9bHelper.bootstrap = bootstrap;

        var forestBatches = b9bHelper.BuildDenseForest(wantForest, wantCity, out List<Vector3> forestTreePositions);
        string controllerState = weather == "night" ? "aurora" : (weather == "rain" ? "rain" : "noon");
        b9bHelper.ConfigureQualityAndWeather(s8, quality, controllerState, wantScgi);

        string gridPath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "stage8f_map_grid.bytes");
        var baseRaw = SimMapGrid.LoadFromBytes(File.ReadAllBytes(gridPath));
        var grid = Stage9BBenchmark.CreateBenchExpandedGrid(baseRaw, stampCity: false, stampExtraForest: wantForest, forestPositions: forestTreePositions);
        byte[] cleanCells = (byte[])grid.StaticFlags.Clone();

        var cityDistrict = new Stage9FCityDistrict();
        double cityBuildMs = 0.0;
        int cityBuildingsCount = 0;
        int cityTris = 0;
        if (wantCity)
        {
            var excludeRects = new List<Rect>
            {
                Rect.MinMaxRect(-210f, -195f, -35f, 195f),
                Rect.MinMaxRect(175f, -195f, 320f, 195f)
            };
            var swCity = Stopwatch.StartNew();
            cityDistrict.BuildDistrict(104729u, 140, Stage9ARtsBootstrap.SampleBaseTerrainY, grid, cleanCells, null, excludeRects, null);
            swCity.Stop();
            cityBuildMs = swCity.Elapsed.TotalMilliseconds;
            cityBuildingsCount = cityDistrict.BuildingCount;
            cityTris = cityDistrict.TotalTriangles;
        }

        int totalUnits = tankCount + infCount;
        var cfg = SimConfig.CreateDefault();
        cfg.AllowTankWading = true;
        cfg.EnableParallel = !singleThread;
        var world = new SimWorld(grid, cfg, 0x9C000001u ^ (uint)totalUnits, maxTanks: totalUnits + 16, maxProjectiles: Math.Max(2048, totalUnits));
        SpawnBench9CArmies(world, grid, tankCount, infCount);
        if (squadSize > 1 && infCount > 0)
            world.FormInfantrySquads(squadSize);
        IssueBench9CBattleOrders(world, world.TankCount);

        var camCtrl = bootstrap != null ? bootstrap.cameraController : FindFirstObjectByType<Stage9ACameraController>();
        Camera mainCam = camCtrl != null && camCtrl.cam != null ? camCtrl.cam : Camera.main;
        if (mainCam != null)
        {
            mainCam.gameObject.SetActive(true);
            mainCam.enabled = true;
            if (wantCity && !wantForest)
                Stage9BBenchmark.PositionCamera(mainCam, new Vector3(45f, 0f, -15f), 265f, 46f, 16f);
            else
                Stage9BBenchmark.PositionCamera(mainCam, new Vector3(15f, 0f, -10f), 275f, 46f, 14f);
        }

        // Load Stage9C VAT + baked pose meshes asset
        var vatAsset = Resources.Load<Stage9CVatAsset>("Stage9C/Stage9C_InfantryVat");
        if ((animMode == "vat" || animMode == "baked_mesh" || animMode == "hybrid") && vatAsset == null)
            throw new Exception("[Stage9C] Missing Resources/Stage9C/Stage9C_InfantryVat.asset!");

        Material vatMat = null;
        Material staticPoseMat = null;
        if (vatAsset != null)
        {
            Material tpl = Resources.Load<Material>("Stage9C_InfantryVat_Template");
            Shader sh = tpl != null ? tpl.shader : (Resources.Load<Shader>("Stage9C_InfantryVat") ?? Shader.Find("Stage9C/InfantryVat"));
            vatMat = tpl != null ? new Material(tpl) : new Material(sh);
            vatMat.name = "Stage9C_VatRuntime";
            vatMat.enableInstancing = true;
            vatMat.SetFloat("_VatEnable", 1f);
            vatMat.SetTexture("_VatPosTex", vatAsset.posTex);
            vatMat.SetTexture("_VatNormTex", vatAsset.normTex);
            vatMat.SetFloat("_VatTexWidth", vatAsset.texWidth);
            vatMat.SetFloat("_VatRowsPerFrame", vatAsset.rowsPerFrame);
            if (bootstrap != null && bootstrap.blueArmorMaterial != null && bootstrap.blueArmorMaterial.HasProperty("_SandPatinaTex"))
                vatMat.SetTexture("_SandPatinaTex", bootstrap.blueArmorMaterial.GetTexture("_SandPatinaTex"));

            staticPoseMat = new Material(vatMat) { name = "Stage9C_StaticPoseRuntime", enableInstancing = true };
            staticPoseMat.SetFloat("_VatEnable", 0f);
        }

        // Build SkinnedMeshRenderer visuals (either full population for 'skinned' or fixed pool for 'hybrid')
        GameObject skinnedHolder = null;
        Stage9AInfantrySquads infSquads = bootstrap != null ? bootstrap.infantrySquads : null;
        Stage9AInfantrySquads.SoldierVisual[] skinnedFull = null;
        Stage9AInfantrySquads.SoldierVisual[] hybridBluePool = null;
        Stage9AInfantrySquads.SoldierVisual[] hybridRedPool = null;

        if (animMode == "skinned" && infSquads != null)
        {
            skinnedHolder = new GameObject("Stage9C_SkinnedInfantry");
            skinnedFull = new Stage9AInfantrySquads.SoldierVisual[world.TankCount];
            for (int i = 0; i < world.TankCount; i++)
            {
                if (world.Tanks[i].Kind == UnitKind.Tank) continue;
                skinnedFull[i] = infSquads.CreateSoldierVisual(i, world.Tanks[i].Kind, world.Tanks[i].Team, skinnedHolder.transform);
            }
        }
        else if (animMode == "hybrid" && infSquads != null)
        {
            skinnedHolder = new GameObject("Stage9C_HybridSkinnedPool");
            int halfPool = quality == "high" ? 16 : 6;
            hybridBluePool = new Stage9AInfantrySquads.SoldierVisual[halfPool];
            hybridRedPool = new Stage9AInfantrySquads.SoldierVisual[halfPool];
            for (int p = 0; p < halfPool; p++)
            {
                hybridBluePool[p] = infSquads.CreateSoldierVisual(10000 + p, UnitKind.Rifleman, Team.Blue, skinnedHolder.transform);
                if (hybridBluePool[p]?.Root != null)
                {
                    if (quality == "low")
                    {
                        foreach (var r in hybridBluePool[p].Root.GetComponentsInChildren<Renderer>(true))
                            if (r != hybridBluePool[p].ContactShadowRenderer) r.shadowCastingMode = ShadowCastingMode.Off;
                    }
                    hybridBluePool[p].Root.SetActive(false);
                }
                hybridRedPool[p] = infSquads.CreateSoldierVisual(20000 + p, UnitKind.Rifleman, Team.Red, skinnedHolder.transform);
                if (hybridRedPool[p]?.Root != null)
                {
                    if (quality == "low")
                    {
                        foreach (var r in hybridRedPool[p].Root.GetComponentsInChildren<Renderer>(true))
                            if (r != hybridRedPool[p].ContactShadowRenderer) r.shadowCastingMode = ShadowCastingMode.Off;
                    }
                    hybridRedPool[p].Root.SetActive(false);
                }
            }
        }

        // Build optional combined-arms Tank instanced resources
        Material[] instLod0Mats = null, instLod1Mats = null;
        Material instLod2Mat = null, coneMat = null, tracerBlueMat = null, tracerRedMat = null;
        Mesh lod2TankMesh = null, coneMesh = null, flareMesh = null, tracerCubeMesh = null;
        Light[] headlightPool = null;
        if (tankCount > 0 || weather == "night")
        {
            b9bHelper.BuildInstancedResources(
                out instLod0Mats, out instLod1Mats, out instLod2Mat, out lod2TankMesh,
                out coneMesh, out flareMesh, out coneMat,
                out tracerBlueMat, out tracerRedMat, out tracerCubeMesh);
        }
        if (tankCount > 0 && weather == "night" && realLightsCount > 0)
            headlightPool = b9bHelper.BuildHeadlightPool(realLightsCount * 2);

        // Precompute soldier cosmetic palettes (4 palettes) & cache terrain heights
        int unitTotal = world.TankCount;
        float[] unitCamoSeed = new float[unitTotal];
        Vector4[] unitTeamCols = new Vector4[unitTotal];
        var soldierPoses = new CachedSoldierPose[unitTotal];
        var tankPoses = new CachedTankPose9C[unitTotal];

        for (int i = 0; i < unitTotal; i++)
        {
            uint h = Stage9BBenchmark.HashU((uint)i * 747796405u + 2891336453u);
            unitCamoSeed[i] = (h & 0xFFFFu) * 0.013f;
            bool isBlue = world.Tanks[i].Team == Team.Blue;
            int pal = world.Tanks[i].Kind == UnitKind.Tank ? (int)(h % 6u) : (int)(h % 4u);
            unitTeamCols[i] = isBlue
                ? new Vector4(0.18f, 0.44f, 0.86f, pal)
                : new Vector4(0.76f, 0.17f, 0.20f, pal);

            TankSnapshot snap = world.CurrTankSnapshots[i];
            float wx = snap.Pos.X.Raw * FixInv;
            float wz = snap.Pos.Z.Raw * FixInv;
            if (world.Tanks[i].Kind == UnitKind.Tank)
            {
                float hy = Stage9ARtsBootstrap.SimAngleToUnityYaw(snap.HullAngle);
                Stage9ARtsBootstrap.SampleTankSupportPose(wx, wz, hy, out float gy, out Vector3 gn);
                tankPoses[i] = new CachedTankPose9C
                {
                    X = wx, Y = gy, Z = wz,
                    HullYawDeg = hy,
                    GroundTilt = Quaternion.FromToRotation(Vector3.up, gn),
                    TurretYawDeg = Stage9ARtsBootstrap.SimAngleToUnityYaw(snap.TurretAngle),
                    Alive = snap.Alive != 0
                };
            }
            else
            {
                Stage9ARtsBootstrap.SampleGroundSurface(wx, wz, out float gy, out _, out bool isRoad);
                soldierPoses[i] = new CachedSoldierPose
                {
                    X = wx,
                    Y = gy - (isRoad ? 0.002f : 0.015f),
                    Z = wz,
                    YawDeg = Stage9ARtsBootstrap.ToFloat(snap.HullAngle) * Mathf.Rad2Deg,
                    ClipIdx = 1,
                    LoopTime = (i * 0.17f) % 1.0f,
                    WasAlive = true
                };
            }
        }

        // Preallocate MPB pools & submission scratch arrays (zero per-frame GC)
        MaterialPropertyBlock[] AllocMpbPool()
        {
            var pool = new MaterialPropertyBlock[MpbPoolSize];
            for (int k = 0; k < MpbPoolSize; k++) pool[k] = new MaterialPropertyBlock();
            return pool;
        }

        var vatMatrices = new Matrix4x4[BatchMax];
        var vatTeams = new Vector4[BatchMax];
        var vatAnims = new Vector4[BatchMax];
        var vatMpbs = AllocMpbPool();

        var lod2SolMatrices = new Matrix4x4[BatchMax];
        var lod2SolTeams = new Vector4[BatchMax];
        var lod2SolAnims = new Vector4[BatchMax];
        var lod2SolMpbs = AllocMpbPool();

        int bakedMeshCount = vatAsset != null && vatAsset.bakedPoseMeshes != null ? vatAsset.bakedPoseMeshes.Length : 0;
        var bakedBuckets = new List<int>[Math.Max(1, bakedMeshCount)];
        for (int b = 0; b < bakedBuckets.Length; b++) bakedBuckets[b] = new List<int>(128);
        var bakedMpbs = AllocMpbPool();

        var tankLod0Mat = new Matrix4x4[BatchMax];
        var tankLod0Tur = new Matrix4x4[BatchMax];
        var tankLod0Bar = new Matrix4x4[BatchMax];
        var tankLod0Team = new Vector4[BatchMax];
        var tankLod0Param = new Vector4[BatchMax];
        var tankLod0Mpbs = AllocMpbPool();

        var tankLod1Mat = new Matrix4x4[BatchMax];
        var tankLod1Tur = new Matrix4x4[BatchMax];
        var tankLod1Bar = new Matrix4x4[BatchMax];
        var tankLod1Team = new Vector4[BatchMax];
        var tankLod1Param = new Vector4[BatchMax];
        var tankLod1Mpbs = AllocMpbPool();

        var tankLod2Mat = new Matrix4x4[BatchMax];
        var tankLod2Team = new Vector4[BatchMax];
        var tankLod2Param = new Vector4[BatchMax];
        var tankLod2Mpbs = AllocMpbPool();

        var coneMatrices = new Matrix4x4[BatchMax];
        var coneColors = new Vector4[BatchMax];
        var coneMpbs = AllocMpbPool();
        var flareMatrices = new Matrix4x4[BatchMax];
        var flareColors = new Vector4[BatchMax];
        var flareMpbs = AllocMpbPool();
        var tracerBlueMatrices = new Matrix4x4[BatchMax];
        var tracerRedMatrices = new Matrix4x4[BatchMax];
        var frustumPlanes = new Plane[6];
        var hybridBlueCand = new List<(float d2, int idx)>(128);
        var hybridRedCand = new List<(float d2, int idx)>(128);

        int lastSkinned = 0, lastVat = 0, lastBaked = 0, lastSolLod2 = 0, lastSolCulled = 0;

        using var recDrawCalls = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count", 15);
        using var recSetPass = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count", 15);
        using var recTriangles = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count", 15);
        using var recVertices = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Vertices Count", 15);

        float infScale = infSquads != null ? infSquads.infantryScale : 1.15f;
        float infYawOff = infSquads != null ? infSquads.modelYawOffsetDeg : 180f;
        ShadowCastingMode solShadow = quality == "high" ? ShadowCastingMode.On : ShadowCastingMode.Off;

        Stage9CVatAsset.ClipRange[] vatClips = vatAsset != null ? vatAsset.vatClips : null;
        Stage9CVatAsset.ClipRange[] bakedClips = vatAsset != null ? vatAsset.bakedClips : null;
        float sampleFps = vatAsset != null ? vatAsset.sampleFps : 24f;
        float bakedFps = vatAsset != null ? vatAsset.bakedFps : 12f;

        double freezeClock = 0.0;

        void RenderFrame9C(float alpha, float frameDt)
        {
            freezeClock += frameDt;
            Vector3 camPos = mainCam != null ? mainCam.transform.position : Vector3.zero;
            if (mainCam != null) GeometryUtility.CalculateFrustumPlanes(mainCam, frustumPlanes);

            // 1. Render dense forest via instancing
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

            // 2. Hybrid pool reset
            if (animMode == "hybrid")
            {
                hybridBlueCand.Clear();
                hybridRedCand.Clear();
            }

            float hybridSkinDistSq = 295f * 295f; // pool-capped to nearest 32 (High) / 12 (Low) SkinnedMeshRenderers
            float hybridVatDistSq = quality == "high" ? 360f * 360f : 310f * 310f;
            int cntSkinned = 0, cntVat = 0, cntBaked = 0, cntSolLod2 = 0, cntSolCulled = 0;

            // Update soldier states + classify render zones
            for (int i = 0; i < unitTotal; i++)
            {
                if (world.Tanks[i].Kind == UnitKind.Tank) continue;

                TankSnapshot prev = world.PrevTankSnapshots[i];
                TankSnapshot curr = world.CurrTankSnapshots[i];
                CachedSoldierPose sp = soldierPoses[i];

                if (simFreeze)
                {
                    // Deterministic lively idle/run/fire cycle without stepping SimWorld
                    int phase = (i % 5);
                    if (phase < 3)
                    {
                        sp.ClipIdx = 1; // Run
                        sp.LoopTime += frameDt * 1.15f;
                    }
                    else if (phase == 3)
                    {
                        sp.ClipIdx = 2; // Fire
                        sp.FireTime += frameDt;
                        if (sp.FireTime > 0.7f) sp.FireTime -= 0.7f;
                    }
                    else
                    {
                        sp.ClipIdx = 0; // Idle
                        sp.LoopTime += frameDt;
                    }
                }
                else
                {
                    float wx = Mathf.Lerp(prev.Pos.X.Raw * FixInv, curr.Pos.X.Raw * FixInv, alpha);
                    float wz = Mathf.Lerp(prev.Pos.Z.Raw * FixInv, curr.Pos.Z.Raw * FixInv, alpha);
                    float dx = (curr.Pos.X.Raw - prev.Pos.X.Raw) * FixInv;
                    float dz = (curr.Pos.Z.Raw - prev.Pos.Z.Raw) * FixInv;
                    if (dx * dx + dz * dz > 0.0004f || Math.Abs(wx - sp.X) + Math.Abs(wz - sp.Z) > 0.25f)
                    {
                        Stage9ARtsBootstrap.SampleGroundSurface(wx, wz, out float gy, out _, out bool isRoad);
                        sp.Y = gy - (isRoad ? 0.002f : 0.015f);
                    }
                    sp.X = wx;
                    sp.Z = wz;
                    sp.YawDeg = Mathf.LerpAngle(Stage9ARtsBootstrap.ToFloat(prev.HullAngle) * Mathf.Rad2Deg,
                        Stage9ARtsBootstrap.ToFloat(curr.HullAngle) * Mathf.Rad2Deg, alpha);

                    bool alive = curr.Alive != 0;
                    if (!alive)
                    {
                        sp.ClipIdx = 3; // Death
                        if (sp.WasAlive) { sp.WasAlive = false; sp.DeathTime = 0f; }
                        else sp.DeathTime += frameDt;
                    }
                    else
                    {
                        float speed = Mathf.Sqrt(dx * dx + dz * dz) / 0.05f;
                        if (speed > 0.35f)
                        {
                            sp.ClipIdx = 1;
                            sp.LoopTime += frameDt * Mathf.Clamp(speed / 4.8f, 0.75f, 1.45f);
                        }
                        else if (curr.IsFiring != 0)
                        {
                            sp.ClipIdx = 2;
                            sp.FireTime = (sp.FireTime + frameDt) % 0.65f;
                        }
                        else
                        {
                            sp.ClipIdx = 0;
                            sp.LoopTime += frameDt;
                        }
                    }
                }

                float cdx = sp.X - camPos.x;
                float cdz = sp.Z - camPos.z;
                sp.DistSq = cdx * cdx + cdz * cdz;

                if (!Stage9BBenchmark.IsSphereInFrustum(frustumPlanes, new Vector3(sp.X, sp.Y + 1.0f, sp.Z), 1.6f))
                {
                    sp.Zone = -1;
                    cntSolCulled++;
                }
                else if (animMode == "skinned")
                {
                    sp.Zone = 0;
                }
                else if (animMode == "baked_mesh")
                {
                    sp.Zone = 2;
                }
                else if (animMode == "hybrid")
                {
                    if (sp.DistSq <= hybridSkinDistSq)
                    {
                        if (world.Tanks[i].Team == Team.Blue) hybridBlueCand.Add((sp.DistSq, i));
                        else hybridRedCand.Add((sp.DistSq, i));
                        sp.Zone = 1; // upgraded to 0 below if inside pool cap
                    }
                    else if (sp.DistSq <= hybridVatDistSq)
                    {
                        sp.Zone = 1;
                    }
                    else
                    {
                        sp.Zone = 3;
                    }
                }
                else // vat
                {
                    sp.Zone = 1;
                }

                soldierPoses[i] = sp;
            }

            // Assign hybrid near-camera SkinnedMeshRenderer pools (keeping Blue/Red teams fixed per pool slot)
            if (animMode == "hybrid" && infSquads != null && hybridBluePool != null && hybridRedPool != null)
            {
                hybridBlueCand.Sort((a, b) => a.d2.CompareTo(b.d2));
                hybridRedCand.Sort((a, b) => a.d2.CompareTo(b.d2));

                for (int p = 0; p < hybridBluePool.Length; p++)
                {
                    var sv = hybridBluePool[p];
                    if (p < hybridBlueCand.Count)
                    {
                        int uIdx = hybridBlueCand[p].idx;
                        var sp = soldierPoses[uIdx];
                        sp.Zone = 0;
                        soldierPoses[uIdx] = sp;
                        if (sv != null && sv.Root != null)
                        {
                            sv.Root.SetActive(true);
                            ApplySoldierPoseDirect(infSquads, sv, sp, world.CurrTankSnapshots[uIdx], infYawOff);
                            cntSkinned++;
                        }
                    }
                    else if (sv != null && sv.Root != null)
                    {
                        sv.Root.SetActive(false);
                    }
                }

                for (int p = 0; p < hybridRedPool.Length; p++)
                {
                    var sv = hybridRedPool[p];
                    if (p < hybridRedCand.Count)
                    {
                        int uIdx = hybridRedCand[p].idx;
                        var sp = soldierPoses[uIdx];
                        sp.Zone = 0;
                        soldierPoses[uIdx] = sp;
                        if (sv != null && sv.Root != null)
                        {
                            sv.Root.SetActive(true);
                            ApplySoldierPoseDirect(infSquads, sv, sp, world.CurrTankSnapshots[uIdx], infYawOff);
                            cntSkinned++;
                        }
                    }
                    else if (sv != null && sv.Root != null)
                    {
                        sv.Root.SetActive(false);
                    }
                }
            }
            else if (animMode == "skinned" && infSquads != null && skinnedFull != null)
            {
                for (int i = 0; i < unitTotal; i++)
                {
                    var sv = skinnedFull[i];
                    if (sv == null || sv.Root == null) continue;
                    var sp = soldierPoses[i];
                    if (sp.Zone < 0)
                    {
                        if (sv.Root.activeSelf) sv.Root.SetActive(false);
                        continue;
                    }
                    if (!sv.Root.activeSelf) sv.Root.SetActive(true);
                    if (simFreeze)
                        ApplySoldierPoseDirect(infSquads, sv, sp, world.CurrTankSnapshots[i], infYawOff);
                    else
                        infSquads.UpdateSoldierVisual(sv, world.PrevTankSnapshots[i], world.CurrTankSnapshots[i], alpha, frameDt);
                    cntSkinned++;
                }
            }

            // Submit instanced VAT / BakedMesh / LOD2 proxy batches
            if (vatAsset != null && vatMat != null)
            {
                int vc = 0, lc = 0;
                int vMpbIdx = 0, lMpbIdx = 0, bMpbIdx = 0;
                for (int b = 0; b < bakedBuckets.Length; b++) bakedBuckets[b].Clear();

                void FlushVat()
                {
                    if (vc == 0) return;
                    var mpb = vatMpbs[vMpbIdx++ & (MpbPoolSize - 1)];
                    mpb.Clear();
                    mpb.SetVectorArray("_InstTeamColor", vatTeams);
                    mpb.SetVectorArray("_InstAnim", vatAnims);
                    var rp = new RenderParams(vatMat) { shadowCastingMode = solShadow, receiveShadows = true, matProps = mpb };
                    Graphics.RenderMeshInstanced(rp, vatAsset.vatMesh, 0, vatMatrices, vc);
                    vc = 0;
                }

                void FlushLod2Sol()
                {
                    if (lc == 0 || vatAsset.lod2ProxyMesh == null || staticPoseMat == null) { lc = 0; return; }
                    var mpb = lod2SolMpbs[lMpbIdx++ & (MpbPoolSize - 1)];
                    mpb.Clear();
                    mpb.SetVectorArray("_InstTeamColor", lod2SolTeams);
                    mpb.SetVectorArray("_InstAnim", lod2SolAnims);
                    var rp = new RenderParams(staticPoseMat) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true, matProps = mpb };
                    Graphics.RenderMeshInstanced(rp, vatAsset.lod2ProxyMesh, 0, lod2SolMatrices, lc);
                    lc = 0;
                }

                Vector3 infScaleVec = Vector3.one * infScale;

                for (int i = 0; i < unitTotal; i++)
                {
                    if (world.Tanks[i].Kind == UnitKind.Tank) continue;
                    CachedSoldierPose sp = soldierPoses[i];
                    if (sp.Zone <= 0) continue; // -1 culled or 0 skinned

                    float yawRad = sp.YawDeg * Mathf.Deg2Rad;
                    Vector3 fwd = new Vector3(Mathf.Cos(yawRad), 0f, Mathf.Sin(yawRad));
                    if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
                    Quaternion rot = Quaternion.LookRotation(fwd, Vector3.up) * Quaternion.Euler(0f, infYawOff, 0f);
                    Matrix4x4 mtx = Matrix4x4.TRS(new Vector3(sp.X, sp.Y, sp.Z), rot, infScaleVec);

                    if (sp.Zone == 1) // GPU VAT
                    {
                        var cr = (vatClips != null && sp.ClipIdx < vatClips.Length) ? vatClips[sp.ClipIdx] : default;
                        int fCount = Math.Max(2, cr.frameCount);
                        float t = sp.ClipIdx == 2 ? sp.FireTime : (sp.ClipIdx == 3 ? Mathf.Min(sp.DeathTime, cr.lengthSec * 0.98f) : sp.LoopTime);
                        float u = cr.lengthSec > 0.01f ? (cr.loop ? Mathf.Repeat(t / cr.lengthSec, 1f) : Mathf.Clamp01(t / cr.lengthSec)) : 0f;
                        float fFloat = u * (fCount - 1);
                        int fA = cr.startFrame + Mathf.Clamp(Mathf.FloorToInt(fFloat), 0, fCount - 1);
                        int fB = cr.startFrame + (cr.loop ? ((fA - cr.startFrame + 1) % fCount) : Mathf.Min(fCount - 1, fA - cr.startFrame + 1));
                        float blend = fFloat - Mathf.Floor(fFloat);

                        vatMatrices[vc] = mtx;
                        vatTeams[vc] = unitTeamCols[i];
                        vatAnims[vc] = new Vector4(fA, fB, blend, unitCamoSeed[i]);
                        vc++; cntVat++;
                        if (vc == BatchMax) FlushVat();
                    }
                    else if (sp.Zone == 2 && bakedMeshCount > 0) // Quantized pre-baked static mesh instancing
                    {
                        var br = (bakedClips != null && sp.ClipIdx < bakedClips.Length) ? bakedClips[sp.ClipIdx] : default;
                        int fCount = Math.Max(1, br.frameCount);
                        float t = sp.ClipIdx == 2 ? sp.FireTime : (sp.ClipIdx == 3 ? Mathf.Min(sp.DeathTime, br.lengthSec * 0.98f) : sp.LoopTime);
                        float u = br.lengthSec > 0.01f ? (br.loop ? Mathf.Repeat(t / br.lengthSec, 1f) : Mathf.Clamp01(t / br.lengthSec)) : 0f;
                        int meshIdx = Mathf.Clamp(br.startFrame + Mathf.FloorToInt(u * (fCount - 0.001f)), 0, bakedMeshCount - 1);
                        bakedBuckets[meshIdx].Add(i);
                        cntBaked++;
                    }
                    else if (sp.Zone == 3) // LOD2 proxy
                    {
                        lod2SolMatrices[lc] = mtx;
                        lod2SolTeams[lc] = unitTeamCols[i];
                        lod2SolAnims[lc] = new Vector4(0f, 0f, 0f, unitCamoSeed[i]);
                        lc++; cntSolLod2++;
                        if (lc == BatchMax) FlushLod2Sol();
                    }
                }
                FlushVat();
                FlushLod2Sol();

                // Flush baked_mesh pose buckets
                if (animMode == "baked_mesh" && staticPoseMat != null)
                {
                    for (int bm = 0; bm < bakedMeshCount; bm++)
                    {
                        var list = bakedBuckets[bm];
                        if (list.Count == 0) continue;
                        Mesh poseMesh = vatAsset.bakedPoseMeshes[bm];
                        if (poseMesh == null) continue;
                        int off = 0;
                        while (off < list.Count)
                        {
                            int cnt = Math.Min(BatchMax, list.Count - off);
                            for (int k = 0; k < cnt; k++)
                            {
                                int idx = list[off + k];
                                CachedSoldierPose sp = soldierPoses[idx];
                                float yawRad = sp.YawDeg * Mathf.Deg2Rad;
                                Vector3 fwd = new Vector3(Mathf.Cos(yawRad), 0f, Mathf.Sin(yawRad));
                                if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
                                Quaternion rot = Quaternion.LookRotation(fwd, Vector3.up) * Quaternion.Euler(0f, infYawOff, 0f);
                                vatMatrices[k] = Matrix4x4.TRS(new Vector3(sp.X, sp.Y, sp.Z), rot, infScaleVec);
                                vatTeams[k] = unitTeamCols[idx];
                                vatAnims[k] = new Vector4(0f, 0f, 0f, unitCamoSeed[idx]);
                            }
                            var mpb = bakedMpbs[bMpbIdx++ & (MpbPoolSize - 1)];
                            mpb.Clear();
                            mpb.SetVectorArray("_InstTeamColor", vatTeams);
                            mpb.SetVectorArray("_InstAnim", vatAnims);
                            var rp = new RenderParams(staticPoseMat) { shadowCastingMode = solShadow, receiveShadows = true, matProps = mpb };
                            Graphics.RenderMeshInstanced(rp, poseMesh, 0, vatMatrices, cnt);
                            off += cnt;
                        }
                    }
                }
            }

            lastSkinned = cntSkinned;
            lastVat = cntVat;
            lastBaked = cntBaked;
            lastSolLod2 = cntSolLod2;
            lastSolCulled = cntSolCulled;

            // Optional Combined-Arms Tanks + Headlights (using 9B instanced pipeline)
            if (tankCount > 0 && bootstrap != null && instLod0Mats != null)
            {
                float lod0CutoffSq = quality == "high" ? 95f * 95f : 45f * 45f;
                float lod1CutoffSq = quality == "high" ? 260f * 260f : 165f * 165f;
                Vector3 turLocal = bootstrap.turretLocalPos;
                Vector3 barLocal = bootstrap.barrelLocalPos;
                Quaternion barTiltRot = Quaternion.Euler(1.5f, 0f, 0f);
                Mesh hull0 = bootstrap.hullMesh, trk0 = bootstrap.tracksMesh, tur0 = bootstrap.turretMesh, bar0 = bootstrap.barrelMesh;
                Mesh hull1 = bootstrap.hullMeshLod1 != null ? bootstrap.hullMeshLod1 : hull0;
                Mesh trk1 = bootstrap.tracksMeshLod1 != null ? bootstrap.tracksMeshLod1 : trk0;
                Mesh tur1 = bootstrap.turretMeshLod1 != null ? bootstrap.turretMeshLod1 : tur0;
                Mesh bar1 = bootstrap.barrelMeshLod1 != null ? bootstrap.barrelMeshLod1 : bar0;

                int c0 = 0, c1 = 0, c2 = 0;
                int b0 = 0, b1 = 0, b2 = 0;

                void FlushT0()
                {
                    if (c0 == 0) return;
                    var mpb = tankLod0Mpbs[b0++ & (MpbPoolSize - 1)];
                    mpb.Clear();
                    mpb.SetVectorArray("_InstTeamColor", tankLod0Team);
                    mpb.SetVectorArray("_InstParams", tankLod0Param);
                    Stage9BBenchmark.SubmitTankPart(hull0, instLod0Mats, bootstrap.hullSubmeshRoles, tankLod0Mat, c0, mpb, ShadowCastingMode.On);
                    Stage9BBenchmark.SubmitTankPart(trk0, instLod0Mats, bootstrap.tracksSubmeshRoles, tankLod0Mat, c0, mpb, ShadowCastingMode.Off);
                    Stage9BBenchmark.SubmitTankPart(tur0, instLod0Mats, bootstrap.turretSubmeshRoles, tankLod0Tur, c0, mpb, ShadowCastingMode.On);
                    Stage9BBenchmark.SubmitTankPart(bar0, instLod0Mats, bootstrap.barrelSubmeshRoles, tankLod0Bar, c0, mpb, ShadowCastingMode.Off);
                    c0 = 0;
                }
                void FlushT1()
                {
                    if (c1 == 0) return;
                    var mpb = tankLod1Mpbs[b1++ & (MpbPoolSize - 1)];
                    mpb.Clear();
                    mpb.SetVectorArray("_InstTeamColor", tankLod1Team);
                    mpb.SetVectorArray("_InstParams", tankLod1Param);
                    ShadowCastingMode sc = quality == "high" ? ShadowCastingMode.On : ShadowCastingMode.Off;
                    Stage9BBenchmark.SubmitTankPart(hull1, instLod1Mats, bootstrap.hullSubmeshRolesLod1 ?? bootstrap.hullSubmeshRoles, tankLod1Mat, c1, mpb, sc);
                    Stage9BBenchmark.SubmitTankPart(trk1, instLod1Mats, bootstrap.tracksSubmeshRolesLod1 ?? bootstrap.tracksSubmeshRoles, tankLod1Mat, c1, mpb, ShadowCastingMode.Off);
                    Stage9BBenchmark.SubmitTankPart(tur1, instLod1Mats, bootstrap.turretSubmeshRolesLod1 ?? bootstrap.turretSubmeshRoles, tankLod1Tur, c1, mpb, ShadowCastingMode.Off);
                    Stage9BBenchmark.SubmitTankPart(bar1, instLod1Mats, bootstrap.barrelSubmeshRolesLod1 ?? bootstrap.barrelSubmeshRoles, tankLod1Bar, c1, mpb, ShadowCastingMode.Off);
                    c1 = 0;
                }
                void FlushT2()
                {
                    if (c2 == 0 || lod2TankMesh == null || instLod2Mat == null) { c2 = 0; return; }
                    var mpb = tankLod2Mpbs[b2++ & (MpbPoolSize - 1)];
                    mpb.Clear();
                    mpb.SetVectorArray("_InstTeamColor", tankLod2Team);
                    mpb.SetVectorArray("_InstParams", tankLod2Param);
                    Graphics.RenderMeshInstanced(new RenderParams(instLod2Mat) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true, matProps = mpb }, lod2TankMesh, 0, tankLod2Mat, c2);
                    c2 = 0;
                }

                for (int i = 0; i < unitTotal; i++)
                {
                    if (world.Tanks[i].Kind != UnitKind.Tank) continue;
                    TankSnapshot prev = world.PrevTankSnapshots[i];
                    TankSnapshot curr = world.CurrTankSnapshots[i];
                    CachedTankPose9C pc = tankPoses[i];
                    float wx = Mathf.Lerp(prev.Pos.X.Raw * FixInv, curr.Pos.X.Raw * FixInv, alpha);
                    float wz = Mathf.Lerp(prev.Pos.Z.Raw * FixInv, curr.Pos.Z.Raw * FixInv, alpha);
                    float hy = Mathf.LerpAngle(Stage9ARtsBootstrap.SimAngleToUnityYaw(prev.HullAngle), Stage9ARtsBootstrap.SimAngleToUnityYaw(curr.HullAngle), alpha);
                    if ((wx - pc.X) * (wx - pc.X) + (wz - pc.Z) * (wz - pc.Z) > 0.20f)
                    {
                        Stage9ARtsBootstrap.SampleTankSupportPose(wx, wz, hy, out float gy, out Vector3 gn);
                        pc.Y = gy;
                        pc.GroundTilt = Quaternion.FromToRotation(Vector3.up, gn);
                    }
                    pc.X = wx; pc.Z = wz; pc.HullYawDeg = hy;
                    pc.TurretYawDeg = Mathf.LerpAngle(Stage9ARtsBootstrap.SimAngleToUnityYaw(prev.TurretAngle), Stage9ARtsBootstrap.SimAngleToUnityYaw(curr.TurretAngle), alpha);
                    pc.TrackScroll = curr.TrackDist.Raw * FixInv;
                    pc.Alive = curr.Alive != 0;
                    if (!pc.Alive) pc.BurnAmount = Mathf.Min(1f, pc.BurnAmount + frameDt * 0.25f);
                    float dx = wx - camPos.x, dz = wz - camPos.z;
                    pc.DistSq = dx * dx + dz * dz;
                    pc.Lod = !Stage9BBenchmark.IsSphereInFrustum(frustumPlanes, new Vector3(wx, pc.Y + 1.4f, wz), 5.6f) ? -1
                        : (pc.DistSq <= lod0CutoffSq ? 0 : (pc.DistSq <= lod1CutoffSq ? 1 : 2));
                    tankPoses[i] = pc;
                    if (pc.Lod < 0) continue;

                    Quaternion hullRot = pc.GroundTilt * Quaternion.Euler(0f, pc.HullYawDeg, 0f);
                    Matrix4x4 hullM = Matrix4x4.TRS(new Vector3(pc.X, pc.Y, pc.Z), hullRot, Vector3.one);
                    if (pc.Lod == 0)
                    {
                        Quaternion turRot = pc.GroundTilt * Quaternion.Euler(0f, pc.TurretYawDeg, 0f);
                        Matrix4x4 turM = Matrix4x4.TRS(new Vector3(pc.X, pc.Y, pc.Z) + hullRot * turLocal, turRot, Vector3.one);
                        tankLod0Mat[c0] = hullM;
                        tankLod0Tur[c0] = turM;
                        tankLod0Bar[c0] = Matrix4x4.TRS(turM.MultiplyPoint3x4(barLocal), turRot * barTiltRot, Vector3.one);
                        tankLod0Team[c0] = unitTeamCols[i];
                        tankLod0Param[c0] = new Vector4(unitCamoSeed[i], pc.BurnAmount, unitCamoSeed[i], pc.TrackScroll);
                        c0++;
                        if (c0 == BatchMax) FlushT0();
                    }
                    else if (pc.Lod == 1)
                    {
                        Quaternion turRot = pc.GroundTilt * Quaternion.Euler(0f, pc.TurretYawDeg, 0f);
                        Matrix4x4 turM = Matrix4x4.TRS(new Vector3(pc.X, pc.Y, pc.Z) + hullRot * turLocal, turRot, Vector3.one);
                        tankLod1Mat[c1] = hullM;
                        tankLod1Tur[c1] = turM;
                        tankLod1Bar[c1] = Matrix4x4.TRS(turM.MultiplyPoint3x4(barLocal), turRot * barTiltRot, Vector3.one);
                        tankLod1Team[c1] = unitTeamCols[i];
                        tankLod1Param[c1] = new Vector4(unitCamoSeed[i], pc.BurnAmount, unitCamoSeed[i], pc.TrackScroll);
                        c1++;
                        if (c1 == BatchMax) FlushT1();
                    }
                    else
                    {
                        tankLod2Mat[c2] = hullM;
                        tankLod2Team[c2] = unitTeamCols[i];
                        tankLod2Param[c2] = new Vector4(unitCamoSeed[i], pc.BurnAmount, unitCamoSeed[i], 0f);
                        c2++;
                        if (c2 == BatchMax) FlushT2();
                    }
                }
                FlushT0(); FlushT1(); FlushT2();

                if (weather == "night")
                {
                    var nearest = new List<(float d2, int idx)>(tankCount);
                    for (int i = 0; i < unitTotal; i++)
                    {
                        if (world.Tanks[i].Kind != UnitKind.Tank) continue;
                        var pc = tankPoses[i];
                        if (pc.Alive && pc.Lod >= 0) nearest.Add((pc.DistSq, i));
                    }
                    nearest.Sort((a, b) => a.d2.CompareTo(b.d2));
                    int realUsed = Math.Min(realLightsCount, nearest.Count);
                    if (headlightPool != null)
                    {
                        for (int k = 0; k < headlightPool.Length; k++) if (headlightPool[k] != null) headlightPool[k].enabled = false;
                        int li = 0;
                        for (int n = 0; n < realUsed && li + 1 < headlightPool.Length; n++)
                        {
                            var pc = tankPoses[nearest[n].idx];
                            Quaternion hullRot = pc.GroundTilt * Quaternion.Euler(0f, pc.HullYawDeg, 0f);
                            Vector3 basePos = new Vector3(pc.X, pc.Y, pc.Z);
                            for (int side = -1; side <= 1; side += 2)
                            {
                                Light sp = headlightPool[li++];
                                sp.transform.position = basePos + hullRot * new Vector3(side * 0.92f, 1.48f, -2.58f);
                                sp.transform.rotation = Quaternion.LookRotation((hullRot * new Vector3(side * 0.06f, -0.22f, -1.0f)).normalized, Vector3.up);
                                sp.enabled = true;
                            }
                        }
                    }
                    if (coneMesh != null && flareMesh != null && coneMat != null)
                    {
                        int cc = 0, fc = 0, bcM = 0, bfM = 0;
                        for (int n = realUsed; n < nearest.Count; n++)
                        {
                            var pc = tankPoses[nearest[n].idx];
                            Quaternion hullRot = pc.GroundTilt * Quaternion.Euler(0f, pc.HullYawDeg, 0f);
                            Vector3 basePos = new Vector3(pc.X, pc.Y, pc.Z);
                            coneMatrices[cc] = Matrix4x4.TRS(basePos + hullRot * new Vector3(0f, 0.25f, -3.2f), hullRot, Vector3.one);
                            coneColors[cc] = new Vector4(1.05f, 0.88f, 0.58f, pc.Lod == 2 ? 0.60f : 0.82f);
                            cc++;
                            if (cc == BatchMax)
                            {
                                var mpb = coneMpbs[bcM++ & (MpbPoolSize - 1)]; mpb.Clear(); mpb.SetVectorArray("_InstBeamColor", coneColors);
                                Graphics.RenderMeshInstanced(new RenderParams(coneMat) { matProps = mpb }, coneMesh, 0, coneMatrices, cc);
                                cc = 0;
                            }
                            for (int side = -1; side <= 1; side += 2)
                            {
                                flareMatrices[fc] = Matrix4x4.TRS(basePos + hullRot * new Vector3(side * 0.92f, 1.50f, -2.62f), hullRot, Vector3.one);
                                flareColors[fc] = new Vector4(1.65f, 1.45f, 1.05f, 1.0f);
                                fc++;
                                if (fc == BatchMax)
                                {
                                    var mpb = flareMpbs[bfM++ & (MpbPoolSize - 1)]; mpb.Clear(); mpb.SetVectorArray("_InstBeamColor", flareColors);
                                    Graphics.RenderMeshInstanced(new RenderParams(coneMat) { matProps = mpb }, flareMesh, 0, flareMatrices, fc);
                                    fc = 0;
                                }
                            }
                        }
                        if (cc > 0) { var mpb = coneMpbs[bcM++ & (MpbPoolSize - 1)]; mpb.Clear(); mpb.SetVectorArray("_InstBeamColor", coneColors); Graphics.RenderMeshInstanced(new RenderParams(coneMat) { matProps = mpb }, coneMesh, 0, coneMatrices, cc); }
                        if (fc > 0) { var mpb = flareMpbs[bfM++ & (MpbPoolSize - 1)]; mpb.Clear(); mpb.SetVectorArray("_InstBeamColor", flareColors); Graphics.RenderMeshInstanced(new RenderParams(coneMat) { matProps = mpb }, flareMesh, 0, flareMatrices, fc); }
                    }
                }
            }

            // Render projectile tracers (both tank shells & rifle rounds)
            if (!simFreeze && tracerCubeMesh != null && tracerBlueMat != null && tracerRedMat != null)
            {
                int bc = 0, rc = 0;
                var projs = world.CurrProjectileSnapshots;
                Vector3 tScale = new Vector3(0.14f, 0.14f, 1.8f);
                for (int p = 0; p < projs.Length; p++)
                {
                    ProjectileSnapshot ps = projs[p];
                    if (ps.Active == 0) continue;
                    float px = ps.Pos.X.Raw * FixInv, pz = ps.Pos.Z.Raw * FixInv;
                    float py = Stage9ARtsBootstrap.SampleTerrainY(px, pz) + 1.45f;
                    Vector3 dir = new Vector3(ps.Vel.X.Raw * FixInv, 0f, ps.Vel.Z.Raw * FixInv);
                    Matrix4x4 pm = Matrix4x4.TRS(new Vector3(px, py, pz), dir.sqrMagnitude > 0.01f ? Quaternion.LookRotation(dir.normalized, Vector3.up) : Quaternion.identity, tScale);
                    if (ps.Team == Team.Blue)
                    {
                        tracerBlueMatrices[bc++] = pm;
                        if (bc == BatchMax) { Graphics.RenderMeshInstanced(new RenderParams(tracerBlueMat), tracerCubeMesh, 0, tracerBlueMatrices, bc); bc = 0; }
                    }
                    else
                    {
                        tracerRedMatrices[rc++] = pm;
                        if (rc == BatchMax) { Graphics.RenderMeshInstanced(new RenderParams(tracerRedMat), tracerCubeMesh, 0, tracerRedMatrices, rc); rc = 0; }
                    }
                }
                if (bc > 0) Graphics.RenderMeshInstanced(new RenderParams(tracerBlueMat), tracerCubeMesh, 0, tracerBlueMatrices, bc);
                if (rc > 0) Graphics.RenderMeshInstanced(new RenderParams(tracerRedMat), tracerCubeMesh, 0, tracerRedMatrices, rc);
            }
        }

        // Warmup (~2s / >=25 frames)
        var swWall = Stopwatch.StartNew();
        double warmAccum = 0.0;
        int warmFrames = 0;
        while (swWall.Elapsed.TotalSeconds < 2.0 || warmFrames < 25)
        {
            float frameDt = (float)Math.Min(0.15, Math.Max(0.0005, Time.unscaledDeltaTime));
            if (!simFreeze)
            {
                warmAccum += frameDt;
                int steps = 0;
                while (warmAccum >= FixedSimDt && steps < 2)
                {
                    world.Step();
                    warmAccum -= FixedSimDt;
                    steps++;
                }
                if (warmAccum >= FixedSimDt) warmAccum = 0.0;
            }
            RenderFrame9C(simFreeze ? 1f : (float)(warmAccum / FixedSimDt), frameDt);
            warmFrames++;
            yield return null;
        }

        // Clean screenshots BEFORE measured window (yield null -> RenderFrame9C -> WaitForEndOfFrame on same frame!)
        if (captureShots && mainCam != null)
        {
            yield return null;
            RenderFrame9C(0.5f, 0.016f);
            yield return new WaitForEndOfFrame();
            Stage9BBenchmark.CaptureScreenPng(Path.Combine(outDir, $"{tag}_overview.png"));

            Vector3 blueC = Stage9BBenchmark.ComputeTeamCentroid(world, Team.Blue);
            Vector3 savedPos = mainCam.transform.position;
            Quaternion savedRot = mainCam.transform.rotation;

            yield return null;
            float closeDist = tankCount > 0 ? 28f : 18f;
            Stage9BBenchmark.PositionCamera(mainCam, blueC + new Vector3(4f, 0.8f, 0f), closeDist, 20f, 34f);
            RenderFrame9C(0.5f, 0.016f);
            yield return new WaitForEndOfFrame();
            Stage9BBenchmark.CaptureScreenPng(Path.Combine(outDir, $"{tag}_closeup.png"));

            if (tankCount > 0 || weather == "night")
            {
                yield return null;
                Stage9BBenchmark.PositionCamera(mainCam, blueC + new Vector3(22f, 0.8f, 0f), 58f, 22f, 65f);
                RenderFrame9C(0.5f, 0.016f);
                yield return new WaitForEndOfFrame();
                Stage9BBenchmark.CaptureScreenPng(Path.Combine(outDir, $"{tag}_combined.png"));
            }

            mainCam.transform.SetPositionAndRotation(savedPos, savedRot);
            Shader.SetGlobalVector("_Stage8ActiveCamPos", savedPos);
        }

        // Measured Window
        var frameDts = new List<double>(4096);
        var simSamplesMs = new List<double>(512);
        var swFrame = new Stopwatch();
        var swSim = new Stopwatch();
        var swSubmit = new Stopwatch();
        double submitMsAccum = 0.0, simPerFrameMsAccum = 0.0, simStepAccum = 0.0;
        int frames = 0;
        long drawCallsSum = 0, setPassSum = 0, trisSum = 0, vertsSum = 0;
        int profSamples = 0;
        double gpuMsSum = 0.0;
        int gpuSamples = 0;
        FrameTiming[] ftArr = new FrameTiming[4];

        var swTotal = Stopwatch.StartNew();
        swFrame.Start();
        while (swTotal.Elapsed.TotalSeconds < seconds || frames < 20)
        {
            yield return null;
            swFrame.Stop();
            double wallDt = swFrame.Elapsed.TotalSeconds;
            swFrame.Restart();
            if (wallDt > 0.0) frameDts.Add(wallDt);

            swSim.Restart();
            if (!simFreeze)
            {
                simStepAccum += wallDt;
                int simSteps = 0;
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
            }
            swSim.Stop();
            simPerFrameMsAccum += swSim.Elapsed.TotalMilliseconds;

            swSubmit.Restart();
            RenderFrame9C(simFreeze ? 1f : (float)(simStepAccum / FixedSimDt), (float)wallDt);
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
            frames++;
        }
        swTotal.Stop();

        double totalSec = swTotal.Elapsed.TotalSeconds;
        double wallFps = frames / Math.Max(0.001, totalSec);
        frameDts.Sort();
        int top1Start = Math.Max(0, (int)Math.Floor(frameDts.Count * 0.99));
        double slow1Sum = 0.0; int slow1Cnt = 0;
        for (int i = top1Start; i < frameDts.Count; i++) { slow1Sum += frameDts[i]; slow1Cnt++; }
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
        double avgSubmitMs = submitMsAccum / Math.Max(1, frames);
        double avgGpuMs = gpuSamples > 0 ? (gpuMsSum / gpuSamples) : -1.0;
        double avgDrawCalls = profSamples > 0 ? (double)drawCallsSum / profSamples : 0.0;
        double avgSetPass = profSamples > 0 ? (double)setPassSum / profSamples : 0.0;
        double avgTris = profSamples > 0 ? (double)trisSum / profSamples : 0.0;

        string bottleneck = "Balanced";
        if (!simFreeze && avgSingleSimMs > 30.0) bottleneck = "SimCore_CPU";
        else if (avgSubmitMs > avgFrameMs * 0.45) bottleneck = animMode == "skinned" ? "SkinnedAnim_CPU" : "CPU_Submit";
        else if (avgGpuMs > 0.0 && avgGpuMs >= avgFrameMs * 0.65) bottleneck = "GPU_Bound";
        else if (wallFps < (quality == "high" ? 60.0 : 30.0)) bottleneck = animMode == "skinned" ? "SkinnedAnim_or_DrawCall" : "GPU_or_Render";

        string jsonOut = Path.Combine(outDir, $"{tag}.json");
        var jsb = new StringBuilder();
        jsb.Append("{\n");
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"tag\": \"{0}\",\n", Stage9BBenchmark.EscapeJson(tag));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"scene\": \"{0}\",\n", Stage9BBenchmark.EscapeJson(sceneMode));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"weather\": \"{0}\",\n", Stage9BBenchmark.EscapeJson(weather));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"quality\": \"{0}\",\n", Stage9BBenchmark.EscapeJson(quality));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"anim_mode\": \"{0}\",\n", Stage9BBenchmark.EscapeJson(animMode));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"sim_freeze\": {0},\n", simFreeze ? "true" : "false");
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"scgi_enabled\": {0},\n", wantScgi ? "true" : "false");
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"gpu\": \"{0}\",\n", Stage9BBenchmark.EscapeJson(SystemInfo.graphicsDeviceName));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"vram_mb\": {0},\n", SystemInfo.graphicsMemorySize);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"cpu\": \"{0}\",\n", Stage9BBenchmark.EscapeJson(SystemInfo.processorType));
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"infantry\": {0},\n", infCount);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"tanks\": {0},\n", tankCount);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"total_units\": {0},\n", unitTotal);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"forest_trees\": {0},\n", forestTreePositions != null ? forestTreePositions.Count : 0);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"city_buildings\": {0},\n", cityBuildingsCount);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"frames\": {0},\n", frames);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"wall_seconds\": {0:0.000},\n", totalSec);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"wall_fps\": {0:0.00},\n", wallFps);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"low1_fps\": {0:0.00},\n", low1Fps);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"avg_frame_ms\": {0:0.00},\n", avgFrameMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"p99_frame_ms\": {0:0.00},\n", p99FrameMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"avg_sim_step_ms\": {0:0.000},\n", avgSingleSimMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"p99_sim_step_ms\": {0:0.000},\n", p99SimMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"avg_submit_ms\": {0:0.000},\n", avgSubmitMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"avg_gpu_ms\": {0:0.000},\n", avgGpuMs);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"draw_calls\": {0:0.0},\n", avgDrawCalls);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"setpass_calls\": {0:0.0},\n", avgSetPass);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"triangles\": {0:0},\n", avgTris);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"skinned_count\": {0},\n", lastSkinned);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"vat_count\": {0},\n", lastVat);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"baked_count\": {0},\n", lastBaked);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"lod2_count\": {0},\n", lastSolLod2);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"culled_count\": {0},\n", lastSolCulled);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"bottleneck\": \"{0}\",\n", bottleneck);
        jsb.AppendFormat(CultureInfo.InvariantCulture, "  \"final_hash\": \"{0:X16}\"\n", world.LastStateHash);
        jsb.Append("}\n");
        File.WriteAllText(jsonOut, jsb.ToString(), new UTF8Encoding(false));

        Debug.Log($"[Stage9C] {tag}: mode={animMode} freeze={simFreeze} I={infCount} T={tankCount} FPS={wallFps:0.0} (1%low={low1Fps:0.0}) sim={avgSingleSimMs:0.00}ms sub={avgSubmitMs:0.00}ms dc={avgDrawCalls:0} tris={avgTris:0} bot={bottleneck}");
        if (skinnedHolder != null) Destroy(skinnedHolder);
        Application.Quit(0);
    }

    static void ApplySoldierPoseDirect(Stage9AInfantrySquads squads, Stage9AInfantrySquads.SoldierVisual sv, in CachedSoldierPose sp, in TankSnapshot curr, float yawOffDeg)
    {
        if (sv == null || sv.Root == null) return;
        float yawRad = sp.YawDeg * Mathf.Deg2Rad;
        Vector3 fwd = new Vector3(Mathf.Cos(yawRad), 0f, Mathf.Sin(yawRad));
        if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
        sv.Root.transform.SetPositionAndRotation(new Vector3(sp.X, sp.Y, sp.Z), Quaternion.LookRotation(fwd, Vector3.up) * Quaternion.Euler(0f, yawOffDeg, 0f));
        sv.GroundPos = sv.Root.transform.position;
        if (sv.ContactShadowRenderer != null) sv.ContactShadowRenderer.enabled = true;
        string animName = sp.ClipIdx == 1 ? "Run" : (sp.ClipIdx == 2 ? "Fire" : (sp.ClipIdx == 3 ? "Death" : "Idle"));
        float t = sp.ClipIdx == 2 ? sp.FireTime : (sp.ClipIdx == 3 ? sp.DeathTime : sp.LoopTime);
        float len = (sv.Lod0 != null && sv.Lod0.Clips != null && sp.ClipIdx < sv.Lod0.Clips.Length && sv.Lod0.Clips[sp.ClipIdx] != null)
            ? Mathf.Max(0.05f, sv.Lod0.Clips[sp.ClipIdx].length) : 0.8f;
        float evalT = sp.ClipIdx == 3 ? Mathf.Min(t, len) : (t % len);
        EvalDirectMixer(sv.Lod0, animName, sp.ClipIdx, evalT);
        EvalDirectMixer(sv.Lod1, animName, sp.ClipIdx, evalT);
    }

    static void EvalDirectMixer(Stage9AInfantrySquads.LodMixer lm, string animName, int clipIdx, float timeSec)
    {
        if (lm == null || !lm.Graph.IsValid()) return;
        int idx = Mathf.Clamp(clipIdx, 0, lm.Names.Length - 1);
        if (lm.ActiveIdx != idx)
        {
            for (int i = 0; i < lm.Names.Length; i++) lm.Mixer.SetInputWeight(i, i == idx ? 1f : 0f);
            lm.ActiveIdx = idx;
        }
        if (lm.Playables[idx].IsValid()) lm.Playables[idx].SetTime(timeSec);
        lm.Graph.Evaluate(0f);
    }

    static void SpawnBench9CArmies(SimWorld world, SimMapGrid grid, int tanksN, int infN)
    {
        void SpawnSide(Team team, int tCnt, int iCnt)
        {
            bool blue = team == Team.Blue;
            Fix32 facing = blue ? Fix32.Zero : Fix32.Pi;
            float baseX = blue ? -160f : 230f;
            float xStep = blue ? 11.5f : -11.5f;

            // Spawn tanks on outer flank
            int tRows = 22;
            int tSpawned = 0;
            int col = 0;
            while (tSpawned < tCnt && col < 200)
            {
                float wx = baseX + col * xStep;
                if (wx < -225f || wx > 295f) break;
                for (int r = 0; r < tRows && tSpawned < tCnt; r++)
                {
                    float wz = -155f + r * 14.5f + (col % 2) * 5.0f;
                    int cx = grid.WorldToCellX(Fix32.FromMilli((int)(wx * 1000f)));
                    int cz = grid.WorldToCellZ(Fix32.FromMilli((int)(wz * 1000f)));
                    if (grid.IsBlocked(cx, cz, true)) continue;
                    world.SpawnTank(team, new FixVec2(Fix32.FromMilli((int)(wx * 1000f)), Fix32.FromMilli((int)(wz * 1000f))), facing);
                    tSpawned++;
                }
                col++;
            }
            for (int cz = 2; cz < grid.Height - 2 && tSpawned < tCnt; cz += 3)
            {
                for (int cx = 2; cx < grid.Width - 2 && tSpawned < tCnt; cx += 3)
                {
                    int xIdx = blue ? cx : (grid.Width - 1 - cx);
                    if (grid.IsBlocked(xIdx, cz, true)) continue;
                    world.SpawnTank(team, grid.CellCenterWorld(xIdx, cz), facing);
                    tSpawned++;
                }
            }

            // Spawn infantry inside building-free lanes & inside overview camera frustum (holds 10,000+ cleanly)
            float infBaseX = blue ? (iCnt > 2500 ? -205f : -165f) : (tCnt > 0 ? 185f : (iCnt > 2500 ? 178f : 185f));
            float infStep = blue ? 2.4f : 2.4f;
            if (tCnt > 0 && blue) infBaseX = -108f;
            int iRows = 115;
            int iSpawned = 0;
            int iCol = 0;
            while (iSpawned < iCnt && iCol < 400)
            {
                float wx = infBaseX + iCol * infStep;
                if (wx < -225f || wx > 295f) break;
                for (int r = 0; r < iRows && iSpawned < iCnt; r++)
                {
                    float wz = -175f + r * 3.05f + (iCol % 2) * 1.0f;
                    int cx = grid.WorldToCellX(Fix32.FromMilli((int)(wx * 1000f)));
                    int cz = grid.WorldToCellZ(Fix32.FromMilli((int)(wz * 1000f)));
                    if (grid.IsBlocked(cx, cz, false)) continue;
                    world.SpawnUnit(UnitKind.Rifleman, team, new FixVec2(Fix32.FromMilli((int)(wx * 1000f)), Fix32.FromMilli((int)(wz * 1000f))), facing);
                    iSpawned++;
                }
                iCol++;
            }
            for (int cz = 2; cz < grid.Height - 2 && iSpawned < iCnt; cz += 2)
            {
                for (int cx = 2; cx < grid.Width - 2 && iSpawned < iCnt; cx += 2)
                {
                    int xIdx = blue ? cx : (grid.Width - 1 - cx);
                    if (grid.IsBlocked(xIdx, cz, false)) continue;
                    world.SpawnUnit(UnitKind.Rifleman, team, grid.CellCenterWorld(xIdx, cz), facing);
                    iSpawned++;
                }
            }
        }

        int bt = tanksN / 2, rt = tanksN - bt;
        int bi = infN / 2, ri = infN - bi;
        SpawnSide(Team.Blue, bt, bi);
        SpawnSide(Team.Red, rt, ri);
    }

    static void IssueBench9CBattleOrders(SimWorld world, int totalUnits)
    {
        var blueIds = new List<int>(totalUnits / 2);
        var redIds = new List<int>(totalUnits / 2);
        for (int i = 0; i < totalUnits; i++)
        {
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
}
