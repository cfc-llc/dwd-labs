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
                float isRainV = step(0.5, _Stage8WeatherMode) * step(_Stage8WeatherMode, 1.5);
                float swellAmp = lerp(0.025, 0.065, isRainV) * _WaveScale;
                float t = _Time.y;
                float w1 = sin(dot(wp.xz, float2(0.42, 0.28)) + t * 1.15);
                float w2 = sin(dot(wp.xz, float2(-0.31, 0.49)) - t * 0.92);
                float w3 = sin(dot(wp.xz, float2(0.67, -0.37)) + t * 1.48);
                float w = (w1 * 0.50 + w2 * 0.32 + w3 * 0.18) * swellAmp;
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

                // Coherent Low-Poly multi-directional wave normals (zero aluminum-foil facet contrast)
                float isNoon = step(_Stage8WeatherMode, 0.5);
                float isAurora = step(1.5, _Stage8WeatherMode);
                float isRain = saturate(1.0 - isNoon - isAurora);
                float chopScale = lerp(0.85, 2.25, isRain) * _WaveScale;
                float t = _Time.y * lerp(0.55, 0.95, isRain);
                float2 d1 = float2(0.42, 0.28), d2 = float2(-0.31, 0.49), d3 = float2(0.67, -0.37), d4 = float2(-0.54, -0.46);
                float2 wGrad = (
                    d1 * cos(dot(posWS.xz, d1) * 1.1 + t * 1.15) * 0.012 +
                    d2 * cos(dot(posWS.xz, d2) * 1.6 - t * 0.92) * 0.009 +
                    d3 * cos(dot(posWS.xz, d3) * 2.3 + t * 1.48) * 0.006 +
                    d4 * cos(dot(posWS.xz, d4) * 3.4 - t * 1.85) * 0.0045 * isRain
                ) * chopScale * (1.0 - smoothstep(30.0, 160.0, viewDist) * 0.45);

                float shelter = Stage8SampleRainShelter(posWS);
                float rippleVis = max(saturate(_Stage8RainIntensity) * _Stage8RainMotionActive, _Stage8PuddleLevel * 0.34) * (1.0 - shelter * 0.9);
                float2 rGrad = EvalWaterRainRipples(posWS.xz, _Stage8RippleTime, rippleVis);

                float3 rawCross = cross(ddx(posWS), ddy(posWS));
                float3 flatN = dot(rawCross, rawCross) > 1e-10 ? normalize(rawCross) : float3(0.0, 1.0, 0.0);
                if (flatN.y < 0.0) flatN = -flatN;
                float3 wn = normalize(float3(-(wGrad.x + rGrad.x), 1.0, -(wGrad.y + rGrad.y)));
                wn = normalize(lerp(wn, flatN, 0.10));

                // Refracted lakebed from SceneColor with depth-scaled distortion
                float refractStrength = saturate(waterDepthM * 0.45) * 0.014;
                float2 refractUV = saturate(screenUV + float2(wn.x, wn.z) * refractStrength);
                float3 bedCol = SampleSceneColor(refractUV);

                // Physical shallow-water refractive wave caustics in sunlit Noon
                float vertDepthM = waterDepthM * max(0.25, abs(viewDir.y));
                float2 cP = posWS.xz * 0.55 + float2(t * 0.18, -t * 0.14);
                float cWave1 = sin(dot(cP, float2(1.4, 0.9)) + sin(cP.y * 1.7));
                float cWave2 = cos(dot(cP, float2(-1.1, 1.5)) + cos(cP.x * 1.6));
                float caustic = pow(saturate(1.0 - abs(cWave1 + cWave2) * 0.5), 4.0);
                float shallowFade = smoothstep(0.05, 0.35, vertDepthM) * exp(-vertDepthM * 0.72);
                Light sun = GetMainLight(TransformWorldToShadowCoord(posWS));
                bedCol *= 1.0 + caustic * shallowFade * isNoon * sun.shadowAttenuation * 0.48;

                // Pure physical Beer-Lambert bed absorption + real irradiance water-volume scattering (zero hardcoded blue)
                float3 transmittance = exp(-vertDepthM * float3(0.68, 0.24, 0.17));
                float lightScale = saturate(dot(float3(0, 1, 0), normalize(sun.direction)) * 0.55 + 0.45) * lerp(0.55, 1.0, sun.shadowAttenuation);
                float3 skyAmb = SampleSH(float3(0.0, 1.0, 0.0));
                float3 waterIrradiance = max(sun.color * lightScale * 0.85 + skyAmb * 0.90, float3(0.015, 0.015, 0.015));
                float3 waterVolCoeff = lerp(float3(0.016, 0.095, 0.104), float3(0.020, 0.026, 0.032), isRain);
                float3 scatterCol = waterVolCoeff * waterIrradiance * (1.0 - transmittance);
                float3 refracted = bedCol * transmittance + scatterCol;

                // Real Sky + Terrain + Mesas + Aurora planar reflection (border-safe damping eliminates clipped corner UV smear!)
                float3 reflCol = skyAmb * 0.45;
                if (_Stage8PlanarValid > 0.5)
                {
                    float4 baseClip = mul(_Stage8PlanarVP, float4(posWS, 1.0));
                    float2 baseUV = baseClip.xy / max(baseClip.w, 1e-4) * 0.5 + 0.5;
                    float edgeSafe = saturate(min(min(baseUV.x, 1.0 - baseUV.x), min(baseUV.y, 1.0 - baseUV.y)) * 10.0);
                    float reflPerturb = lerp(0.10, 0.95, saturate(vertDepthM * 0.55)) * edgeSafe;
                    float3 perturbedWS = posWS + float3(wn.x * reflPerturb, 0.0, wn.z * reflPerturb);
                    float4 rClip = mul(_Stage8PlanarVP, float4(perturbedWS, 1.0));
                    float2 rUV = clamp(rClip.xy / max(rClip.w, 1e-4) * 0.5 + 0.5, float2(0.004, 0.004), float2(0.996, 0.996));
                    reflCol = SAMPLE_TEXTURE2D(_Stage8PlanarReflTex, sampler_Stage8PlanarReflTex, rUV).rgb * _ReflBoost;
                }

                // Schlick Fresnel F0 = 0.025 damped cleanly across very shallow shoreline rim
                float NoV = saturate(dot(wn, viewDir));
                float shoreReflFade = smoothstep(0.045, 0.52, vertDepthM);
                float fresnel = (0.025 + 0.82 * pow(1.0 - NoV, 4.8)) * shoreReflFade;
                fresnel = lerp(fresnel, saturate(max(fresnel, 0.22) * shoreReflFade), isRain);
                fresnel = lerp(fresnel, saturate(max(fresnel, 0.34) * 1.22 * shoreReflFade), isAurora);
                reflCol *= lerp(1.0, 1.38, isAurora);

                // Tight physical sunlight glints ONLY in sunny Noon / subtle Aurora glint (STRICTLY ZERO solar disc in Rain!)
                float sunSpec = 0.0;
                if (_Stage8WeatherMode < 0.5 || _Stage8WeatherMode > 1.5)
                {
                    float3 hVec = normalize(sun.direction + viewDir);
                    float glintPow = _Stage8WeatherMode < 0.5 ? 240.0 : 120.0;
                    float glintAmp = _Stage8WeatherMode < 0.5 ? 1.45 : 0.04;
                    sunSpec = pow(saturate(dot(wn, hVec)), glintPow) * sun.shadowAttenuation * glintAmp;
                }

                // Smooth shore fade eliminating any hard water-to-sand brick wall seam
                float shoreAlpha = smoothstep(0.012, 0.14, vertDepthM) * smoothstep(0.0, 0.16, input.maskB.y);
                float3 finalCol = lerp(refracted, reflCol, fresnel) + sun.color * sunSpec;

                return half4(max(finalCol, 0.0), saturate(shoreAlpha));
            }
            ENDHLSL
        }
    }
}
