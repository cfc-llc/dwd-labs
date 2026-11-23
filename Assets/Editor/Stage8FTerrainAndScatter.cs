using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

public static class Stage8FTerrainAndScatter
{
    public struct PuddleSpec
    {
        public float cx, cz, rx, rz, angleRad, depth;
        public int sides, seed;
        public float surfaceY;
    }

    public static PuddleSpec[] GetCuratedPuddleSpecs() => new[]
    {
        // Unity (bx, by) coordinates calibrated to V3 foreground & V3 lower-right roadside (road- & lake-clear)
        new PuddleSpec { cx = 21.6f, cz = -58.6f, rx = 3.0f, rz = 2.1f, angleRad = -0.25f, depth = 0.165f, sides = 12, seed = 101 },
        new PuddleSpec { cx = 35.8f, cz = -43.6f, rx = 1.90f, rz = 1.30f, angleRad = 0.55f, depth = 0.105f, sides = 11, seed = 102 },
        new PuddleSpec { cx = 40.2f, cz = -46.8f, rx = 1.75f, rz = 1.25f, angleRad = -0.25f, depth = 0.105f, sides = 10, seed = 103 },
    };

    public class SpatialTriGridXZ
    {
        public struct Tri
        {
            public Vector3 p0, p1, p2;
            public float minX, maxX, minZ, maxZ;
        }
        readonly List<Tri> tris = new List<Tri>();
        readonly Dictionary<long, List<int>> cells = new Dictionary<long, List<int>>();
        readonly float cellSize;

        public SpatialTriGridXZ(float cellSize = 12f)
        {
            this.cellSize = cellSize;
        }

        public void Clear()
        {
            tris.Clear();
            cells.Clear();
        }

        public void AddMesh(Vector3[] pos, int[] indices, Matrix4x4 xform)
        {
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                Vector3 a = xform.MultiplyPoint3x4(pos[indices[i]]);
                Vector3 b = xform.MultiplyPoint3x4(pos[indices[i + 1]]);
                Vector3 c = xform.MultiplyPoint3x4(pos[indices[i + 2]]);
                AddTri(a, b, c);
            }
        }

        public void AddTri(Vector3 a, Vector3 b, Vector3 c)
        {
            var t = new Tri
            {
                p0 = a, p1 = b, p2 = c,
                minX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)),
                maxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x)),
                minZ = Mathf.Min(a.z, Mathf.Min(b.z, c.z)),
                maxZ = Mathf.Max(a.z, Mathf.Max(b.z, c.z))
            };
            int id = tris.Count;
            tris.Add(t);
            int gx0 = Mathf.FloorToInt(t.minX / cellSize), gx1 = Mathf.FloorToInt(t.maxX / cellSize);
            int gz0 = Mathf.FloorToInt(t.minZ / cellSize), gz1 = Mathf.FloorToInt(t.maxZ / cellSize);
            for (int gz = gz0; gz <= gz1; gz++)
            {
                for (int gx = gx0; gx <= gx1; gx++)
                {
                    long k = CellKey(gx, gz);
                    if (!cells.TryGetValue(k, out var list))
                    {
                        list = new List<int>(4);
                        cells[k] = list;
                    }
                    list.Add(id);
                }
            }
        }

        static long CellKey(int gx, int gz) => ((long)gx << 32) ^ (uint)gz;

        public bool SampleHeight(float x, float z, out float y, out Vector3 normal)
        {
            int gx = Mathf.FloorToInt(x / cellSize), gz = Mathf.FloorToInt(z / cellSize);
            if (cells.TryGetValue(CellKey(gx, gz), out var list))
            {
                foreach (int tid in list)
                {
                    var t = tris[tid];
                    if (x < t.minX - 0.01f || x > t.maxX + 0.01f || z < t.minZ - 0.01f || z > t.maxZ + 0.01f) continue;
                    if (BarycentricXZ(t.p0, t.p1, t.p2, x, z, out float u, out float v, out float w))
                    {
                        y = u * t.p0.y + v * t.p1.y + w * t.p2.y;
                        normal = Vector3.Cross(t.p1 - t.p0, t.p2 - t.p0).normalized;
                        if (normal.y < 0f) normal = -normal;
                        return true;
                    }
                }
            }
            y = 0f;
            normal = Vector3.up;
            return false;
        }

        public float MinDistXZ(float x, float z, float searchRadius)
        {
            float bestSq = searchRadius * searchRadius;
            int rCells = Mathf.CeilToInt(searchRadius / cellSize);
            int cx = Mathf.FloorToInt(x / cellSize), cz = Mathf.FloorToInt(z / cellSize);
            for (int gz = cz - rCells; gz <= cz + rCells; gz++)
            {
                for (int gx = cx - rCells; gx <= cx + rCells; gx++)
                {
                    if (!cells.TryGetValue(CellKey(gx, gz), out var list)) continue;
                    foreach (int tid in list)
                    {
                        var t = tris[tid];
                        if (x < t.minX - searchRadius || x > t.maxX + searchRadius || z < t.minZ - searchRadius || z > t.maxZ + searchRadius)
                            continue;
                        float dSq = PointTriDistSqXZ(new Vector2(x, z), new Vector2(t.p0.x, t.p0.z), new Vector2(t.p1.x, t.p1.z), new Vector2(t.p2.x, t.p2.z));
                        if (dSq < bestSq) bestSq = dSq;
                    }
                }
            }
            return Mathf.Sqrt(bestSq);
        }

        static bool BarycentricXZ(Vector3 a, Vector3 b, Vector3 c, float x, float z, out float u, out float v, out float w)
        {
            float v0x = b.x - a.x, v0z = b.z - a.z;
            float v1x = c.x - a.x, v1z = c.z - a.z;
            float v2x = x - a.x, v2z = z - a.z;
            float denom = v0x * v1z - v1x * v0z;
            if (Mathf.Abs(denom) < 1e-8f) { u = v = w = 0f; return false; }
            float inv = 1f / denom;
            v = (v2x * v1z - v1x * v2z) * inv;
            w = (v0x * v2z - v2x * v0z) * inv;
            u = 1f - v - w;
            return u >= -0.002f && v >= -0.002f && w >= -0.002f;
        }

        static float PointTriDistSqXZ(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            // Inside check first
            float s1 = (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);
            float s2 = (c.x - b.x) * (p.y - b.y) - (c.y - b.y) * (p.x - b.x);
            float s3 = (a.x - c.x) * (p.y - c.y) - (a.y - c.y) * (p.x - c.x);
            if ((s1 >= 0 && s2 >= 0 && s3 >= 0) || (s1 <= 0 && s2 <= 0 && s3 <= 0)) return 0f;
            return Mathf.Min(SegDistSq(p, a, b), Mathf.Min(SegDistSq(p, b, c), SegDistSq(p, c, a)));
        }

        static float SegDistSq(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float l2 = ab.sqrMagnitude;
            if (l2 < 1e-8f) return (p - a).sqrMagnitude;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / l2);
            return (p - (a + ab * t)).sqrMagnitude;
        }
    }

    static float SmoothStep(float e0, float e1, float x)
    {
        float t = Mathf.Clamp01((x - e0) / (e1 - e0));
        return t * t * (3f - 2f * t);
    }

    static float Hash2(int x, int z)
    {
        uint n = (uint)(x * 374761393 + z * 668265263);
        n = (n ^ (n >> 13)) * 1274126177u;
        return ((n ^ (n >> 16)) & 0x00ffffffu) / 16777215f;
    }

    static float ValueNoise(float x, float z)
    {
        int ix = Mathf.FloorToInt(x), iz = Mathf.FloorToInt(z);
        float fx = x - ix, fz = z - iz;
        float u = fx * fx * (3f - 2f * fx), v = fz * fz * (3f - 2f * fz);
        float a = Hash2(ix, iz), b = Hash2(ix + 1, iz), c = Hash2(ix, iz + 1), d = Hash2(ix + 1, iz + 1);
        return Mathf.Lerp(Mathf.Lerp(a, b, u), Mathf.Lerp(c, d, u), v);
    }

    static float Fbm(float x, float z, int oct = 3)
    {
        float sum = 0f, amp = 0.5f, norm = 0f;
        for (int i = 0; i < oct; i++)
        {
            sum += amp * ValueNoise(x, z);
            norm += amp;
            x = x * 2.07f + 13.7f;
            z = z * 2.03f - 7.9f;
            amp *= 0.5f;
        }
        return sum / Mathf.Max(0.001f, norm);
    }

    public static Texture2D BakeRoadSoilMaskPng(Stage8FGlbData rawGlb, string assetPath, out Vector4 worldRectMinMaxXZ)
    {
        // Covers Road_Network Unity XZ: X in [-75, 85], Z in [-95, 470]
        const float minX = -75f, maxX = 85f, minZ = -95f, maxZ = 470f;
        worldRectMinMaxXZ = new Vector4(minX, minZ, maxX, maxZ);
        const int W = 1024, H = 1024;
        float sx = (maxX - minX) / W, sz = (maxZ - minZ) / H;

        var roadNode = rawGlb.nodes.Find(n => n.name == "Road_Network");
        var roadMesh = rawGlb.meshes[roadNode.meshIndex];

        var dist = new float[W * H];
        var trackMask = new bool[W * H];
        var curbMask = new bool[W * H];
        const float INF = 1e6f;
        for (int i = 0; i < W * H; i++) dist[i] = INF;

        // Rasterize track (prim 0) and curb (prim 1) triangles into mask grid
        for (int pi = 0; pi < roadMesh.primitives.Count; pi++)
        {
            var prim = roadMesh.primitives[pi];
            bool isCurb = prim.materialName.Contains("Curb");
            for (int t = 0; t + 2 < prim.indices.Length; t += 3)
            {
                Vector3 a = prim.positions[prim.indices[t]];
                Vector3 b = prim.positions[prim.indices[t + 1]];
                Vector3 c = prim.positions[prim.indices[t + 2]];
                float tMinX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)), tMaxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
                float tMinZ = Mathf.Min(a.z, Mathf.Min(b.z, c.z)), tMaxZ = Mathf.Max(a.z, Mathf.Max(b.z, c.z));
                int ix0 = Mathf.Clamp(Mathf.FloorToInt((tMinX - minX) / sx) - 1, 0, W - 1);
                int ix1 = Mathf.Clamp(Mathf.CeilToInt((tMaxX - minX) / sx) + 1, 0, W - 1);
                int iz0 = Mathf.Clamp(Mathf.FloorToInt((tMinZ - minZ) / sz) - 1, 0, H - 1);
                int iz1 = Mathf.Clamp(Mathf.CeilToInt((tMaxZ - minZ) / sz) + 1, 0, H - 1);

                for (int iz = iz0; iz <= iz1; iz++)
                {
                    float wz = minZ + (iz + 0.5f) * sz;
                    for (int ix = ix0; ix <= ix1; ix++)
                    {
                        float wx = minX + (ix + 0.5f) * sx;
                        if (PointInTriXZ(wx, wz, a, b, c))
                        {
                            int k = iz * W + ix;
                            if (isCurb) curbMask[k] = true;
                            else { trackMask[k] = true; dist[k] = 0f; }
                        }
                    }
                }
            }
        }

        // Exact 8SSEDT Euclidean Distance Transform (dx, dz offsets in grid units scaled to meters)
        var gx = new int[W * H];
        var gz = new int[W * H];
        for (int i = 0; i < W * H; i++)
        {
            if (trackMask[i] || curbMask[i]) { gx[i] = 0; gz[i] = 0; dist[i] = 0f; }
            else { gx[i] = 10000; gz[i] = 10000; dist[i] = INF; }
        }

        void TryNeighbor(int x, int z, int nx, int nz, float scaleX, float scaleZ)
        {
            if (nx < 0 || nx >= W || nz < 0 || nz >= H) return;
            int id = z * W + x, nid = nz * W + nx;
            int candX = gx[nid] + Mathf.Abs(nx - x);
            int candZ = gz[nid] + Mathf.Abs(nz - z);
            float d2 = (candX * scaleX) * (candX * scaleX) + (candZ * scaleZ) * (candZ * scaleZ);
            if (d2 < dist[id]) { dist[id] = d2; gx[id] = candX; gz[id] = candZ; }
        }

        for (int z = 0; z < H; z++)
            for (int x = 0; x < W; x++)
            {
                TryNeighbor(x, z, x - 1, z, sx, sz);
                TryNeighbor(x, z, x - 1, z - 1, sx, sz);
                TryNeighbor(x, z, x, z - 1, sx, sz);
                TryNeighbor(x, z, x + 1, z - 1, sx, sz);
            }
        for (int z = H - 1; z >= 0; z--)
            for (int x = W - 1; x >= 0; x--)
            {
                TryNeighbor(x, z, x + 1, z, sx, sz);
                TryNeighbor(x, z, x - 1, z + 1, sx, sz);
                TryNeighbor(x, z, x, z + 1, sx, sz);
                TryNeighbor(x, z, x + 1, z + 1, sx, sz);
            }

        var pixels = new Color32[W * H];
        for (int z = 0; z < H; z++)
        {
            float wz = minZ + (z + 0.5f) * sz;
            for (int x = 0; x < W; x++)
            {
                float wx = minX + (x + 0.5f) * sx;
                int id = z * W + x;
                float dMeters = Mathf.Sqrt(dist[id]);
                // Normalized distance outward from road edge [0..1 over 10m]
                float distNorm = Mathf.Clamp01(dMeters / 10f);

                // Anisotropic windblown red-soil drift tongues across road shoulders & isolated drifts
                float windU = wx * 0.86f + wz * 0.51f;
                float windV = -wx * 0.51f + wz * 0.86f;
                float tongue = Fbm(windU * 0.032f + 4.1f, windV * 0.095f - 2.3f, 3);
                float detail = Fbm(wx * 0.19f + 1.7f, wz * 0.17f + 8.3f, 2);
                float curbBias = curbMask[id] ? 0.65f : (trackMask[id] ? 0.14f : 1.0f);
                float driftCover = Mathf.Clamp01((tongue * 0.78f + detail * 0.34f - 0.36f) * 1.95f) * curbBias;
                if (!trackMask[id] && !curbMask[id]) driftCover = Mathf.Clamp01(driftCover + 0.4f);

                float curbProx = curbMask[id] ? 1f : (trackMask[id] ? Mathf.Clamp01(1f - dMeters * 0.25f) * 0.25f : 0f);
                float wearMask = trackMask[id] ? Mathf.Clamp01(0.45f + 0.55f * detail - driftCover * 0.4f) : 0f;

                pixels[id] = new Color32(
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(distNorm) * 255f),
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(driftCover) * 255f),
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(curbProx) * 255f),
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(wearMask) * 255f)
                );
            }
        }

        var tex = new Texture2D(W, H, TextureFormat.RGBA32, false, true);
        tex.SetPixels32(pixels);
        tex.Apply(false, false);
        File.WriteAllBytes(Path.GetFullPath(assetPath), tex.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
        return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
    }

    public static Texture2D BakeOasisBiomeMapPng(
        Stage8FGlbData rawGlb,
        SpatialTriGridXZ waterGrid,
        SpatialTriGridXZ roadGrid,
        Dictionary<string, object> layout,
        string assetPath,
        out Vector4 worldRectMinMaxXZ)
    {
        const float minX = -160f, maxX = 160f, minZ = -160f, maxZ = 160f;
        worldRectMinMaxXZ = new Vector4(minX, minZ, maxX, maxZ);
        const int W = 512, H = 512;
        float sx = (maxX - minX) / W, sz = (maxZ - minZ) / H;

        var treePositions = new List<Vector2>();
        foreach (var fObj in Stage8FMiniJson.AsList(layout["foliage_instances"]))
        {
            var fd = Stage8FMiniJson.AsDict(fObj);
            if (Stage8FMiniJson.AsStr(fd["asset"]).StartsWith("Tree_"))
            {
                Vector3 up = Stage8FMiniJson.BlenderPosToUnity(fd["pos"]);
                treePositions.Add(new Vector2(up.x, up.z));
            }
        }

        var rockSites = new List<(Vector2 p, float rad)>();
        foreach (var lObj in Stage8FMiniJson.AsList(layout["landmarks"]))
        {
            var ld = Stage8FMiniJson.AsDict(lObj);
            Vector3 up = Stage8FMiniJson.BlenderPosToUnity(ld["pos"]);
            string nm = Stage8FMiniJson.AsStr(ld["name"]);
            float r = nm.StartsWith("Mesa_") ? 34f : (nm.StartsWith("Rock_") ? 16f : 24f);
            rockSites.Add((new Vector2(up.x, up.z), r));
        }

        var pixels = new Color32[W * H];
        for (int z = 0; z < H; z++)
        {
            float wz = minZ + (z + 0.5f) * sz;
            for (int x = 0; x < W; x++)
            {
                float wx = minX + (x + 0.5f) * sx;
                float lakeDist = waterGrid.MinDistXZ(wx, wz, 28f);
                float roadDist = roadGrid.MinDistXZ(wx, wz, 14f);

                float n = Fbm(wx * 0.08f, wz * 0.08f, 2);
                // R: oasis moss halo outside lake (within ~1.5..14m, suppressed on road)
                float oasisHalo = SmoothStep(15.5f, 2.0f, lakeDist + (n - 0.5f) * 3.5f) * SmoothStep(1.2f, 4.5f, roadDist);

                // G: canopy litter under & around trees
                float treeMin = 99f;
                Vector2 p2 = new Vector2(wx, wz);
                for (int ti = 0; ti < treePositions.Count; ti++)
                {
                    float d = Vector2.Distance(p2, treePositions[ti]);
                    if (d < treeMin) treeMin = d;
                }
                float litter = SmoothStep(5.8f, 0.9f, treeMin + (n - 0.5f) * 1.4f);

                // B: shore damp band right around lake water
                float shoreDamp = SmoothStep(8.0f, 0.0f, lakeDist);

                // A: rock pediment dust around nearby rocks/boulders
                float rockDust = 0f;
                for (int ri = 0; ri < rockSites.Count; ri++)
                {
                    float d = Vector2.Distance(p2, rockSites[ri].p);
                    float w = SmoothStep(rockSites[ri].rad + 8f, rockSites[ri].rad * 0.45f, d);
                    if (w > rockDust) rockDust = w;
                }

                pixels[z * W + x] = new Color32(
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(oasisHalo) * 255f),
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(litter) * 255f),
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(shoreDamp) * 255f),
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(rockDust) * 255f)
                );
            }
        }

        var tex = new Texture2D(W, H, TextureFormat.RGBA32, false, true);
        tex.SetPixels32(pixels);
        tex.Apply(false, false);
        File.WriteAllBytes(Path.GetFullPath(assetPath), tex.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
        return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
    }

    static bool PointInTriXZ(float px, float pz, Vector3 a, Vector3 b, Vector3 c)
    {
        float d1 = (px - b.x) * (a.z - b.z) - (a.x - b.x) * (pz - b.z);
        float d2 = (px - c.x) * (b.z - c.z) - (b.x - c.x) * (pz - c.z);
        float d3 = (px - a.x) * (c.z - a.z) - (c.x - a.x) * (pz - a.z);
        bool hasNeg = (d1 < 0) || (d2 < 0) || (d3 < 0);
        bool hasPos = (d1 > 0) || (d2 > 0) || (d3 > 0);
        return !(hasNeg && hasPos);
    }

    struct TerrainTri
    {
        public Vector3 p0, p1, p2;
        public Color c0, c1, c2;
        public Vector4 m0, m1, m2; // COLOR_1 -> UV2
        public Vector2 uv0, uv1, uv2;
        public int submesh;
    }

    public static void BuildSculptedTerrainAndSkirt(
        Stage8FGlbData.MeshData rawTerrain,
        SpatialTriGridXZ waterGrid,
        SpatialTriGridXZ roadGrid,
        Vector3 heroPos,
        Vector3 rigPos,
        ref PuddleSpec[] puddles,
        out Mesh sculptedTerrainMesh,
        out Mesh horizonSkirtMesh,
        out SpatialTriGridXZ sculptedSampler)
    {
        var tris = new List<TerrainTri>();
        for (int si = 0; si < rawTerrain.primitives.Count; si++)
        {
            var prim = rawTerrain.primitives[si];
            int[] idx = (int[])prim.indices.Clone();
            // Fix Part A -Y open-sheet winding
            Vector3 gSum = Vector3.zero;
            for (int t = 0; t + 2 < idx.Length; t += 3)
                gSum += Vector3.Cross(prim.positions[idx[t + 1]] - prim.positions[idx[t]], prim.positions[idx[t + 2]] - prim.positions[idx[t]]);
            bool flip = gSum.y < -0.05f;
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                int i0 = idx[t], i1 = flip ? idx[t + 2] : idx[t + 1], i2 = flip ? idx[t + 1] : idx[t + 2];
                tris.Add(new TerrainTri
                {
                    p0 = prim.positions[i0], p1 = prim.positions[i1], p2 = prim.positions[i2],
                    c0 = prim.hasColor0 ? prim.color0[i0] : Color.white,
                    c1 = prim.hasColor0 ? prim.color0[i1] : Color.white,
                    c2 = prim.hasColor0 ? prim.color0[i2] : Color.white,
                    m0 = prim.hasColor1 ? (Vector4)prim.color1[i0] : Vector4.zero,
                    m1 = prim.hasColor1 ? (Vector4)prim.color1[i1] : Vector4.zero,
                    m2 = prim.hasColor1 ? (Vector4)prim.color1[i2] : Vector4.zero,
                    uv0 = prim.uv0 != null ? prim.uv0[i0] : Vector2.zero,
                    uv1 = prim.uv0 != null ? prim.uv0[i1] : Vector2.zero,
                    uv2 = prim.uv0 != null ? prim.uv0[i2] : Vector2.zero,
                    submesh = si
                });
            }
        }

        // Crack-free Red-Green conforming subdivision:
        // Pass 1: all near-oasis / near-road / puddle neighborhood triangles
        tris = RedGreenSubdivide(tris, (tr) =>
        {
            Vector3 cen = (tr.p0 + tr.p1 + tr.p2) / 3f;
            float area = Vector3.Cross(tr.p1 - tr.p0, tr.p2 - tr.p0).magnitude * 0.5f;
            bool inFocus = Mathf.Abs(cen.x) < 112f && cen.z > -124f && cen.z < 98f;
            float colorNear = (tr.c0.r + tr.c1.r + tr.c2.r + tr.c0.g + tr.c1.g + tr.c2.g) / 3f;
            return (inFocus || colorNear > 0.05f) && area > 2.2f;
        });

        // Pass 2: extra resolution right around the 3 curated puddles & close V3 shore foreground with Red-Green seam stitching
        var puddleCopy = puddles;
        tris = RedGreenSubdivide(tris, (tr) =>
        {
            Vector3 cen = (tr.p0 + tr.p1 + tr.p2) / 3f;
            float area = Vector3.Cross(tr.p1 - tr.p0, tr.p2 - tr.p0).magnitude * 0.5f;
            if (area <= 0.45f) return false;
            foreach (var p in puddleCopy)
                if (Vector2.Distance(new Vector2(cen.x, cen.z), new Vector2(p.cx, p.cz)) < Mathf.Max(p.rx, p.rz) * 2.2f)
                    return true;
            return false;
        });

        // Estimate baseline ground Y at each puddle center before carving
        var baseSampler = new SpatialTriGridXZ(10f);
        foreach (var tr in tris) baseSampler.AddTri(tr.p0, tr.p1, tr.p2);
        for (int pi = 0; pi < puddles.Length; pi++)
        {
            baseSampler.SampleHeight(puddles[pi].cx, puddles[pi].cz, out float baseY, out _);
            puddles[pi].surfaceY = baseY - 0.032f;
        }

        // Apply low-poly dune/foothill undulations + 3 concave puddle depressions + compute concavity/edge masks in UV3
        var outPos = new List<Vector3>(tris.Count * 3);
        var outNorm = new List<Vector3>(tris.Count * 3);
        var outCol0 = new List<Color>(tris.Count * 3);
        var outUv0 = new List<Vector2>(tris.Count * 3);
        var outUv1 = new List<Vector4>(tris.Count * 3); // COLOR_1
        var outUv2 = new List<Vector4>(tris.Count * 3); // (puddleHollowDepth, concavity, roadWeight, shoreSmooth)
        var subLists = new[] { new List<int>(), new List<int>() };

        Vector3 SculptVertex(Vector3 p, out Vector4 extraMask)
        {
            float roadD = roadGrid.MinDistXZ(p.x, p.z, 18f);
            float waterD = waterGrid.MinDistXZ(p.x, p.z, 20f);
            float heroD = Vector2.Distance(new Vector2(p.x, p.z), new Vector2(heroPos.x, heroPos.z));
            float rigD = Vector2.Distance(new Vector2(p.x, p.z), new Vector2(rigPos.x, rigPos.z));

            float roadSafe = SmoothStep(2.6f, 8.5f, roadD);
            float waterSafe = SmoothStep(1.8f, 9.0f, waterD);
            float actorSafe = SmoothStep(3.5f, 8.0f, Mathf.Min(heroD, rigD));

            // Keep close foreground gently undulating, distant desert with bold Low Poly dunes & foothills
            float rOrigin = Mathf.Sqrt(p.x * p.x + p.z * p.z);
            float foothillEnv = SmoothStep(55f, 240f, rOrigin);
            float microDune = (Fbm(p.x * 0.038f + 3.2f, p.z * 0.034f - 1.9f, 2) - 0.48f) * 1.15f;
            float rollingDune = (Fbm(p.x * 0.0085f - 2.1f, p.z * 0.0095f + 5.4f, 3) - 0.42f) * 14.0f * foothillEnv;
            float farFade = 1.0f - SmoothStep(750f, 1550f, rOrigin);

            // Prevent V1_Main camera sightline blocking near foreground z < -90, |x| < 45
            float v1Corridor = (p.z < -80f && Mathf.Abs(p.x) < 42f) ? 0.15f : 1.0f;

            float puddleSafe = 1f;
            float puddleDrop = 0f;
            foreach (var pd in puddleCopy)
            {
                float dx = p.x - pd.cx, dz = p.z - pd.cz;
                float c = Mathf.Cos(pd.angleRad), s = Mathf.Sin(pd.angleRad);
                float lx = dx * c + dz * s, lz = -dx * s + dz * c;
                float rn = Mathf.Sqrt((lx / pd.rx) * (lx / pd.rx) + (lz / pd.rz) * (lz / pd.rz));
                if (rn < 1.35f)
                {
                    puddleSafe *= SmoothStep(1.05f, 1.35f, rn);
                    if (rn < 1.08f)
                    {
                        float bowl = Mathf.Cos(Mathf.Clamp01(rn / 1.08f) * Mathf.PI * 0.5f);
                        puddleDrop = Mathf.Max(puddleDrop, pd.depth * bowl * bowl);
                    }
                }
            }

            float deltaY = (microDune * 0.55f + rollingDune) * roadSafe * waterSafe * actorSafe * puddleSafe * farFade * v1Corridor - puddleDrop;
            Vector3 res = new Vector3(p.x, p.y + deltaY, p.z);

            float concavity = Mathf.Clamp01(puddleDrop / 0.15f + SmoothStep(1.2f, -2.5f, res.y) * 0.45f);
            extraMask = new Vector4(puddleDrop / 0.165f, concavity, 1f - roadSafe, SmoothStep(10f, 0f, waterD));
            return res;
        }

        sculptedSampler = new SpatialTriGridXZ(12f);
        foreach (var tr in tris)
        {
            Vector3 sp0 = SculptVertex(tr.p0, out var e0);
            Vector3 sp1 = SculptVertex(tr.p1, out var e1);
            Vector3 sp2 = SculptVertex(tr.p2, out var e2);
            Vector3 fn = Vector3.Cross(sp1 - sp0, sp2 - sp0).normalized;
            if (fn.sqrMagnitude < 1e-6f) fn = Vector3.up;
            if (fn.y < 0f) fn = -fn;

            int o = outPos.Count;
            outPos.Add(sp0); outPos.Add(sp1); outPos.Add(sp2);
            outNorm.Add(fn); outNorm.Add(fn); outNorm.Add(fn);
            outCol0.Add(tr.c0); outCol0.Add(tr.c1); outCol0.Add(tr.c2);
            outUv0.Add(tr.uv0); outUv0.Add(tr.uv1); outUv0.Add(tr.uv2);
            outUv1.Add(tr.m0); outUv1.Add(tr.m1); outUv1.Add(tr.m2);
            outUv2.Add(e0); outUv2.Add(e1); outUv2.Add(e2);
            int sm = Mathf.Clamp(tr.submesh, 0, 1);
            subLists[sm].Add(o); subLists[sm].Add(o + 1); subLists[sm].Add(o + 2);
            sculptedSampler.AddTri(sp0, sp1, sp2);
        }

        sculptedTerrainMesh = new Mesh { name = "Terrain_DesertChassis_Sculpted" };
        if (outPos.Count > 65000) sculptedTerrainMesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        sculptedTerrainMesh.SetVertices(outPos);
        sculptedTerrainMesh.SetNormals(outNorm);
        sculptedTerrainMesh.SetColors(outCol0);
        sculptedTerrainMesh.SetUVs(0, outUv0);
        sculptedTerrainMesh.SetUVs(1, outUv1);
        sculptedTerrainMesh.SetUVs(2, outUv2);
        sculptedTerrainMesh.subMeshCount = subLists[1].Count > 0 ? 2 : 1;
        sculptedTerrainMesh.SetTriangles(subLists[0], 0);
        if (subLists[1].Count > 0) sculptedTerrainMesh.SetTriangles(subLists[1], 1);
        sculptedTerrainMesh.RecalculateBounds();

        // Build far horizon extension skirt so no black sky gap appears at horizon
        horizonSkirtMesh = BuildHorizonSkirtMesh();
    }

    struct VKeyXZ : IEquatable<VKeyXZ>
    {
        public int x, z;
        public VKeyXZ(Vector3 p) { x = Mathf.RoundToInt(p.x * 200f); z = Mathf.RoundToInt(p.z * 200f); }
        public bool Equals(VKeyXZ o) => x == o.x && z == o.z;
        public override int GetHashCode() => (x * 73856093) ^ (z * 83492791);
    }

    static ulong EdgeKeyXZ(Vector3 a, Vector3 b)
    {
        int ha = new VKeyXZ(a).GetHashCode(), hb = new VKeyXZ(b).GetHashCode();
        int lo = Mathf.Min(ha, hb), hi = Mathf.Max(ha, hb);
        return ((ulong)(uint)lo << 32) | (uint)hi;
    }

    /// <summary>
    /// Red-Green conforming refinement: splits tagged triangles 1->4 AND bisects any neighbor triangle sharing split edges (0 T-junction cracks!).
    /// </summary>
    static List<TerrainTri> RedGreenSubdivide(List<TerrainTri> src, Func<TerrainTri, bool> predicate)
    {
        var wantFullSplit = new bool[src.Count];
        var splitEdges = new HashSet<ulong>();
        for (int i = 0; i < src.Count; i++)
        {
            if (!predicate(src[i])) continue;
            wantFullSplit[i] = true;
            splitEdges.Add(EdgeKeyXZ(src[i].p0, src[i].p1));
            splitEdges.Add(EdgeKeyXZ(src[i].p1, src[i].p2));
            splitEdges.Add(EdgeKeyXZ(src[i].p2, src[i].p0));
        }

        TerrainTri MakeMid(TerrainTri tr, out Vector3 p01, out Vector3 p12, out Vector3 p20,
            out Color c01, out Color c12, out Color c20,
            out Vector4 m01, out Vector4 m12, out Vector4 m20,
            out Vector2 u01, out Vector2 u12, out Vector2 u20)
        {
            p01 = 0.5f * (tr.p0 + tr.p1); p12 = 0.5f * (tr.p1 + tr.p2); p20 = 0.5f * (tr.p2 + tr.p0);
            c01 = Color.Lerp(tr.c0, tr.c1, 0.5f); c12 = Color.Lerp(tr.c1, tr.c2, 0.5f); c20 = Color.Lerp(tr.c2, tr.c0, 0.5f);
            m01 = 0.5f * (tr.m0 + tr.m1); m12 = 0.5f * (tr.m1 + tr.m2); m20 = 0.5f * (tr.m2 + tr.m0);
            u01 = 0.5f * (tr.uv0 + tr.uv1); u12 = 0.5f * (tr.uv1 + tr.uv2); u20 = 0.5f * (tr.uv2 + tr.uv0);
            return tr;
        }

        var dst = new List<TerrainTri>(src.Count * 2);
        for (int i = 0; i < src.Count; i++)
        {
            var tr = src[i];
            bool e01 = splitEdges.Contains(EdgeKeyXZ(tr.p0, tr.p1));
            bool e12 = splitEdges.Contains(EdgeKeyXZ(tr.p1, tr.p2));
            bool e20 = splitEdges.Contains(EdgeKeyXZ(tr.p2, tr.p0));
            int sCount = (e01 ? 1 : 0) + (e12 ? 1 : 0) + (e20 ? 1 : 0);

            if (sCount == 0) { dst.Add(tr); continue; }

            MakeMid(tr, out var p01, out var p12, out var p20,
                out var c01, out var c12, out var c20,
                out var m01, out var m12, out var m20,
                out var u01, out var u12, out var u20);

            if (wantFullSplit[i] || sCount >= 3)
            {
                dst.Add(new TerrainTri { p0 = tr.p0, p1 = p01, p2 = p20, c0 = tr.c0, c1 = c01, c2 = c20, m0 = tr.m0, m1 = m01, m2 = m20, uv0 = tr.uv0, uv1 = u01, uv2 = u20, submesh = tr.submesh });
                dst.Add(new TerrainTri { p0 = p01, p1 = tr.p1, p2 = p12, c0 = c01, c1 = tr.c1, c2 = c12, m0 = m01, m1 = tr.m1, m2 = m12, uv0 = u01, uv1 = tr.uv1, uv2 = u12, submesh = tr.submesh });
                dst.Add(new TerrainTri { p0 = p20, p1 = p12, p2 = tr.p2, c0 = c20, c1 = c12, c2 = tr.c2, m0 = m20, m1 = m12, m2 = tr.m2, uv0 = u20, uv1 = u12, uv2 = tr.uv2, submesh = tr.submesh });
                dst.Add(new TerrainTri { p0 = p01, p1 = p12, p2 = p20, c0 = c01, c1 = c12, c2 = c20, m0 = m01, m1 = m12, m2 = m20, uv0 = u01, uv1 = u12, uv2 = u20, submesh = tr.submesh });
            }
            else if (sCount == 1)
            {
                if (e01)
                {
                    dst.Add(new TerrainTri { p0 = tr.p0, p1 = p01, p2 = tr.p2, c0 = tr.c0, c1 = c01, c2 = tr.c2, m0 = tr.m0, m1 = m01, m2 = tr.m2, uv0 = tr.uv0, uv1 = u01, uv2 = tr.uv2, submesh = tr.submesh });
                    dst.Add(new TerrainTri { p0 = p01, p1 = tr.p1, p2 = tr.p2, c0 = c01, c1 = tr.c1, c2 = tr.c2, m0 = m01, m1 = tr.m1, m2 = tr.m2, uv0 = u01, uv1 = tr.uv1, uv2 = tr.uv2, submesh = tr.submesh });
                }
                else if (e12)
                {
                    dst.Add(new TerrainTri { p0 = tr.p0, p1 = tr.p1, p2 = p12, c0 = tr.c0, c1 = tr.c1, c2 = c12, m0 = tr.m0, m1 = tr.m1, m2 = m12, uv0 = tr.uv0, uv1 = tr.uv1, uv2 = u12, submesh = tr.submesh });
                    dst.Add(new TerrainTri { p0 = tr.p0, p1 = p12, p2 = tr.p2, c0 = tr.c0, c1 = c12, c2 = tr.c2, m0 = tr.m0, m1 = m12, m2 = tr.m2, uv0 = tr.uv0, uv1 = u12, uv2 = tr.uv2, submesh = tr.submesh });
                }
                else
                {
                    dst.Add(new TerrainTri { p0 = tr.p0, p1 = tr.p1, p2 = p20, c0 = tr.c0, c1 = tr.c1, c2 = c20, m0 = tr.m0, m1 = tr.m1, m2 = m20, uv0 = tr.uv0, uv1 = tr.uv1, uv2 = u20, submesh = tr.submesh });
                    dst.Add(new TerrainTri { p0 = p20, p1 = tr.p1, p2 = tr.p2, c0 = c20, c1 = tr.c1, c2 = tr.c2, m0 = m20, m1 = tr.m1, m2 = tr.m2, uv0 = u20, uv1 = tr.uv1, uv2 = tr.uv2, submesh = tr.submesh });
                }
            }
            else // sCount == 2: rotate vertices so unsplit edge is (p1, p2) -> split (p0,p1) & (p2,p0) cleanly into 3 triangles
            {
                if (!e12)
                {
                    dst.Add(new TerrainTri { p0 = tr.p0, p1 = p01, p2 = p20, c0 = tr.c0, c1 = c01, c2 = c20, m0 = tr.m0, m1 = m01, m2 = m20, uv0 = tr.uv0, uv1 = u01, uv2 = u20, submesh = tr.submesh });
                    dst.Add(new TerrainTri { p0 = p01, p1 = tr.p1, p2 = tr.p2, c0 = c01, c1 = tr.c1, c2 = tr.c2, m0 = m01, m1 = tr.m1, m2 = tr.m2, uv0 = u01, uv1 = tr.uv1, uv2 = tr.uv2, submesh = tr.submesh });
                    dst.Add(new TerrainTri { p0 = p01, p1 = tr.p2, p2 = p20, c0 = c01, c1 = tr.c2, c2 = c20, m0 = m01, m1 = tr.m2, m2 = m20, uv0 = u01, uv1 = tr.uv2, uv2 = u20, submesh = tr.submesh });
                }
                else if (!e20)
                {
                    dst.Add(new TerrainTri { p0 = tr.p1, p1 = p12, p2 = p01, c0 = tr.c1, c1 = c12, c2 = c01, m0 = tr.m1, m1 = m12, m2 = m01, uv0 = tr.uv1, uv1 = u12, uv2 = u01, submesh = tr.submesh });
                    dst.Add(new TerrainTri { p0 = p12, p1 = tr.p2, p2 = tr.p0, c0 = c12, c1 = tr.c2, c2 = tr.c0, m0 = m12, m1 = tr.m2, m2 = tr.m0, uv0 = u12, uv1 = tr.uv2, uv2 = tr.uv0, submesh = tr.submesh });
                    dst.Add(new TerrainTri { p0 = p12, p1 = tr.p0, p2 = p01, c0 = c12, c1 = tr.c0, c2 = c01, m0 = m12, m1 = tr.m0, m2 = m01, uv0 = u12, uv1 = tr.uv0, uv2 = u01, submesh = tr.submesh });
                }
                else // !e01
                {
                    dst.Add(new TerrainTri { p0 = tr.p2, p1 = p20, p2 = p12, c0 = tr.c2, c1 = c20, c2 = c12, m0 = tr.m2, m1 = m20, m2 = m12, uv0 = tr.uv2, uv1 = u20, uv2 = u12, submesh = tr.submesh });
                    dst.Add(new TerrainTri { p0 = p20, p1 = tr.p0, p2 = tr.p1, c0 = c20, c1 = tr.c0, c2 = tr.c1, m0 = m20, m1 = tr.m0, m2 = tr.m1, uv0 = u20, uv1 = tr.uv0, uv2 = tr.uv1, submesh = tr.submesh });
                    dst.Add(new TerrainTri { p0 = p20, p1 = tr.p1, p2 = p12, c0 = c20, c1 = tr.c1, c2 = c12, m0 = m20, m1 = tr.m1, m2 = m12, uv0 = u20, uv1 = tr.uv1, uv2 = u12, submesh = tr.submesh });
                }
            }
        }
        return dst;
    }

    static List<TerrainTri> SubdivideTriangles(List<TerrainTri> src, Func<TerrainTri, bool> predicate) => RedGreenSubdivide(src, predicate);

    static Mesh BuildHorizonSkirtMesh()
    {
        // Seamless outer desert floor collar starting well inside (-900m) terrain edge so V4 sees zero sky holes
        const int segs = 40;
        const float rInner = 740f, rOuter = 2950f, yInner = -0.82f, yOuter = -0.35f;
        var pos = new List<Vector3>();
        var norm = new List<Vector3>();
        var col = new List<Color>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector4>();
        var tris = new List<int>();

        for (int i = 0; i < segs; i++)
        {
            float a0 = (i / (float)segs) * Mathf.PI * 2f;
            float a1 = ((i + 1) / (float)segs) * Mathf.PI * 2f;
            Vector3 i0 = new Vector3(Mathf.Cos(a0) * rInner, yInner, Mathf.Sin(a0) * rInner);
            Vector3 i1 = new Vector3(Mathf.Cos(a1) * rInner, yInner, Mathf.Sin(a1) * rInner);
            Vector3 o0 = new Vector3(Mathf.Cos(a0) * rOuter, yOuter, Mathf.Sin(a0) * rOuter);
            Vector3 o1 = new Vector3(Mathf.Cos(a1) * rOuter, yOuter, Mathf.Sin(a1) * rOuter);

            void AddFlat(Vector3 a, Vector3 b, Vector3 c)
            {
                Vector3 n = Vector3.Cross(b - a, c - a).normalized;
                if (n.y < 0f) { var tmp = b; b = c; c = tmp; n = -n; }
                int idx = pos.Count;
                pos.Add(a); pos.Add(b); pos.Add(c);
                norm.Add(n); norm.Add(n); norm.Add(n);
                col.Add(Color.black); col.Add(Color.black); col.Add(Color.black);
                uv0.Add(new Vector2(a.x * 0.01f, a.z * 0.01f));
                uv0.Add(new Vector2(b.x * 0.01f, b.z * 0.01f));
                uv0.Add(new Vector2(c.x * 0.01f, c.z * 0.01f));
                uv1.Add(Vector4.zero); uv1.Add(Vector4.zero); uv1.Add(Vector4.zero);
                tris.Add(idx); tris.Add(idx + 1); tris.Add(idx + 2);
            }
            AddFlat(i0, o0, o1);
            AddFlat(i0, o1, i1);
        }

        var mesh = new Mesh { name = "Terrain_HorizonSkirt" };
        mesh.SetVertices(pos);
        mesh.SetNormals(norm);
        mesh.SetColors(col);
        mesh.SetUVs(0, uv0);
        mesh.SetUVs(1, uv1);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    public static Mesh BuildSubdividedLakeWaterMesh(Stage8FGlbData.MeshData rawWater)
    {
        var tris = new List<TerrainTri>();
        var prim = rawWater.primitives[0];
        int[] idx = (int[])prim.indices.Clone();
        Vector3 gSum = Vector3.zero;
        for (int t = 0; t + 2 < idx.Length; t += 3)
            gSum += Vector3.Cross(prim.positions[idx[t + 1]] - prim.positions[idx[t]], prim.positions[idx[t + 2]] - prim.positions[idx[t]]);
        bool flip = gSum.y < -0.05f;
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            int i0 = idx[t], i1 = flip ? idx[t + 2] : idx[t + 1], i2 = flip ? idx[t + 1] : idx[t + 2];
            tris.Add(new TerrainTri
            {
                p0 = prim.positions[i0], p1 = prim.positions[i1], p2 = prim.positions[i2],
                c0 = prim.hasColor0 ? prim.color0[i0] : Color.white,
                c1 = prim.hasColor0 ? prim.color0[i1] : Color.white,
                c2 = prim.hasColor0 ? prim.color0[i2] : Color.white,
                m0 = prim.hasColor1 ? (Vector4)prim.color1[i0] : new Vector4(0.3f, 1f, 0f, 1f),
                m1 = prim.hasColor1 ? (Vector4)prim.color1[i1] : new Vector4(0.3f, 1f, 0f, 1f),
                m2 = prim.hasColor1 ? (Vector4)prim.color1[i2] : new Vector4(0.3f, 1f, 0f, 1f),
                uv0 = prim.uv0 != null ? prim.uv0[i0] : Vector2.zero,
                uv1 = prim.uv0 != null ? prim.uv0[i1] : Vector2.zero,
                uv2 = prim.uv0 != null ? prim.uv0[i2] : Vector2.zero,
                submesh = 0
            });
        }

        // Subdivide 1->4 once for crisp Low Poly facet wave & rain ripple resolution (172 -> 688 tris)
        tris = SubdivideTriangles(tris, _ => true);

        var pos = new List<Vector3>(tris.Count * 3);
        var norm = new List<Vector3>(tris.Count * 3);
        var col = new List<Color>(tris.Count * 3);
        var uv0 = new List<Vector2>(tris.Count * 3);
        var uv1 = new List<Vector4>(tris.Count * 3);
        var indices = new int[tris.Count * 3];

        for (int i = 0; i < tris.Count; i++)
        {
            var tr = tris[i];
            int o = i * 3;
            pos.Add(tr.p0); pos.Add(tr.p1); pos.Add(tr.p2);
            norm.Add(Vector3.up); norm.Add(Vector3.up); norm.Add(Vector3.up);
            col.Add(tr.c0); col.Add(tr.c1); col.Add(tr.c2);
            uv0.Add(tr.uv0); uv0.Add(tr.uv1); uv0.Add(tr.uv2);
            uv1.Add(tr.m0); uv1.Add(tr.m1); uv1.Add(tr.m2);
            indices[o] = o; indices[o + 1] = o + 1; indices[o + 2] = o + 2;
        }

        var mesh = new Mesh { name = "Lake_WaterPlane_Subdivided" };
        mesh.SetVertices(pos);
        mesh.SetNormals(norm);
        mesh.SetColors(col);
        mesh.SetUVs(0, uv0);
        mesh.SetUVs(1, uv1);
        mesh.SetTriangles(indices, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    public static Mesh BuildCuratedPuddlesMesh(PuddleSpec[] puddles, SpatialTriGridXZ terrainSampler)
    {
        var pos = new List<Vector3>();
        var norm = new List<Vector3>();
        var col = new List<Color>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector4>(); // x=edgeFactor [0 center..1 outer], y=hollowDepth, z=puddleId, w=scaleRef
        var tris = new List<int>();

        for (int pid = 0; pid < puddles.Length; pid++)
        {
            var pd = puddles[pid];
            float yWater = pd.surfaceY;
            Vector3 center = new Vector3(pd.cx, yWater, pd.cz);
            float cosA = Mathf.Cos(pd.angleRad), sinA = Mathf.Sin(pd.angleRad);

            // Inner core ring (0.55R) + outer perimeter ring (1.06R) overlapping terrain slope cleanly
            int sides = pd.sides;
            var midRing = new Vector3[sides];
            var outRing = new Vector3[sides];
            for (int s = 0; s < sides; s++)
            {
                float a = (s / (float)sides) * Mathf.PI * 2f;
                float jit = 0.86f + 0.24f * Hash2(pd.seed + s * 7, pid * 31 + s);
                float lx = Mathf.Cos(a) * pd.rx * jit;
                float lz = Mathf.Sin(a) * pd.rz * jit;
                float wx = pd.cx + lx * cosA - lz * sinA;
                float wz = pd.cz + lx * sinA + lz * cosA;
                midRing[s] = new Vector3(pd.cx + (wx - pd.cx) * 0.56f, yWater, pd.cz + (wz - pd.cz) * 0.56f);
                outRing[s] = new Vector3(pd.cx + (wx - pd.cx) * 1.04f, yWater, pd.cz + (wz - pd.cz) * 1.04f);
            }

            void EmitTri(Vector3 a, Vector3 b, Vector3 c, Vector4 va, Vector4 vb, Vector4 vc)
            {
                Vector3 n = Vector3.Cross(b - a, c - a).normalized;
                if (n.y < 0f) { var t = b; b = c; c = t; var vt = vb; vb = vc; vc = vt; }
                int idx = pos.Count;
                pos.Add(a); pos.Add(b); pos.Add(c);
                norm.Add(Vector3.up); norm.Add(Vector3.up); norm.Add(Vector3.up);
                col.Add(Color.white); col.Add(Color.white); col.Add(Color.white);
                uv0.Add(new Vector2(a.x, a.z)); uv0.Add(new Vector2(b.x, b.z)); uv0.Add(new Vector2(c.x, c.z));
                uv1.Add(va); uv1.Add(vb); uv1.Add(vc);
                tris.Add(idx); tris.Add(idx + 1); tris.Add(idx + 2);
            }

            for (int s = 0; s < sides; s++)
            {
                int ns = (s + 1) % sides;
                EmitTri(center, midRing[s], midRing[ns],
                    new Vector4(0.0f, pd.depth, pid, pd.rx),
                    new Vector4(0.45f, pd.depth * 0.7f, pid, pd.rx),
                    new Vector4(0.45f, pd.depth * 0.7f, pid, pd.rx));
                EmitTri(midRing[s], outRing[s], outRing[ns],
                    new Vector4(0.45f, pd.depth * 0.7f, pid, pd.rx),
                    new Vector4(1.0f, 0.0f, pid, pd.rx),
                    new Vector4(1.0f, 0.0f, pid, pd.rx));
                EmitTri(midRing[s], outRing[ns], midRing[ns],
                    new Vector4(0.45f, pd.depth * 0.7f, pid, pd.rx),
                    new Vector4(1.0f, 0.0f, pid, pd.rx),
                    new Vector4(0.45f, pd.depth * 0.7f, pid, pd.rx));
            }
        }

        var mesh = new Mesh { name = "LowPolyPuddles" };
        mesh.SetVertices(pos);
        mesh.SetNormals(norm);
        mesh.SetColors(col);
        mesh.SetUVs(0, uv0);
        mesh.SetUVs(1, uv1);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    public static Mesh BuildProceduralTuftMesh(string name, int blades, float height, float width)
    {
        var pos = new List<Vector3>();
        var norm = new List<Vector3>();
        var col = new List<Color>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector4>();
        var tris = new List<int>();

        for (int b = 0; b < blades; b++)
        {
            float ang = (b / (float)blades) * Mathf.PI * 2f + b * 0.37f;
            Vector3 r = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
            Vector3 f = new Vector3(-Mathf.Sin(ang), 0f, Mathf.Cos(ang));
            float h = height * (0.78f + 0.35f * Hash2(b, 17));
            Vector3 b0 = r * (width * 0.18f) - f * (width * 0.45f);
            Vector3 b1 = r * (width * 0.18f) + f * (width * 0.45f);
            Vector3 tip = r * (width * 0.85f) + Vector3.up * h;

            Vector3 n = Vector3.Cross(b1 - b0, tip - b0).normalized;
            if (n.y < 0f) n = -n;
            n = (n + Vector3.up * 0.65f).normalized;

            int o = pos.Count;
            pos.Add(b0); pos.Add(b1); pos.Add(tip);
            norm.Add(n); norm.Add(n); norm.Add(n);
            col.Add(new Color(0.28f, 0.34f, 0.18f, 1f));
            col.Add(new Color(0.28f, 0.34f, 0.18f, 1f));
            col.Add(new Color(0.45f, 0.52f, 0.24f, 1f));
            uv0.Add(new Vector2(0.1f, 0f)); uv0.Add(new Vector2(0.9f, 0f)); uv0.Add(new Vector2(0.5f, 1f));
            uv1.Add(new Vector4(0f, 0.5f, 0.65f, 1f));
            uv1.Add(new Vector4(0f, 0.5f, 0.65f, 1f));
            uv1.Add(new Vector4(1f, 1.0f, 1.0f, 1f));
            tris.Add(o); tris.Add(o + 1); tris.Add(o + 2);
            // Back side for wind angles
            int ob = pos.Count;
            pos.Add(b1); pos.Add(b0); pos.Add(tip);
            norm.Add(-n); norm.Add(-n); norm.Add(-n);
            col.Add(new Color(0.28f, 0.34f, 0.18f, 1f));
            col.Add(new Color(0.28f, 0.34f, 0.18f, 1f));
            col.Add(new Color(0.45f, 0.52f, 0.24f, 1f));
            uv0.Add(new Vector2(0.9f, 0f)); uv0.Add(new Vector2(0.1f, 0f)); uv0.Add(new Vector2(0.5f, 1f));
            uv1.Add(new Vector4(0f, 0.5f, 0.65f, 1f));
            uv1.Add(new Vector4(0f, 0.5f, 0.65f, 1f));
            uv1.Add(new Vector4(1f, 1.0f, 1.0f, 1f));
            tris.Add(ob); tris.Add(ob + 1); tris.Add(ob + 2);
        }

        var m = new Mesh { name = name };
        m.SetVertices(pos); m.SetNormals(norm); m.SetColors(col); m.SetUVs(0, uv0); m.SetUVs(1, uv1);
        m.SetTriangles(tris, 0); m.RecalculateBounds();
        return m;
    }

    public static Mesh BuildLowPolyPebbleMesh(string name, int seed, float radius)
    {
        // Faceted octahedron-like desert talus stone with flat bottom
        Vector3[] v =
        {
            new Vector3(0f, radius * 0.55f, 0f),
            new Vector3(radius * 0.92f, 0.02f, radius * 0.15f),
            new Vector3(radius * 0.12f, 0.02f, radius * 0.96f),
            new Vector3(-radius * 0.88f, 0.02f, -radius * 0.12f),
            new Vector3(-radius * 0.15f, 0.02f, -radius * 0.90f),
            new Vector3(0f, -radius * 0.22f, 0f)
        };
        for (int i = 0; i < v.Length; i++)
            v[i] += new Vector3((Hash2(seed + i, 3) - 0.5f) * radius * 0.28f, 0f, (Hash2(seed + i, 9) - 0.5f) * radius * 0.28f);

        int[] idx = {
            0,1,2, 0,2,3, 0,3,4, 0,4,1,
            5,2,1, 5,3,2, 5,4,3, 5,1,4
        };
        var pos = new List<Vector3>();
        var norm = new List<Vector3>();
        var col = new List<Color>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector4>();
        var tris = new List<int>();
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            Vector3 a = v[idx[t]], b = v[idx[t + 1]], c = v[idx[t + 2]];
            Vector3 n = Vector3.Cross(b - a, c - a).normalized;
            int o = pos.Count;
            pos.Add(a); pos.Add(b); pos.Add(c);
            norm.Add(n); norm.Add(n); norm.Add(n);
            col.Add(Color.white); col.Add(Color.white); col.Add(Color.white);
            uv0.Add(Vector2.zero); uv0.Add(Vector2.right); uv0.Add(Vector2.up);
            uv1.Add(new Vector4(0.3f, 0.8f, 0.5f, seed * 0.13f));
            uv1.Add(new Vector4(0.3f, 0.8f, 0.5f, seed * 0.13f));
            uv1.Add(new Vector4(0.3f, 0.8f, 0.5f, seed * 0.13f));
            tris.Add(o); tris.Add(o + 1); tris.Add(o + 2);
        }
        var m = new Mesh { name = name };
        m.SetVertices(pos); m.SetNormals(norm); m.SetColors(col); m.SetUVs(0, uv0); m.SetUVs(1, uv1);
        m.SetTriangles(tris, 0); m.RecalculateBounds();
        return m;
    }

    public static Mesh BuildCloudCanopyMesh()
    {
        // Sparse stylized low-poly desert cloud billboards high overhead for real directional cloud shadow breaking (shadow-only caster)
        var pos = new List<Vector3>();
        var norm = new List<Vector3>();
        var tris = new List<int>();
        var clouds = new[]
        {
            new Vector4(-85f, 210f, 32f, 52f),
            new Vector4(42f, 225f, -15f, 64f),
            new Vector4(-22f, 205f, -72f, 44f),
            new Vector4(115f, 240f, 75f, 70f),
            new Vector4(-140f, 235f, -35f, 62f),
        };
        foreach (var cl in clouds)
        {
            float r = cl.w;
            Vector3 c = new Vector3(cl.x, cl.y, cl.z);
            int seg = 7;
            int baseV = pos.Count;
            pos.Add(c);
            norm.Add(Vector3.down);
            for (int i = 0; i < seg; i++)
            {
                float a = (i / (float)seg) * Mathf.PI * 2f;
                float rr = r * (0.72f + 0.35f * Hash2(i, Mathf.RoundToInt(cl.x)));
                pos.Add(c + new Vector3(Mathf.Cos(a) * rr, 0f, Mathf.Sin(a) * rr * 0.68f));
                norm.Add(Vector3.down);
            }
            for (int i = 0; i < seg; i++)
            {
                int n = (i + 1) % seg;
                // Facing down toward ground so shadow casts cleanly downward from sun
                tris.Add(baseV); tris.Add(baseV + 1 + n); tris.Add(baseV + 1 + i);
            }
        }
        var m = new Mesh { name = "CloudShadowCanopy" };
        m.SetVertices(pos); m.SetNormals(norm); m.SetTriangles(tris, 0); m.RecalculateBounds();
        return m;
    }

    public static void GenerateScatterAndStressTankTransforms(
        SpatialTriGridXZ terrainSampler,
        SpatialTriGridXZ waterGrid,
        SpatialTriGridXZ roadGrid,
        PuddleSpec[] puddles,
        Vector3 heroPos,
        Vector3 rigPos,
        List<(Vector2 pos, float rad)> obstacles,
        out List<Matrix4x4> grassTransforms,
        out List<Matrix4x4> talusTransforms,
        out List<Matrix4x4> microPebbleTransforms,
        out List<Matrix4x4> stressTankTransforms)
    {
        grassTransforms = new List<Matrix4x4>(480);
        talusTransforms = new List<Matrix4x4>(180);
        microPebbleTransforms = new List<Matrix4x4>(300);
        stressTankTransforms = new List<Matrix4x4>(499);

        bool IsClearOfPuddles(float x, float z, float margin)
        {
            foreach (var p in puddles)
            {
                float dx = x - p.cx, dz = z - p.cz;
                float c = Mathf.Cos(p.angleRad), s = Mathf.Sin(p.angleRad);
                float lx = dx * c + dz * s, lz = -dx * s + dz * c;
                if ((lx * lx) / ((p.rx + margin) * (p.rx + margin)) + (lz * lz) / ((p.rz + margin) * (p.rz + margin)) < 1f)
                    return false;
            }
            return true;
        }

        bool IsClearOfObstacles(float x, float z, float extra)
        {
            if (Vector2.Distance(new Vector2(x, z), new Vector2(heroPos.x, heroPos.z)) < 5.5f + extra) return false;
            if (Vector2.Distance(new Vector2(x, z), new Vector2(rigPos.x, rigPos.z)) < 5.2f + extra) return false;
            foreach (var ob in obstacles)
                if (Vector2.Distance(new Vector2(x, z), ob.pos) < ob.rad + extra) return false;
            return true;
        }

        // 1) Grass tufts near lake shore & oasis zone
        var rng = new System.Random(20261123);
        int attempts = 0;
        while (grassTransforms.Count < 380 && attempts++ < 8000)
        {
            float x = Mathf.Lerp(-85f, 80f, (float)rng.NextDouble());
            float z = Mathf.Lerp(-72f, 65f, (float)rng.NextDouble());
            float wd = waterGrid.MinDistXZ(x, z, 28f);
            if (wd < 0.7f || wd > 24f) continue;
            if (roadGrid.MinDistXZ(x, z, 6f) < 2.2f) continue;
            if (!IsClearOfPuddles(x, z, 0.55f) || !IsClearOfObstacles(x, z, 0.5f)) continue;
            if (!terrainSampler.SampleHeight(x, z, out float y, out Vector3 n)) continue;
            if (y < -1.55f || n.y < 0.72f) continue;
            float sc = 0.55f + (float)rng.NextDouble() * 0.65f;
            float yaw = (float)rng.NextDouble() * 360f;
            grassTransforms.Add(Matrix4x4.TRS(new Vector3(x, y - 0.03f, z), Quaternion.FromToRotation(Vector3.up, n) * Quaternion.Euler(0f, yaw, 0f), new Vector3(sc, sc * (0.85f + 0.35f * (float)rng.NextDouble()), sc)));
        }

        // 2) Talus pebbles near rock bases & foreground
        attempts = 0;
        while (talusTransforms.Count < 180 && attempts++ < 6000)
        {
            float x = Mathf.Lerp(-120f, 125f, (float)rng.NextDouble());
            float z = Mathf.Lerp(-95f, 165f, (float)rng.NextDouble());
            if (waterGrid.MinDistXZ(x, z, 4f) < 1.8f || roadGrid.MinDistXZ(x, z, 5f) < 2.6f) continue;
            if (!IsClearOfPuddles(x, z, 0.5f) || !IsClearOfObstacles(x, z, 0.8f)) continue;
            if (!terrainSampler.SampleHeight(x, z, out float y, out Vector3 n)) continue;
            float sc = 0.45f + (float)rng.NextDouble() * 1.15f;
            talusTransforms.Add(Matrix4x4.TRS(new Vector3(x, y - 0.04f, z), Quaternion.Euler(0f, (float)rng.NextDouble() * 360f, 0f), new Vector3(sc, sc * 0.72f, sc * 0.9f)));
        }

        // 3) Near micro-pebbles around V3 foreground & roadside
        attempts = 0;
        while (microPebbleTransforms.Count < 300 && attempts++ < 6000)
        {
            float x = Mathf.Lerp(-25f, 65f, (float)rng.NextDouble());
            float z = Mathf.Lerp(-78f, -18f, (float)rng.NextDouble());
            if (waterGrid.MinDistXZ(x, z, 3f) < 1.2f || roadGrid.MinDistXZ(x, z, 4f) < 1.9f) continue;
            if (!IsClearOfPuddles(x, z, 0.35f) || !IsClearOfObstacles(x, z, 0.4f)) continue;
            if (!terrainSampler.SampleHeight(x, z, out float y, out _)) continue;
            float sc = 0.14f + (float)rng.NextDouble() * 0.24f;
            microPebbleTransforms.Add(Matrix4x4.TRS(new Vector3(x, y - 0.015f, z), Quaternion.Euler((float)rng.NextDouble() * 20f, (float)rng.NextDouble() * 360f, (float)rng.NextDouble() * 20f), new Vector3(sc, sc * 0.65f, sc * 0.95f)));
        }

        // 4) 499 shadow-casting stress tanks distributed in open desert basin & flanks around V1/V2/V4 sightlines
        var placedTankXZ = new List<Vector2>(500) { new Vector2(heroPos.x, heroPos.z) };
        attempts = 0;
        while (stressTankTransforms.Count < 499 && attempts++ < 25000)
        {
            // Cover both canyon basin and wider desert perimeter so 500 tanks read clearly in V1, V2, V4 without crowding V3 closeup
            bool nearWave = stressTankTransforms.Count < 160;
            float x = nearWave ? Mathf.Lerp(-135f, 145f, (float)rng.NextDouble()) : Mathf.Lerp(-260f, 260f, (float)rng.NextDouble());
            float z = nearWave ? Mathf.Lerp(-98f, 185f, (float)rng.NextDouble()) : Mathf.Lerp(-135f, 340f, (float)rng.NextDouble());

            // Never intrude into V1/V3 immediate camera foreground or LookDev rig view cone
            if (Mathf.Abs(x - 2f) < 16f && z < -120f) continue;
            if (x > 16f && x < 50f && z > -92f && z < -32f) continue;

            if (waterGrid.MinDistXZ(x, z, 8f) < 6.2f) continue;
            if (roadGrid.MinDistXZ(x, z, 8f) < 6.0f) continue;
            if (!IsClearOfPuddles(x, z, 2.5f) || !IsClearOfObstacles(x, z, 3.8f)) continue;

            bool tooClose = false;
            var p2 = new Vector2(x, z);
            for (int ti = 0; ti < placedTankXZ.Count; ti++)
            {
                if ((placedTankXZ[ti] - p2).sqrMagnitude < 7.5f * 7.5f) { tooClose = true; break; }
            }
            if (tooClose) continue;

            if (!terrainSampler.SampleHeight(x, z, out float y, out Vector3 n)) continue;
            if (n.y < 0.80f || y < -1.2f) continue;

            placedTankXZ.Add(p2);
            // Slightly fanned desert convoy/formation heading toward canyon north/east
            float yaw = -95f + ((float)rng.NextDouble() - 0.5f) * 48f;
            Quaternion q = Quaternion.FromToRotation(Vector3.up, n) * Quaternion.Euler(0f, yaw, 0f);
            stressTankTransforms.Add(Matrix4x4.TRS(new Vector3(x, y, z), q, Vector3.one));
        }
    }
}
