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
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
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
            int _Stage8WaterDisturbCount;
            float4 _Stage8WaterDisturb[16]; // (wx, wz, strength, ageSec)

            void EvalWaterDisturbance(float2 xz, out float dispY, out float2 grad, out float energy)
            {
                dispY = 0.0;
                grad = 0.0;
                energy = 0.0;
                int cnt = min(_Stage8WaterDisturbCount, 16);
                for (int i = 0; i < cnt; i++)
                {
                    float4 d = _Stage8WaterDisturb[i];
                    if (d.z <= 0.001) continue;
                    float2 diff = xz - d.xy;
                    float dist = length(diff);
                    float ringR = 1.6 + d.w * 4.2;
                    float dr = dist - ringR;
                    float decay = exp(-d.w * 0.72) * d.z;
                    float env = exp(-dr * dr * 0.18) * decay;
                    if (env < 0.004) continue;
                    float phase = dr * 2.35;
                    dispY += sin(phase) * 0.24 * env;
                    float2 dir = diff / max(dist, 0.05);
                    grad += dir * (cos(phase) * 0.56 * env);
                    energy += env;
                }
            }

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
                float2 wakeInfo : TEXCOORD3; // (energy, dispY)
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            // Physical 15-35cm raindrop impact ring packet matching Godot v13r1301 stage8f_water.gdshader
            float2 EvalRainRippleOctave(float2 xz, float t, float cellScale, float probThresh, float ringFreq, uint salt)
            {
                float2 totalGrad = 0.0;
                float2 p = xz * cellScale;
                float2 ip = floor(p);
                float2 fp = frac(p);
                [unroll]
                for (int j = -1; j <= 1; j++)
                {
                    [unroll]
                    for (int i = -1; i <= 1; i++)
                    {
                        float2 nb = float2((float)i, (float)j);
                        float2 cell = ip + nb;
                        uint3 u = uint3((uint)((int)floor(cell.x) + 4096), (uint)((int)floor(cell.y) + 4096), salt);
                        float3 h = (float3)Stage8Pcg3dU(u) * (1.0 / 4294967295.0);
                        if (h.z < probThresh) continue;

                        float rate = 1.45 + h.x * 0.85;
                        float phase = frac(t * rate + h.z * 7.31);
                        float2 center = nb + 0.16 + float2(h.y, frac(h.x * 5.7)) * 0.68;
                        float2 diff = fp - center;
                        float dist = length(diff);
                        float radius = phase * 0.58;
                        float dr = dist - radius;
                        float env = exp(-dr * dr * 125.0) * (1.0 - phase) * smoothstep(0.0, 0.06, phase);
                        float2 dir = diff / max(dist, 0.001);
                        totalGrad += dir * cos(dr * ringFreq) * 0.14 * env;
                    }
                }
                return totalGrad;
            }

            float2 EvalPhysicalWaveSlope(float2 xz, float t)
            {
                float2 w = xz + float2(sin(xz.y * 0.31 + t * 0.35), cos(xz.x * 0.27 - t * 0.29)) * 0.85;
                float k1 = dot(w, float2(1.62, 0.58)) + t * 1.65;
                float k2 = dot(w, float2(-0.68, 1.89)) - t * 1.42;
                float k3 = dot(w, float2(1.37, -2.14)) + t * 2.15;
                float k4 = dot(w, float2(-2.41, -0.83)) - t * 1.85;
                float k5 = dot(w, float2(0.41, 2.76)) + t * 2.45;
                float2 g = 0.0;
                g += float2(1.62, 0.58) * cos(k1) * 0.026;
                g += float2(-0.68, 1.89) * cos(k2) * 0.021;
                g += float2(1.37, -2.14) * cos(k3) * 0.015;
                g += float2(-2.41, -0.83) * cos(k4) * 0.011;
                g += float2(0.41, 2.76) * cos(k5) * 0.008;
                return g;
            }

            Varyings Vert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 wp = TransformObjectToWorld(input.positionOS.xyz);
                float t = (_Stage8RainMotionActive < 0.5) ? 4.35 : _Time.y;
                float isRainV = step(0.5, _Stage8WeatherMode) * step(_Stage8WeatherMode, 1.5);
                float isAuroraV = step(1.5, _Stage8WeatherMode);
                float swellAmp = lerp(0.046, 0.034, isRainV);
                swellAmp = lerp(swellAmp, 0.032, isAuroraV) * _WaveScale;

                float rimFactor = smoothstep(0.0, 0.85, saturate(input.uv1.x) * saturate(1.0 - input.uv1.z));
                float w1 = sin(wp.x * 0.29 - wp.z * 0.21 + t * 0.90) * 0.45;
                float w2 = cos(wp.x * 0.48 + wp.z * 0.40 - t * 0.72) * 0.28;
                float w3 = sin(wp.x * 0.85 - wp.z * 0.74 + t * 1.25) * 0.17;
                float w4 = cos(wp.x * 1.25 + wp.z * 1.05 + t * 1.55) * 0.10;
                wp.y += (w1 + w2 + w3 + w4) * swellAmp * rimFactor;

                float distY; float2 distG; float distE;
                EvalWaterDisturbance(wp.xz, distY, distG, distE);
                float wakeY = distY * 1.05 * smoothstep(0.0, 0.20, rimFactor + 0.15);
                wp.y += wakeY;

                o.posWS = wp;
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.positionCS = TransformWorldToHClip(wp);
                o.maskB = input.uv1;
                o.wakeInfo = float2(distE, wakeY);
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float3 posWS = input.posWS;
                float3 camPos = GetCameraPositionWS();
                float3 viewVec = camPos - posWS;
                float camDist = length(viewVec);
                float3 viewDir = viewVec / max(camDist, 1e-4);
                float3 rayDirWS = -viewDir;
                float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);

                // Accurate API-agnostic vertical water column depth matching Godot geom_depth
                float rawSceneDepth = SampleSceneDepth(screenUV);
                float sceneEyeZ = LinearEyeDepth(rawSceneDepth, _ZBufferParams);
                float waterEyeZ = LinearEyeDepth(input.positionCS.z, _ZBufferParams);
                float rayDepth = max(sceneEyeZ - waterEyeZ, 0.0);
                float cosFwd = max(dot(rayDirWS, GetViewForwardDir()), 0.10);
                float geomDepth = (rayDepth > 0.01 && rayDepth < 35.0)
                    ? clamp((rayDepth / cosFwd) * max(-rayDirWS.y, 0.08), 0.0, 12.0)
                    : clamp(rayDepth * max(abs(viewDir.y), 0.30), 0.0, 12.0);
                if (geomDepth <= 0.001) discard;
                float waterDepth = max(geomDepth, 0.0);

                float isNoon = step(_Stage8WeatherMode, 0.5);
                float isAurora = step(1.5, _Stage8WeatherMode);
                float isRain = saturate(1.0 - isNoon - isAurora);

                float t = (_Stage8RainMotionActive < 0.5) ? 4.35 : _Stage8PuddleTime;
                float capFade = 1.0 - smoothstep(65.0, 155.0, camDist);
                float2 capGrad = EvalPhysicalWaveSlope(posWS.xz, t) * (0.26 * capFade * _WaveScale);

                float shelter = Stage8SampleRainShelter(posWS);
                float rainOcc = 1.0 - shelter;
                float rEff = saturate(_Stage8RainIntensity) * rainOcc;
                float2 rainGrad = 0.0;
                if (rEff > 0.02 && camDist < 98.0)
                {
                    float rt = _Stage8RippleTime;
                    float rFade = 1.0 - smoothstep(42.0, 96.0, camDist);
                    float2 g1 = EvalRainRippleOctave(posWS.xz, rt, 0.85, 0.72, 34.0, 137u);
                    float2 g2 = 0.0;
                    if (camDist < 54.0)
                    {
                        float oct2Fade = 0.65 * (1.0 - smoothstep(28.0, 54.0, camDist));
                        g2 = EvalRainRippleOctave(posWS.xz + float2(3.7, -2.1), rt + 0.43, 1.75, 0.78, 44.0, 193u) * oct2Fade;
                    }
                    rainGrad = (g1 + g2) * (2.25 * rEff * rFade);
                }

                // Pure faceted low-poly ripples: NO per-pixel smooth rings; rely 100% on displaced triangle flatN
                float wakeEnergy = input.wakeInfo.x;
                float wakeDispY = input.wakeInfo.y;
                float wakeFac = saturate(wakeEnergy * 1.45);

                float3 rawCross = cross(ddx(posWS), ddy(posWS));
                float3 flatN = dot(rawCross, rawCross) > 1e-10 ? normalize(rawCross) : float3(0.0, 1.0, 0.0);
                if (flatN.y < 0.0) flatN = -flatN;
                float facetMix = lerp(lerp(0.28, 0.16, rEff), 0.98, wakeFac);
                float3 smoothGeoN = SafeNormalize(lerp(float3(0.0, 1.0, 0.0), flatN, facetMix));
                float3 wn = SafeNormalize(smoothGeoN + float3(-(capGrad.x * (1.0 - wakeFac * 0.85) + rainGrad.x), 0.0, -(capGrad.y * (1.0 - wakeFac * 0.85) + rainGrad.y)));

                // Snell refraction into clear desert oasis water (zero shoreline offset at depth=0)
                float2 refrUV = clamp(screenUV + wn.xz * 0.022 * clamp(waterDepth, 0.0, 2.0) * smoothstep(0.0, 0.14, waterDepth), 0.002, 0.998);
                float3 bedCol = SampleSceneColor(refrUV);

                // Physical light-driven Beer-Lambert spectral absorption & volume scatter (Godot v13r1301 parity)
                Light sun = GetMainLight(TransformWorldToShadowCoord(posWS));
                float3 lDir = SafeNormalize(sun.direction);
                float3 skyAmb = max(SampleSH(float3(0.0, 1.0, 0.0)), float3(0.015, 0.015, 0.015));
                float3 sunIrrad = sun.color * max(lDir.y, 0.0) * (1.0 - _Stage8RainIntensity * 0.90);
                float3 totalIrrad = sunIrrad * 0.18 + skyAmb * 0.36;

                float3 sigmaA = float3(0.72, 0.27, 0.26);
                float3 sigmaS = float3(0.012, 0.036, 0.034);
                float3 sigmaT = sigmaA + sigmaS;
                float3 transmittance = exp(-waterDepth * sigmaT);
                float facetSc = lerp(0.92 + saturate(dot(flatN, lDir)) * 0.16,
                                     0.96 + saturate(dot(flatN, SafeNormalize(_Stage8SkyBreakDir))) * 0.08, rEff);
                float3 volScatter = totalIrrad * (sigmaS / sigmaT) * (1.0 - transmittance) * facetSc;
                float3 refractedBody = bedCol * transmittance + volScatter;

                // Dielectric water Schlick Fresnel (IOR 1.333 -> F0=0.020) + border-safe planar reflection
                float cosV = saturate(dot(wn, viewDir));
                float fresnel = 0.020 + 0.980 * pow(1.0 - cosV, 5.0);

                float3 reflCol = skyAmb * 0.35;
                if (_Stage8PlanarValid > 0.5)
                {
                    float4 baseClip = mul(_Stage8PlanarVP, float4(posWS, 1.0));
                    float2 baseUV = baseClip.xy / max(baseClip.w, 1e-4) * 0.5 + 0.5;
                    float edgeSafe = saturate(min(min(baseUV.x, 1.0 - baseUV.x), min(baseUV.y, 1.0 - baseUV.y)) * 10.0);
                    float reflPerturb = lerp(0.10, 0.95, saturate(waterDepth * 0.55)) * edgeSafe * (1.0 + wakeFac * 1.35);
                    float3 perturbedWS = posWS + float3(wn.x * reflPerturb, 0.0, wn.z * reflPerturb);
                    float4 rClip = mul(_Stage8PlanarVP, float4(perturbedWS, 1.0));
                    float2 rUV = clamp(rClip.xy / max(rClip.w, 1e-4) * 0.5 + 0.5, float2(0.003, 0.003), float2(0.997, 0.997));
                    if (wakeFac > 0.03)
                    {
                        float bRad = wakeFac * 0.018;
                        float3 rc0 = SAMPLE_TEXTURE2D(_Stage8PlanarReflTex, sampler_Stage8PlanarReflTex, rUV).rgb;
                        float3 rc1 = SAMPLE_TEXTURE2D(_Stage8PlanarReflTex, sampler_Stage8PlanarReflTex, clamp(rUV + float2(bRad, bRad * 0.7), 0.003, 0.997)).rgb;
                        float3 rc2 = SAMPLE_TEXTURE2D(_Stage8PlanarReflTex, sampler_Stage8PlanarReflTex, clamp(rUV + float2(-bRad, bRad * 0.7), 0.003, 0.997)).rgb;
                        float3 rc3 = SAMPLE_TEXTURE2D(_Stage8PlanarReflTex, sampler_Stage8PlanarReflTex, clamp(rUV + float2(bRad * 0.7, -bRad), 0.003, 0.997)).rgb;
                        float3 rc4 = SAMPLE_TEXTURE2D(_Stage8PlanarReflTex, sampler_Stage8PlanarReflTex, clamp(rUV + float2(-bRad * 0.7, -bRad), 0.003, 0.997)).rgb;
                        reflCol = (rc0 * 0.28 + (rc1 + rc2 + rc3 + rc4) * 0.18) * _ReflBoost;
                    }
                    else
                    {
                        reflCol = SAMPLE_TEXTURE2D(_Stage8PlanarReflTex, sampler_Stage8PlanarReflTex, rUV).rgb * _ReflBoost;
                    }
                }

                float shoreFeather = smoothstep(0.04, 0.48, waterDepth);
                float ripTilt = dot(rainGrad, normalize(viewDir.xz + float2(1e-4, 0.0)));
                float ripEnergy = length(rainGrad);
                reflCol *= (1.0 + clamp(ripTilt * 0.95, -0.32, 0.50));
                float facetSlope = 1.0 - saturate(flatN.y);
                float wakeFoam = smoothstep(0.025, 0.14, facetSlope) * smoothstep(0.05, 0.35, wakeFac);
                float3 ripCrestGlint = skyAmb * clamp(ripEnergy * 0.48, 0.0, 0.26) * shoreFeather + float3(0.84, 0.90, 0.94) * (wakeFoam * 0.18);

                float reflW = fresnel * lerp(0.35, 1.0, shoreFeather);
                float rainReflW = clamp(fresnel * 1.55 + 0.14, 0.18, 0.92) * lerp(0.45, 1.0, shoreFeather);
                float auroraReflW = clamp(fresnel * 1.45, 0.03, 0.88) * lerp(0.45, 1.0, shoreFeather);
                reflW = lerp(reflW, rainReflW, isRain);
                reflW = lerp(reflW, auroraReflW, isAurora);
                reflCol *= lerp(1.0, 1.25, isAurora);

                // Crisp Noon sun glints ONLY (strictly ZERO solar spotlight disc in Rain!)
                float3 halfV = SafeNormalize(lDir + viewDir);
                float sunDryVis = smoothstep(0.25, 0.0, _Stage8RainIntensity) * (1.0 - isAurora);
                float specGlint = pow(max(dot(wn, halfV), 0.0), 360.0) * sunDryVis * sun.shadowAttenuation;
                float3 sunGlint = sun.color * (specGlint * fresnel * 3.4);

                // Broad soft overcast cloud-break sheen in Rain
                float3 breakHalf = SafeNormalize(SafeNormalize(_Stage8SkyBreakDir) + viewDir);
                float breakGlint = pow(max(dot(wn, breakHalf), 0.0), 6.0) * max(isRain, _Stage8RainIntensity) * rainOcc * clamp(fresnel * 1.4, 0.04, 0.65) * shoreFeather;
                float3 breakShimmer = skyAmb * breakGlint * 0.28;

                // Subtle continuous rain-impact surface atomized spray sheen hugging the lake
                float grazing = pow(1.0 - cosV, 2.4);
                float spDens = saturate(0.5 + 0.5 * sin(posWS.x * 0.8 + posWS.z * 0.7 - t * 2.1) * cos(posWS.x * 1.3 - posWS.z * 1.1 + t * 1.7));
                float surfSpray = saturate(_Stage8RainIntensity * rainOcc * shoreFeather * (0.018 + grazing * 0.065) * lerp(0.65, 1.35, spDens));
                float3 sprayCol = skyAmb * 0.62;

                float3 waterRadiance = lerp(
                    lerp(refractedBody, reflCol, reflW) + sunGlint * shoreFeather + breakShimmer + ripCrestGlint,
                    sprayCol,
                    surfSpray * isRain
                );
                float shoreAlpha = smoothstep(0.002, 0.048, waterDepth) * smoothstep(0.0, 0.14, input.maskB.y);
                return half4(clamp(waterRadiance, 0.001, 2.4), saturate(shoreAlpha));
            }
            ENDHLSL
        }
    }
}
