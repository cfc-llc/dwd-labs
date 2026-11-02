using System.Collections.Generic;
using UnityEngine;

// Stage 6E — Grok Bot, 2026-10-25: Remote artillery support after radar capture.
// Contract (实战版学习规划 historical 6E / Godot bf3329a mirror):
// - Call only when Forward Radar is FRIENDLY-owned.
// - Red warning circle on ground; after WARNING_SECONDS, SHELL_COUNT HE shells impact.
// - Blast deals distance-falloff damage inside BLAST_RADIUS; screen shake + dust on impact.
// Strikes are pure gameplay FX (no nav obstacles, no colliders). Restart clears pending warnings.
public static class ArtillerySystem
{
    public const float WarningSeconds = 3f;
    public const int ShellCount = 3;
    public const float BlastRadius = 12f;
    public const float MaxDamage = 50f;
    public const float ShellStagger = 0.18f;
    public const float CooldownSeconds = 6f;
    public const float MapLimit = 170f;

    public static readonly List<ArtilleryStrike> Strikes = new List<ArtilleryStrike>();
    public static float CooldownRemaining;
    public static int ImpactCount;
    public static float LastBlastDamageTotal;
    public static RtsCommander CameraHost;

    public static bool IsReady => CooldownRemaining <= 0f;

    public static int ActiveWarningCount()
    {
        int n = 0;
        foreach (var s in Strikes) if (s && s.RemainingWarn > 0f) n++;
        return n;
    }

    public static int PendingCount()
    {
        int n = 0;
        foreach (var s in Strikes) if (s) n++;
        return n;
    }

    public static float DamageAtDistance(float dist, float radius = BlastRadius, float maxDmg = MaxDamage)
    {
        if (dist >= radius) return 0f;
        return maxDmg * (1f - dist / radius);
    }

    public static ArtilleryStrike CallStrike(Vector3 center)
    {
        center = new Vector3(
            Mathf.Clamp(center.x, -MapLimit, MapLimit),
            0f,
            Mathf.Clamp(center.z, -MapLimit, MapLimit));
        var go = new GameObject("ArtilleryStrike");
        var strike = go.AddComponent<ArtilleryStrike>();
        strike.Setup(center);
        Strikes.Add(strike);
        CooldownRemaining = CooldownSeconds;
        Debug.Log($"[ARTILLERY] strike called at {center} warn={WarningSeconds:F1}s shells={ShellCount}");
        return strike;
    }

    public static void Tick(float dt)
    {
        if (CooldownRemaining > 0f)
            CooldownRemaining = Mathf.Max(0f, CooldownRemaining - dt);
    }

    public static float ApplyBlastDamage(Vector3 hitPos)
    {
        float total = 0f;
        foreach (var victim in Object.FindObjectsByType<Shootable>(FindObjectsSortMode.None))
        {
            if (!victim || victim.Destroyed || !victim.gameObject.activeInHierarchy) continue;
            Vector3 p = victim.transform.position;
            float dist = Vector2.Distance(new Vector2(p.x, p.z), new Vector2(hitPos.x, hitPos.z));
            float dmg = DamageAtDistance(dist);
            if (dmg <= 0f) continue;
            victim.ReceiveHit(dmg, null);
            total += dmg;
        }
        LastBlastDamageTotal = total;
        return total;
    }

    public static void SpawnDust(Vector3 pos)
    {
        CombatFx.Flash(pos + Vector3.up * 1.2f, true);
        var fx = new GameObject("ArtilleryDust");
        fx.transform.position = pos + Vector3.up * 0.4f;
        var ps = fx.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.duration = 0.25f;
        main.loop = false;
        main.startLifetime = 1.4f;
        main.startSpeed = new ParticleSystem.MinMaxCurve(3f, 7.5f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.6f, 1.8f);
        main.startColor = new Color(0.55f, 0.45f, 0.32f, 0.85f);
        main.gravityModifier = 0.35f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 48;
        var em = ps.emission;
        em.rateOverTime = 0f;
        em.SetBursts(new[] { new ParticleSystem.Burst(0f, 36) });
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 55f;
        shape.radius = 0.4f;
        shape.rotation = new Vector3(-90f, 0f, 0f);
        var col = ps.colorOverLifetime;
        col.enabled = true;
        var grad = new Gradient();
        grad.SetKeys(
            new[] {
                new GradientColorKey(new Color(0.55f, 0.45f, 0.32f), 0f),
                new GradientColorKey(new Color(0.35f, 0.3f, 0.22f), 1f)
            },
            new[] { new GradientAlphaKey(0.85f, 0f), new GradientAlphaKey(0f, 1f) });
        col.color = grad;
        var pr = fx.GetComponent<ParticleSystemRenderer>();
        pr.sharedMaterial = CombatFx.Unlit(new Color(0.55f, 0.45f, 0.32f, 0.85f));
        ps.Play();
        CombatFx.Kill(fx, 1.6f);
    }

    public static void ShakeCamera(float amplitude)
    {
        if (CameraHost) CameraHost.AddScreenShake(amplitude);
    }

    public static void ClearAll()
    {
        var snapshot = new List<ArtilleryStrike>(Strikes);
        Strikes.Clear();
        CooldownRemaining = 0f;
        ImpactCount = 0;
        LastBlastDamageTotal = 0f;
        foreach (var s in snapshot) if (s) s.Cancel();
    }
}
