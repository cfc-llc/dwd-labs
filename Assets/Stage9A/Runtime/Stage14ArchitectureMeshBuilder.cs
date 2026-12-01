using System;
using System.Collections.Generic;
using Dwd.SimCore;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Stage 14B: Stage 9F-grade procedural mesh builder for multi-style destructible buildings,
/// bridges, falling structural chunks, and multi-material rubble mounds.
/// Supports full Cyberpunk <-> Steampunk 4-layer penetration blending and neighbor-aware cutaway craters.
/// </summary>
public sealed class Stage14ArchitectureMeshBuilder
{
    // MatCode constants matching Stage14_StructureLowPoly.shader uv0.x
    public const float MatConcrete    = 0f;
    public const float MatSteel       = 1f;
    public const float MatCorrugated  = 2f;
    public const float MatLouver      = 3f;
    public const float MatWindow      = 4f;
    public const float MatSignAtlas   = 5f;
    public const float MatBrick       = 6f;
    public const float MatCopperBrass = 7f;
    public const float MatSlateRoof   = 8f;
    public const float MatVintageSign = 9f;
    public const float MatStone       = 10f;

    // EmCode constants matching Stage14_StructureLowPoly.shader uv0.y
    public const float EmOff        = 0f;
    public const float EmBeacon     = 2f;
    public const float EmSignAtlas  = 3f;
    public const float EmDirectNeon = 4f;
    public const float EmWarmLantern = 5f;

    public struct SmokeEmitterPoint
    {
        public Vector3 LocalPos;
        public bool IsSteamLeak; // true = white pressurized steam pipe burst, false = chimney smoke plume
        public float Scale;
    }

    public struct WindmillAnchor
    {
        public int HostBayIndex;
        public Vector3 LocalPos;
        public float BladeRadius;
        public float YawDeg;
    }

    struct DetRng
    {
        uint state;
        public DetRng(uint seed) { state = seed == 0u ? 0x9E3779B9u : seed; }
        public uint NextU()
        {
            uint x = state;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            state = x;
            return x;
        }
        public float NextF() => (NextU() & 0x00FFFFFFu) / 16777216f;
        public float Range(float min, float max) => min + (max - min) * NextF();
        public int RangeInt(int minIncl, int maxExcl) => maxExcl <= minIncl ? minIncl : minIncl + (int)(NextU() % (uint)(maxExcl - minIncl));
        public bool Chance(float p) => NextF() < p;
    }

    sealed class MeshData
    {
        public readonly List<Vector3> verts = new List<Vector3>(16384);
        public readonly List<Vector3> norms = new List<Vector3>(16384);
        public readonly List<Color32> cols  = new List<Color32>(16384);
        public readonly List<Vector4> uv0   = new List<Vector4>(16384);
        public readonly List<Vector2> uv1   = new List<Vector2>(16384);
        public readonly List<Vector2> uv2   = new List<Vector2>(16384);
        public readonly List<int> tris      = new List<int>(24576);

        public void Clear()
        {
            verts.Clear(); norms.Clear(); cols.Clear();
            uv0.Clear(); uv1.Clear(); uv2.Clear(); tris.Clear();
        }

        static Color32 PackColorAO(Color col, float ao)
        {
            Color32 c = col;
            c.a = (byte)Mathf.Clamp(Mathf.RoundToInt(ao * 255f), 40, 255);
            return c;
        }

        public void AddQuadEx(
            Vector3 a, Vector3 b, Vector3 c, Vector3 d,
            Color col,
            float aoA, float aoB, float aoC, float aoD,
            float matCode, float emCode, float metallic,
            Vector2 sUvA, Vector2 sUvB, Vector2 sUvC, Vector2 sUvD,
            float scorch, float styleFlag, float baseFloorY = 0f)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            if (n.sqrMagnitude < 1e-10f) return;
            n.Normalize();
            int i = verts.Count;
            verts.Add(a); verts.Add(b); verts.Add(c); verts.Add(d);
            norms.Add(n); norms.Add(n); norms.Add(n); norms.Add(n);
            cols.Add(PackColorAO(col, aoA));
            cols.Add(PackColorAO(col, aoB));
            cols.Add(PackColorAO(col, aoC));
            cols.Add(PackColorAO(col, aoD));
            uv0.Add(new Vector4(matCode, emCode, a.y - baseFloorY, metallic));
            uv0.Add(new Vector4(matCode, emCode, b.y - baseFloorY, metallic));
            uv0.Add(new Vector4(matCode, emCode, c.y - baseFloorY, metallic));
            uv0.Add(new Vector4(matCode, emCode, d.y - baseFloorY, metallic));
            uv1.Add(sUvA); uv1.Add(sUvB); uv1.Add(sUvC); uv1.Add(sUvD);
            Vector2 dMeta = new Vector2(scorch, styleFlag);
            uv2.Add(dMeta); uv2.Add(dMeta); uv2.Add(dMeta); uv2.Add(dMeta);
            tris.Add(i); tris.Add(i + 1); tris.Add(i + 2);
            tris.Add(i); tris.Add(i + 2); tris.Add(i + 3);
        }

        public void AddQuadChecked(
            Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 expectedNormal,
            Color col, float aoA, float aoB, float aoC, float aoD,
            float matCode, float emCode, float metallic,
            float scorch, float styleFlag, float baseFloorY = 0f)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            if (n.sqrMagnitude < 1e-10f) return;
            if (Vector3.Dot(n, expectedNormal) >= 0f)
                AddQuadEx(a, b, c, d, col, aoA, aoB, aoC, aoD, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
            else
                AddQuadEx(a, d, c, b, col, aoA, aoD, aoC, aoB, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
        }

        public void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color col, float matCode, float emCode, float metallic, float ao, float scorch, float styleFlag, float baseFloorY = 0f)
        {
            AddQuadEx(a, b, c, d, col, ao, ao, ao, ao, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
        }

        public void AddTriChecked(Vector3 a, Vector3 b, Vector3 c, Vector3 expectedNormal, Color col, float matCode, float emCode, float metallic, float ao, float scorch, float styleFlag, float baseFloorY = 0f)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            if (n.sqrMagnitude < 1e-10f) return;
            if (Vector3.Dot(n, expectedNormal) < 0f)
            {
                Vector3 tmp = b; b = c; c = tmp;
                n = -n;
            }
            n.Normalize();
            Color32 c32 = PackColorAO(col, ao);
            int i = verts.Count;
            verts.Add(a); verts.Add(b); verts.Add(c);
            norms.Add(n); norms.Add(n); norms.Add(n);
            cols.Add(c32); cols.Add(c32); cols.Add(c32);
            uv0.Add(new Vector4(matCode, emCode, a.y - baseFloorY, metallic));
            uv0.Add(new Vector4(matCode, emCode, b.y - baseFloorY, metallic));
            uv0.Add(new Vector4(matCode, emCode, c.y - baseFloorY, metallic));
            uv1.Add(Vector2.zero); uv1.Add(Vector2.zero); uv1.Add(Vector2.zero);
            Vector2 dMeta = new Vector2(scorch, styleFlag);
            uv2.Add(dMeta); uv2.Add(dMeta); uv2.Add(dMeta);
            tris.Add(i); tris.Add(i + 1); tris.Add(i + 2);
        }

        public void AddBoxAO(Vector3 center, Vector3 size, Color col, float matCode, float emCode, float metallic, float aoTop, float aoBot, float scorch, float styleFlag, float baseFloorY = 0f, bool skipBottom = false)
        {
            float hx = size.x * 0.5f, hy = size.y * 0.5f, hz = size.z * 0.5f;
            float x0 = center.x - hx, x1 = center.x + hx;
            float y0 = center.y - hy, y1 = center.y + hy;
            float z0 = center.z - hz, z1 = center.z + hz;

            AddQuadEx(new Vector3(x0, y1, z0), new Vector3(x0, y1, z1), new Vector3(x1, y1, z1), new Vector3(x1, y1, z0),
                col, aoTop, aoTop, aoTop, aoTop, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
            if (!skipBottom)
            {
                float bAo = aoBot * 0.75f;
                AddQuadEx(new Vector3(x0, y0, z1), new Vector3(x0, y0, z0), new Vector3(x1, y0, z0), new Vector3(x1, y0, z1),
                    col, bAo, bAo, bAo, bAo, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
            }
            AddQuadEx(new Vector3(x1, y0, z1), new Vector3(x1, y1, z1), new Vector3(x0, y1, z1), new Vector3(x0, y0, z1),
                col, aoBot, aoTop, aoTop, aoBot, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
            AddQuadEx(new Vector3(x0, y0, z0), new Vector3(x0, y1, z0), new Vector3(x1, y1, z0), new Vector3(x1, y0, z0),
                col, aoBot, aoTop, aoTop, aoBot, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
            AddQuadEx(new Vector3(x1, y0, z0), new Vector3(x1, y1, z0), new Vector3(x1, y1, z1), new Vector3(x1, y0, z1),
                col, aoBot, aoTop, aoTop, aoBot, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
            AddQuadEx(new Vector3(x0, y0, z1), new Vector3(x0, y1, z1), new Vector3(x0, y1, z0), new Vector3(x0, y0, z0),
                col, aoBot, aoTop, aoTop, aoBot, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
        }

        public void AddBoxOriented(Vector3 center, Vector3 size, Quaternion rot, Color col, float matCode, float emCode, float metallic, float aoTop, float aoBot, float scorch, float styleFlag, float baseFloorY = 0f)
        {
            Vector3 hx = rot * new Vector3(size.x * 0.5f, 0f, 0f);
            Vector3 hy = rot * new Vector3(0f, size.y * 0.5f, 0f);
            Vector3 hz = rot * new Vector3(0f, 0f, size.z * 0.5f);

            Vector3 p000 = center - hx - hy - hz;
            Vector3 p100 = center + hx - hy - hz;
            Vector3 p110 = center + hx + hy - hz;
            Vector3 p010 = center - hx + hy - hz;
            Vector3 p001 = center - hx - hy + hz;
            Vector3 p101 = center + hx - hy + hz;
            Vector3 p111 = center + hx + hy + hz;
            Vector3 p011 = center - hx + hy + hz;

            AddQuadEx(p010, p011, p111, p110, col, aoTop, aoTop, aoTop, aoTop, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
            AddQuadEx(p001, p000, p100, p101, col, aoBot * 0.75f, aoBot * 0.75f, aoBot * 0.75f, aoBot * 0.75f, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
            AddQuadEx(p101, p111, p011, p001, col, aoBot, aoTop, aoTop, aoBot, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
            AddQuadEx(p000, p010, p110, p100, col, aoBot, aoTop, aoTop, aoBot, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
            AddQuadEx(p100, p110, p111, p101, col, aoBot, aoTop, aoTop, aoBot, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
            AddQuadEx(p001, p011, p010, p000, col, aoBot, aoTop, aoTop, aoBot, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
        }

        public void AddFrustum(Vector3 baseCenter, float botW, float botD, float topW, float topD, float height, Color col, float matCode, float metallic, float aoTop, float aoBot, float scorch, float styleFlag, float baseFloorY = 0f, bool capTop = true)
        {
            float y0 = baseCenter.y, y1 = baseCenter.y + height;
            float bx0 = baseCenter.x - botW * 0.5f, bx1 = baseCenter.x + botW * 0.5f;
            float bz0 = baseCenter.z - botD * 0.5f, bz1 = baseCenter.z + botD * 0.5f;
            float tx0 = baseCenter.x - topW * 0.5f, tx1 = baseCenter.x + topW * 0.5f;
            float tz0 = baseCenter.z - topD * 0.5f, tz1 = baseCenter.z + topD * 0.5f;

            if (capTop)
            {
                AddQuadEx(new Vector3(tx0, y1, tz0), new Vector3(tx0, y1, tz1), new Vector3(tx1, y1, tz1), new Vector3(tx1, y1, tz0),
                    col, aoTop, aoTop, aoTop, aoTop, matCode, 0f, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
            }
            AddQuadEx(new Vector3(bx1, y0, bz1), new Vector3(tx1, y1, tz1), new Vector3(tx0, y1, tz1), new Vector3(bx0, y0, bz1),
                col, aoBot, aoTop, aoTop, aoBot, matCode, 0f, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
            AddQuadEx(new Vector3(bx0, y0, bz0), new Vector3(tx0, y1, tz0), new Vector3(tx1, y1, tz0), new Vector3(bx1, y0, bz0),
                col, aoBot, aoTop, aoTop, aoBot, matCode, 0f, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
            AddQuadEx(new Vector3(bx1, y0, bz0), new Vector3(tx1, y1, tz0), new Vector3(tx1, y1, tz1), new Vector3(bx1, y0, bz1),
                col, aoBot, aoTop, aoTop, aoBot, matCode, 0f, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
            AddQuadEx(new Vector3(bx0, y0, bz1), new Vector3(tx0, y1, tz1), new Vector3(tx0, y1, tz0), new Vector3(bx0, y0, bz0),
                col, aoBot, aoTop, aoTop, aoBot, matCode, 0f, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
        }

        public void AddCylinder(Vector3 baseCenter, float radiusBottom, float radiusTop, float height, int segs, Color col, float matCode, float metallic, float emCode, bool capTop, float aoTop, float aoBot, float scorch, float styleFlag, float baseFloorY = 0f)
        {
            float y0 = baseCenter.y;
            float y1 = baseCenter.y + height;
            Vector3 topCenter = new Vector3(baseCenter.x, y1, baseCenter.z);
            for (int i = 0; i < segs; i++)
            {
                float a0 = (i / (float)segs) * Mathf.PI * 2f;
                float a1 = ((i + 1) / (float)segs) * Mathf.PI * 2f;
                float c0 = Mathf.Cos(a0), s0 = Mathf.Sin(a0);
                float c1 = Mathf.Cos(a1), s1 = Mathf.Sin(a1);
                Vector3 b0 = new Vector3(baseCenter.x + c0 * radiusBottom, y0, baseCenter.z + s0 * radiusBottom);
                Vector3 b1 = new Vector3(baseCenter.x + c1 * radiusBottom, y0, baseCenter.z + s1 * radiusBottom);
                Vector3 t0 = new Vector3(baseCenter.x + c0 * radiusTop, y1, baseCenter.z + s0 * radiusTop);
                Vector3 t1 = new Vector3(baseCenter.x + c1 * radiusTop, y1, baseCenter.z + s1 * radiusTop);
                AddQuadEx(b1, t1, t0, b0, col, aoBot, aoTop, aoTop, aoBot, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero, scorch, styleFlag, baseFloorY);
                if (capTop && radiusTop > 0.01f)
                    AddTriChecked(topCenter, t1, t0, Vector3.up, col, matCode, emCode, metallic, aoTop, scorch, styleFlag, baseFloorY);
            }
        }

        public void AddStrut(Vector3 p0, Vector3 p1, float radius, Color col, float metallic, float ao, float scorch, float styleFlag, float matCode = MatSteel, float baseFloorY = 0f)
        {
            Vector3 d = p1 - p0;
            float len = d.magnitude;
            if (len < 1e-4f) return;
            Vector3 fwd = d / len;
            Vector3 refUp = Mathf.Abs(fwd.y) > 0.95f ? Vector3.right : Vector3.up;
            Vector3 side = Vector3.Cross(fwd, refUp).normalized * radius;
            Vector3 up = Vector3.Cross(side, fwd).normalized * radius;

            Vector3[] r0 = { p0 + side + up, p0 - side + up, p0 - side - up, p0 + side - up };
            Vector3[] r1 = { p1 + side + up, p1 - side + up, p1 - side - up, p1 + side - up };
            for (int i = 0; i < 4; i++)
            {
                int ni = (i + 1) % 4;
                AddQuad(r0[i], r1[i], r1[ni], r0[ni], col, matCode, EmOff, metallic, ao, scorch, styleFlag, baseFloorY);
            }
        }

        public static void ComputeTubeRing(Vector3 center, Vector3 tangent, float radius, int segs, Vector3[] outRing)
        {
            Vector3 refUp = Mathf.Abs(tangent.y) > 0.94f ? Vector3.right : Vector3.up;
            Vector3 u = Vector3.Cross(tangent, refUp).normalized;
            Vector3 v = Vector3.Cross(tangent, u).normalized;
            for (int i = 0; i < segs; i++)
            {
                float a = (i / (float)segs) * Mathf.PI * 2f;
                outRing[i] = center + (u * Mathf.Cos(a) + v * Mathf.Sin(a)) * radius;
            }
        }

        public void AddPipePath(Vector3[] pts, float radius, int segs, Color col, Color flangeCol, float matCode, float metallic, float scorch, float styleFlag, bool addFlanges = true, float baseFloorY = 0f)
        {
            if (pts == null || pts.Length < 2) return;
            var ringA = new Vector3[segs];
            var ringB = new Vector3[segs];
            var rings = new Vector3[pts.Length][];

            for (int p = 0; p < pts.Length; p++)
            {
                Vector3 dir;
                if (p == 0) dir = (pts[1] - pts[0]).normalized;
                else if (p == pts.Length - 1) dir = (pts[p] - pts[p - 1]).normalized;
                else
                {
                    Vector3 d0 = (pts[p] - pts[p - 1]).normalized;
                    Vector3 d1 = (pts[p + 1] - pts[p]).normalized;
                    dir = d0 + d1;
                    dir = dir.sqrMagnitude > 1e-4f ? dir.normalized : d0;
                }
                rings[p] = new Vector3[segs];
                ComputeTubeRing(pts[p], dir, radius, segs, rings[p]);
            }

            for (int p = 0; p < pts.Length - 1; p++)
            {
                for (int i = 0; i < segs; i++)
                {
                    int ni = (i + 1) % segs;
                    AddQuad(rings[p][i], rings[p + 1][i], rings[p + 1][ni], rings[p][ni], col, matCode, EmOff, metallic, 0.74f, scorch, styleFlag, baseFloorY);
                }

                if (addFlanges)
                {
                    float segLen = Vector3.Distance(pts[p], pts[p + 1]);
                    if (segLen > 3.2f)
                    {
                        Vector3 d = (pts[p + 1] - pts[p]) / segLen;
                        int flangeCount = Mathf.Min(3, Mathf.FloorToInt(segLen / 3.8f));
                        for (int fc = 1; fc <= flangeCount; fc++)
                        {
                            float t = fc / (float)(flangeCount + 1);
                            Vector3 fcPos = Vector3.Lerp(pts[p], pts[p + 1], t);
                            ComputeTubeRing(fcPos - d * 0.08f, d, radius * 1.34f, segs, ringA);
                            ComputeTubeRing(fcPos + d * 0.08f, d, radius * 1.34f, segs, ringB);
                            for (int i = 0; i < segs; i++)
                            {
                                int ni = (i + 1) % segs;
                                AddQuad(ringA[i], ringB[i], ringB[ni], ringA[ni], flangeCol, matCode, EmOff, 0.8f, 0.56f, scorch, styleFlag, baseFloorY);
                            }
                        }
                    }
                }
            }

            if (addFlanges && pts.Length > 2)
            {
                for (int p = 1; p < pts.Length - 1; p++)
                {
                    Vector3 d = (pts[p] - pts[p - 1]).normalized;
                    ComputeTubeRing(pts[p] - d * 0.10f, d, radius * 1.36f, segs, ringA);
                    ComputeTubeRing(pts[p] + d * 0.10f, d, radius * 1.36f, segs, ringB);
                    for (int i = 0; i < segs; i++)
                    {
                        int ni = (i + 1) % segs;
                        AddQuad(ringA[i], ringB[i], ringB[ni], ringA[ni], flangeCol, matCode, EmOff, 0.8f, 0.56f, scorch, styleFlag, baseFloorY);
                    }
                }
            }
        }

        public void AddCatenaryCable(Vector3 p0, Vector3 p1, float sag, float radius, int segs, Color col, float scorch, float styleFlag, float baseFloorY = 0f)
        {
            const int sides = 3;
            Vector3[][] rings = new Vector3[segs + 1][];
            for (int s = 0; s <= segs; s++)
            {
                float t = s / (float)segs;
                Vector3 pos = Vector3.Lerp(p0, p1, t);
                pos.y -= 4f * sag * t * (1f - t);

                float tNext = Mathf.Min(1f, t + 0.05f);
                float tPrev = Mathf.Max(0f, t - 0.05f);
                Vector3 pPrev = Vector3.Lerp(p0, p1, tPrev); pPrev.y -= 4f * sag * tPrev * (1f - tPrev);
                Vector3 pNext = Vector3.Lerp(p0, p1, tNext); pNext.y -= 4f * sag * tNext * (1f - tNext);
                Vector3 dir = pNext - pPrev;
                dir = dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.forward;

                rings[s] = new Vector3[sides];
                ComputeTubeRing(pos, dir, radius, sides, rings[s]);
            }

            for (int s = 0; s < segs; s++)
            {
                for (int i = 0; i < sides; i++)
                {
                    int ni = (i + 1) % sides;
                    AddQuad(rings[s][i], rings[s + 1][i], rings[s + 1][ni], rings[s][ni], col, MatSteel, EmOff, 0.25f, 0.45f, scorch, styleFlag, baseFloorY);
                }
            }
        }

        /// <summary>
        /// Real-typography sign panel from Stage9F_CyberSigns.png (upright, non-mirrored UV math).
        /// Supports both Cyberpunk Neon signage and Steampunk Vintage Riveted Bronze signage.
        /// </summary>
        public void AddSignPanel(
            Vector3 center,
            Vector3 faceNormal,
            float width,
            float height,
            bool isVertical,
            int atlasIdx,
            Color frameCol,
            bool doubleSided,
            bool withWallBrackets,
            Vector3 wallDir,
            bool isSteampunkSign,
            float scorch,
            float baseFloorY = 0f,
            float tiltDegZ = 0f)
        {
            Vector3 n = faceNormal.normalized;
            Vector3 rightDir = Vector3.Cross(n, Vector3.up).normalized;
            Vector3 up = Vector3.up;
            if (Mathf.Abs(tiltDegZ) > 0.1f)
            {
                Quaternion qTilt = Quaternion.AngleAxis(tiltDegZ, n);
                rightDir = qTilt * rightDir;
                up = qTilt * up;
            }

            atlasIdx = Mathf.Abs(atlasIdx) % 16;
            float u0, u1, v0, v1;
            const float padU = 0.002f;
            const float padV = 0.002f;
            if (isVertical)
            {
                int col = atlasIdx % 8;
                int row = atlasIdx / 8;
                u0 = col / 8f + padU;
                u1 = (col + 1) / 8f - padU;
                v1 = 1f - row * 0.25f - padV;
                v0 = v1 - 0.25f + padV * 2f;
            }
            else
            {
                int col = atlasIdx % 4;
                int row = atlasIdx / 4;
                u0 = col / 4f + padU;
                u1 = (col + 1) / 4f - padU;
                v1 = 0.5f - row * 0.125f - padV;
                v0 = v1 - 0.125f + padV * 2f;
            }

            float hw = width * 0.5f;
            float hh = height * 0.5f;
            float boxHalfDepth = 0.12f;
            float styleF = isSteampunkSign ? 1f : 0f;
            float signMat = isSteampunkSign ? MatVintageSign : MatSignAtlas;

            if (withWallBrackets)
            {
                Vector3 wNorm = wallDir.normalized;
                float armLen = 0.68f;
                AddStrut(center + up * (hh * 0.62f), center + up * (hh * 0.62f) + wNorm * armLen, 0.06f, frameCol, 0.72f, 0.55f, scorch, styleF, MatSteel, baseFloorY);
                AddStrut(center - up * (hh * 0.62f), center - up * (hh * 0.62f) + wNorm * armLen, 0.06f, frameCol, 0.72f, 0.55f, scorch, styleF, MatSteel, baseFloorY);
                AddStrut(center - up * (hh * 0.22f), center + up * (hh * 0.42f) + wNorm * armLen, 0.048f, frameCol, 0.72f, 0.55f, scorch, styleF, MatSteel, baseFloorY);
            }

            Vector3 fBL = center + n * boxHalfDepth - rightDir * (hw + 0.06f) - up * (hh + 0.06f);
            Vector3 fBR = center + n * boxHalfDepth + rightDir * (hw + 0.06f) - up * (hh + 0.06f);
            Vector3 fTR = center + n * boxHalfDepth + rightDir * (hw + 0.06f) + up * (hh + 0.06f);
            Vector3 fTL = center + n * boxHalfDepth - rightDir * (hw + 0.06f) + up * (hh + 0.06f);

            Vector3 bBL = center - n * boxHalfDepth - rightDir * (hw + 0.06f) - up * (hh + 0.06f);
            Vector3 bBR = center - n * boxHalfDepth + rightDir * (hw + 0.06f) - up * (hh + 0.06f);
            Vector3 bTR = center - n * boxHalfDepth + rightDir * (hw + 0.06f) + up * (hh + 0.06f);
            Vector3 bTL = center - n * boxHalfDepth - rightDir * (hw + 0.06f) + up * (hh + 0.06f);

            AddQuad(bTL, bTR, fTR, fTL, frameCol, MatSteel, EmOff, 0.7f, 0.90f, scorch, styleF, baseFloorY);
            AddQuad(fBL, fBR, bBR, bBL, frameCol, MatSteel, EmOff, 0.7f, 0.42f, scorch, styleF, baseFloorY);
            AddQuad(bBL, bTL, fTL, fBL, frameCol, MatSteel, EmOff, 0.7f, 0.65f, scorch, styleF, baseFloorY);
            AddQuad(fBR, fTR, bTR, bBR, frameCol, MatSteel, EmOff, 0.7f, 0.65f, scorch, styleF, baseFloorY);
            AddQuad(bBR, bTR, bTL, bBL, frameCol, MatSteel, EmOff, 0.7f, 0.55f, scorch, styleF, baseFloorY);
            AddQuad(fBL, fTL, fTR, fBR, frameCol, MatSteel, EmOff, 0.7f, 0.55f, scorch, styleF, baseFloorY);

            Vector3 pC = center + n * (boxHalfDepth + 0.018f);
            Vector3 pBL = pC - rightDir * hw - up * hh;
            Vector3 pTL = pC - rightDir * hw + up * hh;
            Vector3 pTR = pC + rightDir * hw + up * hh;
            Vector3 pBR = pC + rightDir * hw - up * hh;
            AddQuadEx(pBL, pTL, pTR, pBR, Color.white, 1f, 1f, 1f, 1f, signMat, EmSignAtlas, 0f,
                new Vector2(u0, v0), new Vector2(u0, v1), new Vector2(u1, v1), new Vector2(u1, v0), scorch, styleF, baseFloorY);

            if (doubleSided)
            {
                Vector3 bn = -n;
                Vector3 br = -rightDir;
                Vector3 qC = center + bn * (boxHalfDepth + 0.018f);
                Vector3 qBL = qC - br * hw - up * hh;
                Vector3 qTL = qC - br * hw + up * hh;
                Vector3 qTR = qC + br * hw + up * hh;
                Vector3 qBR = qC + br * hw - up * hh;
                AddQuadEx(qBL, qTL, qTR, qBR, Color.white, 1f, 1f, 1f, 1f, signMat, EmSignAtlas, 0f,
                    new Vector2(u0, v0), new Vector2(u0, v1), new Vector2(u1, v1), new Vector2(u1, v0), scorch, styleF, baseFloorY);
            }
        }

        public void AddSlopedAwning(Vector3 wallTopPos, Vector3 faceNormal, float width, float depth, float drop, Color corrCol, Color steelCol, float scorch, float styleFlag, float baseFloorY = 0f)
        {
            Vector3 n = faceNormal.normalized;
            Vector3 r = Vector3.Cross(n, Vector3.up).normalized;
            float hw = width * 0.5f;
            float thick = 0.11f;

            Vector3 inL = wallTopPos - r * hw;
            Vector3 inR = wallTopPos + r * hw;
            Vector3 outL = wallTopPos + n * depth - Vector3.up * drop - r * hw;
            Vector3 outR = wallTopPos + n * depth - Vector3.up * drop + r * hw;

            Vector3 bInL = inL - Vector3.up * thick;
            Vector3 bInR = inR - Vector3.up * thick;
            Vector3 bOutL = outL - Vector3.up * thick;
            Vector3 bOutR = outR - Vector3.up * thick;

            AddQuadChecked(inL, inR, outR, outL, Vector3.up + n * 0.4f, corrCol, 0.90f, 0.90f, 0.95f, 0.95f, MatCorrugated, EmOff, 0.45f, scorch, styleFlag, baseFloorY);
            AddQuadChecked(bOutL, bOutR, bInR, bInL, Vector3.down, steelCol, 0.45f, 0.45f, 0.32f, 0.32f, MatSteel, EmOff, 0.6f, scorch, styleFlag, baseFloorY);
            AddQuadChecked(bOutL, outL, outR, bOutR, n, steelCol, 0.72f, 0.72f, 0.72f, 0.72f, MatSteel, EmOff, 0.65f, scorch, styleFlag, baseFloorY);
            AddQuadChecked(bInL, inL, outL, bOutL, -r, steelCol, 0.68f, 0.68f, 0.68f, 0.68f, MatSteel, EmOff, 0.65f, scorch, styleFlag, baseFloorY);
            AddQuadChecked(bOutR, outR, inR, bInR, r, steelCol, 0.68f, 0.68f, 0.68f, 0.68f, MatSteel, EmOff, 0.65f, scorch, styleFlag, baseFloorY);

            int ties = width > 4.6f ? 3 : 2;
            for (int i = 0; i < ties; i++)
            {
                float x = (ties == 1) ? 0f : Mathf.Lerp(-hw * 0.78f, hw * 0.78f, i / (float)(ties - 1));
                Vector3 aOut = wallTopPos + r * x + n * (depth * 0.85f) - Vector3.up * (drop * 0.85f);
                Vector3 aWall = wallTopPos + r * x + Vector3.up * 1.15f;
                AddStrut(aOut, aWall, 0.042f, steelCol, 0.75f, 0.65f, scorch, styleFlag, MatSteel, baseFloorY);
            }
        }

        public void AddCatwalkBalcony(Vector3 wallPos, Vector3 faceNormal, float width, float depth, Color steelCol, Color accentCol, float scorch, float styleFlag, float baseFloorY = 0f)
        {
            Vector3 n = faceNormal.normalized;
            Vector3 r = Vector3.Cross(n, Vector3.up).normalized;
            Vector3 deckCenter = wallPos + n * (depth * 0.5f);
            Vector3 deckSize = new Vector3(
                Mathf.Abs(r.x) * width + Mathf.Abs(n.x) * depth,
                0.20f,
                Mathf.Abs(r.z) * width + Mathf.Abs(n.z) * depth);
            AddBoxAO(deckCenter, deckSize, steelCol, MatSteel, EmOff, 0.7f, 0.90f, 0.36f, scorch, styleFlag, baseFloorY, skipBottom: false);

            float hw = width * 0.5f;
            int brackets = width > 4.8f ? 3 : 2;
            for (int i = 0; i < brackets; i++)
            {
                float x = Mathf.Lerp(-hw * 0.8f, hw * 0.8f, i / (float)(brackets - 1));
                AddStrut(wallPos + r * x - Vector3.up * 1.05f, wallPos + r * x + n * (depth * 0.9f) - Vector3.up * 0.1f, 0.07f, steelCol, 0.7f, 0.45f, scorch, styleFlag, MatSteel, baseFloorY);
            }

            float railH = 0.92f;
            int posts = Mathf.Max(3, Mathf.FloorToInt(width / 1.7f) + 1);
            for (int i = 0; i < posts; i++)
            {
                float x = Mathf.Lerp(-hw + 0.08f, hw - 0.08f, i / (float)(posts - 1));
                Vector3 pBase = wallPos + r * x + n * (depth - 0.08f);
                AddStrut(pBase, pBase + Vector3.up * railH, 0.04f, steelCol, 0.7f, 0.75f, scorch, styleFlag, MatSteel, baseFloorY);
            }
            Vector3 fL = wallPos - r * (hw - 0.08f) + n * (depth - 0.08f);
            Vector3 fR = wallPos + r * (hw - 0.08f) + n * (depth - 0.08f);
            Vector3 bL = wallPos - r * (hw - 0.08f);
            Vector3 bR = wallPos + r * (hw - 0.08f);
            AddStrut(fL + Vector3.up * railH, fR + Vector3.up * railH, 0.042f, accentCol, 0.65f, 0.85f, scorch, styleFlag, MatSteel, baseFloorY);
            AddStrut(fL + Vector3.up * (railH * 0.52f), fR + Vector3.up * (railH * 0.52f), 0.03f, steelCol, 0.7f, 0.75f, scorch, styleFlag, MatSteel, baseFloorY);
            AddStrut(bL + Vector3.up * railH, fL + Vector3.up * railH, 0.042f, accentCol, 0.65f, 0.85f, scorch, styleFlag, MatSteel, baseFloorY);
            AddStrut(bR + Vector3.up * railH, fR + Vector3.up * railH, 0.042f, accentCol, 0.65f, 0.85f, scorch, styleFlag, MatSteel, baseFloorY);
        }

        public void AddRecessedWindow(
            Vector3 wallCenter, Vector3 faceNormal, Vector3 rightDir,
            float winW, float winH, Color frameCol, Color glassCol,
            float litSeed, bool addRainHood, bool addACOrVentBelow, Color acCol,
            bool isSteampunk, float scorch, float baseFloorY = 0f)
        {
            Vector3 up = Vector3.up;
            float hw = winW * 0.5f, hh = winH * 0.5f;
            float ft = isSteampunk ? 0.11f : 0.09f;
            float styleFlag = isSteampunk ? 1f : 0f;
            float frameMat = isSteampunk ? MatStone : MatSteel;

            Vector3 cIn = wallCenter + faceNormal * 0.02f;
            Vector3 cOut = wallCenter + faceNormal * 0.22f;

            Vector3 oBL = cOut - rightDir * (hw + ft) - up * (hh + ft);
            Vector3 oBR = cOut + rightDir * (hw + ft) - up * (hh + ft);
            Vector3 oTR = cOut + rightDir * (hw + ft) + up * (hh + ft);
            Vector3 oTL = cOut - rightDir * (hw + ft) + up * (hh + ft);

            Vector3 fBL = cOut - rightDir * hw - up * hh;
            Vector3 fBR = cOut + rightDir * hw - up * hh;
            Vector3 fTR = cOut + rightDir * hw + up * hh;
            Vector3 fTL = cOut - rightDir * hw + up * hh;

            Vector3 iBL = cIn - rightDir * hw - up * hh;
            Vector3 iBR = cIn + rightDir * hw - up * hh;
            Vector3 iTR = cIn + rightDir * hw + up * hh;
            Vector3 iTL = cIn - rightDir * hw + up * hh;

            AddQuadChecked(iBL, iTL, iTR, iBR, faceNormal, glassCol, 0.92f, 0.92f, 0.92f, 0.92f, MatWindow, litSeed, 0.25f, scorch, styleFlag, baseFloorY);
            // Deeply shadowed inner jambs
            AddQuadChecked(fTL, iTL, iTR, fTR, Vector3.down, frameCol, 0.65f, 0.30f, 0.30f, 0.65f, frameMat, EmOff, 0.45f, scorch, styleFlag, baseFloorY);
            AddQuadChecked(iBL, fBL, fBR, iBR, Vector3.up, frameCol, 0.35f, 0.72f, 0.72f, 0.35f, frameMat, EmOff, 0.45f, scorch, styleFlag, baseFloorY);
            AddQuadChecked(fBL, fTL, iTL, iBL, rightDir, frameCol, 0.65f, 0.65f, 0.32f, 0.32f, frameMat, EmOff, 0.45f, scorch, styleFlag, baseFloorY);
            AddQuadChecked(iBR, iTR, fTR, fBR, -rightDir, frameCol, 0.32f, 0.32f, 0.65f, 0.65f, frameMat, EmOff, 0.45f, scorch, styleFlag, baseFloorY);

            // Outer frame surround
            AddQuadChecked(oTL, fTL, fTR, oTR, faceNormal, frameCol, 0.85f, 0.85f, 0.85f, 0.85f, frameMat, EmOff, 0.45f, scorch, styleFlag, baseFloorY);
            AddQuadChecked(fBL, oBL, oBR, fBR, faceNormal, frameCol, 0.60f, 0.60f, 0.60f, 0.60f, frameMat, EmOff, 0.45f, scorch, styleFlag, baseFloorY);
            AddQuadChecked(oBL, oTL, fTL, fBL, faceNormal, frameCol, 0.74f, 0.74f, 0.74f, 0.74f, frameMat, EmOff, 0.45f, scorch, styleFlag, baseFloorY);
            AddQuadChecked(fBR, fTR, oTR, oBR, faceNormal, frameCol, 0.74f, 0.74f, 0.74f, 0.74f, frameMat, EmOff, 0.45f, scorch, styleFlag, baseFloorY);

            if (isSteampunk)
            {
                // Chunky stone sill ledge + arched keystone header band
                AddBoxAO(cOut - up * (hh + ft + 0.05f),
                    new Vector3(Mathf.Abs(rightDir.x) * (winW + 0.42f) + Mathf.Abs(faceNormal.x) * 0.28f, 0.16f, Mathf.Abs(rightDir.z) * (winW + 0.42f) + Mathf.Abs(faceNormal.z) * 0.28f),
                    frameCol, MatStone, EmOff, 0.15f, 0.90f, 0.50f, scorch, styleFlag, baseFloorY);
            }
            else if (addRainHood)
            {
                Vector3 hInL = cOut - rightDir * (hw + 0.14f) + up * (hh + 0.16f);
                Vector3 hInR = cOut + rightDir * (hw + 0.14f) + up * (hh + 0.16f);
                Vector3 hOutL = hInL + faceNormal * 0.46f - up * 0.16f;
                Vector3 hOutR = hInR + faceNormal * 0.46f - up * 0.16f;
                AddQuadChecked(hInL, hInR, hOutR, hOutL, Vector3.up + faceNormal * 0.4f, frameCol, 0.90f, 0.90f, 0.90f, 0.90f, MatCorrugated, EmOff, 0.5f, scorch, styleFlag, baseFloorY);
                AddQuadChecked(hOutL, hOutR, hInR, hInL, Vector3.down, frameCol, 0.35f, 0.35f, 0.35f, 0.35f, MatSteel, EmOff, 0.5f, scorch, styleFlag, baseFloorY);
            }

            if (addACOrVentBelow)
            {
                Vector3 acPos = wallCenter + faceNormal * 0.30f + rightDir * (hw * 0.42f) - up * (hh + 0.44f);
                Vector3 acSize = new Vector3(
                    Mathf.Abs(rightDir.x) * 0.72f + Mathf.Abs(faceNormal.x) * 0.42f,
                    0.46f,
                    Mathf.Abs(rightDir.z) * 0.72f + Mathf.Abs(faceNormal.z) * 0.42f);
                AddBoxAO(acPos, acSize, acCol, isSteampunk ? MatCopperBrass : MatLouver, EmOff, isSteampunk ? 0.75f : 0.45f, 0.88f, 0.42f, scorch, styleFlag, baseFloorY);
            }
        }

        public void AddExteriorLadder(Vector3 wallPos, Vector3 faceNormal, float height, Color steelCol, float scorch, float styleFlag, float baseFloorY = 0f)
        {
            Vector3 n = faceNormal.normalized;
            Vector3 r = Vector3.Cross(n, Vector3.up).normalized;
            Vector3 cL = wallPos + n * 0.24f - r * 0.24f;
            Vector3 cR = wallPos + n * 0.24f + r * 0.24f;
            AddStrut(cL, cL + Vector3.up * height, 0.036f, steelCol, 0.75f, 0.70f, scorch, styleFlag, MatSteel, baseFloorY);
            AddStrut(cR, cR + Vector3.up * height, 0.036f, steelCol, 0.75f, 0.70f, scorch, styleFlag, MatSteel, baseFloorY);
            for (float y = 0.45f; y < height - 0.15f; y += 0.55f)
                AddStrut(cL + Vector3.up * y, cR + Vector3.up * y, 0.025f, steelCol, 0.75f, 0.70f, scorch, styleFlag, MatSteel, baseFloorY);
        }

        /// <summary>
        /// Steampunk 3D toothed brass/bronze cogwheel with inner rim, 6 spokes & central cast-iron hub.
        /// </summary>
        public void AddGearWheel(Vector3 center, Vector3 faceNormal, float outerR, float thickness, int teeth, Color brassCol, Color hubIronCol, float scorch, float baseFloorY = 0f, float rotOffsetRad = 0f)
        {
            Vector3 n = faceNormal.normalized;
            Vector3 u = Vector3.Cross(n, Mathf.Abs(n.y) > 0.9f ? Vector3.right : Vector3.up).normalized;
            Vector3 v = Vector3.Cross(n, u).normalized;
            float rimR = outerR * 0.82f;
            float innerR = outerR * 0.62f;
            float halfT = thickness * 0.5f;

            // Outer toothed wheel disc ring segments (2*teeth angular steps)
            int steps = teeth * 2;
            for (int i = 0; i < steps; i++)
            {
                float a0 = rotOffsetRad + (i / (float)steps) * Mathf.PI * 2f;
                float a1 = rotOffsetRad + ((i + 1) / (float)steps) * Mathf.PI * 2f;
                bool isTooth = (i % 2) == 0;
                float r0 = isTooth ? outerR : rimR;

                Vector3 d0 = u * Mathf.Cos(a0) + v * Mathf.Sin(a0);
                Vector3 d1 = u * Mathf.Cos(a1) + v * Mathf.Sin(a1);

                Vector3 fOut0 = center + n * halfT + d0 * r0;
                Vector3 fOut1 = center + n * halfT + d1 * r0;
                Vector3 fIn0  = center + n * halfT + d0 * innerR;
                Vector3 fIn1  = center + n * halfT + d1 * innerR;

                Vector3 bOut0 = center - n * halfT + d0 * r0;
                Vector3 bOut1 = center - n * halfT + d1 * r0;
                Vector3 bIn0  = center - n * halfT + d0 * innerR;
                Vector3 bIn1  = center - n * halfT + d1 * innerR;

                AddQuadChecked(fIn0, fOut0, fOut1, fIn1, n, brassCol, 0.90f, 0.96f, 0.96f, 0.90f, MatCopperBrass, EmOff, 0.82f, scorch, 1f, baseFloorY);
                AddQuadChecked(bOut0, bIn0, bIn1, bOut1, -n, brassCol, 0.72f, 0.72f, 0.72f, 0.72f, MatCopperBrass, EmOff, 0.82f, scorch, 1f, baseFloorY);
                AddQuadChecked(bOut0, fOut0, fOut1, bOut1, d0 + d1, brassCol, 0.62f, 0.86f, 0.86f, 0.62f, MatCopperBrass, EmOff, 0.82f, scorch, 1f, baseFloorY);
            }

            // 6 spokes + raised central cast-iron axle hub
            for (int sp = 0; sp < 6; sp++)
            {
                float sa = rotOffsetRad + (sp / 6f) * Mathf.PI * 2f;
                Vector3 sd = u * Mathf.Cos(sa) + v * Mathf.Sin(sa);
                AddStrut(center, center + sd * (innerR + 0.06f), thickness * 0.36f, brassCol, 0.78f, 0.75f, scorch, 1f, MatCopperBrass, baseFloorY);
            }
            // Hub protruding out
            Quaternion qHub = Quaternion.LookRotation(u, n);
            AddBoxOriented(center + n * (halfT * 0.45f), new Vector3(outerR * 0.42f, thickness * 1.45f, outerR * 0.42f), qHub, hubIronCol, MatSteel, EmOff, 0.78f, 0.90f, 0.55f, scorch, 1f, baseFloorY);
        }

        public void AddPitchedMansardRoof(
            Vector3 baseCenter, float w, float d, float h,
            Color slateCol, Color ironCol, Color brickCol, Color glassCol,
            bool addDormers, float scorch, float baseFloorY = 0f)
        {
            float topW = w * 0.62f;
            float topD = d * 0.62f;
            AddFrustum(baseCenter, w, d, topW, topD, h, slateCol, MatSlateRoof, 0.25f, 0.94f, 0.64f, scorch, 1f, baseFloorY, capTop: true);
            // Dark iron cornice trim at mansard base & upper crest parapet
            AddBoxAO(baseCenter + Vector3.up * 0.14f, new Vector3(w + 0.35f, 0.28f, d + 0.35f), ironCol, MatSteel, EmOff, 0.72f, 0.88f, 0.45f, scorch, 1f, baseFloorY);
            AddBoxAO(baseCenter + Vector3.up * (h + 0.14f), new Vector3(topW + 0.28f, 0.26f, topD + 0.28f), ironCol, MatSteel, EmOff, 0.72f, 0.96f, 0.58f, scorch, 1f, baseFloorY);

            // Corner iron hip ribs along the 4 sloped corners
            for (int sx = -1; sx <= 1; sx += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 p0 = baseCenter + new Vector3(sx * w * 0.5f, 0.1f, sz * d * 0.5f);
                    Vector3 p1 = baseCenter + new Vector3(sx * topW * 0.5f, h, sz * topD * 0.5f);
                    AddStrut(p0, p1, 0.08f, ironCol, 0.78f, 0.68f, scorch, 1f, MatSteel, baseFloorY);
                }

            if (addDormers && w >= 6.0f)
            {
                // Projecting dormer gables on front (-Z) & left (-X) faces with warm glowing attic windows
                float dW = 1.45f, dH = Mathf.Min(1.55f, h * 0.65f), dD = 1.35f;
                Vector3 dfPos = baseCenter + new Vector3(0f, h * 0.42f, -d * 0.42f);
                AddBoxAO(dfPos, new Vector3(dW, dH, dD), brickCol, MatBrick, EmOff, 0.1f, 0.90f, 0.55f, scorch, 1f, baseFloorY);
                AddFrustum(dfPos + Vector3.up * (dH * 0.5f), dW + 0.24f, dD + 0.24f, 0.2f, dD + 0.12f, 0.55f, slateCol, MatSlateRoof, 0.25f, 0.95f, 0.65f, scorch, 1f, baseFloorY);
                AddRecessedWindow(dfPos - Vector3.forward * (dD * 0.5f), Vector3.back, Vector3.right, dW * 0.58f, dH * 0.52f, ironCol, glassCol, 0.42f, false, false, ironCol, true, scorch, baseFloorY);

                Vector3 dlPos = baseCenter + new Vector3(-w * 0.42f, h * 0.42f, 0f);
                AddBoxAO(dlPos, new Vector3(dD, dH, dW), brickCol, MatBrick, EmOff, 0.1f, 0.90f, 0.55f, scorch, 1f, baseFloorY);
                AddFrustum(dlPos + Vector3.up * (dH * 0.5f), dD + 0.24f, dW + 0.24f, dD + 0.12f, 0.2f, 0.55f, slateCol, MatSlateRoof, 0.25f, 0.95f, 0.65f, scorch, 1f, baseFloorY);
                AddRecessedWindow(dlPos + Vector3.left * (dD * 0.5f), Vector3.left, Vector3.back, dW * 0.58f, dH * 0.52f, ironCol, glassCol, 0.38f, false, false, ironCol, true, scorch, baseFloorY);
            }
        }

        public void AddChimneyStack(
            Vector3 basePos, float radius, float height,
            Color brickCol, Color ironCol, float scorch,
            List<SmokeEmitterPoint> outSmoke, float baseFloorY = 0f)
        {
            // Brick/iron tapered shaft + riveted collar rings + flared iron chimney cap
            AddCylinder(basePos, radius, radius * 0.78f, height, 8, brickCol, MatBrick, 0.12f, EmOff, false, 0.92f, 0.54f, scorch, 1f, baseFloorY);
            AddCylinder(basePos + Vector3.up * (height * 0.55f), radius * 0.94f, radius * 0.94f, 0.22f, 8, ironCol, MatSteel, 0.78f, EmOff, false, 0.85f, 0.55f, scorch, 1f, baseFloorY);
            AddCylinder(basePos + Vector3.up * (height - 0.15f), radius * 0.82f, radius * 1.05f, 0.36f, 8, ironCol, MatSteel, 0.78f, EmOff, true, 0.94f, 0.52f, scorch, 1f, baseFloorY);
            outSmoke?.Add(new SmokeEmitterPoint
            {
                LocalPos = basePos + Vector3.up * (height + 0.35f),
                IsSteamLeak = false,
                Scale = Mathf.Clamp(radius * 3.1f, 0.9f, 1.9f)
            });
        }

        public Vector3 AddLatticeTower(
            Vector3 basePos, float baseSpan, float topSpan, float height,
            Color steelCol, Color accentCol, bool isSteampunk,
            float scorch, float baseFloorY = 0f)
        {
            float styleF = isSteampunk ? 1f : 0f;
            float strutMat = isSteampunk ? MatSteel : MatSteel;
            Color legCol = isSteampunk ? new Color(0.14f, 0.11f, 0.10f) : steelCol;

            for (int sxL = -1; sxL <= 1; sxL += 2)
                for (int szL = -1; szL <= 1; szL += 2)
                {
                    Vector3 p0 = basePos + new Vector3(sxL * baseSpan * 0.5f, 0f, szL * baseSpan * 0.5f);
                    Vector3 p1 = basePos + new Vector3(sxL * topSpan * 0.5f, height, szL * topSpan * 0.5f);
                    AddStrut(p0, p1, 0.095f, legCol, 0.78f, 0.65f, scorch, styleF, strutMat, baseFloorY);
                }

            int tiers = 3;
            for (int tier = 0; tier < tiers; tier++)
            {
                float yA = (tier / (float)tiers) * height;
                float yB = ((tier + 1) / (float)tiers) * height;
                float rA = Mathf.Lerp(baseSpan, topSpan, tier / (float)tiers) * 0.5f;
                float rB = Mathf.Lerp(baseSpan, topSpan, (tier + 1) / (float)tiers) * 0.5f;

                AddStrut(basePos + new Vector3(-rA, yA, rA), basePos + new Vector3(rB, yB, rB), 0.055f, accentCol, 0.7f, 0.65f, scorch, styleF, strutMat, baseFloorY);
                AddStrut(basePos + new Vector3(rA, yA, rA), basePos + new Vector3(-rB, yB, rB), 0.055f, accentCol, 0.7f, 0.65f, scorch, styleF, strutMat, baseFloorY);
                AddStrut(basePos + new Vector3(-rA, yA, -rA), basePos + new Vector3(rB, yB, -rB), 0.055f, accentCol, 0.7f, 0.65f, scorch, styleF, strutMat, baseFloorY);
                AddStrut(basePos + new Vector3(rA, yA, -rA), basePos + new Vector3(rB, yB, rB), 0.055f, accentCol, 0.7f, 0.65f, scorch, styleF, strutMat, baseFloorY);
                AddStrut(basePos + new Vector3(-rA, yA, -rA), basePos + new Vector3(-rB, yB, rB), 0.055f, accentCol, 0.7f, 0.65f, scorch, styleF, strutMat, baseFloorY);
            }

            Vector3 topCenter = basePos + Vector3.up * height;
            if (!isSteampunk)
            {
                AddBoxAO(topCenter + Vector3.up * 0.20f, new Vector3(0.36f, 0.36f, 0.36f), new Color(1f, 0.14f, 0.10f), MatSteel, EmBeacon, 0f, 1f, 1f, scorch, 0f, baseFloorY);
                AddCylinder(topCenter + new Vector3(0.55f, -height * 0.32f, 0.45f), 0.14f, 0.88f, 0.48f, 8, steelCol, MatSteel, 0.6f, EmOff, true, 0.9f, 0.55f, scorch, 0f, baseFloorY);
            }
            else
            {
                // Brass turbine nacelle housing at lattice mast top
                AddBoxAO(topCenter + Vector3.up * 0.18f, new Vector3(0.65f, 0.55f, 0.85f), accentCol, MatCopperBrass, EmOff, 0.82f, 0.95f, 0.62f, scorch, 1f, baseFloorY);
            }
            return topCenter;
        }

        public Mesh Bake(string name)
        {
            var m = new Mesh { name = name };
            if (verts.Count > 65000) m.indexFormat = IndexFormat.UInt32;
            m.SetVertices(verts);
            m.SetNormals(norms);
            m.SetColors(cols);
            m.SetUVs(0, uv0);
            m.SetUVs(1, uv1);
            m.SetUVs(2, uv2);
            m.SetTriangles(tris, 0, true);
            m.RecalculateBounds();
            return m;
        }
    }

    readonly MeshData meshData = new MeshData();

    // Calibrated linear PBR palettes matching Stage 9F Cyber + Reference Image Steampunk
    static readonly Color CyberConcrete     = new Color(0.11f, 0.13f, 0.16f);
    static readonly Color CyberConcreteAlt  = new Color(0.14f, 0.15f, 0.18f);
    static readonly Color CyberDarkSteel    = new Color(0.065f, 0.072f, 0.085f);
    static readonly Color CyberSteel        = new Color(0.18f, 0.20f, 0.24f);
    static readonly Color CyberCorrugated   = new Color(0.16f, 0.13f, 0.12f);
    static readonly Color CyberGlass        = new Color(0.03f, 0.06f, 0.10f);
    static readonly Color CyberAccentRust   = new Color(0.36f, 0.17f, 0.08f);
    static readonly Color NeonCyan          = new Color(0.08f, 0.88f, 1.00f);
    static readonly Color NeonMagenta       = new Color(1.00f, 0.14f, 0.62f);
    static readonly Color NeonAmber         = new Color(1.00f, 0.55f, 0.08f);

    static readonly Color SteamBrick        = new Color(0.38f, 0.15f, 0.10f);
    static readonly Color SteamBrickDark    = new Color(0.28f, 0.12f, 0.08f);
    static readonly Color SteamStone        = new Color(0.28f, 0.23f, 0.19f);
    static readonly Color SteamIron         = new Color(0.09f, 0.09f, 0.10f);
    static readonly Color SteamCopper       = new Color(0.56f, 0.29f, 0.14f);
    static readonly Color SteamBrass        = new Color(0.68f, 0.45f, 0.17f);
    static readonly Color SteamSlate        = new Color(0.10f, 0.11f, 0.14f);
    static readonly Color SteamGlass        = new Color(0.08f, 0.05f, 0.03f);
    static readonly Color CableDark         = new Color(0.04f, 0.042f, 0.05f);

    static readonly int[] VertCyberSigns    = { 0, 1, 2, 5, 6, 7, 10, 15 };
    static readonly int[] HorizCyberSigns   = { 0, 2, 4, 5, 7, 8, 9, 11, 14 };
    static readonly int[] HorizSteamSigns   = { 8, 11, 1, 10, 12, 13 }; // NIGHT BAR, HOTEL 2077, Noodle Bar, etc.
    static readonly int[] VertSteamSigns    = { 5, 13, 15, 3, 6 };

    public Mesh BuildStructureMesh(
        DestructibleStructure st,
        List<SmokeEmitterPoint> outSmokePoints,
        List<WindmillAnchor> outWindmills)
    {
        meshData.Clear();
        outSmokePoints?.Clear();
        outWindmills?.Clear();
        if (st == null || st.Bays == null || st.Bays.Length == 0)
            return meshData.Bake($"EmptyStruct_{st?.Id ?? 0}");

        if (st.Archetype == StructureArchetype.Bridge)
            BuildBridgeMesh(st, outSmokePoints, outWindmills);
        else
            BuildSkyscraperMesh(st, outSmokePoints, outWindmills);

        return meshData.Bake($"Stage14Struct_{st.Id}_{st.Archetype}");
    }

    public Mesh BuildFallingChunkMesh(FallingChunkState ch)
    {
        meshData.Clear();
        if (ch == null || ch.Bays.Count == 0)
            return meshData.Bake($"EmptyChunk_{ch?.ChunkId ?? 0}");

        for (int i = 0; i < ch.Bays.Count; i++)
        {
            var b = ch.Bays[i];
            Vector3 c = new Vector3(b.RelXMm / 1000f, b.RelYMm / 1000f, b.RelZMm / 1000f);
            float sx = b.HalfXMm / 500f;
            float sy = b.HalfYMm / 500f;
            float sz = b.HalfZMm / 500f;
            float scorch = Mathf.Clamp01(b.ScorchPermille / 255f + 0.15f);
            bool isCyber = b.PrimaryStyle == StructureStyle.Cyberpunk;
            float styleF = isCyber ? 0f : 1f;

            Color bodyCol = isCyber
                ? (b.Role == BayRole.Pylon ? CyberSteel : CyberConcrete)
                : (b.Role == BayRole.Roof ? SteamSlate : SteamBrick);
            float bodyMat = isCyber ? MatConcrete : (b.Role == BayRole.Roof ? MatSlateRoof : MatBrick);

            meshData.AddBoxAO(c, new Vector3(sx * 0.98f, sy * 0.96f, sz * 0.98f), bodyCol, bodyMat, EmOff, isCyber ? 0.25f : 0.10f, 0.92f, 0.45f, scorch, styleF, -10f);

            // Signature exterior trim on chunk faces so falling section is unmistakably recognizable architecture
            Color frameCol = isCyber ? CyberDarkSteel : SteamIron;
            if (b.Role == BayRole.Roof && !isCyber)
            {
                meshData.AddFrustum(c + Vector3.up * (sy * 0.2f), sx, sz, sx * 0.62f, sz * 0.62f, sy * 0.72f, SteamSlate, MatSlateRoof, 0.25f, 0.94f, 0.62f, scorch, 1f, -10f);
            }
            else if (b.Role == BayRole.Roof && isCyber)
            {
                meshData.AddBoxAO(c + Vector3.up * (sy * 0.35f), new Vector3(sx * 0.65f, sy * 0.65f, sz * 0.65f), CyberCorrugated, MatCorrugated, EmOff, 0.45f, 0.90f, 0.50f, scorch, 0f, -10f);
                meshData.AddStrut(c + Vector3.up * (sy * 0.5f), c + Vector3.up * (sy * 1.9f), 0.10f, CyberDarkSteel, 0.75f, 0.65f, scorch, 0f, MatSteel, -10f);
            }
            else
            {
                // Window accent & floor cornice
                meshData.AddBoxAO(c - Vector3.up * (sy * 0.44f), new Vector3(sx * 1.03f, 0.20f, sz * 1.03f), frameCol, MatSteel, EmOff, 0.65f, 0.85f, 0.42f, scorch, styleF, -10f);
                meshData.AddRecessedWindow(c - Vector3.forward * (sz * 0.49f), Vector3.back, Vector3.right, sx * 0.40f, sy * 0.38f, frameCol, isCyber ? CyberGlass : SteamGlass, 0.45f, !isCyber ? false : true, false, frameCol, !isCyber, scorch, -10f);
            }

            if (b.Prop == BayPropKind.GearCluster)
                meshData.AddGearWheel(c - Vector3.forward * (sz * 0.52f), Vector3.back, 1.05f, 0.22f, 10, SteamBrass, SteamIron, scorch, -10f);
            else if (b.Prop == BayPropKind.NeonBillboard)
                meshData.AddSignPanel(c - Vector3.forward * (sz * 0.54f), Vector3.back, sx * 0.82f, sy * 0.48f, false, (i + ch.ChunkId) % 16, CyberDarkSteel, false, false, Vector3.zero, b.PropStyle == StructureStyle.Steampunk, scorch, -10f, -8f);
        }

        return meshData.Bake($"FallingChunk_{ch.ChunkId}");
    }

    public Mesh BuildRubbleMesh(List<RubbleMound> mounds)
    {
        meshData.Clear();
        if (mounds == null || mounds.Count == 0)
            return meshData.Bake("EmptyRubble");

        for (int i = 0; i < mounds.Count; i++)
        {
            var rb = mounds[i];
            var rng = new DetRng(rb.Seed ^ 0xA511E9u);
            bool isCyber = rb.DominantStyle == StructureStyle.Cyberpunk;
            float styleF = isCyber ? 0f : 1f;

            Vector3 baseP = new Vector3(rb.PosXMm / 1000f, rb.PosYMm / 1000f, rb.PosZMm / 1000f);
            float rad = rb.RadiusMm / 1000f;
            float h = rb.HeightMm / 1000f;

            Color mainCol = isCyber ? CyberConcrete : SteamBrick;
            Color subCol  = isCyber ? CyberSteel : SteamStone;
            float mainMat = isCyber ? MatConcrete : MatBrick;

            // Core blasted masonry heap + 4 angled fractured wall slabs
            meshData.AddFrustum(baseP, rad * 1.45f, rad * 1.35f, rad * 0.65f, rad * 0.60f, h * 0.62f, mainCol, mainMat, 0.12f, 0.80f, 0.34f, 0.52f, styleF, baseP.y);
            for (int k = 0; k < 4; k++)
            {
                float ang = (k / 4f) * Mathf.PI * 2f + rng.Range(-0.4f, 0.4f);
                Vector3 off = new Vector3(Mathf.Cos(ang) * rad * 0.36f, h * rng.Range(0.28f, 0.62f), Mathf.Sin(ang) * rad * 0.36f);
                Vector3 slabSz = new Vector3(rng.Range(0.9f, rad * 0.85f), rng.Range(0.32f, 0.58f), rng.Range(0.8f, rad * 0.72f));
                Quaternion q = Quaternion.Euler(rng.Range(-32f, 32f), rng.Range(0f, 360f), rng.Range(-28f, 28f));
                meshData.AddBoxOriented(baseP + off, slabSz, q, (k % 2 == 0) ? mainCol : subCol, (k % 2 == 0) ? mainMat : MatStone, EmOff, 0.18f, 0.82f, 0.35f, rng.Range(0.35f, 0.78f), styleF, baseP.y);
            }

            // Twisted structural rebar / iron I-beams jutting out of rubble
            for (int b = 0; b < 2; b++)
            {
                Vector3 p0 = baseP + new Vector3(rng.Range(-0.5f, 0.5f), 0.15f, rng.Range(-0.5f, 0.5f));
                Vector3 p1 = p0 + new Vector3(rng.Range(-1.4f, 1.4f), h * rng.Range(0.95f, 1.55f), rng.Range(-1.4f, 1.4f));
                meshData.AddStrut(p0, p1, 0.085f, isCyber ? CyberSteel : SteamIron, 0.76f, 0.62f, 0.45f, styleF, MatSteel, baseP.y);
            }

            // Style scrap highlight: sheared half-buried brass gear or cracked neon casing
            if (!isCyber)
            {
                Vector3 gPos = baseP + new Vector3(rng.Range(-0.35f, 0.35f), h * 0.58f, -rad * 0.28f);
                Vector3 gNorm = (Vector3.back + Vector3.up * 0.6f).normalized;
                meshData.AddGearWheel(gPos, gNorm, 0.68f, 0.18f, 10, SteamBrass, SteamIron, 0.48f, baseP.y);
            }
            else
            {
                Quaternion sq = Quaternion.Euler(26f, rng.Range(-30f, 30f), -18f);
                meshData.AddBoxOriented(baseP + new Vector3(0.2f, h * 0.65f, -0.25f), new Vector3(1.1f, 0.48f, 0.16f), sq, NeonCyan, MatSteel, EmDirectNeon, 0.2f, 0.9f, 0.5f, 0.42f, 0f, baseP.y);
            }
        }

        return meshData.Bake("Stage14_RubbleMounds");
    }

    // -------------------------------------------------------------------------
    // Helpers for Neighbor-Aware Skyscraper Cohesive Geometry
    // -------------------------------------------------------------------------
    static bool IsSolidBay(DestructibleStructure st, int gx, int gy, int gz)
    {
        int idx = st.GetBayIndex(gx, gy, gz);
        if (idx < 0) return false;
        var d = st.Bays[idx].Damage;
        return d == BayDamageState.Intact || d == BayDamageState.Damaged;
    }

    static bool IsAnyExistingBay(DestructibleStructure st, int gx, int gy, int gz)
    {
        int idx = st.GetBayIndex(gx, gy, gz);
        return idx >= 0 && st.Bays[idx].Damage != BayDamageState.Collapsed;
    }

    static float FloorTierScale(int gy, int maxGy)
    {
        // Architectural stepped setbacks matching Stage 9F / J's silhouette reference
        if (gy <= 1) return 1.02f;
        if (gy <= 4) return 0.95f;
        if (gy <= 6) return 0.87f;
        return 0.78f;
    }

    void BuildSkyscraperMesh(
        DestructibleStructure st,
        List<SmokeEmitterPoint> outSmokePoints,
        List<WindmillAnchor> outWindmills)
    {
        float originX = st.OriginXMm / 1000f;
        float originZ = st.OriginZMm / 1000f;
        float floorBaseY = st.BaseYMm / 1000f;
        float cellXZ = st.CellSizeMm / 1000f;
        float cellY = 3.4f;
        int gw = st.GridW, gh = st.GridH, gd = st.GridD;
        float totalSpanXZ = gw * cellXZ;
        bool isSteamDominant = st.MacroSilhouetteStyle == StructureStyle.Steampunk;
        bool mirrorFlankToPlusX = st.Id == 1 && st.OriginXMm > 0; // Keep central alley clear in Scenario 3

        // 0. Stepped Foundation Stone/Concrete Skirt under surviving gy==0 perimeter
        bool anyGround = false;
        float minGx = 99f, maxGx = -99f, minGz = 99f, maxGz = -99f;
        for (int bi = 0; bi < st.Bays.Length; bi++)
        {
            ref readonly var b = ref st.Bays[bi];
            if (b.Gy == 0 && b.Damage != BayDamageState.Collapsed)
            {
                anyGround = true;
                minGx = Mathf.Min(minGx, b.CenterXMm / 1000f - b.HalfXMm / 1000f);
                maxGx = Mathf.Max(maxGx, b.CenterXMm / 1000f + b.HalfXMm / 1000f);
                minGz = Mathf.Min(minGz, b.CenterZMm / 1000f - b.HalfZMm / 1000f);
                maxGz = Mathf.Max(maxGz, b.CenterZMm / 1000f + b.HalfZMm / 1000f);
            }
        }
        if (anyGround)
        {
            Vector3 plinthC = new Vector3((minGx + maxGx) * 0.5f, floorBaseY - 0.15f, (minGz + maxGz) * 0.5f);
            Vector3 plinthSz = new Vector3((maxGx - minGx) + 1.0f, 0.65f, (maxGz - minGz) + 1.0f);
            meshData.AddBoxAO(plinthC, plinthSz, isSteamDominant ? SteamStone : CyberDarkSteel, isSteamDominant ? MatStone : MatConcrete, EmOff, 0.15f, 0.85f, 0.42f, 0f, isSteamDominant ? 1f : 0f, floorBaseY, skipBottom: true);
        }

        // Track highest surviving bay per (gx, gz) column so roofs/chimneys/slum-crowns sit naturally on top
        int[] topSurvivingGy = new int[gw * gd];
        for (int i = 0; i < topSurvivingGy.Length; i++) topSurvivingGy[i] = -1;
        for (int bi = 0; bi < st.Bays.Length; bi++)
        {
            ref readonly var b = ref st.Bays[bi];
            if (b.Damage == BayDamageState.Collapsed || b.Damage == BayDamageState.Breached) continue;
            int colIdx = b.Gz * gw + b.Gx;
            if (b.Gy > topSurvivingGy[colIdx]) topSurvivingGy[colIdx] = b.Gy;
        }

        // 1. Per-bay exterior coherent wall/window/pillar skin + interior cutaway walls around craters
        for (int bi = 0; bi < st.Bays.Length; bi++)
        {
            ref readonly var b = ref st.Bays[bi];
            if (b.Damage == BayDamageState.Collapsed) continue;

            var rng = new DetRng(b.VariantSeed);
            bool isCyber = b.PrimaryStyle == StructureStyle.Cyberpunk;
            bool propCyber = b.PropStyle == StructureStyle.Cyberpunk;
            float styleF = isCyber ? 0f : 1f;
            float scorch = b.ScorchPermille / 255f;

            float scale = FloorTierScale(b.Gy, gh - 1);
            // Pull bay centers smoothly inward toward building spine on upper tiers so tiered facades align seamlessly!
            float rawCx = b.CenterXMm / 1000f;
            float rawCy = b.CenterYMm / 1000f;
            float rawCz = b.CenterZMm / 1000f;
            float cx = originX + (rawCx - originX) * scale;
            float cy = rawCy;
            float cz = originZ + (rawCz - originZ) * scale;
            float sx = (b.HalfXMm / 500f) * scale;
            float sy = b.HalfYMm / 500f;
            float sz = (b.HalfZMm / 500f) * scale;
            Vector3 c = new Vector3(cx, cy, cz);

            if (b.Damage == BayDamageState.Breached)
            {
                AppendBreachedBayCutaway(in b, c, sx, sy, sz, scorch, isCyber, propCyber, ref rng, outSmokePoints, floorBaseY);
                continue;
            }

            // Slightly damaged bays get subtle fractured surface displacement + charred ring + blown windows
            bool isDamaged = b.Damage == BayDamageState.Damaged;
            Color wallCol = isCyber
                ? (b.Gy <= 1 ? CyberDarkSteel : (b.Gy >= gh - 2 ? CyberConcreteAlt : CyberConcrete))
                : (b.Gy == 0 ? SteamStone : ((b.Gy % 2 == 0) ? SteamBrick : SteamBrickDark));
            float wallMat = isCyber
                ? (b.Role == BayRole.Column ? MatSteel : MatConcrete)
                : (b.Gy == 0 ? MatStone : MatBrick);
            Color trimCol = isCyber ? CyberDarkSteel : SteamIron;

            float hx = sx * 0.5f, hy = sy * 0.5f, hz = sz * 0.5f;
            float x0 = cx - hx, x1 = cx + hx;
            float y0 = cy - hy, y1 = cy + hy;
            float z0 = cz - hz, z1 = cz + hz;

            bool solidNegZ = IsSolidBay(st, b.Gx, b.Gy, b.Gz - 1);
            bool solidPosZ = IsSolidBay(st, b.Gx, b.Gy, b.Gz + 1);
            bool solidNegX = IsSolidBay(st, b.Gx - 1, b.Gy, b.Gz);
            bool solidPosX = IsSolidBay(st, b.Gx + 1, b.Gy, b.Gz);
            bool solidPosY = IsSolidBay(st, b.Gx, b.Gy + 1, b.Gz);
            bool solidNegY = IsSolidBay(st, b.Gx, b.Gy - 1, b.Gz);

            // Emit exterior wall skins ONLY on faces not abutting an intact/damaged neighbor!
            float aoTop = 0.96f;
            float aoBot = b.Gy == 0 ? 0.54f : 0.78f;

            // -Z Face (South, camera-facing!)
            if (!solidNegZ)
            {
                bool cutHole = IsAnyExistingBay(st, b.Gx, b.Gy, b.Gz - 1) || (b.Gz > 0 && st.GetBayIndex(b.Gx, b.Gy, b.Gz - 1) >= 0);
                Color fCol = cutHole ? wallCol * 0.52f : wallCol;
                float fMat = cutHole ? MatConcrete : wallMat;
                meshData.AddQuadChecked(new Vector3(x0, y0, z0), new Vector3(x0, y1, z0), new Vector3(x1, y1, z0), new Vector3(x1, y0, z0),
                    Vector3.back, fCol, aoBot, aoTop, aoTop, aoBot, fMat, EmOff, isCyber ? 0.20f : 0.08f, cutHole ? Mathf.Max(scorch, 0.55f) : scorch, styleF, floorBaseY);
                if (!cutHole && b.Gy >= 1 && b.Role != BayRole.Roof)
                    AppendFacadeBayDetail(in b, c - Vector3.forward * hz, Vector3.back, Vector3.right, sx, sy, wallCol, trimCol, isCyber, isDamaged, scorch, floorBaseY, ref rng);
            }
            // +Z Face (North)
            if (!solidPosZ)
            {
                bool cutHole = st.GetBayIndex(b.Gx, b.Gy, b.Gz + 1) >= 0;
                Color fCol = cutHole ? wallCol * 0.52f : wallCol;
                meshData.AddQuadChecked(new Vector3(x1, y0, z1), new Vector3(x1, y1, z1), new Vector3(x0, y1, z1), new Vector3(x0, y0, z1),
                    Vector3.forward, fCol, aoBot, aoTop, aoTop, aoBot, cutHole ? MatConcrete : wallMat, EmOff, isCyber ? 0.20f : 0.08f, cutHole ? Mathf.Max(scorch, 0.55f) : scorch, styleF, floorBaseY);
                if (!cutHole && b.Gy >= 1 && b.Role != BayRole.Roof)
                    AppendFacadeBayDetail(in b, c + Vector3.forward * hz, Vector3.forward, Vector3.left, sx, sy, wallCol, trimCol, isCyber, isDamaged, scorch, floorBaseY, ref rng);
            }
            // -X Face (West)
            if (!solidNegX)
            {
                bool cutHole = st.GetBayIndex(b.Gx - 1, b.Gy, b.Gz) >= 0;
                Color fCol = cutHole ? wallCol * 0.52f : wallCol;
                meshData.AddQuadChecked(new Vector3(x0, y0, z1), new Vector3(x0, y1, z1), new Vector3(x0, y1, z0), new Vector3(x0, y0, z0),
                    Vector3.left, fCol, aoBot, aoTop, aoTop, aoBot, cutHole ? MatConcrete : wallMat, EmOff, isCyber ? 0.20f : 0.08f, cutHole ? Mathf.Max(scorch, 0.55f) : scorch, styleF, floorBaseY);
                if (!cutHole && b.Gy >= 1 && b.Role != BayRole.Roof)
                    AppendFacadeBayDetail(in b, c + Vector3.left * hx, Vector3.left, Vector3.back, sz, sy, wallCol, trimCol, isCyber, isDamaged, scorch, floorBaseY, ref rng);
            }
            // +X Face (East)
            if (!solidPosX)
            {
                bool cutHole = st.GetBayIndex(b.Gx + 1, b.Gy, b.Gz) >= 0;
                Color fCol = cutHole ? wallCol * 0.52f : wallCol;
                meshData.AddQuadChecked(new Vector3(x1, y0, z0), new Vector3(x1, y1, z0), new Vector3(x1, y1, z1), new Vector3(x1, y0, z1),
                    Vector3.right, fCol, aoBot, aoTop, aoTop, aoBot, cutHole ? MatConcrete : wallMat, EmOff, isCyber ? 0.20f : 0.08f, cutHole ? Mathf.Max(scorch, 0.55f) : scorch, styleF, floorBaseY);
                if (!cutHole && b.Gy >= 1 && b.Role != BayRole.Roof)
                    AppendFacadeBayDetail(in b, c + Vector3.right * hx, Vector3.right, Vector3.forward, sz, sy, wallCol, trimCol, isCyber, isDamaged, scorch, floorBaseY, ref rng);
            }

            // +Y Top floor slab (when top of tower OR exposed under a breached/collapsed bay above!)
            if (!solidPosY)
            {
                bool exposedFloor = st.GetBayIndex(b.Gx, b.Gy + 1, b.Gz) >= 0;
                float slabSc = exposedFloor ? Mathf.Max(scorch, 0.50f) : scorch;
                meshData.AddQuadChecked(new Vector3(x0, y1, z0), new Vector3(x0, y1, z1), new Vector3(x1, y1, z1), new Vector3(x1, y1, z0),
                    Vector3.up, exposedFloor ? CyberDarkSteel : trimCol, 0.90f, 0.90f, 0.90f, 0.90f, MatSteel, EmOff, 0.45f, slabSc, styleF, floorBaseY);
            }

            // -Y Underside ceiling when lower bay is breached/collapsed!
            if (!solidNegY && b.Gy > 0)
            {
                meshData.AddQuadChecked(new Vector3(x0, y0, z1), new Vector3(x0, y0, z0), new Vector3(x1, y0, z0), new Vector3(x1, y0, z1),
                    Vector3.down, CyberDarkSteel, 0.35f, 0.35f, 0.35f, 0.35f, MatSteel, EmOff, 0.50f, Mathf.Max(scorch, 0.45f), styleF, floorBaseY);
            }

            // Architectural Corner Pilasters / Quoins & Floor Slab Cornices (Stage 9F tactile depth!)
            if (b.Role == BayRole.Column || (b.Role == BayRole.GroundAnchor && (b.Gx == 0 || b.Gx == gw - 1)))
            {
                float cSignX = (b.Gx <= 1) ? -1f : 1f;
                float cSignZ = (b.Gz <= 1) ? -1f : 1f;
                Vector3 cornerP = new Vector3(cx + cSignX * (hx - 0.08f), cy, cz + cSignZ * (hz - 0.08f));
                Color pilCol = isCyber ? CyberDarkSteel : (b.Gy == 0 ? SteamStone : SteamIron);
                float pilMat = isCyber ? MatSteel : (b.Gy == 0 ? MatStone : MatSteel);
                meshData.AddBoxAO(cornerP, new Vector3(0.46f, sy + 0.06f, 0.46f), pilCol, pilMat, EmOff, isCyber ? 0.65f : 0.45f, 0.92f, 0.55f, scorch, styleF, floorBaseY);
            }

            // Horizontal cornice / belt course along exposed perimeter bays
            if ((!solidNegZ || !solidPosZ || !solidNegX || !solidPosX) && b.Gy < gh - 1)
            {
                meshData.AddBoxAO(new Vector3(cx, y1 - 0.06f, cz), new Vector3(sx + 0.22f, 0.20f, sz + 0.22f),
                    isCyber ? CyberDarkSteel : SteamStone, isCyber ? MatSteel : MatStone, EmOff, isCyber ? 0.55f : 0.15f, 0.90f, 0.48f, scorch, styleF, floorBaseY);
            }

            // Street-level sloped corrugated awnings at floor 1 base (y = 3.25m, high enough to NEVER touch convoys!)
            if (b.Gy == 1 && !solidNegZ && (b.Gx == 1 || b.Gx == 2))
            {
                meshData.AddSlopedAwning(new Vector3(cx, y0 + 0.15f, z0), Vector3.back, sx * 0.96f, 1.15f, 0.42f,
                    isCyber ? CyberCorrugated : SteamIron, trimCol, scorch, styleF, floorBaseY);
            }
            if (b.Gy == 1 && !solidNegX && (b.Gz == 1 || b.Gz == 2) && !mirrorFlankToPlusX)
            {
                meshData.AddSlopedAwning(new Vector3(x0, y0 + 0.15f, cz), Vector3.left, sz * 0.94f, 1.15f, 0.42f,
                    isCyber ? CyberCorrugated : SteamIron, trimCol, scorch, styleF, floorBaseY);
            }

            // Stage 9F Catwalk Balcony at tier setback transition (gy == 4 top ledge)
            if (b.Gy == 4 && !solidNegZ && b.Gx == 1)
            {
                meshData.AddCatwalkBalcony(new Vector3(cx + sx * 0.35f, y1 - 0.1f, z0), Vector3.back, sx * 1.45f, 1.15f,
                    trimCol, isCyber ? CyberAccentRust : SteamBrass, scorch, styleF, floorBaseY);
                meshData.AddExteriorLadder(new Vector3(cx - sx * 0.25f, y0, z0), Vector3.back, sy, trimCol, scorch, styleF, floorBaseY);
            }

            // Ground floor large industrial louver grille bay
            if (b.Gy == 0 && !solidNegZ && (b.Gx == 1 || b.Gx == 2))
            {
                meshData.AddBoxAO(new Vector3(cx, cy, z0 - 0.08f), new Vector3(sx * 0.68f, sy * 0.58f, 0.20f),
                    trimCol, MatLouver, EmOff, 0.55f, 0.85f, 0.45f, scorch, styleF, floorBaseY);
            }

            // Damaged wall diagonal crack scar
            if (isDamaged && !solidNegZ)
            {
                meshData.AddBoxOriented(c - Vector3.forward * (hz + 0.04f), new Vector3(sx * 0.55f, 0.34f, 0.22f),
                    Quaternion.Euler(0f, 0f, 24f), new Color(0.03f, 0.03f, 0.03f), MatConcrete, EmOff, 0f, 0.4f, 0.4f, 1f, styleF, floorBaseY);
            }

            // L3 Add-on Props: drives dramatic 10% Cyber + 90% Steampunk retrofits AND 0% / 50% / 90% / 100% distinction!
            AppendSkyscraperLayer3Prop(in b, st, c, sx, sy, sz, scorch, mirrorFlankToPlusX, ref rng, outSmokePoints, floorBaseY);
        }

        // 2. Rooftop Silhouettes (Mansard pitched roofs + chimneys + wind turbines OR Cyber rooftop shacks + HVAC + neon billboards!)
        AppendSkyscraperCrownSilhouettes(st, originX, originZ, cellXZ, cellY, floorBaseY, topSurvivingGy, outSmokePoints, outWindmills);

        // 3. Compound Architectural Attachments (Twin Boilers/Silos + Lattice Windmill/Beacon Tower + Side Offset Annex + Roof Cables)
        AppendSkyscraperCompoundFlanks(st, originX, originZ, cellXZ, cellY, floorBaseY, mirrorFlankToPlusX, outSmokePoints, outWindmills);
    }

    void AppendFacadeBayDetail(
        in StructureBay b, Vector3 faceCenter, Vector3 faceN, Vector3 rightDir,
        float faceW, float bayH, Color wallCol, Color trimCol,
        bool isCyber, bool isDamaged, float scorch, float floorBaseY, ref DetRng rng)
    {
        // Two recessed architectural windows per bay width so facades look crisp and scaled like Stage 9F!
        float winW = Mathf.Clamp(faceW * 0.28f, 0.72f, 1.05f);
        float winH = Mathf.Clamp(bayH * 0.36f, 0.85f, 1.18f);
        float spread = faceW * 0.24f;
        for (int wi = -1; wi <= 1; wi += 2)
        {
            float lit = isDamaged ? 0f : (rng.Chance(isCyber ? 0.58f : 0.68f) ? rng.Range(0.20f, 0.96f) : 0f);
            bool addAC = !isDamaged && wi == 1 && rng.Chance(0.28f);
            meshData.AddRecessedWindow(
                faceCenter + rightDir * (wi * spread) + Vector3.up * 0.14f,
                faceN, rightDir, winW, winH, trimCol,
                isCyber ? CyberGlass : SteamGlass, lit,
                addRainHood: isCyber, addACOrVentBelow: addAC,
                acCol: isCyber ? CyberSteel : SteamCopper,
                isSteampunk: !isCyber, scorch: scorch, baseFloorY: floorBaseY);
        }
    }

    void AppendSkyscraperLayer3Prop(
        in StructureBay b, DestructibleStructure st, Vector3 c, float sx, float sy, float sz,
        float scorch, bool mirrorFlankToPlusX, ref DetRng rng, List<SmokeEmitterPoint> outSmokePoints, float floorBaseY)
    {
        if (b.Prop == BayPropKind.None || b.Role == BayRole.Roof || b.Role == BayRole.Core) return;
        bool isCyberWall = b.PrimaryStyle == StructureStyle.Cyberpunk;
        bool propCyber = b.PropStyle == StructureStyle.Cyberpunk;

        // Determine outward facade direction facing camera / street
        Vector3 faceN;
        Vector3 wallAnchor;
        float span;
        if (b.Gz == 0 && !IsSolidBay(st, b.Gx, b.Gy, b.Gz - 1))
        {
            faceN = Vector3.back;
            wallAnchor = c - Vector3.forward * (sz * 0.5f);
            span = sx;
        }
        else if (b.Gx == 0 && !IsSolidBay(st, b.Gx - 1, b.Gy, b.Gz))
        {
            faceN = Vector3.left;
            wallAnchor = c + Vector3.left * (sx * 0.5f);
            span = sz;
        }
        else if (b.Gx == st.GridW - 1 && !IsSolidBay(st, b.Gx + 1, b.Gy, b.Gz))
        {
            faceN = Vector3.right;
            wallAnchor = c + Vector3.right * (sx * 0.5f);
            span = sz;
        }
        else
        {
            return;
        }

        // Prevent ground-level obstruction near Convoy 0 on -Z at y < 2.8m
        if (faceN == Vector3.back && b.Gy == 0) return;

        float stylePropF = propCyber ? 0f : 1f;
        switch (b.Prop)
        {
            case BayPropKind.NeonBillboard:
            {
                bool vert = (b.Gx == 0 || b.Gx == st.GridW - 1) && (b.Gy % 2 == 1);
                int idx = propCyber
                    ? (vert ? VertCyberSigns[rng.RangeInt(0, VertCyberSigns.Length)] : HorizCyberSigns[rng.RangeInt(0, HorizCyberSigns.Length)])
                    : (vert ? VertSteamSigns[rng.RangeInt(0, VertSteamSigns.Length)] : HorizSteamSigns[rng.RangeInt(0, HorizSteamSigns.Length)]);
                float w = vert ? 0.92f : Mathf.Clamp(span * 0.92f, 2.4f, 3.6f);
                float h = vert ? 3.25f : 1.48f;
                Vector3 signC = wallAnchor + faceN * (vert ? 0.62f : 0.38f);
                Vector3 bladeN = vert ? Vector3.Cross(faceN, Vector3.up).normalized : faceN;
                meshData.AddSignPanel(signC, bladeN, w, h, vert, idx, propCyber ? CyberDarkSteel : SteamIron,
                    doubleSided: vert, withWallBrackets: true, wallDir: -faceN, isSteampunkSign: !propCyber, scorch: scorch, baseFloorY: floorBaseY);
                break;
            }

            case BayPropKind.OpticConduit:
            {
                // Sleek bolted Cyber fiber-optic spine with bright glowing cyan/amber pulse conduit strip
                Color nCol = ((b.VariantSeed & 2u) == 0u) ? NeonCyan : NeonAmber;
                meshData.AddBoxAO(wallAnchor + faceN * 0.18f, new Vector3(Mathf.Abs(faceN.x) > 0.5f ? 0.24f : span * 0.98f, 0.34f, Mathf.Abs(faceN.z) > 0.5f ? 0.24f : span * 0.98f),
                    CyberDarkSteel, MatSteel, EmOff, 0.72f, 0.85f, 0.45f, scorch, 0f, floorBaseY);
                meshData.AddBoxAO(wallAnchor + faceN * 0.31f, new Vector3(Mathf.Abs(faceN.x) > 0.5f ? 0.12f : span * 0.88f, 0.14f, Mathf.Abs(faceN.z) > 0.5f ? 0.12f : span * 0.88f),
                    nCol, MatSteel, EmDirectNeon, 0f, 1f, 1f, scorch, 0f, floorBaseY);
                if ((b.VariantSeed & 1u) != 0u)
                {
                    // Companion cyber louver vent box mounted alongside conduit
                    meshData.AddBoxAO(wallAnchor + faceN * 0.24f + Vector3.up * 0.65f, new Vector3(0.9f, 0.6f, 0.45f),
                        CyberSteel, MatLouver, EmOff, 0.6f, 0.85f, 0.48f, scorch, 0f, floorBaseY);
                }
                break;
            }

            case BayPropKind.GearCluster:
            {
                // Interlocking pair of 3D toothed bronze gears embedded flush against wall like J's 2nd reference!
                float rBig = 1.25f, rSmall = 0.78f;
                Vector3 rDir = Vector3.Cross(faceN, Vector3.up).normalized;
                Vector3 gCenter = wallAnchor + faceN * 0.22f;
                meshData.AddGearWheel(gCenter - rDir * 0.48f, faceN, rBig, 0.24f, 12, SteamBrass, SteamIron, scorch, floorBaseY, 0.15f);
                meshData.AddGearWheel(gCenter + rDir * 1.15f + Vector3.up * 0.55f, faceN, rSmall, 0.22f, 8, SteamCopper, SteamIron, scorch, floorBaseY, 0.42f);
                break;
            }

            case BayPropKind.BrassSteamPipe:
            {
                Vector3 pBot = wallAnchor + faceN * 0.30f - Vector3.up * (sy * 0.52f);
                Vector3 pTop = wallAnchor + faceN * 0.30f + Vector3.up * (sy * 0.58f);
                meshData.AddPipePath(new[] { pBot, pTop }, 0.20f, 8, SteamCopper, SteamBrass, MatCopperBrass, 0.82f, scorch, 1f, true, floorBaseY);
                break;
            }

            case BayPropKind.WarmLamp:
            {
                if (isCyberWall && !propCyber && (b.Gy == 2 || b.Gy == 4))
                {
                    // 10% Steampunk retrofit on Cyber wall: add vintage copper gear OR vintage brass sign so even 90/10 reads both ways!
                    meshData.AddGearWheel(wallAnchor + faceN * 0.24f, faceN, 0.92f, 0.20f, 10, SteamBrass, SteamIron, scorch, floorBaseY);
                }
                else
                {
                    // Cast-iron wall bracket + glowing warm lantern
                    meshData.AddStrut(wallAnchor, wallAnchor + faceN * 0.52f + Vector3.up * 0.15f, 0.045f, SteamIron, 0.75f, 0.65f, scorch, stylePropF, MatSteel, floorBaseY);
                    meshData.AddBoxAO(wallAnchor + faceN * 0.54f - Vector3.up * 0.05f, new Vector3(0.28f, 0.40f, 0.28f),
                        new Color(1f, 0.72f, 0.30f), MatCopperBrass, EmWarmLantern, 0.2f, 1f, 0.9f, scorch, 1f, floorBaseY);
                }
                break;
            }
        }
    }

    void AppendSkyscraperCrownSilhouettes(
        DestructibleStructure st, float originX, float originZ, float cellXZ, float cellY, float floorBaseY,
        int[] topSurvivingGy, List<SmokeEmitterPoint> outSmokePoints, List<WindmillAnchor> outWindmills)
    {
        // Track both main upper floor (gy == gh - 2) and top core penthouse (gy == gh - 1) footprints separately!
        int gw = st.GridW, gh = st.GridH, gd = st.GridD;
        int mainCount = 0, coreCount = 0;
        float mainTopY = 0f, coreTopY = 0f;
        float mainMinX = 999f, mainMaxX = -999f, mainMinZ = 999f, mainMaxZ = -999f;
        float coreMinX = 999f, coreMaxX = -999f, coreMinZ = 999f, coreMaxZ = -999f;

        for (int gz = 0; gz < gd; gz++)
            for (int gx = 0; gx < gw; gx++)
            {
                int tg = topSurvivingGy[gz * gw + gx];
                if (tg >= gh - 2)
                {
                    // Collect gy == gh - 2 terrace bounds (or fallback to tg)
                    int subIdx = st.GetBayIndex(gx, gh - 2, gz);
                    if (subIdx >= 0 && st.Bays[subIdx].Damage != BayDamageState.Collapsed && st.Bays[subIdx].Damage != BayDamageState.Breached)
                    {
                        ref readonly var mb = ref st.Bays[subIdx];
                        float ms = FloorTierScale(mb.Gy, gh - 1);
                        float mx = originX + (mb.CenterXMm / 1000f - originX) * ms;
                        float mz = originZ + (mb.CenterZMm / 1000f - originZ) * ms;
                        float mhx = (mb.HalfXMm / 1000f) * ms;
                        float mhz = (mb.HalfZMm / 1000f) * ms;
                        mainCount++;
                        mainTopY = Mathf.Max(mainTopY, mb.CenterYMm / 1000f + mb.HalfYMm / 1000f);
                        mainMinX = Mathf.Min(mainMinX, mx - mhx); mainMaxX = Mathf.Max(mainMaxX, mx + mhx);
                        mainMinZ = Mathf.Min(mainMinZ, mz - mhz); mainMaxZ = Mathf.Max(mainMaxZ, mz + mhz);
                    }
                }
                if (tg == gh - 1)
                {
                    int idx = st.GetBayIndex(gx, tg, gz);
                    if (idx < 0) continue;
                    ref readonly var cb = ref st.Bays[idx];
                    float cs = FloorTierScale(cb.Gy, gh - 1);
                    float cx = originX + (cb.CenterXMm / 1000f - originX) * cs;
                    float cz = originZ + (cb.CenterZMm / 1000f - originZ) * cs;
                    float chx = (cb.HalfXMm / 1000f) * cs;
                    float chz = (cb.HalfZMm / 1000f) * cs;
                    coreCount++;
                    coreTopY = Mathf.Max(coreTopY, cb.CenterYMm / 1000f + cb.HalfYMm / 1000f);
                    coreMinX = Mathf.Min(coreMinX, cx - chx); coreMaxX = Mathf.Max(coreMaxX, cx + chx);
                    coreMinZ = Mathf.Min(coreMinZ, cz - chz); coreMaxZ = Mathf.Max(coreMaxZ, cz + chz);
                }
            }

        if (mainCount < 4) return;
        float mainW = Mathf.Max(6.0f, mainMaxX - mainMinX);
        float mainD = Mathf.Max(6.0f, mainMaxZ - mainMinZ);
        float mainCx = (mainMinX + mainMaxX) * 0.5f;
        float mainCz = (mainMinZ + mainMaxZ) * 0.5f;

        bool hasCore = coreCount >= 4;
        float coreW = hasCore ? Mathf.Max(4.2f, coreMaxX - coreMinX) : mainW * 0.62f;
        float coreD = hasCore ? Mathf.Max(4.2f, coreMaxZ - coreMinZ) : mainD * 0.62f;
        float coreCx = hasCore ? (coreMinX + coreMaxX) * 0.5f : mainCx;
        float coreCz = hasCore ? (coreMinZ + coreMaxZ) * 0.5f : mainCz;
        float effectiveTopY = hasCore ? coreTopY : mainTopY;

        float cw = hasCore ? coreW : mainW;
        float cd = hasCore ? coreD : mainD;
        Vector3 roofC = new Vector3(hasCore ? coreCx : mainCx, effectiveTopY, hasCore ? coreCz : mainCz);
        bool crownSteam = st.UpperCrownStyle == StructureStyle.Steampunk;
        var rng = new DetRng(st.Seed + 901u);

        if (crownSteam)
        {
            // Graceful dark-slate lower Mansard slope tapering smoothly from gy==7 full tower width into gy==8 penthouse!
            Vector3 lowerMansardBase = new Vector3(mainCx, mainTopY, mainCz);
            meshData.AddBoxAO(lowerMansardBase + Vector3.up * 0.11f, new Vector3(mainW + 0.55f, 0.22f, mainD + 0.55f),
                SteamIron, MatSteel, EmOff, 0.72f, 0.90f, 0.48f, 0.05f, 1f, floorBaseY);
            meshData.AddFrustum(lowerMansardBase, mainW + 0.45f, mainD + 0.45f, coreW + 0.35f, coreD + 0.35f, 2.25f,
                SteamSlate, MatSlateRoof, 0.25f, 0.94f, 0.62f, 0.05f, 1f, floorBaseY, capTop: true);

            // Proportioned hipped dark-slate cupola roof atop gy==8 penthouse matching its exact coreW/coreD!
            Vector3 cupolaBase = new Vector3(coreCx, effectiveTopY, coreCz);
            meshData.AddPitchedMansardRoof(cupolaBase, coreW + 0.55f, coreD + 0.55f, 2.20f,
                SteamSlate, SteamIron, SteamBrick, SteamGlass, addDormers: true, 0.05f, floorBaseY);

            // Vintage NIGHT BAR bronze sign mounted cleanly on front lower Mansard ridge (well below top HUD!)
            meshData.AddSignPanel(new Vector3(mainCx, mainTopY + 1.55f, mainMinZ + 0.85f), Vector3.back,
                Mathf.Clamp(coreW * 0.78f, 3.4f, 4.8f), 1.48f, false, 8, SteamIron, true, false, Vector3.zero, true, 0f, floorBaseY);

            // 3 Tall brick/iron smokestacks anchored on gy==7 Mansard terrace corners so flues & soft rising smoke stay clearly in frame!
            float[] cxOff = { -mainW * 0.34f, -mainW * 0.16f, mainW * 0.34f };
            float[] czOff = { -mainD * 0.26f,  mainD * 0.30f, -mainD * 0.24f };
            float[] chH   = { 3.8f, 4.7f, 3.4f };
            for (int i = 0; i < 3; i++)
            {
                Vector3 chBase = new Vector3(mainCx + cxOff[i], mainTopY + 0.6f, mainCz + czOff[i]);
                meshData.AddChimneyStack(chBase, 0.42f, chH[i], i == 1 ? SteamIron : SteamBrick, SteamIron, 0.10f, outSmokePoints, floorBaseY);
            }

            // 10%+ Cyber retrofit on Steampunk crown: crisp vertical CJK neon blade sign on upper-left corner of gy==7 + cyan rooftop antenna
            if (st.CyberMixPermille >= 100)
            {
                meshData.AddSignPanel(new Vector3(mainMinX - 0.55f, mainTopY - 1.6f, mainMinZ + 0.4f), Vector3.left,
                    1.05f, 3.4f, true, st.Id % 2 == 0 ? 0 : 6, CyberDarkSteel, true, true, Vector3.right, false, 0f, floorBaseY);
                Vector3 antP = cupolaBase + new Vector3(coreW * 0.18f, 2.2f, coreD * 0.15f);
                meshData.AddCylinder(antP, 0.14f, 0.05f, 2.8f, 6, CyberDarkSteel, MatSteel, 0.75f, EmOff, true, 0.9f, 0.5f, 0f, 0f, floorBaseY);
                meshData.AddBoxAO(antP + Vector3.up * 2.9f, new Vector3(0.32f, 0.32f, 0.32f), NeonCyan, MatSteel, EmDirectNeon, 0f, 1f, 1f, 0f, 0f, floorBaseY);
            }
        }
        else
        {
            // Stage 9F Cyberpunk Rooftop Slum Cluster (corrugated shack + HVAC boxes + elevated water tank + steel-truss glowing neon billboard + lattice mast + beacon)
            float shW = Mathf.Min(3.8f, mainW * 0.40f), shD = Mathf.Min(3.4f, mainD * 0.40f), shH = 2.4f;
            Vector3 cyberRoofC = new Vector3(mainCx, effectiveTopY, mainCz);
            Vector3 sp = cyberRoofC + new Vector3(-cw * 0.16f, shH * 0.5f, cd * 0.12f);
            meshData.AddBoxAO(sp, new Vector3(shW, shH, shD), CyberCorrugated, MatCorrugated, EmOff, 0.45f, 0.92f, 0.50f, 0f, 0f, floorBaseY);
            meshData.AddBoxAO(sp + Vector3.up * (shH * 0.5f + 0.12f), new Vector3(shW + 0.35f, 0.22f, shD + 0.35f), CyberDarkSteel, MatSteel, EmOff, 0.65f, 0.94f, 0.45f, 0f, 0f, floorBaseY);

            for (int h = 0; h < 3; h++)
            {
                Vector3 hp = cyberRoofC + new Vector3(rng.Range(-cw * 0.32f, cw * 0.32f), 0.45f, rng.Range(-cd * 0.32f, cd * 0.32f));
                meshData.AddBoxAO(hp, new Vector3(1.1f, 0.9f, 1.0f), (h % 2 == 0) ? CyberSteel : CyberDarkSteel, MatLouver, EmOff, 0.55f, 0.88f, 0.45f, 0f, 0f, floorBaseY);
            }

            // Elevated coolant/water tank on 4 steel legs
            Vector3 wt = cyberRoofC + new Vector3(cw * 0.24f, 0f, -cd * 0.20f);
            meshData.AddStrut(wt + new Vector3(-0.45f, 0f, -0.45f), wt + new Vector3(-0.45f, 1.15f, -0.45f), 0.07f, CyberDarkSteel, 0.75f, 0.65f, 0f, 0f, MatSteel, floorBaseY);
            meshData.AddStrut(wt + new Vector3(0.45f, 0f, 0.45f), wt + new Vector3(0.45f, 1.15f, 0.45f), 0.07f, CyberDarkSteel, 0.75f, 0.65f, 0f, 0f, MatSteel, floorBaseY);
            meshData.AddCylinder(wt + Vector3.up * 1.1f, 0.78f, 0.78f, 1.8f, 8, CyberSteel, MatSteel, 0.65f, EmOff, true, 0.94f, 0.52f, 0f, 0f, floorBaseY);

            // Hero rooftop glowing neon sign billboard on steel A-frame struts!
            float bw = Mathf.Clamp(cw * 0.76f, 3.6f, 5.4f), bh = 1.95f;
            Vector3 bp = cyberRoofC + new Vector3(0f, 1.25f + bh * 0.5f, -cd * 0.26f);
            meshData.AddStrut(new Vector3(bp.x - bw * 0.34f, cyberRoofC.y, bp.z), new Vector3(bp.x - bw * 0.34f, bp.y, bp.z), 0.09f, CyberDarkSteel, 0.75f, 0.65f, 0f, 0f, MatSteel, floorBaseY);
            meshData.AddStrut(new Vector3(bp.x + bw * 0.34f, cyberRoofC.y, bp.z), new Vector3(bp.x + bw * 0.34f, bp.y, bp.z), 0.09f, CyberDarkSteel, 0.75f, 0.65f, 0f, 0f, MatSteel, floorBaseY);
            meshData.AddSignPanel(bp, Vector3.back, bw, bh, false, HorizCyberSigns[st.Id % HorizCyberSigns.Length], CyberDarkSteel, true, false, Vector3.zero, false, 0f, floorBaseY);

            // Tall antenna mast + red warning beacon
            Vector3 mp = cyberRoofC + new Vector3(-cw * 0.22f, shH, cd * 0.14f);
            meshData.AddCylinder(mp, 0.16f, 0.05f, 5.2f, 6, CyberDarkSteel, MatSteel, 0.78f, EmOff, true, 0.9f, 0.55f, 0f, 0f, floorBaseY);
            meshData.AddBoxAO(mp + Vector3.up * 3.2f, new Vector3(1.5f, 0.10f, 0.10f), CyberAccentRust, MatSteel, EmOff, 0.7f, 0.9f, 0.7f, 0f, 0f, floorBaseY);
            meshData.AddBoxAO(mp + Vector3.up * 5.35f, new Vector3(0.32f, 0.32f, 0.32f), new Color(1f, 0.14f, 0.1f), MatSteel, EmBeacon, 0f, 1f, 1f, 0f, 0f, floorBaseY);

            // If 50/50 or 90/10 mixed, add 1 steaming iron exhaust pipe on roof for industrial grit
            if (st.CyberMixPermille <= 920)
                meshData.AddChimneyStack(cyberRoofC + new Vector3(cw * 0.24f, 0f, cd * 0.22f), 0.32f, 3.2f, SteamIron, SteamBrass, 0.12f, outSmokePoints, floorBaseY);
        }
    }

    void AppendSkyscraperCompoundFlanks(
        DestructibleStructure st, float originX, float originZ, float cellXZ, float cellY, float floorBaseY,
        bool mirrorFlankToPlusX, List<SmokeEmitterPoint> outSmokePoints, List<WindmillAnchor> outWindmills)
    {
        // Anchor side twin boilers/silos + lattice tower onto lower exterior bay!
        int flankGx = mirrorFlankToPlusX ? (st.GridW - 1) : 0;
        int annexGx = mirrorFlankToPlusX ? 0 : (st.GridW - 1);
        float flankSign = mirrorFlankToPlusX ? 1f : -1f;
        float annexSign = -flankSign;

        int flankAnchorIdx = st.GetBayIndex(flankGx, 1, 1);
        bool flankOk = flankAnchorIdx >= 0 && st.Bays[flankAnchorIdx].Damage != BayDamageState.Collapsed && st.Bays[flankAnchorIdx].Damage != BayDamageState.Breached
                    && IsSolidBay(st, flankGx, 0, 1);

        bool isSteam = st.MacroSilhouetteStyle == StructureStyle.Steampunk;
        float styleF = isSteam ? 1f : 0f;

        if (flankOk)
        {
            // Compound Side Platform + Twin Cylindrical Boilers (Steampunk) or Fuel Silos (Cyber) + 4-leg Lattice Tower (Windmill or Beacon)!
            float platW = 4.6f, platD = 8.4f, platH = 9.2f;
            float platX = originX + flankSign * (cellXZ * 2.0f + platW * 0.45f);
            float platZ = originZ + 0.6f; // stays in z ∈ [-3.6, +4.8], safely away from convoy avenue z=-8!

            // Lower armored utility bunker holding the twin silos/boilers + lattice tower
            Color platCol = isSteam ? SteamBrick : CyberConcrete;
            float platMat = isSteam ? MatBrick : MatConcrete;
            meshData.AddBoxAO(new Vector3(platX, floorBaseY + platH * 0.5f, platZ), new Vector3(platW, platH, platD), platCol, platMat, EmOff, 0.15f, 0.90f, 0.46f, 0f, styleF, floorBaseY);
            meshData.AddBoxAO(new Vector3(platX, floorBaseY + platH + 0.12f, platZ), new Vector3(platW + 0.35f, 0.24f, platD + 0.35f), isSteam ? SteamIron : CyberDarkSteel, MatSteel, EmOff, 0.65f, 0.94f, 0.52f, 0f, styleF, floorBaseY);

            // Sloped awning on street side of boiler bunker
            meshData.AddSlopedAwning(new Vector3(platX, floorBaseY + 3.4f, platZ - platD * 0.5f), Vector3.back, platW * 0.88f, 1.15f, 0.42f,
                isSteam ? SteamIron : CyberCorrugated, CyberDarkSteel, 0f, styleF, floorBaseY);

            // Twin upright cylinders (Riveted Copper Boilers vs Cyber Fuel Silos) tucked right in front (-Z half of compound platform)
            float cylX = platX + flankSign * 0.55f;
            float[] cylZs = { platZ - 2.35f, platZ - 0.15f };
            for (int k = 0; k < 2; k++)
            {
                float cz = cylZs[k];
                float ch = 12.6f + k * 1.4f;
                Vector3 cBase = new Vector3(cylX, floorBaseY, cz);
                Color tankCol = isSteam ? SteamCopper : CyberSteel;
                float tankMat = isSteam ? MatCopperBrass : MatSteel;
                meshData.AddCylinder(cBase, 1.05f, 1.05f, ch, 10, tankCol, tankMat, 0.72f, EmOff, false, 0.92f, 0.50f, 0f, styleF, floorBaseY);
                // Conical/domed cap + pressure collar rings
                meshData.AddCylinder(cBase + Vector3.up * ch, 1.05f, 0.32f, 0.85f, 10, isSteam ? SteamBrass : CyberDarkSteel, isSteam ? MatCopperBrass : MatSteel, 0.82f, EmOff, true, 0.96f, 0.65f, 0f, styleF, floorBaseY);
                meshData.AddCylinder(cBase + Vector3.up * (ch * 0.45f), 1.12f, 1.12f, 0.20f, 10, isSteam ? SteamBrass : CyberDarkSteel, tankMat, 0.8f, EmOff, false, 0.85f, 0.55f, 0f, styleF, floorBaseY);

                // Overhead copper/steel pipe bridge linking boiler/silo into main building wall!
                Vector3 pipeStart = new Vector3(cylX, floorBaseY + ch * 0.78f, cz);
                Vector3 pipeEnd = new Vector3(originX + flankSign * (cellXZ * 1.75f), floorBaseY + ch * 0.78f, cz);
                meshData.AddPipePath(new[] { pipeStart, pipeEnd }, 0.24f, 6, isSteam ? SteamCopper : CyberAccentRust, CyberDarkSteel, isSteam ? MatCopperBrass : MatSteel, 0.78f, 0f, styleF, true, floorBaseY);
            }

            // Open 4-leg Tapered Steel Lattice Tower atop the boiler/silo bunker (matching BOTH J's uploaded images!)
            Vector3 mastBase = new Vector3(platX, floorBaseY + platH + 0.24f, platZ + 1.2f);
            float mastH = 11.4f;
            Vector3 mastTop = meshData.AddLatticeTower(mastBase, 2.3f, 0.65f, mastH, CyberSteel, isSteam ? SteamBrass : CyberAccentRust, isSteam, 0f, floorBaseY);
            if (isSteam && outWindmills != null)
            {
                outWindmills.Add(new WindmillAnchor
                {
                    HostBayIndex = flankAnchorIdx,
                    LocalPos = mastTop + Vector3.up * 0.22f - Vector3.forward * 0.45f,
                    BladeRadius = 3.25f,
                    YawDeg = mirrorFlankToPlusX ? -22f : 18f
                });
            }

            // Sagging catenary cables connecting mast mid-section cleanly onto main skyscraper upper flank!
            Vector3 wallTie = new Vector3(originX + flankSign * (cellXZ * 1.82f), floorBaseY + 14.5f, platZ - 1.2f);
            meshData.AddCatenaryCable(mastBase + Vector3.up * (mastH * 0.58f), wallTie, 0.95f, 0.045f, 6, CableDark, 0f, styleF, floorBaseY);
            meshData.AddCatenaryCable(mastBase + Vector3.up * (mastH * 0.44f), wallTie - Vector3.up * 1.8f, 0.85f, 0.045f, 6, CableDark, 0f, styleF, floorBaseY);
        }

        // Compact 2-Story Front-Corner Annex on opposite flank (for multi-volume compound massing matching Stage 9F!)
        int annexIdx = st.GetBayIndex(annexGx, 0, 1);
        if (annexIdx >= 0 && st.Bays[annexIdx].Damage != BayDamageState.Collapsed && IsSolidBay(st, annexGx, 1, 1))
        {
            float axW = 3.6f, axD = 5.4f, axH = 6.8f;
            float axX = originX + annexSign * (cellXZ * 1.95f + axW * 0.42f);
            float axZ = originZ - 0.8f;
            bool annexCyber = st.CyberMixPermille >= 350 || !isSteam;
            float aStyle = annexCyber ? 0f : 1f;
            meshData.AddBoxAO(new Vector3(axX, floorBaseY + axH * 0.5f, axZ), new Vector3(axW, axH, axD),
                annexCyber ? CyberConcreteAlt : SteamBrick, annexCyber ? MatConcrete : MatBrick, EmOff, 0.20f, 0.92f, 0.48f, 0f, aStyle, floorBaseY);
            if (!annexCyber)
            {
                meshData.AddPitchedMansardRoof(new Vector3(axX, floorBaseY + axH, axZ), axW + 0.2f, axD + 0.2f, 1.75f, SteamSlate, SteamIron, SteamBrick, SteamGlass, false, 0f, floorBaseY);
                meshData.AddGearWheel(new Vector3(axX, floorBaseY + axH * 0.55f, axZ - axD * 0.5f - 0.14f), Vector3.back, 1.05f, 0.22f, 10, SteamBrass, SteamIron, 0f, floorBaseY);
            }
            else
            {
                meshData.AddSignPanel(new Vector3(axX, floorBaseY + axH * 0.56f, axZ - axD * 0.5f - 0.28f), Vector3.back, 2.85f, 1.38f, false,
                    13, CyberDarkSteel, false, true, Vector3.forward, false, 0f, floorBaseY);
            }
        }
    }

    void AppendBreachedBayCutaway(
        in StructureBay b, Vector3 c, float sx, float sy, float sz, float scorch,
        bool isCyber, bool propCyber, ref DetRng rng, List<SmokeEmitterPoint> outSmokePoints, float floorBaseY)
    {
        // Exposed internal structural skeleton + dark charred interior room floor/back + jagged outer masonry/concrete teeth!
        Color beamCol = isCyber ? CyberSteel : SteamIron;
        Color wallCol = isCyber ? CyberConcrete : SteamBrick;
        float wallMat = isCyber ? MatConcrete : MatBrick;
        float styleF = isCyber ? 0f : 1f;
        float sc = Mathf.Max(scorch, 0.62f);

        // Dark charred interior floor plate & diagonal structural steel X-brace inside cavity
        meshData.AddBoxAO(c - Vector3.up * (sy * 0.44f), new Vector3(sx * 0.96f, 0.26f, sz * 0.96f),
            new Color(0.05f, 0.05f, 0.055f), MatConcrete, EmOff, 0.2f, 0.35f, 0.22f, sc, styleF, floorBaseY);
        meshData.AddStrut(c + new Vector3(-sx * 0.42f, -sy * 0.48f, -sz * 0.42f), c + new Vector3(-sx * 0.42f, sy * 0.48f, -sz * 0.42f), 0.14f, beamCol, 0.78f, 0.45f, sc, styleF, MatSteel, floorBaseY);
        meshData.AddStrut(c + new Vector3(sx * 0.42f, -sy * 0.48f, -sz * 0.42f), c + new Vector3(-sx * 0.38f, sy * 0.48f, sz * 0.38f), 0.10f, beamCol, 0.78f, 0.42f, sc, styleF, MatSteel, floorBaseY);
        meshData.AddStrut(c + new Vector3(-sx * 0.38f, -sy * 0.48f, -sz * 0.38f), c + new Vector3(sx * 0.38f, sy * 0.48f, sz * 0.38f), 0.10f, beamCol, 0.78f, 0.42f, sc, styleF, MatSteel, floorBaseY);

        // 5 Jagged fractured wall teeth clinging to crater rim
        meshData.AddBoxOriented(c + new Vector3(-sx * 0.10f, -sy * 0.36f, -sz * 0.44f), new Vector3(sx * 0.56f, sy * 0.26f, 0.34f),
            Quaternion.Euler(6f, 0f, -8f), wallCol, wallMat, EmOff, 0.15f, 0.75f, 0.35f, sc, styleF, floorBaseY);
        meshData.AddBoxOriented(c + new Vector3(sx * 0.24f, -sy * 0.32f, -sz * 0.44f), new Vector3(sx * 0.34f, sy * 0.36f, 0.34f),
            Quaternion.Euler(-4f, 0f, 14f), wallCol, wallMat, EmOff, 0.15f, 0.75f, 0.35f, sc, styleF, floorBaseY);
        meshData.AddBoxOriented(c + new Vector3(-sx * 0.36f, sy * 0.28f, -sz * 0.44f), new Vector3(sx * 0.28f, sy * 0.38f, 0.34f),
            Quaternion.Euler(0f, 0f, 16f), wallCol, wallMat, EmOff, 0.15f, 0.75f, 0.35f, sc, styleF, floorBaseY);

        if (propCyber)
        {
            // Crooked dangling severed neon sign / live shorting cable!
            meshData.AddSignPanel(c + new Vector3(0.25f, 0.15f, -sz * 0.52f), Vector3.back, sx * 0.64f, 0.86f, false,
                (int)(b.VariantSeed % 16), CyberDarkSteel, false, false, Vector3.zero, false, 0.45f, floorBaseY, -22f);
            meshData.AddCatenaryCable(c + new Vector3(-0.6f, sy * 0.45f, -sz * 0.42f), c + new Vector3(-0.2f, -sy * 0.25f, -sz * 0.54f), 0.25f, 0.04f, 4, CableDark, sc, 0f, floorBaseY);
        }
        else
        {
            // Severed copper steam pipe venting white steam + twisted sheared brass gear rim!
            Vector3 pipeTip = c + new Vector3(-sx * 0.22f, 0.18f, -sz * 0.52f);
            meshData.AddPipePath(new[] { c + new Vector3(-sx * 0.22f, sy * 0.45f, -sz * 0.44f), pipeTip }, 0.20f, 6, SteamCopper, SteamBrass, MatCopperBrass, 0.8f, sc, 1f, true, floorBaseY);
            outSmokePoints?.Add(new SmokeEmitterPoint { LocalPos = pipeTip, IsSteamLeak = true, Scale = 1.15f });
        }
    }

    // -------------------------------------------------------------------------
    // Stage 9F-Grade Bridge Architecture (Cyberpunk Truss/Cable-Stay <-> Steampunk Masonry Arch/Gear Lift)
    // -------------------------------------------------------------------------
    void BuildBridgeMesh(
        DestructibleStructure st,
        List<SmokeEmitterPoint> outSmokePoints,
        List<WindmillAnchor> outWindmills)
    {
        float floorBaseY = -6.0f; // River bed base for localHeightM shading!
        for (int bi = 0; bi < st.Bays.Length; bi++)
        {
            ref readonly var b = ref st.Bays[bi];
            if (b.Damage == BayDamageState.Collapsed) continue;

            var rng = new DetRng(b.VariantSeed);
            bool isCyber = b.PrimaryStyle == StructureStyle.Cyberpunk;
            bool propCyber = b.PropStyle == StructureStyle.Cyberpunk;
            float styleF = isCyber ? 0f : 1f;
            float scorch = b.ScorchPermille / 255f;

            Vector3 c = new Vector3(b.CenterXMm / 1000f, b.CenterYMm / 1000f, b.CenterZMm / 1000f);
            float sx = b.HalfXMm / 500f;
            float sy = b.HalfYMm / 500f;
            float sz = b.HalfZMm / 500f;

            if (b.Damage == BayDamageState.Breached)
            {
                // Jagged blasted bridge deck/pier hole with exposed box-girder steel ribs & dangling cables/pipes!
                Color girderCol = isCyber ? CyberSteel : SteamIron;
                float sc = Mathf.Max(scorch, 0.65f);
                meshData.AddStrut(c + new Vector3(-sx * 0.46f, -sy * 0.15f, -sz * 0.44f), c + new Vector3(sx * 0.46f, -sy * 0.15f, -sz * 0.44f), 0.14f, girderCol, 0.78f, 0.45f, sc, styleF, MatSteel, floorBaseY);
                meshData.AddStrut(c + new Vector3(-sx * 0.46f, -sy * 0.15f, sz * 0.44f), c + new Vector3(sx * 0.46f, -sy * 0.15f, sz * 0.44f), 0.14f, girderCol, 0.78f, 0.45f, sc, styleF, MatSteel, floorBaseY);
                meshData.AddStrut(c + new Vector3(-sx * 0.35f, -sy * 0.25f, -sz * 0.44f), c + new Vector3(sx * 0.35f, -sy * 0.05f, sz * 0.44f), 0.10f, girderCol, 0.78f, 0.40f, sc, styleF, MatSteel, floorBaseY);
                meshData.AddBoxOriented(c + new Vector3(-sx * 0.24f, -sy * 0.15f, 0f), new Vector3(sx * 0.42f, 0.35f, sz * 0.56f),
                    Quaternion.Euler(8f, 0f, -14f), isCyber ? CyberConcrete : SteamStone, isCyber ? MatConcrete : MatStone, EmOff, 0.2f, 0.7f, 0.3f, sc, styleF, floorBaseY);
                if (!propCyber)
                    outSmokePoints?.Add(new SmokeEmitterPoint { LocalPos = c, IsSteamLeak = true, Scale = 1.25f });
                continue;
            }

            bool isDamaged = b.Damage == BayDamageState.Damaged;

            if (b.Role == BayRole.GroundAnchor || b.Role == BayRole.Pier)
            {
                // Battered stone / armored concrete river caisson + iron cutwater nose & collar rings
                Color pierCol = isCyber ? CyberConcrete : SteamStone;
                float pierMat = isCyber ? MatConcrete : MatStone;
                float botW = sx * 0.96f, topW = sx * 0.80f;
                float botD = sz * 1.02f, topD = sz * 0.86f;
                meshData.AddFrustum(c - Vector3.up * (sy * 0.5f), botW, botD, topW, topD, sy, pierCol, pierMat, isCyber ? 0.25f : 0.10f, 0.92f, 0.50f, scorch, styleF, floorBaseY);
                meshData.AddBoxAO(c + Vector3.up * (sy * 0.42f), new Vector3(topW + 0.35f, 0.32f, topD + 0.35f), isCyber ? CyberDarkSteel : SteamIron, MatSteel, EmOff, 0.72f, 0.90f, 0.48f, scorch, styleF, floorBaseY);

                // Exterior vertical neon beacon spine OR Steampunk copper riser & ladder
                if (b.Gz == 0)
                {
                    if (isCyber)
                        meshData.AddBoxAO(c - Vector3.forward * (topD * 0.54f), new Vector3(0.24f, sy * 0.84f, 0.16f), NeonCyan, MatSteel, EmDirectNeon, 0f, 1f, 1f, scorch, 0f, floorBaseY);
                    else
                        meshData.AddExteriorLadder(c - Vector3.forward * (topD * 0.5f), Vector3.back, sy * 0.92f, SteamIron, scorch, 1f, floorBaseY);
                }
            }
            else if (b.Role == BayRole.Beam)
            {
                // Vaulted steel Warren-truss haunch OR masonry arch brace under bridge deck!
                Color trCol = isCyber ? CyberSteel : SteamIron;
                float dirX = (b.Gx == 3 || b.Gx == 7) ? 1f : -1f; // diagonal rises from pier toward deck center!
                Vector3 lowPt = c + new Vector3(dirX * sx * 0.45f, -sy * 0.45f, 0f);
                Vector3 topPt = c + new Vector3(-dirX * sx * 0.45f, sy * 0.45f, 0f);
                Vector3 sideOff = new Vector3(0f, 0f, sz * 0.38f);
                meshData.AddStrut(lowPt - sideOff, topPt - sideOff, 0.16f, trCol, 0.78f, 0.65f, scorch, styleF, MatSteel, floorBaseY);
                meshData.AddStrut(lowPt + sideOff, topPt + sideOff, 0.16f, trCol, 0.78f, 0.65f, scorch, styleF, MatSteel, floorBaseY);
                meshData.AddStrut(lowPt - sideOff, lowPt + sideOff, 0.14f, trCol, 0.78f, 0.60f, scorch, styleF, MatSteel, floorBaseY);
                if (!isCyber)
                {
                    // Steampunk brick arch spandrel infill
                    meshData.AddFrustum(c + Vector3.up * (sy * 0.05f), sx * 0.92f, sz * 0.78f, sx * 0.98f, sz * 0.78f, sy * 0.42f, SteamBrick, MatBrick, 0.12f, 0.86f, 0.48f, scorch, 1f, floorBaseY);
                }
            }
            else if (b.Role == BayRole.Deck)
            {
                // Flush from gy=1 Pier cap (floorBaseY + 6.80 = +0.80m) up to West/East road & convoy tires (floorBaseY + 8.67 = +2.67m)!
                float deckBotY = floorBaseY + 6.80f;
                float deckTopY = floorBaseY + 8.67f;
                float deckH = deckTopY - deckBotY;
                float deckCenterY = (deckBotY + deckTopY) * 0.5f;
                Vector3 dCenter = new Vector3(c.x, deckCenterY, c.z);

                meshData.AddBoxAO(dCenter, new Vector3(sx * 0.99f, deckH, sz * 0.97f), isCyber ? CyberConcrete : SteamStone, isCyber ? MatConcrete : MatStone, EmOff, 0.25f, 0.92f, 0.45f, scorch, styleF, floorBaseY);
                float outerSide = b.Gz == 0 ? -1f : 1f;
                float edgeZ = c.z + outerSide * (sz * 0.48f);
                meshData.AddBoxAO(new Vector3(c.x, deckCenterY, edgeZ), new Vector3(sx * 0.99f, deckH * 0.86f, 0.26f), isCyber ? CyberDarkSteel : SteamIron, MatSteel, EmOff, 0.75f, 0.90f, 0.52f, scorch, styleF, floorBaseY);

                // Cantilevered catwalk sidewalk ledge + open guardrail posts & double rails
                float topY = deckTopY;
                Vector3 railWall = new Vector3(c.x, topY, c.z + outerSide * (sz * 0.46f));
                if (b.Gx != 4 && b.Gx != 8)
                {
                    for (int p = -1; p <= 1; p += 2)
                        meshData.AddStrut(railWall + Vector3.right * (p * sx * 0.34f), railWall + Vector3.right * (p * sx * 0.34f) + Vector3.up * 0.92f, 0.048f, isCyber ? CyberSteel : SteamIron, 0.75f, 0.72f, scorch, styleF, MatSteel, floorBaseY);
                }
                meshData.AddStrut(railWall + new Vector3(-sx * 0.49f, 0.92f, 0f), railWall + new Vector3(sx * 0.49f, 0.92f, 0f), 0.055f, isCyber ? NeonCyan : SteamBrass, 0.75f, 0.85f, scorch, styleF, MatSteel, floorBaseY);
                meshData.AddStrut(railWall + new Vector3(-sx * 0.49f, 0.46f, 0f), railWall + new Vector3(sx * 0.49f, 0.46f, 0f), 0.036f, isCyber ? CyberSteel : SteamIron, 0.75f, 0.75f, scorch, styleF, MatSteel, floorBaseY);

                // Roadway lane marking dash near inner deck seam (z = 0)
                if (b.Gz == 0)
                    meshData.AddBoxAO(new Vector3(c.x, topY + 0.02f, c.z + sz * 0.44f), new Vector3(1.65f, 0.04f, 0.16f), new Color(0.85f, 0.72f, 0.32f), MatConcrete, EmOff, 0.1f, 0.95f, 0.95f, scorch, styleF, floorBaseY);

                // L3 Bridge Deck Props (hanging neon strip/sign or copper steam main + bridge lantern!)
                if (b.Prop == BayPropKind.OpticConduit || (b.Prop == BayPropKind.NeonBillboard && b.Gz == 0))
                {
                    meshData.AddBoxAO(new Vector3(c.x, deckCenterY - 0.1f, edgeZ + outerSide * 0.18f), new Vector3(sx * 0.88f, 0.14f, 0.14f),
                        isDamaged ? CyberDarkSteel : NeonCyan, MatSteel, EmDirectNeon, 0f, 1f, 1f, scorch, 0f, floorBaseY);
                    if (b.Prop == BayPropKind.NeonBillboard && b.Gz == 0)
                        meshData.AddSignPanel(new Vector3(c.x, deckCenterY + 0.25f, edgeZ + outerSide * 0.32f), Vector3.back, sx * 0.84f, 1.05f, false, (b.Gx + 3) % 16, CyberDarkSteel, false, true, Vector3.forward, false, scorch, floorBaseY);
                }
                else if (b.Prop == BayPropKind.BrassSteamPipe)
                {
                    meshData.AddPipePath(new[] { new Vector3(c.x - sx * 0.49f, deckCenterY, edgeZ + outerSide * 0.22f), new Vector3(c.x + sx * 0.49f, deckCenterY, edgeZ + outerSide * 0.22f) },
                        0.18f, 6, SteamCopper, SteamBrass, MatCopperBrass, 0.8f, scorch, 1f, true, floorBaseY);
                }
                else if (b.Prop == BayPropKind.WarmLamp && b.Gz == 0)
                {
                    Vector3 lBase = railWall + new Vector3(0f, 0.92f, 0f);
                    meshData.AddStrut(lBase, lBase + Vector3.up * 1.45f, 0.05f, SteamIron, 0.75f, 0.7f, scorch, 1f, MatSteel, floorBaseY);
                    meshData.AddBoxAO(lBase + Vector3.up * 1.55f, new Vector3(0.30f, 0.40f, 0.30f), new Color(1f, 0.72f, 0.30f), MatCopperBrass, EmWarmLantern, 0.2f, 1f, 0.9f, scorch, 1f, floorBaseY);
                }
            }
            else if (b.Role == BayRole.Pylon)
            {
                // Tapered bridge portal leg grounded continuously through deck onto river pier below!
                float deckBotY = floorBaseY + 6.80f;
                float deckTopY = floorBaseY + 8.67f;
                float outerSide = b.Gz == 0 ? -1f : 1f;
                float legZ = c.z + outerSide * (sz * 0.30f);
                Vector3 legBase = new Vector3(c.x, c.y - sy * 0.5f, legZ);
                Color pyCol = isCyber ? CyberDarkSteel : SteamBrick;
                float pyMat = isCyber ? MatSteel : MatBrick;

                if (b.Gy == 3)
                {
                    // Structural pedestal shoe seating directly on gy=1 pier cap through deck up to deckTopY + 0.35m!
                    float shoeH = (deckTopY + 0.35f) - (deckBotY - 0.05f);
                    meshData.AddBoxAO(new Vector3(c.x, (deckBotY - 0.05f) + shoeH * 0.5f, legZ), new Vector3(1.86f, shoeH, 1.72f),
                        isCyber ? CyberSteel : SteamStone, isCyber ? MatSteel : MatStone, EmOff, isCyber ? 0.68f : 0.15f, 0.92f, 0.46f, scorch, styleF, floorBaseY);
                    float shaftTopY = c.y + sy * 0.5f;
                    meshData.AddFrustum(new Vector3(c.x, deckTopY, legZ), 1.58f, 1.48f, 1.38f, 1.32f, shaftTopY - deckTopY,
                        pyCol, pyMat, isCyber ? 0.65f : 0.15f, 0.94f, 0.54f, scorch, styleF, floorBaseY);
                }
                else
                {
                    meshData.AddFrustum(legBase, 1.38f, 1.32f, 1.22f, 1.16f, sy,
                        pyCol, pyMat, isCyber ? 0.65f : 0.15f, 0.94f, 0.54f, scorch, styleF, floorBaseY);
                }

                // Portal crossbeam tying Front (Gz=0) and Back (Gz=1) legs at Gy==4
                if (b.Gy == 4 && b.Gz == 0 && IsSolidBay(st, b.Gx, 4, 1))
                {
                    meshData.AddBoxAO(new Vector3(c.x, c.y + sy * 0.22f, st.OriginZMm / 1000f), new Vector3(1.15f, 1.05f, sz * 1.42f),
                        isCyber ? CyberSteel : SteamIron, MatSteel, EmOff, 0.72f, 0.92f, 0.46f, scorch, styleF, floorBaseY);
                    // Overhead Highway Neon / Vintage Bridge Gantry Sign mounted clearly in front of legZ (-Z) on steel brackets!
                    Vector3 gantrySignPos = new Vector3(c.x, c.y + sy * 0.22f, legZ - 0.90f);
                    meshData.AddSignPanel(gantrySignPos, Vector3.back, 3.2f, 1.25f, false,
                        b.Gx == 4 ? 9 : 13, isCyber ? CyberDarkSteel : SteamIron, false, true, Vector3.forward, !propCyber, scorch, floorBaseY);
                }

                if (b.Prop == BayPropKind.CableStay && propCyber)
                {
                    // Tensioned steel cable-stay tendons anchored squarely onto the bridge deckTopY!
                    float spanX = b.Gy == 3 ? 4.4f : 7.8f;
                    meshData.AddStrut(new Vector3(c.x, c.y + sy * 0.30f, legZ), new Vector3(c.x - spanX, deckTopY, legZ), 0.055f, CyberSteel, 0.8f, 0.75f, scorch, 0f, MatSteel, floorBaseY);
                    meshData.AddStrut(new Vector3(c.x, c.y + sy * 0.30f, legZ), new Vector3(c.x + spanX, deckTopY, legZ), 0.055f, CyberSteel, 0.8f, 0.75f, scorch, 0f, MatSteel, floorBaseY);
                }
                else if (b.Prop == BayPropKind.GearCluster && b.Gz == 0)
                {
                    meshData.AddGearWheel(new Vector3(c.x, c.y, legZ - 0.74f), Vector3.back, 1.15f, 0.24f, 10, SteamBrass, SteamIron, scorch, floorBaseY);
                }
            }
            else if (b.Role == BayRole.Roof)
            {
                // Crown spire / slate turret / lattice beacon atop each bridge pylon leg!
                float outerSide = b.Gz == 0 ? -1f : 1f;
                Vector3 crownBase = new Vector3(c.x, c.y - sy * 0.5f, c.z + outerSide * (sz * 0.30f));
                if (isCyber)
                {
                    meshData.AddFrustum(crownBase, 1.25f, 1.15f, 0.45f, 0.45f, sy * 0.95f, CyberSteel, MatSteel, 0.75f, 0.95f, 0.58f, scorch, 0f, floorBaseY);
                    meshData.AddCylinder(crownBase + Vector3.up * (sy * 0.9f), 0.14f, 0.05f, 2.8f, 6, CyberDarkSteel, MatSteel, 0.8f, EmOff, true, 0.9f, 0.6f, scorch, 0f, floorBaseY);
                    meshData.AddBoxAO(crownBase + Vector3.up * (sy * 0.9f + 2.95f), new Vector3(0.32f, 0.32f, 0.32f), new Color(1f, 0.14f, 0.1f), MatSteel, EmBeacon, 0f, 1f, 1f, scorch, 0f, floorBaseY);
                }
                else
                {
                    meshData.AddFrustum(crownBase, 1.38f, 1.32f, 0.25f, 0.25f, sy * 1.15f, SteamSlate, MatSlateRoof, 0.3f, 0.95f, 0.62f, scorch, 1f, floorBaseY);
                    if (b.Gz == 0)
                        meshData.AddChimneyStack(crownBase + new Vector3(0.35f, sy * 0.5f, 0f), 0.28f, 2.4f, SteamIron, SteamBrass, scorch, outSmokePoints, floorBaseY);
                }
            }
        }
    }
}
