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

            try
            {
                RunAllTests();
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

        private static void RunAllTests()
        {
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
            var map = new SimMapGrid(90, 90, Fix32.FromInt(-90), Fix32.FromInt(-90), Fix32.FromInt(2));
            // Wide central mesa blocking direct straight path between x=-45 and x=+45
            for (int cz = 32; cz <= 58; cz++)
                for (int cx = 42; cx <= 48; cx++)
                    map.SetStaticFlag(cx, cz, SimMapGrid.FlagSolidObstacle);

            var world = new SimWorld(map, SimConfig.CreateDefault(), 777u);
            var ids = new int[30];
            for (int i = 0; i < 30; i++)
            {
                int row = i / 6;
                int col = i % 6;
                ids[i] = world.SpawnTank(Team.Blue, FixVec2.FromInts(-65 + col * 7, -18 + row * 7), Fix32.Zero);
            }

            FixVec2 target = FixVec2.FromInts(45, 0);
            world.EnqueueCommand(new SimCommand
            {
                ExecuteTick = 2,
                Type = CommandType.Move,
                Team = Team.Blue,
                TargetPos = target,
                TargetUnitId = -1,
                UnitIds = ids
            });

            for (int t = 0; t < 700; t++) world.Step();

            Fix32 minPairDist = Fix32.FromMilli(4600); // 2 * 2.4m = 4.8m, allow tiny numeric tolerance
            int arrivedInGoalZone = 0;
            for (int i = 0; i < 30; i++)
            {
                FixVec2 p = world.Tanks[i].Pos;
                Assert(!map.IsBlocked(map.WorldToCellX(p.X), map.WorldToCellZ(p.Z)), $"Tank {i} not inside obstacle");
                if (FixVec2.Distance(p, target) <= Fix32.FromInt(30)) arrivedInGoalZone++;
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
            var map = new SimMapGrid(90, 90, Fix32.FromInt(-90), Fix32.FromInt(-90), Fix32.FromInt(2));
            var world = new SimWorld(map, SimConfig.CreateDefault(), 12345u);

            var blueIds = new int[32];
            var redIds = new int[32];
            for (int i = 0; i < 32; i++)
            {
                int row = i / 8;
                int col = i % 8;
                blueIds[i] = world.SpawnTank(Team.Blue, FixVec2.FromInts(-28 + col * 8, -36 + row * 8), Fix32.HalfPi);
            }
            for (int i = 0; i < 32; i++)
            {
                int row = i / 8;
                int col = i % 8;
                redIds[i] = world.SpawnTank(Team.Red, FixVec2.FromInts(-28 + col * 8, 8 + row * 8), -Fix32.HalfPi);
            }

            // Blue attacks center; Red idle/auto-retaliate + half of Blue advances closer
            world.EnqueueCommand(new SimCommand
            {
                ExecuteTick = 2,
                Type = CommandType.Move,
                Team = Team.Blue,
                TargetPos = FixVec2.FromInts(0, 6),
                TargetUnitId = -1,
                UnitIds = blueIds
            });

            // 600 ticks = 30 seconds
            for (int t = 0; t < 600; t++)
            {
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

            // 8 Blue tanks behind a 4-wreck diagonal wall facing Red formation ~68m SW
            var blueIds = new int[8];
            for (int i = 0; i < 8; i++)
            {
                int row = i / 4;
                int col = i % 4;
                blueIds[i] = world.SpawnTank(Team.Blue, FixVec2.FromInts(18 + col * 9, 18 + row * 9), Fix32.FromMilli(-2356));
            }

            // Diagonal wall of 4 wrecks (~9m spacing) blocking direct path toward (-30, -30)
            for (int w = 0; w < 4; w++)
            {
                int wid = world.SpawnTank(Team.Blue, FixVec2.FromInts(-6 + w * 7, 8 - w * 6), Fix32.Zero);
                world.ConvertTankToWreck(wid, -1);
            }

            // 4 Red tanks across the desert basin (~56-75m away, outside 50m range at start)
            var redIds = new int[4];
            for (int r = 0; r < 4; r++)
            {
                redIds[r] = world.SpawnTank(Team.Red, FixVec2.FromInts(-22 + r * 6, -18 - (r % 2) * 6), Fix32.FromMilli(785));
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

            for (int t = 0; t < 600; t++)
            {
                world.Step();
                if (world.CountAlive(Team.Red) == 0)
                    break;
            }

            int redRemaining = world.CountAlive(Team.Red);
            Assert(redRemaining == 0, $"All 4 Red tanks eliminated after bypassing wreck wall (redRemaining={redRemaining})");

            Fix32 minPairDist = Fix32.FromMilli(4600);
            for (int i = 0; i < blueIds.Length; i++)
            {
                ref readonly TankState bt = ref world.Tanks[blueIds[i]];
                if (bt.Alive == 0) continue;
                Fix32 startDist = FixVec2.Distance(bt.Pos, FixVec2.FromInts(18 + (i % 4) * 9, 18 + (i / 4) * 9));
                Assert(startDist > Fix32.FromInt(12), $"Blue tank {i} cleared starting pocket behind wrecks (moved {startDist})");
                for (int j = i + 1; j < blueIds.Length; j++)
                {
                    if (world.Tanks[blueIds[j]].Alive == 0) continue;
                    Fix32 d = FixVec2.Distance(bt.Pos, world.Tanks[blueIds[j]].Pos);
                    if (d < minPairDist)
                        throw new Exception($"Overlap between blue tank {i} and {j}: d={d}");
                }
            }
        }
    }
}
