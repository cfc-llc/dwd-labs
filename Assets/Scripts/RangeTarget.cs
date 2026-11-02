using UnityEngine;

public class RangeTarget : Shootable
{
    bool destroyed;
    public override bool Destroyed => destroyed;
    public override string DisplayName => $"Target {number}";
    public int number;
    Material material;
    TextMesh caption;

    void Awake()
    {
        var shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (!shader) shader = Shader.Find("Sprites/Default");
        material = new Material(shader);
        GetComponent<Renderer>().material = material;
        var label = new GameObject("TargetLabel");
        label.transform.SetParent(transform, false);
        label.transform.localPosition = Vector3.up * 0.9f;
        caption = label.AddComponent<TextMesh>();
        caption.anchor = TextAnchor.LowerCenter;
        caption.alignment = TextAlignment.Center;
        caption.fontSize = 64;
        caption.characterSize = 0.12f;
    }

    public void ResetTarget()
    {
        destroyed = false;
        material.color = new Color(0.9f, 0.12f, 0.08f);
        caption.text = $"TARGET {number}";
    }

    public override void ReceiveHit(float damage, Transform source) => ReceiveHit();

    public void ReceiveHit()
    {
        if (destroyed) return;
        destroyed = true;
        material.color = new Color(0.1f, 0.85f, 0.25f);
        caption.text = $"TARGET {number} - HIT";
        Debug.Log($"[RANGE] HIT target={number}");
    }

    void LateUpdate()
    {
        if (Camera.main) caption.transform.rotation = Camera.main.transform.rotation;
    }

    void OnDestroy() { if (material) Destroy(material); }
}
