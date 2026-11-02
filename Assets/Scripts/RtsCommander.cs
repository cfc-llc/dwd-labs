using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

// Stage 3: Roads, Obstacles, Dual-Route Pathfinding, Congestion & Unstuck (道路与寻路)
// Builds on Stage 1 & 2: Adds RtsNavSystem with Central Barrier, West Narrow Pass & East Wide Route,
// dynamic roadblock toggle (B), 3D route lines, traffic queueing & unstuck recovery.
public class RtsCommander : MonoBehaviour
{
    public TankController tank;
    public Camera view;
    public RtsNavSystem navSystem;
    public OutpostMission Mission { get; private set; }
    public bool ShowAiDetails => showAiDetails;

    public List<TankController> tanks = new List<TankController>();
    public List<TankController> selectedTanks = new List<TankController>();
    [System.NonSerialized] public Dictionary<int, List<TankController>> controlGroups = new Dictionary<int, List<TankController>>();

    Vector3 focus;
    float height = 85f;
    float shakeStrength;
    LineRenderer destination;

    public RangeTarget[] Targets { get; private set; }
    public EnemyTank[] Enemies { get; private set; }
    readonly List<GameObject> reserves = new List<GameObject>();
    GameObject reserveTemplate;
    public int ReserveCount => reserves.Count;

    public void PrepareReinforcements()
    {
        if (reserveTemplate || tanks.Count == 0) return;
        var holder = new GameObject("ReserveTemplate");
        holder.transform.SetParent(transform, false);
        holder.SetActive(false);
        reserveTemplate = Instantiate(tanks[0].gameObject, holder.transform);
        reserveTemplate.name = "HealthyReserveTemplate";
    }

    public GameObject SpawnReinforcement(bool friendly, int wave)
    {
        GameObject go;
        if (friendly)
        {
            go = Instantiate(reserveTemplate, new Vector3(wave == 1 ? -18f : 18f, reserveTemplate.transform.position.y, -35f), reserveTemplate.transform.rotation);
            go.name = $"FriendlyReserve{wave}";
            var unit = go.GetComponent<TankController>();
            unit.enabled = true; unit.EnsureParts(); unit.CaptureInitialPose(); unit.ResetRangeTank();
            unit.commandMode = true;
            tanks.Add(unit);
            unit.SetRadarBoost(Mission.radarBoostActive);
            unit.CommandAttackMove(new Vector3(45f, unit.transform.position.y, 20f + (wave - 1) * 18f));
        }
        else
        {
            var d = EnemyDefs[0];
            go = new GameObject($"HostileReserve{wave}");
            go.transform.position = new Vector3(wave == 1 ? -18f : 18f, 0f, 155f);
            var enemy = go.AddComponent<EnemyTank>();
            enemy.modelPrefab = Resources.Load<GameObject>(d.model); enemy.displayName = $"Enemy reserve {wave}";
            enemy.fitLength = d.fit; enemy.modelYawDeg = d.yaw; enemy.metallicScale = d.metal; enemy.paintTint = d.tint;
            enemy.number = 3 + wave; enemy.NavigationObstacleName = $"ReserveObs{wave}";
            enemy.Build(); enemy.EnableAutonomy(); enemy.Brain.huntEnabled = true; enemy.Brain.huntDelay = 2f;
            var roster = new List<EnemyTank>(Enemies) { enemy }; Enemies = roster.ToArray();
        }
        if (Mission) Mission.ApplyDifficultySettings();
        reserves.Add(go);
        return go;
    }

    public void ClearReinforcements()
    {
        var enemies = new List<EnemyTank>(Enemies ?? new EnemyTank[0]);
        foreach (var go in reserves)
        {
            if (!go) continue;
            var unit = go.GetComponent<TankController>();
            if (unit)
            {
                unit.SetSelected(false); selectedTanks.Remove(unit); tanks.Remove(unit);
                foreach (var group in controlGroups.Values) group.Remove(unit);
            }
            var enemy = go.GetComponent<EnemyTank>();
            if (enemy) { enemies.Remove(enemy); if (navSystem) navSystem.RemoveStaticObstacle(enemy.NavigationObstacleName); }
            go.SetActive(false); CombatFx.Kill(go);
        }
        Enemies = enemies.ToArray(); reserves.Clear();
    }
    public int EnemyAlive { get { int n = 0; if (Enemies != null) foreach (var e in Enemies) if (e && !e.Destroyed) n++; return n; } }
    public int MyAlive { get { int n = 0; foreach (var t in tanks) if (t && !t.Destroyed) n++; return n; } }

    struct EnemyDef
    {
        public string name, model; public Vector3 pos; public float fit, yaw, metal; public Color tint;
        public EnemyDef(string n, string m, Vector3 p, float f, float y, float me, Color t) { name = n; model = m; pos = p; fit = f; yaw = y; metal = me; tint = t; }
    }

    // Stage 4B: positions chosen for the Unity map (rock wall at z 56-68). Two enemies sit behind the central barrier
    // (the line of sight from the south is blocked), one stands in the open south-west field.
    static readonly EnemyDef[] EnemyDefs =
    {
        new EnemyDef("Tripo T-100", "Enemy/tripo_100tank_parts", new Vector3(-14f, 0f, 110f), 12f, 0f, 0.15f, new Color(0.58f, 0.56f, 0.42f)),
        new EnemyDef("Hunyuan Obj.279", "Enemy/hunyuan_nucleartank_parts", new Vector3(16f, 0f, 112f), 12f, 0f, 0.5f, Color.white),
        new EnemyDef("OGA CC0 Tank", "Enemy/oga_tank_parts", new Vector3(-84f, 0f, 30f), 12f, 0f, 1f, Color.white),
    };

    public void SpawnEnemies(bool autonomous = true)
    {
        EnsureNavSystem();
        if (Enemies != null) foreach (var e in Enemies) if (e) CombatFx.Kill(e.gameObject);
        Enemies = new EnemyTank[EnemyDefs.Length];
        for (int i = 0; i < EnemyDefs.Length; i++)
        {
            var d = EnemyDefs[i];
            var prefab = Resources.Load<GameObject>(d.model);
            if (!prefab) { Debug.LogError($"[ENEMY] model missing, skipped: {d.model}"); continue; }
            var go = new GameObject($"Enemy{i + 1}_{d.name.Replace(' ', '_')}");
            go.transform.position = d.pos;
            var e = go.AddComponent<EnemyTank>();
            e.modelPrefab = prefab; e.displayName = d.name; e.fitLength = d.fit; e.modelYawDeg = d.yaw;
            e.number = i + 1;
            e.metallicScale = d.metal; e.paintTint = d.tint;
            e.Build();
            Enemies[i] = e;
            e.NavigationObstacleName = $"EnemyObs{i + 1}";
            if (autonomous) e.EnableAutonomy();
            else navSystem.AddStaticObstacle(e.NavigationObstacleName, e.FootprintXZ());
        }
        Debug.Log($"[ENEMY] spawned {Enemies.Length} enemies");
    }
    public int HitCount
    {
        get { int count = 0; if (Targets != null) foreach (var t in Targets) if (t && t.Destroyed) count++; return count; }
    }

    // Box selection state
    bool isMouseDown;
    bool isDragging;
    Vector2 dragStart;
    Vector2 dragCurrent;

    // Feedback message
    string feedbackMsg = "";
    float feedbackTimer = 0f;
    bool showAiDetails;

    GUIStyle hud;
    static Texture2D whiteTexture;

    void Start()
    {
        if (!view) view = Camera.main;
        if (view) view.transform.SetParent(null, true);

        EnsureNavSystem();
        FindOrSpawnTanks();

        focus = new Vector3(0f, 0f, 35f);
        destination = MakeMarker("Destination", 2f, Color.yellow);
        var oldMarkers = GameObject.Find("Markers");
        if (oldMarkers) oldMarkers.SetActive(false);

        // Setup 3 Range Targets:
        // Target 1: South-West (in front of barrier, preserves Stage 2 test)
        // Target 2: North Outpost Center (behind Central Barrier, requires detour)
        // Target 3: North-East Outpost (beyond East Route)
        Targets = new RangeTarget[3];
        Vector3[] positions = { new Vector3(-48f, 2.5f, 36f), new Vector3(0f, 2.5f, 98f), new Vector3(37f, 2.5f, 95f) };
        for (int i = 0; i < 3; i++)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = $"RangeTarget{i + 1}";
            go.transform.position = positions[i];
            go.transform.localScale = Vector3.one * 5f;
            Targets[i] = go.AddComponent<RangeTarget>();
            Targets[i].number = i + 1;
            Targets[i].ResetTarget();
        }

        SpawnEnemies();
        Mission = gameObject.AddComponent<OutpostMission>();
        Mission.Initialize(this);
        UpdateCamera();
        Debug.Log($"[RTS] READY Stage 6: Outpost Assault, {tanks.Count} tanks discovered");
    }

    public void EnsureNavSystem()
    {
        if (!navSystem) navSystem = FindFirstObjectByType<RtsNavSystem>();
        if (!navSystem)
        {
            var go = new GameObject("RtsNavSystem");
            navSystem = go.AddComponent<RtsNavSystem>();
        }
        navSystem.EnsureInitialized();
    }

    public void FindOrSpawnTanks()
    {
        tanks.Clear();
        var found = FindObjectsByType<TankController>(FindObjectsSortMode.None);
        foreach (var t in found)
        {
            if (t && !tanks.Contains(t)) tanks.Add(t);
        }

        // Match the enemy models' 12 m maximum horizontal length before cloning.
        foreach (var t in tanks) t.FitToLength(12f);

        // If only 1 tank exists, instantiate 2 more to create a 3-tank squad
        if (tanks.Count == 1 && tank != null)
        {
            Vector3 basePos = tank.transform.position;
            tank.transform.position = basePos + new Vector3(-18f, 0f, 0f);

            var t2Obj = Instantiate(tank.gameObject, basePos, tank.transform.rotation);
            t2Obj.name = "Tank2";
            var t2 = t2Obj.GetComponent<TankController>();
            tanks.Add(t2);

            var t3Obj = Instantiate(tank.gameObject, basePos + new Vector3(18f, 0f, 0f), tank.transform.rotation);
            t3Obj.name = "Tank3";
            var t3 = t3Obj.GetComponent<TankController>();
            tanks.Add(t3);
        }

        foreach (var t in tanks)
        {
            t.commandMode = true;
            t.CaptureInitialPose();
        }
    }

    public void ClearSelection()
    {
        foreach (var t in selectedTanks)
        {
            if (t) t.SetSelected(false);
        }
        selectedTanks.Clear();
    }

    public void ResetRange()
    {
        ClearReinforcements();
        if (navSystem) { navSystem.SetRoadblockMode(0); navSystem.ResetCoverCounters(); }
        SmokeSystem.ClearAll();
        ArtillerySystem.ClearAll();
        foreach (var t in tanks) if (t) t.ResetRangeTank();
        if (Targets != null) foreach (var target in Targets) if (target) target.ResetTarget();
        if (Enemies != null) foreach (var e in Enemies) if (e) e.ResetEnemy();
        Shell.ClearRangeEffects();
        ClearSelection();
        controlGroups.Clear();

        focus = new Vector3(0f, 0f, 35f);
        height = 85f;
        UpdateCamera();
        if (destination) destination.enabled = false;
        ShowFeedback("Range, routes and squads reset");
        GUIUtility.keyboardControl = 0;
        Debug.Log("[RANGE] SQUAD RESET");
        if (Mission) Mission.Restart();
    }

    public void CycleRoadblock()
    {
        EnsureNavSystem();
        string modeName = navSystem.CycleRoadblockMode();
        ShowFeedback($"Roadblock: {modeName}", 2.5f);
        GUIUtility.keyboardControl = 0;
    }

    public void MoveSquadNorthOutpost()
    {
        if (selectedTanks.Count == 0)
        {
            foreach (var t in tanks)
            {
                if (t)
                {
                    selectedTanks.Add(t);
                    t.SetSelected(true);
                }
            }
        }
        IssueFormationMove(new Vector3(0f, 0f, 92f));
        GUIUtility.keyboardControl = 0;
    }

    public void TriggerNarrowPassJamTest()
    {
        if (Mission && Mission.IsTerminal) return;
        EnsureNavSystem();
        if (tanks.Count >= 3)
        {
            navSystem.SetRoadblockMode(0);
            foreach (var t in tanks) t.CommandStop();

            // Place Tank1 inside West Narrow Pass entrance, Tank3 sideways blocking West Pass interior, Tank2 north of East Route
            tanks[0].transform.SetPositionAndRotation(new Vector3(-32f, 0f, 46f), Quaternion.Euler(0f, -90f, 0f));
            tanks[2].transform.SetPositionAndRotation(new Vector3(-32f, 0f, 60f), Quaternion.Euler(0f, 0f, 0f));
            tanks[1].transform.SetPositionAndRotation(new Vector3(37f, 0f, 90f), Quaternion.Euler(0f, 90f, 0f));

            ClearSelection();
            foreach (var t in tanks)
            {
                selectedTanks.Add(t);
                t.SetSelected(true);
            }

            tanks[0].CommandMove(new Vector3(-18f, 0f, 92f));
            tanks[1].CommandMove(new Vector3(37f, 0f, 30f));
            focus = new Vector3(0f, 0f, 55f);
            ShowFeedback("Jam Test: Tank1 hits blocker -> Unstuck -> Detours East & passes Tank2!", 3.5f);
        }
        GUIUtility.keyboardControl = 0;
    }

    public void ShowFeedback(string msg, float duration = 2f)
    {
        feedbackMsg = msg;
        feedbackTimer = duration;
    }

    public void SelectRay(Ray ray, bool isShift = false)
    {
        if (Physics.Raycast(ray, out RaycastHit hit, 1000f))
        {
            var hitTank = hit.collider.GetComponentInParent<TankController>();
            if (hitTank && !hitTank.Destroyed && tanks.Contains(hitTank))
            {
                if (isShift)
                {
                    if (selectedTanks.Contains(hitTank))
                    {
                        selectedTanks.Remove(hitTank);
                        hitTank.SetSelected(false);
                    }
                    else
                    {
                        selectedTanks.Add(hitTank);
                        hitTank.SetSelected(true);
                    }
                }
                else
                {
                    ClearSelection();
                    selectedTanks.Add(hitTank);
                    hitTank.SetSelected(true);
                }
                ShowFeedback($"Tank selected ({selectedTanks.Count} total)");
                Debug.Log($"[RTS] CLICK SELECTED count={selectedTanks.Count}");
                return;
            }
        }
        if (!isShift)
        {
            ClearSelection();
            ShowFeedback("Selection cleared");
        }
    }

    public void SelectScreenRect(Rect screenRect, bool isShift = false)
    {
        if (!view) return;
        if (!isShift) ClearSelection();
        foreach (var t in tanks)
        {
            if (!t || t.Destroyed || !t.gameObject.activeInHierarchy) continue;
            var box = t.GetComponent<BoxCollider>();
            if (!box) continue;
            Vector2 min = Vector2.positiveInfinity, max = Vector2.negativeInfinity;
            bool visible = false;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = box.center + Vector3.Scale(box.size * 0.5f,
                    new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                Vector3 sp = view.WorldToScreenPoint(t.transform.TransformPoint(corner));
                if (sp.z <= 0f) continue;
                visible = true;
                min = Vector2.Min(min, new Vector2(sp.x, sp.y));
                max = Vector2.Max(max, new Vector2(sp.x, sp.y));
            }
            // Select the visible vehicle envelope, not an imported pivot below its tracks.
            if (!visible || !screenRect.Overlaps(Rect.MinMaxRect(min.x, min.y, max.x, max.y))) continue;
            if (!selectedTanks.Contains(t)) { selectedTanks.Add(t); t.SetSelected(true); }
        }
        ShowFeedback($"Box selected {selectedTanks.Count} tanks");
        Debug.Log($"[RTS] BOX SELECTED count={selectedTanks.Count}");
    }

    public void CommandRay(Ray ray)
    {
        if (Mission && Mission.IsTerminal) return;
        if (selectedTanks.Count == 0) return;

        // Target attack check
        if (Physics.Raycast(ray, out RaycastHit hit, 1000f))
        {
            var target = hit.collider.GetComponentInParent<Shootable>();
            if (target && !(target is TankController) && !target.Destroyed)
            {
                foreach (var t in selectedTanks)
                {
                    if (t) t.CommandAttack(target);
                }
                ShowFeedback($"Squad attacking {target.DisplayName} ({selectedTanks.Count} tanks)");
                Debug.Log($"[RTS] SQUAD ATTACK target={target.name}");
                return;
            }
        }

        // Ground formation move
        if (new Plane(Vector3.up, Vector3.zero).Raycast(ray, out float enter))
        {
            Vector3 point = ray.GetPoint(enter);
            point.x = Mathf.Clamp(point.x, -170f, 170f);
            point.z = Mathf.Clamp(point.z, -170f, 170f);
            IssueFormationMove(point, Keyboard.current != null && Keyboard.current.shiftKey.isPressed);
        }
    }

    public void IssueFormationMove(Vector3 point, bool attackMove = false)
    {
        if (Mission && Mission.IsTerminal) return;
        int count = selectedTanks.Count;
        if (count == 0) return;

        Vector3 centerDest = point;
        if (navSystem != null)
        {
            centerDest = navSystem.ClampToWalkable(new Vector3(point.x, 0f, point.z));
        }

        if (destination)
        {
            destination.transform.position = new Vector3(centerDest.x, 0.1f, centerDest.z);
            destination.enabled = true;
        }

        if (count == 1)
        {
            if (attackMove) selectedTanks[0].CommandAttackMove(centerDest);
            else selectedTanks[0].CommandMove(centerDest);
            ShowFeedback($"Move to ({centerDest.x:F1}, {centerDest.z:F1}) [{selectedTanks[0].ActiveRouteName}]");
            return;
        }

        // Centroid of selected squad
        Vector3 centroid = Vector3.zero;
        foreach (var t in selectedTanks) centroid += t.transform.position;
        centroid /= count;

        // Movement direction in XZ plane
        Vector3 moveVec = centerDest - centroid;
        moveVec.y = 0f;
        Vector3 forward = moveVec.normalized;
        if (forward.sqrMagnitude < 0.01f)
        {
            forward = selectedTanks[0].transform.right;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.01f) forward = Vector3.forward;
            else forward = forward.normalized;
        }

        // Perpendicular right vector for abreast formation (Unity +Z forward -> +X right is (forward.z, 0, -forward.x))
        Vector3 right = new Vector3(forward.z, 0f, -forward.x).normalized;
        float spacing = 15f;

        List<Vector3> assignedSlots = new List<Vector3>();
        for (int i = 0; i < count; i++)
        {
            float col = (float)i - (float)(count - 1) / 2f;
            Vector3 targetPos = centerDest + right * (col * spacing);
            targetPos.x = Mathf.Clamp(targetPos.x, -170f, 170f);
            targetPos.z = Mathf.Clamp(targetPos.z, -170f, 170f);
            if (navSystem != null)
            {
                targetPos = navSystem.ClampToWalkable(targetPos);
                foreach (var existing in assignedSlots)
                {
                    if (Vector3.Distance(targetPos, existing) < 11f)
                    {
                        targetPos = navSystem.ClampToWalkable(existing - forward * 14f);
                    }
                }
            }
            assignedSlots.Add(targetPos);
            if (attackMove) selectedTanks[i].CommandAttackMove(targetPos);
            else selectedTanks[i].CommandMove(targetPos);
        }

        ShowFeedback($"Squad {(attackMove ? "ATTACK-MOVE" : "move")} ({count} tanks)");
        Debug.Log($"[RTS] SQUAD FORMATION MOVE: {count} units centered at {centerDest}");
    }

    static LineRenderer MakeMarker(string name, float radius, Color color)
    {
        var go = new GameObject(name);
        var line = go.AddComponent<LineRenderer>();
        line.useWorldSpace = false;
        line.loop = true;
        line.widthMultiplier = 0.22f;
        line.positionCount = 48;
        var shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (!shader) shader = Shader.Find("Sprites/Default");
        line.material = new Material(shader);
        line.material.color = color;
        line.startColor = line.endColor = color;
        for (int i = 0; i < 48; i++)
        {
            float a = i * Mathf.PI * 2f / 48;
            line.SetPosition(i, new Vector3(Mathf.Cos(a) * radius, 0.1f, Mathf.Sin(a) * radius));
        }
        line.enabled = false;
        return line;
    }

    public void FocusCameraOn(Vector3 targetFocus, float targetHeight = 65f)
    {
        focus = new Vector3(Mathf.Clamp(targetFocus.x, -180f, 180f), 0f, Mathf.Clamp(targetFocus.z, -180f, 180f));
        height = Mathf.Clamp(targetHeight, 25f, 140f);
        UpdateCamera();
    }

    public void AddScreenShake(float amount)
    {
        shakeStrength = Mathf.Max(shakeStrength, amount);
    }

    void UpdateCamera()
    {
        if (!view) return;
        // Keep the playable view above the mission panel at every Game-view size.
        float hudHeight = Mission && Mission.GameplayEnabled ? OutpostMission.HudHeight * Mathf.Max(1f, Screen.height / 900f) : 0f;
        float bottom = Mathf.Clamp(hudHeight / Mathf.Max(1f, Screen.height), 0f, 0.5f);
        view.rect = new Rect(0f, bottom, 1f, 1f - bottom);
        Vector3 shake = Vector3.zero;
        if (shakeStrength > 0.001f)
        {
            shake = new Vector3(
                (Random.value - 0.5f) * 2f * shakeStrength,
                (Random.value - 0.5f) * 1.2f * shakeStrength,
                (Random.value - 0.5f) * 2f * shakeStrength);
            shakeStrength = Mathf.Max(0f, shakeStrength - Time.deltaTime * 6f);
        }
        view.transform.position = focus + new Vector3(0f, height, -height * 0.7f) + shake;
        view.transform.LookAt(focus + shake * 0.35f);
        view.farClipPlane = 1000f;
    }

    void Update()
    {
        var kb = Keyboard.current;
        var mouse = Mouse.current;
        if (kb == null || mouse == null) return;

        // Camera Pan
        Vector3 pan = new Vector3(
            ((kb.dKey.isPressed || kb.rightArrowKey.isPressed) ? 1f : 0f) - ((kb.aKey.isPressed || kb.leftArrowKey.isPressed) ? 1f : 0f),
            0f,
            ((kb.wKey.isPressed || kb.upArrowKey.isPressed) ? 1f : 0f) - ((kb.sKey.isPressed || kb.downArrowKey.isPressed) ? 1f : 0f));
        focus += pan.normalized * height * 0.8f * Time.deltaTime;
        focus.x = Mathf.Clamp(focus.x, -180f, 180f);
        focus.z = Mathf.Clamp(focus.z, -180f, 180f);

        // Zoom
        float scroll = mouse.scroll.ReadValue().y;
        if (Mathf.Abs(scroll) > 0.01f) height = Mathf.Clamp(height - Mathf.Sign(scroll) * 5f, 25f, 140f);

        // Hotkeys
        if (kb.homeKey.wasPressedThisFrame)
        {
            if (selectedTanks.Count > 0)
            {
                Vector3 center = Vector3.zero;
                foreach (var t in selectedTanks) if (t) center += t.transform.position;
                focus = new Vector3(center.x / selectedTanks.Count, 0f, center.z / selectedTanks.Count);
            }
            else if (tanks.Count > 0)
            {
                Vector3 center = Vector3.zero;
                foreach (var t in tanks) if (t) center += t.transform.position;
                focus = new Vector3(center.x / tanks.Count, 0f, center.z / tanks.Count);
            }
        }
        if (kb.escapeKey.wasPressedThisFrame) ClearSelection();
        if (kb.f1Key.wasPressedThisFrame) showAiDetails = !showAiDetails;
        if (kb.hKey.wasPressedThisFrame && Mission && !Mission.IsTerminal) Mission.RetreatSelected();
        if (kb.cKey.wasPressedThisFrame && Mission && !Mission.IsTerminal) Mission.TriggerCoverDemo();
        if (kb.rKey.wasPressedThisFrame && Mission && !Mission.IsTerminal) Mission.CallArtilleryAtMousePoint();
        if (kb.tKey.wasPressedThisFrame && Mission && !Mission.IsTerminal) Mission.PrepareRetreatQuick();
        if (kb.gKey.wasPressedThisFrame && Mission) Mission.ThrowSmokeAtMousePoint();
        if (kb.bKey.wasPressedThisFrame) CycleRoadblock();
        if (kb.nKey.wasPressedThisFrame) MoveSquadNorthOutpost();
        if (kb.mKey.wasPressedThisFrame) TriggerNarrowPassJamTest();
        if (kb.xKey.wasPressedThisFrame && selectedTanks.Count > 0)
        {
            foreach (var t in selectedTanks) if (t) t.CommandStop();
            if (destination) destination.enabled = false;
            ShowFeedback($"Squad stopped ({selectedTanks.Count} tanks)");
            Debug.Log("[RTS] SQUAD STOP");
        }
        if (kb.backspaceKey.wasPressedThisFrame) ResetRange();

        // Control Groups: 1 ~ 9
        for (int i = 1; i <= 9; i++)
        {
            Key key = (Key)((int)Key.Digit1 + (i - 1));
            if (kb[key].wasPressedThisFrame)
            {
                if (kb.ctrlKey.isPressed)
                {
                    controlGroups[i] = new List<TankController>(selectedTanks);
                    ShowFeedback($"Group {i} set ({selectedTanks.Count} tanks)");
                    Debug.Log($"[RTS] GROUP {i} SET: {selectedTanks.Count} tanks");
                }
                else
                {
                    if (controlGroups.TryGetValue(i, out var gList))
                    {
                        ClearSelection();
                        foreach (var t in gList)
                        {
                            if (t)
                            {
                                selectedTanks.Add(t);
                                t.SetSelected(true);
                            }
                        }
                        ShowFeedback($"Group {i} recalled ({selectedTanks.Count} tanks)");
                        Debug.Log($"[RTS] GROUP {i} RECALLED: {selectedTanks.Count} tanks");
                    }
                    else
                    {
                        ShowFeedback($"Group {i} is empty");
                    }
                }
            }
        }

        UpdateCamera();

        // Mouse Selection & Commands
        Ray ray = view.ScreenPointToRay(mouse.position.ReadValue());

        // Left Mouse Button: Click or Drag Box Select
        if (mouse.leftButton.wasPressedThisFrame)
        {
            float uiScale = Mathf.Max(1f, Screen.height / 900f);
            Vector2 guiPoint = new Vector2(mouse.position.ReadValue().x, Screen.height - mouse.position.ReadValue().y) / uiScale;
            if (!(Mission && Mission.GameplayEnabled ? Mission.IsOverHud(mouse.position.ReadValue()) : new Rect(10, 155, 920, 36).Contains(guiPoint)))
            {
                isMouseDown = true;
                isDragging = false;
                dragStart = mouse.position.ReadValue();
                dragCurrent = dragStart;
            }
        }

        if (isMouseDown && mouse.leftButton.isPressed)
        {
            dragCurrent = mouse.position.ReadValue();
            if (!isDragging && (dragCurrent - dragStart).magnitude > 6f)
            {
                isDragging = true;
            }
        }

        if (isMouseDown && mouse.leftButton.wasReleasedThisFrame)
        {
            isMouseDown = false;
            bool isShift = kb.shiftKey.isPressed;

            if (isDragging)
            {
                isDragging = false;
                Vector2 p1 = dragStart;
                Vector2 p2 = mouse.position.ReadValue();
                Rect screenRect = new Rect(Mathf.Min(p1.x, p2.x), Mathf.Min(p1.y, p2.y), Mathf.Abs(p1.x - p2.x), Mathf.Abs(p1.y - p2.y));

                SelectScreenRect(screenRect, isShift);
            }
            else
            {
                SelectRay(ray, isShift);
            }
        }

        // Right Mouse Button: Command Move or Attack
        if (mouse.rightButton.wasPressedThisFrame)
        {
            CommandRay(ray);
        }

        // Destination marker
        bool anyMoving = false;
        foreach (var t in selectedTanks)
        {
            if (t && t.HasMoveOrder) anyMoving = true;
        }
        if (!anyMoving && destination) destination.enabled = false;

        if (feedbackTimer > 0f) feedbackTimer -= Time.deltaTime;
    }

    void OnGUI()
    {
        if (isDragging)
        {
            Vector2 p1 = dragStart;
            Vector2 p2 = dragCurrent;
            float y1 = Screen.height - p1.y;
            float y2 = Screen.height - p2.y;
            Rect guiBox = new Rect(Mathf.Min(p1.x, p2.x), Mathf.Min(y1, y2), Mathf.Abs(p1.x - p2.x), Mathf.Abs(y1 - y2));
            DrawScreenRect(guiBox, new Color(0.1f, 1f, 0.4f, 0.15f));
            DrawScreenRectBorder(guiBox, 1.5f, new Color(0.1f, 1f, 0.4f, 0.85f));
        }

        if (Mission && Mission.GameplayEnabled && !showAiDetails) return;
        Matrix4x4 previous = GUI.matrix;
        GUI.matrix = Matrix4x4.Scale(Vector3.one * Mathf.Max(1f, Screen.height / 900f));
        GUI.color = Color.white;
        if (hud == null) hud = new GUIStyle(GUI.skin.label) { fontSize = 15, normal = { textColor = Color.white } };

        int movingCount = 0;
        int attackingCount = 0;
        int yieldingCount = 0;
        int unstuckTotal = 0;
        List<string> activeRoutes = new List<string>();

        foreach (var t in tanks)
        {
            if (!t) continue;
            unstuckTotal += t.UnstuckCount;
            if (t.IsYielding) yieldingCount++;
        }

        foreach (var t in selectedTanks)
        {
            if (!t) continue;
            if (t.AttackTarget) attackingCount++;
            else if (t.HasMoveOrder)
            {
                movingCount++;
                if (!string.IsNullOrEmpty(t.ActiveRouteName) && t.ActiveRouteName != "IDLE" && !activeRoutes.Contains(t.ActiveRouteName))
                    activeRoutes.Add(t.ActiveRouteName);
            }
        }

        string squadAction = "IDLE";
        if (attackingCount > 0) squadAction = $"ATTACKING ({attackingCount})";
        else if (movingCount > 0)
        {
            string rInfo = activeRoutes.Count > 0 ? (" via " + string.Join("/", activeRoutes)) : "";
            squadAction = $"MOVING ({movingCount}/{selectedTanks.Count}){rInfo}";
        }

        string roadblockStr = navSystem ? navSystem.GetRoadblockName() : "BOTH OPEN";

        string groupsStr = "";
        foreach (var pair in controlGroups)
        {
            int alive = 0;
            foreach (var t in pair.Value) if (t) alive++;
            if (alive > 0) groupsStr += $" [{pair.Key}: {alive}]";
        }

        GUI.Label(new Rect(10, 56, 1150, 24), "LMB: Select/Drag (Shift: add) | RMB: Pathfind Move / Attack | B: Cycle Roadblock | N: North Outpost | M: Jam Test", hud);
        GUI.Label(new Rect(10, 80, 1250, 24), "Shift+RMB: ATTACK-MOVE | X: Stop / Hold fire | G: Throw Smoke at mouse | C: Cover Demo | H: Retreat | WASD: Camera | Wheel: Zoom | Ctrl+1~9: Group | Home: Focus | F1: AI details", hud);
        GUI.Label(new Rect(10, 104, 1150, 24), $"SELECTED: {selectedTanks.Count}/{tanks.Count} | SQUAD: {squadAction} | ROUTES: {roadblockStr} | YIELDING: {yieldingCount} | UNSTUCK: {unstuckTotal} | TARGETS: {HitCount}/3{(HitCount == 3 ? " - ALL HIT!" : "")} | ENEMIES: {EnemyAlive}/{(Enemies == null ? 0 : Enemies.Length)} | MY TANKS: {MyAlive}/{tanks.Count}{(groupsStr != "" ? " | GROUPS:" + groupsStr : "")}", hud);

        if (feedbackTimer > 0f)
        {
            var fStyle = new GUIStyle(hud) { fontSize = 18, normal = { textColor = new Color(1f, 0.9f, 0.2f) } };
            GUI.Label(new Rect(10, 130, 900, 26), feedbackMsg, fStyle);
        }

        if ((!Mission || !Mission.GameplayEnabled) && GUI.Button(new Rect(10, 160, 210, 32), "Reset Range (Backspace)")) ResetRange();
        if (GUI.Button(new Rect(230, 160, 190, 32), "Cycle Roadblock (B)")) CycleRoadblock();
        if (GUI.Button(new Rect(430, 160, 220, 32), "Squad -> North Outpost (N)")) MoveSquadNorthOutpost();
        if (GUI.Button(new Rect(660, 160, 220, 32), "Test Narrow Pass Jam (M)")) TriggerNarrowPassJamTest();

        if (showAiDetails && Enemies != null)
        {
            int row = 0;
            foreach (var enemy in Enemies)
            {
                if (!enemy || !enemy.Brain) continue;
                var ai = enemy.Brain;
                GUI.Label(new Rect(10, 200 + row++ * 22, 1100, 22), $"{enemy.DisplayName}: {ai.State} | {ai.Reason} | target: {(ai.Target ? ai.Target.name : "none")} | shots: {ai.ShotsFired}", hud);
            }
        }

        GUI.matrix = previous;
    }

    public static void DrawScreenRect(Rect rect, Color color)
    {
        if (whiteTexture == null)
        {
            whiteTexture = new Texture2D(1, 1);
            whiteTexture.SetPixel(0, 0, Color.white);
            whiteTexture.Apply();
        }
        Color prev = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(rect, whiteTexture);
        GUI.color = prev;
    }

    public static void DrawScreenRectBorder(Rect rect, float thickness, Color color)
    {
        DrawScreenRect(new Rect(rect.xMin, rect.yMin, rect.width, thickness), color);
        DrawScreenRect(new Rect(rect.xMin, rect.yMin, thickness, rect.height), color);
        DrawScreenRect(new Rect(rect.xMax - thickness, rect.yMin, thickness, rect.height), color);
        DrawScreenRect(new Rect(rect.xMin, rect.yMax - thickness, rect.width, thickness), color);
    }
}

