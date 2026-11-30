using System;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

public struct BattleChronicle
{
    public string SectorName;
    public string Weather;
    public float SimSeconds;
    public int BlueTanks;
    public int RedTanks;
    public int BlueInfantry;
    public int RedInfantry;
    public int BlueDrones;
    public int RedDrones;
    public int Wrecks;
    public int Craters;
    public int BlueTickets;
    public int RedTickets;
    public int AmmoBurned;
    public int FuelBurnedL;
    public int ConvoysActive;
    public int ConvoysDelivered;
    public bool AutoEngage;
    public string RecentEvents;
}

public sealed class AlphaDirectorJudgment
{
    public int InterestScore;
    public string Verdict;
    public string AlphaAction;
    public string BetaCommentary;
    public string Source; // LIVE_LLM | FALLBACK_OFF | FALLBACK_UNREACHABLE | FALLBACK_TIMEOUT | FALLBACK_PARSE_ERROR
    public double WallLatencyMs;
    public double PromptMs;
    public double PredictMs;
    public int PromptTokens;
    public int CachedTokens;
    public int CompletionTokens;
    public double TokensPerSec;
    public string ModelName;
    public string BackendLabel;
    public string RawPreview;
}

public interface ILocalLlmProvider
{
    Task<AlphaDirectorJudgment> EvaluateAsync(
        BattleChronicle chronicle,
        int maxTokens,
        int timeoutMs,
        CancellationToken ct);
}

public static class RuleBasedFallbackProvider
{
    public static AlphaDirectorJudgment Evaluate(
        in BattleChronicle c,
        string sourceReason,
        string backendLabel,
        double wallLatencyMs = 0.0,
        string rawPreview = "")
    {
        int totalUnits = c.BlueTanks + c.RedTanks + c.BlueInfantry + c.RedInfantry + c.BlueDrones + c.RedDrones;
        int ticketGap = Math.Abs(c.BlueTickets - c.RedTickets);
        bool oneSideOutnumbered = (c.BlueTanks + c.BlueInfantry) * 2 < (c.RedTanks + c.RedInfantry)
                               || (c.RedTanks + c.RedInfantry) * 2 < (c.BlueTanks + c.BlueInfantry);

        int score = 3;
        if (!c.AutoEngage && c.Wrecks == 0) score = 2;
        else
        {
            if (totalUnits >= 200) score += 3;
            else if (totalUnits >= 20) score += 2;
            if (c.Wrecks >= 15 || c.Craters >= 20) score += 3;
            else if (c.Wrecks >= 4) score += 2;
            if (ticketGap >= 40 || c.ConvoysActive > 0) score += 1;
            if (c.Weather == "aurora" || c.Weather == "rain") score += 1;
        }
        score = Math.Max(1, Math.Min(10, score));

        string verdict = score >= 8 ? "CLIMAX" : (score >= 6 ? "CHAOTIC" : (score >= 4 ? "TENSE" : "BORING"));

        string action = "NONE";
        if (!c.AutoEngage && c.SimSeconds > 15f)
            action = "DISPATCH_CONVOY";
        else if (oneSideOutnumbered && c.Wrecks >= 6)
            action = "REINFORCE_UNDERDOG";
        else if (score <= 4)
            action = "WEATHER_SHIFT";
        else if (c.ConvoysActive == 0 && c.AmmoBurned > 30)
            action = "DISPATCH_CONVOY";

        string commentary;
        if (!c.AutoEngage && c.Wrecks == 0)
            commentary = $"【兜底规则】{c.SectorName} 前线按兵不动，阿尔法镜头嫌闷，准备加点料。";
        else if (action == "REINFORCE_UNDERDOG")
            commentary = $"【兜底规则】残骸已堆到{c.Wrecks}具，弱势方快撑不住了，贝塔请求投放增援。";
        else if (action == "DISPATCH_CONVOY")
            commentary = $"【兜底规则】弹药已耗{c.AmmoBurned}发、油料{c.FuelBurnedL}L，后勤车队紧急调拨中。";
        else
            commentary = $"【兜底规则】{c.SectorName}激战正酣（残骸{c.Wrecks}/弹坑{c.Craters}），收视热度不错。";

        return new AlphaDirectorJudgment
        {
            InterestScore = score,
            Verdict = verdict,
            AlphaAction = action,
            BetaCommentary = commentary,
            Source = sourceReason,
            WallLatencyMs = wallLatencyMs,
            PromptMs = 0.0,
            PredictMs = 0.0,
            PromptTokens = 0,
            CachedTokens = 0,
            CompletionTokens = 0,
            TokensPerSec = 0.0,
            ModelName = "RuleFallback",
            BackendLabel = backendLabel ?? "fallback",
            RawPreview = rawPreview ?? ""
        };
    }
}

public sealed class LlamaServerHttpProvider : ILocalLlmProvider
{
    static readonly HttpClient SharedHttp = new HttpClient();

    readonly string endpointUrl;
    readonly string modelName;
    readonly string backendLabel;

    // Constant system prompt placed first so llama.cpp --cache-prompt hits KV cache on every turn.
    const string SystemPrompt =
        "你是科幻战争RTS游戏《DWD》的『阿尔法/贝塔生态缸导演判定器』。\n" +
        "你的职责是根据战区简报给出严谨JSON评估：\n" +
        "1. interest_score (1-10整数): 阿尔法对当前战局观赏性的兴趣评分（1无聊、10极高潮）。\n" +
        "2. verdict (枚举): BORING | TENSE | CHAOTIC | CLIMAX。\n" +
        "3. alpha_action (枚举): NONE（无需干预）| DISPATCH_CONVOY（补给车队）| WEATHER_SHIFT（极光/暴雨扰动）| REINFORCE_UNDERDOG（弱势增援）。\n" +
        "4. beta_commentary (简短中文): 截获的贝塔摄制组吐槽/解说，语气克制幽默。\n" +
        "严禁输出思考过程、Markdown、换行或缩进，只输出单行紧凑合法JSON。";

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
        this.backendLabel = string.IsNullOrEmpty(backendLabel) ? "llama-server" : backendLabel;
    }

    public Task<AlphaDirectorJudgment> EvaluateAsync(
        BattleChronicle chronicle,
        int maxTokens,
        int timeoutMs,
        CancellationToken ct)
    {
        // Offload HTTP + JSON parsing completely off Unity main thread.
        BattleChronicle snap = chronicle;
        return Task.Run(() => EvaluateInternalAsync(snap, maxTokens, timeoutMs, ct), ct);
    }

    async Task<AlphaDirectorJudgment> EvaluateInternalAsync(
        BattleChronicle c,
        int maxTokens,
        int timeoutMs,
        CancellationToken externalCt)
    {
        var sw = Stopwatch.StartNew();
        if (string.IsNullOrEmpty(endpointUrl) || endpointUrl.StartsWith("none", StringComparison.OrdinalIgnoreCase))
        {
            sw.Stop();
            return RuleBasedFallbackProvider.Evaluate(in c, "FALLBACK_OFF", backendLabel, sw.Elapsed.TotalMilliseconds);
        }

        string payloadJson = BuildRequestJson(in c, maxTokens);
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
                            return RuleBasedFallbackProvider.Evaluate(
                                in c, "FALLBACK_UNREACHABLE", backendLabel, sw.Elapsed.TotalMilliseconds,
                                Truncate($"HTTP {(int)resp.StatusCode}: {respBody}", 140));
                        }
                        return ParseResponseOrFallback(in c, respBody, sw.Elapsed.TotalMilliseconds);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                sw.Stop();
                string reason = externalCt.IsCancellationRequested ? "FALLBACK_OFF" : "FALLBACK_TIMEOUT";
                return RuleBasedFallbackProvider.Evaluate(in c, reason, backendLabel, sw.Elapsed.TotalMilliseconds, $"Timeout > {timeoutMs}ms");
            }
            catch (Exception ex)
            {
                sw.Stop();
                return RuleBasedFallbackProvider.Evaluate(
                    in c, "FALLBACK_UNREACHABLE", backendLabel, sw.Elapsed.TotalMilliseconds,
                    Truncate(ex.Message, 140));
            }
        }
    }

    string BuildRequestJson(in BattleChronicle c, int maxTokens)
    {
        int maxCommentChars = maxTokens <= 110 ? 28 : 85;
        string userMsg = string.Format(
            CultureInfo.InvariantCulture,
            "战区:{0} 天气:{1} 时长:{2:0.0}s 状态:{3}\n" +
            "蓝方 坦克:{4} 步兵:{5} 无人机:{6} 票:{7}\n" +
            "红方 坦克:{8} 步兵:{9} 无人机:{10} 票:{11}\n" +
            "残骸:{12} 弹坑:{13} 耗弹:{14} 耗油:{15}L 在途车队:{16} 已送达:{17}\n" +
            "近况:{18}\n" +
            "要求: beta_commentary限{19}字以内中文。",
            c.SectorName, c.Weather, c.SimSeconds, c.AutoEngage ? "交战中" : "待命未开火",
            c.BlueTanks, c.BlueInfantry, c.BlueDrones, c.BlueTickets,
            c.RedTanks, c.RedInfantry, c.RedDrones, c.RedTickets,
            c.Wrecks, c.Craters, c.AmmoBurned, c.FuelBurnedL, c.ConvoysActive, c.ConvoysDelivered,
            string.IsNullOrEmpty(c.RecentEvents) ? "常规交锋" : c.RecentEvents,
            maxCommentChars);

        var sb = new StringBuilder(1536);
        sb.Append("{\"model\":\"");
        AppendJsonEscaped(sb, modelName);
        sb.Append("\",\"temperature\":0.3,\"max_tokens\":");
        sb.Append(Math.Max(16, maxTokens));
        sb.Append(",\"cache_prompt\":true,\"chat_template_kwargs\":{\"enable_thinking\":false},");
        sb.Append("\"messages\":[");
        sb.Append("{\"role\":\"system\",\"content\":\"");
        AppendJsonEscaped(sb, SystemPrompt);
        sb.Append("\"},{\"role\":\"user\",\"content\":\"");
        AppendJsonEscaped(sb, userMsg);
        sb.Append("\"}],");
        sb.Append("\"response_format\":{\"type\":\"json_schema\",\"json_schema\":{\"name\":\"alpha_director\",\"strict\":true,\"schema\":{");
        sb.Append("\"type\":\"object\",\"additionalProperties\":false,");
        sb.Append("\"properties\":{");
        sb.Append("\"interest_score\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":10},");
        sb.Append("\"verdict\":{\"type\":\"string\",\"enum\":[\"BORING\",\"TENSE\",\"CHAOTIC\",\"CLIMAX\"]},");
        sb.Append("\"alpha_action\":{\"type\":\"string\",\"enum\":[\"NONE\",\"DISPATCH_CONVOY\",\"WEATHER_SHIFT\",\"REINFORCE_UNDERDOG\"]},");
        sb.Append("\"beta_commentary\":{\"type\":\"string\"}");
        sb.Append("},");
        sb.Append("\"required\":[\"interest_score\",\"verdict\",\"alpha_action\",\"beta_commentary\"]");
        sb.Append("}}}}");
        return sb.ToString();
    }

    AlphaDirectorJudgment ParseResponseOrFallback(in BattleChronicle c, string respBody, double wallMs)
    {
        if (!TryExtractJsonString(respBody, "content", out string content) || string.IsNullOrWhiteSpace(content))
        {
            return RuleBasedFallbackProvider.Evaluate(in c, "FALLBACK_PARSE_ERROR", backendLabel, wallMs, Truncate(respBody, 140));
        }

        string trimmed = content.Trim();
        int braceStart = trimmed.IndexOf('{');
        int braceEnd = trimmed.LastIndexOf('}');
        if (braceStart < 0 || braceEnd <= braceStart)
        {
            return RuleBasedFallbackProvider.Evaluate(in c, "FALLBACK_PARSE_ERROR", backendLabel, wallMs, Truncate(trimmed, 140));
        }
        string innerJson = trimmed.Substring(braceStart, braceEnd - braceStart + 1);

        if (!TryExtractJsonInt(innerJson, "interest_score", out int score)
            || !TryExtractJsonString(innerJson, "verdict", out string verdict)
            || !TryExtractJsonString(innerJson, "alpha_action", out string action)
            || !TryExtractJsonString(innerJson, "beta_commentary", out string commentary)
            || string.IsNullOrWhiteSpace(commentary))
        {
            return RuleBasedFallbackProvider.Evaluate(in c, "FALLBACK_PARSE_ERROR", backendLabel, wallMs, Truncate(innerJson, 140));
        }

        verdict = verdict.Trim().ToUpperInvariant();
        action = action.Trim().ToUpperInvariant();
        if ((verdict != "BORING" && verdict != "TENSE" && verdict != "CHAOTIC" && verdict != "CLIMAX") ||
            (action != "NONE" && action != "DISPATCH_CONVOY" && action != "WEATHER_SHIFT" && action != "REINFORCE_UNDERDOG"))
        {
            return RuleBasedFallbackProvider.Evaluate(in c, "FALLBACK_PARSE_ERROR", backendLabel, wallMs, Truncate(innerJson, 140));
        }
        score = Math.Max(1, Math.Min(10, score));

        TryExtractJsonDouble(respBody, "prompt_ms", out double promptMs);
        TryExtractJsonDouble(respBody, "predicted_ms", out double predictMs);
        TryExtractJsonDouble(respBody, "predicted_per_second", out double tokPerSec);
        int cachedTokens = TryExtractJsonInt(respBody, "cache_n", out int cn) ? cn
                         : (TryExtractJsonInt(respBody, "cached_tokens", out int ct2) ? ct2 : 0);
        int promptTokens = TryExtractJsonInt(respBody, "prompt_n", out int pn) ? pn
                         : (TryExtractJsonInt(respBody, "prompt_tokens", out int pt2) ? pt2 : 0);
        int completionTokens = TryExtractJsonInt(respBody, "predicted_n", out int prn) ? prn
                             : (TryExtractJsonInt(respBody, "completion_tokens", out int ct3) ? ct3 : 0);

        if (tokPerSec <= 0.0 && predictMs > 0.0 && completionTokens > 0)
            tokPerSec = completionTokens / (predictMs / 1000.0);

        return new AlphaDirectorJudgment
        {
            InterestScore = score,
            Verdict = verdict,
            AlphaAction = action,
            BetaCommentary = commentary.Trim(),
            Source = "LIVE_LLM",
            WallLatencyMs = wallMs,
            PromptMs = promptMs,
            PredictMs = predictMs,
            PromptTokens = promptTokens,
            CachedTokens = cachedTokens,
            CompletionTokens = completionTokens,
            TokensPerSec = tokPerSec,
            ModelName = modelName,
            BackendLabel = backendLabel,
            RawPreview = Truncate(innerJson, 160)
        };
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
