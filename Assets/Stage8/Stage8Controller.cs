using UnityEngine;
public class Stage8Controller : MonoBehaviour {
    public Light sun;
    public void SetState(string state) {
        sun.intensity = state == "aurora" ? 0.08f : state == "rain" ? 0.35f : 1f;
        RenderSettings.skybox = null;
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
        RenderSettings.ambientLight = state == "aurora" ? new Color(.12f,.18f,.30f) : new Color(.65f,.70f,.80f);
        Color sky = state == "aurora" ? new Color(.015f,.025f,.07f) : state == "rain" ? new Color(.25f,.30f,.35f) : new Color(.40f,.60f,.80f);
        foreach(var camera in GetComponentsInChildren<Camera>(true)) { camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = sky; }
    }
}
