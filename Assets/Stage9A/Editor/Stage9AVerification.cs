using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Dwd.SimCore;

public static class Stage9AVerification
{
    [MenuItem("DWD/Stage 9A/Verify Editor Replay & Wiring")]
    public static void BatchVerifyReplay()
    {
        string outJson = GetArg("-stage9aOut", Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "editor_replay.json")));
        try
        {
            if (!File.Exists(Stage9ABuilder.ScenePath))
                Stage9ABuilder.BuildScene();

            EditorSceneManager.OpenScene(Stage9ABuilder.ScenePath, OpenSceneMode.Single);
            var bs = UnityEngine.Object.FindFirstObjectByType<Stage9ARtsBootstrap>();
            if (bs == null) throw new Exception("Stage9ARtsBootstrap missing in Stage9A_Rts.unity");
            if (bs.hullMesh == null || bs.tracksMesh == null || bs.turretMesh == null || bs.barrelMesh == null)
                throw new Exception("Tank meshes missing on Stage9ARtsBootstrap");
            if (bs.blueArmorMaterial == null || bs.redArmorMaterial == null || bs.wreckArmorMaterial == null)
                throw new Exception("Tank team/wreck materials missing on Stage9ARtsBootstrap");

            string gridPath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "stage8f_map_grid.bytes");
            string tapePath = Path.Combine(Application.streamingAssetsPath, "Stage9A", "canonical_replay_tape.json");
            var grid = SimMapGrid.LoadFromBytes(File.ReadAllBytes(gridPath));
            var tape = CommandTape.FromJson(File.ReadAllText(tapePath, Encoding.UTF8));
            var res = CommandTape.RunTape(grid, tape);

            string dir = Path.GetDirectoryName(outJson);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(outJson, res.ToJson("unity_editor"), new UTF8Encoding(false));

            Debug.Log($"[Stage9A] Editor Replay PASS: ticks={res.TotalTicks} blue={res.BlueAlive} red={res.RedAlive} final={res.FinalHash:X16}");
            EditorApplication.Exit(0);
        }
        catch (Exception ex)
        {
            Debug.LogError($"[Stage9A] Editor Replay FAIL: {ex}");
            EditorApplication.Exit(1);
        }
    }

    [MenuItem("DWD/Stage 9A/Measure Enter PlayMode Speed")]
    public static void BatchMeasurePlay()
    {
        SessionState.SetBool("Stage9A_IterOrigEnabled", EditorSettings.enterPlayModeOptionsEnabled);
        SessionState.SetInt("Stage9A_IterOrigOpts", (int)EditorSettings.enterPlayModeOptions);
        try
        {
            if (!File.Exists(Stage9ABuilder.ScenePath))
                Stage9ABuilder.BuildScene();
            EditorSceneManager.OpenScene(Stage9ABuilder.ScenePath, OpenSceneMode.Single);

            string flag = GetArg("-disableDomainReload", "1");
            bool fast = flag != "0";
            EditorSettings.enterPlayModeOptionsEnabled = fast;
            EditorSettings.enterPlayModeOptions = fast ? EnterPlayModeOptions.DisableDomainReload : EnterPlayModeOptions.None;

            SessionState.SetBool("Stage9A_IterPending", true);
            SessionState.SetString("Stage9A_IterStartUtc", DateTime.UtcNow.Ticks.ToString());
            SessionState.SetInt("Stage9A_IterPhase", 0);

            EditorApplication.update += TickMeasureStatic;
            EditorApplication.isPlaying = true;
        }
        catch (Exception ex)
        {
            RestoreIterSettings();
            Debug.LogError($"[Stage9A_ITER] FAIL: {ex}");
            EditorApplication.Exit(1);
        }
    }

    [InitializeOnLoadMethod]
    static void HookIterAfterReload()
    {
        if (SessionState.GetBool("Stage9A_IterPending", false))
        {
            EditorApplication.update -= TickMeasureStatic;
            EditorApplication.update += TickMeasureStatic;
        }
    }

    static void TickMeasureStatic()
    {
        if (!SessionState.GetBool("Stage9A_IterPending", false))
        {
            EditorApplication.update -= TickMeasureStatic;
            return;
        }

        int phase = SessionState.GetInt("Stage9A_IterPhase", 0);
        if (phase == 0 && EditorApplication.isPlaying)
        {
            long startTicks = long.Parse(SessionState.GetString("Stage9A_IterStartUtc", "0"));
            double enterPlaySec = TimeSpan.FromTicks(DateTime.UtcNow.Ticks - startTicks).TotalSeconds;
            bool drDisabled = EditorSettings.enterPlayModeOptionsEnabled &&
                              (EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableDomainReload) != 0;
            Debug.Log($"[Stage9A_ITER] enter_play_sec={enterPlaySec:0.000} editor_uptime_sec={EditorApplication.timeSinceStartup:0.000} disable_domain_reload={drDisabled}");
            SessionState.SetInt("Stage9A_IterPhase", 1);
            EditorApplication.isPlaying = false;
        }
        else if (phase == 1 && !EditorApplication.isPlaying)
        {
            EditorApplication.update -= TickMeasureStatic;
            RestoreIterSettings();
            EditorApplication.Exit(0);
        }
    }

    static void RestoreIterSettings()
    {
        SessionState.SetBool("Stage9A_IterPending", false);
        EditorSettings.enterPlayModeOptionsEnabled = SessionState.GetBool("Stage9A_IterOrigEnabled", true);
        EditorSettings.enterPlayModeOptions = (EnterPlayModeOptions)SessionState.GetInt("Stage9A_IterOrigOpts", (int)EnterPlayModeOptions.DisableDomainReload);
    }

    static string GetArg(string flag, string def)
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i + 1 < args.Length; i++)
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return def;
    }
}
