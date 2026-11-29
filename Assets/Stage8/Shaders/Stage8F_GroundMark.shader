Shader "Stage8F/GroundMark"
{
    Properties
    {
        _MainTex ("Albedo Alpha", 2D) = "white" {}
        _BumpMap ("Normal Map", 2D) = "bump" {}
        _BumpScale ("Normal Scale", Range(0, 3)) = 1.45
        _BaseColor ("Tint", Color) = (0.34, 0.16, 0.08, 1)
        _Roughness ("Roughness", Range(0.1, 1.0)) = 0.90
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-100" }

        HLSLINCLUDE
        #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _MainTex_ST;
            float4 _BaseColor;
            float _BumpScale;
            float _Roughness;
        CBUFFER_END

        TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
        TEXTURE2D(_BumpMap); SAMPLER(sampler_BumpMap);

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 tangentOS : TANGENT;
            float2 uv0 : TEXCOORD0;
            float4 color : COLOR;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 posWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float4 tangentWS : TEXCOORD2;
            float2 uv0 : TEXCOORD3;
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
            o.posWS = TransformObjectToWorld(input.positionOS.xyz);
            o.normalWS = TransformObjectToWorldNormal(input.normalOS);
            o.tangentWS = float4(TransformObjectToWorldDir(input.tangentOS.xyz), input.tangentOS.w);
            o.positionCS = TransformWorldToHClip(o.posWS);
            o.uv0 = input.uv0 * _MainTex_ST.xy + _MainTex_ST.zw;
            o.color0 = input.color;
            return o;
        }

        half4 Frag(Varyings input) : SV_Target
        {
            UNITY_SETUP_INSTANCE_ID(input);
            Stage8ApplyPlanarClip(input.posWS);

            float4 tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv0);
            float alpha = saturate(tex.a * _BaseColor.a * input.color0.a);
            if (alpha < 0.004)
                discard;

            float3 wn = SafeNormalize(input.normalWS);
            float3 wt = SafeNormalize(input.tangentWS.xyz);
            float3 wb = SafeNormalize(cross(wn, wt) * input.tangentWS.w);

            float4 nm = SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, input.uv0);
            float bumpAlpha = smoothstep(0.0, 0.40, input.color0.a);
            float3 tsN = normalize(float3((nm.rg * 2.0 - 1.0) * (_BumpScale * bumpAlpha), max(0.05, nm.b * 2.0 - 1.0)));
            float3 litN = SafeNormalize(wt * tsN.x + wb * tsN.y + wn * tsN.z);

            float3 alb = tex.rgb * _BaseColor.rgb * input.color0.rgb;
            alb = lerp(alb, alb * float3(0.55, 0.50, 0.46), saturate(_Stage8Wetness) * 0.65);
            float rough = clamp(lerp(_Roughness, 0.42, saturate(_Stage8Wetness) * 0.70), 0.15, 0.96);
            half ao = (half)lerp(1.0, 0.72, smoothstep(0.15, 0.85, alpha));

            float3 viewDir = SafeNormalize(GetCameraPositionWS() - input.posWS);
            float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
            float4 shadowCoord = TransformWorldToShadowCoord(input.posWS);

            half3 lit = Stage8EvaluateLitPBR(
                input.posWS, litN, viewDir, shadowCoord, screenUV,
                (half3)alb, 0.0h, (half)rough, ao,
                0.0h, 0.5h, half3(0.0h, 0.0h, 0.0h), 0.0h, 0.35h);

            return half4(lit, (half)alpha);
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            Cull Off
            ZWrite Off
            ZTest LEqual
            Offset -1, -1
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _STAGE8_PLANAR_CLIP
            #pragma multi_compile_instancing
            ENDHLSL
        }
    }
}
