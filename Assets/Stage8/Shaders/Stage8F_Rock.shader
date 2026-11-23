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

            float nearDetail = 1.0 - smoothstep(45.0, 260.0, viewDist);
            float midDetail = 1.0 - smoothstep(140.0, 380.0, viewDist);
            float closeDetail = 1.0 - smoothstep(6.0, 24.0, viewDist);

            // Aperiodic domain-warped triplanar coords so cliff walls never show repeating texture grids or FFT peaks
            float3 triWarp = float3(
                Stage8ValueNoise(posWS.yz * 0.13 + float2(2.1, -3.7)),
                Stage8ValueNoise(posWS.xz * 0.13 - float2(4.4, 1.9)),
                Stage8ValueNoise(posWS.xy * 0.13 + float2(7.3, 5.1))
            ) * 2.4;
            float3 wPos = posWS + triWarp;

            float3 macroSlope, microSlope, stainSlope;
            float4 rao, microHr, stainMask;
            Stage8SampleTriplanarNormalAndData(
                TEXTURE2D_ARGS(_SandstoneNormalTex, sampler_SandstoneNormalTex),
                TEXTURE2D_ARGS(_SandstoneRoughAoTex, sampler_SandstoneRoughAoTex),
                wPos, wn, 0.037, macroSlope, rao);
            Stage8SampleTriplanarNormalAndData(
                TEXTURE2D_ARGS(_SandstoneMicroNormalTex, sampler_SandstoneMicroNormalTex),
                TEXTURE2D_ARGS(_SandstoneMicroHrTex, sampler_SandstoneMicroHrTex),
                wPos, wn, 0.24, microSlope, microHr);
            Stage8SampleTriplanarNormalAndData(
                TEXTURE2D_ARGS(_WaterStainNormalTex, sampler_WaterStainNormalTex),
                TEXTURE2D_ARGS(_WaterStainMaskRoughTex, sampler_WaterStainMaskRoughTex),
                wPos, wn, 0.075, stainSlope, stainMask);

            // Low-Poly Voronoi irregular mineral patina polygons + aperiodic warped geological bedding
            float vf1, vf2;
            float2 vCell;
            Stage8Voronoi(posWS.xz * 0.32 + posWS.xy * 0.14 + float2(input.rockMeta.w, 1.9), 79u, vf1, vf2, vCell);
            float patinaN = Stage8Fbm3(posWS.xz * 0.034 + float2(input.rockMeta.w * 2.7, 1.3));
            float yWarp = posWS.y * 0.36 + patinaN * 2.9 + Stage8ValueNoise(posWS.xz * 0.11 + input.rockMeta.w) * 1.4;
            float strataA = Stage8Fbm3(float2(yWarp, posWS.x * 0.021 - posWS.z * 0.017));
            float strataB = Stage8ValueNoise(float2(yWarp * 2.35 + 4.1, posWS.z * 0.031 + posWS.x * 0.019));
            float3 albedo = lerp(_BaseColor.rgb, _CreviceColor.rgb, saturate((1.0 - strataA) * 0.44 + (1.0 - strataB) * 0.18));
            albedo *= lerp(0.93, 1.07, vCell.x);

            // Sculpted mesa summit drainage basin depth stored in color0.b
            float basinDepth = saturate(input.color0.b);
            float colMix = lerp(0.94, 1.06, saturate(input.color0.r));
            albedo *= colMix;

            // Bevel edge mineral wear & crevice darkening ([X] Seam/Bevel)
            float edgeWear = input.rockMeta.x * _Stage8OptSeamBevel;
            float creviceAO = input.rockMeta.y * _Stage8OptSeamBevel;
            float hNorm = input.rockMeta.z;
            albedo = lerp(albedo, _CapColor.rgb, saturate(edgeWear * 0.45 + smoothstep(0.68, 0.96, wn.y) * 0.34));
            albedo = lerp(albedo, _CreviceColor.rgb * 0.85, saturate(creviceAO * 0.34));

            // Base talus sand-dust collar smoothly blending mesa base into surrounding desert sand ([X])
            float talusBlend = smoothstep(0.14, 0.0, hNorm) * smoothstep(-0.2, 0.7, wn.y) * _Stage8OptSeamBevel * (1.0 - _IsPebble);
            albedo = lerp(albedo, float3(0.73, 0.37, 0.21), talusBlend * 0.56);

            // Deep saturated wet terracotta cliffs + orientation-gated summit micro-puddle pockets & basin rims
            float shelter = Stage8SampleRainShelter(posWS);
            float exposed = 1.0 - shelter * 0.85;
            float vertWall = 1.0 - abs(wn.y);
            float rainStreak = saturate(stainMask.r * (0.45 + 0.55 * vertWall) * _Stage8Wetness * exposed);
            float upPitDir = smoothstep(0.88, 0.97, wn.y);
            float upPuddle = smoothstep(0.36, 0.16, rao.b * 0.4 + microHr.b * 0.6) * upPitDir * _Stage8Wetness * exposed * (1.0 - smoothstep(36.0, 95.0, viewDist));
            float wetRim = smoothstep(0.22, 0.56, basinDepth) * _Stage8Wetness * smoothstep(0.75, 0.92, wn.y);
            float totalWet = saturate(max(_Stage8Wetness * exposed * (0.55 + 0.45 * wn.y), rainStreak));
            albedo *= lerp(1.0, 0.54, totalWet * 0.85);
            albedo *= lerp(1.0, 0.76, wetRim);

            float3 litNormal = normalize(wn + (macroSlope * 0.22 * midDetail + microSlope * 0.16 * closeDetail * _Stage8OptMicroOptics + stainSlope * (0.24 * rainStreak)));
            float roughness = lerp(0.80, 0.94, rao.r) * lerp(1.0, 0.88, microHr.g * closeDetail * _Stage8OptMicroOptics);
            roughness = lerp(roughness, 0.52, totalWet * 0.82);
            roughness = lerp(roughness, 0.44, upPuddle * 0.60);

            float beadMask = 0.0;
            float clearCoat = saturate(totalWet * 0.06 + upPuddle * 0.10);
            if (closeDetail > 0.05 && _Stage8Wetness > 0.05)
            {
                float3 beadN;
                float beadCoat;
                Stage8EvalRainBeads(posWS, litNormal, _Stage8Wetness * exposed * closeDetail, _Stage8RainFlowTime, 0.75, beadMask, beadN, beadCoat);
                litNormal = lerp(litNormal, beadN, beadMask * closeDetail);
                clearCoat = max(clearCoat, beadCoat * 0.42 * closeDetail);
                roughness = lerp(roughness, 0.18, beadMask * 0.65 * closeDetail);
            }

            Light sun = GetMainLight();
            half3 glintEm = Stage8EvalQuartzMicroGlints(
                posWS, litNormal, viewDir, sun.direction, sun.color, closeDetail * (1.0 - beadMask), totalWet, _Stage8WeatherMode);

            float ao = lerp(0.78, 1.0, rao.g) * (1.0 - creviceAO * 0.35);
            return half4(Stage8EvaluateLitPBR(
                posWS, litNormal, viewDir, shadowCoord, screenUV,
                (half3)albedo, 0.0h, (half)roughness, (half)ao,
                (half)(clearCoat * _Stage8OptMicroOptics), 0.88h, glintEm, 0.0h), 1.0h);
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
    }
}
