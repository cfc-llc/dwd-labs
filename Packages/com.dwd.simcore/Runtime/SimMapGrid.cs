using System;
using System.IO;

namespace Dwd.SimCore
{
    /// <summary>
    /// 2m uniform grid storing static terrain obstacles (water/cliff/mesa) and dynamic wreck obstacles.
    /// StaticFlags bits: 0 = Walkable, 1 = Impassable (water), 3 = Impassable + SightBlocking (mesa/rock).
    /// </summary>
    public sealed class SimMapGrid
    {
        public const byte FlagWalkable = 0;
        public const byte FlagBlockMove = 1;
        public const byte FlagBlockSight = 2;
        public const byte FlagSolidObstacle = FlagBlockMove | FlagBlockSight;
        public const byte FlagInflatedMove = 4;
        public const byte FlagForest = 8;
        public const byte FlagBuilding = 16;

        public readonly int Width;
        public readonly int Height;
        public readonly Fix32 OriginX;
        public readonly Fix32 OriginZ;
        public readonly Fix32 CellSize;
        public readonly byte[] StaticFlags;
        public readonly byte[] DynamicBlocked;
        public short[] HeightMilli;
        private readonly int cellSizeShift;
        private bool pendingDynamicVersionBump;
        public int DynamicVersion { get; private set; }
        internal bool PendingDynamicVersionBump => pendingDynamicVersionBump;
        internal void RestoreDynamicVersion(int version, bool pending)
        {
            DynamicVersion = version;
            pendingDynamicVersionBump = pending;
        }
        public bool HasBuildings { get; set; }

        public SimMapGrid CreateExpandedCopy(int addWestCells, int addEastCells, int addSouthCells, int addNorthCells)
        {
            int newW = Width + addWestCells + addEastCells;
            int newH = Height + addSouthCells + addNorthCells;
            Fix32 newOrigX = OriginX - CellSize * addWestCells;
            Fix32 newOrigZ = OriginZ - CellSize * addSouthCells;
            var dst = new SimMapGrid(newW, newH, newOrigX, newOrigZ, CellSize);
            for (int cz = 0; cz < Height; cz++)
            {
                int srcRow = cz * Width;
                int dstRow = (cz + addSouthCells) * newW + addWestCells;
                Array.Copy(StaticFlags, srcRow, dst.StaticFlags, dstRow, Width);
            }
            dst.HasBuildings = HasBuildings;
            return dst;
        }

        public SimMapGrid(int width, int height, Fix32 originX, Fix32 originZ, Fix32 cellSize, byte[] staticFlags = null)
        {
            Width = width;
            Height = height;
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
            StaticFlags = new byte[width * height];
            DynamicBlocked = new byte[width * height];
            if (staticFlags != null)
            {
                Array.Copy(staticFlags, StaticFlags, Math.Min(staticFlags.Length, StaticFlags.Length));
            }
            DynamicVersion = 1;
        }

        public bool InBounds(int cx, int cz) => cx >= 0 && cx < Width && cz >= 0 && cz < Height;

        public int CellIndex(int cx, int cz) => cz * Width + cx;

        public int WorldToCellX(Fix32 x)
        {
            long d = (long)x.Raw - OriginX.Raw;
            if (d <= 0) return 0;
            int c = cellSizeShift >= 0
                ? (int)(d >> cellSizeShift)
                : ((x - OriginX) / CellSize).ToIntFloor();
            return c >= Width ? Width - 1 : c;
        }

        public int WorldToCellZ(Fix32 z)
        {
            long d = (long)z.Raw - OriginZ.Raw;
            if (d <= 0) return 0;
            int c = cellSizeShift >= 0
                ? (int)(d >> cellSizeShift)
                : ((z - OriginZ) / CellSize).ToIntFloor();
            return c >= Height ? Height - 1 : c;
        }

        public FixVec2 CellCenterWorld(int cx, int cz)
        {
            Fix32 half = CellSize / 2;
            return new FixVec2(
                OriginX + CellSize * cx + half,
                OriginZ + CellSize * cz + half);
        }

        public bool IsRawStaticBlocked(int cx, int cz)
        {
            if (!InBounds(cx, cz)) return true;
            return (StaticFlags[cz * Width + cx] & FlagBlockMove) != 0;
        }

        public bool IsStaticBlocked(int cx, int cz)
        {
            if (!InBounds(cx, cz)) return true;
            return (StaticFlags[cz * Width + cx] & (FlagBlockMove | FlagInflatedMove)) != 0;
        }

        public bool BlocksSight(int cx, int cz)
        {
            if (!InBounds(cx, cz)) return true;
            return (StaticFlags[cz * Width + cx] & FlagBlockSight) != 0;
        }

        public bool IsBlocked(int cx, int cz)
        {
            if (!InBounds(cx, cz)) return true;
            int idx = cz * Width + cx;
            return (StaticFlags[idx] & (FlagBlockMove | FlagInflatedMove)) != 0 || DynamicBlocked[idx] != 0;
        }

        public bool IsWaterCell(int cx, int cz)
        {
            if (!InBounds(cx, cz)) return false;
            byte f = StaticFlags[cz * Width + cx];
            return (f & FlagBlockMove) != 0 && (f & FlagBlockSight) == 0;
        }

        public bool IsWaterWorld(FixVec2 pos) =>
            IsWaterCell(WorldToCellX(pos.X), WorldToCellZ(pos.Z));

        private bool HasAdjacentSolidSightObstacle(int cx, int cz)
        {
            for (int dz = -2; dz <= 2; dz++)
            {
                int nz = cz + dz;
                if (nz < 0 || nz >= Height) continue;
                int row = nz * Width;
                for (int dx = -2; dx <= 2; dx++)
                {
                    int nx = cx + dx;
                    if (nx < 0 || nx >= Width) continue;
                    if ((StaticFlags[row + nx] & FlagBlockSight) != 0) return true;
                }
            }
            return false;
        }

        public bool IsRawStaticBlocked(int cx, int cz, bool allowWading)
        {
            if (!InBounds(cx, cz)) return true;
            byte f = StaticFlags[cz * Width + cx];
            if (!allowWading) return (f & FlagBlockMove) != 0;
            return (f & FlagBlockSight) != 0;
        }

        public bool IsStaticBlocked(int cx, int cz, bool allowWading)
        {
            if (!InBounds(cx, cz)) return true;
            byte f = StaticFlags[cz * Width + cx];
            if (!allowWading) return (f & (FlagBlockMove | FlagInflatedMove)) != 0;
            if ((f & FlagBlockSight) != 0) return true;
            if ((f & FlagInflatedMove) != 0 && ((f & FlagBuilding) != 0 || HasAdjacentSolidSightObstacle(cx, cz))) return true;
            return false;
        }

        public bool IsBlocked(int cx, int cz, bool allowWading)
        {
            if (!InBounds(cx, cz)) return true;
            int idx = cz * Width + cx;
            if (DynamicBlocked[idx] != 0) return true;
            return IsStaticBlocked(cx, cz, allowWading);
        }

        public bool FindNearestWalkableCell(int startX, int startZ, int maxRadius, bool allowWading, out int outX, out int outZ)
        {
            if (!allowWading)
                return FindNearestWalkableCell(startX, startZ, maxRadius, out outX, out outZ);

            if (startX < 0) startX = 0;
            if (startX >= Width) startX = Width - 1;
            if (startZ < 0) startZ = 0;
            if (startZ >= Height) startZ = Height - 1;

            if (!IsBlocked(startX, startZ, true))
            {
                outX = startX;
                outZ = startZ;
                return true;
            }

            for (int r = 1; r <= maxRadius; r++)
            {
                int minZ = Math.Max(0, startZ - r);
                int maxZ = Math.Min(Height - 1, startZ + r);
                int minX = Math.Max(0, startX - r);
                int maxX = Math.Min(Width - 1, startX + r);
                for (int cz = minZ; cz <= maxZ; cz++)
                {
                    for (int cx = minX; cx <= maxX; cx++)
                    {
                        if (Math.Abs(cx - startX) != r && Math.Abs(cz - startZ) != r) continue;
                        if (!IsBlocked(cx, cz, true))
                        {
                            outX = cx;
                            outZ = cz;
                            return true;
                        }
                    }
                }
            }
            outX = startX;
            outZ = startZ;
            return false;
        }

        public bool IsForest(int cx, int cz) =>
            InBounds(cx, cz) && (StaticFlags[cz * Width + cx] & FlagForest) != 0;

        public bool IsForestWorld(FixVec2 pos) =>
            IsForest(WorldToCellX(pos.X), WorldToCellZ(pos.Z));

        public void SetStaticFlag(int cx, int cz, byte flag)
        {
            if (!InBounds(cx, cz)) return;
            StaticFlags[cz * Width + cx] = flag;
        }

        public void RemoveIsolatedStaticNoise(int minNeighbors = 2)
        {
            byte[] copy = (byte[])StaticFlags.Clone();
            for (int cz = 1; cz < Height - 1; cz++)
            {
                int row = cz * Width;
                for (int cx = 1; cx < Width - 1; cx++)
                {
                    if ((copy[row + cx] & FlagBlockMove) == 0) continue;
                    int n = 0;
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dz == 0) continue;
                            if ((copy[(cz + dz) * Width + (cx + dx)] & FlagBlockMove) != 0) n++;
                        }
                    }
                    if (n < minNeighbors)
                        StaticFlags[row + cx] = (byte)(StaticFlags[row + cx] & ~(FlagBlockMove | FlagBlockSight));
                }
            }
        }

        public void BakeStaticClearance(Fix32 radius)
        {
            for (int i = 0; i < StaticFlags.Length; i++)
                StaticFlags[i] = (byte)(StaticFlags[i] & ~FlagInflatedMove);

            if (radius.Raw <= 0) return;
            Fix32 halfCell = CellSize / 2;
            Fix32 effR = radius + halfCell;
            int cellRad = Math.Max(1, (effR / CellSize).ToIntFloor() + 1);
            long rSq = (long)effR.Raw * effR.Raw;

            for (int cz = 0; cz < Height; cz++)
            {
                int row = cz * Width;
                Fix32 cellMinZ = OriginZ + CellSize * cz;
                Fix32 cellMaxZ = cellMinZ + CellSize;
                for (int cx = 0; cx < Width; cx++)
                {
                    if ((StaticFlags[row + cx] & FlagBlockMove) == 0) continue;
                    Fix32 cellMinX = OriginX + CellSize * cx;
                    Fix32 cellMaxX = cellMinX + CellSize;
                    int minX = Math.Max(0, cx - cellRad);
                    int maxX = Math.Min(Width - 1, cx + cellRad);
                    int minZ = Math.Max(0, cz - cellRad);
                    int maxZ = Math.Min(Height - 1, cz + cellRad);
                    for (int nz = minZ; nz <= maxZ; nz++)
                    {
                        int nRow = nz * Width;
                        for (int nx = minX; nx <= maxX; nx++)
                        {
                            int nIdx = nRow + nx;
                            if ((StaticFlags[nIdx] & FlagBlockMove) != 0) continue;
                            FixVec2 pc = CellCenterWorld(nx, nz);
                            Fix32 clX = Fix32.Clamp(pc.X, cellMinX, cellMaxX);
                            Fix32 clZ = Fix32.Clamp(pc.Z, cellMinZ, cellMaxZ);
                            Fix32 dx = pc.X - clX;
                            Fix32 dz = pc.Z - clZ;
                            long dSq = (long)dx.Raw * dx.Raw + (long)dz.Raw * dz.Raw;
                            if (dSq <= rSq)
                                StaticFlags[nIdx] |= FlagInflatedMove;
                        }
                    }
                }
            }
        }

        public void SetDynamicBlocked(int cx, int cz, bool blocked)
        {
            if (!InBounds(cx, cz)) return;
            int idx = cz * Width + cx;
            byte val = blocked ? (byte)1 : (byte)0;
            if (DynamicBlocked[idx] != val)
            {
                DynamicBlocked[idx] = val;
                DynamicVersion++;
            }
        }

        public void SetDynamicBlockedCircle(FixVec2 worldCenter, Fix32 radius, bool blocked)
        {
            SetDynamicBlockedCircle(worldCenter, radius, blocked, deferVersionBump: false);
        }

        public void SetDynamicBlockedCircle(FixVec2 worldCenter, Fix32 radius, bool blocked, bool deferVersionBump)
        {
            int cx0 = Math.Max(0, WorldToCellX(worldCenter.X - radius));
            int cx1 = Math.Min(Width - 1, WorldToCellX(worldCenter.X + radius));
            int cz0 = Math.Max(0, WorldToCellZ(worldCenter.Z - radius));
            int cz1 = Math.Min(Height - 1, WorldToCellZ(worldCenter.Z + radius));
            long rSq = (long)radius.Raw * radius.Raw;
            byte val = blocked ? (byte)1 : (byte)0;
            bool changed = false;

            for (int cz = cz0; cz <= cz1; cz++)
            {
                int row = cz * Width;
                for (int cx = cx0; cx <= cx1; cx++)
                {
                    FixVec2 cc = CellCenterWorld(cx, cz);
                    if (FixVec2.DistSqRaw(cc, worldCenter) <= rSq)
                    {
                        int idx = row + cx;
                        if (DynamicBlocked[idx] != val)
                        {
                            DynamicBlocked[idx] = val;
                            changed = true;
                        }
                    }
                }
            }

            if (changed)
            {
                if (deferVersionBump) pendingDynamicVersionBump = true;
                else DynamicVersion++;
            }
        }

        public void FlushPendingDynamicVersion()
        {
            if (pendingDynamicVersionBump)
            {
                pendingDynamicVersionBump = false;
                DynamicVersion++;
            }
        }

        public void ClearDynamic()
        {
            for (int i = 0; i < DynamicBlocked.Length; i++)
                DynamicBlocked[i] = 0;
            pendingDynamicVersionBump = false;
            DynamicVersion = 1;
        }

        public bool FindNearestWalkableCell(int startX, int startZ, int maxRadius, out int outX, out int outZ)
        {
            if (startX < 0) startX = 0;
            if (startX >= Width) startX = Width - 1;
            if (startZ < 0) startZ = 0;
            if (startZ >= Height) startZ = Height - 1;

            if (!IsBlocked(startX, startZ))
            {
                outX = startX;
                outZ = startZ;
                return true;
            }

            for (int r = 1; r <= maxRadius; r++)
            {
                int minZ = Math.Max(0, startZ - r);
                int maxZ = Math.Min(Height - 1, startZ + r);
                int minX = Math.Max(0, startX - r);
                int maxX = Math.Min(Width - 1, startX + r);

                for (int cz = minZ; cz <= maxZ; cz++)
                {
                    for (int cx = minX; cx <= maxX; cx++)
                    {
                        if (Math.Abs(cx - startX) != r && Math.Abs(cz - startZ) != r) continue;
                        if (!IsBlocked(cx, cz))
                        {
                            outX = cx;
                            outZ = cz;
                            return true;
                        }
                    }
                }
            }

            outX = startX;
            outZ = startZ;
            return false;
        }

        public bool FindNearestStaticWalkableCell(int startX, int startZ, int maxRadius, out int outX, out int outZ)
        {
            if (startX < 0) startX = 0;
            if (startX >= Width) startX = Width - 1;
            if (startZ < 0) startZ = 0;
            if (startZ >= Height) startZ = Height - 1;

            if (!IsStaticBlocked(startX, startZ))
            {
                outX = startX;
                outZ = startZ;
                return true;
            }

            for (int r = 1; r <= maxRadius; r++)
            {
                int minZ = Math.Max(0, startZ - r);
                int maxZ = Math.Min(Height - 1, startZ + r);
                int minX = Math.Max(0, startX - r);
                int maxX = Math.Min(Width - 1, startX + r);

                for (int cz = minZ; cz <= maxZ; cz++)
                {
                    for (int cx = minX; cx <= maxX; cx++)
                    {
                        if (Math.Abs(cx - startX) != r && Math.Abs(cz - startZ) != r) continue;
                        if (!IsStaticBlocked(cx, cz))
                        {
                            outX = cx;
                            outZ = cz;
                            return true;
                        }
                    }
                }
            }

            outX = startX;
            outZ = startZ;
            return false;
        }

        /// <summary>
        /// Deterministic continuous Fix32 line-of-sight sampling at <= 0.5m intervals
        /// (matches UpdateProjectiles terrain blocking so tanks never stall shooting into rock corners).
        /// </summary>
        public bool HasLineOfSight(FixVec2 a, FixVec2 b)
        {
            FixVec2 diff = b - a;
            Fix32 dist = diff.Length();
            if (dist.Raw <= 0)
                return !BlocksSight(WorldToCellX(a.X), WorldToCellZ(a.Z));

            int w = Width;
            int h = Height;
            byte[] sf = StaticFlags;
            int acx = WorldToCellX(a.X);
            int acz = WorldToCellZ(a.Z);
            if ((sf[acz * w + acx] & FlagBlockSight) != 0) return false;
            int bcx = WorldToCellX(b.X);
            int bcz = WorldToCellZ(b.Z);
            if ((sf[bcz * w + bcx] & FlagBlockSight) != 0) return false;

            int steps = Math.Max(1, (dist * 2).ToIntFloor() + 1);
            if (cellSizeShift >= 0)
            {
                long ox = OriginX.Raw;
                long oz = OriginZ.Raw;
                int shift = cellSizeShift;
                int w1 = w - 1;
                int h1 = h - 1;
                long ax = a.X.Raw;
                long az = a.Z.Raw;
                long dxRaw = diff.X.Raw;
                long dzRaw = diff.Z.Raw;
                for (int s = 1; s < steps; s++)
                {
                    long px = ax + (dxRaw * s) / steps;
                    long pz = az + (dzRaw * s) / steps;
                    long rx = px - ox;
                    int cx = rx <= 0 ? 0 : (int)(rx >> shift);
                    if (cx > w1) cx = w1;
                    long rz = pz - oz;
                    int cz = rz <= 0 ? 0 : (int)(rz >> shift);
                    if (cz > h1) cz = h1;
                    if ((sf[cz * w + cx] & FlagBlockSight) != 0)
                        return false;
                }
                return true;
            }

            for (int s = 1; s < steps; s++)
            {
                Fix32 px = a.X + Fix32.FromRaw((int)(((long)diff.X.Raw * s) / steps));
                Fix32 pz = a.Z + Fix32.FromRaw((int)(((long)diff.Z.Raw * s) / steps));
                if ((sf[WorldToCellZ(pz) * w + WorldToCellX(px)] & FlagBlockSight) != 0)
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Deterministic integer Bresenham walkability check over both static obstacles and dynamic wrecks.
        /// </summary>
        public bool HasClearWalkLine(FixVec2 a, FixVec2 b, bool avoidForest = false)
        {
            int x0 = WorldToCellX(a.X);
            int z0 = WorldToCellZ(a.Z);
            int x1 = WorldToCellX(b.X);
            int z1 = WorldToCellZ(b.Z);

            int dx = Math.Abs(x1 - x0);
            int dz = Math.Abs(z1 - z0);
            int sx = x0 < x1 ? 1 : -1;
            int sz = z0 < z1 ? 1 : -1;
            int err = dx - dz;

            int x = x0;
            int z = z0;

            while (true)
            {
                if (IsBlocked(x, z) || (avoidForest && IsForest(x, z))) return false;
                if (x == x1 && z == z1) break;
                int e2 = err << 1;
                if (e2 > -dz && e2 < dx)
                {
                    if (IsBlocked(x + sx, z) || IsBlocked(x, z + sz) ||
                        (avoidForest && (IsForest(x + sx, z) || IsForest(x, z + sz)))) return false;
                }
                if (e2 > -dz)
                {
                    err -= dz;
                    x += sx;
                }
                if (e2 < dx)
                {
                    err += dx;
                    z += sz;
                }
            }

            return true;
        }

        public byte[] ToBytes()
        {
            using (var ms = new MemoryStream(32 + StaticFlags.Length))
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write((byte)'D');
                bw.Write((byte)'W');
                bw.Write((byte)'D');
                bw.Write((byte)'M');
                bw.Write(1); // version
                bw.Write(Width);
                bw.Write(Height);
                bw.Write(OriginX.Raw);
                bw.Write(OriginZ.Raw);
                bw.Write(CellSize.Raw);
                bw.Write(StaticFlags);
                bw.Flush();
                return ms.ToArray();
            }
        }

        public static SimMapGrid LoadFromBytes(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var br = new BinaryReader(ms))
            {
                if (br.ReadByte() != 'D' || br.ReadByte() != 'W' || br.ReadByte() != 'D' || br.ReadByte() != 'M')
                    throw new InvalidDataException("Invalid DWDM map header");
                int ver = br.ReadInt32();
                if (ver != 1) throw new InvalidDataException($"Unsupported DWDM version {ver}");
                int w = br.ReadInt32();
                int h = br.ReadInt32();
                Fix32 ox = Fix32.FromRaw(br.ReadInt32());
                Fix32 oz = Fix32.FromRaw(br.ReadInt32());
                Fix32 cs = Fix32.FromRaw(br.ReadInt32());
                byte[] flags = br.ReadBytes(w * h);
                if (flags.Length != w * h) throw new InvalidDataException("Truncated DWDM flags");
                return new SimMapGrid(w, h, ox, oz, cs, flags);
            }
        }

        public uint StaticHash()
        {
            uint h = 2166136261u;
            h = (h ^ (uint)Width) * 16777619u;
            h = (h ^ (uint)Height) * 16777619u;
            h = (h ^ (uint)OriginX.Raw) * 16777619u;
            h = (h ^ (uint)OriginZ.Raw) * 16777619u;
            h = (h ^ (uint)CellSize.Raw) * 16777619u;
            for (int i = 0; i < StaticFlags.Length; i++)
            {
                h = (h ^ StaticFlags[i]) * 16777619u;
            }
            return h;
        }

        public void SetHeightMilli(short[] heights)
        {
            if (heights == null || heights.Length != Width * Height)
                throw new ArgumentException($"HeightMilli length must equal {Width * Height}");
            HeightMilli = heights;
        }

        /// <summary>
        /// Deterministic pure-integer bilinear ground height sampler (eliminates PhysX differences across CPUs/engines).
        /// </summary>
        public Fix32 SampleFixedHeight(Fix32 worldX, Fix32 worldZ)
        {
            if (HeightMilli == null || HeightMilli.Length != Width * Height)
                return Fix32.Zero;

            long fxRaw = ((long)(worldX.Raw - OriginX.Raw) << 16) / CellSize.Raw - (Fix32.OneRaw >> 1);
            long fzRaw = ((long)(worldZ.Raw - OriginZ.Raw) << 16) / CellSize.Raw - (Fix32.OneRaw >> 1);

            int x0 = (int)(fxRaw >> 16);
            int z0 = (int)(fzRaw >> 16);
            int tx = (int)(fxRaw & 0xFFFF);
            int tz = (int)(fzRaw & 0xFFFF);

            if (x0 < 0) { x0 = 0; tx = 0; }
            else if (x0 >= Width - 1) { x0 = Width - 2; tx = 65536; }
            if (z0 < 0) { z0 = 0; tz = 0; }
            else if (z0 >= Height - 1) { z0 = Height - 2; tz = 65536; }

            int x1 = x0 + 1;
            int z1 = z0 + 1;
            long h00 = HeightMilli[z0 * Width + x0];
            long h10 = HeightMilli[z0 * Width + x1];
            long h01 = HeightMilli[z1 * Width + x0];
            long h11 = HeightMilli[z1 * Width + x1];

            long omx = 65536L - tx;
            long omz = 65536L - tz;
            long hBot = (h00 * omx + h10 * tx) >> 16;
            long hTop = (h01 * omx + h11 * tx) >> 16;
            long hMilli = (hBot * omz + hTop * tz) >> 16;
            return Fix32.FromMilli((int)hMilli);
        }

        public byte[] EncodeStaticFlagsRle()
        {
            using (var ms = new MemoryStream(StaticFlags.Length / 4 + 32))
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(Width);
                bw.Write(Height);
                bw.Write(OriginX.Raw);
                bw.Write(OriginZ.Raw);
                bw.Write(CellSize.Raw);
                bw.Write(HasBuildings);
                int n = StaticFlags.Length;
                int i = 0;
                while (i < n)
                {
                    byte val = StaticFlags[i];
                    ushort run = 1;
                    while (i + run < n && StaticFlags[i + run] == val && run < ushort.MaxValue)
                        run++;
                    bw.Write(run);
                    bw.Write(val);
                    i += run;
                }
                bw.Flush();
                return ms.ToArray();
            }
        }

        public static SimMapGrid DecodeStaticFlagsRle(byte[] payload)
        {
            using (var ms = new MemoryStream(payload))
            using (var br = new BinaryReader(ms))
            {
                int w = br.ReadInt32();
                int h = br.ReadInt32();
                Fix32 ox = Fix32.FromRaw(br.ReadInt32());
                Fix32 oz = Fix32.FromRaw(br.ReadInt32());
                Fix32 cs = Fix32.FromRaw(br.ReadInt32());
                bool hasBuildings = br.ReadBoolean();
                byte[] flags = new byte[w * h];
                int pos = 0;
                while (pos < flags.Length && ms.Position < ms.Length)
                {
                    ushort run = br.ReadUInt16();
                    byte val = br.ReadByte();
                    int end = Math.Min(flags.Length, pos + run);
                    for (int k = pos; k < end; k++) flags[k] = val;
                    pos = end;
                }
                var grid = new SimMapGrid(w, h, ox, oz, cs, flags);
                grid.HasBuildings = hasBuildings;
                return grid;
            }
        }

        public byte[] EncodeHeightMilli()
        {
            if (HeightMilli == null || HeightMilli.Length == 0) return Array.Empty<byte>();
            var bytes = new byte[HeightMilli.Length * 2];
            Buffer.BlockCopy(HeightMilli, 0, bytes, 0, bytes.Length);
            return bytes;
        }

        public void DecodeHeightMilli(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return;
            int expected = Width * Height * 2;
            if (bytes.Length != expected)
                throw new InvalidDataException($"HeightMilli payload size mismatch: {bytes.Length} vs {expected}");
            var arr = new short[Width * Height];
            Buffer.BlockCopy(bytes, 0, arr, 0, expected);
            HeightMilli = arr;
        }
    }
}
