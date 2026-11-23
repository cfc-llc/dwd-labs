using System;
using UnityEngine;

[CreateAssetMenu(fileName = "Stage8FSceneData", menuName = "DWD/Stage8F Scene Data")]
public class Stage8FSceneData : ScriptableObject
{
    [Serializable]
    public struct PuddleInfo
    {
        public int id;
        public float cx, cz, rx, rz, surfaceY, depth;
    }

    public Vector4 roadSoilRect;
    public Vector4 oasisBiomeRect;
    public PuddleInfo[] puddles;
    public Matrix4x4[] oasisBushMatrices;
    public Matrix4x4[] aridScrubMatrices;
    public Matrix4x4[] grassMatrices;
    public Matrix4x4[] talusMatrices;
    public Matrix4x4[] microPebbleMatrices;
    public Matrix4x4[] stressTankMatrices;
    public Vector3[] flythroughWaypoints;
    public int sculptedTerrainTris;
    public int subdividedLakeTris;
}
