Shader "Stage12/LowPolyOcean"
{
    Properties
    {
        _ShallowColor ("Shallow Turquoise", Color) = (0.09, 0.64, 0.60, 1)
        _DeepColor ("Deep Storm Navy", Color) = (0.02, 0.13, 0.27, 1)
        _FoamColor ("Wave Crest & Surf Foam", Color) = (0.90, 0.96, 1.00, 1)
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

        _VortexPosRadius ("Vortex (X, Z, CoreRadius, Active)", Vector) = (0, 0, 12, 0)
        _VortexParams ("Vortex (WallH, EyeDepth, SpinRad, 0)", Vector) = (7.2, 5.5, 0, 0)
        _MonsterPosYaw ("Monster (X, Z, CosYaw, SinYaw)", Vector) = (0, 0, 1, 0)
        _MonsterSurge ("Monster (Strength, Active, 0, 0)", Vector) = (0, 0, 0, 0)
        _TsunamiRing0 ("Tsunami 0 (CX, CZ, RadiusM, AmpM)", Vector) = (0, 0, 0, 0)
        _TsunamiRing1 ("Tsunami 1 (CX, CZ, RadiusM, AmpM)", Vector) = (0, 0, 0, 0)
        _TsunamiWidthM ("Tsunami Ring Width (m)", Float) = 7.5
        _Breaker0PosDir ("Breaker 0 (PosX, PosZ, DirX, DirZ)", Vector) = (0, 0, 1, 0)
        _Breaker0Geom ("Breaker 0 (WidthM, CurHeightM, Curl01, Active)", Vector) = (74, 0, 0, 0)
        _Breaker0Phase ("Breaker 0 (Active, Phase01, MaxH, Slam01)", Vector) = (0, 0, 17.5, 0)
        _Breaker1PosDir ("Breaker 1 (PosX, PosZ, DirX, DirZ)", Vector) = (0, 0, 1, 0)
        _Breaker1Geom ("Breaker 1 (WidthM, CurHeightM, Curl01, Active)", Vector) = (64, 0, 0, 0)
        _Breaker1Phase ("Breaker 1 (Active, Phase01, MaxH, Slam01)", Vector) = (0, 0, 16.5, 0)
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
                float4 _VortexPosRadius;
                float4 _VortexParams;
                float4 _MonsterPosYaw;
                float4 _MonsterSurge;
                float4 _TsunamiRing0;
                float4 _TsunamiRing1;
                float _TsunamiWidthM;
                float4 _Breaker0PosDir;
                float4 _Breaker0Geom;
                float4 _Breaker0Phase;
                float4 _Breaker1PosDir;
                float4 _Breaker1Geom;
                float4 _Breaker1Phase;
            CBUFFER_END

            int _Stage12WakeCount;
            float4 _Stage12Wakes[16];

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv0 : TEXCOORD0; // x = bedElevationM, y = floodZone
                float2 uv1 : TEXCOORD1; // x = deterministic per-triangle Low-Poly tint jitter
                float2 uv2 : TEXCOORD2; // triangle centroid XZ for crisp flat-per-triangle Low-Poly shading
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                float2 localXZ : TEXCOORD1;
                float4 hydroInfo : TEXCOORD2; // x = waterDepthM, y = totalWaveY, z = disturbFoam, w = facetJitter
                float fogCoord : TEXCOORD3;
                float4 breakerMeta : TEXCOORD4; // x = sssGlow, y = cavityDark, z = lipFoam, w = boreFoam
                float stokesY : TEXCOORD5;
            };

            float EvalWaveY(float2 xz)
            {
                float4 ph;
                ph.x = dot(xz, _WaveParams0.xy) * _WaveParams0.z - _WaveSpeeds.x * _OceanSimTime + _WavePhases.x;
                ph.y = dot(xz, _WaveParams1.xy) * _WaveParams1.z - _WaveSpeeds.y * _OceanSimTime + _WavePhases.y;
                ph.z = dot(xz, _WaveParams2.xy) * _WaveParams2.z - _WaveSpeeds.z * _OceanSimTime + _WavePhases.z;
                ph.w = dot(xz, _WaveParams3.xy) * _WaveParams3.z - _WaveSpeeds.w * _OceanSimTime + _WavePhases.w;

                float4 amps = float4(_WaveParams0.w, _WaveParams1.w, _WaveParams2.w, _WaveParams3.w);
                float4 s = sin(ph);
                // Exact match to SimCore Stokes 2nd-order angular wave sharpening
                float4 sharpS = s + 0.32 * (2.0 * s * s - 1.0);
                return dot(sharpS, amps);
            }

            float EvalRingY(float4 ring, float2 xz, out float ringFoam)
            {
                ringFoam = 0.0;
                if (ring.w <= 0.01 || _TsunamiWidthM <= 0.01) return 0.0;
                float2 d = xz - ring.xy;
                if (abs(d.x) > 110.0 || abs(d.y) > 110.0) return 0.0;
                float r = length(d);
                float u = (r - ring.z) / _TsunamiWidthM;
                if (abs(u) > 6.0) return 0.0;
                float uBack = u + 1.15;
                float crest = 1.0 / (1.0 + u * u * 2.2);
                float trough = 0.52 / (1.0 + uBack * uBack * 2.0);
                ringFoam = saturate(smoothstep(0.45, 0.92, crest) * (ring.w / 6.2));
                return ring.w * (crest - trough);
            }

            float EvalDisturbanceY(float2 xz, out float disturbFoam)
            {
                float deltaY = 0.0;
                disturbFoam = 0.0;

                if (_VortexPosRadius.w > 0.5 && _VortexPosRadius.z > 0.01)
                {
                    float2 d = xz - _VortexPosRadius.xy;
                    float r2 = dot(d, d);
                    if (r2 < 2116.0)
                    {
                        float r = sqrt(max(r2, 1e-4));
                        float u = r / _VortexPosRadius.z;
                        float eyeDip = -_VortexParams.y / (1.0 + u * u * 1.8);
                        float w = u - 1.15;
                        float wallRing = _VortexParams.x / (1.0 + w * w * 3.2);
                        float theta = atan2(d.y, d.x);
                        float spPhase = r * 0.42 - 3.0 * theta - _VortexParams.z;
                        float um = u - 1.5;
                        float spiral = (2.1 * sin(spPhase)) / (1.0 + um * um * 0.65);
                        float fade = saturate((46.0 - r) / 10.0);
                        deltaY += (eyeDip + wallRing + spiral) * fade;
                        float rimMask = smoothstep(0.55, 1.35, u) * smoothstep(2.8, 1.4, u);
                        disturbFoam += saturate((max(0.0, wallRing - 2.6) * 0.16 + max(0.0, spiral - 0.75) * 0.30) * rimMask * fade);
                    }
                }

                if (_MonsterSurge.y > 0.5)
                {
                    if (_MonsterSurge.x > 0.01)
                    {
                        float2 d = xz - _MonsterPosYaw.xy;
                        if (dot(d, d) < 3844.0)
                        {
                            float cy = _MonsterPosYaw.z;
                            float sy = _MonsterPosYaw.w;
                            float fwd = d.x * cy + d.y * sy;
                            float side = -d.x * sy + d.y * cy;

                            float bx = (fwd - 12.0) / 11.0;
                            float bz = side / 10.0;
                            float bow = 4.8 / (1.0 + (bx * bx + bz * bz) * 1.4);

                            float sx = (fwd + 14.0) / 14.0;
                            float sz = side / 11.0;
                            float stern = -3.8 / (1.0 + (sx * sx + sz * sz) * 1.3);

                            float armTarget = 5.5 + max(0.0, 6.0 - fwd) * 0.45;
                            float ad = (abs(side) - armTarget) / 4.2;
                            float fwdFade = saturate((fwd + 50.0) / 18.0) * saturate((10.0 - fwd) / 10.0);
                            float wake = (2.6 * fwdFade) / (1.0 + ad * ad * 2.2);

                            deltaY += (bow + stern + wake) * _MonsterSurge.x;
                            disturbFoam += saturate((max(0.0, bow - 2.2) * 0.24 + max(0.0, wake - 1.1) * 0.32) * _MonsterSurge.x);
                        }
                    }

                    float rf0, rf1;
                    deltaY += EvalRingY(_TsunamiRing0, xz, rf0);
                    deltaY += EvalRingY(_TsunamiRing1, xz, rf1);
                    disturbFoam = saturate(disturbFoam + rf0 + rf1);
                }

                // Wide-field sympathetic sea heave + rising/curling rogue wave + slam shockwave (exact CPU EvalBreakingWaveRampM match)
                float4 bPosDir[2] = { _Breaker0PosDir, _Breaker1PosDir };
                float4 bGeom[2]   = { _Breaker0Geom, _Breaker1Geom };
                float4 bPhase[2]  = { _Breaker0Phase, _Breaker1Phase };
                for (int b = 0; b < 2; b++)
                {
                    if (bGeom[b].w > 0.5 && bGeom[b].x > 0.1 && (bGeom[b].y > 0.1 || bPhase[b].w > 0.02))
                    {
                        float2 d = xz - bPosDir[b].xy;
                        float fwdRaw = dot(d, bPosDir[b].zw);
                        float absFwd = abs(fwdRaw);
                        if (absFwd <= 95.0)
                        {
                            float side = -d.x * bPosDir[b].w + d.y * bPosDir[b].z;
                            float absSide = abs(side);
                            float halfW = bGeom[b].x * 0.5;
                            float limitSide = halfW * 2.4 + 40.0;
                            if (absSide <= limitSide)
                            {
                                float fwdFade = saturate((95.0 - absFwd) / 18.0);
                                float sideFade = saturate((limitSide - absSide) / 24.0);
                                float sb = side * 0.062;
                                float crescent = min(14.0, sb * sb);
                                float fwd = fwdRaw + crescent;

                                float uLatB = absSide / (halfW * 1.45 + 16.0);
                                float latBroad = 1.0 / (1.0 + uLatB * uLatB);
                                float uLatC = absSide / max(1.0, halfW * 0.88);
                                float latCore = 1.0 / (1.0 + uLatC * uLatC * uLatC);

                                float curH = bGeom[b].y;
                                float maxH = bPhase[b].z;
                                float curl = bGeom[b].z;
                                float slam = bPhase[b].w;
                                float phase = saturate(bPhase[b].y);
                                float remPhase = 1.0 - phase;

                                float groupAmp = curH * 0.24 + maxH * slam * remPhase * 0.28;
                                float uTF = (fwd - 17.0) / 10.5;
                                float uFR = (fwd - 46.0) / 14.0;
                                float uTB = (fwd + 34.0) / 13.0;
                                float uFL = (fwd + 64.0) / 15.0;
                                float surroundY = (-1.05 / (1.0 + uTF * uTF) + 0.72 / (1.0 + uFR * uFR) - 0.82 / (1.0 + uTB * uTB) + 0.88 / (1.0 + uFL * uFL))
                                                * groupAmp * latBroad;

                                float wSlope = (fwd < 0.0) ? 14.5 : max(3.0, 9.2 - 3.6 * curl * (1.0 - slam * 0.65));
                                float uCore = fwd / wSlope;
                                float boreFade = saturate(remPhase / 0.16);
                                float boreCenter = 10.0 + slam * 12.0;
                                float uBore = (fwd - boreCenter) / 9.0;
                                float boreY = (maxH * 0.34 * slam * boreFade) / (1.0 + uBore * uBore);
                                float coreY = curH * (1.0 / (1.0 + uCore * uCore * 1.35)) * latCore + boreY * latBroad;

                                float slamRingY = 0.0;
                                if (phase > 0.58 && slam > 0.02)
                                {
                                    float rRing = 14.0 + (phase - 0.58) * 115.0;
                                    float dxr = (fwd - 10.0) / 10.0;
                                    float dzr = side * 0.055;
                                    float rSlam = sqrt(dxr * dxr + dzr * dzr) * 10.0;
                                    float uRing = (rSlam - rRing) / 8.5;
                                    float uRingB = uRing + 1.1;
                                    float ringAmp = maxH * 0.24 * slam * remPhase * 2.5;
                                    slamRingY = ringAmp * (1.0 / (1.0 + uRing * uRing * 2.0) - 0.45 / (1.0 + uRingB * uRingB * 1.8));
                                    float ringFoam = saturate(smoothstep(0.45, 0.90, 1.0 / (1.0 + uRing * uRing * 2.0)) * slam * 0.85);
                                    disturbFoam = saturate(disturbFoam + ringFoam * latBroad * fwdFade * sideFade);
                                }

                                deltaY += (surroundY + coreY + slamRingY) * fwdFade * sideFade;
                            }
                        }
                    }
                }

                return clamp(deltaY, -9.5, 20.0);
            }

            void EvalBreaker3DCurl(float2 xz, out float2 deltaXZ, out float extraY, out float4 breakerMeta)
            {
                deltaXZ = float2(0.0, 0.0);
                extraY = 0.0;
                breakerMeta = float4(0.0, 0.0, 0.0, 0.0);

                float4 bPosDir[2] = { _Breaker0PosDir, _Breaker1PosDir };
                float4 bGeom[2]   = { _Breaker0Geom, _Breaker1Geom };
                float4 bPhase[2]  = { _Breaker0Phase, _Breaker1Phase };
                for (int b = 0; b < 2; b++)
                {
                    if (bGeom[b].w > 0.5 && bGeom[b].x > 0.1 && (bGeom[b].y > 0.1 || bPhase[b].w > 0.02))
                    {
                        float2 d = xz - bPosDir[b].xy;
                        float fwdRaw = dot(d, bPosDir[b].zw);
                        if (abs(fwdRaw) <= 72.0)
                        {
                            float side = -d.x * bPosDir[b].w + d.y * bPosDir[b].z;
                            float absSide = abs(side);
                            float halfW = bGeom[b].x * 0.5;
                            if (absSide <= halfW * 1.6 + 24.0)
                            {
                                float sb = side * 0.062;
                                float crescent = min(14.0, sb * sb);
                                float fwd = fwdRaw + crescent;

                                float uLatC = absSide / max(1.0, halfW * 0.88);
                                float latCore = 1.0 / (1.0 + uLatC * uLatC * uLatC);
                                float uLatB = absSide / (halfW * 1.45 + 16.0);
                                float latBroad = 1.0 / (1.0 + uLatB * uLatB);

                                float curH = bGeom[b].y;
                                float curl = bGeom[b].z;
                                float slam = bPhase[b].w;
                                float phase = saturate(bPhase[b].y);

                                float effCurl = curl * latCore * saturate(curH / 6.0);
                                float uV = (fwd - 1.2) / 3.8;
                                float uH = (fwd - 8.2) / 3.6;
                                float uA = (fwd + 0.8) / 3.5;
                                float uD = (fwd - 3.2) / 2.8;

                                float vaultForward = (13.5 * effCurl) / (1.0 + uV * uV * 1.35);
                                float hollowPullBack = -(5.8 * effCurl * (1.0 - slam)) / (1.0 + uH * uH * 1.55);
                                float lipArcUp = (2.4 * effCurl * (1.0 - slam)) / (1.0 + uA * uA);
                                float lipDrop = -(4.6 * effCurl + 7.5 * slam * effCurl) / (1.0 + uD * uD * 1.8);

                                deltaXZ += bPosDir[b].zw * (vaultForward + hollowPullBack);
                                extraY += lipArcUp + lipDrop;

                                // Shading metadata passed cleanly per vertex to surface triangles
                                float sssMask = smoothstep(-14.0, 0.2, fwd) * smoothstep(5.2, 0.4, fwd) * saturate(curH / 6.0) * latCore * (0.55 + 0.45 * curl);
                                float cavityMask = smoothstep(0.5, 4.8, fwd) * smoothstep(16.0, 6.2, fwd) * saturate(curH / 7.5) * latCore * saturate(curl * 1.25) * (1.0 - slam * 0.65);
                                float lipFoamMask = smoothstep(1.8, 2.9, fwd) * smoothstep(4.2, 3.0, fwd) * latCore * smoothstep(0.45, 0.92, curl);
                                float boreFoamMask = smoothstep(1.0, 10.0, fwd) * smoothstep(26.0 + slam * 10.0, 12.0, fwd) * latBroad * saturate(slam * 1.35) * saturate((1.0 - phase) / 0.16);

                                breakerMeta.x = max(breakerMeta.x, sssMask);
                                breakerMeta.y = max(breakerMeta.y, cavityMask);
                                breakerMeta.z = max(breakerMeta.z, lipFoamMask);
                                breakerMeta.w = max(breakerMeta.w, boreFoamMask);
                            }
                        }
                    }
                }
            }

            Varyings Vert(Attributes input)
            {
                Varyings o;
                float2 localXZ = input.positionOS.xz;
                float2 centXZ = input.uv2;
                float bedM = input.uv0.x;
                float zone = input.uv0.y;

                // Corner vertex 3D displacement (exact CPU parity & watertight Low-Poly mesh)
                float rawStokesY = EvalWaveY(localXZ);
                float waveY = rawStokesY;
                float disturbY = 0.0;
                float disturbFoam = 0.0;
                float surfaceY = _SeaLevelM;
                float2 curlDXZ = float2(0.0, 0.0);
                float curlExtraY = 0.0;
                float4 breakerMeta = float4(0.0, 0.0, 0.0, 0.0);
                float shoalScale = 1.0;

                // Per-triangle centroid attributes (pure flat per-triangle color/foam with zero smooth gradient wash!)
                float cStokesY = rawStokesY;
                float cWaveY = rawStokesY;
                float cDisturbFoam = 0.0;
                float4 cBreakerMeta = float4(0.0, 0.0, 0.0, 0.0);

                if (zone > 0.5 && zone < 1.5)
                {
                    surfaceY = _ReservoirLevelM + waveY * 0.08;
                    cWaveY = EvalWaveY(centXZ) * 0.08;
                }
                else if (zone >= 1.5)
                {
                    float wMul = (_DamBreached > 0.5 || _ValleyFloodLevelM > bedM) ? 0.15 : 0.0;
                    surfaceY = _ValleyFloodLevelM + waveY * wMul;
                    cWaveY = EvalWaveY(centXZ) * wMul;
                }
                else
                {
                    if (bedM < 1.5)
                    {
                        disturbY = EvalDisturbanceY(localXZ, disturbFoam);
                        EvalBreaker3DCurl(localXZ, curlDXZ, curlExtraY, breakerMeta);

                        cStokesY = EvalWaveY(centXZ);
                        float cDisturbY = EvalDisturbanceY(centXZ, cDisturbFoam);
                        float2 unusedDXZ;
                        float cCurlExtraY;
                        EvalBreaker3DCurl(centXZ, unusedDXZ, cCurlExtraY, cBreakerMeta);
                        cWaveY = cStokesY + cDisturbY + cCurlExtraY;
                    }
                    else
                    {
                        cWaveY = EvalWaveY(centXZ);
                    }
                    float stillDepth = max(0.0, _SeaLevelM - bedM);
                    shoalScale = (bedM >= 2.2) ? 0.0 : clamp(stillDepth / 3.5, 0.14, 1.0);
                    waveY = (waveY + disturbY + curlExtraY) * shoalScale;
                    cWaveY *= shoalScale;
                    cStokesY *= shoalScale;
                    cDisturbFoam *= shoalScale;
                    cBreakerMeta *= shoalScale;
                    curlDXZ *= shoalScale;
                    surfaceY = _SeaLevelM + waveY;
                }

                float depthM = surfaceY - bedM;
                float3 displacedOS = float3(localXZ.x + curlDXZ.x, (depthM > 0.01) ? surfaceY : (bedM - 0.18), localXZ.y + curlDXZ.y);
                float3 posWS = TransformObjectToWorld(displacedOS);

                o.posWS = posWS;
                o.positionCS = TransformWorldToHClip(posWS);
                o.localXZ = centXZ;
                o.hydroInfo = float4(depthM, cWaveY, cDisturbFoam, input.uv1.x);
                o.fogCoord = ComputeFogFactor(o.positionCS.z);
                o.breakerMeta = cBreakerMeta;
                o.stokesY = cStokesY;
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float depthM = input.hydroInfo.x;
                float waveY = input.hydroInfo.y;
                float disturbFoam = input.hydroInfo.z;
                float facetJitter = input.hydroInfo.w;
                float4 bMeta = input.breakerMeta;
                clip(depthM - 0.02);

                // Strict per-triangle Low-Poly face normal flipped toward camera for overhanging C-barrel undersides
                float3 viewDir = normalize(GetCameraPositionWS() - input.posWS);
                float3 flatN = normalize(cross(ddy(input.posWS), ddx(input.posWS)));
                if (dot(flatN, viewDir) < 0.0) flatN = -flatN;

                Light mainLight = GetMainLight();
                float3 lDir = normalize(mainLight.direction);

                float ndotl = saturate(dot(flatN, lDir));
                // Bold flat Low-Poly facet contrast: stepped facet planes + crisp deep abyssal troughs & glowing emerald ridge SSS
                float facetShade = lerp(ndotl, floor(ndotl * 4.0) / 4.0, 0.58);
                float3 skyAmb = max(SampleSH(float3(0.0, 1.0, 0.0)), float3(0.05, 0.09, 0.14));

                float absorb = 1.0 - exp(-max(0.0, depthM) * 0.65);
                float3 waterBase = lerp(_ShallowColor.rgb, _DeepColor.rgb, absorb);
                waterBase *= (1.0 + facetJitter);
                if (waveY < -0.8)
                    waterBase *= lerp(1.0, 0.48, saturate((-waveY - 0.8) / 4.5));
                waterBase = lerp(waterBase, waterBase * float3(0.68, 0.84, 1.00), _StormMix * 0.25);

                // Deep dark Teahupo'o concave barrel cavity inside the overarching shadow hollow
                waterBase = lerp(waterBase, float3(0.005, 0.044, 0.120) * (1.0 + facetJitter), saturate(bMeta.y * 0.92));

                float cosV = saturate(dot(flatN, viewDir));
                float fresnel = 0.03 + 0.97 * pow(1.0 - cosV, 4.0);
                float3 skyBlue = lerp(skyAmb * 0.95, mainLight.color * 0.52 + skyAmb * 0.60, 1.0 - _StormMix * 0.30);
                float3 reflSky = lerp(skyBlue, float3(0.08, 0.20, 0.32), _StormMix * 0.55);

                float3 litWater = waterBase * (skyAmb * 0.58 + mainLight.color * (0.22 + 0.88 * facetShade));
                // Emerald-turquoise backlit SSS along tall storm swell ridges + vivid jade vault glow on 3D C-barrel throat!
                float waveSss = smoothstep(1.2, 4.4, waveY) * (0.35 + 0.65 * pow(1.0 - cosV, 2.2));
                litWater += float3(0.03, 0.38, 0.40) * waveSss * (0.45 + 0.55 * mainLight.color);
                float backLit = pow(saturate(dot(viewDir, -lDir) * 0.45 + 0.55), 1.3);
                float3 barrelJade = lerp(float3(0.02, 0.78, 0.76), float3(0.32, 0.96, 0.86), saturate(bMeta.x));
                litWater += barrelJade * (bMeta.x * 1.15) * (0.65 + 0.85 * backLit) * (1.0 - bMeta.y * 0.70);
                litWater = lerp(litWater, reflSky, fresnel * lerp(0.54, 0.34, _StormMix) * (1.0 - bMeta.y * 0.45));

                // Crisp flat-faceted crystal sun glints
                float3 halfV = normalize(lDir + viewDir);
                float spec = pow(saturate(dot(flatN, halfV)), 64.0) * (1.0 - _StormMix * 0.22);
                litWater += mainLight.color * (spec * 1.45);

                // Sharp angular Low-Poly foam cut ONLY on Stokes crests, C-barrel lip, and crashing whitewater bore
                float crestFoam = smoothstep(2.6, 5.4, input.stokesY) * smoothstep(0.05, 0.22, 1.0 - flatN.y) * (1.0 - saturate(bMeta.x + bMeta.y));
                float surfFoam = smoothstep(0.55, 0.04, depthM) * step(0.45, saturate(sin(depthM * 7.5 - _OceanSimTime * 3.5)));

                float wakeFoam = 0.0;
                int wCnt = min(_Stage12WakeCount, 16);
                for (int i = 0; i < wCnt; i++)
                {
                    float4 w = _Stage12Wakes[i];
                    float d = length(input.localXZ - w.xy);
                    float ring = exp(-pow(d - w.z * 0.45, 2.0) * 0.25) * w.w;
                    wakeFoam += ring;
                }

                float totalFoam = saturate(crestFoam * 0.82 + surfFoam * 0.68 + wakeFoam * 0.72 + disturbFoam * 0.92 + bMeta.z * 0.95 + bMeta.w * 0.95);
                totalFoam = smoothstep(0.30, 0.44, totalFoam);
                float3 foamShaded = lerp(float3(0.58, 0.74, 0.88), _FoamColor.rgb, saturate(facetShade * 0.85 + 0.15));
                float3 finalRgb = lerp(litWater, foamShaded, totalFoam);
                finalRgb = MixFog(finalRgb, input.fogCoord);

                float alpha = lerp(0.88, 0.99, saturate(absorb * 0.88 + totalFoam + bMeta.y * 0.5 + bMeta.x * 0.4));
                return half4(finalRgb, alpha);
            }
            ENDHLSL
        }
    }
}
