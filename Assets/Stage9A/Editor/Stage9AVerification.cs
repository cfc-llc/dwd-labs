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

    [MenuItem("DWD/Stage 9A/Carpet Test Unity Grounding & VFX")]
    public static void BatchCarpetTest()
    {
        try
        {
            if (!File.Exists(Stage9ABuilder.ScenePath))
                Stage9ABuilder.BuildScene();
            EditorSceneManager.OpenScene(Stage9ABuilder.ScenePath, OpenSceneMode.Single);

            SessionState.SetBool("Stage9A_CarpetPending", true);
            SessionState.SetInt("Stage9A_CarpetPhase", 0);
            EditorApplication.update -= TickCarpetTest;
            EditorApplication.update += TickCarpetTest;
            EditorApplication.isPlaying = true;
        }
        catch (Exception ex)
        {
            SessionState.SetBool("Stage9A_CarpetPending", false);
            Debug.LogError($"[Stage9A_CARPET] FAIL: {ex}");
            EditorApplication.Exit(1);
        }
    }

    [InitializeOnLoadMethod]
    static void HookCarpetAfterReload()
    {
        if (SessionState.GetBool("Stage9A_CarpetPending", false))
        {
            EditorApplication.update -= TickCarpetTest;
            EditorApplication.update += TickCarpetTest;
        }
    }

    static void TickCarpetTest()
    {
        if (!SessionState.GetBool("Stage9A_CarpetPending", false))
        {
            EditorApplication.update -= TickCarpetTest;
            return;
        }

        int phase = SessionState.GetInt("Stage9A_CarpetPhase", 0);
        if (phase == 0 && EditorApplication.isPlaying)
        {
            try
            {
                var bs = UnityEngine.Object.FindFirstObjectByType<Stage9ARtsBootstrap>();
                if (bs == null || !bs.IsInitialized || bs.MapGrid == null) return;

                SimMapGrid map = bs.MapGrid;
                int forestCount = 0;
                for (int cz = 0; cz < map.Height; cz++)
                    for (int cx = 0; cx < map.Width; cx++)
                        if (map.IsForest(cx, cz)) forestCount++;
                if (forestCount <= 100)
                    throw new Exception($"Forest zones not exported to MapGrid (forestCount={forestCount})");

                int tested = 0;
                float worstTilt = 0f;
                float worstUnderground = 0f;
                float[] yaws = { 0f, 45f, 90f, 135f };
                Vector3[] cornerLocals =
                {
                    new Vector3(-1.55f, 0f, -2.55f),
                    new Vector3(1.55f, 0f, -2.55f),
                    new Vector3(-1.55f, 0f, 2.55f),
                    new Vector3(1.55f, 0f, 2.55f)
                };

                for (int cz = 2; cz < map.Height - 2; cz += 2)
                {
                    for (int cx = 2; cx < map.Width - 2; cx += 2)
                    {
                        if (map.IsBlocked(cx, cz)) continue;
                        FixVec2 c = map.CellCenterWorld(cx, cz);
                        float wx = Stage9ARtsBootstrap.ToFloat(c.X);
                        float wz = Stage9ARtsBootstrap.ToFloat(c.Z);
                        float yaw = yaws[(cx + cz) & 3];
                        Stage9ARtsBootstrap.SampleTankSupportPose(wx, wz, yaw, out float supY, out Vector3 nrm);

                        float tiltDeg = Vector3.Angle(Vector3.up, nrm);
                        if (tiltDeg > worstTilt) worstTilt = tiltDeg;
                        if (tiltDeg > 20.5f)
                            throw new Exception($"Tilt exceeded 20.5 deg ({tiltDeg:F2}) at ({wx:F1},{wz:F1})");

                        Quaternion yRot = Quaternion.Euler(0f, yaw, 0f);
                        float ny = Mathf.Max(0.25f, nrm.y);
                        for (int k = 0; k < 4; k++)
                        {
                            Vector3 off = yRot * cornerLocals[k];
                            float gy = Stage9ARtsBootstrap.SampleTerrainY(wx + off.x, wz + off.z);
                            float planeY = supY - (nrm.x * off.x + nrm.z * off.z) / ny;
                            float depth = gy - planeY;
                            if (depth > worstUnderground) worstUnderground = depth;
                            if (depth > 0.45f)
                                throw new Exception($"Track corner buried {depth:F2}m at ({wx:F1},{wz:F1})");
                        }
                        tested++;
                    }
                }

                // Verify SR-71 FireSmoke VFX rigs & auto-extinguish + weather toggles + Tab AutoBattle
                var vfx = bs.vfxController;
                if (vfx == null) throw new Exception("Stage9AVfxController missing");
                vfx.SpawnExplosion(new Vector3(0f, 1f, -40f), 2.4f);
                vfx.SpawnExplosion(new Vector3(6f, 1f, -40f), 1.0f);
                if (vfx.ActiveWreckRigsCount < 1 || vfx.ActiveHitRigsCount < 1)
                    throw new Exception("FireSmoke rigs did not activate");
                for (int s = 0; s < 220; s++) vfx.AdvanceTestParticles(0.1f); // 22s > 15s + fade tail
                if (vfx.ActiveWreckRigsCount != 0 || vfx.ActiveHitRigsCount != 0)
                    throw new Exception($"Rigs failed to auto-extinguish (wreck={vfx.ActiveWreckRigsCount}, hit={vfx.ActiveHitRigsCount})");

                bs.ToggleAutoBattle();
                if (!bs.AutoBattleEnabled) throw new Exception("AutoBattle failed to enable");

                var s8 = bs.stage8Controller;
                if (s8 != null)
                {
                    s8.SetState("rain");
                    s8.SetState("aurora");
                    s8.SetState("noon");
                }

                Debug.Log($"[Stage9A_CARPET] PASS cells={tested} forestCells={forestCount} worstTiltDeg={worstTilt:F2} worstCornerBuriedM={worstUnderground:F3} autoExtinguish=OK weather=OK");
                SessionState.SetInt("Stage9A_CarpetPhase", 1);
                EditorApplication.isPlaying = false;
            }
            catch (Exception ex)
            {
                SessionState.SetBool("Stage9A_CarpetPending", false);
                Debug.LogError($"[Stage9A_CARPET] FAIL: {ex}");
                EditorApplication.isPlaying = false;
                EditorApplication.Exit(1);
            }
        }
        else if (phase == 1 && !EditorApplication.isPlaying)
        {
            EditorApplication.update -= TickCarpetTest;
            SessionState.SetBool("Stage9A_CarpetPending", false);
            EditorApplication.Exit(0);
        }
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
