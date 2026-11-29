Shader "Stage9B/HeadlightBeam"
{
    Properties
    {
        _BaseColor ("Base Beam Color", Color) = (1.0, 0.90, 0.68, 1.0)
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+5" }

        Pass
        {
            Name "BeamAdditive"
            Tags { "LightMode"="UniversalForward" }
            Blend One One
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
            CBUFFER_END

            UNITY_INSTANCING_BUFFER_START(Props)
                UNITY_DEFINE_INSTANCED_PROP(float4, _InstBeamColor)
            UNITY_INSTANCING_BUFFER_END(Props)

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
                float4 color0 : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                float3 ws = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(ws);
                o.uv = input.uv;
                o.color0 = input.color;
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float4 instCol = UNITY_ACCESS_INSTANCED_PROP(Props, _InstBeamColor);
                float3 rgb = (dot(instCol.rgb, float3(1, 1, 1)) > 0.001) ? instCol.rgb : _BaseColor.rgb;
                float alpha = instCol.a * input.color0.a;
                // uv.x = lateral (-1..1 across cone, 0 at flare center), uv.y = forward distance (0..1)
                float edgeSoft = 1.0 - saturate(abs(input.uv.x));
                float longFade = pow(1.0 - saturate(input.uv.y), 1.45);
                float intensity = edgeSoft * edgeSoft * longFade * alpha;
                return half4(rgb * intensity, 1.0h);
            }
            ENDHLSL
        }
    }
}
