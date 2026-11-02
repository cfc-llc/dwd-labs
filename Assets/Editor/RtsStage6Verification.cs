using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;
using Unity.Scripting.LifecycleManagement;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

// Explicit entry points; no load-time hooks. Real Play Mode Update/Shell tests.
[NoAutoStaticsCleanup]
public static class RtsStage6Verification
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
    static int batchSuite;
    static EnterPlayModeOptions priorPlayOptions;
    static double batchDeadline;
    static bool reviewReady;
    static int reviewStage, reviewFrame;
    static Mouse selectionMouse;
    static Keyboard selectionKeyboard;
    static Mouse priorSelectionMouse;
    static Keyboard priorSelectionKeyboard;
    static InputSettings.EditorInputBehaviorInPlayMode priorInputBehavior;
    static InputSettings.BackgroundBehavior priorBackgroundBehavior;
    static int selectionPhase, selectionFrame;
    static bool selectionEnding;
    static bool selectionReview, selectionViewReady;
    static int selectionViewFrame;
    static Rect selectionRect;
    static Vector2 selectionClick, selectionCommand;
    static double selectionDeadline;

    // Real Input System events pass through Commander.Update, including the HUD press gate.
    public static void BatchSelection()
    {
        Open();
        priorPlayOptionsEnabled = EditorSettings.enterPlayModeOptionsEnabled;
        priorPlayOptions = EditorSettings.enterPlayModeOptions;
        EditorSettings.enterPlayModeOptionsEnabled = true;
        EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
        priorInputBehavior = InputSystem.settings.editorInputBehaviorInPlayMode;
        priorBackgroundBehavior = InputSystem.settings.backgroundBehavior;
        InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
        InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        selectionPhase = 0; selectionFrame = -1; selectionEnding = false;
        selectionReview = selectionViewReady = false;
        selectionDeadline = EditorApplication.timeSinceStartup + 120;
        report.Clear(); Result = "RUNNING";
        EditorApplication.update += SelectionTick;
        EditorApplication.isPlaying = true;
    }
    public static void PlaySelectionForReview()
    {
        BatchSelection(); selectionReview = true;
    }
    static void QueueSelectionMouse(Vector2 point, ushort buttons = 0)
    {
        InputSystem.QueueStateEvent(selectionMouse, new MouseState { position = point, buttons = buttons });
    }
    static void SelectionTick()
    {
        try
        {
            if (selectionEnding)
            {
                if (!selectionReview && EditorApplication.isPlaying) return;
                if (selectionMouse != null && selectionMouse.added) InputSystem.RemoveDevice(selectionMouse);
                if (selectionKeyboard != null && selectionKeyboard.added) InputSystem.RemoveDevice(selectionKeyboard);
                if (priorSelectionMouse != null && priorSelectionMouse.added) priorSelectionMouse.MakeCurrent();
                if (priorSelectionKeyboard != null && priorSelectionKeyboard.added) priorSelectionKeyboard.MakeCurrent();
                InputSystem.settings.editorInputBehaviorInPlayMode = priorInputBehavior;
                InputSystem.settings.backgroundBehavior = priorBackgroundBehavior;
                EditorSettings.enterPlayModeOptionsEnabled = priorPlayOptionsEnabled;
                EditorSettings.enterPlayModeOptions = priorPlayOptions;
                EditorApplication.update -= SelectionTick;
                Check((priorSelectionMouse == null || Mouse.current == priorSelectionMouse) &&
                    (priorSelectionKeyboard == null || Keyboard.current == priorSelectionKeyboard),
                    "test devices removed and original mouse/keyboard restored for human input");
                File.WriteAllText(Output + "stage6-selection-result.txt", string.Join("\n", report) + "\n" + Result);
                if (selectionReview)
                {
                    c.ResetRange(); mission.SimulationEnabled = true;
                    Debug.Log("[SELECTION] input verification restored normal Play for J");
                }
                else EditorApplication.Exit(Result.StartsWith("PASS") ? 0 : 1);
                return;
            }
            if (EditorApplication.timeSinceStartup > selectionDeadline) throw new Exception("selection input timeout");
            if (!EditorApplication.isPlaying || selectionFrame == Time.frameCount) return;
            selectionFrame = Time.frameCount;
            c = Object.FindFirstObjectByType<RtsCommander>();
            if (!c || !c.Mission || c.Enemies == null || Time.frameCount < 3) return;
            mission = c.Mission;
            if (selectionPhase == 0)
            {
                if (selectionReview && !selectionViewReady)
                {
                    var type = typeof(Editor).Assembly.GetType("UnityEditor.GameView");
                    var game = EditorWindow.GetWindow(type); game.Show(); game.maximized = true; game.Focus();
                    selectionViewReady = true; selectionViewFrame = Time.frameCount; return;
                }
                if (selectionReview && Time.frameCount - selectionViewFrame < 5) return;
                c.ResetRange(); mission.SimulationEnabled = false;
                foreach (var t in c.tanks) t.enabled = false;
                foreach (var e in c.Enemies) e.Brain.enabled = false;
                priorSelectionMouse = Mouse.current; priorSelectionKeyboard = Keyboard.current;
                selectionMouse = InputSystem.AddDevice<Mouse>("SelectionVerificationMouse");
                selectionKeyboard = InputSystem.AddDevice<Keyboard>("SelectionVerificationKeyboard");
                Vector2 min = Vector2.positiveInfinity, max = Vector2.negativeInfinity;
                foreach (var t in c.tanks)
                {
                    Vector3 p = c.view.WorldToScreenPoint(t.AimPoint);
                    Check(p.z > 0 && !mission.IsOverHud(p), $"{t.name} visible body centre is clear of default HUD; screen={Screen.width}x{Screen.height}, point={p}");
                    min = Vector2.Min(min, p); max = Vector2.Max(max, p);
                }
                selectionRect = Rect.MinMaxRect(min.x - 0.5f, min.y - 0.5f, max.x + 0.5f, max.y + 0.5f);
                bool oldPivotMisses = true;
                foreach (var t in c.tanks) oldPivotMisses &= !selectionRect.Contains(c.view.WorldToScreenPoint(t.transform.position));
                Check(oldPivotMisses, "reproduction rectangle surrounds visible bodies and excludes all three imported pivots");
                selectionClick = c.view.WorldToScreenPoint(c.tanks[1].AimPoint);
                selectionCommand = c.view.WorldToScreenPoint(new Vector3(0, 0, 20));
                Physics.SyncTransforms();
            }
            else if (selectionPhase == 1) QueueSelectionMouse(selectionRect.min, 1);
            else if (selectionPhase == 2) QueueSelectionMouse(selectionRect.max, 1);
            else if (selectionPhase == 3) QueueSelectionMouse(selectionRect.max);
            else if (selectionPhase == 4)
            {
                Check(c.selectedTanks.Count == 3 && c.tanks.TrueForAll(t => t.isSelected), "actual mouse drag selects all three visible bodies and enables selection rings");
                bool visibleRings = true;
                foreach (var t in c.tanks)
                {
                    bool hasRing = false;
                    foreach (var line in t.GetComponentsInChildren<LineRenderer>())
                        if (line.name == "SelectionRing" && line.enabled && line.transform.position.y > 0.1f) hasRing = true;
                    visibleRings &= hasRing;
                }
                Check(visibleRings, "all three enabled selection rings sit above the ground after fitting");
                QueueSelectionMouse(selectionCommand, 2);
            }
            else if (selectionPhase == 5) QueueSelectionMouse(selectionCommand);
            else if (selectionPhase == 6)
            {
                Check(c.tanks.TrueForAll(t => t.HasMoveOrder) && Vector3.Distance(c.tanks[0].MoveDestination, c.tanks[1].MoveDestination) > 10,
                    "actual right click assigns movement orders and separate formation slots to the boxed squad");
                foreach (var t in c.tanks) t.CommandStop();
                QueueSelectionMouse(selectionClick, 1);
            }
            else if (selectionPhase == 7) QueueSelectionMouse(selectionClick);
            else if (selectionPhase == 8)
            {
                Check(c.selectedTanks.Count == 1 && c.selectedTanks[0] == c.tanks[1], "actual left click still ray-selects one scaled tank");
                QueueSelectionMouse(selectionRect.max, 1);
            }
            else if (selectionPhase == 9) QueueSelectionMouse(selectionRect.min, 1);
            else if (selectionPhase == 10) QueueSelectionMouse(selectionRect.min);
            else if (selectionPhase == 11)
            {
                Check(c.selectedTanks.Count == 3, "reverse-direction mouse drag selects the same squad");
                QueueSelectionMouse(selectionClick, 1);
            }
            else if (selectionPhase == 12) QueueSelectionMouse(selectionClick);
            else if (selectionPhase == 13)
            {
                InputSystem.QueueStateEvent(selectionKeyboard, new KeyboardState(Key.LeftShift));
                QueueSelectionMouse(c.view.WorldToScreenPoint(c.tanks[0].AimPoint), 1);
            }
            else if (selectionPhase == 14) QueueSelectionMouse(c.view.WorldToScreenPoint(c.tanks[0].AimPoint));
            else if (selectionPhase == 15)
            {
                Check(c.selectedTanks.Count == 2, "actual Shift click adds a second tank");
                InputSystem.QueueStateEvent(selectionKeyboard, new KeyboardState());
                c.ClearSelection(); QueueSelectionMouse(new Vector2(Screen.width / 2, 40), 1);
            }
            else if (selectionPhase == 16) QueueSelectionMouse(selectionRect.max, 1);
            else if (selectionPhase == 17) QueueSelectionMouse(selectionRect.max);
            else if (selectionPhase == 18)
            {
                Check(c.selectedTanks.Count == 0, "drag beginning on the HUD does not select world units");
                c.tanks[0].ReceiveHit(1000, null);
                c.SelectScreenRect(selectionRect);
                Check(c.selectedTanks.Count == 2 && !c.tanks[0].isSelected, "box selection excludes wrecks");
                c.ResetRange();
                c.SelectScreenRect(selectionRect);
                Check(c.selectedTanks.Count == 3, "restart restores selection of all three tanks");
                Debug.Log($"[SELECTION VIEW] camera pixels={c.view.pixelRect}, normalized viewport={c.view.rect}");
                Result = "PASS actual mouse drag, reverse drag, single/Shift click, squad command, HUD exclusion and restart";
                Debug.Log("[SELECTION RESULT] " + Result);
                if (selectionReview) ScreenCapture.CaptureScreenshot(Output + "stage6-selection-fixed.png");
                else { selectionEnding = true; EditorApplication.isPlaying = false; }
            }
            else if (selectionPhase == 23 && selectionReview) { selectionEnding = true; }
            selectionPhase++;
        }
        catch (Exception ex)
        {
            Result = "FAIL selection phase " + selectionPhase + ": " + ex;
            Debug.LogError(Result); selectionEnding = true; EditorApplication.isPlaying = false;
        }
    }
    public static void PlayForReview()
    {
        Open();
        priorPlayOptionsEnabled = EditorSettings.enterPlayModeOptionsEnabled;
        priorPlayOptions = EditorSettings.enterPlayModeOptions;
        EditorSettings.enterPlayModeOptionsEnabled = true;
        EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
        reviewReady = false; reviewStage = 0;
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
            var game = EditorWindow.GetWindow(type); game.Show(); game.maximized = true; game.Focus();
            mission.SetGameplayEnabled(true); c.ResetRange();
            mission.enabled = true; mission.SimulationEnabled = false;
            foreach (var t in c.tanks) t.enabled = false;
            foreach (var e in c.Enemies) e.Brain.enabled = false;
            reviewReady = true; reviewFrame = Time.frameCount; return;
        }
        if (Time.frameCount - reviewFrame < 5) return;
        reviewFrame = Time.frameCount;
        if (reviewStage == 0)
        {
            ScreenCapture.CaptureScreenshot(Output + "stage6-initial.png");
            reviewStage = 6; return;
        }
        if (reviewStage == 6)
        {
            c.tanks[0].transform.position = OutpostMission.Point;
            foreach (var e in c.Enemies) e.transform.position = new Vector3(130, 0, 130);
            mission.Step(3); reviewStage = 10; return;
        }
        // Separate setup and screenshot frames: CaptureScreenshot is asynchronous.
        if (reviewStage == 10)
        { ScreenCapture.CaptureScreenshot(Output + "stage6-capturing.png"); reviewStage = 11; return; }
        if (reviewStage == 11)
        { c.Enemies[0].transform.position = OutpostMission.Point + Vector3.right * 8; mission.Step(1); reviewStage = 12; return; }
        if (reviewStage == 12)
        { ScreenCapture.CaptureScreenshot(Output + "stage6-contested.png"); reviewStage = 13; return; }
        if (reviewStage == 13)
        { c.Enemies[0].transform.position = new Vector3(130, 0, 130); mission.Step(5); reviewStage = 14; return; }
        if (reviewStage == 14)
        { ScreenCapture.CaptureScreenshot(Output + "stage6-victory.png"); reviewStage = 15; return; }
        if (reviewStage == 15)
        { c.ResetRange(); foreach (var t in c.tanks) t.ReceiveHit(1000, null); mission.Step(0.1f); reviewStage = 16; return; }
        if (reviewStage == 16)
        { ScreenCapture.CaptureScreenshot(Output + "stage6-defeat.png"); reviewStage = 17; return; }
        if (reviewStage == 17)
        { c.ResetRange(); foreach (var t in c.tanks) t.enabled = false; foreach (var e in c.Enemies) e.Brain.enabled = false; reviewStage = 18; return; }
        if (reviewStage == 18)
        { ScreenCapture.CaptureScreenshot(Output + "stage6-restart.png"); reviewStage = 19; return; }
        c.ResetRange(); mission.enabled = true; mission.SimulationEnabled = true;
        EditorSettings.enterPlayModeOptionsEnabled = priorPlayOptionsEnabled;
        EditorSettings.enterPlayModeOptions = priorPlayOptions;
        EditorApplication.update -= ReviewTick;
        Debug.Log("[STAGE6] visual review captured, normal Play ready for J");
    }
    public static void BatchPlay()
    {
        Open();
        priorPlayOptionsEnabled = EditorSettings.enterPlayModeOptionsEnabled;
        priorPlayOptions = EditorSettings.enterPlayModeOptions;
        // Temporary test-session setting, restored before exiting. No startup hook is installed.
        EditorSettings.enterPlayModeOptionsEnabled = true;
        EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
        batchStarted = batchEnding = false; batchSuite = 5;
        batchDeadline = EditorApplication.timeSinceStartup + 480;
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
                EditorApplication.Exit(Result.StartsWith("PASS") ? 0 : 1); return;
            }
            if (!EditorApplication.isPlaying) return;
            var commander = Object.FindFirstObjectByType<RtsCommander>();
            if (!commander || commander.Enemies == null || commander.Enemies.Length != 3 || Time.frameCount < 3) return;
            if (!batchStarted)
            { batchStarted = true; RtsStage5Verification.Begin(); return; }
            if (batchSuite == 5 && RtsStage5Verification.Result != "RUNNING")
            {
                if (!RtsStage5Verification.Result.StartsWith("PASS")) throw new Exception(RtsStage5Verification.Result);
                batchSuite = 6; Begin(); return;
            }
            if (batchSuite == 6 && Result != "RUNNING")
            { batchEnding = true; EditorApplication.isPlaying = false; }
        }
        catch (Exception ex)
        {
            Result = "FAIL batch: " + ex;
            File.WriteAllText(Output + "stage6-batch-result.txt", Result);
            Debug.LogError(Result); batchEnding = true; EditorApplication.isPlaying = false;
        }
    }
    public static void Open()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
        EditorApplication.ExecuteMenuItem("Window/Pipeline/Start Server");
        Debug.Log("[STAGE6] explicit editor entry ready");
    }

    [MenuItem("DWD/Verify Stage 6 Regression (Edit Mode)")]
    public static void Regression()
    {
        if (EditorApplication.isPlaying) throw new Exception("Run regression outside Play Mode");
        EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
        RtsStage5Verification.Regression();
        File.WriteAllText(Output + "stage6-regression-result.txt", "PASS existing stages 1-4B regression");
    }
    static void Check(bool condition, string message)
    {
        string line = (condition ? "PASS " : "FAIL ") + message;
        report.Add(line); Debug.Log("[STAGE6] " + line);
        if (!condition) throw new Exception(message);
    }
    [MenuItem("DWD/Verify Stage 6 (Play Mode)")]
    public static void Begin()
    {
        if (!EditorApplication.isPlaying) throw new Exception("Enter Play Mode first");
        if (Result == "RUNNING") throw new Exception("Already running");
        c = Object.FindFirstObjectByType<RtsCommander>();
        if (!c || !c.Mission) throw new Exception("Scene not ready");
        mission = c.Mission; report.Clear(); oldScale = Time.timeScale;
        mission.ReinforcementsEnabled = false; // Legacy rules/routes have dedicated fixtures; stage 6B tests waves.
        mission.SetGameplayEnabled(true);
        Result = "RUNNING"; lastFrame = -1; scenario = 0;
        try
        {
            Rules(); Sizes(); Hulls(); MarchTurrets();
            mission.enabled = true;
            Time.timeScale = 3f;
            StartAction();
            EditorApplication.update += Step;
        }
        catch (Exception ex) { Finish("FAIL " + ex); }
    }
    static void FreezeFixture()
    {
        c.ResetRange(); mission.enabled = false;
        foreach (var t in c.tanks) { t.enabled = false; t.transform.position = new Vector3(130, 0, -80 + c.tanks.IndexOf(t) * 20); }
        foreach (var e in c.Enemies) { e.Brain.enabled = false; e.transform.position = new Vector3(-130, 0, -80 + Array.IndexOf(c.Enemies, e) * 20); }
        Physics.SyncTransforms(); Shell.ClearRangeEffects();
    }
    static void Rules()
    {
        Check(c.tanks.Count == 3 && c.Enemies.Length == 3, "actual scene has all six imported tanks");
        FreezeFixture();
        Check(!c.Targets[0].gameObject.activeSelf, "training targets hidden from playable action");
        mission.Step(1); Check(mission.Progress == 0 && mission.State == OutpostMission.Phase.Active, "empty point does not capture");
        c.tanks[0].transform.position = OutpostMission.Point;
        mission.Step(3); Check(mission.Progress == 3 && mission.State == OutpostMission.Phase.Capturing, "one living tank starts timed capture");
        c.Enemies[0].transform.position = OutpostMission.Point + Vector3.right * 8;
        mission.Step(4); Check(mission.Progress == 3 && mission.State == OutpostMission.Phase.Contested, "contested capture pauses");
        c.tanks[0].transform.position = Vector3.zero;
        c.Enemies[0].transform.position = new Vector3(-130, 0, -80);
        mission.Step(2); Check(Mathf.Approximately(mission.Progress, 1.5f), "empty neutral point decays at stage 6A rate 0.75/s");
        c.tanks[0].transform.position = OutpostMission.Point;
        c.Enemies[0].transform.position = OutpostMission.Point + Vector3.right * 8;
        c.Enemies[0].ReceiveHit(1000, null);
        mission.Step(7); Check(mission.outpostData.ownerTeam == "FRIENDLY" && !mission.IsTerminal, "wreck does not contest; stage 6A capture starts ticket bleed");
        mission.Step(20); Check(mission.State == OutpostMission.Phase.Victory, "holding point depletes enemy tickets");
        Check(!c.tanks[0].enabled && !c.Enemies[1].Brain.enabled, "terminal outcome freezes combat");
        c.ClearSelection(); c.selectedTanks.Add(c.tanks[0]);
        Vector3 oldGoal = c.tanks[0].MoveDestination;
        c.IssueFormationMove(Vector3.one * 60);
        Check(c.tanks[0].MoveDestination == oldGoal, "terminal action rejects movement orders");
        mission.Step(30); Check(mission.State == OutpostMission.Phase.Victory, "terminal outcome remains latched");
        c.navSystem.SetRoadblockMode(1); c.controlGroups[1] = new List<TankController>(c.tanks);
        c.ResetRange();
        bool healthy = true;
        foreach (var t in c.tanks) healthy &= !t.Destroyed && t.health == t.maxHealth && t.enabled && !t.IsHoldingFire && !t.IsAttackMoving && !t.AttackTarget;
        foreach (var e in c.Enemies) healthy &= !e.Destroyed && e.health == e.maxHealth && e.Brain.enabled && !e.Brain.Target && e.Brain.ShotsFired == 0;
        Check(healthy && mission.State == OutpostMission.Phase.Active && mission.Progress == 0 && mission.Elapsed == 0, "restart restores six tanks, AI and capture state");
        Check(c.controlGroups.Count == 0 && c.selectedTanks.Count == 0 && c.navSystem.roadblockMode == RtsNavSystem.RoadblockState.None, "restart clears groups, selection and roadblocks");
        foreach (var t in c.tanks) t.ReceiveHit(1000, null);
        mission.Step(0.1f); Check(mission.State == OutpostMission.Phase.Defeat, "all friendly tanks destroyed loses the action");
        FreezeFixture();
        c.navSystem.SetRoadblockMode(2);
        c.navSystem.AddStaticObstacle("Stage6WestSeal", new Rect(-43, 52, 22, 20));
        Check(c.navSystem.FindPath(new Vector3(0, 0, 0), OutpostMission.Point).Count == 0, "both routes sealed yields no path instead of a line through walls");
        c.navSystem.RemoveStaticObstacle("Stage6WestSeal");
        c.navSystem.SetRoadblockMode(0);
    }
    static void Sizes()
    {
        c.ResetRange(); Physics.SyncTransforms();
        squadScales.Clear();
        foreach (var tank in c.tanks)
        {
            Bounds bounds = tank.ModelBoundsLocal();
            Vector3 size = Vector3.Scale(bounds.size, tank.transform.lossyScale);
            var box = tank.GetComponent<BoxCollider>();
            Debug.Log($"[SIZE DETAIL] {tank.name} size={size} meshMinY={tank.transform.TransformPoint(bounds.min).y:F4} boxSizeError={Vector3.Distance(box.size, bounds.size):F4} boxCenterError={Vector3.Distance(box.center, bounds.center):F4}");
            Check(Mathf.Abs(Mathf.Max(size.x, size.z) - 12f) < 0.02f &&
                Vector3.Distance(box.size, bounds.size) < 0.001f &&
                Vector3.Distance(box.center, bounds.center) < 0.001f &&
                Mathf.Abs(tank.transform.TransformPoint(bounds.min).y) < 0.15f,
                $"{tank.name} actual mesh length=12m, matching collider and grounded; size={size}");
            Vector3 scale = tank.transform.localScale;
            squadScales[tank] = scale;
            tank.FitToLength(12f); tank.ResetRangeTank();
            Check(Vector3.Distance(scale, tank.transform.localScale) < 0.001f,
                $"{tank.name} fitting is idempotent and restart retains size");
        }
        for (int i = 0; i < c.tanks.Count; i++)
            for (int j = i + 1; j < c.tanks.Count; j++)
                Check(!c.tanks[i].GetComponent<BoxCollider>().bounds.Intersects(c.tanks[j].GetComponent<BoxCollider>().bounds),
                    $"spawn spacing clears {c.tanks[i].name}/{c.tanks[j].name}");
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
                e.Brain.Initialize(); e.Brain.enabled = false;
                e.transform.position = start;
                beginReturn.Invoke(e.Brain, new object[] { "verification: march home" });
                float minMovingDot = 1f; int samples = 0;
                for (int frame = 0; frame < 1000; frame++)
                {
                    Vector3 before = e.transform.position;
                    Physics.SyncTransforms(); e.Brain.Step(1f / 60f);
                    if (frame > 120 && (e.transform.position - before).magnitude > 0.001f)
                    { samples++; minMovingDot = Mathf.Min(minMovingDot, Vector3.Dot(e.WeaponForward, e.HullForward)); }
                    if (e.Brain.State == EnemyBrain.Mode.Guard) break;
                }
                Check(samples > 5 && minMovingDot > 0.98f && Vector3.Distance(e.transform.position, goal) < 1.5f,
                    $"{e.DisplayName} actual Return Step keeps barrel forward {direction}; movingDot={minMovingDot:F4}");
            }
            // Exercise the other march branch through the normal public AI tick.
            e.ResetEnemy(); e.transform.SetPositionAndRotation(new Vector3(-140, 0, -110), Quaternion.identity);
            e.Brain.Initialize(); e.Brain.enabled = false; e.Brain.huntEnabled = true;
            for (int frame = 0; frame < 600; frame++) { Physics.SyncTransforms(); e.Brain.Step(1f / 60f); }
            Check(e.Brain.EverAdvanced && e.Brain.DistanceMoved > 10 && Vector3.Dot(e.WeaponForward, e.HullForward) > 0.98f,
                $"{e.DisplayName} actual Advance Step points barrel along hull after staging turn");
            e.gameObject.SetActive(false);
        }
        foreach (var t in c.tanks) t.gameObject.SetActive(true);
        foreach (var e in c.Enemies) e.gameObject.SetActive(true);
        c.ResetRange();
    }
    static void Hulls()
    {
        MethodInfo move = typeof(EnemyBrain).GetMethod("MoveTo", BindingFlags.NonPublic | BindingFlags.Instance);
        foreach (var e in c.Enemies) e.gameObject.SetActive(false);
        foreach (var t in c.tanks) t.gameObject.SetActive(false);
        foreach (var e in c.Enemies)
        {
            e.gameObject.SetActive(true);
            foreach (Vector3 direction in new[] {Vector3.forward, Vector3.back, Vector3.right, Vector3.left})
            {
                e.ResetEnemy(); e.transform.SetPositionAndRotation(new Vector3(-140, 0, -110), Quaternion.identity);
                e.Brain.Initialize(); e.Brain.enabled = false;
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
                    { moved++; minDot = Mathf.Min(minDot, Vector3.Dot(e.transform.TransformDirection(localAssetFront).normalized, travel.normalized)); }
                    if (Vector3.Distance(e.transform.position, goal) < 1.1f) break;
                }
                Check(moved > 10 && minDot > 0.98f && Vector3.Distance(e.transform.position, goal) < 1.1f && Vector3.Dot(gunHeading, e.WeaponForward) > 0.99f,
                    $"{e.DisplayName} hull follows actual travel {direction}; minDot={minDot:F4}; independent turret preserved; assetFront={localAssetFront}");
            }
            e.gameObject.SetActive(false);
        }
        foreach (var e in c.Enemies) e.gameObject.SetActive(true);
        foreach (var t in c.tanks) t.gameObject.SetActive(true);
        c.ResetRange();
    }
    static void StartAction()
    {
        c.ResetRange(); mission.enabled = true;
        c.navSystem.SetRoadblockMode(scenario);
        c.ClearSelection(); foreach (var t in c.tanks) { c.selectedTanks.Add(t); t.SetSelected(true); }
        c.IssueFormationMove(OutpostMission.Point, true);
        phase = 0; started = Time.time; deadline = Time.realtimeSinceStartup + 180;
        playerShots = enemyShots = 0;
    }
    static void Step()
    {
        try
        {
            if (!EditorApplication.isPlaying) throw new Exception("Play Mode stopped");
            if (lastFrame == Time.frameCount) return; lastFrame = Time.frameCount;
            float elapsed = Time.time - started;
            if (Time.realtimeSinceStartup > deadline) throw new Exception($"timeout scenario={scenario}; state={mission.State}");
            if (phase == 0)
            {
                if (elapsed < 5.5f)
                {
                    foreach (var e in c.Enemies) if (e.Brain.EverAdvanced) throw new Exception("hunt began before six seconds");
                }
                if (elapsed >= 6.5f) phase = 1;
            }
            if (phase == 1 && elapsed >= 40 && c.navSystem.roadblockMode != RtsNavSystem.RoadblockState.None)
            { c.navSystem.SetRoadblockMode(0); Debug.Log("[STAGE6] alternate route reopened after 40s"); }
            foreach (var t in c.tanks) playerShots = Mathf.Max(playerShots, t.ShotsFired);
            foreach (var e in c.Enemies) enemyShots = Mathf.Max(enemyShots, e.Brain.ShotsFired);
            if (!mission.IsTerminal)
            {
                if (elapsed > 200) throw new Exception($"no terminal result scenario={scenario}; progress={mission.Progress}");
                return;
            }
            bool advance = false, damage = false, allDead = true;
            foreach (var e in c.Enemies) { advance |= e.Brain.EverAdvanced && e.Brain.DistanceMoved > 1; damage |= e.HitsTaken > 0; }
            foreach (var t in c.tanks) { damage |= t.health < t.maxHealth; allDead &= t.Destroyed; }
            bool stableSize = true;
            foreach (var t in c.tanks)
            {
                // Aiming swings the barrel and changes the combined mesh bounding box.
                // The fitted root scale, unlike that envelope, must remain constant.
                stableSize &= Vector3.Distance(t.transform.localScale, squadScales[t]) < 0.001f;
            }
            Check(stableSize, $"action {scenario}: all three player models retain 12m size after movement, track animation and combat");
            Check(advance && playerShots > 0 && enemyShots > 0 && damage, $"action {scenario}: normal Update, advance, real player/enemy shells and collision damage");
            Check(scenario == 0 ? mission.State == OutpostMission.Phase.Victory : (mission.State == OutpostMission.Phase.Victory || (mission.State == OutpostMission.Phase.Defeat && allDead)),
                $"action {scenario}: actual terminal outcome={mission.State} at {mission.Elapsed:F1}s (normal action must win; forced routes may lose)");
            string file = Output + $"stage6-action-{scenario}.png";
            ScreenCapture.CaptureScreenshot(file);
            scenario++;
            if (scenario < 3) StartAction();
            else Finish("PASS stage 6 rules + squad size + 12 hull directions + 15 march turret checks + 3 real Play Mode actions");
        }
        catch (Exception ex) { Finish("FAIL " + ex); }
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
        Result = result; report.Add(result);
        File.WriteAllText(Output + "stage6-play-result.txt", string.Join("\n", report));
        Debug.Log("[STAGE6 RESULT] " + result);
    }
}
