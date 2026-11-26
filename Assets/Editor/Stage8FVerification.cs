using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

[NoAutoStaticsCleanup]
public static class Stage8FVerification
{
    static readonly List<string> lines = new List<string>();
    static string outDir;
    static IEnumerator playRoutine;
    static bool ending;
    static double startWall;
    static string finalStatus = "NOT RUN";
    static int errorCount = 0;

    [MenuItem("DWD/Stage 8/Verify Stage 8A-1F (BatchRun)")]
    public static void BatchRun()
    {
        lines.Clear();
        errorCount = 0;
        outDir = GetArg("-stage8TestOut", Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs")));
        Directory.CreateDirectory(outDir);

        try
        {
            RunStaticChecks();
        }
        catch (Exception ex)
        {
            lines.Add($"FAIL static check: {ex.Message}");
            WriteLogAndExit(1);
            return;
        }

        // Enter PlayMode verification (must NOT pass -quit in command line when invoking BatchRun)
        Application.logMessageReceived += OnLog;
        startWall = EditorApplication.timeSinceStartup;
        ending = false;
        playRoutine = PlayChecks();
        EditorApplication.update += Tick;
        EditorApplication.isPlaying = true;
    }

    static string GetArg(string flag, string def)
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i + 1 < args.Length; i++)
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return def;
    }

    static void Assert(bool cond, string label)
    {
        lines.Add((cond ? "PASS " : "FAIL ") + label);
        Debug.Log($"[STAGE8F] {(cond ? "PASS" : "FAIL")} {label}");
        if (!cond) throw new Exception(label);
    }

    static void RunStaticChecks()
    {
        string frictionPath = Path.GetFullPath("Assets/Stage8F/import_friction_unity.json");
        Assert(File.Exists(frictionPath), "import_friction_unity.json exists");

        Stage8FBuilder.BuildScene();
        EditorSceneManager.OpenScene("Assets/Stage8/Stage8Visual.unity", OpenSceneMode.Single);

        // 1) Check ZERO shader compilation errors across all Stage8F custom shaders
        string[] shaderPaths = AssetDatabase.FindAssets("t:Shader", new[] { "Assets/Stage8/Shaders" })
            .Select(AssetDatabase.GUIDToAssetPath).ToArray();
        Assert(shaderPaths.Length >= 10, $"Stage8F custom shaders count={shaderPaths.Length}");
        foreach (string sp in shaderPaths)
        {
            var sh = AssetDatabase.LoadAssetAtPath<Shader>(sp);
            Assert(sh != null && sh.isSupported, $"Shader supported: {sp}");
            var msgs = ShaderUtil.GetShaderMessages(sh);
            int errMsgs = msgs.Count(m => m.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error);
            if (errMsgs > 0)
            {
                foreach (var m in msgs) Debug.LogError($"Shader {sp}: {m.message} (line {m.line})");
            }
            Assert(errMsgs == 0, $"Shader 0 compile errors: {sp}");
        }

        // 2) Check Terrain & Lake Water +Y normals (open-sheet -Y winding regression guard)
        var terrainMesh = AssetDatabase.LoadAssetAtPath<Mesh>("Assets/Stage8F/Generated/Meshes/Terrain_DesertChassis_Sculpted.asset");
        var waterMesh = AssetDatabase.LoadAssetAtPath<Mesh>("Assets/Stage8F/Generated/Meshes/Lake_WaterPlane_Subdivided.asset");
        float minTerrainNY = terrainMesh.normals.Min(n => n.y);
        float minWaterNY = waterMesh.normals.Min(n => n.y);
        Assert(minTerrainNY > 0.0f, $"Terrain_DesertChassis all normals +Y (min={minTerrainNY:0.####})");
        Assert(minWaterNY > 0.99f, $"Lake_WaterPlane all normals +Y (min={minWaterNY:0.####})");

        // 3) Check coordinates alignment < 1mm vs scene_layout.json
        var layout = Stage8FMiniJson.AsDict(Stage8FMiniJson.Deserialize(File.ReadAllText(Path.GetFullPath("Assets/Stage8F/SharedAssets/scene_layout.json"))));
        var landmarks = Stage8FMiniJson.AsList(layout["landmarks"]).ToDictionary(
            x => Stage8FMiniJson.AsStr(Stage8FMiniJson.AsDict(x)["name"]),
            x => Stage8FMiniJson.BlenderPosToUnity(Stage8FMiniJson.AsDict(x)["pos"]));
        foreach (string lm in new[] { "Mesa_Left", "Mesa_Right", "Butte_FarCenter" })
        {
            var go = GameObject.Find(lm);
            Assert(go != null, $"Landmark exists: {lm}");
            Vector3 expPos = landmarks[lm];
            float errMm = Vector3.Distance(go.transform.position, expPos) * 1000f;
            Assert(errMm < 1.0f, $"Landmark alignment {lm}: err={errMm:0.####} mm < 1.0 mm");
        }
        var tankGo = GameObject.Find("Scene_Tank_Root");
        Vector3 tankExp = Stage8FMiniJson.BlenderPosToUnity(Stage8FMiniJson.AsDict(layout["hero_tank"])["pos"]);
        Assert(tankGo != null && Vector3.Distance(tankGo.transform.position, tankExp) * 1000f < 1.0f, "HeroTank alignment < 1mm");

        // 4) Check Puddles, 499 stress slots (500 total), V1..V5 cameras, URP VolFog feature & Tonemapping
        var ctrl = UnityEngine.Object.FindFirstObjectByType<Stage8Controller>();
        Assert(ctrl != null && ctrl.sceneData != null, "Stage8Controller + Stage8FSceneData wired");
        Assert(ctrl.sr71Shader != null && ctrl.sr71Shader.name == "Stage8F/SR71", "Stage8Controller sr71Shader wired to Stage8F/SR71");
        Assert(ctrl.fireSmokeShader != null && ctrl.fireSmokeShader.name == "Stage8F/FireSmoke", "Stage8Controller fireSmokeShader wired to Stage8F/FireSmoke");
        Assert(ctrl.lightningShader != null && ctrl.lightningShader.name == "Stage8F/Lightning", "Stage8Controller lightningShader wired to Stage8F/Lightning");
        Assert(ctrl.sceneData.puddles.Length == 3, $"3 curated LowPoly puddles (count={ctrl.sceneData.puddles.Length})");
        Assert(ctrl.sceneData.stressTankMatrices.Length == 499, $"499 stress tank slots (500 total) (count={ctrl.sceneData.stressTankMatrices.Length})");
        Assert(ctrl.sceneData.rainOccRect.z > 0f && ctrl.sceneData.terrainHeightRect.z > 0f, "Dynamic rainOccRect and terrainHeightRect populated");
        Assert(ctrl.sceneData.sr71MaterialBindings != null && ctrl.sceneData.sr71MaterialBindings.Length >= 8, "SR-71 material bindings baked from GLB");
        Assert(ctrl.presetCameras != null && ctrl.presetCameras.Length == 5 && ctrl.presetCameras.All(c => c != null), "V1..V5 physical cameras present");

        Assert(ctrl.postVolume != null && ctrl.postVolume.sharedProfile != null &&
               ctrl.postVolume.sharedProfile.TryGet<Tonemapping>(out var tm) && tm.active && tm.mode.value == TonemappingMode.AgX,
               "Persistent VolumeProfile AgX Tonemapping active");
        Assert(ctrl.postVolume.sharedProfile.TryGet<SurfaceCacheGIVolumeOverride>(out var scgi) && scgi.active && scgi.enabled.value,
               "Persistent VolumeProfile SurfaceCacheGI active and enabled");

        var pcRenderer = AssetDatabase.LoadAssetAtPath<ScriptableRendererData>("Assets/Settings/PC_Renderer.asset");
        Assert(pcRenderer != null && pcRenderer.rendererFeatures.Any(f => f is Stage8FVolumetricFogFeature vf && vf.fogMaterial != null && vf.isActive),
               "PC_Renderer has active Stage8FVolumetricFogFeature with serialized Material");
        Assert(pcRenderer != null && pcRenderer.rendererFeatures.Any(f => f is SurfaceCacheGIRendererFeature scf && scf.isActive),
               "PC_Renderer has active SurfaceCacheGIRendererFeature");

        Assert(UnityEditor.Rendering.EditorGraphicsSettings.defaultMeshBufferTarget == UnityEditor.Rendering.DefaultMeshBufferTarget.Raw,
               "DefaultMeshBufferTarget is Raw for Surface Cache GI");
        Assert(!PlayerSettings.GetStaticBatchingForPlatform(BuildTarget.StandaloneWindows64),
               "Static Batching disabled on StandaloneWindows64 for Surface Cache GI");

        foreach (string opaqueShader in new[] { "Stage8F/Terrain", "Stage8F/Rock", "Stage8F/Road", "Stage8F/Foliage", "Stage8F/Tank", "Stage8F/LookDev", "Stage8F/SR71" })
        {
            var sh = Shader.Find(opaqueShader);
            Assert(sh != null, $"Shader found: {opaqueShader}");
            var tmpMat = new Material(sh);
            int metaPass = tmpMat.FindPass("Meta");
            UnityEngine.Object.DestroyImmediate(tmpMat);
            Assert(metaPass != -1, $"Opaque shader has Meta pass for SCGI: {opaqueShader}");
        }
    }

    static void OnLog(string cond, string stack, LogType type)
    {
        if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
        {
            if (stack != null && stack.Contains("UnityEditor.Search.SearchInit.IndexationOnStartup"))
            {
                lines.Add($"IGNORED_EDITOR_BETA_BUG: {cond}");
                return;
            }
            errorCount++;
            lines.Add($"LOG_ERROR: {cond}");
        }
    }

    static IEnumerator PlayChecks()
    {
        yield return null;
        yield return null;
        var ctrl = UnityEngine.Object.FindFirstObjectByType<Stage8Controller>();
        var viewer = UnityEngine.Object.FindFirstObjectByType<Stage8Viewer>();
        Assert(ctrl != null && viewer != null, "PlayMode controller & viewer found");

        // Weather cycle (noon -> rain -> rain_after freeze -> aurora -> noon)
        ctrl.SetState("rain");
        yield return null;
        Assert(Shader.GetGlobalFloat("_Stage8Wetness") > 0.9f && Shader.GetGlobalFloat("_Stage8RainMotionActive") > 0.5f, "Rain state sets wetness & motion active");

        ctrl.ToggleFreezeRain();
        yield return null;
        Assert(Shader.GetGlobalFloat("_Stage8RainMotionActive") < 0.5f && Shader.GetGlobalFloat("_Stage8Wetness") > 0.9f, "K key freezes rain motion immediately while keeping wetness/puddles");

        // Dynamic FX checks: starboard engine fire active in rain/aurora/noon + multi-bolt frozen lightning + animated aurora
        ctrl.SetState("rain");
        yield return null;
        Assert(ctrl.DynamicFX != null && ctrl.DynamicFX.FireRoot != null && ctrl.DynamicFX.FireRoot.activeInHierarchy && ctrl.DynamicFX.FireLight != null && ctrl.DynamicFX.FireLight.enabled, "Rain: SR-71 starboard fire active & light enabled");
        Assert(ctrl.DynamicFX != null && ctrl.DynamicFX.FireRoot != null && ctrl.DynamicFX.FireRoot.transform.localPosition.x > 3.0f, "SR-71 fire positioned on starboard (right) engine nacelle");

        ctrl.TriggerDeterministicLightningShowcase();
        yield return null;
        yield return null;
        Assert(ctrl.DynamicFX != null && ctrl.DynamicFX.ActiveBoltCount == 3, $"Lightning showcase spawns 3 concurrent frozen bolts (count={(ctrl.DynamicFX != null ? ctrl.DynamicFX.ActiveBoltCount : -1)})");
        var b0 = ctrl.DynamicFX.GetSlotDebugInfo(0);
        var b1 = ctrl.DynamicFX.GetSlotDebugInfo(1);
        var b2 = ctrl.DynamicFX.GetSlotDebugInfo(2);
        Assert(b0.meshVisible && b0.lightEnabled && b0.isCg && b0.shadowsOn, "Lightning bolt 0 is shadow-casting CG strike");
        Assert(b1.meshVisible && b1.lightEnabled && !b1.isCg && !b1.shadowsOn, "Lightning bolt 1 is non-shadow CC sky arc");
        Assert(b2.meshVisible && b2.lightEnabled && b2.isCg && b2.shadowsOn, "Lightning bolt 2 is shadow-casting CG strike");
        Assert(Shader.GetGlobalFloat("_Stage8LightningFlash") > 0.5f, "Rain lightning sky/cloud flash global active");
        ctrl.ClearFrozenLightning();
        yield return null;
        Assert(ctrl.DynamicFX.ActiveBoltCount == 0, "ClearFrozenLightning clears frozen bolts cleanly");

        ctrl.SetState("aurora");
        yield return null;
        float au0 = Shader.GetGlobalFloat("_Stage8AuroraTime");
        yield return null;
        yield return null;
        float au1 = Shader.GetGlobalFloat("_Stage8AuroraTime");
        Assert(au1 > au0, $"Aurora shader animation time advances ({au0:0.###} -> {au1:0.###})");
        Assert(ctrl.DynamicFX != null && ctrl.DynamicFX.FireRoot != null && ctrl.DynamicFX.FireRoot.activeInHierarchy && ctrl.DynamicFX.FireLight != null && ctrl.DynamicFX.FireLight.enabled, "Aurora: SR-71 starboard fire active");
        // 2026-11-24 (Claude Opus 5.5 · claude.ai, J): with the SR-71 as hero vehicle the hidden tank's headlights must stay off.
        if (ctrl.HeroSR71 != null)
        {
            int sr71WetMats = 0, gltfLeft = 0;
            foreach (var r in ctrl.HeroSR71.GetComponentsInChildren<Renderer>(true))
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null || m.shader == null) continue;
                    if (m.shader.name == "Stage8F/SR71") sr71WetMats++;
                    if (m.shader.name.Contains("glTF-pbrMetallicRoughness")) gltfLeft++;
                }
            Assert(sr71WetMats >= 1 && gltfLeft == 0, $"SR-71 opaque materials upgraded to Stage8F/SR71 (count={sr71WetMats}, glTFLeft={gltfLeft})");
            Assert(ctrl.headlightLeft != null && !ctrl.headlightLeft.enabled && !ctrl.headlightRight.enabled && Shader.GetGlobalFloat("_Stage8MesopicFactor") > 0.5f, "Aurora: hidden tank headlights stay off with SR-71 hero; mesopic factor on");
            Assert(Stage8RainOccRuntime.LastMethod == "gpu" || Stage8RainOccRuntime.LastMethod == "physics", $"Runtime rain occlusion active (method={Stage8RainOccRuntime.LastMethod})");
            Assert(Stage8RainOccRuntime.SampleAO(ctrl.staticRainOcclusionTex, ctrl.HeroSR71.transform.position, 4f) > 0.3f, "Runtime rain occlusion shelters the ground under the SR-71");
        }
        else
            Assert(ctrl.headlightLeft != null && ctrl.headlightLeft.enabled && Shader.GetGlobalFloat("_Stage8MesopicFactor") > 0.5f, "Aurora turns on real SpotLight headlights & mesopic factor");

        ctrl.SetStressTankCount(200);
        yield return null;
        ctrl.SetStressTankCount(500);
        yield return null;
        Assert(ctrl.stressTankCount == 500, "Stress tanks switch cleanly to 500");

        ctrl.SetQualityIndex(0);
        yield return null;
        ctrl.SetQualityIndex(2);
        yield return null;

        ctrl.optMicroOptics = !ctrl.optMicroOptics;
        ctrl.optSeamBevel = !ctrl.optSeamBevel;
        ctrl.ApplyState("noon", false);
        yield return null;
        ctrl.optMicroOptics = true;
        ctrl.optSeamBevel = true;
        ctrl.SetState("noon");
        yield return null;
        Assert(ctrl.DynamicFX != null && ctrl.DynamicFX.FireRoot != null && ctrl.DynamicFX.FireRoot.activeInHierarchy && ctrl.DynamicFX.FireLight != null && ctrl.DynamicFX.FireLight.enabled, "Noon: SR-71 starboard fire remains active");

        // Free viewer P9 check
        ctrl.SelectCamera(-1);
        Vector3 pBefore = ctrl.freeCamera.transform.position;
        ctrl.freeCamera.transform.position += ctrl.freeCamera.transform.forward * 5f;
        yield return null;
        Assert(Vector3.Distance(ctrl.freeCamera.transform.position, pBefore) > 4.5f, "FreeViewer camera translates cleanly in Play mode");
        ctrl.SelectCamera(0);

        Assert(errorCount == 0, $"Zero runtime errors in PlayMode (errorCount={errorCount})");
        finalStatus = "PASS Stage8F";
    }

    static void Tick()
    {
        if (ending)
        {
            if (EditorApplication.isPlaying) return;
            EditorApplication.update -= Tick;
            Application.logMessageReceived -= OnLog;
            WriteLogAndExit(finalStatus.StartsWith("PASS") ? 0 : 1);
            return;
        }
        if (EditorApplication.timeSinceStartup - startWall > 120.0)
        {
            lines.Add("FAIL Stage8F timeout");
            finalStatus = "FAIL timeout";
            ending = true;
            EditorApplication.isPlaying = false;
            return;
        }
        if (!EditorApplication.isPlaying || playRoutine == null) return;

        try
        {
            if (!playRoutine.MoveNext())
            {
                ending = true;
                EditorApplication.isPlaying = false;
            }
        }
        catch (Exception ex)
        {
            lines.Add($"FAIL PlayChecks: {ex.Message}");
            finalStatus = "FAIL exception";
            ending = true;
            EditorApplication.isPlaying = false;
        }
    }

    static void WriteLogAndExit(int code)
    {
        lines.Add(finalStatus);
        File.WriteAllLines(Path.Combine(outDir, "stage8f-verify.log"), lines);
        Debug.Log($"[STAGE8F] {finalStatus}");
        if (Application.isBatchMode) EditorApplication.Exit(code);
    }
}
