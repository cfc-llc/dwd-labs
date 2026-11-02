using UnityEngine;

// Stage 4B: enemy tank built from an external / AI-generated model (does not move or fire — enemy behaviour is stage 5).
// Same approach as Godot enemy_tank.gd: instantiate the model at runtime, fit it to a target length, put it on the ground,
// build a box collider from the merged mesh bounds, find the "turret" node for an idle scan,
// tone down over-metallic AI textures / tint the paint, and turn into a wreck that keeps blocking the road.
public class EnemyTank : Shootable
{
    [Header("Model")]
    public GameObject modelPrefab;
    public float fitLength = 10f;         // longest horizontal side of the model after scaling (m)
    public float modelYawDeg = 0f;        // model's own facing correction
    public string turretNodeName = "turret";
    public float metallicScale = 1f;      // AI models often have metallic maps that reflect the sky as white
    public Color paintTint = Color.white; // multiplied onto the base colour; white = unchanged
    public string displayName = "Enemy";
    public int number = 1;

    [Header("Combat")]
    public float maxHealth = 100f;
    public float idleScanDeg = 25f;

    public float health;
    bool destroyed;
    public override bool Destroyed => destroyed;
    public override string DisplayName => displayName;
    public override Vector3 AimPoint => box ? transform.TransformPoint(box.center) : transform.position + Vector3.up * 1.5f;

    public Transform ModelRoot { get; private set; }
    public Transform Turret { get; private set; }
    public BoxCollider Box => box;
    public int HitsTaken { get; private set; }
    public bool Built => ModelRoot != null;
    public EnemyBrain Brain { get; private set; }
    public string NavigationObstacleName { get; set; }
    Vector3 weaponTipLocal, weaponForwardLocal = Vector3.back;
    public Vector3 WeaponMuzzle => Turret ? Turret.TransformPoint(weaponTipLocal) : AimPoint;
    public Vector3 WeaponForward => Turret ? Vector3.ProjectOnPlane(Turret.TransformDirection(weaponForwardLocal), Vector3.up).normalized : -transform.forward;
    // glTF handedness differs from Godot. Captured once while the model is in its known rest pose.
    public Vector3 HullForwardLocal { get; private set; } = Vector3.back;
    public Vector3 HullForward => Vector3.ProjectOnPlane(transform.TransformDirection(HullForwardLocal), Vector3.up).normalized;

    public void EnableAutonomy()
    {
        if (!Brain) Brain = gameObject.AddComponent<EnemyBrain>();
        Brain.Initialize();
        if (RtsNavSystem.Instance && !string.IsNullOrEmpty(NavigationObstacleName))
            RtsNavSystem.Instance.RemoveStaticObstacle(NavigationObstacleName);
    }

    BoxCollider box;
    Quaternion turretRest;
    float scanT;
    Vector3 initialPos;
    Quaternion initialRot;
    CombatFx.WreckState wreck;

    void Awake() { if (modelPrefab) Build(); }

    public void Build()
    {
        if (ModelRoot) return;
        initialPos = transform.position;
        initialRot = transform.rotation;
        scanT = Random.value * Mathf.PI * 2f;

        var root = new GameObject("Model").transform;
        root.SetParent(transform, false);
        ModelRoot = root;
        var inst = Instantiate(modelPrefab, root);
        inst.name = modelPrefab.name;
        inst.transform.localPosition = Vector3.zero;
        inst.transform.localRotation = Quaternion.Euler(0f, modelYawDeg, 0f);
        inst.transform.localScale = Vector3.one;

        // Fit: scale so the longest horizontal side == fitLength, then centre on x/z and put the bottom on the ground.
        Bounds b = LocalBounds();
        float longest = Mathf.Max(b.size.x, b.size.z);
        if (longest > 0.0001f && fitLength > 0f) inst.transform.localScale = Vector3.one * (fitLength / longest);
        b = LocalBounds();
        inst.transform.localPosition -= new Vector3(b.center.x, b.min.y, b.center.z);

        Turret = FindDeep(inst.transform, turretNodeName);
        if (Turret) turretRest = Turret.localRotation;
        if (Turret)
        {
            // The three imported models use different axes. Read the actual barrel extremity once.
            float farthest = 0f;
            Vector3 tip = Turret.position;
            foreach (var filter in Turret.GetComponentsInChildren<MeshFilter>())
            {
                if (!filter.sharedMesh) continue;
                foreach (Vector3 vertex in filter.sharedMesh.vertices)
                {
                    Vector3 world = filter.transform.TransformPoint(vertex);
                    float distance = Vector3.ProjectOnPlane(world - Turret.position, Vector3.up).sqrMagnitude;
                    if (distance > farthest) { farthest = distance; tip = world; }
                }
            }
            weaponTipLocal = Turret.InverseTransformPoint(tip);
            weaponForwardLocal = Turret.InverseTransformDirection(Vector3.ProjectOnPlane(tip - Turret.position, Vector3.up).normalized);
        }
        if (metallicScale != 1f || paintTint != Color.white) AdjustMaterials();
        HullForwardLocal = transform.InverseTransformDirection(WeaponForward);

        b = LocalBounds();
        box = gameObject.AddComponent<BoxCollider>();
        box.center = b.center;
        box.size = b.size;
        health = maxHealth;
        Debug.Log($"[ENEMY] built {displayName} size={b.size} turret={(Turret ? Turret.name : "none")} renderers={ModelRoot.GetComponentsInChildren<Renderer>().Length}");
    }

    // Merged renderer bounds in this object's local space (AI model sizes are not known in advance).
    Bounds LocalBounds()
    {
        bool first = true;
        Bounds acc = new Bounds(Vector3.zero, Vector3.zero);
        foreach (var mf in ModelRoot.GetComponentsInChildren<MeshFilter>())
        {
            if (!mf.sharedMesh) continue;
            var mb = mf.sharedMesh.bounds;
            Matrix4x4 m = transform.worldToLocalMatrix * mf.transform.localToWorldMatrix;
            for (int i = 0; i < 8; i++)
            {
                Vector3 c = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                Vector3 p = m.MultiplyPoint3x4(c);
                if (first) { acc = new Bounds(p, Vector3.zero); first = false; }
                else acc.Encapsulate(p);
            }
        }
        foreach (var smr in ModelRoot.GetComponentsInChildren<SkinnedMeshRenderer>())
        {
            var wb = smr.bounds;
            Vector3 p = transform.InverseTransformPoint(wb.center);
            if (first) { acc = new Bounds(p, wb.size); first = false; } else acc.Encapsulate(new Bounds(p, wb.size));
        }
        if (first) acc = new Bounds(new Vector3(0f, 1.25f, 0f), new Vector3(3.5f, 2.5f, 7f));
        return acc;
    }

    void AdjustMaterials()
    {
        foreach (var r in ModelRoot.GetComponentsInChildren<Renderer>())
        {
            var mats = r.materials;
            foreach (var m in mats)
            {
                foreach (var p in new[] { "metallicFactor", "_Metallic" })
                    if (m.HasProperty(p)) { m.SetFloat(p, m.GetFloat(p) * metallicScale); break; }
                foreach (var p in new[] { "baseColorFactor", "_BaseColor", "_Color" })
                    if (m.HasProperty(p)) { m.SetColor(p, m.GetColor(p) * paintTint); break; }
            }
            r.materials = mats;
        }
    }

    void Update()
    {
        if (destroyed || !Turret || (Brain && Brain.State != EnemyBrain.Mode.Guard)) return;
        if (Brain) return; // heading belongs to the combat brain in stage 5
        scanT += Time.deltaTime * 0.5f;
        Turret.localRotation = turretRest;
        Turret.Rotate(Vector3.up, idleScanDeg * Mathf.Sin(scanT), Space.World);
    }

    public override void ReceiveHit(float damage, Transform source)
    {
        if (destroyed) return;
        HitsTaken++;
        health = Mathf.Max(0f, health - damage);
        CombatFx.Flash(AimPoint + Vector3.up * 0.5f, false);
        Debug.Log($"[COMBAT] HIT {displayName} damage={damage:F0} hp={health:F0} from={(source ? source.name : "?")}");
        if (health <= 0f) BecomeWreck();
        else if (Brain) Brain.Alert(source);
    }

    void BecomeWreck()
    {
        destroyed = true;
        Debug.Log($"[COMBAT] DESTROYED {displayName}");
        wreck = CombatFx.MakeWreck(transform, ModelRoot, Turret, box ? box.size.y : 2.5f);
        if (Brain && RtsNavSystem.Instance && !string.IsNullOrEmpty(NavigationObstacleName))
            RtsNavSystem.Instance.AddStaticObstacle(NavigationObstacleName, FootprintXZ());
    }

    public void ResetEnemy()
    {
        destroyed = false;
        HitsTaken = 0;
        health = maxHealth;
        if (initialRot != default) transform.SetPositionAndRotation(initialPos, initialRot);
        CombatFx.ClearWreck(wreck, Turret);
        wreck = null;
        if (Turret) Turret.localRotation = turretRest;
        if (Brain)
        {
            Brain.Initialize(); // reset home to the restored spawn, including after explicit verification fixtures
            if (RtsNavSystem.Instance && !string.IsNullOrEmpty(NavigationObstacleName))
                RtsNavSystem.Instance.RemoveStaticObstacle(NavigationObstacleName);
        }
    }

    // Footprint on the ground (x/z) for the navigation grid; wrecks keep blocking.
    public Rect FootprintXZ()
    {
        if (!box) return new Rect(transform.position.x - 4f, transform.position.z - 4f, 8f, 8f);
        Bounds wb = box.bounds;
        return new Rect(wb.min.x, wb.min.z, wb.size.x, wb.size.z);
    }

    void OnGUI()
    {
        if (!box) return;
        Vector3 top = transform.position + Vector3.up * (box.size.y + 2.2f);
        bool compact = OutpostMission.Active && OutpostMission.Active.GameplayEnabled && !OutpostMission.Active.Commander.ShowAiDetails;
        string label = compact ? $"E{number}" : displayName;
        string cap = destroyed ? $"{label} - WRECK" : $"{label}  {health:F0}/{maxHealth:F0}" + (!compact && Brain ? $" [{Brain.State}]" : "");
        CombatFx.DrawBar(top, health / maxHealth, new Color(0.95f, 0.25f, 0.2f), cap,
            destroyed ? new Color(0.65f, 0.65f, 0.65f) : new Color(1f, 0.78f, 0.72f), !destroyed);
    }

    static Transform FindDeep(Transform t, string n)
    {
        if (string.Equals(t.name, n, System.StringComparison.OrdinalIgnoreCase)) return t;
        foreach (Transform c in t) { var f = FindDeep(c, n); if (f) return f; }
        return null;
    }
}
