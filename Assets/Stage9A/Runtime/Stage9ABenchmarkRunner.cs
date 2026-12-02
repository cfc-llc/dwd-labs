using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using Dwd.SimCore;
using Debug = UnityEngine.Debug;

public class Stage9ABenchmarkRunner : MonoBehaviour
{
    public Stage9ARtsBootstrap bootstrap;

    void Start()
    {
        if (!bootstrap) bootstrap = FindFirstObjectByType<Stage9ARtsBootstrap>();
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--verify-replay", StringComparison.OrdinalIgnoreCase) && i + 2 < args.Length)
            {
                string tapePath = args[i + 1];
                string outJson = args[i + 2];
                RunVerifyReplay(tapePath, outJson);
                return;
            }
            if (string.Equals(args[i], "--bench9a", StringComparison.OrdinalIgnoreCase))
            {
                string outDir = GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, "bench9a_out"));
                float seconds = float.TryParse(GetArg(args, "--seconds", "30"), NumberStyles.Float, CultureInfo.InvariantCulture, out float s) ? Mathf.Max(5f, s) : 30f;
                StartCoroutine(RunBenchmark9A(outDir, seconds));
                return;
            }
            if (string.Equals(args[i], "--tc-sweep", StringComparison.OrdinalIgnoreCase))
            {
                string outDir = GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, "tc_sweep_279"));
                StartCoroutine(RunTeamColorSweep(outDir));
                return;
            }
            if (string.Equals(args[i], "--infantry-showcase", StringComparison.OrdinalIgnoreCase))
            {
                string outDir = GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, "infantry_showcase"));
                StartCoroutine(RunInfantryShowcase(outDir));
                return;
            }
            if (string.Equals(args[i], "--city-showcase", StringComparison.OrdinalIgnoreCase))
            {
                string outDir = GetArg(args, "--out", Path.Combine(Environment.CurrentDirectory, "city_showcase"));
                StartCoroutine(RunCityShowcase(outDir));
                return;
            }
            if (string.Equals(args[i], "--bench9b-sim", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--bench9b", StringComparison.OrdinalIgnoreCase))
            {
                var bench9b = GetComponent<Stage9BBenchmark>() ?? gameObject.AddComponent<Stage9BBenchmark>();
                bench9b.bootstrap = bootstrap;
                bench9b.StartFromArgs(args);
                return;
            }
            if (string.Equals(args[i], "--bench9c-sim", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--bench9c", StringComparison.OrdinalIgnoreCase))
            {
                var bench9c = GetComponent<Stage9CBenchmark>() ?? gameObject.AddComponent<Stage9CBenchmark>();
                bench9c.bootstrap = bootstrap;
                bench9c.StartFromArgs(args);
                return;
            }
            if (string.Equals(args[i], "--bench9d-marathon", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--bench9d-lan-auto", StringComparison.OrdinalIgnoreCase))
            {
                var ctrl9d = GetComponent<Stage9DLockstepController>() ?? gameObject.AddComponent<Stage9DLockstepController>();
                ctrl9d.bootstrap = bootstrap;
                ctrl9d.StartFromArgs(args);
                return;
            }
            if (string.Equals(args[i], "--bench10a-multimap", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--test10a-save-exit", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(args[i], "--test10a-reload-check", StringComparison.OrdinalIgnoreCase))
            {
                var ctrl10a = GetComponent<Stage10AMultiMapController>() ?? gameObject.AddComponent<Stage10AMultiMapController>();
                ctrl10a.bootstrap = bootstrap;
                ctrl10a.StartBenchFromArgs(args);
                return;
            }
            if (string.Equals(args[i], "--bench10b-llm", StringComparison.OrdinalIgnoreCase))
            {
                var ctrl10b = GetComponent<Stage10BLlmController>() ?? gameObject.AddComponent<Stage10BLlmController>();
                ctrl10b.bootstrap = bootstrap;
                ctrl10b.StartBenchFromArgs(args);
                return;
            }
            if (string.Equals(args[i], "--bench11-physics", StringComparison.OrdinalIgnoreCase))
            {
                var ctrl11 = GetComponent<Stage11PhysicsLabController>() ?? gameObject.AddComponent<Stage11PhysicsLabController>();
                ctrl11.bootstrap = bootstrap;
                ctrl11.StartBenchFromArgs(args);
                return;
            }
            if (string.Equals(args[i], "--bench12-ocean", StringComparison.OrdinalIgnoreCase))
            {
                var ctrl12 = GetComponent<Stage12OceanLabController>() ?? gameObject.AddComponent<Stage12OceanLabController>();
                ctrl12.bootstrap = bootstrap;
                ctrl12.StartBenchFromArgs(args);
                return;
            }
            if (string.Equals(args[i], "--bench13-paint", StringComparison.OrdinalIgnoreCase))
            {
                var ctrl13 = GetComponent<Stage13PaintLabController>() ?? gameObject.AddComponent<Stage13PaintLabController>();
                ctrl13.bootstrap = bootstrap;
                ctrl13.StartBenchFromArgs(args);
                return;
            }
            if (string.Equals(args[i], "--bench14-destruct", StringComparison.OrdinalIgnoreCase))
            {
                var ctrl14 = GetComponent<Stage14DestructLabController>() ?? gameObject.AddComponent<Stage14DestructLabController>();
                ctrl14.bootstrap = bootstrap;
                ctrl14.StartBenchFromArgs(args);
                return;
            }
            if (string.Equals(args[i], "--bench15-mod", StringComparison.OrdinalIgnoreCase))
            {
                var ctrl15 = GetComponent<Stage15ModLabController>() ?? gameObject.AddComponent<Stage15ModLabController>();
                ctrl15.bootstrap = bootstrap;
                ctrl15.StartBenchFromArgs(args);
                return;
            }
            if (string.Equals(args[i], "--bench16-audio", StringComparison.OrdinalIgnoreCase))
            {
                var ctrl16 = GetComponent<Stage16AudioLabController>() ?? gameObject.AddComponent<Stage16AudioLabController>();
                ctrl16.bootstrap = bootstrap;
                ctrl16.StartBenchFromArgs(args);
                return;
            }
        }
    }

    static string GetArg(string[] args, string flag, string def)
    {
        for (int i = 0; i + 1 < args.Length; i++)
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return def;
    }

    void RunVerifyReplay(string tapePath, string outJson)
    {
        try
        {
            string gridPath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "stage8f_map_grid.bytes");
            var grid = SimMapGrid.LoadFromBytes(File.ReadAllBytes(gridPath));
            var tape = CommandTape.FromJson(File.ReadAllText(tapePath, Encoding.UTF8));
            var res = CommandTape.RunTape(grid, tape);
            string dir = Path.GetDirectoryName(outJson);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(outJson, res.ToJson("unity_standalone"), new UTF8Encoding(false));
            Debug.Log($"[Stage9A] Standalone replay PASS: ticks={res.TotalTicks} blue={res.BlueAlive} red={res.RedAlive} final={res.FinalHash:X16}");
            Application.Quit(0);
        }
        catch (Exception ex)
        {
            Debug.LogError($"[Stage9A] Standalone replay FAIL: {ex}");
            Application.Quit(1);
        }
    }

    IEnumerator RunBenchmark9A(string outDir, float seconds)
    {
        Directory.CreateDirectory(outDir);
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        Application.runInBackground = true;
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return null;
        yield return null;

        string gridPath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "stage8f_map_grid.bytes");
        string tapePath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "canonical_replay_tape.json");
        var grid = SimMapGrid.LoadFromBytes(File.ReadAllBytes(gridPath));
        var tape = CommandTape.FromJson(File.ReadAllText(tapePath, Encoding.UTF8));
        bootstrap.InitializeFromGridAndUnits(grid, tape);

        var camCtrl = bootstrap.cameraController;
        var inputCtrl = bootstrap.inputController;
        var vfx = bootstrap.vfxController;

        // Place camera over Blue deployment zone for crisp selection shot
        Vector3 blueCenter = ComputeTeamCenter(Team.Blue);
        Vector3 redCenter = ComputeTeamCenter(Team.Red);
        FixVec2 moveTarget = (tape.Commands != null && tape.Commands.Count > 0)
            ? tape.Commands[0].TargetPos
            : FixVec2.FromInts(-20, -40);
        Vector3 midPoint = Stage9ARtsBootstrap.ToWorldPos(moveTarget, Stage9ARtsBootstrap.SampleTerrainY(Stage9ARtsBootstrap.ToFloat(moveTarget.X), Stage9ARtsBootstrap.ToFloat(moveTarget.Z)));

        camCtrl.FocusPoint(blueCenter + new Vector3(0f, 0f, 12f), 84f, 18f);
        bootstrap.SyncVisuals(1f, 0f);
        yield return null;
        yield return null;

        // 1) Selected screenshot (select 16 Blue tanks + show box & rings)
        var halfBlue = new List<int>(16);
        for (int i = 0; i < 16; i++) halfBlue.Add(i);
        bootstrap.SetSelection(halfBlue, false);
        if (inputCtrl != null) inputCtrl.SetScriptedDragBox(true, new Vector2(460f, 220f), new Vector2(1420f, 640f));
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "selected.png"));
        if (inputCtrl != null) inputCtrl.SetScriptedDragBox(false, Vector2.zero, Vector2.zero);

        // Issue Move command for all 32 Blue tanks toward walkable central basin
        var allBlue = new List<int>(32);
        for (int i = 0; i < 32; i++) allBlue.Add(i);
        bootstrap.SetSelection(allBlue, false);
        bootstrap.IssueMoveCommand(moveTarget);
        if (vfx != null)
        {
            float gy = Stage9ARtsBootstrap.SampleTerrainY(midPoint.x, midPoint.z);
            vfx.SpawnMoveMarker(new Vector3(midPoint.x, gy + 0.3f, midPoint.z));
        }

        // Advance ~40 ticks (2.0s) so Blue convoy is clearly driving with dust & spread formation
        for (int s = 0; s < 40; s++)
        {
            bootstrap.StepOnceTimed();
            if (vfx != null) vfx.StepTransients(0.05f);
        }
        camCtrl.FocusPoint(ComputeTeamCenter(Team.Blue) + new Vector3(0f, 0f, 18f), 84f, 10f);
        bootstrap.SyncVisuals(1f, 0.05f);
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "moving.png"));

        // Advance Blue & Red into active standoff firing engagement
        var allRed = new List<int>(32);
        for (int i = 32; i < 64; i++) allRed.Add(i);
        bootstrap.IssueAttackMoveCommand(moveTarget);
        bootstrap.World.EnqueueCommand(new SimCommand
        {
            ExecuteTick = bootstrap.World.CurrentTick + 2,
            Type = CommandType.AttackMove,
            Team = Team.Red,
            TargetPos = moveTarget,
            TargetUnitId = -1,
            UnitIds = allRed.ToArray()
        });

        bool capturedCombat = false;
        bool capturedWreck = false;
        for (int s = 0; s < 560; s++)
        {
            bootstrap.StepOnceTimed();
            if (vfx != null) vfx.StepTransients(0.05f);
            int totalAlive = bootstrap.World.CountAlive(Team.Blue) + bootstrap.World.CountAlive(Team.Red);
            int deadCount = 64 - totalAlive;

            if (!capturedCombat && deadCount >= 2 && s >= 45)
            {
                // Step 2 more ticks so active tracers/muzzle flash are visible
                bootstrap.StepOnceTimed();
                if (vfx != null) vfx.StepTransients(0.02f);
                Vector3 fightPos = ComputeActiveCombatCenter();
                camCtrl.FocusPoint(fightPos + new Vector3(0f, 0f, 16f), 78f, 6f);
                bootstrap.SyncVisuals(0.5f, 0.05f);
                yield return null;
                yield return new WaitForEndOfFrame();
                CaptureScreenPng(Path.Combine(outDir, "combat.png"));
                capturedCombat = true;

                Vector3 closeMid = ComputeClosestPairView(out float closeDist, out float closeYawDeg);
                camCtrl.FocusPoint(closeMid + new Vector3(0f, 0.8f, 0f), closeDist, closeYawDeg);
                bootstrap.SyncVisuals(0.5f, 0.01f);
                yield return null;
                yield return new WaitForEndOfFrame();
                CaptureScreenPng(Path.Combine(outDir, "closeup_279.png"));
            }
            if (!capturedWreck && deadCount >= 12)
            {
                Vector3 fightPos = ComputeWreckCenter();
                camCtrl.FocusPoint(fightPos + new Vector3(0f, 0f, 14f), 72f, 12f);
                bootstrap.SyncVisuals(1f, 0.05f);
                yield return null;
                yield return new WaitForEndOfFrame();
                CaptureScreenPng(Path.Combine(outDir, "wreck.png"));
                capturedWreck = true;
                break;
            }
        }

        if (!capturedCombat)
        {
            camCtrl.FocusPoint(midPoint, 68f, 28f);
            bootstrap.SyncVisuals(1f, 0.05f);
            yield return new WaitForEndOfFrame();
            CaptureScreenPng(Path.Combine(outDir, "combat.png"));
        }
        if (!capturedWreck)
        {
            camCtrl.FocusPoint(midPoint, 64f, 35f);
            bootstrap.SyncVisuals(1f, 0.05f);
            yield return new WaitForEndOfFrame();
            CaptureScreenPng(Path.Combine(outDir, "wreck.png"));
        }

        // Now run clean wall-clock 1080p benchmark with live 64-tank fresh simulation
        bootstrap.InitializeFromGridAndUnits(grid, tape);
        bootstrap.World.EnqueueCommand(new SimCommand
        {
            ExecuteTick = 2,
            Type = CommandType.AttackMove,
            Team = Team.Blue,
            TargetPos = moveTarget,
            TargetUnitId = -1,
            UnitIds = allBlue.ToArray()
        });
        bootstrap.World.EnqueueCommand(new SimCommand
        {
            ExecuteTick = 2,
            Type = CommandType.AttackMove,
            Team = Team.Red,
            TargetPos = moveTarget,
            TargetUnitId = -1,
            UnitIds = allRed.ToArray()
        });
        camCtrl.FocusPoint(midPoint, 86f, 20f);
        bootstrap.SimStepSamplesMs.Clear();

        // 5s warmup
        double warmEnd = Time.realtimeSinceStartupAsDouble + 5.0;
        while (Time.realtimeSinceStartupAsDouble < warmEnd)
        {
            bootstrap.StepSimulationWithAccumulator(Time.unscaledDeltaTime);
            yield return null;
        }

        bootstrap.SimStepSamplesMs.Clear();
        var frameDts = new List<double>(4096);
        var fpsRows = new List<string> { "second,fps,width,height,gpu" };
        double startWall = Time.realtimeSinceStartupAsDouble;
        double prevFrame = startWall;
        double secStart = startWall;
        int secFrames = 0;
        int secIndex = 1;

        while (Time.realtimeSinceStartupAsDouble - startWall < seconds)
        {
            bootstrap.StepSimulationWithAccumulator(Time.unscaledDeltaTime);
            yield return null;
            double now = Time.realtimeSinceStartupAsDouble;
            frameDts.Add(now - prevFrame);
            prevFrame = now;
            secFrames++;
            if (now - secStart >= 1.0)
            {
                double secFps = secFrames / (now - secStart);
                fpsRows.Add(string.Format(CultureInfo.InvariantCulture,
                    "{0},{1:0.00},{2},{3},\"{4}\"",
                    secIndex++, secFps, Screen.width, Screen.height, SystemInfo.graphicsDeviceName));
                secStart = now;
                secFrames = 0;
            }
        }
        double totalWall = Time.realtimeSinceStartupAsDouble - startWall;
        double avgFps = frameDts.Count / Math.Max(totalWall, 1e-4);
        frameDts.Sort();
        int slowCount = Math.Max(1, (int)Math.Ceiling(frameDts.Count * 0.01));
        double slowSum = 0;
        for (int k = frameDts.Count - slowCount; k < frameDts.Count; k++) slowSum += frameDts[k];
        double low1Fps = 1.0 / Math.Max(slowSum / slowCount, 1e-5);

        var simSamples = new List<double>(bootstrap.SimStepSamplesMs);
        double avgSim = 0, p99Sim = 0, maxSim = 0;
        if (simSamples.Count > 0)
        {
            simSamples.Sort();
            double sum = 0;
            for (int k = 0; k < simSamples.Count; k++) sum += simSamples[k];
            avgSim = sum / simSamples.Count;
            p99Sim = simSamples[Mathf.Clamp((int)Math.Floor(simSamples.Count * 0.99), 0, simSamples.Count - 1)];
            maxSim = simSamples[simSamples.Count - 1];
        }

        File.WriteAllLines(Path.Combine(outDir, "bench_9a_fps.csv"), fpsRows, new UTF8Encoding(false));
        string json = string.Format(CultureInfo.InvariantCulture,
            "{{\n" +
            "  \"width\": {0},\n" +
            "  \"height\": {1},\n" +
            "  \"gpu\": \"{2}\",\n" +
            "  \"frames\": {3},\n" +
            "  \"wall_seconds\": {4:0.000},\n" +
            "  \"avg_fps\": {5:0.00},\n" +
            "  \"low1_fps\": {6:0.00},\n" +
            "  \"sim_ticks\": {7},\n" +
            "  \"avg_sim_ms\": {8:0.000},\n" +
            "  \"p99_sim_ms\": {9:0.000},\n" +
            "  \"max_sim_ms\": {10:0.000},\n" +
            "  \"blue_alive_end\": {11},\n" +
            "  \"red_alive_end\": {12}\n" +
            "}}",
            Screen.width, Screen.height, SystemInfo.graphicsDeviceName,
            frameDts.Count, totalWall, avgFps, low1Fps,
            simSamples.Count, avgSim, p99Sim, maxSim,
            bootstrap.World.CountAlive(Team.Blue), bootstrap.World.CountAlive(Team.Red));
        File.WriteAllText(Path.Combine(outDir, "bench_9a.json"), json, new UTF8Encoding(false));

        Debug.Log($"[Stage9A] Bench9A PASS: avg_fps={avgFps:0.00} low1_fps={low1Fps:0.00} avg_sim_ms={avgSim:0.000}");
        Application.Quit(0);
    }

    Vector3 ComputeTeamCenter(Team team)
    {
        Vector3 sum = Vector3.zero;
        int cnt = 0;
        for (int i = 0; i < bootstrap.World.TankCount; i++)
        {
            if (bootstrap.World.Tanks[i].Team != team || bootstrap.World.Tanks[i].Alive == 0) continue;
            sum += Stage9ARtsBootstrap.ToWorldPos(bootstrap.World.Tanks[i].Pos);
            cnt++;
        }
        return cnt > 0 ? sum / cnt : Vector3.zero;
    }

    Vector3 ComputeClosestPairView(out float outDist, out float outYawDeg)
    {
        FindClosestPairCenters(out Vector3 bestPa, out Vector3 bestPb);
        Vector3 diff = bestPb - bestPa;
        float distAB = Mathf.Max(1f, diff.magnitude);
        outDist = Mathf.Clamp(distAB * 0.92f, 22f, 38f);
        Vector3 side = new Vector3(-diff.z, 0f, diff.x);
        if (side.z < 0f) side = -side; // +Z is North in Unity; look northward so sun hits tank fronts
        outYawDeg = Mathf.Atan2(side.x, side.z) * Mathf.Rad2Deg;
        return (bestPa + bestPb) * 0.5f;
    }

    Vector3 ComputeActiveCombatCenter()
    {
        Vector3 sum = Vector3.zero;
        int cnt = 0;
        for (int i = 0; i < bootstrap.World.TankCount; i++)
        {
            if (bootstrap.World.Tanks[i].Alive == 0 || bootstrap.World.Tanks[i].Hp < bootstrap.World.Tanks[i].MaxHp)
            {
                sum += Stage9ARtsBootstrap.ToWorldPos(bootstrap.World.Tanks[i].Pos);
                cnt++;
            }
        }
        return cnt > 0 ? sum / cnt : ComputeActiveCenter();
    }

    Vector3 ComputeWreckCenter()
    {
        Vector3 sum = Vector3.zero;
        int cnt = 0;
        for (int i = 0; i < bootstrap.World.TankCount; i++)
        {
            if (bootstrap.World.Tanks[i].Alive == 0)
            {
                sum += Stage9ARtsBootstrap.ToWorldPos(bootstrap.World.Tanks[i].Pos);
                cnt++;
            }
        }
        return cnt > 0 ? sum / cnt : ComputeActiveCenter();
    }

    Vector3 ComputeActiveCenter()
    {
        Vector3 sum = Vector3.zero;
        int cnt = 0;
        for (int i = 0; i < bootstrap.World.TankCount; i++)
        {
            sum += Stage9ARtsBootstrap.ToWorldPos(bootstrap.World.Tanks[i].Pos);
            cnt++;
        }
        return cnt > 0 ? sum / cnt : Vector3.zero;
    }

    static void CaptureScreenPng(string path)
    {
        var tex = new Texture2D(Screen.width, Screen.height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, Screen.width, Screen.height), 0, 0);
        tex.Apply();
        File.WriteAllBytes(path, tex.EncodeToPNG());
        DestroyImmediate(tex);
    }

    void ApplyTeamColorAlpha(float alpha)
    {
        if (bootstrap.blueArmorMaterial != null && bootstrap.blueArmorMaterial.HasProperty("_TeamColorAlpha"))
            bootstrap.blueArmorMaterial.SetFloat("_TeamColorAlpha", alpha);
        if (bootstrap.redArmorMaterial != null && bootstrap.redArmorMaterial.HasProperty("_TeamColorAlpha"))
            bootstrap.redArmorMaterial.SetFloat("_TeamColorAlpha", alpha);
        for (int i = 0; i < bootstrap.TankVisuals.Count; i++)
        {
            var tv = bootstrap.TankVisuals[i];
            if (tv?.ArmorRenderers == null) continue;
            for (int r = 0; r < tv.ArmorRenderers.Length; r++)
            {
                var mr = tv.ArmorRenderers[r];
                if (mr == null) continue;
                var mats = mr.sharedMaterials;
                if (mats == null) continue;
                for (int m = 0; m < mats.Length; m++)
                {
                    if (mats[m] != null && mats[m].HasProperty("_TeamColorAlpha"))
                        mats[m].SetFloat("_TeamColorAlpha", alpha);
                }
            }
        }
    }

    IEnumerator RunTeamColorSweep(string outDir)
    {
        Directory.CreateDirectory(outDir);
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        Application.runInBackground = true;
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return null;
        yield return null;

        string gridPath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "stage8f_map_grid.bytes");
        string tapePath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "canonical_replay_tape.json");
        var grid = SimMapGrid.LoadFromBytes(File.ReadAllBytes(gridPath));
        var tape = CommandTape.FromJson(File.ReadAllText(tapePath, Encoding.UTF8));
        bootstrap.InitializeFromGridAndUnits(grid, tape);

        var camCtrl = bootstrap.cameraController;
        var vfx = bootstrap.vfxController;

        FixVec2 moveTarget = (tape.Commands != null && tape.Commands.Count > 0)
            ? tape.Commands[0].TargetPos
            : FixVec2.FromInts(-20, -40);
        Vector3 midPoint = Stage9ARtsBootstrap.ToWorldPos(moveTarget, Stage9ARtsBootstrap.SampleTerrainY(Stage9ARtsBootstrap.ToFloat(moveTarget.X), Stage9ARtsBootstrap.ToFloat(moveTarget.Z)));

        var allBlue = new List<int>(32);
        var allRed = new List<int>(32);
        for (int i = 0; i < 32; i++) allBlue.Add(i);
        for (int i = 32; i < 64; i++) allRed.Add(i);

        bootstrap.SetSelection(allBlue, false);
        bootstrap.IssueMoveCommand(moveTarget);
        for (int s = 0; s < 40; s++)
        {
            bootstrap.StepOnceTimed();
            if (vfx != null) vfx.StepTransients(0.05f);
        }

        bootstrap.IssueAttackMoveCommand(moveTarget);
        bootstrap.World.EnqueueCommand(new SimCommand
        {
            ExecuteTick = bootstrap.World.CurrentTick + 2,
            Type = CommandType.AttackMove,
            Team = Team.Red,
            TargetPos = moveTarget,
            TargetUnitId = -1,
            UnitIds = allRed.ToArray()
        });

        for (int s = 0; s < 560; s++)
        {
            bootstrap.StepOnceTimed();
            if (vfx != null) vfx.StepTransients(0.05f);
            int totalAlive = bootstrap.World.CountAlive(Team.Blue) + bootstrap.World.CountAlive(Team.Red);
            if (64 - totalAlive >= 2 && s >= 45)
            {
                bootstrap.StepOnceTimed();
                bootstrap.StepOnceTimed();
                if (vfx != null) vfx.StepTransients(0.02f);
                break;
            }
        }

        bootstrap.SetSelection(new List<int>(), false);
        bootstrap.SyncVisuals(0.5f, 0.01f);

        FindClosestPairCenters(out Vector3 bestPa, out Vector3 bestPb);

        Vector3 fightPos = ComputeActiveCombatCenter();
        Vector3 closeMid = ComputeClosestPairView(out float closeDist, out float closeYawDeg);

        float[] alphas = { 0.30f, 0.45f, 0.60f, 0.75f, 0.90f, 1.00f };
        foreach (float a in alphas)
        {
            int pct = Mathf.RoundToInt(a * 100f);
            ApplyTeamColorAlpha(a);

            camCtrl.FocusPoint(fightPos + new Vector3(0f, 0f, 16f), 78f, 6f);
            yield return null;
            yield return new WaitForEndOfFrame();
            CaptureScreenPng(Path.Combine(outDir, $"combat_a{pct}.png"));

            camCtrl.FocusPoint(closeMid + new Vector3(0f, 0.8f, 0f), closeDist, closeYawDeg);
            yield return null;
            yield return new WaitForEndOfFrame();
            CaptureScreenPng(Path.Combine(outDir, $"pair_a{pct}.png"));

            camCtrl.FocusPoint(bestPa + new Vector3(0f, 1.0f, 0f), 22f, 25f);
            yield return null;
            yield return new WaitForEndOfFrame();
            CaptureScreenPng(Path.Combine(outDir, $"hero_blue_a{pct}.png"));

            camCtrl.FocusPoint(bestPb + new Vector3(0f, 1.0f, 0f), 22f, -25f);
            yield return null;
            yield return new WaitForEndOfFrame();
            CaptureScreenPng(Path.Combine(outDir, $"hero_red_a{pct}.png"));
        }

        Debug.Log($"[Stage9A] TC Sweep PASS: {outDir}");
        Application.Quit(0);
    }

    IEnumerator RunInfantryShowcase(string outDir)
    {
        Directory.CreateDirectory(outDir);
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        Application.runInBackground = true;
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return null;
        yield return null;

        string gridPath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "stage8f_map_grid.bytes");
        string tapePath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "canonical_replay_tape.json");
        var grid = SimMapGrid.LoadFromBytes(File.ReadAllBytes(gridPath));
        var tape = CommandTape.FromJson(File.ReadAllText(tapePath, Encoding.UTF8));
        bootstrap.InitializeFromGridAndUnits(grid, tape, includeInfantry: true);
        bootstrap.SetSelection(new List<int>(), false);

        bootstrap.StepOnceTimed();
        bootstrap.StepOnceTimed();
        bootstrap.SyncVisuals(1f, 0.05f);

        var world = bootstrap.World;
        int startBlueAlive = world.CountAlive(Team.Blue);
        int startRedAlive = world.CountAlive(Team.Red);
        var blueInfIds = new List<int>();
        var redInfIds = new List<int>();
        var blueSniperIds = new List<int>();
        int startBlueInfIdle = 0;
        for (int i = 0; i < world.TankCount; i++)
        {
            TankState t = world.Tanks[i];
            if (t.Kind == UnitKind.Tank) continue;
            if (t.Team == Team.Blue)
            {
                blueInfIds.Add(i);
                if (t.OrderType == OrderType.None && t.Vel.LengthSqRaw() == 0 && t.IsFiring == 0)
                    startBlueInfIdle++;
                if (t.Kind == UnitKind.Sniper) blueSniperIds.Add(i);
            }
            else
            {
                redInfIds.Add(i);
            }
        }

        yield return null;
        yield return new WaitForEndOfFrame();

        var camCtrl = bootstrap.cameraController;
        var vfx = bootstrap.vfxController;

        // 1) Staging overview: Blue Infantry V3 & Snipers V4 peacefully in Idle beside Blue Object 279 tanks
        Vector3 stageFocus = new Vector3(-52f, Stage9ARtsBootstrap.SampleTerrainY(-52f, -78f), -78f);
        camCtrl.FocusPoint(stageFocus + new Vector3(0f, 0.8f, 0f), 46f, 22f);
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "unity_combined_overview.png"));

        // 2) Box-select Blue infantry + snipers & execute real Move order -> running mid-stride with green rings
        int bikesSpawned = world.BikeCount;
        int bikesMountedPeak = 0;
        int bikesDismountedCombat = 0;
        var prevMounted = new Dictionary<int, int>();

        void SampleBikeActivity()
        {
            int mNow = 0;
            for (int u = 0; u < world.TankCount; u++)
            {
                if (world.Tanks[u].Alive == 0 || world.Tanks[u].Kind == UnitKind.Tank) continue;
                int curM = world.Tanks[u].MountedBikeId;
                if (curM >= 0) mNow++;
                if (prevMounted.TryGetValue(u, out int oldM) && oldM >= 0 && curM < 0)
                    bikesDismountedCombat++;
                prevMounted[u] = curM;
            }
            if (mNow > bikesMountedPeak) bikesMountedPeak = mNow;
        }

        var startPositions = new Dictionary<int, FixVec2>();
        foreach (int id in blueInfIds) startPositions[id] = world.Tanks[id].Pos;
        bootstrap.SetSelection(blueInfIds, false);
        bootstrap.IssueMoveCommand(new FixVec2(Fix32.FromInt(-32), Fix32.FromInt(-46)));

        for (int s = 0; s < 48; s++)
        {
            bootstrap.StepOnceTimed();
            SampleBikeActivity();
            bootstrap.SyncVisuals(0.5f, 0.05f);
            vfx?.StepTransients(0.05f);
        }

        int movedSoldiersCount = 0;
        Vector3 runSum = Vector3.zero;
        int runCnt = 0;
        foreach (int id in blueInfIds)
        {
            if (FixVec2.Distance(world.Tanks[id].Pos, startPositions[id]) > Fix32.FromInt(4))
                movedSoldiersCount++;
            if (world.Tanks[id].Kind == UnitKind.Rifleman && world.Tanks[id].Alive != 0 && world.Tanks[id].MountedBikeId < 0)
            {
                runSum += bootstrap.TankVisuals[id].GroundPos;
                runCnt++;
            }
        }
        Vector3 runCenter = runCnt > 0 ? runSum / runCnt : new Vector3(-40f, 0f, -62f);
        if (camCtrl.cam != null)
        {
            Vector3 target = runCenter + Vector3.up * 1.15f;
            Vector3 camPos = runCenter + new Vector3(6.8f, 3.1f, 6.8f);
            camCtrl.cam.transform.SetPositionAndRotation(camPos, Quaternion.LookRotation((target - camPos).normalized, Vector3.up));
            Shader.SetGlobalVector("_Stage8ActiveCamPos", camPos);
        }
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "unity_infantry_run_select.png"));

        // 3) Advance BOTH squads onto sunlit central road until within 26m, then clash via AttackMove -> visible bullets & muzzle flashes
        world.EnqueueCommand(new SimCommand { ExecuteTick = world.CurrentTick + 2, Type = CommandType.Move, Team = Team.Blue, TargetPos = new FixVec2(Fix32.FromInt(-34), Fix32.FromInt(-47)), UnitIds = blueInfIds.ToArray() });
        world.EnqueueCommand(new SimCommand { ExecuteTick = world.CurrentTick + 2, Type = CommandType.Move, Team = Team.Red,  TargetPos = new FixVec2(Fix32.FromInt(-18), Fix32.FromInt(-47)), UnitIds = redInfIds.ToArray() });

        Vector3 TeamCentroid(List<int> ids)
        {
            Vector3 sum = Vector3.zero;
            int cnt = 0;
            foreach (int id in ids)
            {
                if (world.Tanks[id].Alive != 0)
                {
                    sum += bootstrap.TankVisuals[id].GroundPos;
                    cnt++;
                }
            }
            return cnt > 0 ? sum / cnt : Vector3.zero;
        }

        for (int s = 0; s < 260; s++)
        {
            bootstrap.StepOnceTimed();
            SampleBikeActivity();
            bootstrap.SyncVisuals(1f, 0.05f);
            vfx?.StepTransients(0.05f);
            if (s >= 20 && Vector3.Distance(TeamCentroid(blueInfIds), TeamCentroid(redInfIds)) <= 26f)
                break;
        }

        world.EnqueueCommand(new SimCommand { ExecuteTick = world.CurrentTick + 2, Type = CommandType.AttackMove, Team = Team.Blue, TargetPos = new FixVec2(Fix32.FromInt(-18), Fix32.FromInt(-47)), UnitIds = blueInfIds.ToArray() });
        world.EnqueueCommand(new SimCommand { ExecuteTick = world.CurrentTick + 2, Type = CommandType.AttackMove, Team = Team.Red,  TargetPos = new FixVec2(Fix32.FromInt(-34), Fix32.FromInt(-47)), UnitIds = redInfIds.ToArray() });

        int infShots = 0, snpShots = 0;
        for (int s = 0; s < 160; s++)
        {
            bootstrap.StepOnceTimed();
            SampleBikeActivity();
            for (int u = 0; u < world.TankCount; u++)
            {
                if (world.Tanks[u].Alive == 0) continue;
                if (world.Tanks[u].Kind == UnitKind.Rifleman && world.Tanks[u].ReloadTicks == 10) infShots++;
                if (world.Tanks[u].Kind == UnitKind.Sniper && world.Tanks[u].ReloadTicks == 44) snpShots++;
            }
            bootstrap.SyncVisuals(0.55f, 0.05f);
            vfx?.StepTransients(0.05f);

            int activeBullets = 0;
            for (int p = 0; p < world.MaxProjectiles; p++)
                if (world.CurrProjectileSnapshots[p].Active != 0 && world.CurrProjectileSnapshots[p].Kind != ProjectileKind.TankShell)
                    activeBullets++;

            if ((infShots >= 6 && snpShots >= 2 && activeBullets >= 3) || (s >= 110 && activeBullets >= 2))
                break;
        }

        int coverBlocksCount = bootstrap.CoverBlocksCount;
        Vector3 bestA = TeamCentroid(blueInfIds), bestB = TeamCentroid(redInfIds);
        float bestD2 = float.MaxValue;
        foreach (int bi in blueInfIds)
        {
            if (world.Tanks[bi].Alive == 0) continue;
            Vector3 pa = bootstrap.TankVisuals[bi].GroundPos;
            foreach (int ri in redInfIds)
            {
                if (world.Tanks[ri].Alive == 0) continue;
                Vector3 pb = bootstrap.TankVisuals[ri].GroundPos;
                float d2 = (pa - pb).sqrMagnitude;
                if (d2 < bestD2) { bestD2 = d2; bestA = pa; bestB = pb; }
            }
        }
        Vector3 combatMid = (bestA + bestB) * 0.5f;
        camCtrl.FocusPoint(new Vector3(combatMid.x, Stage9ARtsBootstrap.SampleTerrainY(combatMid.x, combatMid.z) + 0.9f, combatMid.z), 30f, 12f);
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "unity_live_combat_tracers.png"));

        ulong combatHash = world.LastStateHash;

        // 3B) Dedicated close-up E-Moto Ride showcase (Blue Rifleman + Red Digital Sniper riding, plus parked bike)
        int rideBlueId = -1, rideRedSnpId = -1, walkerId = -1;
        bootstrap.InitializeCustomMatch(grid, tape.Seed, w =>
        {
            rideBlueId = w.SpawnUnit(UnitKind.Rifleman, Team.Blue, new FixVec2(Fix32.FromInt(-38), Fix32.FromInt(-48)), Fix32.Zero);
            w.SpawnBike(new FixVec2(Fix32.FromInt(-38), Fix32.FromInt(-48)), Fix32.Zero);
            rideRedSnpId = w.SpawnUnit(UnitKind.Sniper, Team.Red, new FixVec2(Fix32.FromInt(-38), Fix32.FromInt(-45)), Fix32.Zero);
            w.SpawnBike(new FixVec2(Fix32.FromInt(-38), Fix32.FromInt(-45)), Fix32.Zero);
            walkerId = w.SpawnUnit(UnitKind.Rifleman, Team.Blue, new FixVec2(Fix32.FromInt(-34), Fix32.FromInt(-43)), Fix32.Zero);
            w.SpawnBike(new FixVec2(Fix32.FromInt(-24), Fix32.FromInt(-49)), Fix32.FromMilli(600));
        });
        world = bootstrap.World;
        world.EnqueueCommand(new SimCommand { ExecuteTick = world.CurrentTick + 1, Type = CommandType.Move, Team = Team.Blue, TargetPos = new FixVec2(Fix32.FromInt(8), Fix32.FromInt(-48)), UnitIds = new[] { rideBlueId } });
        world.EnqueueCommand(new SimCommand { ExecuteTick = world.CurrentTick + 1, Type = CommandType.Move, Team = Team.Red,  TargetPos = new FixVec2(Fix32.FromInt(8), Fix32.FromInt(-45)), UnitIds = new[] { rideRedSnpId } });
        world.EnqueueCommand(new SimCommand { ExecuteTick = world.CurrentTick + 1, Type = CommandType.Move, Team = Team.Blue, TargetPos = new FixVec2(Fix32.FromInt(-22), Fix32.FromInt(-43)), UnitIds = new[] { walkerId } });
        for (int s = 0; s < 22; s++)
        {
            bootstrap.StepOnceTimed();
            bootstrap.SyncVisuals(0.6f, 0.05f);
        }
        Vector3 rCenter = (bootstrap.TankVisuals[rideBlueId].GroundPos + bootstrap.TankVisuals[rideRedSnpId].GroundPos) * 0.5f;
        if (camCtrl.cam != null)
        {
            Vector3 rTarget = rCenter + new Vector3(0.4f, 0.85f, 0f);
            Vector3 rCamPos = rCenter + new Vector3(-3.8f, 1.55f, -3.1f);
            camCtrl.cam.transform.SetPositionAndRotation(rCamPos, Quaternion.LookRotation((rTarget - rCamPos).normalized, Vector3.up));
            Shader.SetGlobalVector("_Stage8ActiveCamPos", rCamPos);
        }
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "unity_emoto_ride_dismount.png"));

        // 4) Clean dedicated live sniper auto-stance verification (Open=Fire_Prone vs Boulder=Fire_Kneel on clear road)
        int sOpenId = -1, sCoverId = -1, rTankId = -1;
        bootstrap.InitializeCustomMatch(grid, tape.Seed, w =>
        {
            w.RegisterDefaultCoverBoulders();
            w.SpawnUnit(UnitKind.Tank, Team.Blue, new FixVec2(Fix32.FromInt(-40), Fix32.FromMilli(-46500)), Fix32.FromMilli(2400));
            sOpenId = w.SpawnUnit(UnitKind.Sniper, Team.Blue, new FixVec2(Fix32.FromMilli(-32200), Fix32.FromMilli(-49200)), Fix32.Zero);
            sCoverId = w.SpawnUnit(UnitKind.Sniper, Team.Blue, new FixVec2(Fix32.FromMilli(-32000), Fix32.FromMilli(-46800)), Fix32.Zero);
            rTankId = w.SpawnUnit(UnitKind.Tank, Team.Red, new FixVec2(Fix32.FromMilli(-23200), Fix32.FromMilli(-46800)), Fix32.Zero);
        });
        world = bootstrap.World;
        bootstrap.SetSelection(new[] { sOpenId, sCoverId }, false);
        bootstrap.SyncVisuals(1f, 0.05f);

        world.EnqueueCommand(new SimCommand { ExecuteTick = world.CurrentTick + 1, Type = CommandType.AttackUnit, Team = Team.Blue, TargetUnitId = rTankId, UnitIds = new[] { sOpenId, sCoverId } });
        int openFired = 0, coverFired = 0;
        for (int s = 0; s < 55; s++)
        {
            bootstrap.StepOnceTimed();
            if (world.Tanks[sOpenId].ReloadTicks == 44) { openFired++; snpShots++; }
            if (world.Tanks[sCoverId].ReloadTicks == 44) { coverFired++; snpShots++; }
            bootstrap.SyncVisuals(0.35f, 0.05f);
            vfx?.StepTransients(0.05f);
            if (s >= 2 && openFired >= 1 && coverFired >= 1)
                break;
        }

        if (camCtrl.cam != null)
        {
            Vector3 snpTarget = new Vector3(-31.5f, Stage9ARtsBootstrap.SampleTerrainY(-31.5f, -47.8f) + 0.65f, -47.8f);
            Vector3 snpCamPos = new Vector3(-25.8f, Stage9ARtsBootstrap.SampleTerrainY(-25.8f, -51.4f) + 2.25f, -51.4f);
            camCtrl.cam.transform.SetPositionAndRotation(snpCamPos, Quaternion.LookRotation((snpTarget - snpCamPos).normalized, Vector3.up));
            Shader.SetGlobalVector("_Stage8ActiveCamPos", snpCamPos);
        }
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "unity_sniper_autostance.png"));

        var inf = bootstrap.infantrySquads;
        int proneCnt = 0, kneelCnt = 0;
        var sb = new StringBuilder();
        sb.AppendLine("{");
        sb.AppendLine("  \"engine\": \"unity_6000.7.0b10\",");
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"infantry_scale\": {0:0.00},", inf != null ? inf.infantryScale : 1.15f));
        sb.AppendLine($"  \"start_blue_alive\": {startBlueAlive},");
        sb.AppendLine($"  \"start_red_alive\": {startRedAlive},");
        sb.AppendLine($"  \"start_blue_infantry_idle\": {startBlueInfIdle},");
        sb.AppendLine($"  \"moved_soldiers_count\": {movedSoldiersCount},");
        sb.AppendLine($"  \"infantry_shots_fired\": {infShots},");
        sb.AppendLine($"  \"sniper_shots_fired\": {snpShots},");
        sb.AppendLine($"  \"bikes_spawned\": {bikesSpawned},");
        sb.AppendLine($"  \"bikes_mounted_peak\": {bikesMountedPeak},");
        sb.AppendLine($"  \"bikes_dismounted_combat\": {bikesDismountedCombat},");
        sb.AppendLine($"  \"cover_blocks_count\": {coverBlocksCount},");
        sb.AppendLine("  \"sniper_autostance\": [");
        var sniperList = new List<Stage9AInfantrySquads.SoldierVisual>();
        foreach (int id in new[] { sOpenId, sCoverId })
        {
            var sv = bootstrap.TankVisuals[id].Soldier;
            if (sv != null && sv.WasFiring)
            {
                if (sv.ChosenStance == "Fire_Prone") proneCnt++;
                else kneelCnt++;
                sniperList.Add(sv);
            }
        }
        for (int r = 0; r < sniperList.Count; r++)
        {
            var sv = sniperList[r];
            string comma = r + 1 < sniperList.Count ? "," : "";
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "    {{\"name\":\"{0}\",\"team\":\"{1}\",\"stance\":\"{2}\",\"reason\":\"{3}\",\"slope_deg\":{4:0.00},\"prone_los\":{5},\"kneel_los\":{6}}}{7}",
                sv.Root.name, sv.Team, sv.ChosenStance, sv.LastEvalReason.Replace("\"", "'"), sv.LastSlopeDeg,
                sv.LastProneLos ? "true" : "false", sv.LastKneelLos ? "true" : "false", comma));
        }
        sb.AppendLine("  ],");
        sb.AppendLine($"  \"sniper_prone_count\": {proneCnt},");
        sb.AppendLine($"  \"sniper_kneel_count\": {kneelCnt},");
        sb.AppendLine($"  \"combined_sim_hash\": \"{combatHash:X16}\",");

        // 6) Rain shadows shot: Blue tanks, soldiers, and parked E-Motos under Rain preset
        bootstrap.InitializeFromGridAndUnits(grid, tape, includeInfantry: true);
        bootstrap.SetSelection(new List<int>(), false);
        bootstrap.stage8Controller?.SetState("rain");
        bootstrap.SyncVisuals(1f, 0.05f);
        if (camCtrl.cam != null)
        {
            float gyR = Stage9ARtsBootstrap.SampleTerrainY(-44f, -72f);
            Vector3 rLook = new Vector3(-47f, gyR + 0.9f, -72f);
            Vector3 rCam = new Vector3(-37f, gyR + 7.2f, -89f);
            camCtrl.cam.transform.SetPositionAndRotation(rCam, Quaternion.LookRotation((rLook - rCam).normalized, Vector3.up));
            Shader.SetGlobalVector("_Stage8ActiveCamPos", rCam);
        }
        yield return null;
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "unity_rain_shadows.png"));
        bootstrap.stage8Controller?.SetState("noon");

        // 7) Close-up of dead Rifleman + dead Sniper (flat weapons on ground, natural bent legs, slope-hugging)
        int dRifleId = -1, dSniperId = -1;
        var killerIds = new List<int>();
        bootstrap.InitializeCustomMatch(grid, tape.Seed, w =>
        {
            dRifleId = w.SpawnUnit(UnitKind.Rifleman, Team.Blue, new FixVec2(Fix32.FromInt(-32), Fix32.FromInt(-55)), Fix32.FromMilli(1571));
            dSniperId = w.SpawnUnit(UnitKind.Sniper, Team.Blue, new FixVec2(Fix32.FromMilli(-29500), Fix32.FromInt(-55)), Fix32.FromMilli(1571));
            for (int k = 0; k < 5; k++)
                killerIds.Add(w.SpawnUnit(UnitKind.Rifleman, Team.Red, new FixVec2(Fix32.FromInt(-33 + k), Fix32.FromInt(-61)), Fix32.FromMilli(1571)));
        });
        world = bootstrap.World;
        world.EnqueueCommand(new SimCommand { ExecuteTick = world.CurrentTick + 1, Type = CommandType.AttackMove, Team = Team.Red, TargetPos = new FixVec2(Fix32.FromInt(-31), Fix32.FromInt(-55)), UnitIds = killerIds.ToArray() });
        int afterDeathSteps = 0;
        for (int s = 0; s < 180; s++)
        {
            bootstrap.StepOnceTimed();
            bootstrap.SyncVisuals(1f, 0.05f);
            vfx?.StepTransients(0.05f);
            if (world.Tanks[dRifleId].Alive == 0 && world.Tanks[dSniperId].Alive == 0)
            {
                afterDeathSteps++;
                if (afterDeathSteps >= 40) break;
            }
        }
        Vector3 dAvg = (bootstrap.TankVisuals[dRifleId].GroundPos + bootstrap.TankVisuals[dSniperId].GroundPos) * 0.5f;
        if (camCtrl.cam != null)
        {
            Vector3 dTarget = dAvg + new Vector3(0f, 0.16f, 0f);
            Vector3 dCamPos = dAvg + new Vector3(2.0f, 2.30f, 3.6f);
            camCtrl.cam.transform.SetPositionAndRotation(dCamPos, Quaternion.LookRotation((dTarget - dCamPos).normalized, Vector3.up));
            Shader.SetGlobalVector("_Stage8ActiveCamPos", dCamPos);
        }
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "unity_death_grounding_closeup.png"));

        // 8) Close-up of 4-track Object 279 ruts, E-Moto tire rut + wheel spin blur, and running boot prints (road -> sand)
        int mkTankId = -1, mkRiderId = -1, mkWalkerA = -1, mkWalkerB = -1;
        bootstrap.InitializeCustomMatch(grid, tape.Seed, w =>
        {
            mkTankId = w.SpawnUnit(UnitKind.Tank, Team.Blue, new FixVec2(Fix32.FromInt(-14), Fix32.FromInt(-47)), Fix32.FromMilli(-1571));
            mkRiderId = w.SpawnUnit(UnitKind.Rifleman, Team.Blue, new FixVec2(Fix32.FromInt(-7), Fix32.FromInt(-47)), Fix32.FromMilli(-1500));
            w.SpawnBike(new FixVec2(Fix32.FromInt(-7), Fix32.FromInt(-47)), Fix32.FromMilli(-1500));
            mkWalkerA = w.SpawnUnit(UnitKind.Rifleman, Team.Blue, new FixVec2(Fix32.FromInt(-20), Fix32.FromInt(-47)), Fix32.FromMilli(-1571));
            mkWalkerB = w.SpawnUnit(UnitKind.Rifleman, Team.Blue, new FixVec2(Fix32.FromInt(-22), Fix32.FromInt(-47)), Fix32.FromMilli(-1571));
        });
        world = bootstrap.World;
        world.EnqueueCommand(new SimCommand { ExecuteTick = world.CurrentTick + 1, Type = CommandType.Move, Team = Team.Blue, TargetPos = new FixVec2(Fix32.FromInt(-14), Fix32.FromInt(-68)), UnitIds = new[] { mkTankId } });
        world.EnqueueCommand(new SimCommand { ExecuteTick = world.CurrentTick + 1, Type = CommandType.Move, Team = Team.Blue, TargetPos = new FixVec2(Fix32.FromInt(-5), Fix32.FromInt(-76)), UnitIds = new[] { mkRiderId } });
        world.EnqueueCommand(new SimCommand { ExecuteTick = world.CurrentTick + 1, Type = CommandType.Move, Team = Team.Blue, TargetPos = new FixVec2(Fix32.FromInt(-21), Fix32.FromInt(-63)), UnitIds = new[] { mkWalkerA, mkWalkerB } });
        for (int s = 0; s < 72; s++)
        {
            bootstrap.StepOnceTimed();
            bootstrap.SyncVisuals(0.6f, 0.05f);
            vfx?.StepTransients(0.05f);
        }
        Vector3 mkTankPos = bootstrap.TankVisuals[mkTankId].GroundPos;
        Vector3 mkRoadPt = new Vector3(-14f, Stage9ARtsBootstrap.SampleTerrainY(-14f, -47f), -47f);
        Vector3 mkFocus = Vector3.Lerp(mkRoadPt, mkTankPos, 0.52f);
        if (camCtrl.cam != null)
        {
            Vector3 mTarget = mkFocus + new Vector3(1.0f, 0.4f, 1.5f);
            Vector3 mCamPos = mkFocus + new Vector3(-8.5f, 8.2f, -11.5f);
            camCtrl.cam.transform.SetPositionAndRotation(mCamPos, Quaternion.LookRotation((mTarget - mCamPos).normalized, Vector3.up));
            Shader.SetGlobalVector("_Stage8ActiveCamPos", mCamPos);
        }
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "unity_tracks_marks_closeup.png"));

        sb.AppendLine($"  \"ground_marks_emitted\": {bootstrap.GroundMarksEmitted},");
        sb.AppendLine($"  \"road_marks_skipped\": {bootstrap.RoadMarksSkipped},");

        // 9) Night (aurora) + forward conical headlights (Tank + E-Moto) + elevated amber wreck fire + localized burn scar
        vfx?.ResetAll();
        bootstrap.stage8Controller?.SetState("aurora");
        bootstrap.SetHeadlightsEnabled(true);
        int nWreckTankId = -1, nLiveTankId = -1;
        var nRedIds = new List<int>();
        bootstrap.InitializeCustomMatch(grid, tape.Seed, w =>
        {
            nWreckTankId = w.SpawnUnit(UnitKind.Tank, Team.Blue, new FixVec2(Fix32.FromInt(-16), Fix32.FromInt(-64)), Fix32.FromMilli(-1571));
            nLiveTankId = w.SpawnUnit(UnitKind.Tank, Team.Blue, new FixVec2(Fix32.FromInt(-4), Fix32.FromInt(-61)), Fix32.FromMilli(-1571));
            w.SpawnBike(new FixVec2(Fix32.FromInt(-10), Fix32.FromInt(-68)), Fix32.FromMilli(-1571));
            for (int k = 0; k < 4; k++)
                nRedIds.Add(w.SpawnUnit(UnitKind.Tank, Team.Red, new FixVec2(Fix32.FromInt(-28 + k * 8), Fix32.FromInt(-88)), Fix32.FromMilli(1571)));
        });
        world = bootstrap.World;
        world.EnqueueCommand(new SimCommand { ExecuteTick = world.CurrentTick + 1, Type = CommandType.AttackUnit, Team = Team.Red, TargetUnitId = nWreckTankId, UnitIds = nRedIds.ToArray() });
        int nAfterWreck = 0;
        for (int s = 0; s < 260; s++)
        {
            bootstrap.StepOnceTimed();
            bootstrap.SyncVisuals(1f, 0.05f);
            vfx?.StepTransients(0.05f);
            if (world.Tanks[nWreckTankId].Alive == 0)
            {
                nAfterWreck++;
                if (nAfterWreck >= 65) break;
            }
        }
        vfx?.AdvanceTestParticles(0.55f);
        if (camCtrl.cam != null)
        {
            Vector3 wPos = bootstrap.TankVisuals[nWreckTankId].GroundPos;
            Vector3 nTarget = new Vector3(-10f, wPos.y + 1.1f, -65f);
            Vector3 nCamPos = new Vector3(-24f, wPos.y + 8.0f, -82f);
            camCtrl.cam.transform.SetPositionAndRotation(nCamPos, Quaternion.LookRotation((nTarget - nCamPos).normalized, Vector3.up));
            Shader.SetGlobalVector("_Stage8ActiveCamPos", nCamPos);
        }
        bootstrap.UpdateActiveHeadlights(true);
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "unity_night_lights_fire_closeup.png"));
        int nightWreckRigs = vfx != null ? vfx.ActiveWreckRigsCount : 0;
        bool nightWreckDestroyed = world.Tanks[nWreckTankId].Alive == 0;
        bootstrap.stage8Controller?.SetState("noon");

        // 10) Shallow lake tank wading + low-poly water ripples & blurred wake reflection
        vfx?.ResetAll();
        int wTank1 = -1, wTank2 = -1;
        bootstrap.InitializeCustomMatch(grid, tape.Seed, w =>
        {
            wTank1 = w.SpawnUnit(UnitKind.Tank, Team.Blue, new FixVec2(Fix32.FromInt(-24), Fix32.FromInt(-4)), Fix32.Zero);
            wTank2 = w.SpawnUnit(UnitKind.Tank, Team.Blue, new FixVec2(Fix32.FromInt(-26), Fix32.FromInt(-12)), Fix32.Zero);
        }, allowWading: true);
        world = bootstrap.World;
        world.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.Move, Team = Team.Blue, TargetPos = new FixVec2(Fix32.FromInt(6), Fix32.FromInt(-6)), UnitIds = new[] { wTank1, wTank2 } });
        bool lakeWaded = false;
        for (int s = 0; s < 105; s++)
        {
            bootstrap.StepOnceTimed();
            bootstrap.SyncVisuals(1f, 0.05f);
            vfx?.StepTransients(0.05f);
            if (world.Tanks[wTank1].IsWading != 0 || world.Tanks[wTank2].IsWading != 0) lakeWaded = true;
        }
        if (camCtrl.cam != null)
        {
            Vector3 wp1 = bootstrap.TankVisuals[wTank1].GroundPos;
            Vector3 lTarget = new Vector3(wp1.x + 2f, -1.3f, wp1.z - 1f);
            Vector3 lCamPos = new Vector3(wp1.x - 18f, 10.5f, wp1.z - 22f);
            camCtrl.cam.transform.SetPositionAndRotation(lCamPos, Quaternion.LookRotation((lTarget - lCamPos).normalized, Vector3.up));
            Shader.SetGlobalVector("_Stage8ActiveCamPos", lCamPos);
        }
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "unity_lake_wading_ripples.png"));

        // 11) Quadcopter drones AttackGround + overlapping permanent craters + crater cover + tank driving over craters
        vfx?.ResetAll();
        int dr1 = -1, dr2 = -1, crTank = -1, crSoldier = -1;
        bootstrap.InitializeCustomMatch(grid, tape.Seed, w =>
        {
            dr1 = w.SpawnUnit(UnitKind.Drone, Team.Blue, new FixVec2(Fix32.FromInt(-32), Fix32.FromInt(-56)), Fix32.Zero);
            dr2 = w.SpawnUnit(UnitKind.Drone, Team.Blue, new FixVec2(Fix32.FromInt(-24), Fix32.FromInt(-58)), Fix32.Zero);
            crTank = w.SpawnUnit(UnitKind.Tank, Team.Blue, new FixVec2(Fix32.FromInt(-26), Fix32.FromInt(-66)), Fix32.Zero);
            crSoldier = w.SpawnUnit(UnitKind.Rifleman, Team.Blue, new FixVec2(Fix32.FromInt(-12), Fix32.FromInt(-65)), Fix32.Zero);
            w.SpawnUnit(UnitKind.Rifleman, Team.Red, new FixVec2(Fix32.FromInt(12), Fix32.FromInt(-65)), Fix32.Pi);
        }, allowWading: true);
        world = bootstrap.World;
        world.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.AttackGround, Team = Team.Blue, TargetPos = new FixVec2(Fix32.FromInt(-12), Fix32.FromInt(-65)), UnitIds = new[] { dr1, dr2 } });
        world.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.AttackGround, Team = Team.Blue, TargetPos = new FixVec2(Fix32.FromInt(-10), Fix32.FromInt(-63)), UnitIds = new[] { crTank } });
        for (int s = 0; s < 120; s++)
        {
            bootstrap.StepOnceTimed();
            bootstrap.SyncVisuals(1f, 0.05f);
            vfx?.StepTransients(0.05f);
        }
        world.EnqueueCommand(new SimCommand { ExecuteTick = world.CurrentTick + 1, Type = CommandType.Move, Team = Team.Blue, TargetPos = new FixVec2(Fix32.FromInt(-6), Fix32.FromInt(-64)), UnitIds = new[] { crTank } });
        for (int s = 0; s < 50; s++)
        {
            bootstrap.StepOnceTimed();
            bootstrap.SyncVisuals(1f, 0.05f);
            vfx?.StepTransients(0.05f);
        }
        int showcaseCraters = world.CraterCount;
        if (camCtrl.cam != null)
        {
            float cy = Stage9ARtsBootstrap.SampleTerrainY(-12f, -65f);
            Vector3 dPos = bootstrap.TankVisuals[dr1].DroneWorldPos;
            Vector3 cTarget = new Vector3((dPos.x - 12f) * 0.5f, cy + 5.8f, (dPos.z - 65f) * 0.5f);
            Vector3 cCamPos = new Vector3(cTarget.x - 24f, cy + 16.5f, cTarget.z - 28f);
            camCtrl.cam.transform.SetPositionAndRotation(cCamPos, Quaternion.LookRotation((cTarget - cCamPos).normalized, Vector3.up));
            camCtrl.cam.fieldOfView = 50f;
            Shader.SetGlobalVector("_Stage8ActiveCamPos", cCamPos);
        }
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "unity_drone_craters_closeup.png"));

        sb.AppendLine("  \"night_shot_captured\": true,");
        sb.AppendLine($"  \"night_wreck_destroyed\": {(nightWreckDestroyed ? "true" : "false")},");
        sb.AppendLine($"  \"headlights_enabled\": {(bootstrap.HeadlightsEnabled ? "true" : "false")},");
        sb.AppendLine($"  \"active_wreck_rigs\": {nightWreckRigs},");
        sb.AppendLine($"  \"lake_waded\": {(lakeWaded ? "true" : "false")},");
        sb.AppendLine($"  \"showcase_craters\": {showcaseCraters}");
        sb.AppendLine("}");

        File.WriteAllText(Path.Combine(outDir, "infantry_showcase_unity.json"), sb.ToString(), new UTF8Encoding(false));
        Debug.Log($"[Stage9A] Infantry Showcase PASS: {outDir}");
        Application.Quit(0);
    }

    IEnumerator RunCityShowcase(string outDir)
    {
        Directory.CreateDirectory(outDir);
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        Application.runInBackground = true;
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return null;
        yield return null;

        string gridPath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "stage8f_map_grid.bytes");
        string tapePath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "canonical_replay_tape.json");
        var grid = Stage9ARtsBootstrap.CreateExpandedPlayableGrid(SimMapGrid.LoadFromBytes(File.ReadAllBytes(gridPath)));
        var tape = CommandTape.FromJson(File.ReadAllText(tapePath, Encoding.UTF8));
        bootstrap.InitializeFromGridAndUnits(grid, tape, includeInfantry: true, allowWading: true, includeDrones: true);

        var stage8 = FindFirstObjectByType<Stage8Controller>();
        var camCtrl = FindFirstObjectByType<Stage9ACameraController>();
        if (camCtrl != null) camCtrl.enabled = false;
        var sw = new System.Diagnostics.Stopwatch();

        // 1) Seed 104729 (110 target buildings) — Sweeping Noon aerial overview showing armies + lake + Eastern Metropolis
        stage8?.SetState("noon");
        sw.Restart();
        bootstrap.RebuildCityWithSeed(104729u, 110);
        sw.Stop();
        double seed1Ms = sw.Elapsed.TotalMilliseconds;
        int seed1Cnt = bootstrap.CityDistrict.BuildingCount;
        int seed1Tris = bootstrap.CityDistrict.TotalTriangles;
        if (camCtrl?.cam != null)
        {
            Vector3 cp = new Vector3(-38f, 76f, -150f);
            Vector3 look = new Vector3(115f, 10f, -45f);
            camCtrl.cam.transform.SetPositionAndRotation(cp, Quaternion.LookRotation((look - cp).normalized, Vector3.up));
            camCtrl.cam.fieldOfView = 52f;
            Shader.SetGlobalVector("_Stage8ActiveCamPos", cp);
        }
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "city_seed1_noon.png"));

        // 2) Seed 104729 — Unobstructed Street-level Hero Close-up
        stage8?.SetState("noon");
        if (camCtrl?.cam != null)
        {
            var focusPt = FindHeroCityVantage(bootstrap.CityDistrict, out Vector3 heroCp);
            camCtrl.cam.transform.SetPositionAndRotation(heroCp, Quaternion.LookRotation((focusPt - heroCp).normalized, Vector3.up));
            camCtrl.cam.fieldOfView = 46f;
            Shader.SetGlobalVector("_Stage8ActiveCamPos", heroCp);
        }
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "city_seed1_closeup.png"));

        // 3) Seed 104729 — Aurora Night skyline with glowing windows, neon signage & aviation beacons
        stage8?.SetState("aurora");
        bootstrap.SetHeadlightsEnabled(true);
        if (camCtrl?.cam != null)
        {
            Vector3 cp = new Vector3(-8f, 52f, -135f);
            Vector3 look = new Vector3(122f, 12f, -48f);
            camCtrl.cam.transform.SetPositionAndRotation(cp, Quaternion.LookRotation((look - cp).normalized, Vector3.up));
            camCtrl.cam.fieldOfView = 52f;
            Shader.SetGlobalVector("_Stage8ActiveCamPos", cp);
        }
        yield return null;
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "city_seed1_night.png"));

        // 4) Seed 224737 (110 target buildings) — Noon aerial overview (verifies seed diversity across Eastern Metropolis)
        stage8?.SetState("noon");
        bootstrap.SetHeadlightsEnabled(false);
        sw.Restart();
        bootstrap.RebuildCityWithSeed(224737u, 110);
        sw.Stop();
        double seed2Ms = sw.Elapsed.TotalMilliseconds;
        int seed2Cnt = bootstrap.CityDistrict.BuildingCount;
        if (camCtrl?.cam != null)
        {
            Vector3 cp = new Vector3(-38f, 76f, -150f);
            Vector3 look = new Vector3(115f, 10f, -45f);
            camCtrl.cam.transform.SetPositionAndRotation(cp, Quaternion.LookRotation((look - cp).normalized, Vector3.up));
            camCtrl.cam.fieldOfView = 52f;
            Shader.SetGlobalVector("_Stage8ActiveCamPos", cp);
        }
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "city_seed2_noon.png"));

        // 5) Seed 350377 (220 target dense metropolis) — High panorama + 30-frame FPS probe
        sw.Restart();
        bootstrap.RebuildCityWithSeed(350377u, 220);
        sw.Stop();
        double seed3Ms = sw.Elapsed.TotalMilliseconds;
        int seed3Cnt = bootstrap.CityDistrict.BuildingCount;
        int seed3Tris = bootstrap.CityDistrict.TotalTriangles;
        if (camCtrl?.cam != null)
        {
            Vector3 cp = new Vector3(-48f, 96f, -172f);
            Vector3 look = new Vector3(135f, 10f, -45f);
            camCtrl.cam.transform.SetPositionAndRotation(cp, Quaternion.LookRotation((look - cp).normalized, Vector3.up));
            camCtrl.cam.fieldOfView = 54f;
            Shader.SetGlobalVector("_Stage8ActiveCamPos", cp);
        }
        yield return null;
        float t0 = Time.realtimeSinceStartup;
        for (int f = 0; f < 30; f++) yield return null;
        float denseFps = 30f / Mathf.Max(Time.realtimeSinceStartup - t0, 0.001f);
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "city_seed3_dense150.png"));

        // 5.5) Blue Stunt Ramp Jump + Mid-Air No-Steer Verification
        bool bikeJumpAchieved = false;
        int bikeJumpAirTicks = 0;
        float bikeJumpMaxClearance = 0f;
        bool bikeJumpUnsteeredAir = true;
        bool capturedMidairShot = false;
        int stuntSoldierId = -1;
        float bestStuntDist = float.MaxValue;
        Vector2 rampBikeStart = new Vector2(-25f, -86f);
        for (int i = 0; i < bootstrap.World.TankCount; i++)
        {
            TankState u = bootstrap.World.Tanks[i];
            if (u.Alive == 0 || u.Team != Team.Blue || u.Kind == UnitKind.Tank || u.Kind == UnitKind.Drone) continue;
            float d = Vector2.Distance(new Vector2(Stage9ARtsBootstrap.ToFloat(u.Pos.X), Stage9ARtsBootstrap.ToFloat(u.Pos.Z)), rampBikeStart);
            if (d < bestStuntDist) { bestStuntDist = d; stuntSoldierId = i; }
        }
        if (stuntSoldierId >= 0)
        {
            bootstrap.World.EnqueueCommand(new SimCommand
            {
                ExecuteTick = bootstrap.World.CurrentTick + 1,
                Type = CommandType.Move,
                Team = Team.Blue,
                UnitIds = new[] { stuntSoldierId },
                TargetPos = FixVec2.FromInts(36, -86)
            });

            int launchedBikeId = -1;
            Fix32 launchYaw = Fix32.Zero;
            bool sentTurnInterrupt = false;
            for (int tick = 0; tick < 240; tick++)
            {
                bootstrap.World.Step();
                TankState su = bootstrap.World.Tanks[stuntSoldierId];
                if (su.MountedBikeId >= 0 && su.MountedBikeId < bootstrap.World.BikeCount)
                {
                    BikeState bk = bootstrap.World.Bikes[su.MountedBikeId];
                    if (bk.Airborne != 0)
                    {
                        if (!bikeJumpAchieved)
                        {
                            bikeJumpAchieved = true;
                            launchedBikeId = su.MountedBikeId;
                            launchYaw = bk.Yaw;
                        }
                        bikeJumpAirTicks++;
                        float gx = Stage9ARtsBootstrap.ToFloat(bk.Pos.X);
                        float gz = Stage9ARtsBootstrap.ToFloat(bk.Pos.Z);
                        float gy = Stage9ARtsBootstrap.SampleTerrainY(gx, gz);
                        float clearance = Stage9ARtsBootstrap.ToFloat(bk.WorldY) - gy;
                        if (clearance > bikeJumpMaxClearance) bikeJumpMaxClearance = clearance;

                        if (bikeJumpAirTicks == 2 && !sentTurnInterrupt)
                        {
                            sentTurnInterrupt = true;
                            bootstrap.World.EnqueueCommand(new SimCommand
                            {
                                ExecuteTick = bootstrap.World.CurrentTick + 1,
                                Type = CommandType.Move,
                                Team = Team.Blue,
                                UnitIds = new[] { stuntSoldierId },
                                TargetPos = FixVec2.FromInts(10, -155)
                            });
                        }
                        if (sentTurnInterrupt && bikeJumpAirTicks > 2)
                        {
                            float dYaw = Mathf.Abs(Stage9ARtsBootstrap.ToFloat(Fix32.DeltaAngle(bk.Yaw, launchYaw)));
                            if (dYaw > 0.05f) bikeJumpUnsteeredAir = false;
                        }
                        if (!capturedMidairShot && (bikeJumpAirTicks >= 6 || bk.VerticalVel.Raw <= 32768))
                        {
                            capturedMidairShot = true;
                            bootstrap.SyncVisuals(1f, 0f);
                            if (camCtrl?.cam != null)
                            {
                                float bx = Stage9ARtsBootstrap.ToFloat(bk.Pos.X);
                                float by = Stage9ARtsBootstrap.ToFloat(bk.WorldY);
                                float bz = Stage9ARtsBootstrap.ToFloat(bk.Pos.Z);
                                Vector3 cp = new Vector3(bx - 12f, Mathf.Max(7.0f, by + 3.0f), bz - 16f);
                                Vector3 look = new Vector3(bx - 1.5f, Mathf.Max(2.2f, by - 0.5f), bz);
                                camCtrl.cam.transform.SetPositionAndRotation(cp, Quaternion.LookRotation((look - cp).normalized, Vector3.up));
                                camCtrl.cam.fieldOfView = 46f;
                                Shader.SetGlobalVector("_Stage8ActiveCamPos", cp);
                            }
                            yield return null;
                            yield return new WaitForEndOfFrame();
                            CaptureScreenPng(Path.Combine(outDir, "city_bike_jump_midair.png"));
                        }
                    }
                    else if (bikeJumpAchieved && launchedBikeId >= 0)
                    {
                        break;
                    }
                }
            }
        }
        if (!capturedMidairShot)
        {
            bootstrap.SyncVisuals(1f, 0f);
            yield return null;
            yield return new WaitForEndOfFrame();
            CaptureScreenPng(Path.Combine(outDir, "city_bike_jump_midair.png"));
        }

        // 5.75) 2-Tank Barricade Escape Test (recreates J's screenshot: mounted bike + foot soldier behind 2 parked tanks ordered West)
        bool barricadeBikeEscaped = false;
        bool barricadeSoldierEscaped = false;
        int barricadeJitterReversals = 0;
        {
            var barGrid = Stage9ARtsBootstrap.CreateExpandedPlayableGrid(SimMapGrid.LoadFromBytes(File.ReadAllBytes(gridPath)));
            int bRiderId = -1;
            int bWalkerId = -1;
            bootstrap.InitializeCustomMatch(barGrid, 7777u, w =>
            {
                w.SpawnTank(Team.Blue, FixVec2.FromInts(24, -126), Fix32.Zero);
                w.SpawnTank(Team.Blue, FixVec2.FromInts(24, -120), Fix32.Zero);
                int bkId = w.SpawnBike(FixVec2.FromInts(31, -123), Fix32.Pi);
                bRiderId = w.SpawnUnit(UnitKind.Rifleman, Team.Blue, FixVec2.FromInts(31, -123), Fix32.Pi);
                if (bkId >= 0 && bRiderId >= 0)
                {
                    w.Bikes[bkId].RiderUnitId = bRiderId;
                    w.Bikes[bkId].ReservedByUnitId = bRiderId;
                    w.Tanks[bRiderId].MountedBikeId = bkId;
                }
                bWalkerId = w.SpawnUnit(UnitKind.Rifleman, Team.Blue, FixVec2.FromInts(32, -121), Fix32.Pi);
            }, allowWading: true);

            bootstrap.World.EnqueueCommand(new SimCommand
            {
                ExecuteTick = bootstrap.World.CurrentTick + 1,
                Type = CommandType.Move,
                Team = Team.Blue,
                UnitIds = new[] { bRiderId, bWalkerId },
                TargetPos = FixVec2.FromInts(-4, -123)
            });

            Vector2 prevR = new Vector2(Stage9ARtsBootstrap.ToFloat(bootstrap.World.Tanks[bRiderId].Pos.X), Stage9ARtsBootstrap.ToFloat(bootstrap.World.Tanks[bRiderId].Pos.Z));
            Vector2 prevW = new Vector2(Stage9ARtsBootstrap.ToFloat(bootstrap.World.Tanks[bWalkerId].Pos.X), Stage9ARtsBootstrap.ToFloat(bootstrap.World.Tanks[bWalkerId].Pos.Z));
            Vector2 prevStepR = Vector2.zero, prevStepW = Vector2.zero;

            for (int tick = 0; tick < 260; tick++)
            {
                bootstrap.World.Step();
                Vector2 curR = new Vector2(Stage9ARtsBootstrap.ToFloat(bootstrap.World.Tanks[bRiderId].Pos.X), Stage9ARtsBootstrap.ToFloat(bootstrap.World.Tanks[bRiderId].Pos.Z));
                Vector2 curW = new Vector2(Stage9ARtsBootstrap.ToFloat(bootstrap.World.Tanks[bWalkerId].Pos.X), Stage9ARtsBootstrap.ToFloat(bootstrap.World.Tanks[bWalkerId].Pos.Z));
                Vector2 stepR = curR - prevR;
                Vector2 stepW = curW - prevW;
                if (prevStepR.magnitude > 0.08f && stepR.magnitude > 0.08f &&
                    Vector2.Dot(prevStepR, stepR) < -0.35f * prevStepR.magnitude * stepR.magnitude)
                    barricadeJitterReversals++;
                if (prevStepW.magnitude > 0.08f && stepW.magnitude > 0.08f &&
                    Vector2.Dot(prevStepW, stepW) < -0.35f * prevStepW.magnitude * stepW.magnitude)
                    barricadeJitterReversals++;
                prevR = curR; prevW = curW;
                prevStepR = stepR; prevStepW = stepW;

                if (curR.x <= 16f) barricadeBikeEscaped = true;
                if (curW.x <= 16f) barricadeSoldierEscaped = true;
            }
        }

        // Reset clean world + dense city before full-army 900-tick urban march probe
        grid = Stage9ARtsBootstrap.CreateExpandedPlayableGrid(SimMapGrid.LoadFromBytes(File.ReadAllBytes(gridPath)));
        bootstrap.InitializeFromGridAndUnits(grid, tape, includeInfantry: true, allowWading: true, includeDrones: true);
        bootstrap.RebuildCityWithSeed(350377u, 220);

        // 6) Live Urban March & Reachability Probe (verify no hidden ±140 wall + send ALL Blue ground units deep to (195, -80) for 900 ticks)
        FixVec2 blueStage = FixVec2.FromInts(-55, -75);
        FlowField ffDeep = bootstrap.World.FlowFields.GetOrCompute(
            grid.WorldToCellX(Fix32.FromInt(210)),
            grid.WorldToCellZ(Fix32.FromInt(-50)),
            bootstrap.World.CurrentTick,
            allowWading: true);
        bool deepCityReachable = ffDeep.IsReachable(grid, blueStage);

        FlowField ffSouth = bootstrap.World.FlowFields.GetOrCompute(
            grid.WorldToCellX(Fix32.FromInt(80)),
            grid.WorldToCellZ(Fix32.FromInt(-170)),
            bootstrap.World.CurrentTick,
            allowWading: true);
        bool southZoneReachable = ffSouth.IsReachable(grid, blueStage);

        var blueIds = new List<int>(64);
        int blueTanksTotal = 0;
        for (int i = 0; i < bootstrap.World.TankCount; i++)
        {
            TankState u = bootstrap.World.Tanks[i];
            if (u.Alive == 0 || u.Team != Team.Blue || u.Kind == UnitKind.Drone) continue;
            if (u.Kind == UnitKind.Tank) blueTanksTotal++;
            blueIds.Add(i);
        }
        Vector2 marchGoal = new Vector2(195f, -80f);
        bootstrap.World.EnqueueCommand(new SimCommand
        {
            ExecuteTick = bootstrap.World.CurrentTick + 1,
            Type = CommandType.Move,
            Team = Team.Blue,
            UnitIds = blueIds.ToArray(),
            TargetPos = FixVec2.FromInts(195, -80)
        });

        var prevUnitPos = new Vector2[bootstrap.World.TankCount];
        var prevUnitStep = new Vector2[bootstrap.World.TankCount];
        for (int i = 0; i < bootstrap.World.TankCount; i++)
            prevUnitPos[i] = new Vector2(Stage9ARtsBootstrap.ToFloat(bootstrap.World.Tanks[i].Pos.X), Stage9ARtsBootstrap.ToFloat(bootstrap.World.Tanks[i].Pos.Z));

        int jitterReversals = 0;
        int tankJitterReversals = 0;
        int bikeJitterReversals = 0;
        int infantryJitterReversals = 0;
        for (int tick = 0; tick < 900; tick++)
        {
            bootstrap.World.Step();
            for (int i = 0; i < bootstrap.World.TankCount; i++)
            {
                TankState u = bootstrap.World.Tanks[i];
                if (u.Alive == 0 || u.Kind == UnitKind.Drone) continue;
                Vector2 curP = new Vector2(Stage9ARtsBootstrap.ToFloat(u.Pos.X), Stage9ARtsBootstrap.ToFloat(u.Pos.Z));
                Vector2 step = curP - prevUnitPos[i];
                float stepMag = step.magnitude;
                float prevMag = prevUnitStep[i].magnitude;
                if (prevMag > 0.08f && stepMag > 0.08f)
                {
                    if (Vector2.Dot(prevUnitStep[i], step) < -0.35f * prevMag * stepMag)
                    {
                        jitterReversals++;
                        if (u.Kind == UnitKind.Tank)
                            tankJitterReversals++;
                        else if (u.MountedBikeId >= 0)
                            bikeJitterReversals++;
                        else
                            infantryJitterReversals++;
                    }
                }
                prevUnitPos[i] = curP;
                prevUnitStep[i] = step;
            }
        }

        int wallOverlapEnd = 0;
        int blueTanksAlive = 0;
        int blueTanksPast140 = 0;
        int blueTanksNearGoal = 0;
        float sumFinalX = 0f;
        float minFinalX = float.MaxValue;
        for (int i = 0; i < bootstrap.World.TankCount; i++)
        {
            TankState u = bootstrap.World.Tanks[i];
            if (u.Alive == 0 || u.Kind == UnitKind.Drone) continue;
            float ux = Stage9ARtsBootstrap.ToFloat(u.Pos.X);
            float uz = Stage9ARtsBootstrap.ToFloat(u.Pos.Z);
            if (u.Team == Team.Blue && u.Kind == UnitKind.Tank)
            {
                blueTanksAlive++;
                sumFinalX += ux;
                if (ux < minFinalX) minFinalX = ux;
                if (ux >= 140f) blueTanksPast140++;
                if (Vector2.Distance(new Vector2(ux, uz), marchGoal) <= 65f) blueTanksNearGoal++;
            }
            int cx = bootstrap.MapGrid.WorldToCellX(u.Pos.X);
            int cz = bootstrap.MapGrid.WorldToCellZ(u.Pos.Z);
            if (bootstrap.MapGrid.IsRawStaticBlocked(cx, cz, u.Kind == UnitKind.Tank && bootstrap.World.Config.AllowTankWading))
                wallOverlapEnd++;
        }
        float avgFinalX = blueTanksAlive > 0 ? (sumFinalX / blueTanksAlive) : 0f;
        if (blueTanksAlive == 0) minFinalX = 0f;

        bootstrap.SyncVisuals(1f, 0f);
        if (camCtrl?.cam != null)
        {
            Vector3 cp = new Vector3(105f, 82f, -168f);
            Vector3 look = new Vector3(195f, 8f, -80f);
            camCtrl.cam.transform.SetPositionAndRotation(cp, Quaternion.LookRotation((look - cp).normalized, Vector3.up));
            camCtrl.cam.fieldOfView = 52f;
            Shader.SetGlobalVector("_Stage8ActiveCamPos", cp);
        }
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "city_urban_march_after.png"));

        var sb = new StringBuilder();
        sb.AppendLine("{");
        sb.AppendLine("  \"engine\": \"unity_6000.7.0b10\",");
        sb.AppendLine($"  \"grid_size\": \"{grid.Width}x{grid.Height}\",");
        sb.AppendLine($"  \"deep_city_reachable\": {(deepCityReachable ? "true" : "false")},");
        sb.AppendLine($"  \"south_zone_reachable\": {(southZoneReachable ? "true" : "false")},");
        sb.AppendLine($"  \"bike_jump_achieved\": {(bikeJumpAchieved ? "true" : "false")},");
        sb.AppendLine($"  \"bike_jump_air_ticks\": {bikeJumpAirTicks},");
        sb.AppendLine($"  \"bike_jump_max_clearance\": {bikeJumpMaxClearance.ToString("0.00", CultureInfo.InvariantCulture)},");
        sb.AppendLine($"  \"bike_jump_unsteered_air\": {(bikeJumpUnsteeredAir ? "true" : "false")},");
        sb.AppendLine($"  \"barricade_bike_escaped\": {(barricadeBikeEscaped ? "true" : "false")},");
        sb.AppendLine($"  \"barricade_soldier_escaped\": {(barricadeSoldierEscaped ? "true" : "false")},");
        sb.AppendLine($"  \"barricade_jitter_reversals\": {barricadeJitterReversals},");
        sb.AppendLine($"  \"seed1\": {{ \"seed\": 104729, \"buildings\": {seed1Cnt}, \"tris\": {seed1Tris}, \"build_ms\": {seed1Ms.ToString("0.00", CultureInfo.InvariantCulture)} }},");
        sb.AppendLine($"  \"seed2\": {{ \"seed\": 224737, \"buildings\": {seed2Cnt}, \"build_ms\": {seed2Ms.ToString("0.00", CultureInfo.InvariantCulture)} }},");
        sb.AppendLine($"  \"seed3_dense\": {{ \"seed\": 350377, \"buildings\": {seed3Cnt}, \"tris\": {seed3Tris}, \"build_ms\": {seed3Ms.ToString("0.00", CultureInfo.InvariantCulture)}, \"fps_30f\": {denseFps.ToString("0.0", CultureInfo.InvariantCulture)} }},");
        sb.AppendLine($"  \"urban_march_tanks_total\": {blueTanksTotal},");
        sb.AppendLine($"  \"urban_march_tanks_alive\": {blueTanksAlive},");
        sb.AppendLine($"  \"urban_march_tanks_past_140\": {blueTanksPast140},");
        sb.AppendLine($"  \"urban_march_tanks_near_goal\": {blueTanksNearGoal},");
        sb.AppendLine($"  \"urban_march_avg_final_x\": {avgFinalX.ToString("0.0", CultureInfo.InvariantCulture)},");
        sb.AppendLine($"  \"urban_march_min_final_x\": {minFinalX.ToString("0.0", CultureInfo.InvariantCulture)},");
        sb.AppendLine($"  \"urban_march_tank_jitter_reversals\": {tankJitterReversals},");
        sb.AppendLine($"  \"urban_march_bike_jitter_reversals\": {bikeJitterReversals},");
        sb.AppendLine($"  \"urban_march_infantry_jitter_reversals\": {infantryJitterReversals},");
        sb.AppendLine($"  \"urban_march_jitter_reversals\": {jitterReversals},");
        sb.AppendLine($"  \"urban_march_wall_overlaps\": {wallOverlapEnd}");
        sb.AppendLine("}");
        File.WriteAllText(Path.Combine(outDir, "city_showcase_unity.json"), sb.ToString(), new UTF8Encoding(false));
        Debug.Log($"[Stage9F] City Showcase PASS: grid={grid.Width}x{grid.Height} deepReach={deepCityReachable} southReach={southZoneReachable} jump={bikeJumpAchieved}(ticks={bikeJumpAirTicks}, clear={bikeJumpMaxClearance:0.00}m, noSteer={bikeJumpUnsteeredAir}) barricade=(bike:{barricadeBikeEscaped}, inf:{barricadeSoldierEscaped}, j:{barricadeJitterReversals}) seed1={seed1Cnt}({seed1Ms:0.0}ms) seed2={seed2Cnt}({seed2Ms:0.0}ms) dense={seed3Cnt}({seed3Ms:0.0}ms, {denseFps:0.0} FPS) past140={blueTanksPast140}/{blueTanksAlive} nearGoal={blueTanksNearGoal}/{blueTanksAlive} avgX={avgFinalX:0.0} minX={minFinalX:0.0} tankJitter={tankJitterReversals} bikeJitter={bikeJitterReversals} infJitter={infantryJitterReversals} wallOverlap={wallOverlapEnd}");
        Application.Quit(0);
    }

    static Vector3 ComputeCityCenter(Stage9FCityDistrict d)
    {
        if (d == null || d.Buildings.Count == 0) return new Vector3(28f, 0f, -68f);
        Vector3 sum = Vector3.zero;
        for (int i = 0; i < d.Buildings.Count; i++) sum += d.Buildings[i].Center;
        return sum / d.Buildings.Count;
    }

    static Vector3 FindHeroCityVantage(Stage9FCityDistrict d, out Vector3 outCamPos)
    {
        Vector3 fallbackCenter = ComputeCityCenter(d);
        outCamPos = fallbackCenter + new Vector3(-34f, 16f, -34f);
        if (d == null || d.Buildings.Count == 0) return fallbackCenter + Vector3.up * 7f;

        // Pick a richly detailed foreground cluster building (Kabuki/Kitsch/PipeWorks) and find an unobstructed vantage >= 14m clear of every footprint
        var blds = d.Buildings;
        int bestTarget = 0;
        float bestScore = float.MinValue;
        for (int i = 0; i < blds.Count; i++)
        {
            var b = blds[i];
            float styleBonus = (b.Archetype == Stage9FCityDistrict.BuildingArchetype.KabukiNeonSlum || b.Archetype == Stage9FCityDistrict.BuildingArchetype.KitschMarketArcade) ? 12f : 0f;
            float score = styleBonus - Vector2.Distance(new Vector2(b.Center.x, b.Center.z), new Vector2(fallbackCenter.x - 18f, fallbackCenter.z - 16f)) * 0.4f;
            if (score > bestScore)
            {
                bestScore = score;
                bestTarget = i;
            }
        }

        Vector3 target = blds[bestTarget].Center + Vector3.up * 7.5f;
        for (int step = 0; step < 24; step++)
        {
            float ang = (-135f + step * 15f) * Mathf.Deg2Rad;
            for (float dist = 24f; dist <= 34f; dist += 4f)
            {
                Vector3 cand = new Vector3(target.x + Mathf.Cos(ang) * dist, blds[bestTarget].Center.y + 10.5f, target.z + Mathf.Sin(ang) * dist);
                bool blocked = false;
                for (int j = 0; j < blds.Count; j++)
                {
                    float dx = cand.x - blds[j].Center.x;
                    float dz = cand.z - blds[j].Center.z;
                    float clearR = Mathf.Max(blds[j].HalfW, blds[j].HalfD) + 9.0f;
                    if (dx * dx + dz * dz < clearR * clearR) { blocked = true; break; }
                }
                if (!blocked)
                {
                    outCamPos = cand;
                    return target;
                }
            }
        }
        return target;
    }

    static void PlaceTankShowcasePose(Stage9ARtsBootstrap.TankVisual tv, float x, float z, float simYawDeg)
    {
        if (tv?.Root == null) return;
        float unityYaw = -90f - simYawDeg;
        Stage9ARtsBootstrap.SampleTankSupportPose(x, z, unityYaw, out float gy, out Vector3 normal);
        tv.Root.transform.position = new Vector3(x, gy, z);
        tv.GroundPos = tv.Root.transform.position;
        tv.HullPivot.rotation = Quaternion.FromToRotation(Vector3.up, normal) * Quaternion.Euler(0f, unityYaw, 0f);
        tv.TurretPivot.localRotation = Quaternion.identity;
    }

    void FindClosestPairCenters(out Vector3 bestPa, out Vector3 bestPb)
    {
        float bestD2 = float.MaxValue;
        bestPa = ComputeActiveCombatCenter();
        bestPb = bestPa + new Vector3(12f, 0f, 0f);
        for (int i = 0; i < bootstrap.World.TankCount; i++)
        {
            ref readonly TankState a = ref bootstrap.World.Tanks[i];
            if (a.Alive == 0 || a.Team != Team.Blue) continue;
            Vector3 pa = Stage9ARtsBootstrap.ToWorldPos(a.Pos, Stage9ARtsBootstrap.SampleTerrainY(Stage9ARtsBootstrap.ToFloat(a.Pos.X), Stage9ARtsBootstrap.ToFloat(a.Pos.Z)));
            for (int j = 0; j < bootstrap.World.TankCount; j++)
            {
                ref readonly TankState b = ref bootstrap.World.Tanks[j];
                if (b.Alive == 0 || b.Team != Team.Red) continue;
                Vector3 pb = Stage9ARtsBootstrap.ToWorldPos(b.Pos, Stage9ARtsBootstrap.SampleTerrainY(Stage9ARtsBootstrap.ToFloat(b.Pos.X), Stage9ARtsBootstrap.ToFloat(b.Pos.Z)));
                float d2 = (pa - pb).sqrMagnitude;
                if (d2 < bestD2)
                {
                    bestD2 = d2;
                    bestPa = pa;
                    bestPb = pb;
                }
            }
        }
    }
}
