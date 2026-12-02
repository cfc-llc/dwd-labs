using UnityEngine;
using UnityEngine.InputSystem;

public class Stage9ACameraController : MonoBehaviour
{
    public const float RightDragThresholdPx = 6f;

    public Camera cam;
    public float minDistance = 22f;
    public float maxDistance = 260f;
    public float baseMoveSpeed = 14f;

    float yaw;
    float pitch = 42f;
    bool rmbHeld;
    Vector2 rmbDownPos;
    bool midHeld;
    int savedW = 1600;
    int savedH = 900;
    float startupReadyTime;
    bool pendingFullscreenToggle;
    float nextFullscreenToggleTime;

    const float CamCollisionRadius = 0.32f;
    const float CamSkinWidth = 0.025f;
    const int SolidCollisionMask = Stage8Layers.CameraCollisionMask;

    public bool IsRightDragging { get; private set; }

    public void FocusOverview()
    {
        FocusPoint(new Vector3(58f, 0f, -38f), 190f, 18f);
    }

    public void FocusPoint(Vector3 target, float dist, float yawDeg)
    {
        if (!cam) cam = Camera.main;
        if (!cam) return;
        float clampedDist = Mathf.Clamp(dist, minDistance, maxDistance);
        float t = Mathf.Clamp01((clampedDist - minDistance) / Mathf.Max(1f, maxDistance - minDistance));
        pitch = Mathf.Lerp(26f, 52f, t);
        yaw = yawDeg;
        Quaternion rot = Quaternion.Euler(pitch, yaw, 0f);
        Vector3 pos = target - rot * Vector3.forward * clampedDist;
        float minGroundY = Stage9ARtsBootstrap.SampleTerrainY(pos.x, pos.z) + 4f;
        if (pos.y < minGroundY) pos.y = minGroundY;
        ApplyCameraPose(pos, rot, 45f);
    }

    void Start()
    {
        startupReadyTime = Time.realtimeSinceStartup + 1.5f;
        if (!cam) cam = Camera.main;
        if (cam != null)
        {
            Vector3 e = cam.transform.eulerAngles;
            yaw = e.y;
            pitch = e.x > 180f ? e.x - 360f : e.x;
        }
    }

    void ApplyCameraPose(Vector3 pos, Quaternion rot, float fov)
    {
        if (!cam) return;
        cam.transform.SetPositionAndRotation(pos, rot);
        cam.fieldOfView = fov;
        Shader.SetGlobalVector("_Stage8ActiveCamPos", pos);
    }

    public void ApplySavedPose(Vector3 pos, Quaternion rot, float fov)
    {
        Vector3 e = rot.eulerAngles;
        yaw = e.y;
        pitch = e.x > 180f ? e.x - 360f : e.x;
        ApplyCameraPose(pos, rot, fov);
    }

    void Update()
    {
        if (!cam) return;
        var bs = FindFirstObjectByType<Stage9ARtsBootstrap>();
        if (bs != null && (bs.IsAutomatedMode || bs.IsPaintLabActive || bs.IsDestructLabActive || bs.IsModLabActive || bs.IsAudioLabActive)) return;

        if (pendingFullscreenToggle && Time.realtimeSinceStartup >= startupReadyTime)
        {
            pendingFullscreenToggle = false;
            ToggleFullscreen();
        }

        var s8 = bs != null ? bs.stage8Controller : FindFirstObjectByType<Stage8Controller>();
        var kb = Keyboard.current;
        var mouse = Mouse.current;
        float dt = Mathf.Max(Time.unscaledDeltaTime, 0.0001f);

        if (kb != null && !(bs != null && bs.IsLlmTextInputFocused))
        {
            // 8A-1F camera presets [1-5] & overview [Home]
            if (s8 != null && s8.presetCameras != null)
            {
                if (kb.digit1Key.wasPressedThisFrame) JumpToPreset(s8, 0);
                else if (kb.digit2Key.wasPressedThisFrame) JumpToPreset(s8, 1);
                else if (kb.digit3Key.wasPressedThisFrame) JumpToPreset(s8, 2);
                else if (kb.digit4Key.wasPressedThisFrame) JumpToPreset(s8, 3);
                else if (kb.digit5Key.wasPressedThisFrame) JumpToPreset(s8, 4);
            }
            if (kb.homeKey.wasPressedThisFrame) FocusOverview();

            // 8A-1F weather & graphics hotkeys
            if (s8 != null)
            {
                if (kb.f1Key.wasPressedThisFrame) s8.SetState("noon");
                else if (kb.f2Key.wasPressedThisFrame) s8.SetState("rain");
                else if (kb.f3Key.wasPressedThisFrame) s8.SetState("aurora");
                else if (kb.lKey.wasPressedThisFrame)
                {
                    string next = s8.currentState == "noon" ? "rain" : (s8.currentState == "rain" ? "aurora" : "noon");
                    s8.SetState(next);
                }

                if (kb.kKey.wasPressedThisFrame) s8.ToggleFreezeRain();
                if (kb.fKey.wasPressedThisFrame)
                {
                    bool shiftHeld = (kb.leftShiftKey != null && kb.leftShiftKey.isPressed) || (kb.rightShiftKey != null && kb.rightShiftKey.isPressed);
                    if (shiftHeld)
                        s8.ClearFrozenLightning();
                    else
                    {
                        if (s8.currentState != "rain") s8.SetState("rain");
                        s8.SpawnFrozenLightning();
                    }
                }

                if (kb.gKey.wasPressedThisFrame) s8.SetQualityIndex((s8.qualityIndex + 1) % 3);
                if (kb.zKey.wasPressedThisFrame) { s8.optMicroOptics = !s8.optMicroOptics; s8.ApplyState(s8.currentState, false); }
                if (kb.xKey.wasPressedThisFrame) { s8.optSeamBevel = !s8.optSeamBevel; s8.ApplyState(s8.currentState, false); }
                if (kb.cKey.wasPressedThisFrame) { s8.optFilmicPost = !s8.optFilmicPost; s8.ApplyState(s8.currentState, false); }
                if (kb.vKey.wasPressedThisFrame) { s8.optHeavyAtmos = !s8.optHeavyAtmos; s8.ApplyState(s8.currentState, false); }
                if (kb.bKey.wasPressedThisFrame) { s8.optSurfaceCacheGI = !s8.optSurfaceCacheGI; s8.ApplyState(s8.currentState, false); }
            }

            if (kb.hKey.wasPressedThisFrame && bs != null && bs.debugOverlay != null)
            {
                bs.debugOverlay.showHud = !bs.debugOverlay.showHud;
            }
            if (kb.f8Key != null && kb.f8Key.wasPressedThisFrame && bs != null && !bs.IsLlmDirectorActive && !bs.IsLlmArenaActive)
                bs.ToggleVSync();

            bool altHeld = (kb.leftAltKey != null && kb.leftAltKey.isPressed) || (kb.rightAltKey != null && kb.rightAltKey.isPressed);
            if (kb.f11Key.wasPressedThisFrame || (altHeld && (kb.enterKey.wasPressedThisFrame || (kb.numpadEnterKey != null && kb.numpadEnterKey.wasPressedThisFrame))))
                ToggleFullscreen();

            // 8A-1F WASD/Arrows horizontal move & Q/E descend/ascend (exact match with Stage8Viewer)
            bool wantsMove = kb.wKey.isPressed || kb.aKey.isPressed || kb.sKey.isPressed || kb.dKey.isPressed ||
                             kb.qKey.isPressed || kb.eKey.isPressed ||
                             kb.upArrowKey.isPressed || kb.downArrowKey.isPressed ||
                             kb.leftArrowKey.isPressed || kb.rightArrowKey.isPressed;
            if (wantsMove)
            {
                Transform ft = cam.transform;
                Vector3 flatFwd = ft.forward;
                flatFwd.y = 0f;
                flatFwd = flatFwd.sqrMagnitude < 1e-6f ? (Quaternion.Euler(0f, yaw, 0f) * Vector3.forward) : flatFwd.normalized;

                Vector3 flatRight = ft.right;
                flatRight.y = 0f;
                flatRight = flatRight.sqrMagnitude < 1e-6f ? (Quaternion.Euler(0f, yaw, 0f) * Vector3.right) : flatRight.normalized;

                Vector3 move = Vector3.zero;
                if (kb.wKey.isPressed || kb.upArrowKey.isPressed) move += flatFwd;
                if (kb.sKey.isPressed || kb.downArrowKey.isPressed) move -= flatFwd;
                if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) move += flatRight;
                if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) move -= flatRight;
                if (kb.eKey.isPressed) move += Vector3.up;
                if (kb.qKey.isPressed) move -= Vector3.up;

                if (move.sqrMagnitude > 1e-6f)
                {
                    bool fast = (kb.leftShiftKey != null && kb.leftShiftKey.isPressed) || (kb.rightShiftKey != null && kb.rightShiftKey.isPressed);
                    bool slow = (kb.leftCtrlKey != null && kb.leftCtrlKey.isPressed) || (kb.rightCtrlKey != null && kb.rightCtrlKey.isPressed);
                    float groundY = Stage9ARtsBootstrap.SampleTerrainY(ft.position.x, ft.position.z);
                    float heightFactor = Mathf.Clamp((ft.position.y - groundY) / 20f, 1f, 2.5f);
                    float baseSpd = baseMoveSpeed * heightFactor;
                    float spd = fast ? Mathf.Max(baseSpd * 3.6f, 52f) : (slow ? Mathf.Min(baseSpd * 0.24f, 2.8f) : baseSpd);
                    if (!fast)
                        spd *= ComputeProximityDamping(ft.position, ft.forward);
                    float waterY = s8 != null && s8.sceneData != null ? s8.sceneData.waterLevelY : -1.65f;
                    MoveCameraWithCollision(ft, move.normalized * (spd * dt), waterY + 0.35f);
                }
            }
        }

        if (mouse != null)
        {
            Vector2 mp = mouse.position.ReadValue();
            bool overHud = bs != null && bs.IsPointerOverHud(mp);

            // Scroll wheel dolly along camera forward (exact match with Stage8Viewer; skip when over HUD scrollboxes)
            float scrollY = overHud ? 0f : mouse.scroll.ReadValue().y;
            if (Mathf.Abs(scrollY) > 0.01f)
            {
                Transform ft = cam.transform;
                float notches = Mathf.Abs(scrollY) >= 20f ? (scrollY / 120f) : scrollY;
                bool fast = kb != null && ((kb.leftShiftKey != null && kb.leftShiftKey.isPressed) || (kb.rightShiftKey != null && kb.rightShiftKey.isPressed));
                bool slow = kb != null && ((kb.leftCtrlKey != null && kb.leftCtrlKey.isPressed) || (kb.rightCtrlKey != null && kb.rightCtrlKey.isPressed));
                float stepPerNotch = fast ? 14.0f : (slow ? 0.75f : 3.2f);
                if (!fast)
                    stepPerNotch *= ComputeProximityDamping(ft.position, notches > 0f ? ft.forward : -ft.forward);
                float waterY = s8 != null && s8.sceneData != null ? s8.sceneData.waterLevelY : -1.65f;
                MoveCameraWithCollision(ft, ft.forward * (notches * stepPerNotch), waterY + 0.35f);
            }

            // Right mouse drag (after threshold) or middle mouse drag rotates free camera
            if (mouse.rightButton.wasPressedThisFrame)
            {
                rmbHeld = true;
                rmbDownPos = mp;
                IsRightDragging = false;
            }
            if (rmbHeld && mouse.rightButton.isPressed)
            {
                if (!IsRightDragging && (mp - rmbDownPos).sqrMagnitude >= RightDragThresholdPx * RightDragThresholdPx)
                    IsRightDragging = true;
                if (IsRightDragging)
                {
                    Vector2 md = mouse.delta.ReadValue();
                    yaw += md.x * 0.16f;
                    pitch = Mathf.Clamp(pitch - md.y * 0.16f, -85f, 85f);
                    cam.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
                }
            }
            if (mouse.rightButton.wasReleasedThisFrame)
            {
                rmbHeld = false;
                IsRightDragging = false;
            }

            if (mouse.middleButton.wasPressedThisFrame) midHeld = true;
            if (midHeld && mouse.middleButton.isPressed)
            {
                Vector2 md = mouse.delta.ReadValue();
                yaw += md.x * 0.16f;
                pitch = Mathf.Clamp(pitch - md.y * 0.16f, -85f, 85f);
                cam.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
            }
            if (mouse.middleButton.wasReleasedThisFrame) midHeld = false;
        }

        Shader.SetGlobalVector("_Stage8ActiveCamPos", cam.transform.position);
    }

    void JumpToPreset(Stage8Controller s8, int idx)
    {
        if (idx < 0 || idx >= s8.presetCameras.Length) return;
        Camera p = s8.presetCameras[idx];
        if (p == null) return;
        Vector3 e = p.transform.eulerAngles;
        yaw = e.y;
        pitch = e.x > 180f ? e.x - 360f : e.x;
        ApplyCameraPose(p.transform.position, p.transform.rotation, p.fieldOfView);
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

        Vector3[] pushDirs = { Vector3.up, Vector3.down, Vector3.right, Vector3.left, Vector3.forward, Vector3.back };
        for (int i = 0; i < pushDirs.Length; i++)
        {
            if (Physics.Raycast(pos, pushDirs[i], out RaycastHit pHit, CamCollisionRadius, SolidCollisionMask, QueryTriggerInteraction.Ignore))
            {
                float pushOut = CamCollisionRadius - pHit.distance + 0.015f;
                if (pushOut > 0f) pos += pHit.normal * pushOut;
            }
        }

        if (Physics.SphereCast(pos + Vector3.up * 0.14f, 0.22f, Vector3.down, out RaycastHit floorHit, 0.52f, SolidCollisionMask, QueryTriggerInteraction.Ignore))
            pos.y = Mathf.Max(pos.y, floorHit.point.y + 0.32f);
        pos.y = Mathf.Max(pos.y, minCamY);

        pos.x = Mathf.Clamp(pos.x, -260f, 440f);
        pos.z = Mathf.Clamp(pos.z, -280f, 280f);
        ft.position = pos;
    }

    public void ToggleFullscreen()
    {
        float now = Time.realtimeSinceStartup;
        if (now < startupReadyTime)
        {
            pendingFullscreenToggle = true;
            return;
        }
        if (now < nextFullscreenToggleTime)
            return;
        nextFullscreenToggleTime = now + 0.45f;

        if (Screen.fullScreenMode == FullScreenMode.Windowed)
        {
            savedW = Mathf.Clamp(Screen.width, 960, Display.main.systemWidth);
            savedH = Mathf.Clamp(Screen.height, 540, Display.main.systemHeight);
            Screen.SetResolution(Display.main.systemWidth, Display.main.systemHeight, FullScreenMode.FullScreenWindow);
        }
        else
        {
            Screen.SetResolution(savedW, savedH, FullScreenMode.Windowed);
        }
    }
}
