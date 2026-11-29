using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Dwd.SimCore;

public class Stage9AVfxController : MonoBehaviour
{
    const int MaxTransients = 160;
    const int HitRigCount = 8;
    const int WreckRigCount = 14;
    const int ShadowWreckSlots = 1;

    const float HitBurnSeconds = 0.38f;
    const float HitLightSeconds = 0.55f;
    const float WreckTotalBurnSeconds = 15.0f;
    const float WreckFadeStartSeconds = 12.0f;

    struct SimpleFx
    {
        public GameObject Go;
        public MeshRenderer Rend;
        public float Age;
        public float Duration;
        public Vector3 Velocity;
        public float StartScale;
        public float EndScale;
        public Color BaseColor;
    }

    struct RingFx
    {
        public GameObject Go;
        public LineRenderer Line;
        public float Age;
        public float Duration;
        public float StartScale;
        public float EndScale;
        public Color BaseColor;
    }

    class SmokeFireRig
    {
        public GameObject Root;
        public ParticleSystem FlamePs;
        public ParticleSystem SmokePs;
        public ParticleSystem EmberPs;
        public Light PointLight;
        public bool IsWreck;
        public bool Active;
        public float Age;
        public float PeakLightIntensity;
        public float BaseFlameRate;
        public float BaseSmokeRate;
        public float BaseEmberRate;
        public uint LastTriggeredOrder;
    }

    readonly List<GameObject> projectileVisuals = new List<GameObject>(128);
    readonly List<SimpleFx> simpleTransients = new List<SimpleFx>(MaxTransients);
    readonly List<RingFx> ringTransients = new List<RingFx>(32);
    readonly List<SmokeFireRig> hitRigs = new List<SmokeFireRig>(HitRigCount);
    readonly List<SmokeFireRig> wreckRigs = new List<SmokeFireRig>(WreckRigCount);

    public Material unlitTemplateMaterial;
    public Shader fireSmokeShader;
    public Shader sr71Shader;

    public int ActiveWreckRigsCount
    {
        get
        {
            int c = 0;
            for (int i = 0; i < wreckRigs.Count; i++) if (wreckRigs[i].Active) c++;
            return c;
        }
    }

    public int ActiveHitRigsCount
    {
        get
        {
            int c = 0;
            for (int i = 0; i < hitRigs.Count; i++) if (hitRigs[i].Active) c++;
            return c;
        }
    }

    Mesh sphereMesh;
    Mesh cubeMesh;
    Material unlitTemplateMat;
    Material blueTracerMat;
    Material redTracerMat;
    MaterialPropertyBlock propBlock;
    Texture2D texSmokeAtlas;
    Material flameMat;
    Material smokeMat;
    Material emberMat;
    uint triggerCounter = 1;

    void Awake()
    {
        propBlock = new MaterialPropertyBlock();

        var tmpSphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        sphereMesh = tmpSphere.GetComponent<MeshFilter>().sharedMesh;
        DestroyImmediate(tmpSphere);

        var tmpCube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cubeMesh = tmpCube.GetComponent<MeshFilter>().sharedMesh;
        DestroyImmediate(tmpCube);

        if (unlitTemplateMaterial != null)
            unlitTemplateMat = new Material(unlitTemplateMaterial);
        else
            unlitTemplateMat = new Material(Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default"));

        blueTracerMat = new Material(unlitTemplateMat) { color = new Color(0.45f, 1.15f, 1.45f, 1f) };
        if (blueTracerMat.HasProperty("_BaseColor")) blueTracerMat.SetColor("_BaseColor", new Color(0.45f, 1.15f, 1.45f, 1f));
        redTracerMat = new Material(unlitTemplateMat) { color = new Color(1.45f, 0.55f, 0.18f, 1f) };
        if (redTracerMat.HasProperty("_BaseColor")) redTracerMat.SetColor("_BaseColor", new Color(1.45f, 0.55f, 0.18f, 1f));

        BuildFireSmokeMaterials();
        BuildRigPools();
    }

    void BuildFireSmokeMaterials()
    {
        Shader fxSh = fireSmokeShader != null ? fireSmokeShader : Shader.Find("Stage8F/FireSmoke");
        if (fxSh == null)
        {
            Debug.LogWarning("[Stage9AVfx] Stage8F/FireSmoke shader not found; falling back to unlit.");
            fxSh = unlitTemplateMat.shader;
        }

        texSmokeAtlas = BuildSmokeAtlasTex();

        flameMat = new Material(fxSh) { name = "Mat_Stage9A_TankFireFlames" };
        flameMat.SetFloat("_FxMode", 1f);
        flameMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        flameMat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);

        smokeMat = new Material(fxSh) { name = "Mat_Stage9A_TankFireSmoke" };
        smokeMat.SetFloat("_FxMode", 0f);
        smokeMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        smokeMat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        smokeMat.SetTexture("_SmokeAtlas", texSmokeAtlas);
        smokeMat.SetColor("_SmokeBaseColor", new Color(0.028f, 0.029f, 0.032f));
        smokeMat.SetColor("_SmokeLitColor", new Color(0.36f, 0.34f, 0.33f));
        smokeMat.SetColor("_FireGlowColor", new Color(1.0f, 0.40f, 0.07f));
        smokeMat.SetFloat("_FireUnderlight", 0.48f);

        emberMat = new Material(fxSh) { name = "Mat_Stage9A_TankFireEmbers" };
        emberMat.SetFloat("_FxMode", 2f);
        emberMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        emberMat.SetFloat("_DstBlend", (float)BlendMode.One);
    }

    void BuildRigPools()
    {
        for (int i = 0; i < HitRigCount; i++)
        {
            hitRigs.Add(CreateSmokeFireRig($"TankHitRig_{i:D2}", isWreck: false, castsShadow: false));
        }
        for (int i = 0; i < WreckRigCount; i++)
        {
            wreckRigs.Add(CreateSmokeFireRig($"TankWreckRig_{i:D2}", isWreck: true, castsShadow: i < ShadowWreckSlots));
        }
    }

    SmokeFireRig CreateSmokeFireRig(string rigName, bool isWreck, bool castsShadow)
    {
        var root = new GameObject(rigName);
        root.transform.SetParent(transform, false);
        root.layer = Stage8Layers.FX;

        float scaleMul = isWreck ? 1.15f : 0.72f;
        float flameRate = isWreck ? 44f : 72f;
        float smokeRate = isWreck ? 26f : 42f;
        float emberRate = isWreck ? 14f : 26f;

        var flamePs = CreateParticleEmitter(root.transform, rigName + "_Flames", flameMat,
            maxParticles: isWreck ? 64 : 40,
            rate: flameRate,
            lifetime: isWreck ? 0.72f : 0.45f,
            startSpeedMin: 1.8f * scaleMul,
            startSpeedMax: 3.4f * scaleMul,
            sizeMin: 1.2f * scaleMul,
            sizeMax: 2.1f * scaleMul,
            gravityMod: -0.05f,
            sizeCurve: new AnimationCurve(new Keyframe(0f, 0.72f), new Keyframe(0.28f, 1.15f), new Keyframe(1f, 0.35f)),
            colorGrad: MakeGrad(new[]
            {
                (0f, new Color(1.0f, 0.90f, 0.48f, 0.96f)),
                (0.32f, new Color(1.0f, 0.46f, 0.06f, 0.92f)),
                (0.74f, new Color(0.85f, 0.12f, 0.015f, 0.52f)),
                (1f, new Color(0.25f, 0.04f, 0.01f, 0f))
            }),
            coneAngle: isWreck ? 16f : 32f,
            coneRadius: isWreck ? 0.48f : 0.65f,
            sortFudge: -1f);
        flamePs.transform.rotation = Quaternion.LookRotation(new Vector3(0.36f, 1.0f, 0.18f).normalized);

        var smokePs = CreateParticleEmitter(root.transform, rigName + "_Smoke", smokeMat,
            maxParticles: isWreck ? 130 : 48,
            rate: smokeRate,
            lifetime: isWreck ? 3.8f : 1.9f,
            startSpeedMin: isWreck ? 4.4f : 3.6f,
            startSpeedMax: isWreck ? 6.4f : 5.8f,
            sizeMin: isWreck ? 5.6f : 3.6f,
            sizeMax: isWreck ? 8.8f : 5.6f,
            gravityMod: 0f,
            sizeCurve: new AnimationCurve(new Keyframe(0f, 0.22f), new Keyframe(0.25f, 0.50f), new Keyframe(0.65f, 0.82f), new Keyframe(1f, 1.0f)),
            colorGrad: MakeGrad(new[]
            {
                (0f, new Color(0.85f, 0.80f, 0.76f, 0f)),
                (0.06f, new Color(0.95f, 0.93f, 0.90f, isWreck ? 0.86f : 0.72f)),
                (0.48f, new Color(0.90f, 0.90f, 0.90f, isWreck ? 0.72f : 0.52f)),
                (0.82f, new Color(0.84f, 0.84f, 0.86f, 0.32f)),
                (1f, new Color(0.80f, 0.80f, 0.82f, 0f))
            }),
            coneAngle: isWreck ? 13f : 26f,
            coneRadius: isWreck ? 0.42f : 0.55f,
            sortFudge: 1f);
        smokePs.transform.rotation = Quaternion.LookRotation(new Vector3(0.66f, 0.76f, 0.30f).normalized);

        var sForce = smokePs.forceOverLifetime;
        sForce.enabled = true;
        sForce.space = ParticleSystemSimulationSpace.World;
        sForce.x = new ParticleSystem.MinMaxCurve(0.90f);
        sForce.y = new ParticleSystem.MinMaxCurve(0.65f);
        sForce.z = new ParticleSystem.MinMaxCurve(0.40f);
        var sLim = smokePs.limitVelocityOverLifetime;
        sLim.enabled = true;
        sLim.limit = new ParticleSystem.MinMaxCurve(99f);
        sLim.dampen = 0f;
        sLim.drag = new ParticleSystem.MinMaxCurve(0.08f, 0.11f);
        var sRot = smokePs.rotationOverLifetime;
        sRot.enabled = true;
        sRot.z = new ParticleSystem.MinMaxCurve(-0.22f, 0.22f);
        var sPr = smokePs.GetComponent<ParticleSystemRenderer>();
        if (sPr != null) sPr.sortMode = ParticleSystemSortMode.Distance;

        var emberPs = CreateParticleEmitter(root.transform, rigName + "_Embers", emberMat,
            maxParticles: isWreck ? 42 : 28,
            rate: emberRate,
            lifetime: isWreck ? 2.0f : 1.1f,
            startSpeedMin: 4.5f,
            startSpeedMax: 9.2f,
            sizeMin: 0.16f,
            sizeMax: 0.34f,
            gravityMod: 0.16f,
            sizeCurve: new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f, 0.25f)),
            colorGrad: MakeGrad(new[]
            {
                (0f, new Color(1.0f, 0.90f, 0.45f, 1f)),
                (0.55f, new Color(1.0f, 0.42f, 0.06f, 0.90f)),
                (1f, new Color(0.70f, 0.10f, 0.01f, 0f))
            }),
            coneAngle: isWreck ? 22f : 38f,
            coneRadius: 0.45f,
            sortFudge: -2f);
        emberPs.transform.rotation = Quaternion.LookRotation(new Vector3(0.32f, 1.0f, 0.16f).normalized);

        var lightGo = new GameObject(rigName + "_Light");
        lightGo.transform.SetParent(root.transform, false);
        lightGo.transform.localPosition = new Vector3(0f, isWreck ? 1.15f : 1.0f, 0f);
        var pt = lightGo.AddComponent<Light>();
        pt.type = LightType.Point;
        pt.color = new Color(1.0f, 0.62f, 0.24f);
        pt.range = isWreck ? 14.5f : 18f;
        pt.intensity = 0f;
        pt.shadows = castsShadow ? LightShadows.Soft : LightShadows.None;
        pt.shadowBias = 0.04f;
        pt.shadowNormalBias = 0.25f;
        var ual = lightGo.AddComponent<UniversalAdditionalLightData>();
        ual.usePipelineSettings = false;
        ual.additionalLightsShadowResolutionTier = 0;
        pt.enabled = false;

        root.SetActive(false);

        return new SmokeFireRig
        {
            Root = root,
            FlamePs = flamePs,
            SmokePs = smokePs,
            EmberPs = emberPs,
            PointLight = pt,
            IsWreck = isWreck,
            Active = false,
            Age = 0f,
            PeakLightIntensity = isWreck ? 24f : 52f,
            BaseFlameRate = flameRate,
            BaseSmokeRate = smokeRate,
            BaseEmberRate = emberRate,
            LastTriggeredOrder = 0
        };
    }

    static ParticleSystem CreateParticleEmitter(Transform parent, string name, Material mat, int maxParticles, float rate, float lifetime,
        float startSpeedMin, float startSpeedMax, float sizeMin, float sizeMax, float gravityMod,
        AnimationCurve sizeCurve, Gradient colorGrad, float coneAngle, float coneRadius, float sortFudge)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.layer = Stage8Layers.FX;
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.playOnAwake = false;
        main.duration = 6f;
        main.loop = true;
        main.prewarm = false;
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
        sh.shapeType = ParticleSystemShapeType.Cone;
        sh.angle = coneAngle;
        sh.radius = coneRadius;
        sh.radiusThickness = 0.75f;

        var colLife = ps.colorOverLifetime;
        colLife.enabled = true;
        colLife.color = new ParticleSystem.MinMaxGradient(colorGrad);

        var sizeLife = ps.sizeOverLifetime;
        sizeLife.enabled = true;
        sizeLife.size = new ParticleSystem.MinMaxCurve(1f, sizeCurve);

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
        return ps;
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

    Texture2D BuildSmokeAtlasTex()
    {
        const int RES = 256;
        const int CELL = 64;
        var tex = new Texture2D(RES, RES, TextureFormat.RGBA32, mipChain: true, linear: true)
        {
            name = "Tex_Stage9A_SmokeAtlas_4x4",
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
                        tex.SetPixel(tx * CELL + px, ty * CELL + py, new Color(dens, 0.5f + 0.5f * nx, 0.5f + 0.5f * ny, ridge));
                    }
                }
            }
        }
        tex.Apply(true, true);
        return tex;
    }

    public void SyncProjectiles(ProjectileSnapshot[] prev, ProjectileSnapshot[] curr, int maxCount, float alpha, Func<float, float, float> sampleTerrainY)
    {
        while (projectileVisuals.Count < maxCount)
        {
            var go = new GameObject($"Shell_{projectileVisuals.Count:D3}");
            go.transform.SetParent(transform, false);
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = cubeMesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = blueTracerMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            go.SetActive(false);
            projectileVisuals.Add(go);
        }

        for (int i = 0; i < maxCount; i++)
        {
            var go = projectileVisuals[i];
            if (curr[i].Active == 0)
            {
                if (go.activeSelf) go.SetActive(false);
                continue;
            }

            if (!go.activeSelf) go.SetActive(true);
            bool hasPrev = prev[i].Active != 0;
            float x = hasPrev ? Mathf.Lerp(Stage9ARtsBootstrap.ToFloat(prev[i].Pos.X), Stage9ARtsBootstrap.ToFloat(curr[i].Pos.X), alpha) : Stage9ARtsBootstrap.ToFloat(curr[i].Pos.X);
            float z = hasPrev ? Mathf.Lerp(Stage9ARtsBootstrap.ToFloat(prev[i].Pos.Z), Stage9ARtsBootstrap.ToFloat(curr[i].Pos.Z), alpha) : Stage9ARtsBootstrap.ToFloat(curr[i].Pos.Z);
            float gy = sampleTerrainY(x, z);
            float py = hasPrev ? Mathf.Lerp(Stage9ARtsBootstrap.ToFloat(prev[i].PosY), Stage9ARtsBootstrap.ToFloat(curr[i].PosY), alpha) : Stage9ARtsBootstrap.ToFloat(curr[i].PosY);
            float heightOff = curr[i].Kind == ProjectileKind.DroneBomb
                ? py
                : (curr[i].Kind == ProjectileKind.TankShell ? 1.55f : (curr[i].Kind == ProjectileKind.SniperRound ? 1.05f : 1.48f));
            go.transform.position = new Vector3(x, gy + heightOff, z);

            float vy = hasPrev ? (Stage9ARtsBootstrap.ToFloat(curr[i].PosY) - Stage9ARtsBootstrap.ToFloat(prev[i].PosY)) * 20f : -0.5f;
            Vector3 vel = curr[i].Kind == ProjectileKind.DroneBomb
                ? new Vector3(Stage9ARtsBootstrap.ToFloat(curr[i].Vel.X), vy, Stage9ARtsBootstrap.ToFloat(curr[i].Vel.Z))
                : new Vector3(Stage9ARtsBootstrap.ToFloat(curr[i].Vel.X), 0f, Stage9ARtsBootstrap.ToFloat(curr[i].Vel.Z));
            if (vel.sqrMagnitude > 0.01f)
                go.transform.rotation = Quaternion.LookRotation(vel.normalized, Vector3.up);
            go.transform.localScale = curr[i].Kind == ProjectileKind.DroneBomb
                ? new Vector3(0.32f, 0.32f, 0.85f)
                : (curr[i].Kind == ProjectileKind.TankShell
                    ? new Vector3(0.32f, 0.32f, 2.8f)
                    : (curr[i].Kind == ProjectileKind.SniperRound ? new Vector3(0.11f, 0.11f, 3.8f) : new Vector3(0.09f, 0.09f, 1.9f)));
            go.GetComponent<MeshRenderer>().sharedMaterial = curr[i].Team == Team.Blue ? blueTracerMat : redTracerMat;
        }
    }

    public void SpawnMuzzleFlash(Vector3 pos)
    {
        SpawnSimpleFx(pos, sphereMesh, new Color(2.4f, 1.95f, 0.72f, 0.95f), 0.75f, 1.85f, 0.14f, Vector3.zero);
    }

    public void SpawnSmallMuzzleFlash(Vector3 pos, bool isSniper)
    {
        float s0 = isSniper ? 0.36f : 0.24f;
        float s1 = isSniper ? 0.80f : 0.52f;
        SpawnSimpleFx(pos, sphereMesh, new Color(2.6f, 2.15f, 0.85f, 0.96f), s0, s1, 0.09f, Vector3.zero);
    }

    public void SpawnBulletImpact(Vector3 pos)
    {
        SpawnSimpleFx(pos, sphereMesh, new Color(2.2f, 1.65f, 0.55f, 0.92f), 0.22f, 0.55f, 0.14f, Vector3.up * 0.85f);
    }

    public void SpawnCoverSpark(Vector3 pos)
    {
        SpawnSimpleFx(pos, sphereMesh, new Color(0.35f, 0.92f, 1.0f, 0.95f), 0.18f, 0.48f, 0.16f, Vector3.up * 0.65f);
    }

    public void SpawnExplosion(Vector3 pos, float scale)
    {
        bool isWreck = scale >= 1.6f;
        var pool = isWreck ? wreckRigs : hitRigs;
        SmokeFireRig rig = AcquireRig(pool);
        ActivateRig(rig, pos);
    }

    public void SpawnTrackDust(Vector3 pos)
    {
        SpawnSimpleFx(pos, sphereMesh, new Color(0.76f, 0.56f, 0.42f, 0.34f), 0.45f, 1.35f, 0.55f, Vector3.up * 0.95f);
    }

    public void SpawnMoveMarker(Vector3 pos)
    {
        SpawnRingFx(pos, new Color(0.25f, 1f, 0.42f, 1f), 2.8f, 0.6f, 0.75f);
    }

    public void SpawnAttackMarker(Vector3 pos)
    {
        SpawnRingFx(pos, new Color(1f, 0.22f, 0.18f, 1f), 3.6f, 1.8f, 0.70f);
    }

    SmokeFireRig AcquireRig(List<SmokeFireRig> pool)
    {
        SmokeFireRig oldest = pool[0];
        for (int i = 0; i < pool.Count; i++)
        {
            if (!pool[i].Active) return pool[i];
            if (pool[i].LastTriggeredOrder < oldest.LastTriggeredOrder) oldest = pool[i];
        }
        return oldest;
    }

    void ActivateRig(SmokeFireRig rig, Vector3 pos)
    {
        rig.Root.SetActive(true);
        rig.Root.transform.position = pos;
        rig.Active = true;
        rig.Age = 0f;
        rig.LastTriggeredOrder = triggerCounter++;

        SetEmitterRate(rig.FlamePs, rig.BaseFlameRate);
        SetEmitterRate(rig.SmokePs, rig.BaseSmokeRate);
        SetEmitterRate(rig.EmberPs, rig.BaseEmberRate);

        rig.FlamePs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        rig.SmokePs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        rig.EmberPs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        rig.FlamePs.Play();
        rig.SmokePs.Play();
        rig.EmberPs.Play();

        if (!rig.IsWreck)
        {
            // Immediate crisp hit burst
            rig.FlamePs.Emit(12);
            rig.SmokePs.Emit(10);
            rig.EmberPs.Emit(8);
        }
        else
        {
            rig.FlamePs.Emit(18);
            rig.SmokePs.Emit(16);
            rig.EmberPs.Emit(14);
        }

        if (rig.PointLight != null)
        {
            rig.PointLight.enabled = true;
            rig.PointLight.intensity = rig.PeakLightIntensity;
        }
    }

    static void SetEmitterRate(ParticleSystem ps, float rate)
    {
        if (ps == null) return;
        var em = ps.emission;
        em.rateOverTime = rate;
    }

    void SpawnSimpleFx(Vector3 pos, Mesh mesh, Color col, float startScale, float endScale, float dur, Vector3 vel)
    {
        if (simpleTransients.Count >= MaxTransients)
        {
            if (simpleTransients[0].Go != null) Destroy(simpleTransients[0].Go);
            simpleTransients.RemoveAt(0);
        }

        var go = new GameObject("Fx");
        go.transform.SetParent(transform, false);
        go.transform.position = pos;
        go.transform.localScale = Vector3.one * startScale;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = unlitTemplateMat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        ApplyBlockColor(mr, col);

        simpleTransients.Add(new SimpleFx
        {
            Go = go,
            Rend = mr,
            Age = 0f,
            Duration = dur,
            Velocity = vel,
            StartScale = startScale,
            EndScale = endScale,
            BaseColor = col
        });
    }

    void SpawnRingFx(Vector3 pos, Color col, float startRadius, float endRadius, float dur)
    {
        var go = new GameObject("OrderMarker");
        go.transform.SetParent(transform, false);
        go.transform.position = pos;
        var lr = go.AddComponent<LineRenderer>();
        lr.useWorldSpace = false;
        lr.loop = true;
        lr.widthMultiplier = 0.28f;
        lr.positionCount = 28;
        lr.shadowCastingMode = ShadowCastingMode.Off;
        lr.sharedMaterial = unlitTemplateMat;
        ApplyBlockColor(lr, col);
        for (int i = 0; i < 28; i++)
        {
            float a = i * Mathf.PI * 2f / 28f;
            lr.SetPosition(i, new Vector3(Mathf.Cos(a), 0.1f, Mathf.Sin(a)));
        }
        go.transform.localScale = Vector3.one * startRadius;

        ringTransients.Add(new RingFx
        {
            Go = go,
            Line = lr,
            Age = 0f,
            Duration = dur,
            StartScale = startRadius,
            EndScale = endRadius,
            BaseColor = col
        });
    }

    void ApplyBlockColor(Renderer r, Color col)
    {
        if (r == null) return;
        propBlock.Clear();
        propBlock.SetColor("_BaseColor", col);
        propBlock.SetColor("_Color", col);
        r.SetPropertyBlock(propBlock);
    }

    void Update()
    {
        StepTransients(Time.deltaTime);
    }

    public void ResetAll()
    {
        for (int i = 0; i < projectileVisuals.Count; i++)
            if (projectileVisuals[i] != null) projectileVisuals[i].SetActive(false);
        for (int i = 0; i < simpleTransients.Count; i++)
            if (simpleTransients[i].Go != null) Destroy(simpleTransients[i].Go);
        simpleTransients.Clear();
        for (int i = 0; i < ringTransients.Count; i++)
            if (ringTransients[i].Go != null) Destroy(ringTransients[i].Go);
        ringTransients.Clear();

        static void ClearPool(List<SmokeFireRig> pool)
        {
            for (int i = 0; i < pool.Count; i++)
            {
                var r = pool[i];
                r.Active = false;
                r.Age = 0f;
                if (r.FlamePs != null) r.FlamePs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                if (r.SmokePs != null) r.SmokePs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                if (r.EmberPs != null) r.EmberPs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                if (r.PointLight != null) { r.PointLight.enabled = false; r.PointLight.intensity = 0f; }
                if (r.Root != null) r.Root.SetActive(false);
            }
        }
        ClearPool(hitRigs);
        ClearPool(wreckRigs);
    }

    public void AdvanceTestParticles(float dt)
    {
        for (int i = 0; i < hitRigs.Count; i++) SimulateRigParticles(hitRigs[i], dt);
        for (int i = 0; i < wreckRigs.Count; i++) SimulateRigParticles(wreckRigs[i], dt);
        StepTransients(dt);
    }

    static void SimulateRigParticles(SmokeFireRig rig, float dt)
    {
        if (!rig.Active) return;
        if (rig.FlamePs != null) rig.FlamePs.Simulate(dt, false, false);
        if (rig.SmokePs != null) rig.SmokePs.Simulate(dt, false, false);
        if (rig.EmberPs != null) rig.EmberPs.Simulate(dt, false, false);
    }

    public void StepTransients(float dt)
    {
        for (int i = simpleTransients.Count - 1; i >= 0; i--)
        {
            var fx = simpleTransients[i];
            fx.Age += dt;
            if (fx.Age >= fx.Duration)
            {
                if (fx.Go != null) Destroy(fx.Go);
                simpleTransients.RemoveAt(i);
                continue;
            }
            float t = fx.Age / fx.Duration;
            fx.Go.transform.position += fx.Velocity * dt;
            fx.Go.transform.localScale = Vector3.one * Mathf.Lerp(fx.StartScale, fx.EndScale, t);
            Color c = fx.BaseColor;
            c.a *= (1f - t);
            ApplyBlockColor(fx.Rend, c);
            simpleTransients[i] = fx;
        }

        for (int i = ringTransients.Count - 1; i >= 0; i--)
        {
            var rf = ringTransients[i];
            rf.Age += dt;
            if (rf.Age >= rf.Duration)
            {
                if (rf.Go != null) Destroy(rf.Go);
                ringTransients.RemoveAt(i);
                continue;
            }
            float t = rf.Age / rf.Duration;
            rf.Go.transform.localScale = Vector3.one * Mathf.Lerp(rf.StartScale, rf.EndScale, t);
            Color c = rf.BaseColor;
            c.a *= (1f - t);
            ApplyBlockColor(rf.Line, c);
            ringTransients[i] = rf;
        }

        StepRigPool(hitRigs, dt);
        StepRigPool(wreckRigs, dt);
    }

    void StepRigPool(List<SmokeFireRig> pool, float dt)
    {
        for (int i = 0; i < pool.Count; i++)
        {
            var rig = pool[i];
            if (!rig.Active) continue;
            rig.Age += dt;

            if (!rig.IsWreck)
            {
                if (rig.Age >= HitBurnSeconds)
                {
                    rig.FlamePs.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                    rig.SmokePs.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                    rig.EmberPs.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                }
                if (rig.PointLight != null)
                {
                    if (rig.Age >= HitLightSeconds)
                    {
                        rig.PointLight.enabled = false;
                        rig.PointLight.intensity = 0f;
                    }
                    else
                    {
                        float f = 1f - (rig.Age / HitLightSeconds);
                        rig.PointLight.intensity = rig.PeakLightIntensity * (f * f);
                    }
                }
                if (rig.Age >= HitBurnSeconds && !rig.FlamePs.IsAlive(false) && !rig.SmokePs.IsAlive(false))
                {
                    rig.Active = false;
                    rig.Root.SetActive(false);
                }
            }
            else
            {
                float fade = 1f;
                if (rig.Age >= WreckTotalBurnSeconds)
                {
                    fade = 0f;
                    rig.FlamePs.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                    rig.SmokePs.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                    rig.EmberPs.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                    if (rig.PointLight != null)
                    {
                        rig.PointLight.enabled = false;
                        rig.PointLight.intensity = 0f;
                    }
                }
                else
                {
                    if (rig.Age > WreckFadeStartSeconds)
                    {
                        fade = Mathf.Clamp01(1f - (rig.Age - WreckFadeStartSeconds) / (WreckTotalBurnSeconds - WreckFadeStartSeconds));
                    }
                    SetEmitterRate(rig.FlamePs, rig.BaseFlameRate * fade);
                    SetEmitterRate(rig.SmokePs, rig.BaseSmokeRate * fade);
                    SetEmitterRate(rig.EmberPs, rig.BaseEmberRate * fade);

                    if (rig.PointLight != null)
                    {
                        float flicker = 0.78f
                            + 0.12f * Mathf.Sin(rig.Age * 9.3f + i * 2.1f)
                            + 0.06f * Mathf.Cos(rig.Age * 19.7f + i * 1.3f)
                            + 0.04f * Mathf.Sin(rig.Age * 31.1f + i * 0.7f);
                        rig.PointLight.transform.localPosition = new Vector3(
                            Mathf.Sin(rig.Age * 7.1f + i) * 0.08f,
                            1.15f + Mathf.Cos(rig.Age * 11.3f + i) * 0.06f,
                            Mathf.Sin(rig.Age * 8.7f + i * 1.7f) * 0.08f);
                        rig.PointLight.enabled = fade > 0.01f;
                        rig.PointLight.intensity = rig.PeakLightIntensity * fade * flicker;
                    }
                }

                if (rig.Age >= WreckTotalBurnSeconds && !rig.FlamePs.IsAlive(false) && !rig.SmokePs.IsAlive(false))
                {
                    rig.Active = false;
                    rig.Root.SetActive(false);
                }
            }
        }
    }
}
