Shader "Stage14/StructureLowPoly"
{
    Properties
    {
        _SpecularScale ("Specular Strength", Float) = 0.42
        _EmissiveBoost ("Emissive Boost", Float) = 1.15
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }

        Pass
        {
            Name "Stage14StructureForward"
            Tags { "LightMode"="UniversalForward" }
            Cull Off
            ZWrite On

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _SpecularScale;
                float _EmissiveBoost;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float4 color : COLOR;
                float2 uv0 : TEXCOORD0; // x = emissive intensity, y = scorch darkening [0..1]
                float2 uv1 : TEXCOORD1; // x = metallic [0..1], y = unused
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                float4 color : COLOR;
                float3 meta : TEXCOORD1; // x = emissive, y = scorch, z = metallic
                float fogCoord : TEXCOORD2;
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                o.posWS = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.posWS);
                o.color = input.color;
                o.meta = float3(input.uv0.x, input.uv0.y, input.uv1.x);
                o.fogCoord = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 viewDir = normalize(GetCameraPositionWS() - input.posWS);
                float3 flatN = normalize(cross(ddy(input.posWS), ddx(input.posWS)));
                if (dot(flatN, viewDir) < 0.0) flatN = -flatN;

                Light mainLight = GetMainLight();
                float3 lDir = normalize(mainLight.direction);
                float ndotl = saturate(dot(flatN, lDir));
                float facetShade = lerp(ndotl, floor(ndotl * 4.0) / 4.0, 0.45);
                float3 skyAmb = max(SampleSH(flatN), float3(0.12, 0.14, 0.18));

                float3 albedo = input.color.rgb;
                float emissive = input.meta.x;
                float scorch = saturate(input.meta.y);
                float metallic = saturate(input.meta.z);

                // Scorch darkens damaged edges cleanly into matte charcoal soot
                albedo = lerp(albedo, float3(0.055, 0.052, 0.050), scorch * 0.85);
                metallic *= (1.0 - scorch);

                float3 halfV = normalize(lDir + viewDir);
                float specPow = lerp(24.0, 64.0, metallic);
                float3 specCol = lerp(float3(1, 1, 1), albedo, metallic);
                float spec = pow(saturate(dot(flatN, halfV)), specPow) * _SpecularScale * lerp(0.55, 1.45, metallic) * (1.0 - scorch);

                float3 lit = albedo * lerp(1.0, 0.55, metallic * 0.5) * (skyAmb * 0.82 + mainLight.color * (0.24 + 0.92 * facetShade))
                           + specCol * mainLight.color * spec
                           + albedo * (emissive * _EmissiveBoost * (1.0 - scorch * 0.65));

                lit = MixFog(lit, input.fogCoord);
                return half4(lit, 1.0h);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull Off
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex VertShadow
            #pragma fragment FragShadow
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct AttrS { float4 positionOS : POSITION; };
            struct VaryS { float4 positionCS : SV_POSITION; };

            VaryS VertShadow(AttrS input)
            {
                VaryS o;
                float3 ws = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(ws);
                return o;
            }

            half4 FragShadow(VaryS i) : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            Cull Off
            ZWrite On
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex VertDepth
            #pragma fragment FragDepth
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct AttrD { float4 positionOS : POSITION; };
            struct VaryD { float4 positionCS : SV_POSITION; };

            VaryD VertDepth(AttrD input)
            {
                VaryD o;
                o.positionCS = TransformWorldToHClip(TransformObjectToWorld(input.positionOS.xyz));
                return o;
            }

            half4 FragDepth(VaryD i) : SV_Target { return 0; }
            ENDHLSL
        }
    }
}
