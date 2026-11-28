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
        Directory.CreateDirectory("Assets/Stage9A/Materials");

        // Create Blue / Red / Wreck armor materials based on Stage8F/Tank shader
        Material olive = AssetDatabase.LoadAssetAtPath<Material>("Assets/Stage8F/Generated/Materials/Mat_Tank_ArmorOlive.mat");
        Material darkMetal = AssetDatabase.LoadAssetAtPath<Material>("Assets/Stage8F/Generated/Materials/Mat_Tank_DarkMetal.mat");
        Material tracks = AssetDatabase.LoadAssetAtPath<Material>("Assets/Stage8F/Generated/Materials/Mat_Tank_Tracks.mat");
        Material headlight = AssetDatabase.LoadAssetAtPath<Material>("Assets/Stage8F/Generated/Materials/Mat_Tank_Headlight.mat");

        Material blueMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_ArmorBlue.mat", olive, new Color(0.14f, 0.34f, 0.62f), 0.14f, 0.56f);
        Material redMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_ArmorRed.mat", olive, new Color(0.62f, 0.16f, 0.14f), 0.14f, 0.56f);
        Material wreckMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_Wreck.mat", olive, new Color(0.11f, 0.10f, 0.10f), 0.05f, 0.92f);
        Material wreckTracksMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_WreckTracks.mat", tracks, new Color(0.08f, 0.08f, 0.08f), 0.05f, 0.95f);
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

        bootstrap.hullMesh = AssetDatabase.LoadAssetAtPath<Mesh>("Assets/Stage8F/Generated/Meshes/Tank_Hull_Mesh.asset");
        bootstrap.tracksMesh = AssetDatabase.LoadAssetAtPath<Mesh>("Assets/Stage8F/Generated/Meshes/Tank_Tracks_Mesh.asset");
        bootstrap.turretMesh = AssetDatabase.LoadAssetAtPath<Mesh>("Assets/Stage8F/Generated/Meshes/Tank_Turret_Mesh.asset");
        bootstrap.barrelMesh = AssetDatabase.LoadAssetAtPath<Mesh>("Assets/Stage8F/Generated/Meshes/Tank_Barrel_Mesh.asset");
        bootstrap.blueArmorMaterial = blueMat;
        bootstrap.redArmorMaterial = redMat;
        bootstrap.wreckArmorMaterial = wreckMat;
        bootstrap.wreckTracksMaterial = wreckTracksMat;
        bootstrap.darkMetalMaterial = darkMetal;
        bootstrap.tracksMaterial = tracks;
        bootstrap.headlightMaterial = headlight;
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
        Debug.Log($"[Stage9A] Scene built and saved: {ScenePath}");
    }

    static Material CreateOrUpdateTankMat(string path, Material template, Color color, float metallic, float roughness)
    {
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(template);
            AssetDatabase.CreateAsset(mat, path);
        }
        else
        {
            mat.CopyPropertiesFromMaterial(template);
        }
        mat.SetColor("_BaseColor", color);
        mat.SetFloat("_Metallic", metallic);
        mat.SetFloat("_Roughness", roughness);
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
