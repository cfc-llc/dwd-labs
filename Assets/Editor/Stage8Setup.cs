using UnityEditor;
using UnityEditor.SceneManagement;

public static class Stage8Setup
{
    const string Path = "Assets/Stage8/Stage8Visual.unity";

    [MenuItem("DWD/Stage 8/Open visual baseline")]
    public static void Prepare()
    {
        Stage8FBuilder.BuildScene();
        EditorSceneManager.OpenScene(Path, OpenSceneMode.Single);
    }

    public static void Capture()
    {
        EditorSceneManager.OpenScene(Path, OpenSceneMode.Single);
        EditorApplication.isPlaying = true;
    }
}
