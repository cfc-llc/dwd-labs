using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

public class Stage8FVolumetricFogFeature : ScriptableRendererFeature
{
    [SerializeField] public Material fogMaterial;
    [SerializeField] public bool enableInSceneView = true;

    class VolumetricFogPass : ScriptableRenderPass
    {
        readonly Material mat;
        readonly bool allowSceneView;
        static readonly Vector4 FullScaleBias = new Vector4(1f, 1f, 0f, 0f);

        class RaymarchPassData
        {
            public TextureHandle depthTex;
            public TextureHandle mainShadows;
            public Material mat;
            public Vector3 camPosWS;
            public Matrix4x4 invVP;
            public Vector3 sunDirWS;
            public Vector3 sunColor;
        }

        class CompositePassData
        {
            public TextureHandle fogHalfTex;
            public Material mat;
        }

        public VolumetricFogPass(Material material, bool sceneView)
        {
            mat = material;
            allowSceneView = sceneView;
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
            profilingSampler = new ProfilingSampler("Stage8F_VolumetricFog");
            ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            if (mat == null) return;
            if (Shader.GetGlobalFloat("_Stage8VolFogEnabled") < 0.5f) return;

            var camData = frameData.Get<UniversalCameraData>();
            if (camData.camera.cameraType != CameraType.Game && (!allowSceneView || camData.camera.cameraType != CameraType.SceneView))
                return;
            string cname = camData.camera.name;
            if (cname.Contains("Planar") || cname.Contains("RainOcc"))
                return;

            var resourceData = frameData.Get<UniversalResourceData>();
            var lightData = frameData.Get<UniversalLightData>();
            TextureHandle activeColor = resourceData.activeColorTexture;
            TextureHandle cameraDepth = resourceData.cameraDepthTexture;
            if (!activeColor.IsValid() || !cameraDepth.IsValid())
                return;

            var colorDesc = activeColor.GetDescriptor(renderGraph);
            var halfDesc = new TextureDesc(Mathf.Max(16, colorDesc.width / 2), Mathf.Max(16, colorDesc.height / 2))
            {
                colorFormat = GraphicsFormat.R16G16B16A16_SFloat,
                depthBufferBits = DepthBits.None,
                msaaSamples = MSAASamples.None,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = "Stage8F_HalfResVolFog"
            };
            TextureHandle fogHalfTex = renderGraph.CreateTexture(halfDesc);

            Matrix4x4 viewMat = camData.GetViewMatrix();
            Matrix4x4 projMat = GL.GetGPUProjectionMatrix(camData.GetProjectionMatrix(), true);
            Matrix4x4 invVP = (projMat * viewMat).inverse;

            Vector3 sunDir = new Vector3(0.79055f, 0.5225f, -0.3194f).normalized;
            Vector3 sunCol = new Vector3(1f, 0.95f, 0.87f);
            if (lightData.mainLightIndex >= 0 && lightData.mainLightIndex < lightData.visibleLights.Length)
            {
                var vl = lightData.visibleLights[lightData.mainLightIndex];
                sunDir = -(Vector3)vl.localToWorldMatrix.GetColumn(2);
                sunCol = new Vector3(vl.finalColor.r, vl.finalColor.g, vl.finalColor.b);
            }

            // Pass 0: Half-res raymarch volumetric fog + real main light shadow shafts
            using (var builder = renderGraph.AddRasterRenderPass<RaymarchPassData>("Stage8F VolFog Raymarch", out var passData, profilingSampler))
            {
                passData.depthTex = cameraDepth;
                passData.mainShadows = resourceData.mainShadowsTexture;
                passData.mat = mat;
                passData.camPosWS = camData.worldSpaceCameraPos;
                passData.invVP = invVP;
                passData.sunDirWS = sunDir;
                passData.sunColor = sunCol;

                builder.SetRenderAttachment(fogHalfTex, 0, AccessFlags.Write);
                builder.UseTexture(cameraDepth, AccessFlags.Read);
                if (passData.mainShadows.IsValid())
                    builder.UseTexture(passData.mainShadows, AccessFlags.Read);
                builder.AllowGlobalStateModification(true);

                builder.SetRenderFunc(static (RaymarchPassData data, RasterGraphContext ctx) =>
                {
                    ctx.cmd.SetGlobalVector("_Stage8FogCamPos", data.camPosWS);
                    ctx.cmd.SetGlobalMatrix("_Stage8FogInvVP", data.invVP);
                    ctx.cmd.SetGlobalVector("_Stage8FogSunDir", data.sunDirWS);
                    ctx.cmd.SetGlobalVector("_Stage8FogSunColor", data.sunColor);
                    Blitter.BlitTexture(ctx.cmd, data.depthTex, FullScaleBias, data.mat, 0);
                });
            }

            // Pass 1: Composite inscatter + transmittance over scene activeColorTexture (Blend One SrcAlpha)
            using (var builder = renderGraph.AddRasterRenderPass<CompositePassData>("Stage8F VolFog Composite", out var passData, profilingSampler))
            {
                passData.fogHalfTex = fogHalfTex;
                passData.mat = mat;

                builder.SetRenderAttachment(activeColor, 0, AccessFlags.ReadWrite);
                builder.UseTexture(fogHalfTex, AccessFlags.Read);

                builder.SetRenderFunc(static (CompositePassData data, RasterGraphContext ctx) =>
                {
                    Blitter.BlitTexture(ctx.cmd, data.fogHalfTex, FullScaleBias, data.mat, 1);
                });
            }
        }
    }

    VolumetricFogPass pass;

    public override void Create()
    {
        if (fogMaterial != null)
            pass = new VolumetricFogPass(fogMaterial, enableInSceneView);
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        if (fogMaterial == null)
        {
            var sh = Shader.Find("Stage8F/VolumetricFog");
            if (sh != null) fogMaterial = CoreUtils.CreateEngineMaterial(sh);
        }
        if (fogMaterial == null) return;
        if (pass == null) pass = new VolumetricFogPass(fogMaterial, enableInSceneView);
        renderer.EnqueuePass(pass);
    }
}
