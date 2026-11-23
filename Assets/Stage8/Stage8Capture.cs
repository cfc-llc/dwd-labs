using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public class Stage8Capture : MonoBehaviour
{
    public static bool IsCapturing { get; private set; }

    void Start()
    {
        IsCapturing = false;
        var args = Environment.GetCommandLineArgs();
        if (HasArg(args, "--bench") || HasArg(args, "-stage8Bench"))
            return;

        string outDir = GetArg(args, "-stage8Out", "");
        if (string.IsNullOrEmpty(outDir)) return;

        string shotsRaw = GetArg(args, "-stage8Shots", "V1,V2,V3,V4");
        string statesRaw = GetArg(args, "-stage8States", "noon,rain,aurora");
        bool measureFps = GetArg(args, "-stage8Fps", "0") == "1";
        int width = int.TryParse(GetArg(args, "-stage8Width", "1920"), out int w) ? w : 1920;
        int height = int.TryParse(GetArg(args, "-stage8Height", "1080"), out int h) ? h : 1080;

        Debug.Log($"[Stage8Capture] Starting capture -> out={outDir}, shots={shotsRaw}, states={statesRaw}, fps={measureFps}, {width}x{height}");
        StartCoroutine(RunCapture(outDir, shotsRaw.Split(','), statesRaw.Split(','), measureFps, width, height));
    }

    static bool HasArg(string[] args, string flag)
        => args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

    static string GetArg(string[] args, string flag, string def)
    {
        for (int i = 0; i + 1 < args.Length; i++)
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return def;
    }

    IEnumerator RunCapture(string outDir, string[] shots, string[] states, bool measureFps, int width, int height)
    {
        IsCapturing = true;
        Directory.CreateDirectory(outDir);
        if (QualitySettings.names.Length > 1) QualitySettings.SetQualityLevel(1, true);
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        Application.runInBackground = true;
        Screen.SetResolution(width, height, FullScreenMode.Windowed);

        var ctrl = FindFirstObjectByType<Stage8Controller>();
        var viewer = FindFirstObjectByType<Stage8Viewer>();
        if (viewer) viewer.hudVisible = false;

        yield return null;
        yield return null;

        var missing = new List<string>();
        var fpsRows = new List<string> { "shot,state,avg_ms,p99_ms,avg_fps,low1_fps,frames" };
        var capturedFiles = new List<string>();
        string lastState = "noon";

        foreach (string rawState in states)
        {
            string state = rawState.Trim();
            if (string.IsNullOrEmpty(state)) continue;
            lastState = state;
            ctrl.SetState(state);
            yield return null;

            foreach (string rawShot in shots)
            {
                string shot = rawShot.Trim();
                if (string.IsNullOrEmpty(shot)) continue;
                int camIdx = ShotToCamIndex(shot);
                ctrl.SelectCamera(camIdx);
                var cam = ctrl.GetActiveCamera();
                if (!cam)
                {
                    missing.Add($"{shot}_{state}: camera missing");
                    continue;
                }

                var desc = new RenderTextureDescriptor(width, height, RenderTextureFormat.ARGB32, 24)
                {
                    sRGB = true,
                    msaaSamples = 1
                };
                var rt = new RenderTexture(desc);
                var prevTarget = cam.targetTexture;
                cam.targetTexture = rt;

                // Warmup full Unity frames (never WaitForEndOfFrame which can hang in -batchmode!)
                for (int i = 0; i < 6; i++)
                    yield return null;

                if (measureFps)
                {
                    var msList = new List<double>(1200);
                    double startT = Time.realtimeSinceStartupAsDouble;
                    double prevT = startT;
                    while (Time.realtimeSinceStartupAsDouble - startT < 10.0)
                    {
                        yield return null;
                        double nowT = Time.realtimeSinceStartupAsDouble;
                        msList.Add((nowT - prevT) * 1000.0);
                        prevT = nowT;
                    }
                    msList.Sort();
                    double avgMs = msList.Average();
                    int slowCount = Math.Max(1, (int)Math.Ceiling(msList.Count * 0.01));
                    double low1AvgMs = msList.Skip(msList.Count - slowCount).Average();
                    double p99Ms = msList[Math.Clamp((int)Math.Ceiling(msList.Count * 0.99) - 1, 0, msList.Count - 1)];
                    fpsRows.Add(string.Format(CultureInfo.InvariantCulture,
                        "{0},{1},{2:F3},{3:F3},{4:F2},{5:F2},{6}",
                        shot, state, avgMs, p99Ms, 1000.0 / Math.Max(avgMs, 1e-4), 1000.0 / Math.Max(low1AvgMs, 1e-4), msList.Count));
                }

                yield return null;

                RenderTexture prevActive = RenderTexture.active;
                RenderTexture.active = rt;
                var img = new Texture2D(width, height, TextureFormat.RGB24, false);
                img.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                img.Apply(false, false);

                string fileName = $"{shot}_{state}.png";
                File.WriteAllBytes(Path.Combine(outDir, fileName), img.EncodeToPNG());
                capturedFiles.Add(fileName);
                Debug.Log($"[Stage8Capture] Saved {fileName}");

                DestroyImmediate(img);
                RenderTexture.active = prevActive;
                cam.targetTexture = prevTarget;
                rt.Release();
                DestroyImmediate(rt);
            }
        }

        if (measureFps)
            File.WriteAllLines(Path.Combine(outDir, "fps.csv"), fpsRows, new UTF8Encoding(false));

        WriteQualityJson(Path.Combine(outDir, "quality.json"), ctrl, lastState, width, height);
        WriteCaptureJson(Path.Combine(outDir, "capture.json"), capturedFiles, missing, width, height);

        IsCapturing = false;
        Debug.Log($"[Stage8Capture] Done: files={capturedFiles.Count}, missing={missing.Count}");
        if (Application.isBatchMode)
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.Exit(missing.Count == 0 && capturedFiles.Count > 0 ? 0 : 2);
#else
            Application.Quit(missing.Count == 0 && capturedFiles.Count > 0 ? 0 : 2);
#endif
        }
    }

    public static int ShotToCamIndex(string shot)
    {
        string s = shot.ToUpperInvariant();
        if (s == "V2") return 1;
        if (s == "V3") return 2;
        if (s == "V4") return 3;
        if (s == "V5" || s == "V3B") return 4;
        return 0;
    }

    public static Texture2D CaptureCameraOrScreen(Camera cam, int width, int height, Stage8Controller ctrl = null)
    {
        if (cam != null)
        {
            if (ctrl == null) ctrl = FindFirstObjectByType<Stage8Controller>();
            if (ctrl != null)
            {
                ctrl.RenderPlanarReflectionNow(cam);
                ctrl.RenderInstancedNow();
            }
            var desc = new RenderTextureDescriptor(width, height, RenderTextureFormat.ARGB32, 24)
            {
                sRGB = true,
                msaaSamples = 1
            };
            var rt = new RenderTexture(desc);
            var prev = cam.targetTexture;
            cam.targetTexture = rt;
            cam.Render();
            cam.targetTexture = prev;

            RenderTexture prevActive = RenderTexture.active;
            RenderTexture.active = rt;
            var outTex = new Texture2D(width, height, TextureFormat.RGB24, false, false);
            outTex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            outTex.Apply(false, false);
            RenderTexture.active = prevActive;
            rt.Release();
            DestroyImmediate(rt);
            return outTex;
        }
        return ScreenCapture.CaptureScreenshotAsTexture();
    }

    static void WriteQualityJson(string path, Stage8Controller ctrl, string stateUsed, int width, int height)
    {
        string tmMode = "Off";
        if (ctrl != null && ctrl.postVolume != null && ctrl.postVolume.sharedProfile != null &&
            ctrl.postVolume.sharedProfile.TryGet<Tonemapping>(out var tm) && tm.active)
        {
            tmMode = tm.mode.value.ToString();
        }
        var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        int msaa = urp != null ? urp.msaaSampleCount : 1;
        int shadowRes = urp != null ? urp.mainLightShadowmapResolution : 0;
        float shadowDist = urp != null ? urp.shadowDistance : 0f;

        string json = "{\n" +
            $"  \"engine\": \"Unity {Application.unityVersion}\",\n" +
            $"  \"pipeline\": \"URP 17.6 ForwardPlus\",\n" +
            $"  \"quality_level\": \"{(QualitySettings.GetQualityLevel() < QualitySettings.names.Length ? QualitySettings.names[QualitySettings.GetQualityLevel()] : "PC")}\",\n" +
            $"  \"resolution\": [{width}, {height}],\n" +
            $"  \"msaa\": {msaa},\n" +
            $"  \"tonemapping\": \"{tmMode}\",\n" +
            $"  \"shadow_resolution\": {shadowRes},\n" +
            $"  \"shadow_distance_m\": {shadowDist.ToString("0.0", CultureInfo.InvariantCulture)},\n" +
            $"  \"shadow_normal_bias\": {(ctrl && ctrl.sunLight ? ctrl.sunLight.shadowNormalBias.ToString("0.###", CultureInfo.InvariantCulture) : "0")},\n" +
            $"  \"state_used\": \"{stateUsed}\",\n" +
            $"  \"volumetric_fog\": \"RenderGraph Half-Res Raymarch + MainLight Shadow Shafts\"\n" +
            "}";
        File.WriteAllText(path, json, new UTF8Encoding(false));
    }

    static void WriteCaptureJson(string path, List<string> files, List<string> missing, int w, int h)
    {
        string filesArr = string.Join(", ", files.Select(f => $"\"{f}\""));
        string missArr = string.Join(", ", missing.Select(f => $"\"{f}\""));
        string json = "{\n" +
            $"  \"width\": {w},\n" +
            $"  \"height\": {h},\n" +
            $"  \"files\": [{filesArr}],\n" +
            $"  \"missing\": [{missArr}]\n" +
            "}";
        File.WriteAllText(path, json, new UTF8Encoding(false));
    }
}
