Shader "Stage8F/Lightning"
{
    Properties
    {
        _Intensity ("Intensity", Float) = 1.0
        _CoreColor ("Core Color", Color) = (0.96, 0.98, 1.0, 1)
        _VioletColor ("Violet Plasma Color", Color) = (0.52, 0.22, 1.0, 1)
        _CoronaColor ("Blue Corona Color", Color) = (0.12, 0.36, 1.0, 1)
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

            float LHash(float n)
            {
                return frac(sin(n * 127.1) * 43758.5453);
            }

            float LNoise(float x)
            {
                float i = floor(x);
                float f = frac(x);
                float u = f * f * (3.0 - 2.0 * f);
                return lerp(LHash(i), LHash(i + 1.0), u);
            }

            Varyings Vert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float3 centerW = TransformObjectToWorld(input.positionOS.xyz);
                float3 camPos = GetCameraPositionWS();
                float3 toCam = camPos - centerW;
                float camD = max(length(toCam), 1.0);
                float3 posWS;

                if (input.uv1.y < -0.5)
                {
                    float3 camRight = SafeNormalize(UNITY_MATRIX_V[0].xyz);
                    float3 camUp = SafeNormalize(UNITY_MATRIX_V[1].xyz);
                    float2 off = (input.uv - 0.5) * 2.0 * input.uv1.x;
                    posWS = centerW + camRight * off.x + camUp * off.y;
                }
                else
                {
                    float3 tang = SafeNormalize(input.tangentWS);
                    float3 viewDir = toCam / camD;
                    float3 right = cross(viewDir, tang);
                    float rLen = length(right);
                    right = rLen > 1e-4 ? (right / rLen) : float3(1.0, 0.0, 0.0);

                    float wGuard = max(abs(input.uv1.x), camD * 0.0016);
                    float sideSign = (input.uv.x - 0.5) * 2.0;
                    posWS = centerW + right * (sideSign * wGuard);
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
                    float r2 = dot(gp, gp);
                    if (r2 >= 1.0) discard;
                    float g = exp(-r2 * 7.2);
                    float gOuter = exp(-r2 * 2.5) * 0.45;
                    float3 gcol = (_CoreColor.rgb * (g * 3.8) + _VioletColor.rgb * (gOuter * 1.4)) * input.color.rgb * (_Intensity * input.color.a);
                    return half4(gcol, saturate((g + gOuter) * input.color.a * _Intensity));
                }

                float d = abs(input.uv.x - 0.5) * 2.0;
                float core = exp(-d * d * 48.0);
                float inner = exp(-d * d * 11.0);
                float halo = exp(-d * d * 2.6) * (1.0 - smoothstep(0.65, 1.0, d));

                float bead = 0.78 + 0.34 * LNoise(input.uv.y * 28.0 + input.uv1.y * 19.3);
                float branchAtt = input.color.a;
                float3 plasma = _CoreColor.rgb * (core * 24.0 * bead)
                              + _VioletColor.rgb * (inner * 4.8 * (0.85 + 0.30 * bead))
                              + _CoronaColor.rgb * (halo * 1.4);
                float3 bolt = plasma * input.color.rgb * (_Intensity * branchAtt);
                return half4(bolt, saturate((core + inner * 0.7 + halo * 0.45) * branchAtt * _Intensity));
            }
            ENDHLSL
        }
    }
}
