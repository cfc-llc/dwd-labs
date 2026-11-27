using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Dwd.SimCore
{
    public struct InitialUnitSpec
    {
        public Team Team;
        public int PosXRaw;
        public int PosZRaw;
        public int FacingRaw;
    }

    public sealed class CommandTape
    {
        public uint Seed;
        public uint MapStaticHash;
        public int TotalTicks;
        public readonly List<InitialUnitSpec> Units = new List<InitialUnitSpec>();
        public readonly List<SimCommand> Commands = new List<SimCommand>();

        public string ToJson()
        {
            var sb = new StringBuilder(4096);
            sb.AppendLine("{");
            sb.AppendLine($"  \"seed\": {Seed},");
            sb.AppendLine($"  \"map_static_hash\": {MapStaticHash},");
            sb.AppendLine($"  \"total_ticks\": {TotalTicks},");
            sb.AppendLine("  \"units\": [");
            for (int i = 0; i < Units.Count; i++)
            {
                var u = Units[i];
                string comma = i + 1 < Units.Count ? "," : "";
                sb.AppendLine($"    {{\"team\": {(int)u.Team}, \"x_raw\": {u.PosXRaw}, \"z_raw\": {u.PosZRaw}, \"facing_raw\": {u.FacingRaw}}}{comma}");
            }
            sb.AppendLine("  ],");
            sb.AppendLine("  \"commands\": [");
            for (int i = 0; i < Commands.Count; i++)
            {
                var c = Commands[i];
                string comma = i + 1 < Commands.Count ? "," : "";
                string ids = c.UnitIds == null ? "" : string.Join(",", c.UnitIds);
                sb.AppendLine($"    {{\"tick\": {c.ExecuteTick}, \"type\": {(int)c.Type}, \"team\": {(int)c.Team}, \"tx_raw\": {c.TargetPos.X.Raw}, \"tz_raw\": {c.TargetPos.Z.Raw}, \"target_id\": {c.TargetUnitId}, \"unit_ids\": [{ids}]}}{comma}");
            }
            sb.AppendLine("  ]");
            sb.AppendLine("}");
            return sb.ToString();
        }

        public static CommandTape FromJson(string json)
        {
            var tape = new CommandTape();
            tape.Seed = (uint)ReadLong(json, "seed");
            tape.MapStaticHash = (uint)ReadLong(json, "map_static_hash");
            tape.TotalTicks = (int)ReadLong(json, "total_ticks");

            string unitsBody = ExtractArrayBody(json, "units");
            foreach (string obj in SplitObjects(unitsBody))
            {
                tape.Units.Add(new InitialUnitSpec
                {
                    Team = (Team)(int)ReadLong(obj, "team"),
                    PosXRaw = (int)ReadLong(obj, "x_raw"),
                    PosZRaw = (int)ReadLong(obj, "z_raw"),
                    FacingRaw = (int)ReadLong(obj, "facing_raw")
                });
            }

            string cmdsBody = ExtractArrayBody(json, "commands");
            foreach (string obj in SplitObjects(cmdsBody))
            {
                string idsBody = ExtractArrayBody(obj, "unit_ids");
                var idList = new List<int>();
                foreach (string tok in idsBody.Split(new[] { ',', ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (int.TryParse(tok, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id))
                        idList.Add(id);
                }

                tape.Commands.Add(new SimCommand
                {
                    ExecuteTick = (int)ReadLong(obj, "tick"),
                    Type = (CommandType)(int)ReadLong(obj, "type"),
                    Team = (Team)(int)ReadLong(obj, "team"),
                    TargetPos = new FixVec2(Fix32.FromRaw((int)ReadLong(obj, "tx_raw")), Fix32.FromRaw((int)ReadLong(obj, "tz_raw"))),
                    TargetUnitId = (int)ReadLong(obj, "target_id"),
                    UnitIds = idList.ToArray()
                });
            }

            return tape;
        }

        public static ReplayResult RunTape(SimMapGrid map, CommandTape tape)
        {
            if (tape.MapStaticHash != 0 && tape.MapStaticHash != map.StaticHash())
                throw new InvalidOperationException($"Map hash mismatch: expected {tape.MapStaticHash}, actual {map.StaticHash()}");

            map.ClearDynamic();
            var world = new SimWorld(map, SimConfig.CreateDefault(), tape.Seed);
            for (int i = 0; i < tape.Units.Count; i++)
            {
                var u = tape.Units[i];
                world.SpawnTank(u.Team, new FixVec2(Fix32.FromRaw(u.PosXRaw), Fix32.FromRaw(u.PosZRaw)), Fix32.FromRaw(u.FacingRaw));
            }
            for (int i = 0; i < tape.Commands.Count; i++)
            {
                world.EnqueueCommand(tape.Commands[i]);
            }

            var hashes = new ulong[tape.TotalTicks];
            for (int t = 0; t < tape.TotalTicks; t++)
            {
                world.Step();
                hashes[t] = world.LastStateHash;
            }

            return new ReplayResult
            {
                TotalTicks = tape.TotalTicks,
                BlueAlive = world.CountAlive(Team.Blue),
                RedAlive = world.CountAlive(Team.Red),
                FinalHash = world.LastStateHash,
                TickHashes = hashes
            };
        }

        private static long ReadLong(string src, string key)
        {
            string pattern = "\"" + key + "\"";
            int idx = src.IndexOf(pattern, StringComparison.Ordinal);
            if (idx < 0) return 0;
            int colon = src.IndexOf(':', idx + pattern.Length);
            if (colon < 0) return 0;
            int p = colon + 1;
            while (p < src.Length && char.IsWhiteSpace(src[p])) p++;
            int start = p;
            if (p < src.Length && src[p] == '-') p++;
            while (p < src.Length && char.IsDigit(src[p])) p++;
            if (p == start) return 0;
            return long.Parse(src.Substring(start, p - start), CultureInfo.InvariantCulture);
        }

        private static string ExtractArrayBody(string src, string key)
        {
            string pattern = "\"" + key + "\"";
            int idx = src.IndexOf(pattern, StringComparison.Ordinal);
            if (idx < 0) return "";
            int open = src.IndexOf('[', idx + pattern.Length);
            if (open < 0) return "";
            int depth = 0;
            for (int i = open; i < src.Length; i++)
            {
                if (src[i] == '[') depth++;
                else if (src[i] == ']')
                {
                    depth--;
                    if (depth == 0) return src.Substring(open + 1, i - open - 1);
                }
            }
            return "";
        }

        private static List<string> SplitObjects(string arrayBody)
        {
            var list = new List<string>();
            int depth = 0;
            int start = -1;
            for (int i = 0; i < arrayBody.Length; i++)
            {
                char ch = arrayBody[i];
                if (ch == '{')
                {
                    if (depth == 0) start = i;
                    depth++;
                }
                else if (ch == '}')
                {
                    depth--;
                    if (depth == 0 && start >= 0)
                    {
                        list.Add(arrayBody.Substring(start, i - start + 1));
                        start = -1;
                    }
                }
            }
            return list;
        }
    }

    public sealed class ReplayResult
    {
        public int TotalTicks;
        public int BlueAlive;
        public int RedAlive;
        public ulong FinalHash;
        public ulong[] TickHashes;

        public string ToJson(string runtimeLabel)
        {
            var sb = new StringBuilder(8192);
            sb.AppendLine("{");
            sb.AppendLine($"  \"runtime\": \"{runtimeLabel}\",");
            sb.AppendLine($"  \"total_ticks\": {TotalTicks},");
            sb.AppendLine($"  \"blue_alive\": {BlueAlive},");
            sb.AppendLine($"  \"red_alive\": {RedAlive},");
            sb.AppendLine($"  \"final_hash\": \"{FinalHash:X16}\",");
            sb.AppendLine("  \"tick_hashes\": [");
            for (int i = 0; i < TickHashes.Length; i++)
            {
                string comma = i + 1 < TickHashes.Length ? "," : "";
                sb.AppendLine($"    \"{TickHashes[i]:X16}\"{comma}");
            }
            sb.AppendLine("  ]");
            sb.AppendLine("}");
            return sb.ToString();
        }
    }
}
