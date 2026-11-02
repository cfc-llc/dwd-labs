using System;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

// Explicit checks only. Begin runs in ordinary Play Mode, with real Update and Shell collision damage.
public static class RtsStage5Verification
{
    public static string Result = "NOT RUN";
    static RtsCommander commander;
    static TankController player;
    static EnemyTank enemy;
    static EnemyBrain brain;
    static int phase, lastFrame;
    static float started, deadline, oldScale, oldMaxHP;
    static Vector3 remembered, stopped, goal;
    static int shots;
    static float oldEnemySpeed;
    static bool sawAutomaticTarget;
    static int modelIndex;

    [MenuItem("DWD/Verify Stage 5 Regression (Batch)")]
    public static void Regression()
    {
        // Legacy drive checks can push the source tank through collision resolution; restore the fixture.
        var original = Object.FindFirstObjectByType<TankController>();
        Vector3 position = original.transform.position;
        Quaternion rotation = original.transform.rotation;
        try { RtsStage4BVerification.Run(); }
        finally { if (original) { original.transform.SetPositionAndRotation(position, rotation); original.CommandStop(); } }
    }

    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    [MenuItem("DWD/Verify Stage 5 (Play Mode)")]
    public static void Begin()
    {
        Check(EditorApplication.isPlaying, "Enter Play Mode first");
        Check(Result != "RUNNING", "Already running");
        commander = Object.FindFirstObjectByType<RtsCommander>();
        if (commander && commander.Mission) commander.Mission.SetGameplayEnabled(false); // Keep stage 5 guard fixtures independent of the stage 6 action.
        Check(commander && commander.Enemies != null && commander.Enemies.Length == 3, "actual scene not ready");
        player = commander.tanks[0]; enemy = commander.Enemies[2]; brain = enemy.Brain;
        Check(brain, "autonomous enemy missing");
        oldScale = Time.timeScale; oldMaxHP = player.maxHealth; oldEnemySpeed = brain.moveSpeed;
        Time.timeScale = 3f; phase = 0; lastFrame = -1;
        Result = "RUNNING";
        ResetFixture(new Vector3(-84f, 0f, -60f), new Vector3(-84f, 0f, 30f));
        Next(0, 1f);
        EditorApplication.update += Step;
    }

    static void ResetFixture(Vector3 pp, Vector3 ep)
    {
        commander.ResetRange();
        foreach (var tank in commander.tanks) tank.gameObject.SetActive(tank == player);
        foreach (var e in commander.Enemies) e.gameObject.SetActive(e == enemy);
        player.maxHealth = oldMaxHP; player.health = oldMaxHP;
        player.transform.SetPositionAndRotation(pp, Quaternion.Euler(0f, -90f, 0f));
        player.CommandStop();
        enemy.transform.SetPositionAndRotation(ep, Quaternion.identity);
        brain.Initialize(); brain.moveSpeed = oldEnemySpeed;
        Physics.SyncTransforms();
        Shell.ClearRangeEffects();
    }

    static void Next(int next, float duration)
    {
        phase = next; started = Time.time; deadline = Time.realtimeSinceStartup + Mathf.Max(15f, duration);
    }

    static float Elapsed => Time.time - started;
    static void Pass(string text) { Debug.Log("[STAGE5 PLAY PASS] " + text); }

    static void Step()
    {
        try
        {
            Check(EditorApplication.isPlaying, "Play Mode stopped");
            if (Time.frameCount == lastFrame) return;
            lastFrame = Time.frameCount;
            Check(Time.realtimeSinceStartup < deadline, $"timeout phase={phase}, ai={brain.State}/{brain.Reason}, hp={player.health}, enemy={enemy.health}, shots={brain.ShotsFired}, pos={enemy.transform.position}, player={player.transform.position}");
            if (phase == 0)
            {
                if (Elapsed < 1f) return;
                Check(!brain.Target && brain.ShotsFired == 0, "guard detected beyond sight range");
                Pass("out-of-range guard does not acquire or fire");
                player.transform.position = new Vector3(-84f, 0f, -22f); Physics.SyncTransforms(); Next(1, 20f);
            }
            else if (phase == 1)
            {
                if (player.health >= player.maxHealth) return;
                Check(brain.ShotsFired > 0 && brain.DistanceMoved > 1f, "enemy did not chase and hit via real shell");
                Check(brain.LastShotClear && brain.LastShotDistance <= brain.fireRange + 0.1f, "invalid shot gate");
                Pass($"visible hostile acquired, chassis advanced {brain.DistanceMoved:F1}m, real enemy shell hit player; shots={brain.ShotsFired}");
                player.CommandMove(player.transform.position); sawAutomaticTarget = false; Next(2, 25f);
            }
            else if (phase == 2)
            {
                sawAutomaticTarget |= player.IsAutomaticTarget;
                if (!enemy.Destroyed && !player.Destroyed) return;
                Check(sawAutomaticTarget && player.ShotsFired > 0 && enemy.HitsTaken > 0 && brain.ShotsFired > 0, "automatic two-way real shell exchange missing");
                Pass($"two-way projectile combat: player shots={player.ShotsFired}, enemy hits={enemy.HitsTaken}, enemy shots={brain.ShotsFired}");
                ResetFixture(new Vector3(0f, 0f, 40f), new Vector3(0f, 0f, 88f)); Next(3, 3f);
            }
            else if (phase == 3)
            {
                if (Elapsed < 2f) return;
                Check(!brain.Target && brain.ShotsFired == 0, "detected/fired through central wall");
                Pass("central wall blocks initial discovery and fire");
                player.transform.position = new Vector3(37f, 0f, 90f); Physics.SyncTransforms(); Next(4, 3f);
            }
            else if (phase == 4)
            {
                if (!brain.Target) return;
                remembered = brain.LastKnownPosition;
                player.transform.position = new Vector3(0f, 0f, 30f); Physics.SyncTransforms();
                shots = brain.ShotsFired; Next(5, 10f);
            }
            else if (phase == 5)
            {
                if (Elapsed < 0.6f) return;
                Check(brain.ShotsFired == shots, "fired through wall after losing sight");
                Check(Vector3.Distance(remembered, brain.LastKnownPosition) < 0.1f, "omniscient hidden-position tracking");
                if (brain.State != EnemyBrain.Mode.Return && brain.State != EnemyBrain.Mode.Guard) return;
                Check(!brain.Target, "target not forgotten");
                Pass("lost sight: remembered last seen position, no wall fire, expires and disengages");
                ResetFixture(new Vector3(-84f, 0f, -20f), new Vector3(-84f, 0f, 30f));
                player.maxHealth = player.health = 10000f;
                brain.maxPursuitSeconds = 3f; Next(6, 15f);
            }
            else if (phase == 6)
            {
                if (brain.State == EnemyBrain.Mode.Return) { player.transform.position = new Vector3(-150f, 0f, -80f); Physics.SyncTransforms(); }
                if (Elapsed < 4f || brain.State != EnemyBrain.Mode.Guard) return;
                Check(brain.DistanceMoved > 1f && Vector3.Distance(enemy.transform.position, brain.Home) < 1.6f, "leashed enemy did not return home");
                Pass("pursuit time limit ends chase and enemy returns to its actual home");
                brain.maxPursuitSeconds = 18f;
                ResetFixture(new Vector3(-120f, 0f, -25f), new Vector3(-84f, 0f, 12f));
                brain.enabled = false; goal = new Vector3(-65f, 0f, 30f);
                commander.ClearSelection(); commander.selectedTanks.Add(player); player.SetSelected(true);
                commander.IssueFormationMove(goal, true); Next(7, 30f);
            }
            else if (phase == 7)
            {
                if (!enemy.Destroyed || player.HasMoveOrder || player.IsAttackMoving) return;
                Check(player.ShotsFired >= 3 && Vector3.Distance(player.transform.position, goal) < 1.1f, "attack-move did not resume original goal");
                Pass("formation attack-move acquired target, killed it with real shells, resumed and reached original destination");
                brain.enabled = true;
                ResetFixture(new Vector3(-84f, 0f, 0f), new Vector3(-84f, 0f, 30f));
                player.CommandAttackMove(new Vector3(-84f, 0f, 40f));
                player.CommandStop(); stopped = player.transform.position; shots = player.ShotsFired; Next(8, 4f);
            }
            else if (phase == 8)
            {
                if (Elapsed < 2f) return;
                Check(!player.AttackTarget && !player.HasMoveOrder && !player.IsAttackMoving && player.IsHoldingFire &&
                    Vector3.Distance(player.transform.position, stopped) < 0.01f && player.ShotsFired == shots, "stop overridden by automatic AI or retaliation");
                Pass("stop overrides attack-move and retaliation, holds position and fire");
                player.CommandMove(new Vector3(-120f, 0f, 0f)); Next(9, 3f);
            }
            else if (phase == 9)
            {
                if (Elapsed < 1f) return;
                Check(!player.AttackTarget && !player.IsAttackMoving, "ordinary move hijacked by autonomous attack");
                Pass("ordinary move preserves the player's order under enemy fire");
                // Reset state must be observed before a legitimate new detection tick.
                foreach (var e in commander.Enemies) if (e.Brain) e.Brain.enabled = false;
                commander.ResetRange(); Physics.SyncTransforms(); Next(10, 2f);
            }
            else if (phase == 10)
            {
                // Other units are restored below; hold all fire while checking reset after delayed destroys.
                foreach (var tank in commander.tanks) tank.CommandStop();
                foreach (var e in commander.Enemies) if (e.Brain) e.Brain.enabled = false;
                if (Elapsed < 0.2f) return;
                Check(Object.FindObjectsByType<Shell>(FindObjectsSortMode.None).Length == 0, "in-flight shells survived reset");
                Check(player.health == player.maxHealth && enemy.health == enemy.maxHealth && !enemy.Destroyed && brain.ShotsFired == 0 && !brain.Target, "reset combat state incomplete");
                Pass("reset clears projectiles, targets, health, wrecks and AI counters");
                modelIndex = 0;
                StartModelCase();
            }
            else if (phase == 11)
            {
                if (player.health >= oldMaxHP) return;
                Check(brain.ShotsFired > 0 && brain.LastShotClear && brain.LastShotDistance <= brain.fireRange, "invalid model shot");
                Pass($"model-specific muzzle/aim real hit: {enemy.DisplayName}; tip={enemy.WeaponMuzzle}, forward={enemy.WeaponForward}");
                modelIndex++;
                if (modelIndex < commander.Enemies.Length) StartModelCase();
                else Finish("PASS: 10 Play Mode scenarios + 3 imported-model real-hit cases; normal Update and shell damage");
            }
        }
        catch (Exception ex) { Finish("FAIL phase=" + phase + ": " + ex.Message); }
    }

    static void StartModelCase()
    {
        enemy = commander.Enemies[modelIndex]; brain = enemy.Brain;
        brain.enabled = true;
        ResetFixture(new Vector3(-84f, 0f, -12f), new Vector3(-84f, 0f, 30f));
        Next(11, 20f);
    }

    static void Finish(string result)
    {
        EditorApplication.update -= Step;
        Time.timeScale = oldScale;
        if (player) player.maxHealth = oldMaxHP;
        if (brain) { brain.moveSpeed = oldEnemySpeed; brain.maxPursuitSeconds = 18f; }
        if (commander)
        {
            foreach (var tank in commander.tanks) tank.gameObject.SetActive(true);
            foreach (var e in commander.Enemies) { e.gameObject.SetActive(true); if (e.Brain) e.Brain.enabled = true; }
            commander.ResetRange();
        }
        Result = result;
        System.IO.File.WriteAllText(System.IO.Path.Combine(Application.dataPath, "..", "Logs", "stage5-play-result.txt"), result);
        Debug.Log("[STAGE5 PLAY RESULT] " + result);
    }
}
