Shader "Stage8F/RainCurtain"
{
    Properties
    {
        _MainTex ("Rain Curtain Streaks", 2D) = "white" {}
        _Tint ("Curtain Color", Color) = (0.62, 0.70, 0.78, 0.24)
        _ScrollSpeed ("Scroll Speed", Float) = 1.65
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+5" }

        Pass
        {
            Name "RainCurtainForward"
            Cull Off ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float4 _Tint;
                float _ScrollSpeed;
            CBUFFER_END

            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);

            struct Attributes
            {
                float4 posOS : POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 posCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 posWS : TEXCOORD1;
                float4 col : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes i)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.posWS = TransformObjectToWorld(i.posOS.xyz);
                o.posCS = TransformWorldToHClip(o.posWS);
                o.uv = TRANSFORM_TEX(i.uv, _MainTex);
                o.col = i.color;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                if (_Stage8RainIntensity <= 0.01 || _Stage8RainMotionActive < 0.5) discard;

                float dist = length(GetCameraPositionWS() - i.posWS);
                float nearFade = smoothstep(22.0, 58.0, dist);
                float farFade = 1.0 - smoothstep(320.0, 640.0, dist);

                float2 screenUV = GetNormalizedScreenSpaceUV(i.posCS);
                float sceneEye = LinearEyeDepth(SampleSceneDepth(screenUV), _ZBufferParams);
                float curEye = LinearEyeDepth(i.posCS.z, _ZBufferParams);
                float depthSoft = saturate((sceneEye - curEye) * 0.14);

                float2 suv1 = i.uv * float2(3.5, 1.4) + float2(0.05 * _Time.y, _Time.y * _ScrollSpeed);
                float2 suv2 = i.uv * float2(6.2, 2.2) + float2(-0.04 * _Time.y, _Time.y * _ScrollSpeed * 1.28);
                float s1 = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, suv1).r;
                float s2 = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, suv2).r;
                float streak = saturate(s1 * 0.62 + s2 * 0.38);

                float edgeFade = smoothstep(0.0, 0.15, i.uv.x) * smoothstep(1.0, 0.85, i.uv.x)
                               * smoothstep(0.0, 0.12, i.uv.y) * smoothstep(1.0, 0.80, i.uv.y);

                float alpha = streak * edgeFade * nearFade * farFade * depthSoft * _Tint.a * _Stage8RainIntensity * i.col.a;
                if (alpha < 0.004) discard;
                return half4(_Tint.rgb * i.col.rgb, alpha);
            }
            ENDHLSL
        }
    }
}
