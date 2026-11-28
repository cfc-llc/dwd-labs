using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Modular 5-socket vehicle/rider IK & back-slung weapon solver.
/// Any humanoid soldier rig and any vehicle exposing Seat / GripL / GripR / PegL / PegR
/// child transforms works without per-soldier baked ride clips.
/// </summary>
public static class Stage9AProceduralRider
{
    public sealed class VehicleRideSockets
    {
        public Transform VehicleRoot;
        public Transform Seat;
        public Transform GripL;
        public Transform GripR;
        public Transform PegL;
        public Transform PegR;
    }

    public sealed class SoldierRigBindings
    {
        public Transform SkelRoot;
        public Transform Pelvis;
        public Transform Spine;
        public Transform Chest;
        public Transform Head;
        public Transform UpperArmL;
        public Transform ForearmL;
        public Transform UpperArmR;
        public Transform ForearmR;
        public Transform WeaponR;
        public Transform ThighL;
        public Transform ShinL;
        public Transform ThighR;
        public Transform ShinR;

        public Vector3 BindCharRight;
        public Vector3 BindCharUp;
        public Vector3 BindCharFwd;

        public Vector3 PelvisBindLocalPos;
        public Quaternion PelvisBindLocalRot;
        public Quaternion SpineBindLocalRot;
        public Quaternion ChestBindLocalRot;
        public Quaternion HeadBindLocalRot;
        public Vector3 WeaponBindLocalPos;
        public Quaternion WeaponBindLocalRot;
        public Quaternion WpnLocalBasisRot = Quaternion.identity;

        public Vector3 WpnFlatLocal;
        public Vector3 WpnScopeUpLocal;
        public Vector3 WpnBarrelLocal;

        public Vector3 UpperArmLAxisLocal, ForearmLAxisLocal;
        public Vector3 UpperArmRAxisLocal, ForearmRAxisLocal;
        public Vector3 ThighLAxisLocal, ShinLAxisLocal;
        public Vector3 ThighRAxisLocal, ShinRAxisLocal;

        public float ArmLen1 = 0.29f, ArmLen2 = 0.285f;
        public float LegLen1 = 0.40f, LegLen2 = 0.42f;
        public bool Valid;
    }

    public static SoldierRigBindings BindSoldierRig(GameObject lodRoot)
    {
        var b = new SoldierRigBindings();
        if (lodRoot == null) return b;

        var byName = new Dictionary<string, Transform>();
        foreach (var tr in lodRoot.GetComponentsInChildren<Transform>(true))
        {
            if (!byName.ContainsKey(tr.name))
                byName[tr.name] = tr;
        }

        b.Pelvis = FindBone(byName, "Pelvis");
        b.Spine = FindBone(byName, "Spine");
        b.Chest = FindBone(byName, "Chest");
        b.Head = FindBone(byName, "Head");
        b.UpperArmL = FindBone(byName, "UpperArm_L");
        b.ForearmL = FindBone(byName, "Forearm_L");
        b.UpperArmR = FindBone(byName, "UpperArm_R");
        b.ForearmR = FindBone(byName, "Forearm_R");
        b.WeaponR = FindBone(byName, "Weapon_R");
        b.ThighL = FindBone(byName, "Thigh_L");
        b.ShinL = FindBone(byName, "Shin_L");
        b.ThighR = FindBone(byName, "Thigh_R");
        b.ShinR = FindBone(byName, "Shin_R");
        b.SkelRoot = lodRoot.transform;

        if (b.Pelvis == null || b.Chest == null || b.UpperArmL == null || b.ForearmL == null ||
            b.UpperArmR == null || b.ForearmR == null || b.ThighL == null || b.ShinL == null ||
            b.ThighR == null || b.ShinR == null)
        {
            return b;
        }

        var smr = lodRoot.GetComponentInChildren<SkinnedMeshRenderer>(true);
        var bindMatByBone = new Dictionary<Transform, Matrix4x4>();
        if (smr != null && smr.sharedMesh != null)
        {
            var smrBones = smr.bones;
            var bindPoses = smr.sharedMesh.bindposes;
            Matrix4x4 smrL2W = smr.transform.localToWorldMatrix;
            int n = Mathf.Min(smrBones.Length, bindPoses.Length);
            for (int i = 0; i < n; i++)
            {
                if (smrBones[i] != null && !bindMatByBone.ContainsKey(smrBones[i]))
                    bindMatByBone[smrBones[i]] = smrL2W * bindPoses[i].inverse;
            }
        }

        Vector3 BindPos(Transform t) => bindMatByBone.TryGetValue(t, out var m) ? (Vector3)m.GetColumn(3) : t.position;
        Vector3 BindInvDir(Transform t, Vector3 worldDir) =>
            (bindMatByBone.TryGetValue(t, out var m) ? m.inverse.MultiplyVector(worldDir) : t.InverseTransformDirection(worldDir)).normalized;
        Quaternion BindWorldRot(Transform t)
        {
            if (bindMatByBone.TryGetValue(t, out var m))
            {
                Vector3 fwd = ((Vector3)m.GetColumn(2)).normalized;
                Vector3 up = ((Vector3)m.GetColumn(1)).normalized;
                if (fwd.sqrMagnitude > 1e-6f && up.sqrMagnitude > 1e-6f)
                    return Quaternion.LookRotation(fwd, up);
            }
            return t.rotation;
        }
        Quaternion BindLocalRot(Transform t) =>
            t.parent != null ? Quaternion.Inverse(BindWorldRot(t.parent)) * BindWorldRot(t) : t.localRotation;

        Vector3 pPos = BindPos(b.Pelvis);
        Vector3 cPos = BindPos(b.Chest);
        Vector3 hPos = b.Head != null ? BindPos(b.Head) : cPos;
        Vector3 tLPos = BindPos(b.ThighL);
        Vector3 sLPos = BindPos(b.ShinL);
        Vector3 tRPos = BindPos(b.ThighR);
        Vector3 sRPos = BindPos(b.ShinR);
        Vector3 uLPos = BindPos(b.UpperArmL);
        Vector3 fLPos = BindPos(b.ForearmL);
        Vector3 uRPos = BindPos(b.UpperArmR);
        Vector3 fRPos = BindPos(b.ForearmR);

        Vector3 charRight = tRPos - tLPos;
        charRight = charRight.sqrMagnitude > 1e-6f ? charRight.normalized : Vector3.right;
        Vector3 charUp = hPos - pPos;
        charUp = charUp.sqrMagnitude > 1e-6f ? charUp.normalized : Vector3.up;
        Vector3 charFwd = Vector3.Cross(charRight, charUp).normalized;
        charRight = Vector3.Cross(charUp, charFwd).normalized;

        b.BindCharRight = b.SkelRoot.InverseTransformDirection(charRight).normalized;
        b.BindCharUp = b.SkelRoot.InverseTransformDirection(charUp).normalized;
        b.BindCharFwd = b.SkelRoot.InverseTransformDirection(charFwd).normalized;

        b.PelvisBindLocalPos = b.Pelvis.localPosition;
        b.PelvisBindLocalRot = BindLocalRot(b.Pelvis);
        if (b.Spine != null) b.SpineBindLocalRot = BindLocalRot(b.Spine);
        b.ChestBindLocalRot = BindLocalRot(b.Chest);
        if (b.Head != null) b.HeadBindLocalRot = BindLocalRot(b.Head);
        if (b.WeaponR != null)
        {
            b.WeaponBindLocalPos = b.WeaponR.localPosition;
            b.WeaponBindLocalRot = b.WeaponR.localRotation;
            b.WpnFlatLocal = BindInvDir(b.WeaponR, charRight);
            b.WpnScopeUpLocal = BindInvDir(b.WeaponR, charUp);
            b.WpnBarrelLocal = BindInvDir(b.WeaponR, charFwd);
            b.WpnLocalBasisRot = Quaternion.LookRotation(b.WpnBarrelLocal, b.WpnScopeUpLocal);
        }

        b.ArmLen1 = Mathf.Max(0.18f, Vector3.Distance(uLPos, fLPos));
        b.ArmLen2 = b.ArmLen1 * 0.99f;
        b.LegLen1 = Mathf.Max(0.24f, Vector3.Distance(tLPos, sLPos));
        b.LegLen2 = b.LegLen1 * 1.05f;

        b.UpperArmLAxisLocal = BindInvDir(b.UpperArmL, fLPos - uLPos);
        b.ForearmLAxisLocal = BindInvDir(b.ForearmL, -charUp);
        b.UpperArmRAxisLocal = BindInvDir(b.UpperArmR, fRPos - uRPos);
        b.ForearmRAxisLocal = BindInvDir(b.ForearmR, -charUp);
        b.ThighLAxisLocal = BindInvDir(b.ThighL, sLPos - tLPos);
        b.ShinLAxisLocal = BindInvDir(b.ShinL, -charUp);
        b.ThighRAxisLocal = BindInvDir(b.ThighR, sRPos - tRPos);
        b.ShinRAxisLocal = BindInvDir(b.ShinR, -charUp);

        b.Valid = true;
        return b;
    }

    static Transform FindBone(Dictionary<string, Transform> map, string exact)
    {
        if (map.TryGetValue(exact, out var t)) return t;
        foreach (var kv in map)
            if (kv.Key.EndsWith(exact)) return kv.Value;
        return null;
    }

    public static void RestoreAfterDismount(SoldierRigBindings b)
    {
        if (b == null || !b.Valid) return;
        b.Pelvis.localPosition = b.PelvisBindLocalPos;
        b.Pelvis.localRotation = b.PelvisBindLocalRot;
        if (b.WeaponR != null)
        {
            b.WeaponR.localPosition = b.WeaponBindLocalPos;
            b.WeaponR.localRotation = b.WeaponBindLocalRot;
        }
    }

    public static void ApplyRidePose(
        SoldierRigBindings b,
        VehicleRideSockets sockets,
        Vector3 bikeFwd,
        Vector3 bikeRight,
        Vector3 bikeUp,
        float soldierScale,
        float wheelDist,
        bool isGhillie)
    {
        if (b == null || !b.Valid || sockets == null || sockets.Seat == null) return;

        float bob = Mathf.Sin(wheelDist * 3.6f) * 0.014f * soldierScale;
        Vector3 seatWorld = sockets.Seat.position + bikeUp * (0.04f * soldierScale + bob) + bikeFwd * (0.03f * soldierScale);
        b.Pelvis.localRotation = b.PelvisBindLocalRot;
        if (b.Spine != null) b.Spine.localRotation = b.SpineBindLocalRot;
        b.Chest.localRotation = b.ChestBindLocalRot;
        if (b.Head != null) b.Head.localRotation = b.HeadBindLocalRot;
        b.Pelvis.position = seatWorld;

        // Torso forward motocross lean around bikeRight (~26 deg total), head pitches back to look straight ahead
        Quaternion leanPelvis = Quaternion.AngleAxis(9f, bikeRight);
        Quaternion leanSpine = Quaternion.AngleAxis(9f, bikeRight);
        Quaternion leanChest = Quaternion.AngleAxis(8f, bikeRight);
        Quaternion counterHead = Quaternion.AngleAxis(-23f, bikeRight);

        b.Pelvis.rotation = leanPelvis * b.Pelvis.rotation;
        if (b.Spine != null) b.Spine.rotation = leanSpine * b.Spine.rotation;
        if (b.Chest != null) b.Chest.rotation = leanChest * b.Chest.rotation;
        if (b.Head != null) b.Head.rotation = counterHead * b.Head.rotation;

        float lArm1 = b.ArmLen1 * soldierScale;
        float lArm2 = b.ArmLen2 * soldierScale;
        float lLeg1 = b.LegLen1 * soldierScale;
        float lLeg2 = b.LegLen2 * soldierScale;

        // 2-bone IK arms -> GripL / GripR
        if (sockets.GripL != null)
            SolveTwoBoneChain(b.UpperArmL, b.ForearmL, b.UpperArmLAxisLocal, b.ForearmLAxisLocal,
                sockets.GripL.position, (-bikeRight * 0.60f - bikeFwd * 0.35f - bikeUp * 0.60f).normalized, lArm1, lArm2);
        if (sockets.GripR != null)
            SolveTwoBoneChain(b.UpperArmR, b.ForearmR, b.UpperArmRAxisLocal, b.ForearmRAxisLocal,
                sockets.GripR.position, (bikeRight * 0.60f - bikeFwd * 0.35f - bikeUp * 0.60f).normalized, lArm1, lArm2);

        // 2-bone IK legs -> boots resting cleanly ON TOP of PegL / PegR (+0.11m ankle height above sole)
        Vector3 ankleLift = bikeUp * (0.115f * soldierScale);
        if (sockets.PegL != null)
            SolveTwoBoneChain(b.ThighL, b.ShinL, b.ThighLAxisLocal, b.ShinLAxisLocal,
                sockets.PegL.position + ankleLift, (bikeFwd * 0.86f - bikeRight * 0.42f).normalized, lLeg1, lLeg2);
        if (sockets.PegR != null)
            SolveTwoBoneChain(b.ThighR, b.ShinR, b.ThighRAxisLocal, b.ShinRAxisLocal,
                sockets.PegR.position + ankleLift, (bikeFwd * 0.86f + bikeRight * 0.42f).normalized, lLeg1, lLeg2);

        // Weapon slung diagonally across back with its FLAT SIDE flush against chest back!
        if (b.WeaponR != null)
        {
            Vector3 chestFwd = (leanChest * (leanSpine * (leanPelvis * bikeFwd))).normalized;
            Vector3 chestUp = (leanChest * (leanSpine * (leanPelvis * bikeUp))).normalized;
            Vector3 chestRight = bikeRight;
            Vector3 chestBack = -chestFwd;

            Vector3 barrelWorld = (chestRight * 0.45f + chestUp * 0.89f).normalized;
            Vector3 scopeWorld = Vector3.Cross(barrelWorld, chestBack).normalized;

            float backOffset = (isGhillie ? 0.275f : 0.250f) * soldierScale;
            b.WeaponR.position = b.Chest.position
                + chestBack * backOffset
                + chestUp * (0.07f * soldierScale)
                - barrelWorld * (0.12f * soldierScale);
            b.WeaponR.rotation = Quaternion.LookRotation(barrelWorld, scopeWorld) * Quaternion.Inverse(b.WpnLocalBasisRot);
        }
    }

    static void SolveTwoBoneChain(
        Transform upper, Transform lower,
        Vector3 upperAxisLocal, Vector3 lowerAxisLocal,
        Vector3 targetWorld, Vector3 poleDirWorld,
        float len1, float len2)
    {
        Vector3 root = upper.position;
        Vector3 toTarget = targetWorld - root;
        float dRaw = toTarget.magnitude;
        float d = Mathf.Clamp(dRaw, 0.06f, Mathf.Max(0.08f, len1 + len2 - 0.005f));
        Vector3 dir = dRaw > 1e-5f ? (toTarget / dRaw) : Vector3.forward;

        Vector3 bend = poleDirWorld - dir * Vector3.Dot(poleDirWorld, dir);
        if (bend.sqrMagnitude < 1e-6f) bend = Vector3.up - dir * dir.y;
        bend.Normalize();

        float cosA = Mathf.Clamp((len1 * len1 + d * d - len2 * len2) / (2f * len1 * d), -1f, 1f);
        float sinA = Mathf.Sqrt(Mathf.Max(0f, 1f - cosA * cosA));
        Vector3 mid = root + dir * (len1 * cosA) + bend * (len1 * sinA);
        Vector3 end = root + dir * d;

        Vector3 upperDesired = (mid - root).normalized;
        Vector3 curUpperWorld = upper.TransformDirection(upperAxisLocal).normalized;
        upper.rotation = Quaternion.FromToRotation(curUpperWorld, upperDesired) * upper.rotation;

        Vector3 lowerDesired = (end - mid).normalized;
        Vector3 curLowerWorld = lower.TransformDirection(lowerAxisLocal).normalized;
        lower.rotation = Quaternion.FromToRotation(curLowerWorld, lowerDesired) * lower.rotation;
    }

    static Quaternion BuildBasisRotation(
        Vector3 l1, Vector3 l2, Vector3 l3,
        Vector3 w1, Vector3 w2, Vector3 w3)
    {
        Matrix4x4 mLocal = Matrix4x4.identity;
        mLocal.SetColumn(0, new Vector4(l1.x, l1.y, l1.z, 0f));
        mLocal.SetColumn(1, new Vector4(l2.x, l2.y, l2.z, 0f));
        mLocal.SetColumn(2, new Vector4(l3.x, l3.y, l3.z, 0f));

        Matrix4x4 mWorld = Matrix4x4.identity;
        mWorld.SetColumn(0, new Vector4(w1.x, w1.y, w1.z, 0f));
        mWorld.SetColumn(1, new Vector4(w2.x, w2.y, w2.z, 0f));
        mWorld.SetColumn(2, new Vector4(w3.x, w3.y, w3.z, 0f));

        return (mWorld * mLocal.transpose).rotation;
    }
}
