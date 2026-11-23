Shader "Stage8F/RainDepthBake"
{
    Properties {}
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Cull Off ZWrite On ZTest LEqual
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct A { float4 posOS : POSITION; };
            struct V { float4 posCS : SV_POSITION; float worldY : TEXCOORD0; };
            V vert(A i)
            {
                V o;
                float3 ws = TransformObjectToWorld(i.posOS.xyz);
                o.posCS = TransformWorldToHClip(ws);
                o.worldY = ws.y;
                return o;
            }
            float4 frag(V i) : SV_Target { return float4(i.worldY, 0, 0, 1); }
            ENDHLSL
        }
    }
}
