Shader "Stage8F/LookDevGlass"
{
    Properties
    {
        _Tint ("Glass Optical Tint", Color) = (0.88, 0.96, 0.96, 1)
        _IOR ("Index of Refraction", Range(1.1, 1.8)) = 1.52
        _IsCanopyGlass ("Is Cockpit Canopy Glass", Float) = 0.0
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-20" }

        Pass
        {
            Name "LookDevGlassForward"
            Tags { "LightMode"="UniversalForward" }
            Cull Back ZWrite On
            Blend Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ REFLECTION_PROBE_ROTATION
            #pragma multi_compile_instancing

            #include "Assets/Stage8/Shaders/Stage8FCommon.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Tint;
                float _IOR;
                float _IsCanopyGlass;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 posOS : TEXCOORD2;
                float3 normalOS : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.posOS = input.positionOS.xyz;
                o.normalOS = input.normalOS;
                o.posWS = TransformObjectToWorld(input.positionOS.xyz);
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.positionCS = TransformWorldToHClip(o.posWS);
                return o;
            }

            // Snap continuous unit direction toward nearest icosahedral/sub-icosahedral crystal facet
            // so back-wall refraction & TIR exhibit real faceted prism cuts rather than a smooth convex ball.
            float3 QuantizeCrystalNormalOS(float3 dirOS)
            {
                const float3 icoFaces[10] =
                {
                    float3( 0.57735027,  0.57735027,  0.57735027),
                    float3( 0.57735027,  0.57735027, -0.57735027),
                    float3( 0.57735027, -0.57735027,  0.57735027),
                    float3( 0.57735027, -0.57735027, -0.57735027),
                    float3(        0.0,  0.93417236,  0.35682209),
                    float3(        0.0,  0.93417236, -0.35682209),
                    float3( 0.35682209,         0.0,  0.93417236),
                    float3(-0.35682209,         0.0,  0.93417236),
                    float3( 0.93417236,  0.35682209,         0.0),
                    float3( 0.93417236, -0.35682209,         0.0)
                };

                float bestAbs = -1.0;
                float3 bestFace = dirOS;
                [unroll]
                for (int k = 0; k < 10; k++)
                {
                    float d = dot(dirOS, icoFaces[k]);
                    if (abs(d) > bestAbs)
                    {
                        bestAbs = abs(d);
                        bestFace = (d >= 0.0) ? icoFaces[k] : -icoFaces[k];
                    }
                }

                // Subdivide once toward closest icosahedron vertex for ~32 distinct optical facets
                const float3 icoVerts[6] =
                {
                    float3(       0.0,  0.52573111,  0.85065081),
                    float3(       0.0,  0.52573111, -0.85065081),
                    float3(0.52573111,  0.85065081,         0.0),
                    float3(-0.52573111, 0.85065081,         0.0),
                    float3(0.85065081,         0.0,  0.52573111),
                    float3(0.85065081,         0.0, -0.52573111)
                };
                float bestV = -1.0;
                float3 bestVert = bestFace;
                [unroll]
                for (int j = 0; j < 6; j++)
                {
                    float dv = dot(dirOS, icoVerts[j]);
                    if (abs(dv) > bestV)
                    {
                        bestV = abs(dv);
                        bestVert = (dv >= 0.0) ? icoVerts[j] : -icoVerts[j];
                    }
                }
                float3 faceted = normalize(lerp(bestFace, bestVert, step(bestAbs * 1.03, bestV) * 0.52));
                return normalize(lerp(dirOS, faceted, 0.88));
            }

            // Analytical 2-to-3 surface internal ray trace through faceted crystal sphere proxy
            void TraceCrystalRay(
                float3 pRelWS,
                float3 rayInWS,
                float3 nFrontWS,
                float R,
                float ior,
                out float3 exitDirWS,
                out float3 exitPosRelWS,
                out float3 internalReflDirWS,
                out float internalReflFrac,
                out float pathLen,
                out float tirFlag)
            {
                float3 R1 = refract(rayInWS, nFrontWS, 1.0 / ior);
                if (dot(R1, R1) < 1e-4)
                    R1 = reflect(rayInWS, nFrontWS);
                R1 = normalize(R1);

                // First back-wall chord intersection on bounding sphere proxy
                float t1 = max(-2.0 * dot(pRelWS, R1), 0.10 * R);
                float3 pExit1 = pRelWS + R1 * t1;
                float3 nBackOS = QuantizeCrystalNormalOS(SafeNormalize(TransformWorldToObjectDir(SafeNormalize(pExit1))));
                float3 N2 = SafeNormalize(TransformObjectToWorldDir(nBackOS));

                // Internal reflection off back facet (always computed for dual-layer internal gleam)
                float3 R_tir = reflect(R1, -N2);
                internalReflDirWS = normalize(R_tir);
                float cosI2 = saturate(dot(R1, N2));
                float f0Int = pow((ior - 1.0) / (ior + 1.0), 2.0);
                // Critical angle cosTheta_c = sqrt(1 - 1/ior^2); remap smoothly up to critical angle
                float cosCrit = sqrt(max(1.0 - 1.0 / (ior * ior), 0.0));
                float uInt = saturate((cosI2 - cosCrit) / max(1.0 - cosCrit, 1e-3));
                internalReflFrac = f0Int + (1.0 - f0Int) * pow(1.0 - uInt, 4.0);

                float3 R2 = refract(R1, -N2, ior);
                if (dot(R2, R2) > 1e-4)
                {
                    exitDirWS = normalize(R2);
                    exitPosRelWS = pExit1;
                    pathLen = t1;
                    tirFlag = 0.0;
                    return;
                }

                // Bounce 2 (Total Internal Reflection at back facet -> second crystal exit)
                float t2 = max(-2.0 * dot(pExit1, R_tir), 0.10 * R);
                float3 pExit2 = pExit1 + R_tir * t2;
                float3 nBack2OS = QuantizeCrystalNormalOS(SafeNormalize(TransformWorldToObjectDir(SafeNormalize(pExit2))));
                float3 N3 = SafeNormalize(TransformObjectToWorldDir(nBack2OS));
                float3 R3 = refract(R_tir, -N3, ior);
                if (dot(R3, R3) > 1e-4)
                {
                    exitDirWS = normalize(R3);
                    exitPosRelWS = pExit2;
                    pathLen = t1 + t2;
                    tirFlag = 1.0;
                    return;
                }

                // Bounce 3 fallback if steep triple-bounce trapped in rim facet
                float3 R_tir2 = reflect(R_tir, -N3);
                float t3 = max(-2.0 * dot(pExit2, R_tir2), 0.10 * R);
                float3 pExit3 = pExit2 + R_tir2 * t3;
                float3 nBack3OS = QuantizeCrystalNormalOS(SafeNormalize(TransformWorldToObjectDir(SafeNormalize(pExit3))));
                float3 N4 = SafeNormalize(TransformObjectToWorldDir(nBack3OS));
                float3 R4 = refract(R_tir2, -N4, ior);
                exitDirWS = (dot(R4, R4) > 1e-4) ? normalize(R4) : normalize(R_tir2);
                exitPosRelWS = pExit3;
                pathLen = t1 + t2 + t3;
                tirFlag = 1.0;
            }

            float3 SampleExitRadiance(
                float3 centerWS,
                float3 exitPosRelWS,
                float3 exitDirWS,
                float3 viewDirWS,
                float viewDist,
                float2 baseScreenUV)
            {
                float focalDist = clamp(viewDist * 1.15, 2.4, 14.0);
                float3 farPtWS = centerWS + exitPosRelWS + exitDirWS * focalDist;
                float4 clipPt = TransformWorldToHClip(farPtWS);
                float4 scrPos = ComputeScreenPos(clipPt);
                float2 projUV = scrPos.xy / max(abs(scrPos.w), 1e-4);

                float edgeW = smoothstep(0.01, 0.12, projUV.x) * (1.0 - smoothstep(0.88, 0.99, projUV.x))
                            * smoothstep(0.01, 0.12, projUV.y) * (1.0 - smoothstep(0.88, 0.99, projUV.y));
                float forwardMask = smoothstep(0.08, 0.42, dot(exitDirWS, -viewDirWS)) * step(0.05, clipPt.w);
                float screenWeight = edgeW * forwardMask;

                float3 sceneCol = SampleSceneColor(clamp(projUV, float2(0.002, 0.002), float2(0.998, 0.998)));
                float3 exitPosWS = centerWS + exitPosRelWS;
                float3 iblCol = (float3)GlossyEnvironmentReflection((half3)exitDirWS, exitPosWS, 0.012h, 1.0h, baseScreenUV, true) * lerp(1.0, 0.58, _Stage8MesopicFactor);

                // Direct sun forward transmission glow along exit ray when near sun axis
                Light mainLight = GetMainLight();
                float sunAligned = pow(saturate(dot(-exitDirWS, mainLight.direction)), 24.0);
                iblCol += mainLight.color * (sunAligned * 0.45);

                return lerp(iblCol, sceneCol, screenWeight);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Stage8ApplyPlanarClip(input.posWS);

                float3 posWS = input.posWS;
                float3 wn = normalize(input.normalWS);
                float3 viewVec = GetCameraPositionWS() - posWS;
                float viewDist = length(viewVec);
                float3 viewDir = viewVec / max(viewDist, 1e-4);
                float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
                float closeDetail = 1.0 - smoothstep(14.0, 75.0, viewDist);

                float3 litN = wn;
                float beadMask = 0.0;
                if (closeDetail > 0.05 && _Stage8Wetness > 0.05)
                {
                    float3 beadN;
                    float beadCoat;
                    Stage8EvalRainBeads(posWS * 2.05, wn, _Stage8Wetness * closeDetail, _Stage8RainFlowTime, 1.25, beadMask, beadN, beadCoat);
                    litN = SafeNormalize(lerp(wn, beadN, beadMask));
                }

                float3 centerWS = TransformObjectToWorld(float3(0.0, 0.0, 0.0));
                float3 pRel = posWS - centerWS;
                float R = max(length(pRel), 0.18);
                float baseIor = max(_IOR, 1.15);

                float nightIblScale = lerp(1.0, 0.58, _Stage8MesopicFactor);
                float3 transmitCol;
                if (_IsCanopyGlass > 0.5)
                {
                    // Clean smoked fighter canopy pane refraction (no prismatic crystal-ball RGB triangles)
                    float3 nDiff = litN - wn;
                    float2 refrUV = clamp(screenUV + float2(nDiff.x + litN.x * 0.015, nDiff.z - litN.y * 0.012) * lerp(0.025, 0.055, beadMask), float2(0.002, 0.002), float2(0.998, 0.998));
                    float3 backScene = SampleSceneColor(refrUV);
                    transmitCol = backScene * saturate(_Tint.rgb * 0.44);
                }
                else
                {
                    // Chromatic dispersion across RGB via 3 wavelength traces
                    float3 dirR, dirG, dirB;
                    float3 posR, posG, posB;
                    float3 intDirR, intDirG, intDirB;
                    float fIntR, fIntG, fIntB;
                    float lenR, lenG, lenB;
                    float tirR, tirG, tirB;

                    TraceCrystalRay(pRel, -viewDir, litN, R, baseIor - 0.024, dirR, posR, intDirR, fIntR, lenR, tirR);
                    TraceCrystalRay(pRel, -viewDir, litN, R, baseIor,         dirG, posG, intDirG, fIntG, lenG, tirG);
                    TraceCrystalRay(pRel, -viewDir, litN, R, baseIor + 0.030, dirB, posB, intDirB, fIntB, lenB, tirB);

                    float colR = SampleExitRadiance(centerWS, posR, dirR, viewDir, viewDist, screenUV).r;
                    float colG = SampleExitRadiance(centerWS, posG, dirG, viewDir, viewDist, screenUV).g;
                    float colB = SampleExitRadiance(centerWS, posB, dirB, viewDir, viewDist, screenUV).b;
                    float3 refrCol = float3(colR, colG, colB);

                    // Internal back-face Fresnel reflection adds genuine double-image jewel depth inside crystal facets
                    float3 intRefl = (float3)GlossyEnvironmentReflection((half3)intDirG, posWS, 0.025h, 1.0h, screenUV, true) * nightIblScale;
                    refrCol = lerp(refrCol, intRefl * 0.92, fIntG * 0.65 * (1.0 - tirG * 0.5));

                    // Beer-Lambert optical thickness absorption through crystal body
                    float normDepth = lenG / R;
                    float3 absorbSigma = max(float3(0.18, 0.06, 0.05), (1.0 - _Tint.rgb) * 1.45);
                    transmitCol = refrCol * exp(-normDepth * absorbSigma * 0.65);
                }

                // Crisp front dielectric Fresnel + environment reflection + direct light specular
                float f0 = pow((baseIor - 1.0) / (baseIor + 1.0), 2.0);
                float NoV = saturate(dot(litN, viewDir));
                float fresnel = f0 + (1.0 - f0) * pow(1.0 - NoV, 5.0);

                float3 reflDir = reflect(-viewDir, litN);
                half3 envCol = GlossyEnvironmentReflection((half3)reflDir, posWS, (half)lerp(0.018, 0.008, beadMask), 1.0h, screenUV, true) * (half)nightIblScale;

                float4 shadowCoord = TransformWorldToShadowCoord(posWS);
                Light mainLight = GetMainLight(shadowCoord, posWS, half4(1, 1, 1, 1));
                half rawNoL = saturate(dot(litN, mainLight.direction));
                half shadowAtten = Stage8SampleSoftMainShadow(shadowCoord, posWS, screenUV, rawNoL);
                float3 hMain = SafeNormalize(mainLight.direction + viewDir);
                float specMain = pow(saturate(dot(litN, hMain)), 420.0) * (float)(shadowAtten * mainLight.distanceAttenuation);
                float3 specCol = mainLight.color * specMain * 2.8;

                // Subtle facet bevel gleam along cut crystal edges
                float facetEdge = saturate(length(fwidth(wn)) * 1.4);
                specCol += (float3)envCol * (facetEdge * 0.14);

                #if defined(_ADDITIONAL_LIGHTS)
                InputData inputData = (InputData)0;
                inputData.positionWS = posWS;
                inputData.normalizedScreenSpaceUV = screenUV;
                uint count = GetAdditionalLightsCount();
                LIGHT_LOOP_BEGIN(count)
                    Light l = GetAdditionalLight(lightIndex, posWS, half4(1, 1, 1, 1));
                    float3 hl = SafeNormalize(l.direction + viewDir);
                    float sl = pow(saturate(dot(litN, hl)), 220.0) * l.distanceAttenuation * l.shadowAttenuation;
                    specCol += l.color * sl * 1.6;
                LIGHT_LOOP_END
                #endif

                float reflBlend = saturate(fresnel * 0.92 + beadMask * 0.22);
                float3 col = lerp(transmitCol, (float3)envCol, reflBlend) + specCol;
                return half4(max(col, 0.0), 1.0h);
            }
            ENDHLSL
        }
    }
}
