using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using Dwd.SimCore;

public class Stage9ADebugOverlay : MonoBehaviour
{
    public Stage9ARtsBootstrap bootstrap;
    public Material unlitTemplateMaterial;
    public bool showOverlay = false;
    public bool showHud = true;

    GameObject overlayRoot;
    MeshFilter rawGridMeshFilter;
    MeshFilter inflatedGridMeshFilter;
    MeshFilter forestGridMeshFilter;
    MeshFilter flowMeshFilter;

    void Start()
    {
        if (!bootstrap) bootstrap = FindFirstObjectByType<Stage9ARtsBootstrap>();
    }

    void Update()
    {
        if (bootstrap == null || !bootstrap.IsInitialized || bootstrap.IsAutomatedMode) return;
        var kb = Keyboard.current;
        if (kb != null && (kb.f4Key.wasPressedThisFrame || kb.backquoteKey.wasPressedThisFrame))
        {
            showOverlay = !showOverlay;
            if (showOverlay) RebuildOverlayMeshes();
            else if (overlayRoot != null) overlayRoot.SetActive(false);
        }

        if (showOverlay && bootstrap.World != null && (bootstrap.World.CurrentTick % 10 == 0))
        {
            RebuildOverlayMeshes();
        }
    }

    void EnsureOverlayObjects()
    {
        if (overlayRoot != null)
        {
            overlayRoot.SetActive(true);
            return;
        }

        overlayRoot = new GameObject("Stage9A_DebugOverlayRoot");
        overlayRoot.transform.SetParent(transform, false);
        Material baseMat = unlitTemplateMaterial != null
            ? unlitTemplateMaterial
            : new Material(Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default"));

        var rawGo = new GameObject("BlockedRawGridMesh");
        rawGo.transform.SetParent(overlayRoot.transform, false);
        rawGridMeshFilter = rawGo.AddComponent<MeshFilter>();
        var rMr = rawGo.AddComponent<MeshRenderer>();
        rMr.sharedMaterial = new Material(baseMat) { color = new Color(1f, 0.18f, 0.12f, 0.72f) };
        rMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        var infGo = new GameObject("BlockedInflatedGridMesh");
        infGo.transform.SetParent(overlayRoot.transform, false);
        inflatedGridMeshFilter = infGo.AddComponent<MeshFilter>();
        var iMr = infGo.AddComponent<MeshRenderer>();
        iMr.sharedMaterial = new Material(baseMat) { color = new Color(1f, 0.68f, 0.12f, 0.48f) };
        iMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        var forestGo = new GameObject("ForestGridMesh");
        forestGo.transform.SetParent(overlayRoot.transform, false);
        forestGridMeshFilter = forestGo.AddComponent<MeshFilter>();
        var frMr = forestGo.AddComponent<MeshRenderer>();
        frMr.sharedMaterial = new Material(baseMat) { color = new Color(0.20f, 0.85f, 0.30f, 0.48f) };
        frMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        var flowGo = new GameObject("FlowFieldArrowsMesh");
        flowGo.transform.SetParent(overlayRoot.transform, false);
        flowMeshFilter = flowGo.AddComponent<MeshFilter>();
        var fMr = flowGo.AddComponent<MeshRenderer>();
        fMr.sharedMaterial = new Material(baseMat) { color = new Color(0.15f, 0.95f, 1f, 0.90f) };
        fMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    void RebuildOverlayMeshes()
    {
        if (bootstrap == null || bootstrap.MapGrid == null || bootstrap.World == null) return;
        EnsureOverlayObjects();

        SimMapGrid map = bootstrap.MapGrid;
        var rawVerts = new List<Vector3>(4096);
        var rawIndices = new List<int>(8192);
        var infVerts = new List<Vector3>(4096);
        var infIndices = new List<int>(8192);
        var forestVerts = new List<Vector3>(2048);
        var forestIndices = new List<int>(4096);

        float cs = Stage9ARtsBootstrap.ToFloat(map.CellSize);
        for (int cz = 0; cz < map.Height; cz += 2)
        {
            for (int cx = 0; cx < map.Width; cx += 2)
            {
                bool isRaw = map.IsRawStaticBlocked(cx, cz) || map.DynamicBlocked[map.CellIndex(cx, cz)] != 0;
                bool isInf = !isRaw && map.IsBlocked(cx, cz);
                bool isFor = !isRaw && !isInf && map.IsForest(cx, cz);
                if (!isRaw && !isInf && !isFor) continue;

                FixVec2 center = map.CellCenterWorld(cx, cz);
                float wx = Stage9ARtsBootstrap.ToFloat(center.X);
                float wz = Stage9ARtsBootstrap.ToFloat(center.Z);
                float wy = Stage9ARtsBootstrap.SampleTerrainY(wx, wz) + (isRaw ? 0.42f : (isInf ? 0.32f : 0.28f));
                float h = cs * 0.44f;

                var vList = isRaw ? rawVerts : (isInf ? infVerts : forestVerts);
                var iList = isRaw ? rawIndices : (isInf ? infIndices : forestIndices);
                int baseIdx = vList.Count;
                vList.Add(new Vector3(wx - h, wy, wz - h));
                vList.Add(new Vector3(wx + h, wy, wz - h));
                vList.Add(new Vector3(wx + h, wy, wz + h));
                vList.Add(new Vector3(wx - h, wy, wz + h));
                iList.Add(baseIdx); iList.Add(baseIdx + 1);
                iList.Add(baseIdx + 1); iList.Add(baseIdx + 2);
                iList.Add(baseIdx + 2); iList.Add(baseIdx + 3);
                iList.Add(baseIdx + 3); iList.Add(baseIdx);
            }
        }

        var rMesh = new Mesh();
        rMesh.SetVertices(rawVerts);
        rMesh.SetIndices(rawIndices.ToArray(), MeshTopology.Lines, 0);
        rawGridMeshFilter.sharedMesh = rMesh;

        var infMesh = new Mesh();
        infMesh.SetVertices(infVerts);
        infMesh.SetIndices(infIndices.ToArray(), MeshTopology.Lines, 0);
        inflatedGridMeshFilter.sharedMesh = infMesh;

        var frMesh = new Mesh();
        frMesh.SetVertices(forestVerts);
        frMesh.SetIndices(forestIndices.ToArray(), MeshTopology.Lines, 0);
        forestGridMeshFilter.sharedMesh = frMesh;

        // Draw active FlowField arrows WITH arrowheads
        var verts = new List<Vector3>(4096);
        var indices = new List<int>(8192);
        FixVec2 target = bootstrap.GetDebugFlowTarget();
        FlowField ff = bootstrap.World.DebugGetActiveFlowField(target);
        for (int cz = 2; cz < map.Height - 2; cz += 4)
        {
            for (int cx = 2; cx < map.Width - 2; cx += 4)
            {
                if (map.IsBlocked(cx, cz)) continue;
                FixVec2 dir = ff.Directions[map.CellIndex(cx, cz)];
                if (dir.LengthSqRaw() == 0) continue;
                FixVec2 center = map.CellCenterWorld(cx, cz);
                float wx = Stage9ARtsBootstrap.ToFloat(center.X);
                float wz = Stage9ARtsBootstrap.ToFloat(center.Z);
                float wy = Stage9ARtsBootstrap.SampleTerrainY(wx, wz) + 0.50f;
                Vector3 d3 = new Vector3(Stage9ARtsBootstrap.ToFloat(dir.X), 0f, Stage9ARtsBootstrap.ToFloat(dir.Z)).normalized;
                Vector3 perp = new Vector3(-d3.z, 0f, d3.x);
                Vector3 p0 = new Vector3(wx, wy, wz) - d3 * 0.9f;
                Vector3 p1 = new Vector3(wx, wy, wz) + d3 * 1.6f;
                Vector3 wingA = p1 - d3 * 0.72f + perp * 0.45f;
                Vector3 wingB = p1 - d3 * 0.72f - perp * 0.45f;
                int b = verts.Count;
                verts.Add(p0); verts.Add(p1);
                verts.Add(p1); verts.Add(wingA);
                verts.Add(p1); verts.Add(wingB);
                indices.Add(b); indices.Add(b + 1);
                indices.Add(b + 2); indices.Add(b + 3);
                indices.Add(b + 4); indices.Add(b + 5);
            }
        }
        var fMesh = new Mesh();
        fMesh.SetVertices(verts);
        fMesh.SetIndices(indices.ToArray(), MeshTopology.Lines, 0);
        flowMeshFilter.sharedMesh = fMesh;
    }

    void OnGUI()
    {
        if (!showOverlay || bootstrap == null || !bootstrap.IsInitialized) return;
        GUI.Box(new Rect(12f, 48f, 440f, 84f), "");
        GUI.Label(new Rect(20f, 54f, 424f, 72f),
            $"[F4 / ~ Debug Overlay]\n" +
            $"Tick: {bootstrap.World.CurrentTick}  |  Sim Step: {bootstrap.LastSimStepMs:0.000} ms (avg {bootstrap.AvgSimStepMs:0.000} ms)\n" +
            $"StateHash: 0x{bootstrap.World.LastStateHash:X16}\n" +
            $"Red: Raw Obstacles | Orange: 3.5m Tank Margin | Green: Forest (42% Speed) | Cyan: FlowField");
    }
}
