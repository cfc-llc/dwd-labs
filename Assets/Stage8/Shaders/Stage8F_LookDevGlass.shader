Shader "Stage8F/LookDevGlass"
{
    Properties
    {
        _Tint ("Glass Optical Tint", Color) = (0.86, 0.94, 0.95, 1)
        _IOR ("Index of Refraction", Range(1.1, 1.8)) = 1.52
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-20" }

        Pass
        {
            Name "LookDevGlassForward"
            Tags { "LightMode"="UniversalForward" }
            Cull Back ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_instancing

            #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Tint;
                float _IOR;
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
                float closeDetail = 1.0 - smoothstep(14.0, 75.0, viewDist);

                float3 litN = wn;
                float beadMask = 0.0;
                if (closeDetail > 0.05 && _Stage8Wetness > 0.05)
                {
                    float3 beadN;
                    float beadCoat;
                    Stage8EvalRainBeads(posWS * 1.45, wn, _Stage8Wetness * closeDetail, _Stage8RainFlowTime, 1.0, beadMask, beadN, beadCoat);
                    litN = lerp(wn, beadN, beadMask);
                }

                // Dielectric IOR Fresnel + opaque backdrop refraction
                float f0 = pow((_IOR - 1.0) / (_IOR + 1.0), 2.0);
                float NoV = saturate(dot(litN, viewDir));
                float fresnel = f0 + (1.0 - f0) * pow(1.0 - NoV, 5.0);

                float3 refrDir = refract(-viewDir, litN, 1.0 / max(_IOR, 1.05));
                float2 refractOffset = float2(refrDir.x - viewDir.x * 0.1, refrDir.y - viewDir.y * 0.1) * 0.045;
                float3 bgCol = SampleSceneColor(saturate(screenUV + refractOffset)) * _Tint.rgb;

                // Environment IBL Reflection + Main Sun + Additional Cluster Specular Highlights
                float3 reflDir = reflect(-viewDir, litN);
                half3 envCol = GlossyEnvironmentReflection((half3)reflDir, (half)lerp(0.03, 0.01, beadMask), 1.0h);

                Light mainLight = GetMainLight(TransformWorldToShadowCoord(posWS));
                float3 hMain = normalize(mainLight.direction + viewDir);
                float specMain = pow(saturate(dot(litN, hMain)), 360.0) * mainLight.shadowAttenuation * mainLight.distanceAttenuation;
                float3 specCol = mainLight.color * specMain * 2.2;

                #if defined(_ADDITIONAL_LIGHTS)
                InputData inputData = (InputData)0;
                inputData.positionWS = posWS;
                inputData.normalizedScreenSpaceUV = screenUV;
                uint count = GetAdditionalLightsCount();
                LIGHT_LOOP_BEGIN(count)
                    Light l = GetAdditionalLight(lightIndex, posWS, half4(1,1,1,1));
                    float3 hl = normalize(l.direction + viewDir);
                    float sl = pow(saturate(dot(litN, hl)), 180.0) * l.distanceAttenuation * l.shadowAttenuation;
                    specCol += l.color * sl * 1.5;
                LIGHT_LOOP_END
                #endif

                float3 col = lerp(bgCol, envCol, saturate(fresnel * 1.15)) + specCol;
                return half4(max(col, 0.0), saturate(0.28 + fresnel * 0.68 + beadMask * 0.25));
            }
            ENDHLSL
        }
    }
}
