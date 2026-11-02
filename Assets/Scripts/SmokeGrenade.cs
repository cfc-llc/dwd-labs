using UnityEngine;

// Stage 6D: the throw itself. Same ballistic integration and per-frame segment raycast as Shell,
// but it never carries damage — it only turns into a smoke screen where it stops.
public class SmokeGrenade : MonoBehaviour
{
    public float lifeTime = 6f;
    public float burstHeight = 0.6f;

    Vector3 _velocity;
    Transform _shooter;
    float _age, _radius = SmokeSystem.Radius, _duration = SmokeSystem.Duration;
    bool _finished;

    public bool Finished => _finished;
    public SmokeZone Zone { get; private set; }

    public void Launch(Vector3 start, Vector3 velocity, Transform shooter, float radius, float duration)
    {
        transform.position = start;
        _velocity = velocity;
        _shooter = shooter;
        _radius = radius;
        _duration = duration;
        var vis = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        var visCol = vis.GetComponent<Collider>();
        visCol.enabled = false; // a flying grenade must not be hit by the shells it is screening
        CombatFx.Kill(visCol);
        vis.transform.SetParent(transform, false);
        vis.transform.localScale = Vector3.one * 0.7f;
        vis.GetComponent<MeshRenderer>().sharedMaterial = CombatFx.Unlit(new Color(0.35f, 0.36f, 0.38f));
    }

    void Update()
    {
        Step(Time.deltaTime);
    }

    // Returns false once the grenade has burst or expired.
    public bool Step(float dt)
    {
        if (_finished) return false;
        _age += dt;
        if (_age > lifeTime) { Burst(transform.position); return false; }

        float previousY = _velocity.y;
        _velocity += Physics.gravity * dt;
        Vector3 from = transform.position;
        Vector3 to = from + _velocity * dt;
        Vector3 seg = to - from;

        var hits = Physics.RaycastAll(from, seg.normalized, seg.magnitude, ~0, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        foreach (var hit in hits)
        {
            if (_shooter && hit.transform.IsChildOf(_shooter)) continue;
            Burst(hit.point);
            return false;
        }

        // A lobbed grenade that comes back down into open ground bursts on the way through.
        if (to.y <= burstHeight && (previousY <= 0f || to.y <= 0f))
        {
            Burst(new Vector3(to.x, burstHeight, to.z));
            return false;
        }

        transform.position = to;
        return true;
    }

    void Burst(Vector3 point)
    {
        if (_finished) return;
        _finished = true;
        Zone = SmokeSystem.Spawn(point, _radius, _duration);
        Debug.Log($"[SMOKE] grenade burst at {point}");
        CombatFx.Kill(gameObject);
    }
}
