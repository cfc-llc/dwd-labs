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
            float closeDetail = 1.0 - smoothstep(10.0, 75.0, viewDist);

            // Sample baked 1024x1024 8SSEDT road soil mask
            float2 maskUV = (posWS.xz - _RoadSoilRect.xy) / max(_RoadSoilRect.zw - _RoadSoilRect.xy, 1.0);
            float inMask = step(0.0, maskUV.x) * step(maskUV.x, 1.0) * step(0.0, maskUV.y) * step(maskUV.y, 1.0);
            float4 rsm = SAMPLE_TEXTURE2D(_RoadSoilMask, sampler_RoadSoilMask, saturate(maskUV)) * inMask;

            float3 baseConcrete = lerp(_BaseColor.rgb, _CurbColor.rgb, _IsCurb);
            float aggNoise = Stage8Fbm3(posWS.xz * 0.45);
            float crackNoise = abs(Stage8ValueNoise(posWS.xz * 1.15) - 0.5) * 2.0;
            baseConcrete *= lerp(0.84, 1.12, aggNoise);
            baseConcrete *= lerp(0.76, 1.0, smoothstep(0.02, 0.14, crackNoise));

            // Tire tread darkening along road centerline + windblown desert sand tongues over edges
            float wear = rsm.a * (1.0 - _IsCurb);
            baseConcrete = lerp(baseConcrete, baseConcrete * 0.78, wear * 0.45);

            float driftAmt = saturate(rsm.g * lerp(0.68, 1.0, _Stage8OptSeamBevel) + _IsCurb * 0.25);
            float3 albedo = lerp(baseConcrete, _DriftSandColor.rgb * lerp(0.92, 1.06, aggNoise), driftAmt * 0.74);

            float3 nMacro = UnpackNormal(SAMPLE_TEXTURE2D(_SandNormalTex, sampler_SandNormalTex, posWS.xz * 0.14));
            float3 nMicro = UnpackNormal(SAMPLE_TEXTURE2D(_SandMicroNormalTex, sampler_SandMicroNormalTex, posWS.xz * 0.55));
            float3 litNormal = Stage8PerturbNormalWS(wn, (nMacro.xy * 0.25 + nMicro.xy * 0.38 * _Stage8OptMicroOptics) * closeDetail);

            float shelter = Stage8SampleRainShelter(posWS);
            float exposed = 1.0 - shelter * 0.85;
            float puddlesOnTrack = smoothstep(0.45, 0.82, Stage8Fbm3(posWS.xz * 0.11 + 3.7)) * (1.0 - _IsCurb) * _Stage8Wetness * exposed;
            float wetFactor = saturate(_Stage8Wetness * exposed * (0.72 + 0.28 * aggNoise));
            albedo *= lerp(1.0, 0.52, max(wetFactor * 0.82, puddlesOnTrack * 0.92));

            float roughness = lerp(0.80, 0.88, 1.0 - wear * 0.35);
            roughness = lerp(roughness, 0.14, max(wetFactor * 0.75, puddlesOnTrack));

            float clearCoat = saturate(max(wetFactor * 0.55, puddlesOnTrack * 0.95));
            if (closeDetail > 0.05 && _Stage8Wetness > 0.05 && _IsCurb > 0.5)
            {
                float beadMask;
                float3 beadN;
                float beadCoat;
                Stage8EvalRainBeads(posWS, litNormal, _Stage8Wetness * exposed * closeDetail, _Stage8RainFlowTime, 0.75, beadMask, beadN, beadCoat);
                litNormal = lerp(litNormal, beadN, beadMask);
                clearCoat = max(clearCoat, beadCoat);
            }

            return half4(Stage8EvaluateLitPBR(
                posWS, litNormal, viewDir, shadowCoord, screenUV,
                (half3)albedo, 0.0h, (half)roughness, 1.0h,
                (half)(clearCoat * _Stage8OptMicroOptics), 0.90h, 0.0h, 0.0h), 1.0h);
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
