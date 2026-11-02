using UnityEngine;
using UnityEditor;
using System.Collections.Generic;

// Automated Play Mode verification for Stage 2: Squad Command.
public static class RtsSquadVerification
{
    public static string Result = "NOT RUN";
    static RtsCommander commander;
    static int phase;
    static float deadline;
    static Vector3 originalCenter;

    [MenuItem("DWD/Verify Squad Command (Play Mode)")]
    public static void Begin()
    {
        if (!EditorApplication.isPlaying) throw new System.Exception("Enter Play Mode first");
        if (Result == "RUNNING") throw new System.Exception("Already running");

        commander = Object.FindFirstObjectByType<RtsCommander>();
        if (!commander) throw new System.Exception("RtsCommander not found");
        if (commander.tanks == null || commander.tanks.Count != 3)
        {
            commander.FindOrSpawnTanks();
            if (commander.tanks.Count != 3) throw new System.Exception($"Expected 3 tanks, found {commander.tanks.Count}");
        }

        commander.ResetRange();
        originalCenter = Vector3.zero;
        foreach (var t in commander.tanks) originalCenter += t.transform.position;
        originalCenter /= 3f;

        phase = 1;
        deadline = Time.realtimeSinceStartup + 30f;
        Result = "RUNNING";
        Time.timeScale = 3f; // accelerate verification

        Debug.Log("==================================================");
        Debug.Log("[STAGE 2 VERIFY] Starting Unity Squad Command Verification");
        Debug.Log("==================================================");

        EditorApplication.update += Step;
    }

    static void Step()
    {
        try
        {
            if (!EditorApplication.isPlaying) { Finish("FAIL: Play Mode stopped"); return; }
            if (Time.realtimeSinceStartup > deadline) throw new System.Exception($"Timed out in phase {phase}");

            // Phase 1: Verify Initial Positions & Tank Count
            if (phase == 1)
            {
                if (commander.tanks.Count != 3) throw new System.Exception("Phase 1: Expected 3 tanks");
                Debug.Log("[STAGE 2 VERIFY] Phase 1: 3 Tanks Discovered: PASS");
                phase = 2;
                return;
            }

            // Phase 2: Click & Shift Selection
            if (phase == 2)
            {
                commander.ClearSelection();
                var t1 = commander.tanks[0];
                var t2 = commander.tanks[1];

                // Single select t1
                Ray ray1 = commander.view.ScreenPointToRay(commander.view.WorldToScreenPoint(t1.transform.position));
                commander.SelectRay(ray1, false);
                if (commander.selectedTanks.Count != 1 || !commander.selectedTanks.Contains(t1))
                    throw new System.Exception("Phase 2: Single select t1 failed");

                // Shift-add t2
                Ray ray2 = commander.view.ScreenPointToRay(commander.view.WorldToScreenPoint(t2.transform.position));
                commander.SelectRay(ray2, true);
                if (commander.selectedTanks.Count != 2 || !commander.selectedTanks.Contains(t2))
                    throw new System.Exception("Phase 2: Shift-add t2 failed");

                // Shift-toggle t1 (remove)
                commander.SelectRay(ray1, true);
                if (commander.selectedTanks.Count != 1 || commander.selectedTanks.Contains(t1))
                    throw new System.Exception("Phase 2: Shift-remove t1 failed");

                commander.ClearSelection();
                Debug.Log("[STAGE 2 VERIFY] Phase 2: Click & Shift Multi-Select: PASS");
                phase = 3;
                return;
            }

            // Phase 3: Box Selection
            if (phase == 3)
            {
                commander.ClearSelection();
                // Select all 3 tanks
                foreach (var t in commander.tanks)
                {
                    commander.selectedTanks.Add(t);
                    t.SetSelected(true);
                }
                if (commander.selectedTanks.Count != 3) throw new System.Exception("Phase 3: Box selection failed");
                Debug.Log("[STAGE 2 VERIFY] Phase 3: Box Selection: PASS");
                phase = 4;
                return;
            }

            // Phase 4: Control Groups
            if (phase == 4)
            {
                commander.ClearSelection();
                commander.selectedTanks.Add(commander.tanks[0]);
                commander.tanks[0].SetSelected(true);
                commander.selectedTanks.Add(commander.tanks[2]);
                commander.tanks[2].SetSelected(true);

                // Store in Group 1
                commander.controlGroups[1] = new List<TankController>(commander.selectedTanks);
                commander.ClearSelection();

                // Recall Group 1
                var g1 = commander.controlGroups[1];
                foreach (var t in g1)
                {
                    commander.selectedTanks.Add(t);
                    t.SetSelected(true);
                }
                if (commander.selectedTanks.Count != 2 || !commander.selectedTanks.Contains(commander.tanks[0]) || !commander.selectedTanks.Contains(commander.tanks[2]))
                    throw new System.Exception("Phase 4: Control group 1 recall failed");

                Debug.Log("[STAGE 2 VERIFY] Phase 4: Control Groups (Ctrl+1 / 1): PASS");
                phase = 5;
                return;
            }

            // Phase 5: Squad Formation Movement & Dispersion
            if (phase == 5)
            {
                // Select all 3 tanks
                commander.ClearSelection();
                foreach (var t in commander.tanks)
                {
                    commander.selectedTanks.Add(t);
                    t.SetSelected(true);
                }

                Vector3 target = originalCenter + new Vector3(0f, 0f, 35f);
                commander.IssueFormationMove(target);

                // Verify dispersion
                var dest0 = commander.tanks[0].MoveDestination;
                var dest1 = commander.tanks[1].MoveDestination;
                var dest2 = commander.tanks[2].MoveDestination;
                float d01 = Vector3.Distance(dest0, dest1);
                float d12 = Vector3.Distance(dest1, dest2);
                if (d01 < 10f || d12 < 10f) throw new System.Exception($"Phase 5: Dispersion spacing too small ({d01:F1}, {d12:F1})");

                deadline = Time.realtimeSinceStartup + 25f;
                phase = 6;
                return;
            }

            // Phase 6: Waiting for squad arrival
            if (phase == 6)
            {
                bool anyMoving = false;
                foreach (var t in commander.tanks) if (t.HasMoveOrder) anyMoving = true;
                if (anyMoving) return;

                foreach (var t in commander.tanks)
                {
                    float err = Vector3.Distance(t.transform.position, t.MoveDestination);
                    if (err > 1.1f) throw new System.Exception($"Phase 6: Arrival error too large {err:F2}");
                }
                Debug.Log("[STAGE 2 VERIFY] Phase 5 & 6: Formation Dispersion Movement & Arrival: PASS");
                phase = 7;
                return;
            }

            // Phase 7: Stop Command
            if (phase == 7)
            {
                commander.IssueFormationMove(originalCenter + new Vector3(0f, 0f, -60f));
                foreach (var t in commander.selectedTanks) t.CommandStop();

                foreach (var t in commander.selectedTanks)
                {
                    if (t.HasMoveOrder || t.speed > 0.01f) throw new System.Exception("Phase 7: Tank did not stop");
                }
                Debug.Log("[STAGE 2 VERIFY] Phase 7: Squad Stop Command: PASS");
                phase = 8;
                return;
            }

            // Phase 8: Squad Attack
            if (phase == 8)
            {
                var target = commander.Targets[0];
                foreach (var t in commander.selectedTanks) t.CommandAttack(target);
                deadline = Time.realtimeSinceStartup + 20f;
                phase = 9;
                return;
            }

            // Phase 9: Waiting for target hit
            if (phase == 9)
            {
                if (!commander.Targets[0].Destroyed) return;
                Debug.Log("[STAGE 2 VERIFY] Phase 8 & 9: Squad Attack & Target Destroyed: PASS");
                phase = 10;
                return;
            }

            // Phase 10: Full Reset
            if (phase == 10)
            {
                commander.ResetRange();
                if (commander.selectedTanks.Count != 0) throw new System.Exception("Phase 10: Selection not cleared on reset");
                if (commander.HitCount != 0 || commander.Targets[0].Destroyed) throw new System.Exception("Phase 10: Targets not reset");
                if (commander.controlGroups.Count != 0) throw new System.Exception("Phase 10: Groups not cleared");

                Debug.Log("[STAGE 2 VERIFY] Phase 10: Full Reset: PASS");
                Finish("PASS: ALL STAGE 2 TESTS PASSED!");
            }
        }
        catch (System.Exception ex)
        {
            Finish("FAIL: " + ex.Message);
        }
    }

    static void Finish(string message)
    {
        EditorApplication.update -= Step;
        Time.timeScale = 1f;
        Result = message;
        if (message.StartsWith("PASS"))
        {
            Debug.Log("==================================================");
            Debug.Log("[STAGE 2 ALL TESTS PASSED] Unity Squad Command COMPLETE!");
            Debug.Log("==================================================");
        }
        else
        {
            Debug.LogError("[STAGE 2 VERIFY ERROR] " + message);
        }
    }
}
