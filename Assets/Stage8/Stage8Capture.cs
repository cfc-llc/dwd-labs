using System;
using System.IO;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
public class Stage8Capture : MonoBehaviour {
    [Serializable] class Manifest { public List<string> files=new List<string>(); public List<string> missing=new List<string>(); public string engine_version; public int width,height; public string fps_method="uncapped rendered frame wall intervals; 30 seconds after 2 second warmup"; }
    string Arg(string key,string fallback) { var a=Environment.GetCommandLineArgs(); int i=Array.IndexOf(a,key); return i>=0 && i+1<a.Length ? a[i+1] : fallback; }
    IEnumerator Start() {
        string output=Arg("-stage8Out","");
        if(output=="") yield break;
        Directory.CreateDirectory(output);
        QualitySettings.vSyncCount=0; Application.targetFrameRate=-1; Application.runInBackground=true;
        int width=int.Parse(Arg("-stage8Width","1920")),height=int.Parse(Arg("-stage8Height","1080"));
        Screen.SetResolution(width,height,false);
        var manifest=new Manifest{engine_version=Application.unityVersion,width=width,height=height};
        string csv="shot,state,avg_ms,p99_ms,avg_fps,low1_fps\n";
        var controller=GetComponent<Stage8Controller>();
        foreach(var state in Arg("-stage8States","noon,rain,aurora").Split(',')) {
            controller.SetState(state);
            foreach(var shot in Arg("-stage8Shots","V1,V2,V3").Split(',')) {
                var cameras=GetComponentsInChildren<Camera>(true);
                var camera=Array.Find(cameras,c=>c.name=="Stage8_"+shot);
                if(!camera){manifest.missing.Add(shot+"_"+state+": camera missing");continue;}
                foreach(var c in cameras)c.enabled=c==camera;
                // Game view size differs across editors. A fixed target guarantees the requested PNG resolution.
                var target=new RenderTexture(width,height,24,RenderTextureFormat.ARGB32);
                camera.targetTexture=target;
                yield return new WaitForSecondsRealtime(2);
                if(Arg("-stage8Fps","0")=="1") {
                    var samples=new List<double>();
                    double start=Time.realtimeSinceStartupAsDouble,previous=start;
                    while(Time.realtimeSinceStartupAsDouble-start<30) {
                        yield return null;
                        double now=Time.realtimeSinceStartupAsDouble;
                        samples.Add((now-previous)*1000);previous=now;
                    }
                    samples.Sort(); double avg=samples.Average(); int slow=Math.Max(1,(int)Math.Ceiling(samples.Count*.01));
                    csv+=string.Format(System.Globalization.CultureInfo.InvariantCulture,"{0},{1},{2:F4},{3:F4},{4:F4},{5:F4}\n",shot,state,avg,samples[(int)Math.Ceiling(samples.Count*.99)-1],1000/avg,1000/samples.Skip(samples.Count-slow).Average());
                }
                yield return null;
                var previousTarget=RenderTexture.active;RenderTexture.active=target;
                var image=new Texture2D(width,height,TextureFormat.RGB24,false);
                image.ReadPixels(new Rect(0,0,width,height),0,0);image.Apply();
                string filename=shot+"_"+state+".png";File.WriteAllBytes(Path.Combine(output,filename),image.EncodeToPNG());
                manifest.files.Add(filename);Destroy(image);RenderTexture.active=previousTarget;camera.targetTexture=null;target.Release();Destroy(target);
            }
        }
        File.WriteAllText(Path.Combine(output,"capture.json"),JsonUtility.ToJson(manifest,true));
        if(Arg("-stage8Fps","0")=="1") File.WriteAllText(Path.Combine(output,"fps.csv"),csv);
#if UNITY_EDITOR
        UnityEditor.EditorApplication.Exit(manifest.missing.Count==0 && manifest.files.Count>0 ? 0 : 2);
#else
        Application.Quit(manifest.missing.Count==0 && manifest.files.Count>0 ? 0 : 2);
#endif
    }
}
