Shader "Stage8F/RainStreak"
{
    Properties
    {
        _Tint ("Rain Streak Tint", Color) = (0.76, 0.84, 0.94, 0.34)
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+10" }

        Pass
        {
            Name "RainStreakForward"
            Cull Off ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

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

                float shelter = Stage8SampleRainShelter(i.posWS);
                if (shelter > 0.65) discard;

                // Wide, soft, anti-aliased refractive 3D rain streaks matching Godot v13r1301
                float uC = (i.uv.x - 0.5) * 2.0;
                float edgeAA = 1.0 - smoothstep(0.12, 1.0, abs(uC));
                float hFade = exp(-uC * uC * 2.4) * edgeAA;
                float vFade = pow(smoothstep(0.0, 0.65, i.uv.y), 0.75) * (1.0 - smoothstep(0.78, 1.0, i.uv.y));
                float shimmer = 0.80 + 0.20 * sin(i.uv.y * 12.0 + i.posWS.x * 0.21 + i.posWS.z * 0.37 + _Stage8RainFlowTime * 16.0);
                float groundFade = smoothstep(_Stage8WaterLevelY - 0.45, _Stage8WaterLevelY + 0.20, i.posWS.y);

                float3 viewVec = GetCameraPositionWS() - i.posWS;
                float camDist = length(viewVec);
                float3 viewDir = viewVec / max(camDist, 1e-4);
                float nearCamFade = smoothstep(2.4, 7.6, camDist);
                float farCamFade = 1.0 - smoothstep(38.0, 88.0, camDist);

                float2 screenUV = GetNormalizedScreenSpaceUV(i.posCS);
                float2 refractOffset = float2((i.uv.x - 0.5) * 0.0042, -0.0052) * (hFade * vFade);
                float3 refractBg = SampleSceneColor(saturate(screenUV + refractOffset));
                float breakGlint = pow(max(dot(viewDir, -SafeNormalize(_Stage8SkyBreakDir)), 0.0), 3.0) * 0.42;
                float3 waterCol = _Tint.rgb * i.col.rgb * (0.90 + 0.22 * shimmer + breakGlint);
                float3 rAdd;
                float rAb;
                Stage8EvalRainLocalLights(i.posWS, viewDir, rAdd, rAb);
                float3 litScatter = rAdd * (0.95 + 0.35 * shimmer);
                waterCol += litScatter * 1.40;
                float3 streakCol = lerp(refractBg * 1.10 + waterCol * 0.28, waterCol, saturate(0.56 + rAb * 0.38));
                streakCol += litScatter * (0.45 + 0.55 * hFade * vFade);

                float alpha = saturate(hFade * vFade * shimmer * i.col.a * (_Tint.a * 1.45 + rAb * 0.42) * _Stage8RainIntensity * (1.0 - shelter) * groundFade * nearCamFade * farCamFade);
                alpha = min(alpha, 0.84);
                if (alpha < 0.002) discard;
                return half4(max(streakCol, 0.0), alpha);
            }
            ENDHLSL
        }
    }
}
