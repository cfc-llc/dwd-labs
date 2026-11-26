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

        public void Clear() { tris.Clear(); cells.Clear(); }

        public void AddMesh(Vector3[] pos, int[] indices, Matrix4x4 xform)
        {
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                AddTri(
                    xform.MultiplyPoint3x4(pos[indices[i]]),
                    xform.MultiplyPoint3x4(pos[indices[i + 1]]),
                    xform.MultiplyPoint3x4(pos[indices[i + 2]]));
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
                    if (!cells.TryGetValue(k, out var list)) { list = new List<int>(4); cells[k] = list; }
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

    sealed class SpatialPtGridXZ
    {
        readonly Dictionary<long, List<Vector2>> buckets = new Dictionary<long, List<Vector2>>();
        readonly float cell;

        public SpatialPtGridXZ(float cellSize) { cell = cellSize; }
        public bool IsEmpty => buckets.Count == 0;
        static long Key(int gx, int gz) => ((long)gx << 32) ^ (uint)gz;

        public void Add(Vector2 p)
        {
            long k = Key(Mathf.FloorToInt(p.x / cell), Mathf.FloorToInt(p.y / cell));
            if (!buckets.TryGetValue(k, out var l)) { l = new List<Vector2>(8); buckets[k] = l; }
            l.Add(p);
        }

        public void AddRange(IEnumerable<Vector2> pts)
        {
            foreach (var p in pts) Add(p);
        }

        public float MinDistSq(float px, float pz)
        {
            int gx = Mathf.FloorToInt(px / cell), gz = Mathf.FloorToInt(pz / cell);
            float best = 1e12f;
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (!buckets.TryGetValue(Key(gx + dx, gz + dz), out var l)) continue;
                    for (int i = 0; i < l.Count; i++)
                    {
                        float ddx = px - l[i].x, ddz = pz - l[i].y;
                        float d2 = ddx * ddx + ddz * ddz;
                        if (d2 < best) best = d2;
                    }
                }
            }
            return best;
        }
    }

    static float SmoothStep(float e0, float e1, float x)
    {
        float d = e1 - e0;
        if (Mathf.Abs(d) < 1e-6f) return x >= e1 ? 1f : 0f;
        float t = Mathf.Clamp01((x - e0) / d);
        return t * t * (3f - 2f * t);
    }

    static float Hash2(int x, int z)
    {
        uint n = (uint)(x * 374761393 + z * 668265263);
        n = (n ^ (n >> 13)) * 1274126177u;
        return ((n ^ (n >> 16)) & 0x00ffffffu) / 16777215f;
    }

    static float SimplexGrad2(int ix, int iz, float dx, float dz, int seed)
    {
        uint h = (uint)(ix * 374761393 + iz * 668265263 + seed * 1442695041);
        h = (h ^ (h >> 13)) * 1274126177u;
        float ang = (((h ^ (h >> 16)) & 0xFFFFu) / 65535f) * (Mathf.PI * 2f);
        return Mathf.Cos(ang) * dx + Mathf.Sin(ang) * dz;
    }

    static float SimplexNoise2D(float x, float z, int seed)
    {
        const float F2 = 0.3660254037844386f; // 0.5 * (sqrt(3) - 1)
        const float G2 = 0.21132486540518713f; // (3 - sqrt(3)) / 6
        float s = (x + z) * F2;
        int i = Mathf.FloorToInt(x + s);
        int j = Mathf.FloorToInt(z + s);
        float t = (i + j) * G2;
        float x0 = x - (i - t);
        float z0 = z - (j - t);
        int i1 = x0 > z0 ? 1 : 0;
        int j1 = x0 > z0 ? 0 : 1;
        float x1 = x0 - i1 + G2;
        float z1 = z0 - j1 + G2;
        float x2 = x0 - 1.0f + 2.0f * G2;
        float z2 = z0 - 1.0f + 2.0f * G2;

        float n0 = 0f, n1 = 0f, n2 = 0f;
        float t0 = 0.5f - x0 * x0 - z0 * z0;
        if (t0 > 0f) { t0 *= t0; n0 = t0 * t0 * SimplexGrad2(i, j, x0, z0, seed); }
        float t1 = 0.5f - x1 * x1 - z1 * z1;
        if (t1 > 0f) { t1 *= t1; n1 = t1 * t1 * SimplexGrad2(i + i1, j + j1, x1, z1, seed); }
        float t2 = 0.5f - x2 * x2 - z2 * z2;
        if (t2 > 0f) { t2 *= t2; n2 = t2 * t2 * SimplexGrad2(i + 1, j + 1, x2, z2, seed); }
        return Mathf.Clamp(70.0f * (n0 + n1 + n2), -1f, 1f);
    }

    public static float SignedFbm(float x, float z, int oct = 2, int seed = 801821)
    {
        float sum = 0f, amp = 1.0f, norm = 0f;
        for (int i = 0; i < oct; i++)
        {
            sum += amp * SimplexNoise2D(x, z, seed + i * 79);
            norm += amp;
            x *= 2.0f; z *= 2.0f;
            amp *= 0.5f;
        }
        return sum / Mathf.Max(0.001f, norm);
    }

    public static float SignedRidged(float x, float z, int oct = 2, int seed = 801899)
    {
        float sum = 0f, amp = 1.0f, norm = 0f;
        for (int i = 0; i < oct; i++)
        {
            float v = 1.0f - 2.0f * Mathf.Abs(SimplexNoise2D(x, z, seed + i * 97));
            sum += amp * v;
            norm += amp;
            x *= 2.0f; z *= 2.0f;
            amp *= 0.5f;
        }
        return sum / Mathf.Max(0.001f, norm);
    }

    static float DuneBroadWarped(float wx, float wz)
    {
        float dx = SimplexNoise2D(wx * 0.008f + 1.7f, wz * 0.008f - 2.3f, 801831) * 24.0f;
        float dz = SimplexNoise2D(wx * 0.008f - 4.1f, wz * 0.008f + 3.9f, 801857) * 24.0f;
        return SignedFbm((wx + dx) * 0.0075f, (wz + dz) * 0.0075f, 3, 801821);
    }

    public static bool PointInTriXZ(float px, float pz, Vector3 a, Vector3 b, Vector3 c)
    {
        float d1 = (px - b.x) * (a.z - b.z) - (a.x - b.x) * (pz - b.z);
        float d2 = (px - c.x) * (b.z - c.z) - (b.x - c.x) * (pz - c.z);
        float d3 = (px - a.x) * (c.z - a.z) - (c.x - a.x) * (pz - a.z);
        bool hasNeg = (d1 < 0f) || (d2 < 0f) || (d3 < 0f);
        bool hasPos = (d1 > 0f) || (d2 > 0f) || (d3 > 0f);
        return !(hasNeg && hasPos);
    }

    static float MinDistPtListSq(float px, float pz, List<Vector2> pts)
    {
        float best = 1e12f;
        for (int i = 0; i < pts.Count; i++)
        {
            float dx = px - pts[i].x, dz = pz - pts[i].y;
            float d2 = dx * dx + dz * dz;
            if (d2 < best) best = d2;
        }
        return best;
    }

    /// <summary>
    /// Dynamic-bounds 1024x2048 Danielsson 8SSEDT Road Distance-to-Desert & Outward Normal Mask:
    /// R = dEdgeMeters / 4.5f, G = outwardDir.x * 0.5 + 0.5, B = outwardDir.z * 0.5 + 0.5, A = 1.
    /// </summary>
    public static Texture2D BakeRoadSoilMaskPng(Stage8FGlbData rawGlb, string assetPath, out Vector4 worldRectMinMaxXZ)
    {
        var roadNode = rawGlb.nodes.Find(n => n.name == "Road_Network");
        var roadMesh = rawGlb.meshes[roadNode.meshIndex];

        float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
        foreach (var prim in roadMesh.primitives)
        {
            foreach (var vp in prim.positions)
            {
                if (vp.x < minX) minX = vp.x; if (vp.x > maxX) maxX = vp.x;
                if (vp.z < minZ) minZ = vp.z; if (vp.z > maxZ) maxZ = vp.z;
            }
        }
        minX -= 12f; maxX += 12f; minZ -= 12f; maxZ += 12f;
        worldRectMinMaxXZ = new Vector4(minX, minZ, maxX, maxZ);
        const int W = 1024, H = 2048;
        float pxM = (maxX - minX) / W;
        float sz = (maxZ - minZ) / H;

        var isRoad = new byte[W * H];

        for (int pi = 0; pi < roadMesh.primitives.Count; pi++)
        {
            var prim = roadMesh.primitives[pi];
            for (int t = 0; t + 2 < prim.indices.Length; t += 3)
            {
                Vector3 a = prim.positions[prim.indices[t]];
                Vector3 b = prim.positions[prim.indices[t + 1]];
                Vector3 c = prim.positions[prim.indices[t + 2]];
                float tMinX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)), tMaxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
                float tMinZ = Mathf.Min(a.z, Mathf.Min(b.z, c.z)), tMaxZ = Mathf.Max(a.z, Mathf.Max(b.z, c.z));
                int ix0 = Mathf.Clamp(Mathf.FloorToInt((tMinX - minX) / pxM) - 1, 0, W - 1);
                int ix1 = Mathf.Clamp(Mathf.CeilToInt((tMaxX - minX) / pxM) + 1, 0, W - 1);
                int iz0 = Mathf.Clamp(Mathf.FloorToInt((tMinZ - minZ) / sz) - 1, 0, H - 1);
                int iz1 = Mathf.Clamp(Mathf.CeilToInt((tMaxZ - minZ) / sz) + 1, 0, H - 1);
                for (int iz = iz0; iz <= iz1; iz++)
                {
                    float wz = minZ + (iz + 0.5f) * sz;
                    for (int ix = ix0; ix <= ix1; ix++)
                    {
                        float wx = minX + (ix + 0.5f) * pxM;
                        if (PointInTriXZ(wx, wz, a, b, c))
                            isRoad[iz * W + ix] = 1;
                    }
                }
            }
        }

        // 1-pixel morphological closing (dilate then erode) to seal any sub-pixel triangle seam
        var isDil = new byte[W * H];
        for (int py = 0; py < H; py++)
        {
            int ym = Mathf.Max(py - 1, 0), yp = Mathf.Min(py + 1, H - 1);
            int ro = py * W;
            for (int px = 0; px < W; px++)
            {
                int xm = Mathf.Max(px - 1, 0), xp = Mathf.Min(px + 1, W - 1);
                if (isRoad[ro + px] == 1 || isRoad[ro + xm] == 1 || isRoad[ro + xp] == 1 ||
                    isRoad[ym * W + px] == 1 || isRoad[ym * W + xm] == 1 || isRoad[ym * W + xp] == 1 ||
                    isRoad[yp * W + px] == 1 || isRoad[yp * W + xm] == 1 || isRoad[yp * W + xp] == 1)
                    isDil[ro + px] = 1;
            }
        }
        for (int py = 0; py < H; py++)
        {
            int ym = Mathf.Max(py - 1, 0), yp = Mathf.Min(py + 1, H - 1);
            int ro = py * W;
            for (int px = 0; px < W; px++)
            {
                int xm = Mathf.Max(px - 1, 0), xp = Mathf.Min(px + 1, W - 1);
                isRoad[ro + px] = (isDil[ro + px] == 1 && isDil[ro + xm] == 1 && isDil[ro + xp] == 1 &&
                                   isDil[ym * W + px] == 1 && isDil[ym * W + xm] == 1 && isDil[ym * W + xp] == 1 &&
                                   isDil[yp * W + px] == 1 && isDil[yp * W + xm] == 1 && isDil[yp * W + xp] == 1) ? (byte)1 : (byte)0;
            }
        }

        // Danielsson 8SSEDT: vector (dx, dy) points from road pixel -> nearest desert (isRoad == 0)
        var dxArr = new int[W * H];
        var dyArr = new int[W * H];
        var d2Arr = new int[W * H];
        for (int i = 0; i < W * H; i++)
        {
            if (isRoad[i] == 0) { dxArr[i] = 0; dyArr[i] = 0; d2Arr[i] = 0; }
            else { dxArr[i] = 9999; dyArr[i] = 9999; d2Arr[i] = 199960002; }
        }

        void TryNb(int idx, int ni, int ox, int oy, ref int bd2, ref int bdx, ref int bdy)
        {
            int cdx = dxArr[ni] + ox, cdy = dyArr[ni] + oy;
            int cd2 = cdx * cdx + cdy * cdy;
            if (cd2 < bd2) { bd2 = cd2; bdx = cdx; bdy = cdy; }
        }

        for (int py = 0; py < H; py++)
        {
            int ro = py * W;
            for (int px = 0; px < W; px++)
            {
                int idx = ro + px;
                if (isRoad[idx] == 0) continue;
                int bd2 = d2Arr[idx], bdx = dxArr[idx], bdy = dyArr[idx];
                if (px > 0) TryNb(idx, idx - 1, -1, 0, ref bd2, ref bdx, ref bdy);
                if (py > 0)
                {
                    int up = (py - 1) * W;
                    TryNb(idx, up + px, 0, -1, ref bd2, ref bdx, ref bdy);
                    if (px > 0) TryNb(idx, up + px - 1, -1, -1, ref bd2, ref bdx, ref bdy);
                    if (px + 1 < W) TryNb(idx, up + px + 1, 1, -1, ref bd2, ref bdx, ref bdy);
                }
                dxArr[idx] = bdx; dyArr[idx] = bdy; d2Arr[idx] = bd2;
            }
            for (int px = W - 2; px >= 0; px--)
            {
                int idx = ro + px;
                if (isRoad[idx] == 0) continue;
                int cdx = dxArr[idx + 1] + 1, cdy = dyArr[idx + 1];
                int cd2 = cdx * cdx + cdy * cdy;
                if (cd2 < d2Arr[idx]) { dxArr[idx] = cdx; dyArr[idx] = cdy; d2Arr[idx] = cd2; }
            }
        }
        for (int py = H - 1; py >= 0; py--)
        {
            int ro = py * W;
            for (int px = W - 1; px >= 0; px--)
            {
                int idx = ro + px;
                if (isRoad[idx] == 0) continue;
                int bd2 = d2Arr[idx], bdx = dxArr[idx], bdy = dyArr[idx];
                if (px + 1 < W) TryNb(idx, idx + 1, 1, 0, ref bd2, ref bdx, ref bdy);
                if (py + 1 < H)
                {
                    int dn = (py + 1) * W;
                    TryNb(idx, dn + px, 0, 1, ref bd2, ref bdx, ref bdy);
                    if (px + 1 < W) TryNb(idx, dn + px + 1, 1, 1, ref bd2, ref bdx, ref bdy);
                    if (px > 0) TryNb(idx, dn + px - 1, -1, 1, ref bd2, ref bdx, ref bdy);
                }
                dxArr[idx] = bdx; dyArr[idx] = bdy; d2Arr[idx] = bd2;
            }
            for (int px = 1; px < W; px++)
            {
                int idx = ro + px;
                if (isRoad[idx] == 0) continue;
                int cdx = dxArr[idx - 1] - 1, cdy = dyArr[idx - 1];
                int cd2 = cdx * cdx + cdy * cdy;
                if (cd2 < d2Arr[idx]) { dxArr[idx] = cdx; dyArr[idx] = cdy; d2Arr[idx] = cd2; }
            }
        }

        var pixels = new Color32[W * H];
        for (int py = 0; py < H; py++)
        {
            int ro = py * W;
            for (int px = 0; px < W; px++)
            {
                int idx = ro + px;
                if (isRoad[idx] == 1)
                {
                    float mx = dxArr[idx] * pxM, mz = dyArr[idx] * sz;
                    float distM = Mathf.Sqrt(mx * mx + mz * mz);
                    float rVal = Mathf.Clamp01(distM / 4.5f);
                    float invL = 1.0f / Mathf.Max(distM, 0.001f);
                    float gVal = Mathf.Clamp01((mx * invL) * 0.5f + 0.5f);
                    float bVal = Mathf.Clamp01((mz * invL) * 0.5f + 0.5f);
                    pixels[idx] = new Color32(
                        (byte)Mathf.RoundToInt(rVal * 255f),
                        (byte)Mathf.RoundToInt(gVal * 255f),
                        (byte)Mathf.RoundToInt(bVal * 255f),
                        255);
                }
                else
                {
                    float gxSum = 0f, gzSum = 0f;
                    int cnt = 0;
                    for (int oy = -1; oy <= 1; oy++)
                    {
                        int ny = py + oy; if (ny < 0 || ny >= H) continue;
                        for (int ox = -1; ox <= 1; ox++)
                        {
                            if (ox == 0 && oy == 0) continue;
                            int nx = px + ox; if (nx < 0 || nx >= W) continue;
                            int ni = ny * W + nx;
                            if (isRoad[ni] == 1)
                            {
                                float mx = dxArr[ni] * pxM, mz = dyArr[ni] * sz;
                                float dl = Mathf.Max(Mathf.Sqrt(mx * mx + mz * mz), 0.001f);
                                gxSum += mx / dl; gzSum += mz / dl; cnt++;
                            }
                        }
                    }
                    float gOut = 0.5f, bOut = 0.5f;
                    if (cnt > 0)
                    {
                        float gl = Mathf.Sqrt(gxSum * gxSum + gzSum * gzSum);
                        if (gl > 0.001f) { gOut = Mathf.Clamp01((gxSum / gl) * 0.5f + 0.5f); bOut = Mathf.Clamp01((gzSum / gl) * 0.5f + 0.5f); }
                    }
                    pixels[idx] = new Color32(0, (byte)Mathf.RoundToInt(gOut * 255f), (byte)Mathf.RoundToInt(bOut * 255f), 255);
                }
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

    /// <summary>
    /// Full-scene 1024x1024 linear RGBA8 oasis_biome_map covering all rocks (near mesas + far buttes), trees, water & roads.
    /// R = feathered oasis moisture/moss gradient, G = tight canopy litter humus, B = shore damp, A = rock pediment dust.
    /// </summary>
    public static Texture2D BakeOasisBiomeMapPng(
        List<Vector2> treePositions,
        List<Vector2> bushPositions,
        List<Vector2> waterPts,
        List<Vector2> roadPts,
        List<(float wx, float wz, float rad, float rockH)> rockFootprints,
        string assetPath,
        out Vector4 worldRectMinMaxXZ)
    {
        float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
        void Encap(float x, float z, float pad)
        {
            if (x - pad < minX) minX = x - pad; if (x + pad > maxX) maxX = x + pad;
            if (z - pad < minZ) minZ = z - pad; if (z + pad > maxZ) maxZ = z + pad;
        }
        foreach (var p in treePositions) Encap(p.x, p.y, 40f);
        foreach (var p in bushPositions) Encap(p.x, p.y, 20f);
        foreach (var p in waterPts) Encap(p.x, p.y, 40f);
        foreach (var p in roadPts) Encap(p.x, p.y, 40f);
        foreach (var rf in rockFootprints) Encap(rf.wx, rf.wz, rf.rad * 2.6f + 40f);
        if (minX > maxX) { minX = -220f; maxX = 220f; minZ = -180f; maxZ = 260f; }

        worldRectMinMaxXZ = new Vector4(minX, minZ, maxX, maxZ);
        const int W = 1024, H = 1024;
        float sx = (maxX - minX) / W, sz = (maxZ - minZ) / H;

        var treeGrid = new SpatialPtGridXZ(18f); treeGrid.AddRange(treePositions);
        var bushGrid = new SpatialPtGridXZ(12f); bushGrid.AddRange(bushPositions);
        var waterGrid = new SpatialPtGridXZ(12f); waterGrid.AddRange(waterPts);
        var roadGrid = new SpatialPtGridXZ(12f); roadGrid.AddRange(roadPts);

        var pixels = new Color32[W * H];
        for (int pz = 0; pz < H; pz++)
        {
            float wz = minZ + (pz + 0.5f) * sz;
            float edgeZ = SmoothStep(0f, 24f, pz) * SmoothStep(0f, 24f, H - 1 - pz);
            for (int px = 0; px < W; px++)
            {
                float wx = minX + (px + 0.5f) * sx;
                float edgeFade = edgeZ * SmoothStep(0f, 24f, px) * SmoothStep(0f, 24f, W - 1 - px);
                float dTree = treeGrid.IsEmpty ? 999f : Mathf.Sqrt(treeGrid.MinDistSq(wx, wz));
                float dBush = bushGrid.IsEmpty ? 999f : Mathf.Sqrt(bushGrid.MinDistSq(wx, wz));
                float dWater = waterGrid.IsEmpty ? 999f : Mathf.Sqrt(waterGrid.MinDistSq(wx, wz));
                float dRoad = roadGrid.IsEmpty ? 999f : Mathf.Sqrt(roadGrid.MinDistSq(wx, wz));

                float nearGrove = 1.0f - SmoothStep(4.0f, 26.0f, dTree);
                float wTree = 1.0f - SmoothStep(2.0f, 15.5f, dTree);
                float wBush = (1.0f - SmoothStep(0.8f, 4.6f, dBush)) * nearGrove * 0.65f;
                float wEastShore = (1.0f - SmoothStep(0.5f, 9.5f, dWater)) * nearGrove * 0.52f;
                float grassW = Mathf.Clamp01(Mathf.Max(wTree, Mathf.Max(wBush, wEastShore)))
                               * SmoothStep(3.2f, 5.6f, dRoad) * SmoothStep(-0.2f, 1.4f, dWater) * edgeFade;

                float humusW = Mathf.Clamp01(1.0f - SmoothStep(0.5f, 2.4f, dTree)) * SmoothStep(2.4f, 4.4f, dRoad) * edgeFade;
                float wetBelt = Mathf.Clamp01(1.0f - SmoothStep(0.0f, 3.8f, dWater)) * SmoothStep(2.6f, 4.2f, dRoad) * edgeFade;

                float dustApron = 0f;
                for (int ri = 0; ri < rockFootprints.Count; ri++)
                {
                    var rf = rockFootprints[ri];
                    float outerMul = rf.rockH >= 15f ? 2.45f : 1.75f;
                    float innerMul = rf.rockH >= 15f ? 0.65f : 0.78f;
                    float dx = wx - rf.wx, dz = wz - rf.wz;
                    if (Mathf.Abs(dx) > rf.rad * outerMul || Mathf.Abs(dz) > rf.rad * outerMul) continue;
                    float dr = Mathf.Sqrt(dx * dx + dz * dz);
                    if (dr < rf.rad * outerMul)
                        dustApron = Mathf.Max(dustApron, 1.0f - SmoothStep(rf.rad * innerMul, rf.rad * outerMul, dr));
                }
                dustApron *= edgeFade;

                pixels[pz * W + px] = new Color32(
                    (byte)Mathf.RoundToInt(grassW * 255f),
                    (byte)Mathf.RoundToInt(humusW * 255f),
                    (byte)Mathf.RoundToInt(wetBelt * 255f),
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(dustApron) * 255f));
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

    struct IndexedTri
    {
        public int a, b, c;
        public Vector3 macroN;
    }

    static ulong TriEdgeKey(int a, int b)
    {
        int lo = Mathf.Min(a, b), hi = Mathf.Max(a, b);
        return ((ulong)(uint)lo << 32) | (uint)hi;
    }

    static List<IndexedTri> SubdivideIndexedRedGreen(
        List<IndexedTri> src,
        Dictionary<ulong, int> splitEdges)
    {
        var outT = new List<IndexedTri>(src.Count * 2);
        for (int ti = 0; ti < src.Count; ti++)
        {
            var tr = src[ti];
            Vector3 mn = tr.macroN;
            int a = tr.a, b = tr.b, c = tr.c;
            ulong kAb = TriEdgeKey(a, b), kBc = TriEdgeKey(b, c), kCa = TriEdgeKey(c, a);
            bool sab = splitEdges.ContainsKey(kAb);
            bool sbc = splitEdges.ContainsKey(kBc);
            bool sca = splitEdges.ContainsKey(kCa);
            int cnt = (sab ? 1 : 0) + (sbc ? 1 : 0) + (sca ? 1 : 0);
            if (cnt == 0) outT.Add(tr);
            else if (cnt == 3)
            {
                int mab = splitEdges[kAb], mbc = splitEdges[kBc], mca = splitEdges[kCa];
                outT.Add(new IndexedTri { a = a, b = mab, c = mca, macroN = mn });
                outT.Add(new IndexedTri { a = mab, b = b, c = mbc, macroN = mn });
                outT.Add(new IndexedTri { a = mca, b = mbc, c = c, macroN = mn });
                outT.Add(new IndexedTri { a = mab, b = mbc, c = mca, macroN = mn });
            }
            else if (cnt == 2)
            {
                if (!sab) { int t0 = a; a = c; c = b; b = t0; }
                else if (!sca) { int t1 = a; a = b; b = c; c = t1; }
                int m1 = splitEdges[TriEdgeKey(a, b)], m2 = splitEdges[TriEdgeKey(c, a)];
                outT.Add(new IndexedTri { a = a, b = m1, c = m2, macroN = mn });
                outT.Add(new IndexedTri { a = m1, b = b, c = c, macroN = mn });
                outT.Add(new IndexedTri { a = m1, b = c, c = m2, macroN = mn });
            }
            else
            {
                if (sbc) { int t2 = a; a = b; b = c; c = t2; }
                else if (sca) { int t3 = a; a = c; c = b; b = t3; }
                int ms = splitEdges[TriEdgeKey(a, b)];
                outT.Add(new IndexedTri { a = a, b = ms, c = c, macroN = mn });
                outT.Add(new IndexedTri { a = ms, b = b, c = c, macroN = mn });
            }
        }
        return outT;
    }

    /// <summary>
    /// Two-Stage Monument Valley Terrain Sculpting + Dual-LOD Geomorph + Rock-Foot Aprons
    /// + Road Shoulder Drifts + Organic Smooth Beach + Watertight 0.65m Apron + Procedural Puddle Basins + 5-Ring Horizon Skirt.
    /// </summary>
    public static void BuildSculptedTerrainAndSkirt(
        Stage8FGlbData.MeshData rawTerrain,
        Stage8FGlbData.MeshData rawWater,
        SpatialTriGridXZ roadTriGrid,
        SpatialTriGridXZ fullRoadTriGrid,
        List<Vector2> roadPts,
        List<Vector2> roadTrackPts,
        List<Vector2> waterPts,
        List<(float wx, float wz, float rad, float rockH)> rockFootprints,
        List<Vector2> treeRawPts,
        Vector3 heroPos,
        Vector3 heroVehiclePos,
        Vector3 rigPos,
        float waterLevelY,
        Bounds waterBounds,
        Bounds roadBounds,
        Bounds playfieldBounds,
        out PuddleSpec[] puddles,
        out Mesh sculptedTerrainMesh,
        out Mesh horizonSkirtMesh,
        out SpatialTriGridXZ sculptedSampler)
    {
        var roadGrid = new SpatialPtGridXZ(18f); roadGrid.AddRange(roadPts);
        var trackGrid = new SpatialPtGridXZ(18f); trackGrid.AddRange(roadTrackPts);
        var waterGrid = new SpatialPtGridXZ(18f); waterGrid.AddRange(waterPts);
        var treeGrid = new SpatialPtGridXZ(12f); treeGrid.AddRange(treeRawPts);

        Vector2 playCenXZ = new Vector2(playfieldBounds.center.x, playfieldBounds.center.z);
        float playRadXZ = Mathf.Max(playfieldBounds.extents.x, playfieldBounds.extents.z);
        float wMinX = waterBounds.center.x - waterBounds.extents.x - 25f;
        float wMaxX = waterBounds.center.x + waterBounds.extents.x + 25f;
        float wMinZ = waterBounds.center.z - waterBounds.extents.z - 25f;
        float wMaxZ = waterBounds.center.z + waterBounds.extents.z + 25f;
        float rMinX = roadBounds.min.x - 16f, rMaxX = roadBounds.max.x + 16f;
        float rMinZ = roadBounds.min.z - 16f, rMaxZ = roadBounds.max.z + 16f;

        Vector3 tBMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        Vector3 tBMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
        foreach (var pr in rawTerrain.primitives)
            foreach (var vp in pr.positions)
            {
                tBMin = Vector3.Min(tBMin, vp);
                tBMax = Vector3.Max(tBMax, vp);
            }
        Bounds rawTerrainBounds = new Bounds((tBMin + tBMax) * 0.5f, tBMax - tBMin);

        // Build welded indexed vertex soup across submesh 0 (DesertSand) and submesh 1 (LakeBed)
        var pos = new List<Vector3>();
        var col = new List<Color>();
        var uv = new List<Vector2>();
        var vmap = new Dictionary<long, int>();
        var surfTris = new List<IndexedTri>[] { new List<IndexedTri>(), new List<IndexedTri>() };

        int AddWeldV(Vector3 wp, Color c, Vector2 u)
        {
            int ix = Mathf.RoundToInt(wp.x * 1000f), iy = Mathf.RoundToInt(wp.y * 1000f), iz = Mathf.RoundToInt(wp.z * 1000f);
            long k = ((long)ix << 42) ^ ((long)(iy & 0xFFFFF) << 21) ^ (uint)iz;
            if (vmap.TryGetValue(k, out int eid) && (pos[eid] - wp).sqrMagnitude < 1e-6f) return eid;
            int nid = pos.Count;
            pos.Add(wp); col.Add(c); uv.Add(u);
            vmap[k] = nid;
            return nid;
        }

        for (int si = 0; si < Mathf.Min(2, rawTerrain.primitives.Count); si++)
        {
            var prim = rawTerrain.primitives[si];
            int slot = prim.materialName == "Mat_LakeBed" ? 1 : (prim.materialName == "Mat_DesertSand" ? 0 : si);
            Vector3 gSum = Vector3.zero;
            for (int t = 0; t + 2 < prim.indices.Length; t += 3)
                gSum += Vector3.Cross(prim.positions[prim.indices[t + 1]] - prim.positions[prim.indices[t]],
                                      prim.positions[prim.indices[t + 2]] - prim.positions[prim.indices[t]]);
            bool flip = gSum.y < -0.05f;

            for (int t = 0; t + 2 < prim.indices.Length; t += 3)
            {
                int i0 = prim.indices[t];
                int i1 = flip ? prim.indices[t + 2] : prim.indices[t + 1];
                int i2 = flip ? prim.indices[t + 1] : prim.indices[t + 2];
                int v0 = AddWeldV(prim.positions[i0], prim.hasColor0 ? prim.color0[i0] : new Color(0.62f, 0.155f, 0.045f, 1f), prim.uv0 != null ? prim.uv0[i0] : Vector2.zero);
                int v1 = AddWeldV(prim.positions[i1], prim.hasColor0 ? prim.color0[i1] : new Color(0.62f, 0.155f, 0.045f, 1f), prim.uv0 != null ? prim.uv0[i1] : Vector2.zero);
                int v2 = AddWeldV(prim.positions[i2], prim.hasColor0 ? prim.color0[i2] : new Color(0.62f, 0.155f, 0.045f, 1f), prim.uv0 != null ? prim.uv0[i2] : Vector2.zero);
                if (v0 != v1 && v1 != v2 && v2 != v0)
                    surfTris[slot].Add(new IndexedTri { a = v0, b = v1, c = v2, macroN = Vector3.up });
            }
        }

        // STAGE A: Bold Macro Low-Poly Monument Valley Dune Skeleton (~12.5-18m facets)
        float duneOuterHalf = Mathf.Max(rawTerrainBounds.extents.x, rawTerrainBounds.extents.z) * 0.60f;
        var coarsePasses = new (float radFromPlay, float minYGate, float maxEdge, bool includeBank)[]
        {
            (duneOuterHalf, -0.15f, 18.0f, false),
            (Mathf.Max(playRadXZ * 2.1f, 240f), waterLevelY - 0.13f, 12.5f, true),
        };
        foreach (var cp in coarsePasses)
        {
            var splitEdges = new Dictionary<ulong, int>();
            int GetMidA(int ia, int ib)
            {
                ulong k = TriEdgeKey(ia, ib);
                if (splitEdges.TryGetValue(k, out int nid)) return nid;
                nid = pos.Count;
                pos.Add((pos[ia] + pos[ib]) * 0.5f);
                col.Add(Color.Lerp(col[ia], col[ib], 0.5f));
                uv.Add((uv[ia] + uv[ib]) * 0.5f);
                splitEdges[k] = nid;
                return nid;
            }
            foreach (var tri in surfTris[0])
            {
                Vector3 pa = pos[tri.a], pb = pos[tri.b], pc = pos[tri.c];
                Vector3 cent = (pa + pb + pc) / 3f;
                if (Vector2.Distance(new Vector2(cent.x, cent.z), playCenXZ) < cp.radFromPlay &&
                    pa.y > cp.minYGate && pb.y > cp.minYGate && pc.y > cp.minYGate)
                {
                    if (Vector2.Distance(new Vector2(pa.x, pa.z), new Vector2(pb.x, pb.z)) > cp.maxEdge) GetMidA(tri.a, tri.b);
                    if (Vector2.Distance(new Vector2(pb.x, pb.z), new Vector2(pc.x, pc.z)) > cp.maxEdge) GetMidA(tri.b, tri.c);
                    if (Vector2.Distance(new Vector2(pc.x, pc.z), new Vector2(pa.x, pa.z)) > cp.maxEdge) GetMidA(tri.c, tri.a);
                }
            }
            surfTris[0] = SubdivideIndexedRedGreen(surfTris[0], splitEdges);
            surfTris[1] = SubdivideIndexedRedGreen(surfTris[1], splitEdges);
        }

        var isSandV = new bool[pos.Count * 24 + 4096];
        var isBedV = new bool[pos.Count * 24 + 4096];
        void MarkSets()
        {
            if (isSandV.Length < pos.Count) { Array.Resize(ref isSandV, pos.Count + 4096); Array.Resize(ref isBedV, pos.Count + 4096); }
            Array.Clear(isSandV, 0, pos.Count); Array.Clear(isBedV, 0, pos.Count);
            foreach (var t in surfTris[0]) { isSandV[t.a] = true; isSandV[t.b] = true; isSandV[t.c] = true; }
            foreach (var t in surfTris[1]) { isBedV[t.a] = true; isBedV[t.b] = true; isBedV[t.c] = true; }
        }
        MarkSets();

        var outerCols = new List<Color>();
        float outerRimDist = Mathf.Max(rawTerrainBounds.extents.x, rawTerrainBounds.extents.z) * 0.72f;
        float midRefineDist = Mathf.Max(playRadXZ * 1.9f, 220f);
        for (int i = 0; i < pos.Count; i++)
        {
            Vector3 p = pos[i];
            float dPlay = Vector2.Distance(new Vector2(p.x, p.z), playCenXZ);
            if (dPlay > outerRimDist) outerCols.Add(col[i]);

            if (isBedV[i] && !isSandV[i] && p.y < waterLevelY - 0.07f)
            {
                float dWRim = Mathf.Sqrt(waterGrid.MinDistSq(p.x, p.z));
                float depthN = 0.5f + 0.5f * DuneBroadWarped(p.x * 2.2f, p.z * 2.2f);
                float basinDepth = Mathf.Lerp(waterLevelY - 0.20f, waterLevelY - 3.80f, SmoothStep(0.5f, 16.0f, dWRim)) - depthN * 0.55f;
                p.y = Mathf.Min(p.y, basinDepth);
                pos[i] = p;
                col[i] = Color.Lerp(col[i], new Color(0.54f, 0.21f, 0.085f, 1f), 0.35f);
                continue;
            }

            if (p.y < -0.85f || dPlay > outerRimDist * 0.90f) continue;

            float dRoad = Mathf.Sqrt(roadGrid.MinDistSq(p.x, p.z));
            float dWater = Mathf.Sqrt(waterGrid.MinDistSq(p.x, p.z));
            float dHero = Vector2.Distance(new Vector2(p.x, p.z), new Vector2(heroPos.x, heroPos.z));
            float dHeroVeh = Vector2.Distance(new Vector2(p.x, p.z), new Vector2(heroVehiclePos.x, heroVehiclePos.z));
            float dRig = Vector2.Distance(new Vector2(p.x, p.z), new Vector2(rigPos.x, rigPos.z));
            float mask = SmoothStep(4.6f, 13.5f, dRoad) * SmoothStep(2.4f, 7.5f, dWater)
                       * SmoothStep(7.5f, 13.0f, dHero) * SmoothStep(10.0f, 16.0f, dHeroVeh) * SmoothStep(7.0f, 12.5f, dRig);

            if (mask > 0.35f && dPlay < midRefineDist && !isBedV[i])
            {
                float jx = (Mathf.Repeat(Mathf.Sin(p.x * 12.9898f + p.z * 78.233f) * 43758.5453f, 1f) - 0.5f) * 1.25f;
                float jz = (Mathf.Repeat(Mathf.Sin(p.x * 39.3467f + p.z * 11.135f) * 24634.6345f, 1f) - 0.5f) * 1.25f;
                p.x += jx * mask;
                p.z += jz * mask;
            }

            float dTreeOasis = treeGrid.IsEmpty ? 999f : Mathf.Sqrt(treeGrid.MinDistSq(p.x, p.z));
            float oasisScale = Mathf.Lerp(0.55f, 1.0f, SmoothStep(12f, 36f, dTreeOasis));

            float apronLift = 0f;
            for (int rfi = 0; rfi < rockFootprints.Count; rfi++)
            {
                var rf = rockFootprints[rfi];
                float dR = Vector2.Distance(new Vector2(p.x, p.z), new Vector2(rf.wx, rf.wz));
                if (rf.rockH >= 16.0f && dR < rf.rad * 2.75f)
                {
                    float apronT = Mathf.Pow(1.0f - SmoothStep(rf.rad * 0.55f, rf.rad * 2.70f, dR), 1.30f);
                    float wMod = 0.75f + 0.40f * (0.5f + 0.5f * DuneBroadWarped(p.x * 1.5f, p.z * 1.5f));
                    apronLift = Mathf.Max(apronLift, Mathf.Clamp(rf.rockH * 0.14f, 2.2f, 4.6f) * apronT * wMod);
                }
                else if (rf.rockH >= 4.5f && dR < rf.rad * 2.15f)
                {
                    float apronT = Mathf.Pow(1.0f - SmoothStep(rf.rad * 0.62f, rf.rad * 2.10f, dR), 1.25f);
                    float wMod = 0.72f + 0.40f * (0.5f + 0.5f * DuneBroadWarped(p.x * 1.8f, p.z * 1.8f));
                    apronLift = Mathf.Max(apronLift, Mathf.Clamp(rf.rockH * 0.18f, 1.1f, 3.0f) * apronT * wMod);
                }
                else if (dR < rf.rad * 1.90f)
                {
                    float apronT = 1.0f - SmoothStep(rf.rad * 0.72f, rf.rad * 1.85f, dR);
                    float wMod = 0.70f + 0.45f * (0.5f + 0.5f * DuneBroadWarped(p.x * 2.0f, p.z * 2.0f));
                    apronLift = Mathf.Max(apronLift, Mathf.Clamp(rf.rad * 0.18f, 0.35f, 0.85f) * apronT * wMod);
                }
            }

            float duneW = Mathf.Lerp(2.35f, 6.20f, SmoothStep(40.0f, 380.0f, Mathf.Sqrt(p.x * p.x + p.z * p.z)));
            float bVal = DuneBroadWarped(p.x, p.z);
            float rVal = SignedRidged(p.x * 0.0155f, p.z * 0.0155f, 2, 801899);
            float duneH = (bVal * 1.15f + (rVal - 0.32f) * 0.75f) * duneW * oasisScale;

            float treeMound = 0f;
            if (!treeGrid.IsEmpty)
            {
                float dTSq = treeGrid.MinDistSq(p.x, p.z);
                if (dTSq < 4.84f)
                    treeMound = 0.22f * Mathf.Exp(-dTSq / 1.45f) * SmoothStep(2.2f, 4.2f, dRoad) * SmoothStep(1.6f, 3.0f, dWater);
            }

            if (mask > 0.01f || treeMound > 0.005f)
            {
                p.y = Mathf.Max(p.y + (duneH + apronLift) * mask + treeMound, -0.95f);
                pos[i] = p;
            }

            if (!isBedV[i])
            {
                float crestT = Mathf.Clamp01((duneH + 1.5f) * 0.25f);
                float mul = Mathf.Lerp(0.91f, 1.07f, crestT);
                Color bc = new Color(col[i].r * mul, col[i].g * mul, col[i].b * mul, col[i].a);
                if (apronLift > 0.45f)
                {
                    float aw = Mathf.Clamp(apronLift * 0.08f, 0f, 0.42f);
                    bc = Color.Lerp(bc, new Color(bc.r * 0.95f, bc.g * 0.88f, bc.b * 0.84f, bc.a), aw);
                }
                col[i] = new Color(Mathf.Clamp01(bc.r), Mathf.Clamp01(bc.g), Mathf.Clamp01(bc.b), bc.a);
            }
        }

        // Snapshot exact Stage A flat macro normals BEFORE Stage B
        for (int sIdx = 0; sIdx < 2; sIdx++)
        {
            for (int ti = 0; ti < surfTris[sIdx].Count; ti++)
            {
                var tr = surfTris[sIdx][ti];
                Vector3 p0 = pos[tr.a], p1 = pos[tr.b], p2 = pos[tr.c];
                Vector3 fn = Vector3.Cross(p1 - p0, p2 - p0);
                if (fn.y < 0f) fn = -fn;
                tr.macroN = fn.sqrMagnitude > 1e-10f ? fn.normalized : Vector3.up;
                surfTris[sIdx][ti] = tr;
            }
        }
        var posMacro = new List<Vector3>(pos);

        // STAGE B: Dual-LOD Hierarchical Sub-Facet Subdivision (fine close-up oasis/dunes -> coarse macro distant dunes)
        var nearPasses = new (float radFromPlay, float maxEdge, bool includeBank)[]
        {
            (Mathf.Max(playRadXZ * 1.75f, 195f), 5.4f, true),
            (Mathf.Max(playRadXZ * 1.25f, 130f), 2.6f, true),
            (Mathf.Max(playRadXZ * 0.92f, 94f),  1.45f, true),
        };
        foreach (var np in nearPasses)
        {
            float minYGate = np.includeBank ? (waterLevelY - 0.13f) : -0.15f;
            var splitEdges = new Dictionary<ulong, int>();
            int GetMidB(int ia, int ib)
            {
                ulong k = TriEdgeKey(ia, ib);
                if (splitEdges.TryGetValue(k, out int nid)) return nid;
                nid = pos.Count;
                pos.Add((pos[ia] + pos[ib]) * 0.5f);
                posMacro.Add((posMacro[ia] + posMacro[ib]) * 0.5f);
                col.Add(Color.Lerp(col[ia], col[ib], 0.5f));
                uv.Add((uv[ia] + uv[ib]) * 0.5f);
                splitEdges[k] = nid;
                return nid;
            }
            foreach (var tri in surfTris[0])
            {
                Vector3 pa = pos[tri.a], pb = pos[tri.b], pc = pos[tri.c];
                Vector3 cent = (pa + pb + pc) / 3f;
                if (Vector2.Distance(new Vector2(cent.x, cent.z), playCenXZ) < np.radFromPlay)
                {
                    bool inLakeZone = np.includeBank && cent.x > wMinX && cent.x < wMaxX && cent.z > wMinZ && cent.z < wMaxZ;
                    float mg = inLakeZone ? (waterLevelY - 1.0f) : minYGate;
                    if (pa.y > mg && pb.y > mg && pc.y > mg)
                    {
                        float lab = inLakeZone ? Vector3.Distance(pa, pb) : Vector2.Distance(new Vector2(pa.x, pa.z), new Vector2(pb.x, pb.z));
                        float lbc = inLakeZone ? Vector3.Distance(pb, pc) : Vector2.Distance(new Vector2(pb.x, pb.z), new Vector2(pc.x, pc.z));
                        float lca = inLakeZone ? Vector3.Distance(pc, pa) : Vector2.Distance(new Vector2(pc.x, pc.z), new Vector2(pa.x, pa.z));
                        if (lab > np.maxEdge) GetMidB(tri.a, tri.b);
                        if (lbc > np.maxEdge) GetMidB(tri.b, tri.c);
                        if (lca > np.maxEdge) GetMidB(tri.c, tri.a);
                    }
                }
            }
            if (np.includeBank)
            {
                foreach (var tri in surfTris[1])
                {
                    Vector3 pa = pos[tri.a], pb = pos[tri.b], pc = pos[tri.c];
                    Vector3 cent = (pa + pb + pc) / 3f;
                    if (cent.x > wMinX && cent.x < wMaxX && cent.z > wMinZ && cent.z < wMaxZ &&
                        Mathf.Max(pa.y, Mathf.Max(pb.y, pc.y)) > (waterLevelY - 1.30f))
                    {
                        if (Vector3.Distance(pa, pb) > np.maxEdge) GetMidB(tri.a, tri.b);
                        if (Vector3.Distance(pb, pc) > np.maxEdge) GetMidB(tri.b, tri.c);
                        if (Vector3.Distance(pc, pa) > np.maxEdge) GetMidB(tri.c, tri.a);
                    }
                }
            }
            surfTris[0] = SubdivideIndexedRedGreen(surfTris[0], splitEdges);
            surfTris[1] = SubdivideIndexedRedGreen(surfTris[1], splitEdges);
        }

        // Targeted multi-pass road-corridor & shoulder refinement across dynamic road bounds
        foreach (float passMaxEdge in new[] { 4.2f, 2.2f, 1.15f })
        {
            var reSplits = new Dictionary<ulong, int>();
            int GetMidR(int ia, int ib)
            {
                ulong k = TriEdgeKey(ia, ib);
                if (reSplits.TryGetValue(k, out int nid)) return nid;
                nid = pos.Count;
                pos.Add((pos[ia] + pos[ib]) * 0.5f);
                posMacro.Add((posMacro[ia] + posMacro[ib]) * 0.5f);
                col.Add(Color.Lerp(col[ia], col[ib], 0.5f));
                uv.Add((uv[ia] + uv[ib]) * 0.5f);
                reSplits[k] = nid;
                return nid;
            }
            foreach (var tri in surfTris[0])
            {
                Vector3 pa = pos[tri.a], pb = pos[tri.b], pc = pos[tri.c];
                Vector3 cent = (pa + pb + pc) / 3f;
                bool inPlayCorridor = Vector2.Distance(new Vector2(cent.x, cent.z), playCenXZ) < playRadXZ + 55f;
                if (passMaxEdge < 1.5f && !inPlayCorridor) continue;
                float radGate = passMaxEdge > 3.0f ? 10.5f : 7.0f;
                float curMax = inPlayCorridor ? passMaxEdge : Mathf.Max(passMaxEdge, 1.95f);
                if (cent.x > rMinX && cent.x < rMaxX && cent.z > rMinZ && cent.z < rMaxZ &&
                    pa.y > -0.15f && pb.y > -0.15f && pc.y > -0.15f &&
                    roadGrid.MinDistSq(cent.x, cent.z) < radGate * radGate)
                {
                    if (Vector2.Distance(new Vector2(pa.x, pa.z), new Vector2(pb.x, pb.z)) > curMax) GetMidR(tri.a, tri.b);
                    if (Vector2.Distance(new Vector2(pb.x, pb.z), new Vector2(pc.x, pc.z)) > curMax) GetMidR(tri.b, tri.c);
                    if (Vector2.Distance(new Vector2(pc.x, pc.z), new Vector2(pa.x, pa.z)) > curMax) GetMidR(tri.c, tri.a);
                }
            }
            surfTris[0] = SubdivideIndexedRedGreen(surfTris[0], reSplits);
            surfTris[1] = SubdivideIndexedRedGreen(surfTris[1], reSplits);
        }

        // Dense shoreline contour from all Mat_LakeBed boundary edges around the lake
        var shoreGrid = new SpatialPtGridXZ(12f);
        {
            var bedWmap = new Dictionary<long, int>();
            var bedWpos = new List<Vector3>();
            var bedEcnt = new Dictionary<ulong, int>();
            int GetBedW(Vector3 p)
            {
                int ix = Mathf.RoundToInt(p.x * 100f), iy = Mathf.RoundToInt(p.y * 100f), iz = Mathf.RoundToInt(p.z * 100f);
                long wk = ((long)ix << 42) ^ ((long)(iy & 0xFFFFF) << 21) ^ (uint)iz;
                if (bedWmap.TryGetValue(wk, out int id)) return id;
                id = bedWpos.Count; bedWpos.Add(p); bedWmap[wk] = id; return id;
            }
            foreach (var tri in surfTris[1])
            {
                int w0 = GetBedW(pos[tri.a]), w1 = GetBedW(pos[tri.b]), w2 = GetBedW(pos[tri.c]);
                foreach (ulong ek in new[] { TriEdgeKey(w0, w1), TriEdgeKey(w1, w2), TriEdgeKey(w2, w0) })
                    bedEcnt[ek] = bedEcnt.TryGetValue(ek, out int c) ? c + 1 : 1;
            }
            foreach (var kv in bedEcnt)
            {
                if (kv.Value != 1) continue;
                int ea = (int)(kv.Key >> 32), eb = (int)(kv.Key & 0xffffffff);
                Vector3 p0 = bedWpos[ea], p1 = bedWpos[eb], mid = (p0 + p1) * 0.5f;
                if (mid.x > wMinX && mid.x < wMaxX && mid.z > wMinZ && mid.z < wMaxZ)
                {
                    Vector2 a2 = new Vector2(p0.x, p0.z), b2 = new Vector2(p1.x, p1.z);
                    int steps = Mathf.Clamp(Mathf.CeilToInt(Vector2.Distance(a2, b2) / 0.35f), 1, 16);
                    for (int s = 0; s <= steps; s++) shoreGrid.Add(Vector2.Lerp(a2, b2, s / (float)steps));
                }
            }
        }

        // Fine shoreline 1.25m refinement across BOTH DesertSand & LakeBed so sandy beach has zero brick-wall polygons
        if (!shoreGrid.IsEmpty)
        {
            var shSplits = new Dictionary<ulong, int>();
            int GetMidS(int ia, int ib)
            {
                ulong k = TriEdgeKey(ia, ib);
                if (shSplits.TryGetValue(k, out int nid)) return nid;
                nid = pos.Count;
                pos.Add((pos[ia] + pos[ib]) * 0.5f);
                posMacro.Add((posMacro[ia] + posMacro[ib]) * 0.5f);
                col.Add(Color.Lerp(col[ia], col[ib], 0.5f));
                uv.Add((uv[ia] + uv[ib]) * 0.5f);
                shSplits[k] = nid;
                return nid;
            }
            for (int si = 0; si < 2; si++)
            {
                foreach (var tri in surfTris[si])
                {
                    Vector3 pa = pos[tri.a], pb = pos[tri.b], pc = pos[tri.c];
                    Vector3 cent = (pa + pb + pc) / 3f;
                    if (cent.x > wMinX && cent.x < wMaxX && cent.z > wMinZ && cent.z < wMaxZ &&
                        shoreGrid.MinDistSq(cent.x, cent.z) < 6.5f * 6.5f)
                    {
                        if (Vector3.Distance(pa, pb) > 1.25f) GetMidS(tri.a, tri.b);
                        if (Vector3.Distance(pb, pc) > 1.25f) GetMidS(tri.b, tri.c);
                        if (Vector3.Distance(pc, pa) > 1.25f) GetMidS(tri.c, tri.a);
                    }
                }
            }
            surfTris[0] = SubdivideIndexedRedGreen(surfTris[0], shSplits);
            surfTris[1] = SubdivideIndexedRedGreen(surfTris[1], shSplits);
        }

        MarkSets();

        // Post-subdivision unified organic beach slope + lakebed basin (eliminates brick wall rim cleanly)
        for (int i = 0; i < pos.Count; i++)
        {
            Vector3 p = pos[i];
            if (!shoreGrid.IsEmpty && p.x > wMinX - 8f && p.x < wMaxX + 8f && p.z > wMinZ - 8f && p.z < wMaxZ + 8f)
            {
                float dSh = Mathf.Sqrt(shoreGrid.MinDistSq(p.x, p.z));
                if (dSh < 6.2f)
                {
                    float dRoad = Mathf.Sqrt(roadGrid.MinDistSq(p.x, p.z));
                    if (dRoad > 0.45f)
                    {
                        float roadGuard = SmoothStep(0.45f, 1.55f, dRoad);
                        bool isInner = isBedV[i] && !isSandV[i];
                        float sd = isInner ? -dSh : dSh;
                        float wobW = (1.0f - SmoothStep(1.0f, 5.8f, dSh)) * roadGuard;
                        float wxOff = (SignedFbm(p.x * 0.00105f + 0.24f, p.z * 0.00105f - 0.11f, 2, 801821) * 1.15f +
                                       SignedFbm(p.x * 0.00315f - 0.05f, p.z * 0.00315f + 0.14f, 2, 801841) * 0.42f) * wobW;
                        float wzOff = (SignedFbm(p.x * 0.00105f - 0.14f, p.z * 0.00105f + 0.32f, 2, 801863) * 1.15f +
                                       SignedFbm(p.x * 0.00315f + 0.17f, p.z * 0.00315f - 0.09f, 2, 801887) * 0.42f) * wobW;
                        p.x += wxOff; p.z += wzOff;
                        float beachN = DuneBroadWarped(p.x * 0.55f + 11.4f, p.z * 0.55f - 7.2f) * 0.48f +
                                       DuneBroadWarped(p.x * 1.65f - 5.1f, p.z * 1.65f + 8.3f) * 0.18f;
                        float targetY = Mathf.Lerp(waterLevelY - 1.30f, waterLevelY + 1.90f, SmoothStep(-5.8f, 4.2f, sd + beachN));
                        float shoreBlend = sd > 0f ? (1.0f - SmoothStep(2.4f, 5.2f, dSh)) : (1.0f - SmoothStep(3.8f, 6.2f, dSh));
                        p.y = Mathf.Lerp(p.y, targetY, shoreBlend * roadGuard);
                        pos[i] = p;
                        posMacro[i] = p;
                    }
                }
            }
            if (isBedV[i] && !isSandV[i] && p.y < waterLevelY - 0.07f)
            {
                float dWRim = Mathf.Sqrt(waterGrid.MinDistSq(p.x, p.z));
                float depthN = 0.5f + 0.5f * DuneBroadWarped(p.x * 2.2f, p.z * 2.2f);
                float basinDepth = Mathf.Lerp(waterLevelY - 0.20f, waterLevelY - 3.80f, SmoothStep(0.5f, 16.0f, dWRim)) - depthN * 0.55f;
                if (!shoreGrid.IsEmpty)
                {
                    float dSh2 = Mathf.Sqrt(shoreGrid.MinDistSq(p.x, p.z));
                    p.y = Mathf.Lerp(p.y, Mathf.Min(p.y, basinDepth), SmoothStep(4.0f, 7.5f, dSh2));
                }
                else p.y = Mathf.Min(p.y, basinDepth);
                pos[i] = p;
                posMacro[i] = p;
            }
        }

        // Watertight 0.65m outward shoreline apron on Mat_LakeBed tucked -5cm underneath Mat_DesertSand
        {
            var bedWmap2 = new Dictionary<long, int>();
            var bedEcnt2 = new Dictionary<ulong, int>();
            var bedEdges2 = new Dictionary<ulong, (int va, int vb, int vc, int wa, int wb)>();
            int GetBedW2(Vector3 p)
            {
                int ix = Mathf.RoundToInt(p.x * 100f), iy = Mathf.RoundToInt(p.y * 100f), iz = Mathf.RoundToInt(p.z * 100f);
                long wk = ((long)ix << 42) ^ ((long)(iy & 0xFFFFF) << 21) ^ (uint)iz;
                if (bedWmap2.TryGetValue(wk, out int id)) return id;
                id = bedWmap2.Count; bedWmap2[wk] = id; return id;
            }
            foreach (var tri in surfTris[1])
            {
                int[] v = { tri.a, tri.b, tri.c };
                int[] w = { GetBedW2(pos[tri.a]), GetBedW2(pos[tri.b]), GetBedW2(pos[tri.c]) };
                int[,] eps = { { 0, 1, 2 }, { 1, 2, 0 }, { 2, 0, 1 } };
                for (int e = 0; e < 3; e++)
                {
                    int wa = w[eps[e, 0]], wb = w[eps[e, 1]];
                    ulong ek = TriEdgeKey(wa, wb);
                    bedEcnt2[ek] = bedEcnt2.TryGetValue(ek, out int c) ? c + 1 : 1;
                    bedEdges2[ek] = (v[eps[e, 0]], v[eps[e, 1]], v[eps[e, 2]], wa, wb);
                }
            }
            var vOutDir = new Dictionary<int, Vector2>();
            var vRepVid = new Dictionary<int, int>();
            var lakeBEdges = new List<(int va, int vb, int wa, int wb)>();
            foreach (var kv in bedEcnt2)
            {
                if (kv.Value != 1) continue;
                var ed = bedEdges2[kv.Key];
                Vector3 pa = pos[ed.va], pb = pos[ed.vb], pc = pos[ed.vc];
                Vector3 mid = (pa + pb) * 0.5f;
                if (mid.x > wMinX && mid.x < wMaxX && mid.z > wMinZ && mid.z < wMaxZ)
                {
                    Vector2 e2 = new Vector2(pb.x - pa.x, pb.z - pa.z);
                    if (e2.sqrMagnitude < 1e-8f) continue;
                    Vector2 perp = new Vector2(-e2.y, e2.x).normalized;
                    if (Vector2.Dot(perp, new Vector2(pc.x - mid.x, pc.z - mid.z)) > 0f) perp = -perp;
                    vOutDir[ed.wa] = (vOutDir.TryGetValue(ed.wa, out var pA) ? pA : Vector2.zero) + perp;
                    vOutDir[ed.wb] = (vOutDir.TryGetValue(ed.wb, out var pB) ? pB : Vector2.zero) + perp;
                    vRepVid[ed.wa] = ed.va;
                    vRepVid[ed.wb] = ed.vb;
                    lakeBEdges.Add((ed.va, ed.vb, ed.wa, ed.wb));
                }
            }
            var outVid = new Dictionary<int, int>();
            foreach (var kv in vOutDir)
            {
                Vector2 od = kv.Value.sqrMagnitude > 1e-8f ? kv.Value.normalized : Vector2.right;
                int vi = vRepVid[kv.Key];
                Vector3 pOut = pos[vi] + new Vector3(od.x * 0.65f, 0f, od.y * 0.65f);
                float beachNOut = DuneBroadWarped(pOut.x * 0.55f + 11.4f, pOut.z * 0.55f - 7.2f) * 0.48f +
                                  DuneBroadWarped(pOut.x * 1.65f - 5.1f, pOut.z * 1.65f + 8.3f) * 0.18f;
                pOut.y = Mathf.Lerp(waterLevelY - 1.30f, waterLevelY + 1.90f, SmoothStep(-5.8f, 4.2f, 0.65f + beachNOut)) - 0.05f;
                int oid = pos.Count;
                pos.Add(pOut); posMacro.Add(pOut); col.Add(col[vi]); uv.Add(uv[vi]);
                outVid[kv.Key] = oid;
            }
            foreach (var lbe in lakeBEdges)
            {
                int va = lbe.va, vb = lbe.vb, oa = outVid[lbe.wa], ob = outVid[lbe.wb];
                int[][] qts = { new[] { va, vb, ob }, new[] { va, ob, oa } };
                foreach (var qt in qts)
                {
                    int t0 = qt[0], t1 = qt[1], t2 = qt[2];
                    Vector3 qn = Vector3.Cross(pos[t1] - pos[t0], pos[t2] - pos[t0]);
                    if (qn.y < 0f) { int sw = t1; t1 = t2; t2 = sw; qn = -qn; }
                    surfTris[1].Add(new IndexedTri { a = t0, b = t1, c = t2, macroN = qn.sqrMagnitude > 1e-10f ? qn.normalized : Vector3.up });
                }
            }
        }
        MarkSets();

        // Near-field facet perturbation + half-buried roadside curb sand drifts (outside asphalt track only)
        var driftLifts = new float[pos.Count];
        for (int i = 0; i < pos.Count; i++)
        {
            if (isBedV[i] || pos[i].y < -0.15f) continue;
            Vector3 p = pos[i];
            if (p.x < rMinX || p.x > rMaxX || p.z < rMinZ || p.z > rMaxZ)
            {
                float dpCheck = Vector2.Distance(new Vector2(p.x, p.z), playCenXZ);
                if (dpCheck > playRadXZ + 55f) continue;
            }

            float dRoad = Mathf.Sqrt(roadGrid.MinDistSq(p.x, p.z));
            float dTrack = Mathf.Sqrt(trackGrid.MinDistSq(p.x, p.z));
            float dWater = Mathf.Sqrt(waterGrid.MinDistSq(p.x, p.z));
            float dHero = Vector2.Distance(new Vector2(p.x, p.z), new Vector2(heroPos.x, heroPos.z));
            float dHeroVeh = Vector2.Distance(new Vector2(p.x, p.z), new Vector2(heroVehiclePos.x, heroVehiclePos.z));
            float dRig = Vector2.Distance(new Vector2(p.x, p.z), new Vector2(rigPos.x, rigPos.z));
            float dShore = !shoreGrid.IsEmpty ? Mathf.Sqrt(shoreGrid.MinDistSq(p.x, p.z)) : 999f;

            float shoreGuard = SmoothStep(0.6f, 3.0f, dShore);
            float dPlay = Vector2.Distance(new Vector2(p.x, p.z), playCenXZ);
            float nfW = (1.0f - SmoothStep(playRadXZ * 0.85f, playRadXZ * 1.65f, dPlay))
                        * SmoothStep(1.35f, 2.8f, dRoad) * SmoothStep(1.6f, 3.4f, dWater)
                        * SmoothStep(5.5f, 10.0f, dHero) * SmoothStep(9.0f, 15.0f, dHeroVeh) * SmoothStep(5.0f, 9.5f, dRig) * shoreGuard;
            float warpGuard = SmoothStep(3.0f, 6.0f, dWater) * SmoothStep(2.4f, 4.4f, dRoad) * shoreGuard;
            float subY = (SignedFbm(p.x * 0.13f, p.z * 0.13f, 2, 801947) * 0.24f + SignedFbm(p.x * 0.32f, p.z * 0.32f, 1, 801973) * 0.11f) * nfW;
            float warpX = SignedFbm((p.x + 71.3f) * 0.13f, (p.z - 29.1f) * 0.13f, 2, 801947) * 0.62f * nfW * warpGuard;
            float warpZ = SignedFbm((p.x - 43.7f) * 0.13f, (p.z + 88.5f) * 0.13f, 2, 801947) * 0.62f * nfW * warpGuard;

            bool onTrack = roadTriGrid != null && roadTriGrid.SampleHeight(p.x, p.z, out _, out _);
            float curbBand = onTrack ? 0f
                             : (1.0f - SmoothStep(1.35f, 4.0f, dRoad)) * SmoothStep(1.05f, 1.80f, dTrack)
                               * SmoothStep(2.2f, 4.0f, dWater) * SmoothStep(2.4f, 4.2f, dHero) * SmoothStep(6.0f, 9.0f, dHeroVeh) * SmoothStep(4.0f, 6.8f, dRig) * shoreGuard;
            float dn = Mathf.Clamp01(0.5f + 0.5f * SignedFbm((p.x * 1.45f + 19.3f) * 0.13f, (p.z * 1.45f - 11.7f) * 0.13f, 2, 801947)
                                     + 0.18f * SignedFbm(p.x * 0.35f, p.z * 0.35f, 1, 801973));
            float driftLift = Mathf.Lerp(0.03f, 0.34f, SmoothStep(0.18f, 0.80f, dn)) * curbBand;
            driftLifts[i] = driftLift;

            float tmLift = 0f;
            if (!treeGrid.IsEmpty && dPlay < playRadXZ + 40f)
            {
                float dTSq = treeGrid.MinDistSq(p.x, p.z);
                if (dTSq < 4.84f) tmLift = 0.08f * Mathf.Exp(-dTSq / 1.45f) * SmoothStep(2.2f, 4.0f, dRoad);
            }
            if (nfW > 0.005f || tmLift > 0.002f || Mathf.Abs(driftLift) > 0.002f)
            {
                p.x += warpX; p.z += warpZ;
                p.y = Mathf.Max(p.y + subY + tmLift + driftLift, -0.95f);
                pos[i] = p;
                Vector3 pm = posMacro[i];
                pm.y = Mathf.Max(pm.y + tmLift + driftLift, -0.95f);
                posMacro[i] = pm;
            }
        }

        // Full-length roadbed terrain clamp across road bounds
        if (roadTriGrid != null || fullRoadTriGrid != null)
        {
            for (int i = 0; i < pos.Count; i++)
            {
                Vector3 p = pos[i];
                if (p.x < rMinX || p.x > rMaxX || p.z < rMinZ || p.z > rMaxZ) continue;

                float dTrack = Mathf.Sqrt(trackGrid.MinDistSq(p.x, p.z));
                float dPlay = Vector2.Distance(new Vector2(p.x, p.z), playCenXZ);
                bool inNearLoop = dPlay < playRadXZ + 25f;
                float trackY = p.y;
                bool hitTrack = roadTriGrid != null && roadTriGrid.SampleHeight(p.x, p.z, out trackY, out _);
                if (hitTrack)
                {
                    float capY = trackY - 0.055f;
                    if (p.y > capY) { p.y = capY; pos[i] = p; }
                    Vector3 pm = posMacro[i];
                    if (pm.y > capY) { pm.y = capY; posMacro[i] = pm; }
                }
                else if (roadTriGrid != null && !isBedV[i] && dTrack < 0.68f)
                {
                    float sumY = 0f;
                    int cntY = 0;
                    foreach (float pr in new[] { 0.45f, 0.85f })
                    {
                        for (int d = 0; d < 8; d++)
                        {
                            float a = (Mathf.PI * 2f) * d / 8f;
                            if (roadTriGrid.SampleHeight(p.x + Mathf.Cos(a) * pr, p.z + Mathf.Sin(a) * pr, out float ty, out _))
                            {
                                sumY += ty;
                                cntY++;
                            }
                        }
                        if (cntY > 0) break;
                    }
                    if (cntY > 0)
                    {
                        float refTrackY = sumY / cntY;
                        float innerCapY = refTrackY - 0.045f;
                        if (p.y > innerCapY) { p.y = innerCapY; pos[i] = p; }
                        Vector3 pm = posMacro[i];
                        if (pm.y > innerCapY) { pm.y = innerCapY; posMacro[i] = pm; }
                    }
                }
                else if (!inNearLoop && (dTrack < 0.75f || (fullRoadTriGrid != null && fullRoadTriGrid.SampleHeight(p.x, p.z, out _, out _))))
                {
                    if (fullRoadTriGrid != null && fullRoadTriGrid.SampleHeight(p.x, p.z, out float fullRoadY, out _))
                    {
                        float curbCapY = fullRoadY - 0.025f;
                        if (p.y > curbCapY) { p.y = curbCapY; pos[i] = p; }
                        Vector3 pm = posMacro[i];
                        if (pm.y > curbCapY) { pm.y = curbCapY; posMacro[i] = pm; }
                    }
                }
                else if (roadTriGrid != null && !isBedV[i] && inNearLoop && dTrack >= 0.95f && dTrack < 2.2f)
                {
                    float dRoad = Mathf.Sqrt(roadGrid.MinDistSq(p.x, p.z));
                    float dWater = Mathf.Sqrt(waterGrid.MinDistSq(p.x, p.z));
                    if (dRoad < 1.55f && dWater > 2.2f)
                    {
                        bool gotRef = roadTriGrid.SampleHeight(p.x, p.z, out float refTrackY, out _);
                        if (!gotRef)
                        {
                            float sumY = 0f;
                            int cntY = 0;
                            foreach (float pr in new[] { 0.8f, 1.6f })
                            {
                                for (int d = 0; d < 8; d++)
                                {
                                    float a = (Mathf.PI * 2f) * d / 8f;
                                    if (roadTriGrid.SampleHeight(p.x + Mathf.Cos(a) * pr, p.z + Mathf.Sin(a) * pr, out float ty, out _))
                                    {
                                        sumY += ty;
                                        cntY++;
                                    }
                                }
                                if (cntY > 0) break;
                            }
                            if (cntY > 0) { refTrackY = sumY / cntY; gotRef = true; }
                        }
                        if (gotRef)
                        {
                            float shoulderFloorY = refTrackY - 0.02f + driftLifts[i];
                            if (p.y < refTrackY - 0.06f && p.y < shoulderFloorY)
                            {
                                float blendW = 1.0f - SmoothStep(0.35f, 1.55f, dRoad);
                                p.y = Mathf.Lerp(p.y, shoulderFloorY, blendW);
                                pos[i] = p;
                                Vector3 pm = posMacro[i];
                                pm.y = Mathf.Max(pm.y, p.y);
                                posMacro[i] = pm;
                            }
                        }
                    }
                }
            }
        }

        // Lock Geomorph within 6.5m of shoreline or 6m of lake water so Mat_DesertSand and Mat_LakeBed never crack apart at LOD transitions
        for (int i = 0; i < pos.Count; i++)
        {
            if (pos[i].x > wMinX - 8f && pos[i].x < wMaxX + 8f && pos[i].z > wMinZ - 8f && pos[i].z < wMaxZ + 8f)
            {
                bool lockSh = !shoreGrid.IsEmpty && shoreGrid.MinDistSq(pos[i].x, pos[i].z) < 6.5f * 6.5f;
                if (lockSh || waterGrid.MinDistSq(pos[i].x, pos[i].z) < 6.0f * 6.0f)
                    posMacro[i] = pos[i];
            }
        }

        // Automatic Procedural Puddle Discovery from natural roadside/oasis concave terrain hollows
        {
            var preSum = new float[pos.Count];
            var preCnt = new int[pos.Count];
            foreach (var tri in surfTris[0])
            {
                preSum[tri.a] += pos[tri.b].y + pos[tri.c].y; preCnt[tri.a] += 2;
                preSum[tri.b] += pos[tri.a].y + pos[tri.c].y; preCnt[tri.b] += 2;
                preSum[tri.c] += pos[tri.a].y + pos[tri.b].y; preCnt[tri.c] += 2;
            }
            var cands = new List<(int vi, float score, float dRoad, float dWater)>();
            for (int i = 0; i < pos.Count; i++)
            {
                if (isBedV[i] || preCnt[i] < 4) continue;
                Vector3 p = pos[i];
                if (p.y < waterLevelY + 0.55f || p.y > waterLevelY + 3.20f) continue;
                float dPlay = Vector2.Distance(new Vector2(p.x, p.z), playCenXZ);
                if (dPlay > playRadXZ * 0.92f) continue;
                float dRoad = Mathf.Sqrt(roadGrid.MinDistSq(p.x, p.z));
                float dWater = Mathf.Sqrt(waterGrid.MinDistSq(p.x, p.z));
                if (dRoad < 3.6f || dRoad > 18.0f || dWater < 4.2f) continue;
                if (Vector2.Distance(new Vector2(p.x, p.z), new Vector2(heroPos.x, heroPos.z)) < 7.5f) continue;
                if (Vector2.Distance(new Vector2(p.x, p.z), new Vector2(heroVehiclePos.x, heroVehiclePos.z)) < 16.0f) continue;
                if (Vector2.Distance(new Vector2(p.x, p.z), new Vector2(rigPos.x, rigPos.z)) < 6.5f) continue;
                if (!treeGrid.IsEmpty && Mathf.Sqrt(treeGrid.MinDistSq(p.x, p.z)) < 3.0f) continue;
                bool rockHit = false;
                for (int rfi = 0; rfi < rockFootprints.Count; rfi++)
                {
                    var rf = rockFootprints[rfi];
                    if (Vector2.Distance(new Vector2(p.x, p.z), new Vector2(rf.wx, rf.wz)) < rf.rad * 1.15f + 2.5f) { rockHit = true; break; }
                }
                if (rockHit) continue;
                float lap = (preSum[i] / preCnt[i]) - p.y;
                float roadAffinity = 1.0f - Mathf.Clamp01(Mathf.Abs(dRoad - 5.5f) / 12.0f);
                float score = lap + 0.025f * roadAffinity;
                cands.Add((i, score, dRoad, dWater));
            }
            cands.Sort((a, b) => b.score.CompareTo(a.score));
            var picked = new List<PuddleSpec>(3);
            foreach (var c in cands)
            {
                Vector3 p = pos[c.vi];
                bool tooClose = false;
                foreach (var pk in picked)
                    if (Vector2.Distance(new Vector2(p.x, p.z), new Vector2(pk.cx, pk.cz)) < 7.5f) { tooClose = true; break; }
                if (tooClose) continue;
                float h0 = Hash2(Mathf.RoundToInt(p.x * 10f), Mathf.RoundToInt(p.z * 10f));
                float h1 = Hash2(Mathf.RoundToInt(p.x * 10f) + 17, Mathf.RoundToInt(p.z * 10f) - 29);
                float maxSafeR = Mathf.Min(c.dRoad - 1.25f, c.dWater - 1.65f);
                float rx = Mathf.Clamp(Mathf.Lerp(1.75f, 2.85f, h0), 1.35f, Mathf.Max(1.35f, maxSafeR));
                float rz = rx * Mathf.Lerp(0.65f, 0.80f, h1);
                picked.Add(new PuddleSpec
                {
                    cx = p.x,
                    cz = p.z,
                    rx = rx,
                    rz = rz,
                    angleRad = (h0 - 0.5f) * 1.6f,
                    depth = picked.Count == 0 ? 0.165f : 0.105f,
                    sides = 12 - picked.Count,
                    seed = 101 + picked.Count
                });
                if (picked.Count >= 3) break;
            }
            puddles = picked.ToArray();
            Debug.Log($"[Stage8F] Procedural puddle discovery selected {puddles.Length} hollows from {cands.Count} candidates");
        }

        // Track downward-only puddle basin depths & lock geomorph over puddle basins
        var puddleDropPerV = new float[pos.Count];
        for (int pi = 0; pi < puddles.Length; pi++)
        {
            var pd = puddles[pi];
            float depthDrop = pi == 0 ? 0.165f : 0.105f;
            float limR = Mathf.Max(pd.rx, pd.rz) * 1.45f;
            if (Mathf.Sqrt(roadGrid.MinDistSq(pd.cx, pd.cz)) < Mathf.Max(pd.rx, pd.rz) + 0.55f ||
                Mathf.Sqrt(waterGrid.MinDistSq(pd.cx, pd.cz)) < Mathf.Max(pd.rx, pd.rz) + 0.85f) continue;

            float sumY = 0f, sumW = 0f, minRimY = 1e9f;
            var candIdxs = new List<int>();
            float ca = Mathf.Cos(pd.angleRad), sa = Mathf.Sin(pd.angleRad);
            for (int i = 0; i < pos.Count; i++)
            {
                if (isBedV[i] || pos[i].y < -0.95f) continue;
                float dx = pos[i].x - pd.cx, dz = pos[i].z - pd.cz;
                if (Mathf.Abs(dx) > limR || Mathf.Abs(dz) > limR) continue;
                float d2 = dx * dx + dz * dz;
                if (d2 < limR * limR)
                {
                    candIdxs.Add(i);
                    float w = 1.0f / (1.0f + d2);
                    sumY += pos[i].y * w; sumW += w;
                    float lx = dx * ca + dz * sa, lz = -dx * sa + dz * ca;
                    float ed = Mathf.Sqrt((lx / pd.rx) * (lx / pd.rx) + (lz / pd.rz) * (lz / pd.rz));
                    if (ed >= 0.90f && ed <= 1.35f) minRimY = Mathf.Min(minRimY, pos[i].y);
                }
            }
            if (candIdxs.Count == 0 || sumW <= 0f) continue;
            float avgY = sumY / sumW;
            float refY = minRimY < 1e8f ? minRimY : avgY;
            float floorY = Mathf.Max(Mathf.Min(refY, avgY) - depthDrop, -0.94f);
            foreach (int i in candIdxs)
            {
                Vector3 p = pos[i];
                float dR = Mathf.Sqrt(roadGrid.MinDistSq(p.x, p.z)), dW = Mathf.Sqrt(waterGrid.MinDistSq(p.x, p.z));
                if (dR < 1.35f || dW < 1.75f) continue;
                float rGuard = SmoothStep(1.35f, 2.35f, dR) * SmoothStep(1.75f, 2.75f, dW);
                float dx = p.x - pd.cx, dz = p.z - pd.cz;
                float lx = dx * ca + dz * sa, lz = -dx * sa + dz * ca;
                float ed = Mathf.Sqrt((lx / pd.rx) * (lx / pd.rx) + (lz / pd.rz) * (lz / pd.rz));
                float dy = 0f;
                if (ed < 0.98f)
                {
                    float bw = (1.0f - SmoothStep(0.32f, 0.98f, ed)) * 0.96f * rGuard;
                    float newY = Mathf.Max(Mathf.Lerp(p.y, Mathf.Min(p.y, floorY), bw), -0.95f);
                    dy = newY - p.y;
                    puddleDropPerV[i] = Mathf.Max(puddleDropPerV[i], -dy);
                    p.y = newY;
                    pos[i] = p;
                }
                if (ed < 1.35f)
                {
                    Vector3 pm = posMacro[i];
                    pm.y = Mathf.Max(Mathf.Lerp(pm.y + dy, pos[i].y, 1.0f - SmoothStep(1.0f, 1.35f, ed)), -0.95f);
                    posMacro[i] = pm;
                }
            }
        }

        // Compute true 1-ring geometric terrain concavity
        var nbSum = new float[pos.Count];
        var nbCnt = new int[pos.Count];
        foreach (var tri in surfTris[0])
        {
            nbSum[tri.a] += pos[tri.b].y + pos[tri.c].y; nbCnt[tri.a] += 2;
            nbSum[tri.b] += pos[tri.a].y + pos[tri.c].y; nbCnt[tri.b] += 2;
            nbSum[tri.c] += pos[tri.a].y + pos[tri.b].y; nbCnt[tri.c] += 2;
        }
        var concavity = new float[pos.Count];
        for (int i = 0; i < pos.Count; i++)
        {
            if (nbCnt[i] > 0)
            {
                float lap = (nbSum[i] / nbCnt[i]) - pos[i].y;
                concavity[i] = SmoothStep(-0.005f, 0.085f, lap);
            }
        }

        // Emit Dual-LOD Flat-Faceted Geomorph Terrain Mesh
        int totalTris = surfTris[0].Count + surfTris[1].Count;
        var outPos = new List<Vector3>(totalTris * 3);
        var outNorm = new List<Vector3>(totalTris * 3);
        var outCol = new List<Color>(totalTris * 3);
        var outUv0 = new List<Vector2>(totalTris * 3);
        var outUv1 = new List<Vector4>(totalTris * 3); // deltaMacro = posMacro - posNear
        var outUv2 = new List<Vector4>(totalTris * 3); // (fnMacro.xyz, concavity)
        var outUv3 = new List<Vector4>(totalTris * 3); // (puddleDropNorm, shoreProx, 0, 0)
        var subLists = new[] { new List<int>(surfTris[0].Count * 3), new List<int>(surfTris[1].Count * 3) };

        var localSampler = new SpatialTriGridXZ(12f);

        void EmitFlatTerrainTriList(List<IndexedTri> list, int subIdx, float facetJitter, bool isGeomorph)
        {
            foreach (var tri in list)
            {
                int i0 = tri.a, i1 = tri.b, i2 = tri.c;
                Vector3 p0 = pos[i0], p1 = pos[i1], p2 = pos[i2];
                Vector3 fnNear = Vector3.Cross(p1 - p0, p2 - p0);
                if (fnNear.sqrMagnitude < 1e-10f) continue;
                if (fnNear.y < 0f)
                {
                    int sw = i1; i1 = i2; i2 = sw;
                    var sp = p1; p1 = p2; p2 = sp;
                    fnNear = -fnNear;
                }
                fnNear.Normalize();
                Vector3 fnMacro = isGeomorph ? tri.macroN : Vector3.zero;
                if (isGeomorph && Vector3.Dot(fnMacro, fnNear) < 0f) fnMacro = -fnMacro;

                Vector3 cent = (p0 + p1 + p2) * 0.333333f;
                float hf = Mathf.Repeat(Mathf.Sin(cent.x * 12.9898f + cent.z * 78.233f) * 43758.5453f, 1.0f);
                float fMul = 1.0f + (hf - 0.5f) * 2.0f * facetJitter;
                float fWarm = 1.0f + (Mathf.Repeat(hf * 3.7f, 1.0f) - 0.5f) * facetJitter;

                int[] vis = { i0, i1, i2 };
                int baseO = outPos.Count;
                for (int k = 0; k < 3; k++)
                {
                    int vi = vis[k];
                    Color bc = col[vi];
                    Color cMod = new Color(
                        Mathf.Clamp01(bc.r * fMul * fWarm),
                        Mathf.Clamp01(bc.g * fMul),
                        Mathf.Clamp01(bc.b * fMul / Mathf.Max(fWarm, 0.8f)),
                        bc.a);
                    Vector3 dm = isGeomorph ? (posMacro[vi] - pos[vi]) : Vector3.zero;
                    float shProx = (!shoreGrid.IsEmpty && pos[vi].x > wMinX - 8f && pos[vi].x < wMaxX + 8f && pos[vi].z > wMinZ - 8f && pos[vi].z < wMaxZ + 8f)
                        ? (1.0f - SmoothStep(0f, 10f, Mathf.Sqrt(shoreGrid.MinDistSq(pos[vi].x, pos[vi].z))))
                        : 0f;
                    outPos.Add(pos[vi]);
                    outNorm.Add(fnNear);
                    outCol.Add(cMod);
                    outUv0.Add(uv[vi]);
                    outUv1.Add(new Vector4(dm.x, dm.y, dm.z, 0f));
                    outUv2.Add(new Vector4(fnMacro.x, fnMacro.y, fnMacro.z, concavity[vi]));
                    outUv3.Add(new Vector4(puddleDropPerV[vi] / 0.165f, shProx, 0f, 0f));
                    subLists[subIdx].Add(baseO + k);
                }
                localSampler.AddTri(p0, p1, p2);
            }
        }

        EmitFlatTerrainTriList(surfTris[0], 0, 0.022f, true);
        EmitFlatTerrainTriList(surfTris[1], 1, 0.020f, false);
        sculptedSampler = localSampler;

        sculptedTerrainMesh = new Mesh { name = "Terrain_DesertChassis_Sculpted" };
        if (outPos.Count > 65000) sculptedTerrainMesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        sculptedTerrainMesh.SetVertices(outPos);
        sculptedTerrainMesh.SetNormals(outNorm);
        sculptedTerrainMesh.SetColors(outCol);
        sculptedTerrainMesh.SetUVs(0, outUv0);
        sculptedTerrainMesh.SetUVs(1, outUv1);
        sculptedTerrainMesh.SetUVs(2, outUv2);
        sculptedTerrainMesh.SetUVs(3, outUv3);
        sculptedTerrainMesh.subMeshCount = subLists[1].Count > 0 ? 2 : 1;
        sculptedTerrainMesh.SetTriangles(subLists[0], 0);
        if (subLists[1].Count > 0) sculptedTerrainMesh.SetTriangles(subLists[1], 1);
        sculptedTerrainMesh.RecalculateBounds();

        // Build 5-ring undulating horizon skirt centered on terrain chassis bounds
        Color avgEdgeCol = new Color(0.61f, 0.15f, 0.045f, 1.0f);
        if (outerCols.Count > 0)
        {
            float sr = 0f, sg = 0f, sb = 0f;
            foreach (var oc in outerCols) { sr += oc.r; sg += oc.g; sb += oc.b; }
            avgEdgeCol = new Color(sr / outerCols.Count, sg / outerCols.Count, sb / outerCols.Count, 1.0f);
        }
        horizonSkirtMesh = BuildHorizonSkirtMesh(avgEdgeCol, rawTerrainBounds);
    }

    static Mesh BuildHorizonSkirtMesh(Color avgEdgeCol, Bounds terrainBounds)
    {
        float[] rings = { 860f, 1320f, 2050f, 3400f, 5800f };
        const int segs = 48;
        float cX = terrainBounds.center.x, cZ = terrainBounds.center.z;
        float chMinX = terrainBounds.min.x + 25f, chMaxX = terrainBounds.max.x - 25f;
        float chMinZ = terrainBounds.min.z + 25f, chMaxZ = terrainBounds.max.z - 25f;
        var ringVerts = new List<Vector3[]>(rings.Length);
        for (int rIdx = 0; rIdx < rings.Length; rIdx++)
        {
            float rr = rings[rIdx];
            var rlist = new Vector3[segs];
            for (int aIdx = 0; aIdx < segs; aIdx++)
            {
                float ang = (Mathf.PI * 2f) * aIdx / segs;
                float vx = cX + Mathf.Cos(ang) * rr * 1.45f;
                float vz = cZ + Mathf.Sin(ang) * rr * 1.25f;
                bool insideChassis = vx > chMinX && vx < chMaxX && vz > chMinZ && vz < chMaxZ;
                float baseY = insideChassis ? -0.8f : Mathf.Lerp(2.5f, -1.5f, rIdx / (float)(rings.Length - 1));
                float duneFar = (Mathf.Sin(vx * 0.0055f + vz * 0.0042f) * 5.8f +
                                 Mathf.Cos(vx * 0.0031f - vz * 0.0068f) * 4.5f +
                                 Mathf.Sin(vx * 0.011f - vz * 0.009f) * 2.2f) * Mathf.Clamp01(rIdx / 2.2f);
                rlist[aIdx] = new Vector3(vx, baseY + duneFar, vz);
            }
            ringVerts.Add(rlist);
        }

        var pos = new List<Vector3>();
        var norm = new List<Vector3>();
        var col = new List<Color>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector4>();
        var uv2 = new List<Vector4>();
        var uv3 = new List<Vector4>();
        var tris = new List<int>();

        for (int rIdx = 0; rIdx < rings.Length - 1; rIdx++)
        {
            var cur = ringVerts[rIdx];
            var nxt = ringVerts[rIdx + 1];
            for (int aIdx = 0; aIdx < segs; aIdx++)
            {
                int na = (aIdx + 1) % segs;
                Vector3 p00 = cur[aIdx], p10 = cur[na], p01 = nxt[aIdx], p11 = nxt[na];
                void AddTri(Vector3 a, Vector3 b, Vector3 c)
                {
                    Vector3 n = Vector3.Cross(b - a, c - a);
                    if (n.y < 0f) { var sw = b; b = c; c = sw; n = -n; }
                    n = n.sqrMagnitude > 1e-8f ? n.normalized : Vector3.up;
                    int o = pos.Count;
                    pos.Add(a); pos.Add(b); pos.Add(c);
                    norm.Add(n); norm.Add(n); norm.Add(n);
                    col.Add(avgEdgeCol); col.Add(avgEdgeCol); col.Add(avgEdgeCol);
                    uv0.Add(new Vector2(a.x * 0.01f, a.z * 0.01f));
                    uv0.Add(new Vector2(b.x * 0.01f, b.z * 0.01f));
                    uv0.Add(new Vector2(c.x * 0.01f, c.z * 0.01f));
                    uv1.Add(Vector4.zero); uv1.Add(Vector4.zero); uv1.Add(Vector4.zero);
                    uv2.Add(Vector4.zero); uv2.Add(Vector4.zero); uv2.Add(Vector4.zero);
                    uv3.Add(Vector4.zero); uv3.Add(Vector4.zero); uv3.Add(Vector4.zero);
                    tris.Add(o); tris.Add(o + 1); tris.Add(o + 2);
                }
                AddTri(p00, p01, p11);
                AddTri(p00, p11, p10);
            }
        }

        var mesh = new Mesh { name = "Terrain_HorizonSkirt" };
        mesh.SetVertices(pos); mesh.SetNormals(norm); mesh.SetColors(col);
        mesh.SetUVs(0, uv0); mesh.SetUVs(1, uv1); mesh.SetUVs(2, uv2); mesh.SetUVs(3, uv3);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    /// <summary>
    /// Godot-matched Lake Water: 1->4 midpoint subdivision + outer rim pushed +1.8m into sloped beach
    /// + interior organic XZ jitter +-0.42m. Keep ALL normals strictly +Y.
    /// </summary>
    public static Mesh BuildSubdividedLakeWaterMesh(Stage8FGlbData.MeshData rawWater)
    {
        var prim = rawWater.primitives[0];
        var pos = new List<Vector3>();
        var col = new List<Color>();
        var uv = new List<Vector2>();
        var vmap = new Dictionary<long, int>();
        var tris = new List<IndexedTri>();

        int AddV(Vector3 p, Color c, Vector2 u)
        {
            int ix = Mathf.RoundToInt(p.x * 1000f), iy = Mathf.RoundToInt(p.y * 1000f), iz = Mathf.RoundToInt(p.z * 1000f);
            long k = ((long)ix << 42) ^ ((long)(iy & 0xFFFFF) << 21) ^ (uint)iz;
            if (vmap.TryGetValue(k, out int eid) && (pos[eid] - p).sqrMagnitude < 1e-6f) return eid;
            int nid = pos.Count;
            pos.Add(p); col.Add(c); uv.Add(u); vmap[k] = nid; return nid;
        }

        Vector3 gSum = Vector3.zero;
        for (int t = 0; t + 2 < prim.indices.Length; t += 3)
            gSum += Vector3.Cross(prim.positions[prim.indices[t + 1]] - prim.positions[prim.indices[t]],
                                  prim.positions[prim.indices[t + 2]] - prim.positions[prim.indices[t]]);
        bool flip = gSum.y < -0.05f;
        for (int t = 0; t + 2 < prim.indices.Length; t += 3)
        {
            int i0 = prim.indices[t];
            int i1 = flip ? prim.indices[t + 2] : prim.indices[t + 1];
            int i2 = flip ? prim.indices[t + 1] : prim.indices[t + 2];
            int a = AddV(prim.positions[i0], prim.hasColor0 ? prim.color0[i0] : new Color(0.08f, 0.56f, 0.56f, 1f), prim.uv0 != null ? prim.uv0[i0] : Vector2.zero);
            int b = AddV(prim.positions[i1], prim.hasColor0 ? prim.color0[i1] : new Color(0.08f, 0.56f, 0.56f, 1f), prim.uv0 != null ? prim.uv0[i1] : Vector2.zero);
            int c = AddV(prim.positions[i2], prim.hasColor0 ? prim.color0[i2] : new Color(0.08f, 0.56f, 0.56f, 1f), prim.uv0 != null ? prim.uv0[i2] : Vector2.zero);
            if (a != b && b != c && c != a) tris.Add(new IndexedTri { a = a, b = b, c = c });
        }

        // 1 pass 1->4 midpoint subdivision
        var edges = new Dictionary<ulong, int>();
        var nextTris = new List<IndexedTri>(tris.Count * 4);
        int GetMid(int ia, int ib)
        {
            ulong k = TriEdgeKey(ia, ib);
            if (edges.TryGetValue(k, out int id)) return id;
            id = pos.Count;
            pos.Add((pos[ia] + pos[ib]) * 0.5f);
            col.Add(Color.Lerp(col[ia], col[ib], 0.5f));
            uv.Add((uv[ia] + uv[ib]) * 0.5f);
            edges[k] = id; return id;
        }
        foreach (var tr in tris)
        {
            int mab = GetMid(tr.a, tr.b), mbc = GetMid(tr.b, tr.c), mca = GetMid(tr.c, tr.a);
            nextTris.Add(new IndexedTri { a = tr.a, b = mab, c = mca });
            nextTris.Add(new IndexedTri { a = mab, b = tr.b, c = mbc });
            nextTris.Add(new IndexedTri { a = mca, b = mbc, c = tr.c });
            nextTris.Add(new IndexedTri { a = mab, b = mbc, c = mca });
        }
        tris = nextTris;

        var ec = new Dictionary<ulong, int>();
        var edgeMeta = new Dictionary<ulong, (int va, int vb, int vc)>();
        foreach (var tr in tris)
        {
            int[][] eTri = { new[] { tr.a, tr.b, tr.c }, new[] { tr.b, tr.c, tr.a }, new[] { tr.c, tr.a, tr.b } };
            for (int e = 0; e < 3; e++)
            {
                ulong k = TriEdgeKey(eTri[e][0], eTri[e][1]);
                ec[k] = ec.TryGetValue(k, out int c) ? c + 1 : 1;
                if (!edgeMeta.ContainsKey(k)) edgeMeta[k] = (eTri[e][0], eTri[e][1], eTri[e][2]);
            }
        }
        var boundaryV = new bool[pos.Count];
        var boundaryOut = new Vector2[pos.Count];
        foreach (var kv in ec)
        {
            if (kv.Value != 1) continue;
            var em = edgeMeta[kv.Key];
            boundaryV[em.va] = true;
            boundaryV[em.vb] = true;
            Vector3 pa = pos[em.va], pb = pos[em.vb], pc = pos[em.vc];
            Vector2 e2 = new Vector2(pb.x - pa.x, pb.z - pa.z);
            if (e2.sqrMagnitude < 1e-8f) continue;
            Vector2 perp = new Vector2(-e2.y, e2.x).normalized;
            Vector2 mid2 = new Vector2((pa.x + pb.x) * 0.5f, (pa.z + pb.z) * 0.5f);
            if (Vector2.Dot(perp, new Vector2(pc.x, pc.z) - mid2) > 0f) perp = -perp;
            boundaryOut[em.va] += perp;
            boundaryOut[em.vb] += perp;
        }

        var boundaryPts = new List<Vector2>();
        for (int vi = 0; vi < pos.Count; vi++)
        {
            Vector3 wp = pos[vi];
            if (boundaryV[vi])
            {
                boundaryPts.Add(new Vector2(wp.x, wp.z));
                Vector2 od = boundaryOut[vi].sqrMagnitude > 1e-8f ? boundaryOut[vi].normalized : Vector2.right;
                pos[vi] = new Vector3(wp.x + od.x * 1.5f, wp.y, wp.z + od.y * 1.5f);
                continue;
            }
            float jx = (Mathf.Repeat(Mathf.Sin(wp.x * 17.31f + wp.z * 61.7f) * 43758.5453f, 1f) - 0.5f) * 0.84f;
            float jz = (Mathf.Repeat(Mathf.Sin(wp.x * 41.9f + wp.z * 23.17f) * 24634.6345f, 1f) - 0.5f) * 0.84f;
            pos[vi] = new Vector3(wp.x + jx, wp.y, wp.z + jz);
        }

        var boundaryNormDist = new float[pos.Count];
        float maxBDist = 1.0f;
        for (int vi = 0; vi < pos.Count; vi++)
        {
            if (boundaryV[vi] || boundaryPts.Count == 0) { boundaryNormDist[vi] = 0f; continue; }
            float minD2 = MinDistPtListSq(pos[vi].x, pos[vi].z, boundaryPts);
            float d = Mathf.Sqrt(minD2);
            boundaryNormDist[vi] = d;
            if (d > maxBDist) maxBDist = d;
        }
        float invNormScale = 1.0f / Mathf.Max(maxBDist * 0.45f, 1.0f);

        var outPos = new List<Vector3>(tris.Count * 3);
        var outNorm = new List<Vector3>(tris.Count * 3);
        var outCol = new List<Color>(tris.Count * 3);
        var outUv0 = new List<Vector2>(tris.Count * 3);
        var outUv1 = new List<Vector4>(tris.Count * 3);
        var indices = new int[tris.Count * 3];

        for (int i = 0; i < tris.Count; i++)
        {
            var tr = tris[i];
            int i0 = tr.a, i1 = tr.b, i2 = tr.c;
            Vector3 p0 = pos[i0], p1 = pos[i1], p2 = pos[i2];
            Vector3 fn = Vector3.Cross(p1 - p0, p2 - p0);
            if (fn.y < 0f) { int sw = i1; i1 = i2; i2 = sw; }
            int o = outPos.Count;
            int[] vis = { i0, i1, i2 };
            for (int k = 0; k < 3; k++)
            {
                int vi = vis[k];
                outPos.Add(pos[vi]);
                outNorm.Add(Vector3.up);
                outCol.Add(col[vi]);
                outUv0.Add(uv[vi]);
                outUv1.Add(new Vector4(Mathf.Clamp01(boundaryNormDist[vi] * invNormScale), boundaryV[vi] ? 0.08f : 1.0f, 0f, 1f));
                indices[o + k] = o + k;
            }
        }

        var mesh = new Mesh { name = "Lake_WaterPlane_Subdivided" };
        mesh.SetVertices(outPos); mesh.SetNormals(outNorm); mesh.SetColors(outCol);
        mesh.SetUVs(0, outUv0); mesh.SetUVs(1, outUv1);
        mesh.SetTriangles(indices, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    /// <summary>
    /// Godot-matched Radial Terrain-Raymarched Contour-Fitted Low-Poly Puddles:
    /// finds exact spill elevation h_spill and exact contour crossing r_cross + 0.38m tucked into sculpted earth bank!
    /// </summary>
    public static Mesh BuildCuratedPuddlesMesh(
        ref PuddleSpec[] puddles,
        SpatialTriGridXZ sculptedSampler,
        List<Vector2> waterPts,
        List<Vector2> roadPts)
    {
        var roadGrid = new SpatialPtGridXZ(12f); roadGrid.AddRange(roadPts);
        var waterGrid = new SpatialPtGridXZ(12f); waterGrid.AddRange(waterPts);

        var pos = new List<Vector3>();
        var norm = new List<Vector3>();
        var col = new List<Color>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector4>();
        var tris = new List<int>();

        for (int pid = 0; pid < puddles.Length; pid++)
        {
            var pd = puddles[pid];
            if (!sculptedSampler.SampleHeight(pd.cx, pd.cz, out float hCenter, out _)) continue;
            var rng = new System.Random(pd.seed * 7919);
            float hMin = hCenter;
            float ca = Mathf.Cos(pd.angleRad), sa = Mathf.Sin(pd.angleRad);

            var rayDirs = new Vector2[pd.sides];
            var rayMaxR = new float[pd.sides];
            var rayProfiles = new List<(float r, float y)>[pd.sides];
            var rayMaxY = new float[pd.sides];

            for (int si = 0; si < pd.sides; si++)
            {
                float th = (Mathf.PI * 2f) * si / pd.sides + ((float)rng.NextDouble() * 0.24f - 0.12f);
                float jr = 0.86f + (float)rng.NextDouble() * 0.26f;
                float lx = Mathf.Cos(th) * pd.rx * jr, lz = Mathf.Sin(th) * pd.rz * jr;
                float vx = lx * ca - lz * sa, vz = lx * sa + lz * ca;
                float rDir = Mathf.Sqrt(vx * vx + vz * vz);
                Vector2 dirU = new Vector2(vx, vz) / Mathf.Max(rDir, 0.001f);
                rayDirs[si] = dirU; rayMaxR[si] = rDir;
                var prof = new List<(float r, float y)>(14);
                float rPeak = -1e9f;

                for (int stepK = 1; stepK <= 14; stepK++)
                {
                    float frac = Mathf.Lerp(0.25f, 1.25f, (stepK - 1) / 13.0f);
                    float rr = rDir * frac;
                    float px = pd.cx + dirU.x * rr, pz = pd.cz + dirU.y * rr;
                    if (Mathf.Sqrt(roadGrid.MinDistSq(px, pz)) < 0.95f ||
                        Mathf.Sqrt(waterGrid.MinDistSq(px, pz)) < 1.15f) break;
                    if (!sculptedSampler.SampleHeight(px, pz, out float sy, out _)) break;
                    if (frac <= 0.56f) hMin = Mathf.Min(hMin, sy);
                    rPeak = Mathf.Max(rPeak, sy);
                    prof.Add((rr, sy));
                }
                rayProfiles[si] = prof;
                rayMaxY[si] = rPeak;
            }

            float hSpill = 1e9f;
            foreach (float pk in rayMaxY) if (pk > -1e8f) hSpill = Mathf.Min(hSpill, pk);
            float yWater = (hSpill > hMin + 0.018f && hSpill < 1e8f)
                ? Mathf.Clamp(hSpill - 0.008f, hMin + 0.048f, hMin + 0.135f)
                : (hMin + pd.depth * 0.65f);
            puddles[pid].surfaceY = yWater;

            var ringPts = new Vector2[pd.sides];
            for (int si = 0; si < pd.sides; si++)
            {
                var prof = rayProfiles[si];
                float rCross = rayMaxR[si];
                bool foundCross = false;
                foreach (var entry in prof)
                {
                    if (entry.y >= yWater) { rCross = entry.r; foundCross = true; break; }
                }
                if (!foundCross && prof.Count > 0) rCross = prof[prof.Count - 1].r;
                float rOut = rCross + 0.38f;
                for (int cl = 0; cl < 6; cl++)
                {
                    float tx = pd.cx + rayDirs[si].x * rOut, tz = pd.cz + rayDirs[si].y * rOut;
                    if (Mathf.Sqrt(roadGrid.MinDistSq(tx, tz)) >= 0.80f &&
                        Mathf.Sqrt(waterGrid.MinDistSq(tx, tz)) >= 1.0f) break;
                    rOut *= 0.88f;
                }
                ringPts[si] = new Vector2(pd.cx + rayDirs[si].x * rOut, pd.cz + rayDirs[si].y * rOut);
            }

            Vector3 cPos = new Vector3(pd.cx, yWater, pd.cz);
            for (int si = 0; si < pd.sides; si++)
            {
                Vector2 pA = ringPts[si], pB = ringPts[(si + 1) % pd.sides];
                Vector3 v1 = new Vector3(pA.x, yWater, pA.y), v2 = new Vector3(pB.x, yWater, pB.y);
                Vector3 n = Vector3.Cross(v1 - cPos, v2 - cPos);
                if (n.y < 0f) { var sw = v1; v1 = v2; v2 = sw; }
                int o = pos.Count;
                pos.Add(cPos); pos.Add(v1); pos.Add(v2);
                norm.Add(Vector3.up); norm.Add(Vector3.up); norm.Add(Vector3.up);
                col.Add(Color.white); col.Add(Color.white); col.Add(Color.white);
                uv0.Add(new Vector2(cPos.x, cPos.z)); uv0.Add(new Vector2(v1.x, v1.z)); uv0.Add(new Vector2(v2.x, v2.z));
                uv1.Add(new Vector4(0f, pd.depth, pid, pd.rx));
                uv1.Add(new Vector4(1f, 0f, pid, pd.rx));
                uv1.Add(new Vector4(1f, 0f, pid, pd.rx));
                tris.Add(o); tris.Add(o + 1); tris.Add(o + 2);
            }
            Debug.Log($"[Stage8F] LOWPOLY_PUDDLE #{pid} center=({pd.cx:0.0},{pd.cz:0.0}) y_w={yWater:0.###} h_min={hMin:0.###} h_spill={hSpill:0.###}");
        }

        var mesh = new Mesh { name = "LowPolyPuddles" };
        mesh.SetVertices(pos); mesh.SetNormals(norm); mesh.SetColors(col);
        mesh.SetUVs(0, uv0); mesh.SetUVs(1, uv1);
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

        int[] idx = { 0,1,2, 0,2,3, 0,3,4, 0,4,1, 5,2,1, 5,3,2, 5,4,3, 5,1,4 };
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

    public static void GenerateScatterAndStressTankTransforms(
        SpatialTriGridXZ terrainSampler,
        SpatialTriGridXZ waterGrid,
        SpatialTriGridXZ roadGrid,
        PuddleSpec[] puddles,
        Vector3 heroPos,
        Vector3 heroVehiclePos,
        Vector3 rigPos,
        List<(Vector3 pos, Vector3 target)> cameraSpecs,
        float waterLevelY,
        Bounds playfieldBounds,
        List<(Vector2 pos, float rad)> obstacles,
        List<(float wx, float wz, float rad, float rockH)> rockFootprints,
        List<Vector2> treePositions,
        List<Vector2> boulderPositions,
        List<Vector2> waterPts,
        out List<Matrix4x4> oasisBushTransforms,
        out List<Matrix4x4> aridScrubTransforms,
        out List<Matrix4x4> grassTransforms,
        out List<Matrix4x4> talusTransforms,
        out List<Matrix4x4> microPebbleTransforms,
        out List<Matrix4x4> stressTankTransforms)
    {
        oasisBushTransforms = new List<Matrix4x4>(155);
        aridScrubTransforms = new List<Matrix4x4>(110);
        grassTransforms = new List<Matrix4x4>(540);
        talusTransforms = new List<Matrix4x4>(180);
        microPebbleTransforms = new List<Matrix4x4>(340);
        stressTankTransforms = new List<Matrix4x4>(499);

        var treePtGrid = new SpatialPtGridXZ(18f); treePtGrid.AddRange(treePositions);

        float DistPointToSegXZ(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float l2 = ab.sqrMagnitude;
            if (l2 < 1e-6f) return Vector2.Distance(p, a);
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / l2);
            return Vector2.Distance(p, a + ab * t);
        }

        bool IsClearOfCamerasAndHero(float x, float z)
        {
            Vector2 pt = new Vector2(x, z);
            if (Vector2.Distance(pt, new Vector2(heroVehiclePos.x, heroVehiclePos.z)) < 18.0f) return false;
            if (cameraSpecs != null)
            {
                foreach (var cs in cameraSpecs)
                {
                    Vector2 cXZ = new Vector2(cs.pos.x, cs.pos.z);
                    if (Vector2.Distance(pt, cXZ) < 18.0f) return false;
                    if (Vector3.Distance(cs.pos, cs.target) < 75.0f &&
                        DistPointToSegXZ(pt, cXZ, new Vector2(cs.target.x, cs.target.z)) < 11.0f)
                        return false;
                }
            }
            return true;
        }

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
            if (Vector2.Distance(new Vector2(x, z), new Vector2(heroVehiclePos.x, heroVehiclePos.z)) < 14.0f + extra) return false;
            if (Vector2.Distance(new Vector2(x, z), new Vector2(rigPos.x, rigPos.z)) < 4.8f + extra) return false;
            foreach (var ob in obstacles)
                if (Vector2.Distance(new Vector2(x, z), ob.pos) < ob.rad + extra) return false;
            return true;
        }

        bool CheckValidGround(float px, float pz, float roadClear, out float gy, out Vector3 gn)
        {
            gy = 0f; gn = Vector3.up;
            if (!terrainSampler.SampleHeight(px, pz, out gy, out gn)) return false;
            if (gy < waterLevelY + 0.50f || gn.y < 0.84f) return false;
            if (waterGrid.SampleHeight(px, pz, out _, out _) || waterGrid.MinDistXZ(px, pz, 2f) < 0.85f) return false;
            if (roadGrid.MinDistXZ(px, pz, roadClear + 1f) < roadClear) return false;
            if (Vector2.Distance(new Vector2(px, pz), new Vector2(heroPos.x, heroPos.z)) < 5.5f) return false;
            if (Vector2.Distance(new Vector2(px, pz), new Vector2(heroVehiclePos.x, heroVehiclePos.z)) < 14.0f) return false;
            if (Vector2.Distance(new Vector2(px, pz), new Vector2(rigPos.x, rigPos.z)) < 4.8f) return false;
            if (!IsClearOfPuddles(px, pz, 0.25f)) return false;
            return true;
        }

        var rng = new System.Random(20261123);

        // 1a) ~155 Oasis inner bushes clustering around tree trunks (Bush_Oasis_B)
        foreach (var tp in treePositions)
        {
            int countHere = rng.Next(2, 4);
            for (int k = 0; k < countHere && oasisBushTransforms.Count < 155; k++)
            {
                float ang = (float)rng.NextDouble() * Mathf.PI * 2f;
                float dist = Mathf.Lerp(0.8f, 3.8f, (float)rng.NextDouble());
                float px = tp.x + Mathf.Cos(ang) * dist, pz = tp.y + Mathf.Sin(ang) * dist;
                if (!CheckValidGround(px, pz, 3.8f, out float gy, out _)) continue;
                float s = Mathf.Lerp(0.70f, 1.38f, (float)rng.NextDouble());
                Vector3 sc = new Vector3(s * Mathf.Lerp(0.95f, 1.25f, (float)rng.NextDouble()), s * Mathf.Lerp(0.62f, 0.98f, (float)rng.NextDouble()), s * Mathf.Lerp(0.95f, 1.25f, (float)rng.NextDouble()));
                oasisBushTransforms.Add(Matrix4x4.TRS(new Vector3(px, gy - 0.16f, pz), Quaternion.Euler(0f, (float)rng.NextDouble() * 360f, 0f), sc));
            }
        }

        // 1b) ~110 Gradual outer arid desert-scrub bushes (r = 4.2..13.5m around grove) tapering into dry sand (Bush_Oasis_A)
        int attempts = 0;
        while (aridScrubTransforms.Count < 110 && attempts++ < 2400 && treePositions.Count > 0)
        {
            var tp = treePositions[rng.Next(treePositions.Count)];
            float ang = (float)rng.NextDouble() * Mathf.PI * 2f;
            float dist = Mathf.Lerp(4.2f, 13.5f, (float)rng.NextDouble());
            float px = tp.x + Mathf.Cos(ang) * dist, pz = tp.y + Mathf.Sin(ang) * dist;
            if (Mathf.Sqrt(treePtGrid.MinDistSq(px, pz)) < 3.6f) continue;
            if (!CheckValidGround(px, pz, 3.6f, out float gy, out _)) continue;
            float fadeS = Mathf.Lerp(1.05f, 0.48f, Mathf.Clamp01((dist - 4.2f) / 9.3f)) * Mathf.Lerp(0.85f, 1.15f, (float)rng.NextDouble());
            aridScrubTransforms.Add(Matrix4x4.TRS(new Vector3(px, gy - 0.12f, pz), Quaternion.Euler(0f, (float)rng.NextDouble() * 360f, 0f),
                new Vector3(fadeS * 1.15f, fadeS * 0.68f, fadeS * 1.15f)));
        }

        // 1c) ~520 Organic grass tufts tapering out from tree roots, grove & eastern shore
        foreach (var tp in treePositions)
        {
            int nRoot = rng.Next(2, 4);
            for (int rk = 0; rk < nRoot; rk++)
            {
                float ang = (float)rng.NextDouble() * Mathf.PI * 2f;
                float r = Mathf.Lerp(0.42f, 1.05f, (float)rng.NextDouble());
                float px = tp.x + Mathf.Cos(ang) * r, pz = tp.y + Mathf.Sin(ang) * r;
                if (!CheckValidGround(px, pz, 3.2f, out float gy, out Vector3 gn)) continue;
                float sr = Mathf.Lerp(0.65f, 1.25f, (float)rng.NextDouble());
                grassTransforms.Add(Matrix4x4.TRS(new Vector3(px, gy - 0.04f, pz), Quaternion.FromToRotation(Vector3.up, gn) * Quaternion.Euler(0f, (float)rng.NextDouble() * 360f, 0f),
                    new Vector3(sr * 1.15f, sr * 0.72f, sr * 1.15f)));
            }
        }
        attempts = 0;
        while (grassTransforms.Count < 520 && attempts++ < 5500)
        {
            float px, pz;
            if (attempts < 4000 && treePositions.Count > 0)
            {
                var tp = treePositions[rng.Next(treePositions.Count)];
                float ang = (float)rng.NextDouble() * Mathf.PI * 2f, r = Mathf.Lerp(0.4f, 12.0f, (float)rng.NextDouble());
                px = tp.x + Mathf.Cos(ang) * r; pz = tp.y + Mathf.Sin(ang) * r;
            }
            else if (waterPts.Count > 0)
            {
                var wp = waterPts[rng.Next(waterPts.Count)];
                float ang = (float)rng.NextDouble() * Mathf.PI * 2f, r = Mathf.Lerp(0.8f, 4.2f, (float)rng.NextDouble());
                px = wp.x + Mathf.Cos(ang) * r; pz = wp.y + Mathf.Sin(ang) * r;
            }
            else break;
            if (!CheckValidGround(px, pz, 3.5f, out float gy, out Vector3 gn)) continue;
            float s = Mathf.Lerp(0.60f, 1.45f, (float)rng.NextDouble());
            grassTransforms.Add(Matrix4x4.TRS(new Vector3(px, gy - 0.05f, pz), Quaternion.FromToRotation(Vector3.up, gn) * Quaternion.Euler(0f, (float)rng.NextDouble() * 360f, 0f),
                new Vector3(s * Mathf.Lerp(0.9f, 1.3f, (float)rng.NextDouble()), s * Mathf.Lerp(0.62f, 1.0f, (float)rng.NextDouble()), s * Mathf.Lerp(0.9f, 1.3f, (float)rng.NextDouble()))));
        }

        // 2) ~180 Angular Desert Pebbles / Talus Scree around mesa & boulder pediments
        var nearRocks = new List<(float x, float z, float rad)>();
        foreach (var rf in rockFootprints)
            if (Mathf.Abs(rf.wx) < 280f && rf.wz > -240f && rf.wz < 320f)
                nearRocks.Add((rf.wx, rf.wz, rf.rad));

        attempts = 0;
        while (talusTransforms.Count < 180 && attempts++ < 3200)
        {
            float px, pz;
            if (attempts % 3 == 0 && nearRocks.Count > 0)
            {
                var rf = nearRocks[rng.Next(nearRocks.Count)];
                float ang = (float)rng.NextDouble() * Mathf.PI * 2f, r = rf.rad * Mathf.Lerp(0.92f, 1.45f, (float)rng.NextDouble());
                px = rf.x + Mathf.Cos(ang) * r; pz = rf.z + Mathf.Sin(ang) * r;
            }
            else if (attempts % 3 == 1 && boulderPositions.Count > 0)
            {
                var bp = boulderPositions[rng.Next(boulderPositions.Count)];
                float ang = (float)rng.NextDouble() * Mathf.PI * 2f, r = Mathf.Lerp(1.6f, 6.0f, (float)rng.NextDouble());
                px = bp.x + Mathf.Cos(ang) * r; pz = bp.y + Mathf.Sin(ang) * r;
            }
            else
            {
                px = Mathf.Lerp(playfieldBounds.min.x - 35f, playfieldBounds.max.x + 35f, (float)rng.NextDouble());
                pz = Mathf.Lerp(playfieldBounds.min.z - 25f, playfieldBounds.max.z + 35f, (float)rng.NextDouble());
            }
            if (!CheckValidGround(px, pz, 3.8f, out float y, out _) || !IsClearOfObstacles(px, pz, 0.8f)) continue;
            float sc = Mathf.Lerp(0.45f, 1.35f, (float)rng.NextDouble());
            talusTransforms.Add(Matrix4x4.TRS(new Vector3(px, y - 0.04f, pz),
                Quaternion.Euler(Mathf.Lerp(-16f, 16f, (float)rng.NextDouble()), (float)rng.NextDouble() * 360f, Mathf.Lerp(-16f, 16f, (float)rng.NextDouble())),
                new Vector3(sc, sc * 0.72f, sc * 0.9f)));
        }

        // 3) ~320 Close-range micro-pebbles around V3 / tank / shore / tree collars
        foreach (var tp in treePositions)
        {
            float ang = (float)rng.NextDouble() * Mathf.PI * 2f, r = Mathf.Lerp(0.55f, 1.15f, (float)rng.NextDouble());
            float px = tp.x + Mathf.Cos(ang) * r, pz = tp.y + Mathf.Sin(ang) * r;
            if (!CheckValidGround(px, pz, 2.8f, out float y, out _)) continue;
            float sn = Mathf.Lerp(0.14f, 0.34f, (float)rng.NextDouble());
            microPebbleTransforms.Add(Matrix4x4.TRS(new Vector3(px, y - 0.02f, pz),
                Quaternion.Euler(Mathf.Lerp(-16f, 16f, (float)rng.NextDouble()), (float)rng.NextDouble() * 360f, Mathf.Lerp(-16f, 16f, (float)rng.NextDouble())),
                new Vector3(sn * 1.25f, sn * 0.55f, sn * 1.15f)));
        }
        attempts = 0;
        Vector2 microFocus = 0.5f * (new Vector2(heroVehiclePos.x, heroVehiclePos.z) + new Vector2(rigPos.x, rigPos.z));
        while (microPebbleTransforms.Count < 320 && attempts++ < 4000)
        {
            float px = Mathf.Lerp(microFocus.x - 55f, microFocus.x + 55f, (float)rng.NextDouble());
            float pz = Mathf.Lerp(microFocus.y - 45f, microFocus.y + 45f, (float)rng.NextDouble());
            if (!CheckValidGround(px, pz, 2.4f, out float y, out _) || !IsClearOfObstacles(px, pz, 0.4f)) continue;
            float sn = Mathf.Lerp(0.14f, 0.32f, (float)rng.NextDouble());
            microPebbleTransforms.Add(Matrix4x4.TRS(new Vector3(px, y - 0.015f, pz),
                Quaternion.Euler(Mathf.Lerp(-14f, 14f, (float)rng.NextDouble()), (float)rng.NextDouble() * 360f, Mathf.Lerp(-14f, 14f, (float)rng.NextDouble())),
                new Vector3(sn, sn * 0.65f, sn * 0.95f)));
        }

        // 4) 499 shadow-casting stress tanks grounded on sculpted terrain
        var placedTankXZ = new List<Vector2>(500) { new Vector2(heroPos.x, heroPos.z) };
        attempts = 0;
        while (stressTankTransforms.Count < 499 && attempts++ < 30000)
        {
            bool nearWave = stressTankTransforms.Count < 160;
            float x = nearWave
                ? Mathf.Lerp(playfieldBounds.min.x - 40f, playfieldBounds.max.x + 40f, (float)rng.NextDouble())
                : Mathf.Lerp(playfieldBounds.min.x - 140f, playfieldBounds.max.x + 140f, (float)rng.NextDouble());
            float z = nearWave
                ? Mathf.Lerp(playfieldBounds.min.z - 25f, playfieldBounds.max.z + 90f, (float)rng.NextDouble())
                : Mathf.Lerp(playfieldBounds.min.z - 45f, playfieldBounds.max.z + 185f, (float)rng.NextDouble());

            if (!IsClearOfCamerasAndHero(x, z)) continue;
            if (waterGrid.MinDistXZ(x, z, 8f) < 6.2f) continue;
            if (roadGrid.MinDistXZ(x, z, 8f) < 6.0f) continue;
            if (!IsClearOfPuddles(x, z, 2.5f) || !IsClearOfObstacles(x, z, 3.8f)) continue;

            bool tooClose = false;
            var p2 = new Vector2(x, z);
            for (int ti = 0; ti < placedTankXZ.Count; ti++)
                if ((placedTankXZ[ti] - p2).sqrMagnitude < 7.5f * 7.5f) { tooClose = true; break; }
            if (tooClose) continue;

            if (!terrainSampler.SampleHeight(x, z, out float y, out Vector3 n)) continue;
            if (n.y < 0.80f || y < waterLevelY + 0.65f) continue;

            placedTankXZ.Add(p2);
            float yaw = -95f + ((float)rng.NextDouble() - 0.5f) * 48f;
            Quaternion q = Quaternion.FromToRotation(Vector3.up, n) * Quaternion.Euler(0f, yaw, 0f);
            stressTankTransforms.Add(Matrix4x4.TRS(new Vector3(x, y, z), q, Vector3.one));
        }
    }
}
