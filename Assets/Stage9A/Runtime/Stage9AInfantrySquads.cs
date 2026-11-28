using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

/// <summary>
/// Spawns and animates combined-arms Rifleman Infantry V3 (W2) and Ghillie Sniper V4
/// squads alongside Stage 9A Object 279 tanks, with live terrain + cover-boulder
/// raycast auto-stance selection (Fire_Prone vs Fire_Kneel) and LOD0/LOD1 switching.
/// Visual-only battlefield integration: preserves Dwd.SimCore 64-tank determinism 100%.
/// </summary>
public class Stage9AInfantrySquads : MonoBehaviour
{
    public enum SoldierKind { Rifleman, Sniper }

    [Header("Scale & Assets")]
    public float infantryScale = 1.15f;
    public float modelYawOffsetDeg = 180f;

    public GameObject infantryLod0Prefab;
    public GameObject infantryLod1Prefab;
    public GameObject sniperLod0Prefab;
    public GameObject sniperLod1Prefab;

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

    sealed class AnimatedSoldier
    {
        public GameObject Root;
        public PlayableGraph Graph;
        public AnimationClipPlayable ClipPlayable;
        public AnimationClip Clip;
        public float PhaseOffset;
        public bool Loop;
    }

    public readonly List<SniperStanceReport> LastStanceReports = new List<SniperStanceReport>();
    readonly List<AnimatedSoldier> soldiers = new List<AnimatedSoldier>();
    readonly List<GameObject> coverBoulders = new List<GameObject>();
    Transform squadsContainer;

    static readonly Vector2 BlueVanguardAimSim = new Vector2(-20.5f, -46.8f);
    static readonly Vector2 RedVanguardAimSim = new Vector2(-32.5f, -46.8f);

    public void Clear()
    {
        for (int i = 0; i < soldiers.Count; i++)
        {
            if (soldiers[i].Graph.IsValid())
                soldiers[i].Graph.Destroy();
            if (soldiers[i].Root != null)
                Destroy(soldiers[i].Root);
        }
        soldiers.Clear();

        for (int i = 0; i < coverBoulders.Count; i++)
        {
            if (coverBoulders[i] != null)
                Destroy(coverBoulders[i]);
        }
        coverBoulders.Clear();
        LastStanceReports.Clear();

        if (squadsContainer != null)
        {
            Destroy(squadsContainer.gameObject);
            squadsContainer = null;
        }
    }

    public void BuildSquads()
    {
        Clear();
        if (infantryLod0Prefab == null || sniperLod0Prefab == null)
        {
            Debug.LogWarning("[Stage9AInfantrySquads] Prefabs not wired; skipping infantry squad spawn.");
            return;
        }

        var go = new GameObject("Stage9A_InfantrySquads");
        squadsContainer = go.transform;
        squadsContainer.SetParent(transform, false);

        // 1) Spawn low terracotta desert cover boulders firmly embedded (-0.14m) in front of cover snipers (net height ~0.91m)
        SpawnCoverBoulder("Blue_SniperCoverBoulder", new Vector2(-30.45f, -46.8f), new Vector3(1.30f, 1.05f, 1.05f), 14f);
        SpawnCoverBoulder("Red_SniperCoverBoulder",  new Vector2(-22.55f, -46.8f), new Vector3(1.30f, 1.05f, 1.05f), -18f);
        Physics.SyncTransforms();

        // 2) Blue Vanguard Riflemen V3 (W2) on dry sunlit road & flat sand apron (clustered north of sniper firing lanes)
        SpawnSoldier("Blue_Inf_01_Idle", SoldierKind.Rifleman, Dwd.SimCore.Team.Blue, new Vector2(-34.6f, -45.6f), BlueVanguardAimSim, infIdleClip, true, 0.1f);
        SpawnSoldier("Blue_Inf_02_Run",  SoldierKind.Rifleman, Dwd.SimCore.Team.Blue, new Vector2(-33.4f, -44.1f), BlueVanguardAimSim, infRunClip,  true, 0.35f);
        SpawnSoldier("Blue_Inf_03_Fire", SoldierKind.Rifleman, Dwd.SimCore.Team.Blue, new Vector2(-31.4f, -44.7f), BlueVanguardAimSim, infFireClip, true, 0.0f);
        SpawnSoldier("Blue_Inf_04_Fire", SoldierKind.Rifleman, Dwd.SimCore.Team.Blue, new Vector2(-29.8f, -43.8f), BlueVanguardAimSim, infFireClip, true, 0.25f);

        // 3) Red Vanguard Riflemen V3 (W2)
        SpawnSoldier("Red_Inf_01_Idle", SoldierKind.Rifleman, Dwd.SimCore.Team.Red, new Vector2(-18.4f, -45.6f), RedVanguardAimSim, infIdleClip, true, 0.2f);
        SpawnSoldier("Red_Inf_02_Run",  SoldierKind.Rifleman, Dwd.SimCore.Team.Red, new Vector2(-19.6f, -44.1f), RedVanguardAimSim, infRunClip,  true, 0.55f);
        SpawnSoldier("Red_Inf_03_Fire", SoldierKind.Rifleman, Dwd.SimCore.Team.Red, new Vector2(-21.6f, -44.7f), RedVanguardAimSim, infFireClip, true, 0.1f);
        SpawnSoldier("Red_Inf_04_Fire", SoldierKind.Rifleman, Dwd.SimCore.Team.Red, new Vector2(-23.2f, -43.8f), RedVanguardAimSim, infFireClip, true, 0.4f);

        // 4) Snipers V4 with real-time terrain + boulder raycast auto-stance (Open=Fire_Prone on flat road/sand, Cover=Fire_Kneel behind boulder)
        SpawnAutoStanceSniper("Blue_Sniper_Open",  Dwd.SimCore.Team.Blue, new Vector2(-32.2f, -49.2f), new Vector2(-20.8f, -49.2f));
        SpawnAutoStanceSniper("Blue_Sniper_Cover", Dwd.SimCore.Team.Blue, new Vector2(-32.0f, -46.8f), new Vector2(-21.0f, -46.8f));
        SpawnAutoStanceSniper("Red_Sniper_Open",   Dwd.SimCore.Team.Red,  new Vector2(-20.8f, -49.2f), new Vector2(-32.2f, -49.2f));
        SpawnAutoStanceSniper("Red_Sniper_Cover",  Dwd.SimCore.Team.Red,  new Vector2(-21.0f, -46.8f), new Vector2(-32.0f, -46.8f));

        // 5) Flanking escort fireteams near armor staging areas
        SpawnSoldier("Blue_Escort_01", SoldierKind.Rifleman, Dwd.SimCore.Team.Blue, new Vector2(-50.0f, -68.0f), BlueVanguardAimSim, infIdleClip, true, 0.0f);
        SpawnSoldier("Blue_Escort_02", SoldierKind.Rifleman, Dwd.SimCore.Team.Blue, new Vector2(-47.5f, -66.5f), BlueVanguardAimSim, infRunClip,  true, 0.2f);
        SpawnSoldier("Red_Escort_01",  SoldierKind.Rifleman, Dwd.SimCore.Team.Red,  new Vector2(22.0f,  16.0f),  RedVanguardAimSim,  infIdleClip, true, 0.1f);
        SpawnSoldier("Red_Escort_02",  SoldierKind.Rifleman, Dwd.SimCore.Team.Red,  new Vector2(20.0f,  13.5f),  RedVanguardAimSim,  infRunClip,  true, 0.4f);
    }

    void SpawnCoverBoulder(string name, Vector2 simXZ, Vector3 sizeXYZ, float yawDeg)
    {
        float gy = Stage9ARtsBootstrap.SampleTerrainY(simXZ.x, simXZ.y);
        Mesh mesh = BuildFacetedCoverRockMesh(name + "_Mesh", sizeXYZ);
        var go = new GameObject(name);
        go.transform.SetParent(squadsContainer, false);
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
        // Stylized Monument-Valley low-poly faceted boulder matching Blender 8A-1F cover boulders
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

        var pos = new Vector3[tris.Length];
        var cols = new Color[tris.Length];
        var indices = new int[tris.Length];
        for (int i = 0; i < tris.Length; i++)
        {
            Vector3 v = baseVerts[tris[i]].normalized * 0.5f;
            v.x *= sizeXYZ.x * (1f + 0.14f * Mathf.Sin(v.z * 5f));
            v.z *= sizeXYZ.z * (1f + 0.12f * Mathf.Cos(v.x * 5f));
            v.y = Mathf.Max(0f, (v.y + 0.35f) * sizeXYZ.y);
            pos[i] = v;
            cols[i] = new Color(0.56f, 0.24f, 0.12f, 1f);
            indices[i] = i;
        }
        var m = new Mesh { name = name };
        m.vertices = pos;
        m.colors = cols;
        m.triangles = indices;
        m.RecalculateNormals();
        m.RecalculateBounds();
        return m;
    }

    void SpawnAutoStanceSniper(string name, Dwd.SimCore.Team team, Vector2 posSim, Vector2 aimSim)
    {
        var report = EvaluateSniperAutoStance(name, team, posSim, aimSim);
        LastStanceReports.Add(report);

        AnimationClip clip = report.stance == "Fire_Prone" ? snpFireProneClip : snpFireKneelClip;
        var s = SpawnSoldier(name, SoldierKind.Sniper, team, posSim, aimSim, clip, true, 0.0f);
        if (s != null && report.stance == "Fire_Prone")
        {
            // Align prone body flush to local ground normal while facing aimSim
            Vector3 fwd = new Vector3(aimSim.x - posSim.x, 0f, aimSim.y - posSim.y).normalized;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            SampleFootprintPlane(posSim, fwd, out _, out Vector3 normal, out _, out _);
            Vector3 fwdProj = Vector3.ProjectOnPlane(fwd, normal).normalized;
            if (fwdProj.sqrMagnitude < 1e-4f) fwdProj = fwd;
            s.Root.transform.rotation = Quaternion.LookRotation(fwdProj, normal) * Quaternion.Euler(0f, modelYawOffsetDeg, 0f);
        }
    }

    public SniperStanceReport EvaluateSniperAutoStance(string name, Dwd.SimCore.Team team, Vector2 posSim, Vector2 aimSim)
    {
        Vector3 fwd = new Vector3(aimSim.x - posSim.x, 0f, aimSim.y - posSim.y).normalized;
        if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;

        SampleFootprintPlane(posSim, fwd, out float centerY, out Vector3 fitNormal, out float slopeDeg, out float maxErr);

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
            if (Physics.Raycast(eye, dir / dist, out RaycastHit hit, dist - 0.15f, losMask, QueryTriggerInteraction.Ignore))
            {
                blocker = $"blocked_by_{hit.collider.gameObject.name}_at_{hit.distance:0.2f}m";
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
            name = name,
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

    AnimatedSoldier SpawnSoldier(
        string name,
        SoldierKind kind,
        Dwd.SimCore.Team team,
        Vector2 posSim,
        Vector2 aimSim,
        AnimationClip clip,
        bool loop,
        float phaseFrac)
    {
        GameObject lod0Prefab = kind == SoldierKind.Rifleman ? infantryLod0Prefab : sniperLod0Prefab;
        GameObject lod1Prefab = kind == SoldierKind.Rifleman ? infantryLod1Prefab : sniperLod1Prefab;
        if (lod0Prefab == null) return null;

        float gy = Stage9ARtsBootstrap.SampleTerrainY(posSim.x, posSim.y);
        Vector3 dir = new Vector3(aimSim.x - posSim.x, 0f, aimSim.y - posSim.y);
        if (dir.sqrMagnitude < 1e-4f) dir = Vector3.forward;

        var root = new GameObject(name);
        root.transform.SetParent(squadsContainer, false);
        root.transform.position = new Vector3(posSim.x, gy, posSim.y);
        root.transform.rotation = Quaternion.LookRotation(dir.normalized, Vector3.up) * Quaternion.Euler(0f, modelYawOffsetDeg, 0f);
        root.transform.localScale = Vector3.one * infantryScale;

        GameObject lod0 = Instantiate(lod0Prefab, root.transform, false);
        lod0.name = "LOD0";
        ApplySoldierMaterials(lod0, kind, team);

        var lodGroup = root.AddComponent<LODGroup>();
        var r0 = lod0.GetComponentsInChildren<Renderer>(true);
        if (lod1Prefab != null)
        {
            // Keep LOD1 only as static renderer list if same rig isn't driven, OR skip separate un-animated LOD1 at close range
            // For animated soldiers we mirror Playable onto LOD0 and use crisp screen cull for LOD1 only when identical animator drives it.
            // To guarantee synced animation at any distance, drive LOD0 when close and drive LOD1 too!
            GameObject lod1 = Instantiate(lod1Prefab, root.transform, false);
            lod1.name = "LOD1";
            ApplySoldierMaterials(lod1, kind, team);
            AttachPlayable(lod1, clip, loop, phaseFrac);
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

        return AttachPlayable(lod0, clip, loop, phaseFrac, root);
    }

    AnimatedSoldier AttachPlayable(GameObject targetGo, AnimationClip clip, bool loop, float phaseFrac, GameObject recordRoot = null)
    {
        if (clip == null) return null;
        var anim = targetGo.GetComponentInChildren<Animator>();
        if (anim == null) anim = targetGo.AddComponent<Animator>();

        var graph = PlayableGraph.Create($"Graph_{targetGo.name}");
        graph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);
        var playable = AnimationClipPlayable.Create(graph, clip);
        double startTime = clip.length > 0.01f ? phaseFrac * clip.length : 0.0;
        playable.SetTime(startTime);
        var output = AnimationPlayableOutput.Create(graph, "Anim", anim);
        output.SetSourcePlayable(playable);
        graph.Play();
        graph.Evaluate(0f);

        var rec = new AnimatedSoldier
        {
            Root = recordRoot,
            Graph = graph,
            ClipPlayable = playable,
            Clip = clip,
            PhaseOffset = (float)startTime,
            Loop = loop,
        };
        soldiers.Add(rec);
        return rec;
    }

    void Update()
    {
        for (int i = 0; i < soldiers.Count; i++)
        {
            var s = soldiers[i];
            if (!s.Graph.IsValid() || s.Clip == null || !s.Loop || s.Clip.length <= 0.01f) continue;
            double t = s.ClipPlayable.GetTime();
            if (t > s.Clip.length)
                s.ClipPlayable.SetTime(t % s.Clip.length);
        }
    }

    public void ForceEvaluateAnimations()
    {
        for (int i = 0; i < soldiers.Count; i++)
        {
            var s = soldiers[i];
            if (s.Graph.IsValid())
                s.Graph.Evaluate(0f);
        }
    }

    void OnDestroy()
    {
        Clear();
    }

    void ApplySoldierMaterials(GameObject rootGo, SoldierKind kind, Dwd.SimCore.Team team)
    {
        Material uniformMat = (kind == SoldierKind.Rifleman)
            ? (team == Dwd.SimCore.Team.Blue ? blueInfantryUniformMat : redInfantryUniformMat)
            : (team == Dwd.SimCore.Team.Blue ? blueSniperUniformMat : redSniperUniformMat);

        var smrs = rootGo.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        for (int i = 0; i < smrs.Length; i++)
        {
            var smr = smrs[i];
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
}
