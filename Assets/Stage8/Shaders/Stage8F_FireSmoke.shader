Shader "Stage8F/FireSmoke"
{
    Properties
    {
        _FxMode ("Mode (0=Smoke, 1=Flame, 2=Ember)", Float) = 0.0
        _SmokeBaseColor ("Smoke Base Color", Color) = (0.032, 0.034, 0.038, 1)
        _SmokeLitColor ("Smoke Lit Color", Color) = (0.24, 0.25, 0.28, 1)
        _FireGlowColor ("Fire Underlight Color", Color) = (1.0, 0.36, 0.08, 1)
        _FireUnderlight ("Fire Underlight Strength", Float) = 1.0
        _SunDir ("Sun Dir World", Vector) = (0.79, 0.52, -0.32, 0)
        _SunColor ("Sun Color", Color) = (1, 0.95, 0.87, 1)
        _SunEnergy ("Sun Energy", Float) = 2.95
        _SoftDepthRange ("Soft Depth Range", Float) = 0.65
        _FxTime ("Effect Time", Float) = 0.0
        _SrcBlend ("Src Blend", Float) = 5.0
        _DstBlend ("Dst Blend", Float) = 10.0
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+5" "IgnoreProjector"="True" }
        Cull Off
        ZWrite Off
        Blend [_SrcBlend] [_DstBlend]

        Pass
        {
            Name "Stage8FireSmoke"
            Tags { "LightMode"="Stage8FPostFogFX" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            float4 _Stage8DepthFogParams;
            float4 _Stage8HorizonFogColor;

            CBUFFER_START(UnityPerMaterial)
                float _FxMode;
                float4 _SmokeBaseColor;
                float4 _SmokeLitColor;
                float4 _FireGlowColor;
                float _FireUnderlight;
                float4 _SunDir;
                float4 _SunColor;
                float _SunEnergy;
                float _SoftDepthRange;
                float _FxTime;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                float3 posWS : TEXCOORD1;
                float eyeDepth : TEXCOORD2;
                float seed : TEXCOORD3;
                UNITY_VERTEX_OUTPUT_STEREO
            };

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
                f = f * f * (3.0 - 2.0 * f);
                return lerp(
                    lerp(Hash21(i), Hash21(i + float2(1.0, 0.0)), f.x),
                    lerp(Hash21(i + float2(0.0, 1.0)), Hash21(i + float2(1.0, 1.0)), f.x),
                    f.y
                );
            }

            float Fbm3(float2 p)
            {
                float v = 0.0;
                float a = 0.5;
                float2x2 r = float2x2(0.80, -0.60, 0.60, 0.80);
                for (int i = 0; i < 3; i++)
                {
                    v += a * Noise2(p);
                    p = mul(r, p) * 2.03 + float2(11.3, 7.1);
                    a *= 0.5;
                }
                return v;
            }

            Varyings Vert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 posWS = TransformObjectToWorld(input.positionOS.xyz);
                o.posWS = posWS;
                o.positionCS = TransformWorldToHClip(posWS);
                o.eyeDepth = -TransformWorldToView(posWS).z;
                o.uv = input.uv;
                o.color = input.color;
                o.seed = frac(dot(input.color.rgb, float3(7.13, 13.7, 3.3)) + posWS.y * 0.17 + posWS.x * 0.11);
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 p = input.uv * 2.0 - 1.0;
                float r = length(p);
                if (r >= 1.0) discard;

                float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
                float rawD = SampleSceneDepth(screenUV);
                float sceneEye = LinearEyeDepth(rawD, _ZBufferParams);
                float depthFade = smoothstep(-0.08, max(_SoftDepthRange, 0.10), sceneEye - input.eyeDepth);

                float distFog = 0.0;
                if (_Stage8DepthFogParams.x > 1e-5)
                {
                    if (_Stage8DepthFogParams.z > _Stage8DepthFogParams.y + 1.0)
                        distFog = pow(saturate((input.eyeDepth - _Stage8DepthFogParams.y) / (_Stage8DepthFogParams.z - _Stage8DepthFogParams.y)), max(_Stage8DepthFogParams.w, 0.05)) * saturate(_Stage8DepthFogParams.x);
                    else
                        distFog = saturate(1.0 - exp(-max(0.0, input.eyeDepth - _Stage8DepthFogParams.y) * _Stage8DepthFogParams.x)) * 0.68;
                }

                if (_FxMode > 1.5)
                {
                    float core = exp(-r * r * 14.0);
                    float halo = exp(-r * r * 3.8) * 0.45;
                    float a = saturate((core + halo) * input.color.a * depthFade);
                    float3 col = input.color.rgb * (2.6 * core + 0.8 * halo) * (1.0 - distFog);
                    return half4(col, a);
                }
                else if (_FxMode > 0.5)
                {
                    float turb = Fbm3(p * 2.3 + float2(input.seed * 17.0, -_FxTime * 2.6 - p.y * 0.9));
                    float radial = saturate(1.0 - r * (0.92 + (0.5 - turb) * 0.48));
                    float hot = pow(radial, 2.2);
                    float body = smoothstep(0.02, 0.58, radial);
                    float3 flameCol = lerp(float3(1.15, 0.18, 0.02), input.color.rgb * 3.6, smoothstep(0.12, 0.72, radial));
                    flameCol = lerp(flameCol, float3(2.8, 2.2, 1.15), hot * 0.65) * (1.0 - distFog * 0.85);
                    float a = saturate(body * input.color.a * depthFade);
                    return half4(flameCol * body, a);
                }
                else
                {
                    float n = Fbm3(p * 2.1 + float2(input.seed * 23.0, -_FxTime * 0.42 + input.seed * 9.0));
                    float billow = smoothstep(0.0, 0.72, 1.0 - smoothstep(0.18, 0.96, r + (0.5 - n) * 0.48));
                    float3 fakeN = normalize(float3(p.x + (n - 0.5) * 0.55, p.y + (n - 0.5) * 0.55, sqrt(max(0.05, 1.0 - dot(p, p)))));
                    float ndl = saturate(dot(fakeN, normalize(_SunDir.xyz)) * 0.5 + 0.5);
                    float3 sunLit = _SmokeLitColor.rgb * (0.28 + _SunColor.rgb * _SunEnergy * (0.22 + 0.42 * ndl));
                    float3 col = lerp(_SmokeBaseColor.rgb, sunLit, 0.32 + 0.48 * ndl);

                    float heightRel = max(input.posWS.y - 3.2, 0.0);
                    float baseGlow = exp(-heightRel * 0.28) * smoothstep(-0.85, 0.60, -p.y) * _FireUnderlight;
                    col += _FireGlowColor.rgb * baseGlow * (0.45 + 0.75 * n);
                    col *= input.color.rgb;
                    col = lerp(col, _Stage8HorizonFogColor.rgb, distFog);
                    float a = clamp(billow * input.color.a * depthFade, 0.0, 0.88);
                    return half4(col, a);
                }
            }
            ENDHLSL
        }
    }
}
