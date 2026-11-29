using System;

namespace Dwd.SimCore
{
    /// <summary>
    /// Deterministic Dijkstra integration + 8-neighbor flow field with fixed-size FIFO cache.
    /// Shared across all tanks moving toward the same destination cell.
    /// </summary>
    public sealed class FlowField
    {
        public readonly int Width;
        public readonly int Height;
        public int GoalX { get; private set; }
        public int GoalZ { get; private set; }
        public bool IgnoreDynamic { get; private set; }
        public bool AllowWading { get; private set; }
        public int DynamicVersion { get; private set; }
        public int LastUsedTick { get; set; }

        public readonly int[] IntegrationCost;
        public readonly FixVec2[] Directions;

        // Fixed neighbor order: N, E, S, W, NE, SE, SW, NW
        private static readonly int[] DX = { 0, 1, 0, -1, 1, 1, -1, -1 };
        private static readonly int[] DZ = { 1, 0, -1, 0, 1, -1, -1, 1 };
        private static readonly int[] StepCost = { 10, 10, 10, 10, 14, 14, 14, 14 };
        // Diag unit raw: 46341 = round(65536 / sqrt(2))
        private static readonly FixVec2[] DirVecs =
        {
            new FixVec2(Fix32.Zero, Fix32.One),
            new FixVec2(Fix32.One, Fix32.Zero),
            new FixVec2(Fix32.Zero, -Fix32.One),
            new FixVec2(-Fix32.One, Fix32.Zero),
            new FixVec2(Fix32.FromRaw(46341), Fix32.FromRaw(46341)),
            new FixVec2(Fix32.FromRaw(46341), Fix32.FromRaw(-46341)),
            new FixVec2(Fix32.FromRaw(-46341), Fix32.FromRaw(-46341)),
            new FixVec2(Fix32.FromRaw(-46341), Fix32.FromRaw(46341))
        };

        public FlowField(int width, int height, int goalX, int goalZ, bool ignoreDynamic = false, bool allowWading = false)
        {
            Width = width;
            Height = height;
            GoalX = goalX;
            GoalZ = goalZ;
            IgnoreDynamic = ignoreDynamic;
            AllowWading = allowWading;
            IntegrationCost = new int[width * height];
            Directions = new FixVec2[width * height];
        }

        public void Reset(int goalX, int goalZ, bool ignoreDynamic, bool allowWading)
        {
            GoalX = goalX;
            GoalZ = goalZ;
            IgnoreDynamic = ignoreDynamic;
            AllowWading = allowWading;
        }

        private bool IsBlockedCell(SimMapGrid grid, int x, int z) =>
            IgnoreDynamic ? grid.IsStaticBlocked(x, z, AllowWading) : grid.IsBlocked(x, z, AllowWading);

        public void Build(SimMapGrid grid, int[] heapNodes, int[] heapCosts)
        {
            int total = Width * Height;
            for (int i = 0; i < total; i++)
            {
                IntegrationCost[i] = int.MaxValue;
                Directions[i] = FixVec2.Zero;
            }

            DynamicVersion = grid.DynamicVersion;
            if (!grid.InBounds(GoalX, GoalZ) || IsBlockedCell(grid, GoalX, GoalZ))
                return;

            int goalIdx = GoalZ * Width + GoalX;
            IntegrationCost[goalIdx] = 0;

            int heapCount = 0;
            HeapPush(heapNodes, heapCosts, ref heapCount, goalIdx, 0);

            while (heapCount > 0)
            {
                HeapPop(heapNodes, heapCosts, ref heapCount, out int curIdx, out int curCost);
                if (curCost > IntegrationCost[curIdx]) continue;

                int cx = curIdx % Width;
                int cz = curIdx / Width;

                for (int d = 0; d < 8; d++)
                {
                    int nx = cx + DX[d];
                    int nz = cz + DZ[d];
                    if (!grid.InBounds(nx, nz) || IsBlockedCell(grid, nx, nz)) continue;

                    // Prevent diagonal corner cutting across blocked orthogonal neighbors
                    if (d >= 4)
                    {
                        if (IsBlockedCell(grid, cx + DX[d], cz) || IsBlockedCell(grid, cx, cz + DZ[d]))
                            continue;
                    }

                    int nIdx = nz * Width + nx;
                    int step = StepCost[d];
                    if (grid.IsForest(nx, nz))
                        step = d >= 4 ? 25 : 18;
                    int newCost = curCost + step;
                    if (newCost < IntegrationCost[nIdx])
                    {
                        IntegrationCost[nIdx] = newCost;
                        HeapPush(heapNodes, heapCosts, ref heapCount, nIdx, newCost);
                    }
                }
            }

            // Compute flow vector at every reachable walkable cell
            for (int cz = 0; cz < Height; cz++)
            {
                int row = cz * Width;
                for (int cx = 0; cx < Width; cx++)
                {
                    int idx = row + cx;
                    if (idx == goalIdx || IntegrationCost[idx] == int.MaxValue) continue;

                    int bestCost = IntegrationCost[idx];
                    int bestDir = -1;

                    for (int d = 0; d < 8; d++)
                    {
                        int nx = cx + DX[d];
                        int nz = cz + DZ[d];
                        if (!grid.InBounds(nx, nz) || IsBlockedCell(grid, nx, nz)) continue;
                        if (d >= 4)
                        {
                            if (IsBlockedCell(grid, cx + DX[d], cz) || IsBlockedCell(grid, cx, cz + DZ[d]))
                                continue;
                        }
                        int nCost = IntegrationCost[nz * Width + nx];
                        if (nCost < bestCost)
                        {
                            bestCost = nCost;
                            bestDir = d;
                        }
                    }

                    bool cardinalsClear =
                        cx > 0 && cx < Width - 1 && cz > 0 && cz < Height - 1 &&
                        !IsBlockedCell(grid, cx - 1, cz) && !IsBlockedCell(grid, cx + 1, cz) &&
                        !IsBlockedCell(grid, cx, cz - 1) && !IsBlockedCell(grid, cx, cz + 1);
                    if (cardinalsClear)
                    {
                        int cL = IntegrationCost[row + cx - 1];
                        int cR = IntegrationCost[row + cx + 1];
                        int cD = IntegrationCost[(cz - 1) * Width + cx];
                        int cU = IntegrationCost[(cz + 1) * Width + cx];
                        if (cL < int.MaxValue && cR < int.MaxValue && cD < int.MaxValue && cU < int.MaxValue)
                        {
                            int gx = cL - cR;
                            int gz = cD - cU;
                            if (gx != 0 || gz != 0)
                            {
                                FixVec2 grad = new FixVec2(Fix32.FromInt(gx), Fix32.FromInt(gz)).Normalized();
                                if (bestDir < 0 || FixVec2.Dot(grad, DirVecs[bestDir]) > Fix32.Zero)
                                {
                                    Directions[idx] = grad;
                                    continue;
                                }
                            }
                        }
                    }

                    if (bestDir >= 0)
                        Directions[idx] = DirVecs[bestDir];
                }
            }
        }

        public FixVec2 SampleDirection(SimMapGrid grid, FixVec2 worldPos)
        {
            int cx = grid.WorldToCellX(worldPos.X);
            int cz = grid.WorldToCellZ(worldPos.Z);
            if (cx == GoalX && cz == GoalZ) return FixVec2.Zero;

            // Bilinear interpolation across 4 neighboring cell centers eliminates 8-direction zigzagging
            Fix32 fx = (worldPos.X - grid.OriginX) / grid.CellSize - Fix32.Half;
            Fix32 fz = (worldPos.Z - grid.OriginZ) / grid.CellSize - Fix32.Half;
            int x0 = fx.ToIntFloor();
            int z0 = fz.ToIntFloor();
            Fix32 tx = Fix32.Clamp(fx - Fix32.FromInt(x0), Fix32.Zero, Fix32.One);
            Fix32 tz = Fix32.Clamp(fz - Fix32.FromInt(z0), Fix32.Zero, Fix32.One);
            Fix32 omx = Fix32.One - tx;
            Fix32 omz = Fix32.One - tz;

            FixVec2 sum = FixVec2.Zero;
            for (int dz = 0; dz <= 1; dz++)
            {
                int nz = z0 + dz;
                if (nz < 0 || nz >= Height) continue;
                Fix32 wz = dz == 0 ? omz : tz;
                int row = nz * Width;
                for (int dx = 0; dx <= 1; dx++)
                {
                    int nx = x0 + dx;
                    if (nx < 0 || nx >= Width || IsBlockedCell(grid, nx, nz)) continue;
                    FixVec2 d = Directions[row + nx];
                    if (d.LengthSqRaw() == 0) continue;
                    Fix32 w = (dx == 0 ? omx : tx) * wz;
                    sum = sum + d * w;
                }
            }
            if (sum.LengthSqRaw() > 0) return sum.Normalized();

            FixVec2 dir = Directions[cz * Width + cx];
            if (dir.LengthSqRaw() > 0) return dir;

            int bestCost = int.MaxValue;
            int bestX = -1;
            int bestZ = -1;
            for (int r = 1; r <= 6; r++)
            {
                int minZ = Math.Max(0, cz - r);
                int maxZ = Math.Min(Height - 1, cz + r);
                int minX = Math.Max(0, cx - r);
                int maxX = Math.Min(Width - 1, cx + r);
                for (int nz = minZ; nz <= maxZ; nz++)
                {
                    int row = nz * Width;
                    for (int nx = minX; nx <= maxX; nx++)
                    {
                        if (Math.Abs(nx - cx) != r && Math.Abs(nz - cz) != r) continue;
                        if (IsBlockedCell(grid, nx, nz)) continue;
                        int c = IntegrationCost[row + nx];
                        if (c < bestCost)
                        {
                            bestCost = c;
                            bestX = nx;
                            bestZ = nz;
                        }
                    }
                }
                if (bestX >= 0) break;
            }

            if (bestX >= 0)
            {
                FixVec2 toCell = grid.CellCenterWorld(bestX, bestZ) - worldPos;
                if (toCell.LengthSqRaw() > 0) return toCell.Normalized();
            }
            return FixVec2.Zero;
        }

        public bool IsReachable(SimMapGrid grid, FixVec2 worldPos)
        {
            int cx = grid.WorldToCellX(worldPos.X);
            int cz = grid.WorldToCellZ(worldPos.Z);
            if (IntegrationCost[cz * Width + cx] < int.MaxValue) return true;
            for (int r = 1; r <= 3; r++)
            {
                int minZ = Math.Max(0, cz - r);
                int maxZ = Math.Min(Height - 1, cz + r);
                int minX = Math.Max(0, cx - r);
                int maxX = Math.Min(Width - 1, cx + r);
                for (int nz = minZ; nz <= maxZ; nz++)
                {
                    int row = nz * Width;
                    for (int nx = minX; nx <= maxX; nx++)
                    {
                        if (Math.Abs(nx - cx) != r && Math.Abs(nz - cz) != r) continue;
                        if (IntegrationCost[row + nx] < int.MaxValue) return true;
                    }
                }
            }
            return false;
        }

        private static void HeapPush(int[] nodes, int[] costs, ref int count, int node, int cost)
        {
            int i = count++;
            while (i > 0)
            {
                int p = (i - 1) >> 1;
                int pCost = costs[p];
                int pNode = nodes[p];
                if (pCost < cost || (pCost == cost && pNode <= node)) break;
                nodes[i] = pNode;
                costs[i] = pCost;
                i = p;
            }
            nodes[i] = node;
            costs[i] = cost;
        }

        private static void HeapPop(int[] nodes, int[] costs, ref int count, out int outNode, out int outCost)
        {
            outNode = nodes[0];
            outCost = costs[0];
            int lastIdx = --count;
            if (lastIdx <= 0) return;

            int node = nodes[lastIdx];
            int cost = costs[lastIdx];
            int i = 0;
            while (true)
            {
                int left = (i << 1) + 1;
                if (left >= count) break;
                int best = left;
                int right = left + 1;
                if (right < count)
                {
                    if (costs[right] < costs[left] || (costs[right] == costs[left] && nodes[right] < nodes[left]))
                        best = right;
                }
                if (cost < costs[best] || (cost == costs[best] && node <= nodes[best])) break;
                nodes[i] = nodes[best];
                costs[i] = costs[best];
                i = best;
            }
            nodes[i] = node;
            costs[i] = cost;
        }
    }

    /// <summary>
    /// Deterministic fixed-capacity flow-field cache and group destination slot spreader.
    /// </summary>
    public sealed class FlowFieldCache
    {
        private const int MaxCachedFields = 64;
        private const int MaxCachedStaticFields = 16;
        private readonly SimMapGrid grid;
        private readonly FlowField[] entries = new FlowField[MaxCachedFields];
        private readonly FlowField[] staticEntries = new FlowField[MaxCachedStaticFields];
        private readonly int[] heapNodes;
        private readonly int[] heapCosts;

        public FlowFieldCache(SimMapGrid grid)
        {
            this.grid = grid;
            int total = grid.Width * grid.Height;
            // Generous heap capacity for rare re-pushes
            heapNodes = new int[total * 2];
            heapCosts = new int[total * 2];
        }

        public FlowField TryGetCached(int goalX, int goalZ, bool allowWading = false)
        {
            if (!grid.InBounds(goalX, goalZ) || grid.IsBlocked(goalX, goalZ, allowWading))
            {
                grid.FindNearestWalkableCell(goalX, goalZ, 30, allowWading, out goalX, out goalZ);
            }
            for (int i = 0; i < MaxCachedFields; i++)
            {
                var f = entries[i];
                if (f != null && f.GoalX == goalX && f.GoalZ == goalZ && f.AllowWading == allowWading && f.DynamicVersion == grid.DynamicVersion)
                    return f;
            }
            return null;
        }

        public FlowField TryGetCachedStaticOnly(int goalX, int goalZ)
        {
            if (!grid.InBounds(goalX, goalZ) || grid.IsStaticBlocked(goalX, goalZ))
            {
                grid.FindNearestStaticWalkableCell(goalX, goalZ, 30, out goalX, out goalZ);
            }
            for (int i = 0; i < MaxCachedStaticFields; i++)
            {
                var f = staticEntries[i];
                if (f != null && f.GoalX == goalX && f.GoalZ == goalZ)
                    return f;
            }
            return null;
        }

        public FlowField GetOrCompute(int goalX, int goalZ, int currentTick, bool allowWading = false)
        {
            if (!grid.InBounds(goalX, goalZ) || grid.IsBlocked(goalX, goalZ, allowWading))
            {
                grid.FindNearestWalkableCell(goalX, goalZ, 30, allowWading, out goalX, out goalZ);
            }

            int emptySlot = -1;
            int oldestSlot = 0;
            int oldestTick = int.MaxValue;

            for (int i = 0; i < MaxCachedFields; i++)
            {
                var f = entries[i];
                if (f == null)
                {
                    if (emptySlot == -1) emptySlot = i;
                    continue;
                }
                if (f.DynamicVersion != grid.DynamicVersion)
                {
                    if (emptySlot == -1) emptySlot = i;
                    continue;
                }
                if (f.GoalX == goalX && f.GoalZ == goalZ && f.AllowWading == allowWading)
                {
                    f.LastUsedTick = currentTick;
                    return f;
                }
                if (f.LastUsedTick < oldestTick)
                {
                    oldestTick = f.LastUsedTick;
                    oldestSlot = i;
                }
            }

            int slot = emptySlot >= 0 ? emptySlot : oldestSlot;
            FlowField created = entries[slot];
            if (created == null)
            {
                created = new FlowField(grid.Width, grid.Height, goalX, goalZ, ignoreDynamic: false, allowWading: allowWading);
                entries[slot] = created;
            }
            else
            {
                created.Reset(goalX, goalZ, ignoreDynamic: false, allowWading: allowWading);
            }
            created.Build(grid, heapNodes, heapCosts);
            created.LastUsedTick = currentTick;
            return created;
        }

        public void Clear()
        {
            for (int i = 0; i < entries.Length; i++) entries[i] = null;
            for (int i = 0; i < staticEntries.Length; i++) staticEntries[i] = null;
        }

        public FlowField GetOrComputeStaticOnly(int goalX, int goalZ, int currentTick)
        {
            if (!grid.InBounds(goalX, goalZ) || grid.IsStaticBlocked(goalX, goalZ))
            {
                grid.FindNearestStaticWalkableCell(goalX, goalZ, 30, out goalX, out goalZ);
            }

            int emptySlot = -1;
            int oldestSlot = 0;
            int oldestTick = int.MaxValue;

            for (int i = 0; i < MaxCachedStaticFields; i++)
            {
                var f = staticEntries[i];
                if (f == null)
                {
                    if (emptySlot == -1) emptySlot = i;
                    continue;
                }
                if (f.GoalX == goalX && f.GoalZ == goalZ)
                {
                    f.LastUsedTick = currentTick;
                    return f;
                }
                if (f.LastUsedTick < oldestTick)
                {
                    oldestTick = f.LastUsedTick;
                    oldestSlot = i;
                }
            }

            int slot = emptySlot >= 0 ? emptySlot : oldestSlot;
            FlowField created = staticEntries[slot];
            if (created == null)
            {
                created = new FlowField(grid.Width, grid.Height, goalX, goalZ, ignoreDynamic: true, allowWading: false);
                staticEntries[slot] = created;
            }
            else
            {
                created.Reset(goalX, goalZ, ignoreDynamic: true, allowWading: false);
            }
            created.Build(grid, heapNodes, heapCosts);
            created.LastUsedTick = currentTick;
            return created;
        }

        /// <summary>
        /// Assigns distinct reachable walkable target positions around targetCenter so groups spread cleanly.
        /// </summary>
        public void AssignGroupSlots(FixVec2 targetCenter, int count, Fix32 spacing, int currentTick, FixVec2[] outSlots)
        {
            if (count <= 0) return;

            int gx = grid.WorldToCellX(targetCenter.X);
            int gz = grid.WorldToCellZ(targetCenter.Z);
            if (grid.IsBlocked(gx, gz))
                grid.FindNearestWalkableCell(gx, gz, grid.HasBuildings ? 45 : 30, out gx, out gz);

            FlowField ff = GetOrCompute(gx, gz, currentTick);
            FixVec2 center = grid.CellCenterWorld(gx, gz);
            if (count == 1)
            {
                outSlots[0] = center;
                return;
            }

            int cellStep = Math.Max(2, (spacing / grid.CellSize).ToIntFloor());
            int assigned = 0;

            var cand = new System.Collections.Generic.List<(int dSq, int rx, int rz)>(169);
            for (int rz = -6; rz <= 6; rz++)
            {
                for (int rx = -6; rx <= 6; rx++)
                {
                    cand.Add((rx * rx + rz * rz, rx, rz));
                }
            }
            cand.Sort((a, b) =>
            {
                int cmp = a.dSq.CompareTo(b.dSq);
                if (cmp != 0) return cmp;
                cmp = a.rz.CompareTo(b.rz);
                return cmp != 0 ? cmp : a.rx.CompareTo(b.rx);
            });

            for (int k = 0; k < cand.Count && assigned < count; k++)
            {
                int cx = gx + cand[k].rx * cellStep;
                int cz = gz + cand[k].rz * cellStep;
                if (!grid.InBounds(cx, cz) || grid.IsBlocked(cx, cz)) continue;
                int idx = cz * grid.Width + cx;
                if (ff.IntegrationCost[idx] == int.MaxValue || (grid.HasBuildings && ff.IntegrationCost[idx] > 360)) continue;
                outSlots[assigned++] = grid.CellCenterWorld(cx, cz);
            }

            // In dense urban districts, spread any remaining units across distinct open street cells instead of piling onto one cell
            if (grid.HasBuildings && assigned < count)
            {
                int fineStep = Math.Max(2, cellStep - 1);
                var used = new System.Collections.Generic.HashSet<int>();
                for (int i = 0; i < assigned; i++)
                    used.Add(grid.WorldToCellZ(outSlots[i].Z) * grid.Width + grid.WorldToCellX(outSlots[i].X));

                for (int r = 1; r <= 12 && assigned < count; r++)
                {
                    for (int dz = -r; dz <= r && assigned < count; dz++)
                    {
                        for (int dx = -r; dx <= r && assigned < count; dx++)
                        {
                            if (Math.Abs(dx) != r && Math.Abs(dz) != r) continue;
                            int cx = gx + dx * fineStep;
                            int cz = gz + dz * fineStep;
                            if (!grid.InBounds(cx, cz) || grid.IsBlocked(cx, cz)) continue;
                            int idx = cz * grid.Width + cx;
                            if (used.Contains(idx) || ff.IntegrationCost[idx] == int.MaxValue) continue;
                            used.Add(idx);
                            outSlots[assigned++] = grid.CellCenterWorld(cx, cz);
                        }
                    }
                }
            }

            while (assigned < count)
            {
                outSlots[assigned++] = center;
            }
        }

        public void AssignGroupSlotsMatched(FixVec2 targetCenter, TankState[] tanks, int[] unitIds, int count, Fix32 spacing, int currentTick, FixVec2[] rawSlots, FixVec2[] outMatched)
        {
            if (count <= 0) return;
            AssignGroupSlots(targetCenter, count, spacing, currentTick, rawSlots);

            bool[] used = new bool[count];
            for (int i = 0; i < count; i++)
            {
                FixVec2 pos = tanks[unitIds[i]].Pos;
                int bestSlot = 0;
                long bestDistSq = long.MaxValue;
                for (int s = 0; s < count; s++)
                {
                    if (used[s]) continue;
                    long dSq = FixVec2.DistSqRaw(pos, rawSlots[s]);
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestSlot = s;
                    }
                }
                used[bestSlot] = true;
                outMatched[i] = rawSlots[bestSlot];
            }
        }

        private static readonly int[] InnerRingDegOffsets = { 0, 26, -26, 52, -52, 78, -78, 104, -104, 130, -130 };
        private static readonly int[] OuterRingDegOffsets = { 42, -42, 68, -68, 92, -92, 116, -116, 140, -140, 165, -165, 18, -18 };
        private static readonly int[] FallbackRingDegOffsets = { 0, 20, -20, 40, -40, 60, -60, 80, -80, 100, -100, 120, -120, 140, -140, 160, -160, 180 };

        /// <summary>
        /// Assigns curved concave crescent &amp; flanking encirclement firing slots around enemyAnchor.
        /// Returns false if no unit in unitIds has a reachable path to enemyAnchor (caller should fall back).
        /// </summary>
        public bool AssignEncirclementSlots(
            FixVec2 enemyAnchor,
            TankState[] tanks,
            int[] unitIds,
            int count,
            Fix32 innerRadius,
            Fix32 outerRadius,
            Fix32 minSlotSpacing,
            int currentTick,
            FixVec2[] outSlots,
            byte[] outRoles,
            out FixVec2 leftWingGoal,
            out FixVec2 rightWingGoal)
        {
            leftWingGoal = enemyAnchor;
            rightWingGoal = enemyAnchor;
            if (count <= 0) return false;

            int ex = grid.WorldToCellX(enemyAnchor.X);
            int ez = grid.WorldToCellZ(enemyAnchor.Z);
            if (!grid.InBounds(ex, ez) || grid.IsBlocked(ex, ez))
                grid.FindNearestWalkableCell(ex, ez, 30, out ex, out ez);

            FlowField ff = GetOrCompute(ex, ez, currentTick);
            bool anyReachable = false;
            Fix32 sumX = Fix32.Zero;
            Fix32 sumZ = Fix32.Zero;
            for (int i = 0; i < count; i++)
            {
                FixVec2 p = tanks[unitIds[i]].Pos;
                sumX = sumX + p.X;
                sumZ = sumZ + p.Z;
                if (!anyReachable && ff.IsReachable(grid, p))
                    anyReachable = true;
            }

            if (!anyReachable)
            {
                for (int i = 0; i < count; i++) outRoles[i] = 0;
                return false;
            }

            FixVec2 friendlyCentroid = new FixVec2(sumX / count, sumZ / count);
            FixVec2 approach = friendlyCentroid - enemyAnchor;
            if (approach.LengthSqRaw() == 0) approach = new FixVec2(Fix32.One, Fix32.Zero);
            Fix32 baseAngle = Fix32.Atan2(approach.Z, approach.X);
            Fix32 degToRad = Fix32.Pi / 180;

            var ringSpecs = new (Fix32 radius, int[] offsets)[]
            {
                (innerRadius, InnerRingDegOffsets),
                (outerRadius, OuterRingDegOffsets),
                (outerRadius + Fix32.FromInt(8), FallbackRingDegOffsets)
            };

            var accepted = new System.Collections.Generic.List<(FixVec2 pos, Fix32 relAngle, int ring)>(count);
            Fix32 fallbackSpacing = Fix32.FromMilli(8500);

            for (int pass = 0; pass < 2 && accepted.Count < count; pass++)
            {
                bool requireLoS = pass == 0;
                Fix32 minSep = pass == 0 ? minSlotSpacing : fallbackSpacing;
                long minSepSq = (long)minSep.Raw * minSep.Raw;

                for (int r = 0; r < ringSpecs.Length && accepted.Count < count; r++)
                {
                    Fix32 rad = ringSpecs[r].radius;
                    int[] offsets = ringSpecs[r].offsets;
                    for (int o = 0; o < offsets.Length && accepted.Count < count; o++)
                    {
                        Fix32 relRad = degToRad * offsets[o];
                        Fix32 worldAng = Fix32.NormalizeAngle(baseAngle + relRad);
                        FixVec2 rawPos = enemyAnchor + FixVec2.FromDirAngle(worldAng) * rad;
                        int cx = grid.WorldToCellX(rawPos.X);
                        int cz = grid.WorldToCellZ(rawPos.Z);
                        if (!grid.InBounds(cx, cz) || grid.IsBlocked(cx, cz))
                        {
                            if (!grid.FindNearestWalkableCell(cx, cz, 4, out cx, out cz))
                                continue;
                        }
                        if (!grid.InBounds(cx, cz) || grid.IsBlocked(cx, cz)) continue;
                        if (ff.IntegrationCost[cz * grid.Width + cx] == int.MaxValue) continue;

                        FixVec2 slotPos = grid.CellCenterWorld(cx, cz);
                        if (requireLoS && !grid.HasLineOfSight(slotPos, enemyAnchor)) continue;

                        bool tooClose = false;
                        for (int k = 0; k < accepted.Count; k++)
                        {
                            if (FixVec2.DistSqRaw(slotPos, accepted[k].pos) < minSepSq)
                            {
                                tooClose = true;
                                break;
                            }
                        }
                        if (tooClose) continue;

                        FixVec2 fromAnchor = slotPos - enemyAnchor;
                        Fix32 actualRel = fromAnchor.LengthSqRaw() > 0
                            ? Fix32.DeltaAngle(baseAngle, Fix32.Atan2(fromAnchor.Z, fromAnchor.X))
                            : relRad;
                        accepted.Add((slotPos, actualRel, r));
                    }
                }
            }

            if (accepted.Count < count)
            {
                var padSlots = new FixVec2[count];
                AssignGroupSlots(grid.CellCenterWorld(ex, ez), count, fallbackSpacing, currentTick, padSlots);
                for (int p = 0; p < count && accepted.Count < count; p++)
                {
                    FixVec2 fromAnchor = padSlots[p] - enemyAnchor;
                    Fix32 actualRel = fromAnchor.LengthSqRaw() > 0
                        ? Fix32.DeltaAngle(baseAngle, Fix32.Atan2(fromAnchor.Z, fromAnchor.X))
                        : Fix32.Zero;
                    accepted.Add((padSlots[p], actualRel, 3));
                }
            }

            // Sort both units and arc slots deterministically by signed angle relative to approach axis to avoid path crossings
            var unitOrder = new System.Collections.Generic.List<(Fix32 relAngle, int uid, int idx)>(count);
            for (int i = 0; i < count; i++)
            {
                FixVec2 toUnit = tanks[unitIds[i]].Pos - enemyAnchor;
                Fix32 rel = toUnit.LengthSqRaw() > 0
                    ? Fix32.DeltaAngle(baseAngle, Fix32.Atan2(toUnit.Z, toUnit.X))
                    : Fix32.Zero;
                unitOrder.Add((rel, unitIds[i], i));
            }
            unitOrder.Sort((a, b) =>
            {
                int cmp = a.relAngle.Raw.CompareTo(b.relAngle.Raw);
                return cmp != 0 ? cmp : a.uid.CompareTo(b.uid);
            });

            accepted.Sort((a, b) =>
            {
                int cmp = a.relAngle.Raw.CompareTo(b.relAngle.Raw);
                if (cmp != 0) return cmp;
                cmp = a.ring.CompareTo(b.ring);
                if (cmp != 0) return cmp;
                cmp = a.pos.X.Raw.CompareTo(b.pos.X.Raw);
                return cmp != 0 ? cmp : a.pos.Z.Raw.CompareTo(b.pos.Z.Raw);
            });

            Fix32 flankThresh = Fix32.FromMilli(420); // ~24 deg
            Fix32 leftSumX = Fix32.Zero, leftSumZ = Fix32.Zero;
            int leftCount = 0;
            Fix32 rightSumX = Fix32.Zero, rightSumZ = Fix32.Zero;
            int rightCount = 0;

            for (int k = 0; k < count; k++)
            {
                int origIdx = unitOrder[k].idx;
                var slot = accepted[k];
                outSlots[origIdx] = slot.pos;
                if (slot.relAngle > flankThresh)
                {
                    outRoles[origIdx] = 1; // LeftFlank
                    leftSumX = leftSumX + slot.pos.X;
                    leftSumZ = leftSumZ + slot.pos.Z;
                    leftCount++;
                }
                else if (slot.relAngle < -flankThresh)
                {
                    outRoles[origIdx] = 2; // RightFlank
                    rightSumX = rightSumX + slot.pos.X;
                    rightSumZ = rightSumZ + slot.pos.Z;
                    rightCount++;
                }
                else
                {
                    outRoles[origIdx] = 0; // Center
                }
            }

            if (leftCount > 0)
            {
                int lx = grid.WorldToCellX(leftSumX / leftCount);
                int lz = grid.WorldToCellZ(leftSumZ / leftCount);
                if (grid.FindNearestWalkableCell(lx, lz, 10, out int wx, out int wz))
                    leftWingGoal = grid.CellCenterWorld(wx, wz);
            }
            if (rightCount > 0)
            {
                int rx = grid.WorldToCellX(rightSumX / rightCount);
                int rz = grid.WorldToCellZ(rightSumZ / rightCount);
                if (grid.FindNearestWalkableCell(rx, rz, 10, out int wx, out int wz))
                    rightWingGoal = grid.CellCenterWorld(wx, wz);
            }
            return true;
        }

        /// <summary>
        /// O(count) fast spiral slot assignment for massive unit groups (count &gt; 128), avoiding O(count^2) matching.
        /// </summary>
        public void AssignGroupSlotsFast(FixVec2 targetCenter, int count, Fix32 spacing, int currentTick, FixVec2[] outSlots)
        {
            if (count <= 0) return;

            int gx = grid.WorldToCellX(targetCenter.X);
            int gz = grid.WorldToCellZ(targetCenter.Z);
            if (!grid.InBounds(gx, gz) || grid.IsBlocked(gx, gz))
                grid.FindNearestWalkableCell(gx, gz, grid.HasBuildings ? 45 : 30, out gx, out gz);

            FlowField ff = GetOrCompute(gx, gz, currentTick);
            FixVec2 center = grid.CellCenterWorld(gx, gz);
            int cellStep = Math.Max(2, (spacing / grid.CellSize).ToIntFloor());
            int assigned = 0;

            if (!grid.IsBlocked(gx, gz) && ff.IntegrationCost[gz * grid.Width + gx] != int.MaxValue)
                outSlots[assigned++] = center;

            int maxDim = Math.Max(grid.Width, grid.Height);
            for (int r = 1; r <= maxDim && assigned < count; r++)
            {
                int step = r <= 12 ? cellStep : Math.Max(1, cellStep - 1);
                for (int dz = -r; dz <= r && assigned < count; dz++)
                {
                    for (int dx = -r; dx <= r && assigned < count; dx++)
                    {
                        if (Math.Abs(dx) != r && Math.Abs(dz) != r) continue;
                        int cx = gx + dx * step;
                        int cz = gz + dz * step;
                        if (!grid.InBounds(cx, cz) || grid.IsBlocked(cx, cz)) continue;
                        int idx = cz * grid.Width + cx;
                        if (ff.IntegrationCost[idx] == int.MaxValue) continue;
                        outSlots[assigned++] = grid.CellCenterWorld(cx, cz);
                    }
                }
            }

            while (assigned < count)
            {
                outSlots[assigned++] = center;
            }
        }
    }
}
