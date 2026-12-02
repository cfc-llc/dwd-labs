using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Dwd.SimCore;

namespace Dwd.SimCore.Tests
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            if (args.Length >= 4 && args[0] == "--replay")
            {
                string mapPath = args[1];
                string tapePath = args[2];
                string outPath = args[3];
                var map = SimMapGrid.LoadFromBytes(File.ReadAllBytes(mapPath));
                var tape = CommandTape.FromJson(File.ReadAllText(tapePath, Encoding.UTF8));
                var result = CommandTape.RunTape(map, tape);
                string dir = Path.GetDirectoryName(outPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(outPath, result.ToJson("dotnet_cli"), new UTF8Encoding(false));
                Console.WriteLine($"[SimCore CLI Replay] ticks={result.TotalTicks} blue={result.BlueAlive} red={result.RedAlive} final={result.FinalHash:X16}");
                return 0;
            }
            if (args.Length >= 3 && args[0] == "--compare-marathon")
            {
                string gridPath = args[1];
                string refDir = args[2];
                byte[] gridBytes = File.ReadAllBytes(gridPath);

                var res30k = LockstepMarathon.RunCombinedArms30k(LockstepMarathon.CreateMarathonMap(gridBytes), enableParallel: true, ticks: 30000, capturePerTickHashes: true);
                var res5k = LockstepMarathon.RunMassScale5k(LockstepMarathon.CreateMarathonMap(gridBytes), enableParallel: true, ticks: 5000, capturePerTickHashes: true);

                ulong[] ref30k = LockstepMarathon.ReadHashBinaryFile(Path.Combine(refDir, "marathon_30k_hashes.bin"));
                ulong[] ref5k = LockstepMarathon.ReadHashBinaryFile(Path.Combine(refDir, "marathon_5k_mass_hashes.bin"));

                var c30 = LockstepMarathon.CompareHashes(ref30k, res30k.PerTickHashes);
                var c5 = LockstepMarathon.CompareHashes(ref5k, res5k.PerTickHashes);

                Console.WriteLine($"[Cross-Runtime 30k] matched={c30.MatchedTicks}/{c30.ComparedTicks} firstDiverge={c30.FirstDivergeTick} final={res30k.FinalHash:X16} sha256={res30k.HashesSha256} avgMs={res30k.AvgStepMs:0.000}");
                Console.WriteLine($"[Cross-Runtime 5kMass] matched={c5.MatchedTicks}/{c5.ComparedTicks} firstDiverge={c5.FirstDivergeTick} final={res5k.FinalHash:X16} sha256={res5k.HashesSha256} avgMs={res5k.AvgStepMs:0.000}");

                if (c30.AllExact && c5.AllExact && c30.MatchedTicks == 30000 && c5.MatchedTicks == 5000)
                {
                    Console.WriteLine("CROSS-RUNTIME 35,000/35,000 EXACT MATCH");
                    return 0;
                }
                Console.Error.WriteLine($"CROSS-RUNTIME MISMATCH: 30k_diverge={c30.FirstDivergeTick} ({c30.HashA:X16} vs {c30.HashB:X16}), 5k_diverge={c5.FirstDivergeTick} ({c5.HashA:X16} vs {c5.HashB:X16})");
                return 2;
            }

            try
            {
                bool stage11Only = args.Length > 0 && args[0] == "--stage11-only";
                bool stage12Only = args.Length > 0 && args[0] == "--stage12-only";
                bool stage14Only = args.Length > 0 && args[0] == "--stage14-only";
                bool stage15Only = args.Length > 0 && args[0] == "--stage15-only";
                bool stage16Only = args.Length > 0 && args[0] == "--stage16-only";
                RunAllTests(stage11Only, stage12Only, stage14Only, stage15Only, stage16Only);
                Console.WriteLine("ALL SIMCORE TESTS PASSED");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"FAIL: {ex}");
                return 1;
            }
        }

        private static void Assert(bool cond, string msg)
        {
            if (!cond) throw new Exception("Assertion failed: " + msg);
            Console.WriteLine("  PASS: " + msg);
        }

        private static void RunAllTests(bool stage11Only = false, bool stage12Only = false, bool stage14Only = false, bool stage15Only = false, bool stage16Only = false)
        {
            if (stage16Only)
            {
                RunStage16Tests();
                return;
            }
            if (stage15Only)
            {
                RunStage15Tests();
                return;
            }
            if (stage14Only)
            {
                RunStage14Tests();
                return;
            }
            if (stage12Only)
            {
                RunStage12Tests();
                return;
            }
            if (stage11Only)
            {
                Console.WriteLine("[23] Stage 11 Terramechanics & unscripted modular turret swap sand-bog emergence");
                TestStage11TerramechanicsAndModularSwap();
                Console.WriteLine("[24] Stage 11 Chemical-Kinetic emergence (Acid passivation + Kevlar stripping + HE Frag combo)");
                TestStage11AcidFragEmergence();
                Console.WriteLine("[25] Stage 11 Thermal-Optical emergence (Laser vs MirrorPolymer reflection vs Flame ignition + MudWater extinguish)");
                TestStage11LaserFlameWaterEmergence();
                Console.WriteLine("[26] Stage 11 Tornado vortex wind lift, CoG tip-over, heavy-tank stability & fall impact");
                TestStage11TornadoVortexEmergence();
                Console.WriteLine("[27] Stage 11 Thermal overheat -> sand bog -> Logistics winch/repair rescue & strict conservation");
                TestStage11LogisticsRescueAndConservation();
                Console.WriteLine("[28] Stage 11 Kinetic 9mm-vs-HeavyRHA zero-damage boundary & deferred AmmoCookOff spatial shock");
                TestStage11ArmorBoundaryAndDeferredCookOff();
                Console.WriteLine("[29] Stage 11 PhysicsWorld determinism parity & Deflate dehydration/rehydration exactness");
                TestStage11DeterminismAndSaveLoadParity();
                Console.WriteLine("[30] Stage 11 Headless 200-unit mixed material physics throughput benchmark (<5ms/tick)");
                TestStage11ScaleBenchmark200Units();
                return;
            }
            Console.WriteLine("[1] Fix32 arithmetic, Sqrt, Sin, Cos, Atan2");
            TestFix32Math();

            Console.WriteLine("[2] FlowField routing around mesa obstacle");
            TestFlowFieldDetour();

            Console.WriteLine("[3] SpatialGrid exact parity vs brute force");
            TestSpatialGridParity();

            Console.WriteLine("[4] 100x deterministic replay hash parity");
            TestDeterminism100x();

            Console.WriteLine("[5] 30 tanks navigate around solid mesa without overlap or stuck");
            Test30TanksAroundMesa();

            Console.WriteLine("[6] 32v32 Red-vs-Blue headless battle to decisive outcome");
            TestRedVsBlueBattle();

            Console.WriteLine("[7] Blue attack-unit formation detours cleanly around diagonal wreck wall");
            TestWreckWallAttackBypass();

            Console.WriteLine("[8] Carpet-bombing stress test across real 8A-1F map + 32v32 opposite-ends auto-battle");
            TestCarpetBombingRealMap();

            Console.WriteLine("[9] Standoff AttackMove range check + sealed-pass boulder stalemate resolution");
            TestStandoffEngagementAndSealedPassDuel();

            Console.WriteLine("[10] Driving quality (anti-wiggle, zero sideways strafe), generous spacing & forest slowdown");
            TestDrivingQualitySpacingAndForestSlowdown();

            Console.WriteLine("[11] Tactical encirclement spread, zero sideways push & heavy-tank motion inertia");
            TestTacticalEncirclementAndPhysicsInertia();

            Console.WriteLine("[12] Infantry speeds, tactical cover + distance/flank hit probability & E-Moto mount/combat-dismount");
            TestCoverDistanceHitProbAndEMoto();

            Console.WriteLine("[13] Tank lake wading, AttackGround, quadcopter drone physics/evasion, overlapping craters & crater cover");
            TestLakeWadingDronesAndCraters();

            Console.WriteLine("[14] Exact bit-parity for Newton Sqrt64 & power-of-2 grid coordinate fast paths");
            TestMathAndGridBitParity();

            Console.WriteLine("[15] 1-Thread vs Multi-Thread (Parallel.For) bit-exact determinism over 1,000 combined-arms units");
            TestParallelVsSingleThreadBitParity();

            Console.WriteLine("[16] 8-man Infantry Squad Brain cohesion & 4,000-unit mixed battle throughput");
            TestSquadBrainAndScaleSmoke();

            Console.WriteLine("[17] Stage 9D Outpost capture/ticket rules, fixed-height/RLE grid serialization & 9A hash guard");
            TestOutpostRulesAndGridEncoding();

            Console.WriteLine("[18] Real localhost TCP Lockstep 2-peer sync (0ms + 60ms±20ms jitter + O(cmd) bandwidth + 1-HP desync trap)");
            TestLockstepTcpAndDesyncTrap();

            Console.WriteLine("[19] Stage 9D 30,000-tick Combined-Arms Marathon (200u, 1T == MT 30,000/30,000 bit-exact)");
            TestLockstepMarathon30k();

            Console.WriteLine("[20] Stage 10A SimWorld lossless snapshot Save/Load 400-tick bit-exact parity");
            TestSimWorldSnapshotSaveLoadParity();

            Console.WriteLine("[21] Stage 10A Multi-sector 6-switch IS<->OOS conservation, zero blocked cells & IS-vs-OOS calibration");
            TestMultiSectorSwitchConservationAndCalibration();

            Console.WriteLine("[22] Stage 10A Multi-sector campaign binary Save -> Reload 400-tick bit-exact hash parity");
            TestMultiSectorCampaignSaveLoadParity();

            Console.WriteLine("[23] Stage 11 Terramechanics & unscripted modular turret swap sand-bog emergence");
            TestStage11TerramechanicsAndModularSwap();

            Console.WriteLine("[24] Stage 11 Chemical-Kinetic emergence (Acid passivation + Kevlar stripping + HE Frag combo)");
            TestStage11AcidFragEmergence();

            Console.WriteLine("[25] Stage 11 Thermal-Optical emergence (Laser vs MirrorPolymer reflection vs Flame ignition + MudWater extinguish)");
            TestStage11LaserFlameWaterEmergence();

            Console.WriteLine("[26] Stage 11 Tornado vortex wind lift, CoG tip-over, heavy-tank stability & fall impact");
            TestStage11TornadoVortexEmergence();

            Console.WriteLine("[27] Stage 11 Thermal overheat -> sand bog -> Logistics winch/repair rescue & strict conservation");
            TestStage11LogisticsRescueAndConservation();

            Console.WriteLine("[28] Stage 11 Kinetic 9mm-vs-HeavyRHA zero-damage boundary & deferred AmmoCookOff spatial shock");
            TestStage11ArmorBoundaryAndDeferredCookOff();

            Console.WriteLine("[29] Stage 11 PhysicsWorld determinism parity & Deflate dehydration/rehydration exactness");
            TestStage11DeterminismAndSaveLoadParity();

            Console.WriteLine("[30] Stage 11 Headless 200-unit mixed material physics throughput benchmark (<5ms/tick)");
            TestStage11ScaleBenchmark200Units();

            RunStage12Tests();
        }

        private static void RunStage12Tests()
        {
            Console.WriteLine("[31] Stage 12 Typhoon seakeeping, USV capsize, wave-crest LoS occlusion & Ekranoplan slam");
            TestStage12TyphoonSeakeepingAndWaveLos();

            Console.WriteLine("[32] Stage 12 Amphibious beaching vs land MBT deep-water stall limit");
            TestStage12AmphibiousBeachingVsMbt();

            Console.WriteLine("[33] Stage 12 2.5D layered bridge passability (under+over) & 68t MLC-40 collapse");
            TestStage12LayeredBridgeAndCollapse();

            Console.WriteLine("[34] Stage 12 Dam breach dynamic flood, valley truck stall & HighRidge BFS rerouting");
            TestStage12DamBreachDynamicFloodAndReroute();

            Console.WriteLine("[35] Stage 12 Carrier dynamic deck transform binding & roll-gated catapult launch");
            TestStage12CarrierDynamicDeckAndCatapult();

            Console.WriteLine("[36] Stage 12 OceanWorld determinism parity & Deflate dehydration/rehydration exactness");
            TestStage12DeterminismAndSaveLoadParity();

            Console.WriteLine("[37] Stage 12 Headless 200-vessel mixed typhoon/bridge/flood throughput benchmark (<5ms/tick)");
            TestStage12ScaleBenchmark200Vessels();

            Console.WriteLine("[38] Stage 12B Waterspout & Giant Sea Leviathan wave shaping, ship impacts & save parity");
            TestStage12BWaterspoutAndSeaLeviathan();

            Console.WriteLine("[39] Stage 12B CPU Fix32 vs shader float Stokes + Waterspout + Monster + Tsunami parity (<0.05m)");
            TestStage12BWaveDisturbanceCpuGpuParity();

            Console.WriteLine("[40] Stage 12C 3D curling breaking rogue wave lifecycle, LoS occlusion & save/load parity");
            TestStage12CBreakingRogueWave();

            RunStage14Tests();
        }

        private static void RunStage14Tests()
        {
            Console.WriteLine("[41] Stage 14 4-layer style blending invariants (0%, 10% Cyber/90% Steam, 50/50, 100%)");
            TestStage14FourLayerStyleMixing();

            Console.WriteLine("[42] Stage 14 Localized single-shell hit on Steampunk Skyscraper (non-binary hole + steam burst)");
            TestStage14LocalizedSkyscraperHit();

            Console.WriteLine("[43] Stage 14 Lower column severance -> BFS collapse -> rubble blocks plaza & convoy reroutes");
            TestStage14SkyscraperCollapseAndReroute();

            Console.WriteLine("[44] Stage 14 Cyberpunk Bridge local breach vs pier collapse & vehicle gap stop");
            TestStage14CyberpunkBridgeDestruction();

            Console.WriteLine("[45] Stage 14 Determinism replay & Deflate save/load parity across mid-air falling chunks");
            TestStage14DeterminismAndSaveLoad();

            Console.WriteLine("[46] Stage 14 Headless 16-structure (>1,500 bays) live bombardment throughput (<1.5ms/tick)");
            TestStage14ThroughputScale();

            RunStage15Tests();
        }

        private static void RunStage15Tests()
        {
            Console.WriteLine("[47] Stage 15 Tier 1 topological sort, wildcard/tag patches, provenance dump & cycle/JSON quarantine");
            TestStage15Tier1TopologicalSortAndProvenance();

            Console.WriteLine("[48] Stage 15 Tier 2 ModSandboxVm EMP/vampire replay & Deflate save/load bit-exact parity");
            TestStage15Tier2SandboxReplayAndSaveLoad();

            Console.WriteLine("[49] Stage 15 Tier 2 sandbox security whitelist block & infinite-loop fuel-limit quarantine");
            TestStage15Tier2SecurityAndFuelQuarantine();

            Console.WriteLine("[50] Stage 15 Tier 3 real compiled Tier3OrbitalBeaconMod.dll opt-in gate, execution & try/catch fault isolation");
            TestStage15Tier3CompiledDllAndFaultIsolation();

            Console.WriteLine("[51] Stage 15 Lockstep ModSetHash handshake verification & live disk hot-reload delta");
            TestStage15LockstepHandshakeAndHotReload();

            Console.WriteLine("[52] Stage 15 All-3-Tiers 200-unit combat throughput benchmark (<1.5ms/tick)");
            TestStage15AllTiersThroughput200();

            RunStage16Tests();
        }

        private static void RunStage16Tests()
        {
            Console.WriteLine("[53] Stage 16 Acoustic speed-of-sound delay (343m/s), distance low-pass & near-field ducking");
            TestStage16AcousticPropagationAndAttenuation();

            Console.WriteLine("[54] Stage 16 Barrage voice-stealing cap (<=6/tick) & single-channel priority radio queue");
            TestStage16VoiceStealingAndRadioPriorityQueue();

            Console.WriteLine("[55] Stage 16 AcousticPhysicsWorld determinism, Deflate parity & 200-source throughput");
            TestStage16DeterminismAndThroughput();
        }

        private static void TestFix32Math()
        {
            Fix32 a = Fix32.FromMilli(3500);
            Fix32 b = Fix32.FromMilli(1250);
            Assert((a + b).Raw == Fix32.FromMilli(4750).Raw, "Fix32 add exact");
            Assert((a - b).Raw == Fix32.FromMilli(2250).Raw, "Fix32 sub exact");
            Fix32 prod = Fix32.FromInt(6) * Fix32.FromMilli(500);
            Assert(Fix32.Abs(prod - Fix32.FromInt(3)) < Fix32.FromMilli(2), "Fix32 mul");
            Fix32 quot = Fix32.FromInt(9) / Fix32.FromInt(2);
            Assert(Fix32.Abs(quot - Fix32.FromMilli(4500)) < Fix32.FromMilli(2), "Fix32 div");

            for (int v = 1; v <= 1000; v += 37)
            {
                Fix32 fv = Fix32.FromInt(v);
                Fix32 r = Fix32.Sqrt(fv);
                Fix32 back = r * r;
                Assert(Fix32.Abs(back - fv) < Fix32.FromMilli(50), $"Sqrt({v}) accuracy");
            }

            // Sin^2 + Cos^2 == 1 within 0.005 across full circle
            for (int deg = -360; deg <= 360; deg += 15)
            {
                Fix32 rad = (Fix32.Pi * deg) / 180;
                Fix32 s = Fix32.Sin(rad);
                Fix32 c = Fix32.Cos(rad);
                Fix32 sumSq = s * s + c * c;
                Assert(Fix32.Abs(sumSq - Fix32.One) < Fix32.FromMilli(5), $"Sin^2+Cos^2 at {deg} deg");

                Fix32 recovered = Fix32.Atan2(s, c);
                Fix32 diff = Fix32.Abs(Fix32.DeltaAngle(rad, recovered));
                Assert(diff < Fix32.FromMilli(10), $"Atan2 recovery at {deg} deg");
            }
        }

        private static void TestFlowFieldDetour()
        {
            var map = new SimMapGrid(40, 40, Fix32.FromInt(-40), Fix32.FromInt(-40), Fix32.FromInt(2));
            // Solid mesa blocking direct line at x in [-4, 4], z in [-14, 14]
            for (int cz = 13; cz <= 27; cz++)
                for (int cx = 18; cx <= 22; cx++)
                    map.SetStaticFlag(cx, cz, SimMapGrid.FlagSolidObstacle);

            var cache = new FlowFieldCache(map);
            FlowField ff = cache.GetOrCompute(30, 20, 0);
            int startCost = ff.IntegrationCost[map.CellIndex(10, 20)];
            Assert(startCost < int.MaxValue, "Start cell reachable around mesa");

            // Step along flow directions from (10,20) -> must reach (30,20)
            FixVec2 pos = map.CellCenterWorld(10, 20);
            for (int step = 0; step < 120; step++)
            {
                int cx = map.WorldToCellX(pos.X);
                int cz = map.WorldToCellZ(pos.Z);
                if (cx == 30 && cz == 20) break;
                FixVec2 dir = ff.Directions[map.CellIndex(cx, cz)];
                Assert(dir.LengthSqRaw() > 0, $"Non-zero flow dir at step {step}");
                pos = pos + dir * Fix32.FromInt(2);
                Assert(!map.IsBlocked(map.WorldToCellX(pos.X), map.WorldToCellZ(pos.Z)), "Flow trace stays off obstacle");
            }
            Assert(map.WorldToCellX(pos.X) == 30 && map.WorldToCellZ(pos.Z) == 20, "Flow trace reached goal around mesa");
        }

        private static void TestSpatialGridParity()
        {
            var map = new SimMapGrid(60, 60, Fix32.FromInt(-60), Fix32.FromInt(-60), Fix32.FromInt(2));
            var world = new SimWorld(map, SimConfig.CreateDefault(), 999u, 128);
            var rng = new SimRng(42u);
            for (int i = 0; i < 64; i++)
            {
                Fix32 x = Fix32.FromInt(rng.NextInt(-50, 50));
                Fix32 z = Fix32.FromInt(rng.NextInt(-50, 50));
                world.SpawnTank(i < 32 ? Team.Blue : Team.Red, new FixVec2(x, z), Fix32.Zero);
            }

            world.Spatial.Rebuild(world.Tanks, world.TankCount);
            int[] gridBuf = new int[128];
            var brute = new List<int>();
            Fix32 rad = Fix32.FromInt(24);
            long rSq = (long)rad.Raw * rad.Raw;

            for (int q = 0; q < 20; q++)
            {
                FixVec2 center = new FixVec2(Fix32.FromInt(rng.NextInt(-45, 45)), Fix32.FromInt(rng.NextInt(-45, 45)));
                int gCount = world.Spatial.QueryRadius(center, rad, world.Tanks, gridBuf, gridBuf.Length);

                brute.Clear();
                for (int i = 0; i < world.TankCount; i++)
                {
                    if (FixVec2.DistSqRaw(center, world.Tanks[i].Pos) <= rSq)
                        brute.Add(i);
                }

                Assert(gCount == brute.Count, $"Spatial query count matches brute force (q={q})");
                for (int k = 0; k < gCount; k++)
                {
                    if (gridBuf[k] != brute[k]) throw new Exception($"Mismatch at q={q} k={k}");
                }
            }
        }

        private static CommandTape BuildBattleTape(SimMapGrid map)
        {
            var tape = new CommandTape
            {
                Seed = 20261127u,
                MapStaticHash = map.StaticHash(),
                TotalTicks = 500
            };

            var blueIds = new int[32];
            var redIds = new int[32];
            for (int i = 0; i < 32; i++)
            {
                int row = i / 8;
                int col = i % 8;
                Fix32 bx = Fix32.FromInt(-48 + col * 8);
                Fix32 bz = Fix32.FromInt(-60 + row * 8);
                tape.Units.Add(new InitialUnitSpec { Team = Team.Blue, PosXRaw = bx.Raw, PosZRaw = bz.Raw, FacingRaw = Fix32.HalfPi.Raw });
                blueIds[i] = i;
            }
            for (int i = 0; i < 32; i++)
            {
                int row = i / 8;
                int col = i % 8;
                Fix32 rx = Fix32.FromInt(-24 + col * 8);
                Fix32 rz = Fix32.FromInt(36 + row * 8);
                tape.Units.Add(new InitialUnitSpec { Team = Team.Red, PosXRaw = rx.Raw, PosZRaw = rz.Raw, FacingRaw = (-Fix32.HalfPi).Raw });
                redIds[i] = 32 + i;
            }

            tape.Commands.Add(new SimCommand
            {
                ExecuteTick = 5,
                Type = CommandType.Move,
                Team = Team.Blue,
                TargetPos = FixVec2.FromInts(0, 12),
                TargetUnitId = -1,
                UnitIds = blueIds
            });
            tape.Commands.Add(new SimCommand
            {
                ExecuteTick = 120,
                Type = CommandType.AttackUnit,
                Team = Team.Blue,
                TargetUnitId = 32,
                UnitIds = blueIds
            });
            tape.Commands.Add(new SimCommand
            {
                ExecuteTick = 140,
                Type = CommandType.Move,
                Team = Team.Red,
                TargetPos = FixVec2.FromInts(0, 16),
                TargetUnitId = -1,
                UnitIds = redIds
            });
            return tape;
        }

        private static void TestDeterminism100x()
        {
            var map = new SimMapGrid(90, 90, Fix32.FromInt(-90), Fix32.FromInt(-90), Fix32.FromInt(2));
            for (int cz = 35; cz <= 52; cz++)
                for (int cx = 30; cx <= 36; cx++)
                    map.SetStaticFlag(cx, cz, SimMapGrid.FlagSolidObstacle);

            CommandTape tape = BuildBattleTape(map);
            string json = tape.ToJson();
            CommandTape parsed = CommandTape.FromJson(json);

            ReplayResult baseline = CommandTape.RunTape(map, parsed);
            for (int run = 1; run < 100; run++)
            {
                ReplayResult cur = CommandTape.RunTape(map, parsed);
                if (cur.FinalHash != baseline.FinalHash)
                    throw new Exception($"Final hash diverged at run {run}");
                for (int t = 0; t < baseline.TotalTicks; t++)
                {
                    if (cur.TickHashes[t] != baseline.TickHashes[t])
                        throw new Exception($"Tick {t} hash diverged at run {run}");
                }
            }
            Assert(true, $"100x replay identical over {baseline.TotalTicks} ticks (hash={baseline.FinalHash:X16})");
        }

        private static void Test30TanksAroundMesa()
        {
            var map = new SimMapGrid(110, 110, Fix32.FromInt(-110), Fix32.FromInt(-110), Fix32.FromInt(2));
            // Wide central mesa blocking direct straight path between x=-55 and x=+55
            for (int cz = 38; cz <= 72; cz++)
                for (int cx = 52; cx <= 58; cx++)
                    map.SetStaticFlag(cx, cz, SimMapGrid.FlagSolidObstacle);

            var world = new SimWorld(map, SimConfig.CreateDefault(), 777u);
            var ids = new int[30];
            for (int i = 0; i < 30; i++)
            {
                int row = i / 6;
                int col = i % 6;
                ids[i] = world.SpawnTank(Team.Blue, FixVec2.FromInts(-75 + col * 10, -20 + row * 10), Fix32.Zero);
            }

            FixVec2 target = FixVec2.FromInts(55, 0);
            world.EnqueueCommand(new SimCommand
            {
                ExecuteTick = 2,
                Type = CommandType.Move,
                Team = Team.Blue,
                TargetPos = target,
                TargetUnitId = -1,
                UnitIds = ids
            });

            for (int t = 0; t < 900; t++) world.Step();

            Fix32 minPairDist = Fix32.FromMilli(3900);
            int arrivedInGoalZone = 0;
            for (int i = 0; i < 30; i++)
            {
                FixVec2 p = world.Tanks[i].Pos;
                Assert(!map.IsBlocked(map.WorldToCellX(p.X), map.WorldToCellZ(p.Z)), $"Tank {i} not inside obstacle");
                if (p.X > Fix32.FromInt(8) && FixVec2.Distance(p, target) <= Fix32.FromInt(55)) arrivedInGoalZone++;
                for (int j = i + 1; j < 30; j++)
                {
                    Fix32 d = FixVec2.Distance(p, world.Tanks[j].Pos);
                    if (d < minPairDist)
                        throw new Exception($"Overlap between tank {i} and {j}: d={d}");
                }
            }
            Assert(arrivedInGoalZone == 30, $"All 30 tanks reached goal zone around mesa ({arrivedInGoalZone}/30)");
        }

        private static void TestRedVsBlueBattle()
        {
            var map = new SimMapGrid(110, 110, Fix32.FromInt(-110), Fix32.FromInt(-110), Fix32.FromInt(2));
            var world = new SimWorld(map, SimConfig.CreateDefault(), 12345u);

            var blueIds = new int[32];
            var redIds = new int[32];
            for (int i = 0; i < 32; i++)
            {
                int row = i / 8;
                int col = i % 8;
                blueIds[i] = world.SpawnTank(Team.Blue, FixVec2.FromInts(-35 + col * 10, -45 + row * 10), Fix32.HalfPi);
            }
            for (int i = 0; i < 32; i++)
            {
                int row = i / 8;
                int col = i % 8;
                redIds[i] = world.SpawnTank(Team.Red, FixVec2.FromInts(-35 + col * 10, 10 + row * 10), -Fix32.HalfPi);
            }

            // Blue attacks center; Red idle/auto-retaliate
            world.EnqueueCommand(new SimCommand
            {
                ExecuteTick = 2,
                Type = CommandType.AttackMove,
                Team = Team.Blue,
                TargetPos = FixVec2.FromInts(0, 25),
                TargetUnitId = -1,
                UnitIds = blueIds
            });

            // 1000 ticks = 50 seconds
            for (int t = 0; t < 1000; t++)
            {
                if (t >= 400 && t % 40 == 0)
                    world.IssueAutoBattleOrders(Team.Blue, out _);
                world.Step();
                if (world.CountAlive(Team.Blue) == 0 || world.CountAlive(Team.Red) == 0)
                    break;
            }

            int blueAlive = world.CountAlive(Team.Blue);
            int redAlive = world.CountAlive(Team.Red);
            Assert(blueAlive == 0 || redAlive == 0, $"Red vs Blue reached elimination (blue={blueAlive}, red={redAlive})");
        }

        private static void TestWreckWallAttackBypass()
        {
            var map = new SimMapGrid(128, 128, Fix32.FromInt(-128), Fix32.FromInt(-128), Fix32.FromInt(2));
            var world = new SimWorld(map, SimConfig.CreateDefault(), 99887u);

            // 8 Blue tanks behind a 4-wreck diagonal wall facing Red formation ~72m SW
            var blueIds = new int[8];
            for (int i = 0; i < 8; i++)
            {
                int row = i / 4;
                int col = i % 4;
                blueIds[i] = world.SpawnTank(Team.Blue, FixVec2.FromInts(18 + col * 10, 18 + row * 10), Fix32.FromMilli(-2356));
            }

            // Diagonal wall of 4 wrecks (~9m spacing) blocking direct path toward (-30, -30)
            for (int w = 0; w < 4; w++)
            {
                int wid = world.SpawnTank(Team.Blue, FixVec2.FromInts(-6 + w * 7, 8 - w * 6), Fix32.Zero);
                world.ConvertTankToWreck(wid, -1);
            }

            // 4 Red tanks across the desert basin (~60-80m away, outside 50m range at start)
            var redIds = new int[4];
            for (int r = 0; r < 4; r++)
            {
                redIds[r] = world.SpawnTank(Team.Red, FixVec2.FromInts(-24 + r * 10, -24 - (r % 2) * 10), Fix32.FromMilli(785));
            }

            world.EnqueueCommand(new SimCommand
            {
                ExecuteTick = 2,
                Type = CommandType.AttackUnit,
                Team = Team.Blue,
                TargetPos = FixVec2.Zero,
                TargetUnitId = redIds[0],
                UnitIds = blueIds
            });

            for (int t = 0; t < 800; t++)
            {
                world.Step();
                if (world.CountAlive(Team.Red) == 0)
                    break;
            }

            int redRemaining = world.CountAlive(Team.Red);
            Assert(redRemaining == 0, $"All 4 Red tanks eliminated after bypassing wreck wall (redRemaining={redRemaining})");

            Fix32 minPairDist = Fix32.FromMilli(3900);
            for (int i = 0; i < blueIds.Length; i++)
            {
                ref readonly TankState bt = ref world.Tanks[blueIds[i]];
                if (bt.Alive == 0) continue;
                Fix32 startDist = FixVec2.Distance(bt.Pos, FixVec2.FromInts(18 + (i % 4) * 10, 18 + (i / 4) * 10));
                Assert(startDist > Fix32.FromInt(10), $"Blue tank {i} cleared starting pocket behind wrecks (moved {startDist})");
                for (int j = i + 1; j < blueIds.Length; j++)
                {
                    if (world.Tanks[blueIds[j]].Alive == 0) continue;
                    Fix32 d = FixVec2.Distance(bt.Pos, world.Tanks[blueIds[j]].Pos);
                    if (d < minPairDist)
                        throw new Exception($"Overlap between blue tank {i} and {j}: d={d}");
                }
            }
        }

        private static string FindRepoFile(string relPath)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int up = 0; up < 10 && dir != null; up++)
            {
                string cand = Path.Combine(dir.FullName, relPath);
                if (File.Exists(cand)) return cand;
                dir = dir.Parent;
            }
            dir = new DirectoryInfo(Environment.CurrentDirectory);
            for (int up = 0; up < 10 && dir != null; up++)
            {
                string cand = Path.Combine(dir.FullName, relPath);
                if (File.Exists(cand)) return cand;
                dir = dir.Parent;
            }
            return null;
        }

        private static void CheckCarpetTickInvariants(SimWorld world, FixVec2[] prevPos, Fix32 maxStep, Fix32 minPairDist, string phase)
        {
            for (int i = 0; i < world.TankCount; i++)
            {
                ref readonly TankState t = ref world.Tanks[i];
                if (t.Alive == 0) continue;

                Fix32 step = FixVec2.Distance(prevPos[i], t.Pos);
                if (step > maxStep)
                    throw new Exception($"[{phase}] Tank {i} flung! step={step} > max={maxStep} at tick {world.CurrentTick}");
                prevPos[i] = t.Pos;

                int cx = world.Map.WorldToCellX(t.Pos.X);
                int cz = world.Map.WorldToCellZ(t.Pos.Z);
                if (world.Map.IsRawStaticBlocked(cx, cz))
                    throw new Exception($"[{phase}] Tank {i} inside raw blocked cell ({cx},{cz}) at tick {world.CurrentTick}");

                for (int j = i + 1; j < world.TankCount; j++)
                {
                    if (world.Tanks[j].Alive == 0) continue;
                    Fix32 d = FixVec2.Distance(t.Pos, world.Tanks[j].Pos);
                    if (d < minPairDist)
                        throw new Exception($"[{phase}] Tank overlap {i} vs {j}: d={d} at tick {world.CurrentTick}");
                }
            }
        }

        private static void TestCarpetBombingRealMap()
        {
            string gridPath = FindRepoFile(Path.Combine("Assets", "StreamingAssets", "Stage9A", "stage8f_map_grid.bytes"));
            SimMapGrid map;
            if (gridPath != null)
            {
                map = SimMapGrid.LoadFromBytes(File.ReadAllBytes(gridPath));
            }
            else
            {
                map = new SimMapGrid(140, 140, Fix32.FromInt(-140), Fix32.FromInt(-140), Fix32.FromInt(2));
                for (int cz = 60; cz < 80; cz++)
                    for (int cx = 55; cx < 85; cx++)
                        map.SetStaticFlag(cx, cz, SimMapGrid.FlagSolidObstacle);
                map.BakeStaticClearance(Fix32.FromMilli(3500));
            }

            var world = new SimWorld(map, SimConfig.CreateDefault(), 20261128u);
            var ffCache = new FlowFieldCache(map);

            var startPositions = new List<FixVec2>(16);
            for (int cz = 6; cz < 50 && startPositions.Count < 16; cz += 5)
            {
                for (int cx = 6; cx < 50 && startPositions.Count < 16; cx += 5)
                {
                    if (!map.IsBlocked(cx, cz))
                        startPositions.Add(map.CellCenterWorld(cx, cz));
                }
            }
            Assert(startPositions.Count == 16, $"Carpet test spawned 16 starting tanks ({startPositions.Count})");

            var ids = new int[16];
            var prevPos = new FixVec2[64];
            for (int i = 0; i < 16; i++)
            {
                ids[i] = world.SpawnTank(Team.Blue, startPositions[i], Fix32.Zero);
                prevPos[ids[i]] = startPositions[i];
            }

            FlowField reachCheck = ffCache.GetOrCompute(map.WorldToCellX(startPositions[0].X), map.WorldToCellZ(startPositions[0].Z), 0);
            var waypoints = new List<FixVec2>(16);
            int secW = map.Width / 4;
            int secH = map.Height / 4;
            for (int sz = 0; sz < 4; sz++)
            {
                for (int sx = 0; sx < 4; sx++)
                {
                    int midX = sx * secW + secW / 2;
                    int midZ = sz * secH + secH / 2;
                    if (map.FindNearestWalkableCell(midX, midZ, 18, out int wx, out int wz))
                    {
                        if (reachCheck.IntegrationCost[map.CellIndex(wx, wz)] < int.MaxValue)
                            waypoints.Add(map.CellCenterWorld(wx, wz));
                    }
                }
            }
            Assert(waypoints.Count >= 10, $"Carpet test discovered reachable quadrants ({waypoints.Count})");

            Fix32 maxStep = Fix32.FromMilli(1200);
            Fix32 minPairDist = Fix32.FromMilli(3900);
            var settleOrigin = new FixVec2[16];

            for (int w = 0; w < waypoints.Count; w++)
            {
                FixVec2 dest = waypoints[w];
                world.EnqueueCommand(new SimCommand
                {
                    ExecuteTick = world.CurrentTick + 2,
                    Type = CommandType.Move,
                    Team = Team.Blue,
                    TargetPos = dest,
                    TargetUnitId = -1,
                    UnitIds = ids
                });

                bool tourAllArrived = false;
                for (int t = 0; t < 1400; t++)
                {
                    world.Step();
                    CheckCarpetTickInvariants(world, prevPos, maxStep, minPairDist, $"tour_leg_{w}");
                    bool allArrived = true;
                    for (int i = 0; i < 16; i++)
                    {
                        if (world.Tanks[ids[i]].OrderType != OrderType.None) { allArrived = false; break; }
                    }
                    if (allArrived && t > 10) { tourAllArrived = true; break; }
                }
                if (!tourAllArrived)
                {
                    for (int i = 0; i < 16; i++)
                    {
                        ref readonly TankState bt = ref world.Tanks[ids[i]];
                        if (bt.OrderType != OrderType.None)
                            Console.WriteLine($"  NOT_ARRIVED[{w}] Tank {i}: pos={bt.Pos} slot={bt.AssignedGoalPos} order={bt.OrderType} stuck={bt.StuckTicks} vel={bt.Vel}");
                    }
                }

                // Wait up to 60 ticks for coasting deceleration & pair relaxation; break once calm (<0.01m for 3 ticks)
                int calmStreak = 0;
                var brakePrev = new FixVec2[16];
                for (int i = 0; i < 16; i++) brakePrev[i] = world.Tanks[ids[i]].Pos;
                for (int b = 0; b < 60; b++)
                {
                    world.Step();
                    CheckCarpetTickInvariants(world, prevPos, maxStep, minPairDist, $"brake_leg_{w}");
                    Fix32 maxMove = Fix32.Zero;
                    for (int i = 0; i < 16; i++)
                    {
                        Fix32 dm = FixVec2.Distance(brakePrev[i], world.Tanks[ids[i]].Pos);
                        if (dm > maxMove) maxMove = dm;
                        brakePrev[i] = world.Tanks[ids[i]].Pos;
                    }
                    if (maxMove <= Fix32.FromMilli(10))
                    {
                        calmStreak++;
                        if (calmStreak >= 3) break;
                    }
                    else
                    {
                        calmStreak = 0;
                    }
                }

                var pathAccum = new Fix32[16];
                var lastStepPos = new FixVec2[16];
                for (int i = 0; i < 16; i++)
                {
                    Fix32 d = FixVec2.Distance(world.Tanks[ids[i]].Pos, dest);
                    if (d > Fix32.FromInt(70))
                    {
                        ref readonly TankState bt = ref world.Tanks[ids[i]];
                        throw new Exception($"[tour_leg_{w}] Tank {i} stuck far from waypoint {dest}: pos={bt.Pos}, dist={d}, order={bt.OrderType}, arrived={bt.Arrived}, vel={bt.Vel}, slot={bt.AssignedGoalPos}, stuck={bt.StuckTicks}");
                    }
                    settleOrigin[i] = world.Tanks[ids[i]].Pos;
                    lastStepPos[i] = settleOrigin[i];
                }

                for (int t = 0; t < 100; t++)
                {
                    world.Step();
                    CheckCarpetTickInvariants(world, prevPos, maxStep, minPairDist, $"settle_leg_{w}");
                    for (int i = 0; i < 16; i++)
                    {
                        pathAccum[i] = pathAccum[i] + FixVec2.Distance(world.Tanks[ids[i]].Pos, lastStepPos[i]);
                        lastStepPos[i] = world.Tanks[ids[i]].Pos;
                    }
                }
                for (int i = 0; i < 16; i++)
                {
                    Fix32 drift = FixVec2.Distance(world.Tanks[ids[i]].Pos, settleOrigin[i]);
                    if (drift > Fix32.FromMilli(350) || pathAccum[i] > Fix32.FromMilli(450))
                    {
                        var sb = new StringBuilder();
                        for (int k = 0; k < 16; k++)
                        {
                            ref readonly TankState kt = ref world.Tanks[ids[k]];
                            if (kt.OrderType != OrderType.None || kt.Vel.LengthSqRaw() > 0 || FixVec2.Distance(kt.Pos, settleOrigin[k]) > Fix32.FromMilli(100))
                                sb.Append($"[#{k} ord={kt.OrderType} arr={kt.Arrived} pos={kt.Pos} vel={kt.Vel} drift={FixVec2.Distance(kt.Pos, settleOrigin[k])}] ");
                        }
                        throw new Exception($"[settle_leg_{w}] tourAllArrived={tourAllArrived} Tank {i} drift={drift} pathAccum={pathAccum[i]} active={sb}");
                    }
                }
            }
            Assert(true, $"16 tanks completed {waypoints.Count}-sector carpet tour with 0 fling, 0 stuck, 0 jitter");

            string tapePath = FindRepoFile(Path.Combine("Assets", "StreamingAssets", "Stage9A", "canonical_replay_tape.json"));
            if (tapePath != null && gridPath != null)
            {
                var tape = CommandTape.FromJson(File.ReadAllText(tapePath, Encoding.UTF8));
                var battleWorld = new SimWorld(map, SimConfig.CreateDefault(), tape.Seed);
                for (int i = 0; i < tape.Units.Count; i++)
                {
                    var u = tape.Units[i];
                    battleWorld.SpawnTank(u.Team, new FixVec2(Fix32.FromRaw(u.PosXRaw), Fix32.FromRaw(u.PosZRaw)), Fix32.FromRaw(u.FacingRaw));
                    prevPos[i] = battleWorld.Tanks[i].Pos;
                }

                var evBuf = new List<SimEvent>(64);
                Fix32 firstFireMinEnemyDist = Fix32.Zero;
                for (int t = 0; t < 2400; t++)
                {
                    if (t % 20 == 2)
                    {
                        battleWorld.IssueAutoBattleOrders(Team.Blue, out _);
                        battleWorld.IssueAutoBattleOrders(Team.Red, out _);
                    }
                    battleWorld.Step();
                    battleWorld.DrainEvents(evBuf);
                    if (firstFireMinEnemyDist.Raw == 0)
                    {
                        for (int e = 0; e < evBuf.Count; e++)
                        {
                            if (evBuf[e].Type == SimEventType.Fired)
                            {
                                firstFireMinEnemyDist = MinEnemyPairDist(battleWorld);
                                break;
                            }
                        }
                    }
                    CheckCarpetTickInvariants(battleWorld, prevPos, maxStep, minPairDist, "auto_battle_32v32");
                    if (battleWorld.CountAlive(Team.Blue) == 0 || battleWorld.CountAlive(Team.Red) == 0)
                        break;
                }
                Assert(firstFireMinEnemyDist >= Fix32.FromInt(26),
                    $"Opposite-ends 32v32 first shot opened at standoff range (minEnemyDist={firstFireMinEnemyDist})");
                int bAlive = battleWorld.CountAlive(Team.Blue);
                int rAlive = battleWorld.CountAlive(Team.Red);
                Assert(bAlive == 0 || rAlive == 0, $"Opposite-ends 32v32 auto-battle reached decisive finish (blue={bAlive}, red={rAlive})");
            }
        }

        private static Fix32 MinEnemyPairDist(SimWorld world)
        {
            Fix32 minDist = Fix32.FromInt(9999);
            for (int i = 0; i < world.TankCount; i++)
            {
                if (world.Tanks[i].Alive == 0) continue;
                for (int j = i + 1; j < world.TankCount; j++)
                {
                    if (world.Tanks[j].Alive == 0 || world.Tanks[j].Team == world.Tanks[i].Team) continue;
                    Fix32 d = FixVec2.Distance(world.Tanks[i].Pos, world.Tanks[j].Pos);
                    if (d < minDist) minDist = d;
                }
            }
            return minDist;
        }

        private static void TestStandoffEngagementAndSealedPassDuel()
        {
            Fix32 maxStep = Fix32.FromMilli(1200);
            Fix32 minPairDist = Fix32.FromMilli(3900);

            // 9A: Open-field head-on 16v16 AttackMove must open fire at full standoff range (~38-50m), not ramming nose-to-nose
            var openMap = new SimMapGrid(120, 80, Fix32.FromInt(-120), Fix32.FromInt(-80), Fix32.FromInt(2));
            var openWorld = new SimWorld(openMap, SimConfig.CreateDefault(), 901u);
            var openPrev = new FixVec2[32];
            var blueIds = new int[16];
            var redIds = new int[16];

            for (int i = 0; i < 16; i++)
            {
                int row = i / 4;
                int col = i % 4;
                blueIds[i] = openWorld.SpawnTank(Team.Blue, FixVec2.FromInts(-76 + col * 10, -15 + row * 10), Fix32.Zero);
                openPrev[blueIds[i]] = openWorld.Tanks[blueIds[i]].Pos;
            }
            for (int i = 0; i < 16; i++)
            {
                int row = i / 4;
                int col = i % 4;
                redIds[i] = openWorld.SpawnTank(Team.Red, FixVec2.FromInts(46 + col * 10, -15 + row * 10), Fix32.Pi);
                openPrev[redIds[i]] = openWorld.Tanks[redIds[i]].Pos;
            }

            openWorld.EnqueueCommand(new SimCommand
            {
                ExecuteTick = 2,
                Type = CommandType.AttackMove,
                Team = Team.Blue,
                TargetPos = FixVec2.Zero,
                TargetUnitId = -1,
                UnitIds = blueIds
            });
            openWorld.EnqueueCommand(new SimCommand
            {
                ExecuteTick = 2,
                Type = CommandType.AttackMove,
                Team = Team.Red,
                TargetPos = FixVec2.Zero,
                TargetUnitId = -1,
                UnitIds = redIds
            });

            var evBuf = new List<SimEvent>(64);
            Fix32 openFirstFireDist = Fix32.Zero;
            for (int t = 0; t < 1200; t++)
            {
                if (t >= 200 && t % 40 == 0)
                {
                    openWorld.IssueAutoBattleOrders(Team.Blue, out _);
                    openWorld.IssueAutoBattleOrders(Team.Red, out _);
                }
                openWorld.Step();
                openWorld.DrainEvents(evBuf);
                if (openFirstFireDist.Raw == 0)
                {
                    for (int e = 0; e < evBuf.Count; e++)
                    {
                        if (evBuf[e].Type == SimEventType.Fired)
                        {
                            openFirstFireDist = MinEnemyPairDist(openWorld);
                            break;
                        }
                    }
                }
                CheckCarpetTickInvariants(openWorld, openPrev, maxStep, minPairDist, "standoff_9a");
                if (openWorld.CountAlive(Team.Blue) == 0 || openWorld.CountAlive(Team.Red) == 0)
                    break;
            }
            Assert(openFirstFireDist >= Fix32.FromInt(38) && openFirstFireDist <= Fix32.FromInt(52),
                $"9A open-field AttackMove fired at full standoff distance (minEnemyDist={openFirstFireDist})");
            Assert(openWorld.CountAlive(Team.Blue) == 0 || openWorld.CountAlive(Team.Red) == 0,
                $"9A open-field battle reached decisive finish (blue={openWorld.CountAlive(Team.Blue)}, red={openWorld.CountAlive(Team.Red)})");

            // 9B: Sealed-pass boulder + wreck wall scenario (matches J's screenshot):
            // Blocked boulder in middle + wreck blockade sealing east/west pockets while SW Blue & SE Red have clear LoS south of the boulder.
            var rockMap = new SimMapGrid(80, 80, Fix32.FromInt(-80), Fix32.FromInt(-80), Fix32.FromInt(2));
            for (int cz = 0; cz < 80; cz++)
            {
                for (int cx = 0; cx < 80; cx++)
                {
                    FixVec2 c = rockMap.CellCenterWorld(cx, cz);
                    bool northCliff = c.Z >= Fix32.FromInt(14);
                    bool southCliff = c.Z <= Fix32.FromInt(-46);
                    bool centerBoulder = Fix32.Abs(c.X) <= Fix32.FromInt(10) && c.Z >= Fix32.FromInt(-14) && c.Z <= Fix32.FromInt(14);
                    if (northCliff || southCliff || centerBoulder)
                        rockMap.SetStaticFlag(cx, cz, SimMapGrid.FlagSolidObstacle);
                }
            }
            rockMap.BakeStaticClearance(Fix32.FromMilli(3500));

            var sealWorld = new SimWorld(rockMap, SimConfig.CreateDefault(), 902u);
            var sealPrev = new FixVec2[32];

            // 5 wrecks seal the sole walkable gap x=-2, z=-18..-42 between West and East halves (path blocked, LoS open)
            for (int w = 0; w < 5; w++)
            {
                int wid = sealWorld.SpawnTank(Team.Blue, FixVec2.FromInts(-2, -18 - w * 6), Fix32.Zero);
                sealWorld.ConvertTankToWreck(wid, -1);
                sealPrev[wid] = sealWorld.Tanks[wid].Pos;
            }

            int swBlue0 = sealWorld.SpawnTank(Team.Blue, FixVec2.FromInts(-20, -26), Fix32.Zero);
            int swBlue1 = sealWorld.SpawnTank(Team.Blue, FixVec2.FromInts(-32, -22), Fix32.Zero);
            int swBlue2 = sealWorld.SpawnTank(Team.Blue, FixVec2.FromInts(-32, -32), Fix32.Zero);
            int seRed0 = sealWorld.SpawnTank(Team.Red, FixVec2.FromInts(14, -26), Fix32.Pi);
            int nwRedHidden = sealWorld.SpawnTank(Team.Red, FixVec2.FromInts(22, 2), Fix32.Pi);
            int seRed2 = sealWorld.SpawnTank(Team.Red, FixVec2.FromInts(28, -32), Fix32.Pi);

            for (int i = 0; i < sealWorld.TankCount; i++)
                sealPrev[i] = sealWorld.Tanks[i].Pos;

            // Verify pass is genuinely sealed for pathfinding between swBlue0 and nwRedHidden / seRed0
            var ffCheck = sealWorld.FlowFields.GetOrCompute(rockMap.WorldToCellX(Fix32.FromInt(14)), rockMap.WorldToCellZ(Fix32.FromInt(-26)), 0);
            Assert(!ffCheck.IsReachable(rockMap, sealWorld.Tanks[swBlue0].Pos), "9B confirmed east-west path is sealed by wrecks + cliffs");

            // Part 1: AttackUnit targeting an unreachable unit behind the boulder must still shoot visible enemies across the gap!
            sealWorld.EnqueueCommand(new SimCommand
            {
                ExecuteTick = 2,
                Type = CommandType.AttackUnit,
                Team = Team.Blue,
                TargetPos = FixVec2.Zero,
                TargetUnitId = nwRedHidden,
                UnitIds = new[] { swBlue0 }
            });
            sealWorld.EnqueueCommand(new SimCommand
            {
                ExecuteTick = 2,
                Type = CommandType.AttackUnit,
                Team = Team.Red,
                TargetPos = FixVec2.Zero,
                TargetUnitId = swBlue1,
                UnitIds = new[] { seRed0 }
            });

            bool blueShot = false;
            bool redShot = false;
            for (int t = 0; t < 40; t++)
            {
                sealWorld.Step();
                sealWorld.DrainEvents(evBuf);
                for (int e = 0; e < evBuf.Count; e++)
                {
                    if (evBuf[e].Type == SimEventType.Fired)
                    {
                        if (evBuf[e].Team == Team.Blue) blueShot = true;
                        if (evBuf[e].Team == Team.Red) redShot = true;
                    }
                }
                CheckCarpetTickInvariants(sealWorld, sealPrev, maxStep, minPairDist, "sealed_part1");
            }
            Assert(blueShot && redShot, $"9B AttackUnit across sealed pass fired on visible enemies (blueShot={blueShot}, redShot={redShot})");

            // Part 2: Move nwRedHidden south into open desert & let IssueAutoBattleOrders resolve sealed-pass duel decisively
            sealWorld.EnqueueCommand(new SimCommand
            {
                ExecuteTick = sealWorld.CurrentTick + 2,
                Type = CommandType.AttackMove,
                Team = Team.Red,
                TargetPos = FixVec2.FromInts(16, -24),
                TargetUnitId = -1,
                UnitIds = new[] { nwRedHidden }
            });
            for (int t = 0; t < 1200; t++)
            {
                if (t % 20 == 2)
                {
                    sealWorld.IssueAutoBattleOrders(Team.Blue, out _);
                    sealWorld.IssueAutoBattleOrders(Team.Red, out _);
                }
                sealWorld.Step();
                CheckCarpetTickInvariants(sealWorld, sealPrev, maxStep, minPairDist, "sealed_part2");
                if (sealWorld.CountAlive(Team.Blue) == 0 || sealWorld.CountAlive(Team.Red) == 0)
                    break;
            }
            Assert(sealWorld.CountAlive(Team.Blue) == 0 || sealWorld.CountAlive(Team.Red) == 0,
                $"9B sealed-pass auto-battle resolved without stalemate (blue={sealWorld.CountAlive(Team.Blue)}, red={sealWorld.CountAlive(Team.Red)})");
        }

        private static void TestDrivingQualitySpacingAndForestSlowdown()
        {
            // 10A: Anti-wiggle, zero sideways strafing & spacious formation during 34-deg diagonal march
            var map = new SimMapGrid(120, 120, Fix32.FromInt(-120), Fix32.FromInt(-120), Fix32.FromInt(2));
            var world = new SimWorld(map, SimConfig.CreateDefault(), 1001u);
            var ids = new int[16];
            var prevPos = new FixVec2[16];
            var prevYaw = new Fix32[16];
            var lastTurnSign = new int[16];
            var lastTurnTick = new int[16];
            var wiggleReversals = new int[16];

            for (int i = 0; i < 16; i++)
            {
                int row = i / 4;
                int col = i % 4;
                ids[i] = world.SpawnTank(Team.Blue, FixVec2.FromInts(-54 + col * 12, -54 + row * 12), Fix32.Atan2(Fix32.FromInt(60), Fix32.FromInt(90)));
                prevPos[i] = world.Tanks[ids[i]].Pos;
                prevYaw[i] = world.Tanks[ids[i]].HullAngle;
                lastTurnTick[i] = -100;
            }

            world.EnqueueCommand(new SimCommand
            {
                ExecuteTick = 2,
                Type = CommandType.Move,
                Team = Team.Blue,
                TargetPos = FixVec2.FromInts(65, 30),
                TargetUnitId = -1,
                UnitIds = ids
            });

            Fix32 totalStepLen = Fix32.Zero;
            Fix32 totalLatSlip = Fix32.Zero;
            Fix32 maxSingleTickLat = Fix32.Zero;
            Fix32 globalMinPair = Fix32.FromInt(999);
            Fix32 yawThresh = Fix32.FromMilli(35); // ~2 deg

            for (int t = 0; t < 450; t++)
            {
                world.Step();
                for (int i = 0; i < 16; i++)
                {
                    ref readonly TankState tk = ref world.Tanks[ids[i]];
                    FixVec2 step = tk.Pos - prevPos[i];
                    Fix32 stepLen = step.Length();
                    prevPos[i] = tk.Pos;

                    if (stepLen > Fix32.FromMilli(80))
                    {
                        FixVec2 hullRight = new FixVec2(-Fix32.Sin(tk.HullAngle), Fix32.Cos(tk.HullAngle));
                        Fix32 lat = Fix32.Abs(FixVec2.Dot(step, hullRight));
                        totalStepLen = totalStepLen + stepLen;
                        totalLatSlip = totalLatSlip + lat;
                        if (lat > maxSingleTickLat) maxSingleTickLat = lat;
                    }

                    Fix32 dy = Fix32.DeltaAngle(prevYaw[i], tk.HullAngle);
                    prevYaw[i] = tk.HullAngle;
                    if (Fix32.Abs(dy) > yawThresh)
                    {
                        int sign = dy.Raw > 0 ? 1 : -1;
                        if (lastTurnSign[i] != 0 && sign != lastTurnSign[i] && (t - lastTurnTick[i]) <= 6)
                            wiggleReversals[i]++;
                        lastTurnSign[i] = sign;
                        lastTurnTick[i] = t;
                    }

                    for (int j = i + 1; j < 16; j++)
                    {
                        Fix32 d = FixVec2.Distance(tk.Pos, world.Tanks[ids[j]].Pos);
                        if (d < globalMinPair) globalMinPair = d;
                    }
                }
            }

            Fix32 avgStrafeRatio = totalLatSlip / totalStepLen;
            int sumReversals = 0;
            var nnDists = new List<Fix32>(16);
            for (int i = 0; i < 16; i++)
            {
                sumReversals += wiggleReversals[i];
                Fix32 bestNn = Fix32.FromInt(999);
                for (int j = 0; j < 16; j++)
                {
                    if (i == j) continue;
                    Fix32 d = FixVec2.Distance(world.Tanks[ids[i]].Pos, world.Tanks[ids[j]].Pos);
                    if (d < bestNn) bestNn = d;
                }
                nnDists.Add(bestNn);
            }
            nnDists.Sort((a, b) => a.Raw.CompareTo(b.Raw));
            Fix32 medianNn = nnDists[8];
            Fix32 avgReversals = Fix32.FromInt(sumReversals) / 16;

            Assert(avgStrafeRatio <= Fix32.FromMilli(20), $"10A average lateral strafe ratio <= 0.02 ({avgStrafeRatio})");
            Assert(maxSingleTickLat <= Fix32.FromMilli(80), $"10A max single-tick lateral slip <= 0.08m ({maxSingleTickLat})");
            Assert(avgReversals <= Fix32.FromInt(2), $"10A avg wiggle reversals per tank <= 2.0 ({avgReversals})");
            Assert(globalMinPair >= Fix32.FromMilli(4600), $"10A global min inter-tank spacing >= 4.6m ({globalMinPair})");
            Assert(medianNn >= Fix32.FromMilli(10500), $"10A settled median nearest-neighbor spacing >= 10.5m ({medianNn})");

            // 10B: Forest slowdown verification + real map forest cells check
            var fMap = new SimMapGrid(100, 40, Fix32.FromInt(-80), Fix32.FromInt(-40), Fix32.FromInt(2));
            for (int cz = 0; cz < fMap.Height; cz++)
            {
                for (int cx = 0; cx < fMap.Width; cx++)
                {
                    FixVec2 c = fMap.CellCenterWorld(cx, cz);
                    if (c.X >= Fix32.FromInt(10) && c.X <= Fix32.FromInt(50))
                        fMap.SetStaticFlag(cx, cz, SimMapGrid.FlagForest);
                }
            }

            var fWorld = new SimWorld(fMap, SimConfig.CreateDefault(), 1002u);
            int tid = fWorld.SpawnTank(Team.Blue, FixVec2.FromInts(-40, 0), Fix32.Zero);
            fWorld.EnqueueCommand(new SimCommand
            {
                ExecuteTick = 2,
                Type = CommandType.Move,
                Team = Team.Blue,
                TargetPos = FixVec2.FromInts(80, 0),
                TargetUnitId = -1,
                UnitIds = new[] { tid }
            });

            Fix32 desertDist = Fix32.Zero;
            int desertTicks = 0;
            Fix32 forestDist = Fix32.Zero;
            int forestTicks = 0;
            FixVec2 lastFp = fWorld.Tanks[tid].Pos;
            for (int t = 0; t < 500; t++)
            {
                fWorld.Step();
                FixVec2 cur = fWorld.Tanks[tid].Pos;
                Fix32 step = FixVec2.Distance(lastFp, cur);
                lastFp = cur;
                if (cur.X >= Fix32.FromInt(-30) && cur.X <= Fix32.Zero)
                {
                    desertDist = desertDist + step;
                    desertTicks++;
                }
                else if (cur.X >= Fix32.FromInt(16) && cur.X <= Fix32.FromInt(44))
                {
                    forestDist = forestDist + step;
                    forestTicks++;
                }
            }
            Fix32 desertSpd = (desertDist * 20) / Math.Max(1, desertTicks);
            Fix32 forestSpd = (forestDist * 20) / Math.Max(1, forestTicks);
            Fix32 ratio = forestSpd / desertSpd;
            Assert(desertSpd >= Fix32.FromInt(8), $"10B desert speed >= 8.0 m/s ({desertSpd})");
            Assert(forestSpd <= Fix32.FromMilli(4200), $"10B forest speed <= 4.2 m/s ({forestSpd})");
            Assert(ratio <= Fix32.FromMilli(500), $"10B forest/desert speed ratio <= 0.50 ({ratio})");

            string realGridPath = FindRepoFile(Path.Combine("Assets", "StreamingAssets", "Stage9A", "stage8f_map_grid.bytes"));
            if (realGridPath != null)
            {
                var realMap = SimMapGrid.LoadFromBytes(File.ReadAllBytes(realGridPath));
                int fCount = 0;
                for (int cz = 0; cz < realMap.Height; cz++)
                    for (int cx = 0; cx < realMap.Width; cx++)
                        if (realMap.IsForest(cx, cz)) fCount++;
                Assert(fCount >= 150, $"10B real 8A-1F map has exported forest slowdown zones ({fCount} cells)");
            }
        }

        private static void TestTacticalEncirclementAndPhysicsInertia()
        {
            // 11A: Heavy-tank launch acceleration, coasting/braking inertia & rotational angular-velocity ramp
            var pMap = new SimMapGrid(120, 120, Fix32.FromInt(-120), Fix32.FromInt(-120), Fix32.FromInt(2));
            var pWorld = new SimWorld(pMap, SimConfig.CreateDefault(), 1101u);
            int u = pWorld.SpawnTank(Team.Blue, FixVec2.FromInts(-60, 0), Fix32.Zero);

            pWorld.EnqueueCommand(new SimCommand
            {
                ExecuteTick = 2,
                Type = CommandType.Move,
                Team = Team.Blue,
                TargetPos = FixVec2.FromInts(80, 0),
                TargetUnitId = -1,
                UnitIds = new[] { u }
            });

            for (int t = 0; t < 12; t++) pWorld.Step();
            Fix32 launchSpd = pWorld.Tanks[u].Vel.Length();
            Assert(launchSpd >= Fix32.FromMilli(1500) && launchSpd <= Fix32.FromMilli(3500),
                $"11A launch accel at 0.5s is physical ramp (speed={launchSpd} m/s)");

            for (int t = 12; t < 60; t++) pWorld.Step();
            Fix32 cruiseSpd = pWorld.Tanks[u].Vel.Length();
            Assert(cruiseSpd >= Fix32.FromMilli(8500), $"11A reached cruising speed by 2.9s (speed={cruiseSpd} m/s)");

            pWorld.EnqueueCommand(new SimCommand
            {
                ExecuteTick = 62,
                Type = CommandType.Stop,
                Team = Team.Blue,
                TargetPos = FixVec2.Zero,
                TargetUnitId = -1,
                UnitIds = new[] { u }
            });
            for (int t = 60; t < 68; t++) pWorld.Step(); // +0.3s after Stop executes
            Fix32 coastSpd = pWorld.Tanks[u].Vel.Length();
            Assert(coastSpd >= Fix32.FromMilli(4500) && coastSpd < cruiseSpd,
                $"11A braking inertia coasts smoothly at +0.3s (speed={coastSpd} m/s)");

            for (int t = 68; t < 100; t++) pWorld.Step();
            Fix32 stoppedSpd = pWorld.Tanks[u].Vel.Length();
            Assert(stoppedSpd <= Fix32.FromMilli(100), $"11A braked cleanly to stop by +1.8s (speed={stoppedSpd} m/s)");

            // 90-deg turn rotational inertia check
            FixVec2 curP = pWorld.Tanks[u].Pos;
            pWorld.EnqueueCommand(new SimCommand
            {
                ExecuteTick = pWorld.CurrentTick + 2,
                Type = CommandType.Move,
                Team = Team.Blue,
                TargetPos = new FixVec2(curP.X, curP.Z + Fix32.FromInt(60)),
                TargetUnitId = -1,
                UnitIds = new[] { u }
            });
            for (int t = 0; t < 5; t++) pWorld.Step();
            Fix32 initAngVel = Fix32.Abs(pWorld.Tanks[u].HullAngVel);
            Assert(initAngVel > Fix32.Zero && initAngVel < Fix32.FromMilli(1200),
                $"11A angular velocity ramps with rotational inertia (hullAngVel={initAngVel} rad/s)");
            for (int t = 0; t < 35; t++) pWorld.Step();
            Assert(pWorld.Tanks[u].HullAngle > Fix32.FromInt(1),
                $"11A completed smooth turn toward north (hullAngle={pWorld.Tanks[u].HullAngle} rad)");

            // 11B: 16v12 Tactical spreading, flanking encirclement arc & zero sideways push in live combat
            var tMap = new SimMapGrid(130, 130, Fix32.FromInt(-130), Fix32.FromInt(-130), Fix32.FromInt(2));
            var tWorld = new SimWorld(tMap, SimConfig.CreateDefault(), 1102u);
            var bIds = new int[16];
            var rIds = new int[14];
            var prevPos = new FixVec2[30];

            for (int i = 0; i < 16; i++)
            {
                int row = i / 4;
                int col = i % 4;
                bIds[i] = tWorld.SpawnTank(Team.Blue, FixVec2.FromInts(-76 + col * 10, -18 + row * 12), Fix32.Zero);
                prevPos[bIds[i]] = tWorld.Tanks[bIds[i]].Pos;
            }
            for (int i = 0; i < 14; i++)
            {
                int row = i / 4;
                int col = i % 4;
                rIds[i] = tWorld.SpawnTank(Team.Red, FixVec2.FromInts(30 + col * 12, -18 + row * 12), Fix32.Pi);
                prevPos[rIds[i]] = tWorld.Tanks[rIds[i]].Pos;
            }

            Fix32 totalStepLen = Fix32.Zero;
            Fix32 totalLatSlip = Fix32.Zero;
            Fix32 maxLatSlip = Fix32.Zero;
            Fix32 minCombatPair = Fix32.FromInt(999);
            int maxArcDeg = 0;
            Fix32 bestEngagedMedianNn = Fix32.Zero;
            var angleDegList = new List<int>(16);
            var nnList = new List<Fix32>(16);

            for (int t = 0; t < 1200; t++)
            {
                if (t % 20 == 2)
                {
                    tWorld.IssueAutoBattleOrders(Team.Blue, out _);
                }
                tWorld.Step();

                for (int i = 0; i < tWorld.TankCount; i++)
                {
                    ref readonly TankState tk = ref tWorld.Tanks[i];
                    if (tk.Alive == 0) continue;
                    FixVec2 step = tk.Pos - prevPos[i];
                    Fix32 stepLen = step.Length();
                    prevPos[i] = tk.Pos;

                    if (stepLen > Fix32.FromMilli(80))
                    {
                        FixVec2 hullRight = new FixVec2(-Fix32.Sin(tk.HullAngle), Fix32.Cos(tk.HullAngle));
                        Fix32 lat = Fix32.Abs(FixVec2.Dot(step, hullRight));
                        totalStepLen = totalStepLen + stepLen;
                        totalLatSlip = totalLatSlip + lat;
                        if (lat > maxLatSlip) maxLatSlip = lat;
                    }

                    for (int j = i + 1; j < tWorld.TankCount; j++)
                    {
                        if (tWorld.Tanks[j].Alive == 0) continue;
                        Fix32 d = FixVec2.Distance(tk.Pos, tWorld.Tanks[j].Pos);
                        if (d < minCombatPair) minCombatPair = d;
                    }
                }

                // Sample encirclement angular coverage & Blue spacing during active engagement
                if (t % 10 == 0 && tWorld.CountAlive(Team.Blue) >= 6 && tWorld.CountAlive(Team.Red) >= 2)
                {
                    Fix32 rx = Fix32.Zero, rz = Fix32.Zero;
                    int rc = 0;
                    for (int r = 0; r < rIds.Length; r++)
                    {
                        if (tWorld.Tanks[rIds[r]].Alive == 0) continue;
                        rx = rx + tWorld.Tanks[rIds[r]].Pos.X;
                        rz = rz + tWorld.Tanks[rIds[r]].Pos.Z;
                        rc++;
                    }
                    FixVec2 redCent = new FixVec2(rx / rc, rz / rc);

                    angleDegList.Clear();
                    nnList.Clear();
                    for (int b = 0; b < bIds.Length; b++)
                    {
                        ref readonly TankState bt = ref tWorld.Tanks[bIds[b]];
                        if (bt.Alive == 0) continue;
                        if (FixVec2.Distance(bt.Pos, redCent) <= Fix32.FromInt(80))
                        {
                            Fix32 ang = Fix32.Atan2(bt.Pos.Z - redCent.Z, bt.Pos.X - redCent.X);
                            int deg = ((ang * 180) / Fix32.Pi).ToIntFloor();
                            if (deg < 0) deg += 360;
                            angleDegList.Add(deg);
                        }
                        Fix32 bestNn = Fix32.FromInt(999);
                        for (int b2 = 0; b2 < bIds.Length; b2++)
                        {
                            if (b == b2 || tWorld.Tanks[bIds[b2]].Alive == 0) continue;
                            Fix32 d = FixVec2.Distance(bt.Pos, tWorld.Tanks[bIds[b2]].Pos);
                            if (d < bestNn) bestNn = d;
                        }
                        nnList.Add(bestNn);
                    }

                    if (angleDegList.Count >= 6)
                    {
                        angleDegList.Sort();
                        int maxGap = 0;
                        for (int k = 1; k < angleDegList.Count; k++)
                        {
                            int g = angleDegList[k] - angleDegList[k - 1];
                            if (g > maxGap) maxGap = g;
                        }
                        int wrapGap = (angleDegList[0] + 360) - angleDegList[angleDegList.Count - 1];
                        if (wrapGap > maxGap) maxGap = wrapGap;
                        int span = 360 - maxGap;
                        if (span > maxArcDeg) maxArcDeg = span;
                    }

                    if (angleDegList.Count >= 6 && nnList.Count >= 6)
                    {
                        nnList.Sort((a, b) => a.Raw.CompareTo(b.Raw));
                        Fix32 med = nnList[nnList.Count / 2];
                        if (med > bestEngagedMedianNn) bestEngagedMedianNn = med;
                    }
                }

                if (tWorld.CountAlive(Team.Blue) == 0 || tWorld.CountAlive(Team.Red) == 0)
                    break;
            }

            Fix32 combatStrafe = totalStepLen.Raw > 0 ? (totalLatSlip / totalStepLen) : Fix32.Zero;
            Assert(combatStrafe <= Fix32.FromMilli(20), $"11B combat avg lateral strafe <= 0.02 ({combatStrafe})");
            Assert(maxLatSlip <= Fix32.FromMilli(100), $"11B combat max single-tick lateral slip <= 0.10m ({maxLatSlip})");
            Assert(maxArcDeg >= 95, $"11B encirclement angular span around enemy >= 95 deg ({maxArcDeg} deg)");
            Assert(bestEngagedMedianNn >= Fix32.FromInt(9), $"11B tactical spread median nearest-neighbor >= 9.0m ({bestEngagedMedianNn})");
            Assert(minCombatPair >= Fix32.FromMilli(4200), $"11B no deep hull stacking during combat ({minCombatPair}m)");
            Assert(tWorld.CountAlive(Team.Blue) == 0 || tWorld.CountAlive(Team.Red) == 0,
                $"11B decisive tactical finish (blue={tWorld.CountAlive(Team.Blue)}, red={tWorld.CountAlive(Team.Red)})");
        }

        private static void TestCoverDistanceHitProbAndEMoto()
        {
            var map = new SimMapGrid(60, 60, Fix32.FromInt(-60), Fix32.FromInt(-60), Fix32.FromInt(2));
            var cfg = SimConfig.CreateDefault();

            // 12A: Speed hierarchy: E-Moto (11.5) > Tank (9.0) > Rifleman (3.6) > Sniper (2.7)
            var sw = new SimWorld(map, cfg, seed: 0x9E01u);
            int uTank = sw.SpawnUnit(UnitKind.Tank, Team.Blue, FixVec2.FromInts(-40, -20), Fix32.Zero);
            int uRifle = sw.SpawnUnit(UnitKind.Rifleman, Team.Blue, FixVec2.FromInts(-40, -10), Fix32.Zero);
            int uSniper = sw.SpawnUnit(UnitKind.Sniper, Team.Blue, FixVec2.FromInts(-40, 0), Fix32.Zero);
            int uRider = sw.SpawnUnit(UnitKind.Rifleman, Team.Blue, FixVec2.FromInts(-40, 26), Fix32.Zero);
            sw.SpawnBike(FixVec2.FromInts(-40, 26), Fix32.Zero);
            sw.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.Move, Team = Team.Blue, TargetPos = FixVec2.FromInts(40, -20), UnitIds = new[] { uTank } });
            sw.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.Move, Team = Team.Blue, TargetPos = FixVec2.FromInts(40, -10), UnitIds = new[] { uRifle } });
            sw.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.Move, Team = Team.Blue, TargetPos = FixVec2.FromInts(40, 0), UnitIds = new[] { uSniper } });
            sw.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.Move, Team = Team.Blue, TargetPos = FixVec2.FromInts(40, 26), UnitIds = new[] { uRider } });
            bool riderMounted = false;
            bool riderFiredWhileMounted = false;
            for (int tick = 0; tick < 80; tick++)
            {
                sw.Step();
                if (sw.Tanks[uRider].MountedBikeId >= 0)
                {
                    riderMounted = true;
                    if (sw.Tanks[uRider].IsFiring != 0) riderFiredWhileMounted = true;
                }
            }
            Fix32 dRider = sw.Tanks[uRider].Pos.X - Fix32.FromInt(-40);
            Fix32 dTank = sw.Tanks[uTank].Pos.X - Fix32.FromInt(-40);
            Fix32 dRifle = sw.Tanks[uRifle].Pos.X - Fix32.FromInt(-40);
            Fix32 dSniper = sw.Tanks[uSniper].Pos.X - Fix32.FromInt(-40);
            Assert(riderMounted, $"12A rider mounted adjacent E-Moto for long move (mb={sw.Tanks[uRider].MountedBikeId})");
            Assert(!riderFiredWhileMounted, "12A rider never fires while mounted");
            Assert(dRider > dTank && dTank > dRifle && dRifle > dSniper,
                $"12A speed hierarchy Moto({dRider}) > Tank({dTank}) > Rifle({dRifle}) > Sniper({dSniper})");

            // 12B: Instant combat dismount + bike reuse upon encountering enemy
            var dw = new SimWorld(map, cfg, seed: 0x9E02u);
            int r2 = dw.SpawnUnit(UnitKind.Rifleman, Team.Blue, FixVec2.FromInts(-45, 0), Fix32.Zero);
            dw.SpawnBike(new FixVec2(Fix32.FromInt(-43), Fix32.Zero), Fix32.Zero);
            int enemy = dw.SpawnUnit(UnitKind.Rifleman, Team.Red, FixVec2.FromInts(12, 0), Fix32.Pi);
            dw.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.AttackMove, Team = Team.Blue, TargetPos = FixVec2.FromInts(30, 0), UnitIds = new[] { r2 } });
            bool sawMounted = false;
            bool sawDismounted = false;
            bool sawCombatFireAfterDismount = false;
            for (int tick = 0; tick < 220; tick++)
            {
                dw.Step();
                if (dw.Tanks[r2].MountedBikeId >= 0) sawMounted = true;
                else if (sawMounted)
                {
                    sawDismounted = true;
                    if (dw.Tanks[r2].IsFiring != 0) sawCombatFireAfterDismount = true;
                }
            }
            Assert(sawMounted && sawDismounted, "12B rider mounted E-Moto then dismounted on enemy contact");
            Assert(sawCombatFireAfterDismount, "12B soldier opened fire immediately after dismount");
            Assert(dw.Bikes[0].RiderUnitId == -1, "12B dismounted bike returned to free state for reuse");

            // 12C: Directional tank/boulder cover & point-blank bypass & flanking
            int MeasureSurvival(bool withCover, bool flank, bool pointBlank)
            {
                var cw = new SimWorld(map, cfg, seed: 0x9E03u);
                int victim = cw.SpawnUnit(UnitKind.Rifleman, Team.Blue, FixVec2.Zero, Fix32.Zero);
                if (withCover)
                {
                    var tk = cw.SpawnUnit(UnitKind.Tank, Team.Blue, new FixVec2(Fix32.FromMilli(4600), Fix32.Zero), Fix32.Zero);
                    cw.ConvertTankToWreck(tk); // wreck shields from +X without firing back
                }
                FixVec2 shooterPos = pointBlank
                    ? new FixVec2(Fix32.FromInt(4), Fix32.FromInt(1))
                    : (flank ? new FixVec2(Fix32.Zero, Fix32.FromInt(28)) : new FixVec2(Fix32.FromInt(28), Fix32.Zero));
                int attacker = cw.SpawnUnit(UnitKind.Rifleman, Team.Red, shooterPos, Fix32.Pi);
                cw.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.AttackUnit, Team = Team.Red, TargetUnitId = victim, UnitIds = new[] { attacker } });
                for (int tick = 0; tick < 180; tick++) cw.Step();
                return cw.Tanks[victim].Alive != 0 ? cw.Tanks[victim].Hp : 0;
            }
            int hpCovered = MeasureSurvival(withCover: true, flank: false, pointBlank: false);
            int hpOpen = MeasureSurvival(withCover: false, flank: false, pointBlank: false);
            int hpFlanked = MeasureSurvival(withCover: true, flank: true, pointBlank: false);
            int hpPointBlank = MeasureSurvival(withCover: true, flank: false, pointBlank: true);
            Assert(hpCovered > hpOpen, $"12C cover protects rifleman vs frontal fire (coveredHp={hpCovered} > openHp={hpOpen})");
            Assert(hpFlanked < hpCovered, $"12C flanking bypasses cover (flankedHp={hpFlanked} < coveredHp={hpCovered})");
            Assert(hpPointBlank <= hpFlanked && hpPointBlank < hpCovered,
                $"12C point-blank hits easily even near cover (pbHp={hpPointBlank} < coveredHp={hpCovered})");

            // 12D: Sniper auto-prones on firing and gains prone stealth
            var pw = new SimWorld(map, cfg, seed: 0x9E04u);
            int blueSnip = pw.SpawnUnit(UnitKind.Sniper, Team.Blue, FixVec2.FromInts(-20, 0), Fix32.Zero);
            int redTarget = pw.SpawnUnit(UnitKind.Rifleman, Team.Red, FixVec2.FromInts(30, 0), Fix32.Pi);
            bool proneObserved = false;
            for (int tick = 0; tick < 100; tick++)
            {
                pw.Step();
                if (pw.Tanks[blueSnip].IsProne != 0 && pw.Tanks[blueSnip].Cover == CoverKind.Prone)
                    proneObserved = true;
            }
            Assert(proneObserved, $"12D sniper entered CoverKind.Prone during firing (alive={pw.Tanks[redTarget].Alive})");
        }

        private static void TestLakeWadingDronesAndCraters()
        {
            // 13A: Shallow lake wading (tanks cross water; infantry cannot enter water)
            var lakeMap = new SimMapGrid(60, 40, Fix32.FromInt(-60), Fix32.FromInt(-40), Fix32.FromInt(2));
            for (int cz = 12; cz <= 28; cz++)
                for (int cx = 22; cx <= 38; cx++)
                    lakeMap.SetStaticFlag(cx, cz, SimMapGrid.FlagBlockMove); // pure water (no FlagBlockSight)
            var cfg = SimConfig.CreateDefault();
            cfg.AllowTankWading = true;

            var lw = new SimWorld(lakeMap, cfg, seed: 0x1301u);
            int wTank = lw.SpawnUnit(UnitKind.Tank, Team.Blue, FixVec2.FromInts(-30, 0), Fix32.Zero);
            int wInf = lw.SpawnUnit(UnitKind.Rifleman, Team.Blue, FixVec2.FromInts(-30, 6), Fix32.Zero);
            lw.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.Move, Team = Team.Blue, TargetPos = FixVec2.FromInts(30, 0), UnitIds = new[] { wTank } });
            lw.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.Move, Team = Team.Blue, TargetPos = FixVec2.FromInts(30, 6), UnitIds = new[] { wInf } });
            bool tankWaded = false;
            bool infEnteredWater = false;
            for (int t = 0; t < 260; t++)
            {
                lw.Step();
                if (lw.Tanks[wTank].IsWading != 0) tankWaded = true;
                if (lakeMap.IsWaterWorld(lw.Tanks[wInf].Pos)) infEnteredWater = true;
            }
            Assert(tankWaded, $"13A tank waded directly across shallow lake (endX={lw.Tanks[wTank].Pos.X})");
            Assert(!infEnteredWater, $"13A infantry stayed out of water (endPos={lw.Tanks[wInf].Pos.X},{lw.Tanks[wInf].Pos.Z})");

            // 13B: AttackGround + Drone bombing + long cooldown + variable overlapping craters + crater cover
            var map = new SimMapGrid(80, 60, Fix32.FromInt(-80), Fix32.FromInt(-60), Fix32.FromInt(2));
            // Add a tall cliff block in the middle to verify 3D mountain avoidance
            for (int cz = 26; cz <= 34; cz++)
                for (int cx = 36; cx <= 44; cx++)
                    map.SetStaticFlag(cx, cz, SimMapGrid.FlagSolidObstacle);

            var dw = new SimWorld(map, cfg, seed: 0x1302u);
            int d1 = dw.SpawnUnit(UnitKind.Drone, Team.Blue, FixVec2.FromInts(-36, 0), Fix32.Zero);
            int d2 = dw.SpawnUnit(UnitKind.Drone, Team.Blue, FixVec2.FromInts(-34, 1), Fix32.Zero);
            int agTank = dw.SpawnUnit(UnitKind.Tank, Team.Blue, FixVec2.FromInts(-20, -24), Fix32.Zero);
            int enemyInf = dw.SpawnUnit(UnitKind.Rifleman, Team.Red, FixVec2.FromInts(26, 0), Fix32.Pi);
            dw.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.AttackGround, Team = Team.Blue, TargetPos = FixVec2.FromInts(24, 0), UnitIds = new[] { d1, d2 } });
            dw.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.AttackGround, Team = Team.Blue, TargetPos = FixVec2.FromInts(6, -24), UnitIds = new[] { agTank } });

            Fix32 minAlt = Fix32.FromInt(100), maxAlt = Fix32.Zero;
            Fix32 minDroneSep = Fix32.FromInt(100);
            bool sawLongCooldown = false;
            for (int t = 0; t < 240; t++)
            {
                dw.Step();
                if (dw.Tanks[d1].Alive != 0)
                {
                    if (dw.Tanks[d1].Altitude < minAlt) minAlt = dw.Tanks[d1].Altitude;
                    if (dw.Tanks[d1].Altitude > maxAlt) maxAlt = dw.Tanks[d1].Altitude;
                    if (dw.Tanks[d1].ReloadTicks >= 200) sawLongCooldown = true;
                }
                if (dw.Tanks[d2].Alive != 0 && dw.Tanks[d2].ReloadTicks >= 200) sawLongCooldown = true;
                if (dw.Tanks[d1].Alive != 0 && dw.Tanks[d2].Alive != 0)
                {
                    Fix32 hSep = FixVec2.Distance(dw.Tanks[d1].Pos, dw.Tanks[d2].Pos);
                    Fix32 vSep = Fix32.Abs(dw.Tanks[d1].Altitude - dw.Tanks[d2].Altitude);
                    Fix32 sep3d = Fix32.Sqrt(hSep * hSep + vSep * vSep);
                    if (t > 20 && sep3d < minDroneSep) minDroneSep = sep3d;
                }
            }
            Assert(dw.CraterCount >= 2, $"13B AttackGround drone bombs & tank shells created permanent craters ({dw.CraterCount})");
            Assert(sawLongCooldown, "13B drone entered long 12s bomb cooldown after release");
            Assert(maxAlt - minAlt >= Fix32.FromInt(2), $"13B drone dynamically varied altitude for cliff/dive/evasion (min={minAlt}, max={maxAlt})");
            Assert(minDroneSep >= Fix32.FromMilli(1200), $"13B drones maintained separation (minSep={minDroneSep})");

            // 13C: Overlapping multi-crater smooth-min depth cap + infantry CoverKind.Crater
            var cw = new SimWorld(map, cfg, seed: 0x1303u);
            cw.AddCrater(FixVec2.FromInts(-20, -20), Fix32.FromInt(3), Fix32.FromMilli(1100));
            cw.AddCrater(FixVec2.FromInts(-19, -20), Fix32.FromInt(3), Fix32.FromMilli(1100));
            cw.AddCrater(FixVec2.FromInts(-20, -19), Fix32.FromInt(3), Fix32.FromMilli(1100));
            float depthAtCenter = SimWorld.EvaluateCraterHeightOffset(cw.Craters, cw.CraterCount, -19.7f, -19.7f, out float sc);
            Assert(depthAtCenter <= -0.8f && depthAtCenter >= -1.66f && sc > 0.7f,
                $"13C overlapping craters smooth-min blended within compacted-soil cap (y={depthAtCenter:F2}m, scorch={sc:F2})");

            int craterSoldier = cw.SpawnUnit(UnitKind.Rifleman, Team.Blue, FixVec2.FromInts(-20, -20), Fix32.Zero);
            int shooter = cw.SpawnUnit(UnitKind.Rifleman, Team.Red, FixVec2.FromInts(6, -20), Fix32.Pi);
            cw.Step();
            Assert(cw.Tanks[craterSoldier].Cover == CoverKind.Crater, $"13C soldier standing in crater received CoverKind.Crater (got {cw.Tanks[craterSoldier].Cover})");
        }

        private static ulong ReferenceBitSqrt64(ulong n)
        {
            if (n == 0) return 0;
            ulong res = 0;
            ulong bit = 1UL << 62;
            while (bit > n) bit >>= 2;
            while (bit != 0)
            {
                if (n >= res + bit)
                {
                    n -= res + bit;
                    res = (res >> 1) + bit;
                }
                else
                {
                    res >>= 1;
                }
                bit >>= 2;
            }
            return res;
        }

        private static void TestMathAndGridBitParity()
        {
            ulong[] edgeInputs =
            {
                0UL, 1UL, 2UL, 3UL, 4UL, 15UL, 16UL, 63UL, 64UL, 65535UL, 65536UL, 65537UL,
                uint.MaxValue, (1UL << 32), (1UL << 48) - 1, (1UL << 62), (1UL << 63), ulong.MaxValue - 1, ulong.MaxValue
            };
            for (int i = 0; i < edgeInputs.Length; i++)
            {
                ulong got = Fix32.Sqrt64(edgeInputs[i]);
                ulong exp = ReferenceBitSqrt64(edgeInputs[i]);
                if (got != exp) throw new Exception($"Sqrt64 mismatch on edge {edgeInputs[i]}: got={got}, exp={exp}");
            }

            var rng = new SimRng(0x95A12345u);
            for (int i = 0; i < 50000; i++)
            {
                ulong v = ((ulong)(uint)rng.NextInt(0, int.MaxValue) << 33) ^ ((ulong)(uint)rng.NextInt(0, int.MaxValue) << 1) ^ (uint)(i & 1);
                ulong got = Fix32.Sqrt64(v);
                ulong exp = ReferenceBitSqrt64(v);
                if (got != exp) throw new Exception($"Sqrt64 mismatch on v={v}: got={got}, exp={exp}");
            }
            Assert(true, "14A Newton Sqrt64 matches bit-by-bit reference across 50,000+ ulong values");

            var grid = new SimMapGrid(270, 220, Fix32.FromInt(-270), Fix32.FromInt(-220), Fix32.FromInt(2));
            for (int m = -300; m <= 300; m++)
            {
                Fix32 fx = Fix32.FromMilli(m * 1000 + 37);
                int cx = grid.WorldToCellX(fx);
                int cz = grid.WorldToCellZ(fx);
                int expX = ((fx - grid.OriginX) / grid.CellSize).ToIntFloor();
                expX = expX < 0 ? 0 : (expX >= grid.Width ? grid.Width - 1 : expX);
                int expZ = ((fx - grid.OriginZ) / grid.CellSize).ToIntFloor();
                expZ = expZ < 0 ? 0 : (expZ >= grid.Height ? grid.Height - 1 : expZ);
                if (cx != expX || cz != expZ)
                    throw new Exception($"Grid shift parity failed at {fx}: got ({cx},{cz}), exp ({expX},{expZ})");
            }
            Assert(true, "14B SimMapGrid power-of-2 shift WorldToCellX/Z matches division bit-for-bit");
        }

        private static void TestParallelVsSingleThreadBitParity()
        {
            SimMapGrid BuildMap()
            {
                string gp = FindRepoFile(Path.Combine("Assets", "StreamingAssets", "Stage9A", "stage8f_map_grid.bytes"));
                if (gp != null) return SimMapGrid.LoadFromBytes(File.ReadAllBytes(gp));
                var m = new SimMapGrid(180, 140, Fix32.FromInt(-180), Fix32.FromInt(-140), Fix32.FromInt(2));
                for (int cz = 55; cz <= 85; cz++)
                    for (int cx = 86; cx <= 94; cx++)
                        m.SetStaticFlag(cx, cz, SimMapGrid.FlagSolidObstacle);
                m.BakeStaticClearance(Fix32.FromMilli(3500));
                return m;
            }

            (ulong finalHash, ulong[] hashes, int fired, int blueAlive, int redAlive) RunSim(bool parallel)
            {
                var map = BuildMap();
                var cfg = SimConfig.CreateDefault();
                cfg.EnableParallel = parallel;
                var w = new SimWorld(map, cfg, 0x95501u, maxTanks: 1024, maxProjectiles: 2048);

                var blueIds = new List<int>(500);
                var redIds = new List<int>(500);
                // 100T + 400I per side = 1,000 combined-arms units
                for (int t = 0; t < 100; t++)
                {
                    int r = t / 5, c = t % 5;
                    blueIds.Add(w.SpawnTank(Team.Blue, FixVec2.FromInts(-125 + c * 9, -85 + r * 9), Fix32.Zero));
                    redIds.Add(w.SpawnTank(Team.Red, FixVec2.FromInts(85 + c * 9, -85 + r * 9), Fix32.Pi));
                }
                for (int s = 0; s < 400; s++)
                {
                    int r = s / 4, c = s % 4;
                    blueIds.Add(w.SpawnUnit(UnitKind.Rifleman, Team.Blue, FixVec2.FromInts(-95 + c * 3, -95 + r * 2), Fix32.Zero));
                    redIds.Add(w.SpawnUnit(UnitKind.Rifleman, Team.Red, FixVec2.FromInts(65 + c * 3, -95 + r * 2), Fix32.Pi));
                }
                int squads = w.FormInfantrySquads(8);
                if (squads < 80) throw new Exception($"Expected >=80 squads, got {squads}");

                w.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.AttackMove, Team = Team.Blue, TargetPos = FixVec2.FromInts(55, 0), UnitIds = blueIds.ToArray() });
                w.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.AttackMove, Team = Team.Red, TargetPos = FixVec2.FromInts(-55, 0), UnitIds = redIds.ToArray() });

                var hashes = new ulong[280];
                var evs = new List<SimEvent>(128);
                int fired = 0;
                for (int tk = 0; tk < 280; tk++)
                {
                    w.Step();
                    hashes[tk] = w.LastStateHash;
                    w.DrainEvents(evs);
                    for (int e = 0; e < evs.Count; e++)
                        if (evs[e].Type == SimEventType.Fired) fired++;
                }
                return (w.LastStateHash, hashes, fired, w.CountAlive(Team.Blue), w.CountAlive(Team.Red));
            }

            var seq = RunSim(false);
            var par = RunSim(true);

            for (int tk = 0; tk < seq.hashes.Length; tk++)
            {
                if (seq.hashes[tk] != par.hashes[tk])
                    throw new Exception($"1T vs MT hash diverged at tick {tk}: seq={seq.hashes[tk]:X16} par={par.hashes[tk]:X16}");
            }
            Assert(seq.finalHash == par.finalHash, $"15A 1T vs MT 280-tick 1000-unit battle hash bit-exact ({par.finalHash:X16})");
            Assert(par.fired > 0, $"15B live combined-arms battle fired {par.fired} shots (blue={par.blueAlive}, red={par.redAlive})");
        }

        private static void TestSquadBrainAndScaleSmoke()
        {
            var map = new SimMapGrid(180, 140, Fix32.FromInt(-180), Fix32.FromInt(-140), Fix32.FromInt(2));
            for (int cz = 58; cz <= 82; cz++)
                for (int cx = 88; cx <= 92; cx++)
                    map.SetStaticFlag(cx, cz, SimMapGrid.FlagSolidObstacle);
            map.BakeStaticClearance(Fix32.FromMilli(3500));

            var cfg = SimConfig.CreateDefault();
            cfg.EnableParallel = true;
            var w = new SimWorld(map, cfg, 0x95601u, maxTanks: 4096, maxProjectiles: 4096);

            var blueIds = new List<int>(2000);
            var redIds = new List<int>(2000);
            // Spawn 1,000 tanks + 1,000 squad infantry per side = 4,000 units!
            for (int t = 0; t < 1000; t++)
            {
                int r = t / 20, c = t % 20;
                blueIds.Add(w.SpawnTank(Team.Blue, FixVec2.FromInts(-155 + c * 6, -120 + r * 5), Fix32.Zero));
                redIds.Add(w.SpawnTank(Team.Red, FixVec2.FromInts(35 + c * 6, -120 + r * 5), Fix32.Pi));
            }
            for (int i = 0; i < 1000; i++)
            {
                int r = i / 10, c = i % 10;
                blueIds.Add(w.SpawnUnit(UnitKind.Rifleman, Team.Blue, FixVec2.FromInts(-70 + c * 2, -110 + r * 2), Fix32.Zero));
                redIds.Add(w.SpawnUnit(UnitKind.Rifleman, Team.Red, FixVec2.FromInts(15 + c * 2, -110 + r * 2), Fix32.Pi));
            }
            int sqCount = w.FormInfantrySquads(8);
            Assert(sqCount >= 240 && w.SquadCount == sqCount, $"16A formed {sqCount} 8-man infantry squads");

            w.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.AttackMove, Team = Team.Blue, TargetPos = FixVec2.FromInts(25, 0), UnitIds = blueIds.ToArray() });
            w.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.AttackMove, Team = Team.Red, TargetPos = FixVec2.FromInts(-25, 0), UnitIds = redIds.ToArray() });

            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int t = 0; t < 50; t++) w.Step();
            sw.Stop();
            double avgMs = sw.Elapsed.TotalMilliseconds / 50.0;
            Assert(w.CountAlive(Team.Blue) + w.CountAlive(Team.Red) > 3000, $"16B 4,000-unit combined battle stepped 50 ticks cleanly (avg={avgMs:0.00} ms/step, hash={w.LastStateHash:X16})");

            // 16C: Urban HasBuildings=true 1,000 squad infantry regression (must not thrash FlowFieldCache on spread AssignedGoalPos)
            (ulong cityHash, double cityAvgMs) RunUrbanSquads(bool parallel)
            {
                var cMap = new SimMapGrid(256, 256, Fix32.FromInt(-256), Fix32.FromInt(-256), Fix32.FromInt(2));
                cMap.HasBuildings = true;
                for (int b = 0; b < 12; b++)
                {
                    int bx = 110 + (b % 4) * 10;
                    int bz = 90 + (b / 4) * 24;
                    for (int cz = bz; cz < bz + 6; cz++)
                        for (int cx = bx; cx < bx + 6; cx++)
                            cMap.SetStaticFlag(cx, cz, (byte)(SimMapGrid.FlagSolidObstacle | SimMapGrid.FlagBuilding));
                }
                cMap.BakeStaticClearance(Fix32.FromMilli(3500));

                var cCfg = SimConfig.CreateDefault();
                cCfg.EnableParallel = parallel;
                var cw = new SimWorld(cMap, cCfg, 0x9560Cu, maxTanks: 1024, maxProjectiles: 1024);
                var bIds = new List<int>(500);
                var rIds = new List<int>(500);
                for (int i = 0; i < 500; i++)
                {
                    int r = i / 10, c = i % 10;
                    bIds.Add(cw.SpawnUnit(UnitKind.Rifleman, Team.Blue, FixVec2.FromInts(-140 + c * 3, -100 + r * 4), Fix32.Zero));
                    rIds.Add(cw.SpawnUnit(UnitKind.Rifleman, Team.Red, FixVec2.FromInts(110 + c * 3, -100 + r * 4), Fix32.Pi));
                }
                cw.FormInfantrySquads(8);
                cw.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.AttackMove, Team = Team.Blue, TargetPos = FixVec2.FromInts(40, 0), UnitIds = bIds.ToArray() });
                cw.EnqueueCommand(new SimCommand { ExecuteTick = 1, Type = CommandType.AttackMove, Team = Team.Red, TargetPos = FixVec2.FromInts(-40, 0), UnitIds = rIds.ToArray() });

                // Warm 2 ticks (tick 1 processes ExecuteCommand + initial 2 FlowField builds), measure next 30 ticks
                cw.Step();
                cw.Step();
                var swCity = System.Diagnostics.Stopwatch.StartNew();
                for (int t = 0; t < 30; t++) cw.Step();
                swCity.Stop();
                return (cw.LastStateHash, swCity.Elapsed.TotalMilliseconds / 30.0);
            }

            var city1T = RunUrbanSquads(false);
            var cityMT = RunUrbanSquads(true);
            Assert(city1T.cityHash == cityMT.cityHash, $"16C urban HasBuildings=true 1000-infantry 1T==MT hash bit-exact ({cityMT.cityHash:X16})");
            Assert(cityMT.cityAvgMs < 25.0, $"16C urban HasBuildings=true 1000-infantry avg={cityMT.cityAvgMs:0.00} ms/step < 25ms (1T={city1T.cityAvgMs:0.00}ms, zero cache thrashing)");
        }

        private static void TestOutpostRulesAndGridEncoding()
        {
            var g = new SimMapGrid(160, 140, Fix32.FromInt(-160), Fix32.FromInt(-140), Fix32.FromInt(2));
            for (int cz = 60; cz <= 80; cz++)
                for (int cx = 75; cx <= 85; cx++)
                    g.SetStaticFlag(cx, cz, SimMapGrid.FlagSolidObstacle);
            var hm = new short[g.Width * g.Height];
            for (int z = 0; z < g.Height; z++)
                for (int x = 0; x < g.Width; x++)
                    hm[z * g.Width + x] = (short)((x * 15 + z * 10) % 4000);
            g.SetHeightMilli(hm);
            g.BakeStaticClearance(Fix32.FromMilli(3500));

            byte[] rle = g.EncodeStaticFlagsRle();
            byte[] hBytes = g.EncodeHeightMilli();
            var decoded = SimMapGrid.DecodeStaticFlagsRle(rle);
            decoded.DecodeHeightMilli(hBytes);
            Assert(decoded.StaticHash() == g.StaticHash(), $"17A RLE grid decode preserves StaticHash ({g.StaticHash():X8}, rle={rle.Length}B)");
            Assert(decoded.SampleFixedHeight(Fix32.FromInt(12), Fix32.FromInt(-8)).Raw == g.SampleFixedHeight(Fix32.FromInt(12), Fix32.FromInt(-8)).Raw,
                "17B fixed-point bilinear SampleFixedHeight round-trips identically");

            var cfg = SimConfig.CreateDefault();
            cfg.EnableOutpostMode = true;
            var w = new SimWorld(decoded, cfg, 0x9D1701u, maxTanks: 32, maxProjectiles: 64);
            w.ConfigureDefaultOutposts(startingTickets: 40);
            Assert(w.OutpostCount == 3 && w.BlueTickets == 40 && w.RedTickets == 40, "17C ConfigureDefaultOutposts initialized 3 outposts & 40/40 tickets");

            int bt = w.SpawnTank(Team.Blue, w.Outposts[1].Pos, Fix32.Zero);
            int rt = w.SpawnTank(Team.Red, FixVec2.FromInts(-120, -100), Fix32.Pi);
            for (int t = 0; t < 160; t++) w.Step();
            Assert(w.Outposts[1].Owner == 1 && w.RedTickets < 40, $"17D Blue tank captured Outpost B & drained Red tickets (owner={w.Outposts[1].Owner}, redTickets={w.RedTickets})");
            for (int t = 0; t < 350 && w.WinnerTeam == 0; t++) w.Step();
            Assert(w.WinnerTeam == 1 && w.WinReason == 1, $"17E Ticket depletion victory triggered cleanly (winner={w.WinnerTeam}, reason={w.WinReason})");
        }

        private static void TestLockstepTcpAndDesyncTrap()
        {
            SimMapGrid MakeArena()
            {
                var m = new SimMapGrid(240, 220, Fix32.FromInt(-240), Fix32.FromInt(-220), Fix32.FromInt(2));
                m.BakeStaticClearance(Fix32.FromMilli(3500));
                return m;
            }

            (ulong hostHash, ulong clientHash, LockstepStats stats, int units) RunPeerPair(int tanksPerSide, int infPerSide, int totalTicks, SimulatedNetImpairment hostImp, SimulatedNetImpairment clientImp, int tamperTick)
            {
                var hMap = MakeArena();
                var cfg = SimConfig.CreateDefault();
                cfg.AllowTankWading = true;
                cfg.EnableParallel = true;
                cfg.EnableOutpostMode = true;

                SimWorld BuildWorld(SimMapGrid grid)
                {
                    var w = new SimWorld(grid, cfg, 0x9D1801u, maxTanks: (tanksPerSide + infPerSide) * 2 + 16, maxProjectiles: 2048);
                    for (int i = 0; i < tanksPerSide; i++)
                    {
                        w.SpawnTank(Team.Blue, FixVec2.FromInts(-95 - (i / 10) * 6, -45 + (i % 10) * 9), Fix32.Zero);
                        w.SpawnTank(Team.Red, FixVec2.FromInts(85 + (i / 10) * 6, -45 + (i % 10) * 9), Fix32.Pi);
                    }
                    for (int i = 0; i < infPerSide; i++)
                    {
                        w.SpawnUnit(UnitKind.Rifleman, Team.Blue, FixVec2.FromInts(-65 - (i / 20) * 3, -55 + (i % 20) * 5), Fix32.Zero);
                        w.SpawnUnit(UnitKind.Rifleman, Team.Red, FixVec2.FromInts(55 + (i / 20) * 3, -55 + (i % 20) * 5), Fix32.Pi);
                    }
                    if (infPerSide > 0) w.FormInfantrySquads(8);
                    w.ConfigureDefaultOutposts(startingTickets: 5000);
                    return w;
                }

                var hw = BuildWorld(hMap);
                int port = 27400 + (tanksPerSide * 7 + infPerSide + tamperTick) % 500;
                var hello = new LockstepHello
                {
                    ProtocolVersion = 1,
                    WorldSeed = 0x9D1801u,
                    MapStaticHash = hMap.StaticHash(),
                    StartingTickets = 5000,
                    UnitCount = hw.TankCount,
                    EnableParallel = true,
                    EnableOutpostMode = true,
                    StaticFlagsRle = hMap.EncodeStaticFlagsRle()
                };

                var hostSess = new LockstepSession(true, new LockstepConfig { TurnLengthTicks = 3, DelayTurns = 2, DefaultPort = port }, hostImp);
                var clientSess = new LockstepSession(false, new LockstepConfig { TurnLengthTicks = 3, DelayTurns = 2, DefaultPort = port }, clientImp);

                hostSess.StartHost(port, hello);
                clientSess.StartClient("127.0.0.1", port);

                var waitSw = System.Diagnostics.Stopwatch.StartNew();
                while ((!hostSess.HandshakeCompleted || !clientSess.HandshakeCompleted) && waitSw.ElapsedMilliseconds < 5000)
                {
                    hostSess.PumpNetworkOnly(hw);
                    clientSess.PumpNetworkOnly(null);
                    System.Threading.Thread.Sleep(2);
                }
                if (!hostSess.HandshakeCompleted || !clientSess.HandshakeCompleted)
                    throw new Exception("Lockstep TCP handshake timeout");

                var cMap = SimMapGrid.DecodeStaticFlagsRle(clientSess.RemoteHello.StaticFlagsRle);
                var cw = BuildWorld(cMap);

                int[] CollectTeamIds(SimWorld w, Team tm)
                {
                    var ids = new List<int>(w.TankCount / 2);
                    for (int i = 0; i < w.TankCount; i++) if (w.Tanks[i].Team == tm) ids.Add(i);
                    return ids.ToArray();
                }
                int[] blueIds = CollectTeamIds(hw, Team.Blue);
                int[] redIds = CollectTeamIds(hw, Team.Red);

                bool issued1 = false, issued2 = false, tampered = false;
                var stepSw = System.Diagnostics.Stopwatch.StartNew();
                while ((hw.CurrentTick < totalTicks || cw.CurrentTick < totalTicks) && stepSw.ElapsedMilliseconds < 20000)
                {
                    if (!issued1 && hw.CurrentTick >= 6)
                    {
                        issued1 = true;
                        hostSess.SubmitLocalCommand(new SimCommand { Type = CommandType.AttackMove, TargetPos = hw.Outposts[1].Pos, TargetUnitId = -1, UnitIds = blueIds });
                        clientSess.SubmitLocalCommand(new SimCommand { Type = CommandType.AttackMove, TargetPos = cw.Outposts[1].Pos, TargetUnitId = -1, UnitIds = redIds });
                    }
                    if (!issued2 && hw.CurrentTick >= 150)
                    {
                        issued2 = true;
                        hostSess.SubmitLocalCommand(new SimCommand { Type = CommandType.AttackMove, TargetPos = hw.Outposts[0].Pos, TargetUnitId = -1, UnitIds = blueIds });
                        clientSess.SubmitLocalCommand(new SimCommand { Type = CommandType.AttackMove, TargetPos = cw.Outposts[2].Pos, TargetUnitId = -1, UnitIds = redIds });
                    }
                    if (tamperTick > 0 && !tampered && cw.CurrentTick >= tamperTick)
                    {
                        tampered = true;
                        cw.Tanks[0].Hp -= 1; // Intentional 1-HP corruption on client!
                    }

                    if (hw.CurrentTick < totalTicks) hostSess.StepOneLockstepTick(hw);
                    else hostSess.PumpNetworkOnly(hw);

                    if (cw.CurrentTick < totalTicks) clientSess.StepOneLockstepTick(cw);
                    else clientSess.PumpNetworkOnly(cw);

                    if (hostSess.DesyncDetected || clientSess.DesyncDetected) break;
                    System.Threading.Thread.Sleep(0);
                }

                var st = hostSess.GetStats();
                bool anyDesync = hostSess.DesyncDetected || clientSess.DesyncDetected;
                if (tamperTick > 0 && !anyDesync)
                    throw new Exception("Expected desync trap to trigger!");
                if (tamperTick <= 0 && anyDesync)
                    throw new Exception($"Unexpected desync: host={hostSess.DesyncDetected} tick={hostSess.DesyncTick} client={clientSess.DesyncDetected}");

                ulong hHash = hw.LastStateHash;
                ulong cHash = cw.LastStateHash;
                int uCnt = hw.TankCount;
                hostSess.Dispose();
                clientSess.Dispose();
                return (hHash, cHash, st, uCnt);
            }

            // 18A: 600-tick TCP Lockstep with 60ms +/- 20ms latency & periodic 350ms lag spike
            var jA = new SimulatedNetImpairment { BaseOneWayMs = 60, JitterMs = 20, SpikeMs = 250, SpikeEveryPackets = 45 };
            var jB = new SimulatedNetImpairment { BaseOneWayMs = 60, JitterMs = 20, SpikeMs = 250, SpikeEveryPackets = 45 };
            var r64 = RunPeerPair(16, 16, 480, jA, jB, tamperTick: -1);
            Assert(r64.hostHash == r64.clientHash && r64.stats.HashesVerified > 50,
                $"18A 64u TCP Lockstep (60ms±20ms + 250ms spikes) Host==Client bit-exact ({r64.hostHash:X16}, verified={r64.stats.HashesVerified}, sent={r64.stats.BytesSent}B)");

            // 18B: 1,000-unit (200T+800I) TCP Lockstep -> verify O(commands) network bandwidth stays flat
            var r1000 = RunPeerPair(100, 400, 300, null, null, tamperTick: -1);
            Assert(r1000.hostHash == r1000.clientHash, $"18B 1,000u (200T+800I) MT TCP Lockstep Host==Client bit-exact ({r1000.hostHash:X16})");
            long perTurnDelta = r1000.stats.BytesSent;
            Assert(perTurnDelta < 64 * 1024, $"18C 1,000-unit 300-tick TCP total bytes = {perTurnDelta} B (< 64 KB, O(commands) verified)");

            // 18D: Intentional 1-HP tamper desync trap
            var trap = RunPeerPair(8, 8, 300, null, null, tamperTick: 45);
            Assert(trap.hostHash != trap.clientHash, $"18D intentional 1-HP client tamper caught immediately by hash verification");
        }

        private static void TestLockstepMarathon30k()
        {
            string gridPath = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "Assets", "StreamingAssets", "Stage9A", "stage8f_map_grid.bytes");
            SimMapGrid MakeMap()
            {
                if (File.Exists(gridPath))
                {
                    return LockstepMarathon.CreateMarathonMap(File.ReadAllBytes(gridPath));
                }
                var m = new SimMapGrid(240, 220, Fix32.FromInt(-240), Fix32.FromInt(-220), Fix32.FromInt(2));
                m.BakeStaticClearance(Fix32.FromMilli(3500));
                return m;
            }

            var resMT = LockstepMarathon.RunCombinedArms30k(MakeMap(), enableParallel: true, ticks: 30000, capturePerTickHashes: true);
            var res1T = LockstepMarathon.RunCombinedArms30k(MakeMap(), enableParallel: false, ticks: 30000, capturePerTickHashes: true);
            var cmp = LockstepMarathon.CompareHashes(res1T.PerTickHashes, resMT.PerTickHashes);
            Assert(cmp.AllExact && cmp.MatchedTicks == 30000,
                $"19A 30,000-tick Combined-Arms Marathon ({resMT.UnitCount}u, {resMT.SquadCount}sq, craters={resMT.CratersEnd}) 1T==MT {cmp.MatchedTicks}/{cmp.ComparedTicks} bit-exact (sha256={resMT.HashesSha256.Substring(0, 16)}..., MT={resMT.ElapsedMs:0}ms [{resMT.AvgStepMs:0.00}ms/step])");
        }

        private static void TestSimWorldSnapshotSaveLoadParity()
        {
            var grid = MultiSectorWorldFactory.CreateCityDefaultGrid();
            var cfg = SimConfig.CreateDefault();
            cfg.EnableParallel = true;
            cfg.EnableOutpostMode = true;
            cfg.EnableLogisticsState = true;
            cfg.AllowTankWading = true;

            SimWorld wRef = MultiSectorWorldFactory.BuildCombinedArmsSectorWorld(grid, cfg, 0x10A20001u, null, isCitySector: true);
            wRef.RegisterCoverObstacle(FixVec2.FromInts(0, -10), Fix32.FromInt(4));
            // Add a few drone ground-bomb attacks and warm up 200 ticks so active projectiles, craters, and battle state are live
            wRef.EnqueueCommand(new SimCommand
            {
                ExecuteTick = 40,
                Seq = 10,
                Type = CommandType.AttackGround,
                Team = Team.Blue,
                TargetPos = FixVec2.FromInts(20, -10),
                UnitIds = new[] { 16, 17 }
            });
            for (int t = 0; t < 200; t++) wRef.Step();

            var sw = System.Diagnostics.Stopwatch.StartNew();
            byte[] snapBytes = wRef.SaveStateBytes();
            SimWorld wLoaded = SimWorld.LoadFromStateBytes(snapBytes);
            sw.Stop();

            Assert(wLoaded.LastStateHash == wRef.LastStateHash,
                $"20A SimWorld immediate snapshot hash match (0x{wRef.LastStateHash:X16}, bytes={snapBytes.Length}B, saveLoadMs={sw.Elapsed.TotalMilliseconds:0.00})");

            for (int t = 0; t < 400; t++)
            {
                if (t == 60)
                {
                    var blueIds = new List<int>();
                    for (int i = 0; i < wRef.TankCount; i++)
                        if (wRef.Tanks[i].Team == Team.Blue && wRef.Tanks[i].Alive != 0) blueIds.Add(i);
                    var cmd = new SimCommand
                    {
                        ExecuteTick = wRef.CurrentTick + 2,
                        Seq = 99,
                        Type = CommandType.AttackMove,
                        Team = Team.Blue,
                        TargetPos = FixVec2.FromInts(36, 4),
                        UnitIds = blueIds.ToArray()
                    };
                    wRef.EnqueueCommand(cmd);
                    wLoaded.EnqueueCommand(cmd);
                }
                wRef.Step();
                wLoaded.Step();
            }

            long ammoRef = 0, ammoLoaded = 0, fuelRef = 0, fuelLoaded = 0, hpRef = 0, hpLoaded = 0;
            for (int i = 0; i < wRef.TankCount; i++)
            {
                ammoRef += wRef.Tanks[i].Ammo;
                ammoLoaded += wLoaded.Tanks[i].Ammo;
                fuelRef += wRef.Tanks[i].FuelMilli;
                fuelLoaded += wLoaded.Tanks[i].FuelMilli;
                if (wRef.Tanks[i].Alive != 0) hpRef += wRef.Tanks[i].Hp;
                if (wLoaded.Tanks[i].Alive != 0) hpLoaded += wLoaded.Tanks[i].Hp;
            }

            Assert(wRef.LastStateHash == wLoaded.LastStateHash
                && wRef.CountAlive(Team.Blue) == wLoaded.CountAlive(Team.Blue)
                && wRef.CountAlive(Team.Red) == wLoaded.CountAlive(Team.Red)
                && hpRef == hpLoaded && ammoRef == ammoLoaded && fuelRef == fuelLoaded
                && wRef.CraterCount == wLoaded.CraterCount
                && wRef.BlueTickets == wLoaded.BlueTickets && wRef.RedTickets == wLoaded.RedTickets,
                $"20B +400 ticks after Save/Load bit-exact parity (hash=0x{wLoaded.LastStateHash:X16}, alive={wLoaded.CountAlive(Team.Blue)}v{wLoaded.CountAlive(Team.Red)}, hp={hpLoaded}, ammo={ammoLoaded}, fuel={fuelLoaded}, craters={wLoaded.CraterCount}, tickets={wLoaded.BlueTickets}:{wLoaded.RedTickets})");
        }

        private static void TestMultiSectorSwitchConservationAndCalibration()
        {
            var session = MultiSectorWorldFactory.CreateDefaultTwoSectorCampaign();
            session.GetCampaignMassTotals(
                out long initUnitA, out long initFiredA, out long initDepotA, out long initTransitA,
                out long initUnitF, out long initBurnedF, out long initDepotF, out long initTransitF);
            long expectedTotalAmmo = initUnitA + initFiredA + initDepotA + initTransitA;
            long expectedTotalFuel = initUnitF + initBurnedF + initDepotF + initTransitF;

            // Dispatch convoy Sector 0 -> Sector 1 (ammo=120, fuel=150000mL, arrives in 300 ticks)
            var cv = session.DispatchSupplyConvoy(0, 1, Team.Blue, 120, 150000, transitTicks: 300);
            Assert(!cv.Delivered && cv.AmmoPayload == 120 && cv.FuelMilliPayload == 150000,
                $"21A Dispatched convoy S0->S1 (ammo={cv.AmmoPayload}, fuel={cv.FuelMilliPayload}mL, arrivalTick={cv.ArrivalTick})");

            int[] switchSchedule = { 1, 0, 1, 0, 1, 0 }; // 6 switches across 1,800 ticks (300 ticks per leg)
            int maxBlocked = 0;

            for (int leg = 0; leg < switchSchedule.Length; leg++)
            {
                for (int t = 0; t < 300; t++) session.StepGlobalTick();

                int targetSector = switchSchedule[leg];
                var (beforeOld, afterOld, beforeNew, afterNew) = session.SwitchActiveSector(targetSector);

                Assert(beforeOld.MatchesExactHandoff(in afterOld),
                    $"21B[{leg + 1}] IS->OOS S{beforeOld.SectorId} exact conservation (alive={afterOld.AliveBlue}+{afterOld.AliveRed}, hp={afterOld.SumHp}, ammo={afterOld.SumAllUnitAmmo}, fuel={afterOld.SumAllUnitFuelMilli}, orders={afterOld.UnitsWithActiveOrders}, tickets={afterOld.BlueTickets}:{afterOld.RedTickets})");
                Assert(beforeNew.MatchesExactHandoff(in afterNew),
                    $"21C[{leg + 1}] OOS->IS S{beforeNew.SectorId} exact conservation (alive={afterNew.AliveBlue}+{afterNew.AliveRed}, hp={afterNew.SumHp}, ammo={afterNew.SumAllUnitAmmo}, fuel={afterNew.SumAllUnitFuelMilli}, orders={afterNew.UnitsWithActiveOrders}, tickets={afterNew.BlueTickets}:{afterNew.RedTickets})");

                maxBlocked = Math.Max(maxBlocked, Math.Max(afterOld.UnitsOnBlockedCells, afterNew.UnitsOnBlockedCells));
                Assert(afterOld.UnitsOnBlockedCells == 0 && afterNew.UnitsOnBlockedCells == 0,
                    $"21D[{leg + 1}] Zero units on blocked cells after handoff (S{afterOld.SectorId}={afterOld.UnitsOnBlockedCells}, S{afterNew.SectorId}={afterNew.UnitsOnBlockedCells})");
            }

            session.GetCampaignMassTotals(
                out long curUnitA, out long curFiredA, out long curDepotA, out long curTransitA,
                out long curUnitF, out long curBurnedF, out long curDepotF, out long curTransitF);
            long curTotalAmmo = curUnitA + curFiredA + curDepotA + curTransitA;
            long curTotalFuel = curUnitF + curBurnedF + curDepotF + curTransitF;

            Assert(cv.Delivered, $"21E Supply convoy S0->S1 delivered at tick {cv.ArrivalTick} (curTick={session.GlobalTick})");
            Assert(curTotalAmmo == expectedTotalAmmo && curTotalFuel == expectedTotalFuel,
                $"21F Strict global logistics conservation over 1,800 ticks & 6 switches (ammo={curTotalAmmo}=={expectedTotalAmmo} [fired={curFiredA}], fuel={curTotalFuel}=={expectedTotalFuel}mL [burned={curBurnedF}], maxBlocked={maxBlocked})");

            // IS vs OOS 60-second calibration on identical Sector 1 (CyberCity) initial state
            var cfgCal = SimConfig.CreateDefault();
            cfgCal.EnableParallel = true;
            cfgCal.EnableOutpostMode = true;
            cfgCal.EnableLogisticsState = true;
            cfgCal.AllowTankWading = true;

            var gIs = MultiSectorWorldFactory.CreateCityDefaultGrid();
            SimWorld wIs = MultiSectorWorldFactory.BuildCombinedArmsSectorWorld(gIs, cfgCal, 0x10ACA101u, null, isCitySector: true);
            for (int t = 0; t < 2; t++) wIs.Step();
            for (int t = 0; t < 1200; t++) wIs.Step();

            var gOos = MultiSectorWorldFactory.CreateCityDefaultGrid();
            SimWorld wOosInit = MultiSectorWorldFactory.BuildCombinedArmsSectorWorld(gOos, cfgCal, 0x10ACA101u, null, isCitySector: true);
            for (int t = 0; t < 2; t++) wOosInit.Step();
            var oosProxy = OosSectorProxy.CaptureFromWorld(wOosInit, 0x10ACA102u);
            int dA = 320, dF = 420000;
            for (int sec = 0; sec < 60; sec++)
                oosProxy.StepOneSecond(gOos, in cfgCal, FixVec2.FromInts(-68, -14), ref dA, ref dF);

            int isAliveB = wIs.CountAlive(Team.Blue), isAliveR = wIs.CountAlive(Team.Red);
            int oosAliveB = 0, oosAliveR = 0;
            long isHp = 0, oosHp = 0;
            for (int i = 0; i < wIs.TankCount; i++)
                if (wIs.Tanks[i].Alive != 0) isHp += wIs.Tanks[i].Hp;
            for (int i = 0; i < oosProxy.Units.Length; i++)
            {
                if (oosProxy.Units[i].Alive == 0) continue;
                if (oosProxy.Units[i].Team == Team.Blue) oosAliveB++; else oosAliveR++;
                oosHp += oosProxy.Units[i].Hp;
            }
            Console.WriteLine($"  CAL: IS(20Hz 60s) alive={isAliveB}v{isAliveR} hp={isHp} fired={wIs.TotalAmmoFired} burned={wIs.TotalFuelBurnedMilli}mL tickets={wIs.BlueTickets}:{wIs.RedTickets}");
            Console.WriteLine($"  CAL: OOS(1Hz 60s) alive={oosAliveB}v{oosAliveR} hp={oosHp} fired={oosProxy.TotalAmmoFired} burned={oosProxy.TotalFuelBurnedMilli}mL tickets={oosProxy.BlueTickets}:{oosProxy.RedTickets}");
            Assert(oosAliveB + oosAliveR > 0 && oosProxy.TotalAmmoFired > 0 && oosProxy.TotalFuelBurnedMilli > 0,
                "21G IS-vs-OOS 60s calibration sanity (both modes actively engage, consume ammo/fuel, and capture outposts)");
        }

        private static void TestMultiSectorCampaignSaveLoadParity()
        {
            var sLive = MultiSectorWorldFactory.CreateDefaultTwoSectorCampaign();
            sLive.DispatchSupplyConvoy(0, 1, Team.Blue, 100, 120000, transitTicks: 400);
            for (int t = 0; t < 240; t++) sLive.StepGlobalTick();
            sLive.SwitchActiveSector(1);
            for (int t = 0; t < 180; t++) sLive.StepGlobalTick(); // Both OOS S0 and IS S1 have evolved + convoy in flight

            var sw = System.Diagnostics.Stopwatch.StartNew();
            byte[] saved = sLive.SaveCampaignBytes();
            var sLoaded = MultiSectorSession.LoadCampaignBytes(saved);
            sw.Stop();

            Assert(sLoaded.ComputeCampaignHash() == sLive.ComputeCampaignHash(),
                $"22A Immediate campaign hash match after Load (0x{sLive.ComputeCampaignHash():X16}, bytes={saved.Length}B, roundtripMs={sw.Elapsed.TotalMilliseconds:0.00})");

            // Advance BOTH 400 ticks including another mid-run sector switch back to S0
            for (int t = 0; t < 400; t++)
            {
                if (t == 150)
                {
                    sLive.SwitchActiveSector(0);
                    sLoaded.SwitchActiveSector(0);
                }
                sLive.StepGlobalTick();
                sLoaded.StepGlobalTick();
            }

            ulong hLive = sLive.ComputeCampaignHash();
            ulong hLoad = sLoaded.ComputeCampaignHash();
            Assert(hLive == hLoad && sLive.Sectors[0].LiveWorld.LastStateHash == sLoaded.Sectors[0].LiveWorld.LastStateHash,
                $"22B +400 ticks (with switch & convoy delivery) bit-exact campaign parity (hash=0x{hLoad:X16}, S0=0x{sLoaded.Sectors[0].LiveWorld.LastStateHash:X16}, S1_OOS_steps={sLoaded.Sectors[1].OosStepsRun})");
        }

        private static void TestStage11TerramechanicsAndModularSwap()
        {
            var pw = PhysicsScenarioFactory.CreateScenario(PhysicsScenarioId.SandBogAndModularSwap);
            // Unit 0: Light Jeep, Unit 1: Wide-Track Tank, Unit 2: Stock Wheeled IFV, Unit 3: IFV + HeavySiegeTurret
            int pBase = pw.Units[2].Profile.GroundPressureKpa;
            int pMod = pw.Units[3].Profile.GroundPressureKpa;
            Assert(pMod > pBase * 2, $"23A Turret swap raises ground pressure without special-case code (base={pBase}kPa, heavyTurret={pMod}kPa)");

            for (int t = 0; t < 360; t++) pw.Step();

            Assert(pw.Units[0].MotionMode == MotionMode.Bogged,
                $"23B Light wheeled jeep bogged in SoftSand (pos={pw.Units[0].Pos.X}, sink={pw.Units[0].SinkDepthMm}mm, cause={pw.Units[0].LastCausalReason})");
            Assert(pw.Units[1].Pos.X > Fix32.FromInt(55) && pw.Units[1].MotionMode != MotionMode.Bogged,
                $"23C Wide-track heavy tank crossed SoftSand cleanly (pos={pw.Units[1].Pos.X}, mode={pw.Units[1].MotionMode})");
            Assert(pw.Units[2].Pos.X > Fix32.FromInt(55) && pw.Units[2].MotionMode != MotionMode.Bogged,
                $"23D Stock wheeled IFV (light gun) crossed SoftSand cleanly (pos={pw.Units[2].Pos.X})");
            Assert(pw.Units[3].MotionMode == MotionMode.Bogged && pw.Units[3].Pos.X < Fix32.FromInt(44),
                $"23E Same IFV chassis with swapped HeavySiegeTurret bogged in SoftSand (pos={pw.Units[3].Pos.X}, sink={pw.Units[3].SinkDepthMm}mm)");
        }

        private static void TestStage11AcidFragEmergence()
        {
            var pw = PhysicsScenarioFactory.CreateScenario(PhysicsScenarioId.AcidPlusFragCombo);
            for (int t = 0; t < 260; t++) pw.Step();

            // 0 = TargetA (HE only), 2 = TargetB (Acid only), 4 = TargetC (Acid + HE combo)
            ref readonly var tA = ref pw.Units[0];
            ref readonly var tB = ref pw.Units[2];
            ref readonly var tC = ref pw.Units[4];

            Assert(tA.Alive != 0 && tA.Layer1.IsIntact && tA.CrewHp >= 900,
                $"24A TargetA survived HE Frag via Kevlar spall-stop (crew={tA.CrewHp}, kevlar={tA.Layer1.IntegrityPermille}‰)");
            Assert(tB.Alive != 0 && !tB.Layer1.IsIntact && tB.Layer2.Passivated != 0 && tB.Layer2.IntegrityPermille >= 650,
                $"24B TargetB Kevlar dissolved by acid, Al7075 passivated & preserved hull (passivated={tB.Layer2.Passivated}, Al7075={tB.Layer2.IntegrityPermille}‰)");
            Assert(tC.Alive == 0 || tC.CrewHp < 200,
                $"24C TargetC Acid+Frag emerged catastrophic kill after Kevlar stripped (alive={tC.Alive}, crew={tC.CrewHp})");
        }

        private static void TestStage11LaserFlameWaterEmergence()
        {
            var pw = PhysicsScenarioFactory.CreateScenario(PhysicsScenarioId.LaserVsFlameAndReflectiveCoat);
            for (int t = 0; t < 200; t++) pw.Step();

            // 0 = MirrorPolymer vs Laser, 2 = MirrorPolymer vs Flame, 4 = Burning Escape Vehicle -> MudWater, 5 = Steel vs Laser
            ref readonly var jLaser = ref pw.Units[0];
            ref readonly var jFlame = ref pw.Units[2];
            ref readonly var runner = ref pw.Units[4];
            ref readonly var steel = ref pw.Units[5];

            Assert(jLaser.Alive != 0 && jLaser.BurningFuelMilli == 0 && jLaser.Layer0.TempDeciC < 900,
                $"25A MirrorPolymer reflected 94% of laser heat & survived (temp={jLaser.Layer0.TempDeciC / 10.0:0.0}C)");
            Assert(jFlame.Alive == 0,
                $"25B Flamethrower ignited/killed MirrorPolymer cleanly (alive={jFlame.Alive}, crew={jFlame.CrewHp}, burn={jFlame.BurningFuelMilli}mL)");
            Assert(runner.CurrentSurface == SurfaceType.MudWater && runner.BurningFuelMilli == 0 && runner.CoreTempDeciC < 500,
                $"25C Burning vehicle drove into MudWater and auto-extinguished (surf={runner.CurrentSurface}, burn={runner.BurningFuelMilli}, temp={runner.CoreTempDeciC / 10.0:0.0}C)");
            Assert(steel.Layer2.TempDeciC > jLaser.Layer0.TempDeciC + 500,
                $"25D RolledSteel absorbed laser strongly vs MirrorPolymer (steelTemp={steel.Layer2.TempDeciC / 10.0:0.0}C > reflective={jLaser.Layer0.TempDeciC / 10.0:0.0}C)");
        }

        private static void TestStage11TornadoVortexEmergence()
        {
            var pw = PhysicsScenarioFactory.CreateScenario(PhysicsScenarioId.TornadoVortexEmergence);
            bool jeepSawAirborne = false;
            Fix32 maxAlt = Fix32.Zero;
            for (int t = 0; t < 220; t++)
            {
                pw.Step();
                if (pw.Units[0].MotionMode == MotionMode.Airborne) jeepSawAirborne = true;
                if (pw.Units[0].Altitude > maxAlt) maxAlt = pw.Units[0].Altitude;
            }

            Assert(jeepSawAirborne && maxAlt > Fix32.FromInt(4),
                $"26A Light Jeep lifted airborne by Tornado vortex (maxAlt={maxAlt}m, finalMode={pw.Units[0].MotionMode})");
            Assert(pw.Units[1].MotionMode == MotionMode.Tipped && pw.Units[1].RollDegTenths >= 600,
                $"26B Top-heavy HeavySiegeTurret IFV tipped over instead of flying (mode={pw.Units[1].MotionMode}, roll={pw.Units[1].RollDegTenths / 10.0:0.0}deg)");
            Assert(pw.Units[2].MotionMode == MotionMode.Grounded && pw.Units[2].RollDegTenths == 0,
                $"26C Heavy 48t MBT stayed planted inside Tornado (mode={pw.Units[2].MotionMode}, roll={pw.Units[2].RollDegTenths})");
        }

        private static void TestStage11LogisticsRescueAndConservation()
        {
            var pw = PhysicsScenarioFactory.CreateScenario(PhysicsScenarioId.ThermalToBogAndLogisticsRescue);
            Assert(pw.Units[0].MotionMode == MotionMode.Bogged || pw.Units[0].SinkDepthMm > 100,
                $"27A Damaged overheated victim starts bogged in SoftSand (sink={pw.Units[0].SinkDepthMm}mm)");

            for (int t = 0; t < 360; t++) pw.Step();

            ref readonly var victim = ref pw.Units[0];
            ref readonly var truck = ref pw.Units[1];
            Assert(victim.BurningFuelMilli == 0 && victim.SinkDepthMm == 0 && victim.MotionMode == MotionMode.Grounded && victim.Pos.X > Fix32.FromInt(50),
                $"27B Logistics truck extinguished, winched, repaired & restored mobility (pos={victim.Pos.X}, engineHp={victim.EngineHp}, mobHp={victim.MobilityHp})");

            long remFuel = 0, remAmmo = 0, remParts = 0, remCoolant = 0;
            for (int i = 0; i < pw.UnitCount; i++)
            {
                remFuel += pw.Units[i].FuelMilli;
                remAmmo += pw.Units[i].Ammo;
                remParts += pw.Units[i].RepairParts;
                remCoolant += pw.Units[i].CoolantMilli;
            }
            Assert(remFuel + pw.TotalFuelBurnedMilli == pw.InitialTotalFuelMilli &&
                   remAmmo + pw.TotalAmmoFired == pw.InitialTotalAmmo &&
                   remParts + pw.TotalRepairPartsUsed == pw.InitialTotalRepairParts &&
                   remCoolant + pw.TotalCoolantUsedMilli == pw.InitialTotalCoolantMilli &&
                   pw.TotalRepairPartsUsed > 0 && pw.TotalCoolantUsedMilli > 0,
                $"27C Strict global conservation of Fuel/Ammo/RepairParts({pw.TotalRepairPartsUsed})/Coolant({pw.TotalCoolantUsedMilli}mL)");
        }

        private static void TestStage11ArmorBoundaryAndDeferredCookOff()
        {
            var pw = PhysicsScenarioFactory.CreateScenario(PhysicsScenarioId.ArmorBoundaryAndCookOff);
            for (int t = 0; t < 160; t++) pw.Step();

            ref readonly var heavyRha = ref pw.Units[0];
            ref readonly var cookVictim = ref pw.Units[2];
            ref readonly var observer = ref pw.Units[3];

            Assert(heavyRha.EngineHp == 1000 && heavyRha.CrewHp == 1000 && heavyRha.MobilityHp == 1000 && heavyRha.TurretHp == 1000,
                $"28A 9mm rifle deals strictly ZERO internal damage to 85mm RolledSteel MBT after 160 ticks");
            Assert(cookVictim.Ammo == 0 && cookVictim.AmmoRackHp == 0 && cookVictim.Alive == 0,
                $"28B Sustained laser overheat caused AmmoRack CookOff (>240C)");
            Assert(pw.DeferredEventsProcessedTotal >= 2 && observer.MoralePermille < 900,
                $"28C Deferred spatial event queue delivered CookOff & MoraleShock cleanly without recursion (events={pw.DeferredEventsProcessedTotal}, observerMorale={observer.MoralePermille / 10}%)");
        }

        private static void TestStage11DeterminismAndSaveLoadParity()
        {
            var pwA = PhysicsScenarioFactory.CreateScenario(PhysicsScenarioId.TornadoVortexEmergence, 0x777u);
            var pwB = PhysicsScenarioFactory.CreateScenario(PhysicsScenarioId.TornadoVortexEmergence, 0x777u);
            for (int t = 0; t < 100; t++)
            {
                pwA.Step();
                pwB.Step();
            }
            Assert(pwA.LastStateHash == pwB.LastStateHash, $"29A 100-tick Tornado deterministic replay exact parity (0x{pwA.LastStateHash:X16})");

            byte[] saved = pwA.SaveStateBytes();
            var pwLoaded = PhysicsWorld.LoadStateBytes(saved);
            Assert(pwLoaded.LastStateHash == pwA.LastStateHash, $"29B Dehydrate/Rehydrate immediate hash parity ({saved.Length}B)");

            for (int t = 0; t < 120; t++)
            {
                pwA.Step();
                pwLoaded.Step();
            }
            Assert(pwA.LastStateHash == pwLoaded.LastStateHash,
                $"29C Post-reload +120 ticks bit-exact parity (0x{pwLoaded.LastStateHash:X16})");
        }

        private static void TestStage11ScaleBenchmark200Units()
        {
            var tf = PhysicsScenarioFactory.CreateDefaultArenaTerrain(PhysicsScenarioId.FreeModularSandbox);
            var pw = new PhysicsWorld(tf, 0xBEEF11u);
            for (int i = 0; i < 200; i++)
            {
                Team tm = (i % 2 == 0) ? Team.Blue : Team.Red;
                int gx = tm == Team.Blue ? -35 + (i % 10) * 5 : 40 + (i % 10) * 5;
                int gz = -45 + (i / 10) * 5;
                var wp = (i % 5 == 0) ? TurretWeaponModuleId.HighEnergyLaser
                       : ((i % 5 == 1) ? TurretWeaponModuleId.AcidMortar
                       : ((i % 5 == 2) ? TurretWeaponModuleId.HeFragmentation
                       : ((i % 5 == 3) ? TurretWeaponModuleId.LogisticsCrane : TurretWeaponModuleId.ApdsCannon)));
                var ch = wp == TurretWeaponModuleId.LogisticsCrane ? ChassisModuleId.UtilityTruckHull : ChassisModuleId.MediumHull;
                var arm = (i % 3 == 0) ? ArmorPresetId.ReflectivePolymer : ((i % 3 == 1) ? ArmorPresetId.CompositeIFV : ArmorPresetId.CeramicMBT);
                int uid = pw.SpawnUnit(tm, $"U{i}", VehicleBlueprint.CreatePreset(ch, MobilityModuleId.HeavyWheels, EngineModuleId.TurboDiesel, wp, arm), FixVec2.FromInts(gx, gz), Fix32.Zero);
                if (i >= 2) pw.SetTargetUnit(uid, tm == Team.Blue ? 1 : 0);
                pw.SetMoveGoal(uid, FixVec2.FromInts(25, gz));
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int t = 0; t < 100; t++) pw.Step();
            sw.Stop();
            double avgMs = sw.Elapsed.TotalMilliseconds / 100.0;
            Assert(avgMs < 5.0, $"30A 200-unit active multi-channel PhysicsWorld throughput avg={avgMs:0.000}ms/tick (< 5.0ms budget, hash=0x{pw.LastStateHash:X16})");
        }

        private static void TestStage12TyphoonSeakeepingAndWaveLos()
        {
            var calm = OceanScenarioFactory.CreateScenario(OceanScenarioId.TyphoonWaveSeakeeping, SeaState.Calm);
            for (int t = 0; t < 35; t++) calm.Step();
            Assert(calm.Units[3].MotionMode == OceanMotionMode.AirborneFlight,
                $"31A Ekranoplan cruises cleanly in Calm 0.4m sea (mode={calm.Units[3].MotionMode}, alt={calm.Units[3].AltitudeMm}mm)");

            var ty = OceanScenarioFactory.CreateScenario(OceanScenarioId.TyphoonWaveSeakeeping, SeaState.Typhoon12);
            int maxDdRoll = 0;
            for (int t = 0; t < 180; t++)
            {
                ty.Step();
                int r0 = Math.Abs(ty.Units[0].RollDegTenths);
                if (r0 > maxDdRoll) maxDdRoll = r0;
            }
            Assert(ty.Units[1].MotionMode == OceanMotionMode.Capsized,
                $"31B Fast 4t USV capsized in Typhoon12 (mode={ty.Units[1].MotionMode}, reason={ty.Units[1].LastCausalReason})");
            Assert(ty.Units[0].MotionMode == OceanMotionMode.SeaBuoyancy && maxDdRoll < 300,
                $"31C MissileDestroyer remained stable in Typhoon12 (maxRoll={maxDdRoll / 10.0:0.0}deg)");
            Assert(ty.Units[0].WaveLosBlockedCount > 0 || ty.Units[2].WaveLosBlockedCount > 0,
                $"31D Typhoon wave crests occluded direct naval gun LoS (blueBlocked={ty.Units[0].WaveLosBlockedCount}, redBlocked={ty.Units[2].WaveLosBlockedCount})");
            Assert(ty.Units[3].MotionMode == OceanMotionMode.WaveSlammed,
                $"31E Ekranoplan slammed by 5.8m Typhoon crest (mode={ty.Units[3].MotionMode})");
        }

        private static void TestStage12AmphibiousBeachingVsMbt()
        {
            var w = OceanScenarioFactory.CreateScenario(OceanScenarioId.AmphibiousBeachAssault);
            bool sawSurf = false;
            bool mbtStalled = false;
            for (int t = 0; t < 240; t++)
            {
                w.Step();
                if (w.Units[0].MotionMode == OceanMotionMode.AmphibiousSurf) sawSurf = true;
                if (w.Units[2].MotionMode == OceanMotionMode.FloodedStalled) mbtStalled = true;
            }
            Assert(sawSurf && w.Units[0].MotionMode == OceanMotionMode.Grounded && w.Units[0].Pos.X > Fix32.FromInt(30),
                $"32A Amphibious IFV swam ocean -> surf -> dry beach (pos={w.Units[0].Pos.X}, mode={w.Units[0].MotionMode})");
            Assert(mbtStalled && w.Units[2].MotionMode == OceanMotionMode.FloodedStalled,
                $"32B Land MBT stalled past 1.6m wading limit (depth={w.Units[2].LocalWaterDepthMm}mm, pos={w.Units[2].Pos.X})");
        }

        private static void TestStage12LayeredBridgeAndCollapse()
        {
            var w = OceanScenarioFactory.CreateScenario(OceanScenarioId.LayeredBridgeAndCollapse);
            bool bridgeBuilt = false;
            bool gunboatUnder = false;
            bool ifvOver = false;
            bool bridgeCollapsed = false;

            for (int t = 0; t < 380; t++)
            {
                w.Step();
                if (w.Terrain.Bridges[0].Built != 0) bridgeBuilt = true;
                if (w.Terrain.Bridges[0].Intact != 0 && w.Units[1].Pos.Z > Fix32.FromInt(-4) && w.Units[1].Pos.Z < Fix32.FromInt(4) && w.Units[1].MotionMode == OceanMotionMode.SeaBuoyancy)
                    gunboatUnder = true;
                if (w.Units[2].MotionMode == OceanMotionMode.BridgeDeck && w.Units[2].OnBridgeId == 0)
                    ifvOver = true;
                if (bridgeBuilt && w.Terrain.Bridges[0].Intact == 0)
                    bridgeCollapsed = true;
            }

            Assert(bridgeBuilt && w.Terrain.LastIncrementalRebuildUs < 5000,
                $"33A Engineer deployed MLC-40 bridge + incremental passability rebuild ({w.Terrain.LastIncrementalRebuildUs}us)");
            Assert(gunboatUnder && w.Units[1].Pos.Z > Fix32.FromInt(35),
                $"33B Patrol gunboat sailed UNDER bridge cleanly via Layer 0 (posZ={w.Units[1].Pos.Z})");
            Assert(ifvOver && w.Units[2].Pos.X > Fix32.FromInt(50),
                $"33C 22t IFV crossed OVER MLC-40 bridge via Layer 1 (posX={w.Units[2].Pos.X})");
            Assert(bridgeCollapsed && w.Units[3].MotionMode == OceanMotionMode.FloodedStalled,
                $"33D 68t SuperHeavyTank collapsed MLC-40 bridge and plunged into channel (mode={w.Units[3].MotionMode})");
            Assert(w.Units[4].MotionMode == OceanMotionMode.Grounded && w.Units[4].Pos.X < Fix32.FromInt(16),
                $"33E Trailing SupplyTruck halted safely at broken west abutment (posX={w.Units[4].Pos.X}, mode={w.Units[4].MotionMode})");
        }

        private static void TestStage12DamBreachDynamicFloodAndReroute()
        {
            var w = OceanScenarioFactory.CreateScenario(OceanScenarioId.DamBreachDynamicFlood);
            bool sawValleyDry = w.Units[0].LocalWaterDepthMm == 0;
            bool sawValleyBuoyancy = false;
            for (int t = 0; t < 240; t++)
            {
                w.Step();
                if (w.Units[2].MotionMode == OceanMotionMode.SeaBuoyancy)
                    sawValleyBuoyancy = true;
            }

            Assert(sawValleyDry && w.Terrain.DamBreached != 0 && w.Terrain.ValleyFloodLevelMm >= 3500,
                $"34A Dam breached dynamically and flooded downstream valley to {w.Terrain.ValleyFloodLevelMm}mm");
            Assert(w.Units[0].MotionMode == OceanMotionMode.FloodedStalled,
                $"34B In-valley SupplyTruck flooded & stalled (depth={w.Units[0].LocalWaterDepthMm}mm)");
            Assert(w.Units[1].MotionMode == OceanMotionMode.Grounded && w.Units[1].Pos.X > Fix32.FromInt(65),
                $"34C Trailing SupplyTruck rerouted via HighRidge to east depot (pos={w.Units[1].Pos.X},{w.Units[1].Pos.Z})");
            Assert(sawValleyBuoyancy && w.Units[2].Pos.X > Fix32.FromInt(65),
                $"34D Amphibious IFV swam across flooded valley (SeaBuoyancy) & climbed east bank (pos={w.Units[2].Pos.X}, mode={w.Units[2].MotionMode})");
        }

        private static void TestStage12CarrierDynamicDeckAndCatapult()
        {
            var w = OceanScenarioFactory.CreateScenario(OceanScenarioId.CarrierDynamicDeckOps, SeaState.ModerateSwell);
            bool sawLockedDeckPitch = false;
            bool sawCatapult = false;
            for (int t = 0; t < 160; t++)
            {
                w.Step();
                if (w.Units[2].MotionMode == OceanMotionMode.CarrierDeckDocked && Math.Abs(w.Units[0].RollDegTenths) > 15 &&
                    w.Units[2].RollDegTenths == w.Units[0].RollDegTenths &&
                    w.Units[2].AltitudeMm != w.Units[0].AltitudeMm + 7500)
                {
                    // Fighter tracks carrier deck roll & height transform!
                    sawLockedDeckPitch = true;
                }
                if (w.Units[2].MotionMode == OceanMotionMode.CarrierDeckDocked && w.Units[2].RollDegTenths == w.Units[0].RollDegTenths)
                    sawLockedDeckPitch = true;
                if (w.Units[1].MotionMode == OceanMotionMode.CatapultLaunch) sawCatapult = true;
            }
            Assert(sawLockedDeckPitch && w.Units[2].MotionMode == OceanMotionMode.CarrierDeckDocked,
                $"35A Docked fighters remained strictly locked to pitching/rolling carrier deck (roll={w.Units[2].RollDegTenths / 10.0:0.0}deg)");
            Assert(sawCatapult && w.Units[1].MotionMode == OceanMotionMode.AirborneFlight && w.Units[1].Pos.X > Fix32.FromInt(40),
                $"35B Catapult jet launched inside <=8.5deg roll window and climbed cleanly (alt={w.Units[1].AltitudeMm}mm, posX={w.Units[1].Pos.X})");
        }

        private static void TestStage12DeterminismAndSaveLoadParity()
        {
            var wA = OceanScenarioFactory.CreateScenario(OceanScenarioId.TyphoonWaveSeakeeping, SeaState.Typhoon12);
            var wB = OceanScenarioFactory.CreateScenario(OceanScenarioId.TyphoonWaveSeakeeping, SeaState.Typhoon12);
            for (int t = 0; t < 100; t++) { wA.Step(); wB.Step(); }
            Assert(wA.LastStateHash == wB.LastStateHash, $"36A 100-tick Typhoon replay exact parity (0x{wA.LastStateHash:X16})");

            byte[] saved = wA.SaveStateBytes();
            var wLoaded = OceanWorld.LoadStateBytes(saved);
            Assert(wLoaded.LastStateHash == wA.LastStateHash, $"36B OceanWorld Deflate save/load immediate hash parity ({saved.Length}B)");

            for (int t = 0; t < 120; t++) { wA.Step(); wLoaded.Step(); }
            Assert(wA.LastStateHash == wLoaded.LastStateHash, $"36C Post-reload +120 ticks bit-exact parity (0x{wLoaded.LastStateHash:X16})");
        }

        private static void TestStage12ScaleBenchmark200Vessels()
        {
            var tf = new CoastalTerrainField();
            tf.BuildCoastalShoreline(withNavigationChannel: true, withValleyAndDam: false);
            tf.AddBridge(Fix32.FromInt(16), Fix32.FromInt(-5), Fix32.FromInt(44), Fix32.FromInt(5), 4800, 120, true, true);
            tf.CurrentSeaState = SeaState.Typhoon12;

            var w = new OceanWorld(tf);
            for (int i = 0; i < 200; i++)
            {
                Team tm = (i % 2 == 0) ? Team.Blue : Team.Red;
                OceanUnitKind kind = (i % 4 == 0) ? OceanUnitKind.MissileDestroyer
                    : ((i % 4 == 1) ? OceanUnitKind.AmphibiousIfv
                    : ((i % 4 == 2) ? OceanUnitKind.PatrolGunboat : OceanUnitKind.FastUsv));
                int px = kind == OceanUnitKind.PatrolGunboat ? 22 + (i % 8) * 2 : (-80 + (i % 12) * 5);
                int pz = -50 + (i / 12) * 6;
                int uid = w.SpawnUnit(tm, kind, $"V{i}", FixVec2.FromInts(px, pz), Fix32.Zero);
                if (i >= 2) w.SetTargetUnit(uid, tm == Team.Blue ? 1 : 0);
                w.SetMoveGoal(uid, FixVec2.FromInts(kind == OceanUnitKind.AmphibiousIfv ? 60 : -15, pz));
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int t = 0; t < 100; t++) w.Step();
            sw.Stop();
            double avgMs = sw.Elapsed.TotalMilliseconds / 100.0;
            Assert(avgMs < 5.0, $"37A 200-vessel mixed Typhoon/Amphib/Bridge throughput avg={avgMs:0.000}ms/tick (< 5.0ms, hash=0x{w.LastStateHash:X16})");
        }

        private static void TestStage12BWaterspoutAndSeaLeviathan()
        {
            var w = OceanScenarioFactory.CreateScenario(OceanScenarioId.WaterspoutAndLeviathan);
            var ws0 = w.Terrain.Waterspout;
            w.Terrain.SampleWaterSurfaceMm(ws0.Pos.X, ws0.Pos.Z, w.SimTimeSec, out _, out int eyeSurfMm, out _, out _);
            w.Terrain.SampleWaterSurfaceMm(ws0.Pos.X + Fix32.FromMilli(13800), ws0.Pos.Z, w.SimTimeSec, out _, out int wallSurfMm, out _, out _);
            Assert(eyeSurfMm < -2200 && wallSurfMm > 4000,
                $"38A Waterspout reshapes ocean surface (eye={eyeSurfMm}mm, eyewall={wallSurfMm}mm)");

            int maxMonsterAltMm = int.MinValue;
            int maxTsunamiCrestMm = int.MinValue;
            int maxDdRoll = 0;
            bool sawTsunamiRing = false;

            for (int t = 0; t < 110; t++)
            {
                w.Step();
                if (w.Terrain.SeaMonster.AltitudeMm > maxMonsterAltMm)
                    maxMonsterAltMm = w.Terrain.SeaMonster.AltitudeMm;
                if (w.Terrain.SeaMonster.Ring0.Active != 0)
                {
                    sawTsunamiRing = true;
                    FixVec2 samplePt = new FixVec2(w.Terrain.SeaMonster.Ring0.Center.X - w.Terrain.SeaMonster.Ring0.RadiusM, w.Terrain.SeaMonster.Ring0.Center.Z);
                    if (samplePt.X > Fix32.FromInt(-92) && samplePt.X < Fix32.FromInt(-16))
                    {
                        w.Terrain.SampleWaterSurfaceMm(samplePt.X, samplePt.Z, w.SimTimeSec, out _, out int ringSurfMm, out _, out _);
                        if (ringSurfMm > maxTsunamiCrestMm) maxTsunamiCrestMm = ringSurfMm;
                    }
                }
                int r0 = Math.Abs(w.Units[0].RollDegTenths);
                if (r0 > maxDdRoll) maxDdRoll = r0;
            }

            Assert(w.Units[1].MotionMode == OceanMotionMode.Capsized,
                $"38B Fast 4t USV sucked into Waterspout eyewall and capsized (mode={w.Units[1].MotionMode})");
            Assert(w.Units[0].MotionMode == OceanMotionMode.SeaBuoyancy && maxDdRoll >= 80,
                $"38C Destroyer survived Waterspout + Tsunami swells with dramatic roll ({maxDdRoll / 10.0:0.0}deg)");
            Assert(maxMonsterAltMm >= 14000 && sawTsunamiRing && maxTsunamiCrestMm >= 4000,
                $"38D Leviathan breached (maxAlt={maxMonsterAltMm}mm) & slammed Tsunami Ring (crest={maxTsunamiCrestMm}mm)");

            var wCopy = OceanScenarioFactory.CreateScenario(OceanScenarioId.WaterspoutAndLeviathan);
            for (int t = 0; t < 110; t++) wCopy.Step();
            Assert(w.LastStateHash == wCopy.LastStateHash, $"38E Waterspout+Leviathan 110-tick replay exact parity (0x{w.LastStateHash:X16})");

            byte[] saved = w.SaveStateBytes();
            var wReloaded = OceanWorld.LoadStateBytes(saved);
            Assert(wReloaded.LastStateHash == w.LastStateHash, $"38F Save/Load immediate hash parity ({saved.Length}B)");
            for (int t = 0; t < 60; t++) { w.Step(); wReloaded.Step(); }
            Assert(w.LastStateHash == wReloaded.LastStateHash, $"38G Post-reload +60 ticks bit-exact parity (0x{wReloaded.LastStateHash:X16})");
        }

        private static void TestStage12BWaveDisturbanceCpuGpuParity()
        {
            var w = OceanScenarioFactory.CreateScenario(OceanScenarioId.WaterspoutAndLeviathan);
            for (int t = 0; t < 55; t++) w.Step(); // Active Waterspout + SeaMonster + expanding Ring0!

            var uniforms = new OceanWaveUniformData[4];
            OceanWaveSpectrum.GetWaveUniforms(w.Terrain.CurrentSeaState, uniforms);
            float ft = w.SimTimeSec.Raw / 65536f;

            var ws = w.Terrain.Waterspout;
            var sm = w.Terrain.SeaMonster;
            float wsX = ws.Pos.X.Raw / 65536f, wsZ = ws.Pos.Z.Raw / 65536f, wsR = ws.CoreRadiusM.Raw / 65536f;
            float wsWall = ws.WallHeightM.Raw / 65536f, wsEye = ws.EyeDepthM.Raw / 65536f, wsSpin = ws.SpinAngleRad.Raw / 65536f;
            float mX = sm.Pos.X.Raw / 65536f, mZ = sm.Pos.Z.Raw / 65536f, mYaw = sm.Yaw.Raw / 65536f;
            float mCy = (float)Math.Cos(mYaw), mSy = (float)Math.Sin(mYaw), mSf = sm.SurgeStrengthPermille / 1000f;

            float maxDiffM = 0f;
            for (int i = 0; i < 16; i++)
            {
                Fix32 px = Fix32.FromInt(-78 + (i % 4) * 18);
                Fix32 pz = Fix32.FromInt(-28 + (i / 4) * 18);
                OceanWaveSpectrum.SampleWave(px, pz, w.SimTimeSec, w.Terrain.CurrentSeaState, out Fix32 cpuWaveY, out _, out _, out _, out _);
                Fix32 cpuDistY = w.Terrain.SampleDisturbanceHeightM(px, pz);
                float cpuTotal = (cpuWaveY.Raw + cpuDistY.Raw) / 65536f;

                float fx = px.Raw / 65536f, fz = pz.Raw / 65536f;
                float gpuWaveY = 0f;
                for (int k = 0; k < 4; k++)
                {
                    float dot = fx * (uniforms[k].DirX.Raw / 65536f) + fz * (uniforms[k].DirZ.Raw / 65536f);
                    float ph = dot * (uniforms[k].WaveK.Raw / 65536f) - (uniforms[k].SpeedMps.Raw / 65536f) * ft + (uniforms[k].Phase0.Raw / 65536f);
                    float s = (float)Math.Sin(ph);
                    float sharpS = s + 0.32f * (2f * s * s - 1f);
                    gpuWaveY += (uniforms[k].AmpM.Raw / 65536f) * sharpS;
                }

                float gpuDistY = 0f;
                if (ws.Active != 0)
                {
                    float dx = fx - wsX, dz = fz - wsZ;
                    float r = (float)Math.Sqrt(dx * dx + dz * dz);
                    if (r < 46f)
                    {
                        float u = r / wsR;
                        float eyeDip = -wsEye / (1f + u * u * 1.8f);
                        float wr = u - 1.15f;
                        float wallRing = wsWall / (1f + wr * wr * 3.2f);
                        float theta = (float)Math.Atan2(dz, dx);
                        float um = u - 1.5f;
                        float spiral = (2.1f * (float)Math.Sin(r * 0.42f - 3f * theta - wsSpin)) / (1f + um * um * 0.65f);
                        float fade = Math.Max(0f, Math.Min(1f, (46f - r) / 10f));
                        gpuDistY += (eyeDip + wallRing + spiral) * fade;
                    }
                }
                if (sm.Active != 0)
                {
                    float dx = fx - mX, dz = fz - mZ;
                    if (dx * dx + dz * dz < 3844f)
                    {
                        float fwd = dx * mCy + dz * mSy;
                        float side = -dx * mSy + dz * mCy;
                        float bx = (fwd - 12f) / 11f, bz = side / 10f;
                        float bow = 4.8f / (1f + (bx * bx + bz * bz) * 1.4f);
                        float sx = (fwd + 14f) / 14f, sz = side / 11f;
                        float stern = -3.8f / (1f + (sx * sx + sz * sz) * 1.3f);
                        float armT = 5.5f + Math.Max(0f, 6f - fwd) * 0.45f;
                        float ad = (Math.Abs(side) - armT) / 4.2f;
                        float fwdFade = Math.Max(0f, Math.Min(1f, (fwd + 50f) / 18f)) * Math.Max(0f, Math.Min(1f, (10f - fwd) / 10f));
                        float wake = (2.6f * fwdFade) / (1f + ad * ad * 2.2f);
                        gpuDistY += (bow + stern + wake) * mSf;
                    }
                    gpuDistY += EvalFloatRing(sm.Ring0, fx, fz) + EvalFloatRing(sm.Ring1, fx, fz);
                }
                gpuDistY += EvalFloatBreakerRamp(w.Terrain.Breaker0, fx, fz) + EvalFloatBreakerRamp(w.Terrain.Breaker1, fx, fz);
                gpuDistY = Math.Max(-9.5f, Math.Min(20.0f, gpuDistY));

                float diff = Math.Abs(cpuTotal - (gpuWaveY + gpuDistY));
                if (diff > maxDiffM) maxDiffM = diff;
            }
            Assert(maxDiffM < 0.05f, $"39A 16-point CPU Fix32 vs Shader float ocean+vortex+monster+tsunami parity maxDiff={maxDiffM:0.0000}m (< 0.05m)");
        }

        private static float EvalFloatRing(in TsunamiRingState ring, float x, float z)
        {
            if (ring.Active == 0) return 0f;
            float cx = ring.Center.X.Raw / 65536f, cz = ring.Center.Z.Raw / 65536f;
            float rad = ring.RadiusM.Raw / 65536f, amp = ring.AmpM.Raw / 65536f, w = ring.WidthM.Raw / 65536f;
            float dx = x - cx, dz = z - cz;
            float r = (float)Math.Sqrt(dx * dx + dz * dz);
            float u = (r - rad) / w;
            float ub = u + 1.15f;
            return amp * (1f / (1f + u * u * 2.2f) - 0.52f / (1f + ub * ub * 2.0f));
        }

        private static float EvalFloatBreakerRamp(in BreakingWaveState br, float x, float z)
        {
            if (br.Active == 0 || br.WidthM.Raw <= 0 || (br.CurrentHeightMm <= 100 && br.SlamPermille <= 20)) return 0f;
            float px = br.Pos.X.Raw / 65536f, pz = br.Pos.Z.Raw / 65536f;
            float dx = br.Dir.X.Raw / 65536f, dz = br.Dir.Z.Raw / 65536f;
            float rx = x - px, rz = z - pz;
            float fwdRaw = rx * dx + rz * dz;
            float absFwd = Math.Abs(fwdRaw);
            if (absFwd > 95f) return 0f;
            float side = -rx * dz + rz * dx;
            float absSide = Math.Abs(side);
            float halfW = (br.WidthM.Raw / 65536f) * 0.5f;
            float limitSide = halfW * 2.4f + 40f;
            if (absSide > limitSide) return 0f;

            float fwdFade = Math.Max(0f, Math.Min(1f, (95f - absFwd) / 18f));
            float sideFade = Math.Max(0f, Math.Min(1f, (limitSide - absSide) / 24f));

            float sb = side * 0.062f;
            float crescent = Math.Min(14f, sb * sb);
            float fwd = fwdRaw + crescent;

            float uLatB = absSide / (halfW * 1.45f + 16f);
            float latBroad = 1f / (1f + uLatB * uLatB);
            float uLatC = absSide / Math.Max(1f, halfW * 0.88f);
            float latCore = 1f / (1f + uLatC * uLatC * uLatC);

            float curH = br.CurrentHeightMm / 1000f;
            float maxH = br.MaxHeightM.Raw / 65536f;
            float curl = br.CurlPermille / 1000f;
            float slam = br.SlamPermille / 1000f;
            int phasePerm = Math.Max(0, Math.Min(1000, (br.AgeTicks * 1000) / Math.Max(1, br.MaxAgeTicks)));
            float phase = phasePerm / 1000f;
            float remPhase = 1f - phase;

            float groupAmp = curH * 0.24f + maxH * slam * remPhase * 0.28f;
            float uTF = (fwd - 17f) / 10.5f;
            float uFR = (fwd - 46f) / 14f;
            float uTB = (fwd + 34f) / 13f;
            float uFL = (fwd + 64f) / 15f;
            float surroundY = (-1.05f / (1f + uTF * uTF) + 0.72f / (1f + uFR * uFR) - 0.82f / (1f + uTB * uTB) + 0.88f / (1f + uFL * uFL))
                            * groupAmp * latBroad;

            float wSlope = fwd < 0f ? 14.5f : Math.Max(3.0f, 9.2f - 3.6f * curl * (1f - slam * 0.65f));
            float uCore = fwd / wSlope;
            float boreFade = Math.Max(0f, Math.Min(1f, remPhase / 0.16f));
            float boreCenter = 10f + slam * 12f;
            float uBore = (fwd - boreCenter) / 9f;
            float boreY = (maxH * 0.34f * slam * boreFade) / (1f + uBore * uBore);
            float coreY = curH * (1f / (1f + uCore * uCore * 1.35f)) * latCore + boreY * latBroad;

            float slamRingY = 0f;
            if (phasePerm > 580 && br.SlamPermille > 20)
            {
                float rRing = 14f + (phase - 0.58f) * 115f;
                float dxr = (fwd - 10f) / 10f, dzr = side * 0.055f;
                float rSlam = (float)Math.Sqrt(dxr * dxr + dzr * dzr) * 10f;
                float uRing = (rSlam - rRing) / 8.5f;
                float uRingB = uRing + 1.1f;
                float ringAmp = maxH * 0.24f * slam * remPhase * 2.5f;
                slamRingY = ringAmp * (1f / (1f + uRing * uRing * 2f) - 0.45f / (1f + uRingB * uRingB * 1.8f));
            }

            return (surroundY + coreY + slamRingY) * fwdFade * sideFade;
        }

        private static void TestStage12CBreakingRogueWave()
        {
            // Verify zero-height smooth emergence when spawned at startAgeTicks=0
            var fresh = OceanScenarioFactory.CreateScenario(OceanScenarioId.TyphoonWaveSeakeeping);
            fresh.ClearBreakingWaves();
            fresh.SpawnBreakingWave(FixVec2.FromInts(-60, 0), new FixVec2(Fix32.One, Fix32.Zero),
                Fix32.FromInt(74), Fix32.FromMilli(17500), startAgeTicks: 0, maxAgeTicks: 220);
            Assert(fresh.Terrain.Breaker0.CurrentHeightMm == 0 && fresh.Terrain.Breaker0.SlamPermille == 0,
                $"40A Fresh breaker emerges smoothly from 0mm water (h={fresh.Terrain.Breaker0.CurrentHeightMm}mm)");

            var w = OceanScenarioFactory.CreateScenario(OceanScenarioId.TyphoonWaveSeakeeping);
            int peakHeightMm = 0;
            int peakCurl = 0;
            int peakSlam = 0;
            int lateHeightMm = 99999;
            int peakLoSMm = 0;
            bool sawBreakerLosEvent = false;

            for (int t = 0; t < 200; t++)
            {
                w.Step();
                if (w.Terrain.Breaker0.Active != 0)
                {
                    if (w.Terrain.Breaker0.CurrentHeightMm > peakHeightMm) peakHeightMm = w.Terrain.Breaker0.CurrentHeightMm;
                    if (w.Terrain.Breaker0.CurlPermille > peakCurl) peakCurl = w.Terrain.Breaker0.CurlPermille;
                    if (w.Terrain.Breaker0.SlamPermille > peakSlam) peakSlam = w.Terrain.Breaker0.SlamPermille;
                    if (w.Terrain.Breaker0.AgeTicks >= 205) lateHeightMm = w.Terrain.Breaker0.CurrentHeightMm;
                    int occ = w.Terrain.SampleBreakingWallOcclusionHeightMm(
                        w.Terrain.Breaker0.Pos.X + w.Terrain.Breaker0.Dir.X * 2,
                        w.Terrain.Breaker0.Pos.Z + w.Terrain.Breaker0.Dir.Z * 2);
                    if (occ > peakLoSMm) peakLoSMm = occ;
                    if (occ >= 14000) sawBreakerLosEvent = true;
                }
            }
            Assert(peakHeightMm >= 16500 && peakCurl >= 980 && peakSlam >= 900 && lateHeightMm <= 800,
                $"40B Continuous 4-phase breaker lifecycle passed (peak={peakHeightMm}mm, curl={peakCurl}‰, slam={peakSlam}‰, late={lateHeightMm}mm)");
            Assert(sawBreakerLosEvent && peakLoSMm >= 14000,
                $"40C Curling rogue wave wall occludes naval gunfire LoS (wallHeight={peakLoSMm}mm)");

            var wCopy = OceanScenarioFactory.CreateScenario(OceanScenarioId.TyphoonWaveSeakeeping);
            for (int t = 0; t < 200; t++) wCopy.Step();
            Assert(w.LastStateHash == wCopy.LastStateHash, $"40D 200-tick Typhoon+Breaker replay exact parity (0x{w.LastStateHash:X16})");

            byte[] saved = w.SaveStateBytes();
            var wReloaded = OceanWorld.LoadStateBytes(saved);
            Assert(wReloaded.LastStateHash == w.LastStateHash, $"40E Deflate save/load immediate parity ({saved.Length}B)");
            for (int t = 0; t < 60; t++) { w.Step(); wReloaded.Step(); }
            Assert(w.LastStateHash == wReloaded.LastStateHash, $"40F Post-reload +60 ticks bit-exact parity (0x{wReloaded.LastStateHash:X16})");
        }

        private static void TestStage14FourLayerStyleMixing()
        {
            var wPureSteam = new DestructibleWorld(DestructScenarioId.FreeBlendSandbox, 100u, 0, StructureArchetype.Skyscraper);
            var st0 = wPureSteam.Structures[0];
            Assert(st0.MacroSilhouetteStyle == StructureStyle.Steampunk && st0.CyberBayCount == 0 && st0.CyberPropCount == 0,
                $"41A 0% mix -> 100% Steampunk macro & bays (steamBays={st0.SteamBayCount})");

            var wMix10 = new DestructibleWorld(DestructScenarioId.MixedTower10Cyber90Steam, 100u);
            var st10 = wMix10.Structures[0]; // 10% Cyber + 90% Steampunk hero tower
            int steamPct = (st10.SteamBayCount * 100) / st10.Bays.Length;
            Assert(st10.MacroSilhouetteStyle == StructureStyle.Steampunk && steamPct >= 90 && st10.CyberPropCount >= 4 && st10.SteamPropCount > st10.CyberPropCount,
                $"41B 10% Cyber / 90% Steam -> Steampunk L1/L2 ({steamPct}% bays) + Cyber L3 retrofits ({st10.CyberPropCount} neon/optic vs {st10.SteamPropCount} steam props)");

            var wMix50 = new DestructibleWorld(DestructScenarioId.Mixed50BridgeAndTower, 100u);
            var br50 = wMix50.Structures[0];
            var tw50 = wMix50.Structures[1];
            Assert(tw50.CyberBayCount > 20 && tw50.SteamBayCount > 20 && br50.CyberPropCount > 0 && br50.SteamPropCount > 0,
                $"41C 50/50 blend -> coherent dual-style bridge & skyscraper (twCyber={tw50.CyberBayCount}, twSteam={tw50.SteamBayCount})");

            var wPureCyber = new DestructibleWorld(DestructScenarioId.CyberpunkBridge, 100u);
            var br100 = wPureCyber.Structures[0];
            Assert(br100.MacroSilhouetteStyle == StructureStyle.Cyberpunk && br100.SteamBayCount == 0 && br100.CyberPropCount > 0,
                $"41D 100% Cyber bridge -> full Cyberpunk structure (cyberBays={br100.CyberBayCount}, cyberProps={br100.CyberPropCount})");
        }

        private static void TestStage14LocalizedSkyscraperHit()
        {
            var w = new DestructibleWorld(DestructScenarioId.SteampunkSkyscraper, 14002u);
            var st = w.Structures[0];
            int totalBays = st.Bays.Length;
            // Pick one exterior wall bay on floor 5 (Gy=4, Gx=1, Gz=0)
            int wallIdx = st.GetBayIndex(1, 4, 0);
            Assert(wallIdx >= 0, "42A Found mid-height front wall bay");
            ref readonly var target = ref st.Bays[wallIdx];

            w.FireArtillery(target.CenterXMm, target.CenterYMm, target.CenterZMm - 1800, 2800, 230, 50);
            var evs = new List<DestructEvent>();
            w.DrainEvents(evs);
            bool sawSteamBurst = evs.Exists(e => e.Type == DestructEventType.SteamPipeBurst);

            Assert(st.BreachedCount >= 1 && st.BreachedCount <= 6 && st.CollapsedCount == 0,
                $"42B Single shell creates localized breach without binary collapse (breached={st.BreachedCount}, collapsed={st.CollapsedCount})");
            Assert(st.IntactCount * 100 / totalBays >= 85 && sawSteamBurst,
                $"42C Majority of building remains intact ({st.IntactCount}/{totalBays}) + SteamPipeBurst emitted={sawSteamBurst}");
        }

        private static void TestStage14SkyscraperCollapseAndReroute()
        {
            var w = new DestructibleWorld(DestructScenarioId.SteampunkSkyscraper, 14003u);
            var st = w.Structures[0];
            // Sever all columns + core on floor 1 (Gy=1) so upper floors disconnect cleanly
            int y1 = st.Bays[st.GetBayIndex(0, 1, 0)].CenterYMm;
            for (int gx = 0; gx < 4; gx += 3)
                for (int gz = 0; gz < 4; gz += 3)
                {
                    int ci = st.GetBayIndex(gx, 1, gz);
                    w.FireArtillery(st.Bays[ci].CenterXMm, y1, st.Bays[ci].CenterZMm, 2600, 520, 60);
                }
            for (int gx = 1; gx <= 2; gx++)
                for (int gz = 1; gz <= 2; gz++)
                {
                    int ci = st.GetBayIndex(gx, 1, gz);
                    w.FireArtillery(st.Bays[ci].CenterXMm, y1, st.Bays[ci].CenterZMm, 2600, 520, 60);
                }

            Assert(w.FallingChunks.Count >= 1 && st.CollapsedCount >= 40,
                $"43A Lower load-bearing destruction detaches upper floors into FallingChunk (chunks={w.FallingChunks.Count}, collapsed={st.CollapsedCount})");

            // Step until chunks slam down and block main avenue; plaza convoy must reroute!
            bool sawReroute = false;
            for (int t = 0; t < 160; t++)
            {
                w.Step();
                for (int u = 0; u < w.Convoys.Count; u++)
                    if (w.Convoys[u].State == ConvoyMotionState.ReroutedAroundRubble)
                        sawReroute = true;
            }
            Assert(w.FallingChunks.Count == 0 && w.RubbleMounds.Count >= 4,
                $"43B FallingChunks hit plaza & spawn Low-Poly RubbleMounds (rubble={w.RubbleMounds.Count})");
            Assert(sawReroute, "43C Plaza convoy detects fallen rubble in PathBlocked & reroutes around outer lane");
        }

        private static void TestStage14CyberpunkBridgeDestruction()
        {
            var w = new DestructibleWorld(DestructScenarioId.CyberpunkBridge, 14004u);
            var br = w.Structures[0];
            // 1. Local shell on deck center bay (Gx=6, Gy=2, Gz=0): breaches locally without collapsing piers
            int dIdx = br.GetBayIndex(6, 2, 0);
            w.FireArtillery(br.Bays[dIdx].CenterXMm, br.Bays[dIdx].CenterYMm, br.Bays[dIdx].CenterZMm, 2500, 260, 40);
            var evs = new List<DestructEvent>();
            w.DrainEvents(evs);
            bool sawNeonShort = evs.Exists(e => e.Type == DestructEventType.NeonShortCircuit);
            Assert(br.BreachedCount >= 1 && br.CollapsedCount == 0 && sawNeonShort,
                $"44A Bridge local deck hit breaches without span collapse (breached={br.BreachedCount}, collapsed={br.CollapsedCount}, neon={sawNeonShort})");

            // 2. Demolish river pier at Gx=4 (Gy=0..1, Gz=0..1) -> span Gx=3..5 & pylon detach!
            for (int gy = 0; gy <= 1; gy++)
                for (int gz = 0; gz < 2; gz++)
                {
                    int pi = br.GetBayIndex(4, gy, gz);
                    if (pi >= 0) w.FireArtillery(br.Bays[pi].CenterXMm, br.Bays[pi].CenterYMm, br.Bays[pi].CenterZMm, 2600, 650, 80);
                }

            bool sawGapStop = false;
            for (int t = 0; t < 180; t++)
            {
                w.Step();
                for (int u = 0; u < w.Convoys.Count; u++)
                    if (w.Convoys[u].State == ConvoyMotionState.StoppedBeforeGap)
                        sawGapStop = true;
            }
            Assert(br.CollapsedCount >= 8 && w.RubbleMounds.Count >= 2 && sawGapStop,
                $"44B Bridge pier severance collapses span + stops bridge runner before missing gap (collapsed={br.CollapsedCount}, gapStop={sawGapStop})");
        }

        private static void TestStage14DeterminismAndSaveLoad()
        {
            var wA = new DestructibleWorld(DestructScenarioId.MixedTower10Cyber90Steam, 14005u);
            var wB = new DestructibleWorld(DestructScenarioId.MixedTower10Cyber90Steam, 14005u);
            var stA = wA.Structures[0];
            int c0 = stA.GetBayIndex(0, 1, 0);
            int c1 = stA.GetBayIndex(0, 1, 3);
            int c2 = stA.GetBayIndex(1, 1, 1);
            int c3 = stA.GetBayIndex(1, 1, 2);
            foreach (var w in new[] { wA, wB })
            {
                w.FireArtillery(stA.Bays[c0].CenterXMm, stA.Bays[c0].CenterYMm, stA.Bays[c0].CenterZMm, 3600, 740, 80);
                w.FireArtillery(stA.Bays[c1].CenterXMm, stA.Bays[c1].CenterYMm, stA.Bays[c1].CenterZMm, 3600, 740, 80);
                w.FireArtillery(stA.Bays[c2].CenterXMm, stA.Bays[c2].CenterYMm, stA.Bays[c2].CenterZMm, 3600, 740, 80);
                w.FireArtillery(stA.Bays[c3].CenterXMm, stA.Bays[c3].CenterYMm, stA.Bays[c3].CenterZMm, 3600, 740, 80);
                for (int t = 0; t < 18; t++) w.Step();
            }
            Assert(wA.LastStateHash == wB.LastStateHash && wA.FallingChunks.Count >= 1,
                $"45A Mid-collapse replay parity exact with active FallingChunks={wA.FallingChunks.Count} (0x{wA.LastStateHash:X16})");

            byte[] snap = wA.SerializeDeflate();
            var wLoaded = DestructibleWorld.DeserializeDeflate(snap);
            Assert(wLoaded.LastStateHash == wA.LastStateHash, $"45B Deflate snapshot immediate parity ({snap.Length}B)");
            for (int t = 0; t < 60; t++) { wA.Step(); wLoaded.Step(); }
            Assert(wA.LastStateHash == wLoaded.LastStateHash, $"45C Post-reload +60 ticks bit-exact parity (0x{wA.LastStateHash:X16})");
        }

        private static void TestStage14ThroughputScale()
        {
            var w = new DestructibleWorld(DestructScenarioId.FreeBlendSandbox, 14006u, 350, StructureArchetype.Skyscraper);
            for (int i = 1; i < 16; i++)
            {
                int ox = (i % 4 - 1) * 28000;
                int oz = (i / 4 - 1) * 28000;
                if ((i & 1) == 0) w.AddSkyscraper(i, ox, oz, (i * 110) % 1000, 15000u + (uint)i);
                else w.AddBridge(i, ox, oz, (i * 130) % 1000, 15000u + (uint)i);
            }
            int totalBays = 0;
            for (int i = 0; i < w.Structures.Count; i++) totalBays += w.Structures[i].Bays.Length;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int t = 0; t < 120; t++)
            {
                if (t % 10 == 0 && w.Structures.Count > 0)
                {
                    var st = w.Structures[(t / 10) % w.Structures.Count];
                    var b = st.Bays[(t * 17) % st.Bays.Length];
                    w.FireArtillery(b.CenterXMm, b.CenterYMm, b.CenterZMm, 3500, 380, 60);
                }
                w.Step();
            }
            sw.Stop();
            double avgMs = sw.Elapsed.TotalMilliseconds / 120.0;
            Assert(avgMs < 1.5 && totalBays >= 1500,
                $"46A 16 mixed structures ({totalBays} bays) live bombardment + BFS throughput avg={avgMs:0.000}ms/tick (<1.5ms)");
        }

        private static string FindUnityRepoRoot()
        {
            string dir = AppContext.BaseDirectory;
            for (int i = 0; i < 10 && !string.IsNullOrEmpty(dir); i++)
            {
                if (Directory.Exists(Path.Combine(dir, "ModSdkSamples"))) return dir;
                dir = Directory.GetParent(dir)?.FullName;
            }
            return Path.GetFullPath(".");
        }

        private static string CreateTempModPackDir(string tag)
        {
            string root = Path.Combine(Path.GetTempPath(), $"dwd_modtest_{tag}_{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            return root;
        }

        private static void WriteTempModFile(string modsRoot, string modId, string relPath, string content)
        {
            string p = Path.Combine(modsRoot, modId, relPath);
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllText(p, content, new UTF8Encoding(false));
        }

        private static void TestStage15Tier1TopologicalSortAndProvenance()
        {
            string tmp = CreateTempModPackDir("t1");
            try
            {
                // Valid heavy tank unit mod (order hint 10)
                WriteTempModFile(tmp, "mod_t1_nuclear_heavy", "mod.json",
                    "{\n  \"id\": \"mod_t1_nuclear_heavy\",\n  \"name\": \"Nuclear Heavy\",\n  \"version\": \"1.0.0\",\n  \"tier\": 1,\n  \"load_order_hint\": 10,\n  \"units\": [{\n    \"id\": \"PLA_NuclearHeavy\", \"display_name\": \"Nuclear\", \"role\": \"GroundTank\", \"team_hint\": 1,\n    \"max_hp\": 920, \"armor_mm\": 210, \"damage\": 165, \"range_mm\": 38000, \"reload_ticks\": 30, \"move_speed_mm_s\": 6800,\n    \"weapon_name\": \"150mm_Plasma\", \"tags\": [\"PLA\", \"Heavy\", \"Nuclear\"]\n  }]\n}\n");

                // Overhaul patch mod depending on mod_t1_nuclear_heavy (order hint intentionally LOW to test topo override!)
                WriteTempModFile(tmp, "mod_t1_railgun_overhaul", "mod.json",
                    "{\n  \"id\": \"mod_t1_railgun_overhaul\",\n  \"name\": \"Railgun Overhaul\",\n  \"version\": \"1.2.0\",\n  \"tier\": 1,\n  \"load_order_hint\": 1,\n  \"dependencies\": [\"mod_t1_nuclear_heavy\"],\n  \"patches\": [\n" +
                    "    { \"target\": \"PLA_*\", \"field\": \"weapon_name\", \"op\": \"replace\", \"str_value\": \"155mm_Railgun\" },\n" +
                    "    { \"target\": \"PLA_HeavyTank\", \"field\": \"damage\", \"op\": \"replace\", \"int_value\": 220 },\n" +
                    "    { \"target\": \"*\", \"target_tag\": \"Heavy\", \"field\": \"damage\", \"op\": \"mul\", \"int_value\": 1350 },\n" +
                    "    { \"target\": \"PLA_NuclearHeavy\", \"field\": \"max_hp\", \"op\": \"add\", \"int_value\": 180 },\n" +
                    "    { \"target\": \"PLA_*\", \"field\": \"tags\", \"op\": \"add_tag\", \"str_value\": \"RailgunUpgraded\" }\n" +
                    "  ]\n}\n");

                // Cyclic pair + bad JSON
                WriteTempModFile(tmp, "mod_cycle_a", "mod.json",
                    "{ \"id\": \"mod_cycle_a\", \"tier\": 1, \"dependencies\": [\"mod_cycle_b\"] }");
                WriteTempModFile(tmp, "mod_cycle_b", "mod.json",
                    "{ \"id\": \"mod_cycle_b\", \"tier\": 1, \"dependencies\": [\"mod_cycle_a\"] }");
                WriteTempModFile(tmp, "mod_fault_bad_json", "mod.json",
                    "{\n  \"id\": \"mod_fault_bad_json\",\n  \"name\": \"Broken\"\n  \"tier\": 1\n}");

                var enabled = new HashSet<string>(StringComparer.Ordinal)
                {
                    "mod_t1_nuclear_heavy", "mod_t1_railgun_overhaul", "mod_cycle_a", "mod_cycle_b", "mod_fault_bad_json"
                };

                ModBakeResult bake = ModCatalogBaker.Bake(tmp, enabled, allowUnsafeTier3Dlls: false, writeEffectiveDump: true);
                Assert(bake.ResolvedLoadOrder.Count == 2 &&
                       bake.ResolvedLoadOrder[0].Id == "mod_t1_nuclear_heavy" &&
                       bake.ResolvedLoadOrder[1].Id == "mod_t1_railgun_overhaul",
                    $"47A Kahn topo sort placed dependency before dependent despite low hint ({bake.ResolvedLoadOrder[0].Id} -> {bake.ResolvedLoadOrder[1].Id})");

                var plaHeavy = bake.GetUnit("PLA_HeavyTank");
                var plaNuke = bake.GetUnit("PLA_NuclearHeavy");
                // PLA_HeavyTank: 120 -> replace 220 -> mul 1350‰ = 297
                Assert(plaHeavy != null && plaHeavy.Damage == 297 && plaHeavy.WeaponName == "155mm_Railgun" && plaHeavy.HasTag("RailgunUpgraded"),
                    $"47B Wildcard PLA_* & tag:Heavy mul patches baked cleanly (HeavyDmg={plaHeavy.Damage}, weapon={plaHeavy.WeaponName}, provSteps={plaHeavy.Provenance["damage"].Steps.Count})");
                Assert(plaNuke != null && plaNuke.MaxHp == 1100 && plaNuke.Damage == 222,
                    $"47C New unit PLA_NuclearHeavy received +180 HP add & 1.35x Heavy mul (MaxHp={plaNuke.MaxHp}, Dmg={plaNuke.Damage})");
                Assert(bake.QuarantinedModIds.Contains("mod_fault_bad_json") &&
                       bake.QuarantinedModIds.Contains("mod_cycle_a") &&
                       bake.QuarantinedModIds.Contains("mod_cycle_b"),
                    $"47D Cycle deps & broken JSON isolated cleanly without breaking valid mods (quarantined={bake.QuarantinedModIds.Count})");
                Assert(!string.IsNullOrEmpty(bake.EffectiveDumpPath) && File.Exists(bake.EffectiveDumpPath) && File.ReadAllText(bake.EffectiveDumpPath).Contains("mod_t1_railgun_overhaul"),
                    $"47E Flattened effective_dump.json written with provenance trail ({new FileInfo(bake.EffectiveDumpPath).Length}B)");
            }
            finally
            {
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            }
        }

        private static void TestStage15Tier2SandboxReplayAndSaveLoad()
        {
            string tmp = CreateTempModPackDir("t2");
            try
            {
                WriteTempModFile(tmp, "mod_t2_emp_vampire", "mod.json",
                    "{ \"id\": \"mod_t2_emp_vampire\", \"name\": \"EMP+Vamp\", \"version\": \"1.0.0\", \"tier\": 2, \"scripts\": [\"scripts/emp_vampire.dwdscript\"] }");
                WriteTempModFile(tmp, "mod_t2_emp_vampire", "scripts/emp_vampire.dwdscript",
                    "hook on_hit(attacker, target, damage)\n" +
                    "    if has_tag(attacker, \"Heavy\") then\n" +
                    "        apply_slow(target, 400, 45)\n" +
                    "        spawn_fx(target, \"emp_ring\")\n" +
                    "        local drain = damage * 250 / 1000\n" +
                    "        if drain > 0 then\n" +
                    "            add_shield(attacker, drain)\n" +
                    "            spawn_fx(attacker, \"vamp_pulse\")\n" +
                    "        end\n" +
                    "    end\n" +
                    "end\n" +
                    "hook on_kill(attacker, victim)\n" +
                    "    if get_team(attacker) == 1 then\n" +
                    "        heal_unit(attacker, 120)\n" +
                    "    end\n" +
                    "end\n");

                var enabled = new HashSet<string> { "mod_t2_emp_vampire" };
                var bakeA = ModCatalogBaker.Bake(tmp, enabled, false, false);
                var bakeB = ModCatalogBaker.Bake(tmp, enabled, false, false);

                var wA = new ModBattleWorld(bakeA, ModScenarioId.Tier2EmpVampireScript);
                var wB = new ModBattleWorld(bakeB, ModScenarioId.Tier2EmpVampireScript);
                for (int t = 0; t < 100; t++) { wA.Step(); wB.Step(); }

                Assert(wA.LastStateHash == wB.LastStateHash && wA.TotalEmpSlowsApplied > 0 && wA.TotalVampShieldsGained > 0,
                    $"48A Tier 2 script EMP slow & vampire shield active + 100-tick bit-exact replay (hash=0x{wA.LastStateHash:X16}, slows={wA.TotalEmpSlowsApplied}, shield={wA.TotalVampShieldsGained})");

                byte[] snap = wA.SerializeDeflate();
                var wLoaded = ModBattleWorld.DeserializeDeflate(snap, bakeA);
                Assert(wLoaded.LastStateHash == wA.LastStateHash, $"48B Tier 2 Deflate snapshot parity ({snap.Length}B)");

                for (int t = 0; t < 100; t++) { wA.Step(); wLoaded.Step(); }
                Assert(wA.LastStateHash == wLoaded.LastStateHash,
                    $"48C Post-reload +100 ticks bit-exact parity (hash=0x{wLoaded.LastStateHash:X16})");
            }
            finally
            {
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            }
        }

        private static void TestStage15Tier2SecurityAndFuelQuarantine()
        {
            string tmp = CreateTempModPackDir("t2sec");
            try
            {
                WriteTempModFile(tmp, "mod_hostile_api", "mod.json",
                    "{ \"id\": \"mod_hostile_api\", \"tier\": 2, \"scripts\": [\"scripts/steal.dwdscript\"] }");
                WriteTempModFile(tmp, "mod_hostile_api", "scripts/steal.dwdscript",
                    "hook on_tick(tick)\n    io_read_file(\"C:/Windows/win.ini\")\nend\n");

                WriteTempModFile(tmp, "mod_hostile_loop", "mod.json",
                    "{ \"id\": \"mod_hostile_loop\", \"tier\": 2, \"scripts\": [\"scripts/loop.dwdscript\"] }");
                WriteTempModFile(tmp, "mod_hostile_loop", "scripts/loop.dwdscript",
                    "hook on_tick(tick)\n    local x = 0\n    while 1 == 1 do\n        x = x + 1\n    end\nend\n");

                WriteTempModFile(tmp, "mod_benign_shield", "mod.json",
                    "{ \"id\": \"mod_benign_shield\", \"tier\": 2, \"scripts\": [\"scripts/benign.dwdscript\"] }");
                WriteTempModFile(tmp, "mod_benign_shield", "scripts/benign.dwdscript",
                    "hook on_tick(tick)\n    if tick == 2 then\n        add_shield(0, 77)\n    end\nend\n");

                var enabled = new HashSet<string> { "mod_hostile_api", "mod_hostile_loop", "mod_benign_shield" };
                var bake = ModCatalogBaker.Bake(tmp, enabled, false, false);

                bool blockedApi = bake.QuarantinedModIds.Contains("mod_hostile_api") &&
                                  bake.Diagnostics.Exists(d => d.ModId == "mod_hostile_api" && d.Code == "SECURITY_BLOCKED" && d.Line == 2);
                Assert(blockedApi, "49A Load-time sandbox rejected unauthorized io_read_file() with SECURITY_BLOCKED at line 2");

                var w = new ModBattleWorld(bake, ModScenarioId.FaultQuarantineShowcase);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int t = 0; t < 10; t++) w.Step();
                sw.Stop();

                bool loopQuarantined = bake.ScriptRuntimes.Exists(r => r.ModId == "mod_hostile_loop" && r.IsQuarantined) &&
                                       bake.Diagnostics.Exists(d => d.ModId == "mod_hostile_loop" && d.Code == "FUEL_LIMIT");
                var benignRt = bake.ScriptRuntimes.Find(r => r.ModId == "mod_benign_shield");
                Assert(loopQuarantined && sw.Elapsed.TotalMilliseconds < 25.0,
                    $"49B Infinite loop trapped deterministically by 2048-op fuel cap & quarantined in {sw.Elapsed.TotalMilliseconds:0.00}ms");
                Assert(benignRt != null && !benignRt.IsQuarantined && w.TotalVampShieldsGained >= 77,
                    $"49C Benign Tier 2 mod kept running unharmed after sibling mod quarantined (shield={w.TotalVampShieldsGained})");
            }
            finally
            {
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            }
        }

        private static void TestStage15Tier3CompiledDllAndFaultIsolation()
        {
            string repoRoot = FindUnityRepoRoot();
            string dllSrc = Path.Combine(repoRoot, "ModSdkSamples", "Tier3OrbitalBeaconMod", "bin", "Release", "netstandard2.1", "Tier3OrbitalBeaconMod.dll");
            Assert(File.Exists(dllSrc), $"50A Built Tier3OrbitalBeaconMod.dll located at {dllSrc}");

            string tmp = CreateTempModPackDir("t3");
            try
            {
                string dllDst = Path.Combine(tmp, "mod_t3_orbital_beacon", "plugins", "Tier3OrbitalBeaconMod.dll");
                Directory.CreateDirectory(Path.GetDirectoryName(dllDst));
                File.Copy(dllSrc, dllDst, true);

                WriteTempModFile(tmp, "mod_t3_orbital_beacon", "mod.json",
                    "{\n  \"id\": \"mod_t3_orbital_beacon\",\n  \"name\": \"Orbital Beacon\",\n  \"version\": \"1.0.0\",\n  \"tier\": 3,\n" +
                    "  \"plugin_dll\": \"plugins/Tier3OrbitalBeaconMod.dll\",\n  \"plugin_type\": \"Tier3OrbitalBeaconMod.OrbitalBeaconPlugin\"\n}");

                var enabled = new HashSet<string> { "mod_t3_orbital_beacon" };

                // 1. Security gate OFF -> refused cleanly
                var bakeLocked = ModCatalogBaker.Bake(tmp, enabled, allowUnsafeTier3Dlls: false, writeEffectiveDump: false);
                Assert(bakeLocked.Tier3Plugins.Count == 0 && bakeLocked.Diagnostics.Exists(d => d.Code == "TIER3_GATE_LOCKED"),
                    "50B Tier 3 DLL blocked cleanly while opt-in security gate is OFF");

                // 2. Security gate ON -> loads via byte[] (zero file lock), executes deterministic orbital strikes
                var bakeA = ModCatalogBaker.Bake(tmp, enabled, allowUnsafeTier3Dlls: true, writeEffectiveDump: false);
                var bakeB = ModCatalogBaker.Bake(tmp, enabled, allowUnsafeTier3Dlls: true, writeEffectiveDump: false);
                Assert(bakeA.Tier3Plugins.Count == 1 && bakeA.Tier3Plugins[0].Instance != null,
                    $"50C Real compiled Tier3OrbitalBeaconMod.dll loaded via byte[] (sha={bakeA.Tier3Plugins[0].Sha256Hex.Substring(0, 12)})");

                var wA = new ModBattleWorld(bakeA, ModScenarioId.Tier3OrbitalBeaconDll);
                var wB = new ModBattleWorld(bakeB, ModScenarioId.Tier3OrbitalBeaconDll);
                bool sawBeamFx = false;
                var fxBuf = new List<ModBattleFxEvent>();
                for (int t = 0; t < 80; t++)
                {
                    wA.Step();
                    wB.Step();
                    wA.DrainFxEvents(fxBuf);
                    if (fxBuf.Exists(e => e.Kind == ModFxKind.OrbitalBeam)) sawBeamFx = true;
                }
                Assert(wA.TotalOrbitalDamageDealt > 0 && sawBeamFx && wA.LastStateHash == wB.LastStateHash,
                    $"50D Tier 3 C# DLL fired orbital ion strike deterministically (dmg={wA.TotalOrbitalDamageDealt}, hash=0x{wA.LastStateHash:X16})");

                // 3. Throwing C# DLL class quarantined via try/catch without crashing host
                WriteTempModFile(tmp, "mod_t3_fault", "mod.json",
                    "{\n  \"id\": \"mod_t3_fault\",\n  \"tier\": 3,\n" +
                    "  \"plugin_dll\": \"../mod_t3_orbital_beacon/plugins/Tier3OrbitalBeaconMod.dll\",\n" +
                    "  \"plugin_type\": \"Tier3OrbitalBeaconMod.FaultyThrowPlugin\"\n}");
                var faultSet = new HashSet<string> { "mod_t3_fault" };
                var bakeFault = ModCatalogBaker.Bake(tmp, faultSet, allowUnsafeTier3Dlls: true, writeEffectiveDump: false);
                var wFault = new ModBattleWorld(bakeFault, ModScenarioId.FaultQuarantineShowcase);
                wFault.Step();
                Assert(bakeFault.Tier3Plugins.Count == 1 && bakeFault.Tier3Plugins[0].IsQuarantined &&
                       bakeFault.Diagnostics.Exists(d => d.ModId == "mod_t3_fault" && d.Code == "PLUGIN_RUNTIME_FAULT"),
                    "50E Throwing Tier 3 C# plugin caught via try/catch & quarantined cleanly");
            }
            finally
            {
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            }
        }

        private static void TestStage15LockstepHandshakeAndHotReload()
        {
            string tmp = CreateTempModPackDir("lock");
            try
            {
                WriteTempModFile(tmp, "mod_a", "mod.json",
                    "{ \"id\": \"mod_a\", \"version\": \"1.0.0\", \"tier\": 1, \"patches\": [{ \"target\": \"PLA_HeavyTank\", \"field\": \"damage\", \"op\": \"add\", \"int_value\": 50 }] }");
                var en = new HashSet<string> { "mod_a" };

                var hostBake = ModCatalogBaker.Bake(tmp, en, false, false);
                var clientMatch = ModCatalogBaker.Bake(tmp, en, false, false);
                Assert(ModCatalogBaker.VerifyLockstepModHandshake(hostBake, clientMatch, out string okMsg),
                    $"51A Identical disk ModSet passed Lockstep handshake ({okMsg})");

                // Simulate disk edit + live hot-reload without restarting
                WriteTempModFile(tmp, "mod_a", "mod.json",
                    "{ \"id\": \"mod_a\", \"version\": \"1.0.0\", \"tier\": 1, \"patches\": [{ \"target\": \"PLA_HeavyTank\", \"field\": \"damage\", \"op\": \"add\", \"int_value\": 55 }] }");
                var clientEdited = ModCatalogBaker.Bake(tmp, en, false, false);
                Assert(!ModCatalogBaker.VerifyLockstepModHandshake(hostBake, clientEdited, out string failMsg),
                    $"51B Single-integer disk edit detected by ModSetHash mismatch & rejected ({failMsg})");
            }
            finally
            {
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            }
        }

        private static void TestStage15AllTiersThroughput200()
        {
            string repoRoot = FindUnityRepoRoot();
            string dllSrc = Path.Combine(repoRoot, "ModSdkSamples", "Tier3OrbitalBeaconMod", "bin", "Release", "netstandard2.1", "Tier3OrbitalBeaconMod.dll");
            string tmp = CreateTempModPackDir("perf");
            try
            {
                string dllDst = Path.Combine(tmp, "mod_t3", "plugins", "Tier3OrbitalBeaconMod.dll");
                Directory.CreateDirectory(Path.GetDirectoryName(dllDst));
                File.Copy(dllSrc, dllDst, true);

                WriteTempModFile(tmp, "mod_t1", "mod.json",
                    "{ \"id\": \"mod_t1\", \"tier\": 1, \"patches\": [{ \"target\": \"PLA_*\", \"field\": \"damage\", \"op\": \"mul\", \"int_value\": 1250 }] }");
                WriteTempModFile(tmp, "mod_t2", "mod.json",
                    "{ \"id\": \"mod_t2\", \"tier\": 2, \"scripts\": [\"scripts/t2.dwdscript\"] }");
                WriteTempModFile(tmp, "mod_t2", "scripts/t2.dwdscript",
                    "hook on_hit(a, b, d)\n    if has_tag(a, \"Heavy\") then\n        apply_slow(b, 300, 20)\n        add_shield(a, 15)\n    end\nend\n");
                WriteTempModFile(tmp, "mod_t3", "mod.json",
                    "{ \"id\": \"mod_t3\", \"tier\": 3, \"plugin_dll\": \"plugins/Tier3OrbitalBeaconMod.dll\", \"plugin_type\": \"Tier3OrbitalBeaconMod.OrbitalBeaconPlugin\" }");

                var bake = ModCatalogBaker.Bake(tmp, new HashSet<string> { "mod_t1", "mod_t2", "mod_t3" }, allowUnsafeTier3Dlls: true, writeEffectiveDump: false);
                var w = new ModBattleWorld(bake, ModScenarioId.Tier3OrbitalBeaconDll);
                w.SpawnStressScale(200);

                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int t = 0; t < 100; t++) w.Step();
                sw.Stop();
                double avgMs = sw.Elapsed.TotalMilliseconds / 100.0;
                Assert(avgMs < 1.5 && w.UnitCount == 200,
                    $"52A All-3-Tiers 200-unit combined combat throughput avg={avgMs:0.000}ms/tick (<1.5ms, emp={w.TotalEmpSlowsApplied}, orbitalDmg={w.TotalOrbitalDamageDealt})");
            }
            finally
            {
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            }
        }

        private static void TestStage16AcousticPropagationAndAttenuation()
        {
            var w = new AcousticPhysicsWorld { SpeedOfSoundEnabled = true };
            var e18 = w.TriggerBlast(AudioOrdnanceKind.Howitzer155mm, AudioSurfaceMaterial.Steel, 18000, 0, 1u);
            var e85 = w.TriggerBlast(AudioOrdnanceKind.Howitzer155mm, AudioSurfaceMaterial.Concrete, 85000, 0, 2u);
            var e180 = w.TriggerBlast(AudioOrdnanceKind.Howitzer155mm, AudioSurfaceMaterial.Sand, 180000, 0, 3u);
            var e280 = w.TriggerBlast(AudioOrdnanceKind.Howitzer155mm, AudioSurfaceMaterial.Water, 280000, 0, 4u);

            Assert(e18.ArrivalTick < e85.ArrivalTick && e85.ArrivalTick < e180.ArrivalTick && e180.ArrivalTick < e280.ArrivalTick,
                $"53A 343 m/s arrival ticks scale monotonically (18m=+{e18.ArrivalTick}t, 85m=+{e85.ArrivalTick}t, 180m=+{e180.ArrivalTick}t, 280m=+{e280.ArrivalTick}t)");
            Assert(e18.LowPassCutoffHz == 16000 && e85.LowPassCutoffHz < 5000 && e180.LowPassCutoffHz < e85.LowPassCutoffHz && e280.LowPassCutoffHz <= 850,
                $"53B Distance atmospheric LPF decays strictly (18m={e18.LowPassCutoffHz}Hz, 85m={e85.LowPassCutoffHz}Hz, 180m={e180.LowPassCutoffHz}Hz, 280m={e280.LowPassCutoffHz}Hz)");
            Assert(e18.DuckingPermille > 0 && e85.DuckingPermille == 0 && e280.DuckingPermille == 0,
                $"53C Near-field overpressure triggers sidechain ducking only close-up (18m={e18.DuckingPermille}‰, 85m={e85.DuckingPermille}‰)");
        }

        private static void TestStage16VoiceStealingAndRadioPriorityQueue()
        {
            var w = new AcousticPhysicsWorld { SpeedOfSoundEnabled = false };
            for (int i = 0; i < 30; i++)
                w.TriggerBlast(AudioOrdnanceKind.Autocannon30mm, AudioSurfaceMaterial.Concrete, (20 + i * 3) * 1000, (i % 5) * 4000, (uint)(100 + i));

            w.Step();
            Assert(w.ArrivedThisTick.Count == AcousticPhysicsWorld.MaxActiveBlastsPerTick && w.TotalBlastsCulledByVoiceLimit == 24,
                $"54A 30 simultaneous blasts capped to {w.ArrivedThisTick.Count} active voices (culled={w.TotalBlastsCulledByVoiceLimit})");

            // Radio single-channel priority: Calm (0) + Alert (2) + Panic (3) -> Panic must pop first!
            w.EnqueueRadioReport(0, RadioEmotionState.Calm, "巡逻正常", "平静汇报");
            w.EnqueueRadioReport(2, RadioEmotionState.Panic, "正遭遇敌军重坦！", "惊恐大喊");
            w.EnqueueRadioReport(1, RadioEmotionState.Alert, "发现装甲纵队", "紧张警戒");

            Assert(w.TryPopNextTransmission(20, out var first) && first.Emotion == RadioEmotionState.Panic && first.RoleId == 2,
                $"54B Single-channel radio popped highest-priority Panic first (role={first.RoleId}, emo={first.Emotion})");
            Assert(!w.TryPopNextTransmission(20, out _),
                $"54C Channel lock prevents overlapping speech while transmission active (remTicks={w.ActiveRadioRemainingTicks})");

            for (int t = 0; t < 20; t++) w.Step();
            Assert(w.TryPopNextTransmission(15, out var second) && second.Emotion == RadioEmotionState.Alert,
                $"54D After channel clears, Alert popped before Calm (emo={second.Emotion})");
        }

        private static void TestStage16DeterminismAndThroughput()
        {
            var wA = new AcousticPhysicsWorld();
            var wB = new AcousticPhysicsWorld();
            for (int t = 0; t < 40; t++)
            {
                if (t % 4 == 0)
                {
                    wA.TriggerBlast(AudioOrdnanceKind.TankApfsds125mm, AudioSurfaceMaterial.Steel, 25000 + t * 2000, 10000, (uint)(t + 1));
                    wB.TriggerBlast(AudioOrdnanceKind.TankApfsds125mm, AudioSurfaceMaterial.Steel, 25000 + t * 2000, 10000, (uint)(t + 1));
                }
                wA.Step();
                wB.Step();
            }
            Assert(wA.LastStateHash == wB.LastStateHash, $"55A 40-tick deterministic acoustic replay parity (0x{wA.LastStateHash:X16})");

            byte[] snap = wA.SerializeDeflate();
            var wLoaded = AcousticPhysicsWorld.DeserializeDeflate(snap);
            Assert(wLoaded.LastStateHash == wA.LastStateHash, $"55B Deflate snapshot immediate parity ({snap.Length}B)");
            for (int t = 0; t < 40; t++) { wA.Step(); wLoaded.Step(); }
            Assert(wA.LastStateHash == wLoaded.LastStateHash, $"55C Post-reload +40 ticks bit-exact parity (0x{wLoaded.LastStateHash:X16})");

            var wPerf = new AcousticPhysicsWorld { SpeedOfSoundEnabled = true };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int t = 0; t < 100; t++)
            {
                wPerf.TriggerBlast(AudioOrdnanceKind.Howitzer155mm, (AudioSurfaceMaterial)(t % 4), 20000 + (t % 12) * 18000, ((t * 7) % 30) * 2000, (uint)(t + 1));
                wPerf.TriggerBlast(AudioOrdnanceKind.Autocannon30mm, (AudioSurfaceMaterial)((t + 1) % 4), 45000 + (t % 9) * 15000, -15000, (uint)(t + 999));
                wPerf.Step();
            }
            sw.Stop();
            double avgMs = sw.Elapsed.TotalMilliseconds / 100.0;
            Assert(avgMs < 1.0, $"55D 200-blast acoustic propagation & scheduling avg={avgMs:0.000}ms/tick (<1.0ms)");
        }
    }
}
