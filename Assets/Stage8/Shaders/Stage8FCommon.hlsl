#ifndef STAGE8F_COMMON_INCLUDED
#define STAGE8F_COMMON_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/AmbientOcclusion.hlsl"

// Global runtime uniforms managed by Stage8Controller
float _Stage8ClipEnabled;
float _Stage8ClipY;

TEXTURE2D(_Stage8RainOccTex);
SAMPLER(sampler_Stage8RainOccTex);
float4 _Stage8RainOccRect;   // (minX, minZ, invW, invH)
float4 _Stage8RainOccYRange; // (camY, farClip, enabled, bias)

float _Stage8WeatherMode;    // 0=noon, 1=rain, 2=aurora
float _Stage8RainIntensity;
float _Stage8Wetness;
float _Stage8PuddleLevel;
float _Stage8RainFlowTime;
float _Stage8RippleTime;
float _Stage8RainMotionActive;
float _Stage8MesopicFactor;
float _Stage8OptMicroOptics;
float _Stage8OptSeamBevel;
float _Stage8OptHeavyAtmos;
float3 _Stage8ActiveCamPos;
float3 _Stage8SkyBreakDir;
float _Stage8CloudCoverage;
float _Stage8CloudBreakStrength;
float4 _Stage8CloudBreakCenterXZ;

void Stage8ApplyPlanarClip(float3 posWS)
{
    if (_Stage8ClipEnabled > 0.5 && posWS.y < _Stage8ClipY)
        discard;
}

// Fast integer bit-hash [0..1] avoiding float sin aliasing artifacts across large terrain coords
uint Stage8HashU(uint x)
{
    x ^= x >> 16;
    x *= 0x7feb352du;
    x ^= x >> 15;
    x *= 0x846ca68bu;
    x ^= x >> 16;
    return x;
}

float Stage8Hash21(int2 p, uint seed)
{
    uint h = Stage8HashU((uint)p.x * 374761393u + (uint)p.y * 668265263u + seed * 1442695041u);
    return (float)(h & 0x00ffffffu) / 16777215.0;
}

float2 Stage8Hash22(int2 p, uint seed)
{
    uint h1 = Stage8HashU((uint)p.x * 374761393u + (uint)p.y * 668265263u + seed * 1442695041u);
    uint h2 = Stage8HashU(h1 ^ 0x9e3779b9u);
    return float2((float)(h1 & 0x00ffffffu) / 16777215.0, (float)(h2 & 0x00ffffffu) / 16777215.0);
}

float Stage8ValueNoise(float2 p)
{
    int2 i = (int2)floor(p);
    float2 f = frac(p);
    float2 u = f * f * (3.0 - 2.0 * f);
    float a = Stage8Hash21(i, 11u);
    float b = Stage8Hash21(i + int2(1, 0), 11u);
    float c = Stage8Hash21(i + int2(0, 1), 11u);
    float d = Stage8Hash21(i + int2(1, 1), 11u);
    return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
}

float Stage8Fbm3(float2 p)
{
    float s = 0.0;
    float a = 0.5;
    float2x2 rot = float2x2(0.80, -0.60, 0.60, 0.80);
    for (int i = 0; i < 3; i++)
    {
        s += a * Stage8ValueNoise(p);
        p = mul(rot, p) * 2.04 + float2(17.1, -9.3);
        a *= 0.5;
    }
    return s;
}

// Voronoi cell distance + cell id without periodic tiling artifacts
void Stage8Voronoi(float2 p, uint seed, out float f1, out float f2, out float2 cellRand)
{
    int2 n = (int2)floor(p);
    float2 f = frac(p);
    f1 = 8.0;
    f2 = 8.0;
    cellRand = 0.0;
    for (int j = -1; j <= 1; j++)
    {
        for (int i = -1; i <= 1; i++)
        {
            int2 g = int2(i, j);
            float2 o = Stage8Hash22(n + g, seed);
            float2 r = (float2)g + (0.14 + 0.72 * o) - f;
            float d = dot(r, r);
            if (d < f1)
            {
                f2 = f1;
                f1 = d;
                cellRand = o;
            }
            else if (d < f2)
            {
                f2 = d;
            }
        }
    }
    f1 = sqrt(f1);
    f2 = sqrt(f2);
}

// Evaluate top-down RainOcclusion depth texture (returns 0 = exposed to rain, 1 = sheltered)
float Stage8SampleRainShelter(float3 posWS)
{
    if (_Stage8RainOccYRange.z < 0.5)
        return 0.0;
    float2 uv = float2((posWS.x - _Stage8RainOccRect.x) * _Stage8RainOccRect.z,
                       (posWS.z - _Stage8RainOccRect.y) * _Stage8RainOccRect.w);
    if (any(uv <= 0.005) || any(uv >= 0.995))
        return 0.0;
    float roofY = SAMPLE_TEXTURE2D_LOD(_Stage8RainOccTex, sampler_Stage8RainOccTex, uv, 0).r;
    // roofY holds world Y of highest overhead rain occluder
    return smoothstep(0.18, 0.55, roofY - posWS.y);
}

// Unpack tangent normal with variable scale and orient to world space via simple Orthonormal basis around wn
float3 Stage8PerturbNormalWS(float3 wn, float2 slopeXY)
{
    float3 upRef = abs(wn.y) < 0.92 ? float3(0, 1, 0) : float3(1, 0, 0);
    float3 t = normalize(cross(upRef, wn));
    float3 b = cross(wn, t);
    return normalize(wn + t * slopeXY.x + b * slopeXY.y);
}

// Triplanar detail normal + linear data sampling
void Stage8SampleTriplanarNormalAndData(
    TEXTURE2D_PARAM(nTex, sampN),
    TEXTURE2D_PARAM(dTex, sampD),
    float3 posWS,
    float3 wn,
    float scale,
    out float3 slopeVecWS,
    out float4 dataSample)
{
    float3 blend = pow(abs(wn), 4.0);
    blend /= max(dot(blend, 1.0), 1e-4);

    float3 nx = UnpackNormal(SAMPLE_TEXTURE2D(nTex, sampN, posWS.zy * scale));
    float3 ny = UnpackNormal(SAMPLE_TEXTURE2D(nTex, sampN, posWS.xz * scale));
    float3 nz = UnpackNormal(SAMPLE_TEXTURE2D(nTex, sampN, posWS.xy * scale));

    // Blend tangent XY derivatives to world-space slope perturbation
    float3 worldPerturb =
        float3(0.0, nx.y, nx.x) * blend.x +
        float3(ny.x, 0.0, ny.y) * blend.y +
        float3(nz.x, nz.y, 0.0) * blend.z;
    slopeVecWS = worldPerturb;

    dataSample =
        SAMPLE_TEXTURE2D(dTex, sampD, posWS.zy * scale) * blend.x +
        SAMPLE_TEXTURE2D(dTex, sampD, posWS.xz * scale) * blend.y +
        SAMPLE_TEXTURE2D(dTex, sampD, posWS.xy * scale) * blend.z;
}

// Option B Procedural Non-Repeating Dynamic/Frozen Convex Rain Beads (Look-Dev, Rock, Tank, Curb)
// Top faces dense, side slopes animate downward sliding while raining and freeze cleanly when rain stops.
void Stage8EvalRainBeads(
    float3 localOrWorldPos,
    float3 wn,
    float wetness,
    float flowTime,
    float beadDensityMult,
    out float beadMask,
    out float3 outNormalWS,
    out float outClearCoat)
{
    beadMask = 0.0;
    outNormalWS = wn;
    outClearCoat = 0.0;
    if (wetness <= 0.02)
        return;

    float upWeight = smoothstep(-0.08, 0.45, wn.y);
    float topCluster = smoothstep(0.30, 0.88, wn.y);
    float sideSlope = saturate((1.0 - smoothstep(0.55, 0.92, wn.y)) * smoothstep(-0.10, 0.25, wn.y));

    float totalBead = 0.0;
    float3 bumpAccum = 0.0;

    // 3 non-aligned triplanar/world layers at coprime spatial scales
    float3 wabs = pow(abs(wn), 3.0);
    wabs /= max(dot(wabs, 1.0), 1e-4);

    // Large-scale irregular cluster mask breaking any repetitive bubble-wrap look
    float clusterMask = smoothstep(0.24, 0.80, Stage8Fbm3(localOrWorldPos.xz * 0.58 + localOrWorldPos.y * 0.37));

    // Coalesced shallow upward-face water puddles ("汇聚水滩") on horizontal ledges/tops
    float poolFbm = Stage8Fbm3(localOrWorldPos.xz * 6.8 + float2(1.4, -2.3));
    float topPool = smoothstep(0.50, 0.72, poolFbm) * smoothstep(0.66, 0.90, wn.y) * clusterMask;

    // Choose best local 2D coordinates avoiding stretch on sides vs top
    float2 pTop = localOrWorldPos.xz;
    float2 pSide = abs(wn.x) > abs(wn.z)
        ? float2(localOrWorldPos.z, -localOrWorldPos.y)
        : float2(localOrWorldPos.x, -localOrWorldPos.y);

    static const float scales[3] = { 24.0, 43.0, 67.0 };
    static const float rads[3]   = { 0.33, 0.27, 0.22 };
    static const float2x2 rots[3] = {
        float2x2(0.940, -0.342, 0.342, 0.940),
        float2x2(0.540,  0.841, -0.841, 0.540),
        float2x2(-0.766, 0.643, -0.643, -0.766)
    };

    [unroll]
    for (int L = 0; L < 3; L++)
    {
        float2 baseP = lerp(pSide, pTop, topCluster);
        float2 p = mul(rots[L], baseP) * scales[L];

        // Side slope gravity slide driven by _Stage8RainFlowTime (freezes instantaneously on K stop)
        float colHash = Stage8Hash21(int2((int)floor(p.x * 0.5), L), 73u);
        float dropSpeed = (0.35 + 0.65 * colHash) * sideSlope;
        p.y -= flowTime * dropSpeed * (1.1 + L * 0.25);

        int2 ip = (int2)floor(p);
        float2 fp = frac(p);
        float2 rnd = Stage8Hash22(ip, 19u + (uint)L * 37u);
        float existProb = lerp(0.28, 0.72, topCluster) * saturate(beadDensityMult) * lerp(0.35, 1.0, clusterMask);
        if (rnd.x < existProb)
        {
            float2 center = 0.22 + 0.56 * Stage8Hash22(ip + int2(17, 29), 91u + (uint)L);
            float2 delta = fp - center;
            float elong = 1.0 + sideSlope * 0.48 * _Stage8RainMotionActive;
            delta.y /= elong;
            float r = rads[L] * (0.60 + 0.62 * rnd.y);
            float d = length(delta) / r;
            if (d < 1.0)
            {
                float h = sqrt(max(0.0, 1.0 - d * d));
                totalBead = max(totalBead, smoothstep(1.0, 0.62, d));
                float2 slope = -(delta / max(r, 1e-4)) / max(h, 0.30);
                bumpAccum += float3(slope.x, slope.y, 0.0) * (1.25 * h);
            }
        }
    }

    beadMask = saturate(max(totalBead, topPool * 0.85) * upWeight * wetness);
    if (beadMask > 0.01)
    {
        float3 poolNormal = lerp(wn, Stage8PerturbNormalWS(wn, bumpAccum.xy * (0.34 * saturate(totalBead * upWeight * wetness))), 1.0 - topPool * 0.78);
        outNormalWS = poolNormal;
        outClearCoat = saturate(max(beadMask * 0.65, topPool * wetness * 0.55));
    }
}

// Unified Camera-Rotation-Aware Fine Quartz Micro-Glints (Noon sunlight & Rain cloud-break light)
// Never uniform dots and never large white squares: delicate Voronoi mineral grain clusters shifting dynamically on camera pan.
half3 Stage8EvalQuartzMicroGlints(
    float3 posWS,
    float3 wn,
    float3 viewDirWS,
    float3 mainLightDir,
    float3 mainLightCol,
    float closeDetail,
    float localWet,
    float weatherMode)
{
    if (_Stage8OptMicroOptics < 0.5 || closeDetail <= 0.03 || weatherMode > 1.5)
        return 0.0h;

    // Irregular macro patch gating so only scattered regions shimmer from any viewpoint
    float patchA = Stage8Fbm3(posWS.xz * 0.14 + posWS.y * 0.08 + float2(3.1, -5.7));
    float patchB = Stage8ValueNoise(posWS.xz * 0.42 - posWS.y * 0.17);
    float patchGate = smoothstep(0.42, 0.74, patchA * 0.72 + patchB * 0.28);
    if (patchGate <= 0.01)
        return 0.0h;

    float2 p = posWS.xz * 0.86 + posWS.xy * 0.24 + posWS.zy * 0.24;
    float f1a, f2a, f1b, f2b;
    float2 rndA, rndB;
    Stage8Voronoi(p * 34.0, 311u, f1a, f2a, rndA);
    Stage8Voronoi(float2(0.76 * p.x - 0.65 * p.y, 0.65 * p.x + 0.76 * p.y) * 58.0, 509u, f1b, f2b, rndB);

    float grainA = smoothstep(0.30, 0.04, f1a) * step(0.83, Stage8Hash21((int2)(rndA * 4096.0), 17u));
    float grainB = smoothstep(0.28, 0.04, f1b) * step(0.86, Stage8Hash21((int2)(rndB * 4096.0), 43u));

    float3 facetNA = normalize(wn + float3(rndA.x - 0.5, 0.22, rndA.y - 0.5) * 0.64);
    float3 facetNB = normalize(wn + float3(rndB.y - 0.5, 0.25, rndB.x - 0.5) * 0.68);
    float3 lightDir = weatherMode > 0.5 ? normalize(_Stage8SkyBreakDir) : normalize(mainLightDir);
    float3 hVec = normalize(lightDir + viewDirWS);

    float specA = pow(saturate(dot(facetNA, hVec)), 48.0) * grainA;
    float specB = pow(saturate(dot(facetNB, hVec)), 56.0) * grainB;
    float3 tint = weatherMode > 0.5 ? float3(0.68, 0.58, 0.54) * 0.14 : mainLightCol * 0.22;
    float glintVal = (specA * 0.65 + specB * 0.55) * patchGate * closeDetail * lerp(1.0, 0.62, localWet);
    return (half3)(tint * glintVal);
}

// Full Forward+ URP 17.6 PBR Surface Lighting + Main Light + Cluster Additional Lights + IBL + Mesopic shift
half3 Stage8EvaluateLitPBR(
    float3 posWS,
    float3 normalWS,
    float3 viewDirWS,
    float4 shadowCoord,
    float2 screenUV,
    half3 albedo,
    half metallic,
    half roughness,
    half ao,
    half clearCoatMask,
    half clearCoatSmoothness,
    half3 emission,
    half skipMesopic)
{
    InputData inputData = (InputData)0;
    inputData.positionWS = posWS;
    inputData.normalWS = NormalizeNormalPerPixel(normalWS);
    inputData.viewDirectionWS = SafeNormalize(viewDirWS);
    inputData.shadowCoord = shadowCoord;
    inputData.normalizedScreenSpaceUV = screenUV;
    inputData.bakedGI = SampleSH(inputData.normalWS);

    half smoothness = saturate(1.0h - roughness);
    half alpha = 1.0h;
    BRDFData brdfData;
    InitializeBRDFData(albedo, metallic, half3(0, 0, 0), smoothness, alpha, brdfData);

    BRDFData brdfDataClearCoat = (BRDFData)0;
#if defined(_CLEARCOAT) || defined(_CLEARCOATMAP)
    if (clearCoatMask > 0.01h)
    {
        half dummyAlpha = 1.0h;
        InitializeBRDFData(half3(1, 1, 1), 0.0h, half3(0, 0, 0), clearCoatSmoothness, dummyAlpha, brdfDataClearCoat);
        brdfDataClearCoat.diffuse = 0.0h;
        brdfDataClearCoat.specular = kDielectricSpec.rrr;
    }
#endif

    half4 shadowMask = half4(1, 1, 1, 1);
    AmbientOcclusionFactor aoFactor = CreateAmbientOcclusionFactor(screenUV, ao);
    Light mainLight = GetMainLight(inputData.shadowCoord, inputData.positionWS, shadowMask);

    MixRealtimeAndBakedGI(mainLight, inputData.normalWS, inputData.bakedGI, aoFactor);

    LightingData lightingData = (LightingData)0;
    lightingData.emissionColor = emission;

    lightingData.giColor = GlobalIllumination(
        brdfData,
        brdfDataClearCoat,
        clearCoatMask,
        inputData.bakedGI,
        aoFactor.indirectAmbientOcclusion,
        inputData.positionWS,
        inputData.normalWS,
        inputData.viewDirectionWS,
        inputData.normalizedScreenSpaceUV);

    #if defined(_LIGHT_LAYERS)
    uint meshRenderingLayers = GetMeshRenderingLayer();
    if (IsMatchingLightLayer(mainLight.layerMask, meshRenderingLayers))
    #endif
    {
        half mainAtten = mainLight.shadowAttenuation * mainLight.distanceAttenuation * lerp(1.0h, aoFactor.directAmbientOcclusion, 0.35h);
        lightingData.mainLightColor += LightingPhysicallyBased(
            brdfData, brdfDataClearCoat,
            mainLight.color, mainLight.direction, mainAtten,
            inputData.normalWS, inputData.viewDirectionWS,
            clearCoatMask, false);
    }

    #if defined(_ADDITIONAL_LIGHTS)
    uint pixelLightCount = GetAdditionalLightsCount();
    LIGHT_LOOP_BEGIN(pixelLightCount)
        Light light = GetAdditionalLight(lightIndex, inputData.positionWS, shadowMask);
        #if defined(_LIGHT_LAYERS)
        if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
        #endif
        {
            lightingData.additionalLightsColor += LightingPhysicallyBased(
                brdfData, brdfDataClearCoat,
                light, inputData.normalWS, inputData.viewDirectionWS,
                clearCoatMask, false);
        }
    LIGHT_LOOP_END
    #endif

    half3 finalCol = CalculateLightingColor(lightingData, 1.0h);

    // Subtle Purkinje mesopic twilight shift (skipped on neutral MidGrey18 calibration targets)
    if (skipMesopic < 0.5h && _Stage8MesopicFactor > 0.01)
    {
        half lum = dot(finalCol, half3(0.2126h, 0.7152h, 0.0722h));
        half scotopicMask = saturate(1.0h - smoothstep(0.01h, 0.22h, lum)) * (half)_Stage8MesopicFactor;
        half3 purkinjeTint = half3(0.76h, 0.90h, 1.18h);
        finalCol = lerp(finalCol, finalCol * purkinjeTint, scotopicMask * 0.42h);
    }

    return max(finalCol, 0.0h);
}

#endif
