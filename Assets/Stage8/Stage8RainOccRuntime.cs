using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Rebuilds the rain-occlusion map at runtime from live scene geometry using explicit physics layers
// (`Stage8Layers`) and dynamic playfield rect (`rainOccRect`), validating GPU depth against
// `terrainHeightTex` before packing RGBAHalf 512x512 (R=dilated roof Y, G=slant shelter, B=sky AO, A=ground Y).
public static class Stage8RainOccRuntime
{
    public const int S = 512;
    static Vector4 LastRect = new Vector4(-110f, -110f, 1f / 220f, 1f / 220f);
    static Material depthCopyMat;
    public static string LastMethod = "none";

    static float WX(Vector4 rect, int ix) => rect.x + (ix + 0.5f) / (S * rect.z);
    static float WZ(Vector4 rect, int iz) => rect.y + (iz + 0.5f) / (S * rect.w);

    public static Texture2D Build(Vector4 rainOccRect, Texture2D terrainHeightTex, Vector4 terrainHeightRect, Vector3 rainDir, Texture2D reuse, StringBuilder log)
    {
        LastMethod = "none";
        if (rainOccRect.z <= 1e-6f || rainOccRect.w <= 1e-6f)
        {
            log.Append("invalid rainOccRect; ");
            return null;
        }
        LastRect = rainOccRect;

        float[] ground = null, roof = null, slant = null;
        try { if (TryGpu(rainOccRect, terrainHeightTex, terrainHeightRect, rainDir, log, out ground, out roof, out slant)) LastMethod = "gpu"; else { ground = null; roof = null; } }
        catch (Exception e) { log.Append("gpu exception: ").Append(e.Message).Append("; "); ground = null; roof = null; }
        if (roof == null)
        {
            try { if (TryPhysics(rainOccRect, terrainHeightTex, terrainHeightRect, rainDir, log, out ground, out roof, out slant)) LastMethod = "physics"; else { ground = null; roof = null; } }
            catch (Exception e) { log.Append("physics exception: ").Append(e.Message).Append("; "); ground = null; roof = null; }
        }
        if (ground == null || roof == null) return null;
        return Pack(ground, roof, slant, reuse);
    }

    static float TerrainHeightError(float[] ground, Vector4 occRect, Texture2D terrainHeightTex, Vector4 thRect)
    {
        if (terrainHeightTex == null || !terrainHeightTex.isReadable || thRect.z <= 0f || thRect.w <= 0f)
            return 0f;
        var errs = new List<float>(2048);
        for (int k = 0; k < S * S; k += 29)
        {
            float wx = WX(occRect, k % S);
            float wz = WZ(occRect, k / S);
            float u = (wx - thRect.x) * thRect.z;
            float v = (wz - thRect.y) * thRect.w;
            if (u < 0.02f || u > 0.98f || v < 0.02f || v > 0.98f) continue;
            float th = terrainHeightTex.GetPixelBilinear(u, v).r;
            errs.Add(Mathf.Abs(ground[k] - th));
        }
        if (errs.Count < 100) return 0f;
        errs.Sort();
        return errs[errs.Count / 2];
    }

    static float Lin(float raw, bool reversed, float near, float far)
    {
        float d01 = reversed ? 1f - raw : raw;
        return near + d01 * (far - near);
    }

    static bool TryGpu(Vector4 occRect, Texture2D terrainHeightTex, Vector4 thRect, Vector3 rainDir, StringBuilder log, out float[] ground, out float[] roof, out float[] slant)
    {
        ground = null; roof = null; slant = null;
        if (depthCopyMat == null)
        {
            var sh = Resources.Load<Shader>("Stage8F_DepthCopy");
            if (sh == null || !sh.isSupported) { log.Append("depth-copy shader missing; "); return false; }
            depthCopyMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
        }
        var go = new GameObject("Stage8_RainOccCam") { hideFlags = HideFlags.HideAndDontSave };
        go.AddComponent<Stage8SkipPostPasses>();
        try
        {
            float spanX = 1f / occRect.z;
            float spanZ = 1f / occRect.w;
            float cenX = occRect.x + spanX * 0.5f;
            float cenZ = occRect.y + spanZ * 0.5f;

            var cam = go.AddComponent<Camera>();
            cam.enabled = false;
            cam.orthographic = true;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.allowMSAA = false;
            cam.allowHDR = false;
            cam.useOcclusionCulling = false;
            var ad = go.AddComponent<UniversalAdditionalCameraData>();
            ad.renderPostProcessing = false;
            ad.antialiasing = AntialiasingMode.None;
            ad.renderShadows = false;
            ad.requiresColorOption = CameraOverrideOption.Off;
            ad.requiresDepthOption = CameraOverrideOption.Off;

            const float topY = 400f, near = 1f, far = 900f;
            cam.nearClipPlane = near;
            cam.farClipPlane = far;
            bool reversed = SystemInfo.usesReversedZBuffer;

            // 1) straight down on Stage8Ground only: live ground surface Y
            cam.cullingMask = Stage8Layers.GroundMask;
            cam.transform.SetPositionAndRotation(new Vector3(cenX, topY, cenZ), Quaternion.LookRotation(Vector3.down, Vector3.forward));
            cam.orthographicSize = spanZ * 0.5f;
            cam.aspect = spanX / spanZ;
            float[] rawG = RenderRaw(cam, log, out string how);
            if (rawG == null) return false;

            ground = new float[S * S];
            for (int k = 0; k < S * S; k++)
                ground[k] = Mathf.Max(topY - Lin(rawG[k], reversed, near, far), -50f);

            float thErr = TerrainHeightError(ground, occRect, terrainHeightTex, thRect);
            log.AppendFormat("gpu[{0}] ground vs heightmap median={1:F3} m; ", how, thErr);
            if (thErr > 0.45f) { log.Append("gpu rejected; "); return false; }

            // 2) straight down on all solid layers: roof Y
            cam.cullingMask = Stage8Layers.SolidWorldMask;
            float[] rawTop = RenderRaw(cam, log, out _);
            if (rawTop == null) return false;

            roof = new float[S * S];
            for (int k = 0; k < S * S; k++)
            {
                float y = topY - Lin(rawTop[k], reversed, near, far);
                roof[k] = y < -50f ? -100f : y;
            }

            // 3) along the rain on all solid layers: slant shelter
            Vector3 fwd = rainDir.normalized;
            Vector3 upHint = Vector3.ProjectOnPlane(Vector3.forward, fwd).normalized;
            const float dist = 450f;
            float size = Mathf.Max(spanX, spanZ) * 0.64f;
            cam.transform.SetPositionAndRotation(new Vector3(cenX, 0f, cenZ) - fwd * dist, Quaternion.LookRotation(fwd, upHint));
            cam.orthographicSize = size;
            cam.aspect = 1f;
            float[] rawS = RenderRaw(cam, log, out how);
            if (rawS == null) { roof = null; return false; }

            Vector3 cp = cam.transform.position, rt = cam.transform.right, up = cam.transform.up, fw = cam.transform.forward;
            float ry = Mathf.Abs(fwd.y);
            slant = new float[S * S];
            int hits = 0;
            for (int iz = 0; iz < S; iz++)
            {
                float wz = WZ(occRect, iz);
                for (int ix = 0; ix < S; ix++)
                {
                    int k = iz * S + ix;
                    slant[k] = -100f;
                    float gy = ground[k];
                    Vector3 d = new Vector3(WX(occRect, ix), gy, wz) - cp;
                    float u = Vector3.Dot(d, rt) / (2f * size) + 0.5f;
                    float v = Vector3.Dot(d, up) / (2f * size) + 0.5f;
                    if (u <= 0f || u >= 1f || v <= 0f || v >= 1f) continue;
                    int sx = Mathf.Min((int)(u * S), S - 1), sy = Mathf.Min((int)(v * S), S - 1);
                    float dHit = Lin(rawS[sy * S + sx], reversed, near, far);
                    float h = (Vector3.Dot(d, fw) - dHit) * ry;
                    if (h > 0.12f) { slant[k] = gy + h; hits++; }
                }
            }
            log.AppendFormat("gpu slant[{0}] sheltered cells {1}; ", how, hits);
            return true;
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(go);
        }
    }

    static float Spread(float[] a)
    {
        float mn = float.MaxValue, mx = float.MinValue;
        for (int i = 0; i < a.Length; i += 13) { mn = Mathf.Min(mn, a[i]); mx = Mathf.Max(mx, a[i]); }
        return mx - mn;
    }

    static float[] RenderRaw(Camera cam, StringBuilder log, out string how)
    {
        var drt = RenderTexture.GetTemporary(new RenderTextureDescriptor(S, S, RenderTextureFormat.Depth, 32) { msaaSamples = 1 });
        try
        {
            var req = new UniversalRenderPipeline.SingleCameraRequest { destination = drt };
            if (RenderPipeline.SupportsRenderRequest(cam, req))
            {
                RenderPipeline.SubmitRenderRequest(cam, req);
                var r = CopyDepth(drt, RenderTextureSubElement.Default);
                if (r != null && Spread(r) > 1e-4f) { how = "request-depth"; return r; }
                log.Append("request-depth gave no depth; ");
            }
            else log.Append("request-depth unsupported; ");
        }
        catch (Exception e) { log.Append("request-depth exception: ").Append(e.Message).Append("; "); }
        finally { RenderTexture.ReleaseTemporary(drt); }

        var crt = RenderTexture.GetTemporary(new RenderTextureDescriptor(S, S, RenderTextureFormat.ARGB32, 32) { msaaSamples = 1 });
        try
        {
            cam.targetTexture = crt;
            cam.Render();
            cam.targetTexture = null;
            var r = CopyDepth(crt, RenderTextureSubElement.Depth);
            if (r != null && Spread(r) > 1e-4f) { how = "camera-render"; return r; }
            log.Append("camera-render gave no depth; ");
        }
        catch (Exception e) { log.Append("camera-render exception: ").Append(e.Message).Append("; "); }
        finally { cam.targetTexture = null; RenderTexture.ReleaseTemporary(crt); }
        how = "none";
        return null;
    }

    static float[] CopyDepth(RenderTexture src, RenderTextureSubElement element)
    {
        var frt = RenderTexture.GetTemporary(S, S, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
        var prev = RenderTexture.active;
        Texture2D t = null;
        try
        {
            depthCopyMat.SetTexture("_DepthTex", src, element);
            Graphics.Blit(Texture2D.blackTexture, frt, depthCopyMat);
            RenderTexture.active = frt;
            t = new Texture2D(S, S, TextureFormat.RGBAFloat, false, true);
            t.ReadPixels(new Rect(0, 0, S, S), 0, 0, false);
            t.Apply(false);
            var cols = t.GetPixels();
            var r = new float[S * S];
            for (int i = 0; i < r.Length; i++) r[i] = cols[i].r;
            return r;
        }
        finally
        {
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(frt);
            if (t != null) UnityEngine.Object.Destroy(t);
        }
    }

    static bool TryPhysics(Vector4 occRect, Texture2D terrainHeightTex, Vector4 thRect, Vector3 rainDir, StringBuilder log, out float[] ground, out float[] roof, out float[] slant)
    {
        ground = null; roof = null; slant = null;
        Physics.SyncTransforms();
        int N = S * S;
        var cmds = new NativeArray<RaycastCommand>(N, Allocator.TempJob);
        var hits = new NativeArray<RaycastHit>(N, Allocator.TempJob);
        try
        {
            var qpGround = new QueryParameters(Stage8Layers.GroundMask, false, QueryTriggerInteraction.Ignore, false);
            for (int k = 0; k < N; k++)
                cmds[k] = new RaycastCommand(new Vector3(WX(occRect, k % S), 300f, WZ(occRect, k / S)), Vector3.down, qpGround, 700f);
            RaycastCommand.ScheduleBatch(cmds, hits, 256, 1).Complete();
            var g = new float[N];
            for (int k = 0; k < N; k++) g[k] = hits[k].collider != null ? hits[k].point.y : -50f;

            float thErr = TerrainHeightError(g, occRect, terrainHeightTex, thRect);
            log.AppendFormat("physics ground vs heightmap median={0:F3} m; ", thErr);
            if (thErr > 0.45f) { log.Append("physics rejected; "); return false; }

            var qpSolid = new QueryParameters(Stage8Layers.SolidWorldMask, false, QueryTriggerInteraction.Ignore, false);
            for (int k = 0; k < N; k++)
                cmds[k] = new RaycastCommand(new Vector3(WX(occRect, k % S), 300f, WZ(occRect, k / S)), Vector3.down, qpSolid, 700f);
            RaycastCommand.ScheduleBatch(cmds, hits, 256, 1).Complete();
            var top = new float[N];
            for (int k = 0; k < N; k++) top[k] = hits[k].collider != null ? hits[k].point.y : -100f;

            Vector3 back = -rainDir.normalized;
            for (int k = 0; k < N; k++)
                cmds[k] = new RaycastCommand(new Vector3(WX(occRect, k % S), g[k], WZ(occRect, k / S)) + back * 0.3f, back, qpSolid, 250f);
            RaycastCommand.ScheduleBatch(cmds, hits, 256, 1).Complete();
            var sl = new float[N];
            int n = 0;
            for (int k = 0; k < N; k++)
            {
                sl[k] = -100f;
                var c = hits[k].collider;
                if (c != null && c.gameObject.layer != Stage8Layers.Ground) { sl[k] = hits[k].point.y; n++; }
            }
            log.AppendFormat("physics slant sheltered cells {0}; ", n);
            ground = g; roof = top; slant = sl;
            return true;
        }
        finally { cmds.Dispose(); hits.Dispose(); }
    }

    static float SmoothStepLocal(float e0, float e1, float x)
    {
        float t = Mathf.Clamp01((x - e0) / (e1 - e0));
        return t * t * (3f - 2f * t);
    }

    static void BoxBlurH(float[] src, float[] dst, int rad)
    {
        float win = 2 * rad + 1;
        for (int z = 0; z < S; z++)
        {
            int row = z * S;
            float sum = 0f;
            for (int k = -rad; k <= rad; k++) sum += src[row + Mathf.Clamp(k, 0, S - 1)];
            for (int x = 0; x < S; x++)
            {
                dst[row + x] = sum / win;
                sum += src[row + Mathf.Min(x + rad + 1, S - 1)] - src[row + Mathf.Max(x - rad, 0)];
            }
        }
    }

    static void BoxBlurV(float[] src, float[] dst, int rad)
    {
        float win = 2 * rad + 1;
        for (int x = 0; x < S; x++)
        {
            float sum = 0f;
            for (int k = -rad; k <= rad; k++) sum += src[Mathf.Clamp(k, 0, S - 1) * S + x];
            for (int z = 0; z < S; z++)
            {
                dst[z * S + x] = sum / win;
                sum += src[Mathf.Min(z + rad + 1, S - 1) * S + x] - src[Mathf.Max(z - rad, 0) * S + x];
            }
        }
    }

    static Texture2D Pack(float[] groundY, float[] roofBuf, float[] slantRoofBuf, Texture2D reuse)
    {
        int N = S * S;
        var softShelter = new float[N];
        var softAO = new float[N];
        var rawMaxRoof = new float[N];
        for (int k = 0; k < N; k++)
        {
            softShelter[k] = SmoothStepLocal(0.30f, 0.90f, slantRoofBuf[k] - groundY[k]);
            float hVert = roofBuf[k] - groundY[k];
            softAO[k] = SmoothStepLocal(0.35f, 1.45f, hVert) * Mathf.Exp(-Mathf.Max(hVert - 2.0f, 0f) * 0.055f);
            rawMaxRoof[k] = Mathf.Max(roofBuf[k], slantRoofBuf[k]);
        }
        var blurTmp = new float[N];
        for (int pass = 0; pass < 3; pass++) { BoxBlurH(softShelter, blurTmp, 3); BoxBlurV(blurTmp, softShelter, 3); }
        for (int pass = 0; pass < 3; pass++) { BoxBlurH(softAO, blurTmp, 5); BoxBlurV(blurTmp, softAO, 5); }

        var maxTmp = new float[N];
        var dilatedRoof = new float[N];
        const int maxRad = 4;
        for (int z = 0; z < S; z++)
        {
            int row = z * S;
            for (int x = 0; x < S; x++)
            {
                float mx = -100f;
                for (int k = -maxRad; k <= maxRad; k++) mx = Mathf.Max(mx, rawMaxRoof[row + Mathf.Clamp(x + k, 0, S - 1)]);
                maxTmp[row + x] = mx;
            }
        }
        for (int x = 0; x < S; x++)
            for (int z = 0; z < S; z++)
            {
                float mx = -100f;
                for (int k = -maxRad; k <= maxRad; k++) mx = Mathf.Max(mx, maxTmp[Mathf.Clamp(z + k, 0, S - 1) * S + x]);
                dilatedRoof[z * S + x] = mx;
            }

        var cols = new Color[N];
        for (int i = 0; i < N; i++)
            cols[i] = new Color(dilatedRoof[i], Mathf.Clamp01(softShelter[i]), Mathf.Clamp01(softAO[i]), groundY[i]);

        var tex = reuse;
        if (tex == null)
            tex = new Texture2D(S, S, TextureFormat.RGBAHalf, false, true)
            {
                name = "Stage8F_RainOcc_Runtime",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
        tex.SetPixels(cols);
        tex.Apply(false, false);
        return tex;
    }

    public static float SampleAO(Texture2D tex, Vector3 worldPos, float radiusM)
    {
        if (tex == null) return -1f;
        int cx = Mathf.FloorToInt((worldPos.x - LastRect.x) * LastRect.z * S);
        int cz = Mathf.FloorToInt((worldPos.z - LastRect.y) * LastRect.w * S);
        int r = Mathf.CeilToInt(radiusM * Mathf.Max(LastRect.z, LastRect.w) * S);
        float sum = 0f; int n = 0;
        for (int z = cz - r; z <= cz + r; z++)
            for (int x = cx - r; x <= cx + r; x++)
            {
                if (x < 0 || z < 0 || x >= S || z >= S) continue;
                sum += tex.GetPixel(x, z).b; n++;
            }
        return n > 0 ? sum / n : -1f;
    }

    public static void WriteDebug(Texture2D tex, string report)
    {
        try
        {
            string outDir = null;
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == "-stage8Out") outDir = args[i + 1];
            if (string.IsNullOrEmpty(outDir) || !Directory.Exists(outDir)) return;
            File.AppendAllText(Path.Combine(outDir, "rainocc_runtime.txt"), report + Environment.NewLine);
            if (tex == null) return;
            var px = tex.GetPixels();
            var vis = new Texture2D(S, S, TextureFormat.RGBA32, false, true);
            var c = new Color[px.Length];
            for (int i = 0; i < px.Length; i++) c[i] = new Color(px[i].g, px[i].b, 0f, 1f);
            vis.SetPixels(c);
            vis.Apply(false);
            File.WriteAllBytes(Path.Combine(outDir, "rainocc_runtime.png"), vis.EncodeToPNG());
            UnityEngine.Object.Destroy(vis);
        }
        catch (Exception e) { Debug.LogWarning("[Stage8] RainOcc debug write failed: " + e.Message); }
    }
}
