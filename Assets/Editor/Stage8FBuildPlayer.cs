using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class Stage8FBuildPlayer
{
    [MenuItem("DWD/Stage 8/Build Windows Release (DwdStage8F_Unity.exe)")]
    public static void BuildWindowsRelease()
    {
        Stage8FBuilder.BuildScene();

        string rootDir = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        string outDir = Path.Combine(rootDir, "out", "Windows");
        Directory.CreateDirectory(outDir);
        string exePath = Path.Combine(outDir, "DwdStage8F_Unity.exe");

        var opts = new BuildPlayerOptions
        {
            scenes = new[] { "Assets/Stage8/Stage8Visual.unity" },
            locationPathName = exePath,
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None // Release build (non-development)
        };

        BuildReport report = BuildPipeline.BuildPlayer(opts);
        if (report.summary.result != BuildResult.Succeeded)
        {
            throw new Exception($"Windows Release build failed: {report.summary.result} (errors={report.summary.totalErrors})");
        }
        Debug.Log($"[Stage8F] BuildWindowsRelease PASS: {exePath} ({report.summary.totalSize / (1024.0 * 1024.0):0.1} MB)");
    }

    public static void BuildBlindTestWindows()
    {
        var args = Environment.GetCommandLineArgs();
        string rootDir = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        string outDir = Path.Combine(rootDir, "out", "Blind_A");
        string exeName = "Demo_A.exe";
        string productName = "Scene Preview A";

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (string.Equals(a, "-blindOutDir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                outDir = args[++i];
            else if (string.Equals(a, "-blindExeName", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                exeName = args[++i];
            else if (string.Equals(a, "-blindProductName", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                productName = args[++i];
        }

        Directory.CreateDirectory(outDir);
        string exePath = Path.Combine(outDir, exeName);

        string origProduct = PlayerSettings.productName;
        string origCompany = PlayerSettings.companyName;
        bool origSplashShow = PlayerSettings.SplashScreen.show;
        bool origSplashLogo = PlayerSettings.SplashScreen.showUnityLogo;
        Texture2D[] origIcons = PlayerSettings.GetIcons(NamedBuildTarget.Standalone, IconKind.Application);
        try
        {
            PlayerSettings.productName = productName;
            PlayerSettings.companyName = "";
            PlayerSettings.SplashScreen.show = false;
            PlayerSettings.SplashScreen.showUnityLogo = false;

            const string iconPath = "Assets/Stage8/BlindTestIcon.png";
            AssetDatabase.ImportAsset(iconPath, ImportAssetOptions.ForceSynchronousImport);
            Texture2D iconTex = AssetDatabase.LoadAssetAtPath<Texture2D>(iconPath);
            if (iconTex != null)
            {
                int[] sizes = PlayerSettings.GetIconSizes(NamedBuildTarget.Standalone, IconKind.Application);
                Texture2D[] icons = new Texture2D[sizes.Length];
                for (int i = 0; i < icons.Length; i++) icons[i] = iconTex;
                PlayerSettings.SetIcons(NamedBuildTarget.Standalone, icons, IconKind.Application);
            }

            var opts = new BuildPlayerOptions
            {
                scenes = new[] { "Assets/Stage8/Stage8Visual.unity" },
                locationPathName = exePath,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None
            };

            BuildReport report = BuildPipeline.BuildPlayer(opts);
            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new Exception($"BlindTest build failed: {report.summary.result} (errors={report.summary.totalErrors})");
            }
            Debug.Log($"[Stage8F] BuildBlindTestWindows PASS: {exePath} ({report.summary.totalSize / (1024.0 * 1024.0):0.1} MB)");
        }
        finally
        {
            PlayerSettings.SetIcons(NamedBuildTarget.Standalone, origIcons, IconKind.Application);
            PlayerSettings.SplashScreen.showUnityLogo = origSplashLogo;
            PlayerSettings.SplashScreen.show = origSplashShow;
            PlayerSettings.productName = origProduct;
            PlayerSettings.companyName = origCompany;
        }
    }
}
