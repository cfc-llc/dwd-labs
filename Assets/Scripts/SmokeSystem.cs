using System.Collections.Generic;
using UnityEngine;

// Stage 6D: authority for where smoke is and what it hides.
// A zone is a purely geometric occluder: no collider, no navigation registration, no interaction with shells.
public static class SmokeSystem
{
    public const float Radius = 15f;
    public const float Duration = 10f;
    public const float MapLimit = 175f;

    public static readonly List<SmokeZone> Zones = new List<SmokeZone>();

    public static SmokeZone Spawn(Vector3 center, float radius = Radius, float duration = Duration)
    {
        var go = new GameObject("SmokeZone");
        var zone = go.AddComponent<SmokeZone>();
        zone.Setup(new Vector3(Mathf.Clamp(center.x, -MapLimit, MapLimit), 0.6f,
            Mathf.Clamp(center.z, -MapLimit, MapLimit)), radius, duration);
        Zones.Add(zone);
        Debug.Log($"[SMOKE] zone at {zone.Center} radius={radius:F1} duration={duration:F1}");
        return zone;
    }

    public static int ActiveCount()
    {
        int n = 0;
        foreach (var z in Zones) if (z) n++;
        return n;
    }

    // The next zone to disappear, so the HUD can show when sight comes back.
    public static float MinRemaining()
    {
        float best = float.MaxValue;
        foreach (var z in Zones) if (z && z.Remaining < best) best = z.Remaining;
        return best;
    }

    public static SmokeZone ZoneAt(Vector3 point)
    {
        foreach (var z in Zones)
        {
            if (!z) continue;
            float dx = point.x - z.Center.x, dz = point.z - z.Center.z;
            if (Mathf.Sqrt(dx * dx + dz * dz) <= z.Radius) return z;
        }
        return null;
    }

    public static SmokeZone BlocksLine(Vector3 from, Vector3 to)
    {
        foreach (var z in Zones)
        {
            if (!z) continue;
            if (DistanceToSegmentXZ(z.Center, from, to) <= z.Radius) return z;
        }
        return null;
    }

    static float DistanceToSegmentXZ(Vector3 p, Vector3 a, Vector3 b)
    {
        Vector2 pa = new Vector2(a.x, a.z), pb = new Vector2(b.x, b.z), pp = new Vector2(p.x, p.z);
        Vector2 ab = pb - pa;
        float len2 = ab.sqrMagnitude;
        float t = len2 < 1e-6f ? 0f : Mathf.Clamp01(Vector2.Dot(pp - pa, ab) / len2);
        return Vector2.Distance(pp, pa + ab * t);
    }

    public static void ClearAll()
    {
        // Snapshot first: a dispersing zone removes itself from Zones.
        var snapshot = new List<SmokeZone>(Zones);
        Zones.Clear();
        foreach (var z in snapshot) if (z) z.Disperse();
        foreach (var g in Object.FindObjectsByType<SmokeGrenade>(FindObjectsSortMode.None))
            CombatFx.Kill(g.gameObject);
    }
}
