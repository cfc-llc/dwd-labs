using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
using System.IO;
public static class Stage8Setup {
    const string Path="Assets/Stage8/Stage8Visual.unity";
    [MenuItem("DWD/Stage 8/Open visual baseline")]
    public static void Prepare() {
        if(File.Exists(Path)){EditorSceneManager.OpenScene(Path);return;}
        var scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
        var root=new GameObject("Stage8Visual");
        var controller=root.AddComponent<Stage8Controller>();root.AddComponent<Stage8Capture>();
        var ground=GameObject.CreatePrimitive(PrimitiveType.Plane);ground.name="Ground";ground.transform.SetParent(root.transform);ground.transform.localScale=new Vector3(20,1,20);
        var shader=Shader.Find("Universal Render Pipeline/Lit")??Shader.Find("Standard");
        var material=new Material(shader);material.color=new Color(.65f,.35f,.20f);
        AssetDatabase.CreateAsset(material,"Assets/Stage8/Ground.mat");ground.GetComponent<Renderer>().sharedMaterial=material;
        var light=new GameObject("Sun");light.transform.SetParent(root.transform);light.transform.rotation=Quaternion.Euler(50,-25,0);
        controller.sun=light.AddComponent<Light>();controller.sun.type=LightType.Directional;controller.sun.shadows=LightShadows.Soft;
        var positions=new[]{new Vector3(75,35,75),new Vector3(0,80,55),new Vector3(35,2,35),new Vector3(30,16,30)};
        for(int i=0;i<4;i++){var obj=new GameObject("Stage8_V"+(i+1));obj.transform.SetParent(root.transform);obj.transform.position=positions[i];obj.transform.LookAt(Vector3.zero);var camera=obj.AddComponent<Camera>();camera.farClipPlane=10000;camera.enabled=i==0;}
        controller.SetState("noon");
        EditorSceneManager.SaveScene(scene,Path);AssetDatabase.SaveAssets();
    }
    public static void Capture(){Prepare();EditorApplication.isPlaying=true;}
}
