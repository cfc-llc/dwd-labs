Shader "Stage8F/RainCurtain"
{
    Properties
    {
        _MainTex ("Rain Curtain Streaks", 2D) = "white" {}
        _Tint ("Curtain Color", Color) = (0.64, 0.71, 0.78, 0.22)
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
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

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
                float4 uv1 : TEXCOORD1; // x = ring index (0=Near, 1=Mid, 2=Far)
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 posCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 posWS : TEXCOORD1;
                float4 col : COLOR;
                float  ringIdx : TEXCOORD2;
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
                o.uv = i.uv;
                o.col = i.color;
                o.ringIdx = i.uv1.x;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                if (_Stage8RainIntensity <= 0.01 || _Stage8RainMotionActive < 0.5) discard;

                float3 camPos = GetCameraPositionWS();
                float3 viewDirW = normalize(camPos - i.posWS);
                float3 rainUpW = SafeNormalize(-_Stage8RainDirWorld);
                float axisVis = 1.0 - smoothstep(0.55, 0.96, abs(dot(viewDirW, rainUpW)));
                if (axisVis <= 0.001) discard;

                float shelter = Stage8SampleRainShelter(i.posWS);
                if (shelter > 0.72) discard;

                float2 screenUV = GetNormalizedScreenSpaceUV(i.posCS);
                float sceneEye = LinearEyeDepth(SampleSceneDepth(screenUV), _ZBufferParams);
                float curEye = LinearEyeDepth(i.posCS.z, _ZBufferParams);
                float dfade = i.ringIdx < 0.5 ? 1.8 : (i.ringIdx < 1.5 ? 3.2 : 6.0);
                float depthSoft = smoothstep(0.0, dfade, sceneEye - curEye);
                if (depthSoft <= 0.001) discard;

                // UV.y is 0 at cylinder bottom and vScale at cylinder top -> adding +flowTime moves rain strictly DOWNWARD
                float spdA = i.ringIdx < 0.5 ? 1.90 : (i.ringIdx < 1.5 ? 1.35 : 0.85);
                float spdB = i.ringIdx < 0.5 ? 1.48 : (i.ringIdx < 1.5 ? 1.05 : 0.66);
                float2 uvA = float2(i.uv.x, i.uv.y + _Stage8RainFlowTime * spdA);
                float2 uvB = float2(i.uv.x * 1.41 + 0.37, i.uv.y * 1.42 + 0.21 + _Stage8RainFlowTime * spdB);

                float rPrim = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uvA).r;
                float3 texB = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uvB).rgb;
                float wP = i.ringIdx < 0.5 ? 1.0 : (i.ringIdx < 1.5 ? 0.65 : 0.30);
                float wS = i.ringIdx < 0.5 ? 0.35 : (i.ringIdx < 1.5 ? 0.70 : 0.75);
                float sRaw = rPrim * wP + texB.g * wS;

                float3 bdir = normalize(_Stage8SkyBreakDir);
                float lit = 0.54 + 0.34 * pow(max(dot(-viewDirW, bdir), 0.0), 2.0) + 0.16 * clamp(dot(normalize(i.posWS - camPos), bdir) * 0.5 + 0.5, 0.0, 1.0);
                float3 col = i.col.rgb * lit;

                if (i.ringIdx < 0.5 && rPrim > 0.02)
                {
                    float slopeU = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uvA + float2(0.0025, 0.0)).r -
                                   SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uvA - float2(0.0025, 0.0)).r;
                    float2 refrUV = clamp(screenUV + float2(slopeU, -slopeU * 0.25) * 0.006, float2(0.002, 0.002), float2(0.998, 0.998));
                    float3 bgRefr = SampleSceneColor(refrUV);
                    col = lerp(bgRefr * 1.04 + col * 0.26, col, clamp(0.42 + 0.26 * rPrim, 0.0, 0.72));
                }

                float3 rAdd;
                float rAb;
                Stage8EvalRainLocalLights(i.posWS, viewDirW, rAdd, rAb);
                float3 curtainScatter = rAdd * (0.45 + 0.95 * sRaw);
                col += curtainScatter * 1.35;

                float alpha = clamp(sRaw * (i.col.a + rAb * 0.22) * _Stage8RainIntensity * depthSoft * (1.0 - shelter * 0.85) * axisVis, 0.0, 0.52);
                if (alpha < 0.002) discard;
                return half4(max(col, 0.0), alpha);
            }
            ENDHLSL
        }
    }
}
