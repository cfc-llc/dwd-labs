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
            float aggNoise = Stage8Fbm3(posWS.xz * 0.45);
            float rf1, rf2;
            float2 rCell;
            Stage8Voronoi(posWS.xz * 0.65, 29u, rf1, rf2, rCell);
            float3 baseConcrete = lerp(_BaseColor.rgb, _CurbColor.rgb, isOuterCurb);
            baseConcrete *= lerp(0.92, 1.08, aggNoise) * lerp(0.94, 1.06, rCell.x);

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
            float dirtCov = saturate(rawDirt * curbCatch) * lerp(0.55, 1.0, _Stage8OptSeamBevel);
            if (_IsCurb > 0.5) dirtCov *= lerp(0.15, 1.0, smoothstep(0.42, 0.76, rsm.a)); // Suppress sand seams on interior T-junction curbs!

            float3 dryDustCol = _DriftSandColor.rgb * lerp(0.88, 1.12, mudGrit);
            float3 wetMudCol = _DriftSandColor.rgb * float3(0.40, 0.32, 0.27) * lerp(0.84, 1.16, mudGrit);
            float3 albedo = lerp(baseConcrete, dryDustCol, dirtCov * 0.86);

            float3 nMacro = UnpackNormal(SAMPLE_TEXTURE2D(_SandNormalTex, sampler_SandNormalTex, posWS.xz * 0.14));
            float3 nMicro = UnpackNormal(SAMPLE_TEXTURE2D(_SandMicroNormalTex, sampler_SandMicroNormalTex, posWS.xz * 0.55));
            float3 litNormal = Stage8PerturbNormalWS(wn, (nMacro.xy * 0.25 + nMicro.xy * 0.38 * _Stage8OptMicroOptics) * closeDetail);

            // 3-zone Rain separation: damp concrete vs dark wet muddy shoulders vs localized puddlesOnTrack sheets with ripples
            float shelter = Stage8SampleRainShelter(posWS);
            float exposed = 1.0 - shelter * 0.85;
            float puddleFbm = Stage8Fbm3(posWS.xz * 0.14 + float2(3.7, -2.9));
            float puddlesOnTrack = smoothstep(0.50, 0.78, puddleFbm) * (1.0 - isOuterCurb) * _Stage8Wetness * exposed;
            float wetFactor = saturate(_Stage8Wetness * exposed * (0.70 + 0.30 * aggNoise));
            albedo = lerp(albedo, lerp(baseConcrete * 0.44, wetMudCol, dirtCov * 0.88), wetFactor);
            albedo = lerp(albedo, albedo * 0.60, puddlesOnTrack * 0.90);

            float roughness = lerp(0.84, 0.92, dirtCov);
            roughness = lerp(roughness, 0.44, wetFactor * 0.82);
            roughness = lerp(roughness, 0.06, puddlesOnTrack * 0.92);

            float clearCoat = saturate(wetFactor * 0.22 + puddlesOnTrack * 0.96);
            if (puddlesOnTrack > 0.05)
            {
                // Subtle standing water ripples driven by _Stage8RippleTime (freezes on K stop)
                float2 pRp = posWS.xz * 2.8;
                int2 ipR = (int2)floor(pRp);
                float2 fpR = frac(pRp);
                float2 rpGrad = 0.0;
                [unroll]
                for (int j = -1; j <= 1; j++)
                    for (int i = -1; i <= 1; i++)
                    {
                        int2 nbR = ipR + int2(i, j);
                        float2 rrnd = Stage8Hash22(nbR, 613u);
                        float lifeR = frac(_Stage8RippleTime * (1.0 + 0.4 * rrnd.x) + rrnd.y);
                        float2 dvR = fpR - ((float2)int2(i, j) + 0.2 + 0.6 * rrnd);
                        float dsR = length(dvR);
                        float bdR = dsR - lifeR * 0.85;
                        float evR = exp(-bdR * bdR * 68.0) * (1.0 - lifeR) * smoothstep(0.0, 0.07, lifeR);
                        rpGrad += (dvR / max(dsR, 1e-3)) * sin(bdR * 36.0) * evR * 0.08;
                    }
                litNormal = normalize(lerp(litNormal, Stage8PerturbNormalWS(wn, rpGrad), puddlesOnTrack));
            }
            if (closeDetail > 0.05 && _Stage8Wetness > 0.05 && puddlesOnTrack < 0.35)
            {
                float beadDensity = isOuterCurb > 0.5 ? 0.82 : (viewDist < 14.0 ? 0.16 : 0.0);
                if (beadDensity > 0.01)
                {
                    float beadMask;
                    float3 beadN;
                    float beadCoat;
                    Stage8EvalRainBeads(posWS, litNormal, _Stage8Wetness * exposed * closeDetail, _Stage8RainFlowTime, beadDensity, beadMask, beadN, beadCoat);
                    litNormal = lerp(litNormal, beadN, beadMask * closeDetail);
                    clearCoat = max(clearCoat, beadCoat * 0.50 * closeDetail);
                    roughness = lerp(roughness, 0.14, beadMask * 0.85 * closeDetail);
                }
            }

            Light sun = GetMainLight();
            half3 glintEm = Stage8EvalQuartzMicroGlints(
                posWS, litNormal, viewDir, sun.direction, sun.color, closeDetail * (1.0 - puddlesOnTrack), wetFactor, _Stage8WeatherMode);

            return half4(Stage8EvaluateLitPBR(
                posWS, litNormal, viewDir, shadowCoord, screenUV,
                (half3)albedo, 0.0h, (half)roughness, 1.0h,
                (half)(clearCoat * _Stage8OptMicroOptics), 0.92h, glintEm, 0.0h), 1.0h);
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
