using System;
using UnityEngine;
using UnityEngine.Rendering;

public class Stage9AGroundMarks : MonoBehaviour
{
    public const int MaxTrackQuads = 12288;
    public const int MaxBootQuads = 6144;
    const float MarkDurationSec = 22f;
    const float FadeStartSec = 4.0f;
    const float SurfaceLift = 0.024f;

    public delegate void SurfaceSampler(float x, float z, out float y, out Vector3 normal, out bool isHardRoad);

    public sealed class TrackRibbonState
    {
        public readonly bool[] HasPrev;
        public readonly Vector3[] PrevL;
        public readonly Vector3[] PrevR;
        public readonly float[] PrevV;

        public TrackRibbonState(int lanes)
        {
            HasPrev = new bool[lanes];
            PrevL = new Vector3[lanes];
            PrevR = new Vector3[lanes];
            PrevV = new float[lanes];
        }

        public void Reset()
        {
            for (int i = 0; i < HasPrev.Length; i++) HasPrev[i] = false;
        }
    }

    struct QuadSlot
    {
        public Vector3 V0, V1, V2, V3;
        public Vector3 Nrm;
        public Vector4 Tan;
        public Vector2 Uv0, Uv1, Uv2, Uv3;
        public Color BaseColor;
        public float BirthTime;
        public bool Active;
    }

    sealed class MarkPool
    {
        public readonly int Capacity;
        public readonly QuadSlot[] Slots;
        public readonly Vector3[] Verts;
        public readonly Vector3[] Norms;
        public readonly Vector4[] Tans;
        public readonly Vector2[] Uvs;
        public readonly Color32[] Cols;
        public readonly int[] Tris;
        public Mesh Mesh;
        public MeshRenderer Renderer;
        public Material Material;
        public int Head;
        public int ActiveCount;
        public bool Dirty;
        public bool ForceDirty;

        public MarkPool(GameObject owner, string goName, int capacity, Material mat)
        {
            Capacity = capacity;
            Slots = new QuadSlot[capacity];
            Verts = new Vector3[capacity * 4];
            Norms = new Vector3[capacity * 4];
            Tans = new Vector4[capacity * 4];
            Uvs = new Vector2[capacity * 4];
            Cols = new Color32[capacity * 4];
            Tris = new int[capacity * 6];
            for (int q = 0; q < capacity; q++)
            {
                int vi = q * 4;
                int ti = q * 6;
                Tris[ti + 0] = vi + 0;
                Tris[ti + 1] = vi + 1;
                Tris[ti + 2] = vi + 2;
                Tris[ti + 3] = vi + 0;
                Tris[ti + 4] = vi + 2;
                Tris[ti + 5] = vi + 3;
            }
            Mesh = new Mesh { name = goName + "_Mesh", indexFormat = IndexFormat.UInt32 };
            Mesh.MarkDynamic();
            var go = new GameObject(goName);
            go.transform.SetParent(owner.transform, false);
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = Mesh;
            Renderer = go.AddComponent<MeshRenderer>();
            Renderer.shadowCastingMode = ShadowCastingMode.Off;
            Renderer.receiveShadows = true;
            Material = mat;
            Renderer.sharedMaterial = mat;
            Renderer.enabled = false;
        }

        public void Clear()
        {
            for (int i = 0; i < Capacity; i++) Slots[i].Active = false;
            Head = 0;
            ActiveCount = 0;
            Dirty = true;
            ForceDirty = true;
        }

        public void EraseInCircle(float wx, float wz, float radius)
        {
            float rSq = radius * radius;
            bool any = false;
            for (int i = 0; i < Capacity; i++)
            {
                if (!Slots[i].Active) continue;
                Vector3 c = (Slots[i].V0 + Slots[i].V2) * 0.5f;
                float dx = c.x - wx;
                float dz = c.z - wz;
                if (dx * dx + dz * dz <= rSq)
                {
                    Slots[i].Active = false;
                    ActiveCount--;
                    any = true;
                }
            }
            if (any) { Dirty = true; ForceDirty = true; }
        }

        public void PushQuad(
            Vector3 v0, Vector3 v1, Vector3 v2, Vector3 v3,
            Vector3 nrm, Vector4 tan,
            Vector2 uv0, Vector2 uv1, Vector2 uv2, Vector2 uv3,
            Color baseColor, float birthTime)
        {
            if (!Slots[Head].Active) ActiveCount++;
            Slots[Head] = new QuadSlot
            {
                V0 = v0, V1 = v1, V2 = v2, V3 = v3,
                Nrm = nrm, Tan = tan,
                Uv0 = uv0, Uv1 = uv1, Uv2 = uv2, Uv3 = uv3,
                BaseColor = baseColor,
                BirthTime = birthTime,
                Active = true
            };
            Head = (Head + 1) % Capacity;
            Dirty = true;
            ForceDirty = true;
        }

        public void Rebuild(float elapsedTime)
        {
            Dirty = false;
            ForceDirty = false;
            int tailBand = Mathf.Max(1, Mathf.RoundToInt(Capacity * 0.28f));
            bool poolNearFull = ActiveCount >= (Capacity * 72) / 100;
            int written = 0;
            for (int i = 0; i < Capacity; i++)
            {
                if (!Slots[i].Active) continue;
                float age = elapsedTime - Slots[i].BirthTime;
                if (age >= MarkDurationSec)
                {
                    Slots[i].Active = false;
                    ActiveCount--;
                    continue;
                }
                float ageFade = 1f;
                if (age > FadeStartSec)
                {
                    float u = Mathf.Clamp01((age - FadeStartSec) / (MarkDurationSec - FadeStartSec));
                    ageFade = 1f - (u * u * (3f - 2f * u));
                }
                float bufFade = 1f;
                if (poolNearFull)
                {
                    int distFromHead = (i - Head + Capacity) % Capacity;
                    if (distFromHead < tailBand)
                    {
                        float bt = Mathf.Clamp01(distFromHead / (float)tailBand);
                        bufFade = bt * bt * (3f - 2f * bt);
                    }
                }
                float fade = ageFade * bufFade;
                Color c = Slots[i].BaseColor;
                c.a *= fade;
                Color32 c32 = c;

                int vi = written * 4;
                Verts[vi + 0] = Slots[i].V0;
                Verts[vi + 1] = Slots[i].V1;
                Verts[vi + 2] = Slots[i].V2;
                Verts[vi + 3] = Slots[i].V3;
                Norms[vi + 0] = Slots[i].Nrm;
                Norms[vi + 1] = Slots[i].Nrm;
                Norms[vi + 2] = Slots[i].Nrm;
                Norms[vi + 3] = Slots[i].Nrm;
                Tans[vi + 0] = Slots[i].Tan;
                Tans[vi + 1] = Slots[i].Tan;
                Tans[vi + 2] = Slots[i].Tan;
                Tans[vi + 3] = Slots[i].Tan;
                Uvs[vi + 0] = Slots[i].Uv0;
                Uvs[vi + 1] = Slots[i].Uv1;
                Uvs[vi + 2] = Slots[i].Uv2;
                Uvs[vi + 3] = Slots[i].Uv3;
                Cols[vi + 0] = c32;
                Cols[vi + 1] = c32;
                Cols[vi + 2] = c32;
                Cols[vi + 3] = c32;
                written++;
            }

            Mesh.Clear(false);
            if (written == 0)
            {
                Renderer.enabled = false;
                return;
            }
            Renderer.enabled = true;
            Mesh.SetVertices(Verts, 0, written * 4);
            Mesh.SetNormals(Norms, 0, written * 4);
            Mesh.SetTangents(Tans, 0, written * 4);
            Mesh.SetUVs(0, Uvs, 0, written * 4);
            Mesh.SetColors(Cols, 0, written * 4);
            Mesh.SetTriangles(Tris, 0, written * 6, 0, true);
        }
    }

    public int EmittedCount { get; private set; }
    public int RoadSkippedCount { get; private set; }

    MarkPool trackPool;
    MarkPool bootPool;
    Texture2D trackAlbedoTex;
    Texture2D trackNormalTex;
    Texture2D bootAlbedoTex;
    Texture2D bootNormalTex;
    float elapsedTime;
    float ageRebuildAccum;

    public void Initialize(Material trackTemplate, Material bootTemplate = null)
    {
        EnsureTextures();
        if (trackPool == null)
        {
            Material tMat = BuildRuntimeMarkMaterial(trackTemplate, trackAlbedoTex, trackNormalTex,
                new Color(0.42f, 0.22f, 0.11f, 0.92f), bumpScale: 1.55f, roughness: 0.88f, "Mat_Stage9A_TrackMarkRuntime");
            Material bMat = BuildRuntimeMarkMaterial(bootTemplate ?? trackTemplate, bootAlbedoTex, bootNormalTex,
                new Color(0.40f, 0.20f, 0.10f, 0.90f), bumpScale: 1.45f, roughness: 0.90f, "Mat_Stage9A_BootMarkRuntime");
            trackPool = new MarkPool(gameObject, "GroundTracksMesh", MaxTrackQuads, tMat);
            bootPool = new MarkPool(gameObject, "GroundBootsMesh", MaxBootQuads, bMat);
        }
        Clear();
    }

    static Material BuildRuntimeMarkMaterial(Material template, Texture2D albedo, Texture2D normal, Color tint, float bumpScale, float roughness, string name)
    {
        Shader sh = (template != null && template.shader != null)
            ? template.shader
            : (Shader.Find("Stage8F/GroundMark") ?? Shader.Find("Universal Render Pipeline/Particles/Unlit") ?? Shader.Find("Sprites/Default"));
        var mat = template != null ? new Material(template) { name = name } : new Material(sh) { name = name };
        if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", albedo);
        if (mat.HasProperty("_BumpMap")) mat.SetTexture("_BumpMap", normal);
        if (mat.HasProperty("_BumpScale")) mat.SetFloat("_BumpScale", bumpScale);
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", tint);
        if (mat.HasProperty("_Roughness")) mat.SetFloat("_Roughness", roughness);
        return mat;
    }

    public void Clear()
    {
        elapsedTime = 0f;
        ageRebuildAccum = 0f;
        EmittedCount = 0;
        RoadSkippedCount = 0;
        trackPool?.Clear();
        bootPool?.Clear();
        trackPool?.Rebuild(0f);
        bootPool?.Rebuild(0f);
    }

    public void EraseMarksInCircle(float wx, float wz, float radius)
    {
        trackPool?.EraseInCircle(wx, wz, radius);
        bootPool?.EraseInCircle(wx, wz, radius);
    }

    public void Step(float dt)
    {
        bool ageTick = false;
        if (dt > 0f)
        {
            elapsedTime += dt;
            ageRebuildAccum += dt;
            if (ageRebuildAccum >= 0.05f)
            {
                ageRebuildAccum = 0f;
                ageTick = true;
                if (trackPool != null && trackPool.ActiveCount > 0) trackPool.Dirty = true;
                if (bootPool != null && bootPool.ActiveCount > 0) bootPool.Dirty = true;
            }
        }
        if (trackPool != null && (trackPool.ForceDirty || (ageTick && trackPool.Dirty))) trackPool.Rebuild(elapsedTime);
        if (bootPool != null && (bootPool.ForceDirty || (ageTick && bootPool.Dirty))) bootPool.Rebuild(elapsedTime);
    }

    public void EmitTank4TrackSet(TrackRibbonState state, Vector3 tankPos, Vector3 fwdFlat, Vector3 rightFlat, SurfaceSampler sampler)
    {
        float[] trackOffsetsX = { -1.43f, -0.69f, 0.69f, 1.43f };
        for (int i = 0; i < 4; i++)
        {
            Vector3 p = tankPos + rightFlat * trackOffsetsX[i];
            EmitRibbonSample(state, i, p, fwdFlat, rightFlat, 0.33f, new Color(1f, 1f, 1f, 0.86f), sampler);
        }
    }

    public void EmitBikeTireSegment(TrackRibbonState state, Vector3 rearWheelPos, Vector3 fwdFlat, Vector3 rightFlat, SurfaceSampler sampler)
    {
        EmitRibbonSample(state, 0, rearWheelPos, fwdFlat, rightFlat, 0.16f, new Color(1f, 1f, 1f, 0.80f), sampler);
    }

    void EmitRibbonSample(TrackRibbonState state, int lane, Vector3 pos, Vector3 fwdFlat, Vector3 rightFlat, float halfW, Color tint, SurfaceSampler sampler)
    {
        if (trackPool == null || state == null || lane < 0 || lane >= state.HasPrev.Length) return;

        sampler(pos.x, pos.z, out float gy, out Vector3 gn, out bool isHardRoad);
        if (isHardRoad)
        {
            state.HasPrev[lane] = false;
            RoadSkippedCount++;
            return;
        }

        Vector3 rgt = rightFlat - gn * Vector3.Dot(rightFlat, gn);
        rgt = rgt.sqrMagnitude > 1e-5f ? rgt.normalized : rightFlat;
        Vector3 fwd = Vector3.Cross(rgt, gn);
        if (Vector3.Dot(fwd, fwdFlat) < 0f) fwd = -fwd;
        fwd = fwd.sqrMagnitude > 1e-5f ? fwd.normalized : fwdFlat;

        Vector3 pL = pos - rgt * halfW;
        Vector3 pR = pos + rgt * halfW;
        sampler(pL.x, pL.z, out float yL, out _, out bool roadL);
        sampler(pR.x, pR.z, out float yR, out _, out bool roadR);
        if (roadL || roadR)
        {
            state.HasPrev[lane] = false;
            RoadSkippedCount++;
            return;
        }

        yL = Mathf.Clamp(yL, gy - 0.35f, gy + 0.35f);
        yR = Mathf.Clamp(yR, gy - 0.35f, gy + 0.35f);
        Vector3 lift = gn * SurfaceLift;
        Vector3 curL = new Vector3(pL.x, yL, pL.z) + lift;
        Vector3 curR = new Vector3(pR.x, yR, pR.z) + lift;

        if (!state.HasPrev[lane])
        {
            state.PrevL[lane] = curL;
            state.PrevR[lane] = curR;
            state.PrevV[lane] = 0f;
            state.HasPrev[lane] = true;
            return;
        }

        Vector3 prevMid = (state.PrevL[lane] + state.PrevR[lane]) * 0.5f;
        Vector3 curMid = (curL + curR) * 0.5f;
        float segLen = Vector3.Distance(prevMid, curMid);
        if (segLen < 0.04f) return;
        if (segLen > 3.2f)
        {
            state.PrevL[lane] = curL;
            state.PrevR[lane] = curR;
            state.PrevV[lane] = 0f;
            return;
        }

        float nextV = state.PrevV[lane] + segLen * 0.85f;
        float bSign = Vector3.Dot(Vector3.Cross(gn, rgt), fwd) >= 0f ? 1f : -1f;
        Vector4 tan = new Vector4(rgt.x, rgt.y, rgt.z, bSign);

        trackPool.PushQuad(
            state.PrevL[lane], state.PrevR[lane], curR, curL,
            gn, tan,
            new Vector2(0f, state.PrevV[lane]),
            new Vector2(1f, state.PrevV[lane]),
            new Vector2(1f, nextV),
            new Vector2(0f, nextV),
            tint, elapsedTime);
        EmittedCount++;

        state.PrevL[lane] = curL;
        state.PrevR[lane] = curR;
        state.PrevV[lane] = nextV;
    }

    public void EmitBootPrint(Vector3 footPos, Vector3 fwdFlat, Vector3 rightFlat, bool isRightFoot, SurfaceSampler sampler)
    {
        if (bootPool == null) return;
        sampler(footPos.x, footPos.z, out float gy, out Vector3 gn, out bool isHardRoad);
        if (isHardRoad)
        {
            RoadSkippedCount++;
            return;
        }

        float toeRad = (isRightFoot ? 7f : -7f) * Mathf.Deg2Rad;
        float ct = Mathf.Cos(toeRad), st = Mathf.Sin(toeRad);
        Vector3 rotFwd = fwdFlat * ct + rightFlat * st;
        Vector3 rotRight = rightFlat * ct - fwdFlat * st;

        Vector3 rgt = rotRight - gn * Vector3.Dot(rotRight, gn);
        rgt = rgt.sqrMagnitude > 1e-5f ? rgt.normalized : rotRight;
        Vector3 fwd = Vector3.Cross(rgt, gn);
        if (Vector3.Dot(fwd, rotFwd) < 0f) fwd = -fwd;
        fwd = fwd.sqrMagnitude > 1e-5f ? fwd.normalized : rotFwd;

        Vector3 center = new Vector3(footPos.x, gy, footPos.z) + gn * SurfaceLift;
        float hw = 0.135f, hl = 0.25f;
        Vector3 v0 = center - rgt * hw - fwd * hl;
        Vector3 v1 = center + rgt * hw - fwd * hl;
        Vector3 v2 = center + rgt * hw + fwd * hl;
        Vector3 v3 = center - rgt * hw + fwd * hl;

        float bSign = Vector3.Dot(Vector3.Cross(gn, rgt), fwd) >= 0f ? 1f : -1f;
        Vector4 tan = new Vector4(rgt.x, rgt.y, rgt.z, bSign);

        bootPool.PushQuad(
            v0, v1, v2, v3,
            gn, tan,
            new Vector2(0f, 0f),
            new Vector2(1f, 0f),
            new Vector2(1f, 1f),
            new Vector2(0f, 1f),
            new Color(1f, 1f, 1f, 0.85f), elapsedTime);
        EmittedCount++;
    }

    static float Hash2(int x, int y, uint seed)
    {
        uint h = (uint)(x * 374761393 + y * 668265263) ^ seed;
        h = (h ^ (h >> 13)) * 1274126177u;
        return ((h ^ (h >> 16)) & 0xFFFFu) / 65535f;
    }

    static float SmoothNoise(float fx, float fy, uint seed)
    {
        int ix = Mathf.FloorToInt(fx), iy = Mathf.FloorToInt(fy);
        float tx = fx - ix, ty = fy - iy;
        tx = tx * tx * (3f - 2f * tx);
        ty = ty * ty * (3f - 2f * ty);
        float a = Hash2(ix, iy, seed);
        float b = Hash2(ix + 1, iy, seed);
        float c = Hash2(ix, iy + 1, seed);
        float d = Hash2(ix + 1, iy + 1, seed);
        return Mathf.Lerp(Mathf.Lerp(a, b, tx), Mathf.Lerp(c, d, tx), ty);
    }

    static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
        return t * t * (3f - 2f * t);
    }

    void EnsureTextures()
    {
        if (trackAlbedoTex != null) return;

        // 1) Continuous Track Ribbon Albedo+Alpha + Normal (128x128, Repeat V, Clamp U)
        const int TW = 128, TH = 128;
        var tH = new float[TW, TH];
        var tAlb = new Color[TW * TH];
        var tNrm = new Color[TW * TH];
        for (int y = 0; y < TH; y++)
        {
            float v = y / (float)TH;
            float angleV = v * Mathf.PI * 2f;
            for (int x = 0; x < TW; x++)
            {
                float u = (x + 0.5f) / TW;
                float s = (u - 0.5f) * 2f; // -1..+1
                float absS = Mathf.Abs(s);
                float grain = SmoothNoise(u * 22f, Mathf.Sin(angleV) * 4f + Mathf.Cos(angleV) * 4f, 101u) * 0.55f
                    + SmoothNoise(u * 48f, v * 16f, 307u) * 0.45f;

                // Sunken concave center trough + pushed-up outer sand berm
                float trough = absS < 0.64f ? -Mathf.Pow(1f - Mathf.Pow(absS / 0.64f, 2f), 0.78f) * 0.85f : 0f;
                float berm = Mathf.Exp(-Mathf.Pow((absS - 0.74f) / 0.14f, 2f)) * 0.28f;
                float treadLugs = (absS < 0.56f) ? Mathf.Sin(angleV * 6f + absS * 2.4f) * 0.14f * (1f - absS / 0.58f) : 0f;
                float h = trough + berm + treadLugs + (grain - 0.5f) * 0.10f;
                tH[x, y] = h;

                float edgeNoise = (grain - 0.5f) * 0.14f;
                float alpha = SmoothStep(0.97f, 0.54f, absS + edgeNoise) * (0.48f + 0.46f * Mathf.Clamp01(-trough + berm * 0.9f));
                float tone = Mathf.Clamp(0.76f + berm * 1.15f - Mathf.Max(0f, -trough) * 0.24f + (grain - 0.5f) * 0.10f, 0.45f, 1.15f);
                tAlb[y * TW + x] = new Color(tone, tone * 0.96f, tone * 0.90f, Mathf.Clamp01(alpha));
            }
        }
        for (int y = 0; y < TH; y++)
        {
            int ym = (y - 1 + TH) % TH;
            int yp = (y + 1) % TH;
            for (int x = 0; x < TW; x++)
            {
                int xm = Mathf.Max(0, x - 1);
                int xp = Mathf.Min(TW - 1, x + 1);
                float dhdu = (tH[xp, y] - tH[xm, y]) * 2.8f;
                float dhdv = (tH[x, yp] - tH[x, ym]) * 2.2f;
                Vector3 n = new Vector3(-dhdu, -dhdv, 1f).normalized;
                tNrm[y * TW + x] = new Color(n.x * 0.5f + 0.5f, n.y * 0.5f + 0.5f, n.z * 0.5f + 0.5f, 1f);
            }
        }
        trackAlbedoTex = new Texture2D(TW, TH, TextureFormat.RGBA32, true, false) { wrapModeU = TextureWrapMode.Clamp, wrapModeV = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, anisoLevel = 4 };
        trackAlbedoTex.SetPixels(tAlb);
        trackAlbedoTex.Apply(true, true);

        trackNormalTex = new Texture2D(TW, TH, TextureFormat.RGBA32, true, true) { wrapModeU = TextureWrapMode.Clamp, wrapModeV = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, anisoLevel = 4 };
        trackNormalTex.SetPixels(tNrm);
        trackNormalTex.Apply(true, true);

        // 2) Soft Concave Bootprint Albedo+Alpha + Normal (64x128, Clamp)
        const int BW = 64, BH = 128;
        var bH = new float[BW, BH];
        var bAlb = new Color[BW * BH];
        var bNrm = new Color[BW * BH];
        for (int y = 0; y < BH; y++)
        {
            float v = (y + 0.5f) / BH;
            for (int x = 0; x < BW; x++)
            {
                float u = (x + 0.5f) / BW;
                float grain = SmoothNoise(u * 18f, v * 30f, 509u) * 0.6f + SmoothNoise(u * 38f, v * 64f, 701u) * 0.4f;

                float dxHeel = (u - 0.50f) / 0.25f;
                float dyHeel = (v - 0.25f) / 0.14f;
                float dHeel = Mathf.Sqrt(dxHeel * dxHeel + dyHeel * dyHeel);

                float dxFore = (u - 0.50f) / 0.31f;
                float dyFore = (v - 0.65f) / 0.21f;
                float dFore = Mathf.Sqrt(dxFore * dxFore + dyFore * dyFore);

                float dSole = Mathf.Min(dHeel, dFore);
                float concave = dSole < 0.92f ? -Mathf.Pow(1f - Mathf.Pow(dSole / 0.92f, 2f), 0.72f) * 0.80f : 0f;
                float berm = Mathf.Exp(-Mathf.Pow((dSole - 1.02f) / 0.18f, 2f)) * 0.24f;
                float lugs = (dSole < 0.80f) ? Mathf.Sin(v * Mathf.PI * 16f) * 0.11f * (1f - dSole / 0.85f) : 0f;
                bH[x, y] = concave + berm + lugs + (grain - 0.5f) * 0.10f;

                float alpha = SmoothStep(1.26f, 0.58f, dSole + (grain - 0.5f) * 0.16f) * (0.45f + 0.48f * Mathf.Clamp01(-concave + berm));
                float tone = Mathf.Clamp(0.76f + berm * 1.1f - Mathf.Max(0f, -concave) * 0.22f + (grain - 0.5f) * 0.10f, 0.45f, 1.15f);
                bAlb[y * BW + x] = new Color(tone, tone * 0.95f, tone * 0.89f, Mathf.Clamp01(alpha));
            }
        }
        for (int y = 0; y < BH; y++)
        {
            int ym = Mathf.Max(0, y - 1);
            int yp = Mathf.Min(BH - 1, y + 1);
            for (int x = 0; x < BW; x++)
            {
                int xm = Mathf.Max(0, x - 1);
                int xp = Mathf.Min(BW - 1, x + 1);
                float dhdu = (bH[xp, y] - bH[xm, y]) * 2.8f;
                float dhdv = (bH[x, yp] - bH[x, ym]) * 2.8f;
                Vector3 n = new Vector3(-dhdu, -dhdv, 1f).normalized;
                bNrm[y * BW + x] = new Color(n.x * 0.5f + 0.5f, n.y * 0.5f + 0.5f, n.z * 0.5f + 0.5f, 1f);
            }
        }
        bootAlbedoTex = new Texture2D(BW, BH, TextureFormat.RGBA32, true, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, anisoLevel = 4 };
        bootAlbedoTex.SetPixels(bAlb);
        bootAlbedoTex.Apply(true, true);

        bootNormalTex = new Texture2D(BW, BH, TextureFormat.RGBA32, true, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, anisoLevel = 4 };
        bootNormalTex.SetPixels(bNrm);
        bootNormalTex.Apply(true, true);
    }

    public readonly struct ShadowRectSpec
    {
        public readonly float Cx, Cz, InnerHw, InnerHl, OuterHw, OuterHl, Alpha;
        public ShadowRectSpec(float cx, float cz, float ihw, float ihl, float ohw, float ohl, float a)
        {
            Cx = cx; Cz = cz; InnerHw = ihw; InnerHl = ihl; OuterHw = ohw; OuterHl = ohl; Alpha = a;
        }
    }

    public static Mesh CreateContactShadowMesh(string meshName, params ShadowRectSpec[] specs)
    {
        var v = new System.Collections.Generic.List<Vector3>(specs.Length * 8);
        var n = new System.Collections.Generic.List<Vector3>(specs.Length * 8);
        var c = new System.Collections.Generic.List<Color32>(specs.Length * 8);
        var idx = new System.Collections.Generic.List<int>(specs.Length * 30);
        for (int s = 0; s < specs.Length; s++)
        {
            var r = specs[s];
            int b = v.Count;
            Color32 cIn = new Color(0.04f, 0.025f, 0.015f, r.Alpha);
            Color32 cOut = new Color(0.04f, 0.025f, 0.015f, 0f);
            v.Add(new Vector3(r.Cx - r.InnerHw, 0f, r.Cz - r.InnerHl)); c.Add(cIn);
            v.Add(new Vector3(r.Cx + r.InnerHw, 0f, r.Cz - r.InnerHl)); c.Add(cIn);
            v.Add(new Vector3(r.Cx + r.InnerHw, 0f, r.Cz + r.InnerHl)); c.Add(cIn);
            v.Add(new Vector3(r.Cx - r.InnerHw, 0f, r.Cz + r.InnerHl)); c.Add(cIn);
            v.Add(new Vector3(r.Cx - r.OuterHw, 0f, r.Cz - r.OuterHl)); c.Add(cOut);
            v.Add(new Vector3(r.Cx + r.OuterHw, 0f, r.Cz - r.OuterHl)); c.Add(cOut);
            v.Add(new Vector3(r.Cx + r.OuterHw, 0f, r.Cz + r.OuterHl)); c.Add(cOut);
            v.Add(new Vector3(r.Cx - r.OuterHw, 0f, r.Cz + r.OuterHl)); c.Add(cOut);
            for (int k = 0; k < 8; k++) n.Add(Vector3.up);
            // Center quad + 4 skirt quads
            idx.AddRange(new[] {
                b+0, b+1, b+2, b+0, b+2, b+3,
                b+4, b+5, b+1, b+4, b+1, b+0,
                b+5, b+6, b+2, b+5, b+2, b+1,
                b+6, b+7, b+3, b+6, b+3, b+2,
                b+7, b+4, b+0, b+7, b+0, b+3
            });
        }
        var m = new Mesh { name = meshName };
        m.SetVertices(v);
        m.SetNormals(n);
        m.SetColors(c);
        m.SetTriangles(idx, 0, true);
        return m;
    }
}
