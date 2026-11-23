Shader "Stage8F/Water"
{
    Properties
    {
        _ShallowAbsorption ("Shallow Turquoise Tint", Color) = (0.14, 0.42, 0.40, 1)
        _DeepAbsorption ("Deep Teal Absorption", Color) = (0.04, 0.14, 0.17, 1)
        _AbsorptionDist ("Absorption Depth Scale", Float) = 2.6
        _ReflBoost ("Planar Reflection Strength", Range(0.2, 1.5)) = 1.0
        _WaveScale ("Facet Wave Scale", Range(0.0, 2.0)) = 1.0
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-50" }

        Pass
        {
            Name "WaterForward"
            Tags { "LightMode"="UniversalForward" }
            Cull Back
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_instancing

            #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _ShallowAbsorption;
                float4 _DeepAbsorption;
                float _AbsorptionDist;
                float _ReflBoost;
                float _WaveScale;
            CBUFFER_END

            TEXTURE2D(_Stage8PlanarReflTex);
            SAMPLER(sampler_Stage8PlanarReflTex);
            float4x4 _Stage8PlanarVP;
            float _Stage8PlanarValid;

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
                float4 maskB : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            // 15-35 cm expanding rain ripple rings driven by _Stage8RippleTime (freezes on K toggle)
            float2 EvalWaterRainRipples(float2 xz, float t, float strength)
            {
                if (strength <= 0.01) return 0.0;
                float2 grad = 0.0;
                [unroll]
                for (int layer = 0; layer < 2; layer++)
                {
                    float cellScale = layer == 0 ? 1.85 : 2.95; // ~34cm and ~22cm wavelengths
                    float2 p = xz * cellScale;
                    int2 ip = (int2)floor(p);
                    float2 fp = frac(p);
                    [unroll]
                    for (int j = -1; j <= 1; j++)
                    {
                        [unroll]
                        for (int i = -1; i <= 1; i++)
                        {
                            int2 nb = ip + int2(i, j);
                            float2 rnd = Stage8Hash22(nb, 211u + (uint)layer * 59u);
                            float life = frac(t * (0.95 + 0.45 * rnd.x) + rnd.y);
                            float radius = life * 0.92;
                            float2 dVec = (fp - ((float2)int2(i, j) + 0.15 + 0.70 * Stage8Hash22(nb + 7, 307u)));
                            float dist = length(dVec);
                            float band = dist - radius;
                            float env = exp(-band * band * 65.0) * (1.0 - life) * smoothstep(0.0, 0.08, life);
                            float osc = sin(band * 36.0) * env;
                            grad += (dVec / max(dist, 1e-3)) * osc * 0.14;
                        }
                    }
                }
                return grad * strength;
            }

            Varyings Vert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 wp = TransformObjectToWorld(input.positionOS.xyz);
                float t = _Time.y;
                float2 vh = Stage8Hash22((int2)floor(wp.xz * 2.0 + 0.5), 701u);
                float w = ((vh.x - 0.5) * 0.16 + sin(dot(wp.xz, float2(1.35, 0.92)) + t * 0.9 + vh.y * 6.2831) * 0.045) * _WaveScale;
                wp.y += w * saturate(1.0 - input.uv1.z);
                o.posWS = wp;
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.positionCS = TransformWorldToHClip(wp);
                o.maskB = input.uv1;
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float3 posWS = input.posWS;
                float3 viewVec = GetCameraPositionWS() - posWS;
                float viewDist = length(viewVec);
                float3 viewDir = viewVec / max(viewDist, 1e-4);
                float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);

                // Scene depth difference for natural Beer-Lambert depth absorption & seamless shoreline fade
                float rawSceneDepth = SampleSceneDepth(screenUV);
                float sceneEyeZ = LinearEyeDepth(rawSceneDepth, _ZBufferParams);
                float waterEyeZ = LinearEyeDepth(input.positionCS.z, _ZBufferParams);
                float waterDepthM = max(0.0, sceneEyeZ - waterEyeZ);

                // Multi-directional rotated Low-Poly wave normals (ZERO horizontal periodic stripe pattern!)
                float t = _Time.y * 0.55;
                float2 d1 = float2(0.47, 0.31), d2 = float2(-0.38, 0.52), d3 = float2(0.68, -0.44);
                float2 wGrad = (
                    d1 * cos(dot(posWS.xz, d1) * 1.4 + t) * 0.008 +
                    d2 * cos(dot(posWS.xz, d2) * 1.9 - t * 1.1) * 0.006 +
                    d3 * cos(dot(posWS.xz, d3) * 2.6 + t * 0.8) * 0.004
                ) * _WaveScale * (1.0 - smoothstep(25.0, 145.0, viewDist) * 0.5);

                float shelter = Stage8SampleRainShelter(posWS);
                float rippleVis = max(saturate(_Stage8RainIntensity) * _Stage8RainMotionActive, _Stage8PuddleLevel * 0.34) * (1.0 - shelter * 0.9);
                float2 rGrad = EvalWaterRainRipples(posWS.xz, _Stage8RippleTime, rippleVis);

                float3 rawCross = cross(ddx(posWS), ddy(posWS));
                float3 flatN = dot(rawCross, rawCross) > 1e-10 ? normalize(rawCross) : float3(0.0, 1.0, 0.0);
                if (flatN.y < 0.0) flatN = -flatN;
                float3 wn = normalize(float3(-(wGrad.x + rGrad.x), 1.0, -(wGrad.y + rGrad.y)));
                wn = normalize(lerp(wn, flatN, 0.82));

                // Refracted lakebed from SceneColor with depth-scaled distortion
                float refractStrength = saturate(waterDepthM * 0.45) * 0.014;
                float2 refractUV = saturate(screenUV + float2(wn.x, wn.z) * refractStrength);
                float3 bedCol = SampleSceneColor(refractUV);

                // Optical Beer-Lambert oasis turquoise depth volume scattering using true vertical depth
                float vertDepthM = waterDepthM * max(0.25, abs(viewDir.y));
                float absorbT = 1.0 - exp(-vertDepthM / max(2.4, _AbsorptionDist));
                Light sun = GetMainLight(TransformWorldToShadowCoord(posWS));
                float lightScale = saturate(dot(float3(0, 1, 0), normalize(sun.direction)) * 0.55 + 0.45) * lerp(0.55, 1.0, sun.shadowAttenuation);
                float isNoon = step(_Stage8WeatherMode, 0.5);
                float isAurora = step(1.5, _Stage8WeatherMode);
                float facetTint = saturate(0.78 + 0.44 * (flatN.x * 2.6 - flatN.z * 2.0));
                float3 shallowGem = lerp(float3(0.025, 0.20, 0.24), float3(0.015, 0.44, 0.48), isNoon);
                float3 deepGem = lerp(float3(0.005, 0.06, 0.12), float3(0.004, 0.12, 0.25), isNoon);
                float3 scatterCol = lerp(shallowGem, deepGem, absorbT) * facetTint * (sun.color * lightScale * lerp(0.45, 0.90, isNoon) + 0.07 * isNoon + 0.035);
                float3 refracted = lerp(bedCol * float3(0.82, 0.96, 0.98), scatterCol, saturate(absorbT * 0.80));

                // Real Sky + Terrain + Mesas + Aurora planar reflection (ZERO fake painted sun disc!)
                float3 reflCol = _ShallowAbsorption.rgb * 0.25;
                if (_Stage8PlanarValid > 0.5)
                {
                    float3 perturbedWS = posWS + float3(wn.x * 2.4, 0.0, wn.z * 2.4);
                    float4 rClip = mul(_Stage8PlanarVP, float4(perturbedWS, 1.0));
                    float2 rUV = saturate(rClip.xy / max(rClip.w, 1e-4) * 0.5 + 0.5);
                    reflCol = SAMPLE_TEXTURE2D(_Stage8PlanarReflTex, sampler_Stage8PlanarReflTex, rUV).rgb * _ReflBoost;
                }

                // Schlick Fresnel F0 = 0.03 (clear optical turquoise depth + crisp low-poly sky/aurora reflections)
                float NoV = saturate(dot(wn, viewDir));
                float fresnel = 0.03 + 0.78 * pow(1.0 - NoV, 4.6);
                float isRain = step(0.5, _Stage8WeatherMode) * (1.0 - isAurora);
                fresnel = lerp(fresnel, saturate(max(fresnel, 0.22)), isRain);
                fresnel = lerp(fresnel, saturate(max(fresnel, 0.36) * 1.25), isAurora);
                reflCol *= lerp(1.0, 1.75, isAurora);

                // Tight physical sunlight glints ONLY in sunny Noon (zero specular solar disc in rain!)
                float sunSpec = 0.0;
                if (_Stage8WeatherMode < 0.5 || _Stage8WeatherMode > 1.5)
                {
                    float3 hVec = normalize(sun.direction + viewDir);
                    float glintPow = _Stage8WeatherMode < 0.5 ? 240.0 : 90.0;
                    float glintAmp = _Stage8WeatherMode < 0.5 ? 1.10 : 0.10;
                    sunSpec = pow(saturate(dot(wn, hVec)), glintPow) * sun.shadowAttenuation * glintAmp;
                }

                // Subtle shore fade eliminating any hard water-to-sand brick wall seam
                float shoreAlpha = smoothstep(0.015, 0.16, vertDepthM) * smoothstep(0.0, 0.18, input.maskB.y);
                float3 finalCol = lerp(refracted, reflCol, fresnel) + sun.color * sunSpec;

                return half4(max(finalCol, 0.0), saturate(shoreAlpha));
            }
            ENDHLSL
        }
    }
}
