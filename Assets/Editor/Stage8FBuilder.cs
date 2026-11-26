using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

using UnityEditor.SceneManagement;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

public static class Stage8FBuilder
{
    const string SharedDir = "Assets/Stage8F/SharedAssets";
    const string OutputDir = "Assets/Stage8F";

    static void EnsureProjectLayers()
    {
        var tmAssets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset");
        if (tmAssets == null || tmAssets.Length == 0) return;
        var so = new SerializedObject(tmAssets[0]);
        var layersProp = so.FindProperty("layers");
        if (layersProp != null && layersProp.isArray)
        {
            void SetLayerName(int idx, string name)
            {
                if (idx < layersProp.arraySize)
                {
                    var el = layersProp.GetArrayElementAtIndex(idx);
                    if (el.stringValue != name) el.stringValue = name;
                }
            }
            SetLayerName(Stage8Layers.Ground, "Stage8Ground");
            SetLayerName(Stage8Layers.Solid, "Stage8Solid");
            SetLayerName(Stage8Layers.FX, "Stage8FX");
            so.ApplyModifiedPropertiesWithoutUndo();
        }
    }

    static void SetLayerRecursively(GameObject go, int layer)
    {
        if (!go) return;
        go.layer = layer;
        foreach (Transform ch in go.transform) SetLayerRecursively(ch.gameObject, layer);
    }

    [MenuItem("DWD/Stage 8/Probe 8A-1F Import Friction")]
    public static void ProbeImportFriction()
    {
        AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);

        string glbScenePath = $"{SharedDir}/Scene_8A1F_Full.glb";
        string glbTankPath = $"{SharedDir}/LowPoly_Tank.glb";
        string fbxScenePath = $"{SharedDir}/Scene_8A1F_Full.fbx";
        string layoutPath = Path.GetFullPath($"{SharedDir}/scene_layout.json");

        var layout = Stage8FMiniJson.AsDict(Stage8FMiniJson.Deserialize(File.ReadAllText(layoutPath)));
        var glbGo = AssetDatabase.LoadAssetAtPath<GameObject>(glbScenePath);
        var tankGo = AssetDatabase.LoadAssetAtPath<GameObject>(glbTankPath);
        var fbxGo = AssetDatabase.LoadAssetAtPath<GameObject>(fbxScenePath);

        var glbRaw = Stage8FGlbData.Load(Path.GetFullPath(glbScenePath));
        var tankRaw = Stage8FGlbData.Load(Path.GetFullPath(glbTankPath));

        var report = new Dictionary<string, object>();
        report["unity_version"] = Application.unityVersion;
        report["probed_at_utc"] = DateTime.UtcNow.ToString("o");
        report["gltfast_package"] = "com.unity.cloud.gltfast@6.20.0";

        // 1) Inspect glTFast ScriptedImporter on Scene_8A1F_Full.glb
        var gltfastInfo = InspectUnityAssetHierarchy(glbGo, glbScenePath);
        report["gltfast_scene_glb"] = gltfastInfo;

        // 2) Inspect glTFast ScriptedImporter on LowPoly_Tank.glb
        report["gltfast_tank_glb"] = InspectUnityAssetHierarchy(tankGo, glbTankPath);

        // 3) Inspect FBXImporter on Scene_8A1F_Full.fbx
        report["fbx_scene"] = InspectUnityAssetHierarchy(fbxGo, fbxScenePath);

        // 4) Inspect raw GLB attributes including COLOR_1
        var c1Report = new List<object>();
        foreach (var m in glbRaw.meshes)
        {
            for (int pi = 0; pi < m.primitives.Count; pi++)
            {
                var p = m.primitives[pi];
                if (p.hasColor1)
                {
                    c1Report.Add(new Dictionary<string, object>
                    {
                        ["mesh"] = m.name,
                        ["primitive"] = pi,
                        ["material"] = p.materialName,
                        ["verts"] = p.positions.Length,
                        ["tris"] = p.indices.Length / 3,
                        ["color1_sample0"] = new List<object> { p.color1[0].r, p.color1[0].g, p.color1[0].b, p.color1[0].a }
                    });
                }
            }
        }
        report["raw_glb_summary"] = new Dictionary<string, object>
        {
            ["nodes"] = glbRaw.nodes.Count,
            ["meshes"] = glbRaw.meshes.Count,
            ["materials"] = glbRaw.materialNames.Count,
            ["material_names"] = glbRaw.materialNames.Cast<object>().ToList(),
            ["color1_primitives_count"] = c1Report.Count,
            ["color1_primitives"] = c1Report,
            ["tank_nodes"] = tankRaw.nodes.Count,
            ["tank_meshes"] = tankRaw.meshes.Count,
            ["tank_materials"] = tankRaw.materialNames.Count
        };

        // 5) Check coordinate & open-sheet winding behavior in glTFast vs Raw GLB vs scene_layout.json
        var layoutCheck = new List<object>();
        var landmarks = Stage8FMiniJson.AsList(layout["landmarks"]);
        var expectedMap = new Dictionary<string, Vector3>();
        foreach (var lObj in landmarks)
        {
            var ld = Stage8FMiniJson.AsDict(lObj);
            expectedMap[Stage8FMiniJson.AsStr(ld["name"])] = Stage8FMiniJson.BlenderPosToUnity(ld["pos"]);
        }

        string[] probeNames = { "Mesa_Left", "Mesa_Right", "Butte_FarCenter", "Boulder_Inst_00", "Terrain_DesertChassis", "Lake_WaterPlane" };
        float maxRawErrorM = 0f;
        float maxGltfast180ErrorM = 0f;
        foreach (string pn in probeNames)
        {
            Transform gt = glbGo ? FindChildRecursive(glbGo.transform, pn) : null;
            Transform ft = fbxGo ? FindChildRecursive(fbxGo.transform, pn) : null;
            var rawNode = glbRaw.nodes.FirstOrDefault(n => n.name == pn);

            var entry = new Dictionary<string, object> { ["name"] = pn };
            if (gt != null)
            {
                Vector3 gp = gt.position;
                Vector3 gpRot180 = new Vector3(-gp.x, gp.y, -gp.z);
                entry["gltfast_pos"] = VecList(gp);
                entry["gltfast_rotY180_pos"] = VecList(gpRot180);
                if (expectedMap.TryGetValue(pn, out Vector3 exp))
                {
                    float err180 = Vector3.Distance(gpRot180, exp);
                    maxGltfast180ErrorM = Mathf.Max(maxGltfast180ErrorM, err180);
                    entry["layout_expected_pos"] = VecList(exp);
                    entry["gltfast_rotY180_error_m"] = err180;
                }
            }
            if (ft != null) entry["fbx_pos"] = VecList(ft.position);
            if (rawNode != null)
            {
                entry["raw_glb_unity_pos"] = VecList(rawNode.localPosition);
                if (expectedMap.TryGetValue(pn, out Vector3 exp))
                {
                    float errRaw = Vector3.Distance(rawNode.localPosition, exp);
                    maxRawErrorM = Mathf.Max(maxRawErrorM, errRaw);
                    entry["raw_glb_error_m"] = errRaw;
                }
            }
            layoutCheck.Add(entry);
        }
        report["coordinate_alignment"] = new Dictionary<string, object>
        {
            ["expected_unity_convention"] = "1 unit = 1m, +X East, +Y Up, +Z North (ux=bx, uy=bz, uz=by)",
            ["gltfast_requires_rotY180"] = true,
            ["max_gltfast_rotY180_error_mm"] = maxGltfast180ErrorM * 1000f,
            ["max_raw_glb_error_mm"] = maxRawErrorM * 1000f,
            ["samples"] = layoutCheck
        };

        // 6) Check open-sheet -Y normals & winding on Terrain_DesertChassis and Lake_WaterPlane
        report["open_sheet_winding_audit"] = new Dictionary<string, object>
        {
            ["Terrain_DesertChassis_gltfast"] = AuditOpenSheetWinding(glbGo, "Terrain_DesertChassis"),
            ["Lake_WaterPlane_gltfast"] = AuditOpenSheetWinding(glbGo, "Lake_WaterPlane"),
            ["Terrain_DesertChassis_fbx"] = AuditOpenSheetWinding(fbxGo, "Terrain_DesertChassis"),
            ["Lake_WaterPlane_fbx"] = AuditOpenSheetWinding(fbxGo, "Lake_WaterPlane"),
            ["Terrain_DesertChassis_raw_glb"] = AuditRawOpenSheet(glbRaw, "Terrain_DesertChassis"),
            ["Lake_WaterPlane_raw_glb"] = AuditRawOpenSheet(glbRaw, "Lake_WaterPlane")
        };

        string outJsonPath = Path.GetFullPath($"{OutputDir}/import_friction_unity.json");
        File.WriteAllText(outJsonPath, Stage8FMiniJson.Serialize(report, true));
        AssetDatabase.Refresh();
        Debug.Log($"[Stage8F] ProbeImportFriction PASS: wrote {outJsonPath}, gltfast_nodes={gltfastInfo["nodes"]}, raw_err_mm={maxRawErrorM * 1000f:0.###}, gltfast180_err_mm={maxGltfast180ErrorM * 1000f:0.###}");
    }

    static Dictionary<string, object> InspectUnityAssetHierarchy(GameObject root, string assetPath)
    {
        var dict = new Dictionary<string, object>();
        if (root == null)
        {
            dict["loaded"] = false;
            return dict;
        }
        dict["loaded"] = true;
        var allTransforms = root.GetComponentsInChildren<Transform>(true);
        var meshFilters = root.GetComponentsInChildren<MeshFilter>(true);
        var renderers = root.GetComponentsInChildren<MeshRenderer>(true);
        var uniqueMeshes = new HashSet<Mesh>();
        var uniqueMats = new HashSet<string>();
        int totalTris = 0;
        int meshesWithColor0 = 0;
        int meshesWithUv2 = 0;
        foreach (var mf in meshFilters)
        {
            var m = mf.sharedMesh;
            if (!m) continue;
            if (uniqueMeshes.Add(m))
            {
                if (m.colors != null && m.colors.Length > 0) meshesWithColor0++;
                if (m.uv2 != null && m.uv2.Length > 0) meshesWithUv2++;
            }
            totalTris += m.triangles.Length / 3;
        }
        foreach (var r in renderers)
            foreach (var mat in r.sharedMaterials)
                if (mat) uniqueMats.Add(mat.name);

        var subAssets = AssetDatabase.LoadAllAssetsAtPath(assetPath);
        int subMeshes = subAssets.Count(a => a is Mesh);
        int subMats = subAssets.Count(a => a is Material);

        dict["nodes"] = allTransforms.Length;
        dict["mesh_renderers"] = renderers.Length;
        dict["unique_meshes"] = uniqueMeshes.Count;
        dict["subasset_meshes"] = subMeshes;
        dict["total_instanced_tris"] = totalTris;
        dict["unique_material_names"] = uniqueMats.Count;
        dict["subasset_materials"] = subMats;
        dict["meshes_with_color0"] = meshesWithColor0;
        dict["meshes_with_uv2_color1"] = meshesWithUv2;
        return dict;
    }

    static Dictionary<string, object> AuditOpenSheetWinding(GameObject root, string nodeName)
    {
        var d = new Dictionary<string, object> { ["found"] = false };
        if (!root) return d;
        var t = FindChildRecursive(root.transform, nodeName);
        if (!t) return d;
        var mf = t.GetComponent<MeshFilter>();
        if (!mf || !mf.sharedMesh) return d;
        var m = mf.sharedMesh;
        d["found"] = true;
        d["submeshes"] = m.subMeshCount;
        d["verts"] = m.vertexCount;
        d["tris"] = m.triangles.Length / 3;
        d["has_color0"] = m.colors != null && m.colors.Length == m.vertexCount;
        d["has_uv2"] = m.uv2 != null && m.uv2.Length == m.vertexCount;
        d["local_euler"] = VecList(t.localEulerAngles);
        var norms = m.normals;
        int negY = norms.Count(n => n.y < -0.5f);
        int posY = norms.Count(n => n.y > 0.5f);
        d["stored_normal_negY_count"] = negY;
        d["stored_normal_posY_count"] = posY;

        var verts = m.vertices;
        var tris = m.triangles;
        int cwNegY = 0;
        int cwPosY = 0;
        for (int i = 0; i + 2 < tris.Length; i += 3)
        {
            Vector3 v0 = t.TransformPoint(verts[tris[i]]);
            Vector3 v1 = t.TransformPoint(verts[tris[i + 1]]);
            Vector3 v2 = t.TransformPoint(verts[tris[i + 2]]);
            Vector3 fn = Vector3.Cross(v1 - v0, v2 - v0);
            if (fn.y < 0f) cwNegY++;
            else if (fn.y > 0f) cwPosY++;
        }
        d["unity_geom_winding_negY_tris"] = cwNegY;
        d["unity_geom_winding_posY_tris"] = cwPosY;
        return d;
    }

    static Dictionary<string, object> AuditRawOpenSheet(Stage8FGlbData raw, string nodeName)
    {
        var d = new Dictionary<string, object> { ["found"] = false };
        var nd = raw.nodes.FirstOrDefault(n => n.name == nodeName);
        if (nd == null || nd.meshIndex < 0) return d;
        var mesh = raw.meshes[nd.meshIndex];
        d["found"] = true;
        d["primitives"] = mesh.primitives.Count;
        int negY = 0, posY = 0, geomNegY = 0, geomPosY = 0;
        foreach (var p in mesh.primitives)
        {
            if (p.normals != null)
            {
                negY += p.normals.Count(n => n.y < -0.5f);
                posY += p.normals.Count(n => n.y > 0.5f);
            }
            for (int i = 0; i + 2 < p.indices.Length; i += 3)
            {
                Vector3 fn = Vector3.Cross(p.positions[p.indices[i + 1]] - p.positions[p.indices[i]], p.positions[p.indices[i + 2]] - p.positions[p.indices[i]]);
                if (fn.y < 0f) geomNegY++;
                else if (fn.y > 0f) geomPosY++;
            }
        }
        d["raw_stored_normal_negY"] = negY;
        d["raw_stored_normal_posY"] = posY;
        d["raw_geom_winding_negY_tris"] = geomNegY;
        d["raw_geom_winding_posY_tris"] = geomPosY;
        return d;
    }

    static Transform FindChildRecursive(Transform root, string name)
    {
        if (root.name == name) return root;
        for (int i = 0; i < root.childCount; i++)
        {
            var r = FindChildRecursive(root.GetChild(i), name);
            if (r != null) return r;
        }
        return null;
    }

    static List<object> VecList(Vector3 v) => new List<object> { v.x, v.y, v.z };

    [MenuItem("DWD/Stage 8/Build 8A-1F Baked Assets & Meshes (Step 3)")]
    public static void BuildStep3Assets()
    {
        Stage8FGeometryTools.EnsureDirs();
        AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);

        string glbScenePath = Path.GetFullPath($"{SharedDir}/Scene_8A1F_Full.glb");
        string glbTankPath = Path.GetFullPath($"{SharedDir}/LowPoly_Tank.glb");
        string layoutPath = Path.GetFullPath($"{SharedDir}/scene_layout.json");

        var rawScene = Stage8FGlbData.Load(glbScenePath);
        var rawTank = Stage8FGlbData.Load(glbTankPath);
        var layout = Stage8FMiniJson.AsDict(Stage8FMiniJson.Deserialize(File.ReadAllText(layoutPath)));

        Vector3 heroPos = Stage8FMiniJson.BlenderPosToUnity(Stage8FMiniJson.AsDict(layout["hero_tank"])["pos"]);
        Vector3 rigPos = Stage8FMiniJson.BlenderPosToUnity(Stage8FMiniJson.AsDict(layout["lookdev_rig"])["pos"]);

        var heroVehicle = new Stage8FSceneData.HeroVehicleConfig
        {
            enabled = false,
            resourceName = "SR71_Blackbird",
            position = heroPos,
            yawDeg = 0f,
            hideLegacyHeroTank = false
        };
        string sr71LayoutPath = Path.GetFullPath($"{SharedDir}/sr71_layout.json");
        if (File.Exists(sr71LayoutPath))
        {
            var sr71Layout = Stage8FMiniJson.AsDict(Stage8FMiniJson.Deserialize(File.ReadAllText(sr71LayoutPath)));
            var srDict = sr71Layout != null && sr71Layout.TryGetValue("hero_sr71", out var hvObj) ? Stage8FMiniJson.AsDict(hvObj) : null;
            if (srDict != null)
            {
                heroVehicle.enabled = true;
                heroVehicle.position = Stage8FMiniJson.BlenderPosToUnity(srDict["pos"]);
                // Blender -Y forward mirrored across Z in Stage8FGlbReader vs glTFast -X differs by 180 deg around Y
                heroVehicle.yawDeg = 180f - Stage8FMiniJson.AsFloat(srDict["yaw_deg"], 0f);
                heroVehicle.hideLegacyHeroTank = sr71Layout.TryGetValue("hero_tank_hidden", out var htObj) && htObj is bool htb && htb;
            }
        }

        // 1) Build dense XZ point lists + spatial lookup grids + AABBs for Lake_WaterPlane & Road_Network
        var waterGrid = new Stage8FTerrainAndScatter.SpatialTriGridXZ(10f);
        var waterPts = new List<Vector2>();
        var waterNode = rawScene.nodes.Find(n => n.name == "Lake_WaterPlane");
        double waterYSum = 0.0;
        int waterYCnt = 0;
        Vector3 wMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        Vector3 wMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
        foreach (var p in rawScene.meshes[waterNode.meshIndex].primitives)
        {
            foreach (var vp in p.positions)
            {
                waterYSum += vp.y; waterYCnt++;
                wMin = Vector3.Min(wMin, vp);
                wMax = Vector3.Max(wMax, vp);
            }
            waterGrid.AddMesh(p.positions, p.indices, Matrix4x4.identity);
            for (int t = 0; t + 2 < p.indices.Length; t += 3)
            {
                Vector3 va = p.positions[p.indices[t]], vb = p.positions[p.indices[t + 1]], vc = p.positions[p.indices[t + 2]];
                Vector2 a = new Vector2(va.x, va.z), b = new Vector2(vb.x, vb.z), c = new Vector2(vc.x, vc.z);
                foreach (float f in new[] { 0.167f, 0.333f, 0.5f, 0.667f, 0.833f })
                {
                    waterPts.Add(Vector2.Lerp(a, b, f));
                    waterPts.Add(Vector2.Lerp(b, c, f));
                    waterPts.Add(Vector2.Lerp(c, a, f));
                }
                waterPts.Add(a); waterPts.Add(b); waterPts.Add(c);
            }
        }
        float waterLevelY = waterYCnt > 0 ? (float)(waterYSum / waterYCnt) : -1.65f;
        Bounds waterBounds = wMin.x <= wMax.x ? new Bounds((wMin + wMax) * 0.5f, wMax - wMin) : new Bounds(new Vector3(0f, waterLevelY, 0f), new Vector3(60f, 1f, 60f));
        Vector4 lakeCenterRadius = new Vector4(waterBounds.center.x, waterBounds.center.z, Mathf.Max(waterBounds.extents.x, 4f), Mathf.Max(waterBounds.extents.z, 4f));

        var roadGrid = new Stage8FTerrainAndScatter.SpatialTriGridXZ(12f);
        var trackTriGrid = new Stage8FTerrainAndScatter.SpatialTriGridXZ(12f);
        var roadPts = new List<Vector2>();
        var roadTrackPts = new List<Vector2>();
        var roadNode = rawScene.nodes.Find(n => n.name == "Road_Network");
        Vector3 rdMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        Vector3 rdMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
        for (int pi = 0; pi < rawScene.meshes[roadNode.meshIndex].primitives.Count; pi++)
        {
            var p = rawScene.meshes[roadNode.meshIndex].primitives[pi];
            foreach (var vp in p.positions) { rdMin = Vector3.Min(rdMin, vp); rdMax = Vector3.Max(rdMax, vp); }
            roadGrid.AddMesh(p.positions, p.indices, Matrix4x4.identity);
            bool isTrack = !p.materialName.Contains("Curb");
            if (isTrack) trackTriGrid.AddMesh(p.positions, p.indices, Matrix4x4.identity);
            for (int t = 0; t + 2 < p.indices.Length; t += 3)
            {
                Vector3 va = p.positions[p.indices[t]], vb = p.positions[p.indices[t + 1]], vc = p.positions[p.indices[t + 2]];
                Vector2 a = new Vector2(va.x, va.z), b = new Vector2(vb.x, vb.z), c = new Vector2(vc.x, vc.z);
                foreach (float f in new[] { 0f, 0.333f, 0.667f })
                {
                    roadPts.Add(Vector2.Lerp(a, b, f));
                    roadPts.Add(Vector2.Lerp(b, c, f));
                    roadPts.Add(Vector2.Lerp(c, a, f));
                }
                roadPts.Add((a + b + c) / 3f);
                if (isTrack)
                {
                    void SampleEdge(Vector2 p0, Vector2 p1)
                    {
                        int steps = Mathf.Clamp(Mathf.CeilToInt(Vector2.Distance(p0, p1) / 0.35f), 1, 24);
                        for (int s = 0; s <= steps; s++) roadTrackPts.Add(Vector2.Lerp(p0, p1, s / (float)steps));
                    }
                    SampleEdge(a, b); SampleEdge(b, c); SampleEdge(c, a);
                    roadTrackPts.Add((a + b + c) / 3f);
                }
            }
        }

        Bounds roadBounds = rdMin.x <= rdMax.x ? new Bounds((rdMin + rdMax) * 0.5f, rdMax - rdMin) : new Bounds(Vector3.zero, new Vector3(120f, 4f, 120f));

        // Collect raw rock footprints (world XZ, radius, height), tree XZ, bush XZ, & primary mesh placement scales
        var rockFootprints = new List<(float wx, float wz, float rad, float rockH)>();
        var meshScaleOrigin = new Dictionary<int, (float scale, Vector3 pos)>();
        var treeRawPts = new List<Vector2>();
        var bushRawPts = new List<Vector2>();
        var boulderRawPts = new List<Vector2>();

        // Precompute world matrices for rawScene nodes
        var nodeWorldM = new Matrix4x4[rawScene.nodes.Count];
        for (int i = 0; i < rawScene.nodes.Count; i++) nodeWorldM[i] = Matrix4x4.identity;
        for (int pass = 0; pass < 3; pass++)
        {
            for (int i = 0; i < rawScene.nodes.Count; i++)
            {
                var nd = rawScene.nodes[i];
                Matrix4x4 local = Matrix4x4.TRS(nd.localPosition, nd.localRotation, nd.localScale);
                nodeWorldM[i] = nd.parentIndex >= 0 ? nodeWorldM[nd.parentIndex] * local : local;
            }
        }

        for (int ni = 0; ni < rawScene.nodes.Count; ni++)
        {
            var nd = rawScene.nodes[ni];
            if (nd.meshIndex < 0) continue;
            string nm = nd.name;
            Matrix4x4 xf = nodeWorldM[ni];
            Vector3 wp = xf.GetColumn(3);
            if (nm.StartsWith("Tree_")) { treeRawPts.Add(new Vector2(wp.x, wp.z)); continue; }
            if (nm.StartsWith("Bush_") || nm.StartsWith("ShoreTuft_")) { bushRawPts.Add(new Vector2(wp.x, wp.z)); continue; }
            if (nm.StartsWith("Boulder_Inst_")) boulderRawPts.Add(new Vector2(wp.x, wp.z));
            if (nm == "Terrain_DesertChassis" || nm == "Lake_WaterPlane" || nm == "Road_Network" ||
                nm.StartsWith("Scene_Tank_") || nm.StartsWith("Scene_LookDev_")) continue;

            float wScale = Mathf.Max(xf.lossyScale.x, 0.25f);
            if (!meshScaleOrigin.ContainsKey(nd.meshIndex))
                meshScaleOrigin[nd.meshIndex] = (wScale, wp);

            var rm = rawScene.meshes[nd.meshIndex];
            Vector3 bMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 bMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            foreach (var pr in rm.primitives)
                foreach (var vp in pr.positions)
                {
                    Vector3 wvp = xf.MultiplyPoint3x4(vp);
                    bMin = Vector3.Min(bMin, wvp);
                    bMax = Vector3.Max(bMax, wvp);
                }
            if (bMin.x <= bMax.x)
            {
                // Skip rocks submerged inside lake water bounds so lake basin shoreline does not get false dust aprons
                if (bMax.y < waterLevelY + 0.5f && wp.x > waterBounds.min.x && wp.x < waterBounds.max.x && wp.z > waterBounds.min.z && wp.z < waterBounds.max.z)
                    continue;
                Vector3 cen = (bMin + bMax) * 0.5f, sz = bMax - bMin;
                float rad = Mathf.Max(sz.x, sz.z) * 0.50f;
                if (rad >= 0.9f) rockFootprints.Add((cen.x, cen.z, rad, sz.y));
            }
        }

        // Derive playfield bounds, rain-occlusion bounds, and full-world terrain height bounds dynamically
        Bounds playfieldBounds = new Bounds(waterBounds.center, waterBounds.size);
        foreach (var tp in treeRawPts) playfieldBounds.Encapsulate(new Vector3(tp.x, 0f, tp.y));
        playfieldBounds.Encapsulate(heroPos);
        playfieldBounds.Encapsulate(heroVehicle.position);
        playfieldBounds.Encapsulate(rigPos);
        playfieldBounds.Expand(new Vector3(36f, 0f, 36f));
        Vector4 playfieldBoundsXZ = new Vector4(playfieldBounds.min.x, playfieldBounds.min.z, playfieldBounds.max.x, playfieldBounds.max.z);

        float rainHalf = Mathf.Max(Mathf.Max(playfieldBounds.extents.x, playfieldBounds.extents.z), 110f);
        Vector4 rainOccRect = new Vector4(
            playfieldBounds.center.x - rainHalf,
            playfieldBounds.center.z - rainHalf,
            1f / (rainHalf * 2f),
            1f / (rainHalf * 2f));

        Bounds heightBounds = new Bounds(playfieldBounds.center, playfieldBounds.size);
        heightBounds.Encapsulate(roadBounds.min);
        heightBounds.Encapsulate(roadBounds.max);
        foreach (var rf in rockFootprints)
        {
            heightBounds.Encapsulate(new Vector3(rf.wx - rf.rad * 1.5f, 0f, rf.wz - rf.rad * 1.5f));
            heightBounds.Encapsulate(new Vector3(rf.wx + rf.rad * 1.5f, 0f, rf.wz + rf.rad * 1.5f));
        }
        heightBounds.Expand(new Vector3(80f, 0f, 80f));
        Vector4 terrainHeightRect = new Vector4(
            heightBounds.min.x,
            heightBounds.min.z,
            1f / Mathf.Max(heightBounds.size.x, 100f),
            1f / Mathf.Max(heightBounds.size.z, 100f));

        // 2) Bake 1024x2048 8SSEDT road_soil_mask.png and 1024x1024 oasis_biome_map.png
        Stage8FTerrainAndScatter.BakeRoadSoilMaskPng(rawScene, $"{Stage8FGeometryTools.GenDir}/road_soil_mask.png", out Vector4 roadRect);
        Stage8FTerrainAndScatter.BakeOasisBiomeMapPng(
            treeRawPts, bushRawPts, waterPts, roadPts, rockFootprints,
            $"{Stage8FGeometryTools.GenDir}/oasis_biome_map.png", out Vector4 biomeRect);

        // 3) Build Two-Stage Monument Valley sculpted terrain, procedural puddles & 5-ring horizon skirt
        var terrainNode = rawScene.nodes.Find(n => n.name == "Terrain_DesertChassis");
        Stage8FTerrainAndScatter.BuildSculptedTerrainAndSkirt(
            rawScene.meshes[terrainNode.meshIndex],
            rawScene.meshes[waterNode.meshIndex],
            trackTriGrid,
            roadGrid,
            roadPts, roadTrackPts, waterPts, rockFootprints, treeRawPts,
            heroPos, heroVehicle.position, rigPos,
            waterLevelY, waterBounds, roadBounds, playfieldBounds,
            out var puddles,
            out Mesh sculptedTerrain,
            out Mesh horizonSkirt,
            out var sculptedSampler);

        sculptedTerrain = Stage8FGeometryTools.SaveMeshAsset(sculptedTerrain, $"{Stage8FGeometryTools.MeshDir}/Terrain_DesertChassis_Sculpted.asset");
        horizonSkirt = Stage8FGeometryTools.SaveMeshAsset(horizonSkirt, $"{Stage8FGeometryTools.MeshDir}/Terrain_HorizonSkirt.asset");

        // 4) Subdivide lake water & build procedural contour puddles + untouched-height Road_Network + details
        var waterSub = Stage8FTerrainAndScatter.BuildSubdividedLakeWaterMesh(rawScene.meshes[waterNode.meshIndex]);
        waterSub = Stage8FGeometryTools.SaveMeshAsset(waterSub, $"{Stage8FGeometryTools.MeshDir}/Lake_WaterPlane_Subdivided.asset");

        var puddleMesh = Stage8FTerrainAndScatter.BuildCuratedPuddlesMesh(ref puddles, sculptedSampler, waterPts, roadPts);
        puddleMesh = Stage8FGeometryTools.SaveMeshAsset(puddleMesh, $"{Stage8FGeometryTools.MeshDir}/LowPolyPuddles.asset");

        var roadMesh = Stage8FGeometryTools.BuildTerrainConformingRoadMesh(rawScene.meshes[roadNode.meshIndex], sculptedSampler, trackTriGrid);
        roadMesh = Stage8FGeometryTools.SaveMeshAsset(roadMesh, $"{Stage8FGeometryTools.MeshDir}/Road_Network_Fixed.asset");

        Stage8FGeometryTools.SaveMeshAsset(Stage8FTerrainAndScatter.BuildProceduralTuftMesh("Grass_Tuft", 6, 0.34f, 0.28f), $"{Stage8FGeometryTools.MeshDir}/Grass_Tuft.asset");
        Stage8FGeometryTools.SaveMeshAsset(Stage8FTerrainAndScatter.BuildLowPolyPebbleMesh("Talus_Pebble", 31, 0.55f), $"{Stage8FGeometryTools.MeshDir}/Talus_Pebble.asset");
        Stage8FGeometryTools.SaveMeshAsset(Stage8FTerrainAndScatter.BuildLowPolyPebbleMesh("Micro_Pebble", 97, 0.22f), $"{Stage8FGeometryTools.MeshDir}/Micro_Pebble.asset");
        Stage8FGeometryTools.SaveMeshAsset(Stage8FGeometryTools.BuildMergedStressTankMesh(rawTank), $"{Stage8FGeometryTools.MeshDir}/StressTank_Merged.asset");

        // 5) Process all remaining GLB unique meshes by primitive material traits (Euclidean-welded chamfer + sculpted top + root flare)
        var processedMeshes = new Dictionary<int, string>();
        for (int mi = 0; mi < rawScene.meshes.Count; mi++)
        {
            var rm = rawScene.meshes[mi];
            string mn = SanitizeAssetName(rm.name);
            if (rm.name.StartsWith("Terrain_DesertChassis") || rm.name.StartsWith("Lake_WaterPlane") || rm.name.StartsWith("Road_Network"))
                continue;

            bool isRock = rm.primitives.Any(p =>
                p.materialName.IndexOf("Rock", StringComparison.OrdinalIgnoreCase) >= 0 ||
                p.materialName.IndexOf("Sandstone", StringComparison.OrdinalIgnoreCase) >= 0);
            bool hasBark = rm.primitives.Any(p =>
                p.materialName.IndexOf("Bark", StringComparison.OrdinalIgnoreCase) >= 0 ||
                p.materialName.IndexOf("Wood", StringComparison.OrdinalIgnoreCase) >= 0);
            bool hasFol = rm.primitives.Any(p =>
                p.materialName.IndexOf("Foliage", StringComparison.OrdinalIgnoreCase) >= 0);
            bool isTree = hasBark && hasFol;

            Mesh outM;
            if (isRock)
            {
                var info = meshScaleOrigin.TryGetValue(mi, out var pair) ? pair : (1f, Vector3.zero);
                outM = Stage8FGeometryTools.BuildChamferedRockMesh(rm, mn, applyTopRelief: true, (mi + 1) * 1.37f, info.Item1, info.Item2);
            }
            else if (isTree)
                outM = Stage8FGeometryTools.BuildTreeMeshWithRootFlare(rm, mn);
            else
                outM = Stage8FGeometryTools.BuildRawGlbMesh(rm, mn, fixOpenSheetWinding: false, flatFacet: false);

            string assetPath = $"{Stage8FGeometryTools.MeshDir}/{mn}.asset";
            Stage8FGeometryTools.SaveMeshAsset(outM, assetPath);
            processedMeshes[mi] = assetPath;
        }

        var cameraSpecs = new List<(Vector3 pos, Vector3 target)>();
        if (layout.TryGetValue("cameras", out var camsObj))
        {
            foreach (var kv in Stage8FMiniJson.AsDict(camsObj))
            {
                var spec = Stage8FMiniJson.AsDict(kv.Value);
                if (spec != null && spec.ContainsKey("loc") && spec.ContainsKey("target"))
                    cameraSpecs.Add((Stage8FMiniJson.BlenderPosToUnity(spec["loc"]), Stage8FMiniJson.BlenderPosToUnity(spec["target"])));
            }
        }

        // 6) Collect obstacle circles from landmarks, boulders, and foliage
        var obstacles = new List<(Vector2 pos, float rad)>();
        foreach (var lObj in Stage8FMiniJson.AsList(layout["landmarks"]))
        {
            var ld = Stage8FMiniJson.AsDict(lObj);
            Vector3 up = Stage8FMiniJson.BlenderPosToUnity(ld["pos"]);
            string nm = Stage8FMiniJson.AsStr(ld["name"]);
            float r = nm.StartsWith("Mesa_") ? 28f : (nm.StartsWith("Rock_") ? 14f : (nm.StartsWith("Butte_") ? 45f : 18f));
            obstacles.Add((new Vector2(up.x, up.z), r));
        }
        foreach (var bObj in Stage8FMiniJson.AsList(layout["boulder_instances"]))
        {
            var bd = Stage8FMiniJson.AsDict(bObj);
            Vector3 up = Stage8FMiniJson.BlenderPosToUnity(bd["pos"]);
            obstacles.Add((new Vector2(up.x, up.z), 3.6f));
        }
        var treePositions = new List<Vector2>();
        foreach (var fObj in Stage8FMiniJson.AsList(layout["foliage_instances"]))
        {
            var fd = Stage8FMiniJson.AsDict(fObj);
            Vector3 up = Stage8FMiniJson.BlenderPosToUnity(fd["pos"]);
            bool isTreeF = Stage8FMiniJson.AsStr(fd["asset"]).StartsWith("Tree_");
            if (isTreeF) treePositions.Add(new Vector2(up.x, up.z));
            obstacles.Add((new Vector2(up.x, up.z), isTreeF ? 2.4f : 1.1f));
        }

        // 7) Generate undercarriage bushes, perimeter arid scrub, grass, talus, pebbles & 499 stress tanks
        Stage8FTerrainAndScatter.GenerateScatterAndStressTankTransforms(
            sculptedSampler, waterGrid, roadGrid, puddles, heroPos, heroVehicle.position, rigPos,
            cameraSpecs, waterLevelY, playfieldBounds,
            obstacles, rockFootprints, treePositions, boulderRawPts, waterPts,
            out var oasisBushXfs, out var aridScrubXfs,
            out var grassXfs, out var talusXfs, out var microXfs, out var stressXfs);

        WriteMatrixListJson($"{Stage8FGeometryTools.GenDir}/oasis_details.json", new Dictionary<string, object>
        {
            ["oasis_bushes"] = EncodeMatrices(oasisBushXfs),
            ["arid_scrub"] = EncodeMatrices(aridScrubXfs),
            ["grass"] = EncodeMatrices(grassXfs),
            ["talus"] = EncodeMatrices(talusXfs),
            ["micro_pebble"] = EncodeMatrices(microXfs)
        });
        WriteMatrixListJson($"{Stage8FGeometryTools.GenDir}/stress_tank_transforms.json", new Dictionary<string, object>
        {
            ["count"] = stressXfs.Count,
            ["matrices"] = EncodeMatrices(stressXfs)
        });

        string dataAssetPath = $"{Stage8FGeometryTools.GenDir}/Stage8FSceneData.asset";
        var sceneData = AssetDatabase.LoadAssetAtPath<Stage8FSceneData>(dataAssetPath);
        if (!sceneData)
        {
            sceneData = ScriptableObject.CreateInstance<Stage8FSceneData>();
            AssetDatabase.CreateAsset(sceneData, dataAssetPath);
        }
        sceneData.roadSoilRect = roadRect;
        sceneData.oasisBiomeRect = biomeRect;
        sceneData.rainOccRect = rainOccRect;
        sceneData.terrainHeightRect = terrainHeightRect;
        sceneData.waterLevelY = waterLevelY;
        sceneData.lakeCenterRadius = lakeCenterRadius;
        sceneData.playfieldBoundsXZ = playfieldBoundsXZ;
        sceneData.heroVehicle = heroVehicle;
        sceneData.oasisBushMatrices = oasisBushXfs.ToArray();
        sceneData.aridScrubMatrices = aridScrubXfs.ToArray();
        sceneData.grassMatrices = grassXfs.ToArray();
        sceneData.talusMatrices = talusXfs.ToArray();
        sceneData.microPebbleMatrices = microXfs.ToArray();
        sceneData.stressTankMatrices = stressXfs.ToArray();
        sceneData.sculptedTerrainTris = sculptedTerrain.triangles.Length / 3;
        sceneData.subdividedLakeTris = waterSub.triangles.Length / 3;

        var wpRaw = Stage8FMiniJson.AsList(layout["flythrough_waypoints"]);
        var wps = new Vector3[wpRaw.Count];
        Vector3 wpSum = Vector3.zero;
        for (int wi = 0; wi < wpRaw.Count; wi++)
        {
            wps[wi] = Stage8FMiniJson.BlenderPosToUnity(wpRaw[wi]);
            wpSum += wps[wi];
        }
        sceneData.flythroughWaypoints = wps;
        sceneData.flythroughLookTarget = wps.Length > 0
            ? new Vector3(wpSum.x / wps.Length, waterLevelY + 5.65f, wpSum.z / wps.Length)
            : new Vector3(waterBounds.center.x, waterLevelY + 5.65f, waterBounds.center.z);

        var pInfos = new Stage8FSceneData.PuddleInfo[puddles.Length];
        for (int i = 0; i < puddles.Length; i++)
        {
            pInfos[i] = new Stage8FSceneData.PuddleInfo
            {
                id = i, cx = puddles[i].cx, cz = puddles[i].cz,
                rx = puddles[i].rx, rz = puddles[i].rz,
                surfaceY = puddles[i].surfaceY, depth = puddles[i].depth
            };
        }
        sceneData.puddles = pInfos;
        EditorUtility.SetDirty(sceneData);

        var puddleList = new List<object>();
        for (int i = 0; i < puddles.Length; i++)
        {
            puddleList.Add(new Dictionary<string, object>
            {
                ["id"] = i, ["cx"] = puddles[i].cx, ["cz"] = puddles[i].cz,
                ["rx"] = puddles[i].rx, ["rz"] = puddles[i].rz,
                ["surfaceY"] = puddles[i].surfaceY, ["depth"] = puddles[i].depth
            });
        }
        var meta = new Dictionary<string, object>
        {
            ["road_soil_rect"] = new List<object> { roadRect.x, roadRect.y, roadRect.z, roadRect.w },
            ["oasis_biome_rect"] = new List<object> { biomeRect.x, biomeRect.y, biomeRect.z, biomeRect.w },
            ["puddles"] = puddleList,
            ["terrain_verts"] = sculptedTerrain.vertexCount,
            ["terrain_tris"] = sculptedTerrain.triangles.Length / 3,
            ["lake_tris"] = waterSub.triangles.Length / 3,
            ["puddle_tris"] = puddleMesh.triangles.Length / 3,
            ["grass_count"] = grassXfs.Count,
            ["talus_count"] = talusXfs.Count,
            ["micro_pebble_count"] = microXfs.Count,
            ["stress_tank_count"] = stressXfs.Count
        };
        File.WriteAllText(Path.GetFullPath($"{Stage8FGeometryTools.GenDir}/scene_generated_meta.json"), Stage8FMiniJson.Serialize(meta, true));

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log($"[Stage8F] BuildStep3Assets PASS: terrainTris={sculptedTerrain.triangles.Length / 3}, lakeTris={waterSub.triangles.Length / 3}, puddles={puddles.Length}, grass={grassXfs.Count}, talus={talusXfs.Count}, micro={microXfs.Count}, stressTanks={stressXfs.Count}");
    }

    static string SanitizeAssetName(string raw)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) raw = raw.Replace(c, '_');
        return raw.Replace('/', '_').Replace('\\', '_');
    }

    static List<object> EncodeMatrices(List<Matrix4x4> list)
    {
        var arr = new List<object>(list.Count);
        foreach (var m in list)
        {
            var row = new List<object>(16);
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 4; c++)
                    row.Add(m[r, c]);
            arr.Add(row);
        }
        return arr;
    }

    static void WriteMatrixListJson(string assetPath, Dictionary<string, object> obj)
    {
        File.WriteAllText(Path.GetFullPath(assetPath), Stage8FMiniJson.Serialize(obj, false));
    }

    const string ScenePath = "Assets/Stage8/Stage8Visual.unity";

    [MenuItem("DWD/Stage 8/Build Full 8A-1F Scene (Step 4+5)")]
    public static void BuildScene()
    {
        // Ensure Step 3 baked assets exist (or rebuild quickly if missing)
        if (!AssetDatabase.LoadAssetAtPath<Stage8FSceneData>($"{Stage8FGeometryTools.GenDir}/Stage8FSceneData.asset"))
            BuildStep3Assets();

        EnsureProjectLayers();
        Stage8FGeometryTools.EnsureDirs();
        var sceneData = AssetDatabase.LoadAssetAtPath<Stage8FSceneData>($"{Stage8FGeometryTools.GenDir}/Stage8FSceneData.asset");
        ConfigureUrpAssetsAndProfiles(out Material fogMat, out VolumeProfile volProfile);
        var mats = CreateAllMaterials(sceneData, out Material skyMat, out Material waterMat, out Material puddleMat,
            out Material tankHeadMat, out Material lookdevEmMat, out Material grassMat,
            out Material talusMat, out Material pebbleMat, out Material[] stressTankMats,
            out Material rainStreakMat, out Material rainCurtainMat, out Material rainMistMat);

        string glbScenePath = Path.GetFullPath($"{SharedDir}/Scene_8A1F_Full.glb");
        string layoutPath = Path.GetFullPath($"{SharedDir}/scene_layout.json");
        var rawScene = Stage8FGlbData.Load(glbScenePath);
        var layout = Stage8FMiniJson.AsDict(Stage8FMiniJson.Deserialize(File.ReadAllText(layoutPath)));
        EditorUtility.SetDirty(sceneData);

        // Rebuild runtime spatial sampler from sculpted terrain so tree/bush placement conforms to dunes & hollows
        var sculptedTerrainMesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{Stage8FGeometryTools.MeshDir}/Terrain_DesertChassis_Sculpted.asset");
        var terrainSampler = new Stage8FTerrainAndScatter.SpatialTriGridXZ(12f);
        var tVerts = sculptedTerrainMesh.vertices;
        for (int sm = 0; sm < sculptedTerrainMesh.subMeshCount; sm++)
            terrainSampler.AddMesh(tVerts, sculptedTerrainMesh.GetTriangles(sm), Matrix4x4.identity);

        // Fresh Scene
        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        RenderSettings.skybox = skyMat;

        var root = new GameObject("Stage8Root");
        var ctrl = root.AddComponent<Stage8Controller>();
        var viewer = root.AddComponent<Stage8Viewer>();
        var capture = root.AddComponent<Stage8Capture>();
        var bench = root.AddComponent<Stage8FBenchmark>();
        viewer.controller = ctrl;

        ctrl.sceneData = sceneData;
        ctrl.skyboxMaterial = skyMat;
        ctrl.fogMaterial = fogMat;
        ctrl.lakeWaterMaterial = waterMat;
        ctrl.puddleMaterial = puddleMat;
        ctrl.oasisBushMesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{Stage8FGeometryTools.MeshDir}/Bush_Oasis_B_Mesh.asset");
        ctrl.oasisBushMaterials = new[] { mats["Mat_Foliage_BushMid"] };
        ctrl.aridScrubMesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{Stage8FGeometryTools.MeshDir}/Bush_Oasis_A_Mesh.asset");
        ctrl.aridScrubMaterials = new[] { mats["Mat_Foliage_DryScrub"] };
        ctrl.grassMesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{Stage8FGeometryTools.MeshDir}/Grass_Tuft.asset");
        ctrl.grassMaterial = grassMat;
        ctrl.talusMesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{Stage8FGeometryTools.MeshDir}/Talus_Pebble.asset");
        ctrl.talusMaterial = talusMat;
        ctrl.microPebbleMesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{Stage8FGeometryTools.MeshDir}/Micro_Pebble.asset");
        ctrl.microPebbleMaterial = pebbleMat;
        ctrl.stressTankMesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{Stage8FGeometryTools.MeshDir}/StressTank_Merged.asset");
        ctrl.stressTankMaterials = stressTankMats;
        ctrl.tankHeadlightMaterial = tankHeadMat;
        ctrl.lookdevEmissiveMaterial = lookdevEmMat;
        ctrl.sr71Shader = Shader.Find("Stage8F/SR71");
        ctrl.fireSmokeShader = Shader.Find("Stage8F/FireSmoke");
        ctrl.lightningShader = Shader.Find("Stage8F/Lightning");

        // Global Volume
        var volGo = new GameObject("GlobalVolume");
        volGo.transform.SetParent(root.transform, false);
        var vol = volGo.AddComponent<Volume>();
        vol.isGlobal = true;
        vol.sharedProfile = volProfile;
        ctrl.postVolume = vol;

        // Main Sun Light
        var sunGo = new GameObject("Sun");
        sunGo.transform.SetParent(root.transform, false);
        var sun = sunGo.AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.shadows = LightShadows.Soft;
        sun.shadowBias = 0.035f;
        sun.shadowNormalBias = 0.28f;
        var sunUal = sunGo.AddComponent<UniversalAdditionalLightData>();
        sunUal.usePipelineSettings = false;
        ctrl.sunLight = sun;

        // Terrain & Skirt (Ground layer)
        var terrainGo = CreateRenderObject("Terrain_DesertChassis", root.transform, sculptedTerrainMesh,
            new[] { mats["Mat_DesertSand"], mats["Mat_LakeBed"] }, castShadows: false, receiveShadows: true, layer: Stage8Layers.Ground);
        terrainGo.AddComponent<MeshCollider>().sharedMesh = sculptedTerrainMesh;

        var skirtMesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{Stage8FGeometryTools.MeshDir}/Terrain_HorizonSkirt.asset");
        var skirtGo = CreateRenderObject("Terrain_HorizonSkirt", root.transform, skirtMesh, new[] { mats["Mat_DesertSand"] }, false, true, Stage8Layers.Ground);
        skirtGo.AddComponent<MeshCollider>().sharedMesh = skirtMesh;

        // Lake & Procedural Puddles (Water layer = 4 so PlanarReflCam & camera collision skip them)
        var lakeMesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{Stage8FGeometryTools.MeshDir}/Lake_WaterPlane_Subdivided.asset");
        CreateRenderObject("Lake_WaterPlane", root.transform, lakeMesh, new[] { waterMat }, false, true, Stage8Layers.Water);

        var puddleMesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{Stage8FGeometryTools.MeshDir}/LowPolyPuddles.asset");
        CreateRenderObject("LowPolyPuddles", root.transform, puddleMesh, new[] { puddleMat }, false, true, Stage8Layers.Water);

        // Road Network (Ground layer)
        var roadMesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{Stage8FGeometryTools.MeshDir}/Road_Network_Fixed.asset");
        var roadGo = CreateRenderObject("Road_Network", root.transform, roadMesh, new[] { mats["Mat_RoadTrack"], mats["Mat_RoadCurb"] }, false, true, Stage8Layers.Ground);
        roadGo.AddComponent<MeshCollider>().sharedMesh = roadMesh;

        // Build full node hierarchy from Scene_8A1F_Full.glb (landmarks, boulders, foliage, HeroTank, LookDevRig)
        var landmarksGroup = new GameObject("Landmarks").transform; landmarksGroup.SetParent(root.transform, false);
        var bouldersGroup = new GameObject("Boulders").transform; bouldersGroup.SetParent(root.transform, false);
        var foliageGroup = new GameObject("Foliage").transform; foliageGroup.SetParent(root.transform, false);

        var occTriangles = new List<(Vector3 a, Vector3 b, Vector3 c)>();
        var nodeObjects = new GameObject[rawScene.nodes.Count];

        // First pass: instantiate all nodes except Terrain/Lake/Road
        for (int ni = 0; ni < rawScene.nodes.Count; ni++)
        {
            var nd = rawScene.nodes[ni];
            if (nd.name == "Terrain_DesertChassis" || nd.name == "Lake_WaterPlane" || nd.name == "Road_Network")
                continue;

            var go = new GameObject(nd.name);
            nodeObjects[ni] = go;
            if (nd.name.Contains("_Inst_") && nd.name.StartsWith("Boulder")) go.transform.SetParent(bouldersGroup, false);
            else if (nd.name.Contains("_Inst_") || nd.name.StartsWith("Tree_") || nd.name.StartsWith("Bush_") || nd.name.StartsWith("ShoreTuft"))
                go.transform.SetParent(foliageGroup, false);
            else if (nd.name.StartsWith("Mesa_") || nd.name.StartsWith("Butte_") || nd.name.StartsWith("Rock_") ||
                     nd.name.StartsWith("Hill_") || nd.name.StartsWith("Ridge_") || nd.name == "Boulder_LakeIslet")
                go.transform.SetParent(landmarksGroup, false);
            else
                go.transform.SetParent(root.transform, false);

            go.layer = Stage8Layers.Solid;
            go.transform.localPosition = nd.localPosition;
            go.transform.localRotation = nd.localRotation;
            go.transform.localScale = nd.localScale;
        }

        // Second pass: parent child nodes properly + re-ground scatter foliage/boulders onto sculpted terrain (preserving GLB proportions)
        for (int ni = 0; ni < rawScene.nodes.Count; ni++)
        {
            var nd = rawScene.nodes[ni];
            if (nodeObjects[ni] == null) continue;
            if (nd.parentIndex >= 0 && nodeObjects[nd.parentIndex] != null)
            {
                nodeObjects[ni].transform.SetParent(nodeObjects[nd.parentIndex].transform, false);
                nodeObjects[ni].transform.localPosition = nd.localPosition;
                nodeObjects[ni].transform.localRotation = nd.localRotation;
                nodeObjects[ni].transform.localScale = nd.localScale;
            }

            // Re-ground trees, bushes, tufts & scattered boulders cleanly without distorting authored GLB proportions
            Transform parentTf = nodeObjects[ni].transform.parent;
            if (nd.parentIndex < 0 && (parentTf == foliageGroup || parentTf == bouldersGroup))
            {
                Transform tr = nodeObjects[ni].transform;
                Vector3 wp = tr.position;
                if (terrainSampler.SampleHeight(wp.x, wp.z, out float gy, out _))
                {
                    float embed = parentTf == bouldersGroup ? 0.22f : 0.12f;
                    tr.position = new Vector3(wp.x, gy - embed, wp.z);
                }
            }

            // Assign processed mesh + Stage8F materials
            if (nd.meshIndex >= 0)
            {
                var rm = rawScene.meshes[nd.meshIndex];
                string mn = SanitizeAssetName(rm.name);
                var meshAsset = AssetDatabase.LoadAssetAtPath<Mesh>($"{Stage8FGeometryTools.MeshDir}/{mn}.asset");
                if (meshAsset != null)
                {
                    var mf = nodeObjects[ni].AddComponent<MeshFilter>();
                    mf.sharedMesh = meshAsset;
                    var mr = nodeObjects[ni].AddComponent<MeshRenderer>();
                    var slotMats = new Material[rm.primitives.Count];
                    bool hasTransparentSlot = false;
                    for (int pi = 0; pi < rm.primitives.Count; pi++)
                    {
                        string matKey = rm.primitives[pi].materialName;
                        Material assignedMat = mats.TryGetValue(matKey, out var assigned) ? assigned : mats["Mat_DesertSand"];
                        slotMats[pi] = assignedMat;
                        if (assignedMat != null && (assignedMat.GetTag("RenderType", false) == "Transparent" || assignedMat.renderQueue >= 2900))
                            hasTransparentSlot = true;
                    }
                    mr.sharedMaterials = slotMats;
                    mr.shadowCastingMode = ShadowCastingMode.On;
                    mr.receiveShadows = true;

                    // Skip MeshCollider only on tiny decorative low-profile ground tufts (maxXZ < 1.2m && height < 0.75m)
                    Vector3 mSize = Vector3.Scale(meshAsset.bounds.size, nodeObjects[ni].transform.lossyScale);
                    if (!(Mathf.Max(mSize.x, mSize.z) < 1.25f && mSize.y < 0.75f))
                        nodeObjects[ni].AddComponent<MeshCollider>().sharedMesh = meshAsset;

                    // Collect opaque overhead triangles inside RainOcclusion bake region
                    Vector3 wp = nodeObjects[ni].transform.position;
                    float occMinX = sceneData.rainOccRect.x;
                    float occMaxX = occMinX + 1f / Mathf.Max(sceneData.rainOccRect.z, 1e-6f);
                    float occMinZ = sceneData.rainOccRect.y;
                    float occMaxZ = occMinZ + 1f / Mathf.Max(sceneData.rainOccRect.w, 1e-6f);
                    if (!hasTransparentSlot &&
                        wp.x >= occMinX - 20f && wp.x <= occMaxX + 20f &&
                        wp.z >= occMinZ - 20f && wp.z <= occMaxZ + 20f)
                    {
                        var l2w = nodeObjects[ni].transform.localToWorldMatrix;
                        var vs = meshAsset.vertices;
                        var ts = meshAsset.triangles;
                        for (int t = 0; t + 2 < ts.Length; t += 3)
                            occTriangles.Add((l2w.MultiplyPoint3x4(vs[ts[t]]), l2w.MultiplyPoint3x4(vs[ts[t + 1]]), l2w.MultiplyPoint3x4(vs[ts[t + 2]])));
                    }
                }
            }
        }

        // Configure Hero Tank Headlight SpotLights (Real forward-facing URP SpotLights casting shadows in Aurora)
        int heroIdx = rawScene.nodes.FindIndex(n => n.name == "Scene_Tank_Root");
        if (heroIdx >= 0 && nodeObjects[heroIdx] != null)
        {
            var heroGo = nodeObjects[heroIdx];
            ctrl.tankRoot = heroGo;
            // Positioned cleanly in front of Scene_Tank_Hull front face (min.z = -3.374 in Unity -Z forward) so headlights never self-shadow
            ctrl.headlightLeft = CreateTankHeadlight("Headlight_Left", heroGo.transform, new Vector3(-1.10f, 1.15f, -3.52f));
            ctrl.headlightRight = CreateTankHeadlight("Headlight_Right", heroGo.transform, new Vector3(1.10f, 1.15f, -3.52f));
        }

        // Configure Global Sky Probe (skybox-only IBL across all terrain/water/road surfaces)
        var skyProbeGo = new GameObject("GlobalSkyProbe");
        skyProbeGo.transform.SetParent(root.transform, false);
        skyProbeGo.transform.position = new Vector3(0f, 25f, 0f);
        var skyProbe = skyProbeGo.AddComponent<ReflectionProbe>();
        skyProbe.mode = ReflectionProbeMode.Realtime;
        skyProbe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
        skyProbe.timeSlicingMode = ReflectionProbeTimeSlicingMode.NoTimeSlicing;
        skyProbe.clearFlags = ReflectionProbeClearFlags.Skybox;
        skyProbe.cullingMask = 0;
        skyProbe.resolution = 128;
        skyProbe.size = new Vector3(4000f, 4000f, 4000f);
        skyProbe.importance = 0;
        skyProbe.intensity = 1.0f;
        skyProbe.hdr = true;
        ctrl.globalSkyProbe = skyProbe;

        // Configure 5-Ball Look-Dev Rig PointLight & Realtime ReflectionProbe
        int rigIdx = rawScene.nodes.FindIndex(n => n.name == "Scene_LookDev_5BallRig_Root");
        if (rigIdx >= 0 && nodeObjects[rigIdx] != null)
        {
            var rigGo = nodeObjects[rigIdx];
            var emPtGo = new GameObject("LookDev_EmissiveLight");
            emPtGo.transform.SetParent(rigGo.transform, false);
            emPtGo.transform.localPosition = new Vector3(1.47f, 0.88f, 0f);
            var pt = emPtGo.AddComponent<Light>();
            pt.type = LightType.Point;
            pt.range = 18f;
            pt.color = new Color(1.0f, 0.74f, 0.34f);
            pt.intensity = 42f;
            pt.shadows = LightShadows.Soft;
            pt.shadowBias = 0.04f;
            pt.shadowNormalBias = 0.0f;
            pt.shadowNearPlane = 0.42f; // Skips Ball_Emissive sphere (r~0.38m) while shadowing neighbor spheres & rig floor
            ctrl.lookdevEmissiveLight = pt;

            var probeGo = new GameObject("LookDev_ReflectionProbe");
            probeGo.transform.SetParent(rigGo.transform, false);
            probeGo.transform.localPosition = new Vector3(0f, 1.55f, 0f);
            var probe = probeGo.AddComponent<ReflectionProbe>();
            probe.mode = ReflectionProbeMode.Realtime;
            probe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
            probe.timeSlicingMode = ReflectionProbeTimeSlicingMode.NoTimeSlicing;
            probe.resolution = 256;
            probe.size = new Vector3(12f, 7f, 12f);
            probe.importance = 2;
            probe.intensity = 0.72f;
            probe.hdr = true;
            probe.cullingMask = ~(1 << 4);
            ctrl.lookdevReflectionProbe = probe;
        }

        // Bake Static Overhead RainOcclusion Texture & Terrain Height Map using SceneData rects
        ctrl.staticRainOcclusionTex = BakeStaticRainOcclusion(occTriangles, terrainSampler, sceneData.rainOccRect, sceneData.waterLevelY);
        ctrl.terrainHeightTex = BakeTerrainHeightMap(terrainSampler, sceneData.terrainHeightRect, sceneData.waterLevelY);

        // Rain Streaks, Curtains, and Ground-Flush Splashes (prewarmed so batchmode Frame 0 shows full rain)
        CreateRainWeatherRig(root.transform, terrainSampler, sceneData.playfieldBoundsXZ, sceneData.waterLevelY, rainStreakMat, rainCurtainMat, rainMistMat, ctrl);

        // Locked Physical Cameras V1..V5 + FreeViewerCam + PlanarReflCam
        BuildCamerasAndReflCam(root.transform, layout, ctrl);

        // Configure RenderingLayers cleanly by layer/renderer/material properties (zero name strings)
        foreach (var r in root.GetComponentsInChildren<Renderer>(true))
        {
            int lay = r.gameObject.layer;
            bool excludeScgi =
                r.shadowCastingMode == ShadowCastingMode.ShadowsOnly ||
                lay == Stage8Layers.Water ||
                lay == Stage8Layers.FX ||
                r.bounds.extents.x > 800f;
            if (!excludeScgi)
            {
                foreach (var m in r.sharedMaterials)
                {
                    if (m != null && (m.GetTag("RenderType", false) == "Transparent" || m.renderQueue >= 2900))
                    {
                        excludeScgi = true;
                        break;
                    }
                }
            }
            r.renderingLayerMask = excludeScgi ? 1u : (1u | (1u << 1));
        }
        foreach (var l in root.GetComponentsInChildren<Light>(true))
            l.renderingLayerMask = unchecked((int)(1u | (1u << 1)));

        ctrl.SetState("noon");
        ctrl.SelectCamera(0);

        EditorSceneManager.SaveScene(scene, ScenePath);
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log($"[Stage8F] BuildScene PASS: saved {ScenePath} (tris={sceneData.sculptedTerrainTris}, lakes={sceneData.subdividedLakeTris}, stressSlots={sceneData.stressTankMatrices.Length})");
    }

    static GameObject CreateRenderObject(string name, Transform parent, Mesh mesh, Material[] mats, bool castShadows, bool receiveShadows, int layer)
    {
        var go = new GameObject(name);
        go.layer = layer;
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterials = mats;
        mr.shadowCastingMode = castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
        mr.receiveShadows = receiveShadows;
        return go;
    }

    static Light CreateTankHeadlight(string name, Transform tankParent, Vector3 localPos)
    {
        var go = new GameObject(name);
        go.transform.SetParent(tankParent, false);
        go.transform.localPosition = localPos;
        go.transform.localRotation = Quaternion.Euler(4.2f, 180f, 0f); // Tank local forward is -Z
        var sp = go.AddComponent<Light>();
        sp.type = LightType.Spot;
        sp.spotAngle = 56f;
        sp.innerSpotAngle = 22f;
        sp.range = 95f;
        sp.color = new Color(1.0f, 0.92f, 0.76f);
        sp.intensity = 0f;
        sp.shadows = LightShadows.Soft;
        sp.shadowBias = 0.03f;
        sp.shadowNormalBias = 0.0f;
        sp.shadowNearPlane = 0.45f;
        sp.enabled = false;
        return sp;
    }

    static Texture2D BakeStaticRainOcclusion(
        List<(Vector3 a, Vector3 b, Vector3 c)> tris,
        Stage8FTerrainAndScatter.SpatialTriGridXZ terrainSampler,
        Vector4 rainOccRect,
        float waterLevelY)
    {
        const int S = 512;
        float minX = rainOccRect.x, minZ = rainOccRect.y;
        float spanX = 1f / Mathf.Max(rainOccRect.z, 1e-6f);
        float spanZ = 1f / Mathf.Max(rainOccRect.w, 1e-6f);
        float invScaleX = S / spanX;
        float invScaleZ = S / spanZ;
        int N = S * S;

        var groundY = new float[N];
        var roofBuf = new float[N];
        var slantRoofBuf = new float[N];
        for (int iz = 0; iz < S; iz++)
        {
            float wz = minZ + (iz + 0.5f) / invScaleZ;
            for (int ix = 0; ix < S; ix++)
            {
                float wx = minX + (ix + 0.5f) / invScaleX;
                float gy = waterLevelY;
                if (terrainSampler != null && terrainSampler.SampleHeight(wx, wz, out float sy, out _))
                    gy = sy;
                int k = iz * S + ix;
                groundY[k] = gy;
                roofBuf[k] = -100f;
                slantRoofBuf[k] = -100f;
            }
        }

        void RasterizeTri(Vector3 va, Vector3 vb, Vector3 vc, Vector2 p2a, Vector2 p2b, Vector2 p2c, float[] dst)
        {
            float tMinX = Mathf.Min(p2a.x, Mathf.Min(p2b.x, p2c.x));
            float tMaxX = Mathf.Max(p2a.x, Mathf.Max(p2b.x, p2c.x));
            float tMinZ = Mathf.Min(p2a.y, Mathf.Min(p2b.y, p2c.y));
            float tMaxZ = Mathf.Max(p2a.y, Mathf.Max(p2b.y, p2c.y));
            int x0 = Mathf.Clamp(Mathf.FloorToInt((tMinX - minX) * invScaleX), 0, S - 1);
            int x1 = Mathf.Clamp(Mathf.CeilToInt((tMaxX - minX) * invScaleX), 0, S - 1);
            int z0 = Mathf.Clamp(Mathf.FloorToInt((tMinZ - minZ) * invScaleZ), 0, S - 1);
            int z1 = Mathf.Clamp(Mathf.CeilToInt((tMaxZ - minZ) * invScaleZ), 0, S - 1);
            float denom = (p2b.y - p2c.y) * (p2a.x - p2c.x) + (p2c.x - p2b.x) * (p2a.y - p2c.y);
            float maxY = Mathf.Max(va.y, Mathf.Max(vb.y, vc.y));

            for (int iz = z0; iz <= z1; iz++)
            {
                float wz = minZ + (iz + 0.5f) / invScaleZ;
                for (int ix = x0; ix <= x1; ix++)
                {
                    float wx = minX + (ix + 0.5f) / invScaleX;
                    float d1 = (wx - p2b.x) * (p2a.y - p2b.y) - (p2a.x - p2b.x) * (wz - p2b.y);
                    float d2 = (wx - p2c.x) * (p2b.y - p2c.y) - (p2b.x - p2c.x) * (wz - p2c.y);
                    float d3 = (wx - p2a.x) * (p2c.y - p2a.y) - (p2c.x - p2a.x) * (wz - p2a.y);
                    if (!((d1 < 0f || d2 < 0f || d3 < 0f) && (d1 > 0f || d2 > 0f || d3 > 0f)))
                    {
                        float y = maxY;
                        if (Mathf.Abs(denom) > 1e-6f)
                        {
                            float l1 = ((p2b.y - p2c.y) * (wx - p2c.x) + (p2c.x - p2b.x) * (wz - p2c.y)) / denom;
                            float l2 = ((p2c.y - p2a.y) * (wx - p2c.x) + (p2a.x - p2c.x) * (wz - p2c.y)) / denom;
                            float l3 = 1f - l1 - l2;
                            y = l1 * va.y + l2 * vb.y + l3 * vc.y;
                        }
                        int k = iz * S + ix;
                        if (y > dst[k]) dst[k] = y;
                    }
                }
            }
        }

        Vector3 rainDir = new Vector3(-0.34f, -1.0f, -0.06f).normalized;
        float shiftX = rainDir.x / -rainDir.y;
        float shiftZ = rainDir.z / -rainDir.y;

        foreach (var (a, b, c) in tris)
        {
            float maxY = Mathf.Max(a.y, Mathf.Max(b.y, c.y));
            if (maxY < -1.0f) continue;

            RasterizeTri(a, b, c, new Vector2(a.x, a.z), new Vector2(b.x, b.z), new Vector2(c.x, c.z), roofBuf);

            Vector3 cen = (a + b + c) / 3f;
            float triGy = 0f;
            if (terrainSampler != null && terrainSampler.SampleHeight(cen.x, cen.z, out float cgy, out _))
                triGy = cgy;
            Vector2 pa = new Vector2(a.x + shiftX * Mathf.Max(a.y - triGy, 0f), a.z + shiftZ * Mathf.Max(a.y - triGy, 0f));
            Vector2 pb = new Vector2(b.x + shiftX * Mathf.Max(b.y - triGy, 0f), b.z + shiftZ * Mathf.Max(b.y - triGy, 0f));
            Vector2 pc = new Vector2(c.x + shiftX * Mathf.Max(c.y - triGy, 0f), c.z + shiftZ * Mathf.Max(c.y - triGy, 0f));
            RasterizeTri(a, b, c, pa, pb, pc, slantRoofBuf);
        }

        float SmoothStepLocal(float e0, float e1, float x)
        {
            float t = Mathf.Clamp01((x - e0) / (e1 - e0));
            return t * t * (3f - 2f * t);
        }

        var softShelter = new float[N];
        var softAO = new float[N];
        var rawMaxRoof = new float[N];
        for (int k = 0; k < N; k++)
        {
            softShelter[k] = SmoothStepLocal(0.30f, 0.90f, slantRoofBuf[k] - groundY[k]);
            float hVert = roofBuf[k] - groundY[k];
            softAO[k] = SmoothStepLocal(0.35f, 1.45f, hVert) * Mathf.Exp(-Mathf.Max(hVert - 2.0f, 0f) * 0.055f);
            rawMaxRoof[k] = Mathf.Max(roofBuf[k], slantRoofBuf[k]);
        }

        void BoxBlurH(float[] src, float[] dst, int rad)
        {
            int win = rad * 2 + 1;
            for (int z = 0; z < S; z++)
            {
                int row = z * S;
                float sum = 0f;
                for (int k = -rad; k <= rad; k++)
                    sum += src[row + Mathf.Clamp(k, 0, S - 1)];
                for (int x = 0; x < S; x++)
                {
                    dst[row + x] = sum / win;
                    sum += src[row + Mathf.Min(x + rad + 1, S - 1)] - src[row + Mathf.Max(x - rad, 0)];
                }
            }
        }

        void BoxBlurV(float[] src, float[] dst, int rad)
        {
            int win = rad * 2 + 1;
            for (int x = 0; x < S; x++)
            {
                float sum = 0f;
                for (int k = -rad; k <= rad; k++)
                    sum += src[Mathf.Clamp(k, 0, S - 1) * S + x];
                for (int z = 0; z < S; z++)
                {
                    dst[z * S + x] = sum / win;
                    sum += src[Mathf.Min(z + rad + 1, S - 1) * S + x] - src[Mathf.Max(z - rad, 0) * S + x];
                }
            }
        }

        var blurTmp = new float[N];
        for (int pass = 0; pass < 3; pass++)
        {
            BoxBlurH(softShelter, blurTmp, 3);
            BoxBlurV(blurTmp, softShelter, 3);
        }
        for (int pass = 0; pass < 3; pass++)
        {
            BoxBlurH(softAO, blurTmp, 5);
            BoxBlurV(blurTmp, softAO, 5);
        }

        var maxTmp = new float[N];
        var dilatedRoof = new float[N];
        const int maxRad = 4;
        for (int z = 0; z < S; z++)
        {
            int row = z * S;
            for (int x = 0; x < S; x++)
            {
                float mx = -100f;
                for (int k = -maxRad; k <= maxRad; k++)
                    mx = Mathf.Max(mx, rawMaxRoof[row + Mathf.Clamp(x + k, 0, S - 1)]);
                maxTmp[row + x] = mx;
            }
        }
        for (int x = 0; x < S; x++)
        {
            for (int z = 0; z < S; z++)
            {
                float mx = -100f;
                for (int k = -maxRad; k <= maxRad; k++)
                    mx = Mathf.Max(mx, maxTmp[Mathf.Clamp(z + k, 0, S - 1) * S + x]);
                dilatedRoof[z * S + x] = mx;
            }
        }

        var cols = new Color[N];
        for (int i = 0; i < N; i++)
            cols[i] = new Color(dilatedRoof[i], Mathf.Clamp01(softShelter[i]), Mathf.Clamp01(softAO[i]), groundY[i]);

        string assetPath = $"{Stage8FGeometryTools.GenDir}/Stage8F_RainOcc.asset";
        var existing = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        if (existing != null && existing.width == S && existing.format == TextureFormat.RGBAHalf)
        {
            existing.SetPixels(cols);
            existing.Apply(false, false);
            EditorUtility.SetDirty(existing);
            return existing;
        }
        if (existing != null) AssetDatabase.DeleteAsset(assetPath);
        var tex = new Texture2D(S, S, TextureFormat.RGBAHalf, false, true)
        {
            name = "Stage8F_RainOcc",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear
        };
        tex.SetPixels(cols);
        tex.Apply(false, false);
        AssetDatabase.CreateAsset(tex, assetPath);
        return tex;
    }

    static Texture2D BakeTerrainHeightMap(Stage8FTerrainAndScatter.SpatialTriGridXZ terrainSampler, Vector4 heightRect, float waterLevelY)
    {
        const int S = 512;
        float minX = heightRect.x, sizeX = 1f / Mathf.Max(heightRect.z, 1e-6f);
        float minZ = heightRect.y, sizeZ = 1f / Mathf.Max(heightRect.w, 1e-6f);
        int N = S * S;
        var cols = new Color[N];
        for (int iz = 0; iz < S; iz++)
        {
            float wz = minZ + ((iz + 0.5f) / S) * sizeZ;
            for (int ix = 0; ix < S; ix++)
            {
                float wx = minX + ((ix + 0.5f) / S) * sizeX;
                float gy = waterLevelY;
                if (terrainSampler != null && terrainSampler.SampleHeight(wx, wz, out float sy, out _))
                    gy = sy;
                cols[iz * S + ix] = new Color(gy, 0f, 0f, 1f);
            }
        }

        string assetPath = $"{Stage8FGeometryTools.GenDir}/Stage8F_TerrainHeight.asset";
        var existing = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        if (existing != null && existing.width == S && existing.format == TextureFormat.RHalf)
        {
            existing.SetPixels(cols);
            existing.Apply(false, false);
            EditorUtility.SetDirty(existing);
            return existing;
        }
        if (existing != null) AssetDatabase.DeleteAsset(assetPath);
        var tex = new Texture2D(S, S, TextureFormat.RHalf, false, true)
        {
            name = "Stage8F_TerrainHeight",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear
        };
        tex.SetPixels(cols);
        tex.Apply(false, false);
        AssetDatabase.CreateAsset(tex, assetPath);
        return tex;
    }

    static void CreateRainWeatherRig(Transform parent, Stage8FTerrainAndScatter.SpatialTriGridXZ sampler,
        Vector4 playBoundsXZ, float waterLevelY,
        Material streakMat, Material curtainMat, Material mistMat, Stage8Controller ctrl)
    {
        // 1) Prewarmed stretched slanted falling raindrop particle system
        Vector3 rainDir = new Vector3(-0.34f, -1.0f, -0.06f).normalized;
        var rainGo = new GameObject("RainParticles");
        rainGo.layer = Stage8Layers.FX;
        rainGo.transform.SetParent(parent, false);
        float pCenX = 0.5f * (playBoundsXZ.x + playBoundsXZ.z);
        float pCenZ = 0.5f * (playBoundsXZ.y + playBoundsXZ.w);
        rainGo.transform.position = new Vector3(pCenX, 34f, pCenZ);
        var ps = rainGo.AddComponent<ParticleSystem>();
        var main = ps.main;
        main.loop = true;
        main.prewarm = true;
        main.duration = 1.4f;
        main.startLifetime = 1.15f;
        main.startSpeed = 0f;
        main.startSize = 0.024f;
        main.startColor = new Color(0.80f, 0.86f, 0.92f, 0.44f);
        main.maxParticles = 8500;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        var em = ps.emission;
        em.rateOverTime = 4200f;
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Box;
        shape.scale = new Vector3(135f, 8f, 135f);
        var vel = ps.velocityOverLifetime;
        vel.enabled = true;
        vel.space = ParticleSystemSimulationSpace.World;
        vel.x = new ParticleSystem.MinMaxCurve(rainDir.x * 42f);
        vel.y = new ParticleSystem.MinMaxCurve(rainDir.y * 42f);
        vel.z = new ParticleSystem.MinMaxCurve(rainDir.z * 42f);
        var psr = rainGo.GetComponent<ParticleSystemRenderer>();
        psr.renderMode = ParticleSystemRenderMode.Stretch;
        psr.velocityScale = 0.046f;
        psr.lengthScale = 0f;
        psr.sharedMaterial = streakMat;
        psr.shadowCastingMode = ShadowCastingMode.Off;
        rainGo.SetActive(false);
        ctrl.rainParticlesGo = rainGo;

        // 2) Ground-flush rain impact micro-splashes (prewarmed within playfield bounds)
        var spPos = new List<Vector3>();
        var spUv = new List<Vector2>();
        var spCol = new List<Color>();
        var spTris = new List<int>();
        var rng = new System.Random(773);
        float pSpanX = Mathf.Max(playBoundsXZ.z - playBoundsXZ.x, 40f);
        float pSpanZ = Mathf.Max(playBoundsXZ.w - playBoundsXZ.y, 40f);
        for (int i = 0; i < 260; i++)
        {
            float scaleF = i < 130 ? 0.55f : 0.95f;
            float wx = pCenX + ((float)rng.NextDouble() - 0.5f) * pSpanX * scaleF;
            float wz = pCenZ + ((float)rng.NextDouble() - 0.5f) * pSpanZ * scaleF;
            if (!sampler.SampleHeight(wx, wz, out float gy, out _)) continue;
            gy = Mathf.Max(gy, waterLevelY);
            float w = 0.24f + (float)rng.NextDouble() * 0.22f;
            float h = 0.12f + (float)rng.NextDouble() * 0.07f;
            float yaw = (float)rng.NextDouble() * Mathf.PI;
            Vector3 right = new Vector3(Mathf.Cos(yaw), 0f, Mathf.Sin(yaw)) * (w * 0.5f);
            Vector3 c = new Vector3(wx, gy, wz);
            int o = spPos.Count;
            spPos.Add(c - right); spPos.Add(c + right); spPos.Add(c + right + Vector3.up * h); spPos.Add(c - right + Vector3.up * h);
            spUv.Add(new Vector2(0, 0)); spUv.Add(new Vector2(1, 0)); spUv.Add(new Vector2(1, 1)); spUv.Add(new Vector2(0, 1));
            Color col = new Color(0.84f, 0.88f, 0.93f, 0.40f);
            spCol.Add(col); spCol.Add(col); spCol.Add(col); spCol.Add(col);
            spTris.Add(o); spTris.Add(o + 1); spTris.Add(o + 2);
            spTris.Add(o); spTris.Add(o + 2); spTris.Add(o + 3);
        }
        var spMesh = new Mesh { name = "RainSplashes_Mesh" };
        spMesh.SetVertices(spPos); spMesh.SetUVs(0, spUv); spMesh.SetColors(spCol); spMesh.SetTriangles(spTris, 0);
        spMesh = Stage8FGeometryTools.SaveMeshAsset(spMesh, $"{Stage8FGeometryTools.MeshDir}/RainSplashes_Mesh.asset");
        var spGo = CreateRenderObject("RainSplashes", parent, spMesh, new[] { mistMat }, false, false, Stage8Layers.FX);
        spGo.SetActive(false);
        ctrl.rainSplashesGo = spGo;

        // 3) 3 Concentric camera-following slanted rain-curtain cylinders (r=6.8, 17.5, 38.0m tilted by controller along -rainDir)
        var cPos = new List<Vector3>();
        var cUv = new List<Vector2>();
        var cUv1 = new List<Vector4>();
        var cCol = new List<Color>();
        var cTris = new List<int>();
        float[] radii = { 6.8f, 17.5f, 38.0f };
        float[] heights = { 76.0f, 160.0f, 290.0f };
        float[] uScales = { 22.0f, 26.0f, 24.0f };
        float[] vScales = { 9.5f, 12.5f, 14.0f };
        float[] alphas = { 0.22f, 0.12f, 0.07f };
        const int segs = 48;
        for (int ri = 0; ri < radii.Length; ri++)
        {
            float rad = radii[ri];
            float halfH = heights[ri] * 0.5f;
            Color cc = new Color(0.66f, 0.72f, 0.80f, alphas[ri]);
            Vector4 rMeta = new Vector4(ri, 0f, 0f, 0f);
            int baseV = cPos.Count;
            for (int si = 0; si <= segs; si++)
            {
                float frac = si / (float)segs;
                float ang = frac * Mathf.PI * 2f;
                float cx = Mathf.Cos(ang) * rad, cz = Mathf.Sin(ang) * rad;
                cPos.Add(new Vector3(cx, -halfH, cz));
                cPos.Add(new Vector3(cx,  halfH, cz));
                cUv.Add(new Vector2(frac * uScales[ri], 0f));
                cUv.Add(new Vector2(frac * uScales[ri], vScales[ri]));
                cUv1.Add(rMeta); cUv1.Add(rMeta);
                cCol.Add(cc); cCol.Add(cc);
            }
            for (int si = 0; si < segs; si++)
            {
                int b0 = baseV + si * 2;
                int b1 = b0 + 2;
                cTris.Add(b0); cTris.Add(b1); cTris.Add(b1 + 1);
                cTris.Add(b0); cTris.Add(b1 + 1); cTris.Add(b0 + 1);
            }
        }
        var cMesh = new Mesh { name = "RainCurtains_Mesh" };
        cMesh.SetVertices(cPos); cMesh.SetUVs(0, cUv); cMesh.SetUVs(1, cUv1); cMesh.SetColors(cCol); cMesh.SetTriangles(cTris, 0);
        cMesh = Stage8FGeometryTools.SaveMeshAsset(cMesh, $"{Stage8FGeometryTools.MeshDir}/RainCurtains_Mesh.asset");
        var cGo = CreateRenderObject("RainCurtains", parent, cMesh, new[] { curtainMat }, false, false, Stage8Layers.FX);
        cGo.SetActive(false);
        ctrl.rainCurtainsGo = cGo;
    }

    static void BuildCamerasAndReflCam(Transform root, Dictionary<string, object> layout, Stage8Controller ctrl)
    {
        var camsDict = Stage8FMiniJson.AsDict(layout["cameras"]);
        string[] camKeys = { "V1_Main", "V2_TopDown", "V3_Close_Tank_5Balls", "V4_ReverseOverview", "V3b_5Balls_Detail" };
        string[] camNames = { "Stage8_V1", "Stage8_V2", "Stage8_V3", "Stage8_V4", "Stage8_V5" };
        ctrl.presetCameras = new Camera[camKeys.Length];

        for (int i = 0; i < camKeys.Length; i++)
        {
            var spec = Stage8FMiniJson.AsDict(camsDict[camKeys[i]]);
            Vector3 pos = Stage8FMiniJson.BlenderPosToUnity(spec["loc"]);
            Vector3 target = Stage8FMiniJson.BlenderPosToUnity(spec["target"]);
            float lens = Stage8FMiniJson.AsFloat(spec["lens"], 28f);
            // Physical 16:9 36x20.25mm sensor -> vertical FOV
            float vfov = 2f * Mathf.Atan(20.25f / (2f * lens)) * Mathf.Rad2Deg;

            var go = new GameObject(camNames[i]);
            go.transform.SetParent(root, false);
            go.transform.position = pos;
            go.transform.LookAt(target, Vector3.up);
            if (i == 0) go.tag = "MainCamera";

            var cam = go.AddComponent<Camera>();
            cam.fieldOfView = vfov;
            cam.nearClipPlane = i == 4 ? 0.10f : 0.30f;
            cam.farClipPlane = 14000f;
            cam.allowHDR = true;
            cam.enabled = (i == 0);
            var uac = go.AddComponent<UniversalAdditionalCameraData>();
            uac.renderShadows = true;
            uac.renderPostProcessing = true;
            uac.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            uac.antialiasingQuality = AntialiasingQuality.High;
            ctrl.presetCameras[i] = cam;
        }

        // Free Viewer Camera
        var freeGo = new GameObject("FreeViewerCam");
        freeGo.transform.SetParent(root, false);
        freeGo.transform.SetPositionAndRotation(ctrl.presetCameras[0].transform.position, ctrl.presetCameras[0].transform.rotation);
        var freeCam = freeGo.AddComponent<Camera>();
        freeCam.fieldOfView = ctrl.presetCameras[0].fieldOfView;
        freeCam.nearClipPlane = 0.08f;
        freeCam.farClipPlane = 14000f;
        freeCam.allowHDR = true;
        freeCam.enabled = false;
        var fUac = freeGo.AddComponent<UniversalAdditionalCameraData>();
        fUac.renderShadows = true;
        fUac.renderPostProcessing = true;
        fUac.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
        fUac.antialiasingQuality = AntialiasingQuality.High;
        ctrl.freeCamera = freeCam;

        // Planar Reflection Camera (Water Layer 4 excluded; Reflection cameraType avoids allocating duplicate SCGI cache)
        var reflGo = new GameObject("PlanarReflCam");
        reflGo.transform.SetParent(root, false);
        reflGo.AddComponent<Stage8SkipPostPasses>();
        var reflCam = reflGo.AddComponent<Camera>();
        reflCam.cameraType = CameraType.Reflection;
        reflCam.cullingMask = ~(1 << 4);
        reflCam.allowHDR = true;
        reflCam.enabled = false;
        reflCam.nearClipPlane = 0.30f;
        reflCam.farClipPlane = 14000f;
        var rUac = reflGo.AddComponent<UniversalAdditionalCameraData>();
        rUac.renderShadows = false;
        rUac.renderPostProcessing = false;
        ctrl.planarReflCam = reflCam;
    }

    static void ConfigureUrpAssetsAndProfiles(out Material fogMat, out VolumeProfile volProfile)
    {
        // Enforce Direct3D12 (DXR) + disable Static Batching + Raw mesh buffers required by Surface Cache GI
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D12, GraphicsDeviceType.Direct3D11 });
        PlayerSettings.SetStaticBatchingForPlatform(BuildTarget.StandaloneWindows64, false);
        UnityEditor.Rendering.EditorGraphicsSettings.defaultMeshBufferTarget = UnityEditor.Rendering.DefaultMeshBufferTarget.Raw;

        int pcIdx = Array.IndexOf(QualitySettings.names, "PC");
        if (pcIdx >= 0 && QualitySettings.GetQualityLevel() != pcIdx)
            QualitySettings.SetQualityLevel(pcIdx, true);
        QualitySettings.realtimeReflectionProbes = true;

        fogMat = CreateOrUpdateMat("Mat_VolumetricFog", Shader.Find("Stage8F/VolumetricFog"), m => { });

        var pcRp = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>("Assets/Settings/PC_RPAsset.asset");
        if (pcRp != null)
        {
            pcRp.shadowDistance = 1100f;
            pcRp.shadowCascadeCount = 4;
            pcRp.cascade4Split = new Vector3(0.04f, 0.13f, 0.34f);
            pcRp.mainLightShadowmapResolution = 4096;
            pcRp.additionalLightsShadowmapResolution = 2048;
            pcRp.msaaSampleCount = 4;
            pcRp.supportsHDR = true;
            pcRp.shadowDepthBias = 0.035f;
            pcRp.shadowNormalBias = 0.28f;
            var so = new SerializedObject(pcRp);
            var soft = so.FindProperty("m_SoftShadowsSupported"); if (soft != null) soft.boolValue = true;
            var softQ = so.FindProperty("m_SoftShadowQuality"); if (softQ != null) softQ.intValue = 3;
            var addS = so.FindProperty("m_AdditionalLightShadowsSupported"); if (addS != null) addS.boolValue = true;
            var reqD = so.FindProperty("m_RequireDepthTexture"); if (reqD != null) reqD.boolValue = true;
            var reqO = so.FindProperty("m_RequireOpaqueTexture"); if (reqO != null) reqO.boolValue = true;
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(pcRp);
        }

        // Persistent VolumeProfile
        string vpPath = $"{Stage8FGeometryTools.GenDir}/Stage8F_VolumeProfile.asset";
        var vp = AssetDatabase.LoadAssetAtPath<VolumeProfile>(vpPath);
        if (!vp)
        {
            vp = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(vp, vpPath);
        }
        T EnsureVolComp<T>() where T : VolumeComponent
        {
            if (!vp.TryGet<T>(out var c)) c = vp.Add<T>(true);
            if (!EditorUtility.IsPersistent(c))
            {
                c.hideFlags = HideFlags.HideInHierarchy | HideFlags.HideInInspector;
                AssetDatabase.AddObjectToAsset(c, vp);
            }
            c.active = true;
            EditorUtility.SetDirty(c);
            return c;
        }
        var tm = EnsureVolComp<Tonemapping>();
        tm.mode.Override(TonemappingMode.AgX);
        var bloom = EnsureVolComp<Bloom>();
        bloom.threshold.Override(1.16f);
        bloom.intensity.Override(0.18f);
        bloom.scatter.Override(0.62f);
        var ca = EnsureVolComp<ColorAdjustments>();
        ca.postExposure.Override(0.0f);
        ca.contrast.Override(4f);
        ca.saturation.Override(-4f);
        var scgi = EnsureVolComp<SurfaceCacheGIVolumeOverride>();
        scgi.enabled.Override(true);
        scgi.ApplyPreset(SurfaceCacheGIVolumeOverride.PresetQuality.High);
        scgi.intensity.Override(1.0f);
        scgi.volumeSize.Override(128f);
        scgi.volumeCascadeCount.Override(4);
        scgi.volumeDistanceFallback.Override(true);
        scgi.lightTransportRenderingLayerMask.Override(1u << 1);
        EditorUtility.SetDirty(scgi);
        EditorUtility.SetDirty(vp);
        volProfile = vp;

        // Configure PC_Renderer: SSAO + Stage8FVolumetricFogFeature + SurfaceCacheGIRendererFeature
        var pcRenderer = AssetDatabase.LoadAssetAtPath<ScriptableRendererData>("Assets/Settings/PC_Renderer.asset");
        if (pcRenderer != null)
        {
            Stage8FVolumetricFogFeature volFeat = null;
            SurfaceCacheGIRendererFeature scgiFeat = null;
            foreach (var feat in pcRenderer.rendererFeatures)
            {
                if (!feat) continue;
                if (feat.GetType().Name.Contains("AmbientOcclusion"))
                {
                    feat.SetActive(true);
                    var fso = new SerializedObject(feat);
                    var s = fso.FindProperty("m_Settings");
                    if (s != null)
                    {
                        SetFloatProp(s, "Intensity", 0.40f);
                        SetFloatProp(s, "DirectLightingStrength", 0.18f);
                        SetFloatProp(s, "Radius", 1.85f);
                        SetFloatProp(s, "Falloff", 450f);
                    }
                    fso.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(feat);
                }
                else if (feat is Stage8FVolumetricFogFeature vf)
                {
                    volFeat = vf;
                }
                else if (feat is SurfaceCacheGIRendererFeature scf)
                {
                    scgiFeat = scf;
                }
            }
            if (volFeat == null)
            {
                volFeat = ScriptableObject.CreateInstance<Stage8FVolumetricFogFeature>();
                volFeat.name = "Stage8FVolumetricFogFeature";
                volFeat.hideFlags |= HideFlags.HideInHierarchy;
                AssetDatabase.AddObjectToAsset(volFeat, pcRenderer);
                AssetDatabase.SaveAssets();
                var rso = new SerializedObject(pcRenderer);
                var featsProp = rso.FindProperty("m_RendererFeatures");
                int idx = featsProp.arraySize;
                featsProp.InsertArrayElementAtIndex(idx);
                featsProp.GetArrayElementAtIndex(idx).objectReferenceValue = volFeat;
                var mapProp = rso.FindProperty("m_RendererFeatureMap");
                if (mapProp != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(volFeat, out _, out long localId))
                {
                    mapProp.arraySize = featsProp.arraySize;
                    mapProp.GetArrayElementAtIndex(idx).longValue = localId;
                }
                rso.ApplyModifiedPropertiesWithoutUndo();
            }
            if (scgiFeat == null)
            {
                scgiFeat = ScriptableObject.CreateInstance<SurfaceCacheGIRendererFeature>();
                scgiFeat.name = "SurfaceCacheGIRendererFeature";
                scgiFeat.hideFlags |= HideFlags.HideInHierarchy;
                AssetDatabase.AddObjectToAsset(scgiFeat, pcRenderer);
                AssetDatabase.SaveAssets();
                var rso = new SerializedObject(pcRenderer);
                var featsProp = rso.FindProperty("m_RendererFeatures");
                int idx = featsProp.arraySize;
                featsProp.InsertArrayElementAtIndex(idx);
                featsProp.GetArrayElementAtIndex(idx).objectReferenceValue = scgiFeat;
                var mapProp = rso.FindProperty("m_RendererFeatureMap");
                if (mapProp != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(scgiFeat, out _, out long localId))
                {
                    mapProp.arraySize = featsProp.arraySize;
                    mapProp.GetArrayElementAtIndex(idx).longValue = localId;
                }
                rso.ApplyModifiedPropertiesWithoutUndo();
            }
            scgiFeat.SetActive(true);
            EditorUtility.SetDirty(scgiFeat);
            volFeat.fogMaterial = fogMat;
            volFeat.SetActive(true);
            EditorUtility.SetDirty(volFeat);
            pcRenderer.SetDirty();
            EditorUtility.SetDirty(pcRenderer);
        }
    }

    static void SetFloatProp(SerializedProperty parent, string name, float val)
    {
        var p = parent.FindPropertyRelative(name);
        if (p != null && p.propertyType == SerializedPropertyType.Float) p.floatValue = val;
    }

    static Dictionary<string, Material> CreateAllMaterials(Stage8FSceneData sceneData,
        out Material skyMat, out Material waterMat, out Material puddleMat,
        out Material tankHeadMat, out Material lookdevEmMat, out Material grassMat,
        out Material talusMat, out Material pebbleMat, out Material[] stressTankMats,
        out Material rainStreakMat, out Material rainCurtainMat, out Material rainMistMat)
    {
        Texture2D T(string name) => AssetDatabase.LoadAssetAtPath<Texture2D>($"Assets/Stage8F/Textures/{name}");
        Texture2D G(string name) => AssetDatabase.LoadAssetAtPath<Texture2D>($"{Stage8FGeometryTools.GenDir}/{name}");

        var meta = Stage8FMiniJson.AsDict(Stage8FMiniJson.Deserialize(File.ReadAllText(Path.GetFullPath($"{Stage8FGeometryTools.GenDir}/scene_generated_meta.json"))));
        var rr = Stage8FMiniJson.AsList(meta["road_soil_rect"]);
        var br = Stage8FMiniJson.AsList(meta["oasis_biome_rect"]);
        Vector4 roadRect = new Vector4(Stage8FMiniJson.AsFloat(rr[0]), Stage8FMiniJson.AsFloat(rr[1]), Stage8FMiniJson.AsFloat(rr[2]), Stage8FMiniJson.AsFloat(rr[3]));
        Vector4 biomeRect = new Vector4(Stage8FMiniJson.AsFloat(br[0]), Stage8FMiniJson.AsFloat(br[1]), Stage8FMiniJson.AsFloat(br[2]), Stage8FMiniJson.AsFloat(br[3]));

        var dict = new Dictionary<string, Material>();

        skyMat = CreateOrUpdateMat("Mat_Skybox", Shader.Find("Stage8F/Skybox"), m => { });

        var terrainSh = Shader.Find("Stage8F/Terrain");
        void SetupTerrainMat(Material m, float isLakeBed)
        {
            m.SetColor("_BaseColor", new Color(0.78f, 0.29f, 0.16f));
            m.SetColor("_DeepSandColor", new Color(0.58f, 0.19f, 0.10f));
            m.SetColor("_LakeBedColor", new Color(0.36f, 0.22f, 0.15f));
            m.SetColor("_MossColor", new Color(0.30f, 0.36f, 0.19f));
            m.SetColor("_LitterColor", new Color(0.34f, 0.24f, 0.16f));
            m.SetFloat("_IsLakeBed", isLakeBed);
            m.SetFloat("_LakeWaterY", sceneData != null ? sceneData.waterLevelY : -1.65f);
            m.SetTexture("_SandNormalTex", T("desert_sand_normal.png"));
            m.SetTexture("_SandRoughAoTex", T("desert_sand_rough_ao.png"));
            m.SetTexture("_SandPatinaTex", T("desert_sand_patina.png"));
            m.SetTexture("_SandMicroNormalTex", T("sand_micro_normal.png"));
            m.SetTexture("_SandMicroHrTex", T("sand_micro_height_rough.png"));
            m.SetTexture("_WaterStainNormalTex", T("water_stain_normal.png"));
            m.SetTexture("_WaterStainMaskRoughTex", T("water_stain_mask_rough.png"));
            m.SetTexture("_OasisBiomeMap", G("oasis_biome_map.png"));
            m.SetVector("_OasisBiomeRect", biomeRect);
        }
        dict["Mat_DesertSand"] = CreateOrUpdateMat("Mat_DesertSand", terrainSh, m => SetupTerrainMat(m, 0f));
        dict["Mat_DesertSandAlt"] = dict["Mat_DesertSand"];
        dict["Mat_LakeBed"] = CreateOrUpdateMat("Mat_LakeBed", terrainSh, m => SetupTerrainMat(m, 1f));

        var rockSh = Shader.Find("Stage8F/Rock");
        void SetupRockMat(Material m, Color baseC, Color capC, Color crevC, float isPebble)
        {
            m.enableInstancing = true;
            m.SetColor("_BaseColor", baseC);
            m.SetColor("_CapColor", capC);
            m.SetColor("_CreviceColor", crevC);
            m.SetFloat("_IsPebble", isPebble);
            m.SetTexture("_SandstoneNormalTex", T("navajo_sandstone_normal.png"));
            m.SetTexture("_SandstoneRoughAoTex", T("navajo_sandstone_rough_ao.png"));
            m.SetTexture("_SandstonePatinaTex", T("navajo_sandstone_patina.png"));
            m.SetTexture("_SandstoneMicroNormalTex", T("sandstone_micro_normal.png"));
            m.SetTexture("_SandstoneMicroHrTex", T("sandstone_micro_height_rough.png"));
            m.SetTexture("_WaterStainNormalTex", T("water_stain_normal.png"));
            m.SetTexture("_WaterStainMaskRoughTex", T("water_stain_mask_rough.png"));
        }
        // Exact Godot v13r1301 sandstone palette
        dict["Mat_Rock_SandstoneMain"] = CreateOrUpdateMat("Mat_Rock_SandstoneMain", rockSh, m => SetupRockMat(m, new Color(0.62f, 0.28f, 0.15f), new Color(0.54f, 0.23f, 0.13f), new Color(0.32f, 0.12f, 0.07f), 0f));
        dict["Mat_Rock_SandstoneDeep"] = CreateOrUpdateMat("Mat_Rock_SandstoneDeep", rockSh, m => SetupRockMat(m, new Color(0.62f, 0.28f, 0.15f), new Color(0.54f, 0.23f, 0.13f), new Color(0.32f, 0.12f, 0.07f), 0f));
        dict["Mat_Rock_CapLight"] = CreateOrUpdateMat("Mat_Rock_CapLight", rockSh, m => SetupRockMat(m, new Color(0.62f, 0.28f, 0.15f), new Color(0.54f, 0.23f, 0.13f), new Color(0.32f, 0.12f, 0.07f), 0f));
        talusMat = CreateOrUpdateMat("Mat_TalusPebble", rockSh, m => SetupRockMat(m, new Color(0.56f, 0.25f, 0.14f), new Color(0.66f, 0.32f, 0.18f), new Color(0.38f, 0.16f, 0.09f), 1f));
        pebbleMat = CreateOrUpdateMat("Mat_MicroPebble", rockSh, m => SetupRockMat(m, new Color(0.60f, 0.29f, 0.16f), new Color(0.70f, 0.36f, 0.20f), new Color(0.42f, 0.18f, 0.10f), 1f));

        var roadSh = Shader.Find("Stage8F/Road");
        void SetupRoadMat(Material m, float isCurb)
        {
            m.SetColor("_BaseColor", new Color(0.46f, 0.44f, 0.42f));
            m.SetColor("_CurbColor", new Color(0.52f, 0.50f, 0.47f));
            m.SetColor("_DriftSandColor", new Color(0.64f, 0.135f, 0.042f).gamma);
            m.SetFloat("_IsCurb", isCurb);
            m.SetTexture("_RoadSoilMask", G("road_soil_mask.png"));
            m.SetVector("_RoadSoilRect", roadRect);
            m.SetTexture("_SandNormalTex", T("desert_sand_normal.png"));
            m.SetTexture("_SandRoughAoTex", T("desert_sand_rough_ao.png"));
            m.SetTexture("_SandPatinaTex", T("desert_sand_patina.png"));
            m.SetTexture("_SandMicroNormalTex", T("sand_micro_normal.png"));
            m.SetTexture("_SandMicroHrTex", T("sand_micro_height_rough.png"));
        }
        dict["Mat_RoadTrack"] = CreateOrUpdateMat("Mat_RoadTrack", roadSh, m => SetupRoadMat(m, 0f));
        dict["Mat_RoadCurb"] = CreateOrUpdateMat("Mat_RoadCurb", roadSh, m => SetupRoadMat(m, 1f));

        waterMat = CreateOrUpdateMat("Mat_LakeWater", Shader.Find("Stage8F/Water"), m =>
        {
            m.SetColor("_ShallowAbsorption", new Color(0.14f, 0.64f, 0.66f));
            m.SetColor("_DeepAbsorption", new Color(0.03f, 0.24f, 0.33f));
            m.SetFloat("_AbsorptionDist", 2.1f);
            m.SetFloat("_ReflBoost", 1.0f);
            m.SetFloat("_WaveScale", 1.0f);
        });
        dict["Mat_LakeWater"] = waterMat;
        puddleMat = CreateOrUpdateMat("Mat_Puddle", Shader.Find("Stage8F/Puddle"), m =>
        {
            m.SetColor("_Tint", new Color(0.14f, 0.16f, 0.15f));
        });

        var folSh = Shader.Find("Stage8F/Foliage");
        void SetupFol(Material m, Color col, Color sss, float isBark, float isGrass)
        {
            m.enableInstancing = true;
            m.SetColor("_BaseColor", col);
            m.SetColor("_SubsurfaceColor", sss);
            m.SetFloat("_IsBark", isBark);
            m.SetFloat("_IsGrass", isGrass);
            m.SetTexture("_FoliageAlbedoAoTex", T("foliage_cluster_albedo_ao.png"));
            m.SetTexture("_FoliageNormalTex", T("foliage_cluster_normal.png"));
            m.SetTexture("_BarkNormalTex", T("bark_normal.png"));
            m.SetTexture("_BarkRoughAoTex", T("bark_rough_ao.png"));
        }
        dict["Mat_Wood_Bark"] = CreateOrUpdateMat("Mat_Wood_Bark", folSh, m => SetupFol(m, new Color(0.28f, 0.19f, 0.13f), Color.black, 1f, 0f));
        dict["Mat_Wood_DryBark"] = CreateOrUpdateMat("Mat_Wood_DryBark", folSh, m => SetupFol(m, new Color(0.36f, 0.26f, 0.18f), Color.black, 1f, 0f));
        dict["Mat_Foliage_Bright"] = CreateOrUpdateMat("Mat_Foliage_Bright", folSh, m => SetupFol(m, new Color(0.39f, 0.44f, 0.18f), new Color(0.56f, 0.68f, 0.24f), 0f, 0f));
        dict["Mat_Foliage_Mid"] = CreateOrUpdateMat("Mat_Foliage_Mid", folSh, m => SetupFol(m, new Color(0.28f, 0.35f, 0.14f), new Color(0.45f, 0.58f, 0.20f), 0f, 0f));
        dict["Mat_Foliage_Deep"] = CreateOrUpdateMat("Mat_Foliage_Deep", folSh, m => SetupFol(m, new Color(0.18f, 0.24f, 0.10f), new Color(0.36f, 0.52f, 0.18f), 0f, 0f));
        dict["Mat_Foliage_BushBright"] = CreateOrUpdateMat("Mat_Foliage_BushBright", folSh, m => SetupFol(m, new Color(0.35f, 0.41f, 0.17f), new Color(0.52f, 0.62f, 0.23f), 0f, 0f));
        dict["Mat_Foliage_BushMid"] = CreateOrUpdateMat("Mat_Foliage_BushMid", folSh, m => SetupFol(m, new Color(0.25f, 0.33f, 0.12f), new Color(0.44f, 0.56f, 0.21f), 0f, 0f));
        dict["Mat_Foliage_DryScrub"] = CreateOrUpdateMat("Mat_Foliage_DryScrub", folSh, m => SetupFol(m, new Color(0.36f, 0.35f, 0.19f), new Color(0.56f, 0.54f, 0.26f), 0f, 0f));
        dict["Mat_Foliage_AcaciaSage"] = CreateOrUpdateMat("Mat_Foliage_AcaciaSage", folSh, m => SetupFol(m, new Color(0.37f, 0.41f, 0.19f), new Color(0.52f, 0.60f, 0.30f), 0f, 0f));
        dict["Mat_Foliage_AridPine"] = CreateOrUpdateMat("Mat_Foliage_AridPine", folSh, m => SetupFol(m, new Color(0.17f, 0.25f, 0.13f), new Color(0.36f, 0.50f, 0.24f), 0f, 0f));
        grassMat = CreateOrUpdateMat("Mat_GrassTuft", folSh, m => SetupFol(m, new Color(0.33f, 0.39f, 0.17f), new Color(0.52f, 0.64f, 0.23f), 0f, 1f));

        var tankSh = Shader.Find("Stage8F/Tank");
        void SetupTankMat(Material m, Color col, float met, float rgh, float hl)
        {
            m.enableInstancing = true;
            m.SetColor("_BaseColor", col);
            m.SetFloat("_Metallic", met);
            m.SetFloat("_Roughness", rgh);
            m.SetFloat("_IsHeadlight", hl);
            m.SetFloat("_EmissiveStrength", 1.1f);
            m.SetTexture("_SandPatinaTex", T("desert_sand_patina.png"));
        }
        dict["Mat_Tank_ArmorOlive"] = CreateOrUpdateMat("Mat_Tank_ArmorOlive", tankSh, m => SetupTankMat(m, new Color(0.14f, 0.19f, 0.10f), 0.10f, 0.66f, 0f));
        dict["Mat_Tank_DarkMetal"] = CreateOrUpdateMat("Mat_Tank_DarkMetal", tankSh, m => SetupTankMat(m, new Color(0.16f, 0.17f, 0.16f), 0.88f, 0.38f, 0f));
        dict["Mat_Tank_Tracks"] = CreateOrUpdateMat("Mat_Tank_Tracks", tankSh, m => SetupTankMat(m, new Color(0.10f, 0.10f, 0.11f), 0.25f, 0.82f, 0f));
        tankHeadMat = CreateOrUpdateMat("Mat_Tank_Headlight", tankSh, m => SetupTankMat(m, new Color(0.95f, 0.90f, 0.75f), 0.1f, 0.12f, 1f));
        dict["Mat_Tank_Headlight"] = tankHeadMat;
        stressTankMats = new[] { dict["Mat_Tank_ArmorOlive"], dict["Mat_Tank_DarkMetal"], tankHeadMat, dict["Mat_Tank_Tracks"] };

        var ldSh = Shader.Find("Stage8F/LookDev");
        void SetupLd(Material m, Color col, float met, float rgh, Color emC, float emE, float neutral, float receiveDust)
        {
            m.SetColor("_BaseColor", col);
            m.SetFloat("_Metallic", met);
            m.SetFloat("_Roughness", rgh);
            m.SetColor("_EmissionColor", emC);
            m.SetFloat("_EmissionEnergy", emE);
            m.SetFloat("_IsNeutralCal", neutral);
            m.SetFloat("_ReceiveGroundDust", receiveDust);
        }
        // Physically linear LookDev targets converted via .gamma for Unity Linear Color Space (Godot v13r1301 parity)
        dict["Mat_LookDev_Chrome"] = CreateOrUpdateMat("Mat_LookDev_Chrome", ldSh, m => SetupLd(m, new Color(0.92f, 0.92f, 0.92f).gamma, 1.0f, 0.02f, Color.black, 0f, 0f, 0f));
        dict["Mat_LookDev_DarkGloss"] = CreateOrUpdateMat("Mat_LookDev_DarkGloss", ldSh, m => SetupLd(m, new Color(0.025f, 0.025f, 0.03f).gamma, 0.0f, 0.04f, Color.black, 0f, 0f, 0f));
        lookdevEmMat = CreateOrUpdateMat("Mat_LookDev_Emissive", ldSh, m =>
        {
            SetupLd(m, new Color(1.0f, 0.896f, 0.665f), 0.0f, 0.30f, new Color(1.0f, 0.72f, 0.30f) * 4.5f, 1.0f, 0f, 0f);
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeIndirectEmission;
        });
        dict["Mat_LookDev_Emissive"] = lookdevEmMat;
        dict["Mat_LookDev_Metal_R15"] = CreateOrUpdateMat("Mat_LookDev_Metal_R15", ldSh, m => SetupLd(m, new Color(0.78f, 0.76f, 0.72f).gamma, 1.0f, 0.15f, Color.black, 0f, 0f, 0f));
        dict["Mat_LookDev_Metal_R40"] = CreateOrUpdateMat("Mat_LookDev_Metal_R40", ldSh, m => SetupLd(m, new Color(0.78f, 0.76f, 0.72f).gamma, 1.0f, 0.40f, Color.black, 0f, 0f, 0f));
        dict["Mat_LookDev_Metal_R70"] = CreateOrUpdateMat("Mat_LookDev_Metal_R70", ldSh, m => SetupLd(m, new Color(0.78f, 0.76f, 0.72f).gamma, 1.0f, 0.70f, Color.black, 0f, 0f, 0f));
        dict["Mat_LookDev_MidGrey18"] = CreateOrUpdateMat("Mat_LookDev_MidGrey18", ldSh, m => SetupLd(m, new Color(0.18f, 0.18f, 0.18f).gamma, 0.0f, 0.85f, Color.black, 0f, 1f, 0f));
        dict["Mat_Rig_Frame"] = CreateOrUpdateMat("Mat_Rig_Frame", ldSh, m => SetupLd(m, new Color(0.06f, 0.06f, 0.065f).gamma, 0.0f, 0.88f, Color.black, 0f, 0f, 1f));
        dict["Mat_LookDev_Glass"] = CreateOrUpdateMat("Mat_LookDev_Glass", Shader.Find("Stage8F/LookDevGlass"), m =>
        {
            m.SetColor("_Tint", new Color(0.88f, 0.96f, 0.96f));
            m.SetFloat("_IOR", 1.52f);
            m.SetFloat("_IsCanopyGlass", 0f);
        });

        string srGlb = Path.GetFullPath("Assets/Resources/SR71_Blackbird.glb");
        if (sceneData != null && File.Exists(srGlb))
        {
            var srData = Stage8FGlbData.Load(srGlb);
            Matrix4x4 NodeWorldM(int ni)
            {
                var n = srData.nodes[ni];
                var m = Matrix4x4.TRS(n.localPosition, n.localRotation, n.localScale);
                if (n.parentIndex >= 0 && n.parentIndex < srData.nodes.Count)
                    m = NodeWorldM(n.parentIndex) * m;
                return m;
            }
            var matInfo = new Dictionary<string, Stage8FGlbData.MaterialData>(StringComparer.Ordinal);
            foreach (var md in srData.materials)
                if (!string.IsNullOrEmpty(md.name) && !matInfo.ContainsKey(md.name))
                    matInfo[md.name] = md;

            var transBounds = new List<Bounds>();
            var opaqueVertBounds = new Dictionary<string, (Bounds b, bool insideAny)>(StringComparer.Ordinal);
            for (int ni = 0; ni < srData.nodes.Count; ni++)
            {
                var n = srData.nodes[ni];
                if (n.meshIndex < 0 || n.meshIndex >= srData.meshes.Count) continue;
                var nm = NodeWorldM(ni);
                foreach (var p in srData.meshes[n.meshIndex].primitives)
                {
                    if (p.positions == null || p.positions.Length == 0) continue;
                    string mn = string.IsNullOrEmpty(p.materialName) ? "" : p.materialName;
                    if (matInfo.TryGetValue(mn, out var md) && md.isTransparent)
                    {
                        var tb = new Bounds(nm.MultiplyPoint3x4(p.positions[0]), Vector3.zero);
                        for (int vi = 1; vi < p.positions.Length; vi++)
                            tb.Encapsulate(nm.MultiplyPoint3x4(p.positions[vi]));
                        tb.Expand(0.05f);
                        transBounds.Add(tb);
                    }
                }
            }

            var enclosed = new HashSet<string>(StringComparer.Ordinal);
            if (transBounds.Count > 0)
            {
                var matAllInside = new Dictionary<string, bool>(StringComparer.Ordinal);
                for (int ni = 0; ni < srData.nodes.Count; ni++)
                {
                    var n = srData.nodes[ni];
                    if (n.meshIndex < 0 || n.meshIndex >= srData.meshes.Count) continue;
                    var nm = NodeWorldM(ni);
                    foreach (var p in srData.meshes[n.meshIndex].primitives)
                    {
                        if (p.positions == null || p.positions.Length == 0) continue;
                        string mn = string.IsNullOrEmpty(p.materialName) ? "" : p.materialName;
                        if (matInfo.TryGetValue(mn, out var md) && md.isTransparent) continue;
                        bool allIn = !matAllInside.TryGetValue(mn, out bool prev) || prev;
                        if (allIn)
                        {
                            for (int vi = 0; vi < p.positions.Length; vi++)
                            {
                                Vector3 wp = nm.MultiplyPoint3x4(p.positions[vi]);
                                bool inOne = false;
                                for (int bi = 0; bi < transBounds.Count; bi++)
                                    if (transBounds[bi].Contains(wp)) { inOne = true; break; }
                                if (!inOne) { allIn = false; break; }
                            }
                        }
                        matAllInside[mn] = allIn;
                    }
                }
                foreach (var kv in matAllInside)
                    if (kv.Value) enclosed.Add(kv.Key);
            }

            var srSh = Shader.Find("Stage8F/SR71");
            var glassSh = Shader.Find("Stage8F/LookDevGlass");
            var bindings = new List<Stage8FSceneData.MaterialBinding>();
            foreach (var md in srData.materials)
            {
                if (string.IsNullOrEmpty(md.name)) continue;
                Material mat;
                if (md.isTransparent)
                {
                    mat = CreateOrUpdateMat(md.name, glassSh, m =>
                    {
                        m.SetColor("_Tint", new Color(md.baseColorLinear.r, md.baseColorLinear.g, md.baseColorLinear.b, 1f).gamma);
                        m.SetFloat("_IOR", 1.52f);
                        m.SetFloat("_IsCanopyGlass", 1f);
                    });
                }
                else
                {
                    bool isEnclosed = enclosed.Contains(md.name);
                    mat = CreateOrUpdateMat(md.name, srSh, m =>
                    {
                        m.SetColor("_BaseColor", md.baseColorLinear.gamma);
                        m.SetFloat("_Metallic", md.metallic);
                        m.SetFloat("_Roughness", Mathf.Clamp(md.roughness, 0.02f, 1.0f));
                        bool hasEm = md.emissiveLinear.maxColorComponent > 0.01f;
                        m.SetColor("_EmissionColor", hasEm ? md.emissiveLinear : Color.black);
                        m.SetFloat("_EmissionEnergy", hasEm ? 1.0f : 0f);
                        m.SetFloat("_WetEnabled", isEnclosed ? 0f : 1f);
                        m.SetFloat("_BeadScale", 1.85f);
                        if (hasEm) m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeIndirectEmission;
                    });
                }
                bindings.Add(new Stage8FSceneData.MaterialBinding { name = md.name, material = mat });
                dict[md.name] = mat;
            }
            sceneData.sr71MaterialBindings = bindings.ToArray();
        }

        rainStreakMat = CreateOrUpdateMat("Mat_RainStreak", Shader.Find("Stage8F/RainStreak"), m => m.SetColor("_Tint", new Color(0.80f, 0.86f, 0.94f, 0.42f)));
        rainCurtainMat = CreateOrUpdateMat("Mat_RainCurtain", Shader.Find("Stage8F/RainCurtain"), m =>
        {
            m.SetTexture("_MainTex", T("rain_curtain_streaks.png"));
            m.SetColor("_Tint", new Color(0.68f, 0.75f, 0.84f, 0.32f));
        });
        rainMistMat = CreateOrUpdateMat("Mat_RainMist", Shader.Find("Stage8F/RainMist"), m => m.SetColor("_Tint", new Color(0.72f, 0.78f, 0.84f, 0.27f)));

        return dict;
    }

    static Material CreateOrUpdateMat(string name, Shader shader, Action<Material> configure)
    {
        if (shader == null) throw new Exception($"Shader missing when creating material {name}");
        string path = $"{Stage8FGeometryTools.GenDir}/Materials/{name}.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (!mat)
        {
            mat = new Material(shader) { name = name };
            configure(mat);
            AssetDatabase.CreateAsset(mat, path);
        }
        else
        {
            mat.shader = shader;
            configure(mat);
            EditorUtility.SetDirty(mat);
        }
        return mat;
    }
}
