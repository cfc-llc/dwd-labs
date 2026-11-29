using UnityEngine;
using UnityEngine.Rendering;

public class Stage9AGroundMarks : MonoBehaviour
{
    public const int MaxQuads = 4096;
    const float MarkDurationSec = 22f;
    const float FadeStartSec = 14f;
    const float SurfaceLift = 0.026f;

    public delegate void SurfaceSampler(float x, float z, out float y, out Vector3 normal, out bool isHardRoad);

    struct QuadSlot
    {
        public Vector3 V0, V1, V2, V3;
        public Color BaseColor;
        public float BirthTime;
        public bool Active;
    }

    public Material markMaterial;
    public int EmittedCount { get; private set; }
    public int RoadSkippedCount { get; private set; }

    readonly QuadSlot[] slots = new QuadSlot[MaxQuads];
    readonly Vector3[] verts = new Vector3[MaxQuads * 4];
    readonly Vector3[] norms = new Vector3[MaxQuads * 4];
    readonly Color32[] cols = new Color32[MaxQuads * 4];
    readonly int[] tris = new int[MaxQuads * 6];

    Mesh mesh;
    MeshFilter mf;
    MeshRenderer mr;
    int head;
    int activeQuadCount;
    float elapsedTime;
    bool meshDirty;

    public void Initialize(Material mat)
    {
        if (mesh == null)
        {
            mesh = new Mesh { name = "Stage9A_GroundMarksMesh" };
            mesh.MarkDynamic();
            for (int q = 0; q < MaxQuads; q++)
            {
                int vi = q * 4;
                int ti = q * 6;
                tris[ti + 0] = vi + 0;
                tris[ti + 1] = vi + 1;
                tris[ti + 2] = vi + 2;
                tris[ti + 3] = vi + 0;
                tris[ti + 4] = vi + 2;
                tris[ti + 5] = vi + 3;
            }
            mf = gameObject.AddComponent<MeshFilter>();
            mr = gameObject.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mf.sharedMesh = mesh;
        }

        if (mat != null)
        {
            markMaterial = mat;
        }
        else if (markMaterial == null)
        {
            Shader sh = Shader.Find("Universal Render Pipeline/Particles/Unlit") ?? Shader.Find("Sprites/Default");
            markMaterial = new Material(sh) { name = "Mat_Stage9A_GroundMarksRuntime" };
            if (markMaterial.HasProperty("_Surface")) markMaterial.SetFloat("_Surface", 1f);
            if (markMaterial.HasProperty("_Cull")) markMaterial.SetFloat("_Cull", 0f);
            if (markMaterial.HasProperty("_ZWrite")) markMaterial.SetInt("_ZWrite", 0);
            markMaterial.renderQueue = 3000;
        }
        mr.sharedMaterial = markMaterial;
        Clear();
    }

    public void Clear()
    {
        for (int i = 0; i < MaxQuads; i++) slots[i].Active = false;
        head = 0;
        activeQuadCount = 0;
        elapsedTime = 0f;
        EmittedCount = 0;
        RoadSkippedCount = 0;
        meshDirty = true;
        RebuildMesh();
    }

    public void Step(float dt)
    {
        if (dt > 0f)
        {
            elapsedTime += dt;
            if (activeQuadCount > 0)
                meshDirty = true;
        }
        if (meshDirty)
            RebuildMesh();
    }

    public void EmitTank4TrackSet(Vector3 tankPos, Vector3 fwdFlat, Vector3 rightFlat, int stepSeq, SurfaceSampler sampler)
    {
        // Object 279 exact 4-track lateral offsets (m)
        float[] trackOffsetsX = { -1.43f, -0.69f, 0.69f, 1.43f };
        Vector3 rearBase = tankPos - fwdFlat * 1.15f;
        bool alt = (stepSeq & 1) != 0;
        Color col = alt ? new Color(0.16f, 0.080f, 0.036f, 0.72f) : new Color(0.20f, 0.105f, 0.048f, 0.66f);

        for (int t = 0; t < trackOffsetsX.Length; t++)
        {
            Vector3 c = rearBase + rightFlat * trackOffsetsX[t];
            EmitQuadIfSand(c, fwdFlat, rightFlat, 0.225f, 0.29f, col, sampler);
        }
    }

    public void EmitBikeTireMark(Vector3 rearWheelPos, Vector3 fwdFlat, Vector3 rightFlat, int stepSeq, SurfaceSampler sampler)
    {
        Color col = (stepSeq & 1) != 0
            ? new Color(0.15f, 0.075f, 0.034f, 0.70f)
            : new Color(0.19f, 0.095f, 0.044f, 0.64f);
        EmitQuadIfSand(rearWheelPos, fwdFlat, rightFlat, 0.082f, 0.24f, col, sampler);
    }

    public void EmitBootPrint(Vector3 footPos, Vector3 fwdFlat, Vector3 rightFlat, bool isRightFoot, SurfaceSampler sampler)
    {
        float toeRad = (isRightFoot ? 7f : -7f) * Mathf.Deg2Rad;
        float ct = Mathf.Cos(toeRad), st = Mathf.Sin(toeRad);
        Vector3 fRot = (fwdFlat * ct + rightFlat * st).normalized;
        Vector3 rRot = (rightFlat * ct - fwdFlat * st).normalized;
        Color col = new Color(0.13f, 0.065f, 0.030f, 0.74f);
        EmitQuadIfSand(footPos, fRot, rRot, 0.085f, 0.165f, col, sampler);
    }

    void EmitQuadIfSand(Vector3 center, Vector3 fwd, Vector3 right, float halfW, float halfL, Color col, SurfaceSampler sampler)
    {
        sampler(center.x, center.z, out float cy, out Vector3 cn, out bool isRoad);
        if (isRoad)
        {
            RoadSkippedCount++;
            return;
        }

        Vector3 rVec = right * halfW;
        Vector3 fVec = fwd * halfL;
        Vector3 p0 = center - rVec - fVec;
        Vector3 p1 = center + rVec - fVec;
        Vector3 p2 = center + rVec + fVec;
        Vector3 p3 = center - rVec + fVec;

        sampler(p0.x, p0.z, out float y0, out _, out bool r0);
        sampler(p1.x, p1.z, out float y1, out _, out bool r1);
        sampler(p2.x, p2.z, out float y2, out _, out bool r2);
        sampler(p3.x, p3.z, out float y3, out _, out bool r3);
        if (r0 || r1 || r2 || r3)
        {
            RoadSkippedCount++;
            return;
        }

        p0.y = Mathf.Max(y0, cy - 0.05f) + SurfaceLift;
        p1.y = Mathf.Max(y1, cy - 0.05f) + SurfaceLift;
        p2.y = Mathf.Max(y2, cy - 0.05f) + SurfaceLift;
        p3.y = Mathf.Max(y3, cy - 0.05f) + SurfaceLift;

        ref QuadSlot slot = ref slots[head];
        if (!slot.Active) activeQuadCount++;
        slot.V0 = p0;
        slot.V1 = p1;
        slot.V2 = p2;
        slot.V3 = p3;
        slot.BaseColor = col;
        slot.BirthTime = elapsedTime;
        slot.Active = true;

        head = (head + 1) % MaxQuads;
        EmittedCount++;
        meshDirty = true;
    }

    void RebuildMesh()
    {
        meshDirty = false;
        if (mesh == null) return;

        int written = 0;
        for (int i = 0; i < MaxQuads; i++)
        {
            if (!slots[i].Active) continue;
            float age = elapsedTime - slots[i].BirthTime;
            if (age >= MarkDurationSec)
            {
                slots[i].Active = false;
                activeQuadCount--;
                continue;
            }
            float fade = age <= FadeStartSec ? 1f : 1f - Mathf.Clamp01((age - FadeStartSec) / (MarkDurationSec - FadeStartSec));
            Color c = slots[i].BaseColor;
            c.a *= fade;
            Color32 c32 = c;

            int vi = written * 4;
            verts[vi + 0] = slots[i].V0;
            verts[vi + 1] = slots[i].V1;
            verts[vi + 2] = slots[i].V2;
            verts[vi + 3] = slots[i].V3;
            norms[vi + 0] = Vector3.up;
            norms[vi + 1] = Vector3.up;
            norms[vi + 2] = Vector3.up;
            norms[vi + 3] = Vector3.up;
            cols[vi + 0] = c32;
            cols[vi + 1] = c32;
            cols[vi + 2] = c32;
            cols[vi + 3] = c32;
            written++;
        }

        mesh.Clear(false);
        if (written == 0)
        {
            mr.enabled = false;
            return;
        }
        mr.enabled = true;
        mesh.SetVertices(verts, 0, written * 4);
        mesh.SetNormals(norms, 0, written * 4);
        mesh.SetColors(cols, 0, written * 4);
        mesh.SetTriangles(tris, 0, written * 6, 0, true);
    }

    public readonly struct ShadowRectSpec
    {
        public readonly float Cx, Cz, InnerHw, InnerHl, OuterHw, OuterHl, Alpha;
        public ShadowRectSpec(float cx, float cz, float ihw, float ihl, float ohw, float ohl, float a)
        {
            Cx = cx; Cz = cz; InnerHw = ihw; InnerHl = ihl; OuterHw = ohw; OuterHl = ohl; Alpha = a;
        }
    }

    public static Mesh CreateContactShadowMesh(string meshName, params ShadowRectSpec[] specs)
    {
        var v = new System.Collections.Generic.List<Vector3>(specs.Length * 8);
        var n = new System.Collections.Generic.List<Vector3>(specs.Length * 8);
        var c = new System.Collections.Generic.List<Color32>(specs.Length * 8);
        var idx = new System.Collections.Generic.List<int>(specs.Length * 30);
        for (int s = 0; s < specs.Length; s++)
        {
            var r = specs[s];
            int b = v.Count;
            Color32 cIn = new Color(0.04f, 0.025f, 0.015f, r.Alpha);
            Color32 cOut = new Color(0.04f, 0.025f, 0.015f, 0f);
            v.Add(new Vector3(r.Cx - r.InnerHw, 0f, r.Cz - r.InnerHl)); c.Add(cIn);
            v.Add(new Vector3(r.Cx + r.InnerHw, 0f, r.Cz - r.InnerHl)); c.Add(cIn);
            v.Add(new Vector3(r.Cx + r.InnerHw, 0f, r.Cz + r.InnerHl)); c.Add(cIn);
            v.Add(new Vector3(r.Cx - r.InnerHw, 0f, r.Cz + r.InnerHl)); c.Add(cIn);
            v.Add(new Vector3(r.Cx - r.OuterHw, 0f, r.Cz - r.OuterHl)); c.Add(cOut);
            v.Add(new Vector3(r.Cx + r.OuterHw, 0f, r.Cz - r.OuterHl)); c.Add(cOut);
            v.Add(new Vector3(r.Cx + r.OuterHw, 0f, r.Cz + r.OuterHl)); c.Add(cOut);
            v.Add(new Vector3(r.Cx - r.OuterHw, 0f, r.Cz + r.OuterHl)); c.Add(cOut);
            for (int k = 0; k < 8; k++) n.Add(Vector3.up);
            // Center quad + 4 skirt quads
            idx.AddRange(new[] {
                b+0, b+1, b+2, b+0, b+2, b+3,
                b+4, b+5, b+1, b+4, b+1, b+0,
                b+5, b+6, b+2, b+5, b+2, b+1,
                b+6, b+7, b+3, b+6, b+3, b+2,
                b+7, b+4, b+0, b+7, b+0, b+3
            });
        }
        var m = new Mesh { name = meshName };
        m.SetVertices(v);
        m.SetNormals(n);
        m.SetColors(c);
        m.SetTriangles(idx, 0, true);
        return m;
    }
}
