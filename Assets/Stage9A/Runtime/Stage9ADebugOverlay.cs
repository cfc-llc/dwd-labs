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
    MeshFilter gridMeshFilter;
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

        var gridGo = new GameObject("BlockedGridMesh");
        gridGo.transform.SetParent(overlayRoot.transform, false);
        gridMeshFilter = gridGo.AddComponent<MeshFilter>();
        var gMr = gridGo.AddComponent<MeshRenderer>();
        gMr.sharedMaterial = new Material(baseMat) { color = new Color(1f, 0.2f, 0.15f, 0.65f) };
        gMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        var flowGo = new GameObject("FlowFieldArrowsMesh");
        flowGo.transform.SetParent(overlayRoot.transform, false);
        flowMeshFilter = flowGo.AddComponent<MeshFilter>();
        var fMr = flowGo.AddComponent<MeshRenderer>();
        fMr.sharedMaterial = new Material(baseMat) { color = new Color(0.15f, 0.95f, 1f, 0.85f) };
        fMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    void RebuildOverlayMeshes()
    {
        if (bootstrap == null || bootstrap.MapGrid == null || bootstrap.World == null) return;
        EnsureOverlayObjects();

        SimMapGrid map = bootstrap.MapGrid;
        var verts = new List<Vector3>(4096);
        var indices = new List<int>(8192);

        // Draw blocked grid cell borders (every 2nd cell for clean readability)
        float cs = Stage9ARtsBootstrap.ToFloat(map.CellSize);
        for (int cz = 0; cz < map.Height; cz += 2)
        {
            for (int cx = 0; cx < map.Width; cx += 2)
            {
                if (!map.IsBlocked(cx, cz)) continue;
                FixVec2 center = map.CellCenterWorld(cx, cz);
                float wx = Stage9ARtsBootstrap.ToFloat(center.X);
                float wz = Stage9ARtsBootstrap.ToFloat(center.Z);
                float wy = Stage9ARtsBootstrap.SampleTerrainY(wx, wz) + 0.35f;
                float h = cs * 0.45f;
                int baseIdx = verts.Count;
                verts.Add(new Vector3(wx - h, wy, wz - h));
                verts.Add(new Vector3(wx + h, wy, wz - h));
                verts.Add(new Vector3(wx + h, wy, wz + h));
                verts.Add(new Vector3(wx - h, wy, wz + h));
                indices.Add(baseIdx); indices.Add(baseIdx + 1);
                indices.Add(baseIdx + 1); indices.Add(baseIdx + 2);
                indices.Add(baseIdx + 2); indices.Add(baseIdx + 3);
                indices.Add(baseIdx + 3); indices.Add(baseIdx);
            }
        }

        var gMesh = new Mesh();
        gMesh.SetVertices(verts);
        gMesh.SetIndices(indices.ToArray(), MeshTopology.Lines, 0);
        gridMeshFilter.sharedMesh = gMesh;

        // Draw active FlowField arrows if a move order exists
        verts.Clear();
        indices.Clear();
        FixVec2 target = bootstrap.HasLastMoveOrder ? bootstrap.LastMoveOrderPos : FixVec2.Zero;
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
                float wy = Stage9ARtsBootstrap.SampleTerrainY(wx, wz) + 0.45f;
                Vector3 d3 = new Vector3(Stage9ARtsBootstrap.ToFloat(dir.X), 0f, Stage9ARtsBootstrap.ToFloat(dir.Z));
                Vector3 p0 = new Vector3(wx, wy, wz);
                Vector3 p1 = p0 + d3 * 2.4f;
                int b = verts.Count;
                verts.Add(p0);
                verts.Add(p1);
                indices.Add(b);
                indices.Add(b + 1);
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
        GUI.Box(new Rect(12f, 48f, 360f, 82f), "");
        GUI.Label(new Rect(20f, 54f, 344f, 70f),
            $"[F4 / ~ Debug Overlay]\n" +
            $"Tick: {bootstrap.World.CurrentTick}  |  Sim Step: {bootstrap.LastSimStepMs:0.000} ms (avg {bootstrap.AvgSimStepMs:0.000} ms)\n" +
            $"StateHash: 0x{bootstrap.World.LastStateHash:X16}\n" +
            $"Red lines: Blocked 2m Grid  |  Cyan arrows: Active FlowField");
    }
}
