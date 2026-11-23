Shader "Stage8F/RainMist"
{
    Properties
    {
        _Tint ("Splash Mist Tint", Color) = (0.72, 0.78, 0.84, 0.18)
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+2" }

        Pass
        {
            Name "RainMistForward"
            Cull Off ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Tint;
            CBUFFER_END

            struct Attributes
            {
                float4 posOS : POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 posCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 posWS : TEXCOORD1;
                float4 col : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes i)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.posWS = TransformObjectToWorld(i.posOS.xyz);
                o.posCS = TransformWorldToHClip(o.posWS);
                o.uv = i.uv;
                o.col = i.color;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                if (_Stage8RainIntensity <= 0.01 || _Stage8RainMotionActive < 0.5) discard;
                if (Stage8SampleRainShelter(i.posWS) > 0.55) discard;

                float2 screenUV = GetNormalizedScreenSpaceUV(i.posCS);
                float sceneEye = LinearEyeDepth(SampleSceneDepth(screenUV), _ZBufferParams);
                float curEye = LinearEyeDepth(i.posCS.z, _ZBufferParams);
                // Strictly soft ground-hugging spray fading cleanly above ground
                float depthSoft = saturate((sceneEye - curEye) * 1.1);
                float2 d = i.uv * 2.0 - 1.0;
                float radial = exp(-dot(d, d) * 3.4);
                float crownMask = smoothstep(-0.3, 0.8, 1.0 - abs(i.uv.y - 0.35) * 1.6);

                float alpha = radial * crownMask * depthSoft * i.col.a * _Tint.a * _Stage8RainIntensity;
                if (alpha < 0.004) discard;
                return half4(_Tint.rgb * i.col.rgb, alpha);
            }
            ENDHLSL
        }
    }
}
