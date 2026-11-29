using System;

namespace Dwd.SimCore
{
    /// <summary>
    /// Q16.16 deterministic signed fixed-point number (1.0 == 65536).
    /// Zero floating-point operations in simulation rules.
    /// </summary>
    public readonly struct Fix32 : IEquatable<Fix32>, IComparable<Fix32>
    {
        public readonly int Raw;

        public const int Shift = 16;
        public const int OneRaw = 1 << Shift; // 65536

        public static readonly Fix32 Zero = new Fix32(0);
        public static readonly Fix32 One = new Fix32(OneRaw);
        public static readonly Fix32 Half = new Fix32(OneRaw >> 1);
        public static readonly Fix32 Two = new Fix32(OneRaw << 1);
        public static readonly Fix32 Epsilon = new Fix32(1);

        // Pi = 3.14159265 * 65536 = 205887
        public static readonly Fix32 Pi = new Fix32(205887);
        public static readonly Fix32 HalfPi = new Fix32(102944);
        public static readonly Fix32 TwoPi = new Fix32(411775);

        private static readonly int[] SinLut = new int[257]
        {
            0,402,804,1206,1608,2010,2412,2814,3216,3617,4019,4420,4821,5222,5623,6023,
            6424,6824,7224,7623,8022,8421,8820,9218,9616,10014,10411,10808,11204,11600,11996,12391,
            12785,13180,13573,13966,14359,14751,15143,15534,15924,16314,16703,17091,17479,17867,18253,18639,
            19024,19409,19792,20175,20557,20939,21320,21699,22078,22457,22834,23210,23586,23961,24335,24708,
            25080,25451,25821,26190,26558,26925,27291,27656,28020,28383,28745,29106,29466,29824,30182,30538,
            30893,31248,31600,31952,32303,32652,33000,33347,33692,34037,34380,34721,35062,35401,35738,36075,
            36410,36744,37076,37407,37736,38064,38391,38716,39040,39362,39683,40002,40320,40636,40951,41264,
            41576,41886,42194,42501,42806,43110,43412,43713,44011,44308,44604,44898,45190,45480,45769,46056,
            46341,46624,46906,47186,47464,47741,48015,48288,48559,48828,49095,49361,49624,49886,50146,50404,
            50660,50914,51166,51417,51665,51911,52156,52398,52639,52878,53114,53349,53581,53812,54040,54267,
            54491,54714,54934,55152,55368,55582,55794,56004,56212,56418,56621,56823,57022,57219,57414,57607,
            57798,57986,58172,58356,58538,58718,58896,59071,59244,59415,59583,59750,59914,60075,60235,60392,
            60547,60700,60851,60999,61145,61288,61429,61568,61705,61839,61971,62101,62228,62353,62476,62596,
            62714,62830,62943,63054,63162,63268,63372,63473,63572,63668,63763,63854,63944,64031,64115,64197,
            64277,64354,64429,64501,64571,64639,64704,64766,64827,64884,64940,64993,65043,65091,65137,65180,
            65220,65259,65294,65328,65358,65387,65413,65436,65457,65476,65492,65505,65516,65525,65531,65535,
            65536
        };

        private static readonly int[] AtanLut = new int[257]
        {
            0,256,512,768,1024,1280,1536,1792,2047,2303,2559,2814,3070,3325,3580,3836,
            4091,4346,4600,4855,5110,5364,5618,5872,6126,6380,6633,6887,7140,7392,7645,7898,
            8150,8402,8653,8905,9156,9407,9657,9908,10158,10408,10657,10906,11155,11403,11652,11899,
            12147,12394,12641,12887,13133,13379,13624,13869,14114,14358,14601,14845,15088,15330,15572,15814,
            16055,16296,16536,16776,17015,17254,17492,17730,17968,18205,18441,18677,18913,19148,19382,19616,
            19850,20083,20315,20547,20779,21009,21240,21469,21699,21927,22156,22383,22610,22836,23062,23288,
            23512,23737,23960,24183,24406,24627,24849,25069,25289,25509,25727,25946,26163,26380,26597,26813,
            27028,27242,27456,27670,27882,28094,28306,28517,28727,28936,29145,29354,29561,29768,29975,30180,
            30386,30590,30794,30997,31200,31402,31603,31803,32003,32203,32401,32600,32797,32994,33190,33385,
            33580,33774,33968,34160,34353,34544,34735,34925,35115,35304,35492,35680,35867,36053,36239,36424,
            36608,36792,36975,37158,37340,37521,37701,37881,38060,38239,38417,38594,38771,38947,39123,39297,
            39472,39645,39818,39990,40162,40333,40503,40673,40842,41010,41178,41346,41512,41678,41844,42008,
            42172,42336,42499,42661,42823,42984,43145,43304,43464,43622,43780,43938,44095,44251,44407,44562,
            44716,44870,45024,45176,45328,45480,45631,45781,45931,46080,46229,46377,46525,46672,46818,46964,
            47109,47254,47398,47542,47685,47827,47969,48111,48251,48392,48531,48671,48809,48947,49085,49222,
            49359,49495,49630,49765,49899,50033,50167,50299,50432,50563,50695,50826,50956,51086,51215,51344,
            51472
        };

        public Fix32(int raw)
        {
            Raw = raw;
        }

        public static Fix32 FromRaw(int raw) => new Fix32(raw);
        public static Fix32 FromInt(int value) => new Fix32(value << Shift);

        public static Fix32 FromRatio(int num, int den)
        {
            if (den == 0) return Zero;
            return new Fix32((int)(((long)num << Shift) / den));
        }

        public static Fix32 FromMilli(int milli)
        {
            return new Fix32((int)(((long)milli << Shift) / 1000L));
        }

        public int ToIntFloor() => Raw >> Shift;
        public int ToIntRound() => (Raw + (Raw >= 0 ? (OneRaw >> 1) : -(OneRaw >> 1))) >> Shift;

        public static Fix32 operator +(Fix32 a, Fix32 b) => new Fix32(a.Raw + b.Raw);
        public static Fix32 operator -(Fix32 a, Fix32 b) => new Fix32(a.Raw - b.Raw);
        public static Fix32 operator -(Fix32 a) => new Fix32(-a.Raw);
        public static Fix32 operator *(Fix32 a, Fix32 b) => new Fix32((int)(((long)a.Raw * b.Raw) >> Shift));
        public static Fix32 operator *(Fix32 a, int b) => new Fix32(a.Raw * b);
        public static Fix32 operator *(int a, Fix32 b) => new Fix32(a * b.Raw);
        public static Fix32 operator /(Fix32 a, Fix32 b)
        {
            if (b.Raw == 0) return Zero;
            long q = ((long)a.Raw << Shift) / b.Raw;
            if (q > int.MaxValue) q = int.MaxValue;
            else if (q < int.MinValue + 1) q = int.MinValue + 1;
            return new Fix32((int)q);
        }
        public static Fix32 operator /(Fix32 a, int b) => b == 0 ? Zero : new Fix32(a.Raw / b);

        public static bool operator ==(Fix32 a, Fix32 b) => a.Raw == b.Raw;
        public static bool operator !=(Fix32 a, Fix32 b) => a.Raw != b.Raw;
        public static bool operator <(Fix32 a, Fix32 b) => a.Raw < b.Raw;
        public static bool operator >(Fix32 a, Fix32 b) => a.Raw > b.Raw;
        public static bool operator <=(Fix32 a, Fix32 b) => a.Raw <= b.Raw;
        public static bool operator >=(Fix32 a, Fix32 b) => a.Raw >= b.Raw;

        public static Fix32 Abs(Fix32 a) => a.Raw < 0 ? new Fix32(-a.Raw) : a;
        public static Fix32 Min(Fix32 a, Fix32 b) => a.Raw <= b.Raw ? a : b;
        public static Fix32 Max(Fix32 a, Fix32 b) => a.Raw >= b.Raw ? a : b;
        public static Fix32 Clamp(Fix32 v, Fix32 min, Fix32 max) => v.Raw < min.Raw ? min : (v.Raw > max.Raw ? max : v);
        public static int Sign(Fix32 a) => a.Raw > 0 ? 1 : (a.Raw < 0 ? -1 : 0);

        public static ulong Sqrt64(ulong n)
        {
            if (n == 0) return 0;
            ulong t = n;
            int msb = 0;
            if ((t >> 32) != 0) { t >>= 32; msb += 32; }
            if ((t >> 16) != 0) { t >>= 16; msb += 16; }
            if ((t >> 8) != 0) { t >>= 8; msb += 8; }
            if ((t >> 4) != 0) { t >>= 4; msb += 4; }
            if ((t >> 2) != 0) { t >>= 2; msb += 2; }
            if ((t >> 1) != 0) { msb += 1; }

            ulong x = 1UL << ((msb >> 1) + 1);
            ulong y = (x + n / x) >> 1;
            while (y < x)
            {
                x = y;
                y = (x + n / x) >> 1;
            }
            return x;
        }

        public static Fix32 Sqrt(Fix32 x)
        {
            if (x.Raw <= 0) return Zero;
            ulong scaled = ((ulong)(uint)x.Raw) << Shift;
            return new Fix32((int)Sqrt64(scaled));
        }

        public static Fix32 Sin(Fix32 rad)
        {
            int r = rad.Raw % TwoPi.Raw;
            if (r < 0) r += TwoPi.Raw;

            int sign = 1;
            int q = r;
            if (q >= Pi.Raw)
            {
                q -= Pi.Raw;
                sign = -1;
            }
            if (q > HalfPi.Raw)
            {
                q = Pi.Raw - q;
            }
            if (q < 0) q = 0;
            if (q > HalfPi.Raw) q = HalfPi.Raw;

            // Map q in [0, HalfPi.Raw] to [0, 256 << 16]
            long scaledIdx = ((long)q * (256L << Shift)) / HalfPi.Raw;
            int idx = (int)(scaledIdx >> Shift);
            if (idx >= 256) return new Fix32(sign * OneRaw);
            int frac = (int)(scaledIdx & 0xFFFF);
            int v0 = SinLut[idx];
            int v1 = SinLut[idx + 1];
            int interp = v0 + (int)(((long)(v1 - v0) * frac) >> Shift);
            return new Fix32(sign * interp);
        }

        public static Fix32 Cos(Fix32 rad)
        {
            return Sin(new Fix32(rad.Raw + HalfPi.Raw));
        }

        public static Fix32 Atan2(Fix32 z, Fix32 x)
        {
            int ax = x.Raw >= 0 ? x.Raw : -x.Raw;
            int az = z.Raw >= 0 ? z.Raw : -z.Raw;
            if (ax == 0 && az == 0) return Zero;

            int angleRaw;
            if (ax >= az)
            {
                long scaled = ((long)az * (256L << Shift)) / ax;
                int idx = (int)(scaled >> Shift);
                if (idx >= 256)
                {
                    angleRaw = AtanLut[256];
                }
                else
                {
                    int frac = (int)(scaled & 0xFFFF);
                    int v0 = AtanLut[idx];
                    int v1 = AtanLut[idx + 1];
                    angleRaw = v0 + (int)(((long)(v1 - v0) * frac) >> Shift);
                }
            }
            else
            {
                long scaled = ((long)ax * (256L << Shift)) / az;
                int idx = (int)(scaled >> Shift);
                int baseAtan;
                if (idx >= 256)
                {
                    baseAtan = AtanLut[256];
                }
                else
                {
                    int frac = (int)(scaled & 0xFFFF);
                    int v0 = AtanLut[idx];
                    int v1 = AtanLut[idx + 1];
                    baseAtan = v0 + (int)(((long)(v1 - v0) * frac) >> Shift);
                }
                angleRaw = HalfPi.Raw - baseAtan;
            }

            if (x.Raw < 0) angleRaw = Pi.Raw - angleRaw;
            if (z.Raw < 0) angleRaw = -angleRaw;
            return NormalizeAngle(new Fix32(angleRaw));
        }

        public static Fix32 NormalizeAngle(Fix32 rad)
        {
            int r = rad.Raw % TwoPi.Raw;
            if (r > Pi.Raw) r -= TwoPi.Raw;
            else if (r < -Pi.Raw) r += TwoPi.Raw;
            return new Fix32(r);
        }

        public static Fix32 DeltaAngle(Fix32 from, Fix32 to)
        {
            return NormalizeAngle(new Fix32(to.Raw - from.Raw));
        }

        public static Fix32 MoveTowardsAngle(Fix32 current, Fix32 target, Fix32 maxDelta)
        {
            Fix32 d = DeltaAngle(current, target);
            if (Abs(d) <= maxDelta) return NormalizeAngle(target);
            return NormalizeAngle(current + (d.Raw > 0 ? maxDelta : -maxDelta));
        }

        public bool Equals(Fix32 other) => Raw == other.Raw;
        public override bool Equals(object obj) => obj is Fix32 o && Raw == o.Raw;
        public override int GetHashCode() => Raw;
        public int CompareTo(Fix32 other) => Raw.CompareTo(other.Raw);

        public override string ToString()
        {
            long abs = Raw < 0 ? -(long)Raw : Raw;
            long whole = abs >> Shift;
            long fracMilli = ((abs & 0xFFFF) * 1000L) >> Shift;
            return (Raw < 0 ? "-" : "") + whole + "." + fracMilli.ToString("D3");
        }
    }

    public struct FixVec2 : IEquatable<FixVec2>
    {
        public Fix32 X;
        public Fix32 Z;

        public static readonly FixVec2 Zero = new FixVec2(Fix32.Zero, Fix32.Zero);

        public FixVec2(Fix32 x, Fix32 z)
        {
            X = x;
            Z = z;
        }

        public static FixVec2 FromInts(int x, int z) => new FixVec2(Fix32.FromInt(x), Fix32.FromInt(z));
        public static FixVec2 FromDirAngle(Fix32 rad) => new FixVec2(Fix32.Cos(rad), Fix32.Sin(rad));

        public static FixVec2 operator +(FixVec2 a, FixVec2 b) => new FixVec2(a.X + b.X, a.Z + b.Z);
        public static FixVec2 operator -(FixVec2 a, FixVec2 b) => new FixVec2(a.X - b.X, a.Z - b.Z);
        public static FixVec2 operator -(FixVec2 a) => new FixVec2(-a.X, -a.Z);
        public static FixVec2 operator *(FixVec2 a, Fix32 s) => new FixVec2(a.X * s, a.Z * s);
        public static FixVec2 operator *(FixVec2 a, int s) => new FixVec2(a.X * s, a.Z * s);
        public static FixVec2 operator /(FixVec2 a, Fix32 s) => new FixVec2(a.X / s, a.Z / s);
        public static FixVec2 operator /(FixVec2 a, int s) => new FixVec2(a.X / s, a.Z / s);

        public static Fix32 Dot(FixVec2 a, FixVec2 b) => a.X * b.X + a.Z * b.Z;

        public long LengthSqRaw()
        {
            long rx = X.Raw;
            long rz = Z.Raw;
            return rx * rx + rz * rz;
        }

        public Fix32 Length()
        {
            long sq = LengthSqRaw();
            if (sq <= 0) return Fix32.Zero;
            return Fix32.FromRaw((int)Fix32.Sqrt64((ulong)sq));
        }

        public FixVec2 Normalized()
        {
            Fix32 len = Length();
            if (len.Raw <= 0) return Zero;
            return new FixVec2(X / len, Z / len);
        }

        public static long DistSqRaw(FixVec2 a, FixVec2 b)
        {
            long dx = (long)a.X.Raw - b.X.Raw;
            long dz = (long)a.Z.Raw - b.Z.Raw;
            return dx * dx + dz * dz;
        }

        public static Fix32 Distance(FixVec2 a, FixVec2 b)
        {
            long sq = DistSqRaw(a, b);
            if (sq <= 0) return Fix32.Zero;
            return Fix32.FromRaw((int)Fix32.Sqrt64((ulong)sq));
        }

        public bool Equals(FixVec2 other) => X.Raw == other.X.Raw && Z.Raw == other.Z.Raw;
        public override bool Equals(object obj) => obj is FixVec2 o && Equals(o);
        public override int GetHashCode() => (X.Raw * 397) ^ Z.Raw;
        public override string ToString() => $"({X}, {Z})";
    }
}
