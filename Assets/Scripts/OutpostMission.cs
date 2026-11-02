using System.Collections.Generic;
using UnityEngine;

// Stage 6E: Remote Artillery Support (after radar capture) on top of
// 6D Smoke Screening, 6C Tactical Cover, 6B Reinforcements/Retreat and 6A Dual Outpost.
[DefaultExecutionOrder(100)]
public class OutpostMission : MonoBehaviour
{
    public enum Phase { Active, Capturing, Contested, Victory, Defeat }
    public static OutpostMission Active { get; private set; }

    public static readonly Vector3 Point = new Vector3(0f, 0f, 105f); // Backward-compatibility
    public const float Radius = 22f, CaptureSeconds = 8f;              // Backward-compatibility

    public static readonly Vector3 RadarPoint = new Vector3(-45f, 0f, 38f);
    public const float RadarRadius = 16f, RadarCaptureSeconds = 5f;

    public static readonly Vector3 OutpostPoint = new Vector3(0f, 0f, 105f);
    public const float OutpostRadius = 22f, OutpostCaptureSeconds = 8f;

    public class PointData
    {
        public string id;
        public string displayName;
        public Vector3 position;
        public float radius;
        public float captureSeconds;
        public string ownerTeam = "NEUTRAL"; // "NEUTRAL", "FRIENDLY", "HOSTILE"
        public Phase state = Phase.Active;
        public float progress = 0f;
        public GameObject marker;
        public LineRenderer ring;
        public Renderer flag;
        public TextMesh caption;
    }

    public PointData radarData { get; private set; }
    public PointData outpostData { get; private set; }

    public Phase State { get; private set; }
    public float Progress => outpostData != null ? outpostData.progress : 0f;
    public float Elapsed { get; private set; }
    public string Reason { get; private set; }
    public bool GameplayEnabled { get; private set; } = true;
    public bool SimulationEnabled = true;
    public bool IsTerminal => GameplayEnabled && (State == Phase.Victory || State == Phase.Defeat);
    public RtsCommander Commander { get; private set; }

    public float friendlyTickets = 200f;
    public float maxFriendlyTickets = 200f;
    public float hostileTickets = 120f;
    public float maxHostileTickets = 120f;
    public float ticketBleedRate = 6.0f;

    public bool radarBoostActive { get; private set; } = false;
    public const float HudHeight = 230f;
    public bool ReinforcementsEnabled = true;
    public bool FoolproofDifficulty = true;
    public int FriendlyWaves { get; private set; }
    public int HostileWaves { get; private set; }
    public string WaveNotice { get; private set; } = "Reinforcements inbound";
    public int CoverDemoStep { get; private set; } = 0;
    readonly List<LineRenderer> losLines = new List<LineRenderer>();

    public void ApplyDifficultySettings()
    {
        if (!Commander) return;
        bool easy = GameplayEnabled && FoolproofDifficulty;
        if (Commander.tanks != null)
        {
            foreach (var t in Commander.tanks)
            {
                if (!t) continue;
                t.reloadTime = easy ? 1.4f : 2.0f;
                t.turretSpeed = easy ? 85f : 40f;
                t.gunPitchSpeed = easy ? 30f : 15f;
            }
        }
        if (Commander.Enemies != null)
        {
            foreach (var e in Commander.Enemies)
            {
                if (!e || !e.Brain) continue;
                e.Brain.shellDamage = easy ? 6f : 24f;
                e.Brain.reloadTime = easy ? 3.2f : 3.0f;
            }
        }
    }

    public void TriggerCoverDemo()
    {
        if (!GameplayEnabled || !Commander || Commander.tanks.Count == 0 || Commander.Enemies == null || Commander.Enemies.Length < 2) return;
        if (CoverDemoStep == 0 || CoverDemoStep >= 2)
        {
            CoverDemoStep = 1;
            Commander.ResetRange();
            CoverDemoStep = 1;
            ReinforcementsEnabled = false;
            if (Commander.navSystem) Commander.navSystem.ResetCoverCounters();
            for (int i = 0; i < Commander.tanks.Count; i++)
            {
                var t = Commander.tanks[i];
                if (!t) continue;
                t.CommandStop();
                t.AutoCombatEnabled = (i == 0);
                if (i > 0) t.transform.position = new Vector3(-18f + i * 18f, t.transform.position.y, -25f);
            }
            for (int i = 0; i < Commander.Enemies.Length; i++)
            {
                var e = Commander.Enemies[i];
                if (!e || !e.Brain) continue;
                e.ResetEnemy();
                e.Brain.enabled = false;
                if (i != 1) e.transform.position = new Vector3(120f, 0f, 110f + i * 15f);
            }
            var demoUnit = Commander.tanks[0];
            var demoEnemy = Commander.Enemies[1];
            // Place across CoverWestBoulder (-58, 2.2, 98)
            demoUnit.transform.SetPositionAndRotation(new Vector3(-58f, demoUnit.transform.position.y, 82f), Quaternion.Euler(0f, -90f, 0f));
            demoUnit.CommandStop();
            demoUnit.ResetLoSForDemo();
            demoEnemy.transform.SetPositionAndRotation(new Vector3(-58f, 0f, 114f), Quaternion.Euler(0f, 180f, 0f));
            demoEnemy.Brain.Initialize();
            demoEnemy.Brain.enabled = false;
            ApplyDifficultySettings();
            Physics.SyncTransforms();
            demoUnit.StepAutonomy(0.05f);
            demoUnit.FireToward(demoEnemy.AimPoint);
            demoEnemy.Brain.FireToward(demoUnit.AimPoint);
            Commander.ClearSelection();
            Commander.selectedTanks.Add(demoUnit);
            demoUnit.SetSelected(true);
            Commander.FocusCameraOn(new Vector3(-58f, 0f, 98f), 62f);
            WaveNotice = "6C DEMO 1/2: Cover blocks LoS & shells (0 dmg)! Press C again to emerge.";
            Reason = WaveNotice;
        }
        else
        {
            CoverDemoStep = 2;
            var demoUnit = Commander.tanks[0];
            var demoEnemy = Commander.Enemies[1];
            demoUnit.transform.SetPositionAndRotation(new Vector3(-45f, demoUnit.transform.position.y, 82f), Quaternion.Euler(0f, -90f, 0f));
            demoUnit.CommandStop();
            demoUnit.ResetLoSForDemo();
            demoEnemy.transform.SetPositionAndRotation(new Vector3(-45f, 0f, 114f), Quaternion.Euler(0f, 180f, 0f));
            demoEnemy.Brain.Initialize();
            demoEnemy.Brain.huntEnabled = false;
            demoEnemy.Brain.enabled = true;
            ApplyDifficultySettings();
            Physics.SyncTransforms();
            demoUnit.StepAutonomy(0.05f);
            Commander.FocusCameraOn(new Vector3(-45f, 0f, 98f), 62f);
            WaveNotice = "6C DEMO 2/2: Emerged from cover -> immediate radar lock & live fire!";
            Reason = WaveNotice;
        }
    }

    public void PrepareRetreatQuick()
    {
        if (!GameplayEnabled || !Commander || Commander.tanks.Count == 0) return;
        TankController target = Commander.selectedTanks.Count > 0 ? Commander.selectedTanks[0] : Commander.tanks[0];
        if (!target || target.Destroyed) return;
        target.health = Mathf.Max(1f, target.maxHealth * 0.18f);
        Commander.ClearSelection();
        Commander.selectedTanks.Add(target);
        target.SetSelected(true);
        WaveNotice = $"{target.name} set to 18% HP (<25%). Press H now to test tactical retreat! (prep key is T)";
    }

    // ---------- Stage 6D: smoke screening ----------
    // The map is twice the size of the Godot exercise field, so the throw reaches farther here; the
    // coverage radius and duration stay exactly on the 6D contract (15 m / 10 s).
    public const float SmokeThrowRange = 40f;

    public int SmokeScreenCount => SmokeSystem.ActiveCount();
    public float SmokeNearestExpiry => SmokeSystem.ActiveCount() > 0 ? SmokeSystem.MinRemaining() : 0f;

    public bool ThrowSmokeAtMousePoint()
    {
        if (!Commander || !Commander.view || UnityEngine.InputSystem.Mouse.current == null) return false;
        Ray ray = Commander.view.ScreenPointToRay(UnityEngine.InputSystem.Mouse.current.position.ReadValue());
        if (!new Plane(Vector3.up, Vector3.zero).Raycast(ray, out float enter))
        {
            SmokeNotice("Point the camera at the ground, then press G");
            return false;
        }
        Vector3 point = ray.GetPoint(enter);
        point.x = Mathf.Clamp(point.x, -170f, 170f);
        point.z = Mathf.Clamp(point.z, -170f, 170f);
        return ThrowSmokeAt(point);
    }

    // One-click entry for J: throws between the throwing tank and the nearest live enemy, always in range.
    public void TriggerSmokeDemo()
    {
        if (!GameplayEnabled || !Commander || Commander.tanks.Count == 0) return;
        TankController thrower = Commander.selectedTanks.Count > 0 && Commander.selectedTanks[0] && !Commander.selectedTanks[0].Destroyed
            ? Commander.selectedTanks[0]
            : Commander.tanks.Find(t => t && !t.Destroyed);
        if (!thrower) { SmokeNotice("No living tank to throw from"); return; }

        EnemyTank nearest = null; float best = float.MaxValue;
        if (Commander.Enemies != null)
        {
            foreach (var e in Commander.Enemies)
            {
                if (!e || e.Destroyed || !e.gameObject.activeInHierarchy) continue;
                float d = Vector3.Distance(thrower.transform.position, e.transform.position);
                if (d < best) { best = d; nearest = e; }
            }
        }
        Vector3 target = nearest
            ? (thrower.transform.position + nearest.transform.position) * 0.5f
            : thrower.transform.position + thrower.transform.right * (SmokeThrowRange * 0.6f);
        ThrowSmokeAt(target, thrower);
    }

    public bool ThrowSmokeAt(Vector3 groundPoint) => ThrowSmokeAt(groundPoint, null);

    // preferred lets the one-click demo keep the thrower it already picked when nothing is selected.
    public bool ThrowSmokeAt(Vector3 groundPoint, TankController preferred)
    {
        if (!Commander || Commander.tanks == null) return false;
        if (IsTerminal)
        {
            SmokeNotice("Mission already decided — restart (Backspace) to throw smoke");
            return false;
        }
        TankController thrower = preferred && !preferred.Destroyed && preferred.gameObject.activeInHierarchy ? preferred : null;
        float nearest = float.MaxValue;
        foreach (var t in Commander.selectedTanks)
        {
            if (!t || t.Destroyed || !t.gameObject.activeInHierarchy) continue;
            float d = Vector3.Distance(t.transform.position, groundPoint);
            if (d < nearest) { nearest = d; thrower = t; }
        }
        if (!thrower)
        {
            SmokeNotice(Commander.selectedTanks.Count == 0
                ? "Select a tank first, then press G at the mouse point"
                : "No living selected tank to throw smoke");
            return false;
        }
        Vector3 origin = thrower.transform.position;
        Vector3 offset = new Vector3(groundPoint.x - origin.x, 0f, groundPoint.z - origin.z);
        Vector3 landing = groundPoint;
        bool pulledIn = offset.magnitude > SmokeThrowRange;
        if (pulledIn) landing = origin + offset.normalized * SmokeThrowRange;
        if (thrower.reloadRemaining > 0f)
        {
            SmokeNotice($"{thrower.name} cannot throw yet — gun still loading ({thrower.reloadRemaining:F1}s)");
            return false;
        }
        var grenade = thrower.ThrowSmoke(landing, SmokeSystem.Radius, SmokeSystem.Duration);
        if (!grenade) return false;
        SmokeNotice($"{thrower.name} throws smoke toward {new Vector3(landing.x, 0f, landing.z)}" +
            (pulledIn ? $" (throw range is {SmokeThrowRange:F0} m, so it stopped on the ring edge)" : ""));
        return true;
    }

    void SmokeNotice(string message)
    {
        WaveNotice = message;
        Reason = message;
        if (Commander) Commander.ShowFeedback(message, 2.5f);
        Debug.Log($"[STAGE6D] {message}");
    }

    // ---------- Stage 6E: remote artillery support ----------
    // Contract mirrors Godot bf3329a: warn 3s → 3 HE shells, radius 12, max dmg 50, cooldown 6s.
    // Locked unless Forward Radar is FRIENDLY-owned. R calls at mouse ground point; T preps retreat.

    public int ArtilleryPendingCount => ArtillerySystem.PendingCount();
    public int ArtilleryWarningCount => ArtillerySystem.ActiveWarningCount();
    public float ArtilleryCooldown => ArtillerySystem.CooldownRemaining;

    public bool CallArtilleryAtMousePoint()
    {
        if (!Commander || !Commander.view || UnityEngine.InputSystem.Mouse.current == null) return false;
        Ray ray = Commander.view.ScreenPointToRay(UnityEngine.InputSystem.Mouse.current.position.ReadValue());
        if (!new Plane(Vector3.up, Vector3.zero).Raycast(ray, out float enter))
        {
            ArtilleryNotice("Point the camera at the ground, then press R");
            return false;
        }
        Vector3 point = ray.GetPoint(enter);
        point.x = Mathf.Clamp(point.x, -170f, 170f);
        point.z = Mathf.Clamp(point.z, -170f, 170f);
        return CallArtilleryAt(point);
    }

    // One-click entry for J: drops a strike midway between lead tank and nearest live enemy (or ahead of lead).
    public void TriggerArtilleryDemo()
    {
        if (!GameplayEnabled || !Commander || Commander.tanks.Count == 0) return;
        TankController lead = Commander.selectedTanks.Count > 0 && Commander.selectedTanks[0] && !Commander.selectedTanks[0].Destroyed
            ? Commander.selectedTanks[0]
            : null;
        if (!lead)
        {
            foreach (var t in Commander.tanks) if (t && !t.Destroyed) { lead = t; break; }
        }
        if (!lead) { ArtilleryNotice("No living tank for artillery demo"); return; }

        Vector3 target;
        EnemyTank nearest = null;
        float best = float.MaxValue;
        if (Commander.Enemies != null)
        {
            foreach (var e in Commander.Enemies)
            {
                if (!e || e.Destroyed) continue;
                float d = Vector3.Distance(lead.transform.position, e.transform.position);
                if (d < best) { best = d; nearest = e; }
            }
        }
        if (nearest)
            target = Vector3.Lerp(lead.transform.position, nearest.transform.position, 0.55f);
        else
            target = lead.transform.position + lead.transform.forward * 24f;
        target.y = 0f;
        CallArtilleryAt(target);
    }

    public bool CallArtilleryAt(Vector3 groundPoint)
    {
        if (!GameplayEnabled)
        {
            ArtilleryNotice("Mission already decided — restart (Backspace) to call artillery");
            return false;
        }
        if (radarData == null || radarData.ownerTeam != "FRIENDLY")
        {
            WaveNotice = "Artillery LOCKED — capture Forward Radar first";
            ArtilleryNotice("Artillery locked: capture the Forward Radar station first");
            return false;
        }
        if (!ArtillerySystem.IsReady)
        {
            WaveNotice = $"Artillery reloading ({ArtillerySystem.CooldownRemaining:F1}s)";
            ArtilleryNotice($"Artillery reloading ({ArtillerySystem.CooldownRemaining:F1}s)");
            return false;
        }
        ArtillerySystem.CameraHost = Commander;
        var strike = ArtillerySystem.CallStrike(groundPoint);
        WaveNotice = $"Artillery inbound at ({groundPoint.x:F0}, {groundPoint.z:F0}) — impact in 3s";
        ArtilleryNotice($"Artillery inbound — red warning {ArtillerySystem.WarningSeconds:F0}s then {ArtillerySystem.ShellCount} HE");
        return strike != null;
    }

    void ArtilleryNotice(string message)
    {
        WaveNotice = message;
        if (Commander) Commander.ShowFeedback(message, 2.8f);
        Debug.Log("[ARTILLERY] " + message);
    }

    void UpdateReinforcements()
    {
        if (!ReinforcementsEnabled) return;
        float friendlyDue = FriendlyWaves == 0 ? 18f : radarBoostActive ? 38f : 48f;
        float hostileDue = HostileWaves == 0 ? 28f : outpostData.ownerTeam == "HOSTILE" ? 55f : 65f;
        if (FriendlyWaves < 2 && Elapsed >= friendlyDue)
        {
            Commander.SpawnReinforcement(true, ++FriendlyWaves);
            WaveNotice = $"Friendly wave {FriendlyWaves}/2 arrived";
            Debug.Log($"[STAGE6B] {Elapsed:F2}s {WaveNotice}");
        }
        if (HostileWaves < 2 && Elapsed >= hostileDue)
        {
            Commander.SpawnReinforcement(false, ++HostileWaves);
            WaveNotice = $"Enemy wave {HostileWaves}/2 arrived";
            Debug.Log($"[STAGE6B] {Elapsed:F2}s {WaveNotice}");
        }
    }

    public void RetreatSelected()
    {
        if (!GameplayEnabled || IsTerminal) return;
        int accepted = 0;
        foreach (var unit in Commander.selectedTanks)
            if (unit && unit.CommandRetreat(new Vector3(-18f + accepted * 18f, unit.transform.position.y, -32f))) accepted++;
        WaveNotice = accepted > 0 ? $"{accepted} wounded tank(s) retreating" : "Select a living tank below 25% HP for retreat";
    }

    GUIStyle titleStyle, textStyle;

    public void Initialize(RtsCommander commander)
    {
        Commander = commander; Active = this;
        Commander.PrepareReinforcements();
        radarData = CreatePointMarker("ForwardRadar", "FORWARD RADAR", RadarPoint, RadarRadius, RadarCaptureSeconds);
        outpostData = CreatePointMarker("NorthOutpost", "SUPPLY OUTPOST", OutpostPoint, OutpostRadius, OutpostCaptureSeconds);
        Restart();
    }

    PointData CreatePointMarker(string nodeName, string title, Vector3 pos, float r, float capSeconds)
    {
        var pd = new PointData { id = nodeName, displayName = title, position = pos, radius = r, captureSeconds = capSeconds };
        pd.marker = new GameObject(nodeName);
        pd.marker.transform.SetParent(transform, false);
        pd.marker.transform.position = pos;

        pd.ring = TankController.MakeRing(pd.marker.transform, "CaptureRadius", r, Color.red);
        pd.ring.enabled = true; pd.ring.widthMultiplier = 0.4f;

        var pole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        pole.name = "Flagpole"; pole.transform.SetParent(pd.marker.transform, false);
        pole.transform.localPosition = new Vector3(0f, 6f, 0f);
        pole.transform.localScale = new Vector3(0.35f, 6f, 0.35f);
        CombatFx.Kill(pole.GetComponent<Collider>());
        pole.GetComponent<Renderer>().sharedMaterial = CombatFx.Unlit(new Color(0.6f, 0.63f, 0.65f));

        var cloth = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cloth.name = "Flag"; cloth.transform.SetParent(pd.marker.transform, false);
        cloth.transform.localPosition = new Vector3(2.5f, 10f, 0f);
        cloth.transform.localScale = new Vector3(5f, 2.5f, 0.2f);
        CombatFx.Kill(cloth.GetComponent<Collider>());
        pd.flag = cloth.GetComponent<Renderer>(); pd.flag.sharedMaterial = CombatFx.Unlit(Color.red);

        var label = new GameObject("Label"); label.transform.SetParent(pd.marker.transform, false);
        label.transform.localPosition = new Vector3(0f, 18f, 0f);
        pd.caption = label.AddComponent<TextMesh>(); pd.caption.fontSize = 64; pd.caption.characterSize = 0.14f;
        pd.caption.anchor = TextAnchor.MiddleCenter; pd.caption.alignment = TextAlignment.Center;

        return pd;
    }

    public void SetGameplayEnabled(bool value)
    {
        GameplayEnabled = value;
        if (radarData != null && radarData.marker) radarData.marker.SetActive(value);
        if (outpostData != null && outpostData.marker) outpostData.marker.SetActive(value);
        if (Commander != null && Commander.Targets != null)
        {
            foreach (var t in Commander.Targets) if (t) t.gameObject.SetActive(!value);
        }
        if (Commander != null && Commander.Enemies != null)
        {
            foreach (var e in Commander.Enemies) if (e && e.Brain) e.Brain.huntEnabled = value;
        }
        ApplyDifficultySettings();
    }

    public void Restart()
    {
        if (Commander) Commander.ClearReinforcements();
        if (Commander && Commander.navSystem) Commander.navSystem.ResetCoverCounters();
        SmokeSystem.ClearAll();
        ArtillerySystem.ClearAll();
        CoverDemoStep = 0;
        FriendlyWaves = HostileWaves = 0;
        WaveNotice = "Reinforcements inbound";
        State = Phase.Active;
        Elapsed = 0f;
        friendlyTickets = maxFriendlyTickets;
        hostileTickets = maxHostileTickets;
        radarBoostActive = false;
        Reason = "Secure NORTH OUTPOST and bleed enemy tickets; capture RADAR for +30% range";

        ResetPoint(radarData);
        ResetPoint(outpostData);

        if (GameplayEnabled && Commander != null)
        {
            if (Commander.tanks != null)
            {
                foreach (var t in Commander.tanks)
                {
                    if (t)
                    {
                        t.gameObject.SetActive(true);
                        t.enabled = true;
                        t.SetRadarBoost(false);
                    }
                }
            }
            if (Commander.Enemies != null)
            {
                foreach (var e in Commander.Enemies)
                {
                    if (e)
                    {
                        e.gameObject.SetActive(true);
                        if (e.Brain) e.Brain.enabled = true;
                    }
                }
            }
        }
        SetGameplayEnabled(GameplayEnabled);
        Refresh();
    }

    void ResetPoint(PointData pt)
    {
        if (pt == null) return;
        pt.ownerTeam = "NEUTRAL";
        pt.state = Phase.Active;
        pt.progress = 0f;
        UpdatePointVisuals(pt);
    }

    void LateUpdate()
    {
        if (SimulationEnabled) Step(Time.deltaTime);
        else ArtillerySystem.Tick(Time.deltaTime);
        UpdateLoSVisuals();
    }

    void UpdateLoSVisuals()
    {
        foreach (var lr in losLines) if (lr) lr.enabled = false;
        if (!GameplayEnabled || !Commander || Commander.tanks == null) return;
        int idx = 0;
        foreach (var t in Commander.tanks)
        {
            if (!t || t.Destroyed || !t.gameObject.activeInHierarchy) continue;
            if (t.AttackTarget && !t.AttackTarget.Destroyed && !t.IsSightBlocked(t.AttackTarget))
            {
                DrawLoSLine(idx++, t.MuzzlePosition(), t.AttackTarget.AimPoint, new Color(0.2f, 1f, 0.45f, 0.9f));
            }
            else if (t.OccludedEnemyCount > 0 && !string.IsNullOrEmpty(t.LastBlockingCover))
            {
                DrawLoSLine(idx++, t.MuzzlePosition(), t.LastBlockingPoint, new Color(1f, 0.72f, 0.15f, 0.9f));
            }
            else if (t.SmokeScreenedEnemyCount > 0 && !string.IsNullOrEmpty(t.LastBlockingSmoke))
            {
                // A screen is drawn as a cool line into the cloud, never as an amber "blocked by rock" line.
                DrawLoSLine(idx++, t.MuzzlePosition(), t.LastBlockingSmokePoint, new Color(0.55f, 0.68f, 0.9f, 0.9f));
            }
        }
    }

    void DrawLoSLine(int index, Vector3 from, Vector3 to, Color color)
    {
        while (losLines.Count <= index)
        {
            var go = new GameObject($"LoSRay_{losLines.Count}");
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.widthMultiplier = 0.28f;
            lr.positionCount = 2;
            var shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (!shader) shader = Shader.Find("Sprites/Default");
            lr.material = new Material(shader);
            lr.enabled = false;
            losLines.Add(lr);
        }
        var line = losLines[index];
        line.material.color = color;
        line.startColor = line.endColor = color;
        line.SetPosition(0, from);
        line.SetPosition(1, to);
        line.enabled = true;
    }

    public bool ContainsPoint(PointData pt, Vector3 point)
    {
        if (pt == null) return false;
        return Vector2.Distance(new Vector2(point.x, point.z), new Vector2(pt.position.x, pt.position.z)) <= pt.radius;
    }

    public bool Contains(Vector3 point) => ContainsPoint(outpostData, point);

    public void Step(float dt)
    {
        if (!GameplayEnabled || !Commander || IsTerminal) return;
        Elapsed += dt;
        ArtillerySystem.Tick(dt);

        int alive = 0;
        if (Commander.tanks != null)
        {
            foreach (var t in Commander.tanks)
            {
                if (t && t.gameObject.activeInHierarchy && !t.Destroyed) alive++;
            }
        }
        if (alive == 0)
        {
            Finish(Phase.Defeat, "All friendly tanks lost");
            return;
        }

        // 1. Update point logic for both points
        UpdatePointLogic(radarData, dt);
        UpdatePointLogic(outpostData, dt);

        // 2. Radar boost update
        bool friendlyHasRadar = (radarData != null && radarData.ownerTeam == "FRIENDLY");
        if (friendlyHasRadar != radarBoostActive)
        {
            radarBoostActive = friendlyHasRadar;
            if (Commander.tanks != null)
            {
                foreach (var t in Commander.tanks)
                {
                    if (t && t.gameObject.activeInHierarchy && !t.Destroyed)
                        t.SetRadarBoost(radarBoostActive);
                }
            }
        }

        // 3. Ticket tug-of-war logic (Core Supply Outpost)
        if (outpostData != null)
        {
            if (outpostData.ownerTeam == "FRIENDLY" && outpostData.state != Phase.Contested)
            {
                hostileTickets = Mathf.Max(0f, hostileTickets - ticketBleedRate * dt);
            }
            else if (outpostData.ownerTeam == "HOSTILE" && outpostData.state != Phase.Contested)
            {
                friendlyTickets = Mathf.Max(0f, friendlyTickets - (ticketBleedRate * 0.5f) * dt);
            }
        }

        // 4. Terminal checks
        UpdateReinforcements();
        if (hostileTickets <= 0f)
        {
            Finish(Phase.Victory, "ENEMY TICKETS DEPLETED: Core Supply Secured!");
            return;
        }
        if (friendlyTickets <= 0f)
        {
            Finish(Phase.Defeat, "FRIENDLY TICKETS DEPLETED: Mission Lost!");
            return;
        }

        // Backup win condition: all enemies destroyed and outpost secured
        int livingEnemies = 0;
        if (Commander.Enemies != null)
        {
            foreach (var e in Commander.Enemies)
            {
                if (e && e.gameObject.activeInHierarchy && !e.Destroyed) livingEnemies++;
            }
        }
        if (livingEnemies == 0 && outpostData != null && outpostData.ownerTeam == "FRIENDLY")
        {
            Finish(Phase.Victory, "All hostile tanks eliminated & Outpost secured");
            return;
        }

        // Update overall mission state mirror
        if (outpostData != null && outpostData.state == Phase.Contested)
            State = Phase.Contested;
        else if ((outpostData != null && outpostData.state == Phase.Capturing) || (radarData != null && radarData.state == Phase.Capturing))
            State = Phase.Capturing;
        else
            State = Phase.Active;

        if (outpostData != null && outpostData.state == Phase.Contested)
            Reason = "SUPPLY OUTPOST CONTESTED: Clear enemy presence from circle!";
        else if (outpostData != null && outpostData.ownerTeam == "FRIENDLY")
            Reason = $"Holding OUTPOST: Enemy bleeding {(int)ticketBleedRate} tickets/s";
        else if (radarBoostActive)
            Reason = "RADAR BOOST ACTIVE (+30% Range): Advance to North Outpost";
        else
            Reason = "Advance through WEST PASS (Radar) or EAST HIGHWAY";

        Refresh();
    }

    void UpdatePointLogic(PointData pt, float dt)
    {
        if (pt == null || Commander == null) return;
        int friendly = 0, hostile = 0;
        if (Commander.tanks != null)
        {
            foreach (var t in Commander.tanks)
            {
                if (t && t.gameObject.activeInHierarchy && !t.Destroyed && ContainsPoint(pt, t.transform.position))
                    friendly++;
            }
        }
        if (Commander.Enemies != null)
        {
            foreach (var e in Commander.Enemies)
            {
                if (e && e.gameObject.activeInHierarchy && !e.Destroyed && ContainsPoint(pt, e.transform.position))
                    hostile++;
            }
        }

        if (friendly > 0 && hostile > 0)
        {
            pt.state = Phase.Contested;
        }
        else if (friendly > 0 && hostile == 0)
        {
            if (pt.ownerTeam == "FRIENDLY")
            {
                pt.progress = pt.captureSeconds;
                pt.state = Phase.Victory;
            }
            else if (pt.ownerTeam == "NEUTRAL")
            {
                pt.state = Phase.Capturing;
                pt.progress = Mathf.Min(pt.captureSeconds, pt.progress + dt);
                if (pt.progress >= pt.captureSeconds)
                {
                    pt.ownerTeam = "FRIENDLY";
                    pt.state = Phase.Victory;
                    Debug.Log($"[MISSION] {pt.displayName} captured by FRIENDLY");
                }
            }
            else if (pt.ownerTeam == "HOSTILE")
            {
                pt.state = Phase.Active;
                pt.progress = Mathf.Max(0f, pt.progress - dt * 1.5f);
                if (pt.progress <= 0f)
                {
                    pt.ownerTeam = "NEUTRAL";
                    pt.state = Phase.Active;
                }
            }
        }
        else if (hostile > 0 && friendly == 0)
        {
            if (pt.ownerTeam == "HOSTILE")
            {
                pt.progress = pt.captureSeconds;
                pt.state = Phase.Defeat;
            }
            else if (pt.ownerTeam == "NEUTRAL")
            {
                pt.state = Phase.Capturing;
                pt.progress = Mathf.Min(pt.captureSeconds, pt.progress + dt);
                if (pt.progress >= pt.captureSeconds)
                {
                    pt.ownerTeam = "HOSTILE";
                    pt.state = Phase.Defeat;
                    Debug.Log($"[MISSION] {pt.displayName} captured by HOSTILE");
                }
            }
            else if (pt.ownerTeam == "FRIENDLY")
            {
                pt.state = Phase.Active;
                pt.progress = Mathf.Max(0f, pt.progress - dt * 1.5f);
                if (pt.progress <= 0f)
                {
                    pt.ownerTeam = "NEUTRAL";
                    pt.state = Phase.Active;
                }
            }
        }
        else
        {
            if (pt.ownerTeam == "NEUTRAL")
            {
                pt.state = Phase.Active;
                pt.progress = Mathf.Max(0f, pt.progress - dt * 0.75f);
            }
            else
            {
                pt.progress = pt.captureSeconds;
                pt.state = (pt.ownerTeam == "FRIENDLY") ? Phase.Victory : Phase.Defeat;
            }
        }

        UpdatePointVisuals(pt);
    }

    void UpdatePointVisuals(PointData pt)
    {
        if (pt == null) return;
        Color color = Color.red;
        if (pt.ownerTeam == "FRIENDLY") color = Color.green;
        else if (pt.ownerTeam == "HOSTILE") color = new Color(0.9f, 0.2f, 0.2f);
        else if (pt.state == Phase.Contested) color = new Color(1f, 0.75f, 0.15f);
        else if (pt.state == Phase.Capturing) color = new Color(1f, 0.65f, 0.2f);

        if (pt.ring) { pt.ring.startColor = pt.ring.endColor = color; if (pt.ring.material) pt.ring.material.color = color; }
        if (pt.flag) pt.flag.sharedMaterial.color = color;
        if (pt.caption)
        {
            string teamPrefix = pt.ownerTeam != "NEUTRAL" ? $"[{pt.ownerTeam}] " : "";
            pt.caption.text = $"{teamPrefix}{pt.displayName} - {pt.state.ToString().ToUpper()}\n{pt.progress / pt.captureSeconds:P0}";
            pt.caption.color = Color.white;
            if (Commander && Commander.view) pt.caption.transform.rotation = Commander.view.transform.rotation;
        }
    }

    void Finish(Phase phase, string reason)
    {
        State = phase; Reason = reason;
        if (Commander != null)
        {
            if (Commander.tanks != null)
            {
                foreach (var t in Commander.tanks) if (t) { t.CommandStop(); t.enabled = false; }
            }
            if (Commander.Enemies != null)
            {
                foreach (var e in Commander.Enemies) if (e && e.Brain) e.Brain.enabled = false;
            }
        }
        foreach (var shell in Object.FindObjectsByType<Shell>(FindObjectsSortMode.None)) shell.enabled = false;
        Debug.Log($"[MISSION] {State} elapsed={Elapsed:F2} friendly_tix={friendlyTickets:F1} hostile_tix={hostileTickets:F1}");
    }

    void Refresh()
    {
        UpdatePointVisuals(radarData);
        UpdatePointVisuals(outpostData);
    }

    public bool IsOverHud(Vector2 screenPoint)
    {
        float scale = Mathf.Max(1f, Screen.height / 900f);
        Vector2 p = new Vector2(screenPoint.x / scale, (Screen.height - screenPoint.y) / scale);
        return new Rect(10, Screen.height / scale - HudHeight - 12f, Screen.width / scale - 20f, HudHeight).Contains(p) ||
            new Rect(10, 40, 600, 32).Contains(p) || (Commander != null && Commander.ShowAiDetails && new Rect(10, 50, 1250, 300).Contains(p));
    }

    void OnGUI()
    {
        if (!GameplayEnabled || !Commander) return;
        Matrix4x4 oldMatrix = GUI.matrix; Color oldColor = GUI.color;
        float scale = Mathf.Max(1f, Screen.height / 900f);
        GUI.matrix = Matrix4x4.Scale(Vector3.one * scale);
        float width = Screen.width / scale, height = Screen.height / scale;
        if (titleStyle == null)
        {
            titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 19, fontStyle = FontStyle.Bold, normal = { textColor = Color.white } };
            textStyle = new GUIStyle(GUI.skin.label) { fontSize = 16, normal = { textColor = Color.white }, wordWrap = true };
        }

        GUI.color = Color.green;
        string banner = "RTS Stage 6E: Remote Artillery / 2026-10-25";
        if (radarBoostActive) banner += "  [RADAR BOOST ON: +30% RANGE]";
        GUI.Label(new Rect(10, 10, width - 20, 26), banner, titleStyle);

        GUI.color = Color.white;
        if (GUI.Button(new Rect(10, 40, 190, 32), "Restart (Backspace)")) Commander.ResetRange();
        if (GUI.Button(new Rect(210, 40, 190, 32), "6C Cover Demo (C)")) TriggerCoverDemo();
        if (GUI.Button(new Rect(410, 40, 190, 32), "6D Smoke Demo (G)")) TriggerSmokeDemo();
        if (GUI.Button(new Rect(610, 40, 200, 32), "6E Artillery (R)")) TriggerArtilleryDemo();

        float panelHeight = HudHeight;
        Rect panel = new Rect(10, height - panelHeight - 12, width - 20, panelHeight);
        RtsCommander.DrawScreenRect(panel, new Color(0.02f, 0.03f, 0.045f, 0.92f));

        string title = IsTerminal ? State.ToString().ToUpper() : "STAGE 6E: REMOTE ARTILLERY + SMOKE + COVER (FOOLPROOF MODE)";
        GUI.Label(new Rect(22, panel.y + 8, panel.width - 24, 26), $"{title} | {(int)Elapsed / 60:00}:{(int)Elapsed % 60:00}", titleStyle);
        GUI.Label(new Rect(22, panel.y + 34, panel.width - 24, 24), Reason, textStyle);
        GUI.Label(new Rect(22, panel.y + 58, panel.width - 24, 22), "LMB: select | Shift+RMB: attack-move | R: call artillery (needs radar) | G: smoke | C: cover demo | T+H: retreat | F1: details | Backspace: restart", textStyle);

        int coverCount = Commander.navSystem ? Commander.navSystem.GetTacticalCovers().Count : 0;
        int blockedShells = Commander.navSystem ? Commander.navSystem.GetTotalShellsBlocked() : 0;
        int alertUnits = 0, occludedUnits = 0, smokeUnits = 0;
        if (Commander.tanks != null)
        {
            foreach (var t in Commander.tanks)
            {
                if (!t || t.Destroyed || !t.gameObject.activeInHierarchy) continue;
                if (t.RadarAlert) alertUnits++;
                if (t.OccludedEnemyCount > 0) occludedUnits += t.OccludedEnemyCount;
                if (t.SmokeScreenedEnemyCount > 0) smokeUnits += t.SmokeScreenedEnemyCount;
            }
        }
        // A screen keeps the radar quiet on purpose: nothing about smoke raises an alert.
        string radarStr = alertUnits > 0 ? $"ALERT ({alertUnits} locked)" : (occludedUnits > 0 ? $"OCCLUDED BY COVER ({occludedUnits})" : "CLEAR");
        string smokeStr = SmokeScreenCount > 0 ? $"SMOKE: {SmokeScreenCount} (next in {SmokeNearestExpiry:F1}s, {smokeUnits} screened)" : "SMOKE: 0";
        string artyStr;
        if (radarData == null || radarData.ownerTeam != "FRIENDLY") artyStr = "ARTY: LOCKED (need radar)";
        else if (ArtilleryWarningCount > 0) artyStr = $"ARTY: WARNING x{ArtilleryWarningCount}";
        else if (!ArtillerySystem.IsReady) artyStr = $"ARTY: CD {ArtilleryCooldown:F1}s";
        else artyStr = "ARTY: READY (R)";

        float colW = (panel.width - 48f) * 0.5f;
        GUI.Label(new Rect(22, panel.y + 172, panel.width - 24, 22), $"Covers: {coverCount} | Shells Blocked: {blockedShells} | Radar: {radarStr} | {smokeStr} | {artyStr} | Waves F {FriendlyWaves}/2 E {HostileWaves}/2", textStyle);
        GUI.Label(new Rect(22, panel.y + 196, panel.width - 24, 24), WaveNotice, textStyle);

        // Row 1: Tickets (Friendly & Hostile)
        GUI.color = new Color(0.25f, 0.95f, 0.4f);
        GUI.Label(new Rect(22, panel.y + 82, colW, 20), $"Friendly Tickets: {(int)friendlyTickets} / {(int)maxFriendlyTickets}", textStyle);
        GUI.color = new Color(1.0f, 0.35f, 0.25f);
        GUI.Label(new Rect(22 + colW + 16, panel.y + 82, colW, 20), $"Hostile Tickets: {(int)hostileTickets} / {(int)maxHostileTickets}", textStyle);
        GUI.color = Color.white;

        Rect fTicketBar = new Rect(22, panel.y + 104, colW, 14);
        RtsCommander.DrawScreenRect(fTicketBar, new Color(0.2f, 0.23f, 0.25f));
        RtsCommander.DrawScreenRect(new Rect(fTicketBar.x, fTicketBar.y, fTicketBar.width * Mathf.Clamp01(friendlyTickets / maxFriendlyTickets), fTicketBar.height), new Color(0.2f, 0.85f, 0.35f));

        Rect hTicketBar = new Rect(22 + colW + 16, panel.y + 104, colW, 14);
        RtsCommander.DrawScreenRect(hTicketBar, new Color(0.2f, 0.23f, 0.25f));
        RtsCommander.DrawScreenRect(new Rect(hTicketBar.x, hTicketBar.y, hTicketBar.width * Mathf.Clamp01(hostileTickets / maxHostileTickets), hTicketBar.height), new Color(0.9f, 0.25f, 0.2f));

        // Row 2: Capture Points (Radar & Outpost)
        if (radarData != null && outpostData != null)
        {
            string rState = radarData.ownerTeam != "NEUTRAL" ? $"[{radarData.ownerTeam}]" : radarData.state.ToString();
            string oState = outpostData.ownerTeam != "NEUTRAL" ? $"[{outpostData.ownerTeam}]" : outpostData.state.ToString();
            GUI.Label(new Rect(22, panel.y + 124, colW, 20), $"Forward Radar (+30% Rng): {rState} ({radarData.progress / radarData.captureSeconds:P0})", textStyle);
            GUI.Label(new Rect(22 + colW + 16, panel.y + 124, colW, 20), $"Core Supply Outpost (Bleed): {oState} ({outpostData.progress / outpostData.captureSeconds:P0})", textStyle);

            Rect rBar = new Rect(22, panel.y + 146, colW, 14);
            RtsCommander.DrawScreenRect(rBar, new Color(0.2f, 0.23f, 0.25f));
            RtsCommander.DrawScreenRect(new Rect(rBar.x, rBar.y, rBar.width * Mathf.Clamp01(radarData.progress / radarData.captureSeconds), rBar.height), new Color(0.2f, 0.8f, 0.95f));

            Rect oBar = new Rect(22 + colW + 16, panel.y + 146, colW, 14);
            RtsCommander.DrawScreenRect(oBar, new Color(0.2f, 0.23f, 0.25f));
            RtsCommander.DrawScreenRect(new Rect(oBar.x, oBar.y, oBar.width * Mathf.Clamp01(outpostData.progress / outpostData.captureSeconds), oBar.height), new Color(1f, 0.65f, 0.2f));
        }

        GUI.matrix = oldMatrix; GUI.color = oldColor;
    }

    void OnDestroy() { if (Active == this) Active = null; }
}



