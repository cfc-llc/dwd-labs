using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

// Tank: drive (W/S), steer (A/D), turret (Q/E), gun pitch (R/F), fire (Space/T).
// Stage 3: Multi-waypoint A* pathfinding, 3D route lines, narrow-pass traffic queueing,
// right-hand head-on passing, active unstuck recovery & cross-obstacle attack.
// Stage 4B: health / damage / range, attack any Shootable (enemy tanks), firing only in range with clear line of sight,
// searching a firing position when a rock wall blocks the view, enemy tanks and wrecks block movement, own wrecks ignore orders.
public class TankController : Shootable
{
    public const string BuildStamp = "RTS Stage 6D: Smoke Screening & LoS / 2026-10-25";
    public static readonly List<TankController> AllTanks = new List<TankController>();

    // Imported player model uses different source units from the three enemy assets.
    // Measure mesh vertices in root axes, so camera angle and helper rings cannot change the fit.
    public Bounds ModelBoundsLocal()
    {
        Bounds bounds = new Bounds();
        bool first = true;
        foreach (var filter in GetComponentsInChildren<MeshFilter>(true))
        {
            if (!filter.sharedMesh) continue;
            Matrix4x4 matrix = transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
            foreach (Vector3 vertex in filter.sharedMesh.vertices)
            {
                Vector3 point = matrix.MultiplyPoint3x4(vertex);
                if (first) { bounds = new Bounds(point, Vector3.zero); first = false; }
                else bounds.Encapsulate(point);
            }
        }
        return bounds;
    }

    public void FitToLength(float length)
    {
        Bounds bounds = ModelBoundsLocal();
        float longest = Mathf.Max(bounds.size.x * Mathf.Abs(transform.lossyScale.x),
            bounds.size.z * Mathf.Abs(transform.lossyScale.z));
        if (longest < 0.001f || length <= 0f) return;
        transform.localScale *= length / longest;
        // Source pivot is below the tracks. Re-seat the scaled mesh on the arena plane.
        transform.position -= Vector3.up * transform.TransformPoint(bounds.min).y;
        var box = GetComponent<BoxCollider>();
        if (box) { box.center = bounds.center; box.size = bounds.size; }
        if (selectionRing) selectionRing.transform.position = new Vector3(transform.position.x, 0.15f, transform.position.z);
        if (rangeRing) rangeRing.transform.position = new Vector3(transform.position.x, 0.15f, transform.position.z);
        Debug.Log($"[TANK FIT] {name} length {longest:F3}->{length:F3}m; scale={transform.localScale}");
    }

    void OnEnable()
    {
        if (!AllTanks.Contains(this)) AllTanks.Add(this);
    }

    void OnDisable()
    {
        AllTanks.Remove(this);
    }

    [Header("Drive")]
    public float maxSpeed = 12f;          // units/s
    public float acceleration = 8f;       // units/s^2
    public float turnSpeed = 45f;         // deg/s

    [Header("Turret / Gun")]
    public float turretSpeed = 40f;       // deg/s
    public float gunPitchSpeed = 15f;     // deg/s
    public float gunMinPitch = -10f;
    public float gunMaxPitch = 20f;

    [Header("Fire")]
    public float reloadTime = 2f;
    public float muzzleSpeed = 60f;
    public float muzzleClearance = 0.3f;

    [Header("Tracks")]
    public float trackSurfaceSpeedAtRate1 = 0.25f;

    [Header("Parts (auto-found by name if empty)")]
    public Transform turret;
    public Transform gun;
    public AnimationClip trackClip;

    [Header("Debug (read-only)")]
    public float speed;
    public float gunPitch;
    public float reloadRemaining;
    public float trackRate;

    [Header("Selection & Path Visuals")]
    public bool isSelected;
    LineRenderer selectionRing;
    LineRenderer pathLine;

    LineRenderer rangeRing;
    public bool radarBoost = false;
    public float EffectiveAttackRange => attackRange * (radarBoost ? 1.3f : 1f);

    public void SetRadarBoost(bool value)
    {
        radarBoost = value;
        UpdateRangeRing();
    }

    public void UpdateRangeRing()
    {
        if (!rangeRing) return;
        float s = Mathf.Max(0.0001f, Mathf.Abs(transform.lossyScale.x));
        float r = EffectiveAttackRange / s;
        Color c = radarBoost ? new Color(0.2f, 0.9f, 1f, 0.65f) : new Color(1f, 0.55f, 0.15f, 0.55f);
        rangeRing.startColor = rangeRing.endColor = c;
        if (rangeRing.material) rangeRing.material.color = c;
        Vector3[] points = new Vector3[rangeRing.positionCount];
        for (int i = 0; i < points.Length; i++)
        {
            float a = i * Mathf.PI * 2f / points.Length;
            points[i] = new Vector3(Mathf.Cos(a) * r, 0.05f, Mathf.Sin(a) * r);
        }
        rangeRing.SetPositions(points);
    }

    public void SetSelected(bool selected)
    {
        if (selected && destroyed) selected = false;
        isSelected = selected;
        if (!selectionRing) selectionRing = MakeRing(transform, "SelectionRing", 9f, Color.green);
        if (selectionRing) selectionRing.enabled = isSelected;
        if (!rangeRing)
        {
            float s = Mathf.Max(0.0001f, Mathf.Abs(transform.lossyScale.x));
            rangeRing = MakeRing(transform, "RangeRing", EffectiveAttackRange / s, radarBoost ? new Color(0.2f, 0.9f, 1f, 0.65f) : new Color(1f, 0.55f, 0.15f, 0.55f));
            rangeRing.widthMultiplier = 0.15f;
            rangeRing.positionCount = 48;
        }
        else
        {
            UpdateRangeRing();
        }
        if (rangeRing) rangeRing.enabled = isSelected;
    }

    [Header("Combat (Stage 4B)")]
    public float maxHealth = 100f;
    public float shellDamage = 34f;
    public float health = 100f;
    bool destroyed;
    CombatFx.WreckState wreck;
    public override bool Destroyed => destroyed;
    public override Vector3 AimPoint
    {
        get
        {
            var b = GetComponent<BoxCollider>();
            return b ? transform.TransformPoint(b.center) : transform.position + Vector3.up * 1.5f;
        }
    }

    public override void ReceiveHit(float damage, Transform source)
    {
        if (destroyed) return;
        health = Mathf.Max(0f, health - damage);
        CombatFx.Flash(AimPoint + Vector3.up * 0.5f, false);
        Debug.Log($"[COMBAT] HIT {name} damage={damage:F0} hp={health:F0}");
        if (health <= 0f)
        {
            CommandStop();
            destroyed = true;
            SetSelected(false);
            var b = GetComponent<BoxCollider>();
            wreck = CombatFx.MakeWreck(transform, transform, turret, b ? b.size.y * Mathf.Abs(transform.lossyScale.y) : 2.5f);
            Debug.Log($"[COMBAT] DESTROYED {name} (own tank becomes a wreck and ignores orders)");
        }
        else if (!holdFire && (!HasMoveOrder || attackMove) && !AttackTarget && source)
        {
            var attacker = source.GetComponentInParent<EnemyTank>();
            if (attacker && !attacker.Destroyed) AcquireAutomaticTarget(attacker);
        }
    }

    public static LineRenderer MakeRing(Transform parent, string name, float radius, Color color)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.position = new Vector3(parent.position.x, 0.15f, parent.position.z);
        var line = go.AddComponent<LineRenderer>();
        line.useWorldSpace = false;
        line.loop = true;
        line.widthMultiplier = 0.22f;
        line.positionCount = 48;
        var shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (!shader) shader = Shader.Find("Sprites/Default");
        line.material = new Material(shader);
        line.material.color = color;
        line.startColor = line.endColor = color;
        for (int i = 0; i < 48; i++)
        {
            float a = i * Mathf.PI * 2f / 48;
            line.SetPosition(i, new Vector3(Mathf.Cos(a) * radius, 0f, Mathf.Sin(a) * radius));
        }
        line.enabled = false;
        return line;
    }

    [Header("RTS Commands & Stage 3 Navigation")]
    public bool commandMode;
    public bool HasMoveOrder { get; private set; }
    public Vector3 MoveDestination { get; private set; }
    public List<Vector3> navPath = new List<Vector3>();
    public int navIndex = 0;
    public string ActiveRouteName { get; private set; } = "IDLE";

    // Traffic & Unstuck states
    public bool IsYielding { get; private set; }
    public bool IsUnstucking { get; private set; }
    public int UnstuckCount { get; private set; }
    float stuckTimer;
    Vector3 stuckAnchor;
    float unstuckTimer;
    float unstuckSteerDir = 1f;
    float settleTimer;
    float navigationRetry;

    public Shootable AttackTarget { get; private set; }
    public bool AimReady => aimReady;
    public float attackRange = 50f;
    bool aimReady;
    Vector3 initialPosition;
    Quaternion initialRotation, turretRest;
    Vector3 lastPlanTargetPos;
    public int ShotsFired { get; private set; }
    public bool LastShotHadLineOfSight { get; private set; } = true;
    public float LastShotDistance { get; private set; }
    public bool IsAttackMoving => attackMove;
    public bool IsHoldingFire => holdFire;
    public bool IsAutomaticTarget => automaticTarget;
    public bool RadarAlert { get; private set; }
    public int OccludedEnemyCount { get; private set; }
    public string LastBlockingCover { get; private set; } = "";
    public Vector3 LastBlockingPoint { get; private set; }
    public int SmokeScreenedEnemyCount { get; private set; }
    public string LastBlockingSmoke { get; private set; } = "";
    public Vector3 LastBlockingSmokePoint { get; private set; }
    public bool AutoCombatEnabled = true;
    bool attackMove, automaticTarget, holdFire;
    Vector3 attackMoveGoal, autoAnchor;
    float unseenSeconds, autoPursuit;
    public bool IsRetreating { get; private set; }
    float retreatReverse;
    Vector3 retreatGoal;

    // Codex / GPT-6 / Desktop: reverse first when it leads rearward, then reuse path/collision recovery.
    public bool CommandRetreat(Vector3 rear)
    {
        if (destroyed || health >= maxHealth * 0.25f) return false;
        CommandStop();
        IsRetreating = true;
        retreatGoal = rear;
        Vector3 rearward = Vector3.ProjectOnPlane(rear - transform.position, Vector3.up).normalized;
        retreatReverse = Vector3.Dot(-transform.right, rearward) > 0.2f ? 1.2f : 0f;
        ActiveRouteName = "RETREAT / HOLD FIRE";
        if (retreatReverse <= 0f) PlanMoveTo(rear);
        return true;
    }

    public void CommandAttackMove(Vector3 point)
    {
        if (destroyed) return;
        CommandMove(point);
        attackMove = true;
        attackMoveGoal = MoveDestination;
    }

    void AcquireAutomaticTarget(Shootable target)
    {
        AttackTarget = target; automaticTarget = true;
        autoAnchor = transform.position; unseenSeconds = autoPursuit = 0f;
        Debug.Log($"[RTS AUTO] {name} acquired {target.DisplayName}");
    }

    void ReleaseAutomaticTarget()
    {
        AttackTarget = null; automaticTarget = false; aimReady = false;
        StopMoving();
        if (attackMove) PlanMoveTo(attackMoveGoal);
    }

    public void StepAutonomy(float dt)
    {
        RadarAlert = false;
        OccludedEnemyCount = 0;
        LastBlockingCover = "";
        SmokeScreenedEnemyCount = 0;
        LastBlockingSmoke = "";
        if (!AutoCombatEnabled || destroyed || holdFire) return;

        EnemyTank closest = null;
        float best = EffectiveAttackRange;
        foreach (var enemy in FindObjectsByType<EnemyTank>(FindObjectsSortMode.None))
        {
            if (!enemy || enemy.Destroyed || !enemy.gameObject.activeInHierarchy) continue;
            float distance = Vector3.Distance(transform.position, enemy.transform.position);
            if (distance > EffectiveAttackRange) continue;
            var blocker = GetBlockingObstacle(enemy, out Vector3 hitPt);
            if (blocker != null)
            {
                if (blocker.name.StartsWith("Cover"))
                {
                    OccludedEnemyCount++;
                    LastBlockingCover = blocker.name;
                    LastBlockingPoint = hitPt;
                }
                continue;
            }
            // Stage 6D: a screen hides the target without stopping anything else, so it suppresses
            // acquisition the same way a cover does, but it must never raise the radar.
            var screen = GetBlockingSmoke(MuzzleOrigin(), enemy.AimPoint);
            if (screen)
            {
                SmokeScreenedEnemyCount++;
                LastBlockingSmoke = screen.name;
                LastBlockingSmokePoint = screen.Center;
                continue;
            }
            RadarAlert = true;
            if (distance < best) { closest = enemy; best = distance; }
        }

        if (automaticTarget)
        {
            autoPursuit += dt;
            bool visible = AttackTarget && !AttackTarget.Destroyed && AttackTarget.gameObject.activeInHierarchy &&
                Vector3.Distance(transform.position, AttackTarget.transform.position) < EffectiveAttackRange + 15f &&
                !IsSightBlocked(AttackTarget);
            unseenSeconds = visible ? 0f : unseenSeconds + dt;
            if (!AttackTarget || AttackTarget.Destroyed || unseenSeconds >= 2f || autoPursuit >= 16f ||
                Vector3.Distance(transform.position, autoAnchor) > 60f)
            { ReleaseAutomaticTarget(); return; }
            // Do not chase the current position of an invisible target.
            if (!visible) { aimReady = false; StopMoving(); }
            return;
        }
        if (AttackTarget || (HasMoveOrder && !attackMove)) return;
        if (closest) AcquireAutomaticTarget(closest);
        else if (attackMove && !HasMoveOrder) attackMove = false;
    }

    public void CommandMove(Vector3 point)
    {
        if (destroyed) return;
        IsRetreating = false; retreatReverse = 0f;
        attackMove = automaticTarget = holdFire = false;
        AttackTarget = null;
        aimReady = false;
        PlanMoveTo(point);
        Debug.Log($"[RTS] MOVE {MoveDestination} route={ActiveRouteName} waypoints={navPath.Count}");
    }

    void PlanMoveTo(Vector3 point)
    {
        if (!AllTanks.Contains(this)) AllTanks.Add(this);
        Vector3 rawDest = new Vector3(point.x, transform.position.y, point.z);
        var nav = RtsNavSystem.Instance;
        if (nav != null)
        {
            MoveDestination = nav.ClampToWalkable(rawDest);
            navPath = nav.FindPath(transform.position, MoveDestination);
            ActiveRouteName = nav.ClassifyRoute(navPath);
        }
        else
        {
            MoveDestination = rawDest;
            navPath = new List<Vector3> { MoveDestination };
            ActiveRouteName = "DIRECT";
        }
        navIndex = 0;
        HasMoveOrder = true;
        IsYielding = false;
        IsUnstucking = false;
        stuckTimer = 0f;
        stuckAnchor = transform.position;
        unstuckTimer = 0f;
        settleTimer = 0f;
    }

    public void Repath()
    {
        if (!HasMoveOrder) return;
        var nav = RtsNavSystem.Instance;
        if (nav != null)
        {
            MoveDestination = nav.ClampToWalkable(MoveDestination);
            navPath = nav.FindPath(transform.position, MoveDestination);
            ActiveRouteName = nav.ClassifyRoute(navPath);
            navIndex = 0;
            stuckTimer = 0f;
            stuckAnchor = transform.position;
            Debug.Log($"[RTS] REPATH {name} route={ActiveRouteName} waypoints={navPath.Count}");
        }
    }

    public void RepathAvoidingBlockers()
    {
        if (!HasMoveOrder) return;
        var nav = RtsNavSystem.Instance;
        if (nav == null) return;

        List<Rect> dynamicRects = new List<Rect>();
        foreach (var other in AllTanks)
        {
            if (!other || other == this || !other.gameObject.activeInHierarchy) continue;
            float dist = Vector2.Distance(
                new Vector2(other.transform.position.x, other.transform.position.z),
                new Vector2(transform.position.x, transform.position.z));
            float distToGoal = Vector2.Distance(
                new Vector2(other.transform.position.x, other.transform.position.z),
                new Vector2(MoveDestination.x, MoveDestination.z));
            if (dist < 32f && distToGoal > 13f)
            {
                float ox = other.transform.position.x;
                float oz = other.transform.position.z;
                dynamicRects.Add(new Rect(ox - 7.5f, oz - 7.5f, 15f, 15f));
            }
        }
        MoveDestination = nav.ClampToWalkable(MoveDestination);
        navPath = nav.FindPathAvoiding(transform.position, MoveDestination, dynamicRects);
        ActiveRouteName = nav.ClassifyRoute(navPath);
        navIndex = 0;
        stuckTimer = 0f;
        stuckAnchor = transform.position;
        Debug.Log($"[RTS] REPATH_AVOIDING {name} blockers={dynamicRects.Count} route={ActiveRouteName} waypoints={navPath.Count}");
    }

    public void CommandStop()
    {
        IsRetreating = false; retreatReverse = 0f;
        attackMove = automaticTarget = false;
        holdFire = true;
        AttackTarget = null;
        aimReady = false;
        HasMoveOrder = false;
        navPath.Clear();
        navIndex = 0;
        ActiveRouteName = "IDLE";
        IsYielding = false;
        IsUnstucking = false;
        stuckTimer = 0f;
        unstuckTimer = 0f;
        settleTimer = 0f;
        speed = 0f;
        if (pathLine) pathLine.enabled = false;
        Debug.Log($"[RTS] STOP {transform.position}");
    }

    public void ResetLoSForDemo()
    {
        EnsureParts();
        CommandStop();
        holdFire = false;
        AutoCombatEnabled = true;
        RadarAlert = false;
        OccludedEnemyCount = 0;
        SmokeScreenedEnemyCount = 0;
        LastBlockingCover = "";
        LastBlockingSmoke = "";
        if (turret) turret.localRotation = turretRest;
        gunPitch = 0f;
        if (gun) gun.localRotation = _gunRest;
    }

    public void CommandAttack(Shootable target)
    {
        if (destroyed) return;
        CommandStop();
        holdFire = false;
        if (target && !target.Destroyed && target != (Shootable)this) AttackTarget = target;
    }

    // Arrival while an attack order is active must keep the attack target (Godot stage 4 bug: arriving cleared it).
    void StopMoving()
    {
        IsRetreating = false;
        HasMoveOrder = false;
        navPath.Clear();
        navIndex = 0;
        IsYielding = false;
        IsUnstucking = false;
        stuckTimer = 0f;
        unstuckTimer = 0f;
        settleTimer = 0f;
        speed = 0f;
        if (!AttackTarget) ActiveRouteName = "IDLE";
        if (pathLine) pathLine.enabled = false;
    }

    // Only rock walls / gates / tactical covers block the view; tanks, wrecks and targets do not.
    public bool IsAttackLineBlocked(Shootable target) => target && LineBlocked(MuzzleOrigin(), target.AimPoint);

    public GameObject GetBlockingObstacle(Shootable target, out Vector3 hitPoint)
    {
        hitPoint = Vector3.zero;
        if (!target) return null;
        return GetBlockingObstacle(MuzzleOrigin(), target.AimPoint, out hitPoint);
    }

    public bool IsOccludedByCover(Shootable target)
    {
        var blocker = GetBlockingObstacle(target, out _);
        return blocker != null && blocker.name.StartsWith("Cover");
    }

    // Stage 6D: smoke hides the view only. It is never a collider, so it cannot stop a shell, a track or a route.
    public bool IsScreenedBySmoke(Shootable target) => target && GetBlockingSmoke(MuzzleOrigin(), target.AimPoint) != null;

    public bool IsSightBlocked(Shootable target) => IsAttackLineBlocked(target) || IsScreenedBySmoke(target);

    public static SmokeZone GetBlockingSmoke(Vector3 from, Vector3 to) => SmokeSystem.BlocksLine(from, to);

    // Anything that needs "can I see it?" (both sides) goes through here, so cover and smoke agree.
    public static bool SightBlocked(Vector3 from, Vector3 to) => LineBlocked(from, to) || SmokeSystem.BlocksLine(from, to) != null;

    public static GameObject GetBlockingObstacle(Vector3 from, Vector3 to, out Vector3 hitPoint)
    {
        hitPoint = Vector3.zero;
        Vector3 seg = to - from;
        float dist = seg.magnitude;
        if (dist < 1f) return null;

        RaycastHit[] directHits = Physics.RaycastAll(from, seg.normalized, dist, ~0, QueryTriggerInteraction.Ignore);
        System.Array.Sort(directHits, (a, b) => a.distance.CompareTo(b.distance));
        foreach (var hit in directHits)
        {
            string n = hit.collider.name;
            if (n.StartsWith("Cover") || n.StartsWith("Obstacle") || n.StartsWith("Gate"))
            {
                hitPoint = hit.point;
                return hit.collider.gameObject;
            }
        }

        // A fat ray (radius 2 m): shells fly in an arc, so a view that just grazes a wall/cover corner is not a usable view.
        RaycastHit[] hits = Physics.SphereCastAll(from, 2f, seg.normalized, dist, ~0, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        foreach (var hit in hits)
        {
            string n = hit.collider.name;
            if (n.StartsWith("Cover") || n.StartsWith("Obstacle") || n.StartsWith("Gate"))
            {
                hitPoint = hit.point;
                return hit.collider.gameObject;
            }
        }
        return null;
    }

    public static bool LineBlocked(Vector3 from, Vector3 to)
    {
        return GetBlockingObstacle(from, to, out _) != null;
    }

    // A spot on a ring around the target that is walkable and has a clear view, nearest to this tank.
    Vector3 FindFiringSpot(Shootable target)
    {
        var nav = RtsNavSystem.Instance;
        Vector3 tp = target.transform.position;
        float aimY = MuzzleOrigin().y;
        Vector3 best = tp;
        float bestD = float.MaxValue;
        foreach (float radius in new[] { EffectiveAttackRange * 0.6f, EffectiveAttackRange * 0.8f, EffectiveAttackRange * 0.4f })
        {
            for (int deg = 0; deg < 360; deg += 15)
            {
                float a = deg * Mathf.Deg2Rad;
                Vector3 c = new Vector3(tp.x + Mathf.Cos(a) * radius, transform.position.y, tp.z + Mathf.Sin(a) * radius);
                if (nav != null && !nav.IsPointWalkable(c)) continue;
                if (LineBlocked(new Vector3(c.x, aimY, c.z), target.AimPoint)) continue;
                float d = Vector3.Distance(transform.position, c);
                if (d < bestD) { bestD = d; best = c; }
            }
            if (bestD < float.MaxValue) break;
        }
        return best;
    }

    Vector3 MuzzleOrigin()
    {
        var b = GetComponent<BoxCollider>();
        Vector3 c = b ? transform.TransformPoint(b.center) : transform.position;
        return new Vector3(c.x, Mathf.Max(c.y, 2.5f), c.z);
    }

    public void StepAttack(float dt)
    {
        aimReady = false;
        if (destroyed || !AttackTarget) return;
        if (automaticTarget && unseenSeconds > 0f) return;
        if (AttackTarget.Destroyed) { CommandStop(); return; }
        Vector3 offset = AttackTarget.AimPoint - transform.position;
        offset.y = 0f;
        bool outOfRange = offset.magnitude > EffectiveAttackRange;
        bool lineBlocked = IsAttackLineBlocked(AttackTarget);
        bool screened = lineBlocked ? false : IsScreenedBySmoke(AttackTarget);

        // A screen holds the order and the tank: no reposition, no repath, aiming resumes when it clears.
        if (screened)
        {
            aimReady = false;
            ActiveRouteName = HasMoveOrder ? ActiveRouteName : "HOLD (SMOKE SCREEN)";
            return;
        }

        if (outOfRange || lineBlocked)
        {
            Vector3 tp = AttackTarget.transform.position;
            Vector3 desiredGoal = tp - offset.normalized * (EffectiveAttackRange * 0.7f);
            if (lineBlocked) desiredGoal = FindFiringSpot(AttackTarget);   // A* then routes around the rock wall
            desiredGoal.y = transform.position.y;
            if (!HasMoveOrder || Vector3.Distance(MoveDestination, desiredGoal) > 8f)
                PlanMoveTo(desiredGoal);
            ActiveRouteName = lineBlocked ? "REPOSITION" : ActiveRouteName;
            return;
        }

        if (HasMoveOrder) StopMoving();
        ActiveRouteName = "ATTACK";
        speed = 0f;
        if (!turret || !gun) return;
        Vector3 forward = Vector3.ProjectOnPlane(gun.right, Vector3.up);
        Vector3 desired = Vector3.ProjectOnPlane(AttackTarget.AimPoint - gun.position, Vector3.up);
        float yaw = Vector3.SignedAngle(forward, desired, Vector3.up);
        turret.Rotate(Vector3.up, Mathf.Clamp(yaw, -turretSpeed * dt, turretSpeed * dt), Space.World);
        Vector3 displacement = AttackTarget.AimPoint - MuzzlePosition();
        float range = new Vector2(displacement.x, displacement.z).magnitude;
        float gravity = -Physics.gravity.y, v2 = muzzleSpeed * muzzleSpeed;
        float discriminant = v2 * v2 - gravity * (gravity * range * range + 2f * displacement.y * v2);
        if (range < 0.1f || gravity <= 0f || discriminant < 0f) return;
        float pitch = Mathf.Atan((v2 - Mathf.Sqrt(discriminant)) / (gravity * range)) * Mathf.Rad2Deg;
        if (pitch < gunMinPitch || pitch > gunMaxPitch) return;
        gunPitch = Mathf.MoveTowards(gunPitch, pitch, gunPitchSpeed * dt);
        aimReady = Mathf.Abs(yaw) < 0.7f && Mathf.Abs(gunPitch - pitch) < 0.4f;
    }

    // Edit Mode verification: one frame of what Update does for an attack order (no keyboard, no Play Mode).
    public void SimulateAttackFrame(float dt)
    {
        if (destroyed) return;
        EnsureParts();
        StepAutonomy(dt);
        StepAttack(dt);
        if (HasMoveOrder) StepCommandDrive(dt);
        if (gun) gun.localRotation = _gunRest * Quaternion.Euler(0f, 0f, gunPitch);
        reloadRemaining = Mathf.Max(0f, reloadRemaining - dt);
        if (aimReady && reloadRemaining <= 0f) { FireShell(); reloadRemaining = reloadTime; }
    }

    public void ResetRangeTank()
    {
        CommandStop();
        holdFire = false;
        AutoCombatEnabled = true;
        RadarAlert = false;
        OccludedEnemyCount = 0;
        SmokeScreenedEnemyCount = 0;
        LastBlockingCover = "";
        LastBlockingSmoke = "";
        SetSelected(false);
        SetRadarBoost(false);
        UnstuckCount = 0;
        ShotsFired = 0;
        destroyed = false;
        health = maxHealth;
        CombatFx.ClearWreck(wreck, turret);
        wreck = null;
        transform.SetPositionAndRotation(initialPosition, initialRotation);
        if (turret) turret.localRotation = turretRest;
        gunPitch = reloadRemaining = trackRate = _trackTime = 0f;
        if (gun) gun.localRotation = _gunRest;
    }
    void StepCommandDrive(float dt)
    {
        if (IsRetreating && retreatReverse > 0f)
        {
            retreatReverse = Mathf.Max(0f, retreatReverse - dt);
            Vector3 backward = -transform.right;
            var navigation = RtsNavSystem.Instance;
            float travel = Mathf.Min(Mathf.Max(maxSpeed, 20f), 12f) * dt;
            if (!navigation || navigation.IsSegmentWalkable(transform.position, transform.position + backward * (travel + 1f), 4.5f))
            {
                var reverseBox = GetComponent<BoxCollider>();
                if (reverseBox)
                {
                    foreach (var hit in Physics.BoxCastAll(transform.TransformPoint(reverseBox.center), Vector3.Scale(reverseBox.size, transform.lossyScale) * 0.5f,
                        backward, transform.rotation, travel + 0.3f))
                    {
                        if (hit.collider.transform.IsChildOf(transform) || hit.collider.isTrigger) continue;
                        if (hit.collider.GetComponentInParent<Shootable>() || hit.collider.name.StartsWith("Obstacle") || hit.collider.name.StartsWith("Gate") || hit.collider.name.StartsWith("Cover"))
                            travel = Mathf.Min(travel, Mathf.Max(0f, hit.distance - 0.3f));
                    }
                }
                speed = -travel / Mathf.Max(dt, 0.0001f);
                transform.position += backward * travel;
                ResolveCollisions(dt);
            }
            if (retreatReverse <= 0f) PlanMoveTo(retreatGoal);
            return;
        }
        float rtsMaxSpeed = Mathf.Max(maxSpeed, 20f);
        float rtsAccel = Mathf.Max(acceleration, 20f);
        float rtsTurnSpeed = Mathf.Max(turnSpeed, 100f);
        var nav = RtsNavSystem.Instance;

        if (unstuckTimer > 0f)
        {
            IsUnstucking = true;
            unstuckTimer -= dt;
            transform.Rotate(0f, unstuckSteerDir * rtsTurnSpeed * 1.1f * dt, 0f, Space.Self);
            speed = -Mathf.Min(rtsMaxSpeed, 14f);
            transform.position += transform.right * (speed * dt);
            ResolveCollisions(dt);
            if (unstuckTimer <= 0f)
            {
                IsUnstucking = false;
                speed = 0f;
                stuckTimer = 0f;
                stuckAnchor = transform.position;
                RepathAvoidingBlockers();
            }
            return;
        }

        if (!HasMoveOrder)
        {
            speed = 0f;
            IsYielding = false;
            return;
        }

        if (navPath.Count == 0)
        {
            speed = 0f; ActiveRouteName = "WAITING FOR ROUTE";
            navigationRetry -= dt;
            if (navigationRetry <= 0f) { navigationRetry = 1f; RepathAvoidingBlockers(); }
            return;
        }

        // Advance intermediate waypoints smoothly
        while (navIndex < navPath.Count - 1)
        {
            Vector3 wp = navPath[navIndex];
            float dWp = Vector2.Distance(new Vector2(wp.x, wp.z), new Vector2(transform.position.x, transform.position.z));
            if (dWp <= 6.5f) navIndex++;
            else break;
        }

        bool isFinalWp = navPath.Count == 0 || navIndex >= navPath.Count - 1;
        Vector3 currentWp = isFinalWp ? MoveDestination : navPath[navIndex];

        Vector3 offset = currentWp - transform.position;
        offset.y = 0f;
        float distance = offset.magnitude;

        Vector3 finalOffset = MoveDestination - transform.position;
        finalOffset.y = 0f;
        float finalDist = finalOffset.magnitude;

        if (isFinalWp && finalDist <= 1.0f)
        {
            StopMoving();
            Debug.Log($"[RTS] ARRIVED error={finalDist:F3}");
            return;
        }

        Vector3 desiredDir = distance > 0.001f ? (offset / distance) : transform.right;
        Vector3 rightDir = new Vector3(desiredDir.z, 0f, -desiredDir.x).normalized;

        // Evaluate neighbor tank traffic
        IsYielding = false;
        float speedFactor = 1f;
        Vector3 steerAdjust = Vector3.zero;
        bool blockedByParked = false;
        bool blockedInCorridor = false;
        bool hasCloseInteraction = false;

        foreach (var other in AllTanks)
        {
            if (!other || other == this || !other.gameObject.activeInHierarchy) continue;
            Vector3 toOther = other.transform.position - transform.position;
            toOther.y = 0f;
            float dist = toOther.magnitude;
            if (dist < 0.01f || dist > 28f) continue;

            Vector3 dirToOther = toOther / dist;
            bool otherMoving = other.HasMoveOrder;
            Vector3 otherFwd = other.transform.right;
            otherFwd.y = 0f;
            otherFwd = otherFwd.normalized;

            float longitudinal = Vector3.Dot(toOther, desiredDir);
            float lateral = Vector3.Dot(toOther, rightDir);

            // 1. Head-on pass: shift to right-hand lane
            if (otherMoving && Vector3.Dot(desiredDir, otherFwd) < -0.35f)
            {
                if (longitudinal > -14f && longitudinal < 28f && Mathf.Abs(lateral) < 12f)
                {
                    hasCloseInteraction = true;
                    if (nav == null || nav.IsPointWalkable(transform.position + rightDir * 4.5f, 4.0f))
                    {
                        steerAdjust += rightDir * 0.75f;
                    }
                    if (dist < 15f && Mathf.Abs(lateral) < 7f)
                    {
                        speedFactor = Mathf.Min(speedFactor, 0.65f);
                    }
                }
            }
            // 2. Same-lane ahead check (queueing or bypassing stationary tank)
            else if (longitudinal > 1.5f && longitudinal < 23f && Mathf.Abs(lateral) < 7.2f)
            {
                if (!otherMoving)
                {
                    hasCloseInteraction = true;
                    if (isFinalWp && finalDist < 11f) blockedByParked = true;
                    bool otherRightClear = nav == null || nav.IsPointWalkable(other.transform.position + rightDir * 6.5f, 5.0f);
                    bool otherLeftClear = nav == null || nav.IsPointWalkable(other.transform.position - rightDir * 6.5f, 5.0f);
                    if (!otherRightClear && !otherLeftClear && dist < 16.5f)
                    {
                        blockedInCorridor = true;
                    }
                    else
                    {
                        Vector3 bypass = lateral >= 0f ? -rightDir : rightDir;
                        if (nav != null && !nav.IsPointWalkable(transform.position + bypass * 4.5f, 4.0f))
                            bypass = -bypass;
                        steerAdjust += bypass * 0.95f;
                        if (dist < 13f) speedFactor = Mathf.Min(speedFactor, 0.45f);
                    }
                }
                else
                {
                    float otherWpDist = Vector2.Distance(
                        new Vector2(other.transform.position.x, other.transform.position.z),
                        new Vector2(currentWp.x, currentWp.z));
                    bool otherHasPriority = (otherWpDist < distance - 0.5f) ||
                        (Mathf.Abs(otherWpDist - distance) <= 0.5f && string.CompareOrdinal(other.name, name) < 0);
                    if (otherHasPriority)
                    {
                        IsYielding = true;
                        hasCloseInteraction = true;
                        if (dist < 15.5f) speedFactor = 0f;
                        else speedFactor = Mathf.Min(speedFactor, Mathf.Clamp((dist - 15.5f) / 7f, 0.1f, 1f));
                    }
                }
            }

            // 3. Close lateral separation
            if (dist < 9.5f)
            {
                hasCloseInteraction = true;
                Vector3 pushAway = -dirToOther;
                if (nav == null || nav.IsPointWalkable(transform.position + pushAway * 3f, 4.2f))
                {
                    steerAdjust += pushAway * ((9.5f - dist) / 9.5f) * 0.9f;
                }
            }
        }

        // Settle cleanly if blocked at the very end by an already-parked squadmate for a sustained period
        if (isFinalWp && finalDist < 6.0f && blockedByParked)
        {
            settleTimer += dt;
            if (settleTimer >= 2.5f)
            {
                StopMoving();
                Debug.Log($"[RTS] ARRIVED (settled near squad) error={finalDist:F3}");
                return;
            }
        }
        else settleTimer = 0f;

        Vector3 finalSteerDir = (desiredDir + steerAdjust).normalized;
        if (finalSteerDir.sqrMagnitude < 0.001f) finalSteerDir = desiredDir;

        // Model forward is +X; LookRotation points +Z, so subtract 90 degrees.
        Quaternion desired = Quaternion.LookRotation(finalSteerDir) * Quaternion.Euler(0f, -90f, 0f);
        transform.rotation = Quaternion.RotateTowards(transform.rotation, desired, rtsTurnSpeed * dt);
        float angleError = Quaternion.Angle(transform.rotation, desired);

        float target = 0f;
        if (angleError < 42f)
        {
            if (isFinalWp)
            {
                target = Mathf.Min(rtsMaxSpeed, Mathf.Sqrt(2f * rtsAccel * Mathf.Max(0f, distance - 0.8f)));
            }
            else
            {
                target = Mathf.Lerp(rtsMaxSpeed, rtsMaxSpeed * 0.55f, Mathf.Clamp01(angleError / 42f));
            }
            target *= speedFactor;
        }

        speed = target == 0f ? 0f : Mathf.MoveTowards(speed, target, rtsAccel * dt);

        float stopMargin = (isFinalWp && !hasCloseInteraction) ? 0.8f : 0f;
        float moveDist = blockedInCorridor ? 0f : Mathf.Min(speed * dt, Mathf.Max(0f, distance - stopMargin));
        var box = GetComponent<BoxCollider>();
        if (box && moveDist > 0.001f)
        {
            Vector3 center = transform.TransformPoint(box.center);
            Vector3 halfExtents = Vector3.Scale(box.size, transform.lossyScale) * 0.45f;
            if (Physics.BoxCast(center, halfExtents, transform.right, out RaycastHit hit, transform.rotation, moveDist + 0.3f))
            {
                var otherTank = hit.collider.GetComponentInParent<TankController>();
                bool isObstacle = hit.collider.name.StartsWith("Obstacle") || hit.collider.name.StartsWith("Gate") || hit.collider.name.StartsWith("Cover") || hit.collider.GetComponentInParent<EnemyTank>() != null;
                if ((otherTank && otherTank != this && otherTank.gameObject.activeInHierarchy) || isObstacle)
                {
                    moveDist = Mathf.Max(0f, hit.distance - 0.3f);
                }
            }
        }
        transform.position += transform.right * moveDist;
        ResolveCollisions(dt);

        // Stuck detection: only when actively trying to advance outside the final braking zone
        bool inFinalBrakingZone = isFinalWp && distance < 8.5f;
        if (!IsYielding && !inFinalBrakingZone && angleError < 38f && target > 2.5f)
        {
            stuckTimer += dt;
            if (stuckTimer >= 0.7f)
            {
                float progressed = Vector2.Distance(
                    new Vector2(transform.position.x, transform.position.z),
                    new Vector2(stuckAnchor.x, stuckAnchor.z));
                stuckAnchor = transform.position;
                stuckTimer = 0f;
                if (progressed < 0.75f)
                {
                    TriggerUnstuck(desiredDir, rightDir, nav);
                    return;
                }
            }
        }
        else
        {
            stuckTimer = 0f;
            stuckAnchor = transform.position;
        }
    }

    void TriggerUnstuck(Vector3 desiredDir, Vector3 rightDir, RtsNavSystem nav)
    {
        UnstuckCount++;
        IsUnstucking = true;
        unstuckTimer = 0.65f;

        Vector3 rightProbe = transform.position + rightDir * 9f + desiredDir * 4f;
        Vector3 leftProbe = transform.position - rightDir * 9f + desiredDir * 4f;
        bool rightOk = nav == null || nav.IsPointWalkable(rightProbe, 4.5f);
        bool leftOk = nav == null || nav.IsPointWalkable(leftProbe, 4.5f);

        if (rightOk && !leftOk) unstuckSteerDir = 1f;
        else if (leftOk && !rightOk) unstuckSteerDir = -1f;
        else unstuckSteerDir = (UnstuckCount % 2 == 1) ? 1f : -1f;

        Debug.Log($"[RTS] UNSTUCK maneuver #{UnstuckCount} triggered for {name} at {transform.position}");
    }

    void ResolveCollisions(float dt)
    {
        var box = GetComponent<BoxCollider>();
        if (!box) return;
        var nav = RtsNavSystem.Instance;

        // 1. Soft unit repulsion
        foreach (var other in AllTanks)
        {
            if (!other || other == this || !other.gameObject.activeInHierarchy) continue;
            Vector3 diff = transform.position - other.transform.position;
            diff.y = 0f;
            float dist = diff.magnitude;
            float minRadius = 11.0f;
            if (dist < minRadius && dist > 0.01f)
            {
                float overlap = minRadius - dist;
                Vector3 push = (diff / dist) * overlap * 5f * dt;
                if (nav == null || nav.IsPointWalkable(transform.position + push, 4.0f))
                {
                    transform.position += push;
                }
            }
        }

        // 2. Hard penetration resolution using Physics.ComputePenetration (against tanks and obstacles)
        Vector3 myCenter = transform.TransformPoint(box.center);
        Vector3 halfExtents = Vector3.Scale(box.size, transform.lossyScale) * 0.5f;
        Collider[] overlaps = Physics.OverlapBox(myCenter, halfExtents, transform.rotation);
        foreach (var otherColl in overlaps)
        {
            if (otherColl == box || otherColl.transform.IsChildOf(transform)) continue;
            var otherTank = otherColl.GetComponentInParent<TankController>();
            if (otherTank && otherTank != this)
            {
                var otherBox = otherColl as BoxCollider;
                if (otherBox && Physics.ComputePenetration(
                    box, transform.position, transform.rotation,
                    otherBox, otherTank.transform.position, otherTank.transform.rotation,
                    out Vector3 dir, out float dist))
                {
                    dir.y = 0f;
                    if (dir.sqrMagnitude > 0.001f)
                    {
                        dir = dir.normalized;
                        transform.position += dir * (dist * 0.55f);
                        otherTank.transform.position -= dir * (dist * 0.55f);
                    }
                }
            }
            else if ((otherColl is BoxCollider && (otherColl.gameObject.name.StartsWith("Obstacle") || otherColl.gameObject.name.StartsWith("Cover"))) || otherColl.gameObject.name.StartsWith("Gate") || otherColl.GetComponentInParent<EnemyTank>() != null)
            {
                if (Physics.ComputePenetration(
                    box, transform.position, transform.rotation,
                    otherColl, otherColl.transform.position, otherColl.transform.rotation,
                    out Vector3 dir, out float dist))
                {
                    dir.y = 0f;
                    if (dir.sqrMagnitude > 0.001f)
                    {
                        transform.position += dir.normalized * (dist + 0.05f);
                    }
                }
            }
        }
    }

    void UpdatePathVisual()
    {
        if (!HasMoveOrder || navPath == null || navIndex >= navPath.Count)
        {
            if (pathLine) pathLine.enabled = false;
            return;
        }
        if (!pathLine)
        {
            var go = new GameObject($"{name}_PathLine");
            pathLine = go.AddComponent<LineRenderer>();
            pathLine.useWorldSpace = true;
            pathLine.widthMultiplier = 0.35f;
            var shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (!shader) shader = Shader.Find("Sprites/Default");
            pathLine.material = new Material(shader);
        }
        Color col = isSelected ? new Color(0.15f, 0.95f, 1f, 0.9f) : new Color(0.6f, 0.85f, 0.6f, 0.5f);
        pathLine.material.color = col;
        pathLine.startColor = pathLine.endColor = col;

        int count = (navPath.Count - navIndex) + 1;
        pathLine.positionCount = count;
        pathLine.SetPosition(0, new Vector3(transform.position.x, 0.35f, transform.position.z));
        for (int i = navIndex; i < navPath.Count; i++)
        {
            Vector3 wp = navPath[i];
            pathLine.SetPosition((i - navIndex) + 1, new Vector3(wp.x, 0.35f, wp.z));
        }
        pathLine.enabled = true;
    }

    Quaternion _gunRest;
    float _trackTime;

    bool partsReady;

    // Finds the turret/gun and remembers the rest pose. Start() calls it; Edit Mode verification calls it explicitly.
    public void EnsureParts()
    {
        if (partsReady) return;
        partsReady = true;
        if (!turret) turret = FindDeep(transform, "Tank_turret");
        if (!gun) gun = FindDeep(transform, "Tank_Gun");
        if (gun) _gunRest = gun.localRotation;
        if (!poseCaptured) CaptureInitialPose();
        if (turret) turretRest = turret.localRotation;
    }

    bool poseCaptured;

    // Remember where Backspace-reset should put this tank. RtsCommander calls it right after it has placed the squad,
    // because Start() order between the tank and the commander is not defined (the original tank could otherwise
    // remember its pre-move spot and land on top of a squadmate after a reset).
    public void CaptureInitialPose()
    {
        poseCaptured = true;
        initialPosition = transform.position;
        initialRotation = transform.rotation;
    }

    void Start()
    {
        EnsureParts();
        if (!selectionRing) selectionRing = MakeRing(transform, "SelectionRing", 9f, Color.green);
        var animator = GetComponent<Animator>();
        if (animator) animator.enabled = false;
        Debug.Log($"[Tank] {BuildStamp} turret={(turret ? turret.name : "MISSING")} gun={(gun ? gun.name : "MISSING")} trackClip={(trackClip ? trackClip.name : "MISSING")}");
    }

    void OnDestroy()
    {
        if (pathLine) Destroy(pathLine.gameObject);
    }

    void Update()
    {
        if (destroyed) return;
        var kb = Keyboard.current;
        float dt = Time.deltaTime;

        float throttle = kb == null ? 0f : Axis(kb.wKey, kb.sKey);
        float steer = kb == null ? 0f : Axis(kb.dKey, kb.aKey);
        float turretIn = kb == null ? 0f : Axis(kb.eKey, kb.qKey);
        float pitchIn = kb == null ? 0f : Axis(kb.rKey, kb.fKey);

        // Drive
        StepAutonomy(dt);
        StepAttack(dt);
        if (commandMode)
        {
            StepCommandDrive(dt);
        }
        else
        {
            float target = throttle * maxSpeed;
            speed = Mathf.MoveTowards(speed, target, acceleration * dt);
            transform.Rotate(0f, steer * turnSpeed * dt, 0f, Space.Self);
            transform.position += transform.right * speed * dt;
            ResolveCollisions(dt);
        }

        UpdatePathVisual();

        // Turret yaw (around turret's local up)
        if (turret && !AttackTarget) turret.Rotate(0f, turretIn * turretSpeed * dt, 0f, Space.Self);

        // Gun pitch: +Z rotation lifts the +X barrel
        if (!AttackTarget) gunPitch = Mathf.Clamp(gunPitch + pitchIn * gunPitchSpeed * dt, gunMinPitch, gunMaxPitch);
        if (gun) gun.localRotation = _gunRest * Quaternion.Euler(0f, 0f, gunPitch);

        // Tracks
        if (trackClip)
        {
            trackRate = speed / trackSurfaceSpeedAtRate1;
            _trackTime += trackRate * dt;
            float len = trackClip.length;
            float t = ((_trackTime % len) + len) % len;
            trackClip.SampleAnimation(gameObject, t);
        }

        // Fire
        reloadRemaining = Mathf.Max(0f, reloadRemaining - dt);
        if (!IsRetreating && (aimReady || (!AttackTarget && kb != null && (kb.spaceKey.wasPressedThisFrame || kb.tKey.wasPressedThisFrame))) && reloadRemaining <= 0f)
        {
            FireShell();
            reloadRemaining = reloadTime;
        }
    }

    public Vector3 MuzzlePosition()
    {
        if (!gun) return transform.position;
        Vector3 dir = gun.right;
        var r = gun.GetComponent<Renderer>();
        Vector3 start = gun.position;
        if (r)
        {
            Vector3 c = r.bounds.center, e = r.bounds.extents;
            float reach = Mathf.Abs(dir.x) * e.x + Mathf.Abs(dir.y) * e.y + Mathf.Abs(dir.z) * e.z;
            start = c + dir * (reach + muzzleClearance);
        }
        return start;
    }

    public void FireShell()
    {
        if (!gun || destroyed) return;
        ShotsFired++;
        LastShotDistance = AttackTarget ? Vector3.Distance(transform.position, AttackTarget.transform.position) : 0f;
        LastShotHadLineOfSight = !AttackTarget || !IsAttackLineBlocked(AttackTarget);
        var shell = new GameObject("Shell").AddComponent<Shell>();
        shell.Launch(MuzzlePosition(), gun.right * muzzleSpeed, transform, shellDamage);
        Debug.Log($"[Tank] FIRE start={MuzzlePosition()} dir={gun.right}");
    }

    public Shell FireToward(Vector3 targetPoint)
    {
        EnsureParts();
        if (!gun || !turret || destroyed) return null;
        Vector3 flatDesired = Vector3.ProjectOnPlane(targetPoint - gun.position, Vector3.up);
        if (flatDesired.sqrMagnitude > 0.001f)
        {
            Vector3 forward = Vector3.ProjectOnPlane(gun.right, Vector3.up);
            float yaw = Vector3.SignedAngle(forward, flatDesired, Vector3.up);
            turret.Rotate(Vector3.up, yaw, Space.World);
        }
        Vector3 muzzle = MuzzlePosition();
        Vector3 disp = targetPoint - muzzle;
        float range = new Vector2(disp.x, disp.z).magnitude;
        float gravity = -Physics.gravity.y;
        float v2 = muzzleSpeed * muzzleSpeed;
        float disc = v2 * v2 - gravity * (gravity * range * range + 2f * disp.y * v2);
        Vector3 launchDir = disp.normalized;
        if (range > 0.1f && gravity > 0f && disc >= 0f)
        {
            float pitchRad = Mathf.Atan((v2 - Mathf.Sqrt(disc)) / (gravity * range));
            gunPitch = Mathf.Clamp(pitchRad * Mathf.Rad2Deg, gunMinPitch, gunMaxPitch);
            gun.localRotation = _gunRest * Quaternion.Euler(0f, 0f, gunPitch);
            Vector3 flatDir = new Vector3(disp.x, 0f, disp.z).normalized;
            launchDir = flatDir * Mathf.Cos(pitchRad) + Vector3.up * Mathf.Sin(pitchRad);
        }
        ShotsFired++;
        reloadRemaining = reloadTime;
        var shell = new GameObject("Shell").AddComponent<Shell>();
        shell.Launch(MuzzlePosition(), launchDir * muzzleSpeed, transform, shellDamage);
        return shell;
    }

    // Stage 6D: a lobbed smoke grenade. Solved for a fixed flight time instead of a fixed muzzle speed, so
    // any point inside throw range lands in about a second, and it uses the same loading cadence as a shell.
    public SmokeGrenade ThrowSmoke(Vector3 groundPoint, float radius, float duration)
    {
        EnsureParts();
        if (!gun || !turret || destroyed) return null;
        Vector3 landing = new Vector3(groundPoint.x, 0.6f, groundPoint.z);
        Vector3 flatDesired = Vector3.ProjectOnPlane(landing - gun.position, Vector3.up);
        if (flatDesired.sqrMagnitude > 0.001f)
        {
            Vector3 forward = Vector3.ProjectOnPlane(gun.right, Vector3.up);
            turret.Rotate(Vector3.up, Vector3.SignedAngle(forward, flatDesired, Vector3.up), Space.World);
        }
        Vector3 muzzle = MuzzlePosition();
        Vector3 disp = landing - muzzle;
        float flight = Mathf.Clamp(0.55f + disp.magnitude / 45f, 0.7f, 1.6f);
        Vector3 velocity = (disp - 0.5f * Physics.gravity * flight * flight) / flight;
        ShotsFired++;
        reloadRemaining = reloadTime;
        var grenade = new GameObject("SmokeGrenade").AddComponent<SmokeGrenade>();
        grenade.Launch(muzzle, velocity, transform, radius, duration);
        Debug.Log($"[SMOKE THROW] {name} from={muzzle} to={landing} flight={flight:F2}s");
        return grenade;
    }

    static float Axis(UnityEngine.InputSystem.Controls.KeyControl pos, UnityEngine.InputSystem.Controls.KeyControl neg)
        => (pos.isPressed ? 1f : 0f) - (neg.isPressed ? 1f : 0f);

    static Transform FindDeep(Transform t, string name)
    {
        if (t.name == name) return t;
        foreach (Transform c in t) { var f = FindDeep(c, name); if (f) return f; }
        return null;
    }

    void OnGUI()
    {
        if (!OutpostMission.Active || !OutpostMission.Active.GameplayEnabled)
        {
            GUI.color = Color.yellow;
            GUI.Label(new Rect(10, 10, 600, 22), BuildStamp);
            GUI.Label(new Rect(10, 30, 600, 22), $"speed {speed:F1}  gun {gunPitch:F1}°  reload {reloadRemaining:F1}s  trackRate {trackRate:F0}");
        }
        if (health < maxHealth || destroyed)
        {
            Vector3 top = transform.position + Vector3.up * 8f;
            CombatFx.DrawBar(top, health / maxHealth, new Color(0.25f, 0.85f, 0.35f), destroyed ? $"{name} - WRECK" : $"{name} {health:F0}/{maxHealth:F0}",
                destroyed ? new Color(0.65f, 0.65f, 0.65f) : new Color(0.8f, 1f, 0.8f), !destroyed);
        }
    }
}
