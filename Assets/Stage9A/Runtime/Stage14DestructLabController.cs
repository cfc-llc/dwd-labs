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
/// Stage 14B: Multi-Style Procedural Destructible Buildings & Bridges Lab (--destructlab / --bench14-destruct).
/// Uses Stage 9F-grade compound procedural geometry & Stage8F PBR shading across Cyberpunk <-> Steampunk
/// 4-layer penetration blending (0%..100%), non-binary localized craters with exposed structural skeletons,
/// rotating brass windmills, soft translucent chimney smoke/steam plumes, and dusk/daylight lighting toggle [L].
/// </summary>
public class Stage14DestructLabController : MonoBehaviour
{
    public Stage9ARtsBootstrap bootstrap;
    public bool IsActive { get; private set; }
    public DestructibleWorld World { get; private set; }
    public DestructScenarioId CurrentScenario { get; private set; } = DestructScenarioId.MixedTower10Cyber90Steam;

    const float WorldOffsetX = -115f;
    const float WorldOffsetY = 30f;
    const float WorldOffsetZ = 185f;
    const float FixedSimDt = 0.05f;

    // Sandbox, Lighting & Weapon state
    int sandboxCyberMixPct = 10; // Default to J's signature 10% Cyber + 90% Steampunk!
    StructureArchetype sandboxArch = StructureArchetype.Skyscraper;
    uint currentSeed = 14001u;
    int weaponMode = 0; // 0 = Local Wall Breacher, 1 = Pier/Column Buster, 2 = Heavy Demolition
    bool useAuroraDusk = true;
    string savedAtmosphereState = "noon";

    bool isPaused;
    float simAccum;
    float smokeEmitTimer;
    readonly Stopwatch simSw = new Stopwatch();
    double accumStepMs;
    int stepSamples;
    double lastStepMs;
    readonly List<DestructEvent> evScratch = new List<DestructEvent>(64);

    // Camera orbit
    float orbitYaw = 34f;
    float orbitPitch = 20f;
    float orbitDist = 40f;
    Vector3 focusLocal = new Vector3(0f, 11f, 0f);
    bool rmbDraggingCam;
    Vector2 rmbLastPos;

    // 3D Scene objects & synced visuals
    GameObject labRoot;
    Material structMat;
    Material terrainMat;
    Material riverMat;
    Material roadMat;
    Material convoyBlueMat;
    Material convoyGoldMat;
    Material windmillBladeMat;
    Material fxChimneySmokeMat;
    Material fxSteamMat;
    Material fxBlastSmokeMat;
    Material fxSparkMat;
    Material fxTracerMat;
    Mesh smokeQuadMesh;
    MaterialPropertyBlock smokeMpb;

    readonly Stage14ArchitectureMeshBuilder archBuilder = new Stage14ArchitectureMeshBuilder();
    readonly Dictionary<int, StructVisual> structVisuals = new Dictionary<int, StructVisual>(8);
    readonly Dictionary<int, ChunkVisual> chunkVisuals = new Dictionary<int, ChunkVisual>(16);
    readonly List<GameObject> convoyVisuals = new List<GameObject>(8);
    readonly List<ActiveSmokePuff> activeSmoke = new List<ActiveSmokePuff>(180);
    readonly List<ActiveFxPiece> activeFx = new List<ActiveFxPiece>(96);
    readonly List<Mesh> envMeshes = new List<Mesh>(16);
    readonly List<Light> warmStreetLights = new List<Light>(8);
    GameObject rubbleGroupGo;
    Mesh rubbleMesh;
    int lastRubbleCount = -1;

    // GUI
    Texture2D whiteTex;
    GUIStyle titleStyle;
    GUIStyle bodyStyle;
    GUIStyle smallStyle;
    GUIStyle btnStyle;
    Rect panelRect;
    Rect topBarRect;

    class StructVisual
    {
        public int StructId;
        public int BuiltRevision = -1;
        public GameObject Go;
        public MeshFilter Mf;
        public MeshCollider Mc;
        public Mesh Mesh;
        public readonly List<Stage14ArchitectureMeshBuilder.SmokeEmitterPoint> SmokePoints = new List<Stage14ArchitectureMeshBuilder.SmokeEmitterPoint>(8);
        public readonly List<Stage14ArchitectureMeshBuilder.WindmillAnchor> WindmillAnchors = new List<Stage14ArchitectureMeshBuilder.WindmillAnchor>(2);
        public readonly List<Transform> WindmillHubs = new List<Transform>(2);
    }

    class ChunkVisual
    {
        public int ChunkId;
        public GameObject Go;
        public Mesh Mesh;
    }

    class ActiveSmokePuff
    {
        public GameObject Go;
        public MeshRenderer Mr;
        public Vector3 Vel;
        public float Age;
        public float MaxLife;
        public float StartScale;
        public float EndScale;
        public float MaxAlpha;
        public float Seed;
    }

    class ActiveFxPiece
    {
        public GameObject Go;
        public Vector3 Vel;
        public float ExpireAt;
        public bool Gravity;
    }

    static float ToF(int mm) => mm / 1000f;

    float GetUiScale()
    {
        if (bootstrap != null && bootstrap.IsAutomatedMode)
            return Mathf.Clamp(Screen.height / 940f, 0.95f, 1.20f);
        return Mathf.Clamp(Mathf.Min(Screen.width / 1520f, Screen.height / 880f), 0.90f, 1.35f);
    }

    public bool IsPointerOverGui(Vector2 guiPt)
    {
        if (!IsActive) return false;
        return panelRect.Contains(guiPt) || topBarRect.Contains(guiPt) || guiPt.y > Screen.height - 40f * GetUiScale();
    }

    void Start()
    {
        if (!bootstrap) bootstrap = FindFirstObjectByType<Stage9ARtsBootstrap>();
        if (HasFlag("--destructlab") && !HasFlag("--bench14-destruct"))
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
        useAuroraDusk = true;
        EnsureMaterials();
        ApplyLabLighting();
        LoadScenario(DestructScenarioId.MixedTower10Cyber90Steam, 14001u);
    }

    public void ExitLab()
    {
        if (!IsActive) return;
        IsActive = false;
        DestroyLabObjects();
        if (bootstrap != null && bootstrap.stage8Controller != null)
            bootstrap.stage8Controller.SetState(string.IsNullOrEmpty(savedAtmosphereState) ? "noon" : savedAtmosphereState);
    }

    void OnDestroy()
    {
        DestroyLabObjects();
        if (smokeQuadMesh != null) { Destroy(smokeQuadMesh); smokeQuadMesh = null; }
        if (whiteTex != null) { Destroy(whiteTex); whiteTex = null; }
    }

    void DestroyLabObjects()
    {
        foreach (var kv in structVisuals)
            if (kv.Value.Mesh != null) Destroy(kv.Value.Mesh);
        structVisuals.Clear();
        foreach (var kv in chunkVisuals)
            if (kv.Value.Mesh != null) Destroy(kv.Value.Mesh);
        chunkVisuals.Clear();
        for (int i = 0; i < envMeshes.Count; i++)
            if (envMeshes[i] != null) Destroy(envMeshes[i]);
        envMeshes.Clear();
        warmStreetLights.Clear();
        convoyVisuals.Clear();
        activeSmoke.Clear();
        activeFx.Clear();
        if (rubbleMesh != null) { Destroy(rubbleMesh); rubbleMesh = null; }
        lastRubbleCount = -1;
        if (labRoot != null) { Destroy(labRoot); labRoot = null; }
    }

    void EnsureMaterials()
    {
        if (smokeMpb == null) smokeMpb = new MaterialPropertyBlock();
        if (smokeQuadMesh == null)
        {
            smokeQuadMesh = new Mesh { name = "Stage14_SmokeQuad" };
            smokeQuadMesh.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f), new Vector3(-0.5f,  0.5f, 0f),
                new Vector3( 0.5f,  0.5f, 0f), new Vector3( 0.5f, -0.5f, 0f)
            };
            smokeQuadMesh.uv = new[]
            {
                new Vector2(0f, 0f), new Vector2(0f, 1f),
                new Vector2(1f, 1f), new Vector2(1f, 0f)
            };
            smokeQuadMesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            smokeQuadMesh.RecalculateNormals();
            smokeQuadMesh.RecalculateBounds();
        }

        if (structMat != null) return;
        Shader stSh = Resources.Load<Shader>("Stage14_StructureLowPoly") ?? Shader.Find("Stage14/StructureLowPoly");
        structMat = new Material(stSh) { name = "Mat_Stage14_StructurePBR", enableInstancing = true };
        Texture2D signTex = Resources.Load<Texture2D>("Stage9F_CyberSigns");
        if (signTex != null)
        {
            signTex.anisoLevel = 8;
            signTex.filterMode = FilterMode.Trilinear;
            signTex.wrapMode = TextureWrapMode.Clamp;
            structMat.SetTexture("_SignAtlas", signTex);
        }

        Shader litSh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        Material MakeLit(Color c, float smooth = 0.25f, float metal = 0.05f, Color? em = null)
        {
            var m = new Material(litSh);
            m.color = c;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metal);
            if (em.HasValue)
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", em.Value);
            }
            return m;
        }

        terrainMat = MakeLit(new Color(0.24f, 0.16f, 0.12f), 0.10f, 0f);
        riverMat = MakeLit(new Color(0.05f, 0.18f, 0.26f), 0.78f, 0.08f);
        roadMat = MakeLit(new Color(0.14f, 0.15f, 0.17f), 0.22f, 0.05f);
        convoyBlueMat = MakeLit(new Color(0.22f, 0.50f, 0.80f), 0.42f, 0.25f);
        convoyGoldMat = MakeLit(new Color(0.82f, 0.56f, 0.22f), 0.35f, 0.20f);
        windmillBladeMat = MakeLit(new Color(0.68f, 0.48f, 0.24f), 0.45f, 0.65f);
        fxSparkMat = MakeLit(new Color(0.22f, 0.92f, 1.00f), 0.4f, 0f, new Color(0.65f, 2.5f, 2.9f));
        fxTracerMat = MakeLit(new Color(1.0f, 0.68f, 0.20f), 0.3f, 0f, new Color(2.4f, 1.2f, 0.2f));

        Shader smokeSh = Resources.Load<Shader>("Stage14_SoftSmoke") ?? Shader.Find("Stage14/SoftSmoke");
        Material MakeSmoke(Color baseC, Color warmRim)
        {
            var m = new Material(smokeSh != null ? smokeSh : litSh);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", baseC);
            if (m.HasProperty("_WarmRim")) m.SetColor("_WarmRim", warmRim);
            return m;
        }
        fxChimneySmokeMat = MakeSmoke(new Color(0.76f, 0.68f, 0.62f, 1f), new Color(1.00f, 0.76f, 0.52f, 1f));
        fxSteamMat        = MakeSmoke(new Color(0.92f, 0.95f, 0.98f, 1f), new Color(0.75f, 0.86f, 1.00f, 1f));
        fxBlastSmokeMat   = MakeSmoke(new Color(0.38f, 0.32f, 0.28f, 1f), new Color(0.92f, 0.52f, 0.22f, 1f));
    }

    void ApplyLabLighting()
    {
        if (bootstrap != null && bootstrap.stage8Controller != null)
            bootstrap.stage8Controller.SetState(useAuroraDusk ? "aurora" : "noon");

        if (terrainMat != null)
        {
            Color tc = useAuroraDusk ? new Color(0.26f, 0.17f, 0.13f) : new Color(0.46f, 0.35f, 0.25f);
            terrainMat.color = tc;
            if (terrainMat.HasProperty("_BaseColor")) terrainMat.SetColor("_BaseColor", tc);
        }
        if (roadMat != null)
        {
            Color rc = useAuroraDusk ? new Color(0.14f, 0.15f, 0.17f) : new Color(0.22f, 0.23f, 0.26f);
            roadMat.color = rc;
            if (roadMat.HasProperty("_BaseColor")) roadMat.SetColor("_BaseColor", rc);
        }
        if (riverMat != null)
        {
            Color wc = useAuroraDusk ? new Color(0.05f, 0.18f, 0.26f) : new Color(0.08f, 0.30f, 0.40f);
            riverMat.color = wc;
            if (riverMat.HasProperty("_BaseColor")) riverMat.SetColor("_BaseColor", wc);
        }

        for (int i = 0; i < warmStreetLights.Count; i++)
        {
            if (warmStreetLights[i] != null)
                warmStreetLights[i].enabled = useAuroraDusk;
        }
    }

    public void LoadScenario(DestructScenarioId id, uint seed)
    {
        CurrentScenario = id;
        currentSeed = seed;
        isPaused = false;
        simAccum = 0f;
        smokeEmitTimer = 0f;
        accumStepMs = 0;
        stepSamples = 0;

        World = new DestructibleWorld(id, seed, sandboxCyberMixPct * 10, sandboxArch);
        RebuildStageScene();
        ApplyLabLighting();
        SetDefaultCameraForScenario(id);
        SyncAllVisuals();
        UpdateCamera();
        PrewarmAmbientSmoke(18);
    }

    void SetDefaultCameraForScenario(DestructScenarioId id)
    {
        switch (id)
        {
            case DestructScenarioId.CyberpunkBridge:
                focusLocal = new Vector3(0f, 5.2f, 0f);
                orbitYaw = 32f; orbitPitch = 20f; orbitDist = 38f;
                break;
            case DestructScenarioId.SteampunkSkyscraper:
                focusLocal = new Vector3(-2f, 13.5f, -0.5f);
                orbitYaw = 34f; orbitPitch = 17f; orbitDist = 37f;
                break;
            case DestructScenarioId.MixedTower10Cyber90Steam:
                focusLocal = new Vector3(1.0f, 13.5f, -1.5f);
                orbitYaw = 24f; orbitPitch = 16f; orbitDist = 46f;
                break;
            case DestructScenarioId.Mixed50BridgeAndTower:
                focusLocal = new Vector3(6f, 9.5f, -4f);
                orbitYaw = 28f; orbitPitch = 21f; orbitDist = 48f;
                break;
            default:
                bool isBr = sandboxArch == StructureArchetype.Bridge;
                focusLocal = isBr ? new Vector3(0f, 5.2f, 0f) : new Vector3(-1f, 13.5f, 0f);
                orbitYaw = 32f; orbitPitch = 18f; orbitDist = isBr ? 38f : 38f;
                break;
        }
    }

    void RebuildStageScene()
    {
        DestroyLabObjects();
        labRoot = new GameObject("Stage14_DestructLabRoot");
        labRoot.transform.position = new Vector3(WorldOffsetX, WorldOffsetY, WorldOffsetZ);

        // 1. Sculpted Low-Poly Desert Canyon / Urban Grounds (flat on convoy corridors, dunes elsewhere!)
        if (World.HasBridgeRiver)
        {
            float rMin = ToF(World.RiverMinXMm);
            float rMax = ToF(World.RiverMaxXMm);
            float rY = ToF(World.RiverFloorYMm);
            float deckTopY = rY + 8.67f;

            CreateSculptedTerrainMesh("WestBank", -110f, rMin, -110f, 110f, deckTopY - 0.18f, isWestBank: true);
            CreateSculptedTerrainMesh("EastBank", rMax, 115f, -110f, 110f, deckTopY - 0.18f, isWestBank: false);
            MakeEnvBox("WestRoad", new Vector3(rMin - 36f, deckTopY - 0.15f, 0f), new Vector3(72f, 0.30f, 7.6f), roadMat);
            MakeEnvBox("EastRoad", new Vector3(rMax + 36f, deckTopY - 0.15f, 0f), new Vector3(72f, 0.30f, 7.6f), roadMat);
            MakeEnvBox("WestCanyonWall", new Vector3(rMin - 1.0f, rY + 4.1f, 0f), new Vector3(2.4f, 8.6f, 220f), terrainMat);
            MakeEnvBox("EastCanyonWall", new Vector3(rMax + 1.0f, rY + 4.1f, 0f), new Vector3(2.4f, 8.6f, 220f), terrainMat);
            MakeEnvBox("RiverBed", new Vector3((rMin + rMax) * 0.5f, rY - 0.5f, 0f), new Vector3(rMax - rMin + 4f, 1.0f, 220f), terrainMat);
            MakeEnvBox("RiverWater", new Vector3((rMin + rMax) * 0.5f, rY + 1.2f, 0f), new Vector3(rMax - rMin + 2f, 0.3f, 220f), riverMat, withCollider: false);
            if (CurrentScenario == DestructScenarioId.Mixed50BridgeAndTower)
                MakeEnvBox("PlazaTowerPad", new Vector3(28f, 0f, -16f), new Vector3(28f, 0.6f, 28f), roadMat, withCollider: false);
        }
        else
        {
            CreateSculptedTerrainMesh("DesertPlaza", -78f, 78f, -64f, 76f, 0f, isWestBank: false);
            MakeEnvBox("MainAvenueS", new Vector3(0f, 0.04f, -8.5f), new Vector3(110f, 0.10f, 5.6f), roadMat, withCollider: false);
            MakeEnvBox("DetourAvenueOuterS", new Vector3(0f, 0.04f, -15.5f), new Vector3(110f, 0.10f, 4.8f), roadMat, withCollider: false);
            MakeEnvBox("MainAvenueN", new Vector3(0f, 0.04f, 13.0f), new Vector3(110f, 0.10f, 5.4f), roadMat, withCollider: false);
            MakeEnvBox("PlazaFoundation", new Vector3(0f, 0.05f, 0f), new Vector3(48f, 0.12f, 16.5f), roadMat, withCollider: false);
        }

        // 2. Primary Destructible Structures
        for (int i = 0; i < World.Structures.Count; i++)
        {
            var st = World.Structures[i];
            var go = new GameObject($"DestructStruct_{st.Id}_{st.Archetype}");
            go.transform.SetParent(labRoot.transform, false);
            var mf = go.AddComponent<MeshFilter>();
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = structMat;
            var mc = go.AddComponent<MeshCollider>();
            var mesh = new Mesh { name = $"StructMesh_{st.Id}", indexFormat = IndexFormat.UInt32 };
            mf.sharedMesh = mesh;
            structVisuals[st.Id] = new StructVisual { StructId = st.Id, Go = go, Mf = mf, Mc = mc, Mesh = mesh };
        }

        // 3. Rubble Container
        rubbleGroupGo = new GameObject("Stage14_RubblePiles");
        rubbleGroupGo.transform.SetParent(labRoot.transform, false);
        var rMf = rubbleGroupGo.AddComponent<MeshFilter>();
        rubbleGroupGo.AddComponent<MeshRenderer>().sharedMaterial = structMat;
        rubbleMesh = new Mesh { name = "Stage14_RubbleMesh", indexFormat = IndexFormat.UInt32 };
        rMf.sharedMesh = rubbleMesh;

        // 4. Distant Monument-Valley City Horizon + Utility Poles + Warm Street Lamps (Non-colliding background atmosphere!)
        BuildCityHorizonAndUtilityPoles();
    }

    void CreateSculptedTerrainMesh(string nm, float xMin, float xMax, float zMin, float zMax, float baseY, bool isWestBank)
    {
        const int nx = 28;
        const int nz = 24;
        var verts = new List<Vector3>(nx * nz * 6);
        float dx = (xMax - xMin) / nx;
        float dz = (zMax - zMin) / nz;

        float SampleH(float x, float z)
        {
            // Keep road strips & building footprints dead flat; undulate outer desert dunes cleanly
            if (!World.HasBridgeRiver && Mathf.Abs(z) < 20f && Mathf.Abs(x) < 48f)
                return baseY;
            if (World.HasBridgeRiver && Mathf.Abs(z) < 8f)
                return baseY;
            if (CurrentScenario == DestructScenarioId.Mixed50BridgeAndTower && Vector2.Distance(new Vector2(x, z), new Vector2(28f, -16f)) < 16f)
                return 0f;

            float n = Mathf.Sin(x * 0.085f + 0.7f) * Mathf.Cos(z * 0.095f - 0.3f) * 1.45f
                    + Mathf.Sin((x + z) * 0.045f) * 1.15f;
            float ridge = Mathf.Abs(Mathf.Sin(x * 0.04f - z * 0.03f)) * 1.35f;
            float distFade = World.HasBridgeRiver ? Mathf.Clamp01((Mathf.Abs(z) - 8f) / 14f) : Mathf.Clamp01((Mathf.Max(Mathf.Abs(x) - 36f, Mathf.Abs(z) - 18f)) / 14f);
            float h = baseY + (n + ridge) * distFade;
            if (World.HasBridgeRiver && !isWestBank && CurrentScenario == DestructScenarioId.Mixed50BridgeAndTower && x > 20f)
                h = Mathf.Lerp(baseY, 0f, Mathf.Clamp01((x - 16f) / 14f));
            return h;
        }

        for (int iz = 0; iz < nz; iz++)
        {
            for (int ix = 0; ix < nx; ix++)
            {
                float x0 = xMin + ix * dx, x1 = x0 + dx;
                float z0 = zMin + iz * dz, z1 = z0 + dz;
                Vector3 p00 = new Vector3(x0, SampleH(x0, z0), z0);
                Vector3 p10 = new Vector3(x1, SampleH(x1, z0), z0);
                Vector3 p01 = new Vector3(x0, SampleH(x0, z1), z1);
                Vector3 p11 = new Vector3(x1, SampleH(x1, z1), z1);

                // Flat-shaded low-poly facets!
                verts.Add(p00); verts.Add(p01); verts.Add(p11);
                verts.Add(p00); verts.Add(p11); verts.Add(p10);
            }
        }

        var tris = new int[verts.Count];
        for (int i = 0; i < tris.Length; i++) tris[i] = i;

        var m = new Mesh { name = $"Terrain_{nm}" };
        m.SetVertices(verts);
        m.SetTriangles(tris, 0);
        m.RecalculateNormals();
        m.RecalculateBounds();
        envMeshes.Add(m);

        var go = new GameObject(nm);
        go.transform.SetParent(labRoot.transform, false);
        go.AddComponent<MeshFilter>().sharedMesh = m;
        go.AddComponent<MeshRenderer>().sharedMaterial = terrainMat;
        go.AddComponent<MeshCollider>().sharedMesh = m;
    }

    void BuildCityHorizonAndUtilityPoles()
    {
        // Spawn 3 non-colliding background silhouette towers on North horizon matching active scenario's style!
        int avgMix = World.Structures.Count > 0 ? World.Structures[0].CyberMixPermille : 500;
        var bgDefs = World.HasBridgeRiver
            ? new[]
            {
                new Vector4(-42f, 36f, 0f, avgMix),
                new Vector4( 38f, 34f, 0f, avgMix),
                new Vector4(-36f, -38f, 0f, avgMix)
            }
            : new[]
            {
                new Vector4(-34f, 34f, 0f, avgMix),
                new Vector4( -2f, 44f, 0f, avgMix == 100 ? 500 : avgMix),
                new Vector4( 32f, 34f, 0f, World.Structures.Count > 1 ? World.Structures[1].CyberMixPermille : avgMix)
            };

        var dummyWorld = new DestructibleWorld(DestructScenarioId.FreeBlendSandbox, currentSeed + 700u, avgMix, StructureArchetype.Skyscraper);
        float baseH = World.HasBridgeRiver ? (ToF(World.RiverFloorYMm) + 8.4f) : 0f;

        for (int i = 0; i < bgDefs.Length; i++)
        {
            dummyWorld.Structures.Clear();
            var bgSt = dummyWorld.AddSkyscraper(200 + i, 0, 0, Mathf.RoundToInt(bgDefs[i].w), currentSeed + 900u + (uint)i * 31u);
            var bgSmoke = new List<Stage14ArchitectureMeshBuilder.SmokeEmitterPoint>();
            Mesh bgMesh = archBuilder.BuildStructureMesh(bgSt, bgSmoke, null);
            envMeshes.Add(bgMesh);

            var go = new GameObject($"BgSkyline_{i}");
            go.transform.SetParent(labRoot.transform, false);
            go.transform.localPosition = new Vector3(bgDefs[i].x, baseH, bgDefs[i].y);
            go.transform.localRotation = Quaternion.Euler(0f, (i - 1) * 16f, 0f);
            go.transform.localScale = Vector3.one * (0.85f + i * 0.08f);
            go.AddComponent<MeshFilter>().sharedMesh = bgMesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = structMat;
            mr.shadowCastingMode = ShadowCastingMode.On;
        }

        // Utility Poles + Warm Streetlamps (positioned strictly outside convoy lanes z=-8 & z=-15!)
        Vector3[] polePos = World.HasBridgeRiver
            ? new[]
            {
                new Vector3(-30f, baseH, -5.2f),
                new Vector3( 30f, baseH, -5.2f)
            }
            : (World.Structures.Count >= 2
                ? new[]
                {
                    new Vector3( 1.2f, 0f, -5.6f), // Between Hero Tower #0 and Wingman #1
                    new Vector3(-24.5f, 0f, -5.6f),
                    new Vector3( 26.0f, 0f, -5.6f)
                }
                : new[]
                {
                    new Vector3(-13.5f, 0f, -5.4f),
                    new Vector3( 13.5f, 0f, -5.4f)
                });

        for (int p = 0; p < polePos.Length; p++)
        {
            Vector3 pp = polePos[p];
            MakeEnvBox($"PoleMast_{p}", pp + Vector3.up * 4.2f, new Vector3(0.24f, 8.4f, 0.24f), roadMat, withCollider: false);
            MakeEnvBox($"PoleCross_{p}", pp + Vector3.up * 7.8f, new Vector3(1.9f, 0.16f, 0.16f), roadMat, withCollider: false);

            var lampGo = new GameObject($"StreetLamp_{p}");
            lampGo.transform.SetParent(labRoot.transform, false);
            lampGo.transform.localPosition = pp + new Vector3(0f, 6.8f, -0.45f);
            var lt = lampGo.AddComponent<Light>();
            lt.type = LightType.Point;
            lt.color = new Color(1.0f, 0.62f, 0.28f);
            lt.intensity = 22f;
            lt.range = 24f;
            lt.shadows = LightShadows.None;
            lt.enabled = useAuroraDusk;
            warmStreetLights.Add(lt);
        }
    }

    GameObject MakeEnvBox(string nm, Vector3 lp, Vector3 ls, Material mat, bool withCollider = true)
    {
        var g = GameObject.CreatePrimitive(PrimitiveType.Cube);
        g.name = nm;
        if (!withCollider) Destroy(g.GetComponent<Collider>());
        g.transform.SetParent(labRoot.transform, false);
        g.transform.localPosition = lp;
        g.transform.localScale = ls;
        g.GetComponent<MeshRenderer>().sharedMaterial = mat;
        return g;
    }

    void SyncAllVisuals()
    {
        if (World == null) return;

        // 1. Rebuild only dirty structures with full Stage 9F-grade architecture
        for (int i = 0; i < World.Structures.Count; i++)
        {
            var st = World.Structures[i];
            if (!structVisuals.TryGetValue(st.Id, out var sv)) continue;
            if (sv.BuiltRevision == st.Revision) continue;

            Mesh newMesh = archBuilder.BuildStructureMesh(st, sv.SmokePoints, sv.WindmillAnchors);
            if (sv.Mesh != null) Destroy(sv.Mesh);
            sv.Mesh = newMesh;
            sv.Mf.sharedMesh = newMesh;

            // Rebuild spinning brass windmill rotor hubs attached to intact lattice towers
            for (int w = 0; w < sv.WindmillHubs.Count; w++)
                if (sv.WindmillHubs[w] != null) Destroy(sv.WindmillHubs[w].gameObject);
            sv.WindmillHubs.Clear();
            for (int w = 0; w < sv.WindmillAnchors.Count; w++)
            {
                var wa = sv.WindmillAnchors[w];
                var hubGo = new GameObject($"WindmillRotor_{st.Id}_{w}");
                hubGo.transform.SetParent(sv.Go.transform, false);
                hubGo.transform.localPosition = wa.LocalPos;
                hubGo.transform.localRotation = Quaternion.Euler(0f, wa.YawDeg, 0f);
                var hubCap = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                Destroy(hubCap.GetComponent<Collider>());
                hubCap.transform.SetParent(hubGo.transform, false);
                hubCap.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                hubCap.transform.localScale = new Vector3(0.55f, 0.24f, 0.55f);
                hubCap.GetComponent<MeshRenderer>().sharedMaterial = windmillBladeMat;
                for (int b = 0; b < 4; b++)
                {
                    var bladePivot = new GameObject($"Blade_{b}");
                    bladePivot.transform.SetParent(hubGo.transform, false);
                    bladePivot.transform.localRotation = Quaternion.Euler(0f, 0f, b * 90f);
                    var quad = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    Destroy(quad.GetComponent<Collider>());
                    quad.transform.SetParent(bladePivot.transform, false);
                    quad.transform.localPosition = new Vector3(0f, wa.BladeRadius * 0.54f, 0f);
                    quad.transform.localRotation = Quaternion.Euler(0f, 18f, 0f);
                    quad.transform.localScale = new Vector3(0.46f, wa.BladeRadius * 0.92f, 0.06f);
                    quad.GetComponent<MeshRenderer>().sharedMaterial = windmillBladeMat;
                }
                sv.WindmillHubs.Add(hubGo.transform);
            }

            if (newMesh.vertexCount > 0)
            {
                sv.Mc.sharedMesh = null;
                sv.Mc.sharedMesh = newMesh;
                sv.Mc.enabled = true;
            }
            else
            {
                sv.Mc.enabled = false;
            }
            sv.BuiltRevision = st.Revision;
        }

        // 2. Sync active Falling Chunks
        var seenChunks = new HashSet<int>();
        for (int i = 0; i < World.FallingChunks.Count; i++)
        {
            var ch = World.FallingChunks[i];
            seenChunks.Add(ch.ChunkId);
            if (!chunkVisuals.TryGetValue(ch.ChunkId, out var cv))
            {
                var cMesh = archBuilder.BuildFallingChunkMesh(ch);
                var cGo = new GameObject($"FallingChunk_{ch.ChunkId}");
                cGo.transform.SetParent(labRoot.transform, false);
                cGo.AddComponent<MeshFilter>().sharedMesh = cMesh;
                cGo.AddComponent<MeshRenderer>().sharedMaterial = structMat;
                cv = new ChunkVisual { ChunkId = ch.ChunkId, Go = cGo, Mesh = cMesh };
                chunkVisuals[ch.ChunkId] = cv;
            }
            cv.Go.transform.localPosition = new Vector3(ToF(ch.PosXMm), ToF(ch.PosYMm), ToF(ch.PosZMm));
            Vector3 ax = new Vector3(ch.TiltAxisXPermille / 1000f, 0f, ch.TiltAxisZPermille / 1000f);
            if (ax.sqrMagnitude < 0.01f) ax = Vector3.forward;
            cv.Go.transform.localRotation = Quaternion.AngleAxis(ch.TiltDegTenths / 10f, ax.normalized);
        }
        var staleChunks = new List<int>();
        foreach (var kv in chunkVisuals)
            if (!seenChunks.Contains(kv.Key)) staleChunks.Add(kv.Key);
        foreach (var id in staleChunks)
        {
            if (chunkVisuals[id].Mesh != null) Destroy(chunkVisuals[id].Mesh);
            if (chunkVisuals[id].Go != null) Destroy(chunkVisuals[id].Go);
            chunkVisuals.Remove(id);
        }

        // 3. Sync Rubble Mounds (multi-piece masonry + steel girders + sheared gears/neon scrap)
        if (World.RubbleMounds.Count != lastRubbleCount && rubbleMesh != null)
        {
            lastRubbleCount = World.RubbleMounds.Count;
            var newRubble = archBuilder.BuildRubbleMesh(World.RubbleMounds);
            Destroy(rubbleMesh);
            rubbleMesh = newRubble;
            rubbleGroupGo.GetComponent<MeshFilter>().sharedMesh = rubbleMesh;
        }

        // 4. Sync Convoys (detailed low-poly chassis + cab + 4 wheels + glowing headlight strip!)
        while (convoyVisuals.Count < World.Convoys.Count)
        {
            var uGo = new GameObject($"Convoy_{convoyVisuals.Count}");
            uGo.transform.SetParent(labRoot.transform, false);
            Material bodyMat = convoyVisuals.Count == 0 ? convoyBlueMat : convoyGoldMat;

            void AddPart(Vector3 lp, Vector3 ls, Material m)
            {
                var p = GameObject.CreatePrimitive(PrimitiveType.Cube);
                Destroy(p.GetComponent<Collider>());
                p.transform.SetParent(uGo.transform, false);
                p.transform.localPosition = lp;
                p.transform.localScale = ls;
                p.GetComponent<MeshRenderer>().sharedMaterial = m;
            }
            AddPart(new Vector3(-0.35f, 0.72f, 0f), new Vector3(2.85f, 0.95f, 1.75f), bodyMat);
            AddPart(new Vector3(1.15f, 0.92f, 0f), new Vector3(1.15f, 1.15f, 1.60f), bodyMat);
            AddPart(new Vector3(1.74f, 0.65f, 0f), new Vector3(0.08f, 0.22f, 1.32f), fxTracerMat); // warm headlights
            for (int wx = -1; wx <= 1; wx += 2)
                for (int wz = -1; wz <= 1; wz += 2)
                    AddPart(new Vector3(wx * 1.1f, 0.30f, wz * 0.85f), new Vector3(0.68f, 0.60f, 0.24f), roadMat);

            convoyVisuals.Add(uGo);
        }
        for (int i = 0; i < World.Convoys.Count; i++)
        {
            var u = World.Convoys[i];
            var tr = convoyVisuals[i].transform;
            tr.localPosition = new Vector3(ToF(u.PosXMm), ToF(u.PosYMm), ToF(u.PosZMm));
            float yaw = Mathf.Atan2(-u.DirZMm / 1000f, u.DirXMm / 1000f) * Mathf.Rad2Deg;
            tr.localRotation = Quaternion.Euler(0f, yaw, 0f);
        }
    }

    void PrewarmAmbientSmoke(int steps)
    {
        for (int s = 0; s < steps; s++)
        {
            EmitAmbientSmoke();
            UpdateParticles(0.14f);
        }
    }

    void EmitAmbientSmoke()
    {
        if (labRoot == null) return;
        Vector3 rootPos = labRoot.transform.position;
        foreach (var kv in structVisuals)
        {
            var sv = kv.Value;
            for (int i = 0; i < sv.SmokePoints.Count; i++)
            {
                var sp = sv.SmokePoints[i];
                Vector3 wp = rootPos + sp.LocalPos;
                if (sp.IsSteamLeak)
                {
                    SpawnSoftSmokePuff(wp + UnityEngine.Random.insideUnitSphere * 0.2f,
                        new Vector3(UnityEngine.Random.Range(-0.4f, 0.4f), UnityEngine.Random.Range(2.4f, 3.8f), UnityEngine.Random.Range(-0.8f, -0.1f)),
                        0.9f * sp.Scale, 2.2f * sp.Scale, 1.35f, 0.48f, fxSteamMat);
                }
                else
                {
                    SpawnSoftSmokePuff(wp + new Vector3(UnityEngine.Random.Range(-0.15f, 0.15f), 0f, UnityEngine.Random.Range(-0.15f, 0.15f)),
                        new Vector3(UnityEngine.Random.Range(-0.35f, -0.05f), UnityEngine.Random.Range(1.65f, 2.45f), UnityEngine.Random.Range(-0.20f, 0.20f)),
                        1.1f * sp.Scale, 4.4f * sp.Scale, 2.8f, 0.42f, fxChimneySmokeMat);
                }
            }
        }
    }

    void SpawnEventParticles()
    {
        World.DrainEvents(evScratch);
        for (int i = 0; i < evScratch.Count; i++)
        {
            var e = evScratch[i];
            Vector3 p = new Vector3(WorldOffsetX + ToF(e.PosXMm), WorldOffsetY + ToF(e.PosYMm), WorldOffsetZ + ToF(e.PosZMm));
            if (e.Type == DestructEventType.SteamPipeBurst)
            {
                for (int k = 0; k < 6; k++)
                {
                    SpawnSoftSmokePuff(p + UnityEngine.Random.insideUnitSphere * 0.45f,
                        new Vector3(UnityEngine.Random.Range(-0.6f, 0.6f), UnityEngine.Random.Range(3.2f, 5.8f), UnityEngine.Random.Range(-0.6f, 0.6f)),
                        1.1f, 3.6f, 1.45f, 0.54f, fxSteamMat);
                }
            }
            else if (e.Type == DestructEventType.NeonShortCircuit)
            {
                for (int k = 0; k < 8; k++)
                {
                    SpawnFxPiece(p + UnityEngine.Random.insideUnitSphere * 0.3f,
                        new Vector3(UnityEngine.Random.Range(-5.5f, 5.5f), UnityEngine.Random.Range(1.8f, 6.0f), UnityEngine.Random.Range(-5.5f, 5.5f)),
                        0.15f, 0.55f, fxSparkMat, true);
                }
                SpawnSoftSmokePuff(p, new Vector3(0f, 2.4f, 0f), 1.4f, 3.8f, 1.3f, 0.44f, fxBlastSmokeMat);
            }
            else if (e.Type == DestructEventType.ArtilleryImpact || e.Type == DestructEventType.ChunkGroundImpact)
            {
                int cnt = e.Type == DestructEventType.ChunkGroundImpact ? 5 : 4;
                for (int k = 0; k < cnt; k++)
                {
                    SpawnSoftSmokePuff(p + UnityEngine.Random.insideUnitSphere * 0.65f,
                        new Vector3(UnityEngine.Random.Range(-1.4f, 1.4f), UnityEngine.Random.Range(1.6f, 3.4f), UnityEngine.Random.Range(-1.4f, 1.4f)),
                        1.4f, 4.2f, 1.55f, 0.48f, fxBlastSmokeMat);
                }
            }
        }
    }

    void SpawnSoftSmokePuff(Vector3 worldPos, Vector3 vel, float startScale, float endScale, float life, float maxAlpha, Material mat)
    {
        if (activeSmoke.Count >= 165 || labRoot == null) return;
        var g = new GameObject("SoftSmokePuff");
        g.transform.SetParent(labRoot.transform, false);
        g.transform.position = worldPos;
        g.transform.localScale = Vector3.one * startScale;
        g.AddComponent<MeshFilter>().sharedMesh = smokeQuadMesh;
        var mr = g.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        activeSmoke.Add(new ActiveSmokePuff
        {
            Go = g, Mr = mr, Vel = vel, Age = 0f, MaxLife = life,
            StartScale = startScale, EndScale = endScale, MaxAlpha = maxAlpha,
            Seed = UnityEngine.Random.Range(0f, 100f)
        });
    }

    void SpawnFxPiece(Vector3 worldPos, Vector3 vel, float scale, float life, Material mat, bool grav)
    {
        if (activeFx.Count >= 80 || labRoot == null) return;
        var g = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(g.GetComponent<Collider>());
        g.transform.SetParent(labRoot.transform, false);
        g.transform.position = worldPos;
        g.transform.localScale = Vector3.one * scale;
        g.transform.rotation = UnityEngine.Random.rotation;
        g.GetComponent<MeshRenderer>().sharedMaterial = mat;
        activeFx.Add(new ActiveFxPiece { Go = g, Vel = vel, ExpireAt = Time.time + life, Gravity = grav });
    }

    void SpawnShotTracer(Vector3 hitWorld)
    {
        if (labRoot == null) return;
        Vector3 startW = hitWorld + new Vector3(-28f, 24f, -32f);
        var tr = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(tr.GetComponent<Collider>());
        tr.transform.SetParent(labRoot.transform, false);
        tr.transform.position = (startW + hitWorld) * 0.5f;
        tr.transform.rotation = Quaternion.LookRotation((hitWorld - startW).normalized);
        tr.transform.localScale = new Vector3(0.24f, 0.24f, Vector3.Distance(startW, hitWorld));
        tr.GetComponent<MeshRenderer>().sharedMaterial = fxTracerMat;
        activeFx.Add(new ActiveFxPiece { Go = tr, Vel = Vector3.zero, ExpireAt = Time.time + 0.14f, Gravity = false });
    }

    void UpdateParticles(float dt)
    {
        Transform camTr = bootstrap?.cameraController?.cam != null ? bootstrap.cameraController.cam.transform : null;
        Quaternion billboardRot = camTr != null ? camTr.rotation : Quaternion.identity;

        for (int i = activeSmoke.Count - 1; i >= 0; i--)
        {
            var s = activeSmoke[i];
            s.Age += dt;
            if (s.Age >= s.MaxLife || s.Go == null)
            {
                if (s.Go != null) Destroy(s.Go);
                activeSmoke.RemoveAt(i);
                continue;
            }
            float t = Mathf.Clamp01(s.Age / s.MaxLife);
            s.Go.transform.position += s.Vel * dt;
            s.Go.transform.rotation = billboardRot;
            float sc = Mathf.Lerp(s.StartScale, s.EndScale, Mathf.Sqrt(t));
            s.Go.transform.localScale = Vector3.one * sc;

            // Smooth fade-in then feather-out alpha!
            float fadeIn = Mathf.Clamp01(t / 0.14f);
            float fadeOut = 1f - Mathf.SmoothStep(0.30f, 1.0f, t);
            float a = s.MaxAlpha * fadeIn * fadeOut;
            smokeMpb.SetFloat("_Alpha", a);
            smokeMpb.SetFloat("_Seed", s.Seed);
            s.Mr.SetPropertyBlock(smokeMpb);
        }

        for (int i = activeFx.Count - 1; i >= 0; i--)
        {
            var p = activeFx[i];
            if (Time.time >= p.ExpireAt || p.Go == null)
            {
                if (p.Go != null) Destroy(p.Go);
                activeFx.RemoveAt(i);
                continue;
            }
            if (p.Gravity) p.Vel.y -= 14f * dt;
            p.Go.transform.position += p.Vel * dt;
        }
    }

    void RotateWindmills(float dt)
    {
        foreach (var kv in structVisuals)
        {
            var hubs = kv.Value.WindmillHubs;
            for (int i = 0; i < hubs.Count; i++)
            {
                if (hubs[i] != null)
                    hubs[i].Rotate(0f, 0f, 92f * dt, Space.Self);
            }
        }
    }

    void Update()
    {
        if (!IsActive || World == null) return;

        if (!bootstrap.IsAutomatedMode)
        {
            var kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.f12Key.wasPressedThisFrame) { ExitLab(); return; }
                if (kb.digit1Key.wasPressedThisFrame) LoadScenario(DestructScenarioId.CyberpunkBridge, currentSeed);
                if (kb.digit2Key.wasPressedThisFrame) LoadScenario(DestructScenarioId.SteampunkSkyscraper, currentSeed);
                if (kb.digit3Key.wasPressedThisFrame) LoadScenario(DestructScenarioId.MixedTower10Cyber90Steam, currentSeed);
                if (kb.digit4Key.wasPressedThisFrame) LoadScenario(DestructScenarioId.Mixed50BridgeAndTower, currentSeed);
                if (kb.digit5Key.wasPressedThisFrame) LoadScenario(DestructScenarioId.FreeBlendSandbox, currentSeed);
                if (kb.qKey.wasPressedThisFrame) weaponMode = 0;
                if (kb.wKey.wasPressedThisFrame) weaponMode = 1;
                if (kb.eKey.wasPressedThisFrame) weaponMode = 2;
                if (kb.lKey.wasPressedThisFrame) { useAuroraDusk = !useAuroraDusk; ApplyLabLighting(); }
                if (kb.pKey.wasPressedThisFrame) isPaused = !isPaused;
                if (kb.rKey.wasPressedThisFrame) LoadScenario(CurrentScenario, currentSeed);
            }

            HandleMouseTargetingAndOrbit();
        }

        if (!isPaused)
        {
            simAccum += Time.deltaTime;
            int safety = 0;
            while (simAccum >= FixedSimDt && safety++ < 4)
            {
                simAccum -= FixedSimDt;
                simSw.Restart();
                World.Step();
                simSw.Stop();
                lastStepMs = simSw.Elapsed.TotalMilliseconds;
                accumStepMs += lastStepMs;
                stepSamples++;
            }
        }

        smokeEmitTimer += Time.deltaTime;
        if (smokeEmitTimer >= 0.28f)
        {
            smokeEmitTimer = 0f;
            EmitAmbientSmoke();
        }

        RotateWindmills(Time.deltaTime);
        UpdateParticles(Time.deltaTime);
        SpawnEventParticles();
        SyncAllVisuals();
        UpdateCamera();
    }

    void HandleMouseTargetingAndOrbit()
    {
        var mouse = Mouse.current;
        if (mouse == null || bootstrap?.cameraController?.cam == null) return;
        Vector2 sp = mouse.position.ReadValue();
        Vector2 guiPt = new Vector2(sp.x, Screen.height - sp.y);
        bool overGui = IsPointerOverGui(guiPt);

        if (mouse.leftButton.wasPressedThisFrame && !overGui)
        {
            Ray ray = bootstrap.cameraController.cam.ScreenPointToRay(sp);
            if (Physics.Raycast(ray, out RaycastHit hit, 400f))
            {
                Vector3 localHit = hit.point - new Vector3(WorldOffsetX, WorldOffsetY, WorldOffsetZ);
                int hx = Mathf.RoundToInt(localHit.x * 1000f);
                int hy = Mathf.RoundToInt(localHit.y * 1000f);
                int hz = Mathf.RoundToInt(localHit.z * 1000f);
                int radMm = weaponMode == 0 ? 2800 : (weaponMode == 1 ? 2600 : 6200);
                int kinDmg = weaponMode == 0 ? 230 : (weaponMode == 1 ? 560 : 720);
                int thDmg = weaponMode == 2 ? 120 : 50;

                SpawnShotTracer(hit.point);
                World.FireArtillery(hx, hy, hz, radMm, kinDmg, thDmg);
            }
        }

        if (mouse.rightButton.wasPressedThisFrame && !overGui) { rmbDraggingCam = true; rmbLastPos = sp; }
        if (mouse.rightButton.wasReleasedThisFrame) rmbDraggingCam = false;
        if (rmbDraggingCam && mouse.rightButton.isPressed)
        {
            Vector2 d = sp - rmbLastPos;
            rmbLastPos = sp;
            orbitYaw += d.x * 0.35f;
            orbitPitch = Mathf.Clamp(orbitPitch - d.y * 0.25f, 6f, 70f);
        }
        float scroll = mouse.scroll.ReadValue().y;
        if (Mathf.Abs(scroll) > 0.01f && !overGui)
            orbitDist = Mathf.Clamp(orbitDist - scroll * 0.03f, 16f, 88f);
    }

    void UpdateCamera()
    {
        if (bootstrap?.cameraController == null) return;
        Vector3 focus = new Vector3(WorldOffsetX, WorldOffsetY, WorldOffsetZ) + focusLocal;
        Quaternion q = Quaternion.Euler(orbitPitch, orbitYaw, 0f);
        Vector3 camPos = focus - (q * Vector3.forward) * orbitDist;
        Quaternion rot = Quaternion.LookRotation((focus - camPos).normalized, Vector3.up);
        bootstrap.cameraController.ApplySavedPose(camPos, rot, 50f);
    }

    void EnsureGuiStyles()
    {
        if (whiteTex == null)
        {
            whiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            whiteTex.SetPixel(0, 0, Color.white);
            whiteTex.Apply();
        }
        float s = GetUiScale();
        if (titleStyle == null)
        {
            titleStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, richText = true };
            bodyStyle = new GUIStyle(GUI.skin.label) { richText = true, wordWrap = true };
            smallStyle = new GUIStyle(GUI.skin.label) { richText = true, wordWrap = true };
            btnStyle = new GUIStyle(GUI.skin.button) { fontStyle = FontStyle.Bold, richText = true };
        }
        titleStyle.fontSize = Mathf.RoundToInt(15f * s); titleStyle.normal.textColor = new Color(0.95f, 0.97f, 1f);
        bodyStyle.fontSize = Mathf.RoundToInt(13f * s); bodyStyle.normal.textColor = new Color(0.88f, 0.92f, 0.96f);
        smallStyle.fontSize = Mathf.RoundToInt(12f * s); smallStyle.normal.textColor = new Color(0.76f, 0.84f, 0.92f);
        btnStyle.fontSize = Mathf.RoundToInt(12f * s);
    }

    void OnGUI()
    {
        if (!IsActive || World == null) return;
        EnsureGuiStyles();
        float s = GetUiScale();

        topBarRect = new Rect(12f * s, 8f * s, 1280f * s, 38f * s);
        GUI.color = new Color(0.06f, 0.09f, 0.14f, 0.92f);
        GUI.DrawTexture(topBarRect, whiteTex);
        GUI.color = Color.white;

        string[] labels = { "1.赛博桥梁", "2.蒸汽摩天楼", "3.10%赛博+90%蒸汽", "4.50%/50%混搭", "5.自由混搭沙盘" };
        float bx = 18f * s;
        for (int i = 0; i < labels.Length; i++)
        {
            Rect r = new Rect(bx, 13f * s, 148f * s, 28f * s);
            GUI.color = (int)CurrentScenario == i ? new Color(0.32f, 0.85f, 1.0f) : Color.white;
            if (GUI.Button(r, labels[i], btnStyle)) LoadScenario((DestructScenarioId)i, currentSeed);
            bx += 154f * s;
        }
        GUI.color = useAuroraDusk ? new Color(0.55f, 0.85f, 1.0f) : new Color(1.0f, 0.86f, 0.45f);
        if (GUI.Button(new Rect(bx + 4f * s, 13f * s, 132f * s, 28f * s), useAuroraDusk ? "光照[L]:黄昏极光" : "光照[L]:正午晴日", btnStyle))
        {
            useAuroraDusk = !useAuroraDusk;
            ApplyLabLighting();
        }
        GUI.color = Color.white;
        if (GUI.Button(new Rect(bx + 142f * s, 13f * s, 96f * s, 28f * s), isPaused ? "继续[P]" : "暂停[P]", btnStyle)) isPaused = !isPaused;
        if (GUI.Button(new Rect(bx + 244f * s, 13f * s, 96f * s, 28f * s), "重来[R]", btnStyle)) LoadScenario(CurrentScenario, currentSeed);
        if (GUI.Button(new Rect(bx + 346f * s, 13f * s, 114f * s, 28f * s), "退出[F12]", btnStyle)) ExitLab();

        float pw = 376f * s;
        float px = Screen.width - pw - 12f * s;
        float py = 54f * s;
        float ph = Mathf.Min(Screen.height - py - 46f * s, 600f * s);
        panelRect = new Rect(px, py, pw, ph);
        GUI.color = new Color(0.07f, 0.10f, 0.15f, 0.93f);
        GUI.DrawTexture(panelRect, whiteTex);
        GUI.color = Color.white;

        float x = px + 14f * s, y = py + 12f * s, cw = pw - 28f * s;
        GUI.Label(new Rect(x, y, cw, 24f * s), "<b>左键直接点建筑/桥梁任意位置开炮</b>", titleStyle);
        y += 26f * s;

        string[] wNames = { "[Q] 局部破壁弹(只开洞)", "[W] 穿甲拆柱/墩(引发垮塌)", "[E] 重炮群伤爆破" };
        for (int w = 0; w < 3; w++)
        {
            GUI.color = weaponMode == w ? new Color(1.0f, 0.82f, 0.32f) : Color.white;
            if (GUI.Button(new Rect(x, y, cw, 25f * s), wNames[w], btnStyle)) weaponMode = w;
            y += 28f * s;
        }
        GUI.color = Color.white;
        y += 6f * s;

        for (int i = 0; i < World.Structures.Count; i++)
        {
            var st = World.Structures[i];
            GUI.Label(new Rect(x, y, cw, 44f * s),
                $"<b>#{st.Id} {(st.Archetype == StructureArchetype.Bridge ? "桥梁" : "摩天楼")}</b> (设定:{st.CyberMixPermille / 10}%赛博/{100 - st.CyberMixPermille / 10}%蒸汽 | 外挂赛博件:{st.CyberPropCount})\n" +
                $"完好:<color=#7CFF9B>{st.IntactCount}</color> 损伤:{st.DamagedCount} 破口:{st.BreachedCount} 塌落:<color=#FF6B6B>{st.CollapsedCount}</color>",
                smallStyle);
            y += 46f * s;
        }

        GUI.Label(new Rect(x, y, cw, 22f * s),
            $"掉落块:{World.FallingChunks.Count} | 瓦砾堆:{World.RubbleMounds.Count} | 车辆状态:{(World.Convoys.Count > 0 ? World.Convoys[0].State.ToString() : "None")}",
            bodyStyle);
        y += 26f * s;

        if (CurrentScenario == DestructScenarioId.FreeBlendSandbox)
        {
            GUI.Label(new Rect(x, y, cw, 22f * s),
                $"<b>四层风格混搭比例：{sandboxCyberMixPct}% 赛博 + {100 - sandboxCyberMixPct}% 蒸汽</b>", bodyStyle);
            y += 22f * s;
            int newPct = Mathf.RoundToInt(GUI.HorizontalSlider(new Rect(x, y, cw, 18f * s), sandboxCyberMixPct, 0f, 100f));
            y += 22f * s;
            int[] quick = { 0, 10, 50, 90, 100 };
            float qw = (cw - 16f * s) / 5f;
            for (int q = 0; q < quick.Length; q++)
            {
                if (GUI.Button(new Rect(x + q * (qw + 4f * s), y, qw, 24f * s), $"{quick[q]}%", btnStyle))
                    newPct = quick[q];
            }
            if (newPct != sandboxCyberMixPct)
            {
                sandboxCyberMixPct = newPct;
                LoadScenario(DestructScenarioId.FreeBlendSandbox, currentSeed);
            }
            y += 30f * s;

            float bw = (cw - 6f * s) * 0.5f;
            if (GUI.Button(new Rect(x, y, bw, 26f * s), sandboxArch == StructureArchetype.Skyscraper ? "形态:摩天楼✓" : "切换摩天楼", btnStyle))
            {
                sandboxArch = StructureArchetype.Skyscraper;
                LoadScenario(DestructScenarioId.FreeBlendSandbox, currentSeed);
            }
            if (GUI.Button(new Rect(x + bw + 6f * s, y, bw, 26f * s), sandboxArch == StructureArchetype.Bridge ? "形态:桥梁✓" : "切换桥梁", btnStyle))
            {
                sandboxArch = StructureArchetype.Bridge;
                LoadScenario(DestructScenarioId.FreeBlendSandbox, currentSeed);
            }
            y += 30f * s;
            if (GUI.Button(new Rect(x, y, cw, 26f * s), "换随机种子重新生成", btnStyle))
                LoadScenario(DestructScenarioId.FreeBlendSandbox, currentSeed + 7u);
        }
        else
        {
            GUI.Label(new Rect(x, y, cw, 44f * s),
                "提示：切至<b>「5.自由混搭沙盘」</b>可拖动 0%↔100% 赛博/蒸汽四层实时混搭滑条；按<b>[L]</b>切黄昏极光/正午晴日。", smallStyle);
        }

        GUI.color = new Color(0.05f, 0.08f, 0.12f, 0.85f);
        GUI.DrawTexture(new Rect(12f * s, Screen.height - 34f * s, 1140f * s, 26f * s), whiteTex);
        GUI.color = Color.white;
        double avgMs = stepSamples > 0 ? accumStepMs / stepSamples : lastStepMs;
        GUI.Label(new Rect(20f * s, Screen.height - 31f * s, 1120f * s, 22f * s),
            $"Stage 14B 多风格局部破坏 | t={World.CurrentTick * 0.05f:0.0}s | Sim:{avgMs:0.000}ms | Hash:0x{World.LastStateHash:X12} | 左键点墙开炮 右键旋转 [Q/W/E]弹种 [L]光照 [1-5]场景 [F12]退出",
            smallStyle);
    }

    // -------------------------------------------------------------------------
    // Automated CLI Verification & Screenshot Benchmark (--bench14-destruct)
    // -------------------------------------------------------------------------
    public void StartBenchFromArgs(string[] args)
    {
        StartCoroutine(RunBenchDestructCoroutine(args));
    }

    IEnumerator RunBenchDestructCoroutine(string[] args)
    {
        string outDir = GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, "out_14_destruct"));
        bool captureShots = HasFlag("--capture-shots");
        Directory.CreateDirectory(outDir);

        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        Application.runInBackground = true;
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return null;
        yield return null;

        IsActive = true;
        useAuroraDusk = true;
        EnsureMaterials();
        ApplyLabLighting();

        bool allPassed = true;
        double totalRenderSec = 0;
        int totalFrames = 0;
        var frameSw = new Stopwatch();
        var jsonSb = new StringBuilder();
        jsonSb.Append("{\n  \"scenarios\": [\n");

        IEnumerator Capture(string fileName)
        {
            SyncAllVisuals();
            UpdateCamera();
            UpdateParticles(0.001f);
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

        // 1. Cyberpunk Bridge: local hit -> shot 1a, pier collapse -> shot 1b
        LoadScenario(DestructScenarioId.CyberpunkBridge, 14001u);
        var br = World.Structures[0];
        int dIdx = br.GetBayIndex(6, 2, 0);
        World.FireArtillery(br.Bays[dIdx].CenterXMm, br.Bays[dIdx].CenterYMm, br.Bays[dIdx].CenterZMm, 2600, 260, 40);
        for (int t = 0; t < 15; t++) { World.Step(); UpdateParticles(0.05f); SpawnEventParticles(); }
        bool ok1Local = br.BreachedCount >= 1 && br.CollapsedCount == 0;
        orbitYaw = 28f; orbitPitch = 19f; orbitDist = 33f; focusLocal = new Vector3(0f, 5.2f, 0f);
        yield return Capture("s14_01a_cyber_bridge_localhit.png");

        for (int gy = 0; gy <= 1; gy++)
            for (int gz = 0; gz < 2; gz++)
            {
                int pi = br.GetBayIndex(4, gy, gz);
                if (pi >= 0) World.FireArtillery(br.Bays[pi].CenterXMm, br.Bays[pi].CenterYMm, br.Bays[pi].CenterZMm, 2600, 650, 80);
            }
        bool sawGapStop = false;
        for (int t = 0; t < 95; t++)
        {
            World.Step(); UpdateParticles(0.05f); SpawnEventParticles();
            if (t % 3 == 0) { frameSw.Restart(); SyncAllVisuals(); yield return null; frameSw.Stop(); totalRenderSec += frameSw.Elapsed.TotalSeconds; totalFrames++; }
            foreach (var u in World.Convoys) if (u.State == ConvoyMotionState.StoppedBeforeGap) sawGapStop = true;
        }
        bool ok1Col = ok1Local && br.CollapsedCount >= 10 && sawGapStop;
        if (!ok1Col) allPassed = false;
        orbitYaw = 30f; orbitPitch = 23f; orbitDist = 42f; focusLocal = new Vector3(-2f, 4.0f, 0f);
        yield return Capture("s14_01b_cyber_bridge_collapse.png");
        jsonSb.Append($"    {{\"id\": 1, \"pass\": {(ok1Col ? "true" : "false")}, \"detail\": \"breachedLocal={ok1Local}, collapsed={br.CollapsedCount}, gapStop={sawGapStop}\"}},\n");

        // 2. Steampunk Skyscraper (dusk aurora matching J's 2nd image): local craters -> 2a, lower column collapse -> 2b
        LoadScenario(DestructScenarioId.SteampunkSkyscraper, 14002u);
        var st2 = World.Structures[0];
        int wIdx = st2.GetBayIndex(1, 3, 0);
        World.FireArtillery(st2.Bays[wIdx].CenterXMm, st2.Bays[wIdx].CenterYMm, st2.Bays[wIdx].CenterZMm - 1800, 2900, 240, 50);
        int wIdx2 = st2.GetBayIndex(2, 5, 0);
        World.FireArtillery(st2.Bays[wIdx2].CenterXMm, st2.Bays[wIdx2].CenterYMm, st2.Bays[wIdx2].CenterZMm - 1800, 2600, 240, 50);
        for (int t = 0; t < 16; t++) { World.Step(); UpdateParticles(0.05f); SpawnEventParticles(); RotateWindmills(0.05f); if (t % 4 == 0) EmitAmbientSmoke(); }
        bool ok2Local = st2.BreachedCount >= 2 && st2.CollapsedCount == 0 && st2.IntactCount > st2.Bays.Length * 0.8f;
        orbitYaw = 28f; orbitPitch = 15f; orbitDist = 47f; focusLocal = new Vector3(-2.0f, 15.5f, -1.5f);
        yield return Capture("s14_02a_steam_tower_localhit.png");

        for (int gx = 0; gx < 4; gx += 3)
            for (int gz = 0; gz < 4; gz += 3)
            {
                int ci = st2.GetBayIndex(gx, 1, gz);
                World.FireArtillery(st2.Bays[ci].CenterXMm, st2.Bays[ci].CenterYMm, st2.Bays[ci].CenterZMm, 2600, 650, 80);
            }
        for (int gx = 1; gx <= 2; gx++)
            for (int gz = 1; gz <= 2; gz++)
            {
                int ci = st2.GetBayIndex(gx, 1, gz);
                World.FireArtillery(st2.Bays[ci].CenterXMm, st2.Bays[ci].CenterYMm, st2.Bays[ci].CenterZMm, 2600, 650, 80);
            }
        bool sawReroute = false;
        for (int t = 0; t < 140; t++)
        {
            World.Step(); UpdateParticles(0.05f); SpawnEventParticles(); RotateWindmills(0.05f);
            if (t % 3 == 0) { frameSw.Restart(); SyncAllVisuals(); yield return null; frameSw.Stop(); totalRenderSec += frameSw.Elapsed.TotalSeconds; totalFrames++; }
            foreach (var u in World.Convoys) if (u.State == ConvoyMotionState.ReroutedAroundRubble) sawReroute = true;
            if (t == 14)
            {
                orbitYaw = 36f; orbitPitch = 19f; orbitDist = 42f; focusLocal = new Vector3(-1f, 12.5f, 0f);
                yield return Capture("s14_02b_steam_tower_collapse.png");
            }
        }
        bool ok2Col = ok2Local && st2.CollapsedCount >= 40 && World.RubbleMounds.Count >= 4 && sawReroute;
        if (!ok2Col) allPassed = false;
        jsonSb.Append($"    {{\"id\": 2, \"pass\": {(ok2Col ? "true" : "false")}, \"detail\": \"local={ok2Local}, collapsed={st2.CollapsedCount}, rubble={World.RubbleMounds.Count}, reroute={sawReroute}\"}},\n");

        // 3. Mixed 10% Cyber + 90% Steampunk Hero Tower vs 90% Cyber + 10% Steam Wingman (Aurora Dusk)
        LoadScenario(DestructScenarioId.MixedTower10Cyber90Steam, 14003u);
        var m10 = World.Structures[0];
        int hb = m10.GetBayIndex(1, 3, 0);
        World.FireArtillery(m10.Bays[hb].CenterXMm, m10.Bays[hb].CenterYMm, m10.Bays[hb].CenterZMm - 1800, 2900, 240, 50);
        for (int t = 0; t < 16; t++) { World.Step(); UpdateParticles(0.05f); SpawnEventParticles(); RotateWindmills(0.05f); if (t % 4 == 0) EmitAmbientSmoke(); }
        bool ok3 = m10.MacroSilhouetteStyle == StructureStyle.Steampunk && m10.CyberPropCount >= 4 && m10.BreachedCount >= 1 && m10.CollapsedCount == 0;
        if (!ok3) allPassed = false;
        orbitYaw = 18f; orbitPitch = 14f; orbitDist = 57f; focusLocal = new Vector3(1.0f, 15.2f, -1.5f);
        yield return Capture("s14_03_mix10cyber_90steam.png");
        jsonSb.Append($"    {{\"id\": 3, \"pass\": {(ok3 ? "true" : "false")}, \"detail\": \"steamBays={m10.SteamBayCount}, cyberRetrofits={m10.CyberPropCount}, breached={m10.BreachedCount}\"}},\n");

        // 4. 50/50 Mixed Bridge & Tower (Aurora Dusk)
        LoadScenario(DestructScenarioId.Mixed50BridgeAndTower, 14004u);
        var br4 = World.Structures[0];
        var tw4 = World.Structures[1];
        int b4d = br4.GetBayIndex(6, 2, 0);
        World.FireArtillery(br4.Bays[b4d].CenterXMm, br4.Bays[b4d].CenterYMm, br4.Bays[b4d].CenterZMm, 2600, 250, 40);
        for (int t = 0; t < 16; t++) { World.Step(); UpdateParticles(0.05f); SpawnEventParticles(); if (t % 4 == 0) EmitAmbientSmoke(); }
        bool ok4 = tw4.CyberBayCount > 20 && tw4.SteamBayCount > 20 && br4.BreachedCount >= 1;
        if (!ok4) allPassed = false;
        orbitYaw = 28f; orbitPitch = 20f; orbitDist = 48f; focusLocal = new Vector3(6f, 10f, -4f);
        yield return Capture("s14_04_mix50_bridge_tower.png");
        jsonSb.Append($"    {{\"id\": 4, \"pass\": {(ok4 ? "true" : "false")}, \"detail\": \"twCyber={tw4.CyberBayCount}, twSteam={tw4.SteamBayCount}, brBreach={br4.BreachedCount}\"}},\n");

        // 5. Free Blend Sandbox at 20% Cyber + 80% Steam Bridge (Aurora Dusk)
        sandboxCyberMixPct = 20;
        sandboxArch = StructureArchetype.Bridge;
        LoadScenario(DestructScenarioId.FreeBlendSandbox, 14005u);
        var st5 = World.Structures[0];
        bool ok5 = st5.CyberMixPermille == 200 && st5.Bays.Length > 40;
        if (!ok5) allPassed = false;
        orbitYaw = 32f; orbitPitch = 19f; orbitDist = 37f;
        yield return Capture("s14_05_sandbox_ui.png");

        // 6. Noon daylight lighting verification on Hero 10% Cyber + 90% Steampunk vs 90% Cyber + 10% Steam
        useAuroraDusk = false;
        LoadScenario(DestructScenarioId.MixedTower10Cyber90Steam, 14003u);
        ApplyLabLighting();
        int hb6 = World.Structures[0].GetBayIndex(1, 3, 0);
        World.FireArtillery(World.Structures[0].Bays[hb6].CenterXMm, World.Structures[0].Bays[hb6].CenterYMm, World.Structures[0].Bays[hb6].CenterZMm - 1800, 2900, 240, 50);
        for (int t = 0; t < 12; t++) { World.Step(); UpdateParticles(0.05f); SpawnEventParticles(); }
        orbitYaw = 18f; orbitPitch = 14f; orbitDist = 57f; focusLocal = new Vector3(1.0f, 15.2f, -1.5f);
        yield return Capture("s14_06_noon_mix10_daylight.png");

        jsonSb.Append($"    {{\"id\": 5, \"pass\": {(ok5 ? "true" : "false")}, \"detail\": \"mixPct=20, bays={st5.Bays.Length}\"}}\n");

        double avgFps = totalRenderSec > 0.001 ? totalFrames / totalRenderSec : 60.0;
        jsonSb.Append($"  ],\n  \"all_passed\": {(allPassed ? "true" : "false")},\n  \"render_avg_fps\": {avgFps.ToString("0.1", CultureInfo.InvariantCulture)}\n}}\n");
        File.WriteAllText(Path.Combine(outDir, "bench14_destruct_summary.json"), jsonSb.ToString(), new UTF8Encoding(false));
        Debug.Log($"[Stage14Bench] DONE all_passed={allPassed} avgFps={avgFps:0.1}");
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
