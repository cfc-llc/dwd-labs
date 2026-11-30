using System;

namespace Dwd.SimCore
{
    public enum Team : byte
    {
        Blue = 0,
        Red = 1
    }

    public enum UnitKind : byte
    {
        Tank = 0,
        Rifleman = 1,
        Sniper = 2,
        Drone = 3
    }

    public enum CoverKind : byte
    {
        None = 0,
        Tank = 1,
        Terrain = 2,
        Prone = 3,
        Crater = 4
    }

    public enum ProjectileKind : byte
    {
        TankShell = 0,
        RifleBullet = 1,
        SniperRound = 2,
        DroneBomb = 3
    }

    public enum OrderType : byte
    {
        None = 0,
        Move = 1,
        AttackUnit = 2,
        Stop = 3,
        AttackMove = 4,
        AttackGround = 5
    }

    public enum CommandType : byte
    {
        Move = 0,
        AttackUnit = 1,
        Stop = 2,
        AttackMove = 3,
        AttackGround = 4
    }

    public enum SimEventType : byte
    {
        Fired = 0,
        Hit = 1,
        Destroyed = 2,
        CoverBlock = 3,
        CraterCreated = 4
    }

    public struct SimCrater
    {
        public int Id;
        public FixVec2 Pos;
        public Fix32 Radius;
        public Fix32 Depth;
        public int CreatedTick;
    }

    public struct OutpostState
    {
        public int Id;
        public FixVec2 Pos;
        public Fix32 CaptureRadius;
        public byte Owner;          // 0=Neutral, 1=Blue, 2=Red
        public int CaptureProgress; // -100 (Red) .. 0 (Neutral) .. +100 (Blue)
        public byte Contested;      // 1 when both teams inside CaptureRadius
    }

    public struct SimConfig
    {
        public int TickRate;
        public Fix32 TickDt;
        public int CommandDelayTicks;

        public Fix32 TankRadius;
        public Fix32 TankSpeed;
        public Fix32 TankAccel;
        public Fix32 TankDecel;
        public Fix32 ForestSpeedMultiplier;
        public Fix32 HullTurnRateRad;
        public Fix32 HullTurnAccelRad;
        public Fix32 TurretTurnRateRad;
        public Fix32 FireConeRad;
        public Fix32 AttackRange;
        public int ReloadTicks;
        public Fix32 ProjectileSpeed;
        public int ProjectileLifeTicks;
        public int ProjectileDamage;
        public int TankMaxHp;
        public Fix32 AutoRetaliateLeash;
        public Fix32 GroupSlotSpacing;
        public Fix32 ArrivalRadius;
        public bool AllowTankWading;
        public bool EnableParallel;
        public bool EnableOutpostMode;
        public bool EnableLogisticsState;

        public static SimConfig CreateDefault()
        {
            // ~94.5 deg/s heavy hull turn with angular accel, 240 deg/s turret, 42% forest speed
            Fix32 pi = Fix32.Pi;
            return new SimConfig
            {
                TickRate = 20,
                TickDt = Fix32.FromRatio(1, 20),
                CommandDelayTicks = 2,
                TankRadius = Fix32.FromMilli(3500),
                TankSpeed = Fix32.FromInt(9),
                TankAccel = Fix32.FromMilli(4500),
                TankDecel = Fix32.FromMilli(7500),
                ForestSpeedMultiplier = Fix32.FromMilli(420),
                HullTurnRateRad = Fix32.FromMilli(1650),
                HullTurnAccelRad = Fix32.FromMilli(3800),
                TurretTurnRateRad = (pi * 4) / 3,     // 240 deg/s
                FireConeRad = pi / 15,                // 12 deg
                AttackRange = Fix32.FromInt(50),
                ReloadTicks = 36,                     // 1.8 s
                ProjectileSpeed = Fix32.FromInt(75),
                ProjectileLifeTicks = 24,             // 1.2 s max flight
                ProjectileDamage = 25,
                TankMaxHp = 100,
                AutoRetaliateLeash = Fix32.FromInt(36),
                GroupSlotSpacing = Fix32.FromMilli(13500),
                ArrivalRadius = Fix32.FromMilli(1600),
                EnableParallel = true
            };
        }
    }

    public struct TankState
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
        public int LastAttackerId;
        public Fix32 TrackDist;
        public byte Arrived;
        public int StuckTicks;
        public FixVec2 LastProgressPos;
        public int ProgressCheckTicks;
        public Fix32 GroupSettleRadius;
        public Fix32 BestSlotDist;
        public byte IsFiring;
        public FixVec2 AimTargetPos;
        public CoverKind Cover;
        public byte IsProne;
        public int MountedBikeId;
        public int TargetBikeId;
        public FixVec2 CoverGoalPos;
        public byte HasCoverGoal;
        public int CoverEvalCooldown;
        public Fix32 Altitude;
        public Fix32 VerticalVel;
        public Fix32 AccelX;
        public Fix32 AccelZ;
        public byte EvadeTicks;
        public byte IsWading;
        public byte AoeDisperseTicks;
        public FixVec2 AoeDisperseDir;
        public int SquadId;
        public byte SquadSlot;
        public int CachedEnemyId;
        public byte CachedEnemyAge;
        public int Ammo;
        public int MaxAmmo;
        public int FuelMilli;
        public int MaxFuelMilli;
        public byte MobilityDamagePct;
        public int SupplyCargo;
    }

    public struct SquadState
    {
        public int Id;
        public Team Team;
        public byte Active;
        public int AliveCount;
        public int LeaderId;
        public FixVec2 AnchorPos;
        public FixVec2 MoveDir;
        public byte WantsMove;
        public OrderType OrderType;
        public FixVec2 OrderTargetPos;
        public FixVec2 AssignedGoalPos;
        public FixVec2 FlowGoalPos;
        public int TargetEnemyId;
        public FixVec2 ThreatPos;
        public byte HasThreat;
        public int MemberStart;
        public int MemberCount;
    }

    public struct BikeState
    {
        public int Id;
        public byte Active;
        public FixVec2 Pos;
        public FixVec2 Vel;
        public Fix32 Yaw;
        public Fix32 WorldY;
        public Fix32 VerticalVel;
        public Fix32 PitchRad;
        public Fix32 RollRad;
        public byte Airborne;
        public byte GroundInit;
        public int RiderUnitId;
        public int ReservedByUnitId;
        public Fix32 WheelDist;
    }

    public struct ProjectileState
    {
        public int Id;
        public byte Active;
        public Team Team;
        public ProjectileKind Kind;
        public int OwnerId;
        public FixVec2 Pos;
        public FixVec2 PrevPos;
        public FixVec2 OriginPos;
        public FixVec2 Vel;
        public int Damage;
        public int RemainingTicks;
        public Fix32 PosY;
        public Fix32 VelY;
        public Fix32 SplashRadius;
        public Fix32 CraterRadius;
        public Fix32 CraterDepth;
        public byte IsGroundAttack;
        public FixVec2 TargetGroundPos;
    }

    public struct SimCommand
    {
        public int ExecuteTick;
        public int Seq;
        public CommandType Type;
        public Team Team;
        public FixVec2 TargetPos;
        public int TargetUnitId;
        public int[] UnitIds;
    }

    public struct SimEvent
    {
        public int Tick;
        public SimEventType Type;
        public Team Team;
        public UnitKind UnitKind;
        public UnitKind OtherUnitKind;
        public int UnitId;
        public int OtherUnitId;
        public FixVec2 Pos;
        public Fix32 Angle;
    }

    public struct TankSnapshot
    {
        public int Id;
        public Team Team;
        public UnitKind Kind;
        public byte Alive;
        public FixVec2 Pos;
        public Fix32 HullAngle;
        public Fix32 TurretAngle;
        public Fix32 ForwardSpeed;
        public int Hp;
        public int MaxHp;
        public Fix32 TrackDist;
        public OrderType OrderType;
        public FixVec2 AssignedGoalPos;
        public byte IsFiring;
        public FixVec2 AimTargetPos;
        public CoverKind Cover;
        public byte IsProne;
        public int MountedBikeId;
        public Fix32 Altitude;
        public Fix32 AccelX;
        public Fix32 AccelZ;
        public int ReloadTicks;
        public int MaxReloadTicks;
        public byte IsWading;
        public int Ammo;
        public int MaxAmmo;
        public int FuelMilli;
        public int MaxFuelMilli;
        public byte MobilityDamagePct;
    }

    public struct BikeSnapshot
    {
        public int Id;
        public byte Active;
        public FixVec2 Pos;
        public Fix32 Yaw;
        public Fix32 WorldY;
        public Fix32 PitchRad;
        public Fix32 RollRad;
        public byte Airborne;
        public int RiderUnitId;
        public Fix32 WheelDist;
    }

    public struct ProjectileSnapshot
    {
        public int Id;
        public byte Active;
        public Team Team;
        public ProjectileKind Kind;
        public FixVec2 Pos;
        public FixVec2 Vel;
        public Fix32 PosY;
    }
}
