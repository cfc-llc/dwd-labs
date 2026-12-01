using System;

namespace Dwd.SimCore
{
    public enum ChassisModuleId : byte
    {
        LightFrame = 0,
        MediumHull = 1,
        HeavyTankHull = 2,
        UtilityTruckHull = 3,
        ReconDronePod = 4
    }

    public enum MobilityModuleId : byte
    {
        LightWheels = 0,
        HeavyWheels = 1,
        NarrowTracks = 2,
        WideTracks = 3,
        BipedalLegs = 4
    }

    public enum EngineModuleId : byte
    {
        CompactGas = 0,
        TurboDiesel = 1,
        HeavyTurbine = 2,
        CompactElectric = 3
    }

    public enum TurretWeaponModuleId : byte
    {
        None = 0,
        Rifle9mm = 1,
        ApdsCannon = 2,
        HeFragmentation = 3,
        Flamethrower = 4,
        AcidMortar = 5,
        HighEnergyLaser = 6,
        TacticalNuke = 7,
        LogisticsCrane = 8,
        HeavySiegeTurret = 9
    }

    public enum ArmorPresetId : byte
    {
        LightJeep = 0,
        CompositeIFV = 1,
        HeavyRHA = 2,
        CeramicMBT = 3,
        InfantryKevlar = 4,
        ReflectivePolymer = 5
    }

    public struct ChassisSpec
    {
        public ChassisModuleId Id;
        public string NameCn;
        public int BaseMassKg;
        public int LengthCm;
        public int WidthCm;
        public int HeightCm;
        public int BaseCoGHeightCm;
        public int WindAreaDm2;
        public int SurfaceAreaDm2;
        public int AmmoCap;
        public int FuelCapMilli;
        public int RepairPartsCap;
        public int CoolantCapMilli;
    }

    public struct MobilitySpec
    {
        public MobilityModuleId Id;
        public string NameCn;
        public int MassKg;
        public int GroundContactAreaCm2;
        public Fix32 MaxSpeedMps;
        public int TractionPermille;
        public int HalfTrackWidthCm;
        public int CoGHeightCm;
    }

    public struct EngineSpec
    {
        public EngineModuleId Id;
        public string NameCn;
        public int MassKg;
        public int MaxTorqueN;
        public int OverheatStartDeciC;
        public int CriticalTempDeciC;
        public int CoolingRateDeciCPerTick;
        public int FuelBurnPerTickMilli;
    }

    public struct WeaponSpec
    {
        public TurretWeaponModuleId Id;
        public string NameCn;
        public int MassKg;
        public int MountHeightOffsetCm;
        public int WindAreaAddDm2;
        public Fix32 RangeM;
        public int ReloadTicks;
        public int AmmoPerShot;
        public Fix32 ProjectileSpeedMps;
        public byte IsBeam;
        public byte IsLogisticsTool;

        // Objective Physical Stimuli emitted on impact/exposure
        public int PenetrationMm;
        public int KineticEnergyKj;
        public int FragmentEnergy;
        public int BlastOverpressureKpa;
        public Fix32 SplashRadiusM;
        public int HeatKj;
        public int SourceTempDeciC;
        public byte IsRadiativeLaser;
        public int IgniteFuelMilli;
        public int AcidPotency;
        public int AcidDepositMilli;
        public int RadiationDose;
    }

    public struct LayerTemplate
    {
        public MaterialId Material;
        public int ThicknessDeciMm;
    }

    public struct VehicleBlueprint
    {
        public ChassisModuleId Chassis;
        public MobilityModuleId Mobility;
        public EngineModuleId Engine;
        public TurretWeaponModuleId Weapon;
        public ArmorPresetId ArmorPreset;
        public LayerTemplate Armor0;
        public LayerTemplate Armor1;
        public LayerTemplate Armor2;

        public static VehicleBlueprint CreatePreset(
            ChassisModuleId chassis,
            MobilityModuleId mobility,
            EngineModuleId engine,
            TurretWeaponModuleId weapon,
            ArmorPresetId armorPreset)
        {
            var bp = new VehicleBlueprint
            {
                Chassis = chassis,
                Mobility = mobility,
                Engine = engine,
                Weapon = weapon,
                ArmorPreset = armorPreset
            };
            PhysicsModuleRegistry.ApplyArmorPreset(ref bp, armorPreset);
            return bp;
        }

        public VehicleBlueprint WithWeapon(TurretWeaponModuleId newWeapon)
        {
            VehicleBlueprint copy = this;
            copy.Weapon = newWeapon;
            return copy;
        }

        public VehicleBlueprint WithMobility(MobilityModuleId newMobility)
        {
            VehicleBlueprint copy = this;
            copy.Mobility = newMobility;
            return copy;
        }

        public VehicleBlueprint WithArmorPreset(ArmorPresetId newArmor)
        {
            VehicleBlueprint copy = this;
            copy.ArmorPreset = newArmor;
            PhysicsModuleRegistry.ApplyArmorPreset(ref copy, newArmor);
            return copy;
        }
    }

    /// <summary>
    /// Emergent mechanical profile computed dynamically from any modular combination.
    /// Zero unit-type special cases: changing turret/tracks/armor automatically recomputes all properties.
    /// </summary>
    public struct DerivedPhysicalProfile
    {
        public int TotalMassKg;
        public int GroundContactAreaCm2;
        public int GroundPressureKpa;
        public int CenterOfGravityCm;
        public int PlanformAreaDm2;
        public int TotalWindAreaDm2;
        public int HalfTrackWidthCm;
        public int TipStabilityRatioPermille;
    }

    public static class PhysicsModuleRegistry
    {
        public static ChassisSpec GetChassis(ChassisModuleId id)
        {
            switch (id)
            {
                case ChassisModuleId.LightFrame:
                    return new ChassisSpec
                    {
                        Id = id, NameCn = "轻型越野车架",
                        BaseMassKg = 1150, LengthCm = 420, WidthCm = 210, HeightCm = 155,
                        BaseCoGHeightCm = 88, WindAreaDm2 = 740, SurfaceAreaDm2 = 900,
                        AmmoCap = 120, FuelCapMilli = 80000, RepairPartsCap = 0, CoolantCapMilli = 0
                    };
                case ChassisModuleId.MediumHull:
                    return new ChassisSpec
                    {
                        Id = id, NameCn = "中型步战车体",
                        BaseMassKg = 6200, LengthCm = 620, WidthCm = 285, HeightCm = 205,
                        BaseCoGHeightCm = 115, WindAreaDm2 = 1350, SurfaceAreaDm2 = 1600,
                        AmmoCap = 160, FuelCapMilli = 220000, RepairPartsCap = 0, CoolantCapMilli = 0
                    };
                case ChassisModuleId.HeavyTankHull:
                    return new ChassisSpec
                    {
                        Id = id, NameCn = "重型主战车体",
                        BaseMassKg = 19500, LengthCm = 760, WidthCm = 360, HeightCm = 225,
                        BaseCoGHeightCm = 112, WindAreaDm2 = 1650, SurfaceAreaDm2 = 2200,
                        AmmoCap = 80, FuelCapMilli = 520000, RepairPartsCap = 0, CoolantCapMilli = 0
                    };
                case ChassisModuleId.UtilityTruckHull:
                    return new ChassisSpec
                    {
                        Id = id, NameCn = "重型抢修卡车底盘",
                        BaseMassKg = 7400, LengthCm = 720, WidthCm = 260, HeightCm = 250,
                        BaseCoGHeightCm = 125, WindAreaDm2 = 1550, SurfaceAreaDm2 = 1400,
                        AmmoCap = 300, FuelCapMilli = 450000, RepairPartsCap = 600, CoolantCapMilli = 18000
                    };
                default: // ReconDronePod
                    return new ChassisSpec
                    {
                        Id = id, NameCn = "轻型球形无人舱",
                        BaseMassKg = 420, LengthCm = 260, WidthCm = 240, HeightCm = 140,
                        BaseCoGHeightCm = 65, WindAreaDm2 = 420, SurfaceAreaDm2 = 1200,
                        AmmoCap = 60, FuelCapMilli = 40000, RepairPartsCap = 0, CoolantCapMilli = 0
                    };
            }
        }

        public static MobilitySpec GetMobility(MobilityModuleId id)
        {
            switch (id)
            {
                case MobilityModuleId.LightWheels:
                    return new MobilitySpec
                    {
                        Id = id, NameCn = "轻型窄胎轮组",
                        MassKg = 320, GroundContactAreaCm2 = 1800,
                        MaxSpeedMps = Fix32.FromInt(15), TractionPermille = 680,
                        HalfTrackWidthCm = 92, CoGHeightCm = 42
                    };
                case MobilityModuleId.HeavyWheels:
                    return new MobilitySpec
                    {
                        Id = id, NameCn = "宽胎重型八轮",
                        MassKg = 1150, GroundContactAreaCm2 = 15200,
                        MaxSpeedMps = Fix32.FromInt(13), TractionPermille = 850,
                        HalfTrackWidthCm = 122, CoGHeightCm = 55
                    };
                case MobilityModuleId.NarrowTracks:
                    return new MobilitySpec
                    {
                        Id = id, NameCn = "常规钢履带",
                        MassKg = 3200, GroundContactAreaCm2 = 42000,
                        MaxSpeedMps = Fix32.FromInt(10), TractionPermille = 960,
                        HalfTrackWidthCm = 152, CoGHeightCm = 55
                    };
                case MobilityModuleId.WideTracks:
                    return new MobilitySpec
                    {
                        Id = id, NameCn = "加宽沼泽履带",
                        MassKg = 4600, GroundContactAreaCm2 = 105000,
                        MaxSpeedMps = Fix32.FromInt(9), TractionPermille = 1080,
                        HalfTrackWidthCm = 178, CoGHeightCm = 58
                    };
                default: // BipedalLegs
                    return new MobilitySpec
                    {
                        Id = id, NameCn = "步行/外骨骼足",
                        MassKg = 60, GroundContactAreaCm2 = 850,
                        MaxSpeedMps = Fix32.FromInt(8), TractionPermille = 920,
                        HalfTrackWidthCm = 55, CoGHeightCm = 75
                    };
            }
        }

        public static EngineSpec GetEngine(EngineModuleId id)
        {
            switch (id)
            {
                case EngineModuleId.CompactGas:
                    return new EngineSpec
                    {
                        Id = id, NameCn = "轻型汽油机",
                        MassKg = 240, MaxTorqueN = 18500,
                        OverheatStartDeciC = 1150, CriticalTempDeciC = 1900,
                        CoolingRateDeciCPerTick = 12, FuelBurnPerTickMilli = 18
                    };
                case EngineModuleId.TurboDiesel:
                    return new EngineSpec
                    {
                        Id = id, NameCn = "涡轮增压柴油机",
                        MassKg = 920, MaxTorqueN = 88000,
                        OverheatStartDeciC = 1250, CriticalTempDeciC = 2150,
                        CoolingRateDeciCPerTick = 15, FuelBurnPerTickMilli = 40
                    };
                case EngineModuleId.HeavyTurbine:
                    return new EngineSpec
                    {
                        Id = id, NameCn = "重型燃气轮机",
                        MassKg = 2400, MaxTorqueN = 560000,
                        OverheatStartDeciC = 1450, CriticalTempDeciC = 2400,
                        CoolingRateDeciCPerTick = 18, FuelBurnPerTickMilli = 110
                    };
                default: // CompactElectric
                    return new EngineSpec
                    {
                        Id = id, NameCn = "微型静音电驱",
                        MassKg = 80, MaxTorqueN = 14000,
                        OverheatStartDeciC = 950, CriticalTempDeciC = 1400,
                        CoolingRateDeciCPerTick = 10, FuelBurnPerTickMilli = 5
                    };
            }
        }

        public static WeaponSpec GetWeapon(TurretWeaponModuleId id)
        {
            switch (id)
            {
                case TurretWeaponModuleId.Rifle9mm:
                    return new WeaponSpec
                    {
                        Id = id, NameCn = "9mm轻机枪", MassKg = 80, MountHeightOffsetCm = 35, WindAreaAddDm2 = 40,
                        RangeM = Fix32.FromInt(38), ReloadTicks = 4, AmmoPerShot = 1, ProjectileSpeedMps = Fix32.FromInt(90),
                        PenetrationMm = 8, KineticEnergyKj = 2, FragmentEnergy = 0, BlastOverpressureKpa = 0,
                        SplashRadiusM = Fix32.FromInt(1), HeatKj = 1, SourceTempDeciC = 450
                    };
                case TurretWeaponModuleId.ApdsCannon:
                    return new WeaponSpec
                    {
                        Id = id, NameCn = "105mm脱壳穿甲炮", MassKg = 4800, MountHeightOffsetCm = 75, WindAreaAddDm2 = 280,
                        RangeM = Fix32.FromInt(56), ReloadTicks = 24, AmmoPerShot = 1, ProjectileSpeedMps = Fix32.FromInt(110),
                        PenetrationMm = 145, KineticEnergyKj = 3800, FragmentEnergy = 90, BlastOverpressureKpa = 65,
                        SplashRadiusM = Fix32.FromInt(3), HeatKj = 240, SourceTempDeciC = 2200
                    };
                case TurretWeaponModuleId.HeFragmentation:
                    return new WeaponSpec
                    {
                        Id = id, NameCn = "高爆破片榴弹", MassKg = 1400, MountHeightOffsetCm = 65, WindAreaAddDm2 = 200,
                        RangeM = Fix32.FromInt(54), ReloadTicks = 18, AmmoPerShot = 1, ProjectileSpeedMps = Fix32.FromInt(68),
                        PenetrationMm = 3, KineticEnergyKj = 60, FragmentEnergy = 680, BlastOverpressureKpa = 180,
                        SplashRadiusM = Fix32.FromInt(9), HeatKj = 320, SourceTempDeciC = 3200
                    };
                case TurretWeaponModuleId.Flamethrower:
                    return new WeaponSpec
                    {
                        Id = id, NameCn = "高压凝固喷火器", MassKg = 520, MountHeightOffsetCm = 48, WindAreaAddDm2 = 120,
                        RangeM = Fix32.FromInt(32), ReloadTicks = 5, AmmoPerShot = 1, ProjectileSpeedMps = Fix32.FromInt(42),
                        PenetrationMm = 0, KineticEnergyKj = 5, FragmentEnergy = 0, BlastOverpressureKpa = 10,
                        SplashRadiusM = Fix32.FromInt(6), HeatKj = 620, SourceTempDeciC = 9200,
                        IsRadiativeLaser = 0, IgniteFuelMilli = 520
                    };
                case TurretWeaponModuleId.AcidMortar:
                    return new WeaponSpec
                    {
                        Id = id, NameCn = "浓酸腐蚀迫击炮", MassKg = 860, MountHeightOffsetCm = 55, WindAreaAddDm2 = 150,
                        RangeM = Fix32.FromInt(52), ReloadTicks = 14, AmmoPerShot = 1, ProjectileSpeedMps = Fix32.FromInt(56),
                        PenetrationMm = 0, KineticEnergyKj = 5, FragmentEnergy = 0, BlastOverpressureKpa = 20,
                        SplashRadiusM = Fix32.FromInt(8), HeatKj = 40, SourceTempDeciC = 600,
                        AcidPotency = 820, AcidDepositMilli = 680
                    };
                case TurretWeaponModuleId.HighEnergyLaser:
                    return new WeaponSpec
                    {
                        Id = id, NameCn = "高能连续激光塔", MassKg = 2100, MountHeightOffsetCm = 85, WindAreaAddDm2 = 260,
                        RangeM = Fix32.FromInt(58), ReloadTicks = 4, AmmoPerShot = 1, ProjectileSpeedMps = Fix32.FromInt(120),
                        IsBeam = 1, PenetrationMm = 0, KineticEnergyKj = 0, FragmentEnergy = 0,
                        SplashRadiusM = Fix32.FromInt(2), HeatKj = 1600, SourceTempDeciC = 14000,
                        IsRadiativeLaser = 1, IgniteFuelMilli = 0
                    };
                case TurretWeaponModuleId.TacticalNuke:
                    return new WeaponSpec
                    {
                        Id = id, NameCn = "战术微型核弹", MassKg = 6200, MountHeightOffsetCm = 110, WindAreaAddDm2 = 340,
                        RangeM = Fix32.FromInt(70), ReloadTicks = 60, AmmoPerShot = 1, ProjectileSpeedMps = Fix32.FromInt(55),
                        PenetrationMm = 90, KineticEnergyKj = 8500, FragmentEnergy = 900, BlastOverpressureKpa = 1200,
                        SplashRadiusM = Fix32.FromInt(28), HeatKj = 4200, SourceTempDeciC = 28000,
                        IgniteFuelMilli = 800, RadiationDose = 650
                    };
                case TurretWeaponModuleId.LogisticsCrane:
                    return new WeaponSpec
                    {
                        Id = id, NameCn = "后勤绞盘吊臂/冷却喷枪", MassKg = 1600, MountHeightOffsetCm = 90, WindAreaAddDm2 = 220,
                        RangeM = Fix32.FromInt(18), ReloadTicks = 4, AmmoPerShot = 0, IsLogisticsTool = 1
                    };
                case TurretWeaponModuleId.HeavySiegeTurret:
                    return new WeaponSpec
                    {
                        Id = id, NameCn = "超重型攻城双联炮塔", MassKg = 14000, MountHeightOffsetCm = 135, WindAreaAddDm2 = 880,
                        RangeM = Fix32.FromInt(64), ReloadTicks = 30, AmmoPerShot = 1, ProjectileSpeedMps = Fix32.FromInt(95),
                        PenetrationMm = 170, KineticEnergyKj = 4800, FragmentEnergy = 400, BlastOverpressureKpa = 260,
                        SplashRadiusM = Fix32.FromInt(7), HeatKj = 400, SourceTempDeciC = 3200
                    };
                default:
                    return new WeaponSpec
                    {
                        Id = TurretWeaponModuleId.None, NameCn = "无武装",
                        RangeM = Fix32.Zero, ReloadTicks = 20
                    };
            }
        }

        public static string GetArmorPresetNameCn(ArmorPresetId preset)
        {
            switch (preset)
            {
                case ArmorPresetId.LightJeep: return "轻型铝合金甲";
                case ArmorPresetId.CompositeIFV: return "复合步战甲";
                case ArmorPresetId.HeavyRHA: return "重型均质钢甲";
                case ArmorPresetId.CeramicMBT: return "复合陶瓷主战甲";
                case ArmorPresetId.InfantryKevlar: return "单兵防弹凯夫拉";
                default: return "镜面反光外壳";
            }
        }

        public static void ApplyArmorPreset(ref VehicleBlueprint bp, ArmorPresetId preset)
        {
            switch (preset)
            {
                case ArmorPresetId.LightJeep:
                    bp.Armor0 = new LayerTemplate { Material = MaterialId.CamoResin, ThicknessDeciMm = 3 };
                    bp.Armor1 = new LayerTemplate { Material = MaterialId.None, ThicknessDeciMm = 0 };
                    bp.Armor2 = new LayerTemplate { Material = MaterialId.Aluminum7075, ThicknessDeciMm = 70 };
                    break;
                case ArmorPresetId.CompositeIFV:
                    bp.Armor0 = new LayerTemplate { Material = MaterialId.CamoResin, ThicknessDeciMm = 4 };
                    bp.Armor1 = new LayerTemplate { Material = MaterialId.KevlarFiber, ThicknessDeciMm = 120 };
                    bp.Armor2 = new LayerTemplate { Material = MaterialId.Aluminum7075, ThicknessDeciMm = 120 };
                    break;
                case ArmorPresetId.HeavyRHA:
                    bp.Armor0 = new LayerTemplate { Material = MaterialId.CamoResin, ThicknessDeciMm = 4 };
                    bp.Armor1 = new LayerTemplate { Material = MaterialId.None, ThicknessDeciMm = 0 };
                    bp.Armor2 = new LayerTemplate { Material = MaterialId.RolledSteel, ThicknessDeciMm = 850 };
                    break;
                case ArmorPresetId.CeramicMBT:
                    bp.Armor0 = new LayerTemplate { Material = MaterialId.CamoResin, ThicknessDeciMm = 4 };
                    bp.Armor1 = new LayerTemplate { Material = MaterialId.CeramicComposite, ThicknessDeciMm = 320 };
                    bp.Armor2 = new LayerTemplate { Material = MaterialId.RolledSteel, ThicknessDeciMm = 720 };
                    break;
                case ArmorPresetId.InfantryKevlar:
                    bp.Armor0 = new LayerTemplate { Material = MaterialId.CamoResin, ThicknessDeciMm = 2 };
                    bp.Armor1 = new LayerTemplate { Material = MaterialId.KevlarFiber, ThicknessDeciMm = 80 };
                    bp.Armor2 = new LayerTemplate { Material = MaterialId.OrganicTissue, ThicknessDeciMm = 100 };
                    break;
                default: // ReflectivePolymer
                    bp.Armor0 = new LayerTemplate { Material = MaterialId.MirrorPolymer, ThicknessDeciMm = 140 };
                    bp.Armor1 = new LayerTemplate { Material = MaterialId.None, ThicknessDeciMm = 0 };
                    bp.Armor2 = new LayerTemplate { Material = MaterialId.OrganicTissue, ThicknessDeciMm = 120 };
                    break;
            }
        }

        private static long ComputeLayerMassKg(LayerTemplate lt, int surfaceAreaDm2)
        {
            if (lt.Material == MaterialId.None || lt.ThicknessDeciMm <= 0) return 0L;
            var spec = MaterialRegistry.GetMaterial(lt.Material);
            // Area(m2) = surfaceAreaDm2 / 100; Thick(m) = ThicknessDeciMm / 10000
            // Mass(kg) = (surfaceAreaDm2 * ThicknessDeciMm * Density) / 1,000,000
            return ((long)surfaceAreaDm2 * lt.ThicknessDeciMm * spec.DensityKgPerM3) / 1000000L;
        }

        public static DerivedPhysicalProfile ComputeProfile(in VehicleBlueprint bp)
        {
            ChassisSpec ch = GetChassis(bp.Chassis);
            MobilitySpec mb = GetMobility(bp.Mobility);
            EngineSpec en = GetEngine(bp.Engine);
            WeaponSpec wp = GetWeapon(bp.Weapon);

            long armorMassKg = ComputeLayerMassKg(bp.Armor0, ch.SurfaceAreaDm2)
                             + ComputeLayerMassKg(bp.Armor1, ch.SurfaceAreaDm2)
                             + ComputeLayerMassKg(bp.Armor2, ch.SurfaceAreaDm2);

            long totalMassKg = ch.BaseMassKg + mb.MassKg + en.MassKg + wp.MassKg + armorMassKg;
            if (totalMassKg < 60L) totalMassKg = 60L;

            int turretHeightCm = ch.HeightCm + wp.MountHeightOffsetCm;
            long weightedCoG = (long)(ch.BaseMassKg + en.MassKg + armorMassKg) * ch.BaseCoGHeightCm
                             + (long)mb.MassKg * mb.CoGHeightCm
                             + (long)wp.MassKg * turretHeightCm;
            int cogCm = (int)(weightedCoG / totalMassKg);
            if (cogCm < 35) cogCm = 35;

            int areaCm2 = Math.Max(200, mb.GroundContactAreaCm2);
            // P(kPa) = MassKg * 9.81 / (AreaCm2 * 1e-4) / 1000 = MassKg * 981 / (AreaCm2 * 10)
            int pressureKpa = (int)((totalMassKg * 981L) / (areaCm2 * 10L));

            int planformDm2 = (ch.LengthCm * ch.WidthCm) / 100;
            int windAreaDm2 = ch.WindAreaDm2 + wp.WindAreaAddDm2;
            int tipRatio = (mb.HalfTrackWidthCm * 1000) / Math.Max(20, cogCm);

            return new DerivedPhysicalProfile
            {
                TotalMassKg = (int)totalMassKg,
                GroundContactAreaCm2 = areaCm2,
                GroundPressureKpa = pressureKpa,
                CenterOfGravityCm = cogCm,
                PlanformAreaDm2 = planformDm2,
                TotalWindAreaDm2 = windAreaDm2,
                HalfTrackWidthCm = mb.HalfTrackWidthCm,
                TipStabilityRatioPermille = tipRatio
            };
        }
    }
}
