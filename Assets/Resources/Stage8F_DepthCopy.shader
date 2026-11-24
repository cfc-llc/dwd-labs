// 2026-11-24 Claude Opus 5.5 (claude.ai): copies a camera depth buffer into a float colour target so the
// runtime rain-occlusion builder (Stage8RainOccRuntime) can read it back. Lives in Resources so builds include it.
Shader "Hidden/Stage8F/DepthCopy"
{
    Properties { _DepthTex ("Depth", 2D) = "white" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            UNITY_DECLARE_DEPTH_TEXTURE(_DepthTex);
            float4 frag(v2f_img i) : SV_Target
            {
                float d = SAMPLE_DEPTH_TEXTURE(_DepthTex, i.uv);
                return float4(d, d, d, 1);
            }
            ENDCG
        }
    }
}
