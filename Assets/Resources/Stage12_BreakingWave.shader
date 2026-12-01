Shader "Stage12/BreakingWave"
{
    Properties
    {
        _BaseIndigo ("Deep Wall Indigo", Color) = (0.007, 0.058, 0.140, 1)
        _SssTurquoise ("Translucent Throat Turquoise", Color) = (0.04, 0.80, 0.78, 1)
        _CrestGlow ("Thin Lip Jade Glow", Color) = (0.34, 0.96, 0.86, 1)
        _FoamColor ("Sunlit Lip Foam", Color) = (0.98, 0.99, 1.00, 1)
        _CurlProgress ("Curl Progress (0..1)", Float) = 0.85
        _IsFoamPlume ("Is Foam Plume (0=Water,1=Foam)", Float) = 0.0
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-20" }

        Pass
        {
            Name "Stage12BreakingWaveForward"
            Tags { "LightMode"="UniversalForward" }
            Cull Off
            ZWrite On
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseIndigo;
                float4 _SssTurquoise;
                float4 _CrestGlow;
                float4 _FoamColor;
                float _CurlProgress;
                float _IsFoamPlume;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv0 : TEXCOORD0; // x = uWidth [-1..1], y = sProfile [0..1]
                float2 uv1 : TEXCOORD1; // x = facetJitter, y = thickness [0.1..1.0]
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                float4 waveMeta : TEXCOORD1; // x = uWidth, y = sProfile, z = facetJitter, w = thickness
                float fogCoord : TEXCOORD2;
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                float3 posWS = TransformObjectToWorld(input.positionOS.xyz);
                o.posWS = posWS;
                o.positionCS = TransformWorldToHClip(posWS);
                o.waveMeta = float4(input.uv0.x, input.uv0.y, input.uv1.x, input.uv1.y);
                o.fogCoord = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float u = input.waveMeta.x;
                float s = input.waveMeta.y;
                float jitter = input.waveMeta.z;
                float thickness = input.waveMeta.w;

                float3 viewDir = normalize(GetCameraPositionWS() - input.posWS);
                float3 flatN = normalize(cross(ddy(input.posWS), ddx(input.posWS)));
                if (dot(flatN, viewDir) < 0.0) flatN = -flatN;

                Light mainLight = GetMainLight();
                float3 lDir = normalize(mainLight.direction);
                float ndotl = saturate(dot(flatN, lDir));
                float facetShade = lerp(ndotl, floor(ndotl * 5.0) / 5.0, 0.30);
                float3 skyAmb = max(SampleSH(float3(0.0, 1.0, 0.0)), float3(0.07, 0.12, 0.18));

                if (_IsFoamPlume > 0.5)
                {
                    float qN = floor(ndotl * 4.0) / 4.0;
                    float fShade = saturate(lerp(ndotl, qN, 0.62) * 0.78 + 0.22);
                    float3 foamCol = lerp(float3(0.54, 0.71, 0.86), float3(1.00, 1.00, 1.00), fShade) * (1.0 + jitter * 0.85);
                    foamCol += float3(0.14, 0.50, 0.56) * saturate(-flatN.y) * 0.32;
                    foamCol = MixFog(foamCol, input.fogCoord);
                    float wingAlpha = smoothstep(1.0, 0.85, abs(u));
                    float fringeAlpha = smoothstep(1.0, 0.78, s);
                    return half4(foamCol, saturate(wingAlpha * fringeAlpha));
                }

                // Deep dark barrel cavity vs vivid backlit emerald-turquoise SSS throat!
                float caveShadow = smoothstep(0.10, 0.48, s) * smoothstep(0.80, 0.36, s);
                float rib = sin(u * 42.0 + s * 6.0) * 0.06;
                float3 baseCol = lerp(_BaseIndigo.rgb, _BaseIndigo.rgb * 0.24, caveShadow * 0.82);
                baseCol *= (1.0 + jitter + rib * 0.55);

                float throatBand = smoothstep(0.42, 0.72, s) * smoothstep(0.99, 0.76, s);
                float thinness = pow(saturate(1.0 - thickness), 1.30) * (0.35 + 0.65 * throatBand);
                float backLit = pow(saturate(dot(viewDir, -lDir) * 0.42 + 0.58), 1.25);
                float3 sssGlow = lerp(_SssTurquoise.rgb, _CrestGlow.rgb, smoothstep(0.56, 0.88, s))
                               * thinness * (0.68 + 0.88 * backLit) * (0.60 + 0.40 * mainLight.color);

                float3 bodyLit = baseCol * (skyAmb * 0.48 + mainLight.color * (0.14 + 0.86 * facetShade)) + sssGlow;

                // Wet glossy barrel inner/outer surface Fresnel + sun sparkle
                float cosV = saturate(dot(flatN, viewDir));
                float fresnel = 0.03 + 0.97 * pow(1.0 - cosV, 4.2);
                float3 reflCol = lerp(float3(0.08, 0.22, 0.34), skyAmb * 0.75 + mainLight.color * 0.38, 0.45);
                bodyLit = lerp(bodyLit, reflCol, fresnel * 0.34);
                float3 halfV = normalize(lDir + viewDir);
                float spec = pow(saturate(dot(flatN, halfV)), 96.0);
                bodyLit += mainLight.color * (spec * 1.55);

                // Crisp sunlit crest foam hugging only the actual plunging curling lip edge
                float streak = saturate(0.50 + 0.50 * sin(u * 32.0 + s * 16.0 - _Time.y * 3.0));
                float lipWave = 0.84 + 0.03 * sin(u * 19.0 + _Time.y * 1.8);
                float lipBand = smoothstep(lipWave, 0.96, s) * smoothstep(0.25, 0.85, _CurlProgress);
                float toeWash = smoothstep(0.10, 0.01, s) * streak * 0.32;
                float foamAmt = saturate(lipBand * (0.76 + 0.24 * streak) + toeWash);
                foamAmt = smoothstep(0.22, 0.55, foamAmt);

                float3 foamShaded = _FoamColor.rgb * lerp(float3(0.74, 0.83, 0.92), float3(1.0, 1.0, 1.0), ndotl);
                float3 finalRgb = lerp(bodyLit, foamShaded, foamAmt);
                finalRgb = MixFog(finalRgb, input.fogCoord);

                // Keep the wave wall opaque down to the foot (no floating edge gaps); taper only at far wings
                float wingFade = smoothstep(1.0, 0.86, abs(u));
                float alpha = saturate((0.97 + 0.03 * foamAmt) * wingFade);
                return half4(finalRgb, alpha);
            }
            ENDHLSL
        }
    }
}
