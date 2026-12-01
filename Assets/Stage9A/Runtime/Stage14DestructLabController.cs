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
/// Stage 14: Multi-Style Procedural Destructible Buildings & Bridges Lab (--destructlab / --bench14-destruct).
/// Supports Steampunk <-> Cyberpunk 4-layer penetration blending (0%..100%), localized shell breach with
/// exposed internal skeletons, pier/column load-bearing connectivity collapse, falling tilted chunks, and rubble rerouting.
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

    // Sandbox & Weapon state
    int sandboxCyberMixPct = 10; // Default to J's signature 10% Cyber + 90% Steampunk!
    StructureArchetype sandboxArch = StructureArchetype.Skyscraper;
    uint currentSeed = 14001u;
    int weaponMode = 0; // 0 = Local Wall Breacher, 1 = Pier/Column Buster, 2 = Heavy Demolition

    bool isPaused;
    float simAccum;
    readonly Stopwatch simSw = new Stopwatch();
    double accumStepMs;
    int stepSamples;
    double lastStepMs;
    readonly List<DestructEvent> evScratch = new List<DestructEvent>(64);

    // Camera orbit
    float orbitYaw = 36f;
    float orbitPitch = 24f;
    float orbitDist = 42f;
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
    Material fxSteamMat;
    Material fxSparkMat;
    Material fxSmokeMat;
    Material fxTracerMat;

    readonly Dictionary<int, StructVisual> structVisuals = new Dictionary<int, StructVisual>(8);
    readonly Dictionary<int, ChunkVisual> chunkVisuals = new Dictionary<int, ChunkVisual>(16);
    readonly List<GameObject> convoyVisuals = new List<GameObject>(8);
    readonly List<ActiveParticle> activeFx = new List<ActiveParticle>(128);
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
    }

    class ChunkVisual
    {
        public int ChunkId;
        public GameObject Go;
        public Mesh Mesh;
    }

    class ActiveParticle
    {
        public GameObject Go;
        public Vector3 Vel;
        public float ExpireAt;
        public float GrowRate;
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
        EnsureMaterials();
        LoadScenario(DestructScenarioId.MixedTower10Cyber90Steam, 14001u);
    }

    public void ExitLab()
    {
        if (!IsActive) return;
        IsActive = false;
        DestroyLabObjects();
    }

    void OnDestroy()
    {
        DestroyLabObjects();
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
        convoyVisuals.Clear();
        activeFx.Clear();
        if (rubbleMesh != null) { Destroy(rubbleMesh); rubbleMesh = null; }
        lastRubbleCount = -1;
        if (labRoot != null) { Destroy(labRoot); labRoot = null; }
    }

    void EnsureMaterials()
    {
        if (structMat != null) return;
        Shader stSh = Resources.Load<Shader>("Stage14_StructureLowPoly") ?? Shader.Find("Stage14/StructureLowPoly");
        structMat = new Material(stSh);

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

        terrainMat = MakeLit(new Color(0.56f, 0.46f, 0.35f), 0.12f, 0f);
        riverMat = MakeLit(new Color(0.08f, 0.32f, 0.44f), 0.72f, 0.05f);
        roadMat = MakeLit(new Color(0.24f, 0.25f, 0.28f), 0.20f, 0.05f);
        convoyBlueMat = MakeLit(new Color(0.20f, 0.54f, 0.88f), 0.45f, 0.25f);
        convoyGoldMat = MakeLit(new Color(0.86f, 0.62f, 0.22f), 0.35f, 0.20f);
        fxSteamMat = MakeLit(new Color(0.92f, 0.96f, 1.00f), 0.1f, 0f, new Color(0.40f, 0.45f, 0.52f));
        fxSparkMat = MakeLit(new Color(0.22f, 0.92f, 1.00f), 0.4f, 0f, new Color(0.55f, 2.4f, 2.8f));
        fxSmokeMat = MakeLit(new Color(0.32f, 0.30f, 0.29f), 0.05f, 0f);
        fxTracerMat = MakeLit(new Color(1.0f, 0.68f, 0.20f), 0.3f, 0f, new Color(2.4f, 1.2f, 0.2f));
    }

    public void LoadScenario(DestructScenarioId id, uint seed)
    {
        CurrentScenario = id;
        currentSeed = seed;
        isPaused = false;
        simAccum = 0f;
        accumStepMs = 0;
        stepSamples = 0;

        World = new DestructibleWorld(id, seed, sandboxCyberMixPct * 10, sandboxArch);
        RebuildStageScene();
        SetDefaultCameraForScenario(id);
        SyncAllVisuals();
        UpdateCamera();
    }

    void SetDefaultCameraForScenario(DestructScenarioId id)
    {
        switch (id)
        {
            case DestructScenarioId.CyberpunkBridge:
                focusLocal = new Vector3(0f, 4.5f, 0f);
                orbitYaw = 34f; orbitPitch = 22f; orbitDist = 36f;
                break;
            case DestructScenarioId.SteampunkSkyscraper:
                focusLocal = new Vector3(0f, 12.5f, 0f);
                orbitYaw = 36f; orbitPitch = 19f; orbitDist = 34f;
                break;
            case DestructScenarioId.MixedTower10Cyber90Steam:
                focusLocal = new Vector3(1.5f, 12.0f, -1.5f);
                orbitYaw = 32f; orbitPitch = 18f; orbitDist = 38f;
                break;
            case DestructScenarioId.Mixed50BridgeAndTower:
                focusLocal = new Vector3(6f, 9f, -5f);
                orbitYaw = 28f; orbitPitch = 24f; orbitDist = 48f;
                break;
            default:
                bool isBr = sandboxArch == StructureArchetype.Bridge;
                focusLocal = isBr ? new Vector3(0f, 4.5f, 0f) : new Vector3(0f, 12.0f, 0f);
                orbitYaw = 34f; orbitPitch = 20f; orbitDist = isBr ? 36f : 34f;
                break;
        }
    }

    void RebuildStageScene()
    {
        DestroyLabObjects();
        labRoot = new GameObject("Stage14_DestructLabRoot");
        labRoot.transform.position = new Vector3(WorldOffsetX, WorldOffsetY, WorldOffsetZ);

        // Plaza / Canyon terrain aligned tightly with World geometry
        if (World.HasBridgeRiver)
        {
            float rMin = ToF(World.RiverMinXMm);
            float rMax = ToF(World.RiverMaxXMm);
            float rY = ToF(World.RiverFloorYMm);

            // West bank, East bank, river floor, water ribbon
            float deckTopY = rY + 8.67f; // Flush with bridge deck top (gy=2 center rY+8.5 + 0.17)
            MakeEnvBox("WestBank", new Vector3(rMin - 24f, rY + 5.3f, 0f), new Vector3(48f, 6.6f, 92f), terrainMat);
            MakeEnvBox("EastBank", new Vector3(rMax + 24f, rY + 5.3f, 0f), new Vector3(48f, 6.6f, 92f), terrainMat);
            MakeEnvBox("WestRoad", new Vector3(rMin - 18f, deckTopY - 0.17f, 0f), new Vector3(36f, 0.34f, 8.2f), roadMat);
            MakeEnvBox("EastRoad", new Vector3(rMax + 18f, deckTopY - 0.17f, 0f), new Vector3(36f, 0.34f, 8.2f), roadMat);
            MakeEnvBox("RiverBed", new Vector3((rMin + rMax) * 0.5f, rY - 0.5f, 0f), new Vector3(rMax - rMin + 4f, 1.0f, 92f), terrainMat);
            MakeEnvBox("RiverWater", new Vector3((rMin + rMax) * 0.5f, rY + 1.2f, 0f), new Vector3(rMax - rMin + 2f, 0.3f, 92f), riverMat);
            if (CurrentScenario == DestructScenarioId.Mixed50BridgeAndTower)
            {
                MakeEnvBox("PlazaTowerPad", new Vector3(28f, 0f, -16f), new Vector3(26f, 0.6f, 26f), roadMat);
            }
        }
        else
        {
            MakeEnvBox("PlazaGround", new Vector3(0f, -0.5f, 0f), new Vector3(115f, 1.0f, 95f), terrainMat);
            MakeEnvBox("MainAvenueS", new Vector3(0f, 0.04f, -8.5f), new Vector3(88f, 0.12f, 6.2f), roadMat);
            MakeEnvBox("DetourAvenueOuterS", new Vector3(0f, 0.04f, -16.5f), new Vector3(88f, 0.12f, 5.2f), roadMat);
            MakeEnvBox("MainAvenueN", new Vector3(0f, 0.04f, 13.0f), new Vector3(88f, 0.12f, 5.8f), roadMat);
            MakeEnvBox("PlazaFoundation", new Vector3(0f, 0.06f, 0f), new Vector3(44f, 0.16f, 16f), roadMat);
        }

        // Structures container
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

        rubbleGroupGo = new GameObject("Stage14_RubblePiles");
        rubbleGroupGo.transform.SetParent(labRoot.transform, false);
        var rMf = rubbleGroupGo.AddComponent<MeshFilter>();
        rubbleGroupGo.AddComponent<MeshRenderer>().sharedMaterial = structMat;
        rubbleMesh = new Mesh { name = "Stage14_RubbleMesh", indexFormat = IndexFormat.UInt32 };
        rMf.sharedMesh = rubbleMesh;
    }

    GameObject MakeEnvBox(string nm, Vector3 lp, Vector3 ls, Material mat)
    {
        var g = GameObject.CreatePrimitive(PrimitiveType.Cube);
        g.name = nm;
        g.transform.SetParent(labRoot.transform, false);
        g.transform.localPosition = lp;
        g.transform.localScale = ls;
        g.GetComponent<MeshRenderer>().sharedMaterial = mat;
        return g;
    }

    // -------------------------------------------------------------------------
    // Procedural Per-Bay Low-Poly Mesh Builder (with exposed damaged skeletons!)
    // -------------------------------------------------------------------------
    static void AddBox(List<Vector3> verts, List<Color> cols, List<Vector2> uv0, List<Vector2> uv1, List<int> tris,
        Vector3 center, Vector3 size, Color col, float emissive, float scorch, float metallic, Quaternion? rot = null)
    {
        Vector3 hx = new Vector3(size.x * 0.5f, 0f, 0f);
        Vector3 hy = new Vector3(0f, size.y * 0.5f, 0f);
        Vector3 hz = new Vector3(0f, 0f, size.z * 0.5f);
        Quaternion q = rot ?? Quaternion.identity;

        Vector3[] c =
        {
            center + q * (-hx - hy - hz), center + q * ( hx - hy - hz),
            center + q * ( hx + hy - hz), center + q * (-hx + hy - hz),
            center + q * (-hx - hy + hz), center + q * ( hx - hy + hz),
            center + q * ( hx + hy + hz), center + q * (-hx + hy + hz)
        };

        int[,] faces =
        {
            {0,3,2,1}, // -Z
            {5,6,7,4}, // +Z
            {4,7,3,0}, // -X
            {1,2,6,5}, // +X
            {3,7,6,2}, // +Y
            {4,0,1,5}  // -Y
        };

        Vector2 u0 = new Vector2(emissive, scorch);
        Vector2 u1 = new Vector2(metallic, 0f);

        for (int f = 0; f < 6; f++)
        {
            int bi = verts.Count;
            verts.Add(c[faces[f, 0]]); verts.Add(c[faces[f, 1]]);
            verts.Add(c[faces[f, 2]]); verts.Add(c[faces[f, 3]]);
            for (int k = 0; k < 4; k++)
            {
                cols.Add(col);
                uv0.Add(u0);
                uv1.Add(u1);
            }
            tris.Add(bi); tris.Add(bi + 1); tris.Add(bi + 2);
            tris.Add(bi); tris.Add(bi + 2); tris.Add(bi + 3);
        }
    }

    static float BayHash(uint seed, int salt)
    {
        uint x = seed ^ (uint)(salt * 374761393);
        x ^= x >> 13;
        x *= 1274126177u;
        return ((x & 0xFFFFu) / 32767.5f) - 1f;
    }

    void AppendBayGeometry(in StructureBay b, Vector3 centerLocal, List<Vector3> verts, List<Color> cols, List<Vector2> uv0, List<Vector2> uv1, List<int> tris)
    {
        float sx = ToF(b.HalfXMm) * 2f;
        float sy = ToF(b.HalfYMm) * 2f;
        float sz = ToF(b.HalfZMm) * 2f;
        float scorch = b.ScorchPermille / 255f;
        bool isCyber = b.PrimaryStyle == StructureStyle.Cyberpunk;
        bool propCyber = b.PropStyle == StructureStyle.Cyberpunk;

        // Style color palettes (high-contrast Steampunk terracotta brick + dark iron vs Cyber slate + framed neon)
        Color steamBrick = new Color(0.48f, 0.23f, 0.15f) * (1f + BayHash(b.VariantSeed, 1) * 0.10f);
        Color steamStone = new Color(0.42f, 0.37f, 0.30f);
        Color steamIron  = new Color(0.13f, 0.14f, 0.16f);
        Color steamBrass = new Color(0.78f, 0.54f, 0.20f);
        Color warmGlow   = new Color(1.00f, 0.68f, 0.24f);

        Color cyberSlate = new Color(0.11f, 0.13f, 0.18f) * (1f + BayHash(b.VariantSeed, 2) * 0.10f);
        Color cyberRib   = new Color(0.06f, 0.08f, 0.11f);
        Color cyberGlass = new Color(0.08f, 0.34f, 0.48f);
        Color neonCyan   = new Color(0.12f, 0.92f, 1.00f);
        Color neonMag    = new Color(0.96f, 0.18f, 0.58f);

        if (b.Damage == BayDamageState.Breached)
        {
            // Exposed internal structural skeleton + broken jagged masonry/panel teeth!
            Color beamCol = isCyber ? new Color(0.22f, 0.25f, 0.30f) : steamIron;
            // Corner structural frame stubs + diagonal X-brace truss
            AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(-sx * 0.42f, 0f, -sz * 0.42f), new Vector3(0.32f, sy, 0.32f), beamCol, 0f, scorch, 0.75f);
            AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3( sx * 0.42f, 0f,  sz * 0.42f), new Vector3(0.32f, sy, 0.32f), beamCol, 0f, scorch, 0.75f);
            AddBox(verts, cols, uv0, uv1, tris, centerLocal, new Vector3(sx * 0.92f, 0.34f, sz * 0.92f), beamCol, 0f, scorch, 0.70f);
            AddBox(verts, cols, uv0, uv1, tris, centerLocal, new Vector3(0.24f, sy * 1.12f, 0.24f), beamCol, 0f, scorch, 0.80f, Quaternion.Euler(0f, 0f, 42f));
            AddBox(verts, cols, uv0, uv1, tris, centerLocal, new Vector3(0.24f, sy * 1.12f, 0.24f), beamCol, 0f, scorch, 0.80f, Quaternion.Euler(42f, 0f, 0f));

            // Jagged outer wall shards hanging on rim + severed prop stub
            Color rimCol = isCyber ? cyberSlate : steamBrick;
            AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(0f, -sy * 0.38f, -sz * 0.44f), new Vector3(sx * 0.68f, sy * 0.26f, 0.38f), rimCol, 0f, scorch, 0.15f, Quaternion.Euler(8f, 0f, -6f));
            AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(-sx * 0.36f, sy * 0.28f, -sz * 0.44f), new Vector3(sx * 0.26f, sy * 0.36f, 0.38f), rimCol, 0f, scorch, 0.15f, Quaternion.Euler(0f, 0f, 12f));

            if (propCyber)
            {
                // Sparkling bent conduit / cracked cyan sign hanging crooked
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(0.3f, 0.2f, -sz * 0.50f), new Vector3(sx * 0.52f, 0.45f, 0.22f), neonCyan, 1.4f, scorch * 0.4f, 0.2f, Quaternion.Euler(14f, 0f, -24f));
            }
            else
            {
                // Snapped brass steam pipe elbow leaking at fracture
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(-sx * 0.25f, 0.1f, -sz * 0.48f), new Vector3(0.32f, sy * 0.48f, 0.32f), steamBrass, 0f, scorch * 0.6f, 0.85f, Quaternion.Euler(18f, 0f, 22f));
            }
            return;
        }

        float dmgJit = b.Damage == BayDamageState.Damaged ? 1f : 0f;
        Quaternion tilt = dmgJit > 0.5f ? Quaternion.Euler(BayHash(b.VariantSeed, 9) * 4.5f, 0f, BayHash(b.VariantSeed, 10) * 4.5f) : Quaternion.identity;

        // Main Body Geometry by BayRole & Style
        if (b.Role == BayRole.GroundAnchor || b.Role == BayRole.Pier)
        {
            Color pierCol = isCyber ? cyberRib : steamStone;
            AddBox(verts, cols, uv0, uv1, tris, centerLocal, new Vector3(sx * 0.90f, sy, sz * 0.90f), pierCol, 0f, scorch, isCyber ? 0.25f : 0.05f, tilt);
            if (!isCyber)
            {
                AddBox(verts, cols, uv0, uv1, tris, centerLocal, new Vector3(sx * 0.96f, sy * 0.22f, sz * 0.96f), steamIron, 0f, scorch, 0.72f, tilt);
            }
            else
            {
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(0f, 0f, -sz * 0.46f), new Vector3(0.26f, sy * 0.88f, 0.14f), neonCyan, 1.6f, scorch, 0.1f, tilt);
            }
        }
        else if (b.Role == BayRole.Deck || b.Role == BayRole.Beam)
        {
            float deckH = b.Role == BayRole.Deck ? sy * 0.46f : sy * 0.62f;
            float deckOffY = b.Role == BayRole.Deck ? -sy * 0.18f : 0f;
            Color deckCol = isCyber ? cyberSlate : steamIron;
            AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(0f, deckOffY, 0f), new Vector3(sx * 0.98f, deckH, sz * 0.96f), deckCol, 0f, scorch, 0.35f, tilt);
            if (b.Role == BayRole.Deck)
            {
                // Parapet rail + deck trim
                Color railCol = isCyber ? neonCyan : steamBrass;
                float railZ = b.Gz == 0 ? -sz * 0.46f : sz * 0.46f;
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(0f, deckOffY + deckH * 0.65f, railZ),
                    new Vector3(sx * 0.96f, 0.48f, 0.22f), isCyber ? cyberRib : steamIron, 0f, scorch, 0.65f, tilt);
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(0f, deckOffY + deckH * 0.92f, railZ),
                    new Vector3(sx * 0.96f, 0.18f, 0.26f), railCol, isCyber ? 1.8f : 0.1f, scorch, 0.75f, tilt);
            }
        }
        else if (b.Role == BayRole.Pylon)
        {
            Color pyCol = isCyber ? cyberSlate : steamIron;
            AddBox(verts, cols, uv0, uv1, tris, centerLocal, new Vector3(sx * 0.56f, sy, sz * 0.72f), pyCol, 0f, scorch, 0.55f, tilt);
            if (isCyber)
            {
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(0f, 0f, -sz * 0.38f), new Vector3(0.28f, sy * 0.92f, 0.16f), neonCyan, 2.0f, scorch, 0.1f, tilt);
            }
            else
            {
                AddBox(verts, cols, uv0, uv1, tris, centerLocal, new Vector3(sx * 0.68f, sy * 0.22f, sz * 0.80f), steamBrass, 0f, scorch, 0.82f, tilt);
            }
        }
        else if (b.Role == BayRole.Roof)
        {
            if (isCyber)
            {
                AddBox(verts, cols, uv0, uv1, tris, centerLocal - new Vector3(0f, sy * 0.2f, 0f), new Vector3(sx * 0.92f, sy * 0.55f, sz * 0.92f), cyberSlate, 0f, scorch, 0.45f, tilt);
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(0f, sy * 0.38f, 0f), new Vector3(0.32f, sy * 1.45f, 0.32f), neonMag, 1.9f, scorch, 0.2f, tilt);
            }
            else
            {
                // Steampunk copper-bronze clock cupola + brass dome crown
                AddBox(verts, cols, uv0, uv1, tris, centerLocal - new Vector3(0f, sy * 0.15f, 0f), new Vector3(sx * 0.88f, sy * 0.70f, sz * 0.88f), new Color(0.24f, 0.44f, 0.38f), 0f, scorch, 0.35f, tilt);
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(0f, sy * 0.35f, 0f), new Vector3(sx * 0.44f, sy * 0.62f, sz * 0.44f), steamBrass, 0f, scorch, 0.82f, tilt);
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(0f, 0f, -sz * 0.45f), new Vector3(sx * 0.45f, sy * 0.45f, 0.12f), warmGlow, 1.5f, scorch, 0.1f, tilt);
            }
        }
        else
        {
            // Skyscraper Column / Core / Wall
            Color bodyCol = isCyber ? cyberSlate : (b.Gy <= 1 ? steamStone : steamBrick);
            float inset = (b.Role == BayRole.Column || b.Role == BayRole.Core) ? 0.96f : 0.92f;
            AddBox(verts, cols, uv0, uv1, tris, centerLocal, new Vector3(sx * inset, sy * 0.96f, sz * inset), bodyCol, 0f, scorch, isCyber ? 0.30f : 0.08f, tilt);

            if (isCyber)
            {
                // Horizontal illuminated cyber glass slit + dark vertical fins
                AddBox(verts, cols, uv0, uv1, tris, centerLocal, new Vector3(sx * 0.95f, sy * 0.32f, sz * 0.95f), cyberGlass, 0.70f, scorch, 0.25f, tilt);
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(-sx * 0.46f, 0f, -sz * 0.46f), new Vector3(0.32f, sy, 0.32f), cyberRib, 0f, scorch, 0.70f, tilt);
            }
            else
            {
                // Steampunk riveted iron frame ribs + recessed dark iron window frame + warm glowing amber panes
                AddBox(verts, cols, uv0, uv1, tris, centerLocal - new Vector3(0f, sy * 0.42f, 0f), new Vector3(sx * 0.99f, 0.30f, sz * 0.99f), steamIron, 0f, scorch, 0.75f, tilt);
                if (b.Role == BayRole.Column)
                    AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(-sx * 0.45f, 0f, -sz * 0.45f), new Vector3(0.42f, sy, 0.42f), steamIron, 0f, scorch, 0.78f, tilt);
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(0f, 0.08f, 0f), new Vector3(sx * 0.50f, sy * 0.50f, sz * 0.94f), steamIron, 0f, scorch, 0.5f, tilt);
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(0f, 0.08f, 0f), new Vector3(sx * 0.94f, sy * 0.50f, sz * 0.50f), steamIron, 0f, scorch, 0.5f, tilt);
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(0f, 0.08f, 0f), new Vector3(sx * 0.36f, sy * 0.36f, sz * 0.96f), warmGlow, 0.85f, scorch, 0.1f, tilt);
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(0f, 0.08f, 0f), new Vector3(sx * 0.96f, sy * 0.36f, sz * 0.36f), warmGlow, 0.85f, scorch, 0.1f, tilt);
            }
        }

        // Damaged surface fracture crack wedge
        if (b.Damage == BayDamageState.Damaged)
        {
            AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(0f, 0f, -sz * 0.48f), new Vector3(sx * 0.52f, sy * 0.28f, 0.24f), new Color(0.06f, 0.06f, 0.06f), 0f, 1.0f, 0f, Quaternion.Euler(0f, 0f, 24f));
        }

        // L3 Add-on Props (this makes 10% Cyber / 90% Steampunk shine cleanly!)
        Vector3 frontDir = (b.Gz == 0) ? new Vector3(0f, 0f, -sz * 0.52f) : (b.Gx == 0 ? new Vector3(-sx * 0.52f, 0f, 0f) : new Vector3(sx * 0.52f, 0f, 0f));
        switch (b.Prop)
        {
            case BayPropKind.BrassSteamPipe:
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + frontDir, new Vector3(0.42f, sy * 1.02f, 0.42f), steamBrass, 0f, scorch, 0.85f);
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + frontDir * 0.95f + new Vector3(0f, sy * 0.25f, 0f), new Vector3(0.58f, 0.24f, 0.58f), steamBrass, 0f, scorch, 0.85f);
                break;

            case BayPropKind.GearCluster:
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + frontDir, new Vector3(1.55f, 1.55f, 0.36f), steamBrass, 0f, scorch, 0.82f);
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + frontDir, new Vector3(1.55f, 1.55f, 0.36f), steamBrass, 0f, scorch, 0.82f, Quaternion.Euler(0f, 0f, 45f));
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + frontDir * 1.08f, new Vector3(0.52f, 0.52f, 0.48f), steamIron, 0f, scorch, 0.78f);
                break;

            case BayPropKind.WarmLamp:
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + frontDir + new Vector3(0f, sy * 0.25f, 0f), new Vector3(0.30f, 0.42f, 0.30f), warmGlow, 1.9f, scorch, 0.1f);
                break;

            case BayPropKind.NeonBillboard:
                Color signCol = ((b.VariantSeed & 1u) == 0u) ? neonCyan : neonMag;
                Vector3 backingSize = b.Gx == 0 ? new Vector3(0.28f, sy * 0.56f, sz * 0.78f) : new Vector3(sx * 0.78f, sy * 0.56f, 0.28f);
                Vector3 signSize = b.Gx == 0 ? new Vector3(0.32f, sy * 0.40f, sz * 0.64f) : new Vector3(sx * 0.64f, sy * 0.40f, 0.32f);
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + frontDir * 1.09f, backingSize, cyberRib, 0f, scorch, 0.7f);
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + frontDir * 1.12f, signSize, signCol, 2.2f, scorch, 0.1f);
                break;

            case BayPropKind.OpticConduit:
                Color cCol = ((b.VariantSeed & 2u) == 0u) ? neonCyan : new Color(1.0f, 0.48f, 0.12f);
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + frontDir * 1.03f, new Vector3(sx * 0.90f, 0.18f, 0.18f), cCol, 1.8f, scorch, 0.1f);
                break;

            case BayPropKind.CableStay:
                float sideX = b.Gx <= 4 ? 2.6f : -2.6f;
                AddBox(verts, cols, uv0, uv1, tris, centerLocal + new Vector3(sideX, -2.0f, 0f), new Vector3(0.14f, 6.2f, 0.14f), neonCyan, 1.4f, scorch, 0.5f, Quaternion.Euler(0f, 0f, b.Gx <= 4 ? -36f : 36f));
                break;
        }
    }

    void SyncAllVisuals()
    {
        if (World == null) return;

        // 1. Rebuild only dirty structures
        var verts = new List<Vector3>(4096);
        var cols = new List<Color>(4096);
        var uv0 = new List<Vector2>(4096);
        var uv1 = new List<Vector2>(4096);
        var tris = new List<int>(6144);

        for (int i = 0; i < World.Structures.Count; i++)
        {
            var st = World.Structures[i];
            if (!structVisuals.TryGetValue(st.Id, out var sv)) continue;
            if (sv.BuiltRevision == st.Revision) continue;

            verts.Clear(); cols.Clear(); uv0.Clear(); uv1.Clear(); tris.Clear();
            for (int bi = 0; bi < st.Bays.Length; bi++)
            {
                ref readonly var b = ref st.Bays[bi];
                if (b.Damage == BayDamageState.Collapsed) continue;
                Vector3 c = new Vector3(ToF(b.CenterXMm), ToF(b.CenterYMm), ToF(b.CenterZMm));
                AppendBayGeometry(in b, c, verts, cols, uv0, uv1, tris);
            }

            sv.Mesh.Clear();
            if (verts.Count > 0)
            {
                sv.Mesh.SetVertices(verts);
                sv.Mesh.SetColors(cols);
                sv.Mesh.SetUVs(0, uv0);
                sv.Mesh.SetUVs(1, uv1);
                sv.Mesh.SetTriangles(tris, 0);
                sv.Mesh.RecalculateNormals();
                sv.Mesh.RecalculateBounds();
                sv.Mc.sharedMesh = null;
                sv.Mc.sharedMesh = sv.Mesh;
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
                var cVerts = new List<Vector3>(512);
                var cCols = new List<Color>(512);
                var cUv0 = new List<Vector2>(512);
                var cUv1 = new List<Vector2>(512);
                var cTris = new List<int>(768);
                foreach (var lb in ch.Bays)
                {
                    var fake = new StructureBay
                    {
                        HalfXMm = lb.HalfXMm, HalfYMm = lb.HalfYMm, HalfZMm = lb.HalfZMm,
                        Role = lb.Role, Damage = BayDamageState.Intact,
                        PrimaryStyle = lb.PrimaryStyle, PropStyle = lb.PropStyle, Prop = lb.Prop,
                        ScorchPermille = lb.ScorchPermille, VariantSeed = (uint)ch.ChunkId
                    };
                    AppendBayGeometry(in fake, new Vector3(ToF(lb.RelXMm), ToF(lb.RelYMm), ToF(lb.RelZMm)),
                        cVerts, cCols, cUv0, cUv1, cTris);
                }
                var cGo = new GameObject($"FallingChunk_{ch.ChunkId}");
                cGo.transform.SetParent(labRoot.transform, false);
                var cMesh = new Mesh { name = $"ChunkMesh_{ch.ChunkId}", indexFormat = IndexFormat.UInt32 };
                cMesh.SetVertices(cVerts); cMesh.SetColors(cCols); cMesh.SetUVs(0, cUv0); cMesh.SetUVs(1, cUv1);
                cMesh.SetTriangles(cTris, 0); cMesh.RecalculateNormals();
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

        // 3. Sync Rubble Mounds
        if (World.RubbleMounds.Count != lastRubbleCount && rubbleMesh != null)
        {
            lastRubbleCount = World.RubbleMounds.Count;
            verts.Clear(); cols.Clear(); uv0.Clear(); uv1.Clear(); tris.Clear();
            for (int i = 0; i < World.RubbleMounds.Count; i++)
            {
                var rb = World.RubbleMounds[i];
                Color rCol = rb.DominantStyle == StructureStyle.Cyberpunk ? new Color(0.18f, 0.21f, 0.26f) : new Color(0.46f, 0.31f, 0.23f);
                Vector3 rp = new Vector3(ToF(rb.PosXMm), ToF(rb.PosYMm) + 0.55f, ToF(rb.PosZMm));
                float r = ToF(rb.RadiusMm);
                float h = ToF(rb.HeightMm);
                Quaternion rq = Quaternion.Euler((rb.Seed % 25) - 12f, (rb.Seed * 37) % 360f, ((rb.Seed >> 3) % 25) - 12f);
                AddBox(verts, cols, uv0, uv1, tris, rp, new Vector3(r * 1.25f, h, r * 0.95f), rCol, 0f, 0.55f, 0.2f, rq);
                AddBox(verts, cols, uv0, uv1, tris, rp + new Vector3(0.4f, 0.35f, -0.3f), new Vector3(r * 0.65f, h * 0.7f, r * 0.65f),
                    rb.DominantStyle == StructureStyle.Cyberpunk ? new Color(0.10f, 0.75f, 0.85f) : new Color(0.65f, 0.45f, 0.20f),
                    rb.DominantStyle == StructureStyle.Cyberpunk ? 0.9f : 0f, 0.4f, 0.6f, Quaternion.Euler(22f, 15f, -18f));
            }
            rubbleMesh.Clear();
            if (verts.Count > 0)
            {
                rubbleMesh.SetVertices(verts); rubbleMesh.SetColors(cols); rubbleMesh.SetUVs(0, uv0); rubbleMesh.SetUVs(1, uv1);
                rubbleMesh.SetTriangles(tris, 0); rubbleMesh.RecalculateNormals();
            }
        }

        // 4. Sync Convoys
        while (convoyVisuals.Count < World.Convoys.Count)
        {
            var uGo = new GameObject($"Convoy_{convoyVisuals.Count}");
            uGo.transform.SetParent(labRoot.transform, false);
            var body = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(body.GetComponent<Collider>());
            body.transform.SetParent(uGo.transform, false);
            body.transform.localPosition = new Vector3(0f, 0.7f, 0f);
            body.transform.localScale = new Vector3(3.4f, 1.1f, 1.8f);
            body.GetComponent<MeshRenderer>().sharedMaterial = convoyVisuals.Count == 0 ? convoyBlueMat : convoyGoldMat;
            var cab = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(cab.GetComponent<Collider>());
            cab.transform.SetParent(uGo.transform, false);
            cab.transform.localPosition = new Vector3(1.1f, 1.45f, 0f);
            cab.transform.localScale = new Vector3(1.2f, 0.8f, 1.6f);
            cab.GetComponent<MeshRenderer>().sharedMaterial = convoyVisuals.Count == 0 ? convoyBlueMat : convoyGoldMat;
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

    void SpawnEventParticles()
    {
        World.DrainEvents(evScratch);
        for (int i = 0; i < evScratch.Count; i++)
        {
            var e = evScratch[i];
            Vector3 p = new Vector3(WorldOffsetX + ToF(e.PosXMm), WorldOffsetY + ToF(e.PosYMm), WorldOffsetZ + ToF(e.PosZMm));
            if (e.Type == DestructEventType.SteamPipeBurst)
            {
                for (int k = 0; k < 5; k++)
                {
                    SpawnParticle(p + UnityEngine.Random.insideUnitSphere * 0.45f,
                        new Vector3(UnityEngine.Random.Range(-0.55f, 0.55f), UnityEngine.Random.Range(4.2f, 7.2f), UnityEngine.Random.Range(-0.55f, 0.55f)),
                        0.32f, 0.95f, fxSteamMat, false, 0.35f);
                }
            }
            else if (e.Type == DestructEventType.NeonShortCircuit)
            {
                for (int k = 0; k < 7; k++)
                {
                    SpawnParticle(p + UnityEngine.Random.insideUnitSphere * 0.35f,
                        new Vector3(UnityEngine.Random.Range(-5.5f, 5.5f), UnityEngine.Random.Range(1.5f, 6.0f), UnityEngine.Random.Range(-5.5f, 5.5f)),
                        0.18f, 0.55f, fxSparkMat, true, -0.05f);
                }
                SpawnParticle(p, new Vector3(0f, 3.0f, 0f), 0.42f, 0.90f, fxSmokeMat, false, 0.25f);
            }
            else if (e.Type == DestructEventType.ArtilleryImpact || e.Type == DestructEventType.ChunkGroundImpact)
            {
                int cnt = e.Type == DestructEventType.ChunkGroundImpact ? 4 : 3;
                for (int k = 0; k < cnt; k++)
                {
                    SpawnParticle(p + UnityEngine.Random.insideUnitSphere * 0.55f,
                        new Vector3(UnityEngine.Random.Range(-1.8f, 1.8f), UnityEngine.Random.Range(2.0f, 4.2f), UnityEngine.Random.Range(-1.8f, 1.8f)),
                        0.30f, 0.65f, fxSmokeMat, false, 0.16f);
                }
            }
        }
    }

    void SpawnParticle(Vector3 worldPos, Vector3 vel, float scale, float life, Material mat, bool grav, float growRate)
    {
        if (activeFx.Count > 120) return;
        var g = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(g.GetComponent<Collider>());
        g.transform.SetParent(labRoot.transform, false);
        g.transform.position = worldPos;
        g.transform.localScale = Vector3.one * scale;
        g.transform.rotation = UnityEngine.Random.rotation;
        g.GetComponent<MeshRenderer>().sharedMaterial = mat;
        activeFx.Add(new ActiveParticle { Go = g, Vel = vel, ExpireAt = Time.time + life, Gravity = grav, GrowRate = growRate });
    }

    void SpawnShotTracer(Vector3 hitWorld)
    {
        Vector3 startW = hitWorld + new Vector3(-28f, 24f, -32f);
        var tr = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(tr.GetComponent<Collider>());
        tr.transform.SetParent(labRoot.transform, false);
        tr.transform.position = (startW + hitWorld) * 0.5f;
        tr.transform.rotation = Quaternion.LookRotation((hitWorld - startW).normalized);
        tr.transform.localScale = new Vector3(0.28f, 0.28f, Vector3.Distance(startW, hitWorld));
        tr.GetComponent<MeshRenderer>().sharedMaterial = fxTracerMat;
        activeFx.Add(new ActiveParticle { Go = tr, Vel = Vector3.zero, ExpireAt = Time.time + 0.14f, GrowRate = 0f });
    }

    void UpdateParticles(float dt)
    {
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
            if (Mathf.Abs(p.GrowRate) > 0.01f)
            {
                float s = Mathf.Max(0.15f, p.Go.transform.localScale.x + p.GrowRate * dt);
                p.Go.transform.localScale = Vector3.one * s;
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
            orbitPitch = Mathf.Clamp(orbitPitch - d.y * 0.25f, 8f, 70f);
        }
        float scroll = mouse.scroll.ReadValue().y;
        if (Mathf.Abs(scroll) > 0.01f && !overGui)
            orbitDist = Mathf.Clamp(orbitDist - scroll * 0.03f, 16f, 85f);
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

        // Top scenario strip
        topBarRect = new Rect(12f * s, 8f * s, 1140f * s, 38f * s);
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
        GUI.color = Color.white;
        if (GUI.Button(new Rect(bx + 6f * s, 13f * s, 96f * s, 28f * s), isPaused ? "继续[P]" : "暂停[P]", btnStyle)) isPaused = !isPaused;
        if (GUI.Button(new Rect(bx + 108f * s, 13f * s, 96f * s, 28f * s), "重来[R]", btnStyle)) LoadScenario(CurrentScenario, currentSeed);
        if (GUI.Button(new Rect(bx + 210f * s, 13f * s, 116f * s, 28f * s), "退出[F12]", btnStyle)) ExitLab();

        // Right control & telemetry panel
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

        // Live structure metrics
        for (int i = 0; i < World.Structures.Count; i++)
        {
            var st = World.Structures[i];
            int pct = st.Bays.Length > 0 ? (st.CyberBayCount * 100) / st.Bays.Length : 0;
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
                "提示：切至<b>「5.自由混搭沙盘」</b>可拖动 0%↔100% 赛博/蒸汽四层实时混搭滑条与换种子验证。", smallStyle);
        }

        // Bottom bar
        GUI.color = new Color(0.05f, 0.08f, 0.12f, 0.85f);
        GUI.DrawTexture(new Rect(12f * s, Screen.height - 34f * s, 1080f * s, 26f * s), whiteTex);
        GUI.color = Color.white;
        double avgMs = stepSamples > 0 ? accumStepMs / stepSamples : lastStepMs;
        GUI.Label(new Rect(20f * s, Screen.height - 31f * s, 1060f * s, 22f * s),
            $"Stage 14 多风格局部破坏 | t={World.CurrentTick * 0.05f:0.0}s | Sim:{avgMs:0.000}ms | Hash:0x{World.LastStateHash:X12} | 左键点墙开炮 右键旋转 [Q/W/E]弹种 [1-5]场景 [F12]退出",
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
        EnsureMaterials();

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
        orbitYaw = 28f; orbitPitch = 19f; orbitDist = 30f; focusLocal = new Vector3(0f, 4.5f, 0f);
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
            if (t == 18)
            {
                // Mid-collapse shot is super dramatic? Or post-landing rubble + gap stop! Capture slightly earlier at t=18 OR capture landed! Let's capture at t=22 mid-fall/tilt OR t=95? Wait: at t=22 bridge section is visibly tilting/plunging AND gap is obvious!
            }
        }
        bool ok1Col = ok1Local && br.CollapsedCount >= 10 && sawGapStop;
        if (!ok1Col) allPassed = false;
        orbitYaw = 30f; orbitPitch = 25f; orbitDist = 42f; focusLocal = new Vector3(-2f, 3.5f, 0f);
        yield return Capture("s14_01b_cyber_bridge_collapse.png");
        jsonSb.Append($"    {{\"id\": 1, \"pass\": {(ok1Col ? "true" : "false")}, \"detail\": \"breachedLocal={ok1Local}, collapsed={br.CollapsedCount}, gapStop={sawGapStop}\"}},\n");

        // 2. Steampunk Skyscraper: local crater with exposed iron skeleton -> 2a, lower column collapse & convoy reroute -> 2b
        LoadScenario(DestructScenarioId.SteampunkSkyscraper, 14002u);
        var st2 = World.Structures[0];
        int wIdx = st2.GetBayIndex(1, 4, 0);
        World.FireArtillery(st2.Bays[wIdx].CenterXMm, st2.Bays[wIdx].CenterYMm, st2.Bays[wIdx].CenterZMm - 1800, 2900, 240, 50);
        int wIdx2 = st2.GetBayIndex(2, 6, 0);
        World.FireArtillery(st2.Bays[wIdx2].CenterXMm, st2.Bays[wIdx2].CenterYMm, st2.Bays[wIdx2].CenterZMm - 1800, 2600, 240, 50);
        for (int t = 0; t < 12; t++) { World.Step(); UpdateParticles(0.05f); SpawnEventParticles(); }
        bool ok2Local = st2.BreachedCount >= 2 && st2.CollapsedCount == 0 && st2.IntactCount > st2.Bays.Length * 0.8f;
        orbitYaw = 26f; orbitPitch = 16f; orbitDist = 33f; focusLocal = new Vector3(0f, 15.0f, -2f);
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
            World.Step(); UpdateParticles(0.05f); SpawnEventParticles();
            if (t % 3 == 0) { frameSw.Restart(); SyncAllVisuals(); yield return null; frameSw.Stop(); totalRenderSec += frameSw.Elapsed.TotalSeconds; totalFrames++; }
            foreach (var u in World.Convoys) if (u.State == ConvoyMotionState.ReroutedAroundRubble) sawReroute = true;
            if (t == 14)
            {
                orbitYaw = 38f; orbitPitch = 20f; orbitDist = 40f; focusLocal = new Vector3(0f, 12f, 0f);
                yield return Capture("s14_02b_steam_tower_collapse.png");
            }
        }
        bool ok2Col = ok2Local && st2.CollapsedCount >= 40 && World.RubbleMounds.Count >= 4 && sawReroute;
        if (!ok2Col) allPassed = false;
        jsonSb.Append($"    {{\"id\": 2, \"pass\": {(ok2Col ? "true" : "false")}, \"detail\": \"local={ok2Local}, collapsed={st2.CollapsedCount}, rubble={World.RubbleMounds.Count}, reroute={sawReroute}\"}},\n");

        // 3. Mixed 10% Cyber + 90% Steampunk Hero Tower (plus 90% Cyber wingman)
        LoadScenario(DestructScenarioId.MixedTower10Cyber90Steam, 14003u);
        var m10 = World.Structures[0];
        int hb = m10.GetBayIndex(1, 3, 0);
        World.FireArtillery(m10.Bays[hb].CenterXMm, m10.Bays[hb].CenterYMm, m10.Bays[hb].CenterZMm - 1800, 2900, 240, 50);
        for (int t = 0; t < 14; t++) { World.Step(); UpdateParticles(0.05f); SpawnEventParticles(); }
        bool ok3 = m10.MacroSilhouetteStyle == StructureStyle.Steampunk && m10.CyberPropCount >= 4 && m10.BreachedCount >= 1 && m10.CollapsedCount == 0;
        if (!ok3) allPassed = false;
        orbitYaw = 20f; orbitPitch = 16f; orbitDist = 44f; focusLocal = new Vector3(2f, 14.5f, -1.5f);
        yield return Capture("s14_03_mix10cyber_90steam.png");
        jsonSb.Append($"    {{\"id\": 3, \"pass\": {(ok3 ? "true" : "false")}, \"detail\": \"steamBays={m10.SteamBayCount}, cyberRetrofits={m10.CyberPropCount}, breached={m10.BreachedCount}\"}},\n");

        // 4. 50/50 Mixed Bridge & Tower
        LoadScenario(DestructScenarioId.Mixed50BridgeAndTower, 14004u);
        var br4 = World.Structures[0];
        var tw4 = World.Structures[1];
        int b4d = br4.GetBayIndex(6, 2, 0);
        World.FireArtillery(br4.Bays[b4d].CenterXMm, br4.Bays[b4d].CenterYMm, br4.Bays[b4d].CenterZMm, 2600, 250, 40);
        for (int t = 0; t < 16; t++) { World.Step(); UpdateParticles(0.05f); SpawnEventParticles(); }
        bool ok4 = tw4.CyberBayCount > 20 && tw4.SteamBayCount > 20 && br4.BreachedCount >= 1;
        if (!ok4) allPassed = false;
        orbitYaw = 28f; orbitPitch = 22f; orbitDist = 46f; focusLocal = new Vector3(6f, 9f, -5f);
        yield return Capture("s14_04_mix50_bridge_tower.png");
        jsonSb.Append($"    {{\"id\": 4, \"pass\": {(ok4 ? "true" : "false")}, \"detail\": \"twCyber={tw4.CyberBayCount}, twSteam={tw4.SteamBayCount}, brBreach={br4.BreachedCount}\"}},\n");

        // 5. Free Blend Sandbox at 20% Cyber + 80% Steam
        sandboxCyberMixPct = 20;
        sandboxArch = StructureArchetype.Bridge;
        LoadScenario(DestructScenarioId.FreeBlendSandbox, 14005u);
        var st5 = World.Structures[0];
        bool ok5 = st5.CyberMixPermille == 200 && st5.Bays.Length > 40;
        if (!ok5) allPassed = false;
        orbitYaw = 34f; orbitPitch = 20f; orbitDist = 35f;
        yield return Capture("s14_05_sandbox_ui.png");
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
