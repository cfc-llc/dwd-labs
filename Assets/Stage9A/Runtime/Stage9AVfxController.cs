using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Dwd.SimCore;

public class Stage9AVfxController : MonoBehaviour
{
    const int MaxTransients = 420;
    const int PoolLightCount = 12;
    const int ShadowLightSlots = 2;

    struct TransientFx
    {
        public GameObject Go;
        public MeshRenderer Rend;
        public float Age;
        public float Duration;
        public Vector3 Velocity;
        public float Gravity;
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

    struct PooledLight
    {
        public Light Light;
        public float Age;
        public float Duration;
        public float PeakIntensity;
        public bool CastsShadow;
    }

    readonly List<GameObject> projectileVisuals = new List<GameObject>(128);
    readonly List<TransientFx> transients = new List<TransientFx>(MaxTransients);
    readonly List<RingFx> ringTransients = new List<RingFx>(32);
    readonly List<PooledLight> pooledLights = new List<PooledLight>(PoolLightCount);

    public Material unlitTemplateMaterial;

    Mesh sphereMesh;
    Mesh cubeMesh;
    Material unlitTemplateMat;
    Material blueTracerMat;
    Material redTracerMat;
    MaterialPropertyBlock propBlock;
    uint fxRng = 0x9A2026u;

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
        {
            unlitTemplateMat = new Material(unlitTemplateMaterial);
        }
        else
        {
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
            unlitTemplateMat = new Material(unlit);
        }
        blueTracerMat = new Material(unlitTemplateMat) { color = new Color(0.45f, 1.15f, 1.45f, 1f) };
        if (blueTracerMat.HasProperty("_BaseColor")) blueTracerMat.SetColor("_BaseColor", new Color(0.45f, 1.15f, 1.45f, 1f));
        redTracerMat = new Material(unlitTemplateMat) { color = new Color(1.45f, 0.55f, 0.18f, 1f) };
        if (redTracerMat.HasProperty("_BaseColor")) redTracerMat.SetColor("_BaseColor", new Color(1.45f, 0.55f, 0.18f, 1f));

        InitLightPool();
    }

    void InitLightPool()
    {
        for (int i = 0; i < PoolLightCount; i++)
        {
            var go = new GameObject($"FxPointLight_{i:D2}");
            go.transform.SetParent(transform, false);
            var l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = new Color(1.0f, 0.56f, 0.16f);
            l.renderMode = LightRenderMode.ForcePixel;
            bool isShadow = i < ShadowLightSlots;
            l.shadows = isShadow ? LightShadows.Soft : LightShadows.None;
            l.shadowStrength = 0.85f;
            l.enabled = false;
            pooledLights.Add(new PooledLight
            {
                Light = l,
                Age = 0f,
                Duration = 0f,
                PeakIntensity = 0f,
                CastsShadow = isShadow
            });
        }
    }

    float NextRand(float min, float max)
    {
        fxRng ^= fxRng << 13;
        fxRng ^= fxRng >> 17;
        fxRng ^= fxRng << 5;
        float u = (fxRng & 0x00FFFFFFu) / 16777216f;
        return min + (max - min) * u;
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
            float x = Mathf.Lerp(Stage9ARtsBootstrap.ToFloat(prev[i].Pos.X), Stage9ARtsBootstrap.ToFloat(curr[i].Pos.X), alpha);
            float z = Mathf.Lerp(Stage9ARtsBootstrap.ToFloat(prev[i].Pos.Z), Stage9ARtsBootstrap.ToFloat(curr[i].Pos.Z), alpha);
            float gy = sampleTerrainY(x, z);
            go.transform.position = new Vector3(x, gy + 1.55f, z);

            Vector3 vel = new Vector3(Stage9ARtsBootstrap.ToFloat(curr[i].Vel.X), 0f, Stage9ARtsBootstrap.ToFloat(curr[i].Vel.Z));
            if (vel.sqrMagnitude > 0.01f)
                go.transform.rotation = Quaternion.LookRotation(vel.normalized, Vector3.up);
            go.transform.localScale = new Vector3(0.32f, 0.32f, 2.8f);
            go.GetComponent<MeshRenderer>().sharedMaterial = curr[i].Team == Team.Blue ? blueTracerMat : redTracerMat;
        }
    }

    public void SpawnMuzzleFlash(Vector3 pos)
    {
        SpawnFx(pos, sphereMesh, new Color(2.4f, 1.95f, 0.72f, 0.95f), 0.85f, 2.1f, 0.15f, Vector3.zero, 0f);
        SpawnPointLight(pos + Vector3.up * 0.4f, 24f, 14f, 0.11f, false);
    }

    public void SpawnExplosion(Vector3 pos, float scale)
    {
        if (scale < 1.6f)
        {
            // Tank shell hit: HDR flash core + 3 expanding fireballs + 3 dark smoke plumes + point light
            SpawnFx(pos, sphereMesh, new Color(2.8f, 1.65f, 0.36f, 0.96f), 1.2f, 3.8f, 0.36f, Vector3.up * 1.6f, 0f);
            for (int i = 0; i < 3; i++)
            {
                Vector3 jitter = new Vector3(NextRand(-1.1f, 1.1f), NextRand(0.1f, 0.9f), NextRand(-1.1f, 1.1f));
                Vector3 vel = new Vector3(jitter.x * 2.2f, NextRand(2.0f, 3.8f), jitter.z * 2.2f);
                SpawnFx(pos + jitter * 0.5f, sphereMesh, new Color(2.1f, 0.72f, 0.16f, 0.88f), 0.9f, 3.2f, 0.55f, vel, 0f);

                Vector3 smokeVel = new Vector3(NextRand(-0.8f, 1.4f), NextRand(4.5f, 7.0f), NextRand(-0.8f, 1.0f));
                SpawnFx(pos + jitter * 0.6f, sphereMesh, new Color(0.11f, 0.10f, 0.10f, 0.78f), 1.5f, 5.2f, NextRand(1.7f, 2.2f), smokeVel, 0f);
            }
            SpawnPointLight(pos + Vector3.up * 1.4f, 55f, 26f, 0.48f, false);
        }
        else
        {
            // Tank destruction: massive HDR blast core + 5 fireballs + 6 tall dense smoke plumes + 6 arcing sparks + shadow light
            SpawnFx(pos + Vector3.up * 0.6f, sphereMesh, new Color(3.6f, 2.35f, 0.65f, 0.98f), 2.2f, 7.2f, 0.65f, Vector3.up * 2.6f, 0f);
            for (int i = 0; i < 5; i++)
            {
                Vector3 off = new Vector3(NextRand(-2.0f, 2.0f), NextRand(0.2f, 1.8f), NextRand(-2.0f, 2.0f));
                Vector3 vel = new Vector3(off.x * 1.6f, NextRand(2.4f, 5.4f), off.z * 1.6f);
                SpawnFx(pos + off * 0.6f, sphereMesh, new Color(2.5f, 0.68f, 0.12f, 0.90f), 1.8f, 6.5f, NextRand(0.85f, 1.15f), vel, 0f);
            }
            for (int i = 0; i < 6; i++)
            {
                Vector3 off = new Vector3(NextRand(-1.8f, 1.8f), NextRand(0.5f, 2.4f), NextRand(-1.8f, 1.8f));
                Vector3 smokeVel = new Vector3(NextRand(0.2f, 2.0f), NextRand(6.0f, 10.5f), NextRand(-0.6f, 1.2f));
                SpawnFx(pos + off, sphereMesh, new Color(0.08f, 0.08f, 0.08f, 0.86f), 2.4f, 9.8f, NextRand(2.5f, 3.6f), smokeVel, 0f);
            }
            for (int i = 0; i < 6; i++)
            {
                Vector3 sparkVel = new Vector3(NextRand(-9f, 9f), NextRand(7f, 15f), NextRand(-9f, 9f));
                SpawnFx(pos + Vector3.up * 1.0f, cubeMesh, new Color(3.2f, 1.6f, 0.3f, 1f), 0.35f, 0.12f, 0.85f, sparkVel, -14f);
            }
            SpawnPointLight(pos + Vector3.up * 2.2f, 160f, 44f, 1.10f, true);
        }
    }

    public void SpawnTrackDust(Vector3 pos)
    {
        SpawnFx(pos, sphereMesh, new Color(0.76f, 0.56f, 0.42f, 0.48f), 0.48f, 1.45f, 0.65f, Vector3.up * 1.2f, 0f);
    }

    public void SpawnWreckSmoke(Vector3 pos)
    {
        Vector3 windVel = new Vector3(NextRand(0.8f, 1.9f), NextRand(4.6f, 6.2f), NextRand(-0.4f, 0.8f));
        SpawnFx(pos, sphereMesh, new Color(0.09f, 0.09f, 0.09f, 0.78f), 1.8f, 6.8f, 2.9f, windVel, 0f);
        SpawnFx(pos + new Vector3(NextRand(-0.6f, 0.6f), 0.25f, NextRand(-0.6f, 0.6f)),
            sphereMesh, new Color(2.2f, 0.78f, 0.14f, 0.82f), 1.1f, 2.5f, 0.55f, Vector3.up * 2.1f, 0f);
        SpawnPointLight(pos + Vector3.up * 1.1f, 26f, 20f, 0.55f, false);
    }

    public void SpawnMoveMarker(Vector3 pos)
    {
        SpawnRingFx(pos, new Color(0.25f, 1f, 0.42f, 1f), 2.8f, 0.6f, 0.75f);
    }

    public void SpawnAttackMarker(Vector3 pos)
    {
        SpawnRingFx(pos, new Color(1f, 0.22f, 0.18f, 1f), 3.6f, 1.8f, 0.70f);
    }

    void SpawnPointLight(Vector3 pos, float intensity, float range, float dur, bool preferShadow)
    {
        int startIdx = preferShadow ? 0 : ShadowLightSlots;
        int endIdx = preferShadow ? ShadowLightSlots : PoolLightCount;
        int chosen = -1;
        float bestProgress = -1f;

        for (int i = startIdx; i < endIdx; i++)
        {
            var pl = pooledLights[i];
            if (!pl.Light.enabled)
            {
                chosen = i;
                break;
            }
            float prog = pl.Duration > 0f ? pl.Age / pl.Duration : 1f;
            if (prog > bestProgress)
            {
                bestProgress = prog;
                chosen = i;
            }
        }

        if (chosen < 0 && !preferShadow) chosen = 0;
        if (chosen < 0) return;

        var slot = pooledLights[chosen];
        slot.Light.transform.position = pos;
        slot.Light.range = range;
        slot.Light.intensity = intensity;
        slot.Light.enabled = true;
        slot.Age = 0f;
        slot.Duration = dur;
        slot.PeakIntensity = intensity;
        pooledLights[chosen] = slot;
    }

    void SpawnFx(Vector3 pos, Mesh mesh, Color col, float startScale, float endScale, float dur, Vector3 vel, float gravity)
    {
        if (transients.Count >= MaxTransients)
        {
            if (transients[0].Go != null) Destroy(transients[0].Go);
            transients.RemoveAt(0);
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

        transients.Add(new TransientFx
        {
            Go = go,
            Rend = mr,
            Age = 0f,
            Duration = dur,
            Velocity = vel,
            Gravity = gravity,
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

    public void StepTransients(float dt)
    {
        for (int i = transients.Count - 1; i >= 0; i--)
        {
            var fx = transients[i];
            fx.Age += dt;
            if (fx.Age >= fx.Duration)
            {
                if (fx.Go != null) Destroy(fx.Go);
                transients.RemoveAt(i);
                continue;
            }
            float t = fx.Age / fx.Duration;
            if (fx.Gravity != 0f)
                fx.Velocity.y += fx.Gravity * dt;
            fx.Go.transform.position += fx.Velocity * dt;
            float sc = Mathf.Lerp(fx.StartScale, fx.EndScale, t);
            fx.Go.transform.localScale = Vector3.one * sc;
            Color c = fx.BaseColor;
            c.a *= (1f - t);
            ApplyBlockColor(fx.Rend, c);
            transients[i] = fx;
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
            float sc = Mathf.Lerp(rf.StartScale, rf.EndScale, t);
            rf.Go.transform.localScale = Vector3.one * sc;
            Color c = rf.BaseColor;
            c.a *= (1f - t);
            ApplyBlockColor(rf.Line, c);
            ringTransients[i] = rf;
        }

        for (int i = 0; i < pooledLights.Count; i++)
        {
            var pl = pooledLights[i];
            if (!pl.Light.enabled) continue;
            pl.Age += dt;
            if (pl.Age >= pl.Duration)
            {
                pl.Light.enabled = false;
                pl.Light.intensity = 0f;
            }
            else
            {
                float rem = 1f - (pl.Age / pl.Duration);
                pl.Light.intensity = pl.PeakIntensity * (rem * rem);
            }
            pooledLights[i] = pl;
        }
    }
}
