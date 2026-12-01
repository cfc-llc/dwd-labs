using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Dwd.SimCore
{
    public enum OceanUnitKind : byte
    {
        FastUsv = 0,
        MissileDestroyer = 1,
        GroundEffectCraft = 2,
        AmphibiousIfv = 3,
        MainBattleTank = 4,
        SuperHeavyTank = 5,
        BridgeEngineer = 6,
        SupplyTruck = 7,
        AircraftCarrier = 8,
        CarrierFighter = 9,
        PatrolGunboat = 10
    }

    public enum OceanMotionMode : byte
    {
        Grounded = 0,
        AmphibiousSurf = 1,
        SeaBuoyancy = 2,
        BridgeDeck = 3,
        CarrierDeckDocked = 4,
        CatapultLaunch = 5,
        AirborneFlight = 6,
        FloodedStalled = 7,
        Capsized = 8,
        WaveSlammed = 9
    }

    public enum OceanRenderEventType : byte
    {
        WaterSplash = 0,
        BridgeBuilt = 1,
        BridgeCollapsed = 2,
        DamBreach = 3,
        CatapultLaunch = 4,
        WaveSlam = 5,
        NavalGunFire = 6,
        WaveLosBlocked = 7,
        CapsizeAlert = 8,
        WaterspoutSurge = 9,
        MonsterBreach = 10,
        MonsterSlamTsunami = 11,
        RogueWaveBreak = 12
    }

    public struct OceanRenderEvent
    {
        public int Tick;
        public OceanRenderEventType Type;
        public int UnitId;
        public int TargetId;
        public FixVec2 FromPos;
        public FixVec2 ToPos;
        public int AltitudeMm;
    }

    public struct OceanUnitSpec
    {
        public OceanUnitKind Kind;
        public string NameCn;
        public int MassTons;
        public int HalfLengthMm;
        public int HalfWidthMm;
        public int DraftMm;
        public int AirDraftMm;
        public int RollDampPermille;
        public int CapsizeRollTenths;
        public int MaxWadingDepthMm;
        public Fix32 MaxSpeedMps;
        public byte IsShip;
        public byte IsAmphibious;
        public byte IsAircraft;
        public byte IsGroundEffect;
        public int CruiseAltMm;
        public Fix32 WeaponRangeM;
        public int ReloadTicks;
    }

    public static class OceanUnitSpecRegistry
    {
        public static OceanUnitSpec GetSpec(OceanUnitKind kind)
        {
            switch (kind)
            {
                case OceanUnitKind.FastUsv:
                    return new OceanUnitSpec
                    {
                        Kind = kind, NameCn = "高速无人侦察艇", MassTons = 4,
                        HalfLengthMm = 4200, HalfWidthMm = 1400, DraftMm = 600, AirDraftMm = 1600,
                        RollDampPermille = 1650, CapsizeRollTenths = 380, MaxWadingDepthMm = 0,
                        MaxSpeedMps = Fix32.FromInt(22), IsShip = 1,
                        WeaponRangeM = Fix32.FromInt(45), ReloadTicks = 12
                    };
                case OceanUnitKind.MissileDestroyer:
                    return new OceanUnitSpec
                    {
                        Kind = kind, NameCn = "导弹驱逐舰", MassTons = 3200,
                        HalfLengthMm = 16000, HalfWidthMm = 3800, DraftMm = 2600, AirDraftMm = 9000,
                        RollDampPermille = 320, CapsizeRollTenths = 680, MaxWadingDepthMm = 0,
                        MaxSpeedMps = Fix32.FromInt(12), IsShip = 1,
                        WeaponRangeM = Fix32.FromInt(92), ReloadTicks = 16
                    };
                case OceanUnitKind.GroundEffectCraft:
                    return new OceanUnitSpec
                    {
                        Kind = kind, NameCn = "掠海地效翼机", MassTons = 140,
                        HalfLengthMm = 10000, HalfWidthMm = 6500, DraftMm = 0, AirDraftMm = 5000,
                        RollDampPermille = 450, CapsizeRollTenths = 550, MaxWadingDepthMm = 0,
                        MaxSpeedMps = Fix32.FromInt(30), IsGroundEffect = 1, CruiseAltMm = 4200,
                        WeaponRangeM = Fix32.FromInt(65), ReloadTicks = 14
                    };
                case OceanUnitKind.AmphibiousIfv:
                    return new OceanUnitSpec
                    {
                        Kind = kind, NameCn = "两栖突击步战车", MassTons = 22,
                        HalfLengthMm = 3600, HalfWidthMm = 1550, DraftMm = 1100, AirDraftMm = 2200,
                        RollDampPermille = 620, CapsizeRollTenths = 540, MaxWadingDepthMm = 99999,
                        MaxSpeedMps = Fix32.FromInt(11), IsAmphibious = 1,
                        WeaponRangeM = Fix32.FromInt(48), ReloadTicks = 18
                    };
                case OceanUnitKind.MainBattleTank:
                    return new OceanUnitSpec
                    {
                        Kind = kind, NameCn = "常规主战坦克", MassTons = 46,
                        HalfLengthMm = 4100, HalfWidthMm = 1850, DraftMm = 0, AirDraftMm = 2500,
                        RollDampPermille = 500, CapsizeRollTenths = 600, MaxWadingDepthMm = 1350,
                        MaxSpeedMps = Fix32.FromInt(10),
                        WeaponRangeM = Fix32.FromInt(58), ReloadTicks = 20
                    };
                case OceanUnitKind.SuperHeavyTank:
                    return new OceanUnitSpec
                    {
                        Kind = kind, NameCn = "超重型实验坦克", MassTons = 68,
                        HalfLengthMm = 5200, HalfWidthMm = 2300, DraftMm = 0, AirDraftMm = 3000,
                        RollDampPermille = 400, CapsizeRollTenths = 650, MaxWadingDepthMm = 1400,
                        MaxSpeedMps = Fix32.FromInt(7),
                        WeaponRangeM = Fix32.FromInt(64), ReloadTicks = 28
                    };
                case OceanUnitKind.BridgeEngineer:
                    return new OceanUnitSpec
                    {
                        Kind = kind, NameCn = "工兵舟桥工程车", MassTons = 24,
                        HalfLengthMm = 4500, HalfWidthMm = 1650, DraftMm = 800, AirDraftMm = 2800,
                        RollDampPermille = 550, CapsizeRollTenths = 550, MaxWadingDepthMm = 1600,
                        MaxSpeedMps = Fix32.FromInt(10)
                    };
                case OceanUnitKind.SupplyTruck:
                    return new OceanUnitSpec
                    {
                        Kind = kind, NameCn = "陆地后勤卡车", MassTons = 12,
                        HalfLengthMm = 3800, HalfWidthMm = 1350, DraftMm = 0, AirDraftMm = 2800,
                        RollDampPermille = 650, CapsizeRollTenths = 450, MaxWadingDepthMm = 900,
                        MaxSpeedMps = Fix32.FromInt(12)
                    };
                case OceanUnitKind.AircraftCarrier:
                    return new OceanUnitSpec
                    {
                        Kind = kind, NameCn = "大型航空母舰", MassTons = 45000,
                        HalfLengthMm = 31000, HalfWidthMm = 9200, DraftMm = 6200, AirDraftMm = 18000,
                        RollDampPermille = 1150, CapsizeRollTenths = 720, MaxWadingDepthMm = 0,
                        MaxSpeedMps = Fix32.FromInt(7), IsShip = 1,
                        WeaponRangeM = Fix32.Zero, ReloadTicks = 0
                    };
                case OceanUnitKind.CarrierFighter:
                    return new OceanUnitSpec
                    {
                        Kind = kind, NameCn = "舰载战斗机", MassTons = 18,
                        HalfLengthMm = 5400, HalfWidthMm = 4200, DraftMm = 0, AirDraftMm = 3200,
                        RollDampPermille = 300, CapsizeRollTenths = 900, MaxWadingDepthMm = 0,
                        MaxSpeedMps = Fix32.FromInt(36), IsAircraft = 1, CruiseAltMm = 22000
                    };
                default: // PatrolGunboat
                    return new OceanUnitSpec
                    {
                        Kind = OceanUnitKind.PatrolGunboat, NameCn = "近海导弹巡逻艇", MassTons = 85,
                        HalfLengthMm = 7000, HalfWidthMm = 2100, DraftMm = 1200, AirDraftMm = 3200,
                        RollDampPermille = 450, CapsizeRollTenths = 560, MaxWadingDepthMm = 0,
                        MaxSpeedMps = Fix32.FromInt(15), IsShip = 1,
                        WeaponRangeM = Fix32.FromInt(64), ReloadTicks = 14
                    };
            }
        }
    }

    public struct OceanUnit
    {
        public int Id;
        public Team Team;
        public OceanUnitKind Kind;
        public string Label;

        public FixVec2 Pos;
        public FixVec2 Vel;
        public Fix32 Yaw;
        public int AltitudeMm;
        public int VerticalVelMmPerSec;
        public int PitchDegTenths;
        public int RollDegTenths;
        public OceanMotionMode MotionMode;
        public int LocalWaterDepthMm;
        public int OnBridgeId;

        public byte Alive;
        public int HullHp;
        public int ShotsFired;
        public int ShotsHit;
        public int WaveLosBlockedCount;
        public int ReloadTicks;

        public byte HasMoveGoal;
        public FixVec2 MoveGoal;
        public FixVec2 NextWaypoint;
        public byte HasWaypoint;
        public int PathRebuildStamp;
        public int TargetUnitId;

        // Carrier & Fighter & Engineer specific bindings
        public int HostUnitId;
        public Fix32 DeckLocalX;
        public Fix32 DeckLocalZ;
        public byte LaunchRequested;
        public int LaunchProgressPermille;
        public int DeployBridgeId;
        public byte ReroutedFromFlood;
        public string LastCausalReason;
    }

    /// <summary>
    /// Pure deterministic, headless C# 9.0 Stage 12 physics simulation covering:
    /// Gerstner sea waves, 4-point hydrostatic heave/pitch/roll & capsize, ekranoplan wave slam,
    /// wave-crest LoS occlusion, amphibious beaching vs tank flood limit,
    /// 2.5D layered bridge passability + MLC overload collapse, dam breach flood + BFS reroute,
    /// and dynamic rolling carrier deck catapult launch.
    /// Zero UnityEngine references; zero float/double simulation state.
    /// </summary>
    public sealed class OceanWorld
    {
        public const int MaxUnits = 256;
        public const int CausalHistoryCap = 8;

        public readonly CoastalTerrainField Terrain;
        public readonly Fix32 TickDt = Fix32.FromRatio(1, 20); // 20 Hz
        public int CurrentTick;
        public Fix32 SimTimeSec;
        public ulong LastStateHash;

        public readonly OceanUnit[] Units = new OceanUnit[MaxUnits];
        public int UnitCount;

        public int DamBreachAtTick = -1;
        public int MaxRollObsTenths;
        public byte AutoSpawnTyphoonBreakers;

        private readonly List<OceanRenderEvent> renderEvents = new List<OceanRenderEvent>(128);
        private readonly string[,] causalHistory = new string[MaxUnits, CausalHistoryCap];
        private readonly int[] causalCounts = new int[MaxUnits];

        // Reusable integer BFS scratch buffers (zero allocation during stepping)
        private readonly int[] bfsQueue = new int[CoastalTerrainField.GridW * CoastalTerrainField.GridH];
        private readonly int[] bfsParent = new int[CoastalTerrainField.GridW * CoastalTerrainField.GridH];
        private readonly byte[] bfsVisited = new byte[CoastalTerrainField.GridW * CoastalTerrainField.GridH];

        public OceanWorld(CoastalTerrainField terrain)
        {
            Terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        }

        public int SpawnUnit(Team team, OceanUnitKind kind, string label, FixVec2 pos, Fix32 yaw)
        {
            if (UnitCount >= MaxUnits) return -1;
            int id = UnitCount++;
            OceanUnitSpec spec = OceanUnitSpecRegistry.GetSpec(kind);
            Terrain.SampleWaterSurfaceMm(pos.X, pos.Z, SimTimeSec, out int bedMm, out int waterSurfMm, out int waterDepthMm, out _);

            OceanMotionMode initMode = OceanMotionMode.Grounded;
            int initAltMm = bedMm;
            if (spec.IsGroundEffect != 0)
            {
                initMode = OceanMotionMode.AirborneFlight;
                initAltMm = spec.CruiseAltMm;
            }
            else if (spec.IsShip != 0 || (spec.IsAmphibious != 0 && waterDepthMm >= 900))
            {
                initMode = OceanMotionMode.SeaBuoyancy;
                initAltMm = waterSurfMm;
            }

            Units[id] = new OceanUnit
            {
                Id = id,
                Team = team,
                Kind = kind,
                Label = label ?? spec.NameCn,
                Pos = pos,
                Vel = FixVec2.Zero,
                Yaw = yaw,
                AltitudeMm = initAltMm,
                MotionMode = initMode,
                LocalWaterDepthMm = waterDepthMm,
                OnBridgeId = -1,
                Alive = 1,
                HullHp = 1000,
                TargetUnitId = -1,
                HostUnitId = -1,
                DeployBridgeId = -1,
                PathRebuildStamp = -1,
                LastCausalReason = "就绪"
            };
            return id;
        }

        public int SpawnDockedFighter(Team team, int carrierId, string label, Fix32 localX, Fix32 localZ)
        {
            ref readonly var carrier = ref Units[carrierId];
            int id = SpawnUnit(team, OceanUnitKind.CarrierFighter, label, carrier.Pos, carrier.Yaw);
            if (id < 0) return -1;
            Units[id].HostUnitId = carrierId;
            Units[id].DeckLocalX = localX;
            Units[id].DeckLocalZ = localZ;
            Units[id].MotionMode = OceanMotionMode.CarrierDeckDocked;
            Units[id].AltitudeMm = carrier.AltitudeMm + 7500;
            return id;
        }

        public void SetMoveGoal(int id, FixVec2 goal)
        {
            if (id < 0 || id >= UnitCount) return;
            Units[id].HasMoveGoal = 1;
            Units[id].MoveGoal = goal;
            Units[id].HasWaypoint = 0;
            Units[id].PathRebuildStamp = -1;
        }

        public void SetTargetUnit(int id, int targetId)
        {
            if (id < 0 || id >= UnitCount) return;
            Units[id].TargetUnitId = targetId;
        }

        public void RequestCarrierLaunch(int fighterId)
        {
            if (fighterId < 0 || fighterId >= UnitCount) return;
            Units[fighterId].LaunchRequested = 1;
        }

        public void SpawnWaterspout(FixVec2 pos, FixVec2 vel)
        {
            Terrain.Waterspout = new WaterspoutState
            {
                Active = 1,
                Pos = pos,
                Vel = vel,
                CoreRadiusM = Fix32.FromInt(12),
                WallHeightM = Fix32.FromMilli(7200),
                EyeDepthM = Fix32.FromMilli(5500),
                SpinAngleRad = Fix32.Zero
            };
        }

        public void ClearWaterspout() => Terrain.Waterspout.Active = 0;

        public void SpawnSeaMonster(FixVec2 pos, Fix32 yaw, SeaMonsterPhase initPhase = SeaMonsterPhase.SurfaceSurge, int initTimer = 35)
        {
            Terrain.SeaMonster = new SeaMonsterState
            {
                Active = 1,
                Phase = initPhase,
                PhaseTimerTicks = initTimer,
                Pos = pos,
                Vel = new FixVec2(Fix32.Cos(yaw) * 11, Fix32.Sin(yaw) * 11),
                Yaw = yaw,
                AltitudeMm = 1400,
                PitchDegTenths = 0,
                SurgeStrengthPermille = 1000
            };
        }

        public void ClearSeaMonster() => Terrain.SeaMonster.Active = 0;

        public void TriggerMonsterBreach()
        {
            if (Terrain.SeaMonster.Active == 0)
                SpawnSeaMonster(FixVec2.FromInts(-42, -10), Fix32.FromMilli(250));
            Terrain.SeaMonster.Phase = SeaMonsterPhase.BreachLeap;
            Terrain.SeaMonster.PhaseTimerTicks = 0;
            Terrain.SeaMonster.SurgeStrengthPermille = 1000;
            renderEvents.Add(new OceanRenderEvent
            {
                Tick = CurrentTick,
                Type = OceanRenderEventType.MonsterBreach,
                UnitId = -1,
                FromPos = Terrain.SeaMonster.Pos,
                AltitudeMm = 4000
            });
        }

        public void SpawnBreakingWave(FixVec2 pos, FixVec2 dir, Fix32 widthM, Fix32 maxHeightM, int startAgeTicks = 0, int maxAgeTicks = 180)
        {
            Fix32 dLen = dir.Length();
            FixVec2 nDir = dLen.Raw > 10 ? dir / dLen : new FixVec2(Fix32.One, Fix32.Zero);
            var nb = new BreakingWaveState
            {
                Active = 1,
                Pos = pos,
                Dir = nDir,
                SpeedMps = Fix32.FromMilli(8400),
                WidthM = widthM,
                MaxHeightM = maxHeightM,
                AgeTicks = startAgeTicks,
                MaxAgeTicks = Math.Max(40, maxAgeTicks)
            };
            ComputeBreakingWaveProfile(ref nb);
            if (Terrain.Breaker0.Active == 0) Terrain.Breaker0 = nb;
            else if (Terrain.Breaker1.Active == 0) Terrain.Breaker1 = nb;
            else if (Terrain.Breaker0.AgeTicks >= Terrain.Breaker1.AgeTicks) Terrain.Breaker0 = nb;
            else Terrain.Breaker1 = nb;
        }

        public void ClearBreakingWaves()
        {
            Terrain.Breaker0.Active = 0;
            Terrain.Breaker1.Active = 0;
        }

        private static int Smooth01Permille(int tPermille)
        {
            int t = Math.Max(0, Math.Min(1000, tPermille));
            long num = (long)t * t * (3000 - 2 * t);
            return (int)(num / 1000000L);
        }

        private static void ComputeBreakingWaveProfile(ref BreakingWaveState br)
        {
            int maxMm = (br.MaxHeightM * 1000).ToIntRound();
            int phasePermille = Math.Max(0, Math.Min(1000, (br.AgeTicks * 1000) / Math.Max(1, br.MaxAgeTicks)));
            if (phasePermille < 280)
            {
                int s = Smooth01Permille((phasePermille * 1000) / 280);
                br.CurrentHeightMm = (int)(((long)maxMm * s) / 1000L);
                br.CurlPermille = (s * 260) / 1000;
                br.SlamPermille = 0;
            }
            else if (phasePermille < 620)
            {
                int s = Smooth01Permille(((phasePermille - 280) * 1000) / 340);
                br.CurrentHeightMm = maxMm;
                br.CurlPermille = 260 + (s * 740) / 1000;
                br.SlamPermille = phasePermille > 560
                    ? (Smooth01Permille(((phasePermille - 560) * 1000) / 60) * 220) / 1000
                    : 0;
            }
            else if (phasePermille < 800)
            {
                int s = Smooth01Permille(((phasePermille - 620) * 1000) / 180);
                br.CurrentHeightMm = (int)(((long)maxMm * (1000 - (s * 620) / 1000)) / 1000L);
                br.CurlPermille = 1000 - (s * 200) / 1000;
                br.SlamPermille = 220 + (s * 780) / 1000;
            }
            else
            {
                int s = Smooth01Permille(((phasePermille - 800) * 1000) / 200);
                int hFrac = (380 * (1000 - s)) / 1000;
                br.CurrentHeightMm = (int)(((long)maxMm * hFrac) / 1000L);
                br.CurlPermille = (800 * (1000 - s)) / 1000;
                br.SlamPermille = 1000 - (s * 950) / 1000;
            }
        }

        public void TriggerDamBreach()
        {
            if (Terrain.DamBreached != 0) return;
            Terrain.DamBreached = 1;
            // Lower DamWall cells at X in [14, 18], Z in [-10, 10] to spill reservoir into valley
            Terrain.PaintRect(Fix32.FromInt(13), Fix32.FromInt(-12), Fix32.FromInt(19), Fix32.FromInt(12),
                600, CoastalCellKind.RiverChannel, FloodZoneKind.DownstreamValley);
            Terrain.RebuildPassabilityIncremental(Fix32.FromInt(10), Fix32.FromInt(88), Fix32.FromInt(-24), Fix32.FromInt(24));
            renderEvents.Add(new OceanRenderEvent
            {
                Tick = CurrentTick,
                Type = OceanRenderEventType.DamBreach,
                UnitId = -1,
                FromPos = FixVec2.FromInts(16, 0),
                AltitudeMm = 5000
            });
        }

        public void PushCausalLog(int id, string reason)
        {
            if (id < 0 || id >= UnitCount || string.IsNullOrEmpty(reason)) return;
            string line = $"[{CurrentTick * 0.05f:0.0}s] {reason}";
            int cnt = causalCounts[id];
            if (cnt > 0 && causalHistory[id, cnt - 1] == line) return;
            if (cnt < CausalHistoryCap)
            {
                causalHistory[id, cnt] = line;
                causalCounts[id] = cnt + 1;
            }
            else
            {
                for (int k = 1; k < CausalHistoryCap; k++)
                    causalHistory[id, k - 1] = causalHistory[id, k];
                causalHistory[id, CausalHistoryCap - 1] = line;
            }
            Units[id].LastCausalReason = reason;
        }

        public int GetCausalLogCount(int id) => (id >= 0 && id < UnitCount) ? causalCounts[id] : 0;
        public string GetCausalLogAt(int id, int idx) => causalHistory[id, idx] ?? string.Empty;

        public void DrainRenderEvents(List<OceanRenderEvent> dst)
        {
            dst.Clear();
            dst.AddRange(renderEvents);
            renderEvents.Clear();
        }

        public void Step()
        {
            CurrentTick++;
            SimTimeSec += TickDt;

            StepWaveAndDamFloodPass();
            StepHydrostaticsAndSeakeepingPass();
            StepBridgeAndEngineerPass();
            StepCarrierDeckAndFlightPass();
            StepCombatAndWaveLosPass();
            StepLayeredNavigationAndMovePass();

            LastStateHash = ComputeStateHash();
        }

        // Pass 1: Dam breach flood expansion, waterspout & sea-monster disturbance updates
        private void StepWaveAndDamFloodPass()
        {
            if (DamBreachAtTick >= 0 && CurrentTick == DamBreachAtTick && Terrain.DamBreached == 0)
                TriggerDamBreach();

            if (Terrain.DamBreached != 0 && Terrain.ValleyFloodLevelMm < Terrain.ValleyFloodTargetMm)
            {
                int prevLvl = Terrain.ValleyFloodLevelMm;
                Terrain.ValleyFloodLevelMm = Math.Min(Terrain.ValleyFloodTargetMm, Terrain.ValleyFloodLevelMm + 110);
                // Re-evaluate valley passability whenever water rises across ford threshold (~2000mm)
                if ((prevLvl < 2100 && Terrain.ValleyFloodLevelMm >= 2100) || (Terrain.ValleyFloodLevelMm == Terrain.ValleyFloodTargetMm && prevLvl < Terrain.ValleyFloodTargetMm))
                {
                    Terrain.RebuildPassabilityIncremental(Fix32.FromInt(12), Fix32.FromInt(90), Fix32.FromInt(-54), Fix32.FromInt(24));
                }
            }

            StepDisturbancesPass();
        }

        private static void AdvanceTsunamiRing(ref TsunamiRingState ring)
        {
            if (ring.Active == 0) return;
            ring.RadiusM += Fix32.FromMilli(800); // 16 m/s propagation speed
            Fix32 atten = Fix32.Clamp(Fix32.One - ring.RadiusM / Fix32.FromInt(92), Fix32.Zero, Fix32.One);
            ring.AmpM = Fix32.FromMilli(7500) * atten;
            if (ring.RadiusM >= Fix32.FromInt(90) || ring.AmpM.Raw <= 100)
                ring.Active = 0;
        }

        private void SpawnTsunamiRing(FixVec2 center, Fix32 startRadiusM, Fix32 ampM, Fix32 widthM)
        {
            var nr = new TsunamiRingState { Active = 1, Center = center, RadiusM = startRadiusM, AmpM = ampM, WidthM = widthM };
            if (Terrain.SeaMonster.Ring0.Active == 0) Terrain.SeaMonster.Ring0 = nr;
            else if (Terrain.SeaMonster.Ring1.Active == 0) Terrain.SeaMonster.Ring1 = nr;
            else if (Terrain.SeaMonster.Ring0.RadiusM >= Terrain.SeaMonster.Ring1.RadiusM) Terrain.SeaMonster.Ring0 = nr;
            else Terrain.SeaMonster.Ring1 = nr;
        }

        private void StepDisturbancesPass()
        {
            if (Terrain.Waterspout.Active != 0)
            {
                ref var ws = ref Terrain.Waterspout;
                ws.Pos += ws.Vel * TickDt;
                if (ws.Pos.X < Fix32.FromInt(-78)) { ws.Pos = new FixVec2(Fix32.FromInt(-78), ws.Pos.Z); ws.Vel = new FixVec2(-ws.Vel.X, ws.Vel.Z); }
                else if (ws.Pos.X > Fix32.FromInt(-20)) { ws.Pos = new FixVec2(Fix32.FromInt(-20), ws.Pos.Z); ws.Vel = new FixVec2(-ws.Vel.X, ws.Vel.Z); }
                if (ws.Pos.Z < Fix32.FromInt(-36)) { ws.Pos = new FixVec2(ws.Pos.X, Fix32.FromInt(-36)); ws.Vel = new FixVec2(ws.Vel.X, -ws.Vel.Z); }
                else if (ws.Pos.Z > Fix32.FromInt(36)) { ws.Pos = new FixVec2(ws.Pos.X, Fix32.FromInt(36)); ws.Vel = new FixVec2(ws.Vel.X, -ws.Vel.Z); }
                ws.SpinAngleRad += Fix32.FromMilli(160);
                if (ws.SpinAngleRad > Fix32.TwoPi) ws.SpinAngleRad -= Fix32.TwoPi;
            }

            if (Terrain.SeaMonster.Active != 0)
            {
                ref var m = ref Terrain.SeaMonster;
                AdvanceTsunamiRing(ref m.Ring0);
                AdvanceTsunamiRing(ref m.Ring1);

                m.PhaseTimerTicks++;
                switch (m.Phase)
                {
                    case SeaMonsterPhase.SurfaceSurge:
                    {
                        m.Yaw = Fix32.NormalizeAngle(m.Yaw + Fix32.FromMilli(12));
                        FixVec2 fwd = new FixVec2(Fix32.Cos(m.Yaw), Fix32.Sin(m.Yaw));
                        m.Vel = fwd * 11;
                        m.Pos += m.Vel * TickDt;
                        ClampOpenSeaPatrol(ref m.Pos, ref m.Yaw);
                        m.AltitudeMm = 1400 + (Fix32.Sin(SimTimeSec * 4) * 500).ToIntRound();
                        m.PitchDegTenths = (Fix32.Sin(SimTimeSec * 4) * 60).ToIntRound();
                        m.SurgeStrengthPermille = 1000;
                        if (m.PhaseTimerTicks >= 48)
                        {
                            m.Phase = SeaMonsterPhase.BreachLeap;
                            m.PhaseTimerTicks = 0;
                            renderEvents.Add(new OceanRenderEvent
                            {
                                Tick = CurrentTick,
                                Type = OceanRenderEventType.MonsterBreach,
                                UnitId = -1,
                                FromPos = m.Pos,
                                AltitudeMm = 4000
                            });
                        }
                        break;
                    }
                    case SeaMonsterPhase.BreachLeap:
                    {
                        FixVec2 fwd = new FixVec2(Fix32.Cos(m.Yaw), Fix32.Sin(m.Yaw));
                        m.Vel = fwd * 14;
                        m.Pos += m.Vel * TickDt;
                        ClampOpenSeaPatrol(ref m.Pos, ref m.Yaw);
                        // Parabolic breach trajectory over 28 ticks: 4 * t * (1 - t) * 19500mm peak
                        int p = m.PhaseTimerTicks;
                        int num = 4 * p * (28 - p);
                        m.AltitudeMm = 1000 + (num * 18200) / (28 * 28);
                        m.PitchDegTenths = ((14 - p) * 460) / 14;
                        m.SurgeStrengthPermille = 950;
                        if (p >= 28)
                        {
                            m.Phase = SeaMonsterPhase.SlamImpact;
                            m.PhaseTimerTicks = 0;
                            m.AltitudeMm = -2000;
                            SpawnTsunamiRing(m.Pos, Fix32.FromInt(6), Fix32.FromMilli(7500), Fix32.FromMilli(7500));
                            // Giant slam also kicks up a 16.5m curling rogue wave wall toward the central fleet!
                            SpawnBreakingWave(m.Pos + new FixVec2(Fix32.FromInt(4), Fix32.FromInt(4)),
                                new FixVec2(Fix32.FromMilli(600), Fix32.FromMilli(800)),
                                Fix32.FromInt(64), Fix32.FromMilli(16500), startAgeTicks: 0, maxAgeTicks: 185);
                            renderEvents.Add(new OceanRenderEvent
                            {
                                Tick = CurrentTick,
                                Type = OceanRenderEventType.MonsterSlamTsunami,
                                UnitId = -1,
                                FromPos = m.Pos,
                                AltitudeMm = 3000
                            });
                        }
                        break;
                    }
                    case SeaMonsterPhase.SlamImpact:
                    {
                        m.Vel = FixVec2.Zero;
                        m.AltitudeMm = -4200;
                        m.PitchDegTenths = -280;
                        m.SurgeStrengthPermille = 1000 - (m.PhaseTimerTicks * 25);
                        if (m.PhaseTimerTicks >= 16)
                        {
                            m.Phase = SeaMonsterPhase.SubmergePatrol;
                            m.PhaseTimerTicks = 0;
                        }
                        break;
                    }
                    default: // SubmergePatrol
                    {
                        m.Yaw = Fix32.NormalizeAngle(m.Yaw + Fix32.FromMilli(22));
                        FixVec2 fwd = new FixVec2(Fix32.Cos(m.Yaw), Fix32.Sin(m.Yaw));
                        m.Vel = fwd * 9;
                        m.Pos += m.Vel * TickDt;
                        ClampOpenSeaPatrol(ref m.Pos, ref m.Yaw);
                        m.AltitudeMm = -2200;
                        m.PitchDegTenths = 0;
                        m.SurgeStrengthPermille = 550;
                        if (m.PhaseTimerTicks >= 22)
                        {
                            m.Phase = SeaMonsterPhase.SurfaceSurge;
                            m.PhaseTimerTicks = 0;
                        }
                        break;
                    }
                }
            }

            AdvanceBreakingWave(ref Terrain.Breaker0);
            AdvanceBreakingWave(ref Terrain.Breaker1);
            if (AutoSpawnTyphoonBreakers != 0 && Terrain.CurrentSeaState == SeaState.Typhoon12 &&
                Terrain.Breaker0.Active == 0 && Terrain.Breaker1.Active == 0)
            {
                SpawnBreakingWave(FixVec2.FromInts(-68, -4), new FixVec2(Fix32.One, Fix32.Zero),
                    Fix32.FromInt(74), Fix32.FromMilli(17500), startAgeTicks: 0, maxAgeTicks: 220);
            }
        }

        private void AdvanceBreakingWave(ref BreakingWaveState br)
        {
            if (br.Active == 0) return;
            br.AgeTicks++;
            if (br.AgeTicks >= br.MaxAgeTicks)
            {
                br.Active = 0;
                return;
            }
            br.Pos += br.Dir * (br.SpeedMps * TickDt);
            int prevSlam = br.SlamPermille;
            ComputeBreakingWaveProfile(ref br);
            if (prevSlam < 500 && br.SlamPermille >= 500)
            {
                renderEvents.Add(new OceanRenderEvent
                {
                    Tick = CurrentTick,
                    Type = OceanRenderEventType.RogueWaveBreak,
                    UnitId = -1,
                    FromPos = br.Pos + br.Dir * Fix32.FromInt(12),
                    AltitudeMm = (br.MaxHeightM * 600).ToIntRound()
                });
            }
        }

        private static void ClampOpenSeaPatrol(ref FixVec2 pos, ref Fix32 yaw)
        {
            bool turned = false;
            Fix32 x = pos.X;
            Fix32 z = pos.Z;
            if (x < Fix32.FromInt(-74)) { x = Fix32.FromInt(-74); turned = true; }
            else if (x > Fix32.FromInt(-18)) { x = Fix32.FromInt(-18); turned = true; }
            if (z < Fix32.FromInt(-34)) { z = Fix32.FromInt(-34); turned = true; }
            else if (z > Fix32.FromInt(34)) { z = Fix32.FromInt(34); turned = true; }
            pos = new FixVec2(x, z);
            if (turned) yaw = Fix32.Atan2(-z, Fix32.FromInt(-46) - x);
        }

        // Pass 2: 4-Point Hydrostatic Buoyancy (Heave / Pitch / Roll), Capsize & Ground-Effect Wave Slam
        private void StepHydrostaticsAndSeakeepingPass()
        {
            for (int i = 0; i < UnitCount; i++)
            {
                ref OceanUnit u = ref Units[i];
                if (u.Alive == 0) continue;
                if (u.MotionMode == OceanMotionMode.CarrierDeckDocked || u.MotionMode == OceanMotionMode.CatapultLaunch)
                    continue;

                OceanUnitSpec spec = OceanUnitSpecRegistry.GetSpec(u.Kind);
                Terrain.SampleWaterSurfaceMm(u.Pos.X, u.Pos.Z, SimTimeSec, out int bedMm, out int waterSurfMm, out int waterDepthMm, out _);
                u.LocalWaterDepthMm = waterDepthMm;

                if (spec.IsGroundEffect != 0)
                {
                    if (u.MotionMode == OceanMotionMode.WaveSlammed)
                    {
                        u.AltitudeMm = Math.Max(waterSurfMm, u.AltitudeMm - 180);
                        u.RollDegTenths = Math.Min(420, u.RollDegTenths + 25);
                        continue;
                    }
                    // Ekranoplan cruises at 4.2m above mean sea level; typhoon 5.8m crest impacts wing!
                    u.AltitudeMm = spec.CruiseAltMm;
                    if (waterSurfMm > u.AltitudeMm - 400)
                    {
                        u.MotionMode = OceanMotionMode.WaveSlammed;
                        u.RollDegTenths = 320;
                        u.PitchDegTenths = -210;
                        u.HullHp = Math.Max(0, u.HullHp - 420);
                        PushCausalLog(u.Id, $"海浪峰值 {waterSurfMm / 1000.0:0.0}m 拍击掠海机翼({u.AltitudeMm / 1000.0:0.0}m) -> 迫降失稳");
                        renderEvents.Add(new OceanRenderEvent
                        {
                            Tick = CurrentTick,
                            Type = OceanRenderEventType.WaveSlam,
                            UnitId = u.Id,
                            FromPos = u.Pos,
                            AltitudeMm = waterSurfMm
                        });
                    }
                    else
                    {
                        OceanWaveSpectrum.SampleWave(u.Pos.X, u.Pos.Z, SimTimeSec, Terrain.CurrentSeaState, out _, out Fix32 sx, out Fix32 sz, out _, out _);
                        u.RollDegTenths = (sz * 40).ToIntRound();
                        u.PitchDegTenths = (sx * 40).ToIntRound();
                    }
                    continue;
                }

                if (spec.IsAircraft != 0)
                {
                    if (u.MotionMode == OceanMotionMode.AirborneFlight)
                    {
                        if (u.AltitudeMm < spec.CruiseAltMm)
                            u.AltitudeMm = Math.Min(spec.CruiseAltMm, u.AltitudeMm + 650);
                        u.PitchDegTenths = u.AltitudeMm < spec.CruiseAltMm ? -140 : 0;
                        u.RollDegTenths = 0;
                    }
                    continue;
                }

                if (u.MotionMode == OceanMotionMode.Capsized)
                {
                    u.AltitudeMm = waterSurfMm - 400;
                    u.RollDegTenths = u.RollDegTenths >= 0 ? 1150 : -1150;
                    u.Vel = FixVec2.Zero;
                    continue;
                }

                if (u.MotionMode == OceanMotionMode.FloodedStalled)
                {
                    u.AltitudeMm = Math.Max(bedMm, waterSurfMm - waterDepthMm);
                    u.Vel = FixVec2.Zero;
                    continue;
                }

                bool floats = spec.IsShip != 0 || (spec.IsAmphibious != 0 && waterDepthMm >= 950 && u.OnBridgeId < 0);
                if (floats)
                {
                    // Evaluate 4 hull probes along unit forward & right vectors
                    Fix32 cosY = Fix32.Cos(u.Yaw);
                    Fix32 sinY = Fix32.Sin(u.Yaw);
                    Fix32 hl = Fix32.FromRatio(spec.HalfLengthMm, 1000);
                    Fix32 hw = Fix32.FromRatio(spec.HalfWidthMm, 1000);

                    FixVec2 bow = new FixVec2(u.Pos.X + cosY * hl, u.Pos.Z + sinY * hl);
                    FixVec2 stern = new FixVec2(u.Pos.X - cosY * hl, u.Pos.Z - sinY * hl);
                    FixVec2 port = new FixVec2(u.Pos.X - sinY * hw, u.Pos.Z + cosY * hw);
                    FixVec2 stbd = new FixVec2(u.Pos.X + sinY * hw, u.Pos.Z - cosY * hw);

                    Terrain.SampleWaterSurfaceMm(bow.X, bow.Z, SimTimeSec, out _, out int hBow, out _, out _);
                    Terrain.SampleWaterSurfaceMm(stern.X, stern.Z, SimTimeSec, out _, out int hStern, out _, out _);
                    Terrain.SampleWaterSurfaceMm(port.X, port.Z, SimTimeSec, out _, out int hPort, out _, out _);
                    Terrain.SampleWaterSurfaceMm(stbd.X, stbd.Z, SimTimeSec, out _, out int hStbd, out _, out _);

                    int meanH = (hBow + hStern + hPort + hStbd) / 4;
                    u.AltitudeMm = Math.Max(bedMm + 200, meanH);

                    // Approximate angle in tenths of degrees: atan(dH / Span) * 573
                    long pitchRaw = ((long)(hBow - hStern) * 573L) / Math.Max(1000, spec.HalfLengthMm * 2);
                    long rollRaw = ((long)(hPort - hStbd) * 573L) / Math.Max(1000, spec.HalfWidthMm * 2);

                    int dampedPitch = (int)((pitchRaw * spec.RollDampPermille) / 1000L);
                    int dampedRoll = (int)((rollRaw * spec.RollDampPermille) / 1000L);

                    // Smooth toward target hydrostatic attitude
                    u.PitchDegTenths += ((dampedPitch - u.PitchDegTenths) * 450) / 1000;
                    u.RollDegTenths += ((dampedRoll - u.RollDegTenths) * 450) / 1000;

                    // Emergent Waterspout eyewall suction/swirl & Monster Tsunami shockwave on floating hulls
                    int resistPermille = 100000 / (100 + spec.MassTons);
                    if (Terrain.Waterspout.Active != 0)
                    {
                        FixVec2 off = u.Pos - Terrain.Waterspout.Pos;
                        if (Fix32.Abs(off.X) < Fix32.FromInt(34) && Fix32.Abs(off.Z) < Fix32.FromInt(34))
                        {
                            Fix32 dSq = off.X * off.X + off.Z * off.Z;
                            if (dSq > Fix32.One && dSq < Fix32.FromInt(1156))
                            {
                                Fix32 d = Fix32.Sqrt(dSq);
                                Fix32 prox = Fix32.Clamp((Fix32.FromInt(34) - d) / Fix32.FromInt(24), Fix32.Zero, Fix32.One);
                                int rollTorque = ((prox * 520).ToIntRound() * resistPermille) / 1000;
                                u.RollDegTenths += (u.RollDegTenths >= 0 ? rollTorque : -rollTorque);
                                FixVec2 rad = off / d;
                                FixVec2 tan = new FixVec2(-rad.Z, rad.X);
                                Fix32 swirlSpd = (prox * Fix32.FromInt(11) * resistPermille) / 1000;
                                FixVec2 pushed = u.Pos + (tan * swirlSpd - rad * ((swirlSpd * 300) / 1000)) * TickDt;
                                u.Pos = new FixVec2(Fix32.Clamp(pushed.X, Fix32.FromInt(-88), Fix32.FromInt(-12)),
                                                    Fix32.Clamp(pushed.Z, Fix32.FromInt(-54), Fix32.FromInt(54)));
                                if (rollTorque >= 45)
                                    PushCausalLog(u.Id, "卷入海龙卷眼墙强涡流，船体剧烈横摇与偏移");
                            }
                        }
                    }

                    ApplyTsunamiRingImpulse(ref u, in Terrain.SeaMonster.Ring0, resistPermille);
                    ApplyTsunamiRingImpulse(ref u, in Terrain.SeaMonster.Ring1, resistPermille);
                    ApplyBreakingWaveImpact(ref u, in spec, in Terrain.Breaker0, resistPermille);
                    ApplyBreakingWaveImpact(ref u, in spec, in Terrain.Breaker1, resistPermille);

                    int absRoll = Math.Abs(u.RollDegTenths);
                    if (absRoll > MaxRollObsTenths) MaxRollObsTenths = absRoll;

                    if (spec.IsAmphibious != 0 && waterDepthMm < 1400)
                        u.MotionMode = OceanMotionMode.AmphibiousSurf;
                    else
                        u.MotionMode = OceanMotionMode.SeaBuoyancy;

                    if (spec.CapsizeRollTenths > 0 && absRoll >= spec.CapsizeRollTenths)
                    {
                        u.MotionMode = OceanMotionMode.Capsized;
                        u.Vel = FixVec2.Zero;
                        u.HullHp = Math.Max(0, u.HullHp - 650);
                        PushCausalLog(u.Id, $"横摇 {absRoll / 10.0:0.0}° 超过稳度极限({spec.CapsizeRollTenths / 10.0:0.0}°) -> 倾覆");
                        renderEvents.Add(new OceanRenderEvent
                        {
                            Tick = CurrentTick,
                            Type = OceanRenderEventType.CapsizeAlert,
                            UnitId = u.Id,
                            FromPos = u.Pos,
                            AltitudeMm = u.AltitudeMm
                        });
                    }
                }
                else if (spec.IsAmphibious != 0 && u.OnBridgeId < 0)
                {
                    u.AltitudeMm = bedMm;
                    u.PitchDegTenths = 0;
                    u.RollDegTenths = 0;
                    u.MotionMode = waterDepthMm > 50 ? OceanMotionMode.AmphibiousSurf : OceanMotionMode.Grounded;
                }
            }
        }

        private void ApplyBreakingWaveImpact(ref OceanUnit u, in OceanUnitSpec spec, in BreakingWaveState br, int resistPermille)
        {
            if (br.Active == 0 || br.CurlPermille < 550 || br.WidthM.Raw <= 0) return;
            FixVec2 off = u.Pos - br.Pos;
            Fix32 fwd = off.X * br.Dir.X + off.Z * br.Dir.Z;
            if (fwd < Fix32.One || fwd > Fix32.FromInt(14)) return;
            Fix32 side = -off.X * br.Dir.Z + off.Z * br.Dir.X;
            if (Fix32.Abs(side) >= br.WidthM / 2) return;

            Fix32 impulse = (Fix32.FromInt(9) * resistPermille) / 1000;
            FixVec2 pushed = u.Pos + br.Dir * (impulse * TickDt);
            u.Pos = new FixVec2(Fix32.Clamp(pushed.X, Fix32.FromInt(-88), Fix32.FromInt(-12)),
                                Fix32.Clamp(pushed.Z, Fix32.FromInt(-54), Fix32.FromInt(54)));
            u.PitchDegTenths = Math.Max(-360, u.PitchDegTenths - (220 * Math.Max(150, resistPermille)) / 1000);
            if (spec.MassTons < 150 && fwd >= Fix32.FromInt(5))
            {
                u.RollDegTenths += (u.RollDegTenths >= 0 ? 180 : -180);
                PushCausalLog(u.Id, $"遭 {br.CurrentHeightMm / 1000.0:0.0}m 卷筒破浪唇口扣砸 -> 猛烈翻滚失稳!");
            }
            else
            {
                PushCausalLog(u.Id, $"迎面撞入 {br.CurrentHeightMm / 1000.0:0.0}m 卷筒破浪墙，舰艏剧烈上浪抬升");
            }
        }

        private void ApplyTsunamiRingImpulse(ref OceanUnit u, in TsunamiRingState ring, int resistPermille)
        {
            if (ring.Active == 0 || ring.AmpM.Raw <= Fix32.FromMilli(1500).Raw) return;
            FixVec2 off = u.Pos - ring.Center;
            if (Fix32.Abs(off.X) > Fix32.FromInt(95) || Fix32.Abs(off.Z) > Fix32.FromInt(95)) return;
            Fix32 dSq = off.X * off.X + off.Z * off.Z;
            if (dSq <= Fix32.One) return;
            Fix32 d = Fix32.Sqrt(dSq);
            if (Fix32.Abs(d - ring.RadiusM) < Fix32.FromInt(9))
            {
                FixVec2 rad = off / d;
                Fix32 impulse = (ring.AmpM * Fix32.FromMilli(1200) * resistPermille) / 1000;
                FixVec2 pushed = u.Pos + rad * (impulse * TickDt);
                u.Pos = new FixVec2(Fix32.Clamp(pushed.X, Fix32.FromInt(-88), Fix32.FromInt(-12)),
                                    Fix32.Clamp(pushed.Z, Fix32.FromInt(-54), Fix32.FromInt(54)));
                PushCausalLog(u.Id, $"遭遇巨型海怪重砸海啸浪峰(+{ring.AmpM.Raw / 65536.0:0.0}m)推涌冲击");
            }
        }

        // Pass 3: Engineer pontoon deployment, MLC load accumulation, bridge fracture & instant incremental grid rebuild
        private void StepBridgeAndEngineerPass()
        {
            for (int b = 0; b < Terrain.BridgeCount; b++)
                Terrain.Bridges[b].CurrentLoadTons = 0;

            for (int i = 0; i < UnitCount; i++)
            {
                ref OceanUnit u = ref Units[i];
                if (u.Alive == 0) continue;

                // Engineer auto-deploy assigned bridge span on arrival
                if (u.Kind == OceanUnitKind.BridgeEngineer && u.DeployBridgeId >= 0 && u.DeployBridgeId < Terrain.BridgeCount)
                {
                    ref var br = ref Terrain.Bridges[u.DeployBridgeId];
                    if (br.Built == 0)
                    {
                        Fix32 deployX = br.MinX - Fix32.FromInt(2);
                        if (u.Pos.X >= deployX - Fix32.Two)
                        {
                            br.Built = 1;
                            br.Intact = 1;
                            Terrain.RebuildPassabilityIncremental(
                                br.MinX - Fix32.FromInt(4), br.MaxX + Fix32.FromInt(4),
                                br.MinZ - Fix32.FromInt(4), br.MaxZ + Fix32.FromInt(4));
                            PushCausalLog(u.Id, $"架设完成 MLC-{br.MaxLoadTons} 舟桥(限重{br.MaxLoadTons}t, 净空{br.DeckElevationMm / 1000.0:0.0}m)");
                            renderEvents.Add(new OceanRenderEvent
                            {
                                Tick = CurrentTick,
                                Type = OceanRenderEventType.BridgeBuilt,
                                UnitId = u.Id,
                                FromPos = new FixVec2((br.MinX + br.MaxX) / 2, (br.MinZ + br.MaxZ) / 2),
                                AltitudeMm = br.DeckElevationMm
                            });
                            u.DeployBridgeId = -1;
                        }
                    }
                }

                OceanUnitSpec spec = OceanUnitSpecRegistry.GetSpec(u.Kind);
                if (spec.IsShip == 0 && spec.IsAircraft == 0 && spec.IsGroundEffect == 0 &&
                    u.MotionMode != OceanMotionMode.FloodedStalled && u.MotionMode != OceanMotionMode.Capsized)
                {
                    if (Terrain.TrySampleIntactBridgeAt(u.Pos.X, u.Pos.Z, out int bId, out int deckMm))
                    {
                        u.OnBridgeId = bId;
                        u.MotionMode = OceanMotionMode.BridgeDeck;
                        u.AltitudeMm = deckMm;
                        Terrain.Bridges[bId].CurrentLoadTons += spec.MassTons;
                    }
                    else
                    {
                        u.OnBridgeId = -1;
                    }
                }
            }

            for (int b = 0; b < Terrain.BridgeCount; b++)
            {
                ref var br = ref Terrain.Bridges[b];
                if (br.Active == 0 || br.Built == 0 || br.Intact == 0) continue;
                if (br.CurrentLoadTons > br.MaxLoadTons)
                {
                    br.FatiguePermille = Math.Min(1000, br.FatiguePermille + 340);
                    if (br.FatiguePermille >= 1000)
                    {
                        br.Intact = 0;
                        Terrain.RebuildPassabilityIncremental(
                            br.MinX - Fix32.FromInt(4), br.MaxX + Fix32.FromInt(4),
                            br.MinZ - Fix32.FromInt(4), br.MaxZ + Fix32.FromInt(4));
                        renderEvents.Add(new OceanRenderEvent
                        {
                            Tick = CurrentTick,
                            Type = OceanRenderEventType.BridgeCollapsed,
                            UnitId = -1,
                            FromPos = new FixVec2((br.MinX + br.MaxX) / 2, (br.MinZ + br.MaxZ) / 2),
                            AltitudeMm = br.DeckElevationMm
                        });

                        for (int i = 0; i < UnitCount; i++)
                        {
                            ref OceanUnit v = ref Units[i];
                            if (v.OnBridgeId == b)
                            {
                                v.OnBridgeId = -1;
                                OceanUnitSpec vs = OceanUnitSpecRegistry.GetSpec(v.Kind);
                                if (vs.IsAmphibious != 0)
                                {
                                    v.MotionMode = OceanMotionMode.SeaBuoyancy;
                                    PushCausalLog(v.Id, $"所处舟桥({br.CurrentLoadTons}t>{br.MaxLoadTons}t)坍塌落水 -> 两栖浮渡");
                                }
                                else
                                {
                                    v.MotionMode = OceanMotionMode.FloodedStalled;
                                    v.HullHp = Math.Max(0, v.HullHp - 550);
                                    v.Vel = FixVec2.Zero;
                                    PushCausalLog(v.Id, $"超重({br.CurrentLoadTons}t > MLC-{br.MaxLoadTons})压垮桥梁坠海熄火!");
                                }
                            }
                        }
                    }
                }
            }
        }

        // Pass 4: Carrier deck binding & roll-gated catapult launches
        private void StepCarrierDeckAndFlightPass()
        {
            for (int i = 0; i < UnitCount; i++)
            {
                ref OceanUnit f = ref Units[i];
                if (f.Alive == 0 || f.HostUnitId < 0 || f.HostUnitId >= UnitCount) continue;
                if (f.MotionMode != OceanMotionMode.CarrierDeckDocked && f.MotionMode != OceanMotionMode.CatapultLaunch)
                    continue;

                ref readonly var carrier = ref Units[f.HostUnitId];
                Fix32 cosY = Fix32.Cos(carrier.Yaw);
                Fix32 sinY = Fix32.Sin(carrier.Yaw);

                if (f.MotionMode == OceanMotionMode.CarrierDeckDocked)
                {
                    if (f.LaunchRequested != 0)
                    {
                        int absRoll = Math.Abs(carrier.RollDegTenths);
                        if (absRoll <= 85) // Safe roll window <= 8.5 deg
                        {
                            f.MotionMode = OceanMotionMode.CatapultLaunch;
                            f.LaunchProgressPermille = 0;
                            PushCausalLog(f.Id, $"航母横摇 {absRoll / 10.0:0.0}° <= 8.5° 安全窗，蒸汽弹射启动");
                            renderEvents.Add(new OceanRenderEvent
                            {
                                Tick = CurrentTick,
                                Type = OceanRenderEventType.CatapultLaunch,
                                UnitId = f.Id,
                                FromPos = f.Pos,
                                AltitudeMm = f.AltitudeMm
                            });
                        }
                        else
                        {
                            PushCausalLog(f.Id, $"航母横摇 {absRoll / 10.0:0.0}° > 8.5° 安全阈值 -> 暂缓弹射等待稳窗");
                        }
                    }
                }
                else // CatapultLaunch rolling along pitching deck
                {
                    f.LaunchProgressPermille += 125; // 8 ticks = 0.4s catapult stroke
                    f.DeckLocalX += Fix32.FromMilli(2600);
                    if (f.LaunchProgressPermille >= 1000)
                    {
                        f.MotionMode = OceanMotionMode.AirborneFlight;
                        f.HostUnitId = -1;
                        f.LaunchRequested = 0;
                        PushCausalLog(f.Id, "离舰升空，转入自主空战巡航");
                    }
                }

                if (f.HostUnitId >= 0)
                {
                    // Lock position + height + pitch/roll faithfully to pitching carrier deck!
                    f.Pos = new FixVec2(
                        carrier.Pos.X + cosY * f.DeckLocalX - sinY * f.DeckLocalZ,
                        carrier.Pos.Z + sinY * f.DeckLocalX + cosY * f.DeckLocalZ);
                    f.Yaw = carrier.Yaw;
                    f.PitchDegTenths = carrier.PitchDegTenths;
                    f.RollDegTenths = carrier.RollDegTenths;
                    // Local deck offset elevation from pitch
                    int pitchSlopeMm = (int)(((long)f.DeckLocalX.Raw * carrier.PitchDegTenths * 17L) >> 16);
                    int rollSlopeMm = (int)(((long)f.DeckLocalZ.Raw * carrier.RollDegTenths * 17L) >> 16);
                    f.AltitudeMm = carrier.AltitudeMm + 7500 + pitchSlopeMm + rollSlopeMm;
                }
            }
        }

        // Pass 5: Naval fire vs real-time Gerstner wave crest line-of-sight blocking
        private void StepCombatAndWaveLosPass()
        {
            for (int i = 0; i < UnitCount; i++)
            {
                ref OceanUnit shooter = ref Units[i];
                if (shooter.Alive == 0 || shooter.MotionMode == OceanMotionMode.Capsized || shooter.MotionMode == OceanMotionMode.FloodedStalled)
                    continue;
                if (shooter.ReloadTicks > 0) shooter.ReloadTicks--;
                if (shooter.TargetUnitId < 0 || shooter.TargetUnitId >= UnitCount) continue;

                ref OceanUnit tgt = ref Units[shooter.TargetUnitId];
                if (tgt.Alive == 0) continue;

                OceanUnitSpec spec = OceanUnitSpecRegistry.GetSpec(shooter.Kind);
                if (spec.WeaponRangeM <= Fix32.Zero) continue;

                FixVec2 delta = tgt.Pos - shooter.Pos;
                Fix32 dist = delta.Length();
                if (dist > spec.WeaponRangeM || shooter.ReloadTicks > 0) continue;

                shooter.ReloadTicks = spec.ReloadTicks;
                shooter.ShotsFired++;

                // Sample 8 points along firing line to check if typhoon wave crest blocks direct LoS!
                int muzzleElevMm = shooter.AltitudeMm + 3200;
                int targetElevMm = tgt.AltitudeMm + 2800;
                bool waveBlocked = false;
                FixVec2 blockedPt = shooter.Pos;
                int blockedWaveMm = 0;

                for (int s = 1; s <= 7; s++)
                {
                    Fix32 t = Fix32.FromRatio(s, 8);
                    FixVec2 pt = shooter.Pos + delta * t;
                    Terrain.SampleWaterSurfaceMm(pt.X, pt.Z, SimTimeSec, out _, out int wSurfMm, out _, out _);
                    int wallMm = Terrain.SampleBreakingWallOcclusionHeightMm(pt.X, pt.Z);
                    if (wallMm > wSurfMm) wSurfMm = wallMm;
                    int rayMm = muzzleElevMm + ((targetElevMm - muzzleElevMm) * s) / 8;
                    if (wSurfMm > rayMm + 200)
                    {
                        waveBlocked = true;
                        blockedPt = pt;
                        blockedWaveMm = wSurfMm;
                        break;
                    }
                }

                if (waveBlocked)
                {
                    shooter.WaveLosBlockedCount++;
                    PushCausalLog(shooter.Id, $"浪峰({blockedWaveMm / 1000.0:0.0}m)高于弹道视线，火炮被巨浪遮挡未击中");
                    renderEvents.Add(new OceanRenderEvent
                    {
                        Tick = CurrentTick,
                        Type = OceanRenderEventType.WaveLosBlocked,
                        UnitId = shooter.Id,
                        TargetId = tgt.Id,
                        FromPos = shooter.Pos,
                        ToPos = blockedPt,
                        AltitudeMm = blockedWaveMm
                    });
                }
                else
                {
                    shooter.ShotsHit++;
                    tgt.HullHp = Math.Max(40, tgt.HullHp - 35);
                    renderEvents.Add(new OceanRenderEvent
                    {
                        Tick = CurrentTick,
                        Type = OceanRenderEventType.NavalGunFire,
                        UnitId = shooter.Id,
                        TargetId = tgt.Id,
                        FromPos = shooter.Pos,
                        ToPos = tgt.Pos,
                        AltitudeMm = targetElevMm
                    });
                }
            }
        }

        // Pass 6: 2.5D Layered Passability Navigation (Water Layer0 vs Ground/Bridge Layer1) + Land Flood Limit
        private void StepLayeredNavigationAndMovePass()
        {
            for (int i = 0; i < UnitCount; i++)
            {
                ref OceanUnit u = ref Units[i];
                if (u.Alive == 0) continue;
                if (u.MotionMode == OceanMotionMode.Capsized || u.MotionMode == OceanMotionMode.FloodedStalled ||
                    u.MotionMode == OceanMotionMode.CarrierDeckDocked || u.MotionMode == OceanMotionMode.CatapultLaunch ||
                    u.MotionMode == OceanMotionMode.WaveSlammed)
                {
                    u.Vel = FixVec2.Zero;
                    continue;
                }

                OceanUnitSpec spec = OceanUnitSpecRegistry.GetSpec(u.Kind);

                // Airborne & GroundEffect fly straight toward MoveGoal
                if (spec.IsAircraft != 0 || spec.IsGroundEffect != 0)
                {
                    if (u.HasMoveGoal != 0)
                    {
                        FixVec2 d = u.MoveGoal - u.Pos;
                        Fix32 dist = d.Length();
                        if (dist > Fix32.FromInt(2))
                        {
                            FixVec2 dir = d / dist;
                            u.Vel = dir * spec.MaxSpeedMps;
                            u.Pos += u.Vel * TickDt;
                            u.Yaw = Fix32.Atan2(dir.Z, dir.X);
                        }
                        else
                        {
                            u.HasMoveGoal = 0;
                            u.Vel = FixVec2.Zero;
                        }
                    }
                    continue;
                }

                // Check current water depth impact on pure land vehicles not safely on an intact bridge
                Terrain.SampleWaterSurfaceMm(u.Pos.X, u.Pos.Z, SimTimeSec, out int bedMm, out int waterSurfMm, out int waterDepthMm, out _);
                u.LocalWaterDepthMm = waterDepthMm;

                if (spec.IsShip == 0 && spec.IsAmphibious == 0 && u.OnBridgeId < 0)
                {
                    if (waterDepthMm > spec.MaxWadingDepthMm)
                    {
                        u.MotionMode = OceanMotionMode.FloodedStalled;
                        u.Vel = FixVec2.Zero;
                        PushCausalLog(u.Id, $"水深 {waterDepthMm / 1000.0:0.0}m > 涉水极限({spec.MaxWadingDepthMm / 1000.0:0.0}m) -> 进水抛锚");
                        continue;
                    }
                    u.MotionMode = OceanMotionMode.Grounded;
                    u.AltitudeMm = bedMm;
                }

                if (u.HasMoveGoal == 0)
                {
                    u.Vel = FixVec2.Zero;
                    continue;
                }

                FixVec2 toGoal = u.MoveGoal - u.Pos;
                if (toGoal.Length() <= Fix32.FromMilli(450))
                {
                    u.HasMoveGoal = 0;
                    u.Vel = FixVec2.Zero;
                    continue;
                }

                // Recompute 2.5D layered waypoint if grid changed or no waypoint yet
                if (u.HasWaypoint == 0 || u.PathRebuildStamp != Terrain.IncrementalRebuildCount)
                {
                    u.PathRebuildStamp = Terrain.IncrementalRebuildCount;
                    if (!TryFindNextLayeredWaypoint(ref u, spec))
                    {
                        u.Vel = FixVec2.Zero;
                        PushCausalLog(u.Id, Terrain.DamBreached != 0
                            ? "前方道路被泄洪淹没/桥梁中断且无迂回通道，停机待命"
                            : "前方桥梁未通或受阻，桥头原地待命");
                        continue;
                    }
                }

                FixVec2 wp = u.HasWaypoint != 0 ? u.NextWaypoint : u.MoveGoal;
                FixVec2 toWp = wp - u.Pos;
                Fix32 wpDist = toWp.Length();
                if (wpDist <= Fix32.FromMilli(1400))
                {
                    u.HasWaypoint = 0;
                    if (!TryFindNextLayeredWaypoint(ref u, spec))
                    {
                        u.Vel = FixVec2.Zero;
                        continue;
                    }
                    wp = u.HasWaypoint != 0 ? u.NextWaypoint : u.MoveGoal;
                    toWp = wp - u.Pos;
                    wpDist = toWp.Length();
                }

                if (wpDist > Fix32.FromMilli(100))
                {
                    FixVec2 dir = toWp / wpDist;
                    Fix32 stepSpd = spec.MaxSpeedMps;
                    // Wave resistance slows ships slightly in Typhoon12; shallow surf slows IFV by 30%
                    if (spec.IsShip != 0 && Terrain.CurrentSeaState == SeaState.Typhoon12)
                        stepSpd = (stepSpd * 800) / 1000;
                    else if (spec.IsAmphibious != 0 && u.MotionMode != OceanMotionMode.Grounded && u.OnBridgeId < 0)
                        stepSpd = (stepSpd * 720) / 1000;

                    FixVec2 nextPos = u.Pos + dir * (stepSpd * TickDt);

                    // Guard pure land vehicles from driving blindly into an unbridged pit/flood just before next cell
                    if (spec.IsShip == 0 && spec.IsAmphibious == 0 && !Terrain.TrySampleIntactBridgeAt(nextPos.X, nextPos.Z, out _, out _))
                    {
                        int ncx = Terrain.WorldToCellX(nextPos.X);
                        int ncz = Terrain.WorldToCellZ(nextPos.Z);
                        if (Terrain.Layer1GroundPassable[ncz * CoastalTerrainField.GridW + ncx] == 0)
                        {
                            // Flooded valley already caught in-valley trucks; stop at bridgehead or trigger fresh detour
                            u.HasWaypoint = 0;
                            u.PathRebuildStamp = -1;
                            u.Vel = FixVec2.Zero;
                            if (!TryFindNextLayeredWaypoint(ref u, spec))
                            {
                                PushCausalLog(u.Id, "前方桥梁坍塌中断，在桥头安全刹停");
                            }
                            continue;
                        }
                    }

                    u.Vel = dir * stepSpd;
                    u.Pos = nextPos;
                    u.Yaw = Fix32.Atan2(dir.Z, dir.X);
                }
            }
        }

        private bool TryFindNextLayeredWaypoint(ref OceanUnit u, in OceanUnitSpec spec)
        {
            if (spec.IsAmphibious != 0)
            {
                u.NextWaypoint = u.MoveGoal;
                u.HasWaypoint = 1;
                return true;
            }

            byte[] layer = spec.IsShip != 0 ? Terrain.Layer0WaterPassable : Terrain.Layer1GroundPassable;
            int startCx = Terrain.WorldToCellX(u.Pos.X);
            int startCz = Terrain.WorldToCellZ(u.Pos.Z);
            int goalCx = Terrain.WorldToCellX(u.MoveGoal.X);
            int goalCz = Terrain.WorldToCellZ(u.MoveGoal.Z);

            int total = CoastalTerrainField.GridW * CoastalTerrainField.GridH;
            Array.Clear(bfsVisited, 0, total);

            int startIdx = startCz * CoastalTerrainField.GridW + startCx;
            int goalIdx = goalCz * CoastalTerrainField.GridW + goalCx;
            if (layer[goalIdx] == 0)
                return false;

            int head = 0, tail = 0;
            bfsQueue[tail++] = startIdx;
            bfsVisited[startIdx] = 1;
            bfsParent[startIdx] = -1;

            bool found = false;
            while (head < tail)
            {
                int cur = bfsQueue[head++];
                if (cur == goalIdx) { found = true; break; }
                int cx = cur % CoastalTerrainField.GridW;
                int cz = cur / CoastalTerrainField.GridW;

                // 4-neighbor expansion
                for (int d = 0; d < 4; d++)
                {
                    int nx = cx + (d == 0 ? 1 : (d == 1 ? -1 : 0));
                    int nz = cz + (d == 2 ? 1 : (d == 3 ? -1 : 0));
                    if (nx < 0 || nx >= CoastalTerrainField.GridW || nz < 0 || nz >= CoastalTerrainField.GridH) continue;
                    int nIdx = nz * CoastalTerrainField.GridW + nx;
                    if (bfsVisited[nIdx] != 0 || layer[nIdx] == 0) continue;
                    bfsVisited[nIdx] = 1;
                    bfsParent[nIdx] = cur;
                    bfsQueue[tail++] = nIdx;
                }
            }

            if (!found) return false;

            // Backtrack from goal to pick an intermediate waypoint ~3 cells ahead of start
            int walk = goalIdx;
            int prev = walk;
            int stepsFromStart = 0;
            int pathLen = 0;
            while (walk != startIdx && walk >= 0)
            {
                pathLen++;
                walk = bfsParent[walk];
            }
            if (pathLen <= 3)
            {
                u.NextWaypoint = u.MoveGoal;
                u.HasWaypoint = 1;
                return true;
            }

            int pickSteps = Math.Max(0, pathLen - 3);
            walk = goalIdx;
            for (int k = 0; k < pickSteps; k++)
            {
                prev = bfsParent[walk];
                if (prev < 0) break;
                walk = prev;
                stepsFromStart++;
            }

            int wCx = walk % CoastalTerrainField.GridW;
            int wCz = walk / CoastalTerrainField.GridW;
            Fix32 wx = Terrain.CellToWorldX(wCx);
            Fix32 wz = Terrain.CellToWorldZ(wCz);
            if (Fix32.Abs(wx - u.Pos.X) > Fix32.FromInt(4) && Math.Abs(wz.Raw - u.Pos.Z.Raw) > Fix32.Two.Raw && u.ReroutedFromFlood == 0 && Terrain.DamBreached != 0)
            {
                u.ReroutedFromFlood = 1;
                PushCausalLog(u.Id, "下游山谷积水超限，改道高地绕行前往终点");
            }
            u.NextWaypoint = new FixVec2(wx, wz);
            u.HasWaypoint = 1;
            return true;
        }

        public ulong ComputeStateHash()
        {
            ulong h = 14695981039346656037UL;
            h = Mix(h, (ulong)CurrentTick);
            h = Mix(h, (ulong)SimTimeSec.Raw);
            h = Mix(h, (ulong)Terrain.CurrentSeaState);
            h = Mix(h, (ulong)Terrain.ValleyFloodLevelMm);
            h = Mix(h, Terrain.DamBreached);
            h = Mix(h, Terrain.Waterspout.Active);
            h = Mix(h, (ulong)Terrain.Waterspout.Pos.X.Raw);
            h = Mix(h, (ulong)Terrain.Waterspout.Pos.Z.Raw);
            h = Mix(h, (ulong)Terrain.Waterspout.SpinAngleRad.Raw);
            h = Mix(h, Terrain.SeaMonster.Active);
            h = Mix(h, (ulong)Terrain.SeaMonster.Phase);
            h = Mix(h, (ulong)Terrain.SeaMonster.Pos.X.Raw);
            h = Mix(h, (ulong)Terrain.SeaMonster.Pos.Z.Raw);
            h = Mix(h, (ulong)Terrain.SeaMonster.AltitudeMm);
            h = Mix(h, Terrain.SeaMonster.Ring0.Active);
            h = Mix(h, (ulong)Terrain.SeaMonster.Ring0.RadiusM.Raw);
            h = Mix(h, Terrain.SeaMonster.Ring1.Active);
            h = Mix(h, (ulong)Terrain.SeaMonster.Ring1.RadiusM.Raw);
            h = Mix(h, Terrain.Breaker0.Active);
            h = Mix(h, (ulong)Terrain.Breaker0.Pos.X.Raw);
            h = Mix(h, (ulong)Terrain.Breaker0.CurrentHeightMm);
            h = Mix(h, (ulong)Terrain.Breaker0.SlamPermille);
            h = Mix(h, Terrain.Breaker1.Active);
            h = Mix(h, (ulong)Terrain.Breaker1.Pos.X.Raw);
            h = Mix(h, (ulong)Terrain.Breaker1.CurrentHeightMm);
            h = Mix(h, (ulong)Terrain.Breaker1.SlamPermille);

            for (int b = 0; b < Terrain.BridgeCount; b++)
            {
                ref readonly var br = ref Terrain.Bridges[b];
                h = Mix(h, br.Built);
                h = Mix(h, br.Intact);
                h = Mix(h, (ulong)br.CurrentLoadTons);
                h = Mix(h, (ulong)br.FatiguePermille);
            }

            for (int i = 0; i < UnitCount; i++)
            {
                ref readonly var u = ref Units[i];
                h = Mix(h, (ulong)u.Pos.X.Raw);
                h = Mix(h, (ulong)u.Pos.Z.Raw);
                h = Mix(h, (ulong)u.Yaw.Raw);
                h = Mix(h, (ulong)u.AltitudeMm);
                h = Mix(h, (ulong)u.PitchDegTenths);
                h = Mix(h, (ulong)u.RollDegTenths);
                h = Mix(h, (ulong)u.MotionMode);
                h = Mix(h, (ulong)u.HullHp);
                h = Mix(h, (ulong)u.ShotsFired);
                h = Mix(h, (ulong)u.WaveLosBlockedCount);
                h = Mix(h, u.ReroutedFromFlood);
            }
            return h;
        }

        private static ulong Mix(ulong h, ulong v)
        {
            h ^= v;
            h *= 1099511628211UL;
            return h;
        }

        private static void WriteTsunamiRing(BinaryWriter bw, in TsunamiRingState r)
        {
            bw.Write(r.Active);
            bw.Write(r.Center.X.Raw);
            bw.Write(r.Center.Z.Raw);
            bw.Write(r.RadiusM.Raw);
            bw.Write(r.AmpM.Raw);
            bw.Write(r.WidthM.Raw);
        }

        private static TsunamiRingState ReadTsunamiRing(BinaryReader br)
        {
            return new TsunamiRingState
            {
                Active = br.ReadByte(),
                Center = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                RadiusM = Fix32.FromRaw(br.ReadInt32()),
                AmpM = Fix32.FromRaw(br.ReadInt32()),
                WidthM = Fix32.FromRaw(br.ReadInt32())
            };
        }

        private static void WriteBreakingWave(BinaryWriter bw, in BreakingWaveState b)
        {
            bw.Write(b.Active);
            bw.Write(b.Pos.X.Raw);
            bw.Write(b.Pos.Z.Raw);
            bw.Write(b.Dir.X.Raw);
            bw.Write(b.Dir.Z.Raw);
            bw.Write(b.SpeedMps.Raw);
            bw.Write(b.WidthM.Raw);
            bw.Write(b.MaxHeightM.Raw);
            bw.Write(b.AgeTicks);
            bw.Write(b.MaxAgeTicks);
            bw.Write(b.CurrentHeightMm);
            bw.Write(b.CurlPermille);
            bw.Write(b.SlamPermille);
        }

        private static BreakingWaveState ReadBreakingWave(BinaryReader br)
        {
            return new BreakingWaveState
            {
                Active = br.ReadByte(),
                Pos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                Dir = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                SpeedMps = Fix32.FromRaw(br.ReadInt32()),
                WidthM = Fix32.FromRaw(br.ReadInt32()),
                MaxHeightM = Fix32.FromRaw(br.ReadInt32()),
                AgeTicks = br.ReadInt32(),
                MaxAgeTicks = br.ReadInt32(),
                CurrentHeightMm = br.ReadInt32(),
                CurlPermille = br.ReadInt32(),
                SlamPermille = br.ReadInt32()
            };
        }

        public byte[] SaveStateBytes()
        {
            using (var ms = new MemoryStream(4096))
            {
                using (var ds = new DeflateStream(ms, CompressionLevel.Fastest, true))
                using (var bw = new BinaryWriter(ds, Encoding.UTF8))
                {
                    bw.Write(0x4F434E33u);
                    bw.Write(CurrentTick);
                    bw.Write(SimTimeSec.Raw);
                    bw.Write(DamBreachAtTick);
                    bw.Write(MaxRollObsTenths);
                    bw.Write(AutoSpawnTyphoonBreakers);

                    bw.Write((byte)Terrain.CurrentSeaState);
                    bw.Write(Terrain.SeaLevelMm);
                    bw.Write(Terrain.ReservoirLevelMm);
                    bw.Write(Terrain.ValleyFloodLevelMm);
                    bw.Write(Terrain.ValleyFloodTargetMm);
                    bw.Write(Terrain.DamBreached);

                    bw.Write(Terrain.Waterspout.Active);
                    bw.Write(Terrain.Waterspout.Pos.X.Raw);
                    bw.Write(Terrain.Waterspout.Pos.Z.Raw);
                    bw.Write(Terrain.Waterspout.Vel.X.Raw);
                    bw.Write(Terrain.Waterspout.Vel.Z.Raw);
                    bw.Write(Terrain.Waterspout.CoreRadiusM.Raw);
                    bw.Write(Terrain.Waterspout.WallHeightM.Raw);
                    bw.Write(Terrain.Waterspout.EyeDepthM.Raw);
                    bw.Write(Terrain.Waterspout.SpinAngleRad.Raw);

                    bw.Write(Terrain.SeaMonster.Active);
                    bw.Write((byte)Terrain.SeaMonster.Phase);
                    bw.Write(Terrain.SeaMonster.PhaseTimerTicks);
                    bw.Write(Terrain.SeaMonster.Pos.X.Raw);
                    bw.Write(Terrain.SeaMonster.Pos.Z.Raw);
                    bw.Write(Terrain.SeaMonster.Vel.X.Raw);
                    bw.Write(Terrain.SeaMonster.Vel.Z.Raw);
                    bw.Write(Terrain.SeaMonster.Yaw.Raw);
                    bw.Write(Terrain.SeaMonster.AltitudeMm);
                    bw.Write(Terrain.SeaMonster.PitchDegTenths);
                    bw.Write(Terrain.SeaMonster.SurgeStrengthPermille);
                    WriteTsunamiRing(bw, in Terrain.SeaMonster.Ring0);
                    WriteTsunamiRing(bw, in Terrain.SeaMonster.Ring1);
                    WriteBreakingWave(bw, in Terrain.Breaker0);
                    WriteBreakingWave(bw, in Terrain.Breaker1);
                    for (int c = 0; c < CoastalTerrainField.GridW * CoastalTerrainField.GridH; c++)
                    {
                        bw.Write(Terrain.BedElevationMm[c]);
                        bw.Write(Terrain.CellKinds[c]);
                        bw.Write(Terrain.FloodZones[c]);
                    }

                    bw.Write(Terrain.BridgeCount);
                    for (int b = 0; b < Terrain.BridgeCount; b++)
                    {
                        ref readonly var br = ref Terrain.Bridges[b];
                        bw.Write(br.Active);
                        bw.Write(br.Built);
                        bw.Write(br.Intact);
                        bw.Write(br.IsPontoon);
                        bw.Write(br.MinX.Raw);
                        bw.Write(br.MaxX.Raw);
                        bw.Write(br.MinZ.Raw);
                        bw.Write(br.MaxZ.Raw);
                        bw.Write(br.DeckElevationMm);
                        bw.Write(br.MaxLoadTons);
                        bw.Write(br.CurrentLoadTons);
                        bw.Write(br.FatiguePermille);
                    }

                    bw.Write(UnitCount);
                    for (int i = 0; i < UnitCount; i++)
                    {
                        ref readonly var u = ref Units[i];
                        bw.Write((byte)u.Team);
                        bw.Write((byte)u.Kind);
                        bw.Write(u.Label ?? string.Empty);
                        bw.Write(u.Pos.X.Raw);
                        bw.Write(u.Pos.Z.Raw);
                        bw.Write(u.Vel.X.Raw);
                        bw.Write(u.Vel.Z.Raw);
                        bw.Write(u.Yaw.Raw);
                        bw.Write(u.AltitudeMm);
                        bw.Write(u.PitchDegTenths);
                        bw.Write(u.RollDegTenths);
                        bw.Write((byte)u.MotionMode);
                        bw.Write(u.LocalWaterDepthMm);
                        bw.Write(u.OnBridgeId);
                        bw.Write(u.Alive);
                        bw.Write(u.HullHp);
                        bw.Write(u.ShotsFired);
                        bw.Write(u.ShotsHit);
                        bw.Write(u.WaveLosBlockedCount);
                        bw.Write(u.ReloadTicks);
                        bw.Write(u.HasMoveGoal);
                        bw.Write(u.MoveGoal.X.Raw);
                        bw.Write(u.MoveGoal.Z.Raw);
                        bw.Write(u.TargetUnitId);
                        bw.Write(u.HostUnitId);
                        bw.Write(u.DeckLocalX.Raw);
                        bw.Write(u.DeckLocalZ.Raw);
                        bw.Write(u.LaunchRequested);
                        bw.Write(u.LaunchProgressPermille);
                        bw.Write(u.DeployBridgeId);
                        bw.Write(u.ReroutedFromFlood);
                    }
                }
                return ms.ToArray();
            }
        }

        public static OceanWorld LoadStateBytes(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
            using (var br = new BinaryReader(ds, Encoding.UTF8))
            {
                uint magic = br.ReadUInt32();
                if (magic != 0x4F434E33u) throw new InvalidDataException("Invalid OceanWorld snapshot");

                var tf = new CoastalTerrainField();
                var w = new OceanWorld(tf);
                w.CurrentTick = br.ReadInt32();
                w.SimTimeSec = Fix32.FromRaw(br.ReadInt32());
                w.DamBreachAtTick = br.ReadInt32();
                w.MaxRollObsTenths = br.ReadInt32();
                w.AutoSpawnTyphoonBreakers = br.ReadByte();

                tf.CurrentSeaState = (SeaState)br.ReadByte();
                tf.SeaLevelMm = br.ReadInt32();
                tf.ReservoirLevelMm = br.ReadInt32();
                tf.ValleyFloodLevelMm = br.ReadInt32();
                tf.ValleyFloodTargetMm = br.ReadInt32();
                tf.DamBreached = br.ReadByte();

                tf.Waterspout = new WaterspoutState
                {
                    Active = br.ReadByte(),
                    Pos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                    Vel = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                    CoreRadiusM = Fix32.FromRaw(br.ReadInt32()),
                    WallHeightM = Fix32.FromRaw(br.ReadInt32()),
                    EyeDepthM = Fix32.FromRaw(br.ReadInt32()),
                    SpinAngleRad = Fix32.FromRaw(br.ReadInt32())
                };
                tf.SeaMonster = new SeaMonsterState
                {
                    Active = br.ReadByte(),
                    Phase = (SeaMonsterPhase)br.ReadByte(),
                    PhaseTimerTicks = br.ReadInt32(),
                    Pos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                    Vel = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                    Yaw = Fix32.FromRaw(br.ReadInt32()),
                    AltitudeMm = br.ReadInt32(),
                    PitchDegTenths = br.ReadInt32(),
                    SurgeStrengthPermille = br.ReadInt32(),
                    Ring0 = ReadTsunamiRing(br),
                    Ring1 = ReadTsunamiRing(br)
                };
                tf.Breaker0 = ReadBreakingWave(br);
                tf.Breaker1 = ReadBreakingWave(br);
                for (int c = 0; c < CoastalTerrainField.GridW * CoastalTerrainField.GridH; c++)
                {
                    tf.BedElevationMm[c] = br.ReadInt32();
                    tf.CellKinds[c] = br.ReadByte();
                    tf.FloodZones[c] = br.ReadByte();
                }

                tf.BridgeCount = br.ReadInt32();
                for (int b = 0; b < tf.BridgeCount; b++)
                {
                    tf.Bridges[b] = new LayeredBridgeSpan
                    {
                        Active = br.ReadByte(),
                        Built = br.ReadByte(),
                        Intact = br.ReadByte(),
                        IsPontoon = br.ReadByte(),
                        MinX = Fix32.FromRaw(br.ReadInt32()),
                        MaxX = Fix32.FromRaw(br.ReadInt32()),
                        MinZ = Fix32.FromRaw(br.ReadInt32()),
                        MaxZ = Fix32.FromRaw(br.ReadInt32()),
                        DeckElevationMm = br.ReadInt32(),
                        MaxLoadTons = br.ReadInt32(),
                        CurrentLoadTons = br.ReadInt32(),
                        FatiguePermille = br.ReadInt32()
                    };
                }
                tf.RebuildPassabilityIncremental(tf.OriginX, Fix32.FromInt(96), tf.OriginZ, Fix32.FromInt(64));

                w.UnitCount = br.ReadInt32();
                for (int i = 0; i < w.UnitCount; i++)
                {
                    w.Units[i] = new OceanUnit
                    {
                        Id = i,
                        Team = (Team)br.ReadByte(),
                        Kind = (OceanUnitKind)br.ReadByte(),
                        Label = br.ReadString(),
                        Pos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        Vel = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        Yaw = Fix32.FromRaw(br.ReadInt32()),
                        AltitudeMm = br.ReadInt32(),
                        PitchDegTenths = br.ReadInt32(),
                        RollDegTenths = br.ReadInt32(),
                        MotionMode = (OceanMotionMode)br.ReadByte(),
                        LocalWaterDepthMm = br.ReadInt32(),
                        OnBridgeId = br.ReadInt32(),
                        Alive = br.ReadByte(),
                        HullHp = br.ReadInt32(),
                        ShotsFired = br.ReadInt32(),
                        ShotsHit = br.ReadInt32(),
                        WaveLosBlockedCount = br.ReadInt32(),
                        ReloadTicks = br.ReadInt32(),
                        HasMoveGoal = br.ReadByte(),
                        MoveGoal = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        TargetUnitId = br.ReadInt32(),
                        HostUnitId = br.ReadInt32(),
                        DeckLocalX = Fix32.FromRaw(br.ReadInt32()),
                        DeckLocalZ = Fix32.FromRaw(br.ReadInt32()),
                        LaunchRequested = br.ReadByte(),
                        LaunchProgressPermille = br.ReadInt32(),
                        DeployBridgeId = br.ReadInt32(),
                        ReroutedFromFlood = br.ReadByte(),
                        PathRebuildStamp = -1
                    };
                }
                w.LastStateHash = w.ComputeStateHash();
                return w;
            }
        }
    }
}
