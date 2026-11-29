Shader "Stage8F/Terrain"
{
    Properties
    {
        _BaseColor ("Base Sand Color", Color) = (0.76, 0.49, 0.31, 1)
        _DeepSandColor ("Basin / Slope Sand Color", Color) = (0.64, 0.37, 0.22, 1)
        _LakeBedColor ("Lake Bed Silt Color", Color) = (0.44, 0.36, 0.26, 1)
        _MossColor ("Oasis Moss Color", Color) = (0.28, 0.39, 0.19, 1)
        _LitterColor ("Canopy Litter Color", Color) = (0.34, 0.29, 0.19, 1)
        _IsLakeBed ("Is LakeBed", Float) = 0.0
        _LakeWaterY ("Lake Water Y", Float) = -1.65

        _SandNormalTex ("Sand Normal", 2D) = "bump" {}
        _SandRoughAoTex ("Sand Rough AO", 2D) = "white" {}
        _SandPatinaTex ("Sand Patina", 2D) = "white" {}
        _SandMicroNormalTex ("Sand Micro Normal", 2D) = "bump" {}
        _SandMicroHrTex ("Sand Micro Height Rough", 2D) = "white" {}
        _WaterStainNormalTex ("Water Stain Normal", 2D) = "bump" {}
        _WaterStainMaskRoughTex ("Water Stain Mask Rough", 2D) = "white" {}
        _OasisBiomeMap ("Oasis Biome Map", 2D) = "black" {}
        _OasisBiomeRect ("Oasis Biome Rect MinXZ MaxXZ", Vector) = (-220, -180, 220, 260)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }

        HLSLINCLUDE
        #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseColor;
            float4 _DeepSandColor;
            float4 _LakeBedColor;
            float4 _MossColor;
            float4 _LitterColor;
            float _IsLakeBed;
            float _LakeWaterY;
            float4 _OasisBiomeRect;
        CBUFFER_END

        TEXTURE2D(_SandNormalTex);           SAMPLER(sampler_SandNormalTex);
        TEXTURE2D(_SandRoughAoTex);          SAMPLER(sampler_SandRoughAoTex);
        TEXTURE2D(_SandPatinaTex);           SAMPLER(sampler_SandPatinaTex);
        TEXTURE2D(_SandMicroNormalTex);      SAMPLER(sampler_SandMicroNormalTex);
        TEXTURE2D(_SandMicroHrTex);          SAMPLER(sampler_SandMicroHrTex);
        TEXTURE2D(_WaterStainNormalTex);     SAMPLER(sampler_WaterStainNormalTex);
        TEXTURE2D(_WaterStainMaskRoughTex);  SAMPLER(sampler_WaterStainMaskRoughTex);
        TEXTURE2D(_OasisBiomeMap);           SAMPLER(sampler_OasisBiomeMap);

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 color : COLOR;
            float2 uv0 : TEXCOORD0;
            float4 uv1 : TEXCOORD1; // dm = posMacro - posNear
            float4 uv2 : TEXCOORD2; // xyz = fnMacro, w = concavity
            float4 uv3 : TEXCOORD3; // x = puddleDropNorm, y = shoreProx
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 posWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float4 color0 : COLOR;
            float  concavity : TEXCOORD2;
            float4 extraMask : TEXCOORD3;
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
        };

        void ComputeGeomorphWS(float3 posOS, float3 normalOS, float4 uv1, float4 uv2, out float3 outPosWS, out float3 outNormalWS)
        {
            float3 wpNear = TransformObjectToWorld(posOS);
            float hasMacroN = step(0.1, dot(uv2.xyz, uv2.xyz));
            float lodT = smoothstep(22.0, 68.0, length(wpNear - _Stage8ActiveCamPos)) * hasMacroN;
            float3 localV = posOS + uv1.xyz * lodT;
            outPosWS = TransformObjectToWorld(localV);
            float3 nnW = normalize(TransformObjectToWorldNormal(normalOS));
            float3 mnW = normalize(TransformObjectToWorldNormal(uv2.xyz) + float3(0.0, 1e-4, 0.0));
            outNormalWS = normalize(lerp(nnW, mnW, lodT));
        }

        Varyings Vert(Attributes input)
        {
            Varyings o;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, o);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
            ComputeGeomorphWS(input.positionOS.xyz, input.normalOS, input.uv1, input.uv2, o.posWS, o.normalWS);
            o.positionCS = TransformWorldToHClip(o.posWS);
            o.color0 = input.color;
            o.concavity = input.uv2.w;
            o.extraMask = float4(input.uv3.x, input.uv2.w, 0.0, input.uv3.y);
            return o;
        }

        // PCG3D integer hash & value noise matching Godot v13r1301 stage8f_terrain.gdshader 1:1
        float PcgNoise2(float2 p)
        {
            float2 i = floor(p);
            float2 f = frac(p);
            float2 u = f * f * (3.0 - 2.0 * f);
            float a = Stage8RockH3((int2)i, 17u).x;
            float b = Stage8RockH3((int2)i + int2(1, 0), 17u).x;
            float c = Stage8RockH3((int2)i + int2(0, 1), 17u).x;
            float d = Stage8RockH3((int2)i + int2(1, 1), 17u).x;
            return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
        }

        float3 PcgNoise2Grad(float2 p, uint seedZ)
        {
            float2 i = floor(p);
            float2 f = frac(p);
            float2 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
            float2 du = 30.0 * f * f * (f * (f - 2.0) + 1.0);
            int2 ip = (int2)i;
            float a = Stage8RockH3(ip, seedZ).x;
            float b = Stage8RockH3(ip + int2(1, 0), seedZ).x;
            float c = Stage8RockH3(ip + int2(0, 1), seedZ).x;
            float d = Stage8RockH3(ip + int2(1, 1), seedZ).x;
            float k1 = b - a;
            float k2 = c - a;
            float k3 = a - b - c + d;
            float val = a + k1 * u.x + k2 * u.y + k3 * u.x * u.y;
            float2 grad = float2(k1 + k3 * u.y, k2 + k3 * u.x) * du;
            return float3(val, grad);
        }

        float TerrainNyquistAA(float2 p)
        {
            return 1.0 - smoothstep(0.45, 1.10, length(fwidth(p)));
        }

        float3 EvalTerrainWaveNormal(float2 xz, float t)
        {
            float2 w = xz + float2(sin(xz.y * 0.31 + t * 0.35), cos(xz.x * 0.27 - t * 0.29)) * 0.95;
            float k1 = dot(w, float2(1.62, 0.58)) + t * 1.65;
            float k2 = dot(w, float2(-0.68, 1.89)) - t * 1.42;
            float k3 = dot(w, float2(1.37, -2.14)) + t * 2.15;
            float k4 = dot(w, float2(-2.41, -0.83)) - t * 1.85;
            float k5 = dot(w, float2(0.41, 2.76)) + t * 2.45;
            float2 g = 0.0;
            g += float2(1.62, 0.58) * cos(k1) * 0.048;
            g += float2(-0.68, 1.89) * cos(k2) * 0.038;
            g += float2(1.37, -2.14) * cos(k3) * 0.028;
            g += float2(-2.41, -0.83) * cos(k4) * 0.020;
            g += float2(0.41, 2.76) * cos(k5) * 0.014;
            return SafeNormalize(float3(-g.x, 1.0, -g.y));
        }

        float2 EvalSnellBedLanding(float2 ps, float3 lDir, float depth, float t)
        {
            float3 nw = EvalTerrainWaveNormal(ps, t);
            float3 r = refract(-lDir, nw, 0.7501875);
            return ps + r.xz * (depth / max(-r.y, 0.22));
        }

        half4 Frag(Varyings input) : SV_Target
        {
            UNITY_SETUP_INSTANCE_ID(input);
            Stage8ApplyPlanarClip(input.posWS);

            float3 posWS = input.posWS;
            float3 wn = normalize(input.normalWS);
            float3 viewVec = GetCameraPositionWS() - posWS;
            float distCam = length(viewVec);
            float3 viewDir = viewVec / max(distCam, 1e-4);
            float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
            float4 shadowCoord = TransformWorldToShadowCoord(posWS);
            float2 xz = posWS.xz;

            Light mainLight = GetMainLight();
            float3 lDir = SafeNormalize(mainLight.direction);

            // 1. Dual Far/Near Monument Valley terracotta sand (color & multi-scale wind-ripple + quartz grain parity w/ Godot)
            float3 vtxSand = (dot(input.color0.rgb, 1.0) > 0.02) ? input.color0.rgb : _BaseColor.rgb;
            float craterScorch = saturate((1.0 - input.color0.a) * 1.15);
            float3 baseSand = vtxSand * float3(1.02, 0.96, 0.92);
            baseSand = lerp(baseSand, baseSand * float3(0.36, 0.31, 0.27), craterScorch);
            float soilMacro = PcgNoise2(xz * 0.014 + float2(4.2, -1.7));
            float soilMed = PcgNoise2(xz * 0.048 - float2(2.3, 6.1));
            float soilT = soilMacro * 0.65 + soilMed * 0.35;
            float3 ochreVar = baseSand * float3(1.08, 1.03, 0.94);
            float3 siennaVar = baseSand * float3(0.90, 0.84, 0.80);
            float3 sandCol = lerp(siennaVar, ochreVar, smoothstep(0.22, 0.78, soilT));

            float effLakebed = _IsLakeBed * (1.0 - smoothstep(-1.75, -0.95, posWS.y));
            float2 warpVec = float2(PcgNoise2(xz * 0.025), PcgNoise2(xz * 0.025 + float2(5.1, 2.7))) - 0.5;
            float farW = smoothstep(26.0, 88.0, distCam);
            float nearW = 1.0 - smoothstep(16.0, 56.0, distCam);
            float3 pat = SAMPLE_TEXTURE2D(_SandPatinaTex, sampler_SandPatinaTex, xz * 0.042).rgb / 0.90;
            sandCol *= lerp(float3(1.0, 1.0, 1.0), pat, lerp(0.30, 0.16, farW) * (1.0 - effLakebed * 0.45));

            // Far Macro Base-Color Set (wind-swept Monument Valley rust/ochre bands + piecewise-flat macro patina)
            float2 windDir = normalize(float2(0.84, -0.54));
            float2 windPerp = float2(-windDir.y, windDir.x);
            float2 macroWarp = float2(PcgNoise2(xz * 0.0085 + float2(7.3, -3.1)), PcgNoise2(xz * 0.0085 + float2(-4.8, 9.2))) - 0.5;
            float2 wXZ = xz + macroWarp * 28.0;
            float macBand = PcgNoise2(float2(dot(wXZ, windPerp) * 0.011, dot(wXZ, windDir) * 0.0055) + float2(2.1, -5.4));
            float macPatch = PcgNoise2(wXZ * 0.022 + float2(-6.3, 3.8)) * 0.62 + PcgNoise2(wXZ * 0.052 - float2(1.9, 7.2)) * 0.38;
            float3 patMac = SAMPLE_TEXTURE2D(_SandPatinaTex, sampler_SandPatinaTex, xz * 0.013).rgb / 0.90;
            float3 patMacBoost = clamp(1.0 + (patMac - 1.0) * 1.6, 0.82, 1.14);
            float3 deepRust = baseSand * float3(0.76, 0.63, 0.58);
            float3 paleOchre = baseSand * float3(1.20, 1.13, 1.00);
            float3 macroSandCol = lerp(deepRust, paleOchre, smoothstep(0.18, 0.82, macBand * 0.58 + macPatch * 0.42))
                                * lerp(float3(1.0, 1.0, 1.0), patMacBoost, 0.48);
            sandCol = lerp(sandCol, macroSandCol, lerp(0.42, 0.92, farW) * (1.0 - effLakebed * 0.65));

            float microMult = lerp(0.35, 1.0, _Stage8OptMicroOptics);
            float fineFade = 1.0 - smoothstep(50.0, 145.0, distCam);
            float farNormFade = 1.0 - smoothstep(780.0, 1450.0, distCam);
            float nearNormFade = 1.0 - smoothstep(160.0, 360.0, distCam);
            float distFade = 1.0 - smoothstep(820.0, 1450.0, distCam);

            // Stylized Low-Poly Piecewise-Flat Voronoi Wind-Drift & Sand-Plate Normal Sets (Far / Mid / Near)
            float2x2 rot23 = float2x2(0.9205, -0.3907, 0.3907, 0.9205);
            float2x2 rot23T = float2x2(0.9205, 0.3907, -0.3907, 0.9205);
            float2x2 rot67 = float2x2(0.3907, -0.9205, 0.9205, 0.3907);
            float2x2 rot67T = float2x2(0.3907, 0.9205, -0.9205, 0.3907);
            float flatDune = smoothstep(0.80, 0.95, wn.y);

            float2 nFarTex = mul(rot23T, UnpackNormal(SAMPLE_TEXTURE2D(_SandNormalTex, sampler_SandNormalTex, mul(rot23, xz) * 0.014)).xy);
            float2 uvRip = mul(rot23, xz) * 0.052;
            float2 nRip = mul(rot23T, UnpackNormal(SAMPLE_TEXTURE2D(_SandNormalTex, sampler_SandNormalTex, uvRip)).xy);
            float3 raoRip = SAMPLE_TEXTURE2D(_SandRoughAoTex, sampler_SandRoughAoTex, uvRip).rgb;

            float sandRoughTex = raoRip.r;
            float sandAoTex = raoRip.g;
            float sandH = raoRip.b;
            float midRipFade = (1.0 - smoothstep(85.0, 195.0, distCam)) * flatDune * (1.0 - effLakebed * 0.85);
            float2 slopeMacro = (nFarTex * (0.24 * flatDune * (1.0 - effLakebed * 0.75)) + nRip * (0.22 * midRipFade)) * microMult * farNormFade;

            // Near Close-Up Set: piecewise-flat low-poly sand facets (< 96m, ZERO continuous noise grit)
            float2 slopeNear = 0.0;
            if (distCam < 96.0 && _Stage8OptMicroOptics > 0.5)
            {
                float midW = (1.0 - smoothstep(28.0, 85.0, distCam)) * (1.0 - effLakebed * 0.75);
                float closeW = (1.0 - smoothstep(10.0, 38.0, distCam)) * (1.0 - effLakebed * 0.75);
                float2 uvMid = mul(rot23, xz) * 0.42;
                float2 uvClose = mul(rot67, xz) * 1.35;
                float2 nmMid = UnpackNormal(SAMPLE_TEXTURE2D(_SandMicroNormalTex, sampler_SandMicroNormalTex, uvMid)).xy;
                float3 mhrMid = SAMPLE_TEXTURE2D(_SandMicroHrTex, sampler_SandMicroHrTex, uvMid).rgb;
                float2 nmClose = UnpackNormal(SAMPLE_TEXTURE2D(_SandMicroNormalTex, sampler_SandMicroNormalTex, uvClose)).xy;
                float3 mhrClose = SAMPLE_TEXTURE2D(_SandMicroHrTex, sampler_SandMicroHrTex, uvClose).rgb;

                slopeNear += mul(rot23T, nmMid) * (0.26 * midW) + mul(rot67T, nmClose) * (0.22 * closeW);
                float microTint = lerp(mhrMid.g, mhrClose.g, closeW * 0.6);
                sandCol *= lerp(1.0, lerp(0.95, 1.04, microTint), nearW * 0.38 * (1.0 - effLakebed * 0.45));
                sandRoughTex = clamp(lerp(sandRoughTex, lerp(mhrMid.r, mhrClose.r, closeW * 0.5), midW * 0.45), 0.80, 0.98);
            }
            float2 slopeSand = slopeMacro + slopeNear * nearNormFade;
            float sandSlopeLen = length(slopeSand);
            slopeSand *= (0.36 / max(0.36, sandSlopeLen + 0.10));

            // 2. Oasis & Pediment Map (khakis, sage moss & canopy humus matching Godot v13r1301)
            float2 biomeUV = (xz - _OasisBiomeRect.xy) / max(_OasisBiomeRect.zw - _OasisBiomeRect.xy, 1.0);
            float inBiome = smoothstep(0.0, 0.04, biomeUV.x) * (1.0 - smoothstep(0.96, 1.0, biomeUV.x))
                          * smoothstep(0.0, 0.04, biomeUV.y) * (1.0 - smoothstep(0.96, 1.0, biomeUV.y));
            float4 bSample = SAMPLE_TEXTURE2D(_OasisBiomeMap, sampler_OasisBiomeMap, saturate(biomeUV)) * inBiome;

            // Monument Valley sand gradient from baked full-scene oasis_biome_map.png A-channel
            float pedNoise = 0.85 + 0.30 * PcgNoise2(xz * 0.018 + float2(3.1, -4.7));
            float pedW = saturate(bSample.a * pedNoise);
            float3 pedScale = lerp(float3(1.06, 1.08, 1.10), float3(0.86, 0.82, 0.80), pedW);
            sandCol *= lerp(float3(1.0, 1.0, 1.0), pedScale, (1.0 - effLakebed));
            sandCol *= lerp(0.92, 1.04, sandAoTex) * (1.0 + (raoRip.r - 0.92) * 0.24 * fineFade);

            float edgeN = PcgNoise2(xz * 0.18) * 0.50 + PcgNoise2(xz * 0.65) * 0.32 + PcgNoise2(xz * 2.1) * 0.18;
            float transW = smoothstep(0.08, 0.64, bSample.r + (edgeN - 0.5) * 0.42) * (1.0 - effLakebed);
            float mossW = smoothstep(0.34, 0.88, bSample.r + (edgeN - 0.5) * 0.36) * (1.0 - effLakebed);
            float humusW = smoothstep(0.18, 0.78, bSample.g + (edgeN - 0.5) * 0.22) * max(mossW, bSample.g);

            float patchVar = PcgNoise2(xz * 0.38);
            float3 khakiEarth = float3(0.32, 0.19, 0.075);
            float3 sageMoss = lerp(float3(0.14, 0.18, 0.045), float3(0.08, 0.12, 0.032), patchVar);
            float3 humusCol = float3(0.045, 0.036, 0.018);

            float3 col = lerp(sandCol, khakiEarth, transW * 0.56);
            col = lerp(col, lerp(sageMoss, humusCol, humusW * 0.75), mossW * 0.54);
            col = lerp(col, humusCol * 0.85, saturate(bSample.g * 0.38) * (1.0 - effLakebed));



            float2 slopeTurf = 0.0;
            if (mossW > 0.01 && distCam < 90.0)
            {
                float2 pTurf = xz * 11.5;
                float3 gTurf = PcgNoise2Grad(pTurf, 67u);
                slopeTurf = gTurf.yz * (0.045 * TerrainNyquistAA(pTurf));
            }
            float2 slopeXZ = lerp(slopeSand, slopeTurf, mossW * 0.65);

            // 3. Underwater Lakebed Terracotta-to-Silt + Real Physical Snell-Jacobian Caustics
            float waterLevelY = _Stage8WaterLevelY;
            float aboveWater = posWS.y - waterLevelY;
            float2 lakeRel = (xz - _Stage8LakeCenterRadius.xy) / max(_Stage8LakeCenterRadius.zw, 1.0);
            float inLakeZone = 1.0 - smoothstep(1.05, 1.42, length(lakeRel));
            float submerged = (1.0 - smoothstep(-0.06, 0.08, aboveWater)) * inLakeZone;
            if (submerged > 0.01)
            {
                float bedDepth = clamp(-aboveWater, 0.0, 6.0);
                float3 shallowWetSand = sandCol * float3(0.62, 0.56, 0.50) * lerp(1.0, 0.54, _Stage8Wetness);
                float3 midSilt = float3(0.24, 0.135, 0.072);
                float3 deepSilt = float3(0.11, 0.074, 0.048);
                float3 uwBed = lerp(shallowWetSand, midSilt, smoothstep(0.08, 1.35, bedDepth));
                uwBed = lerp(uwBed, deepSilt, smoothstep(1.25, 3.80, bedDepth));

                float sunCausticStrength = saturate(1.0 - _Stage8WeatherMode) * (1.0 - _Stage8RainIntensity * 0.92) * (1.0 - _Stage8MesopicFactor * 0.95);
                if (sunCausticStrength > 0.05 && bedDepth > 0.03 && bedDepth < 2.2)
                {
                    float2 hitXZ = xz + lDir.xz * (bedDepth / max(lDir.y, 0.22));
                    float eps = 0.16;
                    float2 l0 = EvalSnellBedLanding(hitXZ, lDir, bedDepth, _Stage8PuddleTime);
                    float2 dpx = (EvalSnellBedLanding(hitXZ + float2(eps, 0.0), lDir, bedDepth, _Stage8PuddleTime) - l0) / eps;
                    float2 dpy = (EvalSnellBedLanding(hitXZ + float2(0.0, eps), lDir, bedDepth, _Stage8PuddleTime) - l0) / eps;
                    float detJ = abs(dpx.x * dpy.y - dpx.y * dpy.x);
                    float flux = clamp(1.0 / max(detJ, 0.44), 0.78, 1.72);
                    float envDepth = smoothstep(0.03, 0.22, bedDepth) * exp(-max(bedDepth - 0.18, 0.0) * 1.35);
                    uwBed *= lerp(1.0, flux, min(sunCausticStrength * envDepth * 0.72, 1.0));
                }
                col = lerp(col, uwBed, submerged);
            }

            float shoreWet = max(
                (1.0 - smoothstep(-0.10, 0.72, aboveWater)) * smoothstep(-0.8, 0.05, aboveWater) * inLakeZone,
                max(bSample.b, input.extraMask.w * inBiome) * 0.32 * (1.0 - mossW)
            ) * (1.0 - submerged);

            // 4. 5-Tap Rain Occlusion, Overcast Sky Hemisphere AO, Rain Runoff & Dark Umber Wet Terracotta
            float rainOcc, skyAO;
            Stage8SampleRainOccAndSkyAO(posWS, rainOcc, skyAO);
            float3 rIn = SafeNormalize(_Stage8RainDirWorld);
            float faceToRain = smoothstep(-0.04, 0.30, dot(wn, -rIn));

            float3 stMask = 0.0;
            float2 stNrm = 0.0;
            float stB = 0.0;
            if (_Stage8Wetness > 0.01)
            {
                float2 stUV = xz * 0.14 + warpVec * 0.18;
                stMask = SAMPLE_TEXTURE2D(_WaterStainMaskRoughTex, sampler_WaterStainMaskRoughTex, stUV).rgb;
                stB = SAMPLE_TEXTURE2D(_WaterStainMaskRoughTex, sampler_WaterStainMaskRoughTex, xz * 0.36 - warpVec * 0.22).r;
                if (distCam < 115.0)
                    stNrm = UnpackNormal(SAMPLE_TEXTURE2D(_WaterStainNormalTex, sampler_WaterStainNormalTex, stUV)).xy;
            }

            float canopyCreep = smoothstep(0.18, 0.76, stMask.r * 0.65 + stB * 0.35) * 0.34 * (1.0 - rainOcc);
            float localWet = saturate(max(rainOcc * faceToRain, canopyCreep) * _Stage8Wetness);
            float organicStain = 0.0;
            float puddleHalo = 0.0;
            float sheenDistFade = 0.0;
            float sheenGate = 0.0;
            float wetHalo = 0.0;
            float wetSheenRaw = 0.0;
            float wetSheenMask = 0.0;
            float rivFlow = 0.0;
            float2 rivGrad = 0.0;
            float rimZone = 0.0;
            if (_Stage8Wetness > 0.01)
            {
                organicStain = smoothstep(0.28, 0.76, stMask.r * 0.60 + stB * 0.40) * localWet;
                float flatMask = smoothstep(0.980, 0.996, wn.y) * (1.0 - effLakebed) * smoothstep(0.10, 0.60, aboveWater) * (1.0 - smoothstep(90.0, 260.0, distCam));

                float pN1 = PcgNoise2(xz * 0.072 + float2(3.1, 7.4));
                float pN2 = PcgNoise2(xz * 0.195 - float2(5.2, 1.9));
                float hollowScore = input.concavity * 0.48 + (pN1 * 0.62 + pN2 * 0.38) * 0.44 + (1.0 - sandH) * 0.10 + bSample.b * 0.14;
                puddleHalo = smoothstep(0.24, 0.56, hollowScore) * flatMask * smoothstep(0.22, 0.65, rainOcc) * _Stage8PuddleLevel;

                // World-space-locked irregular wet sand sheen patches with soft multi-scale grain-feathered border
                float sheenA = PcgNoise2(xz * 0.038 + warpVec * 0.82 + float2(1.9, -4.3));
                float sheenB = PcgNoise2(xz * 0.115 - warpVec * 0.55 + float2(-3.7, 2.6));
                float sheenC = PcgNoise2(xz * 0.29 + float2(6.1, -1.4));
                float sheenGrain = stMask.r * 0.55 + PcgNoise2(xz * 0.92 + float2(-2.1, 5.4)) * 0.28 + PcgNoise2(xz * 2.35) * 0.17;
                float sheenField = sheenA * 0.42 + sheenB * 0.32 + sheenC * 0.14 + sheenGrain * 0.16
                                 + input.concavity * 0.24 + organicStain * 0.18;
                sheenDistFade = 1.0 - smoothstep(65.0, 195.0, distCam);
                sheenGate = localWet
                          * smoothstep(0.84, 0.97, wn.y)
                          * smoothstep(0.28, 0.78, rainOcc)
                          * (1.0 - mossW * 0.85)
                          * (1.0 - effLakebed)
                          * (1.0 - submerged)
                          * sheenDistFade;
                wetHalo = smoothstep(0.42, 0.80, sheenField) * sheenGate;
                wetSheenRaw = smoothstep(0.56, 0.94, sheenField) * sheenGate;
                wetSheenMask = wetSheenRaw * wetSheenRaw * (3.0 - 2.0 * wetSheenRaw);

                float rivDistFade = 1.0 - smoothstep(70.0, 200.0, distCam);
                float slopeSteep = smoothstep(0.72, 0.935, wn.y) * (1.0 - smoothstep(0.86, 0.945, wn.y)) * smoothstep(0.15, 0.72, localWet) * (1.0 - effLakebed);
                if (slopeSteep > 0.01 && rivDistFade > 0.01)
                {
                    float2 dhDir = float2(wn.x, wn.z);
                    float dhLen = length(dhDir);
                    float2 dhU = (dhLen > 0.02) ? (dhDir / dhLen) : float2(1.0, 0.0);
                    float2 acU = float2(-dhU.y, dhU.x);
                    float2 rivUV = float2(dot(xz, acU), dot(xz, dhU) - _Stage8PuddleTime * 0.42) * float2(0.26, 0.16);
                    float rivA = SAMPLE_TEXTURE2D(_WaterStainMaskRoughTex, sampler_WaterStainMaskRoughTex, rivUV).g;
                    float rivB = SAMPLE_TEXTURE2D(_WaterStainMaskRoughTex, sampler_WaterStainMaskRoughTex, rivUV * 0.55 + float2(0.23, 0.0)).g;
                    rivFlow = max(rivA, rivB * 0.82) * slopeSteep * rivDistFade;
                    float2 rivTN = UnpackNormal(SAMPLE_TEXTURE2D(_WaterStainNormalTex, sampler_WaterStainNormalTex, rivUV)).xy;
                    rivGrad = (acU * rivTN.x + dhU * rivTN.y) * rivDistFade;
                }

                rimZone = 4.0 * localWet * (1.0 - localWet) * (1.0 - smoothstep(45.0, 115.0, distCam));
                float2 finalSlope = (slopeXZ * lerp(1.0, 0.48, wetSheenMask * 0.72)) * (distFade * _Stage8MicroNormalStrength * (1.0 - shoreWet * 0.45))
                    + stNrm * (0.28 * rimZone * localWet)
                    + rivGrad * (0.08 * slopeSteep * (0.4 + rivFlow * 0.8));
            }
            float slopeSteep = (_Stage8Wetness > 0.01) ? (smoothstep(0.72, 0.935, wn.y) * (1.0 - smoothstep(0.86, 0.945, wn.y)) * smoothstep(0.15, 0.72, localWet) * (1.0 - effLakebed)) : 0.0;
            float2 finalSlope = (slopeXZ * lerp(1.0, 0.48, wetSheenMask * 0.72)) * (distFade * _Stage8MicroNormalStrength * (1.0 - shoreWet * 0.45))
                + stNrm * (0.28 * rimZone * localWet)
                + rivGrad * (0.08 * slopeSteep * (0.4 + rivFlow * 0.8));
            float3 litNormal = Stage8PerturbNormalWS(wn, finalSlope);

            // Physically light-absorbing dark umber-terracotta wet clay
            float damp = saturate(localWet * 0.95 + shoreWet * 0.72) * (1.0 - submerged);
            float wetLuma = dot(col, float3(0.2126, 0.7152, 0.0722));
            float3 umberClay = float3(wetLuma, wetLuma, wetLuma) * float3(1.16, 0.86, 0.70);
            float3 wetCol = lerp(col, umberClay, 0.40) * 0.46;
            col = lerp(col, wetCol, damp);
            col *= lerp(1.0, 0.80, organicStain * 0.55);
            col *= lerp(1.0, 0.86, puddleHalo * 0.55);
            col *= lerp(1.0, 0.86, wetHalo * 0.55);
            col *= lerp(1.0, 0.80, wetSheenRaw * 0.55);
            col *= lerp(1.0, 0.82, smoothstep(0.42, 0.90, input.concavity) * localWet);
            col = lerp(col, col * 0.88, rivFlow * 0.30);

            // Anchor trees & tank into overcast sky hemisphere occlusion contact shadows
            float canopyShadow = lerp(1.0, skyAO, saturate(_Stage8Wetness * 0.78 + 0.16));
            col *= canopyShadow;

            float NdotV = max(dot(litNormal, viewDir), 0.0);
            float NdotL = max(dot(litNormal, lDir), 0.0);
            float dustLift = pow(1.0 - NdotV, 2.6) * NdotL * 0.042 * _Stage8OptMicroOptics * (1.0 - _Stage8Wetness) * (1.0 - submerged);
            col += float3(0.15, 0.058, 0.020) * dustLift;

            float closeDetail = (1.0 - smoothstep(10.0, 34.0, distCam)) * (1.0 - mossW) * (1.0 - submerged) * rainOcc * skyAO;
            half3 glitterEm = Stage8EvalQuartzMicroGlints(
                posWS, litNormal, viewDir, lDir, mainLight.color, closeDetail, localWet, _Stage8WeatherMode);

            float dryRough = clamp(lerp(lerp(sandRoughTex, 0.90, effLakebed), 0.96, mossW), 0.82, 0.98);
            float rainFilmRough = lerp(0.84, 0.70, organicStain);
            float wetRough = lerp(dryRough, rainFilmRough, localWet);
            wetRough = lerp(wetRough, 0.64, rivFlow * 0.35);
            wetRough = lerp(wetRough, 0.56, wetHalo * 0.65);
            wetRough = lerp(wetRough, lerp(0.38, 0.25, organicStain), wetSheenMask);
            wetRough = lerp(wetRough, 0.30, shoreWet * (1.0 - mossW * 0.6) * (1.0 - localWet * 0.5));
            float finalRough = clamp(lerp(wetRough, 0.92, (1.0 - skyAO) * _Stage8Wetness * 0.65), 0.034, 0.98);

            float ao = lerp(0.84, 1.0, sandAoTex) * lerp(1.0, 0.86, input.concavity * 0.45);
            half clearCoat = 0.0h;
            float sheenGrazingDamp = lerp(0.36, 1.0, smoothstep(0.08, 0.40, NdotV));
            float baseSpec = lerp(lerp(0.16, 0.22, localWet), 0.34 * sheenGrazingDamp, wetHalo * 0.65);
            half sandSpecScale = (half)(lerp(baseSpec, 0.58 * sheenGrazingDamp, pow(wetSheenRaw, 1.35)) * lerp(0.12, 1.0, skyAO * skyAO));

            float pxScorch = 0.0;
            if (_Stage9ACraterCount > 0.5)
            {
                float sootN = PcgNoise2(xz * 0.72) * 0.65 + PcgNoise2(xz * 1.95) * 0.35;
                for (int ci = 0; ci < 32; ci++)
                {
                    if ((float)ci >= _Stage9ACraterCount) break;
                    float4 c = _Stage9ACraters[ci];
                    float d = length(xz - c.xy) / max(c.z, 0.5);
                    float s = (1.0 - smoothstep(0.18, 1.18 + (sootN - 0.5) * 0.28, d)) * c.w;
                    pxScorch = max(pxScorch, s);
                }
            }
            float totalScorch = max(pxScorch, craterScorch * 0.75);
            col = lerp(col, col * float3(0.22, 0.19, 0.17), totalScorch * 0.85);
            finalRough = lerp(finalRough, 0.96, totalScorch * 0.7);

            return half4(Stage8EvaluateLitPBR(
                posWS, litNormal, viewDir, shadowCoord, screenUV,
                (half3)clamp(col, 0.008, 0.94), 0.0h, (half)finalRough, (half)ao,
                clearCoat, 0.80h, glitterEm, 0.0h, sandSpecScale), 1.0h);
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Cull Back ZWrite On ZTest LEqual
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ REFLECTION_PROBE_ROTATION
            #pragma multi_compile _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _SCREEN_SPACE_IRRADIANCE
            #pragma multi_compile _ _STAGE8_PLANAR_CLIP
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull Back ZWrite On ColorMask 0
            HLSLPROGRAM
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_instancing
            float3 _LightDirection;
            struct A { float4 posOS : POSITION; float3 nOS : NORMAL; float4 uv1 : TEXCOORD1; float4 uv2 : TEXCOORD2; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 posCS : SV_POSITION; };
            V ShadowVert(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                float3 pWS, nWS;
                ComputeGeomorphWS(i.posOS.xyz, i.nOS, i.uv1, i.uv2, pWS, nWS);
                o.posCS = TransformWorldToHClip(ApplyShadowBias(pWS, nWS, _LightDirection));
                #if UNITY_REVERSED_Z
                o.posCS.z = min(o.posCS.z, UNITY_NEAR_CLIP_VALUE);
                #else
                o.posCS.z = max(o.posCS.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                return o;
            }
            half4 ShadowFrag(V i) : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            Cull Back ZWrite On ColorMask R
            HLSLPROGRAM
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing
            struct A { float4 posOS : POSITION; float3 nOS : NORMAL; float4 uv1 : TEXCOORD1; float4 uv2 : TEXCOORD2; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 posCS : SV_POSITION; };
            V DepthVert(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                float3 pWS, nWS;
                ComputeGeomorphWS(i.posOS.xyz, i.nOS, i.uv1, i.uv2, pWS, nWS);
                o.posCS = TransformWorldToHClip(pWS);
                return o;
            }
            half4 DepthFrag(V i) : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormals" }
            Cull Back ZWrite On
            HLSLPROGRAM
            #pragma vertex DNVert
            #pragma fragment DNFrag
            #pragma multi_compile_instancing
            struct A { float4 posOS : POSITION; float3 nOS : NORMAL; float4 uv1 : TEXCOORD1; float4 uv2 : TEXCOORD2; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 posCS : SV_POSITION; float3 nWS : TEXCOORD0; };
            V DNVert(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                float3 pWS;
                ComputeGeomorphWS(i.posOS.xyz, i.nOS, i.uv1, i.uv2, pWS, o.nWS);
                o.posCS = TransformWorldToHClip(pWS);
                return o;
            }
            half4 DNFrag(V i) : SV_Target { return half4(NormalizeNormalPerPixel(i.nWS), 0); }
            ENDHLSL
        }

        Pass
        {
            Name "Meta"
            Tags { "LightMode"="Meta" }
            Cull Off
            HLSLPROGRAM
            #pragma vertex MetaVert
            #pragma fragment MetaFrag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/MetaInput.hlsl"
            struct MetaAttr
            {
                float4 positionOS : POSITION;
                float4 color : COLOR;
                float2 uv1 : TEXCOORD1;
                float2 uv2 : TEXCOORD2;
            };
            struct MetaVary
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                float4 color0 : COLOR;
            };
            MetaVary MetaVert(MetaAttr input)
            {
                MetaVary o;
                o.positionCS = UnityMetaVertexPosition(input.positionOS.xyz, input.uv1, input.uv2);
                o.posWS = TransformObjectToWorld(input.positionOS.xyz);
                o.color0 = input.color;
                return o;
            }
            half4 MetaFrag(MetaVary input) : SV_Target
            {
                MetaInput metaInput = (MetaInput)0;
                float2 biomeUV = (input.posWS.xz - _OasisBiomeRect.xy) / max(_OasisBiomeRect.zw - _OasisBiomeRect.xy, 1.0);
                float inBiome = step(0.0, biomeUV.x) * step(biomeUV.x, 1.0) * step(0.0, biomeUV.y) * step(biomeUV.y, 1.0);
                float4 bSample = SAMPLE_TEXTURE2D(_OasisBiomeMap, sampler_OasisBiomeMap, saturate(biomeUV)) * inBiome;
                float3 sandAlb = (dot(input.color0.rgb, 1.0) > 0.02) ? input.color0.rgb : _BaseColor.rgb;
                float3 oasisCol = lerp(sandAlb, _MossColor.rgb, saturate(bSample.r) * 0.54);
                oasisCol = lerp(oasisCol, _LitterColor.rgb, saturate(bSample.g) * 0.50);
                metaInput.Albedo = (_IsLakeBed > 0.5) ? (half3)_LakeBedColor.rgb : (half3)oasisCol;
                metaInput.Emission = 0.0h;
                return UnityMetaFragment(metaInput);
            }
            ENDHLSL
        }
    }
}
