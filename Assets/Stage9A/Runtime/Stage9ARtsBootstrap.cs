using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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
    public int GroundMarksEmitted => GroundMarks != null ? GroundMarks.EmittedCount : 0;
    public int RoadMarksSkipped => GroundMarks != null ? GroundMarks.RoadSkippedCount : 0;
    public FixVec2 LastMoveOrderPos { get; private set; }
    public bool HasLastMoveOrder { get; private set; }
    public bool AutoBattleEnabled { get; private set; }
    public bool HeadlightsEnabled { get; private set; } = true;
    int lastAutoBattleIssueTick = -100;
    byte[] cachedGridBytes;
    string cachedTapeJson;

    Rect GetLightsButtonRect() => new Rect(Screen.width - 252f, 10f, 128f, 30f);
    Rect GetResetButtonRect() => new Rect(Screen.width - 116f, 10f, 104f, 30f);

    float simAccumulator;
    const float FixedSimDt = 0.05f; // 20 Hz
    readonly List<SimEvent> eventBuffer = new List<SimEvent>(128);
    readonly Stopwatch stepStopwatch = new Stopwatch();
    double simMsAccum;
    int simStepCount;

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
        public readonly Stage9AGroundMarks.TrackRibbonState TrackRibbon = new Stage9AGroundMarks.TrackRibbonState(4);
    }

    public static float ToFloat(Fix32 v) => v.Raw * FixInv;
    public static Vector3 ToWorldPos(FixVec2 p, float y = 0f) => new Vector3(p.X.Raw * FixInv, y, p.Z.Raw * FixInv);
    public static float SimAngleToUnityYaw(Fix32 rad) => -90f - (rad.Raw * FixInv) * Mathf.Rad2Deg;

    void Awake()
    {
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
                string.Equals(args[i], "--infantry-showcase", StringComparison.OrdinalIgnoreCase))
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

        if (IsAutomatedMode)
        {
            // BenchmarkRunner drives initialization and replay/benchmark explicitly
            return;
        }

        InitializeMatchFromStreamingAssets();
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

        MapGrid = SimMapGrid.LoadFromBytes(cachedGridBytes);
        CommandTape tape = CommandTape.FromJson(cachedTapeJson);
        InitializeFromGridAndUnits(MapGrid, tape, includeInfantry: true);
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
        AutoBattleEnabled = false;
        HasLastMoveOrder = false;
        lastAutoBattleIssueTick = -100;
        vfxController?.ResetAll();
        InitializeMatchFromStreamingAssets();
    }

    public bool IsPointerOverHud(Vector2 inputSystemScreenPos)
    {
        if (IsAutomatedMode) return false;
        if (debugOverlay != null && !debugOverlay.showHud) return false;
        Vector2 guiPt = new Vector2(inputSystemScreenPos.x, Screen.height - inputSystemScreenPos.y);
        return GetLightsButtonRect().Contains(guiPt) || GetResetButtonRect().Contains(guiPt);
    }

    public void InitializeFromGridAndUnits(SimMapGrid grid, CommandTape tape, bool includeInfantry = false)
    {
        MapGrid = grid;
        MapGrid.ClearDynamic();
        World = new SimWorld(MapGrid, SimConfig.CreateDefault(), tape.Seed);
        for (int i = 0; i < tape.Units.Count; i++)
        {
            var u = tape.Units[i];
            World.SpawnTank(u.Team, new FixVec2(Fix32.FromRaw(u.PosXRaw), Fix32.FromRaw(u.PosZRaw)), Fix32.FromRaw(u.FacingRaw));
        }
        if (includeInfantry)
            World.SpawnCombinedArmsInfantry();

        ClearVisuals();
        BuildAllTankVisuals();
        IsInitialized = true;
    }

    public void InitializeCustomMatch(SimMapGrid grid, uint seed, Action<SimWorld> populate)
    {
        MapGrid = grid;
        MapGrid.ClearDynamic();
        World = new SimWorld(MapGrid, SimConfig.CreateDefault(), seed);
        populate?.Invoke(World);
        ClearVisuals();
        BuildAllTankVisuals();
        IsInitialized = true;
    }

    void EnsureGroundMarks()
    {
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

        // Selection ring
        var ringGo = new GameObject("SelectionRing");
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

    void EnqueueTargetPosCommand(CommandType type, FixVec2 targetPos)
    {
        if (SelectedUnitIds.Count == 0 || World == null) return;
        var ids = new int[SelectedUnitIds.Count];
        SelectedUnitIds.CopyTo(ids);
        Array.Sort(ids);
        LastMoveOrderPos = targetPos;
        HasLastMoveOrder = true;
        World.EnqueueCommand(new SimCommand
        {
            ExecuteTick = World.CurrentTick + World.Config.CommandDelayTicks,
            Type = type,
            Team = Team.Blue,
            TargetPos = targetPos,
            TargetUnitId = -1,
            UnitIds = ids
        });
    }

    public void IssueAttackCommand(int targetEnemyId)
    {
        if (SelectedUnitIds.Count == 0 || World == null) return;
        var ids = new int[SelectedUnitIds.Count];
        SelectedUnitIds.CopyTo(ids);
        Array.Sort(ids);
        World.EnqueueCommand(new SimCommand
        {
            ExecuteTick = World.CurrentTick + World.Config.CommandDelayTicks,
            Type = CommandType.AttackUnit,
            Team = Team.Blue,
            TargetPos = FixVec2.Zero,
            TargetUnitId = targetEnemyId,
            UnitIds = ids
        });
    }

    public void IssueStopCommand()
    {
        if (SelectedUnitIds.Count == 0 || World == null) return;
        var ids = new int[SelectedUnitIds.Count];
        SelectedUnitIds.CopyTo(ids);
        Array.Sort(ids);
        World.EnqueueCommand(new SimCommand
        {
            ExecuteTick = World.CurrentTick + World.Config.CommandDelayTicks,
            Type = CommandType.Stop,
            Team = Team.Blue,
            TargetPos = FixVec2.Zero,
            TargetUnitId = -1,
            UnitIds = ids
        });
    }

    public void ToggleAutoBattle()
    {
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
            if (id >= 0 && id < World.TankCount && World.Tanks[id].Alive != 0 && World.Tanks[id].Team == Team.Blue)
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
        if (!IsInitialized || IsAutomatedMode || World == null) return;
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
                    if (ev.UnitKind != UnitKind.Tank)
                        vfxController.SpawnBulletImpact(new Vector3(wp.x, wp.y + 1.15f, wp.z));
                    else
                        vfxController.SpawnExplosion(new Vector3(wp.x, wp.y + 1.15f, wp.z), 1.0f);
                }
                else if (ev.Type == SimEventType.Destroyed)
                {
                    if (ev.UnitKind == UnitKind.Tank)
                        vfxController.SpawnExplosion(new Vector3(wp.x, wp.y + 1.72f, wp.z), 2.4f);
                    else
                        vfxController.SpawnBulletImpact(new Vector3(wp.x, wp.y + 0.9f, wp.z));
                }
                else if (ev.Type == SimEventType.CoverBlock)
                {
                    CoverBlocksCount++;
                    vfxController.SpawnCoverSpark(new Vector3(wp.x, wp.y + 1.05f, wp.z));
                }
            }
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
        if (frameDt > 0f) headlightCullAccum += frameDt;
        UpdateActiveHeadlights();
    }

    void ApplyTankPose(TankVisual tv, in TankSnapshot prev, in TankSnapshot curr, float alpha, float frameDt)
    {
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

        float x = Mathf.Lerp(ToFloat(prev.Pos.X), ToFloat(curr.Pos.X), alpha);
        float z = Mathf.Lerp(ToFloat(prev.Pos.Z), ToFloat(curr.Pos.Z), alpha);
        float hullYaw = Mathf.LerpAngle(SimAngleToUnityYaw(prev.HullAngle), SimAngleToUnityYaw(curr.HullAngle), alpha);
        float turretYaw = Mathf.LerpAngle(SimAngleToUnityYaw(prev.TurretAngle), SimAngleToUnityYaw(curr.TurretAngle), alpha);

        SampleTankSupportPose(x, z, hullYaw, out float gy, out Vector3 gNormal);

        tv.Root.transform.position = new Vector3(x, gy, z);
        tv.GroundPos = tv.Root.transform.position;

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
            ApplyTankBurnMpb(tv, 1f, 1f);
            // Subtle battle-wreck tilt
            tv.TurretPivot.localRotation *= Quaternion.Euler(7f, 18f, -5f);
        }
        else if (!alive && tv.IsBurnWreck && frameDt > 0f)
        {
            tv.BurnAge += frameDt;
            float glow = Mathf.Clamp01(1f - tv.BurnAge / 15f);
            ApplyTankBurnMpb(tv, 1f, glow);
            if (glow <= 0.001f) tv.IsBurnWreck = false;
        }

        // Moving track dust & 4-track low-poly sand ruts
        if (frameDt > 0f && alive)
        {
            float td = ToFloat(curr.TrackDist);
            float moved = td - tv.LastTrackDist;
            tv.LastTrackDist = td;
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

    public static void SampleGroundSurface(float x, float z, out float y, out Vector3 normal, out bool isHardRoad)
    {
        if (Physics.Raycast(new Vector3(x, 200f, z), Vector3.down, out RaycastHit hit, 400f, Stage8Layers.GroundMask, QueryTriggerInteraction.Ignore))
        {
            y = hit.point.y;
            normal = hit.normal.sqrMagnitude > 1e-4f ? hit.normal.normalized : Vector3.up;
            string cname = hit.collider != null ? hit.collider.gameObject.name : "";
            isHardRoad = cname.IndexOf("Road", StringComparison.OrdinalIgnoreCase) >= 0
                || cname.IndexOf("Lake", StringComparison.OrdinalIgnoreCase) >= 0
                || y <= -1.48f;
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
        if (Stage8Capture.IsCapturing) return;

        if (whiteTex == null)
        {
            whiteTex = new Texture2D(1, 1);
            whiteTex.SetPixel(0, 0, Color.white);
            whiteTex.Apply();
        }

        Camera cam = cameraController != null ? cameraController.cam : Camera.main;
        if (cam != null)
        {
            for (int i = 0; i < TankVisuals.Count; i++)
            {
                var tv = TankVisuals[i];
                ref readonly TankSnapshot snap = ref World.CurrTankSnapshots[i];
                if (snap.Alive == 0) continue;

                bool showCover = tv.Kind != UnitKind.Tank && snap.Cover != CoverKind.None;
                bool showBar = SelectedUnitIds.Contains(tv.UnitId) || snap.Hp < snap.MaxHp;
                if (!showBar && !showCover) continue;

                Vector3 worldTop = tv.Root.transform.position + new Vector3(0f, tv.Kind == UnitKind.Tank ? 3.0f : 2.35f, 0f);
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
                if (showCover)
                {
                    string tag = snap.Cover == CoverKind.Prone ? "P" : "C";
                    GUI.color = snap.Cover == CoverKind.Prone
                        ? new Color(1f, 0.86f, 0.25f, 0.98f)
                        : new Color(0.28f, 0.94f, 1f, 0.98f);
                    GUI.Label(new Rect(guiX + 14f, guiY - 8f, 22f, 18f), tag);
                }
                GUI.color = Color.white;
            }
        }

        // Top & bottom HUD bars (toggleable via [H] like 8A-1F)
        bool showHud = debugOverlay == null || debugOverlay.showHud;
        if (!IsAutomatedMode && showHud)
        {
            int blueAlive = World.CountAlive(Team.Blue);
            int redAlive = World.CountAlive(Team.Red);
            int blueTotal = 0, redTotal = 0;
            for (int u = 0; u < World.TankCount; u++)
            {
                if (World.Tanks[u].Team == Team.Blue) blueTotal++;
                else redTotal++;
            }
            float fps = 1f / Mathf.Max(Time.unscaledDeltaTime, 0.0001f);
            string weatherCn = stage8Controller == null ? "正午" :
                (stage8Controller.currentState == "aurora" ? "极光夜" :
                (stage8Controller.currentState == "rain" ? (stage8Controller.freezeRipples ? "雨停(K)" : "暴雨") : "正午"));
            string qualCn = stage8Controller == null ? "高" :
                (stage8Controller.qualityIndex >= 2 ? "高" : (stage8Controller.qualityIndex == 1 ? "中" : "低"));

            string amTag = (inputController != null && inputController.IsAttackMoveArmed) ? " | [A]攻击移动:点击目标" : "";
            float topBarW = Mathf.Min(1180f, Screen.width - 276f);
            GUI.color = new Color(0.05f, 0.07f, 0.1f, 0.78f);
            GUI.DrawTexture(new Rect(12f, 10f, topBarW, 30f), whiteTex);
            GUI.color = Color.white;
            GUI.Label(new Rect(22f, 15f, topBarW - 18f, 24f),
                $"DWD 9A (Unity 6.7 + Dwd.SimCore 20Hz) | Blue: {blueAlive}/{blueTotal}  Red: {redAlive}/{redTotal} | Tick: {World.CurrentTick} | Sim: {LastSimStepMs:0.00}ms | FPS: {fps:0} | 天气:{weatherCn} | 画质:{qualCn} | 灯光[T]:{(HeadlightsEnabled ? "开" : "关")} | [Tab]自动对攻:{(AutoBattleEnabled ? "ON" : "OFF")}{amTag}");

            Rect lightsRect = GetLightsButtonRect();
            Rect resetRect = GetResetButtonRect();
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

            GUI.color = new Color(0.05f, 0.07f, 0.1f, 0.68f);
            GUI.DrawTexture(new Rect(12f, Screen.height - 34f, 1340f, 24f), whiteTex);
            GUI.color = new Color(0.92f, 0.95f, 0.98f, 0.95f);
            GUI.Label(new Rect(20f, Screen.height - 31f, 1320f, 20f),
                "LMB:Select/Box | A+Click:AttackMove | RMB Click:Move/Attack | RMB Drag:Rotate | Space:Stop | Tab:AutoBattle | T:Lights | R:Reset | WASD/QE/1-5/Home:Cam | F1-F3/L/K/F/G:Weather | F4:Debug | H:HUD | F11:Full");
            GUI.color = Color.white;
        }
    }
}
