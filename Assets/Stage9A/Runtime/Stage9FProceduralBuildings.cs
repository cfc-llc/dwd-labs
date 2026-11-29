using System;
using System.Collections.Generic;
using Dwd.SimCore;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Stage 9F v3: Runtime Cyberpunk 2077 architectural generator (Entropism + Kitsch + Neo-Militarism).
/// Features:
///   - Asymmetrical compound massing (no symmetric wedding cakes)
///   - Real CJK/EN neon signage atlas (32 dark-boxed neon signs on steel brackets)
///   - Externalized infrastructure (multi-bend pipe forests with elbows/flanges, pressure tanks,
///     corrugated rain awnings, catwalk balconies, facade catenary cables, AC clusters, louvers)
///   - District-level overhead inter-building power cables, pipe bridges & street utility poles
///   - 1 static Mesh per building + 1 shared DistrictConnections Mesh; full SimMapGrid footprint stamping.
/// </summary>
public sealed class Stage9FCityDistrict
{
    public enum BuildingArchetype
    {
        EntropismPipeWorks = 0,
        KabukiNeonSlum = 1,
        MegabuildingHBlock = 2,
        NeoMilitaristCitadel = 3,
        KitschMarketArcade = 4,
        BadlandsRelayTower = 5
    }

    public struct BuildingRecord
    {
        public GameObject Go;
        public Mesh Mesh;
        public BuildingArchetype Archetype;
        public Vector3 Center;
        public float HalfW;
        public float HalfD;
        public float Height;
        public float YawDeg;
        public int Floors;
        public int TriangleCount;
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

    // MatCode constants matching Stage8F_Building.shader uv0.x
    const float MatConcrete = 0f;
    const float MatSteel = 1f;
    const float MatCorrugated = 2f;
    const float MatLouver = 3f;
    const float MatWindow = 4f;
    const float MatSignAtlas = 5f;

    // EmCode constants matching Stage8F_Building.shader uv0.y
    const float EmOff = 0f;
    const float EmBeacon = 2f;
    const float EmSignAtlas = 3f;
    const float EmDirectNeon = 4f;

    sealed class FlatMeshBuilder
    {
        readonly List<Vector3> verts = new List<Vector3>(8192);
        readonly List<Vector3> norms = new List<Vector3>(8192);
        readonly List<Color32> cols = new List<Color32>(8192);
        readonly List<Vector4> uvs = new List<Vector4>(8192);
        readonly List<Vector2> uv1s = new List<Vector2>(8192);
        readonly List<int> tris = new List<int>(8192);

        public int TriCount => tris.Count / 3;

        public void Clear()
        {
            verts.Clear(); norms.Clear(); cols.Clear(); uvs.Clear(); uv1s.Clear(); tris.Clear();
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
            Vector2 uvA, Vector2 uvB, Vector2 uvC, Vector2 uvD)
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
            uvs.Add(new Vector4(matCode, emCode, a.y, metallic));
            uvs.Add(new Vector4(matCode, emCode, b.y, metallic));
            uvs.Add(new Vector4(matCode, emCode, c.y, metallic));
            uvs.Add(new Vector4(matCode, emCode, d.y, metallic));
            uv1s.Add(uvA); uv1s.Add(uvB); uv1s.Add(uvC); uv1s.Add(uvD);
            tris.Add(i); tris.Add(i + 1); tris.Add(i + 2);
            tris.Add(i); tris.Add(i + 2); tris.Add(i + 3);
        }

        public void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color col, float matCode = 0f, float emCode = 0f, float metallic = 0f, float ao = 0.92f)
        {
            AddQuadEx(a, b, c, d, col, ao, ao, ao, ao, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
        }

        public void AddTri(Vector3 a, Vector3 b, Vector3 c, Color col, float matCode = 0f, float emCode = 0f, float metallic = 0f, float ao = 0.92f)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            if (n.sqrMagnitude < 1e-10f) return;
            n.Normalize();
            Color32 c32 = PackColorAO(col, ao);
            int i = verts.Count;
            verts.Add(a); verts.Add(b); verts.Add(c);
            norms.Add(n); norms.Add(n); norms.Add(n);
            cols.Add(c32); cols.Add(c32); cols.Add(c32);
            uvs.Add(new Vector4(matCode, emCode, a.y, metallic));
            uvs.Add(new Vector4(matCode, emCode, b.y, metallic));
            uvs.Add(new Vector4(matCode, emCode, c.y, metallic));
            uv1s.Add(Vector2.zero); uv1s.Add(Vector2.zero); uv1s.Add(Vector2.zero);
            tris.Add(i); tris.Add(i + 1); tris.Add(i + 2);
        }

        public void AddBoxAO(Vector3 center, Vector3 size, Color col, float matCode = 0f, float emCode = 0f, float metallic = 0.2f, float aoTop = 0.98f, float aoBot = 0.56f, bool skipBottom = true)
        {
            float hx = size.x * 0.5f, hy = size.y * 0.5f, hz = size.z * 0.5f;
            float x0 = center.x - hx, x1 = center.x + hx;
            float y0 = center.y - hy, y1 = center.y + hy;
            float z0 = center.z - hz, z1 = center.z + hz;

            AddQuadEx(new Vector3(x0, y1, z0), new Vector3(x0, y1, z1), new Vector3(x1, y1, z1), new Vector3(x1, y1, z0),
                col, aoTop, aoTop, aoTop, aoTop, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            if (!skipBottom)
            {
                float bAo = aoBot * 0.72f;
                AddQuadEx(new Vector3(x0, y0, z1), new Vector3(x0, y0, z0), new Vector3(x1, y0, z0), new Vector3(x1, y0, z1),
                    col, bAo, bAo, bAo, bAo, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            }
            // Side faces graded from aoBot (bottom) to aoTop (top)
            AddQuadEx(new Vector3(x1, y0, z1), new Vector3(x1, y1, z1), new Vector3(x0, y1, z1), new Vector3(x0, y0, z1),
                col, aoBot, aoTop, aoTop, aoBot, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            AddQuadEx(new Vector3(x0, y0, z0), new Vector3(x0, y1, z0), new Vector3(x1, y1, z0), new Vector3(x1, y0, z0),
                col, aoBot, aoTop, aoTop, aoBot, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            AddQuadEx(new Vector3(x1, y0, z0), new Vector3(x1, y1, z0), new Vector3(x1, y1, z1), new Vector3(x1, y0, z1),
                col, aoBot, aoTop, aoTop, aoBot, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            AddQuadEx(new Vector3(x0, y0, z1), new Vector3(x0, y1, z1), new Vector3(x0, y1, z0), new Vector3(x0, y0, z0),
                col, aoBot, aoTop, aoTop, aoBot, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
        }

        public void AddFrustum(Vector3 baseCenter, float botW, float botD, float topW, float topD, float height, Color col, float matCode = 0f, float metallic = 0.2f, float aoTop = 0.96f, float aoBot = 0.54f)
        {
            float y0 = baseCenter.y, y1 = baseCenter.y + height;
            float bx0 = baseCenter.x - botW * 0.5f, bx1 = baseCenter.x + botW * 0.5f;
            float bz0 = baseCenter.z - botD * 0.5f, bz1 = baseCenter.z + botD * 0.5f;
            float tx0 = baseCenter.x - topW * 0.5f, tx1 = baseCenter.x + topW * 0.5f;
            float tz0 = baseCenter.z - topD * 0.5f, tz1 = baseCenter.z + topD * 0.5f;

            AddQuadEx(new Vector3(tx0, y1, tz0), new Vector3(tx0, y1, tz1), new Vector3(tx1, y1, tz1), new Vector3(tx1, y1, tz0),
                col, aoTop, aoTop, aoTop, aoTop, matCode, 0f, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            AddQuadEx(new Vector3(bx1, y0, bz1), new Vector3(tx1, y1, tz1), new Vector3(tx0, y1, tz1), new Vector3(bx0, y0, bz1),
                col, aoBot, aoTop, aoTop, aoBot, matCode, 0f, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            AddQuadEx(new Vector3(bx0, y0, bz0), new Vector3(tx0, y1, tz0), new Vector3(tx1, y1, tz0), new Vector3(bx1, y0, bz0),
                col, aoBot, aoTop, aoTop, aoBot, matCode, 0f, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            AddQuadEx(new Vector3(bx1, y0, bz0), new Vector3(tx1, y1, tz0), new Vector3(tx1, y1, tz1), new Vector3(bx1, y0, bz1),
                col, aoBot, aoTop, aoTop, aoBot, matCode, 0f, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            AddQuadEx(new Vector3(bx0, y0, bz1), new Vector3(tx0, y1, tz1), new Vector3(tx0, y1, tz0), new Vector3(bx0, y0, bz0),
                col, aoBot, aoTop, aoTop, aoBot, matCode, 0f, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
        }

        public void AddChamferedBox(Vector3 baseCenter, float w, float d, float height, float chamfer, Color col, float matCode = 1f, float emCode = 0f, float metallic = 0.4f, float aoTop = 0.96f, float aoBot = 0.60f)
        {
            float hx = w * 0.5f, hz = d * 0.5f;
            float c = Mathf.Min(chamfer, Mathf.Min(hx, hz) * 0.45f);
            float y0 = baseCenter.y, y1 = baseCenter.y + height;
            Vector2[] pts =
            {
                new Vector2( hx - c,  hz),
                new Vector2( hx,      hz - c),
                new Vector2( hx,     -hz + c),
                new Vector2( hx - c, -hz),
                new Vector2(-hx + c, -hz),
                new Vector2(-hx,     -hz + c),
                new Vector2(-hx,      hz - c),
                new Vector2(-hx + c,  hz),
            };
            Vector3 topC = new Vector3(baseCenter.x, y1, baseCenter.z);
            for (int i = 0; i < 8; i++)
            {
                Vector2 p0 = pts[i];
                Vector2 p1 = pts[(i + 1) % 8];
                Vector3 b0 = new Vector3(baseCenter.x + p0.x, y0, baseCenter.z + p0.y);
                Vector3 b1 = new Vector3(baseCenter.x + p1.x, y0, baseCenter.z + p1.y);
                Vector3 t0 = new Vector3(baseCenter.x + p0.x, y1, baseCenter.z + p0.y);
                Vector3 t1 = new Vector3(baseCenter.x + p1.x, y1, baseCenter.z + p1.y);
                AddQuadEx(b0, t0, t1, b1, col, aoBot, aoTop, aoTop, aoBot, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
                AddTri(topC, t0, t1, col, matCode, emCode, metallic, aoTop);
            }
        }

        public void AddCylinder(Vector3 baseCenter, float radiusBottom, float radiusTop, float height, int segs, Color col, float matCode = 1f, float metallic = 0.55f, float emCode = 0f, bool capTop = true, float aoTop = 0.96f, float aoBot = 0.58f)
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
                AddQuadEx(b1, t1, t0, b0, col, aoBot, aoTop, aoTop, aoBot, matCode, emCode, metallic, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
                if (capTop && radiusTop > 0.01f)
                    AddTri(topCenter, t1, t0, col, matCode, emCode, metallic, aoTop);
            }
        }

        public void AddStrut(Vector3 p0, Vector3 p1, float radius, Color col, float metallic = 0.65f, float ao = 0.68f)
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
                AddQuad(r0[i], r1[i], r1[ni], r0[ni], col, MatSteel, EmOff, metallic, ao);
            }
        }

        public void AddTubeRing(Vector3 center, Vector3 tangent, float radius, int segs, Vector3[] outRing)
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

        /// <summary>
        /// Continuous industrial pipe along arbitrary 3D waypoints with elbow rings & bolted flanges.
        /// </summary>
        public void AddPipePath(Vector3[] pts, float radius, int segs, Color col, Color flangeCol, float metallic = 0.68f, bool addFlanges = true)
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
                    dir = (d0 + d1);
                    dir = dir.sqrMagnitude > 1e-4f ? dir.normalized : d0;
                }
                rings[p] = new Vector3[segs];
                AddTubeRing(pts[p], dir, radius, segs, rings[p]);
            }

            for (int p = 0; p < pts.Length - 1; p++)
            {
                for (int i = 0; i < segs; i++)
                {
                    int ni = (i + 1) % segs;
                    AddQuad(rings[p][i], rings[p + 1][i], rings[p + 1][ni], rings[p][ni], col, MatSteel, EmOff, metallic, 0.72f);
                }

                // Mid-span bolted flanges every ~4m on long straight sections
                if (addFlanges)
                {
                    float segLen = Vector3.Distance(pts[p], pts[p + 1]);
                    if (segLen > 3.6f)
                    {
                        Vector3 d = (pts[p + 1] - pts[p]) / segLen;
                        int flangeCount = Mathf.Min(3, Mathf.FloorToInt(segLen / 4.2f));
                        for (int fc = 1; fc <= flangeCount; fc++)
                        {
                            float t = fc / (float)(flangeCount + 1);
                            Vector3 fcPos = Vector3.Lerp(pts[p], pts[p + 1], t);
                            AddTubeRing(fcPos - d * 0.08f, d, radius * 1.34f, segs, ringA);
                            AddTubeRing(fcPos + d * 0.08f, d, radius * 1.34f, segs, ringB);
                            for (int i = 0; i < segs; i++)
                            {
                                int ni = (i + 1) % segs;
                                AddQuad(ringA[i], ringB[i], ringB[ni], ringA[ni], flangeCol, MatSteel, EmOff, 0.8f, 0.55f);
                            }
                        }
                    }
                }
            }

            // Elbow flange collars
            if (addFlanges && pts.Length > 2)
            {
                for (int p = 1; p < pts.Length - 1; p++)
                {
                    Vector3 d = (pts[p] - pts[p - 1]).normalized;
                    AddTubeRing(pts[p] - d * 0.10f, d, radius * 1.36f, segs, ringA);
                    AddTubeRing(pts[p] + d * 0.10f, d, radius * 1.36f, segs, ringB);
                    for (int i = 0; i < segs; i++)
                    {
                        int ni = (i + 1) % segs;
                        AddQuad(ringA[i], ringB[i], ringB[ni], ringA[ni], flangeCol, MatSteel, EmOff, 0.8f, 0.55f);
                    }
                }
            }
        }

        /// <summary>
        /// 3D parabolic sagging catenary power/data cable (3-sided prism, 36 tris per cable).
        /// </summary>
        public void AddCatenaryCable(Vector3 p0, Vector3 p1, float sag, float radius, int segs, Color col)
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
                Vector3 dir = (pNext - pPrev);
                dir = dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.forward;

                rings[s] = new Vector3[sides];
                AddTubeRing(pos, dir, radius, sides, rings[s]);
            }

            for (int s = 0; s < segs; s++)
            {
                for (int i = 0; i < sides; i++)
                {
                    int ni = (i + 1) % sides;
                    AddQuad(rings[s][i], rings[s + 1][i], rings[s + 1][ni], rings[s][ni], col, MatSteel, EmOff, 0.25f, 0.45f);
                }
            }
        }

        /// <summary>
        /// Dark-boxed real-typography Cyberpunk neon sign panel from Stage9F_CyberSigns.png atlas.
        /// CRITICAL UV MATH: rightDir = Cross(faceNormal, Vector3.up).normalized ensures upright, non-mirrored CJK/EN text.
        /// </summary>
        public void AddSignPanel(
            Vector3 center,
            Vector3 faceNormal,
            float width,
            float height,
            bool isVertical,
            int atlasIdx,
            Color frameSteel,
            bool doubleSided,
            bool withWallBrackets,
            Vector3 wallDir)
        {
            Vector3 n = faceNormal.normalized;
            Vector3 rightDir = Vector3.Cross(n, Vector3.up).normalized;
            Vector3 up = Vector3.up;

            // Compute exact cell UV rect in 2048x2048 atlas (Unity V=0 bottom, V=1 top)
            atlasIdx = Mathf.Abs(atlasIdx) % 16;
            float u0, u1, v0, v1;
            const float padU = 0.002f;
            const float padV = 0.002f;
            if (isVertical)
            {
                int col = atlasIdx % 8;
                int row = atlasIdx / 8; // 0 or 1 in top half (V = 0.5..1.0)
                u0 = col / 8f + padU;
                u1 = (col + 1) / 8f - padU;
                v1 = 1f - row * 0.25f - padV;
                v0 = v1 - 0.25f + padV * 2f;
            }
            else
            {
                int col = atlasIdx % 4;
                int row = atlasIdx / 4; // 0..3 in bottom half (V = 0.0..0.5)
                u0 = col / 4f + padU;
                u1 = (col + 1) / 4f - padU;
                v1 = 0.5f - row * 0.125f - padV;
                v0 = v1 - 0.125f + padV * 2f;
            }

            float hw = width * 0.5f;
            float hh = height * 0.5f;
            float boxHalfDepth = 0.13f;

            // Steel mounting brackets connecting signbox to wall
            if (withWallBrackets)
            {
                Vector3 wNorm = wallDir.normalized;
                float armLen = 0.72f;
                AddStrut(center + up * (hh * 0.65f), center + up * (hh * 0.65f) + wNorm * armLen, 0.07f, frameSteel, 0.75f, 0.55f);
                AddStrut(center - up * (hh * 0.65f), center - up * (hh * 0.65f) + wNorm * armLen, 0.07f, frameSteel, 0.75f, 0.55f);
                // Diagonal brace strut
                AddStrut(center - up * (hh * 0.25f), center + up * (hh * 0.45f) + wNorm * armLen, 0.055f, frameSteel, 0.75f, 0.55f);
            }

            // Dark metallic 3D sign housing box aligned to (rightDir, up, n)
            Vector3 fBL = center + n * boxHalfDepth - rightDir * (hw + 0.06f) - up * (hh + 0.06f);
            Vector3 fBR = center + n * boxHalfDepth + rightDir * (hw + 0.06f) - up * (hh + 0.06f);
            Vector3 fTR = center + n * boxHalfDepth + rightDir * (hw + 0.06f) + up * (hh + 0.06f);
            Vector3 fTL = center + n * boxHalfDepth - rightDir * (hw + 0.06f) + up * (hh + 0.06f);

            Vector3 bBL = center - n * boxHalfDepth - rightDir * (hw + 0.06f) - up * (hh + 0.06f);
            Vector3 bBR = center - n * boxHalfDepth + rightDir * (hw + 0.06f) - up * (hh + 0.06f);
            Vector3 bTR = center - n * boxHalfDepth + rightDir * (hw + 0.06f) + up * (hh + 0.06f);
            Vector3 bTL = center - n * boxHalfDepth - rightDir * (hw + 0.06f) + up * (hh + 0.06f);

            // Top, Bottom, Left, Right frame rims + back cover
            AddQuad(bTL, bTR, fTR, fTL, frameSteel, MatSteel, EmOff, 0.7f, 0.90f);
            AddQuad(fBL, fBR, bBR, bBL, frameSteel, MatSteel, EmOff, 0.7f, 0.42f);
            AddQuad(bBL, bTL, fTL, fBL, frameSteel, MatSteel, EmOff, 0.7f, 0.65f);
            AddQuad(fBR, fTR, bTR, bBR, frameSteel, MatSteel, EmOff, 0.7f, 0.65f);
            AddQuad(bBR, bTR, bTL, bBL, frameSteel, MatSteel, EmOff, 0.7f, 0.55f);
            AddQuad(fBL, fTL, fTR, fBR, frameSteel, MatSteel, EmOff, 0.7f, 0.55f);

            // Front glowing sign face
            Vector3 pC = center + n * (boxHalfDepth + 0.018f);
            Vector3 pBL = pC - rightDir * hw - up * hh;
            Vector3 pTL = pC - rightDir * hw + up * hh;
            Vector3 pTR = pC + rightDir * hw + up * hh;
            Vector3 pBR = pC + rightDir * hw - up * hh;
            AddQuadEx(pBL, pTL, pTR, pBR, Color.white, 1f, 1f, 1f, 1f, MatSignAtlas, EmSignAtlas, 0f,
                new Vector2(u0, v0), new Vector2(u0, v1), new Vector2(u1, v1), new Vector2(u1, v0));

            // Back glowing sign face (for projecting blade signs, flipped rightDir so both sides read left-to-right!)
            if (doubleSided)
            {
                Vector3 bn = -n;
                Vector3 br = -rightDir;
                Vector3 qC = center + bn * (boxHalfDepth + 0.018f);
                Vector3 qBL = qC - br * hw - up * hh;
                Vector3 qTL = qC - br * hw + up * hh;
                Vector3 qTR = qC + br * hw + up * hh;
                Vector3 qBR = qC + br * hw - up * hh;
                AddQuadEx(qBL, qTL, qTR, qBR, Color.white, 1f, 1f, 1f, 1f, MatSignAtlas, EmSignAtlas, 0f,
                    new Vector2(u0, v0), new Vector2(u0, v1), new Vector2(u1, v1), new Vector2(u1, v0));
            }
        }

        /// <summary>
        /// Sloped corrugated sheet-metal street awning with steel underside beams and wall tie-rods.
        /// </summary>
        public void AddSlopedAwning(Vector3 wallTopPos, Vector3 faceNormal, float width, float depth, float drop, Color corrCol, Color steelCol)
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

            // Corrugated top sheet + shadowed underside
            AddQuadEx(inL, inR, outR, outL, corrCol, 0.90f, 0.90f, 0.95f, 0.95f, MatCorrugated, EmOff, 0.45f, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            AddQuadEx(bOutL, bOutR, bInR, bInL, steelCol, 0.45f, 0.45f, 0.32f, 0.32f, MatSteel, EmOff, 0.6f, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            // Front fascia lip
            AddQuad(bOutL, outL, outR, bOutR, steelCol, MatSteel, EmOff, 0.65f, 0.72f);
            // Side fascia caps
            AddQuad(bInL, inL, outL, bOutL, steelCol, MatSteel, EmOff, 0.65f, 0.68f);
            AddQuad(bOutR, outR, inR, bInR, steelCol, MatSteel, EmOff, 0.65f, 0.68f);

            // Diagonal steel tension tie-rods anchored up to facade
            int ties = width > 5.0f ? 3 : 2;
            for (int i = 0; i < ties; i++)
            {
                float x = (ties == 1) ? 0f : Mathf.Lerp(-hw * 0.78f, hw * 0.78f, i / (float)(ties - 1));
                Vector3 aOut = wallTopPos + r * x + n * (depth * 0.85f) - Vector3.up * (drop * 0.85f);
                Vector3 aWall = wallTopPos + r * x + Vector3.up * 1.35f;
                AddStrut(aOut, aWall, 0.045f, steelCol, 0.75f, 0.65f);
            }
        }

        /// <summary>
        /// Exterior steel catwalk balcony with underside I-beam brackets & guardrails.
        /// </summary>
        public void AddCatwalkBalcony(Vector3 wallPos, Vector3 faceNormal, float width, float depth, Color steelCol, Color accentCol)
        {
            Vector3 n = faceNormal.normalized;
            Vector3 r = Vector3.Cross(n, Vector3.up).normalized;
            Vector3 deckCenter = wallPos + n * (depth * 0.5f);
            Vector3 deckSize = new Vector3(
                Mathf.Abs(r.x) * width + Mathf.Abs(n.x) * depth,
                0.20f,
                Mathf.Abs(r.z) * width + Mathf.Abs(n.z) * depth);
            AddBoxAO(deckCenter, deckSize, steelCol, MatSteel, EmOff, 0.7f, 0.90f, 0.36f, skipBottom: false);

            // Underside angled steel brackets
            float hw = width * 0.5f;
            int brackets = width > 5.2f ? 3 : 2;
            for (int i = 0; i < brackets; i++)
            {
                float x = Mathf.Lerp(-hw * 0.8f, hw * 0.8f, i / (float)(brackets - 1));
                AddStrut(wallPos + r * x - Vector3.up * 1.1f, wallPos + r * x + n * (depth * 0.9f) - Vector3.up * 0.1f, 0.075f, steelCol, 0.7f, 0.45f);
            }

            // Railing posts + top/mid rails along front & sides
            float railH = 0.98f;
            int posts = Mathf.Max(3, Mathf.FloorToInt(width / 1.8f) + 1);
            for (int i = 0; i < posts; i++)
            {
                float x = Mathf.Lerp(-hw + 0.08f, hw - 0.08f, i / (float)(posts - 1));
                Vector3 pBase = wallPos + r * x + n * (depth - 0.08f);
                AddStrut(pBase, pBase + Vector3.up * railH, 0.042f, steelCol, 0.7f, 0.75f);
            }
            Vector3 fL = wallPos - r * (hw - 0.08f) + n * (depth - 0.08f);
            Vector3 fR = wallPos + r * (hw - 0.08f) + n * (depth - 0.08f);
            Vector3 bL = wallPos - r * (hw - 0.08f);
            Vector3 bR = wallPos + r * (hw - 0.08f);
            // Front rails
            AddStrut(fL + Vector3.up * railH, fR + Vector3.up * railH, 0.045f, accentCol, 0.6f, 0.85f);
            AddStrut(fL + Vector3.up * (railH * 0.52f), fR + Vector3.up * (railH * 0.52f), 0.032f, steelCol, 0.7f, 0.75f);
            // Side rails
            AddStrut(bL + Vector3.up * railH, fL + Vector3.up * railH, 0.045f, accentCol, 0.6f, 0.85f);
            AddStrut(bR + Vector3.up * railH, fR + Vector3.up * railH, 0.045f, accentCol, 0.6f, 0.85f);
        }

        /// <summary>
        /// Recessed armored slit window with slanted metal rain-hood and optional AC unit beneath.
        /// </summary>
        public void AddSlitWindowWithHood(
            Vector3 wallCenter,
            Vector3 faceNormal,
            Vector3 rightDir,
            float winW,
            float winH,
            Color frameCol,
            Color glassCol,
            float litSeed,
            bool addRainHood,
            bool addACBelow,
            Color acCol)
        {
            Vector3 up = Vector3.up;
            float hw = winW * 0.5f, hh = winH * 0.5f;
            float ft = 0.09f;
            Vector3 cIn = wallCenter + faceNormal * 0.04f;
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

            AddQuad(iBL, iTL, iTR, iBR, glassCol, MatWindow, litSeed, 0.25f, 0.92f);
            // Deeply shadowed inner jambs (crevice AO!)
            AddQuadEx(fTL, iTL, iTR, fTR, frameCol, 0.65f, 0.30f, 0.30f, 0.65f, MatSteel, EmOff, 0.45f, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            AddQuadEx(iBL, fBL, fBR, iBR, frameCol, 0.35f, 0.72f, 0.72f, 0.35f, MatSteel, EmOff, 0.45f, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            AddQuadEx(fBL, fTL, iTL, iBL, frameCol, 0.65f, 0.65f, 0.32f, 0.32f, MatSteel, EmOff, 0.45f, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            AddQuadEx(iBR, iTR, fTR, fBR, frameCol, 0.32f, 0.32f, 0.65f, 0.65f, MatSteel, EmOff, 0.45f, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);

            AddQuad(oTL, fTL, fTR, oTR, frameCol, MatSteel, EmOff, 0.5f, 0.85f);
            AddQuad(fBL, oBL, oBR, fBR, frameCol, MatSteel, EmOff, 0.5f, 0.55f);
            AddQuad(oBL, oTL, fTL, fBL, frameCol, MatSteel, EmOff, 0.5f, 0.72f);
            AddQuad(fBR, fTR, oTR, oBR, frameCol, MatSteel, EmOff, 0.5f, 0.72f);

            // Slanted metal sun/acid-rain visor hood over window
            if (addRainHood)
            {
                Vector3 hInL = cOut - rightDir * (hw + 0.14f) + up * (hh + 0.16f);
                Vector3 hInR = cOut + rightDir * (hw + 0.14f) + up * (hh + 0.16f);
                Vector3 hOutL = hInL + faceNormal * 0.46f - up * 0.16f;
                Vector3 hOutR = hInR + faceNormal * 0.46f - up * 0.16f;
                AddQuad(hInL, hInR, hOutR, hOutL, frameCol, MatCorrugated, EmOff, 0.5f, 0.90f);
                AddQuad(hOutL, hOutR, hInR, hInL, frameCol, MatSteel, EmOff, 0.5f, 0.35f);
            }

            if (addACBelow)
            {
                Vector3 acPos = wallCenter + faceNormal * 0.30f + rightDir * (hw * 0.45f) - up * (hh + 0.44f);
                Vector3 acSize = new Vector3(
                    Mathf.Abs(rightDir.x) * 0.76f + Mathf.Abs(faceNormal.x) * 0.46f,
                    0.50f,
                    Mathf.Abs(rightDir.z) * 0.76f + Mathf.Abs(faceNormal.z) * 0.46f);
                AddBoxAO(acPos, acSize, acCol, MatLouver, EmOff, 0.45f, 0.88f, 0.42f, skipBottom: false);
            }
        }

        public void AddExteriorLadder(Vector3 wallPos, Vector3 faceNormal, float height, Color steelCol)
        {
            Vector3 n = faceNormal.normalized;
            Vector3 r = Vector3.Cross(n, Vector3.up).normalized;
            Vector3 cL = wallPos + n * 0.24f - r * 0.24f;
            Vector3 cR = wallPos + n * 0.24f + r * 0.24f;
            AddStrut(cL, cL + Vector3.up * height, 0.036f, steelCol, 0.75f, 0.70f);
            AddStrut(cR, cR + Vector3.up * height, 0.036f, steelCol, 0.75f, 0.70f);
            for (float y = 0.45f; y < height - 0.15f; y += 0.55f)
            {
                AddStrut(cL + Vector3.up * y, cR + Vector3.up * y, 0.025f, steelCol, 0.75f, 0.70f);
            }
        }

        public Mesh Bake(string name)
        {
            var m = new Mesh { name = name };
            if (verts.Count > 65000) m.indexFormat = IndexFormat.UInt32;
            m.SetVertices(verts);
            m.SetNormals(norms);
            m.SetColors(cols);
            m.SetUVs(0, uvs);
            m.SetUVs(1, uv1s);
            m.SetTriangles(tris, 0, true);
            m.RecalculateBounds();
            return m;
        }
    }

    // Calibrated Moody Linear PBR Palettes matching Night City / J's Reference Image
    static readonly Color[] HullPalettes =
    {
        new Color(0.11f, 0.13f, 0.16f), // dark blue-charcoal concrete
        new Color(0.14f, 0.15f, 0.17f), // weathered gunmetal concrete
        new Color(0.12f, 0.15f, 0.18f), // deep industrial slate
        new Color(0.17f, 0.17f, 0.16f), // brutalist damp concrete
        new Color(0.16f, 0.13f, 0.12f), // oxidized dark iron concrete
        new Color(0.08f, 0.09f, 0.11f), // obsidian corpo composite
    };

    static readonly Color[] SteelTrimPalettes =
    {
        new Color(0.07f, 0.08f, 0.09f), // dark oil-stained iron
        new Color(0.20f, 0.22f, 0.25f), // weathered titanium steel
        new Color(0.26f, 0.14f, 0.09f), // rusted corrugated iron
        new Color(0.11f, 0.18f, 0.20f), // oxidized industrial teal
    };

    static readonly Color[] AccentPalettes =
    {
        new Color(0.42f, 0.21f, 0.07f), // hazard rust-amber
        new Color(0.34f, 0.09f, 0.12f), // syndicate dark crimson
        new Color(0.28f, 0.17f, 0.11f), // weathered industrial copper
        new Color(0.15f, 0.30f, 0.34f), // dark cyber teal plate
    };

    static readonly Color[] DirectNeonColors =
    {
        new Color(0.08f, 0.86f, 1.00f), // electric cyan
        new Color(1.00f, 0.14f, 0.62f), // hot magenta
        new Color(1.00f, 0.55f, 0.08f), // cyber amber
        new Color(0.14f, 0.96f, 0.56f), // acid mint green
    };

    // Atlas indices grouped by district tone (matching Stage9F_CyberSigns.png)
    static readonly int[] VertMarketSigns = { 0, 1, 2, 4, 5, 6, 9, 10, 11, 14, 15 };
    static readonly int[] VertIndSigns = { 3, 6, 7, 8, 12, 13 };
    static readonly int[] HorizMarketSigns = { 0, 1, 2, 3, 4, 8, 11, 12, 13, 15 };
    static readonly int[] HorizIndSigns = { 5, 6, 7, 9, 13, 14 };
    static readonly int[] HorizCorpoSigns = { 4, 5, 7, 9, 10, 14 };

    readonly List<BuildingRecord> buildings = new List<BuildingRecord>(256);
    readonly FlatMeshBuilder builder = new FlatMeshBuilder();
    readonly FlatMeshBuilder districtConnBuilder = new FlatMeshBuilder();
    GameObject districtRoot;
    GameObject connectionsGo;
    Mesh connectionsMesh;
    Material sharedMaterial;

    public bool IsActive => buildings.Count > 0;
    public int BuildingCount => buildings.Count;
    public int TargetCount { get; private set; } = 48;
    public uint CurrentSeed { get; private set; }
    public int TotalTriangles { get; private set; }
    public IReadOnlyList<BuildingRecord> Buildings => buildings;

    Material GetOrCreateMaterial()
    {
        if (sharedMaterial != null) return sharedMaterial;
        Shader sh = Resources.Load<Shader>("Stage8F_Building")
            ?? Shader.Find("Stage8F/Building")
            ?? Shader.Find("Universal Render Pipeline/Lit");
        sharedMaterial = new Material(sh) { name = "Mat_Stage8F_Building_Cyberpunk", enableInstancing = true };

        Texture2D signTex = Resources.Load<Texture2D>("Stage9F_CyberSigns");
        if (signTex != null)
        {
            signTex.anisoLevel = 8;
            signTex.filterMode = FilterMode.Trilinear;
            signTex.wrapMode = TextureWrapMode.Clamp;
            sharedMaterial.SetTexture("_SignAtlas", signTex);
        }
        return sharedMaterial;
    }

    public void Clear(SimMapGrid grid = null, byte[] cleanGridSnapshot = null)
    {
        for (int i = 0; i < buildings.Count; i++)
        {
            if (buildings[i].Mesh != null) UnityEngine.Object.Destroy(buildings[i].Mesh);
            if (buildings[i].Go != null) UnityEngine.Object.Destroy(buildings[i].Go);
        }
        buildings.Clear();

        if (connectionsMesh != null)
        {
            UnityEngine.Object.Destroy(connectionsMesh);
            connectionsMesh = null;
        }
        if (connectionsGo != null)
        {
            UnityEngine.Object.Destroy(connectionsGo);
            connectionsGo = null;
        }

        TotalTriangles = 0;

        if (grid != null)
        {
            grid.HasBuildings = false;
            if (cleanGridSnapshot != null && cleanGridSnapshot.Length == grid.StaticFlags.Length)
                Array.Copy(cleanGridSnapshot, grid.StaticFlags, cleanGridSnapshot.Length);
        }
    }

    static bool IsPointInExcludedZones(Vector2 wp, float rectPad, float unitClearRadius, IReadOnlyList<Rect> rects, IReadOnlyList<Vector2> unitPts)
    {
        if (rects != null)
        {
            for (int i = 0; i < rects.Count; i++)
            {
                Rect r = rects[i];
                if (wp.x >= r.xMin - rectPad && wp.x <= r.xMax + rectPad && wp.y >= r.yMin - rectPad && wp.y <= r.yMax + rectPad)
                    return true;
            }
        }
        if (unitPts != null)
        {
            float rSq = unitClearRadius * unitClearRadius;
            for (int i = 0; i < unitPts.Count; i++)
            {
                Vector2 u = unitPts[i];
                float dx = wp.x - u.x;
                float dz = wp.y - u.y;
                if (dx * dx + dz * dz < rSq) return true;
            }
        }
        return false;
    }

    struct DistrictHub
    {
        public Vector2 Center;
        public float AngleDeg;
        public int Profile; // 0=Downtown, 1=Kabuki/Kitsch, 2=Industrial, 3=OuterSprawl
    }

    struct OrganicLot
    {
        public Vector2 Pos;
        public float MaxW;
        public float MaxD;
        public float Yaw;
        public BuildingArchetype Arch;
        public float SortScore;
    }

    static bool IsLotTerrainAndZoneValid(
        Vector2 wp,
        float halfRad,
        float minBoundX,
        float maxBoundX,
        float minBoundZ,
        float maxBoundZ,
        Func<float, float, float> sampleTerrainY,
        SimMapGrid grid,
        IReadOnlyList<Rect> excludedZoneRects,
        IReadOnlyList<Vector2> excludedUnitPoints)
    {
        if (wp.x < minBoundX || wp.x > maxBoundX || wp.y < minBoundZ || wp.y > maxBoundZ) return false;
        if (Vector2.Distance(wp, new Vector2(-11.0f, -6.7f)) < 43.5f) return false;
        if (Vector2.Distance(wp, new Vector2(2.0f, -50.0f)) < 21.0f) return false;
        if (Vector2.Distance(wp, new Vector2(-14.0f, -34.0f)) < 14.0f) return false;

        if (grid != null)
        {
            int cx = grid.WorldToCellX(Fix32.FromMilli((int)(wp.x * 1000f)));
            int cz = grid.WorldToCellZ(Fix32.FromMilli((int)(wp.y * 1000f)));
            if (!grid.InBounds(cx, cz) || grid.IsRawStaticBlocked(cx, cz) || (grid.StaticFlags[cz * grid.Width + cx] & SimMapGrid.FlagForest) != 0) return false;
            for (int ox = -4; ox <= 4; ox += 4)
            {
                for (int oz = -4; oz <= 4; oz += 4)
                {
                    int tx = cx + ox, tz = cz + oz;
                    if (!grid.InBounds(tx, tz) || grid.IsRawStaticBlocked(tx, tz) || (grid.StaticFlags[tz * grid.Width + tx] & SimMapGrid.FlagForest) != 0)
                        return false;
                }
            }
        }

        for (int rx = -1; rx <= 1; rx++)
        {
            for (int rz = -1; rz <= 1; rz++)
            {
                Stage9ARtsBootstrap.SampleGroundSurface(wp.x + rx * 6.8f, wp.y + rz * 6.8f, out _, out _, out bool isRoad);
                if (isRoad) return false;
            }
        }

        float y0 = sampleTerrainY(wp.x, wp.y);
        if (y0 > 10.5f || y0 < -1.1f) return false;
        float yX = sampleTerrainY(wp.x + 5f, wp.y);
        float yZ = sampleTerrainY(wp.x, wp.y + 5f);
        if (Mathf.Abs(yX - y0) > 2.2f || Mathf.Abs(yZ - y0) > 2.2f) return false;

        if (IsPointInExcludedZones(wp, halfRad + 2.0f, halfRad + 7.5f, excludedZoneRects, excludedUnitPoints)) return false;
        return true;
    }

    static BuildingArchetype PickArchetypeForHub(int profile, ref DetRng rng, float normDist)
    {
        float r = rng.NextF();
        if (profile == 0 || normDist < 0.30f) // Downtown Core
        {
            if (r < 0.32f) return BuildingArchetype.MegabuildingHBlock;
            if (r < 0.58f) return BuildingArchetype.NeoMilitaristCitadel;
            if (r < 0.80f) return BuildingArchetype.KabukiNeonSlum;
            if (r < 0.92f) return BuildingArchetype.KitschMarketArcade;
            return BuildingArchetype.EntropismPipeWorks;
        }
        if (profile == 1) // Kabuki Slum & Night Market
        {
            if (r < 0.42f) return BuildingArchetype.KabukiNeonSlum;
            if (r < 0.72f) return BuildingArchetype.KitschMarketArcade;
            if (r < 0.88f) return BuildingArchetype.MegabuildingHBlock;
            return BuildingArchetype.EntropismPipeWorks;
        }
        if (profile == 2) // Eastern Pipeworks Industrial Yard
        {
            if (r < 0.40f) return BuildingArchetype.EntropismPipeWorks;
            if (r < 0.68f) return BuildingArchetype.BadlandsRelayTower;
            if (r < 0.84f) return BuildingArchetype.KitschMarketArcade;
            return BuildingArchetype.KabukiNeonSlum;
        }
        // Outer Sprawl mixed
        if (r < 0.26f) return BuildingArchetype.EntropismPipeWorks;
        if (r < 0.50f) return BuildingArchetype.KabukiNeonSlum;
        if (r < 0.70f) return BuildingArchetype.KitschMarketArcade;
        if (r < 0.86f) return BuildingArchetype.BadlandsRelayTower;
        return BuildingArchetype.MegabuildingHBlock;
    }

    static void PickFootprintForArchetype(BuildingArchetype arch, ref DetRng rng, out float maxW, out float maxD)
    {
        switch (arch)
        {
            case BuildingArchetype.MegabuildingHBlock:
                maxW = rng.Range(12.2f, 16.0f);
                maxD = rng.Range(9.4f, 12.6f);
                break;
            case BuildingArchetype.NeoMilitaristCitadel:
                maxW = rng.Range(10.4f, 13.8f);
                maxD = rng.Range(10.2f, 13.6f);
                break;
            case BuildingArchetype.KitschMarketArcade:
                maxW = rng.Range(12.2f, 15.6f);
                maxD = rng.Range(8.0f, 10.4f);
                break;
            case BuildingArchetype.KabukiNeonSlum:
                maxW = rng.Range(7.8f, 11.4f);
                maxD = rng.Range(7.6f, 10.4f);
                break;
            case BuildingArchetype.EntropismPipeWorks:
                maxW = rng.Range(10.4f, 13.8f);
                maxD = rng.Range(9.0f, 11.8f);
                break;
            default: // BadlandsRelayTower
                maxW = rng.Range(8.4f, 11.4f);
                maxD = rng.Range(8.0f, 10.4f);
                break;
        }
    }

    public void BuildDistrict(
        uint seed,
        int targetCount,
        Func<float, float, float> sampleTerrainY,
        SimMapGrid grid = null,
        byte[] cleanGridSnapshot = null,
        Transform parent = null,
        IReadOnlyList<Rect> excludedZoneRects = null,
        IReadOnlyList<Vector2> excludedUnitPoints = null)
    {
        Clear(grid, cleanGridSnapshot);
        CurrentSeed = seed;
        TargetCount = Mathf.Clamp(targetCount, 8, 300);

        if (districtRoot == null)
        {
            districtRoot = new GameObject("Stage9F_CyberpunkCity");
            if (parent != null) districtRoot.transform.SetParent(parent, false);
        }

        var mat = GetOrCreateMaterial();
        var rng = new DetRng(seed);

        float minBoundX = -160f, maxBoundX = 340f, minBoundZ = -200f, maxBoundZ = 200f;
        if (grid != null)
        {
            float ox = grid.OriginX.Raw / 65536f;
            float oz = grid.OriginZ.Raw / 65536f;
            float cs = grid.CellSize.Raw / 65536f;
            minBoundX = ox + 14f;
            maxBoundX = ox + grid.Width * cs - 14f;
            minBoundZ = oz + 14f;
            maxBoundZ = oz + grid.Height * cs - 14f;
        }
        minBoundX = Mathf.Max(minBoundX, 38f);

        // ---------------------------------------------------------------------
        // 1) Curved Seed-Driven Boulevards (A, B, C) & 3 Open Urban Plazas (Anti-Grid Backbone)
        // ---------------------------------------------------------------------
        float slopeA = rng.Range(-0.24f, -0.04f);
        float ampA = rng.Range(16f, 28f);
        float freqA = rng.Range(0.017f, 0.026f);
        float phaseA = rng.Range(0f, 6.283f);

        float xCross = rng.Range(148f, 192f);
        float slopeB = rng.Range(-0.30f, 0.30f);
        float ampB = rng.Range(12f, 22f);
        float phaseB = rng.Range(0f, 6.283f);

        float slopeC = rng.Range(-0.10f, 0.12f);
        float ampC = rng.Range(10f, 18f);
        float phaseC = rng.Range(0f, 6.283f);

        float EvalZBoulevardA(float x, out float dzdx)
        {
            float dx = x - 46f;
            dzdx = slopeA + ampA * freqA * Mathf.Cos(dx * freqA + phaseA);
            return -26f + slopeA * dx + ampA * Mathf.Sin(dx * freqA + phaseA);
        }

        float EvalXBoulevardB(float z, out float dxdy)
        {
            float dz = z + 60f;
            dxdy = slopeB + ampB * 0.021f * Mathf.Cos(dz * 0.021f + phaseB);
            return xCross + slopeB * dz + ampB * Mathf.Sin(dz * 0.021f + phaseB);
        }

        float EvalZBoulevardC(float x, out float dzdx)
        {
            float dx = x - 38f;
            dzdx = slopeC + ampC * 0.019f * Mathf.Cos(dx * 0.019f + phaseC);
            return -114f + slopeC * dx + ampC * Mathf.Sin(dx * 0.019f + phaseC);
        }

        float zIntersect = EvalZBoulevardA(xCross, out _);
        Vector2[] plazaCenters =
        {
            new Vector2(xCross, zIntersect),
            new Vector2(rng.Range(98f, 130f), rng.Range(-132f, -94f)),
            new Vector2(rng.Range(222f, 264f), rng.Range(-88f, -34f)),
        };
        float[] plazaRadii = { 21f, 17f, 17f };

        bool HitsBoulevardOrPlaza(Vector2 wp, float halfRad)
        {
            if (wp.x >= 34f)
            {
                float zA = EvalZBoulevardA(wp.x, out float dzdx);
                float perpDistA = Mathf.Abs(wp.y - zA) / Mathf.Sqrt(1f + dzdx * dzdx);
                if (perpDistA < 13.0f + halfRad) return true;

                float zC = EvalZBoulevardC(wp.x, out float dzdxC);
                float perpDistC = Mathf.Abs(wp.y - zC) / Mathf.Sqrt(1f + dzdxC * dzdxC);
                if (perpDistC < 11.5f + halfRad) return true;
            }
            float xB = EvalXBoulevardB(wp.y, out float dxdy);
            float perpDistB = Mathf.Abs(wp.x - xB) / Mathf.Sqrt(1f + dxdy * dxdy);
            if (perpDistB < 12.0f + halfRad) return true;

            for (int p = 0; p < plazaCenters.Length; p++)
            {
                float rLim = plazaRadii[p] + halfRad;
                if ((wp - plazaCenters[p]).sqrMagnitude < rLim * rLim) return true;
            }
            return false;
        }

        // ---------------------------------------------------------------------
        // 2) 4 Differently Rotated Sub-District Hubs
        // ---------------------------------------------------------------------
        float d0Ang = rng.Range(-28f, 28f);
        DistrictHub[] hubs =
        {
            new DistrictHub { Center = new Vector2(xCross + rng.Range(-14f, 14f), zIntersect + rng.Range(-14f, 14f)), AngleDeg = d0Ang, Profile = 0 },
            new DistrictHub { Center = new Vector2(rng.Range(96f, 134f), rng.Range(-122f, -76f)), AngleDeg = d0Ang + rng.Range(18f, 42f), Profile = 1 },
            new DistrictHub { Center = new Vector2(rng.Range(222f, 275f), rng.Range(-138f, -74f)), AngleDeg = d0Ang - rng.Range(22f, 48f), Profile = 2 },
            new DistrictHub { Center = new Vector2(rng.Range(222f, 286f), rng.Range(14f, 76f)), AngleDeg = rng.Range(-35f, 35f), Profile = 3 },
        };

        var streetLots = new List<OrganicLot>(160);
        var hubLots = new List<OrganicLot>(768);

        // Stage A: Curved Boulevard-Hugging Organic Street Frontage Lots (~30-35% of city)
        for (float x = 58f; x < maxBoundX - 18f; x += rng.Range(15.5f, 24.5f))
        {
            float zRoad = EvalZBoulevardA(x, out float dzdx);
            float roadAngleDeg = Mathf.Atan2(dzdx, 1f) * Mathf.Rad2Deg;
            Vector2 tangent = new Vector2(1f, dzdx).normalized;
            Vector2 normal = new Vector2(-tangent.y, tangent.x);

            for (int s = -1; s <= 1; s += 2)
            {
                if (rng.Chance(0.16f)) continue;
                int profile = x < 128f ? 1 : (x < 215f ? 0 : 2);
                BuildingArchetype arch = PickArchetypeForHub(profile, ref rng, 0.25f);
                PickFootprintForArchetype(arch, ref rng, out float mw, out float md);
                float halfD = md * 0.5f;
                float halfRad = Mathf.Sqrt(mw * mw + md * md) * 0.5f;
                float setback = 13.0f + halfD + rng.Range(1.4f, 5.2f);
                Vector2 wp = new Vector2(x, zRoad) + normal * (s * setback);
                if (!IsLotTerrainAndZoneValid(wp, halfRad, minBoundX, maxBoundX, minBoundZ, maxBoundZ, sampleTerrainY, grid, excludedZoneRects, excludedUnitPoints))
                    continue;
                // Must stay clear of Boulevard B, Boulevard C & plazas
                float xB = EvalXBoulevardB(wp.y, out float dxdyB);
                if (Mathf.Abs(wp.x - xB) / Mathf.Sqrt(1f + dxdyB * dxdyB) < 12.0f + halfRad) continue;
                if (wp.x >= 34f)
                {
                    float zC = EvalZBoulevardC(wp.x, out float dzdxC);
                    if (Mathf.Abs(wp.y - zC) / Mathf.Sqrt(1f + dzdxC * dzdxC) < 11.5f + halfRad) continue;
                }
                bool inPlaza = false;
                for (int p = 0; p < plazaCenters.Length; p++)
                    if ((wp - plazaCenters[p]).sqrMagnitude < (plazaRadii[p] + halfRad) * (plazaRadii[p] + halfRad)) { inPlaza = true; break; }
                if (inPlaza) continue;

                float yaw = -roadAngleDeg + (s < 0 ? 180f : 0f) + rng.Range(-5f, 5f);
                streetLots.Add(new OrganicLot { Pos = wp, MaxW = mw, MaxD = md, Yaw = yaw, Arch = arch, SortScore = rng.NextF() });
            }
        }

        for (float z = minBoundZ + 20f; z < maxBoundZ - 20f; z += rng.Range(16.0f, 25.5f))
        {
            float xRoad = EvalXBoulevardB(z, out float dxdy);
            float roadAngleDeg = Mathf.Atan2(1f, dxdy) * Mathf.Rad2Deg;
            Vector2 tangent = new Vector2(dxdy, 1f).normalized;
            Vector2 normal = new Vector2(-tangent.y, tangent.x);

            for (int s = -1; s <= 1; s += 2)
            {
                if (rng.Chance(0.18f)) continue;
                int profile = z > 5f ? 3 : (Mathf.Abs(z - zIntersect) < 42f ? 0 : 2);
                BuildingArchetype arch = PickArchetypeForHub(profile, ref rng, 0.30f);
                PickFootprintForArchetype(arch, ref rng, out float mw, out float md);
                float halfD = md * 0.5f;
                float halfRad = Mathf.Sqrt(mw * mw + md * md) * 0.5f;
                float setback = 12.0f + halfD + rng.Range(1.4f, 5.2f);
                Vector2 wp = new Vector2(xRoad, z) + normal * (s * setback);
                if (!IsLotTerrainAndZoneValid(wp, halfRad, minBoundX, maxBoundX, minBoundZ, maxBoundZ, sampleTerrainY, grid, excludedZoneRects, excludedUnitPoints))
                    continue;
                if (wp.x >= 34f)
                {
                    float zA = EvalZBoulevardA(wp.x, out float dzdxA);
                    if (Mathf.Abs(wp.y - zA) / Mathf.Sqrt(1f + dzdxA * dzdxA) < 13.0f + halfRad) continue;

                    float zC = EvalZBoulevardC(wp.x, out float dzdxC);
                    if (Mathf.Abs(wp.y - zC) / Mathf.Sqrt(1f + dzdxC * dzdxC) < 11.5f + halfRad) continue;
                }
                bool inPlaza = false;
                for (int p = 0; p < plazaCenters.Length; p++)
                    if ((wp - plazaCenters[p]).sqrMagnitude < (plazaRadii[p] + halfRad) * (plazaRadii[p] + halfRad)) { inPlaza = true; break; }
                if (inPlaza) continue;

                float yaw = -roadAngleDeg + (s < 0 ? 180f : 0f) + rng.Range(-5f, 5f);
                streetLots.Add(new OrganicLot { Pos = wp, MaxW = mw, MaxD = md, Yaw = yaw, Arch = arch, SortScore = rng.NextF() });
            }
        }
        streetLots.Sort((a, b) => a.SortScore.CompareTo(b.SortScore));

        // Stage B: Multi-District Rotated Perturbed Scatter
        int hubSpan = TargetCount <= 80 ? 5 : (TargetCount <= 130 ? 7 : 9);
        for (int h = 0; h < hubs.Length; h++)
        {
            var hub = hubs[h];
            float rad = hub.AngleDeg * Mathf.Deg2Rad;
            Vector2 axX = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
            Vector2 axZ = new Vector2(-axX.y, axX.x);

            for (int gz = -hubSpan; gz <= hubSpan; gz++)
            {
                for (int gx = -hubSpan; gx <= hubSpan; gx++)
                {
                    if (rng.Chance(0.20f)) continue;
                    float spacing = TargetCount > 130 ? rng.Range(20.0f, 25.0f) : rng.Range(22.0f, 27.5f);
                    float lx = gx * spacing + rng.Range(-5.8f, 5.8f);
                    float lz = gz * spacing + rng.Range(-5.8f, 5.8f);
                    Vector2 wp = hub.Center + axX * lx + axZ * lz;

                    float distHub = Vector2.Distance(wp, hub.Center);
                    float normDist = Mathf.Clamp01(distHub / 95f);
                    BuildingArchetype arch = PickArchetypeForHub(hub.Profile, ref rng, normDist);
                    PickFootprintForArchetype(arch, ref rng, out float mw, out float md);
                    float halfRad = Mathf.Sqrt(mw * mw + md * md) * 0.5f;

                    if (HitsBoulevardOrPlaza(wp, halfRad)) continue;
                    if (!IsLotTerrainAndZoneValid(wp, halfRad, minBoundX, maxBoundX, minBoundZ, maxBoundZ, sampleTerrainY, grid, excludedZoneRects, excludedUnitPoints))
                        continue;

                    float extraTwist = hub.Profile == 1 ? rng.Range(-10f, 10f) : rng.Range(-4.5f, 4.5f);
                    float yaw = -hub.AngleDeg + rng.RangeInt(0, 4) * 90f + extraTwist;
                    hubLots.Add(new OrganicLot
                    {
                        Pos = wp,
                        MaxW = mw,
                        MaxD = md,
                        Yaw = yaw,
                        Arch = arch,
                        SortScore = distHub + rng.Range(0f, 26f)
                    });
                }
            }
        }
        hubLots.Sort((a, b) => a.SortScore.CompareTo(b.SortScore));

        // Combine Stage A frontage (~34% cap) + Stage B scatter (~65% cap), leaving ~35% for Stage C tight compound annexes
        int stageACap = Mathf.RoundToInt(TargetCount * 0.34f);
        int stageBCap = Mathf.RoundToInt(TargetCount * 0.65f);
        int placed = 0;

        bool TryPlaceIndependentLot(in OrganicLot cand)
        {
            float candRad = Mathf.Sqrt(cand.MaxW * cand.MaxW + cand.MaxD * cand.MaxD) * 0.5f;
            for (int j = 0; j < buildings.Count; j++)
            {
                var eb = buildings[j];
                float ebRad = Mathf.Sqrt(eb.HalfW * eb.HalfW + eb.HalfD * eb.HalfD);
                float minDist = candRad + ebRad + (TargetCount > 130 ? 6.2f : 7.8f);
                float dx = cand.Pos.x - eb.Center.x;
                float dz = cand.Pos.y - eb.Center.z;
                if (dx * dx + dz * dz < minDist * minDist)
                    return false;
            }
            uint bSeed = rng.NextU() ^ (uint)(placed * 2654435761u);
            var rec = SpawnSingleBuilding(placed, cand.Arch, cand.Pos, cand.MaxW, cand.MaxD, cand.Yaw, bSeed, sampleTerrainY, mat);
            buildings.Add(rec);
            TotalTriangles += rec.TriangleCount;
            placed++;
            return true;
        }

        for (int i = 0; i < streetLots.Count && placed < stageACap; i++)
            TryPlaceIndependentLot(streetLots[i]);

        for (int i = 0; i < hubLots.Count && placed < stageBCap; i++)
            TryPlaceIndependentLot(hubLots[i]);

        // Stage C: Tightly Tucked Clustered Companion Buildings (fused into 2- and 3-building compound silhouettes, zero trap alleys)
        int parentSnapshotCount = buildings.Count;
        var parentOrder = new int[parentSnapshotCount];
        for (int i = 0; i < parentSnapshotCount; i++) parentOrder[i] = i;
        for (int i = parentSnapshotCount - 1; i > 0; i--)
        {
            int swap = rng.RangeInt(0, i + 1);
            int tmp = parentOrder[i]; parentOrder[i] = parentOrder[swap]; parentOrder[swap] = tmp;
        }

        BuildingArchetype[] companionTypes = { BuildingArchetype.KabukiNeonSlum, BuildingArchetype.KitschMarketArcade, BuildingArchetype.EntropismPipeWorks, BuildingArchetype.BadlandsRelayTower };
        for (int clusterPass = 0; clusterPass < 2 && placed < TargetCount; clusterPass++)
        {
            for (int k = 0; k < parentSnapshotCount && placed < TargetCount; k++)
            {
                if (clusterPass == 1 && rng.Chance(0.45f)) continue;
                int pIdx = parentOrder[k];
                var parentB = buildings[pIdx];
                if (parentB.Archetype == BuildingArchetype.NeoMilitaristCitadel) continue;

                BuildingArchetype cArch = companionTypes[rng.RangeInt(0, companionTypes.Length)];
                float cw = rng.Range(7.4f, 10.8f);
                float cd = rng.Range(7.4f, 9.8f);
                float cHalfRad = Mathf.Sqrt(cw * cw + cd * cd) * 0.5f;

                float pRad = parentB.YawDeg * Mathf.Deg2Rad;
                Vector2 pRight = new Vector2(Mathf.Cos(pRad), -Mathf.Sin(pRad));
                Vector2 pFwd = new Vector2(Mathf.Sin(pRad), Mathf.Cos(pRad));
                Vector2[] sideNormals = { pRight, -pRight, pFwd, -pFwd };
                float[] sideParentHalf = { parentB.HalfW, parentB.HalfW, parentB.HalfD, parentB.HalfD };
                float[] sideChildHalf = { cw * 0.5f, cw * 0.5f, cd * 0.5f, cd * 0.5f };

                int startSide = rng.RangeInt(0, 4);
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    int s = (startSide + attempt) % 4;
                    float gap = rng.Range(1.0f, 1.8f);
                    Vector2 cPos = new Vector2(parentB.Center.x, parentB.Center.z) + sideNormals[s] * (sideParentHalf[s] + sideChildHalf[s] + gap);

                    if (HitsBoulevardOrPlaza(cPos, cHalfRad)) continue;
                    if (!IsLotTerrainAndZoneValid(cPos, cHalfRad, minBoundX, maxBoundX, minBoundZ, maxBoundZ, sampleTerrainY, grid, excludedZoneRects, excludedUnitPoints))
                        continue;

                    bool blocksOther = false;
                    for (int j = 0; j < buildings.Count; j++)
                    {
                        if (j == pIdx) continue;
                        var eb = buildings[j];
                        float ebRad = Mathf.Sqrt(eb.HalfW * eb.HalfW + eb.HalfD * eb.HalfD);
                        float minDist = cHalfRad + ebRad + (TargetCount > 130 ? 6.0f : 7.4f);
                        float dx = cPos.x - eb.Center.x;
                        float dz = cPos.y - eb.Center.z;
                        if (dx * dx + dz * dz < minDist * minDist)
                        {
                            blocksOther = true;
                            break;
                        }
                    }
                    if (blocksOther) continue;

                    float cYaw = parentB.YawDeg + rng.Range(-4f, 4f);
                    uint bSeed = rng.NextU() ^ (uint)(placed * 2654435761u);
                    var rec = SpawnSingleBuilding(placed, cArch, cPos, cw, cd, cYaw, bSeed, sampleTerrainY, mat);
                    buildings.Add(rec);
                    TotalTriangles += rec.TriangleCount;
                    placed++;
                    break;
                }
            }
        }

        // Top off any remaining slots from leftover hub lots if TargetCount still not reached
        for (int i = 0; i < hubLots.Count && placed < TargetCount; i++)
            TryPlaceIndependentLot(hubLots[i]);

        // Defer grid stamping until all layout passes finish so Stages A/B/C never self-collide
        if (grid != null)
        {
            for (int i = 0; i < buildings.Count; i++)
                StampBuildingToGrid(grid, buildings[i]);
            grid.BakeStaticClearance(Fix32.FromMilli(3500));
            SealUnreachablePockets(grid);
        }

        // Build district-level inter-building catenary cables, overhead pipe bridges, and street utility poles
        BuildDistrictConnections(ref rng, sampleTerrainY, mat, excludedZoneRects, excludedUnitPoints);
    }

    BuildingRecord SpawnSingleBuilding(
        int idx,
        BuildingArchetype arch,
        Vector2 xz,
        float maxW,
        float maxD,
        float yawDeg,
        uint seed,
        Func<float, float, float> sampleTerrainY,
        Material mat)
    {
        var rng = new DetRng(seed);
        builder.Clear();

        Color hullCol = TintColor(HullPalettes[rng.RangeInt(0, HullPalettes.Length)], ref rng, 0.025f);
        Color steelCol = TintColor(SteelTrimPalettes[rng.RangeInt(0, SteelTrimPalettes.Length)], ref rng, 0.025f);
        Color accentCol = TintColor(AccentPalettes[rng.RangeInt(0, AccentPalettes.Length)], ref rng, 0.03f);
        Color darkSteel = new Color(0.065f, 0.072f, 0.082f);
        Color cableCol = new Color(0.04f, 0.042f, 0.052f);
        Color glassCol = Color.Lerp(new Color(0.02f, 0.04f, 0.07f), new Color(0.04f, 0.06f, 0.09f), rng.NextF());
        Color corrCol = TintColor(new Color(0.18f, 0.14f, 0.12f), ref rng, 0.05f);

        Color neonColA = DirectNeonColors[rng.RangeInt(0, DirectNeonColors.Length)];
        Color neonColB = DirectNeonColors[rng.RangeInt(0, DirectNeonColors.Length)];

        float w = Mathf.Clamp(rng.Range(maxW * 0.84f, maxW), 7.4f, maxW);
        float d = Mathf.Clamp(rng.Range(maxD * 0.84f, maxD), 7.4f, maxD);
        float skirt = 2.4f;
        float totalH = 12f;
        int floors = 4;

        switch (arch)
        {
            case BuildingArchetype.EntropismPipeWorks:
                BuildEntropismPipeWorks(ref rng, w, d, skirt, hullCol, steelCol, accentCol, darkSteel, cableCol, glassCol, corrCol, neonColA, out floors, out totalH);
                break;
            case BuildingArchetype.KabukiNeonSlum:
                BuildKabukiNeonSlum(ref rng, w, d, skirt, hullCol, steelCol, accentCol, darkSteel, cableCol, glassCol, corrCol, neonColA, neonColB, out floors, out totalH);
                break;
            case BuildingArchetype.MegabuildingHBlock:
                BuildMegabuildingHBlock(ref rng, w, d, skirt, hullCol, steelCol, accentCol, darkSteel, cableCol, glassCol, corrCol, neonColA, neonColB, out floors, out totalH);
                break;
            case BuildingArchetype.NeoMilitaristCitadel:
                BuildNeoMilitaristCitadel(ref rng, w, d, skirt, darkSteel, steelCol, accentCol, glassCol, neonColA, out floors, out totalH);
                break;
            case BuildingArchetype.KitschMarketArcade:
                BuildKitschMarketArcade(ref rng, w, d, skirt, hullCol, steelCol, accentCol, darkSteel, cableCol, glassCol, corrCol, neonColA, neonColB, out floors, out totalH);
                break;
            default:
                BuildBadlandsRelayTower(ref rng, w, d, skirt, hullCol, steelCol, accentCol, darkSteel, cableCol, glassCol, corrCol, neonColA, out floors, out totalH);
                break;
        }

        // Ground concrete street-curb plinth skirt around footprint base
        builder.AddBoxAO(new Vector3(0f, -skirt * 0.5f + 0.16f, 0f), new Vector3(w + 0.9f, skirt + 0.32f, d + 0.9f), darkSteel, MatConcrete, EmOff, 0.1f, 0.72f, 0.42f);

        float yC = sampleTerrainY(xz.x, xz.y);
        float y0 = sampleTerrainY(xz.x - w * 0.4f, xz.y - d * 0.4f);
        float y1 = sampleTerrainY(xz.x + w * 0.4f, xz.y + d * 0.4f);
        float baseY = Mathf.Min(yC, (y0 + y1) * 0.5f) + 0.08f;

        Mesh mesh = builder.Bake($"CyberBld_{idx:D3}_{arch}");
        var go = new GameObject($"CyberBld_{idx:D3}_{arch}");
        go.transform.SetParent(districtRoot.transform, false);
        go.transform.SetPositionAndRotation(new Vector3(xz.x, baseY, xz.y), Quaternion.Euler(0f, yawDeg, 0f));
        go.layer = Stage8Layers.Solid;

        var mf = go.AddComponent<MeshFilter>();
        mf.sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.On;
        mr.receiveShadows = true;

        return new BuildingRecord
        {
            Go = go,
            Mesh = mesh,
            Archetype = arch,
            Center = new Vector3(xz.x, baseY, xz.y),
            HalfW = w * 0.5f,
            HalfD = d * 0.5f,
            Height = totalH,
            YawDeg = yawDeg,
            Floors = floors,
            TriangleCount = builder.TriCount
        };
    }

    static Color TintColor(Color c, ref DetRng rng, float amt)
    {
        float dv = rng.Range(-amt, amt);
        return new Color(Mathf.Clamp01(c.r + dv), Mathf.Clamp01(c.g + dv), Mathf.Clamp01(c.b + dv), 1f);
    }

    // -------------------------------------------------------------------------
    // 1) EntropismPipeWorks: Asymmetric concrete reactor core + 8–14 staggered bent pipe forest + side tanks + catwalks
    // -------------------------------------------------------------------------
    void BuildEntropismPipeWorks(ref DetRng rng, float w, float d, float skirt, Color hullCol, Color steelCol, Color accentCol, Color darkSteel, Color cableCol, Color glassCol, Color corrCol, Color neonA, out int floors, out float totalH)
    {
        floors = 3;
        float hallW = w * 0.62f, hallD = d * 0.78f;
        float hallH = rng.Range(8.5f, 12.0f);
        float hx = -w * 0.12f;

        // Asymmetric primary brutalist hall + louvered vent lower skirt
        builder.AddBoxAO(new Vector3(hx, (hallH - skirt) * 0.5f, 0f), new Vector3(hallW, hallH + skirt, hallD), hullCol, MatConcrete, EmOff, 0.25f, 0.96f, 0.52f);
        builder.AddBoxAO(new Vector3(hx, 2.0f, 0f), new Vector3(hallW + 0.22f, 2.4f, hallD + 0.22f), darkSteel, MatLouver, EmOff, 0.55f, 0.85f, 0.45f);

        // Offset stepped industrial annex on +X/-Z corner
        float axW = w * 0.36f, axD = d * 0.52f, axH = hallH * 0.62f;
        float axX = hx + hallW * 0.5f + axW * 0.42f;
        float axZ = -d * 0.14f;
        builder.AddBoxAO(new Vector3(axX, (axH - skirt) * 0.5f, axZ), new Vector3(axW, axH + skirt, axD), steelCol, MatSteel, EmOff, 0.55f, 0.92f, 0.50f);

        // Heavy exterior vertical steel ribs
        for (int i = 0; i < 3; i++)
        {
            float rz = -hallD * 0.34f + i * hallD * 0.34f;
            builder.AddBoxAO(new Vector3(hx, hallH * 0.5f, rz), new Vector3(hallW + 0.52f, hallH * 0.96f, 0.42f), darkSteel, MatSteel, EmOff, 0.7f, 0.94f, 0.48f);
        }

        // Dense forest of 9–14 staggered-height bent industrial pipes rising above roof with elbows & flanges
        int pipeCount = rng.RangeInt(9, 14);
        totalH = hallH + 2.0f;
        for (int p = 0; p < pipeCount; p++)
        {
            float px = hx + rng.Range(-hallW * 0.44f, hallW * 0.44f);
            float pz = rng.Range(-hallD * 0.44f, hallD * 0.44f);
            float pr = rng.Range(0.22f, 0.58f);
            float topY = hallH + rng.Range(2.2f, 8.8f);
            totalH = Mathf.Max(totalH, topY);
            Color pCol = (p % 3 == 0) ? accentCol : ((p % 2 == 0) ? steelCol : darkSteel);

            // Half the pipes bend cleanly across the roof or drop down the outer facade
            if (p % 2 == 0)
            {
                float bendDir = (p % 4 == 0) ? 1f : -1f;
                builder.AddPipePath(new[]
                {
                    new Vector3(px, 0.2f, pz),
                    new Vector3(px, topY - 1.2f, pz),
                    new Vector3(px + bendDir * 1.4f, topY, pz),
                    new Vector3(px + bendDir * 2.6f, topY, pz)
                }, pr, 6, pCol, darkSteel);
            }
            else
            {
                builder.AddPipePath(new[]
                {
                    new Vector3(px, 0.2f, pz),
                    new Vector3(px, topY, pz)
                }, pr, 6, pCol, darkSteel);
                if (topY > hallH + 6.5f)
                    builder.AddBoxAO(new Vector3(px, topY + 0.2f, pz), new Vector3(0.26f, 0.26f, 0.26f), new Color(1f, 0.14f, 0.10f), MatSteel, EmBeacon, 0f, 1f, 1f);
            }
        }

        // 2 side-mounted horizontal/vertical pressure tanks with pipe bridges
        float tankX = hx - hallW * 0.5f - 1.05f;
        for (int k = -1; k <= 1; k += 2)
        {
            float tz = k * hallD * 0.22f;
            float th = hallH * rng.Range(0.68f, 0.90f);
            builder.AddCylinder(new Vector3(tankX, 0f, tz), 0.92f, 0.92f, th, 8, steelCol, MatSteel, 0.65f);
            builder.AddCylinder(new Vector3(tankX, th, tz), 0.92f, 0.35f, 0.75f, 8, darkSteel, MatSteel, 0.7f);
            builder.AddPipePath(new[]
            {
                new Vector3(tankX, th * 0.82f, tz),
                new Vector3(hx - hallW * 0.4f, th * 0.82f, tz)
            }, 0.26f, 6, accentCol, darkSteel);
        }

        // Wrapping catwalk balcony & exterior ladder
        builder.AddCatwalkBalcony(new Vector3(hx, 4.4f, hallD * 0.5f), Vector3.forward, hallW * 0.85f, 1.35f, darkSteel, accentCol);
        builder.AddExteriorLadder(new Vector3(hx - hallW * 0.34f, 0f, hallD * 0.5f), Vector3.forward, hallH, darkSteel);
        builder.AddSlopedAwning(new Vector3(hx, 3.8f, hallD * 0.5f), Vector3.forward, hallW * 0.65f, 1.55f, 0.55f, corrCol, darkSteel);

        // Armored slit windows
        AddFacadeWindows(ref rng, new Vector3(hx, 0f, 0f), hallW, hallD, 4.6f, 2.8f, 2, darkSteel, glassCol, steelCol, 0.45f, true, false);

        // Industrial cyberpunk signage from real atlas (SECTOR 07, SYNTH FUEL, 重工机械, 能源精炼)
        int hIdx1 = HorizIndSigns[rng.RangeInt(0, HorizIndSigns.Length)];
        int hIdx2 = HorizIndSigns[rng.RangeInt(0, HorizIndSigns.Length)];
        int vIdx1 = VertIndSigns[rng.RangeInt(0, VertIndSigns.Length)];
        builder.AddSignPanel(new Vector3(hx, hallH * 0.74f, hallD * 0.5f + 0.35f), Vector3.forward, 4.2f, 2.0f, false, hIdx1, darkSteel, false, true, Vector3.back);
        builder.AddSignPanel(new Vector3(axX + axW * 0.5f + 0.35f, axH * 0.68f, axZ), Vector3.right, 3.4f, 1.65f, false, hIdx2, darkSteel, false, true, Vector3.left);
        builder.AddSignPanel(new Vector3(hx + hallW * 0.5f + 0.72f, hallH * 0.68f, hallD * 0.25f), Vector3.right, 1.15f, 3.8f, true, vIdx1, darkSteel, true, true, Vector3.left);

        // Facade sagging cables
        builder.AddCatenaryCable(new Vector3(hx - hallW * 0.42f, hallH * 0.85f, hallD * 0.5f + 0.15f), new Vector3(hx + hallW * 0.42f, hallH * 0.62f, hallD * 0.5f + 0.15f), 0.75f, 0.045f, 6, cableCol);
        builder.AddCatenaryCable(new Vector3(hx - hallW * 0.42f, hallH * 0.52f, hallD * 0.5f + 0.15f), new Vector3(axX, axH * 0.85f, axZ + axD * 0.5f + 0.15f), 0.90f, 0.045f, 6, cableCol);

        // Thin hazard neon edge bar
        builder.AddBoxAO(new Vector3(hx, hallH - 0.18f, hallD * 0.5f + 0.08f), new Vector3(hallW * 0.75f, 0.14f, 0.12f), neonA, MatSteel, EmDirectNeon, 0f, 1f, 1f);
    }

    // -------------------------------------------------------------------------
    // 2) KabukiNeonSlum: Asymmetric vertical slum-market with cantilevered pods, awnings, catwalks & dense signage
    // -------------------------------------------------------------------------
    void BuildKabukiNeonSlum(ref DetRng rng, float w, float d, float skirt, Color hullCol, Color steelCol, Color accentCol, Color darkSteel, Color cableCol, Color glassCol, Color corrCol, Color neonA, Color neonB, out int floors, out float totalH)
    {
        floors = rng.RangeInt(4, 7);
        float floorH = 2.85f;
        float gH = 3.6f;

        float coreW = w * rng.Range(0.58f, 0.70f);
        float coreD = d * rng.Range(0.58f, 0.70f);
        float offX = rng.Range(-w * 0.10f, w * 0.10f);
        float offZ = rng.Range(-d * 0.10f, d * 0.10f);
        float coreH = gH + (floors - 1) * floorH;
        totalH = coreH;

        // Ground plinth + corrugated awnings on 2 or 3 street sides
        builder.AddBoxAO(new Vector3(offX, (gH - skirt) * 0.5f, offZ), new Vector3(coreW + 0.8f, gH + skirt, coreD + 0.8f), darkSteel, MatSteel, EmOff, 0.45f, 0.92f, 0.48f);
        builder.AddSlopedAwning(new Vector3(offX, gH - 0.35f, offZ + (coreD + 0.8f) * 0.5f), Vector3.forward, coreW * 0.95f, 1.85f, 0.65f, corrCol, darkSteel);
        builder.AddSlopedAwning(new Vector3(offX + (coreW + 0.8f) * 0.5f, gH - 0.35f, offZ), Vector3.right, coreD * 0.90f, 1.70f, 0.60f, accentCol, darkSteel);
        if (rng.Chance(0.6f))
            builder.AddSlopedAwning(new Vector3(offX - (coreW + 0.8f) * 0.5f, gH - 0.35f, offZ), Vector3.left, coreD * 0.85f, 1.65f, 0.60f, corrCol, darkSteel);

        // Asymmetric stepped upper core
        int lowCount = Mathf.Max(2, (floors - 1) / 2);
        float lowH = lowCount * floorH;
        builder.AddBoxAO(new Vector3(offX, gH + lowH * 0.5f, offZ), new Vector3(coreW, lowH, coreD), hullCol, MatConcrete, EmOff, 0.15f, 0.94f, 0.55f);
        AddFacadeWindows(ref rng, new Vector3(offX, 0f, offZ), coreW, coreD, gH, floorH, lowCount, darkSteel, glassCol, steelCol, 0.52f, true, true);

        int topCount = (floors - 1) - lowCount;
        float topY = gH + lowH;
        float topW = coreW * rng.Range(0.74f, 0.88f);
        float topD = coreD * rng.Range(0.74f, 0.88f);
        float topOffX = offX + rng.Range(-0.8f, 0.8f);
        float topOffZ = offZ + rng.Range(-0.8f, 0.8f);
        if (topCount > 0)
        {
            float th = topCount * floorH;
            builder.AddBoxAO(new Vector3(topOffX, topY + th * 0.5f, topOffZ), new Vector3(topW, th, topD), steelCol, MatConcrete, EmOff, 0.25f, 0.96f, 0.58f);
            AddFacadeWindows(ref rng, new Vector3(topOffX, 0f, topOffZ), topW, topD, topY, floorH, topCount, darkSteel, glassCol, corrCol, 0.55f, true, true);
        }

        // Protruding cantilevered asymmetric shanty pods (distinct floor + side per pod so never colliding)
        int podCnt = rng.RangeInt(4, 7);
        for (int p = 0; p < podCnt; p++)
        {
            int pf = (p / 4) * 2 + (p % 2);
            if (pf >= floors - 1) pf = (p % Mathf.Max(1, floors - 1));
            float py = gH + pf * floorH + floorH * 0.52f;
            bool inTop = py >= topY;
            float baseW = inTop ? topW : coreW;
            float baseD = inTop ? topD : coreD;
            float bx = inTop ? topOffX : offX;
            float bz = inTop ? topOffZ : offZ;

            int side = p % 4;
            float pw = rng.Range(2.4f, 4.0f);
            float pd = rng.Range(1.4f, 2.2f);
            float ph = floorH * rng.Range(0.84f, 0.94f);
            Vector3 pc, pSize, faceN, rightD;
            if (side == 0) { pc = new Vector3(bx + rng.Range(-baseW * 0.22f, baseW * 0.22f), py, bz + baseD * 0.5f + pd * 0.42f); pSize = new Vector3(pw, ph, pd); faceN = Vector3.forward; rightD = Vector3.left; }
            else if (side == 1) { pc = new Vector3(bx + rng.Range(-baseW * 0.22f, baseW * 0.22f), py, bz - baseD * 0.5f - pd * 0.42f); pSize = new Vector3(pw, ph, pd); faceN = Vector3.back; rightD = Vector3.right; }
            else if (side == 2) { pc = new Vector3(bx + baseW * 0.5f + pd * 0.42f, py, bz + rng.Range(-baseD * 0.22f, baseD * 0.22f)); pSize = new Vector3(pd, ph, pw); faceN = Vector3.right; rightD = Vector3.forward; }
            else { pc = new Vector3(bx - baseW * 0.5f - pd * 0.42f, py, bz + rng.Range(-baseD * 0.22f, baseD * 0.22f)); pSize = new Vector3(pd, ph, pw); faceN = Vector3.left; rightD = Vector3.back; }

            float pMat = (p % 2 == 0) ? MatCorrugated : MatSteel;
            Color pCol = (p % 2 == 0) ? corrCol : steelCol;
            builder.AddBoxAO(pc, pSize, pCol, pMat, EmOff, 0.45f, 0.92f, 0.46f, skipBottom: false);
            // Underside steel support brackets
            Vector3 bOrigin = pc - faceN * (pd * 0.45f) - Vector3.up * (ph * 0.5f + 1.1f);
            Vector3 bTip = pc + faceN * (pd * 0.35f) - Vector3.up * (ph * 0.5f + 0.04f);
            builder.AddStrut(bOrigin - rightD * (pw * 0.32f), bTip - rightD * (pw * 0.32f), 0.085f, darkSteel);
            builder.AddStrut(bOrigin + rightD * (pw * 0.32f), bTip + rightD * (pw * 0.32f), 0.085f, darkSteel);

            float lit = rng.Chance(0.60f) ? rng.Range(0.20f, 0.96f) : 0f;
            builder.AddSlitWindowWithHood(pc + faceN * (pd * 0.5f), faceN, rightD, Mathf.Min(pw * 0.58f, 1.5f), ph * 0.44f, darkSteel, glassCol, lit, true, false, darkSteel);
        }

        // Steel catwalk balconies + exterior riser pipe tangle
        builder.AddCatwalkBalcony(new Vector3(offX, gH + floorH, offZ + coreD * 0.5f), Vector3.forward, coreW * 0.85f, 1.3f, darkSteel, accentCol);
        builder.AddCatwalkBalcony(new Vector3(offX - coreW * 0.5f, gH, offZ), Vector3.left, coreD * 0.72f, 1.25f, darkSteel, steelCol);
        builder.AddExteriorLadder(new Vector3(offX + coreW * 0.36f, gH, offZ + coreD * 0.5f), Vector3.forward, lowH, darkSteel);

        for (int rp = 0; rp < 3; rp++)
        {
            float px = offX - coreW * 0.5f - 0.25f - rp * 0.22f;
            float pz = offZ + rng.Range(-coreD * 0.3f, coreD * 0.3f);
            builder.AddPipePath(new[]
            {
                new Vector3(px, 0.1f, pz),
                new Vector3(px, coreH * rng.Range(0.75f, 1.05f), pz)
            }, rng.Range(0.11f, 0.19f), 6, (rp == 1) ? accentCol : darkSteel, darkSteel);
        }

        // Dense stacked real-typography vertical & horizontal cyberpunk neon signs!
        int signTier = Mathf.Min(6, floors + 2);
        for (int s = 0; s < signTier; s++)
        {
            int side = (s + rng.RangeInt(0, 2)) % 4;
            float sy = Mathf.Clamp(2.8f + s * 2.4f + rng.Range(-0.4f, 0.4f), 2.5f, coreH + 1.0f);
            bool vert = (s % 2 == 0);
            int atlasIdx = vert ? VertMarketSigns[rng.RangeInt(0, VertMarketSigns.Length)] : HorizMarketSigns[rng.RangeInt(0, HorizMarketSigns.Length)];
            float sw = vert ? rng.Range(0.95f, 1.35f) : rng.Range(3.2f, 4.6f);
            float sh = vert ? rng.Range(3.2f, 4.8f) : rng.Range(1.5f, 2.1f);

            Vector3 sc, fn, wd;
            if (side == 0) { fn = Vector3.forward; wd = Vector3.back; sc = new Vector3(offX + rng.Range(-coreW * 0.28f, coreW * 0.28f), sy, offZ + coreD * 0.5f + 0.65f); }
            else if (side == 1) { fn = Vector3.right; wd = Vector3.left; sc = new Vector3(offX + coreW * 0.5f + 0.65f, sy, offZ + rng.Range(-coreD * 0.28f, coreD * 0.28f)); }
            else if (side == 2) { fn = Vector3.back; wd = Vector3.forward; sc = new Vector3(offX + rng.Range(-coreW * 0.28f, coreW * 0.28f), sy, offZ - coreD * 0.5f - 0.65f); }
            else { fn = Vector3.left; wd = Vector3.right; sc = new Vector3(offX - coreW * 0.5f - 0.65f, sy, offZ + rng.Range(-coreD * 0.28f, coreD * 0.28f)); }

            // Protruding vertical blade signs mount edge-on (faceNormal perpendicular to wall normal)
            if (vert && s % 4 == 0)
            {
                Vector3 bladeN = Vector3.Cross(fn, Vector3.up).normalized;
                builder.AddSignPanel(sc + fn * 0.35f, bladeN, sw, sh, true, atlasIdx, darkSteel, true, true, wd);
            }
            else
            {
                builder.AddSignPanel(sc, fn, sw, sh, vert, atlasIdx, darkSteel, false, true, wd);
            }
        }

        // Draped facade cables
        builder.AddCatenaryCable(new Vector3(offX - coreW * 0.45f, gH + lowH * 0.7f, offZ + coreD * 0.5f + 0.2f), new Vector3(offX + coreW * 0.45f, gH + 1.2f, offZ + coreD * 0.5f + 0.2f), 0.75f, 0.042f, 6, cableCol);
        builder.AddCatenaryCable(new Vector3(offX + coreW * 0.5f + 0.2f, gH + lowH * 0.8f, offZ - coreD * 0.4f), new Vector3(offX + coreW * 0.5f + 0.2f, gH + 0.8f, offZ + coreD * 0.4f), 0.85f, 0.042f, 6, cableCol);

        // Corrugated rooftop shanty shack + HVAC cluster + rooftop billboard + antenna
        AddRooftopSlumCluster(ref rng, new Vector3(topOffX, coreH, topOffZ), topW * 0.82f, topD * 0.82f, darkSteel, steelCol, corrCol, accentCol, neonA, includeShack: true, includeBillboard: true, ref totalH);
    }

    // -------------------------------------------------------------------------
    // 3) MegabuildingHBlock: Twin outer brutalist slabs + recessed louvered core + X-braced mech bay + giant signs
    // -------------------------------------------------------------------------
    void BuildMegabuildingHBlock(ref DetRng rng, float w, float d, float skirt, Color hullCol, Color steelCol, Color accentCol, Color darkSteel, Color cableCol, Color glassCol, Color corrCol, Color neonA, Color neonB, out int floors, out float totalH)
    {
        int lowFloors = rng.RangeInt(3, 5);
        int topFloors = rng.RangeInt(4, 7);
        floors = lowFloors + topFloors + 1;
        float floorH = 3.0f;
        float podH = 4.4f;

        // Sloped armored concrete podium + street arcade
        builder.AddFrustum(new Vector3(0f, -skirt, 0f), w * 1.04f, d * 1.04f, w * 0.92f, d * 0.92f, podH + skirt, steelCol, MatConcrete, 0.22f, 0.94f, 0.46f);
        builder.AddSlopedAwning(new Vector3(0f, podH - 0.3f, d * 0.46f), Vector3.forward, w * 0.85f, 1.75f, 0.55f, corrCol, darkSteel);
        builder.AddSlopedAwning(new Vector3(0f, podH - 0.3f, -d * 0.46f), Vector3.back, w * 0.85f, 1.75f, 0.55f, corrCol, darkSteel);

        // Split H-Block lower massing: central recessed louvered utility core flanked by two asymmetric wings!
        float lowY = podH;
        float lowH = lowFloors * floorH;
        float slabW = w * 0.33f;
        float gapW = w * 0.22f;
        float slabD = d * 0.86f;
        builder.AddBoxAO(new Vector3(0f, lowY + lowH * 0.5f, 0f), new Vector3(gapW + 0.5f, lowH, slabD * 0.72f), darkSteel, MatLouver, EmOff, 0.6f, 0.82f, 0.40f);
        for (int sx = -1; sx <= 1; sx += 2)
        {
            float wx = sx * (gapW * 0.5f + slabW * 0.5f);
            builder.AddBoxAO(new Vector3(wx, lowY + lowH * 0.5f, 0f), new Vector3(slabW, lowH, slabD), hullCol, MatConcrete, EmOff, 0.2f, 0.95f, 0.52f);
            AddFacadeWindows(ref rng, new Vector3(wx, 0f, 0f), slabW, slabD, lowY, floorH, lowFloors, darkSteel, glassCol, steelCol, 0.48f, false, true);
        }

        // Recessed mechanical transfer truss floor with steel X-braces
        float mechY = lowY + lowH;
        float mechH = 2.6f;
        builder.AddBoxAO(new Vector3(0f, mechY + mechH * 0.5f, 0f), new Vector3(w * 0.74f, mechH, slabD * 0.76f), darkSteel, MatLouver, EmOff, 0.65f, 0.75f, 0.40f);
        for (int s = -1; s <= 1; s += 2)
        {
            float zf = s * slabD * 0.42f;
            builder.AddStrut(new Vector3(-w * 0.40f, mechY, zf), new Vector3(0f, mechY + mechH, zf), 0.18f, accentCol, 0.65f);
            builder.AddStrut(new Vector3( w * 0.40f, mechY, zf), new Vector3(0f, mechY + mechH, zf), 0.18f, accentCol, 0.65f);
        }
        builder.AddBoxAO(new Vector3(0f, mechY + mechH * 0.5f, slabD * 0.44f), new Vector3(w * 0.62f, 0.16f, 0.12f), neonA, MatSteel, EmDirectNeon, 0f, 1f, 1f);

        // Asymmetric upper tower wings (one taller, one stepped down)
        float upY = mechY + mechH;
        float upH1 = topFloors * floorH;
        float upH2 = Mathf.Max(2, topFloors - 2) * floorH;
        float upW = w * 0.78f, upD = slabD * 0.82f;
        builder.AddBoxAO(new Vector3(-upW * 0.14f, upY + upH1 * 0.5f, 0f), new Vector3(upW * 0.66f, upH1, upD), hullCol, MatConcrete, EmOff, 0.25f, 0.96f, 0.56f);
        AddFacadeWindows(ref rng, new Vector3(-upW * 0.14f, 0f, 0f), upW * 0.66f, upD, upY, floorH, topFloors, darkSteel, glassCol, steelCol, 0.50f, true, false);
        builder.AddBoxAO(new Vector3(upW * 0.28f, upY + upH2 * 0.5f, upD * 0.08f), new Vector3(upW * 0.40f, upH2, upD * 0.78f), steelCol, MatSteel, EmOff, 0.55f, 0.95f, 0.52f);

        // Heavy exterior pipe risers inside the recessed center notch
        builder.AddPipePath(new[] { new Vector3(-0.35f, podH, slabD * 0.38f), new Vector3(-0.35f, upY + upH1 * 0.9f, slabD * 0.38f) }, 0.24f, 6, accentCol, darkSteel);
        builder.AddPipePath(new[] { new Vector3(0.35f, podH, slabD * 0.38f), new Vector3(0.35f, upY + upH2, slabD * 0.38f) }, 0.20f, 6, steelCol, darkSteel);

        // Stacked real cyberpunk signage across mech floor & wings
        int v1 = VertMarketSigns[rng.RangeInt(0, VertMarketSigns.Length)];
        int v2 = VertMarketSigns[rng.RangeInt(0, VertMarketSigns.Length)];
        int h1 = HorizCorpoSigns[rng.RangeInt(0, HorizCorpoSigns.Length)];
        int h2 = HorizMarketSigns[rng.RangeInt(0, HorizMarketSigns.Length)];
        builder.AddSignPanel(new Vector3(-upW * 0.48f - 0.6f, upY + upH1 * 0.55f, upD * 0.25f), Vector3.forward, 1.3f, upH1 * 0.55f, true, v1, darkSteel, true, true, Vector3.right);
        builder.AddSignPanel(new Vector3(upW * 0.50f + 0.55f, lowY + lowH * 0.6f, 0f), Vector3.right, 1.2f, lowH * 0.7f, true, v2, darkSteel, true, true, Vector3.left);
        builder.AddSignPanel(new Vector3(0f, mechY + mechH * 0.52f, slabD * 0.45f + 0.25f), Vector3.forward, 4.6f, 2.0f, false, h1, darkSteel, false, true, Vector3.back);
        builder.AddSignPanel(new Vector3(upW * 0.28f, upY + upH2 * 0.65f, upD * 0.48f + 0.25f), Vector3.forward, 3.6f, 1.7f, false, h2, darkSteel, false, true, Vector3.back);

        // Catwalk + cables
        builder.AddCatwalkBalcony(new Vector3(-upW * 0.14f, upY, upD * 0.5f), Vector3.forward, upW * 0.52f, 1.3f, darkSteel, accentCol);
        builder.AddCatenaryCable(new Vector3(-w * 0.42f, lowY + lowH, slabD * 0.46f), new Vector3(w * 0.42f, lowY + lowH * 0.65f, slabD * 0.46f), 0.85f, 0.045f, 6, cableCol);

        totalH = upY + upH1;
        AddRooftopSlumCluster(ref rng, new Vector3(-upW * 0.14f, totalH, 0f), upW * 0.58f, upD * 0.78f, darkSteel, steelCol, corrCol, accentCol, neonB, includeShack: false, includeBillboard: true, ref totalH);
    }

    // -------------------------------------------------------------------------
    // 4) NeoMilitaristCitadel: Obsidian chamfered fortress + radiator fins + narrow visors + AV pad
    // -------------------------------------------------------------------------
    void BuildNeoMilitaristCitadel(ref DetRng rng, float w, float d, float skirt, Color darkSteel, Color steelCol, Color accentCol, Color glassCol, Color neonA, out int floors, out float totalH)
    {
        floors = rng.RangeInt(5, 9);
        float floorH = 3.1f;
        float h1 = floors * floorH;
        float tw = w * 0.68f, td = d * 0.68f;
        totalH = h1;

        Color obsidian = new Color(0.065f, 0.072f, 0.088f);
        Color armorGrey = new Color(0.115f, 0.125f, 0.145f);
        Color crimsonNeon = new Color(0.95f, 0.12f, 0.14f);

        // Battered trapezoidal fortress bunker base
        builder.AddFrustum(new Vector3(0f, -skirt, 0f), w * 0.96f, d * 0.96f, tw + 1.2f, td + 1.2f, 4.2f + skirt, darkSteel, MatSteel, 0.55f, 0.92f, 0.42f);

        // Primary chamfered obsidian tower
        builder.AddChamferedBox(new Vector3(0f, 4.2f, 0f), tw, td, h1 - 4.2f, 1.4f, obsidian, MatSteel, EmOff, 0.65f, 0.96f, 0.55f);

        // Asymmetric secondary citadel wing
        float wingH = h1 * rng.Range(0.58f, 0.78f);
        float wingDir = rng.Chance(0.5f) ? 1f : -1f;
        builder.AddChamferedBox(new Vector3(wingDir * (tw * 0.44f), 4.2f, td * 0.18f), tw * 0.55f, td * 0.58f, wingH - 4.2f, 0.9f, armorGrey, MatSteel, EmOff, 0.6f, 0.96f, 0.55f);

        // Brutalist corner armored radiator buttress fins
        for (int sx = -1; sx <= 1; sx += 2)
        {
            for (int sz = -1; sz <= 1; sz += 2)
            {
                builder.AddFrustum(new Vector3(sx * tw * 0.45f, 4.2f, sz * td * 0.45f), 1.3f, 1.3f, 0.65f, 0.65f, h1 - 5.2f, armorGrey, MatSteel, 0.7f, 0.94f, 0.52f);
            }
        }

        // Restrained narrow horizontal visor slits + razor-thin crimson/cyan trim lines
        for (int f = 1; f < floors - 1; f += 2)
        {
            float vy = 4.2f + f * floorH;
            float lit = rng.Chance(0.45f) ? 0.68f : 0f;
            builder.AddSlitWindowWithHood(new Vector3(0f, vy, td * 0.5f), Vector3.forward, Vector3.left, tw * 0.52f, 0.68f, darkSteel, glassCol, lit, false, false, darkSteel);
            builder.AddSlitWindowWithHood(new Vector3(0f, vy, -td * 0.5f), Vector3.back, Vector3.right, tw * 0.52f, 0.68f, darkSteel, glassCol, lit, false, false, darkSteel);
        }
        builder.AddBoxAO(new Vector3(0f, h1 - 0.35f, td * 0.49f), new Vector3(tw * 0.72f, 0.14f, 0.14f), crimsonNeon, MatSteel, EmDirectNeon, 0f, 1f, 1f);

        // Cantilevered AV landing pad with steel X-trusses
        float padY = 4.2f + (floors / 2) * floorH;
        float padSide = -wingDir;
        builder.AddBoxAO(new Vector3(padSide * (tw * 0.5f + 1.8f), padY, 0f), new Vector3(3.8f, 0.40f, 4.4f), armorGrey, MatSteel, EmOff, 0.7f, 0.92f, 0.42f, skipBottom: false);
        builder.AddBoxAO(new Vector3(padSide * (tw * 0.5f + 3.65f), padY, 0f), new Vector3(0.16f, 0.20f, 4.4f), neonA, MatSteel, EmDirectNeon, 0f, 1f, 1f);
        builder.AddStrut(new Vector3(padSide * tw * 0.45f, padY - 2.6f, -1.5f), new Vector3(padSide * (tw * 0.5f + 3.2f), padY - 0.15f, -1.5f), 0.14f, darkSteel);
        builder.AddStrut(new Vector3(padSide * tw * 0.45f, padY - 2.6f,  1.5f), new Vector3(padSide * (tw * 0.5f + 3.2f), padY - 0.15f,  1.5f), 0.14f, darkSteel);

        // Stark corporate signs (ARASAKA CORPO, HEAVY ARMS, DATA VAULT)
        int chIdx = HorizCorpoSigns[rng.RangeInt(0, HorizCorpoSigns.Length)];
        int cvIdx = VertIndSigns[rng.RangeInt(0, VertIndSigns.Length)];
        builder.AddSignPanel(new Vector3(0f, h1 * 0.76f, td * 0.5f + 0.25f), Vector3.forward, tw * 0.72f, 1.95f, false, chIdx, darkSteel, false, true, Vector3.back);
        builder.AddSignPanel(new Vector3(wingDir * (tw * 0.44f) + wingDir * (tw * 0.28f + 0.35f), wingH * 0.65f, td * 0.18f), wingDir > 0 ? Vector3.right : Vector3.left, 1.15f, 4.2f, true, cvIdx, darkSteel, true, true, wingDir > 0 ? Vector3.left : Vector3.right);

        // Rooftop radar radome + steel comms mast + aviation beacon
        builder.AddCylinder(new Vector3(-tw * 0.16f, h1, 0f), 1.3f, 1.45f, 0.9f, 8, armorGrey, MatSteel, 0.65f);
        builder.AddCylinder(new Vector3(-tw * 0.16f, h1 + 0.9f, 0f), 1.45f, 0.6f, 0.9f, 8, accentCol, MatSteel, 0.65f);
        float mastH = rng.Range(5.5f, 9.0f);
        Vector3 mp = new Vector3(tw * 0.16f, h1, 0f);
        builder.AddCylinder(mp, 0.28f, 0.08f, mastH, 6, darkSteel, MatSteel, 0.75f);
        builder.AddBoxAO(mp + Vector3.up * (mastH * 0.65f), new Vector3(2.4f, 0.12f, 0.12f), armorGrey, MatSteel, EmOff, 0.7f, 0.9f, 0.7f);
        builder.AddBoxAO(mp + Vector3.up * (mastH + 0.2f), new Vector3(0.32f, 0.32f, 0.32f), new Color(1f, 0.14f, 0.1f), MatSteel, EmBeacon, 0f, 1f, 1f);
        totalH = h1 + mastH;
    }

    // -------------------------------------------------------------------------
    // 5) KitschMarketArcade: Low-rise stepped night-market + double awnings + dense signs & street bustle
    // -------------------------------------------------------------------------
    void BuildKitschMarketArcade(ref DetRng rng, float w, float d, float skirt, Color hullCol, Color steelCol, Color accentCol, Color darkSteel, Color cableCol, Color glassCol, Color corrCol, Color neonA, Color neonB, out int floors, out float totalH)
    {
        floors = rng.RangeInt(2, 4);
        float floorH = 3.0f;
        float gH = 3.8f;

        // Ground market hall with double-side corrugated canopies
        builder.AddBoxAO(new Vector3(0f, (gH - skirt) * 0.5f, 0f), new Vector3(w * 0.92f, gH + skirt, d * 0.88f), darkSteel, MatSteel, EmOff, 0.35f, 0.90f, 0.45f);
        builder.AddSlopedAwning(new Vector3(0f, gH - 0.3f,  d * 0.44f), Vector3.forward, w * 0.90f, 1.95f, 0.68f, corrCol, darkSteel);
        builder.AddSlopedAwning(new Vector3(0f, gH - 0.3f, -d * 0.44f), Vector3.back,    w * 0.90f, 1.95f, 0.68f, accentCol, darkSteel);
        builder.AddSlopedAwning(new Vector3( w * 0.46f, gH - 0.3f, 0f), Vector3.right,   d * 0.82f, 1.60f, 0.55f, corrCol, darkSteel);

        // Offset upper terrace market stalls
        float uW = w * 0.68f, uD = d * 0.66f;
        float uOffX = rng.Range(-w * 0.10f, w * 0.10f);
        float uH = (floors - 1) * floorH;
        builder.AddBoxAO(new Vector3(uOffX, gH + uH * 0.5f, 0f), new Vector3(uW, uH, uD), hullCol, MatConcrete, EmOff, 0.2f, 0.94f, 0.56f);
        AddFacadeWindows(ref rng, new Vector3(uOffX, 0f, 0f), uW, uD, gH, floorH, floors - 1, darkSteel, glassCol, steelCol, 0.60f, true, false);

        // Exposed steel catwalk & terrace railing on roof of ground hall
        builder.AddCatwalkBalcony(new Vector3(uOffX, gH, uD * 0.5f), Vector3.forward, uW * 0.88f, 1.35f, darkSteel, accentCol);
        builder.AddPipePath(new[] { new Vector3(-w * 0.44f, 0.1f, -d * 0.3f), new Vector3(-w * 0.44f, gH + uH + 1.4f, -d * 0.3f), new Vector3(-w * 0.28f, gH + uH + 1.4f, -d * 0.3f) }, 0.20f, 6, accentCol, darkSteel);

        // Rich Kitsch overlapping real-text signs (水产市场, Noodle Bar, NIGHT BAR, RAMEN 24H, CYBER CAFE)
        int hm1 = HorizMarketSigns[rng.RangeInt(0, HorizMarketSigns.Length)];
        int hm2 = HorizMarketSigns[rng.RangeInt(0, HorizMarketSigns.Length)];
        int hm3 = HorizMarketSigns[rng.RangeInt(0, HorizMarketSigns.Length)];
        int vm1 = VertMarketSigns[rng.RangeInt(0, VertMarketSigns.Length)];
        int vm2 = VertMarketSigns[rng.RangeInt(0, VertMarketSigns.Length)];
        builder.AddSignPanel(new Vector3(0f, gH + 0.65f, d * 0.44f + 0.6f), Vector3.forward, 4.4f, 2.0f, false, hm1, darkSteel, false, true, Vector3.back);
        builder.AddSignPanel(new Vector3(uOffX, gH + uH * 0.68f, uD * 0.5f + 0.45f), Vector3.forward, 3.8f, 1.75f, false, hm2, darkSteel, false, true, Vector3.back);
        builder.AddSignPanel(new Vector3(0f, gH + 0.65f, -d * 0.44f - 0.6f), Vector3.back, 4.0f, 1.85f, false, hm3, darkSteel, false, true, Vector3.forward);
        builder.AddSignPanel(new Vector3(w * 0.48f + 0.85f, gH + 2.2f, d * 0.20f), Vector3.forward, 1.15f, 4.2f, true, vm1, darkSteel, true, true, Vector3.left);
        builder.AddSignPanel(new Vector3(-w * 0.48f - 0.85f, gH + 2.0f, -d * 0.15f), Vector3.forward, 1.05f, 3.8f, true, vm2, darkSteel, true, true, Vector3.right);

        totalH = gH + uH;
        AddRooftopSlumCluster(ref rng, new Vector3(uOffX, totalH, 0f), uW * 0.82f, uD * 0.82f, darkSteel, steelCol, corrCol, accentCol, neonA, includeShack: true, includeBillboard: true, ref totalH);
    }

    // -------------------------------------------------------------------------
    // 6) BadlandsRelayTower: Industrial bunker + external truss frame + twin tanks + lattice comms tower
    // -------------------------------------------------------------------------
    void BuildBadlandsRelayTower(ref DetRng rng, float w, float d, float skirt, Color hullCol, Color steelCol, Color accentCol, Color darkSteel, Color cableCol, Color glassCol, Color corrCol, Color neonA, out int floors, out float totalH)
    {
        floors = 3;
        float bW = w * 0.66f, bD = d * 0.72f, bH = rng.Range(7.0f, 9.8f);
        float bx = -w * 0.10f;

        builder.AddBoxAO(new Vector3(bx, (bH - skirt) * 0.5f, 0f), new Vector3(bW, bH + skirt, bD), hullCol, MatConcrete, EmOff, 0.35f, 0.94f, 0.48f);
        builder.AddBoxAO(new Vector3(bx, bH * 0.4f, 0f), new Vector3(bW + 0.3f, 2.2f, bD + 0.3f), darkSteel, MatLouver, EmOff, 0.6f, 0.84f, 0.44f);
        builder.AddSlopedAwning(new Vector3(bx, 3.6f, bD * 0.5f), Vector3.forward, bW * 0.75f, 1.6f, 0.55f, corrCol, darkSteel);
        AddFacadeWindows(ref rng, new Vector3(bx, 0f, 0f), bW, bD, 4.6f, 2.6f, 1, darkSteel, glassCol, steelCol, 0.5f, true, false);

        // Twin cylindrical fuel/coolant silos + overhead pipe bridge
        float sx = bx + bW * 0.5f + 1.35f;
        for (int k = -1; k <= 1; k += 2)
        {
            float sz = k * bD * 0.25f;
            float sh = bH + rng.Range(1.0f, 3.2f);
            builder.AddCylinder(new Vector3(sx, -skirt, sz), 1.05f, 1.05f, sh + skirt, 8, steelCol, MatSteel, 0.65f);
            builder.AddCylinder(new Vector3(sx, sh, sz), 1.05f, 0.4f, 0.8f, 8, accentCol, MatSteel, 0.65f);
            builder.AddPipePath(new[] { new Vector3(sx, sh * 0.72f, sz), new Vector3(bx + bW * 0.35f, sh * 0.72f, sz) }, 0.24f, 6, darkSteel, steelCol);
        }

        // Tapered steel lattice relay tower on roof
        float towerH = rng.Range(8.5f, 13.0f);
        float tBase = 2.4f, tTop = 0.7f;
        Vector3 tc = new Vector3(bx, bH, 0f);
        for (int sxL = -1; sxL <= 1; sxL += 2)
        {
            for (int szL = -1; szL <= 1; szL += 2)
            {
                Vector3 p0 = tc + new Vector3(sxL * tBase * 0.5f, 0f, szL * tBase * 0.5f);
                Vector3 p1 = tc + new Vector3(sxL * tTop * 0.5f, towerH, szL * tTop * 0.5f);
                builder.AddStrut(p0, p1, 0.11f, darkSteel, 0.75f);
            }
        }
        for (int tier = 0; tier < 3; tier++)
        {
            float yA = (tier / 3f) * towerH;
            float yB = ((tier + 1) / 3f) * towerH;
            float rA = Mathf.Lerp(tBase, tTop, tier / 3f) * 0.5f;
            float rB = Mathf.Lerp(tBase, tTop, (tier + 1) / 3f) * 0.5f;
            builder.AddStrut(tc + new Vector3(-rA, yA, rA), tc + new Vector3(rB, yB, rB), 0.06f, accentCol);
            builder.AddStrut(tc + new Vector3(rA, yA, rA), tc + new Vector3(-rB, yB, rB), 0.06f, accentCol);
            builder.AddStrut(tc + new Vector3(rA, yA, -rA), tc + new Vector3(rB, yB, rB), 0.06f, accentCol);
        }
        // Beacon & relay dish
        builder.AddBoxAO(tc + Vector3.up * (towerH + 0.22f), new Vector3(0.36f, 0.36f, 0.36f), new Color(1f, 0.14f, 0.1f), MatSteel, EmBeacon, 0f, 1f, 1f);
        builder.AddCylinder(tc + new Vector3(0.8f, towerH * 0.65f, 0.8f), 0.15f, 0.95f, 0.55f, 8, steelCol, MatSteel, 0.6f);

        int hIdx = HorizIndSigns[rng.RangeInt(0, HorizIndSigns.Length)];
        int vIdx = VertIndSigns[rng.RangeInt(0, VertIndSigns.Length)];
        builder.AddSignPanel(new Vector3(bx, bH * 0.76f, bD * 0.5f + 0.28f), Vector3.forward, 4.0f, 1.85f, false, hIdx, darkSteel, false, true, Vector3.back);
        builder.AddSignPanel(new Vector3(bx - bW * 0.5f - 0.55f, bH * 0.62f, 0f), Vector3.forward, 1.1f, 4.0f, true, vIdx, darkSteel, true, true, Vector3.right);

        builder.AddCatenaryCable(tc + new Vector3(0f, towerH * 0.5f, 0f), new Vector3(sx, bH + 0.5f, -bD * 0.25f), 0.75f, 0.045f, 6, cableCol);
        builder.AddCatenaryCable(tc + new Vector3(0f, towerH * 0.5f, 0f), new Vector3(sx, bH + 0.5f,  bD * 0.25f), 0.75f, 0.045f, 6, cableCol);
        totalH = bH + towerH;
    }

    // -------------------------------------------------------------------------
    // Modular Grammar Helpers
    // -------------------------------------------------------------------------
    void AddFacadeWindows(ref DetRng rng, Vector3 centerXZ, float w, float d, float startY, float floorH, int floorCount, Color frameCol, Color glassCol, Color acCol, float litRate, bool allowBalconies, bool allowLouverStrip)
    {
        if (floorCount <= 0) return;
        float baySpacing = rng.Range(2.35f, 2.85f);
        float winW = Mathf.Clamp(baySpacing * rng.Range(0.44f, 0.56f), 0.92f, 1.42f);
        float winH = Mathf.Clamp(floorH * rng.Range(0.36f, 0.46f), 0.85f, 1.25f);

        int baysX = Mathf.Max(1, Mathf.FloorToInt((w - 1.6f) / baySpacing));
        int baysZ = Mathf.Max(1, Mathf.FloorToInt((d - 1.6f) / baySpacing));

        for (int f = 0; f < floorCount; f++)
        {
            float wy = startY + f * floorH + floorH * 0.54f;

            // Horizontal floor concrete slab ledge
            builder.AddBoxAO(new Vector3(centerXZ.x, startY + (f + 1) * floorH, centerXZ.z), new Vector3(w + 0.28f, 0.20f, d + 0.28f), frameCol, MatSteel, EmOff, 0.5f, 0.90f, 0.42f);

            for (int i = 0; i < baysX; i++)
            {
                float wx = centerXZ.x - ((baysX - 1) * baySpacing) * 0.5f + i * baySpacing;
                if (allowLouverStrip && i == 0 && f % 2 == 1)
                {
                    // Replace a bay with louvered HVAC intake panel for industrial authenticity
                    builder.AddBoxAO(new Vector3(wx, wy, centerXZ.z + d * 0.5f + 0.12f), new Vector3(winW + 0.2f, winH + 0.2f, 0.28f), acCol, MatLouver, EmOff, 0.5f, 0.86f, 0.46f);
                    continue;
                }
                float litF = rng.Chance(litRate) ? rng.Range(0.18f, 0.96f) : 0f;
                float litB = rng.Chance(litRate) ? rng.Range(0.18f, 0.96f) : 0f;
                builder.AddSlitWindowWithHood(new Vector3(wx, wy, centerXZ.z + d * 0.5f), Vector3.forward, Vector3.left, winW, winH, frameCol, glassCol, litF, true, rng.Chance(0.28f), acCol);
                builder.AddSlitWindowWithHood(new Vector3(wx, wy, centerXZ.z - d * 0.5f), Vector3.back, Vector3.right, winW, winH, frameCol, glassCol, litB, true, rng.Chance(0.22f), acCol);
            }
            for (int i = 0; i < baysZ; i++)
            {
                float wz = centerXZ.z - ((baysZ - 1) * baySpacing) * 0.5f + i * baySpacing;
                float litR = rng.Chance(litRate) ? rng.Range(0.18f, 0.96f) : 0f;
                float litL = rng.Chance(litRate) ? rng.Range(0.18f, 0.96f) : 0f;
                builder.AddSlitWindowWithHood(new Vector3(centerXZ.x + w * 0.5f, wy, wz), Vector3.right, Vector3.forward, winW, winH, frameCol, glassCol, litR, true, rng.Chance(0.26f), acCol);
                builder.AddSlitWindowWithHood(new Vector3(centerXZ.x - w * 0.5f, wy, wz), Vector3.left, Vector3.back, winW, winH, frameCol, glassCol, litL, true, rng.Chance(0.22f), acCol);
            }
        }
    }

    void AddRooftopSlumCluster(ref DetRng rng, Vector3 roofCenter, float spanW, float spanD, Color darkSteel, Color steelCol, Color corrCol, Color accentCol, Color neonCol, bool includeShack, bool includeBillboard, ref float totalH)
    {
        // Corrugated rooftop utility shack / stairwell penthouse
        if (includeShack && spanW > 3.2f && spanD > 3.2f)
        {
            float sw = rng.Range(2.4f, Mathf.Min(4.2f, spanW * 0.55f));
            float sd = rng.Range(2.2f, Mathf.Min(3.8f, spanD * 0.55f));
            float sh = rng.Range(2.0f, 2.8f);
            Vector3 sp = new Vector3(roofCenter.x - spanW * 0.16f, roofCenter.y + sh * 0.5f, roofCenter.z - spanD * 0.14f);
            builder.AddBoxAO(sp, new Vector3(sw, sh, sd), corrCol, MatCorrugated, EmOff, 0.45f, 0.92f, 0.50f);
            builder.AddBoxAO(sp + Vector3.up * (sh * 0.5f + 0.12f), new Vector3(sw + 0.35f, 0.20f, sd + 0.35f), darkSteel, MatSteel, EmOff, 0.6f, 0.94f, 0.45f);
            totalH = Mathf.Max(totalH, roofCenter.y + sh + 0.25f);
        }

        // HVAC boxes + cylindrical rooftop water tank + roof pipes
        int hvac = rng.RangeInt(2, 5);
        for (int i = 0; i < hvac; i++)
        {
            float hx = roofCenter.x + rng.Range(-spanW * 0.36f, spanW * 0.36f);
            float hz = roofCenter.z + rng.Range(-spanD * 0.36f, spanD * 0.36f);
            builder.AddBoxAO(new Vector3(hx, roofCenter.y + 0.45f, hz), new Vector3(rng.Range(0.9f, 1.6f), 0.9f, rng.Range(0.8f, 1.4f)), (i % 2 == 0) ? steelCol : darkSteel, MatLouver, EmOff, 0.5f, 0.88f, 0.45f);
        }

        // Elevated water/coolant tank on legs
        Vector3 wtPos = new Vector3(roofCenter.x + spanW * 0.24f, roofCenter.y, roofCenter.z - spanD * 0.22f);
        builder.AddStrut(wtPos + new Vector3(-0.55f, 0f, -0.55f), wtPos + new Vector3(-0.55f, 1.2f, -0.55f), 0.08f, darkSteel);
        builder.AddStrut(wtPos + new Vector3( 0.55f, 0f,  0.55f), wtPos + new Vector3( 0.55f, 1.2f,  0.55f), 0.08f, darkSteel);
        builder.AddCylinder(wtPos + Vector3.up * 1.1f, 0.85f, 0.85f, 1.9f, 8, steelCol, MatSteel, 0.65f);

        // Rooftop steel-truss real-typography neon billboard
        if (includeBillboard && spanW > 3.2f)
        {
            float bw = Mathf.Clamp(spanW * 0.82f, 3.2f, 5.4f);
            float bh = rng.Range(1.75f, 2.5f);
            Vector3 bp = new Vector3(roofCenter.x, roofCenter.y + 1.35f + bh * 0.5f, roofCenter.z + spanD * 0.26f);
            builder.AddStrut(new Vector3(bp.x - bw * 0.36f, roofCenter.y, bp.z), new Vector3(bp.x - bw * 0.36f, bp.y, bp.z), 0.10f, darkSteel);
            builder.AddStrut(new Vector3(bp.x + bw * 0.36f, roofCenter.y, bp.z), new Vector3(bp.x + bw * 0.36f, bp.y, bp.z), 0.10f, darkSteel);
            builder.AddStrut(new Vector3(bp.x - bw * 0.36f, roofCenter.y, bp.z - 0.9f), new Vector3(bp.x - bw * 0.36f, bp.y, bp.z), 0.07f, darkSteel);
            builder.AddStrut(new Vector3(bp.x + bw * 0.36f, roofCenter.y, bp.z - 0.9f), new Vector3(bp.x + bw * 0.36f, bp.y, bp.z), 0.07f, darkSteel);
            int hIdx = HorizMarketSigns[rng.RangeInt(0, HorizMarketSigns.Length)];
            builder.AddSignPanel(bp, Vector3.forward, bw, bh, false, hIdx, darkSteel, true, false, Vector3.zero);
            totalH = Mathf.Max(totalH, bp.y + bh * 0.5f);
        }

        // Rooftop antenna mast + red aviation beacon
        float mh = rng.Range(3.6f, 6.4f);
        Vector3 mp = new Vector3(roofCenter.x + rng.Range(-spanW * 0.2f, spanW * 0.2f), roofCenter.y, roofCenter.z + rng.Range(-spanD * 0.2f, spanD * 0.2f));
        builder.AddCylinder(mp, 0.16f, 0.05f, mh, 6, darkSteel, MatSteel, 0.75f);
        builder.AddBoxAO(mp + Vector3.up * (mh * 0.65f), new Vector3(1.6f, 0.10f, 0.10f), accentCol, MatSteel, EmOff, 0.7f, 0.9f, 0.7f);
        builder.AddBoxAO(mp + Vector3.up * (mh + 0.16f), new Vector3(0.28f, 0.28f, 0.28f), new Color(1f, 0.14f, 0.10f), MatSteel, EmBeacon, 0f, 1f, 1f);
        totalH = Mathf.Max(totalH, roofCenter.y + mh + 0.3f);
    }

    // -------------------------------------------------------------------------
    // District-Level Connections: Inter-Building Catenary Power Cables, Overhead Pipe Bridges & Street Poles
    // -------------------------------------------------------------------------
    void BuildDistrictConnections(ref DetRng rng, Func<float, float, float> sampleTerrainY, Material mat, IReadOnlyList<Rect> excludedZoneRects = null, IReadOnlyList<Vector2> excludedUnitPoints = null)
    {
        if (buildings.Count < 2) return;
        districtConnBuilder.Clear();

        Color cableCol = new Color(0.035f, 0.038f, 0.048f);
        Color bridgeSteel = new Color(0.11f, 0.12f, 0.14f);
        Color bridgePipe = new Color(0.32f, 0.18f, 0.10f);
        Color darkSteel = new Color(0.065f, 0.072f, 0.082f);

        int[] connPerBld = new int[buildings.Count];
        for (int i = 0; i < buildings.Count; i++)
        {
            if (connPerBld[i] >= 2) continue;
            var a = buildings[i];
            int bestJ = -1;
            float bestD2 = float.MaxValue;

            for (int j = i + 1; j < buildings.Count; j++)
            {
                if (connPerBld[j] >= 2) continue;
                var b = buildings[j];
                float dx = b.Center.x - a.Center.x;
                float dz = b.Center.z - a.Center.z;
                float d2 = dx * dx + dz * dz;
                if (d2 >= 100f && d2 <= 784f && d2 < bestD2)
                {
                    bestD2 = d2;
                    bestJ = j;
                }
            }

            if (bestJ < 0) continue;
            var nb = buildings[bestJ];
            connPerBld[i]++;
            connPerBld[bestJ]++;

            float dist = Mathf.Sqrt(bestD2);
            Vector3 dir = (new Vector3(nb.Center.x, 0f, nb.Center.z) - new Vector3(a.Center.x, 0f, a.Center.z)).normalized;
            Vector3 perp = new Vector3(-dir.z, 0f, dir.x);

            float yA = a.Center.y + Mathf.Clamp(a.Height * 0.58f, 9.2f, 15.0f);
            float yB = nb.Center.y + Mathf.Clamp(nb.Height * 0.58f, 9.2f, 15.0f);
            Vector3 pA = new Vector3(a.Center.x, yA, a.Center.z) + dir * (Mathf.Min(a.HalfW, a.HalfD) * 0.85f);
            Vector3 pB = new Vector3(nb.Center.x, yB, nb.Center.z) - dir * (Mathf.Min(nb.HalfW, nb.HalfD) * 0.85f);

            // Overhead draped power/data cable bundle (safe height & gentle sag so never clips sand/tanks)
            int lines = rng.RangeInt(2, 4);
            for (int c = 0; c < lines; c++)
            {
                float off = (c - (lines - 1) * 0.5f) * 0.45f;
                float maxSag = Mathf.Max(0.45f, Mathf.Min(yA, yB) - Mathf.Max(a.Center.y, nb.Center.y) - 6.0f);
                float sag = Mathf.Min(dist * rng.Range(0.06f, 0.10f), maxSag);
                districtConnBuilder.AddCatenaryCable(pA + perp * off, pB + perp * off, sag, 0.055f, 6, cableCol);
            }

            // 22% of close neighbors get a high-clearance industrial overhead pipe bridge connecting wall-to-wall
            if (dist < 22f && rng.Chance(0.24f))
            {
                float byA = a.Center.y + Mathf.Clamp(a.Height * 0.62f, 10.2f, 13.8f);
                float byB = nb.Center.y + Mathf.Clamp(nb.Height * 0.62f, 10.2f, 13.8f);
                float by = (byA + byB) * 0.5f;
                Vector3 bp0 = new Vector3(a.Center.x, by, a.Center.z) + dir * (Mathf.Min(a.HalfW, a.HalfD) * 0.45f);
                Vector3 bp1 = new Vector3(nb.Center.x, by, nb.Center.z) - dir * (Mathf.Min(nb.HalfW, nb.HalfD) * 0.45f);
                districtConnBuilder.AddPipePath(new[] { bp0 + perp * 0.45f, bp1 + perp * 0.45f }, 0.24f, 6, bridgePipe, darkSteel);
                districtConnBuilder.AddPipePath(new[] { bp0 - perp * 0.45f, bp1 - perp * 0.45f }, 0.18f, 6, bridgeSteel, darkSteel);
                districtConnBuilder.AddStrut(bp0 + Vector3.up * 0.65f, bp1 + Vector3.up * 0.65f, 0.08f, darkSteel);
            }
        }

        // Cyberpunk street utility poles alongside outer buildings draping cables into facades
        int poleStep = Mathf.Max(2, buildings.Count / 16);
        for (int i = 0; i < buildings.Count; i += poleStep)
        {
            var b = buildings[i];
            float ang = rng.Range(0f, Mathf.PI * 2f);
            float rad = Mathf.Max(b.HalfW, b.HalfD) + rng.Range(2.4f, 3.8f);
            float px = b.Center.x + Mathf.Cos(ang) * rad;
            float pz = b.Center.z + Mathf.Sin(ang) * rad;

            Stage9ARtsBootstrap.SampleGroundSurface(px, pz, out _, out _, out bool isRoad);
            if (isRoad || IsPointInExcludedZones(new Vector2(px, pz), 2.5f, 6.5f, excludedZoneRects, excludedUnitPoints)) continue;

            float py = sampleTerrainY(px, pz);
            float poleH = rng.Range(8.5f, 10.5f);
            Vector3 pBase = new Vector3(px, py - 0.5f, pz);
            districtConnBuilder.AddCylinder(pBase, 0.18f, 0.12f, poleH + 0.5f, 6, darkSteel, MatSteel, 0.7f);
            // Cross-arm + small glowing street beacon
            Vector3 toBld = (new Vector3(b.Center.x, 0f, b.Center.z) - new Vector3(px, 0f, pz)).normalized;
            Vector3 side = new Vector3(-toBld.z, 0f, toBld.x);
            Vector3 poleTop = new Vector3(px, py + poleH - 0.35f, pz);
            districtConnBuilder.AddStrut(poleTop - side * 1.1f, poleTop + side * 1.1f, 0.06f, bridgeSteel);
            districtConnBuilder.AddBoxAO(poleTop + toBld * 0.45f, new Vector3(0.35f, 0.16f, 0.35f), new Color(1.0f, 0.62f, 0.14f), MatSteel, EmDirectNeon, 0f, 1f, 1f);

            // Sagging feeder cables from pole into building wall
            Vector3 bAttach = new Vector3(b.Center.x, b.Center.y + Mathf.Min(b.Height * 0.6f, 9.5f), b.Center.z) - toBld * (Mathf.Min(b.HalfW, b.HalfD) * 0.75f);
            districtConnBuilder.AddCatenaryCable(poleTop - side * 0.7f, bAttach - side * 0.6f, 0.75f, 0.045f, 5, cableCol);
            districtConnBuilder.AddCatenaryCable(poleTop + side * 0.7f, bAttach + side * 0.6f, 0.85f, 0.045f, 5, cableCol);
        }

        if (districtConnBuilder.TriCount > 0)
        {
            connectionsMesh = districtConnBuilder.Bake("Stage9F_DistrictConnections");
            connectionsGo = new GameObject("Stage9F_DistrictConnections");
            connectionsGo.transform.SetParent(districtRoot.transform, false);
            connectionsGo.layer = Stage8Layers.Solid;
            var mf = connectionsGo.AddComponent<MeshFilter>();
            mf.sharedMesh = connectionsMesh;
            var mr = connectionsGo.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;
            TotalTriangles += districtConnBuilder.TriCount;
        }
    }

    static void StampBuildingToGrid(SimMapGrid grid, in BuildingRecord b)
    {
        grid.HasBuildings = true;
        float cos = Mathf.Cos(-b.YawDeg * Mathf.Deg2Rad);
        float sin = Mathf.Sin(-b.YawDeg * Mathf.Deg2Rad);
        float boundR = Mathf.Sqrt(b.HalfW * b.HalfW + b.HalfD * b.HalfD) + 2.5f;
        int minCx = Mathf.Max(0, grid.WorldToCellX(Fix32.FromMilli((int)((b.Center.x - boundR) * 1000f))));
        int maxCx = Mathf.Min(grid.Width - 1, grid.WorldToCellX(Fix32.FromMilli((int)((b.Center.x + boundR) * 1000f))));
        int minCz = Mathf.Max(0, grid.WorldToCellZ(Fix32.FromMilli((int)((b.Center.z - boundR) * 1000f))));
        int maxCz = Mathf.Min(grid.Height - 1, grid.WorldToCellZ(Fix32.FromMilli((int)((b.Center.z + boundR) * 1000f))));

        for (int cz = minCz; cz <= maxCz; cz++)
        {
            for (int cx = minCx; cx <= maxCx; cx++)
            {
                FixVec2 cellW = grid.CellCenterWorld(cx, cz);
                float dx = cellW.X.Raw / 65536f - b.Center.x;
                float dz = cellW.Z.Raw / 65536f - b.Center.z;
                float lx = Mathf.Abs(dx * cos - dz * sin);
                float lz = Mathf.Abs(dx * sin + dz * cos);
                if (lx <= b.HalfW + 0.25f && lz <= b.HalfD + 0.25f)
                {
                    grid.StaticFlags[cz * grid.Width + cx] |= (byte)(SimMapGrid.FlagSolidObstacle | SimMapGrid.FlagBuilding);
                }
            }
        }
    }

    static void SealUnreachablePockets(SimMapGrid grid)
    {
        int w = grid.Width;
        int h = grid.Height;
        int total = w * h;
        var compId = new int[total];
        var queue = new int[total];
        int nextComp = 1;
        int mainComp = 0;
        int mainCount = 0;

        for (int cz = 0; cz < h; cz++)
        {
            for (int cx = 0; cx < w; cx++)
            {
                int startIdx = cz * w + cx;
                if (compId[startIdx] != 0 || grid.IsStaticBlocked(cx, cz))
                    continue;

                int cid = nextComp++;
                int head = 0, tail = 0;
                compId[startIdx] = cid;
                queue[tail++] = startIdx;

                while (head < tail)
                {
                    int idx = queue[head++];
                    int x = idx % w;
                    int z = idx / w;

                    if (x > 0)
                    {
                        int n = idx - 1;
                        if (compId[n] == 0 && !grid.IsStaticBlocked(x - 1, z)) { compId[n] = cid; queue[tail++] = n; }
                    }
                    if (x + 1 < w)
                    {
                        int n = idx + 1;
                        if (compId[n] == 0 && !grid.IsStaticBlocked(x + 1, z)) { compId[n] = cid; queue[tail++] = n; }
                    }
                    if (z > 0)
                    {
                        int n = idx - w;
                        if (compId[n] == 0 && !grid.IsStaticBlocked(x, z - 1)) { compId[n] = cid; queue[tail++] = n; }
                    }
                    if (z + 1 < h)
                    {
                        int n = idx + w;
                        if (compId[n] == 0 && !grid.IsStaticBlocked(x, z + 1)) { compId[n] = cid; queue[tail++] = n; }
                    }
                }

                if (tail > mainCount)
                {
                    mainCount = tail;
                    mainComp = cid;
                }
            }
        }

        if (mainComp == 0) return;
        for (int i = 0; i < total; i++)
        {
            if (compId[i] != 0 && compId[i] != mainComp &&
                (grid.StaticFlags[i] & (SimMapGrid.FlagBlockMove | SimMapGrid.FlagInflatedMove)) == 0)
            {
                grid.StaticFlags[i] |= (byte)(SimMapGrid.FlagInflatedMove | SimMapGrid.FlagBuilding);
            }
        }
    }
}
