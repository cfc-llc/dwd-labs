Shader "Stage8F/Lightning"
{
    Properties
    {
        _Intensity ("Intensity", Float) = 1.0
        _CoreColor ("Core Color", Color) = (1.0, 0.99, 1.0, 1)
        _VioletColor ("Violet Plasma Color", Color) = (0.72, 0.48, 1.0, 1)
        _CoronaColor ("Blue Corona Color", Color) = (0.28, 0.56, 1.0, 1)
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+10" "IgnoreProjector"="True" }
        Cull Off
        ZWrite Off
        Blend One One

        Pass
        {
            Name "Stage8Lightning"
            Tags { "LightMode"="Stage8FPostFogFX" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Intensity;
                float4 _CoreColor;
                float4 _VioletColor;
                float4 _CoronaColor;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 tangentWS : NORMAL;
                float2 uv : TEXCOORD0;      // x: 0..1 across width, y: 0..1 along length
                float2 uv1 : TEXCOORD1;     // x: halfWidth, y: seed (>=0) or -1.0 for contact glow
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 uv1 : TEXCOORD1;
                float4 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float3 posWS = TransformObjectToWorld(input.positionOS.xyz);
                if (input.uv1.y >= -0.5)
                {
                    float3 camPos = GetCameraPositionWS();
                    float3 toCam = camPos - posWS;
                    float camD = max(length(toCam), 0.5);
                    float3 tang = SafeNormalize(input.tangentWS);
                    float3 right = cross(toCam / camD, tang);
                    float rLen = length(right);
                    right = rLen > 1e-4 ? (right / rLen) : float3(1.0, 0.0, 0.0);

                    float halfW = max(abs(input.uv1.x), camD * 0.0012);
                    float side = input.uv.x * 2.0 - 1.0;
                    posWS += right * (side * halfW);
                }

                o.positionCS = TransformWorldToHClip(posWS);
                o.uv = input.uv;
                o.uv1 = input.uv1;
                o.color = input.color;
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                if (input.uv1.y < -0.5)
                {
                    float2 gp = input.uv * 2.0 - 1.0;
                    float d2 = dot(gp, gp);
                    if (d2 >= 1.0) discard;
                    float glow = exp(-d2 * 8.5) * 0.92 + exp(-d2 * 2.8) * 0.28;
                    float3 gcol = (_CoreColor.rgb * 1.45 + _VioletColor.rgb * 0.65) * glow * input.color.rgb * (input.color.a * _Intensity);
                    return half4(gcol, saturate(glow * _Intensity));
                }

                float edge = saturate(1.0 - abs(input.uv.x - 0.5) * 2.0);
                float bead = 0.88 + 0.12 * sin(input.uv.y * 42.0 + input.uv1.y * 6.2831);
                float core = exp(-pow(1.0 - edge, 2.0) * 32.0) * bead;
                float innerViolet = exp(-pow(1.0 - edge, 2.0) * 7.2);
                float outerCorona = pow(edge, 1.85) * 0.48;

                float branchAtt = input.color.a;
                float3 plasma = _CoreColor.rgb * (core * 12.0)
                              + _VioletColor.rgb * (innerViolet * 3.2)
                              + _CoronaColor.rgb * (outerCorona * 1.65);
                float3 bolt = plasma * input.color.rgb * (_Intensity * branchAtt);
                return half4(bolt, saturate((core + innerViolet * 0.7 + outerCorona) * branchAtt * _Intensity));
            }
            ENDHLSL
        }
    }
}
