using System;

namespace Dwd.SimCore
{
    public enum OceanScenarioId : byte
    {
        TyphoonWaveSeakeeping = 0,
        AmphibiousBeachAssault = 1,
        LayeredBridgeAndCollapse = 2,
        DamBreachDynamicFlood = 3,
        CarrierDynamicDeckOps = 4,
        WaterspoutAndLeviathan = 5,
        FreeOceanSandbox = 6
    }

    public static class OceanScenarioFactory
    {
        public static string GetScenarioTitle(OceanScenarioId id)
        {
            switch (id)
            {
                case OceanScenarioId.TyphoonWaveSeakeeping: return "1.台风巨浪耐波";
                case OceanScenarioId.AmphibiousBeachAssault: return "2.两栖抢滩登陆";
                case OceanScenarioId.LayeredBridgeAndCollapse: return "3.双层舟桥塌桥";
                case OceanScenarioId.DamBreachDynamicFlood: return "4.大坝溃决改道";
                case OceanScenarioId.CarrierDynamicDeckOps: return "5.航母动态弹射";
                case OceanScenarioId.WaterspoutAndLeviathan: return "6.海龙卷与巨型海怪";
                default: return "7.自由海况沙盘";
            }
        }

        public static OceanWorld CreateScenario(OceanScenarioId id, SeaState? overrideSeaState = null)
        {
            var tf = new CoastalTerrainField();

            if (id == OceanScenarioId.LayeredBridgeAndCollapse)
                tf.BuildCoastalShoreline(withNavigationChannel: true, withValleyAndDam: false);
            else if (id == OceanScenarioId.DamBreachDynamicFlood)
                tf.BuildCoastalShoreline(withNavigationChannel: false, withValleyAndDam: true);
            else
                tf.BuildCoastalShoreline(withNavigationChannel: false, withValleyAndDam: false);

            switch (id)
            {
                case OceanScenarioId.TyphoonWaveSeakeeping:
                    tf.CurrentSeaState = overrideSeaState ?? SeaState.Typhoon12;
                    break;
                case OceanScenarioId.AmphibiousBeachAssault:
                case OceanScenarioId.CarrierDynamicDeckOps:
                case OceanScenarioId.WaterspoutAndLeviathan:
                    tf.CurrentSeaState = overrideSeaState ?? SeaState.ModerateSwell;
                    break;
                default:
                    tf.CurrentSeaState = overrideSeaState ?? SeaState.Calm;
                    break;
            }

            var w = new OceanWorld(tf);

            switch (id)
            {
                case OceanScenarioId.TyphoonWaveSeakeeping:
                {
                    w.AutoSpawnTyphoonBreakers = 1;
                    // Massive 17.5m rogue wave rising smoothly out of the sea toward Blue Destroyer -> barrel curl -> slam!
                    w.SpawnBreakingWave(FixVec2.FromInts(-68, -4), new FixVec2(Fix32.One, Fix32.Zero),
                        Fix32.FromInt(74), Fix32.FromMilli(17500), startAgeTicks: 16, maxAgeTicks: 220);

                    // #0 Blue Missile Destroyer facing West (-X) into the rising & curling rogue wave!
                    int ddBlue = w.SpawnUnit(Team.Blue, OceanUnitKind.MissileDestroyer, "蓝方导弹驱逐舰",
                        FixVec2.FromInts(-16, -6), Fix32.Pi);
                    // #1 Tiny 4t Fast USV -> rolls past stability limit in Typhoon12 & capsizes!
                    int usv = w.SpawnUnit(Team.Blue, OceanUnitKind.FastUsv, "轻型高速侦察艇",
                        FixVec2.FromInts(-44, 14), Fix32.Zero);
                    w.SetMoveGoal(usv, FixVec2.FromInts(-18, 14));
                    // #2 Red Destroyer further east across storm crests
                    int ddRed = w.SpawnUnit(Team.Red, OceanUnitKind.MissileDestroyer, "红方导弹驱逐舰",
                        FixVec2.FromInts(18, -14), Fix32.Pi);
                    w.SetTargetUnit(ddBlue, ddRed);
                    w.SetTargetUnit(ddRed, ddBlue);
                    // #3 Ground Effect Craft cruising at 4.2m -> hits Typhoon crest!
                    int ekr = w.SpawnUnit(Team.Blue, OceanUnitKind.GroundEffectCraft, "掠海地效翼机",
                        FixVec2.FromInts(-72, 24), Fix32.Zero);
                    w.SetMoveGoal(ekr, FixVec2.FromInts(-10, 24));
                    break;
                }

                case OceanScenarioId.AmphibiousBeachAssault:
                {
                    // #0, #1 Amphibious IFVs swimming from deep sea (-52m) through surf onto dry beach (+42m)
                    int ifv1 = w.SpawnUnit(Team.Blue, OceanUnitKind.AmphibiousIfv, "两栖突击步战1",
                        FixVec2.FromInts(-52, -16), Fix32.Zero);
                    w.SetMoveGoal(ifv1, FixVec2.FromInts(44, -16));

                    int ifv2 = w.SpawnUnit(Team.Blue, OceanUnitKind.AmphibiousIfv, "两栖突击步战2",
                        FixVec2.FromInts(-46, 0), Fix32.Zero);
                    w.SetMoveGoal(ifv2, FixVec2.FromInts(44, 0));

                    // #2 Land MBT starting on beach (+24m) ordered into 1.1m shallow surf (+6m) -> swell wave crests flood > 1.6m limit!
                    int mbt = w.SpawnUnit(Team.Red, OceanUnitKind.MainBattleTank, "常规主战(涉水限)",
                        FixVec2.FromInts(24, 18), Fix32.Pi);
                    w.SetMoveGoal(mbt, FixVec2.FromInts(6, 18));
                    break;
                }

                case OceanScenarioId.LayeredBridgeAndCollapse:
                {
                    // Unbuilt MLC-40 pontoon bridge spanning coastal navigation channel X in [16, 44], Z in [-5, 5], Deck=+4.8m
                    int bId = tf.AddBridge(Fix32.FromInt(16), Fix32.FromInt(-5), Fix32.FromInt(44), Fix32.FromInt(5),
                        deckElevMm: 4800, maxLoadTons: 40, built: false, isPontoon: true);

                    // #0 Bridge Engineer rushes to west abutment (X=14) and deploys pontoon bridge
                    int eng = w.SpawnUnit(Team.Blue, OceanUnitKind.BridgeEngineer, "工兵舟桥工程车",
                        FixVec2.FromInts(4, -6), Fix32.Zero);
                    w.Units[eng].DeployBridgeId = bId;
                    w.SetMoveGoal(eng, FixVec2.FromInts(14, -6));

                    // #1 Patrol Gunboat (AirDraft=3.2m < 4.8m clearance) sails South->North UNDER the bridge!
                    int gunboat = w.SpawnUnit(Team.Blue, OceanUnitKind.PatrolGunboat, "桥下巡逻艇",
                        FixVec2.FromInts(30, -48), Fix32.HalfPi);
                    w.SetMoveGoal(gunboat, FixVec2.FromInts(30, 48));

                    // #2 Lightweight 22t IFV crosses OVER (22t <= 40t) cleanly once engineer opens bridge
                    int ifv = w.SpawnUnit(Team.Blue, OceanUnitKind.AmphibiousIfv, "过桥轻甲步战(22t)",
                        FixVec2.FromInts(-6, 0), Fix32.Zero);
                    w.SetMoveGoal(ifv, FixVec2.FromInts(64, 0));

                    // #3 68t SuperHeavyTank reaches MLC-40 bridge at t~4.5s -> overloads and collapses!
                    int sht = w.SpawnUnit(Team.Red, OceanUnitKind.SuperHeavyTank, "68t超重坦克(压桥)",
                        FixVec2.FromInts(-14, 1), Fix32.Zero);
                    w.SetMoveGoal(sht, FixVec2.FromInts(64, 1));

                    // #4 Trailing SupplyTruck arrives at t~7.2s after collapse -> halts safely at broken bridgehead!
                    int truck = w.SpawnUnit(Team.Blue, OceanUnitKind.SupplyTruck, "后勤补给车(停靠)",
                        FixVec2.FromInts(-74, 0), Fix32.Zero);
                    w.SetMoveGoal(truck, FixVec2.FromInts(64, 0));
                    break;
                }

                case OceanScenarioId.DamBreachDynamicFlood:
                {
                    w.DamBreachAtTick = 20;

                    // #0 SupplyTruck already deep in low valley -> gets flooded & stalls when dam breaches!
                    int trkIn = w.SpawnUnit(Team.Red, OceanUnitKind.SupplyTruck, "谷底卡车(被淹)",
                        FixVec2.FromInts(42, 2), Fix32.Zero);
                    w.SetMoveGoal(trkIn, FixVec2.FromInts(80, 0));

                    // #1 SupplyTruck starting near dam corner (14, -24) heading to East Depot (80, 0) ->
                    // BFS sees valley flood at t~2s and dynamically reroutes via southern HighRidge!
                    int trkDetour = w.SpawnUnit(Team.Blue, OceanUnitKind.SupplyTruck, "迂回高地补给车",
                        FixVec2.FromInts(14, -24), Fix32.Zero);
                    w.SetMoveGoal(trkDetour, FixVec2.FromInts(80, 0));

                    // #2 Amphibious IFV in valley -> switches to buoyancy and swims straight through floodwater!
                    int ifvValley = w.SpawnUnit(Team.Blue, OceanUnitKind.AmphibiousIfv, "谷底两栖步战",
                        FixVec2.FromInts(28, 10), Fix32.Zero);
                    w.SetMoveGoal(ifvValley, FixVec2.FromInts(80, 10));
                    break;
                }

                case OceanScenarioId.CarrierDynamicDeckOps:
                {
                    // #0 Carrier moving east through 2.2m moderate swell (pitching & rolling dynamically)
                    int cv = w.SpawnUnit(Team.Blue, OceanUnitKind.AircraftCarrier, "航空母舰旗舰",
                        FixVec2.FromInts(-42, 0), Fix32.Zero);
                    w.SetMoveGoal(cv, FixVec2.FromInts(12, 0));

                    // #1..#3 Docked fighters locked to carrier 3D deck transform; #1 launches when roll <= 8.5 deg
                    int f1 = w.SpawnDockedFighter(Team.Blue, cv, "1号舰载机(待弹射)", Fix32.FromInt(6), Fix32.FromInt(-2));
                    w.SpawnDockedFighter(Team.Blue, cv, "2号舰载机(停机)", Fix32.FromInt(-4), Fix32.FromInt(4));
                    w.SpawnDockedFighter(Team.Blue, cv, "3号舰载机(停机)", Fix32.FromInt(-12), Fix32.FromInt(-3));
                    w.RequestCarrierLaunch(f1);
                    w.SetMoveGoal(f1, FixVec2.FromInts(78, 0));
                    break;
                }

                case OceanScenarioId.WaterspoutAndLeviathan:
                {
                    // Swirling Waterspout in NW basin reshaping waves into deep eye + 7.2m eyewall spiral
                    w.SpawnWaterspout(FixVec2.FromInts(-68, 26), new FixVec2(Fix32.FromMilli(2000), Fix32.FromMilli(-700)));
                    // Giant Sea Leviathan surging east across center sea, breaching -> slamming a +7.5m tsunami ring!
                    w.SpawnSeaMonster(FixVec2.FromInts(-38, -6), Fix32.FromMilli(120), SeaMonsterPhase.SurfaceSurge, 38);

                    // #0 MissileDestroyer in NE basin riding Leviathan tsunami swells
                    int dd = w.SpawnUnit(Team.Blue, OceanUnitKind.MissileDestroyer, "抗浪导弹驱逐舰",
                        FixVec2.FromInts(-26, 20), Fix32.Pi);
                    w.SetMoveGoal(dd, FixVec2.FromInts(-48, 16));

                    // #1 Fast 4t USV right beside Waterspout eyewall -> pulled in & capsized naturally!
                    int usv = w.SpawnUnit(Team.Blue, OceanUnitKind.FastUsv, "警戒无人侦察艇",
                        FixVec2.FromInts(-56, 26), Fix32.Zero);
                    w.SetMoveGoal(usv, FixVec2.FromInts(-66, 26));

                    // #2 PatrolGunboat in SE basin facing Leviathan tsunami ring
                    int gb = w.SpawnUnit(Team.Red, OceanUnitKind.PatrolGunboat, "海怪海域巡逻艇",
                        FixVec2.FromInts(-18, -28), Fix32.Pi);
                    w.SetMoveGoal(gb, FixVec2.FromInts(-46, -24));

                    // #3 Heavy AircraftCarrier in SW deep water clear of monster tail
                    int cv = w.SpawnUnit(Team.Blue, OceanUnitKind.AircraftCarrier, "远洋机动航母",
                        FixVec2.FromInts(-76, -40), Fix32.Zero);
                    w.SetMoveGoal(cv, FixVec2.FromInts(-56, -40));
                    break;
                }

                default: // FreeOceanSandbox
                {
                    int bId = tf.AddBridge(Fix32.FromInt(26), Fix32.FromInt(-5), Fix32.FromInt(46), Fix32.FromInt(5),
                        deckElevMm: 4800, maxLoadTons: 40, built: true, isPontoon: true);

                    int cv = w.SpawnUnit(Team.Blue, OceanUnitKind.AircraftCarrier, "沙盘航空母舰",
                        FixVec2.FromInts(-52, -18), Fix32.Zero);
                    w.SpawnDockedFighter(Team.Blue, cv, "甲板待命战机", Fix32.FromInt(6), Fix32.FromInt(-2));
                    w.SpawnUnit(Team.Blue, OceanUnitKind.MissileDestroyer, "沙盘导弹驱逐舰",
                        FixVec2.FromInts(-34, 16), Fix32.Zero);
                    w.SpawnUnit(Team.Blue, OceanUnitKind.AmphibiousIfv, "沙盘两栖步战车",
                        FixVec2.FromInts(-18, -4), Fix32.Zero);
                    w.SpawnUnit(Team.Blue, OceanUnitKind.SuperHeavyTank, "68t重型试验车",
                        FixVec2.FromInts(24, 4), Fix32.Zero);
                    int _ = bId;
                    break;
                }
            }

            w.LastStateHash = w.ComputeStateHash();
            return w;
        }
    }
}
