Shader "Stage8F/Foliage"
{
    Properties
    {
        _BaseColor ("Base Foliage / Bark Color", Color) = (0.34, 0.45, 0.20, 1)
        _SubsurfaceColor ("Subsurface Rim Tint", Color) = (0.58, 0.72, 0.24, 1)
        _IsBark ("Is Bark", Float) = 0.0
        _IsGrass ("Is Grass Tuft", Float) = 0.0

        _FoliageAlbedoAoTex ("Foliage Albedo AO", 2D) = "white" {}
        _FoliageNormalTex ("Foliage Cluster Normal", 2D) = "bump" {}
        _BarkNormalTex ("Bark Normal", 2D) = "bump" {}
        _BarkRoughAoTex ("Bark Rough AO", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }

        HLSLINCLUDE
        #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseColor;
            float4 _SubsurfaceColor;
            float _IsBark;
            float _IsGrass;
        CBUFFER_END

        TEXTURE2D(_FoliageAlbedoAoTex); SAMPLER(sampler_FoliageAlbedoAoTex);
        TEXTURE2D(_FoliageNormalTex);   SAMPLER(sampler_FoliageNormalTex);
        TEXTURE2D(_BarkNormalTex);      SAMPLER(sampler_BarkNormalTex);
        TEXTURE2D(_BarkRoughAoTex);     SAMPLER(sampler_BarkRoughAoTex);

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 color : COLOR;
            float2 uv0 : TEXCOORD0;
            float4 uv1 : TEXCOORD1; // (hNorm, radialNorm, crownAO, seed)
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 posWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float2 uv0 : TEXCOORD2;
            float4 meta : TEXCOORD3;
            float4 color0 : COLOR;
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
        };

        Varyings Vert(Attributes input)
        {
            Varyings o;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, o);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
            float3 pWS = TransformObjectToWorld(input.positionOS.xyz);
            float swayMask = _IsBark < 0.5 ? saturate(input.uv1.x * 0.7 + input.uv1.y * 0.3) : 0.0;
            float t = _Time.y * (1.35 + _Stage8RainIntensity * 0.85);
            float windAmp = (0.045 + _Stage8RainIntensity * 0.04) * (_IsGrass > 0.5 ? 1.4 : 1.0);
            pWS.x += sin(t + pWS.z * 0.35 + pWS.x * 0.25) * windAmp * swayMask;
            pWS.z += cos(t * 0.85 + pWS.x * 0.30) * windAmp * 0.65 * swayMask;

            o.posWS = pWS;
            o.normalWS = TransformObjectToWorldNormal(input.normalOS);
            o.positionCS = TransformWorldToHClip(pWS);
            o.uv0 = input.uv0;
            o.meta = input.uv1;
            o.color0 = input.color;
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
            float closeDetail = 1.0 - smoothstep(6.0, 22.0, viewDist);

            float wet = _Stage8Wetness * (1.0 - Stage8SampleRainShelter(posWS) * 0.5);

            if (_IsBark > 0.5)
            {
                float3 bSlope;
                float4 bRao;
                Stage8SampleTriplanarNormalAndData(
                    TEXTURE2D_ARGS(_BarkNormalTex, sampler_BarkNormalTex),
                    TEXTURE2D_ARGS(_BarkRoughAoTex, sampler_BarkRoughAoTex),
                    posWS, wn, 0.75, bSlope, bRao);

                float rootSplash = smoothstep(0.16, 0.0, input.meta.x);
                float3 collarCol = lerp(float3(0.71, 0.37, 0.21), float3(0.32, 0.20, 0.14), _Stage8Wetness);
                float3 albedo = _BaseColor.rgb * lerp(0.84, 1.12, bRao.r) * lerp(1.0, 0.54, wet * 0.84);
                albedo = lerp(albedo, collarCol, rootSplash * 0.62);
                float3 litN = normalize(wn + bSlope * (0.45 * closeDetail));
                float rough = lerp(0.84, 0.95, bRao.g);
                rough = lerp(rough, 0.42, wet * 0.72);
                float clearCoat = wet * 0.25;
                if (closeDetail > 0.05 && _Stage8Wetness > 0.05)
                {
                    float beadMask;
                    float3 beadN;
                    float beadCoat;
                    Stage8EvalRainBeads(posWS, litN, _Stage8Wetness * closeDetail, _Stage8RainFlowTime, 0.78, beadMask, beadN, beadCoat);
                    litN = lerp(litN, beadN, beadMask * closeDetail);
                    clearCoat = max(clearCoat, beadCoat * 0.45 * closeDetail);
                    rough = lerp(rough, 0.16, beadMask * 0.82 * closeDetail);
                }
                float ao = lerp(0.76, 1.0, input.meta.z) * lerp(1.0, 0.68, rootSplash * 0.75);
                return half4(Stage8EvaluateLitPBR(
                    posWS, litN, viewDir, shadowCoord, screenUV,
                    (half3)albedo, 0.0h, (half)rough, (half)ao,
                    (half)(clearCoat * _Stage8OptMicroOptics), 0.84h, 0.0h, 0.0h), 1.0h);
            }
            else
            {
                float vf1, vf2;
                float2 vCell;
                Stage8Voronoi(posWS.xz * 1.15 + posWS.y * 0.55, 137u, vf1, vf2, vCell);
                float4 clData = SAMPLE_TEXTURE2D(_FoliageAlbedoAoTex, sampler_FoliageAlbedoAoTex, posWS.xz * 0.65 + posWS.y * 0.45);
                float3 clNorm = UnpackNormal(SAMPLE_TEXTURE2D(_FoliageNormalTex, sampler_FoliageNormalTex, posWS.xz * 0.75 + posWS.y * 0.5));
                float3 albedo = _BaseColor.rgb * lerp(float3(1,1,1), saturate(input.color0.rgb * 1.15), _IsGrass > 0.5 ? 0.55 : 0.25);
                albedo *= lerp(0.86, 1.12, clData.r) * lerp(0.92, 1.08, vCell.x);
                albedo *= lerp(1.0, 0.66, wet * 0.68);

                float crownWet = wet * smoothstep(-0.15, 0.55, wn.y);
                float3 litN = Stage8PerturbNormalWS(wn, clNorm.xy * (lerp(0.16, 0.40, smoothstep(-0.2, 0.4, wn.y)) * closeDetail));
                float rough = lerp(0.70, 0.86, 1.0 - clData.g);
                rough = lerp(rough, 0.42, crownWet * 0.68);
                float ao = lerp(0.74, 1.0, input.meta.z * (0.65 + 0.35 * clData.a));

                // Subsurface warm desert backlit scatter
                Light sun = GetMainLight();
                float backLit = pow(saturate(dot(viewDir, -sun.direction)), 2.2) * (0.35 + 0.65 * input.meta.y);
                float3 sss = _SubsurfaceColor.rgb * sun.color * (backLit * 0.38 * (1.0 - _Stage8Wetness * 0.6));

                return half4(Stage8EvaluateLitPBR(
                    posWS, litN, viewDir, shadowCoord, screenUV,
                    (half3)albedo, 0.0h, (half)rough, (half)ao,
                    (half)(crownWet * 0.24 * _Stage8OptMicroOptics), 0.86h, (half3)sss, 0.0h), 1.0h);
            }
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
