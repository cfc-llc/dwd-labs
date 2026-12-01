Shader "Stage14/SoftSmoke"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (0.78, 0.72, 0.66, 1)
        _WarmRim ("Warm Rim Color", Color) = (0.98, 0.72, 0.44, 1)
        _Alpha ("Opacity", Float) = 0.55
        _Seed ("Noise Seed", Float) = 1.0
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }

        Pass
        {
            Name "SoftSmokeForward"
            Tags { "LightMode"="UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float4 _WarmRim;
                float _Alpha;
                float _Seed;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 posWS : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            float SmokeHash(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float SmokeNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                float a = SmokeHash(i);
                float b = SmokeHash(i + float2(1.0, 0.0));
                float c = SmokeHash(i + float2(0.0, 1.0));
                float d = SmokeHash(i + float2(1.0, 1.0));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            Varyings Vert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                o.posWS = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.posWS);
                o.uv = input.uv;
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 centered = input.uv * 2.0 - 1.0;
                float dist = length(centered);

                // Billowing organic noise displacement around puff perimeter
                float n1 = SmokeNoise(centered * 2.6 + float2(_Seed * 3.1, -_Time.y * 0.45));
                float n2 = SmokeNoise(centered * 5.2 + float2(-_Time.y * 0.3, _Seed * 1.7));
                float wisp = n1 * 0.65 + n2 * 0.35;

                float radial = dist - (wisp - 0.45) * 0.36;
                float core = 1.0 - smoothstep(0.18, 0.92, radial);
                float puffAlpha = saturate(core * core * _Alpha * (0.72 + 0.38 * wisp));
                if (puffAlpha < 0.008) discard;

                Light mainLight = GetMainLight();
                float topGlow = saturate(0.55 + centered.y * 0.55 + wisp * 0.25);
                float rimMask = saturate(1.0 - centered.y * 0.4) * smoothstep(0.35, 0.85, radial);
                float3 litCol = _BaseColor.rgb * lerp(0.52, 1.08, topGlow) * (0.45 + 0.55 * saturate(mainLight.color + 0.25));
                litCol = lerp(litCol, _WarmRim.rgb, rimMask * 0.35);

                return half4(litCol, puffAlpha);
            }
            ENDHLSL
        }
    }
}
