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
    public const float WorldOffsetY = 6f;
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
    Material fxTracerMat, fxSplashMat, fxWarnMat;

    readonly OceanWaveUniformData[] waveUniforms = new OceanWaveUniformData[4];
    readonly Vector4[] wakeVecs = new Vector4[16];
    readonly List<OceanRenderEvent> eventScratch = new List<OceanRenderEvent>(64);

    readonly List<Transform> unitTransforms = new List<Transform>();
    readonly List<Transform> bridgeRootTransforms = new List<Transform>();
    Transform damCenterWallTr;
    byte lastBuiltDamBreached = 255;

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
        if (CurrentScenario == OceanScenarioId.FreeOceanSandbox && p.x <= 340f && p.y <= 340f) return true;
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
        string targetState = World.Terrain.CurrentSeaState == SeaState.Typhoon12 ? "rain" : "noon";
        bootstrap.stage8Controller.SetState(targetState);
    }

    void FocusScenarioCamera(OceanScenarioId s)
    {
        if (bootstrap?.cameraController == null) return;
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
            default:
                look = new Vector3(WorldOffsetX - 8f, WorldOffsetY + 3f, WorldOffsetZ + 0f);
                dist = 104f; yaw = 20f; break;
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
            if (kb.rKey.wasPressedThisFrame) { LoadScenario(CurrentScenario); return; }
            if (kb.digit1Key.wasPressedThisFrame) { LoadScenario(OceanScenarioId.TyphoonWaveSeakeeping); return; }
            if (kb.digit2Key.wasPressedThisFrame) { LoadScenario(OceanScenarioId.AmphibiousBeachAssault); return; }
            if (kb.digit3Key.wasPressedThisFrame) { LoadScenario(OceanScenarioId.LayeredBridgeAndCollapse); return; }
            if (kb.digit4Key.wasPressedThisFrame) { LoadScenario(OceanScenarioId.DamBreachDynamicFlood); return; }
            if (kb.digit5Key.wasPressedThisFrame) { LoadScenario(OceanScenarioId.CarrierDynamicDeckOps); return; }
            if (kb.digit6Key.wasPressedThisFrame) { LoadScenario(OceanScenarioId.FreeOceanSandbox); return; }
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

        terrainMat = new Material(terrainSh != null ? terrainSh : lit);
        oceanMat = new Material(oceanSh != null ? oceanSh : unlit);

        matBlue = new Material(lit) { color = new Color(0.22f, 0.56f, 0.86f, 1f) };
        matRed = new Material(lit) { color = new Color(0.84f, 0.28f, 0.24f, 1f) };
        matTruck = new Material(lit) { color = new Color(0.88f, 0.62f, 0.18f, 1f) };
        matOlive = new Material(lit) { color = new Color(0.36f, 0.44f, 0.30f, 1f) };
        matDark = new Material(lit) { color = new Color(0.16f, 0.18f, 0.22f, 1f) };
        matDeck = new Material(lit) { color = new Color(0.24f, 0.27f, 0.31f, 1f) };
        matConcrete = new Material(lit) { color = new Color(0.58f, 0.56f, 0.52f, 1f) };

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
        damCenterWallTr = null;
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

    void BuildOceanMesh()
    {
        const int nx = 144;
        const int nz = 96;
        int vCount = (nx + 1) * (nz + 1);
        var verts = new Vector3[vCount];
        var uvs = new Vector2[vCount];
        var tris = new int[nx * nz * 6];

        var tf = World.Terrain;
        for (int iz = 0; iz <= nz; iz++)
        {
            float lz = -64f + (128f * iz) / nz;
            for (int ix = 0; ix <= nx; ix++)
            {
                float lx = -96f + (192f * ix) / nx;
                int vIdx = iz * (nx + 1) + ix;
                verts[vIdx] = new Vector3(lx, 0f, lz);

                int cx = Mathf.Clamp(Mathf.FloorToInt((lx + 96f) * 0.5f), 0, CoastalTerrainField.GridW - 1);
                int cz = Mathf.Clamp(Mathf.FloorToInt((lz + 64f) * 0.5f), 0, CoastalTerrainField.GridH - 1);
                int gIdx = cz * CoastalTerrainField.GridW + cx;
                uvs[vIdx] = new Vector2(tf.BedElevationMm[gIdx] / 1000f, tf.FloodZones[gIdx]);
            }
        }

        int ti = 0;
        for (int iz = 0; iz < nz; iz++)
        {
            for (int ix = 0; ix < nx; ix++)
            {
                int a = iz * (nx + 1) + ix;
                int b = a + 1;
                int c = a + (nx + 1);
                int d = c + 1;
                tris[ti++] = a; tris[ti++] = c; tris[ti++] = d;
                tris[ti++] = a; tris[ti++] = d; tris[ti++] = b;
            }
        }

        oceanMesh = new Mesh { name = "Stage12_LowPolyOceanMesh" };
        oceanMesh.vertices = verts;
        oceanMesh.uv = uvs;
        oceanMesh.triangles = tris;
        oceanMesh.RecalculateNormals();
        oceanMesh.bounds = new Bounds(Vector3.zero, new Vector3(220f, 30f, 160f));

        oceanGo = new GameObject("LowPolyOceanSurface");
        oceanGo.transform.SetParent(labRoot.transform, false);
        oceanGo.transform.position = new Vector3(WorldOffsetX, WorldOffsetY, WorldOffsetZ);
        oceanGo.AddComponent<MeshFilter>().sharedMesh = oceanMesh;
        oceanGo.AddComponent<MeshRenderer>().sharedMaterial = oceanMat;
        lastBuiltDamBreached = World.Terrain.DamBreached;
    }

    void RefreshOceanMeshBedUv()
    {
        if (oceanMesh == null) return;
        const int nx = 144;
        const int nz = 96;
        Vector2[] uvs = oceanMesh.uv;
        var tf = World.Terrain;
        for (int iz = 0; iz <= nz; iz++)
        {
            float lz = -64f + (128f * iz) / nz;
            for (int ix = 0; ix <= nx; ix++)
            {
                float lx = -96f + (192f * ix) / nx;
                int vIdx = iz * (nx + 1) + ix;
                int cx = Mathf.Clamp(Mathf.FloorToInt((lx + 96f) * 0.5f), 0, CoastalTerrainField.GridW - 1);
                int cz = Mathf.Clamp(Mathf.FloorToInt((lz + 64f) * 0.5f), 0, CoastalTerrainField.GridH - 1);
                int gIdx = cz * CoastalTerrainField.GridW + cx;
                uvs[vIdx] = new Vector2(tf.BedElevationMm[gIdx] / 1000f, tf.FloodZones[gIdx]);
            }
        }
        oceanMesh.uv = uvs;
        lastBuiltDamBreached = tf.DamBreached;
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
            else if (e.Type == OceanRenderEventType.BridgeCollapsed || e.Type == OceanRenderEventType.DamBreach || e.Type == OceanRenderEventType.WaveSlam)
            {
                Vector3 wp = SimToWorld(e.FromPos, e.AltitudeMm / 1000f + 0.4f);
                var ring = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                Destroy(ring.GetComponent<Collider>());
                ring.transform.position = wp;
                float rScale = e.Type == OceanRenderEventType.DamBreach ? 11.5f : 6.8f;
                ring.transform.localScale = new Vector3(rScale, 0.16f, rScale);
                ring.GetComponent<MeshRenderer>().sharedMaterial = fxWarnMat;
                activeFx.Add(new ActiveFx { Go = ring, ExpireAt = Time.time + 0.65f, Vel = new Vector3(0f, 0.9f, 0f) });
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
        }

        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));

        // Top Scenario Bar (6 roomy tabs -> zero clipping!)
        GUI.color = new Color(0.05f, 0.08f, 0.12f, 0.90f);
        GUI.DrawTexture(new Rect(0f, 0f, logicalW, 44f), whiteTex);
        GUI.color = Color.white;

        float tx = 8f;
        for (int s = 0; s < 6; s++)
        {
            var sid = (OceanScenarioId)s;
            bool cur = sid == CurrentScenario;
            GUI.backgroundColor = cur ? new Color(0.22f, 0.72f, 0.96f, 1f) : new Color(0.26f, 0.30f, 0.38f, 1f);
            GUI.contentColor = Color.white;
            if (GUI.Button(new Rect(tx, 7f, 144f, 30f), OceanScenarioFactory.GetScenarioTitle(sid), btnStyle))
                LoadScenario(sid);
            tx += 150f;
        }

        GUI.backgroundColor = isPaused ? new Color(0.85f, 0.50f, 0.16f, 1f) : new Color(0.20f, 0.62f, 0.36f, 1f);
        if (GUI.Button(new Rect(tx + 8f, 7f, 68f, 30f), isPaused ? "继续[P]" : "暂停[P]", btnStyle))
            isPaused = !isPaused;
        GUI.backgroundColor = new Color(0.62f, 0.32f, 0.24f, 1f);
        if (GUI.Button(new Rect(tx + 80f, 7f, 66f, 30f), "重开[R]", btnStyle))
            LoadScenario(CurrentScenario);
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

        // Scenario 6 Sandbox Controls on Left
        if (CurrentScenario == OceanScenarioId.FreeOceanSandbox)
            DrawSandboxPanel(10f, 54f, 326f);

        // Bottom Telemetry Bar
        GUI.color = new Color(0.05f, 0.08f, 0.12f, 0.88f);
        GUI.DrawTexture(new Rect(0f, logicalH - 30f, logicalW, 30f), whiteTex);
        GUI.color = new Color(0.85f, 0.92f, 0.98f, 1f);
        double avgMs = stepSamples > 0 ? accumStepMs / stepSamples : lastStepMs;
        string seaName = FormatSeaStateCn(World.Terrain.CurrentSeaState);
        string bot = $"Stage 12 狂风巨浪海洋与2.5D工兵无头核 | t={ToF(World.SimTimeSec):0.0}s | 海况:{seaName} | Sim:{avgMs:0.000}ms | Hash:0x{World.LastStateHash:X12} | 增量重算:{World.Terrain.LastIncrementalRebuildUs}us | [1-6]切场景 [F10]退出";
        GUI.Label(new Rect(12f, logicalH - 25f, logicalW - 24f, 22f), bot, smallStyle);

        GUI.matrix = Matrix4x4.identity;
        GUI.color = Color.white;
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
        GUI.DrawTexture(new Rect(x, y, w, 270f), whiteTex);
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

        // Verify exact CPU Fix32 wave equation vs GPU float equation parity across 8 sample points!
        float maxWaveParityDiffM = 0f;
        Fix32 tCheck = Fix32.FromMilli(3250);
        OceanWaveSpectrum.GetWaveUniforms(SeaState.Typhoon12, waveUniforms);
        for (int p = 0; p < 8; p++)
        {
            Fix32 px = Fix32.FromInt(-50 + p * 13);
            Fix32 pz = Fix32.FromInt(-30 + p * 8);
            OceanWaveSpectrum.SampleWave(px, pz, tCheck, SeaState.Typhoon12, out Fix32 cpuY, out _, out _, out _, out _);
            float gpuY = 0f;
            float fx = ToF(px), fz = ToF(pz), ft = ToF(tCheck);
            for (int w = 0; w < 4; w++)
            {
                float dot = fx * ToF(waveUniforms[w].DirX) + fz * ToF(waveUniforms[w].DirZ);
                float ph = dot * ToF(waveUniforms[w].WaveK) - ToF(waveUniforms[w].SpeedMps) * ft + ToF(waveUniforms[w].Phase0);
                gpuY += ToF(waveUniforms[w].AmpM) * Mathf.Sin(ph);
            }
            float diff = Mathf.Abs(ToF(cpuY) - gpuY);
            if (diff > maxWaveParityDiffM) maxWaveParityDiffM = diff;
        }

        var specs = new (OceanScenarioId Id, string ShotName, int SimTicks, int ShotTick, int SelectId)[]
        {
            (OceanScenarioId.TyphoonWaveSeakeeping, "s12_01_typhoon.png", 170, 95, 1),
            (OceanScenarioId.AmphibiousBeachAssault, "s12_02_amphibious.png", 240, 120, 0),
            (OceanScenarioId.LayeredBridgeAndCollapse, "s12_03_bridge_collapse.png", 360, 290, 3),
            (OceanScenarioId.DamBreachDynamicFlood, "s12_04_dam_flood.png", 240, 165, 1),
            (OceanScenarioId.CarrierDynamicDeckOps, "s12_05_carrier_deck.png", 150, 26, 1),
            (OceanScenarioId.FreeOceanSandbox, "s12_06_sandbox.png", 45, 44, 0)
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
            bool shotCaptured = false;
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

            bool pass = EvaluateScenario(sp.Id, sawGunboatUnder, sawCatapult, sawValleyBuoyancy, out string detail);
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

    bool EvaluateScenario(OceanScenarioId id, bool sawGunboatUnder, bool sawCatapult, bool sawValleyBuoyancy, out string detail)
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
