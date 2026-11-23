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
        float4 _Stage8VolFogParams;    // x=density, y=maxDist, z=anisotropy, w=steps
        float4 _Stage8VolFogColor;     // rgb=scatter tint, a=sunScatterEnergy
        float4 _Stage8GroundFogParams; // x=groundDensity, y=heightFalloffY, z=baseHeightY, w=horizonHaze
        float4 _Stage8GroundFogColor;  // rgb=ground fog albedo, a=skyAffect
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
            float sunPhase = HgPhase(sunCos, _Stage8VolFogParams.z);

            float skyElevationClear = isSky ? (1.0 - smoothstep(0.01, 0.14, max(0.0, rayDir.y))) : 1.0;
            float volDens = _Stage8VolFogParams.x * (isSky ? lerp(0.15, 1.0, skyElevationClear) : 1.0);
            float groundDens = _Stage8GroundFogParams.x;
            float hScale = max(1.0, _Stage8GroundFogParams.y);
            float hBase = _Stage8GroundFogParams.z;
            float nightStrength = _Stage8FogEmissivePos.w;

            float3 accumScatter = 0.0;
            float transmittance = 1.0;

            for (int i = 0; i < steps; i++)
            {
                float t = (i + jitter) * dt;
                if (t > maxDist) break;
                float3 p = _Stage8FogCamPos + rayDir * t;

                float hRel = max(0.0, p.y - hBase);
                float groundFactor = exp(-hRel / hScale);
                float localDensity = volDens + groundDens * groundFactor;
                if (localDensity <= 1e-6) continue;

                // Real shadow cascade lookup for authentic sun volumetric shafts (Zero fake beam meshes)
                float shadow = 1.0;
                #if defined(_MAIN_LIGHT_SHADOWS_CASCADE) || defined(_MAIN_LIGHT_SHADOWS)
                if (t < 240.0 && _Stage8VolFogColor.a > 0.01)
                {
                    float4 sc = TransformWorldToShadowCoord(p);
                    shadow = MainLightRealtimeShadow(sc);
                }
                #endif

                float3 stepLight = _Stage8VolFogColor.rgb * 0.42
                    + _Stage8GroundFogColor.rgb * groundFactor * 0.58
                    + _Stage8FogSunColor * (_Stage8VolFogColor.a * sunPhase * shadow * 0.65);

                // Nighttime forward-scattered volumetric pool from Hero Tank headlights & Look-Dev Emissive ball
                if (nightStrength > 0.05 && t < 160.0)
                {
                    float3 toHeadL = p - _Stage8FogHeadlightPosL.xyz;
                    float dL = length(toHeadL);
                    if (dL < 55.0)
                    {
                        float3 hlDir = normalize(_Stage8FogHeadlightDir.xyz);
                        float coneL = smoothstep(0.62, 0.94, dot(toHeadL / max(dL, 1e-3), hlDir));
                        float attL = coneL / (1.0 + dL * dL * 0.045);
                        float phL = HgPhase(dot(rayDir, -toHeadL / max(dL, 1e-3)), 0.58);
                        stepLight += float3(1.0, 0.92, 0.72) * (attL * phL * nightStrength * 28.0);
                    }
                    float3 toHeadR = p - _Stage8FogHeadlightPosR.xyz;
                    float dR = length(toHeadR);
                    if (dR < 55.0)
                    {
                        float3 hlDir = normalize(_Stage8FogHeadlightDir.xyz);
                        float coneR = smoothstep(0.62, 0.94, dot(toHeadR / max(dR, 1e-3), hlDir));
                        float attR = coneR / (1.0 + dR * dR * 0.045);
                        float phR = HgPhase(dot(rayDir, -toHeadR / max(dR, 1e-3)), 0.58);
                        stepLight += float3(1.0, 0.92, 0.72) * (attR * phR * nightStrength * 28.0);
                    }
                    float3 toEm = p - _Stage8FogEmissivePos.xyz;
                    float dEm = length(toEm);
                    if (dEm < 24.0)
                    {
                        float attEm = 1.0 / (1.0 + dEm * dEm * 0.14);
                        stepLight += float3(0.45, 0.85, 1.0) * (attEm * nightStrength * 6.5);
                    }
                }

                float ext = localDensity * dt;
                float stepT = exp(-ext);
                float3 integ = stepLight * (1.0 - stepT);
                accumScatter += transmittance * integ;
                transmittance *= stepT;
                if (transmittance < 0.03) break;
            }

            // Distance aerial haze beyond raymarch window (mild horizon blend, keep upper azure/aurora sky crystal clear)
            float startHaze = _Stage8GroundFogParams.w;
            if (sceneDist > startHaze && skyElevationClear > 0.01)
            {
                float hazeSpan = max(0.0, sceneDist - startHaze);
                float skyScale = isSky ? (_Stage8GroundFogColor.a * skyElevationClear) : 1.0;
                float hazeAlpha = saturate(1.0 - exp(-hazeSpan * _Stage8VolFogParams.x * 1.15)) * skyScale * 0.68;
                float3 hazeCol = lerp(_Stage8VolFogColor.rgb, _Stage8FogSunColor * 0.45 + _Stage8VolFogColor.rgb * 0.65, saturate(sunCos * 0.5 + 0.5) * 0.35);
                accumScatter = lerp(accumScatter, hazeCol * (1.0 - transmittance * (1.0 - hazeAlpha)), hazeAlpha);
                transmittance *= (1.0 - hazeAlpha);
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
