using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class Stage9ABuilder
{
    public const string ScenePath = "Assets/Stage9A/Stage9A_Rts.unity";

    [MenuItem("DWD/Stage 9A/Build Stage9A RTS Scene")]
    public static void BuildScene()
    {
        Stage9AMapExporter.ExportMapAndTape();

        EditorSceneManager.OpenScene("Assets/Stage8/Stage8Visual.unity", OpenSceneMode.Single);
        AssetDatabase.ImportAsset("Assets/Stage8/Shaders/Stage8F_Tank.shader", ImportAssetOptions.ForceUpdate);
        Directory.CreateDirectory("Assets/Stage9A/Materials");
        Directory.CreateDirectory("Assets/Stage9A/Meshes");

        // Load Object 279 V3 Scheme B GLB cleanly via Stage8FGlbData (preserves COLOR_0 PaintMask & exact submeshes)
        string glb279Path = Path.GetFullPath("Assets/Stage9A/Assets/Object279_V3_TC_B.glb");
        var raw279 = Stage8FGlbData.Load(glb279Path);

        Mesh Build279Part(string nodeName, string assetFileName, out string[] roles, out Stage8FGlbData.NodeData nodeData)
        {
            nodeData = raw279.nodes.Find(n => n.name == nodeName);
            if (nodeData == null || nodeData.meshIndex < 0)
                throw new System.Exception($"[Stage9A] Missing node {nodeName} in {glb279Path}");
            var mData = raw279.meshes[nodeData.meshIndex];
            roles = new string[mData.primitives.Count];
            for (int i = 0; i < mData.primitives.Count; i++)
            {
                string mn = mData.primitives[i].materialName ?? "";
                if (mn.Contains("Armor")) roles[i] = "Armor";
                else if (mn.Contains("Tracks")) roles[i] = "Tracks";
                else if (mn.Contains("Headlight")) roles[i] = "Headlight";
                else if (mn.Contains("Optics")) roles[i] = "Optics";
                else if (mn.Contains("BoreBlack")) roles[i] = "BoreBlack";
                else roles[i] = "DarkMetal";
            }
            Mesh rawMesh = Stage8FGeometryTools.BuildRawGlbMesh(mData, Path.GetFileNameWithoutExtension(assetFileName), fixOpenSheetWinding: false, flatFacet: true);
            return Stage8FGeometryTools.SaveMeshAsset(rawMesh, $"Assets/Stage9A/Meshes/{assetFileName}");
        }

        Mesh hullMesh = Build279Part("Tank_Hull", "Obj279_Hull_Mesh.asset", out string[] hullRoles, out _);
        Mesh tracksMesh = Build279Part("Tank_Tracks", "Obj279_Tracks_Mesh.asset", out string[] tracksRoles, out _);
        Mesh turretMesh = Build279Part("Tank_Turret", "Obj279_Turret_Mesh.asset", out string[] turretRoles, out var turretNode);
        Mesh barrelMesh = Build279Part("Tank_Barrel", "Obj279_Barrel_Mesh.asset", out string[] barrelRoles, out var barrelNode);

        string glb279Lod1Path = Path.GetFullPath("Assets/Stage9A/Assets/Object279_V3_TC_B_LOD1.glb");
        Mesh hullMeshLod1 = hullMesh, tracksMeshLod1 = tracksMesh, turretMeshLod1 = turretMesh, barrelMeshLod1 = barrelMesh;
        string[] hullRolesLod1 = hullRoles, tracksRolesLod1 = tracksRoles, turretRolesLod1 = turretRoles, barrelRolesLod1 = barrelRoles;
        if (File.Exists(glb279Lod1Path))
        {
            var raw279Lod1 = Stage8FGlbData.Load(glb279Lod1Path);
            Mesh Build279Lod1Part(string nodeName, string assetFileName, out string[] roles)
            {
                var nd = raw279Lod1.nodes.Find(n => n.name == nodeName);
                if (nd == null || nd.meshIndex < 0)
                    throw new System.Exception($"[Stage9A] Missing LOD1 node {nodeName} in {glb279Lod1Path}");
                var mData = raw279Lod1.meshes[nd.meshIndex];
                roles = new string[mData.primitives.Count];
                for (int i = 0; i < mData.primitives.Count; i++)
                {
                    string mn = mData.primitives[i].materialName ?? "";
                    if (mn.Contains("Armor")) roles[i] = "Armor";
                    else if (mn.Contains("Tracks")) roles[i] = "Tracks";
                    else if (mn.Contains("Headlight")) roles[i] = "Headlight";
                    else if (mn.Contains("Optics")) roles[i] = "Optics";
                    else if (mn.Contains("BoreBlack")) roles[i] = "BoreBlack";
                    else roles[i] = "DarkMetal";
                }
                Mesh rawMesh = Stage8FGeometryTools.BuildRawGlbMesh(mData, Path.GetFileNameWithoutExtension(assetFileName), fixOpenSheetWinding: false, flatFacet: true);
                return Stage8FGeometryTools.SaveMeshAsset(rawMesh, $"Assets/Stage9A/Meshes/{assetFileName}");
            }
            hullMeshLod1 = Build279Lod1Part("Tank_Hull_LOD1", "Obj279_LOD1_Hull_Mesh.asset", out hullRolesLod1);
            tracksMeshLod1 = Build279Lod1Part("Tank_Tracks_LOD1", "Obj279_LOD1_Tracks_Mesh.asset", out tracksRolesLod1);
            turretMeshLod1 = Build279Lod1Part("Tank_Turret_LOD1", "Obj279_LOD1_Turret_Mesh.asset", out turretRolesLod1);
            barrelMeshLod1 = Build279Lod1Part("Tank_Barrel_LOD1", "Obj279_LOD1_Barrel_Mesh.asset", out barrelRolesLod1);
        }

        // Create Blue (Voronoi Desert + Cobalt Scheme B) / Red (Digital Camo + Crimson Scheme B) / Isolated Hardware materials
        Material olive = AssetDatabase.LoadAssetAtPath<Material>("Assets/Stage8F/Generated/Materials/Mat_Tank_ArmorOlive.mat");
        Material darkMetalTpl = AssetDatabase.LoadAssetAtPath<Material>("Assets/Stage8F/Generated/Materials/Mat_Tank_DarkMetal.mat");
        Material tracksTpl = AssetDatabase.LoadAssetAtPath<Material>("Assets/Stage8F/Generated/Materials/Mat_Tank_Tracks.mat");
        Material headlightTpl = AssetDatabase.LoadAssetAtPath<Material>("Assets/Stage8F/Generated/Materials/Mat_Tank_Headlight.mat");

        Material blueMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_ArmorBlue.mat", olive, new Color(0.65f, 0.56f, 0.42f), 0.08f, 0.60f,
            paintMode: 1f, ignoreVc: 1f, teamColor: new Color(0.18f, 0.44f, 0.86f));
        Material redMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_ArmorRed.mat", olive, new Color(0.45f, 0.46f, 0.44f), 0.08f, 0.60f,
            paintMode: 2f, ignoreVc: 1f, teamColor: new Color(0.76f, 0.17f, 0.20f));
        Material darkMetal = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_DarkMetal_279.mat", darkMetalTpl, darkMetalTpl.GetColor("_BaseColor"), darkMetalTpl.GetFloat("_Metallic"), darkMetalTpl.GetFloat("_Roughness"),
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black);
        Material tracks = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_Tracks_279.mat", tracksTpl, tracksTpl.GetColor("_BaseColor"), tracksTpl.GetFloat("_Metallic"), tracksTpl.GetFloat("_Roughness"),
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black);
        Material headlight = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_Headlight_279.mat", headlightTpl, headlightTpl.GetColor("_BaseColor"), 0.0f, 0.14f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black);
        headlight.SetFloat("_IsHeadlight", 1f);
        headlight.SetFloat("_EmissiveStrength", 1.2f);
        EditorUtility.SetDirty(headlight);
        Material opticsMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_Optics_279.mat", olive, new Color(0.08f, 0.22f, 0.20f), 0.18f, 0.10f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black);
        Material boreBlackMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_BoreBlack_279.mat", olive, new Color(0.02f, 0.02f, 0.02f), 0.0f, 0.95f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black);
        Material wreckMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_Wreck.mat", olive, new Color(0.11f, 0.10f, 0.10f), 0.05f, 0.92f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black);
        Material wreckTracksMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Tank_WreckTracks.mat", tracksTpl, new Color(0.08f, 0.08f, 0.08f), 0.05f, 0.95f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black);
        Material unlitFxMat = CreateOrUpdateUnlitMat("Assets/Stage9A/Materials/Mat_UnlitFx.mat");

        // Configure Stage8Root for 9A (keep noon lighting/terrain/mesas intact, disable 8A viewer/benchmark/hero tank)
        var s8Ctrl = Object.FindFirstObjectByType<Stage8Controller>();
        if (s8Ctrl != null)
        {
            s8Ctrl.currentState = "noon";
            s8Ctrl.stressTankCount = 0;
            if (s8Ctrl.tankRoot != null) s8Ctrl.tankRoot.SetActive(false);

            var viewer = s8Ctrl.GetComponent<Stage8Viewer>();
            if (viewer != null) viewer.enabled = false;
            var bench = s8Ctrl.GetComponent<Stage8FBenchmark>();
            if (bench != null) bench.enabled = false;
            var cap = s8Ctrl.GetComponent<Stage8Capture>();
            if (cap != null) cap.enabled = false;

            // Keep only FreeViewerCam active as the RTS MainCamera
            if (s8Ctrl.presetCameras != null)
            {
                for (int i = 0; i < s8Ctrl.presetCameras.Length; i++)
                {
                    if (s8Ctrl.presetCameras[i] != null)
                        s8Ctrl.presetCameras[i].gameObject.SetActive(false);
                }
            }
            if (s8Ctrl.freeCamera != null)
            {
                s8Ctrl.freeCamera.gameObject.SetActive(true);
                s8Ctrl.freeCamera.enabled = true;
                s8Ctrl.freeCamera.tag = "MainCamera";
            }
            s8Ctrl.activeCamIndex = -1;
            s8Ctrl.SelectCamera(-1);
        }

        // Keep 8A-1F Scene_LookDev_5BallRig_Root and Hero_SR71 intact in 9A

        // Add Stage9A_RtsRoot
        var oldRts = GameObject.Find("Stage9A_RtsRoot");
        if (oldRts != null) Object.DestroyImmediate(oldRts);

        var rtsGo = new GameObject("Stage9A_RtsRoot");
        var bootstrap = rtsGo.AddComponent<Stage9ARtsBootstrap>();
        var camCtrl = rtsGo.AddComponent<Stage9ACameraController>();
        var inputCtrl = rtsGo.AddComponent<Stage9AInputController>();
        var vfxCtrl = rtsGo.AddComponent<Stage9AVfxController>();
        var debugOverlay = rtsGo.AddComponent<Stage9ADebugOverlay>();
        var benchRunner = rtsGo.AddComponent<Stage9ABenchmarkRunner>();

        bootstrap.hullMesh = hullMesh;
        bootstrap.tracksMesh = tracksMesh;
        bootstrap.turretMesh = turretMesh;
        bootstrap.barrelMesh = barrelMesh;
        bootstrap.hullSubmeshRoles = hullRoles;
        bootstrap.tracksSubmeshRoles = tracksRoles;
        bootstrap.turretSubmeshRoles = turretRoles;
        bootstrap.barrelSubmeshRoles = barrelRoles;
        bootstrap.hullMeshLod1 = hullMeshLod1;
        bootstrap.tracksMeshLod1 = tracksMeshLod1;
        bootstrap.turretMeshLod1 = turretMeshLod1;
        bootstrap.barrelMeshLod1 = barrelMeshLod1;
        bootstrap.hullSubmeshRolesLod1 = hullRolesLod1;
        bootstrap.tracksSubmeshRolesLod1 = tracksRolesLod1;
        bootstrap.turretSubmeshRolesLod1 = turretRolesLod1;
        bootstrap.barrelSubmeshRolesLod1 = barrelRolesLod1;
        bootstrap.turretLocalPos = turretNode.localPosition;
        bootstrap.barrelLocalPos = barrelNode.localPosition;
        bootstrap.muzzleLocalOffset = new Vector3(0f, 0f, -5.48f);
        bootstrap.blueArmorMaterial = blueMat;
        bootstrap.redArmorMaterial = redMat;
        bootstrap.wreckArmorMaterial = wreckMat;
        bootstrap.wreckTracksMaterial = wreckTracksMat;
        bootstrap.darkMetalMaterial = darkMetal;
        bootstrap.tracksMaterial = tracks;
        bootstrap.headlightMaterial = headlight;
        bootstrap.opticsMaterial = opticsMat;
        bootstrap.boreBlackMaterial = boreBlackMat;
        bootstrap.unlitFxMaterial = unlitFxMat;
        Material groundMarkMat = CreateOrUpdateGroundMarkMat("Assets/Stage9A/Materials/Mat_Stage9A_GroundMark.mat");
        bootstrap.groundMarkMaterial = groundMarkMat;
        bootstrap.trackMarkMaterial = CreateOrUpdateLitGroundMarkMat("Assets/Stage9A/Materials/Mat_Stage9A_TrackMark.mat");
        bootstrap.bootMarkMaterial = CreateOrUpdateLitGroundMarkMat("Assets/Stage9A/Materials/Mat_Stage9A_BootMark.mat");

        bootstrap.stage8Controller = s8Ctrl;
        bootstrap.cameraController = camCtrl;
        bootstrap.inputController = inputCtrl;
        bootstrap.vfxController = vfxCtrl;
        bootstrap.debugOverlay = debugOverlay;

        // Wire 9E Rifleman Infantry V3 (W2) + Ghillie Sniper V4 (LOD0 + LOD1, 1.15x scale)
        ConfigureSoldierFbx("Assets/Stage9A/Assets/Infantry_V3.fbx", requireBlueChannel: false, expectedClips: new[] { "Idle", "Run", "Fire", "Death" });
        ConfigureSoldierFbx("Assets/Stage9A/Assets/Infantry_V3_LOD1.fbx", requireBlueChannel: false, expectedClips: new[] { "Idle", "Run", "Fire", "Death" });
        ConfigureSoldierFbx("Assets/Stage9A/Assets/Sniper_V4.fbx", requireBlueChannel: true, expectedClips: new[] { "Idle", "Run", "Fire_Kneel", "Fire_Prone", "Death" });
        ConfigureSoldierFbx("Assets/Stage9A/Assets/Sniper_V4_LOD1.fbx", requireBlueChannel: true, expectedClips: new[] { "Idle", "Run", "Fire_Kneel", "Fire_Prone", "Death" });
        ConfigureStaticFbx("Assets/Stage9A/Assets/EMoto_V1.fbx");
        ConfigureStaticFbx("Assets/Stage9A/Assets/EMoto_V1_LOD1.fbx");

        Material emotoBodyMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_EMoto_Body.mat", olive, new Color(0.28f, 0.35f, 0.16f), 0.08f, 0.62f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black, teamColorAlpha: 0f, ghillieMode: 0f, camoScale: 1f, dustStrength: 0.75f, edgeWearStrength: 0.15f);
        Material emotoFrameMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_EMoto_Frame.mat", olive, new Color(0.08f, 0.085f, 0.095f), 0.42f, 0.56f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black, teamColorAlpha: 0f, ghillieMode: 0f, camoScale: 1f, dustStrength: 0.70f, edgeWearStrength: 0.25f);
        Material emotoTireMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_EMoto_Tire.mat", olive, new Color(0.055f, 0.058f, 0.062f), 0.02f, 0.88f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black, teamColorAlpha: 0f, ghillieMode: 0f, camoScale: 1f, dustStrength: 0.95f, edgeWearStrength: 0f);
        Material emotoSeatMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_EMoto_Seat.mat", olive, new Color(0.09f, 0.09f, 0.10f), 0.04f, 0.72f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black, teamColorAlpha: 0f, ghillieMode: 0f, camoScale: 1f, dustStrength: 0.45f, edgeWearStrength: 0f);
        Material emotoMetalMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_EMoto_Metal.mat", olive, new Color(0.62f, 0.64f, 0.67f), 0.85f, 0.32f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black, teamColorAlpha: 0f, ghillieMode: 0f, camoScale: 1f, dustStrength: 0.40f, edgeWearStrength: 0.35f);
        Material emotoAccentMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_EMoto_Accent.mat", olive, new Color(0.84f, 0.26f, 0.03f), 0.10f, 0.45f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black, teamColorAlpha: 0f, ghillieMode: 0f, camoScale: 1f, dustStrength: 0.30f, edgeWearStrength: 0f);
        Material emotoOpticsMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_EMoto_Optics.mat", olive, new Color(0.75f, 0.86f, 0.96f), 0.15f, 0.14f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black, teamColorAlpha: 0f, ghillieMode: 0f, camoScale: 1f, dustStrength: 0f, edgeWearStrength: 0f);
        emotoOpticsMat.SetFloat("_IsHeadlight", 1f);
        emotoOpticsMat.SetFloat("_EmissiveStrength", 1.25f);
        EditorUtility.SetDirty(emotoOpticsMat);

        Material blueInfMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Infantry_Blue.mat", olive, new Color(0.65f, 0.56f, 0.42f), 0.06f, 0.68f,
            paintMode: 1f, ignoreVc: 1f, teamColor: new Color(0.18f, 0.44f, 0.86f), teamColorAlpha: 0.75f,
            ghillieMode: 0f, camoScale: 3.6f, dustStrength: 0.75f, edgeWearStrength: 0f, useRestPosUv: 1f);
        Material redInfMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Infantry_Red.mat", olive, new Color(0.45f, 0.46f, 0.44f), 0.06f, 0.68f,
            paintMode: 2f, ignoreVc: 1f, teamColor: new Color(0.76f, 0.17f, 0.20f), teamColorAlpha: 0.75f,
            ghillieMode: 0f, camoScale: 3.6f, dustStrength: 0.75f, edgeWearStrength: 0f, useRestPosUv: 1f);
        Material blueSnpMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Sniper_Blue.mat", olive, new Color(0.65f, 0.56f, 0.42f), 0.05f, 0.74f,
            paintMode: 1f, ignoreVc: 1f, teamColor: new Color(0.18f, 0.44f, 0.86f), teamColorAlpha: 0.75f,
            ghillieMode: 0f, camoScale: 3.6f, dustStrength: 0.75f, edgeWearStrength: 0f, useRestPosUv: 1f);
        Material redSnpMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Sniper_Red.mat", olive, new Color(0.45f, 0.46f, 0.44f), 0.05f, 0.74f,
            paintMode: 2f, ignoreVc: 1f, teamColor: new Color(0.76f, 0.17f, 0.20f), teamColorAlpha: 0.75f,
            ghillieMode: 0f, camoScale: 3.6f, dustStrength: 0.75f, edgeWearStrength: 0f, useRestPosUv: 1f);

        Material skinMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Infantry_Skin.mat", olive, new Color(0.68f, 0.50f, 0.38f), 0.0f, 0.74f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black, teamColorAlpha: 0f, ghillieMode: 0f, camoScale: 1f, dustStrength: 0.25f, edgeWearStrength: 0f, useRestPosUv: 1f);
        Material bootsMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Infantry_Boots.mat", olive, new Color(0.24f, 0.17f, 0.11f), 0.05f, 0.62f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black, teamColorAlpha: 0f, ghillieMode: 0f, camoScale: 1f, dustStrength: 0.95f, edgeWearStrength: 0f, useRestPosUv: 1f);
        Material gearMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Infantry_Gear.mat", olive, new Color(0.20f, 0.22f, 0.18f), 0.04f, 0.78f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black, teamColorAlpha: 0f, ghillieMode: 0f, camoScale: 1f, dustStrength: 0.70f, edgeWearStrength: 0f, useRestPosUv: 1f);
        Material gunMetalMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Infantry_GunMetal.mat", darkMetalTpl, new Color(0.085f, 0.090f, 0.098f), 0.62f, 0.40f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black, teamColorAlpha: 0f, ghillieMode: 0f, camoScale: 1f, dustStrength: 0.30f, edgeWearStrength: 0.4f, useRestPosUv: 1f);
        Material infOpticsMat = CreateOrUpdateTankMat("Assets/Stage9A/Materials/Mat_Infantry_Optics.mat", olive, new Color(0.04f, 0.07f, 0.12f), 0.10f, 0.22f,
            paintMode: 0f, ignoreVc: 1f, teamColor: Color.black, teamColorAlpha: 0f, ghillieMode: 0f, camoScale: 1f, dustStrength: 0f, edgeWearStrength: 0f);
        Material rockMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/Stage8F/Generated/Materials/Mat_Rock_SandstoneMain.mat");

        var infSquads = rtsGo.AddComponent<Stage9AInfantrySquads>();
        infSquads.infantryScale = 1.15f;
        infSquads.modelYawOffsetDeg = 180f;
        infSquads.infantryLod0Prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Stage9A/Assets/Infantry_V3.fbx");
        infSquads.infantryLod1Prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Stage9A/Assets/Infantry_V3_LOD1.fbx");
        infSquads.sniperLod0Prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Stage9A/Assets/Sniper_V4.fbx");
        infSquads.sniperLod1Prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Stage9A/Assets/Sniper_V4_LOD1.fbx");
        infSquads.emotoLod0Prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Stage9A/Assets/EMoto_V1.fbx");
        infSquads.emotoLod1Prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Stage9A/Assets/EMoto_V1_LOD1.fbx");
        infSquads.emotoBodyMat = emotoBodyMat;
        infSquads.emotoFrameMat = emotoFrameMat;
        infSquads.emotoTireMat = emotoTireMat;
        infSquads.emotoSeatMat = emotoSeatMat;
        infSquads.emotoMetalMat = emotoMetalMat;
        infSquads.emotoAccentMat = emotoAccentMat;
        infSquads.emotoOpticsMat = emotoOpticsMat;
        infSquads.blueInfantryUniformMat = blueInfMat;
        infSquads.redInfantryUniformMat = redInfMat;
        infSquads.blueSniperUniformMat = blueSnpMat;
        infSquads.redSniperUniformMat = redSnpMat;
        infSquads.skinMat = skinMat;
        infSquads.bootsMat = bootsMat;
        infSquads.gearMat = gearMat;
        infSquads.gunMetalMat = gunMetalMat;
        infSquads.opticsMat = infOpticsMat;
        infSquads.coverRockMat = rockMat;
        infSquads.unlitFxMaterial = unlitFxMat;
        infSquads.groundMarkMaterial = groundMarkMat;

        var infClips = LoadClips("Assets/Stage9A/Assets/Infantry_V3.fbx");
        infSquads.infIdleClip = FindClip(infClips, "Idle");
        infSquads.infRunClip = FindClip(infClips, "Run");
        infSquads.infFireClip = FindClip(infClips, "Fire");
        infSquads.infDeathClip = FindClip(infClips, "Death");

        var snpClips = LoadClips("Assets/Stage9A/Assets/Sniper_V4.fbx");
        infSquads.snpIdleClip = FindClip(snpClips, "Idle");
        infSquads.snpRunClip = FindClip(snpClips, "Run");
        infSquads.snpFireKneelClip = FindClip(snpClips, "Fire_Kneel");
        infSquads.snpFireProneClip = SanitizeFireProneClip(FindClip(snpClips, "Fire_Prone"));
        infSquads.snpDeathClip = FindClip(snpClips, "Death");

        bootstrap.infantrySquads = infSquads;

        camCtrl.cam = s8Ctrl != null ? s8Ctrl.freeCamera : Camera.main;
        inputCtrl.bootstrap = bootstrap;
        inputCtrl.cameraController = camCtrl;
        inputCtrl.vfx = vfxCtrl;
        vfxCtrl.unlitTemplateMaterial = unlitFxMat;
        vfxCtrl.fireSmokeShader = s8Ctrl != null && s8Ctrl.fireSmokeShader != null ? s8Ctrl.fireSmokeShader : Shader.Find("Stage8F/FireSmoke");
        vfxCtrl.sr71Shader = s8Ctrl != null && s8Ctrl.sr71Shader != null ? s8Ctrl.sr71Shader : Shader.Find("Stage8F/SR71");
        debugOverlay.bootstrap = bootstrap;
        debugOverlay.unlitTemplateMaterial = unlitFxMat;
        benchRunner.bootstrap = bootstrap;

        EnsureStage9BInstancedTemplates();
        Stage9CVatBaker.BakeInfantryAssets();

        EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), ScenePath);
        AssetDatabase.SaveAssets();
        AssetDatabase.ForceReserializeAssets(new[]
        {
            "Assets/Stage9A/Materials/Mat_Tank_ArmorBlue.mat",
            "Assets/Stage9A/Materials/Mat_Tank_ArmorRed.mat",
            "Assets/Resources/Stage9B_TankInstanced_Template.mat",
            "Assets/Resources/Stage9B_HeadlightBeam_Template.mat",
            "Assets/Resources/Stage9B_Tracer_Template.mat",
            "Assets/Resources/Stage9C_InfantryVat_Template.mat"
        });
        string blueYaml = File.ReadAllText("Assets/Stage9A/Materials/Mat_Tank_ArmorBlue.mat");
        if (!blueYaml.Contains("_PaintMode: 1") || !blueYaml.Contains("_TeamColor:") || !blueYaml.Contains("_TeamColorAlpha: 0.75"))
            throw new System.Exception($"[Stage9A] Mat_Tank_ArmorBlue.mat failed to serialize _PaintMode/_TeamColor/_TeamColorAlpha!\n{blueYaml}");
        foreach (string tplPath in new[]
        {
            "Assets/Resources/Stage9B_TankInstanced_Template.mat",
            "Assets/Resources/Stage9B_HeadlightBeam_Template.mat",
            "Assets/Resources/Stage9B_Tracer_Template.mat",
            "Assets/Resources/Stage9C_InfantryVat_Template.mat"
        })
        {
            string tplYaml = File.ReadAllText(tplPath);
            if (!tplYaml.Contains("m_EnableInstancingVariants: 1"))
                throw new System.Exception($"[Stage9A] {tplPath} missing m_EnableInstancingVariants: 1!\n{tplYaml}");
        }
        Debug.Log($"[Stage9A] Scene built and saved: {ScenePath}");
    }

    static void EnsureStage9BInstancedTemplates()
    {
        Directory.CreateDirectory("Assets/Resources");

        Material CreateOrUpdateTemplate(string path, string shaderName, Shader fallbackShader)
        {
            Shader sh = Shader.Find(shaderName) ?? fallbackShader;
            if (sh == null)
                throw new System.Exception($"[Stage9A] Missing shader '{shaderName}' for {path}");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(sh);
                AssetDatabase.CreateAsset(mat, path);
            }
            else if (mat.shader != sh)
            {
                mat.shader = sh;
            }
            mat.enableInstancing = true;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        Shader tankFallback = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Resources/Stage9B_TankInstanced.shader");
        Shader beamFallback = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Resources/Stage9B_HeadlightBeam.shader");
        Shader vatFallback = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Resources/Stage9C_InfantryVat.shader");
        CreateOrUpdateTemplate("Assets/Resources/Stage9B_TankInstanced_Template.mat", "Stage9B/TankInstanced", tankFallback);
        CreateOrUpdateTemplate("Assets/Resources/Stage9B_HeadlightBeam_Template.mat", "Stage9B/HeadlightBeam", beamFallback);
        CreateOrUpdateTemplate("Assets/Resources/Stage9B_Tracer_Template.mat", "Universal Render Pipeline/Unlit", Shader.Find("Sprites/Default"));
        CreateOrUpdateTemplate("Assets/Resources/Stage9C_InfantryVat_Template.mat", "Stage9C/InfantryVat", vatFallback);
    }

    static Material CreateOrUpdateTankMat(string path, Material template, Color color, float metallic, float roughness,
        float paintMode = 0f, float ignoreVc = 1f, Color? teamColor = null, float teamColorAlpha = 0.75f,
        float ghillieMode = 0f, float camoScale = 1f, float dustStrength = 1f, float edgeWearStrength = 1f, float useRestPosUv = 0f)
    {
        Shader tankShader = Shader.Find("Stage8F/Tank") ?? (template != null ? template.shader : null);
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(tankShader);
            AssetDatabase.CreateAsset(mat, path);
        }
        else if (tankShader != null && mat.shader != tankShader)
        {
            mat.shader = tankShader;
        }
        if (template != null && template.HasProperty("_SandPatinaTex"))
            mat.SetTexture("_SandPatinaTex", template.GetTexture("_SandPatinaTex"));
        mat.enableInstancing = true;
        mat.SetFloat("_IsHeadlight", 0f);
        mat.SetFloat("_EmissiveStrength", 1.1f);
        mat.SetColor("_BaseColor", color);
        mat.SetFloat("_Metallic", metallic);
        mat.SetFloat("_Roughness", roughness);
        mat.SetFloat("_PaintMode", paintMode);
        mat.SetFloat("_IgnoreVertexColor", ignoreVc);
        if (teamColor.HasValue) mat.SetColor("_TeamColor", teamColor.Value);
        mat.SetFloat("_TeamColorAlpha", teamColorAlpha);
        mat.SetFloat("_GhillieMode", ghillieMode);
        mat.SetFloat("_CamoScale", camoScale);
        mat.SetFloat("_UseRestPosUV", useRestPosUv);
        mat.SetFloat("_DustStrength", dustStrength);
        mat.SetFloat("_EdgeWearStrength", edgeWearStrength);
        EditorUtility.SetDirty(mat);
        return mat;
    }

    static void ConfigureStaticFbx(string assetPath)
    {
        var importer = AssetImporter.GetAtPath(assetPath) as ModelImporter;
        if (importer == null)
            throw new System.Exception($"[Stage9A] Missing FBX importer for {assetPath}");

        bool dirty = false;
        if (importer.animationType != ModelImporterAnimationType.None) { importer.animationType = ModelImporterAnimationType.None; dirty = true; }
        if (importer.importAnimation) { importer.importAnimation = false; dirty = true; }
        if (!importer.isReadable) { importer.isReadable = true; dirty = true; }
        if (importer.importNormals != ModelImporterNormals.Import) { importer.importNormals = ModelImporterNormals.Import; dirty = true; }
        if (importer.meshCompression != ModelImporterMeshCompression.Off) { importer.meshCompression = ModelImporterMeshCompression.Off; dirty = true; }
        if (importer.weldVertices) { importer.weldVertices = false; dirty = true; }
        if (dirty) importer.SaveAndReimport();
    }

    static void ConfigureSoldierFbx(string assetPath, bool requireBlueChannel, string[] expectedClips)
    {
        var importer = AssetImporter.GetAtPath(assetPath) as ModelImporter;
        if (importer == null)
            throw new System.Exception($"[Stage9A] Missing FBX importer for {assetPath}");

        bool dirty = false;
        if (importer.animationType != ModelImporterAnimationType.Generic) { importer.animationType = ModelImporterAnimationType.Generic; dirty = true; }
        if (!importer.importAnimation) { importer.importAnimation = true; dirty = true; }
        if (!importer.isReadable) { importer.isReadable = true; dirty = true; }
        if (importer.importNormals != ModelImporterNormals.Import) { importer.importNormals = ModelImporterNormals.Import; dirty = true; }
        if (importer.meshCompression != ModelImporterMeshCompression.Off) { importer.meshCompression = ModelImporterMeshCompression.Off; dirty = true; }
        if (importer.weldVertices) { importer.weldVertices = false; dirty = true; }

        if (dirty) importer.SaveAndReimport();

        var defClips = importer.defaultClipAnimations;
        if (defClips != null && defClips.Length > 0)
        {
            bool loopDirty = false;
            var curClips = importer.clipAnimations;
            if (curClips == null || curClips.Length != defClips.Length) { curClips = defClips; loopDirty = true; }
            for (int i = 0; i < curClips.Length; i++)
            {
                bool shouldLoop = !curClips[i].name.Contains("Death");
                if (curClips[i].loopTime != shouldLoop)
                {
                    curClips[i].loopTime = shouldLoop;
                    loopDirty = true;
                }
            }
            if (loopDirty)
            {
                importer.clipAnimations = curClips;
                importer.SaveAndReimport();
            }
        }

        // Assert PaintMask vertex colors & animation clips exist
        var go = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
        var smr = go != null ? go.GetComponentInChildren<SkinnedMeshRenderer>(true) : null;
        if (smr == null || smr.sharedMesh == null)
            throw new System.Exception($"[Stage9A] No SkinnedMeshRenderer in {assetPath}");

        Mesh m = smr.sharedMesh;
        if (m.subMeshCount != 6)
            throw new System.Exception($"[Stage9A] {assetPath} expected 6 submeshes, found {m.subMeshCount}");
        var c32 = m.colors32;
        if (c32 == null || c32.Length != m.vertexCount)
            throw new System.Exception($"[Stage9A] {assetPath} dropped vertex colors! len={(c32 == null ? 0 : c32.Length)} vs verts={m.vertexCount}");

        int greenCnt = 0, blueCnt = 0;
        for (int i = 0; i < c32.Length; i++)
        {
            if (c32[i].g > 128) greenCnt++;
            if (c32[i].b > 128) blueCnt++;
        }
        if (greenCnt == 0)
            throw new System.Exception($"[Stage9A] {assetPath} has 0 G>128 TeamColor vertices!");
        if (requireBlueChannel && blueCnt == 0)
            throw new System.Exception($"[Stage9A] {assetPath} has 0 B>128 Ghillie vertices!");

        var clips = LoadClips(assetPath);
        foreach (string exp in expectedClips)
        {
            if (FindClip(clips, exp) == null)
                throw new System.Exception($"[Stage9A] {assetPath} missing AnimationClip '{exp}'. Available: {string.Join(", ", clips.Select(c => c.name))}");
        }
        Debug.Log($"[Stage9A] Verified {assetPath}: verts={m.vertexCount} submeshes={m.subMeshCount} G={greenCnt} B={blueCnt} clips={clips.Length}");
    }

    static AnimationClip[] LoadClips(string fbxPath)
    {
        return AssetDatabase.LoadAllAssetsAtPath(fbxPath)
            .OfType<AnimationClip>()
            .Where(c => c != null && !c.name.StartsWith("__preview__"))
            .ToArray();
    }

    static AnimationClip FindClip(AnimationClip[] clips, string targetName)
    {
        foreach (var c in clips)
            if (string.Equals(c.name, targetName, System.StringComparison.OrdinalIgnoreCase))
                return c;
        foreach (var c in clips)
            if (c.name.EndsWith(targetName, System.StringComparison.OrdinalIgnoreCase) || c.name.Contains(targetName))
                return c;
        return null;
    }

    static AnimationClip SanitizeFireProneClip(AnimationClip src)
    {
        if (src == null) return null;
        var bindings = AnimationUtility.GetCurveBindings(src);
        EditorCurveBinding bx = default, by = default, bz = default, bw = default;
        bool hasX = false, hasY = false, hasZ = false, hasW = false;
        foreach (var b in bindings)
        {
            if (b.path == "Forearm_R" || b.path.EndsWith("/Forearm_R"))
            {
                if (b.propertyName == "m_LocalRotation.x") { bx = b; hasX = true; }
                else if (b.propertyName == "m_LocalRotation.y") { by = b; hasY = true; }
                else if (b.propertyName == "m_LocalRotation.z") { bz = b; hasZ = true; }
                else if (b.propertyName == "m_LocalRotation.w") { bw = b; hasW = true; }
            }
        }
        if (!hasX || !hasY || !hasZ || !hasW)
        {
            string sampleBindings = string.Join(", ", bindings.Take(12).Select(b => $"{b.path}:{b.propertyName}"));
            Debug.LogWarning($"[Stage9A] WARN: No Forearm_R m_LocalRotation bindings found in Fire_Prone; sample=[{sampleBindings}]");
            return src;
        }

        AnimationCurve cx = AnimationUtility.GetEditorCurve(src, bx);
        AnimationCurve cy = AnimationUtility.GetEditorCurve(src, by);
        AnimationCurve cz = AnimationUtility.GetEditorCurve(src, bz);
        AnimationCurve cw = AnimationUtility.GetEditorCurve(src, bw);

        const int N = 12;
        Quaternion[] qs = new Quaternion[N];
        float[] ts = new float[N];
        float len = Mathf.Max(0.01f, src.length);
        for (int i = 0; i < N; i++)
        {
            ts[i] = (i * len) / (N - 1);
            qs[i] = new Quaternion(cx.Evaluate(ts[i]), cy.Evaluate(ts[i]), cz.Evaluate(ts[i]), cw.Evaluate(ts[i])).normalized;
        }

        float maxAngle = 0f;
        for (int i = 0; i < N - 1; i++)
            maxAngle = Mathf.Max(maxAngle, Quaternion.Angle(qs[i], qs[i + 1]));

        if (maxAngle <= 45f)
        {
            Debug.Log($"[Stage9A] Sniper_V4 Fire_Prone Forearm_R already clean (maxAngle={maxAngle:0.1}deg)");
            return src;
        }

        AnimationClip clean = Object.Instantiate(src);
        clean.name = "Fire_Prone";
        Quaternion q7 = qs[7];
        Quaternion q11 = qs[11];
        if (Quaternion.Dot(q7, q11) < 0f)
            q11 = new Quaternion(-q11.x, -q11.y, -q11.z, -q11.w);

        Quaternion[] cleanQs = new Quaternion[N];
        for (int i = 0; i < N; i++)
        {
            Quaternion q = (i >= 8 && i <= 10)
                ? Quaternion.Slerp(q7, q11, (i - 7) / 4f).normalized
                : qs[i];
            if (i > 0 && Quaternion.Dot(cleanQs[i - 1], q) < 0f)
                q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
            cleanQs[i] = q;
        }

        AnimationCurve nx = new AnimationCurve();
        AnimationCurve ny = new AnimationCurve();
        AnimationCurve nz = new AnimationCurve();
        AnimationCurve nw = new AnimationCurve();
        for (int i = 0; i < N; i++)
        {
            nx.AddKey(new Keyframe(ts[i], cleanQs[i].x, 0f, 0f));
            ny.AddKey(new Keyframe(ts[i], cleanQs[i].y, 0f, 0f));
            nz.AddKey(new Keyframe(ts[i], cleanQs[i].z, 0f, 0f));
            nw.AddKey(new Keyframe(ts[i], cleanQs[i].w, 0f, 0f));
        }

        AnimationUtility.SetEditorCurve(clean, bx, nx);
        AnimationUtility.SetEditorCurve(clean, by, ny);
        AnimationUtility.SetEditorCurve(clean, bz, nz);
        AnimationUtility.SetEditorCurve(clean, bw, nw);
        clean.EnsureQuaternionContinuity();

        var clipSettings = AnimationUtility.GetAnimationClipSettings(src);
        clipSettings.loopTime = true;
        AnimationUtility.SetAnimationClipSettings(clean, clipSettings);

        const string cleanPath = "Assets/Stage9A/Assets/Sniper_V4_Fire_Prone_Clean.anim";
        if (AssetDatabase.LoadAssetAtPath<AnimationClip>(cleanPath) != null)
            AssetDatabase.DeleteAsset(cleanPath);
        AssetDatabase.CreateAsset(clean, cleanPath);

        float postMax = 0f;
        for (int i = 0; i < N - 1; i++)
            postMax = Mathf.Max(postMax, Quaternion.Angle(cleanQs[i], cleanQs[i + 1]));
        Debug.Log($"[Stage9A] Sanitized Sniper_V4 Fire_Prone Forearm_R flip (maxAngle={maxAngle:0.1}deg -> {postMax:0.1}deg)");
        return AssetDatabase.LoadAssetAtPath<AnimationClip>(cleanPath);
    }

    static Material CreateOrUpdateUnlitMat(string path)
    {
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        Shader sh = Shader.Find("Universal Render Pipeline/Unlit");
        if (mat == null)
        {
            mat = new Material(sh);
            AssetDatabase.CreateAsset(mat, path);
        }
        else
        {
            mat.shader = sh;
        }
        mat.SetFloat("_Surface", 1f);
        mat.SetFloat("_Blend", 0f);
        mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        mat.SetInt("_ZWrite", 0);
        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        mat.renderQueue = 3000;
        mat.SetColor("_BaseColor", Color.white);
        mat.color = Color.white;
        EditorUtility.SetDirty(mat);
        return mat;
    }

    static Material CreateOrUpdateGroundMarkMat(string path)
    {
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        Shader sh = Shader.Find("Universal Render Pipeline/Particles/Unlit") ?? Shader.Find("Sprites/Default");
        if (mat == null)
        {
            mat = new Material(sh);
            AssetDatabase.CreateAsset(mat, path);
        }
        else if (mat.shader != sh)
        {
            mat.shader = sh;
        }
        if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
        if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 0f);
        if (mat.HasProperty("_ColorMode")) mat.SetFloat("_ColorMode", 0f);
        if (mat.HasProperty("_SrcBlend")) mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        if (mat.HasProperty("_DstBlend")) mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        if (mat.HasProperty("_ZWrite")) mat.SetInt("_ZWrite", 0);
        if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", 0f);
        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        mat.DisableKeyword("_ALPHATEST_ON");
        mat.renderQueue = 3000;
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
        mat.color = Color.white;
        EditorUtility.SetDirty(mat);
        return mat;
    }

    static Material CreateOrUpdateLitGroundMarkMat(string path)
    {
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        Shader sh = Shader.Find("Stage8F/GroundMark");
        if (sh == null)
            throw new System.Exception("[Stage9A] Missing shader Stage8F/GroundMark");
        if (mat == null)
        {
            mat = new Material(sh);
            AssetDatabase.CreateAsset(mat, path);
        }
        else if (mat.shader != sh)
        {
            mat.shader = sh;
        }
        mat.enableInstancing = true;
        mat.SetColor("_BaseColor", new Color(0.42f, 0.22f, 0.11f, 0.92f));
        mat.SetFloat("_BumpScale", 1.5f);
        mat.SetFloat("_Roughness", 0.89f);
        EditorUtility.SetDirty(mat);
        return mat;
    }
}
