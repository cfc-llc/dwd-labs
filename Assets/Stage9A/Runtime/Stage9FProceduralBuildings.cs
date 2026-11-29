using System;
using System.Collections.Generic;
using Dwd.SimCore;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Stage 9F: Runtime shape-grammar procedural Low-Poly building & city district generator.
/// Generates arbitrary numbers of architecturally cohesive yet individually unique buildings
/// (wasteland-rebuilt modern residential, office towers, sawtooth factories, warehouses,
/// courtyard blocks, and civic stations), baked into 1 static Mesh per building with
/// recessed windows, rooftop props, nighttime emissive window masks, and SimMapGrid integration.
/// </summary>
public sealed class Stage9FCityDistrict
{
    public enum BuildingArchetype
    {
        SovietSlab = 0,
        OfficeTower = 1,
        FactoryHall = 2,
        Warehouse = 3,
        CourtyardBlock = 4,
        CivicStation = 5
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
        readonly List<Vector3> verts = new List<Vector3>(2048);
        readonly List<Vector3> norms = new List<Vector3>(2048);
        readonly List<Color32> cols = new List<Color32>(2048);
        readonly List<Vector4> uvs = new List<Vector4>(2048); // x=winMask, y=winLitSeed, z=localH, w=metallic
        readonly List<int> tris = new List<int>(2048);

        public int TriCount => tris.Count / 3;

        public void Clear()
        {
            verts.Clear(); norms.Clear(); cols.Clear(); uvs.Clear(); tris.Clear();
        }

        public void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color col, float winMask = 0f, float winSeed = 0f, float metallic = 0f)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            if (n.sqrMagnitude < 1e-10f) return;
            n.Normalize();
            Color32 c32 = col;
            int i = verts.Count;
            verts.Add(a); verts.Add(b); verts.Add(c); verts.Add(d);
            norms.Add(n); norms.Add(n); norms.Add(n); norms.Add(n);
            cols.Add(c32); cols.Add(c32); cols.Add(c32); cols.Add(c32);
            uvs.Add(new Vector4(winMask, winSeed, a.y, metallic));
            uvs.Add(new Vector4(winMask, winSeed, b.y, metallic));
            uvs.Add(new Vector4(winMask, winSeed, c.y, metallic));
            uvs.Add(new Vector4(winMask, winSeed, d.y, metallic));
            tris.Add(i); tris.Add(i + 1); tris.Add(i + 2);
            tris.Add(i); tris.Add(i + 2); tris.Add(i + 3);
        }

        public void AddTri(Vector3 a, Vector3 b, Vector3 c, Color col, float winMask = 0f, float winSeed = 0f, float metallic = 0f)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            if (n.sqrMagnitude < 1e-10f) return;
            n.Normalize();
            Color32 c32 = col;
            int i = verts.Count;
            verts.Add(a); verts.Add(b); verts.Add(c);
            norms.Add(n); norms.Add(n); norms.Add(n);
            cols.Add(c32); cols.Add(c32); cols.Add(c32);
            uvs.Add(new Vector4(winMask, winSeed, a.y, metallic));
            uvs.Add(new Vector4(winMask, winSeed, b.y, metallic));
            uvs.Add(new Vector4(winMask, winSeed, c.y, metallic));
            tris.Add(i); tris.Add(i + 1); tris.Add(i + 2);
        }

        public void AddBox(Vector3 center, Vector3 size, Color col, float winMask = 0f, float winSeed = 0f, float metallic = 0f, bool skipBottom = true)
        {
            float hx = size.x * 0.5f, hy = size.y * 0.5f, hz = size.z * 0.5f;
            float x0 = center.x - hx, x1 = center.x + hx;
            float y0 = center.y - hy, y1 = center.y + hy;
            float z0 = center.z - hz, z1 = center.z + hz;

            // +Y top
            AddQuad(new Vector3(x0, y1, z0), new Vector3(x0, y1, z1), new Vector3(x1, y1, z1), new Vector3(x1, y1, z0), col, winMask, winSeed, metallic);
            // -Y bottom
            if (!skipBottom)
                AddQuad(new Vector3(x0, y0, z1), new Vector3(x0, y0, z0), new Vector3(x1, y0, z0), new Vector3(x1, y0, z1), col, winMask, winSeed, metallic);
            // +Z front
            AddQuad(new Vector3(x1, y0, z1), new Vector3(x1, y1, z1), new Vector3(x0, y1, z1), new Vector3(x0, y0, z1), col, winMask, winSeed, metallic);
            // -Z back
            AddQuad(new Vector3(x0, y0, z0), new Vector3(x0, y1, z0), new Vector3(x1, y1, z0), new Vector3(x1, y0, z0), col, winMask, winSeed, metallic);
            // +X right
            AddQuad(new Vector3(x1, y0, z0), new Vector3(x1, y1, z0), new Vector3(x1, y1, z1), new Vector3(x1, y0, z1), col, winMask, winSeed, metallic);
            // -X left
            AddQuad(new Vector3(x0, y0, z1), new Vector3(x0, y1, z1), new Vector3(x0, y1, z0), new Vector3(x0, y0, z0), col, winMask, winSeed, metallic);
        }

        public void AddCylinder(Vector3 baseCenter, float radiusBottom, float radiusTop, float height, int segs, Color col, float metallic = 0.2f, bool capTop = true)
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
                AddQuad(b1, t1, t0, b0, col, 0f, 0f, metallic);
                if (capTop && radiusTop > 0.01f)
                    AddTri(topCenter, t1, t0, col, 0f, 0f, metallic);
            }
        }

        /// <summary>
        /// Adds a pitched gable prism along the Z axis (length = sizeZ, span = sizeX, ridge height = ridgeH).
        /// </summary>
        public void AddGableRoof(Vector3 baseCenter, float sizeX, float sizeZ, float ridgeH, Color roofCol, Color gableCol, float metallic = 0.25f)
        {
            float hx = sizeX * 0.5f, hz = sizeZ * 0.5f;
            float y0 = baseCenter.y, y1 = baseCenter.y + ridgeH;
            float x0 = baseCenter.x - hx, x1 = baseCenter.x + hx, xm = baseCenter.x;
            float z0 = baseCenter.z - hz, z1 = baseCenter.z + hz;

            // Left slope (-X)
            AddQuad(new Vector3(x0, y0, z1), new Vector3(xm, y1, z1), new Vector3(xm, y1, z0), new Vector3(x0, y0, z0), roofCol, 0f, 0f, metallic);
            // Right slope (+X)
            AddQuad(new Vector3(x1, y0, z0), new Vector3(xm, y1, z0), new Vector3(xm, y1, z1), new Vector3(x1, y0, z1), roofCol, 0f, 0f, metallic);
            // Front gable (+Z)
            AddTri(new Vector3(x1, y0, z1), new Vector3(xm, y1, z1), new Vector3(x0, y0, z1), gableCol, 0f, 0f, 0f);
            // Back gable (-Z)
            AddTri(new Vector3(x0, y0, z0), new Vector3(xm, y1, z0), new Vector3(x1, y0, z0), gableCol, 0f, 0f, 0f);
        }

        /// <summary>
        /// Adds a physically recessed window (protruding concrete frame + inset dark glass pane + sill) on a wall face.
        /// Glass sits +0.04m in front of the solid wall, while frame jambs project +0.18m outward for crisp 14cm physical recess.
        /// </summary>
        public void AddRecessedWindow(Vector3 wallCenter, Vector3 faceNormal, Vector3 rightDir, float winW, float winH, float recessDepth, Color frameCol, Color glassCol, Color sillCol, float litSeed)
        {
            Vector3 up = Vector3.up;
            float hw = winW * 0.5f, hh = winH * 0.5f;
            float frameThick = 0.11f;
            Vector3 cIn = wallCenter + faceNormal * 0.045f;
            Vector3 cOut = wallCenter + faceNormal * (0.045f + Mathf.Max(0.12f, recessDepth * 0.72f));

            Vector3 oBL = cOut - rightDir * (hw + frameThick) - up * (hh + frameThick);
            Vector3 oBR = cOut + rightDir * (hw + frameThick) - up * (hh + frameThick);
            Vector3 oTR = cOut + rightDir * (hw + frameThick) + up * (hh + frameThick);
            Vector3 oTL = cOut - rightDir * (hw + frameThick) + up * (hh + frameThick);

            Vector3 fBL = cOut - rightDir * hw - up * hh;
            Vector3 fBR = cOut + rightDir * hw - up * hh;
            Vector3 fTR = cOut + rightDir * hw + up * hh;
            Vector3 fTL = cOut - rightDir * hw + up * hh;

            Vector3 iBL = cIn - rightDir * hw - up * hh;
            Vector3 iBR = cIn + rightDir * hw - up * hh;
            Vector3 iTR = cIn + rightDir * hw + up * hh;
            Vector3 iTL = cIn - rightDir * hw + up * hh;

            // Recessed glass pane (winMask = 1.0, sits cleanly in front of wall box)
            AddQuad(iBL, iTL, iTR, iBR, glassCol, 1.0f, litSeed, 0.15f);

            // Inner reveal jambs (from outer frame lip inward to glass)
            AddQuad(fTL, iTL, iTR, fTR, frameCol);
            AddQuad(iBL, fBL, fBR, iBR, frameCol);
            AddQuad(fBL, fTL, iTL, iBL, frameCol);
            AddQuad(iBR, iTR, fTR, fBR, frameCol);

            // Outer front face of window frame surround
            AddQuad(oTL, fTL, fTR, oTR, frameCol);
            AddQuad(fBL, oBL, oBR, fBR, frameCol);
            AddQuad(oBL, oTL, fTL, fBL, frameCol);
            AddQuad(fBR, fTR, oTR, oBR, frameCol);

            // Protruding concrete sill at bottom
            Vector3 sillCenter = wallCenter - up * (hh + frameThick + 0.05f) + faceNormal * 0.15f;
            Vector3 sillSize = new Vector3(
                Mathf.Abs(rightDir.x) * (winW + frameThick * 2f + 0.18f) + Mathf.Abs(faceNormal.x) * 0.30f,
                0.14f,
                Mathf.Abs(rightDir.z) * (winW + frameThick * 2f + 0.18f) + Mathf.Abs(faceNormal.z) * 0.30f);
            AddBox(sillCenter, sillSize, sillCol);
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

    // Rich wasteland-rebuilt architectural palettes (calibrated for linear PBR under bright desert sun)
    static readonly Color[] WallPalettes =
    {
        new Color(0.46f, 0.41f, 0.35f), // warm weathered concrete
        new Color(0.56f, 0.45f, 0.34f), // sun-baked desert ochre plaster
        new Color(0.36f, 0.35f, 0.33f), // dark brutalist concrete
        new Color(0.50f, 0.28f, 0.20f), // muted terracotta brick
        new Color(0.34f, 0.38f, 0.41f), // industrial slate grey
        new Color(0.49f, 0.39f, 0.30f), // dusty sandstone stucco
        new Color(0.42f, 0.37f, 0.31f), // aged Soviet panel beige
    };

    static readonly Color[] TrimPalettes =
    {
        new Color(0.24f, 0.22f, 0.20f), // dark precast concrete
        new Color(0.32f, 0.29f, 0.26f), // mid concrete trim
        new Color(0.52f, 0.46f, 0.38f), // warm sandstone cornice
        new Color(0.22f, 0.24f, 0.26f), // dark steel trim
    };

    static readonly Color[] RoofPalettes =
    {
        new Color(0.16f, 0.17f, 0.18f), // dark tar gravel deck
        new Color(0.34f, 0.19f, 0.13f), // weathered rust corrugated sheet
        new Color(0.23f, 0.26f, 0.29f), // industrial zinc roof
        new Color(0.24f, 0.22f, 0.20f), // dusty concrete slab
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
        sharedMaterial = new Material(sh) { name = "Mat_Stage8F_Building_Runtime", enableInstancing = true };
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

    /// <summary>
    /// Generates an urban district with up to targetCount varied buildings using a deterministic seed.
    /// Avoids lake, SR-71 landmark, LookDev rig, and steep cliffs; stamps footprints into SimMapGrid.
    /// </summary>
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
            districtRoot = new GameObject("Stage9F_ProceduralCity");
            if (parent != null) districtRoot.transform.SetParent(parent, false);
        }

        var mat = GetOrCreateMaterial();
        var rng = new DetRng(seed);

        // City blocks arranged in an organic urban grid across the open desert basin (avoiding lake (-11,-6.7), SR-71 (2,-50), cliffs)
        // Main avenues are 16m wide so tanks can drive right down city streets!
        float blockPitchX = targetCount <= 40 ? 28f : (targetCount <= 100 ? 24f : 21f);
        float blockPitchZ = targetCount <= 40 ? 28f : (targetCount <= 100 ? 24f : 21f);
        float avenueEvery = 3f; // extra wide boulevard every 3 blocks

        // Candidate lot centers ordered outward from the main city core around (+38, -62) & (-58, -58)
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
                float lx = gx * blockPitchX + aveOffX + rng.Range(-2.2f, 2.2f);
                float lz = gz * blockPitchZ + aveOffZ + rng.Range(-2.2f, 2.2f);
                Vector2 wp = cityCenter + axX * lx + axZ * lz;

                // Keep inside playable desert basin
                if (wp.x < -135f || wp.x > 135f || wp.y < -148f || wp.y > 95f) continue;

                // Avoid shallow lake + shore buffer
                if (Vector2.Distance(wp, new Vector2(-11.0f, -6.7f)) < 43.5f) continue;
                // Avoid SR-71 Blackbird landmark & LookDev rig
                if (Vector2.Distance(wp, new Vector2(2.0f, -50.0f)) < 21.0f) continue;
                if (Vector2.Distance(wp, new Vector2(-14.0f, -34.0f)) < 14.0f) continue;

                // Check SimMapGrid static obstacles (mesas, rocks, cliffs, water, oasis forest)
                if (grid != null)
                {
                    int cx = grid.WorldToCellX(Fix32.FromMilli((int)(wp.x * 1000f)));
                    int cz = grid.WorldToCellZ(Fix32.FromMilli((int)(wp.y * 1000f)));
                    if (!grid.InBounds(cx, cz) || grid.IsRawStaticBlocked(cx, cz) || (grid.StaticFlags[cz * grid.Width + cx] & SimMapGrid.FlagForest) != 0) continue;
                    // Check 4 corners at 8m offset so buildings never embed into mesas/cliffs/water/trees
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

                // Never spawn on top of paved roads (check center + 4 corners at 8m)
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

                // Check terrain slope flatness
                float y0 = sampleTerrainY(wp.x, wp.y);
                float yX = sampleTerrainY(wp.x + 5f, wp.y);
                float yZ = sampleTerrainY(wp.x, wp.y + 5f);
                if (Mathf.Abs(yX - y0) > 2.4f || Mathf.Abs(yZ - y0) > 2.4f) continue;

                float maxW = Mathf.Clamp(blockPitchX - 11.5f, 7.5f, 15.5f);
                float maxD = Mathf.Clamp(blockPitchZ - 11.5f, 7.5f, 15.5f);
                float yaw = gridAngleDeg + rng.RangeInt(0, 4) * 90f;
                float dist = Vector2.Distance(wp, cityCenter) + rng.Range(0f, 18f);
                candidates.Add((wp, maxW, maxD, yaw, dist));
            }
        }

        // Sort by organic distance from city center so core forms a dense downtown + outer industrial fringe
        candidates.Sort((a, b) => a.distScore.CompareTo(b.distScore));

        int placed = 0;
        for (int i = 0; i < candidates.Count && placed < TargetCount; i++)
        {
            var cand = candidates[i];
            // Ensure no overlap with already placed buildings (leave >= 6m street/alley gap)
            bool overlaps = false;
            for (int j = 0; j < buildings.Count; j++)
            {
                var eb = buildings[j];
                float minDist = Mathf.Max(cand.maxW, cand.maxD) * 0.55f + Mathf.Max(eb.HalfW, eb.HalfD) + 4.5f;
                float dx = cand.pos.x - eb.Center.x;
                float dz = cand.pos.y - eb.Center.z;
                if (dx * dx + dz * dz < minDist * minDist)
                {
                    overlaps = true;
                    break;
                }
            }
            if (overlaps) continue;

            // Pick archetype with urban zoning bias: taller offices/slabs near core, factories/warehouses toward edges
            float normDist = Mathf.Clamp01(cand.distScore / 95f);
            BuildingArchetype arch = PickArchetype(ref rng, normDist);

            uint bSeed = rng.NextU() ^ (uint)(placed * 2654435761u);
            var rec = SpawnSingleBuilding(placed, arch, cand.pos, cand.maxW, cand.maxD, cand.yaw, bSeed, sampleTerrainY, mat);
            buildings.Add(rec);
            TotalTriangles += rec.TriangleCount;

            if (grid != null)
            {
                StampBuildingToGrid(grid, rec);
            }
            placed++;
        }
    }

    static BuildingArchetype PickArchetype(ref DetRng rng, float normDist)
    {
        float r = rng.NextF();
        if (normDist < 0.42f)
        {
            // Core: Office towers, Soviet slabs, Courtyard blocks, Civic stations
            if (r < 0.30f) return BuildingArchetype.OfficeTower;
            if (r < 0.58f) return BuildingArchetype.SovietSlab;
            if (r < 0.78f) return BuildingArchetype.CourtyardBlock;
            if (r < 0.90f) return BuildingArchetype.CivicStation;
            return BuildingArchetype.FactoryHall;
        }
        else
        {
            // Outer industrial/residential ring
            if (r < 0.28f) return BuildingArchetype.FactoryHall;
            if (r < 0.52f) return BuildingArchetype.Warehouse;
            if (r < 0.72f) return BuildingArchetype.SovietSlab;
            if (r < 0.86f) return BuildingArchetype.CivicStation;
            return BuildingArchetype.CourtyardBlock;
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

        // Pick cohesive architectural palette with slight per-building hue/value shift
        Color wallCol = TintColor(WallPalettes[rng.RangeInt(0, WallPalettes.Length)], ref rng, 0.06f);
        Color accentWallCol = TintColor(WallPalettes[rng.RangeInt(0, WallPalettes.Length)], ref rng, 0.05f);
        Color trimCol = TintColor(TrimPalettes[rng.RangeInt(0, TrimPalettes.Length)], ref rng, 0.04f);
        Color roofCol = TintColor(RoofPalettes[rng.RangeInt(0, RoofPalettes.Length)], ref rng, 0.04f);
        Color glassCol = Color.Lerp(new Color(0.05f, 0.08f, 0.13f), new Color(0.08f, 0.12f, 0.16f), rng.NextF());
        Color metalCol = new Color(0.28f, 0.30f, 0.33f);
        Color rustCol = new Color(0.36f, 0.19f, 0.12f);

        float w = Mathf.Clamp(rng.Range(maxW * 0.62f, maxW * 0.98f), 6.5f, maxW);
        float d = Mathf.Clamp(rng.Range(maxD * 0.62f, maxD * 0.98f), 6.5f, maxD);
        float totalH = 8f;
        int floors = 2;

        // Foundation skirt extends -2.2m below y=0 so slopes never expose underside
        float skirt = 2.2f;

        switch (arch)
        {
            case BuildingArchetype.SovietSlab:
                BuildSovietSlab(ref rng, w, d, skirt, wallCol, accentWallCol, trimCol, roofCol, glassCol, metalCol, out floors, out totalH);
                break;
            case BuildingArchetype.OfficeTower:
                BuildOfficeTower(ref rng, w, d, skirt, wallCol, trimCol, roofCol, glassCol, metalCol, out floors, out totalH);
                break;
            case BuildingArchetype.FactoryHall:
                BuildFactoryHall(ref rng, w, d, skirt, wallCol, trimCol, roofCol, glassCol, metalCol, rustCol, out floors, out totalH);
                break;
            case BuildingArchetype.Warehouse:
                BuildWarehouse(ref rng, w, d, skirt, wallCol, trimCol, roofCol, glassCol, metalCol, rustCol, out floors, out totalH);
                break;
            case BuildingArchetype.CourtyardBlock:
                BuildCourtyardBlock(ref rng, w, d, skirt, wallCol, accentWallCol, trimCol, roofCol, glassCol, metalCol, out floors, out totalH);
                break;
            default:
                BuildCivicStation(ref rng, w, d, skirt, wallCol, trimCol, roofCol, glassCol, metalCol, rustCol, out floors, out totalH);
                break;
        }

        // Ground height: sample center & 4 corners, place at average minus slight embed so plinth hugs terrain cleanly
        float yC = sampleTerrainY(xz.x, xz.y);
        float y0 = sampleTerrainY(xz.x - w * 0.4f, xz.y - d * 0.4f);
        float y1 = sampleTerrainY(xz.x + w * 0.4f, xz.y + d * 0.4f);
        float baseY = Mathf.Min(yC, (y0 + y1) * 0.5f) + 0.08f;

        Mesh mesh = builder.Bake($"ProcBld_{idx:D3}_{arch}");
        var go = new GameObject($"ProcBld_{idx:D3}_{arch}");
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
        return new Color(
            Mathf.Clamp01(c.r + dv + rng.Range(-amt * 0.35f, amt * 0.35f)),
            Mathf.Clamp01(c.g + dv + rng.Range(-amt * 0.35f, amt * 0.35f)),
            Mathf.Clamp01(c.b + dv + rng.Range(-amt * 0.35f, amt * 0.35f)),
            1f);
    }

    // -------------------------------------------------------------------------
    // 1) SovietSlab: I-shape or L-shape residential block with balconies & roof props
    // -------------------------------------------------------------------------
    void BuildSovietSlab(ref DetRng rng, float w, float d, float skirt, Color wallCol, Color accentCol, Color trimCol, Color roofCol, Color glassCol, Color metalCol, out int floors, out float totalH)
    {
        floors = rng.RangeInt(4, 8);
        float floorH = rng.Range(2.85f, 3.25f);
        float groundH = floorH + 0.65f;
        totalH = groundH + (floors - 1) * floorH;
        bool isLShape = rng.Chance(0.55f);

        float mainW = w;
        float mainD = isLShape ? d * rng.Range(0.46f, 0.58f) : d * rng.Range(0.58f, 0.78f);
        float mainZ = isLShape ? -d * 0.5f + mainD * 0.5f : 0f;

        // Ground plinth + main volume
        builder.AddBox(new Vector3(0f, (groundH - skirt) * 0.5f, mainZ), new Vector3(mainW + 0.35f, groundH + skirt, mainD + 0.35f), trimCol);
        builder.AddBox(new Vector3(0f, groundH + (totalH - groundH) * 0.5f, mainZ), new Vector3(mainW, totalH - groundH, mainD), wallCol);
        // Parapet cornice
        builder.AddBox(new Vector3(0f, totalH + 0.28f, mainZ), new Vector3(mainW + 0.42f, 0.56f, mainD + 0.42f), trimCol);
        builder.AddBox(new Vector3(0f, totalH + 0.08f, mainZ), new Vector3(mainW - 0.5f, 0.16f, mainD - 0.5f), roofCol);

        // Windows & staggered balconies on main volume
        PopulateFacadeWindows(ref rng, new Vector3(0f, 0f, mainZ), mainW, mainD, groundH, floorH, floors - 1, trimCol, glassCol, wallCol, addBalconies: true, addPilasters: false);

        // Entrance canopy on ground floor
        float canW = Mathf.Min(3.4f, mainW * 0.36f);
        builder.AddBox(new Vector3(0f, groundH - 0.35f, mainZ + mainD * 0.5f + 0.85f), new Vector3(canW, 0.28f, 1.7f), trimCol);
        builder.AddBox(new Vector3(-canW * 0.42f, (groundH - 0.45f) * 0.5f, mainZ + mainD * 0.5f + 1.45f), new Vector3(0.22f, groundH - 0.45f, 0.22f), metalCol, 0f, 0f, 0.5f);
        builder.AddBox(new Vector3( canW * 0.42f, (groundH - 0.45f) * 0.5f, mainZ + mainD * 0.5f + 1.45f), new Vector3(0.22f, groundH - 0.45f, 0.22f), metalCol, 0f, 0f, 0.5f);

        // Optional L-wing (slightly shorter or equal height)
        if (isLShape)
        {
            float wingW = w * rng.Range(0.42f, 0.54f);
            float wingD = d - mainD;
            float wingX = (rng.Chance(0.5f) ? -1f : 1f) * (w * 0.5f - wingW * 0.5f);
            float wingZ = mainZ + mainD * 0.5f + wingD * 0.5f;
            int wingFloors = Mathf.Max(3, floors - rng.RangeInt(0, 2));
            float wingH = groundH + (wingFloors - 1) * floorH;
            builder.AddBox(new Vector3(wingX, (groundH - skirt) * 0.5f, wingZ), new Vector3(wingW + 0.3f, groundH + skirt, wingD + 0.3f), trimCol);
            builder.AddBox(new Vector3(wingX, groundH + (wingH - groundH) * 0.5f, wingZ), new Vector3(wingW, wingH - groundH, wingD), accentCol);
            builder.AddBox(new Vector3(wingX, wingH + 0.24f, wingZ), new Vector3(wingW + 0.36f, 0.48f, wingD + 0.36f), trimCol);
            PopulateFacadeWindows(ref rng, new Vector3(wingX, 0f, wingZ), wingW, wingD, groundH, floorH, wingFloors - 1, trimCol, glassCol, accentCol, addBalconies: false, addPilasters: false);
        }

        // Rooftop stairwell penthouse + AC units + TV antenna
        float phW = Mathf.Min(3.2f, mainW * 0.32f), phD = Mathf.Min(2.6f, mainD * 0.48f);
        float phX = rng.Range(-mainW * 0.22f, mainW * 0.22f);
        builder.AddBox(new Vector3(phX, totalH + 1.25f, mainZ), new Vector3(phW, 2.5f, phD), trimCol);
        AddRooftopProps(ref rng, new Vector3(0f, totalH + 0.25f, mainZ), mainW * 0.8f, mainD * 0.7f, metalCol, trimCol, includeMast: rng.Chance(0.6f), includeWaterTank: rng.Chance(0.45f));
    }

    // -------------------------------------------------------------------------
    // 2) OfficeTower: Podium base + stepped setback tower + vertical pilasters + mast
    // -------------------------------------------------------------------------
    void BuildOfficeTower(ref DetRng rng, float w, float d, float skirt, Color wallCol, Color trimCol, Color roofCol, Color glassCol, Color metalCol, out int floors, out float totalH)
    {
        int podiumFloors = rng.RangeInt(1, 3);
        int towerFloors = rng.RangeInt(4, 8);
        floors = podiumFloors + towerFloors;
        float floorH = rng.Range(3.15f, 3.55f);
        float podH = podiumFloors * floorH + 0.6f;
        totalH = podH + towerFloors * floorH;

        // Podium base
        builder.AddBox(new Vector3(0f, (podH - skirt) * 0.5f, 0f), new Vector3(w, podH + skirt, d), trimCol);
        builder.AddBox(new Vector3(0f, podH + 0.22f, 0f), new Vector3(w + 0.35f, 0.44f, d + 0.35f), wallCol);
        PopulateFacadeWindows(ref rng, Vector3.zero, w, d, 0.8f, floorH, podiumFloors, trimCol, glassCol, trimCol, addBalconies: false, addPilasters: true);

        // Stepped upper tower (offset slightly for modern asymmetry)
        float tw = w * rng.Range(0.62f, 0.78f);
        float td = d * rng.Range(0.62f, 0.78f);
        float ox = rng.Range(-(w - tw) * 0.35f, (w - tw) * 0.35f);
        float oz = rng.Range(-(d - td) * 0.35f, (d - td) * 0.35f);
        builder.AddBox(new Vector3(ox, podH + (totalH - podH) * 0.5f, oz), new Vector3(tw, totalH - podH, td), wallCol);
        builder.AddBox(new Vector3(ox, totalH + 0.35f, oz), new Vector3(tw + 0.45f, 0.70f, td + 0.45f), trimCol);
        builder.AddBox(new Vector3(ox, totalH + 0.12f, oz), new Vector3(tw - 0.5f, 0.20f, td - 0.5f), roofCol);

        PopulateFacadeWindows(ref rng, new Vector3(ox, 0f, oz), tw, td, podH + 0.2f, floorH, towerFloors, trimCol, glassCol, wallCol, addBalconies: false, addPilasters: true);

        // Mechanical crown + tall comms spire with red aviation beacon
        float cw = tw * 0.55f, cd = td * 0.55f;
        builder.AddBox(new Vector3(ox, totalH + 1.35f, oz), new Vector3(cw, 2.3f, cd), trimCol);
        AddRooftopProps(ref rng, new Vector3(ox, totalH + 2.5f, oz), cw * 0.8f, cd * 0.8f, metalCol, trimCol, includeMast: true, includeWaterTank: false);
    }

    // -------------------------------------------------------------------------
    // 3) FactoryHall: Wide industrial hall with sawtooth roof, buttresses & chimney
    // -------------------------------------------------------------------------
    void BuildFactoryHall(ref DetRng rng, float w, float d, float skirt, Color wallCol, Color trimCol, Color roofCol, Color glassCol, Color metalCol, Color rustCol, out int floors, out float totalH)
    {
        floors = 2;
        float wallH = rng.Range(6.2f, 8.8f);
        float sawH = rng.Range(2.1f, 3.0f);
        totalH = wallH + sawH;

        float hallW = w * 0.92f;
        float hallD = d * 0.82f;
        builder.AddBox(new Vector3(0f, (wallH - skirt) * 0.5f, 0f), new Vector3(hallW, wallH + skirt, hallD), wallCol);

        // Exterior structural concrete buttresses along both long walls
        int bays = Mathf.Max(3, Mathf.RoundToInt(hallW / 3.4f));
        for (int i = 0; i <= bays; i++)
        {
            float bx = -hallW * 0.5f + (i / (float)bays) * hallW;
            builder.AddBox(new Vector3(bx, (wallH - 0.4f) * 0.5f, hallD * 0.5f + 0.22f), new Vector3(0.45f, wallH - 0.2f, 0.45f), trimCol);
            builder.AddBox(new Vector3(bx, (wallH - 0.4f) * 0.5f, -hallD * 0.5f - 0.22f), new Vector3(0.45f, wallH - 0.2f, 0.45f), trimCol);
        }

        // True Sawtooth Roof (3-5 bays with glazed clerestory vertical face!)
        int sawCount = rng.RangeInt(3, 5);
        float segW = hallW / sawCount;
        float z0 = -hallD * 0.5f, z1 = hallD * 0.5f;
        for (int s = 0; s < sawCount; s++)
        {
            float x0 = -hallW * 0.5f + s * segW;
            float x1 = x0 + segW;
            float litSeed = rng.Chance(0.55f) ? rng.Range(0.22f, 0.92f) : 0f;
            // Vertical clerestory glass face at x0
            builder.AddQuad(new Vector3(x0, wallH, z1), new Vector3(x0, wallH + sawH, z1), new Vector3(x0, wallH + sawH, z0), new Vector3(x0, wallH, z0), glassCol, 1f, litSeed, 0.15f);
            // Sloped roof deck from (x0, wallH+sawH) down to (x1, wallH)
            builder.AddQuad(new Vector3(x0, wallH + sawH, z0), new Vector3(x0, wallH + sawH, z1), new Vector3(x1, wallH, z1), new Vector3(x1, wallH, z0), roofCol, 0f, 0f, 0.35f);
            // Side gable triangles
            builder.AddTri(new Vector3(x1, wallH, z1), new Vector3(x0, wallH + sawH, z1), new Vector3(x0, wallH, z1), trimCol);
            builder.AddTri(new Vector3(x0, wallH, z0), new Vector3(x0, wallH + sawH, z0), new Vector3(x1, wallH, z0), trimCol);
        }

        // Large rolling industrial cargo bay door on front face
        float doorW = Mathf.Min(4.2f, hallW * 0.34f);
        float doorH = Mathf.Min(4.2f, wallH * 0.62f);
        builder.AddBox(new Vector3(0f, doorH * 0.5f, hallD * 0.5f + 0.08f), new Vector3(doorW + 0.45f, doorH + 0.25f, 0.26f), trimCol);
        builder.AddBox(new Vector3(0f, doorH * 0.5f, hallD * 0.5f + 0.14f), new Vector3(doorW, doorH - 0.1f, 0.12f), metalCol, 0f, 0f, 0.55f);

        // High factory side windows
        PopulateFacadeWindows(ref rng, Vector3.zero, hallW, hallD, wallH * 0.52f, 2.6f, 1, trimCol, glassCol, wallCol, addBalconies: false, addPilasters: false);

        // Tall tapered industrial smokestack chimney
        float chimH = wallH + rng.Range(6.5f, 11.5f);
        float chimX = (rng.Chance(0.5f) ? -1f : 1f) * (hallW * 0.42f);
        float chimZ = -hallD * 0.35f;
        builder.AddCylinder(new Vector3(chimX, -skirt, chimZ), 1.05f, 0.62f, chimH + skirt, 8, rustCol, 0.15f);
        // Chimney top band
        builder.AddCylinder(new Vector3(chimX, chimH - 0.8f, chimZ), 0.70f, 0.70f, 0.55f, 8, trimCol, 0.2f);
        totalH = Mathf.Max(totalH, chimH);
    }

    // -------------------------------------------------------------------------
    // 4) Warehouse: Gable steel depot + loading dock canopy + storage silos
    // -------------------------------------------------------------------------
    void BuildWarehouse(ref DetRng rng, float w, float d, float skirt, Color wallCol, Color trimCol, Color roofCol, Color glassCol, Color metalCol, Color rustCol, out int floors, out float totalH)
    {
        floors = 1;
        float wallH = rng.Range(4.8f, 6.6f);
        float ridgeH = rng.Range(2.2f, 3.4f);
        totalH = wallH + ridgeH;

        float depW = w * 0.74f;
        float depD = d * 0.90f;
        float depX = -w * 0.10f;

        builder.AddBox(new Vector3(depX, (wallH - skirt) * 0.5f, 0f), new Vector3(depW, wallH + skirt, depD), wallCol, 0f, 0f, 0.25f);
        builder.AddGableRoof(new Vector3(depX, wallH, 0f), depW + 0.7f, depD + 0.5f, ridgeH, roofCol, trimCol, 0.35f);

        // Loading dock canopy along front
        builder.AddBox(new Vector3(depX, wallH * 0.62f, depD * 0.5f + 1.0f), new Vector3(depW * 0.82f, 0.28f, 2.0f), rustCol, 0f, 0f, 0.4f);
        // 2 cargo bay doors
        for (int s = -1; s <= 1; s += 2)
        {
            float dx = depX + s * depW * 0.22f;
            builder.AddBox(new Vector3(dx, 1.9f, depD * 0.5f + 0.08f), new Vector3(2.8f, 3.8f, 0.22f), metalCol, 0f, 0f, 0.55f);
        }

        // 1 or 2 cylindrical storage silos beside warehouse + connecting overhead pipe
        int siloCnt = rng.RangeInt(1, 3);
        float siloR = Mathf.Min(1.65f, (w - depW) * 0.42f);
        float siloX = depX + depW * 0.5f + siloR + 0.45f;
        for (int k = 0; k < siloCnt; k++)
        {
            float sz = siloCnt == 1 ? 0f : (k == 0 ? -depD * 0.24f : depD * 0.24f);
            float sh = wallH + rng.Range(1.2f, 3.4f);
            builder.AddCylinder(new Vector3(siloX, -skirt, sz), siloR, siloR, sh + skirt, 10, metalCol, 0.55f);
            builder.AddCylinder(new Vector3(siloX, sh, sz), siloR, siloR * 0.3f, 0.9f, 10, rustCol, 0.45f);
            // Overhead connecting duct to depot
            builder.AddBox(new Vector3((depX + depW * 0.5f + siloX) * 0.5f, wallH * 0.82f, sz), new Vector3(siloR + 0.8f, 0.55f, 0.55f), trimCol, 0f, 0f, 0.4f);
        }
    }

    // -------------------------------------------------------------------------
    // 5) CourtyardBlock: U-shape perimeter block with ground colonnade & water tower
    // -------------------------------------------------------------------------
    void BuildCourtyardBlock(ref DetRng rng, float w, float d, float skirt, Color wallCol, Color accentCol, Color trimCol, Color roofCol, Color glassCol, Color metalCol, out int floors, out float totalH)
    {
        floors = rng.RangeInt(3, 6);
        float floorH = rng.Range(2.9f, 3.25f);
        float groundH = floorH + 0.5f;
        totalH = groundH + (floors - 1) * floorH;

        float barD = d * 0.36f;
        float wingW = w * 0.34f;
        float wingD = d - barD;

        // Back bar (-Z)
        float backZ = -d * 0.5f + barD * 0.5f;
        builder.AddBox(new Vector3(0f, (totalH - skirt) * 0.5f, backZ), new Vector3(w, totalH + skirt, barD), wallCol);
        builder.AddBox(new Vector3(0f, totalH + 0.25f, backZ), new Vector3(w + 0.32f, 0.50f, barD + 0.32f), trimCol);
        PopulateFacadeWindows(ref rng, new Vector3(0f, 0f, backZ), w, barD, groundH, floorH, floors - 1, trimCol, glassCol, wallCol, addBalconies: false, addPilasters: false);

        // Left & right wings forming U-courtyard
        float wingZ = backZ + barD * 0.5f + wingD * 0.5f;
        for (int s = -1; s <= 1; s += 2)
        {
            float wx = s * (w * 0.5f - wingW * 0.5f);
            int wf = Mathf.Max(2, floors - (s > 0 && rng.Chance(0.5f) ? 1 : 0));
            float wh = groundH + (wf - 1) * floorH;
            builder.AddBox(new Vector3(wx, (wh - skirt) * 0.5f, wingZ), new Vector3(wingW, wh + skirt, wingD), accentCol);
            builder.AddBox(new Vector3(wx, wh + 0.22f, wingZ), new Vector3(wingW + 0.28f, 0.44f, wingD + 0.28f), trimCol);
            PopulateFacadeWindows(ref rng, new Vector3(wx, 0f, wingZ), wingW, wingD, groundH, floorH, wf - 1, trimCol, glassCol, accentCol, addBalconies: false, addPilasters: false);
        }

        // Low courtyard wall/plaza floor
        builder.AddBox(new Vector3(0f, -skirt * 0.5f + 0.15f, wingZ), new Vector3(w - wingW * 1.9f, skirt + 0.3f, wingD * 0.9f), roofCol);

        // Elevated water tower on rooftop
        AddRooftopProps(ref rng, new Vector3(0f, totalH + 0.25f, backZ), w * 0.75f, barD * 0.7f, metalCol, trimCol, includeMast: false, includeWaterTank: true);
    }

    // -------------------------------------------------------------------------
    // 6) CivicStation: Asymmetric brutalist stepped concrete block + radar/cooling
    // -------------------------------------------------------------------------
    void BuildCivicStation(ref DetRng rng, float w, float d, float skirt, Color wallCol, Color trimCol, Color roofCol, Color glassCol, Color metalCol, Color rustCol, out int floors, out float totalH)
    {
        floors = rng.RangeInt(2, 5);
        float h1 = rng.Range(5.8f, 9.2f);
        float h2 = h1 + rng.Range(3.2f, 5.5f);
        totalH = h2;

        // Lower wide concrete block
        builder.AddBox(new Vector3(0f, (h1 - skirt) * 0.5f, 0f), new Vector3(w * 0.94f, h1 + skirt, d * 0.92f), wallCol);
        builder.AddBox(new Vector3(0f, h1 + 0.24f, 0f), new Vector3(w * 0.98f, 0.48f, d * 0.96f), trimCol);
        PopulateFacadeWindows(ref rng, Vector3.zero, w * 0.94f, d * 0.92f, 1.4f, 3.1f, Mathf.Max(1, (int)((h1 - 1.6f) / 3.1f)), trimCol, glassCol, wallCol, addBalconies: false, addPilasters: true);

        // Upper asymmetric concrete core
        float uw = w * rng.Range(0.42f, 0.58f);
        float ud = d * rng.Range(0.45f, 0.62f);
        float ux = (rng.Chance(0.5f) ? -1f : 1f) * (w * 0.20f);
        float uz = (rng.Chance(0.5f) ? -1f : 1f) * (d * 0.14f);
        builder.AddBox(new Vector3(ux, h1 + (h2 - h1) * 0.5f, uz), new Vector3(uw, h2 - h1, ud), trimCol);
        builder.AddBox(new Vector3(ux, h2 + 0.20f, uz), new Vector3(uw + 0.30f, 0.40f, ud + 0.30f), wallCol);

        // Heavy louver vents & rooftop cooling tower / radar mast
        AddRooftopProps(ref rng, new Vector3(ux, h2 + 0.35f, uz), uw * 0.7f, ud * 0.7f, metalCol, rustCol, includeMast: true, includeWaterTank: rng.Chance(0.5f));
        AddRooftopProps(ref rng, new Vector3(-ux, h1 + 0.35f, -uz), w * 0.35f, d * 0.35f, metalCol, trimCol, includeMast: false, includeWaterTank: true);
    }

    // -------------------------------------------------------------------------
    // Shared Architectural Grammar Helpers
    // -------------------------------------------------------------------------
    void PopulateFacadeWindows(
        ref DetRng rng,
        Vector3 boxCenterXZ,
        float w,
        float d,
        float startY,
        float floorH,
        int floorCount,
        Color frameCol,
        Color glassCol,
        Color wallCol,
        bool addBalconies,
        bool addPilasters)
    {
        if (floorCount <= 0) return;
        float baySpacing = rng.Range(2.15f, 2.75f);
        float winW = Mathf.Clamp(baySpacing * rng.Range(0.48f, 0.64f), 0.95f, 1.65f);
        float winH = Mathf.Clamp(floorH * rng.Range(0.46f, 0.60f), 1.15f, 1.85f);
        float litRate = rng.Range(0.32f, 0.62f);

        int baysX = Mathf.Max(1, Mathf.FloorToInt((w - 1.2f) / baySpacing));
        int baysZ = Mathf.Max(1, Mathf.FloorToInt((d - 1.2f) / baySpacing));

        // Optional vertical concrete pilasters
        if (addPilasters)
        {
            float totalH = floorCount * floorH;
            float midY = startY + totalH * 0.5f;
            for (int i = 0; i <= baysX; i++)
            {
                float px = boxCenterXZ.x - (baysX * baySpacing) * 0.5f + i * baySpacing;
                builder.AddBox(new Vector3(px, midY, boxCenterXZ.z + d * 0.5f + 0.14f), new Vector3(0.32f, totalH, 0.28f), frameCol);
                builder.AddBox(new Vector3(px, midY, boxCenterXZ.z - d * 0.5f - 0.14f), new Vector3(0.32f, totalH, 0.28f), frameCol);
            }
            for (int i = 0; i <= baysZ; i++)
            {
                float pz = boxCenterXZ.z - (baysZ * baySpacing) * 0.5f + i * baySpacing;
                builder.AddBox(new Vector3(boxCenterXZ.x + w * 0.5f + 0.14f, midY, pz), new Vector3(0.28f, totalH, 0.32f), frameCol);
                builder.AddBox(new Vector3(boxCenterXZ.x - w * 0.5f - 0.14f, midY, pz), new Vector3(0.28f, totalH, 0.32f), frameCol);
            }
        }

        for (int f = 0; f < floorCount; f++)
        {
            float wy = startY + f * floorH + floorH * 0.52f;
            // Front (+Z) & Back (-Z) walls
            for (int i = 0; i < baysX; i++)
            {
                float wx = boxCenterXZ.x - ((baysX - 1) * baySpacing) * 0.5f + i * baySpacing;
                float litF = rng.Chance(litRate) ? rng.Range(0.18f, 0.96f) : 0f;
                float litB = rng.Chance(litRate) ? rng.Range(0.18f, 0.96f) : 0f;
                builder.AddRecessedWindow(new Vector3(wx, wy, boxCenterXZ.z + d * 0.5f), Vector3.forward, Vector3.left, winW, winH, 0.22f, frameCol, glassCol, frameCol, litF);
                builder.AddRecessedWindow(new Vector3(wx, wy, boxCenterXZ.z - d * 0.5f), Vector3.back, Vector3.right, winW, winH, 0.22f, frameCol, glassCol, frameCol, litB);

                if (addBalconies && ((i + f) % 2 == 0) && rng.Chance(0.68f))
                {
                    float balY = startY + f * floorH + 0.12f;
                    builder.AddBox(new Vector3(wx, balY, boxCenterXZ.z + d * 0.5f + 0.55f), new Vector3(winW + 0.45f, 0.22f, 1.1f), frameCol);
                    builder.AddBox(new Vector3(wx, balY + 0.52f, boxCenterXZ.z + d * 0.5f + 1.02f), new Vector3(winW + 0.45f, 0.85f, 0.14f), wallCol);
                }
            }
            // Right (+X) & Left (-X) walls
            for (int i = 0; i < baysZ; i++)
            {
                float wz = boxCenterXZ.z - ((baysZ - 1) * baySpacing) * 0.5f + i * baySpacing;
                float litR = rng.Chance(litRate) ? rng.Range(0.18f, 0.96f) : 0f;
                float litL = rng.Chance(litRate) ? rng.Range(0.18f, 0.96f) : 0f;
                builder.AddRecessedWindow(new Vector3(boxCenterXZ.x + w * 0.5f, wy, wz), Vector3.right, Vector3.forward, winW, winH, 0.22f, frameCol, glassCol, frameCol, litR);
                builder.AddRecessedWindow(new Vector3(boxCenterXZ.x - w * 0.5f, wy, wz), Vector3.left, Vector3.back, winW, winH, 0.22f, frameCol, glassCol, frameCol, litL);
            }
        }
    }

    void AddRooftopProps(ref DetRng rng, Vector3 roofCenter, float spanW, float spanD, Color metalCol, Color trimCol, bool includeMast, bool includeWaterTank)
    {
        // 1-3 HVAC / AC units
        int hvacCnt = rng.RangeInt(1, 4);
        for (int i = 0; i < hvacCnt; i++)
        {
            float hx = roofCenter.x + rng.Range(-spanW * 0.38f, spanW * 0.38f);
            float hz = roofCenter.z + rng.Range(-spanD * 0.38f, spanD * 0.38f);
            float bw = rng.Range(0.9f, 1.8f), bh = rng.Range(0.65f, 1.15f), bd = rng.Range(0.8f, 1.5f);
            builder.AddBox(new Vector3(hx, roofCenter.y + bh * 0.5f, hz), new Vector3(bw, bh, bd), metalCol, 0f, 0f, 0.45f);
        }

        // Elevated water tank on 4 steel stilts
        if (includeWaterTank)
        {
            float tx = roofCenter.x + rng.Range(-spanW * 0.25f, spanW * 0.25f);
            float tz = roofCenter.z + rng.Range(-spanD * 0.25f, spanD * 0.25f);
            float legH = 1.35f;
            float r = rng.Range(0.75f, 1.15f);
            for (int lx = -1; lx <= 1; lx += 2)
                for (int lz = -1; lz <= 1; lz += 2)
                    builder.AddBox(new Vector3(tx + lx * r * 0.55f, roofCenter.y + legH * 0.5f, tz + lz * r * 0.55f), new Vector3(0.16f, legH, 0.16f), trimCol, 0f, 0f, 0.5f);
            builder.AddCylinder(new Vector3(tx, roofCenter.y + legH, tz), r, r, rng.Range(1.5f, 2.2f), 8, metalCol, 0.4f);
        }

        // Communications / antenna mast with glowing red aviation beacon tip (winSeed = 2.0)
        if (includeMast)
        {
            float mx = roofCenter.x + rng.Range(-spanW * 0.22f, spanW * 0.22f);
            float mz = roofCenter.z + rng.Range(-spanD * 0.22f, spanD * 0.22f);
            float mh = rng.Range(3.2f, 6.2f);
            builder.AddCylinder(new Vector3(mx, roofCenter.y, mz), 0.18f, 0.06f, mh, 6, metalCol, 0.65f);
            builder.AddBox(new Vector3(mx, roofCenter.y + mh * 0.65f, mz), new Vector3(1.5f, 0.10f, 0.10f), metalCol, 0f, 0f, 0.65f);
            // Red beacon bulb (winSeed = 2.0 triggers red aviation pulse in Stage8F/Building)
            builder.AddBox(new Vector3(mx, roofCenter.y + mh + 0.18f, mz), new Vector3(0.32f, 0.32f, 0.32f), new Color(0.95f, 0.15f, 0.10f), 1f, 2.0f, 0f);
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

        float infPad = 3.6f; // Tank C-space inflation around buildings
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
