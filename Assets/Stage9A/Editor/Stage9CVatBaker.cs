using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

public static class Stage9CVatBaker
{
    public const string AssetPath = "Assets/Resources/Stage9C/Stage9C_InfantryVat.asset";
    const string PrefabPath = "Assets/Stage9A/Assets/Infantry_V3_LOD1.fbx";
    const string ClipSourcePath = "Assets/Stage9A/Assets/Infantry_V3.fbx";

    struct RendererSample
    {
        public bool IsSkinned;
        public SkinnedMeshRenderer Smr;
        public MeshFilter Mf;
        public Mesh MeshAsset;
        public int[] SubmeshRoles; // 0=Uniform, 1=Skin, 2=Boots, 3=Gear, 4=GunMetal, 5=Optics
    }

    [MenuItem("DWD/Stage 9C/Bake Infantry VAT + Pose Meshes")]
    public static void BakeInfantryAssets()
    {
        Directory.CreateDirectory("Assets/Resources/Stage9C");

        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        if (prefab == null)
            throw new Exception($"[Stage9C] Missing prefab: {PrefabPath}");

        var loadedClips = new List<AnimationClip>();
        foreach (UnityEngine.Object obj in AssetDatabase.LoadAllAssetsAtPath(ClipSourcePath))
        {
            if (obj is AnimationClip ac && !ac.name.StartsWith("__preview__", StringComparison.OrdinalIgnoreCase))
                loadedClips.Add(ac);
        }
        AnimationClip FindClipFuzzy(string targetName)
        {
            foreach (var c in loadedClips)
                if (string.Equals(c.name, targetName, StringComparison.OrdinalIgnoreCase)) return c;
            foreach (var c in loadedClips)
                if (c.name.EndsWith("|" + targetName, StringComparison.OrdinalIgnoreCase) || c.name.EndsWith(targetName, StringComparison.OrdinalIgnoreCase)) return c;
            foreach (var c in loadedClips)
                if (c.name.IndexOf(targetName, StringComparison.OrdinalIgnoreCase) >= 0) return c;
            return null;
        }
        string[] clipOrder = { "Idle", "Run", "Fire", "Death" };
        bool[] clipLoops = { true, true, false, false };
        var clips = new AnimationClip[clipOrder.Length];
        for (int i = 0; i < clipOrder.Length; i++)
        {
            clips[i] = FindClipFuzzy(clipOrder[i]);
            if (clips[i] == null)
                throw new Exception($"[Stage9C] Missing clip '{clipOrder[i]}' in {ClipSourcePath}");
        }

        // Remove previous compound asset cleanly so sub-assets never accumulate
        if (AssetDatabase.LoadAssetAtPath<Stage9CVatAsset>(AssetPath) != null)
            AssetDatabase.DeleteAsset(AssetPath);

        var asset = ScriptableObject.CreateInstance<Stage9CVatAsset>();
        asset.sampleFps = 24f;
        asset.bakedFps = 12f;

        GameObject tempGo = UnityEngine.Object.Instantiate(prefab, Vector3.zero, Quaternion.identity);
        tempGo.hideFlags = HideFlags.HideAndDontSave;

        try
        {
            var anim = tempGo.GetComponentInChildren<Animator>();
            if (anim != null) anim.enabled = false;

            var parts = CollectParts(tempGo);
            if (parts.Count == 0)
                throw new Exception($"[Stage9C] No renderers found inside {PrefabPath}");

            // 1. Build unified bind-pose base mesh (preserving rest-pose UV0/UV1 + role in color.r)
            Mesh vatMesh = BuildCombinedFrameMesh(tempGo.transform, parts, "Stage9C_InfantryVatMesh", storeRestUv: true);
            int vCount = vatMesh.vertexCount;
            int texWidth = Mathf.Clamp(vCount, 64, 2048);
            int rowsPerFrame = (vCount + texWidth - 1) / texWidth;

            // Count total VAT frames
            var vatRanges = new Stage9CVatAsset.ClipRange[clips.Length];
            var vatFrameTimes = new List<(int clipIdx, float timeSec)>(128);
            for (int c = 0; c < clips.Length; c++)
            {
                float len = Mathf.Max(0.05f, clips[c].length);
                int fCnt = Mathf.Max(2, Mathf.CeilToInt(len * asset.sampleFps) + 1);
                vatRanges[c] = new Stage9CVatAsset.ClipRange
                {
                    name = clipOrder[c],
                    startFrame = vatFrameTimes.Count,
                    frameCount = fCnt,
                    lengthSec = len,
                    loop = clipLoops[c]
                };
                for (int f = 0; f < fCnt; f++)
                {
                    float u = fCnt > 1 ? (float)f / (fCnt - 1) : 0f;
                    vatFrameTimes.Add((c, Mathf.Min(len * 0.9995f, u * len)));
                }
            }

            int totalFrames = vatFrameTimes.Count;
            int texHeight = totalFrames * rowsPerFrame;
            var posTex = new Texture2D(texWidth, texHeight, TextureFormat.RGBAHalf, false, true)
            {
                name = "Stage9C_InfantryVat_PosTex",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                anisoLevel = 0
            };
            var normTex = new Texture2D(texWidth, texHeight, TextureFormat.RGBAHalf, false, true)
            {
                name = "Stage9C_InfantryVat_NormTex",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                anisoLevel = 0
            };

            var posPixels = new Color[texWidth * texHeight];
            var normPixels = new Color[texWidth * texHeight];
            var tmpVerts = new List<Vector3>(vCount);
            var tmpNorms = new List<Vector3>(vCount);
            var frameMeshScratch = new Mesh { name = "ScratchBake" };

            for (int fi = 0; fi < totalFrames; fi++)
            {
                var (ci, tSec) = vatFrameTimes[fi];
                clips[ci].SampleAnimation(tempGo, tSec);
                SampleAllPartsTransformed(tempGo.transform, parts, frameMeshScratch, tmpVerts, tmpNorms);

                if (tmpVerts.Count != vCount)
                    throw new Exception($"[Stage9C] Vertex count mismatch at frame {fi}: {tmpVerts.Count} vs {vCount}");

                int baseRow = fi * rowsPerFrame;
                for (int v = 0; v < vCount; v++)
                {
                    int px = v % texWidth;
                    int py = baseRow + (v / texWidth);
                    int idx = py * texWidth + px;
                    Vector3 p = tmpVerts[v];
                    Vector3 n = tmpNorms[v].normalized;
                    posPixels[idx] = new Color(p.x, p.y, p.z, 1f);
                    normPixels[idx] = new Color(n.x, n.y, n.z, 0f);
                }
            }
            UnityEngine.Object.DestroyImmediate(frameMeshScratch);

            posTex.SetPixels(posPixels);
            posTex.Apply(false, false);
            normTex.SetPixels(normPixels);
            normTex.Apply(false, false);

            // 2. Bake 12 FPS quantized static pose meshes for baked_mesh instancing comparison
            var bakedRanges = new Stage9CVatAsset.ClipRange[clips.Length];
            var bakedMeshes = new List<Mesh>(64);
            for (int c = 0; c < clips.Length; c++)
            {
                float len = Mathf.Max(0.05f, clips[c].length);
                int fCnt = Mathf.Clamp(Mathf.CeilToInt(len * asset.bakedFps), 4, 16);
                bakedRanges[c] = new Stage9CVatAsset.ClipRange
                {
                    name = clipOrder[c],
                    startFrame = bakedMeshes.Count,
                    frameCount = fCnt,
                    lengthSec = len,
                    loop = clipLoops[c]
                };
                for (int f = 0; f < fCnt; f++)
                {
                    float u = fCnt > 1 ? (float)f / (fCnt - 1) : 0f;
                    clips[c].SampleAnimation(tempGo, Mathf.Min(len * 0.9995f, u * len));
                    Mesh poseMesh = BuildCombinedFrameMesh(tempGo.transform, parts, $"BakedPose_{clipOrder[c]}_{f:D2}", storeRestUv: false, restUvSource: vatMesh);
                    bakedMeshes.Add(poseMesh);
                }
            }

            // 3. Build 24-tri humanoid LOD2 proxy mesh
            Mesh lod2Proxy = BuildHumanoidLod2ProxyMesh();

            asset.vatMesh = vatMesh;
            asset.posTex = posTex;
            asset.normTex = normTex;
            asset.vertexCount = vCount;
            asset.texWidth = texWidth;
            asset.rowsPerFrame = rowsPerFrame;
            asset.totalFrames = totalFrames;
            asset.vatClips = vatRanges;
            asset.bakedPoseMeshes = bakedMeshes.ToArray();
            asset.bakedClips = bakedRanges;
            asset.lod2ProxyMesh = lod2Proxy;

            AssetDatabase.CreateAsset(asset, AssetPath);
            AssetDatabase.AddObjectToAsset(vatMesh, asset);
            AssetDatabase.AddObjectToAsset(posTex, asset);
            AssetDatabase.AddObjectToAsset(normTex, asset);
            AssetDatabase.AddObjectToAsset(lod2Proxy, asset);
            for (int i = 0; i < bakedMeshes.Count; i++)
                AssetDatabase.AddObjectToAsset(bakedMeshes[i], asset);

            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Stage9C] Baked VAT + {bakedMeshes.Count} pose meshes: verts={vCount}, frames={totalFrames}, tex={texWidth}x{texHeight}, path={AssetPath}");
        }
        finally
        {
            if (tempGo != null) UnityEngine.Object.DestroyImmediate(tempGo);
        }
    }

    static int DecodeMaterialRole(string matName)
    {
        if (string.IsNullOrEmpty(matName)) return 0;
        if (matName.Contains("Skin")) return 1;
        if (matName.Contains("Boots")) return 2;
        if (matName.Contains("Gear")) return 3;
        if (matName.Contains("GunMetal")) return 4;
        if (matName.Contains("Optics")) return 5;
        return 0; // Uniform
    }

    static List<RendererSample> CollectParts(GameObject root)
    {
        var list = new List<RendererSample>();
        foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr.sharedMesh == null) continue;
            var mats = smr.sharedMaterials;
            var roles = new int[mats.Length];
            for (int i = 0; i < mats.Length; i++)
                roles[i] = DecodeMaterialRole(mats[i] != null ? mats[i].name : "");
            list.Add(new RendererSample { IsSkinned = true, Smr = smr, MeshAsset = smr.sharedMesh, SubmeshRoles = roles });
        }
        foreach (var mr in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            var mf = mr.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) continue;
            var mats = mr.sharedMaterials;
            var roles = new int[mats.Length];
            for (int i = 0; i < mats.Length; i++)
                roles[i] = DecodeMaterialRole(mats[i] != null ? mats[i].name : "");
            list.Add(new RendererSample { IsSkinned = false, Mf = mf, MeshAsset = mf.sharedMesh, SubmeshRoles = roles });
        }
        return list;
    }

    static void SampleAllPartsTransformed(Transform rootTf, List<RendererSample> parts, Mesh scratch, List<Vector3> outVerts, List<Vector3> outNorms)
    {
        outVerts.Clear();
        outNorms.Clear();
        Matrix4x4 rootInv = rootTf.worldToLocalMatrix;

        for (int p = 0; p < parts.Count; p++)
        {
            var part = parts[p];
            Transform tf = part.IsSkinned ? part.Smr.transform : part.Mf.transform;
            Matrix4x4 xform = rootInv * tf.localToWorldMatrix;

            Mesh src;
            if (part.IsSkinned)
            {
                part.Smr.BakeMesh(scratch, false);
                src = scratch;
            }
            else
            {
                src = part.MeshAsset;
            }

            Vector3[] vs = src.vertices;
            Vector3[] ns = src.normals;
            for (int i = 0; i < vs.Length; i++)
            {
                outVerts.Add(xform.MultiplyPoint3x4(vs[i]));
                Vector3 n = (ns != null && i < ns.Length) ? xform.MultiplyVector(ns[i]) : Vector3.up;
                outNorms.Add(n.sqrMagnitude > 1e-6f ? n.normalized : Vector3.up);
            }
        }
    }

    static Mesh BuildCombinedFrameMesh(Transform rootTf, List<RendererSample> parts, string meshName, bool storeRestUv, Mesh restUvSource = null)
    {
        var verts = new List<Vector3>(1600);
        var norms = new List<Vector3>(1600);
        var cols = new List<Color>(1600);
        var uv0 = new List<Vector2>(1600);
        var uv1 = new List<Vector2>(1600);
        var tris = new List<int>(3600);

        Matrix4x4 rootInv = rootTf.worldToLocalMatrix;
        var scratch = new Mesh { name = "TmpPartBake" };

        try
        {
            for (int p = 0; p < parts.Count; p++)
            {
                var part = parts[p];
                Transform tf = part.IsSkinned ? part.Smr.transform : part.Mf.transform;
                Matrix4x4 xform = rootInv * tf.localToWorldMatrix;
                Mesh src;
                if (part.IsSkinned)
                {
                    part.Smr.BakeMesh(scratch, false);
                    src = scratch;
                }
                else
                {
                    src = part.MeshAsset;
                }

                int baseV = verts.Count;
                Vector3[] vs = src.vertices;
                Vector3[] ns = src.normals;
                Color[] srcCols = src.colors;

                var rolePerVert = new int[vs.Length];
                for (int sm = 0; sm < src.subMeshCount; sm++)
                {
                    int role = sm < part.SubmeshRoles.Length ? part.SubmeshRoles[sm] : 0;
                    int[] smTris = src.GetTriangles(sm);
                    for (int t = 0; t < smTris.Length; t++)
                    {
                        int vi = smTris[t];
                        rolePerVert[vi] = role;
                        tris.Add(baseV + vi);
                    }
                }

                for (int i = 0; i < vs.Length; i++)
                {
                    Vector3 wp = xform.MultiplyPoint3x4(vs[i]);
                    Vector3 wn = (ns != null && i < ns.Length) ? xform.MultiplyVector(ns[i]) : Vector3.up;
                    if (wn.sqrMagnitude < 1e-6f) wn = Vector3.up;
                    verts.Add(wp);
                    norms.Add(wn.normalized);

                    float teamMask = (srcCols != null && i < srcCols.Length) ? srcCols[i].g : 0f;
                    float roleEnc = rolePerVert[i] * 0.2f; // 0.0, 0.2, 0.4, 0.6, 0.8, 1.0
                    cols.Add(new Color(roleEnc, teamMask, 0f, 1f));

                    if (storeRestUv)
                    {
                        uv0.Add(new Vector2((wp.x + 2f) * 0.25f, (wp.y + 2f) * 0.25f));
                        uv1.Add(new Vector2((wp.z + 2f) * 0.25f, 1f));
                    }
                }
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(scratch);
        }

        if (!storeRestUv && restUvSource != null && restUvSource.vertexCount == verts.Count)
        {
            uv0.AddRange(restUvSource.uv);
            uv1.AddRange(restUvSource.uv2);
        }
        else if (!storeRestUv)
        {
            for (int i = 0; i < verts.Count; i++)
            {
                uv0.Add(new Vector2((verts[i].x + 2f) * 0.25f, (verts[i].y + 2f) * 0.25f));
                uv1.Add(new Vector2((verts[i].z + 2f) * 0.25f, 1f));
            }
        }

        var combined = new Mesh { name = meshName };
        combined.SetVertices(verts);
        combined.SetNormals(norms);
        combined.SetColors(cols);
        combined.SetUVs(0, uv0);
        combined.SetUVs(1, uv1);
        combined.SetTriangles(tris, 0);
        combined.bounds = new Bounds(new Vector3(0f, 0.95f, 0f), new Vector3(2.4f, 2.4f, 2.4f));
        return combined;
    }

    static Mesh BuildHumanoidLod2ProxyMesh()
    {
        var verts = new List<Vector3>(64);
        var norms = new List<Vector3>(64);
        var cols = new List<Color>(64);
        var uv0 = new List<Vector2>(64);
        var uv1 = new List<Vector2>(64);
        var tris = new List<int>(96);

        void AddBox(Vector3 c, Vector3 half, Color col)
        {
            Vector3[] p =
            {
                c + new Vector3(-half.x, -half.y, -half.z), c + new Vector3( half.x, -half.y, -half.z),
                c + new Vector3( half.x,  half.y, -half.z), c + new Vector3(-half.x,  half.y, -half.z),
                c + new Vector3(-half.x, -half.y,  half.z), c + new Vector3( half.x, -half.y,  half.z),
                c + new Vector3( half.x,  half.y,  half.z), c + new Vector3(-half.x,  half.y,  half.z),
            };
            int[,] faces =
            {
                {0,3,2,1}, {5,6,7,4}, {4,7,3,0}, {1,2,6,5}, {3,7,6,2}
            };
            for (int f = 0; f < 5; f++)
            {
                Vector3 a = p[faces[f, 0]], b = p[faces[f, 1]], cc = p[faces[f, 2]], d = p[faces[f, 3]];
                Vector3 n = Vector3.Cross(b - a, cc - a).normalized;
                int baseIdx = verts.Count;
                Vector3[] fv = { a, b, cc, d };
                for (int k = 0; k < 4; k++)
                {
                    verts.Add(fv[k]);
                    norms.Add(n);
                    cols.Add(col);
                    uv0.Add(new Vector2((fv[k].x + 2f) * 0.25f, (fv[k].y + 2f) * 0.25f));
                    uv1.Add(new Vector2((fv[k].z + 2f) * 0.25f, 1f));
                }
                tris.Add(baseIdx); tris.Add(baseIdx + 1); tris.Add(baseIdx + 2);
                tris.Add(baseIdx); tris.Add(baseIdx + 2); tris.Add(baseIdx + 3);
            }
        }

        // Torso + legs block (camo uniform) + helmet/shoulder block (team-color mask G=1)
        AddBox(new Vector3(0f, 0.72f, 0f), new Vector3(0.24f, 0.68f, 0.16f), new Color(0.0f, 0.35f, 0f, 1f));
        AddBox(new Vector3(0f, 1.56f, 0f), new Vector3(0.16f, 0.17f, 0.16f), new Color(0.0f, 1.0f, 0f, 1f));

        var m = new Mesh { name = "Stage9C_Infantry_LOD2_Proxy" };
        m.SetVertices(verts);
        m.SetNormals(norms);
        m.SetColors(cols);
        m.SetUVs(0, uv0);
        m.SetUVs(1, uv1);
        m.SetTriangles(tris, 0);
        m.bounds = new Bounds(new Vector3(0f, 0.95f, 0f), new Vector3(1.5f, 2.2f, 1.5f));
        return m;
    }
}
