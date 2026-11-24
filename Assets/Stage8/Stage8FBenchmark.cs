using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

public class Stage8FBenchmark : MonoBehaviour
{
    void Start()
    {
        var args = Environment.GetCommandLineArgs();
        if (!args.Any(a => string.Equals(a, "--bench", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(a, "-stage8Bench", StringComparison.OrdinalIgnoreCase)))
            return;

        string outDir = GetArg(args, "--out", "");
        if (string.IsNullOrEmpty(outDir))
            outDir = Path.Combine(Environment.CurrentDirectory, "bench_out");

        float secondsPerCell = float.TryParse(GetArg(args, "--seconds", "5"), NumberStyles.Float, CultureInfo.InvariantCulture, out float sec) ? Mathf.Max(1f, sec) : 5f;
        bool runFlythrough = args.Any(a => string.Equals(a, "--flythrough", StringComparison.OrdinalIgnoreCase));

        StartCoroutine(RunBenchmark(outDir, secondsPerCell, runFlythrough));
    }

    static string GetArg(string[] args, string flag, string def)
    {
        for (int i = 0; i + 1 < args.Length; i++)
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return def;
    }

    IEnumerator RunBenchmark(string outDir, float secondsPerCell, bool runFlythrough)
    {
        Directory.CreateDirectory(outDir);
        if (QualitySettings.names.Length > 1) QualitySettings.SetQualityLevel(1, true);
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        Application.runInBackground = true;
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);

        var ctrl = FindFirstObjectByType<Stage8Controller>();
        if (ctrl) ctrl.SetQualityIndex(2);
        var viewer = FindFirstObjectByType<Stage8Viewer>();
        if (viewer) viewer.hudVisible = false;

        yield return null;
        yield return null;

        var rows = new List<string> { "tanks,shot,state,avg_fps,low1_fps,min_fps,max_fps,frame_ms,frames" };
        var summaryEntries = new List<string>();

        int[] tankCounts = { 1, 200, 500 };
        string[] weathers = { "noon", "rain", "aurora" };

        var cells = new List<(int tanks, string shot, string state)>();
        foreach (int tc in tankCounts)
            foreach (string w in weathers)
                cells.Add((tc, "V1", w));
        foreach (string shot in new[] { "V2", "V3", "V4" })
            foreach (string w in weathers)
                cells.Add((1, shot, w));

        foreach (var cell in cells)
        {
            ctrl.SetStressTankCount(cell.tanks);
            ctrl.SetState(cell.state);
            ctrl.SelectCamera(Stage8Capture.ShotToCamIndex(cell.shot));
            if (viewer) viewer.flythroughActive = false;

            for (int w = 0; w < 24; w++) yield return null;

            var dts = new List<double>(600);
            double startT = Time.realtimeSinceStartupAsDouble;
            double prevT = startT;
            while (Time.realtimeSinceStartupAsDouble - startT < secondsPerCell)
            {
                yield return null;
                double nowT = Time.realtimeSinceStartupAsDouble;
                dts.Add(nowT - prevT);
                prevT = nowT;
            }
            dts.Sort();
            double meanDt = dts.Average();
            double avgFps = 1.0 / Math.Max(meanDt, 1e-5);
            int slowCount = Math.Max(1, (int)Math.Ceiling(dts.Count * 0.01));
            double low1AvgDt = dts.Skip(dts.Count - slowCount).Average();
            double low1Fps = 1.0 / Math.Max(low1AvgDt, 1e-5);
            double minFps = 1.0 / Math.Max(dts[dts.Count - 1], 1e-5);
            double maxFps = 1.0 / Math.Max(dts[0], 1e-5);

            rows.Add(string.Format(CultureInfo.InvariantCulture,
                "{0},{1},{2},{3:0.00},{4:0.00},{5:0.00},{6:0.00},{7:0.00},{8}",
                cell.tanks, cell.shot, cell.state, avgFps, low1Fps, minFps, maxFps, meanDt * 1000.0, dts.Count));
            summaryEntries.Add(string.Format(CultureInfo.InvariantCulture,
                "    \"{0}_{1}_{2}\": {{ \"avg_fps\": {3:0.0}, \"low1_fps\": {4:0.0} }}",
                cell.tanks, cell.shot, cell.state, avgFps, low1Fps));

            if (cell.tanks == 500 && cell.shot == "V1")
            {
                var tex = Stage8Capture.CaptureCameraOrScreen(ctrl.GetActiveCamera(), 1920, 1080, ctrl);
                if (tex != null)
                {
                    File.WriteAllBytes(Path.Combine(outDir, $"V1_500tanks_{cell.state}.png"), tex.EncodeToPNG());
                    DestroyImmediate(tex);
                }
            }
        }

        if (runFlythrough && viewer != null)
        {
            ctrl.SetStressTankCount(500);
            ctrl.SetState("noon");
            viewer.flythroughActive = true;
            ctrl.SelectCamera(-1);
            for (int f = 0; f < 3; f++)
            {
                for (int s = 0; s < 35; s++) yield return null;
                var tex = Stage8Capture.CaptureCameraOrScreen(ctrl.GetActiveCamera(), 1920, 1080, ctrl);
                if (tex != null)
                {
                    File.WriteAllBytes(Path.Combine(outDir, $"flythrough_500tanks_{f}.png"), tex.EncodeToPNG());
                    DestroyImmediate(tex);
                }
            }
            viewer.flythroughActive = false;
        }

        File.WriteAllLines(Path.Combine(outDir, "bench_fps.csv"), rows, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(outDir, "bench_summary.json"),
            "{\n  \"gpu\": \"" + SystemInfo.graphicsDeviceName + "\",\n  \"cells\": {\n" +
            string.Join(",\n", summaryEntries) + "\n  }\n}", new UTF8Encoding(false));

        Application.Quit(0);
    }
}
