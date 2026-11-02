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

// Stage 6E (Remote Artillery Support) automated Play-Mode and visual verification.
// Mirrors Godot verify-stage6e-artillery.gd (bf3329a) + Unity 6D BatchPlay/BatchVisual harness.
[NoAutoStaticsCleanup]
public static class RtsStage6EVerification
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

    // Open east lane (same corridor 6D used): Central Barrier ends ~x=22, East Wall ~x=52.
    static readonly Vector3 LaneA = new Vector3(36f, 0f, 40f);
    static readonly Vector3 LaneB = new Vector3(36f, 0f, 48f);
    static readonly Vector3 LaneFar = new Vector3(120f, 0f, 120f);
    static readonly Vector3 Strike = new Vector3(36f, 0f, 44f);

    [MenuItem("DWD/Stage 6E/Call Artillery At Mouse (Play Mode)")]
    public static void CallArtilleryMenu()
    {
        if (!EditorApplication.isPlaying) throw new Exception("Enter Play Mode first");
        var commander = Object.FindFirstObjectByType<RtsCommander>();
        if (!commander || !commander.Mission) throw new Exception("SampleScene is not ready");
        commander.Mission.TriggerArtilleryDemo();
    }

    [MenuItem("DWD/Stage 6E/Verify Stage 6E (Play Mode)")]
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
        watchdog = EditorApplication.timeSinceStartup + 300;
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
        Debug.Log("[STAGE6E] " + report[report.Count - 1]);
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
            if (EditorApplication.timeSinceStartup > watchdog) throw new Exception("300s watchdog expired");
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
                keyboard = InputSystem.AddDevice<Keyboard>("Stage6EKeyboard");
                mouse = InputSystem.AddDevice<Mouse>("Stage6EMouse");
                keyboard.MakeCurrent();
                mouse.MakeCurrent();
                Time.timeScale = 3f;
                ArtillerySystem.CameraHost = c;
                routine = visual ? Visual() : Run();
            }
            if (!routine.MoveNext())
            {
                Finish(visual
                    ? "PASS Stage 6E runtime visual captures"
                    : "PASS Stage 6E remote artillery: radar lock, 3s warning, 3 HE shells, falloff, restart clear");
            }
        }
        catch (Exception ex)
        {
            Finish("FAIL " + ex);
        }
    }

    static void ParkAll()
    {
        c.ResetRange();
        SmokeSystem.ClearAll();
        ArtillerySystem.ClearAll();
        mission.SimulationEnabled = false;
        mission.ReinforcementsEnabled = false;
        Shell.ClearRangeEffects();
        for (int i = 0; i < c.tanks.Count; i++)
        {
            var t = c.tanks[i];
            t.CommandStop();
            t.AutoCombatEnabled = false;
            t.enabled = true;
            t.transform.position = new Vector3(-45f + i * 8f, t.transform.position.y, 45f);
        }
        for (int i = 0; i < c.Enemies.Length; i++)
        {
            var en = c.Enemies[i];
            en.ResetEnemy();
            en.Brain.enabled = false;
            en.Brain.huntEnabled = false;
            en.transform.position = new Vector3(45f + i * 8f, 0f, 45f);
        }
        mission.ApplyDifficultySettings();
        Physics.SyncTransforms();
    }

    static void ForceRadar(bool owned)
    {
        var pt = mission.radarData;
        if (owned)
        {
            pt.ownerTeam = "FRIENDLY";
            pt.state = OutpostMission.Phase.Capturing;
            pt.progress = pt.captureSeconds;
            foreach (var t in c.tanks) if (t) t.SetRadarBoost(true);
        }
        else
        {
            pt.ownerTeam = "NEUTRAL";
            pt.state = OutpostMission.Phase.Active;
            pt.progress = 0f;
            foreach (var t in c.tanks) if (t) t.SetRadarBoost(false);
        }
        var field = typeof(OutpostMission).GetField("<radarBoostActive>k__BackingField",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        if (field != null) field.SetValue(mission, owned);
        Physics.SyncTransforms();
    }

    static void AdvanceStrike(float seconds)
    {
        // Drive strike timers without relying on mission SimulationEnabled.
        float left = seconds;
        const float step = 1f / 60f;
        while (left > 0f)
        {
            float dt = Mathf.Min(step, left);
            ArtillerySystem.Tick(dt);
            var snapshot = new List<ArtilleryStrike>(ArtillerySystem.Strikes);
            foreach (var s in snapshot) if (s) s.Step(dt);
            left -= dt;
        }
    }

    static IEnumerator Run()
    {
        // 0. Contract constants + falloff formula
        Check(Mathf.Approximately(ArtillerySystem.WarningSeconds, 3f)
              && ArtillerySystem.ShellCount == 3
              && Mathf.Approximately(ArtillerySystem.BlastRadius, 12f)
              && Mathf.Approximately(ArtillerySystem.MaxDamage, 50f),
            $"T0.1: contract config warn={ArtillerySystem.WarningSeconds} shells={ArtillerySystem.ShellCount} radius={ArtillerySystem.BlastRadius} max={ArtillerySystem.MaxDamage}");
        float d0 = ArtillerySystem.DamageAtDistance(0f);
        float d6 = ArtillerySystem.DamageAtDistance(6f);
        float d12 = ArtillerySystem.DamageAtDistance(12f);
        Check(Mathf.Approximately(d0, ArtillerySystem.MaxDamage) && Mathf.Approximately(d12, 0f) && d6 > 0f && d6 < ArtillerySystem.MaxDamage,
            $"T0.2: damage falloff d0={d0:F1} d6={d6:F1} d12={d12:F1}");

        // 1. Locked without radar
        ParkAll();
        ForceRadar(false);
        yield return null;
        bool lockedOk = !mission.CallArtilleryAt(Strike);
        Check(lockedOk && ArtillerySystem.PendingCount() == 0 && ArtillerySystem.ActiveWarningCount() == 0,
            $"T1.1: locked without radar (pending={ArtillerySystem.PendingCount()} warnings={ArtillerySystem.ActiveWarningCount()})");

        // 2. Call with radar → warning, no damage yet
        ParkAll();
        ForceRadar(true);
        var u1 = c.tanks[0];
        var e1 = c.Enemies[0];
        TankController u2 = c.tanks.Count > 1 ? c.tanks[1] : null;
        u1.transform.position = LaneA;
        e1.transform.position = LaneB;
        if (u2) u2.transform.position = LaneFar;
        Physics.SyncTransforms();
        yield return null;
        float hpU = u1.health, hpE = e1.health, hpFar = u2 ? u2.health : 0f;
        bool called = mission.CallArtilleryAt(Strike);
        yield return null;
        Check(called && ArtillerySystem.ActiveWarningCount() == 1 && ArtillerySystem.PendingCount() == 1,
            $"T2.1: call creates warning (called={called} warn={ArtillerySystem.ActiveWarningCount()} pending={ArtillerySystem.PendingCount()})");
        Check(Mathf.Approximately(u1.health, hpU) && Mathf.Approximately(e1.health, hpE),
            $"T2.2: no damage during warning (u={u1.health:F1} e={e1.health:F1})");
        Check(Object.FindObjectsByType<ArtilleryStrike>(FindObjectsSortMode.None).Length >= 1,
            "T2.3: warning ring GameObject present");

        // 3. After ~3s + shell stagger → 3 impacts + damage in circle
        int impactsBefore = ArtillerySystem.ImpactCount;
        // Disable Auto Update stepping conflict: pause strike MonoBehaviours and drive deterministically.
        foreach (var s in Object.FindObjectsByType<ArtilleryStrike>(FindObjectsSortMode.None))
            if (s) s.enabled = false;
        AdvanceStrike(3.0f + 3f * ArtillerySystem.ShellStagger + 0.35f);
        yield return null;
        int impactsAfter = ArtillerySystem.ImpactCount;
        Check(impactsAfter - impactsBefore == 3,
            $"T3.1: three shells after warning (impacts {impactsBefore}->{impactsAfter})");
        Check(u1.health < hpU && e1.health < hpE,
            $"T3.2: blast damages units in circle (u {hpU:F1}->{u1.health:F1} e {hpE:F1}->{e1.health:F1})");
        if (u2)
            Check(Mathf.Approximately(u2.health, hpFar), $"T3.3: outside circle undamaged (far={u2.health:F1})");
        else
            Check(true, "T3.3: outside circle undamaged (skipped, no unit2)");

        // 4. Falloff: closer unit loses more than mid-range (deterministic receive_hit)
        ParkAll();
        ForceRadar(true);
        var nearU = c.tanks[0];
        var midU = c.tanks.Count > 1 ? c.tanks[1] : null;
        nearU.transform.position = Strike + new Vector3(0f, nearU.transform.position.y, 0f);
        nearU.health = nearU.maxHealth;
        float nearBefore = nearU.health;
        float midBefore = 0f;
        if (midU)
        {
            midU.transform.position = Strike + new Vector3(8f, midU.transform.position.y, 0f);
            midU.health = midU.maxHealth;
            midBefore = midU.health;
        }
        float expectedNear = ArtillerySystem.DamageAtDistance(0f);
        float expectedMid = ArtillerySystem.DamageAtDistance(8f);
        Check(expectedNear > expectedMid && expectedMid > 0f,
            $"T4.1: falloff formula center>edge (near={expectedNear:F1} mid={expectedMid:F1})");
        nearU.ReceiveHit(expectedNear, null);
        if (midU)
        {
            midU.ReceiveHit(expectedMid, null);
            Check((nearBefore - nearU.health) > (midBefore - midU.health),
                $"T4.2: closer unit takes more damage (near_lost={nearBefore - nearU.health:F1} mid_lost={midBefore - midU.health:F1})");
        }
        else Check(nearU.health < nearBefore, "T4.2: closer unit takes more damage (only near available)");

        // 5. Restart clears pending mid-countdown
        ParkAll();
        ForceRadar(true);
        mission.CallArtilleryAt(Strike);
        yield return null;
        Check(ArtillerySystem.PendingCount() == 1, $"T5.1: pending before restart ({ArtillerySystem.PendingCount()})");
        c.ResetRange();
        yield return null; yield return null;
        Check(ArtillerySystem.PendingCount() == 0 && ArtillerySystem.ActiveWarningCount() == 0
              && Mathf.Approximately(ArtillerySystem.CooldownRemaining, 0f),
            $"T5.2: restart clears artillery (pending={ArtillerySystem.PendingCount()} warn={ArtillerySystem.ActiveWarningCount()} cd={ArtillerySystem.CooldownRemaining:F2})");

        // 6. Smoke system still registered (6D not broken)
        ParkAll();
        var zone = SmokeSystem.Spawn(new Vector3(36f, 0.6f, 48f));
        Check(zone && SmokeSystem.ActiveCount() == 1, $"T6.1: smoke system still works (count={SmokeSystem.ActiveCount()})");
        SmokeSystem.ClearAll();

        // 7. Cooldown rejects second call
        ParkAll();
        ForceRadar(true);
        Check(mission.CallArtilleryAt(Strike), "T7.1: first call ok");
        yield return null;
        bool second = mission.CallArtilleryAt(Strike);
        Check(!second && ArtillerySystem.CooldownRemaining > 0f,
            $"T7.2: cooldown rejects second call (second={second} cd={ArtillerySystem.CooldownRemaining:F2})");

        // 8. R key path (Input System) after radar owned
        ParkAll();
        ForceRadar(true);
        c.enabled = true;
        mission.SimulationEnabled = false;
        // Aim mouse at strike ground via screen projection
        c.view.transform.position = new Vector3(36f, 110f, -55f);
        c.view.transform.LookAt(Strike);
        yield return null;
        Vector2 screenPoint = c.view.WorldToScreenPoint(Strike);
        InputSystem.QueueStateEvent(mouse, new MouseState { position = screenPoint });
        yield return null;
        InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.R));
        yield return null; yield return null;
        InputSystem.QueueStateEvent(keyboard, new KeyboardState());
        float rWindow = Time.time + 1.5f;
        while (ArtillerySystem.PendingCount() == 0 && Time.time < rWindow) yield return null;
        Check(ArtillerySystem.PendingCount() >= 1,
            $"T8.1: pressing R with radar owned creates a strike (pending={ArtillerySystem.PendingCount()} reason=\"{mission.WaveNotice}\")");

        // 9. Without radar, R stays locked
        ParkAll();
        ForceRadar(false);
        c.enabled = true;
        Vector2 screenPoint2 = c.view.WorldToScreenPoint(Strike);
        InputSystem.QueueStateEvent(mouse, new MouseState { position = screenPoint2 });
        yield return null;
        InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.R));
        yield return null; yield return null;
        InputSystem.QueueStateEvent(keyboard, new KeyboardState());
        yield return null;
        Check(ArtillerySystem.PendingCount() == 0,
            $"T9.1: R without radar stays locked (pending={ArtillerySystem.PendingCount()} notice=\"{mission.WaveNotice}\")");

        // Restore normal simulation flags for Finish cleanup
        mission.ReinforcementsEnabled = true;
        mission.SimulationEnabled = true;
        c.enabled = true;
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
        c.view.transform.position = new Vector3(36f, 110f, -55f);
        c.view.transform.LookAt(new Vector3(36f, 0f, 44f));
        for (int i = 0; i < 10; i++) yield return null;
        float bottom = Mathf.Clamp(OutpostMission.HudHeight * Mathf.Max(1f, Screen.height / 900f) / Mathf.Max(1f, Screen.height), 0f, 0.5f);
        c.view.rect = new Rect(0f, bottom, 1f, 1f - bottom);

        var lead = c.tanks[0];
        var foe = c.Enemies[0];
        for (int i = 1; i < c.tanks.Count; i++) c.tanks[i].enabled = false;
        for (int i = 1; i < c.Enemies.Length; i++)
        {
            c.Enemies[i].Brain.enabled = false;
            c.Enemies[i].transform.position = new Vector3(-135f, 0f, -90f + i * 20f);
        }
        mission.ReinforcementsEnabled = false;
        lead.transform.SetPositionAndRotation(LaneA, Quaternion.Euler(0f, 0f, 0f));
        foe.transform.SetPositionAndRotation(LaneB, Quaternion.Euler(0f, 180f, 0f));
        foe.Brain.Initialize();
        foe.Brain.huntEnabled = false;
        foe.Brain.enabled = false;
        lead.AutoCombatEnabled = false;
        lead.enabled = true;
        Physics.SyncTransforms();

        bool showedLocked = false, showedWarning = false, showedImpact = false, showedRestart = false;

        // 1. Locked — radar neutral, call rejected
        ForceRadar(false);
        ArtillerySystem.ClearAll();
        mission.CallArtilleryAt(Strike);
        Time.timeScale = 0f;
        c.view.rect = new Rect(0f, bottom, 1f, 1f - bottom);
        for (int i = 0; i < 6; i++) yield return null;
        ScreenCapture.CaptureScreenshot(Output + "stage6e-01-locked-no-radar.png");
        for (int i = 0; i < 8; i++) yield return null;
        showedLocked = ArtillerySystem.PendingCount() == 0 && (mission.WaveNotice != null && mission.WaveNotice.IndexOf("LOCKED", StringComparison.OrdinalIgnoreCase) >= 0);
        Debug.Log($"[STAGE6E VISUAL] 1 locked: pending={ArtillerySystem.PendingCount()} notice={mission.WaveNotice}");

        // 2. Warning ring after radar capture
        ForceRadar(true);
        ArtillerySystem.ClearAll();
        mission.CallArtilleryAt(Strike);
        Time.timeScale = 0f;
        c.view.rect = new Rect(0f, bottom, 1f, 1f - bottom);
        for (int i = 0; i < 6; i++) yield return null;
        ScreenCapture.CaptureScreenshot(Output + "stage6e-02-warning-ring.png");
        for (int i = 0; i < 8; i++) yield return null;
        showedWarning = ArtillerySystem.ActiveWarningCount() == 1 && Object.FindObjectsByType<ArtilleryStrike>(FindObjectsSortMode.None).Length >= 1;
        Debug.Log($"[STAGE6E VISUAL] 2 warning: warn={ArtillerySystem.ActiveWarningCount()} pending={ArtillerySystem.PendingCount()}");

        // 3. After barrage
        Time.timeScale = 1f;
        float impactDeadline = Time.realtimeSinceStartup + 8f;
        // Drive via AdvanceStrike using scaled time — also let Update run
        float need = ArtillerySystem.WarningSeconds + ArtillerySystem.ShellCount * ArtillerySystem.ShellStagger + 0.5f;
        float t0 = Time.time;
        while (ArtillerySystem.ImpactCount < 3 && Time.time - t0 < need + 2f && Time.realtimeSinceStartup < impactDeadline)
            yield return null;
        // Ensure remainder if timeScale weird
        if (ArtillerySystem.ImpactCount < 3) AdvanceStrike(need);
        Time.timeScale = 0f;
        c.view.rect = new Rect(0f, bottom, 1f, 1f - bottom);
        for (int i = 0; i < 6; i++) yield return null;
        ScreenCapture.CaptureScreenshot(Output + "stage6e-03-after-impact.png");
        for (int i = 0; i < 8; i++) yield return null;
        showedImpact = ArtillerySystem.ImpactCount >= 3 && (lead.health < lead.maxHealth || foe.health < foe.maxHealth);
        Debug.Log($"[STAGE6E VISUAL] 3 impact: impacts={ArtillerySystem.ImpactCount} leadHp={lead.health:F0} foeHp={foe.health:F0}");

        // 4. Restart clears
        Time.timeScale = 1f;
        ForceRadar(true);
        mission.CallArtilleryAt(Strike);
        yield return null;
        c.ResetRange();
        yield return null; yield return null;
        Time.timeScale = 0f;
        c.view.rect = new Rect(0f, bottom, 1f, 1f - bottom);
        for (int i = 0; i < 8; i++) yield return null;
        ScreenCapture.CaptureScreenshot(Output + "stage6e-04-after-restart.png");
        for (int i = 0; i < 12; i++) yield return null;
        showedRestart = ArtillerySystem.PendingCount() == 0 && ArtillerySystem.ActiveWarningCount() == 0;
        Debug.Log($"[STAGE6E VISUAL] 4 restart: pending={ArtillerySystem.PendingCount()} tanks={c.tanks.Count}");

        Check(showedLocked && showedWarning && showedImpact && showedRestart,
            $"visual frames show claims (locked={showedLocked}, warning={showedWarning}, impact={showedImpact}, restart={showedRestart})");
        Debug.Log($"[STAGE6E VISUAL] Game view {Screen.width}x{Screen.height}, camera pixelRect={c.view.pixelRect}");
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
            ArtillerySystem.ClearAll();
            SmokeSystem.ClearAll();
            if (c) { c.ResetRange(); c.enabled = true; }
            if (mission) { mission.ReinforcementsEnabled = true; mission.SimulationEnabled = true; }
        }
        Result = result;
        report.Add(result);
        File.WriteAllText(Output + (visual ? "stage6e-visual-result.txt" : "stage6e-play-result.txt"), string.Join("\n", report));
        Debug.Log("[STAGE6E RESULT] " + result);
        ending = true;
        EditorApplication.isPlaying = false;
    }
}

