using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

public enum LlmTaskType
{
    MultiSquadChoice = 0,
    NewsHeadlines = 1,
    FreeChat = 2,
    StrategicPlan = 3
}

public enum NewsHeadlineStyle
{
    BreakingNews = 0,
    Tabloid = 1,
    SoldierTweets = 2
}

public enum ReasoningLayerMode
{
    DualHierarchical = 0,
    SingleFast = 1,
    SingleDeep = 2
}

public struct LlmCallOptions
{
    public bool EnableThinking;
    public int Seed;            // 42 for deterministic replay, -1 for random
    public double Temperature;  // < 0 uses task default
    public List<KeyValuePair<string, string>> ChatHistory;
    public string LayerTag;
}

public struct OutpostBrief
{
    public char Label;        // 'A' | 'B' | 'C'
    public string Direction;  // 北 | 中 | 南
    public string GridCode;   // N2 | M3 | S2
    public byte Owner;        // 0=中立, 1=蓝方, 2=红方
    public int CapturePct;    // -100..+100
    public bool Contested;
    public int BlueTanks;
    public int BlueInf;
    public int BlueDrones;
    public int RedTanks;
    public int RedInf;
    public int RedDrones;
    public string BlueSummary;
    public string RedSummary;
}

public struct SquadBrief
{
    public string Code;        // S1/S2/S3 or R1/R2/R3
    public string Name;        // 装甲主力 / 摩托步狙 / 投弹机队
    public string Composition; // 6坦克 / 8步4狙全摩托 / 3投弹无人机
    public int AliveCount;
    public int TotalCount;
    public int AvgHpPct;
    public int AvgAmmoPct;
    public int AvgFuelPct;
    public bool UsesFuel;
    public int ZeroAmmoCount;
    public string GridCode;        // N1..S4
    public string NearestLandmark; // e.g. M1·蓝方基地
    public float DistToA;
    public float DistToB;
    public float DistToC;
    public float DistToBase;
    public string CurrentOrder; // A | B | C | D | E | IDLE
    public string CurrentVia;   // "" | N2 | N3 | S1 | S2 | S3
    public bool InDepot;
}

public struct TacticalSnapshot
{
    public float SimSeconds;
    public int BlueTickets;
    public int RedTickets;
    public int BlueOwned;
    public int RedOwned;
    public int BlueDepotAmmo;
    public int BlueDepotFuelL;
    public int RedDepotAmmo;
    public int RedDepotFuelL;
    public OutpostBrief[] Outposts;
    public SquadBrief[] BlueSquads;
    public SquadBrief[] RedSquads;
    public string RecentEvents;
    public string BattlePhase;
    public string ActiveStrategy;
    public string LastBluePlan;
}

public struct PromptPayload
{
    public string SystemPlain;
    public string UserPlain;
    public string UserRich;
}

public struct TokenProbEntry
{
    public string Token;
    public double Prob;
}

public sealed class PermutationTestResult
{
    public string SquadCode;
    public string OrderNormalSemantic;
    public string OrderPermutedSemantic;
    public string RawNormal;
    public string RawPermuted;
    public bool Consistent;
    public double LatNormalMs;
    public double LatPermutedMs;
    public string DetailSummary;
}

public sealed class LlmCallResult
{
    public LlmTaskType TaskType;
    public string Source; // LIVE_LLM | FALLBACK_OFF | FALLBACK_UNREACHABLE | FALLBACK_TIMEOUT | FALLBACK_PARSE_ERROR
    public PromptPayload Prompt;
    public string ThinkingText;
    public string RawOutput;
    public string DisplaySummary;
    public double WallLatencyMs;
    public double TtftMs;
    public double PromptMs;
    public double PredictMs;
    public int PromptTokens;
    public int CachedTokens;
    public int CompletionTokens;
    public double TokensPerSec;
    public string ModelName;
    public string BackendLabel;
    public bool FormatValid;
    public bool UsedThinking;
    public int UsedSeed;
    public double UsedTemp;
    public string LayerTag;

    // Task 1 orders & two-stage detour waypoints
    public string OrderS1;
    public string OrderS2;
    public string OrderS3;
    public string ViaS1;
    public string ViaS2;
    public string ViaS3;
    public string TacticalPlan;

    // Task 1 single-squad 1-token probe & permutation test
    public bool IsSingleProbe;
    public string ProbeSquad;
    public string ProbeChoice;
    public List<TokenProbEntry> TopProbs;
    public PermutationTestResult PermutationResult;
}

public static class TacticalGridMap
{
    public struct GridCellInfo
    {
        public string Code;
        public float CenterX;
        public float CenterZ;
        public string ShortLabel;
        public bool IsHazard;
    }

    public static readonly float[] ColEdgesX = { -100f, -38f, 22f, 82f, 142f };
    public static readonly float[] RowEdgesZ = { -90f, -30f, 30f, 90f };

    public static readonly string[] LegalViaCodes = { "", "N2", "N3", "S1", "S2", "S3" };

    public static readonly GridCellInfo[] Cells =
    {
        new GridCellInfo { Code = "N1", CenterX = -69f, CenterZ =  60f, ShortLabel = "N1 悬崖",         IsHazard = true },
        new GridCellInfo { Code = "N2", CenterX =  -8f, CenterZ =  60f, ShortLabel = "N2 A点·开阔",     IsHazard = false },
        new GridCellInfo { Code = "N3", CenterX =  52f, CenterZ =  60f, ShortLabel = "N3 北道·林岩",    IsHazard = false },
        new GridCellInfo { Code = "N4", CenterX = 112f, CenterZ =  60f, ShortLabel = "N4 悬崖禁入",     IsHazard = true },
        new GridCellInfo { Code = "M1", CenterX = -69f, CenterZ =   0f, ShortLabel = "M1 蓝基地",       IsHazard = false },
        new GridCellInfo { Code = "M2", CenterX =  -8f, CenterZ =   0f, ShortLabel = "M2 大湖·涉水70%", IsHazard = true },
        new GridCellInfo { Code = "M3", CenterX =  52f, CenterZ =   0f, ShortLabel = "M3 B点·密林42%",  IsHazard = false },
        new GridCellInfo { Code = "M4", CenterX = 112f, CenterZ =   0f, ShortLabel = "M4 红基地",       IsHazard = false },
        new GridCellInfo { Code = "S1", CenterX = -69f, CenterZ = -60f, ShortLabel = "S1 南快道",       IsHazard = false },
        new GridCellInfo { Code = "S2", CenterX =  -8f, CenterZ = -60f, ShortLabel = "S2 C点·开阔",     IsHazard = false },
        new GridCellInfo { Code = "S3", CenterX =  52f, CenterZ = -60f, ShortLabel = "S3 南坦途",       IsHazard = false },
        new GridCellInfo { Code = "S4", CenterX = 112f, CenterZ = -60f, ShortLabel = "S4 红南道",       IsHazard = false }
    };

    public static string WorldToGridCode(float x, float z)
    {
        char row = z >= 30f ? 'N' : (z >= -30f ? 'M' : 'S');
        int col = x < -38f ? 1 : (x < 22f ? 2 : (x < 82f ? 3 : 4));
        return row.ToString() + col.ToString(CultureInfo.InvariantCulture);
    }

    public static string NormalizeViaCode(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw.Trim().ToUpperInvariant();
        if (s == "NONE" || s == "NULL" || s == "无" || s == "直行") return "";
        for (int i = 0; i < LegalViaCodes.Length; i++)
        {
            if (LegalViaCodes[i].Length > 0 && s == LegalViaCodes[i])
                return LegalViaCodes[i];
        }
        return "";
    }

    public static bool TryGetSafeWaypoint(string viaCode, out float x, out float z)
    {
        switch (NormalizeViaCode(viaCode))
        {
            case "N2": x = 10f; z = 62f; return true;  // A point open ground
            case "N3": x = 42f; z = 48f; return true;  // North corridor bypass
            case "S1": x = -64f; z = -56f; return true; // South open highway
            case "S2": x = 6f; z = -66f; return true;  // C point open ground
            case "S3": x = 52f; z = -58f; return true; // South dry flank to B
            default: x = 0f; z = 0f; return false;
        }
    }
}

public static class PromptBuilder
{
    public static void AppendStatic(StringBuilder plain, StringBuilder rich, string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        plain.Append(text);
        rich.Append(EscapeRich(text));
    }

    public static void AppendDynamic(StringBuilder plain, StringBuilder rich, string value)
    {
        string safe = value ?? "";
        plain.Append(safe);
        rich.Append("<b><color=#FFD54F>");
        rich.Append(EscapeRich(safe));
        rich.Append("</color></b>");
    }

    public static string EscapeRich(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if (s.IndexOf('<') < 0 && s.IndexOf('>') < 0) return s;
        return s.Replace("<", "‹").Replace(">", "›");
    }

    public static PromptPayload BuildStrategicPrompt(in TacticalSnapshot snap)
    {
        var up = new StringBuilder(1600);
        var ur = new StringBuilder(2600);
        AppendSnapshotBody(in snap, up, ur);
        if (!string.IsNullOrEmpty(snap.LastBluePlan))
        {
            AppendStatic(up, ur, "\n上轮我方战术执行摘要: ");
            AppendDynamic(up, ur, snap.LastBluePlan);
        }
        AppendStatic(up, ur, "\n请以高级战略参谋身份，直接给出下一阶段的【蓝军大战略方针】（85字以内紧凑中文，禁止JSON与Markdown，明确：①主保哪2个据点；②重坦S1与步狙S2走南路via:S2/S3还是北路via:N2绕开M2大湖；③局部二打一目标与S3无人机投弹/补给时机；若某队已全灭请忽略它）。");
        return new PromptPayload
        {
            SystemPlain = LlamaServerHttpProvider.SystemPromptStrategic,
            UserPlain = up.ToString(),
            UserRich = ur.ToString()
        };
    }

    public static PromptPayload BuildTask1ChoicePrompt(in TacticalSnapshot snap, bool includePlan)
    {
        var up = new StringBuilder(1700);
        var ur = new StringBuilder(2800);
        AppendSnapshotBody(in snap, up, ur);
        if (!string.IsNullOrEmpty(snap.ActiveStrategy))
        {
            AppendStatic(up, ur, "\n【高层当前大战略方针(请严格贯彻)】: ");
            AppendDynamic(up, ur, snap.ActiveStrategy);
        }
        if (!string.IsNullOrEmpty(snap.LastBluePlan))
        {
            AppendStatic(up, ur, "\n上轮意图: ");
            AppendDynamic(up, ur, snap.LastBluePlan);
        }

        AppendStatic(up, ur, "\n指令枚举: A=攻A点(N2) B=攻B点(M3) C=攻C点(S2) D=原地固守 E=回蓝基地M1补给维修");
        AppendStatic(up, ur, "\n途经绕路枚举(V1/V2/V3): \"\"=直行 | \"N2\"=经A点北绕 | \"N3\"=经北道 | \"S1\"=经南快道 | \"S2\"=经C点南绕 | \"S3\"=经南坦途切B (无人机S3/已全灭/选D/E时一律填\"\")");
        if (includePlan)
        {
            AppendStatic(up, ur, "\n输出单行合法JSON: {\"S1\":\"?\",\"V1\":\"?\",\"S2\":\"?\",\"V2\":\"?\",\"S3\":\"?\",\"V3\":\"?\",\"plan\":\"28字以内中文意图\"}");
        }
        else
        {
            AppendStatic(up, ur, "\n严禁解释或换行，只输出单行JSON: {\"S1\":\"?\",\"V1\":\"?\",\"S2\":\"?\",\"V2\":\"?\",\"S3\":\"?\",\"V3\":\"?\"}");
        }
        return new PromptPayload
        {
            SystemPlain = includePlan ? LlamaServerHttpProvider.SystemPromptTask1Plan : LlamaServerHttpProvider.SystemPromptTask1Pure,
            UserPlain = up.ToString(),
            UserRich = ur.ToString()
        };
    }

    public static PromptPayload BuildSingleProbePrompt(in TacticalSnapshot snap, int squadIdx, bool permuted)
    {
        var up = new StringBuilder(1400);
        var ur = new StringBuilder(2200);
        AppendSnapshotBody(in snap, up, ur);
        SquadBrief sq = (snap.BlueSquads != null && squadIdx >= 0 && squadIdx < snap.BlueSquads.Length)
            ? snap.BlueSquads[squadIdx]
            : default;

        AppendStatic(up, ur, "\n单队紧急决策目标: ");
        AppendDynamic(up, ur, $"{sq.Code}({sq.Name}@{sq.GridCode})");
        AppendStatic(up, ur, "\n可选动作字母映射:\n");
        if (!permuted)
        {
            AppendStatic(up, ur, "A = 进攻/争夺 A点(北·N2)\nB = 进攻/争夺 B点(中·M3)\nC = 进攻/争夺 C点(南·S2)\nD = 原地固守警戒\nE = 撤回蓝方基地M1补给维修\n");
        }
        else
        {
            AppendStatic(up, ur, "A = 进攻/争夺 C点(南·S2)\nB = 撤回蓝方基地M1补给维修\nC = 进攻/争夺 A点(北·N2)\nD = 进攻/争夺 B点(中·M3)\nE = 原地固守警戒\n");
        }
        AppendStatic(up, ur, "只回复单个大写字母(A/B/C/D/E)，不要解释。");

        return new PromptPayload
        {
            SystemPlain = LlamaServerHttpProvider.SystemPromptTask1Probe,
            UserPlain = up.ToString(),
            UserRich = ur.ToString()
        };
    }

    public static PromptPayload BuildTask2HeadlinesPrompt(in TacticalSnapshot snap, NewsHeadlineStyle style)
    {
        var up = new StringBuilder(1600);
        var ur = new StringBuilder(2600);
        AppendSnapshotBody(in snap, up, ur);
        if (style == NewsHeadlineStyle.Tabloid)
        {
            AppendStatic(up, ur, "\n生成要求: 风格=");
            AppendDynamic(up, ur, "毒舌爆款小报");
            AppendStatic(up, ur, "，请直接输出3条带吐槽、反讽或悬念的标题党战地头条（编号1. 2. 3.，每条14-28字，直戳某方失误、趟M2大湖减速、空弹哑火或反杀高光）。");
        }
        else if (style == NewsHeadlineStyle.SoldierTweets)
        {
            AppendStatic(up, ur, "\n生成要求: 风格=");
            AppendDynamic(up, ur, "士兵推特(前线社交动态)");
            AppendStatic(up, ur, "，请以场上真实存活兵种的第一人称口吻，直接输出3条鲜活的战地短推文（格式：@蓝军重坦车长: ... #标签，可含1条红军视角；每条35字以内，必须紧扣真实网格位置、M2大湖泥泞、缺油空弹或投弹机空袭等真实战况，严禁编造场外设定）。");
        }
        else
        {
            AppendStatic(up, ur, "\n生成要求: 风格=");
            AppendDynamic(up, ur, "战地突发头条");
            AppendStatic(up, ur, "，请直接输出3条不同角度的新闻标题（编号1. 2. 3.，每条14-26字，短促有力有画面感）。");
        }
        return new PromptPayload
        {
            SystemPlain = LlamaServerHttpProvider.SystemPromptTask2Headlines,
            UserPlain = up.ToString(),
            UserRich = ur.ToString()
        };
    }

    public static PromptPayload BuildTask3ChatPrompt(in TacticalSnapshot snap, string userQuestion)
    {
        var up = new StringBuilder(1600);
        var ur = new StringBuilder(2600);
        AppendSnapshotBody(in snap, up, ur);
        if (!string.IsNullOrEmpty(snap.ActiveStrategy))
        {
            AppendStatic(up, ur, "\n当前战略方针: ");
            AppendDynamic(up, ur, snap.ActiveStrategy);
        }
        AppendStatic(up, ur, "\n测试者提问: ");
        AppendDynamic(up, ur, string.IsNullOrWhiteSpace(userQuestion) ? "当前哪边占优？三支小队下一步怎么走位配合作战？" : userQuestion.Trim());
        return new PromptPayload
        {
            SystemPlain = LlamaServerHttpProvider.SystemPromptTask3Chat,
            UserPlain = up.ToString(),
            UserRich = ur.ToString()
        };
    }

    static void AppendSnapshotBody(in TacticalSnapshot s, StringBuilder p, StringBuilder r)
    {
        AppendStatic(p, r, "时间:");
        AppendDynamic(p, r, string.Format(CultureInfo.InvariantCulture, "{0:0.0}s", s.SimSeconds));
        AppendStatic(p, r, " 状态:");
        AppendDynamic(p, r, s.BattlePhase ?? "待命");
        AppendStatic(p, r, " | 票数 蓝:");
        AppendDynamic(p, r, s.BlueTickets.ToString(CultureInfo.InvariantCulture));
        AppendStatic(p, r, " 红:");
        AppendDynamic(p, r, s.RedTickets.ToString(CultureInfo.InvariantCulture));
        AppendStatic(p, r, " | 占点 蓝");
        AppendDynamic(p, r, s.BlueOwned.ToString(CultureInfo.InvariantCulture));
        AppendStatic(p, r, "/红");
        AppendDynamic(p, r, s.RedOwned.ToString(CultureInfo.InvariantCulture));
        AppendStatic(p, r, "\n后勤库存 蓝基地M1(弹");
        AppendDynamic(p, r, s.BlueDepotAmmo.ToString(CultureInfo.InvariantCulture));
        AppendStatic(p, r, "/油");
        AppendDynamic(p, r, $"{s.BlueDepotFuelL}L");
        AppendStatic(p, r, ") 红基地M4(弹");
        AppendDynamic(p, r, s.RedDepotAmmo.ToString(CultureInfo.InvariantCulture));
        AppendStatic(p, r, "/油");
        AppendDynamic(p, r, $"{s.RedDepotFuelL}L");
        AppendStatic(p, r, ")\n");

        if (s.Outposts != null)
        {
            AppendStatic(p, r, "[据点态势]\n");
            for (int i = 0; i < s.Outposts.Length; i++)
            {
                ref readonly OutpostBrief op = ref s.Outposts[i];
                string ownerStr = op.Contested ? "争夺中" : (op.Owner == 1 ? "蓝占" : (op.Owner == 2 ? "红占" : "中立"));
                string gCode = string.IsNullOrEmpty(op.GridCode) ? (op.Label == 'A' ? "N2" : (op.Label == 'B' ? "M3" : "S2")) : op.GridCode;
                AppendStatic(p, r, $"{op.Label}({op.Direction}·{gCode}): ");
                AppendDynamic(p, r, $"{ownerStr}({op.CapturePct:+#;-#;0}%)");
                AppendStatic(p, r, " 蓝[");
                AppendDynamic(p, r, string.IsNullOrEmpty(op.BlueSummary) ? "无" : op.BlueSummary);
                AppendStatic(p, r, "] 红[");
                AppendDynamic(p, r, string.IsNullOrEmpty(op.RedSummary) ? "无" : op.RedSummary);
                AppendStatic(p, r, "]\n");
            }
        }

        if (s.BlueSquads != null)
        {
            AppendStatic(p, r, "[我方(蓝军)3小队]\n");
            for (int i = 0; i < s.BlueSquads.Length; i++)
            {
                ref readonly SquadBrief sq = ref s.BlueSquads[i];
                if (sq.AliveCount <= 0)
                {
                    AppendStatic(p, r, $"{sq.Code} {sq.Name}({sq.Composition}): ");
                    AppendDynamic(p, r, "活0/" + sq.TotalCount + " 【已全灭-必须填D/空via,严禁操作】");
                    AppendStatic(p, r, "\n");
                    continue;
                }
                string fuelStr = sq.UsesFuel ? $" 油{sq.AvgFuelPct}%" : "";
                string depotTag = sq.InDepot ? "[补给圈内]" : "";
                AppendStatic(p, r, $"{sq.Code} {sq.Name}({sq.Composition}): ");
                AppendDynamic(p, r, $"活{sq.AliveCount}/{sq.TotalCount} 血{sq.AvgHpPct}% 弹{sq.AvgAmmoPct}%{fuelStr}(空弹{sq.ZeroAmmoCount})");
                AppendStatic(p, r, " 位于:");
                AppendDynamic(p, r, $"格{sq.GridCode}({sq.NearestLandmark}{depotTag})");
                AppendStatic(p, r, " 距A/B/C/基:");
                AppendDynamic(p, r, $"{sq.DistToA:0}/{sq.DistToB:0}/{sq.DistToC:0}/{sq.DistToBase:0}m");
                AppendStatic(p, r, " 上轮:");
                AppendDynamic(p, r, FormatOrderAndVia(sq.CurrentOrder, sq.CurrentVia));
                AppendStatic(p, r, "\n");
            }
        }

        if (s.RedSquads != null)
        {
            AppendStatic(p, r, "[敌方(红军)3小队情报]\n");
            for (int i = 0; i < s.RedSquads.Length; i++)
            {
                ref readonly SquadBrief rq = ref s.RedSquads[i];
                if (rq.AliveCount <= 0)
                {
                    AppendStatic(p, r, $"{rq.Code} {rq.Name}: ");
                    AppendDynamic(p, r, $"活0/{rq.TotalCount} 【已全灭】");
                    AppendStatic(p, r, "\n");
                    continue;
                }
                string fuelStr = rq.UsesFuel ? $" 油{rq.AvgFuelPct}%" : "";
                AppendStatic(p, r, $"{rq.Code} {rq.Name}: ");
                AppendDynamic(p, r, $"活{rq.AliveCount}/{rq.TotalCount} 血{rq.AvgHpPct}% 弹{rq.AvgAmmoPct}%{fuelStr}");
                AppendStatic(p, r, " 位于:");
                AppendDynamic(p, r, $"格{rq.GridCode}({rq.NearestLandmark ?? "前线"})");
                AppendStatic(p, r, " 现令:");
                AppendDynamic(p, r, FormatOrderTag(rq.CurrentOrder));
                AppendStatic(p, r, "\n");
            }
        }

        AppendStatic(p, r, "战局警报: ");
        AppendDynamic(p, r, string.IsNullOrEmpty(s.RecentEvents) ? "暂无异常" : s.RecentEvents);
    }

    public static string FormatOrderTag(string code)
    {
        switch ((code ?? "").ToUpperInvariant())
        {
            case "A": return "A(攻A点)";
            case "B": return "B(攻B点)";
            case "C": return "C(攻C点)";
            case "D": return "D(固守)";
            case "E": return "E(回基地补给)";
            default: return "待命";
        }
    }

    public static string FormatOrderAndVia(string orderCode, string viaCode)
    {
        string ord = FormatOrderTag(orderCode);
        string v = TacticalGridMap.NormalizeViaCode(viaCode);
        if (string.IsNullOrEmpty(v)) return ord;
        return ord + "(经" + v + ")";
    }
}

public static class TraditionalRtsAi
{
    public static void DecideOrders(in TacticalSnapshot s, bool isBlue, out string o1, out string o2, out string o3)
    {
        SquadBrief[] ours = isBlue ? s.BlueSquads : s.RedSquads;
        if (ours == null || ours.Length < 3 || s.Outposts == null || s.Outposts.Length < 3)
        {
            o1 = "B"; o2 = "A"; o3 = "C";
            return;
        }

        byte ownOwner = isBlue ? (byte)1 : (byte)2;
        int[] assignedOutpostCount = new int[3];
        string[] results = new string[3];

        for (int i = 0; i < 3; i++)
        {
            ref readonly SquadBrief sq = ref ours[i];
            if (sq.AliveCount <= 0)
            {
                results[i] = "D";
                continue;
            }

            bool inRecovery = sq.InDepot && (sq.AvgAmmoPct < 80 || (sq.UsesFuel && sq.AvgFuelPct < 80) || sq.AvgHpPct < 75);
            bool needsResupply = sq.AvgAmmoPct < 25
                              || (sq.UsesFuel && sq.AvgFuelPct < 24)
                              || sq.AvgHpPct < 35
                              || sq.ZeroAmmoCount >= Math.Max(1, (sq.AliveCount + 1) / 2);
            if (inRecovery || needsResupply)
            {
                results[i] = "E";
                continue;
            }

            int bestOp = i == 0 ? 1 : (i == 1 ? 0 : 2);
            float bestScore = float.MinValue;
            float[] dists = { sq.DistToA, sq.DistToB, sq.DistToC };

            for (int opIdx = 0; opIdx < 3; opIdx++)
            {
                ref readonly OutpostBrief op = ref s.Outposts[opIdx];
                int enemyGround = isBlue ? (op.RedTanks + op.RedInf) : (op.BlueTanks + op.BlueInf);
                int enemyTanks = isBlue ? op.RedTanks : op.BlueTanks;
                float score = 0f;

                if (i == 2)
                {
                    // Pure Drone squad hunts enemy ground concentrations (0 cap weight, don't camp empty owned outposts)
                    score += enemyGround * 36f;
                    score += enemyTanks * 14f;
                    if (op.Contested) score += 22f;
                    if (op.Owner != ownOwner) score += 16f;
                    score -= dists[opIdx] * 0.15f;
                }
                else
                {
                    if (op.Owner != ownOwner) score += 62f;
                    if (op.Contested) score += 26f;
                    score -= dists[opIdx] * 0.25f;
                    score -= assignedOutpostCount[opIdx] * 48f;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestOp = opIdx;
                }
            }

            if (i < 2) assignedOutpostCount[bestOp]++;
            results[i] = ((char)('A' + bestOp)).ToString();
        }

        o1 = results[0];
        o2 = results[1];
        o3 = results[2];
    }

    public static LlmCallResult BuildFallback(
        LlmTaskType taskType,
        in PromptPayload prompt,
        in TacticalSnapshot snap,
        string sourceReason,
        string backendLabel,
        double wallLatencyMs,
        string rawPreview = "",
        int probeSquadIdx = 0,
        LlmCallOptions opts = default)
    {
        DecideOrders(in snap, isBlue: true, out string o1, out string o2, out string o3);

        string summary;
        string plan = $"规则AI兜底: S1->{o1}, S2->{o2}, S3->{o3}（近点与补给阈值贪心）";
        if (taskType == LlmTaskType.MultiSquadChoice)
        {
            summary = plan;
        }
        else if (taskType == LlmTaskType.StrategicPlan)
        {
            summary = "【兜底战略】红军分兵抢点，蓝军稳守1-2个据点并及时回M1基地补给，避免孤军深入。";
        }
        else if (taskType == LlmTaskType.NewsHeadlines)
        {
            int lead = snap.BlueTickets - snap.RedTickets;
            string leadStr = lead >= 0 ? $"蓝方领先{lead}票" : $"红方领先{-lead}票";
            summary = $"【兜底动态】激战{snap.SimSeconds:0.0}秒！{leadStr}（占点 蓝{snap.BlueOwned}:红{snap.RedOwned}），双方正在A/B/C三点激烈拉锯！";
        }
        else
        {
            summary = $"【兜底回答】当前票数 蓝{snap.BlueTickets}:红{snap.RedTickets}，占点 蓝{snap.BlueOwned}:红{snap.RedOwned}。" +
                      $"按规则建议：S1{DescribeOrder(o1)}、S2{DescribeOrder(o2)}、S3{DescribeOrder(o3)}。";
        }

        string[] probeChoices = { o1, o2, o3 };
        string pChoice = (probeSquadIdx >= 0 && probeSquadIdx < 3) ? probeChoices[probeSquadIdx] : o1;

        return new LlmCallResult
        {
            TaskType = taskType,
            Source = sourceReason,
            Prompt = prompt,
            ThinkingText = "",
            RawOutput = string.IsNullOrEmpty(rawPreview) ? summary : rawPreview,
            DisplaySummary = summary,
            WallLatencyMs = wallLatencyMs,
            TtftMs = 0.0,
            PromptMs = 0.0,
            PredictMs = 0.0,
            PromptTokens = 0,
            CachedTokens = 0,
            CompletionTokens = 0,
            TokensPerSec = 0.0,
            ModelName = "TraditionalAI",
            BackendLabel = backendLabel ?? "fallback",
            FormatValid = false,
            UsedThinking = opts.EnableThinking,
            UsedSeed = opts.Seed,
            UsedTemp = opts.Temperature,
            LayerTag = opts.LayerTag ?? "兜底",
            OrderS1 = o1,
            OrderS2 = o2,
            OrderS3 = o3,
            ViaS1 = "",
            ViaS2 = "",
            ViaS3 = "",
            TacticalPlan = plan,
            ProbeChoice = pChoice
        };
    }

    public static string DescribeOrder(string code)
    {
        switch ((code ?? "").ToUpperInvariant())
        {
            case "A": return "攻A点(北)";
            case "B": return "攻B点(中)";
            case "C": return "攻C点(南)";
            case "D": return "原地固守";
            case "E": return "撤回基地补给";
            default: return "待命";
        }
    }
}

public sealed class LlamaServerHttpProvider
{
    static readonly HttpClient SharedHttp = new HttpClient
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    readonly string endpointUrl;
    readonly string modelName;
    readonly string backendLabel;

    // Shared factual game-meta & 4x3 terrain rules so KV cache reuses the invariant prefix cleanly
    const string GameMetaRules =
        "战场规则与真实玩法攻略（非现实常识，务必严格遵守）：\n" +
        "1. 【全图透明无战争迷雾】：红蓝随时看见全图所有单位位置（不存在“侦察/探路”机制）。\n" +
        "2. 【4x3战术网格与地形代价】：\n" +
        "   - 北排: N1(悬崖多)|N2(★A点,开阔84%)|N3(林岩北道)|N4(高地悬崖85%禁入)\n" +
        "   - 中排: M1(★蓝方补给基地,开阔)|M2(★中心大湖,水81%!坦克涉水降速至70%,步兵禁入)|M3(★B点,46%密林,坦克林地降速至42%)|M4(★红方补给基地)\n" +
        "   - 南排: S1(开阔90%)|S2(★C点,开阔66%)|S3(开阔83%,南路切B极佳跳板)|S4(红军南路开阔)\n" +
        "   - 【绕路铁律】：从M1直线去B点会穿过M2大湖严重减速，高优先让地面重坦走南线via:\"S2\"/\"S3\"或北线via:\"N2\"/\"N3\"干地包抄！\n" +
        "3. 【胜负机制】：占1点每秒扣敌2票；圈内双方都有地面兵则争夺冻结。稳占2个点(2:1)即持续赢票，不必三线硬拼。\n" +
        "4. 【真实兵种数值与克制（无护甲减伤！）】：\n" +
        "   - S1/R1 装甲主力(6重坦): 100血/50m射程/25伤/24炮/油续航约43秒，占点权重3；【绝对打不到无人机】！血<50%履带战损降速。\n" +
        "   - S2/R2 摩托步狙队(8步兵+4狙击,全员骑电动摩托): 12m/s极速且不耗油！无护甲减伤下总DPS高于坦克且能防空！步兵38m/60发，狙击66m/20发【2枪击落无人机、比坦克远16m白嫖】；12人占点极快；最怕敌方无人机炸弹10m AOE瞬秒。\n" +
        "   - S3/R3 投弹无人机(3架): 14m/s无视湖泊悬崖，每架仅4枚重磅炸弹(10m AOE步兵110伤瞬秒、坦克68伤两颗摧毁，会误伤10m内友军)，【油箱极短仅飞约17秒】，【0占点权重且打不到敌方无人机】，绝不能只派S3占空点；缺油(<25%)或空弹立刻单独选E回基地M1。\n" +
        "5. 【防幻觉铁律】：状态显示“活0/N【已全灭】”的小队已彻底阵亡无法移动或补给！它必须固定下令D且via填\"\"，战术说明严禁再提及该队！";

    public const string SystemPromptStrategic =
        "你是现代RTS蓝军高级战略参谋（高层System 2深度规划官），对手红军运行贪心近点脚本（只会盲目分兵抢未占点、不懂绕湖与兵种克制）。\n" +
        GameMetaRules + "\n" +
        "任务：输出下一阶段的蓝军大战略方针（85字以内紧凑中文，禁止JSON/Markdown/分条长篇）。必须明确：①主保哪2个据点；②重坦S1和步狙S2如何利用S1/S2/S3或N2绕开M2大湖；③如何局部2队合击吃掉红军单路与防空/投弹/回补节奏；忽略已全灭小队。";

    public const string SystemPromptTask1Plan =
        "你是现代RTS蓝军战术指挥官，目标是击败传统贪心红军AI并稳控至少2个据点赢票。\n" +
        GameMetaRules + "\n" +
        "指令枚举：A=攻A(N2) | B=攻B(M3) | C=攻C(S2) | D=固守 | E=回M1补给。\n" +
        "绕路途径V1/V2/V3枚举：\"\"(直行)或合法干地中转格\"N2\",\"N3\",\"S1\",\"S2\",\"S3\"（S3无人机、D/E指令、全灭队一律填\"\"）。\n" +
        "战术原则：贯彻高层战略；局部2打1吃强敌；低弹/低油(<25%)派E回补，在基地补到>=80%立刻出击；全灭小队填D。\n" +
        "输出格式硬性要求：只输出单行合法JSON，不要Markdown或解释：{\"S1\":\"A\",\"V1\":\"N2\",\"S2\":\"B\",\"V2\":\"S3\",\"S3\":\"B\",\"V3\":\"\",\"plan\":\"28字以内中文意图\"}";

    public const string SystemPromptTask1Pure =
        "你是现代RTS蓝军战术指挥官。\n" +
        GameMetaRules + "\n" +
        "请为S1/S2/S3输出目标字母(A/B/C/D/E)与安全干地绕路格(V1/V2/V3∈{\"\",\"N2\",\"N3\",\"S1\",\"S2\",\"S3\"}；无人机S3与全灭队填\"\"；全灭队指令填D)。\n" +
        "只输出单行紧凑JSON，不要解释：{\"S1\":\"?\",\"V1\":\"?\",\"S2\":\"?\",\"V2\":\"?\",\"S3\":\"?\",\"V3\":\"?\"}";

    public const string SystemPromptTask1Probe =
        "你是RTS战术决策评估器（全图透明无战争迷雾；M2中心是大湖会拖慢坦克，S2/S3和N2是干地；S1=6重坦不能对空；S2=8步4狙全摩托能防空且抢点最快；S3=3投弹机无占点权重且17s油耗）。遵循避实击虚、缺弹缺油回M1基地补给原则，只输出单个大写字母(A/B/C/D/E)。";

    public const string SystemPromptTask2Headlines =
        "你是战地新闻与前线社交频道主编，根据实时战局数据写出真实、抓人眼球的中文内容。\n" +
        "硬性规则：战场全图透明无战争迷雾；M2是拖慢坦克的中心大湖；S1/R1是6重坦、S2/R2是8步兵+4狙击手全员骑电动摩托、S3/R3是3架空中投弹无人机。必须紧扣真实网格位置、据点归属、趟湖减速、步狙防空、投弹机空袭或空弹缺油回补，严禁编造“侦察/探路”或不存在的单位，禁止Markdown加粗或多余解释。";

    public const string SystemPromptTask3Chat =
        "你是RTS战场实时战术参谋，完全掌握底层数值与4×3网格地形：\n" +
        GameMetaRules + "\n" +
        "请结合实时战场数据与多轮上下文，用简洁、有数据依据的中文直接回答测试者问题（2至5句话），严禁输出JSON或编造“侦察”机制。";

    public LlamaServerHttpProvider(string baseUrl, string modelName, string backendLabel)
    {
        string trimmed = (baseUrl ?? "").Trim().TrimEnd('/');
        if (trimmed.EndsWith("/v1/chat/completions", StringComparison.OrdinalIgnoreCase))
            endpointUrl = trimmed;
        else if (trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            endpointUrl = trimmed + "/chat/completions";
        else
            endpointUrl = trimmed + "/v1/chat/completions";

        this.modelName = string.IsNullOrEmpty(modelName) ? "gemma-4-e2b" : modelName;
        this.backendLabel = string.IsNullOrEmpty(backendLabel) ? "llama-vulkan" : backendLabel;
    }

    public Task<LlmCallResult> EvaluateChoiceAsync(
        TacticalSnapshot snap,
        bool includePlan,
        int maxTokens,
        int timeoutMs,
        LlmCallOptions opts,
        CancellationToken ct)
    {
        TacticalSnapshot copy = snap;
        PromptPayload prompt = PromptBuilder.BuildTask1ChoicePrompt(in copy, includePlan);
        return Task.Run(() => EvaluateChoiceInternalAsync(copy, prompt, includePlan, maxTokens, timeoutMs, opts, ct), ct);
    }

    public Task<LlmCallResult> StreamStrategicPlanAsync(
        TacticalSnapshot snap,
        int maxTokens,
        int timeoutMs,
        LlmCallOptions opts,
        Action<string, string, double> onDelta,
        CancellationToken ct)
    {
        TacticalSnapshot copy = snap;
        PromptPayload prompt = PromptBuilder.BuildStrategicPrompt(in copy);
        return Task.Run(() => StreamFreeTextInternalAsync(copy, LlmTaskType.StrategicPlan, prompt, maxTokens, timeoutMs, opts, onDelta, ct), ct);
    }

    public Task<LlmCallResult> ProbeSingleSquadAsync(
        TacticalSnapshot snap,
        int squadIdx,
        int timeoutMs,
        LlmCallOptions opts,
        CancellationToken ct,
        bool permuted = false)
    {
        TacticalSnapshot copy = snap;
        PromptPayload prompt = PromptBuilder.BuildSingleProbePrompt(in copy, squadIdx, permuted);
        opts.EnableThinking = false;
        opts.Temperature = 0.0;
        return Task.Run(() => ProbeSingleInternalAsync(copy, prompt, squadIdx, permuted, timeoutMs, opts, ct), ct);
    }

    public Task<PermutationTestResult> RunOptionPermutationTestAsync(
        TacticalSnapshot snap,
        int squadIdx,
        int timeoutMs,
        LlmCallOptions opts,
        CancellationToken ct)
    {
        TacticalSnapshot copy = snap;
        opts.EnableThinking = false;
        opts.Temperature = 0.0;
        return Task.Run(async () =>
        {
            PromptPayload pNorm = PromptBuilder.BuildSingleProbePrompt(in copy, squadIdx, permuted: false);
            PromptPayload pPerm = PromptBuilder.BuildSingleProbePrompt(in copy, squadIdx, permuted: true);
            LlmCallResult rNorm = await ProbeSingleInternalAsync(copy, pNorm, squadIdx, permuted: false, timeoutMs, opts, ct).ConfigureAwait(false);
            LlmCallResult rPerm = await ProbeSingleInternalAsync(copy, pPerm, squadIdx, permuted: true, timeoutMs, opts, ct).ConfigureAwait(false);

            string semNorm = MapPermutedLetterToSemantic(rNorm.ProbeChoice, permuted: false);
            string semPerm = MapPermutedLetterToSemantic(rPerm.ProbeChoice, permuted: true);
            bool bothLive = rNorm.Source == "LIVE_LLM" && rPerm.Source == "LIVE_LLM";
            bool consistent = bothLive && !string.IsNullOrEmpty(semNorm) && semNorm == semPerm;
            string sqCode = (copy.BlueSquads != null && squadIdx < copy.BlueSquads.Length) ? copy.BlueSquads[squadIdx].Code : "S1";

            string detail = bothLive
                ? $"{sqCode} 正序='{rNorm.ProbeChoice}'({TraditionalRtsAi.DescribeOrder(semNorm)}) vs 乱序='{rPerm.ProbeChoice}'({TraditionalRtsAi.DescribeOrder(semPerm)}) -> {(consistent ? "语义一致✓" : "疑似位置偏置⚠")}"
                : $"{sqCode} 乱序检测未完成 ({rNorm.Source}/{rPerm.Source})";

            return new PermutationTestResult
            {
                SquadCode = sqCode,
                OrderNormalSemantic = semNorm,
                OrderPermutedSemantic = semPerm,
                RawNormal = rNorm.ProbeChoice,
                RawPermuted = rPerm.ProbeChoice,
                Consistent = consistent,
                LatNormalMs = rNorm.WallLatencyMs,
                LatPermutedMs = rPerm.WallLatencyMs,
                DetailSummary = detail
            };
        }, ct);
    }

    public Task<LlmCallResult> StreamFreeTextAsync(
        TacticalSnapshot snap,
        LlmTaskType taskType,
        string userQuestion,
        int maxTokens,
        int timeoutMs,
        LlmCallOptions opts,
        Action<string, string, double> onDelta,
        CancellationToken ct,
        NewsHeadlineStyle headlineStyle = NewsHeadlineStyle.BreakingNews)
    {
        TacticalSnapshot copy = snap;
        PromptPayload prompt = taskType == LlmTaskType.NewsHeadlines
            ? PromptBuilder.BuildTask2HeadlinesPrompt(in copy, headlineStyle)
            : PromptBuilder.BuildTask3ChatPrompt(in copy, userQuestion);

        return Task.Run(() => StreamFreeTextInternalAsync(copy, taskType, prompt, maxTokens, timeoutMs, opts, onDelta, ct), ct);
    }

    async Task<LlmCallResult> EvaluateChoiceInternalAsync(
        TacticalSnapshot c,
        PromptPayload prompt,
        bool includePlan,
        int maxTokens,
        int timeoutMs,
        LlmCallOptions opts,
        CancellationToken externalCt)
    {
        var sw = Stopwatch.StartNew();
        if (IsEndpointDisabled())
        {
            sw.Stop();
            return TraditionalRtsAi.BuildFallback(LlmTaskType.MultiSquadChoice, in prompt, in c, "FALLBACK_OFF", backendLabel, sw.Elapsed.TotalMilliseconds, opts: opts);
        }

        const string viaProps = "\"V1\":{\"type\":\"string\",\"enum\":[\"\",\"N2\",\"N3\",\"S1\",\"S2\",\"S3\"]}," +
                                "\"V2\":{\"type\":\"string\",\"enum\":[\"\",\"N2\",\"N3\",\"S1\",\"S2\",\"S3\"]}," +
                                "\"V3\":{\"type\":\"string\",\"enum\":[\"\",\"N2\",\"N3\",\"S1\",\"S2\",\"S3\"]}";
        const string ordProps = "\"S1\":{\"type\":\"string\",\"enum\":[\"A\",\"B\",\"C\",\"D\",\"E\"]}," +
                                "\"S2\":{\"type\":\"string\",\"enum\":[\"A\",\"B\",\"C\",\"D\",\"E\"]}," +
                                "\"S3\":{\"type\":\"string\",\"enum\":[\"A\",\"B\",\"C\",\"D\",\"E\"]}";

        string schema = includePlan
            ? "\"response_format\":{\"type\":\"json_schema\",\"json_schema\":{\"name\":\"squad_orders_via\",\"strict\":true,\"schema\":{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{" + ordProps + "," + viaProps + ",\"plan\":{\"type\":\"string\"}},\"required\":[\"S1\",\"V1\",\"S2\",\"V2\",\"S3\",\"V3\",\"plan\"]}}}"
            : "\"response_format\":{\"type\":\"json_schema\",\"json_schema\":{\"name\":\"squad_orders_via_pure\",\"strict\":true,\"schema\":{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{" + ordProps + "," + viaProps + "},\"required\":[\"S1\",\"V1\",\"S2\",\"V2\",\"S3\",\"V3\"]}}}";

        double temp = opts.Temperature >= 0.0 ? opts.Temperature : (opts.Seed >= 0 ? (opts.EnableThinking ? 0.20 : 0.05) : 0.65);
        int effMaxTok = opts.EnableThinking ? Math.Max(420, maxTokens) : Math.Max(76, maxTokens);
        string payload = BuildChatJson(in prompt, temp, effMaxTok, stream: false, logprobs: false, opts: opts, extraPropJson: schema);
        var httpRes = await PostNonStreamAsync(payload, timeoutMs, externalCt, sw).ConfigureAwait(false);
        if (!httpRes.Ok)
            return TraditionalRtsAi.BuildFallback(LlmTaskType.MultiSquadChoice, in prompt, in c, httpRes.Reason, backendLabel, sw.Elapsed.TotalMilliseconds, httpRes.BodyOrError, opts: opts);

        TryExtractJsonString(httpRes.BodyOrError, "reasoning_content", out string thinkText);
        if (!TryExtractJsonString(httpRes.BodyOrError, "content", out string content) || string.IsNullOrWhiteSpace(content))
            return TraditionalRtsAi.BuildFallback(LlmTaskType.MultiSquadChoice, in prompt, in c, "FALLBACK_PARSE_ERROR", backendLabel, sw.Elapsed.TotalMilliseconds, Truncate(httpRes.BodyOrError, 260), opts: opts);

        string trimmed = StripCodeFences(content.Trim());
        int b0 = trimmed.IndexOf('{');
        int b1 = trimmed.LastIndexOf('}');
        if (b0 < 0 || b1 <= b0)
            return TraditionalRtsAi.BuildFallback(LlmTaskType.MultiSquadChoice, in prompt, in c, "FALLBACK_PARSE_ERROR", backendLabel, sw.Elapsed.TotalMilliseconds, trimmed, opts: opts);

        string innerJson = trimmed.Substring(b0, b1 - b0 + 1);
        if (!TryExtractJsonString(innerJson, "S1", out string r1) ||
            !TryExtractJsonString(innerJson, "S2", out string r2) ||
            !TryExtractJsonString(innerJson, "S3", out string r3))
        {
            return TraditionalRtsAi.BuildFallback(LlmTaskType.MultiSquadChoice, in prompt, in c, "FALLBACK_PARSE_ERROR", backendLabel, sw.Elapsed.TotalMilliseconds, trimmed, opts: opts);
        }

        string o1 = NormalizeOrderLetter(r1);
        string o2 = NormalizeOrderLetter(r2);
        string o3 = NormalizeOrderLetter(r3);
        if (o1 == null || o2 == null || o3 == null)
        {
            return TraditionalRtsAi.BuildFallback(LlmTaskType.MultiSquadChoice, in prompt, in c, "FALLBACK_PARSE_ERROR", backendLabel, sw.Elapsed.TotalMilliseconds, trimmed, opts: opts);
        }

        TryExtractJsonString(innerJson, "V1", out string rawV1);
        TryExtractJsonString(innerJson, "V2", out string rawV2);
        TryExtractJsonString(innerJson, "V3", out string rawV3);
        string v1 = NormalizeViaForSquad(o1, rawV1, isDroneSquad: false, c.BlueSquads, 0, ref o1);
        string v2 = NormalizeViaForSquad(o2, rawV2, isDroneSquad: false, c.BlueSquads, 1, ref o2);
        string v3 = NormalizeViaForSquad(o3, rawV3, isDroneSquad: true, c.BlueSquads, 2, ref o3);

        string plan = "";
        if (includePlan && TryExtractJsonString(innerJson, "plan", out string pText))
            plan = (pText ?? "").Trim();
        if (string.IsNullOrEmpty(plan))
            plan = $"S1->{PromptBuilder.FormatOrderAndVia(o1, v1)}, S2->{PromptBuilder.FormatOrderAndVia(o2, v2)}, S3->{PromptBuilder.FormatOrderAndVia(o3, v3)}";

        ExtractTimings(httpRes.BodyOrError, sw.Elapsed.TotalMilliseconds, out double promptMs, out double predictMs, out int promptTok, out int cacheTok, out int compTok, out double tokSec);

        return new LlmCallResult
        {
            TaskType = LlmTaskType.MultiSquadChoice,
            Source = "LIVE_LLM",
            Prompt = prompt,
            ThinkingText = (thinkText ?? "").Trim(),
            RawOutput = trimmed,
            DisplaySummary = plan,
            WallLatencyMs = sw.Elapsed.TotalMilliseconds,
            TtftMs = sw.Elapsed.TotalMilliseconds,
            PromptMs = promptMs,
            PredictMs = predictMs,
            PromptTokens = promptTok,
            CachedTokens = cacheTok,
            CompletionTokens = compTok,
            TokensPerSec = tokSec,
            ModelName = modelName,
            BackendLabel = backendLabel,
            FormatValid = true,
            UsedThinking = opts.EnableThinking,
            UsedSeed = opts.Seed,
            UsedTemp = temp,
            LayerTag = opts.LayerTag ?? (opts.EnableThinking ? "单层·深思" : "战术·低思"),
            OrderS1 = o1,
            OrderS2 = o2,
            OrderS3 = o3,
            ViaS1 = v1,
            ViaS2 = v2,
            ViaS3 = v3,
            TacticalPlan = plan
        };
    }

    static string NormalizeViaForSquad(string order, string rawVia, bool isDroneSquad, SquadBrief[] squads, int idx, ref string orderRef)
    {
        if (squads != null && idx < squads.Length && squads[idx].AliveCount <= 0)
        {
            orderRef = "D";
            return "";
        }
        if (isDroneSquad || order == "D" || order == "E")
            return "";
        return TacticalGridMap.NormalizeViaCode(rawVia);
    }

    async Task<LlmCallResult> ProbeSingleInternalAsync(
        TacticalSnapshot c,
        PromptPayload prompt,
        int squadIdx,
        bool permuted,
        int timeoutMs,
        LlmCallOptions opts,
        CancellationToken externalCt)
    {
        var sw = Stopwatch.StartNew();
        if (IsEndpointDisabled())
        {
            sw.Stop();
            return TraditionalRtsAi.BuildFallback(LlmTaskType.MultiSquadChoice, in prompt, in c, "FALLBACK_OFF", backendLabel, sw.Elapsed.TotalMilliseconds, probeSquadIdx: squadIdx, opts: opts);
        }

        opts.EnableThinking = false;
        string payload = BuildChatJson(in prompt, temperature: 0.0, maxTokens: 1, stream: false, logprobs: true, opts: opts, extraPropJson: null);
        var httpRes = await PostNonStreamAsync(payload, timeoutMs, externalCt, sw).ConfigureAwait(false);
        if (!httpRes.Ok)
            return TraditionalRtsAi.BuildFallback(LlmTaskType.MultiSquadChoice, in prompt, in c, httpRes.Reason, backendLabel, sw.Elapsed.TotalMilliseconds, httpRes.BodyOrError, squadIdx, opts: opts);

        TryExtractJsonString(httpRes.BodyOrError, "content", out string content);
        string choice = NormalizeOrderLetter(content);
        List<TokenProbEntry> topProbs = ParseTopLogprobs(httpRes.BodyOrError);
        if (choice == null && topProbs != null && topProbs.Count > 0)
            choice = NormalizeOrderLetter(topProbs[0].Token);

        string semantic = MapPermutedLetterToSemantic(choice ?? "B", permuted);
        ExtractTimings(httpRes.BodyOrError, sw.Elapsed.TotalMilliseconds, out double promptMs, out double predictMs, out int promptTok, out int cacheTok, out int compTok, out double tokSec);
        string sqCode = (c.BlueSquads != null && squadIdx < c.BlueSquads.Length) ? c.BlueSquads[squadIdx].Code : "S1";

        TraditionalRtsAi.DecideOrders(in c, isBlue: true, out string d1, out string d2, out string d3);
        string o1 = squadIdx == 0 ? semantic : d1;
        string o2 = squadIdx == 1 ? semantic : d2;
        string o3 = squadIdx == 2 ? semantic : d3;

        var probStr = new StringBuilder();
        if (topProbs != null)
        {
            for (int i = 0; i < topProbs.Count; i++)
            {
                if (i > 0) probStr.Append("  ");
                probStr.AppendFormat(CultureInfo.InvariantCulture, "{0}:{1:0}%", topProbs[i].Token.Trim(), topProbs[i].Prob * 100.0);
            }
        }

        return new LlmCallResult
        {
            TaskType = LlmTaskType.MultiSquadChoice,
            Source = choice != null ? "LIVE_LLM" : "FALLBACK_PARSE_ERROR",
            Prompt = prompt,
            ThinkingText = "",
            RawOutput = string.IsNullOrEmpty(content) ? Truncate(httpRes.BodyOrError, 180) : content.Trim(),
            DisplaySummary = $"{sqCode} 1-Tok选择={semantic} ({TraditionalRtsAi.DescribeOrder(semantic)}) | {probStr}",
            WallLatencyMs = sw.Elapsed.TotalMilliseconds,
            TtftMs = sw.Elapsed.TotalMilliseconds,
            PromptMs = promptMs,
            PredictMs = predictMs,
            PromptTokens = promptTok,
            CachedTokens = cacheTok,
            CompletionTokens = Math.Max(1, compTok),
            TokensPerSec = tokSec,
            ModelName = modelName,
            BackendLabel = backendLabel,
            FormatValid = choice != null,
            UsedThinking = false,
            UsedSeed = opts.Seed,
            UsedTemp = 0.0,
            LayerTag = permuted ? "1-Tok·乱序" : "1-Tok·探针",
            OrderS1 = o1,
            OrderS2 = o2,
            OrderS3 = o3,
            ViaS1 = "",
            ViaS2 = "",
            ViaS3 = "",
            TacticalPlan = $"{sqCode}单队1-Tok探测: {TraditionalRtsAi.DescribeOrder(semantic)}",
            IsSingleProbe = true,
            ProbeSquad = sqCode,
            ProbeChoice = choice ?? "?",
            TopProbs = topProbs
        };
    }

    async Task<LlmCallResult> StreamFreeTextInternalAsync(
        TacticalSnapshot c,
        LlmTaskType taskType,
        PromptPayload prompt,
        int maxTokens,
        int timeoutMs,
        LlmCallOptions opts,
        Action<string, string, double> onDelta,
        CancellationToken externalCt)
    {
        var sw = Stopwatch.StartNew();
        if (IsEndpointDisabled())
        {
            sw.Stop();
            return TraditionalRtsAi.BuildFallback(taskType, in prompt, in c, "FALLBACK_OFF", backendLabel, sw.Elapsed.TotalMilliseconds, opts: opts);
        }

        double defaultTemp = taskType == LlmTaskType.StrategicPlan ? (opts.Seed >= 0 ? 0.20 : 0.60) : (opts.Seed >= 0 ? 0.25 : 0.70);
        double temp = opts.Temperature >= 0.0 ? opts.Temperature : defaultTemp;
        int effMaxTok = opts.EnableThinking ? Math.Max(380, maxTokens) : Math.Max(48, maxTokens);

        string payload = BuildChatJson(in prompt, temp, effMaxTok, stream: true, logprobs: false, opts: opts, extraPropJson: "\"stream_options\":{\"include_usage\":true}");
        var thinkAccum = new StringBuilder(512);
        var contentAccum = new StringBuilder(512);
        double ttftMs = -1.0;
        double promptMs = 0.0, predictMs = 0.0, tokSec = 0.0;
        int promptTok = 0, cacheTok = 0, compTok = 0;
        int deltaChunks = 0;

        using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt))
        {
            timeoutCts.CancelAfter(Math.Max(50, timeoutMs));
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Post, endpointUrl))
                {
                    req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                    using (var resp = await SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode)
                        {
                            string errBody = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            sw.Stop();
                            return TraditionalRtsAi.BuildFallback(taskType, in prompt, in c, "FALLBACK_UNREACHABLE", backendLabel, sw.Elapsed.TotalMilliseconds, Truncate($"HTTP {(int)resp.StatusCode}: {errBody}", 180), opts: opts);
                        }

                        using (var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var reader = new StreamReader(stream, Encoding.UTF8))
                        {
                            using (timeoutCts.Token.Register(() => { try { stream.Dispose(); } catch { } }))
                            {
                                while (!timeoutCts.Token.IsCancellationRequested)
                                {
                                    string line = await reader.ReadLineAsync().ConfigureAwait(false);
                                    if (line == null) break;
                                    if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                                    string data = line.Length > 5 ? line.Substring(5).Trim() : "";
                                    if (data.Length == 0 || data == "[DONE]") continue;

                                    bool updated = false;
                                    if (TryExtractSseDeltaField(data, "reasoning_content", out string rDelta) && !string.IsNullOrEmpty(rDelta))
                                    {
                                        if (ttftMs < 0.0) ttftMs = sw.Elapsed.TotalMilliseconds;
                                        thinkAccum.Append(rDelta);
                                        deltaChunks++;
                                        updated = true;
                                    }
                                    if (TryExtractSseDeltaField(data, "content", out string cDelta) && !string.IsNullOrEmpty(cDelta))
                                    {
                                        if (ttftMs < 0.0) ttftMs = sw.Elapsed.TotalMilliseconds;
                                        contentAccum.Append(cDelta);
                                        deltaChunks++;
                                        updated = true;
                                    }
                                    if (updated)
                                        onDelta?.Invoke(thinkAccum.ToString(), contentAccum.ToString(), ttftMs);

                                    if (data.IndexOf("\"timings\"", StringComparison.Ordinal) >= 0 ||
                                        data.IndexOf("\"usage\"", StringComparison.Ordinal) >= 0)
                                    {
                                        ExtractTimings(data, sw.Elapsed.TotalMilliseconds, out double pm, out double prm, out int pt, out int ct, out int cpt, out double ts);
                                        if (pm > 0) promptMs = pm;
                                        if (prm > 0) predictMs = prm;
                                        if (pt > 0) promptTok = pt;
                                        if (ct > 0) cacheTok = ct;
                                        if (cpt > 0) compTok = cpt;
                                        if (ts > 0) tokSec = ts;
                                    }
                                }
                            }
                        }
                    }
                }

                sw.Stop();
                if (timeoutCts.IsCancellationRequested)
                {
                    string reason = externalCt.IsCancellationRequested ? "FALLBACK_OFF" : "FALLBACK_TIMEOUT";
                    return TraditionalRtsAi.BuildFallback(taskType, in prompt, in c, reason, backendLabel, sw.Elapsed.TotalMilliseconds, $"Stream timeout > {timeoutMs}ms | partial={contentAccum}", opts: opts);
                }

                string full = contentAccum.ToString().Trim();
                string fullThink = thinkAccum.ToString().Trim();
                if (string.IsNullOrEmpty(full))
                    return TraditionalRtsAi.BuildFallback(taskType, in prompt, in c, "FALLBACK_PARSE_ERROR", backendLabel, sw.Elapsed.TotalMilliseconds, $"Empty content (think={Truncate(fullThink, 120)})", opts: opts);

                string summary = taskType == LlmTaskType.StrategicPlan
                    ? full.Replace("**", "").Replace("\r", "").Replace("\n", " ").Trim()
                    : full;

                if (ttftMs < 0.0) ttftMs = sw.Elapsed.TotalMilliseconds;
                if (compTok <= 0) compTok = Math.Max(1, deltaChunks);
                if (tokSec <= 0.0)
                {
                    double genSec = Math.Max(0.005, (sw.Elapsed.TotalMilliseconds - ttftMs) / 1000.0);
                    tokSec = compTok / genSec;
                }

                return new LlmCallResult
                {
                    TaskType = taskType,
                    Source = "LIVE_LLM",
                    Prompt = prompt,
                    ThinkingText = fullThink,
                    RawOutput = full,
                    DisplaySummary = summary,
                    WallLatencyMs = sw.Elapsed.TotalMilliseconds,
                    TtftMs = ttftMs,
                    PromptMs = promptMs > 0 ? promptMs : ttftMs,
                    PredictMs = predictMs > 0 ? predictMs : Math.Max(0.0, sw.Elapsed.TotalMilliseconds - ttftMs),
                    PromptTokens = promptTok,
                    CachedTokens = cacheTok,
                    CompletionTokens = compTok,
                    TokensPerSec = tokSec,
                    ModelName = modelName,
                    BackendLabel = backendLabel,
                    FormatValid = true,
                    UsedThinking = opts.EnableThinking,
                    UsedSeed = opts.Seed,
                    UsedTemp = temp,
                    LayerTag = opts.LayerTag ?? (taskType == LlmTaskType.StrategicPlan ? "战略·高思" : (taskType == LlmTaskType.NewsHeadlines ? "战地频道" : "参谋问答"))
                };
            }
            catch (OperationCanceledException)
            {
                sw.Stop();
                string reason = externalCt.IsCancellationRequested ? "FALLBACK_OFF" : "FALLBACK_TIMEOUT";
                return TraditionalRtsAi.BuildFallback(taskType, in prompt, in c, reason, backendLabel, sw.Elapsed.TotalMilliseconds, $"Timeout > {timeoutMs}ms", opts: opts);
            }
            catch (Exception ex)
            {
                sw.Stop();
                string reason = timeoutCts.IsCancellationRequested
                    ? (externalCt.IsCancellationRequested ? "FALLBACK_OFF" : "FALLBACK_TIMEOUT")
                    : "FALLBACK_UNREACHABLE";
                return TraditionalRtsAi.BuildFallback(taskType, in prompt, in c, reason, backendLabel, sw.Elapsed.TotalMilliseconds, Truncate(ex.Message, 180), opts: opts);
            }
        }
    }

    struct HttpPostResult
    {
        public bool Ok;
        public string Reason;
        public string BodyOrError;
    }

    async Task<HttpPostResult> PostNonStreamAsync(string payloadJson, int timeoutMs, CancellationToken externalCt, Stopwatch sw)
    {
        using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt))
        {
            timeoutCts.CancelAfter(Math.Max(50, timeoutMs));
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Post, endpointUrl))
                {
                    req.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
                    using (var resp = await SharedHttp.SendAsync(req, timeoutCts.Token).ConfigureAwait(false))
                    {
                        string respBody = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        sw.Stop();
                        if (!resp.IsSuccessStatusCode)
                        {
                            return new HttpPostResult
                            {
                                Ok = false,
                                Reason = "FALLBACK_UNREACHABLE",
                                BodyOrError = Truncate($"HTTP {(int)resp.StatusCode}: {respBody}", 200)
                            };
                        }
                        return new HttpPostResult { Ok = true, Reason = "OK", BodyOrError = respBody };
                    }
                }
            }
            catch (OperationCanceledException)
            {
                sw.Stop();
                return new HttpPostResult
                {
                    Ok = false,
                    Reason = externalCt.IsCancellationRequested ? "FALLBACK_OFF" : "FALLBACK_TIMEOUT",
                    BodyOrError = $"Timeout > {timeoutMs}ms"
                };
            }
            catch (Exception ex)
            {
                sw.Stop();
                return new HttpPostResult
                {
                    Ok = false,
                    Reason = "FALLBACK_UNREACHABLE",
                    BodyOrError = Truncate(ex.Message, 180)
                };
            }
        }
    }

    bool IsEndpointDisabled()
    {
        return string.IsNullOrEmpty(endpointUrl) || endpointUrl.StartsWith("none", StringComparison.OrdinalIgnoreCase);
    }

    string BuildChatJson(in PromptPayload prompt, double temperature, int maxTokens, bool stream, bool logprobs, in LlmCallOptions opts, string extraPropJson)
    {
        var sb = new StringBuilder(3200);
        sb.Append("{\"model\":\"");
        AppendJsonEscaped(sb, modelName);
        sb.AppendFormat(CultureInfo.InvariantCulture, "\",\"temperature\":{0:0.##},\"seed\":{1},\"max_tokens\":{2},\"stream\":{3},",
            temperature, opts.Seed, Math.Max(1, maxTokens), stream ? "true" : "false");
        if (logprobs)
            sb.Append("\"logprobs\":true,\"top_logprobs\":5,");
        sb.Append("\"cache_prompt\":true,\"chat_template_kwargs\":{\"enable_thinking\":");
        sb.Append(opts.EnableThinking ? "true}," : "false},");
        if (!string.IsNullOrEmpty(extraPropJson))
        {
            sb.Append(extraPropJson);
            sb.Append(',');
        }
        sb.Append("\"messages\":[{\"role\":\"system\",\"content\":\"");
        AppendJsonEscaped(sb, prompt.SystemPlain);
        sb.Append("\"}");

        if (opts.ChatHistory != null && opts.ChatHistory.Count > 0)
        {
            int start = Math.Max(0, opts.ChatHistory.Count - 3);
            for (int i = start; i < opts.ChatHistory.Count; i++)
            {
                var turn = opts.ChatHistory[i];
                if (string.IsNullOrWhiteSpace(turn.Key) || string.IsNullOrWhiteSpace(turn.Value)) continue;
                sb.Append(",{\"role\":\"user\",\"content\":\"");
                AppendJsonEscaped(sb, turn.Key);
                sb.Append("\"},{\"role\":\"assistant\",\"content\":\"");
                AppendJsonEscaped(sb, turn.Value);
                sb.Append("\"}");
            }
        }

        sb.Append(",{\"role\":\"user\",\"content\":\"");
        AppendJsonEscaped(sb, prompt.UserPlain);
        sb.Append("\"}]}");
        return sb.ToString();
    }

    public static string MapPermutedLetterToSemantic(string letter, bool permuted)
    {
        string c = NormalizeOrderLetter(letter) ?? "B";
        if (!permuted) return c;
        switch (c)
        {
            case "A": return "C";
            case "B": return "E";
            case "C": return "A";
            case "D": return "B";
            case "E": return "D";
            default: return "B";
        }
    }

    static string NormalizeOrderLetter(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Trim().ToUpperInvariant();
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            if (ch >= 'A' && ch <= 'E')
                return ch.ToString();
        }
        return null;
    }

    static string StripCodeFences(string s)
    {
        if (!s.StartsWith("```", StringComparison.Ordinal)) return s;
        int nl = s.IndexOf('\n');
        int end = s.LastIndexOf("```", StringComparison.Ordinal);
        if (nl >= 0 && end > nl)
            return s.Substring(nl + 1, end - nl - 1).Trim();
        return s;
    }

    static void ExtractTimings(
        string json,
        double wallMs,
        out double promptMs,
        out double predictMs,
        out int promptTokens,
        out int cachedTokens,
        out int completionTokens,
        out double tokPerSec)
    {
        TryExtractJsonDouble(json, "prompt_ms", out promptMs);
        TryExtractJsonDouble(json, "predicted_ms", out predictMs);
        TryExtractJsonDouble(json, "predicted_per_second", out tokPerSec);
        cachedTokens = TryExtractJsonInt(json, "cache_n", out int cn) ? cn
                     : (TryExtractJsonInt(json, "cached_tokens", out int ct2) ? ct2 : 0);
        promptTokens = TryExtractJsonInt(json, "prompt_n", out int pn) ? pn
                     : (TryExtractJsonInt(json, "prompt_tokens", out int pt2) ? pt2 : 0);
        completionTokens = TryExtractJsonInt(json, "predicted_n", out int prn) ? prn
                         : (TryExtractJsonInt(json, "completion_tokens", out int ct3) ? ct3 : 0);

        if (tokPerSec <= 0.0 && completionTokens > 0)
        {
            double genMs = predictMs > 0.0 ? predictMs : wallMs;
            if (genMs > 1.0) tokPerSec = completionTokens / (genMs / 1000.0);
        }
    }

    static bool TryExtractSseDeltaField(string chunkJson, string fieldName, out string delta)
    {
        delta = null;
        int deltaIdx = chunkJson.IndexOf("\"delta\"", StringComparison.Ordinal);
        if (deltaIdx < 0) return false;
        string slice = chunkJson.Substring(deltaIdx);
        return TryExtractJsonString(slice, fieldName, out delta);
    }

    static List<TokenProbEntry> ParseTopLogprobs(string json)
    {
        var list = new List<TokenProbEntry>(5);
        int idx = json.IndexOf("\"top_logprobs\"", StringComparison.Ordinal);
        if (idx < 0) return list;
        int arrStart = json.IndexOf('[', idx);
        if (arrStart < 0) return list;

        int arrEnd = -1;
        int depth = 0;
        bool inStr = false;
        for (int i = arrStart; i < json.Length; i++)
        {
            char c = json[i];
            if (c == '\\' && inStr) { i++; continue; }
            if (c == '"') { inStr = !inStr; continue; }
            if (inStr) continue;
            if (c == '[') depth++;
            else if (c == ']')
            {
                depth--;
                if (depth == 0) { arrEnd = i; break; }
            }
        }
        if (arrEnd <= arrStart) return list;

        string arr = json.Substring(arrStart + 1, arrEnd - arrStart - 1);
        int pos = 0;
        while (pos < arr.Length && list.Count < 5)
        {
            int obj0 = arr.IndexOf('{', pos);
            if (obj0 < 0) break;
            int obj1 = -1;
            int bDepth = 0;
            bool oStr = false;
            for (int i = obj0; i < arr.Length; i++)
            {
                char c = arr[i];
                if (c == '\\' && oStr) { i++; continue; }
                if (c == '"') { oStr = !oStr; continue; }
                if (oStr) continue;
                if (c == '{') bDepth++;
                else if (c == '}')
                {
                    bDepth--;
                    if (bDepth == 0) { obj1 = i; break; }
                }
            }
            if (obj1 <= obj0) break;
            string item = arr.Substring(obj0, obj1 - obj0 + 1);
            if (TryExtractJsonString(item, "token", out string tok) && TryExtractJsonDouble(item, "logprob", out double lp))
            {
                list.Add(new TokenProbEntry { Token = tok ?? "?", Prob = Math.Exp(lp) });
            }
            pos = obj1 + 1;
        }
        return list;
    }

    internal static void AppendJsonEscaped(StringBuilder sb, string s)
    {
        if (string.IsNullOrEmpty(s)) return;
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (ch < 0x20)
                        sb.AppendFormat(CultureInfo.InvariantCulture, "\\u{0:X4}", (int)ch);
                    else
                        sb.Append(ch);
                    break;
            }
        }
    }

    static bool TryFindKeyColon(string json, string key, out int valueStart)
    {
        valueStart = -1;
        string pattern = "\"" + key + "\"";
        int idx = 0;
        while (idx < json.Length)
        {
            int found = json.IndexOf(pattern, idx, StringComparison.Ordinal);
            if (found < 0) return false;
            int pos = found + pattern.Length;
            while (pos < json.Length && char.IsWhiteSpace(json[pos])) pos++;
            if (pos < json.Length && json[pos] == ':')
            {
                pos++;
                while (pos < json.Length && char.IsWhiteSpace(json[pos])) pos++;
                valueStart = pos;
                return pos < json.Length;
            }
            idx = found + pattern.Length;
        }
        return false;
    }

    internal static bool TryExtractJsonString(string json, string key, out string val)
    {
        val = null;
        if (!TryFindKeyColon(json, key, out int pos) || json[pos] != '"') return false;
        pos++;
        var sb = new StringBuilder();
        while (pos < json.Length)
        {
            char c = json[pos++];
            if (c == '"')
            {
                val = sb.ToString();
                return true;
            }
            if (c == '\\' && pos < json.Length)
            {
                char esc = json[pos++];
                switch (esc)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (pos + 4 <= json.Length &&
                            int.TryParse(json.Substring(pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                        {
                            sb.Append((char)code);
                            pos += 4;
                        }
                        break;
                    default: sb.Append(esc); break;
                }
            }
            else
            {
                sb.Append(c);
            }
        }
        return false;
    }

    internal static bool TryExtractJsonInt(string json, string key, out int val)
    {
        val = 0;
        if (!TryFindKeyColon(json, key, out int pos)) return false;
        int end = pos;
        if (end < json.Length && json[end] == '-') end++;
        while (end < json.Length && char.IsDigit(json[end])) end++;
        if (end == pos) return false;
        return int.TryParse(json.Substring(pos, end - pos), NumberStyles.Integer, CultureInfo.InvariantCulture, out val);
    }

    internal static bool TryExtractJsonDouble(string json, string key, out double val)
    {
        val = 0.0;
        if (!TryFindKeyColon(json, key, out int pos)) return false;
        int end = pos;
        while (end < json.Length)
        {
            char c = json[end];
            if (char.IsDigit(c) || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E')
                end++;
            else
                break;
        }
        if (end == pos) return false;
        return double.TryParse(json.Substring(pos, end - pos), NumberStyles.Float, CultureInfo.InvariantCulture, out val);
    }

    static string Truncate(string s, int maxLen)
    {
        if (string.IsNullOrEmpty(s) || s.Length <= maxLen) return s ?? "";
        return s.Substring(0, maxLen) + "...";
    }
}
