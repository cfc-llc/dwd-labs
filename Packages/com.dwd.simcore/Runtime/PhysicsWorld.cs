using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Dwd.SimCore
{
    public enum MotionMode : byte
    {
        Grounded = 0,
        Bogged = 1,
        Tipped = 2,
        Airborne = 3,
        Wreck = 4
    }

    public enum DeferredPhysicsEventType : byte
    {
        BlastWave = 0,
        AmmoCookOff = 1,
        MoraleShock = 2,
        AcidSplash = 3
    }

    public enum PhysicsRenderEventType : byte
    {
        ProjectileHit = 0,
        LaserBeam = 1,
        FlameJet = 2,
        AcidCloud = 3,
        CookOffExplosion = 4,
        TornadoLift = 5,
        WaterExtinguish = 6,
        LogisticsBeam = 7,
        ArmorDeflect = 8,
        BoggedAlert = 9
    }

    public struct DeferredPhysicsEvent
    {
        public int Tick;
        public DeferredPhysicsEventType Type;
        public int SourceUnitId;
        public int SkipUnitId;
        public Team SourceTeam;
        public FixVec2 Pos;
        public Fix32 RadiusM;
        public int OverpressureKpa;
        public int HeatKj;
        public int AcidPotency;
        public int AcidDepositMilli;
        public int FragEnergy;
        public int MoraleDelta;
    }

    public struct PhysicsRenderEvent
    {
        public int Tick;
        public PhysicsRenderEventType Type;
        public int UnitId;
        public int TargetId;
        public FixVec2 FromPos;
        public FixVec2 ToPos;
        public Fix32 Altitude;
    }

    public struct PhysicsProjectile
    {
        public int Id;
        public byte Active;
        public Team Team;
        public int OwnerId;
        public TurretWeaponModuleId WeaponId;
        public FixVec2 Pos;
        public FixVec2 Vel;
        public int RemainingTicks;
        public int TargetUnitId;
        public FixVec2 TargetPos;
    }

    public struct TornadoVortex
    {
        public byte Active;
        public FixVec2 Pos;
        public FixVec2 Vel;
        public Fix32 CoreRadiusM;
        public Fix32 OuterRadiusM;
        public int MaxWindSpeedMps;
        public int UpdraftFactorPermille; // 1000 = 1.0x
    }

    public struct PhysicsUnit
    {
        public int Id;
        public Team Team;
        public string Label;
        public VehicleBlueprint Blueprint;
        public DerivedPhysicalProfile Profile;

        // Kinematics & motion mode
        public FixVec2 Pos;
        public FixVec2 Vel;
        public Fix32 Altitude;
        public Fix32 VerticalVel;
        public Fix32 Yaw;
        public int RollDegTenths;         // e.g. 780 = 78.0 deg tipped on side
        public MotionMode MotionMode;
        public int SinkDepthMm;
        public byte HasMoveGoal;
        public FixVec2 MoveGoal;
        public int TargetUnitId;

        // 3 composite armor layers (Outer -> Inner)
        public ArmorLayerState Layer0;
        public ArmorLayerState Layer1;
        public ArmorLayerState Layer2;

        // 5 shared internal components (0..1000 permille)
        public int EngineHp;
        public int MobilityHp;
        public int TurretHp;
        public int AmmoRackHp;
        public int CrewHp;
        public byte Alive;
        public int MoralePermille;

        // Shared thermal & chemical state (deci-Celsius)
        public int CoreTempDeciC;
        public int AmmoRackTempDeciC;
        public int BurningFuelMilli;
        public int AcidDepositMilli;
        public int AcidPotency;
        public int RadiationAcc;
        public int StealthEffective;

        // Shared logistics state
        public int Ammo;
        public int MaxAmmo;
        public int FuelMilli;
        public int MaxFuelMilli;
        public int RepairParts;
        public int MaxRepairParts;
        public int CoolantMilli;
        public int MaxCoolantMilli;
        public int ReloadTicks;
        public int RescueTargetId;
        public byte IsRescuing;

        // Derived cached capability flags (Pull-model)
        public int EffectiveTorquePct;
        public int EffectiveSpeedPermille;
        public SurfaceType CurrentSurface;
        public int LastDragPermille;
        public int LastResistForceN;
        public int LastTractionForceN;
        public string LastCausalReason;
    }

    /// <summary>
    /// 2m surface property grid (HardRoad / PackedDirt / SoftSand / MudWater).
    /// </summary>
    public sealed class PhysicsTerrainField
    {
        public readonly int Width;
        public readonly int Height;
        public readonly Fix32 OriginX;
        public readonly Fix32 OriginZ;
        public readonly Fix32 CellSize;
        public readonly byte[] Surfaces;

        public PhysicsTerrainField(int width, int height, Fix32 originX, Fix32 originZ, Fix32 cellSize)
        {
            Width = width;
            Height = height;
            OriginX = originX;
            OriginZ = originZ;
            CellSize = cellSize;
            Surfaces = new byte[width * height];
            for (int i = 0; i < Surfaces.Length; i++)
                Surfaces[i] = (byte)SurfaceType.PackedDirt;
        }

        public void PaintRect(Fix32 minX, Fix32 minZ, Fix32 maxX, Fix32 maxZ, SurfaceType type)
        {
            for (int cz = 0; cz < Height; cz++)
            {
                Fix32 wz = OriginZ + CellSize * cz + CellSize / 2;
                if (wz < minZ || wz > maxZ) continue;
                int row = cz * Width;
                for (int cx = 0; cx < Width; cx++)
                {
                    Fix32 wx = OriginX + CellSize * cx + CellSize / 2;
                    if (wx >= minX && wx <= maxX)
                        Surfaces[row + cx] = (byte)type;
                }
            }
        }

        public void PaintCircle(FixVec2 center, Fix32 radius, SurfaceType type)
        {
            long rRawSq = (long)radius.Raw * radius.Raw;
            for (int cz = 0; cz < Height; cz++)
            {
                Fix32 wz = OriginZ + CellSize * cz + CellSize / 2;
                int row = cz * Width;
                for (int cx = 0; cx < Width; cx++)
                {
                    Fix32 wx = OriginX + CellSize * cx + CellSize / 2;
                    long dx = (long)wx.Raw - center.X.Raw;
                    long dz = (long)wz.Raw - center.Z.Raw;
                    if (dx * dx + dz * dz <= rRawSq)
                        Surfaces[row + cx] = (byte)type;
                }
            }
        }

        public SurfaceType SampleAt(FixVec2 pos)
        {
            int cx = ((pos.X - OriginX) / CellSize).ToIntFloor();
            int cz = ((pos.Z - OriginZ) / CellSize).ToIntFloor();
            if (cx < 0) cx = 0;
            else if (cx >= Width) cx = Width - 1;
            if (cz < 0) cz = 0;
            else if (cz >= Height) cz = Height - 1;
            return (SurfaceType)Surfaces[cz * Width + cx];
        }
    }

    /// <summary>
    /// Pure deterministic, headless C# 9.0 RTS material physics, terramechanics, vortex wind,
    /// deferred spatial event batch processor, and logistics conservation core.
    /// Zero UnityEngine references; Pull-model state + bounded causal logs.
    /// </summary>
    public sealed class PhysicsWorld
    {
        public const int MaxUnits = 256;
        public const int MaxProjectiles = 512;
        public const int CausalHistoryCap = 8;

        public readonly PhysicsTerrainField Terrain;
        public readonly Fix32 TickDt = Fix32.FromRatio(1, 20); // 20 Hz
        public SimRng Rng;
        public int CurrentTick;
        public ulong LastStateHash;

        public readonly PhysicsUnit[] Units = new PhysicsUnit[MaxUnits];
        public int UnitCount;

        public readonly PhysicsProjectile[] Projectiles = new PhysicsProjectile[MaxProjectiles];
        private int projCursor;

        public TornadoVortex Vortex;

        // Strict conservation bookkeeping across all logistics transfers & usage
        public long InitialTotalAmmo;
        public long TotalAmmoFired;
        public long InitialTotalFuelMilli;
        public long TotalFuelBurnedMilli;
        public long InitialTotalRepairParts;
        public long TotalRepairPartsUsed;
        public long InitialTotalCoolantMilli;
        public long TotalCoolantUsedMilli;

        // Deferred spatial event queue (Push only for discrete events, drained at end of tick -> zero recursive cascades!)
        private readonly List<DeferredPhysicsEvent> pendingEvents = new List<DeferredPhysicsEvent>(128);
        private readonly List<PhysicsRenderEvent> renderEvents = new List<PhysicsRenderEvent>(128);
        public int DeferredEventsProcessedTotal;

        // Per-unit causal explanation ring logs (Pull-only diagnostics)
        private readonly string[,] causalHistory = new string[MaxUnits, CausalHistoryCap];
        private readonly int[] causalCounts = new int[MaxUnits];

        public PhysicsWorld(PhysicsTerrainField terrain, uint seed = 0x11002026u)
        {
            Terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
            Rng = new SimRng(seed);
        }

        private static ArmorLayerState CreateLayer(LayerTemplate lt)
        {
            return new ArmorLayerState
            {
                Material = lt.Material,
                MaxThicknessDeciMm = lt.ThicknessDeciMm,
                ThicknessDeciMm = lt.ThicknessDeciMm,
                IntegrityPermille = lt.Material == MaterialId.None || lt.ThicknessDeciMm <= 0 ? 0 : 1000,
                TempDeciC = MaterialRegistry.AmbientTempDeciC,
                Passivated = 0
            };
        }

        public int SpawnUnit(Team team, string label, VehicleBlueprint bp, FixVec2 pos, Fix32 yaw)
        {
            if (UnitCount >= MaxUnits) return -1;
            int id = UnitCount++;
            ChassisSpec ch = PhysicsModuleRegistry.GetChassis(bp.Chassis);
            DerivedPhysicalProfile prof = PhysicsModuleRegistry.ComputeProfile(in bp);
            SurfaceType surf = Terrain.SampleAt(pos);

            var u = new PhysicsUnit
            {
                Id = id,
                Team = team,
                Label = label ?? $"Unit_{id}",
                Blueprint = bp,
                Profile = prof,
                Pos = pos,
                Vel = FixVec2.Zero,
                Altitude = Fix32.Zero,
                VerticalVel = Fix32.Zero,
                Yaw = yaw,
                RollDegTenths = 0,
                MotionMode = MotionMode.Grounded,
                SinkDepthMm = 0,
                HasMoveGoal = 0,
                MoveGoal = pos,
                TargetUnitId = -1,
                Layer0 = CreateLayer(bp.Armor0),
                Layer1 = CreateLayer(bp.Armor1),
                Layer2 = CreateLayer(bp.Armor2),
                EngineHp = 1000,
                MobilityHp = 1000,
                TurretHp = 1000,
                AmmoRackHp = 1000,
                CrewHp = 1000,
                Alive = 1,
                MoralePermille = 1000,
                CoreTempDeciC = MaterialRegistry.AmbientTempDeciC,
                AmmoRackTempDeciC = MaterialRegistry.AmbientTempDeciC,
                BurningFuelMilli = 0,
                AcidDepositMilli = 0,
                AcidPotency = 0,
                RadiationAcc = 0,
                StealthEffective = MaterialRegistry.GetMaterial(bp.Armor0.Material).StealthBonus,
                Ammo = ch.AmmoCap,
                MaxAmmo = ch.AmmoCap,
                FuelMilli = ch.FuelCapMilli,
                MaxFuelMilli = ch.FuelCapMilli,
                RepairParts = ch.RepairPartsCap,
                MaxRepairParts = ch.RepairPartsCap,
                CoolantMilli = ch.CoolantCapMilli,
                MaxCoolantMilli = ch.CoolantCapMilli,
                ReloadTicks = 0,
                RescueTargetId = -1,
                IsRescuing = 0,
                EffectiveTorquePct = 1000,
                EffectiveSpeedPermille = 1000,
                CurrentSurface = surf,
                LastCausalReason = "初始就绪"
            };

            Units[id] = u;
            InitialTotalAmmo += ch.AmmoCap;
            InitialTotalFuelMilli += ch.FuelCapMilli;
            InitialTotalRepairParts += ch.RepairPartsCap;
            InitialTotalCoolantMilli += ch.CoolantCapMilli;
            RecomputeUnitDerivedCapabilities(ref Units[id]);
            return id;
        }

        public void SwapUnitModule(int unitId, TurretWeaponModuleId? newWeapon = null, MobilityModuleId? newMobility = null, ArmorPresetId? newArmor = null)
        {
            if (unitId < 0 || unitId >= UnitCount) return;
            ref PhysicsUnit u = ref Units[unitId];
            VehicleBlueprint bp = u.Blueprint;
            if (newWeapon.HasValue) bp = bp.WithWeapon(newWeapon.Value);
            if (newMobility.HasValue) bp = bp.WithMobility(newMobility.Value);
            if (newArmor.HasValue)
            {
                bp = bp.WithArmorPreset(newArmor.Value);
                u.Layer0 = CreateLayer(bp.Armor0);
                u.Layer1 = CreateLayer(bp.Armor1);
                u.Layer2 = CreateLayer(bp.Armor2);
            }
            u.Blueprint = bp;
            u.Profile = PhysicsModuleRegistry.ComputeProfile(in bp);
            RecomputeUnitDerivedCapabilities(ref u);
            PushCausalLog(unitId, $"模块重组: {u.Profile.TotalMassKg}kg / 接地{u.Profile.GroundPressureKpa}kPa / 重心{u.Profile.CenterOfGravityCm}cm");
        }

        public void SetMoveGoal(int unitId, FixVec2 goal)
        {
            if (unitId < 0 || unitId >= UnitCount) return;
            Units[unitId].HasMoveGoal = 1;
            Units[unitId].MoveGoal = goal;
        }

        public void SetTargetUnit(int unitId, int targetId)
        {
            if (unitId < 0 || unitId >= UnitCount) return;
            Units[unitId].TargetUnitId = targetId;
        }

        public void SetRescueTarget(int rescuerId, int targetId)
        {
            if (rescuerId < 0 || rescuerId >= UnitCount) return;
            Units[rescuerId].RescueTargetId = targetId;
        }

        public void SetUnitInitialFuel(int unitId, int fuelMilli)
        {
            if (unitId < 0 || unitId >= UnitCount) return;
            int clamped = Math.Max(0, Math.Min(Units[unitId].MaxFuelMilli, fuelMilli));
            int delta = clamped - Units[unitId].FuelMilli;
            Units[unitId].FuelMilli = clamped;
            InitialTotalFuelMilli += delta;
            RecomputeUnitDerivedCapabilities(ref Units[unitId]);
        }

        public void DrainRenderEvents(List<PhysicsRenderEvent> dst)
        {
            dst.Clear();
            for (int i = 0; i < renderEvents.Count; i++) dst.Add(renderEvents[i]);
            renderEvents.Clear();
        }

        public int GetCausalLogCount(int unitId)
        {
            if (unitId < 0 || unitId >= UnitCount) return 0;
            return Math.Min(CausalHistoryCap, causalCounts[unitId]);
        }

        public string GetCausalLogAt(int unitId, int index)
        {
            if (unitId < 0 || unitId >= UnitCount) return "";
            int total = causalCounts[unitId];
            int count = Math.Min(CausalHistoryCap, total);
            if (index < 0 || index >= count) return "";
            int start = total > CausalHistoryCap ? total - CausalHistoryCap : 0;
            int slot = (start + index) % CausalHistoryCap;
            return causalHistory[unitId, slot] ?? "";
        }

        private void PushCausalLog(int unitId, string text)
        {
            if (unitId < 0 || unitId >= MaxUnits || string.IsNullOrEmpty(text)) return;
            string entry = $"[{CurrentTick * 50 / 1000.0:0.0}s] {text}";
            int total = causalCounts[unitId];
            if (total > 0)
            {
                int prevSlot = (total - 1) % CausalHistoryCap;
                if (causalHistory[unitId, prevSlot] == entry) return;
            }
            causalHistory[unitId, total % CausalHistoryCap] = entry;
            causalCounts[unitId] = total + 1;
            Units[unitId].LastCausalReason = text;
        }

        private void EmitRender(PhysicsRenderEventType type, int unitId, int targetId, FixVec2 from, FixVec2 to, Fix32 alt)
        {
            if (renderEvents.Count < 512)
            {
                renderEvents.Add(new PhysicsRenderEvent
                {
                    Tick = CurrentTick,
                    Type = type,
                    UnitId = unitId,
                    TargetId = targetId,
                    FromPos = from,
                    ToPos = to,
                    Altitude = alt
                });
            }
        }

        public void Step()
        {
            CurrentTick++;

            StepVortexPass();
            StepThermalAndChemicalPass();
            StepCombatAndProjectilesPass();
            ResolveDeferredEventsPass();
            StepLogisticsPass();
            StepTerramechanicsAndMovePass();

            for (int i = 0; i < UnitCount; i++)
                RecomputeUnitDerivedCapabilities(ref Units[i]);

            LastStateHash = ComputeStateHash();
        }

        // =====================================================================
        // Pass 1: Tornado Vortex Wind, Lift & Overturning Moment
        // =====================================================================
        private void StepVortexPass()
        {
            if (Vortex.Active == 0)
            {
                // Gravity fallback if vortex turned off while unit airborne
                for (int i = 0; i < UnitCount; i++)
                {
                    if (Units[i].MotionMode == MotionMode.Airborne)
                        StepAirborneBallistic(ref Units[i], inLiftField: false, FixVec2.Zero, 0);
                }
                return;
            }

            Vortex.Pos = Vortex.Pos + Vortex.Vel * TickDt;
            long outerSq = (long)Vortex.OuterRadiusM.Raw * Vortex.OuterRadiusM.Raw;
            int coreM = Math.Max(4, Vortex.CoreRadiusM.Raw >> Fix32.Shift);
            int outerM = Math.Max(coreM + 4, Vortex.OuterRadiusM.Raw >> Fix32.Shift);

            for (int i = 0; i < UnitCount; i++)
            {
                ref PhysicsUnit u = ref Units[i];
                if (u.Alive == 0 && u.MotionMode == MotionMode.Wreck) continue;

                long dSq = FixVec2.DistSqRaw(u.Pos, Vortex.Pos);
                if (u.MotionMode == MotionMode.Airborne)
                {
                    int distM = FixVec2.Distance(u.Pos, Vortex.Pos).ToIntFloor();
                    int windMps = ComputeVortexWindMps(distM, coreM, outerM);
                    StepAirborneBallistic(ref u, distM < outerM, Vortex.Pos, windMps);
                    continue;
                }

                if (dSq >= outerSq) continue;

                int dM = FixVec2.Distance(u.Pos, Vortex.Pos).ToIntFloor();
                int wMps = ComputeVortexWindMps(dM, coreM, outerM);
                if (wMps <= 5) continue;

                // Dynamic wind pressure q (Pa) = 0.62 * v^2
                long qPa = ((long)wMps * wMps * 62L) / 100L;
                long weightN = Math.Max(100L, (long)u.Profile.TotalMassKg * 981L / 100L);

                // Vortex vertical suction force across planform area (1.8x updraft pressure multiplier in core)
                long liftN = (qPa * u.Profile.PlanformAreaDm2 * 18L * Vortex.UpdraftFactorPermille) / 1000000L;
                // Lateral swirling drag force across windward profile area (drag+gust factor 3.4x)
                long sideN = (qPa * u.Profile.TotalWindAreaDm2 * 34L) / 1000L;

                long tipMoment = sideN * u.Profile.CenterOfGravityCm;
                long resistMoment = weightN * u.Profile.HalfTrackWidthCm;

                if (liftN > weightN)
                {
                    u.MotionMode = MotionMode.Airborne;
                    u.SinkDepthMm = 0;
                    u.HasMoveGoal = 0;
                    u.VerticalVel = Fix32.FromInt(9);
                    u.Altitude = Fix32.FromMilli(600);
                    EmitRender(PhysicsRenderEventType.TornadoLift, u.Id, -1, Vortex.Pos, u.Pos, u.Altitude);
                    PushCausalLog(u.Id, $"强风升力 {liftN}N > 重力 {weightN}N，被龙卷风卷离地面");
                }
                else if (tipMoment > resistMoment && u.MotionMode != MotionMode.Tipped)
                {
                    u.MotionMode = MotionMode.Tipped;
                    u.Vel = FixVec2.Zero;
                    u.HasMoveGoal = 0;
                    u.RollDegTenths = 780;
                    u.MobilityHp = Math.Max(200, u.MobilityHp - 220);
                    PushCausalLog(u.Id, $"重心高({u.Profile.CenterOfGravityCm}cm)风倾覆矩 {tipMoment / 100} > 抗倾 {resistMoment / 100}，侧翻失能");
                }
            }
        }

        private int ComputeVortexWindMps(int distM, int coreM, int outerM)
        {
            if (distM >= outerM) return 0;
            if (distM <= coreM)
                return Vortex.MaxWindSpeedMps;
            int span = outerM - coreM;
            int rem = outerM - distM;
            return (Vortex.MaxWindSpeedMps * rem) / Math.Max(1, span);
        }

        private void StepAirborneBallistic(ref PhysicsUnit u, bool inLiftField, FixVec2 vortexPos, int windMps)
        {
            int maxWind = Vortex.Active != 0 ? Math.Max(1, Vortex.MaxWindSpeedMps) : 1;
            if (inLiftField && windMps > (maxWind * 55) / 100 && u.Altitude < Fix32.FromInt(14))
            {
                FixVec2 toVortex = (vortexPos - u.Pos).Normalized();
                FixVec2 tangent = new FixVec2(-toVortex.Z, toVortex.X);
                u.Vel = tangent * Fix32.FromInt(13) + toVortex * Fix32.FromInt(4);
                u.VerticalVel = u.VerticalVel + Fix32.FromMilli(550);
                if (u.VerticalVel > Fix32.FromInt(8)) u.VerticalVel = Fix32.FromInt(8);
            }
            else
            {
                // Gravity downward (18 m/s^2 scaled for dramatic RTS readability)
                u.VerticalVel = u.VerticalVel - Fix32.FromMilli(900);
            }

            u.Pos = u.Pos + u.Vel * TickDt;
            u.Altitude = u.Altitude + u.VerticalVel * TickDt;
            u.Yaw = Fix32.NormalizeAngle(u.Yaw + Fix32.FromMilli(320));
            u.RollDegTenths = (u.RollDegTenths + 90) % 3600;

            if (u.Altitude <= Fix32.Zero)
            {
                u.Altitude = Fix32.Zero;
                int impactSpeedMps = (-u.VerticalVel).ToIntFloor();
                u.VerticalVel = Fix32.Zero;
                u.Vel = FixVec2.Zero;

                if (impactSpeedMps >= 3)
                {
                    int fallKj = (int)(((long)u.Profile.TotalMassKg * impactSpeedMps * impactSpeedMps) / 1000L);
                    ApplyKineticStimulus(ref u, penMm: 10, keKj: fallKj + 80, fragEnergy: 0, overpressureKpa: 45, $"高空坠落(v={impactSpeedMps}m/s, E={fallKj}kJ)");
                }
                if (u.Alive != 0)
                {
                    u.MotionMode = MotionMode.Tipped;
                    u.RollDegTenths = 740;
                }
                else
                {
                    u.MotionMode = MotionMode.Wreck;
                    u.RollDegTenths = 820;
                }
            }
        }

        // =====================================================================
        // Pass 2: Shared Thermal & Chemical Dynamics + MudWater Extinguish
        // =====================================================================
        private void StepThermalAndChemicalPass()
        {
            for (int i = 0; i < UnitCount; i++)
            {
                ref PhysicsUnit u = ref Units[i];
                if (u.Alive == 0) continue;

                SurfaceType surf = Terrain.SampleAt(u.Pos);
                u.CurrentSurface = surf;
                SurfaceSpec sSpec = MaterialRegistry.GetSurface(surf);

                // 1. MudWater cools heat, extinguishes fires, and washes acid off surface
                if (sSpec.WaterCoolRate > 0)
                {
                    bool extinguishedNow = false;
                    if (u.BurningFuelMilli > 0)
                    {
                        u.BurningFuelMilli = Math.Max(0, u.BurningFuelMilli - sSpec.WaterCoolRate * 2);
                        if (u.BurningFuelMilli == 0) extinguishedNow = true;
                    }
                    if (u.AcidDepositMilli > 0)
                    {
                        u.AcidDepositMilli = Math.Max(0, u.AcidDepositMilli - sSpec.WaterCoolRate * 2);
                    }
                    CoolUnitTemperatures(ref u, sSpec.WaterCoolRate * 2);
                    if (extinguishedNow)
                    {
                        EmitRender(PhysicsRenderEventType.WaterExtinguish, u.Id, -1, u.Pos, u.Pos, Fix32.Zero);
                        PushCausalLog(u.Id, "驶入浅水泥沼，明火自动熄灭并带走热量");
                    }
                }

                // 2. Ongoing self-heating from burning fuel
                if (u.BurningFuelMilli > 0)
                {
                    int burnMilli = Math.Min(u.BurningFuelMilli, 12);
                    u.BurningFuelMilli -= burnMilli;
                    InjectSurfaceHeat(ref u, heatKj: burnMilli * 28, sourceTempDeciC: 7600, isRadiativeLaser: false, cause: "车体持续燃烧");
                }

                // 3. Acid surface reaction across outermost alive layer
                if (u.AcidDepositMilli > 0)
                {
                    ApplyAcidTick(ref u);
                }

                // 4. Thermal conduction inward (Layer0 -> Layer1 -> Layer2 -> Core & AmmoRack)
                DiffuseThermal(ref u);

                // 5. Internal component thermal consequences (overheat -> torque loss / crew heatstroke / cookoff)
                if (u.CoreTempDeciC > 750 && u.Layer2.Material == MaterialId.OrganicTissue)
                {
                    u.CrewHp = Math.Max(0, u.CrewHp - 18);
                }
                if (u.CoreTempDeciC > 1800)
                {
                    u.CrewHp = Math.Max(0, u.CrewHp - 15);
                    u.EngineHp = Math.Max(0, u.EngineHp - 10);
                }

                // Check Ignition thresholds of outermost layer & fuel leak
                CheckLayerIgnition(ref u, ref u.Layer0);
                CheckLayerIgnition(ref u, ref u.Layer1);
                if (u.CoreTempDeciC > 2200 && u.FuelMilli > 0 && u.BurningFuelMilli == 0)
                {
                    u.BurningFuelMilli = 320;
                    PushCausalLog(u.Id, $"核心温度({u.CoreTempDeciC / 10}C)引燃燃油箱");
                }

                // Check Ammo Rack Cook-Off (>240 C and Ammo > 0) -> DEFERRED EVENT QUEUE (no recursion!)
                if (u.AmmoRackTempDeciC >= 2400 && u.Ammo > 0 && u.AmmoRackHp > 0)
                {
                    TriggerAmmoCookOff(ref u);
                }

                // Check lethality solely from shared core components
                if (u.CrewHp <= 0 || (u.EngineHp <= 0 && u.AmmoRackHp <= 0))
                {
                    KillUnit(ref u, u.CrewHp <= 0 ? "乘员/核心生物失活" : "核心动力与弹药舱双毁");
                }
            }
        }

        private void InjectSurfaceHeat(ref PhysicsUnit u, int heatKj, int sourceTempDeciC, bool isRadiativeLaser, string cause)
        {
            if (heatKj <= 0) return;
            // Apply to outermost intact layer; if none remain, directly to Core & AmmoRack
            if (u.Layer0.IsIntact) ApplyHeatToLayer(ref u.Layer0, u.Id, heatKj, sourceTempDeciC, isRadiativeLaser, cause);
            else if (u.Layer1.IsIntact) ApplyHeatToLayer(ref u.Layer1, u.Id, heatKj, sourceTempDeciC, isRadiativeLaser, cause);
            else if (u.Layer2.IsIntact) ApplyHeatToLayer(ref u.Layer2, u.Id, heatKj, sourceTempDeciC, isRadiativeLaser, cause);
            else
            {
                int coreGain = Math.Max(15, (heatKj * 5) / 2);
                u.CoreTempDeciC = Math.Min(sourceTempDeciC, u.CoreTempDeciC + coreGain);
                u.AmmoRackTempDeciC = Math.Min(sourceTempDeciC, u.AmmoRackTempDeciC + (coreGain * 3) / 4);
            }
        }

        private void ApplyHeatToLayer(ref ArmorLayerState layer, int unitId, int heatKj, int sourceTempDeciC, bool isRadiativeLaser, string cause)
        {
            MaterialSpec spec = MaterialRegistry.GetMaterial(layer.Material);
            int absorbPermille = isRadiativeLaser ? Math.Max(20, 1000 - spec.LaserReflectivity) : 950;
            int effectiveHeat = (heatKj * absorbPermille) / 1000;
            if (isRadiativeLaser && spec.LaserReflectivity >= 800)
            {
                PushCausalLog(unitId, $"{spec.NameCn}高反射率({spec.LaserReflectivity / 10}%)折射激光，吸热极微");
            }

            int skinDeciMm = Math.Min(220, layer.ThicknessDeciMm);
            int thermalMass = Math.Max(10, (skinDeciMm * spec.HeatCapacityPerMm) / 100);
            int deltaTemp = Math.Max(1, (effectiveHeat * 18) / thermalMass);
            layer.TempDeciC = Math.Min(sourceTempDeciC, layer.TempDeciC + deltaTemp);

            if (spec.MeltCharTempDeciC > 0 && layer.TempDeciC >= spec.MeltCharTempDeciC)
            {
                int meltDamage = Math.Max(18, (layer.TempDeciC - spec.MeltCharTempDeciC) / 8);
                layer.IntegrityPermille = Math.Max(0, layer.IntegrityPermille - meltDamage);
                layer.ThicknessDeciMm = Math.Max(0, layer.ThicknessDeciMm - Math.Max(1, (layer.MaxThicknessDeciMm * meltDamage) / 1000));
                if (layer.ThicknessDeciMm == 0 || layer.IntegrityPermille == 0)
                    PushCausalLog(unitId, $"{cause}致{spec.NameCn}超温({layer.TempDeciC / 10}C)熔蚀失效");
            }
        }

        private void CheckLayerIgnition(ref PhysicsUnit u, ref ArmorLayerState layer)
        {
            if (!layer.IsIntact) return;
            MaterialSpec spec = MaterialRegistry.GetMaterial(layer.Material);
            if (spec.IgnitionTempDeciC > 0 && layer.TempDeciC >= spec.IgnitionTempDeciC && u.BurningFuelMilli < 180)
            {
                u.BurningFuelMilli = Math.Max(u.BurningFuelMilli, 240);
                PushCausalLog(u.Id, $"{spec.NameCn}达到燃点({spec.IgnitionTempDeciC / 10}C)自燃起火");
            }
        }

        private void ApplyAcidTick(ref PhysicsUnit u)
        {
            int dose = Math.Min(u.AcidDepositMilli, 28);
            u.AcidDepositMilli -= dose;
            int pot = Math.Max(100, u.AcidPotency);

            if (u.Layer0.IsIntact) ApplyAcidToLayer(ref u.Layer0, u.Id, dose, pot);
            else if (u.Layer1.IsIntact) ApplyAcidToLayer(ref u.Layer1, u.Id, dose, pot);
            else if (u.Layer2.IsIntact) ApplyAcidToLayer(ref u.Layer2, u.Id, dose, pot);
            else
            {
                u.EngineHp = Math.Max(0, u.EngineHp - 18);
                u.CrewHp = Math.Max(0, u.CrewHp - 22);
            }
        }

        private void ApplyAcidToLayer(ref ArmorLayerState ly, int unitId, int dose, int pot)
        {
            MaterialSpec spec = MaterialRegistry.GetMaterial(ly.Material);

            if (spec.AcidPassivation != 0 && ly.Passivated != 0)
            {
                // Passivated aluminum oxide crust blocks further acid erosion cleanly
                return;
            }

            int react = (dose * pot * spec.AcidReactivity) / 20000;
            if (react < 1) react = 1;

            int intactBefore = ly.IntegrityPermille;
            ly.IntegrityPermille = Math.Max(0, ly.IntegrityPermille - react);
            ly.ThicknessDeciMm = (ly.MaxThicknessDeciMm * ly.IntegrityPermille) / 1000;

            if (spec.AcidPassivation != 0 && ly.IntegrityPermille <= 880)
            {
                ly.Passivated = 1;
                PushCausalLog(unitId, $"{spec.NameCn}表面生成浓酸钝化膜，酸蚀被阻断(保留{ly.IntegrityPermille / 10}%)");
            }
            else if (intactBefore > 0 && ly.IntegrityPermille == 0)
            {
                PushCausalLog(unitId, $"{spec.NameCn}被强酸完全水解溶蚀（防护失效）");
            }
        }

        private void DiffuseThermal(ref PhysicsUnit u)
        {
            // Conduction down Layer0 -> Layer1 -> Layer2 -> Core -> AmmoRack + Engine heat generation & cooling
            ConductPair(ref u.Layer0, ref u.Layer1);
            ConductPair(ref u.Layer1, ref u.Layer2);

            int outerFeedTemp = u.Layer2.IsIntact ? u.Layer2.TempDeciC
                              : (u.Layer1.IsIntact ? u.Layer1.TempDeciC
                              : (u.Layer0.IsIntact ? u.Layer0.TempDeciC : MaterialRegistry.AmbientTempDeciC));
            int condRate = u.Layer2.IsIntact ? MaterialRegistry.GetMaterial(u.Layer2.Material).ThermalConductivity : 450;

            if (outerFeedTemp > u.CoreTempDeciC)
            {
                int transfer = ((outerFeedTemp - u.CoreTempDeciC) * Math.Max(80, condRate)) / 5000;
                u.CoreTempDeciC += Math.Max(1, transfer);
            }

            // Active movement generates mild engine heat; engine cooling pulls CoreTemp toward ambient
            EngineSpec en = PhysicsModuleRegistry.GetEngine(u.Blueprint.Engine);
            int coolRate = en.CoolingRateDeciCPerTick;
            if (u.CoreTempDeciC > MaterialRegistry.AmbientTempDeciC)
            {
                int delta = Math.Min(u.CoreTempDeciC - MaterialRegistry.AmbientTempDeciC, coolRate);
                u.CoreTempDeciC -= delta;
            }

            // Core warms or cools AmmoRack
            if (u.CoreTempDeciC > u.AmmoRackTempDeciC)
            {
                int tr = Math.Max(1, (u.CoreTempDeciC - u.AmmoRackTempDeciC) / 10);
                u.AmmoRackTempDeciC += tr;
            }
            else if (u.AmmoRackTempDeciC > u.CoreTempDeciC)
            {
                int tr = Math.Max(1, (u.AmmoRackTempDeciC - u.CoreTempDeciC) / 14);
                u.AmmoRackTempDeciC -= tr;
            }

            CoolLayerAmbient(ref u.Layer0);
            CoolLayerAmbient(ref u.Layer1);
            CoolLayerAmbient(ref u.Layer2);
        }

        private static void ConductPair(ref ArmorLayerState outer, ref ArmorLayerState inner)
        {
            if (!outer.IsIntact || !inner.IsIntact) return;
            if (outer.TempDeciC <= inner.TempDeciC) return;
            MaterialSpec outSpec = MaterialRegistry.GetMaterial(outer.Material);
            int diff = outer.TempDeciC - inner.TempDeciC;
            int step = Math.Max(1, (diff * outSpec.ThermalConductivity) / 4000);
            outer.TempDeciC -= step;
            inner.TempDeciC += step;
        }

        private static void CoolLayerAmbient(ref ArmorLayerState layer)
        {
            if (layer.TempDeciC > MaterialRegistry.AmbientTempDeciC)
            {
                int diff = layer.TempDeciC - MaterialRegistry.AmbientTempDeciC;
                layer.TempDeciC -= Math.Max(2, diff / 45);
            }
        }

        private void CoolUnitTemperatures(ref PhysicsUnit u, int rateDeciC)
        {
            u.Layer0.TempDeciC = Math.Max(MaterialRegistry.AmbientTempDeciC, u.Layer0.TempDeciC - rateDeciC);
            u.Layer1.TempDeciC = Math.Max(MaterialRegistry.AmbientTempDeciC, u.Layer1.TempDeciC - rateDeciC);
            u.Layer2.TempDeciC = Math.Max(MaterialRegistry.AmbientTempDeciC, u.Layer2.TempDeciC - rateDeciC);
            u.CoreTempDeciC = Math.Max(MaterialRegistry.AmbientTempDeciC, u.CoreTempDeciC - rateDeciC / 2);
            u.AmmoRackTempDeciC = Math.Max(MaterialRegistry.AmbientTempDeciC, u.AmmoRackTempDeciC - rateDeciC / 2);
        }

        private void TriggerAmmoCookOff(ref PhysicsUnit u)
        {
            int shells = u.Ammo;
            u.Ammo = 0;
            u.AmmoRackHp = 0;
            u.TurretHp = 0;
            u.CrewHp = 0;
            PushCausalLog(u.Id, $"弹药架过热({u.AmmoRackTempDeciC / 10}C)殉爆，引发延迟冲击波事件");
            EmitRender(PhysicsRenderEventType.CookOffExplosion, u.Id, -1, u.Pos, u.Pos, u.Altitude);

            // Queue deferred spatial event (zero synchronous recursion!)
            pendingEvents.Add(new DeferredPhysicsEvent
            {
                Tick = CurrentTick,
                Type = DeferredPhysicsEventType.AmmoCookOff,
                SourceUnitId = u.Id,
                SkipUnitId = u.Id,
                SourceTeam = u.Team,
                Pos = u.Pos,
                RadiusM = Fix32.FromInt(26),
                OverpressureKpa = Math.Min(420, 140 + shells * 4),
                HeatKj = 900,
                FragEnergy = 420,
                MoraleDelta = -380
            });
        }

        private void KillUnit(ref PhysicsUnit u, string reason)
        {
            if (u.Alive == 0) return;
            u.Alive = 0;
            u.Vel = FixVec2.Zero;
            u.HasMoveGoal = 0;
            if (u.MotionMode != MotionMode.Airborne)
                u.MotionMode = MotionMode.Wreck;
            PushCausalLog(u.Id, $"战毁：{reason}");

            // Queue deferred morale shock to surrounding allies (pull/batch via Spatial Queue!)
            pendingEvents.Add(new DeferredPhysicsEvent
            {
                Tick = CurrentTick,
                Type = DeferredPhysicsEventType.MoraleShock,
                SourceUnitId = u.Id,
                SkipUnitId = u.Id,
                SourceTeam = u.Team,
                Pos = u.Pos,
                RadiusM = Fix32.FromInt(45),
                MoraleDelta = -220
            });
        }

        // =====================================================================
        // Pass 3: Weapons, Projectiles & Kinetic/Thermal/Chemical Impact Resolution
        // =====================================================================
        private void StepCombatAndProjectilesPass()
        {
            for (int i = 0; i < UnitCount; i++)
            {
                ref PhysicsUnit u = ref Units[i];
                if (u.Alive == 0) continue;
                if (u.ReloadTicks > 0) u.ReloadTicks--;

                if (u.TargetUnitId < 0 || u.TargetUnitId >= UnitCount) continue;
                ref PhysicsUnit tgt = ref Units[u.TargetUnitId];
                if (tgt.Alive == 0) continue;

                WeaponSpec wp = PhysicsModuleRegistry.GetWeapon(u.Blueprint.Weapon);
                if (wp.Id == TurretWeaponModuleId.None || wp.IsLogisticsTool != 0) continue;
                if (u.MotionMode == MotionMode.Airborne || u.MotionMode == MotionMode.Tipped || u.TurretHp <= 200 || u.CrewHp <= 0) continue;
                if (u.ReloadTicks > 0 || u.Ammo < wp.AmmoPerShot) continue;

                Fix32 dist = FixVec2.Distance(u.Pos, tgt.Pos);
                if (dist > wp.RangeM) continue;

                // Fire!
                u.ReloadTicks = wp.ReloadTicks;
                u.Ammo -= wp.AmmoPerShot;
                TotalAmmoFired += wp.AmmoPerShot;
                u.Yaw = Fix32.Atan2(tgt.Pos.Z - u.Pos.Z, tgt.Pos.X - u.Pos.X);

                if (wp.IsBeam != 0)
                {
                    EmitRender(PhysicsRenderEventType.LaserBeam, u.Id, tgt.Id, u.Pos, tgt.Pos, Fix32.Zero);
                    ApplyWeaponStimuliToTarget(ref tgt, in wp, u.Id, u.Team, isDirectHit: true);
                }
                else
                {
                    SpawnProjectile(u.Id, u.Team, wp, u.Pos, tgt.Id, tgt.Pos);
                }
            }

            // Step active projectiles
            for (int p = 0; p < MaxProjectiles; p++)
            {
                ref PhysicsProjectile pr = ref Projectiles[p];
                if (pr.Active == 0) continue;

                pr.Pos = pr.Pos + pr.Vel * TickDt;
                pr.RemainingTicks--;

                bool impacted = false;
                if (pr.TargetUnitId >= 0 && pr.TargetUnitId < UnitCount && Units[pr.TargetUnitId].Alive != 0)
                {
                    Fix32 hitR = Fix32.FromInt(3);
                    if (FixVec2.DistSqRaw(pr.Pos, Units[pr.TargetUnitId].Pos) <= (long)hitR.Raw * hitR.Raw)
                        impacted = true;
                }
                if (pr.RemainingTicks <= 0) impacted = true;

                if (impacted)
                {
                    pr.Active = 0;
                    WeaponSpec wp = PhysicsModuleRegistry.GetWeapon(pr.WeaponId);
                    if (pr.TargetUnitId >= 0 && pr.TargetUnitId < UnitCount && Units[pr.TargetUnitId].Alive != 0)
                    {
                        ApplyWeaponStimuliToTarget(ref Units[pr.TargetUnitId], in wp, pr.OwnerId, pr.Team, isDirectHit: true);
                    }

                    if (wp.Id == TurretWeaponModuleId.Flamethrower)
                        EmitRender(PhysicsRenderEventType.FlameJet, pr.OwnerId, pr.TargetUnitId, pr.Pos, pr.Pos, Fix32.Zero);
                    else if (wp.Id == TurretWeaponModuleId.AcidMortar)
                        EmitRender(PhysicsRenderEventType.AcidCloud, pr.OwnerId, pr.TargetUnitId, pr.Pos, pr.Pos, Fix32.Zero);
                    else
                        EmitRender(PhysicsRenderEventType.ProjectileHit, pr.OwnerId, pr.TargetUnitId, pr.Pos, pr.Pos, Fix32.Zero);

                    // Splash queued as deferred spatial event if wide AOE
                    if (wp.SplashRadiusM > Fix32.FromInt(4) && (wp.BlastOverpressureKpa >= 100 || wp.AcidPotency > 0))
                    {
                        pendingEvents.Add(new DeferredPhysicsEvent
                        {
                            Tick = CurrentTick,
                            Type = wp.AcidPotency > 0 ? DeferredPhysicsEventType.AcidSplash : DeferredPhysicsEventType.BlastWave,
                            SourceUnitId = pr.OwnerId,
                            SkipUnitId = pr.TargetUnitId,
                            SourceTeam = pr.Team,
                            Pos = pr.Pos,
                            RadiusM = wp.SplashRadiusM,
                            OverpressureKpa = wp.BlastOverpressureKpa / 2,
                            HeatKj = wp.HeatKj / 2,
                            AcidPotency = wp.AcidPotency,
                            AcidDepositMilli = wp.AcidDepositMilli / 3,
                            FragEnergy = wp.FragmentEnergy / 2
                        });
                    }
                }
            }
        }

        private void SpawnProjectile(int ownerId, Team team, in WeaponSpec wp, FixVec2 startPos, int targetId, FixVec2 targetPos)
        {
            for (int attempt = 0; attempt < MaxProjectiles; attempt++)
            {
                int idx = (projCursor + attempt) % MaxProjectiles;
                if (Projectiles[idx].Active == 0)
                {
                    projCursor = (idx + 1) % MaxProjectiles;
                    FixVec2 delta = targetPos - startPos;
                    Fix32 dist = delta.Length();
                    FixVec2 dir = dist.Raw > 0 ? delta / dist : new FixVec2(Fix32.One, Fix32.Zero);
                    int flyTicks = Math.Max(1, (dist / (wp.ProjectileSpeedMps * TickDt)).ToIntFloor());
                    Projectiles[idx] = new PhysicsProjectile
                    {
                        Id = idx,
                        Active = 1,
                        Team = team,
                        OwnerId = ownerId,
                        WeaponId = wp.Id,
                        Pos = startPos,
                        Vel = dir * wp.ProjectileSpeedMps,
                        RemainingTicks = Math.Min(40, flyTicks),
                        TargetUnitId = targetId,
                        TargetPos = targetPos
                    };
                    return;
                }
            }
        }

        private void ApplyWeaponStimuliToTarget(ref PhysicsUnit tgt, in WeaponSpec wp, int shooterId, Team shooterTeam, bool isDirectHit)
        {
            if (tgt.Alive == 0) return;

            // 1. Kinetic + Fragmentation penetration through composite layers
            if (wp.PenetrationMm > 0 || wp.KineticEnergyKj > 0 || wp.FragmentEnergy > 0 || wp.BlastOverpressureKpa > 0)
            {
                ApplyKineticStimulus(ref tgt, wp.PenetrationMm, wp.KineticEnergyKj, wp.FragmentEnergy, wp.BlastOverpressureKpa, wp.NameCn);
            }

            // 2. Thermal stimulus (radiative laser reflects, flame transfers convective heat + ignite fuel)
            if (wp.HeatKj > 0)
            {
                InjectSurfaceHeat(ref tgt, wp.HeatKj, wp.SourceTempDeciC, wp.IsRadiativeLaser != 0, wp.NameCn);
            }
            if (wp.IgniteFuelMilli > 0)
            {
                bool targetFlammable = (tgt.Layer0.IsIntact && MaterialRegistry.GetMaterial(tgt.Layer0.Material).IgnitionTempDeciC > 0)
                                    || (tgt.Layer1.IsIntact && MaterialRegistry.GetMaterial(tgt.Layer1.Material).IgnitionTempDeciC > 0)
                                    || (!tgt.Layer0.IsIntact && !tgt.Layer1.IsIntact);
                if (targetFlammable)
                {
                    tgt.BurningFuelMilli = Math.Min(800, tgt.BurningFuelMilli + wp.IgniteFuelMilli / 2);
                    PushCausalLog(tgt.Id, $"{wp.NameCn}附着引燃表面/油路(+{wp.IgniteFuelMilli / 2}mL燃剂)");
                }
            }

            // 3. Chemical acid deposit
            if (wp.AcidDepositMilli > 0)
            {
                tgt.AcidDepositMilli = Math.Min(1500, tgt.AcidDepositMilli + wp.AcidDepositMilli);
                tgt.AcidPotency = Math.Max(tgt.AcidPotency, wp.AcidPotency);
                PushCausalLog(tgt.Id, $"{wp.NameCn}泼洒浓酸(附着{tgt.AcidDepositMilli}mL)");
            }

            // 4. Radiation dose (nuclear)
            if (wp.RadiationDose > 0)
            {
                tgt.RadiationAcc += wp.RadiationDose;
                tgt.CrewHp = Math.Max(0, tgt.CrewHp - wp.RadiationDose / 2);
                PushCausalLog(tgt.Id, $"强辐射冲击造成乘员失能");
            }
        }

        private void ApplyKineticStimulus(ref PhysicsUnit u, int penMm, int keKj, int fragEnergy, int overpressureKpa, string cause)
        {
            int remPenDeciMm = penMm * 10;
            int remFrag = fragEnergy;
            int remShock = overpressureKpa;

            // Traverse layers Outer (0) -> Middle (1) -> Inner (2)
            ApplyKineticToLayer(ref u.Layer0, u.Id, keKj, ref remPenDeciMm, ref remFrag, ref remShock);
            ApplyKineticToLayer(ref u.Layer1, u.Id, keKj, ref remPenDeciMm, ref remFrag, ref remShock);
            ApplyKineticToLayer(ref u.Layer2, u.Id, keKj, ref remPenDeciMm, ref remFrag, ref remShock);

            // Stealth coating loss check
            u.StealthEffective = u.Layer0.IsIntact ? MaterialRegistry.GetMaterial(u.Layer0.Material).StealthBonus : 0;

            // Total internal damage strictly depends on remaining penetration + unstopped frag + heavy blast shock!
            if (remPenDeciMm == 0 && remFrag < 80 && remShock < 90)
            {
                EmitRender(PhysicsRenderEventType.ArmorDeflect, u.Id, -1, u.Pos, u.Pos, Fix32.Zero);
                PushCausalLog(u.Id, $"{cause}被复合装甲完全挡下(0内部损伤)");
                return;
            }

            int penDamage = remPenDeciMm > 0 ? Math.Min(450, 90 + (remPenDeciMm / 2) + (keKj / 45)) : 0;
            int fragDamage = remFrag >= 80 ? Math.Min(420, remFrag / 2) : 0;
            int blastDamage = remShock >= 90 ? Math.Min(350, remShock / 2) : 0;
            int totalInternal = penDamage + fragDamage + blastDamage;

            u.MobilityHp = Math.Max(0, u.MobilityHp - (totalInternal * 45) / 100);
            u.EngineHp = Math.Max(0, u.EngineHp - (totalInternal * 35) / 100);
            u.TurretHp = Math.Max(0, u.TurretHp - (totalInternal * 40) / 100);
            u.AmmoRackHp = Math.Max(0, u.AmmoRackHp - (totalInternal * 30) / 100);
            u.CrewHp = Math.Max(0, u.CrewHp - (totalInternal * 42) / 100);

            PushCausalLog(u.Id, $"{cause}穿透/杀伤内部(剩余穿深{remPenDeciMm / 10}mm, 未挡破片{remFrag})");
        }

        private void ApplyKineticToLayer(ref ArmorLayerState ly, int unitId, int keKj, ref int remPenDeciMm, ref int remFrag, ref int remShock)
        {
            if (!ly.IsIntact) return;

            MaterialSpec spec = MaterialRegistry.GetMaterial(ly.Material);

            // Armor resistance in deciMm equivalent
            int eqDeciMm = (ly.ThicknessDeciMm * spec.Hardness) / 500;
            if (remPenDeciMm > 0)
            {
                if (remPenDeciMm >= eqDeciMm)
                {
                    // Penetrates this layer! Ceramic shatters faster due to high Brittleness
                    int shatterPct = 180 + (spec.Brittleness / 2);
                    ly.IntegrityPermille = Math.Max(0, ly.IntegrityPermille - shatterPct);
                    ly.ThicknessDeciMm = (ly.MaxThicknessDeciMm * ly.IntegrityPermille) / 1000;
                    remPenDeciMm -= eqDeciMm;
                }
                else
                {
                    // Stopped by this layer!
                    int dent = Math.Max(0, (keKj * (250 + spec.Brittleness)) / Math.Max(1000, eqDeciMm * 12));
                    if (keKj >= 20)
                    {
                        ly.IntegrityPermille = Math.Max(0, ly.IntegrityPermille - dent);
                        ly.ThicknessDeciMm = (ly.MaxThicknessDeciMm * ly.IntegrityPermille) / 1000;
                    }
                    remPenDeciMm = 0;
                }
            }

            // Kevlar / spall liner absorbs fragmentation energy cleanly!
            if (remFrag > 0)
            {
                int absorbed = (remFrag * spec.SpallStop) / 1000;
                remFrag = Math.Max(0, remFrag - absorbed);
                if (absorbed > 150)
                    PushCausalLog(unitId, $"{spec.NameCn}拦截{absorbed}破片动能，保护内部件");
            }

            if (remShock > 0)
            {
                int damped = (remShock * spec.SpallStop) / 1400;
                remShock = Math.Max(0, remShock - damped);
            }
        }

        // =====================================================================
        // Pass 4: Deferred Spatial Event Queue Batch Processor (Zero Recursion)
        // =====================================================================
        private void ResolveDeferredEventsPass()
        {
            if (pendingEvents.Count == 0) return;

            // Iterate snapshot of this tick's events (strictly capped, never triggers re-entrant cascade on same tick)
            int count = pendingEvents.Count;
            for (int e = 0; e < count; e++)
            {
                DeferredPhysicsEvent ev = pendingEvents[e];
                DeferredEventsProcessedTotal++;
                long radSq = (long)ev.RadiusM.Raw * ev.RadiusM.Raw;

                for (int i = 0; i < UnitCount; i++)
                {
                    if (i == ev.SourceUnitId || i == ev.SkipUnitId) continue;
                    ref PhysicsUnit u = ref Units[i];
                    if (u.Alive == 0) continue;

                    long dSq = FixVec2.DistSqRaw(u.Pos, ev.Pos);
                    if (dSq > radSq) continue;

                    if (ev.Type == DeferredPhysicsEventType.MoraleShock)
                    {
                        if (u.Team == ev.SourceTeam)
                        {
                            u.MoralePermille = Math.Max(150, u.MoralePermille + ev.MoraleDelta);
                            PushCausalLog(u.Id, $"友军战毁冲击士气降至 {u.MoralePermille / 10}%");
                        }
                    }
                    else if (ev.Type == DeferredPhysicsEventType.AcidSplash)
                    {
                        u.AcidDepositMilli = Math.Min(1500, u.AcidDepositMilli + ev.AcidDepositMilli);
                        u.AcidPotency = Math.Max(u.AcidPotency, ev.AcidPotency);
                    }
                    else
                    {
                        // BlastWave or AmmoCookOff spatial shockwave + thermal + morale
                        if (ev.HeatKj > 0)
                            InjectSurfaceHeat(ref u, ev.HeatKj / 3, 8500, isRadiativeLaser: false, "殉爆/冲击波热浪");
                        if (ev.OverpressureKpa > 0 || ev.FragEnergy > 0)
                            ApplyKineticStimulus(ref u, penMm: 0, keKj: 40, fragEnergy: ev.FragEnergy, overpressureKpa: ev.OverpressureKpa, "空间冲击波");
                        if (ev.MoraleDelta != 0)
                            u.MoralePermille = Math.Max(100, u.MoralePermille + ev.MoraleDelta);
                    }
                }
            }
            pendingEvents.Clear();
        }

        // =====================================================================
        // Pass 5: Logistics Rescue, Cooling, Winching, Repair & Supply Conservation
        // =====================================================================
        private void StepLogisticsPass()
        {
            for (int i = 0; i < UnitCount; i++)
            {
                ref PhysicsUnit truck = ref Units[i];
                if (truck.Alive == 0) continue;
                WeaponSpec wp = PhysicsModuleRegistry.GetWeapon(truck.Blueprint.Weapon);
                if (wp.IsLogisticsTool == 0) continue;

                // Pick rescue target if unassigned or already healthy
                int tId = truck.RescueTargetId;
                if (tId < 0 || tId >= UnitCount || !NeedsLogisticsHelp(in Units[tId]))
                {
                    tId = FindHighestNeedAlly(truck.Id, truck.Team);
                    truck.RescueTargetId = tId;
                }

                if (tId < 0)
                {
                    truck.IsRescuing = 0;
                    continue;
                }

                ref PhysicsUnit patient = ref Units[tId];
                Fix32 dist = FixVec2.Distance(truck.Pos, patient.Pos);
                if (dist > wp.RangeM)
                {
                    truck.HasMoveGoal = 1;
                    truck.MoveGoal = patient.Pos;
                    truck.IsRescuing = 0;
                    continue;
                }

                // In rescue range! Stop moving and operate crane / coolant / repairs
                truck.HasMoveGoal = 0;
                truck.IsRescuing = 1;
                EmitRender(PhysicsRenderEventType.LogisticsBeam, truck.Id, patient.Id, truck.Pos, patient.Pos, Fix32.Zero);

                // 1. Coolant: extinguish fire, wash acid, cool overheating engine
                if (truck.CoolantMilli > 0 && (patient.BurningFuelMilli > 0 || patient.AcidDepositMilli > 0 || patient.CoreTempDeciC > 600))
                {
                    int useCool = Math.Min(truck.CoolantMilli, 240);
                    truck.CoolantMilli -= useCool;
                    TotalCoolantUsedMilli += useCool;
                    patient.BurningFuelMilli = Math.Max(0, patient.BurningFuelMilli - 80);
                    patient.AcidDepositMilli = Math.Max(0, patient.AcidDepositMilli - 100);
                    CoolUnitTemperatures(ref patient, 260);
                    PushCausalLog(patient.Id, $"抢修车降温灭火并中和酸液(用冷却液{useCool}mL)");
                }

                // 2. Winch out of sand or un-tip overturned vehicle
                if (patient.MotionMode == MotionMode.Bogged || patient.SinkDepthMm > 0 || patient.MotionMode == MotionMode.Tipped)
                {
                    patient.SinkDepthMm = Math.Max(0, patient.SinkDepthMm - 28);
                    if (patient.MotionMode == MotionMode.Tipped)
                    {
                        patient.RollDegTenths = Math.Max(0, patient.RollDegTenths - 95);
                        if (patient.RollDegTenths == 0) patient.MotionMode = MotionMode.Grounded;
                    }
                    if (patient.SinkDepthMm == 0 && patient.MotionMode == MotionMode.Bogged)
                    {
                        patient.MotionMode = MotionMode.Grounded;
                        PushCausalLog(patient.Id, "被抢修车绞盘拖出流沙，恢复机动");
                    }
                }

                // 3. Physical component & armor repair (strict repair-part conservation!)
                if (truck.RepairParts > 0 && (patient.EngineHp < 1000 || patient.MobilityHp < 1000 || patient.TurretHp < 1000))
                {
                    int parts = Math.Min(truck.RepairParts, 3);
                    truck.RepairParts -= parts;
                    TotalRepairPartsUsed += parts;
                    int heal = parts * 24;
                    patient.EngineHp = Math.Min(1000, patient.EngineHp + heal);
                    patient.MobilityHp = Math.Min(1000, patient.MobilityHp + heal);
                    patient.TurretHp = Math.Min(1000, patient.TurretHp + heal);
                    patient.CrewHp = Math.Min(1000, patient.CrewHp + heal / 2);
                }

                // 4. Resupply Fuel & Ammo (strict mass conservation across trucks and recipients!)
                if (truck.FuelMilli > 40000 && patient.FuelMilli < patient.MaxFuelMilli)
                {
                    int xferFuel = Math.Min(2500, Math.Min(truck.FuelMilli - 40000, patient.MaxFuelMilli - patient.FuelMilli));
                    if (xferFuel > 0)
                    {
                        truck.FuelMilli -= xferFuel;
                        patient.FuelMilli += xferFuel;
                    }
                }
                if (truck.Ammo > 20 && patient.Ammo < patient.MaxAmmo)
                {
                    int xferAmmo = Math.Min(2, Math.Min(truck.Ammo - 20, patient.MaxAmmo - patient.Ammo));
                    if (xferAmmo > 0)
                    {
                        truck.Ammo -= xferAmmo;
                        patient.Ammo += xferAmmo;
                    }
                }
            }
        }

        private static bool NeedsLogisticsHelp(in PhysicsUnit u)
        {
            if (u.Alive == 0) return false;
            return u.BurningFuelMilli > 0
                || u.AcidDepositMilli > 0
                || u.CoreTempDeciC > 850
                || u.MotionMode == MotionMode.Bogged
                || u.MotionMode == MotionMode.Tipped
                || u.SinkDepthMm > 40
                || u.EngineHp < 950
                || u.MobilityHp < 950
                || u.FuelMilli < (u.MaxFuelMilli * 60) / 100;
        }

        private int FindHighestNeedAlly(int selfId, Team team)
        {
            int bestId = -1;
            int bestScore = -1;
            for (int i = 0; i < UnitCount; i++)
            {
                if (i == selfId || Units[i].Team != team || !NeedsLogisticsHelp(in Units[i])) continue;
                ref readonly PhysicsUnit u = ref Units[i];
                int score = (u.BurningFuelMilli > 0 ? 500 : 0)
                          + (u.MotionMode == MotionMode.Bogged || u.MotionMode == MotionMode.Tipped ? 400 : 0)
                          + (2000 - u.EngineHp - u.MobilityHp);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestId = i;
                }
            }
            return bestId;
        }

        // =====================================================================
        // Pass 6: Terramechanics (Bearing Pressure, Sink Depth, Drag vs Torque) & Movement
        // =====================================================================
        private void StepTerramechanicsAndMovePass()
        {
            for (int i = 0; i < UnitCount; i++)
            {
                ref PhysicsUnit u = ref Units[i];
                if (u.Alive == 0 || u.MotionMode == MotionMode.Airborne || u.MotionMode == MotionMode.Tipped || u.MotionMode == MotionMode.Wreck)
                {
                    u.Vel = FixVec2.Zero;
                    continue;
                }

                SurfaceType surf = Terrain.SampleAt(u.Pos);
                u.CurrentSurface = surf;
                SurfaceSpec sSpec = MaterialRegistry.GetSurface(surf);
                MobilitySpec mob = PhysicsModuleRegistry.GetMobility(u.Blueprint.Mobility);
                EngineSpec eng = PhysicsModuleRegistry.GetEngine(u.Blueprint.Engine);

                // Compute bearing pressure sink equilibrium while touching soft ground
                int bearing = Math.Max(15, sSpec.BearingCapacityKpa);
                int targetSinkMm = 0;
                if (u.Profile.GroundPressureKpa > bearing)
                {
                    targetSinkMm = ((u.Profile.GroundPressureKpa - bearing) * 120) / bearing;
                    if (targetSinkMm > 320) targetSinkMm = 320;
                }

                if (u.SinkDepthMm < targetSinkMm)
                {
                    // Moving tires dig in faster than static weight; tracks settle gently
                    int stepSink = (u.HasMoveGoal != 0 ? sSpec.SinkRateFactor : sSpec.SinkRateFactor / 2);
                    u.SinkDepthMm = Math.Min(targetSinkMm, u.SinkDepthMm + Math.Max(2, stepSink));
                }
                else if (u.SinkDepthMm > targetSinkMm)
                {
                    u.SinkDepthMm = Math.Max(targetSinkMm, u.SinkDepthMm - sSpec.SinkRecoveryMmPerTick);
                }

                RecomputeUnitDerivedCapabilities(ref u);

                if (u.HasMoveGoal == 0 || u.EffectiveSpeedPermille <= 0)
                {
                    u.Vel = FixVec2.Zero;
                    continue;
                }

                FixVec2 toGoal = u.MoveGoal - u.Pos;
                Fix32 dist = toGoal.Length();
                if (dist <= Fix32.One)
                {
                    u.Vel = FixVec2.Zero;
                    u.HasMoveGoal = 0;
                    continue;
                }

                FixVec2 dir = toGoal / dist;
                Fix32 speed = (mob.MaxSpeedMps * u.EffectiveSpeedPermille) / 1000;
                if (speed <= Fix32.FromMilli(150))
                {
                    u.Vel = FixVec2.Zero;
                    continue;
                }

                FixVec2 stepMove = dir * (speed * TickDt);
                if (stepMove.Length() >= dist)
                {
                    u.Pos = u.MoveGoal;
                    u.Vel = FixVec2.Zero;
                    u.HasMoveGoal = 0;
                }
                else
                {
                    u.Vel = dir * speed;
                    u.Pos = u.Pos + stepMove;
                    u.Yaw = Fix32.Atan2(dir.Z, dir.X);
                }

                int burn = Math.Min(u.FuelMilli, eng.FuelBurnPerTickMilli);
                u.FuelMilli -= burn;
                TotalFuelBurnedMilli += burn;
                // Normal driving warms core slightly
                if (u.CoreTempDeciC < 520) u.CoreTempDeciC += 2;
            }
        }

        private void RecomputeUnitDerivedCapabilities(ref PhysicsUnit u)
        {
            if (u.Alive == 0)
            {
                u.EffectiveTorquePct = 0;
                u.EffectiveSpeedPermille = 0;
                return;
            }

            EngineSpec eng = PhysicsModuleRegistry.GetEngine(u.Blueprint.Engine);
            MobilitySpec mob = PhysicsModuleRegistry.GetMobility(u.Blueprint.Mobility);
            SurfaceSpec sSpec = MaterialRegistry.GetSurface(u.CurrentSurface);

            // Thermal torque derating when engine overheats (CoreTempDeciC > OverheatStartDeciC -> down to 25%)
            int thermalFactor = 1000;
            if (u.CoreTempDeciC > eng.OverheatStartDeciC)
            {
                int span = Math.Max(200, eng.CriticalTempDeciC - eng.OverheatStartDeciC);
                int over = Math.Min(span, u.CoreTempDeciC - eng.OverheatStartDeciC);
                thermalFactor = 1000 - (over * 750) / span;
                if (thermalFactor < 250) thermalFactor = 250;
            }

            int fuelFactor = u.FuelMilli > 0 ? 1000 : 0;
            int effTorquePct = (u.EngineHp * thermalFactor) / 1000;
            effTorquePct = (effTorquePct * fuelFactor) / 1000;
            u.EffectiveTorquePct = effTorquePct;

            long effTractionN = ((long)eng.MaxTorqueN * mob.TractionPermille * effTorquePct) / 1000000L;
            effTractionN = (effTractionN * Math.Max(150, u.MobilityHp)) / 1000L;

            int dragPermille = sSpec.BaseDragPermille + (u.SinkDepthMm * sSpec.SinkDragPerMm);
            long weightN = (long)u.Profile.TotalMassKg * 10L;
            long resistN = (weightN * dragPermille) / 1000L;

            u.LastDragPermille = dragPermille;
            u.LastResistForceN = (int)Math.Min(int.MaxValue, resistN);
            u.LastTractionForceN = (int)Math.Min(int.MaxValue, effTractionN);

            if (u.MotionMode == MotionMode.Airborne || u.MotionMode == MotionMode.Tipped || u.MotionMode == MotionMode.Wreck)
            {
                u.EffectiveSpeedPermille = 0;
                return;
            }

            if (effTractionN <= resistN || u.MobilityHp <= 100)
            {
                if (u.SinkDepthMm >= 60 && u.MotionMode != MotionMode.Bogged)
                {
                    u.MotionMode = MotionMode.Bogged;
                    EmitRender(PhysicsRenderEventType.BoggedAlert, u.Id, -1, u.Pos, u.Pos, Fix32.Zero);
                    PushCausalLog(u.Id, $"接地{u.Profile.GroundPressureKpa}kPa > {sSpec.NameCn}({sSpec.BearingCapacityKpa}kPa), 阻力{resistN}N > 驱动{effTractionN}N -> 陷车停滞");
                }
                else if (u.CoreTempDeciC > eng.OverheatStartDeciC && u.MotionMode != MotionMode.Bogged && u.FuelMilli > 0)
                {
                    u.MotionMode = MotionMode.Bogged;
                    PushCausalLog(u.Id, $"过热({u.CoreTempDeciC / 10}C)致动力衰减至{effTorquePct / 10}%, 无力脱困陷车");
                }
                u.EffectiveSpeedPermille = 0;
                return;
            }

            if (u.MotionMode == MotionMode.Bogged && u.SinkDepthMm < 35)
                u.MotionMode = MotionMode.Grounded;

            // Net drive margin determines sustained speed fraction
            int marginPermille = (int)(((effTractionN - resistN) * 1000L) / Math.Max(1L, effTractionN));
            int mobFactor = Math.Min(1000, Math.Max(200, u.MobilityHp));
            int speedPct = (marginPermille * mobFactor) / 800;
            u.EffectiveSpeedPermille = Math.Min(1000, Math.Max(180, speedPct));
        }

        // =====================================================================
        // Deterministic Hashing & Lossless Dehydration/Rehydration Snapshot
        // =====================================================================
        public ulong ComputeStateHash()
        {
            ulong h = 14695981039346656037UL;
            const ulong P = 1099511628211UL;

            void Mix(long v)
            {
                unchecked
                {
                    h ^= (ulong)v;
                    h *= P;
                }
            }

            Mix(CurrentTick);
            Mix(Rng.State);
            Mix(UnitCount);
            Mix(Vortex.Active);
            Mix(Vortex.Pos.X.Raw);
            Mix(Vortex.Pos.Z.Raw);
            Mix(TotalAmmoFired);
            Mix(TotalFuelBurnedMilli);
            Mix(TotalRepairPartsUsed);
            Mix(TotalCoolantUsedMilli);

            for (int i = 0; i < UnitCount; i++)
            {
                ref readonly PhysicsUnit u = ref Units[i];
                Mix(u.Alive);
                Mix(u.Pos.X.Raw);
                Mix(u.Pos.Z.Raw);
                Mix(u.Altitude.Raw);
                Mix(u.RollDegTenths);
                Mix((byte)u.MotionMode);
                Mix(u.SinkDepthMm);
                Mix(u.EngineHp);
                Mix(u.MobilityHp);
                Mix(u.TurretHp);
                Mix(u.AmmoRackHp);
                Mix(u.CrewHp);
                Mix(u.CoreTempDeciC);
                Mix(u.AmmoRackTempDeciC);
                Mix(u.BurningFuelMilli);
                Mix(u.AcidDepositMilli);
                Mix(u.Ammo);
                Mix(u.FuelMilli);
                Mix(u.RepairParts);
                Mix(u.CoolantMilli);
                Mix(u.Layer0.ThicknessDeciMm);
                Mix(u.Layer0.IntegrityPermille);
                Mix(u.Layer1.ThicknessDeciMm);
                Mix(u.Layer1.IntegrityPermille);
                Mix(u.Layer2.ThicknessDeciMm);
                Mix(u.Layer2.IntegrityPermille);
                Mix(u.Layer2.Passivated);
            }
            return h;
        }

        public byte[] SaveStateBytes()
        {
            using (var ms = new MemoryStream(8192))
            {
                using (var ds = new DeflateStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                using (var bw = new BinaryWriter(ds, Encoding.UTF8))
                {
                    bw.Write(0x44575048u); // "DWPH"
                    bw.Write(1);           // version
                    bw.Write(CurrentTick);
                    bw.Write(Rng.State);
                    bw.Write(Terrain.Width);
                    bw.Write(Terrain.Height);
                    bw.Write(Terrain.OriginX.Raw);
                    bw.Write(Terrain.OriginZ.Raw);
                    bw.Write(Terrain.CellSize.Raw);
                    bw.Write(Terrain.Surfaces.Length);
                    bw.Write(Terrain.Surfaces);

                    bw.Write(Vortex.Active);
                    bw.Write(Vortex.Pos.X.Raw);
                    bw.Write(Vortex.Pos.Z.Raw);
                    bw.Write(Vortex.Vel.X.Raw);
                    bw.Write(Vortex.Vel.Z.Raw);
                    bw.Write(Vortex.CoreRadiusM.Raw);
                    bw.Write(Vortex.OuterRadiusM.Raw);
                    bw.Write(Vortex.MaxWindSpeedMps);
                    bw.Write(Vortex.UpdraftFactorPermille);

                    bw.Write(InitialTotalAmmo);
                    bw.Write(TotalAmmoFired);
                    bw.Write(InitialTotalFuelMilli);
                    bw.Write(TotalFuelBurnedMilli);
                    bw.Write(InitialTotalRepairParts);
                    bw.Write(TotalRepairPartsUsed);
                    bw.Write(InitialTotalCoolantMilli);
                    bw.Write(TotalCoolantUsedMilli);

                    bw.Write(UnitCount);
                    for (int i = 0; i < UnitCount; i++)
                    {
                        ref readonly PhysicsUnit u = ref Units[i];
                        bw.Write(u.Id);
                        bw.Write((byte)u.Team);
                        bw.Write(u.Label ?? "");
                        bw.Write((byte)u.Blueprint.Chassis);
                        bw.Write((byte)u.Blueprint.Mobility);
                        bw.Write((byte)u.Blueprint.Engine);
                        bw.Write((byte)u.Blueprint.Weapon);
                        bw.Write((byte)u.Blueprint.ArmorPreset);
                        bw.Write(u.Pos.X.Raw);
                        bw.Write(u.Pos.Z.Raw);
                        bw.Write(u.Vel.X.Raw);
                        bw.Write(u.Vel.Z.Raw);
                        bw.Write(u.Altitude.Raw);
                        bw.Write(u.VerticalVel.Raw);
                        bw.Write(u.Yaw.Raw);
                        bw.Write(u.RollDegTenths);
                        bw.Write((byte)u.MotionMode);
                        bw.Write(u.SinkDepthMm);
                        bw.Write(u.HasMoveGoal);
                        bw.Write(u.MoveGoal.X.Raw);
                        bw.Write(u.MoveGoal.Z.Raw);
                        bw.Write(u.TargetUnitId);

                        WriteLayer(bw, in u.Layer0);
                        WriteLayer(bw, in u.Layer1);
                        WriteLayer(bw, in u.Layer2);

                        bw.Write(u.EngineHp);
                        bw.Write(u.MobilityHp);
                        bw.Write(u.TurretHp);
                        bw.Write(u.AmmoRackHp);
                        bw.Write(u.CrewHp);
                        bw.Write(u.Alive);
                        bw.Write(u.MoralePermille);
                        bw.Write(u.CoreTempDeciC);
                        bw.Write(u.AmmoRackTempDeciC);
                        bw.Write(u.BurningFuelMilli);
                        bw.Write(u.AcidDepositMilli);
                        bw.Write(u.AcidPotency);
                        bw.Write(u.RadiationAcc);
                        bw.Write(u.Ammo);
                        bw.Write(u.MaxAmmo);
                        bw.Write(u.FuelMilli);
                        bw.Write(u.MaxFuelMilli);
                        bw.Write(u.RepairParts);
                        bw.Write(u.MaxRepairParts);
                        bw.Write(u.CoolantMilli);
                        bw.Write(u.MaxCoolantMilli);
                        bw.Write(u.ReloadTicks);
                        bw.Write(u.RescueTargetId);
                        bw.Write(u.IsRescuing);
                    }
                }
                return ms.ToArray();
            }
        }

        private static void WriteLayer(BinaryWriter bw, in ArmorLayerState l)
        {
            bw.Write((byte)l.Material);
            bw.Write(l.MaxThicknessDeciMm);
            bw.Write(l.ThicknessDeciMm);
            bw.Write(l.IntegrityPermille);
            bw.Write(l.TempDeciC);
            bw.Write(l.Passivated);
        }

        private static ArmorLayerState ReadLayer(BinaryReader br)
        {
            return new ArmorLayerState
            {
                Material = (MaterialId)br.ReadByte(),
                MaxThicknessDeciMm = br.ReadInt32(),
                ThicknessDeciMm = br.ReadInt32(),
                IntegrityPermille = br.ReadInt32(),
                TempDeciC = br.ReadInt32(),
                Passivated = br.ReadByte()
            };
        }

        public static PhysicsWorld LoadStateBytes(byte[] bytes)
        {
            using (var ms = new MemoryStream(bytes))
            using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
            using (var br = new BinaryReader(ds, Encoding.UTF8))
            {
                uint magic = br.ReadUInt32();
                int ver = br.ReadInt32();
                if (magic != 0x44575048u || ver != 1)
                    throw new InvalidDataException("Invalid PhysicsWorld snapshot header");

                int tick = br.ReadInt32();
                uint rngState = br.ReadUInt32();
                int w = br.ReadInt32();
                int h = br.ReadInt32();
                Fix32 ox = Fix32.FromRaw(br.ReadInt32());
                Fix32 oz = Fix32.FromRaw(br.ReadInt32());
                Fix32 cs = Fix32.FromRaw(br.ReadInt32());
                int surfLen = br.ReadInt32();
                byte[] surfBytes = br.ReadBytes(surfLen);

                var terrain = new PhysicsTerrainField(w, h, ox, oz, cs);
                Array.Copy(surfBytes, terrain.Surfaces, Math.Min(surfLen, terrain.Surfaces.Length));
                var pw = new PhysicsWorld(terrain, rngState);
                pw.CurrentTick = tick;
                pw.Rng.State = rngState;

                pw.Vortex = new TornadoVortex
                {
                    Active = br.ReadByte(),
                    Pos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                    Vel = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                    CoreRadiusM = Fix32.FromRaw(br.ReadInt32()),
                    OuterRadiusM = Fix32.FromRaw(br.ReadInt32()),
                    MaxWindSpeedMps = br.ReadInt32(),
                    UpdraftFactorPermille = br.ReadInt32()
                };

                pw.InitialTotalAmmo = br.ReadInt64();
                pw.TotalAmmoFired = br.ReadInt64();
                pw.InitialTotalFuelMilli = br.ReadInt64();
                pw.TotalFuelBurnedMilli = br.ReadInt64();
                pw.InitialTotalRepairParts = br.ReadInt64();
                pw.TotalRepairPartsUsed = br.ReadInt64();
                pw.InitialTotalCoolantMilli = br.ReadInt64();
                pw.TotalCoolantUsedMilli = br.ReadInt64();

                pw.UnitCount = br.ReadInt32();
                for (int i = 0; i < pw.UnitCount; i++)
                {
                    int id = br.ReadInt32();
                    Team tm = (Team)br.ReadByte();
                    string lbl = br.ReadString();
                    var bp = VehicleBlueprint.CreatePreset(
                        (ChassisModuleId)br.ReadByte(),
                        (MobilityModuleId)br.ReadByte(),
                        (EngineModuleId)br.ReadByte(),
                        (TurretWeaponModuleId)br.ReadByte(),
                        (ArmorPresetId)br.ReadByte());
                    var u = new PhysicsUnit
                    {
                        Id = id,
                        Team = tm,
                        Label = lbl,
                        Blueprint = bp,
                        Profile = PhysicsModuleRegistry.ComputeProfile(in bp),
                        Pos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        Vel = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        Altitude = Fix32.FromRaw(br.ReadInt32()),
                        VerticalVel = Fix32.FromRaw(br.ReadInt32()),
                        Yaw = Fix32.FromRaw(br.ReadInt32()),
                        RollDegTenths = br.ReadInt32(),
                        MotionMode = (MotionMode)br.ReadByte(),
                        SinkDepthMm = br.ReadInt32(),
                        HasMoveGoal = br.ReadByte(),
                        MoveGoal = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        TargetUnitId = br.ReadInt32(),
                        Layer0 = ReadLayer(br),
                        Layer1 = ReadLayer(br),
                        Layer2 = ReadLayer(br),
                        EngineHp = br.ReadInt32(),
                        MobilityHp = br.ReadInt32(),
                        TurretHp = br.ReadInt32(),
                        AmmoRackHp = br.ReadInt32(),
                        CrewHp = br.ReadInt32(),
                        Alive = br.ReadByte(),
                        MoralePermille = br.ReadInt32(),
                        CoreTempDeciC = br.ReadInt32(),
                        AmmoRackTempDeciC = br.ReadInt32(),
                        BurningFuelMilli = br.ReadInt32(),
                        AcidDepositMilli = br.ReadInt32(),
                        AcidPotency = br.ReadInt32(),
                        RadiationAcc = br.ReadInt32(),
                        Ammo = br.ReadInt32(),
                        MaxAmmo = br.ReadInt32(),
                        FuelMilli = br.ReadInt32(),
                        MaxFuelMilli = br.ReadInt32(),
                        RepairParts = br.ReadInt32(),
                        MaxRepairParts = br.ReadInt32(),
                        CoolantMilli = br.ReadInt32(),
                        MaxCoolantMilli = br.ReadInt32(),
                        ReloadTicks = br.ReadInt32(),
                        RescueTargetId = br.ReadInt32(),
                        IsRescuing = br.ReadByte(),
                        LastCausalReason = "重水复苏恢复"
                    };
                    u.StealthEffective = u.Layer0.IsIntact ? MaterialRegistry.GetMaterial(u.Layer0.Material).StealthBonus : 0;
                    pw.Units[i] = u;
                    pw.RecomputeUnitDerivedCapabilities(ref pw.Units[i]);
                }
                pw.LastStateHash = pw.ComputeStateHash();
                return pw;
            }
        }
    }
}
