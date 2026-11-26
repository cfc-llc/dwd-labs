Shader "Stage8F/LookDev"
{
    Properties
    {
        _BaseColor ("Albedo", Color) = (0.18, 0.18, 0.18, 1)
        _Metallic ("Metallic", Range(0, 1)) = 0.0
        _Roughness ("Roughness", Range(0.02, 1)) = 0.5
        _EmissionColor ("Emission Color", Color) = (0, 0, 0, 1)
        _EmissionEnergy ("Emission Energy", Range(0, 20)) = 0.0
        _IsNeutralCal ("Is Neutral Grey Calibration", Float) = 0.0
        _ReceiveGroundDust ("Receive Ground Proximity Dust", Range(0, 1)) = 1.0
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
            float4 _EmissionColor;
            float _EmissionEnergy;
            float _IsNeutralCal;
            float _ReceiveGroundDust;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 posWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float3 posOS : TEXCOORD2;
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

            float3 litN = wn;
            float rough = _Roughness;
            float clearCoat = 0.0;
            float3 albedo = _BaseColor.rgb;
            float beadMask = 0.0;

            if (_Stage8Wetness > 0.01 && viewDist < 40.0)
            {
                float occ = lerp(0.28, 1.0, 1.0 - Stage8SampleRainShelter(posWS));
                float lodW = (1.0 - smoothstep(16.0, 40.0, viewDist)) * _Stage8Wetness * occ;

                float3 beadN;
                float beadCoat;
                Stage8EvalRainBeads(posWS * 1.65, wn, lodW, _Stage8RainFlowTime, 1.0, beadMask, beadN, beadCoat);
                litN = SafeNormalize(lerp(wn, beadN, beadMask));

                float dielectricW = 1.0 - smoothstep(0.15, 0.65, _Metallic);
                float wetFilm = saturate(0.68 * lodW * smoothstep(-0.35, 0.35, wn.y));
                float beadFres = pow(1.0 - saturate(dot(litN, viewDir)), 3.0);
                float skyCatch = smoothstep(0.10, 0.88, litN.y) * beadFres;

                if (_IsNeutralCal < 0.5)
                    albedo *= lerp(1.0, 0.78, wetFilm * dielectricW);
                albedo += float3(0.09, 0.11, 0.14) * skyCatch * beadMask * 0.28;

                float wetBaseRgh = lerp(_Roughness, min(_Roughness, 0.42), wetFilm * dielectricW);
                wetBaseRgh = lerp(wetBaseRgh, min(_Roughness, 0.26), wetFilm * (1.0 - dielectricW) * 0.55);
                rough = lerp(wetBaseRgh, 0.015, beadMask * 0.95);
                clearCoat = saturate(max(wetFilm * 0.28, beadMask * 0.98) * _Stage8OptMicroOptics);
            }

            float ldMetallic = _Metallic;
            if (_ReceiveGroundDust > 0.5)
            {
                float ldDustMask, ldDustRough;
                float3 ldDustCol;
                Stage8EvalGroundProximityDust(posWS, wn, _Stage8Wetness, 1.5, 0.58, ldDustMask, ldDustCol, ldDustRough);
                albedo = lerp(albedo, ldDustCol, ldDustMask);
                rough = lerp(rough, ldDustRough, ldDustMask);
                ldMetallic *= (1.0 - ldDustMask * 0.85);
                clearCoat *= (1.0 - ldDustMask * 0.78);
            }

            float3 em = _EmissionColor.rgb * _EmissionEnergy;
            return half4(Stage8EvaluateLitPBR(
                posWS, litN, viewDir, shadowCoord, screenUV,
                (half3)albedo, (half)ldMetallic, (half)rough, 1.0h,
                (half)clearCoat, 0.985h, (half3)em, (half)_IsNeutralCal), 1.0h);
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
                metaInput.Emission = (half3)(_EmissionColor.rgb * _EmissionEnergy);
                return UnityMetaFragment(metaInput);
            }
            ENDHLSL
        }
    }
}
