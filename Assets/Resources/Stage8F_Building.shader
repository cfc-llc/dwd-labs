Shader "Stage8F/Building"
{
    Properties
    {
        _DustColor ("Desert Dust Color", Color) = (0.64, 0.36, 0.22, 1)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }

        HLSLINCLUDE
        #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _DustColor;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 color : COLOR;
            // x = windowMask(0/1), y = emissiveCode (0=off, 0.1..1.0=window lit, 2=red beacon, 3=cyan neon, 4=magenta neon, 5=amber neon, 6=green/teal neon), z = localHeightM, w = metallicMask
            float4 uv0 : TEXCOORD0;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 posWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float4 color0 : COLOR;
            float4 meta : TEXCOORD2;
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
        };

        Varyings Vert(Attributes input)
        {
            Varyings o;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, o);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
            o.posWS = TransformObjectToWorld(input.positionOS.xyz);
            o.normalWS = TransformObjectToWorldNormal(input.normalOS);
            o.positionCS = TransformWorldToHClip(o.posWS);
            o.color0 = input.color;
            o.meta = input.uv0;
            return o;
        }

        float BldNoise2(float2 p)
        {
            float2 i = floor(p);
            float2 f = frac(p);
            float2 u = f * f * (3.0 - 2.0 * f);
            int2 ip = (int2)i;
            float a = Stage8RockH3(ip, 41u).x;
            float b = Stage8RockH3(ip + int2(1, 0), 41u).x;
            float c = Stage8RockH3(ip + int2(0, 1), 41u).x;
            float d = Stage8RockH3(ip + int2(1, 1), 41u).x;
            return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
        }

        half4 Frag(Varyings input) : SV_Target
        {
            UNITY_SETUP_INSTANCE_ID(input);
            Stage8ApplyPlanarClip(input.posWS);

            float3 posWS = input.posWS;
            float3 wn = SafeNormalize(input.normalWS);
            float3 viewDir = SafeNormalize(GetCameraPositionWS() - posWS);
            float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
            float4 shadowCoord = TransformWorldToShadowCoord(posWS);

            float winMask = saturate(input.meta.x);
            float emCode = input.meta.y;
            float localH = max(input.meta.z, 0.0);
            float metalMask = saturate(input.meta.w);

            // Architectural concrete/panel weathering + crisp precast panel seam lines
            float macroVar = BldNoise2(posWS.xz * 0.16 + posWS.y * 0.11);
            float microVar = BldNoise2(posWS.xz * 0.85 + posWS.y * 0.70);
            float3 col = input.color0.rgb * lerp(0.88, 1.09, macroVar * 0.65 + microVar * 0.35);

            // Subtle architectural panel grid seams on vertical walls (not on glass/neon)
            float isWall = (1.0 - winMask) * (1.0 - step(1.5, emCode)) * (1.0 - smoothstep(0.6, 0.85, abs(wn.y)));
            if (isWall > 0.1)
            {
                float seamY = abs(frac(localH * 0.3125) - 0.5);
                float seamH = abs(frac((posWS.x + posWS.z) * 0.35) - 0.5);
                float groove = (1.0 - smoothstep(0.45, 0.495, seamY)) * (1.0 - smoothstep(0.46, 0.495, seamH));
                col *= lerp(0.84, 1.0, groove);
            }

            // Desert wind-blown dust near ground (harmonizes dark cyberpunk monoliths with Monument Valley sand)
            float dustNoise = BldNoise2(posWS.xz * 0.32 + float2(3.7, -2.1));
            float dustBand = (1.0 - smoothstep(0.2, 4.2 + dustNoise * 2.0, localH)) * (1.0 - winMask) * (1.0 - step(1.5, emCode));
            float roofDust = smoothstep(0.70, 0.95, wn.y) * (0.10 + 0.12 * dustNoise) * (1.0 - step(1.5, emCode));
            float dustAmt = saturate(dustBand * (0.36 + 0.20 * dustNoise) + roofDust);
            col = lerp(col, _DustColor.rgb * 0.72, dustAmt * (1.0 - _Stage8Wetness * 0.45));

            // Rain darkening & glossy cyberpunk wet-metal sheen
            float wet = saturate(_Stage8Wetness);
            col = lerp(col, col * 0.56, wet * (0.45 + 0.45 * smoothstep(0.25, 0.9, wn.y)));

            float baseRough = lerp(0.76, 0.30, metalMask);
            baseRough = lerp(baseRough, 0.10, winMask);
            float finalRough = clamp(lerp(baseRough, baseRough * 0.45, wet), 0.06, 0.94);
            float finalMetal = lerp(metalMask * 0.82, 0.22, winMask);

            // Cyberpunk multi-channel neon & window emission (zero extra point lights!)
            float nightAmt = smoothstep(0.08, 0.60, _Stage8MesopicFactor);
            half3 em = 0.0h;

            if (emCode > 1.5)
            {
                float neonGain = lerp(0.95, 2.35, nightAmt);
                if (emCode < 2.5)
                {
                    // Red aviation beacon / hazard pulse
                    float pulse = 0.45 + 0.55 * sin(_Time.y * 3.8 + posWS.x * 0.25);
                    em = half3(2.8h, 0.16h, 0.12h) * (half)(pulse * neonGain);
                }
                else if (emCode < 3.5)
                {
                    // Electric cyan neon strip / signboard
                    float scan = 0.88 + 0.12 * sin(localH * 4.5 - _Time.y * 2.2);
                    em = half3(0.08h, 1.85h, 2.55h) * (half)(scan * neonGain);
                }
                else if (emCode < 4.5)
                {
                    // Hot magenta / cyber pink neon
                    float scan = 0.88 + 0.12 * sin(localH * 3.8 + _Time.y * 1.9);
                    em = half3(2.45h, 0.18h, 1.35h) * (half)(scan * neonGain);
                }
                else if (emCode < 5.5)
                {
                    // Cyber amber / holographic gold
                    float scan = 0.90 + 0.10 * sin(localH * 5.0 - _Time.y * 2.6);
                    em = half3(2.55h, 1.25h, 0.14h) * (half)(scan * neonGain);
                }
                else
                {
                    // Acid teal / server rack status green
                    float blink = 0.82 + 0.18 * sin(_Time.y * 4.2 + posWS.y * 2.0 + posWS.z);
                    em = half3(0.14h, 2.25h, 1.15h) * (half)(blink * neonGain);
                }
                col *= 0.35; // keep neon core saturated
            }
            else if (winMask > 0.5 && emCode > 0.08)
            {
                float3 warmGlow = float3(1.85, 1.05, 0.38);
                float3 cyanGlow = float3(0.32, 1.45, 1.95);
                float3 pinkGlow = float3(1.65, 0.42, 0.95);
                float3 winGlow = (emCode < 0.50) ? warmGlow : ((emCode < 0.84) ? cyanGlow : pinkGlow);
                float intensity = lerp(0.70, 1.45, frac(emCode * 9.17));
                // Subtle interior glow even in daytime, strong cyberpunk glow at night
                em = (half3)(winGlow * (intensity * lerp(0.14, 1.25, nightAmt) * (0.85 + 0.15 * microVar)));
            }

            float ao = lerp(0.68, 1.0, smoothstep(0.0, 2.5, localH));
            half3 lit = Stage8EvaluateLitPBR(
                posWS, wn, viewDir, shadowCoord, screenUV,
                (half3)clamp(col, 0.01, 0.95), (half)finalMetal, (half)finalRough, (half)ao,
                0.0h, 0.85h, em, 0.0h, (half)lerp(0.35, 1.0, max(winMask, metalMask)));
            return half4(lit, 1.0h);
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Cull Back ZWrite On ZTest LEqual
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _STAGE8_PLANAR_CLIP
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull Back ZWrite On ColorMask 0
            HLSLPROGRAM
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_instancing
            float3 _LightDirection;
            struct A { float4 posOS : POSITION; float3 nOS : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 posCS : SV_POSITION; };
            V ShadowVert(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                float3 pWS = TransformObjectToWorld(i.posOS.xyz);
                float3 nWS = TransformObjectToWorldNormal(i.nOS);
                o.posCS = TransformWorldToHClip(ApplyShadowBias(pWS, nWS, _LightDirection));
                #if UNITY_REVERSED_Z
                o.posCS.z = min(o.posCS.z, UNITY_NEAR_CLIP_VALUE);
                #else
                o.posCS.z = max(o.posCS.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                return o;
            }
            half4 ShadowFrag(V i) : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            Cull Back ZWrite On ColorMask R
            HLSLPROGRAM
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing
            struct A { float4 posOS : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 posCS : SV_POSITION; };
            V DepthVert(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                o.posCS = TransformWorldToHClip(TransformObjectToWorld(i.posOS.xyz));
                return o;
            }
            half4 DepthFrag(V i) : SV_Target { return 0; }
            ENDHLSL
        }
    }
}
