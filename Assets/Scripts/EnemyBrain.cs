using System.Collections.Generic;
using UnityEngine;

// Stage 5, Codex / GPT-6 / Codex Desktop. Bounded, sight-based combat; no omniscient chase.
[RequireComponent(typeof(EnemyTank))]
public class EnemyBrain : MonoBehaviour
{
    public enum Mode { Guard, Chase, Engage, Search, Return, Wreck, Advance }
    public bool huntEnabled;
    public float huntDelay = 6f;
    public bool EverAdvanced { get; private set; }
    public float MinimumHullTravelDot { get; private set; } = 1f;
    float huntTimer;
    bool huntFinished;
    public float sightRange = 64f, fireRange = 46f, leashRadius = 78f;
    public float memorySeconds = 4f, maxPursuitSeconds = 18f;
    public float moveSpeed = 11f, turnSpeed = 100f, reloadTime = 3f;
    public float shellDamage = 24f, muzzleSpeed = 75f;
    public Mode State { get; private set; } = Mode.Guard;
    public TankController Target { get; private set; }
    public string Reason { get; private set; } = "guarding home";
    public Vector3 Home { get; private set; }
    public Vector3 LastKnownPosition { get; private set; }
    public int ShotsFired { get; private set; }
    public bool LastShotClear { get; private set; }
    public float LastShotDistance { get; private set; }
    public float DistanceMoved { get; private set; }
    public bool CanSeeTarget { get; private set; }

    EnemyTank body;
    float unseenTime, pursuitTime, reload, planTimer, blockedTime;
    List<Vector3> path = new List<Vector3>();
    int waypoint;
    Vector3 plannedGoal, aimDirection = Vector3.back;
    Quaternion homeRotation;

    public void Initialize()
    {
        body = GetComponent<EnemyTank>();
        Home = transform.position;
        homeRotation = transform.rotation;
        ResetBrain();
    }

    public void ResetBrain()
    {
        if (!body) body = GetComponent<EnemyTank>();
        Target = null;
        path.Clear(); waypoint = 0;
        unseenTime = pursuitTime = reload = planTimer = blockedTime = 0f;
        ShotsFired = 0; DistanceMoved = 0f; LastShotDistance = 0f;
        CanSeeTarget = false; LastShotClear = true;
        huntTimer = 0f; huntFinished = false; EverAdvanced = false; MinimumHullTravelDot = 1f;
        aimDirection = body.WeaponForward;
        State = Mode.Guard; Reason = "guarding home";
    }

    public bool Sees(TankController candidate)
    {
        return candidate && !candidate.Destroyed && candidate.gameObject.activeInHierarchy &&
            Vector3.Distance(transform.position, candidate.transform.position) <= sightRange &&
            Vector3.Distance(Home, candidate.transform.position) <= leashRadius &&
            !TankController.SightBlocked(body.AimPoint, candidate.AimPoint);
    }

    public bool IsOccludedByCover(TankController candidate)
    {
        if (!body || !candidate) return false;
        var blocker = TankController.GetBlockingObstacle(body.AimPoint, candidate.AimPoint, out _);
        return blocker != null && blocker.name.StartsWith("Cover");
    }

    // Stage 6D: while a screen sits between us and the target, its live coordinates are not readable.
    public bool IsScreenedBySmoke(TankController candidate)
    {
        if (!body || !candidate) return false;
        return TankController.GetBlockingSmoke(body.AimPoint, candidate.AimPoint) != null;
    }

    public Shell FireToward(Vector3 targetPoint)
    {
        if (!body || !body.Built || body.Destroyed || !body.Turret) return null;
        Vector3 desired = Vector3.ProjectOnPlane(targetPoint - body.AimPoint, Vector3.up).normalized;
        if (desired.sqrMagnitude > 0.001f)
        {
            float yaw = Vector3.SignedAngle(body.WeaponForward, desired, Vector3.up);
            body.Turret.Rotate(Vector3.up, yaw, Space.World);
            aimDirection = body.WeaponForward;
        }
        Vector3 muzzle = body.WeaponMuzzle + aimDirection * 0.35f;
        Vector3 delta = targetPoint - muzzle;
        float range = Vector3.ProjectOnPlane(delta, Vector3.up).magnitude;
        float g = -Physics.gravity.y, v2 = muzzleSpeed * muzzleSpeed;
        float disc = v2 * v2 - g * (g * range * range + 2f * delta.y * v2);
        Vector3 velocity = delta.normalized * muzzleSpeed;
        if (range > 0.1f && g > 0f && disc >= 0f)
        {
            float pitch = Mathf.Atan((v2 - Mathf.Sqrt(disc)) / (g * range));
            velocity = aimDirection * (muzzleSpeed * Mathf.Cos(pitch)) + Vector3.up * (muzzleSpeed * Mathf.Sin(pitch));
        }
        var shell = new GameObject("EnemyShell").AddComponent<Shell>();
        shell.Launch(muzzle, velocity, transform, shellDamage);
        CombatFx.Flash(muzzle, false);
        ShotsFired++;
        reload = reloadTime;
        return shell;
    }

    public void Alert(Transform source)
    {
        var attacker = source ? source.GetComponentInParent<TankController>() : null;
        // A hit reveals the firing position, not the shooter's later position through cover.
        if (!attacker || attacker.Destroyed || State == Mode.Return || body.Destroyed ||
            Vector3.Distance(Home, attacker.transform.position) > leashRadius) return;
        if (Target != attacker) pursuitTime = 0f;
        Target = attacker; LastKnownPosition = attacker.transform.position; unseenTime = 0f;
        SetState(Mode.Chase, "return fire: hit source");
    }

    void SetState(Mode next, string reason)
    {
        if (State != next || Reason != reason)
            Debug.Log($"[AI] {name} {State}->{next}: {reason}");
        State = next; Reason = reason;
    }

    void BeginReturn(string reason)
    {
        Target = null; CanSeeTarget = false; path.Clear(); planTimer = 0f;
        SetState(Mode.Return, reason);
    }

    void Update() { Step(Time.deltaTime); }

    public void Step(float dt)
    {
        if (!body || !body.Built) return;
        if (body.Destroyed) { Target = null; path.Clear(); SetState(Mode.Wreck, "destroyed"); return; }
        reload = Mathf.Max(0f, reload - dt);
        huntTimer += dt;
        planTimer -= dt;
        if (State == Mode.Return)
        {
            MoveTo(Home, dt);
            if (Vector3.Distance(transform.position, Home) < 1.5f)
            {
                transform.rotation = homeRotation;
                path.Clear(); SetState(Mode.Guard, "home reached");
            }
            AlignMarchTurret(dt);
            return;
        }

        if (Target && (Target.Destroyed || !Target.gameObject.activeInHierarchy)) BeginReturn("target unavailable");
        if (State == Mode.Return) return;
        if (!Target)
        {
            TankController best = null; float nearest = float.MaxValue;
            foreach (var tank in TankController.AllTanks)
            {
                if (!Sees(tank)) continue;
                float d = (tank.transform.position - transform.position).sqrMagnitude;
                if (d < nearest) { best = tank; nearest = d; }
            }
            if (!best)
            {
                if (huntEnabled && huntTimer >= huntDelay && !huntFinished)
                {
                    // Reported staging area, not the player's live hidden position.
                    Vector3 rally = new Vector3(Home.x * 0.3f, transform.position.y, 12f);
                    if (Vector3.Distance(transform.position, rally) > 3f)
                    { SetState(Mode.Advance, "advance to reported staging area"); EverAdvanced = true; MoveTo(rally, dt); }
                    else { huntFinished = true; path.Clear(); SetState(Mode.Guard, "staging area reached"); }
                }
                else SetState(Mode.Guard, "guarding home");
                AlignMarchTurret(dt);
                return;
            }
            Target = best; pursuitTime = unseenTime = 0f;
            LastKnownPosition = best.transform.position;
            SetState(Mode.Chase, "visible hostile detected");
        }

        pursuitTime += dt;
        CanSeeTarget = Sees(Target);
        if (CanSeeTarget) { LastKnownPosition = Target.transform.position; unseenTime = 0f; }
        else unseenTime += dt;
        if (pursuitTime >= maxPursuitSeconds || unseenTime >= memorySeconds ||
            Vector3.Distance(transform.position, Home) > leashRadius)
        { BeginReturn(unseenTime >= memorySeconds ? "sight memory expired" : "pursuit limit"); return; }

        float distance = Vector3.Distance(transform.position, LastKnownPosition);
        if (!CanSeeTarget)
        {
            SetState(Mode.Search, "last seen position only");
            MoveTo(LastKnownPosition, dt);
            AlignMarchTurret(dt);
            return;
        }
        if (distance > fireRange * 0.82f)
        {
            SetState(Mode.Chase, "closing to weapon range");
            Vector3 away = (transform.position - LastKnownPosition).normalized;
            MoveTo(LastKnownPosition + away * (fireRange * 0.65f), dt);
        }
        else { path.Clear(); SetState(Mode.Engage, "clear firing solution"); }
        // Independent turret: can fire while the chassis is advancing.
        AimAndFire(dt);
    }

    void AlignMarchTurret(float dt)
    {
        if (!body.Turret) return;
        float yaw = Vector3.SignedAngle(body.WeaponForward, body.HullForward, Vector3.up);
        body.Turret.Rotate(Vector3.up, Mathf.Clamp(yaw, -110f * dt, 110f * dt), Space.World);
        // Combat starts from the actual barrel direction, including after a march or return.
        aimDirection = body.WeaponForward;
    }

    void AimAndFire(float dt)
    {
        if (!Target || !CanSeeTarget || !body.Turret) return;
        Vector3 desired = Vector3.ProjectOnPlane(Target.AimPoint - body.AimPoint, Vector3.up).normalized;
        float yaw = Vector3.SignedAngle(aimDirection, desired, Vector3.up);
        float turn = Mathf.Clamp(yaw, -110f * dt, 110f * dt);
        body.Turret.Rotate(Vector3.up, turn, Space.World);
        aimDirection = Quaternion.AngleAxis(turn, Vector3.up) * aimDirection;
        if (Mathf.Abs(yaw) > 1f || reload > 0f) return;
        Vector3 muzzle = body.WeaponMuzzle + aimDirection * 0.35f;
        Vector3 delta = Target.AimPoint - muzzle;
        float range = Vector3.ProjectOnPlane(delta, Vector3.up).magnitude;
        float distance = Vector3.Distance(transform.position, Target.transform.position);
        if (distance > fireRange || range < 1f || TankController.SightBlocked(muzzle, Target.AimPoint)) return;
        float g = -Physics.gravity.y, v2 = muzzleSpeed * muzzleSpeed;
        float disc = v2 * v2 - g * (g * range * range + 2f * delta.y * v2);
        if (g <= 0f || disc < 0f) return;
        float pitch = Mathf.Atan((v2 - Mathf.Sqrt(disc)) / (g * range));
        Vector3 velocity = aimDirection * (muzzleSpeed * Mathf.Cos(pitch)) + Vector3.up * (muzzleSpeed * Mathf.Sin(pitch));
        var shell = new GameObject("EnemyShell").AddComponent<Shell>();
        shell.Launch(muzzle, velocity, transform, shellDamage);
        CombatFx.Flash(muzzle, false);
        ShotsFired++; LastShotDistance = distance; LastShotClear = true; reload = reloadTime;
        Debug.Log($"[AI FIRE] {name} target={Target.name} distance={distance:F1} state={State}");
    }

    void MoveTo(Vector3 goal, float dt)
    {
        goal.y = transform.position.y;
        var nav = RtsNavSystem.Instance;
        if (planTimer <= 0f || (plannedGoal - goal).sqrMagnitude > 64f)
        {
            plannedGoal = goal; planTimer = 0.8f; waypoint = 0;
            var blockers = new List<Rect>();
            foreach (var enemy in Object.FindObjectsByType<EnemyTank>(FindObjectsSortMode.None))
            {
                if (enemy == body || enemy.Destroyed) continue;
                var rect = enemy.FootprintXZ(); rect.xMin -= 6f; rect.xMax += 6f; rect.yMin -= 6f; rect.yMax += 6f;
                if (!rect.Contains(new Vector2(transform.position.x, transform.position.z))) blockers.Add(rect);
            }
            path = nav ? nav.FindPathAvoiding(transform.position, goal, blockers) : new List<Vector3> { goal };
        }
        if (path.Count == 0 || waypoint >= path.Count) return;
        while (waypoint < path.Count - 1 && Vector3.Distance(transform.position, path[waypoint]) < 3f) waypoint++;
        Vector3 offset = path[waypoint] - transform.position; offset.y = 0f;
        if (offset.magnitude < 1f) { waypoint++; return; }
        var desired = Quaternion.LookRotation(offset.normalized, Vector3.up) * Quaternion.Inverse(Quaternion.LookRotation(body.HullForwardLocal, Vector3.up));
        var turretRotation = body.Turret ? body.Turret.rotation : Quaternion.identity;
        transform.rotation = Quaternion.RotateTowards(transform.rotation, desired, turnSpeed * dt);
        // Preserve turret world heading while hull rotates.
        if (body.Turret) body.Turret.rotation = turretRotation;
        if (Quaternion.Angle(transform.rotation, desired) > 8f) return;
        Vector3 move = body.HullForward * Mathf.Min(moveSpeed * dt, offset.magnitude);
        var box = body.Box;
        bool blocked = false;
        if (box)
        {
            var extents = Vector3.Scale(box.size, transform.lossyScale) * 0.47f;
            foreach (var hit in Physics.BoxCastAll(transform.TransformPoint(box.center), extents, move.normalized,
                transform.rotation, move.magnitude + 0.25f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.transform.IsChildOf(transform)) continue;
                if (hit.collider.GetComponentInParent<Shootable>() || hit.collider.name.StartsWith("Obstacle") || hit.collider.name.StartsWith("Gate") || hit.collider.name.StartsWith("Cover"))
                { blocked = true; break; }
            }
        }
        if (nav && !nav.IsSegmentWalkable(transform.position, transform.position + move, 5.8f)) blocked = true;
        if (blocked)
        {
            blockedTime += dt;
            if (blockedTime > 2f && State != Mode.Return) BeginReturn("route blocked");
            return;
        }
        blockedTime = 0f;
        transform.position += move; DistanceMoved += move.magnitude;
        MinimumHullTravelDot = Mathf.Min(MinimumHullTravelDot, Vector3.Dot(body.HullForward, move.normalized));
    }
}
