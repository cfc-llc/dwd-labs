using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Dwd.SimCore;

public static class Stage9AMapExporter
{
    public const int GridWidth = 140;
    public const int GridHeight = 140;
    public const int OriginX = -140;
    public const int OriginZ = -140;
    public const int CellSize = 2;

    [MenuItem("DWD/Stage 9A/Export 8A-1F Walkable Grid")]
    public static void ExportMapAndTape()
    {
        EditorSceneManager.OpenScene("Assets/Stage8/Stage8Visual.unity", OpenSceneMode.Single);
        var ctrl = UnityEngine.Object.FindFirstObjectByType<Stage8Controller>();
        if (ctrl == null || ctrl.sceneData == null)
            throw new Exception("Stage8Controller / Stage8FSceneData missing in Stage8Visual.unity");

        float waterLevel = ctrl.sceneData.waterLevelY;
        var landmarksTf = GameObject.Find("Landmarks")?.transform;
        var bouldersTf = GameObject.Find("Boulders")?.transform;

        Physics.SyncTransforms();

        var grid = new SimMapGrid(
            GridWidth,
            GridHeight,
            Fix32.FromInt(OriginX),
            Fix32.FromInt(OriginZ),
            Fix32.FromInt(CellSize));

        int walkableCount = 0;
        int waterCount = 0;
        int solidCount = 0;

        float[] offsets = { 0f, -0.65f, 0.65f };

        for (int cz = 0; cz < GridHeight; cz++)
        {
            for (int cx = 0; cx < GridWidth; cx++)
            {
                if (cx == 0 || cz == 0 || cx == GridWidth - 1 || cz == GridHeight - 1)
                {
                    grid.SetStaticFlag(cx, cz, SimMapGrid.FlagSolidObstacle);
                    solidCount++;
                    continue;
                }

                float centerX = OriginX + (cx + 0.5f) * CellSize;
                float centerZ = OriginZ + (cz + 0.5f) * CellSize;

                bool hitWater = false;
                bool hitSolid = false;
                bool hitSteep = false;

                for (int ox = 0; ox < 3 && !hitSolid; ox++)
                {
                    for (int oz = 0; oz < 3 && !hitSolid; oz++)
                    {
                        float sx = centerX + offsets[ox];
                        float sz = centerZ + offsets[oz];

                        float gy = 0f;
                        Vector3 gNormal = Vector3.up;
                        if (Physics.Raycast(new Vector3(sx, 250f, sz), Vector3.down, out RaycastHit gHit, 500f, Stage8Layers.GroundMask, QueryTriggerInteraction.Ignore))
                        {
                            gy = gHit.point.y;
                            gNormal = gHit.normal;
                        }

                        if (gy <= waterLevel + 0.12f)
                            hitWater = true;

                        if (gNormal.y < 0.52f)
                        {
                            float hN = SampleGroundOnlyY(sx, sz + 1.5f);
                            float hS = SampleGroundOnlyY(sx, sz - 1.5f);
                            float hE = SampleGroundOnlyY(sx + 1.5f, sz);
                            float hW = SampleGroundOnlyY(sx - 1.5f, sz);
                            float maxDiff = Mathf.Max(Mathf.Abs(hN - hS), Mathf.Abs(hE - hW));
                            if (maxDiff > 1.4f)
                                hitSteep = true;
                        }

                        var solidHits = Physics.RaycastAll(new Vector3(sx, 250f, sz), Vector3.down, 500f, 1 << Stage8Layers.Solid, QueryTriggerInteraction.Ignore);
                        for (int h = 0; h < solidHits.Length; h++)
                        {
                            var sh = solidHits[h];
                            if (sh.collider == null) continue;
                            Transform tr = sh.collider.transform;
                            if (tr.name.StartsWith("Scene_Tank_") || tr.name.StartsWith("Scene_LookDev_"))
                                continue;

                            bool isLandmarkOrBoulder =
                                (landmarksTf != null && tr.IsChildOf(landmarksTf)) ||
                                (bouldersTf != null && tr.IsChildOf(bouldersTf));

                            if (isLandmarkOrBoulder)
                            {
                                hitSolid = true;
                                break;
                            }
                        }
                    }
                }

                if (hitSolid || (hitSteep && !hitWater))
                {
                    grid.SetStaticFlag(cx, cz, SimMapGrid.FlagSolidObstacle);
                    solidCount++;
                }
                else if (hitWater)
                {
                    grid.SetStaticFlag(cx, cz, SimMapGrid.FlagBlockMove);
                    waterCount++;
                }
                else
                {
                    grid.SetStaticFlag(cx, cz, SimMapGrid.FlagWalkable);
                    walkableCount++;
                }
            }
        }

        // Stamp SR-71 hero vehicle footprint & 5-ball LookDev rig so 8A-1F scene landmarks remain solid cover/obstacles
        if (ctrl.sceneData.heroVehicle.enabled)
        {
            Vector3 hp = ctrl.sceneData.heroVehicle.position;
            Quaternion hRot = Quaternion.Euler(0f, ctrl.sceneData.heroVehicle.yawDeg, 0f);
            Vector3 hFwd = hRot * Vector3.forward;
            Vector3 hRight = hRot * Vector3.right;
            const float halfLen = 18f;
            const float halfWid = 11f;
            for (int cz = 1; cz < GridHeight - 1; cz++)
            {
                float wz = OriginZ + (cz + 0.5f) * CellSize;
                for (int cx = 1; cx < GridWidth - 1; cx++)
                {
                    float wx = OriginX + (cx + 0.5f) * CellSize;
                    Vector3 d = new Vector3(wx - hp.x, 0f, wz - hp.z);
                    float localFwd = Mathf.Abs(Vector3.Dot(d, hFwd));
                    float localRight = Mathf.Abs(Vector3.Dot(d, hRight));
                    if (localFwd <= halfLen && localRight <= halfWid)
                    {
                        grid.SetStaticFlag(cx, cz, SimMapGrid.FlagSolidObstacle);
                    }
                }
            }
        }

        var lookDevGo = GameObject.Find("Scene_LookDev_5BallRig_Root");
        if (lookDevGo != null)
        {
            Vector3 lp = lookDevGo.transform.position;
            const float rigR = 5f;
            for (int cz = 1; cz < GridHeight - 1; cz++)
            {
                float wz = OriginZ + (cz + 0.5f) * CellSize;
                for (int cx = 1; cx < GridWidth - 1; cx++)
                {
                    float wx = OriginX + (cx + 0.5f) * CellSize;
                    float dSq = (wx - lp.x) * (wx - lp.x) + (wz - lp.z) * (wz - lp.z);
                    if (dSq <= rigR * rigR)
                        grid.SetStaticFlag(cx, cz, SimMapGrid.FlagSolidObstacle);
                }
            }
        }

        // Filter isolated single-cell terrain-slope spikes, then bake 3.5m C-space clearance margin for pathfinding
        grid.RemoveIsolatedStaticNoise(2);
        grid.BakeStaticClearance(Fix32.FromMilli(3500));

        // Stamp walkable forest slowdown zones from 8A-1F Tree_* objects
        int forestCells = 0;
        var allMrs = UnityEngine.Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < allMrs.Length; i++)
        {
            var mr = allMrs[i];
            if (mr == null) continue;
            bool isTree = mr.gameObject.name.StartsWith("Tree_") ||
                          (mr.transform.parent != null && mr.transform.parent.name.StartsWith("Tree_"));
            if (!isTree) continue;

            Bounds b = mr.bounds;
            float r = Mathf.Clamp(Mathf.Max(b.extents.x, b.extents.z) + 1.5f, 3.5f, 7.5f);
            float rSq = r * r;
            int minCx = Mathf.Clamp(grid.WorldToCellX(Fix32.FromMilli(Mathf.RoundToInt((b.center.x - r) * 1000f))), 1, GridWidth - 2);
            int maxCx = Mathf.Clamp(grid.WorldToCellX(Fix32.FromMilli(Mathf.RoundToInt((b.center.x + r) * 1000f))), 1, GridWidth - 2);
            int minCz = Mathf.Clamp(grid.WorldToCellZ(Fix32.FromMilli(Mathf.RoundToInt((b.center.z - r) * 1000f))), 1, GridHeight - 2);
            int maxCz = Mathf.Clamp(grid.WorldToCellZ(Fix32.FromMilli(Mathf.RoundToInt((b.center.z + r) * 1000f))), 1, GridHeight - 2);

            for (int cz = minCz; cz <= maxCz; cz++)
            {
                float wz = OriginZ + (cz + 0.5f) * CellSize;
                for (int cx = minCx; cx <= maxCx; cx++)
                {
                    if (grid.IsBlocked(cx, cz) || grid.IsForest(cx, cz)) continue;
                    float wx = OriginX + (cx + 0.5f) * CellSize;
                    float dx = wx - b.center.x;
                    float dz = wz - b.center.z;
                    if (dx * dx + dz * dz <= rSq)
                    {
                        grid.StaticFlags[cz * GridWidth + cx] |= SimMapGrid.FlagForest;
                        forestCells++;
                    }
                }
            }
        }

        // Place Blue (SW end) and Red (NE end) at opposite ends with generous 12m formation spacing.
        var blueSpawns = FindFormationPositions(grid, -132, -132, -30, -30, 32);
        var redSpawns = FindFormationPositions(grid, 24, 15, 132, 132, 32);

        if (blueSpawns.Count < 32)
            blueSpawns = FindAnySpaciousSpawns(grid, -132, -132, -18, -18, 32);
        if (redSpawns.Count < 32)
            redSpawns = FindAnySpaciousSpawns(grid, 18, -15, 132, 132, 32);

        if (blueSpawns.Count < 32 || redSpawns.Count < 32)
            throw new Exception($"Could not find 32 walkable spawn positions at opposite ends (blue={blueSpawns.Count}, red={redSpawns.Count})");

        // Verify mutual reachability across the full inflated map between Blue and Red
        var ffCache = new FlowFieldCache(grid);
        int rxCell = grid.WorldToCellX(redSpawns[0].X);
        int rzCell = grid.WorldToCellZ(redSpawns[0].Z);
        FlowField ff = ffCache.GetOrCompute(rxCell, rzCell, 0);
        for (int b = 0; b < blueSpawns.Count; b++)
        {
            if (!ff.IsReachable(grid, blueSpawns[b]))
                throw new Exception($"Blue spawn {b} at {blueSpawns[b]} is not reachable from Red spawn {redSpawns[0]}!");
        }

        // Build canonical deterministic replay tape (600 ticks = 30s)
        var tape = new CommandTape
        {
            Seed = 20261127u,
            MapStaticHash = grid.StaticHash(),
            TotalTicks = 600
        };

        var blueIds = new int[32];
        var redIds = new int[32];
        Fix32 neFacing = Fix32.Pi / 4;
        Fix32 swFacing = -(Fix32.Pi * 3) / 4;
        for (int i = 0; i < 32; i++)
        {
            tape.Units.Add(new InitialUnitSpec
            {
                Team = Team.Blue,
                PosXRaw = blueSpawns[i].X.Raw,
                PosZRaw = blueSpawns[i].Z.Raw,
                FacingRaw = neFacing.Raw
            });
            blueIds[i] = i;
        }
        for (int i = 0; i < 32; i++)
        {
            tape.Units.Add(new InitialUnitSpec
            {
                Team = Team.Red,
                PosXRaw = redSpawns[i].X.Raw,
                PosZRaw = redSpawns[i].Z.Raw,
                FacingRaw = swFacing.Raw
            });
            redIds[i] = 32 + i;
        }

        // Compute central cross-map rally point near center desert/roads
        int midCx = grid.WorldToCellX(Fix32.FromInt(0));
        int midCz = grid.WorldToCellZ(Fix32.FromInt(-20));
        grid.FindNearestWalkableCell(midCx, midCz, 25, out int rallyCx, out int rallyCz);
        FixVec2 rallyPt = grid.CellCenterWorld(rallyCx, rallyCz);

        var squadA = new int[16];
        var squadB = new int[16];
        for (int i = 0; i < 16; i++)
        {
            squadA[i] = i;
            squadB[i] = 16 + i;
        }

        tape.Commands.Add(new SimCommand
        {
            ExecuteTick = 4,
            Type = CommandType.Move,
            Team = Team.Blue,
            TargetPos = rallyPt,
            TargetUnitId = -1,
            UnitIds = squadA
        });
        tape.Commands.Add(new SimCommand
        {
            ExecuteTick = 8,
            Type = CommandType.Move,
            Team = Team.Blue,
            TargetPos = rallyPt,
            TargetUnitId = -1,
            UnitIds = squadB
        });
        tape.Commands.Add(new SimCommand
        {
            ExecuteTick = 12,
            Type = CommandType.Move,
            Team = Team.Red,
            TargetPos = rallyPt,
            TargetUnitId = -1,
            UnitIds = redIds
        });
        tape.Commands.Add(new SimCommand
        {
            ExecuteTick = 240,
            Type = CommandType.AttackUnit,
            Team = Team.Blue,
            TargetPos = FixVec2.Zero,
            TargetUnitId = 32,
            UnitIds = squadA
        });
        tape.Commands.Add(new SimCommand
        {
            ExecuteTick = 360,
            Type = CommandType.Stop,
            Team = Team.Blue,
            TargetPos = FixVec2.Zero,
            TargetUnitId = -1,
            UnitIds = new[] { 0, 1, 2, 3 }
        });

        string outDir = Path.GetFullPath(Path.Combine(Application.streamingAssetsPath, "Stage9A"));
        Directory.CreateDirectory(outDir);
        File.WriteAllBytes(Path.Combine(outDir, "stage8f_map_grid.bytes"), grid.ToBytes());
        File.WriteAllText(Path.Combine(outDir, "canonical_replay_tape.json"), tape.ToJson(), new UTF8Encoding(false));
        AssetDatabase.Refresh();

        Debug.Log($"[Stage9A] Exported {GridWidth}x{GridHeight} map grid: walkable={walkableCount}, water={waterCount}, solid={solidCount}, forest={forestCells}, hash={grid.StaticHash()}, rally={rallyPt}");
    }

    static float SampleGroundOnlyY(float x, float z)
    {
        if (Physics.Raycast(new Vector3(x, 250f, z), Vector3.down, out RaycastHit hit, 500f, Stage8Layers.GroundMask, QueryTriggerInteraction.Ignore))
            return hit.point.y;
        return 0f;
    }

    static bool IsClearForTank(SimMapGrid grid, int cx, int cz)
    {
        for (int dz = -2; dz <= 2; dz++)
            for (int dx = -2; dx <= 2; dx++)
                if (grid.IsBlocked(cx + dx, cz + dz))
                    return false;
        return true;
    }

    static List<FixVec2> FindFormationPositions(SimMapGrid grid, int minWorldX, int minWorldZ, int maxWorldX, int maxWorldZ, int needed)
    {
        var list = new List<FixVec2>(needed);
        int minCx = grid.WorldToCellX(Fix32.FromInt(minWorldX));
        int maxCx = grid.WorldToCellX(Fix32.FromInt(maxWorldX));
        int minCz = grid.WorldToCellZ(Fix32.FromInt(minWorldZ));
        int maxCz = grid.WorldToCellZ(Fix32.FromInt(maxWorldZ));

        for (int cz = minCz; cz <= maxCz && list.Count < needed; cz += 6)
        {
            for (int cx = minCx; cx <= maxCx && list.Count < needed; cx += 6)
            {
                if (IsClearForTank(grid, cx, cz))
                    list.Add(grid.CellCenterWorld(cx, cz));
            }
        }
        return list;
    }

    static List<FixVec2> FindAnySpaciousSpawns(SimMapGrid grid, int minWorldX, int minWorldZ, int maxWorldX, int maxWorldZ, int needed)
    {
        var list = FindFormationPositions(grid, minWorldX, minWorldZ, maxWorldX, maxWorldZ, needed);
        if (list.Count >= needed) return list;

        int minCx = grid.WorldToCellX(Fix32.FromInt(minWorldX));
        int maxCx = grid.WorldToCellX(Fix32.FromInt(maxWorldX));
        int minCz = grid.WorldToCellZ(Fix32.FromInt(minWorldZ));
        int maxCz = grid.WorldToCellZ(Fix32.FromInt(maxWorldZ));
        for (int cz = minCz; cz <= maxCz && list.Count < needed; cz += 4)
        {
            for (int cx = minCx; cx <= maxCx && list.Count < needed; cx += 4)
            {
                if (grid.IsBlocked(cx, cz)) continue;
                FixVec2 pos = grid.CellCenterWorld(cx, cz);
                bool tooClose = false;
                for (int k = 0; k < list.Count; k++)
                {
                    if (FixVec2.Distance(pos, list[k]) < Fix32.FromInt(10))
                    {
                        tooClose = true;
                        break;
                    }
                }
                if (!tooClose) list.Add(pos);
            }
        }
        return list;
    }
}
