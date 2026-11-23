using UnityEditor;
using UnityEngine;

public class Stage8FTextureImporter : AssetPostprocessor
{
    void OnPreprocessTexture()
    {
        if (!assetPath.StartsWith("Assets/Stage8F/"))
            return;

        var importer = (TextureImporter)assetImporter;
        string lower = assetPath.ToLowerInvariant();

        if (lower.EndsWith("_normal.png"))
        {
            importer.textureType = TextureImporterType.NormalMap;
            importer.sRGBTexture = false;
            importer.mipmapEnabled = true;
            importer.wrapMode = TextureWrapMode.Repeat;
            importer.filterMode = FilterMode.Trilinear;
            importer.anisoLevel = 8;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            return;
        }

        if (lower.Contains("/generated/road_soil_mask.png") || lower.Contains("/generated/oasis_biome_map.png"))
        {
            importer.textureType = TextureImporterType.Default;
            importer.sRGBTexture = false;
            importer.alphaIsTransparency = false;
            importer.mipmapEnabled = false;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.filterMode = FilterMode.Bilinear;
            importer.npotScale = TextureImporterNPOTScale.None;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            return;
        }

        if (lower.Contains("/textures/"))
        {
            importer.textureType = TextureImporterType.Default;
            importer.sRGBTexture = false; // All Stage8F Godot textures are linear data/albedo-AO/patina/mask maps
            importer.alphaIsTransparency = false;
            importer.mipmapEnabled = true;
            importer.wrapMode = lower.Contains("rain_curtain") ? TextureWrapMode.Repeat : TextureWrapMode.Repeat;
            importer.filterMode = FilterMode.Trilinear;
            importer.anisoLevel = 8;
            importer.npotScale = TextureImporterNPOTScale.None;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
        }
    }
}
