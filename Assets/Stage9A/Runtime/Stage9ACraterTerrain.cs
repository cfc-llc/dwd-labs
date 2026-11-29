using System;
using System.Collections.Generic;
using Dwd.SimCore;
using UnityEngine;

/// <summary>
/// Event-driven permanent deformable low-poly crater terrain + road deformation for Unity,
/// prop/tree/bush/boulder anti-floating re-grounding, SR-71 landmark protection,
/// lake shoreline clamping, and lake water wake disturbance ring buffer.
/// </summary>
public sealed class Stage9ACraterTerrain
{
    sealed class DeformableSurface
    {
        public MeshFilter Mf;
        public Mesh OriginalMesh;
        public Mesh DynamicMesh;
        public Matrix4x4 LocalToWorld;
        public Matrix4x4 WorldToLocal;
        public bool IsRoad;

        public Vector3[] OrigVerts;
        public Vector3[] WorkVerts;
        public Vector3[] OrigNorms;
        public Vector3[] WorkNorms;
        public Color32[] OrigCols;
        public Color32[] WorkCols;
        public bool HasColors;
        public int[] AllTris;
        public Dictionary<long, List<int>> SpatialCells = new Dictionary<long, List<int>>(4096);
        public Dictionary<int, List<int>> VertToTris = new Dictionary<int, List<int>>(4096);
    }

    sealed class GroundPropEntry
    {
        public Transform Tr;
        public Vector3 OrigPos;
        public Quaternion OrigRot;
        public bool OrigActive;
        public bool IsTree;
        public bool IsBush;
        public bool IsBoulder;
        public bool DestroyedOrToppled;
    }

    const float CellSize = 4.0f;
    const float WaterLevelY = -1.648f;
    static readonly Vector2 LakeCenterUnity = new Vector2(-11.007f, -6.697f);
    const float LakeRadius = 36.2f;

    readonly List<DeformableSurface> surfaces = new List<DeformableSurface>(4);
    readonly List<GroundPropEntry> props = new List<GroundPropEntry>(256);
    Vector3 sr71PosUnity = new Vector3(2.0f, 0.36f, -50.0f);
    bool hasSr71;

    struct WaterDisturb
    {
        public float X, Z, Strength, Age;
    }
    readonly WaterDisturb[] waterDisturbs = new WaterDisturb[16];
    readonly Vector4[] waterShaderBuf = new Vector4[16];
    int waterDisturbHead;

    public void Initialize()
    {
        surfaces.Clear();
        props.Clear();
        hasSr71 = false;

        var allMfs = UnityEngine.Object.FindObjectsByType<MeshFilter>(FindObjectsSortMode.None);
        for (int i = 0; i < allMfs.Length; i++)
        {
            var mf = allMfs[i];
            if (mf == null || mf.sharedMesh == null) continue;
            string nm = mf.gameObject.name;
            if (nm == "Lake_WaterPlane")
            {
                SubdivideLakeWaterMesh(mf);
            }
            else if (nm == "Terrain_DesertChassis" || nm == "Road_Network" ||
                nm.IndexOf("Terrain_Desert", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                RegisterSurface(mf, nm.IndexOf("Road", StringComparison.OrdinalIgnoreCase) >= 0);
            }
        }

        var allTrs = UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsSortMode.None);
        for (int i = 0; i < allTrs.Length; i++)
        {
            var tr = allTrs[i];
            if (tr == null) continue;
            string nm = tr.name;
            if (nm == "Hero_SR71")
            {
                sr71PosUnity = tr.position;
                hasSr71 = true;
            }
            else if (nm.StartsWith("Tree_", StringComparison.OrdinalIgnoreCase) ||
                     nm.StartsWith("Bush_", StringComparison.OrdinalIgnoreCase) ||
                     nm.StartsWith("Boulder_", StringComparison.OrdinalIgnoreCase))
            {
                // Register only top-level prop instances (avoid double-moving mesh children)
                if (tr.parent != null && (tr.parent.name.StartsWith("Tree_", StringComparison.OrdinalIgnoreCase) ||
                                          tr.parent.name.StartsWith("Bush_", StringComparison.OrdinalIgnoreCase) ||
                                          tr.parent.name.StartsWith("Boulder_", StringComparison.OrdinalIgnoreCase)))
                    continue;
                props.Add(new GroundPropEntry
                {
                    Tr = tr,
                    OrigPos = tr.position,
                    OrigRot = tr.rotation,
                    OrigActive = tr.gameObject.activeSelf,
                    IsTree = nm.StartsWith("Tree_", StringComparison.OrdinalIgnoreCase),
                    IsBush = nm.StartsWith("Bush_", StringComparison.OrdinalIgnoreCase),
                    IsBoulder = nm.StartsWith("Boulder_", StringComparison.OrdinalIgnoreCase)
                });
            }
        }
    }

    static void SubdivideLakeWaterMesh(MeshFilter mf)
    {
        Mesh src = mf.sharedMesh;
        if (src == null || !src.isReadable) return;
        var verts = src.vertices;
        var tris = src.triangles;
        if (verts == null || tris == null || tris.Length < 3) return;
        int triCount = tris.Length / 3;
        if (triCount > 4000) return;

        var norms = src.normals;
        var cols = src.colors;
        var uv0 = new List<Vector4>(); src.GetUVs(0, uv0);
        var uv1 = new List<Vector4>(); src.GetUVs(1, uv1);
        bool hasN = norms != null && norms.Length == verts.Length;
        bool hasC = cols != null && cols.Length == verts.Length;
        bool hasU0 = uv0.Count == verts.Length;
        bool hasU1 = uv1.Count == verts.Length;

        int outV = triCount * 12;
        var nv = new Vector3[outV];
        var nn = new Vector3[outV];
        var nc = hasC ? new Color[outV] : null;
        var nu0 = hasU0 ? new List<Vector4>(outV) : null;
        var nu1 = hasU1 ? new List<Vector4>(outV) : null;
        var nt = new int[outV];
        int w = 0;

        void EmitTri(Vector3 a, Vector3 b, Vector3 c, Vector3 na, Vector3 nb, Vector3 nc0, Color ca, Color cb, Color cc, Vector4 u0a, Vector4 u0b, Vector4 u0c, Vector4 u1a, Vector4 u1b, Vector4 u1c)
        {
            nv[w] = a; nv[w + 1] = b; nv[w + 2] = c;
            nn[w] = na; nn[w + 1] = nb; nn[w + 2] = nc0;
            if (nc != null) { nc[w] = ca; nc[w + 1] = cb; nc[w + 2] = cc; }
            if (nu0 != null) { nu0.Add(u0a); nu0.Add(u0b); nu0.Add(u0c); }
            if (nu1 != null) { nu1.Add(u1a); nu1.Add(u1b); nu1.Add(u1c); }
            nt[w] = w; nt[w + 1] = w + 1; nt[w + 2] = w + 2;
            w += 3;
        }

        for (int t = 0; t < triCount; t++)
        {
            int i0 = tris[t * 3], i1 = tris[t * 3 + 1], i2 = tris[t * 3 + 2];
            Vector3 v0 = verts[i0], v1 = verts[i1], v2 = verts[i2];
            Vector3 m01 = (v0 + v1) * 0.5f, m12 = (v1 + v2) * 0.5f, m20 = (v2 + v0) * 0.5f;
            Vector3 n0 = hasN ? norms[i0] : Vector3.up, n1 = hasN ? norms[i1] : Vector3.up, n2 = hasN ? norms[i2] : Vector3.up;
            Vector3 nm01 = (n0 + n1).normalized, nm12 = (n1 + n2).normalized, nm20 = (n2 + n0).normalized;
            Color c0 = hasC ? cols[i0] : Color.white, c1 = hasC ? cols[i1] : Color.white, c2 = hasC ? cols[i2] : Color.white;
            Color cm01 = Color.Lerp(c0, c1, 0.5f), cm12 = Color.Lerp(c1, c2, 0.5f), cm20 = Color.Lerp(c2, c0, 0.5f);
            Vector4 a0 = hasU0 ? uv0[i0] : Vector4.zero, a1 = hasU0 ? uv0[i1] : Vector4.zero, a2 = hasU0 ? uv0[i2] : Vector4.zero;
            Vector4 am01 = (a0 + a1) * 0.5f, am12 = (a1 + a2) * 0.5f, am20 = (a2 + a0) * 0.5f;
            Vector4 b0 = hasU1 ? uv1[i0] : Vector4.zero, b1 = hasU1 ? uv1[i1] : Vector4.zero, b2 = hasU1 ? uv1[i2] : Vector4.zero;
            Vector4 bm01 = (b0 + b1) * 0.5f, bm12 = (b1 + b2) * 0.5f, bm20 = (b2 + b0) * 0.5f;

            EmitTri(v0, m01, m20, n0, nm01, nm20, c0, cm01, cm20, a0, am01, am20, b0, bm01, bm20);
            EmitTri(m01, v1, m12, nm01, n1, nm12, cm01, c1, cm12, am01, a1, am12, bm01, b1, bm12);
            EmitTri(m20, m12, v2, nm20, nm12, n2, cm20, cm12, c2, am20, am12, a2, bm20, bm12, b2);
            EmitTri(m01, m12, m20, nm01, nm12, nm20, cm01, cm12, cm20, am01, am12, am20, bm01, bm12, bm20);
        }

        var mesh = new Mesh { name = src.name + "_LowPolySubdiv" };
        mesh.vertices = nv;
        mesh.normals = nn;
        if (nc != null) mesh.colors = nc;
        if (nu0 != null) mesh.SetUVs(0, nu0);
        if (nu1 != null) mesh.SetUVs(1, nu1);
        mesh.triangles = nt;
        mesh.RecalculateBounds();
        mf.sharedMesh = mesh;
    }

    static long PackCell(int cx, int cz) => ((long)cx << 32) ^ (uint)cz;

    void RegisterSurface(MeshFilter mf, bool isRoad)
    {
        Mesh orig = mf.sharedMesh;
        if (orig == null || !orig.isReadable) return;

        var dyn = UnityEngine.Object.Instantiate(orig);
        dyn.name = orig.name + "_Deformable";
        dyn.MarkDynamic();

        var verts = orig.vertices;
        var norms = orig.normals;
        var cols = orig.colors32;
        bool hasCols = cols != null && cols.Length == verts.Length;
        if (!hasCols)
        {
            cols = new Color32[verts.Length];
            for (int k = 0; k < cols.Length; k++) cols[k] = new Color32(255, 255, 255, 255);
        }

        var tris = orig.triangles;
        var ds = new DeformableSurface
        {
            Mf = mf,
            OriginalMesh = orig,
            DynamicMesh = dyn,
            LocalToWorld = mf.transform.localToWorldMatrix,
            WorldToLocal = mf.transform.worldToLocalMatrix,
            IsRoad = isRoad,
            OrigVerts = (Vector3[])verts.Clone(),
            WorkVerts = (Vector3[])verts.Clone(),
            OrigNorms = (norms != null && norms.Length == verts.Length) ? (Vector3[])norms.Clone() : new Vector3[verts.Length],
            WorkNorms = (norms != null && norms.Length == verts.Length) ? (Vector3[])norms.Clone() : new Vector3[verts.Length],
            OrigCols = (Color32[])cols.Clone(),
            WorkCols = (Color32[])cols.Clone(),
            HasColors = true,
            AllTris = tris
        };

        for (int i = 0; i < verts.Length; i++)
        {
            Vector3 wp = ds.LocalToWorld.MultiplyPoint3x4(verts[i]);
            int cx = Mathf.FloorToInt(wp.x / CellSize);
            int cz = Mathf.FloorToInt(wp.z / CellSize);
            long key = PackCell(cx, cz);
            if (!ds.SpatialCells.TryGetValue(key, out var list))
            {
                list = new List<int>(16);
                ds.SpatialCells[key] = list;
            }
            list.Add(i);
        }

        for (int t = 0; t + 2 < tris.Length; t += 3)
        {
            int tIdx = t / 3;
            for (int c = 0; c < 3; c++)
            {
                int vi = tris[t + c];
                if (!ds.VertToTris.TryGetValue(vi, out var tl))
                {
                    tl = new List<int>(4);
                    ds.VertToTris[vi] = tl;
                }
                tl.Add(tIdx);
            }
        }

        surfaces.Add(ds);
    }

    public float EvaluateWorldCraterDelta(SimCrater[] craters, int count, float wx, float wz, float baseY, Vector3 baseNormal, bool isRoad, out float scorch)
    {
        scorch = 0f;
        if (craters == null || count <= 0) return 0f;

        // Unity world XZ == Sim XZ directly
        float rawDelta = SimWorld.EvaluateCraterHeightOffset(craters, count, wx, wz, out scorch);
        if (Mathf.Abs(rawDelta) < 1e-4f && scorch < 1e-3f) return 0f;

        float ny = Mathf.Clamp(baseNormal.y, 0f, 1f);
        float slopeDeg = Mathf.Acos(ny) * Mathf.Rad2Deg;
        float slopeFactor = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(28f, 50f, slopeDeg));
        float matFactor = isRoad ? 0.35f : 1.0f;

        float landmarkFactor = 1f;
        if (hasSr71)
        {
            float dSr = Vector2.Distance(new Vector2(wx, wz), new Vector2(sr71PosUnity.x, sr71PosUnity.z));
            landmarkFactor = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(9.5f, 15.0f, dSr));
        }

        float delta = rawDelta * slopeFactor * matFactor * landmarkFactor;

        float dLake = Vector2.Distance(new Vector2(wx, wz), LakeCenterUnity);
        if (dLake > LakeRadius && (baseY + delta) < (WaterLevelY + 0.08f))
        {
            delta = Mathf.Min(0f, (WaterLevelY + 0.08f) - baseY);
        }

        scorch *= landmarkFactor;
        return delta;
    }

    public void ApplyNewCrater(SimCrater crater, SimCrater[] allCraters, int count, Func<float, float, float> sampleBaseY)
    {
        float cwx = crater.Pos.X.Raw / 65536f;
        float cwz = crater.Pos.Z.Raw / 65536f;
        float cr = crater.Radius.Raw / 65536f;
        float affectR = cr * 1.55f + 2.5f;

        float dLake = Vector2.Distance(new Vector2(cwx, cwz), LakeCenterUnity);
        if (dLake <= LakeRadius + 2.0f)
        {
            float baseY = sampleBaseY(cwx, cwz);
            if (baseY <= WaterLevelY + 0.35f)
                PushWaterDisturbance(cwx, cwz, 1.35f);
        }

        int minCx = Mathf.FloorToInt((cwx - affectR) / CellSize);
        int maxCx = Mathf.FloorToInt((cwx + affectR) / CellSize);
        int minCz = Mathf.FloorToInt((cwz - affectR) / CellSize);
        int maxCz = Mathf.FloorToInt((cwz + affectR) / CellSize);

        for (int si = 0; si < surfaces.Count; si++)
        {
            var ds = surfaces[si];
            bool touched = false;
            var touchedTris = new HashSet<int>();

            for (int cz = minCz; cz <= maxCz; cz++)
            {
                for (int cx = minCx; cx <= maxCx; cx++)
                {
                    if (!ds.SpatialCells.TryGetValue(PackCell(cx, cz), out var list)) continue;
                    for (int k = 0; k < list.Count; k++)
                    {
                        int vi = list[k];
                        Vector3 wp0 = ds.LocalToWorld.MultiplyPoint3x4(ds.OrigVerts[vi]);
                        float dx = wp0.x - cwx;
                        float dz = wp0.z - cwz;
                        if (dx * dx + dz * dz > affectR * affectR) continue;

                        Vector3 wn0 = ds.LocalToWorld.MultiplyVector(ds.OrigNorms[vi]).normalized;
                        float deltaY = EvaluateWorldCraterDelta(allCraters, count, wp0.x, wp0.z, wp0.y, wn0, ds.IsRoad, out float scorch);
                        Vector3 wpNew = new Vector3(wp0.x, wp0.y + deltaY, wp0.z);
                        ds.WorkVerts[vi] = ds.WorldToLocal.MultiplyPoint3x4(wpNew);

                        // Full crater-bowl scorch (no double-lerp) across r <= 1.18 * radius
                        float bowlScorch = 0f;
                        for (int ci = 0; ci < count; ci++)
                        {
                            float cx0 = allCraters[ci].Pos.X.Raw / 65536f;
                            float cz0 = allCraters[ci].Pos.Z.Raw / 65536f;
                            float r0 = Mathf.Max(0.5f, allCraters[ci].Radius.Raw / 65536f);
                            float d0 = Mathf.Sqrt((wp0.x - cx0) * (wp0.x - cx0) + (wp0.z - cz0) * (wp0.z - cz0));
                            float t0 = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.15f, 1.18f, d0 / r0));
                            if (t0 > bowlScorch) bowlScorch = t0;
                        }
                        float sc = Mathf.Clamp01(Mathf.Max(scorch, bowlScorch));
                        if (sc > 0.01f)
                        {
                            bool underwater = wpNew.y < WaterLevelY + 0.05f;
                            Color baseC = ds.OrigCols[vi];
                            float rgbFade = sc * (underwater ? 0.45f : 0.60f);
                            float rMult = Mathf.Lerp(1f, 0.58f, rgbFade);
                            float gMult = Mathf.Lerp(1f, 0.52f, rgbFade);
                            float bMult = Mathf.Lerp(1f, 0.48f, rgbFade);
                            float aVal = 1f - sc * (underwater ? 0.58f : 0.85f);
                            ds.WorkCols[vi] = new Color(baseC.r * rMult, baseC.g * gMult, baseC.b * bMult, aVal);
                        }

                        touched = true;
                        if (ds.VertToTris.TryGetValue(vi, out var tl))
                        {
                            for (int t = 0; t < tl.Count; t++) touchedTris.Add(tl[t]);
                        }
                    }
                }
            }

            if (touched)
            {
                foreach (int tIdx in touchedTris)
                {
                    int b = tIdx * 3;
                    int i0 = ds.AllTris[b], i1 = ds.AllTris[b + 1], i2 = ds.AllTris[b + 2];
                    Vector3 fn = Vector3.Cross(ds.WorkVerts[i1] - ds.WorkVerts[i0], ds.WorkVerts[i2] - ds.WorkVerts[i0]);
                    if (fn.sqrMagnitude > 1e-8f)
                    {
                        fn.Normalize();
                        if (fn.y < 0f) fn = -fn;
                        ds.WorkNorms[i0] = fn;
                        ds.WorkNorms[i1] = fn;
                        ds.WorkNorms[i2] = fn;
                    }
                }
                ds.DynamicMesh.vertices = ds.WorkVerts;
                ds.DynamicMesh.normals = ds.WorkNorms;
                if (ds.HasColors) ds.DynamicMesh.colors32 = ds.WorkCols;
                ds.Mf.sharedMesh = ds.DynamicMesh;
            }
        }

        UploadCraterShaderGlobals(allCraters, count);

        // Anti-floating re-grounding for trees, bushes, boulders
        float propCheckR = cr * 1.35f + 1.5f;
        for (int i = 0; i < props.Count; i++)
        {
            var p = props[i];
            if (p.Tr == null) continue;
            Vector3 op = p.OrigPos;
            float dx = op.x - cwx;
            float dz = op.z - cwz;
            float dist = Mathf.Sqrt(dx * dx + dz * dz);
            if (dist > propCheckR) continue;

            float baseY = sampleBaseY(op.x, op.z);
            float deltaY = EvaluateWorldCraterDelta(allCraters, count, op.x, op.z, baseY, Vector3.up, false, out _);
            if (p.IsBush && dist < cr * 0.72f)
            {
                p.Tr.gameObject.SetActive(false);
                p.DestroyedOrToppled = true;
            }
            else if (p.IsTree && dist < cr * 0.68f)
            {
                Vector3 away = dist > 0.05f ? new Vector3(dx / dist, 0f, dz / dist) : Vector3.right;
                Vector3 tiltAxis = Vector3.Cross(Vector3.up, away).normalized;
                p.Tr.rotation = Quaternion.AngleAxis(74f, tiltAxis) * p.OrigRot;
                p.Tr.position = new Vector3(op.x, op.y + deltaY + 0.25f, op.z);
                p.DestroyedOrToppled = true;
            }
            else if (!p.DestroyedOrToppled)
            {
                Vector3 away = dist > 0.05f ? new Vector3(dx / dist, 0f, dz / dist) : Vector3.right;
                Vector3 tiltAxis = Vector3.Cross(Vector3.up, away).normalized;
                float tiltDeg = (p.IsTree ? 10f : 14f) * Mathf.Clamp01(1f - dist / propCheckR);
                p.Tr.rotation = Quaternion.AngleAxis(tiltDeg, tiltAxis) * p.OrigRot;
                p.Tr.position = new Vector3(op.x, op.y + deltaY - 0.06f, op.z);
            }
        }
    }

    public void PushWaterDisturbance(float wx, float wz, float strength)
    {
        waterDisturbs[waterDisturbHead] = new WaterDisturb
        {
            X = wx,
            Z = wz,
            Strength = Mathf.Clamp(strength, 0.1f, 1.8f),
            Age = 0f
        };
        waterDisturbHead = (waterDisturbHead + 1) % waterDisturbs.Length;
    }

    public void StepWaterDisturbances(float dt)
    {
        int active = 0;
        for (int i = 0; i < waterDisturbs.Length; i++)
        {
            if (waterDisturbs[i].Strength <= 0.001f) continue;
            waterDisturbs[i].Age += dt;
            if (waterDisturbs[i].Age > 4.8f)
            {
                waterDisturbs[i].Strength = 0f;
                continue;
            }
            waterShaderBuf[active++] = new Vector4(waterDisturbs[i].X, waterDisturbs[i].Z, waterDisturbs[i].Strength, waterDisturbs[i].Age);
        }
        Shader.SetGlobalInt("_Stage8WaterDisturbCount", active);
        Shader.SetGlobalVectorArray("_Stage8WaterDisturb", waterShaderBuf);
        Shader.SetGlobalFloat("_Stage9ACraterCount", (float)activeCraterCount);
        Shader.SetGlobalVectorArray("_Stage9ACraters", craterShaderBuf);
    }

    readonly Vector4[] craterShaderBuf = new Vector4[32];
    int activeCraterCount;

    void UploadCraterShaderGlobals(SimCrater[] allCraters, int count)
    {
        int n = Mathf.Min(count, 32);
        activeCraterCount = n;
        int start = Mathf.Max(0, count - n);
        for (int i = 0; i < n; i++)
        {
            var c = allCraters[start + i];
            float wx = c.Pos.X.Raw / 65536f;
            float wz = c.Pos.Z.Raw / 65536f;
            float rad = Mathf.Max(0.5f, c.Radius.Raw / 65536f);
            craterShaderBuf[i] = new Vector4(wx, wz, rad, 1.0f);
        }
        Shader.SetGlobalFloat("_Stage9ACraterCount", (float)n);
        Shader.SetGlobalVectorArray("_Stage9ACraters", craterShaderBuf);
        if (n > 0)
            Debug.Log($"[Stage9A-Crater] Uploaded {n} craters; last=({craterShaderBuf[n - 1].x:F1},{craterShaderBuf[n - 1].y:F1},r={craterShaderBuf[n - 1].z:F1})");
    }

    public void ResetAll()
    {
        activeCraterCount = 0;
        Shader.SetGlobalFloat("_Stage9ACraterCount", 0f);
        for (int i = 0; i < surfaces.Count; i++)
        {
            var ds = surfaces[i];
            Array.Copy(ds.OrigVerts, ds.WorkVerts, ds.OrigVerts.Length);
            Array.Copy(ds.OrigNorms, ds.WorkNorms, ds.OrigNorms.Length);
            Array.Copy(ds.OrigCols, ds.WorkCols, ds.OrigCols.Length);
            ds.Mf.sharedMesh = ds.OriginalMesh;
        }
        for (int i = 0; i < props.Count; i++)
        {
            var p = props[i];
            if (p.Tr != null)
            {
                p.Tr.position = p.OrigPos;
                p.Tr.rotation = p.OrigRot;
                p.Tr.gameObject.SetActive(p.OrigActive);
            }
            p.DestroyedOrToppled = false;
        }
        for (int i = 0; i < waterDisturbs.Length; i++) waterDisturbs[i].Strength = 0f;
        Shader.SetGlobalInt("_Stage8WaterDisturbCount", 0);
    }
}
