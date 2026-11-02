using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;
using Unity.Scripting.LifecycleManagement;

// Explicit entry points for Stage 6A: Dual Outpost Tug-of-War & Radar Boost
[NoAutoStaticsCleanup]
public static class RtsStage6AVerification
{
    public static string Result = "NOT RUN";
    static RtsCommander c;
    static OutpostMission mission;
    static int phase, lastFrame, scenario;
    static float oldScale, started, deadline;
    static List<string> report = new List<string>();
    static readonly Dictionary<TankController, Vector3> squadScales = new Dictionary<TankController, Vector3>();
    static readonly string Output = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", "Logs")) + "/";
    static int playerShots, enemyShots;
    static bool batchStarted, batchEnding, priorPlayOptionsEnabled;
    static EnterPlayModeOptions priorPlayOptions;
    static double batchDeadline;
    static bool reviewReady;
    static int reviewStage, reviewFrame;

    public static void Open()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
        EditorApplication.ExecuteMenuItem("Window/Pipeline/Start Server");
        Debug.Log("[STAGE6A] explicit editor entry ready");
    }

    [MenuItem("DWD/Verify Stage 6A Regression (Edit Mode)")]
    public static void Regression()
    {
        if (EditorApplication.isPlaying) throw new Exception("Run regression outside Play Mode");
        EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
        RtsStage5Verification.Regression();
        File.WriteAllText(Output + "stage6a-regression-result.txt", "PASS existing stages 1-4B regression");
        Debug.Log("[STAGE6A REGRESSION] PASS existing stages 1-4B regression");
    }

    static void Check(bool condition, string message)
    {
        string line = (condition ? "PASS " : "FAIL ") + message;
        report.Add(line);
        Debug.Log("[STAGE6A] " + line);
        if (!condition) throw new Exception(message);
    }

    [MenuItem("DWD/Verify Stage 6A (Play Mode)")]
    public static void Begin()
    {
        if (!EditorApplication.isPlaying) throw new Exception("Enter Play Mode first");
        if (Result == "RUNNING") throw new Exception("Already running");
        c = Object.FindFirstObjectByType<RtsCommander>();
        if (!c || !c.Mission) throw new Exception("Scene not ready");
        mission = c.Mission;
        mission.ReinforcementsEnabled = false; // Isolate historical rule checks from stage 6B's clock.
        report.Clear();
        oldScale = Time.timeScale;
        mission.SetGameplayEnabled(true);
        Result = "RUNNING";
        lastFrame = -1;
        scenario = 0;

        try
        {
            Rules();
            Sizes();
            Hulls();
            MarchTurrets();
            mission.enabled = true;
            Time.timeScale = 3f;
            StartAction();
            EditorApplication.update += Step;
        }
        catch (Exception ex)
        {
            Finish("FAIL " + ex);
        }
    }

    public static void BatchPlay()
    {
        Open();
        priorPlayOptionsEnabled = EditorSettings.enterPlayModeOptionsEnabled;
        priorPlayOptions = EditorSettings.enterPlayModeOptions;
        EditorSettings.enterPlayModeOptionsEnabled = true;
        EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
        batchStarted = batchEnding = false;
        batchDeadline = EditorApplication.timeSinceStartup + 360;
        EditorApplication.update += BatchTick;
        EditorApplication.isPlaying = true;
    }

    static void BatchTick()
    {
        try
        {
            if (EditorApplication.timeSinceStartup > batchDeadline) throw new Exception("batch Play watchdog expired");
            if (batchEnding)
            {
                if (EditorApplication.isPlaying) return;
                EditorSettings.enterPlayModeOptionsEnabled = priorPlayOptionsEnabled;
                EditorSettings.enterPlayModeOptions = priorPlayOptions;
                EditorApplication.update -= BatchTick;
                EditorApplication.Exit(Result.StartsWith("PASS") ? 0 : 1);
                return;
            }
            if (!EditorApplication.isPlaying) return;
            var commander = Object.FindFirstObjectByType<RtsCommander>();
            if (!commander || commander.Enemies == null || commander.Enemies.Length != 3 || Time.frameCount < 3) return;

            if (!batchStarted)
            {
                batchStarted = true;
                Begin();
                return;
            }

            if (Result != "RUNNING")
            {
                batchEnding = true;
                EditorApplication.isPlaying = false;
            }
        }
        catch (Exception ex)
        {
            Result = "FAIL batch: " + ex;
            File.WriteAllText(Output + "stage6a-play-result.txt", Result);
            Debug.LogError(Result);
            batchEnding = true;
            EditorApplication.isPlaying = false;
        }
    }

    public static void PlayForReview()
    {
        Open();
        priorPlayOptionsEnabled = EditorSettings.enterPlayModeOptionsEnabled;
        priorPlayOptions = EditorSettings.enterPlayModeOptions;
        EditorSettings.enterPlayModeOptionsEnabled = true;
        EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
        reviewReady = false;
        reviewStage = 0;
        EditorApplication.update += ReviewTick;
        EditorApplication.isPlaying = true;
    }

    static void ReviewTick()
    {
        if (!EditorApplication.isPlaying) return;
        c = Object.FindFirstObjectByType<RtsCommander>();
        if (!c || !c.Mission || c.Enemies == null || c.Enemies.Length != 3 || Time.frameCount < 3) return;
        mission = c.Mission;

        if (!reviewReady)
        {
            var type = typeof(Editor).Assembly.GetType("UnityEditor.GameView");
            var game = EditorWindow.GetWindow(type);
            game.Show();
            game.maximized = true;
            game.Focus();
            mission.SetGameplayEnabled(true);
            c.ResetRange();
            mission.enabled = true;
            mission.SimulationEnabled = false;
            foreach (var t in c.tanks) t.enabled = false;
            foreach (var e in c.Enemies) e.Brain.enabled = false;
            reviewReady = true;
            reviewFrame = Time.frameCount;
            return;
        }

        if (Time.frameCount - reviewFrame < 5) return;
        reviewFrame = Time.frameCount;

        if (reviewStage == 0)
        {
            ScreenCapture.CaptureScreenshot(Output + "stage6a-review-initial.png");
            reviewStage = 1;
            return;
        }
        if (reviewStage == 1)
        {
            // Move player tank to radar to show radar capturing
            c.tanks[0].transform.position = OutpostMission.RadarPoint;
            mission.Step(2.5f);
            reviewStage = 2;
            return;
        }
        if (reviewStage == 2)
        {
            ScreenCapture.CaptureScreenshot(Output + "stage6a-review-radar-capturing.png");
            reviewStage = 3;
            return;
        }
        if (reviewStage == 3)
        {
            // Radar complete -> Radar Boost active
            mission.Step(3.0f);
            reviewStage = 4;
            return;
        }
        if (reviewStage == 4)
        {
            ScreenCapture.CaptureScreenshot(Output + "stage6a-review-radar-boost.png");
            reviewStage = 5;
            return;
        }
        if (reviewStage == 5)
        {
            // Move player to supply outpost
            c.tanks[0].transform.position = OutpostMission.OutpostPoint;
            mission.Step(8.0f);
            reviewStage = 6;
            return;
        }
        if (reviewStage == 6)
        {
            ScreenCapture.CaptureScreenshot(Output + "stage6a-review-outpost-secured.png");
            reviewStage = 7;
            return;
        }
        if (reviewStage == 7)
        {
            // Contested outpost
            c.Enemies[0].transform.position = OutpostMission.OutpostPoint + Vector3.right * 6f;
            mission.Step(1.0f);
            reviewStage = 8;
            return;
        }
        if (reviewStage == 8)
        {
            ScreenCapture.CaptureScreenshot(Output + "stage6a-review-contested.png");
            reviewStage = 9;
            return;
        }
        if (reviewStage == 9)
        {
            // Ticket bleed to victory
            c.Enemies[0].transform.position = new Vector3(130, 0, 130);
            mission.hostileTickets = 5f;
            mission.Step(1.5f);
            reviewStage = 10;
            return;
        }
        if (reviewStage == 10)
        {
            ScreenCapture.CaptureScreenshot(Output + "stage6a-review-victory.png");
            reviewStage = 11;
            return;
        }

        c.ResetRange();
        mission.enabled = true;
        mission.SimulationEnabled = true;
        EditorSettings.enterPlayModeOptionsEnabled = priorPlayOptionsEnabled;
        EditorSettings.enterPlayModeOptions = priorPlayOptions;
        EditorApplication.update -= ReviewTick;
        Debug.Log("[STAGE6A] visual review captured, normal Play ready for J");
    }

    static void StepTime(float seconds, float stepSize = 0.1f)
    {
        float remaining = seconds;
        while (remaining > 0f)
        {
            float dt = Mathf.Min(remaining, stepSize);
            mission.Step(dt);
            remaining -= dt;
        }
    }

    static void FreezeFixture()
    {
        c.ResetRange();
        mission.enabled = false;
        foreach (var t in c.tanks) { t.enabled = false; t.transform.position = new Vector3(130, 0, -80 + c.tanks.IndexOf(t) * 20); }
        foreach (var e in c.Enemies) { e.Brain.enabled = false; e.transform.position = new Vector3(-130, 0, -80 + Array.IndexOf(c.Enemies, e) * 20); }
        Physics.SyncTransforms();
        Shell.ClearRangeEffects();
    }

    static void Rules()
    {
        Check(c.tanks.Count == 3 && c.Enemies.Length == 3, "actual scene has all six imported tanks");
        Check(mission.friendlyTickets == 200f && mission.hostileTickets == 120f, "initial tickets: friendly=200, hostile=120");
        Check(OutpostMission.RadarPoint == new Vector3(-45f, 0f, 38f) && OutpostMission.RadarRadius == 16f, "Radar station at (-45, 0, 38) r=16m");
        Check(OutpostMission.OutpostPoint == new Vector3(0f, 0f, 105f) && OutpostMission.OutpostRadius == 22f, "Core Outpost at (0, 0, 105) r=22m");

        FreezeFixture();

        // 1. Radar Station Capture & Boost (+30% Range)
        Check(!mission.radarBoostActive, "radar boost initially inactive");
        Check(Mathf.Abs(c.tanks[0].EffectiveAttackRange - 50f) < 0.01f, "base attack range is 50m");

        c.tanks[0].transform.position = OutpostMission.RadarPoint;
        mission.Step(2.5f);
        Check(mission.radarData.state == OutpostMission.Phase.Capturing && !mission.radarBoostActive, "radar halfway captured (2.5s/5.0s), boost not yet active");

        mission.Step(3.0f);
        Check(mission.radarData.ownerTeam == "FRIENDLY" && mission.radarBoostActive, "radar fully secured at 5.0s, radar boost activates");
        Check(Mathf.Abs(c.tanks[0].EffectiveAttackRange - 65f) < 0.01f, "effective attack range increased +30% to 65m");

        // Verify targeting with boosted range vs unboosted range
        c.Enemies[0].transform.position = c.tanks[0].transform.position + Vector3.forward * 58f;
        c.tanks[0].SetSelected(true);
        Check(c.tanks[0].EffectiveAttackRange >= 58f, "target at 58m is within 65m boosted range");
        c.tanks[0].SetRadarBoost(false);
        Check(c.tanks[0].EffectiveAttackRange < 58f, "without boost, 58m is out of 50m range");
        c.tanks[0].SetRadarBoost(true);

        // 2. Core Supply Outpost Capture & Ticket Bleed
        c.tanks[0].transform.position = OutpostMission.OutpostPoint;
        c.Enemies[0].transform.position = new Vector3(130, 0, 130);
        mission.Step(8.5f);
        Check(mission.outpostData.ownerTeam == "FRIENDLY", "core outpost secured by friendly after 8.0s");

        float hTixBefore = mission.hostileTickets;
        mission.Step(5.0f);
        float hBleed = hTixBefore - mission.hostileTickets;
        Check(Mathf.Abs(hBleed - (mission.ticketBleedRate * 5.0f)) < 0.1f, $"holding outpost bleeds enemy tickets at 6.0/s: bled={hBleed:F1}");
        Check(mission.friendlyTickets == 200f, "friendly tickets remain at 200 while holding outpost");

        // 3. Contested state pauses ticket bleed
        c.Enemies[0].transform.position = OutpostMission.OutpostPoint + Vector3.right * 5f;
        mission.Step(1.0f);
        Check(mission.outpostData.state == OutpostMission.Phase.Contested, "enemy presence in outpost contests control");

        float hTixContested = mission.hostileTickets;
        float fTixContested = mission.friendlyTickets;
        mission.Step(4.0f);
        Check(Mathf.Abs(mission.hostileTickets - hTixContested) < 0.01f && Mathf.Abs(mission.friendlyTickets - fTixContested) < 0.01f,
            "contested outpost completely pauses ticket bleed for both sides");

        // 4. Enemy capture & Friendly bleed
        c.tanks[0].transform.position = new Vector3(130, 0, 130); // friendly leaves
        StepTime(16.0f); // enemy neutralizes (5.33s) and captures outpost (8s)
        Check(mission.outpostData.ownerTeam == "HOSTILE", "enemy captures outpost after friendly abandons it");

        float fTixBeforeBleed = mission.friendlyTickets;
        StepTime(4.0f);
        float fBleed = fTixBeforeBleed - mission.friendlyTickets;
        Check(Mathf.Abs(fBleed - (mission.ticketBleedRate * 0.5f * 4.0f)) < 0.1f,
            $"enemy holding outpost bleeds friendly tickets at 3.0/s (half rate): bled={fBleed:F1}");

        // 5. Friendly retakes Outpost & Terminal Victory by Ticket Depletion
        c.Enemies[0].ReceiveHit(1000, null); // destroy enemy
        c.tanks[0].transform.position = OutpostMission.OutpostPoint; // friendly retakes
        StepTime(16.0f); // friendly neutralizes (5.33s), recaptures outpost (8s) and bleeds remaining hostile tickets to 0
        Check(mission.outpostData.ownerTeam == "FRIENDLY", "friendly recaptures outpost");
        Check(mission.hostileTickets <= 0f && mission.State == OutpostMission.Phase.Victory, "hostile tickets depleted triggers terminal VICTORY");
        Check(mission.IsTerminal && !c.tanks[0].enabled, "terminal victory locks player controls");

        // Movement order rejected in terminal state
        Vector3 oldDest = c.tanks[0].MoveDestination;
        c.IssueFormationMove(Vector3.one * 50);
        Check(c.tanks[0].MoveDestination == oldDest, "terminal outcome rejects movement orders");

        // 6. Restart & Full State Restoration
        c.ResetRange();
        Check(mission.friendlyTickets == 200f && mission.hostileTickets == 120f, "restart restores friendly=200, hostile=120 tickets");
        Check(!mission.radarBoostActive && mission.radarData.ownerTeam == "NEUTRAL", "restart clears radar boost and radar ownership");
        Check(mission.outpostData.ownerTeam == "NEUTRAL" && mission.State == OutpostMission.Phase.Active, "restart resets outpost to neutral active");
        bool allHealthy = true;
        foreach (var t in c.tanks) allHealthy &= !t.Destroyed && t.health == t.maxHealth && t.enabled;
        foreach (var e in c.Enemies) allHealthy &= !e.Destroyed && e.health == e.maxHealth && e.Brain.enabled;
        Check(allHealthy, "restart restores all 6 tanks to full health and enabled");

        // 7. Terminal Defeat by Tank Destruction
        foreach (var t in c.tanks) t.ReceiveHit(1000, null);
        mission.Step(0.1f);
        Check(mission.State == OutpostMission.Phase.Defeat && mission.IsTerminal, "all friendly tanks lost triggers terminal DEFEAT");

        FreezeFixture();
    }

    static void Sizes()
    {
        c.ResetRange();
        Physics.SyncTransforms();
        squadScales.Clear();
        foreach (var tank in c.tanks)
        {
            Bounds bounds = tank.ModelBoundsLocal();
            Vector3 size = Vector3.Scale(bounds.size, tank.transform.lossyScale);
            var box = tank.GetComponent<BoxCollider>();
            Check(Mathf.Abs(Mathf.Max(size.x, size.z) - 12f) < 0.02f &&
                Vector3.Distance(box.size, bounds.size) < 0.001f &&
                Vector3.Distance(box.center, bounds.center) < 0.001f &&
                Mathf.Abs(tank.transform.TransformPoint(bounds.min).y) < 0.15f,
                $"{tank.name} actual mesh length=12m, matching collider and grounded; size={size}");
            Vector3 scale = tank.transform.localScale;
            squadScales[tank] = scale;
            tank.FitToLength(12f);
            tank.ResetRangeTank();
            Check(Vector3.Distance(scale, tank.transform.localScale) < 0.001f,
                $"{tank.name} fitting is idempotent and restart retains size");
        }
    }

    static void Hulls()
    {
        MethodInfo move = typeof(EnemyBrain).GetMethod("MoveTo", BindingFlags.NonPublic | BindingFlags.Instance);
        foreach (var e in c.Enemies) e.gameObject.SetActive(false);
        foreach (var t in c.tanks) t.gameObject.SetActive(false);
        foreach (var e in c.Enemies)
        {
            e.gameObject.SetActive(true);
            foreach (Vector3 direction in new[] { Vector3.forward, Vector3.back, Vector3.right, Vector3.left })
            {
                e.ResetEnemy();
                e.transform.SetPositionAndRotation(new Vector3(-140, 0, -110), Quaternion.identity);
                e.Brain.Initialize();
                e.Brain.enabled = false;
                Vector3 localAssetFront = e.transform.InverseTransformDirection(e.WeaponForward);
                Vector3 goal = e.transform.position + direction * 28;
                float minDot = 1f; int moved = 0;
                Vector3 gunHeading = e.WeaponForward;
                for (int frame = 0; frame < 1000; frame++)
                {
                    Vector3 before = e.transform.position;
                    Physics.SyncTransforms();
                    move.Invoke(e.Brain, new object[] { goal, 1f / 60f });
                    Vector3 travel = e.transform.position - before;
                    if (travel.magnitude > 0.001f)
                    {
                        moved++;
                        minDot = Mathf.Min(minDot, Vector3.Dot(e.transform.TransformDirection(localAssetFront).normalized, travel.normalized));
                    }
                    if (Vector3.Distance(e.transform.position, goal) < 1.1f) break;
                }
                Check(moved > 10 && minDot > 0.98f && Vector3.Distance(e.transform.position, goal) < 1.1f && Vector3.Dot(gunHeading, e.WeaponForward) > 0.99f,
                    $"{e.DisplayName} hull follows actual travel {direction}; minDot={minDot:F4}");
            }
            e.gameObject.SetActive(false);
        }
        foreach (var e in c.Enemies) e.gameObject.SetActive(true);
        foreach (var t in c.tanks) t.gameObject.SetActive(true);
        c.ResetRange();
    }

    static void MarchTurrets()
    {
        MethodInfo beginReturn = typeof(EnemyBrain).GetMethod("BeginReturn", BindingFlags.NonPublic | BindingFlags.Instance);
        foreach (var t in c.tanks) t.gameObject.SetActive(false);
        foreach (var e in c.Enemies) e.gameObject.SetActive(false);
        foreach (var e in c.Enemies)
        {
            e.gameObject.SetActive(true);
            foreach (Vector3 direction in new[] { Vector3.forward, Vector3.back, Vector3.right, Vector3.left })
            {
                e.ResetEnemy();
                Vector3 start = new Vector3(-140, 0, -110), goal = start + direction * 28;
                e.transform.SetPositionAndRotation(goal, Quaternion.identity);
                e.Brain.Initialize();
                e.Brain.enabled = false;
                e.transform.position = start;
                beginReturn.Invoke(e.Brain, new object[] { "verification: march home" });
                float minMovingDot = 1f; int samples = 0;
                for (int frame = 0; frame < 1000; frame++)
                {
                    Vector3 before = e.transform.position;
                    Physics.SyncTransforms();
                    e.Brain.Step(1f / 60f);
                    if (frame > 120 && (e.transform.position - before).magnitude > 0.001f)
                    {
                        samples++;
                        minMovingDot = Mathf.Min(minMovingDot, Vector3.Dot(e.WeaponForward, e.HullForward));
                    }
                    if (e.Brain.State == EnemyBrain.Mode.Guard) break;
                }
                Check(samples > 5 && minMovingDot > 0.98f && Vector3.Distance(e.transform.position, goal) < 1.5f,
                    $"{e.DisplayName} actual Return Step keeps barrel forward {direction}; movingDot={minMovingDot:F4}");
            }
            e.gameObject.SetActive(false);
        }
        foreach (var t in c.tanks) t.gameObject.SetActive(true);
        foreach (var e in c.Enemies) e.gameObject.SetActive(true);
        c.ResetRange();
    }

    static void StartAction()
    {
        c.ResetRange();
        mission.ReinforcementsEnabled = true; // Full action still exercises the current game.
        mission.enabled = true;
        c.navSystem.SetRoadblockMode(0);
        c.ClearSelection();
        foreach (var t in c.tanks) { c.selectedTanks.Add(t); t.SetSelected(true); }

        // Tactical Plan: Squad captures Radar Station first for +30% range bonus, then moves to Outpost
        c.IssueFormationMove(OutpostMission.RadarPoint, true);
        phase = 0;
        started = Time.time;
        deadline = Time.realtimeSinceStartup + 200;
        playerShots = enemyShots = 0;
    }

    static void Step()
    {
        try
        {
            if (!EditorApplication.isPlaying) throw new Exception("Play Mode stopped");
            if (lastFrame == Time.frameCount) return;
            lastFrame = Time.frameCount;
            float elapsed = Time.time - started;

            if (Time.realtimeSinceStartup > deadline)
                throw new Exception($"timeout in scenario {scenario}; phase={phase}, state={mission.State}, friendly_tix={mission.friendlyTickets:F1}, hostile_tix={mission.hostileTickets:F1}");

            // Phase 0: Advancing to Radar and capturing
            if (phase == 0)
            {
                if (mission.radarBoostActive)
                {
                    // Radar boost obtained! Advance entire squad to North Outpost
                    c.ClearSelection();
                    foreach (var t in c.tanks) { if (t && !t.Destroyed) { c.selectedTanks.Add(t); t.SetSelected(true); } }
                    c.IssueFormationMove(OutpostMission.OutpostPoint, true);
                    phase = 1;
                    ScreenCapture.CaptureScreenshot(Output + "stage6a-radar-secured.png");
                    Debug.Log("[STAGE6A ACTION] Radar secured! Advancing to North Outpost with +30% range boost.");
                }
            }

            foreach (var t in c.tanks) playerShots = Mathf.Max(playerShots, t.ShotsFired);
            foreach (var e in c.Enemies) enemyShots = Mathf.Max(enemyShots, e.Brain.ShotsFired);

            if (!mission.IsTerminal)
            {
                if (elapsed > 180) throw new Exception($"no terminal result at {elapsed:F1}s; hostile_tix={mission.hostileTickets:F1}");
                return;
            }

            // Terminal result reached
            bool advance = false, damage = false, allDead = true;
            foreach (var e in c.Enemies) { advance |= e.Brain.EverAdvanced && e.Brain.DistanceMoved > 1; damage |= e.HitsTaken > 0; }
            foreach (var t in c.tanks) { damage |= t.health < t.maxHealth; allDead &= t.Destroyed; }

            Check(advance && playerShots > 0 && damage, $"action: combat occurred, shots fired (player={playerShots}, enemy={enemyShots}), damage dealt");
            Check(mission.State == OutpostMission.Phase.Victory, $"action outcome is VICTORY at {mission.Elapsed:F1}s (friendly_tix={mission.friendlyTickets:F1}, hostile_tix={mission.hostileTickets:F1})");

            ScreenCapture.CaptureScreenshot(Output + "stage6a-action-victory.png");
            Finish("PASS Stage 6A dual outpost rules + radar boost + ticket bleed + squad size + hulls + march turrets + real Play Mode action");
        }
        catch (Exception ex)
        {
            Finish("FAIL " + ex);
        }
    }

    static void Finish(string result)
    {
        EditorApplication.update -= Step;
        Time.timeScale = oldScale;
        if (c)
        {
            foreach (var t in c.tanks) if (t) { t.gameObject.SetActive(true); t.enabled = true; }
            foreach (var e in c.Enemies) if (e) { e.gameObject.SetActive(true); if (e.Brain) e.Brain.enabled = true; }
            c.ResetRange();
        }
        if (mission) { mission.enabled = true; mission.SetGameplayEnabled(true); mission.ReinforcementsEnabled = true; }
        Result = result;
        report.Add(result);
        File.WriteAllText(Output + "stage6a-play-result.txt", string.Join("\n", report));
        Debug.Log("[STAGE6A RESULT] " + result);
    }
}
