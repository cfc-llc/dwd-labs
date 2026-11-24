Shader "Stage8F/Lightning"
{
    Properties
    {
        _Intensity ("Intensity", Float) = 1.0
        _CoreColor ("Core Color", Color) = (0.92, 0.97, 1.0, 1)
        _HaloColor ("Halo Color", Color) = (0.32, 0.58, 1.0, 1)
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+10" "IgnoreProjector"="True" }
        Cull Off
        ZWrite Off
        Blend One One

        Pass
        {
            Name "Stage8Lightning"
            Tags { "LightMode"="Stage8FPostFogFX" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Intensity;
                float4 _CoreColor;
                float4 _HaloColor;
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
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.uv = input.uv;
                o.color = input.color;
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float edge = saturate(1.0 - abs(input.uv.x - 0.5) * 2.0);
                float core = pow(edge, 4.2);
                float halo = pow(edge, 1.35) * 0.55;
                float branchAtt = input.color.a;
                float3 bolt = (_CoreColor.rgb * (core * 16.0) + _HaloColor.rgb * (halo * 3.8)) * input.color.rgb * (_Intensity * branchAtt);
                return half4(bolt, saturate((core + halo) * branchAtt * _Intensity));
            }
            ENDHLSL
        }
    }
}
