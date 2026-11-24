Shader "Stage8F/Puddle"
{
    Properties
    {
        _Tint ("Clear Water Attenuation", Color) = (0.14, 0.16, 0.15, 1)
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-40" }

        Pass
        {
            Name "PuddleForward"
            Tags { "LightMode"="UniversalForward" }
            Cull Back
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_instancing

            #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Tint;
            CBUFFER_END

            TEXTURE2D(_Stage8PlanarReflTex);
            SAMPLER(sampler_Stage8PlanarReflTex);
            float4x4 _Stage8PlanarVP;
            float _Stage8PlanarValid;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float4 uv1 : TEXCOORD1; // x=edgeFactor [0 center..1 outer], y=hollowDepth
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                float4 uv1 : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            float2 EvalPuddleRipples(float2 xz, float t)
            {
                float2 totalG = 0.0;
                [unroll]
                for (int layer = 0; layer < 2; layer++)
                {
                    float sc = (layer == 0) ? 2.45 : 4.20;
                    float thresh = (layer == 0) ? 0.56 : 0.62;
                    float freq = (layer == 0) ? 46.0 : 62.0;
                    uint salt = (layer == 0) ? 431u : 503u;
                    float2 p = xz * sc;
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
                            uint3 u = uint3((uint)((int)cell.x + 4096), (uint)((int)cell.y + 4096), salt);
                            float3 h = (float3)Stage8Pcg3dU(u) * (1.0 / 4294967295.0);
                            if (h.z < thresh) continue;
                            float ph = frac(t * (1.45 + h.x * 0.85) + h.z * 5.9);
                            float2 ctr = nb + 0.18 + float2(h.y, frac(h.x * 4.3)) * 0.64;
                            float2 dxy = fp - ctr;
                            float dist = length(dxy);
                            float dr = dist - ph * 0.56;
                            float env = exp(-dr * dr * 230.0) * (1.0 - ph) * smoothstep(0.0, 0.06, ph);
                            totalG += (dxy / max(dist, 0.001)) * cos(dr * freq) * 0.12 * env;
                        }
                    }
                }
                return totalG;
            }

            float3 EvalOvercastSkyRefl(float3 rdir, float rainOcc, float3 skyAmb)
            {
                float3 rn = SafeNormalize(rdir);
                float ry = saturate(rn.y);
                float2 cuv = rn.xz / (ry + 0.28);
                float cl = Stage8ValueNoise(cuv * 1.45 + float2(2.3, -1.7)) * 0.65 + Stage8ValueNoise(cuv * 3.1 - float2(4.1, 3.2)) * 0.35;
                float3 darkCloud = float3(0.045, 0.056, 0.072);
                float3 brightGap = float3(0.24, 0.28, 0.34);
                float3 cloudCol = lerp(darkCloud, brightGap, smoothstep(0.30, 0.70, cl));

                float3 bdir = SafeNormalize(_Stage8SkyBreakDir);
                float bdot = max(dot(rn, bdir), 0.0);
                float breakGlow = pow(bdot, 10.0) * 0.16 + pow(bdot, 3.5) * 0.05;
                cloudCol += float3(0.85, 0.90, 0.96) * breakGlow * smoothstep(0.03, 0.20, ry);

                float3 canopyDark = float3(0.042, 0.050, 0.056);
                float skyOpen = smoothstep(0.04, 0.22, ry);
                float3 col = lerp(canopyDark, cloudCol, skyOpen);
                float treeSide = smoothstep(-0.1, 0.65, rn.x) * (1.0 - smoothstep(0.05, 0.28, ry));
                col *= lerp(1.0, 0.68, treeSide);
                float ambScale = clamp(dot(skyAmb, float3(0.33, 0.33, 0.34)) / 0.18, 0.75, 1.45);
                return col * ambScale * lerp(0.55, 1.0, rainOcc);
            }

            Varyings Vert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.posWS = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.posWS);
                o.uv1 = input.uv1;
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                if (_Stage8PuddleLevel <= 0.02) discard;

                float3 posWS = input.posWS;
                float3 camPos = GetCameraPositionWS();
                float3 viewVec = camPos - posWS;
                float camDist = length(viewVec);
                float3 viewDir = viewVec / max(camDist, 1e-4);
                float3 rayDirWS = -viewDir;
                float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);

                // Accurate API-agnostic vertical water depth (natural terrain contour waterline, zero artificial rimFade)
                float rawSceneDepth = SampleSceneDepth(screenUV);
                float sceneEyeZ = LinearEyeDepth(rawSceneDepth, _ZBufferParams);
                float waterEyeZ = LinearEyeDepth(input.positionCS.z, _ZBufferParams);
                float rayDepth = max(sceneEyeZ - waterEyeZ, 0.0);
                float cosFwd = max(dot(rayDirWS, GetViewForwardDir()), 0.12);
                float geomDepth = (rayDepth > 0.001 && rayDepth < 12.0)
                    ? clamp((rayDepth / cosFwd) * max(-rayDirWS.y, 0.16), 0.0, 0.45)
                    : clamp(rayDepth * max(abs(viewDir.y), 0.28), 0.0, 0.45);
                if (geomDepth <= 0.001) discard;

                float waterDepth = clamp(geomDepth, 0.0, 0.45);
                float edgeAlpha = smoothstep(0.001, 0.010, waterDepth);
                if (edgeAlpha <= 0.01) discard;

                float shallowT = smoothstep(0.002, 0.022, waterDepth);
                float midT = smoothstep(0.008, 0.048, waterDepth);
                float deepT = smoothstep(0.032, 0.115, waterDepth);

                float rainOcc = 1.0 - Stage8SampleRainShelter(posWS);
                float t = (_Stage8RainMotionActive < 0.5) ? 4.35 : _Stage8RippleTime;
                float2 ripG = 0.0;
                if (_Stage8RainIntensity > 0.02 && rainOcc > 0.25 && camDist < 56.0)
                {
                    float rf = (1.0 - smoothstep(22.0, 56.0, camDist)) * _Stage8RainIntensity * rainOcc;
                    ripG = EvalPuddleRipples(posWS.xz, t) * (1.85 * rf);
                }
                float3 wn = SafeNormalize(float3(-ripG.x, 1.0, -ripG.y));

                // Crystal-clear transparent rainwater refracting damp red soil beneath
                float refrScale = smoothstep(0.004, 0.036, waterDepth);
                float2 refrUV = clamp(screenUV + wn.xz * refrScale * (0.009 + waterDepth * 0.16), 0.002, 0.998);
                float3 bedRaw = SampleSceneColor(refrUV);
                float3 transmittance = exp(-waterDepth * float3(4.5, 3.6, 3.2));
                float3 depthScatter = float3(0.001, 0.002, 0.003) * (1.0 - transmittance);
                float3 refractedBed = bedRaw * lerp(0.84, 0.62, shallowT) * transmittance + depthScatter;

                // True dielectric glass Fresnel + silver overcast sky reflection matched to Godot v13r1301
                float cosV = saturate(dot(wn, viewDir));
                float fresnelPhys = 0.020 + 0.980 * pow(1.0 - cosV, 4.4);
                float reflW = clamp(fresnelPhys * lerp(0.18, 0.78, midT) * lerp(0.78, 1.0, deepT), 0.0, 0.48);

                float3 skyAmb = SampleSH(float3(0.0, 1.0, 0.0));
                float3 reflDir = reflect(-viewDir, wn);
                float3 skyRefl = EvalOvercastSkyRefl(reflDir, rainOcc, skyAmb);
                float ripTilt = dot(ripG, normalize(viewDir.xz + float2(1e-4, 0.0)));
                float ripE = length(ripG);
                skyRefl *= (1.0 + clamp(ripTilt * 1.15, -0.36, 0.55));

                float breakSpec = pow(max(dot(reflDir, SafeNormalize(_Stage8SkyBreakDir)), 0.0), 6.0);
                float3 ripGlassGlint = float3(0.18, 0.21, 0.25) * pow(saturate(ripE * 1.35), 1.5) * (0.24 + 0.90 * breakSpec) * smoothstep(0.012, 0.042, waterDepth) * rainOcc;

                float3 radiance = lerp(refractedBed, skyRefl, reflW) + ripGlassGlint;
                return half4(clamp(radiance, 0.001, 0.70), saturate(edgeAlpha * _Stage8PuddleLevel));
            }
            ENDHLSL
        }
    }
}
