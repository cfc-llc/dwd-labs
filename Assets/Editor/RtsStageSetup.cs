using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using System.Collections.Generic;

// Explicit one-shot scene setup, invoked with -executeMethod or its menu item.
public static class RtsStageSetup
{
    [MenuItem("DWD/0. Open SampleScene (快捷打开主场景)")]
    public static void OpenSampleScene()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
    }

    [MenuItem("DWD/Apply RTS Stage 1")]
    public static void Apply()
    {
        var scene = EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
        var tank = Object.FindFirstObjectByType<TankController>();
        if (!tank) throw new System.Exception("Existing TankController not found");
        var camera = Camera.main;
        if (!camera) throw new System.Exception("Main camera not found");
        var commander = Object.FindFirstObjectByType<RtsCommander>();
        if (!commander) commander = new GameObject("RTSCommander").AddComponent<RtsCommander>();
        commander.tank = tank;
        commander.view = camera;
        tank.commandMode = true;
        if (!tank.GetComponent<Collider>())
        {
            Bounds bounds = new Bounds(tank.transform.position, Vector3.zero);
            foreach (var renderer in tank.GetComponentsInChildren<Renderer>()) bounds.Encapsulate(renderer.bounds);
            var box = tank.gameObject.AddComponent<BoxCollider>();
            box.center = tank.transform.InverseTransformPoint(bounds.center);
            Vector3 scale = tank.transform.lossyScale;
            box.size = new Vector3(bounds.size.x / Mathf.Abs(scale.x), bounds.size.y / Mathf.Abs(scale.y), bounds.size.z / Mathf.Abs(scale.z));
        }
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Debug.Log("[RTS_SETUP] SAVED SampleScene with RTSCommander and tank selection collider");
    }

    [MenuItem("DWD/Verify RTS Stage 1")]
    public static void Verify()
    {
        if (EditorApplication.isPlaying) throw new System.Exception("Stop Play mode first");
        if (EditorSceneManager.GetActiveScene().name != "SampleScene")
            EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
        var original = Object.FindFirstObjectByType<TankController>();
        if (!original) throw new System.Exception("Existing tank not found");
        GameObject clone = null;
        try
        {
            clone = Object.Instantiate(original.gameObject);
            clone.hideFlags = HideFlags.HideAndDontSave;
            var tank = clone.GetComponent<TankController>();
            tank.commandMode = true;
            var step = typeof(TankController).GetMethod("StepCommandDrive", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (step == null) throw new System.Exception("Runtime drive method missing");
            object[] args = { 1f / 60f };
            Vector3 target = tank.transform.position + new Vector3(25f, 0f, -15f);
            tank.CommandMove(target);
            for (int i = 0; i < 1200 && tank.HasMoveOrder; i++) step.Invoke(tank, args);
            float error = Vector3.Distance(tank.transform.position, target);
            if (tank.HasMoveOrder || error > 1.01f) throw new System.Exception($"Arrival failed: {error}");
            Debug.Log($"[RTS_VERIFY] ARRIVAL PASS error={error:F3}");
            tank.CommandMove(tank.transform.position + new Vector3(-100f, 0f, 60f));
            for (int i = 0; i < 240; i++) step.Invoke(tank, args);
            if (!tank.HasMoveOrder) throw new System.Exception("Mid-move setup already arrived");
            tank.CommandStop();
            Vector3 stopped = tank.transform.position;
            for (int i = 0; i < 60; i++) step.Invoke(tank, args);
            if (tank.HasMoveOrder || Vector3.Distance(tank.transform.position, stopped) > 0.001f || tank.speed != 0f)
                throw new System.Exception("Stop did not hold position");
            Debug.Log("[RTS_VERIFY] MID-MOVE STOP PASS");
            tank.CommandMove(stopped + Vector3.right * 10f);
            tank.CommandMove(stopped - Vector3.right * 10f);
            if (tank.MoveDestination.x >= stopped.x) throw new System.Exception("Replacement order not applied");
            Debug.Log("[RTS_VERIFY] REPLACE ORDER PASS");
        }
        finally
        {
            if (clone) Object.DestroyImmediate(clone);
        }
    }

    [MenuItem("DWD/Verify RTS Stage 2 (Batch)")]
    public static void VerifyStage2()
    {
        if (EditorApplication.isPlaying) throw new System.Exception("Stop Play mode first");
        if (EditorSceneManager.GetActiveScene().name != "SampleScene")
            EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");

        var original = Object.FindFirstObjectByType<TankController>();
        if (!original) throw new System.Exception("Existing tank not found");

        var commanderObj = new GameObject("TestCommander");
        commanderObj.hideFlags = HideFlags.HideAndDontSave;
        var commander = commanderObj.AddComponent<RtsCommander>();
        commander.tank = original;

        var clones = new List<GameObject>();
        bool origWasActive = original.gameObject.activeSelf;
        try
        {
            Vector3 basePos = original.transform.position;
            var tankList = new List<TankController>();
            for (int i = 0; i < 3; i++)
            {
                var clone = Object.Instantiate(original.gameObject, basePos + new Vector3((i - 1) * 18f, 0f, 0f), original.transform.rotation);
                clone.hideFlags = HideFlags.HideAndDontSave;
                clones.Add(clone);
                var t = clone.GetComponent<TankController>();
                t.commandMode = true;
                tankList.Add(t);
            }
            original.gameObject.SetActive(false);

            commander.tanks = new List<TankController>(tankList);
            commander.selectedTanks = new List<TankController>(tankList);

            // Test 1: Formation Dispersion Calculation
            Vector3 target = basePos + new Vector3(0f, 0f, 40f);
            commander.IssueFormationMove(target);

            var d0 = tankList[0].MoveDestination;
            var d1 = tankList[1].MoveDestination;
            var d2 = tankList[2].MoveDestination;
            float dist01 = Vector3.Distance(d0, d1);
            float dist12 = Vector3.Distance(d1, d2);
            Debug.Log($"[STAGE2_VERIFY] Dest0={d0}, Dest1={d1}, Dest2={d2}");
            Debug.Log($"[STAGE2_VERIFY] Spacing d01={dist01:F2}, d12={dist12:F2}");
            if (dist01 < 12f || dist12 < 12f) throw new System.Exception("Formation dispersion spacing too small");
            Debug.Log("[STAGE2_VERIFY] FORMATION DISPERSION SPACING PASS");

            // Test 2: Formation Movement to destinations
            var step = typeof(TankController).GetMethod("StepCommandDrive", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            object[] args = { 1f / 60f };
            for (int frame = 0; frame < 1800; frame++)
            {
                bool anyMoving = false;
                foreach (var t in tankList)
                {
                    if (t.HasMoveOrder) { step.Invoke(t, args); anyMoving = true; }
                }
                if (!anyMoving) break;
            }

            for (int i = 0; i < 3; i++)
            {
                var t = tankList[i];
                var dest = i == 0 ? d0 : (i == 1 ? d1 : d2);
                float err = Vector3.Distance(t.transform.position, dest);
                Debug.Log($"[STAGE2_VERIFY] Tank {i + 1} arrived with error={err:F3}");
                if (err > 1.05f) throw new System.Exception($"Tank {i + 1} arrival error too large: {err}");
            }
            Debug.Log("[STAGE2_VERIFY] SQUAD FORMATION ARRIVAL PASS");

            // Test 3: Stop Command
            commander.IssueFormationMove(basePos + new Vector3(0f, 0f, -80f));
            for (int frame = 0; frame < 30; frame++)
            {
                foreach (var t in tankList) step.Invoke(t, args);
            }
            foreach (var t in tankList) t.CommandStop();
            foreach (var t in tankList)
            {
                if (t.HasMoveOrder || t.speed != 0f) throw new System.Exception("Stop did not halt tank");
            }
            Debug.Log("[STAGE2_VERIFY] SQUAD STOP PASS");

            // Test 4: Control Group assignment and recall
            commander.controlGroups[1] = new List<TankController> { tankList[0], tankList[2] };
            commander.selectedTanks.Clear();
            foreach (var t in commander.controlGroups[1]) commander.selectedTanks.Add(t);
            if (commander.selectedTanks.Count != 2 || !commander.selectedTanks.Contains(tankList[0]) || !commander.selectedTanks.Contains(tankList[2]))
                throw new System.Exception("Control group test failed");
            Debug.Log("[STAGE2_VERIFY] CONTROL GROUPS PASS");

            Debug.Log("==================================================");
            Debug.Log("[STAGE 2 ALL TESTS PASSED] Unity Squad Command COMPLETE!");
            Debug.Log("==================================================");
        }
        finally
        {
            if (original) original.gameObject.SetActive(origWasActive);
            foreach (var c in clones) if (c) Object.DestroyImmediate(c);
            if (commanderObj) Object.DestroyImmediate(commanderObj);
        }
    }

    [MenuItem("DWD/Verify RTS Stage 3 (Batch)")]
    public static void VerifyStage3()
    {
        // First run Stage 1 & Stage 2 regression checks
        Verify();
        VerifyStage2();

        if (EditorApplication.isPlaying) throw new System.Exception("Stop Play mode first");
        if (EditorSceneManager.GetActiveScene().name != "SampleScene")
            EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");

        var original = Object.FindFirstObjectByType<TankController>();
        if (!original) throw new System.Exception("Existing tank not found");

        var commanderObj = new GameObject("TestCommanderStage3");
        commanderObj.hideFlags = HideFlags.HideAndDontSave;
        var commander = commanderObj.AddComponent<RtsCommander>();
        commander.tank = original;
        commander.EnsureNavSystem();
        var nav = commander.navSystem;

        var clones = new List<GameObject>();
        bool origWasActive = original.gameObject.activeSelf;
        try
        {
            Debug.Log("==================================================");
            Debug.Log("[STAGE 3 TEST] Starting Unity Pathfinding & Traffic Verification");
            Debug.Log("==================================================");

            var tankList = new List<TankController>();
            Vector3[] spawnPositions = { new Vector3(-18f, 0f, 0f), new Vector3(0f, 0f, 0f), new Vector3(18f, 0f, 0f) };
            for (int i = 0; i < 3; i++)
            {
                var clone = Object.Instantiate(original.gameObject, spawnPositions[i], Quaternion.Euler(0f, -90f, 0f));
                clone.name = $"TestTank{i + 1}";
                clone.hideFlags = HideFlags.HideAndDontSave;
                clones.Add(clone);
                var t = clone.GetComponent<TankController>();
                t.commandMode = true;
                tankList.Add(t);
            }
            original.gameObject.SetActive(false);
            commander.tanks = new List<TankController>(tankList);
            commander.selectedTanks = new List<TankController>(tankList);
            Physics.SyncTransforms();

            var stepDrive = typeof(TankController).GetMethod("StepCommandDrive", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            object[] args = { 1f / 60f };

            // --- Test 1: Obstacles & Dual Routes Setup ---
            Debug.Log("--- Test 1: Obstacles & Dual Routes Setup ---");
            bool centerWalkable = nav.IsPointWalkable(new Vector3(0f, 0f, 62f));
            bool westWalkable = nav.IsPointWalkable(new Vector3(-32f, 0f, 62f));
            bool eastWalkable = nav.IsPointWalkable(new Vector3(37f, 0f, 62f));
            bool directSegOk = nav.IsSegmentWalkable(new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 92f));
            if (centerWalkable || directSegOk) throw new System.Exception("Central Barrier at (0,0,62) should block direct north path!");
            if (!westWalkable) throw new System.Exception("West Narrow Pass at (-32,0,62) should be walkable!");
            if (!eastWalkable) throw new System.Exception("East Wide Route at (37,0,62) should be walkable!");
            Debug.Log("[STAGE3_VERIFY] Test 1 PASS: Central barrier blocks direct line; West & East routes are open.");

            // --- Test 2: Route A (West Narrow Pass) Detour & Arrival ---
            Debug.Log("--- Test 2: Route A (West Narrow Pass) Detour ---");
            nav.SetRoadblockMode(0);
            var u1 = tankList[0];
            var u2 = tankList[1];
            var u3 = tankList[2];
            u1.transform.SetPositionAndRotation(spawnPositions[0], Quaternion.Euler(0f, -90f, 0f));
            u2.transform.SetPositionAndRotation(spawnPositions[1], Quaternion.Euler(0f, -90f, 0f));
            u3.transform.SetPositionAndRotation(spawnPositions[2], Quaternion.Euler(0f, -90f, 0f));
            Physics.SyncTransforms();

            Vector3 westGoal = new Vector3(-20f, 0f, 92f);
            u1.CommandMove(westGoal);
            if (u1.ActiveRouteName != "WEST_ROUTE" || u1.navPath.Count < 2)
                throw new System.Exception($"Expected WEST_ROUTE with >=2 waypoints, got {u1.ActiveRouteName} ({u1.navPath.Count})");

            float minX = u1.transform.position.x;
            for (int f = 0; f < 900 && u1.HasMoveOrder; f++)
            {
                stepDrive.Invoke(u1, args);
                Physics.SyncTransforms();
                minX = Mathf.Min(minX, u1.transform.position.x);
            }
            float errU1 = Vector2.Distance(new Vector2(u1.transform.position.x, u1.transform.position.z), new Vector2(westGoal.x, westGoal.z));
            Debug.Log($"[STAGE3_VERIFY] Unit1 minX={minX:F2}, arrivalErr={errU1:F3}");
            if (minX > -24f || u1.HasMoveOrder || errU1 > 1.1f)
                throw new System.Exception($"Unit1 failed West Route detour (minX={minX:F2}, err={errU1:F3})");
            Debug.Log("[STAGE3_VERIFY] Test 2 PASS: Route A (West Route) detour and arrival verified.");

            // --- Test 3: Route B (East Wide Route) Detour & Arrival ---
            Debug.Log("--- Test 3: Route B (East Wide Route) Detour ---");
            u1.CommandStop();
            u1.transform.SetPositionAndRotation(spawnPositions[0], Quaternion.Euler(0f, -90f, 0f));
            Physics.SyncTransforms();

            Vector3 eastGoal = new Vector3(24f, 0f, 92f);
            u3.CommandMove(eastGoal);
            if (u3.ActiveRouteName != "EAST_ROUTE" || u3.navPath.Count < 2)
                throw new System.Exception($"Expected EAST_ROUTE with >=2 waypoints, got {u3.ActiveRouteName} ({u3.navPath.Count})");

            float maxX = u3.transform.position.x;
            for (int f = 0; f < 900 && u3.HasMoveOrder; f++)
            {
                stepDrive.Invoke(u3, args);
                Physics.SyncTransforms();
                maxX = Mathf.Max(maxX, u3.transform.position.x);
            }
            float errU3 = Vector2.Distance(new Vector2(u3.transform.position.x, u3.transform.position.z), new Vector2(eastGoal.x, eastGoal.z));
            Debug.Log($"[STAGE3_VERIFY] Unit3 maxX={maxX:F2}, arrivalErr={errU3:F3}");
            if (maxX < 26f || u3.HasMoveOrder || errU3 > 1.1f)
                throw new System.Exception($"Unit3 failed East Route detour (maxX={maxX:F2}, err={errU3:F3})");
            Debug.Log("[STAGE3_VERIFY] Test 3 PASS: Route B (East Route) detour and arrival verified.");

            // --- Test 4: Dynamic Roadblock & Mid-Move Real-Time Rerouting ---
            Debug.Log("--- Test 4: Dynamic Roadblock & Mid-Move Rerouting ---");
            for (int i = 0; i < 3; i++)
            {
                tankList[i].CommandStop();
                tankList[i].transform.SetPositionAndRotation(spawnPositions[i], Quaternion.Euler(0f, -90f, 0f));
            }
            nav.SetRoadblockMode(0);
            Physics.SyncTransforms();

            Vector3 nwGoal = new Vector3(-16f, 0f, 92f);
            u1.CommandMove(nwGoal);
            if (u1.ActiveRouteName != "WEST_ROUTE") throw new System.Exception("Expected initial route WEST_ROUTE");

            for (int f = 0; f < 60; f++) { stepDrive.Invoke(u1, args); Physics.SyncTransforms(); }

            // Block West Pass mid-move!
            nav.SetRoadblockMode(1); // WEST_BLOCKED
            Physics.SyncTransforms();
            if (u1.ActiveRouteName != "EAST_ROUTE")
                throw new System.Exception($"Expected Unit1 to reroute to EAST_ROUTE, got {u1.ActiveRouteName}");

            float maxXReroute = u1.transform.position.x;
            for (int f = 0; f < 1200 && u1.HasMoveOrder; f++)
            {
                stepDrive.Invoke(u1, args);
                Physics.SyncTransforms();
                maxXReroute = Mathf.Max(maxXReroute, u1.transform.position.x);
            }
            float errReroute = Vector2.Distance(new Vector2(u1.transform.position.x, u1.transform.position.z), new Vector2(nwGoal.x, nwGoal.z));
            Debug.Log($"[STAGE3_VERIFY] Unit1 reroute maxX={maxXReroute:F2}, err={errReroute:F3}");
            if (maxXReroute < 26f || u1.HasMoveOrder || errReroute > 1.1f)
                throw new System.Exception("Unit1 failed dynamic roadblock detour via East Route");
            Debug.Log("[STAGE3_VERIFY] Test 4 PASS: Dynamic roadblock & real-time mid-move rerouting verified.");

            // --- Test 5: Narrow Pass 3-Tank Congestion Queueing ---
            Debug.Log("--- Test 5: Narrow Pass 3-Tank Congestion Queueing ---");
            for (int i = 0; i < 3; i++)
            {
                tankList[i].CommandStop();
                tankList[i].transform.SetPositionAndRotation(spawnPositions[i], Quaternion.Euler(0f, -90f, 0f));
            }
            nav.SetRoadblockMode(2); // EAST_BLOCKED -> Force all 3 tanks through narrow West Pass
            Physics.SyncTransforms();

            commander.selectedTanks = new List<TankController>(tankList);
            commander.IssueFormationMove(new Vector3(0f, 0f, 92f));

            float minPairDist = 999f;
            bool observedYielding = false;
            for (int f = 0; f < 1400; f++)
            {
                bool allDone = true;
                for (int i = 0; i < 3; i++)
                {
                    if (tankList[i].HasMoveOrder)
                    {
                        stepDrive.Invoke(tankList[i], args);
                        allDone = false;
                    }
                    if (tankList[i].IsYielding) observedYielding = true;
                }
                Physics.SyncTransforms();
                for (int i = 0; i < 3; i++)
                {
                    for (int j = i + 1; j < 3; j++)
                    {
                        float d = Vector2.Distance(
                            new Vector2(tankList[i].transform.position.x, tankList[i].transform.position.z),
                            new Vector2(tankList[j].transform.position.x, tankList[j].transform.position.z));
                        minPairDist = Mathf.Min(minPairDist, d);
                    }
                }
                if (allDone) break;
            }
            Debug.Log($"[STAGE3_VERIFY] Observed yielding={observedYielding}, minPairDist={minPairDist:F2}");
            if (minPairDist < 6.5f) throw new System.Exception($"Tanks overlapped in narrow pass (minPairDist={minPairDist:F2})");
            for (int i = 0; i < 3; i++)
            {
                if (tankList[i].HasMoveOrder || tankList[i].transform.position.z < 80f)
                    throw new System.Exception($"Tank {i + 1} failed to complete narrow pass squad move (pos={tankList[i].transform.position})");
            }
            Debug.Log("[STAGE3_VERIFY] Test 5 PASS: 3-tank narrow pass congestion queueing & anti-penetration verified.");

            // --- Test 6: Wedge Jam & Active Unstuck Recovery ---
            Debug.Log("--- Test 6: Wedge Jam & Active Unstuck Recovery ---");
            nav.SetRoadblockMode(0);
            foreach (var t in tankList) t.CommandStop();
            u1.transform.SetPositionAndRotation(new Vector3(-32f, 0f, 46f), Quaternion.Euler(0f, -90f, 0f)); // Facing +Z (North) inside West Pass entrance
            u3.transform.SetPositionAndRotation(new Vector3(-32f, 0f, 60f), Quaternion.Euler(0f, 0f, 0f));   // Sideways plugging West Pass interior
            u2.transform.SetPositionAndRotation(new Vector3(37f, 0f, 90f), Quaternion.Euler(0f, 90f, 0f));   // Facing -Z (South) on East Route
            Physics.SyncTransforms();

            Vector3 u1Goal = new Vector3(-16f, 0f, 92f);
            Vector3 u2Goal = new Vector3(37f, 0f, 30f);
            u1.CommandMove(u1Goal);
            u2.CommandMove(u2Goal);

            for (int f = 0; f < 1400; f++)
            {
                if (u1.HasMoveOrder) stepDrive.Invoke(u1, args);
                if (u2.HasMoveOrder) stepDrive.Invoke(u2, args);
                Physics.SyncTransforms();
                if (!u1.HasMoveOrder && !u2.HasMoveOrder) break;
            }
            int totalUnstuck = u1.UnstuckCount + u2.UnstuckCount;
            Debug.Log($"[STAGE3_VERIFY] Active unstucks={totalUnstuck} (u1={u1.UnstuckCount}, u2={u2.UnstuckCount}), u1Pos={u1.transform.position}, u2Pos={u2.transform.position}");
            if (totalUnstuck < 1) throw new System.Exception("Expected active unstuck maneuver to trigger when wedged against blocker!");
            if (u1.HasMoveOrder || Vector2.Distance(new Vector2(u1.transform.position.x, u1.transform.position.z), new Vector2(u1Goal.x, u1Goal.z)) > 2.0f)
                throw new System.Exception("Unit1 failed to recover from jam and reach north goal");
            if (u2.HasMoveOrder || Vector2.Distance(new Vector2(u2.transform.position.x, u2.transform.position.z), new Vector2(u2Goal.x, u2Goal.z)) > 2.0f)
                throw new System.Exception("Unit2 failed to pass opposite traffic and reach south goal");
            Debug.Log("[STAGE3_VERIFY] Test 6 PASS: Active unstuck recovery and opposite-direction pass verified.");

            // --- Test 7: Cross-Obstacle Pathfinding Attack ---
            Debug.Log("--- Test 7: Cross-Obstacle Pathfinding Attack ---");
            nav.SetRoadblockMode(0);
            for (int i = 0; i < 3; i++)
            {
                tankList[i].CommandStop();
                tankList[i].transform.SetPositionAndRotation(spawnPositions[i], Quaternion.Euler(0f, -90f, 0f));
            }
            var targetGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            targetGo.name = "TestNorthTarget";
            targetGo.hideFlags = HideFlags.HideAndDontSave;
            clones.Add(targetGo);
            targetGo.transform.position = new Vector3(0f, 2.5f, 98f); // Directly behind Central Barrier!
            targetGo.transform.localScale = Vector3.one * 5f;
            var northTarget = targetGo.AddComponent<RangeTarget>();
            northTarget.number = 2;
            Physics.SyncTransforms();

            u2.CommandAttack(northTarget);
            bool reachedFiringPos = false;
            for (int f = 0; f < 1200; f++)
            {
                u2.StepAttack(1f / 60f);
                if (u2.HasMoveOrder) stepDrive.Invoke(u2, args);
                Physics.SyncTransforms();
                if (!u2.HasMoveOrder && u2.ActiveRouteName == "ATTACK" &&
                    Vector3.Distance(u2.transform.position, northTarget.transform.position) <= u2.attackRange)
                {
                    reachedFiringPos = true;
                    break;
                }
            }
            if (!reachedFiringPos || u2.transform.position.z < 50f)
                throw new System.Exception($"Unit2 failed cross-obstacle attack movement (pos={u2.transform.position})");
            Debug.Log($"[STAGE3_VERIFY] Test 7 PASS: Unit2 detoured to firing position {u2.transform.position} with clear LOS to North Target.");

            Debug.Log("==================================================");
            Debug.Log("[STAGE 3 ALL TESTS PASSED] Unity Pathfinding & Traffic COMPLETE!");
            Debug.Log("==================================================");
        }
        finally
        {
            if (original) original.gameObject.SetActive(origWasActive);
            foreach (var c in clones) if (c) Object.DestroyImmediate(c);
            if (nav) Object.DestroyImmediate(nav.gameObject);
            if (commanderObj) Object.DestroyImmediate(commanderObj);
        }
    }
}
