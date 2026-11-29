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
            if (nm == "Terrain_DesertChassis" || nm == "Road_Network" ||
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
            HasColors = hasCols,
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

                        if (ds.HasColors && scorch > 0.01f)
                        {
                            bool underwater = wpNew.y < WaterLevelY + 0.05f;
                            Color baseC = ds.OrigCols[vi];
                            Color tint = underwater
                                ? new Color(baseC.r * 0.45f, baseC.g * 0.42f, baseC.b * 0.38f, baseC.a)
                                : new Color(baseC.r * 0.24f, baseC.g * 0.20f, baseC.b * 0.17f, baseC.a);
                            ds.WorkCols[vi] = Color.Lerp(baseC, tint, Mathf.Clamp(scorch * (ds.IsRoad ? 0.85f : 0.78f), 0f, 0.88f));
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
    }

    public void ResetAll()
    {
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
