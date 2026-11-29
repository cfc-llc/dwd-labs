using System;

namespace Dwd.SimCore
{
    public struct SpatialUnit
    {
        public int PosX;
        public int PosZ;
        public byte Team;
        public byte Kind;
        public byte Alive;
        public byte Flags; // bit 0: Arrived, bit 1: MountedBike, bit 2: IsTank
    }

    /// <summary>
    /// Compact uniform spatial hash grid rebuilt in ascending Unit ID order every tick.
    /// Maintains all-unit, per-team alive, and tank-only buckets for lock-free parallel queries.
    /// </summary>
    public sealed class SpatialGrid
    {
        public const byte FlagArrived = 1;
        public const byte FlagMountedBike = 2;
        public const byte FlagIsTank = 4;

        public readonly int Width;
        public readonly int Height;
        public readonly Fix32 OriginX;
        public readonly Fix32 OriginZ;
        public readonly Fix32 CellSize;
        private readonly int cellSizeShift;

        private readonly int[] negOneHeads;
        private readonly int[] headsAll;
        private readonly int[] headsBlueAlive;
        private readonly int[] headsRedAlive;
        private readonly int[] headsTanks;

        private int[] nextAll;
        private int[] nextTeam;
        private int[] nextTank;
        private SpatialUnit[] units;
        private int unitCount;

        public SpatialGrid(Fix32 originX, Fix32 originZ, Fix32 worldWidth, Fix32 worldHeight, Fix32 cellSize, int maxUnits)
        {
            OriginX = originX;
            OriginZ = originZ;
            CellSize = cellSize;
            int shift = -1;
            if (cellSize.Raw > 0 && (cellSize.Raw & (cellSize.Raw - 1)) == 0)
            {
                int v = cellSize.Raw;
                shift = 0;
                while ((v & 1) == 0) { v >>= 1; shift++; }
            }
            cellSizeShift = shift;

            Width = Math.Max(1, (worldWidth / cellSize).ToIntFloor() + 1);
            Height = Math.Max(1, (worldHeight / cellSize).ToIntFloor() + 1);
            int totalCells = Width * Height;
            negOneHeads = new int[totalCells];
            for (int i = 0; i < totalCells; i++) negOneHeads[i] = -1;

            headsAll = new int[totalCells];
            headsBlueAlive = new int[totalCells];
            headsRedAlive = new int[totalCells];
            headsTanks = new int[totalCells];

            int cap = Math.Max(16, maxUnits);
            nextAll = new int[cap];
            nextTeam = new int[cap];
            nextTank = new int[cap];
            units = new SpatialUnit[cap];
            Clear();
        }

        public void EnsureCapacity(int maxUnits)
        {
            if (nextAll.Length < maxUnits)
            {
                int cap = Math.Max(maxUnits, nextAll.Length * 2);
                nextAll = new int[cap];
                nextTeam = new int[cap];
                nextTank = new int[cap];
                units = new SpatialUnit[cap];
            }
        }

        public void Clear()
        {
            int total = headsAll.Length;
            Array.Copy(negOneHeads, headsAll, total);
            Array.Copy(negOneHeads, headsBlueAlive, total);
            Array.Copy(negOneHeads, headsRedAlive, total);
            Array.Copy(negOneHeads, headsTanks, total);
            unitCount = 0;
        }

        public void Rebuild(TankState[] tanks, int count)
        {
            EnsureCapacity(count);
            Clear();
            unitCount = count;

            long ox = OriginX.Raw;
            long oz = OriginZ.Raw;
            int w = Width;
            int w1 = w - 1;
            int h1 = Height - 1;
            int shift = cellSizeShift;

            // Insert in descending ID order so linked-list heads pop in strictly ascending ID order
            for (int i = count - 1; i >= 0; i--)
            {
                ref readonly TankState t = ref tanks[i];
                int px = t.Pos.X.Raw;
                int pz = t.Pos.Z.Raw;
                bool isTank = t.Kind == UnitKind.Tank;
                byte flags = 0;
                if (t.Arrived != 0) flags |= FlagArrived;
                if (t.MountedBikeId >= 0) flags |= FlagMountedBike;
                if (isTank) flags |= FlagIsTank;

                units[i] = new SpatialUnit
                {
                    PosX = px,
                    PosZ = pz,
                    Team = (byte)t.Team,
                    Kind = (byte)t.Kind,
                    Alive = t.Alive,
                    Flags = flags
                };

                int cx = shift >= 0
                    ? Clamp0((int)(((long)px - ox) >> shift), w1)
                    : ClampCellX(((t.Pos.X - OriginX) / CellSize).ToIntFloor());
                int cz = shift >= 0
                    ? Clamp0((int)(((long)pz - oz) >> shift), h1)
                    : ClampCellZ(((t.Pos.Z - OriginZ) / CellSize).ToIntFloor());
                int bucket = cz * w + cx;

                nextAll[i] = headsAll[bucket];
                headsAll[bucket] = i;

                if (t.Alive != 0)
                {
                    if (t.Team == Team.Blue)
                    {
                        nextTeam[i] = headsBlueAlive[bucket];
                        headsBlueAlive[bucket] = i;
                    }
                    else
                    {
                        nextTeam[i] = headsRedAlive[bucket];
                        headsRedAlive[bucket] = i;
                    }
                }
                else
                {
                    nextTeam[i] = -1;
                }

                if (isTank)
                {
                    nextTank[i] = headsTanks[bucket];
                    headsTanks[bucket] = i;
                }
                else
                {
                    nextTank[i] = -1;
                }
            }
        }

        private static int Clamp0(int v, int maxVal) => v < 0 ? 0 : (v > maxVal ? maxVal : v);
        private int ClampCellX(int cx) => cx < 0 ? 0 : (cx >= Width ? Width - 1 : cx);
        private int ClampCellZ(int cz) => cz < 0 ? 0 : (cz >= Height ? Height - 1 : cz);

        private int WorldToCellXClamped(int rawX)
        {
            if (cellSizeShift >= 0)
            {
                long d = (long)rawX - OriginX.Raw;
                if (d <= 0) return 0;
                int c = (int)(d >> cellSizeShift);
                return c >= Width ? Width - 1 : c;
            }
            return ClampCellX(((Fix32.FromRaw(rawX) - OriginX) / CellSize).ToIntFloor());
        }

        private int WorldToCellZClamped(int rawZ)
        {
            if (cellSizeShift >= 0)
            {
                long d = (long)rawZ - OriginZ.Raw;
                if (d <= 0) return 0;
                int c = (int)(d >> cellSizeShift);
                return c >= Height ? Height - 1 : c;
            }
            return ClampCellZ(((Fix32.FromRaw(rawZ) - OriginZ) / CellSize).ToIntFloor());
        }

        public void GetCellBounds(FixVec2 center, Fix32 radius, out int minX, out int maxX, out int minZ, out int maxZ)
        {
            minX = WorldToCellXClamped(center.X.Raw - radius.Raw);
            maxX = WorldToCellXClamped(center.X.Raw + radius.Raw);
            minZ = WorldToCellZClamped(center.Z.Raw - radius.Raw);
            maxZ = WorldToCellZClamped(center.Z.Raw + radius.Raw);
        }

        public ref readonly SpatialUnit GetUnit(int idx) => ref units[idx];
        public int GetAllHead(int cellIdx) => headsAll[cellIdx];
        public int GetAllNext(int unitIdx) => nextAll[unitIdx];
        public int GetTankHead(int cellIdx) => headsTanks[cellIdx];
        public int GetTankNext(int unitIdx) => nextTank[unitIdx];
        public int GetTeamAliveHead(Team team, int cellIdx) => team == Team.Blue ? headsBlueAlive[cellIdx] : headsRedAlive[cellIdx];
        public int GetTeamAliveNext(int unitIdx) => nextTeam[unitIdx];

        public int QueryRadius(FixVec2 center, Fix32 radius, TankState[] tanks, int[] outIndices, int maxOut)
        {
            GetCellBounds(center, radius, out int minX, out int maxX, out int minZ, out int maxZ);

            long rSqRaw = (long)radius.Raw * radius.Raw;
            int found = 0;
            int w = Width;

            for (int cz = minZ; cz <= maxZ; cz++)
            {
                int row = cz * w;
                for (int cx = minX; cx <= maxX; cx++)
                {
                    int idx = headsAll[row + cx];
                    while (idx != -1)
                    {
                        if (FixVec2.DistSqRaw(center, tanks[idx].Pos) <= rSqRaw)
                        {
                            if (found < maxOut)
                                outIndices[found++] = idx;
                        }
                        idx = nextAll[idx];
                    }
                }
            }

            // Insertion sort into strictly ascending unit index order
            for (int i = 1; i < found; i++)
            {
                int key = outIndices[i];
                int j = i - 1;
                while (j >= 0 && outIndices[j] > key)
                {
                    outIndices[j + 1] = outIndices[j];
                    j--;
                }
                outIndices[j + 1] = key;
            }

            return found;
        }

        public bool HasAnyTankWithin(FixVec2 center, Fix32 radius)
        {
            GetCellBounds(center, radius, out int minX, out int maxX, out int minZ, out int maxZ);
            long cxRaw = center.X.Raw;
            long czRaw = center.Z.Raw;
            long rSqRaw = (long)radius.Raw * radius.Raw;
            int w = Width;

            for (int cz = minZ; cz <= maxZ; cz++)
            {
                int row = cz * w;
                for (int cx = minX; cx <= maxX; cx++)
                {
                    int idx = headsTanks[row + cx];
                    while (idx != -1)
                    {
                        ref readonly SpatialUnit u = ref units[idx];
                        long dx = cxRaw - u.PosX;
                        long dz = czRaw - u.PosZ;
                        if (dx * dx + dz * dz < rSqRaw)
                            return true;
                        idx = nextTank[idx];
                    }
                }
            }
            return false;
        }

        public int CountTanksWithin(FixVec2 center, Fix32 radius)
        {
            GetCellBounds(center, radius, out int minX, out int maxX, out int minZ, out int maxZ);
            long cxRaw = center.X.Raw;
            long czRaw = center.Z.Raw;
            long rSqRaw = (long)radius.Raw * radius.Raw;
            int w = Width;
            int cnt = 0;

            for (int cz = minZ; cz <= maxZ; cz++)
            {
                int row = cz * w;
                for (int cx = minX; cx <= maxX; cx++)
                {
                    int idx = headsTanks[row + cx];
                    while (idx != -1)
                    {
                        ref readonly SpatialUnit u = ref units[idx];
                        long dx = cxRaw - u.PosX;
                        long dz = czRaw - u.PosZ;
                        if (dx * dx + dz * dz < rSqRaw)
                            cnt++;
                        idx = nextTank[idx];
                    }
                }
            }
            return cnt;
        }

        /// <summary>
        /// Thread-safe, zero-allocation enemy acquisition scanning ONLY alive enemies by expanding cell rings.
        /// Evaluates distance &lt; bestDistSq BEFORE expensive raycast LoS checks.
        /// </summary>
        public int FindNearestVisibleEnemy(int selfId, FixVec2 pos, Team selfTeam, UnitKind selfKind, Fix32 range, SimMapGrid map, TankState[] tanks)
        {
            GetCellBounds(pos, range, out int minX, out int maxX, out int minZ, out int maxZ);
            int originCx = WorldToCellXClamped(pos.X.Raw);
            int originCz = WorldToCellZClamped(pos.Z.Raw);
            int maxRing = Math.Max(Math.Max(originCx - minX, maxX - originCx), Math.Max(originCz - minZ, maxZ - originCz));

            int[] enemyHeads = selfTeam == Team.Blue ? headsRedAlive : headsBlueAlive;
            bool skipDrones = selfKind == UnitKind.Tank || selfKind == UnitKind.Drone;
            bool checkLoSBase = selfKind != UnitKind.Drone;

            long pxRaw = pos.X.Raw;
            long pzRaw = pos.Z.Raw;
            long rangeSq = (long)range.Raw * range.Raw;
            long cellRaw = CellSize.Raw;
            bool posInside = pos.X.Raw >= OriginX.Raw && pos.Z.Raw >= OriginZ.Raw &&
                             pos.X.Raw < OriginX.Raw + cellRaw * Width && pos.Z.Raw < OriginZ.Raw + cellRaw * Height;

            int bestId = -1;
            long bestDistSq = long.MaxValue;
            int w = Width;

            for (int r = 0; r <= maxRing; r++)
            {
                if (bestId >= 0 && r >= 2 && posInside)
                {
                    // Guard against small single-tick motion within cell by allowing 2-cell margin before early-break
                    long minEdgeDist = (r >= 3 ? (r - 2) * cellRaw : 0);
                    if (minEdgeDist * minEdgeDist > bestDistSq)
                        break;
                }

                int rz0 = Math.Max(minZ, originCz - r);
                int rz1 = Math.Min(maxZ, originCz + r);
                int rx0 = Math.Max(minX, originCx - r);
                int rx1 = Math.Min(maxX, originCx + r);

                for (int cz = rz0; cz <= rz1; cz++)
                {
                    int dzAbs = cz > originCz ? (cz - originCz) : (originCz - cz);
                    int row = cz * w;
                    for (int cx = rx0; cx <= rx1; cx++)
                    {
                        if (r > 0 && dzAbs != r && cx != originCx - r && cx != originCx + r)
                            continue;

                        int idx = enemyHeads[row + cx];
                        while (idx != -1)
                        {
                            if (idx != selfId)
                            {
                                ref readonly TankState ot = ref tanks[idx];
                                if (ot.Alive != 0 && !(skipDrones && ot.Kind == UnitKind.Drone))
                                {
                                    long dx = pxRaw - ot.Pos.X.Raw;
                                    long dz = pzRaw - ot.Pos.Z.Raw;
                                    long dSq = dx * dx + dz * dz;
                                    if (dSq <= rangeSq && (dSq < bestDistSq || (dSq == bestDistSq && idx < bestId)))
                                    {
                                        if (!checkLoSBase || ot.Kind == UnitKind.Drone || map.HasLineOfSight(pos, ot.Pos))
                                        {
                                            bestDistSq = dSq;
                                            bestId = idx;
                                        }
                                    }
                                }
                            }
                            idx = nextTeam[idx];
                        }
                    }
                }
            }

            return bestId;
        }

        /// <summary>
        /// Zero-allocation projectile segment hit scan against ONLY alive enemy units.
        /// Preserves exact closest-to-PrevPos (tie-break smallest ID) semantics.
        /// </summary>
        public int FindFirstSegmentHitEnemy(
            FixVec2 segStart,
            FixVec2 segEnd,
            FixVec2 mid,
            Fix32 queryRad,
            Team projTeam,
            ProjectileKind projKind,
            long hitRadiusTankSq,
            long hitRadiusInfSq,
            TankState[] tanks)
        {
            GetCellBounds(mid, queryRad, out int minX, out int maxX, out int minZ, out int maxZ);
            int[] enemyHeads = projTeam == Team.Blue ? headsRedAlive : headsBlueAlive;
            bool skipDrones = projKind == ProjectileKind.TankShell;
            long midX = mid.X.Raw;
            long midZ = mid.Z.Raw;
            long qRadSq = (long)queryRad.Raw * queryRad.Raw;
            long sxRaw = segStart.X.Raw;
            long szRaw = segStart.Z.Raw;
            int w = Width;

            int hitUnit = -1;
            long bestAlong = long.MaxValue;

            for (int cz = minZ; cz <= maxZ; cz++)
            {
                int row = cz * w;
                for (int cx = minX; cx <= maxX; cx++)
                {
                    int uid = enemyHeads[row + cx];
                    while (uid != -1)
                    {
                        ref readonly TankState target = ref tanks[uid];
                        long mdx = midX - target.Pos.X.Raw;
                        long mdz = midZ - target.Pos.Z.Raw;
                        if (target.Alive != 0 && mdx * mdx + mdz * mdz <= qRadSq && !(skipDrones && target.Kind == UnitKind.Drone))
                        {
                            long radSq = target.Kind == UnitKind.Tank ? hitRadiusTankSq : hitRadiusInfSq;
                            long distSq = PointToSegmentDistSqRaw(target.Pos, segStart, segEnd);
                            if (distSq <= radSq)
                            {
                                long dsx = sxRaw - target.Pos.X.Raw;
                                long dsz = szRaw - target.Pos.Z.Raw;
                                long dStart = dsx * dsx + dsz * dsz;
                                if (dStart < bestAlong || (dStart == bestAlong && uid < hitUnit))
                                {
                                    bestAlong = dStart;
                                    hitUnit = uid;
                                }
                            }
                        }
                        uid = nextTeam[uid];
                    }
                }
            }
            return hitUnit;
        }

        private static long PointToSegmentDistSqRaw(FixVec2 pt, FixVec2 a, FixVec2 b)
        {
            long abx = (long)b.X.Raw - a.X.Raw;
            long abz = (long)b.Z.Raw - a.Z.Raw;
            long apx = (long)pt.X.Raw - a.X.Raw;
            long apz = (long)pt.Z.Raw - a.Z.Raw;
            long abLenSq = abx * abx + abz * abz;
            if (abLenSq <= 0) return apx * apx + apz * apz;

            long dot = apx * abx + apz * abz;
            if (dot <= 0) return apx * apx + apz * apz;
            if (dot >= abLenSq)
            {
                long bpx = (long)pt.X.Raw - b.X.Raw;
                long bpz = (long)pt.Z.Raw - b.Z.Raw;
                return bpx * bpx + bpz * bpz;
            }

            long cross = apx * abz - apz * abx;
            long cx = cross >> 8;
            long abScaled = abLenSq >> 16;
            if (abScaled <= 0) return apx * apx + apz * apz;
            long cSq = cx * cx;
            if (cx > 3037000499L || cx < -3037000499L)
            {
                return FixVec2.DistSqRaw(pt, (a + b) / 2);
            }
            return cSq / abScaled;
        }
    }
}
