Shader "Stage8F/RainMist"
{
    Properties
    {
        _Tint ("Splash Mist Tint", Color) = (0.72, 0.78, 0.84, 0.18)
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+2" }

        Pass
        {
            Name "RainMistForward"
            Cull Off ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Tint;
            CBUFFER_END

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
                o.uv = i.uv;
                o.col = i.color;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                if (_Stage8RainIntensity <= 0.01 || _Stage8RainMotionActive < 0.5) discard;
                if (Stage8SampleRainShelter(i.posWS) > 0.55) discard;

                float2 screenUV = GetNormalizedScreenSpaceUV(i.posCS);
                float sceneEye = LinearEyeDepth(SampleSceneDepth(screenUV), _ZBufferParams);
                float curEye = LinearEyeDepth(i.posCS.z, _ZBufferParams);
                // Surface-anchored crown raindrop splash matching Godot v13r1301 stage8f_rain_mist
                float depthSoft = saturate((sceneEye - curEye) * 1.25);
                float hNorm = saturate(i.uv.y);
                float px = abs(i.uv.x - 0.5) * 2.0;
                float widthLim = lerp(0.42, 0.98, sqrt(hNorm));
                float sideFade = 1.0 - smoothstep(widthLim * 0.35, widthLim, px);
                float ang = atan2(hNorm + 0.08, (i.uv.x - 0.5) * 1.4);
                float rays = 0.45 + 0.55 * smoothstep(0.15, 0.88, sin(ang * 11.0 + (i.posWS.x * 0.27 + i.posWS.z * 0.19) * 6.28) * 0.5 + 0.5);
                float vertEnv = exp(-hNorm * 3.1) * smoothstep(0.0, 0.10, hNorm) * smoothstep(1.0, 0.65, hNorm);
                float baseBead = exp(-hNorm * 7.5) * exp(-px * px * 9.0);
                float silhouette = sideFade * (vertEnv * rays + baseBead * 0.85);

                float camDist = length(GetCameraPositionWS() - i.posWS);
                float nearFade = smoothstep(1.5, 5.0, camDist);
                float farFade = 1.0 - smoothstep(38.0, 75.0, camDist);

                float3 camView = SafeNormalize(GetCameraPositionWS() - i.posWS);
                float3 rAdd;
                float rAb;
                Stage8EvalRainLocalLights(i.posWS, camView, rAdd, rAb);

                float alpha = saturate(silhouette * depthSoft * i.col.a * (_Tint.a * 1.9 + rAb * 0.30) * _Stage8RainIntensity * nearFade * farFade);
                alpha = min(alpha, 0.78);
                if (alpha < 0.004) discard;
                float3 splashCol = lerp(_Tint.rgb * i.col.rgb, _Tint.rgb * i.col.rgb * 1.32 + 0.08, saturate(baseBead + (1.0 - hNorm) * 0.35)) + rAdd * 1.15;
                return half4(splashCol, alpha);
            }
            ENDHLSL
        }
    }
}
