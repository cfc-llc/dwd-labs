Shader "Stage8F/Rock"
{
    Properties
    {
        _BaseColor ("Base Rock Color", Color) = (0.58, 0.25, 0.14, 1)
        _CapColor ("Strata Cap Highlight Color", Color) = (0.72, 0.42, 0.25, 1)
        _CreviceColor ("Deep Crevice Color", Color) = (0.34, 0.13, 0.08, 1)
        _IsPebble ("Is Pebble", Float) = 0.0

        _SandstoneNormalTex ("Sandstone Normal", 2D) = "bump" {}
        _SandstoneRoughAoTex ("Sandstone Rough AO", 2D) = "white" {}
        _SandstonePatinaTex ("Sandstone Patina", 2D) = "white" {}
        _SandstoneMicroNormalTex ("Sandstone Micro Normal", 2D) = "bump" {}
        _SandstoneMicroHrTex ("Sandstone Micro HR", 2D) = "white" {}
        _WaterStainNormalTex ("Water Stain Normal", 2D) = "bump" {}
        _WaterStainMaskRoughTex ("Water Stain Mask Rough", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }

        HLSLINCLUDE
        #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseColor;
            float4 _CapColor;
            float4 _CreviceColor;
            float _IsPebble;
        CBUFFER_END

        TEXTURE2D(_SandstoneNormalTex);      SAMPLER(sampler_SandstoneNormalTex);
        TEXTURE2D(_SandstoneRoughAoTex);     SAMPLER(sampler_SandstoneRoughAoTex);
        TEXTURE2D(_SandstonePatinaTex);      SAMPLER(sampler_SandstonePatinaTex);
        TEXTURE2D(_SandstoneMicroNormalTex); SAMPLER(sampler_SandstoneMicroNormalTex);
        TEXTURE2D(_SandstoneMicroHrTex);     SAMPLER(sampler_SandstoneMicroHrTex);
        TEXTURE2D(_WaterStainNormalTex);     SAMPLER(sampler_WaterStainNormalTex);
        TEXTURE2D(_WaterStainMaskRoughTex);  SAMPLER(sampler_WaterStainMaskRoughTex);

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 color : COLOR;
            float4 uv1 : TEXCOORD1; // (edgeWear, creviceAO, heightNorm, rockSeed)
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 posWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float4 color0 : COLOR;
            float4 rockMeta : TEXCOORD2;
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
        };

        Varyings Vert(Attributes input)
        {
            Varyings o;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, o);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
            o.posWS = TransformObjectToWorld(input.positionOS.xyz);
            o.normalWS = TransformObjectToWorldNormal(input.normalOS);
            o.positionCS = TransformWorldToHClip(o.posWS);
            o.color0 = input.color;
            o.rockMeta = input.uv1;
            return o;
        }

        float3 Stage8RockVNoise2Grad(float2 p, uint seed)
        {
            float2 i = floor(p);
            float2 f = frac(p);
            float2 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
            float2 du = 30.0 * f * f * (f * (f - 2.0) + 1.0);
            int2 ip = (int2)i;
            float a = Stage8RockH3(ip, seed).x;
            float b = Stage8RockH3(ip + int2(1, 0), seed).x;
            float c = Stage8RockH3(ip + int2(0, 1), seed).x;
            float d = Stage8RockH3(ip + int2(1, 1), seed).x;
            float k1 = b - a;
            float k2 = c - a;
            float k3 = a - b - c + d;
            return float3(a + k1 * u.x + k2 * u.y + k3 * u.x * u.y, float2(k1 + k3 * u.y, k2 + k3 * u.x) * du);
        }

        float3 Stage8EvalRockFissures(float2 p, uint seed)
        {
            float fw = length(fwidth(p));
            float nyq = 1.0 - smoothstep(0.28, 0.92, fw);
            if (nyq < 0.02)
                return float3(0.0, 0.0, 0.0);
            int2 ip = (int2)floor(p);
            float2 fp = frac(p);
            float f1 = 8.0;
            float f2 = 8.0;
            float2 mr1 = 0.0;
            float2 mr2 = 0.0;
            for (int j = -1; j <= 1; j++)
            {
                for (int i = -1; i <= 1; i++)
                {
                    float2 g = float2((float)i, (float)j);
                    float3 h = Stage8RockH3(ip + int2(i, j), seed);
                    float2 r = g + 0.14 + h.xy * 0.72 - fp;
                    float d = length(r);
                    if (d < f1)
                    {
                        f2 = f1;
                        mr2 = mr1;
                        f1 = d;
                        mr1 = r;
                    }
                    else if (d < f2)
                    {
                        f2 = d;
                        mr2 = r;
                    }
                }
            }
            float edgeD = f2 - f1;
            float2 edgeDir = normalize(mr2 - mr1 + float2(1e-4, 1e-4));
            float crackMask = (1.0 - smoothstep(0.008, 0.062, edgeD)) * nyq;
            float grooveSlope = smoothstep(0.0, 0.024, edgeD) * (1.0 - smoothstep(0.024, 0.095, edgeD)) * nyq;
            return float3(crackMask, edgeDir * grooveSlope);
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

            float hNorm = saturate(input.rockMeta.z);
            float footProx = smoothstep(0.18, 0.0, hNorm) * smoothstep(-0.2, 0.7, wn.y) * (1.0 - _IsPebble);
            float upFlat = smoothstep(0.84, 0.96, wn.y);
            float wallMask = 1.0 - smoothstep(0.55, 0.90, abs(wn.y));

            float warpY = Stage8ValueNoise(posWS.xz * 0.055) * 1.4;
            float yS = posWS.y + warpY;
            float strata1 = sin(yS * 0.85) * 0.5 + 0.5;
            float strata2 = sin(yS * 2.40 + 1.3) * 0.5 + 0.5;
            float bandMix = (strata1 * 0.62 + strata2 * 0.38 - 0.5) * wallMask;
            float mineralMottle = Stage8ValueNoise(posWS.xz * 0.08 + float2(posWS.y * 0.05, 1.7)) - 0.5;

            float aaStrata = 1.0 - smoothstep(0.32, 0.92, fwidth(yS) * 0.85);
            float strataFineW = 1.0 - smoothstep(140.0, 360.0, distCam);
            float dStrataDy = (cos(yS * 0.72) * 0.72 + cos(yS * 2.15 + 1.1) * 0.95 + cos(yS * 5.2 - 0.6) * 0.55 * strataFineW) * aaStrata;
            float3 dnStrata = float3(0.0, dStrataDy * 0.085 * wallMask, 0.0);

            float3 blendW = pow(abs(wn), 4.0);
            blendW /= max(blendW.x + blendW.y + blendW.z, 1e-4);

            // Far/mid Navajo-DeChelly organic jagged vertical cliff joint fissures (ZERO hexagonal cap polygons on flat tops)
            float jWarpX = (Stage8ValueNoise(posWS.zy * 0.065 + float2(2.3, -1.7)) - 0.5) * 2.4 + (Stage8ValueNoise(posWS.zy * 0.22 - float2(4.1, 3.3)) - 0.5) * 0.72;
            float jWarpZ = (Stage8ValueNoise(posWS.xy * 0.065 + float2(-3.1, 4.4)) - 0.5) * 2.4 + (Stage8ValueNoise(posWS.xy * 0.22 + float2(3.7, -5.2)) - 0.5) * 0.72;
            float2 uvCxMac = float2((posWS.z + jWarpX) * 0.13, posWS.y * 0.024 + jWarpX * 0.08);
            float2 uvCzMac = float2((posWS.x + jWarpZ) * 0.13, posWS.y * 0.024 + jWarpZ * 0.08);
            float2 uvCxMeso = float2((posWS.z + jWarpX * 0.65) * 0.32, posWS.y * 0.085);
            float2 uvCzMeso = float2((posWS.x + jWarpZ * 0.65) * 0.32, posWS.y * 0.085);
            float3 fisX = Stage8EvalRockFissures(uvCxMac, 311u) + Stage8EvalRockFissures(uvCxMeso, 353u) * 0.35;
            float3 fisZ = Stage8EvalRockFissures(uvCzMac, 389u) + Stage8EvalRockFissures(uvCzMeso, 419u) * 0.35;
            float jointCluster = smoothstep(0.24, 0.74, Stage8ValueNoise(posWS.xz * 0.045 + float2(1.9, -4.2)));
            float jointW = wallMask * (0.30 + 0.70 * jointCluster);
            float crackMask = saturate((fisX.x * blendW.x + fisZ.x * blendW.z) * jointW);
            float3 dnCrack = (
                float3(0.0, fisX.z, fisX.y) * blendW.x +
                float3(fisZ.y, fisZ.z, 0.0) * blendW.z
            ) * jointW;
            float varnishN = Stage8ValueNoise(float2(dot(posWS.xz, float2(0.7, 0.7)) * 0.18, posWS.y * 0.028));
            float varnishMask = smoothstep(0.50, 0.85, varnishN) * wallMask * smoothstep(0.25, 0.88, hNorm);

            float3 wpWarp = posWS + float3(warpY * 1.4, mineralMottle * 1.8, -warpY * 1.1);
            float3 dnMacro = 0.0, dnMeso, dnMicro = 0.0;
            float4 raoMeso, raoMicro, raoMacroUnused;
            float farW = smoothstep(35.0, 130.0, distCam);
            if (distCam > 35.0)
            {
                Stage8SampleTriplanarNormalAndData(
                    TEXTURE2D_ARGS(_SandstoneNormalTex, sampler_SandstoneNormalTex),
                    TEXTURE2D_ARGS(_SandstoneRoughAoTex, sampler_SandstoneRoughAoTex),
                    wpWarp, wn, 0.028, dnMacro, raoMacroUnused);
            }
            Stage8SampleTriplanarNormalAndData(
                TEXTURE2D_ARGS(_SandstoneNormalTex, sampler_SandstoneNormalTex),
                TEXTURE2D_ARGS(_SandstoneRoughAoTex, sampler_SandstoneRoughAoTex),
                wpWarp, wn, 0.074, dnMeso, raoMeso);

            float microDistFade = 1.0 - smoothstep(45.0, 115.0, distCam);
            raoMicro = raoMeso;
            if (distCam < 115.0)
            {
                Stage8SampleTriplanarNormalAndData(
                    TEXTURE2D_ARGS(_SandstoneNormalTex, sampler_SandstoneNormalTex),
                    TEXTURE2D_ARGS(_SandstoneRoughAoTex, sampler_SandstoneRoughAoTex),
                    wpWarp + float3(3.1, 1.7, 5.3), wn, 0.36, dnMicro, raoMicro);
            }

            float3 patX = SAMPLE_TEXTURE2D(_SandstonePatinaTex, sampler_SandstonePatinaTex, posWS.zy * 0.035).rgb;
            float3 patY = SAMPLE_TEXTURE2D(_SandstonePatinaTex, sampler_SandstonePatinaTex, posWS.xz * 0.035).rgb;
            float3 patZ = SAMPLE_TEXTURE2D(_SandstonePatinaTex, sampler_SandstonePatinaTex, posWS.xy * 0.035).rgb;
            float3 pat = (patX * blendW.x + patY * blendW.y + patZ * blendW.z) / 0.90;

            float3 pmX = SAMPLE_TEXTURE2D(_SandstonePatinaTex, sampler_SandstonePatinaTex, posWS.zy * 0.011).rgb;
            float3 pmY = SAMPLE_TEXTURE2D(_SandstonePatinaTex, sampler_SandstonePatinaTex, posWS.xz * 0.011).rgb;
            float3 pmZ = SAMPLE_TEXTURE2D(_SandstonePatinaTex, sampler_SandstonePatinaTex, posWS.xy * 0.011).rgb;
            float3 patMacro = (pmX * blendW.x + pmY * blendW.y + pmZ * blendW.z) / 0.90;
            float3 patMacroBoost = clamp(1.0 + (patMacro - 1.0) * 1.8, 0.78, 1.18);

            float texRough = lerp(raoMeso.r, raoMicro.r, 0.45 * microDistFade);
            float cavityAO = lerp(raoMeso.g, raoMicro.g, 0.40 * microDistFade) * (1.0 - crackMask * 0.14);

            // Godot v13r1301 rich terracotta base (never washed out with pale CapColor override!)
            float3 col = _BaseColor.rgb;
            col *= 1.0 + bandMix * 0.16 + mineralMottle * 0.09;
            col *= lerp(float3(1.0, 1.0, 1.0), pat, 0.40);
            col *= lerp(float3(1.0, 1.0, 1.0), patMacroBoost, farW * 0.34);
            col *= lerp(0.88, 1.05, cavityAO);
            col *= 1.0 + (raoMicro.r - 0.83) * 0.22 * microDistFade;
            col *= 1.0 - crackMask * 0.08;
            col = lerp(col, col * float3(0.52, 0.44, 0.40), varnishMask * 0.18);
            float dryRockLuma = dot(col, float3(0.2126, 0.7152, 0.0722));
            float3 dustyDryRock = lerp(col, float3(dryRockLuma, dryRockLuma, dryRockLuma) * float3(1.10, 1.00, 0.94), 0.10) * 1.14;
            col = lerp(col, dustyDryRock, (1.0 - _Stage8Wetness) * saturate(1.0 - _Stage8WeatherMode));

            float3 dnClose = 0.0;
            float microMult = lerp(0.35, 1.0, _Stage8OptMicroOptics);
            if (distCam < 120.0 && _Stage8OptMicroOptics > 0.5)
            {
                float facetW = 1.0 - smoothstep(50.0, 116.0, distCam);
                float3 pcX = SAMPLE_TEXTURE2D(_SandstonePatinaTex, sampler_SandstonePatinaTex, posWS.zy * 0.26).rgb;
                float3 pcY = SAMPLE_TEXTURE2D(_SandstonePatinaTex, sampler_SandstonePatinaTex, posWS.xz * 0.26).rgb;
                float3 pcZ = SAMPLE_TEXTURE2D(_SandstonePatinaTex, sampler_SandstonePatinaTex, posWS.xy * 0.26).rgb;
                float3 patClose = (pcX * blendW.x + pcY * blendW.y + pcZ * blendW.z) / 0.90;
                col *= lerp(float3(1.0, 1.0, 1.0), patClose, 0.40 * facetW);

                float3 dnFacet;
                float4 raoFacet;
                Stage8SampleTriplanarNormalAndData(
                    TEXTURE2D_ARGS(_SandstoneMicroNormalTex, sampler_SandstoneMicroNormalTex),
                    TEXTURE2D_ARGS(_SandstoneMicroHrTex, sampler_SandstoneMicroHrTex),
                    posWS, wn, 0.95, dnFacet, raoFacet);
                dnClose = dnFacet * (0.13 * facetW);
                col *= lerp(1.0, lerp(0.92, 1.04, raoFacet.g), facetW * 0.45);
                texRough = lerp(texRough, raoFacet.r, facetW * 0.45);

                if (distCam < 58.0)
                {
                    float grainW = 1.0 - smoothstep(18.0, 55.0, distCam);
                    float grainHiW = 1.0 - smoothstep(8.0, 30.0, distCam);
                    float3 gx1 = Stage8RockVNoise2Grad(posWS.zy * 6.5, 503u);
                    float3 gy1 = Stage8RockVNoise2Grad(posWS.xz * 6.5, 509u);
                    float3 gz1 = Stage8RockVNoise2Grad(posWS.xy * 6.5, 521u);
                    float3 dnG1 = (float3(0.0, gx1.z, gx1.y) * blendW.x + float3(gy1.y, 0.0, gy1.z) * blendW.y + float3(gz1.y, gz1.z, 0.0) * blendW.z) * (0.15 * grainW);

                    float3 gx2 = Stage8RockVNoise2Grad(posWS.zy * 18.5 + float2(4.1, -2.7), 541u);
                    float3 gy2 = Stage8RockVNoise2Grad(posWS.xz * 18.5 + float2(4.1, -2.7), 547u);
                    float3 gz2 = Stage8RockVNoise2Grad(posWS.xy * 18.5 + float2(4.1, -2.7), 557u);
                    float3 dnG2 = (float3(0.0, gx2.z, gx2.y) * blendW.x + float3(gy2.y, 0.0, gy2.z) * blendW.y + float3(gz2.y, gz2.z, 0.0) * blendW.z) * (0.17 * grainHiW);

                    dnClose += dnG1 + dnG2;
                    float poreV = (gx1.x * blendW.x + gy1.x * blendW.y + gz1.x * blendW.z) * 0.55 + (gx2.x * blendW.x + gy2.x * blendW.y + gz2.x * blendW.z) * 0.45;
                    col *= 1.0 + (poreV - 0.5) * 0.07 * grainW;
                    texRough = clamp(texRough + (poreV - 0.5) * 0.14 * grainW, 0.72, 0.97);
                }
            }

            col = lerp(col, col * float3(1.08, 1.03, 0.94), smoothstep(0.65, 0.98, hNorm) * 0.32 + upFlat * 0.08);
            col = lerp(col, _CreviceColor.rgb * 0.85, saturate(input.rockMeta.y * _Stage8OptSeamBevel * 0.28));

            // Real Rain Hydrology, Windward Exposure & Cliff Runoff Rivulets
            float rainOcc, skyAO;
            Stage8SampleRainOccAndSkyAO(posWS, rainOcc, skyAO);
            float3 rIn = SafeNormalize(_Stage8RainDirWorld);
            float faceToRain = smoothstep(-0.02, 0.38, dot(wn, -rIn));

            float3 wallRight = float3(1.0, 0.0, 0.0);
            float rivStream = 0.0;
            float stainSeep = 0.0;
            float2 rivTn = 0.0;
            if (_Stage8Wetness > 0.01 && wallMask > 0.02 && distCam < 210.0)
            {
                wallRight = SafeNormalize(cross(float3(0.0, 1.0, 0.0), wn + float3(1e-4, 0.0, 1e-4)));
                float2 rivUV = float2(dot(posWS, wallRight) * 0.14, -posWS.y * 0.11 - _Stage8PuddleTime * 0.52);
                float rivFine = SAMPLE_TEXTURE2D(_WaterStainMaskRoughTex, sampler_WaterStainMaskRoughTex, rivUV).g;
                float rivMacro = SAMPLE_TEXTURE2D(_WaterStainMaskRoughTex, sampler_WaterStainMaskRoughTex, rivUV * 0.48 + float2(0.17, 0.0)).g;
                rivStream = max(rivFine, rivMacro * 0.88);
                stainSeep = SAMPLE_TEXTURE2D(_WaterStainMaskRoughTex, sampler_WaterStainMaskRoughTex, posWS.xz * 0.12 + float2(0.0, -posWS.y * 0.09)).r;
                rivTn = UnpackNormal(SAMPLE_TEXTURE2D(_WaterStainNormalTex, sampler_WaterStainNormalTex, rivUV)).xy;
            }

            float cliffRunoff = saturate(rivStream * 0.90 * lerp(0.16, 1.0, faceToRain) + smoothstep(0.50, 0.85, stainSeep) * 0.25 * (1.0 - step(0.0, -wn.y))) * wallMask * _Stage8Wetness;
            float localWet = saturate(max(rainOcc * faceToRain, cliffRunoff * 0.92) * _Stage8Wetness);
            float activeRiv = rivStream * smoothstep(0.10, 0.58, localWet) * wallMask * (1.0 - smoothstep(-0.2, 0.0, wn.y));

            // Base talus desert sand collar (LINEAR terracotta (0.55, 0.15, 0.046), matching terrain desert sand!)
            float3 sandDust = float3(0.55, 0.15, 0.046);
            float footDrift = saturate(footProx * 0.78 + (1.0 - smoothstep(0.5, 5.2, posWS.y)) * 0.48) * (1.0 - upFlat * 0.65) * _Stage8OptSeamBevel * (1.0 - _IsPebble);
            col = lerp(col, sandDust, footDrift * 0.42);

            float basinDepth = saturate(input.color0.b);
            float upPitDir = smoothstep(0.88, 0.97, wn.y);
            float pitH = lerp(raoMeso.b, raoMicro.b, 0.72 * microDistFade);
            float normalMicroPuddle = smoothstep(0.36, 0.16, pitH) * upPitDir * localWet * smoothstep(0.30, 0.72, rainOcc) * (1.0 - smoothstep(36.0, 95.0, distCam));
            float anyPool = saturate(normalMicroPuddle * 0.82);
            float wetRim = smoothstep(0.22, 0.56, basinDepth) * _Stage8Wetness * smoothstep(0.75, 0.92, wn.y);

            float normalFarFade = 1.0 - smoothstep(680.0, 1200.0, distCam);
            float poolDamp = 1.0 - anyPool * 0.88;
            float3 rivDeltaW = (wallRight * rivTn.x + float3(0.0, 1.0, 0.0) * rivTn.y) * (0.42 * activeRiv);
            float3 deltaW = (dnMacro * (0.19 * farW) + dnMeso * 0.12 + dnMicro * (0.07 * microMult * microDistFade) + dnClose * 0.55 + dnStrata * 0.90 + dnCrack * 0.18) * (_Stage8MicroNormalStrength * normalFarFade * poolDamp) + rivDeltaW;
            deltaW -= wn * dot(deltaW, wn);
            float dLen = length(deltaW);
            deltaW *= (0.36 / max(0.36, dLen + 0.12));
            float3 litNormal = SafeNormalize(wn + deltaW);
            litNormal = SafeNormalize(lerp(litNormal, float3(0.0, 1.0, 0.0), anyPool * 0.90));

            float edgeBevel = saturate(length(fwidth(wn)) * 1.2) * (1.0 - localWet * 0.65) * _Stage8OptSeamBevel;
            col = lerp(col, col * float3(1.10, 1.07, 1.01), edgeBevel * 0.12);

            Light sun = GetMainLight();
            float3 lDir = SafeNormalize(sun.direction);
            float NdotV = max(dot(litNormal, viewDir), 0.0);
            float NdotL = max(dot(litNormal, lDir), 0.0);
            col += float3(0.14, 0.065, 0.028) * (pow(1.0 - NdotV, 2.5) * NdotL * 0.05 * _Stage8OptMicroOptics * (1.0 - _Stage8Wetness));

            // Natural downcast-desaturated wet sandstone across windward AND leeward walls (prevents red-glow cliffs in rain)
            float stormHumid = _Stage8Wetness * lerp(0.74, 0.94, smoothstep(-0.35, 0.45, wn.y));
            float rainDarken = max(localWet, stormHumid);
            float rluma = dot(col, float3(0.2126, 0.7152, 0.0722));
            float3 wetSandstone = float3(rluma, rluma, rluma) * float3(0.84, 0.85, 0.90);
            float3 wetCol = lerp(col, wetSandstone, 0.72) * 0.42;
            col = lerp(col, wetCol, rainDarken);
            col *= lerp(1.0, 0.76, wetRim);
            col = lerp(col, col * 0.64, activeRiv * 0.55);
            col = lerp(col, col * 0.72, anyPool * 0.48);

            // Close-range rock rain beads + cliff sliding drips
            float rockBeadCov = 0.0;
            float clearCoat = saturate(localWet * 0.06 + anyPool * 0.25);
            if (localWet > 0.04 && distCam < 28.0)
            {
                float beadFade = (1.0 - smoothstep(12.0, 28.0, distCam)) * localWet * rainOcc * (1.0 - anyPool * 0.88);
                float3 beadN;
                float beadCoat;
                Stage8EvalRainBeads(posWS, litNormal, beadFade, _Stage8RainFlowTime, 0.85, rockBeadCov, beadN, beadCoat);
                col *= lerp(1.0, 0.86, rockBeadCov);
                litNormal = SafeNormalize(lerp(litNormal, beadN, rockBeadCov));
                clearCoat = max(clearCoat, beadCoat * 0.55 * beadFade);
            }

            float closeGlint = (1.0 - smoothstep(10.0, 34.0, distCam)) * rainOcc;
            half3 glintEm = Stage8EvalQuartzMicroGlints(
                posWS, litNormal, viewDir, lDir, sun.color, closeGlint * (1.0 - rockBeadCov), localWet, _Stage8WeatherMode);

            float rockRough = clamp(texRough, 0.74, 0.96);
            float wetRockRough = lerp(0.40, 0.22, stainSeep);
            float roughness = lerp(rockRough, wetRockRough, localWet);
            roughness = lerp(roughness, 0.14, activeRiv * 0.82);
            roughness = lerp(roughness, 0.042, anyPool * 0.95);
            roughness = lerp(roughness, 0.06, rockBeadCov * 0.88);

            float downAO = lerp(0.58, 1.0, smoothstep(-0.45, 0.35, wn.y));
            float ao = lerp(0.78, 1.0, cavityAO) * (1.0 - saturate(input.rockMeta.y) * 0.28) * lerp(1.0, skyAO, 0.35) * downAO;
            half rockSpecScale = (half)lerp(0.20, 0.68, saturate(localWet * 0.45 + anyPool + rockBeadCov));
            return half4(Stage8EvaluateLitPBR(
                posWS, litNormal, viewDir, shadowCoord, screenUV,
                (half3)clamp(col, 0.008, 0.94), 0.0h, (half)roughness, (half)ao,
                (half)(clearCoat * _Stage8OptMicroOptics), 0.90h, glintEm, 0.0h, rockSpecScale), 1.0h);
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
            #pragma multi_compile _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _SCREEN_SPACE_IRRADIANCE
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull Back ZWrite On ColorMask 0
            HLSLPROGRAM
            #pragma vertex SV
            #pragma fragment SF
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            struct A { float4 p : POSITION; float3 n : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 c : SV_POSITION; };
            V SV(A i) { V o; UNITY_SETUP_INSTANCE_ID(i); float3 w = TransformObjectToWorld(i.p.xyz); float3 nw = TransformObjectToWorldNormal(i.n); o.c = TransformWorldToHClip(ApplyShadowBias(w, nw, _LightDirection));
            #if UNITY_REVERSED_Z
            o.c.z = min(o.c.z, UNITY_NEAR_CLIP_VALUE);
            #else
            o.c.z = max(o.c.z, UNITY_NEAR_CLIP_VALUE);
            #endif
            return o; }
            half4 SF(V i) : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            Cull Back ZWrite On ColorMask R
            HLSLPROGRAM
            #pragma vertex DV
            #pragma fragment DF
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct A { float4 p : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 c : SV_POSITION; };
            V DV(A i) { V o; UNITY_SETUP_INSTANCE_ID(i); o.c = TransformObjectToHClip(i.p.xyz); return o; }
            half4 DF(V i) : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormals" }
            Cull Back ZWrite On
            HLSLPROGRAM
            #pragma vertex DNV
            #pragma fragment DNF
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct A { float4 p : POSITION; float3 n : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 c : SV_POSITION; float3 n : TEXCOORD0; };
            V DNV(A i) { V o; UNITY_SETUP_INSTANCE_ID(i); o.c = TransformObjectToHClip(i.p.xyz); o.n = TransformObjectToWorldNormal(i.n); return o; }
            half4 DNF(V i) : SV_Target { return half4(NormalizeNormalPerPixel(i.n), 0); }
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
                float2 uv1 : TEXCOORD1;
                float2 uv2 : TEXCOORD2;
            };
            struct MetaVary
            {
                float4 positionCS : SV_POSITION;
            };
            MetaVary MetaVert(MetaAttr input)
            {
                MetaVary o;
                o.positionCS = UnityMetaVertexPosition(input.positionOS.xyz, input.uv1, input.uv2);
                return o;
            }
            half4 MetaFrag(MetaVary input) : SV_Target
            {
                MetaInput metaInput = (MetaInput)0;
                metaInput.Albedo = (half3)lerp(_BaseColor.rgb, _CapColor.rgb, 0.25);
                metaInput.Emission = 0.0h;
                return UnityMetaFragment(metaInput);
            }
            ENDHLSL
        }
    }
}
