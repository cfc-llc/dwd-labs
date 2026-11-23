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

                // Soft AA Gaussian pill silhouette avoiding hard white line aliasing
                float x = abs(i.uv.x - 0.5) * 2.0;
                float y = abs(i.uv.y - 0.5) * 2.0;
                float radial = exp(-x * x * 5.2) * (1.0 - smoothstep(0.55, 1.0, y));
                float groundFade = smoothstep(-2.1, -1.5, i.posWS.y);

                float alpha = radial * i.col.a * _Tint.a * _Stage8RainIntensity * (1.0 - shelter) * groundFade;
                if (alpha < 0.005) discard;
                return half4(_Tint.rgb * i.col.rgb, alpha);
            }
            ENDHLSL
        }
    }
}
