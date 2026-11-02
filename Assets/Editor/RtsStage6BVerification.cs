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

// Codex / GPT-6 / Desktop, 2026-10-24. Explicit, temporary Play Mode verification only.
[NoAutoStaticsCleanup]
public static class RtsStage6BVerification
{
    static readonly string Output = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", "Logs")) + "/";
    static readonly List<string> report = new List<string>();
    static RtsCommander c;
    static OutpostMission mission;
    static IEnumerator routine;
    static bool started, ending, priorOptionsEnabled;
    static bool legacy5, visual;
    static EnterPlayModeOptions priorOptions;
    static double watchdog;
    static int lastFrame;
    static float oldScale;
    static Keyboard keyboard, priorKeyboard;
    static Mouse mouse, priorMouse;
    static InputSettings.EditorInputBehaviorInPlayMode oldInput;
    static InputSettings.BackgroundBehavior oldBackground;
    public static string Result = "NOT RUN";

    public static void BatchLegacy5() { legacy5 = true; BatchPlay(); }
    public static void BatchVisual() { visual = true; BatchPlay(); }

    [MenuItem("DWD/Stage 6B/Prepare Retreat Check (Play Mode)")]
    public static void PrepareRetreatCheck()
    {
        if (!EditorApplication.isPlaying) throw new Exception("Enter Play Mode first");
        var commander = Object.FindFirstObjectByType<RtsCommander>();
        if (!commander || !commander.Mission) throw new Exception("SampleScene is not ready");
        commander.ResetRange();
        foreach (var enemy in commander.Enemies) enemy.Brain.enabled = false;
        foreach (var tank in commander.tanks) tank.CommandStop();
        var wounded = commander.tanks[0];
        wounded.transform.position = new Vector3(45, wounded.transform.position.y, 30);
        wounded.transform.rotation = Quaternion.Euler(0, -90, 0);
        wounded.ReceiveHit(wounded.maxHealth * 0.8f, null);
        commander.ClearSelection(); commander.selectedTanks.Add(wounded); wounded.SetSelected(true);
        Physics.SyncTransforms();
        Debug.Log("[STAGE6B PRACTICE] selected tank at 20% HP. Press H, observe reverse then rearward movement; Backspace restores the normal match.");
    }

    [MenuItem("DWD/Verify Stage 6B (Play Mode)")]
    public static void BatchPlay()
    {
        if (EditorApplication.isPlaying) throw new Exception("Start outside Play Mode");
        EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
        priorOptionsEnabled = EditorSettings.enterPlayModeOptionsEnabled;
        priorOptions = EditorSettings.enterPlayModeOptions;
        EditorSettings.enterPlayModeOptionsEnabled = true;
        EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
        started = ending = false; lastFrame = -1; report.Clear(); Result = "RUNNING";
        watchdog = EditorApplication.timeSinceStartup + 240;
        EditorApplication.update += Tick;
        EditorApplication.isPlaying = true;
    }

    static void Check(bool ok, string label)
    {
        report.Add((ok ? "PASS " : "FAIL ") + label);
        Debug.Log("[STAGE6B] " + report[report.Count - 1]);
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
                mission = c.Mission; started = true; oldScale = Time.timeScale;
                if (legacy5) { RtsStage5Verification.Begin(); return; }
                priorKeyboard = Keyboard.current; priorMouse = Mouse.current;
                oldInput = InputSystem.settings.editorInputBehaviorInPlayMode;
                oldBackground = InputSystem.settings.backgroundBehavior;
                InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
                InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
                keyboard = InputSystem.AddDevice<Keyboard>("Stage6BKeyboard");
                mouse = InputSystem.AddDevice<Mouse>("Stage6BMouse");
                keyboard.MakeCurrent(); mouse.MakeCurrent();
                Time.timeScale = 3f; routine = visual ? Visual() : Run();
            }
            if (legacy5)
            {
                if (RtsStage5Verification.Result == "RUNNING") return;
                Finish(RtsStage5Verification.Result); return;
            }
            if (!routine.MoveNext()) Finish(visual ? "PASS Stage 6B runtime visual captures" : "PASS Stage 6B rules, input, physical retreat, reserve combat and complete action");
        }
        catch (Exception ex) { Finish("FAIL " + ex); }
    }

    static void Freeze()
    {
        c.ResetRange(); mission.SimulationEnabled = false; mission.ReinforcementsEnabled = true;
        foreach (var t in c.tanks) t.enabled = false;
        foreach (var e in c.Enemies) e.Brain.enabled = false;
    }

    static void Rules()
    {
        Freeze();
        mission.Step(17.99f);
        Check(c.tanks.Count == 3 && mission.FriendlyWaves == 0, "friendly wave does not arrive early");
        mission.Step(0.02f);
        Check(c.tanks.Count == 4 && mission.FriendlyWaves == 1, "friendly wave arrives at 18s");
        var friendly = c.tanks[3];
        Check(friendly.health == friendly.maxHealth && friendly.gun && friendly.turret && friendly.IsAttackMoving && friendly.HasMoveOrder, "healthy real reserve has parts and a battle order");
        mission.Step(9.98f);
        Check(c.Enemies.Length == 3, "hostile wave does not arrive early");
        mission.Step(0.02f);
        Check(c.Enemies.Length == 4 && mission.HostileWaves == 1 && c.Enemies[3].Brain.huntEnabled, "hostile wave arrives at 28s with active AI");
        mission.radarData.ownerTeam = "FRIENDLY";
        mission.Step(10f);
        Check(mission.FriendlyWaves == 2 && c.tanks.Count == 5 && c.tanks[4].radarBoost, "radar accelerates second wave to 38s and is inherited");
        mission.outpostData.ownerTeam = "HOSTILE";
        mission.Step(17f);
        Check(mission.HostileWaves == 2 && c.Enemies.Length == 5, "hostile supply accelerates second wave to 55s");
        mission.Step(1f);
        Check(c.ReserveCount == 4 && c.tanks.Count == 5 && c.Enemies.Length == 5, "two-wave cap prevents unlimited reinforcements");
        c.selectedTanks.Add(friendly); c.controlGroups[1] = new List<TankController> { friendly };
        c.ResetRange();
        Check(c.ReserveCount == 0 && c.tanks.Count == 3 && c.Enemies.Length == 3 && c.controlGroups.Count == 0 && c.selectedTanks.Count == 0, "restart clears reserves, rosters, selection and groups");
        Check(mission.Elapsed == 0 && mission.FriendlyWaves == 0 && mission.HostileWaves == 0, "restart resets wave clock and counts");
        Freeze(); mission.Step(38f); mission.Step(0f);
        Check(mission.FriendlyWaves == 1 && mission.HostileWaves == 1, "without point ownership second waves wait");
        mission.Step(10f); Check(mission.FriendlyWaves == 2 && mission.HostileWaves == 1, "default friendly second wave is 48s");
        mission.Step(17f); Check(mission.HostileWaves == 2, "default enemy second wave is 65s");
        Freeze(); c.tanks[0].ReceiveHit(1000f, null); mission.Step(18f);
        Check(c.tanks[3].health == c.tanks[3].maxHealth && !c.tanks[3].Destroyed, "healthy template remains valid after original tank is wrecked");
        Freeze(); mission.ReinforcementsEnabled = false; mission.Step(100f);
        Check(c.ReserveCount == 0, "disabled reinforcement clock does not spawn actors");
        Freeze(); foreach (var t in c.tanks) t.ReceiveHit(1000f, null); mission.Step(0.01f); mission.Step(100f);
        Check(mission.IsTerminal && mission.State == OutpostMission.Phase.Defeat && c.ReserveCount == 0, "terminal mission cannot spawn reserves");
        Freeze();
    }

    static IEnumerator Run()
    {
        Rules();
        var unit = c.tanks[0];
        foreach (var t in c.tanks) t.transform.position = new Vector3(-130f, t.transform.position.y, -50f + c.tanks.IndexOf(t) * 25f);
        unit.transform.position = new Vector3(45f, unit.transform.position.y, 30f);
        unit.transform.rotation = Quaternion.Euler(0, -90, 0);
        Vector3 rear = new Vector3(45f, unit.transform.position.y, -32f);
        Check(!unit.CommandRetreat(rear), "healthy tank rejects retreat");
        unit.health = unit.maxHealth * 0.25f;
        Check(!unit.CommandRetreat(rear), "exactly 25 percent does not qualify");
        unit.health -= 1f;
        c.selectedTanks.Add(unit); unit.SetSelected(true);
        InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.H));
        yield return null; yield return null;
        Check(unit.IsRetreating && unit.IsHoldingFire && !unit.AttackTarget, "real H input retreats selected wounded unit and disengages");
        InputSystem.QueueStateEvent(keyboard, new KeyboardState());
        Vector3 start = unit.transform.position, forward = unit.transform.right;
        unit.enabled = true;
        float until = Time.time + 0.7f;
        while (Time.time < until) yield return null;
        Check(unit.transform.position.z < start.z - 2f && unit.speed < 0f, "wounded unit physically reverses away from the front");
        Check(Vector3.Dot(forward, unit.transform.right) > 0.99f, "reverse preserves frontal armor orientation");
        until = Time.time + 18f;
        while (unit.IsRetreating && Time.time < until) yield return null;
        Check(!unit.IsRetreating && !unit.HasMoveOrder && unit.transform.position.z < -25f, "retreat reaches rear using ordinary path and collision drive");
        Check(unit.health > 0f && unit.IsHoldingFire && unit.ShotsFired == 0, "retreat does not heal or fire");
        unit.CommandRetreat(rear); unit.CommandMove(new Vector3(45, unit.transform.position.y, 0));
        Check(!unit.IsRetreating && !unit.IsHoldingFire, "new move cancels retreat");
        unit.CommandRetreat(rear); unit.CommandStop();
        Check(!unit.IsRetreating && unit.IsHoldingFire, "stop cancels retreat");
        unit.transform.position = new Vector3(45, unit.transform.position.y, 30);
        unit.transform.rotation = Quaternion.Euler(0, 90, 0);
        unit.CommandRetreat(rear);
        Check(unit.HasMoveOrder, "rear-facing hull drives to safety instead of reversing into enemies");

        unit.transform.position = new Vector3(45, unit.transform.position.y, 30);
        unit.transform.rotation = Quaternion.Euler(0, -90, 0);
        var blocker = GameObject.CreatePrimitive(PrimitiveType.Cube);
        blocker.name = "ObstacleStage6BReverse";
        blocker.transform.position = new Vector3(45, 3, 16);
        blocker.transform.localScale = new Vector3(20, 6, 6);
        c.navSystem.AddStaticObstacle(blocker.name, new Rect(35, 13, 20, 6));
        Physics.SyncTransforms(); unit.CommandRetreat(rear);
        until = Time.time + 0.75f; while (Time.time < until) yield return null;
        var bodyBox = unit.GetComponent<BoxCollider>();
        bool penetrating = Physics.ComputePenetration(bodyBox, unit.transform.position, unit.transform.rotation,
            blocker.GetComponent<BoxCollider>(), blocker.transform.position, blocker.transform.rotation, out Vector3 penetrationDirection, out float penetrationDistance);
        Check(!penetrating && unit.transform.position.z > 19f, "reverse respects a real solid blocker without penetration");
        c.navSystem.RemoveStaticObstacle(blocker.name); blocker.SetActive(false); Object.Destroy(blocker);
        until = Time.time + 18f; while (unit.IsRetreating && Time.time < until) yield return null;
        Check(!unit.IsRetreating && unit.transform.position.z < -25f, "retreat resumes after reverse obstruction clears");

        // Live reserve shells, with unrelated actors kept away from the firing lane.
        Freeze(); mission.Step(28f);
        var reserve = c.tanks[3]; var hostile = c.Enemies[3];
        foreach (var t in c.tanks) if (t != reserve) t.gameObject.SetActive(false);
        foreach (var e in c.Enemies) if (e != hostile) e.gameObject.SetActive(false);
        reserve.transform.position = new Vector3(45, reserve.transform.position.y, 12);
        hostile.transform.position = new Vector3(45, 0, 45);
        hostile.Brain.Initialize(); Physics.SyncTransforms(); reserve.CommandAttack(hostile);
        until = Time.time + 22f;
        while (!hostile.Destroyed && !reserve.Destroyed && Time.time < until) yield return null;
        Check(hostile.Destroyed && reserve.ShotsFired >= 3 && hostile.Brain.ShotsFired > 0 && reserve.health < reserve.maxHealth, "both reserve sides exchange physical shells and damage");
        Check(reserve.LastShotHadLineOfSight && hostile.Brain.LastShotClear, "reserve shells obey line of sight");

        c.ResetRange(); mission.SimulationEnabled = true; c.enabled = true;
        foreach (var t in c.tanks) { c.selectedTanks.Add(t); t.SetSelected(true); }
        c.IssueFormationMove(OutpostMission.RadarPoint, true);
        bool radar = false; until = Time.time + 180f;
        while (!mission.IsTerminal && Time.time < until)
        {
            if (!radar && mission.radarBoostActive)
            {
                radar = true; c.ClearSelection();
                foreach (var t in c.tanks) if (!t.Destroyed) { c.selectedTanks.Add(t); t.SetSelected(true); }
                c.IssueFormationMove(OutpostMission.OutpostPoint, true);
            }
            yield return null;
        }
        Check(mission.FriendlyWaves > 0 && mission.HostileWaves > 0, "normal full action includes both sides' scheduled reinforcements");
        Check(mission.State == OutpostMission.Phase.Victory, "normal spawn-to-victory action completes with waves enabled");
        PrepareRetreatCheck();
        Check(c.selectedTanks.Count == 1 && Mathf.Approximately(c.selectedTanks[0].health, c.selectedTanks[0].maxHealth * 0.2f), "explicit review menu prepares one selected tank at 20 percent HP");
        c.ResetRange();
        Check(c.tanks.Count == 3 && c.Enemies.Length == 3 && c.ReserveCount == 0 && !c.tanks[0].IsRetreating, "final reset restores ordinary three-versus-three game");
        Check(c.Enemies[0].Brain.enabled && c.tanks[0].health == c.tanks[0].maxHealth, "restart exits retreat review setup and restores health and enemy AI");
    }

    static void Finish(string result)
    {
        if (ending) return;
        if (started && !legacy5)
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
        Result = result; report.Add(result);
        File.WriteAllText(Output + (legacy5 ? "stage6b-stage5-result.txt" : visual ? "stage6b-visual-result.txt" : "stage6b-play-result.txt"), string.Join("\n", report));
        Debug.Log("[STAGE6B RESULT] " + result);
        ending = true; EditorApplication.isPlaying = false;
    }

    static IEnumerator Visual()
    {
        var type = typeof(Editor).Assembly.GetType("UnityEditor.GameView");
        var game = EditorWindow.GetWindow(type); game.position = new Rect(50, 50, 1280, 850); game.Show(); game.Focus();
        c.ResetRange(); c.enabled = false; mission.SimulationEnabled = false; Time.timeScale = 0f;
        c.view.transform.position = new Vector3(0, 125, -100); c.view.transform.LookAt(new Vector3(0, 0, 20));
        for (int i = 0; i < 10; i++) yield return null;
        // Game-view resize settles asynchronously; the commander is frozen in this visual fixture.
        float bottom = Mathf.Clamp(OutpostMission.HudHeight * Mathf.Max(1f, Screen.height / 900f) / Mathf.Max(1f, Screen.height), 0f, 0.5f);
        c.view.rect = new Rect(0f, bottom, 1f, 1f - bottom);
        ScreenCapture.CaptureScreenshot(Output + "stage6b-initial.png");
        for (int i = 0; i < 8; i++) yield return null;
        mission.Step(18f);
        var reserve = c.tanks[3]; c.selectedTanks.Add(reserve); reserve.SetSelected(true);
        for (int i = 0; i < 8; i++) yield return null;
        ScreenCapture.CaptureScreenshot(Output + "stage6b-wave.png");
        for (int i = 0; i < 8; i++) yield return null;
        var unit = c.tanks[0]; c.ClearSelection(); c.selectedTanks.Add(unit); unit.SetSelected(true);
        unit.ReceiveHit(unit.maxHealth * 0.8f, null);
        unit.transform.rotation = Quaternion.Euler(0, -90, 0); mission.RetreatSelected();
        foreach (var t in c.tanks) t.enabled = t == unit;
        foreach (var e in c.Enemies) e.Brain.enabled = false;
        Time.timeScale = 1f;
        float until = Time.time + 0.65f; while (Time.time < until) yield return null;
        Time.timeScale = 0f;
        ScreenCapture.CaptureScreenshot(Output + "stage6b-retreat.png");
        for (int i = 0; i < 8; i++) yield return null;
        c.ResetRange(); c.enabled = false; mission.SimulationEnabled = false;
        for (int i = 0; i < 8; i++) yield return null;
        ScreenCapture.CaptureScreenshot(Output + "stage6b-restart.png");
        for (int i = 0; i < 12; i++) yield return null;
        Check(c.ReserveCount == 0 && c.tanks.Count == 3, "visual reset leaves no reserve actors");
        Debug.Log($"[STAGE6B VISUAL] Game view {Screen.width}x{Screen.height}, camera pixelRect={c.view.pixelRect}");
    }
}
