Shader "Stage8F/Road"
{
    Properties
    {
        _BaseColor ("Weathered Concrete Track", Color) = (0.33, 0.32, 0.31, 1)
        _CurbColor ("Weathered Curb Concrete", Color) = (0.40, 0.38, 0.36, 1)
        _DriftSandColor ("Windblown Red Soil Drift", Color) = (0.71, 0.44, 0.27, 1)
        _IsCurb ("Is Curb", Float) = 0.0

        _RoadSoilMask ("Road Soil Mask (Baked 8SSEDT)", 2D) = "black" {}
        _RoadSoilRect ("Road Soil Rect MinXZ MaxXZ", Vector) = (-75, -95, 85, 470)
        _SandNormalTex ("Sand Normal", 2D) = "bump" {}
        _SandRoughAoTex ("Sand Rough AO", 2D) = "white" {}
        _SandPatinaTex ("Sand Patina", 2D) = "white" {}
        _SandMicroNormalTex ("Sand Micro Normal", 2D) = "bump" {}
        _SandMicroHrTex ("Sand Micro HR", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }

        HLSLINCLUDE
        #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseColor;
            float4 _CurbColor;
            float4 _DriftSandColor;
            float _IsCurb;
            float4 _RoadSoilRect;
        CBUFFER_END

        TEXTURE2D(_RoadSoilMask);       SAMPLER(sampler_RoadSoilMask);
        TEXTURE2D(_SandNormalTex);      SAMPLER(sampler_SandNormalTex);
        TEXTURE2D(_SandRoughAoTex);     SAMPLER(sampler_SandRoughAoTex);
        TEXTURE2D(_SandPatinaTex);      SAMPLER(sampler_SandPatinaTex);
        TEXTURE2D(_SandMicroNormalTex); SAMPLER(sampler_SandMicroNormalTex);
        TEXTURE2D(_SandMicroHrTex);     SAMPLER(sampler_SandMicroHrTex);

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 color : COLOR;
            float2 uv0 : TEXCOORD0;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 posWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float2 uv0 : TEXCOORD2;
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
            o.posWS = TransformObjectToWorld(input.positionOS.xyz);
            o.normalWS = TransformObjectToWorldNormal(input.normalOS);
            o.positionCS = TransformWorldToHClip(o.posWS);
            o.uv0 = input.uv0;
            o.color0 = input.color;
            return o;
        }

        half4 Frag(Varyings input) : SV_Target
        {
            UNITY_SETUP_INSTANCE_ID(input);
            Stage8ApplyPlanarClip(input.posWS);

            float3 posWS = input.posWS;
            float3 wn = normalize(input.normalWS);
            float3 viewVec = GetCameraPositionWS() - posWS;
            float viewDist = length(viewVec);
            float3 viewDir = viewVec / max(viewDist, 1e-4);
            float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
            float4 shadowCoord = TransformWorldToShadowCoord(posWS);
            float closeDetail = 1.0 - smoothstep(6.0, 22.0, viewDist);

            // Sample baked 1024x1024 8SSEDT road soil mask (R=dEdge/4.5, GB=toSand*0.5+0.5, A=outerCurbMask)
            float2 maskUV = (posWS.xz - _RoadSoilRect.xy) / max(_RoadSoilRect.zw - _RoadSoilRect.xy, 1.0);
            float inMask = step(0.0, maskUV.x) * step(maskUV.x, 1.0) * step(0.0, maskUV.y) * step(maskUV.y, 1.0);
            float4 rsm = inMask > 0.5 ? SAMPLE_TEXTURE2D(_RoadSoilMask, sampler_RoadSoilMask, saturate(maskUV)) : float4(0.35, 0.5, 0.5, _IsCurb);

            float isOuterCurb = _IsCurb * smoothstep(0.42, 0.76, rsm.a);
            float interiorFlatten = _IsCurb * (1.0 - smoothstep(0.42, 0.76, rsm.a));
            wn = normalize(lerp(wn, float3(0.0, 1.0, 0.0), interiorFlatten * 0.92));

            // 1. 5-tap Rain Occlusion + Sky Hemisphere AO + Partial-Lane Water Film & Sand Drifts (Godot v13r1301 parity)
            float rainOcc, skyAO;
            Stage8SampleRainOccAndSkyAO(posWS, rainOcc, skyAO);
            float3 rIn = SafeNormalize(_Stage8RainDirWorld);
            float faceToRain = smoothstep(-0.08, 0.42, dot(wn, -rIn));

            float2 patWarp = float2(Stage8ValueNoise(posWS.xz * 0.14), Stage8ValueNoise(posWS.xz * 0.14 + 3.7)) - 0.5;
            float3 pat = SAMPLE_TEXTURE2D(_SandPatinaTex, sampler_SandPatinaTex, posWS.xz * 0.08 + patWarp * 0.10).rgb / 0.90;
            float3 raoTex = SAMPLE_TEXTURE2D(_SandRoughAoTex, sampler_SandRoughAoTex, posWS.xz * 0.08).rgb;
            float closeFade = 1.0 - smoothstep(42.0, 102.0, viewDist);
            float3 nMacro = UnpackNormal(SAMPLE_TEXTURE2D(_SandNormalTex, sampler_SandNormalTex, posWS.xz * 0.14));
            float3 nMicro = UnpackNormal(SAMPLE_TEXTURE2D(_SandMicroNormalTex, sampler_SandMicroNormalTex, posWS.xz * 0.55));
            float3 closeHr = SAMPLE_TEXTURE2D(_SandMicroHrTex, sampler_SandMicroHrTex, posWS.xz * 0.30).rgb;
            float closeR = lerp(0.92, 1.08, closeHr.r);
            float closeAO = lerp(0.84, 1.04, closeHr.g * closeFade + (1.0 - closeFade));

            float canopyCreep = smoothstep(0.30, 0.78, raoTex.b) * 0.25 * (1.0 - rainOcc);
            float localWet = saturate(max(rainOcc * faceToRain, canopyCreep) * _Stage8Wetness);
            float fade = 1.0 - smoothstep(140.0, 320.0, viewDist);

            // Sleek localized partial-lane water film (~16-22% road area ONLY, dark mirror sheet)
            float filmN = Stage8ValueNoise(posWS.xz * float2(0.18, 0.12) + float2(1.7, -3.4)) * 0.62
                        + Stage8ValueNoise(posWS.xz * float2(0.42, 0.26) - float2(4.2, 2.1)) * 0.38;
            float filmMask = smoothstep(0.54, 0.74, filmN * 0.85 + (1.0 - raoTex.b) * 0.15)
                           * smoothstep(0.95, 0.992, wn.y)
                           * smoothstep(0.30, 0.72, rainOcc)
                           * (1.0 - isOuterCurb * 0.88)
                           * _Stage8PuddleLevel;
            float rimZone = max(4.0 * filmMask * (1.0 - filmMask), 4.0 * localWet * (1.0 - localWet)) * (1.0 - smoothstep(45.0, 115.0, viewDist));

            // Directional windblown desert sand tongues & wispy edge drifts (~65% bare concrete curb/shoulder)
            float dEdge = rsm.r * 4.5;
            float2 toSand = normalize(rsm.gb * 2.0 - 1.0 + float2(1e-4, 0.0));
            float2 windDir = normalize(float2(0.84, -0.54)); // Unity Z-flipped from Godot (0.84, 0.54)
            float2 windPerp = float2(-windDir.y, windDir.x);
            float windward = clamp(dot(toSand, windDir), -1.0, 1.0);

            float2 warpXZ = posWS.xz + float2(
                Stage8ValueNoise(posWS.xz * 0.11 + float2(1.3, 4.7)) - 0.5,
                Stage8ValueNoise(posWS.xz * 0.11 + float2(-5.2, 2.1)) - 0.5) * 5.2;
            float wAlong = dot(warpXZ, windDir);
            float wAcross = dot(warpXZ, windPerp);
            float gustLo = Stage8ValueNoise(float2(wAcross * 0.068, wAlong * 0.036) + float2(2.4, -1.8));
            float gustMd = Stage8ValueNoise(float2(wAcross * 0.16,  wAlong * 0.085) - float2(4.7,  3.2));
            float streakFine = Stage8ValueNoise(float2(wAcross * 0.72, wAlong * 0.20) + float2(6.1, -2.9));
            float mudGrit = Stage8ValueNoise(posWS.xz * 3.1) * 0.58 + Stage8ValueNoise(posWS.xz * 7.8) * 0.42;

            float driftRaw = gustLo * 0.64 + gustMd * 0.36 + windward * 0.13;
            float driftTongue = smoothstep(0.46, 0.84, driftRaw);
            float reachM = lerp(0.16, 2.85, driftTongue * driftTongue) * lerp(0.70, 1.34, streakFine);
            float lipKiss = (1.0 - smoothstep(0.04, 0.56 * lerp(0.22, 1.35, gustMd), dEdge)) * smoothstep(0.34, 0.78, gustMd * 0.65 + streakFine * 0.35);
            float driftFill = (1.0 - smoothstep(reachM * 0.22, max(reachM, 0.08), dEdge)) * smoothstep(0.05, 0.40, driftTongue);
            float dustVeil = (1.0 - smoothstep(reachM * 0.52, max(reachM * 1.48, 0.15), dEdge)) * driftTongue * smoothstep(0.28, 0.80, streakFine) * 0.42;
            float rawDirt = max(max(driftFill * lerp(0.68, 1.0, mudGrit), dustVeil), lipKiss * 0.85);
            float curbCatch = lerp(0.88, 1.08, isOuterCurb);
            float dirtCov = saturate(rawDirt * curbCatch * (1.0 - filmMask * 0.90)) * lerp(0.55, 1.0, _Stage8OptSeamBevel);
            if (_IsCurb > 0.5) dirtCov *= lerp(0.15, 1.0, smoothstep(0.42, 0.76, rsm.a));

            float3 baseConcrete = lerp(_BaseColor.rgb, _CurbColor.rgb, isOuterCurb) * lerp(0.92, 1.05, raoTex.g) * lerp(float3(1,1,1), pat, 0.55) * closeAO;
            float3 wetConcrete = lerp(float3(0.115, 0.120, 0.128), float3(0.155, 0.158, 0.165), isOuterCurb) * lerp(0.88, 1.08, raoTex.g) * closeAO;
            float3 albedo = lerp(baseConcrete, wetConcrete, localWet * 0.90);
            albedo = lerp(albedo, albedo * 0.56, filmMask * 0.92);
            albedo = lerp(albedo, albedo * 0.84, rimZone * 0.28 * localWet);

            float3 dryDustCol = float3(0.60, 0.165, 0.046) * lerp(float3(1,1,1), pat, 0.45) * lerp(0.88, 1.12, mudGrit);
            float3 wetMudCol = float3(0.145, 0.042, 0.015) * lerp(float3(1,1,1), pat, 0.35) * lerp(0.84, 1.16, mudGrit);
            albedo = lerp(albedo, lerp(dryDustCol, wetMudCol, localWet), dirtCov * lerp(0.92, 0.96, localWet));
            albedo *= lerp(1.0, skyAO, saturate(_Stage8Wetness * 0.78 + 0.12));

            float gritSuppress = (1.0 - max(localWet * 0.25, filmMask * 0.94)) * (1.0 - interiorFlatten * 0.92);
            float3 litNormal = Stage8PerturbNormalWS(wn, (nMacro.xy * 0.24 + nMicro.xy * 0.38 * _Stage8OptMicroOptics) * fade * gritSuppress);

            // Dynamic film ripples & close rain beads (< 9.5m) / curb vertical sliding drips
            float2 rpGrad = 0.0;
            if (filmMask > 0.10 && rainOcc > 0.25 && _Stage8RainIntensity > 0.02 && viewDist < 50.0)
            {
                float2 pRp = posWS.xz * 2.8;
                int2 ipR = (int2)floor(pRp);
                float2 fpR = frac(pRp);
                [unroll]
                for (int j = -1; j <= 1; j++)
                    [unroll]
                    for (int i = -1; i <= 1; i++)
                    {
                        int2 nbR = ipR + int2(i, j);
                        float2 rrnd = Stage8Hash22(nbR, 613u);
                        float lifeR = frac(_Stage8RippleTime * (1.0 + 0.4 * rrnd.x) + rrnd.y);
                        float2 dvR = fpR - ((float2)int2(i, j) + 0.2 + 0.6 * rrnd);
                        float dsR = length(dvR);
                        float bdR = dsR - lifeR * 0.85;
                        float evR = exp(-bdR * bdR * 68.0) * (1.0 - lifeR) * smoothstep(0.0, 0.07, lifeR);
                        rpGrad += (dvR / max(dsR, 1e-3)) * sin(bdR * 36.0) * evR * 0.08 * filmMask * _Stage8RainIntensity * rainOcc;
                    }
            }
            float3 filmWn = SafeNormalize(float3(-rpGrad.x, 1.0, -rpGrad.y));
            litNormal = SafeNormalize(lerp(litNormal, filmWn, filmMask * 0.94));

            float dryRough = lerp(lerp(closeR * 0.84, closeR * 0.82, isOuterCurb), 0.92, dirtCov);
            float dampR = lerp(0.42, 0.52, isOuterCurb) * lerp(0.92, 1.06, closeR);
            dampR = lerp(dampR, 0.48, dirtCov);
            float wetRough = lerp(dampR, 0.042, filmMask);
            float roughness = lerp(dryRough, wetRough, localWet);
            float clearCoat = saturate(localWet * 0.22 + filmMask * 0.96) * skyAO;

            if (viewDist < 18.0 && localWet > 0.05 && filmMask < 0.35)
            {
                float cleanWet = localWet * rainOcc * (1.0 - filmMask * 0.92) * (1.0 - dirtCov * 0.82);
                float beadDensity = isOuterCurb > 0.5 ? 0.88 : (viewDist < 9.5 ? 0.24 : 0.0);
                if (beadDensity > 0.01 && cleanWet > 0.02)
                {
                    float beadMask;
                    float3 beadN;
                    float beadCoat;
                    Stage8EvalRainBeads(posWS, litNormal, cleanWet, _Stage8RainFlowTime, beadDensity, beadMask, beadN, beadCoat);
                    litNormal = SafeNormalize(lerp(litNormal, beadN, beadMask));
                    clearCoat = max(clearCoat, beadCoat * 0.90);
                    roughness = lerp(roughness, 0.025, beadMask);
                }
            }

            Light sun = GetMainLight();
            half3 glintEm = Stage8EvalQuartzMicroGlints(
                posWS, litNormal, viewDir, sun.direction, sun.color,
                closeDetail * (1.0 - filmMask) * (1.0 - dirtCov * 0.75) * skyAO * (1.0 - _IsCurb),
                localWet, _Stage8WeatherMode);

            float ao = clamp(closeAO * lerp(1.0, skyAO, 0.35), 0.25, 1.0);
            return half4(Stage8EvaluateLitPBR(
                posWS, litNormal, viewDir, shadowCoord, screenUV,
                (half3)clamp(albedo, 0.008, 0.92), 0.0h, (half)clamp(roughness, 0.025, 0.96), (half)ao,
                (half)(clearCoat * _Stage8OptMicroOptics), 0.95h, glintEm, 0.0h), 1.0h);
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
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLEARCOAT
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
            struct V { float4 c : SV_POSITION; };
            V SV(A i) { V o; UNITY_SETUP_INSTANCE_ID(i); float3 w = TransformObjectToWorld(i.p.xyz); float3 nw = TransformObjectToWorldNormal(i.n); o.c = TransformWorldToHClip(ApplyShadowBias(w, nw, _LightDirection));
            #if UNITY_REVERSED_Z
            o.c.z = min(o.c.z, UNITY_NEAR_CLIP_VALUE);
            #else
            o.c.z = max(o.c.z, UNITY_NEAR_CLIP_VALUE);
            #endif
            return o; }
            half4 SF(V i) : SV_Target { return 0; }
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
            struct V { float4 c : SV_POSITION; };
            V DV(A i) { V o; UNITY_SETUP_INSTANCE_ID(i); o.c = TransformObjectToHClip(i.p.xyz); return o; }
            half4 DF(V i) : SV_Target { return 0; }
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
            struct V { float4 c : SV_POSITION; float3 n : TEXCOORD0; };
            V DNV(A i) { V o; UNITY_SETUP_INSTANCE_ID(i); o.c = TransformObjectToHClip(i.p.xyz); o.n = TransformObjectToWorldNormal(i.n); return o; }
            half4 DNF(V i) : SV_Target { return half4(NormalizeNormalPerPixel(i.n), 0); }
            ENDHLSL
        }
    }
}
