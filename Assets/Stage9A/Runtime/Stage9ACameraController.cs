using UnityEngine;
using UnityEngine.InputSystem;

public class Stage9ACameraController : MonoBehaviour
{
    public Camera cam;
    public Vector3 focusPoint = new Vector3(-2f, 0f, -15f);
    public float yawDeg = 22f;
    public float distance = 92f;
    public float minDistance = 22f;
    public float maxDistance = 165f;
    public float panSpeed = 48f;
    public float yawSpeed = 75f;

    Vector2 lastMidPos;
    bool midDragging;
    int savedW = 1600;
    int savedH = 900;

    public void FocusOverview()
    {
        focusPoint = new Vector3(0f, 0f, -86f);
        yawDeg = 0f;
        distance = 96f;
        ApplyTransform();
    }

    public void FocusPoint(Vector3 target, float dist, float yaw)
    {
        focusPoint = target;
        distance = Mathf.Clamp(dist, minDistance, maxDistance);
        yawDeg = yaw;
        ApplyTransform();
    }

    void Start()
    {
        if (!cam) cam = Camera.main;
        ApplyTransform();
    }

    void Update()
    {
        if (!cam) return;
        var bs = FindFirstObjectByType<Stage9ARtsBootstrap>();
        if (bs != null && bs.IsAutomatedMode) return;

        var kb = Keyboard.current;
        var mouse = Mouse.current;
        float dt = Time.unscaledDeltaTime;

        Vector3 fwd = Quaternion.Euler(0f, yawDeg, 0f) * Vector3.forward;
        Vector3 right = Quaternion.Euler(0f, yawDeg, 0f) * Vector3.right;
        Vector3 move = Vector3.zero;

        if (kb != null)
        {
            if (kb.wKey.isPressed || kb.upArrowKey.isPressed) move += fwd;
            if (kb.downArrowKey.isPressed || (kb.sKey.isPressed && (bs == null || bs.SelectedUnitIds.Count == 0))) move -= fwd;
            if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) move -= right;
            if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) move += right;
            if (kb.qKey.isPressed) yawDeg -= yawSpeed * dt;
            if (kb.eKey.isPressed) yawDeg += yawSpeed * dt;
            if (kb.homeKey.wasPressedThisFrame || kb.hKey.wasPressedThisFrame) FocusOverview();
            if (kb.f11Key.wasPressedThisFrame) ToggleFullscreen();
        }

        if (move.sqrMagnitude > 0.001f)
        {
            float zoomMul = Mathf.Lerp(0.55f, 1.5f, (distance - minDistance) / Mathf.Max(1f, maxDistance - minDistance));
            focusPoint += move.normalized * (panSpeed * zoomMul * dt);
            focusPoint.x = Mathf.Clamp(focusPoint.x, -135f, 135f);
            focusPoint.z = Mathf.Clamp(focusPoint.z, -135f, 135f);
        }

        if (mouse != null)
        {
            float scroll = mouse.scroll.ReadValue().y;
            if (Mathf.Abs(scroll) > 0.01f)
            {
                distance = Mathf.Clamp(distance - scroll * 0.08f, minDistance, maxDistance);
            }

            if (mouse.middleButton.wasPressedThisFrame)
            {
                midDragging = true;
                lastMidPos = mouse.position.ReadValue();
            }
            else if (mouse.middleButton.wasReleasedThisFrame)
            {
                midDragging = false;
            }
            else if (midDragging && mouse.middleButton.isPressed)
            {
                Vector2 cur = mouse.position.ReadValue();
                Vector2 delta = cur - lastMidPos;
                lastMidPos = cur;
                yawDeg += delta.x * 0.22f;
            }
        }

        ApplyTransform();
    }

    public void ToggleFullscreen()
    {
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

    public void ApplyTransform()
    {
        if (!cam) return;
        float t = Mathf.Clamp01((distance - minDistance) / Mathf.Max(1f, maxDistance - minDistance));
        float pitchDeg = Mathf.Lerp(26f, 52f, t);
        Quaternion rot = Quaternion.Euler(pitchDeg, yawDeg, 0f);
        Vector3 pos = focusPoint - rot * Vector3.forward * distance;
        float minGroundY = Stage9ARtsBootstrap.SampleTerrainY(pos.x, pos.z) + 4f;
        if (pos.y < minGroundY) pos.y = minGroundY;
        cam.transform.SetPositionAndRotation(pos, rot);
        cam.fieldOfView = 45f;
    }
}
