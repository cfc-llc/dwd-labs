Shader "Stage14/StructureLowPoly"
{
    Properties
    {
        _DustColor ("Desert Dust Color", Color) = (0.58, 0.36, 0.24, 1)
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
            float4 color : COLOR; // rgb = linear albedo, a = baked crevice/contact AO (0.20..1.0)
            // uv0: x = matCode (0=concrete, 1=bolted steel, 2=corrugated, 3=louver, 4=window, 5=cyber sign,
            //                   6=steampunk brick, 7=riveted copper/brass, 8=slate roof, 9=vintage bronze sign, 10=ashlar stone)
            //      y = emCode  (0=off, 0.1..1.0=lit window seed, 2=red beacon, 3=sign atlas, 4=direct neon tube, 5=warm lantern)
            //      z = localHeightM, w = metallicMask
            float4 uv0 : TEXCOORD0;
            float2 uv1 : TEXCOORD1; // signUV
            float2 uv2 : TEXCOORD2; // x = scorch [0..1], y = styleFlag (0=Cyberpunk, 1=Steampunk)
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
            float2 damageMeta : TEXCOORD4;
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
            o.damageMeta = input.uv2;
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
            float rawScorch = saturate(input.damageMeta.x);
            float styleFlag = step(0.5, input.damageMeta.y);

            float macroVar = BldNoise2(posWS.xz * 0.17 + posWS.y * 0.13);
            float microVar = BldNoise2(posWS.xz * 0.95 + posWS.y * 0.78);
            float scorchNoise = BldNoise2(posWS.xz * 2.1 + posWS.y * 1.9);
            float scorch = saturate(rawScorch * lerp(0.55, 1.35, scorchNoise));

            float3 col = input.color0.rgb * lerp(0.84, 1.12, macroVar * 0.65 + microVar * 0.35);

            float isConcrete    = step(matCode, 0.5);
            float isSteel       = step(0.5, matCode) * step(matCode, 1.5);
            float isCorrugated  = step(1.5, matCode) * step(matCode, 2.5);
            float isLouver      = step(2.5, matCode) * step(matCode, 3.5);
            float isWin         = step(3.5, matCode) * step(matCode, 4.5);
            float isCyberSign   = step(4.5, matCode) * step(matCode, 5.5);
            float isBrick       = step(5.5, matCode) * step(matCode, 6.5);
            float isCopperBrass = step(6.5, matCode) * step(matCode, 7.5);
            float isSlateRoof   = step(7.5, matCode) * step(matCode, 8.5);
            float isVintageSign = step(8.5, matCode) * step(matCode, 9.5);
            float isStone       = step(9.5, matCode);

            float isVertWall = 1.0 - smoothstep(0.65, 0.88, abs(wn.y));
            float baseRough = lerp(0.82, 0.34, metalMask);
            float nightAmt = smoothstep(0.08, 0.60, _Stage8MesopicFactor);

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

            // 1: Bolted steel / cast iron armor plates
            if (isSteel > 0.5)
            {
                float seamY = abs(frac(localH * 0.50) - 0.5);
                float seamH = abs(frac((posWS.x - posWS.z) * 0.45) - 0.5);
                float plateEdge = (1.0 - smoothstep(0.46, 0.495, seamY)) * (1.0 - smoothstep(0.46, 0.495, seamH));
                float rustPatch = smoothstep(0.62, 0.88, macroVar) * (1.0 - smoothstep(1.0, 6.0, localH));
                col *= lerp(0.70, 1.04, plateEdge);
                col = lerp(col, float3(0.20, 0.10, 0.06), rustPatch * 0.35);
            }

            // 2: Corrugated sheet metal
            if (isCorrugated > 0.5)
            {
                float coord = (abs(wn.y) > 0.5) ? (posWS.x + posWS.z * 0.4) : (posWS.x + posWS.z + localH * 0.12);
                float rib = sin(coord * 24.0);
                col *= lerp(0.78, 1.12, rib * 0.5 + 0.5);
                wn = SafeNormalize(wn + float3(rib * 0.22, 0.0, rib * 0.22));
                baseRough = 0.44;
            }

            // 3: Mechanical louver vent grille
            if (isLouver > 0.5)
            {
                float slat = smoothstep(0.28, 0.46, frac(localH * 5.4));
                col *= lerp(0.20, 1.08, slat);
                wn = SafeNormalize(wn + float3(0.0, (slat - 0.5) * 0.35, 0.0));
                baseRough = 0.38;
            }

            // 6: Steampunk running-bond weathered red brick with mortar grooves & upper soot
            if (isBrick > 0.5)
            {
                float horizCoord = (abs(wn.x) > abs(wn.z)) ? posWS.z : posWS.x;
                float vCell = posWS.y * 3.4;
                float row = floor(vCell);
                float uCell = horizCoord * 1.55 + (fmod(abs(row), 2.0) * 0.5);
                float colIdx = floor(uCell);
                float2 fBrick = frac(float2(uCell, vCell));
                float mortarX = smoothstep(0.0, 0.08, fBrick.x) * smoothstep(0.0, 0.08, 1.0 - fBrick.x);
                float mortarY = smoothstep(0.0, 0.12, fBrick.y) * smoothstep(0.0, 0.12, 1.0 - fBrick.y);
                float brickMask = mortarX * mortarY;
                float brickRand = Stage8RockH3(int2((int)colIdx, (int)row), 73u).x;
                float3 brickVar = lerp(float3(0.78, 0.66, 0.58), float3(1.16, 1.02, 0.86), brickRand);
                float3 mortarCol = col * float3(0.42, 0.38, 0.34);
                col = lerp(mortarCol, col * brickVar, brickMask);
                float sootStreak = smoothstep(0.50, 0.90, BldNoise2(float2(horizCoord * 1.2, localH * 0.18)));
                col *= 1.0 - sootStreak * 0.22;
                wn = SafeNormalize(wn + float3(0.0, (fBrick.y - 0.5) * 0.12 * (1.0 - brickMask), 0.0));
                baseRough = lerp(0.92, 0.78, brickMask);
            }

            // 7: Steampunk riveted copper / brass boiler plate with patina streaks
            if (isCopperBrass > 0.5)
            {
                float py = frac(localH * 0.55);
                float px = frac((posWS.x + posWS.z) * 0.65);
                float seamY = abs(py - 0.5);
                float seamX = abs(px - 0.5);
                float plateEdge = (1.0 - smoothstep(0.465, 0.495, seamY)) * (1.0 - smoothstep(0.465, 0.495, seamX));
                float rivetLine = step(0.40, seamY) * step(seamY, 0.46) * smoothstep(0.32, 0.48, sin(px * 37.7));
                float patina = smoothstep(0.58, 0.86, macroVar) * (1.0 - metalMask * 0.3);
                col *= lerp(0.62, 1.06, plateEdge);
                col += float3(0.10, 0.08, 0.04) * rivetLine;
                col = lerp(col, float3(0.16, 0.30, 0.24), patina * 0.28);
                baseRough = lerp(0.32, 0.46, patina);
            }

            // 8: Steampunk pitched slate roof tiles
            if (isSlateRoof > 0.5)
            {
                float rowV = posWS.y * 2.8 + (posWS.x + posWS.z) * 0.4;
                float rowIdx = floor(rowV);
                float colV = (posWS.x - posWS.z) * 2.1 + fmod(abs(rowIdx), 2.0) * 0.5;
                float colIdx = floor(colV);
                float edgeY = smoothstep(0.0, 0.14, frac(rowV));
                float edgeX = smoothstep(0.0, 0.07, frac(colV));
                float tileRand = Stage8RockH3(int2((int)colIdx, (int)rowIdx), 91u).x;
                col *= lerp(0.78, 1.18, tileRand) * lerp(0.48, 1.04, edgeY * edgeX);
                wn = SafeNormalize(wn + float3(0.0, (1.0 - edgeY) * 0.18, 0.0));
                baseRough = 0.58;
            }

            // 10: Ashlar stonework masonry
            if (isStone > 0.5)
            {
                float horizC = (abs(wn.x) > abs(wn.z)) ? posWS.z : posWS.x;
                float vRow = posWS.y * 1.45;
                float rIdx = floor(vRow);
                float uCol = horizC * 0.85 + fmod(abs(rIdx), 2.0) * 0.5;
                float cIdx = floor(uCol);
                float2 fs = frac(float2(uCol, vRow));
                float groove = smoothstep(0.0, 0.07, fs.x) * smoothstep(0.0, 0.07, 1.0 - fs.x)
                             * smoothstep(0.0, 0.09, fs.y) * smoothstep(0.0, 0.09, 1.0 - fs.y);
                float stRand = Stage8RockH3(int2((int)cIdx, (int)rIdx), 113u).x;
                col *= lerp(0.54, 1.0, groove) * lerp(0.82, 1.12, stRand);
                float damp = 1.0 - smoothstep(0.3, 2.2, localH);
                col *= lerp(1.0, 0.72, damp);
                baseRough = 0.86;
            }

            // 5: Cyberpunk Neon Sign Atlas Panels (CJK/EN real glowing typography)
            if (isCyberSign > 0.5)
            {
                half4 sTex = SAMPLE_TEXTURE2D(_SignAtlas, sampler_SignAtlas, input.signUV);
                float lum = max(sTex.r, max(sTex.g, sTex.b));
                float emMask = smoothstep(0.16, 0.44, lum);
                float signHash = Stage8RockH3((int2)floor(posWS.xz * 0.55), 17u).x;
                float flicker = (signHash > 0.84) ? (0.72 + 0.28 * sin(_Time.y * 19.0 + signHash * 40.0)) : 1.0;
                float scan = 0.92 + 0.08 * sin(localH * 14.0 - _Time.y * 2.5);
                float signGain = lerp(1.55, 2.95, nightAmt) * (1.0 - scorch * 0.88);

                half3 signBase = lerp(sTex.rgb * (half)0.10, half3(0.04h, 0.04h, 0.04h), (half)scorch);
                half3 signEm = sTex.rgb * (half)(emMask * signGain * flicker * scan);
                half3 litSign = Stage8EvaluateLitPBR(
                    posWS, wn, viewDir, shadowCoord, screenUV,
                    signBase, 0.45h, (half)lerp(0.36, 0.92, scorch), (half)vertexAO,
                    0.0h, 0.85h, signEm, 0.0h, 0.6h);
                return half4(litSign, 1.0h);
            }

            // 9: Steampunk Vintage Riveted Bronze/Iron Sign (uses _SignAtlas glyphs, warm amber/sepia recolor!)
            if (isVintageSign > 0.5)
            {
                half4 sTex = SAMPLE_TEXTURE2D(_SignAtlas, sampler_SignAtlas, input.signUV);
                float lum = max(sTex.r, max(sTex.g, sTex.b));
                float textMask = smoothstep(0.18, 0.46, lum);
                float3 ironBack = float3(0.11, 0.08, 0.06) * lerp(0.75, 1.15, microVar);
                float3 brassText = float3(0.92, 0.66, 0.30);
                float3 vCol = lerp(ironBack, brassText, textMask);
                vCol = lerp(vCol, float3(0.04, 0.035, 0.03), scorch * 0.88);
                float backGlow = lerp(0.55, 1.48, nightAmt) * (1.0 - scorch * 0.88);
                half3 vEm = (half3)(float3(1.10, 0.68, 0.24) * (textMask * backGlow));
                half3 litV = Stage8EvaluateLitPBR(
                    posWS, wn, viewDir, shadowCoord, screenUV,
                    (half3)vCol, (half)(0.45 * (1.0 - scorch)), (half)lerp(0.52, 0.92, scorch), (half)vertexAO,
                    0.0h, 0.85h, vEm, 0.0h, 0.55h);
                return half4(litV, 1.0h);
            }

            // Blast Scorch Charring (matte soot around artillery craters)
            if (scorch > 0.01)
            {
                col = lerp(col, float3(0.035, 0.032, 0.030), scorch * 0.88);
                baseRough = lerp(baseRough, 0.94, scorch);
                metalMask *= (1.0 - scorch * 0.85);
            }

            // Desert wind-blown dust near ground
            float dustNoise = BldNoise2(posWS.xz * 0.32 + float2(3.7, -2.1));
            float noDustMask = (1.0 - isWin) * (1.0 - isCyberSign) * (1.0 - isVintageSign) * (1.0 - step(1.5, emCode));
            float dustBand = (1.0 - smoothstep(0.15, 2.8 + dustNoise * 1.6, localH)) * noDustMask;
            float roofDust = smoothstep(0.72, 0.96, wn.y) * (0.06 + 0.10 * dustNoise) * noDustMask;
            float dustAmt = saturate(dustBand * (0.30 + 0.16 * dustNoise) + roofDust) * (1.0 - scorch * 0.65);
            col = lerp(col, _DustColor.rgb * 0.62, dustAmt * (1.0 - _Stage8Wetness * 0.45));

            // Wet metal sheen when raining
            float wet = saturate(_Stage8Wetness);
            col = lerp(col, col * 0.58, wet * (0.45 + 0.45 * smoothstep(0.25, 0.9, wn.y)));

            baseRough = lerp(baseRough, 0.10, isWin * (1.0 - scorch));
            float finalRough = clamp(lerp(baseRough, baseRough * 0.45, wet), 0.06, 0.95);
            float finalMetal = lerp(metalMask * 0.82, 0.25, isWin) * (1.0 - scorch * 0.85);

            half3 em = 0.0h;

            if (emCode > 4.5)
            {
                // 5.0: Steampunk warm amber street/bridge lantern
                float glowGain = lerp(1.05, 2.20, nightAmt) * (1.0 - scorch * 0.85);
                em = (half3)(float3(1.15, 0.72, 0.26) * glowGain);
                col = float3(0.85, 0.55, 0.22);
            }
            else if (emCode > 3.5)
            {
                // 4.0: Direct-color neon tube strips using vertex albedo
                float neonGain = lerp(1.25, 2.55, nightAmt) * (1.0 - scorch * 0.88);
                float scan = 0.90 + 0.10 * sin(localH * 4.5 - _Time.y * 2.2);
                em = (half3)(input.color0.rgb * (neonGain * scan));
                col = input.color0.rgb * 0.28;
            }
            else if (emCode > 1.5 && emCode < 2.5)
            {
                // 2.0: Red aviation warning beacon pulse
                float pulse = 0.35 + 0.65 * sin(_Time.y * 4.0 + posWS.x * 0.3);
                em = half3(2.8h, 0.14h, 0.10h) * (half)(pulse * lerp(1.0, 2.4, nightAmt) * (1.0 - scorch * 0.85));
                col *= 0.25;
            }
            else if (isWin > 0.5)
            {
                if (styleFlag > 0.5)
                {
                    // Steampunk multi-pane muntin grid glazing + warm incandescent interior glow
                    float uPane = (abs(wn.x) > abs(wn.z)) ? posWS.z : posWS.x;
                    float mX = smoothstep(0.06, 0.14, abs(frac(uPane * 2.2) - 0.5));
                    float mY = smoothstep(0.07, 0.15, abs(frac(posWS.y * 2.4) - 0.5));
                    float muntin = mX * mY;
                    col *= lerp(0.16, 0.72, muntin);
                    if (emCode > 0.08 && scorch < 0.45)
                    {
                        float3 amberGlow = lerp(float3(1.65, 0.88, 0.28), float3(1.95, 1.18, 0.45), frac(emCode * 7.3));
                        float intensity = lerp(0.75, 1.35, frac(emCode * 11.7));
                        em = (half3)(amberGlow * (intensity * muntin * lerp(0.32, 1.25, nightAmt) * (1.0 - scorch * 0.85)));
                    }
                }
                else
                {
                    // Cyberpunk industrial armored window glazing with venetian blinds
                    float blind = lerp(0.55, 1.0, smoothstep(0.25, 0.55, frac(localH * 3.8 + emCode * 7.0)));
                    col *= 0.55 * lerp(0.75, 1.05, blind);
                    if (emCode > 0.08 && scorch < 0.45)
                    {
                        float3 sodiumWarm = float3(1.55, 0.92, 0.36);
                        float3 fluorCool  = float3(0.42, 1.15, 1.35);
                        float3 neonRose   = float3(1.35, 0.38, 0.82);
                        float3 winGlow = (emCode < 0.55) ? sodiumWarm : ((emCode < 0.86) ? fluorCool : neonRose);
                        float intensity = lerp(0.65, 1.25, frac(emCode * 9.17));
                        em = (half3)(winGlow * (intensity * blind * lerp(0.20, 1.22, nightAmt) * (1.0 - scorch * 0.85)));
                    }
                }
            }

            float ao = vertexAO * lerp(0.54, 1.0, smoothstep(0.0, 2.2, localH));
            half3 lit = Stage8EvaluateLitPBR(
                posWS, wn, viewDir, shadowCoord, screenUV,
                (half3)clamp(col, 0.01, 0.95), (half)finalMetal, (half)finalRough, (half)ao,
                0.0h, 0.85h, em, 0.0h, (half)lerp(0.35, 1.0, max(isWin, finalMetal)));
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
