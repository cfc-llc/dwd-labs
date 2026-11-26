using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

[ExecuteAlways]
public class Stage8Controller : MonoBehaviour
{
    [Header("Scene Core References")]
    public Stage8FSceneData sceneData;
    public Light sunLight;
    public Volume postVolume;
    public Material skyboxMaterial;
    public Material fogMaterial;
    public Material lakeWaterMaterial;
    public Material puddleMaterial;
    public Mesh oasisBushMesh;
    public Material[] oasisBushMaterials;
    public Mesh aridScrubMesh;
    public Material[] aridScrubMaterials;
    public Mesh grassMesh;
    public Material grassMaterial;
    public Mesh talusMesh;
    public Material talusMaterial;
    public Mesh microPebbleMesh;
    public Material microPebbleMaterial;
    public Mesh stressTankMesh;
    public Material[] stressTankMaterials;

    [Header("Actors, Lights & Probes")]
    public GameObject tankRoot;
    public Light headlightLeft;
    public Light headlightRight;
    public Material tankHeadlightMaterial;
    public Light lookdevEmissiveLight;
    public Material lookdevEmissiveMaterial;
    public ReflectionProbe lookdevReflectionProbe;
    public ReflectionProbe globalSkyProbe;
    public Camera planarReflCam;
    public Texture2D staticRainOcclusionTex;
    public Texture2D terrainHeightTex;
    public GameObject cloudShadowCanopy;
    public GameObject rainParticlesGo;
    public GameObject rainSplashesGo;
    public GameObject rainCurtainsGo;
    public Shader sr71Shader;
    public Shader fireSmokeShader;
    public Shader lightningShader;

    [Header("Cameras")]
    public Camera[] presetCameras; // 0..4 => V1..V5
    public Camera freeCamera;

    [Header("Runtime State")]
    public string currentState = "noon";
    public bool freezeRipples = false;
    public int stressTankCount = 1; // 1, 200, 500
    public int qualityIndex = 2; // 0=Low, 1=Mid, 2=High
    public int activeCamIndex = 0; // 0..4 preset, -1 free

    [Header("Micro-Optics A/B Toggles [Z/X/C/V]")]
    public bool optMicroOptics = true;
    public bool optSeamBevel = true;
    public bool optFilmicPost = true;
    public bool optHeavyAtmos = true;

    [Header("Unity 6.7 GI")]
    public bool optSurfaceCacheGI = true;

    RenderTexture planarReflRT;
    float rainFlowTime = 0f;
    float rippleTime = 0f;
    float currentWetness = 0f;
    float currentPuddleLevel = 0f;
    float currentRainIntensity = 0f;
    float currentMesopic = 0f;
    bool prevPlaying = false;
    Stage8DynamicFX dynamicFX;
    float auroraTime = 0f;
    readonly Vector4[] rainLightPosArr = new Vector4[6];
    readonly Vector4[] rainLightColArr = new Vector4[6];
    readonly Vector4[] boltCloudDirArr = new Vector4[4];

    static readonly Vector3 NoonSunDir = new Vector3(0.79055f, 0.5225f, -0.3194f).normalized;
    static readonly Vector3 RainSunDir = new Vector3(0.42f, 0.56f, 0.71f).normalized;   // Godot (0.42,0.56,-0.71) -> Unity Z flipped
    static readonly Vector3 AuroraSunDir = new Vector3(-0.74f, 0.54f, -0.40f).normalized; // Godot (-0.74,0.54,0.40) -> Unity Z flipped
    static readonly Vector3 RainFallDir = new Vector3(-0.34f, -1.0f, -0.06f).normalized; // Godot (-0.34,-1.0,0.06) -> Unity Z flipped

    static readonly Matrix4x4[] BatchBuf = new Matrix4x4[500];

    // 2026-11-24 (Claude Opus 5.5 · claude.ai, J accepted SR-71 rev 2): the SR-71 replaces the hero tank as the
    // showcase vehicle at runtime (play mode and builds only, so the scene file stays untouched). The tank keeps its
    // GameObject and lights (tests and stress instances still use it); only its renderers are switched off.
    // 11-24 J: moved toward the lake onto the road so V1 shows the whole aircraft. Blender (2,-50,0.36) yaw -70 deg -> Unity (x, z, y) mirror => position (2, y, -50), yaw +70 deg (Neon's frame).
    static readonly Vector3 SR71Pos = new Vector3(2f, 0.36f, -50f);
    const float SR71YawUnity = 70f;
    static readonly Vector3[] SR71WheelsLocal = { new Vector3(0f, 0f, -6.774f), new Vector3(2.55f, 0f, 4.026f), new Vector3(-2.55f, 0f, 4.026f) };
    GameObject sr71Instance;
    public GameObject HeroSR71 => sr71Instance;
    public Stage8DynamicFX DynamicFX => dynamicFX;
    public float AuroraTime => auroraTime;

    public void EnsureDynamicFX()
    {
        if (!Application.isPlaying || sr71Instance == null || dynamicFX != null) return;
        dynamicFX = GetComponent<Stage8DynamicFX>();
        if (dynamicFX == null) dynamicFX = gameObject.AddComponent<Stage8DynamicFX>();
        Shader srSh = sr71Shader != null ? sr71Shader : Shader.Find("Stage8F/SR71");
        Shader fsSh = fireSmokeShader != null ? fireSmokeShader : Shader.Find("Stage8F/FireSmoke");
        Shader ltSh = lightningShader != null ? lightningShader : Shader.Find("Stage8F/Lightning");
        dynamicFX.Initialize(sr71Instance, srSh, fsSh, ltSh);
    }

    public void SpawnFrozenLightning()
    {
        EnsureDynamicFX();
        if (dynamicFX != null) dynamicFX.SpawnFrozenLightning();
        PushShaderGlobals();
    }

    public void ClearFrozenLightning()
    {
        if (dynamicFX != null) dynamicFX.ClearFrozenLightning();
        PushShaderGlobals();
    }

    public void TriggerDeterministicLightningShowcase()
    {
        EnsureDynamicFX();
        if (dynamicFX != null) dynamicFX.TriggerDeterministicLightningShowcase();
        PushShaderGlobals();
    }

    public void SetAutoLightningEnabled(bool enabled)
    {
        EnsureDynamicFX();
        if (dynamicFX != null) dynamicFX.SetAutoLightningEnabled(enabled);
    }

    void Awake()
    {
        if (planarReflCam != null) planarReflCam.cameraType = CameraType.Reflection;
        if (Application.isPlaying) InstallSR71();
    }

    void InstallSR71()
    {
        if (sr71Instance != null) return;
        var prefab = Resources.Load<GameObject>("SR71_Blackbird");
        if (prefab == null) { Debug.LogError("[Stage8] SR-71 asset missing: Resources/SR71_Blackbird.glb"); return; }
        if (tankRoot != null)
        {
            foreach (var r in tankRoot.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
            foreach (var l in tankRoot.GetComponentsInChildren<Light>(true)) l.enabled = false;
            foreach (var c in tankRoot.GetComponentsInChildren<Collider>(true)) c.enabled = false;
        }
        var rot = Quaternion.Euler(0f, SR71YawUnity, 0f);
        var pos = SR71Pos;
        // Ground the wheels on the sculpted Part B terrain collider.
        Physics.SyncTransforms();
        float top = float.NegativeInfinity;
        foreach (var w in SR71WheelsLocal)
        {
            Vector3 wp = pos + rot * w;
            foreach (var h in Physics.RaycastAll(new Vector3(wp.x, 400f, wp.z), Vector3.down, 800f, ~0, QueryTriggerInteraction.Ignore))
                if (h.collider != null && (h.collider.name.StartsWith("Terrain_DesertChassis") || h.collider.name.StartsWith("Road_Network"))) top = Mathf.Max(top, h.point.y);
        }
        if (!float.IsNegativeInfinity(top)) pos.y = top - 0.03f;
        // Neon's scene converts glTF->Unity by negating Z (Stage8FGlbReader), glTFast negates X: the two frames differ by
        // a 180 deg turn about Y, so the glTFast-imported aircraft gets that extra turn to face the same way as in Blender.
        sr71Instance = Instantiate(prefab, pos, rot * Quaternion.Euler(0f, 180f, 0f), tankRoot != null ? tankRoot.transform.parent : transform);
        sr71Instance.name = "Hero_SR71";

        // Canopy glass: reuse Neon's tuned refractive look-dev glass shader (glTFast has no true transmission on URP).
        Material glassSrc = null;
        foreach (var r in FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (r.name.Contains("Ball_Glass") && r.sharedMaterial != null) { glassSrc = r.sharedMaterial; break; }
        Material glass = null;
        if (glassSrc != null)
        {
            glass = new Material(glassSrc) { name = "Mat_SR71_CanopyGlass_Unity" };
            if (glass.HasProperty("_Tint")) glass.SetColor("_Tint", new Color(0.46f, 0.54f, 0.62f));
            if (glass.HasProperty("_IsCanopyGlass")) glass.SetFloat("_IsCanopyGlass", 1f);
        }

        Shader srSh = sr71Shader != null ? sr71Shader : Shader.Find("Stage8F/SR71");
        var srMatCache = new System.Collections.Generic.Dictionary<string, Material>();
        Material ConvertSr71OpaqueMat(Material src)
        {
            string mName = src != null ? src.name : "Mat_SR71_Body";
            if (srMatCache.TryGetValue(mName, out var cached)) return cached;

            var m = new Material(srSh) { name = mName + "_Stage8F" };
            Color fallbackLin = new Color(0.00657f, 0.00694f, 0.00826f);
            float fallbackMet = 0.12f;
            float fallbackRgh = 0.62f;
            Color fallbackEmLin = Color.black;
            float fallbackEmEnergy = 0f;
            float wetEn = 1f;

            if (mName.Contains("CockpitInterior"))
            {
                fallbackLin = new Color(0.0100f, 0.0100f, 0.0116f);
                fallbackMet = 0f; fallbackRgh = 0.80f; wetEn = 0f;
            }
            else if (mName.Contains("GearMetal"))
            {
                fallbackLin = new Color(0.1473f, 0.1549f, 0.1626f);
                fallbackMet = 0.65f; fallbackRgh = 0.45f;
            }
            else if (mName.Contains("Tire"))
            {
                fallbackLin = new Color(0.00394f, 0.00394f, 0.00394f);
                fallbackMet = 0f; fallbackRgh = 0.90f;
            }
            else if (mName.Contains("MarkingRed"))
            {
                fallbackLin = new Color(0.3424f, 0.00719f, 0.00490f);
                fallbackMet = 0f; fallbackRgh = 0.70f;
            }
            else if (mName.Contains("DuctMetal"))
            {
                fallbackLin = new Color(0.00854f, 0.00785f, 0.00719f);
                fallbackMet = 0.75f; fallbackRgh = 0.42f;
            }
            else if (mName.Contains("NavRed"))
            {
                fallbackLin = new Color(0.80f, 0.05f, 0.04f);
                fallbackMet = 0f; fallbackRgh = 0.35f;
                fallbackEmLin = new Color(1.0f, 0.05f, 0.03f);
                fallbackEmEnergy = 1.5f;
            }
            else if (mName.Contains("NavGreen"))
            {
                fallbackLin = new Color(0.05f, 0.70f, 0.20f);
                fallbackMet = 0f; fallbackRgh = 0.35f;
                fallbackEmLin = new Color(0.05f, 1.0f, 0.25f);
                fallbackEmEnergy = 1.5f;
            }
            else if (mName.Contains("NavWhite"))
            {
                fallbackLin = new Color(0.90f, 0.90f, 0.90f);
                fallbackMet = 0f; fallbackRgh = 0.35f;
                fallbackEmLin = new Color(1.0f, 0.97f, 0.90f);
                fallbackEmEnergy = 1.5f;
            }

            Color baseCol = (src != null && src.HasProperty("baseColorFactor")) ? src.GetColor("baseColorFactor") : fallbackLin.gamma;
            float met = (src != null && src.HasProperty("metallicFactor")) ? src.GetFloat("metallicFactor") : fallbackMet;
            float rgh = (src != null && src.HasProperty("roughnessFactor")) ? src.GetFloat("roughnessFactor") : fallbackRgh;
            Color emCol = fallbackEmLin;
            float emEnergy = fallbackEmEnergy;
            if (src != null && src.HasProperty("emissiveFactor"))
            {
                Color srcEm = src.GetColor("emissiveFactor");
                if (srcEm.maxColorComponent > 0.01f)
                {
                    emCol = srcEm;
                    emEnergy = 1.0f;
                }
            }

            m.SetColor("_BaseColor", baseCol);
            m.SetFloat("_Metallic", met);
            m.SetFloat("_Roughness", Mathf.Clamp(rgh, 0.02f, 1.0f));
            m.SetColor("_EmissionColor", emCol);
            m.SetFloat("_EmissionEnergy", emEnergy);
            m.SetFloat("_WetEnabled", wetEn);
            m.SetFloat("_BeadScale", 1.85f);
            if (emEnergy > 0.01f && emCol.maxColorComponent > 0.01f)
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeIndirectEmission;

            srMatCache[mName] = m;
            return m;
        }

        int upgradedCount = 0;
        foreach (var r in sr71Instance.GetComponentsInChildren<Renderer>(true))
        {
            r.shadowCastingMode = ShadowCastingMode.On;
            var mats = r.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < mats.Length; i++)
            {
                var cur = mats[i];
                if (cur == null) continue;
                if (cur.name.StartsWith("Mat_SR71_CanopyGlass"))
                {
                    if (glass != null) { mats[i] = glass; changed = true; }
                }
                else if (srSh != null)
                {
                    mats[i] = ConvertSr71OpaqueMat(cur);
                    changed = true;
                    upgradedCount++;
                }
            }
            if (changed) r.sharedMaterials = mats;
            bool isGlass = false;
            foreach (var m in r.sharedMaterials)
            {
                if (m != null && ((m.shader != null && m.shader.name == "Stage8F/LookDevGlass") || m.name.Contains("CanopyGlass")))
                {
                    isGlass = true;
                    break;
                }
            }
            r.renderingLayerMask = isGlass ? 1u : (1u | (1u << 1));
        }
        foreach (var mf in sr71Instance.GetComponentsInChildren<MeshFilter>(true))
        {
            if (mf.sharedMesh == null || mf.GetComponent<Collider>() != null) continue;
            try { mf.gameObject.AddComponent<MeshCollider>().sharedMesh = mf.sharedMesh; } catch (Exception) { }
        }
        Debug.Log($"[Stage8] SR-71 installed at {pos} yaw {SR71YawUnity} (glass={(glass != null ? glassSrc.shader.name : "glTFast")}, opaque={upgradedCount}x {(srSh ? srSh.name : "glTFast")})");
        EnsureDynamicFX();
    }

    // 2026-11-24 (Claude Opus 5.5 · claude.ai, J: make it real-time like Godot): the rain-occlusion map is rebuilt
    // from the live scene whenever the weather or the tank count changes (Godot re-renders its RainOcclusionViewport
    // on the same events). Neon's baked map stays as the fallback and as the ground-height source.
    Texture2D bakedRainOcclusionTex;
    Texture2D runtimeRainOcclusionTex;

    public void RefreshRuntimeRainOcclusion(string reason)
    {
        if (!Application.isPlaying) return;
        if (bakedRainOcclusionTex == null) bakedRainOcclusionTex = staticRainOcclusionTex;
        var log = new System.Text.StringBuilder();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Texture2D tex = null;
        try { tex = Stage8RainOccRuntime.Build(bakedRainOcclusionTex, RainFallDir, runtimeRainOcclusionTex, log); }
        catch (Exception e) { log.Append("build exception: ").Append(e.Message); }
        sw.Stop();
        if (tex != null)
        {
            runtimeRainOcclusionTex = tex;
            staticRainOcclusionTex = tex;
            Shader.SetGlobalTexture("_Stage8RainOccTex", tex);
        }
        string ao = sr71Instance != null
            ? $" SR-71 area sky-AO runtime={Stage8RainOccRuntime.SampleAO(tex, sr71Instance.transform.position, 4f):F3} baked={Stage8RainOccRuntime.SampleAO(bakedRainOcclusionTex, sr71Instance.transform.position, 4f):F3};"
            : "";
        string msg = $"[Stage8] RainOcc runtime ({reason}): method={Stage8RainOccRuntime.LastMethod}, {sw.ElapsedMilliseconds} ms;{ao} {log}";
        Debug.Log(msg);
        Stage8RainOccRuntime.WriteDebug(tex, msg);
    }

    void OnEnable()
    {
        EnsurePlanarRT();
        ApplyState(currentState, forceProbeUpdate: Application.isPlaying);
        if (Application.isPlaying) RefreshRuntimeRainOcclusion("start");
    }

    void OnDisable()
    {
        if (planarReflRT != null)
        {
            if (planarReflCam) planarReflCam.targetTexture = null;
            DestroyImmediate(planarReflRT);
            planarReflRT = null;
        }
        Shader.SetGlobalFloat("_Stage8PlanarValid", 0f);
        Shader.SetGlobalFloat("_Stage8ClipEnabled", 0f);
    }

    void EnsurePlanarRT()
    {
        int rw = 960, rh = 540;
        if (planarReflRT == null || planarReflRT.width != rw || planarReflRT.height != rh)
        {
            if (planarReflRT != null) DestroyImmediate(planarReflRT);
            planarReflRT = new RenderTexture(rw, rh, 16, RenderTextureFormat.DefaultHDR)
            {
                name = "Stage8F_PlanarRefl",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false
            };
            planarReflRT.Create();
        }
        if (planarReflCam != null)
        {
            planarReflCam.enabled = false;
            planarReflCam.targetTexture = planarReflRT;
        }
    }

    public Camera GetActiveCamera()
    {
        if (activeCamIndex == -1 && freeCamera != null) return freeCamera;
        if (presetCameras != null && presetCameras.Length > 0)
        {
            int idx = Mathf.Clamp(activeCamIndex < 0 ? 0 : activeCamIndex, 0, presetCameras.Length - 1);
            if (presetCameras[idx] != null) return presetCameras[idx];
        }
        return Camera.main;
    }

    public void SelectCamera(int idx)
    {
        activeCamIndex = idx;
        if (presetCameras != null)
        {
            for (int i = 0; i < presetCameras.Length; i++)
                if (presetCameras[i] != null)
                    presetCameras[i].enabled = (i == idx);
        }
        if (freeCamera != null)
            freeCamera.enabled = (idx == -1);
        var active = GetActiveCamera();
        if (active != null)
            Shader.SetGlobalVector("_Stage8ActiveCamPos", active.transform.position);
    }

    public void SetState(string state)
    {
        string s = string.IsNullOrEmpty(state) ? "noon" : state.ToLowerInvariant();
        if (s == "target" || s == "initial") s = "noon";
        if (s == "rain_after")
        {
            currentState = "rain";
            freezeRipples = true;
        }
        else
        {
            currentState = (s == "rain" || s == "aurora") ? s : "noon";
            freezeRipples = false;
        }
        ApplyState(currentState, forceProbeUpdate: true);
        RefreshRuntimeRainOcclusion("state " + currentState);
    }

    public void ToggleFreezeRain()
    {
        freezeRipples = !freezeRipples;
        ApplyState(currentState, forceProbeUpdate: false);
    }

    public void SetStressTankCount(int count)
    {
        stressTankCount = Mathf.Clamp(count, 1, 500);
        RefreshRuntimeRainOcclusion("tanks " + stressTankCount);
    }

    public void SetQualityIndex(int idx)
    {
        qualityIndex = Mathf.Clamp(idx, 0, 2);
        var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        if (urp != null)
        {
            urp.msaaSampleCount = qualityIndex >= 2 ? 4 : (qualityIndex == 1 ? 2 : 1);
            urp.shadowDistance = qualityIndex >= 2 ? 1100f : (qualityIndex == 1 ? 820f : 520f);
            urp.renderScale = 1.0f;
        }
        ApplyState(currentState, forceProbeUpdate: false);
    }

    public void ApplyState(string state, bool forceProbeUpdate)
    {
        if (skyboxMaterial != null)
            RenderSettings.skybox = skyboxMaterial;
        if (postVolume != null && postVolume.sharedProfile != null)
        {
            // Keep volume active
            postVolume.enabled = true;
        }

        bool isRain = state == "rain";
        bool isAurora = state == "aurora";
        bool rainMotion = isRain && !freezeRipples;

        currentRainIntensity = rainMotion ? 1.0f : (isRain ? 0.0f : 0.0f);
        currentWetness = isRain ? 1.0f : 0.0f;
        currentPuddleLevel = isRain ? 1.0f : 0.0f;
        currentMesopic = isRain ? 0.14f : (isAurora ? 0.62f : 0.0f);

        if (rainFlowTime < 0.01f && isRain) rainFlowTime = 2.4f;
        if (rippleTime < 0.01f && isRain) rippleTime = 2.4f;

        Vector3 sunDir = isRain ? RainSunDir : (isAurora ? AuroraSunDir : NoonSunDir);
        Color sunCol = isRain ? new Color(0.86f, 0.91f, 0.98f) : (isAurora ? new Color(0.40f, 0.68f, 1.0f) : new Color(1.0f, 0.935f, 0.875f));
        float sunEnergy = isRain ? 0.88f : (isAurora ? 0.22f : 2.55f);

        if (sunLight != null)
        {
            sunLight.transform.rotation = Quaternion.LookRotation(-sunDir, Vector3.up);
            sunLight.color = sunCol;
            sunLight.intensity = sunEnergy;
            sunLight.shadowBias = 0.035f;
            sunLight.shadowNormalBias = 0.28f;
            sunLight.shadowStrength = isRain ? 0.28f : (isAurora ? 0.16f : 0.90f);
        }

        if (skyboxMaterial != null)
        {
            if (isRain)
            {
                skyboxMaterial.SetColor("_SkyZenith", new Color(0.036f, 0.048f, 0.068f));
                skyboxMaterial.SetColor("_SkyMid", new Color(0.125f, 0.155f, 0.195f));
                skyboxMaterial.SetColor("_SkyHorizon", new Color(0.29f, 0.34f, 0.40f));
                skyboxMaterial.SetColor("_SkyGround", new Color(0.18f, 0.21f, 0.26f));
                skyboxMaterial.SetFloat("_CloudCoverage", 0.88f);
                skyboxMaterial.SetFloat("_AuroraIntensity", 0.0f);
                skyboxMaterial.SetFloat("_SunDiscStrength", 0.0f);
                skyboxMaterial.SetFloat("_SkyExposure", 1.0f);
            }
            else if (isAurora)
            {
                skyboxMaterial.SetColor("_SkyZenith", new Color(0.004f, 0.012f, 0.042f));
                skyboxMaterial.SetColor("_SkyMid", new Color(0.010f, 0.032f, 0.092f));
                skyboxMaterial.SetColor("_SkyHorizon", new Color(0.022f, 0.062f, 0.148f));
                skyboxMaterial.SetColor("_SkyGround", new Color(0.04f, 0.05f, 0.09f));
                skyboxMaterial.SetFloat("_CloudCoverage", 0.0f);
                skyboxMaterial.SetFloat("_AuroraIntensity", 1.0f);
                skyboxMaterial.SetFloat("_SunDiscStrength", 0.0f);
                skyboxMaterial.SetFloat("_SkyExposure", 1.0f);
            }
            else
            {
                skyboxMaterial.SetColor("_SkyZenith", new Color(0.10f, 0.25f, 0.65f));
                skyboxMaterial.SetColor("_SkyMid", new Color(0.26f, 0.49f, 0.86f));
                skyboxMaterial.SetColor("_SkyHorizon", new Color(0.74f, 0.81f, 0.91f));
                skyboxMaterial.SetColor("_SkyGround", new Color(0.56f, 0.24f, 0.14f));
                skyboxMaterial.SetFloat("_CloudCoverage", 0.22f);
                skyboxMaterial.SetFloat("_AuroraIntensity", 0.0f);
                skyboxMaterial.SetFloat("_SunDiscStrength", 1.0f);
                skyboxMaterial.SetFloat("_SkyExposure", 1.0f);
            }
        }

        // Physical Skybox Ambient SH & Reflection IBL driven directly by current weather sky
        RenderSettings.ambientMode = AmbientMode.Skybox;
        RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
        RenderSettings.ambientIntensity = isAurora ? 0.72f : (isRain ? 0.96f : 1.02f);
        RenderSettings.reflectionIntensity = 1.0f;

        // Volume Post Processing (Unity 6.7 native AgX Tonemapping + Surface Cache GI)
        Shader.SetGlobalFloat("_Stage8UseNativeAgX", optFilmicPost ? 1f : 0f);
        if (postVolume != null && postVolume.sharedProfile != null)
        {
            if (postVolume.sharedProfile.TryGet<Tonemapping>(out var tm))
            {
                tm.active = optFilmicPost;
                tm.mode.Override(TonemappingMode.AgX);
            }
            if (postVolume.sharedProfile.TryGet<ColorAdjustments>(out var ca))
            {
                bool isNoon = !isRain && !isAurora;
                ca.active = true;
                ca.postExposure.Override(isAurora ? -0.04f : (isRain ? 0.04f : 0.14f));
                ca.contrast.Override(optFilmicPost ? (isAurora ? 8f : (isRain ? 6f : 5f)) : 0f);
                ca.saturation.Override(isNoon ? -4f : (isRain ? -4f : 0f));
                ca.colorFilter.Override(Color.white);
            }
            if (postVolume.sharedProfile.TryGet<Bloom>(out var bloom))
            {
                bloom.active = optFilmicPost;
                bloom.threshold.Override(isAurora ? 0.88f : (isRain ? 1.15f : 1.18f));
                bloom.intensity.Override(isAurora ? 0.34f : (isRain ? 0.16f : 0.14f));
                bloom.scatter.Override(0.62f);
            }
            if (postVolume.sharedProfile.TryGet<SurfaceCacheGIVolumeOverride>(out var scgi))
            {
                scgi.active = true;
                scgi.enabled.Override(optSurfaceCacheGI);
                scgi.ApplyPreset(qualityIndex >= 2
                    ? SurfaceCacheGIVolumeOverride.PresetQuality.High
                    : (qualityIndex == 1
                        ? SurfaceCacheGIVolumeOverride.PresetQuality.Medium
                        : SurfaceCacheGIVolumeOverride.PresetQuality.Low));
                scgi.intensity.Override(1.0f);
                scgi.volumeSize.Override(128f);
                scgi.volumeCascadeCount.Override(4);
                scgi.volumeDistanceFallback.Override(true);
                scgi.lightTransportRenderingLayerMask.Override(1u << 1);
            }
        }

        // Night Lights (Aurora Tank SpotLights & Soft-Shadow LookDev Emissive)
        float nightStrength = isAurora ? 1.65f : 0.0f;
        if (headlightLeft != null)
        {
            headlightLeft.enabled = isAurora;
            headlightLeft.range = 95f;
            headlightLeft.intensity = isAurora ? 380f : 0f;
        }
        if (headlightRight != null)
        {
            headlightRight.enabled = isAurora;
            headlightRight.range = 95f;
            headlightRight.intensity = isAurora ? 380f : 0f;
        }
        if (sr71Instance != null)
        {
            // 2026-11-24 (Claude Opus 5.5 · claude.ai): the SR-71 is the hero vehicle; the hidden tank's headlights stay off.
            if (headlightLeft != null) { headlightLeft.enabled = false; headlightLeft.intensity = 0f; }
            if (headlightRight != null) { headlightRight.enabled = false; headlightRight.intensity = 0f; }
        }
        if (tankHeadlightMaterial != null)
            tankHeadlightMaterial.SetFloat("_EmissiveStrength", isAurora ? 14.0f : 1.1f);
        if (lookdevEmissiveMaterial != null)
        {
            float emEnergy = isAurora ? 13.5f : (isRain ? 4.8f : 4.5f);
            lookdevEmissiveMaterial.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeIndirectEmission;
            lookdevEmissiveMaterial.SetColor("_EmissionColor", new Color(1.0f, 0.72f, 0.30f, 1f) * emEnergy);
            lookdevEmissiveMaterial.SetFloat("_EmissionEnergy", 1.0f);
        }
        if (lookdevEmissiveLight != null)
        {
            lookdevEmissiveLight.enabled = true;
            lookdevEmissiveLight.color = new Color(1.0f, 0.74f, 0.34f);
            lookdevEmissiveLight.intensity = isAurora ? 28f : (isRain ? 2.2f : 0.45f);
            lookdevEmissiveLight.range = 18f;
        }

        // Weather Particles / Canopies (analytical cloud transmittance in shaders replaces hard binary cutout cloud canopy)
        if (cloudShadowCanopy != null)
            cloudShadowCanopy.SetActive(false);
        if (rainParticlesGo != null)
            rainParticlesGo.SetActive(rainMotion);
        if (rainSplashesGo != null)
            rainSplashesGo.SetActive(rainMotion);
        if (rainCurtainsGo != null)
        {
            rainCurtainsGo.SetActive(rainMotion);
            SnapRainCurtainsToCamera(GetActiveCamera());
        }

        // Procedural cloud coverage & storm break globals
        Shader.SetGlobalFloat("_Stage8CloudCoverage", isRain ? 0.88f : (isAurora ? 0.0f : 0.22f));
        Shader.SetGlobalFloat("_Stage8CloudBreakStrength", isRain ? 1.0f : 0.0f);
        Shader.SetGlobalVector("_Stage8CloudBreakCenterXZ", new Vector4(115f, 230f, 125f, 0f));

        // Volumetric & Rayleigh Depth Fog Shader Globals (convert sRGB Godot colors -> Linear for shader SetGlobalVector!)
        static Vector4 LinFog(float r, float g, float b, float a)
        {
            Color c = new Color(r, g, b).linear;
            return new Vector4(c.r, c.g, c.b, a);
        }
        float heavy = optHeavyAtmos ? 1.0f : 0.42f;
        int steps = qualityIndex >= 2 ? 22 : (qualityIndex == 1 ? 16 : 10);
        Shader.SetGlobalFloat("_Stage8VolFogEnabled", 1f);
        if (isRain)
        {
            Shader.SetGlobalVector("_Stage8VolFogParams", new Vector4(0.00078f * heavy, 560f, 0.49f, steps));
            Shader.SetGlobalVector("_Stage8VolFogColor", new Vector4(0.21f, 0.26f, 0.32f, 1.18f * heavy));
            Shader.SetGlobalVector("_Stage8GroundFogParams", new Vector4(0.00084f * heavy, 12.5f, -1.65f, 140f));
            Shader.SetGlobalVector("_Stage8GroundFogColor", new Vector4(0.18f, 0.22f, 0.28f, 0.36f * heavy));
            Shader.SetGlobalVector("_Stage8DepthFogParams", new Vector4(0.00132f * heavy, 105f, 0f, 1.0f));
            Shader.SetGlobalVector("_Stage8DepthFogColor", new Vector4(0.28f, 0.33f, 0.39f, 0.48f * heavy));
            Shader.SetGlobalVector("_Stage8HorizonFogColor", new Vector4(0.28f, 0.33f, 0.39f, 1.0f)); // Matches EvalSkyRain linear horizonMist
        }
        else if (isAurora)
        {
            Shader.SetGlobalVector("_Stage8VolFogParams", new Vector4(0.00050f * heavy, 720f, 0.42f, steps));
            Shader.SetGlobalVector("_Stage8VolFogColor", new Vector4(0.018f, 0.056f, 0.142f, 0.48f));
            Shader.SetGlobalVector("_Stage8GroundFogParams", new Vector4(0.00105f * heavy, 15.0f, -1.65f, 180f));
            Shader.SetGlobalVector("_Stage8GroundFogColor", new Vector4(0.022f, 0.068f, 0.152f, 0.30f));
            Shader.SetGlobalVector("_Stage8DepthFogParams", new Vector4(0.00088f * heavy, 110f, 0f, 1.0f));
            Shader.SetGlobalVector("_Stage8DepthFogColor", new Vector4(0.022f, 0.062f, 0.148f, 0.78f));
            Shader.SetGlobalVector("_Stage8HorizonFogColor", new Vector4(0.022f, 0.062f, 0.148f, 1.0f)); // Matches EvalSkyAurora linear horizonNight
        }
        else
        {
            Shader.SetGlobalVector("_Stage8VolFogParams", new Vector4(0.00026f * heavy, 760f, 0.45f, steps));
            Shader.SetGlobalVector("_Stage8VolFogColor", LinFog(0.78f, 0.85f, 0.95f, 1.12f * heavy));
            Shader.SetGlobalVector("_Stage8GroundFogParams", new Vector4(0.00042f * heavy, 11.5f, -1.65f, 260f));
            Shader.SetGlobalVector("_Stage8GroundFogColor", LinFog(0.84f, 0.84f, 0.87f, 0.0f));
            Shader.SetGlobalVector("_Stage8DepthFogParams", new Vector4(0.72f * (optHeavyAtmos ? 1f : 0.35f), 165f, 1020f, 0.96f));
            Shader.SetGlobalVector("_Stage8DepthFogColor", LinFog(0.70f, 0.80f, 0.89f, 0.0f));
            Shader.SetGlobalVector("_Stage8HorizonFogColor", LinFog(0.74f, 0.81f, 0.91f, 1.0f)); // Matches EvalSkyNoon _SkyHorizon.linear
        }

        Vector3 hlL = headlightLeft ? headlightLeft.transform.position : new Vector3(8.5f, 1.2f, -49.8f);
        Vector3 hlR = headlightRight ? headlightRight.transform.position : new Vector3(8.5f, 1.2f, -49.8f);
        Vector3 hlD = headlightLeft ? headlightLeft.transform.forward : Vector3.right;
        if (sr71Instance != null) { hlL = new Vector3(0f, -10000f, 0f); hlR = hlL; }   // no fog cone from the hidden tank
        Vector3 emP = lookdevEmissiveLight ? lookdevEmissiveLight.transform.position : new Vector3(45.57f, 1.02f, -37.6f);
        Shader.SetGlobalVector("_Stage8FogHeadlightPosL", hlL);
        Shader.SetGlobalVector("_Stage8FogHeadlightPosR", hlR);
        Shader.SetGlobalVector("_Stage8FogHeadlightDir", hlD);
        Shader.SetGlobalVector("_Stage8FogEmissivePos", new Vector4(emP.x, emP.y, emP.z, nightStrength));

        if (Application.isPlaying)
        {
            EnsureDynamicFX();
            if (dynamicFX != null)
                dynamicFX.UpdateFX(0f, currentState, sunLight);
        }

        PushShaderGlobals();

        DynamicGI.UpdateEnvironment();
        if (forceProbeUpdate)
        {
            if (globalSkyProbe != null) globalSkyProbe.RenderProbe();
            if (lookdevReflectionProbe != null) lookdevReflectionProbe.RenderProbe();
        }
    }

    void PushShaderGlobals()
    {
        float modeF = currentState == "rain" ? 1f : (currentState == "aurora" ? 2f : 0f);
        bool rainMoving = currentState == "rain" && !freezeRipples;

        Shader.SetGlobalFloat("_Stage8WeatherMode", modeF);
        Shader.SetGlobalFloat("_Stage8RainIntensity", currentRainIntensity);
        Shader.SetGlobalFloat("_Stage8Wetness", currentWetness);
        Shader.SetGlobalFloat("_Stage8PuddleLevel", currentPuddleLevel);
        Shader.SetGlobalFloat("_Stage8RainFlowTime", rainFlowTime);
        Shader.SetGlobalFloat("_Stage8RippleTime", rippleTime);
        Shader.SetGlobalFloat("_Stage8RainMotionActive", rainMoving ? 1f : 0f);
        Shader.SetGlobalFloat("_Stage8MesopicFactor", currentMesopic);
        Shader.SetGlobalFloat("_Stage8SunSpecularScale", currentState == "aurora" ? 0.20f : (currentState == "rain" ? 0.08f : 1.0f));
        Shader.SetGlobalVector("_Stage8TankBasePosWS", tankRoot ? (Vector4)tankRoot.transform.position : new Vector4(8.5f, 0.39f, -49.8f, 1f));
        Shader.SetGlobalVector("_Stage8RainDirWorld", RainFallDir);
        Shader.SetGlobalFloat("_Stage8PuddleTime", rainFlowTime);
        Shader.SetGlobalFloat("_Stage8MicroNormalStrength", 1.0f);
        Shader.SetGlobalFloat("_Stage8ShadowSoftness", currentState == "rain" ? 5.8f : (currentState == "aurora" ? 5.2f : 3.2f));
        Shader.SetGlobalFloat("_Stage8ShadowTaps", qualityIndex == 0 ? 6f : 16f);
        Shader.SetGlobalFloat("_Stage8OptMicroOptics", optMicroOptics ? 1f : 0f);
        Shader.SetGlobalFloat("_Stage8OptSeamBevel", optSeamBevel ? 1f : 0f);
        Shader.SetGlobalFloat("_Stage8OptHeavyAtmos", optHeavyAtmos ? 1f : 0f);
        Shader.SetGlobalVector("_Stage8SkyBreakDir", RainSunDir);
        Shader.SetGlobalFloat("_Stage8AuroraTime", auroraTime);
        Shader.SetGlobalFloat("_Stage8LightningFlash", dynamicFX != null ? dynamicFX.LightningFlash : 0f);
        var activeCam = GetActiveCamera();
        if (activeCam != null)
            Shader.SetGlobalVector("_Stage8ActiveCamPos", activeCam.transform.position);
        PushRainDynamicLights(activeCam != null ? activeCam.transform.position : Vector3.zero);

        if (staticRainOcclusionTex != null)
        {
            Shader.SetGlobalTexture("_Stage8RainOccTex", staticRainOcclusionTex);
            Shader.SetGlobalVector("_Stage8RainOccRect", new Vector4(-110f, -110f, 1f / 220f, 1f / 220f));
            Shader.SetGlobalVector("_Stage8RainOccYRange", new Vector4(120f, 140f, 1f, 0.18f));
        }
        else
        {
            Shader.SetGlobalVector("_Stage8RainOccYRange", Vector4.zero);
        }

        if (terrainHeightTex != null)
        {
            Shader.SetGlobalTexture("_Stage8TerrainHeightTex", terrainHeightTex);
            Shader.SetGlobalVector("_Stage8TerrainHeightRect", new Vector4(-260f, -180f, 1f / 520f, 1f / 860f));
            Shader.SetGlobalFloat("_Stage8HasTerrainHeight", 1f);
        }
        else
        {
            Shader.SetGlobalFloat("_Stage8HasTerrainHeight", 0f);
        }

        if (sceneData != null)
        {
            if (grassMaterial != null) grassMaterial.enableInstancing = true;
            if (talusMaterial != null) talusMaterial.enableInstancing = true;
            if (microPebbleMaterial != null) microPebbleMaterial.enableInstancing = true;
        }
    }

    void PushRainDynamicLights(Vector3 camPos)
    {
        for (int i = 0; i < 6; i++)
        {
            rainLightPosArr[i] = Vector4.zero;
            rainLightColArr[i] = Vector4.zero;
        }
        for (int i = 0; i < 4; i++)
            boltCloudDirArr[i] = Vector4.zero;

        if (currentState == "rain")
        {
            if (dynamicFX != null && dynamicFX.FireLight != null && dynamicFX.FireLight.enabled)
            {
                Vector3 fp = dynamicFX.FireLight.transform.position;
                rainLightPosArr[0] = new Vector4(fp.x, fp.y, fp.z, 1f / 34f);
                float fmul = 4.2f * Mathf.Clamp(dynamicFX.FireLight.intensity / 44f, 0.4f, 1.8f);
                rainLightColArr[0] = new Vector4(1.0f * fmul, 0.42f * fmul, 0.07f * fmul, 0.72f);
            }
            if (lookdevEmissiveLight != null && lookdevEmissiveLight.enabled)
            {
                Vector3 bp = lookdevEmissiveLight.transform.position;
                rainLightPosArr[1] = new Vector4(bp.x, bp.y, bp.z, 1f / 20f);
                rainLightColArr[1] = new Vector4(2.8f, 1.95f, 0.65f, 0.65f);
            }
            if (dynamicFX != null)
            {
                dynamicFX.FillRainLights(rainLightPosArr, rainLightColArr);
                dynamicFX.FillBoltCloudDirs(camPos, boltCloudDirArr);
            }
        }
        Shader.SetGlobalVectorArray("_Stage8RainLightPos", rainLightPosArr);
        Shader.SetGlobalVectorArray("_Stage8RainLightCol", rainLightColArr);
        Shader.SetGlobalVectorArray("_Stage8BoltCloudDirs", boltCloudDirArr);
    }

    void Update()
    {
        if (Application.isPlaying)
        {
            EnsureDynamicFX();
            auroraTime += Time.deltaTime;
            if (currentState == "rain" && !freezeRipples)
            {
                rainFlowTime += Time.deltaTime;
                rippleTime += Time.deltaTime;
            }
            if (dynamicFX != null)
                dynamicFX.UpdateFX(Time.deltaTime, currentState, sunLight);
        }
        PushShaderGlobals();
        RenderInstancedDetailsAndTanks();
    }

    void SnapRainCurtainsToCamera(Camera cam)
    {
        if (cam == null) return;
        if (rainCurtainsGo != null && rainCurtainsGo.activeSelf)
        {
            rainCurtainsGo.transform.SetPositionAndRotation(
                cam.transform.position,
                Quaternion.FromToRotation(Vector3.up, -RainFallDir));
        }
        if (rainParticlesGo != null && rainParticlesGo.activeSelf)
        {
            Vector3 cp = cam.transform.position;
            rainParticlesGo.transform.position = new Vector3(cp.x, Mathf.Max(cp.y + 18f, 34f), cp.z);
        }
    }

    void LateUpdate()
    {
        var cam = GetActiveCamera();
        if (cam != null)
        {
            Shader.SetGlobalVector("_Stage8ActiveCamPos", cam.transform.position);
            SnapRainCurtainsToCamera(cam);
            RenderPlanarReflectionForCamera(cam);
        }
    }

    public void RenderPlanarReflectionNow(Camera srcCam)
    {
        EnsurePlanarRT();
        if (srcCam != null)
            Shader.SetGlobalVector("_Stage8ActiveCamPos", srcCam.transform.position);
        SnapRainCurtainsToCamera(srcCam);
        RenderPlanarReflectionForCamera(srcCam);
    }

    public void RenderInstancedNow()
    {
        RenderInstancedDetailsAndTanks();
    }

    void RenderPlanarReflectionForCamera(Camera srcCam)
    {
        if (planarReflCam == null || srcCam == null) return;
        EnsurePlanarRT();

        const float waterY = -1.65f;
        Transform st = srcCam.transform;
        Vector3 p = st.position;
        Vector3 f = st.forward;
        Vector3 u = st.up;

        // Rigid mirror transform across y = waterY preserving det = +1 (no negative scale / GL.invertCulling needed)
        Vector3 rp = new Vector3(p.x, 2f * waterY - p.y, p.z);
        Vector3 rf = new Vector3(f.x, -f.y, f.z);
        Vector3 ru = new Vector3(-u.x, u.y, -u.z);

        planarReflCam.transform.position = rp;
        planarReflCam.transform.rotation = Quaternion.LookRotation(rf, ru);
        planarReflCam.fieldOfView = Mathf.Min(155f, srcCam.fieldOfView + 12f);
        planarReflCam.aspect = srcCam.aspect;
        planarReflCam.nearClipPlane = srcCam.nearClipPlane;
        planarReflCam.farClipPlane = srcCam.farClipPlane;

        Shader.SetGlobalFloat("_Stage8ClipEnabled", 1f);
        Shader.SetGlobalFloat("_Stage8ClipY", waterY - 0.35f);

        planarReflCam.Render();

        Shader.SetGlobalFloat("_Stage8ClipEnabled", 0f);
        Matrix4x4 proj = planarReflCam.projectionMatrix;
        Matrix4x4 vp = proj * planarReflCam.worldToCameraMatrix;
        Shader.SetGlobalMatrix("_Stage8PlanarVP", vp);
        Shader.SetGlobalTexture("_Stage8PlanarReflTex", planarReflRT);
        Shader.SetGlobalFloat("_Stage8PlanarValid", 1f);
    }

    void RenderInstancedDetailsAndTanks()
    {
        if (sceneData == null) return;

        DrawInstancedMultiSubmesh(oasisBushMesh, oasisBushMaterials, sceneData.oasisBushMatrices, ShadowCastingMode.On, true);
        DrawInstancedMultiSubmesh(aridScrubMesh, aridScrubMaterials, sceneData.aridScrubMatrices, ShadowCastingMode.On, true);
        DrawInstancedBatch(grassMesh, grassMaterial, sceneData.grassMatrices, ShadowCastingMode.Off, true);
        DrawInstancedBatch(talusMesh, talusMaterial, sceneData.talusMatrices, ShadowCastingMode.On, true);
        DrawInstancedBatch(microPebbleMesh, microPebbleMaterial, sceneData.microPebbleMatrices, ShadowCastingMode.Off, true);

        int extraTanks = Mathf.Clamp(stressTankCount - 1, 0, sceneData.stressTankMatrices != null ? sceneData.stressTankMatrices.Length : 0);
        if (extraTanks > 0 && stressTankMesh != null && stressTankMaterials != null)
        {
            int count = Mathf.Min(extraTanks, sceneData.stressTankMatrices.Length);
            Array.Copy(sceneData.stressTankMatrices, 0, BatchBuf, 0, count);
            for (int sm = 0; sm < Mathf.Min(stressTankMesh.subMeshCount, stressTankMaterials.Length); sm++)
            {
                if (stressTankMaterials[sm] == null) continue;
                var rp = new RenderParams(stressTankMaterials[sm])
                {
                    shadowCastingMode = ShadowCastingMode.On,
                    receiveShadows = true
                };
                Graphics.RenderMeshInstanced(rp, stressTankMesh, sm, BatchBuf, count);
            }
        }
    }

    void DrawInstancedBatch(Mesh mesh, Material mat, Matrix4x4[] matrices, ShadowCastingMode cast, bool recv)
    {
        if (mesh == null || mat == null || matrices == null || matrices.Length == 0) return;
        var rp = new RenderParams(mat)
        {
            shadowCastingMode = cast,
            receiveShadows = recv
        };
        int offset = 0;
        while (offset < matrices.Length)
        {
            int n = Mathf.Min(matrices.Length - offset, BatchBuf.Length);
            Array.Copy(matrices, offset, BatchBuf, 0, n);
            Graphics.RenderMeshInstanced(rp, mesh, 0, BatchBuf, n);
            offset += n;
        }
    }

    void DrawInstancedMultiSubmesh(Mesh mesh, Material[] mats, Matrix4x4[] matrices, ShadowCastingMode cast, bool recv)
    {
        if (mesh == null || mats == null || mats.Length == 0 || matrices == null || matrices.Length == 0) return;
        for (int sm = 0; sm < Mathf.Min(mesh.subMeshCount, mats.Length); sm++)
        {
            if (mats[sm] == null) continue;
            var rp = new RenderParams(mats[sm]) { shadowCastingMode = cast, receiveShadows = recv };
            int offset = 0;
            while (offset < matrices.Length)
            {
                int n = Mathf.Min(matrices.Length - offset, BatchBuf.Length);
                Array.Copy(matrices, offset, BatchBuf, 0, n);
                Graphics.RenderMeshInstanced(rp, mesh, sm, BatchBuf, n);
                offset += n;
            }
        }
    }
}
