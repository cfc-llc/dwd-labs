namespace Dwd.SimCore
{
    /// <summary>
    /// Deterministic XorShift32 PRNG whose entire state is hashed into the simulation state.
    /// </summary>
    public struct SimRng
    {
        public uint State;

        public SimRng(uint seed)
        {
            State = seed == 0u ? 0x6D2B79F5u : seed;
        }

        public uint NextUInt()
        {
            uint x = State;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            State = x;
            return x;
        }

        public int NextInt(int minInclusive, int maxExclusive)
        {
            if (maxExclusive <= minInclusive) return minInclusive;
            uint span = (uint)(maxExclusive - minInclusive);
            return minInclusive + (int)(NextUInt() % span);
        }
    }
}
