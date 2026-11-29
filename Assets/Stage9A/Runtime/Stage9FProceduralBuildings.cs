using System;
using System.Collections.Generic;
using Dwd.SimCore;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Stage 9F: Runtime shape-grammar procedural Low-Poly CYBERPUNK building & city district generator.
/// Generates arbitrary numbers of richly detailed, cohesive cyberpunk megastructures:
///   0. MegaArcology  — Tapered brutalist monolith, mechanical floor, diagonal exoskeleton, neon billboards
///   1. NeonHabBlock  — Stacked cantilevered housing pods, steel catwalk balconies, riser pipes, shop awnings
///   2. CorpSpire     — Chamfered glass curtain-wall tower, glowing crown ring, sky-deck pad, twin spires
///   3. CyberRefinery — Armored industrial reactor hall, glowing coolant condensers, pipe bridges, exhaust stacks
///   4. MarketBazaar  — Stepped neon street-market block, overhanging glowing canopies, rooftop holo-billboard
///   5. DataCitadel   — Armored server fortress, vertical glowing status slits, heavy buttresses, radar dome
/// Every building bakes into 1 static Mesh (1 Draw Call) and stamps its footprint into SimMapGrid.
/// </summary>
public sealed class Stage9FCityDistrict
{
    public enum BuildingArchetype
    {
        MegaArcology = 0,
        NeonHabBlock = 1,
        CorpSpire = 2,
        CyberRefinery = 3,
        MarketBazaar = 4,
        DataCitadel = 5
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

    sealed class FlatMeshBuilder
    {
        readonly List<Vector3> verts = new List<Vector3>(4096);
        readonly List<Vector3> norms = new List<Vector3>(4096);
        readonly List<Color32> cols = new List<Color32>(4096);
        readonly List<Vector4> uvs = new List<Vector4>(4096);
        readonly List<int> tris = new List<int>(4096);

        public int TriCount => tris.Count / 3;

        public void Clear()
        {
            verts.Clear(); norms.Clear(); cols.Clear(); uvs.Clear(); tris.Clear();
        }

        public void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color col, float winMask = 0f, float emCode = 0f, float metallic = 0f)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            if (n.sqrMagnitude < 1e-10f) return;
            n.Normalize();
            Color32 c32 = col;
            int i = verts.Count;
            verts.Add(a); verts.Add(b); verts.Add(c); verts.Add(d);
            norms.Add(n); norms.Add(n); norms.Add(n); norms.Add(n);
            cols.Add(c32); cols.Add(c32); cols.Add(c32); cols.Add(c32);
            uvs.Add(new Vector4(winMask, emCode, a.y, metallic));
            uvs.Add(new Vector4(winMask, emCode, b.y, metallic));
            uvs.Add(new Vector4(winMask, emCode, c.y, metallic));
            uvs.Add(new Vector4(winMask, emCode, d.y, metallic));
            tris.Add(i); tris.Add(i + 1); tris.Add(i + 2);
            tris.Add(i); tris.Add(i + 2); tris.Add(i + 3);
        }

        public void AddTri(Vector3 a, Vector3 b, Vector3 c, Color col, float winMask = 0f, float emCode = 0f, float metallic = 0f)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            if (n.sqrMagnitude < 1e-10f) return;
            n.Normalize();
            Color32 c32 = col;
            int i = verts.Count;
            verts.Add(a); verts.Add(b); verts.Add(c);
            norms.Add(n); norms.Add(n); norms.Add(n);
            cols.Add(c32); cols.Add(c32); cols.Add(c32);
            uvs.Add(new Vector4(winMask, emCode, a.y, metallic));
            uvs.Add(new Vector4(winMask, emCode, b.y, metallic));
            uvs.Add(new Vector4(winMask, emCode, c.y, metallic));
            tris.Add(i); tris.Add(i + 1); tris.Add(i + 2);
        }

        public void AddBox(Vector3 center, Vector3 size, Color col, float winMask = 0f, float emCode = 0f, float metallic = 0f, bool skipBottom = true)
        {
            float hx = size.x * 0.5f, hy = size.y * 0.5f, hz = size.z * 0.5f;
            float x0 = center.x - hx, x1 = center.x + hx;
            float y0 = center.y - hy, y1 = center.y + hy;
            float z0 = center.z - hz, z1 = center.z + hz;

            AddQuad(new Vector3(x0, y1, z0), new Vector3(x0, y1, z1), new Vector3(x1, y1, z1), new Vector3(x1, y1, z0), col, winMask, emCode, metallic);
            if (!skipBottom)
                AddQuad(new Vector3(x0, y0, z1), new Vector3(x0, y0, z0), new Vector3(x1, y0, z0), new Vector3(x1, y0, z1), col, winMask, emCode, metallic);
            AddQuad(new Vector3(x1, y0, z1), new Vector3(x1, y1, z1), new Vector3(x0, y1, z1), new Vector3(x0, y0, z1), col, winMask, emCode, metallic);
            AddQuad(new Vector3(x0, y0, z0), new Vector3(x0, y1, z0), new Vector3(x1, y1, z0), new Vector3(x1, y0, z0), col, winMask, emCode, metallic);
            AddQuad(new Vector3(x1, y0, z0), new Vector3(x1, y1, z0), new Vector3(x1, y1, z1), new Vector3(x1, y0, z1), col, winMask, emCode, metallic);
            AddQuad(new Vector3(x0, y0, z1), new Vector3(x0, y1, z1), new Vector3(x0, y1, z0), new Vector3(x0, y0, z0), col, winMask, emCode, metallic);
        }

        /// <summary>
        /// Adds a tapered frustum (brutalist / arcology sloped massing) from y0 to y1.
        /// </summary>
        public void AddFrustum(Vector3 baseCenter, float botW, float botD, float topW, float topD, float height, Color col, float metallic = 0.2f)
        {
            float y0 = baseCenter.y, y1 = baseCenter.y + height;
            float bx0 = baseCenter.x - botW * 0.5f, bx1 = baseCenter.x + botW * 0.5f;
            float bz0 = baseCenter.z - botD * 0.5f, bz1 = baseCenter.z + botD * 0.5f;
            float tx0 = baseCenter.x - topW * 0.5f, tx1 = baseCenter.x + topW * 0.5f;
            float tz0 = baseCenter.z - topD * 0.5f, tz1 = baseCenter.z + topD * 0.5f;

            // Top
            AddQuad(new Vector3(tx0, y1, tz0), new Vector3(tx0, y1, tz1), new Vector3(tx1, y1, tz1), new Vector3(tx1, y1, tz0), col, 0f, 0f, metallic);
            // +Z
            AddQuad(new Vector3(bx1, y0, bz1), new Vector3(tx1, y1, tz1), new Vector3(tx0, y1, tz1), new Vector3(bx0, y0, bz1), col, 0f, 0f, metallic);
            // -Z
            AddQuad(new Vector3(bx0, y0, bz0), new Vector3(tx0, y1, tz0), new Vector3(tx1, y1, tz0), new Vector3(bx1, y0, bz0), col, 0f, 0f, metallic);
            // +X
            AddQuad(new Vector3(bx1, y0, bz0), new Vector3(tx1, y1, tz0), new Vector3(tx1, y1, tz1), new Vector3(bx1, y0, bz1), col, 0f, 0f, metallic);
            // -X
            AddQuad(new Vector3(bx0, y0, bz1), new Vector3(tx0, y1, tz1), new Vector3(tx0, y1, tz0), new Vector3(bx0, y0, bz0), col, 0f, 0f, metallic);
        }

        /// <summary>
        /// Adds an octagonal chamfered prism (signature cyberpunk corp-tower silhouette).
        /// </summary>
        public void AddChamferedBox(Vector3 baseCenter, float w, float d, float height, float chamfer, Color col, float winMask = 0f, float emCode = 0f, float metallic = 0.35f)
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
                AddQuad(b0, t0, t1, b1, col, winMask, emCode, metallic);
                AddTri(topC, t0, t1, col, winMask, emCode, metallic);
            }
        }

        public void AddCylinder(Vector3 baseCenter, float radiusBottom, float radiusTop, float height, int segs, Color col, float metallic = 0.45f, float emCode = 0f, bool capTop = true)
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
                AddQuad(b1, t1, t0, b0, col, 0f, emCode, metallic);
                if (capTop && radiusTop > 0.01f)
                    AddTri(topCenter, t1, t0, col, 0f, emCode, metallic);
            }
        }

        public void AddStrut(Vector3 p0, Vector3 p1, float radius, Color col, float metallic = 0.6f)
        {
            Vector3 d = p1 - p0;
            float len = d.magnitude;
            if (len < 1e-4f) return;
            Vector3 fwd = d / len;
            Vector3 side = Vector3.Cross(fwd, Mathf.Abs(fwd.y) > 0.95f ? Vector3.right : Vector3.up).normalized * radius;
            Vector3 up = Vector3.Cross(side, fwd).normalized * radius;

            Vector3[] r0 = { p0 + side + up, p0 - side + up, p0 - side - up, p0 + side - up };
            Vector3[] r1 = { p1 + side + up, p1 - side + up, p1 - side - up, p1 + side - up };
            for (int i = 0; i < 4; i++)
            {
                int ni = (i + 1) % 4;
                AddQuad(r0[i], r1[i], r1[ni], r0[ni], col, 0f, 0f, metallic);
            }
        }

        public void AddRecessedWindow(Vector3 wallCenter, Vector3 faceNormal, Vector3 rightDir, float winW, float winH, float recessDepth, Color frameCol, Color glassCol, float litSeed, bool addDivider = false)
        {
            Vector3 up = Vector3.up;
            float hw = winW * 0.5f, hh = winH * 0.5f;
            float ft = 0.10f;
            Vector3 cIn = wallCenter + faceNormal * 0.045f;
            Vector3 cOut = wallCenter + faceNormal * (0.045f + Mathf.Max(0.12f, recessDepth));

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

            AddQuad(iBL, iTL, iTR, iBR, glassCol, 1.0f, litSeed, 0.25f);
            AddQuad(fTL, iTL, iTR, fTR, frameCol, 0f, 0f, 0.35f);
            AddQuad(iBL, fBL, fBR, iBR, frameCol, 0f, 0f, 0.35f);
            AddQuad(fBL, fTL, iTL, iBL, frameCol, 0f, 0f, 0.35f);
            AddQuad(iBR, iTR, fTR, fBR, frameCol, 0f, 0f, 0.35f);

            AddQuad(oTL, fTL, fTR, oTR, frameCol, 0f, 0f, 0.35f);
            AddQuad(fBL, oBL, oBR, fBR, frameCol, 0f, 0f, 0.35f);
            AddQuad(oBL, oTL, fTL, fBL, frameCol, 0f, 0f, 0.35f);
            AddQuad(fBR, fTR, oTR, oBR, frameCol, 0f, 0f, 0.35f);

            if (addDivider)
            {
                Vector3 mulSize = new Vector3(
                    Mathf.Abs(rightDir.x) * 0.09f + Mathf.Abs(faceNormal.x) * 0.14f,
                    winH,
                    Mathf.Abs(rightDir.z) * 0.09f + Mathf.Abs(faceNormal.z) * 0.14f);
                AddBox(wallCenter + faceNormal * 0.11f, mulSize, frameCol, 0f, 0f, 0.45f);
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
            m.SetTriangles(tris, 0, true);
            m.RecalculateBounds();
            return m;
        }
    }

    // Blade Runner 2049 / Desert Cyberpunk monolithic color palettes (linear PBR calibrated)
    static readonly Color[] HullPalettes =
    {
        new Color(0.14f, 0.16f, 0.19f), // dark gunmetal concrete
        new Color(0.19f, 0.21f, 0.24f), // charcoal alloy
        new Color(0.24f, 0.22f, 0.20f), // dark brutalist basalt
        new Color(0.16f, 0.21f, 0.24f), // deep cyber slate-blue
        new Color(0.28f, 0.24f, 0.20f), // weathered desert monolith
        new Color(0.22f, 0.18f, 0.18f), // oxidized dark iron
    };

    static readonly Color[] TrimPalettes =
    {
        new Color(0.09f, 0.10f, 0.12f), // obsidian exoskeleton steel
        new Color(0.32f, 0.35f, 0.38f), // brushed titanium rib
        new Color(0.46f, 0.24f, 0.12f), // industrial hazard rust-orange
        new Color(0.18f, 0.26f, 0.28f), // dark cyber teal armor
    };

    static readonly Color[] AccentPalettes =
    {
        new Color(0.58f, 0.26f, 0.08f), // warning amber stripe
        new Color(0.14f, 0.42f, 0.48f), // corp cyan panel
        new Color(0.48f, 0.14f, 0.24f), // syndicate crimson
        new Color(0.36f, 0.40f, 0.44f), // chrome alloy band
    };

    // Emissive codes matching Stage8F_Building.shader: 3=cyan, 4=magenta, 5=amber, 6=acid-teal
    static readonly float[] NeonCodes = { 3.0f, 4.0f, 5.0f, 6.0f };
    static readonly Color[] NeonColors =
    {
        new Color(0.10f, 0.85f, 1.00f),
        new Color(1.00f, 0.16f, 0.62f),
        new Color(1.00f, 0.58f, 0.10f),
        new Color(0.14f, 0.95f, 0.56f),
    };

    readonly List<BuildingRecord> buildings = new List<BuildingRecord>(256);
    readonly FlatMeshBuilder builder = new FlatMeshBuilder();
    GameObject districtRoot;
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
        TotalTriangles = 0;

        if (grid != null && cleanGridSnapshot != null && cleanGridSnapshot.Length == grid.StaticFlags.Length)
        {
            Array.Copy(cleanGridSnapshot, grid.StaticFlags, cleanGridSnapshot.Length);
        }
    }

    public void BuildDistrict(
        uint seed,
        int targetCount,
        Func<float, float, float> sampleTerrainY,
        SimMapGrid grid = null,
        byte[] cleanGridSnapshot = null,
        Transform parent = null)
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

        float blockPitchX = targetCount <= 40 ? 27f : (targetCount <= 100 ? 23f : 20f);
        float blockPitchZ = targetCount <= 40 ? 27f : (targetCount <= 100 ? 23f : 20f);
        float avenueEvery = 3f;

        var candidates = new List<(Vector2 pos, float maxW, float maxD, float yaw, float distScore)>(512);
        Vector2 cityCenter = new Vector2(28f + rng.Range(-10f, 10f), -68f + rng.Range(-8f, 8f));
        float gridAngleDeg = rng.Range(-14f, 14f);
        float rad = gridAngleDeg * Mathf.Deg2Rad;
        Vector2 axX = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
        Vector2 axZ = new Vector2(-axX.y, axX.x);

        int halfSpan = targetCount <= 40 ? 5 : (targetCount <= 100 ? 7 : 10);
        for (int gz = -halfSpan; gz <= halfSpan; gz++)
        {
            for (int gx = -halfSpan; gx <= halfSpan; gx++)
            {
                float aveOffX = Mathf.Floor(gx / avenueEvery) * 7.5f;
                float aveOffZ = Mathf.Floor(gz / avenueEvery) * 7.5f;
                float lx = gx * blockPitchX + aveOffX + rng.Range(-2.0f, 2.0f);
                float lz = gz * blockPitchZ + aveOffZ + rng.Range(-2.0f, 2.0f);
                Vector2 wp = cityCenter + axX * lx + axZ * lz;

                if (wp.x < -135f || wp.x > 135f || wp.y < -148f || wp.y > 95f) continue;
                if (Vector2.Distance(wp, new Vector2(-11.0f, -6.7f)) < 43.5f) continue;
                if (Vector2.Distance(wp, new Vector2(2.0f, -50.0f)) < 21.0f) continue;
                if (Vector2.Distance(wp, new Vector2(-14.0f, -34.0f)) < 14.0f) continue;

                if (grid != null)
                {
                    int cx = grid.WorldToCellX(Fix32.FromMilli((int)(wp.x * 1000f)));
                    int cz = grid.WorldToCellZ(Fix32.FromMilli((int)(wp.y * 1000f)));
                    if (!grid.InBounds(cx, cz) || grid.IsRawStaticBlocked(cx, cz) || (grid.StaticFlags[cz * grid.Width + cx] & SimMapGrid.FlagForest) != 0) continue;
                    bool cornerBlocked = false;
                    for (int ox = -4; ox <= 4; ox += 4)
                    {
                        for (int oz = -4; oz <= 4; oz += 4)
                        {
                            int tx = cx + ox, tz = cz + oz;
                            if (!grid.InBounds(tx, tz) || grid.IsRawStaticBlocked(tx, tz) || (grid.StaticFlags[tz * grid.Width + tx] & SimMapGrid.FlagForest) != 0)
                            { cornerBlocked = true; break; }
                        }
                        if (cornerBlocked) break;
                    }
                    if (cornerBlocked) continue;
                }

                bool hitsRoad = false;
                for (int rx = -1; rx <= 1 && !hitsRoad; rx++)
                {
                    for (int rz = -1; rz <= 1 && !hitsRoad; rz++)
                    {
                        Stage9ARtsBootstrap.SampleGroundSurface(wp.x + rx * 7.5f, wp.y + rz * 7.5f, out _, out _, out bool isRoad);
                        if (isRoad) hitsRoad = true;
                    }
                }
                if (hitsRoad) continue;

                float y0 = sampleTerrainY(wp.x, wp.y);
                float yX = sampleTerrainY(wp.x + 5f, wp.y);
                float yZ = sampleTerrainY(wp.x, wp.y + 5f);
                if (Mathf.Abs(yX - y0) > 2.4f || Mathf.Abs(yZ - y0) > 2.4f) continue;

                float maxW = Mathf.Clamp(blockPitchX - 10.5f, 8.0f, 15.5f);
                float maxD = Mathf.Clamp(blockPitchZ - 10.5f, 8.0f, 15.5f);
                float yaw = gridAngleDeg + rng.RangeInt(0, 4) * 90f;
                float dist = Vector2.Distance(wp, cityCenter) + rng.Range(0f, 16f);
                candidates.Add((wp, maxW, maxD, yaw, dist));
            }
        }

        candidates.Sort((a, b) => a.distScore.CompareTo(b.distScore));

        int placed = 0;
        for (int i = 0; i < candidates.Count && placed < TargetCount; i++)
        {
            var cand = candidates[i];
            bool overlaps = false;
            for (int j = 0; j < buildings.Count; j++)
            {
                var eb = buildings[j];
                float minDist = Mathf.Max(cand.maxW, cand.maxD) * 0.55f + Mathf.Max(eb.HalfW, eb.HalfD) + 4.2f;
                float dx = cand.pos.x - eb.Center.x;
                float dz = cand.pos.y - eb.Center.z;
                if (dx * dx + dz * dz < minDist * minDist)
                {
                    overlaps = true;
                    break;
                }
            }
            if (overlaps) continue;

            float normDist = Mathf.Clamp01(cand.distScore / 95f);
            BuildingArchetype arch = PickArchetype(ref rng, normDist);
            uint bSeed = rng.NextU() ^ (uint)(placed * 2654435761u);
            var rec = SpawnSingleBuilding(placed, arch, cand.pos, cand.maxW, cand.maxD, cand.yaw, bSeed, sampleTerrainY, mat);
            buildings.Add(rec);
            TotalTriangles += rec.TriangleCount;

            if (grid != null) StampBuildingToGrid(grid, rec);
            placed++;
        }
    }

    static BuildingArchetype PickArchetype(ref DetRng rng, float normDist)
    {
        float r = rng.NextF();
        if (normDist < 0.45f)
        {
            if (r < 0.24f) return BuildingArchetype.MegaArcology;
            if (r < 0.48f) return BuildingArchetype.CorpSpire;
            if (r < 0.72f) return BuildingArchetype.NeonHabBlock;
            if (r < 0.88f) return BuildingArchetype.MarketBazaar;
            return BuildingArchetype.DataCitadel;
        }
        else
        {
            if (r < 0.24f) return BuildingArchetype.CyberRefinery;
            if (r < 0.46f) return BuildingArchetype.NeonHabBlock;
            if (r < 0.66f) return BuildingArchetype.MarketBazaar;
            if (r < 0.84f) return BuildingArchetype.DataCitadel;
            return BuildingArchetype.MegaArcology;
        }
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

        Color hullCol = TintColor(HullPalettes[rng.RangeInt(0, HullPalettes.Length)], ref rng, 0.03f);
        Color trimCol = TintColor(TrimPalettes[rng.RangeInt(0, TrimPalettes.Length)], ref rng, 0.03f);
        Color accentCol = TintColor(AccentPalettes[rng.RangeInt(0, AccentPalettes.Length)], ref rng, 0.04f);
        Color glassCol = Color.Lerp(new Color(0.03f, 0.06f, 0.11f), new Color(0.06f, 0.10f, 0.14f), rng.NextF());
        Color darkSteel = new Color(0.11f, 0.12f, 0.14f);

        int neonIdx = rng.RangeInt(0, NeonCodes.Length);
        int neonIdx2 = (neonIdx + rng.RangeInt(1, NeonCodes.Length)) % NeonCodes.Length;
        float neonA = NeonCodes[neonIdx], neonB = NeonCodes[neonIdx2];
        Color neonColA = NeonColors[neonIdx], neonColB = NeonColors[neonIdx2];

        float w = Mathf.Clamp(rng.Range(maxW * 0.72f, maxW * 0.98f), 7.2f, maxW);
        float d = Mathf.Clamp(rng.Range(maxD * 0.72f, maxD * 0.98f), 7.2f, maxD);
        float skirt = 2.2f;
        float totalH = 12f;
        int floors = 4;

        switch (arch)
        {
            case BuildingArchetype.MegaArcology:
                BuildMegaArcology(ref rng, w, d, skirt, hullCol, trimCol, accentCol, glassCol, darkSteel, neonA, neonColA, neonB, neonColB, out floors, out totalH);
                break;
            case BuildingArchetype.NeonHabBlock:
                BuildNeonHabBlock(ref rng, w, d, skirt, hullCol, trimCol, accentCol, glassCol, darkSteel, neonA, neonColA, neonB, neonColB, out floors, out totalH);
                break;
            case BuildingArchetype.CorpSpire:
                BuildCorpSpire(ref rng, w, d, skirt, hullCol, trimCol, accentCol, glassCol, darkSteel, neonA, neonColA, neonB, neonColB, out floors, out totalH);
                break;
            case BuildingArchetype.CyberRefinery:
                BuildCyberRefinery(ref rng, w, d, skirt, hullCol, trimCol, accentCol, glassCol, darkSteel, neonA, neonColA, out floors, out totalH);
                break;
            case BuildingArchetype.MarketBazaar:
                BuildMarketBazaar(ref rng, w, d, skirt, hullCol, trimCol, accentCol, glassCol, darkSteel, neonA, neonColA, neonB, neonColB, out floors, out totalH);
                break;
            default:
                BuildDataCitadel(ref rng, w, d, skirt, hullCol, trimCol, accentCol, darkSteel, neonA, neonColA, neonB, neonColB, out floors, out totalH);
                break;
        }

        float yC = sampleTerrainY(xz.x, xz.y);
        float y0 = sampleTerrainY(xz.x - w * 0.4f, xz.y - d * 0.4f);
        float y1 = sampleTerrainY(xz.x + w * 0.4f, xz.y + d * 0.4f);
        float baseY = Mathf.Min(yC, (y0 + y1) * 0.5f) + 0.08f;

        Mesh mesh = builder.Bake($"CyberBld_{idx:D3}_{arch}");
        var go = new GameObject($"CyberBld_{idx:D3}_{arch}");
        go.transform.SetParent(districtRoot.transform, false);
        go.transform.SetPositionAndRotation(new Vector3(xz.x, baseY, xz.y), Quaternion.Euler(0f, yawDeg, 0f));
        go.layer = 0;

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
    // 1) MegaArcology: Tapered brutalist monolith + recessed mech floor + exo-bracing + giant vertical neon fins
    // -------------------------------------------------------------------------
    void BuildMegaArcology(ref DetRng rng, float w, float d, float skirt, Color hullCol, Color trimCol, Color accentCol, Color glassCol, Color darkSteel, float neonA, Color neonColA, float neonB, Color neonColB, out int floors, out float totalH)
    {
        int lowFloors = rng.RangeInt(3, 5);
        int topFloors = rng.RangeInt(3, 6);
        floors = lowFloors + topFloors + 1;
        float floorH = 3.0f;

        // Heavy sloped brutalist podium base
        float podH = 4.2f;
        builder.AddFrustum(new Vector3(0f, -skirt, 0f), w * 1.06f, d * 1.06f, w * 0.94f, d * 0.94f, podH + skirt, trimCol, 0.25f);
        AddStreetArcade(ref rng, w * 0.94f, d * 0.94f, podH, darkSteel, accentCol, neonA, neonColA);

        // Lower tier with floor-slab ledges & corner exoskeleton columns
        float lowW = w * 0.88f, lowD = d * 0.88f;
        float lowH = lowFloors * floorH;
        float lowY = podH;
        builder.AddBox(new Vector3(0f, lowY + lowH * 0.5f, 0f), new Vector3(lowW, lowH, lowD), hullCol, 0f, 0f, 0.2f);
        AddFloorLedgesAndCorners(Vector3.zero, lowW, lowD, lowY, floorH, lowFloors, darkSteel, accentCol);
        PopulateCyberWindows(ref rng, Vector3.zero, lowW, lowD, lowY, floorH, lowFloors, darkSteel, glassCol, neonA, neonColA, hasACBoxes: true);

        // Recessed mechanical/ventilation floor with glowing neon strip ring
        float mechY = lowY + lowH;
        float mechH = 2.4f;
        builder.AddBox(new Vector3(0f, mechY + mechH * 0.5f, 0f), new Vector3(lowW * 0.78f, mechH, lowD * 0.78f), darkSteel, 0f, 0f, 0.6f);
        AddNeonBeltRing(Vector3.zero, lowW * 0.82f, lowD * 0.82f, mechY + mechH * 0.5f, 0.28f, neonA, neonColA);
        // Diagonal steel exoskeleton X-braces across mechanical floor
        for (int s = -1; s <= 1; s += 2)
        {
            float zf = s * lowD * 0.44f;
            builder.AddStrut(new Vector3(-lowW * 0.42f, mechY, zf), new Vector3(0f, mechY + mechH, zf), 0.20f, trimCol, 0.65f);
            builder.AddStrut(new Vector3( lowW * 0.42f, mechY, zf), new Vector3(0f, mechY + mechH, zf), 0.20f, trimCol, 0.65f);
        }

        // Upper stepped & chamfered monolith tier
        float upY = mechY + mechH;
        float upW = lowW * rng.Range(0.72f, 0.84f), upD = lowD * rng.Range(0.72f, 0.84f);
        float upH = topFloors * floorH;
        builder.AddBox(new Vector3(0f, upY + upH * 0.5f, 0f), new Vector3(upW, upH, upD), hullCol, 0f, 0f, 0.28f);
        AddFloorLedgesAndCorners(Vector3.zero, upW, upD, upY, floorH, topFloors, darkSteel, accentCol);
        PopulateCyberWindows(ref rng, Vector3.zero, upW, upD, upY, floorH, topFloors, darkSteel, glassCol, neonB, neonColB, hasACBoxes: false);

        // Sloped cyberpunk crown cap
        float crownY = upY + upH;
        float crownH = rng.Range(2.4f, 4.0f);
        builder.AddFrustum(new Vector3(0f, crownY, 0f), upW + 0.4f, upD + 0.4f, upW * 0.65f, upD * 0.65f, crownH, trimCol, 0.45f);
        AddNeonBeltRing(Vector3.zero, upW * 0.72f, upD * 0.72f, crownY + crownH - 0.35f, 0.26f, neonB, neonColB);

        // Giant vertical hanging cyberpunk neon signboard fin on 2 faces
        AddVerticalNeonSign(new Vector3(lowW * 0.5f + 0.55f, lowY + lowH * 0.65f, rng.Range(-lowD * 0.25f, lowD * 0.25f)), Vector3.right, 1.15f, lowH * 0.75f, darkSteel, neonA, neonColA);
        AddVerticalNeonSign(new Vector3(rng.Range(-upW * 0.25f, upW * 0.25f), upY + upH * 0.55f, upD * 0.5f + 0.55f), Vector3.forward, 1.05f, upH * 0.65f, darkSteel, neonB, neonColB);

        // Exterior riser conduit bundle
        AddExteriorPipeBundle(new Vector3(-lowW * 0.5f - 0.22f, 0f, 0f), lowY + lowH, darkSteel, accentCol);

        // Rooftop communications array & HVAC deck
        totalH = crownY + crownH;
        AddCyberRooftopCluster(ref rng, new Vector3(0f, totalH, 0f), upW * 0.58f, upD * 0.58f, darkSteel, trimCol, accentCol, neonA, neonColA, includeSpire: true, includeHoloBillboard: rng.Chance(0.6f));
    }

    // -------------------------------------------------------------------------
    // 2) NeonHabBlock: Stacked modular cantilevered pods + steel catwalk balconies + dense pipes & awnings
    // -------------------------------------------------------------------------
    void BuildNeonHabBlock(ref DetRng rng, float w, float d, float skirt, Color hullCol, Color trimCol, Color accentCol, Color glassCol, Color darkSteel, float neonA, Color neonColA, float neonB, Color neonColB, out int floors, out float totalH)
    {
        floors = rng.RangeInt(4, 7);
        float floorH = 2.9f;
        float groundH = 3.8f;
        totalH = groundH + (floors - 1) * floorH;

        float coreW = w * 0.80f, coreD = d * 0.78f;
        // Ground shopfront plinth + overhanging glowing street awning
        builder.AddBox(new Vector3(0f, (groundH - skirt) * 0.5f, 0f), new Vector3(coreW + 0.6f, groundH + skirt, coreD + 0.6f), trimCol, 0f, 0f, 0.25f);
        AddStreetArcade(ref rng, coreW + 0.6f, coreD + 0.6f, groundH, darkSteel, accentCol, neonA, neonColA);

        // Core structural shaft
        builder.AddBox(new Vector3(0f, groundH + (totalH - groundH) * 0.5f, 0f), new Vector3(coreW, totalH - groundH, coreD), hullCol, 0f, 0f, 0.22f);
        AddFloorLedgesAndCorners(Vector3.zero, coreW, coreD, groundH, floorH, floors - 1, darkSteel, accentCol);
        PopulateCyberWindows(ref rng, Vector3.zero, coreW, coreD, groundH, floorH, floors - 1, darkSteel, glassCol, neonA, neonColA, hasACBoxes: true);

        // 3–5 Protruding cantilevered modular residential pods (signature Kowloon / Cyberpunk silhouette!)
        int podCnt = rng.RangeInt(3, 6);
        for (int p = 0; p < podCnt; p++)
        {
            int pf = rng.RangeInt(0, floors - 1);
            float py = groundH + pf * floorH + floorH * 0.5f;
            int side = p % 4;
            float pw = rng.Range(2.8f, 4.4f);
            float pd = rng.Range(1.4f, 2.3f);
            float ph = floorH * rng.Range(0.84f, 0.94f);
            Vector3 pc;
            Vector3 pSize;
            Vector3 faceN, rightD;
            if (side == 0) { pc = new Vector3(rng.Range(-coreW * 0.25f, coreW * 0.25f), py, coreD * 0.5f + pd * 0.45f); pSize = new Vector3(pw, ph, pd); faceN = Vector3.forward; rightD = Vector3.left; }
            else if (side == 1) { pc = new Vector3(rng.Range(-coreW * 0.25f, coreW * 0.25f), py, -coreD * 0.5f - pd * 0.45f); pSize = new Vector3(pw, ph, pd); faceN = Vector3.back; rightD = Vector3.right; }
            else if (side == 2) { pc = new Vector3(coreW * 0.5f + pd * 0.45f, py, rng.Range(-coreD * 0.25f, coreD * 0.25f)); pSize = new Vector3(pd, ph, pw); faceN = Vector3.right; rightD = Vector3.forward; }
            else { pc = new Vector3(-coreW * 0.5f - pd * 0.45f, py, rng.Range(-coreD * 0.25f, coreD * 0.25f)); pSize = new Vector3(pd, ph, pw); faceN = Vector3.left; rightD = Vector3.back; }

            Color podCol = (p % 2 == 0) ? trimCol : accentCol;
            builder.AddBox(pc, pSize, podCol, 0f, 0f, 0.35f, skipBottom: false);
            // Underside steel support struts
            builder.AddBox(pc - Vector3.up * (ph * 0.5f + 0.12f), new Vector3(pSize.x * 0.85f, 0.24f, pSize.z * 0.85f), darkSteel, 0f, 0f, 0.6f, skipBottom: false);
            // Wide horizontal window on cantilevered pod
            float lit = rng.Chance(0.65f) ? rng.Range(0.18f, 0.96f) : 0f;
            builder.AddRecessedWindow(pc + faceN * (pd * 0.5f), faceN, rightD, pw * 0.72f, ph * 0.52f, 0.16f, darkSteel, glassCol, lit, addDivider: true);
        }

        // Exterior catwalk balcony railings + hanging neon signs + vertical riser pipes
        AddVerticalNeonSign(new Vector3(coreW * 0.5f + 0.65f, groundH + 4.5f, coreD * 0.25f), Vector3.right, 0.95f, 6.2f, darkSteel, neonB, neonColB);
        AddExteriorPipeBundle(new Vector3(-coreW * 0.5f - 0.25f, 0f, -coreD * 0.25f), totalH, darkSteel, accentCol);
        AddExteriorPipeBundle(new Vector3(coreW * 0.25f, 0f, -coreD * 0.5f - 0.25f), totalH * 0.85f, darkSteel, trimCol);

        // Roof parapet + crowded hab rooftop (water tank, AC farm, billboard, dish)
        builder.AddBox(new Vector3(0f, totalH + 0.35f, 0f), new Vector3(coreW + 0.45f, 0.70f, coreD + 0.45f), darkSteel, 0f, 0f, 0.45f);
        AddCyberRooftopCluster(ref rng, new Vector3(0f, totalH + 0.35f, 0f), coreW * 0.82f, coreD * 0.82f, darkSteel, trimCol, accentCol, neonA, neonColA, includeSpire: rng.Chance(0.5f), includeHoloBillboard: true);
    }

    // -------------------------------------------------------------------------
    // 3) CorpSpire: Octagonal chamfered glass curtain-wall tower + glowing crown ring + sky-deck + twin spires
    // -------------------------------------------------------------------------
    void BuildCorpSpire(ref DetRng rng, float w, float d, float skirt, Color hullCol, Color trimCol, Color accentCol, Color glassCol, Color darkSteel, float neonA, Color neonColA, float neonB, Color neonColB, out int floors, out float totalH)
    {
        floors = rng.RangeInt(6, 10);
        float floorH = 3.2f;
        float podH = 4.6f;
        float tw = w * 0.76f, td = d * 0.76f;
        float towerH = floors * floorH;
        totalH = podH + towerH;

        // Chamfered armored podium base
        builder.AddChamferedBox(new Vector3(0f, -skirt, 0f), w * 0.98f, d * 0.98f, podH + skirt, 1.8f, trimCol, 0f, 0f, 0.45f);
        AddNeonBeltRing(Vector3.zero, w * 0.92f, d * 0.92f, podH - 0.25f, 0.28f, neonA, neonColA);
        AddStreetArcade(ref rng, w * 0.90f, d * 0.90f, podH, darkSteel, accentCol, neonA, neonColA);

        // Main chamfered dark-glass & metal tower shaft (alternating spandrel bands + recessed glass floors)
        float curY = podH;
        for (int f = 0; f < floors; f++)
        {
            float shrink = (f >= floors - 2) ? 0.84f : 1.0f;
            float fw = tw * shrink, fd = td * shrink;
            // Dark structural floor spandrel
            builder.AddChamferedBox(new Vector3(0f, curY, 0f), fw + 0.30f, fd + 0.30f, 0.72f, 1.3f, darkSteel, 0f, 0f, 0.65f);
            // Curtain-wall glass band (recessed slightly inside spandrel)
            float litSeed = rng.Chance(0.62f) ? rng.Range(0.20f, 0.95f) : 0f;
            builder.AddChamferedBox(new Vector3(0f, curY + 0.72f, 0f), fw - 0.12f, fd - 0.12f, floorH - 0.72f, 1.2f, glassCol, 1.0f, litSeed, 0.35f);
            // Vertical structural mullion fins on all 4 cardinal sides
            for (int m = -1; m <= 1; m++)
            {
                float offX = m * fw * 0.24f;
                float offZ = m * fd * 0.24f;
                builder.AddBox(new Vector3(offX, curY + floorH * 0.5f,  fd * 0.5f + 0.04f), new Vector3(0.26f, floorH, 0.28f), hullCol, 0f, 0f, 0.55f);
                builder.AddBox(new Vector3(offX, curY + floorH * 0.5f, -fd * 0.5f - 0.04f), new Vector3(0.26f, floorH, 0.28f), hullCol, 0f, 0f, 0.55f);
                builder.AddBox(new Vector3( fw * 0.5f + 0.04f, curY + floorH * 0.5f, offZ), new Vector3(0.28f, floorH, 0.26f), hullCol, 0f, 0f, 0.55f);
                builder.AddBox(new Vector3(-fw * 0.5f - 0.04f, curY + floorH * 0.5f, offZ), new Vector3(0.28f, floorH, 0.26f), hullCol, 0f, 0f, 0.55f);
            }
            curY += floorH;
        }

        // Cantilevered mid-tower AV landing pad / sky-deck with glowing edge trim!
        float padY = podH + (floors / 2) * floorH;
        float padSide = rng.Chance(0.5f) ? 1f : -1f;
        builder.AddBox(new Vector3(padSide * (tw * 0.5f + 1.8f), padY, 0f), new Vector3(3.8f, 0.45f, 4.4f), darkSteel, 0f, 0f, 0.65f, skipBottom: false);
        builder.AddBox(new Vector3(padSide * (tw * 0.5f + 3.65f), padY, 0f), new Vector3(0.18f, 0.28f, 4.4f), neonColB, 1f, neonB, 0f);
        builder.AddStrut(new Vector3(padSide * tw * 0.45f, padY - 2.6f, -1.5f), new Vector3(padSide * (tw * 0.5f + 3.2f), padY - 0.2f, -1.5f), 0.16f, trimCol, 0.7f);
        builder.AddStrut(new Vector3(padSide * tw * 0.45f, padY - 2.6f,  1.5f), new Vector3(padSide * (tw * 0.5f + 3.2f), padY - 0.2f,  1.5f), 0.16f, trimCol, 0.7f);

        // Glowing cyberpunk crown ring + twin corporate spires
        float cw = tw * 0.84f, cd = td * 0.84f;
        builder.AddChamferedBox(new Vector3(0f, totalH, 0f), cw + 0.5f, cd + 0.5f, 1.4f, 1.1f, darkSteel, 0f, 0f, 0.7f);
        AddNeonBeltRing(Vector3.zero, cw + 0.62f, cd + 0.62f, totalH + 0.7f, 0.34f, neonA, neonColA);
        AddCyberRooftopCluster(ref rng, new Vector3(0f, totalH + 1.4f, 0f), cw * 0.72f, cd * 0.72f, darkSteel, trimCol, accentCol, neonB, neonColB, includeSpire: true, includeHoloBillboard: false);
    }

    // -------------------------------------------------------------------------
    // 4) CyberRefinery: Armored reactor hall + glowing coolant condensers + pipe bridges + exhaust stacks
    // -------------------------------------------------------------------------
    void BuildCyberRefinery(ref DetRng rng, float w, float d, float skirt, Color hullCol, Color trimCol, Color accentCol, Color glassCol, Color darkSteel, float neonA, Color neonColA, out int floors, out float totalH)
    {
        floors = 2;
        float hallH = rng.Range(6.8f, 9.2f);
        float hallW = w * 0.64f, hallD = d * 0.86f;
        float hx = -w * 0.14f;
        totalH = hallH + 4f;

        // Sloped armored reactor hall
        builder.AddFrustum(new Vector3(hx, -skirt, 0f), hallW + 0.8f, hallD + 0.8f, hallW * 0.88f, hallD * 0.92f, hallH + skirt, hullCol, 0.42f);
        // Heavy exterior armored ribs
        int ribs = 4;
        for (int i = 0; i < ribs; i++)
        {
            float rz = -hallD * 0.38f + (i / (float)(ribs - 1)) * hallD * 0.76f;
            builder.AddBox(new Vector3(hx, hallH * 0.52f, rz), new Vector3(hallW + 0.65f, hallH * 0.95f, 0.55f), darkSteel, 0f, 0f, 0.65f);
            // Glowing vertical coolant slits between ribs
            if (i < ribs - 1)
                builder.AddBox(new Vector3(hx - hallW * 0.49f, hallH * 0.55f, rz + hallD * 0.12f), new Vector3(0.22f, hallH * 0.48f, 0.28f), neonColA, 1f, neonA, 0f);
        }

        // Twin glowing plasma/coolant condenser silos beside reactor hall
        float siloX = hx + hallW * 0.5f + w * 0.18f;
        float siloR = Mathf.Min(1.9f, w * 0.15f);
        for (int k = -1; k <= 1; k += 2)
        {
            float sz = k * hallD * 0.24f;
            float sh = hallH + rng.Range(1.5f, 3.8f);
            builder.AddCylinder(new Vector3(siloX, -skirt, sz), siloR, siloR, sh + skirt, 10, trimCol, 0.6f);
            // Glowing mid-tank energy ring
            builder.AddCylinder(new Vector3(siloX, sh * 0.62f, sz), siloR + 0.08f, siloR + 0.08f, 0.45f, 10, neonColA, 0f, neonA, capTop: false);
            builder.AddCylinder(new Vector3(siloX, sh, sz), siloR * 0.95f, siloR * 0.45f, 1.1f, 10, darkSteel, 0.65f);
            // Overhead armored pipe bridge to hall
            builder.AddBox(new Vector3((hx + hallW * 0.4f + siloX) * 0.5f, hallH * 0.78f, sz), new Vector3(siloX - hx - hallW * 0.35f, 0.75f, 0.75f), accentCol, 0f, 0f, 0.55f);
        }

        // Tall twin exhaust stacks with hazard bands & red beacons
        for (int k = 0; k < 2; k++)
        {
            float sx = hx + (k == 0 ? -hallW * 0.22f : hallW * 0.18f);
            float sz = -hallD * 0.28f;
            float sh = hallH + rng.Range(5.5f, 9.5f);
            builder.AddCylinder(new Vector3(sx, hallH - 0.5f, sz), 0.85f, 0.58f, sh - hallH + 0.5f, 8, darkSteel, 0.6f);
            builder.AddCylinder(new Vector3(sx, sh - 1.2f, sz), 0.68f, 0.68f, 0.45f, 8, accentCol, 0.4f, 0f, capTop: false);
            builder.AddBox(new Vector3(sx + 0.55f, sh + 0.2f, sz), new Vector3(0.28f, 0.28f, 0.28f), new Color(1f, 0.15f, 0.1f), 1f, 2.0f, 0f);
            totalH = Mathf.Max(totalH, sh);
        }

        // Heavy armored cargo bay door
        builder.AddBox(new Vector3(hx, 2.2f, hallD * 0.5f + 0.12f), new Vector3(4.2f, 4.4f, 0.40f), darkSteel, 0f, 0f, 0.65f);
        builder.AddBox(new Vector3(hx, 4.5f, hallD * 0.5f + 0.26f), new Vector3(4.4f, 0.26f, 0.26f), neonColA, 1f, neonA, 0f);
    }

    // -------------------------------------------------------------------------
    // 5) MarketBazaar: Stepped cyberpunk night-market + glowing awnings + rooftop holographic billboard
    // -------------------------------------------------------------------------
    void BuildMarketBazaar(ref DetRng rng, float w, float d, float skirt, Color hullCol, Color trimCol, Color accentCol, Color glassCol, Color darkSteel, float neonA, Color neonColA, float neonB, Color neonColB, out int floors, out float totalH)
    {
        floors = rng.RangeInt(3, 5);
        float floorH = 3.1f;
        float gH = 4.0f;
        totalH = gH + (floors - 1) * floorH;

        // Wide ground-floor market hall with neon overhanging canopies on all 4 sides
        builder.AddBox(new Vector3(0f, (gH - skirt) * 0.5f, 0f), new Vector3(w, gH + skirt, d), trimCol, 0f, 0f, 0.25f);
        AddStreetArcade(ref rng, w, d, gH, darkSteel, accentCol, neonA, neonColA);
        AddNeonBeltRing(Vector3.zero, w + 1.55f, d + 1.55f, gH - 0.45f, 0.22f, neonB, neonColB);

        // Stepped upper commercial floors (recessed terrace)
        float curW = w * 0.82f, curD = d * 0.80f;
        float curY = gH;
        for (int f = 0; f < floors - 1; f++)
        {
            float fw = curW * (1f - f * 0.08f);
            float fd = curD * (1f - f * 0.08f);
            builder.AddBox(new Vector3(0f, curY + floorH * 0.5f, 0f), new Vector3(fw, floorH, fd), (f % 2 == 0) ? hullCol : trimCol, 0f, 0f, 0.28f);
            builder.AddBox(new Vector3(0f, curY + floorH, 0f), new Vector3(fw + 0.4f, 0.28f, fd + 0.4f), darkSteel, 0f, 0f, 0.55f);
            PopulateCyberWindows(ref rng, Vector3.zero, fw, fd, curY, floorH, 1, darkSteel, glassCol, neonA, neonColA, hasACBoxes: true);
            curY += floorH;
        }

        // Multiple protruding neon shop signs
        AddVerticalNeonSign(new Vector3(w * 0.5f + 0.85f, gH + 1.8f, d * 0.28f), Vector3.right, 1.0f, 4.6f, darkSteel, neonA, neonColA);
        AddVerticalNeonSign(new Vector3(-w * 0.5f - 0.85f, gH + 1.8f, -d * 0.28f), Vector3.left, 1.0f, 4.6f, darkSteel, neonB, neonColB);

        // Giant rooftop holographic billboard + dish cluster
        AddCyberRooftopCluster(ref rng, new Vector3(0f, curY + 0.2f, 0f), curW * 0.72f, curD * 0.72f, darkSteel, trimCol, accentCol, neonA, neonColA, includeSpire: false, includeHoloBillboard: true);
    }

    // -------------------------------------------------------------------------
    // 6) DataCitadel: Windowless armored server fortress + vertical glowing status slits + radar dome
    // -------------------------------------------------------------------------
    void BuildDataCitadel(ref DetRng rng, float w, float d, float skirt, Color hullCol, Color trimCol, Color accentCol, Color darkSteel, float neonA, Color neonColA, float neonB, Color neonColB, out int floors, out float totalH)
    {
        floors = rng.RangeInt(3, 6);
        float h1 = rng.Range(9.5f, 14.5f);
        float h2 = h1 + rng.Range(4.0f, 7.0f);
        totalH = h2;

        // Heavy sloped armored monolith
        builder.AddFrustum(new Vector3(0f, -skirt, 0f), w * 0.96f, d * 0.96f, w * 0.82f, d * 0.82f, h1 + skirt, hullCol, 0.45f);
        // 4 massive corner concrete/steel buttresses
        for (int sx = -1; sx <= 1; sx += 2)
            for (int sz = -1; sz <= 1; sz += 2)
                builder.AddFrustum(new Vector3(sx * w * 0.42f, -skirt, sz * d * 0.42f), 2.0f, 2.0f, 1.1f, 1.1f, h1 + 0.6f + skirt, darkSteel, 0.6f);

        // Vertical glowing server-rack status slits on all 4 walls
        for (int s = -1; s <= 1; s++)
        {
            float ox = s * w * 0.18f;
            float oz = s * d * 0.18f;
            float code = (s == 0) ? neonA : neonB;
            Color nCol = (s == 0) ? neonColA : neonColB;
            builder.AddBox(new Vector3(ox, h1 * 0.54f,  d * 0.45f), new Vector3(0.32f, h1 * 0.62f, 0.26f), nCol, 1f, code, 0f);
            builder.AddBox(new Vector3(ox, h1 * 0.54f, -d * 0.45f), new Vector3(0.32f, h1 * 0.62f, 0.26f), nCol, 1f, code, 0f);
            builder.AddBox(new Vector3( w * 0.45f, h1 * 0.54f, oz), new Vector3(0.26f, h1 * 0.62f, 0.32f), nCol, 1f, code, 0f);
            builder.AddBox(new Vector3(-w * 0.45f, h1 * 0.54f, oz), new Vector3(0.26f, h1 * 0.62f, 0.32f), nCol, 1f, code, 0f);
        }

        // Upper armored command core + radar radome + twin comms masts
        float uw = w * 0.54f, ud = d * 0.54f;
        builder.AddBox(new Vector3(0f, h1 + (h2 - h1) * 0.5f, 0f), new Vector3(uw, h2 - h1, ud), trimCol, 0f, 0f, 0.55f);
        AddNeonBeltRing(Vector3.zero, uw + 0.25f, ud + 0.25f, h2 - 0.5f, 0.26f, neonA, neonColA);
        // Faceted radar dome
        builder.AddCylinder(new Vector3(-uw * 0.18f, h2, 0f), 1.35f, 1.55f, 1.1f, 8, accentCol, 0.5f);
        builder.AddCylinder(new Vector3(-uw * 0.18f, h2 + 1.1f, 0f), 1.55f, 0.65f, 1.0f, 8, accentCol, 0.5f);
        AddCyberRooftopCluster(ref rng, new Vector3(uw * 0.2f, h2, 0f), uw * 0.4f, ud * 0.5f, darkSteel, trimCol, accentCol, neonB, neonColB, includeSpire: true, includeHoloBillboard: false);
    }

    // -------------------------------------------------------------------------
    // Cyberpunk Micro/Meso Detail Grammar Helpers
    // -------------------------------------------------------------------------
    void AddStreetArcade(ref DetRng rng, float w, float d, float groundH, Color darkSteel, Color accentCol, float neonCode, Color neonCol)
    {
        // Overhanging armored street awnings on front & back
        float awnY = groundH - 0.45f;
        builder.AddBox(new Vector3(0f, awnY,  d * 0.5f + 0.72f), new Vector3(w * 0.94f, 0.28f, 1.45f), darkSteel, 0f, 0f, 0.6f, skipBottom: false);
        builder.AddBox(new Vector3(0f, awnY, -d * 0.5f - 0.72f), new Vector3(w * 0.94f, 0.28f, 1.45f), darkSteel, 0f, 0f, 0.6f, skipBottom: false);
        // Neon under-awning strip
        builder.AddBox(new Vector3(0f, awnY - 0.10f,  d * 0.5f + 1.40f), new Vector3(w * 0.86f, 0.16f, 0.14f), neonCol, 1f, neonCode, 0f);
        builder.AddBox(new Vector3(0f, awnY - 0.10f, -d * 0.5f - 1.40f), new Vector3(w * 0.86f, 0.16f, 0.14f), neonCol, 1f, neonCode, 0f);
        // Support steel pillars along street edge
        for (int s = -1; s <= 1; s++)
        {
            float px = s * w * 0.38f;
            builder.AddBox(new Vector3(px, (awnY - 0.14f) * 0.5f,  d * 0.5f + 1.25f), new Vector3(0.28f, awnY - 0.14f, 0.28f), accentCol, 0f, 0f, 0.6f);
            builder.AddBox(new Vector3(px, (awnY - 0.14f) * 0.5f, -d * 0.5f - 1.25f), new Vector3(0.28f, awnY - 0.14f, 0.28f), accentCol, 0f, 0f, 0.6f);
        }
    }

    void AddFloorLedgesAndCorners(Vector3 centerXZ, float w, float d, float startY, float floorH, int floorCount, Color darkSteel, Color accentCol)
    {
        float totalH = floorCount * floorH;
        // Heavy corner exoskeleton columns
        for (int sx = -1; sx <= 1; sx += 2)
            for (int sz = -1; sz <= 1; sz += 2)
                builder.AddBox(new Vector3(centerXZ.x + sx * (w * 0.5f + 0.08f), startY + totalH * 0.5f, centerXZ.z + sz * (d * 0.5f + 0.08f)), new Vector3(0.55f, totalH + 0.3f, 0.55f), darkSteel, 0f, 0f, 0.6f);

        // Horizontal floor-slab belt courses every floor
        for (int f = 1; f <= floorCount; f++)
        {
            float ly = startY + f * floorH;
            bool isAccent = (f % 3 == 0);
            builder.AddBox(new Vector3(centerXZ.x, ly, centerXZ.z), new Vector3(w + 0.36f, isAccent ? 0.36f : 0.22f, d + 0.36f), isAccent ? accentCol : darkSteel, 0f, 0f, 0.55f);
        }
    }

    void AddNeonBeltRing(Vector3 centerXZ, float w, float d, float y, float h, float neonCode, Color neonCol)
    {
        float t = 0.16f;
        builder.AddBox(new Vector3(centerXZ.x, y, centerXZ.z + d * 0.5f), new Vector3(w + t, h, t), neonCol, 1f, neonCode, 0f);
        builder.AddBox(new Vector3(centerXZ.x, y, centerXZ.z - d * 0.5f), new Vector3(w + t, h, t), neonCol, 1f, neonCode, 0f);
        builder.AddBox(new Vector3(centerXZ.x + w * 0.5f, y, centerXZ.z), new Vector3(t, h, d + t), neonCol, 1f, neonCode, 0f);
        builder.AddBox(new Vector3(centerXZ.x - w * 0.5f, y, centerXZ.z), new Vector3(t, h, d + t), neonCol, 1f, neonCode, 0f);
    }

    void AddVerticalNeonSign(Vector3 center, Vector3 faceNormal, float width, float height, Color darkSteel, float neonCode, Color neonCol)
    {
        bool alongX = Mathf.Abs(faceNormal.x) > 0.5f;
        // Steel mounting brackets connecting sign to wall
        Vector3 wallDir = -faceNormal;
        builder.AddBox(center + wallDir * 0.35f + Vector3.up * (height * 0.35f), alongX ? new Vector3(0.75f, 0.18f, 0.18f) : new Vector3(0.18f, 0.18f, 0.75f), darkSteel, 0f, 0f, 0.7f);
        builder.AddBox(center + wallDir * 0.35f - Vector3.up * (height * 0.35f), alongX ? new Vector3(0.75f, 0.18f, 0.18f) : new Vector3(0.18f, 0.18f, 0.75f), darkSteel, 0f, 0f, 0.7f);
        // Dark steel sign backing frame
        Vector3 frameSz = alongX ? new Vector3(0.24f, height + 0.35f, width + 0.25f) : new Vector3(width + 0.25f, height + 0.35f, 0.24f);
        builder.AddBox(center, frameSz, darkSteel, 0f, 0f, 0.65f, skipBottom: false);
        // Glowing neon display panel on both sides
        Vector3 glowSz = alongX ? new Vector3(0.32f, height - 0.15f, width - 0.12f) : new Vector3(width - 0.12f, height - 0.15f, 0.32f);
        builder.AddBox(center, glowSz, neonCol, 1f, neonCode, 0f, skipBottom: false);
    }

    void AddExteriorPipeBundle(Vector3 basePos, float height, Color darkSteel, Color accentCol)
    {
        builder.AddCylinder(basePos, 0.22f, 0.22f, height, 6, darkSteel, 0.7f);
        builder.AddCylinder(basePos + new Vector3(0.32f, 0f, 0.12f), 0.14f, 0.14f, height * 0.92f, 6, accentCol, 0.55f);
        // Pipe clamps every 4.5m
        for (float y = 3.0f; y < height - 1.0f; y += 4.5f)
            builder.AddBox(new Vector3(basePos.x + 0.15f, y, basePos.z + 0.05f), new Vector3(0.75f, 0.25f, 0.55f), darkSteel, 0f, 0f, 0.7f);
    }

    void PopulateCyberWindows(ref DetRng rng, Vector3 boxCenterXZ, float w, float d, float startY, float floorH, int floorCount, Color frameCol, Color glassCol, float neonCode, Color neonCol, bool hasACBoxes)
    {
        if (floorCount <= 0) return;
        float baySpacing = rng.Range(2.15f, 2.65f);
        float winW = Mathf.Clamp(baySpacing * rng.Range(0.54f, 0.70f), 1.1f, 1.75f);
        float winH = Mathf.Clamp(floorH * rng.Range(0.48f, 0.60f), 1.25f, 1.85f);
        float litRate = rng.Range(0.45f, 0.72f);

        int baysX = Mathf.Max(1, Mathf.FloorToInt((w - 1.4f) / baySpacing));
        int baysZ = Mathf.Max(1, Mathf.FloorToInt((d - 1.4f) / baySpacing));

        for (int f = 0; f < floorCount; f++)
        {
            float wy = startY + f * floorH + floorH * 0.52f;
            for (int i = 0; i < baysX; i++)
            {
                float wx = boxCenterXZ.x - ((baysX - 1) * baySpacing) * 0.5f + i * baySpacing;
                float litF = rng.Chance(litRate) ? rng.Range(0.16f, 0.96f) : 0f;
                float litB = rng.Chance(litRate) ? rng.Range(0.16f, 0.96f) : 0f;
                builder.AddRecessedWindow(new Vector3(wx, wy, boxCenterXZ.z + d * 0.5f), Vector3.forward, Vector3.left, winW, winH, 0.16f, frameCol, glassCol, litF, addDivider: true);
                builder.AddRecessedWindow(new Vector3(wx, wy, boxCenterXZ.z - d * 0.5f), Vector3.back, Vector3.right, winW, winH, 0.16f, frameCol, glassCol, litB, addDivider: true);

                // Wall-mounted AC / cyber condenser unit below random windows
                if (hasACBoxes && rng.Chance(0.32f))
                {
                    builder.AddBox(new Vector3(wx + winW * 0.35f, wy - winH * 0.62f, boxCenterXZ.z + d * 0.5f + 0.32f), new Vector3(0.68f, 0.48f, 0.48f), frameCol, 0f, 0f, 0.6f, skipBottom: false);
                }
            }
            for (int i = 0; i < baysZ; i++)
            {
                float wz = boxCenterXZ.z - ((baysZ - 1) * baySpacing) * 0.5f + i * baySpacing;
                float litR = rng.Chance(litRate) ? rng.Range(0.16f, 0.96f) : 0f;
                float litL = rng.Chance(litRate) ? rng.Range(0.16f, 0.96f) : 0f;
                builder.AddRecessedWindow(new Vector3(boxCenterXZ.x + w * 0.5f, wy, wz), Vector3.right, Vector3.forward, winW, winH, 0.16f, frameCol, glassCol, litR, addDivider: true);
                builder.AddRecessedWindow(new Vector3(boxCenterXZ.x - w * 0.5f, wy, wz), Vector3.left, Vector3.back, winW, winH, 0.16f, frameCol, glassCol, litL, addDivider: true);
            }
        }
    }

    void AddCyberRooftopCluster(ref DetRng rng, Vector3 roofCenter, float spanW, float spanD, Color darkSteel, Color trimCol, Color accentCol, float neonCode, Color neonCol, bool includeSpire, bool includeHoloBillboard)
    {
        // HVAC chiller units + ducting
        int cnt = rng.RangeInt(2, 5);
        for (int i = 0; i < cnt; i++)
        {
            float hx = roofCenter.x + rng.Range(-spanW * 0.38f, spanW * 0.38f);
            float hz = roofCenter.z + rng.Range(-spanD * 0.38f, spanD * 0.38f);
            float bw = rng.Range(1.0f, 2.0f), bh = rng.Range(0.75f, 1.35f), bd = rng.Range(0.9f, 1.7f);
            builder.AddBox(new Vector3(hx, roofCenter.y + bh * 0.5f, hz), new Vector3(bw, bh, bd), (i % 2 == 0) ? darkSteel : trimCol, 0f, 0f, 0.55f);
        }

        // Rooftop holographic / neon billboard frame
        if (includeHoloBillboard && spanW > 3.5f)
        {
            float bw = Mathf.Min(spanW * 0.85f, 6.2f);
            float bh = rng.Range(2.2f, 3.2f);
            float bz = roofCenter.z + spanD * 0.30f;
            // Support truss legs
            builder.AddBox(new Vector3(roofCenter.x - bw * 0.38f, roofCenter.y + 1.0f, bz), new Vector3(0.24f, 2.0f, 0.24f), darkSteel, 0f, 0f, 0.7f);
            builder.AddBox(new Vector3(roofCenter.x + bw * 0.38f, roofCenter.y + 1.0f, bz), new Vector3(0.24f, 2.0f, 0.24f), darkSteel, 0f, 0f, 0.7f);
            // Billboard frame + glowing panel
            builder.AddBox(new Vector3(roofCenter.x, roofCenter.y + 1.4f + bh * 0.5f, bz), new Vector3(bw + 0.35f, bh + 0.35f, 0.28f), darkSteel, 0f, 0f, 0.65f, skipBottom: false);
            builder.AddBox(new Vector3(roofCenter.x, roofCenter.y + 1.4f + bh * 0.5f, bz), new Vector3(bw - 0.12f, bh - 0.12f, 0.36f), neonCol, 1f, neonCode, 0f, skipBottom: false);
        }

        // Tall cyberpunk communications spire with cross-arms & glowing red aviation beacon
        if (includeSpire)
        {
            float mh = rng.Range(4.8f, 8.2f);
            Vector3 mp = new Vector3(roofCenter.x + rng.Range(-spanW * 0.15f, spanW * 0.15f), roofCenter.y, roofCenter.z + rng.Range(-spanD * 0.15f, spanD * 0.15f));
            builder.AddCylinder(mp, 0.24f, 0.07f, mh, 6, darkSteel, 0.75f);
            builder.AddBox(mp + Vector3.up * (mh * 0.55f), new Vector3(2.2f, 0.12f, 0.12f), accentCol, 0f, 0f, 0.7f);
            builder.AddBox(mp + Vector3.up * (mh * 0.78f), new Vector3(0.12f, 0.12f, 1.6f), accentCol, 0f, 0f, 0.7f);
            builder.AddBox(mp + Vector3.up * (mh + 0.20f), new Vector3(0.36f, 0.36f, 0.36f), new Color(1.0f, 0.14f, 0.10f), 1f, 2.0f, 0f);
        }
    }

    static void StampBuildingToGrid(SimMapGrid grid, in BuildingRecord b)
    {
        float cos = Mathf.Cos(-b.YawDeg * Mathf.Deg2Rad);
        float sin = Mathf.Sin(-b.YawDeg * Mathf.Deg2Rad);
        float boundR = Mathf.Sqrt(b.HalfW * b.HalfW + b.HalfD * b.HalfD) + 5.0f;
        int minCx = Mathf.Max(0, grid.WorldToCellX(Fix32.FromMilli((int)((b.Center.x - boundR) * 1000f))));
        int maxCx = Mathf.Min(grid.Width - 1, grid.WorldToCellX(Fix32.FromMilli((int)((b.Center.x + boundR) * 1000f))));
        int minCz = Mathf.Max(0, grid.WorldToCellZ(Fix32.FromMilli((int)((b.Center.z - boundR) * 1000f))));
        int maxCz = Mathf.Min(grid.Height - 1, grid.WorldToCellZ(Fix32.FromMilli((int)((b.Center.z + boundR) * 1000f))));

        float infPad = 3.6f;
        for (int cz = minCz; cz <= maxCz; cz++)
        {
            for (int cx = minCx; cx <= maxCx; cx++)
            {
                FixVec2 cellW = grid.CellCenterWorld(cx, cz);
                float dx = cellW.X.Raw / 65536f - b.Center.x;
                float dz = cellW.Z.Raw / 65536f - b.Center.z;
                float lx = Mathf.Abs(dx * cos - dz * sin);
                float lz = Mathf.Abs(dx * sin + dz * cos);
                if (lx <= b.HalfW + 0.6f && lz <= b.HalfD + 0.6f)
                {
                    grid.StaticFlags[cz * grid.Width + cx] |= (byte)(SimMapGrid.FlagSolidObstacle | SimMapGrid.FlagInflatedMove);
                }
                else if (lx <= b.HalfW + infPad && lz <= b.HalfD + infPad)
                {
                    grid.StaticFlags[cz * grid.Width + cx] |= SimMapGrid.FlagInflatedMove;
                }
            }
        }
    }
}
