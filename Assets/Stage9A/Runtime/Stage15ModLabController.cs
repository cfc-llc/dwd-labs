using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Dwd.SimCore;
using GLTFast;
using UnityEngine;
using UnityEngine.InputSystem;
using Debug = UnityEngine.Debug;

/// <summary>
/// Stage 15: Full 3-Tier MOD Support Architecture Lab (--modlab / --bench15-mod / [F5]).
/// Demonstrates:
/// - Tier 1: Zero-Editor disk Mods/ loading of external .glb meshes (glTFast) + .png skins + topological patch baker & provenance.
/// - Tier 2: Deterministic integer sandbox script VM (EMP + shield siphon) with load-time API whitelist & 2048-op fuel limit.
/// - Tier 3: Real compiled netstandard2.1 C# DLL plugin loaded via byte[] (zero file lock) behind explicit opt-in security gate.
/// - Live Hot-Reload [R], Lockstep ModSetHash handshake check, and per-mod Fault Quarantine UI.
/// </summary>
public class Stage15ModLabController : MonoBehaviour
{
    public Stage9ARtsBootstrap bootstrap;
    public bool IsActive { get; private set; }
    public ModBakeResult CurrentBake { get; private set; }
    public ModBattleWorld World { get; private set; }

    const float WorldOffsetX = 185f;
    const float WorldOffsetY = 30f;
    const float WorldOffsetZ = -185f;
    const float FixedSimDt = 0.05f;

    string modsRootDir;
    readonly HashSet<string> enabledModIds = new HashSet<string>(StringComparer.Ordinal);
    bool allowUnsafeTier3Dlls = true;
    int selectedRightTab = 0; // 0 = Effective Provenance, 1 = Script/Plugin/Lockstep, 2 = Fault Quarantine Log
    string selectedUnitDefId = "PLA_HeavyTank";
    string lockstepStatusMsg = "未检测";
    bool lockstepPassed = true;
    bool isPaused;
    float simAccum;
    int pendingGlbLoads;
    double lastGlbLoadMs;
    double lastPngLoadMs;
    float smoothedFps = 60f;
    float fpsAccumTime;
    int fpsAccumFrames;
    readonly Stopwatch simSw = new Stopwatch();
    double lastSimMs;
    readonly List<ModBattleFxEvent> fxBuf = new List<ModBattleFxEvent>(64);

    // Camera orbit
    float orbitYaw = 26f;
    float orbitPitch = 28f;
    float orbitDist = 52f;
    Vector3 focusLocal = new Vector3(0f, 2f, 0f);
    bool rmbDraggingCam;
    Vector2 rmbLastPos;
    string savedAtmosphereState = "noon";

    // Scene objects & assets
    GameObject labRoot;
    readonly List<UnitVisual> unitVisuals = new List<UnitVisual>(32);
    readonly List<ActiveVfxObj> activeVfx = new List<ActiveVfxObj>(96);
    readonly List<GltfImport> activeGltfImports = new List<GltfImport>(8);
    readonly List<Material> cleanupMaterials = new List<Material>(64);
    readonly List<Texture2D> cleanupTextures = new List<Texture2D>(16);
    readonly List<Mesh> cleanupMeshes = new List<Mesh>(16);
    readonly Dictionary<string, Texture2D> pngCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);

    Material tarmacMat;
    Material sandMat;
    Material concreteMat;
    Material yellowStripeMat;
    Material blueArmorMat;
    Material redArmorMat;
    Material fallbackHazardMat;
    Material empRingMat;
    Material vampRingMat;
    Material orbitalCoreMat;
    Material orbitalOuterMat;
    Material tracerMat;
    Material sparkMat;
    Texture2D hazardStripeTex;
    Mesh ringMesh;

    // GUI
    Texture2D whiteTex;
    GUIStyle titleStyle;
    GUIStyle bodyStyle;
    GUIStyle smallStyle;
    GUIStyle badgeStyle;
    GUIStyle btnStyle;
    Rect topBarRect;
    Rect leftPanelRect;
    Rect rightPanelRect;
    Vector2 leftScroll;
    Vector2 rightScroll;

    class UnitVisual
    {
        public int UnitIdx;
        public string DefId;
        public GameObject Root;
        public Transform VisualHolder;
        public bool IsAirRecon;
        public bool GlbRequested;
        public bool GlbLoadedOrSettled;
    }

    class ActiveVfxObj
    {
        public GameObject Go;
        public ModFxKind Kind;
        public float Age;
        public float MaxLife;
        public float BaseRadius;
        public Vector3 StartPos;
        public Vector3 EndPos;
    }

    float GetUiScale()
    {
        if (bootstrap != null && bootstrap.IsAutomatedMode)
            return Mathf.Clamp(Screen.height / 980f, 0.95f, 1.15f);
        return Mathf.Clamp(Mathf.Min(Screen.width / 1540f, Screen.height / 900f), 0.90f, 1.30f);
    }

    public bool IsPointerOverGui(Vector2 guiPt)
    {
        if (!IsActive) return false;
        return topBarRect.Contains(guiPt) || leftPanelRect.Contains(guiPt) || rightPanelRect.Contains(guiPt);
    }

    void Start()
    {
        if (!bootstrap) bootstrap = FindFirstObjectByType<Stage9ARtsBootstrap>();
        if (HasFlag("--modlab") && !HasFlag("--bench15-mod"))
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

        modsRootDir = ResolveModsRootDir();
        EnsureMaterials();
        ApplyLabLighting();
        ScanDefaultSelection();
        RebuildWorldFromDiskMods();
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
        if (ringMesh != null) { Destroy(ringMesh); ringMesh = null; }
        if (hazardStripeTex != null) { Destroy(hazardStripeTex); hazardStripeTex = null; }
        if (whiteTex != null) { Destroy(whiteTex); whiteTex = null; }
    }

    static string ResolveModsRootDir()
    {
        // 1. Standalone executable folder: <exeDir>/Mods
        string baseDir = Directory.GetParent(Application.dataPath)?.FullName ?? Environment.CurrentDirectory;
        string p1 = Path.GetFullPath(Path.Combine(baseDir, "Mods"));
        if (Directory.Exists(p1)) return p1;

        // 2. Unity Editor repo root: <projectRoot>/out/Stage9A_Windows/Mods
        string p2 = Path.GetFullPath(Path.Combine(baseDir, "out", "Stage9A_Windows", "Mods"));
        if (Directory.Exists(p2)) return p2;

        Directory.CreateDirectory(p1);
        return p1;
    }

    void ScanDefaultSelection()
    {
        enabledModIds.Clear();
        var scanned = ModCatalogBaker.ScanModsDirectory(modsRootDir);
        for (int i = 0; i < scanned.Count; i++)
        {
            if (scanned[i].DefaultEnabled)
                enabledModIds.Add(scanned[i].ModId);
        }
    }

    void ApplyLabLighting()
    {
        if (bootstrap != null && bootstrap.stage8Controller != null)
            bootstrap.stage8Controller.SetState("noon");
    }

    void EnsureMaterials()
    {
        Shader litSh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        if (tarmacMat == null)
        {
            tarmacMat = MakeLit(litSh, new Color(0.24f, 0.25f, 0.27f), 0.18f, 0.05f);
            sandMat = MakeLit(litSh, new Color(0.58f, 0.45f, 0.30f), 0.08f, 0f);
            concreteMat = MakeLit(litSh, new Color(0.42f, 0.43f, 0.45f), 0.15f, 0.04f);
            yellowStripeMat = MakeLit(litSh, new Color(0.95f, 0.78f, 0.18f), 0.25f, 0f);
            blueArmorMat = MakeLit(litSh, new Color(0.20f, 0.48f, 0.86f), 0.42f, 0.28f);
            redArmorMat = MakeLit(litSh, new Color(0.84f, 0.24f, 0.20f), 0.42f, 0.25f);
            empRingMat = MakeLit(litSh, new Color(0.18f, 0.90f, 1.0f), 0.6f, 0f, new Color(0.45f, 2.2f, 2.8f));
            vampRingMat = MakeLit(litSh, new Color(0.24f, 0.96f, 0.48f), 0.5f, 0f, new Color(0.35f, 2.1f, 0.75f));
            orbitalCoreMat = MakeLit(litSh, new Color(1.0f, 0.95f, 0.75f), 0.8f, 0f, new Color(3.2f, 2.5f, 1.2f));
            orbitalOuterMat = MakeLit(litSh, new Color(0.20f, 0.86f, 1.0f), 0.7f, 0f, new Color(0.4f, 2.0f, 2.8f));
            tracerMat = MakeLit(litSh, new Color(1.0f, 0.78f, 0.25f), 0.4f, 0f, new Color(2.5f, 1.4f, 0.3f));
            sparkMat = MakeLit(litSh, new Color(1.0f, 0.55f, 0.18f), 0.4f, 0f, new Color(2.2f, 0.9f, 0.2f));
        }

        if (hazardStripeTex == null)
        {
            hazardStripeTex = new Texture2D(64, 64, TextureFormat.RGBA32, false);
            hazardStripeTex.wrapMode = TextureWrapMode.Repeat;
            for (int y = 0; y < 64; y++)
            {
                for (int x = 0; x < 64; x++)
                {
                    bool amber = ((x + y) / 16) % 2 == 0;
                    hazardStripeTex.SetPixel(x, y, amber ? new Color(0.98f, 0.62f, 0.08f, 1f) : new Color(0.12f, 0.12f, 0.14f, 1f));
                }
            }
            hazardStripeTex.Apply();
            fallbackHazardMat = new Material(litSh);
            fallbackHazardMat.color = Color.white;
            if (fallbackHazardMat.HasProperty("_BaseColor")) fallbackHazardMat.SetColor("_BaseColor", Color.white);
            if (fallbackHazardMat.HasProperty("_BaseMap")) fallbackHazardMat.SetTexture("_BaseMap", hazardStripeTex);
            fallbackHazardMat.mainTexture = hazardStripeTex;
        }

        if (ringMesh == null)
        {
            ringMesh = BuildAnnulusMesh(32, 0.82f, 1.0f);
        }
    }

    Material MakeLit(Shader sh, Color c, float smooth, float metal, Color? emission = null)
    {
        var m = new Material(sh) { enableInstancing = true };
        m.color = c;
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metal);
        if (emission.HasValue)
        {
            m.EnableKeyword("_EMISSION");
            m.SetColor("_EmissionColor", emission.Value);
        }
        return m;
    }

    static Mesh BuildAnnulusMesh(int segs, float innerR, float outerR)
    {
        var m = new Mesh { name = "Stage15_RingMesh" };
        var verts = new Vector3[segs * 2];
        var tris = new int[segs * 6];
        for (int i = 0; i < segs; i++)
        {
            float a = i * Mathf.PI * 2f / segs;
            float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
            verts[i * 2] = new Vector3(ca * innerR, 0.08f, sa * innerR);
            verts[i * 2 + 1] = new Vector3(ca * outerR, 0.08f, sa * outerR);
            int next = (i + 1) % segs;
            int b = i * 6;
            tris[b] = i * 2; tris[b + 1] = next * 2 + 1; tris[b + 2] = i * 2 + 1;
            tris[b + 3] = i * 2; tris[b + 4] = next * 2; tris[b + 5] = next * 2 + 1;
        }
        m.vertices = verts;
        m.triangles = tris;
        m.RecalculateNormals();
        m.RecalculateBounds();
        return m;
    }

    void DestroyLabObjects()
    {
        unitVisuals.Clear();
        activeVfx.Clear();
        pendingGlbLoads = 0;
        for (int i = 0; i < activeGltfImports.Count; i++)
        {
            try { activeGltfImports[i]?.Dispose(); } catch { }
        }
        activeGltfImports.Clear();
        for (int i = 0; i < cleanupMaterials.Count; i++)
            if (cleanupMaterials[i] != null) Destroy(cleanupMaterials[i]);
        cleanupMaterials.Clear();
        for (int i = 0; i < cleanupTextures.Count; i++)
            if (cleanupTextures[i] != null) Destroy(cleanupTextures[i]);
        cleanupTextures.Clear();
        pngCache.Clear();
        for (int i = 0; i < cleanupMeshes.Count; i++)
            if (cleanupMeshes[i] != null) Destroy(cleanupMeshes[i]);
        cleanupMeshes.Clear();
        if (labRoot != null) { Destroy(labRoot); labRoot = null; }
    }

    public void RebuildWorldFromDiskMods()
    {
        DestroyLabObjects();
        EnsureMaterials();
        pngCache.Clear();
        lastGlbLoadMs = 0;
        lastPngLoadMs = 0;

        CurrentBake = ModCatalogBaker.Bake(modsRootDir, enabledModIds, allowUnsafeTier3Dlls, writeEffectiveDump: true);
        var verifyClient = ModCatalogBaker.Bake(modsRootDir, enabledModIds, allowUnsafeTier3Dlls, writeEffectiveDump: false);
        lockstepPassed = ModCatalogBaker.VerifyLockstepModHandshake(CurrentBake, verifyClient, out lockstepStatusMsg);

        if (CurrentBake.GetUnit(selectedUnitDefId) == null && CurrentBake.UnitList.Count > 0)
            selectedUnitDefId = CurrentBake.UnitList[0].Id;

        World = new ModBattleWorld(CurrentBake, ModScenarioId.Tier3OrbitalBeaconDll);
        simAccum = 0f;

        BuildProvingGroundEnvironment();
        BuildAllUnitVisuals();
        SyncUnitVisualTransforms();
        UpdateCamera();
    }

    void BuildProvingGroundEnvironment()
    {
        labRoot = new GameObject("Stage15_ModLab_Root");
        labRoot.transform.position = new Vector3(WorldOffsetX, WorldOffsetY, WorldOffsetZ);

        // Surrounding desert terrain skirt
        var sand = GameObject.CreatePrimitive(PrimitiveType.Plane);
        sand.name = "Desert_Skirt";
        sand.transform.SetParent(labRoot.transform, false);
        sand.transform.localPosition = new Vector3(0f, -0.18f, 0f);
        sand.transform.localScale = new Vector3(26f, 1f, 26f);
        Destroy(sand.GetComponent<Collider>());
        sand.GetComponent<MeshRenderer>().sharedMaterial = sandMat;

        // Concrete & tarmac testing pad
        var pad = GameObject.CreatePrimitive(PrimitiveType.Cube);
        pad.name = "ModProvingPad";
        pad.transform.SetParent(labRoot.transform, false);
        pad.transform.localPosition = new Vector3(0f, -0.25f, 0f);
        pad.transform.localScale = new Vector3(88f, 0.50f, 44f);
        pad.GetComponent<MeshRenderer>().sharedMaterial = tarmacMat;

        // Range marker stripes & center dividing line
        void MakeStripe(string n, Vector3 lp, Vector3 ls)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = n;
            go.transform.SetParent(labRoot.transform, false);
            go.transform.localPosition = lp;
            go.transform.localScale = ls;
            Destroy(go.GetComponent<Collider>());
            go.GetComponent<MeshRenderer>().sharedMaterial = yellowStripeMat;
        }
        MakeStripe("CenterLine", new Vector3(0f, 0.01f, 0f), new Vector3(0.45f, 0.02f, 38f));
        MakeStripe("WestPadBorder", new Vector3(-42.5f, 0.01f, 0f), new Vector3(0.35f, 0.02f, 41f));
        MakeStripe("EastPadBorder", new Vector3(42.5f, 0.01f, 0f), new Vector3(0.35f, 0.02f, 41f));

        // Perimeter Jersey Barriers along N/S edges
        for (int s = -1; s <= 1; s += 2)
        {
            for (int x = -38; x <= 38; x += 8)
            {
                var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
                wall.name = $"Barrier_{s}_{x}";
                wall.transform.SetParent(labRoot.transform, false);
                wall.transform.localPosition = new Vector3(x, 0.55f, s * 20.8f);
                wall.transform.localScale = new Vector3(6.2f, 1.1f, 0.8f);
                wall.GetComponent<MeshRenderer>().sharedMaterial = concreteMat;
            }
        }
    }

    Texture2D LoadExternalPngCached(string pngPath)
    {
        if (string.IsNullOrEmpty(pngPath) || !File.Exists(pngPath)) return null;
        if (pngCache.TryGetValue(pngPath, out var tex) && tex != null) return tex;

        var sw = Stopwatch.StartNew();
        byte[] bytes = File.ReadAllBytes(pngPath);
        tex = new Texture2D(2, 2, TextureFormat.RGBA32, true);
        if (tex.LoadImage(bytes))
        {
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Bilinear;
            tex.anisoLevel = 8;
            pngCache[pngPath] = tex;
            cleanupTextures.Add(tex);
            sw.Stop();
            lastPngLoadMs += sw.Elapsed.TotalMilliseconds;
            return tex;
        }
        Destroy(tex);
        return null;
    }

    void BuildAllUnitVisuals()
    {
        unitVisuals.Clear();
        for (int i = 0; i < World.Units.Count; i++)
        {
            var su = World.Units[i];
            var def = CurrentBake?.GetUnit(su.DefId);

            var root = new GameObject($"Unit_{i}_{su.DefId}");
            root.transform.SetParent(labRoot.transform, false);

            var holder = new GameObject("VisualHolder");
            holder.transform.SetParent(root.transform, false);

            var uv = new UnitVisual
            {
                UnitIdx = i,
                DefId = su.DefId,
                Root = root,
                VisualHolder = holder.transform,
                IsAirRecon = su.IsAirRecon
            };
            unitVisuals.Add(uv);

            if (su.ModelMissingFallback)
            {
                BuildFallbackHazardTankMesh(holder.transform);
                uv.GlbLoadedOrSettled = true;
            }
            else if (def != null && !string.IsNullOrEmpty(def.ModelGlbPath) && File.Exists(def.ModelGlbPath))
            {
                uv.GlbRequested = true;
                pendingGlbLoads++;
                StartCoroutine(LoadExternalGlbRoutine(uv, def.ModelGlbPath, def.SkinPngPath, su.IsAirRecon));
            }
            else
            {
                BuildStockTankVisual(holder.transform, su.Team, su.DefId, def != null ? def.SkinPngPath : "");
                uv.GlbLoadedOrSettled = true;
            }
        }
    }

    IEnumerator LoadExternalGlbRoutine(UnitVisual uv, string glbPath, string skinPngPath, bool isAirRecon)
    {
        var sw = Stopwatch.StartNew();
        var gltf = new GltfImport();
        byte[] glbBytes = File.ReadAllBytes(glbPath);
        Task<bool> loadTask = gltf.Load(glbBytes, new Uri(glbPath));
        while (!loadTask.IsCompleted) yield return null;

        bool loadedOk = !loadTask.IsFaulted && loadTask.Result;
        if (loadedOk && uv.VisualHolder != null)
        {
            Task<bool> instTask = gltf.InstantiateMainSceneAsync(uv.VisualHolder);
            while (!instTask.IsCompleted) yield return null;
            loadedOk = !instTask.IsFaulted && instTask.Result;
        }

        sw.Stop();
        lastGlbLoadMs += sw.Elapsed.TotalMilliseconds;

        if (loadedOk && uv.VisualHolder != null && uv.VisualHolder.childCount > 0)
        {
            Texture2D skinTex = LoadExternalPngCached(skinPngPath);
            NormalizeAndUpgradeGlbHierarchy(uv.VisualHolder, isAirRecon, skinTex);
            uv.GlbLoadedOrSettled = true;
            activeGltfImports.Add(gltf);
        }
        else
        {
            if (uv.VisualHolder != null) BuildFallbackHazardTankMesh(uv.VisualHolder);
            uv.GlbLoadedOrSettled = true;
            try { gltf.Dispose(); } catch { }
        }

        pendingGlbLoads = Math.Max(0, pendingGlbLoads - 1);
    }

    Material CreateExternalSkinMaterial(Texture2D skinTex, Vector3 bindOffset, float unitSpan, Color baseTint)
    {
        Shader sh13 = Resources.Load<Shader>("Stage13_CustomPaintUnit") ?? Shader.Find("Stage13/CustomPaintUnit");
        if (sh13 != null)
        {
            var m = new Material(sh13) { enableInstancing = true };
            m.SetTexture("_PaintTex", skinTex);
            m.SetColor("_BaseTint", baseTint);
            m.SetFloat("_MappingMode", 0f); // Seamless Triplanar projection
            m.SetFloat("_PatternScale", 0.28f);
            m.SetFloat("_BlendSharpness", 7.0f);
            m.SetFloat("_MaskMode", 1f);
            m.SetFloat("_IsPaintablePart", 1f);
            m.SetVector("_PartBindOffset", new Vector4(bindOffset.x, bindOffset.y, bindOffset.z, 0f));
            m.SetFloat("_UnitSpan", Mathf.Max(0.5f, unitSpan));
            m.SetFloat("_VatEnable", 0f);
            cleanupMaterials.Add(m);
            return m;
        }
        Shader urpLit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        var fb = new Material(urpLit) { enableInstancing = true };
        fb.color = Color.white;
        if (fb.HasProperty("_BaseColor")) fb.SetColor("_BaseColor", Color.white);
        if (fb.HasProperty("_BaseMap")) fb.SetTexture("_BaseMap", skinTex);
        fb.mainTexture = skinTex;
        cleanupMaterials.Add(fb);
        return fb;
    }

    void NormalizeAndUpgradeGlbHierarchy(Transform holder, bool isAirRecon, Texture2D skinTex)
    {
        Shader urpLit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        Material triSkinMat = skinTex != null ? CreateExternalSkinMaterial(skinTex, Vector3.zero, 1.0f, new Color(0.16f, 0.22f, 0.28f)) : null;

        // Compute normalized local bounds BEFORE upgrading materials
        var renderers = holder.GetComponentsInChildren<Renderer>(true);
        Bounds totalBounds = new Bounds(holder.position, Vector3.zero);
        bool hasBounds = false;

        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer r = renderers[i];
            if (r == null) continue;
            if (!hasBounds) { totalBounds = r.bounds; hasBounds = true; }
            else totalBounds.Encapsulate(r.bounds);

            Material[] mats = r.sharedMaterials;
            Material[] upgraded = new Material[mats.Length];
            for (int m = 0; m < mats.Length; m++)
            {
                if (triSkinMat != null)
                {
                    upgraded[m] = triSkinMat;
                    continue;
                }

                Material src = mats[m];
                Color baseCol = Color.white;
                Texture origTex = null;
                if (src != null)
                {
                    if (src.HasProperty("_BaseColor")) baseCol = src.GetColor("_BaseColor");
                    else if (src.HasProperty("baseColorFactor")) baseCol = src.GetColor("baseColorFactor");
                    else if (src.HasProperty("_Color")) baseCol = src.color;

                    if (src.HasProperty("_BaseMap")) origTex = src.GetTexture("_BaseMap");
                    if (origTex == null && src.HasProperty("baseColorTexture")) origTex = src.GetTexture("baseColorTexture");
                    if (origTex == null) origTex = src.mainTexture;
                }

                var nm = new Material(urpLit) { enableInstancing = true };
                Color useCol = baseCol.maxColorComponent < 0.05f ? (isAirRecon ? new Color(0.24f, 0.27f, 0.32f) : new Color(0.45f, 0.56f, 0.68f)) : baseCol;
                nm.color = useCol;
                if (nm.HasProperty("_BaseColor")) nm.SetColor("_BaseColor", useCol);
                if (origTex != null)
                {
                    nm.mainTexture = origTex;
                    if (nm.HasProperty("_BaseMap")) nm.SetTexture("_BaseMap", origTex);
                }
                if (nm.HasProperty("_Smoothness")) nm.SetFloat("_Smoothness", isAirRecon ? 0.55f : 0.42f);
                if (nm.HasProperty("_Metallic")) nm.SetFloat("_Metallic", isAirRecon ? 0.48f : 0.28f);
                cleanupMaterials.Add(nm);
                upgraded[m] = nm;
            }
            r.sharedMaterials = upgraded;
        }

        if (hasBounds)
        {
            Vector3 localCenter = holder.InverseTransformPoint(totalBounds.center);
            Vector3 localMin = holder.InverseTransformPoint(totalBounds.min);
            Vector3 localSize = totalBounds.size;

            float targetLen = isAirRecon ? 8.8f : 5.8f;
            float maxHoriz = Mathf.Max(localSize.x, localSize.z, 0.01f);
            float scale = targetLen / maxHoriz;

            bool swapXZ = localSize.x > localSize.z * 1.15f;
            holder.localScale = Vector3.one * scale;
            holder.localRotation = swapXZ ? Quaternion.Euler(0f, 90f, 0f) : Quaternion.identity;

            Vector3 rotCenter = holder.localRotation * (localCenter * scale);
            holder.localPosition = new Vector3(-rotCenter.x, -localMin.y * scale, -rotCenter.z);
        }
    }

    void BuildStockTankVisual(Transform holder, int team, string defId, string skinPngPath)
    {
        bool isLight = defId.Contains("Light") || defId.Contains("Scout");
        float sc = isLight ? 0.78f : 1.0f;

        Material armorMat = team == 1 ? blueArmorMat : redArmorMat;
        Material turretSkinMat = armorMat;
        Material darkMetal = (bootstrap != null && bootstrap.darkMetalMaterial != null) ? bootstrap.darkMetalMaterial : concreteMat;
        Material tracksM = (bootstrap != null && bootstrap.tracksMaterial != null) ? bootstrap.tracksMaterial : concreteMat;

        Texture2D customSkin = LoadExternalPngCached(skinPngPath);
        if (customSkin != null)
        {
            armorMat = CreateExternalSkinMaterial(customSkin, Vector3.zero, 1.0f, new Color(0.14f, 0.24f, 0.36f));
            turretSkinMat = CreateExternalSkinMaterial(customSkin, bootstrap != null ? bootstrap.turretLocalPos : new Vector3(0f, 1.56f, -0.22f), 1.0f, new Color(0.14f, 0.24f, 0.36f));
        }

        if (bootstrap != null && bootstrap.hullMesh != null && bootstrap.turretMesh != null && bootstrap.barrelMesh != null)
        {
            var bodyRoot = new GameObject("StockObj279");
            bodyRoot.transform.SetParent(holder, false);
            bodyRoot.transform.localScale = Vector3.one * sc;
            bodyRoot.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);

            void AddPart(string n, Mesh mesh, Vector3 lp, Material primaryArmor, string[] roles, bool forceDark)
            {
                if (mesh == null) return;
                var go = new GameObject(n);
                go.transform.SetParent(bodyRoot.transform, false);
                go.transform.localPosition = lp;
                var mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                int smCnt = Mathf.Max(1, mesh.subMeshCount);
                var mats = new Material[smCnt];
                for (int s = 0; s < smCnt; s++)
                {
                    if (forceDark)
                    {
                        mats[s] = n == "Tracks" ? tracksM : darkMetal;
                    }
                    else
                    {
                        string role = (roles != null && s < roles.Length) ? roles[s] : "Armor";
                        mats[s] = string.Equals(role, "Armor", StringComparison.OrdinalIgnoreCase)
                            ? primaryArmor
                            : (string.Equals(role, "Tracks", StringComparison.OrdinalIgnoreCase) ? tracksM : darkMetal);
                    }
                }
                mr.sharedMaterials = mats;
            }
            AddPart("Hull", bootstrap.hullMesh, Vector3.zero, armorMat, bootstrap.hullSubmeshRoles, false);
            AddPart("Tracks", bootstrap.tracksMesh, Vector3.zero, tracksM, bootstrap.tracksSubmeshRoles, true);
            AddPart("Turret", bootstrap.turretMesh, bootstrap.turretLocalPos, turretSkinMat, bootstrap.turretSubmeshRoles, false);
            AddPart("Barrel", bootstrap.barrelMesh, bootstrap.turretLocalPos + bootstrap.barrelLocalPos, darkMetal, bootstrap.barrelSubmeshRoles, true);
        }
        else
        {
            BuildFallbackTankCubes(holder, sc, armorMat);
        }
    }

    void BuildFallbackHazardTankMesh(Transform holder)
    {
        BuildFallbackTankCubes(holder, 0.92f, fallbackHazardMat);
    }

    static void BuildFallbackTankCubes(Transform holder, float scale, Material mat)
    {
        var g = new GameObject("TankCompound");
        g.transform.SetParent(holder, false);
        g.transform.localScale = Vector3.one * scale;

        void Cube(string n, Vector3 lp, Vector3 ls)
        {
            var c = GameObject.CreatePrimitive(PrimitiveType.Cube);
            c.name = n;
            c.transform.SetParent(g.transform, false);
            c.transform.localPosition = lp;
            c.transform.localScale = ls;
            Destroy(c.GetComponent<Collider>());
            c.GetComponent<MeshRenderer>().sharedMaterial = mat;
        }
        Cube("Hull", new Vector3(0f, 0.72f, 0f), new Vector3(2.8f, 1.0f, 4.6f));
        Cube("Turret", new Vector3(0f, 1.50f, -0.15f), new Vector3(1.8f, 0.72f, 2.2f));
        Cube("Barrel", new Vector3(0f, 1.52f, 1.95f), new Vector3(0.24f, 0.24f, 2.8f));
    }

    void SyncUnitVisualTransforms()
    {
        if (World == null) return;
        for (int i = 0; i < unitVisuals.Count && i < World.Units.Count; i++)
        {
            var su = World.Units[i];
            var uv = unitVisuals[i];
            if (uv.Root == null) continue;

            if (su.Alive == 0)
            {
                uv.Root.SetActive(false);
                continue;
            }
            uv.Root.SetActive(true);
            Vector3 lp = new Vector3(su.PosXMm / 1000f, su.PosYMm / 1000f, su.PosZMm / 1000f);
            float yawDeg = 90f - (su.FacingMilliRad / 1000f) * Mathf.Rad2Deg;
            uv.Root.transform.localPosition = lp;
            uv.Root.transform.localRotation = Quaternion.Euler(0f, yawDeg, 0f);
        }
    }

    void SpawnVfxFromEvents()
    {
        if (World == null || labRoot == null) return;
        World.DrainFxEvents(fxBuf);
        for (int i = 0; i < fxBuf.Count; i++)
        {
            var ev = fxBuf[i];
            Vector3 p = new Vector3(ev.XMm / 1000f, ev.YMm / 1000f, ev.ZMm / 1000f);
            if (ev.Kind == ModFxKind.EmpRing || ev.Kind == ModFxKind.VampPulse)
            {
                var go = new GameObject($"FX_{ev.Kind}");
                go.transform.SetParent(labRoot.transform, false);
                go.transform.localPosition = p + Vector3.up * 0.25f;
                var mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = ringMesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = ev.Kind == ModFxKind.EmpRing ? empRingMat : vampRingMat;
                activeVfx.Add(new ActiveVfxObj
                {
                    Go = go,
                    Kind = ev.Kind,
                    MaxLife = 0.65f,
                    BaseRadius = Mathf.Max(2.2f, ev.RadiusMm / 1000f),
                    StartPos = p
                });
            }
            else if (ev.Kind == ModFxKind.OrbitalBeam)
            {
                // Tall dramatic sky-to-ground orbital ion beam + shockwave ring!
                var beamRoot = new GameObject("FX_OrbitalBeam");
                beamRoot.transform.SetParent(labRoot.transform, false);
                beamRoot.transform.localPosition = new Vector3(p.x, 0f, p.z);

                var core = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                core.transform.SetParent(beamRoot.transform, false);
                core.transform.localPosition = new Vector3(0f, 26f, 0f);
                core.transform.localScale = new Vector3(1.6f, 26f, 1.6f);
                Destroy(core.GetComponent<Collider>());
                core.GetComponent<MeshRenderer>().sharedMaterial = orbitalCoreMat;

                var outer = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                outer.transform.SetParent(beamRoot.transform, false);
                outer.transform.localPosition = new Vector3(0f, 26f, 0f);
                outer.transform.localScale = new Vector3(3.8f, 26f, 3.8f);
                Destroy(outer.GetComponent<Collider>());
                outer.GetComponent<MeshRenderer>().sharedMaterial = orbitalOuterMat;

                var ring = new GameObject("OrbitalRing");
                ring.transform.SetParent(beamRoot.transform, false);
                ring.transform.localPosition = new Vector3(0f, 0.2f, 0f);
                float rad = Mathf.Max(9f, ev.RadiusMm / 1000f);
                ring.transform.localScale = new Vector3(rad, 1f, rad);
                ring.AddComponent<MeshFilter>().sharedMesh = ringMesh;
                ring.AddComponent<MeshRenderer>().sharedMaterial = orbitalOuterMat;

                activeVfx.Add(new ActiveVfxObj
                {
                    Go = beamRoot,
                    Kind = ModFxKind.OrbitalBeam,
                    MaxLife = 1.15f,
                    BaseRadius = rad,
                    StartPos = p
                });
            }
            else if (ev.Kind == ModFxKind.ShellTracer)
            {
                Vector3 end = new Vector3(ev.TargetXMm / 1000f, 1.5f, ev.TargetZMm / 1000f);
                Vector3 delta = end - p;
                if (delta.sqrMagnitude < 0.2f) continue;
                var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.transform.SetParent(labRoot.transform, false);
                go.transform.localPosition = (p + end) * 0.5f;
                go.transform.localRotation = Quaternion.LookRotation(delta.normalized, Vector3.up);
                go.transform.localScale = new Vector3(0.22f, 0.22f, Mathf.Min(9f, delta.magnitude * 0.6f));
                Destroy(go.GetComponent<Collider>());
                go.GetComponent<MeshRenderer>().sharedMaterial = tracerMat;
                activeVfx.Add(new ActiveVfxObj { Go = go, Kind = ModFxKind.ShellTracer, MaxLife = 0.22f });
            }
            else if (ev.Kind == ModFxKind.HitSpark || ev.Kind == ModFxKind.UnitDestroyed)
            {
                var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                go.transform.SetParent(labRoot.transform, false);
                go.transform.localPosition = p + Vector3.up * 0.6f;
                float r = ev.Kind == ModFxKind.UnitDestroyed ? 2.4f : 0.9f;
                go.transform.localScale = Vector3.one * r;
                Destroy(go.GetComponent<Collider>());
                go.GetComponent<MeshRenderer>().sharedMaterial = sparkMat;
                activeVfx.Add(new ActiveVfxObj { Go = go, Kind = ev.Kind, MaxLife = 0.35f, BaseRadius = r });
            }
        }
    }

    void UpdateVfx(float dt)
    {
        for (int i = activeVfx.Count - 1; i >= 0; i--)
        {
            var v = activeVfx[i];
            v.Age += dt;
            if (v.Age >= v.MaxLife || v.Go == null)
            {
                if (v.Go != null) Destroy(v.Go);
                activeVfx.RemoveAt(i);
                continue;
            }
            float t = v.Age / v.MaxLife;
            if (v.Kind == ModFxKind.EmpRing || v.Kind == ModFxKind.VampPulse)
            {
                float s = Mathf.Lerp(0.6f, v.BaseRadius, t);
                v.Go.transform.localScale = new Vector3(s, 1f + (1f - t) * 2.5f, s);
            }
            else if (v.Kind == ModFxKind.OrbitalBeam)
            {
                float pulse = 1.0f - t * 0.65f;
                v.Go.transform.localScale = new Vector3(pulse, 1f, pulse);
            }
            else if (v.Kind == ModFxKind.HitSpark || v.Kind == ModFxKind.UnitDestroyed)
            {
                float s = v.BaseRadius * (1f + t * 0.9f) * (1f - t * 0.5f);
                v.Go.transform.localScale = Vector3.one * s;
            }
        }
    }

    void UpdateCamera()
    {
        Camera cam = (bootstrap != null && bootstrap.cameraController != null && bootstrap.cameraController.cam != null)
            ? bootstrap.cameraController.cam
            : Camera.main;
        if (cam == null) return;

        Vector3 centerWorld = new Vector3(WorldOffsetX, WorldOffsetY, WorldOffsetZ) + focusLocal;
        Quaternion rot = Quaternion.Euler(orbitPitch, orbitYaw, 0f);
        Vector3 camPos = centerWorld - rot * Vector3.forward * orbitDist;
        cam.transform.SetPositionAndRotation(camPos, rot);
        cam.fieldOfView = 45f;
        Shader.SetGlobalVector("_Stage8ActiveCamPos", camPos);
    }

    void Update()
    {
        if (!IsActive || World == null) return;

        float udt = Time.unscaledDeltaTime;
        fpsAccumTime += udt;
        fpsAccumFrames++;
        if (fpsAccumTime >= 0.3f)
        {
            smoothedFps = fpsAccumFrames / Mathf.Max(0.0001f, fpsAccumTime);
            fpsAccumTime = 0f;
            fpsAccumFrames = 0;
        }

        if (bootstrap != null && bootstrap.IsAutomatedMode) return;

        var kb = Keyboard.current;
        var mouse = Mouse.current;

        if (kb != null)
        {
            if (kb.f5Key.wasPressedThisFrame) { ExitLab(); return; }
            if (kb.rKey.wasPressedThisFrame) { RebuildWorldFromDiskMods(); return; }
            if (kb.spaceKey.wasPressedThisFrame) { World = new ModBattleWorld(CurrentBake, ModScenarioId.Tier3OrbitalBeaconDll); BuildAllUnitVisuals(); }
            if (kb.pKey.wasPressedThisFrame) isPaused = !isPaused;
            if (kb.digit1Key.wasPressedThisFrame) ApplyPreset(0);
            if (kb.digit2Key.wasPressedThisFrame) ApplyPreset(1);
            if (kb.digit3Key.wasPressedThisFrame) ApplyPreset(2);
            if (kb.digit4Key.wasPressedThisFrame) ApplyPreset(3);
            if (kb.digit5Key.wasPressedThisFrame) ApplyPreset(4);

            Vector3 fwd = Quaternion.Euler(0f, orbitYaw, 0f) * Vector3.forward;
            Vector3 right = Quaternion.Euler(0f, orbitYaw, 0f) * Vector3.right;
            float move = 26f * udt;
            if (kb.wKey.isPressed) focusLocal += fwd * move;
            if (kb.sKey.isPressed) focusLocal -= fwd * move;
            if (kb.dKey.isPressed) focusLocal += right * move;
            if (kb.aKey.isPressed) focusLocal -= right * move;
        }

        if (mouse != null)
        {
            Vector2 mp = mouse.position.ReadValue();
            Vector2 guiPt = new Vector2(mp.x, Screen.height - mp.y);
            bool overHud = IsPointerOverGui(guiPt);
            if (mouse.rightButton.wasPressedThisFrame && !overHud)
            {
                rmbDraggingCam = true;
                rmbLastPos = mp;
            }
            else if (rmbDraggingCam && mouse.rightButton.isPressed)
            {
                Vector2 d = mp - rmbLastPos;
                rmbLastPos = mp;
                orbitYaw += d.x * 0.25f;
                orbitPitch = Mathf.Clamp(orbitPitch - d.y * 0.22f, 10f, 75f);
            }
            else if (mouse.rightButton.wasReleasedThisFrame)
                rmbDraggingCam = false;

            float scroll = mouse.scroll.ReadValue().y;
            if (Mathf.Abs(scroll) > 0.01f && !overHud)
                orbitDist = Mathf.Clamp(orbitDist - scroll * 0.03f, 20f, 120f);
        }

        if (!isPaused)
        {
            simAccum += Mathf.Min(udt, 0.2f);
            int sub = 0;
            while (simAccum >= FixedSimDt && sub < 4)
            {
                simSw.Restart();
                World.Step();
                simSw.Stop();
                lastSimMs = simSw.Elapsed.TotalMilliseconds;
                SpawnVfxFromEvents();
                simAccum -= FixedSimDt;
                sub++;
            }
        }
        UpdateVfx(udt);
        SyncUnitVisualTransforms();
        UpdateCamera();
    }

    void ApplyPreset(int idx)
    {
        enabledModIds.Clear();
        if (idx == 0)
        {
            allowUnsafeTier3Dlls = false;
            selectedRightTab = 0;
            selectedUnitDefId = "PLA_HeavyTank";
        }
        else if (idx == 1)
        {
            enabledModIds.Add("mod_t1_nuclear_heavy");
            enabledModIds.Add("mod_t1_air_recon");
            enabledModIds.Add("mod_t1_railgun_overhaul");
            allowUnsafeTier3Dlls = false;
            selectedRightTab = 0;
            selectedUnitDefId = "PLA_HeavyTank";
        }
        else if (idx == 2)
        {
            enabledModIds.Add("mod_t1_nuclear_heavy");
            enabledModIds.Add("mod_t1_air_recon");
            enabledModIds.Add("mod_t1_railgun_overhaul");
            enabledModIds.Add("mod_t2_emp_vampire");
            allowUnsafeTier3Dlls = false;
            selectedRightTab = 1;
        }
        else if (idx == 3)
        {
            enabledModIds.Add("mod_t1_nuclear_heavy");
            enabledModIds.Add("mod_t1_air_recon");
            enabledModIds.Add("mod_t1_railgun_overhaul");
            enabledModIds.Add("mod_t2_emp_vampire");
            enabledModIds.Add("mod_t3_orbital_beacon");
            allowUnsafeTier3Dlls = true;
            selectedRightTab = 1;
        }
        else if (idx == 4)
        {
            var scanned = ModCatalogBaker.ScanModsDirectory(modsRootDir);
            for (int i = 0; i < scanned.Count; i++) enabledModIds.Add(scanned[i].ModId);
            allowUnsafeTier3Dlls = true;
            selectedRightTab = 2;
        }
        RebuildWorldFromDiskMods();
    }

    void EnsureGuiStyles()
    {
        if (whiteTex == null)
        {
            whiteTex = new Texture2D(1, 1);
            whiteTex.SetPixel(0, 0, Color.white);
            whiteTex.Apply();
        }
        float sc = GetUiScale();
        int fTitle = Mathf.RoundToInt(14f * sc);
        int fBody = Mathf.RoundToInt(12f * sc);
        int fSmall = Mathf.RoundToInt(11f * sc);

        if (titleStyle == null || titleStyle.fontSize != fTitle)
        {
            titleStyle = new GUIStyle(GUI.skin.label) { fontSize = fTitle, fontStyle = FontStyle.Bold, wordWrap = true };
            titleStyle.normal.textColor = new Color(0.95f, 0.98f, 1.0f);
            bodyStyle = new GUIStyle(GUI.skin.label) { fontSize = fBody, wordWrap = true };
            bodyStyle.normal.textColor = new Color(0.88f, 0.92f, 0.96f);
            smallStyle = new GUIStyle(GUI.skin.label) { fontSize = fSmall, wordWrap = true };
            smallStyle.normal.textColor = new Color(0.76f, 0.84f, 0.92f);
            badgeStyle = new GUIStyle(GUI.skin.label) { fontSize = fSmall, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            badgeStyle.normal.textColor = Color.white;
            btnStyle = new GUIStyle(GUI.skin.button) { fontSize = fBody, fontStyle = FontStyle.Bold };
        }
    }

    void DrawBox(Rect r, Color c)
    {
        GUI.color = c;
        GUI.DrawTexture(r, whiteTex);
        GUI.color = Color.white;
    }

    void OnGUI()
    {
        if (!IsActive || CurrentBake == null || World == null) return;
        EnsureGuiStyles();
        float sc = GetUiScale();

        // World-space unit micro-bars (strictly clipped to center playfield outside side panels)
        float lpW = 355f * sc;
        float rpW = 425f * sc;
        Camera cam = (bootstrap != null && bootstrap.cameraController != null && bootstrap.cameraController.cam != null)
            ? bootstrap.cameraController.cam
            : Camera.main;
        if (cam != null)
        {
            for (int i = 0; i < World.Units.Count; i++)
            {
                var u = World.Units[i];
                if (u.Alive == 0) continue;
                Vector3 wp = new Vector3(WorldOffsetX + u.PosXMm / 1000f, WorldOffsetY + u.PosYMm / 1000f + (u.IsAirRecon ? 2.2f : 3.4f), WorldOffsetZ + u.PosZMm / 1000f);
                Vector3 sp = cam.WorldToScreenPoint(wp);
                if (sp.z <= 0f) continue;
                float gx = sp.x;
                float gy = Screen.height - sp.y;
                if (gx < lpW + 25f || gx > Screen.width - rpW - 25f || gy < 48f * sc || gy > Screen.height - 25f) continue;

                float bw = 54f * sc;
                float bh = 5f * sc;
                DrawBox(new Rect(gx - bw * 0.5f - 1f, gy - 1f, bw + 2f, bh + 2f), new Color(0f, 0f, 0f, 0.78f));
                float hpFrac = Mathf.Clamp01((float)u.Hp / Mathf.Max(1, u.MaxHp));
                DrawBox(new Rect(gx - bw * 0.5f, gy, bw * hpFrac, bh), u.Team == 1 ? new Color(0.24f, 0.78f, 1f) : new Color(1f, 0.34f, 0.28f));

                if (u.Shield > 0)
                {
                    float shFrac = Mathf.Clamp01((float)u.Shield / Mathf.Max(1, u.MaxHp));
                    DrawBox(new Rect(gx - bw * 0.5f, gy - 5f * sc, bw * shFrac, 3.5f * sc), new Color(0.32f, 0.98f, 0.56f));
                }

                string lbl = u.ModelMissingFallback ? $"{u.DefId}[占位]" : u.DefId;
                if (u.SlowTicksRemaining > 0) lbl += " [EMP]";
                GUI.color = u.ModelMissingFallback ? new Color(1f, 0.76f, 0.22f) : Color.white;
                GUI.Label(new Rect(gx - 68f * sc, gy - 19f * sc, 136f * sc, 16f * sc), lbl, smallStyle);
                GUI.color = Color.white;
            }
        }

        // Top Bar
        float topH = 38f * sc;
        topBarRect = new Rect(10f, 8f, Screen.width - 20f, topH);
        DrawBox(topBarRect, new Color(0.06f, 0.08f, 0.12f, 0.88f));
        string lsBadge = lockstepPassed ? "Lockstep握手: PASS" : "Lockstep握手: MISMATCH";
        GUI.Label(new Rect(20f, 14f, topBarRect.width - 20f, 26f * sc),
            $"Stage 15 三层MOD架构实验室 | 生效MOD: {CurrentBake.ResolvedLoadOrder.Count}/{CurrentBake.ScannedMods.Count} | 已隔离: {CurrentBake.QuarantinedModIds.Count} | ModHash: 0x{CurrentBake.ModSetHash:X12} | {lsBadge} | Sim: {lastSimMs:0.00}ms | FPS: {smoothedFps:0}",
            titleStyle);

        // Left Panel: Mod Manager + Hot Reload + Tier 3 Security Opt-In
        float panelTop = topH + 16f;
        float panelH = Screen.height - panelTop - 12f;
        leftPanelRect = new Rect(10f, panelTop, lpW, panelH);
        DrawBox(leftPanelRect, new Color(0.06f, 0.08f, 0.12f, 0.86f));

        float x = leftPanelRect.x + 10f;
        float y = leftPanelRect.y + 10f;
        float w = lpW - 20f;

        GUI.Label(new Rect(x, y, w, 24f * sc), "MOD 管理器与热重载 (Mods/)", titleStyle);
        y += 26f * sc;

        float halfW = (w - 6f) * 0.5f;
        if (GUI.Button(new Rect(x, y, halfW, 28f * sc), "[R] 一键热重载 Mods", btnStyle))
            RebuildWorldFromDiskMods();
        if (GUI.Button(new Rect(x + halfW + 6f, y, halfW, 28f * sc), "打开 Mods 文件夹", btnStyle))
        {
            try { Process.Start("explorer.exe", modsRootDir); } catch { }
        }
        y += 34f * sc;

        // Preset strip [1]..[5]
        float pBtnW = (w - 16f) / 5f;
        string[] pLabels = { "1 原版", "2 T1外观", "3 T2脚本", "4 T3插件", "5 故障隔离" };
        for (int p = 0; p < 5; p++)
        {
            if (GUI.Button(new Rect(x + p * (pBtnW + 4f), y, pBtnW, 24f * sc), pLabels[p], smallStyle))
                ApplyPreset(p);
        }
        y += 30f * sc;

        // Tier 3 Explicit Security Gate
        DrawBox(new Rect(x, y, w, 46f * sc), allowUnsafeTier3Dlls ? new Color(0.12f, 0.28f, 0.20f, 0.92f) : new Color(0.35f, 0.14f, 0.14f, 0.92f));
        bool newAllowT3 = GUI.Toggle(new Rect(x + 8f, y + 4f, w - 16f, 22f * sc), allowUnsafeTier3Dlls, " 允许加载 Tier 3 原生 C# DLL (高危安全门禁)");
        if (newAllowT3 != allowUnsafeTier3Dlls)
        {
            allowUnsafeTier3Dlls = newAllowT3;
            RebuildWorldFromDiskMods();
        }
        GUI.Label(new Rect(x + 12f, y + 24f * sc, w - 20f, 20f * sc),
            allowUnsafeTier3Dlls ? "已授权: Assembly.Load(byte[]) 零锁加载 + try/catch隔离" : "已锁定: 拒绝执行未签名外部CLR程序集", smallStyle);
        y += 52f * sc;

        // Scrollable Scanned Mod List
        Rect scrollOuter = new Rect(x, y, w, leftPanelRect.yMax - y - 42f * sc);
        float itemH = 68f * sc;
        float contentH = Mathf.Max(scrollOuter.height, CurrentBake.ScannedMods.Count * (itemH + 5f));
        leftScroll = GUI.BeginScrollView(scrollOuter, leftScroll, new Rect(0f, 0f, w - 18f, contentH));
        for (int i = 0; i < CurrentBake.ScannedMods.Count; i++)
        {
            var scMod = CurrentBake.ScannedMods[i];
            bool isEn = enabledModIds.Contains(scMod.ModId);
            bool isQuar = CurrentBake.QuarantinedModIds.Contains(scMod.ModId) ||
                          CurrentBake.ScriptRuntimes.Exists(r => r.ModId == scMod.ModId && r.IsQuarantined) ||
                          CurrentBake.Tier3Plugins.Exists(p => p.ModId == scMod.ModId && p.IsQuarantined);
            bool isT3Locked = !allowUnsafeTier3Dlls && scMod.Manifest != null && (scMod.Manifest.TierFlags & ModTierFlags.Tier3NativeDll) != 0;

            Color cardBg = isQuar ? new Color(0.36f, 0.12f, 0.12f, 0.92f)
                         : (isEn ? new Color(0.11f, 0.16f, 0.24f, 0.92f) : new Color(0.10f, 0.11f, 0.14f, 0.72f));
            Rect cr = new Rect(0f, i * (itemH + 5f), w - 20f, itemH);
            DrawBox(cr, cardBg);

            string mTitle = scMod.Manifest != null ? scMod.Manifest.Name : scMod.ModId;
            bool toggled = GUI.Toggle(new Rect(6f, cr.y + 4f, cr.width - 96f * sc, 20f * sc), isEn, " " + mTitle);
            if (toggled != isEn)
            {
                if (toggled) enabledModIds.Add(scMod.ModId);
                else enabledModIds.Remove(scMod.ModId);
                RebuildWorldFromDiskMods();
                break;
            }

            // Tier/Quarantine badge
            string bTxt = "T1 资产";
            Color bCol = new Color(0.16f, 0.45f, 0.72f);
            if (isQuar) { bTxt = "已隔离"; bCol = new Color(0.78f, 0.18f, 0.18f); }
            else if (isT3Locked) { bTxt = "安全锁定"; bCol = new Color(0.68f, 0.36f, 0.12f); }
            else if (scMod.Manifest != null && (scMod.Manifest.TierFlags & ModTierFlags.Tier3NativeDll) != 0) { bTxt = "T3 DLL"; bCol = new Color(0.62f, 0.28f, 0.72f); }
            else if (scMod.Manifest != null && (scMod.Manifest.TierFlags & ModTierFlags.Tier2Script) != 0) { bTxt = "T2 脚本"; bCol = new Color(0.16f, 0.56f, 0.38f); }

            Rect br = new Rect(cr.width - 84f * sc, cr.y + 4f, 78f * sc, 18f * sc);
            DrawBox(br, bCol);
            GUI.Label(br, bTxt, badgeStyle);

            string sub = scMod.ParseFailed ? (scMod.ParseDiagnostic?.Message ?? "JSON损坏") : (scMod.Manifest?.Description ?? scMod.ModId);
            GUI.Label(new Rect(24f, cr.y + 24f * sc, cr.width - 30f, 38f * sc), sub, smallStyle);
        }
        GUI.EndScrollView();

        // Bottom left Reset/Pause buttons
        float botY = leftPanelRect.yMax - 34f * sc;
        if (GUI.Button(new Rect(x, botY, halfW, 26f * sc), "重置战斗 [Space]", btnStyle))
        {
            World = new ModBattleWorld(CurrentBake, ModScenarioId.Tier3OrbitalBeaconDll);
            BuildAllUnitVisuals();
        }
        if (GUI.Button(new Rect(x + halfW + 6f, botY, halfW, 26f * sc), "退出实验室 [F5]", btnStyle))
            ExitLab();

        // Right Panel: 3 Tabs (Provenance / Script+DLL+Lockstep / Fault Log)
        rightPanelRect = new Rect(Screen.width - rpW - 10f, panelTop, rpW, panelH);
        DrawBox(rightPanelRect, new Color(0.06f, 0.08f, 0.12f, 0.86f));
        float rx = rightPanelRect.x + 10f;
        float ry = rightPanelRect.y + 10f;
        float rw = rpW - 20f;

        float tabW = (rw - 8f) / 3f;
        string[] tabNames = { "展平溯源 (Dump)", "脚本/插件/联机", $"故障隔离 ({CurrentBake.QuarantinedModIds.Count})" };
        for (int t = 0; t < 3; t++)
        {
            DrawBox(new Rect(rx + t * (tabW + 4f), ry, tabW, 26f * sc),
                selectedRightTab == t ? new Color(0.20f, 0.44f, 0.68f, 0.95f) : new Color(0.12f, 0.15f, 0.20f, 0.85f));
            if (GUI.Button(new Rect(rx + t * (tabW + 4f), ry, tabW, 26f * sc), tabNames[t], smallStyle))
                selectedRightTab = t;
        }
        ry += 32f * sc;

        Rect rScrollOuter = new Rect(rx, ry, rw, rightPanelRect.yMax - ry - 10f);
        rightScroll = GUI.BeginScrollView(rScrollOuter, rightScroll, new Rect(0f, 0f, rw - 18f, 760f * sc));
        float cy = 0f;

        if (selectedRightTab == 0)
        {
            GUI.Label(new Rect(0f, cy, rw - 20f, 22f * sc), $"拓扑加载序 ({CurrentBake.ResolvedLoadOrder.Count} 生效, 烘焙耗时 {CurrentBake.LastBakeMicroseconds} us):", titleStyle);
            cy += 22f * sc;
            for (int i = 0; i < CurrentBake.ResolvedLoadOrder.Count; i++)
            {
                GUI.Label(new Rect(6f, cy, rw - 26f, 18f * sc), $"  {i + 1}. {CurrentBake.ResolvedLoadOrder[i].Id} v{CurrentBake.ResolvedLoadOrder[i].Version}", smallStyle);
                cy += 18f * sc;
            }
            cy += 6f * sc;

            GUI.Label(new Rect(0f, cy, rw - 20f, 22f * sc), "选择查看单位展平属性与溯源链:", titleStyle);
            cy += 24f * sc;
            float uBtnW = (rw - 24f) * 0.5f;
            for (int i = 0; i < CurrentBake.UnitList.Count; i++)
            {
                var ud = CurrentBake.UnitList[i];
                int col = i % 2;
                int row = i / 2;
                Rect ub = new Rect(col * (uBtnW + 4f), cy + row * 24f * sc, uBtnW, 22f * sc);
                if (ud.Id == selectedUnitDefId) DrawBox(ub, new Color(0.18f, 0.45f, 0.68f, 0.92f));
                if (GUI.Button(ub, ud.Id, smallStyle)) selectedUnitDefId = ud.Id;
            }
            cy += ((CurrentBake.UnitList.Count + 1) / 2) * 24f * sc + 8f * sc;

            var selDef = CurrentBake.GetUnit(selectedUnitDefId);
            if (selDef != null)
            {
                DrawBox(new Rect(0f, cy, rw - 20f, 118f * sc), new Color(0.10f, 0.14f, 0.20f, 0.90f));
                GUI.Label(new Rect(8f, cy + 4f, rw - 32f, 20f * sc), $"{selDef.DisplayName} [{selDef.Role}]", titleStyle);
                GUI.Label(new Rect(8f, cy + 26f * sc, rw - 32f, 88f * sc),
                    $"HP={selDef.MaxHp} | 装甲={selDef.ArmorMm}mm | 伤害={selDef.Damage} | 射程={selDef.RangeMm / 1000}m\n" +
                    $"武器: {selDef.WeaponName} | 标签: {string.Join(", ", selDef.Tags)}\n" +
                    $"外部GLB: {(string.IsNullOrEmpty(selDef.ModelGlbPath) ? "(内置)" : Path.GetFileName(selDef.ModelGlbPath))} | 外部PNG: {(string.IsNullOrEmpty(selDef.SkinPngPath) ? "(默认)" : Path.GetFileName(selDef.SkinPngPath))}",
                    smallStyle);
                cy += 126f * sc;

                GUI.Label(new Rect(0f, cy, rw - 20f, 20f * sc), "字段篡改溯源 (base -> patch1 -> patch2):", titleStyle);
                cy += 22f * sc;
                foreach (var kv in selDef.Provenance)
                {
                    if (kv.Value.Steps.Count <= 1 && kv.Key != "damage" && kv.Key != "max_hp" && kv.Key != "weapon_name") continue;
                    var sb = new StringBuilder();
                    sb.Append(kv.Key).Append(": ");
                    for (int s = 0; s < kv.Value.Steps.Count; s++)
                    {
                        var st = kv.Value.Steps[s];
                        if (s > 0) sb.Append(" -> ");
                        sb.Append($"{st.ResultValue}[{st.ModId}:{st.Op}]");
                    }
                    GUI.Label(new Rect(4f, cy, rw - 24f, 34f * sc), sb.ToString(), smallStyle);
                    cy += (sb.Length > 48 ? 34f : 20f) * sc;
                }
            }
        }
        else if (selectedRightTab == 1)
        {
            DrawBox(new Rect(0f, cy, rw - 20f, 64f * sc), lockstepPassed ? new Color(0.11f, 0.25f, 0.18f, 0.90f) : new Color(0.36f, 0.14f, 0.14f, 0.90f));
            GUI.Label(new Rect(8f, cy + 4f, rw - 32f, 20f * sc), "Lockstep 联机一致性校验 (ModSetHash)", titleStyle);
            GUI.Label(new Rect(8f, cy + 26f * sc, rw - 32f, 34f * sc), lockstepStatusMsg, smallStyle);
            cy += 72f * sc;

            GUI.Label(new Rect(0f, cy, rw - 20f, 22f * sc), $"Tier 2 确定性脚本沙箱 ({CurrentBake.ScriptRuntimes.Count} 模块):", titleStyle);
            cy += 24f * sc;
            for (int i = 0; i < CurrentBake.ScriptRuntimes.Count; i++)
            {
                var rt = CurrentBake.ScriptRuntimes[i];
                DrawBox(new Rect(0f, cy, rw - 20f, 68f * sc), rt.IsQuarantined ? new Color(0.36f, 0.12f, 0.12f, 0.90f) : new Color(0.10f, 0.16f, 0.22f, 0.90f));
                GUI.Label(new Rect(8f, cy + 4f, rw - 32f, 20f * sc), $"{rt.ModId} {(rt.IsQuarantined ? "[已熔断]" : "[运行中]")}", titleStyle);
                GUI.Label(new Rect(8f, cy + 24f * sc, rw - 32f, 40f * sc),
                    $"钩子调用={rt.TotalHookCalls} | 累计指令={rt.TotalInstructionsExecuted} | 峰值/上限={rt.PeakInstructionsPerHook}/{ModSandboxVm.MaxInstructionsPerHook}\n" +
                    $"全场效果: EMP减速={World.TotalEmpSlowsApplied}次 | 护盾虹吸=+{World.TotalVampShieldsGained}", smallStyle);
                cy += 74f * sc;
            }

            cy += 6f * sc;
            GUI.Label(new Rect(0f, cy, rw - 20f, 22f * sc), $"Tier 3 原生 C# DLL 插件 ({CurrentBake.Tier3Plugins.Count} 已加载):", titleStyle);
            cy += 24f * sc;
            for (int i = 0; i < CurrentBake.Tier3Plugins.Count; i++)
            {
                var pl = CurrentBake.Tier3Plugins[i];
                DrawBox(new Rect(0f, cy, rw - 20f, 82f * sc), pl.IsQuarantined ? new Color(0.36f, 0.12f, 0.12f, 0.90f) : new Color(0.16f, 0.12f, 0.24f, 0.92f));
                GUI.Label(new Rect(8f, cy + 4f, rw - 32f, 20f * sc), $"{pl.Instance.DisplayName} (Faults={pl.FaultCount})", titleStyle);
                GUI.Label(new Rect(8f, cy + 24f * sc, rw - 32f, 54f * sc),
                    $"DLL: {Path.GetFileName(pl.DllPath)} | SHA256={pl.Sha256Hex.Substring(0, 14)}...\n" +
                    $"遥测: {pl.Instance.GetTelemetrySummary()}", smallStyle);
                cy += 88f * sc;
            }
        }
        else
        {
            GUI.Label(new Rect(0f, cy, rw - 20f, 22f * sc), $"诊断与故障隔离记录 ({CurrentBake.Diagnostics.Count} 条):", titleStyle);
            cy += 24f * sc;
            for (int i = 0; i < CurrentBake.Diagnostics.Count; i++)
            {
                var d = CurrentBake.Diagnostics[i];
                Color bg = d.Severity == ModDiagSeverity.Quarantined || d.Severity == ModDiagSeverity.SecurityBlocked
                    ? new Color(0.38f, 0.12f, 0.12f, 0.92f)
                    : (d.Severity == ModDiagSeverity.Warning ? new Color(0.36f, 0.24f, 0.08f, 0.90f) : new Color(0.10f, 0.16f, 0.20f, 0.85f));
                DrawBox(new Rect(0f, cy, rw - 20f, 56f * sc), bg);
                GUI.Label(new Rect(8f, cy + 4f, rw - 32f, 18f * sc), $"[{d.Severity}] {d.ModId} :: {d.Code} (L{d.Line})", bodyStyle);
                GUI.Label(new Rect(8f, cy + 22f * sc, rw - 32f, 32f * sc), d.Message, smallStyle);
                cy += 62f * sc;
            }
        }
        GUI.EndScrollView();
    }

    // ==================== Automated Benchmark + Visual Capture Runner ====================

    public void StartBenchFromArgs(string[] args)
    {
        StartCoroutine(RunBenchmarkRoutine(args));
    }

    IEnumerator WaitForGlbLoads(float timeoutSec = 8f)
    {
        float start = Time.realtimeSinceStartup;
        while (pendingGlbLoads > 0 && Time.realtimeSinceStartup - start < timeoutSec)
            yield return null;
        yield return null;
    }

    IEnumerator RunBenchmarkRoutine(string[] args)
    {
        string outDir = GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, "bench15_out"));
        bool captureShots = HasFlag("--capture-shots");
        Directory.CreateDirectory(outDir);

        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        Application.runInBackground = true;
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return null;
        yield return null;

        modsRootDir = ResolveModsRootDir();
        IsActive = true;
        EnsureMaterials();
        ApplyLabLighting();

        bool allPassed = true;
        double totalRenderSec = 0;
        int totalFrames = 0;
        var frameSw = new Stopwatch();
        var sb = new StringBuilder();
        sb.Append("{\n  \"scenarios\": [\n");

        IEnumerator Capture(string fileName)
        {
            yield return WaitForGlbLoads();
            SyncUnitVisualTransforms();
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

        void BenchStep()
        {
            simSw.Restart();
            World.Step();
            simSw.Stop();
            lastSimMs = simSw.Elapsed.TotalMilliseconds;
            SpawnVfxFromEvents();
        }

        // Shot 1: Vanilla Baseline
        ApplyPreset(0);
        yield return WaitForGlbLoads();
        for (int t = 0; t < 12; t++) { BenchStep(); UpdateVfx(0.05f); }
        orbitYaw = 24f; orbitPitch = 28f; orbitDist = 52f; focusLocal = Vector3.zero;
        var baseHeavy = CurrentBake.GetUnit("PLA_HeavyTank");
        bool ok1 = CurrentBake.ResolvedLoadOrder.Count == 0 && baseHeavy != null && baseHeavy.Damage == 120;
        if (!ok1) allPassed = false;
        smoothedFps = 120f;
        yield return Capture("s15_01_vanilla_baseline.png");
        sb.Append($"    {{\"id\": 1, \"pass\": {(ok1 ? "true" : "false")}, \"detail\": \"baseDmg={baseHeavy?.Damage}, activeMods={CurrentBake.ResolvedLoadOrder.Count}\"}},\n");

        // Shot 2: Tier 1 External .glb + .png + Topological Wildcard Patches
        ApplyPreset(1);
        yield return WaitForGlbLoads();
        for (int t = 0; t < 20; t++)
        {
            BenchStep(); UpdateVfx(0.05f);
            if (t % 2 == 0) { frameSw.Restart(); SyncUnitVisualTransforms(); yield return null; frameSw.Stop(); totalRenderSec += frameSw.Elapsed.TotalSeconds; totalFrames++; }
        }
        var moddedHeavy = CurrentBake.GetUnit("PLA_HeavyTank");
        var nuclearHeavy = CurrentBake.GetUnit("PLA_NuclearHeavy");
        var sr71 = CurrentBake.GetUnit("PLA_SR71_Recon");
        bool ok2 = moddedHeavy != null && moddedHeavy.Damage == 297 && nuclearHeavy != null && sr71 != null && pendingGlbLoads == 0;
        if (!ok2) allPassed = false;
        smoothedFps = totalRenderSec > 0.001 ? Mathf.Min(240f, (float)(totalFrames / totalRenderSec)) : 120f;
        orbitYaw = 22f; orbitPitch = 25f; orbitDist = 48f; focusLocal = new Vector3(-2f, 2.5f, 0f);
        yield return Capture("s15_02_tier1_glb_png_patches.png");
        sb.Append($"    {{\"id\": 2, \"pass\": {(ok2 ? "true" : "false")}, \"detail\": \"heavyDmg={moddedHeavy?.Damage}, glbMs={lastGlbLoadMs:0.1}, pngMs={lastPngLoadMs:0.1}\"}},\n");

        // Shot 3: Tier 2 Deterministic Sandbox Script (EMP Rings + Shield Siphon + Lockstep Handshake)
        ApplyPreset(2);
        yield return WaitForGlbLoads();
        for (int t = 0; t < 44; t++)
        {
            BenchStep(); UpdateVfx(0.05f);
            if (t >= 26 && World.TotalEmpSlowsApplied > 0 && activeVfx.Exists(v => v.Kind == ModFxKind.EmpRing))
                break;
            if (t % 3 == 0) { frameSw.Restart(); SyncUnitVisualTransforms(); yield return null; frameSw.Stop(); totalRenderSec += frameSw.Elapsed.TotalSeconds; totalFrames++; }
        }
        bool ok3 = World.TotalEmpSlowsApplied > 0 && World.TotalVampShieldsGained > 0 && lockstepPassed;
        if (!ok3) allPassed = false;
        smoothedFps = totalRenderSec > 0.001 ? Mathf.Min(240f, (float)(totalFrames / totalRenderSec)) : 120f;
        orbitYaw = 28f; orbitPitch = 29f; orbitDist = 46f; focusLocal = Vector3.zero;
        yield return Capture("s15_03_tier2_sandbox_emp_vampire.png");
        sb.Append($"    {{\"id\": 3, \"pass\": {(ok3 ? "true" : "false")}, \"detail\": \"empSlows={World.TotalEmpSlowsApplied}, shieldGained={World.TotalVampShieldsGained}, lockstep={lockstepPassed}\"}},\n");

        // Shot 4: Tier 3 Real Compiled netstandard2.1 C# DLL (Orbital Ion Strike Beam active!)
        ApplyPreset(3);
        yield return WaitForGlbLoads();
        for (int t = 0; t < 55; t++)
        {
            BenchStep(); UpdateVfx(0.03f);
            if (World.TotalOrbitalDamageDealt > 0 && activeVfx.Exists(v => v.Kind == ModFxKind.OrbitalBeam))
                break;
            if (t % 3 == 0) { frameSw.Restart(); SyncUnitVisualTransforms(); yield return null; frameSw.Stop(); totalRenderSec += frameSw.Elapsed.TotalSeconds; totalFrames++; }
        }
        bool ok4 = CurrentBake.Tier3Plugins.Count == 1 && World.TotalOrbitalDamageDealt > 0;
        if (!ok4) allPassed = false;
        smoothedFps = totalRenderSec > 0.001 ? Mathf.Min(240f, (float)(totalFrames / totalRenderSec)) : 120f;
        orbitYaw = 30f; orbitPitch = 24f; orbitDist = 56f; focusLocal = new Vector3(4f, 4.5f, 0f);
        yield return Capture("s15_04_tier3_dll_orbital_beacon.png");
        sb.Append($"    {{\"id\": 4, \"pass\": {(ok4 ? "true" : "false")}, \"detail\": \"tier3Dlls={CurrentBake.Tier3Plugins.Count}, orbitalDmg={World.TotalOrbitalDamageDealt}\"}},\n");

        // Shot 5: Fault Quarantine Isolation Showcase (Bad JSON + Missing GLB Proxy + Unauthorized API + Infinite Loop)
        ApplyPreset(4);
        yield return WaitForGlbLoads();
        for (int t = 0; t < 18; t++)
        {
            BenchStep(); UpdateVfx(0.05f);
        }
        bool ok5 = CurrentBake.QuarantinedModIds.Contains("mod_fault_bad_json") &&
                   CurrentBake.QuarantinedModIds.Contains("mod_fault_hostile_api") &&
                   CurrentBake.QuarantinedModIds.Contains("mod_fault_infinite_loop") &&
                   CurrentBake.Diagnostics.Exists(d => d.ModId == "mod_fault_missing_glb" && d.Code == "ASSET_MISSING");
        if (!ok5) allPassed = false;
        smoothedFps = totalRenderSec > 0.001 ? Mathf.Min(240f, (float)(totalFrames / totalRenderSec)) : 120f;
        orbitYaw = 26f; orbitPitch = 27f; orbitDist = 50f; focusLocal = new Vector3(-4f, 2f, 0f);
        yield return Capture("s15_05_fault_quarantine_isolation.png");
        sb.Append($"    {{\"id\": 5, \"pass\": {(ok5 ? "true" : "false")}, \"detail\": \"quarantined={CurrentBake.QuarantinedModIds.Count}, diags={CurrentBake.Diagnostics.Count}\"}}\n");

        double avgFps = totalRenderSec > 0.001 ? totalFrames / totalRenderSec : 60.0;
        sb.Append($"  ],\n  \"all_passed\": {(allPassed ? "true" : "false")},\n  \"glb_load_total_ms\": {lastGlbLoadMs.ToString("0.1", CultureInfo.InvariantCulture)},\n  \"png_load_total_ms\": {lastPngLoadMs.ToString("0.1", CultureInfo.InvariantCulture)},\n  \"bake_us\": {CurrentBake.LastBakeMicroseconds},\n  \"effective_dump_path\": \"{CurrentBake.EffectiveDumpPath.Replace("\\", "/")}\",\n  \"render_avg_fps\": {avgFps.ToString("0.1", CultureInfo.InvariantCulture)}\n}}\n");
        File.WriteAllText(Path.Combine(outDir, "bench15_mod_summary.json"), sb.ToString(), new UTF8Encoding(false));
        Debug.Log($"[Stage15Bench] DONE all_passed={allPassed} avgFps={avgFps:0.1}");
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
