Shader "Stage8F/CloudShadow"
{
    Properties
    {
    }
    SubShader
    {
        // ShadowCaster-only canopy: casts real sparse cloud shadow dapples without visible sky billboards
        Tags { "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+100" }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull Off ZWrite On ColorMask 0
            HLSLPROGRAM
            #pragma vertex SV
            #pragma fragment SF
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            struct A { float4 p : POSITION; float3 n : NORMAL; };
            struct V { float4 c : SV_POSITION; };
            V SV(A i)
            {
                V o;
                float3 w = TransformObjectToWorld(i.p.xyz);
                float3 nw = TransformObjectToWorldNormal(i.n);
                o.c = TransformWorldToHClip(ApplyShadowBias(w, nw, _LightDirection));
                #if UNITY_REVERSED_Z
                o.c.z = min(o.c.z, UNITY_NEAR_CLIP_VALUE);
                #else
                o.c.z = max(o.c.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                return o;
            }
            half4 SF(V i) : SV_Target { return 0; }
            ENDHLSL
        }
    }
}
