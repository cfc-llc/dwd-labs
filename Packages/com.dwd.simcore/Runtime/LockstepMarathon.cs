using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Dwd.SimCore
{
    public sealed class MarathonRunResult
    {
        public string Name = "";
        public int Ticks;
        public int UnitCount;
        public int SquadCount;
        public bool Parallel;
        public ulong FinalHash;
        public string HashesSha256 = "";
        public double ElapsedMs;
        public double AvgStepMs;
        public int BlueAliveEnd;
        public int RedAliveEnd;
        public int BlueTicketsEnd;
        public int RedTicketsEnd;
        public int CratersEnd;
        public int CommandsIssued;
        public ulong[] PerTickHashes = Array.Empty<ulong>();
    }

    public sealed class HashCompareSummary
    {
        public int ComparedTicks;
        public int MatchedTicks;
        public int FirstDivergeTick = -1;
        public ulong HashA;
        public ulong HashB;
        public bool AllExact => ComparedTicks > 0 && MatchedTicks == ComparedTicks;
    }

    /// <summary>
    /// Engine-independent Stage 9D 30,000-tick marathon & cross-machine hash generator/verifier.
    /// </summary>
    public static class LockstepMarathon
    {
        public static SimMapGrid CreateMarathonMap(byte[] baseGridBytes)
        {
            var raw = SimMapGrid.LoadFromBytes(baseGridBytes);
            var exp = raw.CreateExpandedCopy(20, 110, 40, 40);
            exp.BakeStaticClearance(Fix32.FromMilli(3500));
            return exp;
        }

        public static MarathonRunResult RunCombinedArms30k(
            SimMapGrid baseMap,
            bool enableParallel,
            int ticks = 30000,
            bool capturePerTickHashes = true)
        {
            if (baseMap == null) throw new ArgumentNullException(nameof(baseMap));
            baseMap.ClearDynamic();

            var cfg = SimConfig.CreateDefault();
            cfg.AllowTankWading = true;
            cfg.EnableParallel = enableParallel;
            cfg.EnableOutpostMode = true;

            // 200 combined-arms units: 40 Tanks + 144 Infantry (18x 8-man squads) + 8 Drones + 8 Bikes -> ~40-60+ squads+units active across 30,000 ticks
            var w = new SimWorld(baseMap, cfg, 0x9D30001u, maxTanks: 256, maxProjectiles: 2048);
            w.GroundHeightSampler = (fx, fz) => Fix32.Zero;

            var blueTanks = new List<int>(20);
            var redTanks = new List<int>(20);
            var blueInf = new List<int>(72);
            var redInf = new List<int>(72);
            var blueDrones = new List<int>(4);
            var redDrones = new List<int>(4);
            var blueBikes = new List<int>(4);
            var redBikes = new List<int>(4);

            for (int t = 0; t < 20; t++)
            {
                int r = t / 4, c = t % 4;
                blueTanks.Add(w.SpawnTank(Team.Blue, FixVec2.FromInts(-88 + c * 9, -22 + r * 11), Fix32.Zero));
                redTanks.Add(w.SpawnTank(Team.Red, FixVec2.FromInts(88 + c * 9, -22 + r * 11), Fix32.Pi));
            }
            for (int s = 0; s < 72; s++)
            {
                int r = s / 8, c = s % 8;
                blueInf.Add(w.SpawnUnit(UnitKind.Rifleman, Team.Blue, FixVec2.FromInts(-66 + c * 3, -36 + r * 8), Fix32.Zero));
                redInf.Add(w.SpawnUnit(UnitKind.Rifleman, Team.Red, FixVec2.FromInts(62 + c * 3, -36 + r * 8), Fix32.Pi));
            }
            for (int d = 0; d < 4; d++)
            {
                blueDrones.Add(w.SpawnUnit(UnitKind.Drone, Team.Blue, FixVec2.FromInts(-95, -30 + d * 20), Fix32.Zero));
                redDrones.Add(w.SpawnUnit(UnitKind.Drone, Team.Red, FixVec2.FromInts(95, -30 + d * 20), Fix32.Pi));
            }
            for (int b = 0; b < 4; b++)
            {
                int bi = w.SpawnUnit(UnitKind.Rifleman, Team.Blue, FixVec2.FromInts(-72, -16 + b * 10), Fix32.Zero);
                w.SpawnBike(FixVec2.FromInts(-70, -16 + b * 10), Fix32.Zero);
                blueBikes.Add(bi);

                int ri = w.SpawnUnit(UnitKind.Rifleman, Team.Red, FixVec2.FromInts(72, -16 + b * 10), Fix32.Pi);
                w.SpawnBike(FixVec2.FromInts(70, -16 + b * 10), Fix32.Pi);
                redBikes.Add(ri);
            }

            w.FormInfantrySquads(8);
            w.ConfigureDefaultOutposts(startingTickets: 50000); // High tickets so battle runs full 30,000 ticks

            FixVec2[] opTargets =
            {
                w.Outposts[0].Pos,
                w.Outposts[1].Pos,
                w.Outposts[2].Pos
            };

            int[] blueAll = BuildCombined(blueTanks, blueInf, blueBikes);
            int[] redAll = BuildCombined(redTanks, redInf, redBikes);
            int[] revivedBuf = new int[256];
            ulong[] hashes = capturePerTickHashes ? new ulong[ticks] : Array.Empty<ulong>();
            int cmdsIssued = 0;

            void IssueWaveOrders(int waveTick, int opIdx)
            {
                FixVec2 bGoal = opTargets[opIdx % opTargets.Length];
                FixVec2 rGoal = opTargets[(opIdx + 1) % opTargets.Length];
                w.EnqueueCommand(new SimCommand { ExecuteTick = waveTick, Type = CommandType.AttackMove, Team = Team.Blue, TargetPos = bGoal, TargetUnitId = -1, UnitIds = blueAll });
                w.EnqueueCommand(new SimCommand { ExecuteTick = waveTick, Type = CommandType.AttackMove, Team = Team.Red, TargetPos = rGoal, TargetUnitId = -1, UnitIds = redAll });
                w.EnqueueCommand(new SimCommand { ExecuteTick = waveTick + 1, Type = CommandType.AttackGround, Team = Team.Blue, TargetPos = bGoal, TargetUnitId = -1, UnitIds = blueDrones.ToArray() });
                w.EnqueueCommand(new SimCommand { ExecuteTick = waveTick + 1, Type = CommandType.AttackGround, Team = Team.Red, TargetPos = rGoal, TargetUnitId = -1, UnitIds = redDrones.ToArray() });
                cmdsIssued += 4;
            }

            IssueWaveOrders(1, 1);

            var sw = Stopwatch.StartNew();
            for (int tk = 0; tk < ticks; tk++)
            {
                if (tk > 0 && (tk % 240) == 0)
                {
                    int wave = tk / 240;
                    w.RespawnMarathonReinforcementWave(Team.Blue, 96, FixVec2.FromInts(-88, -10), Fix32.Zero, revivedBuf);
                    w.RespawnMarathonReinforcementWave(Team.Red, 96, FixVec2.FromInts(88, -10), Fix32.Pi, revivedBuf);
                    IssueWaveOrders(tk + 2, wave);
                }

                w.Step();
                if (capturePerTickHashes) hashes[tk] = w.LastStateHash;
            }
            sw.Stop();

            return new MarathonRunResult
            {
                Name = "marathon_30k_combined",
                Ticks = ticks,
                UnitCount = w.TankCount,
                SquadCount = w.SquadCount,
                Parallel = enableParallel,
                FinalHash = w.LastStateHash,
                HashesSha256 = capturePerTickHashes ? ComputeHashesSha256(hashes) : "",
                ElapsedMs = sw.Elapsed.TotalMilliseconds,
                AvgStepMs = sw.Elapsed.TotalMilliseconds / Math.Max(1, ticks),
                BlueAliveEnd = w.CountAlive(Team.Blue),
                RedAliveEnd = w.CountAlive(Team.Red),
                BlueTicketsEnd = w.BlueTickets,
                RedTicketsEnd = w.RedTickets,
                CratersEnd = w.CraterCount,
                CommandsIssued = cmdsIssued,
                PerTickHashes = hashes
            };
        }

        public static MarathonRunResult RunMassScale5k(
            SimMapGrid baseMap,
            bool enableParallel = true,
            int ticks = 5000,
            bool capturePerTickHashes = true)
        {
            if (baseMap == null) throw new ArgumentNullException(nameof(baseMap));
            baseMap.ClearDynamic();

            var cfg = SimConfig.CreateDefault();
            cfg.AllowTankWading = true;
            cfg.EnableParallel = enableParallel;
            cfg.EnableOutpostMode = true;

            var w = new SimWorld(baseMap, cfg, 0x9D50001u, maxTanks: 1024, maxProjectiles: 2048);
            var blueIds = new List<int>(500);
            var redIds = new List<int>(500);

            for (int t = 0; t < 100; t++)
            {
                int r = t / 5, c = t % 5;
                blueIds.Add(w.SpawnTank(Team.Blue, FixVec2.FromInts(-105 + c * 7, -75 + r * 8), Fix32.Zero));
                redIds.Add(w.SpawnTank(Team.Red, FixVec2.FromInts(75 + c * 7, -75 + r * 8), Fix32.Pi));
            }
            for (int i = 0; i < 400; i++)
            {
                int r = i / 8, c = i % 8;
                blueIds.Add(w.SpawnUnit(UnitKind.Rifleman, Team.Blue, FixVec2.FromInts(-65 + c * 3, -95 + r * 4), Fix32.Zero));
                redIds.Add(w.SpawnUnit(UnitKind.Rifleman, Team.Red, FixVec2.FromInts(45 + c * 3, -95 + r * 4), Fix32.Pi));
            }
            w.FormInfantrySquads(8);
            w.ConfigureDefaultOutposts(startingTickets: 50000);

            int[] bArr = blueIds.ToArray();
            int[] rArr = redIds.ToArray();
            int[] revived = new int[1024];
            ulong[] hashes = capturePerTickHashes ? new ulong[ticks] : Array.Empty<ulong>();
            int cmds = 0;

            void IssueWave(int tk, int opIdx)
            {
                FixVec2 bGoal = w.Outposts[opIdx % w.OutpostCount].Pos;
                FixVec2 rGoal = w.Outposts[(opIdx + 1) % w.OutpostCount].Pos;
                w.EnqueueCommand(new SimCommand { ExecuteTick = tk, Type = CommandType.AttackMove, Team = Team.Blue, TargetPos = bGoal, TargetUnitId = -1, UnitIds = bArr });
                w.EnqueueCommand(new SimCommand { ExecuteTick = tk, Type = CommandType.AttackMove, Team = Team.Red, TargetPos = rGoal, TargetUnitId = -1, UnitIds = rArr });
                cmds += 2;
            }
            IssueWave(1, 0);

            var sw = Stopwatch.StartNew();
            for (int tk = 0; tk < ticks; tk++)
            {
                if (tk > 0 && (tk % 250) == 0)
                {
                    int wave = tk / 250;
                    w.RespawnMarathonReinforcementWave(Team.Blue, 480, FixVec2.FromInts(-95, -10), Fix32.Zero, revived);
                    w.RespawnMarathonReinforcementWave(Team.Red, 480, FixVec2.FromInts(85, -10), Fix32.Pi, revived);
                    IssueWave(tk + 2, wave);
                }
                w.Step();
                if (capturePerTickHashes) hashes[tk] = w.LastStateHash;
            }
            sw.Stop();

            return new MarathonRunResult
            {
                Name = "marathon_5k_mass1000",
                Ticks = ticks,
                UnitCount = w.TankCount,
                SquadCount = w.SquadCount,
                Parallel = enableParallel,
                FinalHash = w.LastStateHash,
                HashesSha256 = capturePerTickHashes ? ComputeHashesSha256(hashes) : "",
                ElapsedMs = sw.Elapsed.TotalMilliseconds,
                AvgStepMs = sw.Elapsed.TotalMilliseconds / Math.Max(1, ticks),
                BlueAliveEnd = w.CountAlive(Team.Blue),
                RedAliveEnd = w.CountAlive(Team.Red),
                BlueTicketsEnd = w.BlueTickets,
                RedTicketsEnd = w.RedTickets,
                CratersEnd = w.CraterCount,
                CommandsIssued = cmds,
                PerTickHashes = hashes
            };
        }

        private static int[] BuildCombined(List<int> a, List<int> b, List<int> c)
        {
            var res = new int[a.Count + b.Count + c.Count];
            int k = 0;
            for (int i = 0; i < a.Count; i++) res[k++] = a[i];
            for (int i = 0; i < b.Count; i++) res[k++] = b[i];
            for (int i = 0; i < c.Count; i++) res[k++] = c[i];
            return res;
        }

        public static string ComputeHashesSha256(ulong[] hashes)
        {
            byte[] buf = new byte[hashes.Length * 8];
            Buffer.BlockCopy(hashes, 0, buf, 0, buf.Length);
            using (var sha = SHA256.Create())
            {
                byte[] d = sha.ComputeHash(buf);
                var sb = new StringBuilder(d.Length * 2);
                for (int i = 0; i < d.Length; i++) sb.Append(d[i].ToString("X2"));
                return sb.ToString();
            }
        }

        public static void WriteHashBinaryFile(string path, ulong[] hashes)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            byte[] buf = new byte[hashes.Length * 8];
            Buffer.BlockCopy(hashes, 0, buf, 0, buf.Length);
            File.WriteAllBytes(path, buf);
        }

        public static ulong[] ReadHashBinaryFile(string path)
        {
            byte[] buf = File.ReadAllBytes(path);
            ulong[] hashes = new ulong[buf.Length / 8];
            Buffer.BlockCopy(buf, 0, hashes, 0, hashes.Length * 8);
            return hashes;
        }

        public static HashCompareSummary CompareHashes(ulong[] a, ulong[] b)
        {
            int n = Math.Min(a.Length, b.Length);
            var sum = new HashCompareSummary { ComparedTicks = n };
            for (int i = 0; i < n; i++)
            {
                if (a[i] == b[i])
                {
                    sum.MatchedTicks++;
                }
                else if (sum.FirstDivergeTick < 0)
                {
                    sum.FirstDivergeTick = i;
                    sum.HashA = a[i];
                    sum.HashB = b[i];
                }
            }
            return sum;
        }
    }
}
