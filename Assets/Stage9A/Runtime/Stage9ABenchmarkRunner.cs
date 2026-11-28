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
        bootstrap.InitializeFromGridAndUnits(grid, tape);
        bootstrap.SetSelection(new List<int>(), false);

        // Position 1 Blue Tank (#0) facing East (+X) and 1 Red Tank (#32) facing West (-X) flanking skirmish sector
        if (bootstrap.TankVisuals.Count >= 33)
        {
            PlaceTankShowcasePose(bootstrap.TankVisuals[0], -40.0f, -46.5f, 0f);
            PlaceTankShowcasePose(bootstrap.TankVisuals[32], -13.0f, -46.5f, 180f);
        }

        var inf = bootstrap.infantrySquads;
        if (inf != null) inf.ForceEvaluateAnimations();
        yield return null;
        yield return new WaitForEndOfFrame();

        var camCtrl = bootstrap.cameraController;
        Vector3 midBasin = new Vector3(-26.5f, Stage9ARtsBootstrap.SampleTerrainY(-26.5f, -46.8f), -46.8f);

        // 1) 65m-style RTS overview showing Object 279 tanks + Infantry V3 + Snipers V4 at 1.15x
        camCtrl.FocusPoint(midBasin + new Vector3(0f, 0.8f, 0f), 56f, 12f);
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "unity_combined_overview.png"));

        // 2) Mid-range tactical skirmish (Blue & Red squads + boulders + OpenProne vs RockKneel)
        camCtrl.FocusPoint(midBasin + new Vector3(0f, 0.9f, -0.4f), 24f, 14f);
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "unity_tactical_skirmish.png"));

        // 3) Front-3/4 close-up on Blue Riflemen V3 (W2 + ADS Fire + Blue Object 279 behind)
        if (camCtrl.cam != null)
        {
            Vector3 infTarget = new Vector3(-33.0f, Stage9ARtsBootstrap.SampleTerrainY(-33.0f, -45.8f) + 1.05f, -45.8f);
            Vector3 infCamPos = new Vector3(-26.8f, Stage9ARtsBootstrap.SampleTerrainY(-26.8f, -43.0f) + 2.35f, -43.0f);
            camCtrl.cam.transform.SetPositionAndRotation(infCamPos, Quaternion.LookRotation((infTarget - infCamPos).normalized, Vector3.up));
            Shader.SetGlobalVector("_Stage8ActiveCamPos", infCamPos);
        }
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "unity_infantry_closeup.png"));

        // 4) Close-up on BOTH Blue Ghillie Snipers V4 (Open=Fire_Prone vs Boulder=Fire_Kneel side by side)
        if (camCtrl.cam != null)
        {
            Vector3 snpTarget = new Vector3(-31.8f, Stage9ARtsBootstrap.SampleTerrainY(-31.8f, -48.0f) + 0.65f, -48.0f);
            Vector3 snpCamPos = new Vector3(-26.2f, Stage9ARtsBootstrap.SampleTerrainY(-26.2f, -51.4f) + 2.25f, -51.4f);
            camCtrl.cam.transform.SetPositionAndRotation(snpCamPos, Quaternion.LookRotation((snpTarget - snpCamPos).normalized, Vector3.up));
            Shader.SetGlobalVector("_Stage8ActiveCamPos", snpCamPos);
        }
        yield return null;
        yield return new WaitForEndOfFrame();
        CaptureScreenPng(Path.Combine(outDir, "unity_sniper_autostance.png"));

        var sb = new StringBuilder();
        sb.AppendLine("{");
        sb.AppendLine("  \"engine\": \"unity_6000.7.0b10\",");
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"infantry_scale\": {0:0.00},", inf != null ? inf.infantryScale : 1.15f));
        sb.AppendLine("  \"sniper_autostance\": [");
        if (inf != null)
        {
            for (int r = 0; r < inf.LastStanceReports.Count; r++)
            {
                var rep = inf.LastStanceReports[r];
                string comma = r + 1 < inf.LastStanceReports.Count ? "," : "";
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "    {{\"name\":\"{0}\",\"team\":\"{1}\",\"stance\":\"{2}\",\"reason\":\"{3}\",\"slope_deg\":{4:0.00},\"prone_los\":{5},\"kneel_los\":{6}}}{7}",
                    rep.name, rep.team, rep.stance, rep.reason.Replace("\"", "'"), rep.slopeDeg,
                    rep.proneLosClear ? "true" : "false", rep.kneelLosClear ? "true" : "false", comma));
            }
        }
        sb.AppendLine("  ]");
        sb.AppendLine("}");
        File.WriteAllText(Path.Combine(outDir, "infantry_showcase_unity.json"), sb.ToString(), new UTF8Encoding(false));
        Debug.Log($"[Stage9A] Infantry Showcase PASS: {outDir}");
        Application.Quit(0);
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
