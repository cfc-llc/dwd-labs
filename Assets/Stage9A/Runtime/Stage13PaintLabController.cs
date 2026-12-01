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
using Debug = UnityEngine.Debug;

/// <summary>
/// Stage 13: Interactive Freehand Doodle Paint Continuity Lab (--paintlab / --bench13-paint).
/// Player draws on a 256x256 canvas with the mouse and inspects texture continuity live across
/// an Object 279 tank (including rotating turret seam), running VAT infantry, wheeled recon, and bevel prism.
/// </summary>
public class Stage13PaintLabController : MonoBehaviour
{
    public Stage9ARtsBootstrap bootstrap;
    public bool IsActive { get; private set; }

    const float WorldOffsetX = 0f;
    const float WorldOffsetY = 28f;
    const float WorldOffsetZ = 195f;
    const int TexSize = 256;

    enum PaintPreset
    {
        DragonEmblem,
        DiagonalStripes,
        CheckerGrid,
        FreehandSample,
        BlankPrimer
    }

    enum CamViewMode
    {
        Overview = 0,
        TankCloseUp = 1,
        InfantryCloseUp = 2
    }

    int mappingMode = 0; // 0 = Triplanar, 1 = Unified Wrap, 2 = Raw UV Control
    bool smartMask = true;
    float patternScale = 0.52f;
    bool pauseMotion = false;
    CamViewMode camMode = CamViewMode.Overview;

    // 2D Doodle Canvas
    Texture2D paintTex;
    Color32[] paintPixels;
    readonly Color32 primerColor = new Color32(158, 148, 128, 255);
    readonly Color32[] paletteColors =
    {
        new Color32(28, 224, 240, 255),  // Cyan
        new Color32(226, 48, 48, 255),   // Red
        new Color32(246, 204, 38, 255),  // Gold Yellow
        new Color32(42, 108, 232, 255),  // Cobalt Blue
        new Color32(245, 247, 250, 255), // Crisp White
        new Color32(26, 30, 36, 255),    // Charcoal Black
        new Color32(68, 152, 78, 255),   // Olive Green
        new Color32(244, 122, 34, 255)   // Signal Orange
    };
    readonly string[] paletteNames = { "青", "红", "黄", "蓝", "白", "黑", "绿", "橙" };
    int selectedColorIdx = 0;
    int brushRadiusPx = 6;
    bool hasLastDrawPt;
    Vector2 lastDrawPx;
    bool texDirty;

    // 3D Stage & Materials
    GameObject labRoot;
    Transform displayTurntable;
    Transform tankTurretPivot;
    Transform tankRootTr;
    Transform infantryGroupTr;
    readonly List<Material> activePaintMaterials = new List<Material>(16);
    readonly List<Material> vatMaterials = new List<Material>(4);
    readonly List<float> vatPhaseOffsets = new List<float>(4);
    Stage9CVatAsset vatAsset;
    Stage9CVatAsset.ClipRange runClip;
    float animClock;

    // Camera orbit (suppressed while pointer hovers left canvas UI)
    float orbitYaw = 34f;
    float orbitPitch = 21f;
    float orbitDist = 13.5f;
    bool rmbDraggingCam;
    Vector2 rmbLastScreen;

    // UI resources
    Texture2D whiteTex;
    GUIStyle titleStyle;
    GUIStyle bodyStyle;
    GUIStyle smallStyle;
    GUIStyle btnStyle;
    Rect panelRect;
    Rect canvasDrawRect;

    void Start()
    {
        if (!bootstrap) bootstrap = FindFirstObjectByType<Stage9ARtsBootstrap>();
        if (HasFlag("--paintlab") && !HasFlag("--bench13-paint"))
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
        EnsurePaintTexture();
        BuildScene();
        ApplyPreset(PaintPreset.DragonEmblem);
        camMode = CamViewMode.Overview;
        orbitYaw = 34f;
        orbitPitch = 21f;
        orbitDist = 13.5f;
        SyncShaderUniforms();
        UpdateCamera(force: true);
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
        if (paintTex != null) { Destroy(paintTex); paintTex = null; }
        if (whiteTex != null) { Destroy(whiteTex); whiteTex = null; }
    }

    void DestroyLabObjects()
    {
        activePaintMaterials.Clear();
        vatMaterials.Clear();
        vatPhaseOffsets.Clear();
        if (labRoot != null)
        {
            Destroy(labRoot);
            labRoot = null;
        }
    }

    float GetUiScale()
    {
        if (bootstrap != null && bootstrap.IsAutomatedMode)
            return Mathf.Clamp(Screen.height / 940f, 0.95f, 1.20f);
        return Mathf.Clamp(Mathf.Min(Screen.width / 1520f, Screen.height / 880f), 0.90f, 1.35f);
    }

    public bool IsPointerOverGui(Vector2 guiPt)
    {
        if (!IsActive) return false;
        return panelRect.Contains(guiPt) || guiPt.y < 48f * GetUiScale() || guiPt.y > Screen.height - 40f * GetUiScale();
    }

    void EnsurePaintTexture()
    {
        if (paintTex != null) return;
        paintTex = new Texture2D(TexSize, TexSize, TextureFormat.RGBA32, mipChain: false)
        {
            name = "Stage13_DoodleCanvasTex",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Repeat
        };
        paintPixels = new Color32[TexSize * TexSize];
    }

    Material CreatePaintMaterial(Shader sh, Color baseTint, bool isPaintable, Vector3 bindOffset, float unitSpan, bool useVat)
    {
        var m = new Material(sh);
        m.SetTexture("_PaintTex", paintTex);
        m.SetColor("_BaseTint", baseTint);
        m.SetFloat("_MappingMode", mappingMode);
        m.SetFloat("_PatternScale", patternScale);
        m.SetFloat("_BlendSharpness", 7.0f);
        m.SetFloat("_MaskMode", smartMask ? 1f : 0f);
        m.SetFloat("_IsPaintablePart", isPaintable ? 1f : 0f);
        m.SetVector("_PartBindOffset", new Vector4(bindOffset.x, bindOffset.y, bindOffset.z, 0f));
        m.SetFloat("_UnitSpan", unitSpan);
        m.SetFloat("_VatEnable", useVat ? 1f : 0f);

        if (useVat && vatAsset != null)
        {
            m.SetTexture("_VatPosTex", vatAsset.posTex);
            m.SetTexture("_VatNormTex", vatAsset.normTex);
            m.SetFloat("_VatTexWidth", vatAsset.texWidth);
            m.SetFloat("_VatRowsPerFrame", vatAsset.rowsPerFrame);
            vatMaterials.Add(m);
        }

        activePaintMaterials.Add(m);
        return m;
    }

    Material[] BuildSubmeshPaintMaterials(Shader sh, string[] roles, Vector3 bindOffset, bool forceNonPaintable = false)
    {
        if (roles == null || roles.Length == 0)
        {
            return new[] { CreatePaintMaterial(sh, new Color(0.18f, 0.20f, 0.22f), !forceNonPaintable, bindOffset, 1f, false) };
        }
        var mats = new Material[roles.Length];
        for (int i = 0; i < roles.Length; i++)
        {
            string r = roles[i] ?? "";
            bool isArmor = !forceNonPaintable && string.Equals(r, "Armor", StringComparison.OrdinalIgnoreCase);
            Color nonPaintCol = r == "Tracks" ? new Color(0.12f, 0.12f, 0.13f)
                : r == "Headlight" ? new Color(0.95f, 0.90f, 0.72f)
                : r == "Optics" ? new Color(0.08f, 0.24f, 0.36f)
                : r == "BoreBlack" ? new Color(0.04f, 0.04f, 0.05f)
                : new Color(0.18f, 0.19f, 0.21f);
            mats[i] = CreatePaintMaterial(sh, nonPaintCol, isArmor, bindOffset, 1f, false);
        }
        return mats;
    }

    void BuildScene()
    {
        DestroyLabObjects();
        labRoot = new GameObject("Stage13_PaintLabRoot");
        labRoot.transform.position = new Vector3(WorldOffsetX, WorldOffsetY, WorldOffsetZ);

        Shader paintSh = Resources.Load<Shader>("Stage13_CustomPaintUnit") ?? Shader.Find("Stage13/CustomPaintUnit");
        Shader litSh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");

        // Studio plinth (clean high-contrast stage floor, completely clear of Stage 8/9 terrain)
        var floorGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        floorGo.name = "StudioPlinth";
        Destroy(floorGo.GetComponent<Collider>());
        floorGo.transform.SetParent(labRoot.transform, false);
        floorGo.transform.localPosition = new Vector3(0f, -0.35f, 0f);
        floorGo.transform.localScale = new Vector3(24f, 0.35f, 24f);
        var floorMat = new Material(litSh);
        floorMat.color = new Color(0.48f, 0.45f, 0.40f);
        if (floorMat.HasProperty("_BaseColor")) floorMat.SetColor("_BaseColor", new Color(0.48f, 0.45f, 0.40f));
        floorMat.SetFloat("_Smoothness", 0.15f);
        floorGo.GetComponent<MeshRenderer>().sharedMaterial = floorMat;

        var ringTrim = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        ringTrim.name = "PlinthTrim";
        Destroy(ringTrim.GetComponent<Collider>());
        ringTrim.transform.SetParent(labRoot.transform, false);
        ringTrim.transform.localPosition = new Vector3(0f, -0.38f, 0f);
        ringTrim.transform.localScale = new Vector3(25.2f, 0.24f, 25.2f);
        var trimMat = new Material(litSh);
        trimMat.color = new Color(0.16f, 0.20f, 0.25f);
        if (trimMat.HasProperty("_BaseColor")) trimMat.SetColor("_BaseColor", new Color(0.16f, 0.20f, 0.25f));
        ringTrim.GetComponent<MeshRenderer>().sharedMaterial = trimMat;

        displayTurntable = new GameObject("Turntable").transform;
        displayTurntable.SetParent(labRoot.transform, false);

        // 1. Object 279 Main Battle Tank (actual bootstrap meshes & submesh armor/tracks/optics/headlights masks)
        tankRootTr = new GameObject("Showcase_Object279Tank").transform;
        tankRootTr.SetParent(displayTurntable, false);
        tankRootTr.localPosition = new Vector3(-2.3f, 0f, -0.4f);
        tankRootTr.localRotation = Quaternion.Euler(0f, 152f, 0f);

        if (bootstrap != null && bootstrap.hullMesh != null && bootstrap.turretMesh != null)
        {
            var tracksGo = new GameObject("Tracks");
            tracksGo.transform.SetParent(tankRootTr, false);
            tracksGo.AddComponent<MeshFilter>().sharedMesh = bootstrap.tracksMesh;
            tracksGo.AddComponent<MeshRenderer>().sharedMaterials = BuildSubmeshPaintMaterials(paintSh, bootstrap.tracksSubmeshRoles, Vector3.zero, forceNonPaintable: true);

            var hullGo = new GameObject("Hull");
            hullGo.transform.SetParent(tankRootTr, false);
            hullGo.AddComponent<MeshFilter>().sharedMesh = bootstrap.hullMesh;
            hullGo.AddComponent<MeshRenderer>().sharedMaterials = BuildSubmeshPaintMaterials(paintSh, bootstrap.hullSubmeshRoles, Vector3.zero);

            tankTurretPivot = new GameObject("TurretPivot").transform;
            tankTurretPivot.SetParent(tankRootTr, false);
            tankTurretPivot.localPosition = bootstrap.turretLocalPos;
            var turretGo = new GameObject("Turret");
            turretGo.transform.SetParent(tankTurretPivot, false);
            turretGo.AddComponent<MeshFilter>().sharedMesh = bootstrap.turretMesh;
            // Offset turret bind-pose by turretLocalPos so diagonal hull stripes align with turret at yaw=0 and move WITH turret!
            turretGo.AddComponent<MeshRenderer>().sharedMaterials = BuildSubmeshPaintMaterials(paintSh, bootstrap.turretSubmeshRoles, bootstrap.turretLocalPos);

            var barrelPivot = new GameObject("BarrelPivot").transform;
            barrelPivot.SetParent(tankTurretPivot, false);
            barrelPivot.localPosition = bootstrap.barrelLocalPos;
            barrelPivot.localRotation = Quaternion.Euler(1.5f, 0f, 0f);
            var barrelGo = new GameObject("Barrel");
            barrelGo.transform.SetParent(barrelPivot, false);
            barrelGo.AddComponent<MeshFilter>().sharedMesh = bootstrap.barrelMesh;
            barrelGo.AddComponent<MeshRenderer>().sharedMaterials = BuildSubmeshPaintMaterials(paintSh, bootstrap.barrelSubmeshRoles, bootstrap.turretLocalPos + bootstrap.barrelLocalPos, forceNonPaintable: true);
        }
        else
        {
            // Fallback faceted tank if standalone references unavailable
            BuildFallbackTank(tankRootTr, paintSh);
        }

        // 2. Stepped Infantry Plinth + 3 Running VAT Soldiers (real Stage9C VAT mesh + bind-pose continuity)
        var ped = GameObject.CreatePrimitive(PrimitiveType.Cube);
        ped.name = "InfantryPlinth";
        Destroy(ped.GetComponent<Collider>());
        ped.transform.SetParent(displayTurntable, false);
        ped.transform.localPosition = new Vector3(3.15f, 0.20f, 1.55f);
        ped.transform.localScale = new Vector3(3.8f, 0.40f, 3.6f);
        ped.GetComponent<MeshRenderer>().sharedMaterial = floorMat;

        infantryGroupTr = new GameObject("Showcase_RunningInfantry").transform;
        infantryGroupTr.SetParent(displayTurntable, false);
        infantryGroupTr.localPosition = new Vector3(3.15f, 0.40f, 1.55f);

        vatAsset = Resources.Load<Stage9CVatAsset>("Stage9C/Stage9C_InfantryVat");
        if (vatAsset != null && vatAsset.vatMesh != null)
        {
            runClip = vatAsset.FindVatClip("Run");
            Vector3[] offsets = { new Vector3(-0.95f, 0f, -0.55f), new Vector3(0.05f, 0f, 0.45f), new Vector3(1.05f, 0f, -0.35f) };
            float[] phases = { 0.05f, 0.38f, 0.72f };
            for (int i = 0; i < 3; i++)
            {
                var sol = new GameObject($"RunningInfantry_{i}");
                sol.transform.SetParent(infantryGroupTr, false);
                sol.transform.localPosition = offsets[i];
                sol.transform.localRotation = Quaternion.Euler(0f, -24f + i * 16f, 0f);
                sol.transform.localScale = Vector3.one * 1.45f; // Crisp RTS-showcase zoom scale
                sol.AddComponent<MeshFilter>().sharedMesh = vatAsset.vatMesh;
                var mr = sol.AddComponent<MeshRenderer>();
                // Span=2.2 so 1.7m tall soldier catches crisp multi-band strokes across torso, legs & helmet
                mr.sharedMaterial = CreatePaintMaterial(paintSh, new Color(0.16f, 0.16f, 0.17f), true, new Vector3(0f, -0.65f, 0f), 2.2f, useVat: true);
                vatPhaseOffsets.Add(phases[i]);
            }
        }
        else
        {
            // Fallback rigid faceted soldier
            var fb = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            Destroy(fb.GetComponent<Collider>());
            fb.transform.SetParent(infantryGroupTr, false);
            fb.transform.localPosition = new Vector3(0f, 0.9f, 0f);
            fb.GetComponent<MeshRenderer>().sharedMaterial = CreatePaintMaterial(paintSh, new Color(0.2f, 0.2f, 0.2f), true, Vector3.zero, 2.0f, false);
        }

        // 3. Wheeled Armored Recon Vehicle (diagonal sloped armor + 4 unpaintable rubber tires)
        BuildWheeledRecon(displayTurntable, paintSh, new Vector3(3.1f, 0f, -2.5f));

        // 4. 45-deg Beveled Reference Calibration Block (makes triplanar/wrap/UV seams unmistakably legible)
        BuildCalibrationBlock(displayTurntable, paintSh, new Vector3(-2.6f, 0f, 3.3f));
    }

    void BuildFallbackTank(Transform parent, Shader paintSh)
    {
        var hull = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(hull.GetComponent<Collider>());
        hull.transform.SetParent(parent, false);
        hull.transform.localPosition = new Vector3(0f, 0.85f, 0f);
        hull.transform.localScale = new Vector3(3.1f, 1.0f, 5.4f);
        hull.GetComponent<MeshRenderer>().sharedMaterial = CreatePaintMaterial(paintSh, Color.gray, true, Vector3.zero, 1f, false);

        tankTurretPivot = new GameObject("TurretPivot").transform;
        tankTurretPivot.SetParent(parent, false);
        tankTurretPivot.localPosition = new Vector3(0f, 1.55f, 0f);
        var tur = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        Destroy(tur.GetComponent<Collider>());
        tur.transform.SetParent(tankTurretPivot, false);
        tur.transform.localScale = new Vector3(2.2f, 0.45f, 2.2f);
        tur.GetComponent<MeshRenderer>().sharedMaterial = CreatePaintMaterial(paintSh, Color.gray, true, new Vector3(0f, 1.55f, 0f), 1f, false);
    }

    void BuildWheeledRecon(Transform parent, Shader paintSh, Vector3 pos)
    {
        var root = new GameObject("Showcase_WheeledRecon").transform;
        root.SetParent(parent, false);
        root.localPosition = pos;
        root.localRotation = Quaternion.Euler(0f, -135f, 0f);

        Material lowerMat = CreatePaintMaterial(paintSh, new Color(0.18f, 0.19f, 0.21f), true, new Vector3(0f, 0.82f, 0f), 1.0f, false);
        Material glacisMat = CreatePaintMaterial(paintSh, new Color(0.18f, 0.19f, 0.21f), true, new Vector3(0f, 1.15f, 1.15f), 1.0f, false);
        Material wheelMat = CreatePaintMaterial(paintSh, new Color(0.10f, 0.10f, 0.11f), false, Vector3.zero, 1.0f, false);
        Material turretMat = CreatePaintMaterial(paintSh, new Color(0.18f, 0.19f, 0.21f), true, new Vector3(0f, 1.55f, -0.15f), 1.0f, false);

        // Sloped Low-Poly chassis wedge
        var lower = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(lower.GetComponent<Collider>());
        lower.transform.SetParent(root, false);
        lower.transform.localPosition = new Vector3(0f, 0.82f, 0f);
        lower.transform.localScale = new Vector3(2.15f, 0.78f, 4.1f);
        lower.GetComponent<MeshRenderer>().sharedMaterial = lowerMat;

        var glacis = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(glacis.GetComponent<Collider>());
        glacis.transform.SetParent(root, false);
        glacis.transform.localPosition = new Vector3(0f, 1.15f, 1.15f);
        glacis.transform.localRotation = Quaternion.Euler(28f, 0f, 0f);
        glacis.transform.localScale = new Vector3(2.0f, 0.55f, 1.75f);
        glacis.GetComponent<MeshRenderer>().sharedMaterial = glacisMat;

        var tur = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(tur.GetComponent<Collider>());
        tur.transform.SetParent(root, false);
        tur.transform.localPosition = new Vector3(0f, 1.55f, -0.15f);
        tur.transform.localRotation = Quaternion.Euler(0f, 12f, 0f);
        tur.transform.localScale = new Vector3(1.35f, 0.58f, 1.65f);
        tur.GetComponent<MeshRenderer>().sharedMaterial = turretMat;

        var gun = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        Destroy(gun.GetComponent<Collider>());
        gun.transform.SetParent(tur.transform, false);
        gun.transform.localPosition = new Vector3(0f, 0.05f, 1.25f);
        gun.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        gun.transform.localScale = new Vector3(0.14f, 1.15f, 0.14f);
        gun.GetComponent<MeshRenderer>().sharedMaterial = wheelMat;

        Vector3[] wheelPos =
        {
            new Vector3(-1.18f, 0.52f,  1.25f), new Vector3(1.18f, 0.52f,  1.25f),
            new Vector3(-1.18f, 0.52f, -1.25f), new Vector3(1.18f, 0.52f, -1.25f)
        };
        foreach (var wp in wheelPos)
        {
            var w = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Destroy(w.GetComponent<Collider>());
            w.transform.SetParent(root, false);
            w.transform.localPosition = wp;
            w.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
            w.transform.localScale = new Vector3(1.04f, 0.22f, 1.04f);
            w.GetComponent<MeshRenderer>().sharedMaterial = wheelMat;
        }
    }

    void BuildCalibrationBlock(Transform parent, Shader paintSh, Vector3 pos)
    {
        var root = new GameObject("Calibration_ChamferBlock").transform;
        root.SetParent(parent, false);
        root.localPosition = pos;
        root.localRotation = Quaternion.Euler(0f, 25f, 0f);

        Material matBox = CreatePaintMaterial(paintSh, Color.gray, true, new Vector3(0f, 0.85f, 0f), 1.0f, false);
        Material matSlope = CreatePaintMaterial(paintSh, Color.gray, true, new Vector3(1.25f, 0.65f, 0f), 1.0f, false);
        var b = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(b.GetComponent<Collider>());
        b.transform.SetParent(root, false);
        b.transform.localPosition = new Vector3(0f, 0.85f, 0f);
        b.transform.localScale = new Vector3(1.7f, 1.7f, 1.7f);
        b.GetComponent<MeshRenderer>().sharedMaterial = matBox;

        var slope = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(slope.GetComponent<Collider>());
        slope.transform.SetParent(root, false);
        slope.transform.localPosition = new Vector3(1.25f, 0.65f, 0f);
        slope.transform.localRotation = Quaternion.Euler(0f, 0f, -45f);
        slope.transform.localScale = new Vector3(1.45f, 1.45f, 1.68f);
        slope.GetComponent<MeshRenderer>().sharedMaterial = matSlope;
    }

    void SyncShaderUniforms()
    {
        for (int i = 0; i < activePaintMaterials.Count; i++)
        {
            var m = activePaintMaterials[i];
            if (m == null) continue;
            m.SetFloat("_MappingMode", mappingMode);
            m.SetFloat("_PatternScale", patternScale);
            m.SetFloat("_MaskMode", smartMask ? 1f : 0f);
        }
    }

    void Update()
    {
        if (!IsActive) return;

        if (!bootstrap.IsAutomatedMode)
        {
            var kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.f9Key.wasPressedThisFrame) { ExitLab(); return; }
                if (kb.digit1Key.wasPressedThisFrame) { mappingMode = 0; SyncShaderUniforms(); }
                if (kb.digit2Key.wasPressedThisFrame) { mappingMode = 1; SyncShaderUniforms(); }
                if (kb.digit3Key.wasPressedThisFrame) { mappingMode = 2; SyncShaderUniforms(); }
                if (kb.mKey.wasPressedThisFrame) { smartMask = !smartMask; SyncShaderUniforms(); }
                if (kb.tKey.wasPressedThisFrame) pauseMotion = !pauseMotion;
                if (kb.vKey.wasPressedThisFrame)
                {
                    camMode = (CamViewMode)(((int)camMode + 1) % 3);
                    UpdateCamera(force: true);
                }
            }

            HandleCanvasDrawingInput();
            HandleCameraOrbitInput();
        }

        if (!pauseMotion)
        {
            animClock += Time.deltaTime;
            if (displayTurntable != null)
                displayTurntable.localRotation = Quaternion.Euler(0f, animClock * 8f, 0f);
            if (tankTurretPivot != null)
                tankTurretPivot.localRotation = Quaternion.Euler(0f, Mathf.Sin(animClock * 0.9f) * 30f, 0f);
            StepInfantryVat(Time.deltaTime);
        }

        if (texDirty && paintTex != null)
        {
            paintTex.SetPixels32(paintPixels);
            paintTex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            texDirty = false;
        }

        UpdateCamera(force: false);
    }

    void StepInfantryVat(float dt)
    {
        if (vatAsset == null || runClip.frameCount <= 0) return;
        float fps = vatAsset.sampleFps > 1f ? vatAsset.sampleFps : 24f;
        for (int i = 0; i < vatMaterials.Count; i++)
        {
            float tNorm = Mathf.Repeat(animClock * (fps / runClip.frameCount) * 0.85f + vatPhaseOffsets[i], 1f);
            float fPos = tNorm * runClip.frameCount;
            int fA = runClip.startFrame + (Mathf.FloorToInt(fPos) % runClip.frameCount);
            int fB = runClip.startFrame + ((Mathf.FloorToInt(fPos) + 1) % runClip.frameCount);
            float blend = fPos - Mathf.Floor(fPos);
            vatMaterials[i].SetVector("_VatFrame", new Vector4(fA, fB, blend, 0f));
        }
    }

    void HandleCanvasDrawingInput()
    {
        var mouse = Mouse.current;
        if (mouse == null || canvasDrawRect.width <= 1f) return;
        Vector2 sp = mouse.position.ReadValue();
        Vector2 guiPt = new Vector2(sp.x, Screen.height - sp.y);
        bool inside = canvasDrawRect.Contains(guiPt);
        bool drawL = mouse.leftButton.isPressed;
        bool eraseR = mouse.rightButton.isPressed;

        if (!inside || (!drawL && !eraseR))
        {
            hasLastDrawPt = false;
            return;
        }

        float u = (guiPt.x - canvasDrawRect.x) / canvasDrawRect.width;
        float v = 1f - (guiPt.y - canvasDrawRect.y) / canvasDrawRect.height;
        Vector2 curPx = new Vector2(Mathf.Clamp01(u) * (TexSize - 1), Mathf.Clamp01(v) * (TexSize - 1));
        Color32 col = eraseR ? primerColor : paletteColors[selectedColorIdx];
        int rad = eraseR ? brushRadiusPx + 5 : brushRadiusPx;

        if (hasLastDrawPt)
            DrawLineDoodle(lastDrawPx, curPx, rad, col);
        else
            StampDisc(Mathf.RoundToInt(curPx.x), Mathf.RoundToInt(curPx.y), rad, col);

        lastDrawPx = curPx;
        hasLastDrawPt = true;
        texDirty = true;
    }

    void HandleCameraOrbitInput()
    {
        var mouse = Mouse.current;
        if (mouse == null) return;
        Vector2 sp = mouse.position.ReadValue();
        Vector2 guiPt = new Vector2(sp.x, Screen.height - sp.y);

        if (mouse.rightButton.wasPressedThisFrame && !IsPointerOverGui(guiPt))
        {
            rmbDraggingCam = true;
            rmbLastScreen = sp;
        }
        if (mouse.rightButton.wasReleasedThisFrame) rmbDraggingCam = false;

        if (rmbDraggingCam && mouse.rightButton.isPressed)
        {
            Vector2 delta = sp - rmbLastScreen;
            rmbLastScreen = sp;
            orbitYaw += delta.x * 0.35f;
            orbitPitch = Mathf.Clamp(orbitPitch - delta.y * 0.25f, 6f, 72f);
        }

        float scroll = mouse.scroll.ReadValue().y;
        if (Mathf.Abs(scroll) > 0.01f && !IsPointerOverGui(guiPt))
        {
            orbitDist = Mathf.Clamp(orbitDist - scroll * 0.012f, 3.2f, 24f);
        }
    }

    void UpdateCamera(bool force)
    {
        if (bootstrap?.cameraController == null) return;
        Vector3 studioCenter = new Vector3(WorldOffsetX, WorldOffsetY, WorldOffsetZ);
        Vector3 focus = studioCenter + new Vector3(0.2f, 1.35f, 0.2f);
        float dist = orbitDist;
        float yaw = orbitYaw;
        float pitch = orbitPitch;

        if (camMode == CamViewMode.TankCloseUp && tankRootTr != null)
        {
            focus = tankRootTr.position + new Vector3(0f, 1.35f, 0f);
            if (force) { orbitDist = 6.2f; orbitYaw = 38f; orbitPitch = 18f; dist = 6.2f; yaw = 38f; pitch = 18f; }
        }
        else if (camMode == CamViewMode.InfantryCloseUp && infantryGroupTr != null)
        {
            focus = infantryGroupTr.position + new Vector3(0f, 1.15f, 0f);
            if (force) { orbitDist = 4.5f; orbitYaw = 18f; orbitPitch = 16f; dist = 4.5f; yaw = 18f; pitch = 16f; }
        }
        else if (force)
        {
            orbitDist = 12.8f; orbitYaw = 34f; orbitPitch = 21f; dist = 12.8f; yaw = 34f; pitch = 21f;
        }

        Quaternion q = Quaternion.Euler(pitch, yaw, 0f);
        Vector3 camPos = focus - (q * Vector3.forward) * dist;
        Quaternion look = Quaternion.LookRotation((focus - camPos).normalized, Vector3.up);
        bootstrap.cameraController.ApplySavedPose(camPos, look, 48f);
    }

    // -------------------------------------------------------------------------
    // 256x256 Procedural Presets & Freehand Rasterizer
    // -------------------------------------------------------------------------
    void ClearCanvasToPrimer()
    {
        for (int i = 0; i < paintPixels.Length; i++) paintPixels[i] = primerColor;
        texDirty = true;
    }

    void StampDisc(int cx, int cy, int rad, Color32 col)
    {
        int r2 = rad * rad;
        for (int dy = -rad; dy <= rad; dy++)
        {
            for (int dx = -rad; dx <= rad; dx++)
            {
                if (dx * dx + dy * dy > r2) continue;
                int px = (cx + dx) & (TexSize - 1);
                int py = (cy + dy) & (TexSize - 1);
                paintPixels[py * TexSize + px] = col;
            }
        }
    }

    void DrawLineDoodle(Vector2 p0, Vector2 p1, int rad, Color32 col)
    {
        float d = Vector2.Distance(p0, p1);
        int steps = Mathf.Max(1, Mathf.CeilToInt(d * 1.4f));
        for (int s = 0; s <= steps; s++)
        {
            Vector2 p = Vector2.Lerp(p0, p1, s / (float)steps);
            StampDisc(Mathf.RoundToInt(p.x), Mathf.RoundToInt(p.y), rad, col);
        }
    }

    void DrawDiagonalBand(int offset, int halfW, Color32 col)
    {
        for (int y = 0; y < TexSize; y++)
        {
            for (int x = 0; x < TexSize; x++)
            {
                int d = (x + y - offset + TexSize * 4) % TexSize;
                if (d < halfW * 2)
                    paintPixels[y * TexSize + x] = col;
            }
        }
    }

    void ApplyPreset(PaintPreset preset)
    {
        ClearCanvasToPrimer();
        switch (preset)
        {
            case PaintPreset.DragonEmblem:
                // Crimson tactical sash + golden emblem dragon curve + crisp cyan accents (simulates hand-drawn heraldry)
                DrawDiagonalBand(40, 12, new Color32(198, 42, 42, 255));
                DrawDiagonalBand(82, 5, new Color32(28, 32, 38, 255));
                // Sweeping golden dragon S-spine + spikes across center
                for (int i = 0; i < 64; i++)
                {
                    float t0 = i / 64f, t1 = (i + 1) / 64f;
                    Vector2 a = new Vector2(28f + t0 * 200f, 128f + Mathf.Sin(t0 * Mathf.PI * 2.2f) * 62f);
                    Vector2 b = new Vector2(28f + t1 * 200f, 128f + Mathf.Sin(t1 * Mathf.PI * 2.2f) * 62f);
                    DrawLineDoodle(a, b, 9 - Mathf.FloorToInt(t0 * 5f), new Color32(246, 204, 38, 255));
                    if (i % 5 == 2)
                    {
                        Vector2 tip = a + new Vector2(-10f, 22f * Mathf.Sign(Mathf.Cos(t0 * Mathf.PI * 2.2f)));
                        DrawLineDoodle(a, tip, 3, new Color32(245, 247, 250, 255));
                    }
                }
                // Cyan star emblem & bold strokes
                DrawLineDoodle(new Vector2(46, 198), new Vector2(96, 198), 5, new Color32(28, 224, 240, 255));
                DrawLineDoodle(new Vector2(71, 173), new Vector2(71, 223), 5, new Color32(28, 224, 240, 255));
                DrawLineDoodle(new Vector2(180, 42), new Vector2(226, 86), 5, new Color32(28, 224, 240, 255));
                break;

            case PaintPreset.DiagonalStripes:
                DrawDiagonalBand(0, 14, new Color32(244, 122, 34, 255));
                DrawDiagonalBand(64, 10, new Color32(245, 247, 250, 255));
                DrawDiagonalBand(128, 12, new Color32(42, 108, 232, 255));
                DrawDiagonalBand(192, 8, new Color32(26, 30, 36, 255));
                // Bold directional chevrons
                for (int c = 0; c < 3; c++)
                {
                    float cx = 56f + c * 74f;
                    DrawLineDoodle(new Vector2(cx - 22, 110), new Vector2(cx, 152), 6, new Color32(246, 204, 38, 255));
                    DrawLineDoodle(new Vector2(cx, 152), new Vector2(cx + 22, 110), 6, new Color32(246, 204, 38, 255));
                }
                break;

            case PaintPreset.CheckerGrid:
                int cell = 32;
                for (int y = 0; y < TexSize; y++)
                {
                    for (int x = 0; x < TexSize; x++)
                    {
                        bool odd = (((x / cell) + (y / cell)) & 1) == 0;
                        paintPixels[y * TexSize + x] = odd ? new Color32(240, 244, 248, 255) : new Color32(34, 48, 66, 255);
                        if (x % cell < 2 || y % cell < 2)
                            paintPixels[y * TexSize + x] = new Color32(226, 48, 48, 255);
                    }
                }
                DrawLineDoodle(new Vector2(16, 16), new Vector2(240, 240), 5, new Color32(246, 204, 38, 255));
                DrawLineDoodle(new Vector2(240, 16), new Vector2(16, 240), 5, new Color32(28, 224, 240, 255));
                break;

            case PaintPreset.FreehandSample:
                // Simulated natural mouse strokes across the whole canvas
                SimulateMouseLoopStroke(new Vector2(36, 52), new Vector2(215, 205), new Color32(28, 224, 240, 255), 7);
                DrawLineDoodle(new Vector2(24, 195), new Vector2(128, 86), 8, new Color32(226, 48, 48, 255));
                DrawLineDoodle(new Vector2(128, 86), new Vector2(230, 162), 8, new Color32(226, 48, 48, 255));
                DrawLineDoodle(new Vector2(58, 128), new Vector2(198, 128), 6, new Color32(246, 204, 38, 255));
                StampDisc(128, 188, 16, new Color32(245, 247, 250, 255));
                StampDisc(128, 188, 7, new Color32(26, 30, 36, 255));
                break;

            case PaintPreset.BlankPrimer:
                break;
        }
        paintTex.SetPixels32(paintPixels);
        paintTex.Apply(false, false);
        texDirty = false;
    }

    void SimulateMouseLoopStroke(Vector2 pA, Vector2 pB, Color32 col, int rad)
    {
        Vector2 prev = pA;
        for (int i = 1; i <= 40; i++)
        {
            float t = i / 40f;
            Vector2 next = Vector2.Lerp(pA, pB, t) + new Vector2(Mathf.Sin(t * Mathf.PI * 3f) * 32f, Mathf.Cos(t * Mathf.PI * 2f) * 26f);
            DrawLineDoodle(prev, next, rad, col);
            prev = next;
        }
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
        int tf = Mathf.RoundToInt(16f * s), bf = Mathf.RoundToInt(13f * s), sf = Mathf.RoundToInt(12f * s);
        if (titleStyle == null)
        {
            titleStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, richText = true };
            bodyStyle = new GUIStyle(GUI.skin.label) { richText = true, wordWrap = true };
            smallStyle = new GUIStyle(GUI.skin.label) { richText = true, wordWrap = true };
            btnStyle = new GUIStyle(GUI.skin.button) { fontStyle = FontStyle.Bold, richText = true };
        }
        titleStyle.fontSize = tf; titleStyle.normal.textColor = new Color(0.95f, 0.97f, 1f);
        bodyStyle.fontSize = bf; bodyStyle.normal.textColor = new Color(0.88f, 0.92f, 0.96f);
        smallStyle.fontSize = sf; smallStyle.normal.textColor = new Color(0.75f, 0.82f, 0.90f);
        btnStyle.fontSize = sf;
    }

    void OnGUI()
    {
        if (!IsActive) return;
        EnsureGuiStyles();
        float s = GetUiScale();

        float px = 14f * s, py = 54f * s, pw = 342f * s;
        float ph = Mathf.Min(Screen.height - py - 46f * s, 680f * s);
        panelRect = new Rect(px, py, pw, ph);

        // Top Bar
        GUI.color = new Color(0.06f, 0.09f, 0.14f, 0.92f);
        GUI.DrawTexture(new Rect(px, 8f * s, 840f * s, 38f * s), whiteTex);
        GUI.color = Color.white;
        string modeDesc = mappingMode == 0 ? "三向投影(Triplanar·无UV缝)" : (mappingMode == 1 ? "整车柱面包裹" : "原始UV对照组(看切碎)");
        GUI.Label(new Rect(px + 12f * s, 14f * s, 820f * s, 26f * s),
            $"Stage 13 自由涂鸦贴图连续性实验 | 映射: <color=#5CE1FF>{modeDesc}</color> | 遮罩: {(smartMask ? "<color=#7CFF9B>避让非装甲开</color>" : "<color=#FF9E64>全覆盖</color>")}",
            titleStyle);

        // Left Canvas Panel
        GUI.color = new Color(0.07f, 0.10f, 0.15f, 0.93f);
        GUI.DrawTexture(panelRect, whiteTex);
        GUI.color = Color.white;

        float x = px + 12f * s;
        float y = py + 10f * s;
        float cw = pw - 24f * s;

        GUI.Label(new Rect(x, y, cw, 22f * s), "<b>左键画板涂鸦 / 右键擦除（实时同步单位）</b>", bodyStyle);
        y += 24f * s;

        float texSide = Mathf.Min(cw, 240f * s);
        canvasDrawRect = new Rect(x + (cw - texSide) * 0.5f, y, texSide, texSide);
        GUI.color = new Color(0.9f, 0.9f, 0.9f, 1f);
        GUI.DrawTexture(new Rect(canvasDrawRect.x - 2f, canvasDrawRect.y - 2f, texSide + 4f, texSide + 4f), whiteTex);
        GUI.color = Color.white;
        if (paintTex != null) GUI.DrawTexture(canvasDrawRect, paintTex);
        y += texSide + 10f * s;

        // Palette swatches
        float swW = (cw - 7f * 4f * s) / 8f;
        for (int i = 0; i < paletteColors.Length; i++)
        {
            Rect r = new Rect(x + i * (swW + 4f * s), y, swW, 24f * s);
            GUI.color = i == selectedColorIdx ? Color.white : new Color(0.45f, 0.50f, 0.58f);
            GUI.DrawTexture(new Rect(r.x - 1.5f, r.y - 1.5f, r.width + 3f, r.height + 3f), whiteTex);
            GUI.color = paletteColors[i];
            GUI.DrawTexture(r, whiteTex);
            GUI.color = Color.white;
            if (GUI.Button(r, "", GUIStyle.none))
                selectedColorIdx = i;
        }
        y += 30f * s;

        // Brush size + Presets
        float b3W = (cw - 8f * s) / 3f;
        if (GUI.Button(new Rect(x, y, b3W, 24f * s), brushRadiusPx == 3 ? "[细笔]" : "细笔", btnStyle)) brushRadiusPx = 3;
        if (GUI.Button(new Rect(x + b3W + 4f * s, y, b3W, 24f * s), brushRadiusPx == 6 ? "[中笔]" : "中笔", btnStyle)) brushRadiusPx = 6;
        if (GUI.Button(new Rect(x + (b3W + 4f * s) * 2f, y, b3W, 24f * s), brushRadiusPx == 12 ? "[粗笔]" : "粗笔", btnStyle)) brushRadiusPx = 12;
        y += 30f * s;

        GUI.Label(new Rect(x, y, cw, 18f * s), "预设测试图章（一键填画板，也可继续手绘）：", smallStyle);
        y += 20f * s;
        float b2W = (cw - 6f * s) * 0.5f;
        if (GUI.Button(new Rect(x, y, b2W, 25f * s), "龙纹图腾", btnStyle)) ApplyPreset(PaintPreset.DragonEmblem);
        if (GUI.Button(new Rect(x + b2W + 6f * s, y, b2W, 25f * s), "斜条纹+箭头", btnStyle)) ApplyPreset(PaintPreset.DiagonalStripes);
        y += 28f * s;
        if (GUI.Button(new Rect(x, y, b2W, 25f * s), "编号棋盘格", btnStyle)) ApplyPreset(PaintPreset.CheckerGrid);
        if (GUI.Button(new Rect(x + b2W + 6f * s, y, b2W, 25f * s), "手绘涂鸦样例", btnStyle)) ApplyPreset(PaintPreset.FreehandSample);
        y += 28f * s;
        if (GUI.Button(new Rect(x, y, cw, 24f * s), "清空画板（底漆）", btnStyle)) ApplyPreset(PaintPreset.BlankPrimer);
        y += 32f * s;

        // Mapping Mode Buttons
        GUI.Label(new Rect(x, y, cw, 18f * s), "贴图映射方式对比 [1/2/3]：", smallStyle);
        y += 20f * s;
        if (GUI.Button(new Rect(x, y, b3W, 26f * s), mappingMode == 0 ? "[1]三向✓" : "[1]三向", btnStyle)) { mappingMode = 0; SyncShaderUniforms(); }
        if (GUI.Button(new Rect(x + b3W + 4f * s, y, b3W, 26f * s), mappingMode == 1 ? "[2]包裹✓" : "[2]包裹", btnStyle)) { mappingMode = 1; SyncShaderUniforms(); }
        if (GUI.Button(new Rect(x + (b3W + 4f * s) * 2f, y, b3W, 26f * s), mappingMode == 2 ? "[3]原UV✓" : "[3]原UV", btnStyle)) { mappingMode = 2; SyncShaderUniforms(); }
        y += 32f * s;

        GUI.Label(new Rect(x, y, cw, 18f * s), $"图案缩放比例：{patternScale:0.00}", smallStyle);
        y += 18f * s;
        float newScale = GUI.HorizontalSlider(new Rect(x, y, cw, 18f * s), patternScale, 0.22f, 1.80f);
        if (Mathf.Abs(newScale - patternScale) > 0.002f) { patternScale = newScale; SyncShaderUniforms(); }
        y += 22f * s;

        if (GUI.Button(new Rect(x, y, b2W, 26f * s), smartMask ? "[M]部件遮罩:开✓" : "[M]部件遮罩:关", btnStyle)) { smartMask = !smartMask; SyncShaderUniforms(); }
        if (GUI.Button(new Rect(x + b2W + 6f * s, y, b2W, 26f * s), pauseMotion ? "[T]转盘已停" : "[T]暂停转盘", btnStyle)) pauseMotion = !pauseMotion;
        y += 30f * s;

        string viewStr = camMode == CamViewMode.Overview ? "全景" : (camMode == CamViewMode.TankCloseUp ? "坦克" : "步兵");
        if (GUI.Button(new Rect(x, y, b2W, 26f * s), $"[V]机位:{viewStr}", btnStyle))
        {
            camMode = (CamViewMode)(((int)camMode + 1) % 3);
            UpdateCamera(force: true);
        }
        if (GUI.Button(new Rect(x + b2W + 6f * s, y, b2W, 26f * s), "退出 [F9]", btnStyle)) ExitLab();

        // Bottom shortcut bar
        GUI.color = new Color(0.05f, 0.08f, 0.12f, 0.85f);
        GUI.DrawTexture(new Rect(px, Screen.height - 34f * s, 960f * s, 26f * s), whiteTex);
        GUI.color = Color.white;
        GUI.Label(new Rect(px + 10f * s, Screen.height - 31f * s, 940f * s, 22f * s),
            "左键在画板涂鸦(实时贴图) | 画板外右键拖拽旋转/滚轮缩放 | [1]三向 [2]包裹 [3]原UV对照 | [M]部位遮罩 | [T]暂停 | [V]切近景 | [F9]退出",
            smallStyle);
    }

    // -------------------------------------------------------------------------
    // Automated Verification & Screenshot Capture (--bench13-paint)
    // -------------------------------------------------------------------------
    public void StartBenchFromArgs(string[] args)
    {
        StartCoroutine(RunBenchPaintCoroutine(args));
    }

    IEnumerator RunBenchPaintCoroutine(string[] args)
    {
        string outDir = GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, "out_13_paint"));
        bool captureShots = HasFlag("--capture-shots");
        Directory.CreateDirectory(outDir);

        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        Application.runInBackground = true;
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return null;
        yield return null;

        IsActive = true;
        EnsurePaintTexture();
        BuildScene();

        // Freeze clean turntable angles for deterministic visual verification
        pauseMotion = true;
        if (displayTurntable != null) displayTurntable.localRotation = Quaternion.identity;
        if (tankTurretPivot != null) tankTurretPivot.localRotation = Quaternion.Euler(0f, 18f, 0f);
        animClock = 0.42f;
        StepInfantryVat(0f);

        // Verify simulated freehand mouse stroke updates canvas pixels cleanly
        ApplyPreset(PaintPreset.DragonEmblem);
        Color32 beforePx = paintPixels[128 * TexSize + 64];
        SimulateMouseLoopStroke(new Vector2(64, 128), new Vector2(192, 128), new Color32(28, 224, 240, 255), 8);
        paintTex.SetPixels32(paintPixels);
        paintTex.Apply(false, false);
        texDirty = false;
        Color32 afterPx = paintPixels[128 * TexSize + 64];
        bool canvasModifiedOk = beforePx.r != afterPx.r || beforePx.g != afterPx.g || beforePx.b != afterPx.b;

        ulong checksum = 14695981039346656037UL;
        for (int i = 0; i < paintPixels.Length; i += 17)
        {
            checksum = (checksum ^ paintPixels[i].r) * 1099511628211UL;
            checksum = (checksum ^ paintPixels[i].g) * 1099511628211UL;
        }

        var shots = new (string file, PaintPreset preset, int mode, bool mask, CamViewMode cam, float scale, float yaw, float pitch, float dist, bool addFreehand)[]
        {
            ("s13_01_triplanar_overview.png", PaintPreset.DragonEmblem, 0, true, CamViewMode.Overview, 0.52f, 34f, 22f, 12.4f, true),
            ("s13_02_triplanar_tank_closeup.png", PaintPreset.DiagonalStripes, 0, true, CamViewMode.TankCloseUp, 0.48f, 218f, 18f, 6.0f, false),
            ("s13_03_triplanar_infantry_closeup.png", PaintPreset.DragonEmblem, 0, true, CamViewMode.InfantryCloseUp, 0.68f, 24f, 24f, 5.1f, true),
            ("s13_04_wrap_overview.png", PaintPreset.DiagonalStripes, 1, true, CamViewMode.Overview, 0.52f, 34f, 22f, 12.4f, false),
            ("s13_05_rawuv_control.png", PaintPreset.CheckerGrid, 2, true, CamViewMode.Overview, 0.55f, 34f, 22f, 12.4f, false),
            ("s13_06_wheeled_side_closeup.png", PaintPreset.CheckerGrid, 0, true, CamViewMode.Overview, 0.62f, 44f, 14f, 8.2f, true)
        };

        double totalSec = 0;
        int totalFrames = 0;
        var sw = new Stopwatch();

        for (int i = 0; i < shots.Length; i++)
        {
            var sh = shots[i];
            ApplyPreset(sh.preset);
            if (sh.addFreehand)
            {
                SimulateMouseLoopStroke(new Vector2(44, 128), new Vector2(210, 146), new Color32(28, 224, 240, 255), 7);
                paintTex.SetPixels32(paintPixels);
                paintTex.Apply(false, false);
                texDirty = false;
            }
            mappingMode = sh.mode;
            smartMask = sh.mask;
            patternScale = sh.scale;
            camMode = sh.cam;
            SyncShaderUniforms();
            UpdateCamera(force: true);
            orbitYaw = sh.yaw; orbitPitch = sh.pitch; orbitDist = sh.dist;
            UpdateCamera(force: false);

            for (int f = 0; f < 10; f++)
            {
                sw.Restart();
                yield return null;
                sw.Stop();
                if (f >= 2) { totalSec += sw.Elapsed.TotalSeconds; totalFrames++; }
            }

            if (captureShots)
            {
                yield return new WaitForEndOfFrame();
                var tex = ScreenCapture.CaptureScreenshotAsTexture();
                if (tex != null)
                {
                    File.WriteAllBytes(Path.Combine(outDir, sh.file), tex.EncodeToPNG());
                    Destroy(tex);
                }
            }
        }

        double avgFps = totalSec > 0.001 ? totalFrames / totalSec : 60.0;
        bool allPassed = canvasModifiedOk && activePaintMaterials.Count >= 6 && vatMaterials.Count == 3;
        string summary = string.Format(CultureInfo.InvariantCulture,
            "{{\n  \"all_passed\": {0},\n  \"canvas_modified_ok\": {1},\n  \"paint_materials\": {2},\n  \"vat_infantry_count\": {3},\n  \"canvas_checksum\": \"{4:X16}\",\n  \"render_avg_fps\": {5:0.1}\n}}\n",
            allPassed ? "true" : "false",
            canvasModifiedOk ? "true" : "false",
            activePaintMaterials.Count,
            vatMaterials.Count,
            checksum,
            avgFps);
        File.WriteAllText(Path.Combine(outDir, "bench13_paint_summary.json"), summary, new UTF8Encoding(false));
        Debug.Log($"[Stage13Bench] DONE all_passed={allPassed} mats={activePaintMaterials.Count} avgFps={avgFps:0.1}");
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
