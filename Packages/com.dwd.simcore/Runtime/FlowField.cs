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
        public readonly int GoalX;
        public readonly int GoalZ;
        public readonly bool IgnoreDynamic;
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

        public FlowField(int width, int height, int goalX, int goalZ, bool ignoreDynamic = false)
        {
            Width = width;
            Height = height;
            GoalX = goalX;
            GoalZ = goalZ;
            IgnoreDynamic = ignoreDynamic;
            IntegrationCost = new int[width * height];
            Directions = new FixVec2[width * height];
        }

        private bool IsBlockedCell(SimMapGrid grid, int x, int z) =>
            IgnoreDynamic ? grid.IsStaticBlocked(x, z) : grid.IsBlocked(x, z);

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
        private const int MaxCachedFields = 24;
        private const int MaxCachedStaticFields = 8;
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

        public FlowField GetOrCompute(int goalX, int goalZ, int currentTick)
        {
            if (!grid.InBounds(goalX, goalZ) || grid.IsBlocked(goalX, goalZ))
            {
                grid.FindNearestWalkableCell(goalX, goalZ, 30, out goalX, out goalZ);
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
                if (f.GoalX == goalX && f.GoalZ == goalZ && f.DynamicVersion == grid.DynamicVersion)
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
            var created = new FlowField(grid.Width, grid.Height, goalX, goalZ);
            created.Build(grid, heapNodes, heapCosts);
            created.LastUsedTick = currentTick;
            entries[slot] = created;
            return created;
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
            var created = new FlowField(grid.Width, grid.Height, goalX, goalZ, ignoreDynamic: true);
            created.Build(grid, heapNodes, heapCosts);
            created.LastUsedTick = currentTick;
            staticEntries[slot] = created;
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
                grid.FindNearestWalkableCell(gx, gz, 30, out gx, out gz);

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
                if (ff.IntegrationCost[idx] == int.MaxValue) continue;
                outSlots[assigned++] = grid.CellCenterWorld(cx, cz);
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
    }
}
