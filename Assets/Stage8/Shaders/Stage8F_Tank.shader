Shader "Stage8F/Tank"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (0.31, 0.34, 0.22, 1)
        _Metallic ("Metallic", Range(0, 1)) = 0.20
        _Roughness ("Roughness", Range(0.05, 1)) = 0.62
        _IsHeadlight ("Is Headlight Lens", Float) = 0.0
        _EmissiveStrength ("Headlight Emissive", Range(0, 20)) = 1.2
        _SandPatinaTex ("Sand Patina", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }

        HLSLINCLUDE
        #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseColor;
            float _Metallic;
            float _Roughness;
            float _IsHeadlight;
            float _EmissiveStrength;
        CBUFFER_END

        TEXTURE2D(_SandPatinaTex); SAMPLER(sampler_SandPatinaTex);

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 color : COLOR;
            float4 uv1 : TEXCOORD1;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 posWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float3 posOS : TEXCOORD2;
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
            o.posOS = input.positionOS.xyz;
            o.posWS = TransformObjectToWorld(input.positionOS.xyz);
            o.normalWS = TransformObjectToWorldNormal(input.normalOS);
            o.positionCS = TransformWorldToHClip(o.posWS);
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
            float closeDetail = 1.0 - smoothstep(16.0, 90.0, viewDist);

            if (_IsHeadlight > 0.5)
            {
                float3 emCol = float3(1.0, 0.92, 0.72) * _EmissiveStrength;
                return half4(Stage8EvaluateLitPBR(
                    posWS, wn, viewDir, shadowCoord, screenUV,
                    half3(0.85, 0.84, 0.78), 0.1h, 0.12h, 1.0h, 0.5h, 0.95h, (half3)emCol, 1.0h), 1.0h);
            }

            float4 pat = SAMPLE_TEXTURE2D(_SandPatinaTex, sampler_SandPatinaTex, posWS.xz * 0.45);
            float3 albedo = _BaseColor.rgb * lerp(float3(1,1,1), saturate(input.color0.rgb * 1.08), 0.35);

            // Fine lower-hull desert red-dust coat blending gracefully
            float dust = smoothstep(1.3, 0.05, input.posOS.y) * saturate(0.35 + 0.65 * pat.r) * (1.0 - _Stage8Wetness * 0.55);
            albedo = lerp(albedo, float3(0.62, 0.37, 0.22), dust * 0.38);

            float shelter = Stage8SampleRainShelter(posWS);
            float wet = saturate(_Stage8Wetness * (1.0 - shelter * 0.65) * (0.65 + 0.35 * wn.y));
            albedo *= lerp(1.0, 0.62, wet * 0.75);

            float rough = lerp(_Roughness, 0.18, wet * 0.80);
            float3 litN = wn;
            float clearCoat = wet * 0.55;

            if (closeDetail > 0.05 && _Stage8Wetness > 0.05)
            {
                float beadMask;
                float3 beadN;
                float beadCoat;
                Stage8EvalRainBeads(posWS, wn, _Stage8Wetness * closeDetail, _Stage8RainFlowTime, 0.95, beadMask, beadN, beadCoat);
                litN = lerp(wn, beadN, beadMask);
                clearCoat = max(clearCoat, beadCoat);
                rough = lerp(rough, 0.05, beadMask * 0.9);
            }

            return half4(Stage8EvaluateLitPBR(
                posWS, litN, viewDir, shadowCoord, screenUV,
                (half3)albedo, (half)_Metallic, (half)rough, 1.0h,
                (half)(clearCoat * _Stage8OptMicroOptics), 0.92h, 0.0h, 0.0h), 1.0h);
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
