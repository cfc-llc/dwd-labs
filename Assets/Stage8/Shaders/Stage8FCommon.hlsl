#ifndef STAGE8F_COMMON_INCLUDED
#define STAGE8F_COMMON_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#ifndef _CLEARCOAT
#define _CLEARCOAT 1
#endif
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

TEXTURE2D(_Stage8TerrainHeightTex);
SAMPLER(sampler_Stage8TerrainHeightTex);
float4 _Stage8TerrainHeightRect; // (minX, minZ, invW, invH)
float _Stage8HasTerrainHeight;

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
float _Stage8SunSpecularScale;
float3 _Stage8TankBasePosWS;
float3 _Stage8RainDirWorld;
float _Stage8PuddleTime;
float _Stage8MicroNormalStrength;
float _Stage8ShadowSoftness;
float _Stage8ShadowTaps;
float4 _Stage8RainLightPos[6];
float4 _Stage8RainLightCol[6];

void Stage8EvalRainLocalLights(float3 posWS, float3 viewDirWS, out float3 addCol, out float alphaBoost)
{
    addCol = float3(0.0, 0.0, 0.0);
    alphaBoost = 0.0;
    [unroll]
    for (int i = 0; i < 6; i++)
    {
        float4 lp = _Stage8RainLightPos[i];
        if (lp.w <= 0.0001) continue;
        float4 lc = _Stage8RainLightCol[i];
        float3 dv = posWS - lp.xyz;
        float dist = length(dv);
        float t = saturate(1.0 - dist * lp.w);
        if (t <= 0.0) continue;
        float atten = (t * t) / (1.0 + dist * dist * 0.009);
        float3 ldir = dv / max(dist, 0.001);
        float phase = 0.55 + 0.65 * pow(saturate(dot(viewDirWS, -ldir) * 0.5 + 0.5), 2.0);
        float3 contrib = lc.rgb * (atten * phase);
        addCol += contrib;
        alphaBoost += dot(contrib, float3(0.3, 0.5, 0.2)) * lc.w;
    }
}
float _Stage8UseNativeAgX;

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

// Evaluate top-down RainOcclusion soft RGBAHalf texture (R=dilatedRoofY, G=softSlantShelter, B=softSkyAO, A=groundY)
float Stage8SampleRainShelter(float3 posWS)
{
    if (_Stage8RainOccYRange.z < 0.5)
        return 0.0;
    float2 uv = float2((posWS.x - _Stage8RainOccRect.x) * _Stage8RainOccRect.z,
                       (posWS.z - _Stage8RainOccRect.y) * _Stage8RainOccRect.w);
    if (any(uv <= 0.005) || any(uv >= 0.995))
        return 0.0;
    float4 occ = SAMPLE_TEXTURE2D_LOD(_Stage8RainOccTex, sampler_Stage8RainOccTex, uv, 0);
    float underRoof = smoothstep(0.18, 0.85, occ.r - posWS.y);
    return saturate(occ.g * underRoof);
}

// Single-tap filtered overhead exposure (1=exposed, 0=sheltered) and multi-scale canopy/tank sky AO
void Stage8SampleRainOccAndSkyAO(float3 posWS, out float exposed, out float skyAO)
{
    exposed = 1.0;
    skyAO = 1.0;
    if (_Stage8RainOccYRange.z < 0.5)
        return;
    float2 uv = float2((posWS.x - _Stage8RainOccRect.x) * _Stage8RainOccRect.z,
                       (posWS.z - _Stage8RainOccRect.y) * _Stage8RainOccRect.w);
    if (any(uv <= 0.005) || any(uv >= 0.995))
        return;

    float4 occ = SAMPLE_TEXTURE2D_LOD(_Stage8RainOccTex, sampler_Stage8RainOccTex, uv, 0);
    float isGround = 1.0 - smoothstep(0.55, 1.35, posWS.y - occ.a);
    float underRoof = max(isGround, smoothstep(0.18, 0.85, occ.r - posWS.y));
    float edgeN = Stage8ValueNoise(posWS.xz * 0.55 + float2(3.1, -2.4)) * 0.62
                + Stage8ValueNoise(posWS.xz * 1.45 - float2(1.7, 4.9)) * 0.38;
    float shelterBase = saturate(occ.g * underRoof);
    float shelter = saturate(shelterBase + (edgeN - 0.5) * 0.26 * (4.0 * shelterBase * (1.0 - shelterBase)));
    exposed = saturate(1.0 - shelter * 0.68);
    float aoBlock = saturate(occ.b * underRoof);
    skyAO = clamp(1.0 - aoBlock * 0.72, 0.28, 1.0);
}

// Project world-space heightfield XZ slope directly perpendicular to wn (matches Godot delta_w, zero wn.y=0.92 discontinuity)
float3 Stage8PerturbNormalWS(float3 wn, float2 slopeXY)
{
    float3 deltaW = float3(-slopeXY.x, 0.0, -slopeXY.y);
    deltaW -= wn * dot(deltaW, wn);
    return SafeNormalize(wn + deltaW);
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

uint3 Stage8Pcg3dU(uint3 v)
{
    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    return v;
}

float3 Stage8RockH3(int2 p, uint seed)
{
    uint3 v = uint3((uint)(p.x + 16384), (uint)(p.y + 16384), seed);
    return (float3)Stage8Pcg3dU(v) * (1.0 / 4294967295.0);
}

float Stage8RockVNoise2(float2 p)
{
    int2 ip = (int2)floor(p);
    float2 f = frac(p);
    float2 u = f * f * (3.0 - 2.0 * f);
    float a = Stage8RockH3(ip, 19u).x;
    float b = Stage8RockH3(ip + int2(1, 0), 19u).x;
    float c = Stage8RockH3(ip + int2(0, 1), 19u).x;
    float d = Stage8RockH3(ip + int2(1, 1), 19u).x;
    return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
}

// 3-layer Nyquist-antialiased stochastic raindrops + macro patch clusters + active/frozen rain pulse
float3 Stage8EvalRockBeads2D(float2 p, float rainT, float patchBias, float topBoost, uint seed)
{
    float fwMin = min(length(ddx(p)), length(ddy(p)));
    float fwMax = max(length(ddx(p)), length(ddy(p)));
    float nyq = 1.0 - smoothstep(0.45, 1.35, lerp(fwMin, fwMax, 0.25));
    if (nyq < 0.02)
        return 0.0;

    float nLo = Stage8RockVNoise2(p * 0.21 + float2((float)seed * 0.13, 2.7));
    float nMi = Stage8RockVNoise2(p * 0.57 - float2(4.1, (float)seed * 0.09));
    float macro = smoothstep(0.28, 0.80, nLo * 0.65 + nMi * 0.35 + patchBias);

    float cov0 = 0.0;
    float2 n0 = 0.0;
    if (topBoost > 0.05)
    {
        float2x2 rot0 = float2x2(0.9205, -0.3907, 0.3907, 0.9205);
        float2x2 rot0Inv = float2x2(0.9205, 0.3907, -0.3907, 0.9205);
        float2 p0 = mul(rot0, p * 0.62) + float2(-2.9, 4.1);
        float fw0Min = min(length(ddx(p0)), length(ddy(p0)));
        float fw0Max = max(length(ddx(p0)), length(ddy(p0)));
        float nyq0 = 1.0 - smoothstep(0.45, 1.35, lerp(fw0Min, fw0Max, 0.25));
        int2 c0 = (int2)floor(p0);
        float2 f0 = frac(p0);
        float3 h0 = Stage8RockH3(c0, seed + 11u);
        float2 ctr0 = float2(0.25 + h0.x * 0.50, 0.25 + h0.y * 0.50);
        float keep0 = step(lerp(0.78, 0.38, macro), h0.z);
        float cyc0 = frac(rainT * (0.11 + 0.13 * frac(h0.y * 6.1)) + h0.x * 13.7);
        float pulse0 = (frac(h0.z * 4.3) > 0.60) ? (smoothstep(0.0, 0.16, cyc0) * (1.0 - smoothstep(0.84, 0.99, cyc0))) : 1.0;
        float r0 = lerp(0.11, 0.26, frac(h0.z * 9.31)) * lerp(0.86, 1.08, pulse0);
        float2 d0 = (f0 - ctr0) / max(r0, 0.001);
        cov0 = smoothstep(1.0, 0.54, dot(d0, d0)) * keep0 * pulse0 * topBoost * nyq0;
        n0 = mul(rot0Inv, d0 * (cov0 * 1.10));
    }

    int2 c1 = (int2)floor(p);
    float2 f1 = frac(p);
    float3 h1 = Stage8RockH3(c1, seed);
    float2 ctr1 = float2(0.25 + h1.x * 0.50, 0.25 + h1.y * 0.50);
    float k1Hi = lerp(0.88, 0.72, topBoost);
    float k1Lo = lerp(0.50, 0.20, topBoost);
    float keep1 = step(lerp(k1Hi, k1Lo, macro), h1.z);
    float cyc1 = frac(rainT * (0.14 + 0.16 * frac(h1.x * 5.7)) + h1.y * 11.3);
    float pulse1 = (frac(h1.z * 3.7) > 0.62) ? (smoothstep(0.0, 0.16, cyc1) * (1.0 - smoothstep(0.84, 0.99, cyc1))) : 1.0;
    float r1 = lerp(0.075, 0.21, frac(h1.z * 7.13)) * lerp(0.85, 1.08, pulse1);
    float2 d1 = (f1 - ctr1) / max(r1, 0.001);
    float cov1 = smoothstep(1.0, 0.54, dot(d1, d1)) * keep1 * pulse1;
    float2 n1 = d1 * (cov1 * 1.00);

    float2x2 rot2 = float2x2(0.777, -0.629, 0.629, 0.777);
    float2x2 rot2Inv = float2x2(0.777, 0.629, -0.629, 0.777);
    float2 p2 = mul(rot2, p * 1.97) + float2(5.3, -3.9);
    float fw2Min = min(length(ddx(p2)), length(ddy(p2)));
    float fw2Max = max(length(ddx(p2)), length(ddy(p2)));
    float nyq2 = 1.0 - smoothstep(0.45, 1.35, lerp(fw2Min, fw2Max, 0.25));
    int2 c2 = (int2)floor(p2);
    float2 f2 = frac(p2);
    float3 h2 = Stage8RockH3(c2, seed + 29u);
    float2 ctr2 = float2(0.25 + h2.x * 0.50, 0.25 + h2.y * 0.50);
    float k2Hi = lerp(0.90, 0.76, topBoost);
    float k2Lo = lerp(0.60, 0.26, topBoost);
    float keep2 = step(lerp(k2Hi, k2Lo, macro), h2.z);
    float cyc2 = frac(rainT * (0.20 + 0.18 * frac(h2.y * 4.3)) + h2.x * 9.7);
    float pulse2 = (frac(h2.z * 5.1) > 0.55) ? (smoothstep(0.0, 0.15, cyc2) * (1.0 - smoothstep(0.82, 0.99, cyc2))) : 1.0;
    float r2 = lerp(0.070, 0.19, frac(h2.z * 11.7)) * lerp(0.85, 1.08, pulse2);
    float2 d2 = (f2 - ctr2) / max(r2, 0.001);
    float cov2 = smoothstep(1.0, 0.52, dot(d2, d2)) * keep2 * pulse2 * nyq2;
    float2 n2 = mul(rot2Inv, d2 * (cov2 * 0.80));

    float covOut = saturate(max(max(cov0, cov1), cov2 * 0.90) * nyq);
    float2 nOut = (n0 + n1 * (1.0 - cov0 * 0.60) + n2 * (1.0 - max(cov0, cov1) * 0.65)) * nyq;
    return float3(covOut, nOut.x, nOut.y);
}

// Sticky-slip gravity sliding side/cliff drips (stops/freezes cleanly when flowTime pauses)
float3 Stage8EvalDripLayer(float2 uvDown, float rainT, uint seed)
{
    float nyq = 1.0 - smoothstep(0.35, 0.98, length(fwidth(uvDown)));
    if (nyq < 0.02)
        return 0.0;

    int ix = (int)floor(uvDown.x);
    float fx = frac(uvDown.x);
    float3 hc = Stage8RockH3(int2(ix, (int)seed), 71u);
    float ySlotF = uvDown.y * 0.36;
    int iy = (int)floor(ySlotF);
    float fy = frac(ySlotF);
    float3 hs = Stage8RockH3(int2(ix, iy), seed + 41u);
    if (hs.z < 0.46)
        return 0.0;

    float xCtr = 0.32 + hc.x * 0.36 + sin(uvDown.y * (1.1 + hc.y * 0.8) + hc.z * 6.2831853) * 0.085;
    float dx = fx - xCtr;
    float ct = frac(rainT * (0.22 + hs.x * 0.24) + hs.y * 17.3);
    float slip = smoothstep(0.14, 0.44, ct) * 0.44 + smoothstep(0.54, 0.88, ct) * 0.44;
    float headY = 0.09 + slip;
    float vis = smoothstep(0.0, 0.10, ct) * (1.0 - smoothstep(0.84, 0.98, ct));
    float headR = lerp(0.085, 0.145, hs.y) * vis;
    float2 dh = float2(dx, (fy - headY) / (0.36 * 1.35));
    float2 dhn = dh / max(headR, 0.001);
    float headCov = smoothstep(1.0, 0.42, dot(dhn, dhn)) * vis;
    float2 headN = dhn * (headCov * 1.15);

    float wakeDy = (headY - fy) / 0.36;
    float trailLen = lerp(0.55, 1.40, hs.x) * smoothstep(0.14, 0.55, ct);
    float along = saturate(wakeDy / max(trailLen, 0.01));
    float trailIn = step(0.0, wakeDy) * (1.0 - smoothstep(0.52, 1.0, along)) * smoothstep(0.0, 0.08, fy) * vis;
    float wTrail = headR * lerp(0.46, 0.18, along);
    float txN = clamp(dx / max(wTrail, 0.001), -1.2, 1.2);
    float trailCov = smoothstep(1.0, 0.32, abs(txN)) * trailIn * 0.80;
    float2 trailN = float2(txN * trailCov * 0.60, 0.0);

    return float3(saturate(max(headCov, trailCov) * nyq), lerp(trailN, headN, headCov) * nyq);
}

float3 Stage8EvalSlidingDrips(float2 uvDown, float rainT, uint seed)
{
    float3 d1 = Stage8EvalDripLayer(uvDown, rainT, seed);
    float3 d2 = Stage8EvalDripLayer(uvDown * 1.31 + float2(0.53, 1.39), rainT + 1.7, seed + 109u);
    return float3(saturate(max(d1.x, d2.x)), d1.yz + d2.yz * (1.0 - d1.x * 0.65));
}

// Unified Non-Repeating Dynamic/Frozen Convex Rain Beads + Sticky-Slip Side Drips + Upward Coalesced Puddles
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
    if (wetness <= 0.02 || beadDensityMult <= 0.01)
        return;

    float upOrient = lerp(0.12, 1.0, smoothstep(-0.35, 0.55, wn.y));
    float topBoost = smoothstep(0.25, 0.88, wn.y);
    float sideMask = (1.0 - smoothstep(0.55, 0.90, abs(wn.y))) * smoothstep(-0.15, 0.25, wn.y);
    float sideScale = lerp(0.55, 1.0, topBoost);
    float patchBias = lerp(-0.18, 0.24, saturate(topBoost * saturate(beadDensityMult)));

    float3 wabs = pow(abs(wn), 4.0);
    wabs /= max(wabs.x + wabs.y + wabs.z, 1e-4);

    float2 uvX = float2(localOrWorldPos.z, -localOrWorldPos.y);
    float2 uvY = localOrWorldPos.xz;
    float2 uvZ = float2(localOrWorldPos.x, -localOrWorldPos.y);

    float3 rbX = (wabs.x > 0.05) ? Stage8EvalRockBeads2D(uvX * 5.8, flowTime, -0.10, 0.0, 29u) : 0.0;
    float3 rbY = (wabs.y > 0.05) ? Stage8EvalRockBeads2D(uvY * 5.8, flowTime, patchBias, topBoost, 61u) : 0.0;
    float3 rbZ = (wabs.z > 0.05) ? Stage8EvalRockBeads2D(uvZ * 5.8, flowTime, -0.10, 0.0, 97u) : 0.0;
    float covB = (wabs.x * rbX.x * sideScale + wabs.y * rbY.x + wabs.z * rbZ.x * sideScale) * upOrient * saturate(beadDensityMult);

    float3 rdX = (sideMask > 0.05 && wabs.x > 0.05) ? Stage8EvalSlidingDrips(uvX * 2.6, flowTime, 157u) : 0.0;
    float3 rdZ = (sideMask > 0.05 && wabs.z > 0.05) ? Stage8EvalSlidingDrips(uvZ * 2.6, flowTime, 223u) : 0.0;
    float covD = (wabs.x * rdX.x + wabs.z * rdZ.x) * sideMask;

    // Gentle upward coalesced shallow puddle film patches
    float poolFbm = Stage8Fbm3(localOrWorldPos.xz * 4.2 + float2(1.4, -2.3));
    float topPool = smoothstep(0.56, 0.78, poolFbm) * smoothstep(0.72, 0.94, wn.y) * wetness;

    beadMask = saturate(max(max(covB, covD), topPool * 0.70) * wetness);
    if (beadMask > 0.01)
    {
        float3 dnX = (float3(0.0, -rbX.z, rbX.y) * (sideScale * upOrient) + float3(0.0, -rdX.z, rdX.y) * sideMask) * wabs.x;
        float3 dnY = float3(rbY.y, 0.0, rbY.z) * (upOrient * wabs.y);
        float3 dnZ = (float3(rbZ.y, -rbZ.z, 0.0) * (sideScale * upOrient) + float3(rdZ.y, -rdZ.z, 0.0) * sideMask) * wabs.z;
        float3 bTot = (dnX + dnY + dnZ) * saturate(wetness * saturate(beadDensityMult));
        bTot -= wn * dot(bTot, wn);
        float3 beadN = SafeNormalize(wn + bTot * (0.72 * (1.0 - topPool * 0.75)));
        outNormalWS = beadN;
        outClearCoat = saturate(max(beadMask * 0.68, topPool * 0.55));
    }
}

// Unified Camera-Rotation-Aware Fine Quartz Micro-Glints (Godot v13r1301 parity)
// Irregular patchy crystal sparkles shifting smoothly when rotating or translating camera.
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
    if (_Stage8OptMicroOptics < 0.5 || closeDetail <= 0.02 || weatherMode > 1.5 || _Stage8MesopicFactor >= 0.90)
        return 0.0h;

    float3 camBack = SafeNormalize(-GetViewForwardDir());
    float distCam = length(_Stage8ActiveCamPos - posWS);
    float3 glintEye = _Stage8ActiveCamPos - camBack * min(0.40, distCam * 0.35);
    float3 headView = SafeNormalize(glintEye - posWS);
    float3 glintView = SafeNormalize(lerp(headView, camBack, 0.76));

    float3 unW = float3(
        Stage8ValueNoise(posWS.xz * 0.38 + float2(posWS.y * 0.28, posWS.y * 0.28)) - 0.5,
        0.18 * (Stage8ValueNoise(posWS.zy * 0.55) - 0.5),
        Stage8ValueNoise(posWS.xy * 0.38 - float2(3.7, 1.9)) - 0.5
    ) * 1.35;
    float3 patchWn = SafeNormalize(wn + unW);
    float3 glintL = (localWet < 0.5) ? SafeNormalize(mainLightDir) : SafeNormalize(_Stage8SkyBreakDir);
    float3 halfR = SafeNormalize(glintL + glintView);
    float macroSlope = smoothstep(0.32, 0.78, max(dot(patchWn, halfR), 0.0));
    float veinCluster = smoothstep(0.24, 0.66, Stage8ValueNoise(posWS.xz * 0.52 + float2(posWS.y * 0.38, 3.1)));

    float3 cp1 = posWS * 38.0;
    int3 cid1 = (int3)floor(cp1);
    float3 rh1 = (float3)Stage8Pcg3dU((uint3)(cid1 + int3(8192, 8192, 8192))) * (1.0 / 4294967295.0);
    float3 ctr1 = float3(0.26 + rh1.x * 0.48, 0.26 + rh1.y * 0.48, 0.26 + frac(rh1.z * 7.3) * 0.48);
    float cm1 = 1.0 - smoothstep(0.08, 0.26, length(frac(cp1) - ctr1));
    float nyq1 = 1.0 - smoothstep(0.55, 1.45, lerp(min(length(ddx(cp1)), length(ddy(cp1))), max(length(ddx(cp1)), length(ddy(cp1))), 0.35));
    float3 jt1 = float3(rh1.x, rh1.y, frac(rh1.x * 13.7 + rh1.y * 7.3)) - 0.5;
    float3 rn1 = SafeNormalize(wn + jt1 * 0.80);

    float3 cp2 = posWS * 64.0;
    int3 cid2 = (int3)floor(cp2);
    float3 rh2 = (float3)Stage8Pcg3dU((uint3)(cid2 + int3(16384, 16384, 16384))) * (1.0 / 4294967295.0);
    float3 ctr2 = float3(0.26 + rh2.x * 0.48, 0.26 + rh2.y * 0.48, 0.26 + frac(rh2.z * 11.7) * 0.48);
    float cm2 = 1.0 - smoothstep(0.08, 0.26, length(frac(cp2) - ctr2));
    float nyq2 = (1.0 - smoothstep(0.55, 1.45, lerp(min(length(ddx(cp2)), length(ddy(cp2))), max(length(ddx(cp2)), length(ddy(cp2))), 0.35))) * (1.0 - smoothstep(8.0, 24.0, distCam));
    float3 jt2 = float3(rh2.x, rh2.y, frac(rh2.x * 11.3 + rh2.y * 5.9)) - 0.5;
    float3 rn2 = SafeNormalize(wn + jt2 * 0.82);

    float3 cp3 = posWS * 92.0;
    int3 cid3 = (int3)floor(cp3);
    float3 rh3 = (float3)Stage8Pcg3dU((uint3)(cid3 + int3(24576, 24576, 24576))) * (1.0 / 4294967295.0);
    float3 ctr3 = float3(0.26 + rh3.x * 0.48, 0.26 + rh3.y * 0.48, 0.26 + frac(rh3.z * 17.3) * 0.48);
    float cm3 = 1.0 - smoothstep(0.08, 0.25, length(frac(cp3) - ctr3));
    float nyq3 = (1.0 - smoothstep(0.55, 1.45, lerp(min(length(ddx(cp3)), length(ddy(cp3))), max(length(ddx(cp3)), length(ddy(cp3))), 0.35))) * (1.0 - smoothstep(5.0, 15.0, distCam));
    float3 jt3 = float3(rh3.x, rh3.y, frac(rh3.x * 17.1 + rh3.y * 9.3)) - 0.5;
    float3 rn3 = SafeNormalize(wn + jt3 * 0.84);

    float dfR = closeDetail * (1.0 - _Stage8MesopicFactor) * veinCluster * macroSlope;
    if (localWet < 0.5)
    {
        float sp1 = pow(max(dot(rn1, halfR), 0.0), 240.0) * step(0.18, rh1.z) * cm1 * nyq1;
        float sp2 = pow(max(dot(rn2, halfR), 0.0), 240.0) * step(0.20, rh2.z) * cm2 * nyq2;
        float sp3 = pow(max(dot(rn3, halfR), 0.0), 260.0) * step(0.22, rh3.z) * cm3 * nyq3;
        float comb = (sp1 * 0.72 + sp2 * 0.58 + sp3 * 0.46) * (1.0 - localWet * 2.0) * dfR;
        return (half3)(float3(1.0, 0.94, 0.80) * clamp(comb * 1.15, 0.0, 1.08));
    }
    else
    {
        float spw1 = pow(max(dot(rn1, halfR), 0.0), 180.0) * step(0.24, rh1.z) * cm1 * nyq1;
        float spw2 = pow(max(dot(rn2, halfR), 0.0), 180.0) * step(0.26, rh2.z) * cm2 * nyq2;
        float combW = (spw1 * 0.70 + spw2 * 0.50) * localWet * dfR;
        return (half3)(float3(0.78, 0.84, 0.92) * clamp(combW * 0.30, 0.0, 0.30));
    }
}

float Stage8SampleGroundHeight(float3 posWS)
{
    if (_Stage8HasTerrainHeight > 0.5)
    {
        float2 uv = float2((posWS.x - _Stage8TerrainHeightRect.x) * _Stage8TerrainHeightRect.z,
                           (posWS.z - _Stage8TerrainHeightRect.y) * _Stage8TerrainHeightRect.w);
        return SAMPLE_TEXTURE2D_LOD(_Stage8TerrainHeightTex, sampler_Stage8TerrainHeightTex, saturate(uv), 0).r;
    }
    if (_Stage8RainOccYRange.z > 0.5)
    {
        float2 uv = float2((posWS.x - _Stage8RainOccRect.x) * _Stage8RainOccRect.z,
                           (posWS.z - _Stage8RainOccRect.y) * _Stage8RainOccRect.w);
        if (all(uv > 0.005) && all(uv < 0.995))
            return SAMPLE_TEXTURE2D_LOD(_Stage8RainOccTex, sampler_Stage8RainOccTex, uv, 0).a;
    }
    return 0.0;
}

void Stage8EvalGroundProximityDust(
    float3 posWS,
    float3 wn,
    float localWet,
    float maxHeight,
    float maxStrength,
    out float dustMask,
    out float3 dustCol,
    out float dustRough)
{
    float groundH = Stage8SampleGroundHeight(posWS);
    float aboveLake = smoothstep(-1.58, -1.15, groundH) * smoothstep(-1.62, -1.30, posWS.y);
    float h = max(posWS.y - groundH, 0.0);

    float2 horiz = posWS.xz;
    float up = posWS.y;
    float nLo = Stage8ValueNoise(horiz * 0.34 + float2(up * 0.28, 1.7));
    float nMd = Stage8ValueNoise(horiz * 1.18 - float2(up * 0.85 + 3.1, 4.9));
    float nHi = Stage8ValueNoise(horiz * 3.85 + float2(up * 2.40, -2.3));
    float nClump = Stage8Fbm3(horiz * 0.55 + float2(up * 0.42 - 2.1, 3.7));

    float localReach = maxHeight * lerp(0.42, 1.55, nLo * 0.62 + nClump * 0.38);
    float t = saturate(h / max(localReach, 0.15));
    float heightCurve = pow(1.0 - t, 1.70);

    float concVar = lerp(0.38, 1.22, smoothstep(0.16, 0.84, nClump * 0.50 + nMd * 0.32 + nHi * 0.18));
    float baseContact = smoothstep(0.28, 0.0, t) * lerp(0.32, 0.65, nMd);
    float upCatch = lerp(0.74, 1.18, smoothstep(-0.35, 0.65, wn.y));

    dustMask = saturate(heightCurve * max(concVar, baseContact) * upCatch * aboveLake * maxStrength);
    float3 dryDustCol = float3(0.56, 0.175, 0.052) * lerp(0.84, 1.16, nHi * 0.6 + nMd * 0.4);
    float3 wetMudCol = float3(0.125, 0.042, 0.016) * lerp(0.80, 1.18, nHi * 0.6 + nMd * 0.4);
    dustCol = lerp(dryDustCol, wetMudCol, saturate(localWet));
    dustRough = lerp(0.92, 0.44, saturate(localWet));
}

// Soft analytical cloud canopy shadow transmittance (replaces hard binary alphatest cutout cloud shadows)
half Stage8SampleCloudShadowTransmittance(float3 posWS, float3 sunDir)
{
    float cov = _Stage8CloudCoverage;
    if (cov <= 0.01)
        return 1.0h;

    float2 hitXZ = posWS.xz + sunDir.xz * (max(200.0 - posWS.y, 0.0) / max(sunDir.y, 0.18));
    float2 p = hitXZ * 0.0052;
    float2 warp = float2(Stage8Fbm3(p * 0.65 + float2(2.3, 4.1)), Stage8Fbm3(p * 0.65 - float2(5.1, 1.7)));
    float raw = Stage8Fbm3(p + (warp - 0.5) * 1.45);
    float cloudVal = saturate((raw - 0.30) / 0.42);

    if (_Stage8CloudBreakStrength > 0.01)
    {
        float distB = length(hitXZ - _Stage8CloudBreakCenterXZ.xy);
        float edgeNoise = (Stage8Fbm3(p * 1.8 + float2(9.2, -3.4)) - 0.5) * 0.70;
        float breakR = max(_Stage8CloudBreakCenterXZ.z, 125.0);
        float radial = smoothstep(breakR * 1.15, breakR * 0.25, distB + edgeNoise * breakR * 0.65);
        float gapRays = smoothstep(0.25, 0.78, Stage8Fbm3(p * 2.9 - float2(4.1, 6.7)));
        cloudVal -= _Stage8CloudBreakStrength * radial * lerp(0.32, 0.92, gapRays);
    }
    else if (cov < 0.35)
    {
        float distOasisSun = length(hitXZ - float2(302.0, -122.0));
        float noonClear = smoothstep(260.0, 120.0, distOasisSun);
        cloudVal -= noonClear * 0.65;
    }

    float thresh = 1.0 - clamp(cov, 0.0, 0.98);
    float occ = smoothstep(thresh - 0.12, thresh + 0.16, cloudVal);
    return (half)(1.0 - occ * lerp(0.58, 0.72, saturate(_Stage8Wetness)));
}

// Rotated Vogel-disk Main Light soft shadow filter (smooth natural penumbra without hard razor edges)
half Stage8SampleSoftMainShadow(float4 shadowCoord, float3 posWS, float2 screenUV, half NdotL)
{
#if (defined(_MAIN_LIGHT_SHADOWS) || defined(_MAIN_LIGHT_SHADOWS_CASCADE)) && !defined(_MAIN_LIGHT_SHADOWS_SCREEN)
    if (BEYOND_SHADOW_FAR(shadowCoord))
        return 1.0h;

    half cascadeIdx = 0.0h;
    #if defined(_MAIN_LIGHT_SHADOWS_CASCADE)
        cascadeIdx = ComputeCascadeIndex(posWS);
        if (cascadeIdx >= 4.0h)
            return 1.0h;
    #endif

    // Keep penumbra world width soft and consistent across all cascades
    float cascadeScale = (cascadeIdx < 0.5h) ? 1.0 : ((cascadeIdx < 1.5h) ? 0.72 : ((cascadeIdx < 2.5h) ? 0.52 : 0.36));
    float softScale = max(_Stage8ShadowSoftness, 0.85);
    float radiusTexels = softScale * 3.4 * cascadeScale;

    #if defined(_MAIN_LIGHT_SHADOWS_CASCADE)
        float2 quadOrigin = floor(shadowCoord.xy * 2.0) * 0.5;
        float2 quadMin = quadOrigin + _MainLightShadowmapSize.xy * 1.5;
        float2 quadMax = quadOrigin + 0.5 - _MainLightShadowmapSize.xy * 1.5;
    #else
        float2 quadMin = _MainLightShadowmapSize.xy * 1.5;
        float2 quadMax = 1.0 - quadMin;
    #endif

    // Interleaved gradient noise per pixel rotates the Vogel disk to eliminate visible tap banding
    float2 pix = screenUV * _ScreenParams.xy;
    float phi = frac(52.9829189 * frac(dot(pix, float2(0.06711056, 0.00583715)))) * 6.2831853;

    int taps = (_Stage8ShadowTaps > 8.0) ? 16 : 6;
    float2 maxRadiusUV = radiusTexels * _MainLightShadowmapSize.xy;
    float slopeExtra = saturate(1.0 - (float)NdotL) * 0.00018;
    float sum = 0.0;
    [loop]
    for (int k = 0; k < taps; k++)
    {
        float f = ((float)k + 0.5) / (float)taps;
        float rNorm = sqrt(f);
        float ang = phi + (float)k * 2.39996323;
        float2 dir = float2(cos(ang), sin(ang));
        float2 suv = clamp(shadowCoord.xy + dir * (rNorm * maxRadiusUV), quadMin, quadMax);
        float zTest = shadowCoord.z - slopeExtra * rNorm * 0.5;
        sum += SAMPLE_TEXTURE2D_SHADOW(_MainLightShadowmapTexture, sampler_LinearClampCompare, float3(suv, zTest));
    }

    half atten = LerpWhiteTo((half)(sum / (float)taps), GetMainLightShadowParams().x);
    return lerp(atten, 1.0h, GetMainLightShadowFade(posWS));
#elif defined(_MAIN_LIGHT_SHADOWS_SCREEN)
    half4 shadowParams = GetMainLightShadowParams();
    half atten = LerpWhiteTo(SampleScreenSpaceShadowmap(shadowCoord), shadowParams.x);
    return lerp(atten, 1.0h, GetMainLightShadowFade(posWS));
#else
    return 1.0h;
#endif
}

// Full Forward+ URP 17.6 PBR Surface Lighting + Soft Main Light Shadows + Cluster Additional Lights + IBL + Mesopic shift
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
    half skipMesopic,
    half dielectricSpecScale)
{
    InputData inputData = (InputData)0;
    inputData.positionWS = posWS;
    inputData.normalWS = NormalizeNormalPerPixel(normalWS);
    inputData.viewDirectionWS = SafeNormalize(viewDirWS);
    inputData.shadowCoord = shadowCoord;
    inputData.normalizedScreenSpaceUV = screenUV;
#if defined(_SCREEN_SPACE_IRRADIANCE)
    // URP 17.7.0 signature: SampleScreenSpaceGI(float2 positionSS, float invPreExposureMultiplier)
    float2 scgiPosSS = screenUV * _ScaledScreenParams.xy;
    inputData.bakedGI = (half3)SampleScreenSpaceGI(scgiPosSS, GetInvPreExposureMultiplier());
#else
    inputData.bakedGI = SampleSH(inputData.normalWS);
#endif

    half smoothness = saturate(1.0h - roughness);
    half alpha = 1.0h;
    BRDFData brdfData;
    InitializeBRDFData(albedo, metallic, half3(0, 0, 0), smoothness, alpha, brdfData);

    // Calibrate non-metal F0 / grazing Fresnel (matches Godot dielectric SPECULAR=0.08..0.14 to avoid silvery wash at grazing night angles)
    if (metallic < 0.05h && dielectricSpecScale < 0.99h)
    {
        half ds = saturate(dielectricSpecScale);
        brdfData.specular *= ds;
        brdfData.grazingTerm = lerp(brdfData.specular.r, brdfData.grazingTerm, ds);
    }

    BRDFData brdfDataClearCoat = (BRDFData)0;
#if defined(_CLEARCOAT) || defined(_CLEARCOATMAP)
    InitializeBRDFDataClearCoat(clearCoatMask, clearCoatSmoothness, brdfData, brdfDataClearCoat);
#endif

    half4 shadowMask = half4(1, 1, 1, 1);
    AmbientOcclusionFactor aoFactor = CreateAmbientOcclusionFactor(screenUV, ao);
    Light mainLight = GetMainLight(inputData.shadowCoord, inputData.positionWS, shadowMask);
    half rawNoL = saturate(dot(inputData.normalWS, mainLight.direction));
    mainLight.shadowAttenuation = Stage8SampleSoftMainShadow(inputData.shadowCoord, inputData.positionWS, screenUV, rawNoL);
    mainLight.shadowAttenuation *= Stage8SampleCloudShadowTransmittance(inputData.positionWS, mainLight.direction);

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

    // Physical Noon Monument Valley warm terracotta desert-floor bounce (supplements single-bounce SCGI; zero in rain/aurora)
    float noonBounceMask = (1.0 - saturate(_Stage8Wetness)) * (1.0 - saturate(_Stage8MesopicFactor * 2.5));
    if (noonBounceMask > 0.01)
    {
        float bounceFacing = lerp(0.70, 1.12, saturate(1.0 - max(inputData.normalWS.y, 0.0) * 0.55));
        half3 desertBounceIrr = half3(0.068h, 0.024h, 0.016h) * (half)(noonBounceMask * aoFactor.indirectAmbientOcclusion * bounceFacing);
        lightingData.giColor += brdfData.diffuse * desertBounceIrr;
    }

    #if defined(_LIGHT_LAYERS)
    uint meshRenderingLayers = GetMeshRenderingLayer();
    if (IsMatchingLightLayer(mainLight.layerMask, meshRenderingLayers))
    #endif
    {
        half mainAtten = mainLight.shadowAttenuation * mainLight.distanceAttenuation * lerp(1.0h, aoFactor.directAmbientOcclusion, 0.35h);
        half NdotL = saturate(dot(inputData.normalWS, mainLight.direction));
        half3 radiance = mainLight.color * (mainAtten * NdotL);
        half specScale = (half)saturate(_Stage8SunSpecularScale);
        half3 mainBrdf = brdfData.diffuse;
        #ifndef _SPECULARHIGHLIGHTS_OFF
        half3 fullBrdf = brdfData.diffuse + brdfData.specular * DirectBRDFSpecular(brdfData, inputData.normalWS, mainLight.direction, inputData.viewDirectionWS);
        #if defined(_CLEARCOAT) || defined(_CLEARCOATMAP)
        half brdfCoat = kDielectricSpec.r * DirectBRDFSpecular(brdfDataClearCoat, inputData.normalWS, mainLight.direction, inputData.viewDirectionWS);
        half NoV = saturate(dot(inputData.normalWS, inputData.viewDirectionWS));
        half coatFresnel = kDielectricSpec.x + kDielectricSpec.a * Pow4(1.0h - NoV);
        fullBrdf = fullBrdf * (1.0h - clearCoatMask * coatFresnel) + brdfCoat * clearCoatMask;
        #endif
        mainBrdf = lerp(brdfData.diffuse, fullBrdf, specScale);
        #endif
        lightingData.mainLightColor += mainBrdf * radiance;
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

    half3 envMain = lightingData.giColor + lightingData.mainLightColor;
    half3 localHot = lightingData.additionalLightsColor + lightingData.emissionColor;

    // Hue-preserving highlight soft-knee fallback when _Stage8UseNativeAgX is off
    if (_Stage8UseNativeAgX < 0.5 && skipMesopic < 0.5h && _Stage8MesopicFactor < 0.35)
    {
        half cMax = max(envMain.r, max(envMain.g, envMain.b));
        if (cMax > 0.68h)
        {
            half knee = 0.68h + (cMax - 0.68h) / (1.0h + (cMax - 0.68h) * 0.65h);
            envMain *= (knee / cMax);
        }
        half hiLum = dot(envMain, half3(0.2126h, 0.7152h, 0.0722h));
        half hiDesat = smoothstep(0.55h, 1.90h, hiLum) * 0.09h;
        envMain = lerp(envMain, half3(hiLum, hiLum, hiLum), hiDesat);
    }

    // Cooler moonlit indigo Purkinje mesopic shift at night (never cools local warm firelight, headlights, or emissives)
    if (skipMesopic < 0.5h && _Stage8MesopicFactor > 0.01)
    {
        half lum = dot(envMain, half3(0.2126h, 0.7152h, 0.0722h));
        half hotLum = dot(localHot, half3(0.3h, 0.6h, 0.1h));
        half hotExempt = saturate(1.0h - smoothstep(0.03h, 0.25h, hotLum));
        half coolMask = lerp(0.35h, 1.0h, saturate(1.0h - smoothstep(0.02h, 0.55h, lum))) * (half)_Stage8MesopicFactor * hotExempt;
        half3 purkinjeTint = half3(0.76h, 0.92h, 1.18h);
        half3 coolMono = half3(lum * 0.76h, lum * 0.92h, lum * 1.16h);
        envMain = lerp(envMain, lerp(envMain * purkinjeTint, coolMono, 0.40h), coolMask * 0.52h);
    }

    half3 finalCol = envMain + localHot;

    return max(finalCol, 0.0h);
}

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
    return Stage8EvaluateLitPBR(
        posWS, normalWS, viewDirWS, shadowCoord, screenUV,
        albedo, metallic, roughness, ao, clearCoatMask, clearCoatSmoothness,
        emission, skipMesopic, 1.0h);
}

#endif
