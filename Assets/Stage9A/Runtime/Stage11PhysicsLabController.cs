using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Dwd.SimCore;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

/// <summary>
/// Stage 11: Interactive 3D RTS Material Physics, Terramechanics, Vortex & Logistics Emergence Lab
/// + Automated headless/standalone verification benchmark (--bench11-physics).
/// Strictly presentation + input layer: all physical state lives in Dwd.SimCore.PhysicsWorld.
/// </summary>
public class Stage11PhysicsLabController : MonoBehaviour
{
    public Stage9ARtsBootstrap bootstrap;

    public bool IsActive { get; private set; }
    public PhysicsWorld PhysicsWorld { get; private set; }
    public PhysicsScenarioId CurrentScenario { get; private set; } = PhysicsScenarioId.SandBogAndModularSwap;

    const float FixedSimDt = 0.05f; // 20 Hz
    const float InspectorWidthLogical = 415f;
    // Offset display into open east desert plain away from central Stage8F pond/trees/SR71 smoke
    const float WorldOffsetX = 92f;
    const float WorldOffsetZ = -10f;

    bool isPaused;
    float simSpeed = 1.0f;
    float simAccum;
    int selectedUnitId = 0;
    float userScaleMul = 1.0f;

    // Sandbox module builder selections (Scenario 7)
    ChassisModuleId sbChassis = ChassisModuleId.MediumHull;
    MobilityModuleId sbMobility = MobilityModuleId.HeavyWheels;
    EngineModuleId sbEngine = EngineModuleId.TurboDiesel;
    TurretWeaponModuleId sbWeapon = TurretWeaponModuleId.ApdsCannon;
    ArmorPresetId sbArmor = ArmorPresetId.CompositeIFV;

    // 3D Scene visual objects
    GameObject labRoot;
    GameObject tornadoGo;
    readonly List<Transform> tornadoRings = new List<Transform>(6);
    readonly List<UnitVis> unitVisuals = new List<UnitVis>(64);
    readonly List<ActiveFxBeam> activeBeams = new List<ActiveFxBeam>(32);
    readonly List<GameObject> activeProjectiles = new List<GameObject>(64);
    readonly List<PhysicsRenderEvent> eventScratch = new List<PhysicsRenderEvent>(128);
    readonly Stopwatch simSw = new Stopwatch();
    double lastStepMs;
    double accumStepMs;
    int stepSamples;

    // Shared materials
    Material sandMat;
    Material waterMat;
    Material roadMat;
    Material matBlue;
    Material matRed;
    Material matTruck;
    Material matReflectivePod;
    Material matDark;
    Material matVortex;
    Material fxLaserMat;
    Material fxFlameMat;
    Material fxAcidMat;
    Material fxRescueMat;
    Material fxShellMat;
    Material fxExplodeMat;

    // UI Styles
    Texture2D whiteTex;
    GUIStyle titleStyle;
    GUIStyle sectionStyle;
    GUIStyle bodyStyle;
    GUIStyle smallStyle;
    GUIStyle btnStyle;
    GUIStyle worldTagStyle;

    class UnitVis
    {
        public int UnitId;
        public GameObject Root;
        public Transform BodyPivot;
        public Transform TurretPivot;
        public MeshRenderer[] TintRenderers;
        public MeshRenderer FireIndicator;
        public MeshRenderer AcidIndicator;
        public GameObject WreckSmokeMarker;
        public MaterialPropertyBlock Mpb;
        public ChassisModuleId CachedChassis;
        public MobilityModuleId CachedMobility;
        public TurretWeaponModuleId CachedWeapon;
        public ArmorPresetId CachedArmor;
    }

    class ActiveFxBeam
    {
        public GameObject Go;
        public LineRenderer Lr;
        public float ExpireAt;
        public bool ExpandSphere;
    }

    float GetUiScale()
    {
        if (bootstrap != null && bootstrap.IsAutomatedMode)
        {
            return Mathf.Clamp(Screen.height / 920f, 0.92f, 1.25f);
        }
        float resScale = Mathf.Max(Screen.height / 860f, Screen.width / 1520f);
        return Mathf.Clamp(resScale * userScaleMul, 0.95f, 1.45f);
    }

    public bool IsPointerOverGui(Vector2 guiPt)
    {
        if (!IsActive) return false;
        float s = GetUiScale();
        Vector2 p = new Vector2(guiPt.x / s, guiPt.y / s);
        float sw = Screen.width / s;
        float sh = Screen.height / s;
        if (p.y <= 48f) return true;
        if (p.x >= sw - InspectorWidthLogical - 14f) return true;
        if (CurrentScenario == PhysicsScenarioId.FreeModularSandbox && p.x <= 340f && p.y <= 345f) return true;
        if (p.y >= sh - 34f) return true;
        return false;
    }

    void Start()
    {
        if (bootstrap == null) bootstrap = GetComponent<Stage9ARtsBootstrap>();
        if (HasFlag("--physlab") && !HasFlag("--bench11-physics"))
        {
            EnterPhysicsLab(PhysicsScenarioId.SandBogAndModularSwap);
        }
    }

    public void ToggleActive()
    {
        if (IsActive) ExitPhysicsLab();
        else EnterPhysicsLab(CurrentScenario);
    }

    public void EnterPhysicsLab(PhysicsScenarioId scenario = PhysicsScenarioId.SandBogAndModularSwap)
    {
        if (bootstrap == null) bootstrap = GetComponent<Stage9ARtsBootstrap>();
        if (bootstrap != null)
        {
            bootstrap.CityDistrict?.Clear();
            if (bootstrap.stage8Controller != null)
            {
                bootstrap.stage8Controller.SetState("noon");
                bootstrap.stage8Controller.SetStressTankCount(0);
                bootstrap.stage8Controller.SelectCamera(-1);
                if (bootstrap.stage8Controller.tankRoot != null)
                    bootstrap.stage8Controller.tankRoot.SetActive(false);
            }
        }

        IsActive = true;
        Application.runInBackground = true;
        LoadScenario(scenario);
    }

    public void ExitPhysicsLab()
    {
        IsActive = false;
        ClearLabVisuals();
        if (bootstrap != null && !bootstrap.IsAutomatedMode)
            bootstrap.ResetMatch();
    }

    public void LoadScenario(PhysicsScenarioId scenario)
    {
        CurrentScenario = scenario;
        PhysicsWorld = PhysicsScenarioFactory.CreateScenario(scenario, 0x11002026u);
        isPaused = false;
        simAccum = 0f;
        accumStepMs = 0.0;
        stepSamples = 0;

        // Default auto-focused unit per scenario so Inspector immediately explains the highlight!
        if (scenario == PhysicsScenarioId.SandBogAndModularSwap) selectedUnitId = 3;      // Swapped HeavySiegeTurret IFV
        else if (scenario == PhysicsScenarioId.AcidPlusFragCombo) selectedUnitId = 4;     // Target C (Acid+Frag)
        else if (scenario == PhysicsScenarioId.LaserVsFlameAndReflectiveCoat) selectedUnitId = 0; // ReflectivePolymer vs Laser
        else if (scenario == PhysicsScenarioId.TornadoVortexEmergence) selectedUnitId = 1; // Top-heavy IFV
        else if (scenario == PhysicsScenarioId.ThermalToBogAndLogisticsRescue) selectedUnitId = 0; // Rescued IFV
        else if (scenario == PhysicsScenarioId.ArmorBoundaryAndCookOff) selectedUnitId = 2; // CookOff target
        else selectedUnitId = 0;

        RebuildLabVisuals();
        SuppressAmbientSceneSmoke();
        FocusScenarioCamera(scenario);
    }

    void SuppressAmbientSceneSmoke()
    {
        var pss = FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None);
        for (int i = 0; i < pss.Length; i++)
        {
            if (pss[i] == null) continue;
            if (labRoot != null && pss[i].transform.IsChildOf(labRoot.transform)) continue;
            pss[i].Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            pss[i].gameObject.SetActive(false);
        }
    }

    void FocusScenarioCamera(PhysicsScenarioId scenario)
    {
        if (bootstrap == null || bootstrap.cameraController == null) return;
        // Shift look +10m East so 3D arena sits cleanly in left/center 75% away from the right Inspector panel
        Vector3 look;
        float dist;
        float yaw;
        switch (scenario)
        {
            case PhysicsScenarioId.SandBogAndModularSwap:
                look = new Vector3(WorldOffsetX + 34f, 0f, WorldOffsetZ + 0f);
                dist = 82f;
                yaw = 14f;
                break;
            case PhysicsScenarioId.AcidPlusFragCombo:
                look = new Vector3(WorldOffsetX + 26f, 0f, WorldOffsetZ + 0f);
                dist = 74f;
                yaw = 8f;
                break;
            case PhysicsScenarioId.LaserVsFlameAndReflectiveCoat:
                look = new Vector3(WorldOffsetX + 32f, 0f, WorldOffsetZ - 8f);
                dist = 86f;
                yaw = 10f;
                break;
            case PhysicsScenarioId.TornadoVortexEmergence:
                look = new Vector3(WorldOffsetX + 28f, 3f, WorldOffsetZ + 0f);
                dist = 74f;
                yaw = 12f;
                break;
            case PhysicsScenarioId.ThermalToBogAndLogisticsRescue:
                look = new Vector3(WorldOffsetX + 24f, 0f, WorldOffsetZ + 0f);
                dist = 72f;
                yaw = 16f;
                break;
            case PhysicsScenarioId.ArmorBoundaryAndCookOff:
                look = new Vector3(WorldOffsetX + 26f, 0f, WorldOffsetZ + 0f);
                dist = 68f;
                yaw = 12f;
                break;
            default:
                look = new Vector3(WorldOffsetX + 20f, 0f, WorldOffsetZ - 2f);
                dist = 98f;
                yaw = 12f;
                break;
        }
        bootstrap.cameraController.FocusPoint(look, dist, yaw);
    }

    void Update()
    {
        if (!IsActive || PhysicsWorld == null) return;
        if (bootstrap != null && bootstrap.IsAutomatedMode) return;

        var kb = Keyboard.current;
        if (kb != null)
        {
            if (kb.f6Key.wasPressedThisFrame) { ExitPhysicsLab(); return; }
            if (kb.pKey.wasPressedThisFrame) isPaused = !isPaused;
            if (kb.rKey.wasPressedThisFrame) { LoadScenario(CurrentScenario); return; }
            if (kb.digit1Key.wasPressedThisFrame) { LoadScenario(PhysicsScenarioId.SandBogAndModularSwap); return; }
            if (kb.digit2Key.wasPressedThisFrame) { LoadScenario(PhysicsScenarioId.AcidPlusFragCombo); return; }
            if (kb.digit3Key.wasPressedThisFrame) { LoadScenario(PhysicsScenarioId.LaserVsFlameAndReflectiveCoat); return; }
            if (kb.digit4Key.wasPressedThisFrame) { LoadScenario(PhysicsScenarioId.TornadoVortexEmergence); return; }
            if (kb.digit5Key.wasPressedThisFrame) { LoadScenario(PhysicsScenarioId.ThermalToBogAndLogisticsRescue); return; }
            if (kb.digit6Key.wasPressedThisFrame) { LoadScenario(PhysicsScenarioId.ArmorBoundaryAndCookOff); return; }
            if (kb.digit7Key.wasPressedThisFrame) { LoadScenario(PhysicsScenarioId.FreeModularSandbox); return; }
        }

        HandleViewportClickSelection();

        if (!isPaused)
        {
            StepLabSimulation(Time.deltaTime * simSpeed);
        }
        SyncLabVisuals(Time.unscaledDeltaTime);
    }

    void HandleViewportClickSelection()
    {
        var mouse = Mouse.current;
        if (mouse == null || !mouse.leftButton.wasPressedThisFrame) return;
        Vector2 mp = mouse.position.ReadValue();
        Vector2 guiPt = new Vector2(mp.x, Screen.height - mp.y);
        if (IsPointerOverGui(guiPt)) return;

        Camera cam = bootstrap?.cameraController != null ? bootstrap.cameraController.cam : Camera.main;
        if (cam == null) return;
        Ray ray = cam.ScreenPointToRay(mp);
        float bestDist = float.MaxValue;
        int bestId = -1;
        for (int i = 0; i < PhysicsWorld.UnitCount; i++)
        {
            ref readonly var u = ref PhysicsWorld.Units[i];
            Vector3 wp = SimToWorld(u.Pos, ToF(u.Altitude));
            // Closest point to ray distance
            float proj = Vector3.Dot(wp - ray.origin, ray.direction);
            if (proj <= 0f) continue;
            Vector3 cp = ray.origin + ray.direction * proj;
            float rad = Vector3.Distance(cp, wp);
            if (rad < 5.5f && proj < bestDist)
            {
                bestDist = proj;
                bestId = i;
            }
        }
        if (bestId >= 0) selectedUnitId = bestId;
    }

    public void StepLabSimulation(float dt)
    {
        if (PhysicsWorld == null) return;
        simAccum += Mathf.Min(dt, 0.25f);
        int sub = 0;
        while (simAccum >= FixedSimDt && sub < 8)
        {
            simSw.Restart();
            PhysicsWorld.Step();
            simSw.Stop();
            lastStepMs = simSw.Elapsed.TotalMilliseconds;
            accumStepMs += lastStepMs;
            stepSamples++;
            simAccum -= FixedSimDt;
            sub++;

            PhysicsWorld.DrainRenderEvents(eventScratch);
            SpawnRenderFxEvents(eventScratch);
        }
    }

    // =========================================================================
    // Visual Creation, Terrain-Conforming Surfaces, VFX & Sync
    // =========================================================================
    static void SetupTransparentUnlit(Material m)
    {
        if (m == null) return;
        m.SetFloat("_Surface", 1f);
        m.SetFloat("_Blend", 0f);
        m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        m.SetInt("_ZWrite", 0);
        m.DisableKeyword("_ALPHATEST_ON");
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
    }

    void EnsureMaterials()
    {
        if (sandMat != null) return;
        Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
        Shader lit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");

        sandMat = new Material(unlit) { color = new Color(0.92f, 0.76f, 0.34f, 0.62f), renderQueue = 3010 };
        SetupTransparentUnlit(sandMat);
        waterMat = new Material(unlit) { color = new Color(0.14f, 0.62f, 0.88f, 0.68f), renderQueue = 3015 };
        SetupTransparentUnlit(waterMat);
        roadMat = new Material(unlit) { color = new Color(0.22f, 0.24f, 0.28f, 0.78f), renderQueue = 3012 };
        SetupTransparentUnlit(roadMat);

        matBlue = new Material(lit) { color = new Color(0.20f, 0.60f, 0.92f, 1f) };
        matRed = new Material(lit) { color = new Color(0.86f, 0.28f, 0.24f, 1f) };
        matTruck = new Material(lit) { color = new Color(0.94f, 0.64f, 0.14f, 1f) };
        matReflectivePod = new Material(lit) { color = new Color(0.76f, 0.90f, 0.96f, 1f) };
        matReflectivePod.SetFloat("_Metallic", 0.85f);
        matReflectivePod.SetFloat("_Smoothness", 0.96f);
        matDark = new Material(lit) { color = new Color(0.16f, 0.18f, 0.21f, 1f) };
        matVortex = new Material(unlit) { color = new Color(0.76f, 0.82f, 0.88f, 0.42f), renderQueue = 3150 };
        SetupTransparentUnlit(matVortex);

        fxLaserMat = new Material(unlit) { color = new Color(1.0f, 0.22f, 0.18f, 0.95f), renderQueue = 3160 };
        fxFlameMat = new Material(unlit) { color = new Color(1.0f, 0.56f, 0.10f, 0.62f), renderQueue = 3160 };
        SetupTransparentUnlit(fxFlameMat);
        fxAcidMat = new Material(unlit) { color = new Color(0.45f, 1.0f, 0.24f, 0.58f), renderQueue = 3160 };
        SetupTransparentUnlit(fxAcidMat);
        fxRescueMat = new Material(unlit) { color = new Color(0.24f, 0.92f, 1.0f, 0.95f), renderQueue = 3160 };
        fxShellMat = new Material(unlit) { color = new Color(1.0f, 0.92f, 0.45f, 1f), renderQueue = 3165 };
        fxExplodeMat = new Material(unlit) { color = new Color(1.0f, 0.42f, 0.08f, 0.52f), renderQueue = 3170 };
        SetupTransparentUnlit(fxExplodeMat);
    }

    void ClearLabVisuals()
    {
        unitVisuals.Clear();
        tornadoRings.Clear();
        activeBeams.Clear();
        activeProjectiles.Clear();
        tornadoGo = null;
        if (labRoot != null)
        {
            Destroy(labRoot);
            labRoot = null;
        }
    }

    void RebuildLabVisuals()
    {
        ClearLabVisuals();
        if (PhysicsWorld == null) return;
        EnsureMaterials();

        labRoot = new GameObject("Stage11_PhysicsLabRoot");

        // 1. Build terrain-conforming surface overlays (SoftSand / MudWater / HardRoad)
        BuildSurfaceMeshes(labRoot.transform);

        // 2. Build Tornado funnel object if needed
        BuildTornadoVisual(labRoot.transform);

        // 3. Build unit visuals matching their blueprint
        for (int i = 0; i < PhysicsWorld.UnitCount; i++)
        {
            EnsureUnitVisual(i);
        }

        SyncLabVisuals(0.016f);
    }

    void BuildSurfaceMeshes(Transform parent)
    {
        var tf = PhysicsWorld.Terrain;
        CreateSurfaceRegionMesh(parent, "Zone_SoftSand", tf, SurfaceType.SoftSand, sandMat, 0.14f);
        CreateSurfaceRegionMesh(parent, "Zone_MudWater", tf, SurfaceType.MudWater, waterMat, 0.16f);
        CreateSurfaceRegionMesh(parent, "Zone_HardRoad", tf, SurfaceType.HardRoad, roadMat, 0.10f);
    }

    static void CreateSurfaceRegionMesh(Transform parent, string name, PhysicsTerrainField tf, SurfaceType targetType, Material mat, float yLift)
    {
        var verts = new List<Vector3>(2048);
        var tris = new List<int>(3072);
        float cs = tf.CellSize.Raw / 65536f;
        float ox = (tf.OriginX.Raw / 65536f) + WorldOffsetX;
        float oz = (tf.OriginZ.Raw / 65536f) + WorldOffsetZ;

        for (int cz = 0; cz < tf.Height; cz++)
        {
            for (int cx = 0; cx < tf.Width; cx++)
            {
                if ((SurfaceType)tf.Surfaces[cz * tf.Width + cx] != targetType) continue;
                float x0 = ox + cx * cs;
                float z0 = oz + cz * cs;
                float x1 = x0 + cs;
                float z1 = z0 + cs;
                int b = verts.Count;
                verts.Add(new Vector3(x0, Stage9ARtsBootstrap.SampleBaseTerrainY(x0, z0) + yLift, z0));
                verts.Add(new Vector3(x1, Stage9ARtsBootstrap.SampleBaseTerrainY(x1, z0) + yLift, z0));
                verts.Add(new Vector3(x1, Stage9ARtsBootstrap.SampleBaseTerrainY(x1, z1) + yLift, z1));
                verts.Add(new Vector3(x0, Stage9ARtsBootstrap.SampleBaseTerrainY(x0, z1) + yLift, z1));
                tris.Add(b); tris.Add(b + 2); tris.Add(b + 1);
                tris.Add(b); tris.Add(b + 3); tris.Add(b + 2);
            }
        }

        if (verts.Count == 0) return;
        var mesh = new Mesh { name = name };
        if (verts.Count > 60000) mesh.indexFormat = IndexFormat.UInt32;
        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();

        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
    }

    void BuildTornadoVisual(Transform parent)
    {
        tornadoGo = new GameObject("TornadoVortex3D");
        tornadoGo.transform.SetParent(parent, false);
        tornadoRings.Clear();
        for (int r = 0; r < 6; r++)
        {
            float frac = r / 5f;
            float radius = Mathf.Lerp(4.2f, 15.5f, frac);
            float heightY = Mathf.Lerp(1.2f, 22f, frac);
            var ring = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Destroy(ring.GetComponent<Collider>());
            ring.name = $"Funnel_{r}";
            ring.transform.SetParent(tornadoGo.transform, false);
            ring.transform.localPosition = new Vector3(0f, heightY, 0f);
            ring.transform.localScale = new Vector3(radius * 2f, 0.75f, radius * 2f);
            var mr = ring.GetComponent<MeshRenderer>();
            mr.sharedMaterial = matVortex;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            tornadoRings.Add(ring.transform);
        }
        tornadoGo.SetActive(PhysicsWorld.Vortex.Active != 0);
    }

    void EnsureUnitVisual(int unitId)
    {
        if (unitId < unitVisuals.Count && unitVisuals[unitId] != null)
        {
            var cur = unitVisuals[unitId];
            ref readonly var u = ref PhysicsWorld.Units[unitId];
            if (cur.CachedChassis == u.Blueprint.Chassis &&
                cur.CachedMobility == u.Blueprint.Mobility &&
                cur.CachedWeapon == u.Blueprint.Weapon &&
                cur.CachedArmor == u.Blueprint.ArmorPreset)
                return;
            Destroy(cur.Root);
            unitVisuals[unitId] = BuildUnitVisual(unitId);
            return;
        }
        while (unitVisuals.Count <= unitId)
            unitVisuals.Add(null);
        unitVisuals[unitId] = BuildUnitVisual(unitId);
    }

    UnitVis BuildUnitVisual(int unitId)
    {
        ref readonly PhysicsUnit u = ref PhysicsWorld.Units[unitId];
        var bp = u.Blueprint;

        var root = new GameObject($"PhysUnit_{unitId}_{u.Label}");
        root.transform.SetParent(labRoot.transform, false);

        var bodyPivot = new GameObject("BodyPivot").transform;
        bodyPivot.SetParent(root.transform, false);

        Material bodyMat = bp.ArmorPreset == ArmorPresetId.ReflectivePolymer
            ? matReflectivePod
            : (bp.Weapon == TurretWeaponModuleId.LogisticsCrane
                ? matTruck
                : (u.Team == Team.Blue ? matBlue : matRed));

        var renderers = new List<MeshRenderer>(6);
        Transform turretPivot = null;

        GameObject AddBox(string nm, PrimitiveType pt, Transform p, Vector3 lp, Vector3 ls, Material mat)
        {
            var g = GameObject.CreatePrimitive(pt);
            Destroy(g.GetComponent<Collider>());
            g.name = nm;
            g.transform.SetParent(p, false);
            g.transform.localPosition = lp;
            g.transform.localScale = ls;
            var mr = g.GetComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            renderers.Add(mr);
            return g;
        }

        if (bp.ArmorPreset == ArmorPresetId.ReflectivePolymer || bp.Chassis == ChassisModuleId.ReconDronePod)
        {
            AddBox("ReflectiveShell", PrimitiveType.Sphere, bodyPivot, new Vector3(0f, 1.15f, 0f), new Vector3(2.8f, 2.2f, 2.8f), bodyMat);
            AddBox("SensorCore", PrimitiveType.Cube, bodyPivot, new Vector3(0f, 1.15f, 0f), new Vector3(1.1f, 1.1f, 1.1f), matRed);
        }
        else if (bp.Mobility == MobilityModuleId.BipedalLegs)
        {
            AddBox("Torso", PrimitiveType.Capsule, bodyPivot, new Vector3(0f, 1.1f, 0f), new Vector3(0.95f, 1.0f, 0.95f), bodyMat);
            AddBox("Head", PrimitiveType.Sphere, bodyPivot, new Vector3(0f, 2.15f, 0f), new Vector3(0.6f, 0.6f, 0.6f), bodyMat);
        }
        else
        {
            ChassisSpec ch = PhysicsModuleRegistry.GetChassis(bp.Chassis);
            float len = ch.LengthCm / 100f;
            float wid = ch.WidthCm / 100f;
            float hgt = ch.HeightCm / 100f * 0.55f;

            // Hull
            AddBox("Hull", PrimitiveType.Cube, bodyPivot, new Vector3(0f, 0.72f + hgt * 0.5f, 0f), new Vector3(wid, hgt, len), bodyMat);

            // Mobility wheels or tracks (visually distinct!)
            if (bp.Mobility == MobilityModuleId.LightWheels || bp.Mobility == MobilityModuleId.HeavyWheels)
            {
                float wRad = bp.Mobility == MobilityModuleId.HeavyWheels ? 0.95f : 0.68f;
                int pairs = bp.Mobility == MobilityModuleId.HeavyWheels ? 3 : 2;
                for (int p = 0; p < pairs; p++)
                {
                    float zOff = Mathf.Lerp(-len * 0.36f, len * 0.36f, pairs == 1 ? 0.5f : p / (float)(pairs - 1));
                    AddBox($"WL_{p}", PrimitiveType.Cylinder, bodyPivot, new Vector3(-wid * 0.52f, wRad * 0.5f, zOff), new Vector3(0.32f, wRad * 0.5f, wRad), matDark).transform.localEulerAngles = new Vector3(0f, 0f, 90f);
                    AddBox($"WR_{p}", PrimitiveType.Cylinder, bodyPivot, new Vector3(wid * 0.52f, wRad * 0.5f, zOff), new Vector3(0.32f, wRad * 0.5f, wRad), matDark).transform.localEulerAngles = new Vector3(0f, 0f, 90f);
                }
            }
            else
            {
                float tw = bp.Mobility == MobilityModuleId.WideTracks ? 0.92f : 0.54f;
                AddBox("TrackL", PrimitiveType.Cube, bodyPivot, new Vector3(-wid * 0.54f, 0.45f, 0f), new Vector3(tw, 0.78f, len * 1.02f), matDark);
                AddBox("TrackR", PrimitiveType.Cube, bodyPivot, new Vector3(wid * 0.54f, 0.45f, 0f), new Vector3(tw, 0.78f, len * 1.02f), matDark);
            }

            // Turret / Weapon
            if (bp.Weapon != TurretWeaponModuleId.None)
            {
                turretPivot = new GameObject("TurretPivot").transform;
                turretPivot.SetParent(bodyPivot, false);
                turretPivot.localPosition = new Vector3(0f, 0.78f + hgt, 0f);

                if (bp.Weapon == TurretWeaponModuleId.HeavySiegeTurret)
                {
                    AddBox("SiegeTurret", PrimitiveType.Cube, turretPivot, new Vector3(0f, 0.92f, 0f), new Vector3(wid * 1.10f, 1.75f, len * 0.75f), bodyMat);
                    AddBox("SiegeBarrelL", PrimitiveType.Cylinder, turretPivot, new Vector3(-0.45f, 1.05f, len * 0.58f), new Vector3(0.34f, 2.2f, 0.34f), matDark).transform.localEulerAngles = new Vector3(90f, 0f, 0f);
                    AddBox("SiegeBarrelR", PrimitiveType.Cylinder, turretPivot, new Vector3(0.45f, 1.05f, len * 0.58f), new Vector3(0.34f, 2.2f, 0.34f), matDark).transform.localEulerAngles = new Vector3(90f, 0f, 0f);
                }
                else if (bp.Weapon == TurretWeaponModuleId.LogisticsCrane)
                {
                    AddBox("CraneBoom", PrimitiveType.Cube, turretPivot, new Vector3(0f, 1.2f, len * 0.25f), new Vector3(0.45f, 0.45f, len * 0.9f), matTruck).transform.localEulerAngles = new Vector3(-28f, 0f, 0f);
                    AddBox("CoolantTank", PrimitiveType.Cylinder, bodyPivot, new Vector3(0f, 1.25f, -len * 0.28f), new Vector3(1.1f, 0.9f, 1.1f), fxRescueMat);
                }
                else if (bp.Weapon == TurretWeaponModuleId.HighEnergyLaser)
                {
                    AddBox("LaserDish", PrimitiveType.Cylinder, turretPivot, new Vector3(0f, 0.65f, 0f), new Vector3(1.5f, 0.55f, 1.5f), bodyMat);
                    AddBox("LaserEmitter", PrimitiveType.Sphere, turretPivot, new Vector3(0f, 1.25f, 0.45f), new Vector3(0.75f, 0.75f, 0.75f), fxLaserMat);
                }
                else
                {
                    float ts = bp.Weapon == TurretWeaponModuleId.Rifle9mm ? 0.45f : 1.0f;
                    AddBox("Turret", PrimitiveType.Cube, turretPivot, new Vector3(0f, 0.48f * ts, 0f), new Vector3(wid * 0.62f * ts, 0.85f * ts, len * 0.48f * ts), bodyMat);
                    AddBox("Barrel", PrimitiveType.Cylinder, turretPivot, new Vector3(0f, 0.50f * ts, len * 0.38f * ts), new Vector3(0.22f * ts, 1.45f * ts, 0.22f * ts), matDark).transform.localEulerAngles = new Vector3(90f, 0f, 0f);
                }
            }
        }

        // Fire & Acid overlay beacons on top of vehicle (hidden unless active)
        var fireGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Destroy(fireGo.GetComponent<Collider>());
        fireGo.name = "FirePlume";
        fireGo.transform.SetParent(root.transform, false);
        fireGo.transform.localPosition = new Vector3(0f, 2.8f, 0f);
        fireGo.transform.localScale = new Vector3(1.7f, 2.2f, 1.7f);
        var fireMr = fireGo.GetComponent<MeshRenderer>();
        fireMr.sharedMaterial = fxFlameMat;
        fireMr.shadowCastingMode = ShadowCastingMode.Off;
        fireGo.SetActive(false);

        var acidGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(acidGo.GetComponent<Collider>());
        acidGo.name = "AcidCoat";
        acidGo.transform.SetParent(root.transform, false);
        acidGo.transform.localPosition = new Vector3(0f, 1.6f, 0f);
        acidGo.transform.localScale = new Vector3(3.2f, 0.35f, 3.8f);
        var acidMr = acidGo.GetComponent<MeshRenderer>();
        acidMr.sharedMaterial = fxAcidMat;
        acidMr.shadowCastingMode = ShadowCastingMode.Off;
        acidGo.SetActive(false);

        return new UnitVis
        {
            UnitId = unitId,
            Root = root,
            BodyPivot = bodyPivot,
            TurretPivot = turretPivot,
            TintRenderers = renderers.ToArray(),
            FireIndicator = fireMr,
            AcidIndicator = acidMr,
            Mpb = new MaterialPropertyBlock(),
            CachedChassis = bp.Chassis,
            CachedMobility = bp.Mobility,
            CachedWeapon = bp.Weapon,
            CachedArmor = bp.ArmorPreset
        };
    }

    static Vector3 SimToWorld(FixVec2 pos, float altitudeM)
    {
        float wx = (pos.X.Raw / 65536f) + WorldOffsetX;
        float wz = (pos.Z.Raw / 65536f) + WorldOffsetZ;
        float gy = Stage9ARtsBootstrap.SampleBaseTerrainY(wx, wz);
        return new Vector3(wx, gy + altitudeM, wz);
    }

    static float ToF(Fix32 v) => v.Raw / 65536f;

    void SyncLabVisuals(float udt)
    {
        if (PhysicsWorld == null || labRoot == null) return;

        // 1. Tornado funnel
        if (tornadoGo != null)
        {
            bool active = PhysicsWorld.Vortex.Active != 0;
            tornadoGo.SetActive(active);
            if (active)
            {
                tornadoGo.transform.position = SimToWorld(PhysicsWorld.Vortex.Pos, 0f);
                for (int r = 0; r < tornadoRings.Count; r++)
                {
                    float speed = (140f + r * 45f) * udt;
                    tornadoRings[r].Rotate(0f, speed, 0f, Space.Self);
                }
            }
        }

        // 2. Units (vertical sink offset by SinkDepthMm, airborne altitude, 78 deg tipped roll, thermal glow)
        for (int i = 0; i < PhysicsWorld.UnitCount; i++)
        {
            EnsureUnitVisual(i);
            var uv = unitVisuals[i];
            ref readonly PhysicsUnit u = ref PhysicsWorld.Units[i];

            float sinkM = u.SinkDepthMm * 0.0022f; // exaggerate subtle mm visibly on terrain
            float altM = ToF(u.Altitude) - sinkM;
            uv.Root.transform.position = SimToWorld(u.Pos, altM);

            float yawDeg = 90f - ToF(u.Yaw) * Mathf.Rad2Deg;
            float rollDeg = u.RollDegTenths / 10f;
            uv.BodyPivot.localRotation = Quaternion.Euler(0f, yawDeg, rollDeg);

            if (uv.FireIndicator != null)
                uv.FireIndicator.gameObject.SetActive(u.Alive != 0 && u.BurningFuelMilli > 0);
            if (uv.AcidIndicator != null)
                uv.AcidIndicator.gameObject.SetActive(u.Alive != 0 && u.AcidDepositMilli > 0);

            // Wreck / thermal overheat / stealth tinting
            if (uv.TintRenderers != null && uv.Mpb != null)
            {
                Color baseTint = Color.white;
                bool overrideTint = false;
                if (u.Alive == 0)
                {
                    baseTint = new Color(0.22f, 0.22f, 0.24f, 1f);
                    overrideTint = true;
                }
                else if (u.CoreTempDeciC > 850)
                {
                    float hot = Mathf.Clamp01((u.CoreTempDeciC - 850f) / 1400f);
                    baseTint = Color.Lerp(Color.white, new Color(1.0f, 0.35f, 0.12f, 1f), hot * 0.7f);
                    overrideTint = true;
                }
                if (overrideTint)
                {
                    uv.Mpb.SetColor("_BaseColor", baseTint);
                    for (int r = 0; r < uv.TintRenderers.Length; r++)
                    {
                        if (uv.TintRenderers[r] != null && uv.TintRenderers[r].sharedMaterial != matDark)
                            uv.TintRenderers[r].SetPropertyBlock(uv.Mpb);
                    }
                }
                else
                {
                    for (int r = 0; r < uv.TintRenderers.Length; r++)
                    {
                        if (uv.TintRenderers[r] != null)
                            uv.TintRenderers[r].SetPropertyBlock(null);
                    }
                }
            }
        }

        // 3. Active Projectiles from PhysicsWorld
        int activeProjIdx = 0;
        for (int p = 0; p < PhysicsWorld.MaxProjectiles; p++)
        {
            ref readonly var pr = ref PhysicsWorld.Projectiles[p];
            if (pr.Active == 0) continue;
            while (activeProjectiles.Count <= activeProjIdx)
            {
                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                Destroy(sphere.GetComponent<Collider>());
                sphere.transform.SetParent(labRoot.transform, false);
                sphere.transform.localScale = Vector3.one * 0.65f;
                var mr = sphere.GetComponent<MeshRenderer>();
                mr.sharedMaterial = fxShellMat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                activeProjectiles.Add(sphere);
            }
            var go = activeProjectiles[activeProjIdx++];
            go.SetActive(true);
            go.transform.position = SimToWorld(pr.Pos, 1.35f);
            Material m = pr.WeaponId == TurretWeaponModuleId.AcidMortar ? fxAcidMat
                       : (pr.WeaponId == TurretWeaponModuleId.Flamethrower ? fxFlameMat : fxShellMat);
            go.GetComponent<MeshRenderer>().sharedMaterial = m;
        }
        for (int k = activeProjIdx; k < activeProjectiles.Count; k++)
            activeProjectiles[k].SetActive(false);

        // 4. Expire transient beam / burst FX
        float now = Time.realtimeSinceStartup;
        for (int i = activeBeams.Count - 1; i >= 0; i--)
        {
            var b = activeBeams[i];
            if (now >= b.ExpireAt)
            {
                if (b.Go != null) Destroy(b.Go);
                activeBeams.RemoveAt(i);
            }
            else if (b.ExpandSphere && b.Go != null)
            {
                if (b.Go.transform.localScale.x < 9.5f)
                    b.Go.transform.localScale += Vector3.one * (udt * 14f);
            }
        }
    }

    void SpawnRenderFxEvents(List<PhysicsRenderEvent> events)
    {
        if (labRoot == null) return;
        float now = Time.realtimeSinceStartup;
        for (int i = 0; i < events.Count; i++)
        {
            var ev = events[i];
            if (ev.Type == PhysicsRenderEventType.LaserBeam || ev.Type == PhysicsRenderEventType.LogisticsBeam)
            {
                var go = new GameObject($"FxBeam_{ev.Type}");
                go.transform.SetParent(labRoot.transform, false);
                var lr = go.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.positionCount = 2;
                lr.SetPosition(0, SimToWorld(ev.FromPos, 1.8f));
                lr.SetPosition(1, SimToWorld(ev.ToPos, 1.4f));
                lr.startWidth = ev.Type == PhysicsRenderEventType.LaserBeam ? 0.28f : 0.36f;
                lr.endWidth = ev.Type == PhysicsRenderEventType.LaserBeam ? 0.16f : 0.36f;
                lr.shadowCastingMode = ShadowCastingMode.Off;
                lr.sharedMaterial = ev.Type == PhysicsRenderEventType.LaserBeam ? fxLaserMat : fxRescueMat;
                activeBeams.Add(new ActiveFxBeam { Go = go, Lr = lr, ExpireAt = now + 0.18f });
            }
            else if (ev.Type == PhysicsRenderEventType.CookOffExplosion ||
                     ev.Type == PhysicsRenderEventType.FlameJet ||
                     ev.Type == PhysicsRenderEventType.AcidCloud)
            {
                var sph = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                Destroy(sph.GetComponent<Collider>());
                sph.transform.SetParent(labRoot.transform, false);
                sph.transform.position = SimToWorld(ev.ToPos, 1.2f);
                sph.transform.localScale = ev.Type == PhysicsRenderEventType.CookOffExplosion ? Vector3.one * 3.5f : Vector3.one * 2.2f;
                var mr = sph.GetComponent<MeshRenderer>();
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.sharedMaterial = ev.Type == PhysicsRenderEventType.AcidCloud ? fxAcidMat
                                  : (ev.Type == PhysicsRenderEventType.FlameJet ? fxFlameMat : fxExplodeMat);
                activeBeams.Add(new ActiveFxBeam
                {
                    Go = sph,
                    ExpireAt = now + (ev.Type == PhysicsRenderEventType.CookOffExplosion ? 0.55f : 0.28f),
                    ExpandSphere = ev.Type == PhysicsRenderEventType.CookOffExplosion
                });
            }
        }
    }

    // =========================================================================
    // Crisp Chinese GUI Overlay (Top Scenario Strip + Right Physics Inspector + Builder)
    // =========================================================================
    void EnsureGuiStyles()
    {
        if (whiteTex == null)
        {
            whiteTex = new Texture2D(1, 1);
            whiteTex.SetPixel(0, 0, Color.white);
            whiteTex.Apply();
        }
        if (titleStyle == null)
        {
            titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold, normal = { textColor = new Color(0.96f, 0.98f, 1f) } };
            sectionStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, fontStyle = FontStyle.Bold, normal = { textColor = new Color(0.55f, 0.88f, 1f) } };
            bodyStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, wordWrap = true, normal = { textColor = new Color(0.90f, 0.93f, 0.96f) } };
            smallStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, wordWrap = true, normal = { textColor = new Color(0.84f, 0.88f, 0.92f) } };
            btnStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.96f, 0.98f, 1f) },
                hover = { textColor = Color.white },
                active = { textColor = Color.white }
            };
            worldTagStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } };
        }
    }

    void OnGUI()
    {
        if (!IsActive || PhysicsWorld == null) return;
        EnsureGuiStyles();

        // Draw floating world labels directly over active units (only in 3D space away from right panel)
        Camera cam = bootstrap?.cameraController != null ? bootstrap.cameraController.cam : Camera.main;
        float scale = GetUiScale();
        float logicalW = Screen.width / scale;
        float logicalH = Screen.height / scale;

        if (cam != null)
        {
            for (int i = 0; i < PhysicsWorld.UnitCount; i++)
            {
                ref readonly var u = ref PhysicsWorld.Units[i];
                Vector3 wp = SimToWorld(u.Pos, ToF(u.Altitude) + 3.4f);
                Vector3 sp = cam.WorldToScreenPoint(wp);
                if (sp.z <= 0f) continue;
                float lx = sp.x / scale;
                float ly = (Screen.height - sp.y) / scale;
                if (lx > logicalW - InspectorWidthLogical - 30f || ly < 52f || ly > logicalH - 42f) continue;

                string statusTag = u.Alive == 0 ? "战毁"
                                 : (u.MotionMode == MotionMode.Bogged ? $"陷沙{u.SinkDepthMm}mm"
                                 : (u.MotionMode == MotionMode.Airborne ? $"卷飞{ToF(u.Altitude):0.0}m"
                                 : (u.MotionMode == MotionMode.Tipped ? "侧翻!"
                                 : (u.BurningFuelMilli > 0 ? $"着火 {u.CoreTempDeciC / 10}C"
                                 : (u.AcidDepositMilli > 0 ? "酸蚀中"
                                 : (u.IsRescuing != 0 ? "抢修中"
                                 : $"{u.CoreTempDeciC / 10}C"))))));

                string full = $"{u.Label} [{statusTag}]";
                GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
                float bw = Mathf.Clamp(full.Length * 9.5f + 16f, 110f, 220f);
                GUI.color = (i == selectedUnitId) ? new Color(0.14f, 0.42f, 0.62f, 0.92f) : new Color(0.05f, 0.08f, 0.12f, 0.78f);
                GUI.DrawTexture(new Rect(lx - bw * 0.5f, ly - 16f, bw, 20f), whiteTex);
                GUI.color = Color.white;
                GUI.Label(new Rect(lx - bw * 0.5f, ly - 16f, bw, 20f), full, worldTagStyle);
            }
        }

        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));

        // Top Scenario Strip
        GUI.color = new Color(0.05f, 0.08f, 0.12f, 0.90f);
        GUI.DrawTexture(new Rect(0f, 0f, logicalW, 44f), whiteTex);
        GUI.color = Color.white;

        float tx = 8f;
        for (int s = 0; s < 7; s++)
        {
            var sid = (PhysicsScenarioId)s;
            bool cur = sid == CurrentScenario;
            GUI.backgroundColor = cur ? new Color(0.22f, 0.72f, 0.96f, 1f) : new Color(0.26f, 0.30f, 0.38f, 1f);
            GUI.contentColor = Color.white;
            float wBtn = (s == 6) ? 116f : 128f;
            if (GUI.Button(new Rect(tx, 7f, wBtn, 30f), PhysicsScenarioFactory.GetScenarioTitle(sid), btnStyle))
                LoadScenario(sid);
            tx += wBtn + 5f;
        }

        GUI.backgroundColor = isPaused ? new Color(0.85f, 0.50f, 0.16f, 1f) : new Color(0.20f, 0.62f, 0.36f, 1f);
        if (GUI.Button(new Rect(tx + 8f, 7f, 66f, 30f), isPaused ? "继续[P]" : "暂停[P]", btnStyle))
            isPaused = !isPaused;
        GUI.backgroundColor = new Color(0.62f, 0.32f, 0.24f, 1f);
        if (GUI.Button(new Rect(tx + 78f, 7f, 64f, 30f), "重开[R]", btnStyle))
            LoadScenario(CurrentScenario);
        GUI.backgroundColor = Color.white;
        GUI.contentColor = Color.white;

        // Right Physics Inspector Panel
        float px = logicalW - InspectorWidthLogical - 10f;
        float py = 52f;
        float ph = logicalH - 92f;
        GUI.color = new Color(0.06f, 0.09f, 0.14f, 0.90f);
        GUI.DrawTexture(new Rect(px, py, InspectorWidthLogical, ph), whiteTex);
        GUI.color = Color.white;

        DrawInspectorPanel(px + 10f, py + 8f, InspectorWidthLogical - 20f, ph - 16f);

        // Scenario 7 Sandbox Builder on Left
        if (CurrentScenario == PhysicsScenarioId.FreeModularSandbox)
            DrawSandboxBuilderPanel(10f, 54f, 326f);

        // Bottom Telemetry Bar
        GUI.color = new Color(0.05f, 0.08f, 0.12f, 0.88f);
        GUI.DrawTexture(new Rect(0f, logicalH - 30f, logicalW, 30f), whiteTex);
        GUI.color = new Color(0.85f, 0.92f, 0.98f, 1f);
        double avgMs = stepSamples > 0 ? accumStepMs / stepSamples : lastStepMs;
        string bot = $"Stage 11 RTS 材料物理无头核 | t={PhysicsWorld.CurrentTick * 0.05f:0.0}s | Sim:{avgMs:0.000}ms | Hash:0x{PhysicsWorld.LastStateHash:X12} | 耗弹:{PhysicsWorld.TotalAmmoFired} 耗油:{PhysicsWorld.TotalFuelBurnedMilli / 1000.0:0.0}L 配件消耗:{PhysicsWorld.TotalRepairPartsUsed} 冷却:{PhysicsWorld.TotalCoolantUsedMilli}mL | [1-7]切场景 [F6]退出";
        GUI.Label(new Rect(12f, logicalH - 25f, logicalW - 24f, 22f), bot, smallStyle);

        GUI.matrix = Matrix4x4.identity;
        GUI.color = Color.white;
    }

    void DrawInspectorPanel(float x, float y, float w, float h)
    {
        if (PhysicsWorld == null || PhysicsWorld.UnitCount == 0) return;
        int uid = Mathf.Clamp(selectedUnitId, 0, PhysicsWorld.UnitCount - 1);
        ref readonly PhysicsUnit u = ref PhysicsWorld.Units[uid];

        GUI.Label(new Rect(x, y, w, 24f), $"物理因果检视器 — {u.Label} (#{uid})", titleStyle);
        y += 24f;

        // Unit selector pills
        float ux = x;
        int pillCount = Mathf.Min(PhysicsWorld.UnitCount, 5);
        for (int i = 0; i < pillCount; i++)
        {
            GUI.backgroundColor = (i == uid) ? new Color(0.22f, 0.72f, 0.96f, 1f) : new Color(0.26f, 0.30f, 0.38f, 1f);
            GUI.contentColor = Color.white;
            float bw = (w - 16f) / pillCount;
            if (GUI.Button(new Rect(ux, y, bw, 22f), $"#{i}", btnStyle))
                selectedUnitId = i;
            ux += bw + 4f;
        }
        GUI.backgroundColor = Color.white;
        GUI.color = Color.white;
        y += 26f;

        // 1. Modules & Emergent Mechanics
        GUI.Label(new Rect(x, y, w, 20f), "【模块装配 → 实时涌现力学档案】", sectionStyle);
        y += 19f;
        var ch = PhysicsModuleRegistry.GetChassis(u.Blueprint.Chassis);
        var mb = PhysicsModuleRegistry.GetMobility(u.Blueprint.Mobility);
        var wp = PhysicsModuleRegistry.GetWeapon(u.Blueprint.Weapon);
        var sSpec = MaterialRegistry.GetSurface(u.CurrentSurface);
        string mechText =
            $"装配: {ch.NameCn} + {mb.NameCn} + {wp.NameCn}\n" +
            $"总质量: {u.Profile.TotalMassKg} kg | 接地面积: {u.Profile.GroundContactAreaCm2} cm² | 压强: {u.Profile.GroundPressureKpa} kPa\n" +
            $"重心高: {u.Profile.CenterOfGravityCm} cm (稳度 {u.Profile.TipStabilityRatioPermille / 10}%) | 地面: {sSpec.NameCn}({sSpec.BearingCapacityKpa}kPa)\n" +
            $"运动态: {FormatMotionMode(u.MotionMode)} | 下陷:{u.SinkDepthMm}mm | 阻力:{u.LastResistForceN}N vs 驱动:{u.LastTractionForceN}N";
        GUI.Label(new Rect(x, y, w, 68f), mechText, smallStyle);
        y += 70f;

        // 2. Three Composite Armor Layers
        GUI.Label(new Rect(x, y, w, 20f), "【复合多层材料状态（热/酸/穿甲独立响应）】", sectionStyle);
        y += 20f;
        DrawArmorLayerBar(x, y, w, "外层(涂层)", in u.Layer0); y += 22f;
        DrawArmorLayerBar(x, y, w, "中层(附加)", in u.Layer1); y += 22f;
        DrawArmorLayerBar(x, y, w, "内层(主甲)", in u.Layer2); y += 26f;

        // 3. Shared Thermal / Chemical / Component States
        GUI.Label(new Rect(x, y, w, 20f), $"【内部五部件与共享理化态】核心:{u.CoreTempDeciC / 10.0:0.0}℃ 弹药:{u.AmmoRackTempDeciC / 10.0:0.0}℃", sectionStyle);
        y += 20f;
        DrawHpBar(x, y, w * 0.48f, "引擎", u.EngineHp);
        DrawHpBar(x + w * 0.52f, y, w * 0.48f, "行走", u.MobilityHp);
        y += 20f;
        DrawHpBar(x, y, w * 0.48f, "炮塔", u.TurretHp);
        DrawHpBar(x + w * 0.52f, y, w * 0.48f, "弹药架", u.AmmoRackHp);
        y += 20f;
        DrawHpBar(x, y, w * 0.48f, "乘员", u.CrewHp);
        DrawHpBar(x + w * 0.52f, y, w * 0.48f, "士气", u.MoralePermille);
        y += 24f;

        string chemLine = $"燃烧余量: {u.BurningFuelMilli} mL | 表面残酸: {u.AcidDepositMilli} mL | 隐蔽:{u.StealthEffective} | 弹:{u.Ammo} 油:{u.FuelMilli / 1000}L";
        GUI.Label(new Rect(x, y, w, 20f), chemLine, smallStyle);
        y += 24f;

        // 4. Causal Explanation Logs (Why did this happen?)
        GUI.Label(new Rect(x, y, w, 20f), "【可解释因果追踪日志（Pull 实时归因）】", sectionStyle);
        y += 20f;
        int logCnt = PhysicsWorld.GetCausalLogCount(uid);
        var sb = new StringBuilder(256);
        for (int k = logCnt - 1; k >= 0; k--)
            sb.Append("• ").AppendLine(PhysicsWorld.GetCausalLogAt(uid, k));
        if (logCnt == 0) sb.Append("• 暂无异常事件");
        GUI.Label(new Rect(x, y, w, Mathf.Max(60f, h - (y - 52f))), sb.ToString(), smallStyle);
    }

    void DrawArmorLayerBar(float x, float y, float w, string tag, in ArmorLayerState ly)
    {
        if (ly.Material == MaterialId.None)
        {
            GUI.color = new Color(0.55f, 0.58f, 0.62f, 0.85f);
            GUI.Label(new Rect(x, y, w, 18f), $"{tag}: （空）", smallStyle);
            GUI.color = Color.white;
            return;
        }
        var spec = MaterialRegistry.GetMaterial(ly.Material);
        float frac = ly.IntegrityPermille / 1000f;
        GUI.color = new Color(0.14f, 0.16f, 0.22f, 0.95f);
        GUI.DrawTexture(new Rect(x, y + 2f, w, 16f), whiteTex);
        GUI.color = ly.Passivated != 0
            ? new Color(0.58f, 0.44f, 0.08f, 0.94f)
            : (frac > 0.5f ? new Color(0.24f, 0.70f, 0.45f, 0.90f) : new Color(0.88f, 0.34f, 0.22f, 0.90f));
        GUI.DrawTexture(new Rect(x, y + 2f, w * Mathf.Clamp01(frac), 16f), whiteTex);
        GUI.color = Color.white;
        string pfx = ly.Passivated != 0 ? " [钝化保护]" : (ly.IntegrityPermille == 0 ? " [已溶穿]" : "");
        GUI.Label(new Rect(x + 6f, y + 1f, w - 10f, 18f), $"{tag}: {spec.NameCn} {ly.ThicknessDeciMm / 10.0:0.0}mm ({ly.IntegrityPermille / 10}%) {ly.TempDeciC / 10}℃{pfx}", smallStyle);
    }

    void DrawHpBar(float x, float y, float w, string label, int permille)
    {
        float frac = Mathf.Clamp01(permille / 1000f);
        GUI.color = new Color(0.14f, 0.16f, 0.22f, 0.95f);
        GUI.DrawTexture(new Rect(x, y, w, 16f), whiteTex);
        GUI.color = frac > 0.6f ? new Color(0.22f, 0.68f, 0.86f, 0.92f) : (frac > 0.25f ? new Color(0.92f, 0.66f, 0.18f, 0.92f) : new Color(0.90f, 0.26f, 0.22f, 0.92f));
        GUI.DrawTexture(new Rect(x, y, w * frac, 16f), whiteTex);
        GUI.color = Color.white;
        GUI.Label(new Rect(x + 5f, y - 1f, w - 8f, 18f), $"{label}: {permille / 10}%", smallStyle);
    }

    void DrawSandboxBuilderPanel(float x, float y, float w)
    {
        GUI.color = new Color(0.06f, 0.09f, 0.14f, 0.88f);
        GUI.DrawTexture(new Rect(x, y, w, 286f), whiteTex);
        GUI.color = Color.white;

        float iy = y + 8f;
        GUI.Label(new Rect(x + 10f, iy, w - 20f, 22f), "自由模块改装台（对 #0 车实时生效）", sectionStyle);
        iy += 24f;

        GUI.backgroundColor = new Color(0.24f, 0.36f, 0.50f, 1f);
        GUI.contentColor = Color.white;
        if (GUI.Button(new Rect(x + 10f, iy, w - 20f, 24f), $"行走机构: {PhysicsModuleRegistry.GetMobility(sbMobility).NameCn} (点击切换)", btnStyle))
        {
            sbMobility = (MobilityModuleId)(((int)sbMobility + 1) % 5);
            PhysicsWorld.SwapUnitModule(0, newMobility: sbMobility);
        }
        iy += 28f;

        if (GUI.Button(new Rect(x + 10f, iy, w - 20f, 24f), $"武器炮塔: {PhysicsModuleRegistry.GetWeapon(sbWeapon).NameCn} (点击切换)", btnStyle))
        {
            sbWeapon = (TurretWeaponModuleId)(((int)sbWeapon + 1) % 10);
            if (sbWeapon == TurretWeaponModuleId.None) sbWeapon = TurretWeaponModuleId.Rifle9mm;
            PhysicsWorld.SwapUnitModule(0, newWeapon: sbWeapon);
        }
        iy += 28f;

        if (GUI.Button(new Rect(x + 10f, iy, w - 20f, 24f), $"装甲方案: {PhysicsModuleRegistry.GetArmorPresetNameCn(sbArmor)} (点击切换)", btnStyle))
        {
            sbArmor = (ArmorPresetId)(((int)sbArmor + 1) % 6);
            PhysicsWorld.SwapUnitModule(0, newArmor: sbArmor);
        }
        iy += 32f;

        if (GUI.Button(new Rect(x + 10f, iy, w - 20f, 26f), "[>] 令 #0 车直穿中部软沙 -> 入水池", btnStyle))
        {
            PhysicsWorld.SetMoveGoal(0, FixVec2.FromInts(64, 4));
        }
        iy += 30f;

        if (GUI.Button(new Rect(x + 10f, iy, (w - 26f) * 0.5f, 26f), "[靶] 攻打 #2 复合靶", btnStyle))
            PhysicsWorld.SetTargetUnit(0, 2);
        if (GUI.Button(new Rect(x + 16f + (w - 26f) * 0.5f, iy, (w - 26f) * 0.5f, 26f), "[靶] 攻打 #3 反光靶", btnStyle))
            PhysicsWorld.SetTargetUnit(0, 3);
        iy += 30f;

        if (GUI.Button(new Rect(x + 10f, iy, w - 20f, 26f), PhysicsWorld.Vortex.Active != 0 ? "[风] 关闭场内龙卷风" : "[风] 召唤龙卷风扫过战场", btnStyle))
        {
            if (PhysicsWorld.Vortex.Active != 0)
            {
                PhysicsWorld.Vortex.Active = 0;
            }
            else
            {
                PhysicsWorld.Vortex = new TornadoVortex
                {
                    Active = 1,
                    Pos = FixVec2.FromInts(-20, 0),
                    Vel = FixVec2.FromInts(8, 0),
                    CoreRadiusM = Fix32.FromInt(12),
                    OuterRadiusM = Fix32.FromInt(44),
                    MaxWindSpeedMps = 72,
                    UpdraftFactorPermille = 1600
                };
            }
        }
        GUI.backgroundColor = Color.white;
    }

    static string FormatMotionMode(MotionMode m)
    {
        switch (m)
        {
            case MotionMode.Grounded: return "接地行驶";
            case MotionMode.Bogged: return "软地陷车!";
            case MotionMode.Tipped: return "风力侧翻!";
            case MotionMode.Airborne: return "被卷腾空!";
            default: return "瘫痪残骸";
        }
    }

    // =========================================================================
    // Automated Standalone CLI Verification & Screenshot Benchmark (--bench11-physics)
    // =========================================================================
    public void StartBenchFromArgs(string[] args)
    {
        StartCoroutine(RunBenchPhysicsCoroutine(args));
    }

    IEnumerator RunBenchPhysicsCoroutine(string[] args)
    {
        string outDir = GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, "out_11_physics"));
        bool captureShots = HasFlag("--capture-shots");
        Directory.CreateDirectory(outDir);

        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        Application.runInBackground = true;
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return null;
        yield return null;

        IsActive = true;
        if (bootstrap != null)
        {
            bootstrap.CityDistrict?.Clear();
            bootstrap.stage8Controller?.SetState("noon");
            bootstrap.stage8Controller?.SetStressTankCount(0);
            bootstrap.stage8Controller?.SelectCamera(-1);
        }

        var scenarioSpecs = new (PhysicsScenarioId Id, string ShotName, int SimTicks, int ShotTick, int SelectId)[]
        {
            (PhysicsScenarioId.SandBogAndModularSwap, "s11_01_sand_bog.png", 180, 125, 3),
            (PhysicsScenarioId.AcidPlusFragCombo, "s11_02_acid_frag.png", 180, 175, 4),
            (PhysicsScenarioId.LaserVsFlameAndReflectiveCoat, "s11_03_laser_flame.png", 150, 145, 2),
            (PhysicsScenarioId.TornadoVortexEmergence, "s11_04_tornado.png", 76, 72, 0),
            (PhysicsScenarioId.ThermalToBogAndLogisticsRescue, "s11_05_logistics_rescue.png", 150, 86, 0),
            (PhysicsScenarioId.ArmorBoundaryAndCookOff, "s11_06_cookoff.png", 120, 118, 2),
            (PhysicsScenarioId.FreeModularSandbox, "s11_07_modular_lab.png", 45, 44, 0)
        };

        var jsonSb = new StringBuilder(2048);
        jsonSb.Append("{\n  \"scenarios\": [\n");
        var frameWatch = Stopwatch.StartNew();
        double totalRenderFrames = 0;
        double totalRenderSec = 0;
        bool allPassed = true;

        for (int s = 0; s < scenarioSpecs.Length; s++)
        {
            var sp = scenarioSpecs[s];
            LoadScenario(sp.Id);
            selectedUnitId = sp.SelectId;
            yield return null;

            bool sawAirborneIn4 = false;
            bool shotCaptured = false;
            var sw = Stopwatch.StartNew();
            var stepWatch = new Stopwatch();
            for (int t = 0; t < sp.SimTicks; t++)
            {
                stepWatch.Restart();
                PhysicsWorld.Step();
                stepWatch.Stop();
                lastStepMs = stepWatch.Elapsed.TotalMilliseconds;
                accumStepMs += lastStepMs;
                stepSamples++;
                PhysicsWorld.DrainRenderEvents(eventScratch);
                SpawnRenderFxEvents(eventScratch);
                if (sp.Id == PhysicsScenarioId.TornadoVortexEmergence && PhysicsWorld.Units[0].MotionMode == MotionMode.Airborne)
                    sawAirborneIn4 = true;

                if (captureShots && !shotCaptured && t >= sp.ShotTick)
                {
                    shotCaptured = true;
                    SyncLabVisuals(0.05f);
                    yield return new WaitForEndOfFrame();
                    var tex = ScreenCapture.CaptureScreenshotAsTexture();
                    if (tex != null)
                    {
                        File.WriteAllBytes(Path.Combine(outDir, sp.ShotName), tex.EncodeToPNG());
                        Destroy(tex);
                    }
                }

                // Render every 3 ticks smoothly to verify visual motion & VFX in real time
                if (t % 3 == 0)
                {
                    frameWatch.Restart();
                    SyncLabVisuals(0.05f);
                    yield return null;
                    frameWatch.Stop();
                    totalRenderSec += frameWatch.Elapsed.TotalSeconds;
                    totalRenderFrames++;
                }
            }
            sw.Stop();

            // Check live scenario emergence invariants right inside Unity runtime
            bool pass = EvaluateUnityScenarioAssertion(sp.Id, sawAirborneIn4, out string detail);
            if (!pass) allPassed = false;

            if (captureShots && !shotCaptured)
            {
                SyncLabVisuals(0.05f);
                yield return new WaitForEndOfFrame();
                var tex = ScreenCapture.CaptureScreenshotAsTexture();
                if (tex != null)
                {
                    File.WriteAllBytes(Path.Combine(outDir, sp.ShotName), tex.EncodeToPNG());
                    Destroy(tex);
                }
            }

            jsonSb.AppendFormat(CultureInfo.InvariantCulture,
                "    {{\"id\": {0}, \"title\": \"{1}\", \"pass\": {2}, \"ticks\": {3}, \"sim_ms_total\": {4:0.00}, \"hash\": \"{5:X16}\", \"detail\": \"{6}\"}}{7}\n",
                s + 1, PhysicsScenarioFactory.GetScenarioTitle(sp.Id), pass ? "true" : "false",
                sp.SimTicks, sw.Elapsed.TotalMilliseconds, PhysicsWorld.LastStateHash, detail.Replace("\"", "'"),
                s < scenarioSpecs.Length - 1 ? "," : "");
        }

        double avgFps = totalRenderSec > 0.001 ? totalRenderFrames / totalRenderSec : 0.0;
        jsonSb.AppendFormat(CultureInfo.InvariantCulture,
            "  ],\n  \"all_passed\": {0},\n  \"render_avg_fps\": {1:0.0}\n}}\n",
            allPassed ? "true" : "false", avgFps);

        File.WriteAllText(Path.Combine(outDir, "bench11_physics_summary.json"), jsonSb.ToString(), new UTF8Encoding(false));
        Debug.Log($"[Stage11] Benchmark complete: all_passed={allPassed}, avgFps={avgFps:0.0}");
        Application.Quit(allPassed ? 0 : 2);
    }

    bool EvaluateUnityScenarioAssertion(PhysicsScenarioId id, bool sawAirborne, out string detail)
    {
        switch (id)
        {
            case PhysicsScenarioId.SandBogAndModularSwap:
                bool ok1 = PhysicsWorld.Units[0].MotionMode == MotionMode.Bogged &&
                           PhysicsWorld.Units[1].MotionMode == MotionMode.Grounded &&
                           PhysicsWorld.Units[2].MotionMode == MotionMode.Grounded &&
                           PhysicsWorld.Units[3].MotionMode == MotionMode.Bogged;
                detail = $"Jeep={PhysicsWorld.Units[0].MotionMode}, TankX={ToF(PhysicsWorld.Units[1].Pos.X):0.0}, BaseIFV_X={ToF(PhysicsWorld.Units[2].Pos.X):0.0}, ModIFV={PhysicsWorld.Units[3].MotionMode}";
                return ok1;

            case PhysicsScenarioId.AcidPlusFragCombo:
                bool ok2 = PhysicsWorld.Units[0].Alive != 0 &&
                           PhysicsWorld.Units[2].Layer2.Passivated != 0 &&
                           PhysicsWorld.Units[4].CrewHp < 300;
                detail = $"HE_only_alive={PhysicsWorld.Units[0].Alive}, Acid_passivated={PhysicsWorld.Units[2].Layer2.Passivated}, Combo_crew={PhysicsWorld.Units[4].CrewHp}";
                return ok2;

            case PhysicsScenarioId.LaserVsFlameAndReflectiveCoat:
                bool ok3 = PhysicsWorld.Units[0].Alive != 0 &&
                           PhysicsWorld.Units[2].Alive == 0 &&
                           PhysicsWorld.Units[4].BurningFuelMilli == 0;
                detail = $"ReflectiveVsLaser_alive={PhysicsWorld.Units[0].Alive}, ReflectiveVsFlame_alive={PhysicsWorld.Units[2].Alive}, WaterBurn={PhysicsWorld.Units[4].BurningFuelMilli}";
                return ok3;

            case PhysicsScenarioId.TornadoVortexEmergence:
                bool ok4 = sawAirborne &&
                           PhysicsWorld.Units[1].MotionMode == MotionMode.Tipped &&
                           PhysicsWorld.Units[2].MotionMode == MotionMode.Grounded;
                detail = $"JeepAirborne={sawAirborne}, TopHeavyIFV={PhysicsWorld.Units[1].MotionMode}, MBT={PhysicsWorld.Units[2].MotionMode}";
                return ok4;

            case PhysicsScenarioId.ThermalToBogAndLogisticsRescue:
                bool ok5 = PhysicsWorld.Units[0].BurningFuelMilli == 0 &&
                           PhysicsWorld.Units[0].MotionMode == MotionMode.Grounded &&
                           PhysicsWorld.TotalRepairPartsUsed > 0;
                detail = $"VictimMode={PhysicsWorld.Units[0].MotionMode}, Sink={PhysicsWorld.Units[0].SinkDepthMm}mm, PartsUsed={PhysicsWorld.TotalRepairPartsUsed}";
                return ok5;

            case PhysicsScenarioId.ArmorBoundaryAndCookOff:
                bool ok6 = PhysicsWorld.Units[0].CrewHp == 1000 &&
                           PhysicsWorld.Units[2].AmmoRackHp == 0 &&
                           PhysicsWorld.Units[3].MoralePermille < 900;
                detail = $"9mmVsRHA_Crew={PhysicsWorld.Units[0].CrewHp}, CookOffAmmoHp={PhysicsWorld.Units[2].AmmoRackHp}, AllyMorale={PhysicsWorld.Units[3].MoralePermille}";
                return ok6;

            default:
                detail = $"Sandbox active units={PhysicsWorld.UnitCount}";
                return PhysicsWorld.UnitCount == 4;
        }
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
