Shader "Stage8F/Tank"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (0.31, 0.34, 0.22, 1)
        _Metallic ("Metallic", Range(0, 1)) = 0.20
        _Roughness ("Roughness", Range(0.05, 1)) = 0.62
        _IsHeadlight ("Is Headlight Lens", Float) = 0.0
        _EmissiveStrength ("Headlight Emissive", Range(0, 20)) = 1.2
        _SandPatinaTex ("Sand Patina", 2D) = "white" {}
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
            float _EmissiveStrength;
        CBUFFER_END

        TEXTURE2D(_SandPatinaTex); SAMPLER(sampler_SandPatinaTex);

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 color : COLOR;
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

            float3 posWS = input.posWS;
            float3 wn = normalize(input.normalWS);
            float3 viewVec = GetCameraPositionWS() - posWS;
            float viewDist = length(viewVec);
            float3 viewDir = viewVec / max(viewDist, 1e-4);
            float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
            float4 shadowCoord = TransformWorldToShadowCoord(posWS);
            float closeDetail = 1.0 - smoothstep(5.0, 18.0, viewDist);

            if (_IsHeadlight > 0.5)
            {
                float3 emCol = float3(1.0, 0.92, 0.72) * _EmissiveStrength;
                return half4(Stage8EvaluateLitPBR(
                    posWS, wn, viewDir, shadowCoord, screenUV,
                    half3(0.85, 0.84, 0.78), 0.1h, 0.12h, 1.0h, 0.5h, 0.95h, (half3)emCol, 1.0h), 1.0h);
            }

            float4 pat = SAMPLE_TEXTURE2D(_SandPatinaTex, sampler_SandPatinaTex, posWS.xz * 0.45);
            float patS = clamp(dot(pat.rgb, float3(0.35, 0.45, 0.20)) * 1.35, 0.25, 1.15);
            float edgeWear = saturate(length(fwidth(wn)) * 0.35);
            float3 alb = _BaseColor.rgb * lerp(0.92, 1.06, Stage8Fbm3(posWS.xz * 1.35 + posWS.y)) * lerp(float3(1,1,1), saturate(input.color0.rgb * 1.04), 0.32);
            alb = lerp(alb, float3(0.32, 0.33, 0.30), edgeWear * 0.35 * (1.0 - _Metallic));

            float tankY = (length(posWS - _Stage8TankBasePosWS) < 8.0) ? (posWS.y - _Stage8TankBasePosWS.y) : input.posOS.y;
            float soilWBase = smoothstep(1.35, 0.05, tankY) * saturate(0.35 + 0.65 * pat.r);
            float dryDust = clamp(soilWBase * (0.45 + 0.55 * patS) * 0.68 * (1.0 - _Stage8Wetness * 0.72), 0.0, 0.36);
            float wetMud = clamp(soilWBase * (0.45 + 0.55 * patS) * _Stage8Wetness * 0.92, 0.0, 0.48);

            // Linear-space deep desert ochre dust & wet mud preserving dark tread silhouette (Godot v13r1301 parity)
            float3 dryDustCol = float3(0.20, 0.085, 0.032) * lerp(0.85, 1.15, patS);
            float3 wetMudCol = float3(0.052, 0.022, 0.010) * lerp(0.82, 1.18, patS);

            alb = lerp(alb, dryDustCol, dryDust);
            float metallic = lerp(_Metallic, 0.04, dryDust);
            metallic = saturate(metallic + edgeWear * 0.22 * _Stage8OptSeamBevel * (1.0 - soilWBase));
            float rough = clamp(_Roughness + (patS - 0.65) * 0.12 - edgeWear * 0.08, 0.22, 0.94);
            rough = lerp(rough, 0.90, dryDust);

            float3 litN = wn;
            float clearCoat = 0.0;
            if (_Stage8Wetness > 0.01)
            {
                float occ = 1.0 - Stage8SampleRainShelter(posWS);
                float wetEff = _Stage8Wetness * lerp(0.32, 1.0, occ);
                alb = lerp(alb, alb * lerp(0.76, 0.88, _Metallic), wetEff * 0.72);
                alb = lerp(alb, wetMudCol, wetMud);
                metallic = lerp(metallic, 0.04, wetMud * 0.90);
                rough = lerp(rough, clamp(lerp(0.34, 0.46, patS), 0.26, 0.52), wetMud);
                rough = lerp(rough, min(rough, 0.34), wetEff * 0.55 * (1.0 - wetMud));

                float cleanArmor = 1.0 - wetMud * 0.78;
                clearCoat = wetEff * 0.28 * (1.0 - wetMud * 0.7);
                if (viewDist < 20.0 && wetEff * cleanArmor > 0.02)
                {
                    float lodW = (1.0 - smoothstep(9.0, 20.0, viewDist)) * wetEff;
                    float beadMask;
                    float3 beadN;
                    float beadCoat;
                    Stage8EvalRainBeads(posWS, wn, lodW * cleanArmor, _Stage8RainFlowTime, 0.92, beadMask, beadN, beadCoat);
                    litN = SafeNormalize(lerp(litN, beadN, beadMask));
                    float beadFres = pow(1.0 - saturate(dot(litN, viewDir)), 3.0);
                    alb += float3(0.06, 0.075, 0.095) * beadFres * beadMask * max(wn.y * 0.65 + 0.35, 0.22);
                    rough = lerp(rough, 0.018, beadMask * 0.94);
                    clearCoat = saturate(max(clearCoat, beadCoat * 0.95));
                }
            }

            float tankDustMask, tankDustRough;
            float3 tankDustCol;
            Stage8EvalGroundProximityDust(posWS, wn, _Stage8Wetness, 1.8, 0.70, tankDustMask, tankDustCol, tankDustRough);
            alb = lerp(alb, tankDustCol, tankDustMask);
            rough = lerp(rough, tankDustRough, tankDustMask);
            metallic *= (1.0 - tankDustMask * 0.85);
            clearCoat *= (1.0 - tankDustMask * 0.78);

            return half4(Stage8EvaluateLitPBR(
                posWS, litN, viewDir, shadowCoord, screenUV,
                (half3)alb, (half)metallic, (half)rough, 1.0h,
                (half)(clearCoat * _Stage8OptMicroOptics), 0.94h, 0.0h, 0.0h), 1.0h);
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
                metaInput.Albedo = (half3)_BaseColor.rgb;
                metaInput.Emission = (_IsHeadlight > 0.5) ? (half3)(_BaseColor.rgb * _EmissiveStrength) : 0.0h;
                return UnityMetaFragment(metaInput);
            }
            ENDHLSL
        }
    }
}
