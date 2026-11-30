using System;
using System.IO;
using System.IO.Compression;

namespace Dwd.SimCore
{
    /// <summary>
    /// Binary lossless full-state snapshot Save/Load for SimWorld (pure C# 9.0, Deflate-compressed).
    /// Preserves every simulation register, PRNG state, dynamic wreck grid, active projectiles, squads, bikes, craters, outposts, and queued commands.
    /// </summary>
    public sealed partial class SimWorld
    {
        private const uint SnapshotMagic = 0x44575353u; // "DWSS"
        private const int SnapshotVersion = 1;

        public byte[] SaveStateBytes()
        {
            byte[] raw;
            using (var ms = new MemoryStream(16384))
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(SnapshotMagic);
                bw.Write(SnapshotVersion);

                // Config
                bw.Write(Config.TickRate);
                bw.Write(Config.TickDt.Raw);
                bw.Write(Config.CommandDelayTicks);
                bw.Write(Config.TankRadius.Raw);
                bw.Write(Config.TankSpeed.Raw);
                bw.Write(Config.TankAccel.Raw);
                bw.Write(Config.TankDecel.Raw);
                bw.Write(Config.ForestSpeedMultiplier.Raw);
                bw.Write(Config.HullTurnRateRad.Raw);
                bw.Write(Config.HullTurnAccelRad.Raw);
                bw.Write(Config.TurretTurnRateRad.Raw);
                bw.Write(Config.FireConeRad.Raw);
                bw.Write(Config.AttackRange.Raw);
                bw.Write(Config.ReloadTicks);
                bw.Write(Config.ProjectileSpeed.Raw);
                bw.Write(Config.ProjectileLifeTicks);
                bw.Write(Config.ProjectileDamage);
                bw.Write(Config.TankMaxHp);
                bw.Write(Config.AutoRetaliateLeash.Raw);
                bw.Write(Config.GroupSlotSpacing.Raw);
                bw.Write(Config.ArrivalRadius.Raw);
                bw.Write(Config.AllowTankWading);
                bw.Write(Config.EnableParallel);
                bw.Write(Config.EnableOutpostMode);
                bw.Write(Config.EnableLogisticsState);

                // World scalars
                bw.Write(CurrentTick);
                bw.Write(Rng.State);
                bw.Write(nextCommandSeq);
                bw.Write(projectileCursor);
                bw.Write(BlueTickets);
                bw.Write(RedTickets);
                bw.Write(WinnerTeam);
                bw.Write(WinReason);
                bw.Write(TotalAmmoFired);
                bw.Write(TotalFuelBurnedMilli);

                // Map
                byte[] rle = Map.EncodeStaticFlagsRle();
                byte[] hm = Map.EncodeHeightMilli();
                bw.Write(rle.Length);
                if (rle.Length > 0) bw.Write(rle);
                bw.Write(hm.Length);
                if (hm.Length > 0) bw.Write(hm);
                bw.Write(Map.DynamicVersion);
                bw.Write(Map.PendingDynamicVersionBump);
                int dynCount = 0;
                for (int i = 0; i < Map.DynamicBlocked.Length; i++)
                    if (Map.DynamicBlocked[i] != 0) dynCount++;
                bw.Write(dynCount);
                for (int i = 0; i < Map.DynamicBlocked.Length; i++)
                {
                    if (Map.DynamicBlocked[i] != 0)
                    {
                        bw.Write(i);
                        bw.Write(Map.DynamicBlocked[i]);
                    }
                }

                // Tanks & per-unit internal state
                bw.Write(Tanks.Length);
                bw.Write(TankCount);
                for (int i = 0; i < TankCount; i++)
                {
                    ref readonly TankState t = ref Tanks[i];
                    bw.Write(t.Id);
                    bw.Write((byte)t.Team);
                    bw.Write((byte)t.Kind);
                    bw.Write(t.Alive);
                    bw.Write(t.Pos.X.Raw);
                    bw.Write(t.Pos.Z.Raw);
                    bw.Write(t.Vel.X.Raw);
                    bw.Write(t.Vel.Z.Raw);
                    bw.Write(t.HullAngle.Raw);
                    bw.Write(t.HullAngVel.Raw);
                    bw.Write(t.TurretAngle.Raw);
                    bw.Write(t.Hp);
                    bw.Write(t.MaxHp);
                    bw.Write(t.ReloadTicks);
                    bw.Write((byte)t.OrderType);
                    bw.Write(t.OrderTargetPos.X.Raw);
                    bw.Write(t.OrderTargetPos.Z.Raw);
                    bw.Write(t.AssignedGoalPos.X.Raw);
                    bw.Write(t.AssignedGoalPos.Z.Raw);
                    bw.Write(t.FlowGoalPos.X.Raw);
                    bw.Write(t.FlowGoalPos.Z.Raw);
                    bw.Write(t.TacticalAnchor.X.Raw);
                    bw.Write(t.TacticalAnchor.Z.Raw);
                    bw.Write(t.HasTacticalAnchor);
                    bw.Write(t.TacticalRole);
                    bw.Write(t.HomePos.X.Raw);
                    bw.Write(t.HomePos.Z.Raw);
                    bw.Write(t.OrderTargetId);
                    bw.Write(t.LastAttackerId);
                    bw.Write(t.TrackDist.Raw);
                    bw.Write(t.Arrived);
                    bw.Write(t.StuckTicks);
                    bw.Write(t.LastProgressPos.X.Raw);
                    bw.Write(t.LastProgressPos.Z.Raw);
                    bw.Write(t.ProgressCheckTicks);
                    bw.Write(t.GroupSettleRadius.Raw);
                    bw.Write(t.BestSlotDist.Raw);
                    bw.Write(t.IsFiring);
                    bw.Write(t.AimTargetPos.X.Raw);
                    bw.Write(t.AimTargetPos.Z.Raw);
                    bw.Write((byte)t.Cover);
                    bw.Write(t.IsProne);
                    bw.Write(t.MountedBikeId);
                    bw.Write(t.TargetBikeId);
                    bw.Write(t.CoverGoalPos.X.Raw);
                    bw.Write(t.CoverGoalPos.Z.Raw);
                    bw.Write(t.HasCoverGoal);
                    bw.Write(t.CoverEvalCooldown);
                    bw.Write(t.Altitude.Raw);
                    bw.Write(t.VerticalVel.Raw);
                    bw.Write(t.AccelX.Raw);
                    bw.Write(t.AccelZ.Raw);
                    bw.Write(t.EvadeTicks);
                    bw.Write(t.IsWading);
                    bw.Write(t.AoeDisperseTicks);
                    bw.Write(t.AoeDisperseDir.X.Raw);
                    bw.Write(t.AoeDisperseDir.Z.Raw);
                    bw.Write(t.SquadId);
                    bw.Write(t.SquadSlot);
                    bw.Write(t.CachedEnemyId);
                    bw.Write(t.CachedEnemyAge);
                    bw.Write(t.Ammo);
                    bw.Write(t.MaxAmmo);
                    bw.Write(t.FuelMilli);
                    bw.Write(t.MaxFuelMilli);
                    bw.Write(t.MobilityDamagePct);
                    bw.Write(t.SupplyCargo);

                    bw.Write(preStepPos[i].X.Raw);
                    bw.Write(preStepPos[i].Z.Raw);
                    bw.Write(wallContactTicks[i]);
                    bw.Write(prevStepDelta[i].X.Raw);
                    bw.Write(prevStepDelta[i].Z.Raw);
                    bw.Write(oscWindowAnchor[i].X.Raw);
                    bw.Write(oscWindowAnchor[i].Z.Raw);
                    bw.Write(oscPathAccum[i].Raw);
                    bw.Write(oscWindowTick[i]);
                    bw.Write(oscReversalCount[i]);
                    bw.Write(calmHoldTicks[i]);
                    bw.Write(bypassSide[i]);
                    bw.Write(bypassHoldTicks[i]);
                    bw.Write(bikeSeekStuckTicks[i]);
                    bw.Write(bikeIgnoreCooldown[i]);
                }

                // Squads
                bw.Write(SquadCount);
                for (int i = 0; i < SquadCount; i++)
                {
                    ref readonly SquadState sq = ref Squads[i];
                    bw.Write(sq.Id);
                    bw.Write((byte)sq.Team);
                    bw.Write(sq.Active);
                    bw.Write(sq.AliveCount);
                    bw.Write(sq.LeaderId);
                    bw.Write(sq.AnchorPos.X.Raw);
                    bw.Write(sq.AnchorPos.Z.Raw);
                    bw.Write(sq.MoveDir.X.Raw);
                    bw.Write(sq.MoveDir.Z.Raw);
                    bw.Write(sq.WantsMove);
                    bw.Write((byte)sq.OrderType);
                    bw.Write(sq.OrderTargetPos.X.Raw);
                    bw.Write(sq.OrderTargetPos.Z.Raw);
                    bw.Write(sq.AssignedGoalPos.X.Raw);
                    bw.Write(sq.AssignedGoalPos.Z.Raw);
                    bw.Write(sq.FlowGoalPos.X.Raw);
                    bw.Write(sq.FlowGoalPos.Z.Raw);
                    bw.Write(sq.TargetEnemyId);
                    bw.Write(sq.ThreatPos.X.Raw);
                    bw.Write(sq.ThreatPos.Z.Raw);
                    bw.Write(sq.HasThreat);
                    bw.Write(sq.MemberStart);
                    bw.Write(sq.MemberCount);
                }
                bw.Write(squadMemberCount);
                for (int i = 0; i < squadMemberCount; i++) bw.Write(squadMembers[i]);

                // Bikes
                bw.Write(BikeCount);
                for (int i = 0; i < BikeCount; i++)
                {
                    ref readonly BikeState b = ref Bikes[i];
                    bw.Write(b.Id);
                    bw.Write(b.Active);
                    bw.Write(b.Pos.X.Raw);
                    bw.Write(b.Pos.Z.Raw);
                    bw.Write(b.Vel.X.Raw);
                    bw.Write(b.Vel.Z.Raw);
                    bw.Write(b.Yaw.Raw);
                    bw.Write(b.WorldY.Raw);
                    bw.Write(b.VerticalVel.Raw);
                    bw.Write(b.PitchRad.Raw);
                    bw.Write(b.RollRad.Raw);
                    bw.Write(b.Airborne);
                    bw.Write(b.GroundInit);
                    bw.Write(b.RiderUnitId);
                    bw.Write(b.ReservedByUnitId);
                    bw.Write(b.WheelDist.Raw);
                }

                // Active Projectiles
                bw.Write(Projectiles.Length);
                int activeProj = 0;
                for (int i = 0; i < Projectiles.Length; i++)
                    if (Projectiles[i].Active != 0) activeProj++;
                bw.Write(activeProj);
                for (int i = 0; i < Projectiles.Length; i++)
                {
                    ref readonly ProjectileState p = ref Projectiles[i];
                    if (p.Active == 0) continue;
                    bw.Write(i);
                    bw.Write(p.Id);
                    bw.Write(p.Active);
                    bw.Write((byte)p.Team);
                    bw.Write((byte)p.Kind);
                    bw.Write(p.OwnerId);
                    bw.Write(p.Pos.X.Raw);
                    bw.Write(p.Pos.Z.Raw);
                    bw.Write(p.PrevPos.X.Raw);
                    bw.Write(p.PrevPos.Z.Raw);
                    bw.Write(p.OriginPos.X.Raw);
                    bw.Write(p.OriginPos.Z.Raw);
                    bw.Write(p.Vel.X.Raw);
                    bw.Write(p.Vel.Z.Raw);
                    bw.Write(p.Damage);
                    bw.Write(p.RemainingTicks);
                    bw.Write(p.PosY.Raw);
                    bw.Write(p.VelY.Raw);
                    bw.Write(p.SplashRadius.Raw);
                    bw.Write(p.CraterRadius.Raw);
                    bw.Write(p.CraterDepth.Raw);
                    bw.Write(p.IsGroundAttack);
                    bw.Write(p.TargetGroundPos.X.Raw);
                    bw.Write(p.TargetGroundPos.Z.Raw);
                }

                // Craters
                bw.Write(CraterCount);
                for (int i = 0; i < CraterCount; i++)
                {
                    ref readonly SimCrater c = ref Craters[i];
                    bw.Write(c.Id);
                    bw.Write(c.Pos.X.Raw);
                    bw.Write(c.Pos.Z.Raw);
                    bw.Write(c.Radius.Raw);
                    bw.Write(c.Depth.Raw);
                    bw.Write(c.CreatedTick);
                }

                // Outposts
                bw.Write(OutpostCount);
                for (int i = 0; i < OutpostCount; i++)
                {
                    ref readonly OutpostState op = ref Outposts[i];
                    bw.Write(op.Id);
                    bw.Write(op.Pos.X.Raw);
                    bw.Write(op.Pos.Z.Raw);
                    bw.Write(op.CaptureRadius.Raw);
                    bw.Write(op.Owner);
                    bw.Write(op.CaptureProgress);
                    bw.Write(op.Contested);
                }

                // Cover obstacles
                bw.Write(coverObstacles.Count);
                for (int i = 0; i < coverObstacles.Count; i++)
                {
                    bw.Write(coverObstacles[i].Pos.X.Raw);
                    bw.Write(coverObstacles[i].Pos.Z.Raw);
                    bw.Write(coverObstacles[i].Radius.Raw);
                }

                // Command queue
                bw.Write(commandQueue.Count);
                for (int i = 0; i < commandQueue.Count; i++)
                {
                    SimCommand cmd = commandQueue[i];
                    bw.Write(cmd.ExecuteTick);
                    bw.Write(cmd.Seq);
                    bw.Write((byte)cmd.Type);
                    bw.Write((byte)cmd.Team);
                    bw.Write(cmd.TargetPos.X.Raw);
                    bw.Write(cmd.TargetPos.Z.Raw);
                    bw.Write(cmd.TargetUnitId);
                    int cnt = cmd.UnitIds != null ? cmd.UnitIds.Length : 0;
                    bw.Write(cnt);
                    for (int u = 0; u < cnt; u++) bw.Write(cmd.UnitIds[u]);
                }

                bw.Write(LastStateHash);
                bw.Flush();
                raw = ms.ToArray();
            }

            using (var cms = new MemoryStream(raw.Length / 3 + 64))
            {
                using (var ds = new DeflateStream(cms, CompressionLevel.Fastest, leaveOpen: true))
                    ds.Write(raw, 0, raw.Length);
                return cms.ToArray();
            }
        }

        public static SimWorld LoadFromStateBytes(byte[] compressedData, Func<Fix32, Fix32, Fix32> groundHeightSampler = null)
        {
            if (compressedData == null || compressedData.Length == 0)
                throw new ArgumentException("Empty snapshot payload");

            byte[] raw;
            using (var src = new MemoryStream(compressedData))
            using (var ds = new DeflateStream(src, CompressionMode.Decompress))
            using (var dst = new MemoryStream(compressedData.Length * 4))
            {
                ds.CopyTo(dst);
                raw = dst.ToArray();
            }

            using (var ms = new MemoryStream(raw))
            using (var br = new BinaryReader(ms))
            {
                uint magic = br.ReadUInt32();
                int ver = br.ReadInt32();
                if (magic != SnapshotMagic || ver != SnapshotVersion)
                    throw new InvalidDataException($"Invalid SimWorld snapshot header magic=0x{magic:X8} ver={ver}");

                var cfg = new SimConfig
                {
                    TickRate = br.ReadInt32(),
                    TickDt = Fix32.FromRaw(br.ReadInt32()),
                    CommandDelayTicks = br.ReadInt32(),
                    TankRadius = Fix32.FromRaw(br.ReadInt32()),
                    TankSpeed = Fix32.FromRaw(br.ReadInt32()),
                    TankAccel = Fix32.FromRaw(br.ReadInt32()),
                    TankDecel = Fix32.FromRaw(br.ReadInt32()),
                    ForestSpeedMultiplier = Fix32.FromRaw(br.ReadInt32()),
                    HullTurnRateRad = Fix32.FromRaw(br.ReadInt32()),
                    HullTurnAccelRad = Fix32.FromRaw(br.ReadInt32()),
                    TurretTurnRateRad = Fix32.FromRaw(br.ReadInt32()),
                    FireConeRad = Fix32.FromRaw(br.ReadInt32()),
                    AttackRange = Fix32.FromRaw(br.ReadInt32()),
                    ReloadTicks = br.ReadInt32(),
                    ProjectileSpeed = Fix32.FromRaw(br.ReadInt32()),
                    ProjectileLifeTicks = br.ReadInt32(),
                    ProjectileDamage = br.ReadInt32(),
                    TankMaxHp = br.ReadInt32(),
                    AutoRetaliateLeash = Fix32.FromRaw(br.ReadInt32()),
                    GroupSlotSpacing = Fix32.FromRaw(br.ReadInt32()),
                    ArrivalRadius = Fix32.FromRaw(br.ReadInt32()),
                    AllowTankWading = br.ReadBoolean(),
                    EnableParallel = br.ReadBoolean(),
                    EnableOutpostMode = br.ReadBoolean(),
                    EnableLogisticsState = br.ReadBoolean()
                };

                int curTick = br.ReadInt32();
                uint rngState = br.ReadUInt32();
                int nextSeq = br.ReadInt32();
                int projCursor = br.ReadInt32();
                int blueTk = br.ReadInt32();
                int redTk = br.ReadInt32();
                byte winner = br.ReadByte();
                byte winReason = br.ReadByte();
                long totalAmmoFired = br.ReadInt64();
                long totalFuelBurned = br.ReadInt64();

                int rleLen = br.ReadInt32();
                byte[] rle = rleLen > 0 ? br.ReadBytes(rleLen) : Array.Empty<byte>();
                int hmLen = br.ReadInt32();
                byte[] hm = hmLen > 0 ? br.ReadBytes(hmLen) : Array.Empty<byte>();
                SimMapGrid map = SimMapGrid.DecodeStaticFlagsRle(rle);
                if (hm.Length > 0) map.DecodeHeightMilli(hm);
                int dynVer = br.ReadInt32();
                bool dynPending = br.ReadBoolean();
                int dynCount = br.ReadInt32();
                for (int d = 0; d < dynCount; d++)
                {
                    int idx = br.ReadInt32();
                    byte val = br.ReadByte();
                    if (idx >= 0 && idx < map.DynamicBlocked.Length) map.DynamicBlocked[idx] = val;
                }
                map.RestoreDynamicVersion(dynVer, dynPending);

                int tankCap = br.ReadInt32();
                int tankCount = br.ReadInt32();

                // Read projectiles count after reading tanks/squads/bikes? Better: peek or instantiate after reading tankCap, then read projCap!
                // We can read tanks into temp or create world with default maxProjectiles=256 then resize Projectiles array if needed!
                var w = new SimWorld(map, cfg, rngState, maxTanks: tankCap, maxProjectiles: 256);
                w.GroundHeightSampler = groundHeightSampler ?? map.SampleFixedHeight;
                w.CurrentTick = curTick;
                w.Rng.State = rngState;
                w.nextCommandSeq = nextSeq;
                w.projectileCursor = projCursor;
                w.BlueTickets = blueTk;
                w.RedTickets = redTk;
                w.WinnerTeam = winner;
                w.WinReason = winReason;
                w.TotalAmmoFired = totalAmmoFired;
                w.TotalFuelBurnedMilli = totalFuelBurned;
                w.TankCount = tankCount;

                for (int i = 0; i < tankCount; i++)
                {
                    w.Tanks[i] = new TankState
                    {
                        Id = br.ReadInt32(),
                        Team = (Team)br.ReadByte(),
                        Kind = (UnitKind)br.ReadByte(),
                        Alive = br.ReadByte(),
                        Pos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        Vel = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        HullAngle = Fix32.FromRaw(br.ReadInt32()),
                        HullAngVel = Fix32.FromRaw(br.ReadInt32()),
                        TurretAngle = Fix32.FromRaw(br.ReadInt32()),
                        Hp = br.ReadInt32(),
                        MaxHp = br.ReadInt32(),
                        ReloadTicks = br.ReadInt32(),
                        OrderType = (OrderType)br.ReadByte(),
                        OrderTargetPos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        AssignedGoalPos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        FlowGoalPos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        TacticalAnchor = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        HasTacticalAnchor = br.ReadByte(),
                        TacticalRole = br.ReadByte(),
                        HomePos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        OrderTargetId = br.ReadInt32(),
                        LastAttackerId = br.ReadInt32(),
                        TrackDist = Fix32.FromRaw(br.ReadInt32()),
                        Arrived = br.ReadByte(),
                        StuckTicks = br.ReadInt32(),
                        LastProgressPos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        ProgressCheckTicks = br.ReadInt32(),
                        GroupSettleRadius = Fix32.FromRaw(br.ReadInt32()),
                        BestSlotDist = Fix32.FromRaw(br.ReadInt32()),
                        IsFiring = br.ReadByte(),
                        AimTargetPos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        Cover = (CoverKind)br.ReadByte(),
                        IsProne = br.ReadByte(),
                        MountedBikeId = br.ReadInt32(),
                        TargetBikeId = br.ReadInt32(),
                        CoverGoalPos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        HasCoverGoal = br.ReadByte(),
                        CoverEvalCooldown = br.ReadInt32(),
                        Altitude = Fix32.FromRaw(br.ReadInt32()),
                        VerticalVel = Fix32.FromRaw(br.ReadInt32()),
                        AccelX = Fix32.FromRaw(br.ReadInt32()),
                        AccelZ = Fix32.FromRaw(br.ReadInt32()),
                        EvadeTicks = br.ReadByte(),
                        IsWading = br.ReadByte(),
                        AoeDisperseTicks = br.ReadByte(),
                        AoeDisperseDir = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        SquadId = br.ReadInt32(),
                        SquadSlot = br.ReadByte(),
                        CachedEnemyId = br.ReadInt32(),
                        CachedEnemyAge = br.ReadByte(),
                        Ammo = br.ReadInt32(),
                        MaxAmmo = br.ReadInt32(),
                        FuelMilli = br.ReadInt32(),
                        MaxFuelMilli = br.ReadInt32(),
                        MobilityDamagePct = br.ReadByte(),
                        SupplyCargo = br.ReadInt32()
                    };

                    w.preStepPos[i] = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32()));
                    w.wallContactTicks[i] = br.ReadByte();
                    w.prevStepDelta[i] = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32()));
                    w.oscWindowAnchor[i] = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32()));
                    w.oscPathAccum[i] = Fix32.FromRaw(br.ReadInt32());
                    w.oscWindowTick[i] = br.ReadByte();
                    w.oscReversalCount[i] = br.ReadByte();
                    w.calmHoldTicks[i] = br.ReadByte();
                    w.bypassSide[i] = br.ReadSByte();
                    w.bypassHoldTicks[i] = br.ReadByte();
                    w.bikeSeekStuckTicks[i] = br.ReadByte();
                    w.bikeIgnoreCooldown[i] = br.ReadByte();
                }

                // Squads
                int sqCount = br.ReadInt32();
                w.SquadCount = sqCount;
                w.Squads = sqCount > 0 ? new SquadState[Math.Max(64, sqCount)] : Array.Empty<SquadState>();
                for (int i = 0; i < sqCount; i++)
                {
                    w.Squads[i] = new SquadState
                    {
                        Id = br.ReadInt32(),
                        Team = (Team)br.ReadByte(),
                        Active = br.ReadByte(),
                        AliveCount = br.ReadInt32(),
                        LeaderId = br.ReadInt32(),
                        AnchorPos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        MoveDir = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        WantsMove = br.ReadByte(),
                        OrderType = (OrderType)br.ReadByte(),
                        OrderTargetPos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        AssignedGoalPos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        FlowGoalPos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        TargetEnemyId = br.ReadInt32(),
                        ThreatPos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        HasThreat = br.ReadByte(),
                        MemberStart = br.ReadInt32(),
                        MemberCount = br.ReadInt32()
                    };
                }
                int memCount = br.ReadInt32();
                w.squadMemberCount = memCount;
                w.squadMembers = memCount > 0 ? new int[Math.Max(256, memCount)] : Array.Empty<int>();
                for (int i = 0; i < memCount; i++) w.squadMembers[i] = br.ReadInt32();

                // Bikes
                w.BikeCount = br.ReadInt32();
                for (int i = 0; i < w.BikeCount; i++)
                {
                    w.Bikes[i] = new BikeState
                    {
                        Id = br.ReadInt32(),
                        Active = br.ReadByte(),
                        Pos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        Vel = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        Yaw = Fix32.FromRaw(br.ReadInt32()),
                        WorldY = Fix32.FromRaw(br.ReadInt32()),
                        VerticalVel = Fix32.FromRaw(br.ReadInt32()),
                        PitchRad = Fix32.FromRaw(br.ReadInt32()),
                        RollRad = Fix32.FromRaw(br.ReadInt32()),
                        Airborne = br.ReadByte(),
                        GroundInit = br.ReadByte(),
                        RiderUnitId = br.ReadInt32(),
                        ReservedByUnitId = br.ReadInt32(),
                        WheelDist = Fix32.FromRaw(br.ReadInt32())
                    };
                }

                // Projectiles
                int projCap = br.ReadInt32();
                if (projCap != w.Projectiles.Length)
                {
                    w.Projectiles = new ProjectileState[projCap];
                    w.PrevProjectileSnapshots = new ProjectileSnapshot[projCap];
                    w.CurrProjectileSnapshots = new ProjectileSnapshot[projCap];
                    for (int p = 0; p < projCap; p++) w.Projectiles[p].Id = p;
                }
                int activeProj = br.ReadInt32();
                for (int k = 0; k < activeProj; k++)
                {
                    int slot = br.ReadInt32();
                    w.Projectiles[slot] = new ProjectileState
                    {
                        Id = br.ReadInt32(),
                        Active = br.ReadByte(),
                        Team = (Team)br.ReadByte(),
                        Kind = (ProjectileKind)br.ReadByte(),
                        OwnerId = br.ReadInt32(),
                        Pos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        PrevPos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        OriginPos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        Vel = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        Damage = br.ReadInt32(),
                        RemainingTicks = br.ReadInt32(),
                        PosY = Fix32.FromRaw(br.ReadInt32()),
                        VelY = Fix32.FromRaw(br.ReadInt32()),
                        SplashRadius = Fix32.FromRaw(br.ReadInt32()),
                        CraterRadius = Fix32.FromRaw(br.ReadInt32()),
                        CraterDepth = Fix32.FromRaw(br.ReadInt32()),
                        IsGroundAttack = br.ReadByte(),
                        TargetGroundPos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32()))
                    };
                }

                // Craters
                w.CraterCount = br.ReadInt32();
                for (int i = 0; i < w.CraterCount; i++)
                {
                    w.Craters[i] = new SimCrater
                    {
                        Id = br.ReadInt32(),
                        Pos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        Radius = Fix32.FromRaw(br.ReadInt32()),
                        Depth = Fix32.FromRaw(br.ReadInt32()),
                        CreatedTick = br.ReadInt32()
                    };
                }

                // Outposts
                w.OutpostCount = br.ReadInt32();
                for (int i = 0; i < w.OutpostCount; i++)
                {
                    w.Outposts[i] = new OutpostState
                    {
                        Id = br.ReadInt32(),
                        Pos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        CaptureRadius = Fix32.FromRaw(br.ReadInt32()),
                        Owner = br.ReadByte(),
                        CaptureProgress = br.ReadInt32(),
                        Contested = br.ReadByte()
                    };
                }

                // Cover obstacles
                int covCount = br.ReadInt32();
                w.coverObstacles.Clear();
                for (int i = 0; i < covCount; i++)
                {
                    w.coverObstacles.Add(new CoverObstacle
                    {
                        Pos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        Radius = Fix32.FromRaw(br.ReadInt32())
                    });
                }

                // Queued commands
                int cmdCount = br.ReadInt32();
                w.commandQueue.Clear();
                for (int i = 0; i < cmdCount; i++)
                {
                    var cmd = new SimCommand
                    {
                        ExecuteTick = br.ReadInt32(),
                        Seq = br.ReadInt32(),
                        Type = (CommandType)br.ReadByte(),
                        Team = (Team)br.ReadByte(),
                        TargetPos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        TargetUnitId = br.ReadInt32()
                    };
                    int cnt = br.ReadInt32();
                    if (cnt > 0)
                    {
                        cmd.UnitIds = new int[cnt];
                        for (int u = 0; u < cnt; u++) cmd.UnitIds[u] = br.ReadInt32();
                    }
                    else cmd.UnitIds = Array.Empty<int>();
                    w.commandQueue.Add(cmd);
                }

                ulong savedHash = br.ReadUInt64();
                w.SyncAllSnapshotsToCurrent();
                if (w.LastStateHash != savedHash)
                    throw new InvalidDataException($"Snapshot hash mismatch after restore: expected=0x{savedHash:X16} actual=0x{w.LastStateHash:X16}");

                return w;
            }
        }

        internal void ClearTransientProjectilesForHandoff()
        {
            for (int i = 0; i < Projectiles.Length; i++)
            {
                Projectiles[i].Active = 0;
                Projectiles[i].RemainingTicks = 0;
            }
            commandQueue.Clear();
        }

        internal void SetTickForHandoff(int globalTick)
        {
            CurrentTick = globalTick;
        }

        internal void RestoreLogisticsTotalsForHandoff(long totalAmmoFired, long totalFuelBurnedMilli)
        {
            TotalAmmoFired = totalAmmoFired;
            TotalFuelBurnedMilli = totalFuelBurnedMilli;
        }

        internal void SetOutpostMatchState(OutpostState[] outposts, int count, int blueTickets, int redTickets, byte winnerTeam, byte winReason)
        {
            OutpostCount = Math.Min(count, MaxOutposts);
            for (int i = 0; i < OutpostCount; i++)
                Outposts[i] = outposts[i];
            BlueTickets = blueTickets;
            RedTickets = redTickets;
            WinnerTeam = winnerTeam;
            WinReason = winReason;
        }

        internal void RefreshSquadsAndOrdersAfterHandoff()
        {
            for (int s = 0; s < SquadCount; s++)
            {
                ref SquadState sq = ref Squads[s];
                int aliveCnt = 0;
                int leader = -1;
                FixVec2 anchor = sq.AnchorPos;
                OrderType ot = OrderType.None;
                FixVec2 oPos = sq.OrderTargetPos;
                int oTid = -1;

                for (int k = 0; k < sq.MemberCount; k++)
                {
                    int uid = squadMembers[sq.MemberStart + k];
                    if (uid < 0 || uid >= TankCount) continue;
                    ref readonly TankState m = ref Tanks[uid];
                    if (m.Alive == 0) continue;
                    if (leader < 0)
                    {
                        leader = uid;
                        anchor = m.Pos;
                        ot = m.OrderType;
                        oPos = m.OrderTargetPos;
                        oTid = m.OrderTargetId;
                    }
                    aliveCnt++;
                }

                sq.AliveCount = aliveCnt;
                sq.Active = aliveCnt > 0 ? (byte)1 : (byte)0;
                sq.LeaderId = leader;
                sq.AnchorPos = anchor;
                sq.OrderType = ot;
                sq.OrderTargetPos = oPos;
                sq.AssignedGoalPos = oPos;
                sq.FlowGoalPos = oPos;
                sq.TargetEnemyId = oTid;
                sq.WantsMove = (ot == OrderType.Move || ot == OrderType.AttackMove) ? (byte)1 : (byte)0;
            }

            // Re-flush active Move / AttackMove / AttackUnit groups via immediate command queue at CurrentTick so FlowFields/slots refresh cleanly
            var groups = new System.Collections.Generic.Dictionary<(byte team, byte orderType, int tx, int tz, int tid), System.Collections.Generic.List<int>>();
            for (int i = 0; i < TankCount; i++)
            {
                ref readonly TankState t = ref Tanks[i];
                if (t.Alive == 0) continue;
                if (t.OrderType != OrderType.Move && t.OrderType != OrderType.AttackMove && t.OrderType != OrderType.AttackUnit) continue;
                var key = ((byte)t.Team, (byte)t.OrderType, t.OrderTargetPos.X.Raw, t.OrderTargetPos.Z.Raw, t.OrderTargetId);
                if (!groups.TryGetValue(key, out var list))
                {
                    list = new System.Collections.Generic.List<int>(16);
                    groups[key] = list;
                }
                list.Add(i);
            }

            foreach (var kv in groups)
            {
                CommandType ct = kv.Key.orderType == (byte)OrderType.Move ? CommandType.Move
                    : (kv.Key.orderType == (byte)OrderType.AttackUnit ? CommandType.AttackUnit : CommandType.AttackMove);
                EnqueueCommand(new SimCommand
                {
                    ExecuteTick = CurrentTick,
                    Type = ct,
                    Team = (Team)kv.Key.team,
                    TargetPos = new FixVec2(Fix32.FromRaw(kv.Key.tx), Fix32.FromRaw(kv.Key.tz)),
                    TargetUnitId = kv.Key.tid,
                    UnitIds = kv.Value.ToArray()
                });
            }
        }
    }
}
