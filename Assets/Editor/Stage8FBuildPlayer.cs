using System;
using System.IO;
using UnityEditor;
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
        try
        {
            PlayerSettings.productName = productName;
            PlayerSettings.companyName = "";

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
            PlayerSettings.productName = origProduct;
            PlayerSettings.companyName = origCompany;
        }
    }
}
