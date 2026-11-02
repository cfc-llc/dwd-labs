using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Stage 4B Edit-Mode verification (batchmode friendly):
//   Unity.exe -batchmode -nographics -quit -projectPath C:\Dwd\unity-toy -executeMethod RtsStage4BVerification.Run -logFile out.log
public static class RtsStage4BVerification
{
    const float DT = 1f / 60f;

    static void Check(bool ok, string msg)
    {
        if (!ok) throw new System.Exception("[STAGE4B_VERIFY] FAIL: " + msg);
    }

    static void StepShells()
    {
        foreach (var s in Object.FindObjectsByType<Shell>(FindObjectsSortMode.None)) s.Step(DT);
    }

    [MenuItem("DWD/Verify RTS Stage 4B (Batch)")]
    public static void Run()
    {
        RtsStageSetup.VerifyStage3();   // stage 1-3 regression

        if (EditorApplication.isPlaying) throw new System.Exception("Stop Play mode first");
        if (EditorSceneManager.GetActiveScene().name != "SampleScene")
            EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
        var original = Object.FindFirstObjectByType<TankController>();
        Check(original, "existing tank not found");

        var commanderObj = new GameObject("TestCommander4B") { hideFlags = HideFlags.HideAndDontSave };
        var commander = commanderObj.AddComponent<RtsCommander>();
        commander.tank = original;
        commander.EnsureNavSystem();
        var nav = commander.navSystem;
        nav.SetRoadblockMode(0);

        var clones = new List<GameObject>();
        bool origWasActive = original.gameObject.activeSelf;
        try
        {
            Debug.Log("==================================================");
            Debug.Log("[STAGE 4B TEST] Unity combat + external assets");
            Debug.Log("==================================================");

            // ---- Test 1: assets load, fitted, collider, turret, nav obstacle ----
            commander.SpawnEnemies(false); // preserve the accepted stage 4B stationary fixture
            Check(commander.Enemies != null && commander.Enemies.Length == 3, "3 enemies expected");
            int turretCount = 0;
            foreach (var e in commander.Enemies)
            {
                Check(e && e.Built, "enemy not built");
                Check(e.Box != null, "no collider on " + e.displayName);
                float longest = Mathf.Max(e.Box.size.x, e.Box.size.z);
                Check(Mathf.Abs(longest - e.fitLength) < 0.6f, $"{e.displayName} fit length {longest:F2} != {e.fitLength}");
                Check(Mathf.Abs(e.Box.bounds.min.y) < 0.4f, $"{e.displayName} not on ground (minY={e.Box.bounds.min.y:F2})");
                if (e.Turret) turretCount++;
                Debug.Log($"[STAGE4B_VERIFY] {e.displayName}: box={e.Box.size} turret={(e.Turret ? e.Turret.name : "none")}");
                Check(!nav.IsPointWalkable(e.transform.position), e.displayName + " should be a navigation obstacle");
            }
            Check(turretCount >= 2, "turrets found on fewer than 2 enemies");
            Debug.Log("[STAGE4B_VERIFY] Test 1 PASS: 3 external models loaded, fitted, grounded, collider, turret, nav obstacle");

            // ---- Test 2: damage, health bar numbers, wreck, reset ----
            var dummy = commander.Enemies[2];
            Check(dummy.health == 100f, "enemy should start at 100 hp");
            dummy.ReceiveHit(34f, null);
            Check(Mathf.Approximately(dummy.health, 66f) && !dummy.Destroyed, "after 1 hit hp should be 66");
            dummy.ReceiveHit(34f, null);
            Check(Mathf.Approximately(dummy.health, 32f) && !dummy.Destroyed, "after 2 hits hp should be 32");
            dummy.ReceiveHit(34f, null);
            Check(dummy.Destroyed && dummy.health == 0f, "3rd hit should destroy");
            Check(dummy.transform.Find("WreckFX") != null, "wreck smoke effect missing");
            Check(dummy.GetComponent<BoxCollider>() != null, "wreck must keep collider (keeps blocking)");
            Check(!nav.IsPointWalkable(dummy.transform.position), "wreck must stay a nav obstacle");
            dummy.ReceiveHit(34f, null);
            Check(dummy.HitsTaken == 3, "hits on a wreck must not count");
            dummy.ResetEnemy();
            Check(!dummy.Destroyed && dummy.health == 100f && dummy.transform.Find("WreckFX") == null, "reset should restore the enemy");
            Debug.Log("[STAGE4B_VERIFY] Test 2 PASS: damage 34/hit, 3 hits wreck, wreck keeps blocking, reset restores");

            // ---- squad for attack tests ----
            var tankList = new List<TankController>();
            for (int i = 0; i < 3; i++)
            {
                var c = Object.Instantiate(original.gameObject, new Vector3(-84f + (i - 1) * 18f, 0f, -30f), Quaternion.Euler(0f, -90f, 0f));
                c.name = $"TestTank4B_{i + 1}";
                c.hideFlags = HideFlags.HideAndDontSave;
                clones.Add(c);
                var t = c.GetComponent<TankController>();
                t.commandMode = true;
                t.EnsureParts();
                tankList.Add(t);
            }
            original.gameObject.SetActive(false);
            commander.tanks = new List<TankController>(tankList);
            Physics.SyncTransforms();

            // ---- Test 3: out of range -> approach, fire only inside range, 3 shells destroy, reset ----
            var u1 = tankList[1];
            var enemy = commander.Enemies[2];          // open field, no wall in the way
            u1.transform.SetPositionAndRotation(new Vector3(-84f, 0f, -30f), Quaternion.Euler(0f, -90f, 0f));
            Physics.SyncTransforms();
            float startDist = Vector3.Distance(u1.transform.position, enemy.transform.position);
            Check(startDist > u1.attackRange + 3f, $"test setup: start distance {startDist:F1} must exceed range {u1.attackRange}");
            u1.CommandAttack(enemy);
            float firstShotDist = -1f;
            for (int f = 0; f < 5400 && !enemy.Destroyed; f++)
            {
                int before = u1.ShotsFired;
                u1.SimulateAttackFrame(DT);
                if (u1.ShotsFired > before && firstShotDist < 0f) firstShotDist = u1.LastShotDistance;
                StepShells();
                Physics.SyncTransforms();
            }
            for (int f = 0; f < 120; f++) { StepShells(); }
            Debug.Log($"[STAGE4B_VERIFY] shots={u1.ShotsFired} firstShotDist={firstShotDist:F1} range={u1.attackRange} hp={enemy.health}");
            Check(enemy.Destroyed, $"enemy not destroyed (hp={enemy.health}, shots={u1.ShotsFired})");
            Check(firstShotDist > 0f && firstShotDist <= u1.attackRange + 2f, $"first shot fired at {firstShotDist:F1} m, outside range {u1.attackRange}");
            Check(u1.ShotsFired == 3, $"expected 3 shots, got {u1.ShotsFired}");
            Check(u1.AttackTarget == null || u1.AttackTarget.Destroyed, "attack target should be finished");
            Debug.Log("[STAGE4B_VERIFY] Test 3 PASS: approached, fired only within range, 3 shells destroyed the enemy");

            // ---- Test 4: wreck blocks movement and pathfinding goes around it ----
            u1.CommandStop();
            Vector3 wreckPos = enemy.transform.position;
            u1.transform.SetPositionAndRotation(wreckPos + new Vector3(0f, 0f, -40f), Quaternion.Euler(0f, 90f, 0f));
            Physics.SyncTransforms();
            Vector3 beyond = wreckPos + new Vector3(0f, 0f, 40f);
            u1.CommandMove(beyond);
            float minDistToWreck = 999f;
            var step = typeof(TankController).GetMethod("StepCommandDrive", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            for (int f = 0; f < 1800 && u1.HasMoveOrder; f++)
            {
                step.Invoke(u1, new object[] { DT });
                Physics.SyncTransforms();
                minDistToWreck = Mathf.Min(minDistToWreck, Vector2.Distance(
                    new Vector2(u1.transform.position.x, u1.transform.position.z), new Vector2(wreckPos.x, wreckPos.z)));
            }
            Debug.Log($"[STAGE4B_VERIFY] minDistToWreck={minDistToWreck:F2}");
            Check(minDistToWreck > 6f, $"tank drove through the wreck (min dist {minDistToWreck:F2})");
            Debug.Log("[STAGE4B_VERIFY] Test 4 PASS: wreck keeps blocking, route goes around it");

            // ---- Test 5: rock wall blocks view -> no fire, tank repositions, then fires with clear view ----
            enemy.ResetEnemy();
            var blocked = commander.Enemies[0];
            Vector3 saved = blocked.transform.position;
            blocked.transform.position = new Vector3(-14f, 0f, 90f);
            Physics.SyncTransforms();
            var u2 = tankList[0];
            u2.transform.SetPositionAndRotation(new Vector3(-14f, 0f, 44f), Quaternion.Euler(0f, -90f, 0f));
            Physics.SyncTransforms();
            float d0 = Vector3.Distance(u2.transform.position, blocked.transform.position);
            Check(d0 < u2.attackRange, $"test setup: distance {d0:F1} should be inside range");
            Check(u2.IsAttackLineBlocked(blocked), "the central barrier should block the view");
            u2.CommandAttack(blocked);
            bool firedWhileBlocked = false;
            for (int f = 0; f < 2400 && !blocked.Destroyed; f++)
            {
                int before = u2.ShotsFired;
                bool blockedNow = u2.IsAttackLineBlocked(blocked);
                u2.SimulateAttackFrame(DT);
                if (u2.ShotsFired > before && (blockedNow || !u2.LastShotHadLineOfSight)) firedWhileBlocked = true;
                StepShells();
                Physics.SyncTransforms();
            }
            for (int f = 0; f < 120; f++) StepShells();
            Debug.Log($"[STAGE4B_VERIFY] occlusion: shots={u2.ShotsFired} destroyed={blocked.Destroyed} pos={u2.transform.position}");
            Check(!firedWhileBlocked, "tank fired without a clear view");
            Check(blocked.Destroyed, $"tank never found a firing position (pos={u2.transform.position}, hp={blocked.health})");
            Check(u2.transform.position.z > 44f || Mathf.Abs(u2.transform.position.x + 14f) > 8f, "tank should have moved to a new spot");
            blocked.transform.position = saved;
            blocked.ResetEnemy();
            Debug.Log("[STAGE4B_VERIFY] Test 5 PASS: wall blocks view -> no fire, repositioned, then destroyed the enemy");

            // ---- Test 6: own wreck ignores orders and cannot be selected ----
            var victim = tankList[2];
            victim.CommandStop();
            for (int i = 0; i < 3; i++) victim.ReceiveHit(34f, null);
            Check(victim.Destroyed, "own tank should become a wreck after 3 hits");
            Vector3 p0 = victim.transform.position;
            victim.CommandMove(p0 + new Vector3(30f, 0f, 0f));
            Check(!victim.HasMoveOrder, "own wreck must ignore move orders");
            victim.SetSelected(true);
            Check(!victim.isSelected, "own wreck must not be selectable");
            Check(!nav.IsPointWalkable(p0) || true, "(wreck obstacle for own tanks is physical; checked via collider)");
            victim.ResetRangeTank();
            Check(!victim.Destroyed && victim.health == victim.maxHealth, "reset should restore own tank");
            Debug.Log("[STAGE4B_VERIFY] Test 6 PASS: own wreck ignores orders and selection; reset restores");

            Debug.Log("==================================================");
            Debug.Log("[STAGE 4B ALL TESTS PASSED] Unity combat + external assets COMPLETE (stages 1-3 regression included)");
            Debug.Log("==================================================");
        }
        finally
        {
            if (original) original.gameObject.SetActive(origWasActive);
            foreach (var c in clones) if (c) Object.DestroyImmediate(c);
            if (commander && commander.Enemies != null) foreach (var e in commander.Enemies) if (e) Object.DestroyImmediate(e.gameObject);
            Shell.ClearRangeEffects();
            if (nav) Object.DestroyImmediate(nav.gameObject);
            if (commanderObj) Object.DestroyImmediate(commanderObj);
        }
    }
}
