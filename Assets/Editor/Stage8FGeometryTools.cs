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
            var uv3 = new List<Vector4>();
            mesh.GetVertices(verts);
            mesh.GetNormals(norms);
            mesh.GetColors(cols);
            mesh.GetUVs(0, uv0);
            mesh.GetUVs(1, uv1);
            mesh.GetUVs(2, uv2);
            mesh.GetUVs(3, uv3);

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
            if (uv3.Count == verts.Count) existing.SetUVs(3, uv3);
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

    static ulong MakeEdgeKey(int a, int b)
    {
        int lo = Mathf.Min(a, b), hi = Mathf.Max(a, b);
        return ((ulong)(uint)lo << 32) | (uint)hi;
    }

    static ulong MakeDirKey(int a, int b) => ((ulong)(uint)a << 32) | (uint)b;

    static long CellKey3(int cx, int cy, int cz)
    {
        unchecked
        {
            long h = 1469598103934665603L;
            h = (h ^ cx) * 1099511628211L;
            h = (h ^ cy) * 1099511628211L;
            h = (h ^ cz) * 1099511628211L;
            return h;
        }
    }

    static int AuditRockOpenEdges(
        IList<Vector3> pts,
        IList<(int a, int b, int c, int surf, float wear, float ao)> tris,
        float tolM,
        List<Vector3> outBadPts,
        out int nonManifoldCount)
    {
        float invT = 1.0f / Mathf.Max(tolM, 1e-5f);
        var wmap = new Dictionary<long, int>(pts.Count);
        var wPos = new List<Vector3>(pts.Count);
        var vid = new int[pts.Count];
        for (int i = 0; i < pts.Count; i++)
        {
            Vector3 p = pts[i];
            int qx = Mathf.RoundToInt(p.x * invT);
            int qy = Mathf.RoundToInt(p.y * invT);
            int qz = Mathf.RoundToInt(p.z * invT);
            long k = CellKey3(qx, qy, qz);
            if (!wmap.TryGetValue(k, out int id))
            {
                id = wPos.Count;
                wPos.Add(p);
                wmap[k] = id;
            }
            vid[i] = id;
        }
        var ec = new Dictionary<ulong, int>(tris.Count * 2);
        for (int ti = 0; ti < tris.Count; ti++)
        {
            var t = tris[ti];
            int a = vid[t.a], b = vid[t.b], c = vid[t.c];
            if (a == b || b == c || c == a) continue;
            ulong e0 = MakeEdgeKey(a, b); ec[e0] = ec.TryGetValue(e0, out int c0) ? c0 + 1 : 1;
            ulong e1 = MakeEdgeKey(b, c); ec[e1] = ec.TryGetValue(e1, out int c1) ? c1 + 1 : 1;
            ulong e2 = MakeEdgeKey(c, a); ec[e2] = ec.TryGetValue(e2, out int c2) ? c2 + 1 : 1;
        }
        int openCnt = 0;
        nonManifoldCount = 0;
        if (outBadPts != null) outBadPts.Clear();
        foreach (var kv in ec)
        {
            if (kv.Value == 1)
            {
                openCnt++;
                if (outBadPts != null)
                {
                    outBadPts.Add(wPos[(int)(kv.Key >> 32)]);
                    outBadPts.Add(wPos[(int)(kv.Key & 0xffffffff)]);
                }
            }
            else if (kv.Value > 2)
            {
                nonManifoldCount++;
            }
        }
        return openCnt;
    }

    struct RockVert
    {
        public Vector3 pos;
        public Color col;
        public Vector2 uv;
        public float wear;
        public float ao;
    }

    struct RockTri
    {
        public int a, b, c;
        public int surf;
        public int cls; // 0=wall, 1=mid-slope, 2=top-cap
    }

    /// <summary>
    /// Godot-matched Unified 3x3x3 Euclidean-Welded Rock Chamfer + Topological Ring Corner Truncation
    /// + Sculpted Mesa Top Relief & Drainage Basins (COLOR.b).
    /// Encodes TEXCOORD1 = (edgeWear, creviceAO, heightNorm, rockSeed).
    /// </summary>
    public static Mesh BuildChamferedRockMesh(
        Stage8FGlbData.MeshData rawMesh,
        string unityName,
        bool applyTopRelief,
        float rockSeed,
        float worldScale = 1f,
        Vector3 worldOrigin = default)
    {
        float wscale = Mathf.Max(worldScale, 0.25f);
        Vector3 bMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        Vector3 bMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
        foreach (var prim in rawMesh.primitives)
        {
            foreach (var vp in prim.positions)
            {
                bMin = Vector3.Min(bMin, vp);
                bMax = Vector3.Max(bMax, vp);
            }
        }
        if (bMin.x > bMax.x)
            return BuildRawGlbMesh(rawMesh, unityName, false, true);

        Vector3 bSize = bMax - bMin;
        float minExt = Mathf.Max(Mathf.Min(bSize.x, bSize.z), bSize.y * 0.55f) * wscale;
        float heightSpan = Mathf.Max(0.25f, bSize.y);
        float minY = bMin.y;

        float dBase;
        if (minExt >= 18.0f) dBase = Mathf.Clamp(minExt * 0.068f, 1.35f, 2.35f) / wscale;
        else if (minExt >= 5.0f) dBase = Mathf.Clamp(minExt * 0.065f, 0.42f, 0.95f) / wscale;
        else dBase = Mathf.Clamp(minExt * 0.075f, 0.12f, 0.34f) / wscale;

        float weldEps = Mathf.Clamp(bSize.magnitude * 0.0012f, 0.005f, 0.12f);
        float weldEpsSq = weldEps * weldEps;
        float invWeld = 1.0f / weldEps;

        var uPos = new List<Vector3>();
        var uCol = new List<Color>();
        var uUv = new List<Vector2>();
        var uNrm = new List<Vector3>();
        var weldGrid = new Dictionary<long, List<int>>();

        var tris = new List<(int a, int b, int c)>();
        var triN = new List<Vector3>();
        var triSurf = new List<int>();
        int surfCount = rawMesh.primitives.Count;

        int AddUnifiedVert(Vector3 vp, Color c, Vector2 uvV)
        {
            int cx = Mathf.FloorToInt(vp.x * invWeld);
            int cy = Mathf.FloorToInt(vp.y * invWeld);
            int cz = Mathf.FloorToInt(vp.z * invWeld);
            int bestId = -1;
            float bestD2 = weldEpsSq;
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        long gk = CellKey3(cx + dx, cy + dy, cz + dz);
                        if (!weldGrid.TryGetValue(gk, out var bucket)) continue;
                        for (int bi = 0; bi < bucket.Count; bi++)
                        {
                            int eid = bucket[bi];
                            float d2 = (uPos[eid] - vp).sqrMagnitude;
                            if (d2 < bestD2)
                            {
                                bestD2 = d2;
                                bestId = eid;
                            }
                        }
                    }
                }
            }
            if (bestId != -1) return bestId;
            int nid = uPos.Count;
            uPos.Add(vp);
            uCol.Add(c);
            uUv.Add(uvV);
            uNrm.Add(Vector3.zero);
            long ck = CellKey3(cx, cy, cz);
            if (!weldGrid.TryGetValue(ck, out var nbList)) { nbList = new List<int>(2); weldGrid[ck] = nbList; }
            nbList.Add(nid);
            return nid;
        }

        for (int s = 0; s < surfCount; s++)
        {
            var prim = rawMesh.primitives[s];
            for (int i = 0; i + 2 < prim.indices.Length; i += 3)
            {
                int vi0 = prim.indices[i], vi1 = prim.indices[i + 1], vi2 = prim.indices[i + 2];
                Vector3 v0 = prim.positions[vi0], v1 = prim.positions[vi1], v2 = prim.positions[vi2];
                Color c0 = prim.hasColor0 ? prim.color0[vi0] : new Color(0.5f, 0f, 0f, 1f);
                Color c1 = prim.hasColor0 ? prim.color0[vi1] : new Color(0.5f, 0f, 0f, 1f);
                Color c2 = prim.hasColor0 ? prim.color0[vi2] : new Color(0.5f, 0f, 0f, 1f);
                Vector2 u0 = prim.uv0 != null ? prim.uv0[vi0] : new Vector2(v0.x * 0.1f, v0.z * 0.1f);
                Vector2 u1 = prim.uv0 != null ? prim.uv0[vi1] : new Vector2(v1.x * 0.1f, v1.z * 0.1f);
                Vector2 u2 = prim.uv0 != null ? prim.uv0[vi2] : new Vector2(v2.x * 0.1f, v2.z * 0.1f);

                int a = AddUnifiedVert(v0, c0, u0);
                int b = AddUnifiedVert(v1, c1, u1);
                int c = AddUnifiedVert(v2, c2, u2);
                if (a == b || b == c || c == a) continue;
                Vector3 tn = Vector3.Cross(uPos[b] - uPos[a], uPos[c] - uPos[a]);
                if (tn.sqrMagnitude < 1e-10f) continue;
                tris.Add((a, b, c));
                triN.Add(tn.normalized);
                triSurf.Add(s);
            }
        }

        if (tris.Count < 4) return BuildRawGlbMesh(rawMesh, unityName, false, true);

        // Extend bottom rim vertices down by -6.0m on landmarks so lifted mesas never float 360 deg
        bool isLandmarkSkirt = unityName.Contains("Mesa_") || unityName.Contains("Butte_") ||
                               unityName.Contains("Ridge_") || unityName.Contains("Hill_") || unityName.Contains("Rock_");
        if (isLandmarkSkirt)
        {
            float rimY = minY + 0.50f;
            for (int vi = 0; vi < uPos.Count; vi++)
            {
                if (uPos[vi].y <= rimY)
                {
                    Vector3 p = uPos[vi];
                    uPos[vi] = new Vector3(p.x, p.y - 6.0f, p.z);
                }
            }
            minY -= 6.0f;
            heightSpan = Mathf.Max(0.25f, bMax.y - minY);
            for (int ti = 0; ti < tris.Count; ti++)
            {
                var t = tris[ti];
                Vector3 tn = Vector3.Cross(uPos[t.b] - uPos[t.a], uPos[t.c] - uPos[t.a]);
                triN[ti] = tn.sqrMagnitude > 1e-10f ? tn.normalized : triN[ti];
            }
        }

        for (int ti = 0; ti < tris.Count; ti++)
        {
            var t = tris[ti];
            Vector3 tn = triN[ti];
            uNrm[t.a] += tn; uNrm[t.b] += tn; uNrm[t.c] += tn;
        }
        for (int vi = 0; vi < uNrm.Count; vi++)
            uNrm[vi] = uNrm[vi].sqrMagnitude > 1e-8f ? uNrm[vi].normalized : Vector3.up;

        var edgeTris = new Dictionary<ulong, List<int>>();
        void RegEdgeTri(int a, int b, int ti)
        {
            ulong ek = MakeEdgeKey(a, b);
            if (!edgeTris.TryGetValue(ek, out var l)) { l = new List<int>(2); edgeTris[ek] = l; }
            l.Add(ti);
        }
        for (int ti = 0; ti < tris.Count; ti++)
        {
            var t = tris[ti];
            RegEdgeTri(t.a, t.b, ti);
            RegEdgeTri(t.b, t.c, ti);
            RegEdgeTri(t.c, t.a, ti);
        }

        bool manifoldOk = true;
        foreach (var kv in edgeTris)
        {
            if (kv.Value.Count > 2) { manifoldOk = false; break; }
        }
        if (!manifoldOk)
        {
            Debug.LogWarning($"[Stage8F] WARN_UNIFIED_BEVEL_NONMANIFOLD {unityName} -> flat fallback");
            return BuildRawGlbMesh(rawMesh, unityName, false, true);
        }

        // Merge coplanar adjacent triangles of SAME submesh into logical flat polygonal faces
        var triFace = new int[tris.Count];
        for (int i = 0; i < triFace.Length; i++) triFace[i] = -1;
        var faces = new List<List<int>>();
        var faceN = new List<Vector3>();
        var faceSurf = new List<int>();
        for (int ti = 0; ti < tris.Count; ti++)
        {
            if (triFace[ti] != -1) continue;
            int fid = faces.Count;
            var q = new Stack<int>();
            q.Push(ti);
            triFace[ti] = fid;
            var ftris = new List<int>();
            Vector3 nacc = Vector3.zero;
            while (q.Count > 0)
            {
                int cur = q.Pop();
                ftris.Add(cur);
                nacc += triN[cur];
                var t = tris[cur];
                ulong[] eks = { MakeEdgeKey(t.a, t.b), MakeEdgeKey(t.b, t.c), MakeEdgeKey(t.c, t.a) };
                foreach (ulong ek in eks)
                {
                    foreach (int nbT in edgeTris[ek])
                    {
                        if (triFace[nbT] == -1 && triSurf[nbT] == triSurf[cur] && Vector3.Dot(triN[cur], triN[nbT]) > 0.992f)
                        {
                            triFace[nbT] = fid;
                            q.Push(nbT);
                        }
                    }
                }
            }
            faces.Add(ftris);
            faceN.Add(nacc.sqrMagnitude > 1e-8f ? nacc.normalized : Vector3.up);
            faceSurf.Add(triSurf[ti]);
        }

        var minTriEdge = new float[uPos.Count];
        for (int i = 0; i < minTriEdge.Length; i++) minTriEdge[i] = 1e6f;
        foreach (var t in tris)
        {
            float lab = Vector3.Distance(uPos[t.a], uPos[t.b]);
            float lbc = Vector3.Distance(uPos[t.b], uPos[t.c]);
            float lca = Vector3.Distance(uPos[t.c], uPos[t.a]);
            if (lab > 1e-4f) { minTriEdge[t.a] = Mathf.Min(minTriEdge[t.a], lab); minTriEdge[t.b] = Mathf.Min(minTriEdge[t.b], lab); }
            if (lbc > 1e-4f) { minTriEdge[t.b] = Mathf.Min(minTriEdge[t.b], lbc); minTriEdge[t.c] = Mathf.Min(minTriEdge[t.c], lbc); }
            if (lca > 1e-4f) { minTriEdge[t.c] = Mathf.Min(minTriEdge[t.c], lca); minTriEdge[t.a] = Mathf.Min(minTriEdge[t.a], lca); }
        }

        // Trace boundary loops per logical face cleanly using half-edges matching faceN
        var faceLoops = new List<List<List<int>>>(faces.Count);
        var edgeFaces = new Dictionary<ulong, List<(int fid, int u, int v)>>();
        bool simpleAll = true;

        for (int fid = 0; fid < faces.Count; fid++)
        {
            Vector3 fn = faceN[fid];
            var halfSet = new HashSet<ulong>();
            foreach (int ti in faces[fid])
            {
                var t = tris[ti];
                int a = t.a, b = t.b, c = t.c;
                if (Vector3.Dot(Vector3.Cross(uPos[b] - uPos[a], uPos[c] - uPos[a]), fn) < 0f)
                {
                    int tmp = b; b = c; c = tmp;
                }
                void AddHalf(int u, int v)
                {
                    ulong rev = MakeDirKey(v, u);
                    if (halfSet.Contains(rev)) halfSet.Remove(rev);
                    else halfSet.Add(MakeDirKey(u, v));
                }
                AddHalf(a, b); AddHalf(b, c); AddHalf(c, a);
            }
            if (halfSet.Count < 3) { simpleAll = false; break; }

            var adjOut = new Dictionary<int, List<int>>();
            var inDeg = new Dictionary<int, int>();
            foreach (ulong dk in halfSet)
            {
                int u = (int)(dk >> 32), v = (int)(dk & 0xffffffff);
                if (!adjOut.TryGetValue(u, out var list)) { list = new List<int>(2); adjOut[u] = list; }
                list.Add(v);
                inDeg[v] = inDeg.TryGetValue(v, out int d) ? d + 1 : 1;
            }
            foreach (var kv in adjOut)
            {
                if (!inDeg.TryGetValue(kv.Key, out int ind) || ind != kv.Value.Count) { simpleAll = false; break; }
            }
            if (!simpleAll) break;

            var loopsForFace = new List<List<int>>();
            while (halfSet.Count > 0)
            {
                ulong firstK = 0;
                bool foundStart = false;
                foreach (ulong candK in halfSet)
                {
                    int cu = (int)(candK >> 32);
                    if (adjOut.TryGetValue(cu, out var ol) && ol.Count == 1) { firstK = candK; foundStart = true; break; }
                    if (!foundStart) { firstK = candK; foundStart = true; }
                }
                int startV = (int)(firstK >> 32);
                int curV = startV;
                var loop = new List<int>();
                int maxSteps = halfSet.Count + 2;
                bool closed = false;
                for (int step = 0; step < maxSteps; step++)
                {
                    loop.Add(curV);
                    if (!adjOut.TryGetValue(curV, out var ol) || ol.Count == 0) break;
                    int nextV = ol[ol.Count - 1];
                    ol.RemoveAt(ol.Count - 1);
                    halfSet.Remove(MakeDirKey(curV, nextV));
                    curV = nextV;
                    if (curV == startV) { closed = true; break; }
                }
                if (!closed || loop.Count < 3) { simpleAll = false; break; }
                loopsForFace.Add(loop);
                for (int k = 0; k < loop.Count; k++)
                {
                    int u = loop[k], v = loop[(k + 1) % loop.Count];
                    ulong ek = MakeEdgeKey(u, v);
                    if (!edgeFaces.TryGetValue(ek, out var efl)) { efl = new List<(int, int, int)>(2); edgeFaces[ek] = efl; }
                    efl.Add((fid, u, v));
                }
            }
            if (!simpleAll) break;
            faceLoops.Add(loopsForFace);
        }

        if (!simpleAll)
        {
            Debug.LogWarning($"[Stage8F] WARN_UNIFIED_BEVEL_LOOPFAIL {unityName} -> flat fallback");
            return BuildRawGlbMesh(rawMesh, unityName, false, true);
        }

        var minIncLen = new float[uPos.Count];
        for (int i = 0; i < minIncLen.Length; i++) minIncLen[i] = 1e6f;
        var isCrease = new HashSet<ulong>();
        var isOpenV = new HashSet<int>();
        var vertDomSurf = new int[uPos.Count];
        var vertBestNy = new float[uPos.Count];
        for (int i = 0; i < vertBestNy.Length; i++) vertBestNy[i] = 99f;

        for (int fid = 0; fid < faces.Count; fid++)
        {
            float fny = Mathf.Abs(faceN[fid].y);
            int fs = faceSurf[fid];
            var vVisits = new Dictionary<int, int>();
            foreach (var loop in faceLoops[fid])
            {
                foreach (int vc in loop)
                {
                    int c = vVisits.TryGetValue(vc, out int prev) ? prev + 1 : 1;
                    vVisits[vc] = c;
                    if (c > 1) isOpenV.Add(vc);
                    if (fny < vertBestNy[vc]) { vertBestNy[vc] = fny; vertDomSurf[vc] = fs; }
                }
            }
        }

        // Note topological winding: in Unity front face loop u->v keeps interior on Right = Cross(fn, dir).
        // Around a closed vertex vc, adjacent half-edge cycles alternate f0(u->v) and f1(v->u):
        // At u0: f0 exits (u0->v0) on one side of face f0 while f1 enters (v0->u0) on opposite side,
        // giving exact cyclic walk vc: f1 -> f0 at u0 and f0 -> f1 at v0.
        var vertNextFace = new Dictionary<int, Dictionary<int, int>>();
        var nonCreaseAdj = new Dictionary<int, List<(int f0, int f1, int ov)>>();
        // Pin bottom rim vertices so bottom ground skirts never bevel inward
        for (int vi = 0; vi < uPos.Count; vi++)
        {
            if (uPos[vi].y <= minY + 0.60f)
                isOpenV.Add(vi);
        }

        foreach (var kv in edgeFaces)
        {
            int ea = (int)(kv.Key >> 32), eb = (int)(kv.Key & 0xffffffff);
            float elen = Vector3.Distance(uPos[ea], uPos[eb]);
            minIncLen[ea] = Mathf.Min(minIncLen[ea], elen);
            minIncLen[eb] = Mathf.Min(minIncLen[eb], elen);
            var efs = kv.Value;
            if (efs.Count != 2 || efs[0].u == efs[1].u)
            {
                isOpenV.Add(ea);
                isOpenV.Add(eb);
            }
            else
            {
                int f0 = efs[0].fid, u0 = efs[0].u, v0 = efs[0].v;
                int f1 = efs[1].fid;
                if (!vertNextFace.TryGetValue(u0, out var mU)) { mU = new Dictionary<int, int>(); vertNextFace[u0] = mU; }
                mU[f1] = f0;
                if (!vertNextFace.TryGetValue(v0, out var mV)) { mV = new Dictionary<int, int>(); vertNextFace[v0] = mV; }
                mV[f0] = f1;
                if (Vector3.Dot(faceN[f0], faceN[f1]) < 0.945f)
                {
                    isCrease.Add(kv.Key);
                }
                else
                {
                    if (!nonCreaseAdj.TryGetValue(u0, out var ncU)) { ncU = new List<(int, int, int)>(2); nonCreaseAdj[u0] = ncU; }
                    ncU.Add((f0, f1, v0));
                    if (!nonCreaseAdj.TryGetValue(v0, out var ncV)) { ncV = new List<(int, int, int)>(2); nonCreaseAdj[v0] = ncV; }
                    ncV.Add((f0, f1, u0));
                }
            }
        }

        // Verify single closed cyclic ring around every non-open vertex
        for (int vc = 0; vc < uPos.Count; vc++)
        {
            if (isOpenV.Contains(vc)) continue;
            if (!vertNextFace.TryGetValue(vc, out var vmap) || vmap.Count < 3)
            {
                isOpenV.Add(vc);
                continue;
            }
            int sf = -1;
            foreach (int kF in vmap.Keys) { sf = kF; break; }
            int cf = sf, cnt = 0;
            for (int step = 0; step <= vmap.Count; step++)
            {
                cnt++;
                if (!vmap.TryGetValue(cf, out cf)) break;
                if (cf == sf) break;
            }
            if (cf != sf || cnt != vmap.Count)
                isOpenV.Add(vc);
        }

        var faceVertAlt = new Dictionary<ulong, float>();
        for (int fid = 0; fid < faces.Count; fid++)
        {
            foreach (int ti in faces[fid])
            {
                var t = tris[ti];
                float area2 = Vector3.Cross(uPos[t.b] - uPos[t.a], uPos[t.c] - uPos[t.a]).magnitude;
                if (area2 <= 1e-6f) continue;
                void RecAlt(int va, int vb, int vcOpp)
                {
                    float olen = Vector3.Distance(uPos[vb], uPos[vcOpp]);
                    if (olen > 1e-4f)
                    {
                        float alt = area2 / olen;
                        ulong fk = MakeDirKey(fid, va);
                        faceVertAlt[fk] = faceVertAlt.TryGetValue(fk, out float prev) ? Mathf.Min(prev, alt) : alt;
                    }
                }
                RecAlt(t.a, t.b, t.c); RecAlt(t.b, t.c, t.a); RecAlt(t.c, t.a, t.b);
            }
        }

        List<Vector3> interPos = null;
        List<Color> interCol = null;
        List<Vector2> interUv = null;
        List<float> interWear = null;
        List<float> interAo = null;
        List<(int a, int b, int c, int surf, float wear, float ao)> interTris = null;
        float maxShiftLocal = 0f;
        int totalBevelEdges = 0, terraceBevelEdges = 0, totalTruncCorners = 0;

        void RunBevelPass(HashSet<int> pinnedVerts)
        {
            var cornerMap = new Dictionary<ulong, Vector3>();
            maxShiftLocal = 0f;

            for (int fid = 0; fid < faces.Count; fid++)
            {
                Vector3 fn = faceN[fid];
                Vector3 refAx = Mathf.Abs(fn.y) < 0.92f ? Vector3.up : Vector3.right;
                Vector3 fu = Vector3.Cross(fn, refAx).normalized;
                Vector3 fv = Vector3.Cross(fn, fu).normalized;

                foreach (var loop in faceLoops[fid])
                {
                    int m = loop.Count;
                    for (int k = 0; k < m; k++)
                    {
                        int vp = loop[(k - 1 + m) % m];
                        int vc = loop[k];
                        int vn = loop[(k + 1) % m];
                        Vector3 shift = Vector3.zero;
                        if (!pinnedVerts.Contains(vc))
                        {
                            ulong eIn = MakeEdgeKey(vp, vc);
                            ulong eOut = MakeEdgeKey(vc, vn);
                            float dInLen = Vector3.Distance(uPos[vc], uPos[vp]);
                            float dOutLen = Vector3.Distance(uPos[vn], uPos[vc]);
                            float altLim = faceVertAlt.TryGetValue(MakeDirKey(fid, vc), out float al) ? al : 1e6f;
                            float vcLim = Mathf.Min(Mathf.Min(minIncLen[vc], minTriEdge[vc]), altLim);
                            float wIn = isCrease.Contains(eIn) ? Mathf.Min(dBase, Mathf.Min(0.32f * dInLen, 0.32f * vcLim)) : 0f;
                            float wOut = isCrease.Contains(eOut) ? Mathf.Min(dBase, Mathf.Min(0.32f * dOutLen, 0.32f * vcLim)) : 0f;

                            if (wIn > 0f || wOut > 0f)
                            {
                                Vector3 dir1 = (uPos[vc] - uPos[vp]).normalized;
                                Vector3 dir2 = (uPos[vn] - uPos[vc]).normalized;
                                Vector3 n1 = Vector3.Cross(fn, dir1).normalized;
                                Vector3 n2 = Vector3.Cross(fn, dir2).normalized;
                                Vector2 n1_2 = new Vector2(Vector3.Dot(n1, fu), Vector3.Dot(n1, fv));
                                Vector2 n2_2 = new Vector2(Vector3.Dot(n2, fu), Vector3.Dot(n2, fv));
                                float det = n1_2.x * n2_2.y - n1_2.y * n2_2.x;
                                if (Mathf.Abs(det) > 0.16f)
                                {
                                    float sx = (wIn * n2_2.y - wOut * n1_2.y) / det;
                                    float sy = (n1_2.x * wOut - n2_2.x * wIn) / det;
                                    shift = fu * sx + fv * sy;
                                }
                                else
                                {
                                    shift = (n1 * wIn + n2 * wOut) * 0.5f;
                                }
                                float maxS = Mathf.Min(0.34f * Mathf.Min(Mathf.Min(dInLen, dOutLen), vcLim), 0.34f * altLim);
                                if (shift.magnitude > maxS)
                                    shift = shift.normalized * maxS;
                                maxShiftLocal = Mathf.Max(maxShiftLocal, shift.magnitude);
                            }
                        }
                        cornerMap[MakeDirKey(fid, vc)] = uPos[vc] + shift;
                    }
                }
            }

            // Watertight Non-Crease Sector Unification: prevent diagonal T-junction slits across smooth edges
            foreach (var nkv in nonCreaseAdj)
            {
                int vc = nkv.Key;
                if (pinnedVerts.Contains(vc)) continue;
                var ncList = nkv.Value;
                var adjF = new Dictionary<int, HashSet<int>>();
                var edgeOf = new Dictionary<ulong, int>();
                foreach (var item in ncList)
                {
                    if (!adjF.TryGetValue(item.f0, out var s0)) { s0 = new HashSet<int>(); adjF[item.f0] = s0; }
                    s0.Add(item.f1);
                    if (!adjF.TryGetValue(item.f1, out var s1)) { s1 = new HashSet<int>(); adjF[item.f1] = s1; }
                    s1.Add(item.f0);
                    edgeOf[MakeDirKey(item.f0, item.f1)] = item.ov;
                    edgeOf[MakeDirKey(item.f1, item.f0)] = item.ov;
                }
                var visited = new HashSet<int>();
                foreach (int fStart in adjF.Keys)
                {
                    if (visited.Contains(fStart)) continue;
                    var comp = new List<int>();
                    var st = new Stack<int>();
                    st.Push(fStart);
                    visited.Add(fStart);
                    while (st.Count > 0)
                    {
                        int cf = st.Pop();
                        comp.Add(cf);
                        foreach (int nb in adjF[cf])
                        {
                            if (!visited.Contains(nb)) { visited.Add(nb); st.Push(nb); }
                        }
                    }
                    if (comp.Count == 2)
                    {
                        int f0 = comp[0], f1 = comp[1];
                        int ov = edgeOf[MakeDirKey(f0, f1)];
                        Vector3 edir = (uPos[ov] - uPos[vc]).normalized;
                        Vector3 p0 = cornerMap.TryGetValue(MakeDirKey(f0, vc), out var cp0) ? cp0 : uPos[vc];
                        Vector3 p1 = cornerMap.TryGetValue(MakeDirKey(f1, vc), out var cp1) ? cp1 : uPos[vc];
                        float t0 = Vector3.Dot(p0 - uPos[vc], edir);
                        float t1 = Vector3.Dot(p1 - uPos[vc], edir);
                        Vector3 sharedPt = uPos[vc] + edir * Mathf.Max(0f, Mathf.Min(t0, t1));
                        cornerMap[MakeDirKey(f0, vc)] = sharedPt;
                        cornerMap[MakeDirKey(f1, vc)] = sharedPt;
                    }
                    else
                    {
                        foreach (int cf in comp)
                            cornerMap[MakeDirKey(cf, vc)] = uPos[vc];
                    }
                }
            }

            interPos = new List<Vector3>();
            interCol = new List<Color>();
            interUv = new List<Vector2>();
            interWear = new List<float>();
            interAo = new List<float>();
            interTris = new List<(int a, int b, int c, int surf, float wear, float ao)>();

            void PushTriOriented(
                Vector3 p0, Vector3 p1, Vector3 p2,
                Color c0, Color c1, Color c2,
                Vector2 uv0, Vector2 uv1, Vector2 uv2,
                Vector3 expectedN, int surf, float wear, float ao)
            {
                if ((p1 - p0).sqrMagnitude < 1e-12f || (p2 - p1).sqrMagnitude < 1e-12f || (p0 - p2).sqrMagnitude < 1e-12f) return;
                Vector3 fn = Vector3.Cross(p1 - p0, p2 - p0);
                if (Vector3.Dot(fn, expectedN) < 0f)
                {
                    var tp = p1; p1 = p2; p2 = tp;
                    var tc = c1; c1 = c2; c2 = tc;
                    var tu = uv1; uv1 = uv2; uv2 = tu;
                }
                int i0 = interPos.Count;
                interPos.Add(p0); interPos.Add(p1); interPos.Add(p2);
                interCol.Add(c0); interCol.Add(c1); interCol.Add(c2);
                interUv.Add(uv0); interUv.Add(uv1); interUv.Add(uv2);
                interWear.Add(wear); interWear.Add(wear); interWear.Add(wear);
                interAo.Add(ao); interAo.Add(ao); interAo.Add(ao);
                interTris.Add((i0, i0 + 1, i0 + 2, surf, wear, ao));
            }

            totalBevelEdges = 0; terraceBevelEdges = 0; totalTruncCorners = 0;

            for (int fid = 0; fid < faces.Count; fid++)
            {
                Vector3 fn = faceN[fid];
                int fs = faceSurf[fid];
                foreach (int ti in faces[fid])
                {
                    var t = tris[ti];
                    Vector3 p0 = cornerMap.TryGetValue(MakeDirKey(fid, t.a), out var q0) ? q0 : uPos[t.a];
                    Vector3 p1 = cornerMap.TryGetValue(MakeDirKey(fid, t.b), out var q1) ? q1 : uPos[t.b];
                    Vector3 p2 = cornerMap.TryGetValue(MakeDirKey(fid, t.c), out var q2) ? q2 : uPos[t.c];
                    float avgH = Mathf.Clamp01(((p0.y + p1.y + p2.y) / 3f - minY) / heightSpan);
                    PushTriOriented(p0, p1, p2, uCol[t.a], uCol[t.b], uCol[t.c], uUv[t.a], uUv[t.b], uUv[t.c], fn, fs,
                        fn.y > 0.72f ? 0.32f : 0.14f, (1f - avgH) * 0.28f);
                }
            }

            foreach (var kv in edgeFaces)
            {
                var efs = kv.Value;
                if (efs.Count != 2 || efs[0].u == efs[1].u) continue;
                int f0 = efs[0].fid, u = efs[0].u, v = efs[0].v;
                int f1 = efs[1].fid;
                Vector3 p0u = cornerMap.TryGetValue(MakeDirKey(f0, u), out var a0u) ? a0u : uPos[u];
                Vector3 p0v = cornerMap.TryGetValue(MakeDirKey(f0, v), out var a0v) ? a0v : uPos[v];
                Vector3 p1u = cornerMap.TryGetValue(MakeDirKey(f1, u), out var a1u) ? a1u : uPos[u];
                Vector3 p1v = cornerMap.TryGetValue(MakeDirKey(f1, v), out var a1v) ? a1v : uPos[v];
                if ((p0u - p1u).sqrMagnitude < 1e-12f && (p0v - p1v).sqrMagnitude < 1e-12f) continue;

                if (isCrease.Contains(kv.Key))
                {
                    totalBevelEdges++;
                    if (Mathf.Abs(faceN[f0].y - faceN[f1].y) > 0.45f) terraceBevelEdges++;
                }
                int wallS = Mathf.Abs(faceN[f0].y) < Mathf.Abs(faceN[f1].y) ? faceSurf[f0] : faceSurf[f1];
                Vector3 expectedN = (faceN[f0] + faceN[f1]).sqrMagnitude > 1e-6f ? (faceN[f0] + faceN[f1]).normalized : uNrm[u];
                PushTriOriented(p0v, p0u, p1u, uCol[v], uCol[u], uCol[u], uUv[v], uUv[u], uUv[u], expectedN, wallS, 0.86f, 0.12f);
                PushTriOriented(p0v, p1u, p1v, uCol[v], uCol[u], uCol[v], uUv[v], uUv[u], uUv[v], expectedN, wallS, 0.86f, 0.12f);
            }

            for (int vc = 0; vc < uPos.Count; vc++)
            {
                if (pinnedVerts.Contains(vc) || !vertNextFace.TryGetValue(vc, out var vmapF)) continue;
                if (vmapF.Count < 3) continue;
                int startF = -1;
                foreach (int kF in vmapF.Keys) { startF = kF; break; }
                int curF = startF;
                var cycPts = new List<Vector3>();
                bool closed = false;
                for (int step = 0; step <= vmapF.Count; step++)
                {
                    Vector3 pt = cornerMap.TryGetValue(MakeDirKey(curF, vc), out var cp) ? cp : uPos[vc];
                    if (cycPts.Count == 0 || (cycPts[cycPts.Count - 1] - pt).sqrMagnitude >= 1e-12f)
                        cycPts.Add(pt);
                    if (!vmapF.TryGetValue(curF, out int nxtF)) break;
                    curF = nxtF;
                    if (curF == startF) { closed = true; break; }
                }
                if (cycPts.Count >= 2 && (cycPts[cycPts.Count - 1] - cycPts[0]).sqrMagnitude < 1e-12f)
                    cycPts.RemoveAt(cycPts.Count - 1);
                if (!closed || cycPts.Count < 3) continue;

                totalTruncCorners++;
                int cs = vertDomSurf[vc];
                Vector3 expN = uNrm[vc];
                if (cycPts.Count == 3)
                {
                    PushTriOriented(cycPts[0], cycPts[1], cycPts[2], uCol[vc], uCol[vc], uCol[vc], uUv[vc], uUv[vc], uUv[vc], expN, cs, 0.90f, 0.10f);
                }
                else
                {
                    Vector3 center = Vector3.zero;
                    for (int k = 0; k < cycPts.Count; k++) center += cycPts[k];
                    center /= cycPts.Count;
                    for (int k = 0; k < cycPts.Count; k++)
                        PushTriOriented(center, cycPts[k], cycPts[(k + 1) % cycPts.Count], uCol[vc], uCol[vc], uCol[vc], uUv[vc], uUv[vc], uUv[vc], expN, cs, 0.90f, 0.10f);
                }
            }
        }

        RunBevelPass(isOpenV);
        var badPts = new List<Vector3>();
        int openEdges = AuditRockOpenEdges(interPos, interTris, 0.002f, badPts, out int nmEdges);
        if (openEdges > 0)
        {
            for (int vi = 0; vi < uPos.Count; vi++)
            {
                Vector3 up = uPos[vi];
                for (int bi = 0; bi < badPts.Count; bi++)
                {
                    if ((up - badPts[bi]).sqrMagnitude <= 0.0004f) // within 0.02 m
                    {
                        isOpenV.Add(vi);
                        break;
                    }
                }
            }
            RunBevelPass(isOpenV);
            openEdges = AuditRockOpenEdges(interPos, interTris, 0.002f, badPts, out nmEdges);
        }
        if (openEdges > 0)
        {
            Debug.LogWarning($"[Stage8F] WARN_ROCK_BEVEL_OPEN_EDGES {unityName} open_edges={openEdges} -> raw closed mesh fallback");
            return BuildRawGlbMesh(rawMesh, unityName, false, true);
        }

        if (unityName.Contains("Mesa_Right") || unityName.Contains("Mesa_Left") || unityName.Contains("Mesa_MidBack") ||
            unityName.Contains("Rock_FgRight") || unityName.Contains("Boulder_LakeIslet") || unityName.Contains("Butte_"))
        {
            Debug.Log($"[Stage8F] ROCK_WATERTIGHT {unityName} edges={totalBevelEdges} terrace_edges={terraceBevelEdges} corners={totalTruncCorners} open_edges={openEdges} non_manifold={nmEdges} max_shift={maxShiftLocal * wscale:0.##}m");
        }

        // Convert to flat Unity Mesh helper
        Mesh CommitRockParts(List<Vector3> rPos, List<Color> rCol, List<Vector2> rUv, List<float> rWear, List<float> rAo,
            List<(int a, int b, int c, int surf)> rTris, string meshName)
        {
            var finalTris = new List<int>[surfCount];
            for (int s = 0; s < surfCount; s++) finalTris[s] = new List<int>();
            var fPos = new List<Vector3>(rTris.Count * 3);
            var fNrm = new List<Vector3>(rTris.Count * 3);
            var fCol = new List<Color>(rTris.Count * 3);
            var fUv0 = new List<Vector2>(rTris.Count * 3);
            var fUv1 = new List<Vector4>(rTris.Count * 3);

            foreach (var tr in rTris)
            {
                Vector3 p0 = rPos[tr.a], p1 = rPos[tr.b], p2 = rPos[tr.c];
                Vector3 fn = Vector3.Cross(p1 - p0, p2 - p0);
                if (fn.sqrMagnitude < 1e-12f) continue;
                fn.Normalize();
                float h0 = Mathf.Clamp01((p0.y - minY) / heightSpan);
                float h1 = Mathf.Clamp01((p1.y - minY) / heightSpan);
                float h2 = Mathf.Clamp01((p2.y - minY) / heightSpan);
                int o = fPos.Count;
                fPos.Add(p0); fPos.Add(p1); fPos.Add(p2);
                fNrm.Add(fn); fNrm.Add(fn); fNrm.Add(fn);
                fCol.Add(rCol[tr.a]); fCol.Add(rCol[tr.b]); fCol.Add(rCol[tr.c]);
                fUv0.Add(rUv[tr.a]); fUv0.Add(rUv[tr.b]); fUv0.Add(rUv[tr.c]);
                fUv1.Add(new Vector4(rWear[tr.a], rAo[tr.a], h0, rockSeed));
                fUv1.Add(new Vector4(rWear[tr.b], rAo[tr.b], h1, rockSeed));
                fUv1.Add(new Vector4(rWear[tr.c], rAo[tr.c], h2, rockSeed));
                int sm = Mathf.Clamp(tr.surf, 0, surfCount - 1);
                finalTris[sm].Add(o); finalTris[sm].Add(o + 1); finalTris[sm].Add(o + 2);
            }
            var mesh = new Mesh { name = meshName };
            if (fPos.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(fPos);
            mesh.SetNormals(fNrm);
            mesh.SetColors(fCol);
            mesh.SetUVs(0, fUv0);
            mesh.SetUVs(1, fUv1);
            mesh.subMeshCount = surfCount;
            for (int s = 0; s < surfCount; s++) mesh.SetTriangles(finalTris[s], s);
            mesh.RecalculateBounds();
            return mesh;
        }

        // Optional Post-Chamfer Sculpted 3D Mesa Summit Relief + Rainwater Basins (COLOR.b)
        if (applyTopRelief && minExt >= 7.0f)
        {
            return SculptMesaTopReliefAndBasins(
                interPos, interCol, interUv, interWear, interAo, interTris,
                minY, bSize.y, minExt, wscale, worldOrigin, rockSeed, unityName, CommitRockParts);
        }

        var rawTriList = new List<(int a, int b, int c, int surf)>(interTris.Count);
        foreach (var t in interTris)
        {
            // Zero out any stray Part A GLB blue channel if non-basin rock
            rawTriList.Add((t.a, t.b, t.c, t.surf));
        }
        return CommitRockParts(interPos, interCol, interUv, interWear, interAo, rawTriList, unityName);
    }

    static Mesh SculptMesaTopReliefAndBasins(
        List<Vector3> srcPos, List<Color> srcCol, List<Vector2> srcUv, List<float> srcWear, List<float> srcAo,
        List<(int a, int b, int c, int surf, float wear, float ao)> srcTris,
        float minY, float sizeY, float minExt, float wscale, Vector3 worldOrigin, float rockSeed, string unityName,
        Func<List<Vector3>, List<Color>, List<Vector2>, List<float>, List<float>, List<(int, int, int, int)>, string, Mesh> commitFn)
    {
        float yCutoff = minY + sizeY * 0.45f;
        var pos = new List<Vector3>();
        var col = new List<Color>();
        var uv = new List<Vector2>();
        var wear = new List<float>();
        var ao = new List<float>();
        var vmap = new Dictionary<long, int>();

        int AddV(Vector3 vp, Color c, Vector2 uvV, float w, float aVal)
        {
            int ix = Mathf.RoundToInt(vp.x * 10000f);
            int iy = Mathf.RoundToInt(vp.y * 10000f);
            int iz = Mathf.RoundToInt(vp.z * 10000f);
            long k = CellKey3(ix, iy, iz);
            if (vmap.TryGetValue(k, out int existing) && (pos[existing] - vp).sqrMagnitude < 1e-7f)
                return existing;
            int nid = pos.Count;
            pos.Add(vp); col.Add(c); uv.Add(uvV); wear.Add(w); ao.Add(aVal);
            vmap[k] = nid;
            return nid;
        }

        var tris = new List<RockTri>();
        int topCnt = 0;
        foreach (var t in srcTris)
        {
            int a = AddV(srcPos[t.a], srcCol[t.a], srcUv[t.a], srcWear[t.a], srcAo[t.a]);
            int b = AddV(srcPos[t.b], srcCol[t.b], srcUv[t.b], srcWear[t.b], srcAo[t.b]);
            int c = AddV(srcPos[t.c], srcCol[t.c], srcUv[t.c], srcWear[t.c], srcAo[t.c]);
            if (a == b || b == c || c == a) continue;
            Vector3 fn = Vector3.Cross(pos[b] - pos[a], pos[c] - pos[a]);
            if (fn.sqrMagnitude < 1e-10f) continue;
            fn.Normalize();
            float centY = (pos[a].y + pos[b].y + pos[c].y) * 0.333333f;
            int tCls = 0;
            if (fn.y > 0.90f && centY > yCutoff) { tCls = 2; topCnt++; }
            else if (fn.y >= 0.35f && fn.y <= 0.90f) tCls = 1;
            tris.Add(new RockTri { a = a, b = b, c = c, surf = t.surf, cls = tCls });
        }

        if (topCnt >= 4)
        {
            float maxEdge = (minExt >= 18.0f ? 7.6f : 3.4f) / wscale;
            var splitEdges = new Dictionary<ulong, int>();
            int GetMid(int ia, int ib)
            {
                ulong k = MakeEdgeKey(ia, ib);
                if (splitEdges.TryGetValue(k, out int nid)) return nid;
                nid = pos.Count;
                pos.Add((pos[ia] + pos[ib]) * 0.5f);
                col.Add(Color.Lerp(col[ia], col[ib], 0.5f));
                uv.Add((uv[ia] + uv[ib]) * 0.5f);
                wear.Add((wear[ia] + wear[ib]) * 0.5f);
                ao.Add((ao[ia] + ao[ib]) * 0.5f);
                splitEdges[k] = nid;
                return nid;
            }
            for (int ti = 0; ti < tris.Count; ti++)
            {
                if (tris[ti].cls != 2) continue;
                var t = tris[ti];
                if (Vector3.Distance(pos[t.a], pos[t.b]) > maxEdge) GetMid(t.a, t.b);
                if (Vector3.Distance(pos[t.b], pos[t.c]) > maxEdge) GetMid(t.b, t.c);
                if (Vector3.Distance(pos[t.c], pos[t.a]) > maxEdge) GetMid(t.c, t.a);
            }
            if (splitEdges.Count > 0)
            {
                var newTris = new List<RockTri>(tris.Count * 2);
                foreach (var tr0 in tris)
                {
                    int a = tr0.a, b = tr0.b, c = tr0.c;
                    bool sab = splitEdges.ContainsKey(MakeEdgeKey(a, b));
                    bool sbc = splitEdges.ContainsKey(MakeEdgeKey(b, c));
                    bool sca = splitEdges.ContainsKey(MakeEdgeKey(c, a));
                    int cnt = (sab ? 1 : 0) + (sbc ? 1 : 0) + (sca ? 1 : 0);
                    if (cnt == 0) newTris.Add(tr0);
                    else if (cnt == 3)
                    {
                        int mab = splitEdges[MakeEdgeKey(a, b)], mbc = splitEdges[MakeEdgeKey(b, c)], mca = splitEdges[MakeEdgeKey(c, a)];
                        newTris.Add(new RockTri { a = a, b = mab, c = mca, surf = tr0.surf, cls = tr0.cls });
                        newTris.Add(new RockTri { a = mab, b = b, c = mbc, surf = tr0.surf, cls = tr0.cls });
                        newTris.Add(new RockTri { a = mca, b = mbc, c = c, surf = tr0.surf, cls = tr0.cls });
                        newTris.Add(new RockTri { a = mab, b = mbc, c = mca, surf = tr0.surf, cls = tr0.cls });
                    }
                    else if (cnt == 2)
                    {
                        if (!sab) { int tmp = a; a = c; c = b; b = tmp; }
                        else if (!sca) { int tmp = a; a = b; b = c; c = tmp; }
                        int m1 = splitEdges[MakeEdgeKey(a, b)], m2 = splitEdges[MakeEdgeKey(c, a)];
                        newTris.Add(new RockTri { a = a, b = m1, c = m2, surf = tr0.surf, cls = tr0.cls });
                        newTris.Add(new RockTri { a = m1, b = b, c = c, surf = tr0.surf, cls = tr0.cls });
                        newTris.Add(new RockTri { a = m1, b = c, c = m2, surf = tr0.surf, cls = tr0.cls });
                    }
                    else
                    {
                        if (sbc) { int tmp = a; a = b; b = c; c = tmp; }
                        else if (sca) { int tmp = a; a = c; c = b; b = tmp; }
                        int ms = splitEdges[MakeEdgeKey(a, b)];
                        newTris.Add(new RockTri { a = a, b = ms, c = c, surf = tr0.surf, cls = tr0.cls });
                        newTris.Add(new RockTri { a = ms, b = b, c = c, surf = tr0.surf, cls = tr0.cls });
                    }
                }
                tris = newTris;
            }

            var hop = new int[pos.Count];
            var isTopV = new bool[pos.Count];
            for (int i = 0; i < hop.Length; i++) hop[i] = 99;
            foreach (var t in tris)
            {
                if (t.cls == 2) { isTopV[t.a] = true; isTopV[t.b] = true; isTopV[t.c] = true; }
                else if (t.cls == 0) { hop[t.a] = 0; hop[t.b] = 0; hop[t.c] = 0; }
            }
            for (int iter = 0; iter < 3; iter++)
            {
                foreach (var t in tris)
                {
                    if (hop[t.a] + 1 < hop[t.b]) hop[t.b] = hop[t.a] + 1;
                    if (hop[t.b] + 1 < hop[t.a]) hop[t.a] = hop[t.b] + 1;
                    if (hop[t.b] + 1 < hop[t.c]) hop[t.c] = hop[t.b] + 1;
                    if (hop[t.c] + 1 < hop[t.b]) hop[t.b] = hop[t.c] + 1;
                    if (hop[t.c] + 1 < hop[t.a]) hop[t.a] = hop[t.c] + 1;
                    if (hop[t.a] + 1 < hop[t.c]) hop[t.c] = hop[t.a] + 1;
                }
            }

            float hScaleCap = Mathf.Min(sizeY * wscale / 22.0f, 1.0f);
            float domeAmp = (minExt >= 18.0f ? Mathf.Clamp(0.28f * Mathf.Max(hScaleCap, 0.55f), 0.15f, 0.30f) : 0.10f) / wscale;
            float gullyAmp = (minExt >= 18.0f ? Mathf.Clamp(0.24f * Mathf.Max(hScaleCap, 0.58f), 0.12f, 0.26f) : 0.08f) / wscale;
            float microAmp = (minExt >= 18.0f ? Mathf.Clamp(0.04f * Mathf.Max(hScaleCap, 0.55f), 0.02f, 0.05f) : 0.02f) / wscale;

            var dyArr = new float[pos.Count];
            var gullyArr = new float[pos.Count];
            for (int vi = 0; vi < pos.Count; vi++)
            {
                if (!isTopV[vi]) continue;
                int h = hop[vi];
                float wRelief = h == 0 ? 0f : (h == 1 ? 0.28f : (h == 2 ? 0.85f : 1.0f));
                if (wRelief <= 0f) continue;
                float wx = worldOrigin.x + pos[vi].x * wscale;
                float wz = worldOrigin.z + pos[vi].z * wscale;
                float dv = Stage8FTerrainAndScatter.SignedFbm(wx * 0.045f, wz * 0.045f, 2, 91011);
                float gvRaw = Stage8FTerrainAndScatter.SignedFbm(wx * 0.082f, wz * 0.082f, 2, 91037);
                float gv = Mathf.Pow(Mathf.Clamp01(1.0f - Mathf.Abs(gvRaw) * 2.45f), 2.2f);
                float mv = Stage8FTerrainAndScatter.SignedFbm(wx * 0.165f, wz * 0.165f, 1, 91079);
                float dy = (dv * domeAmp + mv * microAmp - gv * gullyAmp) * wRelief;
                var p = pos[vi]; p.y += dy; pos[vi] = p;
                dyArr[vi] = dy;
                gullyArr[vi] = gv * wRelief;
            }

            var nbSum = new float[pos.Count];
            var nbCnt = new int[pos.Count];
            foreach (var t in tris)
            {
                if (t.cls != 2) continue;
                nbSum[t.a] += pos[t.b].y + pos[t.c].y; nbCnt[t.a] += 2;
                nbSum[t.b] += pos[t.a].y + pos[t.c].y; nbCnt[t.b] += 2;
                nbSum[t.c] += pos[t.a].y + pos[t.b].y; nbCnt[t.c] += 2;
            }
            for (int vi = 0; vi < pos.Count; vi++)
            {
                Color c = col[vi];
                if (isTopV[vi] && hop[vi] >= 1 && nbCnt[vi] > 0)
                {
                    float lap = (nbSum[vi] / nbCnt[vi]) - pos[vi].y;
                    float depBelow = SmoothStep(0.02f / wscale, 0.28f / wscale, -dyArr[vi]);
                    float concScore = SmoothStep(0.01f / wscale, 0.18f / wscale, lap);
                    float interiorMask = hop[vi] <= 1 ? 0f : 1f;
                    c.b = Mathf.Clamp01((depBelow * 0.42f + concScore * 0.38f + gullyArr[vi] * 0.48f) * interiorMask);
                }
                else c.b = 0f;
                col[vi] = c;
            }
        }

        var outTris = new List<(int a, int b, int c, int surf)>(tris.Count);
        foreach (var t in tris) outTris.Add((t.a, t.b, t.c, t.surf));
        return commitFn(pos, col, uv, wear, ao, outTris, unityName);
    }

    static float SmoothStep(float e0, float e1, float x)
    {
        float d = e1 - e0;
        if (Mathf.Abs(d) < 1e-6f) return x >= e1 ? 1f : 0f;
        float t = Mathf.Clamp01((x - e0) / d);
        return t * t * (3f - 2f * t);
    }

    struct BarkV
    {
        public Vector3 p, n;
        public Color c;
        public Vector2 uv;
    }

    public static Mesh BuildTreeMeshWithRootFlare(Stage8FGlbData.MeshData rawMesh, string unityName)
    {
        float minY = float.MaxValue, maxY = float.MinValue;
        foreach (var pr in rawMesh.primitives)
            foreach (var v in pr.positions)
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

            Vector3 center = Vector3.zero;
            for (int i = 0; i < prim.positions.Length; i++) center += prim.positions[i];
            if (prim.positions.Length > 0) center /= prim.positions.Length;
            float maxR = 0.01f;
            for (int i = 0; i < prim.positions.Length; i++)
                maxR = Mathf.Max(maxR, (prim.positions[i] - center).magnitude);

            var pVerts = new List<BarkV>(prim.positions.Length);
            for (int i = 0; i < prim.positions.Length; i++)
            {
                pVerts.Add(new BarkV
                {
                    p = prim.positions[i],
                    n = (prim.normals != null && i < prim.normals.Length) ? prim.normals[i] : Vector3.up,
                    c = prim.hasColor0 ? prim.color0[i] : Color.white,
                    uv = (prim.uv0 != null && i < prim.uv0.Length) ? prim.uv0[i] : Vector2.zero
                });
            }
            var pIdx = new List<int>(prim.indices);

            if (isBark)
            {
                // Slice bark cylinder transversely at y = minY + 0.55 & minY + 1.05 so root buttress curves cleanly above ground!
                foreach (float cutY in new[] { minY + 0.55f, minY + 1.05f })
                {
                    var cutMap = new Dictionary<ulong, int>();
                    var nextIdx = new List<int>(pIdx.Count * 2);
                    int CutEdge(int a, int b)
                    {
                        ulong ek = MakeEdgeKey(a, b);
                        if (cutMap.TryGetValue(ek, out int id)) return id;
                        float t = Mathf.Clamp01((cutY - pVerts[a].p.y) / (pVerts[b].p.y - pVerts[a].p.y));
                        var vNew = new BarkV
                        {
                            p = Vector3.Lerp(pVerts[a].p, pVerts[b].p, t),
                            n = Vector3.Lerp(pVerts[a].n, pVerts[b].n, t).normalized,
                            c = Color.Lerp(pVerts[a].c, pVerts[b].c, t),
                            uv = Vector2.Lerp(pVerts[a].uv, pVerts[b].uv, t)
                        };
                        id = pVerts.Count;
                        pVerts.Add(vNew);
                        cutMap[ek] = id;
                        return id;
                    }
                    for (int t = 0; t + 2 < pIdx.Count; t += 3)
                    {
                        int[] vs = { pIdx[t], pIdx[t + 1], pIdx[t + 2] };
                        bool[] above = { pVerts[vs[0]].p.y > cutY + 1e-4f, pVerts[vs[1]].p.y > cutY + 1e-4f, pVerts[vs[2]].p.y > cutY + 1e-4f };
                        int abCnt = (above[0] ? 1 : 0) + (above[1] ? 1 : 0) + (above[2] ? 1 : 0);
                        if (abCnt == 0 || abCnt == 3)
                        {
                            nextIdx.Add(vs[0]); nextIdx.Add(vs[1]); nextIdx.Add(vs[2]);
                            continue;
                        }
                        // Rotate so lone vertex is vs[0]
                        bool loneAbove = (abCnt == 1);
                        int rot = (above[0] == loneAbove) ? 0 : ((above[1] == loneAbove) ? 1 : 2);
                        int v0 = vs[rot], v1 = vs[(rot + 1) % 3], v2 = vs[(rot + 2) % 3];
                        int m01 = CutEdge(v0, v1), m02 = CutEdge(v0, v2);
                        nextIdx.Add(v0); nextIdx.Add(m01); nextIdx.Add(m02);
                        nextIdx.Add(m01); nextIdx.Add(v1); nextIdx.Add(v2);
                        nextIdx.Add(m01); nextIdx.Add(v2); nextIdx.Add(m02);
                    }
                    pIdx = nextIdx;
                }
            }

            // Compute axis center near root zone
            float lowX = 0f, lowZ = 0f;
            int lowCnt = 0;
            for (int i = 0; i < pVerts.Count; i++)
            {
                var p = pVerts[i].p;
                if (p.y < minY + 1.25f && new Vector2(p.x, p.z).magnitude < 1.2f) { lowX += p.x; lowZ += p.z; lowCnt++; }
            }
            float axisX = lowX / Mathf.Max(lowCnt, 1), axisZ = lowZ / Mathf.Max(lowCnt, 1);

            int baseV = outPos.Count;
            for (int i = 0; i < pVerts.Count; i++)
            {
                Vector3 p = pVerts[i].p;
                Vector3 n = pVerts[i].n;
                float hn = Mathf.Clamp01((p.y - minY) / hSpan);
                Vector2 rXz = new Vector2(p.x - axisX, p.z - axisZ);

                if (isBark || (p.y < minY + 1.35f && rXz.magnitude < 1.05f))
                {
                    float tRoot = Mathf.Clamp01(1.0f - (p.y - minY) / 1.25f);
                    if (tRoot > 0f)
                    {
                        float ang = Mathf.Atan2(rXz.y, rXz.x);
                        float lobe = 0.5f + 0.5f * (Mathf.Cos(5.0f * ang + 0.7f) * 0.65f + Mathf.Sin(3.0f * ang - 1.1f) * 0.35f);
                        float flare = 1.0f + Mathf.Pow(tRoot, 1.75f) * (0.48f + 0.44f * lobe);
                        p.x = axisX + rXz.x * flare;
                        p.z = axisZ + rXz.y * flare;
                        p.y -= 0.18f * Mathf.Pow(tRoot, 2.0f);
                    }
                    if (p.y <= minY + 0.08f) p.y -= 0.16f;
                }

                Vector3 rel = p - center;
                float rNorm = Mathf.Clamp01(rel.magnitude / maxR);
                float crownAo = isBark
                    ? Mathf.Lerp(0.68f, 1.0f, hn)
                    : Mathf.Clamp01(0.62f + 0.25f * rNorm + 0.22f * Mathf.Clamp01(n.y * 0.5f + 0.5f));
                outPos.Add(p);
                outNorm.Add(n);
                outCol.Add(pVerts[i].c);
                outUv0.Add(pVerts[i].uv);
                outUv1.Add(new Vector4(hn, rNorm, crownAo, isBark ? 0f : 1f));
            }
            int[] idxArr = new int[pIdx.Count];
            for (int t = 0; t < idxArr.Length; t++) idxArr[t] = baseV + pIdx[t];
            subTris.Add(idxArr);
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
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    public static Mesh BuildMergedStressTankMesh(Stage8FGlbData tankRaw)
    {
        string[] matOrder = { "Mat_Tank_ArmorOlive", "Mat_Tank_DarkMetal", "Mat_Tank_Headlight", "Mat_Tank_Tracks" };
        var pos = new List<Vector3>();
        var norm = new List<Vector3>();
        var col = new List<Color>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector4>();
        var subTris = new List<int>[matOrder.Length];
        for (int i = 0; i < subTris.Length; i++) subTris[i] = new List<int>();

        var nodeWorld = new Matrix4x4[tankRaw.nodes.Count];
        for (int i = 0; i < tankRaw.nodes.Count; i++) nodeWorld[i] = Matrix4x4.identity;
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

    public static Mesh BuildTerrainConformingRoadMesh(
        Stage8FGlbData.MeshData rawRoad,
        Stage8FTerrainAndScatter.SpatialTriGridXZ terrainSampler,
        Stage8FTerrainAndScatter.SpatialTriGridXZ trackTriGrid = null)
    {
        // Keep Part A GLB road heights intact (fixing -Y open-sheet winding only) while:
        // 1) depressing interior T-junction crossing curbs slightly below asphalt so no raised curb ridge crosses junctions;
        // 2) extruding an under-curb lip + -0.50m vertical apron on Mat_RoadTrack open boundaries to eliminate orange slits between asphalt and curb;
        // 3) extruding a -0.85m vertical foundation skirt on outer Mat_RoadCurb open boundaries so curbs never hover above terrain drifts.
        var mesh = BuildRawGlbMesh(rawRoad, "Road_Network_Fixed", fixOpenSheetWinding: true, flatFacet: false);
        var verts = new List<Vector3>();
        var norms = new List<Vector3>();
        var cols = new List<Color>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector4>();
        mesh.GetVertices(verts);
        mesh.GetNormals(norms);
        mesh.GetColors(cols);
        mesh.GetUVs(0, uv0);
        mesh.GetUVs(1, uv1);
        while (norms.Count < verts.Count) norms.Add(Vector3.up);
        while (cols.Count < verts.Count) cols.Add(Color.white);
        while (uv0.Count < verts.Count) uv0.Add(Vector2.zero);
        while (uv1.Count < verts.Count) uv1.Add(Vector4.zero);

        int curbSub = -1;
        int trackSub = 0;
        for (int pi = 0; pi < rawRoad.primitives.Count; pi++)
        {
            if (rawRoad.primitives[pi].materialName.Contains("Curb")) curbSub = pi;
            else if (rawRoad.primitives[pi].materialName.Contains("Track")) trackSub = pi;
        }

        var interiorFlag = new Dictionary<int, float>();
        if (trackTriGrid != null && curbSub >= 0 && curbSub < mesh.subMeshCount)
        {
            var curbVerts = new HashSet<int>(mesh.GetTriangles(curbSub));
            float[] probeRadii = { 0.45f, 0.95f, 1.55f, 2.25f, 3.00f };
            const int dirCount = 16;
            var dirX = new float[dirCount];
            var dirZ = new float[dirCount];
            for (int d = 0; d < dirCount; d++)
            {
                float a = (Mathf.PI * 2f) * d / dirCount;
                dirX[d] = Mathf.Cos(a);
                dirZ[d] = Mathf.Sin(a);
            }

            foreach (int vi in curbVerts)
            {
                Color initC = cols[vi];
                initC.a = 1f;
                cols[vi] = initC;
            }
            foreach (int vi in curbVerts)
            {
                Vector3 p = verts[vi];
                bool directHit = trackTriGrid.SampleHeight(p.x, p.z, out float directTy, out _);
                var hitDir = new bool[dirCount];
                float sumTy = directHit ? directTy : 0f;
                int cntTy = directHit ? 1 : 0;

                for (int d = 0; d < dirCount; d++)
                {
                    foreach (float r in probeRadii)
                    {
                        if (trackTriGrid.SampleHeight(p.x + dirX[d] * r, p.z + dirZ[d] * r, out float ty, out _))
                        {
                            hitDir[d] = true;
                            sumTy += ty;
                            cntTy++;
                            break;
                        }
                    }
                }

                int hitCnt = 0;
                for (int d = 0; d < dirCount; d++)
                {
                    if (hitDir[d]) hitCnt++;
                }
                int maxGap = 0;
                for (int s = 0; s < dirCount; s++)
                {
                    int g = 0;
                    while (g < dirCount && !hitDir[(s + g) % dirCount]) g++;
                    if (g > maxGap) maxGap = g;
                }

                bool isInteriorJunction = (hitCnt >= 13 && maxGap <= 2) || (directHit && hitCnt >= 12 && maxGap <= 4);
                if (isInteriorJunction && cntTy > 0)
                    interiorFlag[vi] = sumTy / cntTy;
            }

            foreach (var kv in interiorFlag)
            {
                int vi = kv.Key;
                Vector3 p = verts[vi];
                p.y = Mathf.Min(p.y, kv.Value - 0.015f);
                verts[vi] = p;
                Color c = cols[vi];
                c.a = 0f;
                cols[vi] = c;
            }
        }

        // Spatial 1mm vertex weld key so split-normal seam edges are never mistaken for open boundaries
        long WeldKey(Vector3 p)
        {
            int ix = Mathf.RoundToInt(p.x * 1000f);
            int iy = Mathf.RoundToInt(p.y * 1000f);
            int iz = Mathf.RoundToInt(p.z * 1000f);
            return ((long)ix << 42) ^ ((long)(iy & 0xFFFFF) << 21) ^ (uint)iz;
        }

        void PushTriOriented(Vector3 p0, Vector3 p1, Vector3 p2, Color c0, Color c1, Color c2, Vector2 u0, Vector2 u1, Vector2 u2, Vector3 expectedN, List<int> dstTris)
        {
            Vector3 fn = Vector3.Cross(p1 - p0, p2 - p0);
            if (fn.sqrMagnitude < 1e-12f) return;
            if (Vector3.Dot(fn, expectedN) < 0f)
            {
                var tp = p1; p1 = p2; p2 = tp;
                var tc = c1; c1 = c2; c2 = tc;
                var tu = u1; u1 = u2; u2 = tu;
            }
            int i0 = verts.Count;
            verts.Add(p0); verts.Add(p1); verts.Add(p2);
            Vector3 nrm = expectedN.sqrMagnitude > 1e-8f ? expectedN.normalized : Vector3.up;
            norms.Add(nrm); norms.Add(nrm); norms.Add(nrm);
            cols.Add(c0); cols.Add(c1); cols.Add(c2);
            uv0.Add(u0); uv0.Add(u1); uv0.Add(u2);
            uv1.Add(Vector4.zero); uv1.Add(Vector4.zero); uv1.Add(Vector4.zero);
            dstTris.Add(i0); dstTris.Add(i0 + 1); dstTris.Add(i0 + 2);
        }

        void PushQuadOriented(Vector3 q0, Vector3 q1, Vector3 q2, Vector3 q3, Color c0, Color c1, Vector2 u0, Vector2 u1, Vector3 expectedN, List<int> dstTris)
        {
            PushTriOriented(q0, q1, q2, c0, c1, c1, u0, u1, u1, expectedN, dstTris);
            PushTriOriented(q0, q2, q3, c0, c1, c0, u0, u1, u0, expectedN, dstTris);
        }

        // Collect all boundary edges for trackSub (under-curb seal) and curbSub (foundation skirt)
        List<(int va, int vb, int vc)> FindBoundaryEdges(int[] subTris)
        {
            var weldIds = new Dictionary<long, int>();
            int GetWeldId(Vector3 p)
            {
                long k = WeldKey(p);
                if (weldIds.TryGetValue(k, out int id)) return id;
                id = weldIds.Count;
                weldIds[k] = id;
                return id;
            }
            var edgeCount = new Dictionary<ulong, int>();
            var edgeFirst = new Dictionary<ulong, (int va, int vb, int vc)>();
            for (int t = 0; t + 2 < subTris.Length; t += 3)
            {
                int i0 = subTris[t], i1 = subTris[t + 1], i2 = subTris[t + 2];
                int w0 = GetWeldId(verts[i0]), w1 = GetWeldId(verts[i1]), w2 = GetWeldId(verts[i2]);
                int[,] e = { { i0, i1, i2, w0, w1 }, { i1, i2, i0, w1, w2 }, { i2, i0, i1, w2, w0 } };
                for (int k = 0; k < 3; k++)
                {
                    ulong ek = MakeEdgeKey(e[k, 3], e[k, 4]);
                    edgeCount[ek] = edgeCount.TryGetValue(ek, out int cnt) ? cnt + 1 : 1;
                    if (!edgeFirst.ContainsKey(ek))
                        edgeFirst[ek] = (e[k, 0], e[k, 1], e[k, 2]);
                }
            }
            var res = new List<(int va, int vb, int vc)>();
            foreach (var kv in edgeCount)
                if (kv.Value == 1) res.Add(edgeFirst[kv.Key]);
            return res;
        }

        // Seal track-to-curb gap (+0.12m tucked -0.015m under curb + -0.50m vertical apron)
        List<int> finalTrackTris = null;
        if (trackSub >= 0 && trackSub < mesh.subMeshCount)
        {
            var tTris = new List<int>(mesh.GetTriangles(trackSub));
            var tBounds = FindBoundaryEdges(tTris.ToArray());
            foreach (var (va, vb, vc) in tBounds)
            {
                Vector3 pa = verts[va], pb = verts[vb], pc = verts[vc];
                Vector2 e2 = new Vector2(pb.x - pa.x, pb.z - pa.z);
                if (e2.sqrMagnitude < 1e-8f) continue;
                Vector2 outXZ = new Vector2(-e2.y, e2.x).normalized;
                Vector2 midXZ = new Vector2((pa.x + pb.x) * 0.5f, (pa.z + pb.z) * 0.5f);
                if (Vector2.Dot(outXZ, new Vector2(pc.x, pc.z) - midXZ) > 0f) outXZ = -outXZ;

                Vector3 a1 = new Vector3(pa.x + outXZ.x * 0.12f, pa.y - 0.015f, pa.z + outXZ.y * 0.12f);
                Vector3 b1 = new Vector3(pb.x + outXZ.x * 0.12f, pb.y - 0.015f, pb.z + outXZ.y * 0.12f);
                Vector3 a2 = new Vector3(a1.x, a1.y - 0.50f, a1.z);
                Vector3 b2 = new Vector3(b1.x, b1.y - 0.50f, b1.z);
                Color ca = cols[va]; ca.a = 1f;
                Color cb = cols[vb]; cb.a = 1f;

                PushQuadOriented(pa, pb, b1, a1, ca, cb, uv0[va], uv0[vb], Vector3.up, tTris);
                PushQuadOriented(a1, b1, b2, a2, ca, cb, uv0[va], uv0[vb], new Vector3(outXZ.x, 0f, outXZ.y), tTris);
            }
            finalTrackTris = tTris;
        }

        // Extrude -0.85m vertical concrete foundation skirt from outer curb open boundaries (never inside T-junctions)
        List<int> finalCurbTris = null;
        if (curbSub >= 0 && curbSub < mesh.subMeshCount)
        {
            var cTris = new List<int>(mesh.GetTriangles(curbSub));
            var cBounds = FindBoundaryEdges(cTris.ToArray());
            foreach (var (va, vb, vc) in cBounds)
            {
                if (interiorFlag.ContainsKey(va) || interiorFlag.ContainsKey(vb)) continue;
                Vector3 pa = verts[va], pb = verts[vb], pc = verts[vc];
                Vector2 e2 = new Vector2(pb.x - pa.x, pb.z - pa.z);
                if (e2.sqrMagnitude < 1e-8f) continue;
                Vector2 outXZ = new Vector2(-e2.y, e2.x).normalized;
                Vector2 midXZ = new Vector2((pa.x + pb.x) * 0.5f, (pa.z + pb.z) * 0.5f);
                if (Vector2.Dot(outXZ, new Vector2(pc.x, pc.z) - midXZ) > 0f) outXZ = -outXZ;

                Vector3 aBot = new Vector3(pa.x, pa.y - 0.85f, pa.z);
                Vector3 bBot = new Vector3(pb.x, pb.y - 0.85f, pb.z);
                Color ca = cols[va]; ca.a = 1f;
                Color cb = cols[vb]; cb.a = 1f;
                PushQuadOriented(pa, pb, bBot, aBot, ca, cb, uv0[va], uv0[vb], new Vector3(outXZ.x, 0f, outXZ.y), cTris);
            }
            finalCurbTris = cTris;
        }

        if (verts.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        mesh.SetVertices(verts);
        mesh.SetNormals(norms);
        mesh.SetColors(cols);
        mesh.SetUVs(0, uv0);
        mesh.SetUVs(1, uv1);
        if (finalTrackTris != null) mesh.SetTriangles(finalTrackTris, trackSub);
        if (finalCurbTris != null) mesh.SetTriangles(finalCurbTris, curbSub);
        mesh.RecalculateBounds();
        return mesh;
    }
}
