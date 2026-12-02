using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using Dwd.SimCore;

public class Stage9AInputController : MonoBehaviour
{
    public Stage9ARtsBootstrap bootstrap;
    public Stage9ACameraController cameraController;
    public Stage9AVfxController vfx;

    bool isMouseDown;
    bool isDragging;
    Vector2 dragStart;
    Vector2 dragCurrent;
    bool rmbDown;
    bool rmbDragged;
    Vector2 rmbStartPos;
    static Texture2D boxTex;

    public bool IsAttackMoveArmed { get; private set; }
    public bool IsAttackGroundArmed { get; private set; }
    public bool IsDraggingBox => isDragging;
    public Vector2 DragStart => dragStart;
    public Vector2 DragCurrent => dragCurrent;

    public void SetScriptedDragBox(bool active, Vector2 start, Vector2 current)
    {
        isDragging = active;
        dragStart = start;
        dragCurrent = current;
    }

    void Start()
    {
        if (!bootstrap) bootstrap = FindFirstObjectByType<Stage9ARtsBootstrap>();
        if (!cameraController) cameraController = FindFirstObjectByType<Stage9ACameraController>();
        if (!vfx) vfx = FindFirstObjectByType<Stage9AVfxController>();
    }

    void Update()
    {
        if (bootstrap == null || bootstrap.IsAutomatedMode) return;
        var kbCheck = Keyboard.current;
        if (bootstrap.IsPhysicsLabActive || bootstrap.IsOceanLabActive || bootstrap.IsPaintLabActive || bootstrap.IsDestructLabActive || bootstrap.IsModLabActive || bootstrap.IsAudioLabActive) return;
        if (kbCheck != null && kbCheck.f6Key.wasPressedThisFrame && bootstrap.PhysicsLabController != null && !bootstrap.IsLockstepActive && !bootstrap.IsMultiMapActive && !bootstrap.IsLlmArenaActive)
        {
            bootstrap.PhysicsLabController.ToggleActive();
            return;
        }
        if (kbCheck != null && kbCheck.f10Key.wasPressedThisFrame && bootstrap.OceanLabController != null && !bootstrap.IsLockstepActive && !bootstrap.IsMultiMapActive && !bootstrap.IsLlmArenaActive && !bootstrap.IsPhysicsLabActive)
        {
            bootstrap.OceanLabController.ToggleActive();
            return;
        }
        if (kbCheck != null && kbCheck.f9Key.wasPressedThisFrame && bootstrap.PaintLabController != null && !bootstrap.IsLockstepActive && !bootstrap.IsMultiMapActive && !bootstrap.IsLlmArenaActive && !bootstrap.IsPhysicsLabActive && !bootstrap.IsOceanLabActive)
        {
            bootstrap.PaintLabController.ToggleActive();
            return;
        }
        if (kbCheck != null && kbCheck.f12Key.wasPressedThisFrame && bootstrap.DestructLabController != null && !bootstrap.IsLockstepActive && !bootstrap.IsMultiMapActive && !bootstrap.IsLlmArenaActive && !bootstrap.IsPhysicsLabActive && !bootstrap.IsOceanLabActive && !bootstrap.IsPaintLabActive)
        {
            bootstrap.DestructLabController.ToggleActive();
            return;
        }
        if (kbCheck != null && kbCheck.f5Key.wasPressedThisFrame && bootstrap.ModLabController != null && !bootstrap.IsLockstepActive && !bootstrap.IsMultiMapActive && !bootstrap.IsLlmArenaActive && !bootstrap.IsPhysicsLabActive && !bootstrap.IsOceanLabActive && !bootstrap.IsPaintLabActive && !bootstrap.IsDestructLabActive && !bootstrap.IsAudioLabActive)
        {
            bootstrap.ModLabController.ToggleActive();
            return;
        }
        if (kbCheck != null && kbCheck.f7Key.wasPressedThisFrame && bootstrap.AudioLabController != null && !bootstrap.IsLockstepActive && !bootstrap.IsMultiMapActive && !bootstrap.IsLlmArenaActive && !bootstrap.IsPhysicsLabActive && !bootstrap.IsOceanLabActive && !bootstrap.IsPaintLabActive && !bootstrap.IsDestructLabActive && !bootstrap.IsModLabActive)
        {
            bootstrap.AudioLabController.ToggleActive();
            return;
        }
        if (!bootstrap.IsInitialized) return;
        var mouse = Mouse.current;
        var kb = Keyboard.current;
        if (mouse == null || cameraController == null || cameraController.cam == null) return;
        if (bootstrap.IsLlmTextInputFocused) return;

        bool shift = kb != null && ((kb.leftShiftKey != null && kb.leftShiftKey.isPressed) || (kb.rightShiftKey != null && kb.rightShiftKey.isPressed));

        if (bootstrap.SelectedUnitIds.Count == 0)
        {
            IsAttackMoveArmed = false;
            IsAttackGroundArmed = false;
        }

        if (kb != null && kb.spaceKey.wasPressedThisFrame)
        {
            IsAttackMoveArmed = false;
            IsAttackGroundArmed = false;
            bootstrap.IssueStopCommand();
        }
        if (kb != null && kb.aKey.wasPressedThisFrame && bootstrap.SelectedUnitIds.Count > 0)
        {
            IsAttackMoveArmed = true;
            IsAttackGroundArmed = false;
        }
        if (kb != null && kb.gKey.wasPressedThisFrame && bootstrap.SelectedUnitIds.Count > 0)
        {
            IsAttackGroundArmed = true;
            IsAttackMoveArmed = false;
        }
        if (kb != null && kb.escapeKey.wasPressedThisFrame)
        {
            IsAttackMoveArmed = false;
            IsAttackGroundArmed = false;
        }
        if (kb != null && kb.mKey.wasPressedThisFrame && bootstrap.MultiMapController != null && !bootstrap.IsLockstepActive)
        {
            bootstrap.MultiMapController.ToggleInteractiveMode();
            return;
        }
        if (kb != null && kb.f8Key.wasPressedThisFrame && bootstrap.LlmController != null && !bootstrap.IsLockstepActive)
        {
            bootstrap.LlmController.ToggleActive();
            return;
        }
        if (bootstrap.IsLlmArenaActive && kb != null)
        {
            if (kb.jKey.wasPressedThisFrame) { bootstrap.LlmController.TriggerCurrentTaskNow(); return; }
            if (kb.f7Key.wasPressedThisFrame) { bootstrap.LlmController.StartBattle(); return; }
            if (kb.pKey.wasPressedThisFrame) { bootstrap.LlmController.TogglePause(); return; }
            if (kb.rKey.wasPressedThisFrame) { bootstrap.LlmController.ResetTacticalArena(); return; }
        }
        if (kb != null && kb.jKey.wasPressedThisFrame && bootstrap.IsLlmDirectorActive)
        {
            bootstrap.LlmController.TriggerCurrentTaskNow();
            return;
        }
        if (bootstrap.IsMultiMapActive && kb != null)
        {
            if (kb.tabKey.wasPressedThisFrame)
            {
                bootstrap.MultiMapController.SwitchToOtherSector();
                return;
            }
            if (kb.f5Key.wasPressedThisFrame)
            {
                bootstrap.MultiMapController.QuickSave();
                return;
            }
            if (kb.f6Key.wasPressedThisFrame)
            {
                bootstrap.MultiMapController.DispatchQuickConvoy();
                return;
            }
            if (kb.f9Key.wasPressedThisFrame)
            {
                bootstrap.MultiMapController.QuickLoad();
                return;
            }
            if (kb.f7Key.wasPressedThisFrame)
            {
                bootstrap.MultiMapController.TriggerEngagement();
                return;
            }
            if (kb.pKey.wasPressedThisFrame)
            {
                bootstrap.MultiMapController.TogglePause();
                return;
            }
        }
        if (kb != null && kb.tabKey.wasPressedThisFrame && !bootstrap.IsMultiMapActive && !bootstrap.IsLlmArenaActive)
        {
            bootstrap.ToggleAutoBattle();
        }
        if (kb != null && kb.nKey.wasPressedThisFrame && bootstrap.LockstepController != null && !bootstrap.IsLockstepActive && !bootstrap.IsMultiMapActive && !bootstrap.IsLlmArenaActive)
        {
            bootstrap.LockstepController.ToggleLobby();
        }
        if (kb != null && kb.tKey.wasPressedThisFrame)
        {
            bootstrap.ToggleHeadlights();
        }
        if (kb != null && kb.rKey.wasPressedThisFrame && !bootstrap.IsMultiMapActive && !bootstrap.IsLlmArenaActive)
        {
            bootstrap.ResetMatch();
            return;
        }
        if (kb != null && kb.bKey.wasPressedThisFrame && !bootstrap.IsMultiMapActive && !bootstrap.IsLlmArenaActive)
        {
            bootstrap.RebuildCityRandom();
            return;
        }

        Vector2 mp = mouse.position.ReadValue();
        bool overHud = bootstrap.IsPointerOverHud(mp);

        // Left mouse: AttackMove target click when armed, or single click / drag box select
        if (mouse.leftButton.wasPressedThisFrame && !overHud)
        {
            isMouseDown = true;
            isDragging = false;
            dragStart = mp;
            dragCurrent = mp;
        }
        else if (isMouseDown && mouse.leftButton.isPressed)
        {
            dragCurrent = mp;
            if (!IsAttackMoveArmed && (dragCurrent - dragStart).sqrMagnitude > 64f)
                isDragging = true;
        }
        else if (isMouseDown && mouse.leftButton.wasReleasedThisFrame)
        {
            isMouseDown = false;
            if (isDragging)
            {
                SelectInBox(dragStart, dragCurrent, shift);
                isDragging = false;
            }
            else if (IsAttackGroundArmed)
            {
                Ray gRay = cameraController.cam.ScreenPointToRay(mp);
                if (Physics.Raycast(gRay, out RaycastHit gHit, 600f, Stage8Layers.GroundMask, QueryTriggerInteraction.Ignore))
                {
                    if (vfx != null) vfx.SpawnAttackMarker(gHit.point + Vector3.up * 0.25f);
                    FixVec2 targetFix = new FixVec2(
                        Fix32.FromMilli(Mathf.RoundToInt(gHit.point.x * 1000f)),
                        Fix32.FromMilli(Mathf.RoundToInt(gHit.point.z * 1000f)));
                    bootstrap.IssueAttackGroundCommand(targetFix);
                }
                IsAttackGroundArmed = false;
            }
            else if (IsAttackMoveArmed)
            {
                HandleAttackOrMoveClick(mp, attackMoveOnGround: true);
                IsAttackMoveArmed = false;
            }
            else
            {
                SelectSingle(mp, shift);
            }
        }

        // Right mouse: short click issues Move/Attack (or AttackMove if armed); holding + drag rotates camera
        if (mouse.rightButton.wasPressedThisFrame && !overHud)
        {
            rmbDown = true;
            rmbDragged = false;
            rmbStartPos = mp;
        }
        else if (rmbDown && mouse.rightButton.isPressed)
        {
            if ((mp - rmbStartPos).sqrMagnitude >= Stage9ACameraController.RightDragThresholdPx * Stage9ACameraController.RightDragThresholdPx)
                rmbDragged = true;
        }
        else if (rmbDown && mouse.rightButton.wasReleasedThisFrame)
        {
            rmbDown = false;
            if (!rmbDragged)
            {
                bool am = IsAttackMoveArmed;
                HandleAttackOrMoveClick(mp, attackMoveOnGround: am);
                if (am) IsAttackMoveArmed = false;
            }
            rmbDragged = false;
        }
    }

    void SelectSingle(Vector2 screenPos, bool additive)
    {
        Camera cam = cameraController.cam;
        Ray ray = cam.ScreenPointToRay(screenPos);
        int pickedId = -1;

        if (Physics.Raycast(ray, out RaycastHit hit, 500f, 1 << Stage8Layers.Solid, QueryTriggerInteraction.Ignore))
        {
            for (int i = 0; i < bootstrap.TankVisuals.Count; i++)
            {
                var tv = bootstrap.TankVisuals[i];
                if (tv.Team == bootstrap.LocalPlayerTeam && bootstrap.World.Tanks[tv.UnitId].Alive != 0 &&
                    (hit.collider == tv.PickCollider || hit.transform.IsChildOf(tv.Root.transform)))
                {
                    pickedId = tv.UnitId;
                    break;
                }
            }
        }

        if (pickedId == -1)
        {
            // Screen-space fallback pick within 28px
            float bestDist = 28f * 28f;
            for (int i = 0; i < bootstrap.TankVisuals.Count; i++)
            {
                var tv = bootstrap.TankVisuals[i];
                if (tv.Team != bootstrap.LocalPlayerTeam || bootstrap.World.Tanks[tv.UnitId].Alive == 0) continue;
                Vector3 sp = cam.WorldToScreenPoint(tv.Root.transform.position + Vector3.up);
                if (sp.z <= 0f) continue;
                float dSq = (new Vector2(sp.x, sp.y) - screenPos).sqrMagnitude;
                if (dSq < bestDist)
                {
                    bestDist = dSq;
                    pickedId = tv.UnitId;
                }
            }
        }

        if (pickedId >= 0)
            bootstrap.SetSelection(new[] { pickedId }, additive);
        else if (!additive)
            bootstrap.SetSelection(System.Array.Empty<int>(), false);
    }

    void SelectInBox(Vector2 start, Vector2 end, bool additive)
    {
        Camera cam = cameraController.cam;
        float minX = Mathf.Min(start.x, end.x);
        float maxX = Mathf.Max(start.x, end.x);
        float minY = Mathf.Min(start.y, end.y);
        float maxY = Mathf.Max(start.y, end.y);

        var picked = new List<int>(32);
        for (int i = 0; i < bootstrap.TankVisuals.Count; i++)
        {
            var tv = bootstrap.TankVisuals[i];
            if (tv.Team != bootstrap.LocalPlayerTeam || bootstrap.World.Tanks[tv.UnitId].Alive == 0) continue;
            Vector3 sp = cam.WorldToScreenPoint(tv.Root.transform.position + Vector3.up * 0.8f);
            if (sp.z <= 0f) continue;
            if (sp.x >= minX && sp.x <= maxX && sp.y >= minY && sp.y <= maxY)
                picked.Add(tv.UnitId);
        }
        bootstrap.SetSelection(picked, additive);
    }

    void HandleAttackOrMoveClick(Vector2 screenPos, bool attackMoveOnGround)
    {
        if (bootstrap.SelectedUnitIds.Count == 0) return;
        Camera cam = cameraController.cam;
        Ray ray = cam.ScreenPointToRay(screenPos);

        // 1) Check enemy unit hit
        int enemyId = -1;
        if (Physics.Raycast(ray, out RaycastHit unitHit, 500f, 1 << Stage8Layers.Solid, QueryTriggerInteraction.Ignore))
        {
            for (int i = 0; i < bootstrap.TankVisuals.Count; i++)
            {
                var tv = bootstrap.TankVisuals[i];
                if (tv.Team != bootstrap.LocalPlayerTeam && bootstrap.World.Tanks[tv.UnitId].Alive != 0 &&
                    (unitHit.collider == tv.PickCollider || unitHit.transform.IsChildOf(tv.Root.transform)))
                {
                    enemyId = tv.UnitId;
                    break;
                }
            }
        }

        if (enemyId >= 0)
        {
            if (vfx != null) vfx.SpawnAttackMarker(bootstrap.TankVisuals[enemyId].Root.transform.position + Vector3.up * 0.35f);
            bootstrap.IssueAttackCommand(enemyId);
            return;
        }

        // 2) Ground Move or AttackMove
        if (Physics.Raycast(ray, out RaycastHit groundHit, 600f, Stage8Layers.GroundMask, QueryTriggerInteraction.Ignore))
        {
            FixVec2 targetFix = new FixVec2(
                Fix32.FromMilli(Mathf.RoundToInt(groundHit.point.x * 1000f)),
                Fix32.FromMilli(Mathf.RoundToInt(groundHit.point.z * 1000f)));
            if (attackMoveOnGround)
            {
                if (vfx != null) vfx.SpawnAttackMarker(groundHit.point + Vector3.up * 0.25f);
                bootstrap.IssueAttackMoveCommand(targetFix);
            }
            else
            {
                if (vfx != null) vfx.SpawnMoveMarker(groundHit.point + Vector3.up * 0.25f);
                bootstrap.IssueMoveCommand(targetFix);
            }
        }
    }

    void OnGUI()
    {
        if (!isDragging) return;
        if (boxTex == null)
        {
            boxTex = new Texture2D(1, 1);
            boxTex.SetPixel(0, 0, Color.white);
            boxTex.Apply();
        }

        float x1 = Mathf.Min(dragStart.x, dragCurrent.x);
        float x2 = Mathf.Max(dragStart.x, dragCurrent.x);
        float y1 = Screen.height - Mathf.Max(dragStart.y, dragCurrent.y);
        float y2 = Screen.height - Mathf.Min(dragStart.y, dragCurrent.y);
        Rect r = new Rect(x1, y1, x2 - x1, y2 - y1);

        GUI.color = new Color(0.25f, 1f, 0.45f, 0.18f);
        GUI.DrawTexture(r, boxTex);
        GUI.color = new Color(0.35f, 1f, 0.55f, 0.92f);
        GUI.DrawTexture(new Rect(r.xMin, r.yMin, r.width, 2f), boxTex);
        GUI.DrawTexture(new Rect(r.xMin, r.yMax - 2f, r.width, 2f), boxTex);
        GUI.DrawTexture(new Rect(r.xMin, r.yMin, 2f, r.height), boxTex);
        GUI.DrawTexture(new Rect(r.xMax - 2f, r.yMin, 2f, r.height), boxTex);
        GUI.color = Color.white;
    }
}
