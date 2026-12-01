Shader "Stage13/CustomPaintUnit"
{
    Properties
    {
        _PaintTex ("Custom Doodle Paint Tex", 2D) = "white" {}
        _BaseTint ("Non-Paintable Base Tint", Color) = (0.16, 0.17, 0.19, 1)
        _MappingMode ("Mapping Mode (0=Triplanar,1=Wrap,2=RawUV)", Float) = 0.0
        _PatternScale ("Pattern Scale", Float) = 0.52
        _BlendSharpness ("Triplanar Blend Sharpness", Float) = 7.0
        _MaskMode ("Part Mask (0=All,1=AvoidNonArmor)", Float) = 1.0
        _IsPaintablePart ("Is Paintable Submesh", Float) = 1.0
        _PartBindOffset ("Bind-Pose Origin Offset (m)", Vector) = (0, 0, 0, 0)
        _UnitSpan ("Unit Pattern Span (m)", Float) = 1.0

        _VatPosTex ("VAT Position Tex", 2D) = "black" {}
        _VatNormTex ("VAT Normal Tex", 2D) = "bump" {}
        _VatTexWidth ("VAT Texture Width", Float) = 1024
        _VatRowsPerFrame ("VAT Rows Per Frame", Float) = 1
        _VatEnable ("Enable VAT Vertex Fetch", Float) = 0.0
        _VatFrame ("VAT Frame (fA, fB, blend, 0)", Vector) = (0, 0, 0, 0)
        _SpecularScale ("Specular Strength", Float) = 0.35
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }

        Pass
        {
            Name "Stage13CustomPaintForward"
            Tags { "LightMode"="UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fog

            #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseTint;
                float _MappingMode;
                float _PatternScale;
                float _BlendSharpness;
                float _MaskMode;
                float _IsPaintablePart;
                float4 _PartBindOffset;
                float _UnitSpan;
                float _VatTexWidth;
                float _VatRowsPerFrame;
                float _VatEnable;
                float4 _VatFrame;
                float _SpecularScale;
            CBUFFER_END

            TEXTURE2D(_PaintTex); SAMPLER(sampler_PaintTex);
            TEXTURE2D(_VatPosTex);
            TEXTURE2D(_VatNormTex);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 color : COLOR;
                float2 uv0 : TEXCOORD0;
                float4 uv1 : TEXCOORD1;
                uint vertexID : SV_VertexID;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 bindPos : TEXCOORD2;
                float3 bindNormal : TEXCOORD3;
                float2 rawUv : TEXCOORD4;
                float4 color0 : COLOR;
                float fogCoord : TEXCOORD5;
            };

            void SampleVatPose(uint vid, float4 anim, float3 fallbackPos, float3 fallbackNorm, out float3 posOS, out float3 normOS)
            {
                if (_VatEnable > 0.5)
                {
                    int w = max(1, (int)(_VatTexWidth + 0.5));
                    int rpf = max(1, (int)(_VatRowsPerFrame + 0.5));
                    int x = (int)(vid % (uint)w);
                    int row = (int)(vid / (uint)w);
                    int yA = max(0, (int)(anim.x + 0.5)) * rpf + row;
                    int yB = max(0, (int)(anim.y + 0.5)) * rpf + row;
                    float b = saturate(anim.z);

                    float3 pA = LOAD_TEXTURE2D_LOD(_VatPosTex, int2(x, yA), 0).xyz;
                    float3 pB = LOAD_TEXTURE2D_LOD(_VatPosTex, int2(x, yB), 0).xyz;
                    float3 nA = LOAD_TEXTURE2D_LOD(_VatNormTex, int2(x, yA), 0).xyz;
                    float3 nB = LOAD_TEXTURE2D_LOD(_VatNormTex, int2(x, yB), 0).xyz;

                    posOS = lerp(pA, pB, b);
                    normOS = SafeNormalize(lerp(nA, nB, b));
                }
                else
                {
                    posOS = fallbackPos;
                    normOS = SafeNormalize(fallbackNorm);
                }
            }

            Varyings Vert(Attributes input)
            {
                Varyings o;
                float3 posOS, normOS;
                SampleVatPose(input.vertexID, _VatFrame, input.positionOS.xyz, input.normalOS, posOS, normOS);

                o.posWS = TransformObjectToWorld(posOS);
                o.normalWS = TransformObjectToWorldNormal(normOS);
                o.positionCS = TransformWorldToHClip(o.posWS);

                if (_VatEnable > 0.5)
                {
                    // Bind-pose coordinate encoded in UV0/UV1 so painted doodles stay locked to running infantry limbs
                    float3 restPos = float3(input.uv0.x * 4.0 - 2.0, input.uv0.y * 4.0 - 2.0, input.uv1.x * 4.0 - 2.0);
                    o.bindPos = (restPos + _PartBindOffset.xyz) * _UnitSpan;
                    o.bindNormal = normOS;
                }
                else
                {
                    float3 objScale = float3(
                        length(float3(UNITY_MATRIX_M[0].x, UNITY_MATRIX_M[1].x, UNITY_MATRIX_M[2].x)),
                        length(float3(UNITY_MATRIX_M[0].y, UNITY_MATRIX_M[1].y, UNITY_MATRIX_M[2].y)),
                        length(float3(UNITY_MATRIX_M[0].z, UNITY_MATRIX_M[1].z, UNITY_MATRIX_M[2].z))
                    );
                    float3 scaledOS = input.positionOS.xyz * objScale;
                    float3 metricNormOS = SafeNormalize(input.normalOS / max(objScale, 1e-4));
                    o.bindPos = (scaledOS + _PartBindOffset.xyz) * _UnitSpan;
                    o.bindNormal = metricNormOS;
                }

                o.rawUv = input.uv0;
                o.color0 = input.color;
                o.fogCoord = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            float3 SampleDoodleColor(float3 bindPos, float3 bindN, float2 rawUv)
            {
                int mode = (int)(_MappingMode + 0.5);
                float3 p = bindPos * _PatternScale;

                if (mode == 0)
                {
                    // Mode 0: Object-Space Triplanar with sign-locked projections & sharp Low-Poly weights
                    float3 an = abs(SafeNormalize(bindN));
                    float3 w = pow(max(an, 1e-4), max(1.0, _BlendSharpness));
                    w /= max(1e-4, w.x + w.y + w.z);

                    float2 uvX = float2(p.z * (bindN.x >= 0.0 ? -1.0 : 1.0), p.y) + 0.5;
                    float2 uvY = float2(p.x, p.z * (bindN.y >= 0.0 ? 1.0 : -1.0)) + 0.5;
                    float2 uvZ = float2(p.x * (bindN.z >= 0.0 ? 1.0 : -1.0), p.y) + 0.5;

                    float3 cx = SAMPLE_TEXTURE2D(_PaintTex, sampler_PaintTex, uvX).rgb;
                    float3 cy = SAMPLE_TEXTURE2D(_PaintTex, sampler_PaintTex, uvY).rgb;
                    float3 cz = SAMPLE_TEXTURE2D(_PaintTex, sampler_PaintTex, uvZ).rgb;
                    return cx * w.x + cy * w.y + cz * w.z;
                }
                else if (mode == 1)
                {
                    // Mode 1: Unified Cylindrical side wrap + Top-Down roof/glacis blend
                    float ang = atan2(p.x, p.z) * (0.5 / PI) + 0.5;
                    float2 uvSide = float2(ang * 2.0, p.y * 0.55 + 0.5);
                    float2 uvTop = float2(p.x * 0.35 + 0.5, p.z * 0.35 + 0.5);
                    float topBlend = smoothstep(0.45, 0.78, abs(SafeNormalize(bindN).y));
                    float3 cSide = SAMPLE_TEXTURE2D(_PaintTex, sampler_PaintTex, uvSide).rgb;
                    float3 cTop = SAMPLE_TEXTURE2D(_PaintTex, sampler_PaintTex, uvTop).rgb;
                    return lerp(cSide, cTop, topBlend);
                }
                else
                {
                    // Mode 2: Raw UV control group (reveals UV-island cuts & stretch on untextured/VAT meshes)
                    float2 uvR = (_VatEnable > 0.5) ? (rawUv * 3.5 * _PatternScale + 0.15) : (rawUv * (_PatternScale * 1.9));
                    return SAMPLE_TEXTURE2D(_PaintTex, sampler_PaintTex, uvR).rgb;
                }
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 posWS = input.posWS;
                float3 wn = SafeNormalize(input.normalWS);
                float3 viewDir = SafeNormalize(GetCameraPositionWS() - posWS);

                // For VAT infantry use bind-pose triangle cross normal so pattern doesn't shimmer across bending joints
                float3 bindN = input.bindNormal;
                if (_VatEnable > 0.5)
                {
                    float3 bCross = cross(ddy(input.bindPos), ddx(input.bindPos));
                    if (dot(bCross, bCross) > 1e-7)
                        bindN = SafeNormalize(bCross);
                }

                float3 albedo = _BaseTint.rgb;
                float metallic = 0.08;
                float rough = 0.62;
                bool shouldPaint = true;

                if (_MaskMode > 0.5)
                {
                    if (_VatEnable > 0.5)
                    {
                        int role = (int)round(input.color0.r * 5.0);
                        if (role == 1)      { albedo = float3(0.68, 0.50, 0.38); metallic = 0.0; rough = 0.74; shouldPaint = false; } // Skin
                        else if (role == 2) { albedo = float3(0.22, 0.16, 0.11); metallic = 0.05; rough = 0.65; shouldPaint = false; } // Boots
                        else if (role == 3) { albedo = float3(0.21, 0.23, 0.19); metallic = 0.04; rough = 0.78; shouldPaint = false; } // Gear
                        else if (role == 4) { albedo = float3(0.09, 0.10, 0.11); metallic = 0.65; rough = 0.38; shouldPaint = false; } // Rifle metal
                        else if (role == 5) { albedo = float3(0.06, 0.15, 0.24); metallic = 0.15; rough = 0.20; shouldPaint = false; } // Optics
                    }
                    else if (_IsPaintablePart < 0.5)
                    {
                        shouldPaint = false;
                    }
                }

                if (shouldPaint)
                {
                    albedo = SampleDoodleColor(input.bindPos, bindN, input.rawUv);
                    rough = 0.55;
                    metallic = 0.06;
                }

                Light mainLight = GetMainLight();
                float3 lDir = normalize(mainLight.direction);
                float ndotl = saturate(dot(wn, lDir));
                float3 skyAmb = max(SampleSH(wn), float3(0.14, 0.17, 0.21));
                float3 halfV = normalize(lDir + viewDir);
                float spec = pow(saturate(dot(wn, halfV)), lerp(28.0, 64.0, 1.0 - rough)) * _SpecularScale * (1.0 - rough * 0.4);
                float rim = pow(1.0 - saturate(dot(wn, viewDir)), 3.2) * 0.10;

                float3 lit = albedo * (skyAmb * 0.85 + mainLight.color * (0.28 + 0.92 * ndotl))
                           + mainLight.color * spec
                           + float3(0.20, 0.28, 0.36) * rim;
                lit = MixFog(lit, input.fogCoord);
                return half4(lit, 1.0h);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            Cull Back
            ZWrite On
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex VertDepth
            #pragma fragment FragDepth

            #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseTint;
                float _MappingMode;
                float _PatternScale;
                float _BlendSharpness;
                float _MaskMode;
                float _IsPaintablePart;
                float4 _PartBindOffset;
                float _UnitSpan;
                float _VatTexWidth;
                float _VatRowsPerFrame;
                float _VatEnable;
                float4 _VatFrame;
                float _SpecularScale;
            CBUFFER_END

            TEXTURE2D(_VatPosTex);
            TEXTURE2D(_VatNormTex);

            struct AttrD
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                uint vertexID : SV_VertexID;
            };
            struct VaryD { float4 positionCS : SV_POSITION; };

            VaryD VertDepth(AttrD input)
            {
                VaryD o;
                float3 posOS = input.positionOS.xyz;
                if (_VatEnable > 0.5)
                {
                    int w = max(1, (int)(_VatTexWidth + 0.5));
                    int rpf = max(1, (int)(_VatRowsPerFrame + 0.5));
                    int x = (int)(input.vertexID % (uint)w);
                    int row = (int)(input.vertexID / (uint)w);
                    int yA = max(0, (int)(_VatFrame.x + 0.5)) * rpf + row;
                    int yB = max(0, (int)(_VatFrame.y + 0.5)) * rpf + row;
                    float3 pA = LOAD_TEXTURE2D_LOD(_VatPosTex, int2(x, yA), 0).xyz;
                    float3 pB = LOAD_TEXTURE2D_LOD(_VatPosTex, int2(x, yB), 0).xyz;
                    posOS = lerp(pA, pB, saturate(_VatFrame.z));
                }
                o.positionCS = TransformWorldToHClip(TransformObjectToWorld(posOS));
                return o;
            }

            half4 FragDepth(VaryD i) : SV_Target { return 0; }
            ENDHLSL
        }
    }
}
