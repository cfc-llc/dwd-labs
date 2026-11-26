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

        int width = int.TryParse(GetArg(args, "-stage8Width", "1920"), out int w) ? w : 1920;
        int height = int.TryParse(GetArg(args, "-stage8Height", "1080"), out int h) ? h : 1080;

        if (HasArg(args, "-stage8Walkaround"))
        {
            Debug.Log($"[Stage8Capture] Starting walkaround close-up captures -> out={outDir}, {width}x{height}");
            StartCoroutine(RunWalkaround(outDir, width, height));
            return;
        }

        if (HasArg(args, "-stage8DiagR7"))
        {
            Debug.Log($"[Stage8Capture] Starting r7 diagnostic captures -> out={outDir}, {width}x{height}");
            StartCoroutine(RunDiagR7(outDir, width, height));
            return;
        }

        if (HasArg(args, "-stage8CurbCloseup"))
        {
            Debug.Log($"[Stage8Capture] Starting T-junction curb close-up captures -> out={outDir}, {width}x{height}");
            StartCoroutine(RunCurbCloseup(outDir, width, height));
            return;
        }

        if (HasArg(args, "-stage8Sr71Closeup"))
        {
            Debug.Log($"[Stage8Capture] Starting SR-71 close-up raindrop captures -> out={outDir}, {width}x{height}");
            StartCoroutine(RunSr71Closeup(outDir, width, height));
            return;
        }

        if (HasArg(args, "-stage8LightningShowcase"))
        {
            Debug.Log($"[Stage8Capture] Starting lightning & engine-fire showcase captures -> out={outDir}, {width}x{height}");
            StartCoroutine(RunLightningShowcase(outDir, width, height));
            return;
        }

        string shotsRaw = GetArg(args, "-stage8Shots", "V1,V2,V3,V4");
        string statesRaw = GetArg(args, "-stage8States", "noon,rain,aurora");
        bool measureFps = GetArg(args, "-stage8Fps", "0") == "1";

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

    IEnumerator RunCurbCloseup(string outDir, int width, int height)
    {
        IsCapturing = true;
        Directory.CreateDirectory(outDir);
        if (QualitySettings.names.Length > 1) QualitySettings.SetQualityLevel(1, true);
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        Application.runInBackground = true;
        Screen.SetResolution(width, height, FullScreenMode.Windowed);

        var ctrl = FindFirstObjectByType<Stage8Controller>();
        if (ctrl == null || ctrl.freeCamera == null)
        {
            Debug.LogError("[Stage8Capture] Missing Stage8Controller or freeCamera for curb closeup");
            IsCapturing = false;
#if UNITY_EDITOR
            if (Application.isBatchMode) UnityEditor.EditorApplication.Exit(2);
#else
            Application.Quit(2);
#endif
            yield break;
        }

        yield return null;
        yield return null;

        Camera cam = ctrl.freeCamera;
        cam.fieldOfView = 40f;
        Vector3 pos = new Vector3(16.0f, 6.5f, -52.0f);
        Vector3 look = new Vector3(20.5f, 0.2f, -45.5f);
        foreach (var st in new[] { "noon", "rain" })
        {
            ctrl.SetState(st);
            ctrl.SelectCamera(-1);
            cam.transform.SetPositionAndRotation(pos, Quaternion.LookRotation((look - pos).normalized, Vector3.up));
            for (int i = 0; i < 12; i++) yield return null;
            var img = CaptureCameraOrScreen(cam, width, height, ctrl);
            File.WriteAllBytes(Path.Combine(outDir, $"Tjunction_{st}.png"), img.EncodeToPNG());
            DestroyImmediate(img);
        }

        if (ctrl.HeroSR71 != null)
        {
            float minY = float.MaxValue;
            var filters = ctrl.HeroSR71.GetComponentsInChildren<MeshFilter>(true);
            foreach (var mf in filters)
            {
                if (mf.sharedMesh == null) continue;
                var m2w = mf.transform.localToWorldMatrix;
                foreach (var v in mf.sharedMesh.vertices)
                {
                    float wy = m2w.MultiplyPoint3x4(v).y;
                    if (wy < minY) minY = wy;
                }
            }
            var lowPts = new List<Vector3>();
            Vector3 lowCentroid = Vector3.zero;
            if (minY < float.MaxValue)
            {
                foreach (var mf in filters)
                {
                    if (mf.sharedMesh == null) continue;
                    var m2w = mf.transform.localToWorldMatrix;
                    foreach (var v in mf.sharedMesh.vertices)
                    {
                        Vector3 wp = m2w.MultiplyPoint3x4(v);
                        if (wp.y <= minY + 0.12f)
                        {
                            lowPts.Add(wp);
                            lowCentroid += wp;
                        }
                    }
                }
            }
            if (lowPts.Count > 0)
            {
                lowCentroid /= lowPts.Count;
                Vector3 noseWheelPos = lowPts[0];
                float bestDistSq = -1f;
                foreach (var wp in lowPts)
                {
                    Vector2 d = new Vector2(wp.x - lowCentroid.x, wp.z - lowCentroid.z);
                    if (d.sqrMagnitude > bestDistSq)
                    {
                        bestDistSq = d.sqrMagnitude;
                        noseWheelPos = wp;
                    }
                }
                Vector3 noseDir = new Vector3(noseWheelPos.x - lowCentroid.x, 0f, noseWheelPos.z - lowCentroid.z).normalized;
                if (noseDir.sqrMagnitude < 1e-4f) noseDir = ctrl.HeroSR71.transform.forward;
                Vector3 side = Vector3.Cross(Vector3.up, noseDir).normalized;

                Vector3 wheelCamPos = noseWheelPos + side * 6.5f + Vector3.up * 0.95f;
                Vector3 wheelLook = noseWheelPos + Vector3.up * 0.65f;
                cam.fieldOfView = 40f;
                foreach (var st in new[] { "noon", "rain" })
                {
                    ctrl.SetState(st);
                    ctrl.SelectCamera(-1);
                    cam.transform.SetPositionAndRotation(wheelCamPos, Quaternion.LookRotation((wheelLook - wheelCamPos).normalized, Vector3.up));
                    for (int i = 0; i < 12; i++) yield return null;
                    var wImg = CaptureCameraOrScreen(cam, width, height, ctrl);
                    File.WriteAllBytes(Path.Combine(outDir, $"SR71_Wheel_{st}.png"), wImg.EncodeToPNG());
                    DestroyImmediate(wImg);
                }

                Vector3 frontPos = noseWheelPos + noseDir * 11.5f + side * 2.5f + Vector3.up * 4.6f;
                Vector3 frontLook = Vector3.Lerp(noseWheelPos, lowCentroid, 0.55f) + Vector3.up * 1.2f;
                cam.fieldOfView = 44f;
                ctrl.SetState("aurora");
                ctrl.SelectCamera(-1);
                cam.transform.SetPositionAndRotation(frontPos, Quaternion.LookRotation((frontLook - frontPos).normalized, Vector3.up));
                for (int i = 0; i < 16; i++) yield return null;
                var fImg = CaptureCameraOrScreen(cam, width, height, ctrl);
                File.WriteAllBytes(Path.Combine(outDir, "SR71_FrontNight_aurora.png"), fImg.EncodeToPNG());
                DestroyImmediate(fImg);
            }
        }

        Debug.Log("[Stage8Capture] Curb closeup & SR-71 wheel/night diagnostics saved");
        IsCapturing = false;
#if UNITY_EDITOR
        if (Application.isBatchMode) UnityEditor.EditorApplication.Exit(0);
#else
        Application.Quit(0);
#endif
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
        if (HasArg(Environment.GetCommandLineArgs(), "-stage8NoScgi") && ctrl != null)
            ctrl.optSurfaceCacheGI = false;
        if (viewer) viewer.hudVisible = false;

        yield return null;
        yield return null;
        if (ctrl != null) ctrl.SetAutoLightningEnabled(false);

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

                // Warmup full Unity frames so SCGI temporal accumulation settles cleanly (never WaitForEndOfFrame which can hang in -batchmode!)
                for (int i = 0; i < 36; i++)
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
#if UNITY_EDITOR
        if (Application.isBatchMode)
            UnityEditor.EditorApplication.Exit(missing.Count == 0 && capturedFiles.Count > 0 ? 0 : 2);
#else
        Application.Quit(missing.Count == 0 && capturedFiles.Count > 0 ? 0 : 2);
#endif
    }

    IEnumerator RunWalkaround(string outDir, int width, int height)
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
        if (HasArg(Environment.GetCommandLineArgs(), "-stage8NoScgi") && ctrl != null)
            ctrl.optSurfaceCacheGI = false;
        if (viewer) viewer.hudVisible = false;

        yield return null;
        yield return null;
        if (ctrl != null) ctrl.SetAutoLightningEnabled(false);

        Camera freeCam = ctrl != null ? ctrl.freeCamera : null;
        if (ctrl == null || freeCam == null)
        {
            Debug.LogError("[Stage8Capture] Walkaround missing Stage8Controller or freeCamera");
            if (Application.isBatchMode)
            {
#if UNITY_EDITOR
                UnityEditor.EditorApplication.Exit(2);
#else
                Application.Quit(2);
#endif
            }
            yield break;
        }

        // Dynamically resolve landmark & detail bounds in current scene
        Vector3 heroPos = ctrl.HeroSR71 != null ? ctrl.HeroSR71.transform.position
            : (ctrl.tankRoot ? ctrl.tankRoot.transform.position : Vector3.zero);
        Vector3 hlMid = (ctrl.headlightLeft && ctrl.headlightRight)
            ? 0.5f * (ctrl.headlightLeft.transform.position + ctrl.headlightRight.transform.position)
            : heroPos + Vector3.up * 1.4f;
        Vector3 hlFwd = ctrl.headlightLeft ? ctrl.headlightLeft.transform.forward : Vector3.right;
        Vector3 rigPos = ctrl.lookdevEmissiveLight ? ctrl.lookdevEmissiveLight.transform.position : heroPos + new Vector3(30f, 1f, 10f);

        Bounds? lakeBounds = GameObject.Find("Lake_WaterPlane")?.GetComponent<Renderer>()?.bounds;
        float waterY = ctrl.sceneData != null ? ctrl.sceneData.waterLevelY : -1.65f;
        Vector3 lakeCtr = lakeBounds.HasValue ? lakeBounds.Value.center : new Vector3(0f, waterY, 0f);
        Vector3 lakeExt = lakeBounds.HasValue ? lakeBounds.Value.extents : new Vector3(35f, 0.5f, 30f);

        // Closest foreground tree root collar near Hero / V3
        Vector3 treeBase = heroPos + new Vector3(-8f, 0f, 12f);
        float bestTreeDist = float.MaxValue;
        Bounds? puddle0Bounds = null;
        Vector3 rockFocus = heroPos + new Vector3(-7f, 0.8f, 6f);
        float bestRockDist = float.MaxValue;

        foreach (var mr in FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
        {
            string nm = mr.gameObject.name;
            if (nm.StartsWith("Tree_"))
            {
                float d = Vector3.Distance(mr.bounds.center, heroPos);
                if (d < bestTreeDist)
                {
                    bestTreeDist = d;
                    treeBase = new Vector3(mr.bounds.center.x, mr.bounds.min.y, mr.bounds.center.z);
                }
            }
            else if (nm.IndexOf("Puddle", StringComparison.OrdinalIgnoreCase) >= 0 && !puddle0Bounds.HasValue)
            {
                puddle0Bounds = mr.bounds;
            }
            else if (nm.StartsWith("Boulder_Inst_") || nm == "Rock_ForeRight")
            {
                float d = Vector3.Distance(mr.bounds.center, heroPos);
                if (d < bestRockDist && d > 3.5f)
                {
                    bestRockDist = d;
                    rockFocus = mr.bounds.center;
                }
            }
        }

        Vector3 puddleCtr = (ctrl.sceneData != null && ctrl.sceneData.puddles != null && ctrl.sceneData.puddles.Length > 0)
            ? new Vector3(ctrl.sceneData.puddles[0].cx, ctrl.sceneData.puddles[0].surfaceY, ctrl.sceneData.puddles[0].cz)
            : (puddle0Bounds.HasValue ? puddle0Bounds.Value.center : heroPos + new Vector3(12f, 0f, -6f));
        ctrl.SetState("noon");
        Vector3 noonSunDir = ctrl.sunLight != null ? -ctrl.sunLight.transform.forward : new Vector3(0.79055f, 0.5225f, -0.3194f).normalized;
        Vector3 sunHoriz = new Vector3(noonSunDir.x, 0f, noonSunDir.z).normalized;
        Vector3 w1Pos = lakeCtr - sunHoriz * Mathf.Max(14f, Mathf.Min(lakeExt.x, lakeExt.z) * 0.72f) + Vector3.up * 3.1f;
        Vector3 w1Look = w1Pos + sunHoriz * 55f + Vector3.up * 9.5f;

        Vector3 rigBase = rigPos - Vector3.up * 1.4f;
        Vector3 hlSide = Vector3.Cross(Vector3.up, hlFwd).normalized;
        Vector3 w2Pos = ctrl.HeroSR71 != null ? (rigBase + new Vector3(-4.5f, 2.2f, -4.5f)) : (hlMid + hlFwd * 13.5f + hlSide * 7.2f + Vector3.up * 2.1f);
        Vector3 w2Look = ctrl.HeroSR71 != null ? (rigBase + new Vector3(0f, 1.15f, 0f)) : (hlMid + hlFwd * 3.8f + Vector3.down * 0.35f);

        Vector3 w3Pos = rigBase + new Vector3(-3.8f, 2.3f, -4.4f);
        Vector3 w3Look = rigBase + new Vector3(0.0f, 1.15f, 0.0f);

        Vector3 w4Pos = lakeCtr + new Vector3(lakeExt.x * 0.62f, 2.5f, -lakeExt.z * 0.72f);
        Vector3 w4Look = lakeCtr + new Vector3(lakeExt.x * 0.22f, -0.25f, -lakeExt.z * 0.28f);

        Vector3 w5Pos = puddleCtr + new Vector3(-3.6f, 1.35f, -4.1f);
        Vector3 w5Look = puddleCtr + new Vector3(0.15f, -0.04f, 0.15f);

        Vector3 w6Pos = treeBase + new Vector3(-3.3f, 1.45f, -3.5f);
        Vector3 w6Look = treeBase + new Vector3(0f, 0.85f, 0f);

        Vector3 w7Pos = puddleCtr + new Vector3(-8.5f, 3.4f, -3.5f);
        Vector3 w7Look = 0.5f * (puddleCtr + heroPos) + Vector3.up * 0.2f;

        Vector3 tankSideDir = (rockFocus - heroPos);
        tankSideDir.y = 0f;
        if (tankSideDir.sqrMagnitude < 0.01f) tankSideDir = Vector3.left;
        tankSideDir.Normalize();
        Vector3 w8Mid = 0.5f * (heroPos + rockFocus);
        Vector3 w8Pos = w8Mid + Vector3.Cross(Vector3.up, tankSideDir).normalized * 7.8f + Vector3.up * 2.8f;
        Vector3 w8Look = w8Mid + Vector3.up * 0.85f;

        var shots = new (string name, string state, Vector3 pos, Vector3 look, float fov)[]
        {
            ("W1_SunLake", "noon", w1Pos, w1Look, 52f),
            ("W2_Headlight", "aurora", w2Pos, w2Look, 48f),
            ("W3_RigBase", "noon", w3Pos, w3Look, 46f),
            ("W3_RigBase", "rain", w3Pos, w3Look, 46f),
            ("W4_LakeShore", "noon", w4Pos, w4Look, 48f),
            ("W4_LakeShore", "rain", w4Pos, w4Look, 48f),
            ("W5_Puddle", "rain", w5Pos, w5Look, 44f),
            ("W5_Puddle", "rain_after", w5Pos, w5Look, 44f),
            ("W6_TreeRoot", "noon", w6Pos, w6Look, 46f),
            ("W6_TreeRoot", "rain", w6Pos, w6Look, 46f),
            ("W7_RoadShoulder", "noon", w7Pos, w7Look, 46f),
            ("W7_RoadShoulder", "rain", w7Pos, w7Look, 46f),
            ("W7_RoadShoulder", "rain_after", w7Pos, w7Look, 46f),
            ("W8_TankRock", "noon", w8Pos, w8Look, 46f),
            ("W8_TankRock", "rain", w8Pos, w8Look, 46f),
        };

        var capturedFiles = new List<string>();
        foreach (var s in shots)
        {
            ctrl.SetState(s.state);
            ctrl.SelectCamera(-1);
            freeCam.fieldOfView = s.fov;
            freeCam.transform.SetPositionAndRotation(s.pos, Quaternion.LookRotation((s.look - s.pos).normalized, Vector3.up));
            for (int i = 0; i < 6; i++)
                yield return null;

            var img = CaptureCameraOrScreen(freeCam, width, height, ctrl);
            string fn = $"{s.name}_{s.state}.png";
            File.WriteAllBytes(Path.Combine(outDir, fn), img.EncodeToPNG());
            capturedFiles.Add(fn);
            Debug.Log($"[Stage8Capture] Walkaround saved {fn}");
            DestroyImmediate(img);
        }

        WriteCaptureJson(Path.Combine(outDir, "walkaround.json"), capturedFiles, new List<string>(), width, height);
        IsCapturing = false;
        if (Application.isBatchMode)
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.Exit(0);
#else
            Application.Quit(0);
#endif
        }
    }

    IEnumerator RunDiagR7(string outDir, int width, int height)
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
        if (HasArg(Environment.GetCommandLineArgs(), "-stage8NoScgi") && ctrl != null)
            ctrl.optSurfaceCacheGI = false;
        if (viewer) viewer.hudVisible = false;

        yield return null;
        yield return null;
        if (ctrl != null) ctrl.SetAutoLightningEnabled(false);

        Camera freeCam = ctrl != null ? ctrl.freeCamera : null;
        if (ctrl == null || freeCam == null)
        {
            Debug.LogError("[Stage8Capture] DiagR7 missing Stage8Controller or freeCamera");
            if (Application.isBatchMode)
            {
#if UNITY_EDITOR
                UnityEditor.EditorApplication.Exit(2);
#else
                Application.Quit(2);
#endif
            }
            yield break;
        }

        // Find an oasis tree near the lake/road edge (e.g. near (25, 0, -15)) to inspect rain canopy penumbra
        Vector3 oasisTreeBase = new Vector3(24.0f, 0.0f, -15.0f);
        float bestOasisDist = float.MaxValue;
        Vector3 refTarget = new Vector3(25.0f, 0.0f, -15.0f);
        foreach (var mr in FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
        {
            if (mr.gameObject.name.StartsWith("Tree_"))
            {
                float d = Vector2.Distance(new Vector2(mr.bounds.center.x, mr.bounds.center.z), new Vector2(refTarget.x, refTarget.z));
                if (d < bestOasisDist)
                {
                    bestOasisDist = d;
                    oasisTreeBase = new Vector3(mr.bounds.center.x, mr.bounds.min.y, mr.bounds.center.z);
                }
            }
        }

        var shots = new (string file, string state, Vector3 pos, Vector3 look, float fov)[]
        {
            ("diag_mesa_rain.png",           "rain",   new Vector3(42.0f,   4.5f,  -52.0f), new Vector3(64.0f,  18.0f, -14.0f), 50f),
            ("diag_horizon_high_rain.png",   "rain",   new Vector3(0.0f,  125.0f,  -80.0f), new Vector3(0.0f,  105.0f, 320.0f), 50f),
            ("diag_road_edge_aurora.png",    "aurora", new Vector3(20.5f,   1.35f, -53.8f), new Vector3(25.0f,   0.35f, -47.5f), 46f),
            ("diag_sand_closeup_noon.png",   "noon",   new Vector3(28.0f,   2.4f,  -62.0f), new Vector3(28.0f,   0.0f, -57.0f), 48f),
            ("diag_sand_rain_sheen.png",     "rain",   new Vector3(32.0f,  16.0f,  -78.0f), new Vector3(18.0f,   0.0f, -45.0f), 48f),
            ("diag_tree_rain_shadow.png",    "rain",   oasisTreeBase + new Vector3(-4.5f, 6.5f, -4.5f), oasisTreeBase + new Vector3(0.0f, 0.6f, 0.0f), 48f),
            ("diag_far_sand_macro_noon.png", "noon",   new Vector3(0.0f,   38.0f, -105.0f), new Vector3(-35.0f,  2.0f,  80.0f), 50f),
        };

        var capturedFiles = new List<string>();
        foreach (var s in shots)
        {
            ctrl.SetState(s.state);
            ctrl.SelectCamera(-1);
            freeCam.fieldOfView = s.fov;
            freeCam.transform.SetPositionAndRotation(s.pos, Quaternion.LookRotation((s.look - s.pos).normalized, Vector3.up));
            for (int i = 0; i < 6; i++)
                yield return null;

            var img = CaptureCameraOrScreen(freeCam, width, height, ctrl);
            File.WriteAllBytes(Path.Combine(outDir, s.file), img.EncodeToPNG());
            capturedFiles.Add(s.file);
            Debug.Log($"[Stage8Capture] DiagR7 saved {s.file}");
            DestroyImmediate(img);
        }

        WriteCaptureJson(Path.Combine(outDir, "diag_r7.json"), capturedFiles, new List<string>(), width, height);
        IsCapturing = false;
#if UNITY_EDITOR
        if (Application.isBatchMode)
            UnityEditor.EditorApplication.Exit(0);
#else
        Application.Quit(0);
#endif
    }

    IEnumerator RunSr71Closeup(string outDir, int width, int height)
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
        if (HasArg(Environment.GetCommandLineArgs(), "-stage8NoScgi") && ctrl != null)
            ctrl.optSurfaceCacheGI = false;
        if (viewer) viewer.hudVisible = false;

        yield return null;
        yield return null;
        if (ctrl != null) ctrl.SetAutoLightningEnabled(false);

        Camera freeCam = ctrl != null ? ctrl.freeCamera : null;
        if (ctrl == null || freeCam == null || ctrl.HeroSR71 == null)
        {
            Debug.LogError("[Stage8Capture] Sr71Closeup missing Stage8Controller, freeCamera, or HeroSR71");
#if UNITY_EDITOR
            if (Application.isBatchMode)
                UnityEditor.EditorApplication.Exit(2);
#else
            Application.Quit(2);
#endif
            yield break;
        }

        Bounds canopyB = new Bounds(ctrl.HeroSR71.transform.position + Vector3.up * 2.5f, Vector3.one);
        Bounds wingB = canopyB;
        Bounds fuseB = canopyB;
        foreach (var mr in ctrl.HeroSR71.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (mr.gameObject.name.Contains("Canopy")) canopyB = mr.bounds;
            else if (mr.gameObject.name.Contains("Wing")) wingB = mr.bounds;
            else if (mr.gameObject.name.Contains("Fuselage")) fuseB = mr.bounds;
        }
        Vector3 fwd = canopyB.center - wingB.center;
        fwd.y = 0f;
        if (fwd.sqrMagnitude < 0.01f) fwd = ctrl.HeroSR71.transform.forward;
        fwd.Normalize();
        Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;

        Vector3 closeLook = Vector3.Lerp(canopyB.center, wingB.center, 0.35f) + Vector3.up * 0.15f;
        Vector3 closePos = canopyB.center + fwd * 3.8f + right * 5.2f + Vector3.up * 2.6f;

        Vector3 tightLook = Vector3.Lerp(canopyB.center, fuseB.center, 0.25f) + Vector3.up * 0.2f;
        Vector3 tightPos = canopyB.center + fwd * 2.2f + right * 2.9f + Vector3.up * 1.55f;

        var shots = new (string file, string state, Vector3 pos, Vector3 look, float fov)[]
        {
            ("SR71_Close_noon.png",       "noon",       closePos, closeLook, 40f),
            ("SR71_Close_rain.png",       "rain",       closePos, closeLook, 40f),
            ("SR71_Close_rain_after.png", "rain_after", closePos, closeLook, 40f),
            ("SR71_Tight_rain.png",       "rain",       tightPos, tightLook, 36f),
            ("SR71_Tight_rain_after.png", "rain_after", tightPos, tightLook, 36f),
        };

        var capturedFiles = new List<string>();
        foreach (var s in shots)
        {
            ctrl.SetState(s.state);
            ctrl.SelectCamera(-1);
            freeCam.fieldOfView = s.fov;
            freeCam.transform.SetPositionAndRotation(s.pos, Quaternion.LookRotation((s.look - s.pos).normalized, Vector3.up));
            for (int i = 0; i < 24; i++)
                yield return null;

            var img = CaptureCameraOrScreen(freeCam, width, height, ctrl);
            File.WriteAllBytes(Path.Combine(outDir, s.file), img.EncodeToPNG());
            capturedFiles.Add(s.file);
            Debug.Log($"[Stage8Capture] Sr71Closeup saved {s.file}");
            DestroyImmediate(img);
        }

        WriteCaptureJson(Path.Combine(outDir, "sr71_closeup.json"), capturedFiles, new List<string>(), width, height);
        IsCapturing = false;
#if UNITY_EDITOR
        if (Application.isBatchMode)
            UnityEditor.EditorApplication.Exit(0);
#else
        Application.Quit(0);
#endif
    }

    IEnumerator RunLightningShowcase(string outDir, int width, int height)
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
        if (HasArg(Environment.GetCommandLineArgs(), "-stage8NoScgi") && ctrl != null)
            ctrl.optSurfaceCacheGI = false;
        if (viewer) viewer.hudVisible = false;

        yield return null;
        yield return null;

        if (ctrl == null)
        {
            Debug.LogError("[Stage8Capture] LightningShowcase missing Stage8Controller");
#if UNITY_EDITOR
            if (Application.isBatchMode)
                UnityEditor.EditorApplication.Exit(2);
#else
            Application.Quit(2);
#endif
            yield break;
        }
        ctrl.SetAutoLightningEnabled(false);

        var capturedFiles = new List<string>();
        var missing = new List<string>();
        const int warmup = 24;

        var boltShots = new (string file, int camIdx)[]
        {
            ("V1_rain_lightning.png", 0),
            ("V3_rain_lightning.png", 2),
        };
        foreach (var bs in boltShots)
        {
            ctrl.SetState("rain");
            ctrl.TriggerDeterministicLightningShowcase();
            ctrl.SelectCamera(bs.camIdx);
            var cam = ctrl.GetActiveCamera();
            if (cam == null) { missing.Add(bs.file); continue; }
            for (int i = 0; i < warmup; i++) yield return null;

            var img = CaptureCameraOrScreen(cam, width, height, ctrl);
            File.WriteAllBytes(Path.Combine(outDir, bs.file), img.EncodeToPNG());
            capturedFiles.Add(bs.file);
            Debug.Log($"[Stage8Capture] LightningShowcase saved {bs.file}");
            DestroyImmediate(img);
        }

        ctrl.ClearFrozenLightning();

        Camera freeCam = ctrl.freeCamera;
        if (freeCam != null && ctrl.HeroSR71 != null)
        {
            ctrl.EnsureDynamicFX();
            Vector3 firePos = ctrl.DynamicFX != null && ctrl.DynamicFX.FireRoot != null
                ? ctrl.DynamicFX.FireRoot.transform.position
                : ctrl.HeroSR71.transform.position + Vector3.up * 3f;
            Vector3 lookTarget = firePos + Vector3.up * 1.4f;
            Vector3 camPos = firePos + ctrl.HeroSR71.transform.TransformVector(new Vector3(7.9f, 2.15f, -6.3f));
            var fireShots = new (string file, string state)[]
            {
                ("SR71_Fire_noon.png", "noon"),
                ("SR71_Fire_rain.png", "rain"),
                ("SR71_Fire_aurora.png", "aurora"),
            };
            foreach (var fs in fireShots)
            {
                ctrl.SetState(fs.state);
                ctrl.SelectCamera(-1);
                freeCam.fieldOfView = 42f;
                freeCam.transform.SetPositionAndRotation(camPos, Quaternion.LookRotation((lookTarget - camPos).normalized, Vector3.up));
                for (int i = 0; i < warmup; i++) yield return null;

                var img = CaptureCameraOrScreen(freeCam, width, height, ctrl);
                File.WriteAllBytes(Path.Combine(outDir, fs.file), img.EncodeToPNG());
                capturedFiles.Add(fs.file);
                Debug.Log($"[Stage8Capture] LightningShowcase saved {fs.file}");
                DestroyImmediate(img);
            }
        }
        else
        {
            missing.Add("SR71_Fire_shots: freeCamera or HeroSR71 missing");
        }

        WriteCaptureJson(Path.Combine(outDir, "lightning_showcase.json"), capturedFiles, missing, width, height);
        IsCapturing = false;
#if UNITY_EDITOR
        if (Application.isBatchMode)
            UnityEditor.EditorApplication.Exit(missing.Count == 0 ? 0 : 2);
#else
        Application.Quit(missing.Count == 0 ? 0 : 2);
#endif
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
            $"  \"pipeline\": \"URP 17.7 ForwardPlus + SCGI\",\n" +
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
