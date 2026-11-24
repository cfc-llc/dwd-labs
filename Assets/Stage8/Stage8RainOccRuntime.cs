using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// 2026-11-24 Claude Opus 5.5 (claude.ai), at J's request ("能像 Godot 一样实时算吗" -> "开工").
// Rebuilds, at runtime, the rain-occlusion map Neon baked in the editor (RGBAHalf 512x512 over XZ [-110,110]:
// R = dilated roof Y, G = soft slant-rain shelter, B = soft sky AO, A = ground Y), so anything placed in the scene
// at runtime (e.g. the SR-71) shelters the ground in rain - the same idea as Godot's RainOcclusionViewport, which is
// re-rendered once whenever the weather or the tank count changes.
// Primary path: two orthographic depth renders (straight down + along the rain). Fallback: physics raycasts.
// Each attempt is checked against the baked ground height before it replaces anything; the post-processing
// (smoothsteps, blurs, dilation) is copied unchanged from Neon's Stage8FBuilder.BakeStaticRainOcclusion.
public static class Stage8RainOccRuntime
{
    public const int S = 512;
    const float MinXZ = -110f, MaxXZ = 110f;
    static readonly float InvScale = S / (MaxXZ - MinXZ);
    static Material depthCopyMat;
    public static string LastMethod = "none";

    class Baked { public float[] ground, r, b; }

    static float WX(int ix) => MinXZ + (ix + 0.5f) / InvScale;

    public static Texture2D Build(Texture2D baked, Vector3 rainDir, Texture2D reuse, StringBuilder log)
    {
        LastMethod = "baked";
        if (baked == null || !baked.isReadable || baked.width != S || baked.height != S)
        {
            log.Append("baked map missing or unreadable; ");
            return null;
        }
        var px = baked.GetPixels();
        var bk = new Baked { ground = new float[S * S], r = new float[S * S], b = new float[S * S] };
        for (int k = 0; k < S * S; k++) { bk.ground[k] = px[k].a; bk.r[k] = px[k].r; bk.b[k] = px[k].b; }

        float[] roof = null, slant = null;
        try { if (TryGpu(bk, rainDir, log, out roof, out slant)) LastMethod = "gpu"; else roof = null; }
        catch (Exception e) { log.Append("gpu exception: ").Append(e.Message).Append("; "); roof = null; }
        if (roof == null)
        {
            try { if (TryPhysics(bk, rainDir, log, out roof, out slant)) LastMethod = "physics"; else roof = null; }
            catch (Exception e) { log.Append("physics exception: ").Append(e.Message).Append("; "); roof = null; }
        }
        if (roof == null) { LastMethod = "baked"; return null; }
        return Pack(bk, roof, slant, reuse);
    }

    // ---------- validation ----------
    static float GroundError(Baked bk, Func<int, float> height)
    {
        var errs = new List<float>(8192);
        for (int k = 0; k < S * S; k += 7)
        {
            if (bk.r[k] > -50f || bk.b[k] > 0.01f) continue;   // only open ground in the baked map
            errs.Add(Mathf.Abs(height(k) - bk.ground[k]));
        }
        if (errs.Count < 200) return float.MaxValue;
        errs.Sort();
        return errs[errs.Count / 2];
    }

    static int Remap(int ix, int iz, int variant)
    {
        if ((variant & 1) != 0) ix = S - 1 - ix;
        if ((variant & 2) != 0) iz = S - 1 - iz;
        return iz * S + ix;
    }

    static float Lin(float raw, bool reversed, float near, float far)
    {
        float d01 = reversed ? 1f - raw : raw;
        return near + d01 * (far - near);
    }

    // ---------- GPU depth path ----------
    static bool TryGpu(Baked bk, Vector3 rainDir, StringBuilder log, out float[] roof, out float[] slant)
    {
        roof = null; slant = null;
        if (depthCopyMat == null)
        {
            var sh = Resources.Load<Shader>("Stage8F_DepthCopy");
            if (sh == null || !sh.isSupported) { log.Append("depth-copy shader missing; "); return false; }
            depthCopyMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
        }
        var go = new GameObject("Stage8_RainOccCam") { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            var cam = go.AddComponent<Camera>();
            cam.enabled = false;
            cam.orthographic = true;
            cam.aspect = 1f;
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

            // 1) straight down: roof height
            cam.transform.SetPositionAndRotation(new Vector3(0f, topY, 0f), Quaternion.LookRotation(Vector3.down, Vector3.forward));
            cam.orthographicSize = (MaxXZ - MinXZ) * 0.5f;
            float[] rawTop = RenderRaw(cam, log, out string how);
            if (rawTop == null) return false;

            int best = -1; float bestErr = float.MaxValue;
            for (int v = 0; v < 8; v++)
            {
                bool rev = (v & 4) != 0; int vv = v;
                float err = GroundError(bk, k => topY - Lin(rawTop[Remap(k % S, k / S, vv)], rev, near, far));
                if (err < bestErr) { bestErr = err; best = v; }
            }
            log.AppendFormat("gpu[{0}] top variant {1}, median |roof-ground| on open ground {2:F3} m; ", how, best, bestErr);
            if (bestErr > 0.35f) { log.Append("gpu rejected; "); return false; }
            bool reversed = (best & 4) != 0;

            roof = new float[S * S];
            for (int k = 0; k < S * S; k++)
            {
                float y = topY - Lin(rawTop[Remap(k % S, k / S, best)], reversed, near, far);
                roof[k] = y < -50f ? -100f : y;
            }

            // 2) along the rain: slant shelter
            Vector3 fwd = rainDir.normalized;
            Vector3 upHint = Vector3.ProjectOnPlane(Vector3.forward, fwd).normalized;
            const float dist = 450f, size = 140f;
            cam.transform.SetPositionAndRotation(-fwd * dist, Quaternion.LookRotation(fwd, upHint));
            cam.orthographicSize = size;
            float[] rawS = RenderRaw(cam, log, out how);
            if (rawS == null) { roof = null; return false; }

            Vector3 cp = cam.transform.position, rt = cam.transform.right, up = cam.transform.up, fw = cam.transform.forward;
            float ry = Mathf.Abs(fwd.y);
            slant = new float[S * S];
            int hits = 0;
            for (int iz = 0; iz < S; iz++)
            {
                for (int ix = 0; ix < S; ix++)
                {
                    int k = iz * S + ix;
                    slant[k] = -100f;
                    float gy = bk.ground[k];
                    Vector3 d = new Vector3(WX(ix), gy, WX(iz)) - cp;
                    float u = Vector3.Dot(d, rt) / (2f * size) + 0.5f;
                    float v = Vector3.Dot(d, up) / (2f * size) + 0.5f;
                    if (u <= 0f || u >= 1f || v <= 0f || v >= 1f) continue;
                    int sx = Mathf.Min((int)(u * S), S - 1), sy = Mathf.Min((int)(v * S), S - 1);
                    float dHit = Lin(rawS[Remap(sx, sy, best)], reversed, near, far);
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
        // A) render request straight into a depth texture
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

        // B) Camera.Render into a colour target, then read that target's depth buffer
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

    // ---------- physics fallback ----------
    static bool IsGroundCollider(Collider c)
    {
        if (c == null) return true;
        string n = c.name;
        return n.StartsWith("Terrain_DesertChassis") || n.StartsWith("Road_Network") || n.StartsWith("Terrain_HorizonSkirt");
    }

    static bool TryPhysics(Baked bk, Vector3 rainDir, StringBuilder log, out float[] roof, out float[] slant)
    {
        roof = null; slant = null;
        Physics.SyncTransforms();
        int N = S * S;
        var cmds = new NativeArray<RaycastCommand>(N, Allocator.TempJob);
        var hits = new NativeArray<RaycastHit>(N, Allocator.TempJob);
        try
        {
            var qp = QueryParameters.Default;
            for (int k = 0; k < N; k++)
                cmds[k] = new RaycastCommand(new Vector3(WX(k % S), 300f, WX(k / S)), Vector3.down, qp, 700f);
            RaycastCommand.ScheduleBatch(cmds, hits, 256, 1).Complete();
            var top = new float[N];
            for (int k = 0; k < N; k++) top[k] = hits[k].collider != null ? hits[k].point.y : -100f;
            float err = GroundError(bk, k => top[k]);
            log.AppendFormat("physics top median |roof-ground| on open ground {0:F3} m; ", err);
            if (err > 0.35f) { log.Append("physics rejected; "); return false; }

            Vector3 back = -rainDir.normalized;
            for (int k = 0; k < N; k++)
                cmds[k] = new RaycastCommand(new Vector3(WX(k % S), bk.ground[k], WX(k / S)) + back * 0.3f, back, qp, 250f);
            RaycastCommand.ScheduleBatch(cmds, hits, 256, 1).Complete();
            var sl = new float[N];
            int n = 0;
            for (int k = 0; k < N; k++)
            {
                sl[k] = -100f;
                var c = hits[k].collider;
                if (c != null && !IsGroundCollider(c)) { sl[k] = hits[k].point.y; n++; }
            }
            log.AppendFormat("physics slant sheltered cells {0}; ", n);
            roof = top; slant = sl;
            return true;
        }
        finally { cmds.Dispose(); hits.Dispose(); }
    }

    // ---------- packing: identical maths to Neon's editor bake ----------
    static float SmoothStepLocal(float e0, float e1, float x)
    {
        float t = Mathf.Clamp01((x - e0) / (e1 - e0));
        return t * t * (3f - 2f * t);
    }

    static void BoxBlurH(float[] src, float[] dst, int rad)
    {
        int win = rad * 2 + 1;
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
        int win = rad * 2 + 1;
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

    static Texture2D Pack(Baked bk, float[] roofBuf, float[] slantRoofBuf, Texture2D reuse)
    {
        int N = S * S;
        var groundY = bk.ground;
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

    // ---------- evidence for the capture job ----------
    public static float SampleAO(Texture2D tex, Vector3 worldPos, float radiusM)
    {
        if (tex == null) return -1f;
        int cx = Mathf.FloorToInt((worldPos.x - MinXZ) * InvScale), cz = Mathf.FloorToInt((worldPos.z - MinXZ) * InvScale);
        int r = Mathf.CeilToInt(radiusM * InvScale);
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
            for (int i = 0; i < px.Length; i++) c[i] = new Color(px[i].g, px[i].b, 0f, 1f);   // red = rain shelter, green = sky AO
            vis.SetPixels(c);
            vis.Apply(false);
            File.WriteAllBytes(Path.Combine(outDir, "rainocc_runtime.png"), vis.EncodeToPNG());
            UnityEngine.Object.Destroy(vis);
        }
        catch (Exception e) { Debug.LogWarning("[Stage8] RainOcc debug write failed: " + e.Message); }
    }
}
