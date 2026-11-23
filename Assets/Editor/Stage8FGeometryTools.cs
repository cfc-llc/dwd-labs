using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class Stage8FGeometryTools
{
    public const string GenDir = "Assets/Stage8F/Generated";
    public const string MeshDir = "Assets/Stage8F/Generated/Meshes";

    public static void EnsureDirs()
    {
        EnsureFolder("Assets/Stage8F", "Generated");
        EnsureFolder("Assets/Stage8F/Generated", "Meshes");
        EnsureFolder("Assets/Stage8F/Generated", "Materials");
        EnsureFolder("Assets/Stage8", "Shaders");
        EnsureFolder("Assets/Stage8", "Rendering");
    }

    static void EnsureFolder(string parent, string child)
    {
        string full = $"{parent}/{child}";
        if (!AssetDatabase.IsValidFolder(full))
            AssetDatabase.CreateFolder(parent, child);
    }

    public static Mesh SaveMeshAsset(Mesh mesh, string assetPath)
    {
        var existing = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
        if (existing != null)
        {
            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var cols = new List<Color>();
            var uv0 = new List<Vector2>();
            var uv1 = new List<Vector4>();
            var uv2 = new List<Vector4>();
            mesh.GetVertices(verts);
            mesh.GetNormals(norms);
            mesh.GetColors(cols);
            mesh.GetUVs(0, uv0);
            mesh.GetUVs(1, uv1);
            mesh.GetUVs(2, uv2);

            int smCount = mesh.subMeshCount;
            var subTris = new List<int[]>(smCount);
            for (int s = 0; s < smCount; s++) subTris.Add(mesh.GetTriangles(s));

            existing.Clear(false);
            existing.name = mesh.name;
            existing.indexFormat = mesh.indexFormat;
            existing.SetVertices(verts);
            if (norms.Count == verts.Count) existing.SetNormals(norms);
            if (cols.Count == verts.Count) existing.SetColors(cols);
            if (uv0.Count == verts.Count) existing.SetUVs(0, uv0);
            if (uv1.Count == verts.Count) existing.SetUVs(1, uv1);
            if (uv2.Count == verts.Count) existing.SetUVs(2, uv2);
            existing.subMeshCount = smCount;
            for (int s = 0; s < smCount; s++) existing.SetTriangles(subTris[s], s);
            existing.RecalculateBounds();
            existing.UploadMeshData(false);
            EditorUtility.SetDirty(existing);
            UnityEngine.Object.DestroyImmediate(mesh);
            return existing;
        }
        mesh.RecalculateBounds();
        mesh.UploadMeshData(false);
        AssetDatabase.CreateAsset(mesh, assetPath);
        return mesh;
    }

    public static Mesh BuildRawGlbMesh(Stage8FGlbData.MeshData rawMesh, string unityName, bool fixOpenSheetWinding = false, bool flatFacet = false)
    {
        var allPos = new List<Vector3>();
        var allNorm = new List<Vector3>();
        var allCol0 = new List<Color>();
        var allUv0 = new List<Vector2>();
        var allUv1 = new List<Vector4>();
        var subTris = new List<int[]>();

        foreach (var prim in rawMesh.primitives)
        {
            int baseVert = allPos.Count;
            int vc = prim.positions.Length;
            int[] idx = (int[])prim.indices.Clone();

            bool flip = false;
            if (fixOpenSheetWinding)
            {
                Vector3 gSum = Vector3.zero;
                for (int t = 0; t + 2 < idx.Length; t += 3)
                    gSum += Vector3.Cross(prim.positions[idx[t + 1]] - prim.positions[idx[t]], prim.positions[idx[t + 2]] - prim.positions[idx[t]]);
                if (gSum.y < -0.05f) flip = true;
            }
            if (flip)
            {
                for (int t = 0; t + 2 < idx.Length; t += 3)
                {
                    int tmp = idx[t + 1];
                    idx[t + 1] = idx[t + 2];
                    idx[t + 2] = tmp;
                }
            }

            if (flatFacet)
            {
                var trisOut = new int[idx.Length];
                for (int t = 0; t + 2 < idx.Length; t += 3)
                {
                    int i0 = idx[t], i1 = idx[t + 1], i2 = idx[t + 2];
                    Vector3 p0 = prim.positions[i0], p1 = prim.positions[i1], p2 = prim.positions[i2];
                    Vector3 fn = Vector3.Cross(p1 - p0, p2 - p0);
                    float len = fn.magnitude;
                    fn = len > 1e-6f ? (fn / len) : Vector3.up;

                    int o = allPos.Count;
                    allPos.Add(p0); allPos.Add(p1); allPos.Add(p2);
                    allNorm.Add(fn); allNorm.Add(fn); allNorm.Add(fn);
                    allCol0.Add(prim.hasColor0 ? prim.color0[i0] : Color.white);
                    allCol0.Add(prim.hasColor0 ? prim.color0[i1] : Color.white);
                    allCol0.Add(prim.hasColor0 ? prim.color0[i2] : Color.white);
                    allUv0.Add(prim.uv0 != null ? prim.uv0[i0] : Vector2.zero);
                    allUv0.Add(prim.uv0 != null ? prim.uv0[i1] : Vector2.zero);
                    allUv0.Add(prim.uv0 != null ? prim.uv0[i2] : Vector2.zero);
                    allUv1.Add(prim.hasColor1 ? (Vector4)prim.color1[i0] : Vector4.zero);
                    allUv1.Add(prim.hasColor1 ? (Vector4)prim.color1[i1] : Vector4.zero);
                    allUv1.Add(prim.hasColor1 ? (Vector4)prim.color1[i2] : Vector4.zero);
                    trisOut[t] = o; trisOut[t + 1] = o + 1; trisOut[t + 2] = o + 2;
                }
                subTris.Add(trisOut);
            }
            else
            {
                for (int i = 0; i < vc; i++)
                {
                    allPos.Add(prim.positions[i]);
                    Vector3 n = (prim.normals != null && i < prim.normals.Length) ? prim.normals[i] : Vector3.up;
                    if (flip) n = -n;
                    allNorm.Add(n);
                    allCol0.Add(prim.hasColor0 ? prim.color0[i] : Color.white);
                    allUv0.Add(prim.uv0 != null && i < prim.uv0.Length ? prim.uv0[i] : Vector2.zero);
                    allUv1.Add(prim.hasColor1 ? (Vector4)prim.color1[i] : Vector4.zero);
                }
                for (int t = 0; t < idx.Length; t++) idx[t] += baseVert;
                subTris.Add(idx);
            }
        }

        var mesh = new Mesh { name = unityName };
        if (allPos.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        mesh.SetVertices(allPos);
        mesh.SetNormals(allNorm);
        mesh.SetColors(allCol0);
        mesh.SetUVs(0, allUv0);
        mesh.SetUVs(1, allUv1);
        mesh.subMeshCount = subTris.Count;
        for (int s = 0; s < subTris.Count; s++) mesh.SetTriangles(subTris[s], s);
        mesh.RecalculateBounds();
        return mesh;
    }

    struct WeldKey : IEquatable<WeldKey>
    {
        public int x, y, z;
        public WeldKey(Vector3 p)
        {
            x = Mathf.RoundToInt(p.x * 500f);
            y = Mathf.RoundToInt(p.y * 500f);
            z = Mathf.RoundToInt(p.z * 500f);
        }
        public bool Equals(WeldKey o) => x == o.x && y == o.y && z == o.z;
        public override int GetHashCode() => (x * 73856093) ^ (y * 19349663) ^ (z * 83492791);
    }

    /// <summary>
    /// Watertight rock bevel / edge-wear / crevice AO + optional mesa top low-poly relief.
    /// Encodes TEXCOORD1 = (edgeWear, creviceAO, heightNorm, seed).
    /// </summary>
    public static Mesh BuildChamferedRockMesh(Stage8FGlbData.MeshData rawMesh, string unityName, bool applyTopRelief, float rockSeed)
    {
        // Merge welded vertices across all primitives so bevel + adjacency crosses material seams cleanly without cracking.
        var wPos = new List<Vector3>();
        var wMap = new Dictionary<WeldKey, int>();
        var triList = new List<(int w0, int w1, int w2, int sub, Color c0, Color c1, Color c2, Vector2 uv0, Vector2 uv1, Vector2 uv2)>();

        float minY = float.MaxValue, maxY = float.MinValue;
        int subIdx = 0;
        foreach (var prim in rawMesh.primitives)
        {
            for (int t = 0; t + 2 < prim.indices.Length; t += 3)
            {
                int i0 = prim.indices[t], i1 = prim.indices[t + 1], i2 = prim.indices[t + 2];
                int[] wi = new int[3];
                Vector3[] vp = { prim.positions[i0], prim.positions[i1], prim.positions[i2] };
                for (int k = 0; k < 3; k++)
                {
                    if (vp[k].y < minY) minY = vp[k].y;
                    if (vp[k].y > maxY) maxY = vp[k].y;
                    var key = new WeldKey(vp[k]);
                    if (!wMap.TryGetValue(key, out int wId))
                    {
                        wId = wPos.Count;
                        wPos.Add(vp[k]);
                        wMap[key] = wId;
                    }
                    wi[k] = wId;
                }
                if (wi[0] == wi[1] || wi[1] == wi[2] || wi[2] == wi[0]) continue;
                triList.Add((
                    wi[0], wi[1], wi[2], subIdx,
                    prim.hasColor0 ? prim.color0[i0] : Color.white,
                    prim.hasColor0 ? prim.color0[i1] : Color.white,
                    prim.hasColor0 ? prim.color0[i2] : Color.white,
                    prim.uv0 != null ? prim.uv0[i0] : Vector2.zero,
                    prim.uv0 != null ? prim.uv0[i1] : Vector2.zero,
                    prim.uv0 != null ? prim.uv0[i2] : Vector2.zero
                ));
            }
            subIdx++;
        }

        if (triList.Count == 0) return BuildRawGlbMesh(rawMesh, unityName, false, true);

        float heightSpan = Mathf.Max(0.25f, maxY - minY);
        var triNormals = new Vector3[triList.Count];
        var vertNormals = new Vector3[wPos.Count];
        var adjEdgeNorms = new Dictionary<ulong, List<Vector3>>();

        for (int ti = 0; ti < triList.Count; ti++)
        {
            var tr = triList[ti];
            Vector3 p0 = wPos[tr.w0], p1 = wPos[tr.w1], p2 = wPos[tr.w2];
            Vector3 fn = Vector3.Cross(p1 - p0, p2 - p0).normalized;
            if (fn.sqrMagnitude < 1e-6f) fn = Vector3.up;
            triNormals[ti] = fn;
            vertNormals[tr.w0] += fn;
            vertNormals[tr.w1] += fn;
            vertNormals[tr.w2] += fn;

            AddEdgeNormal(adjEdgeNorms, tr.w0, tr.w1, fn);
            AddEdgeNormal(adjEdgeNorms, tr.w1, tr.w2, fn);
            AddEdgeNormal(adjEdgeNorms, tr.w2, tr.w0, fn);
        }

        var vertEdgeWear = new float[wPos.Count];
        var vertCreviceAo = new float[wPos.Count];
        for (int wi = 0; wi < wPos.Count; wi++)
            vertNormals[wi] = vertNormals[wi].sqrMagnitude > 1e-6f ? vertNormals[wi].normalized : Vector3.up;

        // Measure local sharpness / convexity for corner truncation + edge wear
        var sumSharp = new float[wPos.Count];
        var sumConcave = new float[wPos.Count];
        var edgeCount = new int[wPos.Count];

        foreach (var kv in adjEdgeNorms)
        {
            if (kv.Value.Count < 2) continue;
            int a = (int)(kv.Key >> 32);
            int b = (int)(kv.Key & 0xffffffff);
            Vector3 n0 = kv.Value[0];
            Vector3 n1 = kv.Value[1];
            float d = Mathf.Clamp(Vector3.Dot(n0, n1), -1f, 1f);
            float sharp = Mathf.Clamp01((0.82f - d) / 0.95f);
            Vector3 midPos = 0.5f * (wPos[a] + wPos[b]);
            Vector3 avgN = (n0 + n1).normalized;
            // Concave vs convex check against neighbor edge direction
            Vector3 edgeVec = (wPos[b] - wPos[a]).normalized;
            float convexIndicator = Vector3.Dot(wPos[b] - wPos[a], avgN);
            sumSharp[a] += sharp; sumSharp[b] += sharp;
            edgeCount[a]++; edgeCount[b]++;

            // Crevice when dihedral sharp & protected from sun (side/underneath or inner corner)
            float inner = sharp * Mathf.Clamp01(0.65f - avgN.y * 0.5f);
            sumConcave[a] += inner; sumConcave[b] += inner;
        }

        // Subtle watertight chamfer displacement along smoothed inward/upward normal + low-poly mesa cap relief
        var displacedPos = new Vector3[wPos.Count];
        for (int wi = 0; wi < wPos.Count; wi++)
        {
            float hn = Mathf.Clamp01((wPos[wi].y - minY) / heightSpan);
            float sharp = edgeCount[wi] > 0 ? Mathf.Clamp01(sumSharp[wi] / edgeCount[wi] * 1.45f) : 0f;
            float concave = edgeCount[wi] > 0 ? Mathf.Clamp01(sumConcave[wi] / edgeCount[wi] * 1.1f) : 0f;
            vertEdgeWear[wi] = Mathf.Clamp01(sharp * 0.85f + (hn > 0.72f ? 0.18f : 0f));
            vertCreviceAo[wi] = Mathf.Clamp01(concave * 0.65f + (1f - hn) * 0.25f);

            Vector3 p = wPos[wi];
            // Very gentle corner truncation (strictly <= 0.18m scaled by object size so silhouettes stay faithful to Blender Part A)
            float bevelMag = Mathf.Min(0.16f, heightSpan * 0.012f) * sharp;
            if (p.y > minY + 0.15f)
                p -= vertNormals[wi] * bevelMag;

            if (applyTopRelief && hn > 0.76f)
            {
                float ridge = Mathf.Sin(p.x * 0.11f + rockSeed * 2.1f) * Mathf.Cos(p.z * 0.09f - rockSeed);
                p.y += ridge * Mathf.Clamp(heightSpan * 0.025f, 0.2f, 0.85f) * Mathf.Clamp01((hn - 0.76f) / 0.24f);
            }
            displacedPos[wi] = p;
        }

        // Subdivide large horizontal mesa top triangles slightly when applyTopRelief is active
        var finalTrisPerSub = new List<int>[subIdx];
        for (int s = 0; s < subIdx; s++) finalTrisPerSub[s] = new List<int>();
        var outPos = new List<Vector3>();
        var outNorm = new List<Vector3>();
        var outCol = new List<Color>();
        var outUv0 = new List<Vector2>();
        var outUv1 = new List<Vector4>();

        foreach (var tr in triList)
        {
            Vector3 p0 = displacedPos[tr.w0], p1 = displacedPos[tr.w1], p2 = displacedPos[tr.w2];
            Vector3 fn = Vector3.Cross(p1 - p0, p2 - p0).normalized;
            if (fn.sqrMagnitude < 1e-6f) fn = Vector3.up;

            float h0 = (p0.y - minY) / heightSpan, h1 = (p1.y - minY) / heightSpan, h2 = (p2.y - minY) / heightSpan;
            float avgH = (h0 + h1 + h2) / 3f;
            float area = Vector3.Cross(p1 - p0, p2 - p0).magnitude * 0.5f;

            if (applyTopRelief && fn.y > 0.72f && avgH > 0.78f && area > 28f)
            {
                Vector3 m01 = 0.5f * (p0 + p1);
                Vector3 m12 = 0.5f * (p1 + p2);
                Vector3 m20 = 0.5f * (p2 + p0);
                m01.y += RockMicroRelief(m01, rockSeed) * 0.45f;
                m12.y += RockMicroRelief(m12, rockSeed) * 0.45f;
                m20.y += RockMicroRelief(m20, rockSeed) * 0.45f;

                Color c01 = Color.Lerp(tr.c0, tr.c1, 0.5f);
                Color c12 = Color.Lerp(tr.c1, tr.c2, 0.5f);
                Color c20 = Color.Lerp(tr.c2, tr.c0, 0.5f);
                Vector2 u01 = Vector2.Lerp(tr.uv0, tr.uv1, 0.5f);
                Vector2 u12 = Vector2.Lerp(tr.uv1, tr.uv2, 0.5f);
                Vector2 u20 = Vector2.Lerp(tr.uv2, tr.uv0, 0.5f);

                float e0 = vertEdgeWear[tr.w0], e1 = vertEdgeWear[tr.w1], e2 = vertEdgeWear[tr.w2];
                float a0 = vertCreviceAo[tr.w0], a1 = vertCreviceAo[tr.w1], a2 = vertCreviceAo[tr.w2];

                EmitFlatTri(p0, m01, m20, tr.c0, c01, c20, tr.uv0, u01, u20,
                    new Vector4(e0, a0, h0, rockSeed), new Vector4(0.5f*(e0+e1), 0.5f*(a0+a1), 0.5f*(h0+h1), rockSeed), new Vector4(0.5f*(e2+e0), 0.5f*(a2+a0), 0.5f*(h2+h0), rockSeed),
                    outPos, outNorm, outCol, outUv0, outUv1, finalTrisPerSub[tr.sub]);
                EmitFlatTri(m01, p1, m12, c01, tr.c1, c12, u01, tr.uv1, u12,
                    new Vector4(0.5f*(e0+e1), 0.5f*(a0+a1), 0.5f*(h0+h1), rockSeed), new Vector4(e1, a1, h1, rockSeed), new Vector4(0.5f*(e1+e2), 0.5f*(a1+a2), 0.5f*(h1+h2), rockSeed),
                    outPos, outNorm, outCol, outUv0, outUv1, finalTrisPerSub[tr.sub]);
                EmitFlatTri(m20, m12, p2, c20, c12, tr.c2, u20, u12, tr.uv2,
                    new Vector4(0.5f*(e2+e0), 0.5f*(a2+a0), 0.5f*(h2+h0), rockSeed), new Vector4(0.5f*(e1+e2), 0.5f*(a1+a2), 0.5f*(h1+h2), rockSeed), new Vector4(e2, a2, h2, rockSeed),
                    outPos, outNorm, outCol, outUv0, outUv1, finalTrisPerSub[tr.sub]);
                EmitFlatTri(m01, m12, m20, c01, c12, c20, u01, u12, u20,
                    new Vector4(0.5f*(e0+e1), 0.5f*(a0+a1), 0.5f*(h0+h1), rockSeed), new Vector4(0.5f*(e1+e2), 0.5f*(a1+a2), 0.5f*(h1+h2), rockSeed), new Vector4(0.5f*(e2+e0), 0.5f*(a2+a0), 0.5f*(h2+h0), rockSeed),
                    outPos, outNorm, outCol, outUv0, outUv1, finalTrisPerSub[tr.sub]);
            }
            else
            {
                EmitFlatTri(p0, p1, p2, tr.c0, tr.c1, tr.c2, tr.uv0, tr.uv1, tr.uv2,
                    new Vector4(vertEdgeWear[tr.w0], vertCreviceAo[tr.w0], h0, rockSeed),
                    new Vector4(vertEdgeWear[tr.w1], vertCreviceAo[tr.w1], h1, rockSeed),
                    new Vector4(vertEdgeWear[tr.w2], vertCreviceAo[tr.w2], h2, rockSeed),
                    outPos, outNorm, outCol, outUv0, outUv1, finalTrisPerSub[tr.sub]);
            }
        }

        var mesh = new Mesh { name = unityName };
        if (outPos.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        mesh.SetVertices(outPos);
        mesh.SetNormals(outNorm);
        mesh.SetColors(outCol);
        mesh.SetUVs(0, outUv0);
        mesh.SetUVs(1, outUv1);
        mesh.subMeshCount = subIdx;
        for (int s = 0; s < subIdx; s++) mesh.SetTriangles(finalTrisPerSub[s], s);
        mesh.RecalculateBounds();
        return mesh;
    }

    static float RockMicroRelief(Vector3 p, float seed)
    {
        return Mathf.Sin(p.x * 0.23f + seed) * Mathf.Cos(p.z * 0.21f - seed * 0.7f);
    }

    static void AddEdgeNormal(Dictionary<ulong, List<Vector3>> map, int a, int b, Vector3 n)
    {
        int lo = Mathf.Min(a, b);
        int hi = Mathf.Max(a, b);
        ulong k = ((ulong)(uint)lo << 32) | (uint)hi;
        if (!map.TryGetValue(k, out var list))
        {
            list = new List<Vector3>(2);
            map[k] = list;
        }
        list.Add(n);
    }

    static void EmitFlatTri(
        Vector3 p0, Vector3 p1, Vector3 p2,
        Color c0, Color c1, Color c2,
        Vector2 u0, Vector2 u1, Vector2 u2,
        Vector4 v0, Vector4 v1, Vector4 v2,
        List<Vector3> pos, List<Vector3> norm, List<Color> col,
        List<Vector2> uv0, List<Vector4> uv1, List<int> tris)
    {
        Vector3 fn = Vector3.Cross(p1 - p0, p2 - p0).normalized;
        if (fn.sqrMagnitude < 1e-6f) fn = Vector3.up;
        int o = pos.Count;
        pos.Add(p0); pos.Add(p1); pos.Add(p2);
        norm.Add(fn); norm.Add(fn); norm.Add(fn);
        col.Add(c0); col.Add(c1); col.Add(c2);
        uv0.Add(u0); uv0.Add(u1); uv0.Add(u2);
        uv1.Add(v0); uv1.Add(v1); uv1.Add(v2);
        tris.Add(o); tris.Add(o + 1); tris.Add(o + 2);
    }

    public static Mesh BuildTreeMeshWithRootFlare(Stage8FGlbData.MeshData rawMesh, string unityName)
    {
        float minY = float.MaxValue, maxY = float.MinValue;
        foreach (var p in rawMesh.primitives)
            foreach (var v in p.positions)
            {
                if (v.y < minY) minY = v.y;
                if (v.y > maxY) maxY = v.y;
            }
        float hSpan = Mathf.Max(0.5f, maxY - minY);

        var outPos = new List<Vector3>();
        var outNorm = new List<Vector3>();
        var outCol = new List<Color>();
        var outUv0 = new List<Vector2>();
        var outUv1 = new List<Vector4>();
        var subTris = new List<int[]>();

        foreach (var prim in rawMesh.primitives)
        {
            bool isBark = prim.materialName.IndexOf("Bark", StringComparison.OrdinalIgnoreCase) >= 0 ||
                          prim.materialName.IndexOf("Wood", StringComparison.OrdinalIgnoreCase) >= 0;
            int baseV = outPos.Count;
            int[] idx = (int[])prim.indices.Clone();

            // Canopy center for procedural radial crown AO + cluster normal stabilization
            Vector3 center = Vector3.zero;
            for (int i = 0; i < prim.positions.Length; i++) center += prim.positions[i];
            if (prim.positions.Length > 0) center /= prim.positions.Length;

            float maxR = 0.01f;
            for (int i = 0; i < prim.positions.Length; i++)
            {
                Vector3 d = prim.positions[i] - center;
                maxR = Mathf.Max(maxR, d.magnitude);
            }

            for (int i = 0; i < prim.positions.Length; i++)
            {
                Vector3 p = prim.positions[i];
                float hn = Mathf.Clamp01((p.y - minY) / hSpan);
                if (isBark && p.y < minY + 1.05f)
                {
                    float tRoot = Mathf.Clamp01(1f - (p.y - minY) / 1.05f);
                    float ang = Mathf.Atan2(p.z, p.x);
                    float lobe = 1.0f + 0.20f * Mathf.Sin(ang * 4.0f + 0.7f);
                    float flare = 1.0f + 0.34f * Mathf.Pow(tRoot, 1.75f) * lobe;
                    p.x *= flare;
                    p.z *= flare;
                }
                Vector3 n = (prim.normals != null && i < prim.normals.Length) ? prim.normals[i] : Vector3.up;
                Vector3 rel = p - center;
                float rNorm = Mathf.Clamp01(rel.magnitude / maxR);
                float crownAo = isBark
                    ? Mathf.Lerp(0.72f, 1.0f, hn)
                    : Mathf.Clamp01(0.62f + 0.25f * rNorm + 0.22f * Mathf.Clamp01(n.y * 0.5f + 0.5f));
                outPos.Add(p);
                outNorm.Add(n);
                outCol.Add(prim.hasColor0 ? prim.color0[i] : Color.white);
                outUv0.Add(prim.uv0 != null && i < prim.uv0.Length ? prim.uv0[i] : Vector2.zero);
                outUv1.Add(new Vector4(hn, rNorm, crownAo, isBark ? 0f : 1f));
            }
            for (int t = 0; t < idx.Length; t++) idx[t] += baseV;
            subTris.Add(idx);
        }

        var mesh = new Mesh { name = unityName };
        if (outPos.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        mesh.SetVertices(outPos);
        mesh.SetNormals(outNorm);
        mesh.SetColors(outCol);
        mesh.SetUVs(0, outUv0);
        mesh.SetUVs(1, outUv1);
        mesh.subMeshCount = subTris.Count;
        for (int s = 0; s < subTris.Count; s++) mesh.SetTriangles(subTris[s], s);
        mesh.RecalculateBounds();
        return mesh;
    }

    public static Mesh BuildMergedStressTankMesh(Stage8FGlbData tankRaw)
    {
        // Order: ArmorOlive, DarkMetal, Headlight, Tracks
        string[] matOrder = { "Mat_Tank_ArmorOlive", "Mat_Tank_DarkMetal", "Mat_Tank_Headlight", "Mat_Tank_Tracks" };
        var pos = new List<Vector3>();
        var norm = new List<Vector3>();
        var col = new List<Color>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector4>();
        var subTris = new List<int>[matOrder.Length];
        for (int i = 0; i < subTris.Length; i++) subTris[i] = new List<int>();

        // Compute world transform for each node in LowPoly_Tank.glb
        var nodeWorld = new Matrix4x4[tankRaw.nodes.Count];
        for (int i = 0; i < tankRaw.nodes.Count; i++) nodeWorld[i] = Matrix4x4.identity;
        for (int i = 0; i < tankRaw.nodes.Count; i++)
        {
            var n = tankRaw.nodes[i];
            Quaternion rot = n.localRotation;
            // Subtle turret/barrel stance matching Hero Tank
            if (n.name.Contains("Turret")) rot = rot * Quaternion.Euler(0f, -8f, 0f);
            if (n.name.Contains("Barrel")) rot = rot * Quaternion.Euler(-2f, 0f, 0f);
            Matrix4x4 local = Matrix4x4.TRS(n.localPosition, rot, n.localScale);
            if (n.parentIndex >= 0)
            {
                var p = tankRaw.nodes[n.parentIndex];
                Matrix4x4 pMat = Matrix4x4.TRS(p.localPosition, p.localRotation, p.localScale);
                nodeWorld[i] = pMat * local;
            }
            else nodeWorld[i] = local;
        }

        // Resolve full parent chains cleanly
        for (int pass = 0; pass < 3; pass++)
        {
            for (int i = 0; i < tankRaw.nodes.Count; i++)
            {
                var n = tankRaw.nodes[i];
                Quaternion rot = n.localRotation;
                if (n.name.Contains("Turret")) rot = rot * Quaternion.Euler(0f, -8f, 0f);
                if (n.name.Contains("Barrel")) rot = rot * Quaternion.Euler(-2f, 0f, 0f);
                Matrix4x4 local = Matrix4x4.TRS(n.localPosition, rot, n.localScale);
                nodeWorld[i] = n.parentIndex >= 0 ? nodeWorld[n.parentIndex] * local : local;
            }
        }

        for (int ni = 0; ni < tankRaw.nodes.Count; ni++)
        {
            var nd = tankRaw.nodes[ni];
            if (nd.meshIndex < 0) continue;
            var m = tankRaw.meshes[nd.meshIndex];
            Matrix4x4 xf = nodeWorld[ni];
            foreach (var prim in m.primitives)
            {
                int slot = Array.IndexOf(matOrder, prim.materialName);
                if (slot < 0) slot = 0;
                int baseV = pos.Count;
                for (int i = 0; i < prim.positions.Length; i++)
                {
                    Vector3 wp = xf.MultiplyPoint3x4(prim.positions[i]);
                    Vector3 wn = prim.normals != null && i < prim.normals.Length ? xf.MultiplyVector(prim.normals[i]).normalized : Vector3.up;
                    pos.Add(wp);
                    norm.Add(wn);
                    col.Add(prim.hasColor0 ? prim.color0[i] : Color.white);
                    uv0.Add(prim.uv0 != null && i < prim.uv0.Length ? prim.uv0[i] : Vector2.zero);
                    float hn = Mathf.Clamp01(wp.y / 2.6f);
                    uv1.Add(new Vector4(0.25f, Mathf.Lerp(0.75f, 1.0f, hn), hn, slot));
                }
                for (int t = 0; t < prim.indices.Length; t++)
                    subTris[slot].Add(baseV + prim.indices[t]);
            }
        }

        var mesh = new Mesh { name = "StressTank_Merged" };
        if (pos.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        mesh.SetVertices(pos);
        mesh.SetNormals(norm);
        mesh.SetColors(col);
        mesh.SetUVs(0, uv0);
        mesh.SetUVs(1, uv1);
        mesh.subMeshCount = matOrder.Length;
        for (int s = 0; s < matOrder.Length; s++) mesh.SetTriangles(subTris[s], s);
        mesh.RecalculateBounds();
        return mesh;
    }
}
