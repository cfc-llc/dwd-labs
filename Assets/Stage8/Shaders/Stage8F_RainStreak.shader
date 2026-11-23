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

                // Wide, soft, anti-aliased optical refractive 3D rain streaks (ZERO jagged white lines or sticks!)
                float x = abs(i.uv.x - 0.5) * 2.0;
                float y = abs(i.uv.y - 0.5) * 2.0;
                float radial = exp(-x * x * 3.8) * (1.0 - smoothstep(0.45, 1.0, y));
                float groundFade = smoothstep(-2.1, -1.45, i.posWS.y);

                float camDist = length(GetCameraPositionWS() - i.posWS);
                float nearCamFade = smoothstep(2.6, 8.2, camDist);
                float farCamFade = 1.0 - smoothstep(42.0, 95.0, camDist);

                float2 screenUV = GetNormalizedScreenSpaceUV(i.posCS);
                float2 refractOffset = float2((i.uv.x - 0.5) * 0.0042, -0.0052) * radial;
                float3 refractBg = SampleSceneColor(saturate(screenUV + refractOffset));
                float3 streakCol = lerp(refractBg * 1.10 + _Tint.rgb * 0.05, _Tint.rgb * i.col.rgb, 0.20);

                float alpha = radial * i.col.a * _Tint.a * _Stage8RainIntensity * (1.0 - shelter) * groundFade * nearCamFade * farCamFade * 0.20;
                if (alpha < 0.002) discard;
                return half4(max(streakCol, 0.0), alpha);
            }
            ENDHLSL
        }
    }
}
