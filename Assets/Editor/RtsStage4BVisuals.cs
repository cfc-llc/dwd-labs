using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Stage 4B: ground texture (ambientCG Ground054, CC0) and low-angle sun / fog / tonemapping — applied by script, not by hand-written YAML.
//   Unity.exe -batchmode -nographics -quit -projectPath C:\Dwd\unity-toy -executeMethod RtsStage4BVisuals.Apply
public static class RtsStage4BVisuals
{
    const string Dir = "Assets/Textures/Ground054/";

    static Texture2D Tex(string file, bool normal)
    {
        string path = Dir + file;
        var imp = (TextureImporter)AssetImporter.GetAtPath(path);
        if (imp != null)
        {
            bool dirty = false;
            if (normal && imp.textureType != TextureImporterType.NormalMap) { imp.textureType = TextureImporterType.NormalMap; dirty = true; }
            if (!normal && file.Contains("Roughness") && imp.sRGBTexture) { imp.sRGBTexture = false; dirty = true; }
            if (dirty) imp.SaveAndReimport();
        }
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    [MenuItem("DWD/Apply Stage 4B visuals (ground, sun, fog)")]
    public static void Apply()
    {
        var scene = EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
        var color = Tex("Ground054_1K-JPG_Color.jpg", false);
        var normal = Tex("Ground054_1K-JPG_NormalGL.jpg", true);
        var rough = Tex("Ground054_1K-JPG_Roughness.jpg", false);
        if (!color || !normal || !rough) throw new System.Exception("Ground054 textures missing");

        var ground = GameObject.Find("Ground");
        if (!ground) throw new System.Exception("Ground object not found");
        var mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        mat.name = "Ground054";
        mat.SetTexture("_BaseMap", color);
        mat.SetColor("_BaseColor", Color.white);
        mat.SetTexture("_BumpMap", normal);
        mat.EnableKeyword("_NORMALMAP");
        mat.SetFloat("_BumpScale", 1f);
        mat.SetFloat("_Smoothness", 0.15f);   // roughness map is a separate texture; keep it matte (URP Lit has no roughness slot)
        // Ground is ~360 m wide: tile ~every 12 m so the texture has a believable scale.
        Vector3 s = ground.transform.lossyScale;
        float w = ground.GetComponent<MeshFilter>() && ground.GetComponent<MeshFilter>().sharedMesh
            ? ground.GetComponent<MeshFilter>().sharedMesh.bounds.size.x * s.x : 360f;
        float tiles = Mathf.Max(8f, w / 12f);
        mat.SetTextureScale("_BaseMap", new Vector2(tiles, tiles));
        mat.SetTextureScale("_BumpMap", new Vector2(tiles, tiles));
        AssetDatabase.CreateAsset(mat, "Assets/Textures/Ground054/Ground054.mat");
        ground.GetComponent<Renderer>().sharedMaterial = mat;
        Debug.Log($"[VISUALS] ground width={w:F0} tiles={tiles:F0}");

        var sun = Object.FindFirstObjectByType<Light>();
        foreach (var l in Object.FindObjectsByType<Light>(FindObjectsSortMode.None)) if (l.type == LightType.Directional) sun = l;
        sun.transform.rotation = Quaternion.Euler(42f, -35f, 0f);   // low sun, longer shadows
        sun.color = new Color(1f, 0.93f, 0.82f);
        sun.intensity = 1.3f;
        sun.shadows = LightShadows.Soft;

        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Exponential;
        RenderSettings.fogColor = new Color(0.7f, 0.66f, 0.58f);
        RenderSettings.fogDensity = 0.0012f;

        var vol = Object.FindFirstObjectByType<Volume>();
        if (vol && vol.sharedProfile)
        {
            if (!vol.sharedProfile.TryGet(out Tonemapping tm)) tm = vol.sharedProfile.Add<Tonemapping>(true);
            tm.active = true;
            tm.mode.Override(TonemappingMode.ACES);
            EditorUtility.SetDirty(vol.sharedProfile);
        }

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
        Debug.Log("[VISUALS] Stage 4B visuals applied and scene saved");
    }
}
