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
    static readonly Bounds LakeCullBounds = new Bounds(new Vector3(-11f, -1.65f, -6.7f), new Vector3(96f, 10f, 96f));
    readonly Plane[] frustumPlanes = new Plane[6];
    Vector3 lastPlanarCamPos = new Vector3(float.NaN, 0f, 0f);
    Quaternion lastPlanarCamRot = Quaternion.identity;
    string lastPlanarState = "";
    float lastPlanarLightning = -1f;
    int planarFrameCounter = 0;

    Stage8FSceneData cachedChunkSource;
    Matrix4x4[][] oasisBushChunks, aridScrubChunks, grassChunks, talusChunks, microPebbleChunks;
    Matrix4x4[] cachedStressTankChunk;
    int cachedStressTankChunkCount = 0;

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
        dynamicFX.Initialize(sr71Instance, sceneData, srSh, fsSh, ltSh);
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
        if (planarReflCam != null)
        {
            planarReflCam.cameraType = CameraType.Reflection;
            planarReflCam.cullingMask &= ~((1 << Stage8Layers.FX) | (1 << Stage8Layers.Water));
            var uac = planarReflCam.GetUniversalAdditionalCameraData();
            if (uac != null)
            {
                uac.renderShadows = false;
                uac.renderPostProcessing = false;
                uac.requiresColorOption = CameraOverrideOption.Off;
                uac.requiresDepthOption = CameraOverrideOption.Off;
                uac.antialiasing = AntialiasingMode.None;
            }
            if (planarReflCam.GetComponent<Stage8SkipPostPasses>() == null)
                planarReflCam.gameObject.AddComponent<Stage8SkipPostPasses>();
        }
        if (Application.isPlaying) InstallSR71();
    }

    void InstallSR71()
    {
        if (sr71Instance != null || sceneData == null || !sceneData.heroVehicle.enabled) return;
        var hv = sceneData.heroVehicle;
        var prefab = Resources.Load<GameObject>(hv.resourceName);
        if (prefab == null) { Debug.LogError($"[Stage8] Hero vehicle asset missing: Resources/{hv.resourceName}"); return; }
        if (hv.hideLegacyHeroTank && tankRoot != null)
        {
            foreach (var r in tankRoot.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
            foreach (var l in tankRoot.GetComponentsInChildren<Light>(true)) l.enabled = false;
            foreach (var c in tankRoot.GetComponentsInChildren<Collider>(true)) c.enabled = false;
        }
        var rot = Quaternion.Euler(0f, hv.yawDeg, 0f);
        sr71Instance = Instantiate(prefab, hv.position, rot, tankRoot != null ? tankRoot.transform.parent : transform);
        sr71Instance.name = "Hero_SR71";

        // Compute wheel contact points directly from instantiated lowest mesh vertices
        float minLocalY = float.MaxValue;
        var filters = sr71Instance.GetComponentsInChildren<MeshFilter>(true);
        var rootInv = sr71Instance.transform.worldToLocalMatrix;
        foreach (var mf in filters)
        {
            if (mf.sharedMesh == null) continue;
            var m2r = rootInv * mf.transform.localToWorldMatrix;
            foreach (var v in mf.sharedMesh.vertices)
            {
                float y = m2r.MultiplyPoint3x4(v).y;
                if (y < minLocalY) minLocalY = y;
            }
        }
        Vector3 sumA = Vector3.zero, sumB = Vector3.zero, sumC = Vector3.zero;
        int cntA = 0, cntB = 0, cntC = 0;
        if (minLocalY < float.MaxValue)
        {
            foreach (var mf in filters)
            {
                if (mf.sharedMesh == null) continue;
                var m2r = rootInv * mf.transform.localToWorldMatrix;
                foreach (var v in mf.sharedMesh.vertices)
                {
                    Vector3 lv = m2r.MultiplyPoint3x4(v);
                    if (lv.y > minLocalY + 0.08f) continue;
                    if (lv.z < 0f) { sumA += lv; cntA++; }
                    else if (lv.x >= 0f) { sumB += lv; cntB++; }
                    else { sumC += lv; cntC++; }
                }
            }
        }
        var contactPts = new System.Collections.Generic.List<Vector3>(3);
        if (cntA > 0) contactPts.Add(sumA / cntA);
        if (cntB > 0) contactPts.Add(sumB / cntB);
        if (cntC > 0) contactPts.Add(sumC / cntC);
        if (contactPts.Count == 0) contactPts.Add(Vector3.zero);

        Physics.SyncTransforms();
        float top = float.NegativeInfinity;
        foreach (var w in contactPts)
        {
            Vector3 wp = hv.position + rot * w;
            foreach (var h in Physics.RaycastAll(new Vector3(wp.x, 400f, wp.z), Vector3.down, 800f, Stage8Layers.GroundMask, QueryTriggerInteraction.Ignore))
                if (h.collider != null) top = Mathf.Max(top, h.point.y);
        }
        if (!float.IsNegativeInfinity(top))
        {
            Vector3 grounded = hv.position;
            grounded.y = top - 0.03f;
            sr71Instance.transform.position = grounded;
        }

        var bindingMap = new System.Collections.Generic.Dictionary<string, Material>(System.StringComparer.Ordinal);
        if (sceneData.sr71MaterialBindings != null)
        {
            foreach (var b in sceneData.sr71MaterialBindings)
                if (!string.IsNullOrEmpty(b.name) && b.material != null && !bindingMap.ContainsKey(b.name))
                    bindingMap[b.name] = b.material;
        }

        int boundCount = 0;
        foreach (var r in sr71Instance.GetComponentsInChildren<Renderer>(true))
        {
            r.gameObject.layer = Stage8Layers.Solid;
            r.shadowCastingMode = ShadowCastingMode.On;
            var mats = r.sharedMaterials;
            bool changed = false;
            bool isGlass = false;
            for (int i = 0; i < mats.Length; i++)
            {
                var cur = mats[i];
                if (cur == null) continue;
                string key = cur.name.EndsWith(" (Instance)") ? cur.name.Substring(0, cur.name.Length - " (Instance)".Length) : cur.name;
                if (bindingMap.TryGetValue(key, out var boundMat))
                {
                    mats[i] = boundMat;
                    changed = true;
                    boundCount++;
                }
                if (mats[i] != null && mats[i].shader != null && mats[i].shader.name == "Stage8F/LookDevGlass")
                    isGlass = true;
            }
            if (changed) r.sharedMaterials = mats;
            r.renderingLayerMask = isGlass ? 1u : (1u | (1u << 1));
        }
        foreach (var mf in filters)
        {
            mf.gameObject.layer = Stage8Layers.Solid;
            if (mf.sharedMesh == null || mf.GetComponent<Collider>() != null) continue;
            try { mf.gameObject.AddComponent<MeshCollider>().sharedMesh = mf.sharedMesh; } catch (Exception) { }
        }
        Physics.SyncTransforms();
        Debug.Log($"[Stage8] SR-71 installed at {sr71Instance.transform.position} yaw {hv.yawDeg} (bound {boundCount} materials from Stage8FSceneData)");
        EnsureDynamicFX();
    }

    static Matrix4x4[][] BuildMatrixChunks(Matrix4x4[] src)
    {
        if (src == null || src.Length == 0) return Array.Empty<Matrix4x4[]>();
        const int maxPerCall = 1023;
        int numChunks = (src.Length + maxPerCall - 1) / maxPerCall;
        var chunks = new Matrix4x4[numChunks][];
        int offset = 0;
        for (int c = 0; c < numChunks; c++)
        {
            int n = Mathf.Min(src.Length - offset, maxPerCall);
            var arr = new Matrix4x4[n];
            Array.Copy(src, offset, arr, 0, n);
            chunks[c] = arr;
            offset += n;
        }
        return chunks;
    }

    void EnsureInstancedChunks()
    {
        if (sceneData == null || cachedChunkSource == sceneData) return;
        cachedChunkSource = sceneData;
        oasisBushChunks = BuildMatrixChunks(sceneData.oasisBushMatrices);
        aridScrubChunks = BuildMatrixChunks(sceneData.aridScrubMatrices);
        grassChunks = BuildMatrixChunks(sceneData.grassMatrices);
        talusChunks = BuildMatrixChunks(sceneData.talusMatrices);
        microPebbleChunks = BuildMatrixChunks(sceneData.microPebbleMatrices);
        cachedStressTankChunk = null;
        cachedStressTankChunkCount = 0;
    }

    Texture2D runtimeRainOcclusionTex;
    bool rainOccBuilt;
    int lastRainOccTankCount = -1;

    public void RefreshRuntimeRainOcclusion(string reason)
    {
        if (!Application.isPlaying) return;
        var log = new System.Text.StringBuilder();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Texture2D tex = null;
        Vector4 occRect = sceneData != null && sceneData.rainOccRect.z > 0f ? sceneData.rainOccRect : new Vector4(-110f, -110f, 1f / 220f, 1f / 220f);
        Vector4 thRect = sceneData != null && sceneData.terrainHeightRect.z > 0f ? sceneData.terrainHeightRect : new Vector4(-260f, -180f, 1f / 520f, 1f / 860f);
        try { tex = Stage8RainOccRuntime.Build(occRect, terrainHeightTex, thRect, RainFallDir, runtimeRainOcclusionTex, log); }
        catch (Exception e) { log.Append("build exception: ").Append(e.Message); }
        sw.Stop();
        if (tex != null)
        {
            runtimeRainOcclusionTex = tex;
            staticRainOcclusionTex = tex;
            Shader.SetGlobalTexture("_Stage8RainOccTex", tex);
            Shader.SetGlobalVector("_Stage8RainOccRect", occRect);
        }
        string ao = sr71Instance != null
            ? $" SR-71 area sky-AO={Stage8RainOccRuntime.SampleAO(tex, sr71Instance.transform.position, 4f):F3};"
            : "";
        string msg = $"[Stage8] RainOcc runtime ({reason}): method={Stage8RainOccRuntime.LastMethod}, {sw.ElapsedMilliseconds} ms;{ao} {log}";
        Debug.Log(msg);
        Stage8RainOccRuntime.WriteDebug(tex, msg);
        rainOccBuilt = true;
        lastRainOccTankCount = stressTankCount;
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
        int rw = 512, rh = 256;
        if (planarReflRT == null || planarReflRT.width != rw || planarReflRT.height != rh)
        {
            if (planarReflRT != null) DestroyImmediate(planarReflRT);
            planarReflRT = new RenderTexture(rw, rh, 16, RenderTextureFormat.DefaultHDR)
            {
                name = "Stage8F_PlanarRefl",
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = true,
                autoGenerateMips = true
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
        if (!rainOccBuilt)
            RefreshRuntimeRainOcclusion("state " + currentState);
    }

    public void ToggleFreezeRain()
    {
        freezeRipples = !freezeRipples;
        ApplyState(currentState, forceProbeUpdate: false);
    }

    public void SetStressTankCount(int count)
    {
        int clamped = Mathf.Clamp(count, 1, 500);
        if (rainOccBuilt && clamped == Mathf.Max(1, lastRainOccTankCount)) return;
        stressTankCount = clamped;
        RefreshRuntimeRainOcclusion("tanks " + stressTankCount);
    }

    public void SetQualityIndex(int idx)
    {
        qualityIndex = Mathf.Clamp(idx, 0, 2);
        var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        if (urp != null)
        {
            urp.msaaSampleCount = qualityIndex >= 2 ? 4 : (qualityIndex == 1 ? 2 : 1);
            urp.shadowDistance = qualityIndex >= 2 ? 360f : (qualityIndex == 1 ? 280f : 200f);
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
        currentMesopic = isRain ? 0.14f : (isAurora ? 0.38f : 0.0f);

        if (rainFlowTime < 0.01f && isRain) rainFlowTime = 2.4f;
        if (rippleTime < 0.01f && isRain) rippleTime = 2.4f;

        Vector3 sunDir = isRain ? RainSunDir : (isAurora ? AuroraSunDir : NoonSunDir);
        Color sunCol = isRain ? new Color(0.86f, 0.91f, 0.98f) : (isAurora ? new Color(0.46f, 0.72f, 1.0f) : new Color(1.0f, 0.935f, 0.875f));
        float sunEnergy = isRain ? 1.18f : (isAurora ? 0.52f : 2.55f);

        if (sunLight != null)
        {
            sunLight.transform.rotation = Quaternion.LookRotation(-sunDir, Vector3.up);
            sunLight.color = sunCol;
            sunLight.intensity = sunEnergy;
            sunLight.shadowBias = 0.015f;
            sunLight.shadowNormalBias = 0.06f;
            sunLight.shadowStrength = isRain ? 0.78f : (isAurora ? 0.16f : 0.90f);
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
                skyboxMaterial.SetColor("_SkyZenith", new Color(0.010f, 0.028f, 0.088f));
                skyboxMaterial.SetColor("_SkyMid", new Color(0.022f, 0.068f, 0.175f));
                skyboxMaterial.SetColor("_SkyHorizon", new Color(0.045f, 0.118f, 0.250f));
                skyboxMaterial.SetColor("_SkyGround", new Color(0.06f, 0.08f, 0.14f));
                skyboxMaterial.SetFloat("_CloudCoverage", 0.0f);
                skyboxMaterial.SetFloat("_AuroraIntensity", 1.0f);
                skyboxMaterial.SetFloat("_SunDiscStrength", 0.0f);
                skyboxMaterial.SetFloat("_SkyExposure", 1.45f);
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
        RenderSettings.ambientIntensity = isAurora ? 1.15f : (isRain ? 0.80f : 1.02f);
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
                ca.postExposure.Override(isAurora ? 0.42f : (isRain ? 0.04f : 0.14f));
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

        // Weather Particles (analytical cloud transmittance in shaders replaces hard binary cutout cloud canopy)
        if (rainParticlesGo != null)
            rainParticlesGo.SetActive(rainMotion);
        if (rainSplashesGo != null)
            rainSplashesGo.SetActive(rainMotion);
        if (rainCurtainsGo != null)
        {
            rainCurtainsGo.SetActive(rainMotion);
            SnapRainCurtainsToCamera(GetActiveCamera());
        }

        // Procedural cloud coverage
        Shader.SetGlobalFloat("_Stage8CloudCoverage", isRain ? 0.88f : (isAurora ? 0.0f : 0.22f));

        // Volumetric & Rayleigh Depth Fog Shader Globals (convert sRGB Godot colors -> Linear for shader SetGlobalVector!)
        static Vector4 LinFog(float r, float g, float b, float a)
        {
            Color c = new Color(r, g, b).linear;
            return new Vector4(c.r, c.g, c.b, a);
        }
        float waterY = sceneData != null ? sceneData.waterLevelY : -1.65f;
        float heavy = optHeavyAtmos ? 1.0f : 0.42f;
        int steps = qualityIndex >= 2 ? 22 : (qualityIndex == 1 ? 16 : 10);
        Shader.SetGlobalFloat("_Stage8VolFogEnabled", 1f);
        if (isRain)
        {
            Shader.SetGlobalVector("_Stage8VolFogParams", new Vector4(0.00078f * heavy, 560f, 0.49f, steps));
            Shader.SetGlobalVector("_Stage8VolFogColor", new Vector4(0.21f, 0.26f, 0.32f, 1.18f * heavy));
            Shader.SetGlobalVector("_Stage8GroundFogParams", new Vector4(0.00084f * heavy, 12.5f, waterY, 140f));
            Shader.SetGlobalVector("_Stage8GroundFogColor", new Vector4(0.18f, 0.22f, 0.28f, 0.36f * heavy));
            Shader.SetGlobalVector("_Stage8DepthFogParams", new Vector4(0.00132f * heavy, 105f, 0f, 1.0f));
            Shader.SetGlobalVector("_Stage8DepthFogColor", new Vector4(0.28f, 0.33f, 0.39f, 0.48f * heavy));
            Shader.SetGlobalVector("_Stage8HorizonFogColor", new Vector4(0.28f, 0.33f, 0.39f, 1.0f)); // Matches EvalSkyRain linear horizonMist
        }
        else if (isAurora)
        {
            Shader.SetGlobalVector("_Stage8VolFogParams", new Vector4(0.00050f * heavy, 720f, 0.42f, steps));
            Shader.SetGlobalVector("_Stage8VolFogColor", new Vector4(0.018f, 0.056f, 0.142f, 0.48f));
            Shader.SetGlobalVector("_Stage8GroundFogParams", new Vector4(0.00105f * heavy, 15.0f, waterY, 180f));
            Shader.SetGlobalVector("_Stage8GroundFogColor", new Vector4(0.022f, 0.068f, 0.152f, 0.30f));
            Shader.SetGlobalVector("_Stage8DepthFogParams", new Vector4(0.00088f * heavy, 110f, 0f, 1.0f));
            Shader.SetGlobalVector("_Stage8DepthFogColor", new Vector4(0.022f, 0.062f, 0.148f, 0.78f));
            Shader.SetGlobalVector("_Stage8HorizonFogColor", new Vector4(0.022f, 0.062f, 0.148f, 1.0f)); // Matches EvalSkyAurora linear horizonNight
        }
        else
        {
            Shader.SetGlobalVector("_Stage8VolFogParams", new Vector4(0.00026f * heavy, 760f, 0.45f, steps));
            Shader.SetGlobalVector("_Stage8VolFogColor", LinFog(0.78f, 0.85f, 0.95f, 1.12f * heavy));
            Shader.SetGlobalVector("_Stage8GroundFogParams", new Vector4(0.00042f * heavy, 11.5f, waterY, 260f));
            Shader.SetGlobalVector("_Stage8GroundFogColor", LinFog(0.84f, 0.84f, 0.87f, 0.0f));
            Shader.SetGlobalVector("_Stage8DepthFogParams", new Vector4(0.72f * (optHeavyAtmos ? 1f : 0.35f), 165f, 1020f, 0.96f));
            Shader.SetGlobalVector("_Stage8DepthFogColor", LinFog(0.70f, 0.80f, 0.89f, 0.0f));
            Shader.SetGlobalVector("_Stage8HorizonFogColor", LinFog(0.74f, 0.81f, 0.91f, 1.0f)); // Matches EvalSkyNoon _SkyHorizon.linear
        }

        bool hlActive = (headlightLeft != null && headlightLeft.enabled) || (headlightRight != null && headlightRight.enabled);
        Vector3 hlL = headlightLeft ? headlightLeft.transform.position : Vector3.zero;
        Vector3 hlR = headlightRight ? headlightRight.transform.position : Vector3.zero;
        Vector3 hlD = headlightLeft ? headlightLeft.transform.forward : Vector3.right;
        float hlFogStrength = hlActive ? nightStrength : 0f;
        Vector3 emP = lookdevEmissiveLight ? lookdevEmissiveLight.transform.position : Vector3.zero;
        float emFogStrength = lookdevEmissiveLight != null ? nightStrength : 0f;
        Shader.SetGlobalVector("_Stage8FogHeadlightPosL", hlL);
        Shader.SetGlobalVector("_Stage8FogHeadlightPosR", hlR);
        Shader.SetGlobalVector("_Stage8FogHeadlightDir", new Vector4(hlD.x, hlD.y, hlD.z, hlFogStrength));
        Shader.SetGlobalVector("_Stage8FogEmissivePos", new Vector4(emP.x, emP.y, emP.z, emFogStrength));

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

    void PushStaticShaderGlobals()
    {
        float modeF = currentState == "rain" ? 1f : (currentState == "aurora" ? 2f : 0f);
        bool rainMoving = currentState == "rain" && !freezeRipples;

        Shader.SetGlobalFloat("_Stage8WeatherMode", modeF);
        Shader.SetGlobalFloat("_Stage8RainIntensity", currentRainIntensity);
        Shader.SetGlobalFloat("_Stage8Wetness", currentWetness);
        Shader.SetGlobalFloat("_Stage8PuddleLevel", currentPuddleLevel);
        Shader.SetGlobalFloat("_Stage8RainMotionActive", rainMoving ? 1f : 0f);
        Shader.SetGlobalFloat("_Stage8MesopicFactor", currentMesopic);
        Shader.SetGlobalFloat("_Stage8SunSpecularScale", currentState == "aurora" ? 0.20f : (currentState == "rain" ? 0.08f : 1.0f));
        Shader.SetGlobalFloat("_Stage8WaterLevelY", sceneData != null ? sceneData.waterLevelY : -1.65f);
        Shader.SetGlobalVector("_Stage8LakeCenterRadius", sceneData != null && sceneData.lakeCenterRadius.z > 0.1f ? sceneData.lakeCenterRadius : new Vector4(-11f, -6.7f, 40f, 40f));
        Shader.SetGlobalVector("_Stage8RainDirWorld", RainFallDir);
        Shader.SetGlobalFloat("_Stage8MicroNormalStrength", 1.0f);
        Shader.SetGlobalFloat("_Stage8ShadowSoftness", currentState == "rain" ? 2.6f : (currentState == "aurora" ? 5.2f : 3.2f));
        Shader.SetGlobalFloat("_Stage8ShadowTaps", qualityIndex == 0 ? 6f : 16f);
        Shader.SetGlobalFloat("_Stage8OptMicroOptics", optMicroOptics ? 1f : 0f);
        Shader.SetGlobalFloat("_Stage8OptSeamBevel", optSeamBevel ? 1f : 0f);
        Shader.SetGlobalFloat("_Stage8OptHeavyAtmos", optHeavyAtmos ? 1f : 0f);
        Shader.SetGlobalVector("_Stage8SkyBreakDir", RainSunDir);

        Vector4 occRect = sceneData != null && sceneData.rainOccRect.z > 0f ? sceneData.rainOccRect : new Vector4(-110f, -110f, 1f / 220f, 1f / 220f);
        Vector4 thRect = sceneData != null && sceneData.terrainHeightRect.z > 0f ? sceneData.terrainHeightRect : new Vector4(-260f, -180f, 1f / 520f, 1f / 860f);

        if (staticRainOcclusionTex != null)
        {
            Shader.SetGlobalTexture("_Stage8RainOccTex", staticRainOcclusionTex);
            Shader.SetGlobalVector("_Stage8RainOccRect", occRect);
            Shader.SetGlobalVector("_Stage8RainOccYRange", new Vector4(120f, 140f, 1f, 0.18f));
        }
        else
        {
            Shader.SetGlobalVector("_Stage8RainOccYRange", Vector4.zero);
        }

        if (terrainHeightTex != null)
        {
            Shader.SetGlobalTexture("_Stage8TerrainHeightTex", terrainHeightTex);
            Shader.SetGlobalVector("_Stage8TerrainHeightRect", thRect);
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

    void PushDynamicShaderGlobals()
    {
        Shader.SetGlobalFloat("_Stage8RainFlowTime", rainFlowTime);
        Shader.SetGlobalFloat("_Stage8RippleTime", rippleTime);
        Shader.SetGlobalFloat("_Stage8PuddleTime", rainFlowTime);
        Shader.SetGlobalFloat("_Stage8AuroraTime", auroraTime);
        Shader.SetGlobalFloat("_Stage8LightningFlash", dynamicFX != null ? dynamicFX.LightningFlash : 0f);
        var activeCam = GetActiveCamera();
        Vector3 camPos = activeCam != null ? activeCam.transform.position : Vector3.zero;
        if (activeCam != null)
            Shader.SetGlobalVector("_Stage8ActiveCamPos", camPos);
        PushRainDynamicLights(camPos);
    }

    void PushShaderGlobals()
    {
        PushStaticShaderGlobals();
        PushDynamicShaderGlobals();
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
        if (Application.isPlaying)
            PushDynamicShaderGlobals();
        else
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
            RenderPlanarReflectionForCamera(cam, false);
        }
    }

    public void RenderPlanarReflectionNow(Camera srcCam)
    {
        EnsurePlanarRT();
        if (srcCam != null)
            Shader.SetGlobalVector("_Stage8ActiveCamPos", srcCam.transform.position);
        SnapRainCurtainsToCamera(srcCam);
        RenderPlanarReflectionForCamera(srcCam, true);
    }

    public void RenderInstancedNow()
    {
        RenderInstancedDetailsAndTanks();
    }

    void RenderPlanarReflectionForCamera(Camera srcCam, bool forceRender)
    {
        if (planarReflCam == null || srcCam == null) return;
        EnsurePlanarRT();

        Transform st = srcCam.transform;
        Vector3 p = st.position;
        if (!forceRender)
        {
            GeometryUtility.CalculateFrustumPlanes(srcCam, frustumPlanes);
            if (!GeometryUtility.TestPlanesAABB(frustumPlanes, LakeCullBounds))
                return;

            float flash = dynamicFX != null ? dynamicFX.LightningFlash : 0f;
            bool moved = float.IsNaN(lastPlanarCamPos.x)
                || (p - lastPlanarCamPos).sqrMagnitude > 0.0001f
                || Quaternion.Angle(st.rotation, lastPlanarCamRot) > 0.02f
                || currentState != lastPlanarState
                || Mathf.Abs(flash - lastPlanarLightning) > 0.01f;
            planarFrameCounter++;
            // Always update every frame while camera moves (prevents 1-frame-lag panning jitter); throttle to every 4th frame when stationary
            if (!moved && (planarFrameCounter & 3) != 0)
            {
                return;
            }
        }
        lastPlanarCamPos = p;
        lastPlanarCamRot = st.rotation;
        lastPlanarState = currentState;
        lastPlanarLightning = dynamicFX != null ? dynamicFX.LightningFlash : 0f;

        float waterY = sceneData != null ? sceneData.waterLevelY : -1.65f;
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

        Shader.EnableKeyword("_STAGE8_PLANAR_CLIP");
        try { planarReflCam.Render(); }
        finally { Shader.DisableKeyword("_STAGE8_PLANAR_CLIP"); }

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
        EnsureInstancedChunks();

        DrawInstancedMultiSubmesh(oasisBushMesh, oasisBushMaterials, oasisBushChunks, ShadowCastingMode.On, true);
        DrawInstancedMultiSubmesh(aridScrubMesh, aridScrubMaterials, aridScrubChunks, ShadowCastingMode.On, true);
        DrawInstancedBatch(grassMesh, grassMaterial, grassChunks, ShadowCastingMode.Off, true);
        DrawInstancedBatch(talusMesh, talusMaterial, talusChunks, ShadowCastingMode.On, true);
        DrawInstancedBatch(microPebbleMesh, microPebbleMaterial, microPebbleChunks, ShadowCastingMode.Off, true);

        int extraTanks = Mathf.Clamp(stressTankCount - 1, 0, sceneData.stressTankMatrices != null ? sceneData.stressTankMatrices.Length : 0);
        if (extraTanks > 0 && stressTankMesh != null && stressTankMaterials != null)
        {
            int count = Mathf.Min(extraTanks, sceneData.stressTankMatrices.Length);
            if (cachedStressTankChunk == null || cachedStressTankChunkCount != count)
            {
                cachedStressTankChunk = new Matrix4x4[count];
                Array.Copy(sceneData.stressTankMatrices, 0, cachedStressTankChunk, 0, count);
                cachedStressTankChunkCount = count;
            }
            for (int sm = 0; sm < Mathf.Min(stressTankMesh.subMeshCount, stressTankMaterials.Length); sm++)
            {
                if (stressTankMaterials[sm] == null) continue;
                var rp = new RenderParams(stressTankMaterials[sm])
                {
                    shadowCastingMode = ShadowCastingMode.On,
                    receiveShadows = true
                };
                Graphics.RenderMeshInstanced(rp, stressTankMesh, sm, cachedStressTankChunk, count);
            }
        }
    }

    void DrawInstancedBatch(Mesh mesh, Material mat, Matrix4x4[][] chunks, ShadowCastingMode cast, bool recv)
    {
        if (mesh == null || mat == null || chunks == null || chunks.Length == 0) return;
        var rp = new RenderParams(mat)
        {
            shadowCastingMode = cast,
            receiveShadows = recv
        };
        for (int c = 0; c < chunks.Length; c++)
            Graphics.RenderMeshInstanced(rp, mesh, 0, chunks[c], chunks[c].Length);
    }

    void DrawInstancedMultiSubmesh(Mesh mesh, Material[] mats, Matrix4x4[][] chunks, ShadowCastingMode cast, bool recv)
    {
        if (mesh == null || mats == null || mats.Length == 0 || chunks == null || chunks.Length == 0) return;
        for (int sm = 0; sm < Mathf.Min(mesh.subMeshCount, mats.Length); sm++)
        {
            if (mats[sm] == null) continue;
            var rp = new RenderParams(mats[sm]) { shadowCastingMode = cast, receiveShadows = recv };
            for (int c = 0; c < chunks.Length; c++)
                Graphics.RenderMeshInstanced(rp, mesh, sm, chunks[c], chunks[c].Length);
        }
    }
}
