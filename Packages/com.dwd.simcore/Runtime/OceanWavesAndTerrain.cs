using System;
using System.Diagnostics;

namespace Dwd.SimCore
{
    public enum SeaState : byte
    {
        Calm = 0,
        ModerateSwell = 1,
        Typhoon12 = 2
    }

    public enum CoastalCellKind : byte
    {
        SeaBed = 0,
        BeachSand = 1,
        ValleyRoad = 2,
        HighRidge = 3,
        DamWall = 4,
        ConcretePier = 5,
        RiverChannel = 6
    }

    public enum FloodZoneKind : byte
    {
        OpenSea = 0,
        Reservoir = 1,
        DownstreamValley = 2
    }

    public struct OceanWaveComponent
    {
        public Fix32 DirX;
        public Fix32 DirZ;
        public Fix32 WaveNumberK;
        public Fix32 BaseAmpCalmM;
        public Fix32 BaseAmpSwellM;
        public Fix32 BaseAmpTyphoonM;
        public Fix32 SpeedMps;
        public Fix32 Phase0;
        public int SteepnessPermille;
    }

    public struct OceanWaveUniformData
    {
        public Fix32 DirX;
        public Fix32 DirZ;
        public Fix32 WaveK;
        public Fix32 AmpM;
        public Fix32 SpeedMps;
        public Fix32 Phase0;
    }

    /// <summary>
    /// Shared deterministic multi-wave Gerstner/trochoidal spectrum evaluated identically in
    /// C# SimCore (Fix32 LUT Sin/Cos) and pushed as uniform equations to the Unity URP ocean shader.
    /// Zero UnityEngine references; zero float simulation state.
    /// </summary>
    public static class OceanWaveSpectrum
    {
        public static readonly OceanWaveComponent[] Waves = new OceanWaveComponent[4]
        {
            new OceanWaveComponent
            {
                DirX = Fix32.FromMilli(940), DirZ = Fix32.FromMilli(342),
                WaveNumberK = Fix32.FromMilli(68),
                BaseAmpCalmM = Fix32.FromMilli(180),
                BaseAmpSwellM = Fix32.FromMilli(1050),
                BaseAmpTyphoonM = Fix32.FromMilli(2750),
                SpeedMps = Fix32.FromMilli(1650),
                Phase0 = Fix32.FromMilli(200),
                SteepnessPermille = 320
            },
            new OceanWaveComponent
            {
                DirX = Fix32.FromMilli(866), DirZ = Fix32.FromMilli(-500),
                WaveNumberK = Fix32.FromMilli(95),
                BaseAmpCalmM = Fix32.FromMilli(110),
                BaseAmpSwellM = Fix32.FromMilli(620),
                BaseAmpTyphoonM = Fix32.FromMilli(1400),
                SpeedMps = Fix32.FromMilli(2100),
                Phase0 = Fix32.FromMilli(1400),
                SteepnessPermille = 280
            },
            new OceanWaveComponent
            {
                DirX = Fix32.FromMilli(980), DirZ = Fix32.FromMilli(-199),
                WaveNumberK = Fix32.FromMilli(145),
                BaseAmpCalmM = Fix32.FromMilli(70),
                BaseAmpSwellM = Fix32.FromMilli(360),
                BaseAmpTyphoonM = Fix32.FromMilli(680),
                SpeedMps = Fix32.FromMilli(2650),
                Phase0 = Fix32.FromMilli(2850),
                SteepnessPermille = 220
            },
            new OceanWaveComponent
            {
                DirX = Fix32.FromMilli(454), DirZ = Fix32.FromMilli(891),
                WaveNumberK = Fix32.FromMilli(220),
                BaseAmpCalmM = Fix32.FromMilli(40),
                BaseAmpSwellM = Fix32.FromMilli(180),
                BaseAmpTyphoonM = Fix32.FromMilli(280),
                SpeedMps = Fix32.FromMilli(3200),
                Phase0 = Fix32.FromMilli(4100),
                SteepnessPermille = 160
            }
        };

        public static Fix32 GetAmpForState(in OceanWaveComponent w, SeaState state)
        {
            switch (state)
            {
                case SeaState.Calm: return w.BaseAmpCalmM;
                case SeaState.ModerateSwell: return w.BaseAmpSwellM;
                default: return w.BaseAmpTyphoonM;
            }
        }

        public static void GetWaveUniforms(SeaState state, OceanWaveUniformData[] dst)
        {
            for (int i = 0; i < 4; i++)
            {
                ref readonly var w = ref Waves[i];
                dst[i] = new OceanWaveUniformData
                {
                    DirX = w.DirX,
                    DirZ = w.DirZ,
                    WaveK = w.WaveNumberK,
                    AmpM = GetAmpForState(in w, state),
                    SpeedMps = w.SpeedMps,
                    Phase0 = w.Phase0
                };
            }
        }

        public static void SampleWave(
            Fix32 x, Fix32 z, Fix32 simTimeSec, SeaState state,
            out Fix32 heightY, out Fix32 slopeX, out Fix32 slopeZ, out Fix32 surgeX, out Fix32 surgeZ)
        {
            heightY = Fix32.Zero;
            slopeX = Fix32.Zero;
            slopeZ = Fix32.Zero;
            surgeX = Fix32.Zero;
            surgeZ = Fix32.Zero;

            for (int i = 0; i < 4; i++)
            {
                ref readonly var w = ref Waves[i];
                Fix32 amp = GetAmpForState(in w, state);
                Fix32 dotXZ = w.DirX * x + w.DirZ * z;
                Fix32 phase = dotXZ * w.WaveNumberK - w.SpeedMps * simTimeSec + w.Phase0;
                Fix32 s = Fix32.Sin(phase);
                Fix32 c = Fix32.Cos(phase);

                // Stokes 2nd-order crest sharpening: sharp angular peaks (+1.32x), broader flatter troughs (-0.68x)
                Fix32 twoSSm1 = Fix32.Two * s * s - Fix32.One;
                Fix32 sharpS = s + (twoSSm1 * 320) / 1000;
                heightY += amp * sharpS;

                Fix32 dSharp = c * (Fix32.One + (s * 1280) / 1000);
                Fix32 ak = amp * w.WaveNumberK;
                slopeX += ak * w.DirX * dSharp;
                slopeZ += ak * w.DirZ * dSharp;

                Fix32 surge = (amp * w.SteepnessPermille) / 1000;
                surgeX += surge * c * w.DirX;
                surgeZ += surge * c * w.DirZ;
            }
        }
    }

    public enum SeaMonsterPhase : byte
    {
        SubmergePatrol = 0,
        SurfaceSurge = 1,
        BreachLeap = 2,
        SlamImpact = 3
    }

    public struct WaterspoutState
    {
        public byte Active;
        public FixVec2 Pos;
        public FixVec2 Vel;
        public Fix32 CoreRadiusM;
        public Fix32 WallHeightM;
        public Fix32 EyeDepthM;
        public Fix32 SpinAngleRad;
    }

    public struct TsunamiRingState
    {
        public byte Active;
        public FixVec2 Center;
        public Fix32 RadiusM;
        public Fix32 AmpM;
        public Fix32 WidthM;
    }

    public struct BreakingWaveState
    {
        public byte Active;
        public FixVec2 Pos;
        public FixVec2 Dir;
        public Fix32 SpeedMps;
        public Fix32 WidthM;
        public Fix32 MaxHeightM;
        public int AgeTicks;
        public int MaxAgeTicks;
        public int CurrentHeightMm;
        public int CurlPermille;
        public int SlamPermille;
    }

    public struct SeaMonsterState
    {
        public byte Active;
        public SeaMonsterPhase Phase;
        public int PhaseTimerTicks;
        public FixVec2 Pos;
        public FixVec2 Vel;
        public Fix32 Yaw;
        public int AltitudeMm;
        public int PitchDegTenths;
        public int SurgeStrengthPermille;
        public TsunamiRingState Ring0;
        public TsunamiRingState Ring1;
    }

    public struct LayeredBridgeSpan
    {
        public byte Active;
        public byte Built;
        public byte Intact;
        public byte IsPontoon;
        public Fix32 MinX;
        public Fix32 MaxX;
        public Fix32 MinZ;
        public Fix32 MaxZ;
        public int DeckElevationMm;
        public int MaxLoadTons;
        public int CurrentLoadTons;
        public int FatiguePermille;
    }

    /// <summary>
    /// 2.5D deterministic coastal terrain + reservoir/valley water zones + layered water/bridge passability grid.
    /// Grid: 96 x 64 cells at 2m resolution covering X in [-96, 96], Z in [-64, 64].
    /// </summary>
    public sealed class CoastalTerrainField
    {
        public const int GridW = 96;
        public const int GridH = 64;
        public const int MaxBridges = 8;

        public readonly Fix32 OriginX = Fix32.FromInt(-96);
        public readonly Fix32 OriginZ = Fix32.FromInt(-64);
        public readonly Fix32 CellSize = Fix32.FromInt(2);

        public readonly int[] BedElevationMm = new int[GridW * GridH];
        public readonly byte[] CellKinds = new byte[GridW * GridH];
        public readonly byte[] FloodZones = new byte[GridW * GridH];

        // 2.5D layered navigation passability: Layer 0 (vessels on water/under high bridges), Layer 1 (land/bridges)
        public readonly byte[] Layer0WaterPassable = new byte[GridW * GridH];
        public readonly byte[] Layer1GroundPassable = new byte[GridW * GridH];

        public readonly LayeredBridgeSpan[] Bridges = new LayeredBridgeSpan[MaxBridges];
        public int BridgeCount;

        public SeaState CurrentSeaState = SeaState.ModerateSwell;
        public int SeaLevelMm;
        public int ReservoirLevelMm = 5200;
        public int ValleyFloodLevelMm;
        public int ValleyFloodTargetMm = 3800;
        public byte DamBreached;

        public long LastIncrementalRebuildUs;
        public int IncrementalRebuildCount;

        public WaterspoutState Waterspout;
        public SeaMonsterState SeaMonster;
        public BreakingWaveState Breaker0;
        public BreakingWaveState Breaker1;

        public CoastalTerrainField()
        {
            for (int i = 0; i < GridW * GridH; i++)
            {
                BedElevationMm[i] = -8000;
                CellKinds[i] = (byte)CoastalCellKind.SeaBed;
                FloodZones[i] = (byte)FloodZoneKind.OpenSea;
            }
        }

        public int WorldToCellX(Fix32 wx)
        {
            int cx = ((wx - OriginX) / CellSize).ToIntFloor();
            if (cx < 0) return 0;
            if (cx >= GridW) return GridW - 1;
            return cx;
        }

        public int WorldToCellZ(Fix32 wz)
        {
            int cz = ((wz - OriginZ) / CellSize).ToIntFloor();
            if (cz < 0) return 0;
            if (cz >= GridH) return GridH - 1;
            return cz;
        }

        public Fix32 CellToWorldX(int cx) => OriginX + CellSize * cx + Fix32.One;
        public Fix32 CellToWorldZ(int cz) => OriginZ + CellSize * cz + Fix32.One;

        public void PaintRect(Fix32 minX, Fix32 minZ, Fix32 maxX, Fix32 maxZ, int elevationMm, CoastalCellKind kind, FloodZoneKind zone)
        {
            int x0 = WorldToCellX(minX);
            int x1 = WorldToCellX(maxX);
            int z0 = WorldToCellZ(minZ);
            int z1 = WorldToCellZ(maxZ);
            for (int cz = z0; cz <= z1; cz++)
            {
                int row = cz * GridW;
                for (int cx = x0; cx <= x1; cx++)
                {
                    int idx = row + cx;
                    BedElevationMm[idx] = elevationMm;
                    CellKinds[idx] = (byte)kind;
                    FloodZones[idx] = (byte)zone;
                }
            }
        }

        /// <summary>
        /// Configures sloping seabed -> coastal beach -> coastal plain (with channel or valley/dam).
        /// </summary>
        public void BuildCoastalShoreline(bool withNavigationChannel, bool withValleyAndDam)
        {
            for (int cz = 0; cz < GridH; cz++)
            {
                int row = cz * GridW;
                int wzM = -64 + cz * 2 + 1;
                for (int cx = 0; cx < GridW; cx++)
                {
                    int wxM = -96 + cx * 2 + 1;
                    int idx = row + cx;
                    FloodZones[idx] = (byte)FloodZoneKind.OpenSea;

                    if (wxM < -12)
                    {
                        BedElevationMm[idx] = -8500;
                        CellKinds[idx] = (byte)CoastalCellKind.SeaBed;
                    }
                    else if (wxM <= 18)
                    {
                        // Smooth ramp from -8500mm at X=-12 to +3200mm at X=+18
                        int tPermille = ((wxM + 12) * 1000) / 30;
                        int bed = -8500 + (tPermille * 11700) / 1000;
                        BedElevationMm[idx] = bed;
                        CellKinds[idx] = bed < -500 ? (byte)CoastalCellKind.SeaBed : (byte)CoastalCellKind.BeachSand;
                    }
                    else
                    {
                        BedElevationMm[idx] = 3200;
                        CellKinds[idx] = (byte)CoastalCellKind.BeachSand;
                    }

                    if (withNavigationChannel)
                    {
                        // Deep coastal channel running North-South (along Z) between X=[16, 44] connecting sea inlets;
                        // solid concrete bridgeheads & roadways on both West (X < 16) and East (X > 44) banks!
                        if (wxM >= 16 && wxM <= 44)
                        {
                            BedElevationMm[idx] = -5200;
                            CellKinds[idx] = (byte)CoastalCellKind.RiverChannel;
                            FloodZones[idx] = (byte)FloodZoneKind.OpenSea;
                        }
                        else
                        {
                            BedElevationMm[idx] = 4800;
                            CellKinds[idx] = (byte)CoastalCellKind.ConcretePier;
                        }
                    }

                    if (withValleyAndDam)
                    {
                        // East-West valley map: reservoir north-west (X[-20, 14], Z[-20, 20]), dam at X=14..18,
                        // low downstream valley road X[18, 86], Z[-16, 16] at +1200mm, safe HighRidge south Z[-50, -24] at +4800mm!
                        FloodZones[idx] = (byte)FloodZoneKind.OpenSea;
                        if (wxM >= -24 && wxM < 14 && wzM >= -22 && wzM <= 22)
                        {
                            BedElevationMm[idx] = -2500;
                            CellKinds[idx] = (byte)CoastalCellKind.SeaBed;
                            FloodZones[idx] = (byte)FloodZoneKind.Reservoir;
                        }
                        else if (wxM >= 14 && wxM <= 18 && wzM >= -22 && wzM <= 22)
                        {
                            BedElevationMm[idx] = 6600;
                            CellKinds[idx] = (byte)CoastalCellKind.DamWall;
                            FloodZones[idx] = (byte)FloodZoneKind.Reservoir;
                        }
                        else if (wxM > 18 && wxM <= 72 && wzM >= -16 && wzM <= 16)
                        {
                            BedElevationMm[idx] = 1200;
                            CellKinds[idx] = (byte)CoastalCellKind.ValleyRoad;
                            FloodZones[idx] = (byte)FloodZoneKind.DownstreamValley;
                        }
                        else if (wxM >= -24)
                        {
                            BedElevationMm[idx] = 4800;
                            CellKinds[idx] = (byte)CoastalCellKind.HighRidge;
                            FloodZones[idx] = (byte)FloodZoneKind.DownstreamValley;
                        }
                    }
                }
            }
            RebuildPassabilityIncremental(OriginX, Fix32.FromInt(96), OriginZ, Fix32.FromInt(64));
        }

        public int AddBridge(Fix32 minX, Fix32 minZ, Fix32 maxX, Fix32 maxZ, int deckElevMm, int maxLoadTons, bool built, bool isPontoon)
        {
            if (BridgeCount >= MaxBridges) return -1;
            int id = BridgeCount++;
            Bridges[id] = new LayeredBridgeSpan
            {
                Active = 1,
                Built = built ? (byte)1 : (byte)0,
                Intact = built ? (byte)1 : (byte)0,
                IsPontoon = isPontoon ? (byte)1 : (byte)0,
                MinX = minX,
                MaxX = maxX,
                MinZ = minZ,
                MaxZ = maxZ,
                DeckElevationMm = deckElevMm,
                MaxLoadTons = maxLoadTons,
                CurrentLoadTons = 0,
                FatiguePermille = 0
            };
            RebuildPassabilityIncremental(minX - Fix32.FromInt(4), maxX + Fix32.FromInt(4), minZ - Fix32.FromInt(4), maxZ + Fix32.FromInt(4));
            return id;
        }

        public bool TrySampleIntactBridgeAt(Fix32 x, Fix32 z, out int bridgeId, out int deckElevMm)
        {
            for (int b = 0; b < BridgeCount; b++)
            {
                ref readonly var br = ref Bridges[b];
                if (br.Active == 0 || br.Built == 0 || br.Intact == 0) continue;
                if (x >= br.MinX && x <= br.MaxX && z >= br.MinZ && z <= br.MaxZ)
                {
                    bridgeId = b;
                    deckElevMm = br.DeckElevationMm;
                    return true;
                }
            }
            bridgeId = -1;
            deckElevMm = 0;
            return false;
        }

        public void RebuildPassabilityIncremental(Fix32 minX, Fix32 maxX, Fix32 minZ, Fix32 maxZ)
        {
            long t0 = Stopwatch.GetTimestamp();
            int x0 = WorldToCellX(minX);
            int x1 = WorldToCellX(maxX);
            int z0 = WorldToCellZ(minZ);
            int z1 = WorldToCellZ(maxZ);

            for (int cz = z0; cz <= z1; cz++)
            {
                int row = cz * GridW;
                Fix32 wz = CellToWorldZ(cz);
                for (int cx = x0; cx <= x1; cx++)
                {
                    int idx = row + cx;
                    Fix32 wx = CellToWorldX(cx);
                    int bed = BedElevationMm[idx];
                    byte kind = CellKinds[idx];
                    byte zone = FloodZones[idx];

                    int localWaterLvl = zone == (byte)FloodZoneKind.Reservoir ? ReservoirLevelMm
                        : (zone == (byte)FloodZoneKind.DownstreamValley ? ValleyFloodLevelMm : SeaLevelMm);
                    int waterDepth = localWaterLvl - bed;

                    // Layer 1: Land & Intact Bridge passability
                    bool hasBridge = TrySampleIntactBridgeAt(wx, wz, out _, out _);
                    bool landOk = (kind != (byte)CoastalCellKind.DamWall) && (hasBridge || waterDepth <= 1500);
                    Layer1GroundPassable[idx] = landOk ? (byte)1 : (byte)0;

                    // Layer 0: Vessel passability (water deeper than 1.5m and not sealed by low/broken dam; vessels pass UNDER bridges with >= 3.4m clearance)
                    bool underClearBridge = true;
                    if (hasBridge)
                    {
                        TrySampleIntactBridgeAt(wx, wz, out _, out int deckMm);
                        if (deckMm - localWaterLvl < 3400) underClearBridge = false;
                    }
                    bool waterOk = (kind != (byte)CoastalCellKind.DamWall) && waterDepth >= 1500 && underClearBridge;
                    Layer0WaterPassable[idx] = waterOk ? (byte)1 : (byte)0;
                }
            }

            long dtTicks = Stopwatch.GetTimestamp() - t0;
            LastIncrementalRebuildUs = (dtTicks * 1000000L) / Stopwatch.Frequency;
            IncrementalRebuildCount++;
        }

        private static Fix32 EvalTsunamiRingM(in TsunamiRingState ring, Fix32 x, Fix32 z)
        {
            if (ring.Active == 0 || ring.WidthM.Raw <= 0) return Fix32.Zero;
            Fix32 dx = x - ring.Center.X;
            Fix32 dz = z - ring.Center.Z;
            if (Fix32.Abs(dx) > Fix32.FromInt(110) || Fix32.Abs(dz) > Fix32.FromInt(110)) return Fix32.Zero;
            Fix32 r = Fix32.Sqrt(dx * dx + dz * dz);
            Fix32 u = (r - ring.RadiusM) / ring.WidthM;
            if (Fix32.Abs(u) > Fix32.FromInt(6)) return Fix32.Zero;
            Fix32 uBack = u + Fix32.FromMilli(1150);
            Fix32 crest = Fix32.One / (Fix32.One + u * u * Fix32.FromMilli(2200));
            Fix32 trough = Fix32.FromMilli(520) / (Fix32.One + uBack * uBack * Fix32.Two);
            return ring.AmpM * (crest - trough);
        }

        /// <summary>
        /// Evaluates deterministic wave displacement from Waterspout eyewall/spiral,
        /// Sea Monster bow surge/V-wake, and expanding breach Tsunami Rings.
        /// Matches Stage12_LowPolyOcean.shader EvalDisturbanceY bit-for-bit in constants.
        /// </summary>
        private static Fix32 EvalBreakingWaveRampM(in BreakingWaveState br, Fix32 x, Fix32 z)
        {
            if (br.Active == 0 || br.WidthM.Raw <= 0 || (br.CurrentHeightMm <= 100 && br.SlamPermille <= 20))
                return Fix32.Zero;

            Fix32 dx = x - br.Pos.X;
            Fix32 dz = z - br.Pos.Z;
            Fix32 fwdRaw = dx * br.Dir.X + dz * br.Dir.Z;
            Fix32 absFwd = Fix32.Abs(fwdRaw);
            Fix32 limitFwd = Fix32.FromInt(95);
            if (absFwd > limitFwd) return Fix32.Zero;

            Fix32 side = -dx * br.Dir.Z + dz * br.Dir.X;
            Fix32 absSide = Fix32.Abs(side);
            Fix32 halfW = br.WidthM / 2;
            Fix32 limitSide = (halfW * Fix32.FromMilli(2400)) + Fix32.FromInt(40);
            if (absSide > limitSide) return Fix32.Zero;

            Fix32 fwdFade = Fix32.Clamp((limitFwd - absFwd) / Fix32.FromInt(18), Fix32.Zero, Fix32.One);
            Fix32 sideFade = Fix32.Clamp((limitSide - absSide) / Fix32.FromInt(24), Fix32.Zero, Fix32.One);

            // Crescent wave-front curvature (wings lag gently behind center peak)
            Fix32 sideBendScaled = side * Fix32.FromMilli(62);
            Fix32 crescent = Fix32.Min(Fix32.FromInt(14), sideBendScaled * sideBendScaled);
            Fix32 fwd = fwdRaw + crescent;

            Fix32 uLatB = absSide / (halfW * Fix32.FromMilli(1450) + Fix32.FromInt(16));
            Fix32 latBroad = Fix32.One / (Fix32.One + uLatB * uLatB);

            Fix32 uLatC = absSide / Fix32.Max(Fix32.One, halfW * Fix32.FromMilli(880));
            Fix32 latCore = Fix32.One / (Fix32.One + uLatC * uLatC * uLatC);

            Fix32 curH = Fix32.FromMilli(br.CurrentHeightMm);
            Fix32 maxH = br.MaxHeightM;
            Fix32 curl = Fix32.FromMilli(br.CurlPermille);
            Fix32 slam = Fix32.FromMilli(br.SlamPermille);
            int phasePerm = Math.Max(0, Math.Min(1000, (br.AgeTicks * 1000) / Math.Max(1, br.MaxAgeTicks)));
            Fix32 phase = Fix32.FromMilli(phasePerm);
            Fix32 remPhase = Fix32.One - phase;

            // Component 1: Wide 160m sympathetic wave train heaving the surrounding sea seamlessly
            Fix32 groupAmp = curH * Fix32.FromMilli(240) + maxH * slam * remPhase * Fix32.FromMilli(280);
            Fix32 uTF = (fwd - Fix32.FromInt(17)) / Fix32.FromMilli(10500);
            Fix32 uFR = (fwd - Fix32.FromInt(46)) / Fix32.FromInt(14);
            Fix32 uTB = (fwd + Fix32.FromInt(34)) / Fix32.FromInt(13);
            Fix32 uFL = (fwd + Fix32.FromInt(64)) / Fix32.FromInt(15);
            Fix32 surroundY = (
                  (Fix32.FromMilli(-1050) / (Fix32.One + uTF * uTF))
                + (Fix32.FromMilli(720) / (Fix32.One + uFR * uFR))
                + (Fix32.FromMilli(-820) / (Fix32.One + uTB * uTB))
                + (Fix32.FromMilli(880) / (Fix32.One + uFL * uFL))
            ) * groupAmp * latBroad;

            // Component 2: Rising/steepening rogue wave wall + plunging whitewater bore
            Fix32 wSlope = fwd.Raw < 0
                ? Fix32.FromMilli(14500)
                : Fix32.FromMilli(9200) - Fix32.FromMilli(3600) * curl * (Fix32.One - slam * Fix32.FromMilli(650));
            Fix32 uCore = fwd / Fix32.Max(Fix32.FromMilli(3000), wSlope);
            Fix32 boreFade = Fix32.Clamp(remPhase / Fix32.FromMilli(160), Fix32.Zero, Fix32.One);
            Fix32 boreCenter = Fix32.FromInt(10) + slam * Fix32.FromInt(12);
            Fix32 uBore = (fwd - boreCenter) / Fix32.FromInt(9);
            Fix32 boreY = (maxH * Fix32.FromMilli(340) * slam * boreFade) / (Fix32.One + uBore * uBore);
            Fix32 coreY = curH * (Fix32.One / (Fix32.One + uCore * uCore * Fix32.FromMilli(1350))) * latCore + boreY * latBroad;

            // Component 3: Post-slam radiating ocean shockwave ripple across surrounding basin
            Fix32 slamRingY = Fix32.Zero;
            if (phasePerm > 580 && br.SlamPermille > 20)
            {
                Fix32 rRing = Fix32.FromInt(14) + (phase - Fix32.FromMilli(580)) * Fix32.FromInt(115);
                Fix32 dxr = (fwd - Fix32.FromInt(10)) / Fix32.FromInt(10);
                Fix32 dzr = side * Fix32.FromMilli(55);
                Fix32 rSlam = Fix32.Sqrt(dxr * dxr + dzr * dzr) * Fix32.FromInt(10);
                Fix32 uRing = (rSlam - rRing) / Fix32.FromMilli(8500);
                Fix32 uRingB = uRing + Fix32.FromMilli(1100);
                Fix32 ringAmp = maxH * Fix32.FromMilli(240) * slam * remPhase * Fix32.FromMilli(2500);
                slamRingY = ringAmp * (Fix32.One / (Fix32.One + uRing * uRing * Fix32.Two)
                                     - Fix32.FromMilli(450) / (Fix32.One + uRingB * uRingB * Fix32.FromMilli(1800)));
            }

            return (surroundY + coreY + slamRingY) * fwdFade * sideFade;
        }

        private static int EvalBreakingWallHeightMm(in BreakingWaveState br, Fix32 x, Fix32 z)
        {
            if (br.Active == 0 || br.CurrentHeightMm <= 1000 || br.WidthM.Raw <= 0) return 0;
            Fix32 dx = x - br.Pos.X;
            Fix32 dz = z - br.Pos.Z;
            Fix32 fwd = dx * br.Dir.X + dz * br.Dir.Z;
            if (fwd < Fix32.FromInt(-6) || fwd > Fix32.FromInt(14)) return 0;
            Fix32 side = -dx * br.Dir.Z + dz * br.Dir.X;
            Fix32 halfW = br.WidthM / 2;
            if (Fix32.Abs(side) >= halfW) return 0;
            int latPermille = (Fix32.Clamp(Fix32.One - Fix32.Abs(side) / halfW, Fix32.Zero, Fix32.One) * 1000).ToIntRound();
            return (br.CurrentHeightMm * latPermille) / 1000;
        }

        public int SampleBreakingWallOcclusionHeightMm(Fix32 x, Fix32 z)
        {
            int h0 = EvalBreakingWallHeightMm(in Breaker0, x, z);
            int h1 = EvalBreakingWallHeightMm(in Breaker1, x, z);
            return h0 >= h1 ? h0 : h1;
        }

        public Fix32 SampleDisturbanceHeightM(Fix32 x, Fix32 z)
        {
            Fix32 deltaY = Fix32.Zero;

            if (Waterspout.Active != 0 && Waterspout.CoreRadiusM.Raw > 0)
            {
                Fix32 dx = x - Waterspout.Pos.X;
                Fix32 dz = z - Waterspout.Pos.Z;
                if (Fix32.Abs(dx) < Fix32.FromInt(46) && Fix32.Abs(dz) < Fix32.FromInt(46))
                {
                    Fix32 r2 = dx * dx + dz * dz;
                    if (r2 < Fix32.FromInt(2116))
                    {
                        Fix32 r = Fix32.Sqrt(r2);
                        Fix32 u = r / Waterspout.CoreRadiusM;
                        Fix32 eyeDip = -Waterspout.EyeDepthM / (Fix32.One + u * u * Fix32.FromMilli(1800));
                        Fix32 w = u - Fix32.FromMilli(1150);
                        Fix32 wallRing = Waterspout.WallHeightM / (Fix32.One + w * w * Fix32.FromMilli(3200));

                        Fix32 theta = Fix32.Atan2(dz, dx);
                        Fix32 spPhase = r * Fix32.FromMilli(420) - theta * 3 - Waterspout.SpinAngleRad;
                        Fix32 um = u - Fix32.FromMilli(1500);
                        Fix32 spiral = (Fix32.FromMilli(2100) * Fix32.Sin(spPhase)) / (Fix32.One + um * um * Fix32.FromMilli(650));

                        Fix32 fade = Fix32.Clamp((Fix32.FromInt(46) - r) / Fix32.FromInt(10), Fix32.Zero, Fix32.One);
                        deltaY += (eyeDip + wallRing + spiral) * fade;
                    }
                }
            }

            if (SeaMonster.Active != 0)
            {
                if (SeaMonster.SurgeStrengthPermille > 0)
                {
                    Fix32 dx = x - SeaMonster.Pos.X;
                    Fix32 dz = z - SeaMonster.Pos.Z;
                    if (Fix32.Abs(dx) < Fix32.FromInt(62) && Fix32.Abs(dz) < Fix32.FromInt(62) && (dx * dx + dz * dz) < Fix32.FromInt(3844))
                    {
                        Fix32 cy = Fix32.Cos(SeaMonster.Yaw);
                        Fix32 sy = Fix32.Sin(SeaMonster.Yaw);
                        Fix32 fwd = dx * cy + dz * sy;
                        Fix32 side = -dx * sy + dz * cy;
                        Fix32 sf = Fix32.FromMilli(SeaMonster.SurgeStrengthPermille);

                        Fix32 bx = (fwd - Fix32.FromInt(12)) / Fix32.FromInt(11);
                        Fix32 bz = side / Fix32.FromInt(10);
                        Fix32 bow = Fix32.FromMilli(4800) / (Fix32.One + (bx * bx + bz * bz) * Fix32.FromMilli(1400));

                        Fix32 sx = (fwd + Fix32.FromInt(14)) / Fix32.FromInt(14);
                        Fix32 sz = side / Fix32.FromInt(11);
                        Fix32 stern = -Fix32.FromMilli(3800) / (Fix32.One + (sx * sx + sz * sz) * Fix32.FromMilli(1300));

                        Fix32 absSide = Fix32.Abs(side);
                        Fix32 armTarget = Fix32.FromMilli(5500) + Fix32.Max(Fix32.Zero, Fix32.FromInt(6) - fwd) * Fix32.FromMilli(450);
                        Fix32 ad = (absSide - armTarget) / Fix32.FromMilli(4200);
                        Fix32 fwdFade = Fix32.Clamp((fwd + Fix32.FromInt(50)) / Fix32.FromInt(18), Fix32.Zero, Fix32.One)
                                      * Fix32.Clamp((Fix32.FromInt(10) - fwd) / Fix32.FromInt(10), Fix32.Zero, Fix32.One);
                        Fix32 wake = (Fix32.FromMilli(2600) * fwdFade) / (Fix32.One + ad * ad * Fix32.FromMilli(2200));

                        deltaY += (bow + stern + wake) * sf;
                    }
                }

                deltaY += EvalTsunamiRingM(in SeaMonster.Ring0, x, z);
                deltaY += EvalTsunamiRingM(in SeaMonster.Ring1, x, z);
            }

            deltaY += EvalBreakingWaveRampM(in Breaker0, x, z);
            deltaY += EvalBreakingWaveRampM(in Breaker1, x, z);

            return Fix32.Clamp(deltaY, Fix32.FromMilli(-9500), Fix32.FromMilli(20000));
        }

        public void SampleWaterSurfaceMm(Fix32 x, Fix32 z, Fix32 simTimeSec, out int bedMm, out int waterSurfaceMm, out int waterDepthMm, out byte zone)
        {
            int cx = WorldToCellX(x);
            int cz = WorldToCellZ(z);
            int idx = cz * GridW + cx;
            bedMm = BedElevationMm[idx];
            zone = FloodZones[idx];

            OceanWaveSpectrum.SampleWave(x, z, simTimeSec, CurrentSeaState, out Fix32 waveY, out _, out _, out _, out _);
            int waveMm = (waveY * 1000).ToIntRound();

            if (zone == (byte)FloodZoneKind.Reservoir)
            {
                waterSurfaceMm = ReservoirLevelMm + (waveMm * 80) / 1000;
            }
            else if (zone == (byte)FloodZoneKind.DownstreamValley)
            {
                if (DamBreached == 0 && ValleyFloodLevelMm <= bedMm)
                {
                    waterSurfaceMm = ValleyFloodLevelMm;
                }
                else
                {
                    waterSurfaceMm = ValleyFloodLevelMm + (waveMm * 150) / 1000;
                }
            }
            else
            {
                int distMm = bedMm < 1500 ? (SampleDisturbanceHeightM(x, z) * 1000).ToIntRound() : 0;
                int stillDepth = Math.Max(0, SeaLevelMm - bedMm);
                int shoalScale = Math.Min(1000, Math.Max(140, (stillDepth * 1000) / 3500));
                if (bedMm >= 2200) shoalScale = 0; // High dry beach / pier unaffected by wave oscillation
                waterSurfaceMm = SeaLevelMm + ((waveMm + distMm) * shoalScale) / 1000;
            }

            waterDepthMm = Math.Max(0, waterSurfaceMm - bedMm);
        }
    }
}
