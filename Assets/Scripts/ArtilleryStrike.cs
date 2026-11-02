using System.Collections.Generic;
using UnityEngine;

// Stage 6E: one pending artillery strike — red warning ring, then staggered HE shells.
// Pure FX: no collider, no nav obstacle, does not interact with shells or smoke.
public class ArtilleryStrike : MonoBehaviour
{
    public Vector3 Center { get; private set; }
    public float RemainingWarn { get; private set; } = ArtillerySystem.WarningSeconds;
    public int ShellsLeft { get; private set; } = ArtillerySystem.ShellCount;
    public int ImpactsDone { get; private set; }

    float nextShellIn;
    Material ringMat;
    Material discMat;
    bool finished;

    public void Setup(Vector3 center)
    {
        Center = new Vector3(center.x, 0f, center.z);
        RemainingWarn = ArtillerySystem.WarningSeconds;
        ShellsLeft = ArtillerySystem.ShellCount;
        nextShellIn = 0f;
        ImpactsDone = 0;
        transform.position = new Vector3(center.x, 0.12f, center.z);
        BuildVisual();
    }

    void Update()
    {
        if (Application.isPlaying) Step(Time.deltaTime);
    }

    // Returns false once the salvo is finished. Scripted verification can drive it without Play Mode.
    public bool Step(float dt)
    {
        if (finished) return false;
        if (RemainingWarn > 0f)
        {
            RemainingWarn = Mathf.Max(0f, RemainingWarn - dt);
            PulseRing();
            return true;
        }

        nextShellIn -= dt;
        if (nextShellIn <= 0f && ShellsLeft > 0)
        {
            DetonateShell();
            ShellsLeft--;
            ImpactsDone++;
            nextShellIn = ArtillerySystem.ShellStagger;
        }
        if (ShellsLeft <= 0)
        {
            Finish();
            return false;
        }
        return true;
    }

    void DetonateShell()
    {
        Vector3 offset = new Vector3(Random.Range(-1f, 1f), 0f, Random.Range(-1f, 1f));
        if (offset.sqrMagnitude > 1e-6f)
            offset = offset.normalized * Random.Range(0f, ArtillerySystem.BlastRadius * 0.4f);
        Vector3 hitPos = Center + offset;
        ArtillerySystem.ImpactCount++;
        ArtillerySystem.ApplyBlastDamage(hitPos);
        ArtillerySystem.SpawnDust(hitPos);
        ArtillerySystem.ShakeCamera(0.55f);
        Debug.Log($"[ARTILLERY] HE impact #{ArtillerySystem.ImpactCount} at {hitPos} dealt={ArtillerySystem.LastBlastDamageTotal:F1}");
    }

    void PulseRing()
    {
        if (!ringMat) return;
        float rem = RemainingWarn;
        float pulse = 0.55f + 0.45f * Mathf.Abs(Mathf.Sin((ArtillerySystem.WarningSeconds - rem) * Mathf.PI * 2f * 1.5f));
        Color c = ringMat.color;
        c.a = pulse;
        ringMat.color = c;
        if (discMat)
        {
            Color d = discMat.color;
            d.a = 0.22f * pulse;
            discMat.color = d;
        }
    }

    public void Cancel()
    {
        if (finished) return;
        finished = true;
        ArtillerySystem.Strikes.Remove(this);
        CombatFx.Kill(gameObject);
    }

    void Finish()
    {
        if (finished) return;
        finished = true;
        ArtillerySystem.Strikes.Remove(this);
        CombatFx.Kill(gameObject);
    }

    void BuildVisual()
    {
        float r = ArtillerySystem.BlastRadius;

        // Soft filled disc so the danger zone reads clearly from above.
        var discGo = new GameObject("ArtilleryDisc");
        discGo.transform.SetParent(transform, false);
        discGo.transform.localPosition = new Vector3(0f, 0.02f, 0f);
        discGo.transform.localScale = new Vector3(r * 2f, 0.04f, r * 2f);
        var discFilter = discGo.AddComponent<MeshFilter>();
        var discRenderer = discGo.AddComponent<MeshRenderer>();
        discFilter.sharedMesh = CreateDiscMesh();
        discMat = TransparentMaterial(new Color(1f, 0.12f, 0.05f, 0.22f));
        discRenderer.material = discMat;

        // Ground ring states the exact blast radius.
        var ringGo = new GameObject("ArtilleryWarningRing");
        ringGo.transform.SetParent(transform, false);
        ringGo.transform.localPosition = Vector3.zero;
        ringGo.transform.localScale = new Vector3(r, 0.1f, r);
        var ringFilter = ringGo.AddComponent<MeshFilter>();
        var ringRenderer = ringGo.AddComponent<MeshRenderer>();
        ringFilter.sharedMesh = CreateRingMesh();
        ringMat = TransparentMaterial(new Color(1f, 0.15f, 0.08f, 0.85f));
        ringRenderer.material = ringMat;
    }

    static Material TransparentMaterial(Color c)
    {
        var shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (!shader) shader = Shader.Find("Sprites/Default");
        var m = new Material(shader);
        m.SetFloat("_Surface", 1f);
        m.SetFloat("_Blend", 0f);
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.SetOverrideTag("RenderType", "Transparent");
        m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        m.SetInt("_ZWrite", 0);
        m.renderQueue = 3000;
        m.color = c;
        return m;
    }

    static Mesh CreateDiscMesh()
    {
        const int segments = 48;
        var verts = new List<Vector3> { Vector3.zero };
        var tris = new List<int>();
        for (int i = 0; i <= segments; i++)
        {
            float a = i / (float)segments * Mathf.PI * 2f;
            verts.Add(new Vector3(Mathf.Cos(a) * 0.5f, 0f, Mathf.Sin(a) * 0.5f));
        }
        for (int i = 1; i <= segments; i++)
        {
            tris.Add(0); tris.Add(i); tris.Add(i + 1);
        }
        var mesh = new Mesh { name = "ArtilleryDiscMesh" };
        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        mesh.RecalculateNormals();
        return mesh;
    }

    static Mesh CreateRingMesh()
    {
        const int segments = 72;
        float inner = 0.92f, outer = 1.06f;
        var verts = new List<Vector3>();
        var tris = new List<int>();
        for (int i = 0; i <= segments; i++)
        {
            float a = i / (float)segments * Mathf.PI * 2f;
            Vector3 dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
            verts.Add(dir * inner);
            verts.Add(dir * outer);
        }
        for (int i = 0; i < segments; i++)
        {
            int p = i * 2;
            tris.Add(p); tris.Add(p + 2); tris.Add(p + 1);
            tris.Add(p + 1); tris.Add(p + 2); tris.Add(p + 3);
        }
        var mesh = new Mesh { name = "ArtilleryRingMesh" };
        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        return mesh;
    }
}
