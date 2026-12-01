Shader "Stage12/CoastalTerrain"
{
    Properties
    {
        _SpecScale ("Specular Strength", Float) = 0.08
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }

        Pass
        {
            Name "Stage12CoastalForward"
            Tags { "LightMode"="UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float4 color : COLOR;
                float fogCoord : TEXCOORD2;
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                o.posWS = TransformObjectToWorld(input.positionOS.xyz);
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.positionCS = TransformWorldToHClip(o.posWS);
                o.color = input.color;
                o.fogCoord = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 flatN = normalize(cross(ddy(input.posWS), ddx(input.posWS)));
                if (flatN.y < 0.0) flatN = -flatN;

                float4 shadowCoord = TransformWorldToShadowCoord(input.posWS);
                Light sun = GetMainLight(shadowCoord);
                float3 lDir = normalize(sun.direction);
                float3 skyAmb = max(SampleSH(flatN), float3(0.08, 0.08, 0.10));

                float ndotl = saturate(dot(flatN, lDir)) * sun.shadowAttenuation;
                float3 albedo = input.color.rgb;
                float3 lit = albedo * (skyAmb * 0.72 + sun.color * (0.20 + 0.85 * ndotl));
                lit = MixFog(lit, input.fogCoord);
                return half4(lit, 1.0);
            }
            ENDHLSL
        }
    }
}
