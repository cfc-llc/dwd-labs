using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

public class Stage8FpsLogger : MonoBehaviour
{
    Stage8Controller controller;
    Stage8Viewer viewer;

    string logPath;
    string tag = "fps_log";
    string startLocalStr;
    string gpuName;

    float startWallTime;
    double lastWallTime;
    float bucketElapsed = 0f;
    float flushTimer = 0f;
    float nextBucketEnd = 1f;

    readonly List<float> allFrameMs = new List<float>(32768);
    readonly List<float> bucketFrameMs = new List<float>(512);
    readonly List<string> bucketRows = new List<string>(2048);

    double sumMs = 0.0;
    float minFrameMs = float.MaxValue;
    float maxFrameMs = 0f;
    bool initialized = false;
    bool finalized = false;

    const int MaxStoredSamples = 500000;

    public void Initialize(Stage8Controller ctrl, Stage8Viewer vw)
    {
        if (initialized) return;
        controller = ctrl;
        viewer = vw;

        string outDir = null;
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (string.Equals(a, "-fpsOutDir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                outDir = args[++i];
            else if (a.StartsWith("-fpsOutDir=", StringComparison.OrdinalIgnoreCase))
                outDir = a.Substring("-fpsOutDir=".Length);
            else if (string.Equals(a, "-fpsTag", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                tag = args[++i];
            else if (a.StartsWith("-fpsTag=", StringComparison.OrdinalIgnoreCase))
                tag = a.Substring("-fpsTag=".Length);
        }

        if (string.IsNullOrWhiteSpace(tag)) tag = "fps_log";
        if (string.IsNullOrWhiteSpace(outDir))
        {
#if UNITY_EDITOR
            var parent = Directory.GetParent(Application.dataPath);
            outDir = parent != null ? Path.Combine(parent.FullName, "Logs") : Application.persistentDataPath;
#else
            outDir = Path.GetDirectoryName(Application.dataPath);
            if (string.IsNullOrWhiteSpace(outDir)) outDir = Application.persistentDataPath;
#endif
        }

        try { Directory.CreateDirectory(outDir); }
        catch { outDir = Application.persistentDataPath; Directory.CreateDirectory(outDir); }

        DateTime now = DateTime.Now;
        startLocalStr = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        string stamp = now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        logPath = Path.Combine(outDir, $"{tag}_{stamp}.csv");

        gpuName = (SystemInfo.graphicsDeviceName ?? "Unknown").Replace(',', ' ').Replace('\n', ' ').Replace('\r', ' ');
        startWallTime = Time.realtimeSinceStartup;
        lastWallTime = Time.realtimeSinceStartupAsDouble;
        initialized = true;
    }

    void Update()
    {
        if (!initialized || finalized) return;

        double nowWall = Time.realtimeSinceStartupAsDouble;
        double msD = (nowWall - lastWallTime) * 1000.0;
        lastWallTime = nowWall;
        if (msD <= 0.001 || msD >= 5000.0) return;

        float dt = (float)(msD * 0.001);
        float ms = (float)msD;
        float elapsed = Time.realtimeSinceStartup - startWallTime;

        if (elapsed >= 0.5f)
        {
            if (allFrameMs.Count < MaxStoredSamples)
                allFrameMs.Add(ms);
            sumMs += ms;
            if (ms < minFrameMs) minFrameMs = ms;
            if (ms > maxFrameMs) maxFrameMs = ms;
        }

        bucketElapsed += dt;
        bucketFrameMs.Add(ms);

        if (elapsed >= nextBucketEnd && bucketFrameMs.Count > 0)
        {
            RecordBucketRow(elapsed);
            while (nextBucketEnd <= elapsed) nextBucketEnd += 1f;
        }

        flushTimer += dt;
        if (flushTimer >= 2.0f)
        {
            flushTimer = 0f;
            FlushFile("RUNNING");
        }
    }

    void RecordBucketRow(float elapsed)
    {
        int n = bucketFrameMs.Count;
        double bSum = 0.0;
        for (int i = 0; i < n; i++) bSum += bucketFrameMs[i];
        float avgMs = (float)(bSum / n);
        float avgFps = 1000f / Mathf.Max(avgMs, 1e-4f);

        bucketFrameMs.Sort();
        int p99Idx = Mathf.Clamp((int)Math.Ceiling(n * 0.99) - 1, 0, n - 1);
        float p99Ms = bucketFrameMs[p99Idx];
        int slowN = Mathf.Max(1, (int)Math.Ceiling(n * 0.01));
        double slowSum = 0.0;
        for (int i = n - slowN; i < n; i++) slowSum += bucketFrameMs[i];
        float low1Fps = 1000f / Mathf.Max((float)(slowSum / slowN), 1e-4f);

        string weather = controller != null ? controller.currentState : "unknown";
        string cam = "free";
        if (controller != null && controller.activeCamIndex >= 0)
            cam = $"V{controller.activeCamIndex + 1}";
        else if (viewer != null && viewer.flythroughActive)
            cam = "flythrough";
        int tanks = controller != null ? controller.stressTankCount : 1;
        string res = $"{Screen.width}x{Screen.height}";

        bucketRows.Add(string.Format(CultureInfo.InvariantCulture,
            "{0:F1},{1},{2},{3},{4},{5},{6:F2},{7:F2},{8:F2},{9:F2}",
            elapsed, res, weather, cam, tanks, n, avgFps, avgMs, p99Ms, low1Fps));

        bucketFrameMs.Clear();
        bucketElapsed = 0f;
    }

    void FlushFile(string status)
    {
        if (!initialized || string.IsNullOrEmpty(logPath)) return;
        try
        {
            float elapsed = Mathf.Max(0f, Time.realtimeSinceStartup - startWallTime);
            int total = allFrameMs.Count;
            double avgFps = 0.0, low1Fps = 0.0, p99Ms = 0.0, minFps = 0.0, maxFps = 0.0;
            if (total > 0)
            {
                double avgMs = sumMs / total;
                avgFps = 1000.0 / Math.Max(avgMs, 1e-4);
                var sorted = new List<float>(allFrameMs);
                sorted.Sort();
                int p99Idx = Mathf.Clamp((int)Math.Ceiling(total * 0.99) - 1, 0, total - 1);
                p99Ms = sorted[p99Idx];
                int slowN = Math.Max(1, (int)Math.Ceiling(total * 0.01));
                double slowSum = 0.0;
                for (int i = total - slowN; i < total; i++) slowSum += sorted[i];
                low1Fps = 1000.0 / Math.Max(slowSum / slowN, 1e-4);
                minFps = 1000.0 / Math.Max(maxFrameMs, 1e-4);
                maxFps = 1000.0 / Math.Max(minFrameMs, 1e-4);
            }

            var sb = new StringBuilder(4096);
            sb.AppendFormat(CultureInfo.InvariantCulture,
                "# FPS Log | tag={0} | start_local={1} | resolution={2}x{3} | gpu={4}\n",
                tag, startLocalStr, Screen.width, Screen.height, gpuName);
            sb.AppendFormat(CultureInfo.InvariantCulture,
                "# SUMMARY | status={0} | duration_s={1:F2} | total_frames={2} | avg_fps={3:F2} | low1_fps={4:F2} | p99_ms={5:F2} | min_fps={6:F2} | max_fps={7:F2}\n",
                status, elapsed, total, avgFps, low1Fps, p99Ms, minFps, maxFps);
            sb.Append("elapsed_s,resolution,weather,camera,tanks,frames_1s,avg_fps_1s,avg_ms_1s,p99_ms_1s,low1_fps_1s\n");
            for (int i = 0; i < bucketRows.Count; i++)
            {
                sb.Append(bucketRows[i]).Append('\n');
            }

            File.WriteAllText(logPath, sb.ToString(), new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[Stage8FpsLogger] Failed writing FPS log: {ex.Message}");
        }
    }

    void OnApplicationQuit()
    {
        if (!initialized || finalized) return;
        if (bucketFrameMs.Count > 0)
            RecordBucketRow(Mathf.Max(0f, Time.realtimeSinceStartup - startWallTime));
        finalized = true;
        FlushFile("COMPLETED");
    }

    void OnDestroy()
    {
        if (!initialized || finalized) return;
        if (bucketFrameMs.Count > 0)
            RecordBucketRow(Mathf.Max(0f, Time.realtimeSinceStartup - startWallTime));
        finalized = true;
        FlushFile("COMPLETED");
    }
}
