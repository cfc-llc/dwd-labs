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
    FreeChat = 2
}

public enum NewsHeadlineStyle
{
    BreakingNews = 0,
    Tabloid = 1,
    FlashWire = 2
}

public struct OutpostBrief
{
    public char Label;        // 'A' | 'B' | 'C'
    public string Direction;  // 北 | 中 | 南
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
    public string Name;        // 装甲主力 / 机动步兵 / 远火侦察
    public string Composition; // 坦克 / 步兵+摩托 / 狙击+无人机
    public int AliveCount;
    public int TotalCount;
    public int AvgHpPct;
    public int AvgAmmoPct;
    public int AvgFuelPct;
    public bool UsesFuel;
    public int ZeroAmmoCount;
    public string NearestLandmark;
    public float DistToA;
    public float DistToB;
    public float DistToC;
    public float DistToBase;
    public string CurrentOrder; // A | B | C | D | E | IDLE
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

    // Task 1
    public string OrderS1;
    public string OrderS2;
    public string OrderS3;
    public string TacticalPlan;

    // Task 1 single-squad 1-token probe & permutation test
    public bool IsSingleProbe;
    public string ProbeSquad;
    public string ProbeChoice;
    public List<TokenProbEntry> TopProbs;
    public PermutationTestResult PermutationResult;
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

    public static PromptPayload BuildTask1ChoicePrompt(in TacticalSnapshot snap, bool includePlan)
    {
        var up = new StringBuilder(1400);
        var ur = new StringBuilder(2200);
        AppendSnapshotBody(in snap, up, ur);
        AppendStatic(up, ur, "\n指令枚举: A=进攻A点(北) B=进攻B点(中) C=进攻C点(南) D=原地固守 E=撤回蓝方基地补给维修");
        if (includePlan)
        {
            AppendStatic(up, ur, "\n请下达S1/S2/S3指令并附30字以内战术意图，仅输出单行紧凑JSON: {\"S1\":\"?\",\"S2\":\"?\",\"S3\":\"?\",\"plan\":\"...\"}");
        }
        else
        {
            AppendStatic(up, ur, "\n请下达S1/S2/S3指令，严禁任何额外文字，只输出单行JSON: {\"S1\":\"?\",\"S2\":\"?\",\"S3\":\"?\"}");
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
        var up = new StringBuilder(1300);
        var ur = new StringBuilder(2100);
        AppendSnapshotBody(in snap, up, ur);
        SquadBrief sq = (snap.BlueSquads != null && squadIdx >= 0 && squadIdx < snap.BlueSquads.Length)
            ? snap.BlueSquads[squadIdx]
            : default;

        AppendStatic(up, ur, "\n单队紧急决策目标: ");
        AppendDynamic(up, ur, $"{sq.Code}({sq.Name})");
        AppendStatic(up, ur, "\n可选动作字母映射:\n");
        if (!permuted)
        {
            AppendStatic(up, ur, "A = 进攻/争夺 A点(北)\nB = 进攻/争夺 B点(中)\nC = 进攻/争夺 C点(南)\nD = 原地固守警戒\nE = 撤回蓝方基地补给维修\n");
        }
        else
        {
            // Remap letters cleanly to probe option-letter / position bias
            AppendStatic(up, ur, "A = 进攻/争夺 C点(南)\nB = 撤回蓝方基地补给维修\nC = 进攻/争夺 A点(北)\nD = 进攻/争夺 B点(中)\nE = 原地固守警戒\n");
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
        var up = new StringBuilder(1400);
        var ur = new StringBuilder(2200);
        AppendSnapshotBody(in snap, up, ur);
        if (style == NewsHeadlineStyle.Tabloid)
        {
            AppendStatic(up, ur, "\n生成要求: 风格=");
            AppendDynamic(up, ur, "毒舌爆款小报");
            AppendStatic(up, ur, "，请直接输出3条带吐槽、反讽或悬念的标题党战地头条（编号1. 2. 3.，每条14-28字，直戳某方失误或高光）。");
        }
        else if (style == NewsHeadlineStyle.FlashWire)
        {
            AppendStatic(up, ur, "\n生成要求: 风格=");
            AppendDynamic(up, ur, "单条极简快讯");
            AppendStatic(up, ur, "，只输出1条22字以内的突发新闻头条（如【快讯】...），严禁输出第二行。");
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
        var up = new StringBuilder(1400);
        var ur = new StringBuilder(2200);
        AppendSnapshotBody(in snap, up, ur);
        AppendStatic(up, ur, "\n测试者提问: ");
        AppendDynamic(up, ur, string.IsNullOrWhiteSpace(userQuestion) ? "当前哪边占优？三支小队下一步怎么配合作战？" : userQuestion.Trim());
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
        AppendStatic(p, r, "\n后勤库存 蓝基地(弹");
        AppendDynamic(p, r, s.BlueDepotAmmo.ToString(CultureInfo.InvariantCulture));
        AppendStatic(p, r, "/油");
        AppendDynamic(p, r, $"{s.BlueDepotFuelL}L");
        AppendStatic(p, r, ") 红基地(弹");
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
                AppendStatic(p, r, $"{op.Label}({op.Direction}): ");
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
                string fuelStr = sq.UsesFuel ? $" 油{sq.AvgFuelPct}%" : "";
                string depotTag = sq.InDepot ? "[补给圈内]" : "";
                AppendStatic(p, r, $"{sq.Code} {sq.Name}({sq.Composition}): ");
                AppendDynamic(p, r, $"活{sq.AliveCount}/{sq.TotalCount} 血{sq.AvgHpPct}% 弹{sq.AvgAmmoPct}%{fuelStr}(空弹{sq.ZeroAmmoCount})");
                AppendStatic(p, r, " 位置:");
                AppendDynamic(p, r, $"{sq.NearestLandmark}{depotTag}");
                AppendStatic(p, r, " 距A/B/C/基:");
                AppendDynamic(p, r, $"{sq.DistToA:0}/{sq.DistToB:0}/{sq.DistToC:0}/{sq.DistToBase:0}m");
                AppendStatic(p, r, " 上轮令:");
                AppendDynamic(p, r, FormatOrderTag(sq.CurrentOrder));
                AppendStatic(p, r, "\n");
            }
        }

        if (s.RedSquads != null)
        {
            AppendStatic(p, r, "[敌方(红军)3小队情报]\n");
            for (int i = 0; i < s.RedSquads.Length; i++)
            {
                ref readonly SquadBrief rq = ref s.RedSquads[i];
                string fuelStr = rq.UsesFuel ? $" 油{rq.AvgFuelPct}%" : "";
                AppendStatic(p, r, $"{rq.Code} {rq.Name}: ");
                AppendDynamic(p, r, $"活{rq.AliveCount}/{rq.TotalCount} 血{rq.AvgHpPct}% 弹{rq.AvgAmmoPct}%{fuelStr}");
                AppendStatic(p, r, " 位置:");
                AppendDynamic(p, r, rq.NearestLandmark ?? "前线");
                AppendStatic(p, r, " 现令:");
                AppendDynamic(p, r, FormatOrderTag(rq.CurrentOrder));
                AppendStatic(p, r, "\n");
            }
        }

        AppendStatic(p, r, "战局警报: ");
        AppendDynamic(p, r, string.IsNullOrEmpty(s.RecentEvents) ? "暂无异常" : s.RecentEvents);
    }

    static string FormatOrderTag(string code)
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

            bool inRecovery = sq.InDepot && (sq.AvgAmmoPct < 80 || (sq.UsesFuel && sq.AvgFuelPct < 80) || sq.AvgHpPct < 70);
            bool needsResupply = sq.AvgAmmoPct < 25
                              || (sq.UsesFuel && sq.AvgFuelPct < 22)
                              || sq.AvgHpPct < 35
                              || sq.ZeroAmmoCount >= Math.Max(1, sq.AliveCount / 2);
            if (inRecovery || needsResupply)
            {
                results[i] = "E";
                continue;
            }

            // Greedy score over A/B/C with distance & spread penalty so it doesn't clump trivially
            int bestOp = i == 0 ? 1 : (i == 1 ? 0 : 2);
            float bestScore = float.MinValue;
            float[] dists = { sq.DistToA, sq.DistToB, sq.DistToC };
            for (int opIdx = 0; opIdx < 3; opIdx++)
            {
                ref readonly OutpostBrief op = ref s.Outposts[opIdx];
                float score = 0f;
                if (op.Owner != ownOwner) score += 60f;
                if (op.Contested) score += 25f;
                score -= dists[opIdx] * 0.25f;
                score -= assignedOutpostCount[opIdx] * 45f;
                // Mild heuristic awareness: sniper/drone prefers supporting B/C over solo charge into red tank blob
                int enemyTanks = isBlue ? op.RedTanks : op.BlueTanks;
                if (i == 2 && enemyTanks >= 4 && assignedOutpostCount[opIdx] == 0)
                    score -= 30f;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestOp = opIdx;
                }
            }

            assignedOutpostCount[bestOp]++;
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
        int probeSquadIdx = 0)
    {
        DecideOrders(in snap, isBlue: true, out string o1, out string o2, out string o3);

        string summary;
        string plan = $"规则AI: S1->{o1}, S2->{o2}, S3->{o3}（按补给线与近点贪心分配）";
        if (taskType == LlmTaskType.MultiSquadChoice)
        {
            summary = plan;
        }
        else if (taskType == LlmTaskType.NewsHeadlines)
        {
            int lead = snap.BlueTickets - snap.RedTickets;
            string leadStr = lead >= 0 ? $"蓝方领先{lead}票" : $"红方领先{-lead}票";
            summary = $"【兜底头条】激战{snap.SimSeconds:0.0}秒！{leadStr}（占点 蓝{snap.BlueOwned}:红{snap.RedOwned}），蓝军摩托步兵与红军装甲正在白热化抢点！";
        }
        else
        {
            summary = $"【兜底回答】当前票数 蓝{snap.BlueTickets}:红{snap.RedTickets}，占点 蓝{snap.BlueOwned}:红{snap.RedOwned}。" +
                      $"按固定规则建议：S1{DescribeOrder(o1)}、S2{DescribeOrder(o2)}、S3{DescribeOrder(o3)}。";
        }

        string[] probeChoices = { o1, o2, o3 };
        string pChoice = (probeSquadIdx >= 0 && probeSquadIdx < 3) ? probeChoices[probeSquadIdx] : o1;

        return new LlmCallResult
        {
            TaskType = taskType,
            Source = sourceReason,
            Prompt = prompt,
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
            OrderS1 = o1,
            OrderS2 = o2,
            OrderS3 = o3,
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

    // Constant system prompts so llama-server --cache-prompt reuses KV prefix on repeated calls.
    public const string SystemPromptTask1Plan =
        "你是现代RTS战场的蓝方战术指挥官，目标是击败采用传统贪心脚本的红军并赢得据点票数优势。\n" +
        "战场规则：\n" +
        "1. 战场全图透明、无战争迷雾，红蓝双方随时可见全图所有单位位置（不存在“侦察/探路”机制）。\n" +
        "2. 有A(北)、B(中)、C(南)三个据点，占点多的一方持续扣减敌方票数，先扣光或全歼获胜。\n" +
        "3. 双方各有公平的基地补给圈(36m内每秒回弹药、补油料并缓慢修复少量血量)。坦克、狙击手与投弹无人机都会耗尽弹药并哑火，坦克和投弹无人机缺油会大幅减速。\n" +
        "4. 我方三支小队分工明确：\n" +
        "   - S1 装甲主力(6坦克)：重甲正面对抗主力，机动偏慢；\n" +
        "   - S2 摩托步兵(8人全员骑摩托)：全队高机动突击抢空点绕后，正面极怕敌方坦克群碾压；\n" +
        "   - S3 远程打击(4狙击+3投弹无人机)：狙击手超远射程点杀软目标；投弹无人机是空中轰炸攻击单位，可飞越地形障碍向敌群投掷高爆炸弹（每架仅携4枚炸弹、投光即哑火且耗油）；全队血薄怕近身。\n" +
        "5. 五选一指令：A=攻A点(北) | B=攻B点(中) | C=攻C点(南) | D=原地固守 | E=撤回蓝方基地补给维修。\n" +
        "战术原则（你要比传统贪心AI更聪明）：\n" +
        "- 避实击虚：全图视野下当红军主力集中在某点时，用S1牵制或拖住，派S2全员摩托快速绕后偷取红军空虚的据点；\n" +
        "- 脆皮防送：S3(狙击+投弹无人机)绝不单独冲进红军坦克密集区，应配合S1远程集火或轰炸敌方步兵；\n" +
        "- 精准轮换补给：若某队平均弹药<25%、油料<25%、血量<40%或多人空弹，及时令其E撤回补给；已在基地补到>=80%时立刻重新派往前线，不要在基地发呆；\n" +
        "- 避免三队无脑扎堆同一据点。\n" +
        "输出格式硬性要求：严禁输出思考过程、Markdown或换行，只输出单行合法JSON：{\"S1\":\"A\",\"S2\":\"C\",\"S3\":\"B\",\"plan\":\"30字以内中文战术意图\"}";

    public const string SystemPromptTask1Pure =
        "你是现代RTS战场的蓝方战术指挥官。全图透明无战争迷雾，有A(北)/B(中)/C(南)三据点及双方后勤补给基地。\n" +
        "蓝方三队：S1装甲主力(坦克正面抗线)、S2摩托步兵(8人全员摩托抢空点绕后)、S3远程打击(4狙击+3投弹无人机，空投炸弹极易空弹，血薄怕近身)。\n" +
        "每队从 A(攻A) B(攻B) C(攻C) D(固守) E(回基地补给维修) 选1个字母。\n" +
        "原则：避实击虚偷空点、缺弹(<25%)缺油或残血派E补给、满补给(>80%)立刻出击、避免三队无脑扎堆。\n" +
        "只输出单行紧凑JSON，不要解释或换行：{\"S1\":\"?\",\"S2\":\"?\",\"S3\":\"?\"}";

    public const string SystemPromptTask1Probe =
        "你是RTS战术决策评估器（全图透明无战争迷雾；S3是狙击手与投弹攻击无人机）。根据战局快照和指定小队状态，遵循避实击虚、以强打弱、缺弹缺油回基地补给原则，只输出单个大写字母(A/B/C/D/E)。";

    public const string SystemPromptTask2Headlines =
        "你是战地新闻头版主编，根据实时战局数据写出极具张力、一眼抓人的中文新闻标题。已知战场全图透明无战争迷雾，无人机是空中投弹攻击单位。规则：必须紧扣真实据点归属、摩托化步兵奇袭、投弹机空袭、装甲对轰或残血缺油撤回补给等真实战况，严禁编造“侦察/探路”或不存在的单位；禁止长段落、禁止Markdown粗体、禁止解释。";

    public const string SystemPromptTask3Chat =
        "你是RTS战术分析助手，了解当前战场的全部实时数据（全图透明无战争迷雾，A/B/C三据点，红蓝各有S1/R1装甲主力、S2/R2全员摩托步兵、S3/R3远程打击[狙击手+投弹攻击无人机]及后勤补给基地）。\n" +
        "请直接针对测试者的问题，用简洁、有数据依据的中文作答（2至5句话），可直白评价我方或敌方AI的走位得失与胜负关键，严禁编造“侦察”等不存在的机制，禁止输出JSON或套话废话。";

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
        CancellationToken ct)
    {
        TacticalSnapshot copy = snap;
        PromptPayload prompt = PromptBuilder.BuildTask1ChoicePrompt(in copy, includePlan);
        return Task.Run(() => EvaluateChoiceInternalAsync(copy, prompt, includePlan, maxTokens, timeoutMs, ct), ct);
    }

    public Task<LlmCallResult> ProbeSingleSquadAsync(
        TacticalSnapshot snap,
        int squadIdx,
        int timeoutMs,
        CancellationToken ct,
        bool permuted = false)
    {
        TacticalSnapshot copy = snap;
        PromptPayload prompt = PromptBuilder.BuildSingleProbePrompt(in copy, squadIdx, permuted);
        return Task.Run(() => ProbeSingleInternalAsync(copy, prompt, squadIdx, permuted, timeoutMs, ct), ct);
    }

    public Task<PermutationTestResult> RunOptionPermutationTestAsync(
        TacticalSnapshot snap,
        int squadIdx,
        int timeoutMs,
        CancellationToken ct)
    {
        TacticalSnapshot copy = snap;
        return Task.Run(async () =>
        {
            PromptPayload pNorm = PromptBuilder.BuildSingleProbePrompt(in copy, squadIdx, permuted: false);
            PromptPayload pPerm = PromptBuilder.BuildSingleProbePrompt(in copy, squadIdx, permuted: true);
            LlmCallResult rNorm = await ProbeSingleInternalAsync(copy, pNorm, squadIdx, permuted: false, timeoutMs, ct).ConfigureAwait(false);
            LlmCallResult rPerm = await ProbeSingleInternalAsync(copy, pPerm, squadIdx, permuted: true, timeoutMs, ct).ConfigureAwait(false);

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
        Action<string, double> onDelta,
        CancellationToken ct,
        NewsHeadlineStyle headlineStyle = NewsHeadlineStyle.BreakingNews)
    {
        TacticalSnapshot copy = snap;
        PromptPayload prompt = taskType == LlmTaskType.NewsHeadlines
            ? PromptBuilder.BuildTask2HeadlinesPrompt(in copy, headlineStyle)
            : PromptBuilder.BuildTask3ChatPrompt(in copy, userQuestion);

        return Task.Run(() => StreamFreeTextInternalAsync(copy, taskType, prompt, maxTokens, timeoutMs, onDelta, ct), ct);
    }

    async Task<LlmCallResult> EvaluateChoiceInternalAsync(
        TacticalSnapshot c,
        PromptPayload prompt,
        bool includePlan,
        int maxTokens,
        int timeoutMs,
        CancellationToken externalCt)
    {
        var sw = Stopwatch.StartNew();
        if (IsEndpointDisabled())
        {
            sw.Stop();
            return TraditionalRtsAi.BuildFallback(LlmTaskType.MultiSquadChoice, in prompt, in c, "FALLBACK_OFF", backendLabel, sw.Elapsed.TotalMilliseconds);
        }

        string schema = includePlan
            ? "\"response_format\":{\"type\":\"json_schema\",\"json_schema\":{\"name\":\"squad_orders\",\"strict\":true,\"schema\":{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{\"S1\":{\"type\":\"string\",\"enum\":[\"A\",\"B\",\"C\",\"D\",\"E\"]},\"S2\":{\"type\":\"string\",\"enum\":[\"A\",\"B\",\"C\",\"D\",\"E\"]},\"S3\":{\"type\":\"string\",\"enum\":[\"A\",\"B\",\"C\",\"D\",\"E\"]},\"plan\":{\"type\":\"string\"}},\"required\":[\"S1\",\"S2\",\"S3\",\"plan\"]}}}"
            : "\"response_format\":{\"type\":\"json_schema\",\"json_schema\":{\"name\":\"squad_orders_pure\",\"strict\":true,\"schema\":{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{\"S1\":{\"type\":\"string\",\"enum\":[\"A\",\"B\",\"C\",\"D\",\"E\"]},\"S2\":{\"type\":\"string\",\"enum\":[\"A\",\"B\",\"C\",\"D\",\"E\"]},\"S3\":{\"type\":\"string\",\"enum\":[\"A\",\"B\",\"C\",\"D\",\"E\"]}},\"required\":[\"S1\",\"S2\",\"S3\"]}}}";

        string payload = BuildChatJson(in prompt, temperature: 0.20, maxTokens: Math.Max(20, maxTokens), stream: false, logprobs: false, extraPropJson: schema);
        var httpRes = await PostNonStreamAsync(payload, timeoutMs, externalCt, sw).ConfigureAwait(false);
        if (!httpRes.Ok)
            return TraditionalRtsAi.BuildFallback(LlmTaskType.MultiSquadChoice, in prompt, in c, httpRes.Reason, backendLabel, sw.Elapsed.TotalMilliseconds, httpRes.BodyOrError);

        if (!TryExtractJsonString(httpRes.BodyOrError, "content", out string content) || string.IsNullOrWhiteSpace(content))
            return TraditionalRtsAi.BuildFallback(LlmTaskType.MultiSquadChoice, in prompt, in c, "FALLBACK_PARSE_ERROR", backendLabel, sw.Elapsed.TotalMilliseconds, Truncate(httpRes.BodyOrError, 240));

        string trimmed = StripCodeFences(content.Trim());
        int b0 = trimmed.IndexOf('{');
        int b1 = trimmed.LastIndexOf('}');
        if (b0 < 0 || b1 <= b0)
            return TraditionalRtsAi.BuildFallback(LlmTaskType.MultiSquadChoice, in prompt, in c, "FALLBACK_PARSE_ERROR", backendLabel, sw.Elapsed.TotalMilliseconds, trimmed);

        string innerJson = trimmed.Substring(b0, b1 - b0 + 1);
        if (!TryExtractJsonString(innerJson, "S1", out string r1) ||
            !TryExtractJsonString(innerJson, "S2", out string r2) ||
            !TryExtractJsonString(innerJson, "S3", out string r3))
        {
            return TraditionalRtsAi.BuildFallback(LlmTaskType.MultiSquadChoice, in prompt, in c, "FALLBACK_PARSE_ERROR", backendLabel, sw.Elapsed.TotalMilliseconds, trimmed);
        }

        string o1 = NormalizeOrderLetter(r1);
        string o2 = NormalizeOrderLetter(r2);
        string o3 = NormalizeOrderLetter(r3);
        if (o1 == null || o2 == null || o3 == null)
        {
            return TraditionalRtsAi.BuildFallback(LlmTaskType.MultiSquadChoice, in prompt, in c, "FALLBACK_PARSE_ERROR", backendLabel, sw.Elapsed.TotalMilliseconds, trimmed);
        }

        string plan = "";
        if (includePlan && TryExtractJsonString(innerJson, "plan", out string pText))
            plan = (pText ?? "").Trim();
        if (string.IsNullOrEmpty(plan))
            plan = $"S1->{TraditionalRtsAi.DescribeOrder(o1)}, S2->{TraditionalRtsAi.DescribeOrder(o2)}, S3->{TraditionalRtsAi.DescribeOrder(o3)}";

        ExtractTimings(httpRes.BodyOrError, sw.Elapsed.TotalMilliseconds, out double promptMs, out double predictMs, out int promptTok, out int cacheTok, out int compTok, out double tokSec);

        return new LlmCallResult
        {
            TaskType = LlmTaskType.MultiSquadChoice,
            Source = "LIVE_LLM",
            Prompt = prompt,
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
            OrderS1 = o1,
            OrderS2 = o2,
            OrderS3 = o3,
            TacticalPlan = plan
        };
    }

    async Task<LlmCallResult> ProbeSingleInternalAsync(
        TacticalSnapshot c,
        PromptPayload prompt,
        int squadIdx,
        bool permuted,
        int timeoutMs,
        CancellationToken externalCt)
    {
        var sw = Stopwatch.StartNew();
        if (IsEndpointDisabled())
        {
            sw.Stop();
            return TraditionalRtsAi.BuildFallback(LlmTaskType.MultiSquadChoice, in prompt, in c, "FALLBACK_OFF", backendLabel, sw.Elapsed.TotalMilliseconds, probeSquadIdx: squadIdx);
        }

        string payload = BuildChatJson(in prompt, temperature: 0.0, maxTokens: 1, stream: false, logprobs: true, extraPropJson: null);
        var httpRes = await PostNonStreamAsync(payload, timeoutMs, externalCt, sw).ConfigureAwait(false);
        if (!httpRes.Ok)
            return TraditionalRtsAi.BuildFallback(LlmTaskType.MultiSquadChoice, in prompt, in c, httpRes.Reason, backendLabel, sw.Elapsed.TotalMilliseconds, httpRes.BodyOrError, squadIdx);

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
            OrderS1 = o1,
            OrderS2 = o2,
            OrderS3 = o3,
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
        Action<string, double> onDelta,
        CancellationToken externalCt)
    {
        var sw = Stopwatch.StartNew();
        if (IsEndpointDisabled())
        {
            sw.Stop();
            return TraditionalRtsAi.BuildFallback(taskType, in prompt, in c, "FALLBACK_OFF", backendLabel, sw.Elapsed.TotalMilliseconds);
        }

        string payload = BuildChatJson(in prompt, temperature: 0.65, maxTokens: Math.Max(32, maxTokens), stream: true, logprobs: false, extraPropJson: "\"stream_options\":{\"include_usage\":true}");
        var accum = new StringBuilder(512);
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
                            return TraditionalRtsAi.BuildFallback(taskType, in prompt, in c, "FALLBACK_UNREACHABLE", backendLabel, sw.Elapsed.TotalMilliseconds, Truncate($"HTTP {(int)resp.StatusCode}: {errBody}", 180));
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

                                    if (TryExtractSseDeltaContent(data, out string delta) && !string.IsNullOrEmpty(delta))
                                    {
                                        if (ttftMs < 0.0)
                                            ttftMs = sw.Elapsed.TotalMilliseconds;
                                        accum.Append(delta);
                                        deltaChunks++;
                                        onDelta?.Invoke(accum.ToString(), ttftMs);
                                    }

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
                    return TraditionalRtsAi.BuildFallback(taskType, in prompt, in c, reason, backendLabel, sw.Elapsed.TotalMilliseconds, $"Stream timeout > {timeoutMs}ms | partial={accum}");
                }

                string full = accum.ToString().Trim();
                if (string.IsNullOrEmpty(full))
                    return TraditionalRtsAi.BuildFallback(taskType, in prompt, in c, "FALLBACK_PARSE_ERROR", backendLabel, sw.Elapsed.TotalMilliseconds, "Empty stream output");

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
                    RawOutput = full,
                    DisplaySummary = full,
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
                    FormatValid = true
                };
            }
            catch (OperationCanceledException)
            {
                sw.Stop();
                string reason = externalCt.IsCancellationRequested ? "FALLBACK_OFF" : "FALLBACK_TIMEOUT";
                return TraditionalRtsAi.BuildFallback(taskType, in prompt, in c, reason, backendLabel, sw.Elapsed.TotalMilliseconds, $"Timeout > {timeoutMs}ms");
            }
            catch (Exception ex)
            {
                sw.Stop();
                string reason = timeoutCts.IsCancellationRequested
                    ? (externalCt.IsCancellationRequested ? "FALLBACK_OFF" : "FALLBACK_TIMEOUT")
                    : "FALLBACK_UNREACHABLE";
                return TraditionalRtsAi.BuildFallback(taskType, in prompt, in c, reason, backendLabel, sw.Elapsed.TotalMilliseconds, Truncate(ex.Message, 180));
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

    string BuildChatJson(in PromptPayload prompt, double temperature, int maxTokens, bool stream, bool logprobs, string extraPropJson)
    {
        var sb = new StringBuilder(2400);
        sb.Append("{\"model\":\"");
        AppendJsonEscaped(sb, modelName);
        sb.AppendFormat(CultureInfo.InvariantCulture, "\",\"temperature\":{0:0.##},\"max_tokens\":{1},\"stream\":{2},",
            temperature, Math.Max(1, maxTokens), stream ? "true" : "false");
        if (logprobs)
            sb.Append("\"logprobs\":true,\"top_logprobs\":5,");
        sb.Append("\"cache_prompt\":true,\"chat_template_kwargs\":{\"enable_thinking\":false},");
        if (!string.IsNullOrEmpty(extraPropJson))
        {
            sb.Append(extraPropJson);
            sb.Append(',');
        }
        sb.Append("\"messages\":[{\"role\":\"system\",\"content\":\"");
        AppendJsonEscaped(sb, prompt.SystemPlain);
        sb.Append("\"},{\"role\":\"user\",\"content\":\"");
        AppendJsonEscaped(sb, prompt.UserPlain);
        sb.Append("\"}]}");
        return sb.ToString();
    }

    public static string MapPermutedLetterToSemantic(string letter, bool permuted)
    {
        string c = NormalizeOrderLetter(letter) ?? "B";
        if (!permuted) return c;
        // Permuted mapping: A->C, B->E, C->A, D->B, E->D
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

    static bool TryExtractSseDeltaContent(string chunkJson, out string delta)
    {
        delta = null;
        int deltaIdx = chunkJson.IndexOf("\"delta\"", StringComparison.Ordinal);
        if (deltaIdx < 0) return false;
        string slice = chunkJson.Substring(deltaIdx);
        return TryExtractJsonString(slice, "content", out delta);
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
