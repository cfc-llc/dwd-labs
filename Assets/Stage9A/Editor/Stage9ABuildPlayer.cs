using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class Stage9ABuildPlayer
{
    [MenuItem("DWD/Stage 9A/Build Windows Release (DwdStage9A_Unity.exe)")]
    public static void BuildWindowsRelease()
    {
        Stage9ABuilder.BuildScene();

        string rootDir = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        string outDir = Path.Combine(rootDir, "out", "Stage9A_Windows");
        Directory.CreateDirectory(outDir);
        string exePath = Path.Combine(outDir, "DwdStage9A_Unity.exe");

        var opts = new BuildPlayerOptions
        {
            scenes = new[] { Stage9ABuilder.ScenePath },
            locationPathName = exePath,
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None
        };

        BuildReport report = BuildPipeline.BuildPlayer(opts);
        if (report.summary.result != BuildResult.Succeeded)
        {
            throw new Exception($"Stage9A Windows build failed: {report.summary.result} (errors={report.summary.totalErrors})");
        }
        Debug.Log($"[Stage9A] BuildWindowsRelease PASS: {exePath} ({report.summary.totalSize / (1024.0 * 1024.0):0.1} MB)");
    }
}
