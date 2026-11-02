using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Unity.Scripting.LifecycleManagement;
using Object = UnityEngine.Object;

// Stage 6C (Tactical Cover & Physical Line-of-Sight Occlusion) Automated Play-Mode & Visual Verification
[NoAutoStaticsCleanup]
public static class RtsStage6CVerification
{
    static readonly string Output = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", "Logs")) + "/";
    static readonly List<string> report = new List<string>();
    static RtsCommander c;
    static OutpostMission mission;
    static IEnumerator routine;
    static bool started, ending, priorOptionsEnabled, visual;
    static EnterPlayModeOptions priorOptions;
    static double watchdog;
    static int lastFrame;
    static float oldScale;
    static Keyboard keyboard, priorKeyboard;
    static Mouse mouse, priorMouse;
    static InputSettings.EditorInputBehaviorInPlayMode oldInput;
    static InputSettings.BackgroundBehavior oldBackground;
    public static string Result = "NOT RUN";

    [MenuItem("DWD/Stage 6C/Trigger Cover Demo Step (Play Mode)")]
    public static void TriggerCoverDemoMenu()
    {
        if (!EditorApplication.isPlaying) throw new Exception("Enter Play Mode first");
        var commander = Object.FindFirstObjectByType<RtsCommander>();
        if (!commander || !commander.Mission) throw new Exception("SampleScene is not ready");
        commander.Mission.TriggerCoverDemo();
    }

    [MenuItem("DWD/Stage 6C/Verify Stage 6C (Play Mode)")]
    public static void BatchPlay()
    {
        if (EditorApplication.isPlaying) throw new Exception("Start outside Play Mode");
        EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
        priorOptionsEnabled = EditorSettings.enterPlayModeOptionsEnabled;
        priorOptions = EditorSettings.enterPlayModeOptions;
        EditorSettings.enterPlayModeOptionsEnabled = true;
        EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
        started = ending = false;
        lastFrame = -1;
        report.Clear();
        Result = "RUNNING";
        watchdog = EditorApplication.timeSinceStartup + 240;
        EditorApplication.update += Tick;
        EditorApplication.isPlaying = true;
    }

    public static void BatchVisual()
    {
        visual = true;
        BatchPlay();
    }

    static void Check(bool ok, string label)
    {
        report.Add((ok ? "PASS " : "FAIL ") + label);
        Debug.Log("[STAGE6C] " + report[report.Count - 1]);
        if (!ok) throw new Exception(label);
    }

    static void Tick()
    {
        try
        {
            if (ending)
            {
                if (EditorApplication.isPlaying) return;
                EditorSettings.enterPlayModeOptionsEnabled = priorOptionsEnabled;
                EditorSettings.enterPlayModeOptions = priorOptions;
                EditorApplication.update -= Tick;
                EditorApplication.Exit(Result.StartsWith("PASS") ? 0 : 1);
                return;
            }
            if (EditorApplication.timeSinceStartup > watchdog) throw new Exception("240s watchdog expired");
            if (!EditorApplication.isPlaying || lastFrame == Time.frameCount) return;
            lastFrame = Time.frameCount;
            if (!started)
            {
                c = Object.FindFirstObjectByType<RtsCommander>();
                if (!c || !c.Mission || c.Enemies == null || c.Enemies.Length != 3 || Time.frameCount < 4) return;
                mission = c.Mission;
                started = true;
                oldScale = Time.timeScale;
                priorKeyboard = Keyboard.current;
                priorMouse = Mouse.current;
                oldInput = InputSystem.settings.editorInputBehaviorInPlayMode;
                oldBackground = InputSystem.settings.backgroundBehavior;
                InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
                InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
                keyboard = InputSystem.AddDevice<Keyboard>("Stage6CKeyboard");
                mouse = InputSystem.AddDevice<Mouse>("Stage6CMouse");
                keyboard.MakeCurrent();
                mouse.MakeCurrent();
                Time.timeScale = 3f;
                routine = visual ? Visual() : Run();
            }
            if (!routine.MoveNext())
            {
                Finish(visual
                    ? "PASS Stage 6C runtime visual captures"
                    : "PASS Stage 6C tactical covers, LoS occlusion, physical shell blocking, emerge lock-on, path detour and C demo");
            }
        }
        catch (Exception ex)
        {
            Finish("FAIL " + ex);
        }
    }

    static void IsolatePair(TankController u, EnemyTank e)
    {
        c.ResetRange();
        mission.SimulationEnabled = false;
        mission.ReinforcementsEnabled = false;
        Shell.ClearRangeEffects();
        for (int i = 0; i < c.tanks.Count; i++)
        {
            var t = c.tanks[i];
            t.CommandStop();
            t.AutoCombatEnabled = (t == u);
            t.enabled = (t == u);
            if (t != u) t.transform.position = new Vector3(135f, t.transform.position.y, -90f + i * 20f);
        }
        for (int i = 0; i < c.Enemies.Length; i++)
        {
            var en = c.Enemies[i];
            en.ResetEnemy();
            en.Brain.enabled = false;
            if (en != e) en.transform.position = new Vector3(-135f, 0f, -90f + i * 20f);
        }
        u.ResetLoSForDemo();
        u.SetRadarBoost(true); // 65m boosted radar/attack range
        mission.ApplyDifficultySettings();
        Physics.SyncTransforms();
    }

    static IEnumerator Run()
    {
        c.ResetRange();
        Physics.SyncTransforms();

        // --- T1: 3 Tactical Covers & Foolproof Difficulty ---
        var covers = c.navSystem.GetTacticalCovers();
        Check(covers != null && covers.Count == 3, "T1.1: 3 tactical covers spawned in RtsNavSystem");
        bool allCollidersAndNav = true;
        foreach (var cov in covers)
        {
            var box = cov.body ? cov.body.GetComponent<BoxCollider>() : null;
            bool blockedInNav = !c.navSystem.IsPointWalkable(cov.pos);
            if (!box || box.isTrigger || !blockedInNav) allCollidersAndNav = false;
        }
        Check(allCollidersAndNav, "T1.2: all 3 covers have solid BoxColliders and block A* nav grid");
        Check(c.tanks[0].reloadTime <= 1.45f && c.Enemies[0].Brain.shellDamage <= 8f,
            $"T1.3: foolproof difficulty active in Mission Mode (player reload={c.tanks[0].reloadTime:F1}s, enemy dmg={c.Enemies[0].Brain.shellDamage:F1})");

        var u = c.tanks[0];
        var e = c.Enemies[1];

        // --- T2: Enemy Behind Cover Does Not Trigger Radar Alert or Auto-Acquisition (All 3 Covers) ---
        foreach (var cov in covers)
        {
            IsolatePair(u, e);
            u.transform.SetPositionAndRotation(cov.pos + new Vector3(0f, -cov.pos.y, -16f), Quaternion.Euler(0f, -90f, 0f));
            e.transform.SetPositionAndRotation(cov.pos + new Vector3(0f, -cov.pos.y, 16f), Quaternion.Euler(0f, 180f, 0f));
            e.Brain.Initialize();
            e.Brain.huntEnabled = false;
            e.Brain.enabled = true;
            Physics.SyncTransforms();

            float until = Time.time + 1.2f;
            while (Time.time < until) yield return null;

            Check(u.IsOccludedByCover(e) && !u.RadarAlert && u.OccludedEnemyCount == 1 && u.AttackTarget == null && u.ShotsFired == 0,
                $"T2 ({cov.name}): enemy behind cover does NOT trigger radar_alert or player auto-acquisition");
            Check(e.Brain.IsOccludedByCover(u) && e.Brain.Target == null && e.Brain.ShotsFired == 0,
                $"T2 ({cov.name}): player behind cover is NOT acquired or fired upon by enemy AI");
        }

        // --- T3: Moving Out From Cover Immediately Triggers Target Acquisition & Re-entering Cover Stops Fire ---
        var westCover = covers[0]; // CoverWestBoulder (-58, 2.2, 98)
        IsolatePair(u, e);
        u.transform.SetPositionAndRotation(new Vector3(-45f, 0f, 82f), Quaternion.Euler(0f, -90f, 0f));
        e.transform.SetPositionAndRotation(new Vector3(-45f, 0f, 114f), Quaternion.Euler(0f, 180f, 0f)); // Emerged laterally
        e.Brain.Initialize();
        e.Brain.huntEnabled = false;
        e.Brain.enabled = true;
        Physics.SyncTransforms();

        u.StepAutonomy(0.05f);
        Check(!u.IsOccludedByCover(e) && u.RadarAlert && u.AttackTarget == e,
            "T3.1: moving out from behind cover immediately triggers radar_alert and locks onto enemy");

        float waitHit = Time.time + 8f;
        while (e.health >= e.maxHealth && Time.time < waitHit) yield return null;
        Check(u.ShotsFired > 0 && e.health < e.maxHealth,
            $"T3.2: after emerging from cover, player fires and deals real shell damage (enemy hp={e.health:F0})");

        // Move both back behind CoverWestBoulder -> verify firing suppressed while occluded
        u.transform.position = new Vector3(-58f, 0f, 82f);
        e.transform.position = new Vector3(-58f, 0f, 114f);
        Physics.SyncTransforms();
        Shell.ClearRangeEffects();
        int shotsAtHide = u.ShotsFired;
        float waitHide = Time.time + 1.5f;
        while (Time.time < waitHide) yield return null;
        Check(u.IsOccludedByCover(e) && u.ShotsFired == shotsAtHide,
            "T3.3: retreating back behind cover immediately suppresses firing through cover");

        // --- T4: Firing When Cover Is in Line of Fire Hits Cover and Deals 0 Damage to Target Behind It ---
        foreach (var cov in covers)
        {
            IsolatePair(u, e);
            c.navSystem.ResetCoverCounters();
            u.transform.SetPositionAndRotation(cov.pos + new Vector3(0f, -cov.pos.y, -16f), Quaternion.Euler(0f, -90f, 0f));
            e.transform.SetPositionAndRotation(cov.pos + new Vector3(0f, -cov.pos.y, 16f), Quaternion.Euler(0f, 180f, 0f));
            e.Brain.Initialize();
            e.Brain.enabled = false;
            u.enabled = false;
            Physics.SyncTransforms();

            var s1 = u.FireToward(e.AimPoint);
            var s2 = e.Brain.FireToward(u.AimPoint);
            Check(s1 != null && s2 != null, $"T4 ({cov.name}): both tanks launched ballistic shells across cover");

            for (int f = 0; f < 120 && (!s1.Finished || !s2.Finished); f++)
            {
                if (!s1.Finished) s1.Step(1f / 60f);
                if (!s2.Finished) s2.Step(1f / 60f);
            }
            Check(cov.shellsBlocked == 2 && s1.LastHit == cov.name && s2.LastHit == cov.name,
                $"T4 ({cov.name}): both shells physically intercepted by {cov.name} (blocked={cov.shellsBlocked})");
            Check(Mathf.Approximately(e.health, e.maxHealth) && Mathf.Approximately(u.health, u.maxHealth),
                $"T4 ({cov.name}): targets behind cover take 0 damage (enemy hp={e.health:F0}, player hp={u.health:F0})");
        }

        // --- T5: A* Pathfinding Around Cover + Interactive C Key 2-Step Demo + Backspace Reset ---
        IsolatePair(u, e);
        u.enabled = true;
        u.transform.SetPositionAndRotation(new Vector3(-58f, 0f, 82f), Quaternion.Euler(0f, -90f, 0f));
        Physics.SyncTransforms();
        Vector3 northOfCover = new Vector3(-58f, 0f, 114f);
        u.CommandMove(northOfCover);
        float minCoverDist = 999f;
        float moveDeadline = Time.time + 15f;
        while (u.HasMoveOrder && Time.time < moveDeadline)
        {
            float d = Vector2.Distance(
                new Vector2(u.transform.position.x, u.transform.position.z),
                new Vector2(westCover.pos.x, westCover.pos.z));
            minCoverDist = Mathf.Min(minCoverDist, d);
            yield return null;
        }
        Check(!u.HasMoveOrder && Vector3.Distance(u.transform.position, northOfCover) < 1.5f && minCoverDist > 5.2f,
            $"T5.1: A* pathfinding detours around CoverWestBoulder without penetration (minDist={minCoverDist:F2}m)");

        // Press C (Step 1: Cover blocks LoS & shells)
        c.ResetRange();
        c.enabled = true;
        mission.SimulationEnabled = true;
        InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.C));
        yield return null; yield return null;
        InputSystem.QueueStateEvent(keyboard, new KeyboardState());
        float step1Wait = Time.time + 1.2f;
        while (Time.time < step1Wait) yield return null;
        Check(mission.CoverDemoStep == 1 && c.navSystem.GetTotalShellsBlocked() >= 2 && !c.tanks[0].RadarAlert &&
            c.tanks[0].OccludedEnemyCount == 1 && Mathf.Approximately(c.Enemies[1].health, c.Enemies[1].maxHealth),
            $"T5.2: C key Step 1 demonstrates cover LoS occlusion & shell interception (blocked={c.navSystem.GetTotalShellsBlocked()}, enemy hp={c.Enemies[1].health:F0})");

        // Press C again (Step 2: Emerge & immediate lock-on)
        InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.C));
        yield return null; yield return null;
        InputSystem.QueueStateEvent(keyboard, new KeyboardState());
        float step2Wait = Time.time + 2.5f;
        while (c.Enemies[1].health >= c.Enemies[1].maxHealth && Time.time < step2Wait) yield return null;
        Check(mission.CoverDemoStep == 2 && c.tanks[0].RadarAlert && c.tanks[0].AttackTarget == c.Enemies[1] && c.Enemies[1].health < c.Enemies[1].maxHealth,
            $"T5.3: C key Step 2 demonstrates emerging from cover -> immediate lock-on & live shell damage (enemy hp={c.Enemies[1].health:F0})");

        // Press Backspace (Full Reset)
        InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Backspace));
        yield return null; yield return null;
        InputSystem.QueueStateEvent(keyboard, new KeyboardState());
        Check(mission.CoverDemoStep == 0 && c.navSystem.GetTotalShellsBlocked() == 0 && c.tanks.Count == 3 && c.Enemies.Length == 3 &&
            Mathf.Approximately(c.Enemies[1].health, c.Enemies[1].maxHealth),
            "T5.4: Backspace reset clears cover block counters, demo state and restores all units");
    }

    static IEnumerator Visual()
    {
        var type = typeof(Editor).Assembly.GetType("UnityEditor.GameView");
        var game = EditorWindow.GetWindow(type);
        game.position = new Rect(50, 50, 1280, 850);
        game.Show();
        game.Focus();

        c.ResetRange();
        c.enabled = false;
        mission.SimulationEnabled = false;
        Time.timeScale = 0f;
        c.view.transform.position = new Vector3(0, 125, -100);
        c.view.transform.LookAt(new Vector3(0, 0, 20));
        for (int i = 0; i < 10; i++) yield return null;
        float bottom = Mathf.Clamp(OutpostMission.HudHeight * Mathf.Max(1f, Screen.height / 900f) / Mathf.Max(1f, Screen.height), 0f, 0.5f);
        c.view.rect = new Rect(0f, bottom, 1f, 1f - bottom);

        // 1. Initial Mission Overview
        ScreenCapture.CaptureScreenshot(Output + "stage6c-initial.png");
        for (int i = 0; i < 8; i++) yield return null;

        // 2. Step 1 of C Cover Demo (Cover blocking LoS & shells)
        Time.timeScale = 1f;
        mission.TriggerCoverDemo();
        float waitImpact = Time.time + 0.45f;
        while (Time.time < waitImpact) yield return null;
        Time.timeScale = 0f;
        c.view.rect = new Rect(0f, bottom, 1f, 1f - bottom);
        for (int i = 0; i < 6; i++) yield return null;
        ScreenCapture.CaptureScreenshot(Output + "stage6c-cover-blocked.png");
        for (int i = 0; i < 8; i++) yield return null;

        // 3. Step 2 of C Cover Demo (Emerge from cover -> immediate lock-on & fire)
        Time.timeScale = 1f;
        mission.TriggerCoverDemo();
        float waitFire = Time.time + 0.90f;
        while (Time.time < waitFire) yield return null;
        Time.timeScale = 0f;
        c.view.rect = new Rect(0f, bottom, 1f, 1f - bottom);
        for (int i = 0; i < 6; i++) yield return null;
        ScreenCapture.CaptureScreenshot(Output + "stage6c-emerge-lock.png");
        for (int i = 0; i < 8; i++) yield return null;

        // 4. Clean Reset
        c.ResetRange();
        c.enabled = false;
        mission.SimulationEnabled = false;
        c.view.rect = new Rect(0f, bottom, 1f, 1f - bottom);
        for (int i = 0; i < 8; i++) yield return null;
        ScreenCapture.CaptureScreenshot(Output + "stage6c-restart.png");
        for (int i = 0; i < 12; i++) yield return null;

        Check(c.navSystem.GetTotalShellsBlocked() == 0 && c.tanks.Count == 3, "visual reset leaves clean state");
        Debug.Log($"[STAGE6C VISUAL] Game view {Screen.width}x{Screen.height}, camera pixelRect={c.view.pixelRect}");
    }

    static void Finish(string result)
    {
        if (ending) return;
        if (started)
        {
            if (keyboard != null && keyboard.added) InputSystem.RemoveDevice(keyboard);
            if (mouse != null && mouse.added) InputSystem.RemoveDevice(mouse);
            if (priorKeyboard != null && priorKeyboard.added) priorKeyboard.MakeCurrent();
            if (priorMouse != null && priorMouse.added) priorMouse.MakeCurrent();
            InputSystem.settings.editorInputBehaviorInPlayMode = oldInput;
            InputSystem.settings.backgroundBehavior = oldBackground;
            Time.timeScale = oldScale;
            if (c) { c.ResetRange(); c.enabled = true; }
            if (mission) { mission.ReinforcementsEnabled = true; mission.SimulationEnabled = true; }
        }
        Result = result;
        report.Add(result);
        File.WriteAllText(Output + (visual ? "stage6c-visual-result.txt" : "stage6c-play-result.txt"), string.Join("\n", report));
        Debug.Log("[STAGE6C RESULT] " + result);
        ending = true;
        EditorApplication.isPlaying = false;
    }
}
