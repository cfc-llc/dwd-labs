using System;
using UnityEngine;

[CreateAssetMenu(fileName = "Stage9C_InfantryVat", menuName = "DWD/Stage 9C/Infantry VAT Asset")]
public class Stage9CVatAsset : ScriptableObject
{
    [Serializable]
    public struct ClipRange
    {
        public string name;
        public int startFrame;
        public int frameCount;
        public float lengthSec;
        public bool loop;
    }

    [Header("VAT Texture Animated Instancing")]
    public Mesh vatMesh;
    public Texture2D posTex;
    public Texture2D normTex;
    public int vertexCount;
    public int texWidth;
    public int rowsPerFrame;
    public int totalFrames;
    public float sampleFps = 24f;
    public ClipRange[] vatClips;

    [Header("Pre-Baked Static Pose Frame Meshes (12 FPS)")]
    public float bakedFps = 12f;
    public Mesh[] bakedPoseMeshes;
    public ClipRange[] bakedClips;

    [Header("Far-Range Proxy Mesh (LOD2)")]
    public Mesh lod2ProxyMesh;

    public ClipRange FindVatClip(string clipName)
    {
        if (vatClips != null)
        {
            for (int i = 0; i < vatClips.Length; i++)
                if (vatClips[i].name == clipName)
                    return vatClips[i];
            if (vatClips.Length > 0) return vatClips[0];
        }
        return default;
    }

    public ClipRange FindBakedClip(string clipName)
    {
        if (bakedClips != null)
        {
            for (int i = 0; i < bakedClips.Length; i++)
                if (bakedClips[i].name == clipName)
                    return bakedClips[i];
            if (bakedClips.Length > 0) return bakedClips[0];
        }
        return default;
    }
}
