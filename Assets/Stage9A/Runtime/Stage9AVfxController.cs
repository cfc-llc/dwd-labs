using System;
using System.Collections.Generic;
using UnityEngine;
using Dwd.SimCore;

public class Stage9AVfxController : MonoBehaviour
{
    struct TransientFx
    {
        public GameObject Go;
        public Renderer Rend;
        public float Age;
        public float Duration;
        public Vector3 Velocity;
        public float StartScale;
        public float EndScale;
        public Color BaseColor;
    }

    readonly List<GameObject> projectileVisuals = new List<GameObject>(128);
    readonly List<TransientFx> transients = new List<TransientFx>(256);

    public Material unlitTemplateMaterial;

    Mesh sphereMesh;
    Mesh cubeMesh;
    Material blueTracerMat;
    Material redTracerMat;
    Material unlitTemplateMat;

    void Awake()
    {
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
        blueTracerMat = new Material(unlitTemplateMat) { color = new Color(0.35f, 0.92f, 1.0f, 1f) };
        redTracerMat = new Material(unlitTemplateMat) { color = new Color(1.0f, 0.45f, 0.15f, 1f) };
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
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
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
            go.transform.localScale = new Vector3(0.28f, 0.28f, 2.2f);
            go.GetComponent<MeshRenderer>().sharedMaterial = curr[i].Team == Team.Blue ? blueTracerMat : redTracerMat;
        }
    }

    public void SpawnMuzzleFlash(Vector3 pos)
    {
        SpawnFx(pos, sphereMesh, new Color(1.0f, 0.88f, 0.38f, 0.95f), 0.45f, 0.95f, 0.14f, Vector3.zero);
    }

    public void SpawnExplosion(Vector3 pos, float scale)
    {
        SpawnFx(pos, sphereMesh, new Color(1.0f, 0.48f, 0.14f, 0.85f), 0.35f * scale, 1.15f * scale, 0.28f, Vector3.up * 2.2f);
    }

    public void SpawnTrackDust(Vector3 pos)
    {
        SpawnFx(pos, sphereMesh, new Color(0.76f, 0.56f, 0.42f, 0.42f), 0.38f, 1.15f, 0.55f, Vector3.up * 1.1f);
    }

    public void SpawnWreckSmoke(Vector3 pos)
    {
        SpawnFx(pos, sphereMesh, new Color(0.16f, 0.15f, 0.15f, 0.58f), 0.55f, 1.75f, 1.35f, new Vector3(0.4f, 3.0f, 0.2f));
    }

    public void SpawnMoveMarker(Vector3 pos)
    {
        SpawnRingFx(pos, new Color(0.25f, 1f, 0.42f, 1f), 2.8f, 0.6f, 0.75f);
    }

    public void SpawnAttackMarker(Vector3 pos)
    {
        SpawnRingFx(pos, new Color(1f, 0.22f, 0.18f, 1f), 3.6f, 1.8f, 0.70f);
    }

    void SpawnFx(Vector3 pos, Mesh mesh, Color col, float startScale, float endScale, float dur, Vector3 vel)
    {
        var go = new GameObject("Fx");
        go.transform.SetParent(transform, false);
        go.transform.position = pos;
        go.transform.localScale = Vector3.one * startScale;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        var mat = new Material(unlitTemplateMat) { color = col };
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        transients.Add(new TransientFx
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
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        var mat = new Material(unlitTemplateMat) { color = col };
        lr.material = mat;
        for (int i = 0; i < 28; i++)
        {
            float a = i * Mathf.PI * 2f / 28f;
            lr.SetPosition(i, new Vector3(Mathf.Cos(a), 0.1f, Mathf.Sin(a)));
        }
        go.transform.localScale = Vector3.one * startRadius;

        transients.Add(new TransientFx
        {
            Go = go,
            Rend = lr,
            Age = 0f,
            Duration = dur,
            Velocity = Vector3.zero,
            StartScale = startRadius,
            EndScale = endRadius,
            BaseColor = col
        });
    }

    void Update()
    {
        float dt = Time.deltaTime;
        StepTransients(dt);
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
            fx.Go.transform.position += fx.Velocity * dt;
            float sc = Mathf.Lerp(fx.StartScale, fx.EndScale, t);
            fx.Go.transform.localScale = Vector3.one * sc;
            if (fx.Rend != null && fx.Rend.material != null)
            {
                Color c = fx.BaseColor;
                c.a *= (1f - t);
                fx.Rend.material.color = c;
                if (fx.Rend.material.HasProperty("_BaseColor"))
                    fx.Rend.material.SetColor("_BaseColor", c);
            }
            transients[i] = fx;
        }
    }
}
