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

public enum StrategicDoctrine
{
    Auto = 0,
    FocusFire = 1,     // 重兵合围
    FlankAvoid = 2,    // 避实击虚
    AntiAirHunt = 3,   // 防空狩猎
    SteadyPush = 4,    // 缓步推进
    TerrainTrap = 5,   // 地利伏击
    DesperatePush = 6  // 绝境强攻
}

public struct LlmCallOptions
{
    public bool EnableThinking;
    public int Seed;            // 42 for deterministic replay, -1 for random
    public double Temperature;  // < 0 uses task default
    public List<KeyValuePair<string, string>> ChatHistory;
    public string LayerTag;
    public StrategicDoctrine ForcedDoctrine;
    public bool IsBlueTeam;
    public bool LowSpecNews;
}

public struct OutpostBrief
{
    public char Label;        // 'A' | 'B' | 'C'
    public string Direction;  // 北 | 中 | 南
    public string GridCode;   // 北2 | 中3 | 南2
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
    public string GridCode;        // 北1..南4
    public string NearestLandmark; // e.g. 中1·蓝基地补给圈
    public float DistToA;
    public float DistToB;
    public float DistToC;
    public float DistToBase;
    public string CurrentOrder; // A | B | C | D | E | IDLE
    public string CurrentVia;   // "" | 北2 | 北3 | 南1 | 南2 | 南3 | 南4
    public string ObservableStatus; // e.g. 行军中(朝北) / 交战中 / 静止待命
    public bool InDepot;
    public float OrderHoldSec;
    public float MoveSpeedMps;
}

public struct TacticalSnapshot
{
    public float SimSeconds;
    public bool PerspectiveIsBlue;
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
    public string ActiveDoctrine;
    public float StrategySimSec;
    public float StrategyAgeSec;
    public string LastBluePlan;
    public string BattleHistoryLog;
    public string HomeTerrainSummary;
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
    public bool IsBlueTeam;

    // Task 1 orders & two-stage detour waypoints
    public string OrderS1;
    public string OrderS2;
    public string OrderS3;
    public string ViaS1;
    public string ViaS2;
    public string ViaS3;
    public string TacticalPlan;
    public string SelectedDoctrine;
    public string DoctrineReason;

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

    public static readonly string[] LegalViaCodes = { "", "北2", "北3", "南1", "南2", "南3", "南4" };

    public static readonly string[] AllDoctrineNames =
    {
        "重兵合围", "避实击虚", "防空狩猎", "缓步推进", "地利伏击", "绝境强攻"
    };

    public static string GetDoctrineName(StrategicDoctrine d)
    {
        switch (d)
        {
            case StrategicDoctrine.FocusFire: return "重兵合围";
            case StrategicDoctrine.FlankAvoid: return "避实击虚";
            case StrategicDoctrine.AntiAirHunt: return "防空狩猎";
            case StrategicDoctrine.SteadyPush: return "缓步推进";
            case StrategicDoctrine.TerrainTrap: return "地利伏击";
            case StrategicDoctrine.DesperatePush: return "绝境强攻";
            default: return "AI自选";
        }
    }

    public static string GetDoctrineShortLabel(StrategicDoctrine d)
    {
        switch (d)
        {
            case StrategicDoctrine.FocusFire: return "合围";
            case StrategicDoctrine.FlankAvoid: return "避实";
            case StrategicDoctrine.AntiAirHunt: return "防空";
            case StrategicDoctrine.SteadyPush: return "缓推";
            case StrategicDoctrine.TerrainTrap: return "伏击";
            case StrategicDoctrine.DesperatePush: return "绝境";
            default: return "AI自选";
        }
    }

    public static StrategicDoctrine ParseDoctrineArg(string raw)
    {
        string s = (raw ?? "").Trim();
        if (string.IsNullOrEmpty(s) || string.Equals(s, "auto", StringComparison.OrdinalIgnoreCase) || s == "AI自选")
            return StrategicDoctrine.Auto;
        if (s.Contains("合围")) return StrategicDoctrine.FocusFire;
        if (s.Contains("避实")) return StrategicDoctrine.FlankAvoid;
        if (s.Contains("防空")) return StrategicDoctrine.AntiAirHunt;
        if (s.Contains("缓")) return StrategicDoctrine.SteadyPush;
        if (s.Contains("伏击")) return StrategicDoctrine.TerrainTrap;
        if (s.Contains("绝境")) return StrategicDoctrine.DesperatePush;
        return StrategicDoctrine.Auto;
    }

    public static readonly GridCellInfo[] Cells =
    {
        new GridCellInfo { Code = "北1", CenterX = -69f, CenterZ =  60f, ShortLabel = "北1 悬崖",         IsHazard = true },
        new GridCellInfo { Code = "北2", CenterX =  -8f, CenterZ =  60f, ShortLabel = "北2 A点·开阔",     IsHazard = false },
        new GridCellInfo { Code = "北3", CenterX =  52f, CenterZ =  60f, ShortLabel = "北3 北道·林岩",    IsHazard = false },
        new GridCellInfo { Code = "北4", CenterX = 112f, CenterZ =  60f, ShortLabel = "北4 悬崖禁入",     IsHazard = true },
        new GridCellInfo { Code = "中1", CenterX = -69f, CenterZ =   0f, ShortLabel = "中1 蓝基地",       IsHazard = false },
        new GridCellInfo { Code = "中2", CenterX =  -8f, CenterZ =   0f, ShortLabel = "中2 大湖·涉水70%", IsHazard = true },
        new GridCellInfo { Code = "中3", CenterX =  52f, CenterZ =   0f, ShortLabel = "中3 B点·密林42%",  IsHazard = false },
        new GridCellInfo { Code = "中4", CenterX = 112f, CenterZ =   0f, ShortLabel = "中4 红基地",       IsHazard = false },
        new GridCellInfo { Code = "南1", CenterX = -69f, CenterZ = -60f, ShortLabel = "南1 南快道",       IsHazard = false },
        new GridCellInfo { Code = "南2", CenterX =  -8f, CenterZ = -60f, ShortLabel = "南2 C点·开阔",     IsHazard = false },
        new GridCellInfo { Code = "南3", CenterX =  52f, CenterZ = -60f, ShortLabel = "南3 南坦途",       IsHazard = false },
        new GridCellInfo { Code = "南4", CenterX = 112f, CenterZ = -60f, ShortLabel = "南4 红南道",       IsHazard = false }
    };

    public static string WorldToGridCode(float x, float z)
    {
        string row = z >= 30f ? "北" : (z >= -30f ? "中" : "南");
        int col = x < -38f ? 1 : (x < 22f ? 2 : (x < 82f ? 3 : 4));
        return row + col.ToString(CultureInfo.InvariantCulture);
    }

    public static readonly string[] DefaultDoctrineNames =
    {
        "重兵合围", "避实击虚", "防空狩猎", "缓步推进", "地利伏击", "绝境强攻"
    };

    public static string[] BuildShuffledDoctrines(int shuffleSeed)
    {
        var arr = (string[])DefaultDoctrineNames.Clone();
        var rng = new System.Random(shuffleSeed);
        for (int i = arr.Length - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            string tmp = arr[i];
            arr[i] = arr[j];
            arr[j] = tmp;
        }
        return arr;
    }

    public static string NormalizeViaCode(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw.Trim().ToUpperInvariant();
        if (s == "NONE" || s == "NULL" || s == "无" || s == "直行") return "";
        if (s == "N2") return "北2";
        if (s == "N3") return "北3";
        if (s == "S1") return "南1";
        if (s == "S2") return "南2";
        if (s == "S3") return "南3";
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
            case "北2": x = 10f; z = 62f; return true;  // A point open ground
            case "北3": x = 42f; z = 48f; return true;  // North corridor bypass
            case "南1": x = -64f; z = -56f; return true; // South open highway
            case "南2": x = 6f; z = -66f; return true;  // C point open ground
            case "南3": x = 52f; z = -58f; return true; // South dry flank to B
            case "南4": x = 112f; z = -58f; return true; // Red south corridor bypass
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

    public static void AppendDynamic(
        StringBuilder plain,
        StringBuilder rich,
        string value,
        string diffKey = null,
        Dictionary<string, string> prevDiff = null,
        Dictionary<string, string> nextDiff = null)
    {
        string safe = value ?? "";
        plain.Append(safe);
        bool changed = false;
        if (!string.IsNullOrEmpty(diffKey))
        {
            if (nextDiff != null) nextDiff[diffKey] = safe;
            if (prevDiff != null && prevDiff.TryGetValue(diffKey, out string oldVal) && !string.Equals(oldVal, safe, StringComparison.Ordinal))
                changed = true;
        }
        rich.Append(changed ? "<b><color=#FF6B6B>" : "<b><color=#FFD54F>");
        rich.Append(EscapeRich(safe));
        rich.Append("</color></b>");
    }

    public static string EscapeRich(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if (s.IndexOf('<') < 0 && s.IndexOf('>') < 0) return s;
        return s.Replace("<", "‹").Replace(">", "›");
    }

    public static PromptPayload BuildStrategicPrompt(
        in TacticalSnapshot snap,
        StrategicDoctrine forcedDoctrine = StrategicDoctrine.Auto,
        Dictionary<string, string> prevDiff = null,
        Dictionary<string, string> nextDiff = null,
        string[] doctrineOrder = null)
    {
        var up = new StringBuilder(1900);
        var ur = new StringBuilder(2900);
        AppendSnapshotBody(in snap, up, ur, prevDiff, nextDiff);
        if (forcedDoctrine != StrategicDoctrine.Auto)
        {
            string dn = TacticalGridMap.GetDoctrineName(forcedDoctrine);
            AppendStatic(up, ur, "\n【指定作战思想约束】: 本轮必须严格围绕 ");
            AppendDynamic(up, ur, dn, "forced_doc", prevDiff, nextDiff);
            AppendStatic(up, ur, " 来制定具体落地方案！");
        }
        string[] docs = (doctrineOrder != null && doctrineOrder.Length == 6) ? doctrineOrder : TacticalGridMap.DefaultDoctrineNames;
        AppendStatic(up, ur, "\n选型参考: 己侧近点有双侧翼或敌重兵蹲一点→优先[避实击虚]; 先稳控近点再逐次扩展或已控2点保胜→优先[缓步推进]; 善用中2大湖/中3密林拖慢敌坦→优先[地利伏击]; 敌3队无人机活跃威胁我方→优先[防空狩猎]; 敌分队孤立可2打1速吃→优先[重兵合围]; 票数落后须速翻盘→优先[绝境强攻]。");
        AppendStatic(up, ur, $"\n请先写why分析战局，再从【{string.Join(" / ", docs)}】选出最契合的1项，输出单行合法JSON（严禁Markdown，why在前）:\n{{\"why\":\"20-40字说明看到了什么局势与地利距离为何选它\",\"doctrine\":\"六选一\",\"strategy\":\"80字以内具体方案:写明先抢[己侧近点]哪个点、再夺哪第2点、1/2队走北3还是南2/南3绕湖、3队避开敌步狙节奏\"}}");
        return new PromptPayload
        {
            SystemPlain = LlamaServerHttpProvider.SystemPromptStrategic,
            UserPlain = up.ToString(),
            UserRich = ur.ToString()
        };
    }

    public static PromptPayload BuildTask1ChoicePrompt(
        in TacticalSnapshot snap,
        bool includePlan,
        Dictionary<string, string> prevDiff = null,
        Dictionary<string, string> nextDiff = null)
    {
        var up = new StringBuilder(2000);
        var ur = new StringBuilder(3200);
        AppendSnapshotBody(in snap, up, ur, prevDiff, nextDiff);
        if (!string.IsNullOrEmpty(snap.ActiveStrategy))
        {
            string docPrefix = string.IsNullOrEmpty(snap.ActiveDoctrine) ? "" : $"[{snap.ActiveDoctrine}] ";
            AppendStatic(up, ur, string.Format(CultureInfo.InvariantCulture,
                "\n【高层大战略参考(制定于 {0:0.0}s，已过 {1:0.0}s；仅供参考，若战局已变以实时态势为准)】: ",
                snap.StrategySimSec >= 0f ? snap.StrategySimSec : 0f,
                snap.StrategyAgeSec >= 0f ? snap.StrategyAgeSec : 0f));
            AppendDynamic(up, ur, docPrefix + snap.ActiveStrategy, "active_strat", prevDiff, nextDiff);
        }

        string homeBase = snap.PerspectiveIsBlue ? "中1" : "中4";
        AppendStatic(up, ur, $"\n指令枚举: A=攻A点(北2) B=攻B点(中3) C=攻C点(南2) D=原地固守 E=回我方基地{homeBase}补给维修");
        AppendStatic(up, ur, "\n途经绕路枚举(V1/V2): \"\"=直行 | \"北2\"=经北2绕 | \"北3\"=经北道 | \"南1\"=经南西道 | \"南2\"=经C点南绕 | \"南3\"=经南坦途 | \"南4\"=经南东道 (3队无人机V3/已全灭/选D/E一律填\"\")");
        if (includePlan)
        {
            AppendStatic(up, ur, "\n输出单行合法JSON（plan在前，严格按plan得出指令）: {\"plan\":\"35-65字因果说明: 先写看到了什么实时战况/警报，再写一致的S1/S2/S3指令\",\"S1\":\"?\",\"V1\":\"?\",\"S2\":\"?\",\"V2\":\"?\",\"S3\":\"?\",\"V3\":\"\"}");
        }
        else
        {
            AppendStatic(up, ur, "\n严禁解释或换行，只输出单行JSON: {\"S1\":\"?\",\"V1\":\"?\",\"S2\":\"?\",\"V2\":\"?\",\"S3\":\"?\",\"V3\":\"\"}");
        }
        return new PromptPayload
        {
            SystemPlain = includePlan ? LlamaServerHttpProvider.SystemPromptTask1Plan : LlamaServerHttpProvider.SystemPromptTask1Pure,
            UserPlain = up.ToString(),
            UserRich = ur.ToString()
        };
    }

    public static PromptPayload BuildSingleProbePrompt(
        in TacticalSnapshot snap,
        int squadIdx,
        bool permuted,
        Dictionary<string, string> prevDiff = null,
        Dictionary<string, string> nextDiff = null)
    {
        var up = new StringBuilder(1400);
        var ur = new StringBuilder(2200);
        AppendSnapshotBody(in snap, up, ur, prevDiff, nextDiff);
        SquadBrief[] mySquads = snap.PerspectiveIsBlue ? snap.BlueSquads : snap.RedSquads;
        SquadBrief sq = (mySquads != null && squadIdx >= 0 && squadIdx < mySquads.Length)
            ? mySquads[squadIdx]
            : default;
        string homeBase = snap.PerspectiveIsBlue ? "中1" : "中4";

        AppendStatic(up, ur, "\n单队紧急决策目标: ");
        AppendDynamic(up, ur, $"S{squadIdx + 1}({sq.Name}@格{sq.GridCode})", "probe_sq", prevDiff, nextDiff);
        AppendStatic(up, ur, "\n可选动作字母映射:\n");
        if (!permuted)
        {
            AppendStatic(up, ur, $"A = 进攻/争夺 A点(北·北2)\nB = 进攻/争夺 B点(中·中3)\nC = 进攻/争夺 C点(南·南2)\nD = 原地固守警戒\nE = 撤回我方基地{homeBase}补给维修\n");
        }
        else
        {
            AppendStatic(up, ur, $"A = 进攻/争夺 C点(南·南2)\nB = 撤回我方基地{homeBase}补给维修\nC = 进攻/争夺 A点(北·北2)\nD = 进攻/争夺 B点(中·中3)\nE = 原地固守警戒\n");
        }
        AppendStatic(up, ur, "只回复单个大写字母(A/B/C/D/E)，不要解释。");

        return new PromptPayload
        {
            SystemPlain = LlamaServerHttpProvider.SystemPromptTask1Probe,
            UserPlain = up.ToString(),
            UserRich = ur.ToString()
        };
    }

    public static PromptPayload BuildTask2HeadlinesPrompt(
        in TacticalSnapshot snap,
        NewsHeadlineStyle style,
        Dictionary<string, string> prevDiff = null,
        Dictionary<string, string> nextDiff = null)
    {
        var up = new StringBuilder(1700);
        var ur = new StringBuilder(2800);
        AppendSnapshotBody(in snap, up, ur, prevDiff, nextDiff);
        if (style == NewsHeadlineStyle.Tabloid)
        {
            AppendStatic(up, ur, "\n生成要求: 风格=");
            AppendDynamic(up, ur, "毒舌爆款小报", "news_style", prevDiff, nextDiff);
            AppendStatic(up, ur, "，请直接输出3条带吐槽、反讽或悬念的标题党战地头条（编号1. 2. 3.，每条14-28字，直戳某方失误、趟中2大湖减速、空弹哑火或反杀高光）。");
        }
        else if (style == NewsHeadlineStyle.SoldierTweets)
        {
            if (!string.IsNullOrEmpty(snap.BattleHistoryLog))
            {
                AppendStatic(up, ur, "\n[近期战况参考]\n");
                AppendDynamic(up, ur, snap.BattleHistoryLog, "hist_log", prevDiff, nextDiff);
            }
            AppendStatic(up, ur, "\n生成要求: 风格=");
            AppendDynamic(up, ur, "士兵推特(前线社交动态)", "news_style", prevDiff, nextDiff);
            AppendStatic(up, ur, "，请以场上【活>0】真实存活兵种的第一人称口吻（严禁以已全灭小队口吻发推），直接输出3条鲜活的战地短推文（格式：@蓝军重坦车长: ... #标签，可含1条红军存活兵种视角；每条35字以内，必须紧扣真实网格位置(如中2大湖泥泞/南2抢点)、缺油空弹或投弹机空袭等真实战况，严禁编造场外设定）。");
        }
        else
        {
            AppendStatic(up, ur, "\n生成要求: 风格=");
            AppendDynamic(up, ur, "战地突发头条", "news_style", prevDiff, nextDiff);
            AppendStatic(up, ur, "，请直接输出3条不同角度的新闻标题（编号1. 2. 3.，每条14-26字，短促有力有画面感）。");
        }
        return new PromptPayload
        {
            SystemPlain = LlamaServerHttpProvider.SystemPromptTask2Headlines,
            UserPlain = up.ToString(),
            UserRich = ur.ToString()
        };
    }

    public static PromptPayload BuildLowSpecNewsPrompt(
        in TacticalSnapshot snap,
        NewsHeadlineStyle style,
        Dictionary<string, string> prevDiff = null,
        Dictionary<string, string> nextDiff = null)
    {
        var up = new StringBuilder(512);
        var ur = new StringBuilder(900);

        AppendStatic(up, ur, "战况 t=");
        AppendDynamic(up, ur, $"{snap.SimSeconds:0}s", "ls_t", prevDiff, nextDiff);
        AppendStatic(up, ur, " | 票数 蓝");
        AppendDynamic(up, ur, $"{snap.BlueTickets}:红{snap.RedTickets}", "ls_tkt", prevDiff, nextDiff);

        var opStr = new StringBuilder(48);
        if (snap.Outposts != null)
        {
            for (int i = 0; i < snap.Outposts.Length; i++)
            {
                var o = snap.Outposts[i];
                string own = o.Owner == 1 ? "蓝" : (o.Owner == 2 ? "红" : "中立");
                if (i > 0) opStr.Append(' ');
                opStr.Append(o.Label).Append('(').Append(own).Append(')');
            }
        }
        AppendStatic(up, ur, " | 据点 ");
        AppendDynamic(up, ur, opStr.ToString(), "ls_op", prevDiff, nextDiff);

        AppendStatic(up, ur, "\n蓝军: ");
        AppendDynamic(up, ur, FormatCompactTeamLine(snap.BlueSquads), "ls_blue", prevDiff, nextDiff);
        AppendStatic(up, ur, "\n红军: ");
        AppendDynamic(up, ur, FormatCompactTeamLine(snap.RedSquads), "ls_red", prevDiff, nextDiff);

        if (!string.IsNullOrEmpty(snap.RecentEvents))
        {
            string ev = snap.RecentEvents.Replace('\n', ' ').Trim();
            if (ev.Length > 64) ev = ev.Substring(0, 64);
            AppendStatic(up, ur, "\n动态: ");
            AppendDynamic(up, ur, ev, "ls_ev", prevDiff, nextDiff);
        }

        if (style == NewsHeadlineStyle.Tabloid)
        {
            AppendStatic(up, ur, "\n任务: 毒舌小报风格，直接输出2条带吐槽的中文战地标题（编号1. 2.，每条14-24字）。");
        }
        else if (style == NewsHeadlineStyle.SoldierTweets)
        {
            AppendStatic(up, ur, "\n任务: 以当前存活兵种口吻输出2条战地短推文（格式：@蓝军重坦: 内容 #标签，每条28字内，严禁全灭小队发言）。");
        }
        else
        {
            AppendStatic(up, ur, "\n任务: 突发战地快讯风格，直接输出2条简短有力的中文新闻标题（编号1. 2.，每条14-24字）。");
        }

        return new PromptPayload
        {
            SystemPlain = LlamaServerHttpProvider.SystemPromptLowSpecNews,
            UserPlain = up.ToString(),
            UserRich = ur.ToString()
        };
    }

    static string FormatCompactTeamLine(SquadBrief[] squads)
    {
        if (squads == null || squads.Length == 0) return "无";
        var sb = new StringBuilder(96);
        for (int i = 0; i < squads.Length; i++)
        {
            var s = squads[i];
            if (i > 0) sb.Append(" ");
            if (s.AliveCount <= 0)
                sb.Append(s.Code).Append("(全灭)");
            else
                sb.Append(s.Code).Append(s.Name.Substring(0, Math.Min(2, s.Name.Length)))
                  .Append('(').Append(s.AliveCount).Append('/').Append(s.TotalCount)
                  .Append(",血").Append(s.AvgHpPct).Append("%,在").Append(s.GridCode).Append(')');
        }
        return sb.ToString();
    }

    public static PromptPayload BuildTask3ChatPrompt(
        in TacticalSnapshot snap,
        string userQuestion,
        Dictionary<string, string> prevDiff = null,
        Dictionary<string, string> nextDiff = null)
    {
        var up = new StringBuilder(2200);
        var ur = new StringBuilder(3400);
        AppendSnapshotBody(in snap, up, ur, prevDiff, nextDiff);
        if (!string.IsNullOrEmpty(snap.ActiveStrategy))
        {
            string docPrefix = string.IsNullOrEmpty(snap.ActiveDoctrine) ? "" : $"[{snap.ActiveDoctrine}] ";
            AppendStatic(up, ur, "\n当前战略参考: ");
            AppendDynamic(up, ur, docPrefix + snap.ActiveStrategy, "active_strat", prevDiff, nextDiff);
        }
        if (!string.IsNullOrEmpty(snap.BattleHistoryLog))
        {
            AppendStatic(up, ur, "\n[本局关键战况与红蓝双方决策时间线]\n");
            AppendDynamic(up, ur, snap.BattleHistoryLog, "hist_log", prevDiff, nextDiff);
        }
        AppendStatic(up, ur, "\n测试者提问: ");
        AppendDynamic(up, ur, string.IsNullOrWhiteSpace(userQuestion) ? "当前哪边占优？三支小队下一步怎么走位配合作战？" : userQuestion.Trim(), "user_q", prevDiff, nextDiff);
        return new PromptPayload
        {
            SystemPlain = LlamaServerHttpProvider.SystemPromptTask3Chat,
            UserPlain = up.ToString(),
            UserRich = ur.ToString()
        };
    }

    static void AppendSnapshotBody(
        in TacticalSnapshot s,
        StringBuilder p,
        StringBuilder r,
        Dictionary<string, string> prevDiff,
        Dictionary<string, string> nextDiff)
    {
        bool isBlue = s.PerspectiveIsBlue;
        string myCamp = isBlue ? "蓝军" : "红军";
        string enCamp = isBlue ? "红军" : "蓝军";
        string myBase = isBlue ? "中1" : "中4";
        string enBase = isBlue ? "中4" : "中1";
        int myTickets = isBlue ? s.BlueTickets : s.RedTickets;
        int enTickets = isBlue ? s.RedTickets : s.BlueTickets;
        int myOwned = isBlue ? s.BlueOwned : s.RedOwned;
        int enOwned = isBlue ? s.RedOwned : s.BlueOwned;
        int myDepotA = isBlue ? s.BlueDepotAmmo : s.RedDepotAmmo;
        int myDepotF = isBlue ? s.BlueDepotFuelL : s.RedDepotFuelL;
        int enDepotA = isBlue ? s.RedDepotAmmo : s.BlueDepotAmmo;
        int enDepotF = isBlue ? s.RedDepotFuelL : s.BlueDepotFuelL;

        AppendStatic(p, r, $"我方阵营:{myCamp}(S1/S2/S3,基地{myBase}) | 敌方:{enCamp}(敌1/敌2/敌3,基地{enBase})\n");
        if (!string.IsNullOrEmpty(s.HomeTerrainSummary))
            AppendStatic(p, r, $"我方基地地利: {s.HomeTerrainSummary}\n");
        AppendStatic(p, r, "时间:");
        AppendDynamic(p, r, string.Format(CultureInfo.InvariantCulture, "{0:0.0}s", s.SimSeconds), "sim_t", prevDiff, nextDiff);
        AppendStatic(p, r, " 状态:");
        AppendDynamic(p, r, s.BattlePhase ?? "待命", "phase", prevDiff, nextDiff);
        AppendStatic(p, r, " | 票数 我方:");
        AppendDynamic(p, r, myTickets.ToString(CultureInfo.InvariantCulture), "myt", prevDiff, nextDiff);
        AppendStatic(p, r, " 敌方:");
        AppendDynamic(p, r, enTickets.ToString(CultureInfo.InvariantCulture), "ent", prevDiff, nextDiff);
        AppendStatic(p, r, " | 占点 我");
        AppendDynamic(p, r, myOwned.ToString(CultureInfo.InvariantCulture), "myo", prevDiff, nextDiff);
        AppendStatic(p, r, "/敌");
        AppendDynamic(p, r, enOwned.ToString(CultureInfo.InvariantCulture), "eno", prevDiff, nextDiff);
        AppendStatic(p, r, $"\n后勤 我方基地{myBase}(弹");
        AppendDynamic(p, r, myDepotA.ToString(CultureInfo.InvariantCulture), "mya", prevDiff, nextDiff);
        AppendStatic(p, r, "/油");
        AppendDynamic(p, r, $"{myDepotF}L", "myf", prevDiff, nextDiff);
        AppendStatic(p, r, $") 敌基地{enBase}(弹");
        AppendDynamic(p, r, enDepotA.ToString(CultureInfo.InvariantCulture), "ena", prevDiff, nextDiff);
        AppendStatic(p, r, "/油");
        AppendDynamic(p, r, $"{enDepotF}L", "enf", prevDiff, nextDiff);
        AppendStatic(p, r, ")\n");

        if (s.Outposts != null)
        {
            AppendStatic(p, r, "[据点态势]\n");
            for (int i = 0; i < s.Outposts.Length; i++)
            {
                ref readonly OutpostBrief op = ref s.Outposts[i];
                byte myCode = isBlue ? (byte)1 : (byte)2;
                byte enCode = isBlue ? (byte)2 : (byte)1;
                string ownerStr = op.Contested ? "争夺中" : (op.Owner == myCode ? "我占" : (op.Owner == enCode ? "敌占" : "中立"));
                int relCap = isBlue ? op.CapturePct : -op.CapturePct;
                string mySum = isBlue ? op.BlueSummary : op.RedSummary;
                string enSum = isBlue ? op.RedSummary : op.BlueSummary;
                string gCode = string.IsNullOrEmpty(op.GridCode) ? (op.Label == 'A' ? "北2" : (op.Label == 'B' ? "中3" : "南2")) : op.GridCode;
                string opKey = "op" + op.Label;
                AppendStatic(p, r, $"{op.Label}({op.Direction}·{gCode}): ");
                AppendDynamic(p, r, $"{ownerStr}({relCap:+#;-#;0}%)", opKey + "_st", prevDiff, nextDiff);
                AppendStatic(p, r, " 我[");
                AppendDynamic(p, r, string.IsNullOrEmpty(mySum) ? "无" : mySum, opKey + "_my", prevDiff, nextDiff);
                AppendStatic(p, r, "] 敌[");
                AppendDynamic(p, r, string.IsNullOrEmpty(enSum) ? "无" : enSum, opKey + "_en", prevDiff, nextDiff);
                AppendStatic(p, r, "]\n");
            }
        }

        SquadBrief[] mySquads = isBlue ? s.BlueSquads : s.RedSquads;
        SquadBrief[] enSquads = isBlue ? s.RedSquads : s.BlueSquads;

        if (mySquads != null)
        {
            AppendStatic(p, r, $"[我方({myCamp})3小队]\n");
            for (int i = 0; i < mySquads.Length; i++)
            {
                ref readonly SquadBrief sq = ref mySquads[i];
                string sk = "S" + (i + 1);
                if (sq.AliveCount <= 0)
                {
                    AppendStatic(p, r, $"{sk} {sq.Name}({sq.Composition}): ");
                    AppendDynamic(p, r, "活0/" + sq.TotalCount + " 【已全灭-必须填D/空via,严禁操作】", sk + "_st", prevDiff, nextDiff);
                    AppendStatic(p, r, "\n");
                    continue;
                }
                float spd = sq.MoveSpeedMps > 0.5f ? sq.MoveSpeedMps : (i == 0 ? 9f : (i == 1 ? 12f : 14f));
                int etaA = (int)Math.Round(sq.DistToA / spd);
                int etaB = (int)Math.Round(sq.DistToB / spd);
                int etaC = (int)Math.Round(sq.DistToC / spd);
                int etaBase = (int)Math.Round(sq.DistToBase / spd);
                string holdTxt = sq.OrderHoldSec > 0.1f ? $"[已执行{sq.OrderHoldSec:0.0}s]" : "";
                string fuelStr = sq.UsesFuel ? $" 油{sq.AvgFuelPct}%" : "";
                string depotTag = sq.InDepot ? "[补给圈内]" : "";
                bool lowHp = (i < 2 && sq.AvgHpPct < 45) || (i == 2 && sq.AvgHpPct < 55);
                bool lowSup = sq.AvgAmmoPct < 25 || sq.ZeroAmmoCount > 0 || (sq.UsesFuel && sq.AvgFuelPct < (i == 2 ? 40 : 24));
                bool readyAtBase = sq.InDepot && sq.AvgHpPct >= 75 && sq.AvgAmmoPct >= 80 && (!sq.UsesFuel || sq.AvgFuelPct >= 80);
                string statusTag;
                if (!sq.InDepot && (lowHp || lowSup))
                {
                    statusTag = " 【⚠️本队须撤E回补】";
                }
                else if (readyAtBase)
                {
                    statusTag = " 【✅满编禁E/D→必攻A/B/C】";
                }
                else if (sq.InDepot)
                {
                    statusTag = " 【补给维修中】";
                }
                else
                {
                    statusTag = " 【状态健康→禁选E!继续作战/抢点】";
                    string curOrd = (sq.CurrentOrder ?? "").ToUpperInvariant();
                    int ordIdx = curOrd == "A" ? 0 : (curOrd == "B" ? 1 : (curOrd == "C" ? 2 : -1));
                    if (ordIdx >= 0 && s.Outposts != null && ordIdx < s.Outposts.Length)
                    {
                        ref readonly OutpostBrief targetOp = ref s.Outposts[ordIdx];
                        byte ownC = isBlue ? (byte)1 : (byte)2;
                        float dTarget = ordIdx == 0 ? sq.DistToA : (ordIdx == 1 ? sq.DistToB : sq.DistToC);
                        if ((targetOp.Owner != ownC || targetOp.Contested) && sq.OrderHoldSec > 0.5f && sq.OrderHoldSec < 16f && dTarget > 22f)
                            statusTag = $" 【健康夺{curOrd}行军中→保持原令勿折返,禁选E】";
                        else if (myOwned >= 2 && targetOp.Owner == ownC)
                            statusTag = $" 【健康稳守已占{curOrd}点→守点协防,禁选E】";
                    }
                }

                AppendStatic(p, r, $"{sk} {sq.Name}({sq.Composition}): ");
                AppendDynamic(p, r, $"活{sq.AliveCount}/{sq.TotalCount} 血{sq.AvgHpPct}% 弹{sq.AvgAmmoPct}%{fuelStr}(空弹{sq.ZeroAmmoCount}){statusTag}", sk + "_st", prevDiff, nextDiff);
                AppendStatic(p, r, " 位于:");
                AppendDynamic(p, r, $"格{sq.GridCode}({sq.NearestLandmark}{depotTag})", sk + "_pos", prevDiff, nextDiff);
                AppendStatic(p, r, " 距A/B/C/基(行军耗时):");
                AppendDynamic(p, r, $"{sq.DistToA:0}m({etaA}s)/{sq.DistToB:0}m({etaB}s)/{sq.DistToC:0}m({etaC}s)/{sq.DistToBase:0}m({etaBase}s)", sk + "_dist", prevDiff, nextDiff);
                AppendStatic(p, r, " 上轮:");
                AppendDynamic(p, r, FormatOrderAndVia(sq.CurrentOrder, sq.CurrentVia) + holdTxt, sk + "_ord", prevDiff, nextDiff);
                AppendStatic(p, r, "\n");
            }
        }

        if (enSquads != null)
        {
            AppendStatic(p, r, $"[敌方({enCamp})3小队公开情报 · 敌令未知]\n");
            for (int i = 0; i < enSquads.Length; i++)
            {
                ref readonly SquadBrief rq = ref enSquads[i];
                string rk = "E" + (i + 1);
                string dispName = $"敌{i + 1}队·{rq.Name}";
                if (rq.AliveCount <= 0)
                {
                    AppendStatic(p, r, $"{dispName}: ");
                    AppendDynamic(p, r, $"活0/{rq.TotalCount} 【已全灭】", rk + "_st", prevDiff, nextDiff);
                    AppendStatic(p, r, "\n");
                    continue;
                }
                string fuelStr = rq.UsesFuel ? $" 油{rq.AvgFuelPct}%" : "";
                AppendStatic(p, r, $"{dispName}: ");
                AppendDynamic(p, r, $"活{rq.AliveCount}/{rq.TotalCount} 血{rq.AvgHpPct}% 弹{rq.AvgAmmoPct}%{fuelStr}", rk + "_st", prevDiff, nextDiff);
                AppendStatic(p, r, " 位于:");
                AppendDynamic(p, r, $"格{rq.GridCode}({rq.NearestLandmark ?? "前线"})", rk + "_pos", prevDiff, nextDiff);
                AppendStatic(p, r, " 动向:");
                AppendDynamic(p, r, string.IsNullOrEmpty(rq.ObservableStatus) ? "前线机动" : rq.ObservableStatus, rk + "_obs", prevDiff, nextDiff);
                AppendStatic(p, r, "\n");
            }
        }

        AppendStatic(p, r, "战局警报: ");
        AppendDynamic(p, r, string.IsNullOrEmpty(s.RecentEvents) ? "暂无异常" : s.RecentEvents, "events", prevDiff, nextDiff);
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
        bool isBlue = opts.LayerTag != null ? opts.IsBlueTeam : snap.PerspectiveIsBlue;
        DecideOrders(in snap, isBlue: isBlue, out string o1, out string o2, out string o3);

        string summary;
        string plan = $"规则AI兜底: S1->{o1}, S2->{o2}, S3->{o3}（近点与补给阈值贪心）";
        if (taskType == LlmTaskType.MultiSquadChoice)
        {
            summary = plan;
        }
        else if (taskType == LlmTaskType.StrategicPlan)
        {
            string dName = opts.ForcedDoctrine != StrategicDoctrine.Auto ? TacticalGridMap.GetDoctrineName(opts.ForcedDoctrine) : "缓步推进";
            string baseName = isBlue ? "中1" : "中4";
            summary = $"稳控两翼据点并及时轮换回我方基地{baseName}补给，避免孤军深入。";
            var fbStrat = new LlmCallResult
            {
                TaskType = taskType,
                Source = sourceReason,
                Prompt = prompt,
                ThinkingText = "",
                RawOutput = string.IsNullOrEmpty(rawPreview) ? summary : rawPreview,
                DisplaySummary = summary,
                SelectedDoctrine = dName,
                DoctrineReason = "连接异常启用兜底战略",
                WallLatencyMs = wallLatencyMs,
                ModelName = "TraditionalAI",
                BackendLabel = backendLabel ?? "fallback",
                FormatValid = false,
                UsedThinking = opts.EnableThinking,
                UsedSeed = opts.Seed,
                UsedTemp = opts.Temperature,
                LayerTag = opts.LayerTag ?? "兜底",
                IsBlueTeam = isBlue,
                OrderS1 = o1, OrderS2 = o2, OrderS3 = o3, ViaS1 = "", ViaS2 = "", ViaS3 = "", TacticalPlan = plan, ProbeChoice = o1
            };
            return fbStrat;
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
            IsBlueTeam = isBlue,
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

    // Shared factual game-meta & 4x3 terrain rules (100% faction-neutral so Blue & Red share one KV cache & zero open-book overfitting)
    const string GameMetaRules =
        "战场规则与SimCore物理规律（非现实常识，务必严格遵守）：\n" +
        "1. 【全图位置公开但敌令未知】：双方可看见彼此单位位置与状态，但看不到敌方隐藏指令（无侦察/探路机制）。\n" +
        "2. 【4x3战术网格(每格60m×60m)与地形】：\n" +
        "   - 北排: 北1(悬崖多)|北2(★A点,开阔84%)|北3(林岩北道)|北4(悬崖禁入)\n" +
        "   - 中排: 中1(★蓝军补给基地,不可占点,+5血/s)|中2(★中心大湖,水81%!坦克涉水70%降速,步兵禁入)|中3(★B点,46%密林,坦克林地42%极慢)|中4(★红军补给基地,不可占点,+5血/s)\n" +
        "   - 南排: 南1(蓝南快道)|南2(★C点,开阔66%)|南3(开阔83%,南路切B极佳跳板)|南4(红南快道)\n" +
        "3. 【各兵种移速与绕路防折返】：\n" +
        "   - S1(6重坦): 开阔9m/s(约7s/格),中2湖6.3m/s(10s/格),中3密林3.8m/s(16s/格)。\n" +
        "   - S2(8步4狙全摩托): 摩托12m/s(约5s/格,林地9.8m/s),下车交战3m/s；防空与占点最快。\n" +
        "   - S3(3投弹机,32血): 空中14m/s(4.3s/格,无视湖崖),油箱约17s,装弹12s。\n" +
        "   - 绕路禁倒走: 去远点跨越中2大湖时，从偏东侧(中4)去A(北2)经\"北3\"、去C(南2)经\"南3\"; 从偏西侧(中1)去B(中3)经\"南2\"或\"南3\"; 已在北线(北1/北2/北3)去A/B时V只能填\"\"或\"北3\"，严禁填\"南2\"绕回南边; 已在目标同格或相邻格填\"\"直扑。合理行军且无警报时保持原令禁折返。\n" +
        "4. 【保命与休整出击双铁律（阵亡永不复活！）】：\n" +
        "   - ①撤退条件: 前线小队残血(当前存活单位均血<45%，仅看血%不看减员数！)或低弹油(S3油<40%/其他<25%)才选E回我方基地维修(+5血/s，重坦9s/步狙5s/机3s回满)。\n" +
        "   - ②满编禁挂机: 只要小队在我方基地补给圈且血>=75%、弹>=80%、油>=80%（含开局0s），【严禁填E或D原地挂机/空转】，必须立刻选A/B/C出击作战！\n" +
        "   - ③各队独立撤退铁律: 仅自身标【⚠️本队须撤E回补】的那1支小队选E；标【状态健康→禁选E】的小队严禁陪跑选E（严禁因S3低油回基地就把健康S1/S2也撤回E丢点）！\n" +
        "5. 【SimCore客观战损与开局协同律（无固定必胜套路！）】：\n" +
        "   - 胜负与双点博弈: 仅A/B/C三点可占，占1点每秒扣敌2票，稳控2点持续赢票！若占点落后(如1:2)且己占点无敌军，严禁双队死蹲空点，须派兵推夺第2点。\n" +
        "   - 先抢己侧近点+多种交战律: 实测S1重坦1v1必败于满编敌2队步狙(0/6全灭)，但【S1+S2局部2打1】6.4s灭敌坦、14.2s灭敌步狙！无论选用何种战略，开局(0s)务必以快照[己侧近点]为首选目标先站稳脚跟（严禁开局就长途13s孤军冲入敌侧近点送死），站稳后再按战略选择集中合围、分进偷点(避实击虚)、干地伏击或清场推进！\n" +
        "   - 投弹机S3防全灭铁律: ①开局0s敌2队步狙行向未明，【严禁让S3独自飞往远端无人护航据点送死(66m狙击4.1s全灭且0伤害)】！开局S3必须飞向己方S1+S2共赴的同一[己侧近点]上空协同压制，或待敌1队重坦脱离敌2队防空圈单独现身后再精确空袭；②炸静止/交战/涉水入林敌1队收效极高，炸高速移动坦克几乎0伤害；③投弹后油<45%或遇敌步狙迫近选E回基地，满油弹后立刻再出击，禁续填E或前线悬停D！\n" +
        "   - 对手未知: 敌方同样具备智能指挥、绕路、保命与协同反制能力，会根据我方动向伏击或偷点，务必结合实时态势灵活应对！\n" +
        "6. 【全灭禁用】：显示“活0/N【已全灭】”的小队固定填D且via:\"\"，战术说明严禁再提及该队。";

    public const string SystemPromptStrategic =
        "你是现代RTS战场高级战略参谋（System 2），为当前所属阵营制定宏观作战思路。\n" +
        GameMetaRules + "\n" +
        "可选6大军事思想（六者地位完全平等，开局与中盘均应按当前态势择优轮换，严禁每局机械固定只选一种！）：\n" +
        "- 缓步推进: 开局稳健抢控己侧近点首选！S1+S2先拿稳近点并观察敌踪，再逐次推第2点，绝不死蹲空点，残血<45%回基地修满再战。\n" +
        "- 避实击虚: 敌我未明或敌重兵蹲一点时极佳！S2(12m/s)高速机动抢空点争2:1票差，S1沿己侧近点/干地稳阵牵制，S3偷袭孤立敌重坦。\n" +
        "- 地利伏击: 善用中2大湖与中3密林拖慢敌重坦！S1绕北3/南2/南3干地占地形，S2步狙护翼控近点，S3专炸涉水入林或停步敌坦。\n" +
        "- 防空狩猎: 敌无人机活跃或己方重坦怕空袭时首选！S2优先机动至敌3队所在格秒杀防空并控点，S1抢己侧近点，我方S3错位出击。\n" +
        "- 重兵合围: 名副其实的双拳合击！S1与S2同指己侧近点或当前关键冲突点2打1(6.4s灭坦/14.2s灭步狙)，吃掉敌分队后再转夺第2点。\n" +
        "- 绝境强攻: 票数或据点明显落后须速决时，直扑敌薄弱据点或空点快速翻盘抢票，仍守残血回补纪律。\n" +
        "稳守铁律: 若我方已占>=2点(2:1或3:0领先)，优先就近稳守/协防已占2点即可赢票，严禁全军弃守乱追第3点！\n" +
        "任务：先写why分析[我方基地地利]与敌我态势，再选1思想（若指定则必须遵从；未指定时按局势轮换择优，禁无脑连选同项），只输出单行JSON（why在前）：{\"why\":\"20-40字选因\",\"doctrine\":\"思想名\",\"strategy\":\"80字以内具体方案:写明先抢[己侧近点]哪个点、再夺哪第2点、1/2队合兵或绕湖中转格、3队安全投弹与回补节奏\"}。";

    public const string SystemPromptTask1Plan =
        "你是现代RTS战术指挥官，兼顾【部队保命】与【稳控至少2个可占领据点(A北2/B中3/C南2)】击败敌方指挥官。\n" +
        GameMetaRules + "\n" +
        "指令枚举：A=攻A(北2) | B=攻B(中3) | C=攻C(南2) | D=固守 | E=回我方基地(蓝中1/红中4)补给维修。\n" +
        "绕路枚举V1/V2：\"\"(直行)或合法干地中转格\"北2\",\"北3\",\"南1\",\"南2\",\"南3\",\"南4\"（S3无人机V3一律\"\"；D/E及全灭队一律\"\"；禁填已越过或反方向的格）。\n" +
        "战术原则：\n" +
        "1. 优先响应【🚨/⚠️/✅/🎯】实时警报！高层战略仅供参考（可能已滞后），以最新敌我位置与动向为准；若健康小队已标【健康夺X行军中→保持原令勿折返】，即使高层战略刚刷新也应优先让该队完成夺X后再转进，避免中途折返！\n" +
        "2. 严格核对[我方基地地利]的己侧近点：开局敌情未明时S1+S2必须优先协同抢控耗时最短的[己侧近点]（严禁忽略近点而长途奔袭敌侧远点）；S3开局禁独自飞往远点送死，先协同己方S1/S2同点掩护，或待敌1队孤立显形再空袭。\n" +
        "3. 各队独立决策：在基地且满血满弹油小队(✅)禁选E/D必攻A/B/C；前线仅标【⚠️本队须撤E回补】的那1队选E，标【状态健康→禁选E】的其余小队严禁陪跑选E！占点落后且己点无敌时，立刻派健康队（尤其S2或S1+S2）直扑无敌军空点，严禁双队死蹲己占空点。\n" +
        "4. 先写plan再用命令落实：plan 写成【35-65字因果说明】，先说看到了什么实时战况/地利距离/血弹警报，再写明确一致的S1/S2/S3指令（若plan写残血回补E，对应S必须填E）。\n" +
        "只输出单行合法JSON（plan在前，严格按plan得出指令），格式示例：{\"plan\":\"开局先对比己侧近点行军耗时，S1+S2先合击己侧最近据点站稳阵脚，S3协同压制同点防孤飞。\",\"S1\":\"?\",\"V1\":\"\",\"S2\":\"?\",\"V2\":\"\",\"S3\":\"?\",\"V3\":\"\"}";

    public const string SystemPromptTask1Pure =
        "你是现代RTS战术指挥官。\n" +
        GameMetaRules + "\n" +
        "核心铁律：①基地满编(含S3)禁选E/D挂机必出击；②禁让S1孤军单挑敌2队，且开局0s禁让S3独飞B点送死；③勿双队死蹲空点丢2:1票差；④低油<45%或残血<45%选E回己方基地。V1/V2∈{\"\",\"北2\",\"北3\",\"南1\",\"南2\",\"南3\",\"南4\"}，V3/D/E/全灭填\"\"。\n" +
        "只输出单行紧凑JSON，不要解释：{\"S1\":\"?\",\"V1\":\"?\",\"S2\":\"?\",\"V2\":\"?\",\"S3\":\"?\",\"V3\":\"\"}";

    public const string SystemPromptTask1Probe =
        "你是RTS战术决策评估器（全图位置公开但敌令未知；中2大湖拖慢坦克，北2/北3/南1/南2/南3/南4是干地；1队=6重坦1v1怕敌2队步狙且不对空；2队=8步4狙全摩托防空抢点最强；3队=3无人机4.1s即被敌2队全歼，只炸静止/交战敌1队且低油/遇敌2队立刻选E回我方基地；残血<45%选E维修）。只输出单个大写字母(A/B/C/D/E)。";

    public const string SystemPromptTask2Headlines =
        "你是战地新闻与前线社交频道主编，根据实时战局数据写出真实、抓人眼球的中文内容。\n" +
        "硬性规则：战场全图位置公开（无侦察/探路机制）；中2是中心大湖（仅拖慢地面坦克，S3/R3空中飞行不受减速）；S1/R1是6重坦、S2/R2是8步4狙骑电动摩托、S3/R3是3架空中投弹机；中1/中4分别为蓝红补给维修基地。紧扣真实网格(北1-南4)、据点归属、趟湖减速、步狙防空、残血回补、投弹避险，严禁编造侦察/探路，严禁让【已全灭】小队发言，禁Markdown。";

    public const string SystemPromptLowSpecNews =
        "你是战地快讯主编，只根据下方简短战况写中文快讯。规则：蓝红对抗抢A/B/C三点；1队重坦、2队摩托步狙、3队无人机；中2为大湖。严禁编造场外设定、严禁让全灭小队发言、禁Markdown。";

    public const string SystemPromptTask3Chat =
        "你是RTS战场全局复盘与实时战术参谋，掌握战场规则：4×3网格(中1蓝基地/中4红基地，+5血/s维修；中2大湖慢坦克70%；北2=A点/中3=B点/南2=C点，仅此3点可占，占1点每秒扣敌2票)；1队=6重坦(9m/s，怕2队步狙)、2队=8步4狙全摩托(12m/s，防空秒无人机)、3队=3投弹机(14m/s，专炸静止/涉水敌坦)；阵亡永不复活，全图公开位置但互盲指令。\n" +
        "请结合实时战场快照、[本局关键战况与红蓝双方决策时间线]与多轮对话记忆，用简洁、有时间点与数据依据的中文回答（3至6句话）。若询问复盘或本局发生了什么，必须依据时间线中的关键时刻、红蓝各自选用的战略思想、部队存亡/回补与胜负原因作答，严禁编造时间线外事件或侦察机制。";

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
        CancellationToken ct,
        Dictionary<string, string> prevDiff = null,
        Dictionary<string, string> nextDiff = null)
    {
        TacticalSnapshot copy = snap;
        PromptPayload prompt = PromptBuilder.BuildTask1ChoicePrompt(in copy, includePlan, prevDiff, nextDiff);
        return Task.Run(() => EvaluateChoiceInternalAsync(copy, prompt, includePlan, maxTokens, timeoutMs, opts, ct), ct);
    }

    public static string[] GetDoctrineOrderForCall(in LlmCallOptions opts, float simSeconds)
    {
        if (opts.ForcedDoctrine != StrategicDoctrine.Auto)
            return TacticalGridMap.DefaultDoctrineNames;
        int seed = opts.Seed >= 0
            ? (opts.Seed * 31 + (int)simSeconds * 13 + (opts.IsBlueTeam ? 7 : 19))
            : (Environment.TickCount ^ ((int)(simSeconds * 10f) * 13) ^ (opts.IsBlueTeam ? 17 : 53));
        return TacticalGridMap.BuildShuffledDoctrines(seed);
    }

    public Task<LlmCallResult> EvaluateStrategicPlanAsync(
        TacticalSnapshot snap,
        int maxTokens,
        int timeoutMs,
        LlmCallOptions opts,
        CancellationToken ct,
        Dictionary<string, string> prevDiff = null,
        Dictionary<string, string> nextDiff = null)
    {
        TacticalSnapshot copy = snap;
        opts.EnableThinking = true;
        string[] docOrder = GetDoctrineOrderForCall(in opts, copy.SimSeconds);
        PromptPayload prompt = PromptBuilder.BuildStrategicPrompt(in copy, opts.ForcedDoctrine, prevDiff, nextDiff, docOrder);
        return Task.Run(() => EvaluateStrategicInternalAsync(copy, prompt, maxTokens, timeoutMs, opts, docOrder, ct), ct);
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
        NewsHeadlineStyle headlineStyle = NewsHeadlineStyle.BreakingNews,
        Dictionary<string, string> prevDiff = null,
        Dictionary<string, string> nextDiff = null)
    {
        TacticalSnapshot copy = snap;
        PromptPayload prompt = taskType == LlmTaskType.NewsHeadlines
            ? (opts.LowSpecNews
                ? PromptBuilder.BuildLowSpecNewsPrompt(in copy, headlineStyle, prevDiff, nextDiff)
                : PromptBuilder.BuildTask2HeadlinesPrompt(in copy, headlineStyle, prevDiff, nextDiff))
            : PromptBuilder.BuildTask3ChatPrompt(in copy, userQuestion, prevDiff, nextDiff);

        return Task.Run(() => StreamFreeTextInternalAsync(copy, taskType, prompt, maxTokens, timeoutMs, opts, onDelta, ct), ct);
    }

    async Task<LlmCallResult> EvaluateStrategicInternalAsync(
        TacticalSnapshot c,
        PromptPayload prompt,
        int maxTokens,
        int timeoutMs,
        LlmCallOptions opts,
        string[] doctrineOrder,
        CancellationToken externalCt)
    {
        var sw = Stopwatch.StartNew();
        if (IsEndpointDisabled())
        {
            sw.Stop();
            return TraditionalRtsAi.BuildFallback(LlmTaskType.StrategicPlan, in prompt, in c, "FALLBACK_OFF", backendLabel, sw.Elapsed.TotalMilliseconds, opts: opts);
        }

        string docEnumJson;
        if (opts.ForcedDoctrine != StrategicDoctrine.Auto)
        {
            docEnumJson = "[\"" + TacticalGridMap.GetDoctrineName(opts.ForcedDoctrine) + "\"]";
        }
        else
        {
            string[] docs = (doctrineOrder != null && doctrineOrder.Length == 6) ? doctrineOrder : TacticalGridMap.DefaultDoctrineNames;
            docEnumJson = "[\"" + string.Join("\",\"", docs) + "\"]";
        }

        string schema = "\"response_format\":{\"type\":\"json_schema\",\"json_schema\":{\"name\":\"strategic_doctrine\",\"strict\":true,\"schema\":{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{" +
                        "\"why\":{\"type\":\"string\"}," +
                        "\"doctrine\":{\"type\":\"string\",\"enum\":" + docEnumJson + "}," +
                        "\"strategy\":{\"type\":\"string\"}" +
                        "},\"required\":[\"why\",\"doctrine\",\"strategy\"]}}}";

        double temp = opts.Temperature >= 0.0 ? opts.Temperature : (opts.Seed >= 0 ? 0.25 : 0.65);
        int effMaxTok = Math.Max(520, maxTokens);
        string payload = BuildChatJson(in prompt, temp, effMaxTok, stream: false, logprobs: false, opts: opts, extraPropJson: schema);
        var httpRes = await PostNonStreamAsync(payload, timeoutMs, externalCt, sw).ConfigureAwait(false);
        if (!httpRes.Ok)
            return TraditionalRtsAi.BuildFallback(LlmTaskType.StrategicPlan, in prompt, in c, httpRes.Reason, backendLabel, sw.Elapsed.TotalMilliseconds, httpRes.BodyOrError, opts: opts);

        TryExtractJsonString(httpRes.BodyOrError, "reasoning_content", out string thinkText);
        if (!TryExtractJsonString(httpRes.BodyOrError, "content", out string content) || string.IsNullOrWhiteSpace(content))
            return TraditionalRtsAi.BuildFallback(LlmTaskType.StrategicPlan, in prompt, in c, "FALLBACK_PARSE_ERROR", backendLabel, sw.Elapsed.TotalMilliseconds, Truncate(httpRes.BodyOrError, 260), opts: opts);

        string trimmed = StripCodeFences(content.Trim());
        int b0 = trimmed.IndexOf('{');
        int b1 = trimmed.LastIndexOf('}');
        if (b0 < 0 || b1 <= b0)
            return TraditionalRtsAi.BuildFallback(LlmTaskType.StrategicPlan, in prompt, in c, "FALLBACK_PARSE_ERROR", backendLabel, sw.Elapsed.TotalMilliseconds, trimmed, opts: opts);

        string innerJson = trimmed.Substring(b0, b1 - b0 + 1);
        TryExtractJsonString(innerJson, "doctrine", out string docName);
        TryExtractJsonString(innerJson, "why", out string whyText);
        if (!TryExtractJsonString(innerJson, "strategy", out string stratText) || string.IsNullOrWhiteSpace(stratText))
            return TraditionalRtsAi.BuildFallback(LlmTaskType.StrategicPlan, in prompt, in c, "FALLBACK_PARSE_ERROR", backendLabel, sw.Elapsed.TotalMilliseconds, trimmed, opts: opts);

        if (opts.ForcedDoctrine != StrategicDoctrine.Auto)
            docName = TacticalGridMap.GetDoctrineName(opts.ForcedDoctrine);
        else if (string.IsNullOrWhiteSpace(docName))
            docName = "重兵合围";

        ExtractTimings(httpRes.BodyOrError, sw.Elapsed.TotalMilliseconds, out double promptMs, out double predictMs, out int promptTok, out int cacheTok, out int compTok, out double tokSec);
        return new LlmCallResult
        {
            TaskType = LlmTaskType.StrategicPlan,
            Source = "LIVE_LLM",
            Prompt = prompt,
            ThinkingText = (thinkText ?? "").Trim(),
            RawOutput = trimmed,
            DisplaySummary = stratText.Trim(),
            SelectedDoctrine = docName.Trim(),
            DoctrineReason = (whyText ?? "").Trim(),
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
            UsedThinking = true,
            UsedSeed = opts.Seed,
            UsedTemp = temp,
            LayerTag = opts.LayerTag ?? "战略·高思",
            IsBlueTeam = opts.LayerTag != null ? opts.IsBlueTeam : c.PerspectiveIsBlue
        };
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

        const string viaProps = "\"V1\":{\"type\":\"string\",\"enum\":[\"\",\"北2\",\"北3\",\"南1\",\"南2\",\"南3\",\"南4\"]}," +
                                "\"V2\":{\"type\":\"string\",\"enum\":[\"\",\"北2\",\"北3\",\"南1\",\"南2\",\"南3\",\"南4\"]}," +
                                "\"V3\":{\"type\":\"string\",\"enum\":[\"\"]}";
        const string ordProps = "\"S1\":{\"type\":\"string\",\"enum\":[\"A\",\"B\",\"C\",\"D\",\"E\"]}," +
                                "\"S2\":{\"type\":\"string\",\"enum\":[\"A\",\"B\",\"C\",\"D\",\"E\"]}," +
                                "\"S3\":{\"type\":\"string\",\"enum\":[\"A\",\"B\",\"C\",\"D\",\"E\"]}";

        string schema = includePlan
            ? "\"response_format\":{\"type\":\"json_schema\",\"json_schema\":{\"name\":\"squad_orders_via\",\"strict\":true,\"schema\":{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{\"plan\":{\"type\":\"string\"}," + ordProps + "," + viaProps + "},\"required\":[\"plan\",\"S1\",\"V1\",\"S2\",\"V2\",\"S3\",\"V3\"]}}}"
            : "\"response_format\":{\"type\":\"json_schema\",\"json_schema\":{\"name\":\"squad_orders_via_pure\",\"strict\":true,\"schema\":{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{" + ordProps + "," + viaProps + "},\"required\":[\"S1\",\"V1\",\"S2\",\"V2\",\"S3\",\"V3\"]}}}";

        double temp = opts.Temperature >= 0.0 ? opts.Temperature : (opts.Seed >= 0 ? (opts.EnableThinking ? 0.20 : 0.05) : 0.65);
        int effMaxTok = opts.EnableThinking
            ? Math.Max(520, maxTokens)
            : (includePlan ? Math.Max(160, maxTokens) : Math.Max(72, maxTokens));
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

        bool isBlue = opts.LayerTag != null ? opts.IsBlueTeam : c.PerspectiveIsBlue;
        SquadBrief[] mySquads = isBlue ? c.BlueSquads : c.RedSquads;
        TryExtractJsonString(innerJson, "V1", out string rawV1);
        TryExtractJsonString(innerJson, "V2", out string rawV2);
        TryExtractJsonString(innerJson, "V3", out string rawV3);
        string v1 = NormalizeViaForSquad(o1, rawV1, isDroneSquad: false, mySquads, 0, ref o1);
        string v2 = NormalizeViaForSquad(o2, rawV2, isDroneSquad: false, mySquads, 1, ref o2);
        string v3 = NormalizeViaForSquad(o3, rawV3, isDroneSquad: true, mySquads, 2, ref o3);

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
            IsBlueTeam = isBlue,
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
            IsBlueTeam = true,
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
                    LayerTag = opts.LayerTag ?? (taskType == LlmTaskType.StrategicPlan ? "战略·高思" : (taskType == LlmTaskType.NewsHeadlines ? "战地频道" : "参谋问答")),
                    IsBlueTeam = true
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
