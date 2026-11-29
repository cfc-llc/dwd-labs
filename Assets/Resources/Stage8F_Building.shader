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
            float4 uv0 : TEXCOORD0; // x = windowMask(0/1), y = windowLitSeed(0..1), z = localHeightM, w = metallicMask(0..1)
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
            float winSeed = input.meta.y;
            float localH = max(input.meta.z, 0.0);
            float metalMask = saturate(input.meta.w);

            // Subtle architectural weathering & concrete variation
            float macroVar = BldNoise2(posWS.xz * 0.14 + posWS.y * 0.09);
            float microVar = BldNoise2(posWS.xz * 0.65 + posWS.y * 0.55);
            float3 col = input.color0.rgb * lerp(0.91, 1.07, macroVar * 0.65 + microVar * 0.35);

            // Desert wind-blown dust near ground (irregular height gradient matching tanks & soldiers)
            float dustNoise = BldNoise2(posWS.xz * 0.32 + float2(3.7, -2.1));
            float dustBand = (1.0 - smoothstep(0.3, 4.8 + dustNoise * 2.4, localH)) * (1.0 - winMask);
            float roofDust = smoothstep(0.65, 0.95, wn.y) * (0.14 + 0.16 * dustNoise);
            float dustAmt = saturate(dustBand * (0.42 + 0.24 * dustNoise) + roofDust);
            col = lerp(col, _DustColor.rgb * 0.92, dustAmt * (1.0 - _Stage8Wetness * 0.45));

            // Rain darkening & sheen on wet concrete/roofs
            float wet = saturate(_Stage8Wetness);
            col = lerp(col, col * 0.58, wet * (0.45 + 0.45 * smoothstep(0.3, 0.9, wn.y)));

            // Roughness & metallic
            float baseRough = lerp(0.84, 0.42, metalMask);
            baseRough = lerp(baseRough, 0.14, winMask);
            float finalRough = clamp(lerp(baseRough, baseRough * 0.52, wet), 0.08, 0.96);
            float finalMetal = lerp(metalMask * 0.72, 0.15, winMask);

            // Nighttime glowing windows (zero extra point lights!) + red aviation beacon (winSeed > 1.5)
            half3 em = 0.0h;
            if (winSeed > 1.5)
            {
                // Rooftop aviation warning beacon
                float pulse = 0.55 + 0.45 * sin(_Time.y * 3.4 + posWS.x * 0.3);
                em = half3(2.4h, 0.18h, 0.10h) * (half)(pulse * lerp(0.45, 1.45, _Stage8MesopicFactor));
            }
            else if (winMask > 0.5 && winSeed > 0.08)
            {
                float nightAmt = smoothstep(0.10, 0.65, _Stage8MesopicFactor);
                float3 warmGlow = float3(1.55, 1.05, 0.48);
                float3 coolGlow = float3(0.75, 1.15, 1.45);
                float3 winGlow = (winSeed < 0.68) ? warmGlow : coolGlow;
                float intensity = lerp(0.65, 1.35, frac(winSeed * 7.31));
                em = (half3)(winGlow * (intensity * nightAmt * (0.85 + 0.15 * microVar)));
                // Subtle daytime interior tint on lit windows
                col = lerp(col, col * 1.15 + winGlow * 0.04, 1.0 - nightAmt);
            }

            float ao = lerp(0.76, 1.0, smoothstep(0.0, 2.2, localH));
            half3 lit = Stage8EvaluateLitPBR(
                posWS, wn, viewDir, shadowCoord, screenUV,
                (half3)clamp(col, 0.01, 0.95), (half)finalMetal, (half)finalRough, (half)ao,
                0.0h, 0.85h, em, 0.0h, (half)lerp(0.28, 0.95, winMask));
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
