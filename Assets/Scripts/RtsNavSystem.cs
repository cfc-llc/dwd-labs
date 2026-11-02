using System.Collections.Generic;
using UnityEngine;

// Stage 3: Roads, Obstacles, Dual-Route A* Pathfinding & Dynamic Roadblocks for Unity.
public class RtsNavSystem : MonoBehaviour
{
    public const float GridMin = -180f;
    public const float GridMax = 180f;
    public const float CellSize = 3.0f;
    public const int GridDim = 120; // 360 / 3.0 = 120
    public const float TankClearance = 6.5f;

    public enum RoadblockState
    {
        None = 0,
        WestBlocked = 1,
        EastBlocked = 2
    }

    public class ObstacleDef
    {
        public string name;
        public Rect rectXZ;
        public GameObject body;
        public bool active;
    }

    public class CoverDef
    {
        public string name;
        public string title;
        public Vector3 pos;
        public Vector3 size;
        public Rect rectXZ;
        public GameObject body;
        public TextMesh label;
        public int shellsBlocked;
    }

    public static RtsNavSystem Instance { get; private set; }

    public RoadblockState roadblockMode = RoadblockState.None;
    public List<ObstacleDef> obstacles = new List<ObstacleDef>();
    public List<CoverDef> tacticalCovers = new List<CoverDef>();

    int gateWestIdx = -1;
    int gateEastIdx = -1;
    TextMesh gateWestLabel;
    TextMesh gateEastLabel;

    bool[,] solidGrid = new bool[GridDim, GridDim];
    float[,] weightGrid = new float[GridDim, GridDim];

    void Awake()
    {
        Instance = this;
        BuildRoadsAndObstacles();
        RebuildNavGrid();
    }

    public void EnsureInitialized()
    {
        if (Instance == null) Instance = this;
        if (obstacles.Count == 0)
        {
            BuildRoadsAndObstacles();
            RebuildNavGrid();
        }
    }

    // Stage 4B: enemy tanks and their wrecks are static obstacles for pathfinding.
    public void AddStaticObstacle(string obsName, Rect rectXZ)
    {
        EnsureInitialized();
        obstacles.RemoveAll(o => o.name == obsName);
        obstacles.Add(new ObstacleDef { name = obsName, rectXZ = rectXZ, body = null, active = true });
        RebuildNavGrid();
        AllTanksCleanup();
        foreach (var t in TankController.AllTanks) if (t && t.HasMoveOrder) t.Repath();
    }

    public void RemoveStaticObstacle(string obsName)
    {
        if (obstacles.RemoveAll(o => o.name == obsName) > 0) RebuildNavGrid();
    }

    void BuildRoadsAndObstacles()
    {
        obstacles.Clear();

        // Ground / Road visual strips
        Color roadColor = new Color(0.27f, 0.26f, 0.23f);
        Color westRoadColor = new Color(0.32f, 0.28f, 0.22f);
        Color eastRoadColor = new Color(0.24f, 0.28f, 0.32f);

        CreateRoadStrip("RoadSouthCross", new Vector3(2f, 0.03f, 38f), new Vector3(82f, 0.04f, 10f), roadColor);
        CreateRoadStrip("RoadNorthCross", new Vector3(2f, 0.03f, 86f), new Vector3(82f, 0.04f, 11f), roadColor);
        CreateRoadStrip("RoadWestNarrow", new Vector3(-32f, 0.04f, 62f), new Vector3(13f, 0.04f, 48f), westRoadColor);
        CreateRoadStrip("RoadEastWide", new Vector3(37f, 0.04f, 62f), new Vector3(22f, 0.04f, 48f), eastRoadColor);
        CreateRoadStrip("RoadNorthOutpost", new Vector3(0f, 0.05f, 96f), new Vector3(30f, 0.04f, 16f), roadColor);

        Color wallColor = new Color(0.38f, 0.35f, 0.31f);
        Color rockColor = new Color(0.30f, 0.28f, 0.26f);
        Color gateColor = new Color(0.92f, 0.32f, 0.10f);

        // 1. Central Barrier: x in [-22, +22], z in [56, 68]
        CreateObstacle("ObstacleCenter", new Vector3(0f, 4f, 62f), new Vector3(44f, 8f, 12f), wallColor, true, "CENTRAL BARRIER");

        // 2. West Wall: x in [-74, -42], z in [51, 73] -> leaves 20m gap at x in [-42, -22] (center -32)
        CreateObstacle("ObstacleWestWall", new Vector3(-58f, 4f, 62f), new Vector3(32f, 8f, 22f), rockColor, true, "");
        CreateObstacle("ObstacleWestBorder", new Vector3(-128f, 4f, 62f), new Vector3(108f, 8f, 12f), rockColor, true, "");

        // 3. East Wall: x in [+52, +84], z in [51, 73] -> leaves 30m gap at x in [+22, +52] (center +37)
        CreateObstacle("ObstacleEastWall", new Vector3(68f, 4f, 62f), new Vector3(32f, 8f, 22f), rockColor, true, "");
        CreateObstacle("ObstacleEastBorder", new Vector3(132f, 4f, 62f), new Vector3(96f, 8f, 12f), rockColor, true, "");

        // 4. Dynamic Gate West (blocks x in [-42, -22] when active)
        gateWestIdx = CreateObstacle("GateWest", new Vector3(-32f, 3f, 62f), new Vector3(19.5f, 6f, 5f), gateColor, false, "");
        gateWestLabel = CreateFloatingLabel("WestRouteLabel", new Vector3(-32f, 9.5f, 62f), "WEST PASS (Narrow): OPEN", new Color(0.3f, 1f, 0.5f));

        // 5. Dynamic Gate East (blocks x in [+22, +52] when active)
        gateEastIdx = CreateObstacle("GateEast", new Vector3(37f, 3f, 62f), new Vector3(29.5f, 6f, 5f), gateColor, false, "");
        gateEastLabel = CreateFloatingLabel("EastRouteLabel", new Vector3(37f, 9.5f, 62f), "EAST ROUTE (Wide): OPEN", new Color(0.3f, 0.9f, 1f));

        // 6. Stage 6C: 3 Tactical Covers (Boulders & Armored Wreck) blocking physical LoS & shells
        BuildTacticalCovers();
    }

    void BuildTacticalCovers()
    {
        tacticalCovers.Clear();
        CreateTacticalCover(
            "CoverWestBoulder",
            "Cover 1: West Boulder",
            new Vector3(-58f, 2.2f, 98f),
            new Vector3(7.5f, 4.4f, 5.2f),
            new Color(0.45f, 0.42f, 0.37f),
            false);
        CreateTacticalCover(
            "CoverCentralWreck",
            "Cover 2: Armored Wreck",
            new Vector3(68f, 2.2f, 98f),
            new Vector3(7.2f, 4.4f, 5.0f),
            new Color(0.32f, 0.23f, 0.18f),
            true);
        CreateTacticalCover(
            "CoverRadarRock",
            "Cover 3: Radar Rock",
            new Vector3(-62f, 2.2f, -18f),
            new Vector3(7.5f, 4.4f, 5.2f),
            new Color(0.42f, 0.40f, 0.35f),
            false);
    }

    void CreateTacticalCover(string coverName, string title, Vector3 pos, Vector3 size, Color color, bool isWreck)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = coverName;
        go.transform.SetParent(transform, false);
        go.transform.position = pos;
        go.transform.localScale = size;

        var shader = Shader.Find("Universal Render Pipeline/Lit");
        if (!shader) shader = Shader.Find("Standard");
        var mat = new Material(shader) { color = color };
        var mr = go.GetComponent<MeshRenderer>();
        if (mr) mr.sharedMaterial = mat;

        // Upper cap / wreck turret silhouette (visual only, collider removed so main BoxCollider handles all physics)
        var cap = GameObject.CreatePrimitive(isWreck ? PrimitiveType.Cylinder : PrimitiveType.Cube);
        cap.name = coverName + "_Cap";
        cap.transform.SetParent(go.transform, false);
        cap.transform.localPosition = new Vector3(0f, 0.55f, 0f);
        cap.transform.localScale = isWreck ? new Vector3(0.55f, 0.35f, 0.55f) : new Vector3(0.65f, 0.45f, 0.65f);
        var capCol = cap.GetComponent<Collider>();
        if (capCol) DestroyImmediate(capCol);
        var capMr = cap.GetComponent<MeshRenderer>();
        if (capMr)
        {
            var capMat = new Material(shader) { color = color * 0.85f };
            capMr.sharedMaterial = capMat;
        }

        var tm = CreateFloatingLabel(
            coverName + "_Label",
            pos + new Vector3(0f, size.y * 0.5f + 3.2f, 0f),
            $"{title} [Blocked: 0]",
            new Color(1f, 0.85f, 0.35f));

        Rect rect = new Rect(pos.x - size.x * 0.5f, pos.z - size.z * 0.5f, size.x, size.z);
        obstacles.Add(new ObstacleDef
        {
            name = coverName,
            rectXZ = rect,
            body = go,
            active = true
        });
        tacticalCovers.Add(new CoverDef
        {
            name = coverName,
            title = title,
            pos = pos,
            size = size,
            rectXZ = rect,
            body = go,
            label = tm,
            shellsBlocked = 0
        });
    }

    public List<CoverDef> GetTacticalCovers()
    {
        EnsureInitialized();
        return tacticalCovers;
    }

    public CoverDef FindCoverByCollider(Collider col)
    {
        if (!col) return null;
        foreach (var c in tacticalCovers)
        {
            if (c.body && (col.gameObject == c.body || col.transform.IsChildOf(c.body.transform)))
                return c;
        }
        return null;
    }

    public void RecordCoverHit(CoverDef cover)
    {
        if (cover == null) return;
        cover.shellsBlocked++;
        if (cover.label)
            cover.label.text = $"{cover.title} [Blocked: {cover.shellsBlocked}]";
    }

    public void ResetCoverCounters()
    {
        foreach (var c in tacticalCovers)
        {
            c.shellsBlocked = 0;
            if (c.label)
                c.label.text = $"{c.title} [Blocked: 0]";
        }
    }

    public int GetTotalShellsBlocked()
    {
        int sum = 0;
        foreach (var c in tacticalCovers) sum += c.shellsBlocked;
        return sum;
    }

    void CreateRoadStrip(string stripName, Vector3 pos, Vector3 size, Color color)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = stripName;
        go.transform.SetParent(transform, false);
        go.transform.position = pos;
        go.transform.localScale = size;
        var col = go.GetComponent<Collider>();
        if (col) DestroyImmediate(col);
        var mr = go.GetComponent<MeshRenderer>();
        if (mr)
        {
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (!shader) shader = Shader.Find("Standard");
            var mat = new Material(shader);
            mat.color = color;
            mr.sharedMaterial = mat;
        }
    }

    int CreateObstacle(string obsName, Vector3 pos, Vector3 size, Color color, bool active, string labelText)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = obsName;
        go.transform.SetParent(transform, false);
        go.transform.position = pos;
        go.transform.localScale = size;

        var mr = go.GetComponent<MeshRenderer>();
        if (mr)
        {
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (!shader) shader = Shader.Find("Standard");
            var mat = new Material(shader);
            mat.color = color;
            mr.sharedMaterial = mat;
        }

        if (!string.IsNullOrEmpty(labelText))
        {
            CreateFloatingLabel(obsName + "_Label", pos + new Vector3(0f, size.y * 0.5f + 2.5f, 0f), labelText, new Color(0.95f, 0.85f, 0.65f));
        }

        go.SetActive(active);

        Rect rect = new Rect(pos.x - size.x * 0.5f, pos.z - size.z * 0.5f, size.x, size.z);
        obstacles.Add(new ObstacleDef
        {
            name = obsName,
            rectXZ = rect,
            body = go,
            active = active
        });
        return obstacles.Count - 1;
    }

    TextMesh CreateFloatingLabel(string objName, Vector3 pos, string text, Color color)
    {
        var go = new GameObject(objName);
        go.transform.SetParent(transform, false);
        go.transform.position = pos;
        go.transform.rotation = Quaternion.Euler(35f, 0f, 0f);
        var tm = go.AddComponent<TextMesh>();
        tm.text = text;
        tm.fontSize = 36;
        tm.characterSize = 0.45f;
        tm.anchor = TextAnchor.MiddleCenter;
        tm.alignment = TextAlignment.Center;
        tm.color = color;
        return tm;
    }

    public void RebuildNavGrid()
    {
        for (int x = 0; x < GridDim; x++)
        {
            for (int z = 0; z < GridDim; z++)
            {
                solidGrid[x, z] = false;
                weightGrid[x, z] = 1.0f;
            }
        }

        // Road weight preference
        SetWeightRect(new Rect(-36f, 34f, 8f, 56f), 0.85f); // West pass centerline
        SetWeightRect(new Rect(30f, 34f, 14f, 56f), 0.85f); // East route centerline

        // Shoulder margin around active obstacles
        float shoulder = TankClearance + 3.0f;
        foreach (var obs in obstacles)
        {
            if (!obs.active) continue;
            Rect r = GrowRect(obs.rectXZ, shoulder);
            SetWeightRect(r, 1.65f);
        }

        // Solid obstacle inflation
        foreach (var obs in obstacles)
        {
            if (!obs.active) continue;
            Rect r = GrowRect(obs.rectXZ, TankClearance);
            Vector2Int minC = WorldToCell(new Vector3(r.xMin, 0f, r.yMin));
            Vector2Int maxC = WorldToCell(new Vector3(r.xMax, 0f, r.yMax));
            for (int cx = minC.x; cx <= maxC.x; cx++)
            {
                for (int cz = minC.y; cz <= maxC.y; cz++)
                {
                    if (InBounds(cx, cz))
                    {
                        Vector3 wp = CellToWorld(cx, cz);
                        if (r.Contains(new Vector2(wp.x, wp.z)))
                        {
                            solidGrid[cx, cz] = true;
                        }
                    }
                }
            }
        }
    }

    void SetWeightRect(Rect r, float w)
    {
        Vector2Int minC = WorldToCell(new Vector3(r.xMin, 0f, r.yMin));
        Vector2Int maxC = WorldToCell(new Vector3(r.xMax, 0f, r.yMax));
        for (int cx = minC.x; cx <= maxC.x; cx++)
        {
            for (int cz = minC.y; cz <= maxC.y; cz++)
            {
                if (InBounds(cx, cz)) weightGrid[cx, cz] = w;
            }
        }
    }

    public static Rect GrowRect(Rect r, float margin)
    {
        return new Rect(r.xMin - margin, r.yMin - margin, r.width + margin * 2f, r.height + margin * 2f);
    }

    public void SetRoadblockMode(int mode)
    {
        EnsureInitialized();
        roadblockMode = (RoadblockState)(mode % 3);
        bool westBlocked = roadblockMode == RoadblockState.WestBlocked;
        bool eastBlocked = roadblockMode == RoadblockState.EastBlocked;

        SetObstacleActive(gateWestIdx, westBlocked);
        SetObstacleActive(gateEastIdx, eastBlocked);

        if (gateWestLabel)
        {
            gateWestLabel.text = westBlocked ? "WEST PASS (Narrow): BLOCKED" : "WEST PASS (Narrow): OPEN";
            gateWestLabel.color = westBlocked ? new Color(1f, 0.3f, 0.25f) : new Color(0.3f, 1f, 0.5f);
        }
        if (gateEastLabel)
        {
            gateEastLabel.text = eastBlocked ? "EAST ROUTE (Wide): BLOCKED" : "EAST ROUTE (Wide): OPEN";
            gateEastLabel.color = eastBlocked ? new Color(1f, 0.3f, 0.25f) : new Color(0.3f, 0.9f, 1f);
        }

        RebuildNavGrid();

        // Notify all moving tanks to dynamically re-plan their routes
        AllTanksCleanup();
        for (int i = 0; i < TankController.AllTanks.Count; i++)
        {
            var t = TankController.AllTanks[i];
            if (t && t.gameObject.activeInHierarchy && t.HasMoveOrder) t.Repath();
        }
        Debug.Log($"[NAV] Roadblock mode set to {GetRoadblockName()}");
    }

    static void AllTanksCleanup()
    {
        TankController.AllTanks.RemoveAll(t => t == null || !t.gameObject.activeInHierarchy);
    }

    public string CycleRoadblockMode()
    {
        SetRoadblockMode(((int)roadblockMode + 1) % 3);
        return GetRoadblockName();
    }

    public string GetRoadblockName()
    {
        switch (roadblockMode)
        {
            case RoadblockState.WestBlocked: return "WEST BLOCKED (Detour East)";
            case RoadblockState.EastBlocked: return "EAST BLOCKED (Force West Narrow)";
            default: return "BOTH ROUTES OPEN";
        }
    }

    void SetObstacleActive(int idx, bool active)
    {
        if (idx < 0 || idx >= obstacles.Count) return;
        obstacles[idx].active = active;
        if (obstacles[idx].body) obstacles[idx].body.SetActive(active);
    }

    public static bool InBounds(int cx, int cz) => cx >= 0 && cx < GridDim && cz >= 0 && cz < GridDim;

    public static Vector2Int WorldToCell(Vector3 pos)
    {
        int cx = Mathf.Clamp(Mathf.FloorToInt((pos.x - GridMin) / CellSize), 0, GridDim - 1);
        int cz = Mathf.Clamp(Mathf.FloorToInt((pos.z - GridMin) / CellSize), 0, GridDim - 1);
        return new Vector2Int(cx, cz);
    }

    public static Vector3 CellToWorld(int cx, int cz, float y = 0f)
    {
        float wx = GridMin + (cx + 0.5f) * CellSize;
        float wz = GridMin + (cz + 0.5f) * CellSize;
        return new Vector3(wx, y, wz);
    }

    public bool IsPointWalkable(Vector3 pos, float clearance = TankClearance)
    {
        EnsureInitialized();
        if (pos.x < GridMin + 4f || pos.x > GridMax - 4f || pos.z < GridMin + 4f || pos.z > GridMax - 4f)
            return false;
        Vector2 pt = new Vector2(pos.x, pos.z);
        foreach (var obs in obstacles)
        {
            if (!obs.active) continue;
            if (GrowRect(obs.rectXZ, clearance).Contains(pt)) return false;
        }
        return true;
    }

    public bool IsSegmentWalkable(Vector3 from, Vector3 to, float clearance = 6.2f, List<Rect> dynamicRects = null)
    {
        EnsureInitialized();
        float dist = Vector2.Distance(new Vector2(from.x, from.z), new Vector2(to.x, to.z));
        if (dist < 0.1f) return IsPointWalkable(to, clearance);
        int steps = Mathf.Max(2, Mathf.CeilToInt(dist / 1.2f));
        for (int i = 0; i <= steps; i++)
        {
            float t = (float)i / steps;
            Vector3 sample = Vector3.Lerp(from, to, t);
            if (!IsPointWalkable(sample, clearance)) return false;
            if (dynamicRects != null)
            {
                Vector2 pt = new Vector2(sample.x, sample.z);
                foreach (var dr in dynamicRects)
                {
                    if (dr.Contains(pt)) return false;
                }
            }
        }
        return true;
    }

    public Vector3 ClampToWalkable(Vector3 pos)
    {
        EnsureInitialized();
        if (IsPointWalkable(pos, TankClearance)) return pos;
        Vector2Int c = FindNearestWalkableCell(WorldToCell(pos));
        return CellToWorld(c.x, c.y, pos.y);
    }

    Vector2Int FindNearestWalkableCell(Vector2Int start)
    {
        if (InBounds(start.x, start.y) && !solidGrid[start.x, start.y]) return start;
        for (int r = 1; r < 40; r++)
        {
            Vector2Int best = start;
            float bestDist = float.MaxValue;
            bool found = false;
            for (int dx = -r; dx <= r; dx++)
            {
                for (int dz = -r; dz <= r; dz++)
                {
                    if (Mathf.Abs(dx) != r && Mathf.Abs(dz) != r) continue;
                    int nx = start.x + dx;
                    int nz = start.y + dz;
                    if (InBounds(nx, nz) && !solidGrid[nx, nz])
                    {
                        float d = dx * dx + dz * dz;
                        if (d < bestDist)
                        {
                            bestDist = d;
                            best = new Vector2Int(nx, nz);
                            found = true;
                        }
                    }
                }
            }
            if (found) return best;
        }
        return start;
    }

    public List<Vector3> FindPath(Vector3 start, Vector3 goal)
    {
        // Live enemies move: sample their current footprints rather than leaving blocked spawn cells.
        var movingBlockers = new List<Rect>();
        foreach (var enemy in FindObjectsByType<EnemyTank>(FindObjectsSortMode.None))
        {
            if (!enemy.Brain || enemy.Destroyed) continue;
            Rect rect = enemy.FootprintXZ();
            rect.xMin -= TankClearance; rect.xMax += TankClearance;
            rect.yMin -= TankClearance; rect.yMax += TankClearance;
            if (!rect.Contains(new Vector2(start.x, start.z)) && !rect.Contains(new Vector2(goal.x, goal.z)))
                movingBlockers.Add(rect);
        }
        return FindPathAvoiding(start, goal, movingBlockers);
    }

    public List<Vector3> FindPathAvoiding(Vector3 start, Vector3 goal, List<Rect> dynamicRects)
    {
        EnsureInitialized();
        float yPlane = start.y;
        Vector3 cleanGoal = ClampToWalkable(new Vector3(goal.x, yPlane, goal.z));

        if ((dynamicRects == null || dynamicRects.Count == 0) && IsSegmentWalkable(start, cleanGoal, TankClearance))
        {
            return new List<Vector3> { cleanGoal };
        }

        List<Vector2Int> tempCells = new List<Vector2Int>();
        if (dynamicRects != null)
        {
            foreach (var dr in dynamicRects)
            {
                Vector2Int minC = WorldToCell(new Vector3(dr.xMin, 0f, dr.yMin));
                Vector2Int maxC = WorldToCell(new Vector3(dr.xMax, 0f, dr.yMax));
                for (int cx = minC.x; cx <= maxC.x; cx++)
                {
                    for (int cz = minC.y; cz <= maxC.y; cz++)
                    {
                        if (InBounds(cx, cz) && !solidGrid[cx, cz])
                        {
                            Vector3 wp = CellToWorld(cx, cz);
                            if (dr.Contains(new Vector2(wp.x, wp.z)))
                            {
                                solidGrid[cx, cz] = true;
                                tempCells.Add(new Vector2Int(cx, cz));
                            }
                        }
                    }
                }
            }
        }

        Vector2Int startCell = FindNearestWalkableCell(WorldToCell(start));
        Vector2Int goalCell = FindNearestWalkableCell(WorldToCell(cleanGoal));
        List<Vector2Int> rawCells = RunAStar(startCell, goalCell);

        foreach (var tc in tempCells) solidGrid[tc.x, tc.y] = false;

        if (rawCells == null || rawCells.Count == 0)
        {
            return new List<Vector3>(); // No route must never mean permission to cross walls.
        }

        List<Vector3> rawPts = new List<Vector3> { new Vector3(start.x, yPlane, start.z) };
        foreach (var c in rawCells) rawPts.Add(CellToWorld(c.x, c.y, yPlane));
        rawPts.Add(cleanGoal);

        // String-pulling smoothing
        List<Vector3> smoothed = new List<Vector3> { rawPts[0] };
        int cur = 0;
        int total = rawPts.Count;
        while (cur < total - 1)
        {
            int next = cur + 1;
            for (int probe = total - 1; probe > cur + 1; probe--)
            {
                if (IsSegmentWalkable(rawPts[cur], rawPts[probe], 6.0f, dynamicRects))
                {
                    next = probe;
                    break;
                }
            }
            smoothed.Add(rawPts[next]);
            cur = next;
        }

        smoothed.RemoveAt(0);
        return smoothed;
    }

    List<Vector2Int> RunAStar(Vector2Int start, Vector2Int goal)
    {
        float[,] gScore = new float[GridDim, GridDim];
        bool[,] closed = new bool[GridDim, GridDim];
        Vector2Int[,] cameFrom = new Vector2Int[GridDim, GridDim];
        for (int x = 0; x < GridDim; x++)
            for (int z = 0; z < GridDim; z++)
                gScore[x, z] = float.MaxValue;

        List<Vector2Int> open = new List<Vector2Int>(256);
        gScore[start.x, start.y] = 0f;
        open.Add(start);

        int[] dx = { -1, 1, 0, 0, -1, -1, 1, 1 };
        int[] dz = { 0, 0, -1, 1, -1, 1, -1, 1 };
        float[] stepCost = { 1f, 1f, 1f, 1f, 1.4142f, 1.4142f, 1.4142f, 1.4142f };

        while (open.Count > 0)
        {
            int bestIdx = 0;
            Vector2Int cur = open[0];
            float bestF = gScore[cur.x, cur.y] + OctileHeuristic(cur, goal);
            for (int i = 1; i < open.Count; i++)
            {
                Vector2Int cand = open[i];
                float f = gScore[cand.x, cand.y] + OctileHeuristic(cand, goal);
                if (f < bestF) { bestF = f; bestIdx = i; cur = cand; }
            }

            open.RemoveAt(bestIdx);
            if (cur == goal)
            {
                List<Vector2Int> path = new List<Vector2Int>();
                Vector2Int p = goal;
                while (p != start)
                {
                    path.Add(p);
                    p = cameFrom[p.x, p.y];
                }
                path.Reverse();
                return path;
            }

            if (closed[cur.x, cur.y]) continue;
            closed[cur.x, cur.y] = true;

            for (int dir = 0; dir < 8; dir++)
            {
                int nx = cur.x + dx[dir];
                int nz = cur.y + dz[dir];
                if (!InBounds(nx, nz) || solidGrid[nx, nz] || closed[nx, nz]) continue;
                // Prevent diagonal corner cutting
                if (dir >= 4 && (solidGrid[cur.x + dx[dir], cur.y] || solidGrid[cur.x, cur.y + dz[dir]]))
                    continue;

                float tentativeG = gScore[cur.x, cur.y] + stepCost[dir] * weightGrid[nx, nz];
                if (tentativeG < gScore[nx, nz])
                {
                    cameFrom[nx, nz] = cur;
                    gScore[nx, nz] = tentativeG;
                    open.Add(new Vector2Int(nx, nz));
                }
            }
        }
        return null;
    }

    static float OctileHeuristic(Vector2Int a, Vector2Int b)
    {
        int dx = Mathf.Abs(a.x - b.x);
        int dz = Mathf.Abs(a.y - b.y);
        return (dx + dz) + (1.4142f - 2f) * Mathf.Min(dx, dz);
    }

    public string ClassifyRoute(List<Vector3> path)
    {
        if (path == null) return "DIRECT";
        foreach (var pt in path)
        {
            if (pt.z >= 45f && pt.z <= 78f)
            {
                if (pt.x < -20f) return "WEST_ROUTE";
                if (pt.x > 20f) return "EAST_ROUTE";
            }
        }
        return "DIRECT";
    }
}
