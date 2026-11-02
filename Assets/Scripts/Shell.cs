using UnityEngine;

// Ballistic shell with a per-frame raycast (no tunneling). Ignores the shooter's colliders.
// Stage 4B: carries damage, damages any Shootable it hits, passes through friendly tanks,
// and is stopped by rock walls (Obstacle*/Gate*). Step() lets Edit Mode verification drive it without Play Mode.
public class Shell : MonoBehaviour
{
    public float lifeTime = 10f;
    public float damage = 34f;
    Vector3 _velocity;
    Transform _shooter;
    bool _friendlyIsPlayer;
    float _age;
    public bool Finished { get; private set; }
    public string LastHit { get; private set; }

    public static void ClearRangeEffects()
    {
        foreach (var shell in Object.FindObjectsByType<Shell>(FindObjectsSortMode.None))
        { shell.enabled = false; CombatFx.Kill(shell.gameObject); }
        foreach (var effect in Object.FindObjectsByType<RangeImpact>(FindObjectsSortMode.None))
            CombatFx.Kill(effect.gameObject);
    }

    public void Launch(Vector3 start, Vector3 velocity, Transform shooter, float shellDamage = 34f)
    {
        transform.position = start;
        _velocity = velocity;
        _shooter = shooter;
        damage = shellDamage;
        _friendlyIsPlayer = shooter && shooter.GetComponentInParent<TankController>() != null;
        var vis = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        CombatFx.Kill(vis.GetComponent<Collider>());
        vis.transform.SetParent(transform, false);
        vis.transform.localScale = Vector3.one * 0.3f;
    }

    void Update()
    {
        Step(Time.deltaTime);
    }

    // Returns false once the shell has hit something or expired.
    public bool Step(float dt)
    {
        if (Finished) return false;
        _age += dt;
        if (_age > lifeTime) { Finished = true; CombatFx.Kill(gameObject); return false; }

        _velocity += Physics.gravity * dt;
        Vector3 from = transform.position;
        Vector3 to = from + _velocity * dt;
        Vector3 seg = to - from;

        var hits = Physics.RaycastAll(from, seg.normalized, seg.magnitude, ~0, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        foreach (var hit in hits)
        {
            if (_shooter && hit.transform.IsChildOf(_shooter)) continue;
            if (_friendlyIsPlayer && hit.collider.GetComponentInParent<TankController>() != null) continue;
            if (!_friendlyIsPlayer && _shooter && _shooter.GetComponentInParent<EnemyTank>() &&
                hit.collider.GetComponentInParent<EnemyTank>()) continue;
            Debug.Log($"[Shell] hit {hit.collider.name} at {hit.point} after {_age:F2}s");
            LastHit = hit.collider.name;
            if (RtsNavSystem.Instance != null)
            {
                var cover = RtsNavSystem.Instance.FindCoverByCollider(hit.collider);
                if (cover != null)
                {
                    RtsNavSystem.Instance.RecordCoverHit(cover);
                    LastHit = cover.name;
                    Debug.Log($"[Shell] Blocked by tactical cover {cover.name} (total={cover.shellsBlocked}) at {hit.point}");
                    Impact(hit.point);
                    return false;
                }
            }
            var target = hit.collider.GetComponentInParent<Shootable>();
            if (target) target.ReceiveHit(damage, _shooter);
            Impact(hit.point);
            return false;
        }
        transform.position = to;
        return true;
    }

    void Impact(Vector3 p)
    {
        Finished = true;
        var fx = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        CombatFx.Kill(fx.GetComponent<Collider>());
        fx.name = "Impact";
        fx.AddComponent<RangeImpact>();
        fx.transform.position = p;
        fx.transform.localScale = Vector3.one * 2f;
        fx.GetComponent<MeshRenderer>().sharedMaterial = CombatFx.Unlit(new Color(1f, 0.5f, 0f));
        if (Application.isPlaying) Destroy(fx, 3f);
        CombatFx.Kill(gameObject);
    }
}
