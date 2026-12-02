using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using Dwd.SimCore;
using Debug = UnityEngine.Debug;

public class Stage9ARtsBootstrap : MonoBehaviour
{
    public const float FixInv = 1f / Fix32.OneRaw;

    [Header("Tank Visual Assets")]
    public Mesh hullMesh;
    public Mesh tracksMesh;
    public Mesh turretMesh;
    public Mesh barrelMesh;
    public Material blueArmorMaterial;
    public Material redArmorMaterial;
    public Material wreckArmorMaterial;
    public Material darkMetalMaterial;
    public Material tracksMaterial;
    public Material headlightMaterial;
    public Material opticsMaterial;
    public Material boreBlackMaterial;
    public Material wreckTracksMaterial;
    public Material unlitFxMaterial;
    public Material groundMarkMaterial;
    public Material trackMarkMaterial;
    public Material bootMarkMaterial;
    public string[] hullSubmeshRoles;
    public string[] tracksSubmeshRoles;
    public string[] turretSubmeshRoles;
    public string[] barrelSubmeshRoles;
    [Header("Tank LOD1 Assets (9B)")]
    public Mesh hullMeshLod1;
    public Mesh tracksMeshLod1;
    public Mesh turretMeshLod1;
    public Mesh barrelMeshLod1;
    public string[] hullSubmeshRolesLod1;
    public string[] tracksSubmeshRolesLod1;
    public string[] turretSubmeshRolesLod1;
    public string[] barrelSubmeshRolesLod1;
    public Vector3 turretLocalPos = new Vector3(0f, 1.56f, -0.22f);
    public Vector3 barrelLocalPos = new Vector3(0f, 0.28f, -1.36f);
    public Vector3 muzzleLocalOffset = new Vector3(0f, 0f, -5.48f);

    [Header("Scene References")]
    public Stage8Controller stage8Controller;
    public Stage9ACameraController cameraController;
    public Stage9AInputController inputController;
    public Stage9AVfxController vfxController;
    public Stage9ADebugOverlay debugOverlay;
    public Stage9AInfantrySquads infantrySquads;

    public SimMapGrid MapGrid { get; private set; }
    public SimWorld World { get; private set; }
    public bool IsInitialized { get; private set; }
    public bool IsAutomatedMode { get; private set; }
    public float LastSimStepMs { get; private set; }
    public double AvgSimStepMs { get; private set; }
    public readonly List<double> SimStepSamplesMs = new List<double>(2048);

    public readonly HashSet<int> SelectedUnitIds = new HashSet<int>();
    public readonly List<TankVisual> TankVisuals = new List<TankVisual>();
    public readonly List<Stage9AInfantrySquads.BikeVisual> BikeVisuals = new List<Stage9AInfantrySquads.BikeVisual>();
    public int CoverBlocksCount { get; private set; }
    public Stage9AGroundMarks GroundMarks { get; private set; }
    public Stage9ACraterTerrain CraterTerrain { get; private set; }
    public Stage9FCityDistrict CityDistrict { get; set; }
    GameObject bikeJumpRampGo;
    byte[] cleanMapGridCells;
    readonly List<Rect> armyDeployExclusionRects = new List<Rect>(4);
    readonly List<Vector2> initialUnitExclusionPts = new List<Vector2>(256);
    readonly List<Vector2> liveUnitExclusionPts = new List<Vector2>(256);
    int cityTargetCount = 110;
    uint cityRandomNonce = 1u;
    static Stage9ARtsBootstrap activeInstance;
    public int GroundMarksEmitted => GroundMarks != null ? GroundMarks.EmittedCount : 0;
    public int RoadMarksSkipped => GroundMarks != null ? GroundMarks.RoadSkippedCount : 0;
    public FixVec2 LastMoveOrderPos { get; private set; }
    public bool HasLastMoveOrder { get; private set; }
    public bool AutoBattleEnabled { get; private set; }
    public bool HeadlightsEnabled { get; private set; } = true;
    public Team LocalPlayerTeam { get; set; } = Team.Blue;
    public Stage9DLockstepController LockstepController { get; set; }
    public bool IsLockstepActive => LockstepController != null && LockstepController.IsActive;
    public Stage10AMultiMapController MultiMapController { get; set; }
    public bool IsMultiMapActive => MultiMapController != null && MultiMapController.IsActive;
    public Stage10BLlmController LlmController { get; set; }
    public bool IsLlmDirectorActive => LlmController != null && LlmController.IsActive;
    public bool IsLlmArenaActive => LlmController != null && LlmController.IsArenaActive;
    public bool IsLlmTextInputFocused => LlmController != null && LlmController.IsTextInputFocused;
    public Stage11PhysicsLabController PhysicsLabController { get; set; }
    public bool IsPhysicsLabActive => PhysicsLabController != null && PhysicsLabController.IsActive;
    public Stage12OceanLabController OceanLabController { get; set; }
    public bool IsOceanLabActive => OceanLabController != null && OceanLabController.IsActive;
    public Stage13PaintLabController PaintLabController { get; set; }
    public bool IsPaintLabActive => PaintLabController != null && PaintLabController.IsActive;
    public Stage14DestructLabController DestructLabController { get; set; }
    public bool IsDestructLabActive => DestructLabController != null && DestructLabController.IsActive;
    public Stage15ModLabController ModLabController { get; set; }
    public bool IsModLabActive => ModLabController != null && ModLabController.IsActive;
    public Stage16AudioLabController AudioLabController { get; set; }
    public bool IsAudioLabActive => AudioLabController != null && AudioLabController.IsActive;
    int lastAutoBattleIssueTick = -100;
    byte[] cachedGridBytes;
    string cachedTapeJson;

    Rect GetLightsButtonRect() => new Rect(Screen.width - 252f, 10f, 128f, 30f);
    Rect GetResetButtonRect() => new Rect(Screen.width - 116f, 10f, 104f, 30f);
    Rect GetCityRebuildButtonRect() => new Rect(Screen.width - 252f, 46f, 128f, 28f);
    Rect GetCityDensityButtonRect() => new Rect(Screen.width - 116f, 46f, 104f, 28f);
    Rect GetLanButtonRect() => new Rect(Screen.width - 252f, 78f, 240f, 28f);
    Rect GetMultiMapButtonRect() => new Rect(Screen.width - 252f, 110f, 240f, 28f);
    Rect GetLlmButtonRect() => new Rect(Screen.width - 252f, 142f, 240f, 28f);
    Rect GetPhysLabButtonRect() => new Rect(Screen.width - 252f, 174f, 240f, 28f);
    Rect GetOceanLabButtonRect() => new Rect(Screen.width - 252f, 206f, 240f, 28f);
    Rect GetPaintLabButtonRect() => new Rect(Screen.width - 252f, 238f, 240f, 28f);
    Rect GetDestructLabButtonRect() => new Rect(Screen.width - 252f, 270f, 240f, 28f);
    Rect GetModLabButtonRect() => new Rect(Screen.width - 252f, 302f, 240f, 28f);
    Rect GetAudioLabButtonRect() => new Rect(Screen.width - 252f, 334f, 240f, 28f);

    float simAccumulator;
    const float FixedSimDt = 0.05f; // 20 Hz
    readonly List<SimEvent> eventBuffer = new List<SimEvent>(128);
    readonly Stopwatch stepStopwatch = new Stopwatch();
    double simMsAccum;
    int simStepCount;
    float fpsAccumTime;
    int fpsAccumFrames;
    float smoothedFps = 60f;
    float smoothedFrameMs = 16.6f;
    float low1Fps = 60f;
    float traceAccumTime;
    float traceElapsedSec;
    float traceMaxDt;
    int traceFrames;
    string fpsTracePath;
    bool fpsTraceHeaderWritten;

    public void ToggleVSync()
    {
        QualitySettings.vSyncCount = QualitySettings.vSyncCount > 0 ? 0 : 1;
        Application.targetFrameRate = -1;
    }

    static Texture2D whiteTex;
    static Mesh tankContactShadowMesh;

    public class TankVisual
    {
        public int UnitId;
        public Team Team;
        public UnitKind Kind;
        public Stage9AInfantrySquads.SoldierVisual Soldier;
        public GameObject Root;
        public Transform HullPivot;
        public Transform TurretPivot;
        public Transform BarrelPivot;
        public MeshRenderer[] ArmorRenderers;
        public MeshRenderer TracksRenderer;
        public Light[] HeadlightSpots;
        public float[] HeadlightIntensities;
        public LineRenderer SelectionRing;
        public Collider PickCollider;
        public bool WasAlive = true;
        public bool IsBurnWreck;
        public float BurnAge;
        public MaterialPropertyBlock BurnMpb;
        public Vector3 GroundPos;
        public Quaternion GroundTilt = Quaternion.identity;
        public float PitchDeg;
        public float PitchVel;
        public float LastTrackDist;
        public float MarkTrackDist;
        public float DustCooldown;
        public float WakeCooldown;
        public Transform[] DroneRotors;
        public Vector3 DroneWorldPos;
        public float DroneCrashVelY;
        public bool HasVisPose;
        public Vector2 VisXZ;
        public float VisYawDeg;
        public readonly Stage9AGroundMarks.TrackRibbonState TrackRibbon = new Stage9AGroundMarks.TrackRibbonState(4);
    }

    public static float ToFloat(Fix32 v) => v.Raw * FixInv;
    public static Vector3 ToWorldPos(FixVec2 p, float y = 0f) => new Vector3(p.X.Raw * FixInv, y, p.Z.Raw * FixInv);
    public static float SimAngleToUnityYaw(Fix32 rad) => -90f - (rad.Raw * FixInv) * Mathf.Rad2Deg;

    void Awake()
    {
        activeInstance = this;
        LockstepController = GetComponent<Stage9DLockstepController>() ?? gameObject.AddComponent<Stage9DLockstepController>();
        LockstepController.bootstrap = this;
        MultiMapController = GetComponent<Stage10AMultiMapController>() ?? gameObject.AddComponent<Stage10AMultiMapController>();
        MultiMapController.bootstrap = this;
        LlmController = GetComponent<Stage10BLlmController>() ?? gameObject.AddComponent<Stage10BLlmController>();
        LlmController.bootstrap = this;
        PhysicsLabController = GetComponent<Stage11PhysicsLabController>() ?? gameObject.AddComponent<Stage11PhysicsLabController>();
        PhysicsLabController.bootstrap = this;
        OceanLabController = GetComponent<Stage12OceanLabController>() ?? gameObject.AddComponent<Stage12OceanLabController>();
        OceanLabController.bootstrap = this;
        PaintLabController = GetComponent<Stage13PaintLabController>() ?? gameObject.AddComponent<Stage13PaintLabController>();
        PaintLabController.bootstrap = this;
        DestructLabController = GetComponent<Stage14DestructLabController>() ?? gameObject.AddComponent<Stage14DestructLabController>();
        DestructLabController.bootstrap = this;
        ModLabController = GetComponent<Stage15ModLabController>() ?? gameObject.AddComponent<Stage15ModLabController>();
        ModLabController.bootstrap = this;
        AudioLabController = GetComponent<Stage16AudioLabController>() ?? gameObject.AddComponent<Stage16AudioLabController>();
        AudioLabController.bootstrap = this;
        IsAutomatedMode = HasAutomatedArgs();
        if (!IsAutomatedMode && !Application.isBatchMode)
        {
            // Interactive mode: VSync ON to prevent screen tearing (lesson from 8A-1F)
            QualitySettings.vSyncCount = 1;
            Application.targetFrameRate = -1;
            int maxW = Mathf.Max(1280, Display.main.systemWidth - 120);
            int maxH = Mathf.Max(720, Display.main.systemHeight - 100);
            int w = Mathf.Min(1600, maxW);
            int h = Mathf.RoundToInt(w * 9f / 16f);
            if (h > maxH) { h = maxH; w = Mathf.RoundToInt(h * 16f / 9f); }
            Screen.SetResolution(w, h, FullScreenMode.Windowed);
        }
    }

    static bool HasAutomatedArgs()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--verify-replay", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--bench9a", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--tc-sweep", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--infantry-showcase", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--city-showcase", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--bench9b", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--bench9b-sim", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--bench9c", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--bench9c-sim", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--bench9d-marathon", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--bench9d-lan-auto", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--bench10a-multimap", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--test10a-save-exit", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--test10a-reload-check", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--bench10b-llm", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--bench11-physics", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--bench12-ocean", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--bench13-paint", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--bench14-destruct", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--bench15-mod", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--bench16-audio", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    void Start()
    {
        if (!stage8Controller) stage8Controller = FindFirstObjectByType<Stage8Controller>();
        if (stage8Controller != null)
        {
            stage8Controller.SetState("noon");
            stage8Controller.SetStressTankCount(0);
            stage8Controller.SelectCamera(-1);
            if (stage8Controller.tankRoot != null) stage8Controller.tankRoot.SetActive(false);
        }
        if (cameraController != null && cameraController.cam != null)
        {
            cameraController.cam.gameObject.SetActive(true);
            cameraController.cam.enabled = true;
        }

        if (IsAutomatedMode || HasLanCliArgs() || HasMultiMapCliArgs() || HasLlmCliArgs() || HasPhysicsLabCliArgs() || HasOceanLabCliArgs() || HasPaintLabCliArgs() || HasDestructLabCliArgs() || HasModLabCliArgs() || HasAudioLabCliArgs())
        {
            // BenchmarkRunner, Stage9D..Stage16 controllers drive initialization
            return;
        }

        InitializeMatchFromStreamingAssets();
    }

    static bool HasAudioLabCliArgs()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
            if (string.Equals(args[i], "--audiolab", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    static bool HasModLabCliArgs()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
            if (string.Equals(args[i], "--modlab", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    static bool HasPaintLabCliArgs()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
            if (string.Equals(args[i], "--paintlab", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    static bool HasDestructLabCliArgs()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
            if (string.Equals(args[i], "--destructlab", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    static bool HasOceanLabCliArgs()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
            if (string.Equals(args[i], "--oceanlab", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    static bool HasPhysicsLabCliArgs()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
            if (string.Equals(args[i], "--physlab", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    static bool HasLlmCliArgs()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--llm-arena", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--llm-director", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    static bool HasMultiMapCliArgs()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--multimap", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    static bool HasLanCliArgs()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--lan-host", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--lan-join", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public void InitializeMatchFromStreamingAssets()
    {
        if (cachedGridBytes == null)
        {
            string gridPath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "stage8f_map_grid.bytes");
            cachedGridBytes = File.ReadAllBytes(gridPath);
        }
        if (cachedTapeJson == null)
        {
            string tapePath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "canonical_replay_tape.json");
            cachedTapeJson = File.ReadAllText(tapePath);
        }

        MapGrid = CreateExpandedPlayableGrid(SimMapGrid.LoadFromBytes(cachedGridBytes));
        CommandTape tape = CommandTape.FromJson(cachedTapeJson);
        InitializeFromGridAndUnits(MapGrid, tape, includeInfantry: true, allowWading: true, includeDrones: true);
        if (!IsAutomatedMode && cityTargetCount > 0)
            RebuildCityRandom();
        if (cameraController != null) cameraController.FocusOverview();
    }

    public void ToggleHeadlights() => SetHeadlightsEnabled(!HeadlightsEnabled);

    public void SetHeadlightsEnabled(bool on)
    {
        HeadlightsEnabled = on;
        if (headlightMaterial != null && headlightMaterial.HasProperty("_EmissiveStrength"))
            headlightMaterial.SetFloat("_EmissiveStrength", on ? 1.25f : 0f);
        infantrySquads?.SetHeadlightsEnabled(on);
        UpdateActiveHeadlights(true);
    }

    readonly List<(float distSq, int idx)> headlightCandidates = new List<(float distSq, int idx)>(128);
    float headlightCullAccum;

    public void UpdateActiveHeadlights(bool force = false)
    {
        const int MaxActiveLitTanks = 36;
        const float MaxDistSq = 185f * 185f;
        if (!force)
        {
            if (headlightCullAccum < 0.12f) return;
        }
        headlightCullAccum = 0f;

        if (!HeadlightsEnabled)
        {
            for (int i = 0; i < TankVisuals.Count; i++)
            {
                var tv = TankVisuals[i];
                if (tv.Kind == UnitKind.Tank && tv.HeadlightSpots != null)
                {
                    for (int h = 0; h < tv.HeadlightSpots.Length; h++)
                    {
                        var sp = tv.HeadlightSpots[h];
                        if (sp != null) { sp.enabled = false; sp.intensity = 0f; }
                    }
                }
            }
            return;
        }

        Camera activeCam = Camera.main;
        Vector3 camPos = activeCam != null ? activeCam.transform.position : Vector3.zero;
        bool hasCam = activeCam != null;

        headlightCandidates.Clear();
        for (int i = 0; i < TankVisuals.Count; i++)
        {
            var tv = TankVisuals[i];
            if (tv.Kind != UnitKind.Tank || tv.HeadlightSpots == null) continue;
            if (!tv.WasAlive)
            {
                for (int h = 0; h < tv.HeadlightSpots.Length; h++)
                {
                    var sp = tv.HeadlightSpots[h];
                    if (sp != null) { sp.enabled = false; sp.intensity = 0f; }
                }
                continue;
            }
            float d2 = hasCam ? (tv.GroundPos - camPos).sqrMagnitude : i;
            if (hasCam && d2 > MaxDistSq)
            {
                for (int h = 0; h < tv.HeadlightSpots.Length; h++)
                {
                    var sp = tv.HeadlightSpots[h];
                    if (sp != null) { sp.enabled = false; sp.intensity = 0f; }
                }
                continue;
            }
            headlightCandidates.Add((d2, i));
        }

        headlightCandidates.Sort((a, b) => a.distSq.CompareTo(b.distSq));
        for (int c = 0; c < headlightCandidates.Count; c++)
        {
            var tv = TankVisuals[headlightCandidates[c].idx];
            bool enable = c < MaxActiveLitTanks;
            for (int h = 0; h < tv.HeadlightSpots.Length; h++)
            {
                var sp = tv.HeadlightSpots[h];
                if (sp == null) continue;
                sp.enabled = enable;
                sp.intensity = enable && tv.HeadlightIntensities != null && h < tv.HeadlightIntensities.Length
                    ? tv.HeadlightIntensities[h]
                    : 0f;
            }
        }
    }

    public void ResetMatch()
    {
        if (IsLockstepActive) return;
        AutoBattleEnabled = false;
        HasLastMoveOrder = false;
        lastAutoBattleIssueTick = -100;
        vfxController?.ResetAll();
        InitializeMatchFromStreamingAssets();
    }

    public void RebuildCityRandom()
    {
        if (IsLockstepActive) return;
        cityRandomNonce++;
        uint seed = (uint)(Environment.TickCount ^ Guid.NewGuid().GetHashCode() ^ (int)(cityRandomNonce * 2654435761u));
        if (seed == 0u) seed = 104729u;
        RebuildCityWithSeed(seed, cityTargetCount > 0 ? cityTargetCount : 48);
    }

    public void RebuildCityWithSeed(uint seed, int count)
    {
        if (MapGrid == null || World == null) return;
        if (CityDistrict == null) CityDistrict = new Stage9FCityDistrict();
        if (cleanMapGridCells == null || cleanMapGridCells.Length != MapGrid.StaticFlags.Length)
            cleanMapGridCells = (byte[])MapGrid.StaticFlags.Clone();

        cityTargetCount = count;
        if (count <= 0)
        {
            CityDistrict.Clear(MapGrid, cleanMapGridCells);
        }
        else
        {
            liveUnitExclusionPts.Clear();
            liveUnitExclusionPts.AddRange(initialUnitExclusionPts);
            for (int i = 0; i < World.TankCount; i++)
            {
                if (World.Tanks[i].Alive == 0 || World.Tanks[i].Kind == UnitKind.Drone) continue;
                liveUnitExclusionPts.Add(new Vector2(ToFloat(World.Tanks[i].Pos.X), ToFloat(World.Tanks[i].Pos.Z)));
            }
            for (int i = 0; i < World.BikeCount; i++)
            {
                liveUnitExclusionPts.Add(new Vector2(ToFloat(World.Bikes[i].Pos.X), ToFloat(World.Bikes[i].Pos.Z)));
            }
            CityDistrict.BuildDistrict(seed, count, SampleBaseTerrainY, MapGrid, cleanMapGridCells, null, armyDeployExclusionRects, liveUnitExclusionPts);
        }

        World.FlowFields.Clear();
        // Relocate any live ground units caught inside newly generated buildings onto nearest open street cell
        for (int i = 0; i < World.TankCount; i++)
        {
            ref TankState u = ref World.Tanks[i];
            if (u.Alive == 0 || u.Kind == UnitKind.Drone) continue;
            int cx = MapGrid.WorldToCellX(u.Pos.X);
            int cz = MapGrid.WorldToCellZ(u.Pos.Z);
            if (!MapGrid.InBounds(cx, cz) || MapGrid.IsBlocked(cx, cz, u.Kind == UnitKind.Tank && World.Config.AllowTankWading))
            {
                if (MapGrid.FindNearestWalkableCell(cx, cz, 24, out int nx, out int nz))
                {
                    FixVec2 safePos = MapGrid.CellCenterWorld(nx, nz);
                    u.Pos = safePos;
                    u.HomePos = safePos;
                    u.OrderType = OrderType.None;
                    World.CurrTankSnapshots[i].Pos = safePos;
                    World.PrevTankSnapshots[i].Pos = safePos;
                }
            }
        }
        SyncVisuals(1f, 0f);
    }

    public static SimMapGrid CreateExpandedPlayableGrid(SimMapGrid rawGrid)
    {
        const int addW = 20, addE = 110, addS = 40, addN = 40;
        var exp = rawGrid.CreateExpandedCopy(addW, addE, addS, addN);
        int innerMinX = addW, innerMaxX = addW + rawGrid.Width;
        int innerMinZ = addS, innerMaxZ = addS + rawGrid.Height;

        for (int cz = 0; cz < exp.Height; cz++)
        {
            for (int cx = 0; cx < exp.Width; cx++)
            {
                if (cx > innerMinX && cx < innerMaxX - 1 && cz > innerMinZ && cz < innerMaxZ - 1)
                    continue;
                int idx = cz * exp.Width + cx;
                exp.StaticFlags[idx] = (byte)(exp.StaticFlags[idx] & ~(SimMapGrid.FlagBlockMove | SimMapGrid.FlagBlockSight | SimMapGrid.FlagInflatedMove));
                if (cx == 0 || cx == exp.Width - 1 || cz == 0 || cz == exp.Height - 1)
                {
                    exp.StaticFlags[idx] |= SimMapGrid.FlagSolidObstacle;
                    continue;
                }
                FixVec2 wp = exp.CellCenterWorld(cx, cz);
                float wx = wp.X.Raw / 65536f;
                float wz = wp.Z.Raw / 65536f;
                float y0 = SampleBaseTerrainY(wx, wz);
                float yX = SampleBaseTerrainY(wx + 2f, wz);
                float yZ = SampleBaseTerrainY(wx, wz + 2f);
                if (y0 > 10.5f || y0 < -1.2f || Mathf.Abs(yX - y0) > 1.8f || Mathf.Abs(yZ - y0) > 1.8f)
                    exp.StaticFlags[idx] |= SimMapGrid.FlagSolidObstacle;
            }
        }
        exp.BakeStaticClearance(Fix32.FromMilli(3500));
        return exp;
    }

    public void CycleCityDensity()
    {
        if (cityTargetCount == 0) cityTargetCount = 50;
        else if (cityTargetCount <= 50) cityTargetCount = 110;
        else if (cityTargetCount <= 110) cityTargetCount = 180;
        else if (cityTargetCount <= 180) cityTargetCount = 260;
        else cityTargetCount = 0;

        if (cityTargetCount == 0)
            RebuildCityWithSeed(0u, 0);
        else
            RebuildCityRandom();
    }

    public bool IsPointerOverHud(Vector2 inputSystemScreenPos)
    {
        if (IsAutomatedMode) return false;
        Vector2 guiPt = new Vector2(inputSystemScreenPos.x, Screen.height - inputSystemScreenPos.y);
        if (IsMultiMapActive)
            return (MultiMapController != null && MultiMapController.IsPointerOverGui(guiPt))
                || (IsLlmDirectorActive && LlmController.IsPointerOverGui(guiPt));
        if (IsLlmArenaActive)
            return LlmController.IsPointerOverGui(guiPt);
        if (IsPhysicsLabActive)
            return PhysicsLabController.IsPointerOverGui(guiPt);
        if (IsOceanLabActive)
            return OceanLabController.IsPointerOverGui(guiPt);
        if (IsPaintLabActive)
            return PaintLabController.IsPointerOverGui(guiPt);
        if (IsDestructLabActive)
            return DestructLabController.IsPointerOverGui(guiPt);
        if (IsModLabActive)
            return ModLabController.IsPointerOverGui(guiPt);
        if (IsAudioLabActive)
            return AudioLabController.IsPointerOverGui(guiPt);
        if (debugOverlay != null && !debugOverlay.showHud) return false;
        return GetLightsButtonRect().Contains(guiPt)
            || GetResetButtonRect().Contains(guiPt)
            || GetCityRebuildButtonRect().Contains(guiPt)
            || GetCityDensityButtonRect().Contains(guiPt)
            || GetLanButtonRect().Contains(guiPt)
            || GetMultiMapButtonRect().Contains(guiPt)
            || GetLlmButtonRect().Contains(guiPt)
            || GetPhysLabButtonRect().Contains(guiPt)
            || GetOceanLabButtonRect().Contains(guiPt)
            || GetPaintLabButtonRect().Contains(guiPt)
            || GetDestructLabButtonRect().Contains(guiPt)
            || GetModLabButtonRect().Contains(guiPt)
            || GetAudioLabButtonRect().Contains(guiPt)
            || (IsLlmDirectorActive && LlmController.IsPointerOverGui(guiPt))
            || (LockstepController != null && LockstepController.IsPointerOverLanGui(guiPt));
    }

    public void InitializeFromGridAndUnits(SimMapGrid grid, CommandTape tape, bool includeInfantry = false, bool allowWading = false, bool includeDrones = false)
    {
        MapGrid = grid;
        MapGrid.ClearDynamic();
        cleanMapGridCells = (byte[])MapGrid.StaticFlags.Clone();
        CityDistrict?.Clear();
        var cfg = SimConfig.CreateDefault();
        cfg.AllowTankWading = allowWading;
        World = new SimWorld(MapGrid, cfg, tape.Seed);
        for (int i = 0; i < tape.Units.Count; i++)
        {
            var u = tape.Units[i];
            World.SpawnTank(u.Team, new FixVec2(Fix32.FromRaw(u.PosXRaw), Fix32.FromRaw(u.PosZRaw)), Fix32.FromRaw(u.FacingRaw));
        }
        if (includeInfantry)
        {
            EnsureBikeJumpRamp();
            World.GroundHeightSampler = (fx, fz) => Fix32.FromMilli(Mathf.RoundToInt(SampleTerrainY(fx.Raw / 65536f, fz.Raw / 65536f) * 1000f));
            World.SpawnCombinedArmsInfantry();
        }
        if (includeDrones)
            World.SpawnDefaultDrones();

        CaptureArmyDeploymentZones();
        ClearVisuals();
        BuildAllTankVisuals();
        IsInitialized = true;
    }

    public void InitializeCustomMatch(SimMapGrid grid, uint seed, Action<SimWorld> populate, bool allowWading = false)
    {
        MapGrid = grid;
        MapGrid.ClearDynamic();
        cleanMapGridCells = (byte[])MapGrid.StaticFlags.Clone();
        CityDistrict?.Clear();
        var cfg = SimConfig.CreateDefault();
        cfg.AllowTankWading = allowWading;
        World = new SimWorld(MapGrid, cfg, seed);
        populate?.Invoke(World);
        CaptureArmyDeploymentZones();
        ClearVisuals();
        BuildAllTankVisuals();
        IsInitialized = true;
    }

    public void InitializeLockstepWorld(SimMapGrid grid, SimConfig cfg, uint seed, int maxTanks, int maxProjectiles, Action<SimWorld> populate, Team localTeam)
    {
        LocalPlayerTeam = localTeam;
        MapGrid = grid;
        MapGrid.ClearDynamic();
        cleanMapGridCells = (byte[])MapGrid.StaticFlags.Clone();
        World = new SimWorld(MapGrid, cfg, seed, maxTanks, maxProjectiles);
        World.GroundHeightSampler = MapGrid.SampleFixedHeight;
        populate?.Invoke(World);
        CaptureArmyDeploymentZones();
        ClearVisuals();
        BuildAllTankVisuals();
        IsInitialized = true;
    }

    public void AttachExternalWorld(SimWorld world, SimMapGrid grid, Team localTeam = Team.Blue)
    {
        LocalPlayerTeam = localTeam;
        MapGrid = grid;
        cleanMapGridCells = (byte[])MapGrid.StaticFlags.Clone();
        World = world;
        World.GroundHeightSampler = MapGrid.SampleFixedHeight;
        CaptureArmyDeploymentZones();
        ClearVisuals();
        EnsureGroundMarks();
        for (int c = 0; c < World.CraterCount; c++)
        {
            SimCrater cr = World.Craters[c];
            CraterTerrain?.ApplyNewCrater(cr, World.Craters, World.CraterCount, SampleBaseTerrainY);
        }
        BuildAllTankVisuals();
        IsInitialized = true;
    }

    public void RefreshTankVisualsForNewUnits()
    {
        if (World == null) return;
        var container = GameObject.Find("Stage9A_Units");
        if (container == null) container = new GameObject("Stage9A_Units");
        int maxIdx = -1;
        for (int i = 0; i < TankVisuals.Count; i++)
            if (TankVisuals[i].UnitId > maxIdx) maxIdx = TankVisuals[i].UnitId;

        for (int i = maxIdx + 1; i < World.TankCount; i++)
        {
            ref readonly TankState t = ref World.Tanks[i];
            if (t.Kind == UnitKind.Tank)
            {
                TankVisual tv = CreateTankVisual(i, t.Team, container.transform);
                tv.MarkTrackDist = ToFloat(World.CurrTankSnapshots[i].TrackDist);
                tv.LastTrackDist = tv.MarkTrackDist;
                TankVisuals.Add(tv);
                ApplyTankPose(tv, World.CurrTankSnapshots[i], World.CurrTankSnapshots[i], 1f, 0f);
            }
        }
    }

    void CaptureArmyDeploymentZones()
    {
        armyDeployExclusionRects.Clear();
        initialUnitExclusionPts.Clear();
        if (World == null) return;

        bool hasBlue = false, hasRed = false;
        float bMinX = float.MaxValue, bMaxX = float.MinValue, bMinZ = float.MaxValue, bMaxZ = float.MinValue;
        float rMinX = float.MaxValue, rMaxX = float.MinValue, rMinZ = float.MaxValue, rMaxZ = float.MinValue;

        for (int i = 0; i < World.TankCount; i++)
        {
            ref readonly TankState u = ref World.Tanks[i];
            if (u.Kind == UnitKind.Drone) continue;
            float x = ToFloat(u.Pos.X), z = ToFloat(u.Pos.Z);
            initialUnitExclusionPts.Add(new Vector2(x, z));

            if (u.Kind != UnitKind.Tank) continue;
            if (u.Team == Team.Blue)
            {
                hasBlue = true;
                if (x < bMinX) bMinX = x; if (x > bMaxX) bMaxX = x;
                if (z < bMinZ) bMinZ = z; if (z > bMaxZ) bMaxZ = z;
            }
            else
            {
                hasRed = true;
                if (x < rMinX) rMinX = x; if (x > rMaxX) rMaxX = x;
                if (z < rMinZ) rMinZ = z; if (z > rMaxZ) rMaxZ = z;
            }
        }
        for (int i = 0; i < World.BikeCount; i++)
        {
            float x = ToFloat(World.Bikes[i].Pos.X), z = ToFloat(World.Bikes[i].Pos.Z);
            initialUnitExclusionPts.Add(new Vector2(x, z));
        }

        const float pad = 8.0f;
        if (hasBlue)
            armyDeployExclusionRects.Add(Rect.MinMaxRect(bMinX - pad, bMinZ - pad, bMaxX + pad, bMaxZ + pad));
        if (hasRed)
            armyDeployExclusionRects.Add(Rect.MinMaxRect(rMinX - pad, rMinZ - pad, rMaxX + pad, rMaxZ + pad));
    }

    void EnsureGroundMarks()
    {
        if (CraterTerrain == null)
        {
            CraterTerrain = new Stage9ACraterTerrain();
            CraterTerrain.Initialize();
        }
        if (GroundMarks == null)
        {
            var gmGo = new GameObject("Stage9A_GroundMarks");
            gmGo.transform.SetParent(transform, false);
            GroundMarks = gmGo.AddComponent<Stage9AGroundMarks>();
            GroundMarks.Initialize(trackMarkMaterial != null ? trackMarkMaterial : groundMarkMaterial, bootMarkMaterial);
        }
    }

    void ClearVisuals()
    {
        CraterTerrain?.ResetAll();
        infantrySquads?.Clear();
        GroundMarks?.Clear();
        for (int i = 0; i < TankVisuals.Count; i++)
        {
            if (TankVisuals[i].Root != null) Destroy(TankVisuals[i].Root);
        }
        TankVisuals.Clear();
        BikeVisuals.Clear();
        SelectedUnitIds.Clear();
        CoverBlocksCount = 0;
        simAccumulator = 0f;
        SimStepSamplesMs.Clear();
        simMsAccum = 0;
        simStepCount = 0;
        LastSimStepMs = 0f;
        AvgSimStepMs = 0;
    }

    void BuildAllTankVisuals()
    {
        var container = GameObject.Find("Stage9A_Units");
        if (container == null) container = new GameObject("Stage9A_Units");

        EnsureGroundMarks();
        infantrySquads?.SetPresentationHooks(GroundMarks, vfxController);
        infantrySquads?.BuildCoverBoulders();

        for (int i = 0; i < World.TankCount; i++)
        {
            ref readonly TankState t = ref World.Tanks[i];
            if (t.Kind == UnitKind.Tank)
            {
                TankVisual tv = CreateTankVisual(i, t.Team, container.transform);
                tv.MarkTrackDist = ToFloat(World.CurrTankSnapshots[i].TrackDist);
                tv.LastTrackDist = tv.MarkTrackDist;
                TankVisuals.Add(tv);
                ApplyTankPose(tv, World.CurrTankSnapshots[i], World.CurrTankSnapshots[i], 1f, 0f);
                if (t.Alive == 0)
                {
                    tv.BurnAge = 6.5f;
                    ApplyTankBurnMpb(tv, 0.95f, 0f);
                }
            }
            else if (t.Kind == UnitKind.Drone)
            {
                TankVisual tv = CreateDroneVisual(i, t.Team, container.transform);
                TankVisuals.Add(tv);
                ApplyTankPose(tv, World.CurrTankSnapshots[i], World.CurrTankSnapshots[i], 1f, 0f);
                if (t.Alive == 0 && tv.Root != null)
                {
                    tv.Root.SetActive(false);
                }
            }
            else if (infantrySquads != null)
            {
                var sv = infantrySquads.CreateSoldierVisual(i, t.Kind, t.Team, container.transform);
                var tv = new TankVisual
                {
                    UnitId = i,
                    Team = t.Team,
                    Kind = t.Kind,
                    Soldier = sv,
                    Root = sv != null ? sv.Root : new GameObject($"Soldier_{i}"),
                    SelectionRing = sv?.SelectionRing,
                    PickCollider = sv?.PickCollider,
                    WasAlive = true
                };
                TankVisuals.Add(tv);
                ApplyTankPose(tv, World.CurrTankSnapshots[i], World.CurrTankSnapshots[i], 1f, 0f);
            }
        }

        if (infantrySquads != null)
        {
            for (int i = 0; i < World.BikeCount; i++)
            {
                var bv = infantrySquads.CreateBikeVisual(i, container.transform);
                if (bv != null)
                {
                    bv.MarkWheelDist = ToFloat(World.CurrBikeSnapshots[i].WheelDist);
                    bv.LastWheelDist = bv.MarkWheelDist;
                    BikeVisuals.Add(bv);
                    infantrySquads.UpdateBikeVisual(bv, World.CurrBikeSnapshots[i], World.CurrBikeSnapshots[i], 1f, 0f);
                }
            }
        }
        SetHeadlightsEnabled(HeadlightsEnabled);
    }

    TankVisual CreateTankVisual(int unitId, Team team, Transform parent)
    {
        var root = new GameObject($"Tank_{team}_{unitId:D2}");
        root.transform.SetParent(parent, false);
        root.layer = Stage8Layers.Solid;

        var hullPivot = new GameObject("HullPivot").transform;
        hullPivot.SetParent(root.transform, false);

        Material armorMat = team == Team.Blue ? blueArmorMaterial : redArmorMaterial;
        var armorRenderers = new List<MeshRenderer>(3);

        // Tracks
        var tracksGo = CreatePart("Tracks", hullPivot, tracksMesh, BuildPartMaterials(tracksSubmeshRoles, tracksMaterial, true), Vector3.zero, Quaternion.identity);
        var tracksMr = tracksGo.GetComponent<MeshRenderer>();

        // Hull
        var hullGo = CreatePart("Hull", hullPivot, hullMesh, BuildPartMaterials(hullSubmeshRoles, armorMat, false), Vector3.zero, Quaternion.identity);
        armorRenderers.Add(hullGo.GetComponent<MeshRenderer>());

        // Turret
        var turretPivot = new GameObject("TurretPivot").transform;
        turretPivot.SetParent(hullPivot, false);
        turretPivot.localPosition = turretLocalPos;
        var turretGo = CreatePart("Turret", turretPivot, turretMesh, BuildPartMaterials(turretSubmeshRoles, armorMat, false), Vector3.zero, Quaternion.identity);
        armorRenderers.Add(turretGo.GetComponent<MeshRenderer>());

        // Barrel (local offset matches GLB Tank_Barrel under Tank_Turret, facing -Z)
        var barrelPivot = new GameObject("BarrelPivot").transform;
        barrelPivot.SetParent(turretPivot, false);
        barrelPivot.localPosition = barrelLocalPos;
        barrelPivot.localRotation = Quaternion.Euler(1.5f, 0f, 0f);
        var barrelGo = CreatePart("Barrel", barrelPivot, barrelMesh, BuildPartMaterials(barrelSubmeshRoles, armorMat, false), Vector3.zero, Quaternion.identity);
        armorRenderers.Add(barrelGo.GetComponent<MeshRenderer>());

        // 5-patch low-poly Contact AO shadow under hull + 4 tracks
        if (tankContactShadowMesh == null)
        {
            tankContactShadowMesh = Stage9AGroundMarks.CreateContactShadowMesh(
                "TankContactAO",
                new Stage9AGroundMarks.ShadowRectSpec(0f, 0f, 0.95f, 2.25f, 1.65f, 2.85f, 0.42f),
                new Stage9AGroundMarks.ShadowRectSpec(-1.43f, 0f, 0.22f, 2.45f, 0.38f, 2.85f, 0.52f),
                new Stage9AGroundMarks.ShadowRectSpec(-0.69f, 0f, 0.22f, 2.45f, 0.38f, 2.85f, 0.52f),
                new Stage9AGroundMarks.ShadowRectSpec( 0.69f, 0f, 0.22f, 2.45f, 0.38f, 2.85f, 0.52f),
                new Stage9AGroundMarks.ShadowRectSpec( 1.43f, 0f, 0.22f, 2.45f, 0.38f, 2.85f, 0.52f));
        }
        var aoGo = new GameObject("ContactAO");
        aoGo.transform.SetParent(hullPivot, false);
        aoGo.transform.localPosition = new Vector3(0f, 0.032f, 0f);
        var aoMf = aoGo.AddComponent<MeshFilter>();
        aoMf.sharedMesh = tankContactShadowMesh;
        var aoMr = aoGo.AddComponent<MeshRenderer>();
        aoMr.shadowCastingMode = ShadowCastingMode.Off;
        aoMr.receiveShadows = false;
        aoMr.sharedMaterial = groundMarkMaterial != null
            ? groundMarkMaterial
            : new Material(Shader.Find("Universal Render Pipeline/Particles/Unlit") ?? Shader.Find("Sprites/Default"));

        // Selection ring (FX layer excluded from planar reflection + renderQueue > water so never refracted)
        var ringGo = new GameObject("SelectionRing");
        ringGo.layer = Stage8Layers.FX;
        ringGo.transform.SetParent(root.transform, false);
        var lr = ringGo.AddComponent<LineRenderer>();
        lr.useWorldSpace = false;
        lr.loop = true;
        lr.widthMultiplier = 0.24f;
        lr.positionCount = 32;
        lr.shadowCastingMode = ShadowCastingMode.Off;
        lr.receiveShadows = false;
        var ringMat = unlitFxMaterial != null
            ? new Material(unlitFxMaterial)
            : new Material(Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default"));
        ringMat.color = new Color(0.22f, 1f, 0.38f, 0.95f);
        ringMat.renderQueue = 3150;
        lr.material = ringMat;
        for (int s = 0; s < 32; s++)
        {
            float ang = s * Mathf.PI * 2f / 32f;
            lr.SetPosition(s, new Vector3(Mathf.Cos(ang) * 3.35f, 0.32f, Mathf.Sin(ang) * 3.35f));
        }
        lr.enabled = false;

        // Pick collider
        var box = root.AddComponent<BoxCollider>();
        box.center = new Vector3(0f, 1.35f, 0f);
        box.size = new Vector3(3.9f, 2.8f, 6.8f);

        // Forward 4 conical headlights matching Object 279's 4 headlight drums (Tank faces -Z locally)
        float[] hlXs = { -1.045f, -0.755f, 0.755f, 1.045f };
        float[] hlYaws = { -9.0f, -2.5f, 2.5f, 9.0f };
        float[] hlPitches = { 16.0f, 10.5f, 10.5f, 16.0f };
        float[] hlRanges = { 34f, 52f, 52f, 34f };
        float[] hlIntensities = { 115f, 155f, 155f, 115f };
        var hlSpots = new Light[4];
        for (int h = 0; h < 4; h++)
        {
            var hlGo = new GameObject($"HeadlightSpot_{h}");
            hlGo.transform.SetParent(hullPivot, false);
            hlGo.transform.localPosition = new Vector3(hlXs[h], 1.47f, -2.58f);
            float yawRad = hlYaws[h] * Mathf.Deg2Rad;
            float pitchRad = hlPitches[h] * Mathf.Deg2Rad;
            float cosP = Mathf.Cos(pitchRad);
            Vector3 dir = new Vector3(Mathf.Sin(yawRad) * cosP, -Mathf.Sin(pitchRad), -Mathf.Cos(yawRad) * cosP).normalized;
            hlGo.transform.localRotation = Quaternion.LookRotation(dir, Vector3.up);
            var hlSpot = hlGo.AddComponent<Light>();
            hlSpot.type = LightType.Spot;
            hlSpot.color = new Color(1.0f, 0.94f, 0.78f);
            hlSpot.range = hlRanges[h];
            hlSpot.spotAngle = 22f;
            hlSpot.innerSpotAngle = 11f;
            hlSpot.shadows = LightShadows.None;
            hlSpot.intensity = 0f;
            hlSpot.enabled = false;
            hlSpots[h] = hlSpot;
        }

        return new TankVisual
        {
            UnitId = unitId,
            Team = team,
            Root = root,
            HullPivot = hullPivot,
            TurretPivot = turretPivot,
            BarrelPivot = barrelPivot,
            ArmorRenderers = armorRenderers.ToArray(),
            TracksRenderer = tracksMr,
            HeadlightSpots = hlSpots,
            HeadlightIntensities = hlIntensities,
            SelectionRing = lr,
            PickCollider = box,
            WasAlive = true
        };
    }

    Material[] BuildPartMaterials(string[] roles, Material armorMat, bool isTracksPart)
    {
        if (roles == null || roles.Length == 0)
        {
            return isTracksPart
                ? new[] { tracksMaterial }
                : new[] { armorMat, darkMetalMaterial, headlightMaterial };
        }
        var mats = new Material[roles.Length];
        for (int i = 0; i < roles.Length; i++)
        {
            mats[i] = roles[i] switch
            {
                "Armor" => armorMat,
                "DarkMetal" => darkMetalMaterial,
                "Tracks" => tracksMaterial,
                "Headlight" => headlightMaterial,
                "Optics" => opticsMaterial != null ? opticsMaterial : darkMetalMaterial,
                "BoreBlack" => boreBlackMaterial != null ? boreBlackMaterial : darkMetalMaterial,
                _ => armorMat
            };
        }
        return mats;
    }

    static GameObject CreatePart(string name, Transform parent, Mesh mesh, Material[] mats, Vector3 localPos, Quaternion localRot)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;
        go.transform.localRotation = localRot;
        go.layer = Stage8Layers.Solid;
        var mf = go.AddComponent<MeshFilter>();
        mf.sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterials = mats;
        mr.shadowCastingMode = ShadowCastingMode.On;
        mr.receiveShadows = true;
        mr.renderingLayerMask = 3u;
        return go;
    }

    public void IssueMoveCommand(FixVec2 targetPos)
    {
        EnqueueTargetPosCommand(CommandType.Move, targetPos);
    }

    public void IssueAttackMoveCommand(FixVec2 targetPos)
    {
        EnqueueTargetPosCommand(CommandType.AttackMove, targetPos);
    }

    public void IssueAttackGroundCommand(FixVec2 targetPos)
    {
        EnqueueTargetPosCommand(CommandType.AttackGround, targetPos);
    }

    TankVisual CreateDroneVisual(int unitId, Team team, Transform parent)
    {
        var root = new GameObject($"Drone_{team}_{unitId:D2}");
        root.transform.SetParent(parent, false);
        var bodyPivot = new GameObject("BodyPivot").transform;
        bodyPivot.SetParent(root.transform, false);

        Material armorMat = team == Team.Blue ? blueArmorMaterial : redArmorMaterial;
        Material darkMat = darkMetalMaterial != null ? darkMetalMaterial : armorMat;

        GameObject AddPart(string nm, PrimitiveType pt, Transform p, Vector3 lp, Vector3 ls, Vector3 le, Material mat)
        {
            var g = GameObject.CreatePrimitive(pt);
            g.name = nm;
            var col = g.GetComponent<Collider>();
            if (col != null) Destroy(col);
            g.transform.SetParent(p, false);
            g.transform.localPosition = lp;
            g.transform.localEulerAngles = le;
            g.transform.localScale = ls;
            var mr = g.GetComponent<MeshRenderer>();
            if (mr != null && mat != null)
            {
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = ShadowCastingMode.On;
            }
            return g;
        }

        // Low-poly quadcopter fuselage, battery, nose gimbal, skids, underbelly bomb (scaled 1.35x matching Godot Drone_V1)
        const float s = 1.35f;
        AddPart("Fuselage", PrimitiveType.Cube, bodyPivot, new Vector3(0f, 0.06f * s, 0f), new Vector3(0.36f * s, 0.14f * s, 0.52f * s), Vector3.zero, armorMat);
        AddPart("Battery", PrimitiveType.Cube, bodyPivot, new Vector3(0f, 0.15f * s, -0.04f * s), new Vector3(0.26f * s, 0.07f * s, 0.36f * s), Vector3.zero, armorMat);
        AddPart("NoseCam", PrimitiveType.Cube, bodyPivot, new Vector3(0f, 0.03f * s, -0.28f * s), new Vector3(0.18f * s, 0.09f * s, 0.10f * s), new Vector3(15f, 0f, 0f), darkMat);
        AddPart("PayloadBomb", PrimitiveType.Cylinder, bodyPivot, new Vector3(0f, -0.09f * s, 0.02f * s), new Vector3(0.13f * s, 0.16f * s, 0.13f * s), new Vector3(90f, 0f, 0f), darkMat);
        AddPart("SkidL", PrimitiveType.Cube, bodyPivot, new Vector3(-0.19f * s, -0.14f * s, 0f), new Vector3(0.032f * s, 0.028f * s, 0.46f * s), Vector3.zero, darkMat);
        AddPart("SkidR", PrimitiveType.Cube, bodyPivot, new Vector3(0.19f * s, -0.14f * s, 0f), new Vector3(0.032f * s, 0.028f * s, 0.46f * s), Vector3.zero, darkMat);

        Vector2[] arms = { new Vector2(-0.46f, -0.46f), new Vector2(0.46f, -0.46f), new Vector2(-0.46f, 0.46f), new Vector2(0.46f, 0.46f) };
        var rotors = new Transform[4];
        for (int a = 0; a < 4; a++)
        {
            float ax = arms[a].x * s, az = arms[a].y * s;
            float yaw = Mathf.Atan2(ax, az) * Mathf.Rad2Deg;
            float len = Mathf.Sqrt(ax * ax + az * az) * 0.96f;
            AddPart($"Arm_{a}", PrimitiveType.Cube, bodyPivot, new Vector3(ax * 0.52f, 0.055f * s, az * 0.52f), new Vector3(0.065f * s, 0.045f * s, len), new Vector3(0f, yaw, 0f), darkMat);
            AddPart($"Pod_{a}", PrimitiveType.Cylinder, bodyPivot, new Vector3(ax, 0.085f * s, az), new Vector3(0.13f * s, 0.05f * s, 0.13f * s), Vector3.zero, darkMat);

            var rPivot = new GameObject($"Rotor_{a}").transform;
            rPivot.SetParent(bodyPivot, false);
            rPivot.localPosition = new Vector3(ax, 0.155f * s, az);
            AddPart("BladeA", PrimitiveType.Cube, rPivot, Vector3.zero, new Vector3(0.54f * s, 0.012f * s, 0.06f * s), Vector3.zero, darkMat);
            AddPart("BladeB", PrimitiveType.Cube, rPivot, Vector3.zero, new Vector3(0.06f * s, 0.012f * s, 0.54f * s), Vector3.zero, darkMat);
            rotors[a] = rPivot;
        }

        // Selection ring on ground below drone (FX layer + renderQueue > water)
        var ringGo = new GameObject("SelectionRing");
        ringGo.layer = Stage8Layers.FX;
        ringGo.transform.SetParent(root.transform, false);
        var lr = ringGo.AddComponent<LineRenderer>();
        lr.useWorldSpace = false;
        lr.loop = true;
        lr.positionCount = 24;
        lr.startWidth = 0.18f;
        lr.endWidth = 0.18f;
        var dRingMat = unlitFxMaterial != null ? new Material(unlitFxMaterial) : new Material(Shader.Find("Sprites/Default"));
        dRingMat.color = new Color(0.25f, 0.96f, 0.52f, 0.95f);
        dRingMat.renderQueue = 3150;
        lr.material = dRingMat;
        for (int p = 0; p < 24; p++)
        {
            float ang = p * Mathf.PI * 2f / 24f;
            lr.SetPosition(p, new Vector3(Mathf.Cos(ang) * 1.6f, 0.35f, Mathf.Sin(ang) * 1.6f));
        }
        lr.enabled = false;

        var box = root.AddComponent<BoxCollider>();
        box.center = Vector3.zero;
        box.size = new Vector3(2.0f, 1.2f, 2.0f);

        return new TankVisual
        {
            UnitId = unitId,
            Team = team,
            Kind = UnitKind.Drone,
            Root = root,
            HullPivot = bodyPivot,
            DroneRotors = rotors,
            SelectionRing = lr,
            PickCollider = box,
            WasAlive = true
        };
    }

    void EnqueueTargetPosCommand(CommandType type, FixVec2 targetPos)
    {
        if (SelectedUnitIds.Count == 0 || World == null) return;
        var ids = new int[SelectedUnitIds.Count];
        SelectedUnitIds.CopyTo(ids);
        Array.Sort(ids);
        LastMoveOrderPos = targetPos;
        HasLastMoveOrder = true;
        var cmd = new SimCommand
        {
            ExecuteTick = World.CurrentTick + World.Config.CommandDelayTicks,
            Type = type,
            Team = LocalPlayerTeam,
            TargetPos = targetPos,
            TargetUnitId = -1,
            UnitIds = ids
        };
        if (IsLockstepActive) LockstepController.SubmitLocalCommand(cmd);
        else World.EnqueueCommand(cmd);
    }

    public void IssueAttackCommand(int targetEnemyId)
    {
        if (SelectedUnitIds.Count == 0 || World == null) return;
        var ids = new int[SelectedUnitIds.Count];
        SelectedUnitIds.CopyTo(ids);
        Array.Sort(ids);
        var cmd = new SimCommand
        {
            ExecuteTick = World.CurrentTick + World.Config.CommandDelayTicks,
            Type = CommandType.AttackUnit,
            Team = LocalPlayerTeam,
            TargetPos = FixVec2.Zero,
            TargetUnitId = targetEnemyId,
            UnitIds = ids
        };
        if (IsLockstepActive) LockstepController.SubmitLocalCommand(cmd);
        else World.EnqueueCommand(cmd);
    }

    public void IssueStopCommand()
    {
        if (SelectedUnitIds.Count == 0 || World == null) return;
        var ids = new int[SelectedUnitIds.Count];
        SelectedUnitIds.CopyTo(ids);
        Array.Sort(ids);
        var cmd = new SimCommand
        {
            ExecuteTick = World.CurrentTick + World.Config.CommandDelayTicks,
            Type = CommandType.Stop,
            Team = LocalPlayerTeam,
            TargetPos = FixVec2.Zero,
            TargetUnitId = -1,
            UnitIds = ids
        };
        if (IsLockstepActive) LockstepController.SubmitLocalCommand(cmd);
        else World.EnqueueCommand(cmd);
    }

    public void ToggleAutoBattle()
    {
        if (IsLockstepActive) return;
        AutoBattleEnabled = !AutoBattleEnabled;
        if (AutoBattleEnabled && World != null)
        {
            IssueAutoBattleForTeam(Team.Blue);
            IssueAutoBattleForTeam(Team.Red);
            lastAutoBattleIssueTick = World.CurrentTick;
        }
    }

    public void SetAutoBattle(bool enabled)
    {
        if (AutoBattleEnabled == enabled) return;
        ToggleAutoBattle();
    }

    public FixVec2 GetDebugFlowTarget()
    {
        if (HasLastMoveOrder) return LastMoveOrderPos;
        if (World != null)
        {
            for (int i = 0; i < World.TankCount; i++)
            {
                ref readonly TankState t = ref World.Tanks[i];
                if (t.Alive != 0 && t.Team == Team.Red) return t.Pos;
            }
        }
        return FixVec2.Zero;
    }

    void IssueAutoBattleForTeam(Team team)
    {
        if (World == null) return;
        if (World.IssueAutoBattleOrders(team, out FixVec2 primaryTargetPos) && team == Team.Blue)
        {
            LastMoveOrderPos = primaryTargetPos;
            HasLastMoveOrder = true;
        }
    }

    public void SetSelection(IEnumerable<int> ids, bool additive)
    {
        if (!additive) SelectedUnitIds.Clear();
        foreach (int id in ids)
        {
            if (id >= 0 && id < World.TankCount && World.Tanks[id].Alive != 0 && World.Tanks[id].Team == LocalPlayerTeam)
                SelectedUnitIds.Add(id);
        }
        RefreshSelectionRings();
    }

    public void RefreshSelectionRings()
    {
        for (int i = 0; i < TankVisuals.Count; i++)
        {
            var tv = TankVisuals[i];
            bool sel = SelectedUnitIds.Contains(tv.UnitId) && World.Tanks[tv.UnitId].Alive != 0;
            if (tv.SelectionRing != null) tv.SelectionRing.enabled = sel;
        }
    }

    void Update()
    {
        float udt = Time.unscaledDeltaTime;
        fpsAccumTime += udt;
        fpsAccumFrames++;
        if (fpsAccumTime >= 0.30f)
        {
            smoothedFps = fpsAccumFrames / Mathf.Max(fpsAccumTime, 0.0001f);
            smoothedFrameMs = (fpsAccumTime / Mathf.Max(fpsAccumFrames, 1)) * 1000f;
            fpsAccumTime = 0f;
            fpsAccumFrames = 0;
        }
        if (!IsAutomatedMode && IsInitialized && World != null)
        {
            traceAccumTime += udt;
            traceElapsedSec += udt;
            if (udt > traceMaxDt) traceMaxDt = udt;
            traceFrames++;
            if (traceAccumTime >= 1.0f)
            {
                float secFps = traceFrames / Mathf.Max(traceAccumTime, 0.0001f);
                low1Fps = traceMaxDt > 0.0001f ? (1f / traceMaxDt) : secFps;
                int wadingCnt = 0;
                for (int i = 0; i < World.TankCount; i++)
                    if (World.Tanks[i].Alive != 0 && World.Tanks[i].IsWading != 0) wadingCnt++;
                int wrecksCnt = vfxController != null ? vfxController.ActiveWreckRigsCount : 0;
                try
                {
                    if (string.IsNullOrEmpty(fpsTracePath))
                    {
                        string baseDir = Directory.GetParent(Application.dataPath)?.FullName ?? Application.persistentDataPath;
                        fpsTracePath = Path.Combine(baseDir, "fps_trace_unity.csv");
                    }
                    if (!fpsTraceHeaderWritten)
                    {
                        File.WriteAllText(fpsTracePath, "time_s,fps,low_fps,frame_ms,max_frame_ms,sim_ms,active_wrecks,wading_tanks,craters,vsync\n", new UTF8Encoding(false));
                        fpsTraceHeaderWritten = true;
                    }
                    File.AppendAllText(fpsTracePath,
                        string.Format(CultureInfo.InvariantCulture, "{0:0.0},{1:0.0},{2:0.0},{3:0.2},{4:0.2},{5:0.2},{6},{7},{8},{9}\n",
                            traceElapsedSec, secFps, low1Fps, (traceAccumTime / Mathf.Max(traceFrames, 1)) * 1000f,
                            traceMaxDt * 1000f, LastSimStepMs, wrecksCnt, wadingCnt, World.CraterCount, QualitySettings.vSyncCount),
                        new UTF8Encoding(false));
                }
                catch { }
                traceAccumTime = 0f;
                traceMaxDt = 0f;
                traceFrames = 0;
            }
        }
        if (!IsInitialized || IsAutomatedMode || World == null) return;
        if (IsLockstepActive || IsMultiMapActive || IsLlmArenaActive || IsPhysicsLabActive || IsOceanLabActive || IsPaintLabActive || IsDestructLabActive || IsModLabActive || IsAudioLabActive) return;
        if (AutoBattleEnabled && World.CurrentTick - lastAutoBattleIssueTick >= 20)
        {
            IssueAutoBattleForTeam(Team.Blue);
            IssueAutoBattleForTeam(Team.Red);
            lastAutoBattleIssueTick = World.CurrentTick;
        }
        StepSimulationWithAccumulator(Time.deltaTime);
    }

    public void StepSimulationWithAccumulator(float dt)
    {
        float clampedDt = Mathf.Min(dt, 0.25f);
        simAccumulator += clampedDt;
        int subSteps = 0;
        while (simAccumulator >= FixedSimDt && subSteps < 5)
        {
            StepOnceTimed();
            simAccumulator -= FixedSimDt;
            subSteps++;
        }

        float alpha = Mathf.Clamp01(simAccumulator / FixedSimDt);
        SyncVisuals(alpha, clampedDt);
    }

    public void StepOnceTimed()
    {
        stepStopwatch.Restart();
        World.Step();
        stepStopwatch.Stop();
        double ms = stepStopwatch.Elapsed.TotalMilliseconds;
        LastSimStepMs = (float)ms;
        simMsAccum += ms;
        simStepCount++;
        AvgSimStepMs = simMsAccum / simStepCount;
        SimStepSamplesMs.Add(ms);

        World.DrainEvents(eventBuffer);
        ProcessDrainedEvents();
    }

    public void FlushExternalStepMetrics(double stepMs)
    {
        LastSimStepMs = (float)stepMs;
        simMsAccum += stepMs;
        simStepCount++;
        AvgSimStepMs = simMsAccum / simStepCount;
        SimStepSamplesMs.Add(stepMs);
        World.DrainEvents(eventBuffer);
        ProcessDrainedEvents();
    }

    void ProcessDrainedEvents()
    {
        if (vfxController != null && eventBuffer.Count > 0)
        {
            for (int i = 0; i < eventBuffer.Count; i++)
            {
                SimEvent ev = eventBuffer[i];
                Vector3 wp = ToWorldPos(ev.Pos, SampleTerrainY(ToFloat(ev.Pos.X), ToFloat(ev.Pos.Z)));
                if (ev.Type == SimEventType.Fired)
                {
                    if (ev.UnitKind != UnitKind.Tank && ev.UnitId >= 0 && ev.UnitId < TankVisuals.Count && TankVisuals[ev.UnitId].Soldier != null && infantrySquads != null)
                    {
                        Vector3 mPos = infantrySquads.OnSoldierFired(TankVisuals[ev.UnitId].Soldier);
                        vfxController.SpawnSmallMuzzleFlash(mPos, ev.UnitKind == UnitKind.Sniper);
                    }
                    else
                    {
                        float muzzleY = wp.y + 1.72f;
                        if (ev.UnitId >= 0 && ev.UnitId < TankVisuals.Count && TankVisuals[ev.UnitId].BarrelPivot != null)
                        {
                            var bp = TankVisuals[ev.UnitId].BarrelPivot;
                            wp = bp.TransformPoint(muzzleLocalOffset);
                            muzzleY = wp.y;
                        }
                        vfxController.SpawnMuzzleFlash(new Vector3(wp.x, muzzleY, wp.z));
                    }
                }
                else if (ev.Type == SimEventType.Hit)
                {
                    if (ev.UnitKind == UnitKind.Drone)
                        vfxController.SpawnExplosion(new Vector3(wp.x, wp.y + 0.65f, wp.z), 4.2f);
                    else if (ev.UnitKind != UnitKind.Tank)
                        vfxController.SpawnBulletImpact(new Vector3(wp.x, wp.y + 1.15f, wp.z));
                    else
                        vfxController.SpawnExplosion(new Vector3(wp.x, wp.y + 1.15f, wp.z), 1.0f);
                }
                else if (ev.Type == SimEventType.Destroyed)
                {
                    if (ev.UnitKind == UnitKind.Tank || ev.UnitKind == UnitKind.Drone)
                        vfxController.SpawnExplosion(new Vector3(wp.x, wp.y + 1.72f, wp.z), 2.4f);
                    else
                        vfxController.SpawnBulletImpact(new Vector3(wp.x, wp.y + 0.9f, wp.z));
                }
                else if (ev.Type == SimEventType.CoverBlock)
                {
                    CoverBlocksCount++;
                    vfxController.SpawnCoverSpark(new Vector3(wp.x, wp.y + 1.05f, wp.z));
                }
                else if (ev.Type == SimEventType.CraterCreated)
                {
                    if (ev.UnitId >= 0 && ev.UnitId < World.CraterCount)
                    {
                        SimCrater cr = World.Craters[ev.UnitId];
                        CraterTerrain?.ApplyNewCrater(cr, World.Craters, World.CraterCount, SampleBaseTerrainY);
                        float cwx = ToFloat(cr.Pos.X);
                        float cwz = ToFloat(cr.Pos.Z);
                        float rad = ToFloat(cr.Radius);
                        GroundMarks?.EraseMarksInCircle(cwx, cwz, rad * 1.25f);
                        ReGroundStaticUnitsInRadius(cwx, cwz, rad * 1.45f);
                    }
                }
            }
        }
    }

    void ReGroundStaticUnitsInRadius(float cwx, float cwz, float radius)
    {
        float rSq = radius * radius;
        for (int i = 0; i < TankVisuals.Count; i++)
        {
            var tv = TankVisuals[i];
            if (tv.Kind == UnitKind.Drone) continue;
            float dx = tv.GroundPos.x - cwx;
            float dz = tv.GroundPos.z - cwz;
            if (dx * dx + dz * dz <= rSq)
                ApplyTankPose(tv, World.CurrTankSnapshots[i], World.CurrTankSnapshots[i], 1f, 0f);
        }
        if (infantrySquads != null)
        {
            for (int b = 0; b < BikeVisuals.Count && b < World.BikeCount; b++)
                infantrySquads.UpdateBikeVisual(BikeVisuals[b], World.CurrBikeSnapshots[b], World.CurrBikeSnapshots[b], 1f, 0f);
        }
    }

    public void SyncVisuals(float alpha, float frameDt)
    {
        if (infantrySquads != null)
        {
            for (int i = 0; i < BikeVisuals.Count && i < World.BikeCount; i++)
                infantrySquads.UpdateBikeVisual(BikeVisuals[i], World.PrevBikeSnapshots[i], World.CurrBikeSnapshots[i], alpha, frameDt);
        }

        for (int i = 0; i < TankVisuals.Count; i++)
        {
            ApplyTankPose(TankVisuals[i], World.PrevTankSnapshots[i], World.CurrTankSnapshots[i], alpha, frameDt);
        }

        if (vfxController != null)
        {
            vfxController.SyncProjectiles(World.PrevProjectileSnapshots, World.CurrProjectileSnapshots, World.MaxProjectiles, alpha, SampleTerrainY);
        }
        GroundMarks?.Step(frameDt);
        CraterTerrain?.StepWaterDisturbances(frameDt);
        if (frameDt > 0f) headlightCullAccum += frameDt;
        UpdateActiveHeadlights();
    }

    void ApplyTankPose(TankVisual tv, in TankSnapshot prev, in TankSnapshot curr, float alpha, float frameDt)
    {
        if (tv.Kind == UnitKind.Drone)
        {
            float dx = Mathf.Lerp(ToFloat(prev.Pos.X), ToFloat(curr.Pos.X), alpha);
            float dz = Mathf.Lerp(ToFloat(prev.Pos.Z), ToFloat(curr.Pos.Z), alpha);
            float alt = Mathf.Lerp(ToFloat(prev.Altitude), ToFloat(curr.Altitude), alpha);
            float gY = SampleTerrainY(dx, dz);
            tv.GroundPos = new Vector3(dx, gY, dz);

            if (curr.Alive != 0)
            {
                tv.DroneWorldPos = new Vector3(dx, gY + alt, dz);
                tv.Root.transform.position = tv.DroneWorldPos;
                float yawDeg = Mathf.LerpAngle(SimAngleToUnityYaw(prev.HullAngle), SimAngleToUnityYaw(curr.HullAngle), alpha);
                Quaternion yawRot = Quaternion.Euler(0f, yawDeg, 0f);
                Vector3 fwd = yawRot * Vector3.back; // -Z local forward
                Vector3 right = yawRot * Vector3.right;
                Vector3 accW = new Vector3(ToFloat(curr.AccelX), 0f, ToFloat(curr.AccelZ));
                float fwdAcc = Vector3.Dot(accW, fwd);
                float latAcc = Vector3.Dot(accW, right);
                float pitchDeg = Mathf.Clamp(-fwdAcc * 1.9f, -24f, 24f);
                float rollDeg = Mathf.Clamp(latAcc * 1.9f, -24f, 24f);
                tv.HullPivot.rotation = yawRot * Quaternion.Euler(pitchDeg, 0f, rollDeg);
                if (tv.SelectionRing != null)
                    tv.SelectionRing.transform.position = new Vector3(dx, gY + 0.35f, dz);
                if (tv.DroneRotors != null && frameDt > 0f)
                {
                    for (int r = 0; r < tv.DroneRotors.Length; r++)
                        tv.DroneRotors[r]?.Rotate(0f, (r % 2 == 0 ? 1f : -1f) * 2400f * frameDt, 0f, Space.Self);
                }
            }
            else
            {
                if (tv.WasAlive)
                {
                    tv.WasAlive = false;
                    SelectedUnitIds.Remove(tv.UnitId);
                    if (tv.SelectionRing != null) tv.SelectionRing.enabled = false;
                    tv.DroneCrashVelY = 0f;
                }
                if (tv.DroneWorldPos.y > gY + 0.15f && frameDt > 0f)
                {
                    tv.DroneCrashVelY -= 16f * frameDt;
                    tv.DroneWorldPos.y = Mathf.Max(gY + 0.15f, tv.DroneWorldPos.y + tv.DroneCrashVelY * frameDt);
                    tv.Root.transform.position = tv.DroneWorldPos;
                    tv.HullPivot.Rotate(310f * frameDt, 0f, 240f * frameDt, Space.Self);
                }
            }
            return;
        }

        if (tv.Kind != UnitKind.Tank)
        {
            if (tv.Soldier != null && infantrySquads != null)
            {
                infantrySquads.UpdateSoldierVisual(tv.Soldier, prev, curr, alpha, frameDt);
                tv.GroundPos = tv.Soldier.GroundPos;
            }
            if (tv.WasAlive && curr.Alive == 0)
            {
                tv.WasAlive = false;
                SelectedUnitIds.Remove(tv.UnitId);
                if (tv.SelectionRing != null) tv.SelectionRing.enabled = false;
            }
            return;
        }

        float rawX = Mathf.Lerp(ToFloat(prev.Pos.X), ToFloat(curr.Pos.X), alpha);
        float rawZ = Mathf.Lerp(ToFloat(prev.Pos.Z), ToFloat(curr.Pos.Z), alpha);
        float rawHullYaw = Mathf.LerpAngle(SimAngleToUnityYaw(prev.HullAngle), SimAngleToUnityYaw(curr.HullAngle), alpha);
        float rawSpd = Mathf.Abs(ToFloat(curr.ForwardSpeed));
        Vector2 rawXZ = new Vector2(rawX, rawZ);
        if (frameDt <= 0f || !tv.HasVisPose || (rawXZ - tv.VisXZ).sqrMagnitude > 16f)
        {
            tv.VisXZ = rawXZ;
            tv.VisYawDeg = rawHullYaw;
            tv.HasVisPose = true;
        }
        else
        {
            if (rawSpd >= 0.25f || (rawXZ - tv.VisXZ).magnitude >= 0.07f)
                tv.VisXZ = Vector2.Lerp(tv.VisXZ, rawXZ, Mathf.Clamp01(frameDt * 20f));
            if (rawSpd >= 0.25f || Mathf.Abs(Mathf.DeltaAngle(rawHullYaw, tv.VisYawDeg)) >= 2.0f)
                tv.VisYawDeg = Mathf.LerpAngle(tv.VisYawDeg, rawHullYaw, Mathf.Clamp01(frameDt * 20f));
        }
        float x = tv.VisXZ.x;
        float z = tv.VisXZ.y;
        float hullYaw = tv.VisYawDeg;
        float turretYaw = Mathf.LerpAngle(SimAngleToUnityYaw(prev.TurretAngle), SimAngleToUnityYaw(curr.TurretAngle), alpha);

        SampleTankSupportPose(x, z, hullYaw, out float gy, out Vector3 gNormal);

        tv.Root.transform.position = new Vector3(x, gy, z);
        tv.GroundPos = tv.Root.transform.position;
        if (tv.SelectionRing != null)
        {
            float ringLocalY = Mathf.Max(0f, (-1.648f + 0.14f) - gy - 0.32f);
            tv.SelectionRing.transform.localPosition = new Vector3(0f, ringLocalY, 0f);
        }

        bool alive = curr.Alive != 0;
        if (alive)
        {
            float prevSpd = ToFloat(prev.ForwardSpeed);
            float currSpd = ToFloat(curr.ForwardSpeed);
            float accel = Mathf.Clamp((currSpd - prevSpd) / FixedSimDt, -9f, 9f);
            // LowPoly_Tank faces -Z locally: +X rot pitches nose up (squat on accel), -X dips nose down (braking)
            float targetPitch = accel >= 0f ? Mathf.Clamp(accel * 0.50f, 0f, 2.5f) : Mathf.Clamp(accel * 0.55f, -4.0f, 0f);
            tv.PitchDeg = frameDt > 0f ? Mathf.SmoothDamp(tv.PitchDeg, targetPitch, ref tv.PitchVel, 0.14f, 45f, frameDt) : targetPitch;
        }
        else
        {
            tv.PitchDeg = frameDt > 0f ? Mathf.SmoothDamp(tv.PitchDeg, 0f, ref tv.PitchVel, 0.18f, 30f, frameDt) : 0f;
        }

        Quaternion tilt = Quaternion.FromToRotation(Vector3.up, gNormal);
        tv.GroundTilt = Quaternion.Slerp(tv.GroundTilt, tilt, frameDt > 0f ? Mathf.Clamp01(frameDt * 12f) : 1f);
        tv.HullPivot.rotation = tv.GroundTilt * Quaternion.Euler(0f, hullYaw, 0f) * Quaternion.Euler(tv.PitchDeg, 0f, 0f);
        tv.TurretPivot.localRotation = Quaternion.Euler(0f, Mathf.DeltaAngle(hullYaw, turretYaw), 0f);

        if (tv.WasAlive && !alive)
        {
            tv.WasAlive = false;
            SelectedUnitIds.Remove(tv.UnitId);
            if (tv.SelectionRing != null) tv.SelectionRing.enabled = false;
            if (tv.HeadlightSpots != null)
            {
                for (int h = 0; h < tv.HeadlightSpots.Length; h++)
                {
                    var sp = tv.HeadlightSpots[h];
                    if (sp != null) { sp.enabled = false; sp.intensity = 0f; }
                }
            }
            string[][] partRoleSets = { hullSubmeshRoles, turretSubmeshRoles, barrelSubmeshRoles };
            for (int m = 0; m < tv.ArmorRenderers.Length; m++)
            {
                var mr = tv.ArmorRenderers[m];
                var mats = mr.sharedMaterials;
                var roles = m < partRoleSets.Length ? partRoleSets[m] : null;
                if (roles != null && roles.Length == mats.Length)
                {
                    bool changed = false;
                    for (int sIdx = 0; sIdx < mats.Length; sIdx++)
                    {
                        if (roles[sIdx] == "Headlight")
                        {
                            mats[sIdx] = darkMetalMaterial;
                            changed = true;
                        }
                    }
                    if (changed) mr.sharedMaterials = mats;
                }
            }
            tv.IsBurnWreck = true;
            tv.BurnAge = 0f;
            ApplyTankBurnMpb(tv, 0.30f, 0f);
            // Subtle battle-wreck tilt
            tv.TurretPivot.localRotation *= Quaternion.Euler(7f, 18f, -5f);
        }
        else if (!alive && tv.IsBurnWreck && frameDt > 0f)
        {
            tv.BurnAge += frameDt;
            float u = Mathf.Clamp01(tv.BurnAge / 6.5f);
            float burnAmt = Mathf.Lerp(0.30f, 1.0f, u * u * (3f - 2f * u));
            ApplyTankBurnMpb(tv, burnAmt, 0f);
            if (u >= 1f) tv.IsBurnWreck = false;
        }

        // Moving track dust & 4-track low-poly sand ruts (or lake wake disturbance when wading)
        if (frameDt > 0f && alive)
        {
            float td = ToFloat(curr.TrackDist);
            float moved = td - tv.LastTrackDist;
            tv.LastTrackDist = td;
            if (curr.IsWading != 0)
            {
                tv.WakeCooldown -= frameDt;
                if (tv.WakeCooldown <= 0f)
                {
                    tv.WakeCooldown = moved > 0.02f ? 0.22f : 0.65f;
                    float str = moved > 0.02f ? 1.05f : 0.45f;
                    CraterTerrain?.PushWaterDisturbance(tv.GroundPos.x, tv.GroundPos.z, str);
                }
            }
            else
            {
                if (vfxController != null)
                {
                    tv.DustCooldown -= frameDt;
                    if (moved > 0.02f && tv.DustCooldown <= 0f)
                    {
                        tv.DustCooldown = 0.22f;
                        Vector3 rearOffset = tv.HullPivot.rotation * new Vector3(0f, 0.25f, 2.8f);
                        vfxController.SpawnTrackDust(tv.Root.transform.position + rearOffset);
                    }
                }
                if (GroundMarks != null && td - tv.MarkTrackDist >= 0.45f)
                {
                    tv.MarkTrackDist = td;
                    Vector3 tankFwd = -tv.HullPivot.forward; tankFwd.y = 0f;
                    if (tankFwd.sqrMagnitude < 1e-4f) tankFwd = Vector3.forward; else tankFwd.Normalize();
                    Vector3 tankRight = tv.HullPivot.right; tankRight.y = 0f;
                    if (tankRight.sqrMagnitude < 1e-4f) tankRight = Vector3.right; else tankRight.Normalize();
                    GroundMarks.EmitTank4TrackSet(tv.TrackRibbon, tv.GroundPos, tankFwd, tankRight, SampleGroundSurface);
                }
            }
        }
    }

    static void ApplyTankBurnMpb(TankVisual tv, float burnAmount, float burnGlow)
    {
        if (tv.BurnMpb == null) tv.BurnMpb = new MaterialPropertyBlock();
        tv.BurnMpb.SetFloat("_BurnAmount", burnAmount);
        tv.BurnMpb.SetFloat("_BurnSeed", (tv.UnitId * 7.13f + 1.37f) % 100f);
        tv.BurnMpb.SetFloat("_BurnGlow", burnGlow);
        if (tv.ArmorRenderers != null)
            for (int m = 0; m < tv.ArmorRenderers.Length; m++)
                if (tv.ArmorRenderers[m] != null) tv.ArmorRenderers[m].SetPropertyBlock(tv.BurnMpb);
        if (tv.TracksRenderer != null) tv.TracksRenderer.SetPropertyBlock(tv.BurnMpb);
    }

    void EnsureBikeJumpRamp()
    {
        if (bikeJumpRampGo != null) return;

        // Wasteland stunt ramp near Blue SW staging: rises smoothly West->East across x in [-7..+3], z in [-90.5..-81.5]
        const float minX = -7.0f;
        const float maxX = 3.0f;
        const float dropX = 4.2f;
        const float minZ = -90.5f;
        const float maxZ = -81.5f;
        const float lipHeight = 3.2f;
        const int segX = 10;

        float[] xs = new float[segX + 2];
        float[] topY = new float[segX + 2];
        float[] botY = new float[segX + 2];

        float zMid = 0.5f * (minZ + maxZ);
        for (int i = 0; i <= segX; i++)
        {
            float u = (float)i / segX;
            float x = Mathf.Lerp(minX, maxX, u);
            float groundMax = Mathf.Max(
                SampleBaseTerrainY(x, minZ),
                Mathf.Max(SampleBaseTerrainY(x, zMid), SampleBaseTerrainY(x, maxZ)));
            float groundMin = Mathf.Min(
                SampleBaseTerrainY(x, minZ),
                Mathf.Min(SampleBaseTerrainY(x, zMid), SampleBaseTerrainY(x, maxZ)));
            float rise = lipHeight * (0.72f * u + 0.28f * u * u);
            xs[i] = x;
            topY[i] = groundMax + rise;
            botY[i] = groundMin - 0.35f;
        }
        {
            float groundMinD = Mathf.Min(
                SampleBaseTerrainY(dropX, minZ),
                Mathf.Min(SampleBaseTerrainY(dropX, zMid), SampleBaseTerrainY(dropX, maxZ)));
            xs[segX + 1] = dropX;
            topY[segX + 1] = groundMinD - 0.15f;
            botY[segX + 1] = groundMinD - 0.35f;
        }

        var verts = new List<Vector3>(256);
        var tris = new List<int>(512);
        void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            int idx = verts.Count;
            verts.Add(a); verts.Add(b); verts.Add(c); verts.Add(d);
            tris.Add(idx); tris.Add(idx + 1); tris.Add(idx + 2);
            tris.Add(idx); tris.Add(idx + 2); tris.Add(idx + 3);
        }

        for (int i = 0; i < xs.Length - 1; i++)
        {
            float x0 = xs[i], x1 = xs[i + 1];
            float y0 = topY[i], y1 = topY[i + 1];
            float b0 = botY[i], b1 = botY[i + 1];

            // Top driving deck (+Y normal)
            AddQuad(
                new Vector3(x0, y0, minZ),
                new Vector3(x0, y0, maxZ),
                new Vector3(x1, y1, maxZ),
                new Vector3(x1, y1, minZ));
            // South side wall (-Z normal)
            AddQuad(
                new Vector3(x0, b0, minZ),
                new Vector3(x0, y0, minZ),
                new Vector3(x1, y1, minZ),
                new Vector3(x1, b1, minZ));
            // North side wall (+Z normal)
            AddQuad(
                new Vector3(x1, b1, maxZ),
                new Vector3(x1, y1, maxZ),
                new Vector3(x0, y0, maxZ),
                new Vector3(x0, b0, maxZ));
        }

        var mesh = new Mesh { name = "Stage9A_BikeJumpRampMesh" };
        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();

        bikeJumpRampGo = new GameObject("Stage9A_BikeJumpRamp");
        bikeJumpRampGo.layer = Stage8Layers.Ground;
        var mf = bikeJumpRampGo.AddComponent<MeshFilter>();
        mf.sharedMesh = mesh;
        var mr = bikeJumpRampGo.AddComponent<MeshRenderer>();
        Shader litSh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Sprites/Default");
        var deckMat = new Material(litSh);
        if (deckMat.HasProperty("_BaseColor")) deckMat.SetColor("_BaseColor", new Color(0.24f, 0.25f, 0.27f));
        deckMat.color = new Color(0.24f, 0.25f, 0.27f);
        mr.sharedMaterial = deckMat;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
        mr.receiveShadows = true;
        var mc = bikeJumpRampGo.AddComponent<MeshCollider>();
        mc.sharedMesh = mesh;
        Physics.SyncTransforms();

        // Hazard lip stripes & low side guardrails (non-collider visual accents)
        var railMat = new Material(litSh);
        if (railMat.HasProperty("_BaseColor")) railMat.SetColor("_BaseColor", new Color(0.11f, 0.12f, 0.14f));
        railMat.color = new Color(0.11f, 0.12f, 0.14f);
        var warnYellow = new Material(litSh);
        if (warnYellow.HasProperty("_BaseColor")) warnYellow.SetColor("_BaseColor", new Color(0.95f, 0.72f, 0.12f));
        warnYellow.color = new Color(0.95f, 0.72f, 0.12f);
        var warnBlack = new Material(litSh);
        if (warnBlack.HasProperty("_BaseColor")) warnBlack.SetColor("_BaseColor", new Color(0.08f, 0.08f, 0.09f));
        warnBlack.color = new Color(0.08f, 0.08f, 0.09f);

        float slopeRad = Mathf.Atan2(topY[segX] - topY[0], maxX - minX);
        float rampLen = Mathf.Sqrt((maxX - minX) * (maxX - minX) + (topY[segX] - topY[0]) * (topY[segX] - topY[0]));
        float midY = 0.5f * (topY[0] + topY[segX]);
        for (int side = -1; side <= 1; side += 2)
        {
            var rail = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(rail.GetComponent<Collider>());
            rail.name = side < 0 ? "RampRail_S" : "RampRail_N";
            rail.transform.SetParent(bikeJumpRampGo.transform, false);
            rail.transform.position = new Vector3(0.5f * (minX + maxX), midY + 0.22f, side < 0 ? minZ + 0.12f : maxZ - 0.12f);
            rail.transform.rotation = Quaternion.Euler(0f, 0f, slopeRad * Mathf.Rad2Deg);
            rail.transform.localScale = new Vector3(rampLen, 0.44f, 0.22f);
            rail.GetComponent<MeshRenderer>().sharedMaterial = railMat;
        }

        float lipSlopeDeg = Mathf.Atan2(topY[segX] - topY[segX - 1], xs[segX] - xs[segX - 1]) * Mathf.Rad2Deg;
        float stripeW = (maxZ - minZ - 0.5f) / 9f;
        for (int s = 0; s < 9; s++)
        {
            var block = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(block.GetComponent<Collider>());
            block.name = $"LipChevron_{s}";
            block.transform.SetParent(bikeJumpRampGo.transform, false);
            float sz = Mathf.Lerp(minZ + 0.25f + stripeW * 0.5f, maxZ - 0.25f - stripeW * 0.5f, s / 8f);
            block.transform.position = new Vector3(maxX - 0.45f, topY[segX] - 0.05f, sz);
            block.transform.rotation = Quaternion.Euler(0f, 0f, lipSlopeDeg);
            block.transform.localScale = new Vector3(0.95f, 0.14f, stripeW * 0.92f);
            block.GetComponent<MeshRenderer>().sharedMaterial = (s % 2 == 0) ? warnYellow : warnBlack;
        }
    }

    public static float SampleBaseTerrainY(float x, float z)
    {
        if (Physics.Raycast(new Vector3(x, 200f, z), Vector3.down, out RaycastHit hit, 400f, Stage8Layers.GroundMask, QueryTriggerInteraction.Ignore))
            return hit.point.y;
        return 0f;
    }

    public static void SampleGroundSurface(float x, float z, out float y, out Vector3 normal, out bool isHardRoad)
    {
        if (Physics.Raycast(new Vector3(x, 200f, z), Vector3.down, out RaycastHit hit, 400f, Stage8Layers.GroundMask, QueryTriggerInteraction.Ignore))
        {
            y = hit.point.y;
            normal = hit.normal.sqrMagnitude > 1e-4f ? hit.normal.normalized : Vector3.up;
            string cname = hit.collider != null ? hit.collider.gameObject.name : "";
            isHardRoad = cname.IndexOf("Road", StringComparison.OrdinalIgnoreCase) >= 0
                || cname.IndexOf("Lake", StringComparison.OrdinalIgnoreCase) >= 0
                || cname.IndexOf("Ramp", StringComparison.OrdinalIgnoreCase) >= 0
                || y <= -1.48f;
            var inst = activeInstance;
            if (inst != null && inst.CraterTerrain != null && inst.World != null && inst.World.CraterCount > 0)
            {
                float dY = inst.CraterTerrain.EvaluateWorldCraterDelta(inst.World.Craters, inst.World.CraterCount, x, z, y, normal, isHardRoad, out _);
                y += dY;
                if (Mathf.Abs(dY) > 0.01f)
                {
                    const float eps = 0.45f;
                    float dXp = inst.CraterTerrain.EvaluateWorldCraterDelta(inst.World.Craters, inst.World.CraterCount, x + eps, z, y, normal, isHardRoad, out _);
                    float dXm = inst.CraterTerrain.EvaluateWorldCraterDelta(inst.World.Craters, inst.World.CraterCount, x - eps, z, y, normal, isHardRoad, out _);
                    float dZp = inst.CraterTerrain.EvaluateWorldCraterDelta(inst.World.Craters, inst.World.CraterCount, x, z + eps, y, normal, isHardRoad, out _);
                    float dZm = inst.CraterTerrain.EvaluateWorldCraterDelta(inst.World.Craters, inst.World.CraterCount, x, z - eps, y, normal, isHardRoad, out _);
                    Vector3 cN = new Vector3(-(dXp - dXm) / (2f * eps), 1f, -(dZp - dZm) / (2f * eps)).normalized;
                    normal = (normal + cN).normalized;
                }
            }
            return;
        }
        y = 0f;
        normal = Vector3.up;
        isHardRoad = false;
    }

    public static float SampleTerrainY(float x, float z)
    {
        SampleGroundSurface(x, z, out float y, out _, out _);
        return y;
    }

    public static void SampleTankSupportPose(float x, float z, float hullYawDeg, out float supportY, out Vector3 clampedNormal)
    {
        const float halfW = 1.55f;
        const float halfL = 2.55f;
        const float maxTiltDeg = 20f;

        Quaternion yawRot = Quaternion.Euler(0f, hullYawDeg, 0f);
        Vector3 offFL = yawRot * new Vector3(-halfW, 0f, -halfL);
        Vector3 offFR = yawRot * new Vector3(halfW, 0f, -halfL);
        Vector3 offRL = yawRot * new Vector3(-halfW, 0f, halfL);
        Vector3 offRR = yawRot * new Vector3(halfW, 0f, halfL);

        float yC = SampleTerrainY(x, z);
        float yFL = SampleTerrainY(x + offFL.x, z + offFL.z);
        float yFR = SampleTerrainY(x + offFR.x, z + offFR.z);
        float yRL = SampleTerrainY(x + offRL.x, z + offRL.z);
        float yRR = SampleTerrainY(x + offRR.x, z + offRR.z);

        Vector3 pFL = new Vector3(offFL.x, yFL, offFL.z);
        Vector3 pFR = new Vector3(offFR.x, yFR, offFR.z);
        Vector3 pRL = new Vector3(offRL.x, yRL, offRL.z);
        Vector3 pRR = new Vector3(offRR.x, yRR, offRR.z);

        Vector3 rightVec = ((pFR + pRR) * 0.5f) - ((pFL + pRL) * 0.5f);
        Vector3 fwdVec = ((pFL + pFR) * 0.5f) - ((pRL + pRR) * 0.5f);
        Vector3 rawNormal = Vector3.Cross(fwdVec, rightVec);
        if (rawNormal.y < 0f) rawNormal = -rawNormal;
        rawNormal = rawNormal.sqrMagnitude > 1e-4f ? rawNormal.normalized : Vector3.up;

        clampedNormal = Vector3.RotateTowards(Vector3.up, rawNormal, maxTiltDeg * Mathf.Deg2Rad, 0f).normalized;

        float avgY = (yFL + yFR + yRL + yRR) * 0.25f;
        SampleGroundSurface(x, z, out _, out _, out bool isRoad);
        supportY = Mathf.Max(yC, avgY) - (isRoad ? 0.005f : 0.025f);

        float ny = Mathf.Max(0.25f, clampedNormal.y);
        float maxPen = 0f;
        Vector3[] offs = { offFL, offFR, offRL, offRR };
        float[] ys = { yFL, yFR, yRL, yRR };
        for (int i = 0; i < 4; i++)
        {
            float planeY = supportY - (clampedNormal.x * offs[i].x + clampedNormal.z * offs[i].z) / ny;
            float depth = ys[i] - planeY;
            if (depth > maxPen) maxPen = depth;
        }
        if (maxPen > 0.18f)
            supportY += (maxPen - 0.18f);
    }

    void OnGUI()
    {
        if (!IsInitialized || World == null) return;
        if (IsPhysicsLabActive || IsOceanLabActive || IsPaintLabActive || IsDestructLabActive || IsModLabActive || IsAudioLabActive) return;
        if (Stage8Capture.IsCapturing) return;

        if (whiteTex == null)
        {
            whiteTex = new Texture2D(1, 1);
            whiteTex.SetPixel(0, 0, Color.white);
            whiteTex.Apply();
        }

        Camera cam = cameraController != null ? cameraController.cam : Camera.main;
        if (cam != null && !IsLlmArenaActive)
        {
            for (int i = 0; i < TankVisuals.Count; i++)
            {
                var tv = TankVisuals[i];
                ref readonly TankSnapshot snap = ref World.CurrTankSnapshots[i];
                if (snap.Alive == 0) continue;

                bool showCover = tv.Kind != UnitKind.Tank && tv.Kind != UnitKind.Drone && snap.Cover != CoverKind.None;
                bool showCooldown = tv.Kind == UnitKind.Drone && snap.ReloadTicks > 0;
                bool showBar = SelectedUnitIds.Contains(tv.UnitId) || snap.Hp < snap.MaxHp || showCooldown;
                if (!showBar && !showCover) continue;

                Vector3 worldTop = tv.Kind == UnitKind.Drone
                    ? tv.DroneWorldPos + new Vector3(0f, 1.15f, 0f)
                    : tv.Root.transform.position + new Vector3(0f, tv.Kind == UnitKind.Tank ? 3.0f : 2.35f, 0f);
                Vector3 sp = cam.WorldToScreenPoint(worldTop);
                if (sp.z <= 0f) continue;

                float guiX = sp.x;
                float guiY = Screen.height - sp.y;
                if (showBar)
                {
                    float bw = tv.Kind == UnitKind.Tank ? 34f : 24f;
                    float bh = 4f;
                    float frac = Mathf.Clamp01((float)snap.Hp / Mathf.Max(1, snap.MaxHp));

                    GUI.color = new Color(0f, 0f, 0f, 0.72f);
                    GUI.DrawTexture(new Rect(guiX - bw * 0.5f - 1f, guiY - 1f, bw + 2f, bh + 2f), whiteTex);
                    GUI.color = snap.Team == Team.Blue ? new Color(0.25f, 0.85f, 1f, 0.95f) : new Color(1f, 0.35f, 0.28f, 0.95f);
                    GUI.DrawTexture(new Rect(guiX - bw * 0.5f, guiY, bw * frac, bh), whiteTex);
                }
                if (showCooldown)
                {
                    float sec = snap.ReloadTicks * FixedSimDt;
                    GUI.color = new Color(1f, 0.78f, 0.24f, 0.98f);
                    GUI.Label(new Rect(guiX + 16f, guiY - 8f, 88f, 18f), $"冷却中 {sec:0.0}s");
                }
                if (showCover)
                {
                    string tag = snap.Cover == CoverKind.Prone ? "P" : (snap.Cover == CoverKind.Crater ? "O" : "C");
                    GUI.color = snap.Cover == CoverKind.Prone
                        ? new Color(1f, 0.86f, 0.25f, 0.98f)
                        : (snap.Cover == CoverKind.Crater ? new Color(0.45f, 1f, 0.55f, 0.98f) : new Color(0.28f, 0.94f, 1f, 0.98f));
                    GUI.Label(new Rect(guiX + 14f, guiY - 8f, 22f, 18f), tag);
                }
                GUI.color = Color.white;
            }
        }

        // Top & bottom HUD bars (toggleable via [H] like 8A-1F; suppressed while 10A Multi-Map HUD owns screen)
        bool showHud = debugOverlay == null || debugOverlay.showHud;
        if (!IsAutomatedMode && !IsMultiMapActive && !IsLlmArenaActive && showHud)
        {
            int blueAlive = World.CountAlive(Team.Blue);
            int redAlive = World.CountAlive(Team.Red);
            int blueTotal = 0, redTotal = 0;
            for (int u = 0; u < World.TankCount; u++)
            {
                if (World.Tanks[u].Team == Team.Blue) blueTotal++;
                else redTotal++;
            }
            string weatherCn = stage8Controller == null ? "正午" :
                (stage8Controller.currentState == "aurora" ? "极光夜" :
                (stage8Controller.currentState == "rain" ? (stage8Controller.freezeRipples ? "雨停(K)" : "暴雨") : "正午"));
            string qualCn = stage8Controller == null ? "高" :
                (stage8Controller.qualityIndex >= 2 ? "高" : (stage8Controller.qualityIndex == 1 ? "中" : "低"));
            string vsyncTag = QualitySettings.vSyncCount > 0 ? "ON" : "OFF";
            string amTag = (inputController != null && inputController.IsAttackGroundArmed) ? " | [G]强制开火:点击空地" : ((inputController != null && inputController.IsAttackMoveArmed) ? " | [A]攻击移动:点击目标" : "");
            float topBarW = Mathf.Min(1280f, Screen.width - 276f);
            GUI.color = new Color(0.05f, 0.07f, 0.1f, 0.78f);
            GUI.DrawTexture(new Rect(12f, 10f, topBarW, 30f), whiteTex);
            GUI.color = Color.white;
            string cityTag = (CityDistrict != null && CityDistrict.IsActive) ? $" | 街区:{CityDistrict.BuildingCount}栋 Seed:{CityDistrict.CurrentSeed}" : "";
            GUI.Label(new Rect(22f, 15f, topBarW - 18f, 24f),
                $"DWD 9F (Unity 6.7) | Blue:{blueAlive}/{blueTotal} Red:{redAlive}/{redTotal} | Sim:{LastSimStepMs:0.00}ms | FPS:{smoothedFps:0}(Low:{low1Fps:0}) [F8]VSync:{vsyncTag} | 天气:{weatherCn}{cityTag}{amTag}");

            Rect lightsRect = GetLightsButtonRect();
            Rect resetRect = GetResetButtonRect();
            Rect cityRebuildRect = GetCityRebuildButtonRect();
            Rect cityDensityRect = GetCityDensityButtonRect();
            GUI.color = HeadlightsEnabled ? new Color(0.24f, 0.34f, 0.16f, 0.92f) : new Color(0.14f, 0.17f, 0.22f, 0.92f);
            GUI.DrawTexture(lightsRect, whiteTex);
            GUI.color = Color.white;
            if (GUI.Button(lightsRect, $"灯光[T]: {(HeadlightsEnabled ? "开" : "关")}"))
                ToggleHeadlights();

            GUI.color = new Color(0.32f, 0.18f, 0.14f, 0.92f);
            GUI.DrawTexture(resetRect, whiteTex);
            GUI.color = Color.white;
            if (GUI.Button(resetRect, "重置[R]"))
                ResetMatch();

            GUI.color = new Color(0.16f, 0.26f, 0.34f, 0.92f);
            GUI.DrawTexture(cityRebuildRect, whiteTex);
            GUI.color = Color.white;
            if (GUI.Button(cityRebuildRect, "重建街区[B]"))
                RebuildCityRandom();

            GUI.color = new Color(0.20f, 0.22f, 0.28f, 0.92f);
            GUI.DrawTexture(cityDensityRect, whiteTex);
            GUI.color = Color.white;
            string densLabel = cityTargetCount > 0 ? $"建筑:{cityTargetCount}栋" : "街区:关";
            if (GUI.Button(cityDensityRect, densLabel) && !IsLockstepActive)
                CycleCityDensity();

            if (!IsLockstepActive && !IsMultiMapActive && LockstepController != null)
            {
                Rect lanRect = GetLanButtonRect();
                GUI.color = new Color(0.12f, 0.34f, 0.28f, 0.94f);
                GUI.DrawTexture(lanRect, whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(lanRect, "9D 双机联机前哨争夺 [N]"))
                    LockstepController.ToggleLobby();
            }

            if (!IsLockstepActive && !IsMultiMapActive && MultiMapController != null)
            {
                Rect mmRect = GetMultiMapButtonRect();
                GUI.color = new Color(0.18f, 0.26f, 0.42f, 0.94f);
                GUI.DrawTexture(mmRect, whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(mmRect, "10A 双地图前后台 [M]"))
                    MultiMapController.EnterInteractiveMode();
            }

            if (!IsLockstepActive && !IsMultiMapActive && !IsPhysicsLabActive && LlmController != null)
            {
                Rect llmRect = GetLlmButtonRect();
                GUI.color = IsLlmDirectorActive ? new Color(0.16f, 0.42f, 0.34f, 0.94f) : new Color(0.22f, 0.24f, 0.38f, 0.94f);
                GUI.DrawTexture(llmRect, whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(llmRect, "10B 本地模型战术测试 [F8]"))
                    LlmController.ToggleActive();
            }

            if (!IsLockstepActive && !IsMultiMapActive && !IsLlmArenaActive && PhysicsLabController != null)
            {
                Rect phRect = GetPhysLabButtonRect();
                GUI.color = new Color(0.32f, 0.24f, 0.14f, 0.94f);
                GUI.DrawTexture(phRect, whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(phRect, "11 RTS物理规则实验室 [F6]"))
                    PhysicsLabController.ToggleActive();
            }

            if (!IsLockstepActive && !IsMultiMapActive && !IsLlmArenaActive && !IsPhysicsLabActive && OceanLabController != null)
            {
                Rect ocRect = GetOceanLabButtonRect();
                GUI.color = new Color(0.12f, 0.30f, 0.42f, 0.94f);
                GUI.DrawTexture(ocRect, whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(ocRect, "12 狂风巨浪与工兵 [F10]"))
                    OceanLabController.ToggleActive();
            }

            if (!IsLockstepActive && !IsMultiMapActive && !IsLlmArenaActive && !IsPhysicsLabActive && !IsOceanLabActive && PaintLabController != null)
            {
                Rect pRect = GetPaintLabButtonRect();
                GUI.color = new Color(0.28f, 0.22f, 0.40f, 0.94f);
                GUI.DrawTexture(pRect, whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(pRect, "13 自由涂鸦连续性 [F9]"))
                    PaintLabController.ToggleActive();
            }

            if (!IsLockstepActive && !IsMultiMapActive && !IsLlmArenaActive && !IsPhysicsLabActive && !IsOceanLabActive && DestructLabController != null)
            {
                Rect dRect = GetDestructLabButtonRect();
                GUI.color = new Color(0.38f, 0.18f, 0.18f, 0.94f);
                GUI.DrawTexture(dRect, whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(dRect, "14 多风格建筑破坏 [F12]"))
                    DestructLabController.ToggleActive();
            }

            if (!IsLockstepActive && !IsMultiMapActive && !IsLlmArenaActive && !IsPhysicsLabActive && !IsOceanLabActive && ModLabController != null)
            {
                Rect modRect = GetModLabButtonRect();
                GUI.color = new Color(0.18f, 0.34f, 0.44f, 0.94f);
                GUI.DrawTexture(modRect, whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(modRect, "15 MOD三层架构验证 [F5]"))
                    ModLabController.ToggleActive();
            }
            if (!IsLockstepActive && !IsMultiMapActive && !IsLlmArenaActive && !IsPhysicsLabActive && !IsOceanLabActive && AudioLabController != null)
            {
                Rect audioRect = GetAudioLabButtonRect();
                GUI.color = new Color(0.20f, 0.36f, 0.30f, 0.94f);
                GUI.DrawTexture(audioRect, whiteTex);
                GUI.color = Color.white;
                if (GUI.Button(audioRect, "16 物理音效/战地语音 [F7]"))
                    AudioLabController.ToggleActive();
            }

            GUI.color = new Color(0.05f, 0.07f, 0.1f, 0.68f);
            GUI.DrawTexture(new Rect(12f, Screen.height - 34f, 1340f, 24f), whiteTex);
            GUI.color = new Color(0.92f, 0.95f, 0.98f, 0.95f);
            GUI.Label(new Rect(20f, Screen.height - 31f, 1320f, 20f),
                "LMB:Select/Box | A+Click:AttackMove | RMB Click:Move/Attack | RMB Drag:Rotate | Space:Stop | Tab:AutoBattle | T:Lights | R:Reset | WASD/QE/1-5/Home:Cam | F1-F3/L/K/F/G:Weather | F4:Debug | H:HUD | F11:Full");
            GUI.color = Color.white;
        }
    }
}
