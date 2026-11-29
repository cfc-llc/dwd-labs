using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Dwd.SimCore;

/// <summary>
/// Manages real Dwd.SimCore combined-arms Infantry V3 (W2 + ADS) and Ghillie Sniper V4
/// visuals alongside Stage 9A Object 279 tanks:
/// - Bind-pose rest-position UV0/UV1 injection (zero camo swimming on animated limbs)
/// - CapsuleCollider + SelectionRing + LOD0/LOD1 PlayableGraph mixer (Idle/Run/Fire/Fire_Kneel/Fire_Prone/Death)
/// - Live terrain + cover-boulder raycast auto-stance (Fire_Prone on flat open, Fire_Kneel behind cover)
/// - Recoil animation synced 1:1 with SimEventType.Fired projectiles
/// </summary>
public class Stage9AInfantrySquads : MonoBehaviour
{
    [Header("Scale & Assets")]
    public float infantryScale = 1.15f;
    public float modelYawOffsetDeg = 180f;

    public GameObject infantryLod0Prefab;
    public GameObject infantryLod1Prefab;
    public GameObject sniperLod0Prefab;
    public GameObject sniperLod1Prefab;
    public GameObject emotoLod0Prefab;
    public GameObject emotoLod1Prefab;

    [Header("Materials")]
    public Material blueInfantryUniformMat;
    public Material redInfantryUniformMat;
    public Material blueSniperUniformMat;
    public Material redSniperUniformMat;
    public Material skinMat;
    public Material bootsMat;
    public Material gearMat;
    public Material gunMetalMat;
    public Material opticsMat;
    public Material coverRockMat;
    public Material unlitFxMaterial;
    public Material groundMarkMaterial;
    public Material emotoBodyMat;
    public Material emotoFrameMat;
    public Material emotoTireMat;
    public Material emotoSeatMat;
    public Material emotoMetalMat;
    public Material emotoAccentMat;
    public Material emotoOpticsMat;

    [Header("Animation Clips")]
    public AnimationClip infIdleClip;
    public AnimationClip infRunClip;
    public AnimationClip infFireClip;
    public AnimationClip infDeathClip;
    public AnimationClip snpIdleClip;
    public AnimationClip snpRunClip;
    public AnimationClip snpFireKneelClip;
    public AnimationClip snpFireProneClip;
    public AnimationClip snpDeathClip;

    [Serializable]
    public struct SniperStanceReport
    {
        public string name;
        public string team;
        public string stance;
        public string reason;
        public float slopeDeg;
        public float maxPlaneErrM;
        public bool proneLosClear;
        public bool kneelLosClear;
        public Vector3 worldPos;
    }

    internal sealed class LodMixer
    {
        public PlayableGraph Graph;
        public AnimationMixerPlayable Mixer;
        public AnimationClip[] Clips;
        public string[] Names;
        public AnimationClipPlayable[] Playables;
        public int ActiveIdx = -1;
    }

    public sealed class SoldierVisual
    {
        public int UnitId;
        public UnitKind Kind;
        public Team Team;
        public GameObject Root;
        public LineRenderer SelectionRing;
        public Collider PickCollider;
        public Vector3 GroundPos;
        public Vector3 AimWorldPos;
        public bool WasAlive = true;
        public bool WasFiring;
        public bool WasMounted;
        public bool ShotPlaying;
        public float ShotTime;
        public float LoopTime;
        public float DeathTime;
        public bool DeathDone;
        public string CurrentAnim = "";
        public Vector3 ChosenStancePos;
        public string ChosenStance = "Fire_Prone";
        public Vector3 ProneNormal = Vector3.up;
        public Vector3 DeathNormal = Vector3.up;
        public float DeathY;
        public float LastEvalAimYaw = 9999f;
        public float LastEvalTime = -10f;
        public string LastEvalReason = "";
        public float LastSlopeDeg;
        public bool LastProneLos;
        public bool LastKneelLos;
        public bool HasPrevFootPos;
        public Vector2 PrevFootXZ;
        public float FootstepDist;
        public bool NextFootRight;
        public Transform ContactShadow;
        public MeshRenderer ContactShadowRenderer;
        public bool HasVisPose;
        public Vector2 VisXZ;
        public float VisYawDeg;
        internal LodMixer Lod0;
        internal LodMixer Lod1;
        internal Stage9AProceduralRider.SoldierRigBindings BindingsLod0;
        internal Stage9AProceduralRider.SoldierRigBindings BindingsLod1;
    }

    public sealed class WheelEntry
    {
        public Transform WheelTf;
        public Quaternion BaseLocalRot;
        public Vector3 AxleLocal;
        public MeshRenderer BlurRenderer;
        public Material BlurMat;
    }

    public sealed class BikeVisual
    {
        public int BikeId;
        public GameObject Root;
        public Light HeadlightSpot;
        public Vector3 GroundPos;
        public float LastWheelDist;
        public float MarkWheelDist;
        public float DustCooldown;
        public Transform ContactShadow;
        public bool HasVisPose;
        public Vector2 VisXZ;
        public float VisYawDeg;
        public bool WasAirborne;
        public readonly List<WheelEntry> Wheels = new List<WheelEntry>(4);
        public Stage9AProceduralRider.VehicleRideSockets Sockets;
        public readonly Stage9AGroundMarks.TrackRibbonState TireRibbon = new Stage9AGroundMarks.TrackRibbonState(1);
    }

    readonly List<SoldierVisual> soldiers = new List<SoldierVisual>();
    readonly List<BikeVisual> bikes = new List<BikeVisual>();
    readonly Dictionary<int, BikeVisual> bikeById = new Dictionary<int, BikeVisual>();
    readonly List<GameObject> coverBoulders = new List<GameObject>();
    readonly Dictionary<Mesh, Mesh> restPosMeshCache = new Dictionary<Mesh, Mesh>();
    Transform bouldersContainer;
    Stage9AGroundMarks groundMarks;
    Stage9AVfxController vfxController;
    Material runtimeMarkMat;
    Mesh soldierContactShadowMesh;
    Mesh bikeContactShadowMesh;
    Mesh wheelSpinBlurMesh;

    bool headlightsEnabled = true;

    public void SetPresentationHooks(Stage9AGroundMarks marks, Stage9AVfxController vfx)
    {
        groundMarks = marks;
        vfxController = vfx;
    }

    public void SetHeadlightsEnabled(bool on)
    {
        headlightsEnabled = on;
        for (int i = 0; i < bikes.Count; i++)
        {
            var spot = bikes[i].HeadlightSpot;
            if (spot != null)
            {
                spot.enabled = on;
                spot.intensity = on ? 150f : 0f;
            }
        }
        if (emotoOpticsMat != null && emotoOpticsMat.HasProperty("_EmissiveStrength"))
            emotoOpticsMat.SetFloat("_EmissiveStrength", on ? 1.25f : 0f);
    }

    Material GetGroundMarkMat()
    {
        if (groundMarkMaterial != null) return groundMarkMaterial;
        if (runtimeMarkMat == null)
        {
            Shader sh = Shader.Find("Universal Render Pipeline/Particles/Unlit") ?? Shader.Find("Sprites/Default");
            runtimeMarkMat = new Material(sh) { name = "Mat_Stage9A_ContactFallback" };
            if (runtimeMarkMat.HasProperty("_Surface")) runtimeMarkMat.SetFloat("_Surface", 1f);
            if (runtimeMarkMat.HasProperty("_Cull")) runtimeMarkMat.SetFloat("_Cull", 0f);
            if (runtimeMarkMat.HasProperty("_ZWrite")) runtimeMarkMat.SetInt("_ZWrite", 0);
            runtimeMarkMat.renderQueue = 3000;
        }
        return runtimeMarkMat;
    }

    public void Clear()
    {
        for (int i = 0; i < soldiers.Count; i++)
        {
            var sv = soldiers[i];
            if (sv.Lod0 != null && sv.Lod0.Graph.IsValid()) sv.Lod0.Graph.Destroy();
            if (sv.Lod1 != null && sv.Lod1.Graph.IsValid()) sv.Lod1.Graph.Destroy();
        }
        soldiers.Clear();

        for (int i = 0; i < bikes.Count; i++)
        {
            if (bikes[i].Root != null) Destroy(bikes[i].Root);
        }
        bikes.Clear();
        bikeById.Clear();

        for (int i = 0; i < coverBoulders.Count; i++)
        {
            if (coverBoulders[i] != null) Destroy(coverBoulders[i]);
        }
        coverBoulders.Clear();

        if (bouldersContainer != null)
        {
            Destroy(bouldersContainer.gameObject);
            bouldersContainer = null;
        }
    }

    public void BuildCoverBoulders()
    {
        for (int i = 0; i < coverBoulders.Count; i++)
            if (coverBoulders[i] != null) Destroy(coverBoulders[i]);
        coverBoulders.Clear();
        if (bouldersContainer != null)
            Destroy(bouldersContainer.gameObject);

        var go = new GameObject("Stage9A_CoverBoulders");
        bouldersContainer = go.transform;
        bouldersContainer.SetParent(transform, false);

        // Low terracotta desert cover boulders near central road & flank positions (~0.91m net height: blocks 0.59m prone LoS, clears 1.35m kneel LoS)
        SpawnCoverBoulder("Blue_SniperCoverBoulder", new Vector2(-30.40f, -46.8f), new Vector3(1.40f, 1.35f, 1.30f), 14f);
        SpawnCoverBoulder("Red_SniperCoverBoulder",  new Vector2(-22.50f, -46.8f), new Vector3(1.40f, 1.35f, 1.30f), -18f);
        SpawnCoverBoulder("Blue_FlankCoverBoulder",  new Vector2(-22.20f, -68.2f), new Vector3(1.40f, 1.35f, 1.30f), 32f);
        SpawnCoverBoulder("Red_FlankCoverBoulder",   new Vector2(12.20f,   7.2f),  new Vector3(1.40f, 1.35f, 1.30f), -35f);
        Physics.SyncTransforms();
    }

    void SpawnCoverBoulder(string name, Vector2 simXZ, Vector3 sizeXYZ, float yawDeg)
    {
        float gy = Stage9ARtsBootstrap.SampleTerrainY(simXZ.x, simXZ.y);
        Mesh mesh = BuildFacetedCoverRockMesh(name + "_Mesh", sizeXYZ);
        var go = new GameObject(name);
        go.transform.SetParent(bouldersContainer, false);
        go.transform.position = new Vector3(simXZ.x, gy - 0.14f, simXZ.y);
        go.transform.rotation = Quaternion.Euler(0f, yawDeg, 0f);
        go.layer = Stage8Layers.Solid;

        var mf = go.AddComponent<MeshFilter>();
        mf.sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        if (coverRockMat != null)
        {
            mr.sharedMaterial = coverRockMat;
        }
        else
        {
            var fallback = new Material(Shader.Find("Stage8F/Tank") ?? Shader.Find("Universal Render Pipeline/Lit"));
            fallback.SetColor("_BaseColor", new Color(0.56f, 0.24f, 0.12f));
            fallback.SetFloat("_Roughness", 0.92f);
            mr.sharedMaterial = fallback;
        }
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
        mr.receiveShadows = true;

        var mc = go.AddComponent<MeshCollider>();
        mc.sharedMesh = mesh;
        coverBoulders.Add(go);
    }

    static Mesh BuildFacetedCoverRockMesh(string name, Vector3 sizeXYZ)
    {
        float phi = (1f + Mathf.Sqrt(5f)) * 0.5f;
        Vector3[] baseVerts =
        {
            new Vector3(-1f,  phi, 0f), new Vector3( 1f,  phi, 0f), new Vector3(-1f, -phi, 0f), new Vector3( 1f, -phi, 0f),
            new Vector3( 0f, -1f,  phi), new Vector3( 0f,  1f,  phi), new Vector3( 0f, -1f, -phi), new Vector3( 0f,  1f, -phi),
            new Vector3( phi,  0f, -1f), new Vector3( phi,  0f,  1f), new Vector3(-phi,  0f, -1f), new Vector3(-phi,  0f,  1f),
        };
        int[] tris =
        {
            0,11,5, 0,5,1, 0,1,7, 0,7,10, 0,10,11,
            1,5,9, 5,11,4, 11,10,2, 10,7,6, 7,1,8,
            3,9,4, 3,4,2, 3,2,6, 3,6,8, 3,8,9,
            4,9,5, 2,4,11, 6,2,10, 8,6,7, 9,8,1,
        };

        var verts = new Vector3[tris.Length];
        var indices = new int[tris.Length];
        var cols = new Color32[tris.Length];
        for (int i = 0; i < tris.Length; i++)
        {
            Vector3 v = baseVerts[tris[i]].normalized * 0.5f;
            v.x *= sizeXYZ.x * (1f + 0.14f * Mathf.Sin(v.z * 5f));
            v.z *= sizeXYZ.z * (1f + 0.12f * Mathf.Cos(v.x * 5f));
            v.y = Mathf.Max(0f, (v.y + 0.35f) * sizeXYZ.y);
            verts[i] = v;
            indices[i] = i;
            cols[i] = new Color32(142, 62, 32, 255);
        }

        var mesh = new Mesh { name = name };
        mesh.vertices = verts;
        mesh.triangles = indices;
        mesh.colors32 = cols;
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    public SoldierVisual CreateSoldierVisual(int unitId, UnitKind kind, Team team, Transform parent)
    {
        bool isRifle = kind == UnitKind.Rifleman;
        GameObject lod0Prefab = isRifle ? infantryLod0Prefab : sniperLod0Prefab;
        GameObject lod1Prefab = isRifle ? infantryLod1Prefab : sniperLod1Prefab;
        if (lod0Prefab == null) return null;

        var root = new GameObject($"Soldier_{team}_{kind}_{unitId:D2}");
        root.transform.SetParent(parent, false);
        root.transform.localScale = Vector3.one * infantryScale;
        root.layer = Stage8Layers.Solid;

        // Pick collider (capsule covering standing silhouette)
        var cap = root.AddComponent<CapsuleCollider>();
        cap.center = new Vector3(0f, 0.95f, 0f);
        cap.radius = 0.58f;
        cap.height = 1.95f;

        // Selection ring (FX layer excluded from planar reflection + renderQueue > water)
        var ringGo = new GameObject("SelectionRing");
        ringGo.layer = Stage8Layers.FX;
        ringGo.transform.SetParent(root.transform, false);
        var lr = ringGo.AddComponent<LineRenderer>();
        lr.useWorldSpace = false;
        lr.loop = true;
        lr.widthMultiplier = 0.14f;
        lr.positionCount = 24;
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        lr.receiveShadows = false;
        var ringMat = unlitFxMaterial != null
            ? new Material(unlitFxMaterial)
            : new Material(Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default"));
        ringMat.color = new Color(0.22f, 1f, 0.38f, 0.95f);
        ringMat.renderQueue = 3150;
        lr.material = ringMat;
        for (int s = 0; s < 24; s++)
        {
            float ang = s * Mathf.PI * 2f / 24f;
            lr.SetPosition(s, new Vector3(Mathf.Cos(ang) * 0.92f, 0.16f, Mathf.Sin(ang) * 0.92f));
        }
        lr.enabled = false;

        GameObject lod0 = Instantiate(lod0Prefab, root.transform, false);
        lod0.name = "LOD0";
        ApplySoldierMaterials(lod0, kind, team);
        var bind0 = Stage9AProceduralRider.BindSoldierRig(lod0);
        LodMixer m0 = CreateMixerGraph(lod0, isRifle);

        LodMixer m1 = null;
        Stage9AProceduralRider.SoldierRigBindings bind1 = null;
        var lodGroup = root.AddComponent<LODGroup>();
        var r0 = lod0.GetComponentsInChildren<Renderer>(true);
        if (lod1Prefab != null)
        {
            GameObject lod1 = Instantiate(lod1Prefab, root.transform, false);
            lod1.name = "LOD1";
            ApplySoldierMaterials(lod1, kind, team);
            bind1 = Stage9AProceduralRider.BindSoldierRig(lod1);
            m1 = CreateMixerGraph(lod1, isRifle);
            var r1 = lod1.GetComponentsInChildren<Renderer>(true);
            lodGroup.SetLODs(new[]
            {
                new LOD(0.06f, r0),
                new LOD(0.004f, r1),
            });
        }
        else
        {
            lodGroup.SetLODs(new[] { new LOD(0.004f, r0) });
        }
        lodGroup.RecalculateBounds();

        var sv = new SoldierVisual
        {
            UnitId = unitId,
            Kind = kind,
            Team = team,
            Root = root,
            SelectionRing = lr,
            PickCollider = cap,
            WasAlive = true,
            LoopTime = (unitId * 0.17f) % 1.0f,
            Lod0 = m0,
            Lod1 = m1,
            BindingsLod0 = bind0,
            BindingsLod1 = bind1,
        };
        soldiers.Add(sv);

        if (soldierContactShadowMesh == null)
        {
            soldierContactShadowMesh = Stage9AGroundMarks.CreateContactShadowMesh(
                "SoldierContactAO",
                new Stage9AGroundMarks.ShadowRectSpec(0f, 0f, 0.20f, 0.18f, 0.48f, 0.44f, 0.52f));
        }
        var csGo = new GameObject("ContactAO");
        csGo.transform.SetParent(root.transform, false);
        csGo.transform.localPosition = new Vector3(0f, 0.028f, 0f);
        var csMf = csGo.AddComponent<MeshFilter>();
        csMf.sharedMesh = soldierContactShadowMesh;
        var csMr = csGo.AddComponent<MeshRenderer>();
        csMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        csMr.receiveShadows = false;
        csMr.sharedMaterial = GetGroundMarkMat();
        sv.ContactShadow = csGo.transform;
        sv.ContactShadowRenderer = csMr;

        ApplyPoseToMixers(sv, "Idle", sv.LoopTime);
        return sv;
    }

    static Mesh CreateSpinBlurDiscMesh()
    {
        const int segs = 24;
        const float innerR = 0.080f;
        const float outerR = 0.258f;
        var verts = new List<Vector3>(segs * 4 * 2);
        var norms = new List<Vector3>(segs * 4 * 2);
        var cols = new List<Color32>(segs * 4 * 2);
        var tris = new List<int>(segs * 6 * 2);

        float[] sideXs = { -0.024f, 0.024f };
        for (int sIdx = 0; sIdx < sideXs.Length; sIdx++)
        {
            float sx = sideXs[sIdx];
            Vector3 nx = new Vector3(sx < 0f ? -1f : 1f, 0f, 0f);
            for (int i = 0; i < segs; i++)
            {
                float a0 = i * Mathf.PI * 2f / segs;
                float a1 = (i + 1) * Mathf.PI * 2f / segs;
                // 6 rotational spoke streaks around wheel
                float streak = 0.5f + 0.5f * Mathf.Cos(i * (6f * Mathf.PI * 2f / segs));
                float aIn = Mathf.Lerp(0.18f, 0.85f, streak);
                float aOut = Mathf.Lerp(0.08f, 0.45f, streak);
                Color32 cIn = new Color(0.065f, 0.068f, 0.074f, aIn);
                Color32 cOut = new Color(0.045f, 0.048f, 0.052f, aOut);

                int b = verts.Count;
                verts.Add(new Vector3(sx, Mathf.Sin(a0) * innerR, Mathf.Cos(a0) * innerR)); cols.Add(cIn);
                verts.Add(new Vector3(sx, Mathf.Sin(a0) * outerR, Mathf.Cos(a0) * outerR)); cols.Add(cOut);
                verts.Add(new Vector3(sx, Mathf.Sin(a1) * outerR, Mathf.Cos(a1) * outerR)); cols.Add(cOut);
                verts.Add(new Vector3(sx, Mathf.Sin(a1) * innerR, Mathf.Cos(a1) * innerR)); cols.Add(cIn);
                for (int k = 0; k < 4; k++) norms.Add(nx);
                tris.AddRange(new[] { b + 0, b + 1, b + 2, b + 0, b + 2, b + 3 });
            }
        }
        var m = new Mesh { name = "EMoto_SpinBlurDisc" };
        m.SetVertices(verts);
        m.SetNormals(norms);
        m.SetColors(cols);
        m.SetTriangles(tris, 0, true);
        return m;
    }

    void BindBikeWheels(GameObject lodGo, Transform rootTf, List<WheelEntry> wheels)
    {
        if (lodGo == null) return;
        if (wheelSpinBlurMesh == null) wheelSpinBlurMesh = CreateSpinBlurDiscMesh();

        var allTfs = lodGo.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < allTfs.Length; i++)
        {
            var t = allTfs[i];
            if (!t.name.Contains("Wheel_Front") && !t.name.Contains("Wheel_Rear")) continue;

            Vector3 axleLocal = t.InverseTransformDirection(rootTf.right).normalized;
            if (axleLocal.sqrMagnitude < 1e-4f) axleLocal = Vector3.right;

            var blurGo = new GameObject("SpinBlur");
            blurGo.transform.SetParent(t, false);
            blurGo.transform.localPosition = Vector3.zero;
            blurGo.transform.localRotation = Quaternion.FromToRotation(Vector3.right, axleLocal);
            blurGo.layer = Stage8Layers.Solid;
            var bmf = blurGo.AddComponent<MeshFilter>();
            bmf.sharedMesh = wheelSpinBlurMesh;
            var bmr = blurGo.AddComponent<MeshRenderer>();
            bmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            bmr.receiveShadows = false;
            var bmat = new Material(GetGroundMarkMat()) { name = "Mat_EMoto_SpinBlur" };
            bmat.color = new Color(1f, 1f, 1f, 0f);
            if (bmat.HasProperty("_BaseColor")) bmat.SetColor("_BaseColor", new Color(1f, 1f, 1f, 0f));
            bmr.sharedMaterial = bmat;
            bmr.enabled = false;

            wheels.Add(new WheelEntry
            {
                WheelTf = t,
                BaseLocalRot = t.localRotation,
                AxleLocal = axleLocal,
                BlurRenderer = bmr,
                BlurMat = bmat,
            });
        }
    }

    public BikeVisual CreateBikeVisual(int bikeId, Transform parent)
    {
        if (emotoLod0Prefab == null) return null;
        var root = new GameObject($"EMoto_{bikeId:D2}");
        root.transform.SetParent(parent, false);
        root.transform.localScale = Vector3.one * infantryScale;
        root.layer = Stage8Layers.Solid;

        var visualYaw = new GameObject("VisualYaw");
        visualYaw.transform.SetParent(root.transform, false);
        visualYaw.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);

        var wheels = new List<WheelEntry>(4);
        GameObject lod0 = Instantiate(emotoLod0Prefab, visualYaw.transform, false);
        lod0.name = "LOD0";
        ApplyEMotoMaterials(lod0);
        BindBikeWheels(lod0, root.transform, wheels);
        var lodGroup = root.AddComponent<LODGroup>();
        var r0 = lod0.GetComponentsInChildren<Renderer>(true);
        if (emotoLod1Prefab != null)
        {
            GameObject lod1 = Instantiate(emotoLod1Prefab, visualYaw.transform, false);
            lod1.name = "LOD1";
            ApplyEMotoMaterials(lod1);
            BindBikeWheels(lod1, root.transform, wheels);
            var r1 = lod1.GetComponentsInChildren<Renderer>(true);
            lodGroup.SetLODs(new[] { new LOD(0.06f, r0), new LOD(0.004f, r1) });
        }
        else
        {
            lodGroup.SetLODs(new[] { new LOD(0.004f, r0) });
        }
        lodGroup.RecalculateBounds();

        if (bikeContactShadowMesh == null)
        {
            bikeContactShadowMesh = Stage9AGroundMarks.CreateContactShadowMesh(
                "BikeContactAO",
                new Stage9AGroundMarks.ShadowRectSpec(0f, 0.01f, 0.10f, 0.62f, 0.28f, 0.92f, 0.44f),
                new Stage9AGroundMarks.ShadowRectSpec(0f,  0.68f, 0.08f, 0.20f, 0.22f, 0.36f, 0.56f),
                new Stage9AGroundMarks.ShadowRectSpec(0f, -0.66f, 0.09f, 0.22f, 0.24f, 0.38f, 0.56f));
        }
        var baoGo = new GameObject("ContactAO");
        baoGo.transform.SetParent(root.transform, false);
        baoGo.transform.localPosition = new Vector3(0f, 0.026f, 0f);
        var baoMf = baoGo.AddComponent<MeshFilter>();
        baoMf.sharedMesh = bikeContactShadowMesh;
        var baoMr = baoGo.AddComponent<MeshRenderer>();
        baoMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        baoMr.receiveShadows = false;
        baoMr.sharedMaterial = GetGroundMarkMat();

        Transform MakeSocket(string n, Vector3 lp)
        {
            var g = new GameObject(n).transform;
            g.SetParent(root.transform, false);
            g.localPosition = lp;
            return g;
        }
        var sockets = new Stage9AProceduralRider.VehicleRideSockets
        {
            VehicleRoot = root.transform,
            Seat = MakeSocket("Seat", new Vector3(0f, 0.85f, -0.22f)),
            GripL = MakeSocket("GripL", new Vector3(-0.34f, 1.03f, 0.40f)),
            GripR = MakeSocket("GripR", new Vector3(0.34f, 1.03f, 0.40f)),
            PegL = MakeSocket("PegL", new Vector3(-0.21f, 0.34f, -0.05f)),
            PegR = MakeSocket("PegR", new Vector3(0.21f, 0.34f, -0.05f)),
        };

        var hlGo = new GameObject("HeadlightSpot");
        hlGo.transform.SetParent(root.transform, false);
        hlGo.transform.localPosition = new Vector3(0f, 0.92f, 0.58f);
        hlGo.transform.localRotation = Quaternion.LookRotation(new Vector3(0f, -0.22f, 1f).normalized, Vector3.up);
        var hlSpot = hlGo.AddComponent<Light>();
        hlSpot.type = LightType.Spot;
        hlSpot.color = new Color(1.0f, 0.94f, 0.78f);
        hlSpot.range = 42f;
        hlSpot.spotAngle = 40f;
        hlSpot.innerSpotAngle = 19f;
        hlSpot.shadows = LightShadows.None;
        hlSpot.intensity = headlightsEnabled ? 150f : 0f;
        hlSpot.enabled = headlightsEnabled;

        var bv = new BikeVisual { BikeId = bikeId, Root = root, HeadlightSpot = hlSpot, Sockets = sockets, ContactShadow = baoGo.transform };
        bv.Wheels.AddRange(wheels);
        bikes.Add(bv);
        bikeById[bikeId] = bv;
        return bv;
    }

    public void UpdateBikeVisual(BikeVisual bv, in BikeSnapshot prev, in BikeSnapshot curr, float alpha, float frameDt = 0f)
    {
        if (bv == null || bv.Root == null) return;
        float rawX = Mathf.Lerp(Stage9ARtsBootstrap.ToFloat(prev.Pos.X), Stage9ARtsBootstrap.ToFloat(curr.Pos.X), alpha);
        float rawZ = Mathf.Lerp(Stage9ARtsBootstrap.ToFloat(prev.Pos.Z), Stage9ARtsBootstrap.ToFloat(curr.Pos.Z), alpha);
        float rawYawDeg = Mathf.LerpAngle(Stage9ARtsBootstrap.ToFloat(prev.Yaw) * Mathf.Rad2Deg, Stage9ARtsBootstrap.ToFloat(curr.Yaw) * Mathf.Rad2Deg, alpha);

        float wdPrev = Stage9ARtsBootstrap.ToFloat(prev.WheelDist);
        float wdCurr = Stage9ARtsBootstrap.ToFloat(curr.WheelDist);
        float wheelDist = Mathf.Lerp(wdPrev, wdCurr, alpha);
        float bikeSpeed = Mathf.Abs(wdCurr - wdPrev) / 0.05f;
        bool isAirborne = curr.Airborne != 0 || (prev.Airborne != 0 && alpha < 0.999f);

        Vector2 rawXZ = new Vector2(rawX, rawZ);
        if (frameDt <= 0f || !bv.HasVisPose || (rawXZ - bv.VisXZ).sqrMagnitude > 16f || isAirborne || bv.WasAirborne != (curr.Airborne != 0))
        {
            bv.VisXZ = rawXZ;
            bv.VisYawDeg = rawYawDeg;
            bv.HasVisPose = true;
        }
        else
        {
            if (bikeSpeed >= 0.25f || (rawXZ - bv.VisXZ).magnitude >= 0.06f)
                bv.VisXZ = Vector2.Lerp(bv.VisXZ, rawXZ, Mathf.Clamp01(frameDt * 22f));
            if (bikeSpeed >= 0.25f || Mathf.Abs(Mathf.DeltaAngle(rawYawDeg, bv.VisYawDeg)) >= 2.0f)
                bv.VisYawDeg = Mathf.LerpAngle(bv.VisYawDeg, rawYawDeg, Mathf.Clamp01(frameDt * 22f));
        }

        float x = bv.VisXZ.x;
        float z = bv.VisXZ.y;
        float yawRad = bv.VisYawDeg * Mathf.Deg2Rad;
        Vector3 fwd = new Vector3(Mathf.Cos(yawRad), 0f, Mathf.Sin(yawRad));
        if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
        else fwd.Normalize();
        Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;

        float fx = x + fwd.x * (0.68f * infantryScale), fz = z + fwd.z * (0.68f * infantryScale);
        float rx = x - fwd.x * (0.66f * infantryScale), rz = z - fwd.z * (0.66f * infantryScale);
        Stage9ARtsBootstrap.SampleGroundSurface(fx, fz, out float yF, out _, out _);
        Stage9ARtsBootstrap.SampleGroundSurface(rx, rz, out float yR, out _, out bool rearRoad);
        Stage9ARtsBootstrap.SampleGroundSurface(x, z, out float yC, out _, out bool centerRoad);

        if (isAirborne)
        {
            float worldY = Mathf.Lerp(Stage9ARtsBootstrap.ToFloat(prev.WorldY), Stage9ARtsBootstrap.ToFloat(curr.WorldY), alpha);
            float pitchDeg = -Mathf.Lerp(Stage9ARtsBootstrap.ToFloat(prev.PitchRad), Stage9ARtsBootstrap.ToFloat(curr.PitchRad), alpha) * Mathf.Rad2Deg;
            bv.Root.transform.SetPositionAndRotation(
                new Vector3(x, worldY, z),
                Quaternion.LookRotation(fwd, Vector3.up) * Quaternion.Euler(pitchDeg, 0f, 0f));
        }
        else
        {
            float avgY = Mathf.Max(yC, (yF + yR) * 0.5f) - ((centerRoad || rearRoad) ? 0.004f : 0.020f);
            Vector3 slopeFwd = new Vector3(fx - rx, yF - yR, fz - rz);
            if (slopeFwd.sqrMagnitude < 1e-4f) slopeFwd = fwd;
            else slopeFwd.Normalize();

            float leanDeg = curr.RiderUnitId >= 0
                ? Mathf.Lerp(Stage9ARtsBootstrap.ToFloat(prev.RollRad), Stage9ARtsBootstrap.ToFloat(curr.RollRad), alpha) * Mathf.Rad2Deg
                : (bikeSpeed > 0.20f ? 0f : 5f);
            bv.Root.transform.SetPositionAndRotation(
                new Vector3(x, avgY, z),
                Quaternion.LookRotation(slopeFwd, Vector3.up) * Quaternion.Euler(0f, 0f, leanDeg));

            if (bv.WasAirborne && curr.Airborne == 0 && frameDt > 0f && vfxController != null)
            {
                vfxController.SpawnTrackDust(new Vector3(rx, yR + 0.16f, rz));
                vfxController.SpawnTrackDust(new Vector3(fx, yF + 0.16f, fz));
            }
        }
        bv.WasAirborne = curr.Airborne != 0;
        bv.GroundPos = bv.Root.transform.position;

        float angleDeg = (wheelDist / (0.33f * infantryScale)) * Mathf.Rad2Deg;
        float blurAlpha = Mathf.SmoothStep(2.2f, 10.5f, bikeSpeed) * 0.30f;

        for (int i = 0; i < bv.Wheels.Count; i++)
        {
            var w = bv.Wheels[i];
            if (w.WheelTf != null)
                w.WheelTf.localRotation = w.BaseLocalRot * Quaternion.AngleAxis(angleDeg, w.AxleLocal);
            if (w.BlurRenderer != null && w.BlurMat != null)
            {
                bool showBlur = blurAlpha > 0.015f;
                w.BlurRenderer.enabled = showBlur;
                if (showBlur)
                {
                    var c = new Color(1f, 1f, 1f, blurAlpha);
                    w.BlurMat.color = c;
                    if (w.BlurMat.HasProperty("_BaseColor")) w.BlurMat.SetColor("_BaseColor", c);
                }
            }
        }

        if (frameDt > 0f && !isAirborne)
        {
            if (wheelDist - bv.MarkWheelDist >= 0.38f)
            {
                bv.MarkWheelDist = wheelDist;
                groundMarks?.EmitBikeTireSegment(bv.TireRibbon, new Vector3(rx, yR, rz), fwd, right, Stage9ARtsBootstrap.SampleGroundSurface);
            }
            bv.DustCooldown -= frameDt;
            if (!rearRoad && bikeSpeed > 2.5f && bv.DustCooldown <= 0f && vfxController != null)
            {
                bv.DustCooldown = 0.24f;
                vfxController.SpawnTrackDust(new Vector3(rx, yR + 0.14f, rz));
            }
        }
        bv.LastWheelDist = wheelDist;
    }

    void ApplyEMotoMaterials(GameObject go)
    {
        var mrs = go.GetComponentsInChildren<MeshRenderer>(true);
        for (int i = 0; i < mrs.Length; i++)
        {
            var mr = mrs[i];
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            mr.receiveShadows = true;
            var orig = mr.sharedMaterials;
            var mapped = new Material[orig.Length];
            for (int m = 0; m < orig.Length; m++)
            {
                string mn = orig[m] != null ? orig[m].name : "";
                if (mn.Contains("Frame")) mapped[m] = emotoFrameMat;
                else if (mn.Contains("Tire")) mapped[m] = emotoTireMat;
                else if (mn.Contains("Seat")) mapped[m] = emotoSeatMat;
                else if (mn.Contains("Metal")) mapped[m] = emotoMetalMat;
                else if (mn.Contains("Accent")) mapped[m] = emotoAccentMat;
                else if (mn.Contains("Optics")) mapped[m] = emotoOpticsMat;
                else mapped[m] = emotoBodyMat;
            }
            mr.sharedMaterials = mapped;
        }
    }

    LodMixer CreateMixerGraph(GameObject targetGo, bool isRifle)
    {
        var anim = targetGo.GetComponentInChildren<Animator>();
        if (anim == null) anim = targetGo.AddComponent<Animator>();

        AnimationClip[] clips = isRifle
            ? new[] { infIdleClip, infRunClip, infFireClip, infDeathClip }
            : new[] { snpIdleClip, snpRunClip, snpFireKneelClip, snpFireProneClip, snpDeathClip };
        string[] names = isRifle
            ? new[] { "Idle", "Run", "Fire", "Death" }
            : new[] { "Idle", "Run", "Fire_Kneel", "Fire_Prone", "Death" };

        var graph = PlayableGraph.Create($"Graph_{targetGo.name}");
        graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
        var mixer = AnimationMixerPlayable.Create(graph, clips.Length);
        var playables = new AnimationClipPlayable[clips.Length];
        for (int i = 0; i < clips.Length; i++)
        {
            if (clips[i] == null) continue;
            var cp = AnimationClipPlayable.Create(graph, clips[i]);
            cp.SetSpeed(0.0);
            graph.Connect(cp, 0, mixer, i);
            mixer.SetInputWeight(i, i == 0 ? 1f : 0f);
            playables[i] = cp;
        }
        var output = AnimationPlayableOutput.Create(graph, "Anim", anim);
        output.SetSourcePlayable(mixer);
        graph.Play();
        graph.Evaluate(0f);

        return new LodMixer
        {
            Graph = graph,
            Mixer = mixer,
            Clips = clips,
            Names = names,
            Playables = playables,
            ActiveIdx = 0
        };
    }

    public void UpdateSoldierVisual(SoldierVisual sv, in TankSnapshot prev, in TankSnapshot curr, float alpha, float frameDt)
    {
        if (sv == null || sv.Root == null) return;

        float rawX = Mathf.Lerp(Stage9ARtsBootstrap.ToFloat(prev.Pos.X), Stage9ARtsBootstrap.ToFloat(curr.Pos.X), alpha);
        float rawZ = Mathf.Lerp(Stage9ARtsBootstrap.ToFloat(prev.Pos.Z), Stage9ARtsBootstrap.ToFloat(curr.Pos.Z), alpha);
        float rawYawDeg = Mathf.LerpAngle(Stage9ARtsBootstrap.ToFloat(prev.HullAngle) * Mathf.Rad2Deg, Stage9ARtsBootstrap.ToFloat(curr.HullAngle) * Mathf.Rad2Deg, alpha);
        float dx = Stage9ARtsBootstrap.ToFloat(curr.Pos.X - prev.Pos.X);
        float dz = Stage9ARtsBootstrap.ToFloat(curr.Pos.Z - prev.Pos.Z);
        float simSpeed = Mathf.Sqrt(dx * dx + dz * dz) / 0.05f;
        float speed = Mathf.Max(simSpeed, Stage9ARtsBootstrap.ToFloat(curr.ForwardSpeed));

        Vector2 rawXZ = new Vector2(rawX, rawZ);
        if (frameDt <= 0f || !sv.HasVisPose || (rawXZ - sv.VisXZ).sqrMagnitude > 16f || curr.MountedBikeId >= 0 || curr.Alive == 0)
        {
            sv.VisXZ = rawXZ;
            sv.VisYawDeg = rawYawDeg;
            sv.HasVisPose = true;
        }
        else
        {
            if (speed >= 0.30f || (rawXZ - sv.VisXZ).magnitude >= 0.06f)
                sv.VisXZ = Vector2.Lerp(sv.VisXZ, rawXZ, Mathf.Clamp01(frameDt * 22f));
            if (speed >= 0.30f || curr.IsFiring != 0 || Mathf.Abs(Mathf.DeltaAngle(rawYawDeg, sv.VisYawDeg)) >= 2.0f)
                sv.VisYawDeg = Mathf.LerpAngle(sv.VisYawDeg, rawYawDeg, Mathf.Clamp01(frameDt * 22f));
        }
        float x = sv.VisXZ.x;
        float z = sv.VisXZ.y;
        float hullRad = sv.VisYawDeg * Mathf.Deg2Rad;
        Vector3 facingFwd = new Vector3(Mathf.Cos(hullRad), 0f, Mathf.Sin(hullRad));
        if (facingFwd.sqrMagnitude < 1e-4f) facingFwd = Vector3.forward;
        Vector3 facingRotFwd = facingFwd;
        if (facingRotFwd.sqrMagnitude < 1e-4f) facingRotFwd = Vector3.forward;
        Quaternion facingRot = Quaternion.LookRotation(facingRotFwd, Vector3.up) * Quaternion.Euler(0f, modelYawOffsetDeg, 0f);
        Stage9ARtsBootstrap.SampleGroundSurface(x, z, out float rawGy, out _, out bool isRoad);
        float gy = rawGy - (isRoad ? 0.002f : 0.015f);

        sv.Root.transform.position = new Vector3(x, gy, z);
        sv.GroundPos = sv.Root.transform.position;
        Vector2 currXZ = new Vector2(x, z);

        bool alive = curr.Alive != 0;
        if (!alive)
        {
            sv.HasPrevFootPos = false;
            if (sv.WasMounted)
            {
                sv.WasMounted = false;
                Stage9AProceduralRider.RestoreAfterDismount(sv.BindingsLod0);
                Stage9AProceduralRider.RestoreAfterDismount(sv.BindingsLod1);
            }
            if (sv.WasAlive)
            {
                sv.WasAlive = false;
                sv.ShotPlaying = false;
                sv.DeathTime = 0f;
                sv.DeathDone = false;
                if (sv.SelectionRing != null) sv.SelectionRing.enabled = false;
                if (sv.PickCollider != null) sv.PickCollider.enabled = false;
                SampleFootprintPlane(currXZ, facingFwd, out float dY, out Vector3 dNorm, out _, out _);
                sv.DeathNormal = dNorm;
                sv.DeathY = dY + 0.012f;
            }
            if (!sv.DeathDone)
                sv.DeathTime += Mathf.Max(0f, frameDt);

            Vector3 fwdProj = Vector3.ProjectOnPlane(facingFwd, sv.DeathNormal);
            if (fwdProj.sqrMagnitude < 1e-4f) fwdProj = facingFwd;
            sv.Root.transform.SetPositionAndRotation(
                new Vector3(x, sv.DeathY, z),
                Quaternion.LookRotation(fwdProj.normalized, sv.DeathNormal) * Quaternion.Euler(0f, modelYawOffsetDeg, 0f));
            sv.GroundPos = sv.Root.transform.position;
            if (sv.ContactShadowRenderer != null && sv.ContactShadow != null)
            {
                sv.ContactShadowRenderer.enabled = true;
                sv.ContactShadow.localPosition = new Vector3(-0.18f, 0.032f, 0.45f);
                sv.ContactShadow.localScale = new Vector3(1.65f, 1f, 2.25f);
            }
            float dLen = GetClipLength(sv.Lod0, "Death");
            if (sv.DeathTime >= dLen - 0.02f)
            {
                sv.DeathTime = Mathf.Max(0f, dLen - 0.02f);
                sv.DeathDone = true;
            }
            ApplyPoseToMixers(sv, "Death", sv.DeathTime);
            return;
        }

        if (curr.MountedBikeId >= 0 && bikeById.TryGetValue(curr.MountedBikeId, out BikeVisual bv))
        {
            sv.HasPrevFootPos = false;
            sv.WasMounted = true;
            sv.WasFiring = false;
            sv.ShotPlaying = false;
            if (sv.ContactShadowRenderer != null) sv.ContactShadowRenderer.enabled = false;
            sv.Root.transform.SetPositionAndRotation(
                bv.Root.transform.position,
                bv.Root.transform.rotation * Quaternion.Euler(0f, modelYawOffsetDeg, 0f));
            sv.GroundPos = sv.Root.transform.position;
            ApplyPoseToMixers(sv, "Idle", 0f);
            Vector3 bFwd = bv.Root.transform.forward;
            Vector3 bRight = bv.Root.transform.right;
            Vector3 bUp = bv.Root.transform.up;
            bool isGhillie = sv.Kind == UnitKind.Sniper;
            Stage9AProceduralRider.ApplyRidePose(sv.BindingsLod0, bv.Sockets, bFwd, bRight, bUp, infantryScale, bv.LastWheelDist, isGhillie);
            Stage9AProceduralRider.ApplyRidePose(sv.BindingsLod1, bv.Sockets, bFwd, bRight, bUp, infantryScale, bv.LastWheelDist, isGhillie);
            return;
        }
        else if (sv.WasMounted)
        {
            sv.WasMounted = false;
            Stage9AProceduralRider.RestoreAfterDismount(sv.BindingsLod0);
            Stage9AProceduralRider.RestoreAfterDismount(sv.BindingsLod1);
        }

        if (speed > 0.35f)
        {
            sv.WasFiring = false;
            sv.ShotPlaying = false;
            sv.Root.transform.rotation = facingRot;
            if (sv.ContactShadowRenderer != null && sv.ContactShadow != null)
            {
                sv.ContactShadowRenderer.enabled = true;
                sv.ContactShadow.localPosition = new Vector3(0f, 0.028f, 0f);
                sv.ContactShadow.localScale = Vector3.one;
            }
            if (frameDt > 0f)
            {
                if (!sv.HasPrevFootPos)
                {
                    sv.PrevFootXZ = currXZ;
                    sv.HasPrevFootPos = true;
                }
                else
                {
                    float dFoot = Vector2.Distance(currXZ, sv.PrevFootXZ);
                    sv.PrevFootXZ = currXZ;
                    if (dFoot < 2.5f)
                    {
                        sv.FootstepDist += dFoot;
                        if (sv.FootstepDist >= 0.85f)
                        {
                            sv.FootstepDist = Mathf.Min(sv.FootstepDist - 0.85f, 0.5f);
                            sv.NextFootRight = !sv.NextFootRight;
                            Vector3 facingRight = Vector3.Cross(Vector3.up, facingFwd).normalized;
                            Vector3 footPos = new Vector3(x, rawGy, z) + facingRight * (sv.NextFootRight ? 0.14f : -0.14f);
                            groundMarks?.EmitBootPrint(footPos, facingFwd, facingRight, sv.NextFootRight, Stage9ARtsBootstrap.SampleGroundSurface);
                        }
                    }
                }
            }
            float runRate = Mathf.Clamp(speed / 4.8f, 0.75f, 1.45f);
            sv.LoopTime += Mathf.Max(0f, frameDt) * runRate;
            float rLen = GetClipLength(sv.Lod0, "Run");
            if (rLen > 0.01f) sv.LoopTime %= rLen;
            ApplyPoseToMixers(sv, "Run", sv.LoopTime);
            return;
        }
        sv.PrevFootXZ = currXZ;
        sv.HasPrevFootPos = true;

        if (curr.IsFiring != 0)
        {
            float aimX = Stage9ARtsBootstrap.ToFloat(curr.AimTargetPos.X);
            float aimZ = Stage9ARtsBootstrap.ToFloat(curr.AimTargetPos.Z);
            sv.AimWorldPos = new Vector3(aimX, Stage9ARtsBootstrap.SampleTerrainY(aimX, aimZ), aimZ);
            Vector3 aimDir = new Vector3(aimX - x, 0f, aimZ - z);
            if (aimDir.sqrMagnitude < 1e-4f) aimDir = facingFwd;
            else aimDir.Normalize();
            float aimYaw = Mathf.Atan2(aimDir.x, aimDir.z) * Mathf.Rad2Deg;

            string animName;
            if (sv.Kind == UnitKind.Rifleman)
            {
                animName = "Fire";
                sv.Root.transform.rotation = Quaternion.LookRotation(aimDir, Vector3.up) * Quaternion.Euler(0f, modelYawOffsetDeg, 0f);
            }
            else
            {
                bool needReeval = !sv.WasFiring || Mathf.Abs(Mathf.DeltaAngle(aimYaw, sv.LastEvalAimYaw)) > 12f || (Time.time - sv.LastEvalTime) > 0.45f;
                if (needReeval)
                {
                    var rep = EvaluateSniperAutoStance(sv.Root.name, sv.Team, new Vector2(x, z), new Vector2(aimX, aimZ), out Vector3 fitNormal);
                    sv.ChosenStance = rep.stance;
                    sv.ProneNormal = fitNormal;
                    sv.LastEvalAimYaw = aimYaw;
                    sv.LastEvalTime = Time.time;
                    sv.LastEvalReason = rep.reason;
                    sv.LastSlopeDeg = rep.slopeDeg;
                    sv.LastProneLos = rep.proneLosClear;
                    sv.LastKneelLos = rep.kneelLosClear;
                }
                animName = sv.ChosenStance;
                if (animName == "Fire_Prone")
                {
                    Vector3 fwdProj = Vector3.ProjectOnPlane(aimDir, sv.ProneNormal).normalized;
                    if (fwdProj.sqrMagnitude < 1e-4f) fwdProj = aimDir;
                    sv.Root.transform.rotation = Quaternion.LookRotation(fwdProj, sv.ProneNormal) * Quaternion.Euler(0f, modelYawOffsetDeg, 0f);
                }
                else
                {
                    sv.Root.transform.rotation = Quaternion.LookRotation(aimDir, Vector3.up) * Quaternion.Euler(0f, modelYawOffsetDeg, 0f);
                }
            }

            sv.WasFiring = true;
            if (sv.ContactShadowRenderer != null && sv.ContactShadow != null)
            {
                sv.ContactShadowRenderer.enabled = true;
                if (animName == "Fire_Prone")
                {
                    sv.ContactShadow.localPosition = new Vector3(0f, 0.028f, 0.20f);
                    sv.ContactShadow.localScale = new Vector3(1.15f, 1f, 2.0f);
                }
                else
                {
                    sv.ContactShadow.localPosition = new Vector3(0f, 0.028f, 0f);
                    sv.ContactShadow.localScale = Vector3.one;
                }
            }
            float animTime = 0f;
            if (sv.ShotPlaying)
            {
                sv.ShotTime += Mathf.Max(0f, frameDt);
                float fLen = GetClipLength(sv.Lod0, animName);
                if (sv.ShotTime >= fLen)
                {
                    sv.ShotPlaying = false;
                    sv.ShotTime = 0f;
                    animTime = 0f;
                }
                else
                {
                    animTime = sv.ShotTime;
                }
            }
            ApplyPoseToMixers(sv, animName, animTime);
            return;
        }

        // Idle
        sv.WasFiring = false;
        sv.ShotPlaying = false;
        if (sv.ContactShadowRenderer != null && sv.ContactShadow != null)
        {
            sv.ContactShadowRenderer.enabled = true;
            sv.ContactShadow.localPosition = new Vector3(0f, 0.028f, 0f);
            sv.ContactShadow.localScale = Vector3.one;
        }
        sv.Root.transform.rotation = facingRot;
        sv.LoopTime += Mathf.Max(0f, frameDt);
        float iLen = GetClipLength(sv.Lod0, "Idle");
        if (iLen > 0.01f) sv.LoopTime %= iLen;
        ApplyPoseToMixers(sv, "Idle", sv.LoopTime);
    }

    public Vector3 OnSoldierFired(SoldierVisual sv)
    {
        if (sv == null || sv.Root == null) return Vector3.zero;
        sv.ShotPlaying = true;
        sv.ShotTime = 0f;

        Vector3 aimDir = sv.AimWorldPos - sv.GroundPos;
        aimDir.y = 0f;
        if (aimDir.sqrMagnitude < 1e-4f)
            aimDir = sv.Root.transform.rotation * Quaternion.Euler(0f, -modelYawOffsetDeg, 0f) * Vector3.forward;
        aimDir.Normalize();

        float muzzleH = sv.Kind == UnitKind.Rifleman
            ? 1.52f
            : (sv.ChosenStance == "Fire_Prone" ? 0.44f : 1.28f);
        return sv.GroundPos + Vector3.up * muzzleH + aimDir * 1.05f;
    }

    static float GetClipLength(LodMixer lm, string name)
    {
        if (lm == null) return 0.5f;
        for (int i = 0; i < lm.Names.Length; i++)
            if (lm.Names[i] == name && lm.Clips[i] != null)
                return Mathf.Max(0.05f, lm.Clips[i].length);
        return 0.5f;
    }

    static void ApplyPoseToMixers(SoldierVisual sv, string animName, float timeSec)
    {
        sv.CurrentAnim = animName;
        ApplyMixer(sv.Lod0, animName, timeSec);
        ApplyMixer(sv.Lod1, animName, timeSec);
    }

    static void ApplyMixer(LodMixer lm, string animName, float timeSec)
    {
        if (lm == null || !lm.Graph.IsValid()) return;
        int targetIdx = 0;
        for (int i = 0; i < lm.Names.Length; i++)
        {
            if (lm.Names[i] == animName) { targetIdx = i; break; }
        }
        if (lm.ActiveIdx != targetIdx)
        {
            for (int i = 0; i < lm.Names.Length; i++)
                lm.Mixer.SetInputWeight(i, i == targetIdx ? 1f : 0f);
            lm.ActiveIdx = targetIdx;
        }
        if (lm.Playables[targetIdx].IsValid())
        {
            double len = lm.Clips[targetIdx] != null ? Math.Max(0.01, lm.Clips[targetIdx].length) : 0.5;
            double clamped = Math.Min(Math.Max(0.0, (double)timeSec), len);
            lm.Playables[targetIdx].SetTime(clamped);
        }
        lm.Graph.Evaluate(0f);
    }

    public SniperStanceReport EvaluateSniperAutoStance(string unitName, Team team, Vector2 posSim, Vector2 aimSim, out Vector3 fitNormal)
    {
        Vector3 fwd = new Vector3(aimSim.x - posSim.x, 0f, aimSim.y - posSim.y).normalized;
        if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;

        SampleFootprintPlane(posSim, fwd, out float centerY, out fitNormal, out float slopeDeg, out float maxErr);

        float proneEyeY = centerY + 0.42f * infantryScale;
        float kneelEyeY = centerY + 1.22f * infantryScale;
        float targetY = Stage9ARtsBootstrap.SampleTerrainY(aimSim.x, aimSim.y) + 0.95f * infantryScale;
        Vector3 tgt = new Vector3(aimSim.x, targetY, aimSim.y);

        int losMask = Stage8Layers.GroundMask | (1 << Stage8Layers.Solid);
        bool CheckLos(Vector3 eye, out string blocker)
        {
            Vector3 dir = tgt - eye;
            float dist = dir.magnitude;
            if (dist < 0.2f) { blocker = "clear"; return true; }
            var hits = Physics.RaycastAll(eye, dir / dist, dist - 0.15f, losMask, QueryTriggerInteraction.Ignore);
            float bestDist = float.MaxValue;
            string bestName = null;
            for (int h = 0; h < hits.Length; h++)
            {
                var hit = hits[h];
                string objName = hit.collider.gameObject.name;
                string rootName = hit.collider.transform.root != null ? hit.collider.transform.root.name : "";
                if (objName.StartsWith("Tank_") || objName.StartsWith("Soldier_") ||
                    rootName.StartsWith("Tank_") || rootName.StartsWith("Soldier_"))
                    continue;
                if (hit.distance < bestDist)
                {
                    bestDist = hit.distance;
                    bestName = objName;
                }
            }
            if (bestName != null)
            {
                blocker = $"blocked_by_{bestName}_at_{bestDist:0.2f}m";
                return false;
            }
            blocker = "clear";
            return true;
        }

        bool proneOk = CheckLos(new Vector3(posSim.x, proneEyeY, posSim.y), out string proneMsg);
        bool kneelOk = CheckLos(new Vector3(posSim.x, kneelEyeY, posSim.y), out string kneelMsg);

        bool canProne = (slopeDeg <= 18f) && (maxErr <= 0.14f) && proneOk;
        string stance = canProne ? "Fire_Prone" : "Fire_Kneel";
        string reason = canProne
            ? $"flat({slopeDeg:0.1}deg,err={maxErr:0.2}m)+los_clear"
            : (!proneOk ? $"prone_{proneMsg}->kneel({kneelMsg})" : $"slope({slopeDeg:0.1}deg)->kneel");

        return new SniperStanceReport
        {
            name = unitName,
            team = team.ToString(),
            stance = stance,
            reason = reason,
            slopeDeg = slopeDeg,
            maxPlaneErrM = maxErr,
            proneLosClear = proneOk,
            kneelLosClear = kneelOk,
            worldPos = new Vector3(posSim.x, centerY, posSim.y),
        };
    }

    static void SampleFootprintPlane(Vector2 posSim, Vector3 fwd, out float centerY, out Vector3 normal, out float slopeDeg, out float maxErr)
    {
        Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
        Vector2[] offs =
        {
            Vector2.zero,
            new Vector2(fwd.x, fwd.z) * 0.65f,
            new Vector2(fwd.x, fwd.z) * -1.05f,
            new Vector2(right.x, right.z) * 0.35f,
            new Vector2(right.x, right.z) * -0.35f,
        };
        float[] ys = new float[offs.Length];
        for (int i = 0; i < offs.Length; i++)
            ys[i] = Stage9ARtsBootstrap.SampleTerrainY(posSim.x + offs[i].x, posSim.y + offs[i].y);

        centerY = ys[0];
        Vector3 pxFwd = new Vector3(offs[1].x - offs[2].x, ys[1] - ys[2], offs[1].y - offs[2].y);
        Vector3 pxRight = new Vector3(offs[3].x - offs[4].x, ys[3] - ys[4], offs[3].y - offs[4].y);
        normal = Vector3.Cross(pxFwd, pxRight);
        if (normal.y < 0f) normal = -normal;
        normal = normal.sqrMagnitude > 1e-4f ? normal.normalized : Vector3.up;
        slopeDeg = Vector3.Angle(Vector3.up, normal);

        maxErr = 0f;
        float ny = Mathf.Max(0.25f, normal.y);
        for (int i = 0; i < offs.Length; i++)
        {
            float planeY = centerY - (normal.x * offs[i].x + normal.z * offs[i].y) / ny;
            maxErr = Mathf.Max(maxErr, Mathf.Abs(ys[i] - planeY));
        }
    }

    Mesh EnsureRestPosUvMesh(Mesh src)
    {
        if (src == null) return null;
        if (restPosMeshCache.TryGetValue(src, out Mesh cached)) return cached;

        Mesh clone = Instantiate(src);
        clone.name = src.name + "_RestPosUV";
        Vector3[] verts = clone.vertices;
        var uv0 = new Vector2[verts.Length];
        var uv1 = new Vector2[verts.Length];
        for (int i = 0; i < verts.Length; i++)
        {
            Vector3 v = verts[i];
            uv0[i] = new Vector2((v.x + 2f) * 0.25f, (v.y + 2f) * 0.25f);
            uv1[i] = new Vector2((v.z + 2f) * 0.25f, 1f);
        }
        clone.uv = uv0;
        clone.uv2 = uv1;
        restPosMeshCache[src] = clone;
        return clone;
    }

    void ApplySoldierMaterials(GameObject rootGo, UnitKind kind, Team team)
    {
        Material uniformMat = (kind == UnitKind.Rifleman)
            ? (team == Team.Blue ? blueInfantryUniformMat : redInfantryUniformMat)
            : (team == Team.Blue ? blueSniperUniformMat : redSniperUniformMat);

        var smrs = rootGo.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        for (int i = 0; i < smrs.Length; i++)
        {
            var smr = smrs[i];
            smr.sharedMesh = EnsureRestPosUvMesh(smr.sharedMesh);
            smr.updateWhenOffscreen = true;
            smr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            smr.receiveShadows = true;
            var orig = smr.sharedMaterials;
            var mapped = new Material[orig.Length];
            for (int m = 0; m < orig.Length; m++)
            {
                string mn = orig[m] != null ? orig[m].name : "";
                if (mn.Contains("Skin")) mapped[m] = skinMat;
                else if (mn.Contains("Boots")) mapped[m] = bootsMat;
                else if (mn.Contains("Gear")) mapped[m] = gearMat;
                else if (mn.Contains("GunMetal")) mapped[m] = gunMetalMat;
                else if (mn.Contains("Optics")) mapped[m] = opticsMat;
                else mapped[m] = uniformMat;
            }
            smr.sharedMaterials = mapped;
        }
    }

    void OnDestroy()
    {
        Clear();
    }
}
