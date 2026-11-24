Shader "Stage8F/VolumetricFog"
{
    Properties
    {
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

        float _Stage8VolFogEnabled;
        float _Stage8RainIntensity;
        float _Stage8RainMotionActive;
        float4 _Stage8VolFogParams;    // x=density, y=maxDist, z=anisotropy, w=steps
        float4 _Stage8VolFogColor;     // rgb=scatter tint, a=sunScatterEnergy
        float4 _Stage8GroundFogParams; // x=groundDensity, y=heightFalloffY, z=baseHeightY, w=horizonHaze
        float4 _Stage8GroundFogColor;  // rgb=ground fog albedo, a=skyAffect
        float4 _Stage8DepthFogParams;  // x=density, y=beginDist, z=endDist (>0 -> Depth mode, <=0 -> Exp mode), w=curve
        float4 _Stage8DepthFogColor;   // rgb=fog tint * energy, a=fogSkyAffect
        float4 _Stage8HorizonFogColor; // rgb=exact linear sky horizon color, a=horizon dissolve strength
        float4 _Stage8FogHeadlightPosL;
        float4 _Stage8FogHeadlightDir;
        float4 _Stage8FogHeadlightPosR;
        float4 _Stage8FogEmissivePos;  // xyz=lookdev emissive ball, w=nightLightStrength

        float3 _Stage8FogCamPos;
        float4x4 _Stage8FogInvVP;
        float3 _Stage8FogSunDir;
        float3 _Stage8FogSunColor;

        float HgPhase(float cosTheta, float g)
        {
            float g2 = g * g;
            return (1.0 - g2) / (4.0 * PI * pow(max(0.05, 1.0 + g2 - 2.0 * g * cosTheta), 1.5));
        }

        float InterleavedGradientNoise(float2 pix)
        {
            return frac(52.9829189 * frac(dot(pix, float2(0.06711056, 0.00583715))));
        }

        half4 FragRaymarch(Varyings input) : SV_Target
        {
            float2 uv = input.texcoord.xy;
            float rawDepth = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, uv, 0).r;

            #if UNITY_REVERSED_Z
            bool isSky = rawDepth <= 1e-5;
            #else
            bool isSky = rawDepth >= 0.99999;
            #endif

            // Reconstruct far-plane world ray or surface world pos (invVP already accounts for GPU projection Y-flip)
            float3 targetWS = ComputeWorldSpacePosition(uv, isSky ? (UNITY_REVERSED_Z ? 0.001 : 0.999) : rawDepth, _Stage8FogInvVP);

            float3 rayVec = targetWS - _Stage8FogCamPos;
            float sceneDist = isSky ? _Stage8VolFogParams.y : length(rayVec);
            float3 rayDir = rayVec / max(length(rayVec), 1e-4);

            float maxDist = isSky ? min(_Stage8VolFogParams.y, lerp(_Stage8VolFogParams.y, 180.0, smoothstep(0.0, 0.16, max(0.0, rayDir.y)))) : min(sceneDist, _Stage8VolFogParams.y);
            if (maxDist <= 0.5)
                return half4(0, 0, 0, 1);

            int steps = clamp((int)_Stage8VolFogParams.w, 8, 28);
            float dt = maxDist / (float)steps;
            float jitter = InterleavedGradientNoise(input.positionCS.xy);

            float3 sunDir = normalize(_Stage8FogSunDir);
            float sunCos = dot(rayDir, sunDir);
            float sunPhase = min(HgPhase(sunCos, _Stage8VolFogParams.z), 0.82);

            float skyElevationClear = isSky ? exp(-max(0.0, rayDir.y) * 9.5) : 1.0;
            float volDens = _Stage8VolFogParams.x * (isSky ? lerp(0.10, 1.0, skyElevationClear) : 1.0);
            float groundDens = _Stage8GroundFogParams.x;
            float hScale = max(1.0, _Stage8GroundFogParams.y);
            float hBase = _Stage8GroundFogParams.z;
            float nightStrength = _Stage8FogEmissivePos.w;
            float rainMistActive = saturate(_Stage8RainIntensity) * _Stage8RainMotionActive;

            float3 accumScatter = 0.0;
            float transmittance = 1.0;

            for (int i = 0; i < steps; i++)
            {
                float stepOffset = isSky ? (0.5 + (jitter - 0.5) * 0.28) : jitter;
                float t = (i + stepOffset) * dt;
                if (t > maxDist) break;
                if (!isSky && t >= sceneDist - 0.15) break;
                float3 p = _Stage8FogCamPos + rayDir * t;

                float hRel = max(0.0, p.y - hBase);
                float groundFactor = exp(-hRel / hScale);
                float rainMistFactor = exp(-hRel / 3.2) * rainMistActive * smoothstep(2.0, 12.0, t);
                float localDensity = volDens + groundDens * groundFactor + 0.0038 * rainMistFactor;
                if (localDensity <= 1e-6) continue;

                // Real shadow cascade lookup for authentic sun volumetric shafts (Zero fake beam meshes)
                float shadow = 1.0;
                #if defined(_MAIN_LIGHT_SHADOWS_CASCADE) || defined(_MAIN_LIGHT_SHADOWS)
                if (t < 240.0 && _Stage8VolFogColor.a > 0.01)
                {
                    float4 sc = TransformWorldToShadowCoord(p);
                    shadow = lerp(MainLightRealtimeShadow(sc), 1.0, smoothstep(180.0, 240.0, t));
                }
                #endif

                float nearSunFade = smoothstep(18.0, 95.0, t);
                float3 rainMistScatter = _Stage8GroundFogColor.rgb * (rainMistFactor * 0.42);
                float3 stepLight = _Stage8VolFogColor.rgb * 0.42
                    + _Stage8GroundFogColor.rgb * groundFactor * 0.58
                    + rainMistScatter
                    + _Stage8FogSunColor * (_Stage8VolFogColor.a * sunPhase * shadow * 0.65 * nearSunFade);

                // Nighttime forward-scattered volumetric pool from Hero Tank headlights & Look-Dev Emissive ball
                if (nightStrength > 0.05 && t < 160.0)
                {
                    float3 toHeadL = p - _Stage8FogHeadlightPosL.xyz;
                    float dL = length(toHeadL);
                    if (dL < 55.0)
                    {
                        float3 hlDir = normalize(_Stage8FogHeadlightDir.xyz);
                        float coneL = smoothstep(0.62, 0.94, dot(toHeadL / max(dL, 1e-3), hlDir));
                        float attL = coneL * smoothstep(0.45, 1.85, dL) / (1.0 + dL * dL * 0.045);
                        float phL = min(HgPhase(dot(rayDir, -toHeadL / max(dL, 1e-3)), 0.58), 0.82);
                        stepLight += float3(1.0, 0.92, 0.72) * min(attL * phL * nightStrength * 22.0, 1.1);
                    }
                    float3 toHeadR = p - _Stage8FogHeadlightPosR.xyz;
                    float dR = length(toHeadR);
                    if (dR < 55.0)
                    {
                        float3 hlDir = normalize(_Stage8FogHeadlightDir.xyz);
                        float coneR = smoothstep(0.62, 0.94, dot(toHeadR / max(dR, 1e-3), hlDir));
                        float attR = coneR * smoothstep(0.45, 1.85, dR) / (1.0 + dR * dR * 0.045);
                        float phR = min(HgPhase(dot(rayDir, -toHeadR / max(dR, 1e-3)), 0.58), 0.82);
                        stepLight += float3(1.0, 0.92, 0.72) * min(attR * phR * nightStrength * 22.0, 1.1);
                    }
                    float3 toEm = p - _Stage8FogEmissivePos.xyz;
                    float dEm = length(toEm);
                    if (dEm < 24.0)
                    {
                        float attEm = smoothstep(0.35, 1.2, dEm) / (1.0 + dEm * dEm * 0.14);
                        stepLight += float3(1.0, 0.74, 0.34) * min(attEm * nightStrength * 5.2, 0.9);
                    }
                }

                float ext = localDensity * dt;
                float stepT = exp(-ext);
                float3 integ = stepLight * (1.0 - stepT);
                accumScatter += transmittance * integ;
                transmittance *= stepT;
                if (transmittance < 0.03) break;
            }

            // Godot-exact atmospheric depth / exponential fog + skyHorizon feathering
            float fogSkyAffect = saturate(_Stage8DepthFogColor.a);
            float skyHorizonFeather = 1.0 - smoothstep(0.0, 0.22, max(0.0, rayDir.y));
            float depthAlpha = 0.0;

            if (_Stage8DepthFogParams.x > 1e-5)
            {
                if (_Stage8DepthFogParams.z > _Stage8DepthFogParams.y + 1.0)
                {
                    float effD = isSky ? _Stage8DepthFogParams.z : sceneDist;
                    float dT = saturate((effD - _Stage8DepthFogParams.y) / (_Stage8DepthFogParams.z - _Stage8DepthFogParams.y));
                    depthAlpha = pow(dT, max(_Stage8DepthFogParams.w, 0.05)) * saturate(_Stage8DepthFogParams.x);
                }
                else
                {
                    float effD = isSky ? 1400.0 : max(0.0, sceneDist - _Stage8DepthFogParams.y);
                    depthAlpha = saturate(1.0 - exp(-effD * _Stage8DepthFogParams.x));
                }
                if (isSky)
                    depthAlpha *= fogSkyAffect * skyHorizonFeather;
            }
            else
            {
                float startHaze = _Stage8GroundFogParams.w;
                float effDist = isSky ? max(sceneDist, 1400.0) : sceneDist;
                if (effDist > startHaze && skyElevationClear > 0.01)
                {
                    float hazeSpan = max(0.0, effDist - startHaze);
                    float skyHBlend = lerp(1.0, _Stage8GroundFogColor.a, smoothstep(0.005, 0.10, max(0.0, rayDir.y)));
                    float skyScale = isSky ? (skyHBlend * skyElevationClear * (nightStrength > 0.05 ? 0.25 : 1.0)) : 1.0;
                    depthAlpha = saturate(1.0 - exp(-hazeSpan * _Stage8VolFogParams.x * 1.15)) * skyScale * 0.62;
                }
            }

            // Seamless horizon dissolution: dissolves far desert floor (680..2200m) and sky horizon lip into exact skybox y=0 tint
            float horizonStr = saturate(_Stage8HorizonFogColor.a);
            float terrainHorizonDissolve = isSky ? 0.0 : smoothstep(680.0, 2200.0, sceneDist) * horizonStr;
            float skyHorizonBand = isSky ? ((1.0 - smoothstep(0.0, 0.075, max(0.0, rayDir.y))) * horizonStr * lerp(0.55, 0.78, step(0.05, nightStrength))) : 0.0;

            float3 fogCol = (_Stage8DepthFogParams.x > 1e-5) ? _Stage8DepthFogColor.rgb : _Stage8VolFogColor.rgb;
            float sunHalo = saturate(sunCos * 0.5 + 0.5);
            fogCol = lerp(fogCol, fogCol + _Stage8FogSunColor * 0.10, sunHalo * 0.24);

            float outAlpha = max(depthAlpha, max(terrainHorizonDissolve, skyHorizonBand));
            if (outAlpha > 1e-4)
            {
                float hBlend = saturate(max(terrainHorizonDissolve, skyHorizonBand) / max(outAlpha, 1e-4));
                float3 mergedFog = lerp(fogCol, _Stage8HorizonFogColor.rgb, hBlend);
                accumScatter = accumScatter * (1.0 - outAlpha) + mergedFog * outAlpha;
                transmittance *= (1.0 - outAlpha);
            }

            return half4(accumScatter, saturate(transmittance));
        }

        half4 FragComposite(Varyings input) : SV_Target
        {
            half4 fog = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, input.texcoord.xy);
            return fog;
        }
        ENDHLSL

        Pass
        {
            Name "RaymarchFog"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragRaymarch
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            ENDHLSL
        }

        Pass
        {
            Name "CompositeFog"
            Blend One SrcAlpha
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragComposite
            ENDHLSL
        }
    }
}
