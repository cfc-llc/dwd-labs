using System.Collections.Generic;
using UnityEngine;

// Stage 4B: shared combat presentation for player and enemy tanks
// (same pieces as Godot combat_fx.gd: hit flash, health bar, wreck = burnt + turret knocked askew + smoke + embers).
public static class CombatFx
{
    static Texture2D white;

    // Destroy that also works in Edit Mode (batch verification runs without Play Mode).
    public static void Kill(Object o, float delay = 0f)
    {
        if (!o) return;
        if (Application.isPlaying) Object.Destroy(o, delay);
        else Object.DestroyImmediate(o);
    }

    static Shader FindShader(params string[] names)
    {
        foreach (var n in names) { var s = Shader.Find(n); if (s) return s; }
        return null;
    }

    public static Material Unlit(Color c)
    {
        var m = new Material(FindShader("Universal Render Pipeline/Unlit", "Sprites/Default"));
        m.color = c;
        return m;
    }

    public static void Flash(Vector3 pos, bool big)
    {
        var fx = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        fx.name = big ? "ExplosionFlash" : "HitFlash";
        Kill(fx.GetComponent<Collider>());
        fx.AddComponent<RangeImpact>();
        fx.transform.position = pos;
        fx.transform.localScale = Vector3.one * (big ? 5f : 2f);
        fx.GetComponent<MeshRenderer>().sharedMaterial = Unlit(new Color(1f, 0.7f, 0.25f));
        var light = fx.AddComponent<Light>();
        light.type = LightType.Point;
        light.color = new Color(1f, 0.6f, 0.25f);
        light.intensity = big ? 30f : 10f;
        light.range = big ? 28f : 12f;
        if (Application.isPlaying) Object.Destroy(fx, big ? 0.35f : 0.15f);
    }

    // ---------- wreck ----------
    public class WreckState
    {
        public List<(Material mat, string prop, Color color)> colors = new List<(Material, string, Color)>();
        public GameObject fx;
        public Quaternion turretRot;
        public Vector3 turretPos;
        public bool turretSaved;
    }

    static readonly string[] ColorProps = { "baseColorFactor", "_BaseColor", "_Color" };

    // Burn every renderer under root (keeps a little of the texture), knock the turret askew, add smoke and embers.
    public static WreckState MakeWreck(Transform body, Transform modelRoot, Transform turret, float height)
    {
        var st = new WreckState();
        foreach (var r in modelRoot.GetComponentsInChildren<Renderer>())
        {
            if (r is LineRenderer || r is ParticleSystemRenderer) continue;
            foreach (var m in r.materials)
            {
                foreach (var p in ColorProps)
                {
                    if (!m.HasProperty(p)) continue;
                    Color c = m.GetColor(p);
                    st.colors.Add((m, p, c));
                    m.SetColor(p, new Color(c.r * 0.09f, c.g * 0.08f, c.b * 0.07f, c.a));
                    break;
                }
            }
        }
        if (turret)
        {
            st.turretSaved = true;
            st.turretRot = turret.localRotation;
            st.turretPos = turret.localPosition;
            turret.Rotate(Vector3.up, Random.Range(-40f, 40f), Space.World);
            turret.Rotate(body.forward, Random.Range(7f, 12f), Space.World);
            turret.position += Vector3.up * 0.25f;
        }
        Flash(body.position + Vector3.up * height * 0.7f, true);

        var fx = new GameObject("WreckFX");
        fx.transform.SetParent(body, false);
        fx.transform.position = body.position + Vector3.up * height * 0.8f;
        fx.transform.rotation = Quaternion.identity;
        var ps = fx.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.duration = 4f;
        main.loop = true;
        main.startLifetime = 4f;
        main.startSpeed = new ParticleSystem.MinMaxCurve(1.5f, 3f);
        main.startSize = new ParticleSystem.MinMaxCurve(1.5f, 3.5f);
        main.startColor = new Color(0.12f, 0.11f, 0.1f, 0.85f);
        main.gravityModifier = -0.05f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 80;
        var em = ps.emission;
        em.rateOverTime = 8f;
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 12f;
        shape.radius = 0.8f;
        shape.rotation = new Vector3(-90f, 0f, 0f);
        var vel = ps.velocityOverLifetime;
        vel.enabled = true;
        vel.space = ParticleSystemSimulationSpace.World;
        vel.x = new ParticleSystem.MinMaxCurve(0.6f);
        vel.y = new ParticleSystem.MinMaxCurve(0.6f);
        vel.z = new ParticleSystem.MinMaxCurve(0.3f);
        var size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.6f, 1f, 2.2f));
        var col = ps.colorOverLifetime;
        col.enabled = true;
        var grad = new Gradient();
        grad.SetKeys(
            new[] { new GradientColorKey(new Color(0.12f, 0.11f, 0.1f), 0f), new GradientColorKey(new Color(0.38f, 0.37f, 0.36f), 1f) },
            new[] { new GradientAlphaKey(0.85f, 0f), new GradientAlphaKey(0f, 1f) });
        col.color = grad;
        var pr = fx.GetComponent<ParticleSystemRenderer>();
        var smokeMat = new Material(FindShader("Universal Render Pipeline/Particles/Unlit", "Sprites/Default"));
        smokeMat.SetFloat("_Surface", 1f);
        smokeMat.SetFloat("_Blend", 0f);
        smokeMat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        smokeMat.SetOverrideTag("RenderType", "Transparent");
        smokeMat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        smokeMat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        smokeMat.SetInt("_ZWrite", 0);
        smokeMat.renderQueue = 3000;
        smokeMat.mainTexture = SoftDot();
        pr.sharedMaterial = smokeMat;
        ps.Simulate(2f, true, true);   // start with a column of smoke already up
        ps.Play();

        var ember = new GameObject("Embers");
        ember.transform.SetParent(fx.transform, false);
        ember.transform.localPosition = Vector3.down * height * 0.4f;
        var l = ember.AddComponent<Light>();
        l.type = LightType.Point;
        l.color = new Color(1f, 0.45f, 0.15f);
        l.intensity = 8f;
        l.range = 10f;
        st.fx = fx;
        return st;
    }

    public static void ClearWreck(WreckState st, Transform turret)
    {
        if (st == null) return;
        foreach (var (mat, prop, color) in st.colors) if (mat) mat.SetColor(prop, color);
        if (turret && st.turretSaved) { turret.localRotation = st.turretRot; turret.localPosition = st.turretPos; }
        if (st.fx) Kill(st.fx);
    }

    static Texture2D softDot;
    static Texture2D SoftDot()
    {
        if (softDot) return softDot;
        const int n = 64;
        softDot = new Texture2D(n, n, TextureFormat.RGBA32, false);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float d = Vector2.Distance(new Vector2(x, y), new Vector2(n / 2f, n / 2f)) / (n / 2f);
                float a = Mathf.Clamp01(1f - d);
                softDot.SetPixel(x, y, new Color(1f, 1f, 1f, a * a));
            }
        softDot.Apply();
        return softDot;
    }

    // ---------- screen-space health bar + caption (drawn from OnGUI) ----------
    public static void DrawBar(Vector3 worldPos, float ratio, Color color, string caption, Color captionColor, bool showBar)
    {
        var cam = Camera.main;
        if (!cam) return;
        Vector3 sp = cam.WorldToScreenPoint(worldPos);
        if (sp.z <= 0f) return;
        if (!white) { white = new Texture2D(1, 1); white.SetPixel(0, 0, Color.white); white.Apply(); }
        float x = sp.x, y = Screen.height - sp.y;
        const float w = 64f, h = 7f;
        Color prev = GUI.color;
        if (showBar)
        {
            GUI.color = new Color(0f, 0f, 0f, 0.75f);
            GUI.DrawTexture(new Rect(x - w / 2 - 1, y - 1, w + 2, h + 2), white);
            GUI.color = color;
            GUI.DrawTexture(new Rect(x - w / 2, y, w * Mathf.Clamp01(ratio), h), white);
        }
        if (!string.IsNullOrEmpty(caption))
        {
            GUI.color = captionColor;
            var style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.LowerCenter, fontSize = 13, fontStyle = FontStyle.Bold };
            GUI.Label(new Rect(x - 120, y - 22, 240, 20), caption, style);
        }
        GUI.color = prev;
    }
}
