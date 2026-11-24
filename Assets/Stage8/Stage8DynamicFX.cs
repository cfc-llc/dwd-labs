using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public class Stage8DynamicFX : MonoBehaviour
{
    public GameObject FireRoot { get; private set; }
    public Light FireLight { get; private set; }
    public Material BreachMaterial { get; private set; }
    public float LightningFlash { get; private set; }
    public bool AutoLightningEnabled { get; private set; } = true;
    public bool LightningFrozen { get; private set; }

    Material smokeMat;
    Material flameMat;
    Material emberMat;
    ParticleSystem smokePs;
    ParticleSystem flamePs;
    ParticleSystem emberPs;
    float fxTime = 0f;

    class BoltSlot
    {
        public GameObject go;
        public MeshFilter mf;
        public MeshRenderer mr;
        public Material mat;
        public Light light;
        public bool active;
        public bool frozen;
        public bool isCg;
        public float t;
        public float dur;
        public float cooldown;
        public float peakLight;
    }

    readonly List<BoltSlot> slots = new List<BoltSlot>();
    readonly List<Vector3> verts = new List<Vector3>(1024);
    readonly List<Vector2> uvs = new List<Vector2>(1024);
    readonly List<Color> cols = new List<Color>(1024);
    readonly List<int> tris = new List<int>(1536);
    System.Random autoRng = new System.Random(20261124);

    public int ActiveBoltCount
    {
        get
        {
            int c = 0;
            for (int i = 0; i < slots.Count; i++) if (slots[i].active) c++;
            return c;
        }
    }

    public string StatusSummary
    {
        get
        {
            if (LightningFrozen)
            {
                int cg = 0, cc = 0;
                for (int i = 0; i < slots.Count; i++)
                {
                    if (!slots[i].active) continue;
                    if (slots[i].isCg) cg++; else cc++;
                }
                return $"已凝固 {cg + cc}道 ({cg}地/{cc}云)";
            }
            return AutoLightningEnabled ? "自动随机" : "已暂停";
        }
    }

    public BoltDebugInfo GetSlotDebugInfo(int idx)
    {
        if (idx < 0 || idx >= slots.Count) return default;
        var s = slots[idx];
        return new BoltDebugInfo
        {
            meshVisible = s.mr != null && s.mr.enabled && s.active,
            lightEnabled = s.light != null && s.light.enabled,
            shadowsOn = s.light != null && s.light.shadows != LightShadows.None,
            isCg = s.isCg
        };
    }

    public struct BoltDebugInfo
    {
        public bool meshVisible;
        public bool lightEnabled;
        public bool shadowsOn;
        public bool isCg;
    }

    public void Initialize(GameObject heroSr71, Shader sr71Shader, Shader fireSmokeShader, Shader lightningShader)
    {
        BuildEngineFire(heroSr71, sr71Shader, fireSmokeShader);
        BuildLightningPool(lightningShader);
    }

    void BuildEngineFire(GameObject sr71, Shader sr71Sh, Shader fxSh)
    {
        if (sr71 == null || FireRoot != null) return;

        FireRoot = new GameObject("SR71_EngineFire");
        FireRoot.transform.SetParent(sr71.transform, false);
        // Starboard (aircraft right side, glTFast X flipped) mid-aft upper nacelle casing breach (NOT exhaust tailpipe)
        FireRoot.transform.localPosition = new Vector3(3.92f, 3.05f, -6.2f);
        FireRoot.transform.localRotation = Quaternion.identity;

        // 1) Scorched molten nacelle hull breach
        var breachGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        breachGo.name = "SR71_DamageBreach";
        breachGo.transform.SetParent(FireRoot.transform, false);
        breachGo.transform.localPosition = new Vector3(0f, -0.05f, 0f);
        breachGo.transform.localScale = new Vector3(0.95f, 0.22f, 1.15f);
        var col = breachGo.GetComponent<Collider>();
        if (col != null) DestroyImmediate(col);
        var breachMr = breachGo.GetComponent<MeshRenderer>();
        breachMr.shadowCastingMode = ShadowCastingMode.Off;
        breachMr.renderingLayerMask = 1u | (1u << 1);
        if (sr71Sh != null)
        {
            BreachMaterial = new Material(sr71Sh) { name = "Mat_SR71_DamageBreach" };
            BreachMaterial.SetColor("_BaseColor", new Color(0.02f, 0.015f, 0.012f).gamma);
            BreachMaterial.SetFloat("_Metallic", 0.15f);
            BreachMaterial.SetFloat("_Roughness", 0.90f);
            BreachMaterial.SetColor("_EmissionColor", new Color(1.0f, 0.24f, 0.02f));
            BreachMaterial.SetFloat("_EmissionEnergy", 2.2f);
            BreachMaterial.SetFloat("_WetEnabled", 0f);
#if UNITY_6000_7_OR_NEWER
            BreachMaterial.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeIndirectEmission;
#else
            BreachMaterial.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
#endif
            breachMr.sharedMaterial = BreachMaterial;
        }

        // 2) Flames particle system
        if (fxSh != null)
        {
            flameMat = new Material(fxSh) { name = "Mat_SR71_FireFlames" };
            flameMat.SetFloat("_FxMode", 1f);
            flameMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            flameMat.SetFloat("_DstBlend", (float)BlendMode.One);
            flamePs = CreateParticleEmitter(FireRoot.transform, "SR71_FireFlames", flameMat, maxParticles: 64, rate: 52f, lifetime: 0.86f,
                startSpeedMin: 2.6f, startSpeedMax: 4.5f, sizeMin: 1.25f, sizeMax: 2.15f, gravityMod: -0.24f, prewarm: true,
                sizeCurve: new AnimationCurve(new Keyframe(0f, 0.65f), new Keyframe(0.28f, 1.15f), new Keyframe(1f, 0.30f)),
                colorGrad: MakeGrad(
                    new[] { (0f, new Color(1.0f, 0.92f, 0.62f, 0.95f)), (0.35f, new Color(1.0f, 0.48f, 0.08f, 0.90f)), (0.75f, new Color(0.85f, 0.14f, 0.02f, 0.55f)), (1f, new Color(0.25f, 0.04f, 0.01f, 0f)) }),
                boxSize: new Vector3(0.90f, 0.24f, 1.05f), sortFudge: -1f);

            // 3) Thick rising black-grey oil smoke column
            smokeMat = new Material(fxSh) { name = "Mat_SR71_FireSmoke" };
            smokeMat.SetFloat("_FxMode", 0f);
            smokeMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            smokeMat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            smokeMat.SetColor("_SmokeBaseColor", new Color(0.025f, 0.026f, 0.030f));
            smokeMat.SetColor("_SmokeLitColor", new Color(0.22f, 0.23f, 0.26f));
            smokeMat.SetColor("_FireGlowColor", new Color(1.0f, 0.36f, 0.08f));
            smokePs = CreateParticleEmitter(FireRoot.transform, "SR71_FireSmoke", smokeMat, maxParticles: 148, rate: 28f, lifetime: 4.8f,
                startSpeedMin: 2.6f, startSpeedMax: 4.4f, sizeMin: 2.8f, sizeMax: 5.2f, gravityMod: -0.08f, prewarm: true,
                sizeCurve: new AnimationCurve(new Keyframe(0f, 0.48f), new Keyframe(0.22f, 1.15f), new Keyframe(0.65f, 2.35f), new Keyframe(1f, 3.60f)),
                colorGrad: MakeGrad(
                    new[] { (0f, new Color(0.55f, 0.38f, 0.30f, 0f)), (0.08f, new Color(0.82f, 0.78f, 0.76f, 0.82f)), (0.45f, new Color(0.76f, 0.76f, 0.80f, 0.70f)), (0.82f, new Color(0.66f, 0.68f, 0.72f, 0.34f)), (1f, new Color(0.60f, 0.62f, 0.66f, 0f)) }),
                boxSize: new Vector3(1.15f, 0.32f, 1.25f), sortFudge: 1f);
            smokePs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var sShape = smokePs.shape;
            sShape.shapeType = ParticleSystemShapeType.Cone;
            sShape.angle = 16f;
            sShape.radius = 0.55f;
            var sNoise = smokePs.noise;
            sNoise.enabled = true;
            sNoise.strength = 0.85f;
            sNoise.frequency = 0.35f;
            sNoise.scrollSpeed = 0.25f;
            smokePs.Play();

            // 4) Hot sparks / embers
            emberMat = new Material(fxSh) { name = "Mat_SR71_FireEmbers" };
            emberMat.SetFloat("_FxMode", 2f);
            emberMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            emberMat.SetFloat("_DstBlend", (float)BlendMode.One);
            emberPs = CreateParticleEmitter(FireRoot.transform, "SR71_FireEmbers", emberMat, maxParticles: 56, rate: 18f, lifetime: 2.2f,
                startSpeedMin: 4.0f, startSpeedMax: 8.2f, sizeMin: 0.14f, sizeMax: 0.30f, gravityMod: 0.12f, prewarm: true,
                sizeCurve: new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f, 0.3f)),
                colorGrad: MakeGrad(
                    new[] { (0f, new Color(1.0f, 0.90f, 0.45f, 1f)), (0.55f, new Color(1.0f, 0.42f, 0.06f, 0.90f)), (1f, new Color(0.70f, 0.10f, 0.01f, 0f)) }),
                boxSize: new Vector3(0.85f, 0.28f, 0.95f), sortFudge: -2f);
        }

        // 5) Real flickering dynamic point light w/ real-time shadows
        var flGo = new GameObject("SR71_FireLight");
        flGo.transform.SetParent(FireRoot.transform, false);
        flGo.transform.localPosition = new Vector3(0f, 1.15f, 0f);
        FireLight = flGo.AddComponent<Light>();
        FireLight.type = LightType.Point;
        FireLight.color = new Color(1.0f, 0.44f, 0.12f);
        FireLight.range = 34f;
        FireLight.intensity = 28f;
        FireLight.shadows = LightShadows.Soft;
        FireLight.shadowBias = 0.04f;
        FireLight.shadowNormalBias = 0.25f;
        var ual = flGo.AddComponent<UniversalAdditionalLightData>();
        ual.usePipelineSettings = false;
        ual.additionalLightsShadowResolutionTier = 0; // Low (256) keeps 2048 atlas roomy
    }

    static Gradient MakeGrad((float t, Color c)[] stops)
    {
        var g = new Gradient();
        var ck = new GradientColorKey[stops.Length];
        var ak = new GradientAlphaKey[stops.Length];
        for (int i = 0; i < stops.Length; i++)
        {
            ck[i] = new GradientColorKey(stops[i].c, stops[i].t);
            ak[i] = new GradientAlphaKey(stops[i].c.a, stops[i].t);
        }
        g.SetKeys(ck, ak);
        return g;
    }

    static ParticleSystem CreateParticleEmitter(Transform parent, string name, Material mat, int maxParticles, float rate, float lifetime,
        float startSpeedMin, float startSpeedMax, float sizeMin, float sizeMax, float gravityMod, bool prewarm,
        AnimationCurve sizeCurve, Gradient colorGrad, Vector3 boxSize, float sortFudge)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f); // Emit upwards along +Y world
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.playOnAwake = false;
        main.duration = 6f;
        main.loop = true;
        main.prewarm = prewarm;
        main.startLifetime = new ParticleSystem.MinMaxCurve(lifetime * 0.85f, lifetime * 1.15f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(startSpeedMin, startSpeedMax);
        main.startSize = new ParticleSystem.MinMaxCurve(sizeMin, sizeMax);
        main.startRotation = new ParticleSystem.MinMaxCurve(-Mathf.PI, Mathf.PI);
        main.gravityModifier = gravityMod;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = maxParticles;

        var em = ps.emission;
        em.rateOverTime = rate;

        var sh = ps.shape;
        sh.shapeType = ParticleSystemShapeType.Box;
        sh.scale = new Vector3(boxSize.x, boxSize.z, boxSize.y);

        var colLife = ps.colorOverLifetime;
        colLife.enabled = true;
        colLife.color = new ParticleSystem.MinMaxGradient(colorGrad);

        var sizeLife = ps.sizeOverLifetime;
        sizeLife.enabled = true;
        sizeLife.size = new ParticleSystem.MinMaxCurve(1f, sizeCurve);

        var vel = ps.velocityOverLifetime;
        vel.enabled = true;
        vel.space = ParticleSystemSimulationSpace.World;
        vel.x = new ParticleSystem.MinMaxCurve(0.8f);
        vel.y = new ParticleSystem.MinMaxCurve(0.2f);
        vel.z = new ParticleSystem.MinMaxCurve(-0.2f);

        var pr = go.GetComponent<ParticleSystemRenderer>();
        pr.renderMode = ParticleSystemRenderMode.Billboard;
        pr.sharedMaterial = mat;
        pr.shadowCastingMode = ShadowCastingMode.Off;
        pr.receiveShadows = false;
        pr.sortingFudge = sortFudge;
        ps.Play();
        return ps;
    }

    void BuildLightningPool(Shader boltShader)
    {
        if (slots.Count > 0) return;
        var root = new GameObject("RainLightningPool");
        root.transform.SetParent(transform, false);

        float[] initDelays = { 1.8f, 4.1f, 6.4f, 8.7f };
        for (int i = 0; i < 4; i++)
        {
            var s = new BoltSlot { cooldown = initDelays[i] };
            s.go = new GameObject($"LightningBolt_{i}");
            s.go.transform.SetParent(root.transform, false);
            s.mf = s.go.AddComponent<MeshFilter>();
            s.mf.sharedMesh = new Mesh { name = $"BoltMesh_{i}" };
            s.mf.sharedMesh.MarkDynamic();
            s.mr = s.go.AddComponent<MeshRenderer>();
            s.mr.shadowCastingMode = ShadowCastingMode.Off;
            s.mr.receiveShadows = false;
            s.mr.enabled = false;
            if (boltShader != null)
            {
                s.mat = new Material(boltShader) { name = $"Mat_Bolt_{i}" };
                s.mat.SetFloat("_Intensity", 1f);
                s.mr.sharedMaterial = s.mat;
            }

            var lgo = new GameObject($"LightningLight_{i}");
            lgo.transform.SetParent(root.transform, false);
            s.light = lgo.AddComponent<Light>();
            s.light.type = LightType.Point;
            s.light.color = new Color(0.74f, 0.88f, 1.0f);
            s.light.range = 165f;
            s.light.intensity = 0f;
            s.light.shadows = LightShadows.Soft;
            s.light.shadowBias = 0.06f;
            s.light.enabled = false;
            var ual = lgo.AddComponent<UniversalAdditionalLightData>();
            ual.usePipelineSettings = false;
            ual.additionalLightsShadowResolutionTier = 0;
            slots.Add(s);
        }
    }

    static float SampleGroundY(float x, float z)
    {
        float bestY = -1.65f;
        var hits = Physics.RaycastAll(new Vector3(x, 400f, z), Vector3.down, 800f, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < hits.Length; i++)
        {
            var c = hits[i].collider;
            if (c != null && (c.name.StartsWith("Terrain_DesertChassis") || c.name.StartsWith("Terrain_HorizonSkirt") || c.name.StartsWith("Road_Network")))
                bestY = Mathf.Max(bestY, hits[i].point.y);
        }
        return bestY;
    }

    static List<Vector3> SubdividePath(Vector3 p0, Vector3 p1, float jitter, System.Random rng, int gen)
    {
        var pts = new List<Vector3> { p0, p1 };
        float curJ = jitter;
        for (int g = 0; g < gen; g++)
        {
            var nxt = new List<Vector3>(pts.Count * 2);
            for (int i = 0; i < pts.Count - 1; i++)
            {
                Vector3 a = pts[i], b = pts[i + 1];
                Vector3 mid = 0.5f * (a + b);
                mid += new Vector3(
                    ((float)rng.NextDouble() * 2f - 1f),
                    ((float)rng.NextDouble() * 0.7f - 0.35f),
                    ((float)rng.NextDouble() * 2f - 1f)) * curJ;
                nxt.Add(a);
                nxt.Add(mid);
            }
            nxt.Add(pts[pts.Count - 1]);
            pts = nxt;
            curJ *= 0.52f;
        }
        return pts;
    }

    void AppendRibbonChain(List<Vector3> pts, float wStart, float wEnd, Color colStart, Color colEnd)
    {
        if (pts == null || pts.Count < 2) return;
        for (int k = 0; k < 2; k++)
        {
            int baseV = verts.Count;
            Vector3 prevN = k == 0 ? Vector3.right : Vector3.forward;
            for (int i = 0; i < pts.Count; i++)
            {
                Vector3 dir = i == 0 ? (pts[1] - pts[0]) : (i == pts.Count - 1 ? (pts[i] - pts[i - 1]) : (pts[i + 1] - pts[i - 1]));
                if (dir.sqrMagnitude < 1e-6f) dir = Vector3.up;
                dir.Normalize();
                Vector3 refUp = Mathf.Abs(dir.y) < 0.85f ? Vector3.up : Vector3.right;
                Vector3 b0 = Vector3.Cross(dir, refUp).normalized;
                Vector3 b1 = Vector3.Cross(dir, b0).normalized;
                Vector3 ax = k == 0 ? b0 : b1;
                if (i > 0 && Vector3.Dot(ax, prevN) < 0f) ax = -ax;
                prevN = ax;

                float t = (float)i / (pts.Count - 1);
                float w = Mathf.Lerp(wStart, wEnd, t);
                Color c = Color.Lerp(colStart, colEnd, t);
                verts.Add(pts[i] - ax * w);
                verts.Add(pts[i] + ax * w);
                uvs.Add(new Vector2(0f, t));
                uvs.Add(new Vector2(1f, t));
                cols.Add(c);
                cols.Add(c);
            }
            for (int i = 0; i < pts.Count - 1; i++)
            {
                int r0 = baseV + i * 2;
                int r1 = r0 + 2;
                tris.Add(r0); tris.Add(r0 + 1); tris.Add(r1 + 1);
                tris.Add(r0); tris.Add(r1 + 1); tris.Add(r1);
            }
        }
    }

    void TriggerBolt(int idx, int forceType, int deterministicSeed, Vector2 fixedCgXz, Vector3 fixedCcA, Vector3 fixedCcB, bool freeze)
    {
        if (idx < 0 || idx >= slots.Count) return;
        var s = slots[idx];
        var rng = deterministicSeed != 0 ? new System.Random(deterministicSeed) : autoRng;
        bool isCg = forceType != 0 ? (forceType == 1) : (rng.NextDouble() < 0.60);

        Vector3 pStart, pEnd;
        float jitter;
        if (isCg)
        {
            float sx = deterministicSeed != 0 ? fixedCgXz.x : Mathf.Lerp(-112f, 112f, (float)rng.NextDouble());
            float sz = deterministicSeed != 0 ? fixedCgXz.y : Mathf.Lerp(-82f, 155f, (float)rng.NextDouble());
            float gy = SampleGroundY(sx, sz);
            pEnd = new Vector3(sx, gy, sz);
            pStart = new Vector3(
                sx + Mathf.Lerp(-34f, 34f, (float)rng.NextDouble()),
                Mathf.Lerp(138f, 178f, (float)rng.NextDouble()),
                sz + Mathf.Lerp(-34f, 34f, (float)rng.NextDouble()));
            jitter = 13f;
        }
        else
        {
            if (deterministicSeed != 0)
            {
                pStart = fixedCcA;
                pEnd = fixedCcB;
            }
            else
            {
                pStart = new Vector3(
                    Mathf.Lerp(-115f, 85f, (float)rng.NextDouble()),
                    Mathf.Lerp(90f, 145f, (float)rng.NextDouble()),
                    Mathf.Lerp(-35f, 165f, (float)rng.NextDouble()));
                float ang = (float)(rng.NextDouble() * Mathf.PI * 2.0);
                float dist = Mathf.Lerp(80f, 155f, (float)rng.NextDouble());
                pEnd = pStart + new Vector3(Mathf.Cos(ang) * dist, Mathf.Lerp(-28f, 24f, (float)rng.NextDouble()), Mathf.Sin(ang) * dist);
                pEnd.y = Mathf.Clamp(pEnd.y, 76f, 152f);
            }
            jitter = 15f;
        }

        verts.Clear(); uvs.Clear(); cols.Clear(); tris.Clear();
        var trunk = SubdividePath(pStart, pEnd, jitter, rng, 5);
        float trunkW = isCg ? 0.95f : 1.15f;
        AppendRibbonChain(trunk, trunkW, trunkW * 0.72f, new Color(1f, 1f, 1f, 1f), new Color(0.95f, 0.98f, 1f, 1f));

        int branchCount = rng.Next(2, 5);
        for (int b = 0; b < branchCount; b++)
        {
            int pick = rng.Next(3, Mathf.Max(4, trunk.Count - 5));
            Vector3 bStart = trunk[pick];
            Vector3 mDir = (pEnd - pStart).normalized;
            Vector3 fDir = (mDir + new Vector3(
                Mathf.Lerp(-0.75f, 0.75f, (float)rng.NextDouble()),
                Mathf.Lerp(-0.55f, 0.15f, (float)rng.NextDouble()),
                Mathf.Lerp(-0.75f, 0.75f, (float)rng.NextDouble()))).normalized;
            float bLen = Mathf.Lerp(26f, 68f, (float)rng.NextDouble());
            var bPath = SubdividePath(bStart, bStart + fDir * bLen, jitter * 0.48f, rng, 3);
            AppendRibbonChain(bPath, trunkW * 0.56f, trunkW * 0.14f, new Color(0.84f, 0.92f, 1.0f, 0.72f), new Color(0.75f, 0.88f, 1.0f, 0.18f));
        }

        if (isCg)
        {
            Vector3 forkRoot = trunk[Mathf.Max(0, trunk.Count - 4)];
            for (int gf = 0; gf < 2; gf++)
            {
                Vector3 fend = pEnd + new Vector3(Mathf.Lerp(-4.5f, 4.5f, (float)rng.NextDouble()), 0.15f, Mathf.Lerp(-4.5f, 4.5f, (float)rng.NextDouble()));
                var fpath = SubdividePath(forkRoot, fend, 1.8f, rng, 2);
                AppendRibbonChain(fpath, 0.42f, 0.08f, new Color(0.90f, 0.96f, 1.0f, 0.85f), new Color(0.80f, 0.92f, 1.0f, 0.25f));
            }
        }

        var mesh = s.mf.sharedMesh;
        mesh.Clear();
        mesh.SetVertices(verts);
        mesh.SetUVs(0, uvs);
        mesh.SetColors(cols);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();

        s.mr.enabled = true;
        s.light.enabled = true;
        if (isCg)
        {
            s.light.transform.position = pEnd + Vector3.up * 14f;
            s.light.range = 165f;
            s.light.shadows = LightShadows.Soft;
            s.peakLight = 2800f;
        }
        else
        {
            s.light.transform.position = 0.5f * (pStart + pEnd);
            s.light.range = 340f;
            s.light.shadows = LightShadows.None;
            s.peakLight = 4800f;
        }

        s.active = true;
        s.frozen = freeze;
        s.isCg = isCg;
        s.t = 0f;
        s.dur = Mathf.Lerp(0.24f, 0.42f, (float)rng.NextDouble());
        if (freeze)
        {
            s.light.intensity = s.peakLight;
            if (s.mat != null) s.mat.SetFloat("_Intensity", 1.25f);
        }
    }

    static float BoltEnvelope(float u)
    {
        if (u < 0f || u > 1f) return 0f;
        if (u < 0.25f) return 1f - (u / 0.25f) * 0.65f;
        if (u < 0.42f) return 0.35f + ((u - 0.25f) / 0.17f) * 0.55f;
        float tail = (u - 0.42f) / 0.58f;
        return Mathf.Max(0f, 0.90f * Mathf.Pow(1f - tail, 1.8f));
    }

    public void UpdateFX(float dt, string weatherState, Light sunLight)
    {
        fxTime += dt;
        float flick = 0.84f + 0.12f * Mathf.Sin(fxTime * 17.3f) + 0.08f * Mathf.Sin(fxTime * 29.7f + 1.1f) + 0.06f * Mathf.Cos(fxTime * 43.1f);
        bool isRain = weatherState == "rain";
        bool isAurora = weatherState == "aurora";

        if (FireLight != null)
        {
            float baseE = weatherState == "noon" ? 32f : (isRain ? 48f : 62f);
            FireLight.intensity = baseE * flick;
            FireLight.transform.localPosition = new Vector3(0.08f * Mathf.Sin(fxTime * 11.2f), 1.15f + 0.14f * Mathf.Sin(fxTime * 14.7f), 0.08f * Mathf.Cos(fxTime * 9.3f));
        }
        if (BreachMaterial != null)
            BreachMaterial.SetFloat("_EmissionEnergy", 2.2f * flick);
        if (flameMat != null)
            flameMat.SetFloat("_FxTime", fxTime);
        if (smokeMat != null)
        {
            smokeMat.SetFloat("_FxTime", fxTime);
            if (sunLight != null)
            {
                smokeMat.SetVector("_SunDir", -sunLight.transform.forward);
                smokeMat.SetColor("_SunColor", sunLight.color);
                smokeMat.SetFloat("_SunEnergy", sunLight.intensity);
            }
            smokeMat.SetFloat("_FireUnderlight", (weatherState == "noon" ? 0.75f : (isRain ? 1.35f : 1.85f)) * flick);
        }
        if (smokePs != null)
        {
            var v = smokePs.velocityOverLifetime;
            v.x = new ParticleSystem.MinMaxCurve(isRain ? 2.6f : 1.35f);
            v.y = new ParticleSystem.MinMaxCurve(isRain ? 0.35f : 0.25f);
            v.z = new ParticleSystem.MinMaxCurve(isRain ? -0.45f : -0.35f);
        }
        if (flamePs != null)
        {
            var v = flamePs.velocityOverLifetime;
            v.x = new ParticleSystem.MinMaxCurve(isRain ? 0.9f : 0.35f);
            v.y = new ParticleSystem.MinMaxCurve(0.45f);
            v.z = new ParticleSystem.MinMaxCurve(-0.15f);
        }

        float maxFlash = 0f;
        for (int i = 0; i < slots.Count; i++)
        {
            var s = slots[i];
            if (!isRain)
            {
                s.active = false; s.frozen = false;
                s.mr.enabled = false; s.light.enabled = false;
                continue;
            }
            if (s.active)
            {
                if (s.frozen)
                {
                    s.light.intensity = s.peakLight;
                    if (s.mat != null) s.mat.SetFloat("_Intensity", 1.25f);
                    maxFlash = Mathf.Max(maxFlash, s.isCg ? 0.85f : 1.0f);
                    continue;
                }
                s.t += dt;
                float u = s.t / Mathf.Max(s.dur, 0.05f);
                if (u >= 1f)
                {
                    s.active = false;
                    s.mr.enabled = false;
                    s.light.enabled = false;
                    s.cooldown = Mathf.Lerp(2.6f, 8.8f, (float)autoRng.NextDouble());
                }
                else
                {
                    float env = BoltEnvelope(u);
                    s.light.intensity = s.peakLight * env;
                    if (s.mat != null) s.mat.SetFloat("_Intensity", 1.35f * env);
                    maxFlash = Mathf.Max(maxFlash, env * (s.isCg ? 0.75f : 1.0f));
                }
            }
            else if (AutoLightningEnabled && !LightningFrozen)
            {
                s.cooldown -= dt;
                if (s.cooldown <= 0f)
                {
                    TriggerBolt(i, 0, 0, Vector2.zero, Vector3.zero, Vector3.zero, false);
                    maxFlash = Mathf.Max(maxFlash, 1.0f);
                    if (autoRng.NextDouble() < 0.42)
                    {
                        for (int j = 0; j < slots.Count; j++)
                        {
                            if (j != i && !slots[j].active)
                            {
                                slots[j].cooldown = Mathf.Lerp(0.05f, 0.24f, (float)autoRng.NextDouble());
                                break;
                            }
                        }
                    }
                }
            }
        }

        LightningFlash = isRain ? Mathf.Lerp(LightningFlash, maxFlash, Mathf.Clamp01(dt * 26f)) : 0f;
    }

    public void SpawnFrozenLightning()
    {
        ClearAllBolts();
        LightningFrozen = true;
        int cnt = autoRng.Next(2, 4);
        TriggerBolt(0, 1, 0, Vector2.zero, Vector3.zero, Vector3.zero, true);
        TriggerBolt(1, -1, 0, Vector2.zero, Vector3.zero, Vector3.zero, true);
        if (cnt >= 3)
            TriggerBolt(2, 0, 0, Vector2.zero, Vector3.zero, Vector3.zero, true);
        LightningFlash = 0.92f;
    }

    public void ClearFrozenLightning()
    {
        LightningFrozen = false;
        ClearAllBolts();
    }

    public void ClearAllBolts()
    {
        for (int i = 0; i < slots.Count; i++)
        {
            var s = slots[i];
            s.active = false;
            s.frozen = false;
            s.mr.enabled = false;
            s.light.enabled = false;
            s.light.intensity = 0f;
        }
        LightningFlash = 0f;
    }

    public void TriggerDeterministicLightningShowcase()
    {
        ClearAllBolts();
        LightningFrozen = true;
        TriggerBolt(0, 1, 9101, new Vector2(-28f, -5f), Vector3.zero, Vector3.zero, true);
        TriggerBolt(1, -1, 9102, Vector2.zero, new Vector3(-75f, 118f, 95f), new Vector3(65f, 102f, 130f), true);
        TriggerBolt(2, 1, 9103, new Vector2(56f, 55f), Vector3.zero, Vector3.zero, true);
        LightningFlash = 0.92f;
    }

    public void SetAutoLightningEnabled(bool enabled)
    {
        AutoLightningEnabled = enabled;
        if (!enabled && !LightningFrozen)
            ClearAllBolts();
    }
}
