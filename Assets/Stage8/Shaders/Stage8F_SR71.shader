Shader "Stage8F/SR71"
{
    Properties
    {
        _BaseColor ("Albedo", Color) = (0.007, 0.007, 0.008, 1)
        _Metallic ("Metallic", Range(0, 1)) = 0.12
        _Roughness ("Roughness", Range(0.02, 1)) = 0.62
        _EmissionColor ("Emission Color", Color) = (0, 0, 0, 1)
        _EmissionEnergy ("Emission Energy", Range(0, 20)) = 0.0
        _WetEnabled ("Enable Rain Wetness & Beads", Range(0, 1)) = 1.0
        _BeadScale ("Rain Bead UV Scale", Range(0.5, 4.0)) = 1.85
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
            float _WetEnabled;
            float _BeadScale;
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

        half4 Frag(Varyings input, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
        {
            UNITY_SETUP_INSTANCE_ID(input);
            Stage8ApplyPlanarClip(input.posWS);

            float3 posWS = input.posWS;
            float3 wn = normalize(input.normalWS);
            wn = IS_FRONT_VFACE(facing, wn, -wn);

            float3 viewVec = GetCameraPositionWS() - posWS;
            float viewDist = length(viewVec);
            float3 viewDir = viewVec / max(viewDist, 1e-4);
            float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
            float4 shadowCoord = TransformWorldToShadowCoord(posWS);

            float3 litN = wn;
            float rough = _Roughness;
            float clearCoat = 0.0;
            float3 albedo = _BaseColor.rgb;
            float beadMask = 0.0;

            if (_Stage8Wetness > 0.01 && _WetEnabled > 0.5)
            {
                float3 rainIn = SafeNormalize(-_Stage8RainDirWorld);
                float rainExposure = saturate(dot(wn, rainIn) * 0.65 + 0.50);
                float upMask = smoothstep(-0.35, 0.22, wn.y);
                float localWet = _Stage8Wetness * _WetEnabled * lerp(0.18, 1.0, upMask * lerp(0.55, 1.0, rainExposure));

                // Macro mottled wet titanium film visible at all camera distances (V1..V4)
                float wetSheetVar = Stage8Fbm3(posWS.xz * 0.65 + float2(posWS.y * 0.45, -posWS.y * 0.35));
                float wetFilm = saturate(localWet * lerp(0.68, 1.0, smoothstep(0.25, 0.78, wetSheetVar)));
                float dielectricW = 1.0 - smoothstep(0.15, 0.65, _Metallic);

                albedo *= lerp(1.0, 0.76, wetFilm * dielectricW);
                float wetBaseRgh = lerp(_Roughness, lerp(0.24, 0.07, smoothstep(0.32, 0.76, wetSheetVar)), wetFilm * dielectricW);
                wetBaseRgh = lerp(wetBaseRgh, min(_Roughness, 0.14), wetFilm * (1.0 - dielectricW) * 0.72);
                rough = wetBaseRgh;
                clearCoat = saturate(wetFilm * 0.68 * _Stage8OptMicroOptics);

                // Multi-scale convex raindrops + gravity sliding drips (freeze cleanly on K key via _Stage8RainFlowTime)
                if (viewDist < 65.0)
                {
                    float beadLod = 1.0 - smoothstep(22.0, 62.0, viewDist);
                    float3 beadN = wn;
                    float beadCoat = 0.0;
                    Stage8EvalRainBeads(posWS * _BeadScale, wn, localWet * beadLod, _Stage8RainFlowTime, 1.25, beadMask, beadN, beadCoat);

                    float microMask = 0.0;
                    float3 microN = wn;
                    float microCoat = 0.0;
                    if (viewDist < 20.0)
                    {
                        float microLod = 1.0 - smoothstep(7.0, 20.0, viewDist);
                        Stage8EvalRainBeads(posWS * (_BeadScale * 2.15) + float3(3.7, -1.9, 5.3), wn, localWet * microLod, _Stage8RainFlowTime * 0.85, 0.85, microMask, microN, microCoat);
                    }

                    beadMask = saturate(max(beadMask, microMask * 0.78));
                    float3 combBeadN = SafeNormalize(lerp(beadN, microN, saturate(microMask * 0.55)));
                    litN = SafeNormalize(lerp(wn, combBeadN, beadMask));

                    float beadFres = pow(1.0 - saturate(dot(litN, viewDir)), 2.8);
                    float skyCatch = smoothstep(0.05, 0.85, litN.y) * beadFres;
                    albedo += float3(0.08, 0.10, 0.13) * skyCatch * beadMask * 0.36;

                    rough = lerp(rough, 0.014, beadMask * 0.96);
                    clearCoat = saturate(max(clearCoat, max(max(beadCoat, microCoat), beadMask)) * _Stage8OptMicroOptics);
                }
            }

            float srMetallic = _Metallic;
            if (_WetEnabled > 0.5)
            {
                float srDustMask, srDustRough;
                float3 srDustCol;
                Stage8EvalGroundProximityDust(posWS, wn, _Stage8Wetness, 0.85, 0.36, srDustMask, srDustCol, srDustRough);
                albedo = lerp(albedo, srDustCol, srDustMask);
                rough = lerp(rough, srDustRough, srDustMask);
                srMetallic *= (1.0 - srDustMask * 0.85);
                clearCoat *= (1.0 - srDustMask * 0.78);
            }

            float3 em = _EmissionColor.rgb * _EmissionEnergy;
            half srSpecScale = (half)lerp(0.42, 1.0, _Stage8Wetness);
            return half4(Stage8EvaluateLitPBR(
                posWS, litN, viewDir, shadowCoord, screenUV,
                (half3)albedo, (half)srMetallic, (half)rough, 1.0h,
                (half)clearCoat, 0.985h, (half3)em, 0.0h, srSpecScale), 1.0h);
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Cull Off ZWrite On ZTest LEqual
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
            Cull Off ZWrite On ColorMask 0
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
            Cull Off ZWrite On ColorMask R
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
            Cull Off ZWrite On
            HLSLPROGRAM
            #pragma vertex DNV
            #pragma fragment DNF
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct A { float4 p : POSITION; float3 n : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 c : SV_POSITION; float3 n : TEXCOORD0; };
            V DNV(A i) { V o; UNITY_SETUP_INSTANCE_ID(i); o.c = TransformObjectToHClip(i.p.xyz); o.n = TransformObjectToWorldNormal(i.n); return o; }
            half4 DNF(V i, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
            {
                float3 n = NormalizeNormalPerPixel(i.n);
                n = IS_FRONT_VFACE(facing, n, -n);
                return half4(n, 0);
            }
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
