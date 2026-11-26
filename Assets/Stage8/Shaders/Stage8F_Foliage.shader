Shader "Stage8F/Foliage"
{
    Properties
    {
        _BaseColor ("Base Foliage / Bark Color", Color) = (0.34, 0.45, 0.20, 1)
        _SubsurfaceColor ("Subsurface Rim Tint", Color) = (0.58, 0.72, 0.24, 1)
        _IsBark ("Is Bark", Float) = 0.0
        _IsGrass ("Is Grass Tuft", Float) = 0.0

        _FoliageAlbedoAoTex ("Foliage Albedo AO", 2D) = "white" {}
        _FoliageNormalTex ("Foliage Cluster Normal", 2D) = "bump" {}
        _BarkNormalTex ("Bark Normal", 2D) = "bump" {}
        _BarkRoughAoTex ("Bark Rough AO", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }

        HLSLINCLUDE
        #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseColor;
            float4 _SubsurfaceColor;
            float _IsBark;
            float _IsGrass;
        CBUFFER_END

        TEXTURE2D(_FoliageAlbedoAoTex); SAMPLER(sampler_FoliageAlbedoAoTex);
        TEXTURE2D(_FoliageNormalTex);   SAMPLER(sampler_FoliageNormalTex);
        TEXTURE2D(_BarkNormalTex);      SAMPLER(sampler_BarkNormalTex);
        TEXTURE2D(_BarkRoughAoTex);     SAMPLER(sampler_BarkRoughAoTex);

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 color : COLOR;
            float2 uv0 : TEXCOORD0;
            float4 uv1 : TEXCOORD1; // (hNorm, radialNorm, crownAO, seed)
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 posWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float2 uv0 : TEXCOORD2;
            float4 meta : TEXCOORD3;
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
            float3 pWS = TransformObjectToWorld(input.positionOS.xyz);
            float swayMask = _IsBark < 0.5 ? saturate(input.uv1.x * 0.7 + input.uv1.y * 0.3) : 0.0;
            float t = _Time.y * (1.35 + _Stage8RainIntensity * 0.85);
            float windAmp = (0.045 + _Stage8RainIntensity * 0.04) * (_IsGrass > 0.5 ? 1.4 : 1.0);
            pWS.x += sin(t + pWS.z * 0.35 + pWS.x * 0.25) * windAmp * swayMask;
            pWS.z += cos(t * 0.85 + pWS.x * 0.30) * windAmp * 0.65 * swayMask;

            o.posWS = pWS;
            o.normalWS = TransformObjectToWorldNormal(input.normalOS);
            o.positionCS = TransformWorldToHClip(pWS);
            o.uv0 = input.uv0;
            o.meta = input.uv1;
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

            float rainOcc, skyAO;
            Stage8SampleRainOccAndSkyAO(posWS, rainOcc, skyAO);
            float3 rIn = SafeNormalize(_Stage8RainDirWorld);
            float faceToRain = smoothstep(-0.08, 0.42, dot(wn, -rIn));

            float3 blendW = pow(abs(wn), 4.0);
            blendW /= max(blendW.x + blendW.y + blendW.z, 1e-4);

            if (_IsBark > 0.5)
            {
                float3 bSlope;
                float4 bRao;
                Stage8SampleTriplanarNormalAndData(
                    TEXTURE2D_ARGS(_BarkNormalTex, sampler_BarkNormalTex),
                    TEXTURE2D_ARGS(_BarkRoughAoTex, sampler_BarkRoughAoTex),
                    posWS, wn, 0.85, bSlope, bRao);

                float rh = saturate(input.meta.x * 5.2);
                float windBark = smoothstep(-0.08, 0.55, dot(wn, -rIn));
                float hAboveG = max(posWS.y - Stage8SampleGroundHeight(posWS), 0.0);
                float groundSplash = (1.0 - smoothstep(0.0, 1.2, hAboveG)) * 0.65;
                float localWet = _Stage8Wetness * clamp(max(rainOcc * faceToRain, max(windBark * 0.72, groundSplash)) * 0.85, 0.12, 1.0);

                float3 albedo = _BaseColor.rgb * lerp(0.74, 1.05, bRao.g);
                float3 wetCol = pow(max(albedo, 0.001), 1.12) * 0.50;
                albedo = lerp(albedo, wetCol, localWet);

                float barkFade = 1.0 - smoothstep(45.0, 105.0, viewDist);
                float3 litN = SafeNormalize(wn + bSlope * (0.46 * barkFade));
                float rough = lerp(lerp(0.84, 0.95, bRao.r), lerp(0.78, 0.28, localWet), max(localWet, _Stage8Wetness * 0.5));
                float clearCoat = _Stage8Wetness * 0.18;
                if (viewDist < 28.0 && _Stage8Wetness > 0.02 && rh > 0.08)
                {
                    float dripLod = (1.0 - smoothstep(14.0, 28.0, viewDist)) * _Stage8Wetness * lerp(0.28, 1.0, max(windBark, rainOcc)) * smoothstep(0.05, 0.25, rh);
                    float beadMask;
                    float3 beadN;
                    float beadCoat;
                    Stage8EvalRainBeads(posWS, litN, dripLod, _Stage8RainFlowTime, 0.85, beadMask, beadN, beadCoat);
                    litN = SafeNormalize(lerp(litN, beadN, beadMask));
                    albedo *= lerp(1.0, 0.85, beadMask);
                    clearCoat = max(clearCoat, beadCoat * 0.88);
                    rough = lerp(rough, 0.035, beadMask);
                }

                float barkDustMask, barkDustRough;
                float3 barkDustCol;
                Stage8EvalGroundProximityDust(posWS, wn, localWet, 2.4, 0.70, barkDustMask, barkDustCol, barkDustRough);
                albedo = lerp(albedo, barkDustCol, barkDustMask);
                rough = lerp(rough, barkDustRough, barkDustMask);
                clearCoat *= (1.0 - barkDustMask * 0.78);

                float canopyAO = lerp(0.32, 1.0, smoothstep(0.0, 0.65, rh)) * lerp(0.68, 1.0, smoothstep(-0.3, 0.8, 1.0 - rh)) * lerp(0.78, 1.0, input.meta.z);
                return half4(Stage8EvaluateLitPBR(
                    posWS, litN, viewDir, shadowCoord, screenUV,
                    (half3)clamp(albedo, 0.008, 0.92), 0.0h, (half)rough, (half)canopyAO,
                    (half)(clearCoat * _Stage8OptMicroOptics), 0.92h, 0.0h, 0.0h, (half)lerp(0.22, 0.55, localWet)), 1.0h);
            }
            else
            {
                float sc = _IsGrass > 0.5 ? 1.15 : 0.62;
                float4 px = SAMPLE_TEXTURE2D(_FoliageAlbedoAoTex, sampler_FoliageAlbedoAoTex, posWS.zy * sc);
                float4 py = SAMPLE_TEXTURE2D(_FoliageAlbedoAoTex, sampler_FoliageAlbedoAoTex, posWS.xz * sc);
                float4 pz = SAMPLE_TEXTURE2D(_FoliageAlbedoAoTex, sampler_FoliageAlbedoAoTex, posWS.xy * sc);
                float4 pat = px * blendW.x + py * blendW.y + pz * blendW.z;

                float3 fnSlope;
                float4 dummyData;
                Stage8SampleTriplanarNormalAndData(
                    TEXTURE2D_ARGS(_FoliageNormalTex, sampler_FoliageNormalTex),
                    TEXTURE2D_ARGS(_FoliageAlbedoAoTex, sampler_FoliageAlbedoAoTex),
                    posWS, wn, sc, fnSlope, dummyData);

                float3 albedo = _BaseColor.rgb * lerp(float3(1, 1, 1), saturate(input.color0.rgb * 1.15), _IsGrass > 0.5 ? 0.55 : 0.25);
                albedo *= lerp(float3(1, 1, 1), pat.rgb / 0.90, 0.96);
                albedo *= lerp(0.68, 1.04, pat.a);

                float localWet = rainOcc * faceToRain * _Stage8Wetness;
                float3 wetCol = pow(max(albedo, 0.001), 1.12) * 0.62;
                albedo = lerp(albedo, wetCol, localWet);

                float crownSheenMask = saturate(rainOcc * smoothstep(-0.15, 0.55, dot(wn, -rIn))) * _Stage8Wetness;
                float3 litN = SafeNormalize(wn + fnSlope * lerp(0.22, 0.42, smoothstep(-0.2, 0.4, wn.y)) * (1.0 - smoothstep(45.0, 105.0, viewDist)));
                float rough = lerp(lerp(0.70, 0.86, 1.0 - pat.g), lerp(0.64, 0.28, crownSheenMask), max(localWet, _Stage8Wetness * 0.5));
                float folDustMask, folDustRough;
                float3 folDustCol;
                Stage8EvalGroundProximityDust(posWS, wn, localWet, 1.6, 0.50, folDustMask, folDustCol, folDustRough);
                albedo = lerp(albedo, folDustCol, folDustMask);
                rough = lerp(rough, folDustRough, folDustMask);
                float canopyAO = lerp(0.24, 1.0, smoothstep(-0.42, 0.58, wn.y)) * lerp(0.58, 1.05, pat.a) * lerp(0.76, 1.0, input.meta.z);

                Light sun = GetMainLight();
                float backLit = pow(saturate(dot(viewDir, -sun.direction)), 2.2) * (0.35 + 0.65 * input.meta.y);
                float3 sss = _SubsurfaceColor.rgb * sun.color * (backLit * 0.22 * (1.0 - _Stage8Wetness * 0.82) * (1.0 - _Stage8MesopicFactor * 0.85));

                return half4(Stage8EvaluateLitPBR(
                    posWS, litN, viewDir, shadowCoord, screenUV,
                    (half3)clamp(albedo, 0.008, 0.92), 0.0h, (half)rough, (half)clamp(canopyAO, 0.18, 1.0),
                    (half)(crownSheenMask * 0.22 * _Stage8OptMicroOptics), 0.86h, (half3)sss, 0.0h, (half)lerp(0.20, 0.55, localWet)), 1.0h);
            }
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
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ REFLECTION_PROBE_ROTATION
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
                metaInput.Albedo = (half3)_BaseColor.rgb;
                metaInput.Emission = 0.0h;
                return UnityMetaFragment(metaInput);
            }
            ENDHLSL
        }
    }
}
