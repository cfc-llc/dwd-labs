using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Dwd.SimCore
{
    public sealed partial class SimWorld
    {
        public SquadState[] Squads { get; private set; } = Array.Empty<SquadState>();
        public int SquadCount { get; private set; }
        private int[] squadMembers = Array.Empty<int>();
        private int squadMemberCount;

        // Pre-allocated double buffers for deterministic read-only workers + sequential commit (1T == MT bit-exact)
        private TankState[] nextTanks;
        private byte[] fireKinds;
        private Fix32[] fireAimAngles;
        private FixVec2[] fireGroundTargets;
        private int[] fireTargetIds;
        private byte[] nextCalmHold;
        private sbyte[] nextBypassSide;
        private byte[] nextBypassHold;
        private FixVec2[] nextPos;
        private FixVec2[] nextVel;
        private Fix32[] nextHullAngle;
        private byte[] nextWallContact;
        private readonly long[] prewarmKeys = new long[48];

        private const int ChunkSize = 64;

        private static readonly FixVec2[] SquadSlotOffsets =
        {
            new FixVec2(Fix32.FromMilli(-3300), Fix32.FromMilli(-1100)),
            new FixVec2(Fix32.FromMilli(-1100), Fix32.FromMilli(-1100)),
            new FixVec2(Fix32.FromMilli( 1100), Fix32.FromMilli(-1100)),
            new FixVec2(Fix32.FromMilli( 3300), Fix32.FromMilli(-1100)),
            new FixVec2(Fix32.FromMilli(-3300), Fix32.FromMilli( 1100)),
            new FixVec2(Fix32.FromMilli(-1100), Fix32.FromMilli( 1100)),
            new FixVec2(Fix32.FromMilli( 1100), Fix32.FromMilli( 1100)),
            new FixVec2(Fix32.FromMilli( 3300), Fix32.FromMilli( 1100)),
        };

        private void EnsureMassBuffers(int cap)
        {
            if (nextTanks != null && nextTanks.Length >= cap) return;
            int alloc = Math.Max(cap, Tanks.Length);
            nextTanks = new TankState[alloc];
            fireKinds = new byte[alloc];
            fireAimAngles = new Fix32[alloc];
            fireGroundTargets = new FixVec2[alloc];
            fireTargetIds = new int[alloc];
            nextCalmHold = new byte[alloc];
            nextBypassSide = new sbyte[alloc];
            nextBypassHold = new byte[alloc];
            nextPos = new FixVec2[alloc];
            nextVel = new FixVec2[alloc];
            nextHullAngle = new Fix32[alloc];
            nextWallContact = new byte[alloc];
        }

        public int FormInfantrySquads(int maxSquadSize = 8)
        {
            if (maxSquadSize <= 1) return 0;
            if (maxSquadSize > 8) maxSquadSize = 8;

            var ungrouped = new List<(long key, int id)>(TankCount);
            Fix32 cell16 = Fix32.FromInt(16);
            for (int i = 0; i < TankCount; i++)
            {
                ref readonly TankState t = ref Tanks[i];
                if (t.Alive == 0 || t.Kind == UnitKind.Tank || t.Kind == UnitKind.Drone || t.SquadId >= 0) continue;
                int bx = ((t.Pos.X - Map.OriginX) / cell16).ToIntFloor();
                int bz = ((t.Pos.Z - Map.OriginZ) / cell16).ToIntFloor();
                if (bx < 0) bx = 0;
                if (bz < 0) bz = 0;
                long key = ((long)t.Team << 40) | ((long)bz << 20) | (uint)bx;
                ungrouped.Add((key, i));
            }
            if (ungrouped.Count == 0) return 0;

            ungrouped.Sort((a, b) =>
            {
                int cmp = a.key.CompareTo(b.key);
                return cmp != 0 ? cmp : a.id.CompareTo(b.id);
            });

            int maxNewSquads = ungrouped.Count;
            if (Squads.Length < SquadCount + maxNewSquads)
            {
                var ns = new SquadState[Math.Max(SquadCount + maxNewSquads, Math.Max(64, Squads.Length * 2))];
                if (SquadCount > 0) Array.Copy(Squads, ns, SquadCount);
                Squads = ns;
            }
            if (squadMembers.Length < squadMemberCount + ungrouped.Count)
            {
                var nm = new int[Math.Max(squadMemberCount + ungrouped.Count, Math.Max(256, squadMembers.Length * 2))];
                if (squadMemberCount > 0) Array.Copy(squadMembers, nm, squadMemberCount);
                squadMembers = nm;
            }

            int created = 0;
            int idx = 0;
            while (idx < ungrouped.Count)
            {
                Team team = Tanks[ungrouped[idx].id].Team;
                FixVec2 seedPos = Tanks[ungrouped[idx].id].Pos;
                int startMem = squadMemberCount;
                int count = 0;
                int squadId = SquadCount++;

                long maxSpreadSq = (long)Fix32.FromInt(30).Raw * Fix32.FromInt(30).Raw;
                while (idx < ungrouped.Count && count < maxSquadSize)
                {
                    int uid = ungrouped[idx].id;
                    if (Tanks[uid].Team != team) break;
                    if (count > 0 && FixVec2.DistSqRaw(seedPos, Tanks[uid].Pos) > maxSpreadSq) break;
                    Tanks[uid].SquadId = squadId;
                    Tanks[uid].SquadSlot = (byte)count;
                    squadMembers[squadMemberCount++] = uid;
                    count++;
                    idx++;
                }

                ref readonly TankState leader = ref Tanks[squadMembers[startMem]];
                Squads[squadId] = new SquadState
                {
                    Id = squadId,
                    Team = team,
                    Active = 1,
                    AliveCount = count,
                    LeaderId = leader.Id,
                    AnchorPos = leader.Pos,
                    MoveDir = FixVec2.Zero,
                    WantsMove = 0,
                    OrderType = leader.OrderType,
                    OrderTargetPos = leader.OrderTargetPos,
                    AssignedGoalPos = leader.AssignedGoalPos,
                    FlowGoalPos = leader.FlowGoalPos,
                    TargetEnemyId = -1,
                    ThreatPos = FixVec2.Zero,
                    HasThreat = 0,
                    MemberStart = startMem,
                    MemberCount = count
                };
                created++;
            }

            for (int i = 0; i < TankCount; i++)
                CaptureSnapshot(i, ref CurrTankSnapshots[i]);
            LastStateHash = ComputeStateHash();
            return created;
        }

        public int SpawnInfantrySquad(UnitKind kind, Team team, FixVec2 center, Fix32 facingRad, int count = 8)
        {
            if (count <= 0) return -1;
            if (count > 8) count = 8;
            if (Squads.Length <= SquadCount)
            {
                var ns = new SquadState[Math.Max(SquadCount + 16, Math.Max(64, Squads.Length * 2))];
                if (SquadCount > 0) Array.Copy(Squads, ns, SquadCount);
                Squads = ns;
            }
            if (squadMembers.Length < squadMemberCount + count)
            {
                var nm = new int[Math.Max(squadMemberCount + count, Math.Max(256, squadMembers.Length * 2))];
                if (squadMemberCount > 0) Array.Copy(squadMembers, nm, squadMemberCount);
                squadMembers = nm;
            }

            int squadId = SquadCount++;
            int startMem = squadMemberCount;
            FixVec2 fwd = FixVec2.FromDirAngle(facingRad);
            FixVec2 right = new FixVec2(fwd.Z, -fwd.X);

            for (int k = 0; k < count; k++)
            {
                FixVec2 off = SquadSlotOffsets[k];
                FixVec2 p = center + right * off.X + fwd * off.Z;
                int uid = SpawnUnit(kind, team, p, facingRad);
                Tanks[uid].SquadId = squadId;
                Tanks[uid].SquadSlot = (byte)k;
                squadMembers[squadMemberCount++] = uid;
            }

            ref readonly TankState leader = ref Tanks[squadMembers[startMem]];
            Squads[squadId] = new SquadState
            {
                Id = squadId,
                Team = team,
                Active = 1,
                AliveCount = count,
                LeaderId = leader.Id,
                AnchorPos = center,
                MoveDir = FixVec2.Zero,
                WantsMove = 0,
                OrderType = OrderType.None,
                OrderTargetPos = center,
                AssignedGoalPos = center,
                FlowGoalPos = center,
                TargetEnemyId = -1,
                ThreatPos = FixVec2.Zero,
                HasThreat = 0,
                MemberStart = startMem,
                MemberCount = count
            };
            LastStateHash = ComputeStateHash();
            return squadId;
        }

        private void StepMassScale()
        {
            EnsureMassBuffers(TankCount);
            if ((CurrentTick % 40) == 0)
                Map.FlushPendingDynamicVersion();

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

            // Pre-warm all unique FlowField destinations on main thread so parallel workers only read cache
            PrewarmFlowFieldsForMassTick();

            if (SquadCount > 0)
                UpdateSquadBrains();

            // Phase A: Read-only deterministic unit computation (1T or Parallel.For)
            bool useParUnits = Config.EnableParallel && TankCount >= 128;
            int unitChunks = (TankCount + ChunkSize - 1) / ChunkSize;
            Fix32 dt = Config.TickDt;
            Fix32 turretMaxTurn = Config.TurretTurnRateRad * dt;
            Fix32 directSwitchDist = Fix32.FromInt(14);
            Fix32 forestTurnScale = Fix32.FromMilli(800);

            if (useParUnits)
            {
                Parallel.For(0, unitChunks, chunkIdx =>
                {
                    int start = chunkIdx * ChunkSize;
                    int end = Math.Min(TankCount, start + ChunkSize);
                    for (int i = start; i < end; i++)
                        ComputeMassUnit(i, dt, turretMaxTurn, directSwitchDist, forestTurnScale);
                });
            }
            else
            {
                for (int i = 0; i < TankCount; i++)
                    ComputeMassUnit(i, dt, turretMaxTurn, directSwitchDist, forestTurnScale);
            }

            // Phase B: Sequential deterministic commit (state copy + fire intent + rare drones/bikes)
            for (int i = 0; i < TankCount; i++)
            {
                byte fk = fireKinds[i];
                if (fk == 255)
                {
                    ref TankState dtUnit = ref Tanks[i];
                    if (dtUnit.Alive == 0) continue;
                    if (dtUnit.ReloadTicks > 0) dtUnit.ReloadTicks--;
                    if (dtUnit.EvadeTicks > 0) dtUnit.EvadeTicks--;
                    if (dtUnit.AoeDisperseTicks > 0) dtUnit.AoeDisperseTicks--;
                    if (dtUnit.Kind == UnitKind.Drone) UpdateDroneUnit(i, ref dtUnit, dt);
                    else UpdateInfantryUnit(i, ref dtUnit, dt, directSwitchDist);
                    continue;
                }

                Tanks[i] = nextTanks[i];
                calmHoldTicks[i] = nextCalmHold[i];
                bypassSide[i] = nextBypassSide[i];
                bypassHoldTicks[i] = nextBypassHold[i];

                if (fk == 1)
                {
                    FireProjectile(ref Tanks[i], fireAimAngles[i]);
                    int ftid = fireTargetIds[i];
                    if (ftid >= 0 && ftid < TankCount && Tanks[ftid].Kind == UnitKind.Drone)
                        Tanks[ftid].EvadeTicks = 80;
                }
                else if (fk == 2)
                {
                    FireGroundShell(ref Tanks[i], fireAimAngles[i], fireGroundTargets[i]);
                }
            }

            // Phase C: Parallel deterministic Jacobi collisions (2 iterations)
            ResolveCollisionsMassScale();

            // Phase D: Parallel displacement cap + anti-twitch + capture tank snapshots
            if (useParUnits)
            {
                Parallel.For(0, unitChunks, chunkIdx =>
                {
                    int start = chunkIdx * ChunkSize;
                    int end = Math.Min(TankCount, start + ChunkSize);
                    for (int i = start; i < end; i++)
                        StepPostCollisionWorker(i);
                });
            }
            else
            {
                for (int i = 0; i < TankCount; i++)
                    StepPostCollisionWorker(i);
            }

            StepBikeVerticalPhysics(dt);
            if (Config.EnableLogisticsState) StepLogisticsFuelTick();
            UpdateProjectiles();

            CurrentTick++;

            if (Config.EnableOutpostMode && OutpostCount > 0 && WinnerTeam == 0)
                StepOutposts();

            for (int i = 0; i < BikeCount; i++)
                CaptureBikeSnapshot(i, ref CurrBikeSnapshots[i]);
            for (int i = 0; i < Projectiles.Length; i++)
                CaptureProjectileSnapshot(i, ref CurrProjectileSnapshots[i]);

            LastStateHash = ComputeStateHash();
        }

        public void ConfigureDefaultOutposts(int startingTickets = 500)
        {
            FixVec2 SnapWalkable(int x, int z)
            {
                int cx = Map.WorldToCellX(Fix32.FromInt(x));
                int cz = Map.WorldToCellZ(Fix32.FromInt(z));
                if (Map.IsBlocked(cx, cz) && Map.FindNearestWalkableCell(cx, cz, 24, false, out int nx, out int nz))
                    return Map.CellCenterWorld(nx, nz);
                return FixVec2.FromInts(x, z);
            }

            Outposts[0] = new OutpostState
            {
                Id = 0,
                Pos = SnapWalkable(10, 62),
                CaptureRadius = Fix32.FromInt(18),
                Owner = 0,
                CaptureProgress = 0,
                Contested = 0
            };
            Outposts[1] = new OutpostState
            {
                Id = 1,
                Pos = SnapWalkable(58, -10),
                CaptureRadius = Fix32.FromInt(18),
                Owner = 0,
                CaptureProgress = 0,
                Contested = 0
            };
            Outposts[2] = new OutpostState
            {
                Id = 2,
                Pos = SnapWalkable(6, -66),
                CaptureRadius = Fix32.FromInt(18),
                Owner = 0,
                CaptureProgress = 0,
                Contested = 0
            };
            OutpostCount = 3;
            BlueTickets = startingTickets;
            RedTickets = startingTickets;
            WinnerTeam = 0;
            WinReason = 0;
            LastStateHash = ComputeStateHash();
        }

        private void StepOutposts()
        {
            int blueOwned = 0;
            int redOwned = 0;

            for (int o = 0; o < OutpostCount; o++)
            {
                ref OutpostState op = ref Outposts[o];
                long rSq = (long)op.CaptureRadius.Raw * op.CaptureRadius.Raw;
                long ox = op.Pos.X.Raw;
                long oz = op.Pos.Z.Raw;

                int blueWeight = 0;
                int redWeight = 0;
                for (int i = 0; i < TankCount; i++)
                {
                    ref readonly TankState t = ref Tanks[i];
                    if (t.Alive == 0 || t.Kind == UnitKind.Drone) continue;
                    long dx = t.Pos.X.Raw - ox;
                    long dz = t.Pos.Z.Raw - oz;
                    if (dx * dx + dz * dz > rSq) continue;
                    int w = t.Kind == UnitKind.Tank ? 3 : 1;
                    if (t.Team == Team.Blue) blueWeight += w;
                    else redWeight += w;
                }

                if (blueWeight > 0 && redWeight > 0)
                {
                    op.Contested = 1;
                }
                else
                {
                    op.Contested = 0;
                    int delta = 0;
                    if (blueWeight > 0)
                        delta = Math.Min(4, 1 + (blueWeight - 1) / 3);
                    else if (redWeight > 0)
                        delta = -Math.Min(4, 1 + (redWeight - 1) / 3);

                    if (delta != 0)
                    {
                        int np = op.CaptureProgress + delta;
                        if (np > 100) np = 100;
                        if (np < -100) np = -100;
                        op.CaptureProgress = np;

                        if (np == 100) op.Owner = 1;
                        else if (np == -100) op.Owner = 2;
                        else if ((op.Owner == 1 && np <= 0) || (op.Owner == 2 && np >= 0))
                            op.Owner = 0;
                    }
                }

                if (op.Owner == 1) blueOwned++;
                else if (op.Owner == 2) redOwned++;
            }

            if ((CurrentTick % 20) == 0)
            {
                if (blueOwned > 0) RedTickets = Math.Max(0, RedTickets - blueOwned * 2);
                if (redOwned > 0) BlueTickets = Math.Max(0, BlueTickets - redOwned * 2);
            }

            int blueAlive = CountAlive(Team.Blue);
            int redAlive = CountAlive(Team.Red);
            if (BlueTickets <= 0 && RedTickets <= 0)
            {
                WinnerTeam = (byte)(blueAlive >= redAlive ? 1 : 2);
                WinReason = 1;
            }
            else if (RedTickets <= 0)
            {
                WinnerTeam = 1;
                WinReason = 1;
            }
            else if (BlueTickets <= 0)
            {
                WinnerTeam = 2;
                WinReason = 1;
            }
            else if (TankCount > 0 && CurrentTick > 10)
            {
                if (redAlive == 0 && blueAlive > 0) { WinnerTeam = 1; WinReason = 2; }
                else if (blueAlive == 0 && redAlive > 0) { WinnerTeam = 2; WinReason = 2; }
            }
        }

        public int RespawnMarathonReinforcementWave(Team team, int targetAlive, FixVec2 spawnBase, Fix32 facing, int[] outRevivedIds)
        {
            int curAlive = CountAlive(team);
            int need = targetAlive - curAlive;
            if (need <= 0) return 0;

            int revived = 0;
            for (int i = 0; i < TankCount && revived < need; i++)
            {
                ref TankState t = ref Tanks[i];
                if (t.Team != team || t.Alive != 0) continue;
                int row = revived / 6;
                int col = revived % 6;
                FixVec2 off = FixVec2.FromInts(col * 6 - 15, (row - 2) * 6);
                FixVec2 pos = spawnBase + off;
                if (t.Kind != UnitKind.Drone)
                {
                    int cx = Map.WorldToCellX(pos.X);
                    int cz = Map.WorldToCellZ(pos.Z);
                    bool wade = t.Kind == UnitKind.Tank && Config.AllowTankWading;
                    if (Map.IsBlocked(cx, cz, wade) && Map.FindNearestWalkableCell(cx, cz, 24, wade, out int wx, out int wz))
                        pos = Map.CellCenterWorld(wx, wz);
                }

                Fix32 normAng = Fix32.NormalizeAngle(facing);
                t.Alive = 1;
                t.Pos = pos;
                t.Vel = FixVec2.Zero;
                t.HullAngle = normAng;
                t.HullAngVel = Fix32.Zero;
                t.TurretAngle = normAng;
                t.Hp = t.MaxHp;
                t.ReloadTicks = 0;
                t.OrderType = OrderType.None;
                t.OrderTargetPos = pos;
                t.AssignedGoalPos = pos;
                t.FlowGoalPos = pos;
                t.TacticalAnchor = pos;
                t.HasTacticalAnchor = 0;
                t.TacticalRole = 0;
                t.HomePos = pos;
                t.OrderTargetId = -1;
                t.LastAttackerId = -1;
                t.Arrived = 1;
                t.StuckTicks = 0;
                t.LastProgressPos = pos;
                t.ProgressCheckTicks = 0;
                t.IsFiring = 0;
                t.AimTargetPos = pos;
                t.Cover = CoverKind.None;
                t.IsProne = 0;
                t.MountedBikeId = -1;
                t.TargetBikeId = -1;
                t.HasCoverGoal = 0;
                t.CoverEvalCooldown = 0;
                t.Altitude = t.Kind == UnitKind.Drone ? Fix32.FromInt(14) : Fix32.Zero;
                t.VerticalVel = Fix32.Zero;
                t.EvadeTicks = 0;
                t.AoeDisperseTicks = 0;
                t.CachedEnemyId = -1;
                t.CachedEnemyAge = 0;

                if (i < wallContactTicks.Length)
                {
                    wallContactTicks[i] = 0;
                    prevStepDelta[i] = FixVec2.Zero;
                    oscWindowAnchor[i] = pos;
                    oscPathAccum[i] = Fix32.Zero;
                    oscWindowTick[i] = 0;
                    oscReversalCount[i] = 0;
                    calmHoldTicks[i] = 0;
                    bypassSide[i] = 0;
                    bypassHoldTicks[i] = 0;
                }
                CaptureSnapshot(i, ref PrevTankSnapshots[i]);
                CaptureSnapshot(i, ref CurrTankSnapshots[i]);
                if (outRevivedIds != null && revived < outRevivedIds.Length)
                    outRevivedIds[revived] = i;
                revived++;
            }
            if (revived > 0)
            {
                LastStateHash = ComputeStateHash();
            }
            return revived;
        }

        public string DumpDesyncDiagnostic(int maxUnits = 24)
        {
            var sb = new System.Text.StringBuilder(2048);
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                "Tick={0} Hash=0x{1:X16} Rng=0x{2:X8} Units={3} Blue={4} Red={5} Tickets={6}/{7}\n",
                CurrentTick, LastStateHash, Rng.State, TankCount, CountAlive(Team.Blue), CountAlive(Team.Red), BlueTickets, RedTickets);
            int limit = Math.Min(TankCount, Math.Max(1, maxUnits));
            for (int i = 0; i < limit; i++)
            {
                ref readonly TankState t = ref Tanks[i];
                sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                    "  U[{0}] {1}/{2} Alive={3} HP={4} Pos=({5},{6}) Vel=({7},{8}) Ord={9} Squad={10}\n",
                    t.Id, t.Team, t.Kind, t.Alive, t.Hp, t.Pos.X.Raw, t.Pos.Z.Raw, t.Vel.X.Raw, t.Vel.Z.Raw, t.OrderType, t.SquadId);
            }
            return sb.ToString();
        }

        private void PrewarmFlowFieldsForMassTick()
        {
            int warmedCount = 0;

            void TryWarm(FixVec2 goal, bool allowWade, int limit)
            {
                if (warmedCount >= limit) return;
                int gx = Map.WorldToCellX(goal.X);
                int gz = Map.WorldToCellZ(goal.Z);
                long key = ((long)(allowWade ? 1 : 0) << 40) | ((long)gz << 20) | (uint)gx;
                for (int k = 0; k < warmedCount; k++)
                {
                    if (prewarmKeys[k] == key) return;
                }
                prewarmKeys[warmedCount++] = key;
                FlowFields.GetOrCompute(gx, gz, CurrentTick, allowWade);
            }

            // Pass 1: primary FlowGoalPos / OrderTargetPos / AttackUnit targets (bounded to 32)
            for (int s = 0; s < SquadCount; s++)
            {
                ref readonly SquadState sq = ref Squads[s];
                if (sq.Active == 0) continue;
                int leaderId = -1;
                for (int m = 0; m < sq.MemberCount; m++)
                {
                    int uid = squadMembers[sq.MemberStart + m];
                    if (Tanks[uid].Alive != 0) { leaderId = uid; break; }
                }
                if (leaderId < 0) continue;
                ref readonly TankState lt = ref Tanks[leaderId];
                if (lt.OrderType == OrderType.AttackUnit)
                {
                    int tid = lt.OrderTargetId;
                    if (tid >= 0 && tid < TankCount && Tanks[tid].Alive != 0)
                        TryWarm(Tanks[tid].Pos, false, 32);
                }
                else if (lt.OrderType != OrderType.None)
                {
                    FixVec2 fg = lt.FlowGoalPos.LengthSqRaw() > 0 ? lt.FlowGoalPos : lt.OrderTargetPos;
                    TryWarm(fg, false, 32);
                }
                else if (lt.LastAttackerId >= 0 && lt.LastAttackerId < TankCount && Tanks[lt.LastAttackerId].Alive != 0)
                {
                    TryWarm(Tanks[lt.LastAttackerId].Pos, false, 32);
                }
            }

            for (int i = 0; i < TankCount; i++)
            {
                ref readonly TankState t = ref Tanks[i];
                if (t.Alive == 0 || t.Kind == UnitKind.Drone) continue;
                if (t.Kind != UnitKind.Tank && t.SquadId >= 0) continue;

                bool allowWade = t.Kind == UnitKind.Tank && Config.AllowTankWading;
                if (t.OrderType == OrderType.AttackUnit)
                {
                    int tid = t.OrderTargetId;
                    if (tid >= 0 && tid < TankCount && Tanks[tid].Alive != 0)
                        TryWarm(Tanks[tid].Pos, allowWade, 32);
                }
                else if (t.OrderType != OrderType.None)
                {
                    FixVec2 fg = t.FlowGoalPos.LengthSqRaw() > 0 ? t.FlowGoalPos : t.OrderTargetPos;
                    TryWarm(fg, allowWade, 32);
                }
                else if (t.LastAttackerId >= 0 && t.LastAttackerId < TankCount && Tanks[t.LastAttackerId].Alive != 0)
                {
                    TryWarm(Tanks[t.LastAttackerId].Pos, allowWade, 32);
                }
            }

            // Pass 2: final AssignedGoalPos close-range slot fallback only when near FlowGoal inside city & occluded (limit=16)
            if (Map.HasBuildings && warmedCount < 16)
            {
                long nearFlowSq = (long)Fix32.FromInt(16).Raw * Fix32.FromInt(16).Raw;
                long farSlotSq = (long)Fix32.FromInt(3).Raw * Fix32.FromInt(3).Raw;
                for (int i = 0; i < TankCount && warmedCount < 16; i++)
                {
                    ref readonly TankState t = ref Tanks[i];
                    if (t.Alive == 0 || t.Kind == UnitKind.Drone) continue;
                    if (t.Kind != UnitKind.Tank && t.SquadId >= 0) continue;
                    if (t.OrderType == OrderType.None || t.OrderType == OrderType.AttackUnit) continue;

                    FixVec2 fg = t.FlowGoalPos.LengthSqRaw() > 0 ? t.FlowGoalPos : t.OrderTargetPos;
                    if (FixVec2.DistSqRaw(t.Pos, fg) <= nearFlowSq &&
                        FixVec2.DistSqRaw(t.Pos, t.AssignedGoalPos) > farSlotSq &&
                        !Map.HasClearWalkLine(t.Pos, t.AssignedGoalPos))
                    {
                        bool allowWade = t.Kind == UnitKind.Tank && Config.AllowTankWading;
                        TryWarm(t.AssignedGoalPos, allowWade, 16);
                    }
                }
            }
        }

        private void UpdateSquadBrains()
        {
            if (Config.EnableParallel && SquadCount >= 32)
            {
                Parallel.For(0, SquadCount, s => ComputeSquadBrain(s));
            }
            else
            {
                for (int s = 0; s < SquadCount; s++)
                    ComputeSquadBrain(s);
            }
        }

        private void ComputeSquadBrain(int s)
        {
            ref SquadState sq = ref Squads[s];
            if (sq.Active == 0) return;

            int aliveCnt = 0;
            int leaderId = -1;
            Fix32 sumX = Fix32.Zero;
            Fix32 sumZ = Fix32.Zero;
            for (int m = 0; m < sq.MemberCount; m++)
            {
                int uid = squadMembers[sq.MemberStart + m];
                ref readonly TankState mt = ref Tanks[uid];
                if (mt.Alive == 0) continue;
                if (leaderId < 0 || (Tanks[leaderId].OrderType == OrderType.None && mt.OrderType != OrderType.None))
                    leaderId = uid;
                sumX = sumX + mt.Pos.X;
                sumZ = sumZ + mt.Pos.Z;
                aliveCnt++;
            }

            if (aliveCnt == 0)
            {
                sq.Active = 0;
                sq.AliveCount = 0;
                sq.WantsMove = 0;
                sq.TargetEnemyId = -1;
                return;
            }

            sq.AliveCount = aliveCnt;
            sq.LeaderId = leaderId;
            FixVec2 anchor = new FixVec2(sumX / aliveCnt, sumZ / aliveCnt);
            sq.AnchorPos = anchor;

            ref readonly TankState leader = ref Tanks[leaderId];
            sq.OrderType = leader.OrderType;
            sq.OrderTargetPos = leader.OrderTargetPos;
            sq.AssignedGoalPos = leader.AssignedGoalPos;
            sq.FlowGoalPos = leader.FlowGoalPos.LengthSqRaw() > 0 ? leader.FlowGoalPos : leader.OrderTargetPos;

            UnitKind lKind = leader.Kind;
            Fix32 atkRange = GetAttackRange(lKind);
            Fix32 sqAtkRange = atkRange + Fix32.FromInt(6);
            long sqAtkRangeSq = (long)sqAtkRange.Raw * sqAtkRange.Raw;

            // Staggered 5 Hz target acquisition per 8-man squad (32x fewer queries than per-soldier every-tick!)
            if (((s & 3) == (CurrentTick & 3)) ||
                (sq.TargetEnemyId >= 0 && (sq.TargetEnemyId >= TankCount || Tanks[sq.TargetEnemyId].Alive == 0)))
            {
                sq.TargetEnemyId = Spatial.FindNearestVisibleEnemy(leaderId, anchor, sq.Team, lKind, sqAtkRange, Map, Tanks);
            }
            else if (sq.TargetEnemyId >= 0)
            {
                if (FixVec2.DistSqRaw(anchor, Tanks[sq.TargetEnemyId].Pos) > sqAtkRangeSq)
                    sq.TargetEnemyId = -1;
            }

            if (sq.TargetEnemyId >= 0)
            {
                sq.HasThreat = 1;
                sq.ThreatPos = Tanks[sq.TargetEnemyId].Pos;
            }
            else if (((s + 2) & 3) == (CurrentTick & 3))
            {
                int thrId = Spatial.FindNearestVisibleEnemy(leaderId, anchor, sq.Team, lKind, Fix32.FromInt(75), Map, Tanks);
                if (thrId >= 0)
                {
                    sq.HasThreat = 1;
                    sq.ThreatPos = Tanks[thrId].Pos;
                }
                else
                {
                    sq.HasThreat = 0;
                }
            }

            byte wantsMove = 0;
            FixVec2 moveDir = FixVec2.Zero;

            if (sq.OrderType == OrderType.AttackMove && sq.TargetEnemyId >= 0)
            {
                wantsMove = 0;
            }
            else if (sq.OrderType == OrderType.AttackUnit)
            {
                int tid = leader.OrderTargetId;
                if (tid >= 0 && tid < TankCount && Tanks[tid].Alive != 0)
                {
                    FixVec2 tPos = Tanks[tid].Pos;
                    if (FixVec2.DistSqRaw(anchor, tPos) > sqAtkRangeSq && sq.TargetEnemyId < 0)
                    {
                        wantsMove = 1;
                        int gx = Map.WorldToCellX(tPos.X);
                        int gz = Map.WorldToCellZ(tPos.Z);
                        FlowField ff = FlowFields.TryGetCached(gx, gz, false);
                        if (ff != null) moveDir = ff.SampleDirection(Map, anchor);
                        if (moveDir.LengthSqRaw() == 0) moveDir = (tPos - anchor).Normalized();
                    }
                }
            }
            else if (sq.OrderType != OrderType.None)
            {
                FixVec2 goalPos = sq.AssignedGoalPos;
                Fix32 dSlot = FixVec2.Distance(anchor, goalPos);
                bool closeArrive = sq.OrderType == OrderType.Move && dSlot <= Fix32.FromInt(3);
                if (!closeArrive)
                {
                    wantsMove = 1;
                    if ((dSlot <= Fix32.FromInt(65) && Map.HasClearWalkLine(anchor, goalPos)) ||
                        Map.HasClearWalkLine(anchor, goalPos, avoidForest: true))
                    {
                        moveDir = (goalPos - anchor).Normalized();
                    }
                    else
                    {
                        int gx = Map.WorldToCellX(sq.FlowGoalPos.X);
                        int gz = Map.WorldToCellZ(sq.FlowGoalPos.Z);
                        FlowField ff = FlowFields.TryGetCached(gx, gz, false);
                        if (ff != null) moveDir = ff.SampleDirection(Map, anchor);
                        if (moveDir.LengthSqRaw() == 0)
                        {
                            FlowField sf = FlowFields.TryGetCachedStaticOnly(gx, gz);
                            if (sf != null) moveDir = sf.SampleDirection(Map, anchor);
                        }
                        if (moveDir.LengthSqRaw() == 0)
                            moveDir = (goalPos - anchor).Normalized();
                    }
                }
            }

            sq.WantsMove = wantsMove;
            sq.MoveDir = moveDir;
        }

        private void ComputeMassUnit(int i, Fix32 dt, Fix32 turretMaxTurn, Fix32 directSwitchDist, Fix32 forestTurnScale)
        {
            TankState t = Tanks[i];
            fireTargetIds[i] = -1;

            if (t.Alive == 0)
            {
                t.Vel = FixVec2.Zero;
                t.HullAngVel = Fix32.Zero;
                t.IsFiring = 0;
                nextTanks[i] = t;
                fireKinds[i] = 0;
                nextCalmHold[i] = calmHoldTicks[i];
                nextBypassSide[i] = bypassSide[i];
                nextBypassHold[i] = bypassHoldTicks[i];
                return;
            }

            if (t.Kind == UnitKind.Drone || t.MountedBikeId >= 0 || (BikeCount > 0 && t.Kind != UnitKind.Tank))
            {
                nextTanks[i] = t;
                fireKinds[i] = 255; // handled sequentially in Phase B
                return;
            }

            if (t.ReloadTicks > 0) t.ReloadTicks--;
            if (t.EvadeTicks > 0) t.EvadeTicks--;
            if (t.AoeDisperseTicks > 0) t.AoeDisperseTicks--;

            byte calms = calmHoldTicks[i];
            sbyte bSide = bypassSide[i];
            byte bHold = bypassHoldTicks[i];

            if (t.Kind != UnitKind.Tank)
            {
                ComputeMassInfantry(i, ref t, dt, directSwitchDist, ref calms, ref bSide, ref bHold, out byte fk, out Fix32 aimAng, out FixVec2 gp, out int ftid);
                nextTanks[i] = t;
                fireKinds[i] = fk;
                fireAimAngles[i] = aimAng;
                fireGroundTargets[i] = gp;
                fireTargetIds[i] = ftid;
                nextCalmHold[i] = calms;
                nextBypassSide[i] = bSide;
                nextBypassHold[i] = bHold;
                return;
            }

            ComputeMassTank(i, ref t, dt, turretMaxTurn, directSwitchDist, forestTurnScale, ref calms, ref bSide, ref bHold, out byte tfk, out Fix32 tAimAng, out FixVec2 tGp, out int tftid);
            nextTanks[i] = t;
            fireKinds[i] = tfk;
            fireAimAngles[i] = tAimAng;
            fireGroundTargets[i] = tGp;
            fireTargetIds[i] = tftid;
            nextCalmHold[i] = calms;
            nextBypassSide[i] = bSide;
            nextBypassHold[i] = bHold;
        }

        private int AcquireEnemyStaggered(int selfId, ref TankState t, Fix32 range)
        {
            long rangeSq = (long)range.Raw * range.Raw;
            int cid = t.CachedEnemyId;

            if (((selfId & 3) == (CurrentTick & 3)) || cid >= TankCount)
            {
                cid = Spatial.FindNearestVisibleEnemy(selfId, t.Pos, t.Team, t.Kind, range, Map, Tanks);
                t.CachedEnemyId = cid;
                t.CachedEnemyAge = 0;
                return cid;
            }

            if (cid >= 0)
            {
                ref readonly TankState ct = ref Tanks[cid];
                if (ct.Alive == 0 || ct.Team == t.Team ||
                    (ct.Kind == UnitKind.Drone && (t.Kind == UnitKind.Tank || t.Kind == UnitKind.Drone)) ||
                    FixVec2.DistSqRaw(t.Pos, ct.Pos) > rangeSq)
                {
                    t.CachedEnemyId = -1;
                    return -1;
                }
                if (Map.HasBuildings && ((selfId + CurrentTick) & 1) == 0 && t.Kind != UnitKind.Drone && ct.Kind != UnitKind.Drone)
                {
                    if (!Map.HasLineOfSight(t.Pos, ct.Pos))
                    {
                        t.CachedEnemyId = -1;
                        return -1;
                    }
                }
                if (t.CachedEnemyAge < 250) t.CachedEnemyAge++;
                return cid;
            }

            return -1;
        }

        private void ComputeMassTank(
            int selfId,
            ref TankState t,
            Fix32 dt,
            Fix32 turretMaxTurn,
            Fix32 directSwitchDist,
            Fix32 forestTurnScale,
            ref byte calms,
            ref sbyte bSide,
            ref byte bHold,
            out byte fireKind,
            out Fix32 fireAimAngle,
            out FixVec2 fireGroundPos,
            out int fireTargetIdOut)
        {
            fireKind = 0;
            fireAimAngle = Fix32.Zero;
            fireGroundPos = FixVec2.Zero;
            fireTargetIdOut = -1;

            t.IsWading = (byte)(Config.AllowTankWading && Map.IsWaterWorld(t.Pos) ? 1 : 0);

            FixVec2 moveDir = FixVec2.Zero;
            bool wantsMove = false;
            int fireTargetId = -1;
            bool groundFireActive = false;
            FixVec2 groundFirePos = FixVec2.Zero;

            if (t.OrderType == OrderType.Move)
            {
                StepMoveOrderPathingFast(selfId, ref t, out wantsMove, out moveDir, allowOrderCompletion: true, overrideArrivalRadius: null, wallContactTicks[selfId]);
                fireTargetId = AcquireEnemyStaggered(selfId, ref t, Config.AttackRange);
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
                    StepMoveOrderPathingFast(selfId, ref t, out wantsMove, out moveDir, allowOrderCompletion: false, overrideArrivalRadius: null, wallContactTicks[selfId]);
                }
            }
            else if (t.OrderType == OrderType.AttackMove)
            {
                int visibleEnemy = AcquireEnemyStaggered(selfId, ref t, Config.AttackRange);
                if (visibleEnemy >= 0)
                {
                    fireTargetId = visibleEnemy;
                    FixVec2 enemyPos = Tanks[visibleEnemy].Pos;
                    Fix32 enemyDist = FixVec2.Distance(t.Pos, enemyPos);
                    Fix32 distToSlot = FixVec2.Distance(t.Pos, t.AssignedGoalPos);
                    bool crowded = IsAllyTooCloseFast(selfId, t.Pos, t.Team, Fix32.FromMilli(10500)) ||
                                   IsQueuedBehindAllyFast(selfId, t.Pos, enemyPos, t.Team);

                    if (t.HasTacticalAnchor != 0 && distToSlot > Fix32.FromInt(6) && t.StuckTicks < 40 &&
                        (crowded || t.TacticalRole != 0 || distToSlot > Fix32.FromInt(12)))
                    {
                        StepMoveOrderPathingFast(selfId, ref t, out wantsMove, out moveDir, allowOrderCompletion: false, overrideArrivalRadius: null, wallContactTicks[selfId]);
                        EnforceStandoffFloor(selfId, enemyPos, enemyDist, t.TacticalRole, ref wantsMove, ref moveDir);
                    }
                    else if (crowded && enemyDist > Fix32.FromInt(31) && t.StuckTicks < 40)
                    {
                        ComputeUnqueuedFlankDirFast(selfId, t.Pos, enemyPos, t.Team, t.TacticalRole, out wantsMove, out moveDir);
                    }
                }
                else
                {
                    StepMoveOrderPathingFast(selfId, ref t, out wantsMove, out moveDir, allowOrderCompletion: true, overrideArrivalRadius: null, wallContactTicks[selfId]);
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
                        bool crowded = IsAllyTooCloseFast(selfId, t.Pos, t.Team, Fix32.FromMilli(10500)) ||
                                       IsQueuedBehindAllyFast(selfId, t.Pos, targetPos, t.Team);
                        if (t.HasTacticalAnchor != 0 && dist > Fix32.FromInt(32) && distToSlot > Fix32.FromInt(8) &&
                            t.StuckTicks < 40 && (crowded || t.TacticalRole != 0))
                        {
                            StepMoveOrderPathingFast(selfId, ref t, out wantsMove, out moveDir, allowOrderCompletion: false, overrideArrivalRadius: null, wallContactTicks[selfId]);
                            EnforceStandoffFloor(selfId, targetPos, dist, t.TacticalRole, ref wantsMove, ref moveDir);
                        }
                    }
                    else
                    {
                        int oppId = AcquireEnemyStaggered(selfId, ref t, Config.AttackRange);
                        int gx = Map.WorldToCellX(targetPos.X);
                        int gz = Map.WorldToCellZ(targetPos.Z);
                        FlowField ff = FlowFields.TryGetCached(gx, gz, Config.AllowTankWading);
                        bool primaryReachable = ff == null || ff.IsReachable(Map, t.Pos);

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
                                StepMoveOrderPathingFast(selfId, ref t, out wantsMove, out moveDir, allowOrderCompletion: false, overrideArrivalRadius: null, wallContactTicks[selfId]);
                            }
                            else
                            {
                                wantsMove = true;
                                if (dist <= directSwitchDist && Map.HasClearWalkLine(t.Pos, targetPos))
                                {
                                    moveDir = (targetPos - t.Pos).Normalized();
                                }
                                else if (ff != null)
                                {
                                    moveDir = ff.SampleDirection(Map, t.Pos);
                                    if (moveDir.LengthSqRaw() == 0 && !(Map.WorldToCellX(t.Pos.X) == ff.GoalX && Map.WorldToCellZ(t.Pos.Z) == ff.GoalZ))
                                    {
                                        FlowField sf = FlowFields.TryGetCachedStaticOnly(gx, gz);
                                        if (sf != null) moveDir = sf.SampleDirection(Map, t.Pos);
                                    }
                                }
                                if (moveDir.LengthSqRaw() == 0)
                                    moveDir = (targetPos - t.Pos).Normalized();
                            }
                        }
                    }
                }
            }

            if (t.OrderType == OrderType.None)
            {
                fireTargetId = AcquireEnemyStaggered(selfId, ref t, Config.AttackRange);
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
                        FlowField ff = FlowFields.TryGetCached(gx, gz, Config.AllowTankWading);
                        if (ff != null) moveDir = ff.SampleDirection(Map, t.Pos);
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

            if (Map.HasBuildings && calms > 0)
            {
                calms--;
                wantsMove = false;
            }

            ApplyHullSteeringAndDriveFast(selfId, ref t, wantsMove, moveDir, dt, forestTurnScale, ref bSide, ref bHold);

            if (groundFireActive)
            {
                FixVec2 aimVec = groundFirePos - t.Pos;
                Fix32 desiredTurret = Fix32.Atan2(aimVec.Z, aimVec.X);
                t.TurretAngle = Fix32.MoveTowardsAngle(t.TurretAngle, desiredTurret, turretMaxTurn);
                t.AimTargetPos = groundFirePos;
                Fix32 err = Fix32.Abs(Fix32.DeltaAngle(t.TurretAngle, desiredTurret));
                if (err <= Config.FireConeRad && t.ReloadTicks == 0 && (!Config.EnableLogisticsState || t.Ammo > 0))
                {
                    fireKind = 2;
                    fireAimAngle = desiredTurret;
                    fireGroundPos = groundFirePos;
                }
            }
            else if (fireTargetId >= 0)
            {
                FixVec2 aimVec = Tanks[fireTargetId].Pos - t.Pos;
                Fix32 desiredTurret = Fix32.Atan2(aimVec.Z, aimVec.X);
                t.TurretAngle = Fix32.MoveTowardsAngle(t.TurretAngle, desiredTurret, turretMaxTurn);

                Fix32 err = Fix32.Abs(Fix32.DeltaAngle(t.TurretAngle, desiredTurret));
                if (err <= Config.FireConeRad && t.ReloadTicks == 0 && (!Config.EnableLogisticsState || t.Ammo > 0))
                {
                    fireKind = 1;
                    fireAimAngle = desiredTurret;
                    fireTargetIdOut = fireTargetId;
                }
            }
            else
            {
                t.TurretAngle = Fix32.MoveTowardsAngle(t.TurretAngle, t.HullAngle, turretMaxTurn / 2);
            }
        }

        private void ComputeMassInfantry(
            int selfId,
            ref TankState t,
            Fix32 dt,
            Fix32 directSwitchDist,
            ref byte calms,
            ref sbyte bSide,
            ref byte bHold,
            out byte fireKind,
            out Fix32 fireAimAngle,
            out FixVec2 fireGroundPos,
            out int fireTargetIdOut)
        {
            fireKind = 0;
            fireAimAngle = Fix32.Zero;
            fireGroundPos = FixVec2.Zero;
            fireTargetIdOut = -1;

            Fix32 atkRange = GetAttackRange(t.Kind);
            long atkRangeSq = (long)atkRange.Raw * atkRange.Raw;
            Fix32 infArrival = Fix32.FromMilli(1100);
            FixVec2 moveDir = FixVec2.Zero;
            bool wantsMove = false;
            int fireTargetId = -1;
            bool groundFireActive = false;
            FixVec2 groundFirePos = FixVec2.Zero;
            t.Cover = CoverKind.None;
            t.IsProne = 0;

            bool hasSquad = t.SquadId >= 0 && t.SquadId < SquadCount && Squads[t.SquadId].Active != 0;

            if (hasSquad)
            {
                ref readonly SquadState sq = ref Squads[t.SquadId];

                if (t.OrderType == OrderType.AttackGround)
                {
                    Fix32 dGround = FixVec2.Distance(t.Pos, t.OrderTargetPos);
                    if (dGround <= atkRange && Map.HasLineOfSight(t.Pos, t.OrderTargetPos))
                    {
                        groundFireActive = true;
                        groundFirePos = t.OrderTargetPos;
                    }
                    else if (sq.WantsMove != 0)
                    {
                        wantsMove = true;
                        moveDir = sq.MoveDir;
                    }
                }
                else
                {
                    // Use Squad Brain enemy target if in member's attack range, else staggered close self-defense check
                    int sqEnemy = sq.TargetEnemyId;
                    if (sqEnemy >= 0 && sqEnemy < TankCount && Tanks[sqEnemy].Alive != 0 &&
                        FixVec2.DistSqRaw(t.Pos, Tanks[sqEnemy].Pos) <= atkRangeSq)
                    {
                        if (((selfId + CurrentTick) & 1) == 0 || !Map.HasBuildings || Map.HasLineOfSight(t.Pos, Tanks[sqEnemy].Pos))
                            fireTargetId = sqEnemy;
                    }
                    if (fireTargetId < 0 && t.OrderType != OrderType.Move)
                    {
                        fireTargetId = AcquireEnemyStaggered(selfId, ref t, atkRange);
                    }

                    if (t.OrderType == OrderType.Move || (fireTargetId < 0 && sq.WantsMove != 0))
                    {
                        if (sq.WantsMove != 0 && sq.MoveDir.LengthSqRaw() > 0)
                        {
                            wantsMove = true;
                            FixVec2 fDir = sq.MoveDir;
                            FixVec2 right = new FixVec2(fDir.Z, -fDir.X);
                            FixVec2 off = SquadSlotOffsets[t.SquadSlot & 7];
                            FixVec2 slotWorld = sq.AnchorPos + right * off.X + fDir * off.Z;
                            FixVec2 errVec = slotWorld - t.Pos;
                            Fix32 errDistSqRaw = errVec.LengthSqRaw() > (long)Fix32.FromInt(9).Raw * Fix32.FromInt(9).Raw ? Fix32.One : Fix32.Zero;
                            if (errDistSqRaw.Raw > 0 && !Map.IsBlocked(Map.WorldToCellX(slotWorld.X), Map.WorldToCellZ(slotWorld.Z)))
                                moveDir = (fDir + errVec.Normalized() * Fix32.FromMilli(320)).Normalized();
                            else
                                moveDir = fDir;
                        }
                        else if (t.OrderType == OrderType.Move)
                        {
                            Fix32 dSlot = FixVec2.Distance(t.Pos, t.AssignedGoalPos);
                            if (dSlot <= Fix32.FromMilli(2500))
                            {
                                t.OrderType = OrderType.None;
                                t.HomePos = t.Pos;
                                t.Arrived = 1;
                            }
                            else
                            {
                                wantsMove = true;
                                moveDir = (t.AssignedGoalPos - t.Pos).Normalized();
                            }
                        }
                    }
                }

                if (sq.HasThreat != 0 && ((selfId & 7) == (CurrentTick & 7)))
                {
                    t.Cover = EvaluateCoverAgainstFast(selfId, in t, sq.ThreatPos);
                }
            }
            else
            {
                if (t.OrderType == OrderType.Move)
                {
                    StepMoveOrderPathingFast(selfId, ref t, out wantsMove, out moveDir, allowOrderCompletion: true, overrideArrivalRadius: infArrival, wallContactTicks[selfId]);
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
                        StepMoveOrderPathingFast(selfId, ref t, out wantsMove, out moveDir, allowOrderCompletion: false, overrideArrivalRadius: infArrival, wallContactTicks[selfId]);
                    }
                }
                else if (t.OrderType == OrderType.AttackMove)
                {
                    int visibleEnemy = AcquireEnemyStaggered(selfId, ref t, atkRange);
                    if (visibleEnemy >= 0) fireTargetId = visibleEnemy;
                    else StepMoveOrderPathingFast(selfId, ref t, out wantsMove, out moveDir, allowOrderCompletion: true, overrideArrivalRadius: infArrival, wallContactTicks[selfId]);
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
                            int oppId = AcquireEnemyStaggered(selfId, ref t, atkRange);
                            int gx = Map.WorldToCellX(targetPos.X);
                            int gz = Map.WorldToCellZ(targetPos.Z);
                            FlowField ff = FlowFields.TryGetCached(gx, gz, false);
                            bool primaryReachable = ff == null || ff.IsReachable(Map, t.Pos);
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
                                    moveDir = (targetPos - t.Pos).Normalized();
                                else if (ff != null)
                                    moveDir = ff.SampleDirection(Map, t.Pos);
                                if (moveDir.LengthSqRaw() == 0)
                                    moveDir = (targetPos - t.Pos).Normalized();
                            }
                        }
                    }
                }

                if (t.OrderType == OrderType.None)
                {
                    fireTargetId = AcquireEnemyStaggered(selfId, ref t, atkRange);
                    if (fireTargetId == -1 && t.LastAttackerId >= 0)
                    {
                        int aid = t.LastAttackerId;
                        if (aid < TankCount && Tanks[aid].Alive != 0 &&
                            FixVec2.Distance(t.Pos, t.HomePos) <= Config.AutoRetaliateLeash &&
                            FixVec2.Distance(Tanks[aid].Pos, t.HomePos) <= atkRange + Config.AutoRetaliateLeash)
                        {
                            FixVec2 ap = Tanks[aid].Pos;
                            FlowField ff = FlowFields.TryGetCached(Map.WorldToCellX(ap.X), Map.WorldToCellZ(ap.Z), false);
                            if (ff != null) moveDir = ff.SampleDirection(Map, t.Pos);
                            if (moveDir.LengthSqRaw() == 0) moveDir = (ap - t.Pos).Normalized();
                            wantsMove = true;
                        }
                        else
                        {
                            t.LastAttackerId = -1;
                        }
                    }
                }

                if (t.CoverEvalCooldown > 0) t.CoverEvalCooldown--;
                int threatId = fireTargetId >= 0 ? fireTargetId : (((selfId & 3) == (CurrentTick & 3)) ? Spatial.FindNearestVisibleEnemy(selfId, t.Pos, t.Team, t.Kind, Fix32.FromInt(75), Map, Tanks) : -1);
                if (threatId >= 0 && ((selfId & 3) == (CurrentTick & 3)))
                {
                    t.Cover = EvaluateCoverAgainstFast(selfId, in t, Tanks[threatId].Pos);
                }
            }

            if (!wantsMove && t.AoeDisperseTicks > 0 && t.AoeDisperseDir.LengthSqRaw() > 0 &&
                t.Cover != CoverKind.Tank && t.Cover != CoverKind.Crater && t.OrderType != OrderType.AttackGround)
            {
                wantsMove = true;
                moveDir = t.AoeDisperseDir;
            }

            bool calmHolding = calms > 0;
            if (calmHolding)
            {
                calms--;
                wantsMove = false;
            }

            ApplyInfantrySteeringAndDriveFast(selfId, ref t, wantsMove, moveDir, dt, ref bSide, ref bHold);

            if (!wantsMove && (fireTargetId >= 0 || groundFireActive))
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
                if (err <= Config.FireConeRad && t.ReloadTicks == 0 && (!Config.EnableLogisticsState || t.Ammo > 0))
                {
                    if (groundFireActive)
                    {
                        fireKind = 2;
                        fireAimAngle = desiredAim;
                        fireGroundPos = groundFirePos;
                    }
                    else
                    {
                        fireKind = 1;
                        fireAimAngle = desiredAim;
                        fireTargetIdOut = fireTargetId;
                    }
                }
            }
            else
            {
                t.IsFiring = 0;
                t.AimTargetPos = t.Pos + FixVec2.FromDirAngle(t.HullAngle) * Fix32.FromInt(6);
            }
        }

        private CoverKind EvaluateCoverAgainstFast(int selfId, in TankState t, FixVec2 threatPos)
        {
            FixVec2 toThreat = (threatPos - t.Pos).Normalized();
            if (toThreat.LengthSqRaw() == 0) return CoverKind.None;

            Fix32 tankCheckR = Fix32.FromMilli(8500);
            Spatial.GetCellBounds(t.Pos, tankCheckR, out int minX, out int maxX, out int minZ, out int maxZ);
            long rSq = (long)tankCheckR.Raw * tankCheckR.Raw;
            int w = Spatial.Width;
            for (int cz = minZ; cz <= maxZ; cz++)
            {
                int row = cz * w;
                for (int cx = minX; cx <= maxX; cx++)
                {
                    int oid = Spatial.GetTankHead(row + cx);
                    while (oid != -1)
                    {
                        if (oid != selfId)
                        {
                            ref readonly SpatialUnit u = ref Spatial.GetUnit(oid);
                            if (u.Alive == 0 || u.Team == (byte)t.Team)
                            {
                                long dx = (long)u.PosX - t.Pos.X.Raw;
                                long dz = (long)u.PosZ - t.Pos.Z.Raw;
                                if (dx * dx + dz * dz <= rSq)
                                {
                                    FixVec2 toObs = new FixVec2(Fix32.FromRaw((int)dx), Fix32.FromRaw((int)dz)).Normalized();
                                    if (FixVec2.Dot(toThreat, toObs) >= Fix32.FromMilli(450))
                                        return CoverKind.Tank;
                                }
                            }
                        }
                        oid = Spatial.GetTankNext(oid);
                    }
                }
            }

            for (int i = 0; i < coverObstacles.Count; i++)
            {
                CoverObstacle obs = coverObstacles[i];
                if (FixVec2.Distance(t.Pos, obs.Pos) <= obs.Radius + Fix32.FromMilli(3600))
                {
                    FixVec2 toObs = (obs.Pos - t.Pos).Normalized();
                    if (FixVec2.Dot(toThreat, toObs) >= Fix32.FromMilli(400))
                        return CoverKind.Terrain;
                }
            }

            for (int c = 0; c < CraterCount; c++)
            {
                Fix32 rIn = Craters[c].Radius * Fix32.FromMilli(780);
                if (FixVec2.DistSqRaw(t.Pos, Craters[c].Pos) <= (long)rIn.Raw * rIn.Raw)
                    return CoverKind.Crater;
            }

            FixVec2 s1 = t.Pos + toThreat * Fix32.FromMilli(2500);
            FixVec2 s2 = t.Pos + toThreat * Fix32.FromMilli(4500);
            if (Map.BlocksSight(Map.WorldToCellX(s1.X), Map.WorldToCellZ(s1.Z)) ||
                Map.BlocksSight(Map.WorldToCellX(s2.X), Map.WorldToCellZ(s2.Z)))
                return CoverKind.Terrain;

            return CoverKind.None;
        }

        private void ApplyInfantrySteeringAndDriveFast(int selfId, ref TankState t, bool wantsMove, FixVec2 moveDir, Fix32 dt, ref sbyte bSide, ref byte bHold)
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

                // Short 2.4m infantry neighbor scan + 4.4m tank obstacle scan
                Fix32 infQueryRad = Fix32.FromMilli(2400);
                long infQuerySq = (long)infQueryRad.Raw * infQueryRad.Raw;
                Spatial.GetCellBounds(t.Pos, infQueryRad, out int minX, out int maxX, out int minZ, out int maxZ);
                int w = Spatial.Width;
                long txRaw = t.Pos.X.Raw;
                long tzRaw = t.Pos.Z.Raw;
                int neighborVisited = 0;

                for (int cz = minZ; cz <= maxZ; cz++)
                {
                    int row = cz * w;
                    for (int cx = minX; cx <= maxX; cx++)
                    {
                        int otherId = Spatial.GetAllHead(row + cx);
                        while (otherId != -1)
                        {
                            if (otherId != selfId)
                            {
                                ref readonly SpatialUnit u = ref Spatial.GetUnit(otherId);
                                if (u.Kind != (byte)UnitKind.Tank && u.Kind != (byte)UnitKind.Drone && u.Alive != 0)
                                {
                                    long dx = txRaw - u.PosX;
                                    long dz = tzRaw - u.PosZ;
                                    long dSq = dx * dx + dz * dz;
                                    if (dSq > 0 && dSq <= infQuerySq)
                                    {
                                        Fix32 d = Fix32.FromRaw((int)Fix32.Sqrt64((ulong)dSq));
                                        Fix32 otherR = (u.Flags & SpatialGrid.FlagMountedBike) != 0 ? Fix32.FromMilli(1100) : GetUnitRadius((UnitKind)u.Kind);
                                        Fix32 comfort = (selfR + otherR) * Fix32.FromMilli(1180);
                                        if (d < comfort && d > Fix32.Epsilon)
                                        {
                                            FixVec2 away = new FixVec2(Fix32.FromRaw((int)dx) / d, Fix32.FromRaw((int)dz) / d);
                                            Fix32 wt = (comfort - d) / comfort;
                                            sepForce = sepForce + away * (wt * Fix32.FromMilli(850));
                                        }
                                        if (++neighborVisited >= 16) goto DoneInfNeighbors;
                                    }
                                }
                            }
                            otherId = Spatial.GetAllNext(otherId);
                        }
                    }
                }
            DoneInfNeighbors:

                Fix32 tankQueryRad = Fix32.FromMilli(4600);
                long tankQuerySq = (long)tankQueryRad.Raw * tankQueryRad.Raw;
                Spatial.GetCellBounds(t.Pos, tankQueryRad, out int tMinX, out int tMaxX, out int tMinZ, out int tMaxZ);
                for (int cz = tMinZ; cz <= tMaxZ; cz++)
                {
                    int row = cz * w;
                    for (int cx = tMinX; cx <= tMaxX; cx++)
                    {
                        int otherId = Spatial.GetTankHead(row + cx);
                        while (otherId != -1)
                        {
                            ref readonly SpatialUnit u = ref Spatial.GetUnit(otherId);
                            long dx = txRaw - u.PosX;
                            long dz = tzRaw - u.PosZ;
                            long dSq = dx * dx + dz * dz;
                            if (dSq > 0 && dSq <= tankQuerySq)
                            {
                                Fix32 d = Fix32.FromRaw((int)Fix32.Sqrt64((ulong)dSq));
                                Fix32 otherR = u.Alive == 0 ? Fix32.FromMilli(3200) : Fix32.FromMilli(2650);
                                Fix32 comfort = (selfR + otherR) * Fix32.FromMilli(1180);
                                FixVec2 away = new FixVec2(Fix32.FromRaw((int)dx) / d, Fix32.FromRaw((int)dz) / d);
                                Fix32 aheadDot = FixVec2.Dot(refDir, -away);

                                if (d < comfort)
                                {
                                    Fix32 wt = (comfort - d) / comfort;
                                    sepForce = sepForce + away * (wt * Fix32.FromMilli(850));
                                }
                                Fix32 blockRange = comfort + Fix32.FromMilli(800);
                                if (aheadDot > Fix32.FromMilli(280) && d < blockRange)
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
                            otherId = Spatial.GetTankNext(otherId);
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
                    (bHold > 0 && IsForwardBlockedByTankOrWall(t.Pos, refDir, selfR, Fix32.FromMilli(4400)));

                if (forwardBlocked)
                {
                    if (bHold == 0 || bSide == 0)
                    {
                        bSide = ChooseClearBypassSide(selfId, t.Pos, refDir, selfR);
                        bHold = 24;
                    }
                    FixVec2 tang = bSide >= 0 ? new FixVec2(refDir.Z, -refDir.X) : new FixVec2(-refDir.Z, refDir.X);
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

                t.Vel = MoveTowardsVec(t.Vel, steerDir * desiredSpeed, accel * dt);
                if (t.Vel.Length() > Fix32.FromMilli(550))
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

        private void ApplyHullSteeringAndDriveFast(
            int selfId,
            ref TankState t,
            bool wantsMove,
            FixVec2 moveDir,
            Fix32 dt,
            Fix32 forestTurnScale,
            ref sbyte bSide,
            ref byte bHold)
        {
            Fix32 comfortDist = Map.HasBuildings ? Fix32.FromMilli(10500) : Fix32.FromMilli(14500);
            Fix32 sepRadius = Map.HasBuildings ? Fix32.FromMilli(11500) : Fix32.FromMilli(15500);
            Fix32 wreckSep = Fix32.FromMilli(5800);
            Fix32 yawDeadband = Fix32.FromMilli(35);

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

                long sepRadSq = (long)sepRadius.Raw * sepRadius.Raw;
                long txRaw = t.Pos.X.Raw;
                long tzRaw = t.Pos.Z.Raw;
                int w = Spatial.Width;
                Spatial.GetCellBounds(t.Pos, sepRadius, out int minX, out int maxX, out int minZ, out int maxZ);

                for (int cz = minZ; cz <= maxZ; cz++)
                {
                    int row = cz * w;
                    for (int cx = minX; cx <= maxX; cx++)
                    {
                        int otherId = Spatial.GetTankHead(row + cx);
                        while (otherId != -1)
                        {
                            if (otherId != selfId)
                            {
                                ref readonly TankState ot = ref Tanks[otherId];
                                long dx = txRaw - ot.Pos.X.Raw;
                                long dz = tzRaw - ot.Pos.Z.Raw;
                                long dSq = dx * dx + dz * dz;
                                if (dSq > 0 && dSq <= sepRadSq)
                                {
                                    Fix32 d = Fix32.FromRaw((int)Fix32.Sqrt64((ulong)dSq));
                                    FixVec2 diff = new FixVec2(Fix32.FromRaw((int)dx), Fix32.FromRaw((int)dz));
                                    if (ot.Alive == 0)
                                    {
                                        if (d < wreckSep)
                                        {
                                            Fix32 wt = (wreckSep - d) / wreckSep;
                                            Fix32 w2 = wt * wt;
                                            FixVec2 away = diff / d;
                                            FixVec2 t1 = new FixVec2(-away.Z, away.X);
                                            FixVec2 t2 = new FixVec2(away.Z, -away.X);
                                            FixVec2 tangent = FixVec2.Dot(t1, refDir) >= Fix32.Zero ? t1 : t2;
                                            sepForce = sepForce + away * (w2 * Fix32.FromMilli(900)) + tangent * (wt * Fix32.FromMilli(1100));
                                        }
                                    }
                                    else if (d < comfortDist)
                                    {
                                        FixVec2 away = diff / d;
                                        FixVec2 toOther = -away;
                                        Fix32 aheadDot = FixVec2.Dot(refDir, toOther);
                                        FixVec2 otherFwd = FixVec2.FromDirAngle(ot.HullAngle);
                                        Fix32 headingDot = FixVec2.Dot(refDir, otherFwd);
                                        Fix32 otherSpd = ot.Vel.Length();
                                        bool otherMoving = otherSpd > Fix32.FromMilli(500);
                                        bool sameDirAlly = ot.Team == t.Team && headingDot > Fix32.FromMilli(450) && otherMoving;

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

                                        Fix32 wt = (comfortDist - d) / comfortDist;
                                        Fix32 w2 = wt * wt;
                                        sepForce = sepForce + away * (w2 * ((sameDirAlly && aheadDot > Fix32.FromMilli(680)) ? Fix32.FromMilli(850) : Fix32.FromMilli(1650)));

                                        if (headingDot < -Fix32.FromMilli(250) && aheadDot > Fix32.Zero)
                                        {
                                            FixVec2 passRight = new FixVec2(away.Z, -away.X);
                                            sepForce = sepForce + passRight * (wt * Fix32.FromMilli(850));
                                        }
                                        else if (aheadDot > Fix32.FromMilli(550) && d < Fix32.FromMilli(13500) &&
                                                 (!otherMoving || (ot.Team == t.Team && otherSpd < (maxAllowedSpeed * Fix32.FromMilli(850)))))
                                        {
                                            FixVec2 sideDir;
                                            if (t.TacticalRole == 1) sideDir = new FixVec2(refDir.Z, -refDir.X);
                                            else if (t.TacticalRole == 2) sideDir = new FixVec2(-refDir.Z, refDir.X);
                                            else if (Map.HasBuildings)
                                            {
                                                if (bHold == 0 || bSide == 0)
                                                {
                                                    Fix32 cross = refDir.X * toOther.Z - refDir.Z * toOther.X;
                                                    bSide = Fix32.Abs(cross) < Fix32.FromMilli(80)
                                                        ? (sbyte)(otherId < selfId ? 1 : -1)
                                                        : (sbyte)(cross >= Fix32.Zero ? 1 : -1);
                                                    bHold = 18;
                                                }
                                                sideDir = bSide >= 0 ? new FixVec2(refDir.Z, -refDir.X) : new FixVec2(-refDir.Z, refDir.X);
                                            }
                                            else
                                            {
                                                Fix32 cross = refDir.X * toOther.Z - refDir.Z * toOther.X;
                                                if (Fix32.Abs(cross) < Fix32.FromMilli(80))
                                                    sideDir = (otherId < selfId) ? new FixVec2(refDir.Z, -refDir.X) : new FixVec2(-refDir.Z, refDir.X);
                                                else
                                                    sideDir = cross >= Fix32.Zero ? new FixVec2(refDir.Z, -refDir.X) : new FixVec2(-refDir.Z, refDir.X);
                                            }
                                            sepForce = sepForce + sideDir * (wt * Fix32.FromMilli(1050));
                                        }
                                    }
                                }
                            }
                            otherId = Spatial.GetTankNext(otherId);
                        }
                    }
                }

                Fix32 probeDist = Fix32.FromMilli(4800);
                Fix32 probeAngle = Fix32.FromMilli(524);
                FixVec2 leftProbe = t.Pos + FixVec2.FromDirAngle(t.HullAngle + probeAngle) * probeDist;
                FixVec2 rightProbe = t.Pos + FixVec2.FromDirAngle(t.HullAngle - probeAngle) * probeDist;
                bool allowWadeProbe = Map.HasBuildings && Config.AllowTankWading;
                bool leftWall = Map.IsRawStaticBlocked(Map.WorldToCellX(leftProbe.X), Map.WorldToCellZ(leftProbe.Z), Map.HasBuildings && allowWadeProbe);
                bool rightWall = Map.IsRawStaticBlocked(Map.WorldToCellX(rightProbe.X), Map.WorldToCellZ(rightProbe.Z), Map.HasBuildings && allowWadeProbe);
                if (leftWall != rightWall)
                {
                    FixVec2 hullRight = new FixVec2(hullFwd.Z, -hullFwd.X);
                    sepForce = sepForce + (leftWall ? hullRight : -hullRight) * Fix32.FromMilli(650);
                }

                if (Map.HasBuildings && (wallContactTicks[selfId] > 0 || Map.IsStaticBlocked(Map.WorldToCellX(t.Pos.X), Map.WorldToCellZ(t.Pos.Z), allowWadeProbe)))
                    sepForce = sepForce * Fix32.FromMilli(350);

                Fix32 backComp = FixVec2.Dot(sepForce, refDir);
                Fix32 maxBack = -Fix32.FromMilli(550);
                if (backComp < maxBack)
                    sepForce = sepForce - refDir * (backComp - maxBack);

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

                if (t.OrderType == OrderType.Move || t.OrderType == OrderType.AttackMove)
                {
                    Fix32 distToSlot = FixVec2.Distance(t.Pos, t.AssignedGoalPos);
                    if (distToSlot < Fix32.FromInt(10))
                    {
                        Fix32 brakeDist = Fix32.Max(Fix32.Zero, distToSlot - Fix32.FromMilli(400));
                        Fix32 arrivalCap = Fix32.Sqrt(Config.TankDecel * 2 * brakeDist);
                        desiredSpeed = Fix32.Min(desiredSpeed, Fix32.Max(Fix32.FromMilli(1200), arrivalCap));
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

        private void StepMoveOrderPathingFast(
            int selfId,
            ref TankState t,
            out bool wantsMove,
            out FixVec2 moveDir,
            bool allowOrderCompletion,
            Fix32? overrideArrivalRadius,
            byte selfWallContact)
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
                IsBlockedBySettledAllyFast(selfId, t.Pos, t.AssignedGoalPos, distToSlot))
            {
                t.OrderType = OrderType.None;
                t.HomePos = t.Pos;
                t.Arrived = 1;
                return;
            }

            t.ProgressCheckTicks++;
            if (t.ProgressCheckTicks >= 20)
            {
                Fix32 moved = FixVec2.Distance(t.Pos, t.LastProgressPos);
                bool improvedBest = distToSlot <= t.BestSlotDist - Fix32.Half;
                if (improvedBest) t.BestSlotDist = distToSlot;
                t.LastProgressPos = t.Pos;
                t.ProgressCheckTicks = 0;

                Fix32 distToOrder = FixVec2.Distance(t.Pos, t.OrderTargetPos);
                Fix32 outerLimit = Fix32.Min(settleRad + Fix32.FromInt(12), Fix32.FromInt(58));
                bool coreNear = distToSlot <= Fix32.FromInt(24) || distToOrder <= Fix32.FromInt(24);
                bool midNear = !coreNear && distToOrder <= settleRad && HasSettledAllyNearFast(selfId, t.Pos, Fix32.FromInt(18));
                bool outerQueue = !coreNear && !midNear && distToOrder <= outerLimit && HasSettledAllyNearFast(selfId, t.Pos, Fix32.FromInt(18));
                if ((!improvedBest || moved < Fix32.Half) && (coreNear || midNear || outerQueue))
                {
                    t.StuckTicks += 20;
                    int stuckLimit = (Map.HasBuildings && coreNear && selfWallContact > 0) ? 40 : (coreNear ? 60 : (midNear ? 80 : 120));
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
            bool allowDirectCheck = distToSlot <= Fix32.FromInt(16) || ((selfId & 3) == (CurrentTick & 3));
            if (allowDirectCheck &&
                ((distToSlot <= slotDirectDist && Map.HasClearWalkLine(t.Pos, t.AssignedGoalPos)) ||
                 (distToSlot <= slotDirectDist && Map.HasClearWalkLine(t.Pos, t.AssignedGoalPos, avoidForest: true))))
            {
                moveDir = (t.AssignedGoalPos - t.Pos).Normalized();
            }
            else
            {
                FixVec2 flowGoal = t.FlowGoalPos.LengthSqRaw() > 0 ? t.FlowGoalPos : t.OrderTargetPos;
                int gx = Map.WorldToCellX(flowGoal.X);
                int gz = Map.WorldToCellZ(flowGoal.Z);
                bool allowWade = t.Kind == UnitKind.Tank && Config.AllowTankWading;
                FlowField ff = FlowFields.TryGetCached(gx, gz, allowWade);
                if (ff != null)
                {
                    moveDir = ff.SampleDirection(Map, t.Pos);
                    if (moveDir.LengthSqRaw() == 0 && !(Map.WorldToCellX(t.Pos.X) == ff.GoalX && Map.WorldToCellZ(t.Pos.Z) == ff.GoalZ))
                    {
                        FlowField sf = FlowFields.TryGetCachedStaticOnly(gx, gz);
                        if (sf != null) moveDir = sf.SampleDirection(Map, t.Pos);
                    }
                }
                if (Map.HasBuildings && distToSlot > arrRad &&
                    (moveDir.LengthSqRaw() == 0 || (FixVec2.Distance(t.Pos, flowGoal) <= Fix32.FromInt(16) && !Map.HasClearWalkLine(t.Pos, t.AssignedGoalPos))))
                {
                    FlowField slotFf = FlowFields.TryGetCached(Map.WorldToCellX(t.AssignedGoalPos.X), Map.WorldToCellZ(t.AssignedGoalPos.Z), allowWade);
                    if (slotFf != null)
                    {
                        FixVec2 slotDir = slotFf.SampleDirection(Map, t.Pos);
                        if (slotDir.LengthSqRaw() > 0) moveDir = slotDir;
                    }
                }
                if (t.HasTacticalAnchor != 0 && t.TacticalRole != 0 && moveDir.LengthSqRaw() > 0)
                {
                    FixVec2 flankSide = t.TacticalRole == 1 ? new FixVec2(moveDir.Z, -moveDir.X) : new FixVec2(-moveDir.Z, moveDir.X);
                    FixVec2 biased = (moveDir + flankSide * Fix32.FromMilli(480)).Normalized();
                    FixVec2 probe = t.Pos + biased * Fix32.FromInt(6);
                    if (!Map.IsBlocked(Map.WorldToCellX(probe.X), Map.WorldToCellZ(probe.Z), allowWade))
                        moveDir = biased;
                }
                if (moveDir.LengthSqRaw() == 0)
                    moveDir = (t.AssignedGoalPos - t.Pos).Normalized();
            }
        }

        private bool IsAllyTooCloseFast(int selfId, FixVec2 pos, Team team, Fix32 radius)
        {
            Spatial.GetCellBounds(pos, radius, out int minX, out int maxX, out int minZ, out int maxZ);
            long rSq = (long)radius.Raw * radius.Raw;
            long px = pos.X.Raw;
            long pz = pos.Z.Raw;
            int w = Spatial.Width;
            for (int cz = minZ; cz <= maxZ; cz++)
            {
                int row = cz * w;
                for (int cx = minX; cx <= maxX; cx++)
                {
                    int oid = Spatial.GetTeamAliveHead(team, row + cx);
                    while (oid != -1)
                    {
                        if (oid != selfId)
                        {
                            ref readonly SpatialUnit u = ref Spatial.GetUnit(oid);
                            long dx = px - u.PosX;
                            long dz = pz - u.PosZ;
                            if (dx * dx + dz * dz <= rSq) return true;
                        }
                        oid = Spatial.GetTeamAliveNext(oid);
                    }
                }
            }
            return false;
        }

        private bool IsQueuedBehindAllyFast(int selfId, FixVec2 pos, FixVec2 enemyPos, Team team)
        {
            FixVec2 toEnemy = enemyPos - pos;
            Fix32 enemyDist = toEnemy.Length();
            if (enemyDist <= Fix32.FromInt(4)) return false;
            FixVec2 toEnemyDir = toEnemy / enemyDist;
            Fix32 checkR = Fix32.FromInt(16);
            long rSq = (long)checkR.Raw * checkR.Raw;
            Fix32 coneDot = Fix32.FromMilli(720);
            Spatial.GetCellBounds(pos, checkR, out int minX, out int maxX, out int minZ, out int maxZ);
            int w = Spatial.Width;
            for (int cz = minZ; cz <= maxZ; cz++)
            {
                int row = cz * w;
                for (int cx = minX; cx <= maxX; cx++)
                {
                    int oid = Spatial.GetTeamAliveHead(team, row + cx);
                    while (oid != -1)
                    {
                        if (oid != selfId)
                        {
                            ref readonly SpatialUnit u = ref Spatial.GetUnit(oid);
                            long dx = (long)u.PosX - pos.X.Raw;
                            long dz = (long)u.PosZ - pos.Z.Raw;
                            if (dx * dx + dz * dz <= rSq)
                            {
                                FixVec2 toAlly = new FixVec2(Fix32.FromRaw((int)dx), Fix32.FromRaw((int)dz));
                                Fix32 dAlly = toAlly.Length();
                                if (dAlly > Fix32.Epsilon && dAlly < enemyDist - Fix32.FromInt(2) &&
                                    FixVec2.Dot(toAlly / dAlly, toEnemyDir) > coneDot)
                                    return true;
                            }
                        }
                        oid = Spatial.GetTeamAliveNext(oid);
                    }
                }
            }
            return false;
        }

        private bool HasSettledAllyNearFast(int selfId, FixVec2 pos, Fix32 radius)
        {
            Spatial.GetCellBounds(pos, radius, out int minX, out int maxX, out int minZ, out int maxZ);
            long rSq = (long)radius.Raw * radius.Raw;
            int w = Spatial.Width;
            for (int cz = minZ; cz <= maxZ; cz++)
            {
                int row = cz * w;
                for (int cx = minX; cx <= maxX; cx++)
                {
                    int oid = Spatial.GetAllHead(row + cx);
                    while (oid != -1)
                    {
                        if (oid != selfId)
                        {
                            ref readonly SpatialUnit u = ref Spatial.GetUnit(oid);
                            if (u.Alive != 0 && (u.Flags & SpatialGrid.FlagArrived) != 0)
                            {
                                long dx = (long)u.PosX - pos.X.Raw;
                                long dz = (long)u.PosZ - pos.Z.Raw;
                                if (dx * dx + dz * dz <= rSq) return true;
                            }
                        }
                        oid = Spatial.GetAllNext(oid);
                    }
                }
            }
            return false;
        }

        private bool IsBlockedBySettledAllyFast(int selfId, FixVec2 pos, FixVec2 goalPos, Fix32 distToGoal)
        {
            Fix32 checkR = Fix32.FromMilli(10200);
            Spatial.GetCellBounds(pos, checkR, out int minX, out int maxX, out int minZ, out int maxZ);
            long rSq = (long)checkR.Raw * checkR.Raw;
            int w = Spatial.Width;
            for (int cz = minZ; cz <= maxZ; cz++)
            {
                int row = cz * w;
                for (int cx = minX; cx <= maxX; cx++)
                {
                    int oid = Spatial.GetAllHead(row + cx);
                    while (oid != -1)
                    {
                        if (oid != selfId)
                        {
                            ref readonly SpatialUnit u = ref Spatial.GetUnit(oid);
                            if (u.Alive != 0 && (u.Flags & SpatialGrid.FlagArrived) != 0)
                            {
                                long dx = (long)u.PosX - pos.X.Raw;
                                long dz = (long)u.PosZ - pos.Z.Raw;
                                if (dx * dx + dz * dz <= rSq &&
                                    FixVec2.Distance(new FixVec2(Fix32.FromRaw(u.PosX), Fix32.FromRaw(u.PosZ)), goalPos) < distToGoal)
                                    return true;
                            }
                        }
                        oid = Spatial.GetAllNext(oid);
                    }
                }
            }
            return false;
        }

        private void ComputeUnqueuedFlankDirFast(int selfId, FixVec2 pos, FixVec2 enemyPos, Team team, byte tacticalRole, out bool wantsMove, out FixVec2 moveDir)
        {
            FixVec2 toEnemy = enemyPos - pos;
            FixVec2 toEnemyDir = toEnemy.LengthSqRaw() > 0 ? toEnemy.Normalized() : new FixVec2(Fix32.One, Fix32.Zero);
            FixVec2 ccw = new FixVec2(-toEnemyDir.Z, toEnemyDir.X);
            FixVec2 cw = new FixVec2(toEnemyDir.Z, -toEnemyDir.X);

            FixVec2 chosen;
            if (tacticalRole == 1) chosen = cw;
            else if (tacticalRole == 2) chosen = ccw;
            else
            {
                FixVec2 crowdOffset = FixVec2.Zero;
                Fix32 rad = Fix32.FromInt(12);
                long rSq = (long)rad.Raw * rad.Raw;
                Spatial.GetCellBounds(pos, rad, out int minX, out int maxX, out int minZ, out int maxZ);
                int w = Spatial.Width;
                for (int cz = minZ; cz <= maxZ; cz++)
                {
                    int row = cz * w;
                    for (int cx = minX; cx <= maxX; cx++)
                    {
                        int oid = Spatial.GetTeamAliveHead(team, row + cx);
                        while (oid != -1)
                        {
                            if (oid != selfId)
                            {
                                ref readonly SpatialUnit u = ref Spatial.GetUnit(oid);
                                long dx = (long)u.PosX - pos.X.Raw;
                                long dz = (long)u.PosZ - pos.Z.Raw;
                                if (dx * dx + dz * dz <= rSq)
                                    crowdOffset = crowdOffset + new FixVec2(Fix32.FromRaw((int)dx), Fix32.FromRaw((int)dz));
                            }
                            oid = Spatial.GetTeamAliveNext(oid);
                        }
                    }
                }
                chosen = crowdOffset.LengthSqRaw() > 0
                    ? (FixVec2.Dot(crowdOffset, ccw) <= Fix32.Zero ? ccw : cw)
                    : ((selfId % 2 == 0) ? ccw : cw);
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

        private void ResolveCollisionsMassScale()
        {
            if (Map.HasBuildings)
            {
                for (int i = 0; i < TankCount; i++)
                    if (wallContactTicks[i] > 0) wallContactTicks[i]--;
            }

            Fix32 minDist = Fix32.FromMilli(5850);
            Fix32 deepDist = Fix32.FromMilli(5350);
            Fix32 wreckMinDist = Fix32.FromMilli(3800);
            Fix32 tankQueryR = minDist + Fix32.One;
            Fix32 infQueryR = Fix32.FromMilli(4400);
            bool usePar = Config.EnableParallel && TankCount >= 128;
            int chunks = (TankCount + ChunkSize - 1) / ChunkSize;

            for (int iter = 0; iter < 2; iter++)
            {
                Spatial.Rebuild(Tanks, TankCount);

                if (usePar)
                {
                    Parallel.For(0, chunks, cIdx =>
                    {
                        int start = cIdx * ChunkSize;
                        int end = Math.Min(TankCount, start + ChunkSize);
                        for (int i = start; i < end; i++)
                            ComputeCollisionWorker(i, minDist, deepDist, wreckMinDist, tankQueryR, infQueryR);
                    });
                }
                else
                {
                    for (int i = 0; i < TankCount; i++)
                        ComputeCollisionWorker(i, minDist, deepDist, wreckMinDist, tankQueryR, infQueryR);
                }

                for (int i = 0; i < TankCount; i++)
                {
                    if (Tanks[i].Alive == 0 || Tanks[i].Kind == UnitKind.Drone) continue;
                    Tanks[i].Pos = nextPos[i];
                    Tanks[i].Vel = nextVel[i];
                    Tanks[i].HullAngle = nextHullAngle[i];
                    wallContactTicks[i] = nextWallContact[i];
                }
            }
        }

        private void ComputeCollisionWorker(int i, Fix32 minDist, Fix32 deepDist, Fix32 wreckMinDist, Fix32 tankQueryR, Fix32 infQueryR)
        {
            TankState tk = Tanks[i];
            if (tk.Alive == 0 || tk.Kind == UnitKind.Drone) return;

            bool iAirBike = tk.MountedBikeId >= 0 && tk.MountedBikeId < BikeCount && Bikes[tk.MountedBikeId].Airborne != 0;
            bool iIsTank = tk.Kind == UnitKind.Tank;
            bool iStopped = tk.OrderType == OrderType.None && tk.Vel.LengthSqRaw() == 0;
            Fix32 qRad = iIsTank ? tankQueryR : infQueryR;

            Spatial.GetCellBounds(tk.Pos, qRad, out int minX, out int maxX, out int minZ, out int maxZ);
            int w = Spatial.Width;
            long ixRaw = tk.Pos.X.Raw;
            long izRaw = tk.Pos.Z.Raw;

            long pushX = 0;
            long pushZ = 0;
            bool anyTankDeep = false;
            bool anyWreck = false;
            Fix32 velDampScale = Fix32.One;

            for (int cz = minZ; cz <= maxZ; cz++)
            {
                int row = cz * w;
                for (int cx = minX; cx <= maxX; cx++)
                {
                    int j = Spatial.GetAllHead(row + cx);
                    while (j != -1)
                    {
                        if (j != i)
                        {
                            ref readonly SpatialUnit ju = ref Spatial.GetUnit(j);
                            if (ju.Kind != (byte)UnitKind.Drone && (ju.Alive != 0 || ju.Kind == (byte)UnitKind.Tank))
                            {
                                bool jIsTank = ju.Kind == (byte)UnitKind.Tank;
                                bool jIsWreck = ju.Alive == 0;
                                if (iAirBike && !jIsTank) { j = Spatial.GetAllNext(j); continue; }
                                bool jAirBike = (ju.Flags & SpatialGrid.FlagMountedBike) != 0 && Tanks[j].MountedBikeId >= 0 && Bikes[Tanks[j].MountedBikeId].Airborne != 0;
                                if ((iAirBike || jAirBike) && (iIsTank || jIsTank) && (iAirBike ? tk.Altitude : Tanks[j].Altitude) >= Fix32.FromMilli(2000))
                                {
                                    j = Spatial.GetAllNext(j);
                                    continue;
                                }

                                bool bothTanks = iIsTank && jIsTank;
                                Fix32 ri = bothTanks ? GetUnitRadius(tk.Kind) : (iIsTank ? Fix32.FromMilli(2650) : ((tk.MountedBikeId >= 0) ? Fix32.FromMilli(1100) : GetUnitRadius(tk.Kind)));
                                Fix32 rj = bothTanks
                                    ? (jIsWreck ? Fix32.FromMilli(3800) : GetUnitRadius((UnitKind)ju.Kind))
                                    : (jIsWreck ? Fix32.FromMilli(3200) : (jIsTank ? Fix32.FromMilli(2650) : ((ju.Flags & SpatialGrid.FlagMountedBike) != 0 ? Fix32.FromMilli(1100) : GetUnitRadius((UnitKind)ju.Kind))));
                                Fix32 pairMin = bothTanks ? (jIsWreck ? wreckMinDist : minDist) : (ri + rj);
                                long pairMinSq = (long)pairMin.Raw * pairMin.Raw;

                                long dx = ixRaw - ju.PosX;
                                long dz = izRaw - ju.PosZ;
                                long dSq = dx * dx + dz * dz;
                                if (dSq < pairMinSq)
                                {
                                    FixVec2 normal;
                                    Fix32 dist;
                                    if (dSq == 0)
                                    {
                                        normal = new FixVec2(i < j ? Fix32.One : -Fix32.One, Fix32.Zero);
                                        dist = Fix32.Zero;
                                    }
                                    else
                                    {
                                        dist = Fix32.FromRaw((int)Fix32.Sqrt64((ulong)dSq));
                                        normal = new FixVec2(Fix32.FromRaw((int)dx) / dist, Fix32.FromRaw((int)dz) / dist);
                                    }

                                    Fix32 overlap = pairMin - dist;
                                    if (!bothTanks)
                                    {
                                        Fix32 stepPush = Fix32.Min(overlap, Fix32.FromMilli(350));
                                        Fix32 share = (!iIsTank && (jIsWreck || jIsTank)) ? stepPush : (iIsTank && !jIsTank ? Fix32.Zero : (stepPush / 2));
                                        if (share.Raw > 0)
                                        {
                                            pushX += ((long)normal.X.Raw * share.Raw) >> Fix32.Shift;
                                            pushZ += ((long)normal.Z.Raw * share.Raw) >> Fix32.Shift;
                                            Fix32 vn = FixVec2.Dot(tk.Vel, normal);
                                            if (vn < Fix32.Zero) tk.Vel = tk.Vel - normal * vn;
                                        }
                                    }
                                    else
                                    {
                                        if (dist < deepDist) anyTankDeep = true;
                                        if (jIsWreck) anyWreck = true;
                                        bool jStopped = jIsWreck || (Tanks[j].OrderType == OrderType.None && Tanks[j].Vel.LengthSqRaw() == 0);
                                        if (!(iStopped && jStopped && overlap <= Fix32.FromMilli(150)))
                                        {
                                            Fix32 share = jIsWreck ? overlap : ((iStopped && !jStopped) ? Fix32.Zero : ((!iStopped && jStopped) ? overlap : (overlap / 2)));
                                            if (share.Raw > 0)
                                            {
                                                pushX += ((long)normal.X.Raw * share.Raw) >> Fix32.Shift;
                                                pushZ += ((long)normal.Z.Raw * share.Raw) >> Fix32.Shift;
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        j = Spatial.GetAllNext(j);
                    }
                }
            }

            if (pushX != 0 || pushZ != 0)
            {
                FixVec2 rawPush = new FixVec2(
                    Fix32.FromRaw((int)Math.Max(int.MinValue + 1, Math.Min(int.MaxValue - 1, pushX))),
                    Fix32.FromRaw((int)Math.Max(int.MinValue + 1, Math.Min(int.MaxValue - 1, pushZ))));

                if (iIsTank)
                {
                    bool nearWall = Map.HasBuildings && wallContactTicks[i] > 0;
                    ApplyTrackConstrainedPush(ref tk, rawPush, iStopped, anyTankDeep, anyWreck, nearBuildingWall: nearWall);
                }
                else
                {
                    Fix32 maxInfPush = Fix32.FromMilli(600);
                    if (rawPush.LengthSqRaw() > (long)maxInfPush.Raw * maxInfPush.Raw)
                        rawPush = rawPush.Normalized() * maxInfPush;
                    tk.Pos = tk.Pos + rawPush;
                }
            }
            if (velDampScale.Raw < Fix32.OneRaw)
                tk.Vel = tk.Vel * velDampScale;

            bool allowWade = iIsTank && Config.AllowTankWading;
            Fix32 unitRad = tk.MountedBikeId >= 0 ? Fix32.FromMilli(1100) : GetUnitRadius(tk.Kind);
            ResolveMapObstaclePush(ref tk.Pos, ref tk.Vel, unitRad, iStopped, allowWade, out bool hitWall);

            nextPos[i] = tk.Pos;
            nextVel[i] = tk.Vel;
            nextHullAngle[i] = tk.HullAngle;
            nextWallContact[i] = (hitWall && Map.HasBuildings) ? (byte)5 : wallContactTicks[i];
        }

        private void StepPostCollisionWorker(int i)
        {
            if (Tanks[i].Alive != 0)
            {
                Fix32 maxTickStep = Config.TankSpeed * Config.TickDt * 2 + Fix32.FromMilli(200);
                long maxSq = (long)maxTickStep.Raw * maxTickStep.Raw;
                Fix32 r = GetUnitRadius(Tanks[i].Kind);
                Fix32 minX = Map.OriginX + r;
                Fix32 maxX = Map.OriginX + Map.CellSize * Map.Width - r;
                Fix32 minZ = Map.OriginZ + r;
                Fix32 maxZ = Map.OriginZ + Map.CellSize * Map.Height - r;

                FixVec2 delta = Tanks[i].Pos - preStepPos[i];
                if (delta.LengthSqRaw() > maxSq)
                    Tanks[i].Pos = preStepPos[i] + delta.Normalized() * maxTickStep;
                Tanks[i].Pos.X = Fix32.Clamp(Tanks[i].Pos.X, minX, maxX);
                Tanks[i].Pos.Z = Fix32.Clamp(Tanks[i].Pos.Z, minZ, maxZ);

                if (bypassHoldTicks[i] > 0) bypassHoldTicks[i]--;

                ref TankState t = ref Tanks[i];
                if (t.Kind != UnitKind.Drone && !(t.Kind == UnitKind.Tank && !Map.HasBuildings))
                {
                    if (t.MountedBikeId >= 0 && t.MountedBikeId < BikeCount && Bikes[t.MountedBikeId].Airborne != 0)
                    {
                        prevStepDelta[i] = t.Pos - preStepPos[i];
                        oscWindowAnchor[i] = t.Pos;
                        oscPathAccum[i] = Fix32.Zero;
                        oscWindowTick[i] = 0;
                        oscReversalCount[i] = 0;
                    }
                    else
                    {
                        FixVec2 curDelta = t.Pos - preStepPos[i];
                        Fix32 curLen = curDelta.Length();
                        oscPathAccum[i] = oscPathAccum[i] + curLen;
                        Fix32 prevLen = prevStepDelta[i].Length();
                        if (prevLen > Fix32.FromMilli(40) && curLen > Fix32.FromMilli(40))
                        {
                            if (FixVec2.Dot(prevStepDelta[i], curDelta) < -(prevLen * curLen) / 4 && oscReversalCount[i] < 250)
                                oscReversalCount[i]++;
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
                            bool isPinned = !isOscillating && t.Kind != UnitKind.Tank && t.OrderType != OrderType.None &&
                                calmHoldTicks[i] == 0 && netDisp < Fix32.FromMilli(350) && distToSlot > Fix32.FromInt(3);

                            if ((isOscillating || isPinned) && t.OrderType != OrderType.None && calmHoldTicks[i] == 0 && t.MountedBikeId < 0)
                            {
                                if (t.OrderType == OrderType.Move &&
                                    (distToSlot <= Fix32.FromInt(16) ||
                                     (distToOrder <= Fix32.FromInt(24) && HasSettledAllyNearFast(i, t.Pos, Fix32.FromInt(16)))))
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

                            oscWindowTick[i] = 0;
                            oscWindowAnchor[i] = t.Pos;
                            oscPathAccum[i] = Fix32.Zero;
                            oscReversalCount[i] = 0;
                        }
                    }
                }
            }

            CaptureSnapshot(i, ref CurrTankSnapshots[i]);
        }
    }
}
