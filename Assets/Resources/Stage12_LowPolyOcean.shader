Shader "Stage12/LowPolyOcean"
{
    Properties
    {
        _ShallowColor ("Shallow Turquoise", Color) = (0.10, 0.62, 0.58, 1)
        _DeepColor ("Deep Storm Navy", Color) = (0.02, 0.12, 0.24, 1)
        _FoamColor ("Wave Crest & Surf Foam", Color) = (0.88, 0.94, 0.98, 1)
        _WaveParams0 ("Wave 0 (DirX, DirZ, K, Amp)", Vector) = (0.866, 0.5, 0.125, 0.95)
        _WaveParams1 ("Wave 1 (DirX, DirZ, K, Amp)", Vector) = (0.743, -0.669, 0.185, 0.65)
        _WaveParams2 ("Wave 2 (DirX, DirZ, K, Amp)", Vector) = (0.966, -0.259, 0.29, 0.42)
        _WaveParams3 ("Wave 3 (DirX, DirZ, K, Amp)", Vector) = (0.342, 0.94, 0.42, 0.25)
        _WaveSpeeds ("Wave Speeds", Vector) = (1.95, 2.45, 3.10, 3.85)
        _WavePhases ("Wave Phases", Vector) = (0.2, 1.4, 2.85, 4.1)
        _OceanSimTime ("Sim Time (s)", Float) = 0.0
        _SeaLevelM ("Sea Level (m)", Float) = 0.0
        _ReservoirLevelM ("Reservoir Level (m)", Float) = 5.2
        _ValleyFloodLevelM ("Valley Flood Level (m)", Float) = 0.0
        _DamBreached ("Dam Breached", Float) = 0.0
        _StormMix ("Storm Mix (0=Calm,1=Typhoon)", Float) = 0.0
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-40" }

        Pass
        {
            Name "Stage12OceanForward"
            Tags { "LightMode"="UniversalForward" }
            Cull Off
            ZWrite On
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _ShallowColor;
                float4 _DeepColor;
                float4 _FoamColor;
                float4 _WaveParams0;
                float4 _WaveParams1;
                float4 _WaveParams2;
                float4 _WaveParams3;
                float4 _WaveSpeeds;
                float4 _WavePhases;
                float _OceanSimTime;
                float _SeaLevelM;
                float _ReservoirLevelM;
                float _ValleyFloodLevelM;
                float _DamBreached;
                float _StormMix;
            CBUFFER_END

            int _Stage12WakeCount;
            float4 _Stage12Wakes[16]; // (localX, localZ, radiusM, strength)

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv0 : TEXCOORD0; // x = bedElevationM, y = floodZone (0=OpenSea,1=Reservoir,2=Valley)
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                float2 localXZ : TEXCOORD1;
                float2 hydroInfo : TEXCOORD2; // x = waterDepthM, y = waveDisplacementM
                float fogCoord : TEXCOORD3;
            };

            float EvalWaveY(float2 xz, out float steepSlope)
            {
                float4 ph;
                ph.x = dot(xz, _WaveParams0.xy) * _WaveParams0.z - _WaveSpeeds.x * _OceanSimTime + _WavePhases.x;
                ph.y = dot(xz, _WaveParams1.xy) * _WaveParams1.z - _WaveSpeeds.y * _OceanSimTime + _WavePhases.y;
                ph.z = dot(xz, _WaveParams2.xy) * _WaveParams2.z - _WaveSpeeds.z * _OceanSimTime + _WavePhases.z;
                ph.w = dot(xz, _WaveParams3.xy) * _WaveParams3.z - _WaveSpeeds.w * _OceanSimTime + _WavePhases.w;

                float4 amps = float4(_WaveParams0.w, _WaveParams1.w, _WaveParams2.w, _WaveParams3.w);
                float4 ks   = float4(_WaveParams0.z, _WaveParams1.z, _WaveParams2.z, _WaveParams3.z);
                float h = dot(sin(ph), amps);
                steepSlope = abs(dot(cos(ph), amps * ks));
                return h;
            }

            Varyings Vert(Attributes input)
            {
                Varyings o;
                float2 localXZ = input.positionOS.xz;
                float bedM = input.uv0.x;
                float zone = input.uv0.y;

                float slope;
                float waveY = EvalWaveY(localXZ, slope);
                float surfaceY = _SeaLevelM;

                if (zone > 0.5 && zone < 1.5)
                {
                    surfaceY = _ReservoirLevelM + waveY * 0.08;
                }
                else if (zone >= 1.5)
                {
                    float wMul = (_DamBreached > 0.5 || _ValleyFloodLevelM > bedM) ? 0.15 : 0.0;
                    surfaceY = _ValleyFloodLevelM + waveY * wMul;
                }
                else
                {
                    float stillDepth = max(0.0, _SeaLevelM - bedM);
                    float shoalScale = (bedM >= 2.2) ? 0.0 : clamp(stillDepth / 3.5, 0.14, 1.0);
                    waveY *= shoalScale;
                    surfaceY = _SeaLevelM + waveY;
                }

                float depthM = surfaceY - bedM;
                float3 displacedOS = float3(localXZ.x, (depthM > 0.01) ? surfaceY : (bedM - 0.18), localXZ.y);
                float3 posWS = TransformObjectToWorld(displacedOS);

                o.posWS = posWS;
                o.positionCS = TransformWorldToHClip(posWS);
                o.localXZ = localXZ;
                o.hydroInfo = float2(depthM, waveY);
                o.fogCoord = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float depthM = input.hydroInfo.x;
                float waveY = input.hydroInfo.y;
                clip(depthM - 0.02);

                // Crisp Low-Poly faceted water surface normal from screen-space derivatives
                float3 flatN = normalize(cross(ddy(input.posWS), ddx(input.posWS)));
                if (flatN.y < 0.0) flatN = -flatN;

                float3 viewDir = normalize(GetCameraPositionWS() - input.posWS);
                Light mainLight = GetMainLight();
                float3 lDir = normalize(mainLight.direction);

                float ndotl = saturate(dot(flatN, lDir));
                float3 skyAmb = max(SampleSH(float3(0.0, 1.0, 0.0)), float3(0.06, 0.10, 0.14));

                // Depth Beer-Lambert transition
                float absorb = 1.0 - exp(-max(0.0, depthM) * 0.58);
                float3 waterBase = lerp(_ShallowColor.rgb, _DeepColor.rgb, absorb);
                waterBase = lerp(waterBase, waterBase * float3(0.76, 0.86, 0.98), _StormMix * 0.45);

                // Diffuse + Fresnel sky reflection
                float cosV = saturate(dot(flatN, viewDir));
                float fresnel = 0.03 + 0.97 * pow(1.0 - cosV, 4.2);
                float3 reflSky = lerp(skyAmb * 0.95, mainLight.color * 0.55 + skyAmb * 0.65, 1.0 - _StormMix * 0.6);

                float3 litWater = waterBase * (skyAmb * 0.7 + mainLight.color * (0.28 + 0.72 * ndotl));
                litWater = lerp(litWater, reflSky, fresnel * 0.62);

                // Sun specular sparkle across faceted crests
                float3 halfV = normalize(lDir + viewDir);
                float spec = pow(saturate(dot(flatN, halfV)), 140.0) * (1.0 - _StormMix * 0.65);
                litWater += mainLight.color * (spec * 1.45);

                // Wave crest whitecaps + shoreline surf foam + Kelvin wake rings
                float crestFoam = smoothstep(0.75, 2.8, waveY) * smoothstep(0.02, 0.16, 1.0 - flatN.y);
                float surfFoam = smoothstep(0.55, 0.04, depthM) * (0.45 + 0.55 * saturate(sin(depthM * 8.0 - _OceanSimTime * 3.5)));

                float wakeFoam = 0.0;
                int wCnt = min(_Stage12WakeCount, 16);
                for (int i = 0; i < wCnt; i++)
                {
                    float4 w = _Stage12Wakes[i];
                    float d = length(input.localXZ - w.xy);
                    float ring = exp(-pow(d - w.z * 0.45, 2.0) * 0.25) * w.w;
                    wakeFoam += ring;
                }

                float totalFoam = saturate(crestFoam * 0.85 + surfFoam * 0.65 + wakeFoam * 0.75);
                float3 finalRgb = lerp(litWater, _FoamColor.rgb * (0.65 + 0.35 * ndotl), totalFoam);
                finalRgb = MixFog(finalRgb, input.fogCoord);

                float alpha = lerp(0.86, 0.98, saturate(absorb * 0.85 + totalFoam));
                return half4(finalRgb, alpha);
            }
            ENDHLSL
        }
    }
}
