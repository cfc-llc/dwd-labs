using System;
using Dwd.SimCore;

namespace Tier3OrbitalBeaconMod
{
    /// <summary>
    /// Real compiled Tier 3 native C# mod plugin (netstandard2.1 DLL).
    /// Periodically computes exact integer centroid of Red units and triggers deterministic Orbital Ion Strikes.
    /// </summary>
    public sealed class OrbitalBeaconPlugin : IDwdNativeModPlugin
    {
        public string PluginId => "mod_t3_orbital_beacon";
        public string DisplayName => "轨道离子信标 (Tier 3 C# DLL)";
        public string Version => "1.0.0";

        public int StrikesFired { get; private set; }
        public long TotalOrbitalDamage { get; private set; }
        public int LastTargetXMm { get; private set; }
        public int LastTargetZMm { get; private set; }
        public int CooldownTicksRemaining { get; private set; } = 32;

        public void OnInit(IModBattleHost host)
        {
            StrikesFired = 0;
            TotalOrbitalDamage = 0;
            CooldownTicksRemaining = 32;
            host.LogPluginEvent("[Tier3:OrbitalBeacon] CLR Plugin OnInit ready (first strike in 32 ticks).");
        }

        public void OnTick(IModBattleHost host)
        {
            if (CooldownTicksRemaining > 0)
            {
                CooldownTicksRemaining--;
                return;
            }

            long sumX = 0;
            long sumZ = 0;
            int enemyCount = 0;
            int n = host.UnitCount;
            for (int i = 0; i < n; i++)
            {
                ModUnitSnapshot u = host.GetUnitSnapshot(i);
                if (u.Alive != 0 && u.Team == 2)
                {
                    sumX += u.PosXMm;
                    sumZ += u.PosZMm;
                    enemyCount++;
                }
            }

            if (enemyCount == 0)
            {
                CooldownTicksRemaining = 40;
                return;
            }

            int cx = (int)(sumX / enemyCount);
            int cz = (int)(sumZ / enemyCount);
            LastTargetXMm = cx;
            LastTargetZMm = cz;

            const int RadiusMm = 12500;
            long radSq = (long)RadiusMm * RadiusMm;
            host.EmitFx("orbital_beam", cx, cz, RadiusMm, 1);

            int hitCnt = 0;
            for (int i = 0; i < n; i++)
            {
                ModUnitSnapshot u = host.GetUnitSnapshot(i);
                if (u.Alive == 0 || u.Team != 2) continue;
                long dx = u.PosXMm - cx;
                long dz = u.PosZMm - cz;
                if (dx * dx + dz * dz <= radSq)
                {
                    int before = u.Hp + u.Shield;
                    host.ApplyDirectDamage(i, 155, "orbital_strike");
                    host.ApplySlow(i, 380, 35);
                    ModUnitSnapshot after = host.GetUnitSnapshot(i);
                    TotalOrbitalDamage += Math.Max(0, before - (after.Hp + after.Shield));
                    hitCnt++;
                }
            }

            StrikesFired++;
            CooldownTicksRemaining = 55;
            host.LogPluginEvent($"[Tier3:OrbitalBeacon] 轨道离子打击 #{StrikesFired} @({cx / 1000}m,{cz / 1000}m) 命中 {hitCnt} 目标");
        }

        public void OnUnitHit(IModBattleHost host, int attackerIdx, int targetIdx, int damage)
        {
            ModUnitSnapshot atk = host.GetUnitSnapshot(attackerIdx);
            if (atk.Team == 1 && CooldownTicksRemaining > 1)
            {
                // Blue heavy hits slightly accelerate orbital capacitor charge
                CooldownTicksRemaining--;
            }
        }

        public string GetTelemetrySummary()
        {
            return $"打击次数={StrikesFired} | 总离子伤害={TotalOrbitalDamage} | 下次充能={CooldownTicksRemaining}t | 上次落点=({LastTargetXMm / 1000}m,{LastTargetZMm / 1000}m)";
        }
    }

    /// <summary>
    /// Diagnostic fault test plugin class used by automated verification [50] to prove CLR try/catch quarantine.
    /// </summary>
    public sealed class FaultyThrowPlugin : IDwdNativeModPlugin
    {
        public string PluginId => "mod_t3_fault_probe";
        public string DisplayName => "Tier 3 异常隔离测试探针";
        public string Version => "0.1.0";

        public void OnInit(IModBattleHost host)
        {
            throw new InvalidOperationException("Simulated Tier 3 C# NullReference/DivideByZero crash for quarantine verification");
        }

        public void OnTick(IModBattleHost host) { }
        public void OnUnitHit(IModBattleHost host, int attackerIdx, int targetIdx, int damage) { }
        public string GetTelemetrySummary() => "Faulted";
    }
}
