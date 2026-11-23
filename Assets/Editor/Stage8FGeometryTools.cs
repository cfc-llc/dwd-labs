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
    /// Watertight 1-segment geometric rock chamfer + apex corner truncation + non-radial conforming mesa top relief.
    /// Encodes TEXCOORD1 = (edgeWear, creviceAO, heightNorm, rockSeed).
    /// </summary>
    public static Mesh BuildChamferedRockMesh(Stage8FGlbData.MeshData rawMesh, string unityName, bool applyTopRelief, float rockSeed)
    {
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

        // Conforming top subdivision + restrained non-radial undulations / shallow drainage grooves
        if (applyTopRelief)
        {
            var splitEdgeMid = new Dictionary<ulong, int>();
            var needTopSplit = new bool[triList.Count];
            var splitEdgeSet = new HashSet<ulong>();
            for (int ti = 0; ti < triList.Count; ti++)
            {
                var tr = triList[ti];
                Vector3 p0 = wPos[tr.w0], p1 = wPos[tr.w1], p2 = wPos[tr.w2];
                Vector3 fn = Vector3.Cross(p1 - p0, p2 - p0).normalized;
                float avgH = ((p0.y + p1.y + p2.y) / 3f - minY) / heightSpan;
                float area = Vector3.Cross(p1 - p0, p2 - p0).magnitude * 0.5f;
                if (fn.y > 0.68f && avgH > 0.72f && area > 12f)
                {
                    needTopSplit[ti] = true;
                    splitEdgeSet.Add(WeldEdgeKey(tr.w0, tr.w1));
                    splitEdgeSet.Add(WeldEdgeKey(tr.w1, tr.w2));
                    splitEdgeSet.Add(WeldEdgeKey(tr.w2, tr.w0));
                }
            }

            if (splitEdgeSet.Count > 0)
            {
                int GetOrAddMid(int a, int b)
                {
                    ulong ek = WeldEdgeKey(a, b);
                    if (splitEdgeMid.TryGetValue(ek, out int id)) return id;
                    id = wPos.Count;
                    wPos.Add(0.5f * (wPos[a] + wPos[b]));
                    splitEdgeMid[ek] = id;
                    return id;
                }

                var subTris = new List<(int w0, int w1, int w2, int sub, Color c0, Color c1, Color c2, Vector2 uv0, Vector2 uv1, Vector2 uv2)>(triList.Count * 2);
                for (int ti = 0; ti < triList.Count; ti++)
                {
                    var tr = triList[ti];
                    bool e01 = splitEdgeSet.Contains(WeldEdgeKey(tr.w0, tr.w1));
                    bool e12 = splitEdgeSet.Contains(WeldEdgeKey(tr.w1, tr.w2));
                    bool e20 = splitEdgeSet.Contains(WeldEdgeKey(tr.w2, tr.w0));
                    int sc = (e01 ? 1 : 0) + (e12 ? 1 : 0) + (e20 ? 1 : 0);
                    if (sc == 0) { subTris.Add(tr); continue; }

                    int m01 = e01 ? GetOrAddMid(tr.w0, tr.w1) : -1;
                    int m12 = e12 ? GetOrAddMid(tr.w1, tr.w2) : -1;
                    int m20 = e20 ? GetOrAddMid(tr.w2, tr.w0) : -1;
                    Color c01 = Color.Lerp(tr.c0, tr.c1, 0.5f), c12 = Color.Lerp(tr.c1, tr.c2, 0.5f), c20 = Color.Lerp(tr.c2, tr.c0, 0.5f);
                    Vector2 u01 = Vector2.Lerp(tr.uv0, tr.uv1, 0.5f), u12 = Vector2.Lerp(tr.uv1, tr.uv2, 0.5f), u20 = Vector2.Lerp(tr.uv2, tr.uv0, 0.5f);

                    if (needTopSplit[ti] || sc >= 3)
                    {
                        m01 = GetOrAddMid(tr.w0, tr.w1); m12 = GetOrAddMid(tr.w1, tr.w2); m20 = GetOrAddMid(tr.w2, tr.w0);
                        subTris.Add((tr.w0, m01, m20, tr.sub, tr.c0, c01, c20, tr.uv0, u01, u20));
                        subTris.Add((m01, tr.w1, m12, tr.sub, c01, tr.c1, c12, u01, tr.uv1, u12));
                        subTris.Add((m20, m12, tr.w2, tr.sub, c20, c12, tr.c2, u20, u12, tr.uv2));
                        subTris.Add((m01, m12, m20, tr.sub, c01, c12, c20, u01, u12, u20));
                    }
                    else if (sc == 1)
                    {
                        if (e01) { subTris.Add((tr.w0, m01, tr.w2, tr.sub, tr.c0, c01, tr.c2, tr.uv0, u01, tr.uv2)); subTris.Add((m01, tr.w1, tr.w2, tr.sub, c01, tr.c1, tr.c2, u01, tr.uv1, tr.uv2)); }
                        else if (e12) { subTris.Add((tr.w0, tr.w1, m12, tr.sub, tr.c0, tr.c1, c12, tr.uv0, tr.uv1, u12)); subTris.Add((tr.w0, m12, tr.w2, tr.sub, tr.c0, c12, tr.c2, tr.uv0, u12, tr.uv2)); }
                        else { subTris.Add((tr.w0, tr.w1, m20, tr.sub, tr.c0, tr.c1, c20, tr.uv0, tr.uv1, u20)); subTris.Add((m20, tr.w1, tr.w2, tr.sub, c20, tr.c1, tr.c2, u20, tr.uv1, tr.uv2)); }
                    }
                    else
                    {
                        if (!e12) { subTris.Add((tr.w0, m01, m20, tr.sub, tr.c0, c01, c20, tr.uv0, u01, u20)); subTris.Add((m01, tr.w1, tr.w2, tr.sub, c01, tr.c1, tr.c2, u01, tr.uv1, tr.uv2)); subTris.Add((m01, tr.w2, m20, tr.sub, c01, tr.c2, c20, u01, tr.uv2, u20)); }
                        else if (!e20) { subTris.Add((tr.w1, m12, m01, tr.sub, tr.c1, c12, c01, tr.uv1, u12, u01)); subTris.Add((m12, tr.w2, tr.w0, tr.sub, c12, tr.c2, tr.c0, u12, tr.uv2, tr.uv0)); subTris.Add((m12, tr.w0, m01, tr.sub, c12, tr.c0, c01, u12, tr.uv0, u01)); }
                        else { subTris.Add((tr.w2, m20, m12, tr.sub, tr.c2, c20, c12, tr.uv2, u20, u12)); subTris.Add((m20, tr.w0, tr.w1, tr.sub, c20, tr.c0, tr.c1, u20, tr.uv0, tr.uv1)); subTris.Add((m20, tr.w1, m12, tr.sub, c20, tr.c1, c12, u20, tr.uv1, u12)); }
                    }
                }
                triList = subTris;

                // Displace strictly interior flat-top vertices with gentle non-radial undulating gullies
                var vertMinNy = new float[wPos.Count];
                for (int i = 0; i < vertMinNy.Length; i++) vertMinNy[i] = 1f;
                foreach (var tr in triList)
                {
                    Vector3 fn = Vector3.Cross(wPos[tr.w1] - wPos[tr.w0], wPos[tr.w2] - wPos[tr.w0]).normalized;
                    if (fn.y < vertMinNy[tr.w0]) vertMinNy[tr.w0] = fn.y;
                    if (fn.y < vertMinNy[tr.w1]) vertMinNy[tr.w1] = fn.y;
                    if (fn.y < vertMinNy[tr.w2]) vertMinNy[tr.w2] = fn.y;
                }
                for (int wi = 0; wi < wPos.Count; wi++)
                {
                    float hn = (wPos[wi].y - minY) / heightSpan;
                    if (vertMinNy[wi] > 0.62f && hn > 0.72f)
                    {
                        Vector3 p = wPos[wi];
                        float f1 = RockMicroRelief(p * 0.45f, rockSeed);
                        float gully = -Mathf.Abs(Mathf.Sin(p.x * 0.085f + p.z * 0.062f + rockSeed * 1.4f)) * 0.25f;
                        p.y += (f1 * 0.34f + gully) * Mathf.Clamp(heightSpan * 0.025f, 0.22f, 1.0f);
                        wPos[wi] = p;
                    }
                }
            }
        }

        // Compute normals and watertight edge adjacency across final triList
        var triNormals = new Vector3[triList.Count];
        var vertNormals = new Vector3[wPos.Count];
        var edgeAdj = new Dictionary<ulong, List<(int ti, int sub, int va, int vb)>>();
        for (int ti = 0; ti < triList.Count; ti++)
        {
            var tr = triList[ti];
            Vector3 p0 = wPos[tr.w0], p1 = wPos[tr.w1], p2 = wPos[tr.w2];
            Vector3 fn = Vector3.Cross(p1 - p0, p2 - p0).normalized;
            if (fn.sqrMagnitude < 1e-6f) fn = Vector3.up;
            triNormals[ti] = fn;
            vertNormals[tr.w0] += fn; vertNormals[tr.w1] += fn; vertNormals[tr.w2] += fn;

            AddHalfEdge(edgeAdj, tr.w0, tr.w1, ti, tr.sub);
            AddHalfEdge(edgeAdj, tr.w1, tr.w2, ti, tr.sub);
            AddHalfEdge(edgeAdj, tr.w2, tr.w0, ti, tr.sub);
        }

        for (int wi = 0; wi < wPos.Count; wi++)
            vertNormals[wi] = vertNormals[wi].sqrMagnitude > 1e-6f ? vertNormals[wi].normalized : Vector3.up;

        var vertManifold = new bool[wPos.Count];
        for (int wi = 0; wi < wPos.Count; wi++) vertManifold[wi] = true;
        var sumSharp = new float[wPos.Count];
        var sumConcave = new float[wPos.Count];
        var edgeCount = new int[wPos.Count];

        foreach (var kv in edgeAdj)
        {
            int a = (int)(kv.Key >> 32), b = (int)(kv.Key & 0xffffffff);
            if (kv.Value.Count != 2)
            {
                vertManifold[a] = false;
                vertManifold[b] = false;
                continue;
            }
            Vector3 n0 = triNormals[kv.Value[0].ti];
            Vector3 n1 = triNormals[kv.Value[1].ti];
            float d = Mathf.Clamp(Vector3.Dot(n0, n1), -1f, 1f);
            float sharp = Mathf.Clamp01((0.86f - d) / 0.92f);
            Vector3 avgN = (n0 + n1).normalized;
            sumSharp[a] += sharp; sumSharp[b] += sharp;
            edgeCount[a]++; edgeCount[b]++;
            float inner = sharp * Mathf.Clamp01(0.65f - avgN.y * 0.5f);
            sumConcave[a] += inner; sumConcave[b] += inner;
        }

        var vertEdgeWear = new float[wPos.Count];
        var vertCreviceAo = new float[wPos.Count];
        var vertBevelAmt = new float[wPos.Count];
        float groundTol = minY + Mathf.Min(0.28f, heightSpan * 0.08f);
        float maxBevelWorld = Mathf.Clamp(heightSpan * 0.055f, 0.18f, 1.15f);

        for (int wi = 0; wi < wPos.Count; wi++)
        {
            float hn = Mathf.Clamp01((wPos[wi].y - minY) / heightSpan);
            float sharp = edgeCount[wi] > 0 ? Mathf.Clamp01(sumSharp[wi] / edgeCount[wi] * 1.45f) : 0f;
            float concave = edgeCount[wi] > 0 ? Mathf.Clamp01(sumConcave[wi] / edgeCount[wi] * 1.1f) : 0f;
            vertEdgeWear[wi] = Mathf.Clamp01(sharp * 0.85f + (hn > 0.72f ? 0.18f : 0f));
            vertCreviceAo[wi] = Mathf.Clamp01(concave * 0.65f + (1f - hn) * 0.25f);
            vertBevelAmt[wi] = (vertManifold[wi] && wPos[wi].y > groundTol && sharp > 0.14f) ? sharp : 0f;
        }

        // Compute per-face inset vertex positions & emit inset faces, 2-tri edge bevel strips, and CCW vertex truncation fans
        var triInsetPos = new Vector3[triList.Count, 3];
        var vertRings = new Dictionary<int, List<(Vector3 pos, float wear, float ao, float h, int sub)>>();
        for (int ti = 0; ti < triList.Count; ti++)
        {
            var tr = triList[ti];
            int[] ws = { tr.w0, tr.w1, tr.w2 };
            Vector3 cen = (wPos[tr.w0] + wPos[tr.w1] + wPos[tr.w2]) / 3f;
            for (int k = 0; k < 3; k++)
            {
                int wId = ws[k];
                Vector3 p = wPos[wId];
                float sh = vertBevelAmt[wId];
                if (sh > 0f)
                {
                    Vector3 dCen = cen - p;
                    float dist = dCen.magnitude;
                    float step = Mathf.Min(maxBevelWorld * sh, dist * 0.32f);
                    p += (dist > 1e-5f ? dCen / dist : Vector3.zero) * step;
                }
                triInsetPos[ti, k] = p;
                if (sh > 0f)
                {
                    if (!vertRings.TryGetValue(wId, out var rList)) { rList = new List<(Vector3, float, float, float, int)>(); vertRings[wId] = rList; }
                    rList.Add((p, vertEdgeWear[wId], vertCreviceAo[wId], Mathf.Clamp01((p.y - minY) / heightSpan), tr.sub));
                }
            }
        }

        var finalTrisPerSub = new List<int>[subIdx];
        for (int s = 0; s < subIdx; s++) finalTrisPerSub[s] = new List<int>();
        var outPos = new List<Vector3>();
        var outNorm = new List<Vector3>();
        var outCol = new List<Color>();
        var outUv0 = new List<Vector2>();
        var outUv1 = new List<Vector4>();

        // 1) Original inset faces
        for (int ti = 0; ti < triList.Count; ti++)
        {
            var tr = triList[ti];
            Vector3 p0 = triInsetPos[ti, 0], p1 = triInsetPos[ti, 1], p2 = triInsetPos[ti, 2];
            float h0 = Mathf.Clamp01((p0.y - minY) / heightSpan);
            float h1 = Mathf.Clamp01((p1.y - minY) / heightSpan);
            float h2 = Mathf.Clamp01((p2.y - minY) / heightSpan);
            EmitFlatTri(p0, p1, p2, tr.c0, tr.c1, tr.c2, tr.uv0, tr.uv1, tr.uv2,
                new Vector4(vertEdgeWear[tr.w0], vertCreviceAo[tr.w0], h0, rockSeed),
                new Vector4(vertEdgeWear[tr.w1], vertCreviceAo[tr.w1], h1, rockSeed),
                new Vector4(vertEdgeWear[tr.w2], vertCreviceAo[tr.w2], h2, rockSeed),
                outPos, outNorm, outCol, outUv0, outUv1, finalTrisPerSub[tr.sub]);
        }

        // Helper to fetch inset vertex in triangle ti corresponding to welded vertex wId
        Vector3 GetInsetAt(int ti, int wId)
        {
            var tr = triList[ti];
            if (tr.w0 == wId) return triInsetPos[ti, 0];
            if (tr.w1 == wId) return triInsetPos[ti, 1];
            return triInsetPos[ti, 2];
        }

        // 2) Manifold 2-triangle bevel strips across sharp interior edges
        foreach (var kv in edgeAdj)
        {
            if (kv.Value.Count != 2) continue;
            var he0 = kv.Value[0];
            var he1 = kv.Value[1];
            int u = he0.va, v = he0.vb;
            if (vertBevelAmt[u] <= 0f && vertBevelAmt[v] <= 0f) continue;

            // Ensure he1 goes opposite (v -> u); if not, swap order logically
            if (he1.va == u && he1.vb == v) { var tmp = he0; he0 = he1; he1 = tmp; }
            Vector3 A0 = GetInsetAt(he0.ti, u);
            Vector3 B0 = GetInsetAt(he0.ti, v);
            Vector3 A1 = GetInsetAt(he1.ti, u);
            Vector3 B1 = GetInsetAt(he1.ti, v);
            if ((A1 - A0).sqrMagnitude < 1e-8f && (B1 - B0).sqrMagnitude < 1e-8f) continue;

            Vector3 expectedN = (triNormals[he0.ti] + triNormals[he1.ti]).normalized;
            int sm = (triNormals[he0.ti].y >= triNormals[he1.ti].y) ? he0.sub : he1.sub;
            Vector4 mU = new Vector4(vertEdgeWear[u], vertCreviceAo[u], Mathf.Clamp01((wPos[u].y - minY) / heightSpan), rockSeed);
            Vector4 mV = new Vector4(vertEdgeWear[v], vertCreviceAo[v], Mathf.Clamp01((wPos[v].y - minY) / heightSpan), rockSeed);

            void EmitOrientedBevelTri(Vector3 q0, Vector3 q1, Vector3 q2, Vector4 v0, Vector4 v1, Vector4 v2)
            {
                Vector3 c = Vector3.Cross(q1 - q0, q2 - q0);
                if (c.sqrMagnitude < 1e-9f) return;
                if (Vector3.Dot(c, expectedN) < 0f)
                {
                    EmitFlatTri(q0, q2, q1, Color.white, Color.white, Color.white, Vector2.zero, Vector2.zero, Vector2.zero, v0, v2, v1,
                        outPos, outNorm, outCol, outUv0, outUv1, finalTrisPerSub[sm]);
                }
                else
                {
                    EmitFlatTri(q0, q1, q2, Color.white, Color.white, Color.white, Vector2.zero, Vector2.zero, Vector2.zero, v0, v1, v2,
                        outPos, outNorm, outCol, outUv0, outUv1, finalTrisPerSub[sm]);
                }
            }

            if ((A1 - A0).sqrMagnitude > 1e-8f)
                EmitOrientedBevelTri(A0, A1, B1, mU, mU, mV);
            if ((B1 - B0).sqrMagnitude > 1e-8f)
                EmitOrientedBevelTri(A0, B1, B0, mU, mV, mV);
        }

        // 3) Corner truncation flat caps around every chamfered vertex
        foreach (var kv in vertRings)
        {
            int wId = kv.Key;
            var ring = kv.Value;
            if (ring.Count < 3) continue;
            Vector3 nw = vertNormals[wId];
            Vector3 refAxis = Mathf.Abs(nw.y) < 0.9f ? Vector3.up : Vector3.right;
            Vector3 B = Vector3.Cross(refAxis, nw).normalized;
            Vector3 T = Vector3.Cross(nw, B).normalized; // Cross(B, T) == +nw -> increasing atan2(T, B) is CW facing +nw

            Vector3 cen = Vector3.zero;
            foreach (var r in ring) cen += r.pos;
            cen /= ring.Count;
            // Truncate apex subtly inward along vertex normal so sharp pyramids get flat chiselled tips
            cen -= nw * Mathf.Min(0.08f, maxBevelWorld * 0.25f * vertBevelAmt[wId]);

            ring.Sort((x, y) =>
            {
                float ax = Mathf.Atan2(Vector3.Dot(x.pos - cen, T), Vector3.Dot(x.pos - cen, B));
                float ay = Mathf.Atan2(Vector3.Dot(y.pos - cen, T), Vector3.Dot(y.pos - cen, B));
                return ax.CompareTo(ay);
            });

            var dedup = new List<(Vector3 pos, float wear, float ao, float h, int sub)>(ring.Count);
            foreach (var r in ring)
            {
                if (dedup.Count == 0 || (dedup[dedup.Count - 1].pos - r.pos).sqrMagnitude > 1e-7f)
                    dedup.Add(r);
            }
            if (dedup.Count > 2 && (dedup[0].pos - dedup[dedup.Count - 1].pos).sqrMagnitude <= 1e-7f)
                dedup.RemoveAt(dedup.Count - 1);
            if (dedup.Count < 3) continue;

            float ch = Mathf.Clamp01((cen.y - minY) / heightSpan);
            Vector4 mCen = new Vector4(vertEdgeWear[wId], vertCreviceAo[wId], ch, rockSeed);
            for (int i = 0; i < dedup.Count; i++)
            {
                var pA = dedup[i];
                var pB = dedup[(i + 1) % dedup.Count];
                Vector3 cross = Vector3.Cross(pA.pos - cen, pB.pos - cen);
                if (cross.sqrMagnitude < 1e-9f) continue;
                Vector4 mA = new Vector4(pA.wear, pA.ao, pA.h, rockSeed);
                Vector4 mB = new Vector4(pB.wear, pB.ao, pB.h, rockSeed);
                if (Vector3.Dot(cross, nw) < 0f)
                    EmitFlatTri(cen, pB.pos, pA.pos, Color.white, Color.white, Color.white, Vector2.zero, Vector2.zero, Vector2.zero, mCen, mB, mA,
                        outPos, outNorm, outCol, outUv0, outUv1, finalTrisPerSub[pA.sub]);
                else
                    EmitFlatTri(cen, pA.pos, pB.pos, Color.white, Color.white, Color.white, Vector2.zero, Vector2.zero, Vector2.zero, mCen, mA, mB,
                        outPos, outNorm, outCol, outUv0, outUv1, finalTrisPerSub[pA.sub]);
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

    static ulong WeldEdgeKey(int a, int b)
    {
        int lo = Mathf.Min(a, b), hi = Mathf.Max(a, b);
        return ((ulong)(uint)lo << 32) | (uint)hi;
    }

    static void AddHalfEdge(Dictionary<ulong, List<(int ti, int sub, int va, int vb)>> map, int a, int b, int ti, int sub)
    {
        ulong k = WeldEdgeKey(a, b);
        if (!map.TryGetValue(k, out var list))
        {
            list = new List<(int, int, int, int)>(2);
            map[k] = list;
        }
        list.Add((ti, sub, a, b));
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
                if (isBark && p.y < minY + 1.15f)
                {
                    float tRoot = Mathf.Clamp01(1f - (p.y - minY) / 1.15f);
                    float ang = Mathf.Atan2(p.z, p.x);
                    float lobe = 1.0f + 0.24f * Mathf.Sin(ang * 5.0f + 0.7f);
                    float flare = 1.0f + 0.56f * Mathf.Pow(tRoot, 1.55f) * lobe;
                    p.x *= flare;
                    p.z *= flare;
                    if (p.y <= minY + 0.08f)
                        p.y -= 0.35f; // Root skirt anchors deep below ground mounds even on slopes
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
        for (int s = 0; s < matOrder.Length; s++)
            mesh.SetTriangles(subTris[s], s);
        mesh.RecalculateBounds();
        return mesh;
    }

    public static Mesh BuildTerrainConformingRoadMesh(Stage8FGlbData.MeshData rawRoad, Stage8FTerrainAndScatter.SpatialTriGridXZ terrainSampler)
    {
        var trackGrid = new Stage8FTerrainAndScatter.SpatialTriGridXZ(10f);
        if (rawRoad.primitives.Count > 0)
        {
            var tp = rawRoad.primitives[0];
            trackGrid.AddMesh(tp.positions, tp.indices, Matrix4x4.identity);
        }

        var mesh = BuildRawGlbMesh(rawRoad, "Road_Network_Fixed", fixOpenSheetWinding: true, flatFacet: false);
        var verts = mesh.vertices;
        var trackTris = mesh.GetTriangles(0);
        var trackSet = new HashSet<int>(trackTris);

        for (int i = 0; i < verts.Length; i++)
        {
            Vector3 p = verts[i];
            float dTrack = trackGrid.MinDistXZ(p.x, p.z, 2.5f);
            float baseGroundY = p.y;
            if (terrainSampler != null && terrainSampler.SampleHeight(p.x, p.z, out float gy, out _))
                baseGroundY = gy;

            if (trackSet.Contains(i) || dTrack < 0.08f)
            {
                // Keep driving track cleanly flush above ground with zero sub-road light leaks
                p.y = baseGroundY + 0.042f;
            }
            else
            {
                // Tuck outer curb edges gently below adjacent sculpted desert shoulders for semi-buried blend
                float outerT = Mathf.Clamp01((dTrack - 0.08f) / 0.85f);
                p.y = baseGroundY + Mathf.Lerp(0.042f, -0.10f, outerT);
            }
            verts[i] = p;
        }
        mesh.SetVertices(verts);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }
}
