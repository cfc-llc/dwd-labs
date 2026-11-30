using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Dwd.SimCore
{
    /// <summary>
    /// Engine-independent deterministic 20 Hz RTS simulation world.
    /// Command-in / Pull-Snapshot-out / Event-buffer-out.
    /// </summary>
    public sealed partial class SimWorld
    {
        public readonly SimConfig Config;
        public readonly SimMapGrid Map;
        public readonly FlowFieldCache FlowFields;
        public readonly SpatialGrid Spatial;

        public SimRng Rng;
        public int CurrentTick { get; private set; }
        public ulong LastStateHash { get; private set; }

        public TankState[] Tanks { get; private set; }
        public int TankCount { get; private set; }

        public const int MaxBikes = 32;
        public BikeState[] Bikes { get; private set; }
        public int BikeCount { get; private set; }

        public const int MaxCraters = 256;
        public SimCrater[] Craters { get; private set; }
        public int CraterCount { get; private set; }

        public const int MaxOutposts = 8;
        public OutpostState[] Outposts { get; private set; }
        public int OutpostCount { get; private set; }
        public int BlueTickets { get; private set; }
        public int RedTickets { get; private set; }
        public byte WinnerTeam { get; private set; }  // 0=None, 1=Blue, 2=Red
        public byte WinReason { get; private set; }   // 0=None, 1=Tickets, 2=Annihilation
        public long TotalAmmoFired { get; private set; }
        public long TotalFuelBurnedMilli { get; private set; }

        public struct CoverObstacle
        {
            public FixVec2 Pos;
            public Fix32 Radius;
        }
        private readonly List<CoverObstacle> coverObstacles = new List<CoverObstacle>(16);

        public ProjectileState[] Projectiles { get; private set; }
        public int MaxProjectiles => Projectiles.Length;

        public TankSnapshot[] PrevTankSnapshots { get; private set; }
        public TankSnapshot[] CurrTankSnapshots { get; private set; }
        public BikeSnapshot[] PrevBikeSnapshots { get; private set; }
        public BikeSnapshot[] CurrBikeSnapshots { get; private set; }
        public ProjectileSnapshot[] PrevProjectileSnapshots { get; private set; }
        public ProjectileSnapshot[] CurrProjectileSnapshots { get; private set; }

        private readonly List<SimCommand> commandQueue = new List<SimCommand>(128);
        private readonly List<SimEvent> eventBuffer = new List<SimEvent>(128);
        private readonly int[] queryBuffer;
        private readonly FixVec2[] rawSlotBuffer;
        private readonly FixVec2[] slotBuffer;
        private readonly byte[] roleBuffer;
        private readonly FixVec2[] preStepPos;
        private readonly byte[] wallContactTicks;
        private readonly FixVec2[] prevStepDelta;
        private readonly FixVec2[] oscWindowAnchor;
        private readonly Fix32[] oscPathAccum;
        private readonly byte[] oscWindowTick;
        private readonly byte[] oscReversalCount;
        private readonly byte[] calmHoldTicks;
        private readonly sbyte[] bypassSide;
        private readonly byte[] bypassHoldTicks;
        private readonly byte[] bikeSeekStuckTicks;
        private readonly byte[] bikeIgnoreCooldown;
        public Func<Fix32, Fix32, Fix32> GroundHeightSampler;
        private int nextCommandSeq = 1;
        private int projectileCursor;
        private int QueryCap => TankCount > 256 ? 64 : queryBuffer.Length;

        public SimWorld(SimMapGrid map, SimConfig config, uint seed = 0x13579BDFu, int maxTanks = 128, int maxProjectiles = 256)
        {
            Map = map ?? throw new ArgumentNullException(nameof(map));
            Config = config;
            Rng = new SimRng(seed);

            FlowFields = new FlowFieldCache(Map);
            Fix32 worldW = Map.CellSize * Map.Width;
            Fix32 worldH = Map.CellSize * Map.Height;
            Spatial = new SpatialGrid(Map.OriginX, Map.OriginZ, worldW, worldH, Fix32.FromInt(8), maxTanks);

            int bufCap = Math.Max(256, maxTanks);
            queryBuffer = new int[bufCap];
            rawSlotBuffer = new FixVec2[bufCap];
            slotBuffer = new FixVec2[bufCap];
            roleBuffer = new byte[bufCap];

            Tanks = new TankState[maxTanks];
            preStepPos = new FixVec2[maxTanks];
            wallContactTicks = new byte[maxTanks];
            prevStepDelta = new FixVec2[maxTanks];
            oscWindowAnchor = new FixVec2[maxTanks];
            oscPathAccum = new Fix32[maxTanks];
            oscWindowTick = new byte[maxTanks];
            oscReversalCount = new byte[maxTanks];
            calmHoldTicks = new byte[maxTanks];
            bypassSide = new sbyte[maxTanks];
            bypassHoldTicks = new byte[maxTanks];
            bikeSeekStuckTicks = new byte[maxTanks];
            bikeIgnoreCooldown = new byte[maxTanks];
            PrevTankSnapshots = new TankSnapshot[maxTanks];
            CurrTankSnapshots = new TankSnapshot[maxTanks];

            Bikes = new BikeState[MaxBikes];
            PrevBikeSnapshots = new BikeSnapshot[MaxBikes];
            CurrBikeSnapshots = new BikeSnapshot[MaxBikes];
            for (int i = 0; i < MaxBikes; i++)
            {
                Bikes[i].Id = i;
                Bikes[i].RiderUnitId = -1;
                Bikes[i].ReservedByUnitId = -1;
            }

            Projectiles = new ProjectileState[maxProjectiles];
            PrevProjectileSnapshots = new ProjectileSnapshot[maxProjectiles];
            CurrProjectileSnapshots = new ProjectileSnapshot[maxProjectiles];
            for (int i = 0; i < maxProjectiles; i++) Projectiles[i].Id = i;

            Craters = new SimCrater[MaxCraters];
            CraterCount = 0;

            Outposts = new OutpostState[MaxOutposts];
            OutpostCount = 0;
            BlueTickets = 500;
            RedTickets = 500;
            WinnerTeam = 0;
            WinReason = 0;

            LastStateHash = ComputeStateHash();
        }

        public int SpawnTank(Team team, FixVec2 pos, Fix32 facingRad)
        {
            return SpawnUnit(UnitKind.Tank, team, pos, facingRad);
        }

        public int SpawnUnit(UnitKind kind, Team team, FixVec2 pos, Fix32 facingRad)
        {
            if (TankCount >= Tanks.Length) throw new InvalidOperationException("Unit capacity exceeded");
            int id = TankCount++;
            wallContactTicks[id] = 0;
            prevStepDelta[id] = FixVec2.Zero;
            oscWindowAnchor[id] = pos;
            oscPathAccum[id] = Fix32.Zero;
            oscWindowTick[id] = 0;
            oscReversalCount[id] = 0;
            calmHoldTicks[id] = 0;
            bypassSide[id] = 0;
            bypassHoldTicks[id] = 0;
            bikeSeekStuckTicks[id] = 0;
            bikeIgnoreCooldown[id] = 0;
            if (kind != UnitKind.Drone)
            {
                int cx = Map.WorldToCellX(pos.X);
                int cz = Map.WorldToCellZ(pos.Z);
                bool wade = kind == UnitKind.Tank && Config.AllowTankWading;
                if (Map.IsBlocked(cx, cz, wade) && Map.FindNearestWalkableCell(cx, cz, 20, wade, out int wx, out int wz))
                {
                    pos = Map.CellCenterWorld(wx, wz);
                }
            }

            int maxHp = kind == UnitKind.Tank ? Config.TankMaxHp
                : (kind == UnitKind.Drone ? 32 : (kind == UnitKind.Rifleman ? 45 : 35));
            Fix32 normAng = Fix32.NormalizeAngle(facingRad);
            Tanks[id] = new TankState
            {
                Id = id,
                Team = team,
                Kind = kind,
                Alive = 1,
                Pos = pos,
                Vel = FixVec2.Zero,
                HullAngle = normAng,
                HullAngVel = Fix32.Zero,
                TurretAngle = normAng,
                Hp = maxHp,
                MaxHp = maxHp,
                ReloadTicks = 0,
                OrderType = OrderType.None,
                OrderTargetPos = pos,
                AssignedGoalPos = pos,
                FlowGoalPos = pos,
                TacticalAnchor = pos,
                HasTacticalAnchor = 0,
                TacticalRole = 0,
                HomePos = pos,
                OrderTargetId = -1,
                LastAttackerId = -1,
                TrackDist = Fix32.Zero,
                Arrived = 1,
                StuckTicks = 0,
                LastProgressPos = pos,
                ProgressCheckTicks = 0,
                IsFiring = 0,
                AimTargetPos = pos,
                Cover = CoverKind.None,
                IsProne = 0,
                MountedBikeId = -1,
                TargetBikeId = -1,
                CoverGoalPos = pos,
                HasCoverGoal = 0,
                CoverEvalCooldown = 0,
                Altitude = kind == UnitKind.Drone ? Fix32.FromInt(14) : Fix32.Zero,
                VerticalVel = Fix32.Zero,
                AccelX = Fix32.Zero,
                AccelZ = Fix32.Zero,
                EvadeTicks = 0,
                IsWading = 0,
                AoeDisperseTicks = 0,
                AoeDisperseDir = FixVec2.Zero,
                SquadId = -1,
                SquadSlot = 0,
                CachedEnemyId = -1,
                CachedEnemyAge = 0,
                Ammo = kind == UnitKind.Tank ? 24 : (kind == UnitKind.Rifleman ? 60 : (kind == UnitKind.Sniper ? 20 : 4)),
                MaxAmmo = kind == UnitKind.Tank ? 24 : (kind == UnitKind.Rifleman ? 60 : (kind == UnitKind.Sniper ? 20 : 4)),
                FuelMilli = kind == UnitKind.Tank ? 100000 : (kind == UnitKind.Drone ? 60000 : 0),
                MaxFuelMilli = kind == UnitKind.Tank ? 100000 : (kind == UnitKind.Drone ? 60000 : 0),
                MobilityDamagePct = 0,
                SupplyCargo = 0
            };

            CaptureSnapshot(id, ref PrevTankSnapshots[id]);
            CaptureSnapshot(id, ref CurrTankSnapshots[id]);
            LastStateHash = ComputeStateHash();
            return id;
        }

        public void RegisterCoverObstacle(FixVec2 pos, Fix32 radius)
        {
            coverObstacles.Add(new CoverObstacle { Pos = pos, Radius = radius });
        }

        public void RegisterDefaultCoverBoulders()
        {
            coverObstacles.Clear();
            coverObstacles.Add(new CoverObstacle { Pos = new FixVec2(Fix32.FromMilli(-30400), Fix32.FromMilli(-46800)), Radius = Fix32.FromMilli(850) });
            coverObstacles.Add(new CoverObstacle { Pos = new FixVec2(Fix32.FromMilli(-22500), Fix32.FromMilli(-46800)), Radius = Fix32.FromMilli(850) });
            coverObstacles.Add(new CoverObstacle { Pos = new FixVec2(Fix32.FromMilli(-22200), Fix32.FromMilli(-68200)), Radius = Fix32.FromMilli(850) });
            coverObstacles.Add(new CoverObstacle { Pos = new FixVec2(Fix32.FromMilli(12200),  Fix32.FromMilli(7200)),   Radius = Fix32.FromMilli(850) });
        }

        private Fix32 SampleGroundHeight(FixVec2 pos) =>
            GroundHeightSampler != null ? GroundHeightSampler(pos.X, pos.Z) : Fix32.Zero;

        public int SpawnBike(FixVec2 pos, Fix32 yaw)
        {
            if (BikeCount >= MaxBikes) return -1;
            int cx = Map.WorldToCellX(pos.X);
            int cz = Map.WorldToCellZ(pos.Z);
            if (Map.IsBlocked(cx, cz) && Map.FindNearestWalkableCell(cx, cz, 12, out int wx, out int wz))
                pos = Map.CellCenterWorld(wx, wz);

            int id = BikeCount++;
            Fix32 gY = SampleGroundHeight(pos);
            Bikes[id] = new BikeState
            {
                Id = id,
                Active = 1,
                Pos = pos,
                Vel = FixVec2.Zero,
                Yaw = Fix32.NormalizeAngle(yaw),
                WorldY = gY,
                VerticalVel = Fix32.Zero,
                PitchRad = Fix32.Zero,
                RollRad = Fix32.Zero,
                Airborne = 0,
                GroundInit = (byte)(GroundHeightSampler != null ? 1 : 0),
                RiderUnitId = -1,
                ReservedByUnitId = -1,
                WheelDist = Fix32.Zero
            };
            CaptureBikeSnapshot(id, ref PrevBikeSnapshots[id]);
            CaptureBikeSnapshot(id, ref CurrBikeSnapshots[id]);
            LastStateHash = ComputeStateHash();
            return id;
        }

        public void SpawnMapEMotos(int midCount = 10)
        {
            var bikeRng = new SimRng(Rng.State ^ 0x517CC1B7u);
            Fix32 blueFacing = Fix32.FromRaw(51471);
            Fix32 redFacing = Fix32.FromRaw(-154415);

            FixVec2[] blueStaging =
            {
                new FixVec2(Fix32.FromInt(-56), Fix32.FromInt(-78)),
                new FixVec2(Fix32.FromInt(-36), Fix32.FromInt(-78)),
                new FixVec2(Fix32.FromInt(-22), Fix32.FromInt(-66)),
                new FixVec2(Fix32.FromInt(-62), Fix32.FromInt(-66)),
            };
            for (int i = 0; i < blueStaging.Length; i++)
                SpawnBike(blueStaging[i], blueFacing);

            // Dedicated Blue test bike lined up straight west of the wasteland stunt ramp (x = -7..+3, z = -86)
            SpawnBike(new FixVec2(Fix32.FromInt(-25), Fix32.FromInt(-86)), Fix32.Zero);

            FixVec2[] redStaging =
            {
                new FixVec2(Fix32.FromInt(20), Fix32.FromInt(13)),
                new FixVec2(Fix32.FromInt(40), Fix32.FromInt(13)),
                new FixVec2(Fix32.FromInt(12), Fix32.FromInt(1)),
                new FixVec2(Fix32.FromInt(52), Fix32.FromInt(1)),
            };
            for (int i = 0; i < redStaging.Length; i++)
                SpawnBike(redStaging[i], redFacing);

            int spawned = 0;
            int attempts = 0;
            while (spawned < midCount && BikeCount < MaxBikes && attempts < 240)
            {
                attempts++;
                int rx = -80 + bikeRng.NextInt(0, 156);
                int rz = -85 + bikeRng.NextInt(0, 125);
                FixVec2 cand = FixVec2.FromInts(rx, rz);
                int cx = Map.WorldToCellX(cand.X);
                int cz = Map.WorldToCellZ(cand.Z);
                if (Map.IsBlocked(cx, cz)) continue;

                bool tooClose = false;
                for (int b = 0; b < BikeCount; b++)
                {
                    if (FixVec2.Distance(cand, Bikes[b].Pos) < Fix32.FromInt(11)) { tooClose = true; break; }
                }
                if (tooClose) continue;
                for (int u = 0; u < TankCount; u++)
                {
                    if (FixVec2.Distance(cand, Tanks[u].Pos) < Fix32.FromInt(5)) { tooClose = true; break; }
                }
                if (tooClose) continue;

                Fix32 yaw = Fix32.FromMilli(bikeRng.NextInt(0, 6283) - 3141);
                SpawnBike(cand, yaw);
                spawned++;
            }
        }

        public void SpawnCombinedArmsInfantry()
        {
            RegisterDefaultCoverBoulders();

            // Blue SW staging alongside Blue Object 279 tanks (facing NE +45 deg)
            Fix32 blueFacing = Fix32.FromRaw(51471);
            int[] bx1 = { -58, -50, -42, -34 };
            for (int i = 0; i < bx1.Length; i++)
                SpawnUnit(UnitKind.Rifleman, Team.Blue, new FixVec2(Fix32.FromInt(bx1[i]), Fix32.FromInt(-75)), blueFacing);
            int[] bx2 = { -54, -46, -38, -30 };
            for (int i = 0; i < bx2.Length; i++)
                SpawnUnit(UnitKind.Rifleman, Team.Blue, new FixVec2(Fix32.FromInt(bx2[i]), Fix32.FromInt(-71)), blueFacing);

            SpawnUnit(UnitKind.Sniper, Team.Blue, new FixVec2(Fix32.FromInt(-64), Fix32.FromInt(-73)), blueFacing);
            SpawnUnit(UnitKind.Sniper, Team.Blue, new FixVec2(Fix32.FromInt(-60), Fix32.FromInt(-69)), blueFacing);
            SpawnUnit(UnitKind.Sniper, Team.Blue, new FixVec2(Fix32.FromInt(-26), Fix32.FromInt(-74)), blueFacing);
            SpawnUnit(UnitKind.Sniper, Team.Blue, new FixVec2(Fix32.FromInt(-24), Fix32.FromInt(-70)), blueFacing);

            // Red NE staging alongside Red Object 279 tanks (facing SW -135 deg)
            Fix32 redFacing = Fix32.FromRaw(-154415);
            int[] rx1 = { 22, 30, 38, 46 };
            for (int i = 0; i < rx1.Length; i++)
                SpawnUnit(UnitKind.Rifleman, Team.Red, new FixVec2(Fix32.FromInt(rx1[i]), Fix32.FromInt(10)), redFacing);
            int[] rx2 = { 18, 26, 34, 42 };
            for (int i = 0; i < rx2.Length; i++)
                SpawnUnit(UnitKind.Rifleman, Team.Red, new FixVec2(Fix32.FromInt(rx2[i]), Fix32.FromInt(6)), redFacing);

            SpawnUnit(UnitKind.Sniper, Team.Red, new FixVec2(Fix32.FromInt(14), Fix32.FromInt(9)), redFacing);
            SpawnUnit(UnitKind.Sniper, Team.Red, new FixVec2(Fix32.FromInt(14), Fix32.FromInt(4)), redFacing);
            SpawnUnit(UnitKind.Sniper, Team.Red, new FixVec2(Fix32.FromInt(50), Fix32.FromInt(9)), redFacing);
            SpawnUnit(UnitKind.Sniper, Team.Red, new FixVec2(Fix32.FromInt(48), Fix32.FromInt(5)), redFacing);

            // Dedicated Blue scout right behind the ramp runway bike (-25, -86) for jump testing
            SpawnUnit(UnitKind.Rifleman, Team.Blue, new FixVec2(Fix32.FromInt(-27), Fix32.FromInt(-86)), Fix32.Zero);

            SpawnMapEMotos(10);
        }

        public void SpawnDefaultDrones()
        {
            Fix32 blueFacing = Fix32.FromMilli(785);
            Fix32 redFacing = Fix32.FromMilli(-2356);
            SpawnUnit(UnitKind.Drone, Team.Blue, new FixVec2(Fix32.FromInt(-44), Fix32.FromInt(-60)), blueFacing);
            SpawnUnit(UnitKind.Drone, Team.Blue, new FixVec2(Fix32.FromInt(-30), Fix32.FromInt(-66)), blueFacing);
            SpawnUnit(UnitKind.Drone, Team.Red, new FixVec2(Fix32.FromInt(24), Fix32.FromInt(12)), redFacing);
            SpawnUnit(UnitKind.Drone, Team.Red, new FixVec2(Fix32.FromInt(40), Fix32.FromInt(14)), redFacing);
        }

        public int AddCrater(FixVec2 pos, Fix32 radius, Fix32 depth)
        {
            int idx = CraterCount < MaxCraters ? CraterCount++ : (CraterCount % MaxCraters);
            Craters[idx] = new SimCrater
            {
                Id = idx,
                Pos = pos,
                Radius = radius,
                Depth = depth,
                CreatedTick = CurrentTick
            };
            eventBuffer.Add(new SimEvent
            {
                Tick = CurrentTick,
                Type = SimEventType.CraterCreated,
                Team = Team.Blue,
                UnitKind = UnitKind.Drone,
                OtherUnitKind = UnitKind.Tank,
                UnitId = idx,
                OtherUnitId = -1,
                Pos = pos,
                Angle = radius
            });
            return idx;
        }

        /// <summary>
        /// Shared deterministic smooth-min multi-crater height field (Unity & Godot use identical math).
        /// Overlaps blend naturally with a compacted-soil depth cap and newer craters shave overlapped old rims.
        /// </summary>
        public static float EvaluateCraterHeightOffset(SimCrater[] craters, int count, float simX, float simZ, out float scorchWeight)
        {
            scorchWeight = 0f;
            if (craters == null || count <= 0) return 0f;

            const float kSmooth = 0.34f;
            const float maxTotalDepth = 1.65f;
            float mergedDig = 0f; // negative value
            float rawRim = 0f;
            float insideMask = 0f;
            bool anyDig = false;

            for (int i = 0; i < count; i++)
            {
                float cx = craters[i].Pos.X.Raw / 65536f;
                float cz = craters[i].Pos.Z.Raw / 65536f;
                float r = craters[i].Radius.Raw / 65536f;
                float d = craters[i].Depth.Raw / 65536f;
                if (r <= 0.1f) continue;

                float dx = simX - cx;
                float dz = simZ - cz;
                float distSq = dx * dx + dz * dz;
                float maxR = r * 1.48f;
                if (distSq >= maxR * maxR) continue;

                float dist = (float)Math.Sqrt(distSq);
                float u = dist / r;

                if (u < 1.0f)
                {
                    float t = 1f - u * u;
                    float bowl = -d * t * (0.45f + 0.55f * t);
                    if (!anyDig)
                    {
                        mergedDig = bowl;
                        anyDig = true;
                    }
                    else
                    {
                        // Polynomial smooth-min so overlapping craters merge cleanly instead of stacking linearly
                        float h = Math.Max(kSmooth - Math.Abs(mergedDig - bowl), 0f) / kSmooth;
                        mergedDig = Math.Min(mergedDig, bowl) - h * h * kSmooth * 0.25f;
                    }
                    float inM = Math.Min(1f, Math.Max(0f, (1.0f - u) / 0.35f));
                    if (inM > insideMask) insideMask = inM;
                }

                // Raised ejecta rim around u in [0.85, 1.45]
                if (u > 0.78f && u < 1.46f)
                {
                    float ru = (u - 1.08f) / 0.32f;
                    float bell = (float)Math.Exp(-ru * ru * 2.4f);
                    float rimH = d * 0.20f * bell;
                    if (rimH > rawRim) rawRim = rimH;
                }

                float sc = Math.Min(1f, Math.Max(0f, 1.25f - u));
                if (sc > scorchWeight) scorchWeight = sc;
            }

            if (mergedDig < -maxTotalDepth)
                mergedDig = -maxTotalDepth;

            // Shave old rims where another crater excavated them
            float finalRim = rawRim * (1f - insideMask * 0.92f);
            return mergedDig + finalRim;
        }

        Fix32 GetUnitRadius(UnitKind k) => k == UnitKind.Tank ? Config.TankRadius : (k == UnitKind.Drone ? Fix32.FromMilli(1100) : Fix32.FromMilli(850));
        Fix32 GetUnitSpeed(UnitKind k) => k == UnitKind.Tank ? Config.TankSpeed : (k == UnitKind.Drone ? Fix32.FromInt(14) : (k == UnitKind.Rifleman ? Fix32.FromMilli(3600) : Fix32.FromMilli(2700)));
        Fix32 GetForestSpeedMul(UnitKind k) => k == UnitKind.Tank ? Config.ForestSpeedMultiplier : (k == UnitKind.Rifleman ? Fix32.FromMilli(850) : Fix32.FromMilli(880));
        Fix32 GetAttackRange(UnitKind k) => k == UnitKind.Tank ? Config.AttackRange : (k == UnitKind.Drone ? Fix32.FromInt(36) : (k == UnitKind.Rifleman ? Fix32.FromInt(38) : Fix32.FromInt(66)));
        int GetReloadTicks(UnitKind k) => k == UnitKind.Tank ? Config.ReloadTicks : (k == UnitKind.Drone ? 240 : (k == UnitKind.Rifleman ? 10 : 44));
        Fix32 GetProjectileSpeed(UnitKind k) => k == UnitKind.Tank ? Config.ProjectileSpeed : (k == UnitKind.Drone ? Fix32.FromInt(12) : (k == UnitKind.Rifleman ? Fix32.FromInt(105) : Fix32.FromInt(155)));
        int GetProjectileDamage(UnitKind k) => k == UnitKind.Tank ? Config.ProjectileDamage : (k == UnitKind.Drone ? 110 : (k == UnitKind.Rifleman ? 6 : 22));
        int GetProjectileLifeTicks(UnitKind k) => k == UnitKind.Tank ? Config.ProjectileLifeTicks : (k == UnitKind.Drone ? 80 : (k == UnitKind.Rifleman ? 10 : 12));

        public void EnqueueCommand(SimCommand cmd)
        {
            if (cmd.ExecuteTick <= CurrentTick)
                cmd.ExecuteTick = CurrentTick + Config.CommandDelayTicks;
            EnqueueCommandInternal(cmd);
        }

        public void EnqueueLockedCommand(SimCommand cmd)
        {
            if (cmd.ExecuteTick < CurrentTick)
                cmd.ExecuteTick = CurrentTick;
            EnqueueCommandInternal(cmd);
        }

        private void EnqueueCommandInternal(SimCommand cmd)
        {
            cmd.Seq = nextCommandSeq++;

            if (cmd.UnitIds != null && cmd.UnitIds.Length > 1)
            {
                var sorted = new int[cmd.UnitIds.Length];
                Array.Copy(cmd.UnitIds, sorted, sorted.Length);
                Array.Sort(sorted);
                cmd.UnitIds = sorted;
            }

            commandQueue.Add(cmd);
            commandQueue.Sort((a, b) =>
            {
                int cmp = a.ExecuteTick.CompareTo(b.ExecuteTick);
                return cmp != 0 ? cmp : a.Seq.CompareTo(b.Seq);
            });
        }

        public void DrainEvents(List<SimEvent> dest)
        {
            dest.Clear();
            if (eventBuffer.Count > 0)
            {
                dest.AddRange(eventBuffer);
                eventBuffer.Clear();
            }
        }

        public int CountAlive(Team team)
        {
            int c = 0;
            for (int i = 0; i < TankCount; i++)
            {
                if (Tanks[i].Alive != 0 && Tanks[i].Team == team) c++;
            }
            return c;
        }

        public FlowField DebugGetActiveFlowField(FixVec2 targetPos)
        {
            int gx = Map.WorldToCellX(targetPos.X);
            int gz = Map.WorldToCellZ(targetPos.Z);
            return FlowFields.GetOrCompute(gx, gz, CurrentTick);
        }

        public void Step()
        {
            if (TankCount >= 128 || SquadCount > 0)
            {
                StepMassScale();
                return;
            }

            // Save previous snapshots for frame interpolation
            for (int i = 0; i < TankCount; i++)
                PrevTankSnapshots[i] = CurrTankSnapshots[i];
            for (int i = 0; i < BikeCount; i++)
                PrevBikeSnapshots[i] = CurrBikeSnapshots[i];
            for (int i = 0; i < Projectiles.Length; i++)
                PrevProjectileSnapshots[i] = CurrProjectileSnapshots[i];

            for (int i = 0; i < TankCount; i++)
                preStepPos[i] = Tanks[i].Pos;

            Spatial.Rebuild(Tanks, TankCount);
            ExecuteDueCommands();
            UpdateTanks();
            ResolveCollisions();
            EnforceMaxTickDisplacement();
            StepBikeVerticalPhysics(Config.TickDt);
            StepAntiTwitchMonitor();
            if (Config.EnableLogisticsState) StepLogisticsFuelTick();
            UpdateProjectiles();

            CurrentTick++;

            if (Config.EnableOutpostMode && OutpostCount > 0 && WinnerTeam == 0)
                StepOutposts();

            for (int i = 0; i < TankCount; i++)
                CaptureSnapshot(i, ref CurrTankSnapshots[i]);
            for (int i = 0; i < BikeCount; i++)
                CaptureBikeSnapshot(i, ref CurrBikeSnapshots[i]);
            for (int i = 0; i < Projectiles.Length; i++)
                CaptureProjectileSnapshot(i, ref CurrProjectileSnapshots[i]);

            LastStateHash = ComputeStateHash();
        }

        private void ExecuteDueCommands()
        {
            while (commandQueue.Count > 0 && commandQueue[0].ExecuteTick <= CurrentTick)
            {
                SimCommand cmd = commandQueue[0];
                commandQueue.RemoveAt(0);
                if (cmd.UnitIds == null || cmd.UnitIds.Length == 0) continue;

                if (cmd.Type == CommandType.Move || cmd.Type == CommandType.AttackMove)
                {
                    // Collect valid alive units matching command team
                    int validCount = 0;
                    for (int i = 0; i < cmd.UnitIds.Length; i++)
                    {
                        int uid = cmd.UnitIds[i];
                        if (uid >= 0 && uid < TankCount && Tanks[uid].Alive != 0 && Tanks[uid].Team == cmd.Team)
                        {
                            if (validCount < queryBuffer.Length)
                                queryBuffer[validCount++] = uid;
                        }
                    }
                    if (validCount == 0) continue;

                    if (validCount > slotBuffer.Length)
                        validCount = slotBuffer.Length;

                    bool allInfantry = true;
                    for (int i = 0; i < validCount; i++)
                    {
                        if (Tanks[queryBuffer[i]].Kind == UnitKind.Tank) { allInfantry = false; break; }
                    }

                    Fix32 slotSpacing = allInfantry ? Fix32.FromMilli(3200) : Config.GroupSlotSpacing;
                    Fix32 groupSettle = allInfantry
                        ? Fix32.Max(Fix32.FromInt(6), slotSpacing * (Fix32.Sqrt(Fix32.FromInt(validCount)) * Fix32.FromMilli(750) + Fix32.One))
                        : Fix32.Max(Fix32.FromInt(18), Config.GroupSlotSpacing * (Fix32.Sqrt(Fix32.FromInt(validCount)) * Fix32.FromMilli(750) + Fix32.One));

                    OrderType assignedOrder = cmd.Type == CommandType.AttackMove ? OrderType.AttackMove : OrderType.Move;
                    bool usedEncirclement = false;
                    FixVec2 enemyAnchor = cmd.TargetPos;
                    FixVec2 leftGoal = cmd.TargetPos;
                    FixVec2 rightGoal = cmd.TargetPos;

                    if (!allInfantry && assignedOrder == OrderType.AttackMove && validCount >= 2 && validCount <= 128 &&
                        TryFindEnemyClusterNear(cmd.Team, cmd.TargetPos, Fix32.FromInt(65), out enemyAnchor))
                    {
                        usedEncirclement = FlowFields.AssignEncirclementSlots(
                            enemyAnchor, Tanks, queryBuffer, validCount,
                            Fix32.FromInt(36), Fix32.FromInt(43), Fix32.FromMilli(10500),
                            CurrentTick, slotBuffer, roleBuffer, out leftGoal, out rightGoal);
                    }

                    if (!usedEncirclement)
                    {
                        if (validCount > 128)
                            FlowFields.AssignGroupSlotsFast(cmd.TargetPos, validCount, slotSpacing, CurrentTick, slotBuffer);
                        else
                            FlowFields.AssignGroupSlotsMatched(cmd.TargetPos, Tanks, queryBuffer, validCount, slotSpacing, CurrentTick, rawSlotBuffer, slotBuffer);
                    }

                    for (int i = 0; i < validCount; i++)
                    {
                        int uid = queryBuffer[i];
                        ref TankState t = ref Tanks[uid];
                        t.HasCoverGoal = 0;
                        t.CoverEvalCooldown = 0;
                        if (t.MountedBikeId < 0) ReleaseBikeReservation(ref t);
                        t.OrderType = assignedOrder;
                        t.OrderTargetPos = usedEncirclement ? enemyAnchor : cmd.TargetPos;
                        t.AssignedGoalPos = slotBuffer[i];
                        t.HomePos = slotBuffer[i];
                        t.GroupSettleRadius = groupSettle;
                        t.OrderTargetId = -1;
                        t.LastAttackerId = -1;
                        t.Arrived = 0;
                        t.StuckTicks = 0;
                        t.ProgressCheckTicks = 0;
                        t.LastProgressPos = t.Pos;
                        t.BestSlotDist = FixVec2.Distance(t.Pos, slotBuffer[i]);
                        if (usedEncirclement)
                        {
                            byte role = roleBuffer[i];
                            t.TacticalRole = role;
                            t.TacticalAnchor = enemyAnchor;
                            t.HasTacticalAnchor = 1;
                            t.FlowGoalPos = enemyAnchor;
                        }
                        else
                        {
                            t.TacticalRole = 0;
                            t.TacticalAnchor = cmd.TargetPos;
                            t.HasTacticalAnchor = 0;
                            t.FlowGoalPos = cmd.TargetPos;
                        }
                    }
                }
                else if (cmd.Type == CommandType.AttackUnit)
                {
                    int targetId = cmd.TargetUnitId;
                    if (targetId < 0 || targetId >= TankCount || Tanks[targetId].Alive == 0) continue;
                    int validCount = 0;
                    for (int i = 0; i < cmd.UnitIds.Length; i++)
                    {
                        int uid = cmd.UnitIds[i];
                        if (uid >= 0 && uid < TankCount && Tanks[uid].Alive != 0 && Tanks[uid].Team == cmd.Team && Tanks[targetId].Team != cmd.Team)
                        {
                            // Tanks and drones cannot attack airborne drones; never chase them
                            if (Tanks[targetId].Kind == UnitKind.Drone && (Tanks[uid].Kind == UnitKind.Tank || Tanks[uid].Kind == UnitKind.Drone))
                                continue;
                            if (validCount < slotBuffer.Length)
                                queryBuffer[validCount++] = uid;
                        }
                    }
                    if (validCount == 0) continue;

                    bool allInfantryAtk = true;
                    for (int i = 0; i < validCount; i++)
                    {
                        if (Tanks[queryBuffer[i]].Kind == UnitKind.Tank) { allInfantryAtk = false; break; }
                    }

                    FixVec2 targetPos = Tanks[targetId].Pos;
                    FixVec2 enemyAnchor = targetPos;
                    FixVec2 leftGoal = targetPos;
                    FixVec2 rightGoal = targetPos;
                    bool usedEncirclement = !allInfantryAtk && validCount >= 2 &&
                        TryFindEnemyClusterNear(cmd.Team, targetPos, Fix32.FromInt(40), out enemyAnchor) &&
                        FlowFields.AssignEncirclementSlots(
                            enemyAnchor, Tanks, queryBuffer, validCount,
                            Fix32.FromInt(36), Fix32.FromInt(43), Fix32.FromMilli(10500),
                            CurrentTick, slotBuffer, roleBuffer, out leftGoal, out rightGoal);

                    for (int i = 0; i < validCount; i++)
                    {
                        int uid = queryBuffer[i];
                        ref TankState t = ref Tanks[uid];
                        t.HasCoverGoal = 0;
                        t.CoverEvalCooldown = 0;
                        if (t.MountedBikeId < 0) ReleaseBikeReservation(ref t);
                        t.OrderType = OrderType.AttackUnit;
                        t.OrderTargetId = targetId;
                        t.LastAttackerId = -1;
                        t.Arrived = 0;
                        t.StuckTicks = 0;
                        t.ProgressCheckTicks = 0;
                        t.LastProgressPos = t.Pos;
                        if (usedEncirclement)
                        {
                            byte role = roleBuffer[i];
                            t.OrderTargetPos = enemyAnchor;
                            t.AssignedGoalPos = slotBuffer[i];
                            t.TacticalRole = role;
                            t.TacticalAnchor = enemyAnchor;
                            t.HasTacticalAnchor = 1;
                            t.FlowGoalPos = enemyAnchor;
                            t.BestSlotDist = FixVec2.Distance(t.Pos, slotBuffer[i]);
                        }
                        else
                        {
                            t.OrderTargetPos = targetPos;
                            t.AssignedGoalPos = targetPos;
                            t.FlowGoalPos = targetPos;
                            t.TacticalAnchor = targetPos;
                            t.HasTacticalAnchor = 0;
                            t.TacticalRole = 0;
                            t.BestSlotDist = FixVec2.Distance(t.Pos, targetPos);
                        }
                    }
                }
                else if (cmd.Type == CommandType.AttackGround)
                {
                    for (int i = 0; i < cmd.UnitIds.Length; i++)
                    {
                        int uid = cmd.UnitIds[i];
                        if (uid < 0 || uid >= TankCount || Tanks[uid].Alive == 0 || Tanks[uid].Team != cmd.Team) continue;
                        ref TankState t = ref Tanks[uid];
                        t.HasCoverGoal = 0;
                        t.CoverEvalCooldown = 0;
                        if (t.MountedBikeId < 0) ReleaseBikeReservation(ref t);
                        t.OrderType = OrderType.AttackGround;
                        t.OrderTargetId = -1;
                        t.OrderTargetPos = cmd.TargetPos;
                        t.AssignedGoalPos = cmd.TargetPos;
                        t.FlowGoalPos = cmd.TargetPos;
                        t.TacticalAnchor = cmd.TargetPos;
                        t.HasTacticalAnchor = 0;
                        t.TacticalRole = 0;
                        t.LastAttackerId = -1;
                        t.Arrived = 0;
                        t.StuckTicks = 0;
                        t.ProgressCheckTicks = 0;
                        t.LastProgressPos = t.Pos;
                        t.BestSlotDist = FixVec2.Distance(t.Pos, cmd.TargetPos);
                    }
                }
                else if (cmd.Type == CommandType.Stop)
                {
                    for (int i = 0; i < cmd.UnitIds.Length; i++)
                    {
                        int uid = cmd.UnitIds[i];
                        if (uid < 0 || uid >= TankCount || Tanks[uid].Alive == 0 || Tanks[uid].Team != cmd.Team) continue;
                        ref TankState t = ref Tanks[uid];
                        t.HasCoverGoal = 0;
                        t.CoverEvalCooldown = 0;
                        ReleaseBikeReservation(ref t);
                        if (t.MountedBikeId >= 0) DismountBike(ref t);
                        t.OrderType = OrderType.None;
                        t.OrderTargetPos = t.Pos;
                        t.AssignedGoalPos = t.Pos;
                        t.FlowGoalPos = t.Pos;
                        t.TacticalAnchor = t.Pos;
                        t.HasTacticalAnchor = 0;
                        t.TacticalRole = 0;
                        t.HomePos = t.Pos;
                        t.OrderTargetId = -1;
                        t.LastAttackerId = -1;
                        t.Arrived = 1;
                    }
                }
            }
        }

        private void UpdateTanks()
        {
            Fix32 dt = Config.TickDt;
            Fix32 turretMaxTurn = Config.TurretTurnRateRad * dt;
            Fix32 directSwitchDist = Fix32.FromInt(14);
            Fix32 forestTurnScale = Fix32.FromMilli(800);

            for (int i = 0; i < TankCount; i++)
            {
                ref TankState t = ref Tanks[i];
                if (t.Alive == 0)
                {
                    t.Vel = FixVec2.Zero;
                    t.HullAngVel = Fix32.Zero;
                    t.IsFiring = 0;
                    continue;
                }

                if (t.ReloadTicks > 0) t.ReloadTicks--;
                if (t.EvadeTicks > 0) t.EvadeTicks--;
                if (t.AoeDisperseTicks > 0) t.AoeDisperseTicks--;

                if (t.Kind == UnitKind.Drone)
                {
                    UpdateDroneUnit(i, ref t, dt);
                    continue;
                }

                if (t.Kind != UnitKind.Tank)
                {
                    UpdateInfantryUnit(i, ref t, dt, directSwitchDist);
                    continue;
                }

                t.IsWading = (byte)(Config.AllowTankWading && Map.IsWaterWorld(t.Pos) ? 1 : 0);

                FixVec2 moveDir = FixVec2.Zero;
                bool wantsMove = false;
                int fireTargetId = -1;
                bool groundFireActive = false;
                FixVec2 groundFirePos = FixVec2.Zero;

                if (t.OrderType == OrderType.Move)
                {
                    StepMoveOrderPathing(i, ref t, directSwitchDist, out wantsMove, out moveDir, allowOrderCompletion: true);
                    fireTargetId = FindNearestVisibleEnemy(i, t.Pos, t.Team, Config.AttackRange);
                }
                else if (t.OrderType == OrderType.AttackGround)
                {
                    Fix32 dGround = FixVec2.Distance(t.Pos, t.OrderTargetPos);
                    if (dGround <= Config.AttackRange && Map.HasLineOfSight(t.Pos, t.OrderTargetPos))
                    {
                        groundFireActive = true;
                        groundFirePos = t.OrderTargetPos;
                    }
                    else
                    {
                        StepMoveOrderPathing(i, ref t, directSwitchDist, out wantsMove, out moveDir, allowOrderCompletion: false);
                    }
                }
                else if (t.OrderType == OrderType.AttackMove)
                {
                    int visibleEnemy = FindNearestVisibleEnemy(i, t.Pos, t.Team, Config.AttackRange);
                    if (visibleEnemy >= 0)
                    {
                        fireTargetId = visibleEnemy;
                        FixVec2 enemyPos = Tanks[visibleEnemy].Pos;
                        Fix32 enemyDist = FixVec2.Distance(t.Pos, enemyPos);
                        Fix32 distToSlot = FixVec2.Distance(t.Pos, t.AssignedGoalPos);
                        bool crowded = IsAllyTooClose(i, t.Pos, t.Team, Fix32.FromMilli(10500)) ||
                                       IsQueuedBehindAlly(i, t.Pos, enemyPos, t.Team);

                        if (t.HasTacticalAnchor != 0 && distToSlot > Fix32.FromInt(6) && t.StuckTicks < 40 &&
                            (crowded || t.TacticalRole != 0 || distToSlot > Fix32.FromInt(12)))
                        {
                            StepMoveOrderPathing(i, ref t, directSwitchDist, out wantsMove, out moveDir, allowOrderCompletion: false);
                            EnforceStandoffFloor(i, enemyPos, enemyDist, t.TacticalRole, ref wantsMove, ref moveDir);
                        }
                        else if (crowded && enemyDist > Fix32.FromInt(31) && t.StuckTicks < 40)
                        {
                            ComputeUnqueuedFlankDir(i, t.Pos, enemyPos, t.Team, t.TacticalRole, out wantsMove, out moveDir);
                        }
                    }
                    else
                    {
                        StepMoveOrderPathing(i, ref t, directSwitchDist, out wantsMove, out moveDir, allowOrderCompletion: true);
                    }
                }
                else if (t.OrderType == OrderType.AttackUnit)
                {
                    int tid = t.OrderTargetId;
                    if (tid < 0 || tid >= TankCount || Tanks[tid].Alive == 0 || Tanks[tid].Kind == UnitKind.Drone)
                    {
                        t.OrderType = OrderType.None;
                        t.OrderTargetId = -1;
                        t.HasTacticalAnchor = 0;
                        t.TacticalRole = 0;
                        t.HomePos = t.Pos;
                    }
                    else
                    {
                        FixVec2 targetPos = Tanks[tid].Pos;
                        Fix32 dist = FixVec2.Distance(t.Pos, targetPos);
                        bool hasLoS = dist <= Config.AttackRange && Map.HasLineOfSight(t.Pos, targetPos);
                        if (hasLoS)
                        {
                            fireTargetId = tid;
                            Fix32 distToSlot = FixVec2.Distance(t.Pos, t.AssignedGoalPos);
                            bool crowded = IsAllyTooClose(i, t.Pos, t.Team, Fix32.FromMilli(10500)) ||
                                           IsQueuedBehindAlly(i, t.Pos, targetPos, t.Team);
                            if (t.HasTacticalAnchor != 0 && dist > Fix32.FromInt(32) && distToSlot > Fix32.FromInt(8) &&
                                t.StuckTicks < 40 && (crowded || t.TacticalRole != 0))
                            {
                                StepMoveOrderPathing(i, ref t, directSwitchDist, out wantsMove, out moveDir, allowOrderCompletion: false);
                                EnforceStandoffFloor(i, targetPos, dist, t.TacticalRole, ref wantsMove, ref moveDir);
                            }
                        }
                        else
                        {
                            int oppId = FindNearestVisibleEnemy(i, t.Pos, t.Team, Config.AttackRange);
                            int gx = Map.WorldToCellX(targetPos.X);
                            int gz = Map.WorldToCellZ(targetPos.Z);
                            FlowField ff = FlowFields.GetOrCompute(gx, gz, CurrentTick, Config.AllowTankWading);
                            bool primaryReachable = ff.IsReachable(Map, t.Pos);

                            bool shouldMove = true;
                            if (oppId >= 0)
                            {
                                fireTargetId = oppId;
                                if (!primaryReachable || FixVec2.Distance(t.Pos, Tanks[oppId].Pos) <= Fix32.FromInt(30))
                                    shouldMove = false;
                            }

                            if (shouldMove)
                            {
                                if (t.HasTacticalAnchor != 0 && primaryReachable)
                                {
                                    StepMoveOrderPathing(i, ref t, directSwitchDist, out wantsMove, out moveDir, allowOrderCompletion: false);
                                }
                                else
                                {
                                    wantsMove = true;
                                    if (dist <= directSwitchDist && Map.HasClearWalkLine(t.Pos, targetPos))
                                    {
                                        moveDir = (targetPos - t.Pos).Normalized();
                                    }
                                    else
                                    {
                                        moveDir = ff.SampleDirection(Map, t.Pos);
                                        if (moveDir.LengthSqRaw() == 0 && !(Map.WorldToCellX(t.Pos.X) == ff.GoalX && Map.WorldToCellZ(t.Pos.Z) == ff.GoalZ))
                                            moveDir = FlowFields.GetOrComputeStaticOnly(gx, gz, CurrentTick).SampleDirection(Map, t.Pos);
                                    }
                                    if (moveDir.LengthSqRaw() == 0)
                                        moveDir = (targetPos - t.Pos).Normalized();
                                }
                            }
                        }
                    }
                }

                // Idle behavior: auto-acquire visible enemy in range, or retaliate within leash
                if (t.OrderType == OrderType.None)
                {
                    fireTargetId = FindNearestVisibleEnemy(i, t.Pos, t.Team, Config.AttackRange);
                    if (fireTargetId == -1 && t.LastAttackerId >= 0)
                    {
                        int aid = t.LastAttackerId;
                        if (aid < TankCount && Tanks[aid].Alive != 0 && Tanks[aid].Kind != UnitKind.Drone &&
                            FixVec2.Distance(t.Pos, t.HomePos) <= Config.AutoRetaliateLeash &&
                            FixVec2.Distance(Tanks[aid].Pos, t.HomePos) <= Config.AttackRange + Config.AutoRetaliateLeash)
                        {
                            FixVec2 ap = Tanks[aid].Pos;
                            int gx = Map.WorldToCellX(ap.X);
                            int gz = Map.WorldToCellZ(ap.Z);
                            FlowField ff = FlowFields.GetOrCompute(gx, gz, CurrentTick, Config.AllowTankWading);
                            moveDir = ff.SampleDirection(Map, t.Pos);
                            if (moveDir.LengthSqRaw() == 0)
                                moveDir = (ap - t.Pos).Normalized();
                            wantsMove = true;
                        }
                        else
                        {
                            t.LastAttackerId = -1;
                        }
                    }
                }

                if (!wantsMove && t.AoeDisperseTicks > 0 && t.AoeDisperseDir.LengthSqRaw() > 0 && t.OrderType != OrderType.AttackGround)
                {
                    wantsMove = true;
                    moveDir = t.AoeDisperseDir;
                }

                if (Map.HasBuildings && calmHoldTicks[i] > 0)
                {
                    calmHoldTicks[i]--;
                    wantsMove = false;
                }

                ApplyHullSteeringAndDrive(i, ref t, wantsMove, moveDir, fireTargetId, dt, forestTurnScale);

                // Turret tracking & firing
                if (groundFireActive)
                {
                    FixVec2 aimVec = groundFirePos - t.Pos;
                    Fix32 desiredTurret = Fix32.Atan2(aimVec.Z, aimVec.X);
                    t.TurretAngle = Fix32.MoveTowardsAngle(t.TurretAngle, desiredTurret, turretMaxTurn);
                    t.AimTargetPos = groundFirePos;
                    Fix32 err = Fix32.Abs(Fix32.DeltaAngle(t.TurretAngle, desiredTurret));
                    if (err <= Config.FireConeRad && t.ReloadTicks == 0)
                    {
                        FireGroundShell(ref t, desiredTurret, groundFirePos);
                    }
                }
                else if (fireTargetId >= 0)
                {
                    FixVec2 aimVec = Tanks[fireTargetId].Pos - t.Pos;
                    Fix32 desiredTurret = Fix32.Atan2(aimVec.Z, aimVec.X);
                    t.TurretAngle = Fix32.MoveTowardsAngle(t.TurretAngle, desiredTurret, turretMaxTurn);

                    Fix32 err = Fix32.Abs(Fix32.DeltaAngle(t.TurretAngle, desiredTurret));
                    if (err <= Config.FireConeRad && t.ReloadTicks == 0)
                    {
                        FireProjectile(ref t, desiredTurret);
                    }
                }
                else
                {
                    // Return turret smoothly toward hull heading when idle/moving without target
                    t.TurretAngle = Fix32.MoveTowardsAngle(t.TurretAngle, t.HullAngle, turretMaxTurn / 2);
                }
            }
        }

        private void UpdateDroneUnit(int selfId, ref TankState t, Fix32 dt)
        {
            Fix32 maxSpeed = GetUnitSpeed(UnitKind.Drone); // 14 m/s
            if (Config.EnableLogisticsState) maxSpeed = ApplyLogisticsSpeedScale(in t, maxSpeed);
            Fix32 maxAccel = Fix32.FromInt(11);            // 11 m/s^2 -> noticeable inertia & banking
            Fix32 cruiseAlt = Fix32.FromInt(14);
            Fix32 attackAlt = Fix32.FromMilli(7500);       // dives low for better bombing accuracy
            Fix32 evadeAlt = Fix32.FromInt(20);            // climbs when shot at by infantry

            bool hasBombTarget = false;
            FixVec2 targetPos = t.OrderTargetPos;
            int targetEnemyId = -1;

            if (t.OrderType == OrderType.AttackGround)
            {
                hasBombTarget = true;
                targetPos = t.OrderTargetPos;
            }
            else if (t.OrderType == OrderType.AttackUnit)
            {
                int tid = t.OrderTargetId;
                if (tid >= 0 && tid < TankCount && Tanks[tid].Alive != 0 && Tanks[tid].Kind != UnitKind.Drone)
                {
                    hasBombTarget = true;
                    targetEnemyId = tid;
                    targetPos = Tanks[tid].Pos;
                }
                else
                {
                    t.OrderType = OrderType.None;
                    t.OrderTargetId = -1;
                }
            }
            else if (t.OrderType == OrderType.AttackMove || t.OrderType == OrderType.None)
            {
                int nearE = FindNearestVisibleEnemy(selfId, t.Pos, t.Team, Fix32.FromInt(68));
                if (nearE >= 0)
                {
                    hasBombTarget = true;
                    targetEnemyId = nearE;
                    targetPos = Tanks[nearE].Pos;
                }
            }

            // Desired horizontal velocity
            FixVec2 goalPos = hasBombTarget ? targetPos : (t.OrderType == OrderType.Move || t.OrderType == OrderType.AttackMove ? t.AssignedGoalPos : t.HomePos);
            FixVec2 toGoal = goalPos - t.Pos;
            Fix32 distGoal = toGoal.Length();
            FixVec2 desiredVel = FixVec2.Zero;
            Fix32 desiredAlt = cruiseAlt;

            if (hasBombTarget)
            {
                if (t.EvadeTicks > 0)
                {
                    desiredAlt = evadeAlt;
                    FixVec2 toDir = distGoal > Fix32.Epsilon ? (toGoal / distGoal) : FixVec2.FromDirAngle(t.HullAngle);
                    FixVec2 side = (selfId % 2 == 0) ? new FixVec2(-toDir.Z, toDir.X) : new FixVec2(toDir.Z, -toDir.X);
                    if (t.ReloadTicks == 0)
                    {
                        // Climb & weave laterally while still pressing cleanly into bomb release zone
                        Fix32 sideWeight = distGoal < Fix32.FromInt(16) ? Fix32.FromMilli(120) : Fix32.FromMilli(450);
                        desiredVel = (toDir * Fix32.FromMilli(920) + side * sideWeight).Normalized() * maxSpeed;
                    }
                    else
                    {
                        // Already dropped bomb: climb & break away laterally
                        desiredVel = (-toDir * Fix32.FromMilli(450) + side * Fix32.FromMilli(850)).Normalized() * maxSpeed;
                    }
                }
                else if (t.ReloadTicks > 0)
                {
                    // Loiter/orbit at safer altitude while bomb bay is on cooldown
                    desiredAlt = Fix32.FromInt(16);
                    FixVec2 dir = distGoal > Fix32.Epsilon ? (toGoal / distGoal) : new FixVec2(Fix32.One, Fix32.Zero);
                    FixVec2 tang = (selfId % 2 == 0) ? new FixVec2(-dir.Z, dir.X) : new FixVec2(dir.Z, -dir.X);
                    Fix32 radialBias = distGoal > Fix32.FromInt(20) ? Fix32.FromMilli(650) : (distGoal < Fix32.FromInt(12) ? -Fix32.FromMilli(550) : Fix32.Zero);
                    desiredVel = (tang * Fix32.FromMilli(850) + dir * radialBias).Normalized() * (maxSpeed * Fix32.FromMilli(720));
                }
                else
                {
                    // Approach and dip lower for accurate bomb drop
                    if (distGoal < Fix32.FromInt(26))
                        desiredAlt = attackAlt;
                    if (distGoal > Fix32.FromInt(2))
                    {
                        Fix32 approachSpd = distGoal < Fix32.FromInt(10) ? Fix32.FromInt(7) : maxSpeed;
                        desiredVel = (toGoal / distGoal) * approachSpd;
                    }
                    else
                    {
                        desiredVel = t.Vel * Fix32.FromMilli(650);
                    }
                }
            }
            else if (t.OrderType == OrderType.Move || t.OrderType == OrderType.AttackMove)
            {
                if (distGoal <= Fix32.FromInt(3))
                {
                    if (t.OrderType == OrderType.Move)
                    {
                        t.OrderType = OrderType.None;
                        t.HomePos = t.Pos;
                        t.Arrived = 1;
                    }
                }
                else
                {
                    Fix32 spd = distGoal < Fix32.FromInt(8) ? (maxSpeed * distGoal / Fix32.FromInt(8)) : maxSpeed;
                    desiredVel = (toGoal / distGoal) * spd;
                }
            }

            // 1) Mountain/cliff 3D obstacle avoidance (sample forward 6m & 12m for FlagBlockSight)
            FixVec2 fwdDir = desiredVel.LengthSqRaw() > 0 ? desiredVel.Normalized() : FixVec2.FromDirAngle(t.HullAngle);
            FixVec2 avoidForce = FixVec2.Zero;
            FixVec2 pNear = t.Pos + fwdDir * Fix32.FromInt(6);
            FixVec2 pFar = t.Pos + fwdDir * Fix32.FromInt(13);
            bool cliffAhead = Map.BlocksSight(Map.WorldToCellX(pNear.X), Map.WorldToCellZ(pNear.Z))
                           || Map.BlocksSight(Map.WorldToCellX(pFar.X), Map.WorldToCellZ(pFar.Z))
                           || Map.BlocksSight(Map.WorldToCellX(t.Pos.X), Map.WorldToCellZ(t.Pos.Z));
            if (cliffAhead)
            {
                desiredAlt = Fix32.Max(desiredAlt, Fix32.FromInt(22));
                FixVec2 leftDir = new FixVec2(-fwdDir.Z, fwdDir.X);
                FixVec2 rightDir = new FixVec2(fwdDir.Z, -fwdDir.X);
                FixVec2 pL = t.Pos + leftDir * Fix32.FromInt(10);
                FixVec2 pR = t.Pos + rightDir * Fix32.FromInt(10);
                bool leftClear = !Map.BlocksSight(Map.WorldToCellX(pL.X), Map.WorldToCellZ(pL.Z));
                bool rightClear = !Map.BlocksSight(Map.WorldToCellX(pR.X), Map.WorldToCellZ(pR.Z));
                FixVec2 steerSide = (leftClear && !rightClear) ? leftDir : ((!leftClear && rightClear) ? rightDir : ((selfId % 2 == 0) ? leftDir : rightDir));
                avoidForce = avoidForce + steerSide * Fix32.FromInt(9);
            }

            // 2) Drone-to-drone 3D separation (Boids)
            Fix32 droneSepDist = Fix32.FromMilli(5500);
            Fix32 altPush = Fix32.Zero;
            for (int j = 0; j < TankCount; j++)
            {
                if (j == selfId || Tanks[j].Alive == 0 || Tanks[j].Kind != UnitKind.Drone) continue;
                FixVec2 d2 = t.Pos - Tanks[j].Pos;
                Fix32 horiz = d2.Length();
                Fix32 dAlt = t.Altitude - Tanks[j].Altitude;
                if (horiz < droneSepDist && Fix32.Abs(dAlt) < Fix32.FromInt(4))
                {
                    FixVec2 push = horiz > Fix32.Epsilon ? (d2 / horiz) : FixVec2.FromDirAngle(Fix32.FromMilli(selfId * 1100));
                    Fix32 w = (droneSepDist - horiz) / droneSepDist;
                    avoidForce = avoidForce + push * (w * Fix32.FromInt(14));
                    altPush = altPush + ((selfId > j ? Fix32.One : -Fix32.One) * w * Fix32.FromInt(4));
                    if (horiz < Fix32.FromMilli(2400) && Fix32.Abs(dAlt) < Fix32.FromMilli(1600))
                        t.Pos = t.Pos + push * Fix32.FromMilli(220);
                }
            }

            desiredAlt = Fix32.Clamp(desiredAlt + altPush, Fix32.FromMilli(5500), Fix32.FromInt(26));

            // 3) Inertial horizontal integration (thrust + air drag)
            FixVec2 targetVelTotal = desiredVel + avoidForce;
            Fix32 tvLen = targetVelTotal.Length();
            if (tvLen > maxSpeed)
                targetVelTotal = (targetVelTotal / tvLen) * maxSpeed;

            FixVec2 rawAccel = (targetVelTotal - t.Vel) * Fix32.FromMilli(1650);
            Fix32 aLen = rawAccel.Length();
            if (aLen > maxAccel)
                rawAccel = (rawAccel / aLen) * maxAccel;

            t.AccelX = rawAccel.X;
            t.AccelZ = rawAccel.Z;
            t.Vel = t.Vel + rawAccel * dt;
            Fix32 curSpd = t.Vel.Length();
            if (curSpd > maxSpeed)
                t.Vel = (t.Vel / curSpd) * maxSpeed;

            t.Pos = t.Pos + t.Vel * dt;
            // Clamp inside map bounds
            t.Pos.X = Fix32.Clamp(t.Pos.X, Map.OriginX + Fix32.FromInt(4), Map.OriginX + Map.CellSize * Map.Width - Fix32.FromInt(4));
            t.Pos.Z = Fix32.Clamp(t.Pos.Z, Map.OriginZ + Fix32.FromInt(4), Map.OriginZ + Map.CellSize * Map.Height - Fix32.FromInt(4));

            // Vertical spring-damper inertia
            Fix32 altErr = desiredAlt - t.Altitude;
            Fix32 vAccel = Fix32.Clamp(altErr * Fix32.FromInt(2) - t.VerticalVel * Fix32.FromMilli(1800), -Fix32.FromInt(9), Fix32.FromInt(9));
            t.VerticalVel = Fix32.Clamp(t.VerticalVel + vAccel * dt, -Fix32.FromInt(6), Fix32.FromInt(6));
            t.Altitude = Fix32.Clamp(t.Altitude + t.VerticalVel * dt, Fix32.FromMilli(4500), Fix32.FromInt(28));

            // Heading faces velocity or target
            if (curSpd > Fix32.FromMilli(800))
            {
                Fix32 vYaw = Fix32.Atan2(t.Vel.Z, t.Vel.X);
                t.HullAngle = Fix32.MoveTowardsAngle(t.HullAngle, vYaw, Fix32.FromInt(5) * dt);
                t.TurretAngle = t.HullAngle;
            }
            else if (hasBombTarget && distGoal > Fix32.Epsilon)
            {
                Fix32 tYaw = Fix32.Atan2(toGoal.Z, toGoal.X);
                t.HullAngle = Fix32.MoveTowardsAngle(t.HullAngle, tYaw, Fix32.FromInt(5) * dt);
                t.TurretAngle = t.HullAngle;
            }

            t.AimTargetPos = targetPos;
            t.IsFiring = 0;

            // 4) Free-fall ballistic bomb release check (pure gravity + inherited drone inertia)
            if (hasBombTarget && t.ReloadTicks == 0)
            {
                Fix32 g = Fix32.FromMilli(9800);
                Fix32 vDown = t.VerticalVel.Raw < 0 ? -t.VerticalVel : Fix32.Zero;
                Fix32 fallTime = (-vDown + Fix32.Sqrt(vDown * vDown + (t.Altitude * 2) * g)) / g;
                FixVec2 predictedImpact = t.Pos + t.Vel * fallTime;
                Fix32 impactErr = FixVec2.Distance(predictedImpact, targetPos);
                Fix32 releaseWindow = t.Altitude <= Fix32.FromInt(10) ? Fix32.FromMilli(3600) : Fix32.FromMilli(5800);
                if (impactErr <= releaseWindow || (distGoal <= Fix32.FromMilli(3800) && curSpd < Fix32.FromInt(4)))
                {
                    DropDroneBomb(ref t, predictedImpact);
                    t.IsFiring = 1;
                }
            }
        }

        private void DropDroneBomb(ref TankState drone, FixVec2 predictedImpact)
        {
            if (Config.EnableLogisticsState && drone.Ammo <= 0) return;
            int slot = -1;
            for (int i = 0; i < Projectiles.Length; i++)
            {
                if (Projectiles[i].Active == 0) { slot = i; break; }
            }
            if (slot == -1) return;

            // Pure free-fall: inherit drone horizontal velocity + subtle altitude-dependent wind drift (no guided pull)
            int driftMilli = Math.Max(150, (drone.Altitude.Raw * 55) >> 16);
            Fix32 jx = Fix32.FromMilli(Rng.NextInt(-driftMilli, driftMilli + 1));
            Fix32 jz = Fix32.FromMilli(Rng.NextInt(-driftMilli, driftMilli + 1));
            FixVec2 bombVel = drone.Vel + new FixVec2(jx, jz);
            Fix32 initVy = drone.VerticalVel.Raw < 0 ? drone.VerticalVel : Fix32.Zero;

            // Large heavy bomb crater (radius 4.6..6.8m, depth 1.45..2.05m — >2x prior scale)
            Fix32 cRad = Fix32.FromMilli(4600 + Rng.NextInt(0, 2201));
            Fix32 cDepth = Fix32.FromMilli(1450 + Rng.NextInt(0, 601));

            Projectiles[slot] = new ProjectileState
            {
                Id = slot,
                Active = 1,
                Team = drone.Team,
                Kind = ProjectileKind.DroneBomb,
                OwnerId = drone.Id,
                Pos = drone.Pos,
                PrevPos = drone.Pos,
                OriginPos = drone.Pos,
                Vel = bombVel,
                Damage = GetProjectileDamage(UnitKind.Drone),
                RemainingTicks = 140,
                PosY = drone.Altitude,
                VelY = initVy,
                SplashRadius = Fix32.FromMilli(10000),
                CraterRadius = cRad,
                CraterDepth = cDepth,
                IsGroundAttack = 1,
                TargetGroundPos = predictedImpact
            };

            if (Config.EnableLogisticsState)
            {
                drone.Ammo--;
                TotalAmmoFired++;
            }
            drone.ReloadTicks = GetReloadTicks(UnitKind.Drone); // 240 ticks = 12.0s cooldown
            eventBuffer.Add(new SimEvent
            {
                Tick = CurrentTick,
                Type = SimEventType.Fired,
                Team = drone.Team,
                UnitKind = UnitKind.Drone,
                OtherUnitKind = UnitKind.Tank,
                UnitId = drone.Id,
                OtherUnitId = -1,
                Pos = drone.Pos,
                Angle = drone.Altitude
            });
            AlertGroundUnitsNearImpact(predictedImpact, Fix32.FromInt(15));
        }

        private void AlertGroundUnitsNearImpact(FixVec2 impactPos, Fix32 alertRadius)
        {
            int nCount = Spatial.QueryRadius(impactPos, alertRadius, Tanks, queryBuffer, queryBuffer.Length);
            for (int k = 0; k < nCount; k++)
            {
                int uid = queryBuffer[k];
                ref TankState u = ref Tanks[uid];
                if (u.Alive == 0 || u.Kind == UnitKind.Drone) continue;
                // Infantry using Tank or Crater cover stay in cover!
                if (u.Kind != UnitKind.Tank && (u.Cover == CoverKind.Tank || u.Cover == CoverKind.Crater)) continue;
                FixVec2 away = u.Pos - impactPos;
                FixVec2 dir = away.LengthSqRaw() > 0 ? away.Normalized() : FixVec2.FromDirAngle(Fix32.FromMilli(uid * 1300));
                u.AoeDisperseDir = dir;
                u.AoeDisperseTicks = 30;
            }
        }

        private void FireGroundShell(ref TankState shooter, Fix32 aimAngle, FixVec2 targetGround)
        {
            if (Config.EnableLogisticsState && shooter.Ammo <= 0) return;
            int slot = -1;
            for (int i = 0; i < Projectiles.Length; i++)
            {
                if (Projectiles[i].Active == 0) { slot = i; break; }
            }
            if (slot == -1) return;

            FixVec2 dir = FixVec2.FromDirAngle(aimAngle);
            Fix32 muzzleDist = shooter.Kind == UnitKind.Tank ? (Config.TankRadius + Fix32.Half) : Fix32.FromMilli(1100);
            FixVec2 muzzle = shooter.Pos + dir * muzzleDist;
            Fix32 spd = GetProjectileSpeed(shooter.Kind);
            Fix32 dist = FixVec2.Distance(muzzle, targetGround);
            int ticksToTarget = Math.Max(1, Math.Min(GetProjectileLifeTicks(shooter.Kind), ((dist / spd) / Config.TickDt).ToIntFloor() + 1));

            bool makesCrater = shooter.Kind == UnitKind.Tank;
            Fix32 cRad = makesCrater ? Fix32.FromMilli(1600 + Rng.NextInt(0, 601)) : Fix32.Zero;
            Fix32 cDepth = makesCrater ? Fix32.FromMilli(550 + Rng.NextInt(0, 221)) : Fix32.Zero;

            Projectiles[slot] = new ProjectileState
            {
                Id = slot,
                Active = 1,
                Team = shooter.Team,
                Kind = shooter.Kind == UnitKind.Tank ? ProjectileKind.TankShell : (shooter.Kind == UnitKind.Rifleman ? ProjectileKind.RifleBullet : ProjectileKind.SniperRound),
                OwnerId = shooter.Id,
                Pos = muzzle,
                PrevPos = muzzle,
                OriginPos = muzzle,
                Vel = dir * spd,
                Damage = GetProjectileDamage(shooter.Kind),
                RemainingTicks = ticksToTarget,
                PosY = Fix32.Zero,
                VelY = Fix32.Zero,
                SplashRadius = makesCrater ? Fix32.FromMilli(3200) : Fix32.Zero,
                CraterRadius = cRad,
                CraterDepth = cDepth,
                IsGroundAttack = 1,
                TargetGroundPos = targetGround
            };

            if (Config.EnableLogisticsState)
            {
                shooter.Ammo--;
                TotalAmmoFired++;
            }
            if (Config.EnableLogisticsState)
            {
                shooter.Ammo--;
                TotalAmmoFired++;
            }
            shooter.ReloadTicks = GetReloadTicks(shooter.Kind);
            eventBuffer.Add(new SimEvent
            {
                Tick = CurrentTick,
                Type = SimEventType.Fired,
                Team = shooter.Team,
                UnitKind = shooter.Kind,
                OtherUnitKind = UnitKind.Tank,
                UnitId = shooter.Id,
                OtherUnitId = -1,
                Pos = muzzle,
                Angle = aimAngle
            });
        }

        private void ReleaseBikeReservation(ref TankState t)
        {
            int bid = t.TargetBikeId;
            if (bid >= 0 && bid < BikeCount && Bikes[bid].ReservedByUnitId == t.Id)
                Bikes[bid].ReservedByUnitId = -1;
            t.TargetBikeId = -1;
        }

        private void DismountBike(ref TankState t)
        {
            int bid = t.MountedBikeId;
            if (bid >= 0 && bid < BikeCount)
            {
                ref BikeState b = ref Bikes[bid];
                if (b.Airborne != 0) return;
                b.Pos = t.Pos;
                b.Vel = t.Vel;
                b.Yaw = t.HullAngle;
                b.RollRad = Fix32.Zero;
                b.RiderUnitId = -1;
                b.ReservedByUnitId = -1;

                FixVec2 right = new FixVec2(-Fix32.Sin(b.Yaw), Fix32.Cos(b.Yaw));
                FixVec2 stepOff = t.Pos + right * Fix32.FromMilli(950);
                int cx = Map.WorldToCellX(stepOff.X);
                int cz = Map.WorldToCellZ(stepOff.Z);
                if (!Map.IsBlocked(cx, cz))
                    t.Pos = stepOff;
            }
            t.MountedBikeId = -1;
            t.TargetBikeId = -1;
        }

        private bool TryFindCoverSpot(int selfId, in TankState t, FixVec2 enemyPos, out FixVec2 bestSpot)
        {
            bestSpot = t.Pos;
            Fix32 bestScore = Fix32.FromInt(9999);
            bool found = false;
            Fix32 maxSearchDist = Fix32.FromInt(16);
            Fix32 atkRange = GetAttackRange(t.Kind) - Fix32.FromInt(2);
            Fix32 curEnemyDist = FixVec2.Distance(t.Pos, enemyPos);
            int latSlot = (selfId % 5) - 2; // -2..+2 spread so squadmates don't stack

            int nCount = Spatial.QueryRadius(t.Pos, maxSearchDist, Tanks, queryBuffer, queryBuffer.Length);
            for (int k = 0; k < nCount; k++)
            {
                int oid = queryBuffer[k];
                if (oid == selfId) continue;
                ref readonly TankState ot = ref Tanks[oid];
                if (ot.Kind != UnitKind.Tank) continue;
                if (ot.Alive != 0 && ot.Team != t.Team) continue;

                FixVec2 awayFromEnemy = (ot.Pos - enemyPos).Normalized();
                if (awayFromEnemy.LengthSqRaw() == 0) continue;
                FixVec2 side = new FixVec2(-awayFromEnemy.Z, awayFromEnemy.X);
                FixVec2 cand = ot.Pos + awayFromEnemy * Fix32.FromMilli(5400) + side * (Fix32.FromMilli(1150) * latSlot);
                int cx = Map.WorldToCellX(cand.X);
                int cz = Map.WorldToCellZ(cand.Z);
                if (Map.IsBlocked(cx, cz)) continue;
                Fix32 dEnemy = FixVec2.Distance(cand, enemyPos);
                if (dEnemy > atkRange && dEnemy > curEnemyDist) continue;
                Fix32 dMove = FixVec2.Distance(t.Pos, cand);
                if (dMove > maxSearchDist) continue;
                if (dMove < bestScore)
                {
                    bestScore = dMove;
                    bestSpot = cand;
                    found = true;
                }
            }

            for (int i = 0; i < coverObstacles.Count; i++)
            {
                CoverObstacle obs = coverObstacles[i];
                if (FixVec2.Distance(t.Pos, obs.Pos) > maxSearchDist) continue;
                FixVec2 awayFromEnemy = (obs.Pos - enemyPos).Normalized();
                if (awayFromEnemy.LengthSqRaw() == 0) continue;
                FixVec2 side = new FixVec2(-awayFromEnemy.Z, awayFromEnemy.X);
                FixVec2 cand = obs.Pos + awayFromEnemy * (obs.Radius + Fix32.FromMilli(1900)) + side * (Fix32.FromMilli(950) * (selfId % 3 - 1));
                int cx = Map.WorldToCellX(cand.X);
                int cz = Map.WorldToCellZ(cand.Z);
                if (Map.IsBlocked(cx, cz)) continue;
                Fix32 dEnemy = FixVec2.Distance(cand, enemyPos);
                if (dEnemy > atkRange && dEnemy > curEnemyDist) continue;
                Fix32 dMove = FixVec2.Distance(t.Pos, cand);
                if (dMove <= maxSearchDist && dMove < bestScore)
                {
                    bestScore = dMove;
                    bestSpot = cand;
                    found = true;
                }
            }

            return found;
        }

        private CoverKind EvaluateCoverAgainst(int selfId, in TankState t, FixVec2 threatPos, out int coverTankId, out int coverObsIdx)
        {
            coverTankId = -1;
            coverObsIdx = -1;
            if (t.MountedBikeId >= 0) return CoverKind.None;
            FixVec2 toThreat = (threatPos - t.Pos).Normalized();
            if (toThreat.LengthSqRaw() == 0) return CoverKind.None;

            Fix32 tankCheckR = Fix32.FromMilli(8500);
            int nCount = Spatial.QueryRadius(t.Pos, tankCheckR, Tanks, queryBuffer, queryBuffer.Length);
            for (int k = 0; k < nCount; k++)
            {
                int oid = queryBuffer[k];
                if (oid == selfId) continue;
                ref readonly TankState ot = ref Tanks[oid];
                if (ot.Kind != UnitKind.Tank) continue;
                if (ot.Alive != 0 && ot.Team != t.Team) continue;
                FixVec2 toObs = (ot.Pos - t.Pos).Normalized();
                if (FixVec2.Dot(toThreat, toObs) >= Fix32.FromMilli(450))
                {
                    coverTankId = oid;
                    return CoverKind.Tank;
                }
            }

            for (int i = 0; i < coverObstacles.Count; i++)
            {
                CoverObstacle obs = coverObstacles[i];
                Fix32 d = FixVec2.Distance(t.Pos, obs.Pos);
                if (d <= obs.Radius + Fix32.FromMilli(3600))
                {
                    FixVec2 toObs = (obs.Pos - t.Pos).Normalized();
                    if (FixVec2.Dot(toThreat, toObs) >= Fix32.FromMilli(400))
                    {
                        coverObsIdx = i;
                        return CoverKind.Terrain;
                    }
                }
            }

            // Crater cover: soldier standing inside an excavated crater (< 0.78 * R)
            for (int c = 0; c < CraterCount; c++)
            {
                Fix32 rIn = (Craters[c].Radius * Fix32.FromMilli(780));
                long rInSq = (long)rIn.Raw * rIn.Raw;
                if (FixVec2.DistSqRaw(t.Pos, Craters[c].Pos) <= rInSq)
                {
                    return CoverKind.Crater;
                }
            }

            FixVec2 s1 = t.Pos + toThreat * Fix32.FromMilli(2500);
            FixVec2 s2 = t.Pos + toThreat * Fix32.FromMilli(4500);
            if (Map.BlocksSight(Map.WorldToCellX(s1.X), Map.WorldToCellZ(s1.Z)) ||
                Map.BlocksSight(Map.WorldToCellX(s2.X), Map.WorldToCellZ(s2.Z)))
            {
                return CoverKind.Terrain;
            }

            return CoverKind.None;
        }

        private void UpdateInfantryUnit(int selfId, ref TankState t, Fix32 dt, Fix32 directSwitchDist)
        {
            Fix32 atkRange = GetAttackRange(t.Kind);
            Fix32 infArrival = Fix32.FromMilli(1100);
            FixVec2 moveDir = FixVec2.Zero;
            bool wantsMove = false;
            int fireTargetId = -1;
            t.Cover = CoverKind.None;
            t.IsProne = 0;

            // Airborne motorcycles follow pure ballistic momentum with zero rider control or dismount
            if (t.MountedBikeId >= 0 && t.MountedBikeId < BikeCount && Bikes[t.MountedBikeId].Airborne != 0)
            {
                t.IsFiring = 0;
                t.AimTargetPos = t.Pos + FixVec2.FromDirAngle(t.HullAngle) * Fix32.FromInt(6);
                t.HullAngVel = Fix32.Zero;
                FixVec2 airMove = t.Vel * dt;
                t.Pos = t.Pos + airMove;
                t.TrackDist = t.TrackDist + airMove.Length();
                Bikes[t.MountedBikeId].WheelDist += airMove.Length();
                return;
            }

            bool groundFireActive = false;
            FixVec2 groundFirePos = FixVec2.Zero;

            if (t.OrderType == OrderType.Move)
            {
                StepMoveOrderPathing(selfId, ref t, directSwitchDist, out wantsMove, out moveDir, allowOrderCompletion: true, overrideArrivalRadius: infArrival);
            }
            else if (t.OrderType == OrderType.AttackGround)
            {
                Fix32 dGround = FixVec2.Distance(t.Pos, t.OrderTargetPos);
                if (dGround <= atkRange && Map.HasLineOfSight(t.Pos, t.OrderTargetPos))
                {
                    groundFireActive = true;
                    groundFirePos = t.OrderTargetPos;
                }
                else
                {
                    StepMoveOrderPathing(selfId, ref t, directSwitchDist, out wantsMove, out moveDir, allowOrderCompletion: false, overrideArrivalRadius: infArrival);
                }
            }
            else if (t.OrderType == OrderType.AttackMove)
            {
                int visibleEnemy = FindNearestVisibleEnemy(selfId, t.Pos, t.Team, atkRange);
                if (visibleEnemy >= 0)
                {
                    fireTargetId = visibleEnemy;
                }
                else
                {
                    StepMoveOrderPathing(selfId, ref t, directSwitchDist, out wantsMove, out moveDir, allowOrderCompletion: true, overrideArrivalRadius: infArrival);
                }
            }
            else if (t.OrderType == OrderType.AttackUnit)
            {
                int tid = t.OrderTargetId;
                if (tid < 0 || tid >= TankCount || Tanks[tid].Alive == 0)
                {
                    t.OrderType = OrderType.None;
                    t.OrderTargetId = -1;
                    t.HomePos = t.Pos;
                }
                else
                {
                    FixVec2 targetPos = Tanks[tid].Pos;
                    Fix32 dist = FixVec2.Distance(t.Pos, targetPos);
                    if (dist <= atkRange && Map.HasLineOfSight(t.Pos, targetPos))
                    {
                        fireTargetId = tid;
                    }
                    else
                    {
                        int oppId = FindNearestVisibleEnemy(selfId, t.Pos, t.Team, atkRange);
                        int gx = Map.WorldToCellX(targetPos.X);
                        int gz = Map.WorldToCellZ(targetPos.Z);
                        FlowField ff = FlowFields.GetOrCompute(gx, gz, CurrentTick);
                        bool primaryReachable = ff.IsReachable(Map, t.Pos);

                        bool shouldMove = true;
                        if (oppId >= 0)
                        {
                            fireTargetId = oppId;
                            if (!primaryReachable) shouldMove = false;
                        }

                        if (shouldMove)
                        {
                            fireTargetId = -1;
                            wantsMove = true;
                            if (dist <= directSwitchDist && Map.HasClearWalkLine(t.Pos, targetPos))
                            {
                                moveDir = (targetPos - t.Pos).Normalized();
                            }
                            else
                            {
                                moveDir = ff.SampleDirection(Map, t.Pos);
                                if (moveDir.LengthSqRaw() == 0 && !(Map.WorldToCellX(t.Pos.X) == ff.GoalX && Map.WorldToCellZ(t.Pos.Z) == ff.GoalZ))
                                    moveDir = FlowFields.GetOrComputeStaticOnly(gx, gz, CurrentTick).SampleDirection(Map, t.Pos);
                            }
                            if (moveDir.LengthSqRaw() == 0)
                                moveDir = (targetPos - t.Pos).Normalized();
                        }
                    }
                }
            }

            if (t.OrderType == OrderType.None)
            {
                fireTargetId = FindNearestVisibleEnemy(selfId, t.Pos, t.Team, atkRange);
                if (fireTargetId == -1 && t.LastAttackerId >= 0)
                {
                    int aid = t.LastAttackerId;
                    if (aid < TankCount && Tanks[aid].Alive != 0 &&
                        FixVec2.Distance(t.Pos, t.HomePos) <= Config.AutoRetaliateLeash &&
                        FixVec2.Distance(Tanks[aid].Pos, t.HomePos) <= atkRange + Config.AutoRetaliateLeash)
                    {
                        FixVec2 ap = Tanks[aid].Pos;
                        int gx = Map.WorldToCellX(ap.X);
                        int gz = Map.WorldToCellZ(ap.Z);
                        FlowField ff = FlowFields.GetOrCompute(gx, gz, CurrentTick);
                        moveDir = ff.SampleDirection(Map, t.Pos);
                        if (moveDir.LengthSqRaw() == 0)
                            moveDir = (ap - t.Pos).Normalized();
                        wantsMove = true;
                    }
                    else
                    {
                        t.LastAttackerId = -1;
                    }
                }
            }

            bool calmHolding = calmHoldTicks[selfId] > 0;
            if (calmHolding)
                calmHoldTicks[selfId]--;

            // E-Moto instant dismount on combat encounter or arrival (suppressed while calm-holding bypass pause)
            if (fireTargetId >= 0)
            {
                ReleaseBikeReservation(ref t);
                if (t.MountedBikeId >= 0) DismountBike(ref t);
            }
            else if (t.MountedBikeId >= 0 && !calmHolding)
            {
                Fix32 goalDist = FixVec2.Distance(t.Pos, t.AssignedGoalPos);
                if (!wantsMove || t.OrderType == OrderType.None || goalDist <= Fix32.FromMilli(2400))
                {
                    DismountBike(ref t);
                }
            }

            if (bikeIgnoreCooldown[selfId] > 0)
                bikeIgnoreCooldown[selfId]--;

            // Long-distance E-Moto mounting when traveling dismounted
            if (BikeCount > 0 && t.MountedBikeId < 0 && fireTargetId < 0 && wantsMove && bikeIgnoreCooldown[selfId] == 0)
            {
                if (t.TargetBikeId >= 0)
                {
                    ref readonly BikeState rb = ref Bikes[t.TargetBikeId];
                    if (rb.Active == 0 || rb.RiderUnitId >= 0 || (rb.ReservedByUnitId >= 0 && rb.ReservedByUnitId != selfId))
                    {
                        t.TargetBikeId = -1;
                        bikeSeekStuckTicks[selfId] = 0;
                    }
                }
                if (t.TargetBikeId < 0)
                {
                    Fix32 tripDist = FixVec2.Distance(t.Pos, t.AssignedGoalPos);
                    if (tripDist >= Fix32.FromInt(16))
                    {
                        int bestBid = -1;
                        Fix32 bestDist = Fix32.FromInt(18);
                        for (int b = 0; b < BikeCount; b++)
                        {
                            if (Bikes[b].Active == 0 || Bikes[b].RiderUnitId >= 0 || Bikes[b].ReservedByUnitId >= 0) continue;
                            Fix32 bd = FixVec2.Distance(t.Pos, Bikes[b].Pos);
                            if (bd < bestDist && bd < tripDist * Fix32.Half)
                            {
                                bestDist = bd;
                                bestBid = b;
                            }
                        }
                        if (bestBid >= 0)
                        {
                            Bikes[bestBid].ReservedByUnitId = selfId;
                            t.TargetBikeId = bestBid;
                            bikeSeekStuckTicks[selfId] = 0;
                        }
                    }
                }
                if (t.TargetBikeId >= 0)
                {
                    FixVec2 bikePos = Bikes[t.TargetBikeId].Pos;
                    Fix32 dBike = FixVec2.Distance(t.Pos, bikePos);
                    if (dBike <= Fix32.FromMilli(1600))
                    {
                        int bid = t.TargetBikeId;
                        t.MountedBikeId = bid;
                        t.TargetBikeId = -1;
                        bikeSeekStuckTicks[selfId] = 0;
                        Bikes[bid].RiderUnitId = selfId;
                        Bikes[bid].ReservedByUnitId = selfId;
                        t.Pos = Bikes[bid].Pos;
                        t.HullAngle = Bikes[bid].Yaw;
                        t.TurretAngle = Bikes[bid].Yaw;
                        t.HullAngVel = Fix32.Zero;
                        t.Vel = Bikes[bid].Vel;
                    }
                    else
                    {
                        if (t.Vel.Length() < Fix32.FromMilli(400))
                            bikeSeekStuckTicks[selfId]++;
                        else
                            bikeSeekStuckTicks[selfId] = 0;

                        if (bikeSeekStuckTicks[selfId] > 25)
                        {
                            ReleaseBikeReservation(ref t);
                            bikeSeekStuckTicks[selfId] = 0;
                            bikeIgnoreCooldown[selfId] = 60;
                        }
                        else
                        {
                            wantsMove = true;
                            if (Map.HasClearWalkLine(t.Pos, bikePos))
                            {
                                moveDir = (bikePos - t.Pos).Normalized();
                            }
                            else
                            {
                                int bgx = Map.WorldToCellX(bikePos.X);
                                int bgz = Map.WorldToCellZ(bikePos.Z);
                                FixVec2 ffDir = FlowFields.GetOrCompute(bgx, bgz, CurrentTick).SampleDirection(Map, t.Pos);
                                moveDir = ffDir.LengthSqRaw() > 0 ? ffDir : (bikePos - t.Pos).Normalized();
                            }
                        }
                    }
                }
            }

            // Evaluate cover & Rifleman tactical cover seeking
            if (t.CoverEvalCooldown > 0) t.CoverEvalCooldown--;
            int threatId = fireTargetId >= 0 ? fireTargetId : FindNearestVisibleEnemy(selfId, t.Pos, t.Team, Fix32.FromInt(75));
            if (t.MountedBikeId < 0 && threatId >= 0)
            {
                FixVec2 threatPos = Tanks[threatId].Pos;
                t.Cover = EvaluateCoverAgainst(selfId, in t, threatPos, out _, out _);

                if (t.Kind == UnitKind.Rifleman && t.TargetBikeId < 0 && fireTargetId >= 0 && t.OrderType != OrderType.Move)
                {
                    if (t.Cover != CoverKind.None)
                    {
                        t.HasCoverGoal = 0;
                    }
                    else
                    {
                        if (t.HasCoverGoal == 0 && t.CoverEvalCooldown == 0)
                        {
                            t.CoverEvalCooldown = 14;
                            if (TryFindCoverSpot(selfId, in t, threatPos, out FixVec2 cSpot))
                            {
                                t.CoverGoalPos = cSpot;
                                t.HasCoverGoal = 1;
                            }
                        }
                        if (t.HasCoverGoal != 0)
                        {
                            Fix32 dCov = FixVec2.Distance(t.Pos, t.CoverGoalPos);
                            if (dCov > Fix32.FromMilli(1350))
                            {
                                wantsMove = true;
                                moveDir = (t.CoverGoalPos - t.Pos).Normalized();
                                fireTargetId = -1;
                            }
                            else
                            {
                                t.HasCoverGoal = 0;
                            }
                        }
                    }
                }
            }

            if (!wantsMove && t.MountedBikeId < 0 && t.AoeDisperseTicks > 0 && t.AoeDisperseDir.LengthSqRaw() > 0 &&
                t.Cover != CoverKind.Tank && t.Cover != CoverKind.Crater && t.OrderType != OrderType.AttackGround)
            {
                wantsMove = true;
                moveDir = t.AoeDisperseDir;
            }

            if (calmHolding)
                wantsMove = false;

            if (t.MountedBikeId >= 0)
                ApplyBikeSteeringAndDrive(selfId, ref t, wantsMove, moveDir, dt);
            else
                ApplyInfantrySteeringAndDrive(selfId, ref t, wantsMove, moveDir, fireTargetId, dt);

            if (t.MountedBikeId < 0 && !wantsMove && (fireTargetId >= 0 || groundFireActive))
            {
                if (t.Kind == UnitKind.Sniper)
                {
                    t.IsProne = 1;
                    if (t.Cover == CoverKind.None) t.Cover = CoverKind.Prone;
                }
                FixVec2 tgtPos = groundFireActive ? groundFirePos : Tanks[fireTargetId].Pos;
                FixVec2 aimVec = tgtPos - t.Pos;
                Fix32 desiredAim = Fix32.Atan2(aimVec.Z, aimVec.X);
                Fix32 aimRate = Fix32.FromInt(14) * dt;
                t.HullAngle = Fix32.MoveTowardsAngle(t.HullAngle, desiredAim, aimRate);
                t.TurretAngle = Fix32.MoveTowardsAngle(t.TurretAngle, desiredAim, aimRate);
                t.IsFiring = 1;
                t.AimTargetPos = tgtPos;

                Fix32 err = Fix32.Abs(Fix32.DeltaAngle(t.TurretAngle, desiredAim));
                if (err <= Config.FireConeRad && t.ReloadTicks == 0)
                {
                    if (groundFireActive)
                    {
                        FireGroundShell(ref t, desiredAim, groundFirePos);
                    }
                    else
                    {
                        FireProjectile(ref t, desiredAim);
                        if (Tanks[fireTargetId].Kind == UnitKind.Drone)
                            Tanks[fireTargetId].EvadeTicks = 80;
                    }
                }
            }
            else
            {
                t.IsFiring = 0;
                t.AimTargetPos = t.Pos + FixVec2.FromDirAngle(t.HullAngle) * Fix32.FromInt(6);
            }
        }

        private bool IsPointBlockedByTankOrWall(FixVec2 pt, Fix32 radius)
        {
            int cx = Map.WorldToCellX(pt.X);
            int cz = Map.WorldToCellZ(pt.Z);
            if (!Map.InBounds(cx, cz) || Map.IsRawStaticBlocked(cx, cz))
                return true;

            Fix32 radSqMargin = Fix32.FromMilli(2650) + radius + Fix32.FromMilli(550);
            return Spatial.HasAnyTankWithin(pt, radSqMargin);
        }

        private bool IsForwardBlockedByTankOrWall(FixVec2 pos, FixVec2 refDir, Fix32 selfR, Fix32 lookDist)
        {
            if (IsPointBlockedByTankOrWall(pos + refDir * (lookDist / 2), selfR)) return true;
            if (IsPointBlockedByTankOrWall(pos + refDir * lookDist, selfR)) return true;
            return false;
        }

        private sbyte ChooseClearBypassSide(int selfId, FixVec2 pos, FixVec2 refDir, Fix32 selfR)
        {
            FixVec2 rightTang = new FixVec2(refDir.Z, -refDir.X);
            FixVec2 leftTang = new FixVec2(-refDir.Z, refDir.X);

            int ScoreSide(FixVec2 tang)
            {
                int score = 0;
                FixVec2 diag = (refDir * Fix32.FromMilli(450) + tang * Fix32.FromMilli(880)).Normalized();
                FixVec2 p1 = pos + tang * Fix32.FromMilli(3500);
                FixVec2 p2 = pos + tang * Fix32.FromInt(7);
                FixVec2 p3 = pos + diag * Fix32.FromInt(5);
                Fix32 tankCheck = Fix32.FromMilli(2650) + selfR + Fix32.FromMilli(750);

                for (int idx = 0; idx < 3; idx++)
                {
                    FixVec2 pt = idx == 0 ? p1 : (idx == 1 ? p2 : p3);
                    int cx = Map.WorldToCellX(pt.X);
                    int cz = Map.WorldToCellZ(pt.Z);
                    if (!Map.InBounds(cx, cz) || Map.IsRawStaticBlocked(cx, cz))
                        score += 100;
                    score += Spatial.CountTanksWithin(pt, tankCheck) * 60;
                }
                return score;
            }

            int rightScore = ScoreSide(rightTang);
            int leftScore = ScoreSide(leftTang);
            if (rightScore < leftScore) return 1;
            if (leftScore < rightScore) return -1;
            return (sbyte)(selfId % 2 == 0 ? 1 : -1);
        }

        private void ApplyBikeSteeringAndDrive(int selfId, ref TankState t, bool wantsMove, FixVec2 moveDir, Fix32 dt)
        {
            int bid = t.MountedBikeId;
            bool inForest = Map.IsForestWorld(t.Pos);
            Fix32 maxSpeed = Fix32.FromInt(12) * (inForest ? Fix32.FromMilli(820) : Fix32.One);
            Fix32 accel = Fix32.FromMilli(9500);
            Fix32 brakeDecel = Fix32.FromInt(14);
            Fix32 tractionAccel = Fix32.FromInt(22);
            Fix32 maxTurnRate = Fix32.FromMilli(3200);
            Fix32 turnAccel = Fix32.FromInt(11);
            Fix32 yawDeadband = Fix32.FromMilli(45);
            Fix32 selfR = Fix32.FromMilli(1100);

            if (wantsMove && moveDir.LengthSqRaw() > 0)
            {
                FixVec2 refDir = moveDir.Normalized();
                FixVec2 sepForce = FixVec2.Zero;
                Fix32 maxHeadBlock = Fix32.Zero;
                FixVec2 blockerAway = FixVec2.Zero;
                Fix32 queryRad = Fix32.FromInt(7);
                int nCount = Spatial.QueryRadius(t.Pos, queryRad, Tanks, queryBuffer, QueryCap);
                for (int k = 0; k < nCount; k++)
                {
                    int otherId = queryBuffer[k];
                    if (otherId == selfId) continue;
                    if (Tanks[otherId].Kind == UnitKind.Drone) continue;
                    if (Tanks[otherId].Alive == 0 && Tanks[otherId].Kind != UnitKind.Tank) continue;

                    FixVec2 diff = t.Pos - Tanks[otherId].Pos;
                    Fix32 d = diff.Length();
                    if (d <= Fix32.Epsilon) continue;

                    bool isFootSoldier = Tanks[otherId].Alive != 0 && Tanks[otherId].Kind != UnitKind.Tank && Tanks[otherId].MountedBikeId < 0;
                    if (isFootSoldier)
                    {
                        Fix32 footComfort = Fix32.FromMilli(2000);
                        if (d < footComfort)
                        {
                            Fix32 fw = (footComfort - d) / footComfort;
                            sepForce = sepForce + (diff / d) * (fw * Fix32.FromMilli(350));
                        }
                        continue;
                    }

                    bool isTankObs = Tanks[otherId].Kind == UnitKind.Tank;
                    Fix32 otherR = Tanks[otherId].Alive == 0
                        ? Fix32.FromMilli(3200)
                        : (isTankObs ? Fix32.FromMilli(2650) : Fix32.FromMilli(1100));
                    Fix32 comfort = (selfR + otherR) * Fix32.FromMilli(1180);
                    FixVec2 away = diff / d;
                    Fix32 aheadDot = FixVec2.Dot(refDir, -away);

                    if (d < comfort)
                    {
                        Fix32 w = (comfort - d) / comfort;
                        sepForce = sepForce + away * (w * Fix32.FromMilli(850));
                    }

                    bool blocksHead = isTankObs || Tanks[otherId].Vel.LengthSqRaw() < Fix32.FromInt(1).Raw;
                    Fix32 blockRange = comfort + Fix32.FromMilli(800);
                    if (blocksHead && aheadDot > Fix32.FromMilli(280) && d < blockRange)
                    {
                        Fix32 hardD = selfR + otherR;
                        Fix32 denom = Fix32.Max(Fix32.Half, blockRange - hardD);
                        Fix32 block = Fix32.Clamp((blockRange - d) / denom, Fix32.Zero, Fix32.One);
                        if (block > maxHeadBlock)
                        {
                            maxHeadBlock = block;
                            blockerAway = away;
                        }
                    }
                }

                if (Map.HasBuildings && wallContactTicks[selfId] > 0)
                    sepForce = sepForce * Fix32.FromMilli(400);

                FixVec2 steerDir;
                bool forwardBlocked = maxHeadBlock > Fix32.FromMilli(150) ||
                    (bypassHoldTicks[selfId] > 0 && IsForwardBlockedByTankOrWall(t.Pos, refDir, selfR, Fix32.FromMilli(4800)));

                if (forwardBlocked)
                {
                    if (bypassHoldTicks[selfId] == 0 || bypassSide[selfId] == 0)
                    {
                        bypassSide[selfId] = ChooseClearBypassSide(selfId, t.Pos, refDir, selfR);
                        bypassHoldTicks[selfId] = 24;
                    }
                    FixVec2 tang = bypassSide[selfId] >= 0
                        ? new FixVec2(refDir.Z, -refDir.X)
                        : new FixVec2(-refDir.Z, refDir.X);
                    Fix32 wrapW = Fix32.Clamp(Fix32.Max(maxHeadBlock, Fix32.FromMilli(780)), Fix32.FromMilli(780), Fix32.One);
                    FixVec2 wrapVec = refDir * (Fix32.One - wrapW) + tang * wrapW;
                    if (maxHeadBlock >= Fix32.FromMilli(750))
                        wrapVec = wrapVec + blockerAway * Fix32.FromMilli(400);
                    wrapVec = wrapVec + sepForce * Fix32.FromMilli(250);
                    steerDir = wrapVec.LengthSqRaw() > 0 ? wrapVec.Normalized() : tang;
                }
                else
                {
                    Fix32 backComp = FixVec2.Dot(sepForce, refDir);
                    Fix32 maxBack = -Fix32.FromMilli(350);
                    if (backComp < maxBack)
                        sepForce = sepForce - refDir * (backComp - maxBack);

                    Fix32 maxSepMag = Fix32.One;
                    if (sepForce.LengthSqRaw() > (long)maxSepMag.Raw * maxSepMag.Raw)
                        sepForce = sepForce.Normalized() * maxSepMag;

                    FixVec2 steer = refDir + sepForce;
                    steerDir = steer.LengthSqRaw() > 0 ? steer.Normalized() : refDir;
                }

                Fix32 targetYaw = Fix32.Atan2(steerDir.Z, steerDir.X);
                Fix32 angErr = Fix32.DeltaAngle(t.HullAngle, targetYaw);
                Fix32 absAngErr = Fix32.Abs(angErr);
                Fix32 desiredAngVel = Fix32.Zero;
                if (absAngErr > yawDeadband)
                {
                    Fix32 brakeAngVel = Fix32.Sqrt(turnAccel * 2 * absAngErr);
                    Fix32 mag = Fix32.Min(maxTurnRate, brakeAngVel);
                    desiredAngVel = angErr.Raw >= 0 ? mag : -mag;
                }
                t.HullAngVel = MoveTowardsFix(t.HullAngVel, desiredAngVel, turnAccel * dt);
                t.HullAngle = Fix32.NormalizeAngle(t.HullAngle + t.HullAngVel * dt);
                t.TurretAngle = t.HullAngle;

                FixVec2 hullFwd = FixVec2.FromDirAngle(t.HullAngle);
                Fix32 align = FixVec2.Dot(hullFwd, steerDir);
                Fix32 speedScale = align >= Fix32.FromMilli(550)
                    ? align
                    : (align >= Fix32.FromMilli(200) ? ((align - Fix32.FromMilli(200)) * Fix32.FromMilli(1570)) : Fix32.Zero);
                Fix32 desiredSpeed = maxSpeed * speedScale;

                Fix32 distToSlot = FixVec2.Distance(t.Pos, t.AssignedGoalPos);
                if (distToSlot < Fix32.FromInt(7))
                {
                    Fix32 brakeDist = Fix32.Max(Fix32.Zero, distToSlot - Fix32.FromMilli(300));
                    Fix32 cap = Fix32.Sqrt(brakeDecel * 2 * brakeDist);
                    desiredSpeed = Fix32.Min(desiredSpeed, Fix32.Max(Fix32.FromMilli(1200), cap));
                }

                Fix32 curFwdSpeed = Fix32.Max(Fix32.Zero, FixVec2.Dot(t.Vel, hullFwd));
                Fix32 rate = desiredSpeed > curFwdSpeed ? accel : brakeDecel;
                Fix32 nextSpeed = MoveTowardsFix(curFwdSpeed, desiredSpeed, rate * dt);
                t.Vel = MoveTowardsVec(t.Vel, hullFwd * nextSpeed, tractionAccel * dt);

                if (bid >= 0 && bid < BikeCount)
                {
                    Fix32 targetRoll = Fix32.Clamp((t.HullAngVel * curFwdSpeed) * Fix32.FromMilli(24), -Fix32.FromMilli(420), Fix32.FromMilli(420));
                    Bikes[bid].RollRad = MoveTowardsFix(Bikes[bid].RollRad, targetRoll, Fix32.FromMilli(2800) * dt);
                }
            }
            else
            {
                t.HullAngVel = MoveTowardsFix(t.HullAngVel, Fix32.Zero, turnAccel * dt);
                t.HullAngle = Fix32.NormalizeAngle(t.HullAngle + t.HullAngVel * dt);
                t.TurretAngle = t.HullAngle;
                t.Vel = MoveTowardsVec(t.Vel, FixVec2.Zero, brakeDecel * dt);
                if (bid >= 0 && bid < BikeCount)
                    Bikes[bid].RollRad = MoveTowardsFix(Bikes[bid].RollRad, Fix32.Zero, Fix32.FromMilli(2800) * dt);
            }

            FixVec2 stepMove = t.Vel * dt;
            t.Pos = t.Pos + stepMove;
            t.TrackDist = t.TrackDist + stepMove.Length();
            if (bid >= 0 && bid < BikeCount)
                Bikes[bid].WheelDist += stepMove.Length();
        }

        private void ApplyInfantrySteeringAndDrive(int selfId, ref TankState t, bool wantsMove, FixVec2 moveDir, int fireTargetId, Fix32 dt)
        {
            bool inForest = Map.IsForestWorld(t.Pos);
            Fix32 maxSpeed = GetUnitSpeed(t.Kind) * (inForest ? GetForestSpeedMul(t.Kind) : Fix32.One);
            if (Config.EnableLogisticsState) maxSpeed = ApplyLogisticsSpeedScale(in t, maxSpeed);
            Fix32 accel = Fix32.FromInt(18);
            Fix32 decel = Fix32.FromInt(24);
            Fix32 turnRate = Fix32.FromInt(t.Kind == UnitKind.Rifleman ? 12 : 10);
            Fix32 selfR = GetUnitRadius(t.Kind);

            if (wantsMove && moveDir.LengthSqRaw() > 0)
            {
                FixVec2 refDir = moveDir.Normalized();
                FixVec2 sepForce = FixVec2.Zero;
                Fix32 maxHeadBlock = Fix32.Zero;
                FixVec2 blockerAway = FixVec2.Zero;
                Fix32 queryRad = Fix32.FromInt(7);
                int nCount = Spatial.QueryRadius(t.Pos, queryRad, Tanks, queryBuffer, QueryCap);
                for (int k = 0; k < nCount; k++)
                {
                    int otherId = queryBuffer[k];
                    if (otherId == selfId) continue;
                    if (Tanks[otherId].Kind == UnitKind.Drone) continue;
                    if (Tanks[otherId].Alive == 0 && Tanks[otherId].Kind != UnitKind.Tank) continue;

                    FixVec2 diff = t.Pos - Tanks[otherId].Pos;
                    Fix32 d = diff.Length();
                    if (d <= Fix32.Epsilon) continue;

                    bool isTankObs = Tanks[otherId].Kind == UnitKind.Tank;
                    Fix32 otherR = Tanks[otherId].Alive == 0
                        ? Fix32.FromMilli(3200)
                        : (isTankObs ? Fix32.FromMilli(2650) : (Tanks[otherId].MountedBikeId >= 0 ? Fix32.FromMilli(1100) : GetUnitRadius(Tanks[otherId].Kind)));
                    Fix32 comfort = (selfR + otherR) * Fix32.FromMilli(1180);
                    FixVec2 away = diff / d;
                    Fix32 aheadDot = FixVec2.Dot(refDir, -away);

                    if (d < comfort)
                    {
                        Fix32 w = (comfort - d) / comfort;
                        sepForce = sepForce + away * (w * Fix32.FromMilli(850));
                    }

                    Fix32 blockRange = comfort + Fix32.FromMilli(800);
                    if (isTankObs && aheadDot > Fix32.FromMilli(280) && d < blockRange)
                    {
                        Fix32 hardD = selfR + otherR;
                        Fix32 denom = Fix32.Max(Fix32.Half, blockRange - hardD);
                        Fix32 block = Fix32.Clamp((blockRange - d) / denom, Fix32.Zero, Fix32.One);
                        if (block > maxHeadBlock)
                        {
                            maxHeadBlock = block;
                            blockerAway = away;
                        }
                    }
                }

                if (Map.HasBuildings && wallContactTicks[selfId] > 0)
                {
                    sepForce = sepForce * Fix32.Half;
                    turnRate = turnRate * Fix32.FromMilli(650);
                }

                FixVec2 steerDir;
                bool forwardBlocked = maxHeadBlock > Fix32.FromMilli(150) ||
                    (bypassHoldTicks[selfId] > 0 && IsForwardBlockedByTankOrWall(t.Pos, refDir, selfR, Fix32.FromMilli(4400)));

                if (forwardBlocked)
                {
                    if (bypassHoldTicks[selfId] == 0 || bypassSide[selfId] == 0)
                    {
                        bypassSide[selfId] = ChooseClearBypassSide(selfId, t.Pos, refDir, selfR);
                        bypassHoldTicks[selfId] = 24;
                    }
                    FixVec2 tang = bypassSide[selfId] >= 0
                        ? new FixVec2(refDir.Z, -refDir.X)
                        : new FixVec2(-refDir.Z, refDir.X);
                    Fix32 wrapW = Fix32.Clamp(Fix32.Max(maxHeadBlock, Fix32.FromMilli(780)), Fix32.FromMilli(780), Fix32.One);
                    FixVec2 wrapVec = refDir * (Fix32.One - wrapW) + tang * wrapW;
                    if (maxHeadBlock >= Fix32.FromMilli(750))
                        wrapVec = wrapVec + blockerAway * Fix32.FromMilli(400);
                    wrapVec = wrapVec + sepForce * Fix32.FromMilli(250);
                    steerDir = wrapVec.LengthSqRaw() > 0 ? wrapVec.Normalized() : tang;
                }
                else
                {
                    Fix32 backComp = FixVec2.Dot(sepForce, refDir);
                    Fix32 maxBack = -Fix32.FromMilli(450);
                    if (backComp < maxBack)
                        sepForce = sepForce - refDir * (backComp - maxBack);

                    Fix32 maxSepMag = Fix32.FromMilli(1050);
                    if (sepForce.LengthSqRaw() > (long)maxSepMag.Raw * maxSepMag.Raw)
                        sepForce = sepForce.Normalized() * maxSepMag;

                    FixVec2 steer = refDir + sepForce;
                    steerDir = steer.LengthSqRaw() > 0 ? steer.Normalized() : refDir;
                }

                Fix32 desiredSpeed = maxSpeed;
                Fix32 distToSlot = FixVec2.Distance(t.Pos, t.AssignedGoalPos);
                if (distToSlot < Fix32.FromInt(4))
                {
                    Fix32 cap = Fix32.Sqrt(decel * 2 * Fix32.Max(Fix32.Zero, distToSlot - Fix32.FromMilli(200)));
                    desiredSpeed = Fix32.Min(desiredSpeed, Fix32.Max(Fix32.FromMilli(900), cap));
                }

                FixVec2 desiredVel = steerDir * desiredSpeed;
                t.Vel = MoveTowardsVec(t.Vel, desiredVel, accel * dt);
                Fix32 actualSpd = t.Vel.Length();
                if (actualSpd > Fix32.FromMilli(550))
                {
                    Fix32 targetYaw = Fix32.Atan2(t.Vel.Z, t.Vel.X);
                    t.HullAngle = Fix32.MoveTowardsAngle(t.HullAngle, targetYaw, turnRate * dt);
                    t.TurretAngle = t.HullAngle;
                }
            }
            else
            {
                t.Vel = MoveTowardsVec(t.Vel, FixVec2.Zero, decel * dt);
            }

            FixVec2 stepMove = t.Vel * dt;
            t.Pos = t.Pos + stepMove;
            t.TrackDist = t.TrackDist + stepMove.Length();
        }

        private void ApplyHullSteeringAndDrive(int selfId, ref TankState t, bool wantsMove, FixVec2 moveDir, int fireTargetId, Fix32 dt, Fix32 forestTurnScale)
        {
            Fix32 comfortDist = Map.HasBuildings ? Fix32.FromMilli(10500) : Fix32.FromMilli(14500);
            Fix32 sepRadius = Map.HasBuildings ? Fix32.FromMilli(11500) : Fix32.FromMilli(15500);
            Fix32 wreckSep = Fix32.FromMilli(5800);
            Fix32 yawDeadband = Fix32.FromMilli(35); // ~2 deg

            bool inForest = Map.IsForestWorld(t.Pos);
            Fix32 terrainSpeedScale = inForest ? Config.ForestSpeedMultiplier : Fix32.One;
            if (t.IsWading != 0)
                terrainSpeedScale = terrainSpeedScale * Fix32.FromMilli(700);
            Fix32 effTurnRate = inForest ? (Config.HullTurnRateRad * forestTurnScale) : Config.HullTurnRateRad;
            Fix32 effTurnAccel = inForest ? (Config.HullTurnAccelRad * forestTurnScale) : Config.HullTurnAccelRad;
            Fix32 maxAllowedSpeed = Config.TankSpeed * terrainSpeedScale;
            if (Config.EnableLogisticsState) maxAllowedSpeed = ApplyLogisticsSpeedScale(in t, maxAllowedSpeed);

            if (wantsMove && moveDir.LengthSqRaw() > 0)
            {
                FixVec2 hullFwd = FixVec2.FromDirAngle(t.HullAngle);
                FixVec2 refDir = moveDir.Normalized();
                FixVec2 sepForce = FixVec2.Zero;
                Fix32 yieldSpeedCap = maxAllowedSpeed;
                int nCount = Spatial.QueryRadius(t.Pos, sepRadius, Tanks, queryBuffer, QueryCap);
                for (int k = 0; k < nCount; k++)
                {
                    int otherId = queryBuffer[k];
                    if (otherId == selfId) continue;
                    if (Tanks[otherId].Kind != UnitKind.Tank) continue;
                    FixVec2 diff = t.Pos - Tanks[otherId].Pos;
                    Fix32 d = diff.Length();
                    if (Tanks[otherId].Alive == 0)
                    {
                        if (d > Fix32.Epsilon && d < wreckSep)
                        {
                            Fix32 w = (wreckSep - d) / wreckSep;
                            Fix32 w2 = w * w;
                            FixVec2 away = diff.Normalized();
                            FixVec2 t1 = new FixVec2(-away.Z, away.X);
                            FixVec2 t2 = new FixVec2(away.Z, -away.X);
                            FixVec2 tangent = FixVec2.Dot(t1, refDir) >= Fix32.Zero ? t1 : t2;
                            sepForce = sepForce + away * (w2 * Fix32.FromMilli(900)) + tangent * (w * Fix32.FromMilli(1100));
                        }
                    }
                    else if (d > Fix32.Epsilon && d < comfortDist)
                    {
                        FixVec2 away = diff.Normalized();
                        FixVec2 toOther = -away;
                        Fix32 aheadDot = FixVec2.Dot(refDir, toOther);
                        FixVec2 otherFwd = FixVec2.FromDirAngle(Tanks[otherId].HullAngle);
                        Fix32 headingDot = FixVec2.Dot(refDir, otherFwd);
                        Fix32 otherSpd = Tanks[otherId].Vel.Length();
                        bool otherMoving = otherSpd > Fix32.FromMilli(500);
                        bool sameDirAlly = Tanks[otherId].Team == t.Team && headingDot > Fix32.FromMilli(450) && otherMoving;

                        Fix32 noseAheadDot = FixVec2.Dot(hullFwd, toOther);
                        if (noseAheadDot > Fix32.FromMilli(850) && d < Fix32.FromMilli(8800))
                        {
                            if (sameDirAlly)
                            {
                                Fix32 tightD = Map.HasBuildings ? Fix32.FromMilli(5950) : Fix32.FromMilli(6200);
                                Fix32 matchScale = Map.HasBuildings ? Fix32.FromMilli(900) : Fix32.FromMilli(800);
                                Fix32 matchSpd = d <= tightD ? (otherSpd * matchScale) : otherSpd;
                                Fix32 gapFrac = Fix32.Clamp((d - Fix32.FromMilli(6200)) / Fix32.FromMilli(2600), Fix32.Zero, Fix32.One);
                                Fix32 cap = matchSpd + (maxAllowedSpeed - matchSpd) * gapFrac;
                                if (cap < yieldSpeedCap) yieldSpeedCap = Fix32.Max(Fix32.Zero, cap);
                            }
                            else if (d < Fix32.FromMilli(8200))
                            {
                                Fix32 floorSpd = Map.HasBuildings ? Fix32.FromMilli(2600) : Fix32.FromMilli(1400);
                                Fix32 gapFrac = Fix32.Clamp((d - Fix32.FromMilli(5800)) / Fix32.FromMilli(2400), Fix32.Zero, Fix32.One);
                                Fix32 cap = floorSpd + (maxAllowedSpeed - floorSpd) * gapFrac;
                                if (cap < yieldSpeedCap) yieldSpeedCap = cap;
                            }
                        }

                        Fix32 w = (comfortDist - d) / comfortDist;
                        Fix32 w2 = w * w;
                        if (sameDirAlly && aheadDot > Fix32.FromMilli(680))
                        {
                            sepForce = sepForce + away * (w2 * Fix32.FromMilli(850));
                        }
                        else
                        {
                            sepForce = sepForce + away * (w2 * Fix32.FromMilli(1650));
                        }

                        if (headingDot < -Fix32.FromMilli(250) && aheadDot > Fix32.Zero)
                        {
                            FixVec2 passRight = new FixVec2(away.Z, -away.X);
                            sepForce = sepForce + passRight * (w * Fix32.FromMilli(850));
                        }
                        else if (aheadDot > Fix32.FromMilli(550) && d < Fix32.FromMilli(13500) &&
                                 (!otherMoving || (Tanks[otherId].Team == t.Team && otherSpd < (maxAllowedSpeed * Fix32.FromMilli(850)))))
                        {
                            // Compute overtake side relative to goal refDir (not rotating hullFwd!) to eliminate steering feedback oscillation
                            FixVec2 sideDir;
                            if (t.TacticalRole == 1)
                                sideDir = new FixVec2(refDir.Z, -refDir.X);
                            else if (t.TacticalRole == 2)
                                sideDir = new FixVec2(-refDir.Z, refDir.X);
                            else if (Map.HasBuildings)
                            {
                                if (bypassHoldTicks[selfId] == 0 || bypassSide[selfId] == 0)
                                {
                                    Fix32 cross = refDir.X * toOther.Z - refDir.Z * toOther.X;
                                    if (Fix32.Abs(cross) < Fix32.FromMilli(80))
                                        bypassSide[selfId] = (sbyte)(otherId < selfId ? 1 : -1);
                                    else
                                        bypassSide[selfId] = (sbyte)(cross >= Fix32.Zero ? 1 : -1);
                                    bypassHoldTicks[selfId] = 18;
                                }
                                sideDir = bypassSide[selfId] >= 0
                                    ? new FixVec2(refDir.Z, -refDir.X)
                                    : new FixVec2(-refDir.Z, refDir.X);
                            }
                            else
                            {
                                Fix32 cross = refDir.X * toOther.Z - refDir.Z * toOther.X;
                                if (Fix32.Abs(cross) < Fix32.FromMilli(80))
                                    sideDir = (otherId < selfId) ? new FixVec2(refDir.Z, -refDir.X) : new FixVec2(-refDir.Z, refDir.X);
                                else
                                    sideDir = cross >= Fix32.Zero
                                        ? new FixVec2(refDir.Z, -refDir.X)
                                        : new FixVec2(-refDir.Z, refDir.X);
                            }
                            sepForce = sepForce + sideDir * (w * Fix32.FromMilli(1050));
                        }
                    }
                }

                // Wall lookahead steer so hulls turn smoothly clear of cliff corners rather than scraping sideways
                Fix32 probeDist = Fix32.FromMilli(4800);
                Fix32 probeAngle = Fix32.FromMilli(524); // ~30 deg
                FixVec2 leftProbe = t.Pos + FixVec2.FromDirAngle(t.HullAngle + probeAngle) * probeDist;
                FixVec2 rightProbe = t.Pos + FixVec2.FromDirAngle(t.HullAngle - probeAngle) * probeDist;
                bool allowWadeProbe = Map.HasBuildings && Config.AllowTankWading;
                bool leftWall = Map.HasBuildings
                    ? Map.IsRawStaticBlocked(Map.WorldToCellX(leftProbe.X), Map.WorldToCellZ(leftProbe.Z), allowWadeProbe)
                    : Map.IsRawStaticBlocked(Map.WorldToCellX(leftProbe.X), Map.WorldToCellZ(leftProbe.Z));
                bool rightWall = Map.HasBuildings
                    ? Map.IsRawStaticBlocked(Map.WorldToCellX(rightProbe.X), Map.WorldToCellZ(rightProbe.Z), allowWadeProbe)
                    : Map.IsRawStaticBlocked(Map.WorldToCellX(rightProbe.X), Map.WorldToCellZ(rightProbe.Z));
                if (leftWall != rightWall)
                {
                    FixVec2 hullRight = new FixVec2(hullFwd.Z, -hullFwd.X);
                    sepForce = sepForce + (leftWall ? hullRight : -hullRight) * Fix32.FromMilli(650);
                }

                if (Map.HasBuildings && (wallContactTicks[selfId] > 0 || Map.IsStaticBlocked(Map.WorldToCellX(t.Pos.X), Map.WorldToCellZ(t.Pos.Z), allowWadeProbe)))
                {
                    sepForce = sepForce * Fix32.FromMilli(350);
                }

                Fix32 backComp = FixVec2.Dot(sepForce, refDir);
                Fix32 maxBack = -Fix32.FromMilli(550);
                if (backComp < maxBack)
                {
                    sepForce = sepForce - refDir * (backComp - maxBack);
                }

                Fix32 maxSepMag = Fix32.FromMilli(1200);
                if (sepForce.LengthSqRaw() > (long)maxSepMag.Raw * maxSepMag.Raw)
                    sepForce = sepForce.Normalized() * maxSepMag;

                FixVec2 combined = moveDir + sepForce;
                FixVec2 steerDir = combined.LengthSqRaw() > 0 ? combined.Normalized() : moveDir;
                Fix32 targetYaw = Fix32.Atan2(steerDir.Z, steerDir.X);
                Fix32 angErr = Fix32.DeltaAngle(t.HullAngle, targetYaw);
                Fix32 desiredAngVel = Fix32.Zero;
                Fix32 absAngErr = Fix32.Abs(angErr);
                Fix32 effYawDeadband = (Map.HasBuildings && wallContactTicks[selfId] > 0 && t.Vel.LengthSqRaw() < (long)Fix32.FromInt(2).Raw * Fix32.FromInt(2).Raw)
                    ? Fix32.FromMilli(105)
                    : yawDeadband;
                if (absAngErr > effYawDeadband)
                {
                    Fix32 brakeAngVel = Fix32.Sqrt(effTurnAccel * 2 * absAngErr);
                    Fix32 mag = Fix32.Min(effTurnRate, brakeAngVel);
                    desiredAngVel = angErr.Raw >= 0 ? mag : -mag;
                }
                t.HullAngVel = MoveTowardsFix(t.HullAngVel, desiredAngVel, effTurnAccel * dt);
                t.HullAngle = Fix32.NormalizeAngle(t.HullAngle + t.HullAngVel * dt);

                hullFwd = FixVec2.FromDirAngle(t.HullAngle);
                Fix32 align = FixVec2.Dot(hullFwd, steerDir);
                Fix32 speedScale = align >= Fix32.FromMilli(500)
                    ? align
                    : (align >= Fix32.FromMilli(250) ? (align - Fix32.FromMilli(250)) * 2 : Fix32.Zero);
                Fix32 desiredSpeed = Fix32.Min(yieldSpeedCap, maxAllowedSpeed * speedScale);

                if (t.OrderType == OrderType.Move || (t.OrderType == OrderType.AttackMove && fireTargetId < 0))
                {
                    Fix32 distToSlot = FixVec2.Distance(t.Pos, t.AssignedGoalPos);
                    if (distToSlot < Fix32.FromInt(10))
                    {
                        Fix32 brakeDist = Fix32.Max(Fix32.Zero, distToSlot - Fix32.FromMilli(400));
                        Fix32 arrivalCap = Fix32.Sqrt(Config.TankDecel * 2 * brakeDist);
                        Fix32 minCreep = Fix32.FromMilli(1200);
                        desiredSpeed = Fix32.Min(desiredSpeed, Fix32.Max(minCreep, arrivalCap));
                    }
                }

                Fix32 curFwdSpeed = Fix32.Max(Fix32.Zero, FixVec2.Dot(t.Vel, hullFwd));
                Fix32 rate = desiredSpeed > curFwdSpeed ? Config.TankAccel : Config.TankDecel;
                Fix32 nextSpeed = MoveTowardsFix(curFwdSpeed, desiredSpeed, rate * dt);
                t.Vel = hullFwd * nextSpeed;
            }
            else
            {
                t.HullAngVel = MoveTowardsFix(t.HullAngVel, Fix32.Zero, (effTurnAccel * 3) / 2 * dt);
                t.HullAngle = Fix32.NormalizeAngle(t.HullAngle + t.HullAngVel * dt);
                FixVec2 hullFwd = FixVec2.FromDirAngle(t.HullAngle);
                Fix32 curFwdSpeed = Fix32.Max(Fix32.Zero, FixVec2.Dot(t.Vel, hullFwd));
                Fix32 nextSpeed = MoveTowardsFix(curFwdSpeed, Fix32.Zero, Config.TankDecel * dt);
                t.Vel = hullFwd * nextSpeed;
            }

            FixVec2 stepMove = t.Vel * dt;
            t.Pos = t.Pos + stepMove;
            t.TrackDist = t.TrackDist + stepMove.Length();
        }

        private void StepMoveOrderPathing(int selfId, ref TankState t, Fix32 directSwitchDist, out bool wantsMove, out FixVec2 moveDir, bool allowOrderCompletion = true, Fix32? overrideArrivalRadius = null)
        {
            wantsMove = false;
            moveDir = FixVec2.Zero;

            Fix32 arrRad = overrideArrivalRadius ?? Config.ArrivalRadius;
            Fix32 distToSlot = FixVec2.Distance(t.Pos, t.AssignedGoalPos);
            Fix32 settleRad = t.GroupSettleRadius.Raw > 0 ? t.GroupSettleRadius : Fix32.FromInt(20);
            if (distToSlot <= arrRad)
            {
                if (allowOrderCompletion)
                {
                    t.OrderType = OrderType.None;
                    t.HomePos = t.Pos;
                    t.Arrived = 1;
                }
                return;
            }
            if (allowOrderCompletion && t.OrderType == OrderType.Move && distToSlot <= Fix32.FromMilli(9600) &&
                IsBlockedBySettledAlly(selfId, t.Pos, t.AssignedGoalPos, distToSlot))
            {
                t.OrderType = OrderType.None;
                t.HomePos = t.Pos;
                t.Arrived = 1;
                return;
            }

            // Anti-oscillation settling check using monotonic BestSlotDist near destination
            t.ProgressCheckTicks++;
            if (t.ProgressCheckTicks >= 20)
            {
                Fix32 moved = FixVec2.Distance(t.Pos, t.LastProgressPos);
                bool improvedBest = distToSlot <= t.BestSlotDist - Fix32.Half;
                if (improvedBest)
                {
                    t.BestSlotDist = distToSlot;
                }
                t.LastProgressPos = t.Pos;
                t.ProgressCheckTicks = 0;

                Fix32 distToOrder = FixVec2.Distance(t.Pos, t.OrderTargetPos);
                Fix32 outerLimit = Fix32.Min(settleRad + Fix32.FromInt(12), Fix32.FromInt(58));
                bool coreNear = distToSlot <= Fix32.FromInt(24) || distToOrder <= Fix32.FromInt(24);
                bool midNear = !coreNear && distToOrder <= settleRad && HasSettledAllyNear(selfId, t.Pos, Fix32.FromInt(18));
                bool outerQueue = !coreNear && !midNear && distToOrder <= outerLimit && HasSettledAllyNear(selfId, t.Pos, Fix32.FromInt(18));
                if ((!improvedBest || moved < Fix32.Half) && (coreNear || midNear || outerQueue))
                {
                    t.StuckTicks += 20;
                    int stuckLimit = (Map.HasBuildings && coreNear && wallContactTicks[selfId] > 0) ? 40 : (coreNear ? 60 : (midNear ? 80 : 120));
                    if (allowOrderCompletion && t.StuckTicks >= stuckLimit)
                    {
                        t.OrderType = OrderType.None;
                        t.HomePos = t.Pos;
                        t.Arrived = 1;
                        if (Map.HasBuildings)
                        {
                            t.Vel = FixVec2.Zero;
                            t.HullAngVel = Fix32.Zero;
                        }
                        return;
                    }
                }
                else
                {
                    t.StuckTicks = 0;
                }
            }

            wantsMove = true;
            Fix32 slotDirectDist = Fix32.FromInt(65);
            if ((distToSlot <= slotDirectDist && Map.HasClearWalkLine(t.Pos, t.AssignedGoalPos)) ||
                Map.HasClearWalkLine(t.Pos, t.AssignedGoalPos, avoidForest: true))
            {
                moveDir = (t.AssignedGoalPos - t.Pos).Normalized();
            }
            else
            {
                FixVec2 flowGoal = t.FlowGoalPos.LengthSqRaw() > 0 ? t.FlowGoalPos : t.OrderTargetPos;
                int gx = Map.WorldToCellX(flowGoal.X);
                int gz = Map.WorldToCellZ(flowGoal.Z);
                bool allowWade = t.Kind == UnitKind.Tank && Config.AllowTankWading;
                FlowField ff = FlowFields.GetOrCompute(gx, gz, CurrentTick, allowWade);
                moveDir = ff.SampleDirection(Map, t.Pos);
                if (moveDir.LengthSqRaw() == 0 && !(Map.WorldToCellX(t.Pos.X) == ff.GoalX && Map.WorldToCellZ(t.Pos.Z) == ff.GoalZ))
                    moveDir = FlowFields.GetOrComputeStaticOnly(gx, gz, CurrentTick).SampleDirection(Map, t.Pos);
                if (Map.HasBuildings && distToSlot > arrRad &&
                    (moveDir.LengthSqRaw() == 0 || (FixVec2.Distance(t.Pos, flowGoal) <= Fix32.FromInt(16) && !Map.HasClearWalkLine(t.Pos, t.AssignedGoalPos))))
                {
                    int sgx = Map.WorldToCellX(t.AssignedGoalPos.X);
                    int sgz = Map.WorldToCellZ(t.AssignedGoalPos.Z);
                    FlowField slotFf = FlowFields.GetOrCompute(sgx, sgz, CurrentTick, allowWade);
                    FixVec2 slotDir = slotFf.SampleDirection(Map, t.Pos);
                    if (slotDir.LengthSqRaw() > 0)
                        moveDir = slotDir;
                }
                if (t.HasTacticalAnchor != 0 && t.TacticalRole != 0 && moveDir.LengthSqRaw() > 0)
                {
                    FixVec2 flankSide = t.TacticalRole == 1
                        ? new FixVec2(moveDir.Z, -moveDir.X)
                        : new FixVec2(-moveDir.Z, moveDir.X);
                    FixVec2 biased = (moveDir + flankSide * Fix32.FromMilli(480)).Normalized();
                    FixVec2 probe = t.Pos + biased * Fix32.FromInt(6);
                    if (!Map.IsBlocked(Map.WorldToCellX(probe.X), Map.WorldToCellZ(probe.Z), allowWade))
                        moveDir = biased;
                }
                if (moveDir.LengthSqRaw() == 0)
                    moveDir = (t.AssignedGoalPos - t.Pos).Normalized();
            }
        }

        private void EnforceStandoffFloor(int selfId, FixVec2 enemyPos, Fix32 enemyDist, byte tacticalRole, ref bool wantsMove, ref FixVec2 moveDir)
        {
            if (!wantsMove || enemyDist > Fix32.FromInt(32)) return;
            FixVec2 toEnemy = enemyPos - Tanks[selfId].Pos;
            FixVec2 toEnemyDir = toEnemy.LengthSqRaw() > 0 ? toEnemy.Normalized() : FixVec2.Zero;
            Fix32 inward = FixVec2.Dot(moveDir, toEnemyDir);
            if (inward <= Fix32.FromMilli(150)) return;

            if (enemyDist <= Fix32.FromInt(29))
            {
                wantsMove = false;
                return;
            }

            FixVec2 tangent = ComputeTangentialDir(toEnemyDir, tacticalRole, selfId);
            moveDir = tangent;
        }

        private void ComputeUnqueuedFlankDir(int selfId, FixVec2 pos, FixVec2 enemyPos, Team team, byte tacticalRole, out bool wantsMove, out FixVec2 moveDir)
        {
            FixVec2 toEnemy = enemyPos - pos;
            FixVec2 toEnemyDir = toEnemy.LengthSqRaw() > 0 ? toEnemy.Normalized() : new FixVec2(Fix32.One, Fix32.Zero);
            FixVec2 ccw = new FixVec2(-toEnemyDir.Z, toEnemyDir.X);
            FixVec2 cw = new FixVec2(toEnemyDir.Z, -toEnemyDir.X);

            FixVec2 chosen;
            if (tacticalRole == 1)
                chosen = cw;
            else if (tacticalRole == 2)
                chosen = ccw;
            else
            {
                // Pick the tangential flank direction leading away from the nearest crowding teammate
                FixVec2 crowdOffset = FixVec2.Zero;
                int count = Spatial.QueryRadius(pos, Fix32.FromInt(12), Tanks, queryBuffer, queryBuffer.Length);
                for (int k = 0; k < count; k++)
                {
                    int otherId = queryBuffer[k];
                    if (otherId == selfId || Tanks[otherId].Alive == 0 || Tanks[otherId].Team != team) continue;
                    crowdOffset = crowdOffset + (Tanks[otherId].Pos - pos);
                }
                if (crowdOffset.LengthSqRaw() > 0)
                    chosen = FixVec2.Dot(crowdOffset, ccw) <= Fix32.Zero ? ccw : cw;
                else
                    chosen = (selfId % 2 == 0) ? ccw : cw;
            }

            FixVec2 probeFwd = pos + chosen * Fix32.FromInt(5);
            FixVec2 probeBack = pos - chosen * Fix32.FromInt(5);
            if (!Map.IsBlocked(Map.WorldToCellX(probeFwd.X), Map.WorldToCellZ(probeFwd.Z)))
            {
                wantsMove = true;
                moveDir = chosen;
            }
            else if (!Map.IsBlocked(Map.WorldToCellX(probeBack.X), Map.WorldToCellZ(probeBack.Z)))
            {
                wantsMove = true;
                moveDir = -chosen;
            }
            else
            {
                wantsMove = false;
                moveDir = FixVec2.Zero;
            }
        }

        private static FixVec2 ComputeTangentialDir(FixVec2 toEnemyDir, byte tacticalRole, int selfId)
        {
            FixVec2 ccw = new FixVec2(-toEnemyDir.Z, toEnemyDir.X);
            FixVec2 cw = new FixVec2(toEnemyDir.Z, -toEnemyDir.X);
            if (tacticalRole == 1) return cw;
            if (tacticalRole == 2) return ccw;
            return (selfId % 2 == 0) ? ccw : cw;
        }

        private bool TryFindEnemyClusterNear(Team friendlyTeam, FixVec2 center, Fix32 radius, out FixVec2 anchor)
        {
            long rSq = (long)radius.Raw * radius.Raw;
            Fix32 sumX = Fix32.Zero;
            Fix32 sumZ = Fix32.Zero;
            int count = 0;
            for (int j = 0; j < TankCount; j++)
            {
                if (Tanks[j].Alive == 0 || Tanks[j].Team == friendlyTeam) continue;
                if (FixVec2.DistSqRaw(Tanks[j].Pos, center) <= rSq)
                {
                    sumX = sumX + Tanks[j].Pos.X;
                    sumZ = sumZ + Tanks[j].Pos.Z;
                    count++;
                }
            }
            if (count == 0)
            {
                anchor = center;
                return false;
            }
            anchor = new FixVec2(sumX / count, sumZ / count);
            return true;
        }

        private bool IsAllyTooClose(int selfId, FixVec2 pos, Team team, Fix32 radius)
        {
            int count = Spatial.QueryRadius(pos, radius, Tanks, queryBuffer, queryBuffer.Length);
            for (int k = 0; k < count; k++)
            {
                int otherId = queryBuffer[k];
                if (otherId == selfId) continue;
                ref readonly TankState other = ref Tanks[otherId];
                if (other.Alive != 0 && other.Team == team)
                    return true;
            }
            return false;
        }

        private bool IsQueuedBehindAlly(int selfId, FixVec2 pos, FixVec2 enemyPos, Team team)
        {
            FixVec2 toEnemy = enemyPos - pos;
            Fix32 enemyDist = toEnemy.Length();
            if (enemyDist <= Fix32.FromInt(4)) return false;
            FixVec2 toEnemyDir = toEnemy / enemyDist;
            Fix32 checkR = Fix32.FromInt(16);
            Fix32 coneDot = Fix32.FromMilli(720);
            int count = Spatial.QueryRadius(pos, checkR, Tanks, queryBuffer, queryBuffer.Length);
            for (int k = 0; k < count; k++)
            {
                int otherId = queryBuffer[k];
                if (otherId == selfId) continue;
                ref readonly TankState other = ref Tanks[otherId];
                if (other.Alive == 0 || other.Team != team) continue;
                FixVec2 toAlly = other.Pos - pos;
                Fix32 dAlly = toAlly.Length();
                if (dAlly <= Fix32.Epsilon || dAlly >= enemyDist - Fix32.FromInt(2)) continue;
                if (FixVec2.Dot(toAlly / dAlly, toEnemyDir) > coneDot)
                    return true;
            }
            return false;
        }

        public bool IssueAutoBattleOrders(Team team, out FixVec2 primaryTargetPos)
        {
            primaryTargetPos = FixVec2.Zero;
            var enemies = new List<int>(TankCount);
            var airEnemies = new List<int>(8);
            for (int j = 0; j < TankCount; j++)
            {
                if (Tanks[j].Alive != 0 && Tanks[j].Team != team)
                {
                    if (Tanks[j].Kind == UnitKind.Drone) airEnemies.Add(j);
                    else enemies.Add(j);
                }
            }
            if (enemies.Count == 0 && airEnemies.Count == 0) return false;
            bool airOnly = enemies.Count == 0;
            if (airOnly) enemies.AddRange(airEnemies);

            // Spatial clustering of enemies (merge within 48m; O(N) cell bucketing for large armies)
            var clusterCentroids = new List<FixVec2>(16);
            var clusterReachable = new List<FlowField>(16);
            if (enemies.Count > 128)
            {
                Fix32 cell48 = Fix32.FromInt(48);
                var buckets = new SortedDictionary<long, (Fix32 sx, Fix32 sz, int cnt)>();
                for (int a = 0; a < enemies.Count; a++)
                {
                    FixVec2 p = Tanks[enemies[a]].Pos;
                    int bx = (p.X / cell48).ToIntFloor() + 1024;
                    int bz = (p.Z / cell48).ToIntFloor() + 1024;
                    long key = ((long)bz << 20) | (uint)bx;
                    if (buckets.TryGetValue(key, out var cur))
                        buckets[key] = (cur.sx + p.X, cur.sz + p.Z, cur.cnt + 1);
                    else
                        buckets[key] = (p.X, p.Z, 1);
                }
                foreach (var kv in buckets)
                {
                    FixVec2 cent = new FixVec2(kv.Value.sx / kv.Value.cnt, kv.Value.sz / kv.Value.cnt);
                    clusterCentroids.Add(cent);
                    int cx = Map.WorldToCellX(cent.X);
                    int cz = Map.WorldToCellZ(cent.Z);
                    clusterReachable.Add(FlowFields.GetOrCompute(cx, cz, CurrentTick));
                }
            }
            else
            {
                Fix32 clusterRadSq = Fix32.FromInt(48);
                long mergeSq = (long)clusterRadSq.Raw * clusterRadSq.Raw;
                var assigned = new bool[enemies.Count];

                for (int a = 0; a < enemies.Count; a++)
                {
                    if (assigned[a]) continue;
                    assigned[a] = true;
                    FixVec2 seed = Tanks[enemies[a]].Pos;
                    Fix32 sx = seed.X;
                    Fix32 sz = seed.Z;
                    int cnt = 1;
                    for (int b = a + 1; b < enemies.Count; b++)
                    {
                        if (assigned[b]) continue;
                        if (FixVec2.DistSqRaw(seed, Tanks[enemies[b]].Pos) <= mergeSq)
                        {
                            assigned[b] = true;
                            sx = sx + Tanks[enemies[b]].Pos.X;
                            sz = sz + Tanks[enemies[b]].Pos.Z;
                            cnt++;
                        }
                    }
                    FixVec2 cent = new FixVec2(sx / cnt, sz / cnt);
                    clusterCentroids.Add(cent);
                    int cx = Map.WorldToCellX(cent.X);
                    int cz = Map.WorldToCellZ(cent.Z);
                    clusterReachable.Add(FlowFields.GetOrCompute(cx, cz, CurrentTick));
                }
            }

            var groups = new SortedDictionary<int, List<int>>();
            for (int i = 0; i < TankCount; i++)
            {
                ref readonly TankState t = ref Tanks[i];
                if (t.Alive == 0 || t.Team != team) continue;
                // Tanks and drones cannot engage airborne drones; never send them chasing air-only clusters
                if (airOnly && (t.Kind == UnitKind.Tank || t.Kind == UnitKind.Drone)) continue;

                if (t.OrderType == OrderType.AttackMove &&
                    FindNearestVisibleEnemy(i, t.Pos, t.Team, Config.AttackRange) >= 0)
                {
                    continue;
                }

                int chosenCluster = 0;
                long bestAnySq = long.MaxValue;
                int bestReachCluster = -1;
                long bestReachSq = long.MaxValue;

                for (int c = 0; c < clusterCentroids.Count; c++)
                {
                    long dSq = FixVec2.DistSqRaw(t.Pos, clusterCentroids[c]);
                    if (dSq < bestAnySq)
                    {
                        bestAnySq = dSq;
                        chosenCluster = c;
                    }
                    if (clusterReachable[c].IsReachable(Map, t.Pos) && dSq < bestReachSq)
                    {
                        bestReachSq = dSq;
                        bestReachCluster = c;
                    }
                }
                if (bestReachCluster >= 0)
                    chosenCluster = bestReachCluster;

                FixVec2 targetCenter = clusterCentroids[chosenCluster];
                if (t.OrderType == OrderType.AttackMove &&
                    t.HasTacticalAnchor != 0 &&
                    FixVec2.Distance(t.TacticalAnchor, targetCenter) <= Fix32.FromInt(12) &&
                    t.StuckTicks == 0)
                {
                    continue;
                }

                if (!groups.TryGetValue(chosenCluster, out var list))
                {
                    list = new List<int>(16);
                    groups[chosenCluster] = list;
                }
                list.Add(i);
            }

            if (groups.Count == 0) return false;

            bool first = true;
            foreach (var kv in groups)
            {
                FixVec2 targetPos = clusterCentroids[kv.Key];
                if (first)
                {
                    primaryTargetPos = targetPos;
                    first = false;
                }
                EnqueueCommand(new SimCommand
                {
                    ExecuteTick = CurrentTick + Config.CommandDelayTicks,
                    Type = CommandType.AttackMove,
                    Team = team,
                    TargetPos = targetPos,
                    TargetUnitId = -1,
                    UnitIds = kv.Value.ToArray()
                });
            }
            return true;
        }

        private int FindNearestVisibleEnemy(int selfId, FixVec2 pos, Team selfTeam, Fix32 range)
        {
            UnitKind selfKind = (selfId >= 0 && selfId < TankCount) ? Tanks[selfId].Kind : UnitKind.Tank;
            return Spatial.FindNearestVisibleEnemy(selfId, pos, selfTeam, selfKind, range, Map, Tanks);
        }

        private void FireProjectile(ref TankState shooter, Fix32 aimAngle)
        {
            if (Config.EnableLogisticsState && shooter.Ammo <= 0) return;
            int slot = -1;
            int len = Projectiles.Length;
            int start = TankCount > 128 ? projectileCursor : 0;
            for (int n = 0; n < len; n++)
            {
                int i = (start + n) % len;
                if (Projectiles[i].Active == 0)
                {
                    slot = i;
                    projectileCursor = (i + 1) % len;
                    break;
                }
            }
            if (slot == -1) return;

            FixVec2 dir = FixVec2.FromDirAngle(aimAngle);
            Fix32 muzzleDist = shooter.Kind == UnitKind.Tank ? (Config.TankRadius + Fix32.Half) : Fix32.FromMilli(1100);
            FixVec2 muzzle = shooter.Pos + dir * muzzleDist;
            ProjectileKind pKind = shooter.Kind == UnitKind.Tank
                ? ProjectileKind.TankShell
                : (shooter.Kind == UnitKind.Rifleman ? ProjectileKind.RifleBullet : ProjectileKind.SniperRound);

            Projectiles[slot] = new ProjectileState
            {
                Id = slot,
                Active = 1,
                Team = shooter.Team,
                Kind = pKind,
                OwnerId = shooter.Id,
                Pos = muzzle,
                PrevPos = muzzle,
                OriginPos = muzzle,
                Vel = dir * GetProjectileSpeed(shooter.Kind),
                Damage = GetProjectileDamage(shooter.Kind),
                RemainingTicks = GetProjectileLifeTicks(shooter.Kind)
            };

            if (Config.EnableLogisticsState)
            {
                shooter.Ammo--;
                TotalAmmoFired++;
            }
            if (Config.EnableLogisticsState)
            {
                shooter.Ammo--;
                TotalAmmoFired++;
            }
            shooter.ReloadTicks = GetReloadTicks(shooter.Kind);
            eventBuffer.Add(new SimEvent
            {
                Tick = CurrentTick,
                Type = SimEventType.Fired,
                Team = shooter.Team,
                UnitKind = shooter.Kind,
                OtherUnitKind = UnitKind.Tank,
                UnitId = shooter.Id,
                OtherUnitId = -1,
                Pos = muzzle,
                Angle = aimAngle
            });
        }

        private bool HasSettledAllyNear(int selfId, FixVec2 pos, Fix32 radius)
        {
            int count = Spatial.QueryRadius(pos, radius, Tanks, queryBuffer, QueryCap);
            for (int k = 0; k < count; k++)
            {
                int otherId = queryBuffer[k];
                if (otherId == selfId) continue;
                ref readonly TankState other = ref Tanks[otherId];
                if (other.Alive != 0 && other.Arrived != 0)
                    return true;
            }
            return false;
        }

        private bool IsBlockedBySettledAlly(int selfId, FixVec2 pos, FixVec2 goalPos, Fix32 distToGoal)
        {
            Fix32 checkR = Fix32.FromMilli(10200);
            int count = Spatial.QueryRadius(pos, checkR, Tanks, queryBuffer, QueryCap);
            for (int k = 0; k < count; k++)
            {
                int otherId = queryBuffer[k];
                if (otherId == selfId) continue;
                ref readonly TankState other = ref Tanks[otherId];
                if (other.Alive == 0 || other.Arrived == 0) continue;
                if (FixVec2.Distance(other.Pos, goalPos) < distToGoal)
                    return true;
            }
            return false;
        }

        private void EnforceMaxTickDisplacement()
        {
            Fix32 maxTickStep = Config.TankSpeed * Config.TickDt * 2 + Fix32.FromMilli(200);
            long maxSq = (long)maxTickStep.Raw * maxTickStep.Raw;

            for (int i = 0; i < TankCount; i++)
            {
                if (Tanks[i].Alive == 0) continue;
                Fix32 r = GetUnitRadius(Tanks[i].Kind);
                Fix32 minX = Map.OriginX + r;
                Fix32 maxX = Map.OriginX + Map.CellSize * Map.Width - r;
                Fix32 minZ = Map.OriginZ + r;
                Fix32 maxZ = Map.OriginZ + Map.CellSize * Map.Height - r;

                FixVec2 delta = Tanks[i].Pos - preStepPos[i];
                long dSq = delta.LengthSqRaw();
                if (dSq > maxSq)
                {
                    Tanks[i].Pos = preStepPos[i] + delta.Normalized() * maxTickStep;
                }
                Tanks[i].Pos.X = Fix32.Clamp(Tanks[i].Pos.X, minX, maxX);
                Tanks[i].Pos.Z = Fix32.Clamp(Tanks[i].Pos.Z, minZ, maxZ);
            }
        }

        private void ResolveCollisions()
        {
            Fix32 minDist = Fix32.FromMilli(5850);
            long minDistSq = (long)minDist.Raw * minDist.Raw;
            Fix32 deepDist = Fix32.FromMilli(5350);
            Fix32 wreckMinDist = Fix32.FromMilli(3800);
            long wreckMinDistSq = (long)wreckMinDist.Raw * wreckMinDist.Raw;
            Fix32 queryR = minDist + Fix32.One;

            if (Map.HasBuildings)
            {
                for (int i = 0; i < TankCount; i++)
                {
                    if (wallContactTicks[i] > 0) wallContactTicks[i]--;
                }
            }

            for (int iter = 0; iter < 3; iter++)
            {
                Spatial.Rebuild(Tanks, TankCount);

                for (int i = 0; i < TankCount; i++)
                {
                    if (Tanks[i].Alive == 0 || Tanks[i].Kind == UnitKind.Drone) continue;
                    bool iAirBike = Tanks[i].MountedBikeId >= 0 && Tanks[i].MountedBikeId < BikeCount && Bikes[Tanks[i].MountedBikeId].Airborne != 0;

                    int nCount = Spatial.QueryRadius(Tanks[i].Pos, queryR, Tanks, queryBuffer, QueryCap);
                    for (int k = 0; k < nCount; k++)
                    {
                        int j = queryBuffer[k];
                        if (j == i) continue;
                        if (Tanks[j].Kind == UnitKind.Drone) continue;
                        if (Tanks[j].Alive != 0 && j < i) continue; // handle alive-alive once
                        if (Tanks[j].Alive == 0 && Tanks[j].Kind != UnitKind.Tank) continue;

                        bool jAirBike = Tanks[j].MountedBikeId >= 0 && Tanks[j].MountedBikeId < BikeCount && Bikes[Tanks[j].MountedBikeId].Airborne != 0;
                        if (iAirBike || jAirBike)
                        {
                            bool vsTank = Tanks[i].Kind == UnitKind.Tank || Tanks[j].Kind == UnitKind.Tank;
                            if (!vsTank) continue;
                            Fix32 altClear = iAirBike ? Tanks[i].Altitude : Tanks[j].Altitude;
                            if (altClear >= Fix32.FromMilli(2000)) continue;
                        }

                        bool isWreck = Tanks[j].Alive == 0;
                        bool bothTanks = Tanks[i].Kind == UnitKind.Tank && Tanks[j].Kind == UnitKind.Tank;
                        Fix32 ri = bothTanks
                            ? GetUnitRadius(Tanks[i].Kind)
                            : (Tanks[i].Kind == UnitKind.Tank ? Fix32.FromMilli(2650) : (Tanks[i].MountedBikeId >= 0 ? Fix32.FromMilli(1100) : GetUnitRadius(Tanks[i].Kind)));
                        Fix32 rj = bothTanks
                            ? (isWreck ? Fix32.FromMilli(3800) : GetUnitRadius(Tanks[j].Kind))
                            : (isWreck ? Fix32.FromMilli(3200) : (Tanks[j].Kind == UnitKind.Tank ? Fix32.FromMilli(2650) : (Tanks[j].MountedBikeId >= 0 ? Fix32.FromMilli(1100) : GetUnitRadius(Tanks[j].Kind))));
                        Fix32 pairMinDist = bothTanks
                            ? (isWreck ? wreckMinDist : minDist)
                            : (ri + rj);
                        long pairMinDistSq = (long)pairMinDist.Raw * pairMinDist.Raw;

                        FixVec2 diff = Tanks[i].Pos - Tanks[j].Pos;
                        long dSq = diff.LengthSqRaw();
                        if (dSq >= pairMinDistSq) continue;

                        FixVec2 normal;
                        Fix32 dist;
                        if (dSq == 0)
                        {
                            normal = new FixVec2(Fix32.One, Fix32.Zero);
                            dist = Fix32.Zero;
                        }
                        else
                        {
                            dist = Fix32.FromRaw((int)Fix32.Sqrt64((ulong)dSq));
                            normal = new FixVec2(diff.X / dist, diff.Z / dist);
                        }

                        Fix32 overlap = pairMinDist - dist;
                        if (!bothTanks)
                        {
                            Fix32 stepPush = Fix32.Min(overlap, Fix32.FromMilli(350));
                            if (Tanks[i].Kind != UnitKind.Tank && (isWreck || Tanks[j].Kind == UnitKind.Tank))
                            {
                                Tanks[i].Pos = Tanks[i].Pos + normal * stepPush;
                                Fix32 vn = FixVec2.Dot(Tanks[i].Vel, normal);
                                if (vn < Fix32.Zero) Tanks[i].Vel = Tanks[i].Vel - normal * vn;
                            }
                            else if (Tanks[i].Kind == UnitKind.Tank && Tanks[j].Kind != UnitKind.Tank)
                            {
                                Tanks[j].Pos = Tanks[j].Pos - normal * stepPush;
                                Fix32 vn = FixVec2.Dot(Tanks[j].Vel, -normal);
                                if (vn < Fix32.Zero) Tanks[j].Vel = Tanks[j].Vel + normal * vn;
                            }
                            else
                            {
                                FixVec2 halfInfPush = normal * (stepPush / 2);
                                Tanks[i].Pos = Tanks[i].Pos + halfInfPush;
                                Tanks[j].Pos = Tanks[j].Pos - halfInfPush;
                                Fix32 vni = FixVec2.Dot(Tanks[i].Vel, normal);
                                if (vni < Fix32.Zero) Tanks[i].Vel = Tanks[i].Vel - normal * vni;
                                Fix32 vnj = FixVec2.Dot(Tanks[j].Vel, -normal);
                                if (vnj < Fix32.Zero) Tanks[j].Vel = Tanks[j].Vel + normal * vnj;
                            }
                            continue;
                        }

                        bool isDeepOverlap = dist < deepDist;
                        bool iStopped = Tanks[i].OrderType == OrderType.None && Tanks[i].Vel.LengthSqRaw() == 0;
                        bool jStopped = isWreck || (Tanks[j].OrderType == OrderType.None && Tanks[j].Vel.LengthSqRaw() == 0);
                        if (iStopped && jStopped && overlap <= Fix32.FromMilli(150))
                            continue;

                        bool nearWallI = Map.HasBuildings && wallContactTicks[i] > 0;
                        bool nearWallJ = Map.HasBuildings && wallContactTicks[j] > 0;
                        if (isWreck)
                        {
                            ApplyTrackConstrainedPush(ref Tanks[i], normal * overlap, iStopped, isDeepOverlap, wreckContact: true, nearBuildingWall: nearWallI);
                        }
                        else if (iStopped && !jStopped)
                        {
                            ApplyTrackConstrainedPush(ref Tanks[j], -normal * overlap, false, isDeepOverlap, wreckContact: false, nearBuildingWall: nearWallJ);
                        }
                        else if (!iStopped && jStopped)
                        {
                            ApplyTrackConstrainedPush(ref Tanks[i], normal * overlap, false, isDeepOverlap, wreckContact: false, nearBuildingWall: nearWallI);
                        }
                        else
                        {
                            FixVec2 halfPush = normal * (overlap / 2);
                            ApplyTrackConstrainedPush(ref Tanks[i], halfPush, iStopped, isDeepOverlap, wreckContact: false, nearBuildingWall: nearWallI);
                            ApplyTrackConstrainedPush(ref Tanks[j], -halfPush, jStopped, isDeepOverlap, wreckContact: false, nearBuildingWall: nearWallJ);
                        }
                    }
                }

                for (int i = 0; i < TankCount; i++)
                {
                    if (Tanks[i].Alive == 0 || Tanks[i].Kind == UnitKind.Drone) continue;
                    bool selfStopped = Tanks[i].OrderType == OrderType.None && Tanks[i].Vel.LengthSqRaw() == 0;
                    bool allowWade = Tanks[i].Kind == UnitKind.Tank && Config.AllowTankWading;
                    Fix32 unitRad = Tanks[i].MountedBikeId >= 0 ? Fix32.FromMilli(1100) : GetUnitRadius(Tanks[i].Kind);
                    ResolveMapObstaclePush(ref Tanks[i].Pos, ref Tanks[i].Vel, unitRad, selfStopped, allowWade, out bool hitWall);
                    if (hitWall && Map.HasBuildings)
                        wallContactTicks[i] = 5;
                }
            }
        }

        private static void ApplyTrackConstrainedPush(ref TankState tk, FixVec2 rawPush, bool isStopped, bool isDeepOverlap, bool wreckContact, bool nearBuildingWall = false)
        {
            FixVec2 fwd = FixVec2.FromDirAngle(tk.HullAngle);
            FixVec2 right = new FixVec2(-fwd.Z, fwd.X);
            Fix32 fwdComp = FixVec2.Dot(rawPush, fwd);
            Fix32 latComp = FixVec2.Dot(rawPush, right);

            Fix32 maxFwd = isStopped ? Fix32.FromMilli(120) : Fix32.FromMilli(300);
            fwdComp = Fix32.Clamp(fwdComp, -maxFwd, maxFwd);

            Fix32 resolvedLat = Fix32.Zero;
            if (isDeepOverlap && !nearBuildingWall)
            {
                Fix32 maxLat = isStopped ? Fix32.FromMilli(12) : (wreckContact ? Fix32.FromMilli(32) : Fix32.FromMilli(32));
                resolvedLat = Fix32.Clamp(latComp, -maxLat, maxLat);
            }

            if (!isStopped && !nearBuildingWall && Fix32.Abs(latComp) > Fix32.FromMilli(20))
            {
                // Tiny heading nudge away from grazing/overlap normal so treads steer apart next tick instead of shoving sideways
                Fix32 yawNudge = latComp.Raw > 0 ? Fix32.FromMilli(10) : -Fix32.FromMilli(10);
                tk.HullAngle = Fix32.NormalizeAngle(tk.HullAngle + yawNudge);
            }

            tk.Pos = tk.Pos + fwd * fwdComp + right * resolvedLat;
            if (fwdComp < -Fix32.FromMilli(10))
            {
                Fix32 curFwd = FixVec2.Dot(tk.Vel, fwd);
                if (curFwd > Fix32.Zero)
                    tk.Vel = fwd * (curFwd * Fix32.FromMilli(820));
            }
        }

        private void ResolveMapObstaclePush(ref FixVec2 pos, ref FixVec2 vel, Fix32 radius, bool isStopped, bool allowWading, out bool hitWall)
        {
            hitWall = false;
            // Clamp to map world bounds with radius margin
            Fix32 minX = Map.OriginX + radius;
            Fix32 maxX = Map.OriginX + Map.CellSize * Map.Width - radius;
            Fix32 minZ = Map.OriginZ + radius;
            Fix32 maxZ = Map.OriginZ + Map.CellSize * Map.Height - radius;
            pos.X = Fix32.Clamp(pos.X, minX, maxX);
            pos.Z = Fix32.Clamp(pos.Z, minZ, maxZ);

            int pcx0 = Map.WorldToCellX(pos.X);
            int pcz0 = Map.WorldToCellZ(pos.Z);
            if (Map.IsRawStaticBlocked(pcx0, pcz0, allowWading))
            {
                if (Map.FindNearestWalkableCell(pcx0, pcz0, 8, allowWading, out int wx, out int wz))
                {
                    FixVec2 toWalk = Map.CellCenterWorld(wx, wz) - pos;
                    Fix32 dWalk = toWalk.Length();
                    Fix32 stepOut = Fix32.Min(dWalk, Fix32.FromMilli(900));
                    if (dWalk > Fix32.Epsilon)
                        pos = pos + (toWalk / dWalk) * stepOut;
                }
                pos.X = Fix32.Clamp(pos.X, minX, maxX);
                pos.Z = Fix32.Clamp(pos.Z, minZ, maxZ);
                return;
            }

            int cx0 = Math.Max(0, Map.WorldToCellX(pos.X - radius) - 1);
            int cx1 = Math.Min(Map.Width - 1, Map.WorldToCellX(pos.X + radius) + 1);
            int cz0 = Math.Max(0, Map.WorldToCellZ(pos.Z - radius) - 1);
            int cz1 = Math.Min(Map.Height - 1, Map.WorldToCellZ(pos.Z + radius) + 1);
            long rSq = (long)radius.Raw * radius.Raw;

            Fix32 maxWallPush = Fix32.FromMilli(900);
            FixVec2 bestPush = FixVec2.Zero;
            FixVec2 sumPush = FixVec2.Zero;
            long bestPushSq = 0;

            for (int cz = cz0; cz <= cz1; cz++)
            {
                Fix32 cellMinZ = Map.OriginZ + Map.CellSize * cz;
                Fix32 cellMaxZ = cellMinZ + Map.CellSize;
                for (int cx = cx0; cx <= cx1; cx++)
                {
                    if (!Map.IsRawStaticBlocked(cx, cz, allowWading)) continue;
                    Fix32 cellMinX = Map.OriginX + Map.CellSize * cx;
                    Fix32 cellMaxX = cellMinX + Map.CellSize;

                    Fix32 closestX = Fix32.Clamp(pos.X, cellMinX, cellMaxX);
                    Fix32 closestZ = Fix32.Clamp(pos.Z, cellMinZ, cellMaxZ);
                    Fix32 dx = pos.X - closestX;
                    Fix32 dz = pos.Z - closestZ;
                    long dSq = (long)dx.Raw * dx.Raw + (long)dz.Raw * dz.Raw;

                    if (dSq < rSq)
                    {
                        FixVec2 pushVec;
                        if (dSq > 0)
                        {
                            Fix32 d = Fix32.FromRaw((int)Fix32.Sqrt64((ulong)dSq));
                            Fix32 push = radius - d;
                            pushVec = new FixVec2((dx / d) * push, (dz / d) * push);
                        }
                        else
                        {
                            int pcx = Map.WorldToCellX(pos.X);
                            int pcz = Map.WorldToCellZ(pos.Z);
                            if (Map.FindNearestWalkableCell(pcx, pcz, 8, out int wx, out int wz))
                            {
                                pushVec = (Map.CellCenterWorld(wx, wz) - pos).Normalized() * maxWallPush;
                            }
                            else
                            {
                                FixVec2 away = pos - Map.CellCenterWorld(cx, cz);
                                if (away.LengthSqRaw() == 0) away = new FixVec2(Fix32.One, Fix32.Zero);
                                pushVec = away.Normalized() * maxWallPush;
                            }
                        }

                        sumPush = sumPush + pushVec;
                        long pSq = pushVec.LengthSqRaw();
                        if (pSq > bestPushSq)
                        {
                            bestPushSq = pSq;
                            bestPush = pushVec;
                        }
                    }
                }
            }

            if (bestPushSq > 0)
            {
                Fix32 minWallDeadband = Fix32.FromMilli(80);
                if (isStopped && bestPushSq <= (long)minWallDeadband.Raw * minWallDeadband.Raw)
                    return;

                FixVec2 finalPush = Map.HasBuildings && sumPush.LengthSqRaw() > 0 ? sumPush : bestPush;
                long finalPushSq = finalPush.LengthSqRaw();
                long maxPushSq = (long)maxWallPush.Raw * maxWallPush.Raw;
                if (finalPushSq > maxPushSq)
                    finalPush = finalPush.Normalized() * maxWallPush;
                pos = pos + finalPush;
                pos.X = Fix32.Clamp(pos.X, minX, maxX);
                pos.Z = Fix32.Clamp(pos.Z, minZ, maxZ);
                hitWall = true;

                // Project out inward velocity along wall push normal so units slide cleanly without 20Hz wall-bounce jitter
                if ((Map.HasBuildings || radius != Config.TankRadius) && finalPush.LengthSqRaw() > 0)
                {
                    FixVec2 pushDir = finalPush.Normalized();
                    Fix32 vn = FixVec2.Dot(vel, pushDir);
                    if (vn < Fix32.Zero)
                        vel = vel - pushDir * vn;
                }
            }
        }

        public void ConvertTankToWreck(int tankId, int killerId = -1)
        {
            if (tankId < 0 || tankId >= TankCount) return;
            ref TankState victim = ref Tanks[tankId];
            if (victim.Alive == 0) return;

            victim.Hp = 0;
            victim.Alive = 0;
            victim.Vel = FixVec2.Zero;
            victim.IsFiring = 0;
            victim.OrderType = OrderType.None;
            victim.OrderTargetId = -1;
            victim.LastAttackerId = -1;
            victim.Cover = CoverKind.None;
            victim.IsProne = 0;
            if (victim.Kind != UnitKind.Tank)
            {
                ReleaseBikeReservation(ref victim);
                if (victim.MountedBikeId >= 0) DismountBike(ref victim);
            }

            if (victim.Kind == UnitKind.Tank)
            {
                // Stamp wreck C-space obstacle circle so FlowField routes cleanly around wreck walls
                Fix32 wreckRadius = Fix32.FromMilli(3800);
                Map.SetDynamicBlockedCircle(victim.Pos, wreckRadius, true, deferVersionBump: TankCount >= 128);
            }

            UnitKind killerKind = (killerId >= 0 && killerId < TankCount) ? Tanks[killerId].Kind : UnitKind.Tank;
            eventBuffer.Add(new SimEvent
            {
                Tick = CurrentTick,
                Type = SimEventType.Destroyed,
                Team = victim.Team,
                UnitKind = victim.Kind,
                OtherUnitKind = killerKind,
                UnitId = tankId,
                OtherUnitId = killerId,
                Pos = victim.Pos,
                Angle = victim.HullAngle
            });
        }

        private void UpdateProjectiles()
        {
            Fix32 dt = Config.TickDt;
            Fix32 hitRadiusTank = Config.TankRadius + Fix32.Half;
            long hitRadiusTankSq = (long)hitRadiusTank.Raw * hitRadiusTank.Raw;
            Fix32 hitRadiusInf = Fix32.FromMilli(1150);
            long hitRadiusInfSq = (long)hitRadiusInf.Raw * hitRadiusInf.Raw;
            Fix32 baseQueryR = Config.ProjectileSpeed * dt + hitRadiusTank + Fix32.One;
            Fix32 fastQueryR = Fix32.FromInt(160) * dt + hitRadiusTank + Fix32.FromInt(2);

            for (int i = 0; i < Projectiles.Length; i++)
            {
                ref ProjectileState p = ref Projectiles[i];
                if (p.Active == 0) continue;

                p.PrevPos = p.Pos;
                p.Pos = p.Pos + p.Vel * dt;
                p.RemainingTicks--;

                if (p.Kind == ProjectileKind.DroneBomb)
                {
                    // Exact midpoint free-fall gravity integration: y(t) = y0 + v0*t - 0.5*g*t^2
                    Fix32 oldVy = p.VelY;
                    p.VelY = p.VelY - Fix32.FromMilli(9800) * dt;
                    p.PosY = p.PosY + ((oldVy + p.VelY) / 2) * dt;
                    if (p.PosY <= Fix32.Zero || p.RemainingTicks <= 0)
                    {
                        p.PosY = Fix32.Zero;
                        DetonateSplashAndCrater(in p);
                        p.Active = 0;
                    }
                    continue;
                }

                // Terrain obstacle check along segment (4 sample points)
                bool blockedByTerrain = false;
                for (int s = 1; s <= 4; s++)
                {
                    Fix32 tFrac = Fix32.FromRatio(s, 4);
                    FixVec2 sample = p.PrevPos + (p.Pos - p.PrevPos) * tFrac;
                    int cx = Map.WorldToCellX(sample.X);
                    int cz = Map.WorldToCellZ(sample.Z);
                    if (Map.BlocksSight(cx, cz))
                    {
                        blockedByTerrain = true;
                        p.Pos = sample;
                        break;
                    }
                }

                UnitKind ownerKind = (p.OwnerId >= 0 && p.OwnerId < TankCount) ? Tanks[p.OwnerId].Kind : UnitKind.Tank;
                if (blockedByTerrain)
                {
                    eventBuffer.Add(new SimEvent
                    {
                        Tick = CurrentTick,
                        Type = SimEventType.Hit,
                        Team = p.Team,
                        UnitKind = ownerKind,
                        OtherUnitKind = UnitKind.Tank,
                        UnitId = p.OwnerId,
                        OtherUnitId = -1,
                        Pos = p.Pos,
                        Angle = Fix32.Zero
                    });
                    p.Active = 0;
                    continue;
                }

                // Unit hit check along segment (enemy alive grid only, zero scratch allocation)
                FixVec2 mid = (p.PrevPos + p.Pos) / 2;
                Fix32 qRad = p.Kind == ProjectileKind.TankShell ? baseQueryR : fastQueryR;
                int hitUnit = Spatial.FindFirstSegmentHitEnemy(
                    p.PrevPos, p.Pos, mid, qRad, p.Team, p.Kind, hitRadiusTankSq, hitRadiusInfSq, Tanks);

                if (hitUnit >= 0)
                {
                    ref TankState victim = ref Tanks[hitUnit];
                    if (victim.Kind == UnitKind.Drone)
                    {
                        // Drones are harder to hit the higher and faster they fly (motivates diving low to bomb & climbing to evade)
                        int altM = Math.Max(4, victim.Altitude.Raw >> 16);
                        int spdM = victim.Vel.Length().Raw >> 16;
                        int hitPermille = 760 - altM * 22 - spdM * 16;
                        if (p.Kind == ProjectileKind.SniperRound) hitPermille += 160;
                        if (hitPermille < 120) hitPermille = 120;
                        if (hitPermille > 880) hitPermille = 880;
                        victim.EvadeTicks = 80;
                        if (Rng.NextInt(0, 1000) >= hitPermille)
                        {
                            p.Active = 0;
                            continue;
                        }
                    }
                    else if (victim.Kind != UnitKind.Tank)
                    {
                        Fix32 shotDist = FixVec2.Distance(p.OriginPos, victim.Pos);
                        int hitPermille;
                        if (shotDist <= Fix32.FromInt(6))
                        {
                            hitPermille = 950;
                        }
                        else if (shotDist <= Fix32.FromInt(20))
                        {
                            hitPermille = 950 - ((shotDist - Fix32.FromInt(6)) * 130 / 14).ToIntFloor();
                        }
                        else if (shotDist <= Fix32.FromInt(45))
                        {
                            hitPermille = 820 - ((shotDist - Fix32.FromInt(20)) * 200 / 25).ToIntFloor();
                        }
                        else
                        {
                            int over = (shotDist - Fix32.FromInt(45)).ToIntFloor();
                            hitPermille = 620 - over * 6;
                            if (hitPermille < 420) hitPermille = 420;
                        }
                        if (p.Kind == ProjectileKind.SniperRound && shotDist > Fix32.FromInt(6))
                        {
                            hitPermille += 150;
                            if (hitPermille > 920) hitPermille = 920;
                        }

                        bool coverApplied = false;
                        if (shotDist > Fix32.FromInt(6))
                        {
                            CoverKind dirCover = EvaluateCoverAgainst(hitUnit, in victim, p.OriginPos, out _, out _);
                            if (dirCover == CoverKind.Tank)
                            {
                                hitPermille = (hitPermille * 350) / 1000;
                                coverApplied = true;
                            }
                            else if (dirCover == CoverKind.Crater)
                            {
                                hitPermille = (hitPermille * 320) / 1000;
                                coverApplied = true;
                            }
                            else if (dirCover == CoverKind.Terrain)
                            {
                                hitPermille = (hitPermille * 420) / 1000;
                                coverApplied = true;
                            }
                            else if (victim.IsProne != 0 || victim.Cover == CoverKind.Prone)
                            {
                                hitPermille = (hitPermille * 380) / 1000;
                                coverApplied = true;
                            }
                        }

                        if (Rng.NextInt(0, 1000) >= hitPermille)
                        {
                            if (coverApplied)
                            {
                                eventBuffer.Add(new SimEvent
                                {
                                    Tick = CurrentTick,
                                    Type = SimEventType.CoverBlock,
                                    Team = victim.Team,
                                    UnitKind = ownerKind,
                                    OtherUnitKind = victim.Kind,
                                    UnitId = p.OwnerId,
                                    OtherUnitId = hitUnit,
                                    Pos = victim.Pos,
                                    Angle = Fix32.Zero
                                });
                            }
                            p.Active = 0;
                            continue;
                        }
                    }

                    victim.Hp -= p.Damage;
                    victim.LastAttackerId = p.OwnerId;
                    if (Config.EnableLogisticsState) UpdateUnitMobilityDamage(ref victim);

                    eventBuffer.Add(new SimEvent
                    {
                        Tick = CurrentTick,
                        Type = SimEventType.Hit,
                        Team = p.Team,
                        UnitKind = ownerKind,
                        OtherUnitKind = victim.Kind,
                        UnitId = p.OwnerId,
                        OtherUnitId = hitUnit,
                        Pos = p.Pos,
                        Angle = Fix32.Zero
                    });

                    if (victim.Hp <= 0)
                    {
                        ConvertTankToWreck(hitUnit, p.OwnerId);
                    }

                    p.Active = 0;
                    continue;
                }

                if (p.RemainingTicks <= 0)
                {
                    if (p.IsGroundAttack != 0 && p.CraterRadius.Raw > 0)
                    {
                        DetonateSplashAndCrater(in p);
                    }
                    p.Active = 0;
                }
            }
        }

        private void DetonateSplashAndCrater(in ProjectileState p)
        {
            FixVec2 pos = p.Pos;
            UnitKind ownerKind = (p.OwnerId >= 0 && p.OwnerId < TankCount) ? Tanks[p.OwnerId].Kind : UnitKind.Drone;

            if (p.CraterRadius.Raw > 0)
            {
                AddCrater(pos, p.CraterRadius, p.CraterDepth);
            }

            eventBuffer.Add(new SimEvent
            {
                Tick = CurrentTick,
                Type = SimEventType.Hit,
                Team = p.Team,
                UnitKind = ownerKind,
                OtherUnitKind = UnitKind.Tank,
                UnitId = p.OwnerId,
                OtherUnitId = -1,
                Pos = pos,
                Angle = p.SplashRadius
            });

            if (p.SplashRadius.Raw > 0)
            {
                int nCount = Spatial.QueryRadius(pos, p.SplashRadius, Tanks, queryBuffer, queryBuffer.Length);
                for (int k = 0; k < nCount; k++)
                {
                    int uid = queryBuffer[k];
                    ref TankState victim = ref Tanks[uid];
                    if (victim.Alive == 0 || victim.Kind == UnitKind.Drone) continue;
                    Fix32 d = FixVec2.Distance(pos, victim.Pos);
                    if (d > p.SplashRadius) continue;

                    // Linear radial falloff (min 35% at edge)
                    Fix32 frac = Fix32.One - (d / p.SplashRadius) * Fix32.FromMilli(650);
                    int baseDmg = victim.Kind == UnitKind.Tank
                        ? (p.Kind == ProjectileKind.DroneBomb ? 68 : 26)
                        : p.Damage;
                    int dmg = Math.Max(4, ((baseDmg * frac.Raw) >> 16));

                    // Infantry in Crater or Tank cover take 55% reduced splash damage
                    if (victim.Kind != UnitKind.Tank && (victim.Cover == CoverKind.Crater || victim.Cover == CoverKind.Tank))
                    {
                        dmg = Math.Max(2, (dmg * 450) / 1000);
                    }

                    victim.Hp -= dmg;
                    if (!(victim.Kind == UnitKind.Tank && ownerKind == UnitKind.Drone))
                        victim.LastAttackerId = p.OwnerId;
                    if (Config.EnableLogisticsState) UpdateUnitMobilityDamage(ref victim);
                    if (victim.Hp <= 0)
                    {
                        ConvertTankToWreck(uid, p.OwnerId);
                    }
                }
                AlertGroundUnitsNearImpact(pos, p.SplashRadius + Fix32.FromInt(4));
            }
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

            // Cross product magnitude squared divided by abLenSq
            long cross = apx * abz - apz * abx;
            // Shift carefully to avoid overflow: use decimal-free 128-bit or scaled division
            // Max coordinates ~200m => raw ~1.3e7, cross ~1.7e14. Use BigInteger? No, scale down by 256!
            long cx = cross >> 8;
            long abScaled = abLenSq >> 16;
            if (abScaled <= 0) return apx * apx + apz * apz;
            // (cross / 256)^2 / (abLenSq / 65536) == cross^2 / abLenSq
            long cSq = cx * cx;
            if (cx > 3037000499L || cx < -3037000499L)
            {
                // Fallback for extreme values
                return FixVec2.DistSqRaw(pt, (a + b) / 2);
            }
            return cSq / abScaled;
        }

        private static Fix32 MoveTowardsFix(Fix32 current, Fix32 target, Fix32 maxDelta)
        {
            Fix32 diff = target - current;
            if (Fix32.Abs(diff) <= maxDelta) return target;
            return diff.Raw >= 0 ? current + maxDelta : current - maxDelta;
        }

        private static FixVec2 MoveTowardsVec(FixVec2 current, FixVec2 target, Fix32 maxDelta)
        {
            FixVec2 diff = target - current;
            Fix32 dist = diff.Length();
            if (dist <= maxDelta || dist.Raw == 0) return target;
            return current + (diff / dist) * maxDelta;
        }

        private void CaptureSnapshot(int idx, ref TankSnapshot s)
        {
            ref readonly TankState t = ref Tanks[idx];
            s.Id = t.Id;
            s.Team = t.Team;
            s.Kind = t.Kind;
            s.Alive = t.Alive;
            s.Pos = t.Pos;
            s.HullAngle = t.HullAngle;
            s.TurretAngle = t.TurretAngle;
            s.ForwardSpeed = t.Kind == UnitKind.Tank ? FixVec2.Dot(t.Vel, FixVec2.FromDirAngle(t.HullAngle)) : t.Vel.Length();
            s.Hp = t.Hp;
            s.MaxHp = t.MaxHp;
            s.TrackDist = t.TrackDist;
            s.OrderType = t.OrderType;
            s.AssignedGoalPos = t.AssignedGoalPos;
            s.IsFiring = t.IsFiring;
            s.AimTargetPos = t.AimTargetPos;
            s.Cover = t.Cover;
            s.IsProne = t.IsProne;
            s.MountedBikeId = t.MountedBikeId;
            s.Altitude = t.Altitude;
            s.AccelX = t.AccelX;
            s.AccelZ = t.AccelZ;
            s.ReloadTicks = t.ReloadTicks;
            s.MaxReloadTicks = GetReloadTicks(t.Kind);
            s.IsWading = t.IsWading;
            s.Ammo = t.Ammo;
            s.MaxAmmo = t.MaxAmmo;
            s.FuelMilli = t.FuelMilli;
            s.MaxFuelMilli = t.MaxFuelMilli;
            s.MobilityDamagePct = t.MobilityDamagePct;
        }

        private void StepBikeVerticalPhysics(Fix32 dt)
        {
            if (BikeCount <= 0) return;

            Fix32 g = Fix32.FromInt(15);
            Fix32 launchMinSpeed = Fix32.FromMilli(5200);
            Fix32 launchGap = Fix32.FromMilli(120);
            Fix32 coastDecel = Fix32.FromInt(12);
            Fix32 bikeRad = Fix32.FromMilli(1100);

            for (int bIdx = 0; bIdx < BikeCount; bIdx++)
            {
                ref BikeState b = ref Bikes[bIdx];
                if (b.Active == 0) continue;

                int rid = b.RiderUnitId;
                bool hasLiveRider = rid >= 0 && rid < TankCount && Tanks[rid].Alive != 0 && Tanks[rid].MountedBikeId == bIdx;
                if (hasLiveRider)
                {
                    b.Pos = Tanks[rid].Pos;
                    b.Yaw = Tanks[rid].HullAngle;
                    b.Vel = Tanks[rid].Vel;
                }
                else
                {
                    b.RiderUnitId = -1;
                    if (b.Airborne == 0 && b.Vel.LengthSqRaw() > 0)
                    {
                        b.Vel = MoveTowardsVec(b.Vel, FixVec2.Zero, coastDecel * dt);
                    }
                    if (b.Vel.LengthSqRaw() > 0)
                    {
                        FixVec2 step = b.Vel * dt;
                        b.Pos = b.Pos + step;
                        b.WheelDist += step.Length();
                        if (b.Airborne == 0)
                            ResolveMapObstaclePush(ref b.Pos, ref b.Vel, bikeRad, b.Vel.LengthSqRaw() == 0, false, out _);
                    }
                    b.RollRad = MoveTowardsFix(b.RollRad, Fix32.Zero, Fix32.FromInt(3) * dt);
                }

                if (GroundHeightSampler == null) continue;

                Fix32 groundY = SampleGroundHeight(b.Pos);
                if (b.GroundInit == 0)
                {
                    b.WorldY = groundY;
                    b.VerticalVel = Fix32.Zero;
                    b.Airborne = 0;
                    b.GroundInit = 1;
                }

                Fix32 horizSpd = b.Vel.Length();
                if (b.Airborne == 0)
                {
                    Fix32 ballisticY = b.WorldY + b.VerticalVel * dt - (g * dt * dt) / 2;
                    if (horizSpd >= launchMinSpeed && ballisticY > groundY + launchGap)
                    {
                        b.Airborne = 1;
                        Fix32 launchVy = b.VerticalVel > Fix32.FromMilli(1200)
                            ? (b.VerticalVel * Fix32.FromMilli(1180))
                            : b.VerticalVel;
                        b.WorldY = b.WorldY + launchVy * dt - (g * dt * dt) / 2;
                        b.VerticalVel = launchVy - g * dt;
                        b.RollRad = Fix32.Zero;
                        if (hasLiveRider) Tanks[rid].HullAngVel = Fix32.Zero;
                    }
                    else
                    {
                        Fix32 slopeVy = Fix32.Clamp((groundY - b.WorldY) / dt, -Fix32.FromInt(4), Fix32.FromInt(7));
                        b.VerticalVel = (b.VerticalVel + slopeVy * 2) / 3;
                        b.WorldY = groundY;
                        b.PitchRad = Fix32.Zero;
                    }
                }
                else
                {
                    b.WorldY = b.WorldY + b.VerticalVel * dt;
                    b.VerticalVel = b.VerticalVel - g * dt;
                    b.PitchRad = Fix32.Clamp(
                        Fix32.Atan2(b.VerticalVel, Fix32.Max(Fix32.One, horizSpd)),
                        -Fix32.FromMilli(580),
                        Fix32.FromMilli(580));

                    if (b.WorldY <= groundY)
                    {
                        b.WorldY = groundY;
                        if (b.VerticalVel < -Fix32.FromInt(6))
                        {
                            b.Vel = b.Vel * Fix32.FromMilli(900);
                            if (hasLiveRider) Tanks[rid].Vel = b.Vel;
                        }
                        b.VerticalVel = Fix32.Zero;
                        b.Airborne = 0;
                        b.PitchRad = Fix32.Zero;
                    }
                }

                if (hasLiveRider)
                {
                    Tanks[rid].Altitude = Fix32.Max(Fix32.Zero, b.WorldY - groundY);
                    Tanks[rid].VerticalVel = b.VerticalVel;
                }
            }
        }

        private void StepAntiTwitchMonitor()
        {
            for (int i = 0; i < TankCount; i++)
            {
                if (bypassHoldTicks[i] > 0) bypassHoldTicks[i]--;

                ref TankState t = ref Tanks[i];
                if (t.Alive == 0 || t.Kind == UnitKind.Drone) continue;
                if (t.Kind == UnitKind.Tank && !Map.HasBuildings) continue;
                if (t.MountedBikeId >= 0 && t.MountedBikeId < BikeCount && Bikes[t.MountedBikeId].Airborne != 0)
                {
                    prevStepDelta[i] = t.Pos - preStepPos[i];
                    oscWindowAnchor[i] = t.Pos;
                    oscPathAccum[i] = Fix32.Zero;
                    oscWindowTick[i] = 0;
                    oscReversalCount[i] = 0;
                    continue;
                }

                FixVec2 curDelta = t.Pos - preStepPos[i];
                Fix32 curLen = curDelta.Length();
                oscPathAccum[i] = oscPathAccum[i] + curLen;

                Fix32 prevLen = prevStepDelta[i].Length();
                if (prevLen > Fix32.FromMilli(40) && curLen > Fix32.FromMilli(40))
                {
                    Fix32 revThreshold = -(prevLen * curLen) / 4;
                    if (FixVec2.Dot(prevStepDelta[i], curDelta) < revThreshold)
                    {
                        if (oscReversalCount[i] < 250) oscReversalCount[i]++;
                    }
                }
                prevStepDelta[i] = curDelta;

                oscWindowTick[i]++;
                if (oscWindowTick[i] >= 8)
                {
                    Fix32 netDisp = FixVec2.Distance(t.Pos, oscWindowAnchor[i]);
                    Fix32 distToSlot = FixVec2.Distance(t.Pos, t.AssignedGoalPos);
                    Fix32 distToOrder = FixVec2.Distance(t.Pos, t.OrderTargetPos);
                    bool isOscillating = oscReversalCount[i] >= 2 ||
                        (oscPathAccum[i] > Fix32.FromMilli(900) && (netDisp * 4) < oscPathAccum[i]);
                    bool isPinned = !isOscillating &&
                        t.Kind != UnitKind.Tank &&
                        t.OrderType != OrderType.None &&
                        calmHoldTicks[i] == 0 &&
                        netDisp < Fix32.FromMilli(350) &&
                        distToSlot > Fix32.FromInt(3);

                    if ((isOscillating || isPinned) && t.OrderType != OrderType.None && calmHoldTicks[i] == 0)
                    {
                        if (t.MountedBikeId >= 0)
                        {
                            if (distToSlot <= Fix32.FromInt(12) || distToOrder <= Fix32.FromInt(14))
                            {
                                DismountBike(ref t);
                                t.Vel = FixVec2.Zero;
                                t.HullAngVel = Fix32.Zero;
                                bikeIgnoreCooldown[i] = 60;
                            }
                            else if (isPinned)
                            {
                                FixVec2 toGoal = t.AssignedGoalPos - t.Pos;
                                FixVec2 gDir = toGoal.LengthSqRaw() > 0 ? toGoal.Normalized() : FixVec2.FromDirAngle(t.HullAngle);
                                sbyte bestSide = ChooseClearBypassSide(i, t.Pos, gDir, Fix32.FromMilli(1100));
                                bypassSide[i] = (bypassSide[i] == bestSide) ? (sbyte)(-bypassSide[i]) : bestSide;
                                bypassHoldTicks[i] = 36;
                            }
                            else
                            {
                                bypassSide[i] = bypassSide[i] != 0 ? (sbyte)(-bypassSide[i]) : (sbyte)((i % 2 == 0) ? 1 : -1);
                                bypassHoldTicks[i] = 24;
                                calmHoldTicks[i] = 6;
                                t.Vel = FixVec2.Zero;
                                t.HullAngVel = Fix32.Zero;
                            }
                        }
                        else
                        {
                            if (t.OrderType == OrderType.Move &&
                                (distToSlot <= Fix32.FromInt(16) ||
                                 (distToOrder <= Fix32.FromInt(24) && HasSettledAllyNear(i, t.Pos, Fix32.FromInt(16)))))
                            {
                                t.OrderType = OrderType.None;
                                t.HomePos = t.Pos;
                                t.Arrived = 1;
                                t.Vel = FixVec2.Zero;
                                t.HullAngVel = Fix32.Zero;
                            }
                            else if (isPinned)
                            {
                                FixVec2 toGoal = t.AssignedGoalPos - t.Pos;
                                FixVec2 gDir = toGoal.LengthSqRaw() > 0 ? toGoal.Normalized() : FixVec2.FromDirAngle(t.HullAngle);
                                sbyte bestSide = ChooseClearBypassSide(i, t.Pos, gDir, GetUnitRadius(t.Kind));
                                bypassSide[i] = (bypassSide[i] == bestSide) ? (sbyte)(-bypassSide[i]) : bestSide;
                                bypassHoldTicks[i] = 36;
                            }
                            else
                            {
                                bypassSide[i] = bypassSide[i] != 0 ? (sbyte)(-bypassSide[i]) : (sbyte)((i % 2 == 0) ? 1 : -1);
                                bypassHoldTicks[i] = 24;
                                calmHoldTicks[i] = 6;
                                t.Vel = FixVec2.Zero;
                                t.HullAngVel = Fix32.Zero;
                            }
                        }
                    }

                    oscWindowTick[i] = 0;
                    oscWindowAnchor[i] = t.Pos;
                    oscPathAccum[i] = Fix32.Zero;
                    oscReversalCount[i] = 0;
                }
            }
        }

        private void CaptureBikeSnapshot(int idx, ref BikeSnapshot s)
        {
            ref readonly BikeState b = ref Bikes[idx];
            s.Id = b.Id;
            s.Active = b.Active;
            s.Pos = b.Pos;
            s.Yaw = b.Yaw;
            s.WorldY = b.WorldY;
            s.PitchRad = b.PitchRad;
            s.RollRad = b.RollRad;
            s.Airborne = b.Airborne;
            s.RiderUnitId = b.RiderUnitId;
            s.WheelDist = b.WheelDist;
        }

        private void CaptureProjectileSnapshot(int idx, ref ProjectileSnapshot s)
        {
            ref readonly ProjectileState p = ref Projectiles[idx];
            s.Id = p.Id;
            s.Active = p.Active;
            s.Team = p.Team;
            s.Kind = p.Kind;
            s.Pos = p.Pos;
            s.Vel = p.Vel;
            s.PosY = p.PosY;
        }

        public ulong ComputeStateHash()
        {
            ulong h = 14695981039346656037UL;
            h = Fnv(h, (uint)CurrentTick);
            h = Fnv(h, Rng.State);
            h = Fnv(h, (uint)TankCount);

            for (int i = 0; i < TankCount; i++)
            {
                ref readonly TankState t = ref Tanks[i];
                h = Fnv(h, (uint)t.Id);
                h = Fnv(h, (uint)t.Team);
                h = Fnv(h, t.Alive);
                h = Fnv(h, (uint)t.Pos.X.Raw);
                h = Fnv(h, (uint)t.Pos.Z.Raw);
                h = Fnv(h, (uint)t.Vel.X.Raw);
                h = Fnv(h, (uint)t.Vel.Z.Raw);
                h = Fnv(h, (uint)t.HullAngle.Raw);
                h = Fnv(h, (uint)t.HullAngVel.Raw);
                h = Fnv(h, (uint)t.TurretAngle.Raw);
                h = Fnv(h, (uint)t.Hp);
                h = Fnv(h, (uint)t.ReloadTicks);
                h = Fnv(h, (uint)t.OrderType);
                h = Fnv(h, (uint)t.OrderTargetPos.X.Raw);
                h = Fnv(h, (uint)t.OrderTargetPos.Z.Raw);
                h = Fnv(h, (uint)t.AssignedGoalPos.X.Raw);
                h = Fnv(h, (uint)t.AssignedGoalPos.Z.Raw);
                h = Fnv(h, (uint)t.FlowGoalPos.X.Raw);
                h = Fnv(h, (uint)t.FlowGoalPos.Z.Raw);
                h = Fnv(h, (uint)t.TacticalAnchor.X.Raw);
                h = Fnv(h, (uint)t.TacticalAnchor.Z.Raw);
                h = Fnv(h, t.HasTacticalAnchor);
                h = Fnv(h, t.TacticalRole);
                h = Fnv(h, (uint)t.OrderTargetId);
                h = Fnv(h, (uint)t.LastAttackerId);
                h = Fnv(h, t.Arrived);
                if (t.Kind != UnitKind.Tank)
                {
                    h = Fnv(h, (uint)t.Kind);
                    h = Fnv(h, t.IsFiring);
                    h = Fnv(h, (uint)t.Cover);
                    h = Fnv(h, t.IsProne);
                    h = Fnv(h, (uint)t.MountedBikeId);
                    if (t.SquadId >= 0) h = Fnv(h, (uint)t.SquadId);
                    if (t.Kind == UnitKind.Drone)
                    {
                        h = Fnv(h, (uint)t.Altitude.Raw);
                        h = Fnv(h, (uint)t.VerticalVel.Raw);
                        h = Fnv(h, t.EvadeTicks);
                    }
                }
                else if (t.IsWading != 0)
                {
                    h = Fnv(h, t.IsWading);
                }
            }

            for (int i = 0; i < Projectiles.Length; i++)
            {
                ref readonly ProjectileState p = ref Projectiles[i];
                if (p.Active == 0) continue;
                h = Fnv(h, (uint)p.Id);
                h = Fnv(h, (uint)p.Team);
                h = Fnv(h, (uint)p.OwnerId);
                h = Fnv(h, (uint)p.Pos.X.Raw);
                h = Fnv(h, (uint)p.Pos.Z.Raw);
                h = Fnv(h, (uint)p.Vel.X.Raw);
                h = Fnv(h, (uint)p.Vel.Z.Raw);
                h = Fnv(h, (uint)p.RemainingTicks);
                if (p.Kind != ProjectileKind.TankShell)
                {
                    h = Fnv(h, (uint)p.Kind);
                }
            }

            for (int i = 0; i < Map.DynamicBlocked.Length; i++)
            {
                if (Map.DynamicBlocked[i] != 0)
                    h = Fnv(h, (uint)i);
            }

            if (BikeCount > 0)
            {
                h = Fnv(h, (uint)BikeCount);
                for (int i = 0; i < BikeCount; i++)
                {
                    ref readonly BikeState b = ref Bikes[i];
                    h = Fnv(h, (uint)b.Id);
                    h = Fnv(h, b.Active);
                    h = Fnv(h, (uint)b.Pos.X.Raw);
                    h = Fnv(h, (uint)b.Pos.Z.Raw);
                    h = Fnv(h, (uint)b.Yaw.Raw);
                    h = Fnv(h, (uint)b.RiderUnitId);
                }
            }

            if (CraterCount > 0)
            {
                h = Fnv(h, (uint)CraterCount);
                for (int i = 0; i < CraterCount; i++)
                {
                    h = Fnv(h, (uint)Craters[i].Pos.X.Raw);
                    h = Fnv(h, (uint)Craters[i].Pos.Z.Raw);
                    h = Fnv(h, (uint)Craters[i].Radius.Raw);
                    h = Fnv(h, (uint)Craters[i].Depth.Raw);
                }
            }

            if (Config.EnableOutpostMode)
            {
                h = Fnv(h, (uint)BlueTickets);
                h = Fnv(h, (uint)RedTickets);
                h = Fnv(h, WinnerTeam);
                h = Fnv(h, WinReason);
                h = Fnv(h, (uint)OutpostCount);
                for (int i = 0; i < OutpostCount; i++)
                {
                    ref readonly OutpostState op = ref Outposts[i];
                    h = Fnv(h, (uint)op.Pos.X.Raw);
                    h = Fnv(h, (uint)op.Pos.Z.Raw);
                    h = Fnv(h, op.Owner);
                    h = Fnv(h, (uint)op.CaptureProgress);
                    h = Fnv(h, op.Contested);
                }
            }

            if (Config.EnableLogisticsState)
            {
                h = Fnv(h, (uint)(TotalAmmoFired & 0xFFFFFFFFu));
                h = Fnv(h, (uint)(TotalFuelBurnedMilli & 0xFFFFFFFFu));
                for (int i = 0; i < TankCount; i++)
                {
                    ref readonly TankState t = ref Tanks[i];
                    h = Fnv(h, (uint)t.Ammo);
                    h = Fnv(h, (uint)t.FuelMilli);
                    h = Fnv(h, t.MobilityDamagePct);
                    h = Fnv(h, (uint)t.SupplyCargo);
                }
            }

            return h;
        }

        internal Fix32 ApplyLogisticsSpeedScale(in TankState t, Fix32 baseSpeed)
        {
            if (!Config.EnableLogisticsState) return baseSpeed;
            int scaleMilli = 1000;
            if (t.MaxFuelMilli > 0 && t.FuelMilli <= 0)
                scaleMilli = 250; // Out-of-fuel limp speed
            if (t.MobilityDamagePct > 0)
                scaleMilli = (scaleMilli * (100 - Math.Min(75, (int)t.MobilityDamagePct))) / 100;
            return scaleMilli == 1000 ? baseSpeed : (baseSpeed * Fix32.FromMilli(scaleMilli));
        }

        internal static void UpdateUnitMobilityDamage(ref TankState victim)
        {
            if (victim.Alive == 0 || victim.MaxHp <= 0) return;
            int hpPct = (victim.Hp * 100) / victim.MaxHp;
            byte dmgPct = hpPct < 25 ? (byte)45 : (hpPct < 50 ? (byte)25 : (byte)0);
            if (dmgPct > victim.MobilityDamagePct)
                victim.MobilityDamagePct = dmgPct;
        }

        internal void StepLogisticsFuelTick()
        {
            for (int i = 0; i < TankCount; i++)
            {
                ref TankState t = ref Tanks[i];
                if (t.Alive == 0 || t.MaxFuelMilli <= 0 || t.FuelMilli <= 0) continue;
                int spdMilli = (int)((t.Vel.Length().Raw * 1000L) >> 16);
                int burn = 4 + (spdMilli / 80); // ~4 mL idle, ~116 mL @ 9 m/s per 50ms tick
                if (burn > t.FuelMilli) burn = t.FuelMilli;
                t.FuelMilli -= burn;
                TotalFuelBurnedMilli += burn;
            }
        }

        public void ResupplyUnit(int id, int addAmmo, int addFuelMilli, int repairHp = 0)
        {
            if (id < 0 || id >= TankCount) return;
            ref TankState t = ref Tanks[id];
            if (t.Alive == 0) return;
            if (addAmmo > 0) t.Ammo = Math.Min(t.MaxAmmo, t.Ammo + addAmmo);
            if (addFuelMilli > 0 && t.MaxFuelMilli > 0) t.FuelMilli = Math.Min(t.MaxFuelMilli, t.FuelMilli + addFuelMilli);
            if (repairHp > 0 && t.Hp < t.MaxHp)
            {
                t.Hp = Math.Min(t.MaxHp, t.Hp + repairHp);
                int hpPct = (t.Hp * 100) / Math.Max(1, t.MaxHp);
                t.MobilityDamagePct = hpPct >= 50 ? (byte)0 : (hpPct >= 25 ? (byte)25 : (byte)45);
            }
        }

        public void MarkDynamicBlockedFromWrecks()
        {
            Map.ClearDynamic();
            for (int i = 0; i < TankCount; i++)
            {
                if (Tanks[i].Alive == 0 && Tanks[i].Kind == UnitKind.Tank)
                    Map.SetDynamicBlockedCircle(Tanks[i].Pos, Fix32.FromMilli(3800), true, deferVersionBump: true);
            }
            Map.FlushPendingDynamicVersion();
        }

        public void SyncAllSnapshotsToCurrent()
        {
            for (int i = 0; i < TankCount; i++)
            {
                CaptureSnapshot(i, ref PrevTankSnapshots[i]);
                CaptureSnapshot(i, ref CurrTankSnapshots[i]);
            }
            for (int i = 0; i < BikeCount; i++)
            {
                CaptureBikeSnapshot(i, ref PrevBikeSnapshots[i]);
                CaptureBikeSnapshot(i, ref CurrBikeSnapshots[i]);
            }
            for (int i = 0; i < Projectiles.Length; i++)
            {
                CaptureProjectileSnapshot(i, ref PrevProjectileSnapshots[i]);
                CaptureProjectileSnapshot(i, ref CurrProjectileSnapshots[i]);
            }
            Spatial.Rebuild(Tanks, TankCount);
            LastStateHash = ComputeStateHash();
        }

        private static ulong Fnv(ulong h, uint val)
        {
            h ^= val & 0xFFu;
            h *= 1099511628211UL;
            h ^= (val >> 8) & 0xFFu;
            h *= 1099511628211UL;
            h ^= (val >> 16) & 0xFFu;
            h *= 1099511628211UL;
            h ^= (val >> 24) & 0xFFu;
            h *= 1099511628211UL;
            return h;
        }
    }
}
