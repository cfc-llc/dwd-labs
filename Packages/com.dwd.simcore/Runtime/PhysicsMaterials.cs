using System;

namespace Dwd.SimCore
{
    /// <summary>
    /// Objective physical material IDs shared across vehicles, infantry armor, and alien targets.
    /// Zero hardcoded unit-vs-weapon damage tables: all interactions emerge from material properties.
    /// </summary>
    public enum MaterialId : byte
    {
        None = 0,
        CamoResin = 1,
        KevlarFiber = 2,
        Aluminum7075 = 3,
        RolledSteel = 4,
        CeramicComposite = 5,
        OrganicTissue = 6,
        HydrogelAlien = 7
    }

    public enum SurfaceType : byte
    {
        HardRoad = 0,
        PackedDirt = 1,
        SoftSand = 2,
        MudWater = 3
    }

    /// <summary>
    /// Pure physical constants for one material. Temperatures are in deci-Celsius (200 = 20.0 C).
    /// </summary>
    public struct MaterialSpec
    {
        public MaterialId Id;
        public string NameCn;
        public int DensityKgPerM3;
        public int Hardness;              // 0..1000 kinetic resistance per mm
        public int SpallStop;             // 0..1000 fragmentation & shockwave absorption
        public int Brittleness;           // 0..1000 structural shatter rate under heavy kinetic hit
        public int MeltCharTempDeciC;     // e.g. 6350 = 635.0 C
        public int IgnitionTempDeciC;     // 0 = non-flammable
        public int ThermalConductivity;   // 0..1000 heat transfer rate
        public int HeatCapacityPerMm;     // thermal inertia per 10 deci-mm
        public int LaserReflectivity;     // 0..1000 fraction of radiative laser energy reflected
        public int AcidReactivity;        // 0..1000 chemical dissolution rate
        public byte AcidPassivation;      // 1 = forms protective oxide film against acid (Al 7075)
        public int StealthBonus;          // visual/thermal signature reduction when intact
    }

    public struct ArmorLayerState
    {
        public MaterialId Material;
        public int MaxThicknessDeciMm;
        public int ThicknessDeciMm;
        public int IntegrityPermille;     // 0..1000
        public int TempDeciC;             // 200 = 20.0 C
        public byte Passivated;           // 1 once acid passivation film forms

        public bool IsIntact => Material != MaterialId.None && ThicknessDeciMm > 0 && IntegrityPermille > 0;
    }

    public struct SurfaceSpec
    {
        public SurfaceType Type;
        public string NameCn;
        public int BearingCapacityKpa;
        public int BaseDragPermille;
        public int SinkDragPerMm;
        public int SinkRateFactor;
        public int SinkRecoveryMmPerTick;
        public int WaterCoolRate;         // cools heat, extinguishes fire, washes acid
    }

    public static class MaterialRegistry
    {
        public const int AmbientTempDeciC = 220; // 22.0 C

        public static MaterialSpec GetMaterial(MaterialId id)
        {
            switch (id)
            {
                case MaterialId.CamoResin:
                    return new MaterialSpec
                    {
                        Id = id,
                        NameCn = "特种迷彩树脂",
                        DensityKgPerM3 = 1200,
                        Hardness = 35,
                        SpallStop = 40,
                        Brittleness = 120,
                        MeltCharTempDeciC = 2600,
                        IgnitionTempDeciC = 2800,
                        ThermalConductivity = 140,
                        HeatCapacityPerMm = 20,
                        LaserReflectivity = 80,
                        AcidReactivity = 960,
                        AcidPassivation = 0,
                        StealthBonus = 45
                    };
                case MaterialId.KevlarFiber:
                    return new MaterialSpec
                    {
                        Id = id,
                        NameCn = "凯夫拉纤维",
                        DensityKgPerM3 = 1440,
                        Hardness = 200,
                        SpallStop = 900,
                        Brittleness = 60,
                        MeltCharTempDeciC = 4300,
                        IgnitionTempDeciC = 0,
                        ThermalConductivity = 160,
                        HeatCapacityPerMm = 45,
                        LaserReflectivity = 140,
                        AcidReactivity = 890,
                        AcidPassivation = 0,
                        StealthBonus = 5
                    };
                case MaterialId.Aluminum7075:
                    return new MaterialSpec
                    {
                        Id = id,
                        NameCn = "7075铝合金",
                        DensityKgPerM3 = 2810,
                        Hardness = 420,
                        SpallStop = 340,
                        Brittleness = 160,
                        MeltCharTempDeciC = 6350,
                        IgnitionTempDeciC = 0,
                        ThermalConductivity = 820,
                        HeatCapacityPerMm = 70,
                        LaserReflectivity = 320,
                        AcidReactivity = 45,
                        AcidPassivation = 1,
                        StealthBonus = 0
                    };
                case MaterialId.RolledSteel:
                    return new MaterialSpec
                    {
                        Id = id,
                        NameCn = "均质装甲钢",
                        DensityKgPerM3 = 7850,
                        Hardness = 780,
                        SpallStop = 520,
                        Brittleness = 140,
                        MeltCharTempDeciC = 14500,
                        IgnitionTempDeciC = 0,
                        ThermalConductivity = 380,
                        HeatCapacityPerMm = 140,
                        LaserReflectivity = 150,
                        AcidReactivity = 220,
                        AcidPassivation = 0,
                        StealthBonus = 0
                    };
                case MaterialId.CeramicComposite:
                    return new MaterialSpec
                    {
                        Id = id,
                        NameCn = "复合陶瓷甲",
                        DensityKgPerM3 = 3600,
                        Hardness = 980,
                        SpallStop = 420,
                        Brittleness = 780,
                        MeltCharTempDeciC = 21000,
                        IgnitionTempDeciC = 0,
                        ThermalConductivity = 65,
                        HeatCapacityPerMm = 115,
                        LaserReflectivity = 240,
                        AcidReactivity = 55,
                        AcidPassivation = 0,
                        StealthBonus = 0
                    };
                case MaterialId.OrganicTissue:
                    return new MaterialSpec
                    {
                        Id = id,
                        NameCn = "有机生物体",
                        DensityKgPerM3 = 1050,
                        Hardness = 18,
                        SpallStop = 30,
                        Brittleness = 100,
                        MeltCharTempDeciC = 650,
                        IgnitionTempDeciC = 2400,
                        ThermalConductivity = 220,
                        HeatCapacityPerMm = 60,
                        LaserReflectivity = 60,
                        AcidReactivity = 980,
                        AcidPassivation = 0,
                        StealthBonus = 10
                    };
                case MaterialId.HydrogelAlien:
                    return new MaterialSpec
                    {
                        Id = id,
                        NameCn = "水凝胶果冻外星体",
                        DensityKgPerM3 = 1120,
                        Hardness = 25,
                        SpallStop = 620,
                        Brittleness = 30,
                        MeltCharTempDeciC = 1100,
                        IgnitionTempDeciC = 1150,
                        ThermalConductivity = 680,
                        HeatCapacityPerMm = 55,
                        LaserReflectivity = 940,
                        AcidReactivity = 520,
                        AcidPassivation = 0,
                        StealthBonus = 15
                    };
                default:
                    return new MaterialSpec { Id = MaterialId.None, NameCn = "无" };
            }
        }

        public static SurfaceSpec GetSurface(SurfaceType type)
        {
            switch (type)
            {
                case SurfaceType.HardRoad:
                    return new SurfaceSpec
                    {
                        Type = type,
                        NameCn = "硬化公路",
                        BearingCapacityKpa = 450,
                        BaseDragPermille = 40,
                        SinkDragPerMm = 2,
                        SinkRateFactor = 10,
                        SinkRecoveryMmPerTick = 8,
                        WaterCoolRate = 0
                    };
                case SurfaceType.SoftSand:
                    return new SurfaceSpec
                    {
                        Type = type,
                        NameCn = "松软流沙",
                        BearingCapacityKpa = 42,
                        BaseDragPermille = 280,
                        SinkDragPerMm = 5,
                        SinkRateFactor = 22,
                        SinkRecoveryMmPerTick = 2,
                        WaterCoolRate = 0
                    };
                case SurfaceType.MudWater:
                    return new SurfaceSpec
                    {
                        Type = type,
                        NameCn = "浅水泥沼",
                        BearingCapacityKpa = 28,
                        BaseDragPermille = 340,
                        SinkDragPerMm = 4,
                        SinkRateFactor = 16,
                        SinkRecoveryMmPerTick = 3,
                        WaterCoolRate = 180
                    };
                default:
                    return new SurfaceSpec
                    {
                        Type = SurfaceType.PackedDirt,
                        NameCn = "夯实荒漠",
                        BearingCapacityKpa = 160,
                        BaseDragPermille = 120,
                        SinkDragPerMm = 3,
                        SinkRateFactor = 14,
                        SinkRecoveryMmPerTick = 5,
                        WaterCoolRate = 0
                    };
            }
        }
    }
}
