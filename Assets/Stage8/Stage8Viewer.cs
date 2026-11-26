using System;
using UnityEngine;
using UnityEngine.InputSystem;

public class Stage8Viewer : MonoBehaviour
{
    public Stage8Controller controller;
    public bool hudVisible = true;
    public bool flythroughActive = false;

    [Header("Free Camera Controls")]
    public float baseMoveSpeed = 14f;

    float yaw;
    float pitch;
    float flyTime = 0f;
    float fpsSmooth = 60f;
    int savedWinW = 1600;
    int savedWinH = 900;
    const float CamCollisionRadius = 0.32f;
    const float CamSkinWidth = 0.025f;
    const int SolidCollisionMask = Stage8Layers.CameraCollisionMask;

    static bool HasAutomatedCliArgs()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (string.Equals(a, "-stage8Out", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a, "-stage8Bench", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a, "--bench", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a, "-stage8LightningShowcase", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a, "-stage8Walkaround", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a, "-stage8DiagR7", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a, "-stage8Sr71Closeup", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a, "-stage8CurbCloseup", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public void ToggleFullscreen()
    {
        if (Screen.fullScreenMode == FullScreenMode.Windowed)
        {
            savedWinW = Mathf.Clamp(Screen.width, 960, Display.main.systemWidth);
            savedWinH = Mathf.Clamp(Screen.height, 540, Display.main.systemHeight);
            Screen.SetResolution(Display.main.systemWidth, Display.main.systemHeight, FullScreenMode.FullScreenWindow);
        }
        else
        {
            Screen.SetResolution(savedWinW, savedWinH, FullScreenMode.Windowed);
        }
    }

    void Start()
    {
        if (!Application.isBatchMode && !Stage8Capture.IsCapturing && !HasAutomatedCliArgs())
        {
            int maxW = Mathf.Max(1280, Display.main.systemWidth - 160);
            int maxH = Mathf.Max(720, Display.main.systemHeight - 140);
            int w = Mathf.Min(1600, maxW);
            int h = Mathf.RoundToInt(w * 9f / 16f);
            if (h > maxH) { h = maxH; w = Mathf.RoundToInt(h * 16f / 9f); }
            savedWinW = w;
            savedWinH = h;
            Screen.SetResolution(w, h, FullScreenMode.Windowed);
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
        }
        if (!controller) controller = FindFirstObjectByType<Stage8Controller>();
        if (!Application.isBatchMode && !Stage8Capture.IsCapturing && !HasAutomatedCliArgs())
        {
            var logger = GetComponent<Stage8FpsLogger>();
            if (logger == null) logger = gameObject.AddComponent<Stage8FpsLogger>();
            logger.Initialize(controller, this);
        }
        if (controller != null && controller.freeCamera != null && controller.presetCameras != null && controller.presetCameras.Length > 0 && controller.presetCameras[0] != null)
        {
            var t0 = controller.presetCameras[0].transform;
            controller.freeCamera.transform.SetPositionAndRotation(t0.position, t0.rotation);
            Vector3 e = t0.eulerAngles;
            yaw = e.y;
            pitch = e.x > 180f ? e.x - 360f : e.x;
        }
    }

    void SwitchToFreeCameraIfNeeded()
    {
        flythroughActive = false;
        if (controller.activeCamIndex != -1 && controller.freeCamera != null)
        {
            var cur = controller.GetActiveCamera();
            if (cur != null)
            {
                controller.freeCamera.transform.SetPositionAndRotation(cur.transform.position, cur.transform.rotation);
                controller.freeCamera.fieldOfView = cur.fieldOfView;
                Vector3 e = cur.transform.eulerAngles;
                yaw = e.y;
                pitch = e.x > 180f ? e.x - 360f : e.x;
            }
            controller.SelectCamera(-1);
        }
    }

    void Update()
    {
        if (!controller) return;
        float dt = Mathf.Max(Time.unscaledDeltaTime, 0.0001f);
        fpsSmooth = Mathf.Lerp(fpsSmooth, 1f / dt, 0.1f);

        var kb = Keyboard.current;
        var mouse = Mouse.current;

        if (kb != null)
        {
            if (kb.digit1Key.wasPressedThisFrame) { flythroughActive = false; controller.SelectCamera(0); }
            else if (kb.digit2Key.wasPressedThisFrame) { flythroughActive = false; controller.SelectCamera(1); }
            else if (kb.digit3Key.wasPressedThisFrame) { flythroughActive = false; controller.SelectCamera(2); }
            else if (kb.digit4Key.wasPressedThisFrame) { flythroughActive = false; controller.SelectCamera(3); }
            else if (kb.digit5Key.wasPressedThisFrame) { flythroughActive = false; controller.SelectCamera(4); }

            if (kb.pKey.wasPressedThisFrame || kb.rKey.wasPressedThisFrame)
            {
                flythroughActive = !flythroughActive;
                if (flythroughActive) controller.SelectCamera(-1);
            }

            if (kb.f1Key.wasPressedThisFrame) controller.SetState("noon");
            else if (kb.f2Key.wasPressedThisFrame) controller.SetState("rain");
            else if (kb.f3Key.wasPressedThisFrame) controller.SetState("aurora");
            else if (kb.lKey.wasPressedThisFrame)
            {
                string next = controller.currentState == "noon" ? "rain" : (controller.currentState == "rain" ? "aurora" : "noon");
                controller.SetState(next);
            }

            if (kb.kKey.wasPressedThisFrame) controller.ToggleFreezeRain();
            if (kb.fKey.wasPressedThisFrame)
            {
                bool shiftHeld = (kb.leftShiftKey != null && kb.leftShiftKey.isPressed) || (kb.rightShiftKey != null && kb.rightShiftKey.isPressed);
                if (shiftHeld)
                    controller.ClearFrozenLightning();
                else
                {
                    if (controller.currentState != "rain") controller.SetState("rain");
                    controller.SpawnFrozenLightning();
                }
            }

            if (kb.tKey.wasPressedThisFrame)
            {
                int nextT = controller.stressTankCount == 1 ? 200 : (controller.stressTankCount == 200 ? 500 : 1);
                controller.SetStressTankCount(nextT);
            }
            else if (kb.f5Key.wasPressedThisFrame) controller.SetStressTankCount(1);
            else if (kb.f6Key.wasPressedThisFrame) controller.SetStressTankCount(200);
            else if (kb.f7Key.wasPressedThisFrame) controller.SetStressTankCount(500);

            if (kb.gKey.wasPressedThisFrame) controller.SetQualityIndex((controller.qualityIndex + 1) % 3);

            if (kb.zKey.wasPressedThisFrame) { controller.optMicroOptics = !controller.optMicroOptics; controller.ApplyState(controller.currentState, false); }
            if (kb.xKey.wasPressedThisFrame) { controller.optSeamBevel = !controller.optSeamBevel; controller.ApplyState(controller.currentState, false); }
            if (kb.cKey.wasPressedThisFrame) { controller.optFilmicPost = !controller.optFilmicPost; controller.ApplyState(controller.currentState, false); }
            if (kb.vKey.wasPressedThisFrame) { controller.optHeavyAtmos = !controller.optHeavyAtmos; controller.ApplyState(controller.currentState, false); }
            if (kb.bKey.wasPressedThisFrame) { controller.optSurfaceCacheGI = !controller.optSurfaceCacheGI; controller.ApplyState(controller.currentState, false); }
            if (kb.hKey.wasPressedThisFrame) hudVisible = !hudVisible;
            bool altHeld = (kb.leftAltKey != null && kb.leftAltKey.isPressed) || (kb.rightAltKey != null && kb.rightAltKey.isPressed);
            if (kb.f11Key.wasPressedThisFrame || (altHeld && (kb.enterKey.wasPressedThisFrame || (kb.numpadEnterKey != null && kb.numpadEnterKey.wasPressedThisFrame))))
                ToggleFullscreen();

            bool wantsMove = kb.wKey.isPressed || kb.aKey.isPressed || kb.sKey.isPressed || kb.dKey.isPressed || kb.qKey.isPressed || kb.eKey.isPressed;
            if (wantsMove)
            {
                SwitchToFreeCameraIfNeeded();

                Transform ft = controller.freeCamera.transform;
                Vector3 flatFwd = ft.forward;
                flatFwd.y = 0f;
                flatFwd = flatFwd.sqrMagnitude < 1e-6f ? (Quaternion.Euler(0f, yaw, 0f) * Vector3.forward) : flatFwd.normalized;

                Vector3 flatRight = ft.right;
                flatRight.y = 0f;
                flatRight = flatRight.sqrMagnitude < 1e-6f ? (Quaternion.Euler(0f, yaw, 0f) * Vector3.right) : flatRight.normalized;

                Vector3 move = Vector3.zero;
                if (kb.wKey.isPressed) move += flatFwd;
                if (kb.sKey.isPressed) move -= flatFwd;
                if (kb.dKey.isPressed) move += flatRight;
                if (kb.aKey.isPressed) move -= flatRight;
                if (kb.eKey.isPressed) move += Vector3.up;
                if (kb.qKey.isPressed) move -= Vector3.up;

                if (move.sqrMagnitude > 1e-6f)
                {
                    bool fast = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed;
                    bool slow = kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed;
                    float spd = fast ? Mathf.Max(baseMoveSpeed * 3.6f, 52f) : (slow ? Mathf.Min(baseMoveSpeed * 0.24f, 2.8f) : baseMoveSpeed);
                    if (!fast)
                        spd *= ComputeProximityDamping(ft.position, ft.forward);
                    float minCamY = (controller.sceneData != null ? controller.sceneData.waterLevelY : -1.65f) + 0.35f;
                    MoveCameraWithCollision(ft, move.normalized * (spd * dt), minCamY);
                }
            }
        }

        if (mouse != null && controller.freeCamera != null)
        {
            float scrollY = mouse.scroll.ReadValue().y;
            if (Mathf.Abs(scrollY) > 0.01f)
            {
                SwitchToFreeCameraIfNeeded();
                Transform ft = controller.freeCamera.transform;
                float notches = Mathf.Abs(scrollY) >= 20f ? (scrollY / 120f) : scrollY;
                bool fast = kb != null && (kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed);
                bool slow = kb != null && (kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed);
                float stepPerNotch = fast ? 14.0f : (slow ? 0.75f : 3.2f);
                if (!fast)
                    stepPerNotch *= ComputeProximityDamping(ft.position, notches > 0f ? ft.forward : -ft.forward);
                float minCamY = (controller.sceneData != null ? controller.sceneData.waterLevelY : -1.65f) + 0.35f;
                MoveCameraWithCollision(ft, ft.forward * (notches * stepPerNotch), minCamY);
            }
        }

        if (mouse != null && mouse.rightButton.isPressed && controller.freeCamera != null)
        {
            SwitchToFreeCameraIfNeeded();
            Vector2 md = mouse.delta.ReadValue();
            yaw += md.x * 0.16f;
            pitch = Mathf.Clamp(pitch - md.y * 0.16f, -85f, 85f);
            controller.freeCamera.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
        }

        if (flythroughActive && controller.freeCamera != null && controller.sceneData != null && controller.sceneData.flythroughWaypoints != null && controller.sceneData.flythroughWaypoints.Length >= 3)
        {
            flyTime += dt * 0.22f;
            var wps = controller.sceneData.flythroughWaypoints;
            int n = wps.Length;
            float u = Mathf.Repeat(flyTime, n);
            int i1 = Mathf.FloorToInt(u) % n;
            int i0 = (i1 - 1 + n) % n;
            int i2 = (i1 + 1) % n;
            int i3 = (i1 + 2) % n;
            float t = u - Mathf.Floor(u);
            Vector3 pos = CatmullRom(wps[i0], wps[i1], wps[i2], wps[i3], t);
            controller.freeCamera.transform.position = pos;
            Vector3 lookT = controller.sceneData != null ? controller.sceneData.flythroughLookTarget : Vector3.zero;
            controller.freeCamera.transform.LookAt(lookT);
        }
    }

    static float ComputeProximityDamping(Vector3 pos, Vector3 fwd)
    {
        float minD = 3.5f;
        Vector3[] dirs =
        {
            fwd, -fwd, Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back
        };
        for (int i = 0; i < dirs.Length; i++)
        {
            if (Physics.Raycast(pos, dirs[i], out RaycastHit hit, 3.5f, SolidCollisionMask, QueryTriggerInteraction.Ignore))
            {
                if (hit.distance < minD) minD = hit.distance;
            }
        }
        return Mathf.Lerp(0.32f, 1.0f, Mathf.Clamp01((minD - 0.35f) / 3.15f));
    }

    static void MoveCameraWithCollision(Transform ft, Vector3 delta, float minCamY)
    {
        Vector3 pos = ft.position;
        Vector3 rem = delta;
        for (int iter = 0; iter < 3 && rem.sqrMagnitude > 1e-8f; iter++)
        {
            float dist = rem.magnitude;
            Vector3 dir = rem / dist;
            if (Physics.SphereCast(pos, CamCollisionRadius, dir, out RaycastHit hit, dist + CamSkinWidth, SolidCollisionMask, QueryTriggerInteraction.Ignore))
            {
                float safeAdvance = Mathf.Max(0f, hit.distance - CamSkinWidth);
                pos += dir * safeAdvance;
                Vector3 leftover = rem - dir * safeAdvance;
                rem = Vector3.ProjectOnPlane(leftover, hit.normal);
            }
            else
            {
                pos += rem;
                rem = Vector3.zero;
            }
        }

        // Gentle radial depenetration for acute corners / thin mesh edges
        Vector3[] pushDirs = { Vector3.up, Vector3.down, Vector3.right, Vector3.left, Vector3.forward, Vector3.back };
        for (int i = 0; i < pushDirs.Length; i++)
        {
            if (Physics.Raycast(pos, pushDirs[i], out RaycastHit pHit, CamCollisionRadius, SolidCollisionMask, QueryTriggerInteraction.Ignore))
            {
                float pushOut = CamCollisionRadius - pHit.distance + 0.015f;
                if (pushOut > 0f) pos += pHit.normal * pushOut;
            }
        }

        // Maintain ground & water clearance without snapping onto overhead tree canopies
        if (Physics.SphereCast(pos + Vector3.up * 0.14f, 0.22f, Vector3.down, out RaycastHit floorHit, 0.52f, SolidCollisionMask, QueryTriggerInteraction.Ignore))
            pos.y = Mathf.Max(pos.y, floorHit.point.y + 0.32f);
        pos.y = Mathf.Max(pos.y, minCamY);

        ft.position = pos;
    }

    static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float t2 = t * t, t3 = t2 * t;
        return 0.5f * ((2f * p1) + (-p0 + p2) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
    }

    void OnGUI()
    {
        if (!hudVisible || Application.isBatchMode || Stage8Capture.IsCapturing) return;
        float scale = Mathf.Max(1.0f, Screen.dpi > 10f ? Screen.dpi / 96f : Screen.height / 1080f);
        GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
        var boxStyle = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, fontSize = 13 };
        boxStyle.normal.textColor = new Color(0.94f, 0.96f, 0.98f);

        string camLabel = controller.activeCamIndex >= 0 ? $"V{controller.activeCamIndex + 1}" : (flythroughActive ? "漫游(P/R)" : "自由视角");
        string qualLabel = controller.qualityIndex == 2 ? "高" : (controller.qualityIndex == 1 ? "中" : "低");
        string weatherCn = controller.currentState == "noon" ? "正午" : (controller.currentState == "aurora" ? "极光夜" : (controller.freezeRipples ? "雨停冻结(K)" : "暴雨"));

        string boltStatus = controller.DynamicFX != null ? controller.DynamicFX.StatusSummary : "待机";

        string text =
            $"<b>场景预览 8A-1F</b> | FPS: {fpsSmooth:0.0}\n" +
            $"视角: {camLabel} [1-5/WASD水平移动/QE升降/滚轮拉近拉远/右键转向/P] | 天气: {weatherCn} [F1-F3/L/K]\n" +
            $"坦克: {controller.stressTankCount} [T/F5-F7] | 画质: {qualLabel} [G] | 隐藏: [H] | 全屏: [F11]\n" +
            $"微光学[Z]:{(controller.optMicroOptics ? "ON" : "OFF")} 倒角接缝[X]:{(controller.optSeamBevel ? "ON" : "OFF")} 色调映射[C]:{(controller.optFilmicPost ? "ON" : "OFF")} 浓雾[V]:{(controller.optHeavyAtmos ? "ON" : "OFF")} 全局光照[B]:{(controller.optSurfaceCacheGI ? "ON" : "OFF")}\n" +
            $"右引擎着火冒烟: 常亮(三天气) | 闪电[F]: {boltStatus} [Shift+F恢复]";

        GUI.Box(new Rect(14f, 14f, 670f, 114f), text, boxStyle);
        if (GUI.Button(new Rect(14f, 134f, 210f, 28f), "生成/刷新凝固闪电 [F]"))
        {
            if (controller.currentState != "rain") controller.SetState("rain");
            controller.SpawnFrozenLightning();
        }
        if (GUI.Button(new Rect(232f, 134f, 190f, 28f), "恢复自动闪电 [Shift+F]"))
        {
            controller.ClearFrozenLightning();
        }
        if (GUI.Button(new Rect(430f, 134f, 165f, 28f), Screen.fullScreenMode == FullScreenMode.Windowed ? "切换全屏 [F11]" : "切回窗口 [F11]"))
        {
            ToggleFullscreen();
        }
    }
}
