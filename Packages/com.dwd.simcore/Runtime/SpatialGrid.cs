using System;

namespace Dwd.SimCore
{
    /// <summary>
    /// Uniform spatial hash grid rebuilt in ascending Unit ID order every tick.
    /// Queries always return matching unit indices sorted in strictly ascending ID order.
    /// </summary>
    public sealed class SpatialGrid
    {
        public readonly int Width;
        public readonly int Height;
        public readonly Fix32 OriginX;
        public readonly Fix32 OriginZ;
        public readonly Fix32 CellSize;

        private readonly int[] heads;
        private int[] next;

        public SpatialGrid(Fix32 originX, Fix32 originZ, Fix32 worldWidth, Fix32 worldHeight, Fix32 cellSize, int maxUnits)
        {
            OriginX = originX;
            OriginZ = originZ;
            CellSize = cellSize;
            Width = Math.Max(1, (worldWidth / cellSize).ToIntFloor() + 1);
            Height = Math.Max(1, (worldHeight / cellSize).ToIntFloor() + 1);
            heads = new int[Width * Height];
            next = new int[Math.Max(16, maxUnits)];
            Clear();
        }

        public void EnsureCapacity(int maxUnits)
        {
            if (next.Length < maxUnits)
                next = new int[maxUnits];
        }

        public void Clear()
        {
            for (int i = 0; i < heads.Length; i++) heads[i] = -1;
        }

        public void Rebuild(TankState[] tanks, int count)
        {
            EnsureCapacity(count);
            Clear();
            // Insert in descending ID order so linked-list heads pop in ascending ID order
            for (int i = count - 1; i >= 0; i--)
            {
                int cx = ClampCellX(((tanks[i].Pos.X - OriginX) / CellSize).ToIntFloor());
                int cz = ClampCellZ(((tanks[i].Pos.Z - OriginZ) / CellSize).ToIntFloor());
                int bucket = cz * Width + cx;
                next[i] = heads[bucket];
                heads[bucket] = i;
            }
        }

        private int ClampCellX(int cx) => cx < 0 ? 0 : (cx >= Width ? Width - 1 : cx);
        private int ClampCellZ(int cz) => cz < 0 ? 0 : (cz >= Height ? Height - 1 : cz);

        public int QueryRadius(FixVec2 center, Fix32 radius, TankState[] tanks, int[] outIndices, int maxOut)
        {
            int minX = ClampCellX(((center.X - radius - OriginX) / CellSize).ToIntFloor());
            int maxX = ClampCellX(((center.X + radius - OriginX) / CellSize).ToIntFloor());
            int minZ = ClampCellZ(((center.Z - radius - OriginZ) / CellSize).ToIntFloor());
            int maxZ = ClampCellZ(((center.Z + radius - OriginZ) / CellSize).ToIntFloor());

            long rSqRaw = (long)radius.Raw * radius.Raw;
            int found = 0;

            for (int cz = minZ; cz <= maxZ; cz++)
            {
                int row = cz * Width;
                for (int cx = minX; cx <= maxX; cx++)
                {
                    int idx = heads[row + cx];
                    while (idx != -1)
                    {
                        if (FixVec2.DistSqRaw(center, tanks[idx].Pos) <= rSqRaw)
                        {
                            if (found < maxOut)
                                outIndices[found++] = idx;
                        }
                        idx = next[idx];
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
    }
}
