Shader "Stage8F/Rock"
{
    Properties
    {
        _BaseColor ("Base Rock Color", Color) = (0.58, 0.25, 0.14, 1)
        _CapColor ("Strata Cap Highlight Color", Color) = (0.72, 0.42, 0.25, 1)
        _CreviceColor ("Deep Crevice Color", Color) = (0.34, 0.13, 0.08, 1)
        _IsPebble ("Is Pebble", Float) = 0.0

        _SandstoneNormalTex ("Sandstone Normal", 2D) = "bump" {}
        _SandstoneRoughAoTex ("Sandstone Rough AO", 2D) = "white" {}
        _SandstonePatinaTex ("Sandstone Patina", 2D) = "white" {}
        _SandstoneMicroNormalTex ("Sandstone Micro Normal", 2D) = "bump" {}
        _SandstoneMicroHrTex ("Sandstone Micro HR", 2D) = "white" {}
        _WaterStainNormalTex ("Water Stain Normal", 2D) = "bump" {}
        _WaterStainMaskRoughTex ("Water Stain Mask Rough", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }

        HLSLINCLUDE
        #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseColor;
            float4 _CapColor;
            float4 _CreviceColor;
            float _IsPebble;
        CBUFFER_END

        TEXTURE2D(_SandstoneNormalTex);      SAMPLER(sampler_SandstoneNormalTex);
        TEXTURE2D(_SandstoneRoughAoTex);     SAMPLER(sampler_SandstoneRoughAoTex);
        TEXTURE2D(_SandstonePatinaTex);      SAMPLER(sampler_SandstonePatinaTex);
        TEXTURE2D(_SandstoneMicroNormalTex); SAMPLER(sampler_SandstoneMicroNormalTex);
        TEXTURE2D(_SandstoneMicroHrTex);     SAMPLER(sampler_SandstoneMicroHrTex);
        TEXTURE2D(_WaterStainNormalTex);     SAMPLER(sampler_WaterStainNormalTex);
        TEXTURE2D(_WaterStainMaskRoughTex);  SAMPLER(sampler_WaterStainMaskRoughTex);

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 color : COLOR;
            float4 uv1 : TEXCOORD1; // (edgeWear, creviceAO, heightNorm, rockSeed)
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 posWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float4 color0 : COLOR;
            float4 rockMeta : TEXCOORD2;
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
            o.rockMeta = input.uv1;
            return o;
        }

        half4 Frag(Varyings input) : SV_Target
        {
            UNITY_SETUP_INSTANCE_ID(input);
            Stage8ApplyPlanarClip(input.posWS);

            float3 posWS = input.posWS;
            float3 wn = normalize(input.normalWS);
            float3 viewVec = GetCameraPositionWS() - posWS;
            float distCam = length(viewVec);
            float3 viewDir = viewVec / max(distCam, 1e-4);
            float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
            float4 shadowCoord = TransformWorldToShadowCoord(posWS);

            float hNorm = saturate(input.rockMeta.z);
            float footProx = smoothstep(0.18, 0.0, hNorm) * smoothstep(-0.2, 0.7, wn.y) * (1.0 - _IsPebble);
            float upFlat = smoothstep(0.84, 0.96, wn.y);
            float wallMask = 1.0 - smoothstep(0.55, 0.90, abs(wn.y));

            float warpY = Stage8ValueNoise(posWS.xz * 0.055) * 1.4;
            float yS = posWS.y + warpY;
            float strata1 = sin(yS * 0.85) * 0.5 + 0.5;
            float strata2 = sin(yS * 2.40 + 1.3) * 0.5 + 0.5;
            float bandMix = (strata1 * 0.62 + strata2 * 0.38 - 0.5) * wallMask;
            float mineralMottle = Stage8ValueNoise(posWS.xz * 0.08 + float2(posWS.y * 0.05, 1.7)) - 0.5;

            float3 blendW = pow(abs(wn), 4.0);
            blendW /= max(blendW.x + blendW.y + blendW.z, 1e-4);

            float3 wpWarp = posWS + float3(warpY * 1.4, mineralMottle * 1.8, -warpY * 1.1);
            float3 dnMacro = 0.0, dnMeso, dnMicro = 0.0;
            float4 raoMeso, raoMicro, raoMacroUnused;
            float farW = smoothstep(35.0, 130.0, distCam);
            if (distCam > 35.0)
            {
                Stage8SampleTriplanarNormalAndData(
                    TEXTURE2D_ARGS(_SandstoneNormalTex, sampler_SandstoneNormalTex),
                    TEXTURE2D_ARGS(_SandstoneRoughAoTex, sampler_SandstoneRoughAoTex),
                    wpWarp, wn, 0.028, dnMacro, raoMacroUnused);
            }
            Stage8SampleTriplanarNormalAndData(
                TEXTURE2D_ARGS(_SandstoneNormalTex, sampler_SandstoneNormalTex),
                TEXTURE2D_ARGS(_SandstoneRoughAoTex, sampler_SandstoneRoughAoTex),
                wpWarp, wn, 0.074, dnMeso, raoMeso);

            float microDistFade = 1.0 - smoothstep(45.0, 115.0, distCam);
            raoMicro = raoMeso;
            if (distCam < 115.0)
            {
                Stage8SampleTriplanarNormalAndData(
                    TEXTURE2D_ARGS(_SandstoneNormalTex, sampler_SandstoneNormalTex),
                    TEXTURE2D_ARGS(_SandstoneRoughAoTex, sampler_SandstoneRoughAoTex),
                    wpWarp + float3(3.1, 1.7, 5.3), wn, 0.36, dnMicro, raoMicro);
            }

            float3 patX = SAMPLE_TEXTURE2D(_SandstonePatinaTex, sampler_SandstonePatinaTex, posWS.zy * 0.035).rgb;
            float3 patY = SAMPLE_TEXTURE2D(_SandstonePatinaTex, sampler_SandstonePatinaTex, posWS.xz * 0.035).rgb;
            float3 patZ = SAMPLE_TEXTURE2D(_SandstonePatinaTex, sampler_SandstonePatinaTex, posWS.xy * 0.035).rgb;
            float3 pat = (patX * blendW.x + patY * blendW.y + patZ * blendW.z) / 0.90;

            float3 pmX = SAMPLE_TEXTURE2D(_SandstonePatinaTex, sampler_SandstonePatinaTex, posWS.zy * 0.011).rgb;
            float3 pmY = SAMPLE_TEXTURE2D(_SandstonePatinaTex, sampler_SandstonePatinaTex, posWS.xz * 0.011).rgb;
            float3 pmZ = SAMPLE_TEXTURE2D(_SandstonePatinaTex, sampler_SandstonePatinaTex, posWS.xy * 0.011).rgb;
            float3 patMacro = (pmX * blendW.x + pmY * blendW.y + pmZ * blendW.z) / 0.90;
            float3 patMacroBoost = clamp(1.0 + (patMacro - 1.0) * 1.8, 0.78, 1.18);

            float texRough = lerp(raoMeso.r, raoMicro.r, 0.45 * microDistFade);
            float cavityAO = lerp(raoMeso.g, raoMicro.g, 0.40 * microDistFade);

            // Godot v13r1301 rich terracotta base (never washed out with pale CapColor override!)
            float3 col = _BaseColor.rgb;
            col *= 1.0 + bandMix * 0.14 + mineralMottle * 0.09;
            col *= lerp(float3(1.0, 1.0, 1.0), pat, 0.56);
            col *= lerp(float3(1.0, 1.0, 1.0), patMacroBoost, farW * 0.60);
            col *= lerp(0.76, 1.08, cavityAO);
            col *= 1.0 + (raoMicro.r - 0.83) * 0.22 * microDistFade;

            float3 dnClose = 0.0;
            float microMult = lerp(0.35, 1.0, _Stage8OptMicroOptics);
            if (distCam < 120.0 && _Stage8OptMicroOptics > 0.5)
            {
                float facetW = 1.0 - smoothstep(50.0, 116.0, distCam);
                float3 pcX = SAMPLE_TEXTURE2D(_SandstonePatinaTex, sampler_SandstonePatinaTex, posWS.zy * 0.26).rgb;
                float3 pcY = SAMPLE_TEXTURE2D(_SandstonePatinaTex, sampler_SandstonePatinaTex, posWS.xz * 0.26).rgb;
                float3 pcZ = SAMPLE_TEXTURE2D(_SandstonePatinaTex, sampler_SandstonePatinaTex, posWS.xy * 0.26).rgb;
                float3 patClose = (pcX * blendW.x + pcY * blendW.y + pcZ * blendW.z) / 0.90;
                col *= lerp(float3(1.0, 1.0, 1.0), patClose, 0.80 * facetW);

                float3 dnFacet;
                float4 raoFacet;
                Stage8SampleTriplanarNormalAndData(
                    TEXTURE2D_ARGS(_SandstoneMicroNormalTex, sampler_SandstoneMicroNormalTex),
                    TEXTURE2D_ARGS(_SandstoneMicroHrTex, sampler_SandstoneMicroHrTex),
                    posWS, wn, 0.26, dnFacet, raoFacet);
                dnClose = dnFacet * (0.68 * facetW);
                col *= lerp(1.0, lerp(0.86, 1.05, raoFacet.g), facetW * 0.80);
                texRough = lerp(texRough, raoFacet.r, facetW * 0.55);

                if (distCam < 38.0)
                {
                    float nearW = 1.0 - smoothstep(14.0, 38.0, distCam);
                    float3 dnC2;
                    float4 raoClose;
                    Stage8SampleTriplanarNormalAndData(
                        TEXTURE2D_ARGS(_SandstoneMicroNormalTex, sampler_SandstoneMicroNormalTex),
                        TEXTURE2D_ARGS(_SandstoneMicroHrTex, sampler_SandstoneMicroHrTex),
                        posWS, wn, 0.72, dnC2, raoClose);
                    dnClose += dnC2 * (0.46 * nearW);
                    col *= lerp(1.0, lerp(0.88, 1.04, raoClose.g), nearW * 0.55);
                    texRough = lerp(texRough, raoClose.r, nearW * 0.35);
                }
            }

            col = lerp(col, col * float3(1.08, 1.03, 0.94), smoothstep(0.65, 0.98, hNorm) * 0.32 + upFlat * 0.08);
            col = lerp(col, _CreviceColor.rgb * 0.85, saturate(input.rockMeta.y * _Stage8OptSeamBevel * 0.28));

            // Real Rain Hydrology, Windward Exposure & Cliff Runoff Rivulets
            float rainOcc, skyAO;
            Stage8SampleRainOccAndSkyAO(posWS, rainOcc, skyAO);
            float3 rIn = SafeNormalize(_Stage8RainDirWorld);
            float faceToRain = smoothstep(-0.02, 0.38, dot(wn, -rIn));

            float3 wallRight = float3(1.0, 0.0, 0.0);
            float rivStream = 0.0;
            float stainSeep = 0.0;
            float2 rivTn = 0.0;
            if (_Stage8Wetness > 0.01 && wallMask > 0.02 && distCam < 210.0)
            {
                wallRight = SafeNormalize(cross(float3(0.0, 1.0, 0.0), wn + float3(1e-4, 0.0, 1e-4)));
                float2 rivUV = float2(dot(posWS, wallRight) * 0.14, -posWS.y * 0.11 - _Stage8PuddleTime * 0.52);
                float rivFine = SAMPLE_TEXTURE2D(_WaterStainMaskRoughTex, sampler_WaterStainMaskRoughTex, rivUV).g;
                float rivMacro = SAMPLE_TEXTURE2D(_WaterStainMaskRoughTex, sampler_WaterStainMaskRoughTex, rivUV * 0.48 + float2(0.17, 0.0)).g;
                rivStream = max(rivFine, rivMacro * 0.88);
                stainSeep = SAMPLE_TEXTURE2D(_WaterStainMaskRoughTex, sampler_WaterStainMaskRoughTex, posWS.xz * 0.12 + float2(0.0, -posWS.y * 0.09)).r;
                rivTn = UnpackNormal(SAMPLE_TEXTURE2D(_WaterStainNormalTex, sampler_WaterStainNormalTex, rivUV)).xy;
            }

            float cliffRunoff = saturate(rivStream * 0.90 * lerp(0.16, 1.0, faceToRain) + smoothstep(0.50, 0.85, stainSeep) * 0.25 * (1.0 - step(0.0, -wn.y))) * wallMask * _Stage8Wetness;
            float localWet = saturate(max(rainOcc * faceToRain, cliffRunoff * 0.92) * _Stage8Wetness);
            float activeRiv = rivStream * smoothstep(0.10, 0.58, localWet) * wallMask * (1.0 - smoothstep(-0.2, 0.0, wn.y));

            // Base talus desert sand collar (LINEAR terracotta (0.55, 0.15, 0.046), matching terrain desert sand!)
            float3 sandDust = float3(0.55, 0.15, 0.046);
            float footDrift = saturate(footProx * 0.78 + (1.0 - smoothstep(-0.2, 2.6, posWS.y)) * 0.48) * (1.0 - upFlat * 0.65) * _Stage8OptSeamBevel * (1.0 - _IsPebble);
            col = lerp(col, sandDust, footDrift * 0.42);

            float basinDepth = saturate(input.color0.b);
            float upPitDir = smoothstep(0.88, 0.97, wn.y);
            float pitH = lerp(raoMeso.b, raoMicro.b, 0.72 * microDistFade);
            float normalMicroPuddle = smoothstep(0.36, 0.16, pitH) * upPitDir * localWet * smoothstep(0.30, 0.72, rainOcc) * (1.0 - smoothstep(36.0, 95.0, distCam));
            float anyPool = saturate(normalMicroPuddle * 0.82);
            float wetRim = smoothstep(0.22, 0.56, basinDepth) * _Stage8Wetness * smoothstep(0.75, 0.92, wn.y);

            float normalFarFade = 1.0 - smoothstep(680.0, 1200.0, distCam);
            float poolDamp = 1.0 - anyPool * 0.88;
            float3 rivDeltaW = (wallRight * rivTn.x + float3(0.0, 1.0, 0.0) * rivTn.y) * (0.42 * activeRiv);
            float3 deltaW = (dnMacro * (0.48 * farW) + dnMeso * 0.36 + dnMicro * (0.24 * microMult * microDistFade) + dnClose * 0.78) * (_Stage8MicroNormalStrength * normalFarFade * poolDamp) + rivDeltaW;
            deltaW -= wn * dot(deltaW, wn);
            float dLen = length(deltaW);
            deltaW *= (0.62 / max(0.62, dLen + 0.14));
            float3 litNormal = SafeNormalize(wn + deltaW);
            litNormal = SafeNormalize(lerp(litNormal, float3(0.0, 1.0, 0.0), anyPool * 0.90));

            float edgeBevel = saturate(length(fwidth(wn)) * 1.2) * (1.0 - localWet * 0.65) * _Stage8OptSeamBevel;
            col = lerp(col, col * float3(1.10, 1.07, 1.01), edgeBevel * 0.12);

            Light sun = GetMainLight();
            float3 lDir = SafeNormalize(sun.direction);
            float NdotV = max(dot(litNormal, viewDir), 0.0);
            float NdotL = max(dot(litNormal, lDir), 0.0);
            col += float3(0.14, 0.065, 0.028) * (pow(1.0 - NdotV, 2.5) * NdotL * 0.05 * _Stage8OptMicroOptics * (1.0 - _Stage8Wetness));

            // Natural downcast-desaturated wet sandstone across windward AND leeward walls (prevents red-glow cliffs in rain)
            float stormHumid = _Stage8Wetness * lerp(0.74, 0.94, smoothstep(-0.35, 0.45, wn.y));
            float rainDarken = max(localWet, stormHumid);
            float rluma = dot(col, float3(0.2126, 0.7152, 0.0722));
            float3 wetSandstone = float3(rluma, rluma, rluma) * float3(0.84, 0.85, 0.90);
            float3 wetCol = lerp(col, wetSandstone, 0.72) * 0.42;
            col = lerp(col, wetCol, rainDarken);
            col *= lerp(1.0, 0.76, wetRim);
            col = lerp(col, col * 0.64, activeRiv * 0.55);
            col = lerp(col, col * 0.72, anyPool * 0.48);

            // Close-range rock rain beads + cliff sliding drips
            float rockBeadCov = 0.0;
            float clearCoat = saturate(localWet * 0.06 + anyPool * 0.25);
            if (localWet > 0.04 && distCam < 28.0)
            {
                float beadFade = (1.0 - smoothstep(12.0, 28.0, distCam)) * localWet * rainOcc * (1.0 - anyPool * 0.88);
                float3 beadN;
                float beadCoat;
                Stage8EvalRainBeads(posWS, litNormal, beadFade, _Stage8RainFlowTime, 0.85, rockBeadCov, beadN, beadCoat);
                col *= lerp(1.0, 0.86, rockBeadCov);
                litNormal = SafeNormalize(lerp(litNormal, beadN, rockBeadCov));
                clearCoat = max(clearCoat, beadCoat * 0.55 * beadFade);
            }

            float closeGlint = (1.0 - smoothstep(10.0, 34.0, distCam)) * rainOcc;
            half3 glintEm = Stage8EvalQuartzMicroGlints(
                posWS, litNormal, viewDir, lDir, sun.color, closeGlint * (1.0 - rockBeadCov), localWet, _Stage8WeatherMode);

            float rockRough = clamp(texRough, 0.74, 0.96);
            float wetRockRough = lerp(0.40, 0.22, stainSeep);
            float roughness = lerp(rockRough, wetRockRough, localWet);
            roughness = lerp(roughness, 0.14, activeRiv * 0.82);
            roughness = lerp(roughness, 0.042, anyPool * 0.95);
            roughness = lerp(roughness, 0.06, rockBeadCov * 0.88);

            float downAO = lerp(0.58, 1.0, smoothstep(-0.45, 0.35, wn.y));
            float ao = lerp(0.78, 1.0, cavityAO) * (1.0 - saturate(input.rockMeta.y) * 0.28) * lerp(1.0, skyAO, 0.35) * downAO;
            half rockSpecScale = (half)lerp(0.20, 0.68, saturate(localWet * 0.45 + anyPool + rockBeadCov));
            return half4(Stage8EvaluateLitPBR(
                posWS, litNormal, viewDir, shadowCoord, screenUV,
                (half3)clamp(col, 0.008, 0.94), 0.0h, (half)roughness, (half)ao,
                (half)(clearCoat * _Stage8OptMicroOptics), 0.90h, glintEm, 0.0h, rockSpecScale), 1.0h);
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

        Pass
        {
            Name "Meta"
            Tags { "LightMode"="Meta" }
            Cull Off
            HLSLPROGRAM
            #pragma vertex MetaVert
            #pragma fragment MetaFrag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/MetaInput.hlsl"
            struct MetaAttr
            {
                float4 positionOS : POSITION;
                float2 uv1 : TEXCOORD1;
                float2 uv2 : TEXCOORD2;
            };
            struct MetaVary
            {
                float4 positionCS : SV_POSITION;
            };
            MetaVary MetaVert(MetaAttr input)
            {
                MetaVary o;
                o.positionCS = UnityMetaVertexPosition(input.positionOS.xyz, input.uv1, input.uv2);
                return o;
            }
            half4 MetaFrag(MetaVary input) : SV_Target
            {
                MetaInput metaInput = (MetaInput)0;
                metaInput.Albedo = (half3)lerp(_BaseColor.rgb, _CapColor.rgb, 0.25);
                metaInput.Emission = 0.0h;
                return UnityMetaFragment(metaInput);
            }
            ENDHLSL
        }
    }
}
