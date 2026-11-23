Shader "Stage8F/CloudShadow"
{
    Properties
    {
    }
    SubShader
    {
        // Procedural Godot-matched ShadowCaster cloud canopy (Noon cumulus dapples + Rain storm break shafts)
        Tags { "RenderType"="TransparentCutout" "RenderPipeline"="UniversalPipeline" "Queue"="AlphaTest" }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull Off ZWrite On ColorMask 0
            HLSLPROGRAM
            #pragma vertex SV
            #pragma fragment SF
            #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"
            float3 _LightDirection;

            struct A { float4 p : POSITION; float3 n : NORMAL; };
            struct V { float4 c : SV_POSITION; float3 posWS : TEXCOORD0; };

            float Hash21C(float2 p)
            {
                return Stage8Hash21((int2)floor(p), 47u);
            }

            float Noise2C(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                return lerp(
                    lerp(Hash21C(i), Hash21C(i + float2(1, 0)), u.x),
                    lerp(Hash21C(i + float2(0, 1)), Hash21C(i + float2(1, 1)), u.x), u.y);
            }

            float Fbm4C(float2 p)
            {
                float v = 0.0, a = 0.5;
                float2x2 rot = float2x2(0.86, 0.50, -0.50, 0.86);
                for (int i = 0; i < 4; i++)
                {
                    v += a * Noise2C(p);
                    p = mul(rot, p) * 2.05;
                    a *= 0.5;
                }
                return v;
            }

            V SV(A i)
            {
                V o;
                float3 w = TransformObjectToWorld(i.p.xyz);
                float3 nw = TransformObjectToWorldNormal(i.n);
                o.posWS = w;
                o.c = TransformWorldToHClip(ApplyShadowBias(w, nw, _LightDirection));
                #if UNITY_REVERSED_Z
                o.c.z = min(o.c.z, UNITY_NEAR_CLIP_VALUE);
                #else
                o.c.z = max(o.c.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                return o;
            }

            half4 SF(V i) : SV_Target
            {
                float cov = _Stage8CloudCoverage;
                if (cov <= 0.01) discard;

                float2 p = i.posWS.xz * 0.0052;
                float2 warp = float2(Fbm4C(p * 0.65 + float2(2.3, 4.1)), Fbm4C(p * 0.65 - float2(5.1, 1.7)));
                float raw = Fbm4C(p + (warp - 0.5) * 1.45);
                float cloudVal = saturate((raw - 0.30) / 0.42);

                if (_Stage8CloudBreakStrength > 0.01)
                {
                    float distB = length(i.posWS.xz - _Stage8CloudBreakCenterXZ.xy);
                    float edgeNoise = (Fbm4C(p * 1.8 + float2(9.2, -3.4)) - 0.5) * 0.70;
                    float breakR = max(_Stage8CloudBreakCenterXZ.z, 125.0);
                    float radial = smoothstep(breakR * 1.15, breakR * 0.25, distB + edgeNoise * breakR * 0.65);
                    float gapRays = smoothstep(0.25, 0.78, Fbm4C(p * 2.9 - float2(4.1, 6.7)));
                    cloudVal -= _Stage8CloudBreakStrength * radial * lerp(0.32, 0.92, gapRays);
                }
                else if (cov < 0.35)
                {
                    // Keep the central hero oasis valley sun-drenched in Noon; cumulus clouds dapple the outer desert dunes
                    float distOasisSun = length(i.posWS.xz - float2(302.0, -122.0));
                    float noonClear = smoothstep(260.0, 120.0, distOasisSun);
                    cloudVal -= noonClear * 0.65;
                }

                float thresh = 1.0 - clamp(cov, 0.0, 0.98);
                clip(cloudVal - thresh);
                return 0;
            }
            ENDHLSL
        }
    }
}
