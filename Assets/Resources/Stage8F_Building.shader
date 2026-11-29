Shader "Stage8F/Building"
{
    Properties
    {
        _DustColor ("Desert Dust Color", Color) = (0.64, 0.36, 0.22, 1)
        _SignAtlas ("Cyber Signage Atlas", 2D) = "black" {}
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }

        HLSLINCLUDE
        #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"

        TEXTURE2D(_SignAtlas);
        SAMPLER(sampler_SignAtlas);

        CBUFFER_START(UnityPerMaterial)
            float4 _DustColor;
            float4 _SignAtlas_ST;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 color : COLOR; // rgb = linear albedo, a = baked crevice/contact AO (0.25..1.0)
            // x = matCode (0=concrete, 1=bolted steel, 2=corrugated sheet metal, 3=vent louver grille, 4=window glass, 5=sign atlas)
            // y = emCode  (0=off, 0.1..1.0=lit window seed, 2=red beacon, 3=sign atlas emissive, 4=direct neon tube strip)
            // z = localHeightM, w = metallicMask
            float4 uv0 : TEXCOORD0;
            float2 uv1 : TEXCOORD1;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 posWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float4 color0 : COLOR;
            float4 meta : TEXCOORD2;
            float2 signUV : TEXCOORD3;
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
            o.signUV = input.uv1;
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

            float matCode = input.meta.x;
            float emCode = input.meta.y;
            float localH = max(input.meta.z, 0.0);
            float metalMask = saturate(input.meta.w);
            float vertexAO = saturate(input.color0.a);

            float macroVar = BldNoise2(posWS.xz * 0.17 + posWS.y * 0.13);
            float microVar = BldNoise2(posWS.xz * 0.95 + posWS.y * 0.78);
            float3 col = input.color0.rgb * lerp(0.84, 1.12, macroVar * 0.65 + microVar * 0.35);

            float isSign = step(4.5, matCode);
            float isWin = step(3.5, matCode) * (1.0 - isSign);
            float isLouver = step(2.5, matCode) * step(matCode, 3.5);
            float isCorrugated = step(1.5, matCode) * step(matCode, 2.5);
            float isSteel = step(0.5, matCode) * step(matCode, 1.5);
            float isConcrete = step(matCode, 0.5);

            float isVertWall = 1.0 - smoothstep(0.65, 0.88, abs(wn.y));
            float baseRough = lerp(0.82, 0.34, metalMask);

            // 0: Weathered brutalist concrete (precast seams + vertical acid-rain grime streaks)
            if (isConcrete > 0.5 && isVertWall > 0.15)
            {
                float seamY = abs(frac(localH * 0.3333) - 0.5);
                float seamH = abs(frac((posWS.x + posWS.z) * 0.38) - 0.5);
                float groove = (1.0 - smoothstep(0.46, 0.495, seamY)) * (1.0 - smoothstep(0.465, 0.495, seamH));
                float streak = BldNoise2(float2((posWS.x + posWS.z) * 1.45, localH * 0.14));
                float grime = smoothstep(0.42, 0.82, streak) * 0.28;
                col *= lerp(0.76, 1.0, groove) * (1.0 - grime);
            }

            // 1: Bolted steel armor plates (crisp seam lines + dark oil weathering near base)
            if (isSteel > 0.5)
            {
                float seamY = abs(frac(localH * 0.50) - 0.5);
                float seamH = abs(frac((posWS.x - posWS.z) * 0.45) - 0.5);
                float plateEdge = (1.0 - smoothstep(0.46, 0.495, seamY)) * (1.0 - smoothstep(0.46, 0.495, seamH));
                float rustPatch = smoothstep(0.62, 0.88, macroVar) * (1.0 - smoothstep(1.0, 6.0, localH));
                col *= lerp(0.70, 1.04, plateEdge);
                col = lerp(col, float3(0.20, 0.10, 0.06), rustPatch * 0.35);
            }

            // 2: Corrugated sheet metal (high-frequency ribs perturbing albedo & normal)
            if (isCorrugated > 0.5)
            {
                float coord = (abs(wn.y) > 0.5) ? (posWS.x + posWS.z * 0.4) : (posWS.x + posWS.z + localH * 0.12);
                float rib = sin(coord * 24.0);
                col *= lerp(0.78, 1.12, rib * 0.5 + 0.5);
                wn = SafeNormalize(wn + float3(rib * 0.22, 0.0, rib * 0.22));
                baseRough = 0.44;
            }

            // 3: Mechanical louver vent grille (horizontal shadow slats)
            if (isLouver > 0.5)
            {
                float slat = smoothstep(0.28, 0.46, frac(localH * 5.4));
                col *= lerp(0.20, 1.08, slat);
                wn = SafeNormalize(wn + float3(0.0, (slat - 0.5) * 0.35, 0.0));
                baseRough = 0.38;
            }

            // 5: Cyberpunk Neon Sign Atlas Panels (CJK/EN real glowing typography)
            if (isSign > 0.5)
            {
                half4 sTex = SAMPLE_TEXTURE2D(_SignAtlas, sampler_SignAtlas, input.signUV);
                float lum = max(sTex.r, max(sTex.g, sTex.b));
                float emMask = smoothstep(0.16, 0.44, lum);
                float signHash = Stage8RockH3((int2)floor(posWS.xz * 0.55), 17u).x;
                float flicker = (signHash > 0.84) ? (0.72 + 0.28 * sin(_Time.y * 19.0 + signHash * 40.0)) : 1.0;
                float scan = 0.92 + 0.08 * sin(localH * 14.0 - _Time.y * 2.5);
                float nightAmtS = smoothstep(0.08, 0.60, _Stage8MesopicFactor);
                float signGain = lerp(1.55, 2.95, nightAmtS);

                half3 signBase = sTex.rgb * (half)0.10;
                half3 signEm = sTex.rgb * (half)(emMask * signGain * flicker * scan);
                half3 litSign = Stage8EvaluateLitPBR(
                    posWS, wn, viewDir, shadowCoord, screenUV,
                    signBase, 0.45h, 0.36h, (half)vertexAO,
                    0.0h, 0.85h, signEm, 0.0h, 0.6h);
                return half4(litSign, 1.0h);
            }

            // Desert wind-blown dust near ground (harmonizes dark cyberpunk blocks with sand)
            float dustNoise = BldNoise2(posWS.xz * 0.32 + float2(3.7, -2.1));
            float noDustMask = (1.0 - isWin) * (1.0 - isSign) * (1.0 - step(1.5, emCode));
            float dustBand = (1.0 - smoothstep(0.15, 3.2 + dustNoise * 1.8, localH)) * noDustMask;
            float roofDust = smoothstep(0.72, 0.96, wn.y) * (0.08 + 0.12 * dustNoise) * noDustMask;
            float dustAmt = saturate(dustBand * (0.34 + 0.18 * dustNoise) + roofDust);
            col = lerp(col, _DustColor.rgb * 0.65, dustAmt * (1.0 - _Stage8Wetness * 0.45));

            // Wet metal sheen when raining
            float wet = saturate(_Stage8Wetness);
            col = lerp(col, col * 0.58, wet * (0.45 + 0.45 * smoothstep(0.25, 0.9, wn.y)));

            baseRough = lerp(baseRough, 0.09, isWin);
            float finalRough = clamp(lerp(baseRough, baseRough * 0.45, wet), 0.06, 0.94);
            float finalMetal = lerp(metalMask * 0.82, 0.25, isWin);

            float nightAmt = smoothstep(0.08, 0.60, _Stage8MesopicFactor);
            half3 em = 0.0h;

            if (emCode > 3.5)
            {
                // 4.0: Direct-color neon tube strips using vertex albedo
                float neonGain = lerp(1.20, 2.50, nightAmt);
                float scan = 0.90 + 0.10 * sin(localH * 4.5 - _Time.y * 2.2);
                em = (half3)(input.color0.rgb * (neonGain * scan));
                col = input.color0.rgb * 0.28;
            }
            else if (emCode > 1.5 && emCode < 2.5)
            {
                // 2.0: Red aviation warning beacon pulse
                float pulse = 0.35 + 0.65 * sin(_Time.y * 4.0 + posWS.x * 0.3);
                em = half3(2.8h, 0.14h, 0.10h) * (half)(pulse * lerp(1.0, 2.4, nightAmt));
                col *= 0.25;
            }
            else if (isWin > 0.5)
            {
                // Industrial armored window glazing with internal venetian blind texture
                float blind = lerp(0.55, 1.0, smoothstep(0.25, 0.55, frac(localH * 3.8 + emCode * 7.0)));
                col *= 0.55 * lerp(0.75, 1.05, blind);
                if (emCode > 0.08)
                {
                    float3 sodiumWarm = float3(1.55, 0.92, 0.36);
                    float3 fluorCool  = float3(0.42, 1.15, 1.35);
                    float3 neonRose   = float3(1.35, 0.38, 0.82);
                    float3 winGlow = (emCode < 0.55) ? sodiumWarm : ((emCode < 0.86) ? fluorCool : neonRose);
                    float intensity = lerp(0.65, 1.25, frac(emCode * 9.17));
                    em = (half3)(winGlow * (intensity * blind * lerp(0.10, 1.15, nightAmt)));
                }
            }

            float ao = vertexAO * lerp(0.56, 1.0, smoothstep(0.0, 2.2, localH));
            half3 lit = Stage8EvaluateLitPBR(
                posWS, wn, viewDir, shadowCoord, screenUV,
                (half3)clamp(col, 0.01, 0.95), (half)finalMetal, (half)finalRough, (half)ao,
                0.0h, 0.85h, em, 0.0h, (half)lerp(0.35, 1.0, max(isWin, metalMask)));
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
            #pragma multi_compile _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _SCREEN_SPACE_IRRADIANCE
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

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormals" }
            Cull Back ZWrite On
            HLSLPROGRAM
            #pragma vertex DepthNormalsVert
            #pragma fragment DepthNormalsFrag
            #pragma multi_compile _ _STAGE8_PLANAR_CLIP
            #pragma multi_compile_instancing
            struct DNAttr { float4 posOS : POSITION; float3 nOS : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct DNVary { float4 posCS : SV_POSITION; float3 posWS : TEXCOORD0; float3 nWS : TEXCOORD1; };
            DNVary DepthNormalsVert(DNAttr i)
            {
                DNVary o;
                UNITY_SETUP_INSTANCE_ID(i);
                o.posWS = TransformObjectToWorld(i.posOS.xyz);
                o.posCS = TransformWorldToHClip(o.posWS);
                o.nWS = TransformObjectToWorldNormal(i.nOS);
                return o;
            }
            half4 DepthNormalsFrag(DNVary i) : SV_Target
            {
                Stage8ApplyPlanarClip(i.posWS);
                return half4(NormalizeNormalPerPixel(i.nWS), 0);
            }
            ENDHLSL
        }
    }
}
