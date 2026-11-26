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
    Texture2D texSmokeAtlas;
    float fxTime = 0f;
    float waterLevelY = -1.65f;
    Vector4 playfieldBoundsXZ = new Vector4(-110f, 110f, -110f, 110f);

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
        public Vector3 cloudOrigin;
    }

    readonly List<BoltSlot> slots = new List<BoltSlot>();
    readonly List<Vector3> verts = new List<Vector3>(2048);
    readonly List<Vector3> normals = new List<Vector3>(2048);
    readonly List<Vector2> uvs = new List<Vector2>(2048);
    readonly List<Vector2> uv1s = new List<Vector2>(2048);
    readonly List<Color> cols = new List<Color>(2048);
    readonly List<int> tris = new List<int>(3072);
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

    static void SetLayerRecursively(GameObject go, int layer)
    {
        if (go == null) return;
        go.layer = layer;
        for (int i = 0; i < go.transform.childCount; i++)
            SetLayerRecursively(go.transform.GetChild(i).gameObject, layer);
    }

    public void Initialize(GameObject heroSr71, Stage8FSceneData sceneData, Shader sr71Shader, Shader fireSmokeShader, Shader lightningShader)
    {
        if (sceneData != null)
        {
            waterLevelY = sceneData.waterLevelY;
            if (sceneData.playfieldBoundsXZ.y > sceneData.playfieldBoundsXZ.x)
                playfieldBoundsXZ = sceneData.playfieldBoundsXZ;
        }
        BuildEngineFire(heroSr71, sr71Shader, fireSmokeShader);
        BuildLightningPool(lightningShader);
    }

    void BuildEngineFire(GameObject sr71, Shader sr71Sh, Shader fxSh)
    {
        if (sr71 == null || FireRoot != null) return;

        FireRoot = new GameObject("SR71_EngineFire");
        FireRoot.transform.SetParent(sr71.transform, false);
        // Locate starboard nacelle mid-aft upper casing breach directly from instantiated mesh geometry
        float minX = float.MaxValue, maxX = float.MinValue;
        float minZ = float.MaxValue, maxZ = float.MinValue;
        float maxY = float.MinValue;
        var rootInv = sr71.transform.worldToLocalMatrix;
        var filters = sr71.GetComponentsInChildren<MeshFilter>(true);
        foreach (bool nacelleOnly in new[] { true, false })
        {
            foreach (var mf in filters)
            {
                if (mf.sharedMesh == null) continue;
                if (nacelleOnly && mf.name.IndexOf("Nacelle", StringComparison.OrdinalIgnoreCase) < 0) continue;
                var m2r = rootInv * mf.transform.localToWorldMatrix;
                foreach (var v in mf.sharedMesh.vertices)
                {
                    Vector3 lv = m2r.MultiplyPoint3x4(v);
                    if (lv.x <= 2.2f || lv.x >= 5.5f || lv.y <= 1.3f) continue;
                    if (lv.x < minX) minX = lv.x;
                    if (lv.x > maxX) maxX = lv.x;
                    if (lv.y > maxY) maxY = lv.y;
                    if (lv.z < minZ) minZ = lv.z;
                    if (lv.z > maxZ) maxZ = lv.z;
                }
            }
            if (maxX > minX) break;
        }
        Vector3 breachLocal = maxX > minX
            ? new Vector3(0.5f * (minX + maxX), maxY - 0.16f, Mathf.Lerp(minZ, maxZ, 0.48f))
            : new Vector3(3.8f, 3.0f, -5.8f);
        FireRoot.transform.localPosition = breachLocal;
        FireRoot.transform.localRotation = Quaternion.identity;
        Debug.Log($"[Stage8] EngineFire breach local anchor={breachLocal}");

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

        // 2) Compact fiery flames + 3D cauliflower smoke atlas + embers
        if (fxSh != null)
        {
            Texture2D smokeAtlas = BuildSmokeAtlasTex();

            flameMat = new Material(fxSh) { name = "Mat_SR71_FireFlames" };
            flameMat.SetFloat("_FxMode", 1f);
            flameMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            flameMat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            flamePs = CreateParticleEmitter(FireRoot.transform, "SR71_FireFlames", flameMat, maxParticles: 72, rate: 56f, lifetime: 0.68f,
                startSpeedMin: 2.0f, startSpeedMax: 3.3f, sizeMin: 1.00f, sizeMax: 1.60f, gravityMod: -0.05f, prewarm: true,
                sizeCurve: new AnimationCurve(new Keyframe(0f, 0.72f), new Keyframe(0.28f, 1.12f), new Keyframe(1f, 0.35f)),
                colorGrad: MakeGrad(
                    new[] { (0f, new Color(1.0f, 0.88f, 0.45f, 0.95f)), (0.30f, new Color(1.0f, 0.46f, 0.06f, 0.92f)), (0.72f, new Color(0.85f, 0.12f, 0.015f, 0.55f)), (1f, new Color(0.25f, 0.04f, 0.01f, 0f)) }),
                boxSize: new Vector3(0.75f, 0.18f, 0.85f), sortFudge: -1f);
            flamePs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            flamePs.transform.rotation = Quaternion.LookRotation(new Vector3(0.42f, 1.0f, 0.20f).normalized);
            var fShape = flamePs.shape;
            fShape.shapeType = ParticleSystemShapeType.Cone;
            fShape.scale = Vector3.one;
            fShape.angle = 10f;
            fShape.radius = 0.30f;
            fShape.radiusThickness = 0.75f;
            flamePs.Play();

            // 3) Tightly gathered, densely overlapping 3D cauliflower oil smoke column billowing diagonally toward oasis
            smokeMat = new Material(fxSh) { name = "Mat_SR71_FireSmoke" };
            smokeMat.SetFloat("_FxMode", 0f);
            smokeMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            smokeMat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            smokeMat.SetTexture("_SmokeAtlas", smokeAtlas);
            smokeMat.SetColor("_SmokeBaseColor", new Color(0.028f, 0.029f, 0.032f));
            smokeMat.SetColor("_SmokeLitColor", new Color(0.36f, 0.34f, 0.33f));
            smokeMat.SetColor("_FireGlowColor", new Color(1.0f, 0.40f, 0.07f));
            smokeMat.SetFloat("_FireUnderlight", 0.44f);
            smokePs = CreateParticleEmitter(FireRoot.transform, "SR71_FireSmoke", smokeMat, maxParticles: 180, rate: 36f, lifetime: 4.1f,
                startSpeedMin: 4.6f, startSpeedMax: 6.4f, sizeMin: 7.15f, sizeMax: 10.60f, gravityMod: 0f, prewarm: true,
                sizeCurve: new AnimationCurve(new Keyframe(0f, 0.226f), new Keyframe(0.25f, 0.491f), new Keyframe(0.65f, 0.800f), new Keyframe(1f, 1.0f)),
                colorGrad: MakeGrad(
                    new[] { (0f, new Color(0.85f, 0.80f, 0.76f, 0f)), (0.06f, new Color(0.95f, 0.93f, 0.90f, 0.86f)), (0.45f, new Color(0.90f, 0.90f, 0.90f, 0.74f)), (0.80f, new Color(0.84f, 0.84f, 0.86f, 0.36f)), (1f, new Color(0.80f, 0.80f, 0.82f, 0f)) }),
                boxSize: new Vector3(0.75f, 0.28f, 0.85f), sortFudge: 1f);
            smokePs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var sMain = smokePs.main;
            sMain.startLifetime = new ParticleSystem.MinMaxCurve(3.6f, 4.6f);
            smokePs.transform.rotation = Quaternion.LookRotation(new Vector3(0.72f, 0.72f, 0.35f).normalized);
            var sShape = smokePs.shape;
            sShape.shapeType = ParticleSystemShapeType.Cone;
            sShape.scale = Vector3.one;
            sShape.angle = 13.0f;
            sShape.radius = 0.28f;
            sShape.radiusThickness = 0.75f;
            var sVel = smokePs.velocityOverLifetime;
            sVel.enabled = false;
            var sForce = smokePs.forceOverLifetime;
            sForce.enabled = true;
            sForce.space = ParticleSystemSimulationSpace.World;
            sForce.x = new ParticleSystem.MinMaxCurve(0.95f);
            sForce.y = new ParticleSystem.MinMaxCurve(0.65f);
            sForce.z = new ParticleSystem.MinMaxCurve(0.45f);
            var sLim = smokePs.limitVelocityOverLifetime;
            sLim.enabled = true;
            sLim.limit = new ParticleSystem.MinMaxCurve(99f);
            sLim.dampen = 0f;
            sLim.drag = new ParticleSystem.MinMaxCurve(0.08f, 0.11f);
            sLim.multiplyDragByParticleSize = false;
            sLim.multiplyDragByParticleVelocity = false;
            var sRot = smokePs.rotationOverLifetime;
            sRot.enabled = true;
            sRot.z = new ParticleSystem.MinMaxCurve(-0.22f, 0.22f);
            var sNoise = smokePs.noise;
            sNoise.enabled = false;
            var sPr = smokePs.GetComponent<ParticleSystemRenderer>();
            if (sPr != null) sPr.sortMode = ParticleSystemSortMode.Distance;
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
        FireLight.color = new Color(1.0f, 0.40f, 0.07f);
        FireLight.range = 34f;
        FireLight.intensity = 28f;
        FireLight.shadows = LightShadows.Soft;
        FireLight.shadowBias = 0.04f;
        FireLight.shadowNormalBias = 0.25f;
        var ual = flGo.AddComponent<UniversalAdditionalLightData>();
        ual.usePipelineSettings = false;
        ual.additionalLightsShadowResolutionTier = 0; // Low (256) keeps 2048 atlas roomy
        SetLayerRecursively(FireRoot, Stage8Layers.FX);
    }

    Texture2D BuildSmokeAtlasTex()
    {
        if (texSmokeAtlas != null) return texSmokeAtlas;
        const int RES = 256;
        const int CELL = 64;
        texSmokeAtlas = new Texture2D(RES, RES, TextureFormat.RGBA32, mipChain: true, linear: true)
        {
            name = "Tex_SR71_SmokeAtlas_4x4",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear
        };
        var hbuf = new float[CELL * CELL];
        var lobes = new List<Vector4>(10);
        for (int ty = 0; ty < 4; ty++)
        {
            for (int tx = 0; tx < 4; tx++)
            {
                int tileIdx = ty * 4 + tx;
                var rng = new System.Random(9001 + tileIdx * 7919);
                lobes.Clear();
                lobes.Add(new Vector4(0f, 0f, 0.56f, 0.92f));
                for (int li = 0; li < 9; li++)
                {
                    float ang = (float)(rng.NextDouble() * Math.PI * 2.0);
                    float radPos = Mathf.Lerp(0.14f, 0.44f, (float)rng.NextDouble());
                    float lr = Mathf.Lerp(0.24f, 0.42f, (float)rng.NextDouble());
                    float lw = Mathf.Lerp(0.68f, 1.02f, (float)rng.NextDouble());
                    lobes.Add(new Vector4(Mathf.Cos(ang) * radPos, Mathf.Sin(ang) * radPos, lr, lw));
                }
                float ph1 = (float)(rng.NextDouble() * Math.PI * 2.0);
                float ph2 = (float)(rng.NextDouble() * Math.PI * 2.0);

                for (int py = 0; py < CELL; py++)
                {
                    float v = (py + 0.5f) / CELL * 2f - 1f;
                    for (int px = 0; px < CELL; px++)
                    {
                        float u = (px + 0.5f) / CELL * 2f - 1f;
                        float r = Mathf.Sqrt(u * u + v * v);
                        float tEnv = Mathf.Clamp01((r - 0.54f) / (0.94f - 0.54f));
                        float env = 1f - tEnv * tEnv * (3f - 2f * tEnv);
                        float maxH = 0f;
                        for (int li = 0; li < lobes.Count; li++)
                        {
                            Vector4 l = lobes[li];
                            float du = u - l.x;
                            float dv = v - l.y;
                            float d2 = (du * du + dv * dv) / (l.z * l.z);
                            if (d2 < 1f)
                            {
                                float dome = Mathf.Sqrt(1f - d2) * l.w;
                                const float s = 0.14f;
                                float hDiff = Mathf.Clamp01(0.5f + 0.5f * (dome - maxH) / s);
                                maxH = Mathf.Lerp(maxH, dome, hDiff) + s * hDiff * (1f - hDiff);
                            }
                        }
                        float bump = 0.90f + 0.10f * Mathf.Sin(u * 6.5f + ph1) * Mathf.Cos(v * 6.5f + ph2);
                        hbuf[py * CELL + px] = Mathf.Clamp01(maxH * bump * env);
                    }
                }
                for (int py = 0; py < CELL; py++)
                {
                    int y0 = Mathf.Max(0, py - 1);
                    int y1 = Mathf.Min(CELL - 1, py + 1);
                    float v = (py + 0.5f) / CELL * 2f - 1f;
                    for (int px = 0; px < CELL; px++)
                    {
                        int x0 = Mathf.Max(0, px - 1);
                        int x1 = Mathf.Min(CELL - 1, px + 1);
                        float u = (px + 0.5f) / CELL * 2f - 1f;
                        float h = hbuf[py * CELL + px];
                        float dx = (hbuf[py * CELL + x1] - hbuf[py * CELL + x0]) * 3.8f;
                        float dy = (hbuf[y1 * CELL + px] - hbuf[y0 * CELL + px]) * 3.8f;
                        float nx = Mathf.Clamp(-dx + u * 0.42f, -0.95f, 0.95f);
                        float ny = Mathf.Clamp(-dy + v * 0.42f, -0.95f, 0.95f);
                        float tDens = Mathf.Clamp01((h - 0.015f) / (0.34f - 0.015f));
                        float sDens = tDens * tDens * (3f - 2f * tDens);
                        float dens = Mathf.Clamp01(sDens * Mathf.Pow(Mathf.Max(h, 0f), 0.42f));
                        float ridge = Mathf.Clamp01(Mathf.Pow(Mathf.Max(h, 0f), 0.72f) * 1.15f);
                        texSmokeAtlas.SetPixel(tx * CELL + px, ty * CELL + py, new Color(dens, 0.5f + 0.5f * nx, 0.5f + 0.5f * ny, ridge));
                    }
                }
            }
        }
        texSmokeAtlas.Apply(true, true);
        return texSmokeAtlas;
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
        pr.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
        {
            ParticleSystemVertexStream.Position,
            ParticleSystemVertexStream.Color,
            ParticleSystemVertexStream.UV,
            ParticleSystemVertexStream.AgePercent,
            ParticleSystemVertexStream.StableRandomX,
            ParticleSystemVertexStream.Center
        });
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
        SetLayerRecursively(root, Stage8Layers.FX);
    }

    class BoltRng
    {
        public uint state;
        public BoltRng(int seedVal)
        {
            state = unchecked((uint)seedVal);
            if (state == 0u) state = 1u;
        }
        public uint NextU32()
        {
            uint x = state;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            state = x;
            return x;
        }
        public float NextF01() => NextU32() / 4294967295.0f;
        public float RangeF(float a, float b) => a + (b - a) * NextF01();
        public int RangeI(int lo, int hiInclusive) => lo + (int)(NextU32() % (uint)(hiInclusive - lo + 1));
    }

    static Vector3 ToUnity(Vector3 g) => new Vector3(g.x, g.y, -g.z);

    float SampleGroundY(float x, float z)
    {
        float bestY = waterLevelY;
        var hits = Physics.RaycastAll(new Vector3(x, 400f, z), Vector3.down, 800f, Stage8Layers.SolidWorldMask, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < hits.Length; i++)
        {
            if (hits[i].collider == null) continue;
            bestY = Mathf.Max(bestY, hits[i].point.y);
        }
        return Mathf.Max(bestY, waterLevelY);
    }

    static List<Vector3> SubdividePath(Vector3 p0, Vector3 p1, float jitter, BoltRng rng, int gen)
    {
        var pts = new List<Vector3> { p0, p1 };
        float curJ = jitter;
        for (int g = 0; g < gen; g++)
        {
            var nxt = new List<Vector3>(pts.Count * 2);
            float jDecay = g < 2 ? 0.56f : 0.50f;
            for (int i = 0; i < pts.Count - 1; i++)
            {
                Vector3 a = pts[i], b = pts[i + 1];
                float frac = g < 2 ? rng.RangeF(0.36f, 0.64f) : rng.RangeF(0.42f, 0.58f);
                Vector3 mid = Vector3.Lerp(a, b, frac);
                mid += new Vector3(
                    rng.RangeF(-1f, 1f),
                    rng.RangeF(-0.32f, 0.32f),
                    rng.RangeF(-1f, 1f)) * curJ;
                nxt.Add(a);
                nxt.Add(mid);
            }
            nxt.Add(pts[pts.Count - 1]);
            pts = nxt;
            curJ *= jDecay;
        }
        return pts;
    }

    void AppendRibbonPath(List<Vector3> ptsGodot, float wStart, float wEnd, Color colStart, Color colEnd, float seedVal, bool fadeTopCloud)
    {
        if (ptsGodot == null || ptsGodot.Count < 2) return;
        int n = ptsGodot.Count;
        int baseV = verts.Count;
        for (int i = 0; i < n; i++)
        {
            Vector3 gDir = ptsGodot[Mathf.Min(i + 1, n - 1)] - ptsGodot[Mathf.Max(i - 1, 0)];
            if (gDir.sqrMagnitude < 1e-6f)
                gDir = i + 1 < n ? (ptsGodot[i + 1] - ptsGodot[i]) : (ptsGodot[i] - ptsGodot[i - 1]);
            if (gDir.sqrMagnitude < 1e-6f) gDir = Vector3.up;
            gDir.Normalize();

            float t = (float)i / (n - 1);
            float w = Mathf.Lerp(wStart, wEnd, t);
            Color c = Color.Lerp(colStart, colEnd, t);
            if (fadeTopCloud)
                c.a *= Mathf.Clamp01(t / 0.08f);

            Vector3 uPos = ToUnity(ptsGodot[i]);
            Vector3 uDir = ToUnity(gDir);
            verts.Add(uPos);
            verts.Add(uPos);
            normals.Add(uDir);
            normals.Add(uDir);
            uvs.Add(new Vector2(0f, t));
            uvs.Add(new Vector2(1f, t));
            uv1s.Add(new Vector2(w, seedVal));
            uv1s.Add(new Vector2(w, seedVal));
            cols.Add(c);
            cols.Add(c);
        }
        for (int i = 0; i < n - 1; i++)
        {
            int r0 = baseV + i * 2;
            int r1 = r0 + 2;
            tris.Add(r0); tris.Add(r0 + 1); tris.Add(r1 + 1);
            tris.Add(r0); tris.Add(r1 + 1); tris.Add(r1);
        }
    }

    void AddContactGlowQuad(Vector3 centerPosGodot, float radius, Color col)
    {
        int baseV = verts.Count;
        Vector3 uPos = ToUnity(centerPosGodot);
        for (int k = 0; k < 4; k++)
        {
            verts.Add(uPos);
            normals.Add(Vector3.up);
            uv1s.Add(new Vector2(radius, -1f));
            cols.Add(col);
        }
        uvs.Add(new Vector2(0f, 0f));
        uvs.Add(new Vector2(1f, 0f));
        uvs.Add(new Vector2(1f, 1f));
        uvs.Add(new Vector2(0f, 1f));
        tris.Add(baseV); tris.Add(baseV + 1); tris.Add(baseV + 2);
        tris.Add(baseV); tris.Add(baseV + 2); tris.Add(baseV + 3);
    }

    void TriggerBolt(int idx, int forceType, int deterministicSeed, Vector2 fixedCgXzGodot, Vector3 fixedCcAGodot, Vector3 fixedCcBGodot, bool freeze)
    {
        if (idx < 0 || idx >= slots.Count) return;
        var s = slots[idx];
        int seedInit = deterministicSeed != 0 ? deterministicSeed : autoRng.Next(1, int.MaxValue);
        var rng = new BoltRng(seedInit);
        bool isCg = forceType != 0 ? (forceType == 1) : (rng.NextF01() < 0.60f);

        Vector3 pStart, pEnd;
        float jitter;
        if (isCg)
        {
            float sx = deterministicSeed != 0 ? fixedCgXzGodot.x : rng.RangeF(playfieldBoundsXZ.x, playfieldBoundsXZ.y);
            float sz = deterministicSeed != 0 ? fixedCgXzGodot.y : rng.RangeF(-playfieldBoundsXZ.w, -playfieldBoundsXZ.z);
            float gy = SampleGroundY(sx, -sz);
            pEnd = new Vector3(sx, gy, sz);
            pStart = new Vector3(
                sx + rng.RangeF(-34f, 34f),
                rng.RangeF(138f, 178f),
                sz + rng.RangeF(-34f, 34f));
            jitter = 13f;
        }
        else
        {
            if (deterministicSeed != 0)
            {
                pStart = fixedCcAGodot;
                pEnd = fixedCcBGodot;
            }
            else
            {
                pStart = new Vector3(
                    rng.RangeF(playfieldBoundsXZ.x, playfieldBoundsXZ.y),
                    rng.RangeF(90f, 145f),
                    rng.RangeF(-playfieldBoundsXZ.w, -playfieldBoundsXZ.z));
                float ang = rng.RangeF(0f, Mathf.PI * 2f);
                float dist = rng.RangeF(80f, 155f);
                pEnd = pStart + new Vector3(Mathf.Cos(ang) * dist, rng.RangeF(-28f, 24f), Mathf.Sin(ang) * dist);
                pEnd.y = Mathf.Clamp(pEnd.y, 76f, 152f);
            }
            jitter = 15f;
        }

        s.cloudOrigin = ToUnity(isCg ? pStart : 0.5f * (pStart + pEnd));
        verts.Clear(); normals.Clear(); uvs.Clear(); uv1s.Clear(); cols.Clear(); tris.Clear();
        var trunk = SubdividePath(pStart, pEnd, jitter, rng, 6);
        float trunkW = isCg ? 0.68f : 0.80f;
        float seedF = rng.RangeF(0.1f, 9.5f);
        AppendRibbonPath(trunk, trunkW, trunkW * 0.62f, new Color(1f, 1f, 1f, 1f), new Color(0.96f, 0.98f, 1f, 1f), seedF, isCg);

        int branchCount = rng.RangeI(3, 5);
        for (int b = 0; b < branchCount; b++)
        {
            int pick = rng.RangeI(4, Mathf.Max(5, trunk.Count - 8));
            Vector3 bStart = trunk[pick];
            Vector3 mDir = (pEnd - pStart).normalized;
            Vector3 fDir = (mDir + new Vector3(
                rng.RangeF(-0.78f, 0.78f),
                rng.RangeF(-0.55f, 0.12f),
                rng.RangeF(-0.78f, 0.78f))).normalized;
            float bLen = rng.RangeF(28f, 72f);
            var bPath = SubdividePath(bStart, bStart + fDir * bLen, jitter * 0.44f, rng, 4);
            AppendRibbonPath(bPath, trunkW * 0.48f, trunkW * 0.10f, new Color(0.92f, 0.95f, 1f, 0.78f), new Color(0.75f, 0.85f, 1f, 0.18f), seedF + b * 1.7f, false);

            int subCount = rng.RangeI(1, 2);
            for (int sb = 0; sb < subCount; sb++)
            {
                int tPick = rng.RangeI(2, Mathf.Max(3, bPath.Count - 4));
                Vector3 tStart = bPath[tPick];
                Vector3 tDir = (fDir + new Vector3(
                    rng.RangeF(-0.65f, 0.65f),
                    rng.RangeF(-0.50f, 0.15f),
                    rng.RangeF(-0.65f, 0.65f))).normalized;
                float tLen = rng.RangeF(12f, 28f);
                var tPath = SubdividePath(tStart, tStart + tDir * tLen, jitter * 0.22f, rng, 3);
                AppendRibbonPath(tPath, trunkW * 0.22f, trunkW * 0.05f, new Color(0.84f, 0.88f, 1f, 0.42f), new Color(0.70f, 0.80f, 1f, 0.08f), seedF + (b * 3 + sb) * 2.1f, false);
            }
        }

        if (isCg)
        {
            Vector3 forkRoot = trunk[Mathf.Max(0, trunk.Count - 7)];
            int gfCount = rng.RangeI(2, 3);
            for (int gf = 0; gf < gfCount; gf++)
            {
                Vector3 fend = pEnd + new Vector3(rng.RangeF(-4.5f, 4.5f), 0.10f, rng.RangeF(-4.5f, 4.5f));
                var fpath = SubdividePath(forkRoot, fend, 1.6f, rng, 3);
                AppendRibbonPath(fpath, 0.34f, 0.06f, new Color(0.92f, 0.96f, 1f, 0.86f), new Color(0.78f, 0.88f, 1f, 0.22f), seedF + gf * 3.1f, false);
            }
            AddContactGlowQuad(pEnd + new Vector3(0f, 0.45f, 0f), 4.8f, new Color(0.82f, 0.92f, 1f, 0.88f));
        }

        var mesh = s.mf.sharedMesh;
        mesh.Clear();
        mesh.SetVertices(verts);
        mesh.SetNormals(normals);
        mesh.SetUVs(0, uvs);
        mesh.SetUVs(1, uv1s);
        mesh.SetColors(cols);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();

        s.mr.enabled = true;
        s.light.enabled = true;
        if (isCg)
        {
            s.light.transform.position = ToUnity(pEnd) + Vector3.up * 14f;
            s.light.range = 165f;
            s.light.shadows = LightShadows.Soft;
            s.peakLight = 2800f;
        }
        else
        {
            s.light.transform.position = ToUnity(0.5f * (pStart + pEnd));
            s.light.range = 340f;
            s.light.shadows = LightShadows.None;
            s.peakLight = 4800f;
        }

        s.active = true;
        s.frozen = freeze;
        s.isCg = isCg;
        s.t = 0f;
        s.dur = rng.RangeF(0.32f, 0.48f);
        if (freeze)
        {
            s.light.intensity = s.peakLight;
            if (s.mat != null) s.mat.SetFloat("_Intensity", 1.25f);
        }
    }

    static float BoltEnvelope(float u)
    {
        if (u < 0f || u > 1f) return 0f;
        if (u < 0.16f) return 1.0f - (u / 0.16f) * 0.74f;
        if (u < 0.34f) return 0.26f + ((u - 0.16f) / 0.18f) * 0.72f;
        if (u < 0.52f) return 0.98f - ((u - 0.34f) / 0.18f) * 0.68f;
        if (u < 0.68f) return 0.30f + ((u - 0.52f) / 0.16f) * 0.42f;
        float tail = (u - 0.68f) / 0.32f;
        return Mathf.Max(0f, 0.72f * Mathf.Pow(1f - tail, 1.9f));
    }

    public void UpdateFX(float dt, string weatherState, Light sunLight)
    {
        fxTime += dt;
        float flick = 0.84f + 0.12f * Mathf.Sin(fxTime * 17.3f) + 0.08f * Mathf.Sin(fxTime * 29.7f + 1.1f) + 0.06f * Mathf.Cos(fxTime * 43.1f);
        bool isRain = weatherState == "rain";
        bool isAurora = weatherState == "aurora";

        if (FireLight != null)
        {
            float baseE = weatherState == "noon" ? 30f : (isRain ? 44f : 56f);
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
            if (FireRoot != null)
                smokeMat.SetVector("_FireOriginWS", FireRoot.transform.position);
            if (sunLight != null)
            {
                smokeMat.SetVector("_SunDir", -sunLight.transform.forward);
                smokeMat.SetColor("_SunColor", sunLight.color);
                smokeMat.SetFloat("_SunEnergy", sunLight.intensity);
            }
            smokeMat.SetFloat("_FireUnderlight", (weatherState == "noon" ? 0.42f : (isRain ? 0.72f : 0.95f)) * flick);
        }
        if (smokePs != null)
        {
            var f = smokePs.forceOverLifetime;
            f.x = new ParticleSystem.MinMaxCurve(isRain ? 1.85f : 0.95f);
            f.y = new ParticleSystem.MinMaxCurve(isRain ? 0.45f : 0.65f);
            f.z = new ParticleSystem.MinMaxCurve(isRain ? 0.65f : 0.45f);
        }
        if (flamePs != null)
        {
            var v = flamePs.velocityOverLifetime;
            v.x = new ParticleSystem.MinMaxCurve(isRain ? 0.95f : 0.35f);
            v.y = new ParticleSystem.MinMaxCurve(0.45f);
            v.z = new ParticleSystem.MinMaxCurve(0.18f);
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
        TriggerBolt(0, 1, 9101, new Vector2(-28f, 5f), Vector3.zero, Vector3.zero, true);
        TriggerBolt(1, -1, 9102, Vector2.zero, new Vector3(-75f, 118f, -95f), new Vector3(65f, 102f, -130f), true);
        TriggerBolt(2, 1, 9103, new Vector2(56f, -55f), Vector3.zero, Vector3.zero, true);
        LightningFlash = 0.92f;
    }

    public void SetAutoLightningEnabled(bool enabled)
    {
        AutoLightningEnabled = enabled;
        if (!enabled && !LightningFrozen)
            ClearAllBolts();
    }

    public void FillRainLights(Vector4[] posArr, Vector4[] colArr)
    {
        int n = Mathf.Min(4, slots.Count);
        for (int i = 0; i < n; i++)
        {
            var s = slots[i];
            if (s.active && s.light != null && s.light.enabled)
            {
                Vector3 lp = s.light.transform.position;
                float lrange = s.isCg ? 145f : 230f;
                float u = s.frozen ? 1f : BoltEnvelope(s.t / Mathf.Max(s.dur, 0.05f));
                float lmul = (s.isCg ? 4.8f : 2.8f) * u;
                posArr[2 + i] = new Vector4(lp.x, lp.y, lp.z, 1f / lrange);
                colArr[2 + i] = new Vector4(0.60f * lmul, 0.78f * lmul, 1.0f * lmul, 0.55f);
            }
        }
    }

    public void FillBoltCloudDirs(Vector3 camPos, Vector4[] dirs)
    {
        int n = Mathf.Min(4, slots.Count);
        for (int i = 0; i < n; i++)
        {
            var s = slots[i];
            if (!s.active) continue;
            Vector3 d = (s.cloudOrigin - camPos).normalized;
            float u = s.frozen ? 1f : BoltEnvelope(s.t / Mathf.Max(s.dur, 0.05f));
            float strength = Mathf.Clamp(u * (s.isCg ? 1.0f : 1.25f), 0f, 1.35f);
            dirs[i] = new Vector4(d.x, d.y, d.z, strength);
        }
    }
}
