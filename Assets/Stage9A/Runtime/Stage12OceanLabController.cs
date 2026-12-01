using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using Dwd.SimCore;
using Debug = UnityEngine.Debug;

/// <summary>
/// Stage 12 3D Visualization & Verification Controller:
/// - Renders shared deterministic Gerstner wave heightfield in URP Low-Poly ocean shader
/// - Visualizes amphibious landings, 2.5D layered pontoon bridges (under + over + overload collapse),
///   dam breach valley flooding + HighRidge rerouting, and rolling carrier deck catapult ops.
/// Strictly read-only presentation layer over OceanWorld; zero gameplay damage/physics math in Unity.
/// </summary>
public class Stage12OceanLabController : MonoBehaviour
{
    public const float WorldOffsetX = -160f;
    public const float WorldOffsetY = 22f;
    public const float WorldOffsetZ = 180f;

    public Stage9ARtsBootstrap bootstrap;
    public bool IsActive { get; private set; }
    public OceanWorld World { get; private set; }
    public OceanScenarioId CurrentScenario { get; private set; } = OceanScenarioId.TyphoonWaveSeakeeping;

    const float FixInv = 1f / Fix32.OneRaw;
    static float ToF(Fix32 v) => v.Raw * FixInv;
    static Vector3 SimToWorld(FixVec2 p, float yMeters = 0f) => new Vector3(WorldOffsetX + ToF(p.X), WorldOffsetY + yMeters, WorldOffsetZ + ToF(p.Z));

    GameObject labRoot;
    GameObject oceanGo;
    Mesh terrainMesh;
    Mesh oceanMesh;
    Material terrainMat;
    Material oceanMat;
    Material matBlue, matRed, matTruck, matOlive, matDark, matDeck, matConcrete;
    Material matVortexFunnel, matVortexSpray, matMonsterScale, matMonsterBelly, matMonsterEye, matBreakingWave;
    Material fxTracerMat, fxSplashMat, fxWarnMat;

    readonly OceanWaveUniformData[] waveUniforms = new OceanWaveUniformData[4];
    readonly Vector4[] wakeVecs = new Vector4[16];
    readonly List<OceanRenderEvent> eventScratch = new List<OceanRenderEvent>(64);

    readonly List<Transform> unitTransforms = new List<Transform>();
    readonly List<Transform> bridgeRootTransforms = new List<Transform>();
    Transform damCenterWallTr;
    Transform waterspoutRootTr;
    Transform waterspoutSpinTr;
    Transform seaMonsterRootTr;
    readonly List<Transform> monsterSegs = new List<Transform>();

    sealed class BreakingWaveVisual
    {
        public GameObject Root;
        public Mesh FrontMesh;
        public Mesh BackMesh;
        public Mesh FoamMesh;
        public Material WaveMat;
        public Material FoamMat;
        public Vector3[] FrontVerts;
        public Vector2[] FrontUv0;
        public Vector2[] FrontUv1;
        public Vector3[] BackVerts;
        public Vector2[] BackUv0;
        public Vector2[] BackUv1;
        public Vector3[] FoamVerts;
        public Vector2[] FoamUv0;
        public Vector2[] FoamUv1;
    }
    readonly BreakingWaveVisual[] breakerVisuals = new BreakingWaveVisual[2];

    Vector3[] oceanBaseVerts;
    int oceanMeshNx = 42;
    int oceanMeshNz = 28;
    byte lastBuiltDamBreached = 255;
    bool sandboxFarView;
    bool lowAngleWaveCam;

    struct ActiveFx
    {
        public GameObject Go;
        public float ExpireAt;
        public Vector3 Vel;
    }
    readonly List<ActiveFx> activeFx = new List<ActiveFx>(48);

    int selectedUnitId;
    bool isPaused;
    float simAccum;
    double lastStepMs;
    double accumStepMs;
    int stepSamples;
    byte lastAppliedFloodZoneBuilt;

    Texture2D whiteTex;
    GUIStyle titleStyle, sectionStyle, smallStyle, btnStyle, worldTagStyle;
    const float InspectorWidthLogical = 398f;

    float GetUiScale()
    {
        float sw = Screen.width / 1600f;
        float sh = Screen.height / 900f;
        return Mathf.Clamp(Mathf.Min(sw, sh), 0.72f, 1.35f);
    }

    public bool IsPointerOverGui(Vector2 guiPt)
    {
        if (!IsActive) return false;
        float s = GetUiScale();
        Vector2 p = new Vector2(guiPt.x / s, guiPt.y / s);
        float sw = Screen.width / s;
        float sh = Screen.height / s;
        if (p.y <= 48f) return true;
        if (p.x >= sw - InspectorWidthLogical - 14f && p.y <= 52f + Mathf.Min(sh - 92f, 470f)) return true;
        if (CurrentScenario == OceanScenarioId.FreeOceanSandbox && p.x <= 340f && p.y <= 490f) return true;
        if (p.y >= sh - 34f) return true;
        return false;
    }

    void Start()
    {
        if (bootstrap == null) bootstrap = GetComponent<Stage9ARtsBootstrap>();
        if (HasFlag("--oceanlab") && !HasFlag("--bench12-ocean"))
            EnterOceanLab(OceanScenarioId.TyphoonWaveSeakeeping);
    }

    public void ToggleActive()
    {
        if (IsActive) ExitOceanLab();
        else EnterOceanLab(CurrentScenario);
    }

    public void EnterOceanLab(OceanScenarioId scenario = OceanScenarioId.TyphoonWaveSeakeeping)
    {
        if (bootstrap == null) bootstrap = GetComponent<Stage9ARtsBootstrap>();
        if (bootstrap != null)
        {
            bootstrap.CityDistrict?.Clear();
            if (bootstrap.stage8Controller != null)
            {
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

    public void ExitOceanLab()
    {
        IsActive = false;
        ClearVisuals();
        if (bootstrap != null && !bootstrap.IsAutomatedMode)
            bootstrap.ResetMatch();
    }

    public void LoadScenario(OceanScenarioId scenario)
    {
        CurrentScenario = scenario;
        World = OceanScenarioFactory.CreateScenario(scenario);
        isPaused = false;
        lowAngleWaveCam = false;
        simAccum = 0f;
        accumStepMs = 0.0;
        stepSamples = 0;

        if (scenario == OceanScenarioId.TyphoonWaveSeakeeping) selectedUnitId = 1; // USV / Destroyer
        else if (scenario == OceanScenarioId.AmphibiousBeachAssault) selectedUnitId = 0;
        else if (scenario == OceanScenarioId.LayeredBridgeAndCollapse) selectedUnitId = 2;
        else if (scenario == OceanScenarioId.DamBreachDynamicFlood) selectedUnitId = 1;
        else if (scenario == OceanScenarioId.CarrierDynamicDeckOps) selectedUnitId = 1;
        else selectedUnitId = 0;

        SyncAtmosphereState();
        RebuildVisuals();
        FocusScenarioCamera(scenario);
    }

    void SyncAtmosphereState()
    {
        if (bootstrap?.stage8Controller == null || World == null) return;
        // Bright sunlit lighting makes translucent turquoise SSS & angular Low-Poly wave facets pop sharply
        bootstrap.stage8Controller.SetState("noon");
        RenderSettings.fogColor = new Color(0.54f, 0.68f, 0.80f, 1f);
        RenderSettings.fogStartDistance = 120f;
        RenderSettings.fogEndDistance = 420f;
    }

    void FocusScenarioCamera(OceanScenarioId s)
    {
        if (bootstrap?.cameraController == null) return;
        if (lowAngleWaveCam && TryApplyLowAngleBarrelCamera()) return;
        Vector3 look;
        float dist;
        float yaw;
        switch (s)
        {
            case OceanScenarioId.TyphoonWaveSeakeeping:
                look = new Vector3(WorldOffsetX - 30f, WorldOffsetY + 2f, WorldOffsetZ + 4f);
                dist = 92f; yaw = 24f; break;
            case OceanScenarioId.AmphibiousBeachAssault:
                look = new Vector3(WorldOffsetX + 4f, WorldOffsetY + 1f, WorldOffsetZ + 0f);
                dist = 82f; yaw = 18f; break;
            case OceanScenarioId.LayeredBridgeAndCollapse:
                look = new Vector3(WorldOffsetX + 20f, WorldOffsetY + 3f, WorldOffsetZ + 6f);
                dist = 96f; yaw = 26f; break;
            case OceanScenarioId.DamBreachDynamicFlood:
                look = new Vector3(WorldOffsetX + 44f, WorldOffsetY + 4f, WorldOffsetZ - 4f);
                dist = 88f; yaw = 20f; break;
            case OceanScenarioId.CarrierDynamicDeckOps:
                look = new Vector3(WorldOffsetX - 10f, WorldOffsetY + 7f, WorldOffsetZ + 0f);
                dist = 94f; yaw = 20f; break;
            case OceanScenarioId.WaterspoutAndLeviathan:
                look = new Vector3(WorldOffsetX - 44f, WorldOffsetY + 8f, WorldOffsetZ + 2f);
                dist = 128f; yaw = 20f; break;
            default:
                look = new Vector3(WorldOffsetX - 16f, WorldOffsetY + 4f, WorldOffsetZ + 0f);
                dist = sandboxFarView ? 168f : 112f; yaw = 20f; break;
        }
        bootstrap.cameraController.FocusPoint(look, dist, yaw);
    }

    void Update()
    {
        if (!IsActive || World == null) return;
        if (bootstrap != null && bootstrap.IsAutomatedMode) return;

        var kb = Keyboard.current;
        if (kb != null)
        {
            if (kb.f10Key.wasPressedThisFrame) { ExitOceanLab(); return; }
            if (kb.pKey.wasPressedThisFrame) isPaused = !isPaused;
            if (kb.vKey.wasPressedThisFrame)
            {
                lowAngleWaveCam = !lowAngleWaveCam;
                if (!lowAngleWaveCam) FocusScenarioCamera(CurrentScenario);
            }
            if (kb.rKey.wasPressedThisFrame) { LoadScenario(CurrentScenario); return; }
            if (kb.digit1Key.wasPressedThisFrame) { LoadScenario(OceanScenarioId.TyphoonWaveSeakeeping); return; }
            if (kb.digit2Key.wasPressedThisFrame) { LoadScenario(OceanScenarioId.AmphibiousBeachAssault); return; }
            if (kb.digit3Key.wasPressedThisFrame) { LoadScenario(OceanScenarioId.LayeredBridgeAndCollapse); return; }
            if (kb.digit4Key.wasPressedThisFrame) { LoadScenario(OceanScenarioId.DamBreachDynamicFlood); return; }
            if (kb.digit5Key.wasPressedThisFrame) { LoadScenario(OceanScenarioId.CarrierDynamicDeckOps); return; }
            if (kb.digit6Key.wasPressedThisFrame) { LoadScenario(OceanScenarioId.WaterspoutAndLeviathan); return; }
            if (kb.digit7Key.wasPressedThisFrame) { LoadScenario(OceanScenarioId.FreeOceanSandbox); return; }
        }

        if (!isPaused)
        {
            simAccum += Mathf.Min(Time.deltaTime, 0.1f);
            int sub = 0;
            while (simAccum >= 0.05f && sub < 4)
            {
                simAccum -= 0.05f;
                sub++;
                var sw = Stopwatch.StartNew();
                World.Step();
                sw.Stop();
                lastStepMs = sw.Elapsed.TotalMilliseconds;
                accumStepMs += lastStepMs;
                stepSamples++;

                World.DrainRenderEvents(eventScratch);
                SpawnFxEvents(eventScratch);
            }
        }

        SyncDynamicVisuals(Time.deltaTime);
    }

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
        if (matBlue != null) return;
        Shader lit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
        Shader oceanSh = Resources.Load<Shader>("Stage12_LowPolyOcean") ?? Shader.Find("Stage12/LowPolyOcean");
        Shader terrainSh = Resources.Load<Shader>("Stage12_CoastalTerrain") ?? Shader.Find("Stage12/CoastalTerrain");
        Shader breakerSh = Resources.Load<Shader>("Stage12_BreakingWave") ?? Shader.Find("Stage12/BreakingWave");

        terrainMat = new Material(terrainSh != null ? terrainSh : lit);
        oceanMat = new Material(oceanSh != null ? oceanSh : unlit);
        matBreakingWave = new Material(breakerSh != null ? breakerSh : unlit);

        matBlue = new Material(lit) { color = new Color(0.22f, 0.56f, 0.86f, 1f) };
        matRed = new Material(lit) { color = new Color(0.84f, 0.28f, 0.24f, 1f) };
        matTruck = new Material(lit) { color = new Color(0.88f, 0.62f, 0.18f, 1f) };
        matOlive = new Material(lit) { color = new Color(0.36f, 0.44f, 0.30f, 1f) };
        matDark = new Material(lit) { color = new Color(0.16f, 0.18f, 0.22f, 1f) };
        matDeck = new Material(lit) { color = new Color(0.24f, 0.27f, 0.31f, 1f) };
        matConcrete = new Material(lit) { color = new Color(0.58f, 0.56f, 0.52f, 1f) };
        matVortexFunnel = new Material(lit) { color = new Color(0.26f, 0.36f, 0.46f, 1f) };
        matVortexSpray = new Material(lit) { color = new Color(0.84f, 0.94f, 1f) };
        matMonsterScale = new Material(lit) { color = new Color(0.08f, 0.24f, 0.26f, 1f) };
        matMonsterBelly = new Material(lit) { color = new Color(0.20f, 0.42f, 0.40f, 1f) };
        matMonsterEye = new Material(unlit) { color = new Color(0.22f, 0.96f, 1.00f, 1f) };

        fxTracerMat = new Material(unlit) { color = new Color(1.0f, 0.72f, 0.24f, 0.95f) };
        fxSplashMat = new Material(unlit) { color = new Color(0.86f, 0.95f, 1.0f, 0.42f), renderQueue = 3150 };
        SetupTransparentUnlit(fxSplashMat);
        fxWarnMat = new Material(unlit) { color = new Color(1.0f, 0.36f, 0.20f, 0.48f), renderQueue = 3160 };
        SetupTransparentUnlit(fxWarnMat);
    }

    void ClearVisuals()
    {
        for (int i = 0; i < activeFx.Count; i++)
            if (activeFx[i].Go != null) Destroy(activeFx[i].Go);
        activeFx.Clear();
        unitTransforms.Clear();
        bridgeRootTransforms.Clear();
        monsterSegs.Clear();
        waterspoutRootTr = null;
        waterspoutSpinTr = null;
        seaMonsterRootTr = null;
        damCenterWallTr = null;
        oceanBaseVerts = null;
        for (int b = 0; b < 2; b++)
        {
            if (breakerVisuals[b] != null)
            {
                if (breakerVisuals[b].FrontMesh != null) Destroy(breakerVisuals[b].FrontMesh);
                if (breakerVisuals[b].BackMesh != null) Destroy(breakerVisuals[b].BackMesh);
                if (breakerVisuals[b].FoamMesh != null) Destroy(breakerVisuals[b].FoamMesh);
                if (breakerVisuals[b].WaveMat != null) Destroy(breakerVisuals[b].WaveMat);
                if (breakerVisuals[b].FoamMat != null) Destroy(breakerVisuals[b].FoamMat);
                breakerVisuals[b] = null;
            }
        }
        if (terrainMesh != null) { Destroy(terrainMesh); terrainMesh = null; }
        if (oceanMesh != null) { Destroy(oceanMesh); oceanMesh = null; }
        if (labRoot != null) { Destroy(labRoot); labRoot = null; }
    }

    void RebuildVisuals()
    {
        ClearVisuals();
        EnsureMaterials();

        labRoot = new GameObject("Stage12_OceanLabRoot");
        labRoot.transform.position = Vector3.zero;

        BuildCoastalTerrainMesh();
        BuildOceanMesh();
        BuildDynamicBridgesAndDam();
        BuildWaterspoutVisual();
        BuildSeaMonsterVisual();
        BuildBreakingWaveVisuals();

        while (unitTransforms.Count < World.UnitCount)
            unitTransforms.Add(SpawnUnitVisual(unitTransforms.Count));

        SyncDynamicVisuals(0.01f);
    }

    void BuildCoastalTerrainMesh()
    {
        var tf = World.Terrain;
        int gw = CoastalTerrainField.GridW;
        int gh = CoastalTerrainField.GridH;
        var verts = new List<Vector3>(gw * gh * 6);
        var norms = new List<Vector3>(gw * gh * 6);
        var cols = new List<Color>(gw * gh * 6);
        var tris = new List<int>(gw * gh * 6);

        float SampleVertexY(int vx, int vz)
        {
            int cx = Mathf.Clamp(vx, 0, gw - 1);
            int cz = Mathf.Clamp(vz, 0, gh - 1);
            int idx = cz * gw + cx;
            float baseM = tf.BedElevationMm[idx] / 1000f;
            CoastalCellKind ck = (CoastalCellKind)tf.CellKinds[idx];
            if (ck == CoastalCellKind.HighRidge || ck == CoastalCellKind.SeaBed)
            {
                uint h = (uint)(vx * 73856093 ^ vz * 19349663 ^ 0x51F2u);
                baseM += (((h % 100) / 100f) - 0.5f) * (ck == CoastalCellKind.HighRidge ? 0.55f : 0.25f);
            }
            return baseM;
        }

        Color GetCellColor(int idx)
        {
            switch ((CoastalCellKind)tf.CellKinds[idx])
            {
                case CoastalCellKind.SeaBed: return new Color(0.32f, 0.26f, 0.19f, 1f);
                case CoastalCellKind.BeachSand: return new Color(0.76f, 0.62f, 0.42f, 1f);
                case CoastalCellKind.ValleyRoad: return new Color(0.34f, 0.36f, 0.38f, 1f);
                case CoastalCellKind.HighRidge: return new Color(0.62f, 0.36f, 0.22f, 1f);
                case CoastalCellKind.DamWall: return new Color(0.56f, 0.54f, 0.50f, 1f);
                case CoastalCellKind.ConcretePier: return new Color(0.54f, 0.53f, 0.50f, 1f);
                default: return new Color(0.28f, 0.26f, 0.22f, 1f);
            }
        }

        for (int cz = 0; cz < gh; cz++)
        {
            for (int cx = 0; cx < gw; cx++)
            {
                int idx = cz * gw + cx;
                float x0 = -96f + cx * 2f;
                float z0 = -64f + cz * 2f;
                Color c = GetCellColor(idx);

                Vector3 p00 = new Vector3(WorldOffsetX + x0, WorldOffsetY + SampleVertexY(cx, cz), WorldOffsetZ + z0);
                Vector3 p10 = new Vector3(WorldOffsetX + x0 + 2f, WorldOffsetY + SampleVertexY(cx + 1, cz), WorldOffsetZ + z0);
                Vector3 p01 = new Vector3(WorldOffsetX + x0, WorldOffsetY + SampleVertexY(cx, cz + 1), WorldOffsetZ + z0 + 2f);
                Vector3 p11 = new Vector3(WorldOffsetX + x0 + 2f, WorldOffsetY + SampleVertexY(cx + 1, cz + 1), WorldOffsetZ + z0 + 2f);

                int baseI = verts.Count;
                Vector3 n1 = Vector3.Cross(p01 - p00, p11 - p00).normalized;
                verts.Add(p00); verts.Add(p01); verts.Add(p11);
                norms.Add(n1); norms.Add(n1); norms.Add(n1);
                cols.Add(c); cols.Add(c); cols.Add(c);
                tris.Add(baseI); tris.Add(baseI + 1); tris.Add(baseI + 2);

                Vector3 n2 = Vector3.Cross(p11 - p00, p10 - p00).normalized;
                verts.Add(p00); verts.Add(p11); verts.Add(p10);
                norms.Add(n2); norms.Add(n2); norms.Add(n2);
                cols.Add(c); cols.Add(c); cols.Add(c);
                tris.Add(baseI + 3); tris.Add(baseI + 4); tris.Add(baseI + 5);
            }
        }

        // Extend eastern beach plain seamlessly north & south for open-sea horizon views
        bool extendCoast = CurrentScenario != OceanScenarioId.DamBreachDynamicFlood && CurrentScenario != OceanScenarioId.LayeredBridgeAndCollapse;
        if (extendCoast)
        {
            Color sandCol = new Color(0.76f, 0.62f, 0.42f, 1f);
            Color bedCol = new Color(0.32f, 0.26f, 0.19f, 1f);
            (float zStart, float zEnd)[] strips = { (-188f, -64f), (64f, 188f) };
            for (int st = 0; st < strips.Length; st++)
            {
                for (int cx = 42; cx < gw; cx++)
                {
                    float x0 = -96f + cx * 2f;
                    int idx = (gh / 2) * gw + cx;
                    float yL = tf.BedElevationMm[idx] / 1000f;
                    float yR = tf.BedElevationMm[Mathf.Min(gw - 1, cx + 1) + (gh / 2) * gw] / 1000f;
                    Color cc = (CoastalCellKind)tf.CellKinds[idx] == CoastalCellKind.SeaBed ? bedCol : sandCol;
                    Vector3 p00 = new Vector3(WorldOffsetX + x0, WorldOffsetY + yL, WorldOffsetZ + strips[st].zStart);
                    Vector3 p10 = new Vector3(WorldOffsetX + x0 + 2f, WorldOffsetY + yR, WorldOffsetZ + strips[st].zStart);
                    Vector3 p01 = new Vector3(WorldOffsetX + x0, WorldOffsetY + yL, WorldOffsetZ + strips[st].zEnd);
                    Vector3 p11 = new Vector3(WorldOffsetX + x0 + 2f, WorldOffsetY + yR, WorldOffsetZ + strips[st].zEnd);
                    int bi = verts.Count;
                    Vector3 n1 = Vector3.Cross(p01 - p00, p11 - p00).normalized;
                    verts.Add(p00); verts.Add(p01); verts.Add(p11);
                    norms.Add(n1); norms.Add(n1); norms.Add(n1);
                    cols.Add(cc); cols.Add(cc); cols.Add(cc);
                    tris.Add(bi); tris.Add(bi + 1); tris.Add(bi + 2);
                    Vector3 n2 = Vector3.Cross(p11 - p00, p10 - p00).normalized;
                    verts.Add(p00); verts.Add(p11); verts.Add(p10);
                    norms.Add(n2); norms.Add(n2); norms.Add(n2);
                    cols.Add(cc); cols.Add(cc); cols.Add(cc);
                    tris.Add(bi + 3); tris.Add(bi + 4); tris.Add(bi + 5);
                }
            }
        }

        terrainMesh = new Mesh { name = "Stage12_CoastalTerrain", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        terrainMesh.SetVertices(verts);
        terrainMesh.SetNormals(norms);
        terrainMesh.SetColors(cols);
        terrainMesh.SetTriangles(tris, 0);

        var go = new GameObject("CoastalTerrain");
        go.transform.SetParent(labRoot.transform, false);
        go.AddComponent<MeshFilter>().sharedMesh = terrainMesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = terrainMat;
    }

    static float HashSigned(int a, int b, int salt)
    {
        uint h = (uint)(a * 374761393 + b * 668265263 + salt * 1442695041);
        h = (h ^ (h >> 13)) * 1274126177u;
        return ((h & 0xFFFFu) / 32767.5f) - 1f;
    }

    Vector2 SampleBedAndZoneAtLocalXZ(CoastalTerrainField tf, float lx, float lz)
    {
        bool extendApron = CurrentScenario != OceanScenarioId.DamBreachDynamicFlood && CurrentScenario != OceanScenarioId.LayeredBridgeAndCollapse;
        if (extendApron && (lx < -96f || lz < -64f || lz > 64f))
        {
            int cxClamp = Mathf.Clamp(Mathf.FloorToInt((lx + 96f) * 0.5f), 0, CoastalTerrainField.GridW - 1);
            int gMid = (CoastalTerrainField.GridH / 2) * CoastalTerrainField.GridW + cxClamp;
            return new Vector2(tf.BedElevationMm[gMid] / 1000f, 0f);
        }
        int cx = Mathf.Clamp(Mathf.FloorToInt((lx + 96f) * 0.5f), 0, CoastalTerrainField.GridW - 1);
        int cz = Mathf.Clamp(Mathf.FloorToInt((lz + 64f) * 0.5f), 0, CoastalTerrainField.GridH - 1);
        int gIdx = cz * CoastalTerrainField.GridW + cx;
        return new Vector2(tf.BedElevationMm[gIdx] / 1000f, tf.FloodZones[gIdx]);
    }

    void BuildOceanMesh()
    {
        bool isDamMap = CurrentScenario == OceanScenarioId.DamBreachDynamicFlood;
        bool extendApron = !isDamMap && CurrentScenario != OceanScenarioId.LayeredBridgeAndCollapse;

        float minX = extendApron ? -240f : -96f;
        float maxX = 96f;
        float minZ = extendApron ? -188f : -64f;
        float maxZ = extendApron ? 188f : 64f;

        oceanMeshNx = isDamMap ? 64 : (extendApron ? 68 : 42);
        oceanMeshNz = isDamMap ? 42 : (extendApron ? 76 : 28);
        int nx = oceanMeshNx;
        int nz = oceanMeshNz;

        float cellX = (maxX - minX) / nx;
        float cellZ = (maxZ - minZ) / nz;
        var gridPos = new Vector2[(nx + 1) * (nz + 1)];
        var tf = World.Terrain;

        for (int iz = 0; iz <= nz; iz++)
        {
            float baseZ = minZ + cellZ * iz;
            for (int ix = 0; ix <= nx; ix++)
            {
                float baseX = minX + cellX * ix;
                bool keepExact = ix == 0 || ix == nx || iz == 0 || iz == nz ||
                    (isDamMap && baseX >= -28f && baseX <= 76f && Mathf.Abs(baseZ) <= 26f);
                float jx = keepExact ? 0f : HashSigned(ix, iz, 17) * cellX * 0.34f;
                float jz = keepExact ? 0f : HashSigned(ix, iz, 53) * cellZ * 0.34f;
                gridPos[iz * (nx + 1) + ix] = new Vector2(baseX + jx, baseZ + jz);
            }
        }

        int triCount = nx * nz * 2;
        int vCount = triCount * 3;
        oceanBaseVerts = new Vector3[vCount];
        var uvs0 = new Vector2[vCount];
        var uvs1 = new Vector2[vCount];
        var tris = new int[vCount];

        int vi = 0;
        for (int iz = 0; iz < nz; iz++)
        {
            for (int ix = 0; ix < nx; ix++)
            {
                Vector2 pA = gridPos[iz * (nx + 1) + ix];
                Vector2 pB = gridPos[iz * (nx + 1) + ix + 1];
                Vector2 pC = gridPos[(iz + 1) * (nx + 1) + ix];
                Vector2 pD = gridPos[(iz + 1) * (nx + 1) + ix + 1];

                bool flipDiag = ((ix + iz) & 1) == 0 ? HashSigned(ix, iz, 91) > -0.25f : HashSigned(ix, iz, 91) > 0.25f;
                Vector2[] triPts = flipDiag
                    ? new[] { pA, pC, pD, pA, pD, pB }
                    : new[] { pA, pC, pB, pB, pC, pD };

                for (int t = 0; t < 2; t++)
                {
                    float tint = HashSigned(ix * 2 + t, iz, 131) * 0.085f;
                    Vector2 jv = new Vector2(tint, t);
                    for (int k = 0; k < 3; k++)
                    {
                        Vector2 p = triPts[t * 3 + k];
                        oceanBaseVerts[vi] = new Vector3(p.x, 0f, p.y);
                        uvs0[vi] = SampleBedAndZoneAtLocalXZ(tf, p.x, p.y);
                        uvs1[vi] = jv;
                        tris[vi] = vi;
                        vi++;
                    }
                }
            }
        }

        oceanMesh = new Mesh { name = "Stage12_LowPolyOceanMesh", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        oceanMesh.vertices = oceanBaseVerts;
        oceanMesh.uv = uvs0;
        oceanMesh.uv2 = uvs1;
        oceanMesh.triangles = tris;
        oceanMesh.RecalculateNormals();
        oceanMesh.bounds = new Bounds(new Vector3(-72f, 0f, 0f), new Vector3(380f, 65f, 410f));

        oceanGo = new GameObject("LowPolyOceanSurface");
        oceanGo.transform.SetParent(labRoot.transform, false);
        oceanGo.transform.position = new Vector3(WorldOffsetX, WorldOffsetY, WorldOffsetZ);
        oceanGo.AddComponent<MeshFilter>().sharedMesh = oceanMesh;
        oceanGo.AddComponent<MeshRenderer>().sharedMaterial = oceanMat;
        lastBuiltDamBreached = World.Terrain.DamBreached;
    }

    void RefreshOceanMeshBedUv()
    {
        if (oceanMesh == null || oceanBaseVerts == null) return;
        Vector2[] uvs0 = new Vector2[oceanBaseVerts.Length];
        var tf = World.Terrain;
        for (int i = 0; i < oceanBaseVerts.Length; i++)
            uvs0[i] = SampleBedAndZoneAtLocalXZ(tf, oceanBaseVerts[i].x, oceanBaseVerts[i].z);
        oceanMesh.uv = uvs0;
        lastBuiltDamBreached = tf.DamBreached;
    }

    static void AddOutwardTri(List<Vector3> verts, List<Vector3> norms, List<int> tris, Vector3 a, Vector3 b, Vector3 c, Vector3 outwardHint)
    {
        Vector3 n = Vector3.Cross(b - a, c - a);
        if (Vector3.Dot(n, outwardHint) < 0f)
        {
            Vector3 tmp = b; b = c; c = tmp;
            n = -n;
        }
        n.Normalize();
        int bi = verts.Count;
        verts.Add(a); verts.Add(b); verts.Add(c);
        norms.Add(n); norms.Add(n); norms.Add(n);
        tris.Add(bi); tris.Add(bi + 1); tris.Add(bi + 2);
    }

    GameObject MakeFacetedWedge(string nm, Transform p, Vector3 lp, float lenX, float hgtY, float widZ, float tipScale, Material m)
    {
        var verts = new List<Vector3>(48);
        var norms = new List<Vector3>(48);
        var tris = new List<int>(48);

        float hx = lenX * 0.5f;
        float rHy = hgtY * 0.5f, rHz = widZ * 0.5f;
        float fHy = rHy * tipScale, fHz = rHz * tipScale;

        Vector3[] rear = {
            new Vector3(-hx, rHy, 0f), new Vector3(-hx, 0f, rHz),
            new Vector3(-hx, -rHy, 0f), new Vector3(-hx, 0f, -rHz)
        };
        Vector3[] front = {
            new Vector3(hx, fHy, 0f), new Vector3(hx, 0f, fHz),
            new Vector3(hx, -fHy, 0f), new Vector3(hx, 0f, -fHz)
        };

        for (int i = 0; i < 4; i++)
        {
            int j = (i + 1) & 3;
            Vector3 midOut = (rear[i] + rear[j] + front[i] + front[j]) * 0.25f;
            midOut.x = 0f;
            AddOutwardTri(verts, norms, tris, rear[i], rear[j], front[j], midOut);
            AddOutwardTri(verts, norms, tris, rear[i], front[j], front[i], midOut);
        }
        AddOutwardTri(verts, norms, tris, rear[0], rear[1], rear[2], Vector3.left);
        AddOutwardTri(verts, norms, tris, rear[0], rear[2], rear[3], Vector3.left);
        AddOutwardTri(verts, norms, tris, front[0], front[1], front[2], Vector3.right);
        AddOutwardTri(verts, norms, tris, front[0], front[2], front[3], Vector3.right);

        var mesh = new Mesh { name = $"Stage12_{nm}" };
        mesh.SetVertices(verts);
        mesh.SetNormals(norms);
        mesh.SetTriangles(tris, 0);

        var go = new GameObject(nm);
        go.transform.SetParent(p, false);
        go.transform.localPosition = lp;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = m;
        return go;
    }

    void BuildWaterspoutVisual()
    {
        var root = new GameObject("Stage12_Waterspout").transform;
        root.SetParent(labRoot.transform, false);
        var spin = new GameObject("SpinFunnel").transform;
        spin.SetParent(root, false);

        const int tiers = 10;
        const int sides = 10;
        var verts = new List<Vector3>(tiers * sides * 6);
        var norms = new List<Vector3>(tiers * sides * 6);
        var tris = new List<int>(tiers * sides * 6);

        float[] radii = { 11.5f, 7.2f, 4.8f, 3.8f, 4.2f, 5.6f, 7.8f, 11.5f, 16.5f, 23.0f, 30.0f };
        float[] heights = { -4.0f, 0.5f, 4.5f, 9.0f, 14.0f, 19.5f, 25.0f, 29.5f, 33.5f, 37.0f, 39.5f };

        for (int r = 0; r < tiers; r++)
        {
            float y0 = heights[r], y1 = heights[r + 1];
            float rad0 = radii[r], rad1 = radii[r + 1];
            float twist0 = r * 0.25f, twist1 = (r + 1) * 0.25f;
            float wob0x = Mathf.Sin(r * 0.85f) * 1.3f, wob1x = Mathf.Sin((r + 1) * 0.85f) * 1.3f;

            for (int s = 0; s < sides; s++)
            {
                float a0 = (s * Mathf.PI * 2f) / sides;
                float a1 = ((s + 1) * Mathf.PI * 2f) / sides;
                Vector3 p00 = new Vector3(wob0x + Mathf.Cos(a0 + twist0) * rad0, y0, Mathf.Sin(a0 + twist0) * rad0);
                Vector3 p10 = new Vector3(wob0x + Mathf.Cos(a1 + twist0) * rad0, y0, Mathf.Sin(a1 + twist0) * rad0);
                Vector3 p01 = new Vector3(wob1x + Mathf.Cos(a0 + twist1) * rad1, y1, Mathf.Sin(a0 + twist1) * rad1);
                Vector3 p11 = new Vector3(wob1x + Mathf.Cos(a1 + twist1) * rad1, y1, Mathf.Sin(a1 + twist1) * rad1);

                float midA = (a0 + a1) * 0.5f + (twist0 + twist1) * 0.5f;
                Vector3 outDir = new Vector3(Mathf.Cos(midA), 0f, Mathf.Sin(midA));
                AddOutwardTri(verts, norms, tris, p00, p01, p11, outDir);
                AddOutwardTri(verts, norms, tris, p00, p11, p10, outDir);
            }
        }

        var funnelMesh = new Mesh { name = "Waterspout_LowPolyFunnel" };
        funnelMesh.SetVertices(verts);
        funnelMesh.SetNormals(norms);
        funnelMesh.SetTriangles(tris, 0);

        var colGo = new GameObject("FunnelColumn");
        colGo.transform.SetParent(spin, false);
        colGo.AddComponent<MeshFilter>().sharedMesh = funnelMesh;
        colGo.AddComponent<MeshRenderer>().sharedMaterial = matVortexFunnel;

        // Layered angular storm-cloud cluster at funnel top + crisp helical wind ribbons
        for (int c = 0; c < 4; c++)
        {
            float ca = c * 1.57f;
            var cld = MakeFacetedWedge($"StormCloud_{c}", spin,
                new Vector3(Mathf.Cos(ca) * 7.5f, 38.0f + (c % 2) * 2.0f, Mathf.Sin(ca) * 7.5f),
                24f, 5.2f, 20f, 0.55f, matDark);
            cld.transform.localRotation = Quaternion.Euler(0f, c * 42f, 0f);
        }
        for (int k = 0; k < 10; k++)
        {
            float ang = (k * Mathf.PI * 2f) / 10f;
            float yLvl = 1.5f + (k % 5) * 6.2f;
            float rad = Mathf.Lerp(11.5f, 5.4f, Mathf.Clamp01(yLvl / 14f)) + (yLvl > 16f ? (yLvl - 16f) * 0.55f : 0f);
            var w = MakeFacetedWedge($"SprayWedge_{k}", spin,
                new Vector3(Mathf.Cos(ang) * rad, yLvl, Mathf.Sin(ang) * rad),
                6.2f, 1.8f, 2.4f, 0.25f, matVortexSpray);
            w.transform.localRotation = Quaternion.Euler(14f, -ang * Mathf.Rad2Deg + 90f, 22f);
        }

        waterspoutRootTr = root;
        waterspoutSpinTr = spin;
        root.gameObject.SetActive(World.Terrain.Waterspout.Active != 0);
    }

    void BuildSeaMonsterVisual()
    {
        var root = new GameObject("Stage12_SeaMonster").transform;
        root.SetParent(labRoot.transform, false);
        monsterSegs.Clear();

        // Segment 0: Sharp faceted angular Leviathan head + jagged lower jaw + glowing cyan eyes
        var head = new GameObject("MonsterSeg_0_Head").transform;
        head.SetParent(root, false);
        MakeFacetedWedge("Skull", head, new Vector3(1.5f, 1.0f, 0f), 11.5f, 4.4f, 6.2f, 0.35f, matMonsterScale);
        MakeFacetedWedge("Snout", head, new Vector3(8.5f, 0.6f, 0f), 6.2f, 2.5f, 3.2f, 0.12f, matMonsterScale);
        MakeFacetedWedge("LowerJaw", head, new Vector3(4.5f, -1.6f, 0f), 8.2f, 1.6f, 4.0f, 0.22f, matMonsterBelly);
        MakeFacetedWedge("CrestHorn", head, new Vector3(-2.5f, 3.2f, 0f), 6.8f, 2.4f, 1.6f, 0.10f, matMonsterBelly).transform.localRotation = Quaternion.Euler(0f, 0f, 18f);
        MakePrim("EyeL", PrimitiveType.Cube, head, new Vector3(3.4f, 1.5f, 2.5f), new Vector3(1.8f, 0.65f, 0.45f), matMonsterEye);
        MakePrim("EyeR", PrimitiveType.Cube, head, new Vector3(3.4f, 1.5f, -2.5f), new Vector3(1.8f, 0.65f, 0.45f), matMonsterEye);
        monsterSegs.Add(head);

        float[] segWid = { 6.6f, 6.0f, 5.0f, 3.9f, 2.8f, 1.8f };
        float[] segHgt = { 5.2f, 4.8f, 4.1f, 3.2f, 2.4f, 1.5f };
        for (int s = 0; s < 6; s++)
        {
            var seg = new GameObject($"MonsterSeg_{s + 1}").transform;
            seg.SetParent(root, false);
            MakeFacetedWedge("Torso", seg, Vector3.zero, 7.6f, segHgt[s], segWid[s], 0.72f, matMonsterScale);
            var spine = MakeFacetedWedge("DorsalBlade", seg, new Vector3(-0.6f, segHgt[s] * 0.68f, 0f),
                4.2f, 3.8f - s * 0.35f, 0.9f, 0.12f, matMonsterBelly);
            spine.transform.localRotation = Quaternion.Euler(0f, 0f, 32f);

            if (s == 0)
            {
                var finL = MakeFacetedWedge("PecFinL", seg, new Vector3(-1f, -0.8f, 5.6f), 5.2f, 0.9f, 8.2f, 0.25f, matMonsterBelly);
                finL.transform.localRotation = Quaternion.Euler(0f, -28f, -14f);
                var finR = MakeFacetedWedge("PecFinR", seg, new Vector3(-1f, -0.8f, -5.6f), 5.2f, 0.9f, 8.2f, 0.25f, matMonsterBelly);
                finR.transform.localRotation = Quaternion.Euler(0f, 28f, -14f);
            }
            if (s == 5)
            {
                var flL = MakeFacetedWedge("TailFlukeL", seg, new Vector3(-4.2f, 0.5f, 3.4f), 6.2f, 0.75f, 6.4f, 0.18f, matMonsterBelly);
                flL.transform.localRotation = Quaternion.Euler(0f, 30f, 8f);
                var flR = MakeFacetedWedge("TailFlukeR", seg, new Vector3(-4.2f, 0.5f, -3.4f), 6.2f, 0.75f, 6.4f, 0.18f, matMonsterBelly);
                flR.transform.localRotation = Quaternion.Euler(0f, -30f, 8f);
            }
            monsterSegs.Add(seg);
        }

        seaMonsterRootTr = root;
        root.gameObject.SetActive(World.Terrain.SeaMonster.Active != 0);
    }

    const int BreakerWSegs = 20;
    const int BreakerFSegs = 10;
    const int BreakerBSegs = 5;
    const int BreakerFoamSegs = 7;

    void BuildBreakingWaveVisuals()
    {
        for (int b = 0; b < 2; b++)
        {
            var bw = new BreakingWaveVisual();
            bw.Root = new GameObject($"Stage12_BreakingWave_{b}");
            bw.Root.transform.SetParent(labRoot.transform, false);
            bw.WaveMat = new Material(matBreakingWave);
            bw.WaveMat.SetFloat("_IsFoamPlume", 0f);
            bw.FoamMat = new Material(matBreakingWave);
            bw.FoamMat.SetFloat("_IsFoamPlume", 1f);

            int fTriCount = BreakerWSegs * BreakerFSegs * 2;
            int fVCount = fTriCount * 3;
            bw.FrontVerts = new Vector3[fVCount];
            bw.FrontUv0 = new Vector2[fVCount];
            bw.FrontUv1 = new Vector2[fVCount];
            var fTris = new int[fVCount];
            for (int i = 0; i < fVCount; i++) fTris[i] = i;
            bw.FrontMesh = new Mesh { name = $"BreakingWaveFront_{b}", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            bw.FrontMesh.MarkDynamic();
            bw.FrontMesh.vertices = bw.FrontVerts;
            bw.FrontMesh.triangles = fTris;
            bw.FrontMesh.bounds = new Bounds(Vector3.zero, new Vector3(120f, 50f, 120f));
            var fGo = new GameObject("FrontBarrel");
            fGo.transform.SetParent(bw.Root.transform, false);
            fGo.AddComponent<MeshFilter>().sharedMesh = bw.FrontMesh;
            fGo.AddComponent<MeshRenderer>().sharedMaterial = bw.WaveMat;

            int bTriCount = BreakerWSegs * BreakerBSegs * 2;
            int bVCount = bTriCount * 3;
            bw.BackVerts = new Vector3[bVCount];
            bw.BackUv0 = new Vector2[bVCount];
            bw.BackUv1 = new Vector2[bVCount];
            var bTris = new int[bVCount];
            for (int i = 0; i < bVCount; i++) bTris[i] = i;
            bw.BackMesh = new Mesh { name = $"BreakingWaveBack_{b}", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            bw.BackMesh.MarkDynamic();
            bw.BackMesh.vertices = bw.BackVerts;
            bw.BackMesh.triangles = bTris;
            bw.BackMesh.bounds = new Bounds(Vector3.zero, new Vector3(120f, 50f, 120f));
            var bGo = new GameObject("RearSlope");
            bGo.transform.SetParent(bw.Root.transform, false);
            bGo.AddComponent<MeshFilter>().sharedMesh = bw.BackMesh;
            bGo.AddComponent<MeshRenderer>().sharedMaterial = bw.WaveMat;

            int fmTriCount = BreakerWSegs * BreakerFoamSegs * 2;
            int fmVCount = fmTriCount * 3;
            bw.FoamVerts = new Vector3[fmVCount];
            bw.FoamUv0 = new Vector2[fmVCount];
            bw.FoamUv1 = new Vector2[fmVCount];
            var fmTris = new int[fmVCount];
            for (int i = 0; i < fmVCount; i++) fmTris[i] = i;
            bw.FoamMesh = new Mesh { name = $"BreakingWaveFoam_{b}", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            bw.FoamMesh.MarkDynamic();
            bw.FoamMesh.vertices = bw.FoamVerts;
            bw.FoamMesh.triangles = fmTris;
            bw.FoamMesh.bounds = new Bounds(Vector3.zero, new Vector3(120f, 50f, 120f));
            var fmGo = new GameObject("FoamPlume");
            fmGo.transform.SetParent(bw.Root.transform, false);
            fmGo.AddComponent<MeshFilter>().sharedMesh = bw.FoamMesh;
            fmGo.AddComponent<MeshRenderer>().sharedMaterial = bw.FoamMat;

            bw.Root.SetActive(false);
            breakerVisuals[b] = bw;
        }
    }

    static void EvalBarrelProfile(float s, float curl, float localH, out float fwd, out float y, out float thickness)
    {
        if (s <= 0.55f)
        {
            float t0 = s / 0.55f;
            fwd = Mathf.Lerp(17.5f, -curl * 4.5f, Mathf.Sin(t0 * Mathf.PI * 0.5f));
            y = Mathf.Lerp(-3.8f, localH * 0.90f, Mathf.Pow(t0, 0.85f));
            thickness = Mathf.Lerp(1.0f, 0.30f, t0);
        }
        else
        {
            float t1 = (s - 0.55f) / 0.45f;
            float ang = t1 * Mathf.PI * 0.94f;
            float archR = 4.6f + curl * 11.8f;
            fwd = (-curl * 4.5f) + (1f - Mathf.Cos(ang)) * archR * 0.66f;
            y = localH * 0.90f + Mathf.Sin(ang) * localH * 0.24f - t1 * t1 * curl * localH * 0.44f;
            thickness = Mathf.Lerp(0.30f, 0.06f, t1);
        }
    }

    void UpdateBreakingWaveVisual(int idx, in BreakingWaveState br, float simT)
    {
        var bw = breakerVisuals[idx];
        if (bw == null) return;
        if (br.Active == 0 || br.CurrentHeightMm <= 500)
        {
            bw.Root.SetActive(false);
            return;
        }
        bw.Root.SetActive(true);

        float widthM = ToF(br.WidthM);
        float halfW = widthM * 0.5f;
        float maxH = br.CurrentHeightMm / 1000f;
        float curl = br.CurlPermille / 1000f;
        float dx = ToF(br.Dir.X), dz = ToF(br.Dir.Z);
        float px = ToF(br.Pos.X), pz = ToF(br.Pos.Z);
        bw.Root.transform.position = new Vector3(WorldOffsetX + px, WorldOffsetY, WorldOffsetZ + pz);
        bw.Root.transform.rotation = Quaternion.Euler(0f, -Mathf.Atan2(dz, dx) * Mathf.Rad2Deg, 0f);
        bw.WaveMat.SetFloat("_CurlProgress", curl);
        bw.FoamMat.SetFloat("_CurlProgress", curl);

        // Front concave C-barrel mesh with crisp watertight angular Low-Poly vertex jitter
        int vi = 0;
        for (int iz = 0; iz < BreakerWSegs; iz++)
        {
            float u0 = -1f + (2f * iz) / BreakerWSegs;
            float u1 = -1f + (2f * (iz + 1)) / BreakerWSegs;
            float z0 = u0 * halfW, z1 = u1 * halfW;
            float hMod0 = Mathf.Pow(Mathf.Max(0f, 1f - u0 * u0), 0.40f) * (0.94f + 0.08f * Mathf.Sin(u0 * 7f + simT * 1.4f));
            float hMod1 = Mathf.Pow(Mathf.Max(0f, 1f - u1 * u1), 0.40f) * (0.94f + 0.08f * Mathf.Sin(u1 * 7f + simT * 1.4f));

            for (int iseg = 0; iseg < BreakerFSegs; iseg++)
            {
                float s0 = (float)iseg / BreakerFSegs;
                float s1 = (float)(iseg + 1) / BreakerFSegs;
                float env0 = Mathf.Sin(s0 * Mathf.PI);
                float env1 = Mathf.Sin(s1 * Mathf.PI);

                EvalBarrelProfile(s0, curl, maxH * hMod0, out float fx00, out float fy00, out float th00);
                EvalBarrelProfile(s1, curl, maxH * hMod0, out float fx01, out float fy01, out float th01);
                EvalBarrelProfile(s0, curl, maxH * hMod1, out float fx10, out float fy10, out float th10);
                EvalBarrelProfile(s1, curl, maxH * hMod1, out float fx11, out float fy11, out float th11);

                Vector3 p00 = new Vector3(fx00 + HashSigned(iz, iseg, 211) * 0.45f * env0, fy00 + HashSigned(iz, iseg, 223) * 0.45f * env0, z0);
                Vector3 p10 = new Vector3(fx10 + HashSigned(iz + 1, iseg, 211) * 0.45f * env0, fy10 + HashSigned(iz + 1, iseg, 223) * 0.45f * env0, z1);
                Vector3 p01 = new Vector3(fx01 + HashSigned(iz, iseg + 1, 211) * 0.45f * env1, fy01 + HashSigned(iz, iseg + 1, 223) * 0.45f * env1, z0);
                Vector3 p11 = new Vector3(fx11 + HashSigned(iz + 1, iseg + 1, 211) * 0.45f * env1, fy11 + HashSigned(iz + 1, iseg + 1, 223) * 0.45f * env1, z1);

                Vector2 uv00 = new Vector2(u0, s0), uv10 = new Vector2(u1, s0);
                Vector2 uv01 = new Vector2(u0, s1), uv11 = new Vector2(u1, s1);

                float jA = HashSigned(iz * 2, iseg, 41) * 0.08f;
                float jB = HashSigned(iz * 2 + 1, iseg, 41) * 0.08f;

                bw.FrontVerts[vi] = p00; bw.FrontUv0[vi] = uv00; bw.FrontUv1[vi] = new Vector2(jA, th00); vi++;
                bw.FrontVerts[vi] = p01; bw.FrontUv0[vi] = uv01; bw.FrontUv1[vi] = new Vector2(jA, th01); vi++;
                bw.FrontVerts[vi] = p11; bw.FrontUv0[vi] = uv11; bw.FrontUv1[vi] = new Vector2(jA, th11); vi++;

                bw.FrontVerts[vi] = p00; bw.FrontUv0[vi] = uv00; bw.FrontUv1[vi] = new Vector2(jB, th00); vi++;
                bw.FrontVerts[vi] = p11; bw.FrontUv0[vi] = uv11; bw.FrontUv1[vi] = new Vector2(jB, th11); vi++;
                bw.FrontVerts[vi] = p10; bw.FrontUv0[vi] = uv10; bw.FrontUv1[vi] = new Vector2(jB, th10); vi++;
            }
        }
        bw.FrontMesh.vertices = bw.FrontVerts;
        bw.FrontMesh.uv = bw.FrontUv0;
        bw.FrontMesh.uv2 = bw.FrontUv1;

        // Rear back-slope mesh (uv0.y kept in 0..0.62 so back of wave has zero white stripe!)
        vi = 0;
        for (int iz = 0; iz < BreakerWSegs; iz++)
        {
            float u0 = -1f + (2f * iz) / BreakerWSegs;
            float u1 = -1f + (2f * (iz + 1)) / BreakerWSegs;
            float z0 = u0 * halfW, z1 = u1 * halfW;
            float hMod0 = Mathf.Pow(Mathf.Max(0f, 1f - u0 * u0), 0.40f) * (0.94f + 0.08f * Mathf.Sin(u0 * 7f + simT * 1.4f));
            float hMod1 = Mathf.Pow(Mathf.Max(0f, 1f - u1 * u1), 0.40f) * (0.94f + 0.08f * Mathf.Sin(u1 * 7f + simT * 1.4f));
            EvalBarrelProfile(0.72f, curl, maxH * hMod0, out float crestFwd0, out float crestY0, out _);
            EvalBarrelProfile(0.72f, curl, maxH * hMod1, out float crestFwd1, out float crestY1, out _);

            for (int iseg = 0; iseg < BreakerBSegs; iseg++)
            {
                float t0 = (float)iseg / BreakerBSegs;
                float t1 = (float)(iseg + 1) / BreakerBSegs;
                float env0 = Mathf.Sin(t0 * Mathf.PI);
                float env1 = Mathf.Sin(t1 * Mathf.PI);
                float bx00 = Mathf.Lerp(crestFwd0, -26f, t0) + HashSigned(iz, iseg, 251) * 0.42f * env0;
                float bx01 = Mathf.Lerp(crestFwd0, -26f, t1) + HashSigned(iz, iseg + 1, 251) * 0.42f * env1;
                float bx10 = Mathf.Lerp(crestFwd1, -26f, t0) + HashSigned(iz + 1, iseg, 251) * 0.42f * env0;
                float bx11 = Mathf.Lerp(crestFwd1, -26f, t1) + HashSigned(iz + 1, iseg + 1, 251) * 0.42f * env1;
                float by00 = Mathf.Lerp(crestY0, -3.8f, t0 * t0) + HashSigned(iz, iseg, 263) * 0.40f * env0;
                float by01 = Mathf.Lerp(crestY0, -3.8f, t1 * t1) + HashSigned(iz, iseg + 1, 263) * 0.40f * env1;
                float by10 = Mathf.Lerp(crestY1, -3.8f, t0 * t0) + HashSigned(iz + 1, iseg, 263) * 0.40f * env0;
                float by11 = Mathf.Lerp(crestY1, -3.8f, t1 * t1) + HashSigned(iz + 1, iseg + 1, 263) * 0.40f * env1;
                float th0 = Mathf.Lerp(0.28f, 1.0f, t0), th1 = Mathf.Lerp(0.28f, 1.0f, t1);

                Vector3 p00 = new Vector3(bx00, by00, z0);
                Vector3 p10 = new Vector3(bx10, by10, z1);
                Vector3 p01 = new Vector3(bx01, by01, z0);
                Vector3 p11 = new Vector3(bx11, by11, z1);

                float sBack0 = (1f - t0) * 0.62f;
                float sBack1 = (1f - t1) * 0.62f;
                Vector2 uv00 = new Vector2(u0, sBack0), uv10 = new Vector2(u1, sBack0);
                Vector2 uv01 = new Vector2(u0, sBack1), uv11 = new Vector2(u1, sBack1);
                float jA = HashSigned(iz * 2, iseg + 20, 77) * 0.08f;
                float jB = HashSigned(iz * 2 + 1, iseg + 20, 77) * 0.08f;

                bw.BackVerts[vi] = p00; bw.BackUv0[vi] = uv00; bw.BackUv1[vi] = new Vector2(jA, th0); vi++;
                bw.BackVerts[vi] = p11; bw.BackUv0[vi] = uv11; bw.BackUv1[vi] = new Vector2(jA, th1); vi++;
                bw.BackVerts[vi] = p01; bw.BackUv0[vi] = uv01; bw.BackUv1[vi] = new Vector2(jA, th1); vi++;

                bw.BackVerts[vi] = p00; bw.BackUv0[vi] = uv00; bw.BackUv1[vi] = new Vector2(jB, th0); vi++;
                bw.BackVerts[vi] = p10; bw.BackUv0[vi] = uv10; bw.BackUv1[vi] = new Vector2(jB, th0); vi++;
                bw.BackVerts[vi] = p11; bw.BackUv0[vi] = uv11; bw.BackUv1[vi] = new Vector2(jB, th1); vi++;
            }
        }
        bw.BackMesh.vertices = bw.BackVerts;
        bw.BackMesh.uv = bw.BackUv0;
        bw.BackMesh.uv2 = bw.BackUv1;

        // Continuous sculpted Low-Poly billowing foam plume + cascading angular spray curtain along overhanging lip
        float foamScale = Mathf.Clamp01((curl - 0.25f) / 0.65f);
        Vector3 EvalFoamCorner(int iz, float u, float hMod, int ic, float ct)
        {
            float billow = 0.85f + 0.35f * Mathf.Sin(u * 13.5f + simT * 2.2f) + 0.20f * Mathf.Cos(u * 29.0f - simT * 3.1f);
            float teeth = 0.5f + 0.5f * Mathf.Sin(u * 34.0f + simT * 3.5f);
            float jitX = HashSigned(iz, ic, 307) * 0.60f * foamScale;
            float jitY = HashSigned(iz, ic, 317) * 0.60f * foamScale;

            float sSample;
            float offF, offY;
            if (ic <= 4)
            {
                float tArch = ic / 4f;
                sSample = Mathf.Lerp(0.76f, 0.96f, tArch);
                EvalBarrelProfile(sSample, curl, maxH * hMod, out float bf, out float by, out _);
                float bulge = Mathf.Sin(tArch * Mathf.PI * 0.85f) * foamScale * billow;
                offF = bulge * Mathf.Lerp(-0.4f, 2.8f, tArch) + jitX;
                offY = bulge * Mathf.Lerp(0.6f, 2.4f, Mathf.Sin(tArch * Mathf.PI)) + jitY;
                return new Vector3(bf + offF, by + offY, u * halfW);
            }
            else
            {
                float tCurt = (ic - 4) / (float)(BreakerFoamSegs - 4);
                EvalBarrelProfile(0.97f, curl, maxH * hMod, out float cf, out float cy, out _);
                float dropY = Mathf.Lerp(cy + 0.6f * foamScale, cy * (0.44f + 0.26f * teeth), tCurt);
                float dropF = cf + Mathf.Lerp(1.8f, 3.6f, tCurt) * foamScale * billow * 0.65f;
                return new Vector3(dropF + jitX, dropY + jitY, u * halfW);
            }
        }

        vi = 0;
        for (int iz = 0; iz < BreakerWSegs; iz++)
        {
            float u0 = -1f + (2f * iz) / BreakerWSegs;
            float u1 = -1f + (2f * (iz + 1)) / BreakerWSegs;
            float hMod0 = Mathf.Pow(Mathf.Max(0f, 1f - u0 * u0), 0.40f) * (0.94f + 0.08f * Mathf.Sin(u0 * 7f + simT * 1.4f));
            float hMod1 = Mathf.Pow(Mathf.Max(0f, 1f - u1 * u1), 0.40f) * (0.94f + 0.08f * Mathf.Sin(u1 * 7f + simT * 1.4f));

            for (int ic = 0; ic < BreakerFoamSegs; ic++)
            {
                float ct0 = (float)ic / BreakerFoamSegs;
                float ct1 = (float)(ic + 1) / BreakerFoamSegs;
                Vector3 p00 = EvalFoamCorner(iz, u0, hMod0, ic, ct0);
                Vector3 p01 = EvalFoamCorner(iz, u0, hMod0, ic + 1, ct1);
                Vector3 p10 = EvalFoamCorner(iz + 1, u1, hMod1, ic, ct0);
                Vector3 p11 = EvalFoamCorner(iz + 1, u1, hMod1, ic + 1, ct1);

                Vector2 uv00 = new Vector2(u0, ct0), uv10 = new Vector2(u1, ct0);
                Vector2 uv01 = new Vector2(u0, ct1), uv11 = new Vector2(u1, ct1);
                float jA = HashSigned(iz * 2, ic + 50, 97) * 0.10f;
                float jB = HashSigned(iz * 2 + 1, ic + 50, 97) * 0.10f;

                bw.FoamVerts[vi] = p00; bw.FoamUv0[vi] = uv00; bw.FoamUv1[vi] = new Vector2(jA, 0.2f); vi++;
                bw.FoamVerts[vi] = p01; bw.FoamUv0[vi] = uv01; bw.FoamUv1[vi] = new Vector2(jA, 0.2f); vi++;
                bw.FoamVerts[vi] = p11; bw.FoamUv0[vi] = uv11; bw.FoamUv1[vi] = new Vector2(jA, 0.2f); vi++;

                bw.FoamVerts[vi] = p00; bw.FoamUv0[vi] = uv00; bw.FoamUv1[vi] = new Vector2(jB, 0.2f); vi++;
                bw.FoamVerts[vi] = p11; bw.FoamUv0[vi] = uv11; bw.FoamUv1[vi] = new Vector2(jB, 0.2f); vi++;
                bw.FoamVerts[vi] = p10; bw.FoamUv0[vi] = uv10; bw.FoamUv1[vi] = new Vector2(jB, 0.2f); vi++;
            }
        }
        bw.FoamMesh.vertices = bw.FoamVerts;
        bw.FoamMesh.uv = bw.FoamUv0;
        bw.FoamMesh.uv2 = bw.FoamUv1;
    }

    bool TryApplyLowAngleBarrelCamera()
    {
        if (bootstrap?.cameraController == null || World == null) return false;
        ref readonly var br = ref (World.Terrain.Breaker0.Active != 0 ? ref World.Terrain.Breaker0 : ref World.Terrain.Breaker1);
        if (br.Active == 0) return false;

        float dx = ToF(br.Dir.X), dz = ToF(br.Dir.Z);
        float rx = -dz, rz = dx; // Starboard north perpendicular along wave width
        float bx = ToF(br.Pos.X), bz = ToF(br.Pos.Z);
        float h = br.CurrentHeightMm / 1000f;

        // Place camera outside South shoulder looking ~11 deg diagonally into the open concave C-barrel mouth + foreground trough ship!
        float camLocalX = bx + dx * 21f - rx * 44f;
        float camLocalZ = bz + dz * 21f - rz * 44f;
        World.Terrain.SampleWaterSurfaceMm(Fix32.FromMilli(Mathf.RoundToInt(camLocalX * 1000f)), Fix32.FromMilli(Mathf.RoundToInt(camLocalZ * 1000f)), World.SimTimeSec, out _, out int waterMm, out _, out _);
        float waterY = waterMm / 1000f;
        Vector3 camWorld = new Vector3(
            WorldOffsetX + camLocalX,
            WorldOffsetY + Mathf.Max(2.8f, waterY + 3.4f),
            WorldOffsetZ + camLocalZ);
        Vector3 lookWorld = new Vector3(
            WorldOffsetX + bx + dx * 6f + rx * 10f,
            WorldOffsetY + Mathf.Max(6.8f, h * 0.46f),
            WorldOffsetZ + bz + dz * 6f + rz * 10f);

        Quaternion rot = Quaternion.LookRotation((lookWorld - camWorld).normalized, Vector3.up);
        bootstrap.cameraController.ApplySavedPose(camWorld, rot, 50f);
        return true;
    }

    GameObject MakePrim(string nm, PrimitiveType pt, Transform p, Vector3 lp, Vector3 ls, Material m)
    {
        var g = GameObject.CreatePrimitive(pt);
        Destroy(g.GetComponent<Collider>());
        g.name = nm;
        g.transform.SetParent(p, false);
        g.transform.localPosition = lp;
        g.transform.localScale = ls;
        g.GetComponent<MeshRenderer>().sharedMaterial = m;
        return g;
    }

    void BuildDynamicBridgesAndDam()
    {
        var tf = World.Terrain;
        for (int b = 0; b < tf.BridgeCount; b++)
        {
            ref readonly var br = ref tf.Bridges[b];
            float cx = (ToF(br.MinX) + ToF(br.MaxX)) * 0.5f;
            float cz = (ToF(br.MinZ) + ToF(br.MaxZ)) * 0.5f;
            float lenX = ToF(br.MaxX) - ToF(br.MinX);
            float widZ = ToF(br.MaxZ) - ToF(br.MinZ);
            float deckY = br.DeckElevationMm / 1000f;

            var brRoot = new GameObject($"PontoonBridge_{b}").transform;
            brRoot.SetParent(labRoot.transform, false);
            brRoot.position = new Vector3(WorldOffsetX + cx, WorldOffsetY + deckY, WorldOffsetZ + cz);

            // West & East half spans so collapse splits cleanly!
            var wSpan = new GameObject("WestHalf").transform;
            wSpan.SetParent(brRoot, false);
            MakePrim("DeckW", PrimitiveType.Cube, wSpan, new Vector3(-lenX * 0.25f, 0f, 0f), new Vector3(lenX * 0.49f, 0.45f, widZ), matConcrete);
            MakePrim("RailWL", PrimitiveType.Cube, wSpan, new Vector3(-lenX * 0.25f, 0.42f, -widZ * 0.45f), new Vector3(lenX * 0.48f, 0.45f, 0.35f), matTruck);
            MakePrim("RailWR", PrimitiveType.Cube, wSpan, new Vector3(-lenX * 0.25f, 0.42f, widZ * 0.45f), new Vector3(lenX * 0.48f, 0.45f, 0.35f), matTruck);
            MakePrim("PillarW", PrimitiveType.Cube, wSpan, new Vector3(-lenX * 0.32f, -2.5f, 0f), new Vector3(2.2f, 5.0f, widZ * 0.72f), matOlive);

            var eSpan = new GameObject("EastHalf").transform;
            eSpan.SetParent(brRoot, false);
            MakePrim("DeckE", PrimitiveType.Cube, eSpan, new Vector3(lenX * 0.25f, 0f, 0f), new Vector3(lenX * 0.49f, 0.45f, widZ), matConcrete);
            MakePrim("RailEL", PrimitiveType.Cube, eSpan, new Vector3(lenX * 0.25f, 0.42f, -widZ * 0.45f), new Vector3(lenX * 0.48f, 0.45f, 0.35f), matTruck);
            MakePrim("RailER", PrimitiveType.Cube, eSpan, new Vector3(lenX * 0.25f, 0.42f, widZ * 0.45f), new Vector3(lenX * 0.48f, 0.45f, 0.35f), matTruck);
            MakePrim("PillarE", PrimitiveType.Cube, eSpan, new Vector3(lenX * 0.32f, -2.5f, 0f), new Vector3(2.2f, 5.0f, widZ * 0.72f), matOlive);

            bridgeRootTransforms.Add(brRoot);
        }

        if (CurrentScenario == OceanScenarioId.DamBreachDynamicFlood)
        {
            var damRoot = new GameObject("DamSpillwayGate").transform;
            damRoot.SetParent(labRoot.transform, false);
            damRoot.position = new Vector3(WorldOffsetX + 16f, WorldOffsetY + 6.8f, WorldOffsetZ + 0f);
            MakePrim("DamGate", PrimitiveType.Cube, damRoot, Vector3.zero, new Vector3(4.2f, 6.2f, 22f), matConcrete);
            MakePrim("DamTopBeacon", PrimitiveType.Cube, damRoot, new Vector3(0f, 3.3f, 0f), new Vector3(1.2f, 0.5f, 20f), fxWarnMat);
            damCenterWallTr = damRoot;
        }
    }

    Transform SpawnUnitVisual(int id)
    {
        ref readonly var u = ref World.Units[id];
        var root = new GameObject($"OceanUnit_{id}_{u.Kind}").transform;
        root.SetParent(labRoot.transform, false);
        Material teamMat = u.Kind == OceanUnitKind.BridgeEngineer || u.Kind == OceanUnitKind.SupplyTruck
            ? (u.Team == Team.Red ? matRed : matTruck)
            : (u.Team == Team.Blue ? matBlue : matRed);

        switch (u.Kind)
        {
            case OceanUnitKind.AircraftCarrier:
                MakePrim("LowerHull", PrimitiveType.Cube, root, new Vector3(0f, 1.2f, 0f), new Vector3(56f, 6.2f, 12.5f), matDark);
                MakePrim("FlightDeck", PrimitiveType.Cube, root, new Vector3(0f, 7.2f, 0f), new Vector3(62f, 0.9f, 18.2f), matDeck);
                MakePrim("RunwayLine", PrimitiveType.Cube, root, new Vector3(2f, 7.7f, 0f), new Vector3(54f, 0.1f, 0.9f), fxSplashMat);
                // Starboard (+Z) naval island so port camera view never occludes docked aircraft
                MakePrim("IslandTower", PrimitiveType.Cube, root, new Vector3(-4f, 10.6f, 7.2f), new Vector3(9.5f, 6.2f, 2.8f), matConcrete);
                MakePrim("IslandBridge", PrimitiveType.Cube, root, new Vector3(-3.5f, 12.6f, 7.2f), new Vector3(5.6f, 1.4f, 3.1f), teamMat);
                MakePrim("RadarMast", PrimitiveType.Cube, root, new Vector3(-4f, 15.2f, 7.2f), new Vector3(1.1f, 3.2f, 1.1f), matDark);
                break;

            case OceanUnitKind.MissileDestroyer:
                MakePrim("Hull", PrimitiveType.Cube, root, new Vector3(0f, 0.9f, 0f), new Vector3(31f, 3.4f, 6.4f), teamMat);
                MakePrim("BowTip", PrimitiveType.Cube, root, new Vector3(15.5f, 1.1f, 0f), new Vector3(5.5f, 2.8f, 3.6f), teamMat);
                MakePrim("Bridge", PrimitiveType.Cube, root, new Vector3(2.5f, 4.2f, 0f), new Vector3(8.5f, 3.6f, 4.4f), matConcrete);
                MakePrim("ForeTurret", PrimitiveType.Cube, root, new Vector3(10.5f, 3.2f, 0f), new Vector3(3.2f, 1.4f, 2.4f), matDark);
                MakePrim("GunBarrel", PrimitiveType.Cylinder, root, new Vector3(13.2f, 3.3f, 0f), new Vector3(0.32f, 2.2f, 0.32f), matDark).transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
                break;

            case OceanUnitKind.PatrolGunboat:
                MakePrim("Hull", PrimitiveType.Cube, root, new Vector3(0f, 0.4f, 0f), new Vector3(13.5f, 1.8f, 3.8f), teamMat);
                MakePrim("Cabin", PrimitiveType.Cube, root, new Vector3(-1f, 2.0f, 0f), new Vector3(4.5f, 1.6f, 2.6f), matConcrete);
                break;

            case OceanUnitKind.FastUsv:
                MakePrim("Hull", PrimitiveType.Cube, root, new Vector3(0f, 0.35f, 0f), new Vector3(8.4f, 1.1f, 2.5f), teamMat);
                MakePrim("SensorMast", PrimitiveType.Cube, root, new Vector3(-1f, 1.4f, 0f), new Vector3(1.2f, 1.2f, 1.0f), matDark);
                break;

            case OceanUnitKind.GroundEffectCraft:
                MakePrim("Fuselage", PrimitiveType.Cube, root, new Vector3(0f, 0.8f, 0f), new Vector3(19f, 2.2f, 3.2f), teamMat);
                MakePrim("DeltaWing", PrimitiveType.Cube, root, new Vector3(-1f, 0.5f, 0f), new Vector3(9.5f, 0.55f, 14.2f), matConcrete);
                MakePrim("TailFin", PrimitiveType.Cube, root, new Vector3(-8.5f, 3.4f, 0f), new Vector3(3.2f, 3.6f, 0.6f), teamMat);
                MakePrim("HorizTail", PrimitiveType.Cube, root, new Vector3(-8.8f, 5.1f, 0f), new Vector3(2.4f, 0.4f, 7.6f), teamMat);
                break;

            case OceanUnitKind.CarrierFighter:
                MakePrim("Body", PrimitiveType.Cube, root, new Vector3(0f, 0.6f, 0f), new Vector3(9.5f, 1.1f, 1.8f), teamMat);
                MakePrim("Wings", PrimitiveType.Cube, root, new Vector3(-0.6f, 0.55f, 0f), new Vector3(4.4f, 0.28f, 8.2f), matConcrete);
                MakePrim("Fin", PrimitiveType.Cube, root, new Vector3(-3.8f, 1.6f, 0f), new Vector3(1.6f, 1.6f, 0.3f), teamMat);
                break;

            default: // Tanks, IFVs, Engineer, Supply Truck
                OceanUnitSpec sp = OceanUnitSpecRegistry.GetSpec(u.Kind);
                float len = sp.HalfLengthMm / 500f;
                float wid = sp.HalfWidthMm / 500f;
                MakePrim("Tracks", PrimitiveType.Cube, root, new Vector3(0f, 0.55f, 0f), new Vector3(len * 0.94f, 1.0f, wid * 1.04f), matDark);
                MakePrim("Hull", PrimitiveType.Cube, root, new Vector3(0f, 1.45f, 0f), new Vector3(len, 1.25f, wid), teamMat);
                if (u.Kind == OceanUnitKind.MainBattleTank || u.Kind == OceanUnitKind.SuperHeavyTank || u.Kind == OceanUnitKind.AmphibiousIfv)
                {
                    MakePrim("Turret", PrimitiveType.Cube, root, new Vector3(-0.3f, 2.45f, 0f), new Vector3(len * 0.42f, 0.85f, wid * 0.55f), teamMat);
                    var bGo = MakePrim("Barrel", PrimitiveType.Cylinder, root, new Vector3(len * 0.38f, 2.5f, 0f), new Vector3(0.24f, len * 0.36f, 0.24f), matDark);
                    bGo.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
                }
                else if (u.Kind == OceanUnitKind.BridgeEngineer)
                {
                    MakePrim("PontoonRack", PrimitiveType.Cube, root, new Vector3(-0.5f, 2.65f, 0f), new Vector3(len * 0.85f, 0.9f, wid * 0.9f), matOlive);
                }
                else
                {
                    MakePrim("CargoBed", PrimitiveType.Cube, root, new Vector3(-0.9f, 2.4f, 0f), new Vector3(len * 0.68f, 1.2f, wid * 0.92f), matConcrete);
                }
                break;
        }

        return root;
    }

    void SpawnFxEvents(List<OceanRenderEvent> evs)
    {
        for (int i = 0; i < evs.Count; i++)
        {
            var e = evs[i];
            if (e.Type == OceanRenderEventType.NavalGunFire)
            {
                Vector3 a = SimToWorld(e.FromPos, e.AltitudeMm / 1000f);
                Vector3 b = SimToWorld(e.ToPos, e.AltitudeMm / 1000f);
                var tr = GameObject.CreatePrimitive(PrimitiveType.Cube);
                Destroy(tr.GetComponent<Collider>());
                tr.transform.position = (a + b) * 0.5f;
                Vector3 d = b - a;
                if (d.sqrMagnitude > 0.01f) tr.transform.rotation = Quaternion.LookRotation(d.normalized);
                tr.transform.localScale = new Vector3(0.32f, 0.32f, Mathf.Max(1f, d.magnitude));
                tr.GetComponent<MeshRenderer>().sharedMaterial = fxTracerMat;
                activeFx.Add(new ActiveFx { Go = tr, ExpireAt = Time.time + 0.16f });
            }
            else if (e.Type == OceanRenderEventType.WaveLosBlocked)
            {
                Vector3 wp = SimToWorld(e.ToPos, e.AltitudeMm / 1000f + 0.35f);
                var sp = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                Destroy(sp.GetComponent<Collider>());
                sp.transform.position = wp;
                sp.transform.localScale = new Vector3(3.6f, 0.18f, 3.6f);
                sp.GetComponent<MeshRenderer>().sharedMaterial = fxSplashMat;
                activeFx.Add(new ActiveFx { Go = sp, ExpireAt = Time.time + 0.42f, Vel = new Vector3(0f, 1.8f, 0f) });
            }
            else if (e.Type == OceanRenderEventType.BridgeCollapsed || e.Type == OceanRenderEventType.DamBreach || e.Type == OceanRenderEventType.WaveSlam ||
                     e.Type == OceanRenderEventType.MonsterBreach || e.Type == OceanRenderEventType.MonsterSlamTsunami)
            {
                Vector3 wp = SimToWorld(e.FromPos, e.AltitudeMm / 1000f + 0.4f);
                var ring = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                Destroy(ring.GetComponent<Collider>());
                ring.transform.position = wp;
                float rScale = e.Type == OceanRenderEventType.MonsterSlamTsunami ? 14.0f
                    : (e.Type == OceanRenderEventType.DamBreach || e.Type == OceanRenderEventType.MonsterBreach ? 12.5f : 6.8f);
                ring.transform.localScale = new Vector3(rScale, 0.20f, rScale);
                ring.GetComponent<MeshRenderer>().sharedMaterial = (e.Type == OceanRenderEventType.MonsterBreach || e.Type == OceanRenderEventType.MonsterSlamTsunami) ? fxSplashMat : fxWarnMat;
                activeFx.Add(new ActiveFx { Go = ring, ExpireAt = Time.time + 0.75f, Vel = new Vector3(0f, 1.1f, 0f) });
            }
        }
    }

    void SyncDynamicVisuals(float dt)
    {
        if (World == null) return;
        EnsureMaterials();

        while (unitTransforms.Count < World.UnitCount)
            unitTransforms.Add(SpawnUnitVisual(unitTransforms.Count));

        // Update dynamic ocean uniforms so GPU waves match SimCore Fix32 wave heights frame-for-frame!
        var tf = World.Terrain;
        if (tf.DamBreached != lastBuiltDamBreached)
            RefreshOceanMeshBedUv();

        OceanWaveSpectrum.GetWaveUniforms(tf.CurrentSeaState, waveUniforms);
        oceanMat.SetVector("_WaveParams0", new Vector4(ToF(waveUniforms[0].DirX), ToF(waveUniforms[0].DirZ), ToF(waveUniforms[0].WaveK), ToF(waveUniforms[0].AmpM)));
        oceanMat.SetVector("_WaveParams1", new Vector4(ToF(waveUniforms[1].DirX), ToF(waveUniforms[1].DirZ), ToF(waveUniforms[1].WaveK), ToF(waveUniforms[1].AmpM)));
        oceanMat.SetVector("_WaveParams2", new Vector4(ToF(waveUniforms[2].DirX), ToF(waveUniforms[2].DirZ), ToF(waveUniforms[2].WaveK), ToF(waveUniforms[2].AmpM)));
        oceanMat.SetVector("_WaveParams3", new Vector4(ToF(waveUniforms[3].DirX), ToF(waveUniforms[3].DirZ), ToF(waveUniforms[3].WaveK), ToF(waveUniforms[3].AmpM)));
        oceanMat.SetVector("_WaveSpeeds", new Vector4(ToF(waveUniforms[0].SpeedMps), ToF(waveUniforms[1].SpeedMps), ToF(waveUniforms[2].SpeedMps), ToF(waveUniforms[3].SpeedMps)));
        oceanMat.SetVector("_WavePhases", new Vector4(ToF(waveUniforms[0].Phase0), ToF(waveUniforms[1].Phase0), ToF(waveUniforms[2].Phase0), ToF(waveUniforms[3].Phase0)));
        oceanMat.SetFloat("_OceanSimTime", ToF(World.SimTimeSec));
        oceanMat.SetFloat("_SeaLevelM", tf.SeaLevelMm / 1000f);
        oceanMat.SetFloat("_ReservoirLevelM", tf.ReservoirLevelMm / 1000f);
        oceanMat.SetFloat("_ValleyFloodLevelM", tf.ValleyFloodLevelMm / 1000f);
        oceanMat.SetFloat("_DamBreached", tf.DamBreached != 0 ? 1f : 0f);
        oceanMat.SetFloat("_StormMix", tf.CurrentSeaState == SeaState.Typhoon12 ? 1f : (tf.CurrentSeaState == SeaState.ModerateSwell ? 0.35f : 0f));

        // Sync Waterspout + Giant Sea Monster + Tsunami Rings to GPU shader!
        var ws = tf.Waterspout;
        oceanMat.SetVector("_VortexPosRadius", new Vector4(ToF(ws.Pos.X), ToF(ws.Pos.Z), ToF(ws.CoreRadiusM), ws.Active != 0 ? 1f : 0f));
        oceanMat.SetVector("_VortexParams", new Vector4(ToF(ws.WallHeightM), ToF(ws.EyeDepthM), ToF(ws.SpinAngleRad), 0f));

        var sm = tf.SeaMonster;
        float mYawRad = ToF(sm.Yaw);
        oceanMat.SetVector("_MonsterPosYaw", new Vector4(ToF(sm.Pos.X), ToF(sm.Pos.Z), Mathf.Cos(mYawRad), Mathf.Sin(mYawRad)));
        oceanMat.SetVector("_MonsterSurge", new Vector4(sm.SurgeStrengthPermille / 1000f, sm.Active != 0 ? 1f : 0f, 0f, 0f));
        oceanMat.SetVector("_TsunamiRing0", sm.Ring0.Active != 0 ? new Vector4(ToF(sm.Ring0.Center.X), ToF(sm.Ring0.Center.Z), ToF(sm.Ring0.RadiusM), ToF(sm.Ring0.AmpM)) : Vector4.zero);
        oceanMat.SetVector("_TsunamiRing1", sm.Ring1.Active != 0 ? new Vector4(ToF(sm.Ring1.Center.X), ToF(sm.Ring1.Center.Z), ToF(sm.Ring1.RadiusM), ToF(sm.Ring1.AmpM)) : Vector4.zero);
        oceanMat.SetFloat("_TsunamiWidthM", sm.Ring0.Active != 0 ? ToF(sm.Ring0.WidthM) : (sm.Ring1.Active != 0 ? ToF(sm.Ring1.WidthM) : 7.5f));

        ref readonly var b0 = ref tf.Breaker0;
        ref readonly var b1 = ref tf.Breaker1;
        oceanMat.SetVector("_Breaker0PosDir", new Vector4(ToF(b0.Pos.X), ToF(b0.Pos.Z), ToF(b0.Dir.X), ToF(b0.Dir.Z)));
        oceanMat.SetVector("_Breaker0Geom", new Vector4(ToF(b0.WidthM), b0.CurrentHeightMm / 1000f, b0.CurlPermille / 1000f, b0.Active != 0 ? 1f : 0f));
        oceanMat.SetVector("_Breaker1PosDir", new Vector4(ToF(b1.Pos.X), ToF(b1.Pos.Z), ToF(b1.Dir.X), ToF(b1.Dir.Z)));
        oceanMat.SetVector("_Breaker1Geom", new Vector4(ToF(b1.WidthM), b1.CurrentHeightMm / 1000f, b1.CurlPermille / 1000f, b1.Active != 0 ? 1f : 0f));

        float waveSimT = ToF(World.SimTimeSec);
        UpdateBreakingWaveVisual(0, in b0, waveSimT);
        UpdateBreakingWaveVisual(1, in b1, waveSimT);
        if (lowAngleWaveCam)
            TryApplyLowAngleBarrelCamera();

        if (waterspoutRootTr != null)
        {
            waterspoutRootTr.gameObject.SetActive(ws.Active != 0);
            if (ws.Active != 0)
            {
                waterspoutRootTr.position = SimToWorld(ws.Pos, tf.SeaLevelMm / 1000f);
                if (waterspoutSpinTr != null)
                    waterspoutSpinTr.localRotation = Quaternion.Euler(0f, ToF(ws.SpinAngleRad) * Mathf.Rad2Deg * 1.4f, 0f);
            }
        }

        if (seaMonsterRootTr != null)
        {
            seaMonsterRootTr.gameObject.SetActive(sm.Active != 0);
            if (sm.Active != 0 && monsterSegs.Count == 7)
            {
                float hy = sm.AltitudeMm / 1000f;
                float hx = ToF(sm.Pos.X), hz = ToF(sm.Pos.Z);
                float cy = Mathf.Cos(mYawRad), sy = Mathf.Sin(mYawRad);
                float simT = ToF(World.SimTimeSec);
                float headPitch = -sm.PitchDegTenths / 10f;
                float headYawDeg = -(mYawRad * Mathf.Rad2Deg);
                bool breaching = sm.Phase == SeaMonsterPhase.BreachLeap || sm.Phase == SeaMonsterPhase.SlamImpact;

                monsterSegs[0].position = new Vector3(WorldOffsetX + hx, WorldOffsetY + hy, WorldOffsetZ + hz);
                monsterSegs[0].rotation = Quaternion.Euler(0f, headYawDeg, 0f) * Quaternion.Euler(0f, 0f, -headPitch);

                for (int s = 1; s < monsterSegs.Count; s++)
                {
                    float back = s * 5.2f;
                    float sway = Mathf.Sin(simT * 4.2f - s * 0.95f) * (breaching ? 1.1f : 2.2f) * (s / 6f + 0.35f);
                    float archY = breaching
                        ? hy - s * 1.85f + Mathf.Sin(s * 0.45f) * 2.5f
                        : (tf.SeaLevelMm / 1000f - 0.6f + Mathf.Cos(simT * 3.6f - s * 1.05f) * 1.9f);
                    float segX = hx - cy * back - sy * sway;
                    float segZ = hz - sy * back + cy * sway;
                    monsterSegs[s].position = new Vector3(WorldOffsetX + segX, WorldOffsetY + archY, WorldOffsetZ + segZ);
                    float segPitch = breaching ? (32f - s * 8f) : (Mathf.Sin(simT * 3.6f - s * 1.05f) * 18f);
                    float segYaw = headYawDeg + Mathf.Cos(simT * 4.2f - s * 0.95f) * 16f;
                    monsterSegs[s].rotation = Quaternion.Euler(0f, segYaw, 0f) * Quaternion.Euler(0f, 0f, segPitch);
                }
            }
        }

        int wCnt = 0;
        for (int i = 0; i < World.UnitCount && wCnt < 16; i++)
        {
            ref readonly var u = ref World.Units[i];
            if (u.MotionMode == OceanMotionMode.SeaBuoyancy || u.MotionMode == OceanMotionMode.AmphibiousSurf)
            {
                OceanUnitSpec sp = OceanUnitSpecRegistry.GetSpec(u.Kind);
                float spdSq = ToF(u.Vel.X) * ToF(u.Vel.X) + ToF(u.Vel.Z) * ToF(u.Vel.Z);
                float str = Mathf.Clamp01(0.25f + Mathf.Sqrt(spdSq) * 0.08f);
                wakeVecs[wCnt++] = new Vector4(ToF(u.Pos.X), ToF(u.Pos.Z), Mathf.Max(5f, sp.HalfLengthMm / 650f), str);
            }
        }
        Shader.SetGlobalInt("_Stage12WakeCount", wCnt);
        Shader.SetGlobalVectorArray("_Stage12Wakes", wakeVecs);

        // Sync bridges
        for (int b = 0; b < tf.BridgeCount && b < bridgeRootTransforms.Count; b++)
        {
            ref readonly var br = ref tf.Bridges[b];
            Transform bt = bridgeRootTransforms[b];
            bt.gameObject.SetActive(br.Built != 0);
            if (br.Built != 0)
            {
                Transform wHalf = bt.Find("WestHalf");
                Transform eHalf = bt.Find("EastHalf");
                if (br.Intact != 0)
                {
                    if (wHalf != null) { wHalf.localPosition = Vector3.zero; wHalf.localRotation = Quaternion.identity; }
                    if (eHalf != null) { eHalf.localPosition = Vector3.zero; eHalf.localRotation = Quaternion.identity; }
                }
                else
                {
                    if (wHalf != null) { wHalf.localPosition = new Vector3(-1f, -5.8f, 0f); wHalf.localRotation = Quaternion.Euler(0f, 0f, -24f); }
                    if (eHalf != null) { eHalf.localPosition = new Vector3(1f, -5.8f, 0f); eHalf.localRotation = Quaternion.Euler(0f, 0f, 24f); }
                }
            }
        }

        if (damCenterWallTr != null)
            damCenterWallTr.gameObject.SetActive(tf.DamBreached == 0);

        // Sync all unit transforms (heave, pitch, roll, yaw)
        for (int i = 0; i < World.UnitCount && i < unitTransforms.Count; i++)
        {
            ref readonly var u = ref World.Units[i];
            Transform tr = unitTransforms[i];
            tr.position = SimToWorld(u.Pos, u.AltitudeMm / 1000f);
            float yawDeg = -(ToF(u.Yaw) * Mathf.Rad2Deg);
            tr.rotation = Quaternion.Euler(0f, yawDeg, 0f) * Quaternion.Euler(u.RollDegTenths / 10f, 0f, -u.PitchDegTenths / 10f);
        }

        for (int i = activeFx.Count - 1; i >= 0; i--)
        {
            var fx = activeFx[i];
            if (fx.Go == null || Time.time >= fx.ExpireAt)
            {
                if (fx.Go != null) Destroy(fx.Go);
                activeFx.RemoveAt(i);
            }
            else if (fx.Vel != Vector3.zero)
            {
                fx.Go.transform.position += fx.Vel * dt;
            }
        }
    }

    void EnsureGuiStyles()
    {
        if (whiteTex == null) { whiteTex = new Texture2D(1, 1); whiteTex.SetPixel(0, 0, Color.white); whiteTex.Apply(); }
        if (titleStyle == null)
        {
            titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.Bold };
            titleStyle.normal.textColor = new Color(0.95f, 0.98f, 1f, 1f);
            sectionStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, fontStyle = FontStyle.Bold };
            sectionStyle.normal.textColor = new Color(0.65f, 0.88f, 1f, 1f);
            smallStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, wordWrap = true };
            smallStyle.normal.textColor = new Color(0.90f, 0.94f, 0.98f, 1f);
            btnStyle = new GUIStyle(GUI.skin.button) { fontSize = 12, fontStyle = FontStyle.Bold };
            btnStyle.normal.textColor = Color.white;
            btnStyle.hover.textColor = Color.white;
            btnStyle.active.textColor = Color.white;
            worldTagStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            worldTagStyle.normal.textColor = Color.white;
        }
    }

    void OnGUI()
    {
        if (!IsActive || World == null) return;
        EnsureGuiStyles();
        float scale = GetUiScale();
        float logicalW = Screen.width / scale;
        float logicalH = Screen.height / scale;

        Camera cam = bootstrap?.cameraController != null ? bootstrap.cameraController.cam : Camera.main;
        if (cam != null)
        {
            for (int i = 0; i < World.UnitCount; i++)
            {
                ref readonly var u = ref World.Units[i];
                Vector3 wp = SimToWorld(u.Pos, u.AltitudeMm / 1000f + (u.Kind == OceanUnitKind.AircraftCarrier ? 19f : 4.2f));
                Vector3 sp = cam.WorldToScreenPoint(wp);
                if (sp.z <= 0f) continue;
                float lx = sp.x / scale;
                float ly = (Screen.height - sp.y) / scale;
                if (lx > logicalW - InspectorWidthLogical - 28f || ly < 52f || ly > logicalH - 42f) continue;

                string full = $"{u.Label} [{FormatMotionModeCn(u.MotionMode)}]";
                GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
                float bw = Mathf.Clamp(full.Length * 9.5f + 16f, 118f, 240f);
                GUI.color = (i == selectedUnitId) ? new Color(0.14f, 0.42f, 0.62f, 0.92f) : new Color(0.05f, 0.08f, 0.12f, 0.80f);
                GUI.DrawTexture(new Rect(lx - bw * 0.5f, ly - 16f, bw, 20f), whiteTex);
                GUI.color = Color.white;
                GUI.Label(new Rect(lx - bw * 0.5f, ly - 16f, bw, 20f), full, worldTagStyle);
            }

            if (World.Terrain.Waterspout.Active != 0)
                DrawWorldTag(cam, scale, logicalW, logicalH, World.Terrain.Waterspout.Pos, 17f, "海龙卷 [眼墙+7.2m / 涡旋吸力]", new Color(0.14f, 0.28f, 0.44f, 0.88f));
            if (World.Terrain.Breaker0.Active != 0)
            {
                ref readonly var b0 = ref World.Terrain.Breaker0;
                string bState = b0.CurlPermille >= 750 ? "悬挑卷破!" : (b0.CurlPermille >= 450 ? "卷唇蓄势" : "隆起推涌");
                DrawWorldTag(cam, scale, logicalW, logicalH, b0.Pos + b0.Dir * Fix32.FromInt(4), b0.CurrentHeightMm / 1000f + 2.5f,
                    $"{b0.CurrentHeightMm / 1000.0:0.0}m 卷筒破浪墙 [{bState}]", new Color(0.06f, 0.42f, 0.46f, 0.90f));
            }
            if (World.Terrain.SeaMonster.Active != 0)
            {
                string phCn = World.Terrain.SeaMonster.Phase == SeaMonsterPhase.BreachLeap ? "破水跃出!"
                    : (World.Terrain.SeaMonster.Phase == SeaMonsterPhase.SlamImpact ? "重砸海啸!"
                    : (World.Terrain.SeaMonster.Phase == SeaMonsterPhase.SurfaceSurge ? "破浪奔袭" : "潜游蓄势"));
                DrawWorldTag(cam, scale, logicalW, logicalH, World.Terrain.SeaMonster.Pos, World.Terrain.SeaMonster.AltitudeMm / 1000f + 7.5f, $"巨型海怪 [{phCn}]", new Color(0.08f, 0.36f, 0.34f, 0.90f));
            }
        }

        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));

        // Top Scenario Bar (7 crisp tabs -> zero clipping!)
        GUI.color = new Color(0.05f, 0.08f, 0.12f, 0.90f);
        GUI.DrawTexture(new Rect(0f, 0f, logicalW, 44f), whiteTex);
        GUI.color = Color.white;

        float tx = 8f;
        for (int s = 0; s < 7; s++)
        {
            var sid = (OceanScenarioId)s;
            bool cur = sid == CurrentScenario;
            GUI.backgroundColor = cur ? new Color(0.22f, 0.72f, 0.96f, 1f) : new Color(0.26f, 0.30f, 0.38f, 1f);
            GUI.contentColor = Color.white;
            if (GUI.Button(new Rect(tx, 7f, 132f, 30f), OceanScenarioFactory.GetScenarioTitle(sid), btnStyle))
                LoadScenario(sid);
            tx += 136f;
        }

        GUI.backgroundColor = isPaused ? new Color(0.85f, 0.50f, 0.16f, 1f) : new Color(0.20f, 0.62f, 0.36f, 1f);
        if (GUI.Button(new Rect(tx + 6f, 7f, 64f, 30f), isPaused ? "继续[P]" : "暂停[P]", btnStyle))
            isPaused = !isPaused;
        GUI.backgroundColor = new Color(0.62f, 0.32f, 0.24f, 1f);
        if (GUI.Button(new Rect(tx + 74f, 7f, 62f, 30f), "重开[R]", btnStyle))
            LoadScenario(CurrentScenario);
        GUI.backgroundColor = lowAngleWaveCam ? new Color(0.10f, 0.68f, 0.72f, 1f) : new Color(0.26f, 0.30f, 0.38f, 1f);
        if (GUI.Button(new Rect(tx + 140f, 7f, 94f, 30f), lowAngleWaveCam ? "退回俯视[V]" : "低仰角观浪[V]", btnStyle))
        {
            lowAngleWaveCam = !lowAngleWaveCam;
            if (!lowAngleWaveCam) FocusScenarioCamera(CurrentScenario);
        }
        GUI.backgroundColor = Color.white;
        GUI.contentColor = Color.white;

        // Right Inspector Panel
        float px = logicalW - InspectorWidthLogical - 10f;
        float py = 52f;
        float ph = Mathf.Min(logicalH - 92f, 470f);
        GUI.color = new Color(0.06f, 0.09f, 0.14f, 0.90f);
        GUI.DrawTexture(new Rect(px, py, InspectorWidthLogical, ph), whiteTex);
        GUI.color = Color.white;
        DrawInspectorPanel(px + 10f, py + 8f, InspectorWidthLogical - 20f, ph - 16f);

        // Scenario 7 Sandbox Controls on Left
        if (CurrentScenario == OceanScenarioId.FreeOceanSandbox)
            DrawSandboxPanel(10f, 54f, 326f);

        // Bottom Telemetry Bar
        GUI.color = new Color(0.05f, 0.08f, 0.12f, 0.88f);
        GUI.DrawTexture(new Rect(0f, logicalH - 30f, logicalW, 30f), whiteTex);
        GUI.color = new Color(0.85f, 0.92f, 0.98f, 1f);
        double avgMs = stepSamples > 0 ? accumStepMs / stepSamples : lastStepMs;
        string seaName = FormatSeaStateCn(World.Terrain.CurrentSeaState);
        string bot = $"Stage 12C 真Low-Poly海浪+3D透光卷破巨浪+龙卷/海怪 | t={ToF(World.SimTimeSec):0.0}s | 海况:{seaName} | Sim:{avgMs:0.000}ms | Hash:0x{World.LastStateHash:X12} | [1-7]场景 [V]低仰角 [F10]退出";
        GUI.Label(new Rect(12f, logicalH - 25f, logicalW - 24f, 22f), bot, smallStyle);

        GUI.matrix = Matrix4x4.identity;
        GUI.color = Color.white;
    }

    void DrawWorldTag(Camera cam, float scale, float logicalW, float logicalH, FixVec2 simPos, float heightM, string text, Color bg)
    {
        Vector3 sp = cam.WorldToScreenPoint(SimToWorld(simPos, heightM));
        if (sp.z <= 0f) return;
        float lx = sp.x / scale;
        float ly = (Screen.height - sp.y) / scale;
        if (lx > logicalW - InspectorWidthLogical - 28f || ly < 52f || ly > logicalH - 42f) return;
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
        float bw = Mathf.Clamp(text.Length * 9.5f + 16f, 140f, 240f);
        GUI.color = bg;
        GUI.DrawTexture(new Rect(lx - bw * 0.5f, ly - 16f, bw, 20f), whiteTex);
        GUI.color = Color.white;
        GUI.Label(new Rect(lx - bw * 0.5f, ly - 16f, bw, 20f), text, worldTagStyle);
    }

    void DrawInspectorPanel(float x, float y, float w, float h)
    {
        if (World.UnitCount == 0) return;
        int uid = Mathf.Clamp(selectedUnitId, 0, World.UnitCount - 1);
        ref readonly OceanUnit u = ref World.Units[uid];
        OceanUnitSpec sp = OceanUnitSpecRegistry.GetSpec(u.Kind);

        GUI.Label(new Rect(x, y, w, 24f), $"海洋物理与工兵检视 — {u.Label} (#{uid})", titleStyle);
        y += 24f;

        float ux = x;
        int pillCount = Mathf.Min(World.UnitCount, 6);
        for (int i = 0; i < pillCount; i++)
        {
            GUI.backgroundColor = (i == uid) ? new Color(0.22f, 0.72f, 0.96f, 1f) : new Color(0.26f, 0.30f, 0.38f, 1f);
            GUI.contentColor = Color.white;
            float bw = (w - (pillCount - 1) * 4f) / pillCount;
            if (GUI.Button(new Rect(ux, y, bw, 22f), $"#{i}", btnStyle))
                selectedUnitId = i;
            ux += bw + 4f;
        }
        GUI.backgroundColor = Color.white;
        GUI.color = Color.white;
        y += 28f;

        GUI.Label(new Rect(x, y, w, 20f), "【体格、流体静力姿态与通达态】", sectionStyle);
        y += 20f;
        string info = $"舰型/车种: {sp.NameCn} | 吨位: {sp.MassTons} 吨 | 完好度: {u.HullHp / 10}%\n" +
                      $"运动状态: {FormatMotionModeCn(u.MotionMode)} | 水深: {u.LocalWaterDepthMm / 1000.0:0.0} m\n" +
                      $"海拔/浪高: {u.AltitudeMm / 1000.0:0.0} m | 纵摇: {u.PitchDegTenths / 10.0:0.0}° | 横摇: {u.RollDegTenths / 10.0:0.0}°\n" +
                      $"主炮开火: {u.ShotsFired} | 命中: {u.ShotsHit} | 浪峰遮挡视线: {u.WaveLosBlockedCount} 次";
        GUI.Label(new Rect(x, y, w, 74f), info, smallStyle);
        y += 78f;

        GUI.Label(new Rect(x, y, w, 20f), "【2.5D 分层桥梁与下游水位遥测】", sectionStyle);
        y += 20f;
        string envInfo = $"海况分级: {FormatSeaStateCn(World.Terrain.CurrentSeaState)} | 蓄水库水位: {World.Terrain.ReservoirLevelMm / 1000.0:0.0}m\n" +
                         $"大坝状态: {(World.Terrain.DamBreached != 0 ? "已溃决泄洪!" : "完好拦截")} | 下游谷地水深: {World.Terrain.ValleyFloodLevelMm / 1000.0:0.0}m\n" +
                         $"增量重算耗时: {World.Terrain.LastIncrementalRebuildUs} 微秒 (第 {World.Terrain.IncrementalRebuildCount} 次)";
        if (World.Terrain.BridgeCount > 0)
        {
            ref readonly var br = ref World.Terrain.Bridges[0];
            string bState = br.Built == 0 ? "待工兵架设" : (br.Intact != 0 ? "通车(桥下通航)" : "超重坍塌中断!");
            envInfo += $"\n舟桥#0: {bState} | 限重: {br.MaxLoadTons}t | 现载: {br.CurrentLoadTons}t";
        }
        GUI.Label(new Rect(x, y, w, 78f), envInfo, smallStyle);
        y += 82f;

        GUI.Label(new Rect(x, y, w, 20f), "【可解释因果日志（Pull 实时归因）】", sectionStyle);
        y += 20f;
        int logCnt = World.GetCausalLogCount(uid);
        var sb = new StringBuilder(256);
        for (int k = logCnt - 1; k >= 0; k--)
            sb.Append("• ").AppendLine(World.GetCausalLogAt(uid, k));
        if (logCnt == 0) sb.Append("• 运行正常，无异常事件");
        GUI.Label(new Rect(x, y, w, Mathf.Max(80f, h - (y - 52f))), sb.ToString(), smallStyle);
    }

    void DrawSandboxPanel(float x, float y, float w)
    {
        GUI.color = new Color(0.06f, 0.09f, 0.14f, 0.88f);
        GUI.DrawTexture(new Rect(x, y, w, 424f), whiteTex);
        GUI.color = Color.white;

        float iy = y + 8f;
        GUI.Label(new Rect(x + 10f, iy, w - 20f, 22f), "海洋风浪与工兵沙盘交互台", sectionStyle);
        iy += 24f;

        GUI.backgroundColor = new Color(0.24f, 0.36f, 0.50f, 1f);
        GUI.contentColor = Color.white;

        if (GUI.Button(new Rect(x + 10f, iy, w - 20f, 26f), $"切换海况: {FormatSeaStateCn(World.Terrain.CurrentSeaState)} (点击切换)", btnStyle))
        {
            World.Terrain.CurrentSeaState = (SeaState)(((int)World.Terrain.CurrentSeaState + 1) % 3);
            SyncAtmosphereState();
        }
        iy += 30f;

        if (GUI.Button(new Rect(x + 10f, iy, w - 20f, 26f), "放飞航母 #1 甲板战斗机 (测横摇稳窗弹射)", btnStyle))
        {
            World.RequestCarrierLaunch(1);
            World.SetMoveGoal(1, FixVec2.FromInts(80, 0));
        }
        iy += 30f;

        if (GUI.Button(new Rect(x + 10f, iy, w - 20f, 26f), "令 #3 两栖步战车 游泳+抢滩+过舟桥", btnStyle))
            World.SetMoveGoal(3, FixVec2.FromInts(68, 0));
        iy += 30f;

        if (GUI.Button(new Rect(x + 10f, iy, w - 20f, 26f), "令 #4 68t超重坦克 驶上 MLC-40 浮桥", btnStyle))
            World.SetMoveGoal(4, FixVec2.FromInts(68, 0));
        iy += 30f;

        if (GUI.Button(new Rect(x + 10f, iy, w - 20f, 26f), "投放一艘 4t 高速无人艇至外海 (台风下倾覆)", btnStyle))
        {
            int nid = World.SpawnUnit(Team.Blue, OceanUnitKind.FastUsv, "新投放无人艇", FixVec2.FromInts(-42, 8), Fix32.Zero);
            if (nid >= 0) { World.SetMoveGoal(nid, FixVec2.FromInts(-10, 8)); selectedUnitId = nid; }
        }
        iy += 30f;

        if (GUI.Button(new Rect(x + 10f, iy, w - 20f, 26f), "投放 掠海地效翼机 (台风5.8m巨浪拍击)", btnStyle))
        {
            int gid = World.SpawnUnit(Team.Blue, OceanUnitKind.GroundEffectCraft, "新投放地效翼机", FixVec2.FromInts(-72, 18), Fix32.Zero);
            if (gid >= 0) { World.SetMoveGoal(gid, FixVec2.FromInts(10, 18)); selectedUnitId = gid; }
        }
        iy += 30f;

        bool wsOn = World.Terrain.Waterspout.Active != 0;
        if (GUI.Button(new Rect(x + 10f, iy, w - 20f, 26f), wsOn ? "消除海龙卷风柱" : "生成 12 级强海龙卷 (重塑海面涡旋)", btnStyle))
        {
            if (wsOn) World.ClearWaterspout();
            else World.SpawnWaterspout(FixVec2.FromInts(-54, 14), new FixVec2(Fix32.FromMilli(2200), Fix32.FromMilli(-1000)));
        }
        iy += 30f;

        bool smOn = World.Terrain.SeaMonster.Active != 0;
        if (GUI.Button(new Rect(x + 10f, iy, w - 20f, 26f), smOn ? "隐藏巨型海怪" : "召唤巨型海怪 (破浪V型尾迹)", btnStyle))
        {
            if (smOn) World.ClearSeaMonster();
            else World.SpawnSeaMonster(FixVec2.FromInts(-40, -14), Fix32.FromMilli(260));
        }
        iy += 30f;

        if (GUI.Button(new Rect(x + 10f, iy, w - 20f, 26f), "触发海怪破水跃起 + 重砸兴浪海啸环", btnStyle))
            World.TriggerMonsterBreach();
        iy += 30f;

        if (GUI.Button(new Rect(x + 10f, iy, w - 20f, 26f), sandboxFarView ? "切回近景机位" : "拉远机位检查远景 Low-Poly 折面", btnStyle))
        {
            sandboxFarView = !sandboxFarView;
            lowAngleWaveCam = false;
            FocusScenarioCamera(OceanScenarioId.FreeOceanSandbox);
        }
        iy += 30f;

        if (GUI.Button(new Rect(x + 10f, iy, w - 20f, 26f), "掀起 18m 透光卷筒破浪墙 (按[V]低仰角看)", btnStyle))
        {
            World.SpawnBreakingWave(FixVec2.FromInts(-62, -6), new FixVec2(Fix32.One, Fix32.Zero),
                Fix32.FromInt(72), Fix32.FromMilli(18000), startAgeTicks: 50, maxAgeTicks: 185);
        }
        GUI.backgroundColor = Color.white;
    }

    static string FormatSeaStateCn(SeaState s)
    {
        switch (s)
        {
            case SeaState.Calm: return "平静海面(0.4m浪)";
            case SeaState.ModerateSwell: return "中度涌浪(2.2m浪)";
            default: return "12级台风巨浪(5.8m)";
        }
    }

    static string FormatMotionModeCn(OceanMotionMode m)
    {
        switch (m)
        {
            case OceanMotionMode.Grounded: return "陆地行驶";
            case OceanMotionMode.AmphibiousSurf: return "浅滩涉渡";
            case OceanMotionMode.SeaBuoyancy: return "水面浮航";
            case OceanMotionMode.BridgeDeck: return "舟桥通行";
            case OceanMotionMode.CarrierDeckDocked: return "甲板停驻";
            case OceanMotionMode.CatapultLaunch: return "弹射滑跃!";
            case OceanMotionMode.AirborneFlight: return "自主飞行";
            case OceanMotionMode.FloodedStalled: return "进水抛锚!";
            case OceanMotionMode.Capsized: return "风浪倾覆!";
            case OceanMotionMode.WaveSlammed: return "浪峰拍击失稳!";
            default: return "待命";
        }
    }

    // =========================================================================
    // Automated Standalone CLI Verification & Screenshot Benchmark (--bench12-ocean)
    // =========================================================================
    public void StartBenchFromArgs(string[] args)
    {
        StartCoroutine(RunBenchOceanCoroutine(args));
    }

    IEnumerator RunBenchOceanCoroutine(string[] args)
    {
        string outDir = GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, "out_12_ocean"));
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
            bootstrap.stage8Controller?.SetStressTankCount(0);
            bootstrap.stage8Controller?.SelectCamera(-1);
            if (bootstrap.stage8Controller?.tankRoot != null)
                bootstrap.stage8Controller.tankRoot.SetActive(false);
        }

        // Verify 16-point CPU Fix32 vs shader float parity (Stokes crests + Waterspout + Monster Surge + Tsunami Ring)!
        var parityW = OceanScenarioFactory.CreateScenario(OceanScenarioId.WaterspoutAndLeviathan);
        for (int t = 0; t < 55; t++) parityW.Step();
        float maxWaveParityDiffM = 0f;
        OceanWaveSpectrum.GetWaveUniforms(parityW.Terrain.CurrentSeaState, waveUniforms);
        float ftParity = ToF(parityW.SimTimeSec);
        var pWs = parityW.Terrain.Waterspout;
        var pSm = parityW.Terrain.SeaMonster;
        float wsX = ToF(pWs.Pos.X), wsZ = ToF(pWs.Pos.Z), wsR = ToF(pWs.CoreRadiusM), wsWall = ToF(pWs.WallHeightM), wsEye = ToF(pWs.EyeDepthM), wsSpin = ToF(pWs.SpinAngleRad);
        float mX = ToF(pSm.Pos.X), mZ = ToF(pSm.Pos.Z), mYaw = ToF(pSm.Yaw), mCy = Mathf.Cos(mYaw), mSy = Mathf.Sin(mYaw), mSf = pSm.SurgeStrengthPermille / 1000f;

        for (int p = 0; p < 16; p++)
        {
            Fix32 px = Fix32.FromInt(-78 + (p % 4) * 18);
            Fix32 pz = Fix32.FromInt(-28 + (p / 4) * 18);
            OceanWaveSpectrum.SampleWave(px, pz, parityW.SimTimeSec, parityW.Terrain.CurrentSeaState, out Fix32 cpuWaveY, out _, out _, out _, out _);
            Fix32 cpuDistY = parityW.Terrain.SampleDisturbanceHeightM(px, pz);
            float cpuTotal = ToF(cpuWaveY) + ToF(cpuDistY);

            float fx = ToF(px), fz = ToF(pz);
            float gpuWaveY = 0f;
            for (int w = 0; w < 4; w++)
            {
                float dot = fx * ToF(waveUniforms[w].DirX) + fz * ToF(waveUniforms[w].DirZ);
                float ph = dot * ToF(waveUniforms[w].WaveK) - ToF(waveUniforms[w].SpeedMps) * ftParity + ToF(waveUniforms[w].Phase0);
                float s = Mathf.Sin(ph);
                gpuWaveY += ToF(waveUniforms[w].AmpM) * (s + 0.32f * (2f * s * s - 1f));
            }
            float gpuDistY = 0f;
            if (pWs.Active != 0)
            {
                float dx = fx - wsX, dz = fz - wsZ;
                float r = Mathf.Sqrt(dx * dx + dz * dz);
                if (r < 46f)
                {
                    float u = r / wsR;
                    float eyeDip = -wsEye / (1f + u * u * 1.8f);
                    float wr = u - 1.15f;
                    float wallRing = wsWall / (1f + wr * wr * 3.2f);
                    float um = u - 1.5f;
                    float spiral = (2.1f * Mathf.Sin(r * 0.42f - 3f * Mathf.Atan2(dz, dx) - wsSpin)) / (1f + um * um * 0.65f);
                    gpuDistY += (eyeDip + wallRing + spiral) * Mathf.Clamp01((46f - r) / 10f);
                }
            }
            if (pSm.Active != 0)
            {
                float dx = fx - mX, dz = fz - mZ;
                if (dx * dx + dz * dz < 3844f)
                {
                    float fwd = dx * mCy + dz * mSy, side = -dx * mSy + dz * mCy;
                    float bx = (fwd - 12f) / 11f, bz = side / 10f;
                    float bow = 4.8f / (1f + (bx * bx + bz * bz) * 1.4f);
                    float sx = (fwd + 14f) / 14f, sz = side / 11f;
                    float stern = -3.8f / (1f + (sx * sx + sz * sz) * 1.3f);
                    float armT = 5.5f + Mathf.Max(0f, 6f - fwd) * 0.45f;
                    float ad = (Mathf.Abs(side) - armT) / 4.2f;
                    float fwdFade = Mathf.Clamp01((fwd + 50f) / 18f) * Mathf.Clamp01((10f - fwd) / 10f);
                    gpuDistY += (bow + stern + (2.6f * fwdFade) / (1f + ad * ad * 2.2f)) * mSf;
                }
                gpuDistY += EvalFloatRingParity(pSm.Ring0, fx, fz) + EvalFloatRingParity(pSm.Ring1, fx, fz);
            }
            gpuDistY += EvalFloatBreakerParity(parityW.Terrain.Breaker0, fx, fz) + EvalFloatBreakerParity(parityW.Terrain.Breaker1, fx, fz);
            gpuDistY = Mathf.Clamp(gpuDistY, -9.5f, 13.5f);
            float diff = Mathf.Abs(cpuTotal - (gpuWaveY + gpuDistY));
            if (diff > maxWaveParityDiffM) maxWaveParityDiffM = diff;
        }

        var specs = new (OceanScenarioId Id, string ShotName, int SimTicks, int ShotTick, int SelectId)[]
        {
            (OceanScenarioId.TyphoonWaveSeakeeping, "s12_01_typhoon.png", 170, 40, 1),
            (OceanScenarioId.AmphibiousBeachAssault, "s12_02_amphibious.png", 240, 120, 0),
            (OceanScenarioId.LayeredBridgeAndCollapse, "s12_03_bridge_collapse.png", 360, 290, 3),
            (OceanScenarioId.DamBreachDynamicFlood, "s12_04_dam_flood.png", 240, 165, 1),
            (OceanScenarioId.CarrierDynamicDeckOps, "s12_05_carrier_deck.png", 150, 26, 1),
            (OceanScenarioId.WaterspoutAndLeviathan, "s12_06_vortex_leviathan.png", 110, 26, 0),
            (OceanScenarioId.FreeOceanSandbox, "s12_07_sandbox.png", 45, 44, 0)
        };

        var jsonSb = new StringBuilder(2048);
        jsonSb.Append("{\n  \"cpu_gpu_wave_max_diff_m\": ").Append(maxWaveParityDiffM.ToString("0.0000", CultureInfo.InvariantCulture)).Append(",\n  \"scenarios\": [\n");
        var frameWatch = Stopwatch.StartNew();
        var stepWatch = new Stopwatch();
        double totalRenderFrames = 0;
        double totalRenderSec = 0;
        bool allPassed = maxWaveParityDiffM < 0.05f;

        for (int s = 0; s < specs.Length; s++)
        {
            var sp = specs[s];
            LoadScenario(sp.Id);
            selectedUnitId = sp.SelectId;
            yield return null;

            bool sawGunboatUnder = false;
            bool sawCatapult = false;
            bool sawValleyBuoyancy = false;
            bool sawMonsterBreach = false;
            bool sawTsunamiRing = false;
            bool shotCaptured = false;
            bool barrelShotCaptured = false;
            bool farShotCaptured = false;
            var sw = Stopwatch.StartNew();

            for (int t = 0; t < sp.SimTicks; t++)
            {
                stepWatch.Restart();
                World.Step();
                stepWatch.Stop();
                lastStepMs = stepWatch.Elapsed.TotalMilliseconds;
                accumStepMs += lastStepMs;
                stepSamples++;

                World.DrainRenderEvents(eventScratch);
                SpawnFxEvents(eventScratch);

                if (sp.Id == OceanScenarioId.LayeredBridgeAndCollapse && World.Terrain.Bridges[0].Intact != 0 &&
                    World.Units[1].Pos.Z > Fix32.FromInt(-4) && World.Units[1].Pos.Z < Fix32.FromInt(4))
                    sawGunboatUnder = true;
                if (sp.Id == OceanScenarioId.DamBreachDynamicFlood && World.Units[2].MotionMode == OceanMotionMode.SeaBuoyancy)
                    sawValleyBuoyancy = true;
                if (sp.Id == OceanScenarioId.CarrierDynamicDeckOps && World.Units[1].MotionMode == OceanMotionMode.CatapultLaunch)
                    sawCatapult = true;
                if (sp.Id == OceanScenarioId.WaterspoutAndLeviathan)
                {
                    if (World.Terrain.SeaMonster.AltitudeMm >= 14000) sawMonsterBreach = true;
                    if (World.Terrain.SeaMonster.Ring0.Active != 0) sawTsunamiRing = true;
                }

                if (captureShots && !shotCaptured && t >= sp.ShotTick)
                {
                    shotCaptured = true;
                    SyncDynamicVisuals(0.05f);
                    yield return new WaitForEndOfFrame();
                    var tex = ScreenCapture.CaptureScreenshotAsTexture();
                    if (tex != null)
                    {
                        File.WriteAllBytes(Path.Combine(outDir, sp.ShotName), tex.EncodeToPNG());
                        Destroy(tex);
                    }
                    if (sp.Id == OceanScenarioId.TyphoonWaveSeakeeping && !barrelShotCaptured)
                    {
                        barrelShotCaptured = true;
                        lowAngleWaveCam = true;
                        SyncDynamicVisuals(0.05f);
                        yield return null;
                        yield return new WaitForEndOfFrame();
                        var bTex = ScreenCapture.CaptureScreenshotAsTexture();
                        if (bTex != null)
                        {
                            File.WriteAllBytes(Path.Combine(outDir, "s12_01b_barrel_lowangle.png"), bTex.EncodeToPNG());
                            Destroy(bTex);
                        }
                        lowAngleWaveCam = false;
                        SyncDynamicVisuals(0.05f);
                        yield return null;
                    }
                }

                // Zoomed-out far view check during expanding Leviathan Tsunami Ring + Waterspout + angular Low-Poly sea
                if (captureShots && sp.Id == OceanScenarioId.WaterspoutAndLeviathan && !farShotCaptured && t >= 68)
                {
                    farShotCaptured = true;
                    if (bootstrap?.cameraController != null)
                        bootstrap.cameraController.FocusPoint(new Vector3(WorldOffsetX - 48f, WorldOffsetY + 6f, WorldOffsetZ), 165f, 18f);
                    SyncDynamicVisuals(0.05f);
                    yield return null;
                    yield return new WaitForEndOfFrame();
                    var texFar = ScreenCapture.CaptureScreenshotAsTexture();
                    if (texFar != null)
                    {
                        File.WriteAllBytes(Path.Combine(outDir, "s12_06b_far_lowpoly.png"), texFar.EncodeToPNG());
                        Destroy(texFar);
                    }
                }

                if (t % 3 == 0)
                {
                    frameWatch.Restart();
                    SyncDynamicVisuals(0.05f);
                    yield return null;
                    frameWatch.Stop();
                    if (t >= 9)
                    {
                        totalRenderSec += frameWatch.Elapsed.TotalSeconds;
                        totalRenderFrames += 1.0;
                    }
                }
            }
            sw.Stop();

            bool pass = EvaluateScenario(sp.Id, sawGunboatUnder, sawCatapult, sawValleyBuoyancy, sawMonsterBreach, sawTsunamiRing, out string detail);
            if (!pass) allPassed = false;

            jsonSb.Append("    {\"id\": ").Append((int)sp.Id + 1)
                  .Append(", \"title\": \"").Append(OceanScenarioFactory.GetScenarioTitle(sp.Id)).Append("\"")
                  .Append(", \"pass\": ").Append(pass ? "true" : "false")
                  .Append(", \"ticks\": ").Append(sp.SimTicks)
                  .Append(", \"sim_ms_total\": ").Append(sw.Elapsed.TotalMilliseconds.ToString("0.00", CultureInfo.InvariantCulture))
                  .Append(", \"hash\": \"").Append(World.LastStateHash.ToString("X16")).Append("\"")
                  .Append(", \"detail\": \"").Append(detail.Replace("\"", "'")).Append("\"}")
                  .Append(s < specs.Length - 1 ? ",\n" : "\n");
        }

        double avgFps = totalRenderSec > 0.001 ? totalRenderFrames / totalRenderSec : 60.0;
        jsonSb.Append("  ],\n  \"all_passed\": ").Append(allPassed ? "true" : "false")
              .Append(",\n  \"render_avg_fps\": ").Append(avgFps.ToString("0.1", CultureInfo.InvariantCulture)).Append("\n}\n");

        File.WriteAllText(Path.Combine(outDir, "bench12_ocean_summary.json"), jsonSb.ToString(), new UTF8Encoding(false));
        Debug.Log($"[Stage12Bench] DONE all_passed={allPassed} waveDiff={maxWaveParityDiffM:0.0000}m avgFps={avgFps:0.1}");
        Application.Quit(allPassed ? 0 : 1);
    }

    static float EvalFloatRingParity(in TsunamiRingState ring, float x, float z)
    {
        if (ring.Active == 0) return 0f;
        float cx = ToF(ring.Center.X), cz = ToF(ring.Center.Z);
        float rad = ToF(ring.RadiusM), amp = ToF(ring.AmpM), w = ToF(ring.WidthM);
        float dx = x - cx, dz = z - cz;
        float r = Mathf.Sqrt(dx * dx + dz * dz);
        float u = (r - rad) / w;
        float ub = u + 1.15f;
        return amp * (1f / (1f + u * u * 2.2f) - 0.52f / (1f + ub * ub * 2.0f));
    }

    static float EvalFloatBreakerParity(in BreakingWaveState br, float x, float z)
    {
        if (br.Active == 0 || br.CurrentHeightMm <= 500 || br.WidthM.Raw <= 0) return 0f;
        float px = ToF(br.Pos.X), pz = ToF(br.Pos.Z);
        float dx = ToF(br.Dir.X), dz = ToF(br.Dir.Z);
        float rx = x - px, rz = z - pz;
        float fwd = rx * dx + rz * dz;
        if (fwd < -24f || fwd > 24f) return 0f;
        float side = -rx * dz + rz * dx;
        float halfW = ToF(br.WidthM) * 0.5f;
        if (Mathf.Abs(side) > halfW + 8f) return 0f;
        float latT = Mathf.Clamp01(1f - Mathf.Abs(side) / (halfW + 6f));
        float uBack = (fwd + 8f) / 10f;
        float uFront = (fwd - 10f) / 8f;
        float riseM = Mathf.Min(6.2f, (br.CurrentHeightMm * 360 / 1000) / 1000f) / (1f + uBack * uBack * 1.45f);
        float troughM = Mathf.Min(2.8f, (br.CurrentHeightMm * 160 / 1000) / 1000f) / (1f + uFront * uFront * 1.65f);
        return (riseM - troughM) * latT;
    }

    bool EvaluateScenario(OceanScenarioId id, bool sawGunboatUnder, bool sawCatapult, bool sawValleyBuoyancy, bool sawMonsterBreach, bool sawTsunamiRing, out string detail)
    {
        switch (id)
        {
            case OceanScenarioId.TyphoonWaveSeakeeping:
                bool ok1 = World.Units[1].MotionMode == OceanMotionMode.Capsized &&
                           World.Units[0].MotionMode == OceanMotionMode.SeaBuoyancy &&
                           (World.Units[0].WaveLosBlockedCount > 0 || World.Units[2].WaveLosBlockedCount > 0) &&
                           World.Units[3].MotionMode == OceanMotionMode.WaveSlammed;
                detail = $"USV={World.Units[1].MotionMode}, DD_WaveLos={World.Units[0].WaveLosBlockedCount}, Ekranoplan={World.Units[3].MotionMode}";
                return ok1;
            case OceanScenarioId.AmphibiousBeachAssault:
                bool ok2 = World.Units[0].MotionMode == OceanMotionMode.Grounded &&
                           World.Units[0].Pos.X > Fix32.FromInt(30) &&
                           World.Units[2].MotionMode == OceanMotionMode.FloodedStalled;
                detail = $"AmphibIFV_X={ToF(World.Units[0].Pos.X):0.0}, MBT={World.Units[2].MotionMode}";
                return ok2;
            case OceanScenarioId.LayeredBridgeAndCollapse:
                bool ok3 = sawGunboatUnder &&
                           World.Units[1].Pos.Z > Fix32.FromInt(35) &&
                           World.Units[2].Pos.X > Fix32.FromInt(50) &&
                           World.Terrain.Bridges[0].Intact == 0 &&
                           World.Units[3].MotionMode == OceanMotionMode.FloodedStalled &&
                           World.Units[4].Pos.X < Fix32.FromInt(16);
                detail = $"GunboatUnder={sawGunboatUnder}, IFV_X={ToF(World.Units[2].Pos.X):0.0}, BridgeIntact={World.Terrain.Bridges[0].Intact}, SuperHeavy={World.Units[3].MotionMode}, TruckX={ToF(World.Units[4].Pos.X):0.0}";
                return ok3;
            case OceanScenarioId.DamBreachDynamicFlood:
                bool ok4 = World.Terrain.DamBreached != 0 &&
                           World.Units[0].MotionMode == OceanMotionMode.FloodedStalled &&
                           World.Units[1].MotionMode == OceanMotionMode.Grounded &&
                           World.Units[1].Pos.X > Fix32.FromInt(65) &&
                           sawValleyBuoyancy &&
                           World.Units[2].Pos.X > Fix32.FromInt(65);
                detail = $"FloodLvl={World.Terrain.ValleyFloodLevelMm}mm, InValleyTruck={World.Units[0].MotionMode}, RerouteTruckX={ToF(World.Units[1].Pos.X):0.0}, AmphibSwam={sawValleyBuoyancy}";
                return ok4;
            case OceanScenarioId.CarrierDynamicDeckOps:
                bool ok5 = sawCatapult &&
                           World.Units[1].MotionMode == OceanMotionMode.AirborneFlight &&
                           World.Units[2].MotionMode == OceanMotionMode.CarrierDeckDocked;
                detail = $"Catapult={sawCatapult}, Jet1={World.Units[1].MotionMode}, Jet2DockedRoll={World.Units[2].RollDegTenths / 10.0:0.0}deg";
                return ok5;
            case OceanScenarioId.WaterspoutAndLeviathan:
                bool ok6 = World.Terrain.Waterspout.Active != 0 &&
                           World.Terrain.SeaMonster.Active != 0 &&
                           sawMonsterBreach &&
                           sawTsunamiRing &&
                           World.Units[1].MotionMode == OceanMotionMode.Capsized &&
                           World.Units[0].MotionMode == OceanMotionMode.SeaBuoyancy;
                detail = $"Waterspout=Active, MonsterBreach={sawMonsterBreach}, Tsunami={sawTsunamiRing}, USV={World.Units[1].MotionMode}, DD={World.Units[0].MotionMode}";
                return ok6;
            default:
                detail = $"Sandbox units={World.UnitCount}, Sea={World.Terrain.CurrentSeaState}";
                return World.UnitCount == 5;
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
