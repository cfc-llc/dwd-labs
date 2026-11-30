using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Dwd.SimCore
{
    public enum SectorSimMode : byte
    {
        OutOfSector = 0,
        InSector = 1
    }

    public enum SectorBiomeKind : byte
    {
        DesertOutpost = 0,
        CyberCity = 1
    }

    public struct SectorAuditSnapshot
    {
        public int SectorId;
        public SectorSimMode Mode;
        public int AliveBlue;
        public int AliveRed;
        public int AliveTotal;
        public int AliveTank;
        public int AliveRifleman;
        public int AliveSniper;
        public int AliveDrone;
        public long SumHp;
        public long SumAmmo;
        public long SumAllUnitAmmo;
        public long SumFuelMilli;
        public long SumAllUnitFuelMilli;
        public long SumSupplyCargo;
        public long TotalAmmoFired;
        public long TotalFuelBurnedMilli;
        public int UnitsWithActiveOrders;
        public int UnitsOnBlockedCells;
        public int OutpostCount;
        public int BlueTickets;
        public int RedTickets;
        public byte WinnerTeam;
        public byte WinReason;
        public int DepotAmmoReserve;
        public int DepotFuelReserveMilli;

        public bool MatchesExactHandoff(in SectorAuditSnapshot other)
        {
            return SectorId == other.SectorId
                && AliveBlue == other.AliveBlue
                && AliveRed == other.AliveRed
                && AliveTotal == other.AliveTotal
                && AliveTank == other.AliveTank
                && AliveRifleman == other.AliveRifleman
                && AliveSniper == other.AliveSniper
                && AliveDrone == other.AliveDrone
                && SumHp == other.SumHp
                && SumAmmo == other.SumAmmo
                && SumAllUnitAmmo == other.SumAllUnitAmmo
                && SumFuelMilli == other.SumFuelMilli
                && SumAllUnitFuelMilli == other.SumAllUnitFuelMilli
                && SumSupplyCargo == other.SumSupplyCargo
                && TotalAmmoFired == other.TotalAmmoFired
                && TotalFuelBurnedMilli == other.TotalFuelBurnedMilli
                && UnitsWithActiveOrders == other.UnitsWithActiveOrders
                && OutpostCount == other.OutpostCount
                && BlueTickets == other.BlueTickets
                && RedTickets == other.RedTickets
                && WinnerTeam == other.WinnerTeam
                && WinReason == other.WinReason
                && DepotAmmoReserve == other.DepotAmmoReserve
                && DepotFuelReserveMilli == other.DepotFuelReserveMilli;
        }
    }

    public sealed class InterSectorConvoy
    {
        public int ConvoyId;
        public int SourceSectorId;
        public int TargetSectorId;
        public Team Team;
        public int DispatchTick;
        public int ArrivalTick;
        public int AmmoPayload;
        public int FuelMilliPayload;
        public bool Delivered;
    }

    public struct OosUnitRecord
    {
        public int Id;
        public Team Team;
        public UnitKind Kind;
        public byte Alive;
        public FixVec2 Pos;
        public FixVec2 Vel;
        public Fix32 HullAngle;
        public Fix32 HullAngVel;
        public Fix32 TurretAngle;
        public int Hp;
        public int MaxHp;
        public int ReloadTicks;

        public OrderType OrderType;
        public FixVec2 OrderTargetPos;
        public FixVec2 AssignedGoalPos;
        public FixVec2 FlowGoalPos;
        public FixVec2 TacticalAnchor;
        public byte HasTacticalAnchor;
        public byte TacticalRole;
        public FixVec2 HomePos;
        public int OrderTargetId;
        public Fix32 TrackDist;
        public byte Arrived;
        public int MountedBikeId;

        public int Ammo;
        public int MaxAmmo;
        public int FuelMilli;
        public int MaxFuelMilli;
        public byte MobilityDamagePct;
        public int SupplyCargo;
    }

    public sealed class OosSectorProxy
    {
        public OosUnitRecord[] Units = Array.Empty<OosUnitRecord>();
        public OutpostState[] Outposts = Array.Empty<OutpostState>();
        public int OutpostCount;
        public int BlueTickets;
        public int RedTickets;
        public byte WinnerTeam;
        public byte WinReason;
        public uint RngState;
        public int StepsRun;
        public long TotalAmmoFired;
        public long TotalFuelBurnedMilli;

        public static OosSectorProxy CaptureFromWorld(SimWorld world, uint rngSeed)
        {
            var proxy = new OosSectorProxy
            {
                Units = new OosUnitRecord[world.TankCount],
                Outposts = new OutpostState[world.OutpostCount],
                OutpostCount = world.OutpostCount,
                BlueTickets = world.BlueTickets,
                RedTickets = world.RedTickets,
                WinnerTeam = world.WinnerTeam,
                WinReason = world.WinReason,
                RngState = rngSeed != 0 ? rngSeed : (uint)(world.LastStateHash ^ (world.LastStateHash >> 32)) | 1u,
                StepsRun = 0,
                TotalAmmoFired = world.TotalAmmoFired,
                TotalFuelBurnedMilli = world.TotalFuelBurnedMilli
            };

            for (int i = 0; i < world.OutpostCount; i++)
                proxy.Outposts[i] = world.Outposts[i];

            for (int i = 0; i < world.TankCount; i++)
            {
                ref readonly TankState t = ref world.Tanks[i];
                proxy.Units[i] = new OosUnitRecord
                {
                    Id = t.Id,
                    Team = t.Team,
                    Kind = t.Kind,
                    Alive = t.Alive,
                    Pos = t.Pos,
                    Vel = t.Vel,
                    HullAngle = t.HullAngle,
                    HullAngVel = t.HullAngVel,
                    TurretAngle = t.TurretAngle,
                    Hp = t.Hp,
                    MaxHp = t.MaxHp,
                    ReloadTicks = t.ReloadTicks,
                    OrderType = t.OrderType,
                    OrderTargetPos = t.OrderTargetPos,
                    AssignedGoalPos = t.AssignedGoalPos,
                    FlowGoalPos = t.FlowGoalPos,
                    TacticalAnchor = t.TacticalAnchor,
                    HasTacticalAnchor = t.HasTacticalAnchor,
                    TacticalRole = t.TacticalRole,
                    HomePos = t.HomePos,
                    OrderTargetId = t.OrderTargetId,
                    TrackDist = t.TrackDist,
                    Arrived = t.Arrived,
                    MountedBikeId = t.MountedBikeId,
                    Ammo = t.Ammo,
                    MaxAmmo = t.MaxAmmo,
                    FuelMilli = t.FuelMilli,
                    MaxFuelMilli = t.MaxFuelMilli,
                    MobilityDamagePct = t.MobilityDamagePct,
                    SupplyCargo = t.SupplyCargo
                };
            }

            return proxy;
        }

        public void ApplyToWorld(SimWorld world)
        {
            int count = Math.Min(Units.Length, world.TankCount);
            for (int i = 0; i < count; i++)
            {
                ref readonly OosUnitRecord u = ref Units[i];
                ref TankState t = ref world.Tanks[i];
                t.Alive = u.Alive;
                t.Pos = u.Pos;
                t.Vel = u.Vel;
                t.HullAngle = u.HullAngle;
                t.HullAngVel = u.HullAngVel;
                t.TurretAngle = u.TurretAngle;
                t.Hp = u.Hp;
                t.ReloadTicks = u.ReloadTicks;
                t.OrderType = u.OrderType;
                t.OrderTargetPos = u.OrderTargetPos;
                t.AssignedGoalPos = u.AssignedGoalPos;
                t.FlowGoalPos = u.FlowGoalPos;
                t.TacticalAnchor = u.TacticalAnchor;
                t.HasTacticalAnchor = u.HasTacticalAnchor;
                t.TacticalRole = u.TacticalRole;
                t.OrderTargetId = u.OrderTargetId;
                t.TrackDist = u.TrackDist;
                t.Arrived = u.Arrived;
                t.Ammo = u.Ammo;
                t.FuelMilli = u.FuelMilli;
                t.MobilityDamagePct = u.MobilityDamagePct;
                t.SupplyCargo = u.SupplyCargo;
            }

            world.RestoreLogisticsTotalsForHandoff(TotalAmmoFired, TotalFuelBurnedMilli);
            world.SetOutpostMatchState(Outposts, OutpostCount, BlueTickets, RedTickets, WinnerTeam, WinReason);
            world.MarkDynamicBlockedFromWrecks();
            MultiSectorSession.NudgeBlockedGroundUnits(world);
            world.RefreshSquadsAndOrdersAfterHandoff();
            world.SyncAllSnapshotsToCurrent();
        }

        public void StepOneSecond(
            SimMapGrid map,
            in SimConfig config,
            FixVec2 blueDepotPos,
            ref int depotAmmoReserve,
            ref int depotFuelReserveMilli)
        {
            StepsRun++;
            bool allowWading = config.AllowTankWading;
            bool logistics = config.EnableLogisticsState;

            // 1) Coarse 1 Hz movement along active orders (guaranteed walkable-only sub-steps)
            for (int i = 0; i < Units.Length; i++)
            {
                ref OosUnitRecord u = ref Units[i];
                if (u.Alive == 0) continue;

                // Ensure unit starts walkable
                if (u.Kind != UnitKind.Drone)
                {
                    int curCx = map.WorldToCellX(u.Pos.X);
                    int curCz = map.WorldToCellZ(u.Pos.Z);
                    if (map.IsBlocked(curCx, curCz, allowWading) &&
                        map.FindNearestWalkableCell(curCx, curCz, 12, allowWading, out int nx, out int nz))
                    {
                        u.Pos = map.CellCenterWorld(nx, nz);
                    }
                }

                bool hasGoal = false;
                FixVec2 goal = u.Pos;
                if ((u.OrderType == OrderType.Move || u.OrderType == OrderType.AttackMove) && u.Arrived == 0)
                {
                    hasGoal = true;
                    goal = u.OrderTargetPos;
                }
                else if (u.OrderType == OrderType.AttackUnit &&
                         u.OrderTargetId >= 0 && u.OrderTargetId < Units.Length &&
                         Units[u.OrderTargetId].Alive != 0)
                {
                    FixVec2 enemyPos = Units[u.OrderTargetId].Pos;
                    Fix32 stopRange = GetKindRange(u.Kind, in config) * Fix32.FromMilli(800);
                    if ((enemyPos - u.Pos).LengthSqRaw() > (long)stopRange.Raw * stopRange.Raw)
                    {
                        hasGoal = true;
                        goal = enemyPos;
                    }
                }

                bool canMove = !logistics || u.MaxFuelMilli == 0 || u.FuelMilli > 0;
                bool movedThisSec = false;

                if (hasGoal && canMove)
                {
                    FixVec2 toGoal = goal - u.Pos;
                    Fix32 dist = toGoal.Length();
                    if (dist <= config.ArrivalRadius)
                    {
                        u.Arrived = 1;
                        u.Vel = FixVec2.Zero;
                    }
                    else
                    {
                        Fix32 baseSpeed = GetBaseSpeedPerSec(u.Kind, in config);
                        if (logistics)
                            baseSpeed = ApplySpeedScale(in u, baseSpeed);

                        if (u.Kind != UnitKind.Drone &&
                            map.IsForest(map.WorldToCellX(u.Pos.X), map.WorldToCellZ(u.Pos.Z)))
                        {
                            baseSpeed = baseSpeed * config.ForestSpeedMultiplier;
                        }

                        Fix32 stepDist = Fix32.Min(dist, baseSpeed);
                        FixVec2 dir = toGoal.Normalized();

                        // Walk in <= 2m sub-steps so obstacles cannot be tunneled
                        int subSteps = Math.Max(1, (stepDist.Raw / (Fix32.OneRaw * 2)) + 1);
                        Fix32 subLen = stepDist / subSteps;
                        FixVec2 cur = u.Pos;
                        bool blockedAll = false;

                        for (int s = 0; s < subSteps && !blockedAll; s++)
                        {
                            if (u.Kind == UnitKind.Drone)
                            {
                                cur = ClampToMap(map, cur + dir * subLen);
                                movedThisSec = true;
                                continue;
                            }

                            FixVec2 cand = ClampToMap(map, cur + dir * subLen);
                            if (!map.IsBlocked(map.WorldToCellX(cand.X), map.WorldToCellZ(cand.Z), allowWading))
                            {
                                cur = cand;
                                movedThisSec = true;
                            }
                            else
                            {
                                // Try +/- 45 degree tangent sidestep
                                FixVec2 leftDir = new FixVec2(
                                    (dir.X - dir.Z) * Fix32.FromMilli(707),
                                    (dir.X + dir.Z) * Fix32.FromMilli(707)).Normalized();
                                FixVec2 rightDir = new FixVec2(
                                    (dir.X + dir.Z) * Fix32.FromMilli(707),
                                    (-dir.X + dir.Z) * Fix32.FromMilli(707)).Normalized();

                                FixVec2 candL = ClampToMap(map, cur + leftDir * subLen);
                                FixVec2 candR = ClampToMap(map, cur + rightDir * subLen);
                                if (!map.IsBlocked(map.WorldToCellX(candL.X), map.WorldToCellZ(candL.Z), allowWading))
                                {
                                    cur = candL;
                                    dir = leftDir;
                                    movedThisSec = true;
                                }
                                else if (!map.IsBlocked(map.WorldToCellX(candR.X), map.WorldToCellZ(candR.Z), allowWading))
                                {
                                    cur = candR;
                                    dir = rightDir;
                                    movedThisSec = true;
                                }
                                else
                                {
                                    blockedAll = true;
                                }
                            }
                        }

                        if (movedThisSec)
                        {
                            Fix32 actualMoved = (cur - u.Pos).Length();
                            u.Pos = cur;
                            u.TrackDist += actualMoved;
                            u.Vel = dir * actualMoved;
                            u.HullAngle = Fix32.Atan2(dir.Z, dir.X);
                            u.TurretAngle = u.HullAngle;
                        }
                        else
                        {
                            u.Vel = FixVec2.Zero;
                        }
                    }
                }
                else
                {
                    u.Vel = FixVec2.Zero;
                }

                // Exact 1s fuel burn accounting (20x per-tick SimWorld.StepLogisticsFuelTick rate)
                if (logistics && u.MaxFuelMilli > 0 && u.FuelMilli > 0)
                {
                    int spdMilli = (int)((u.Vel.Length().Raw * 1000L) >> 16);
                    int perSec = (4 + (spdMilli / 80)) * 20;
                    int burn = Math.Min(u.FuelMilli, perSec);
                    u.FuelMilli -= burn;
                    TotalFuelBurnedMilli += burn;
                }
            }

            // 2) Coarse 1 Hz Lanchester / fire-team combat calibrated to SimConfig
            bool anyNewWreck = false;
            for (int i = 0; i < Units.Length; i++)
            {
                ref OosUnitRecord atk = ref Units[i];
                if (atk.Alive == 0) continue;

                atk.ReloadTicks = Math.Max(0, atk.ReloadTicks - 20);
                if (atk.ReloadTicks > 0) continue;
                if (logistics && atk.Ammo <= 0) continue;

                Fix32 range = GetKindRange(atk.Kind, in config);
                long rangeSq = (long)range.Raw * range.Raw;
                int bestId = -1;
                long bestDistSq = long.MaxValue;

                for (int j = 0; j < Units.Length; j++)
                {
                    ref readonly OosUnitRecord def = ref Units[j];
                    if (def.Alive == 0 || def.Team == atk.Team) continue;
                    if (atk.Kind == UnitKind.Tank && def.Kind == UnitKind.Drone) continue;

                    long dx = def.Pos.X.Raw - atk.Pos.X.Raw;
                    long dz = def.Pos.Z.Raw - atk.Pos.Z.Raw;
                    long d2 = dx * dx + dz * dz;
                    if (d2 > rangeSq || d2 >= bestDistSq) continue;

                    if (atk.Kind != UnitKind.Drone && def.Kind != UnitKind.Drone &&
                        !map.HasLineOfSight(atk.Pos, def.Pos))
                    {
                        continue;
                    }

                    bestDistSq = d2;
                    bestId = j;
                }

                if (bestId < 0) continue;

                if (logistics)
                {
                    atk.Ammo--;
                    TotalAmmoFired++;
                }

                atk.ReloadTicks = GetKindReloadTicks(atk.Kind, in config);
                FixVec2 aim = Units[bestId].Pos - atk.Pos;
                atk.TurretAngle = Fix32.Atan2(aim.Z, aim.X);

                // Deterministic probabilistic hit accuracy matching moving/cover IS rates (~72%)
                uint roll = NextUInt(ref RngState) % 100u;
                if (roll >= 72u) continue;

                int dmg = GetKindDamage(atk.Kind, in config);
                ref OosUnitRecord victim = ref Units[bestId];
                victim.Hp -= dmg;
                if (victim.Hp <= 0)
                {
                    victim.Hp = 0;
                    victim.Alive = 0;
                    victim.Vel = FixVec2.Zero;
                    if (victim.Kind == UnitKind.Tank)
                    {
                        map.SetDynamicBlockedCircle(victim.Pos, Fix32.FromMilli(3800), true, deferVersionBump: true);
                        anyNewWreck = true;
                    }
                }
                else if (logistics)
                {
                    int hpPct = (victim.Hp * 100) / Math.Max(1, victim.MaxHp);
                    victim.MobilityDamagePct = hpPct >= 50 ? (byte)0 : (hpPct >= 25 ? (byte)25 : (byte)45);
                }
            }

            if (anyNewWreck)
            {
                map.FlushPendingDynamicVersion();
                for (int i = 0; i < Units.Length; i++)
                {
                    ref OosUnitRecord u = ref Units[i];
                    if (u.Alive == 0 || u.Kind == UnitKind.Drone) continue;
                    int cx = map.WorldToCellX(u.Pos.X);
                    int cz = map.WorldToCellZ(u.Pos.Z);
                    if (map.IsBlocked(cx, cz, allowWading) &&
                        map.FindNearestWalkableCell(cx, cz, 10, allowWading, out int nx, out int nz))
                    {
                        u.Pos = map.CellCenterWorld(nx, nz);
                    }
                }
            }

            // 3) Outposts 1 Hz mirror
            if (config.EnableOutpostMode && OutpostCount > 0 && WinnerTeam == 0)
            {
                int blueOwned = 0;
                int redOwned = 0;
                for (int o = 0; o < OutpostCount; o++)
                {
                    ref OutpostState op = ref Outposts[o];
                    long rSq = (long)op.CaptureRadius.Raw * op.CaptureRadius.Raw;
                    long ox = op.Pos.X.Raw;
                    long oz = op.Pos.Z.Raw;

                    int blueW = 0;
                    int redW = 0;
                    for (int i = 0; i < Units.Length; i++)
                    {
                        ref readonly OosUnitRecord u = ref Units[i];
                        if (u.Alive == 0 || u.Kind == UnitKind.Drone) continue;
                        long dx = u.Pos.X.Raw - ox;
                        long dz = u.Pos.Z.Raw - oz;
                        if (dx * dx + dz * dz > rSq) continue;
                        int w = u.Kind == UnitKind.Tank ? 3 : 1;
                        if (u.Team == Team.Blue) blueW += w;
                        else redW += w;
                    }

                    if (blueW > 0 && redW > 0)
                    {
                        op.Contested = 1;
                    }
                    else
                    {
                        op.Contested = 0;
                        int delta = 0;
                        if (blueW > 0) delta = Math.Min(4, 1 + (blueW - 1) / 3) * 20;
                        else if (redW > 0) delta = -Math.Min(4, 1 + (redW - 1) / 3) * 20;

                        if (delta != 0)
                        {
                            int np = op.CaptureProgress + delta;
                            if (np > 100) np = 100;
                            if (np < -100) np = -100;
                            op.CaptureProgress = np;
                            if (np == 100) op.Owner = 1;
                            else if (np == -100) op.Owner = 2;
                            else if ((op.Owner == 1 && np <= 0) || (op.Owner == 2 && np >= 0)) op.Owner = 0;
                        }
                    }

                    if (op.Owner == 1) blueOwned++;
                    else if (op.Owner == 2) redOwned++;
                }

                if (blueOwned > 0) RedTickets = Math.Max(0, RedTickets - blueOwned * 2);
                if (redOwned > 0) BlueTickets = Math.Max(0, BlueTickets - redOwned * 2);

                int blueAlive = 0, redAlive = 0;
                for (int i = 0; i < Units.Length; i++)
                {
                    if (Units[i].Alive == 0) continue;
                    if (Units[i].Team == Team.Blue) blueAlive++;
                    else redAlive++;
                }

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
                else if (redAlive == 0 && blueAlive > 0)
                {
                    WinnerTeam = 1;
                    WinReason = 2;
                }
                else if (blueAlive == 0 && redAlive > 0)
                {
                    WinnerTeam = 2;
                    WinReason = 2;
                }
            }

            // 4) Strict-conserved Blue depot resupply (units within 36m of blueDepotPos)
            if (logistics && (depotAmmoReserve > 0 || depotFuelReserveMilli > 0))
            {
                Fix32 r = Fix32.FromInt(36);
                long rSq = (long)r.Raw * r.Raw;
                for (int i = 0; i < Units.Length; i++)
                {
                    ref OosUnitRecord u = ref Units[i];
                    if (u.Alive == 0 || u.Team != Team.Blue) continue;
                    long dx = u.Pos.X.Raw - blueDepotPos.X.Raw;
                    long dz = u.Pos.Z.Raw - blueDepotPos.Z.Raw;
                    if (dx * dx + dz * dz > rSq) continue;

                    if (depotAmmoReserve > 0 && u.Ammo < u.MaxAmmo)
                    {
                        int addA = Math.Min(2, Math.Min(u.MaxAmmo - u.Ammo, depotAmmoReserve));
                        u.Ammo += addA;
                        depotAmmoReserve -= addA;
                    }
                    if (depotFuelReserveMilli > 0 && u.MaxFuelMilli > 0 && u.FuelMilli < u.MaxFuelMilli)
                    {
                        int addF = Math.Min(4000, Math.Min(u.MaxFuelMilli - u.FuelMilli, depotFuelReserveMilli));
                        u.FuelMilli += addF;
                        depotFuelReserveMilli -= addF;
                    }
                }
            }
        }

        private static FixVec2 ClampToMap(SimMapGrid map, FixVec2 pos)
        {
            Fix32 pad = map.CellSize;
            Fix32 minX = map.OriginX + pad;
            Fix32 maxX = map.OriginX + map.CellSize * map.Width - pad;
            Fix32 minZ = map.OriginZ + pad;
            Fix32 maxZ = map.OriginZ + map.CellSize * map.Height - pad;
            return new FixVec2(
                Fix32.Clamp(pos.X, minX, maxX),
                Fix32.Clamp(pos.Z, minZ, maxZ));
        }

        private static Fix32 ApplySpeedScale(in OosUnitRecord u, Fix32 speed)
        {
            if (u.MaxFuelMilli > 0 && u.FuelMilli <= 0) return Fix32.Zero;
            int pct = 100 - u.MobilityDamagePct;
            if (pct <= 0) pct = 10;
            return (speed * pct) / 100;
        }

        private static Fix32 GetBaseSpeedPerSec(UnitKind kind, in SimConfig cfg)
        {
            switch (kind)
            {
                case UnitKind.Tank: return cfg.TankSpeed;
                case UnitKind.Rifleman: return Fix32.FromMilli(5200);
                case UnitKind.Sniper: return Fix32.FromMilli(4600);
                case UnitKind.Drone: return Fix32.FromInt(14);
                default: return cfg.TankSpeed;
            }
        }

        private static Fix32 GetKindRange(UnitKind kind, in SimConfig cfg)
        {
            switch (kind)
            {
                case UnitKind.Tank: return cfg.AttackRange;
                case UnitKind.Rifleman: return Fix32.FromInt(28);
                case UnitKind.Sniper: return Fix32.FromInt(48);
                case UnitKind.Drone: return Fix32.FromInt(34);
                default: return cfg.AttackRange;
            }
        }

        private static int GetKindReloadTicks(UnitKind kind, in SimConfig cfg)
        {
            switch (kind)
            {
                case UnitKind.Tank: return Math.Max(1, cfg.ReloadTicks);
                case UnitKind.Rifleman: return 12;
                case UnitKind.Sniper: return 40;
                case UnitKind.Drone: return 30;
                default: return Math.Max(1, cfg.ReloadTicks);
            }
        }

        private static int GetKindDamage(UnitKind kind, in SimConfig cfg)
        {
            switch (kind)
            {
                case UnitKind.Tank: return cfg.ProjectileDamage;
                case UnitKind.Rifleman: return 7;
                case UnitKind.Sniper: return 19;
                case UnitKind.Drone: return 28;
                default: return cfg.ProjectileDamage;
            }
        }

        private static uint NextUInt(ref uint state)
        {
            uint x = state != 0 ? state : 0x9E3779B9u;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            state = x;
            return x;
        }
    }

    public sealed class SectorState
    {
        public int SectorId;
        public string Name = "";
        public SectorBiomeKind Biome;
        public SectorSimMode Mode;
        public SimConfig Config;
        public SimMapGrid MapGrid;
        public SimWorld LiveWorld;
        public OosSectorProxy OosProxy;
        public byte[] FrozenWorldBytes;
        public FixVec2 BlueDepotPos;
        public FixVec2 RedDepotPos;
        public int DepotAmmoReserve;
        public int DepotFuelReserveMilli;
        public int OosStepsRun;
        public int SwitchInCount;
        public int SwitchOutCount;
    }

    public sealed class MultiSectorSession
    {
        public int GlobalTick;
        public int ActiveSectorId;
        public SectorState[] Sectors = Array.Empty<SectorState>();
        public List<InterSectorConvoy> Convoys = new List<InterSectorConvoy>();
        public int NextConvoyId = 1;
        public uint SessionRngState = 0x517CC1B7u;
        public Func<Fix32, Fix32, Fix32> GroundHeightSampler;

        public SectorState ActiveSector => Sectors[ActiveSectorId];

        public void StepGlobalTick()
        {
            GlobalTick++;

            var active = Sectors[ActiveSectorId];
            if (active.LiveWorld != null)
                active.LiveWorld.Step();

            if ((GlobalTick % 20) == 0)
            {
                // 1) Active IS sector strict-conserved depot resupply (1 Hz)
                if (active.LiveWorld != null && active.Config.EnableLogisticsState)
                    ResupplyInSectorFromDepot(active);

                // 2) Background OOS sectors 1 Hz coarse sim
                for (int i = 0; i < Sectors.Length; i++)
                {
                    var sec = Sectors[i];
                    if (sec.SectorId == ActiveSectorId || sec.Mode != SectorSimMode.OutOfSector || sec.OosProxy == null)
                        continue;

                    sec.OosProxy.StepOneSecond(
                        sec.MapGrid,
                        in sec.Config,
                        sec.BlueDepotPos,
                        ref sec.DepotAmmoReserve,
                        ref sec.DepotFuelReserveMilli);
                    sec.OosStepsRun++;
                }

                // 3) Convoy arrival delivery
                for (int c = 0; c < Convoys.Count; c++)
                {
                    var cv = Convoys[c];
                    if (!cv.Delivered && GlobalTick >= cv.ArrivalTick)
                    {
                        cv.Delivered = true;
                        var dst = Sectors[cv.TargetSectorId];
                        dst.DepotAmmoReserve += cv.AmmoPayload;
                        dst.DepotFuelReserveMilli += cv.FuelMilliPayload;
                    }
                }
            }
        }

        public InterSectorConvoy DispatchSupplyConvoy(int srcSectorId, int dstSectorId, Team team, int ammo, int fuelMilli, int transitTicks = 100)
        {
            if (srcSectorId < 0 || srcSectorId >= Sectors.Length) throw new ArgumentOutOfRangeException(nameof(srcSectorId));
            if (dstSectorId < 0 || dstSectorId >= Sectors.Length) throw new ArgumentOutOfRangeException(nameof(dstSectorId));
            if (srcSectorId == dstSectorId) throw new ArgumentException("Source and destination sectors must differ.");

            var src = Sectors[srcSectorId];
            int sendAmmo = Math.Max(0, Math.Min(ammo, src.DepotAmmoReserve));
            int sendFuel = Math.Max(0, Math.Min(fuelMilli, src.DepotFuelReserveMilli));
            src.DepotAmmoReserve -= sendAmmo;
            src.DepotFuelReserveMilli -= sendFuel;

            var cv = new InterSectorConvoy
            {
                ConvoyId = NextConvoyId++,
                SourceSectorId = srcSectorId,
                TargetSectorId = dstSectorId,
                Team = team,
                DispatchTick = GlobalTick,
                ArrivalTick = GlobalTick + Math.Max(20, transitTicks),
                AmmoPayload = sendAmmo,
                FuelMilliPayload = sendFuel,
                Delivered = false
            };
            Convoys.Add(cv);
            return cv;
        }

        public (SectorAuditSnapshot beforeOld, SectorAuditSnapshot afterOld, SectorAuditSnapshot beforeNew, SectorAuditSnapshot afterNew)
            SwitchActiveSector(int targetSectorId)
        {
            if (targetSectorId < 0 || targetSectorId >= Sectors.Length)
                throw new ArgumentOutOfRangeException(nameof(targetSectorId));

            var cur = Sectors[ActiveSectorId];
            if (targetSectorId == ActiveSectorId)
            {
                var snap = AuditSector(ActiveSectorId);
                return (snap, snap, snap, snap);
            }

            // 1) Prepare current IS sector for clean dehydration
            if (cur.LiveWorld != null)
            {
                cur.LiveWorld.ClearTransientProjectilesForHandoff();
                cur.LiveWorld.MarkDynamicBlockedFromWrecks();
                NudgeBlockedGroundUnits(cur.LiveWorld);
                cur.LiveWorld.SyncAllSnapshotsToCurrent();
            }

            SectorAuditSnapshot beforeOld = AuditSector(cur.SectorId);

            // 2) InSector -> OutOfSector
            if (cur.LiveWorld != null)
            {
                cur.FrozenWorldBytes = cur.LiveWorld.SaveStateBytes();
                uint proxySeed = SessionRngState ^ (uint)((cur.SectorId + 1) * 7919 + GlobalTick * 17);
                cur.OosProxy = OosSectorProxy.CaptureFromWorld(cur.LiveWorld, proxySeed);
                cur.MapGrid = cur.LiveWorld.Map;
                cur.LiveWorld = null;
            }
            cur.Mode = SectorSimMode.OutOfSector;
            cur.SwitchOutCount++;
            SectorAuditSnapshot afterOld = AuditSector(cur.SectorId);

            // 3) OutOfSector -> InSector
            var next = Sectors[targetSectorId];
            SectorAuditSnapshot beforeNew = AuditSector(next.SectorId);

            if (next.LiveWorld == null)
            {
                if (next.FrozenWorldBytes == null || next.FrozenWorldBytes.Length == 0)
                    throw new InvalidOperationException($"Sector {targetSectorId} missing FrozenWorldBytes.");

                SimWorld hydrated = SimWorld.LoadFromStateBytes(next.FrozenWorldBytes, GroundHeightSampler);
                hydrated.SetTickForHandoff(GlobalTick);
                if (next.OosProxy != null)
                    next.OosProxy.ApplyToWorld(hydrated);
                else
                {
                    hydrated.MarkDynamicBlockedFromWrecks();
                    NudgeBlockedGroundUnits(hydrated);
                    hydrated.SyncAllSnapshotsToCurrent();
                }

                next.LiveWorld = hydrated;
                next.MapGrid = hydrated.Map;
                next.OosProxy = null;
                next.FrozenWorldBytes = null;
            }

            next.Mode = SectorSimMode.InSector;
            next.SwitchInCount++;
            ActiveSectorId = targetSectorId;
            SectorAuditSnapshot afterNew = AuditSector(next.SectorId);

            return (beforeOld, afterOld, beforeNew, afterNew);
        }

        public void IssueAllOutEngagement()
        {
            for (int s = 0; s < Sectors.Length; s++)
            {
                var sec = Sectors[s];
                bool isCity = sec.Biome == SectorBiomeKind.CyberCity;
                FixVec2 blueGoal = MultiSectorWorldFactory.FindSafeSpawn(
                    sec.MapGrid, sec.Config.AllowTankWading, isCity ? 24 : 18, -10);
                FixVec2 redGoal = MultiSectorWorldFactory.FindSafeSpawn(
                    sec.MapGrid, sec.Config.AllowTankWading, isCity ? 16 : 20, -10);

                if (sec.Mode == SectorSimMode.InSector && sec.LiveWorld != null)
                {
                    var w = sec.LiveWorld;
                    var bIds = new List<int>(24);
                    var rIds = new List<int>(24);
                    for (int i = 0; i < w.TankCount; i++)
                    {
                        if (w.Tanks[i].Alive == 0) continue;
                        if (w.Tanks[i].Team == Team.Blue) bIds.Add(i);
                        else rIds.Add(i);
                    }
                    if (bIds.Count > 0)
                    {
                        w.EnqueueCommand(new SimCommand
                        {
                            ExecuteTick = w.CurrentTick + 1,
                            Seq = 1,
                            Type = CommandType.AttackMove,
                            Team = Team.Blue,
                            TargetPos = blueGoal,
                            UnitIds = bIds.ToArray()
                        });
                    }
                    if (rIds.Count > 0)
                    {
                        w.EnqueueCommand(new SimCommand
                        {
                            ExecuteTick = w.CurrentTick + 1,
                            Seq = 2,
                            Type = CommandType.AttackMove,
                            Team = Team.Red,
                            TargetPos = redGoal,
                            UnitIds = rIds.ToArray()
                        });
                    }
                }
                else if (sec.OosProxy != null)
                {
                    var p = sec.OosProxy;
                    for (int i = 0; i < p.Units.Length; i++)
                    {
                        ref OosUnitRecord u = ref p.Units[i];
                        if (u.Alive == 0) continue;
                        FixVec2 g = u.Team == Team.Blue ? blueGoal : redGoal;
                        u.OrderType = OrderType.AttackMove;
                        u.OrderTargetPos = g;
                        u.AssignedGoalPos = g;
                        u.FlowGoalPos = g;
                        u.Arrived = 0;
                    }
                }
            }
        }

        public SectorAuditSnapshot AuditSector(int sectorId)
        {
            var sec = Sectors[sectorId];
            var audit = new SectorAuditSnapshot
            {
                SectorId = sectorId,
                Mode = sec.Mode,
                DepotAmmoReserve = sec.DepotAmmoReserve,
                DepotFuelReserveMilli = sec.DepotFuelReserveMilli
            };

            if (sec.Mode == SectorSimMode.InSector && sec.LiveWorld != null)
            {
                SimWorld w = sec.LiveWorld;
                audit.OutpostCount = w.OutpostCount;
                audit.BlueTickets = w.BlueTickets;
                audit.RedTickets = w.RedTickets;
                audit.WinnerTeam = w.WinnerTeam;
                audit.WinReason = w.WinReason;
                audit.TotalAmmoFired = w.TotalAmmoFired;
                audit.TotalFuelBurnedMilli = w.TotalFuelBurnedMilli;

                for (int i = 0; i < w.TankCount; i++)
                {
                    ref readonly TankState t = ref w.Tanks[i];
                    audit.SumAllUnitAmmo += t.Ammo;
                    audit.SumAllUnitFuelMilli += t.FuelMilli;
                    if (t.Alive == 0) continue;

                    audit.AliveTotal++;
                    if (t.Team == Team.Blue) audit.AliveBlue++; else audit.AliveRed++;
                    switch (t.Kind)
                    {
                        case UnitKind.Tank: audit.AliveTank++; break;
                        case UnitKind.Rifleman: audit.AliveRifleman++; break;
                        case UnitKind.Sniper: audit.AliveSniper++; break;
                        case UnitKind.Drone: audit.AliveDrone++; break;
                    }
                    audit.SumHp += t.Hp;
                    audit.SumAmmo += t.Ammo;
                    audit.SumFuelMilli += t.FuelMilli;
                    audit.SumSupplyCargo += t.SupplyCargo;
                    if (t.OrderType != OrderType.None) audit.UnitsWithActiveOrders++;

                    if (IsSolidUnitOverlap(w.Map, t.Kind, t.Pos, w.Config.AllowTankWading))
                        audit.UnitsOnBlockedCells++;
                }
            }
            else if (sec.OosProxy != null)
            {
                var p = sec.OosProxy;
                audit.OutpostCount = p.OutpostCount;
                audit.BlueTickets = p.BlueTickets;
                audit.RedTickets = p.RedTickets;
                audit.WinnerTeam = p.WinnerTeam;
                audit.WinReason = p.WinReason;
                audit.TotalAmmoFired = p.TotalAmmoFired;
                audit.TotalFuelBurnedMilli = p.TotalFuelBurnedMilli;

                for (int i = 0; i < p.Units.Length; i++)
                {
                    ref readonly OosUnitRecord u = ref p.Units[i];
                    audit.SumAllUnitAmmo += u.Ammo;
                    audit.SumAllUnitFuelMilli += u.FuelMilli;
                    if (u.Alive == 0) continue;

                    audit.AliveTotal++;
                    if (u.Team == Team.Blue) audit.AliveBlue++; else audit.AliveRed++;
                    switch (u.Kind)
                    {
                        case UnitKind.Tank: audit.AliveTank++; break;
                        case UnitKind.Rifleman: audit.AliveRifleman++; break;
                        case UnitKind.Sniper: audit.AliveSniper++; break;
                        case UnitKind.Drone: audit.AliveDrone++; break;
                    }
                    audit.SumHp += u.Hp;
                    audit.SumAmmo += u.Ammo;
                    audit.SumFuelMilli += u.FuelMilli;
                    audit.SumSupplyCargo += u.SupplyCargo;
                    if (u.OrderType != OrderType.None) audit.UnitsWithActiveOrders++;

                    if (sec.MapGrid != null && IsSolidUnitOverlap(sec.MapGrid, u.Kind, u.Pos, sec.Config.AllowTankWading))
                        audit.UnitsOnBlockedCells++;
                }
            }

            return audit;
        }

        private static bool IsSolidUnitOverlap(SimMapGrid map, UnitKind kind, FixVec2 pos, bool allowWading)
        {
            if (kind == UnitKind.Drone) return false;
            int cx = map.WorldToCellX(pos.X);
            int cz = map.WorldToCellZ(pos.Z);
            if (!map.InBounds(cx, cz)) return true;
            if (map.IsRawStaticBlocked(cx, cz, allowWading)) return true;
            return kind == UnitKind.Tank && map.DynamicBlocked[map.CellIndex(cx, cz)] != 0;
        }

        public void GetCampaignMassTotals(
            out long totalUnitAmmo,
            out long totalFiredAmmo,
            out long totalDepotAmmo,
            out long inTransitAmmo,
            out long totalUnitFuelMilli,
            out long totalBurnedFuelMilli,
            out long totalDepotFuelMilli,
            out long inTransitFuelMilli)
        {
            totalUnitAmmo = 0;
            totalFiredAmmo = 0;
            totalDepotAmmo = 0;
            inTransitAmmo = 0;
            totalUnitFuelMilli = 0;
            totalBurnedFuelMilli = 0;
            totalDepotFuelMilli = 0;
            inTransitFuelMilli = 0;

            for (int i = 0; i < Sectors.Length; i++)
            {
                var a = AuditSector(i);
                totalUnitAmmo += a.SumAllUnitAmmo;
                totalFiredAmmo += a.TotalAmmoFired;
                totalDepotAmmo += a.DepotAmmoReserve;
                totalUnitFuelMilli += a.SumAllUnitFuelMilli;
                totalBurnedFuelMilli += a.TotalFuelBurnedMilli;
                totalDepotFuelMilli += a.DepotFuelReserveMilli;
            }

            for (int c = 0; c < Convoys.Count; c++)
            {
                if (!Convoys[c].Delivered)
                {
                    inTransitAmmo += Convoys[c].AmmoPayload;
                    inTransitFuelMilli += Convoys[c].FuelMilliPayload;
                }
            }
        }

        public ulong ComputeCampaignHash()
        {
            ulong h = 14695981039346656037UL;
            h = Fnv(h, (uint)GlobalTick);
            h = Fnv(h, (uint)ActiveSectorId);
            h = Fnv(h, (uint)NextConvoyId);
            h = Fnv(h, SessionRngState);
            h = Fnv(h, (uint)Convoys.Count);
            for (int i = 0; i < Convoys.Count; i++)
            {
                var cv = Convoys[i];
                h = Fnv(h, (uint)cv.ConvoyId);
                h = Fnv(h, (uint)cv.SourceSectorId);
                h = Fnv(h, (uint)cv.TargetSectorId);
                h = Fnv(h, (uint)cv.DispatchTick);
                h = Fnv(h, (uint)cv.ArrivalTick);
                h = Fnv(h, (uint)cv.AmmoPayload);
                h = Fnv(h, (uint)cv.FuelMilliPayload);
                h = Fnv(h, cv.Delivered ? 1u : 0u);
            }

            h = Fnv(h, (uint)Sectors.Length);
            for (int s = 0; s < Sectors.Length; s++)
            {
                var sec = Sectors[s];
                h = Fnv(h, (uint)sec.SectorId);
                h = Fnv(h, (uint)sec.Biome);
                h = Fnv(h, (uint)sec.Mode);
                h = Fnv(h, (uint)sec.DepotAmmoReserve);
                h = Fnv(h, (uint)sec.DepotFuelReserveMilli);
                h = Fnv(h, (uint)sec.OosStepsRun);
                h = Fnv(h, (uint)sec.SwitchInCount);
                h = Fnv(h, (uint)sec.SwitchOutCount);
                h = Fnv(h, (uint)sec.BlueDepotPos.X.Raw);
                h = Fnv(h, (uint)sec.BlueDepotPos.Z.Raw);
                h = Fnv(h, (uint)sec.RedDepotPos.X.Raw);
                h = Fnv(h, (uint)sec.RedDepotPos.Z.Raw);

                if (sec.Mode == SectorSimMode.InSector && sec.LiveWorld != null)
                {
                    ulong wh = sec.LiveWorld.LastStateHash;
                    h = Fnv(h, (uint)wh);
                    h = Fnv(h, (uint)(wh >> 32));
                }
                else
                {
                    if (sec.FrozenWorldBytes != null)
                    {
                        h = Fnv(h, (uint)sec.FrozenWorldBytes.Length);
                        for (int b = 0; b < sec.FrozenWorldBytes.Length; b++)
                            h = FnvByte(h, sec.FrozenWorldBytes[b]);
                    }
                    if (sec.OosProxy != null)
                    {
                        var p = sec.OosProxy;
                        h = Fnv(h, p.RngState);
                        h = Fnv(h, (uint)p.StepsRun);
                        h = Fnv(h, (uint)p.TotalAmmoFired);
                        h = Fnv(h, (uint)(p.TotalAmmoFired >> 32));
                        h = Fnv(h, (uint)p.TotalFuelBurnedMilli);
                        h = Fnv(h, (uint)(p.TotalFuelBurnedMilli >> 32));
                        h = Fnv(h, (uint)p.BlueTickets);
                        h = Fnv(h, (uint)p.RedTickets);
                        h = Fnv(h, p.WinnerTeam);
                        h = Fnv(h, p.WinReason);
                        h = Fnv(h, (uint)p.OutpostCount);
                        for (int o = 0; o < p.OutpostCount; o++)
                        {
                            h = Fnv(h, p.Outposts[o].Owner);
                            h = Fnv(h, (uint)p.Outposts[o].CaptureProgress);
                            h = Fnv(h, p.Outposts[o].Contested);
                        }
                        h = Fnv(h, (uint)p.Units.Length);
                        for (int u = 0; u < p.Units.Length; u++)
                        {
                            ref readonly OosUnitRecord ur = ref p.Units[u];
                            h = Fnv(h, ur.Alive);
                            h = Fnv(h, (uint)ur.Pos.X.Raw);
                            h = Fnv(h, (uint)ur.Pos.Z.Raw);
                            h = Fnv(h, (uint)ur.Vel.X.Raw);
                            h = Fnv(h, (uint)ur.Vel.Z.Raw);
                            h = Fnv(h, (uint)ur.HullAngle.Raw);
                            h = Fnv(h, (uint)ur.TurretAngle.Raw);
                            h = Fnv(h, (uint)ur.Hp);
                            h = Fnv(h, (uint)ur.ReloadTicks);
                            h = Fnv(h, (uint)ur.Ammo);
                            h = Fnv(h, (uint)ur.FuelMilli);
                            h = Fnv(h, ur.MobilityDamagePct);
                            h = Fnv(h, (uint)ur.SupplyCargo);
                            h = Fnv(h, ur.Arrived);
                            h = Fnv(h, (uint)ur.OrderType);
                            h = Fnv(h, (uint)ur.OrderTargetPos.X.Raw);
                            h = Fnv(h, (uint)ur.OrderTargetPos.Z.Raw);
                        }
                    }
                    if (sec.MapGrid != null)
                    {
                        h = Fnv(h, (uint)sec.MapGrid.DynamicVersion);
                        for (int d = 0; d < sec.MapGrid.DynamicBlocked.Length; d++)
                            if (sec.MapGrid.DynamicBlocked[d] != 0)
                                h = Fnv(h, (uint)d);
                    }
                }
            }
            return h;
        }

        public byte[] SaveCampaignBytes()
        {
            ulong campaignHash = ComputeCampaignHash();
            using (var ms = new MemoryStream())
            {
                using (var ds = new DeflateStream(ms, CompressionLevel.Fastest, true))
                using (var bw = new BinaryWriter(ds, Encoding.UTF8, true))
                {
                    bw.Write(0x4D534331u); // "MSC1"
                    bw.Write(1);           // format version
                    bw.Write(GlobalTick);
                    bw.Write(ActiveSectorId);
                    bw.Write(NextConvoyId);
                    bw.Write(SessionRngState);
                    bw.Write(campaignHash);

                    bw.Write(Convoys.Count);
                    for (int i = 0; i < Convoys.Count; i++)
                    {
                        var cv = Convoys[i];
                        bw.Write(cv.ConvoyId);
                        bw.Write(cv.SourceSectorId);
                        bw.Write(cv.TargetSectorId);
                        bw.Write((byte)cv.Team);
                        bw.Write(cv.DispatchTick);
                        bw.Write(cv.ArrivalTick);
                        bw.Write(cv.AmmoPayload);
                        bw.Write(cv.FuelMilliPayload);
                        bw.Write(cv.Delivered);
                    }

                    bw.Write(Sectors.Length);
                    for (int s = 0; s < Sectors.Length; s++)
                    {
                        var sec = Sectors[s];
                        bw.Write(sec.SectorId);
                        bw.Write(sec.Name ?? "");
                        bw.Write((byte)sec.Biome);
                        bw.Write((byte)sec.Mode);
                        SimWorldSnapshotCodec.WriteConfig(bw, in sec.Config);
                        bw.Write(sec.BlueDepotPos.X.Raw);
                        bw.Write(sec.BlueDepotPos.Z.Raw);
                        bw.Write(sec.RedDepotPos.X.Raw);
                        bw.Write(sec.RedDepotPos.Z.Raw);
                        bw.Write(sec.DepotAmmoReserve);
                        bw.Write(sec.DepotFuelReserveMilli);
                        bw.Write(sec.OosStepsRun);
                        bw.Write(sec.SwitchInCount);
                        bw.Write(sec.SwitchOutCount);

                        if (sec.Mode == SectorSimMode.InSector && sec.LiveWorld != null)
                        {
                            byte[] worldBytes = sec.LiveWorld.SaveStateBytes();
                            bw.Write(worldBytes.Length);
                            bw.Write(worldBytes);
                        }
                        else
                        {
                            byte[] frozen = sec.FrozenWorldBytes ?? Array.Empty<byte>();
                            bw.Write(frozen.Length);
                            if (frozen.Length > 0) bw.Write(frozen);

                            bool hasProxy = sec.OosProxy != null;
                            bw.Write(hasProxy);
                            if (hasProxy)
                                WriteOosProxy(bw, sec.OosProxy);

                            bool hasMap = sec.MapGrid != null;
                            bw.Write(hasMap);
                            if (hasMap)
                            {
                                byte[] rle = sec.MapGrid.EncodeStaticFlagsRle();
                                byte[] hm = sec.MapGrid.EncodeHeightMilli();
                                bw.Write(rle.Length);
                                bw.Write(rle);
                                bw.Write(hm.Length);
                                bw.Write(hm);
                                bw.Write(sec.MapGrid.DynamicVersion);
                                bw.Write(sec.MapGrid.PendingDynamicVersionBump);
                                bw.Write(sec.MapGrid.DynamicBlocked.Length);
                                bw.Write(sec.MapGrid.DynamicBlocked);
                            }
                        }
                    }
                    bw.Flush();
                }
                return ms.ToArray();
            }
        }

        public static MultiSectorSession LoadCampaignBytes(byte[] compressedData, Func<Fix32, Fix32, Fix32> groundHeightSampler = null)
        {
            if (compressedData == null || compressedData.Length == 0)
                throw new ArgumentException("Empty campaign bytes.", nameof(compressedData));

            using (var ms = new MemoryStream(compressedData))
            using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
            using (var br = new BinaryReader(ds, Encoding.UTF8))
            {
                uint magic = br.ReadUInt32();
                int version = br.ReadInt32();
                if (magic != 0x4D534331u || version != 1)
                    throw new InvalidDataException($"Unsupported campaign snapshot header: magic=0x{magic:X8} ver={version}");

                var session = new MultiSectorSession
                {
                    GlobalTick = br.ReadInt32(),
                    ActiveSectorId = br.ReadInt32(),
                    NextConvoyId = br.ReadInt32(),
                    SessionRngState = br.ReadUInt32(),
                    GroundHeightSampler = groundHeightSampler
                };
                ulong savedHash = br.ReadUInt64();

                int convoyCount = br.ReadInt32();
                session.Convoys = new List<InterSectorConvoy>(convoyCount);
                for (int i = 0; i < convoyCount; i++)
                {
                    session.Convoys.Add(new InterSectorConvoy
                    {
                        ConvoyId = br.ReadInt32(),
                        SourceSectorId = br.ReadInt32(),
                        TargetSectorId = br.ReadInt32(),
                        Team = (Team)br.ReadByte(),
                        DispatchTick = br.ReadInt32(),
                        ArrivalTick = br.ReadInt32(),
                        AmmoPayload = br.ReadInt32(),
                        FuelMilliPayload = br.ReadInt32(),
                        Delivered = br.ReadBoolean()
                    });
                }

                int sectorCount = br.ReadInt32();
                session.Sectors = new SectorState[sectorCount];
                for (int s = 0; s < sectorCount; s++)
                {
                    var sec = new SectorState
                    {
                        SectorId = br.ReadInt32(),
                        Name = br.ReadString(),
                        Biome = (SectorBiomeKind)br.ReadByte(),
                        Mode = (SectorSimMode)br.ReadByte(),
                        Config = SimWorldSnapshotCodec.ReadConfig(br),
                        BlueDepotPos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        RedDepotPos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        DepotAmmoReserve = br.ReadInt32(),
                        DepotFuelReserveMilli = br.ReadInt32(),
                        OosStepsRun = br.ReadInt32(),
                        SwitchInCount = br.ReadInt32(),
                        SwitchOutCount = br.ReadInt32()
                    };

                    if (sec.Mode == SectorSimMode.InSector)
                    {
                        int worldLen = br.ReadInt32();
                        byte[] worldBytes = br.ReadBytes(worldLen);
                        sec.LiveWorld = SimWorld.LoadFromStateBytes(worldBytes, groundHeightSampler);
                        sec.MapGrid = sec.LiveWorld.Map;
                    }
                    else
                    {
                        int frozenLen = br.ReadInt32();
                        sec.FrozenWorldBytes = frozenLen > 0 ? br.ReadBytes(frozenLen) : Array.Empty<byte>();
                        bool hasProxy = br.ReadBoolean();
                        if (hasProxy) sec.OosProxy = ReadOosProxy(br);

                        bool hasMap = br.ReadBoolean();
                        if (hasMap)
                        {
                            int rleLen = br.ReadInt32();
                            byte[] rle = br.ReadBytes(rleLen);
                            int hmLen = br.ReadInt32();
                            byte[] hm = br.ReadBytes(hmLen);
                            var grid = SimMapGrid.DecodeStaticFlagsRle(rle);
                            if (hmLen > 0) grid.DecodeHeightMilli(hm);
                            int dynVer = br.ReadInt32();
                            bool dynPending = br.ReadBoolean();
                            int dynLen = br.ReadInt32();
                            byte[] dynBytes = br.ReadBytes(dynLen);
                            Buffer.BlockCopy(dynBytes, 0, grid.DynamicBlocked, 0, Math.Min(dynLen, grid.DynamicBlocked.Length));
                            grid.RestoreDynamicVersion(dynVer, dynPending);
                            sec.MapGrid = grid;
                        }
                    }

                    session.Sectors[s] = sec;
                }

                ulong actualHash = session.ComputeCampaignHash();
                if (actualHash != savedHash)
                    throw new InvalidDataException($"Campaign hash mismatch after load: expected=0x{savedHash:X16} actual=0x{actualHash:X16}");

                return session;
            }
        }

        internal static void NudgeBlockedGroundUnits(SimWorld world)
        {
            bool allowWading = world.Config.AllowTankWading;
            for (int i = 0; i < world.TankCount; i++)
            {
                ref TankState t = ref world.Tanks[i];
                if (t.Alive == 0 || t.Kind == UnitKind.Drone) continue;
                int cx = world.Map.WorldToCellX(t.Pos.X);
                int cz = world.Map.WorldToCellZ(t.Pos.Z);
                if (world.Map.IsBlocked(cx, cz, allowWading) &&
                    world.Map.FindNearestWalkableCell(cx, cz, 12, allowWading, out int nx, out int nz))
                {
                    t.Pos = world.Map.CellCenterWorld(nx, nz);
                }
            }
        }

        private static void ResupplyInSectorFromDepot(SectorState sec)
        {
            if (sec.DepotAmmoReserve <= 0 && sec.DepotFuelReserveMilli <= 0) return;
            SimWorld w = sec.LiveWorld;
            Fix32 r = Fix32.FromInt(36);
            long rSq = (long)r.Raw * r.Raw;

            for (int i = 0; i < w.TankCount; i++)
            {
                ref readonly TankState t = ref w.Tanks[i];
                if (t.Alive == 0 || t.Team != Team.Blue) continue;
                long dx = t.Pos.X.Raw - sec.BlueDepotPos.X.Raw;
                long dz = t.Pos.Z.Raw - sec.BlueDepotPos.Z.Raw;
                if (dx * dx + dz * dz > rSq) continue;

                int addA = sec.DepotAmmoReserve > 0 && t.Ammo < t.MaxAmmo
                    ? Math.Min(2, Math.Min(t.MaxAmmo - t.Ammo, sec.DepotAmmoReserve))
                    : 0;
                int addF = sec.DepotFuelReserveMilli > 0 && t.MaxFuelMilli > 0 && t.FuelMilli < t.MaxFuelMilli
                    ? Math.Min(4000, Math.Min(t.MaxFuelMilli - t.FuelMilli, sec.DepotFuelReserveMilli))
                    : 0;
                if (addA > 0 || addF > 0)
                {
                    w.ResupplyUnit(i, addA, addF);
                    sec.DepotAmmoReserve -= addA;
                    sec.DepotFuelReserveMilli -= addF;
                }
            }
        }

        private static void WriteOosProxy(BinaryWriter bw, OosSectorProxy p)
        {
            bw.Write(p.RngState);
            bw.Write(p.StepsRun);
            bw.Write(p.TotalAmmoFired);
            bw.Write(p.TotalFuelBurnedMilli);
            bw.Write(p.BlueTickets);
            bw.Write(p.RedTickets);
            bw.Write(p.WinnerTeam);
            bw.Write(p.WinReason);
            bw.Write(p.OutpostCount);
            for (int i = 0; i < p.OutpostCount; i++)
            {
                bw.Write(p.Outposts[i].Id);
                bw.Write(p.Outposts[i].Pos.X.Raw);
                bw.Write(p.Outposts[i].Pos.Z.Raw);
                bw.Write(p.Outposts[i].CaptureRadius.Raw);
                bw.Write(p.Outposts[i].Owner);
                bw.Write(p.Outposts[i].CaptureProgress);
                bw.Write(p.Outposts[i].Contested);
            }
            bw.Write(p.Units.Length);
            for (int i = 0; i < p.Units.Length; i++)
            {
                ref readonly OosUnitRecord u = ref p.Units[i];
                bw.Write(u.Id);
                bw.Write((byte)u.Team);
                bw.Write((byte)u.Kind);
                bw.Write(u.Alive);
                bw.Write(u.Pos.X.Raw);
                bw.Write(u.Pos.Z.Raw);
                bw.Write(u.Vel.X.Raw);
                bw.Write(u.Vel.Z.Raw);
                bw.Write(u.HullAngle.Raw);
                bw.Write(u.HullAngVel.Raw);
                bw.Write(u.TurretAngle.Raw);
                bw.Write(u.Hp);
                bw.Write(u.MaxHp);
                bw.Write(u.ReloadTicks);
                bw.Write((byte)u.OrderType);
                bw.Write(u.OrderTargetPos.X.Raw);
                bw.Write(u.OrderTargetPos.Z.Raw);
                bw.Write(u.AssignedGoalPos.X.Raw);
                bw.Write(u.AssignedGoalPos.Z.Raw);
                bw.Write(u.FlowGoalPos.X.Raw);
                bw.Write(u.FlowGoalPos.Z.Raw);
                bw.Write(u.TacticalAnchor.X.Raw);
                bw.Write(u.TacticalAnchor.Z.Raw);
                bw.Write(u.HasTacticalAnchor);
                bw.Write(u.TacticalRole);
                bw.Write(u.HomePos.X.Raw);
                bw.Write(u.HomePos.Z.Raw);
                bw.Write(u.OrderTargetId);
                bw.Write(u.TrackDist.Raw);
                bw.Write(u.Arrived);
                bw.Write(u.MountedBikeId);
                bw.Write(u.Ammo);
                bw.Write(u.MaxAmmo);
                bw.Write(u.FuelMilli);
                bw.Write(u.MaxFuelMilli);
                bw.Write(u.MobilityDamagePct);
                bw.Write(u.SupplyCargo);
            }
        }

        private static OosSectorProxy ReadOosProxy(BinaryReader br)
        {
            var p = new OosSectorProxy
            {
                RngState = br.ReadUInt32(),
                StepsRun = br.ReadInt32(),
                TotalAmmoFired = br.ReadInt64(),
                TotalFuelBurnedMilli = br.ReadInt64(),
                BlueTickets = br.ReadInt32(),
                RedTickets = br.ReadInt32(),
                WinnerTeam = br.ReadByte(),
                WinReason = br.ReadByte(),
                OutpostCount = br.ReadInt32()
            };
            p.Outposts = new OutpostState[p.OutpostCount];
            for (int i = 0; i < p.OutpostCount; i++)
            {
                p.Outposts[i] = new OutpostState
                {
                    Id = br.ReadInt32(),
                    Pos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                    CaptureRadius = Fix32.FromRaw(br.ReadInt32()),
                    Owner = br.ReadByte(),
                    CaptureProgress = br.ReadInt32(),
                    Contested = br.ReadByte()
                };
            }
            int uLen = br.ReadInt32();
            p.Units = new OosUnitRecord[uLen];
            for (int i = 0; i < uLen; i++)
            {
                p.Units[i] = new OosUnitRecord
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
                    TrackDist = Fix32.FromRaw(br.ReadInt32()),
                    Arrived = br.ReadByte(),
                    MountedBikeId = br.ReadInt32(),
                    Ammo = br.ReadInt32(),
                    MaxAmmo = br.ReadInt32(),
                    FuelMilli = br.ReadInt32(),
                    MaxFuelMilli = br.ReadInt32(),
                    MobilityDamagePct = br.ReadByte(),
                    SupplyCargo = br.ReadInt32()
                };
            }
            return p;
        }

        private static ulong Fnv(ulong h, uint val)
        {
            h ^= val & 0xFFu; h *= 1099511628211UL;
            h ^= (val >> 8) & 0xFFu; h *= 1099511628211UL;
            h ^= (val >> 16) & 0xFFu; h *= 1099511628211UL;
            h ^= (val >> 24) & 0xFFu; h *= 1099511628211UL;
            return h;
        }

        private static ulong FnvByte(ulong h, byte b)
        {
            h ^= b;
            return h * 1099511628211UL;
        }
    }

    internal static class SimWorldSnapshotCodec
    {
        public static void WriteConfig(BinaryWriter bw, in SimConfig c)
        {
            bw.Write(c.TickRate);
            bw.Write(c.TickDt.Raw);
            bw.Write(c.CommandDelayTicks);
            bw.Write(c.TankRadius.Raw);
            bw.Write(c.TankSpeed.Raw);
            bw.Write(c.TankAccel.Raw);
            bw.Write(c.TankDecel.Raw);
            bw.Write(c.ForestSpeedMultiplier.Raw);
            bw.Write(c.HullTurnRateRad.Raw);
            bw.Write(c.HullTurnAccelRad.Raw);
            bw.Write(c.TurretTurnRateRad.Raw);
            bw.Write(c.FireConeRad.Raw);
            bw.Write(c.AttackRange.Raw);
            bw.Write(c.ReloadTicks);
            bw.Write(c.ProjectileSpeed.Raw);
            bw.Write(c.ProjectileLifeTicks);
            bw.Write(c.ProjectileDamage);
            bw.Write(c.TankMaxHp);
            bw.Write(c.AutoRetaliateLeash.Raw);
            bw.Write(c.GroupSlotSpacing.Raw);
            bw.Write(c.ArrivalRadius.Raw);
            bw.Write(c.AllowTankWading);
            bw.Write(c.EnableParallel);
            bw.Write(c.EnableOutpostMode);
            bw.Write(c.EnableLogisticsState);
        }

        public static SimConfig ReadConfig(BinaryReader br)
        {
            return new SimConfig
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
        }
    }

    public static class MultiSectorWorldFactory
    {
        public static SimMapGrid CreateDesertDefaultGrid()
        {
            var grid = new SimMapGrid(160, 100, Fix32.FromInt(-160), Fix32.FromInt(-100), Fix32.FromInt(2));
            // Shallow fordable creek in middle-south and desert rocky mesas in middle flanks
            StampRect(grid, -6, 6, -70, -28, SimMapGrid.FlagBlockMove);
            StampRect(grid, -14, -4, 18, 34, SimMapGrid.FlagSolidObstacle);
            StampRect(grid, 6, 16, 20, 36, SimMapGrid.FlagSolidObstacle);
            grid.BakeStaticClearance(Fix32.FromMilli(3500));
            return grid;
        }

        public static SimMapGrid CreateCityDefaultGrid()
        {
            var grid = new SimMapGrid(160, 100, Fix32.FromInt(-160), Fix32.FromInt(-100), Fix32.FromInt(2));
            // Eastern/central cyber city blocks (sight & move blocking) + forested parks
            int[] xs = { -30, -6, 22, 48 };
            int[] zs = { -34, 18 };
            for (int xi = 0; xi < xs.Length; xi++)
            {
                for (int zi = 0; zi < zs.Length; zi++)
                {
                    StampRect(grid, xs[xi], xs[xi] + 10, zs[zi], zs[zi] + 12,
                        (byte)(SimMapGrid.FlagSolidObstacle | SimMapGrid.FlagBuilding));
                }
            }
            StampRect(grid, -18, 12, -12, 8, SimMapGrid.FlagForest);
            grid.BakeStaticClearance(Fix32.FromMilli(3500));
            return grid;
        }

        public static MultiSectorSession CreateDefaultTwoSectorCampaign(
            SimMapGrid sector0Grid = null,
            SimMapGrid sector1Grid = null,
            bool enableLogistics = true,
            Func<Fix32, Fix32, Fix32> heightSampler = null,
            uint seed0 = 0x10A00001u,
            uint seed1 = 0x10A00002u,
            bool autoEngage = true)
        {
            SimMapGrid g0 = sector0Grid ?? CreateDesertDefaultGrid();
            SimMapGrid g1 = sector1Grid ?? CreateCityDefaultGrid();

            var cfg0 = SimConfig.CreateDefault();
            cfg0.EnableParallel = true;
            cfg0.EnableOutpostMode = true;
            cfg0.EnableLogisticsState = enableLogistics;
            cfg0.AllowTankWading = true;

            var cfg1 = cfg0;

            SimWorld w0 = BuildCombinedArmsSectorWorld(g0, cfg0, seed0, heightSampler, isCitySector: false, autoEngage: autoEngage);
            SimWorld w1 = BuildCombinedArmsSectorWorld(g1, cfg1, seed1, heightSampler, isCitySector: true, autoEngage: autoEngage);

            // Step 2 warmup ticks so ExecuteTick=1 orders are promoted onto active TankStates before Sector 1 freezes to OOS
            w0.Step();
            w0.Step();
            w1.Step();
            w1.Step();

            var s0 = new SectorState
            {
                SectorId = 0,
                Name = "DesertOutpost (Arid Front)",
                Biome = SectorBiomeKind.DesertOutpost,
                Mode = SectorSimMode.InSector,
                Config = cfg0,
                MapGrid = g0,
                LiveWorld = w0,
                BlueDepotPos = FixVec2.FromInts(-68, -14),
                RedDepotPos = FixVec2.FromInts(120, -14),
                DepotAmmoReserve = 400,
                DepotFuelReserveMilli = 500000
            };

            w1.ClearTransientProjectilesForHandoff();
            w1.MarkDynamicBlockedFromWrecks();
            MultiSectorSession.NudgeBlockedGroundUnits(w1);
            w1.SyncAllSnapshotsToCurrent();

            var s1 = new SectorState
            {
                SectorId = 1,
                Name = "CyberCity (Metro District)",
                Biome = SectorBiomeKind.CyberCity,
                Mode = SectorSimMode.OutOfSector,
                Config = cfg1,
                MapGrid = g1,
                LiveWorld = null,
                FrozenWorldBytes = w1.SaveStateBytes(),
                OosProxy = OosSectorProxy.CaptureFromWorld(w1, seed1 ^ 0x9E3779B9u),
                BlueDepotPos = FixVec2.FromInts(-68, -14),
                RedDepotPos = FixVec2.FromInts(120, -14),
                DepotAmmoReserve = 320,
                DepotFuelReserveMilli = 420000
            };

            return new MultiSectorSession
            {
                GlobalTick = 2,
                ActiveSectorId = 0,
                Sectors = new[] { s0, s1 },
                GroundHeightSampler = heightSampler
            };
        }

        public static SimWorld BuildCombinedArmsSectorWorld(
            SimMapGrid grid,
            SimConfig cfg,
            uint seed,
            Func<Fix32, Fix32, Fix32> heightSampler,
            bool isCitySector,
            bool autoEngage = true)
        {
            var world = new SimWorld(grid, cfg, seed, maxTanks: 128, maxProjectiles: 512);
            world.GroundHeightSampler = heightSampler ?? grid.SampleFixedHeight;

            var blueIds = new List<int>();
            var redIds = new List<int>();

            int bx0 = isCitySector ? -62 : -66;
            int rx0 = isCitySector ? 104 : 108;

            // Blue combined arms: 6 Tanks, 8 Riflemen, 2 Snipers, 2 Drones (18 units)
            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 2; c++)
                {
                    FixVec2 p = FindSafeSpawn(grid, cfg.AllowTankWading, bx0 + c * 10, -28 + r * 14);
                    blueIds.Add(world.SpawnUnit(UnitKind.Tank, Team.Blue, p, Fix32.Zero));
                }
            }
            for (int i = 0; i < 8; i++)
            {
                FixVec2 p = FindSafeSpawn(grid, cfg.AllowTankWading, bx0 - 12 + (i % 4) * 5, -24 + (i / 4) * 16);
                blueIds.Add(world.SpawnUnit(UnitKind.Rifleman, Team.Blue, p, Fix32.Zero));
            }
            for (int i = 0; i < 2; i++)
            {
                FixVec2 p = FindSafeSpawn(grid, cfg.AllowTankWading, bx0 - 18, -10 + i * 20);
                blueIds.Add(world.SpawnUnit(UnitKind.Sniper, Team.Blue, p, Fix32.Zero));
            }
            for (int i = 0; i < 2; i++)
            {
                blueIds.Add(world.SpawnUnit(UnitKind.Drone, Team.Blue, FixVec2.FromInts(bx0 - 8, -18 + i * 36), Fix32.Zero));
            }

            // Red combined arms: 6 Tanks, 8 Riflemen, 2 Snipers, 2 Drones (18 units)
            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 2; c++)
                {
                    FixVec2 p = FindSafeSpawn(grid, cfg.AllowTankWading, rx0 - c * 10, -28 + r * 14);
                    redIds.Add(world.SpawnUnit(UnitKind.Tank, Team.Red, p, Fix32.Pi));
                }
            }
            for (int i = 0; i < 8; i++)
            {
                FixVec2 p = FindSafeSpawn(grid, cfg.AllowTankWading, rx0 + 12 - (i % 4) * 5, -24 + (i / 4) * 16);
                redIds.Add(world.SpawnUnit(UnitKind.Rifleman, Team.Red, p, Fix32.Pi));
            }
            for (int i = 0; i < 2; i++)
            {
                FixVec2 p = FindSafeSpawn(grid, cfg.AllowTankWading, rx0 + 18, -10 + i * 20);
                redIds.Add(world.SpawnUnit(UnitKind.Sniper, Team.Red, p, Fix32.Pi));
            }
            for (int i = 0; i < 2; i++)
            {
                redIds.Add(world.SpawnUnit(UnitKind.Drone, Team.Red, FixVec2.FromInts(rx0 + 8, -18 + i * 36), Fix32.Pi));
            }

            world.FormInfantrySquads(8);
            world.ConfigureDefaultOutposts(500);

            if (autoEngage)
            {
                // Issue initial sector-appropriate AttackMove orders toward central outposts
                FixVec2 blueCenterGoal = FindSafeSpawn(grid, cfg.AllowTankWading, isCitySector ? 24 : 18, -10);
                FixVec2 redCenterGoal = FindSafeSpawn(grid, cfg.AllowTankWading, isCitySector ? 16 : 20, -10);

                world.EnqueueCommand(new SimCommand
                {
                    ExecuteTick = 1,
                    Seq = 1,
                    Type = CommandType.AttackMove,
                    Team = Team.Blue,
                    TargetPos = blueCenterGoal,
                    UnitIds = blueIds.ToArray()
                });
                world.EnqueueCommand(new SimCommand
                {
                    ExecuteTick = 1,
                    Seq = 2,
                    Type = CommandType.AttackMove,
                    Team = Team.Red,
                    TargetPos = redCenterGoal,
                    UnitIds = redIds.ToArray()
                });
            }

            return world;
        }

        internal static FixVec2 FindSafeSpawn(SimMapGrid grid, bool allowWading, int wx, int wz)
        {
            FixVec2 raw = FixVec2.FromInts(wx, wz);
            int cx = grid.WorldToCellX(raw.X);
            int cz = grid.WorldToCellZ(raw.Z);
            if (!grid.IsBlocked(cx, cz, allowWading)) return raw;
            if (grid.FindNearestWalkableCell(cx, cz, 16, allowWading, out int nx, out int nz))
                return grid.CellCenterWorld(nx, nz);
            return raw;
        }

        private static void StampRect(SimMapGrid grid, int minX, int maxX, int minZ, int maxZ, byte flag)
        {
            int cMinX = grid.WorldToCellX(Fix32.FromInt(minX));
            int cMaxX = grid.WorldToCellX(Fix32.FromInt(maxX));
            int cMinZ = grid.WorldToCellZ(Fix32.FromInt(minZ));
            int cMaxZ = grid.WorldToCellZ(Fix32.FromInt(maxZ));
            for (int cz = cMinZ; cz <= cMaxZ; cz++)
            {
                for (int cx = cMinX; cx <= cMaxX; cx++)
                {
                    if (!grid.InBounds(cx, cz)) continue;
                    grid.StaticFlags[grid.CellIndex(cx, cz)] |= flag;
                }
            }
        }
    }
}
