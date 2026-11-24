using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class Stage8Setup
{
    const string Path = "Assets/Stage8/Stage8Visual.unity";

    [MenuItem("DWD/Stage 8/Open visual baseline")]
    public static void Prepare()
    {
        Stage8FBuilder.BuildScene();
        EditorSceneManager.OpenScene(Path, OpenSceneMode.Single);
        WarmSceneShaders();
        EditorSceneManager.OpenScene(Path, OpenSceneMode.Single);
    }

    static void WarmSceneShaders()
    {
        if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) return;
        var ctrl = Object.FindFirstObjectByType<Stage8Controller>();
        if (ctrl == null) return;
        Camera cam = (ctrl.presetCameras != null && ctrl.presetCameras.Length > 0 && ctrl.presetCameras[0] != null)
            ? ctrl.presetCameras[0]
            : Camera.main;
        if (cam == null) return;

        var rt = new RenderTexture(64, 64, 24, RenderTextureFormat.DefaultHDR);
        rt.Create();
        var prevRt = cam.targetTexture;
        try
        {
            cam.targetTexture = rt;
            ctrl.ApplyState("noon", forceProbeUpdate: false);
            cam.Render();
            ctrl.RenderPlanarReflectionNow(cam);
            if (ctrl.globalSkyProbe != null) ctrl.globalSkyProbe.RenderProbe();
            if (ctrl.lookdevReflectionProbe != null) ctrl.lookdevReflectionProbe.RenderProbe();

            ctrl.ApplyState("rain", forceProbeUpdate: false);
            cam.Render();
            ctrl.ApplyState("aurora", forceProbeUpdate: false);
            cam.Render();
            ctrl.ApplyState("noon", forceProbeUpdate: false);
            Debug.Log("[Stage8Setup] WarmSceneShaders completed");
        }
        finally
        {
            cam.targetTexture = prevRt;
            Object.DestroyImmediate(rt);
        }
    }

    public static void Capture()
    {
        EditorSceneManager.OpenScene(Path, OpenSceneMode.Single);
        EditorApplication.isPlaying = true;
    }

    public static void CaptureDiagR7()
    {
        Capture();
    }
}
