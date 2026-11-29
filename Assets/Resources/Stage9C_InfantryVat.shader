Shader "Stage9C/InfantryVat"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (0.58, 0.50, 0.38, 1)
        _TeamColor ("Default Team Color", Color) = (0.18, 0.44, 0.86, 1)
        _TeamColorAlpha ("Team Color Alpha", Range(0, 1)) = 0.75
        _CamoScale ("Camo Pattern Scale", Float) = 3.6
        _DustStrength ("Ground Dust Strength", Range(0, 1)) = 0.65
        _VatPosTex ("VAT Position Tex", 2D) = "black" {}
        _VatNormTex ("VAT Normal Tex", 2D) = "bump" {}
        _VatTexWidth ("VAT Texture Width", Float) = 1024
        _VatRowsPerFrame ("VAT Rows Per Frame", Float) = 1
        _VatEnable ("Enable VAT Vertex Fetch", Float) = 1
        _SandPatinaTex ("Sand Patina", 2D) = "white" {}
        _InstTeamColor ("Inst Team Color", Vector) = (0.18, 0.44, 0.86, 0)
        _InstAnim ("Inst Anim (frameA, frameB, blend, camoSeed)", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }

        HLSLINCLUDE
        #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseColor;
            float4 _TeamColor;
            float _TeamColorAlpha;
            float _CamoScale;
            float _DustStrength;
            float _VatTexWidth;
            float _VatRowsPerFrame;
            float _VatEnable;
        CBUFFER_END

        TEXTURE2D(_VatPosTex);
        TEXTURE2D(_VatNormTex);
        TEXTURE2D(_SandPatinaTex); SAMPLER(sampler_SandPatinaTex);

        UNITY_INSTANCING_BUFFER_START(Props)
            UNITY_DEFINE_INSTANCED_PROP(float4, _InstTeamColor) // rgb = team color, a = palette index (0..3)
            UNITY_DEFINE_INSTANCED_PROP(float4, _InstAnim)      // x = frameA, y = frameB, z = blend, w = camoSeed
        UNITY_INSTANCING_BUFFER_END(Props)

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

        float3 VatHash33(int3 p)
        {
            uint ux = (uint)(p.x + 8192);
            uint uy = (uint)(p.y + 8192);
            uint uz = (uint)(p.z + 8192);
            uint h1 = Stage8HashU(ux * 374761393u + uy * 668265263u + uz * 2147483647u + 31u);
            uint h2 = Stage8HashU(h1 ^ 0x9e3779b9u);
            uint h3 = Stage8HashU(h2 ^ 0x85ebca6bu);
            return float3((float)(h1 & 0x00ffffffu), (float)(h2 & 0x00ffffffu), (float)(h3 & 0x00ffffffu)) / 16777215.0;
        }

        float3 EvalInfantryCamo(float3 restPosOS, float camoSeed, float paletteIdx)
        {
            float3 shift = float3(frac(camoSeed * 0.173) * 17.0, frac(camoSeed * 0.317) * 13.0, frac(camoSeed * 0.591) * 19.0);
            int pMode = (int)(paletteIdx + 0.5);
            float3 p = (restPosOS + shift) * _CamoScale;
            int3 cell = (int3)floor(p * 1.9);
            float h = VatHash33(cell).x;

            if (pMode == 1) // Urban Digital Slate
            {
                if (h < 0.40) return float3(0.24, 0.26, 0.29);
                if (h < 0.72) return float3(0.12, 0.13, 0.15);
                return float3(0.45, 0.46, 0.47);
            }
            if (pMode == 2) // Woodland Olive
            {
                if (h < 0.38) return float3(0.18, 0.25, 0.14);
                if (h < 0.74) return float3(0.32, 0.37, 0.21);
                return float3(0.12, 0.15, 0.10);
            }
            if (pMode == 3) // Arid Rust
            {
                if (h < 0.40) return float3(0.46, 0.28, 0.18);
                if (h < 0.74) return float3(0.62, 0.46, 0.31);
                return float3(0.24, 0.18, 0.15);
            }
            // Desert Sand Default (0)
            if (h < 0.38) return float3(0.38, 0.27, 0.16);
            if (h < 0.74) return float3(0.59, 0.46, 0.29);
            return float3(0.23, 0.21, 0.15);
        }

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 color : COLOR;
            float2 uv0 : TEXCOORD0;
            float4 uv1 : TEXCOORD1;
            uint vertexID : SV_VertexID;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 posWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float3 restPos : TEXCOORD2;
            float4 color0 : COLOR;
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
        };

        Varyings Vert(Attributes input)
        {
            Varyings o;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, o);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

            float4 anim = UNITY_ACCESS_INSTANCED_PROP(Props, _InstAnim);
            float3 posOS, normOS;
            SampleVatPose(input.vertexID, anim, input.positionOS.xyz, input.normalOS, posOS, normOS);

            o.posWS = TransformObjectToWorld(posOS);
            o.normalWS = TransformObjectToWorldNormal(normOS);
            o.positionCS = TransformWorldToHClip(o.posWS);
            // Decode bind-pose rest position from UV0/UV1 so camo never swims across animated limbs
            o.restPos = float3(input.uv0.x * 4.0 - 2.0, input.uv0.y * 4.0 - 2.0, input.uv1.x * 4.0 - 2.0);
            o.color0 = input.color;
            return o;
        }

        half4 Frag(Varyings input) : SV_Target
        {
            UNITY_SETUP_INSTANCE_ID(input);
            Stage8ApplyPlanarClip(input.posWS);

            float4 instTeam = UNITY_ACCESS_INSTANCED_PROP(Props, _InstTeamColor);
            float4 instAnim = UNITY_ACCESS_INSTANCED_PROP(Props, _InstAnim);

            float3 posWS = input.posWS;
            float3 wn = normalize(input.normalWS);
            float3 viewVec = GetCameraPositionWS() - posWS;
            float viewDist = length(viewVec);
            float3 viewDir = viewVec / max(viewDist, 1e-4);
            float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
            float4 shadowCoord = TransformWorldToShadowCoord(posWS);

            int role = (int)round(input.color0.r * 5.0);
            float3 alb;
            float metallic = 0.05;
            float rough = 0.68;

            if (role == 1) // Skin
            {
                alb = float3(0.68, 0.50, 0.38);
                metallic = 0.0;
                rough = 0.74;
            }
            else if (role == 2) // Boots
            {
                alb = float3(0.24, 0.17, 0.11);
                metallic = 0.05;
                rough = 0.62;
            }
            else if (role == 3) // Gear
            {
                alb = float3(0.20, 0.22, 0.18);
                metallic = 0.04;
                rough = 0.78;
            }
            else if (role == 4) // GunMetal
            {
                alb = float3(0.09, 0.10, 0.11);
                metallic = 0.62;
                rough = 0.40;
            }
            else if (role == 5) // Optics
            {
                alb = float3(0.05, 0.12, 0.18);
                metallic = 0.12;
                rough = 0.20;
            }
            else // 0 = Uniform with procedural camo + team color mask
            {
                float3 teamRgb = (dot(instTeam.rgb, float3(1, 1, 1)) > 0.001) ? instTeam.rgb : _TeamColor.rgb;
                float3 camoCol = EvalInfantryCamo(input.restPos, instAnim.w, instTeam.a);
                float isTeam = step(0.5, input.color0.g);
                float3 camoSrgb = pow(max(camoCol, 1e-5), 1.0 / 2.2);
                float3 tcSrgb = pow(max(teamRgb, 1e-5), 1.0 / 2.2);
                alb = pow(max(lerp(camoSrgb, tcSrgb, saturate(isTeam * _TeamColorAlpha)), 0.0), 2.2);
            }

            float hAbove = (_Stage8HasTerrainHeight > 0.5) ? max(0.0, posWS.y - Stage8SampleGroundHeight(posWS)) : max(0.0, input.restPos.y);
            float dustMask = saturate((1.0 - smoothstep(0.0, 0.75, hAbove)) * 0.45 * _DustStrength);
            float3 dustCol = lerp(float3(0.42, 0.18, 0.07), float3(0.14, 0.05, 0.02), saturate(_Stage8Wetness));
            alb = lerp(alb, dustCol, dustMask);
            rough = lerp(rough, 0.90, dustMask);

            half contactAo = (half)lerp(0.62, 1.0, smoothstep(0.0, 0.35, hAbove));
            return half4(Stage8EvaluateLitPBR(
                posWS, wn, viewDir, shadowCoord, screenUV,
                (half3)alb, (half)metallic, (half)rough, contactAo,
                0.0h, 0.94h, 0.0h, 0.0h, 1.0h), 1.0h);
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Cull Back ZWrite On ZTest LEqual
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile _ _STAGE8_PLANAR_CLIP
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull Back ZWrite On ColorMask 0
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex SV
            #pragma fragment SF
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            struct A { float4 p : POSITION; float3 n : NORMAL; uint vid : SV_VertexID; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 c : SV_POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            V SV(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                float4 anim = UNITY_ACCESS_INSTANCED_PROP(Props, _InstAnim);
                float3 posOS, normOS;
                SampleVatPose(i.vid, anim, i.p.xyz, i.n, posOS, normOS);
                float3 w = TransformObjectToWorld(posOS);
                float3 nw = TransformObjectToWorldNormal(normOS);
                o.c = TransformWorldToHClip(ApplyShadowBias(w, nw, _LightDirection));
                #if UNITY_REVERSED_Z
                o.c.z = min(o.c.z, UNITY_NEAR_CLIP_VALUE);
                #else
                o.c.z = max(o.c.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                return o;
            }
            half4 SF(V i) : SV_Target { UNITY_SETUP_INSTANCE_ID(i); return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            Cull Back ZWrite On ColorMask R
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DV
            #pragma fragment DF
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct A { float4 p : POSITION; float3 n : NORMAL; uint vid : SV_VertexID; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 c : SV_POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            V DV(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                float4 anim = UNITY_ACCESS_INSTANCED_PROP(Props, _InstAnim);
                float3 posOS, normOS;
                SampleVatPose(i.vid, anim, i.p.xyz, i.n, posOS, normOS);
                o.c = TransformObjectToHClip(posOS);
                return o;
            }
            half4 DF(V i) : SV_Target { UNITY_SETUP_INSTANCE_ID(i); return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormals" }
            Cull Back ZWrite On
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DNV
            #pragma fragment DNF
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct A { float4 p : POSITION; float3 n : NORMAL; uint vid : SV_VertexID; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 c : SV_POSITION; float3 n : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            V DNV(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                float4 anim = UNITY_ACCESS_INSTANCED_PROP(Props, _InstAnim);
                float3 posOS, normOS;
                SampleVatPose(i.vid, anim, i.p.xyz, i.n, posOS, normOS);
                o.c = TransformObjectToHClip(posOS);
                o.n = TransformObjectToWorldNormal(normOS);
                return o;
            }
            half4 DNF(V i) : SV_Target { UNITY_SETUP_INSTANCE_ID(i); return half4(NormalizeNormalPerPixel(i.n), 0); }
            ENDHLSL
        }
    }
}
