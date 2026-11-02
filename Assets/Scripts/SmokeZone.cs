using System.Collections.Generic;
using UnityEngine;

// Stage 6D: one smoke screen. Owns its own countdown, so overlapping zones dissipate independently.
// Deliberately collider-free: it cannot block movement, navigation or a shell that is already flying.
public class SmokeZone : MonoBehaviour
{
    public const float FadeSeconds = 2f;

    public float Radius { get; private set; } = SmokeSystem.Radius;
    public float Duration { get; private set; } = SmokeSystem.Duration;
    public float Remaining { get; private set; } = SmokeSystem.Duration;
    public Vector3 Center => transform.position;

    readonly List<Renderer> parts = new List<Renderer>();
    readonly List<Color> baseColors = new List<Color>();
    bool finished;

    public void Setup(Vector3 center, float radius, float duration)
    {
        Radius = radius;
        Duration = duration;
        Remaining = duration;
        transform.position = center;
        BuildVisual();
    }

    void Update()
    {
        if (Application.isPlaying) Step(Time.deltaTime);
    }

    // Returns false once the screen has dispersed. Scripted verification can drive it without Play Mode.
    public bool Step(float dt)
    {
        if (finished) return false;
        Remaining = Mathf.Max(0f, Remaining - dt);
        if (Remaining <= 0f) { Disperse(); return false; }
        float alpha = Remaining < FadeSeconds ? Remaining / FadeSeconds : 1f;
        for (int i = 0; i < parts.Count; i++)
        {
            if (!parts[i]) continue;
            Color c = baseColors[i];
            c.a *= alpha;
            parts[i].material.color = c;
        }
        return true;
    }

    public void Disperse()
    {
        if (finished) return;
        finished = true;
        SmokeSystem.Zones.Remove(this);
        Debug.Log($"[SMOKE] zone dispersed at {Center}");
        CombatFx.Kill(gameObject);
    }

    void BuildVisual()
    {
        // Puff geometry is authored for an 8 m screen, then scaled, so the cloud matches the mechanical radius.
        float s = Radius / 8f;
        AddPuff(Vector3.zero, 7.0f * s, new Color(0.78f, 0.79f, 0.82f, 0.55f), new Vector3(1f, 0.7f, 1f));
        AddPuff(new Vector3(4.6f * s, 1.8f * s, 1.2f * s), 5.2f * s, new Color(0.72f, 0.74f, 0.78f, 0.5f), Vector3.one);
        AddPuff(new Vector3(-4.2f * s, 2.2f * s, -2.4f * s), 4.8f * s, new Color(0.7f, 0.72f, 0.76f, 0.5f), Vector3.one);
        AddPuff(new Vector3(1.4f * s, 3.4f * s, -4.4f * s), 4.2f * s, new Color(0.82f, 0.83f, 0.86f, 0.42f), Vector3.one);
        AddPuff(new Vector3(-2.2f * s, 3.8f * s, 3.4f * s), 3.8f * s, new Color(0.84f, 0.85f, 0.88f, 0.4f), Vector3.one);
        AddPuff(new Vector3(2.8f * s, 4.6f * s, 2.4f * s), 3.4f * s, new Color(0.86f, 0.87f, 0.9f, 0.36f), Vector3.one);

        // Ground ring states the exact coverage the rules use, so the radius is checkable by eye.
        var ring = new GameObject("SmokeRing");
        ring.transform.SetParent(transform, false);
        ring.transform.localPosition = new Vector3(0f, -0.5f, 0f);
        ring.transform.localScale = new Vector3(Radius, 0.08f, Radius);
        var mesh = ring.AddComponent<MeshFilter>();
        var renderer = ring.AddComponent<MeshRenderer>();
        mesh.sharedMesh = CreateRingMesh();
        Register(renderer, new Color(0.55f, 0.62f, 0.72f, 0.7f));
    }

    void AddPuff(Vector3 local, float diameter, Color color, Vector3 squash)
    {
        var puff = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        puff.name = "SmokePuff";
        var col = puff.GetComponent<Collider>();
        col.enabled = false; // Destroy is deferred to the end of the frame; disabling keeps it out of physics now
        CombatFx.Kill(col);
        puff.transform.SetParent(transform, false);
        puff.transform.localPosition = local;
        puff.transform.localScale = Vector3.one * diameter;
        puff.transform.localScale = Vector3.Scale(puff.transform.localScale, squash);
        Register(puff.GetComponent<Renderer>(), color);
    }

    void Register(Renderer rd, Color color)
    {
        var material = TransparentMaterial(color);
        rd.material = material;   // each screen fades its own instances, never a shared asset
        parts.Add(rd);
        baseColors.Add(color);
    }

    // URP needs the blend state spelled out; the keyword alone leaves the cloud opaque and it hides the ground.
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

    static Mesh CreateRingMesh()
    {
        // Unit-radius ring in the XZ plane; the transform scale sets the real coverage radius.
        const int segments = 64;
        float inner = 0.92f, outer = 1f;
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
            // Wound counter-clockwise seen from above; the reverse order culled the ring out of sight.
            tris.Add(p); tris.Add(p + 2); tris.Add(p + 1);
            tris.Add(p + 1); tris.Add(p + 2); tris.Add(p + 3);
        }
        var mesh = new Mesh { name = "SmokeRingMesh" };
        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        return mesh;
    }
}
