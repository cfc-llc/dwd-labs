using System;
using UnityEngine;

public static class Stage8Layers
{
    public const int Water = 4;
    public const int Ground = 6;
    public const int Solid = 7;
    public const int FX = 8;

    public const int GroundMask = 1 << Ground;
    public const int SolidWorldMask = (1 << 0) | (1 << Ground) | (1 << Solid);
    public const int CameraCollisionMask = ~((1 << Water) | (1 << FX));
}

[CreateAssetMenu(fileName = "Stage8FSceneData", menuName = "DWD/Stage8F Scene Data")]
public class Stage8FSceneData : ScriptableObject
{
    [Serializable]
    public struct PuddleInfo
    {
        public int id;
        public float cx, cz, rx, rz, surfaceY, depth;
    }

    [Serializable]
    public struct HeroVehicleConfig
    {
        public bool enabled;
        public string resourceName;
        public Vector3 position;
        public float yawDeg;
        public bool hideLegacyHeroTank;
    }

    [Serializable]
    public struct MaterialBinding
    {
        public string name;
        public Material material;
    }

    public Vector4 roadSoilRect;
    public Vector4 oasisBiomeRect;
    public Vector4 rainOccRect;
    public Vector4 terrainHeightRect;
    public float waterLevelY = -1.65f;
    public Vector4 lakeCenterRadius;
    public Vector4 playfieldBoundsXZ;
    public Vector3 flythroughLookTarget;
    public HeroVehicleConfig heroVehicle;
    public MaterialBinding[] sr71MaterialBindings;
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
