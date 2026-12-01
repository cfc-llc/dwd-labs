using System;

namespace Dwd.SimCore
{
    public enum PhysicsScenarioId : byte
    {
        SandBogAndModularSwap = 0,
        AcidPlusFragCombo = 1,
        LaserVsFlameAndReflectiveCoat = 2,
        TornadoVortexEmergence = 3,
        ThermalToBogAndLogisticsRescue = 4,
        ArmorBoundaryAndCookOff = 5,
        FreeModularSandbox = 6
    }

    public static class PhysicsScenarioFactory
    {
        public static string GetScenarioTitle(PhysicsScenarioId id)
        {
            switch (id)
            {
                case PhysicsScenarioId.SandBogAndModularSwap: return "1.流沙陷车与模块换装";
                case PhysicsScenarioId.AcidPlusFragCombo: return "2.浓酸+高爆协同击杀";
                case PhysicsScenarioId.LaserVsFlameAndReflectiveCoat: return "3.激光/喷火/反光甲/灭火";
                case PhysicsScenarioId.TornadoVortexEmergence: return "4.龙卷风卷飞与侧翻";
                case PhysicsScenarioId.ThermalToBogAndLogisticsRescue: return "5.过热陷沙与后勤救援";
                case PhysicsScenarioId.ArmorBoundaryAndCookOff: return "6.硬甲界限与弹药殉爆";
                default: return "7.自由模块实验台";
            }
        }

        public static PhysicsTerrainField CreateDefaultArenaTerrain(PhysicsScenarioId id)
        {
            // 90x60 grid of 2m cells covering X:[-60, 120], Z:[-70, 50]
            var tf = new PhysicsTerrainField(90, 60, Fix32.FromInt(-60), Fix32.FromInt(-70), Fix32.FromInt(2));
            if (id == PhysicsScenarioId.SandBogAndModularSwap || id == PhysicsScenarioId.ThermalToBogAndLogisticsRescue)
            {
                // Prominent central SoftSand belt X in [10, 42]
                tf.PaintRect(Fix32.FromInt(10), Fix32.FromInt(-55), Fix32.FromInt(44), Fix32.FromInt(35), SurfaceType.SoftSand);
                tf.PaintRect(Fix32.FromInt(-55), Fix32.FromInt(-50), Fix32.FromInt(0), Fix32.FromInt(-38), SurfaceType.HardRoad);
            }
            else if (id == PhysicsScenarioId.LaserVsFlameAndReflectiveCoat)
            {
                // MudWater extinguishing pond to the east X in [42, 76], Z in [-25, 25]
                tf.PaintCircle(FixVec2.FromInts(58, 0), Fix32.FromInt(16), SurfaceType.MudWater);
            }
            else if (id == PhysicsScenarioId.FreeModularSandbox)
            {
                tf.PaintRect(Fix32.FromInt(-45), Fix32.FromInt(-48), Fix32.FromInt(85), Fix32.FromInt(-32), SurfaceType.HardRoad);
                tf.PaintRect(Fix32.FromInt(12), Fix32.FromInt(-24), Fix32.FromInt(44), Fix32.FromInt(26), SurfaceType.SoftSand);
                tf.PaintCircle(FixVec2.FromInts(64, 4), Fix32.FromInt(15), SurfaceType.MudWater);
            }
            return tf;
        }

        public static PhysicsWorld CreateScenario(PhysicsScenarioId id, uint seed = 0x11002026u)
        {
            var tf = CreateDefaultArenaTerrain(id);
            var w = new PhysicsWorld(tf, seed);

            switch (id)
            {
                case PhysicsScenarioId.SandBogAndModularSwap:
                {
                    // A: Light Wheeled Jeep (light chassis + narrow wheels -> 104 kPa -> bogs in 42 kPa SoftSand)
                    int uJeep = w.SpawnUnit(Team.Blue, "轻型轮式吉普",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.LightFrame, MobilityModuleId.LightWheels, EngineModuleId.CompactGas, TurretWeaponModuleId.Rifle9mm, ArmorPresetId.LightJeep),
                        FixVec2.FromInts(-8, -24), Fix32.Zero);
                    w.SetMoveGoal(uJeep, FixVec2.FromInts(64, -24));

                    // B: Wide-Track Heavy Tank (48t + 105,000 cm2 wide tracks -> ~47 kPa + 560kN torque -> crosses smoothly)
                    int uTank = w.SpawnUnit(Team.Blue, "宽履重型主战",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.HeavyTankHull, MobilityModuleId.WideTracks, EngineModuleId.HeavyTurbine, TurretWeaponModuleId.ApdsCannon, ArmorPresetId.CeramicMBT),
                        FixVec2.FromInts(-8, -10), Fix32.Zero);
                    w.SetMoveGoal(uTank, FixVec2.FromInts(64, -10));

                    // C: Medium Wheeled IFV (default light gun -> 63 kPa + TurboDiesel -> crosses!)
                    int uIfvBase = w.SpawnUnit(Team.Blue, "步战原厂(轻炮)",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.HeavyWheels, EngineModuleId.TurboDiesel, TurretWeaponModuleId.Rifle9mm, ArmorPresetId.CompositeIFV),
                        FixVec2.FromInts(-8, 6), Fix32.Zero);
                    w.SetMoveGoal(uIfvBase, FixVec2.FromInts(64, 6));

                    // D: Exact SAME IFV chassis+wheels+engine with ONLY Turret swapped to HeavySiegeTurret (+14t!) -> 154 kPa -> BOGS!
                    int uIfvMod = w.SpawnUnit(Team.Red, "换装重炮轮式步战",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.HeavyWheels, EngineModuleId.TurboDiesel, TurretWeaponModuleId.HeavySiegeTurret, ArmorPresetId.CompositeIFV),
                        FixVec2.FromInts(-8, 22), Fix32.Zero);
                    w.SetMoveGoal(uIfvMod, FixVec2.FromInts(64, 22));
                    break;
                }

                case PhysicsScenarioId.AcidPlusFragCombo:
                {
                    // Row 1 (-22): HE Frag only vs CompositeIFV (Kevlar intact -> survives!)
                    int tA = w.SpawnUnit(Team.Red, "靶车A(仅高爆破片)",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.HeavyWheels, EngineModuleId.TurboDiesel, TurretWeaponModuleId.None, ArmorPresetId.CompositeIFV),
                        FixVec2.FromInts(36, -22), Fix32.Pi);
                    int sHeA = w.SpawnUnit(Team.Blue, "蓝高爆炮A",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.NarrowTracks, EngineModuleId.TurboDiesel, TurretWeaponModuleId.HeFragmentation, ArmorPresetId.HeavyRHA),
                        FixVec2.FromInts(-4, -22), Fix32.Zero);
                    w.SetTargetUnit(sHeA, tA);

                    // Row 2 (0): Acid Mortar only vs CompositeIFV (Camo+Kevlar dissolved, Al7075 passivates -> hull saved!)
                    int tB = w.SpawnUnit(Team.Red, "靶车B(仅浓酸腐蚀)",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.HeavyWheels, EngineModuleId.TurboDiesel, TurretWeaponModuleId.None, ArmorPresetId.CompositeIFV),
                        FixVec2.FromInts(36, 0), Fix32.Pi);
                    int sAcB = w.SpawnUnit(Team.Blue, "蓝浓酸炮B",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.NarrowTracks, EngineModuleId.TurboDiesel, TurretWeaponModuleId.AcidMortar, ArmorPresetId.HeavyRHA),
                        FixVec2.FromInts(-4, 0), Fix32.Zero);
                    w.SetTargetUnit(sAcB, tB);

                    // Row 3 (+22): Acid Mortar + HE Frag combo vs CompositeIFV -> Kevlar stripped -> Frag shreds internals!
                    int tC = w.SpawnUnit(Team.Red, "靶车C(浓酸+高爆)",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.HeavyWheels, EngineModuleId.TurboDiesel, TurretWeaponModuleId.None, ArmorPresetId.CompositeIFV),
                        FixVec2.FromInts(36, 22), Fix32.Pi);
                    int sAcC = w.SpawnUnit(Team.Blue, "蓝浓酸炮C",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.NarrowTracks, EngineModuleId.TurboDiesel, TurretWeaponModuleId.AcidMortar, ArmorPresetId.HeavyRHA),
                        FixVec2.FromInts(-6, 17), Fix32.Zero);
                    int sHeC = w.SpawnUnit(Team.Blue, "蓝高爆炮C",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.NarrowTracks, EngineModuleId.TurboDiesel, TurretWeaponModuleId.HeFragmentation, ArmorPresetId.HeavyRHA),
                        FixVec2.FromInts(-6, 27), Fix32.Zero);
                    w.SetTargetUnit(sAcC, tC);
                    w.SetTargetUnit(sHeC, tC);
                    break;
                }

                case PhysicsScenarioId.LaserVsFlameAndReflectiveCoat:
                {
                    // 1. Laser vs ReflectivePolymer (94% reflected -> survives comfortably)
                    int jLaser = w.SpawnUnit(Team.Red, "反光无人车(抗激光)",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.ReconDronePod, MobilityModuleId.BipedalLegs, EngineModuleId.CompactElectric, TurretWeaponModuleId.None, ArmorPresetId.ReflectivePolymer),
                        FixVec2.FromInts(22, -22), Fix32.Pi);
                    int lLaser1 = w.SpawnUnit(Team.Blue, "高能激光塔1",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.NarrowTracks, EngineModuleId.HeavyTurbine, TurretWeaponModuleId.HighEnergyLaser, ArmorPresetId.HeavyRHA),
                        FixVec2.FromInts(-10, -22), Fix32.Zero);
                    w.SetTargetUnit(lLaser1, jLaser);

                    // 2. Flamethrower vs ReflectivePolymer (ignites at 115C -> burns rapidly!)
                    int jFlame = w.SpawnUnit(Team.Red, "反光无人车(怕明火)",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.ReconDronePod, MobilityModuleId.BipedalLegs, EngineModuleId.CompactElectric, TurretWeaponModuleId.None, ArmorPresetId.ReflectivePolymer),
                        FixVec2.FromInts(22, 0), Fix32.Pi);
                    int lFlame = w.SpawnUnit(Team.Blue, "喷火战车",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.HeavyWheels, EngineModuleId.TurboDiesel, TurretWeaponModuleId.Flamethrower, ArmorPresetId.HeavyRHA),
                        FixVec2.FromInts(-2, 0), Fix32.Zero);
                    w.SetTargetUnit(lFlame, jFlame);

                    // 3. Burning Vehicle escaping into MudWater lake -> auto-extinguishes!
                    int runner = w.SpawnUnit(Team.Blue, "着火涉水灭火车",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.HeavyWheels, EngineModuleId.TurboDiesel, TurretWeaponModuleId.None, ArmorPresetId.CompositeIFV),
                        FixVec2.FromInts(28, 6), Fix32.Zero);
                    w.Units[runner].BurningFuelMilli = 420;
                    w.Units[runner].Layer0.TempDeciC = 2900;
                    w.Units[runner].CoreTempDeciC = 920;
                    w.SetMoveGoal(runner, FixVec2.FromInts(58, 0));

                    // 4. Laser vs Heavy Steel (absorbs 85% -> extreme heating)
                    int stTgt = w.SpawnUnit(Team.Red, "均质钢靶车(吸热)",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.NarrowTracks, EngineModuleId.TurboDiesel, TurretWeaponModuleId.None, ArmorPresetId.HeavyRHA),
                        FixVec2.FromInts(22, -40), Fix32.Pi);
                    int lLaser2 = w.SpawnUnit(Team.Blue, "高能激光塔2",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.NarrowTracks, EngineModuleId.HeavyTurbine, TurretWeaponModuleId.HighEnergyLaser, ArmorPresetId.HeavyRHA),
                        FixVec2.FromInts(-10, -40), Fix32.Zero);
                    w.SetTargetUnit(lLaser2, stTgt);
                    break;
                }

                case PhysicsScenarioId.TornadoVortexEmergence:
                {
                    w.Vortex = new TornadoVortex
                    {
                        Active = 1,
                        Pos = FixVec2.FromInts(-18, 0),
                        Vel = FixVec2.FromInts(9, 0),
                        CoreRadiusM = Fix32.FromInt(12),
                        OuterRadiusM = Fix32.FromInt(44),
                        MaxWindSpeedMps = 72,
                        UpdraftFactorPermille = 1600
                    };

                    // Light Jeep -> lifted airborne & thrown
                    w.SpawnUnit(Team.Blue, "轻型轮式吉普",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.LightFrame, MobilityModuleId.LightWheels, EngineModuleId.CompactGas, TurretWeaponModuleId.Rifle9mm, ArmorPresetId.LightJeep),
                        FixVec2.FromInts(16, -8), Fix32.Zero);

                    // Top-heavy HeavySiegeTurret on MediumWheels -> too heavy to fly, gets tipped!
                    w.SpawnUnit(Team.Blue, "高重心重炮步战",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.HeavyWheels, EngineModuleId.TurboDiesel, TurretWeaponModuleId.HeavySiegeTurret, ArmorPresetId.CompositeIFV),
                        FixVec2.FromInts(22, 8), Fix32.Zero);

                    // Heavy 48t MBT -> remains planted
                    w.SpawnUnit(Team.Red, "重型主战坦克",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.HeavyTankHull, MobilityModuleId.WideTracks, EngineModuleId.HeavyTurbine, TurretWeaponModuleId.ApdsCannon, ArmorPresetId.CeramicMBT),
                        FixVec2.FromInts(28, 0), Fix32.Pi);
                    break;
                }

                case PhysicsScenarioId.ThermalToBogAndLogisticsRescue:
                {
                    // Blue IFV drives into SoftSand while suffering Laser overheat -> loses torque & bogs down on fire!
                    int victim = w.SpawnUnit(Team.Blue, "过热陷沙求援车",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.HeavyWheels, EngineModuleId.TurboDiesel, TurretWeaponModuleId.Rifle9mm, ArmorPresetId.CompositeIFV),
                        FixVec2.FromInts(16, 0), Fix32.Zero);
                    w.Units[victim].CoreTempDeciC = 1950;
                    w.Units[victim].BurningFuelMilli = 240;
                    w.Units[victim].SinkDepthMm = 180;
                    w.Units[victim].EngineHp = 480;
                    w.Units[victim].MobilityHp = 520;
                    w.SetUnitInitialFuel(victim, 80000);
                    w.SetMoveGoal(victim, FixVec2.FromInts(62, 0));

                    // Friendly Logistics Truck drives up, extinguishes fire, cools engine, winches out of sand, repairs & refuels!
                    int truck = w.SpawnUnit(Team.Blue, "工程抢修后勤车",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.UtilityTruckHull, MobilityModuleId.WideTracks, EngineModuleId.HeavyTurbine, TurretWeaponModuleId.LogisticsCrane, ArmorPresetId.HeavyRHA),
                        FixVec2.FromInts(-14, 0), Fix32.Zero);
                    w.SetRescueTarget(truck, victim);
                    break;
                }

                case PhysicsScenarioId.ArmorBoundaryAndCookOff:
                {
                    // Row 1 (-18): 9mm Rifleman firing indefinitely at HeavyRHA Tank -> strictly 0 internal damage!
                    int heavyRha = w.SpawnUnit(Team.Red, "重型均质钢坦克",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.HeavyTankHull, MobilityModuleId.WideTracks, EngineModuleId.HeavyTurbine, TurretWeaponModuleId.None, ArmorPresetId.HeavyRHA),
                        FixVec2.FromInts(30, -18), Fix32.Pi);
                    int rifleman = w.SpawnUnit(Team.Blue, "9mm机枪步兵",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.LightFrame, MobilityModuleId.BipedalLegs, EngineModuleId.CompactGas, TurretWeaponModuleId.Rifle9mm, ArmorPresetId.InfantryKevlar),
                        FixVec2.FromInts(-4, -18), Fix32.Zero);
                    w.SetTargetUnit(rifleman, heavyRha);

                    // Row 2 (+14): Laser heating Steel vehicle -> AmmoRackTemp > 240C -> CookOff explosion -> neighbor morale shock!
                    int cookVictim = w.SpawnUnit(Team.Red, "过热殉爆靶车",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.HeavyWheels, EngineModuleId.TurboDiesel, TurretWeaponModuleId.ApdsCannon, ArmorPresetId.LightJeep),
                        FixVec2.FromInts(28, 12), Fix32.Pi);
                    w.Units[cookVictim].CoreTempDeciC = 2250;
                    w.Units[cookVictim].AmmoRackTempDeciC = 2150;
                    int observer = w.SpawnUnit(Team.Red, "旁观友军(受士气冲击)",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.LightFrame, MobilityModuleId.BipedalLegs, EngineModuleId.CompactGas, TurretWeaponModuleId.Rifle9mm, ArmorPresetId.InfantryKevlar),
                        FixVec2.FromInts(36, 22), Fix32.Pi);
                    int laser = w.SpawnUnit(Team.Blue, "持续激光炮",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.NarrowTracks, EngineModuleId.HeavyTurbine, TurretWeaponModuleId.HighEnergyLaser, ArmorPresetId.HeavyRHA),
                        FixVec2.FromInts(-4, 12), Fix32.Zero);
                    w.SetTargetUnit(laser, cookVictim);
                    break;
                }

                default: // FreeModularSandbox
                {
                    int uMod = w.SpawnUnit(Team.Blue, "模块化测试战车",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.HeavyWheels, EngineModuleId.TurboDiesel, TurretWeaponModuleId.ApdsCannon, ArmorPresetId.CompositeIFV),
                        FixVec2.FromInts(-10, 0), Fix32.Zero);
                    w.SpawnUnit(Team.Blue, "待命抢修后勤车",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.UtilityTruckHull, MobilityModuleId.WideTracks, EngineModuleId.HeavyTurbine, TurretWeaponModuleId.LogisticsCrane, ArmorPresetId.HeavyRHA),
                        FixVec2.FromInts(-22, -16), Fix32.Zero);
                    int dummy1 = w.SpawnUnit(Team.Red, "靶标:复合装甲车",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.MediumHull, MobilityModuleId.HeavyWheels, EngineModuleId.TurboDiesel, TurretWeaponModuleId.None, ArmorPresetId.CompositeIFV),
                        FixVec2.FromInts(48, -14), Fix32.Pi);
                    int dummy2 = w.SpawnUnit(Team.Red, "靶标:反光聚合物车",
                        VehicleBlueprint.CreatePreset(ChassisModuleId.ReconDronePod, MobilityModuleId.BipedalLegs, EngineModuleId.CompactElectric, TurretWeaponModuleId.None, ArmorPresetId.ReflectivePolymer),
                        FixVec2.FromInts(48, 14), Fix32.Pi);
                    w.SetTargetUnit(uMod, dummy1);
                    break;
                }
            }

            w.LastStateHash = w.ComputeStateHash();
            return w;
        }
    }
}
