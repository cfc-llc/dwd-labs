using System;
using System.Collections.Generic;

namespace Dwd.SimCore
{
    /// <summary>
    /// Engine-independent deterministic 20 Hz RTS simulation world.
    /// Command-in / Pull-Snapshot-out / Event-buffer-out.
    /// </summary>
    public sealed class SimWorld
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

        public ProjectileState[] Projectiles { get; private set; }
        public int MaxProjectiles => Projectiles.Length;

        public TankSnapshot[] PrevTankSnapshots { get; private set; }
        public TankSnapshot[] CurrTankSnapshots { get; private set; }
        public ProjectileSnapshot[] PrevProjectileSnapshots { get; private set; }
        public ProjectileSnapshot[] CurrProjectileSnapshots { get; private set; }

        private readonly List<SimCommand> commandQueue = new List<SimCommand>(128);
        private readonly List<SimEvent> eventBuffer = new List<SimEvent>(128);
        private readonly int[] queryBuffer = new int[256];
        private readonly FixVec2[] rawSlotBuffer = new FixVec2[128];
        private readonly FixVec2[] slotBuffer = new FixVec2[128];
        private readonly FixVec2[] preStepPos;
        private int nextCommandSeq = 1;

        public SimWorld(SimMapGrid map, SimConfig config, uint seed = 0x13579BDFu, int maxTanks = 128, int maxProjectiles = 256)
        {
            Map = map ?? throw new ArgumentNullException(nameof(map));
            Config = config;
            Rng = new SimRng(seed);

            FlowFields = new FlowFieldCache(Map);
            Fix32 worldW = Map.CellSize * Map.Width;
            Fix32 worldH = Map.CellSize * Map.Height;
            Spatial = new SpatialGrid(Map.OriginX, Map.OriginZ, worldW, worldH, Fix32.FromInt(10), maxTanks);

            Tanks = new TankState[maxTanks];
            preStepPos = new FixVec2[maxTanks];
            PrevTankSnapshots = new TankSnapshot[maxTanks];
            CurrTankSnapshots = new TankSnapshot[maxTanks];

            Projectiles = new ProjectileState[maxProjectiles];
            PrevProjectileSnapshots = new ProjectileSnapshot[maxProjectiles];
            CurrProjectileSnapshots = new ProjectileSnapshot[maxProjectiles];
            for (int i = 0; i < maxProjectiles; i++) Projectiles[i].Id = i;

            LastStateHash = ComputeStateHash();
        }

        public int SpawnTank(Team team, FixVec2 pos, Fix32 facingRad)
        {
            if (TankCount >= Tanks.Length) throw new InvalidOperationException("Tank capacity exceeded");
            int id = TankCount++;
            int cx = Map.WorldToCellX(pos.X);
            int cz = Map.WorldToCellZ(pos.Z);
            if (Map.IsBlocked(cx, cz) && Map.FindNearestWalkableCell(cx, cz, 20, out int wx, out int wz))
            {
                pos = Map.CellCenterWorld(wx, wz);
            }

            Fix32 normAng = Fix32.NormalizeAngle(facingRad);
            Tanks[id] = new TankState
            {
                Id = id,
                Team = team,
                Alive = 1,
                Pos = pos,
                Vel = FixVec2.Zero,
                HullAngle = normAng,
                TurretAngle = normAng,
                Hp = Config.TankMaxHp,
                MaxHp = Config.TankMaxHp,
                ReloadTicks = 0,
                OrderType = OrderType.None,
                OrderTargetPos = pos,
                AssignedGoalPos = pos,
                HomePos = pos,
                OrderTargetId = -1,
                LastAttackerId = -1,
                TrackDist = Fix32.Zero,
                Arrived = 1,
                StuckTicks = 0,
                LastProgressPos = pos,
                ProgressCheckTicks = 0
            };

            CaptureSnapshot(id, ref PrevTankSnapshots[id]);
            CaptureSnapshot(id, ref CurrTankSnapshots[id]);
            LastStateHash = ComputeStateHash();
            return id;
        }

        public void EnqueueCommand(SimCommand cmd)
        {
            if (cmd.ExecuteTick <= CurrentTick)
                cmd.ExecuteTick = CurrentTick + Config.CommandDelayTicks;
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
            // Save previous snapshots for frame interpolation
            for (int i = 0; i < TankCount; i++)
                PrevTankSnapshots[i] = CurrTankSnapshots[i];
            for (int i = 0; i < Projectiles.Length; i++)
                PrevProjectileSnapshots[i] = CurrProjectileSnapshots[i];

            for (int i = 0; i < TankCount; i++)
                preStepPos[i] = Tanks[i].Pos;

            Spatial.Rebuild(Tanks, TankCount);
            ExecuteDueCommands();
            UpdateTanks();
            ResolveCollisions();
            EnforceMaxTickDisplacement();
            UpdateProjectiles();

            CurrentTick++;

            for (int i = 0; i < TankCount; i++)
                CaptureSnapshot(i, ref CurrTankSnapshots[i]);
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

                    Fix32 groupSettle = Fix32.Max(
                        Fix32.FromInt(18),
                        Config.GroupSlotSpacing * (Fix32.Sqrt(Fix32.FromInt(validCount)) * Fix32.FromMilli(750) + Fix32.One));

                    OrderType assignedOrder = cmd.Type == CommandType.AttackMove ? OrderType.AttackMove : OrderType.Move;
                    FlowFields.AssignGroupSlotsMatched(cmd.TargetPos, Tanks, queryBuffer, validCount, Config.GroupSlotSpacing, CurrentTick, rawSlotBuffer, slotBuffer);
                    for (int i = 0; i < validCount; i++)
                    {
                        int uid = queryBuffer[i];
                        ref TankState t = ref Tanks[uid];
                        t.OrderType = assignedOrder;
                        t.OrderTargetPos = cmd.TargetPos;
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
                    }
                }
                else if (cmd.Type == CommandType.AttackUnit)
                {
                    int targetId = cmd.TargetUnitId;
                    if (targetId < 0 || targetId >= TankCount || Tanks[targetId].Alive == 0) continue;
                    for (int i = 0; i < cmd.UnitIds.Length; i++)
                    {
                        int uid = cmd.UnitIds[i];
                        if (uid < 0 || uid >= TankCount || Tanks[uid].Alive == 0 || Tanks[uid].Team != cmd.Team) continue;
                        if (Tanks[targetId].Team == cmd.Team) continue;
                        ref TankState t = ref Tanks[uid];
                        t.OrderType = OrderType.AttackUnit;
                        t.OrderTargetId = targetId;
                        t.LastAttackerId = -1;
                        t.Arrived = 0;
                        t.StuckTicks = 0;
                    }
                }
                else if (cmd.Type == CommandType.Stop)
                {
                    for (int i = 0; i < cmd.UnitIds.Length; i++)
                    {
                        int uid = cmd.UnitIds[i];
                        if (uid < 0 || uid >= TankCount || Tanks[uid].Alive == 0 || Tanks[uid].Team != cmd.Team) continue;
                        ref TankState t = ref Tanks[uid];
                        t.OrderType = OrderType.None;
                        t.OrderTargetPos = t.Pos;
                        t.AssignedGoalPos = t.Pos;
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
            Fix32 hullMaxTurn = Config.HullTurnRateRad * dt;
            Fix32 turretMaxTurn = Config.TurretTurnRateRad * dt;
            Fix32 directSwitchDist = Fix32.FromInt(14);
            Fix32 aliveMinDist = Fix32.FromMilli(8800);
            Fix32 comfortDist = Fix32.FromMilli(12500);
            Fix32 sepRadius = Fix32.FromMilli(13500);
            Fix32 wreckSep = Fix32.FromMilli(7200);
            Fix32 forestTurnScale = Fix32.FromMilli(800);
            Fix32 yawDeadband = Fix32.FromMilli(52); // ~3 deg

            for (int i = 0; i < TankCount; i++)
            {
                ref TankState t = ref Tanks[i];
                if (t.Alive == 0)
                {
                    t.Vel = FixVec2.Zero;
                    continue;
                }

                if (t.ReloadTicks > 0) t.ReloadTicks--;

                FixVec2 moveDir = FixVec2.Zero;
                bool wantsMove = false;
                int fireTargetId = -1;

                if (t.OrderType == OrderType.Move)
                {
                    StepMoveOrderPathing(i, ref t, directSwitchDist, out wantsMove, out moveDir);
                    fireTargetId = FindNearestVisibleEnemy(i, t.Pos, t.Team, Config.AttackRange);
                }
                else if (t.OrderType == OrderType.AttackMove)
                {
                    int visibleEnemy = FindNearestVisibleEnemy(i, t.Pos, t.Team, Config.AttackRange);
                    if (visibleEnemy >= 0)
                    {
                        fireTargetId = visibleEnemy;
                    }
                    else
                    {
                        StepMoveOrderPathing(i, ref t, directSwitchDist, out wantsMove, out moveDir);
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
                        bool hasLoS = dist <= Config.AttackRange && Map.HasLineOfSight(t.Pos, targetPos);
                        if (hasLoS)
                        {
                            fireTargetId = tid;
                        }
                        else
                        {
                            int oppId = FindNearestVisibleEnemy(i, t.Pos, t.Team, Config.AttackRange);
                            int gx = Map.WorldToCellX(targetPos.X);
                            int gz = Map.WorldToCellZ(targetPos.Z);
                            FlowField ff = FlowFields.GetOrCompute(gx, gz, CurrentTick);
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

                // Idle behavior: auto-acquire visible enemy in range, or retaliate within leash
                if (t.OrderType == OrderType.None)
                {
                    fireTargetId = FindNearestVisibleEnemy(i, t.Pos, t.Team, Config.AttackRange);
                    if (fireTargetId == -1 && t.LastAttackerId >= 0)
                    {
                        int aid = t.LastAttackerId;
                        if (aid < TankCount && Tanks[aid].Alive != 0 &&
                            FixVec2.Distance(t.Pos, t.HomePos) <= Config.AutoRetaliateLeash &&
                            FixVec2.Distance(Tanks[aid].Pos, t.HomePos) <= Config.AttackRange + Config.AutoRetaliateLeash)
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

                bool inForest = Map.IsForestWorld(t.Pos);
                Fix32 terrainSpeedScale = inForest ? Config.ForestSpeedMultiplier : Fix32.One;
                Fix32 effTurnMax = inForest ? (hullMaxTurn * forestTurnScale) : hullMaxTurn;
                Fix32 maxAllowedSpeed = Config.TankSpeed * terrainSpeedScale;

                // Steering + local separation while moving (non-holonomic track drive)
                if (wantsMove && moveDir.LengthSqRaw() > 0)
                {
                    FixVec2 hullFwd = FixVec2.FromDirAngle(t.HullAngle);
                    FixVec2 sepForce = FixVec2.Zero;
                    Fix32 yieldSpeedCap = maxAllowedSpeed;
                    int nCount = Spatial.QueryRadius(t.Pos, sepRadius, Tanks, queryBuffer, queryBuffer.Length);
                    for (int k = 0; k < nCount; k++)
                    {
                        int otherId = queryBuffer[k];
                        if (otherId == i) continue;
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
                                FixVec2 tangent = FixVec2.Dot(t1, moveDir) >= Fix32.Zero ? t1 : t2;
                                sepForce = sepForce + away * (w2 * Fix32.FromMilli(1600)) + tangent * (w * Fix32.FromMilli(900));
                            }
                        }
                        else if (d > Fix32.Epsilon && d < comfortDist)
                        {
                            FixVec2 away = diff.Normalized();
                            FixVec2 toOther = -away;
                            Fix32 aheadDot = FixVec2.Dot(hullFwd, toOther);
                            FixVec2 otherFwd = FixVec2.FromDirAngle(Tanks[otherId].HullAngle);
                            Fix32 headingDot = FixVec2.Dot(hullFwd, otherFwd);
                            bool otherMoving = Tanks[otherId].Vel.LengthSqRaw() > 0;
                            bool sameDirAlly = Tanks[otherId].Team == t.Team && headingDot > Fix32.FromMilli(450) && otherMoving;

                            Fix32 yieldRange = Fix32.FromMilli(11200);
                            if (aheadDot > Fix32.FromMilli(780))
                            {
                                Fix32 gapFrac = Fix32.Clamp((d - aliveMinDist) / (comfortDist - aliveMinDist), Fix32.Zero, Fix32.One);
                                if (sameDirAlly && d < yieldRange)
                                {
                                    Fix32 otherSpd = Tanks[otherId].Vel.Length();
                                    Fix32 matchSpd = d <= aliveMinDist ? (otherSpd * Fix32.FromMilli(850)) : otherSpd;
                                    Fix32 cap = matchSpd + (maxAllowedSpeed - matchSpd) * gapFrac;
                                    if (cap < yieldSpeedCap) yieldSpeedCap = Fix32.Max(Fix32.Zero, cap);
                                }
                                else if (!sameDirAlly && d < Fix32.FromMilli(10200))
                                {
                                    Fix32 cap = maxAllowedSpeed * (Fix32.FromMilli(650) + gapFrac * Fix32.FromMilli(350));
                                    if (cap < yieldSpeedCap) yieldSpeedCap = cap;
                                }
                            }

                            Fix32 w = (comfortDist - d) / comfortDist;
                            Fix32 w2 = w * w;
                            if (sameDirAlly && aheadDot > Fix32.FromMilli(780))
                            {
                                sepForce = sepForce + away * (w2 * Fix32.FromMilli(450));
                            }
                            else
                            {
                                sepForce = sepForce + away * (w2 * Fix32.FromMilli(1450));
                            }

                            if (headingDot < -Fix32.FromMilli(250) && aheadDot > Fix32.Zero)
                            {
                                FixVec2 passRight = new FixVec2(away.Z, -away.X);
                                sepForce = sepForce + passRight * (w * Fix32.FromMilli(750));
                            }
                            else if (!sameDirAlly && !otherMoving && aheadDot > Fix32.FromMilli(650))
                            {
                                Fix32 cross = hullFwd.X * toOther.Z - hullFwd.Z * toOther.X;
                                FixVec2 sideDir = cross >= Fix32.Zero
                                    ? new FixVec2(hullFwd.Z, -hullFwd.X)
                                    : new FixVec2(-hullFwd.Z, hullFwd.X);
                                sepForce = sepForce + sideDir * (w * Fix32.FromMilli(850));
                            }
                        }
                    }

                    Fix32 maxSepMag = Fix32.FromMilli(1150);
                    if (sepForce.LengthSqRaw() > (long)maxSepMag.Raw * maxSepMag.Raw)
                        sepForce = sepForce.Normalized() * maxSepMag;

                    FixVec2 combined = moveDir + sepForce;
                    FixVec2 steerDir = combined.LengthSqRaw() > 0 ? combined.Normalized() : moveDir;
                    Fix32 targetYaw = Fix32.Atan2(steerDir.Z, steerDir.X);
                    if (Fix32.Abs(Fix32.DeltaAngle(t.HullAngle, targetYaw)) > yawDeadband)
                        t.HullAngle = Fix32.MoveTowardsAngle(t.HullAngle, targetYaw, effTurnMax);

                    hullFwd = FixVec2.FromDirAngle(t.HullAngle);
                    Fix32 align = FixVec2.Dot(hullFwd, steerDir);
                    Fix32 speedScale = align >= Fix32.FromMilli(500)
                        ? align
                        : (align >= Fix32.FromMilli(300) ? (align - Fix32.FromMilli(300)) * 2 : Fix32.Zero);
                    Fix32 desiredSpeed = Fix32.Min(yieldSpeedCap, maxAllowedSpeed * speedScale);
                    Fix32 curFwdSpeed = Fix32.Max(Fix32.Zero, FixVec2.Dot(t.Vel, hullFwd));
                    Fix32 nextSpeed = MoveTowardsFix(curFwdSpeed, desiredSpeed, Config.TankAccel * dt);
                    t.Vel = hullFwd * nextSpeed;
                }
                else
                {
                    FixVec2 hullFwd = FixVec2.FromDirAngle(t.HullAngle);
                    Fix32 curFwdSpeed = Fix32.Max(Fix32.Zero, FixVec2.Dot(t.Vel, hullFwd));
                    Fix32 nextSpeed = MoveTowardsFix(curFwdSpeed, Fix32.Zero, Config.TankAccel * 2 * dt);
                    t.Vel = hullFwd * nextSpeed;
                }

                FixVec2 stepMove = t.Vel * dt;
                t.Pos = t.Pos + stepMove;
                t.TrackDist = t.TrackDist + stepMove.Length();

                // Turret tracking & firing
                if (fireTargetId >= 0)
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

        private void StepMoveOrderPathing(int selfId, ref TankState t, Fix32 directSwitchDist, out bool wantsMove, out FixVec2 moveDir)
        {
            wantsMove = false;
            moveDir = FixVec2.Zero;

            Fix32 distToSlot = FixVec2.Distance(t.Pos, t.AssignedGoalPos);
            Fix32 settleRad = t.GroupSettleRadius.Raw > 0 ? t.GroupSettleRadius : Fix32.FromInt(20);
            if (distToSlot <= Config.ArrivalRadius)
            {
                t.OrderType = OrderType.None;
                t.HomePos = t.Pos;
                t.Arrived = 1;
                return;
            }
            if (distToSlot <= Fix32.FromMilli(9600) && IsBlockedBySettledAlly(selfId, t.Pos, t.AssignedGoalPos, distToSlot))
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
                bool coreNear = distToSlot <= Fix32.FromInt(24) || distToOrder <= Fix32.FromInt(24);
                bool midNear = !coreNear && distToOrder <= settleRad && HasSettledAllyNear(selfId, t.Pos, Fix32.FromInt(18));
                bool outerQueue = !coreNear && !midNear && distToOrder <= settleRad + Fix32.FromInt(20) && HasSettledAllyNear(selfId, t.Pos, Fix32.FromInt(18));
                if ((!improvedBest || moved < Fix32.Half) && (coreNear || midNear || outerQueue))
                {
                    t.StuckTicks += 20;
                    int stuckLimit = coreNear ? 40 : (midNear ? 60 : 100);
                    if (t.StuckTicks >= stuckLimit)
                    {
                        t.OrderType = OrderType.None;
                        t.HomePos = t.Pos;
                        t.Arrived = 1;
                        return;
                    }
                }
                else
                {
                    t.StuckTicks = 0;
                }
            }

            wantsMove = true;
            Fix32 slotDirectDist = Fix32.FromInt(45);
            if ((distToSlot <= slotDirectDist && Map.HasClearWalkLine(t.Pos, t.AssignedGoalPos)) ||
                Map.HasClearWalkLine(t.Pos, t.AssignedGoalPos, avoidForest: true))
            {
                moveDir = (t.AssignedGoalPos - t.Pos).Normalized();
            }
            else
            {
                int gx = Map.WorldToCellX(t.OrderTargetPos.X);
                int gz = Map.WorldToCellZ(t.OrderTargetPos.Z);
                FlowField ff = FlowFields.GetOrCompute(gx, gz, CurrentTick);
                moveDir = ff.SampleDirection(Map, t.Pos);
                if (moveDir.LengthSqRaw() == 0 && !(Map.WorldToCellX(t.Pos.X) == ff.GoalX && Map.WorldToCellZ(t.Pos.Z) == ff.GoalZ))
                    moveDir = FlowFields.GetOrComputeStaticOnly(gx, gz, CurrentTick).SampleDirection(Map, t.Pos);
                if (moveDir.LengthSqRaw() == 0)
                    moveDir = (t.AssignedGoalPos - t.Pos).Normalized();
            }
        }

        public bool IssueAutoBattleOrders(Team team, out FixVec2 primaryTargetPos)
        {
            primaryTargetPos = FixVec2.Zero;
            var enemies = new List<int>(TankCount);
            for (int j = 0; j < TankCount; j++)
            {
                if (Tanks[j].Alive != 0 && Tanks[j].Team != team)
                    enemies.Add(j);
            }
            if (enemies.Count == 0) return false;

            var groups = new SortedDictionary<int, List<int>>();
            var candidates = new List<(long distSq, int id)>(enemies.Count);

            for (int i = 0; i < TankCount; i++)
            {
                ref readonly TankState t = ref Tanks[i];
                if (t.Alive == 0 || t.Team != team) continue;

                if (t.OrderType == OrderType.AttackMove &&
                    FindNearestVisibleEnemy(i, t.Pos, t.Team, Config.AttackRange) >= 0)
                {
                    continue;
                }

                candidates.Clear();
                for (int k = 0; k < enemies.Count; k++)
                {
                    int eid = enemies[k];
                    long dSq = FixVec2.DistSqRaw(t.Pos, Tanks[eid].Pos);
                    candidates.Add((dSq, eid));
                }
                candidates.Sort((a, b) =>
                {
                    int cmp = a.distSq.CompareTo(b.distSq);
                    return cmp != 0 ? cmp : a.id.CompareTo(b.id);
                });

                int chosenEnemy = candidates[0].id;
                for (int c = 0; c < candidates.Count; c++)
                {
                    int eid = candidates[c].id;
                    FixVec2 ePos = Tanks[eid].Pos;
                    int ex = Map.WorldToCellX(ePos.X);
                    int ez = Map.WorldToCellZ(ePos.Z);
                    FlowField ff = FlowFields.GetOrCompute(ex, ez, CurrentTick);
                    if (ff.IsReachable(Map, t.Pos))
                    {
                        chosenEnemy = eid;
                        break;
                    }
                }

                if (t.OrderType == OrderType.AttackMove &&
                    FixVec2.Distance(t.OrderTargetPos, Tanks[chosenEnemy].Pos) <= Fix32.FromInt(8) &&
                    t.StuckTicks == 0)
                {
                    continue;
                }

                if (!groups.TryGetValue(chosenEnemy, out var list))
                {
                    list = new List<int>(16);
                    groups[chosenEnemy] = list;
                }
                list.Add(i);
            }

            if (groups.Count == 0) return false;

            bool first = true;
            foreach (var kv in groups)
            {
                FixVec2 targetPos = Tanks[kv.Key].Pos;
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
            int count = Spatial.QueryRadius(pos, range, Tanks, queryBuffer, queryBuffer.Length);
            int bestId = -1;
            long bestDistSq = long.MaxValue;

            for (int k = 0; k < count; k++)
            {
                int otherId = queryBuffer[k];
                if (otherId == selfId) continue;
                ref readonly TankState other = ref Tanks[otherId];
                if (other.Alive == 0 || other.Team == selfTeam) continue;
                if (!Map.HasLineOfSight(pos, other.Pos)) continue;
                long dSq = FixVec2.DistSqRaw(pos, other.Pos);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestId = otherId;
                }
            }
            return bestId;
        }

        private void FireProjectile(ref TankState shooter, Fix32 aimAngle)
        {
            int slot = -1;
            for (int i = 0; i < Projectiles.Length; i++)
            {
                if (Projectiles[i].Active == 0)
                {
                    slot = i;
                    break;
                }
            }
            if (slot == -1) return;

            FixVec2 dir = FixVec2.FromDirAngle(aimAngle);
            FixVec2 muzzle = shooter.Pos + dir * (Config.TankRadius + Fix32.Half);

            Projectiles[slot] = new ProjectileState
            {
                Id = slot,
                Active = 1,
                Team = shooter.Team,
                OwnerId = shooter.Id,
                Pos = muzzle,
                PrevPos = muzzle,
                Vel = dir * Config.ProjectileSpeed,
                Damage = Config.ProjectileDamage,
                RemainingTicks = Config.ProjectileLifeTicks
            };

            shooter.ReloadTicks = Config.ReloadTicks;
            eventBuffer.Add(new SimEvent
            {
                Tick = CurrentTick,
                Type = SimEventType.Fired,
                Team = shooter.Team,
                UnitId = shooter.Id,
                OtherUnitId = -1,
                Pos = muzzle,
                Angle = aimAngle
            });
        }

        private bool HasSettledAllyNear(int selfId, FixVec2 pos, Fix32 radius)
        {
            int count = Spatial.QueryRadius(pos, radius, Tanks, queryBuffer, queryBuffer.Length);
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
            int count = Spatial.QueryRadius(pos, checkR, Tanks, queryBuffer, queryBuffer.Length);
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
            Fix32 r = Config.TankRadius;
            Fix32 minX = Map.OriginX + r;
            Fix32 maxX = Map.OriginX + Map.CellSize * Map.Width - r;
            Fix32 minZ = Map.OriginZ + r;
            Fix32 maxZ = Map.OriginZ + Map.CellSize * Map.Height - r;

            for (int i = 0; i < TankCount; i++)
            {
                if (Tanks[i].Alive == 0) continue;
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
            Fix32 minDist = Fix32.FromMilli(8800);
            long minDistSq = (long)minDist.Raw * minDist.Raw;
            Fix32 wreckMinDist = Fix32.FromMilli(5400);
            long wreckMinDistSq = (long)wreckMinDist.Raw * wreckMinDist.Raw;
            Fix32 queryR = minDist + Fix32.One;
            Fix32 maxPairPush = Fix32.FromMilli(220);
            Fix32 hardPairPush = Fix32.FromMilli(600);
            Fix32 hardGuardDist = Fix32.FromMilli(8100);

            for (int iter = 0; iter < 5; iter++)
            {
                Spatial.Rebuild(Tanks, TankCount);

                for (int i = 0; i < TankCount; i++)
                {
                    if (Tanks[i].Alive == 0) continue;

                    int nCount = Spatial.QueryRadius(Tanks[i].Pos, queryR, Tanks, queryBuffer, queryBuffer.Length);
                    for (int k = 0; k < nCount; k++)
                    {
                        int j = queryBuffer[k];
                        if (j == i) continue;
                        if (Tanks[j].Alive != 0 && j < i) continue; // handle alive-alive once

                        bool isWreck = Tanks[j].Alive == 0;
                        Fix32 pairMinDist = isWreck ? wreckMinDist : minDist;
                        long pairMinDistSq = isWreck ? wreckMinDistSq : minDistSq;

                        FixVec2 diff = Tanks[i].Pos - Tanks[j].Pos;
                        long dSq = diff.LengthSqRaw();
                        if (dSq >= pairMinDistSq) continue;

                        FixVec2 normal;
                        Fix32 dist;
                        if (dSq == 0)
                        {
                            // Deterministic tie-breaker push
                            normal = new FixVec2(Fix32.One, Fix32.Zero);
                            dist = Fix32.Zero;
                        }
                        else
                        {
                            dist = Fix32.FromRaw((int)Fix32.Sqrt64((ulong)dSq));
                            normal = new FixVec2(diff.X / dist, diff.Z / dist);
                        }

                        Fix32 overlap = pairMinDist - dist;
                        Fix32 effMaxPush = (!isWreck && dist < hardGuardDist) ? hardPairPush : maxPairPush;
                        bool iStopped = Tanks[i].OrderType == OrderType.None && Tanks[i].Vel.LengthSqRaw() == 0;
                        bool jStopped = isWreck || (Tanks[j].OrderType == OrderType.None && Tanks[j].Vel.LengthSqRaw() == 0);
                        if (iStopped && jStopped && overlap <= Fix32.FromMilli(120))
                            continue;

                        if (isWreck)
                        {
                            // Wrecks are immovable obstacles
                            Fix32 push = Fix32.Min(overlap, effMaxPush * 2);
                            Tanks[i].Pos = Tanks[i].Pos + normal * push;
                        }
                        else if (iStopped && !jStopped)
                        {
                            Fix32 totalPush = Fix32.Min(overlap, effMaxPush * 2);
                            Tanks[j].Pos = Tanks[j].Pos - normal * totalPush;
                        }
                        else if (!iStopped && jStopped)
                        {
                            Fix32 totalPush = Fix32.Min(overlap, effMaxPush * 2);
                            Tanks[i].Pos = Tanks[i].Pos + normal * totalPush;
                        }
                        else
                        {
                            Fix32 half = Fix32.Min(overlap / 2, effMaxPush);
                            Tanks[i].Pos = Tanks[i].Pos + normal * half;
                            Tanks[j].Pos = Tanks[j].Pos - normal * half;
                        }
                    }
                }

                for (int i = 0; i < TankCount; i++)
                {
                    if (Tanks[i].Alive == 0) continue;
                    bool selfStopped = Tanks[i].OrderType == OrderType.None && Tanks[i].Vel.LengthSqRaw() == 0;
                    ResolveMapObstaclePush(ref Tanks[i].Pos, Config.TankRadius, selfStopped);
                }
            }
        }

        private void ResolveMapObstaclePush(ref FixVec2 pos, Fix32 radius, bool isStopped)
        {
            // Clamp to map world bounds with radius margin
            Fix32 minX = Map.OriginX + radius;
            Fix32 maxX = Map.OriginX + Map.CellSize * Map.Width - radius;
            Fix32 minZ = Map.OriginZ + radius;
            Fix32 maxZ = Map.OriginZ + Map.CellSize * Map.Height - radius;
            pos.X = Fix32.Clamp(pos.X, minX, maxX);
            pos.Z = Fix32.Clamp(pos.Z, minZ, maxZ);

            int pcx0 = Map.WorldToCellX(pos.X);
            int pcz0 = Map.WorldToCellZ(pos.Z);
            if (Map.IsRawStaticBlocked(pcx0, pcz0))
            {
                if (Map.FindNearestWalkableCell(pcx0, pcz0, 8, out int wx, out int wz))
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
            long bestPushSq = 0;

            for (int cz = cz0; cz <= cz1; cz++)
            {
                Fix32 cellMinZ = Map.OriginZ + Map.CellSize * cz;
                Fix32 cellMaxZ = cellMinZ + Map.CellSize;
                for (int cx = cx0; cx <= cx1; cx++)
                {
                    if (!Map.IsRawStaticBlocked(cx, cz)) continue;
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

                long maxPushSq = (long)maxWallPush.Raw * maxWallPush.Raw;
                if (bestPushSq > maxPushSq)
                    bestPush = bestPush.Normalized() * maxWallPush;
                pos = pos + bestPush;
                pos.X = Fix32.Clamp(pos.X, minX, maxX);
                pos.Z = Fix32.Clamp(pos.Z, minZ, maxZ);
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
            victim.OrderType = OrderType.None;
            victim.OrderTargetId = -1;
            victim.LastAttackerId = -1;

            // Stamp wreck C-space obstacle circle so FlowField routes cleanly around wreck walls
            Fix32 wreckRadius = Fix32.FromMilli(4800);
            Map.SetDynamicBlockedCircle(victim.Pos, wreckRadius, true);

            eventBuffer.Add(new SimEvent
            {
                Tick = CurrentTick,
                Type = SimEventType.Destroyed,
                Team = victim.Team,
                UnitId = tankId,
                OtherUnitId = killerId,
                Pos = victim.Pos,
                Angle = victim.HullAngle
            });
        }

        private void UpdateProjectiles()
        {
            Fix32 dt = Config.TickDt;
            Fix32 hitRadius = Config.TankRadius + Fix32.Half;
            long hitRadiusSq = (long)hitRadius.Raw * hitRadius.Raw;
            Fix32 queryR = Config.ProjectileSpeed * dt + hitRadius + Fix32.One;

            for (int i = 0; i < Projectiles.Length; i++)
            {
                ref ProjectileState p = ref Projectiles[i];
                if (p.Active == 0) continue;

                p.PrevPos = p.Pos;
                p.Pos = p.Pos + p.Vel * dt;
                p.RemainingTicks--;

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

                if (blockedByTerrain)
                {
                    eventBuffer.Add(new SimEvent
                    {
                        Tick = CurrentTick,
                        Type = SimEventType.Hit,
                        Team = p.Team,
                        UnitId = p.OwnerId,
                        OtherUnitId = -1,
                        Pos = p.Pos,
                        Angle = Fix32.Zero
                    });
                    p.Active = 0;
                    continue;
                }

                // Tank hit check along segment
                FixVec2 mid = (p.PrevPos + p.Pos) / 2;
                int count = Spatial.QueryRadius(mid, queryR, Tanks, queryBuffer, queryBuffer.Length);
                int hitUnit = -1;
                long bestAlong = long.MaxValue;

                for (int k = 0; k < count; k++)
                {
                    int uid = queryBuffer[k];
                    ref readonly TankState target = ref Tanks[uid];
                    if (target.Alive == 0 || target.Team == p.Team) continue;

                    long distSq = PointToSegmentDistSqRaw(target.Pos, p.PrevPos, p.Pos);
                    if (distSq <= hitRadiusSq)
                    {
                        long dStart = FixVec2.DistSqRaw(p.PrevPos, target.Pos);
                        if (dStart < bestAlong)
                        {
                            bestAlong = dStart;
                            hitUnit = uid;
                        }
                    }
                }

                if (hitUnit >= 0)
                {
                    ref TankState victim = ref Tanks[hitUnit];
                    victim.Hp -= p.Damage;
                    victim.LastAttackerId = p.OwnerId;

                    eventBuffer.Add(new SimEvent
                    {
                        Tick = CurrentTick,
                        Type = SimEventType.Hit,
                        Team = p.Team,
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
                    p.Active = 0;
                }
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
            s.Alive = t.Alive;
            s.Pos = t.Pos;
            s.HullAngle = t.HullAngle;
            s.TurretAngle = t.TurretAngle;
            s.Hp = t.Hp;
            s.MaxHp = t.MaxHp;
            s.TrackDist = t.TrackDist;
            s.OrderType = t.OrderType;
            s.AssignedGoalPos = t.AssignedGoalPos;
        }

        private void CaptureProjectileSnapshot(int idx, ref ProjectileSnapshot s)
        {
            ref readonly ProjectileState p = ref Projectiles[idx];
            s.Id = p.Id;
            s.Active = p.Active;
            s.Team = p.Team;
            s.Pos = p.Pos;
            s.Vel = p.Vel;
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
                h = Fnv(h, (uint)t.TurretAngle.Raw);
                h = Fnv(h, (uint)t.Hp);
                h = Fnv(h, (uint)t.ReloadTicks);
                h = Fnv(h, (uint)t.OrderType);
                h = Fnv(h, (uint)t.OrderTargetPos.X.Raw);
                h = Fnv(h, (uint)t.OrderTargetPos.Z.Raw);
                h = Fnv(h, (uint)t.AssignedGoalPos.X.Raw);
                h = Fnv(h, (uint)t.AssignedGoalPos.Z.Raw);
                h = Fnv(h, (uint)t.OrderTargetId);
                h = Fnv(h, (uint)t.LastAttackerId);
                h = Fnv(h, t.Arrived);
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
            }

            for (int i = 0; i < Map.DynamicBlocked.Length; i++)
            {
                if (Map.DynamicBlocked[i] != 0)
                    h = Fnv(h, (uint)i);
            }

            return h;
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
