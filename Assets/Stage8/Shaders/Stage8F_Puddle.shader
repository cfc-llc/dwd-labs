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

            float2 EvalPuddleRipples(float2 xz, float t, float active)
            {
                if (active <= 0.02) return 0.0;
                float2 p = xz * 3.1;
                int2 ip = (int2)floor(p);
                float2 fp = frac(p);
                float2 g = 0.0;
                [unroll]
                for (int j = -1; j <= 1; j++)
                {
                    [unroll]
                    for (int i = -1; i <= 1; i++)
                    {
                        int2 nb = ip + int2(i, j);
                        float2 rnd = Stage8Hash22(nb, 431u);
                        float life = frac(t * (1.1 + 0.4 * rnd.x) + rnd.y);
                        float2 dVec = fp - ((float2)int2(i, j) + 0.18 + 0.64 * Stage8Hash22(nb + 5, 503u));
                        float dist = length(dVec);
                        float band = dist - life * 0.85;
                        float env = exp(-band * band * 75.0) * (1.0 - life) * smoothstep(0.0, 0.07, life);
                        g += (dVec / max(dist, 1e-3)) * sin(band * 42.0) * env * 0.12;
                    }
                }
                return g * active;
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
                float3 viewVec = GetCameraPositionWS() - posWS;
                float3 viewDir = normalize(viewVec);
                float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);

                // Concave transparent hollow clip against underlying sculpted terrain depth
                float rawSceneDepth = SampleSceneDepth(screenUV);
                float sceneEyeZ = LinearEyeDepth(rawSceneDepth, _ZBufferParams);
                float waterEyeZ = LinearEyeDepth(input.positionCS.z, _ZBufferParams);
                float depthM = sceneEyeZ - waterEyeZ;
                if (depthM <= 0.002) discard;

                // Subtle organic edge wobble & ZERO circular white border ring
                float rimNoise = Stage8ValueNoise(posWS.xz * 2.4) * 0.12;
                float rimFade = 1.0 - smoothstep(0.52, 0.94, input.uv1.x + rimNoise - 0.05);
                float depthAlpha = smoothstep(0.004, 0.030, depthM) * rimFade * _Stage8PuddleLevel;
                if (depthAlpha <= 0.01) discard;

                // Live concentric ripples while raining; settle mirror-calm when rain stops (rain_after)
                float2 rGrad = EvalPuddleRipples(posWS.xz, _Stage8RippleTime, _Stage8RainIntensity * _Stage8RainMotionActive * 1.45 + _Stage8PuddleLevel * 0.04);
                float3 wn = normalize(float3(-rGrad.x, 1.0, -rGrad.y));

                // Crystal-clear transparent glass attenuation revealing refracted wet red soil beneath + crisp sky reflection
                float2 refractUV = saturate(screenUV + float2(wn.x, wn.z) * 0.014 * saturate(depthM * 8.0));
                float3 groundCol = SampleSceneColor(refractUV);
                float3 tintedGround = groundCol * exp(-depthM * float3(4.2, 3.3, 2.9));

                float3 reflCol = float3(0.20, 0.24, 0.28);
                if (_Stage8PlanarValid > 0.5)
                {
                    float3 pw = posWS + float3(wn.x * 0.9, 0.0, wn.z * 0.9);
                    float4 rClip = mul(_Stage8PlanarVP, float4(pw, 1.0));
                    float2 rUV = clamp(rClip.xy / max(rClip.w, 1e-4) * 0.5 + 0.5, float2(0.004, 0.004), float2(0.996, 0.996));
                    reflCol = SAMPLE_TEXTURE2D(_Stage8PlanarReflTex, sampler_Stage8PlanarReflTex, rUV).rgb;
                }

                float NoV = saturate(dot(wn, viewDir));
                float fresnel = saturate(0.025 + 0.85 * pow(1.0 - NoV, 4.4));
                float depthReflScale = smoothstep(0.004, 0.024, depthM);

                float3 col = lerp(tintedGround, reflCol * 0.80, fresnel * depthReflScale);
                return half4(max(col, 0.0), saturate(depthAlpha * 0.97));
            }
            ENDHLSL
        }
    }
}
