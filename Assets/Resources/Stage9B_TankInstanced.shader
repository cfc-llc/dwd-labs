Shader "Stage9B/TankInstanced"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (0.31, 0.34, 0.22, 1)
        _Metallic ("Metallic", Range(0, 1)) = 0.20
        _Roughness ("Roughness", Range(0.05, 1)) = 0.62
        _IsHeadlight ("Is Headlight Lens", Float) = 0.0
        _IsTracks ("Is Tracks Part", Float) = 0.0
        _EmissiveStrength ("Headlight Emissive", Range(0, 20)) = 1.2
        _PaintMode ("Paint Mode (0=Hardware, 1=CamoArmor)", Float) = 0.0
        _IgnoreVertexColor ("Ignore Vertex Color Tint", Float) = 1.0
        _TeamColor ("Default Team Color", Color) = (0.20, 0.42, 0.78, 1)
        _TeamColorAlpha ("Team Color Alpha", Range(0, 1)) = 0.75
        _CamoScale ("Camo Pattern Scale", Float) = 1.0
        _DustStrength ("Ground Dust Strength", Range(0, 1)) = 1.0
        _EdgeWearStrength ("Edge Wear Strength", Range(0, 1)) = 1.0
        _SandPatinaTex ("Sand Patina", 2D) = "white" {}
        _InstTeamColor ("Inst Team Color", Vector) = (0.20, 0.42, 0.78, 0)
        _InstParams ("Inst Params", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }

        HLSLINCLUDE
        #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseColor;
            float _Metallic;
            float _Roughness;
            float _IsHeadlight;
            float _IsTracks;
            float _EmissiveStrength;
            float _PaintMode;
            float _IgnoreVertexColor;
            float4 _TeamColor;
            float _TeamColorAlpha;
            float _CamoScale;
            float _DustStrength;
            float _EdgeWearStrength;
        CBUFFER_END

        UNITY_INSTANCING_BUFFER_START(Props)
            UNITY_DEFINE_INSTANCED_PROP(float4, _InstTeamColor) // rgb = team color, a = palette index (0..5)
            UNITY_DEFINE_INSTANCED_PROP(float4, _InstParams)    // x = camoSeed, y = burnAmount, z = burnSeed, w = trackScroll
        UNITY_INSTANCING_BUFFER_END(Props)

        float3 Tank9BHash33(int3 p)
        {
            uint ux = (uint)(p.x + 8192);
            uint uy = (uint)(p.y + 8192);
            uint uz = (uint)(p.z + 8192);
            uint h1 = Stage8HashU(ux * 374761393u + uy * 668265263u + uz * 2147483647u + 19u);
            uint h2 = Stage8HashU(h1 ^ 0x9e3779b9u);
            uint h3 = Stage8HashU(h2 ^ 0x85ebca6bu);
            return float3((float)(h1 & 0x00ffffffu), (float)(h2 & 0x00ffffffu), (float)(h3 & 0x00ffffffu)) / 16777215.0;
        }

        float3 EvalCamoPalette(float3 posOS, float viewDist, float camoSeed, float paletteIdx)
        {
            float3 shift = float3(frac(camoSeed * 0.173) * 23.0, frac(camoSeed * 0.317) * 19.0, frac(camoSeed * 0.591) * 29.0);
            int pMode = (int)(paletteIdx + 0.5);

            // Digital palettes (1=Digital Grey, 3=Arid Rust Digital, 4=Urban Slate Digital)
            if (pMode == 1 || pMode == 3 || pMode == 4)
            {
                float3 p = posOS + shift;
                int3 pMid = (int3)floor(p * float3(6.2, 6.2, 4.6));
                float3 hMid = Tank9BHash33(pMid);
                int3 pMacro = (int3)floor((p + (hMid - 0.5) * 0.28) * 2.15);
                float hm = Tank9BHash33(pMacro).x;

                float3 col;
                if (pMode == 1)
                {
                    if (hm < 0.40) col = float3(0.26, 0.27, 0.26);
                    else if (hm < 0.70) col = float3(0.095, 0.110, 0.095);
                    else if (hm < 0.88) col = float3(0.46, 0.45, 0.42);
                    else col = float3(0.22, 0.16, 0.12);
                }
                else if (pMode == 3)
                {
                    if (hm < 0.40) col = float3(0.48, 0.28, 0.18);
                    else if (hm < 0.70) col = float3(0.64, 0.46, 0.30);
                    else if (hm < 0.88) col = float3(0.24, 0.18, 0.15);
                    else col = float3(0.36, 0.32, 0.28);
                }
                else
                {
                    if (hm < 0.40) col = float3(0.20, 0.23, 0.27);
                    else if (hm < 0.70) col = float3(0.11, 0.13, 0.16);
                    else if (hm < 0.88) col = float3(0.38, 0.41, 0.45);
                    else col = float3(0.54, 0.56, 0.58);
                }

                float fineFade = 1.0 - smoothstep(45.0, 75.0, viewDist);
                if (fineFade > 0.01)
                {
                    int3 pFine = (int3)floor(p * float3(10.0, 10.0, 7.2));
                    float hf = Tank9BHash33(pFine).y;
                    if (hf > 0.86)
                    {
                        float3 microCol = (hf > 0.93) ? float3(0.46, 0.45, 0.42) : float3(0.10, 0.11, 0.10);
                        col = lerp(col, microCol, fineFade);
                    }
                }
                return col;
            }

            // Voronoi / Splinter organic palettes (0=Desert Sand, 2=Woodland Splinter, 5=Olive Tiger)
            float scale = (pMode == 5) ? 2.25 : 1.65;
            float3 q = (posOS + shift) * scale;
            if (pMode == 5) q.x *= 0.45; // Tiger stretch
            int3 ip = (int3)floor(q);
            float3 fp = frac(q);
            float bestD2 = 100.0;
            float bestH = 0.5;
            [unroll]
            for (int dz = -1; dz <= 1; dz++)
            {
                [unroll]
                for (int dy = -1; dy <= 1; dy++)
                {
                    [unroll]
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int3 cell = ip + int3(dx, dy, dz);
                        float3 r3 = Tank9BHash33(cell);
                        float3 feat = float3(dx, dy, dz) + 0.5 + (r3 - 0.5) * 0.85;
                        float3 d = feat - fp;
                        float d2 = dot(d, d);
                        if (d2 < bestD2)
                        {
                            bestD2 = d2;
                            bestH = Tank9BHash33(cell + int3(37, 91, 13)).x;
                        }
                    }
                }
            }
            if (pMode == 2)
            {
                if (bestH < 0.36) return float3(0.18, 0.26, 0.14);
                if (bestH < 0.72) return float3(0.32, 0.38, 0.22);
                return float3(0.12, 0.16, 0.11);
            }
            if (pMode == 5)
            {
                if (bestH < 0.34) return float3(0.28, 0.31, 0.20);
                if (bestH < 0.70) return float3(0.46, 0.44, 0.28);
                return float3(0.15, 0.15, 0.12);
            }
            if (bestH < 0.36) return float3(0.36, 0.25, 0.14);
            if (bestH < 0.72) return float3(0.58, 0.44, 0.26);
            return float3(0.21, 0.20, 0.13);
        }

        TEXTURE2D(_SandPatinaTex); SAMPLER(sampler_SandPatinaTex);

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 color : COLOR;
            float2 uv0 : TEXCOORD0;
            float4 uv1 : TEXCOORD1;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 posWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float3 posOS : TEXCOORD2;
            float4 color0 : COLOR;
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
        };

        Varyings Vert(Attributes input)
        {
            Varyings o;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, o);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
            o.posOS = input.positionOS.xyz;
            o.posWS = TransformObjectToWorld(input.positionOS.xyz);
            o.normalWS = TransformObjectToWorldNormal(input.normalOS);
            o.positionCS = TransformWorldToHClip(o.posWS);
            o.color0 = input.color;
            return o;
        }

        half4 Frag(Varyings input) : SV_Target
        {
            UNITY_SETUP_INSTANCE_ID(input);
            Stage8ApplyPlanarClip(input.posWS);

            float4 instTeam = UNITY_ACCESS_INSTANCED_PROP(Props, _InstTeamColor);
            float4 instParams = UNITY_ACCESS_INSTANCED_PROP(Props, _InstParams);
            float camoSeed = instParams.x;
            float burnAmount = instParams.y;
            float burnSeed = instParams.z;
            float trackScroll = instParams.w;

            float3 posWS = input.posWS;
            float3 wn = normalize(input.normalWS);
            float3 viewVec = GetCameraPositionWS() - posWS;
            float viewDist = length(viewVec);
            float3 viewDir = viewVec / max(viewDist, 1e-4);
            float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
            float4 shadowCoord = TransformWorldToShadowCoord(posWS);

            if (_IsHeadlight > 0.5)
            {
                float onMask = _EmissiveStrength * saturate(1.0 - burnAmount * 1.4);
                bool litOn = onMask > 0.05;
                half3 lensAlb = litOn ? half3(0.92h, 0.90h, 0.82h) : half3(0.11h, 0.12h, 0.13h);
                half lensMet = litOn ? 0.10h : 0.26h;
                half lensRough = litOn ? 0.12h : 0.08h;
                float3 emCol = litOn ? (float3(1.0, 0.92, 0.72) * onMask) : float3(0.0, 0.0, 0.0);
                return half4(Stage8EvaluateLitPBR(
                    posWS, wn, viewDir, shadowCoord, screenUV,
                    lensAlb, lensMet, lensRough, 1.0h, 0.5h, 0.95h, (half3)emCol, 1.0h), 1.0h);
            }

            float4 pat = SAMPLE_TEXTURE2D(_SandPatinaTex, sampler_SandPatinaTex, posWS.xz * 0.45);
            float patS = clamp(dot(pat.rgb, float3(0.35, 0.45, 0.20)) * 1.35, 0.25, 1.15);
            float edgeWear = saturate(length(fwidth(wn)) * 0.35) * _EdgeWearStrength;
            float isTeam = (_PaintMode > 0.5) ? step(0.5, input.color0.g) : 0.0;

            float3 alb;
            if (_PaintMode > 0.5)
            {
                float3 teamRgb = (dot(instTeam.rgb, float3(1, 1, 1)) > 0.001) ? instTeam.rgb : _TeamColor.rgb;
                float3 camoPos = input.posOS * _CamoScale;
                float3 camoCol = EvalCamoPalette(camoPos, viewDist, camoSeed, instTeam.a);
                float3 tcCol = teamRgb * lerp(0.92, 1.06, Stage8Fbm3(input.posOS.xz * 2.2 + input.posOS.y * 1.4));
                float3 camoSrgb = pow(max(camoCol, 1e-5), 1.0 / 2.2);
                float3 tcSrgb = pow(max(tcCol, 1e-5), 1.0 / 2.2);
                float3 mixed = pow(max(lerp(camoSrgb, tcSrgb, saturate(isTeam * _TeamColorAlpha)), 0.0), 2.2);
                alb = mixed * lerp(0.95, 1.05, Stage8Fbm3(input.posOS.xz * 1.35 + input.posOS.y));
            }
            else
            {
                float3 vcTint = (_IgnoreVertexColor > 0.5) ? float3(1.0, 1.0, 1.0) : lerp(float3(1, 1, 1), saturate(input.color0.rgb * 1.04), 0.32);
                alb = _BaseColor.rgb * lerp(0.92, 1.06, Stage8Fbm3(posWS.xz * 1.35 + posWS.y)) * vcTint;
                if (_IsTracks > 0.5)
                {
                    float tread = frac((input.posOS.z + trackScroll) * 2.4);
                    float lug = smoothstep(0.35, 0.65, abs(tread - 0.5) * 2.0);
                    alb *= lerp(0.76, 1.12, lug);
                }
            }
            alb = lerp(alb, float3(0.32, 0.33, 0.30), edgeWear * 0.35 * (1.0 - _Metallic));

            float hAbove = (_Stage8HasTerrainHeight > 0.5) ? max(0.0, posWS.y - Stage8SampleGroundHeight(posWS)) : max(0.0, input.posOS.y);
            float aboveLake = (_Stage8HasTerrainHeight > 0.5)
                ? (smoothstep(_Stage8WaterLevelY + 0.07, _Stage8WaterLevelY + 0.50, Stage8SampleGroundHeight(posWS))
                    * smoothstep(_Stage8WaterLevelY + 0.03, _Stage8WaterLevelY + 0.35, posWS.y))
                : 1.0;

            float3 dPos = input.posOS;
            float nLo = Stage8ValueNoise(dPos.xz * 1.15 + float2(dPos.y * 0.95, 1.7));
            float nMd = Stage8ValueNoise(dPos.xy * 2.75 - float2(dPos.z * 2.15 + 3.1, 4.9));
            float nHi = Stage8ValueNoise(dPos.zy * 6.80 + float2(dPos.x * 5.10, -2.3));
            float nFine = Stage8ValueNoise(dPos.xz * 13.5 + float2(dPos.y * 12.2, -4.3));
            float nClump = Stage8Fbm3(dPos.xz * 1.85 + float2(dPos.y * 1.45 - 2.1, 3.7));

            float localReach = 1.55 * lerp(0.32, 1.72, nLo * 0.55 + nClump * 0.45);
            float dustT = saturate(hAbove / max(localReach, 0.12));
            float heightCurve = pow(1.0 - dustT, 1.75);
            float patchRaw = nClump * 0.38 + nMd * 0.30 + nHi * 0.20 + nFine * 0.12;
            float concVar = lerp(0.04, 1.28, smoothstep(0.24, 0.80, patchRaw));
            float baseContact = smoothstep(0.28, 0.0, dustT) * lerp(0.22, 0.72, nMd * 0.55 + nFine * 0.45);
            float contactBand = smoothstep(0.26, 0.0, hAbove);
            float upCatch = lerp(lerp(0.35, 0.90, contactBand), 1.18, smoothstep(-0.20, 0.65, wn.y));

            float tankDustMask = saturate(heightCurve * max(concVar, baseContact) * upCatch * aboveLake * 0.72)
                * lerp(1.0, 0.42, isTeam) * _DustStrength;
            float3 dryDustCol = lerp(float3(0.32, 0.135, 0.058), float3(0.56, 0.175, 0.052), smoothstep(0.15, 0.65, tankDustMask));
            float3 wetMudCol = float3(0.125, 0.042, 0.016);
            float3 tankDustCol = lerp(dryDustCol, wetMudCol, saturate(_Stage8Wetness));
            float tankDustRough = lerp(0.92, 0.44, saturate(_Stage8Wetness));

            float metallic = saturate(_Metallic + edgeWear * 0.22 * _Stage8OptSeamBevel * (1.0 - tankDustMask));
            float rough = clamp(_Roughness + (patS - 0.65) * 0.12 - edgeWear * 0.08, 0.22, 0.94);

            float3 litN = wn;
            float clearCoat = 0.0;
            if (_Stage8Wetness > 0.01)
            {
                float wetEff = _Stage8Wetness * 0.85;
                alb = lerp(alb, alb * lerp(0.76, 0.88, _Metallic), wetEff * 0.72);
                rough = lerp(rough, min(rough, 0.34), wetEff * 0.55);
                clearCoat = wetEff * 0.28 * (1.0 - tankDustMask * 0.78);
            }

            alb = lerp(alb, tankDustCol, tankDustMask);
            rough = lerp(rough, tankDustRough, tankDustMask);
            metallic *= (1.0 - tankDustMask * 0.85);
            clearCoat *= (1.0 - tankDustMask * 0.78);

            float burnSpecScale = 1.0;
            if (burnAmount > 0.01)
            {
                float sootMask = smoothstep(0.05, 0.55, burnAmount);
                float charMask = smoothstep(0.45, 0.88, burnAmount);
                alb *= lerp(1.0, 0.26, sootMask);
                alb = lerp(alb, float3(0.018, 0.016, 0.015), charMask);
                metallic *= (1.0 - charMask);
                rough = lerp(rough, 0.96, sootMask * 0.9);
                burnSpecScale = lerp(1.0, 0.08, charMask);
                clearCoat *= (1.0 - sootMask);
            }

            half contactAo = (half)lerp(0.56, 1.0, smoothstep(0.0, 0.36, hAbove));
            half bounceW = saturate((half)(-wn.y * 0.72 + 0.22)) * (half)smoothstep(1.30, 0.04, hAbove)
                * (half)(1.0 - saturate(_Stage8Wetness) * 0.65) * (half)(1.0 - saturate(_Stage8MesopicFactor) * 0.85);
            half3 sandBounce = (half3)alb * half3(0.11h, 0.052h, 0.020h) * bounceW;

            return half4(Stage8EvaluateLitPBR(
                posWS, litN, viewDir, shadowCoord, screenUV,
                (half3)alb, (half)metallic, (half)rough, contactAo,
                (half)(clearCoat * _Stage8OptMicroOptics), 0.94h, sandBounce, 0.0h, (half)burnSpecScale), 1.0h);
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
            #pragma vertex SV
            #pragma fragment SF
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            struct A { float4 p : POSITION; float3 n : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 c : SV_POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            V SV(A i) { V o; UNITY_SETUP_INSTANCE_ID(i); UNITY_TRANSFER_INSTANCE_ID(i, o); float3 w = TransformObjectToWorld(i.p.xyz); float3 nw = TransformObjectToWorldNormal(i.n); o.c = TransformWorldToHClip(ApplyShadowBias(w, nw, _LightDirection));
            #if UNITY_REVERSED_Z
            o.c.z = min(o.c.z, UNITY_NEAR_CLIP_VALUE);
            #else
            o.c.z = max(o.c.z, UNITY_NEAR_CLIP_VALUE);
            #endif
            return o; }
            half4 SF(V i) : SV_Target { UNITY_SETUP_INSTANCE_ID(i); return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            Cull Back ZWrite On ColorMask R
            HLSLPROGRAM
            #pragma vertex DV
            #pragma fragment DF
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct A { float4 p : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 c : SV_POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            V DV(A i) { V o; UNITY_SETUP_INSTANCE_ID(i); UNITY_TRANSFER_INSTANCE_ID(i, o); o.c = TransformObjectToHClip(i.p.xyz); return o; }
            half4 DF(V i) : SV_Target { UNITY_SETUP_INSTANCE_ID(i); return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormals" }
            Cull Back ZWrite On
            HLSLPROGRAM
            #pragma vertex DNV
            #pragma fragment DNF
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct A { float4 p : POSITION; float3 n : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 c : SV_POSITION; float3 n : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            V DNV(A i) { V o; UNITY_SETUP_INSTANCE_ID(i); UNITY_TRANSFER_INSTANCE_ID(i, o); o.c = TransformObjectToHClip(i.p.xyz); o.n = TransformObjectToWorldNormal(i.n); return o; }
            half4 DNF(V i) : SV_Target { UNITY_SETUP_INSTANCE_ID(i); return half4(NormalizeNormalPerPixel(i.n), 0); }
            ENDHLSL
        }
    }
}
