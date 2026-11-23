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

            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings { float4 posCS : SV_POSITION; float3 dirWS : TEXCOORD0; };

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float Noise2(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                float a = Hash21(i);
                float b = Hash21(i + float2(1, 0));
                float c = Hash21(i + float2(0, 1));
                float d = Hash21(i + float2(1, 1));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            float FbmCloud(float2 p)
            {
                float s = 0.0;
                float a = 0.5;
                float2x2 m = float2x2(0.8, -0.6, 0.6, 0.8);
                for (int i = 0; i < 4; i++)
                {
                    s += a * Noise2(p);
                    p = mul(m, p) * 2.08 + float2(11.3, 5.7);
                    a *= 0.5;
                }
                return s;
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
                float h = d.y;

                // Sky dome vertical gradient
                float3 skyCol;
                if (h >= 0.0)
                {
                    float tMid = smoothstep(0.0, 0.24, h);
                    float tZen = smoothstep(0.18, 0.82, h);
                    skyCol = lerp(_SkyHorizon.rgb, _SkyMid.rgb, tMid);
                    skyCol = lerp(skyCol, _SkyZenith.rgb, tZen);
                }
                else
                {
                    skyCol = lerp(_SkyHorizon.rgb, _SkyGround.rgb, smoothstep(0.0, -0.35, h));
                }

                Light sun = GetMainLight();
                float3 sunDir = normalize(sun.direction);
                float sunDot = max(0.0, dot(d, sunDir));

                // Subtle warm/cool Mie scattering glow around sun; ZERO hard white sun disc in rain!
                if (_SunDiscStrength > 0.01)
                {
                    float corona = pow(sunDot, 12.0) * 0.22 + pow(sunDot, 96.0) * 0.55;
                    float disc = smoothstep(0.99935, 0.99985, sunDot) * 4.5 * saturate(1.0 - _CloudCoverage * 1.4);
                    skyCol += sun.color * (corona * 0.65 + disc) * _SunDiscStrength;
                }
                else
                {
                    // Rain: very faint broad overcast glow behind clouds, zero bright disc
                    skyCol += float3(0.08, 0.095, 0.115) * pow(sunDot, 3.0) * 0.35;
                }

                // Sky clouds (above horizon)
                if (h > 0.01 && _CloudCoverage > 0.01)
                {
                    float2 cloudUV = d.xz / (max(0.08, h + 0.14)) * 1.42 + float2(0.0, _Time.y * 0.004);
                    float n1 = FbmCloud(cloudUV * 0.65);
                    float n2 = FbmCloud(cloudUV * 1.55 + float2(4.2, -3.1));
                    float density = n1 * 0.68 + n2 * 0.32;

                    float thr = lerp(0.70, 0.28, _CloudCoverage);
                    float mask = smoothstep(thr, thr + 0.24, density) * smoothstep(0.0, 0.12, h);

                    if (_Stage8WeatherMode > 0.5 && _Stage8WeatherMode < 1.5)
                    {
                        // Heavy dramatic storm cloud bellies + silver cloud breaks (zero solar disc!)
                        float3 darkUnder = _SkyZenith.rgb * 0.55 + float3(0.025, 0.032, 0.044);
                        float3 brightEdge = float3(0.46, 0.52, 0.60) * saturate(0.4 + n2);
                        float3 stormCol = lerp(brightEdge, darkUnder, saturate(density * 1.25 - 0.12));
                        skyCol = lerp(skyCol, stormCol, mask * 0.94);
                    }
                    else
                    {
                        // Noon crisp sunlit white stylized desert cumulus wisps matching targets/v2
                        float3 cloudCol = lerp(float3(0.84, 0.88, 0.94), float3(1.00, 0.99, 0.97), smoothstep(0.28, 0.78, n2));
                        skyCol = lerp(skyCol, cloudCol, mask * 0.88);
                    }
                }

                // Aurora Borealis + crisp starfield in aurora night mode
                if (_AuroraIntensity > 0.01 && h > -0.04)
                {
                    // Crisp multi-scale starfield
                    if (h > 0.02)
                    {
                        float2 sp = float2(atan2(d.z, d.x) * 90.0, asin(clamp(d.y, -1.0, 1.0)) * 90.0);
                        float2 sid = floor(sp);
                        float2 sf = frac(sp) - 0.5;
                        float sh = Hash21(sid);
                        if (sh > 0.960)
                        {
                            float sd = length(sf - (Hash21(sid + 13.7) - 0.5) * 0.45);
                            float star = smoothstep(0.16, 0.0, sd) * pow((sh - 0.960) / 0.040, 2.0);
                            skyCol += lerp(float3(0.75, 0.88, 1.0), float3(1.0, 0.95, 0.85), Hash21(sid + 5.1)) * star * 1.85 * smoothstep(0.02, 0.22, h) * _AuroraIntensity;
                        }
                    }

                    // Multi-curtain vertical striated northern lights arching behind buttes (h=0.10..0.44 directly visible in V1 & Lake reflection!)
                    float az = atan2(d.x, max(0.18, d.z * 0.72 + 0.35));
                    float nWaveA = FbmCloud(float2(az * 2.1, h * 1.4) + float2(1.7, -2.3));
                    float nWaveB = FbmCloud(float2(az * 3.4 + 4.1, h * 1.8));
                    float arc1H = 0.078 + 0.038 * sin(az * 2.6 + nWaveA * 1.9 + 0.6 + _Time.y * 0.04) - 0.028 * cos(az * 1.5);
                    float arc1bH = 0.128 + 0.036 * sin(az * 3.1 - nWaveB * 1.8 - 0.5 + _Time.y * 0.03) + 0.018 * az;
                    float arc2H = 0.268 + 0.022 * sin(az * 3.6 - nWaveB * 2.0 + 0.3 - _Time.y * 0.04);

                    // Crisp delicate vertical aurora ray striations without blocky blank holes
                    float d1 = h - arc1H;
                    float cur1 = (d1 > -0.009) ? exp(-max(0.0, d1) * 28.0) * smoothstep(-0.008, 0.005, d1) : 0.0;
                    float d1b = h - arc1bH;
                    float cur1b = (d1b > -0.009) ? exp(-max(0.0, d1b) * 30.0) * smoothstep(-0.008, 0.005, d1b) : 0.0;
                    float d2 = h - arc2H;
                    float cur2 = (d2 > -0.012) ? exp(-max(0.0, d2) * 18.0) * smoothstep(-0.012, 0.008, d2) : 0.0;

                    float rayCol = pow(saturate(0.18 + 0.82 * Noise2(float2(az * 68.0 + nWaveA * 3.2, h * 0.35))), 2.1);
                    float rayFine = 0.42 + 0.58 * pow(abs(sin(az * 36.0 + nWaveB * 3.5)), 1.5);
                    float rays = rayCol * rayFine;
                    float ribbonFlow1 = 0.48 + 0.52 * smoothstep(-0.25, 0.75, sin(az * 2.7 + 0.8 + nWaveA));
                    float ribbonFlow1b = smoothstep(0.10, 0.85, sin(az * 2.2 - 0.7 + nWaveB));
                    float ribbonFlow2 = 0.65 + 0.35 * smoothstep(-0.85, 0.45, cos((az + 0.08) * 2.4 + nWaveB));
                    float northWeight = smoothstep(-0.80, 0.15, d.z) * smoothstep(0.01, 0.045, h) * smoothstep(0.68, 0.34, h);

                    float3 emerald = float3(0.04, 1.00, 0.54);
                    float3 teal = float3(0.06, 0.78, 0.96);
                    float3 violet = float3(0.66, 0.22, 1.00);
                    float3 upperHue1 = lerp(emerald, lerp(teal, violet, smoothstep(0.018, 0.075, max(0.0, d1))), smoothstep(0.008, 0.055, max(0.0, d1)));
                    float3 upperHue1b = lerp(emerald * 0.9, violet, smoothstep(0.010, 0.060, max(0.0, d1b)));
                    float3 upperHue2 = lerp(emerald, lerp(teal, violet, 0.45), smoothstep(0.012, 0.085, max(0.0, d2)));
                    float3 auroraCol = upperHue1 * (cur1 * ribbonFlow1 * 1.15)
                                     + upperHue1b * (cur1b * ribbonFlow1b * 0.72)
                                     + upperHue2 * (cur2 * ribbonFlow2 * 1.85);
                    skyCol += auroraCol * rays * northWeight * 0.98 * _AuroraIntensity;
                }

                return half4(max(skyCol * _SkyExposure, 0.0), 1.0);
            }
            ENDHLSL
        }
    }
}
