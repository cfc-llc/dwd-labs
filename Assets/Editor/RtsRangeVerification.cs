using UnityEngine;
using UnityEditor;

// Explicit Play Mode verification. No startup hooks or scene writes.
public static class RtsRangeVerification
{
    public static string Result = "NOT RUN";
    static RtsCommander commander;
    static TankController tank;
    static int phase, frame;
    static float deadline;
    static Vector3 start, stopped;
    static float oldScale;

    [MenuItem("DWD/Verify Target Range (Play Mode)")]
    public static void Begin()
    {
        if (!EditorApplication.isPlaying) throw new System.Exception("Enter Play Mode first");
        if (Result == "RUNNING") throw new System.Exception("Already running");
        commander = Object.FindFirstObjectByType<RtsCommander>();
        tank = commander.tank;
        if (commander.Targets == null || commander.Targets.Length != 3) throw new System.Exception("Range not initialized");
        oldScale = Time.timeScale;
        Time.timeScale = 3f;
        commander.ResetRange();
        start = tank.transform.position;
        phase = 0;
        frame = -1;
        deadline = Time.realtimeSinceStartup + 40f;
        Result = "RUNNING";
        SelectTank();
        Attack(0);
        EditorApplication.update += Step;
    }

    static void SelectTank()
    {
        Physics.SyncTransforms();
        var collider = tank.GetComponent<Collider>();
        commander.SelectRay(commander.view.ScreenPointToRay(commander.view.WorldToScreenPoint(collider.bounds.center)));
    }

    static void Attack(int index)
    {
        Physics.SyncTransforms();
        commander.CommandRay(commander.view.ScreenPointToRay(commander.view.WorldToScreenPoint(commander.Targets[index].transform.position)));
        if (tank.AttackTarget != commander.Targets[index]) throw new System.Exception("Target picking failed");
    }

    static void Step()
    {
        try
        {
            if (!EditorApplication.isPlaying) { Finish("FAIL: Play Mode stopped"); return; }
            if (frame == Time.frameCount) return;
            frame = Time.frameCount;
            if (Time.realtimeSinceStartup > deadline) throw new System.Exception($"Timed out phase={phase}, pitch={tank.gunPitch}, muzzle={tank.MuzzlePosition()}, forward={tank.gun.right}, target={tank.AttackTarget}");
            if (phase < 3)
            {
                if (!commander.Targets[phase].Destroyed) return;
                Debug.Log($"[RANGE_VERIFY] PROJECTILE HIT PASS target={phase + 1}");
                phase++;
                if (phase < 3) { Attack(phase); return; }
                if (commander.HitCount != 3) throw new System.Exception("Score not 3/3");
                commander.Targets[0].ReceiveHit();
                if (commander.HitCount != 3) throw new System.Exception("Duplicate score");
                commander.ResetRange();
                if (commander.HitCount != 0 || tank.transform.position != start || tank.AttackTarget) throw new System.Exception("Reset failed");
                tank.CommandAttack(commander.Targets[0]);
                tank.CommandStop();
                stopped = tank.transform.position;
                deadline = Time.realtimeSinceStartup + 15f;
                phase = 3;
                return;
            }
            if (phase == 3)
            {
                if (tank.AttackTarget || tank.HasMoveOrder || tank.transform.position != stopped) throw new System.Exception("Stop failed");
                tank.CommandAttack(commander.Targets[0]);
                tank.CommandMove(start + Vector3.right * 15f);
                if (tank.AttackTarget) throw new System.Exception("Move failed to replace attack");
                phase = 4;
                return;
            }
            if (phase == 4)
            {
                if (tank.HasMoveOrder) return;
                if (Vector3.Distance(tank.transform.position, start + Vector3.right * 15f) > 1.01f) throw new System.Exception("Arrival regression");
                commander.ResetRange();
                tank.transform.position = start + new Vector3(-110f, 0f, -35f);
                tank.CommandAttack(commander.Targets[0]);
                deadline = Time.realtimeSinceStartup + 40f;
                phase = 5;
                return;
            }
            if (phase == 5)
            {
                if (!commander.Targets[0].Destroyed) return;
                Debug.Log("[RANGE_VERIFY] APPROACH AND ATTACK PASS");
                commander.ResetRange();
                tank.FireShell();
                commander.ResetRange();
                phase = 6;
                return;
            }
            if (Object.FindObjectsByType<Shell>(FindObjectsSortMode.None).Length != 0 || Object.FindObjectsByType<RangeImpact>(FindObjectsSortMode.None).Length != 0) return;
            if (commander.HitCount != 0) throw new System.Exception("In-flight reset scored");
            Finish("PASS: picking, three projectile hits, score, duplicate hit, reset, stop, replace order, arrival, approach, in-flight cleanup");
        }
        catch (System.Exception ex) { Finish("FAIL: " + ex.Message); }
    }

    static void Finish(string result)
    {
        EditorApplication.update -= Step;
        Time.timeScale = oldScale;
        if (commander) commander.ResetRange();
        Result = result;
        Debug.Log("[RANGE_VERIFY] " + result);
    }
}
