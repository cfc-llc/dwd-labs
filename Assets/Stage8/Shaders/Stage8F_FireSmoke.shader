Shader "Stage8F/FireSmoke"
{
    Properties
    {
        _FxMode ("Mode (0=Smoke, 1=Flame, 2=Ember)", Float) = 0.0
        _SmokeAtlas ("Smoke Atlas 4x4", 2D) = "white" {}
        _SmokeBaseColor ("Smoke Base Color", Color) = (0.028, 0.029, 0.032, 1)
        _SmokeLitColor ("Smoke Lit Color", Color) = (0.36, 0.34, 0.33, 1)
        _FireGlowColor ("Fire Underlight Color", Color) = (1.0, 0.40, 0.07, 1)
        _FireUnderlight ("Fire Underlight Strength", Float) = 0.45
        _FireOriginWS ("Fire Origin WS", Vector) = (1.9, 3.4, -50.0, 0)
        _SunDir ("Sun Dir World", Vector) = (0.79, 0.52, -0.32, 0)
        _SunColor ("Sun Color", Color) = (1, 0.95, 0.87, 1)
        _SunEnergy ("Sun Energy", Float) = 2.95
        _SoftDepthRange ("Soft Depth Range", Float) = 0.55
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

            TEXTURE2D(_SmokeAtlas);
            SAMPLER(sampler_SmokeAtlas);

            CBUFFER_START(UnityPerMaterial)
                float _FxMode;
                float4 _SmokeBaseColor;
                float4 _SmokeLitColor;
                float4 _FireGlowColor;
                float _FireUnderlight;
                float4 _FireOriginWS;
                float4 _SunDir;
                float4 _SunColor;
                float _SunEnergy;
                float _SoftDepthRange;
                float _FxTime;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float4 uvAgeRand : TEXCOORD0; // xy=UV, z=AgePercent, w=StableRandomX
                float3 centerOS : TEXCOORD1;  // Particle Center stream
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                float3 posWS : TEXCOORD1;
                float3 centerWS : TEXCOORD2;
                float4 meta : TEXCOORD3;   // x=seed, y=tile+0.5, z=eyeDepth, w=age
                float3 rightW : TEXCOORD4;
                float3 upW : TEXCOORD5;
                float3 fwdW : TEXCOORD6;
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
                float3 centerWS = TransformObjectToWorld(input.centerOS);
                o.posWS = posWS;
                o.centerWS = centerWS;
                o.positionCS = TransformWorldToHClip(posWS);
                o.uv = input.uvAgeRand.xy;
                o.color = input.color;

                float eyeDepth = -TransformWorldToView(posWS).z;
                float randX = input.uvAgeRand.w;
                float age01 = input.uvAgeRand.z;
                float seed = frac(randX * 7.13 + dot(input.color.rgb, float3(0.31, 0.17, 0.13)));
                float tile = floor(frac(randX * 13.7 + 0.03) * 16.0) + 0.5;
                o.meta = float4(seed, tile, eyeDepth, age01);

                float3 camPos = GetCameraPositionWS();
                float3 fwdCam = SafeNormalize(camPos - centerWS);
                float3 camRight = SafeNormalize(UNITY_MATRIX_V[0].xyz);
                float3 camUp = SafeNormalize(UNITY_MATRIX_V[1].xyz);
                float3 offWS = posWS - centerWS;
                float2 q = input.uvAgeRand.xy - 0.5;
                float qLen = max(length(q), 1e-4);
                float2 cProj = float2(dot(offWS, camRight), dot(offWS, camUp));
                float cLen = length(cProj);
                float2 uVec = q / qLen;
                float2 wVec = cLen > 1e-5 ? (cProj / cLen) : uVec;
                float cosT = uVec.x * wVec.x + uVec.y * wVec.y;
                float sinT = uVec.x * wVec.y - uVec.y * wVec.x;
                o.rightW = SafeNormalize(camRight * cosT + camUp * sinT);
                o.upW = SafeNormalize(-camRight * sinT + camUp * cosT);
                o.fwdW = fwdCam;
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 p = input.uv * 2.0 - 1.0;

                float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
                float rawD = SampleSceneDepth(screenUV);
                float sceneEye = LinearEyeDepth(rawD, _ZBufferParams);
                float depthFade = smoothstep(-0.08, max(_SoftDepthRange, 0.10), sceneEye - input.meta.z);

                float distFog = 0.0;
                if (_Stage8DepthFogParams.x > 1e-5)
                {
                    if (_Stage8DepthFogParams.z > _Stage8DepthFogParams.y + 1.0)
                        distFog = pow(saturate((input.meta.z - _Stage8DepthFogParams.y) / (_Stage8DepthFogParams.z - _Stage8DepthFogParams.y)), max(_Stage8DepthFogParams.w, 0.05)) * saturate(_Stage8DepthFogParams.x);
                    else
                        distFog = saturate(1.0 - exp(-max(0.0, input.meta.z - _Stage8DepthFogParams.y) * _Stage8DepthFogParams.x)) * 0.68;
                }

                float seed = input.meta.x;

                if (_FxMode > 1.5)
                {
                    float r = length(p);
                    if (r >= 1.0) discard;
                    float core = exp(-r * r * 14.0);
                    float halo = exp(-r * r * 3.8) * 0.45;
                    float a = saturate((core + halo) * input.color.a * depthFade);
                    float3 col = float3(1.0, 0.55, 0.14) * (2.8 * core + 0.9 * halo) * (1.0 - distFog);
                    return half4(col, a);
                }
                else if (_FxMode > 0.5)
                {
                    // Compact licking blackbody flame tongue (UV.y=0 at base, UV.y=1 at top in Unity)
                    float hNorm = saturate(input.uv.y);
                    float nWarp = Fbm3(float2(p.x * 2.1 + seed * 17.0, hNorm * 2.6 - _FxTime * 4.8 + seed * 11.0));
                    float nDetail = Fbm3(float2(p.x * 3.8 - seed * 9.0, hNorm * 3.4 - _FxTime * 6.2));
                    float pinch = lerp(0.82, 1.85, hNorm);
                    float2 fp = float2((p.x + (nWarp - 0.5) * 0.42 * hNorm) * pinch, p.y);
                    float r = length(fp);
                    if (r >= 1.05) discard;
                    float shape = saturate(1.0 - r * (0.86 + (0.5 - nDetail) * 0.58));
                    shape *= smoothstep(0.0, 0.14, hNorm) * smoothstep(1.0, 0.14, hNorm * (0.76 + 0.44 * nWarp));
                    float body = smoothstep(0.03, 0.46, shape);
                    float hot = pow(saturate(shape * (1.12 - 0.58 * hNorm)), 2.35);
                    float3 flameCol = lerp(float3(1.15, 0.09, 0.006), float3(2.85, 0.62, 0.035), smoothstep(0.06, 0.56, shape));
                    flameCol = lerp(flameCol, float3(3.65, 2.05, 0.42), hot * 0.68) * (1.0 - distFog * 0.85);
                    float a = saturate(body * input.color.a * depthFade);
                    return half4(flameCol * body, a);
                }
                else
                {
                    // 3D volumetric cauliflower smoke puff from procedural 4x4 atlas
                    float rQuad = length(p);
                    if (rQuad >= 1.0) discard;
                    float tileIdx = clamp(floor(input.meta.y), 0.0, 15.0);
                    float ty = floor(tileIdx * 0.25);
                    float tx = tileIdx - ty * 4.0;
                    float2 cellUV = lerp(float2(0.03, 0.03), float2(0.97, 0.97), input.uv);
                    float2 atlasUV = (float2(tx, ty) + cellUV) * 0.25;
                    float mipLod = saturate((input.meta.z - 45.0) / 140.0) * 0.75;
                    float4 atl = SAMPLE_TEXTURE2D_LOD(_SmokeAtlas, sampler_SmokeAtlas, atlasUV, mipLod);
                    float dens = atl.r;
                    if (dens < 0.01) discard;

                    float radialFeather = smoothstep(1.0, 0.90, rQuad);
                    float softErode = Fbm3(cellUV * 3.1 + float2(seed * 19.0, -_FxTime * 0.18));
                    float alphaShape = saturate(dens * smoothstep(0.06, 0.42, dens + (softErode - 0.45) * 0.28) * radialFeather);

                    float2 nxy = float2(atl.g * 2.0 - 1.0, atl.b * 2.0 - 1.0);
                    float nz = sqrt(max(0.12, 1.0 - min(0.88, dot(nxy, nxy))));
                    float3 worldN = normalize(input.rightW * nxy.x + input.upW * nxy.y + input.fwdW * nz);

                    float3 sdir = SafeNormalize(_SunDir.xyz);
                    float ndl = saturate(dot(worldN, sdir) * 0.55 + 0.45);
                    float ridge = atl.a;
                    float litMix = saturate(pow(ndl, 1.15) * (0.65 + 0.35 * ridge));

                    float3 sunLit = _SmokeLitColor.rgb * (0.35 + _SunColor.rgb * clamp(_SunEnergy * 0.36, 0.14, 1.18));
                    float3 col = lerp(_SmokeBaseColor.rgb, sunLit, litMix);
                    col *= input.color.rgb;

                    // Restrained fire underlight strictly near lower breach base (added cleanly after color tint)
                    float dFire = length(input.centerWS - _FireOriginWS.xyz);
                    float uGlow = exp(-dFire * 0.62) * smoothstep(0.15, -0.70, worldN.y) * _FireUnderlight;
                    col += _FireGlowColor.rgb * uGlow * (0.65 + 0.60 * ridge);
                    col = lerp(col, _Stage8HorizonFogColor.rgb, distFog);

                    float a = clamp(alphaShape * input.color.a * depthFade, 0.0, 0.88);
                    return half4(max(col, 0.0), a);
                }
            }
            ENDHLSL
        }
    }
}
