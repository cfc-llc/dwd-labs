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

// Stage 6D (Smoke Screening & Line of Sight) automated Play-Mode and visual verification.
[NoAutoStaticsCleanup]
public static class RtsStage6DVerification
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

    // Open lane between the Central Barrier (x<=22) and the East Wall (x>=52): nothing here reads as a physical blocker,
    // so any occlusion the tests observe must come from smoke alone.
    static readonly Vector3 SouthSpot = new Vector3(36f, 0f, 32f);
    static readonly Vector3 NorthSpot = new Vector3(36f, 0f, 64f);
    static readonly Vector3 ScreenCenter = new Vector3(36f, 0.6f, 48f);

    [MenuItem("DWD/Stage 6D/Throw Smoke At Mouse (Play Mode)")]
    public static void ThrowSmokeMenu()
    {
        if (!EditorApplication.isPlaying) throw new Exception("Enter Play Mode first");
        var commander = Object.FindFirstObjectByType<RtsCommander>();
        if (!commander || !commander.Mission) throw new Exception("SampleScene is not ready");
        commander.Mission.TriggerSmokeDemo();
    }

    [MenuItem("DWD/Stage 6D/Verify Stage 6D (Play Mode)")]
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
        Debug.Log("[STAGE6D] " + report[report.Count - 1]);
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
                keyboard = InputSystem.AddDevice<Keyboard>("Stage6DKeyboard");
                mouse = InputSystem.AddDevice<Mouse>("Stage6DMouse");
                keyboard.MakeCurrent();
                mouse.MakeCurrent();
                Time.timeScale = 3f;
                routine = visual ? Visual() : Run();
            }
            if (!routine.MoveNext())
            {
                Finish(visual
                    ? "PASS Stage 6D runtime visual captures"
                    : "PASS Stage 6D smoke screening, two-way LoS suppression, stale-position memory, movement and shell passthrough");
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
        SmokeSystem.ClearAll();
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
        u.SetRadarBoost(true); // 65 m boosted radar / attack range
        mission.ApplyDifficultySettings();
        Physics.SyncTransforms();
    }

    static void PlacePair(TankController u, EnemyTank e, Vector3 uPos, Vector3 ePos)
    {
        u.transform.SetPositionAndRotation(uPos, Quaternion.Euler(0f, -90f, 0f));
        e.transform.SetPositionAndRotation(ePos, Quaternion.Euler(0f, 180f, 0f));
        // Initialize after the teleport, so Home/leash follow the fixture instead of the spawn point.
        e.Brain.Initialize();
        e.Brain.huntEnabled = false;
        Physics.SyncTransforms();
    }

    // Steps the throw to its burst without consuming Play-Mode frames, so the shell that left the barrel
    // one instant earlier is guaranteed to still be airborne when the screen opens.
    static SmokeZone StepToBurst(SmokeGrenade g)
    {
        if (!g) return null;
        g.enabled = false;
        for (int f = 0; f < 600 && !g.Finished; f++) g.Step(1f / 60f);
        return g.Zone;
    }

    static SmokeZone StepAllToBurst()
    {
        SmokeZone last = null;
        foreach (var g in Object.FindObjectsByType<SmokeGrenade>(FindObjectsSortMode.None))
        {
            var z = StepToBurst(g);
            if (z) last = z;
        }
        return last;
    }

    // CombatFx.Kill defers Object.Destroy to the end of the frame, so a shell that just landed is still
    // findable while this synchronous loop runs — count only the rounds genuinely still in the air.
    static int AirborneShells()
    {
        int n = 0;
        foreach (var s in Object.FindObjectsByType<Shell>(FindObjectsSortMode.None)) if (s && !s.Finished) n++;
        return n;
    }

    static int TotalPlayerShots()
    {
        int n = 0;
        foreach (var t in c.tanks) if (t) n += t.ShotsFired;
        return n;
    }

    static IEnumerator Run()
    {
        c.ResetRange();
        SmokeSystem.ClearAll();
        Physics.SyncTransforms();

        // --- T1: contract parameters and the collider-free, navigation-free construction ---
        Check(Mathf.Approximately(SmokeSystem.Radius, 15f) && Mathf.Approximately(SmokeSystem.Duration, 10f),
            $"T1.1: contract parameters compiled in (radius={SmokeSystem.Radius} m, duration={SmokeSystem.Duration} s)");
        var u = c.tanks[0];
        var e = c.Enemies[1];
        IsolatePair(u, e);
        PlacePair(u, e, SouthSpot, NorthSpot);
        bool clearBefore = !TankController.LineBlocked(u.MuzzlePosition(), e.AimPoint);
        var probe = SmokeSystem.Spawn(ScreenCenter, SmokeSystem.Radius, SmokeSystem.Duration);
        Check(clearBefore && probe && SmokeSystem.BlocksLine(u.MuzzlePosition(), e.AimPoint) == probe,
            "T1.2: lane x=36 is physically clear, and one 15 m screen across it blocks the sight line");
        int liveColliders = 0;
        foreach (var col in probe.GetComponentsInChildren<Collider>(true))
            if (col && col.enabled && !col.isTrigger) liveColliders++;
        Check(liveColliders == 0,
            $"T1.3: no enabled solid collider anywhere under the screen ({liveColliders} live), so nothing can collide with smoke");
        Check(c.navSystem.IsPointWalkable(new Vector3(36f, 0f, 48f)) &&
            !c.navSystem.GetTacticalCovers().Exists(x => x.name.StartsWith("Smoke")),
            "T1.4: smoke is not a navigation obstacle and never registers as tactical cover");
        var ringT = probe.transform.Find("SmokeRing");
        var ringMesh = ringT && ringT.GetComponent<MeshFilter>() ? ringT.GetComponent<MeshFilter>().sharedMesh : null;
        bool ringFacesUp = false;
        if (ringMesh && ringMesh.triangles.Length >= 3)
        {
            Vector3 t0 = ringMesh.vertices[ringMesh.triangles[0]];
            Vector3 t1 = ringMesh.vertices[ringMesh.triangles[1]];
            Vector3 t2 = ringMesh.vertices[ringMesh.triangles[2]];
            ringFacesUp = Vector3.Dot(Vector3.Cross(t1 - t0, t2 - t0), Vector3.up) > 0f;
        }
        Check(Mathf.Approximately(probe.Radius, 15f) && Mathf.Approximately(probe.Duration, 10f) && ringT &&
            Mathf.Approximately(ringT.localScale.x, 15f) && ringFacesUp,
            $"T1.5: ground ring drawn at the mechanical 15 m coverage radius and facing the camera (scale={(ringT ? ringT.localScale.x : 0f)}, facesUp={ringFacesUp})");
        Check(c.tanks[0].reloadTime <= 1.45f && c.Enemies[0].Brain.shellDamage <= 8f,
            $"T1.6: foolproof difficulty still active (player reload={c.tanks[0].reloadTime:F1}s, enemy dmg={c.Enemies[0].Brain.shellDamage:F1})");
        SmokeSystem.ClearAll();

        // --- T2 (contract test 1): throw during a live firefight; rounds already flying still land, new shots stop ---
        IsolatePair(u, e);
        PlacePair(u, e, SouthSpot, NorthSpot);
        e.Brain.Initialize();
        e.Brain.huntEnabled = false;
        u.enabled = true;
        e.Brain.enabled = true;
        Physics.SyncTransforms();

        float firefight = Time.time + 3f;
        while ((u.ShotsFired == 0 || e.Brain.ShotsFired == 0 || u.AttackTarget != e || e.Brain.Target != u) && Time.time < firefight)
            yield return null;
        Check(u.ShotsFired > 0 && e.Brain.ShotsFired > 0 && u.AttackTarget == e && e.Brain.Target == u,
            $"T2.1: live firefight established first (player shots={u.ShotsFired}, enemy shots={e.Brain.ShotsFired})");

        Shell.ClearRangeEffects();
        u.reloadRemaining = 0f;
        var volley = u.FireToward(e.AimPoint);
        var grenade = u.ThrowSmoke(ScreenCenter, SmokeSystem.Radius, SmokeSystem.Duration);
        Check(volley && grenade, "T2.2: same barrel beat produced one shell already on its way and one smoke grenade");
        var zone = StepToBurst(grenade);
        Check(zone && !volley.Finished && AirborneShells() > 0 && SmokeSystem.BlocksLine(u.MuzzlePosition(), e.AimPoint),
            $"T2.3: screen opened while the earlier round was still airborne ({AirborneShells()} shell in flight)");
        float hpBeforeVolley = e.health;
        for (int f = 0; f < 240 && !volley.Finished; f++) volley.Step(1f / 60f);
        Check(volley.Finished && e.health < hpBeforeVolley && SmokeSystem.ActiveCount() > 0 &&
            volley.LastHit != zone.name && !volley.LastHit.StartsWith("Smoke"),
            $"T2.4: the pre-smoke round flew through the live screen and still scored damage (lastHit={volley.LastHit}, enemy hp={e.health:F0}, drop={(hpBeforeVolley - e.health):F0})");

        u.enabled = true;
        e.Brain.enabled = true;
        int playerShotsAtScreen = u.ShotsFired, enemyShotsAtScreen = e.Brain.ShotsFired;
        float holdFireWindow = Time.time + 1.2f;
        while (Time.time < holdFireWindow) yield return null;
        Check(u.ShotsFired == playerShotsAtScreen && e.Brain.ShotsFired == enemyShotsAtScreen &&
            u.IsScreenedBySmoke(e) && e.Brain.IsScreenedBySmoke(u) && !u.RadarAlert && u.SmokeScreenedEnemyCount == 1,
            $"T2.5: through the screen neither side opens fire or acquires (player+{u.ShotsFired - playerShotsAtScreen}, enemy+{e.Brain.ShotsFired - enemyShotsAtScreen}, radar={u.RadarAlert})");
        Check(mission.SmokeScreenCount == 1, $"T2.6: HUD reports the screen ({mission.SmokeScreenCount} active, next expiry {mission.SmokeNearestExpiry:F1}s)");

        // --- T2.7/T2.8 (contract clause "原攻击命令保留，视线恢复后自动继续"): an issued order is held, not replanned ---
        Vector3 stanceBeforeOrder = u.transform.position;
        u.CommandAttack(e);
        int shotsAtOrder = u.ShotsFired;
        float orderWindow = Time.time + 1.2f;
        while (Time.time < orderWindow) yield return null;
        Check(u.AttackTarget == e && u.IsScreenedBySmoke(e) && u.ShotsFired == shotsAtOrder &&
            !u.ActiveRouteName.Contains("REPOSITION") &&
            Vector3.Distance(u.transform.position, stanceBeforeOrder) < 3f,
            $"T2.7: the explicit attack order is held through the screen with no flank or repath (route={u.ActiveRouteName}, extra shots={u.ShotsFired - shotsAtOrder}, moved={Vector3.Distance(u.transform.position, stanceBeforeOrder):F1}m)");
        SmokeSystem.ClearAll();
        float resumeOrderWindow = Time.time + 3f;
        while (u.ShotsFired == shotsAtOrder && Time.time < resumeOrderWindow) yield return null;
        Check(u.ShotsFired > shotsAtOrder && u.AttackTarget == e,
            $"T2.8: the held order fires again as soon as the screen lifts (extra shots={u.ShotsFired - shotsAtOrder})");

        // --- T3 (contract test 2): target repositions inside the screen, enemy must not read it live ---
        IsolatePair(u, e);
        PlacePair(u, e, SouthSpot, NorthSpot);
        // A disabled TankController unregisters itself from AllTanks, so the tank stays enabled and only holds fire.
        u.AutoCombatEnabled = false;
        e.Brain.enabled = true;
        Physics.SyncTransforms();
        float lockWindow = Time.time + 1.5f;
        while (!e.Brain.Target && Time.time < lockWindow) yield return null;
        Check(e.Brain.Target == u && Vector3.Distance(e.Brain.LastKnownPosition, u.transform.position) < 1.5f,
            $"T3.1: enemy holds a fresh lock and a live last-known position before the screen (state={e.Brain.State}, memory={e.Brain.LastKnownPosition})");
        Vector3 remembered = e.Brain.LastKnownPosition;
        var screen3 = SmokeSystem.Spawn(ScreenCenter, SmokeSystem.Radius, SmokeSystem.Duration);
        u.AutoCombatEnabled = true;
        u.transform.position = new Vector3(28f, 0f, 54f); // drives inside the cloud, out of the remembered spot
        Physics.SyncTransforms();
        int enemyShotsHidden = e.Brain.ShotsFired;
        float hiddenWindow = Time.time + 1.2f;
        while (Time.time < hiddenWindow) yield return null;
        Check(!e.Brain.Sees(u) && e.Brain.IsScreenedBySmoke(u) && !e.Brain.CanSeeTarget,
            "T3.2: while screened the enemy reports the target as not visible");
        Check(Vector3.Distance(e.Brain.LastKnownPosition, remembered) < 1.5f &&
            Vector3.Distance(e.Brain.LastKnownPosition, u.transform.position) > 6f,
            $"T3.3: no wallhack - enemy keeps the stale point {e.Brain.LastKnownPosition} instead of the live {u.transform.position}");
        Check(e.Brain.State == EnemyBrain.Mode.Search && e.Brain.ShotsFired == enemyShotsHidden,
            $"T3.4: enemy searches the last-known position and holds fire (state={e.Brain.State}, extra shots={e.Brain.ShotsFired - enemyShotsHidden})");
        screen3.Disperse();
        u.enabled = true;
        float restored = Time.time + 0.8f;
        while (Time.time < restored) yield return null;
        Check(e.Brain.Sees(u) && Vector3.Distance(e.Brain.LastKnownPosition, u.transform.position) < 2f &&
            u.IsScreenedBySmoke(e) == false && (u.RadarAlert || u.AttackTarget == e),
            $"T3.5: the instant the screen disperses both sides read the live position again (enemy memory={e.Brain.LastKnownPosition}, tank={u.transform.position})");

        // --- T4 (contract test 3): a tank drives straight through the screen; no invisible wall ---
        IsolatePair(u, e);
        e.transform.SetPositionAndRotation(new Vector3(90f, 0f, 20f), Quaternion.Euler(0f, 180f, 0f));
        u.transform.SetPositionAndRotation(new Vector3(36f, 0f, 20f), Quaternion.Euler(0f, -90f, 0f));
        Physics.SyncTransforms();
        var screen4 = SmokeSystem.Spawn(new Vector3(36f, 0.6f, 40f), SmokeSystem.Radius, SmokeSystem.Duration);
        Check(c.navSystem.IsPointWalkable(new Vector3(36f, 0f, 40f)), "T4.1: the cell under an active screen is still walkable for A*");
        u.enabled = true;
        Vector3 farSide = new Vector3(36f, 0f, 70f);
        u.CommandMove(farSide);
        float closestToCentre = 999f;
        bool droveThroughCloud = false;
        float driveDeadline = Time.time + 16f;
        while (u.HasMoveOrder && Time.time < driveDeadline)
        {
            Vector2 pos = new Vector2(u.transform.position.x, u.transform.position.z);
            closestToCentre = Mathf.Min(closestToCentre, Vector2.Distance(pos, new Vector2(screen4.Center.x, screen4.Center.z)));
            if (SmokeSystem.ZoneAt(u.transform.position)) droveThroughCloud = true;
            yield return null;
        }
        Check(!u.HasMoveOrder && Vector2.Distance(new Vector2(u.transform.position.x, u.transform.position.z),
            new Vector2(farSide.x, farSide.z)) < 2.5f,
            $"T4.2: ordered through the screen the tank reached the far side (remaining={Vector2.Distance(new Vector2(u.transform.position.x, u.transform.position.z), new Vector2(farSide.x, farSide.z)):F1}m)");
        Check(droveThroughCloud && closestToCentre < 4f && u.UnstuckCount == 0,
            $"T4.3: path went through the middle of the cloud with no wall or unstuck (closest={closestToCentre:F1}m, unstuck={u.UnstuckCount})");

        // --- T5 (contract test 4): overlapping screens time independently and dissipate sequentially ---
        IsolatePair(u, e);
        PlacePair(u, e, SouthSpot, NorthSpot);
        u.enabled = false;
        e.Brain.enabled = false;
        Physics.SyncTransforms();
        var zOld = SmokeSystem.Spawn(ScreenCenter, SmokeSystem.Radius, SmokeSystem.Duration);
        var zNew = SmokeSystem.Spawn(new Vector3(30f, 0.6f, 42f), SmokeSystem.Radius, 4f);
        zOld.enabled = false;
        zNew.enabled = false; // scripted timers so the decay is frame-rate independent
        Check(mission.SmokeScreenCount == 2 && Mathf.Abs(zOld.Remaining - 10f) < 0.01f &&
            Mathf.Abs(zNew.Remaining - 4f) < 0.01f && Mathf.Abs(SmokeSystem.MinRemaining() - 4f) < 0.01f,
            $"T5.1: two overlapping screens keep separate clocks (10s and 4s, HUD next={SmokeSystem.MinRemaining():F1}s)");
        Check(SmokeSystem.BlocksLine(u.MuzzlePosition(), e.AimPoint) != null &&
            Vector3.Distance(zOld.Center, zNew.Center) < zOld.Radius,
            $"T5.2: the screens genuinely overlap ({Vector3.Distance(zOld.Center, zNew.Center):F1} m apart) and both hide the same line");
        for (int f = 0; f < 250; f++) { if (zOld) zOld.Step(1f / 60f); if (zNew) zNew.Step(1f / 60f); }
        // Destroy is deferred to the end of the frame, so the dispersal proof uses the registry, not object liveness.
        Check(mission.SmokeScreenCount == 1 && zNew.Remaining <= 0f && !SmokeSystem.Zones.Contains(zNew) &&
            zOld && Mathf.Abs(zOld.Remaining - (10f - 250f / 60f)) < 0.05f,
            $"T5.3: the short screen dispersed first and the long one kept running its own clock (short={zNew.Remaining:F2}s, long={zOld.Remaining:F2}s)");
        Check(SmokeSystem.BlocksLine(u.MuzzlePosition(), e.AimPoint) == zOld,
            "T5.4: with one screen left the sight line is still suppressed by that surviving screen only");
        u.StepAutonomy(0.05f);
        Check(u.SmokeScreenedEnemyCount == 1 && !u.RadarAlert && u.AttackTarget == null &&
            Vector3.Distance(u.LastBlockingSmokePoint, zOld.Center) < 0.1f,
            $"T5.5: the last surviving screen still suppresses acquisition (blocker at {u.LastBlockingSmokePoint})");
        for (int f = 0; f < 500 && zOld; f++) zOld.Step(1f / 60f);
        Check(mission.SmokeScreenCount == 0 && mission.SmokeNearestExpiry == 0f &&
            SmokeSystem.BlocksLine(u.MuzzlePosition(), e.AimPoint) == null,
            "T5.6: after the final screen dissipates no line is blocked and the HUD clock reads zero");
        u.StepAutonomy(0.05f);
        u.enabled = true; // re-registering the tank in AllTanks lets the combat brains scan for it again
        e.Brain.enabled = true;
        e.Brain.Step(0.05f);
        u.StepAutonomy(0.05f);
        Check(u.RadarAlert && u.AttackTarget == e && u.SmokeScreenedEnemyCount == 0 &&
            e.Brain.Sees(u) && e.Brain.Target == u,
            "T5.7: sequential dissipation restores acquisition and target lock for both sides");
        e.Brain.enabled = false;

        // --- T6 (contract test 5): throw while a wounded tank is retreating; the order survives ---
        IsolatePair(u, e);
        PlacePair(u, e, new Vector3(36f, 0f, 60f), new Vector3(36f, 0f, 130f)); // enemy kept past the 65 m ring so the retreat is not a firefight case
        u.health = 20f;
        Vector3 rear = new Vector3(36f, 0f, 20f);
        bool retreatAccepted = u.CommandRetreat(rear);
        Check(retreatAccepted && u.IsRetreating && u.ActiveRouteName.Contains("RETREAT"),
            $"T6.0: wounded tank accepted the retreat order (route={u.ActiveRouteName})");
        yield return null;
        u.reloadRemaining = 0f;
        var grenade6 = u.ThrowSmoke(ScreenCenter, SmokeSystem.Radius, SmokeSystem.Duration);
        Check(grenade6 && u.IsRetreating, "T6.1: the retreating tank can still throw smoke without cancelling its withdrawal");
        float retreatWindow = Time.time + 2.5f;
        Vector3 start6 = u.transform.position;
        while (Time.time < retreatWindow) yield return null;
        Check(u.IsRetreating && u.health <= 20f && (start6.z - u.transform.position.z) > 4f,
            $"T6.2: retreat kept running through the throw (moved {(start6.z - u.transform.position.z):F1} m rearward, hp={u.health:F0})");
        Check(u.HasMoveOrder && Vector2.Distance(new Vector2(u.MoveDestination.x, u.MoveDestination.z), new Vector2(rear.x, rear.z)) < 1.5f,
            $"T6.3: original retreat destination still queued ({u.MoveDestination})");
        Check(SmokeSystem.ActiveCount() == 1 && !u.Destroyed && u.health <= 20f,
            $"T6.4: the grenade burst behind the withdrawal ({SmokeSystem.ActiveCount()} screen up) and the tank is intact");

        // --- T7 (contract test 6): restart during smoke clears screens, timers and throw state ---
        IsolatePair(u, e);
        PlacePair(u, e, SouthSpot, NorthSpot);
        u.enabled = true;
        e.Brain.enabled = true;
        u.reloadRemaining = 0f;
        u.ThrowSmoke(ScreenCenter, SmokeSystem.Radius, SmokeSystem.Duration);
        SmokeSystem.Spawn(new Vector3(30f, 0.6f, 44f), SmokeSystem.Radius, 6f);
        var liveGrenade = u.ThrowSmoke(new Vector3(36f, 0f, 56f), SmokeSystem.Radius, SmokeSystem.Duration);
        Check(mission.SmokeScreenCount >= 1 && liveGrenade && !liveGrenade.Finished && AirborneGrenades() >= 1,
            $"T7.1: screens ({mission.SmokeScreenCount}) and an airborne grenade ({AirborneGrenades()}) exist before the restart");
        InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Backspace));
        yield return null; yield return null;
        InputSystem.QueueStateEvent(keyboard, new KeyboardState());
        yield return null;
        Check(mission.SmokeScreenCount == 0 && Mathf.Approximately(mission.SmokeNearestExpiry, 0f) &&
            Object.FindObjectsByType<SmokeZone>(FindObjectsSortMode.None).Length == 0 &&
            Object.FindObjectsByType<SmokeGrenade>(FindObjectsSortMode.None).Length == 0 &&
            SmokeSystem.Zones.Count == 0,
            $"T7.2: Backspace removed every screen, grenade and timer (zones={Object.FindObjectsByType<SmokeZone>(FindObjectsSortMode.None).Length}, grenades={Object.FindObjectsByType<SmokeGrenade>(FindObjectsSortMode.None).Length})");
        bool unitsClean = c.tanks.Count == 3 && c.Enemies.Length == 3;
        foreach (var t in c.tanks) if (t && (t.SmokeScreenedEnemyCount != 0 || t.LastBlockingSmoke != "" || t.health != t.maxHealth)) unitsClean = false;
        foreach (var en in c.Enemies) if (en && en.health != en.maxHealth) unitsClean = false;
        Check(unitsClean && c.navSystem.GetTotalShellsBlocked() == 0 && AirborneShells() == 0,
            "T7.3: restart also restored unit health, cover counters and cleared in-flight rounds");
        Check(!mission.IsTerminal && mission.CoverDemoStep == 0,
            "T7.4: mission and demo bookkeeping is back to a clean active start after the smoky restart");

        // --- T8 (contract test 7): physical cover rules unchanged, smoke never steals an interception ---
        IsolatePair(u, e);
        var cover = c.navSystem.GetTacticalCovers()[0]; // CoverWestBoulder (-58, 2.2, 98)
        PlacePair(u, e, cover.pos + new Vector3(0f, -cover.pos.y, -16f), cover.pos + new Vector3(0f, -cover.pos.y, 16f));
        e.Brain.Initialize();
        var screen8 = SmokeSystem.Spawn(cover.pos, SmokeSystem.Radius, SmokeSystem.Duration);
        u.enabled = false;
        e.Brain.enabled = false;
        c.navSystem.ResetCoverCounters();
        Physics.SyncTransforms();
        Check(u.IsOccludedByCover(e) && u.IsScreenedBySmoke(e),
            $"T8.1: cover and screen both sit on the same line ({cover.name} + {screen8.name})");
        var s8 = u.FireToward(e.AimPoint);
        for (int f = 0; f < 240 && !s8.Finished; f++) s8.Step(1f / 60f);
        Check(s8.LastHit == cover.name && cover.shellsBlocked == 1 && Mathf.Approximately(e.health, e.maxHealth),
            $"T8.2: the shell was still intercepted by the physical cover, not the smoke (lastHit={s8.LastHit}, blocked={cover.shellsBlocked}, enemy hp={e.health:F0})");
        Check(screen8 && SmokeSystem.ActiveCount() > 0 && c.navSystem.GetTotalShellsBlocked() == 1,
            "T8.3: an active screen added no interception of its own to the cover counter");

        // --- T9 (contract test 8): normal battle still fights, and 6C cover behaviour is untouched ---
        c.ResetRange();
        SmokeSystem.ClearAll();
        mission.ReinforcementsEnabled = true;
        mission.SimulationEnabled = true;
        c.enabled = true;
        foreach (var t in c.tanks) { t.enabled = true; t.AutoCombatEnabled = true; }
        foreach (var en in c.Enemies) { en.Brain.enabled = true; en.Brain.huntEnabled = true; }
        Physics.SyncTransforms();
        int shotsBeforeBattle = TotalPlayerShots();
        // The hunting brains need a march south before the two lines are inside 65 m of each other.
        float battleWindow = Time.time + 30f;
        while (TotalPlayerShots() == shotsBeforeBattle && Time.time < battleWindow) yield return null;
        Check(TotalPlayerShots() > shotsBeforeBattle,
            $"T9.1: untouched mission battle still shoots on its own (shots {shotsBeforeBattle} -> {TotalPlayerShots()})");
        int grenadesBeforeDemo = AirborneGrenades();
        foreach (var t in c.tanks) if (t) t.reloadRemaining = 0f; // the demo obeys the same loading cadence as a real throw
        mission.TriggerSmokeDemo();
        Check(AirborneGrenades() > grenadesBeforeDemo, "T9.2: the one-click 6D smoke demo throws during a live battle");
        yield return null; yield return null;
        var battleZone = StepAllToBurst();
        Check(battleZone && mission.SmokeScreenCount >= 1, $"T9.3: battle threw a live screen over the ground it picked ({mission.SmokeScreenCount} active)");
        float afterScreen = Time.time + 4f;
        while (Time.time < afterScreen) yield return null;
        int shotsDuringScreen = TotalPlayerShots();
        float battleWindow2 = Time.time + 9f;
        while (mission.SmokeScreenCount > 0 && Time.time < battleWindow2) yield return null;
        int shotsAfterClear = TotalPlayerShots();
        float resumed = Time.time + 5f;
        while (TotalPlayerShots() == shotsAfterClear && Time.time < resumed) yield return null;
        Check(mission.SmokeScreenCount == 0 && TotalPlayerShots() > shotsAfterClear,
            $"T9.4: battle resumes once the screen lifts (shots {shotsDuringScreen} -> {TotalPlayerShots()}, screens left={mission.SmokeScreenCount})");
        Check(c.navSystem.GetTacticalCovers().Count == 3 && TankController.BuildStamp.Contains("6D"),
            $"T9.5: 6C covers still deployed and the build stamp advanced ({TankController.BuildStamp})");
        mission.TriggerCoverDemo();
        yield return null; yield return null;
        Check(mission.CoverDemoStep == 1, "T9.6: 6C cover demo still runs after the 6D changes (regression)");

        // --- T10: the actual input chain (selection hint, range clamp, reload cadence, G at the mouse point) ---
        IsolatePair(u, e);
        PlacePair(u, e, SouthSpot, NorthSpot);
        u.enabled = false;
        e.Brain.enabled = false;
        c.ClearSelection();
        Check(!mission.ThrowSmokeAt(new Vector3(36f, 0f, 56f)) && mission.SmokeScreenCount == 0 &&
            mission.Reason.Contains("Select a tank"), $"T10.1: with no selection the throw is refused with a hint (\"{mission.Reason}\")");
        c.selectedTanks.Add(u);
        u.SetSelected(true);
        u.reloadRemaining = 2f;
        Check(!mission.ThrowSmokeAt(ScreenCenter) && mission.Reason.Contains("cannot throw yet"),
            $"T10.2: throw obeys the gun loading cadence (\"{mission.Reason}\")");
        u.reloadRemaining = 0f;
        // Measured down the open east lane: the grenade is a physical body (only its own thrower is ignored),
        // so a northward ring-edge order would burst on the enemy hull standing in front of that point.
        Check(mission.ThrowSmokeAt(new Vector3(36f + 120f, 0f, 32f)) && mission.Reason.Contains("ring edge"),
            $"T10.3: a 120 m point is pulled back to the 40 m throw ring (\"{mission.Reason}\")");
        var clamped = StepAllToBurst();
        Check(clamped && Vector2.Distance(new Vector2(clamped.Center.x, clamped.Center.z), new Vector2(76f, 32f)) < 2f,
            $"T10.4: clamped screen landed on the ring edge where ordered ({(clamped ? clamped.Center.ToString() : "none")})");
        SmokeSystem.ClearAll();
        u.reloadRemaining = 0f;
        Vector3 aimGround = new Vector3(36f, 0f, 56f);
        Vector2 screenPoint = c.view ? c.view.WorldToScreenPoint(aimGround) : Vector2.zero;
        Debug.Log($"[STAGE6D INPUT] screen={Screen.width}x{Screen.height} rect={c.view.pixelRect} pick={aimGround} -> {screenPoint}");
        InputSystem.QueueStateEvent(mouse, new MouseState { position = screenPoint });
        yield return null;
        InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.G));
        yield return null; yield return null;
        InputSystem.QueueStateEvent(keyboard, new KeyboardState());
        float gWindow = Time.time + 1.5f;
        while (AirborneGrenades() == 0 && mission.SmokeScreenCount == 0 && Time.time < gWindow) yield return null;
        Check(AirborneGrenades() + mission.SmokeScreenCount > 0, $"T10.5: pressing G at the mouse point reached the throw (reason=\"{mission.Reason}\")");
        var gZone = StepAllToBurst();
        Check(gZone && Vector2.Distance(new Vector2(gZone.Center.x, gZone.Center.z), new Vector2(aimGround.x, aimGround.z)) < 3f,
            $"T10.6: G threw the screen at the picked ground point (centre={(gZone ? gZone.Center.ToString() : "none")}, asked={aimGround})");

        // --- T11: the screen never damages anything and never becomes a target ---
        Shootable hitAsTarget = null;
        foreach (var z in SmokeSystem.Zones)
        {
            if (z) hitAsTarget = z.GetComponent<Shootable>();
        }
        Check(hitAsTarget == null, "T11.1: a smoke screen is not shootable, so no unit can target or damage it");
        float hpT11 = e.health, hpU11 = u.health;
        u.enabled = true;
        u.reloadRemaining = 0f;
        var straight = u.FireToward(e.AimPoint);
        for (int f = 0; f < 300 && !straight.Finished; f++) straight.Step(1f / 60f);
        Check(straight.Finished && e.health < hpT11 && u.health == hpU11 &&
            !straight.LastHit.StartsWith("Smoke") && AirborneShells() == 0,
            $"T11.2: with a screen between them a shell still reached the target (finished={straight.Finished} " +
            $"lastHit={straight.LastHit} enemy hp={hpT11:F0}->{e.health:F0} tank hp={hpU11:F0}->{u.health:F0} airborne={AirborneShells()})");
    }

    static int AirborneGrenades()
    {
        int n = 0;
        foreach (var g in Object.FindObjectsByType<SmokeGrenade>(FindObjectsSortMode.None)) if (g && !g.Finished) n++;
        return n;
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
        c.view.transform.LookAt(new Vector3(36f, 0f, 48f));
        for (int i = 0; i < 10; i++) yield return null;
        float bottom = Mathf.Clamp(OutpostMission.HudHeight * Mathf.Max(1f, Screen.height / 900f) / Mathf.Max(1f, Screen.height), 0f, 0.5f);
        c.view.rect = new Rect(0f, bottom, 1f, 1f - bottom);

        // Scripted fixture in the open east lane: one friendly tank facing one enemy with nothing physical between
        // them, so every occlusion in these frames can only come from smoke.
        var lead = c.tanks[0];
        var foe = c.Enemies[0];
        for (int i = 1; i < c.tanks.Count; i++) c.tanks[i].enabled = false;
        for (int i = 1; i < c.Enemies.Length; i++)
        {
            c.Enemies[i].Brain.enabled = false;
            c.Enemies[i].transform.position = new Vector3(-135f, 0f, -90f + i * 20f);
        }
        mission.ReinforcementsEnabled = false;
        PlacePair(lead, foe, SouthSpot, NorthSpot);
        foe.Brain.huntEnabled = true;
        lead.enabled = true;
        foe.Brain.enabled = true;
        c.enabled = true;
        bool showedScreen = false, showedPassthrough = false, showedRestore = false;

        // 1. Battle before the screen: both sides engaged down the lane.
        Time.timeScale = 1f;
        float engageWindow = Time.time + 5f;
        while ((lead.ShotsFired == 0 || foe.Brain.ShotsFired == 0) && Time.time < engageWindow) yield return null;
        yield return null;
        c.view.rect = new Rect(0f, bottom, 1f, 1f - bottom);
        for (int i = 0; i < 4; i++) yield return null;
        ScreenCapture.CaptureScreenshot(Output + "stage6d-01-firefight.png");
        for (int i = 0; i < 8; i++) yield return null;
        Debug.Log($"[STAGE6D VISUAL] 1 firefight: radar={lead.RadarAlert} our shots={lead.ShotsFired} enemy shots={foe.Brain.ShotsFired} screens={mission.SmokeScreenCount}");

        // 2. The screen goes up between them: both sides lose the line, no new shots.
        lead.reloadRemaining = 0f;
        mission.ThrowSmokeAt(ScreenCenter, lead);
        float burstWindow = Time.time + 3f;
        while (mission.SmokeScreenCount == 0 && Time.time < burstWindow) yield return null;
        float blindWindow = Time.time + 1f;
        while (lead.SmokeScreenedEnemyCount == 0 && Time.time < blindWindow) yield return null;
        Time.timeScale = 0f;
        c.view.rect = new Rect(0f, bottom, 1f, 1f - bottom);
        for (int i = 0; i < 6; i++) yield return null;
        ScreenCapture.CaptureScreenshot(Output + "stage6d-02-screen-up.png");
        for (int i = 0; i < 8; i++) yield return null;
        showedScreen = mission.SmokeScreenCount == 1 && lead.SmokeScreenedEnemyCount >= 1 && !lead.RadarAlert && foe.Brain.IsScreenedBySmoke(lead);
        Debug.Log($"[STAGE6D VISUAL] 2 screen up: screens={mission.SmokeScreenCount} our screened={lead.SmokeScreenedEnemyCount} radar={lead.RadarAlert} enemy blind={foe.Brain.IsScreenedBySmoke(lead)}");

        // 3. Proof of passthrough: a tank ordered straight through the cloud keeps driving.
        // An attack-move (not a plain move) is used because a plain move legitimately outranks auto-acquisition,
        // which would hide the reacquisition in frame 4.
        Time.timeScale = 1f;
        lead.CommandAttackMove(new Vector3(36f, 0f, 70f));
        float driveWait = Time.time + 1.6f;
        while (Time.time < driveWait) yield return null;
        Time.timeScale = 0f;
        c.view.rect = new Rect(0f, bottom, 1f, 1f - bottom);
        for (int i = 0; i < 6; i++) yield return null;
        ScreenCapture.CaptureScreenshot(Output + "stage6d-03-driving-through.png");
        for (int i = 0; i < 8; i++) yield return null;
        showedPassthrough = SmokeSystem.ZoneAt(lead.transform.position) != null && lead.HasMoveOrder && lead.UnstuckCount == 0;
        Debug.Log($"[STAGE6D VISUAL] 3 passthrough: inside cloud={SmokeSystem.ZoneAt(lead.transform.position) != null} pos={lead.transform.position} unstuck={lead.UnstuckCount} order held={lead.HasMoveOrder}");

        // 4. Screens dissipated and the battle picked the live targets back up.
        Time.timeScale = 1f;
        float clearWait = Time.time + 11f;
        while (mission.SmokeScreenCount > 0 && Time.time < clearWait) yield return null;
        float reacquire = Time.time + 2f;
        while (lead.AttackTarget != foe && Time.time < reacquire) yield return null;
        Time.timeScale = 0f;
        c.view.rect = new Rect(0f, bottom, 1f, 1f - bottom);
        for (int i = 0; i < 6; i++) yield return null;
        ScreenCapture.CaptureScreenshot(Output + "stage6d-04-cleared-lock.png");
        for (int i = 0; i < 8; i++) yield return null;
        showedRestore = mission.SmokeScreenCount == 0 && lead.RadarAlert && lead.AttackTarget == foe;
        Debug.Log($"[STAGE6D VISUAL] 4 cleared: screens={mission.SmokeScreenCount} radar={lead.RadarAlert} target={(lead.AttackTarget ? lead.AttackTarget.name : "none")}");
        Check(showedScreen && showedPassthrough && showedRestore,
            $"the captured frames actually show the three claims (screen={showedScreen}, passthrough={showedPassthrough}, restore={showedRestore})");

        // 5. Clean restart with Backspace.
        Time.timeScale = 1f;
        c.ResetRange();
        c.enabled = false;
        mission.SimulationEnabled = false;
        Time.timeScale = 0f;
        c.view.rect = new Rect(0f, bottom, 1f, 1f - bottom);
        for (int i = 0; i < 8; i++) yield return null;
        ScreenCapture.CaptureScreenshot(Output + "stage6d-05-restart.png");
        for (int i = 0; i < 12; i++) yield return null;

        Check(mission.SmokeScreenCount == 0 && c.tanks.Count == 3, "visual reset leaves no smoke behind");
        Debug.Log($"[STAGE6D VISUAL] Game view {Screen.width}x{Screen.height}, camera pixelRect={c.view.pixelRect}");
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
            SmokeSystem.ClearAll();
            if (c) { c.ResetRange(); c.enabled = true; }
            if (mission) { mission.ReinforcementsEnabled = true; mission.SimulationEnabled = true; }
        }
        Result = result;
        report.Add(result);
        File.WriteAllText(Output + (visual ? "stage6d-visual-result.txt" : "stage6d-play-result.txt"), string.Join("\n", report));
        Debug.Log("[STAGE6D RESULT] " + result);
        ending = true;
        EditorApplication.isPlaying = false;
    }
}
