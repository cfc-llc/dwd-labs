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
            float lodT = smoothstep(24.0, 72.0, length(wpNear - _Stage8ActiveCamPos)) * hasMacroN;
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

        // Symmetric C1 bilinear hash-rotated lookup (ZERO periodic grid jumps or horizontal/diagonal FFT spikes)
        float4 SampleSandAntiTile(TEXTURE2D_PARAM(tex, samp), float2 p)
        {
            float2 shifted = p - 0.5;
            float2 cell = floor(shifted);
            float2 f = frac(shifted);
            float2 u = f * f * (3.0 - 2.0 * f);
            float4 acc = 0.0;
            [unroll]
            for (int y = 0; y <= 1; y++)
            {
                [unroll]
                for (int x = 0; x <= 1; x++)
                {
                    float2 nb = cell + float2(x, y);
                    float2 rnd = Stage8Hash22((int2)nb, 53u);
                    float ang = rnd.x * 6.283185;
                    float2x2 rmat = float2x2(cos(ang), -sin(ang), sin(ang), cos(ang));
                    float2 luv = mul(rmat, p - (nb + 0.5)) + rnd * 1.73;
                    float wx = x == 0 ? (1.0 - u.x) : u.x;
                    float wy = y == 0 ? (1.0 - u.y) : u.y;
                    acc += SAMPLE_TEXTURE2D(tex, samp, luv) * (wx * wy);
                }
            }
            return acc;
        }

        half4 Frag(Varyings input) : SV_Target
        {
            UNITY_SETUP_INSTANCE_ID(input);
            Stage8ApplyPlanarClip(input.posWS);

            float3 posWS = input.posWS;
            float3 wn = normalize(input.normalWS);
            float3 viewVec = GetCameraPositionWS() - posWS;
            float viewDist = length(viewVec);
            float3 viewDir = viewVec / max(viewDist, 1e-4);
            float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
            float4 shadowCoord = TransformWorldToShadowCoord(posWS);

            float nearDetail = 1.0 - smoothstep(18.0, 88.0, viewDist);
            float closeDetail = 1.0 - smoothstep(6.0, 42.0, viewDist);
            float midDist = 1.0 - smoothstep(260.0, 560.0, viewDist);

            float2 uvWarp = float2(
                Stage8ValueNoise(posWS.xz * 0.095 + float2(3.1, 7.4)),
                Stage8ValueNoise(posWS.xz * 0.095 - float2(5.2, 2.8))
            ) * 1.65;
            float2 uvMacro = posWS.xz * 0.043 + uvWarp * 0.35;
            float2 uvMicro = posWS.xz * 0.31 + uvWarp * 0.65;
            float4 rao = SampleSandAntiTile(TEXTURE2D_ARGS(_SandRoughAoTex, sampler_SandRoughAoTex), uvMacro);
            float4 pat = SampleSandAntiTile(TEXTURE2D_ARGS(_SandPatinaTex, sampler_SandPatinaTex), uvMacro * 1.29);
            float3 sandN = UnpackNormal(SampleSandAntiTile(TEXTURE2D_ARGS(_SandNormalTex, sampler_SandNormalTex), uvMacro));
            float3 microN = UnpackNormal(SampleSandAntiTile(TEXTURE2D_ARGS(_SandMicroNormalTex, sampler_SandMicroNormalTex), uvMicro));
            float4 microHr = SampleSandAntiTile(TEXTURE2D_ARGS(_SandMicroHrTex, sampler_SandMicroHrTex), uvMicro);

            float f1, f2;
            float2 cellRnd;
            Stage8Voronoi(posWS.xz * 0.36 + uvWarp * 0.95, 19u, f1, f2, cellRnd);
            float polyTint = lerp(0.93, 1.07, cellRnd.x);
            float gritSpot = smoothstep(0.28, 0.04, f1) * step(0.76, cellRnd.y) * closeDetail;

            float macroVar = Stage8Fbm3(posWS.xz * 0.017 + float2(4.2, -1.7));
            float midVar = Stage8Fbm3(posWS.xz * 0.135 + float2(-6.3, 9.1));
            float fineVar = Stage8Fbm3(posWS.xz * 0.42 + float2(11.4, -3.9));
            float2 rotP1 = float2(0.86 * posWS.x + 0.51 * posWS.z, -0.51 * posWS.x + 0.86 * posWS.z);
            float2 rotP2 = float2(0.37 * posWS.x - 0.93 * posWS.z, 0.93 * posWS.x + 0.37 * posWS.z);
            float2 rotP3 = float2(-0.62 * posWS.x + 0.78 * posWS.z, -0.78 * posWS.x - 0.62 * posWS.z);
            float v2GrainMask = smoothstep(90.0, 180.0, viewDist) * midDist;
            float duneMicro = Stage8ValueNoise(rotP1 * 0.68 + uvWarp * 1.7) * 0.52 + Stage8ValueNoise(rotP2 * 1.38 - uvWarp * 1.3) * 0.48;
            float duneFine = Stage8ValueNoise(rotP3 * 2.35 + uvWarp * 0.9);
            float duneMix = duneMicro * 0.58 + duneFine * 0.42;
            float duneContrast = smoothstep(0.20, 0.80, duneMix);

            float3 baseAlbedo = lerp(_BaseColor.rgb, _DeepSandColor.rgb, saturate(macroVar * 0.54 + (1.0 - wn.y) * 1.15));
            // Apply subtle Monument Valley facet warmth & crest variation encoded by Stage A/B sculpting
            float3 facetTint = clamp(input.color0.rgb / float3(0.62, 0.155, 0.045), 0.82, 1.18);
            baseAlbedo *= lerp(float3(1.0, 1.0, 1.0), facetTint, 0.55 * (1.0 - _IsLakeBed));
            baseAlbedo *= lerp(0.91, 1.09, pat.r * 0.08 + midVar * 0.48 + fineVar * 0.44);
            baseAlbedo *= lerp(1.0, polyTint, saturate(nearDetail * 0.75 + 0.25));
            baseAlbedo *= lerp(1.0, lerp(0.83, 1.17, duneContrast), midDist);
            baseAlbedo = lerp(baseAlbedo, baseAlbedo * 0.86, gritSpot * 0.18);

            // Oasis Biome Map (Unity World XZ [-220..220] x [-180..260] -> [0..1])
            float2 biomeUV = (posWS.xz - _OasisBiomeRect.xy) / max(_OasisBiomeRect.zw - _OasisBiomeRect.xy, 1.0);
            float biomeIn = step(0.0, biomeUV.x) * step(biomeUV.x, 1.0) * step(0.0, biomeUV.y) * step(biomeUV.y, 1.0);
            float4 biome = SAMPLE_TEXTURE2D(_OasisBiomeMap, sampler_OasisBiomeMap, saturate(biomeUV)) * biomeIn;

            float mossHalo = biome.r * _Stage8OptSeamBevel;
            float canopyLitter = biome.g * _Stage8OptSeamBevel;
            float shoreDamp = max(biome.b, input.extraMask.w * biomeIn);
            float rockDust = biome.a * _Stage8OptSeamBevel;

            baseAlbedo = lerp(baseAlbedo, _MossColor.rgb, mossHalo * 0.18 * saturate(pat.g * 0.7 + 0.35));
            baseAlbedo = lerp(baseAlbedo, _LitterColor.rgb, canopyLitter * 0.42);
            baseAlbedo = lerp(baseAlbedo, float3(0.64, 0.31, 0.17), rockDust * 0.22);

            // Lake basin localization (Unity Z-flipped center = (-11.0, -6.7)); underwater silt starts at waterline, zero dry pale bathtub rim
            float lakeBasinZone = saturate(max(_IsLakeBed, biomeIn * smoothstep(52.0, 26.0, length(posWS.xz - float2(-11.0, -6.7)))));
            if ((_IsLakeBed > 0.5 || posWS.y < _LakeWaterY + 0.04) && lakeBasinZone > 0.05)
            {
                float subDepth = saturate((_LakeWaterY + 0.04 - posWS.y) / 1.85) * lakeBasinZone;
                float3 wetSilt = lerp(_LakeBedColor.rgb, float3(0.38, 0.22, 0.13), 0.72);
                baseAlbedo = lerp(baseAlbedo, wetSilt, saturate(subDepth * 0.78 + _IsLakeBed * 0.45));
            }

            // Rain & shore wetness darkening + concave hollow moisture (zero white salt/frost glare)
            float shelter = Stage8SampleRainShelter(posWS);
            float exposed = 1.0 - shelter * 0.85;
            float hollowWet = saturate(input.extraMask.x * 1.55) * _Stage8PuddleLevel;
            float lakeBankWet = smoothstep(_LakeWaterY + 0.85, _LakeWaterY - 0.15, posWS.y) * 0.82 * lakeBasinZone;
            float openRainWet = _Stage8Wetness * exposed * (0.65 + 0.35 * pat.b);
            float localWet = max(lakeBankWet, max(openRainWet, hollowWet));
            localWet = saturate(max(localWet, shoreDamp * 0.45 * (0.4 + 0.6 * _Stage8Wetness)));

            baseAlbedo *= lerp(float3(1.0, 1.0, 1.0), float3(0.46, 0.31, 0.23), localWet * 0.90);
            baseAlbedo *= lerp(1.0, 0.72, smoothstep(0.35, 0.85, input.concavity) * openRainWet);

            float2 duneN = float2(Stage8ValueNoise(rotP1 * 1.15 + float2(3.7, -2.1)) - 0.5, Stage8ValueNoise(rotP2 * 1.25 + float2(-4.3, 6.2)) - 0.5) * (0.36 * v2GrainMask * (1.0 - _Stage8Wetness * 0.88));
            float2 slopeXY = (sandN.xy * (0.20 * nearDetail) + microN.xy * (0.26 * closeDetail * _Stage8OptMicroOptics)) + duneN;
            float3 litNormal = Stage8PerturbNormalWS(wn, slopeXY);

            float glossZones = saturate(max(hollowWet, lakeBankWet * 0.90));
            baseAlbedo *= lerp(float3(1.0, 1.0, 1.0), float3(0.66, 0.60, 0.56), glossZones * 0.65);
            float roughness = lerp(0.84, 0.94, rao.r) * lerp(1.0, 0.88, microHr.g * closeDetail * _Stage8OptMicroOptics);
            roughness = lerp(roughness, 0.56, localWet * 0.85);
            roughness = lerp(roughness, 0.40, glossZones * 0.58);
            float ao = lerp(0.82, 1.0, rao.g) * lerp(1.0, 0.84, input.concavity * 0.50);

            Light sun = GetMainLight();
            float3 emission = (float3)Stage8EvalQuartzMicroGlints(
                posWS, litNormal, viewDir, sun.direction, sun.color, closeDetail * (1.0 - glossZones), localWet, _Stage8WeatherMode);

            half clearCoat = (half)(saturate(openRainWet * 0.08 + glossZones * 0.12) * _Stage8OptMicroOptics);
            return half4(Stage8EvaluateLitPBR(
                posWS, litNormal, viewDir, shadowCoord, screenUV,
                (half3)baseAlbedo, 0.0h, (half)roughness, (half)ao,
                clearCoat, 0.82h, (half3)emission, 0.0h), 1.0h);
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
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLEARCOAT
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
    }
}
