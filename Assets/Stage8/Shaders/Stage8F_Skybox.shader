Shader "Stage8F/Skybox"
{
    Properties
    {
        _SkyZenith ("Sky Zenith", Color) = (0.14, 0.36, 0.72, 1)
        _SkyMid ("Sky Mid", Color) = (0.30, 0.56, 0.86, 1)
        _SkyHorizon ("Sky Horizon", Color) = (0.74, 0.82, 0.90, 1)
        _SkyGround ("Sky Ground", Color) = (0.48, 0.40, 0.32, 1)
        _CloudCoverage ("Cloud Coverage", Range(0, 1)) = 0.22
        _AuroraIntensity ("Aurora Intensity", Range(0, 2)) = 0.0
        _SunDiscStrength ("Sun Disc Strength", Range(0, 2)) = 1.0
        _SkyExposure ("Sky Exposure", Range(0.1, 3)) = 1.0
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            float4 _SkyZenith;
            float4 _SkyMid;
            float4 _SkyHorizon;
            float4 _SkyGround;
            float _CloudCoverage;
            float _AuroraIntensity;
            float _SunDiscStrength;
            float _SkyExposure;

            float _Stage8RainIntensity;
            float _Stage8WeatherMode;
            float4 _Stage8SkyBreakDir;
            float _Stage8AuroraTime;
            float _Stage8LightningFlash;
            float4 _Stage8BoltCloudDirs[4];

            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings { float4 posCS : SV_POSITION; float3 dirWS : TEXCOORD0; };

            uint3 SkyPcg3dU(uint3 v)
            {
                v = v * 1664525u + 1013904223u;
                v.x += v.y * v.z;
                v.y += v.z * v.x;
                v.z += v.x * v.y;
                v ^= v >> 16u;
                v.x += v.y * v.z;
                v.y += v.z * v.x;
                v.z += v.x * v.y;
                return v;
            }

            float SkyHash21(float2 p)
            {
                uint3 u = uint3((uint)((int)floor(p.x) + 8192), (uint)((int)floor(p.y) + 8192), 19u);
                return (float)SkyPcg3dU(u).x * (1.0 / 4294967295.0);
            }

            float SkyNoise2(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                return lerp(
                    lerp(SkyHash21(i), SkyHash21(i + float2(1.0, 0.0)), u.x),
                    lerp(SkyHash21(i + float2(0.0, 1.0)), SkyHash21(i + float2(1.0, 1.0)), u.x),
                    u.y
                );
            }

            float SkyFbm4(float2 p)
            {
                float v = 0.0;
                float a = 0.5;
                float2x2 rot = float2x2(0.86, -0.50, 0.50, 0.86);
                for (int i = 0; i < 4; i++)
                {
                    v += a * SkyNoise2(p);
                    p = mul(rot, p) * 2.07;
                    a *= 0.5;
                }
                return v;
            }

            float3 EvalSkyNoon(float3 dir, float y, float3 sunDir)
            {
                float tMid = smoothstep(0.0, 0.24, max(y, 0.0));
                float tTop = smoothstep(0.16, 0.72, max(y, 0.0));
                float3 skyCol = lerp(_SkyHorizon.rgb, _SkyMid.rgb, tMid);
                skyCol = lerp(skyCol, _SkyZenith.rgb, tTop);

                float hazeBand = 1.0 - smoothstep(0.0, 0.11, max(y, 0.0));
                skyCol = lerp(skyCol, _SkyHorizon.rgb, hazeBand * 0.35);

                float3 lowerCol = lerp(_SkyHorizon.rgb, _SkyGround.rgb, smoothstep(-0.015, -0.28, y));
                float3 col = lerp(lowerCol, skyCol, smoothstep(-0.035, 0.045, y));

                float cosTheta = max(dot(dir, sunDir), 0.0);
                float disc = smoothstep(0.9992, 0.99975, cosTheta);
                float haloStr = 0.38 * _SunDiscStrength;
                float innerGlow = pow(cosTheta, 84.0) * 0.75 * haloStr;
                float outerGlow = pow(cosTheta, 7.0) * 0.14 * haloStr;
                float upMask = smoothstep(-0.03, 0.08, y);
                col += float3(1.0, 0.97, 0.88) * (disc * 3.0 * _SunDiscStrength + innerGlow) * upMask;
                col += float3(0.90, 0.94, 0.99) * outerGlow * upMask;

                if (y > 0.01 && _CloudCoverage > 0.01)
                {
                    float2 cuv = dir.xz / (y + 0.20);
                    float2 st = float2(cuv.x * 0.62 + cuv.y * 0.18, cuv.y * 1.15 - cuv.x * 0.14);
                    float warp = SkyFbm4(st * 0.70 + float2(3.1, 1.7));
                    float puffs = SkyFbm4(st * 1.85 + float2(warp * 1.4, -warp * 1.1));
                    float fine = SkyFbm4(st * 4.90 - float2(warp * 1.0, 2.3));
                    float rawC = puffs * 0.62 + fine * 0.38;
                    float cNorm = saturate((rawC - 0.30) / 0.42);
                    float thresh = lerp(0.88, 0.22, saturate(_CloudCoverage));
                    float dens = smoothstep(thresh - 0.08, thresh + 0.10, cNorm);

                    float2 sunOff = normalize(sunDir.xz + float2(0.001, 0.001)) * 0.08;
                    float puffsLit = SkyFbm4((st + sunOff) * 1.85 + float2(warp * 1.4, -warp * 1.1));
                    float litEdge = smoothstep(-0.05, 0.06, rawC - puffsLit);
                    float3 cloudLit = float3(1.0, 0.99, 0.97) * (1.02 + pow(cosTheta, 6.0) * 0.16);
                    float3 cloudShadow = lerp(_SkyMid.rgb, float3(0.68, 0.75, 0.84), 0.72);
                    float3 cloudCol = lerp(cloudShadow, cloudLit, saturate(0.48 + litEdge * 0.52));
                    float hfade = smoothstep(0.02, 0.09, y) * (1.0 - smoothstep(0.44, 0.86, y));
                    col = lerp(col, cloudCol, dens * hfade * 0.88);
                }
                return col;
            }

            float3 EvalSkyRain(float3 dir, float y)
            {
                float3 darkStorm = float3(0.036, 0.048, 0.068);
                float3 midStorm = float3(0.125, 0.155, 0.195);
                float3 horizonMist = float3(0.28, 0.33, 0.39);

                float3 skyCol = lerp(horizonMist, midStorm, smoothstep(0.01, 0.16, max(y, 0.0)));
                skyCol = lerp(skyCol, darkStorm, smoothstep(0.15, 0.50, max(y, 0.0)));

                if (y > -0.04)
                {
                    float2 cuv = dir.xz / (max(y, 0.0) + 0.17);
                    float2 st = float2(cuv.x * 0.74 - cuv.y * 0.24, cuv.y * 1.08 + cuv.x * 0.20);
                    float w = SkyFbm4(st * 0.68 + float2(5.3, 2.1));
                    float baseC = SkyFbm4(st * 1.85 + float2(w * 2.1, -w * 1.4));
                    float billow = SkyFbm4(st * 4.40 - float2(w * 1.2, 3.7));
                    float stormD = smoothstep(0.24, 0.72, baseC * 0.62 + billow * 0.38) * clamp(_CloudCoverage * 1.15, 0.2, 1.0);

                    float3 breakDir = (dot(_Stage8SkyBreakDir.xyz, _Stage8SkyBreakDir.xyz) > 0.01)
                        ? normalize(float3(_Stage8SkyBreakDir.x, _Stage8SkyBreakDir.y, -_Stage8SkyBreakDir.z))
                        : normalize(float3(0.42, 0.56, -0.71));
                    float breakDot = max(dot(dir, breakDir), 0.0);
                    float silverRim = smoothstep(0.38, 0.78, billow) * pow(breakDot, 2.5);

                    float3 thunderBase = float3(0.024, 0.032, 0.046);
                    float3 silverCloud = float3(0.72, 0.78, 0.86);
                    float3 cloudC = lerp(thunderBase, silverCloud, silverRim * 0.90);

                    float sheetGlow = 0.0;
                    [unroll]
                    for (int bi = 0; bi < 4; bi++)
                    {
                        float4 b = _Stage8BoltCloudDirs[bi];
                        if (b.w > 0.001)
                        {
                            float3 bGd = normalize(float3(b.x, b.y, -b.z));
                            float bDot = max(dot(dir, bGd), 0.0);
                            sheetGlow += pow(bDot, 3.2) * b.w;
                        }
                    }

                    cloudC += float3(0.45, 0.65, 1.0) * _Stage8LightningFlash * (0.28 + 0.72 * billow) * smoothstep(0.01, 0.35, y);
                    cloudC += float3(0.48, 0.68, 1.0) * sheetGlow * (0.35 + 0.65 * billow) * smoothstep(0.01, 0.32, y);
                    skyCol = lerp(skyCol, cloudC, stormD * 0.88 * smoothstep(0.03, 0.18, y));
                    skyCol += float3(0.22, 0.34, 0.56) * _Stage8LightningFlash * smoothstep(-0.02, 0.25, y) * 0.45;
                    skyCol += float3(0.32, 0.46, 0.82) * sheetGlow * (0.45 + 0.55 * billow) * smoothstep(-0.02, 0.28, y) * 0.55;

                    float gap = smoothstep(0.58, 0.22, baseC);
                    float breakCore = pow(breakDot, 20.0);
                    float breakHalo = pow(breakDot, 5.5);
                    skyCol += float3(0.94, 0.97, 1.0) * (breakCore * 1.45 + breakHalo * 0.55) * (0.38 + 0.62 * gap) * smoothstep(0.04, 0.18, y);

                    float curtain = SkyFbm4(float2(dir.x * 13.0 + y * 3.4, dir.z * 3.5 - y * 1.8));
                    float hband = smoothstep(-0.08, 0.03, y) * (1.0 - smoothstep(0.05, 0.28, y));
                    skyCol = lerp(skyCol, horizonMist * (0.96 + 0.10 * curtain), hband * (0.45 + 0.22 * curtain) * max(_Stage8RainIntensity, 0.35));
                }

                float3 lowerCol = lerp(horizonMist, float3(0.24, 0.28, 0.33), smoothstep(0.0, -0.20, y));
                return lerp(lowerCol, skyCol, smoothstep(-0.08, 0.06, y));
            }

            float3 EvalSkyAurora(float3 dir, float y)
            {
                float3 zenithNight = float3(0.004, 0.012, 0.042);
                float3 midNight = float3(0.010, 0.032, 0.092);
                float3 horizonNight = float3(0.022, 0.062, 0.148);

                float3 skyCol = lerp(horizonNight, midNight, smoothstep(0.0, 0.18, max(y, 0.0)));
                skyCol = lerp(skyCol, zenithNight, smoothstep(0.15, 0.52, max(y, 0.0)));

                if (y > 0.008)
                {
                    float2 starUV = dir.xz / (y + 0.30) * 125.0;
                    float2 cell = floor(starUV);
                    float2 sub = frac(starUV) - 0.5;
                    float rnd = SkyHash21(cell);
                    if (rnd > 0.976)
                    {
                        float d = length(sub - (float2(SkyHash21(cell + 7.1), SkyHash21(cell + 13.7)) - 0.5) * 0.55);
                        float starB = smoothstep(0.14, 0.02, d) * ((rnd - 0.976) / 0.024);
                        skyCol += float3(0.84, 0.90, 1.0) * starB * 1.40 * smoothstep(0.02, 0.10, y);
                    }

                    float t = _Stage8AuroraTime * 0.42;
                    float northW = smoothstep(0.32, -0.28, dir.z);
                    float2 aUV = float2(dir.x / max(-dir.z + 0.55, 0.25), y);

                    float patch1 = smoothstep(0.36, 0.76, SkyFbm4(float2(aUV.x * 1.50 + 1.2 + t * 0.14, 2.1 + t * 0.06)));
                    float patch2 = smoothstep(0.38, 0.78, SkyFbm4(float2(aUV.x * 1.35 - 2.4 - t * 0.11, 5.7 + t * 0.05)));

                    float fold1 = SkyFbm4(float2(aUV.x * 5.6 + t * 0.24, 1.7 - t * 0.10)) * 2.4;
                    float ray1 = smoothstep(0.24, 0.84, SkyFbm4(float2(aUV.x * 32.0 + fold1 + t * 0.55, aUV.y * 0.42 - t * 0.18))) * (0.28 + 0.72 * pow(0.5 + 0.5 * sin(aUV.x * 92.0 + fold1 * 4.5 + t * 1.35), 1.8));

                    float fold2 = SkyFbm4(float2(aUV.x * 4.8 + 7.1 - t * 0.20, 4.3 + t * 0.09)) * 2.1;
                    float ray2 = smoothstep(0.26, 0.85, SkyFbm4(float2(aUV.x * 26.0 - fold2 - t * 0.45, aUV.y * 0.42 + 3.0 + t * 0.15))) * (0.26 + 0.74 * pow(0.5 + 0.5 * cos(aUV.x * 76.0 - fold2 * 3.8 - t * 1.15), 1.8));

                    float warpX = SkyFbm4(float2(aUV.x * 2.2 + t * 0.18, 9.1)) * 0.055;
                    float curve1 = sin(aUV.x * 3.0 + 0.7 + t * 0.36) * 0.048 + cos(aUV.x * 6.3 - 0.5 - t * 0.48) * 0.020 + warpX;
                    float hRel1 = aUV.y - (0.048 + curve1 + aUV.x * 0.026);
                    float len1 = lerp(34.0, 14.5, ray1);
                    float shape1 = smoothstep(-0.005, 0.007, hRel1) * exp(-max(hRel1, 0.0) * len1);

                    float curve2 = cos(aUV.x * 2.4 - 0.5 - t * 0.30) * 0.052 + sin(aUV.x * 5.2 + 1.1 + t * 0.42) * 0.022 - warpX;
                    float hRel2 = aUV.y - (0.145 + curve2 - aUV.x * 0.020);
                    float len2 = lerp(30.0, 13.0, ray2);
                    float shape2 = smoothstep(-0.005, 0.007, hRel2) * exp(-max(hRel2, 0.0) * len2);

                    float3 emerald = float3(0.02, 1.0, 0.48);
                    float3 teal = float3(0.04, 0.80, 0.68);
                    float3 violet = float3(0.54, 0.14, 0.94);

                    float vg1 = smoothstep(0.040, 0.155, max(hRel1, 0.0));
                    float3 c1 = lerp(emerald, lerp(teal, violet, smoothstep(0.32, 0.78, vg1)), smoothstep(0.12, 0.56, vg1));

                    float vg2 = smoothstep(0.048, 0.165, max(hRel2, 0.0));
                    float3 c2 = lerp(emerald * 1.18, lerp(teal, violet * 1.35, smoothstep(0.34, 0.80, vg2)), smoothstep(0.14, 0.58, vg2));

                    float breathe = 0.88 + 0.12 * sin(t * 1.15);
                    float aPower = max(_AuroraIntensity, (_Stage8WeatherMode >= 1.5) ? 1.0 : 0.0) * breathe;
                    float totalFade = northW * smoothstep(0.010, 0.040, y) * aPower;
                    skyCol += c1 * (shape1 * patch1 * (0.24 + 1.55 * ray1) * 2.25 * totalFade);
                    skyCol += c2 * (shape2 * patch2 * (0.24 + 1.48 * ray2) * 2.15 * totalFade);
                }

                float3 lowerCol = lerp(horizonNight, float3(0.024, 0.042, 0.072), smoothstep(0.0, -0.24, y));
                return lerp(lowerCol, skyCol, smoothstep(-0.04, 0.04, y));
            }

            Varyings vert(Attributes input)
            {
                Varyings o;
                o.posCS = TransformObjectToHClip(input.positionOS.xyz);
                o.dirWS = input.positionOS.xyz;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 d = normalize(i.dirWS);
                // Convert Unity world (+Z mirrored relative to Godot) back to Godot world space for 1:1 sky & aurora alignment
                float3 gd = float3(d.x, d.y, -d.z);
                float y = clamp(gd.y, -1.0, 1.0);

                Light sun = GetMainLight();
                float3 sunDirGd = length(sun.direction) > 0.1
                    ? normalize(float3(sun.direction.x, sun.direction.y, -sun.direction.z))
                    : normalize(float3(0.79055, 0.5225, 0.3194));

                float3 col;
                if (_Stage8WeatherMode < 0.5)
                {
                    col = EvalSkyNoon(gd, y, sunDirGd);
                }
                else if (_Stage8WeatherMode < 1.5)
                {
                    float wMix = saturate(_Stage8WeatherMode);
                    col = lerp(EvalSkyNoon(gd, y, sunDirGd), EvalSkyRain(gd, y), wMix);
                }
                else
                {
                    float aMix = saturate(_Stage8WeatherMode - 1.0);
                    col = lerp(EvalSkyRain(gd, y), EvalSkyAurora(gd, y), aMix);
                }

                return half4(max(col * _SkyExposure, 0.0), 1.0);
            }
            ENDHLSL
        }
    }
}
