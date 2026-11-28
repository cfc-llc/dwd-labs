using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class Stage9ABuilder
{
    public const string ScenePath = "Assets/Stage9A/Stage9A_Rts.unity";

    [MenuItem("DWD/Stage 9A/Build Stage9A RTS Scene")]
    public static void BuildScene()
    {
        Stage9AMapExporter.ExportMapAndTape();

        EditorSceneManager.OpenScene("Assets/Stage8/Stage8Visual.unity", OpenSceneMode.Single);
        AssetDatabase.ImportAsset("Assets/Stage8/Shaders/Stage8F_Tank.shader", ImportAssetOptions.ForceUpdate);
        Directory.CreateDirectory("Assets/Stage9A/Materials");
        Directory.CreateDirectory("Assets/Stage9A/Meshes");

        // Load Object 279 V3 Scheme B GLB cleanly via Stage8FGlbData (preserves COLOR_0 PaintMask & exact submeshes)
        string glb279Path = Path.GetFullPath("Assets/Stage9A/Assets/Object279_V3_TC_B.glb");
        var raw279 = Stage8FGlbData.Load(glb279Path);

        Mesh Build279Part(string nodeName, string assetFileName, out string[] roles, out Stage8FGlbData.NodeData nodeData)
        {
            nodeData = raw279.nodes.Find(n => n.name == nodeName);
            if (nodeData == null || nodeData.meshIndex < 0)
                throw new System.Exception($"[Stage9A] Missing node {nodeName} in {glb279Path}");
            var mData = raw279.meshes[nodeData.meshIndex];
            roles = new string[mData.primitives.Count];
            for (int i = 0; i < mData.primitives.Count; i++)
            {
                string mn = mData.primitives[i].materialName ?? "";
                if (mn.Contains("Armor")) roles[i] = "Armor";
                else if (mn.Contains("Tracks")) roles[i] = "Tracks";
                else if (mn.Contains("Headlight")) roles[i] = "Headlight";
                else if (mn.Contains("Optics")) roles[i] = "Optics";
                else if (mn.Contains("BoreBlack")) roles[i] = "BoreBlack";
                else roles[i] = "DarkMetal";
            }
            Mesh rawMesh = Stage8FGeometryTools.BuildRawGlbMesh(mData, Path.GetFileNameWithoutExtension(assetFileName), fixOpenSheetWinding: false, flatFacet: true);
            return Stage8FGeometryTools.SaveMeshAsset(rawMesh, $"Assets/Stage9A/Meshes/{assetFileName}");
        }

        Mesh hullMesh = Build279Part("Tank_Hull", "Obj279_Hull_Mesh.asset", out string[] hullRoles, out _);
        Mesh tracksMesh = Build279Part("Tank_Tracks", "Obj279_Tracks_Mesh.asset", out string[] tracksRoles, out _);
        Mesh turretMesh = Build279Part("Tank_Turret", "Obj279_Turret_Mesh.asset", out string[] turretRoles, out var turretNode);
        Mesh barrelMesh = Build279Part("Tank_Barrel", "Obj279_Barrel_Mesh.asset", out string[] barrelRoles, out var barrelNode);

        // Create Blue (Voronoi Desert + Cobalt Scheme B) / Red (Digital Camo + Crimson Scheme B) / Isolated Hardware materials
        Material olive = AssetDatabase.LoadAssetAtPath<Material>("Assets/Stage8F/Generated/Materials/Mat_Tank_ArmorOlive.mat");
        Material darkMetalTpl = AssetDatabase.LoadAssetAtPath<Material>("Assets/Stage8F/Generated/Materials/Mat_Tank_DarkMetal.mat");
        Material tracksTpl = AssetDatabase.LoadAssetAtPath<Material>("Assets/Stage8F/Generated/Materials/Mat_Tank_Tracks.mat");
        Material headlightTpl = AssetDatabase.LoadAssetAtPath<Material>("Assets/Stage8F/Generated/Materials/Mat_Tank_Headlight.mat");

        Material blueMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_ArmorBlue.mat", olive, new Color(0.65f, 0.56f, 0.42f), 0.08f, 0.60f,
            paintMode: 1f, ignoreVc: 1f, teamColor: new Color(0.18f, 0.44f, 0.86f));
        Material redMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_ArmorRed.mat", olive, new Color(0.45f, 0.46f, 0.44f), 0.08f, 0.60f,
            paintMode: 2f, ignoreVc: 1f, teamColor: new Color(0.76f, 0.17f, 0.20f));
        Material darkMetal = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_DarkMetal_279.mat", darkMetalTpl, darkMetalTpl.GetColor("_BaseColor"), darkMetalTpl.GetFloat("_Metallic"), darkMetalTpl.GetFloat("_Roughness"),
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black);
        Material tracks = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_Tracks_279.mat", tracksTpl, tracksTpl.GetColor("_BaseColor"), tracksTpl.GetFloat("_Metallic"), tracksTpl.GetFloat("_Roughness"),
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black);
        Material headlight = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_Headlight_279.mat", headlightTpl, headlightTpl.GetColor("_BaseColor"), 0.0f, 0.14f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black);
        headlight.SetFloat("_IsHeadlight", 1f);
        headlight.SetFloat("_EmissiveStrength", 1.2f);
        EditorUtility.SetDirty(headlight);
        Material opticsMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_Optics_279.mat", olive, new Color(0.08f, 0.22f, 0.20f), 0.18f, 0.10f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black);
        Material boreBlackMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_BoreBlack_279.mat", olive, new Color(0.02f, 0.02f, 0.02f), 0.0f, 0.95f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black);
        Material wreckMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_Wreck.mat", olive, new Color(0.11f, 0.10f, 0.10f), 0.05f, 0.92f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black);
        Material wreckTracksMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_WreckTracks.mat", tracksTpl, new Color(0.08f, 0.08f, 0.08f), 0.05f, 0.95f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black);
        Material unlitFxMat = CreateOrUpdateUnlitMat("Assets/Stage9A/Materials/Mat_UnlitFx.mat");

        // Configure Stage8Root for 9A (keep noon lighting/terrain/mesas intact, disable 8A viewer/benchmark/hero tank)
        var s8Ctrl = Object.FindFirstObjectByType<Stage8Controller>();
        if (s8Ctrl != null)
        {
            s8Ctrl.currentState = "noon";
            s8Ctrl.stressTankCount = 0;
            if (s8Ctrl.tankRoot != null) s8Ctrl.tankRoot.SetActive(false);

            var viewer = s8Ctrl.GetComponent<Stage8Viewer>();
            if (viewer != null) viewer.enabled = false;
            var bench = s8Ctrl.GetComponent<Stage8FBenchmark>();
            if (bench != null) bench.enabled = false;
            var cap = s8Ctrl.GetComponent<Stage8Capture>();
            if (cap != null) cap.enabled = false;

            // Keep only FreeViewerCam active as the RTS MainCamera
            if (s8Ctrl.presetCameras != null)
            {
                for (int i = 0; i < s8Ctrl.presetCameras.Length; i++)
                {
                    if (s8Ctrl.presetCameras[i] != null)
                        s8Ctrl.presetCameras[i].gameObject.SetActive(false);
                }
            }
            if (s8Ctrl.freeCamera != null)
            {
                s8Ctrl.freeCamera.gameObject.SetActive(true);
                s8Ctrl.freeCamera.enabled = true;
                s8Ctrl.freeCamera.tag = "MainCamera";
            }
            s8Ctrl.activeCamIndex = -1;
            s8Ctrl.SelectCamera(-1);
        }

        // Keep 8A-1F Scene_LookDev_5BallRig_Root and Hero_SR71 intact in 9A

        // Add Stage9A_RtsRoot
        var oldRts = GameObject.Find("Stage9A_RtsRoot");
        if (oldRts != null) Object.DestroyImmediate(oldRts);

        var rtsGo = new GameObject("Stage9A_RtsRoot");
        var bootstrap = rtsGo.AddComponent<Stage9ARtsBootstrap>();
        var camCtrl = rtsGo.AddComponent<Stage9ACameraController>();
        var inputCtrl = rtsGo.AddComponent<Stage9AInputController>();
        var vfxCtrl = rtsGo.AddComponent<Stage9AVfxController>();
        var debugOverlay = rtsGo.AddComponent<Stage9ADebugOverlay>();
        var benchRunner = rtsGo.AddComponent<Stage9ABenchmarkRunner>();

        bootstrap.hullMesh = hullMesh;
        bootstrap.tracksMesh = tracksMesh;
        bootstrap.turretMesh = turretMesh;
        bootstrap.barrelMesh = barrelMesh;
        bootstrap.hullSubmeshRoles = hullRoles;
        bootstrap.tracksSubmeshRoles = tracksRoles;
        bootstrap.turretSubmeshRoles = turretRoles;
        bootstrap.barrelSubmeshRoles = barrelRoles;
        bootstrap.turretLocalPos = turretNode.localPosition;
        bootstrap.barrelLocalPos = barrelNode.localPosition;
        bootstrap.muzzleLocalOffset = new Vector3(0f, 0f, -5.48f);
        bootstrap.blueArmorMaterial = blueMat;
        bootstrap.redArmorMaterial = redMat;
        bootstrap.wreckArmorMaterial = wreckMat;
        bootstrap.wreckTracksMaterial = wreckTracksMat;
        bootstrap.darkMetalMaterial = darkMetal;
        bootstrap.tracksMaterial = tracks;
        bootstrap.headlightMaterial = headlight;
        bootstrap.opticsMaterial = opticsMat;
        bootstrap.boreBlackMaterial = boreBlackMat;
        bootstrap.unlitFxMaterial = unlitFxMat;

        bootstrap.stage8Controller = s8Ctrl;
        bootstrap.cameraController = camCtrl;
        bootstrap.inputController = inputCtrl;
        bootstrap.vfxController = vfxCtrl;
        bootstrap.debugOverlay = debugOverlay;

        camCtrl.cam = s8Ctrl != null ? s8Ctrl.freeCamera : Camera.main;
        inputCtrl.bootstrap = bootstrap;
        inputCtrl.cameraController = camCtrl;
        inputCtrl.vfx = vfxCtrl;
        vfxCtrl.unlitTemplateMaterial = unlitFxMat;
        vfxCtrl.fireSmokeShader = s8Ctrl != null && s8Ctrl.fireSmokeShader != null ? s8Ctrl.fireSmokeShader : Shader.Find("Stage8F/FireSmoke");
        vfxCtrl.sr71Shader = s8Ctrl != null && s8Ctrl.sr71Shader != null ? s8Ctrl.sr71Shader : Shader.Find("Stage8F/SR71");
        debugOverlay.bootstrap = bootstrap;
        debugOverlay.unlitTemplateMaterial = unlitFxMat;
        benchRunner.bootstrap = bootstrap;

        EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), ScenePath);
        AssetDatabase.SaveAssets();
        AssetDatabase.ForceReserializeAssets(new[]
        {
            "Assets/Stage9A/Materials/Mat_Tank_ArmorBlue.mat",
            "Assets/Stage9A/Materials/Mat_Tank_ArmorRed.mat"
        });
        string blueYaml = File.ReadAllText("Assets/Stage9A/Materials/Mat_Tank_ArmorBlue.mat");
        if (!blueYaml.Contains("_PaintMode: 1") || !blueYaml.Contains("_TeamColor:") || !blueYaml.Contains("_TeamColorAlpha: 0.75"))
            throw new System.Exception($"[Stage9A] Mat_Tank_ArmorBlue.mat failed to serialize _PaintMode/_TeamColor/_TeamColorAlpha!\n{blueYaml}");
        Debug.Log($"[Stage9A] Scene built and saved: {ScenePath}");
    }

    static Material CreateOrUpdateTankMat(string path, Material template, Color color, float metallic, float roughness,
        float paintMode = 0f, float ignoreVc = 1f, Color? teamColor = null, float teamColorAlpha = 0.75f)
    {
        Shader tankShader = Shader.Find("Stage8F/Tank") ?? (template != null ? template.shader : null);
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(tankShader);
            AssetDatabase.CreateAsset(mat, path);
        }
        else if (tankShader != null && mat.shader != tankShader)
        {
            mat.shader = tankShader;
        }
        if (template != null && template.HasProperty("_SandPatinaTex"))
            mat.SetTexture("_SandPatinaTex", template.GetTexture("_SandPatinaTex"));
        mat.enableInstancing = true;
        mat.SetFloat("_IsHeadlight", 0f);
        mat.SetFloat("_EmissiveStrength", 1.1f);
        mat.SetColor("_BaseColor", color);
        mat.SetFloat("_Metallic", metallic);
        mat.SetFloat("_Roughness", roughness);
        mat.SetFloat("_PaintMode", paintMode);
        mat.SetFloat("_IgnoreVertexColor", ignoreVc);
        if (teamColor.HasValue) mat.SetColor("_TeamColor", teamColor.Value);
        mat.SetFloat("_TeamColorAlpha", teamColorAlpha);
        EditorUtility.SetDirty(mat);
        return mat;
    }

    static Material CreateOrUpdateUnlitMat(string path)
    {
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        Shader sh = Shader.Find("Universal Render Pipeline/Unlit");
        if (mat == null)
        {
            mat = new Material(sh);
            AssetDatabase.CreateAsset(mat, path);
        }
        else
        {
            mat.shader = sh;
        }
        mat.SetFloat("_Surface", 1f);
        mat.SetFloat("_Blend", 0f);
        mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        mat.SetInt("_ZWrite", 0);
        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        mat.renderQueue = 3000;
        mat.SetColor("_BaseColor", Color.white);
        mat.color = Color.white;
        EditorUtility.SetDirty(mat);
        return mat;
    }
}
