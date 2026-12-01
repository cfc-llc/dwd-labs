using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Dwd.SimCore
{
    [Flags]
    public enum ModTierFlags
    {
        None = 0,
        Tier1DataAssets = 1,
        Tier2Script = 2,
        Tier3NativeDll = 4
    }

    public enum ModDiagSeverity
    {
        Info = 0,
        Warning = 1,
        Error = 2,
        SecurityBlocked = 3,
        Quarantined = 4
    }

    public enum ModScenarioId
    {
        VanillaBaseline = 0,
        Tier1GlbPngAndPatches = 1,
        Tier2EmpVampireScript = 2,
        Tier3OrbitalBeaconDll = 3,
        FaultQuarantineShowcase = 4
    }

    public sealed class ModJsonParseException : Exception
    {
        public int Line { get; }
        public int Column { get; }

        public ModJsonParseException(string message, int line, int col)
            : base($"{message} (line {line}, col {col})")
        {
            Line = line;
            Column = col;
        }
    }

    public static class MiniJson
    {
        public static object Parse(string text)
        {
            if (text == null) throw new ModJsonParseException("JSON input is null", 1, 1);
            var p = new Parser(text);
            object val = p.ParseValue();
            p.SkipWs();
            if (!p.IsEof)
                throw p.Error("Unexpected trailing characters after JSON root");
            return val;
        }

        public static string FormatIndented(object obj, int indent = 0)
        {
            var sb = new StringBuilder(4096);
            WriteIndented(sb, obj, indent);
            sb.Append('\n');
            return sb.ToString();
        }

        private static void WriteIndented(StringBuilder sb, object obj, int indent)
        {
            if (obj == null) { sb.Append("null"); return; }
            if (obj is bool b) { sb.Append(b ? "true" : "false"); return; }
            if (obj is long l) { sb.Append(l.ToString(System.Globalization.CultureInfo.InvariantCulture)); return; }
            if (obj is int ii) { sb.Append(ii.ToString(System.Globalization.CultureInfo.InvariantCulture)); return; }
            if (obj is string s) { WriteEscapedString(sb, s); return; }

            if (obj is List<object> list)
            {
                if (list.Count == 0) { sb.Append("[]"); return; }
                sb.Append("[\n");
                for (int i = 0; i < list.Count; i++)
                {
                    AppendIndent(sb, indent + 2);
                    WriteIndented(sb, list[i], indent + 2);
                    if (i + 1 < list.Count) sb.Append(',');
                    sb.Append('\n');
                }
                AppendIndent(sb, indent);
                sb.Append(']');
                return;
            }

            if (obj is Dictionary<string, object> dict)
            {
                if (dict.Count == 0) { sb.Append("{}"); return; }
                sb.Append("{\n");
                int idx = 0;
                int count = dict.Count;
                foreach (var kv in dict)
                {
                    AppendIndent(sb, indent + 2);
                    WriteEscapedString(sb, kv.Key);
                    sb.Append(": ");
                    WriteIndented(sb, kv.Value, indent + 2);
                    if (++idx < count) sb.Append(',');
                    sb.Append('\n');
                }
                AppendIndent(sb, indent);
                sb.Append('}');
                return;
            }

            WriteEscapedString(sb, obj.ToString());
        }

        private static void AppendIndent(StringBuilder sb, int n)
        {
            for (int i = 0; i < n; i++) sb.Append(' ');
        }

        private static void WriteEscapedString(StringBuilder sb, string s)
        {
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        private sealed class Parser
        {
            private readonly string src;
            private int pos;
            private int line = 1;
            private int col = 1;

            public Parser(string s)
            {
                src = s;
                if (src.Length > 0 && src[0] == '\uFEFF')
                    Advance();
            }

            public bool IsEof => pos >= src.Length;

            private char Peek() => pos < src.Length ? src[pos] : '\0';

            private char Advance()
            {
                char c = pos < src.Length ? src[pos++] : '\0';
                if (c == '\n') { line++; col = 1; }
                else col++;
                return c;
            }

            public ModJsonParseException Error(string msg) => new ModJsonParseException(msg, line, col);

            public void SkipWs()
            {
                while (!IsEof)
                {
                    char c = Peek();
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') Advance();
                    else break;
                }
            }

            public object ParseValue()
            {
                SkipWs();
                if (IsEof) throw Error("Unexpected end of JSON");
                char c = Peek();
                if (c == '{') return ParseObject();
                if (c == '[') return ParseArray();
                if (c == '"') return ParseString();
                if (c == 't' || c == 'f') return ParseBool();
                if (c == 'n') return ParseNull();
                if (c == '-' || (c >= '0' && c <= '9')) return ParseInt64();
                throw Error($"Unexpected token '{c}'");
            }

            private Dictionary<string, object> ParseObject()
            {
                Advance(); // {
                var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                SkipWs();
                if (Peek() == '}') { Advance(); return dict; }

                while (true)
                {
                    SkipWs();
                    if (Peek() != '"') throw Error("Expected string key in object");
                    string key = ParseString();
                    SkipWs();
                    if (Peek() != ':') throw Error($"Expected ':' after key \"{key}\"");
                    Advance();
                    object val = ParseValue();
                    dict[key] = val;
                    SkipWs();
                    char next = Peek();
                    if (next == '}') { Advance(); break; }
                    if (next == ',') { Advance(); continue; }
                    throw Error($"Expected ',' or '}}' in object after key \"{key}\"");
                }
                return dict;
            }

            private List<object> ParseArray()
            {
                Advance(); // [
                var list = new List<object>();
                SkipWs();
                if (Peek() == ']') { Advance(); return list; }

                while (true)
                {
                    list.Add(ParseValue());
                    SkipWs();
                    char next = Peek();
                    if (next == ']') { Advance(); break; }
                    if (next == ',') { Advance(); continue; }
                    throw Error("Expected ',' or ']' in array");
                }
                return list;
            }

            private string ParseString()
            {
                Advance(); // "
                var sb = new StringBuilder();
                while (!IsEof)
                {
                    char c = Advance();
                    if (c == '"') return sb.ToString();
                    if (c == '\n' || c == '\r') throw Error("Unterminated string literal");
                    if (c == '\\')
                    {
                        if (IsEof) throw Error("Unterminated string escape");
                        char e = Advance();
                        switch (e)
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
                                int code = 0;
                                for (int k = 0; k < 4; k++)
                                {
                                    if (IsEof) throw Error("Invalid unicode escape");
                                    char hx = Advance();
                                    int v = hx >= '0' && hx <= '9' ? hx - '0'
                                          : hx >= 'a' && hx <= 'f' ? hx - 'a' + 10
                                          : hx >= 'A' && hx <= 'F' ? hx - 'A' + 10 : -1;
                                    if (v < 0) throw Error("Invalid hex in unicode escape");
                                    code = (code << 4) | v;
                                }
                                sb.Append((char)code);
                                break;
                            default:
                                throw Error($"Unknown escape '\\{e}'");
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                throw Error("Unterminated string literal");
            }

            private long ParseInt64()
            {
                int startLine = line, startCol = col;
                var sb = new StringBuilder();
                if (Peek() == '-') sb.Append(Advance());
                if (IsEof || Peek() < '0' || Peek() > '9')
                    throw new ModJsonParseException("Invalid integer literal", startLine, startCol);
                while (!IsEof && Peek() >= '0' && Peek() <= '9')
                    sb.Append(Advance());
                if (!IsEof && (Peek() == '.' || Peek() == 'e' || Peek() == 'E'))
                    throw new ModJsonParseException("Float literals are forbidden in deterministic ModFramework; use integer milli-units", line, col);
                if (!long.TryParse(sb.ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long res))
                    throw new ModJsonParseException("Integer out of range", startLine, startCol);
                return res;
            }

            private bool ParseBool()
            {
                if (MatchLiteral("true")) return true;
                if (MatchLiteral("false")) return false;
                throw Error("Invalid boolean literal");
            }

            private object ParseNull()
            {
                if (MatchLiteral("null")) return null;
                throw Error("Invalid null literal");
            }

            private bool MatchLiteral(string lit)
            {
                if (pos + lit.Length > src.Length) return false;
                for (int i = 0; i < lit.Length; i++)
                    if (src[pos + i] != lit[i]) return false;
                for (int i = 0; i < lit.Length; i++) Advance();
                return true;
            }
        }
    }

    public sealed class ModDiagnostic
    {
        public string ModId;
        public string Code;
        public ModDiagSeverity Severity;
        public string FilePath;
        public int Line;
        public string Message;
    }

    public sealed class FieldProvenanceStep
    {
        public string ModId;
        public string Op;
        public string RawValue;
        public string ResultValue;
    }

    public sealed class FieldProvenance
    {
        public string FieldName;
        public readonly List<FieldProvenanceStep> Steps = new List<FieldProvenanceStep>(4);
    }

    public sealed class EffectiveUnitDef
    {
        public string Id;
        public string DisplayName;
        public string Role;
        public int TeamHint; // 0=Any, 1=Blue, 2=Red
        public int MaxHp;
        public int ArmorMm;
        public int Damage;
        public int RangeMm;
        public int ReloadTicks;
        public int MoveSpeedMmPerSec;
        public string WeaponName;
        public string ModelGlbPath;
        public string SkinPngPath;
        public bool ModelMissingFallback;
        public string SourceModId;
        public readonly List<string> Tags = new List<string>(8);
        public readonly Dictionary<string, FieldProvenance> Provenance = new Dictionary<string, FieldProvenance>(StringComparer.Ordinal);

        public void InitBaseProvenance(string sourceMod)
        {
            SourceModId = sourceMod;
            RecordStep("max_hp", sourceMod, "init", MaxHp.ToString(), MaxHp.ToString());
            RecordStep("armor_mm", sourceMod, "init", ArmorMm.ToString(), ArmorMm.ToString());
            RecordStep("damage", sourceMod, "init", Damage.ToString(), Damage.ToString());
            RecordStep("range_mm", sourceMod, "init", RangeMm.ToString(), RangeMm.ToString());
            RecordStep("reload_ticks", sourceMod, "init", ReloadTicks.ToString(), ReloadTicks.ToString());
            RecordStep("move_speed_mm_s", sourceMod, "init", MoveSpeedMmPerSec.ToString(), MoveSpeedMmPerSec.ToString());
            RecordStep("weapon_name", sourceMod, "init", WeaponName, WeaponName);
            RecordStep("model_glb", sourceMod, "init", string.IsNullOrEmpty(ModelGlbPath) ? "(builtin)" : Path.GetFileName(ModelGlbPath), string.IsNullOrEmpty(ModelGlbPath) ? "(builtin)" : Path.GetFileName(ModelGlbPath));
            RecordStep("skin_png", sourceMod, "init", string.IsNullOrEmpty(SkinPngPath) ? "(default)" : Path.GetFileName(SkinPngPath), string.IsNullOrEmpty(SkinPngPath) ? "(default)" : Path.GetFileName(SkinPngPath));
        }

        public void RecordStep(string field, string modId, string op, string rawVal, string resVal)
        {
            if (!Provenance.TryGetValue(field, out var fp))
            {
                fp = new FieldProvenance { FieldName = field };
                Provenance[field] = fp;
            }
            fp.Steps.Add(new FieldProvenanceStep { ModId = modId, Op = op, RawValue = rawVal, ResultValue = resVal });
        }

        public bool HasTag(string tag)
        {
            for (int i = 0; i < Tags.Count; i++)
                if (string.Equals(Tags[i], tag, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        public EffectiveUnitDef Clone()
        {
            var c = new EffectiveUnitDef
            {
                Id = Id,
                DisplayName = DisplayName,
                Role = Role,
                TeamHint = TeamHint,
                MaxHp = MaxHp,
                ArmorMm = ArmorMm,
                Damage = Damage,
                RangeMm = RangeMm,
                ReloadTicks = ReloadTicks,
                MoveSpeedMmPerSec = MoveSpeedMmPerSec,
                WeaponName = WeaponName,
                ModelGlbPath = ModelGlbPath,
                SkinPngPath = SkinPngPath,
                ModelMissingFallback = ModelMissingFallback,
                SourceModId = SourceModId
            };
            c.Tags.AddRange(Tags);
            foreach (var kv in Provenance)
            {
                var fp = new FieldProvenance { FieldName = kv.Key };
                for (int i = 0; i < kv.Value.Steps.Count; i++)
                {
                    var st = kv.Value.Steps[i];
                    fp.Steps.Add(new FieldProvenanceStep { ModId = st.ModId, Op = st.Op, RawValue = st.RawValue, ResultValue = st.ResultValue });
                }
                c.Provenance[kv.Key] = fp;
            }
            return c;
        }
    }

    public static class BaseUnitCatalog
    {
        public static List<EffectiveUnitDef> CreateDefault()
        {
            var list = new List<EffectiveUnitDef>(4);

            var plaHeavy = new EffectiveUnitDef
            {
                Id = "PLA_HeavyTank",
                DisplayName = "ZTZ 重型主战坦克",
                Role = "GroundTank",
                TeamHint = 1,
                MaxHp = 600,
                ArmorMm = 150,
                Damage = 120,
                RangeMm = 34000,
                ReloadTicks = 26,
                MoveSpeedMmPerSec = 8000,
                WeaponName = "125mm_APFSDS",
                ModelGlbPath = "",
                SkinPngPath = ""
            };
            plaHeavy.Tags.AddRange(new[] { "PLA", "Heavy", "Tank", "Vehicle" });
            plaHeavy.InitBaseProvenance("base");
            list.Add(plaHeavy);

            var plaIfv = new EffectiveUnitDef
            {
                Id = "PLA_LightIFV",
                DisplayName = "ZBL 步兵战车",
                Role = "GroundTank",
                TeamHint = 1,
                MaxHp = 380,
                ArmorMm = 65,
                Damage = 55,
                RangeMm = 28000,
                ReloadTicks = 14,
                MoveSpeedMmPerSec = 12500,
                WeaponName = "30mm_Autocannon",
                ModelGlbPath = "",
                SkinPngPath = ""
            };
            plaIfv.Tags.AddRange(new[] { "PLA", "Light", "IFV", "Vehicle" });
            plaIfv.InitBaseProvenance("base");
            list.Add(plaIfv);

            var redHeavy = new EffectiveUnitDef
            {
                Id = "RED_HeavyTank",
                DisplayName = "红方重型装甲坦克",
                Role = "GroundTank",
                TeamHint = 2,
                MaxHp = 620,
                ArmorMm = 145,
                Damage = 115,
                RangeMm = 33000,
                ReloadTicks = 27,
                MoveSpeedMmPerSec = 7800,
                WeaponName = "120mm_Kinetic",
                ModelGlbPath = "",
                SkinPngPath = ""
            };
            redHeavy.Tags.AddRange(new[] { "RED", "Heavy", "Tank", "Vehicle" });
            redHeavy.InitBaseProvenance("base");
            list.Add(redHeavy);

            var redRecon = new EffectiveUnitDef
            {
                Id = "RED_ReconScout",
                DisplayName = "红方轻型侦察车",
                Role = "GroundTank",
                TeamHint = 2,
                MaxHp = 320,
                ArmorMm = 50,
                Damage = 45,
                RangeMm = 26000,
                ReloadTicks = 15,
                MoveSpeedMmPerSec = 13500,
                WeaponName = "25mm_ChainGun",
                ModelGlbPath = "",
                SkinPngPath = ""
            };
            redRecon.Tags.AddRange(new[] { "RED", "Light", "Scout", "Vehicle" });
            redRecon.InitBaseProvenance("base");
            list.Add(redRecon);

            return list;
        }
    }

    public sealed class ModUnitAddDef
    {
        public string Id;
        public string DisplayName;
        public string Role;
        public int TeamHint;
        public int MaxHp;
        public int ArmorMm;
        public int Damage;
        public int RangeMm;
        public int ReloadTicks;
        public int MoveSpeedMmPerSec;
        public string WeaponName;
        public string ModelGlbRelPath;
        public string SkinPngRelPath;
        public readonly List<string> Tags = new List<string>(6);
    }

    public sealed class ModPatchOp
    {
        public string Target;
        public string TargetTag;
        public string Field;
        public string Op; // replace, add, mul, add_tag
        public int IntValue;
        public string StrValue;
    }

    public sealed class ModManifest
    {
        public string Id;
        public string Name;
        public string Version;
        public string Author;
        public string Description;
        public string FolderPath;
        public string ManifestPath;
        public int LoadOrderHint = 100;
        public bool DefaultEnabled = true;
        public ModTierFlags TierFlags;
        public readonly List<string> Dependencies = new List<string>();
        public readonly List<string> Conflicts = new List<string>();
        public readonly List<ModUnitAddDef> UnitDefs = new List<ModUnitAddDef>();
        public readonly List<ModPatchOp> Patches = new List<ModPatchOp>();
        public readonly List<string> ScriptRelPaths = new List<string>();
        public string PluginDllRelPath;
        public string PluginTypeName;
    }

    public sealed class ScannedModEntry
    {
        public string ModId;
        public string FolderPath;
        public string ManifestPath;
        public ModManifest Manifest;
        public bool ParseFailed;
        public ModDiagnostic ParseDiagnostic;
        public bool DefaultEnabled => Manifest != null && Manifest.DefaultEnabled;
    }

    // ==================== Tier 2 Deterministic Sandbox Script VM ====================

    public static class ModSandboxVm
    {
        public const int MaxInstructionsPerHook = 2048;

        public static readonly HashSet<string> AllowedHostApis = new HashSet<string>(StringComparer.Ordinal)
        {
            "has_tag",
            "get_hp",
            "get_max_hp",
            "get_team",
            "get_dist_mm",
            "apply_slow",
            "damage_unit",
            "heal_unit",
            "add_shield",
            "spawn_fx",
            "find_nearest_enemy",
            "log_event"
        };

        private enum TokKind
        {
            Eof, Ident, Int, Str,
            KwHook, KwEnd, KwLocal, KwIf, KwThen, KwElse, KwWhile, KwDo, KwAnd, KwOr, KwNot,
            LParen, RParen, Comma, Assign,
            Plus, Minus, Star, Slash, Percent,
            Eq, Ne, Lt, Le, Gt, Ge
        }

        private struct Tok
        {
            public TokKind Kind;
            public string Text;
            public long IntVal;
            public int Line;
        }

        public sealed class CompiledScriptProgram
        {
            public string ModId;
            public string SourcePath;
            public string RawSource;
            public readonly Dictionary<string, HookDef> Hooks = new Dictionary<string, HookDef>(StringComparer.Ordinal);
        }

        public sealed class HookDef
        {
            public string Name;
            public string[] ParamNames;
            public List<Stmt> Body;
        }

        public abstract class Stmt { public int Line; }
        public sealed class LocalStmt : Stmt { public string Name; public Expr Init; }
        public sealed class AssignStmt : Stmt { public string Name; public Expr Value; }
        public sealed class CallStmt : Stmt { public CallExpr Call; }
        public sealed class IfStmt : Stmt { public Expr Cond; public List<Stmt> ThenBody; public List<Stmt> ElseBody; }
        public sealed class WhileStmt : Stmt { public Expr Cond; public List<Stmt> Body; }

        public abstract class Expr { public int Line; }
        public sealed class IntExpr : Expr { public long Value; }
        public sealed class StrExpr : Expr { public string Value; }
        public sealed class VarExpr : Expr { public string Name; }
        public sealed class UnaryExpr : Expr { public TokKindOp Op; public Expr Inner; }
        public enum TokKindOp { Neg, Not }
        public sealed class BinaryExpr : Expr { public string Op; public Expr Left; public Expr Right; }
        public sealed class CallExpr : Expr { public string FuncName; public List<Expr> Args; }

        public readonly struct VmVal
        {
            public readonly bool IsString;
            public readonly long Num;
            public readonly string Str;

            public VmVal(long n) { IsString = false; Num = n; Str = null; }
            public VmVal(string s) { IsString = true; Num = 0; Str = s ?? ""; }
            public bool IsTruthy => IsString ? !string.IsNullOrEmpty(Str) : Num != 0;
        }

        public interface IVmHostCallback
        {
            VmVal InvokeHostApi(string funcName, List<VmVal> args);
        }

        public sealed class LoadedModScriptRuntime
        {
            public string ModId;
            public readonly List<CompiledScriptProgram> Programs = new List<CompiledScriptProgram>(2);
            public long TotalHookCalls;
            public long TotalInstructionsExecuted;
            public int PeakInstructionsPerHook;
            public bool IsQuarantined;
            public string QuarantineReason;
        }

        public static bool Compile(string modId, string filePath, string source, out CompiledScriptProgram program, out ModDiagnostic diag)
        {
            program = null;
            diag = null;
            try
            {
                var toks = Lex(source ?? "");
                int idx = 0;
                var prog = new CompiledScriptProgram { ModId = modId, SourcePath = filePath, RawSource = source ?? "" };

                while (idx < toks.Count && toks[idx].Kind != TokKind.Eof)
                {
                    if (toks[idx].Kind != TokKind.KwHook)
                        throw new Exception($"line {toks[idx].Line}: Expected 'hook' at top level, got '{toks[idx].Text}'");
                    idx++;
                    if (toks[idx].Kind != TokKind.Ident)
                        throw new Exception($"line {toks[idx].Line}: Expected hook name");
                    string hookName = toks[idx].Text;
                    int hookLine = toks[idx].Line;
                    idx++;
                    if (hookName != "on_hit" && hookName != "on_kill" && hookName != "on_tick")
                        throw new Exception($"line {hookLine}: Unknown hook '{hookName}' (allowed: on_hit, on_kill, on_tick)");
                    Expect(toks, ref idx, TokKind.LParen, "(");
                    var pnames = new List<string>();
                    if (toks[idx].Kind != TokKind.RParen)
                    {
                        while (true)
                        {
                            if (toks[idx].Kind != TokKind.Ident)
                                throw new Exception($"line {toks[idx].Line}: Expected parameter identifier");
                            pnames.Add(toks[idx].Text);
                            idx++;
                            if (toks[idx].Kind == TokKind.Comma) { idx++; continue; }
                            break;
                        }
                    }
                    Expect(toks, ref idx, TokKind.RParen, ")");
                    var body = ParseBlock(toks, ref idx, modId, filePath, stopOnElse: false);
                    Expect(toks, ref idx, TokKind.KwEnd, "end");
                    prog.Hooks[hookName] = new HookDef { Name = hookName, ParamNames = pnames.ToArray(), Body = body };
                }

                program = prog;
                return true;
            }
            catch (SecurityViolationException sex)
            {
                diag = new ModDiagnostic
                {
                    ModId = modId,
                    Code = "SECURITY_BLOCKED",
                    Severity = ModDiagSeverity.SecurityBlocked,
                    FilePath = filePath,
                    Line = sex.Line,
                    Message = sex.Message
                };
                return false;
            }
            catch (Exception ex)
            {
                diag = new ModDiagnostic
                {
                    ModId = modId,
                    Code = "SCRIPT_COMPILE_ERROR",
                    Severity = ModDiagSeverity.Quarantined,
                    FilePath = filePath,
                    Line = 1,
                    Message = ex.Message
                };
                return false;
            }
        }

        private sealed class SecurityViolationException : Exception
        {
            public int Line { get; }
            public SecurityViolationException(int line, string msg) : base(msg) { Line = line; }
        }

        public static bool ExecuteHook(
            LoadedModScriptRuntime runtime,
            string hookName,
            long[] intArgs,
            IVmHostCallback host,
            List<ModDiagnostic> diagOut)
        {
            if (runtime == null || runtime.IsQuarantined) return false;
            bool ranAny = false;

            for (int p = 0; p < runtime.Programs.Count; p++)
            {
                var prog = runtime.Programs[p];
                if (!prog.Hooks.TryGetValue(hookName, out var hook)) continue;

                var env = new Dictionary<string, VmVal>(StringComparer.Ordinal);
                for (int a = 0; a < hook.ParamNames.Length; a++)
                    env[hook.ParamNames[a]] = new VmVal(a < intArgs.Length ? intArgs[a] : 0L);

                int budget = MaxInstructionsPerHook;
                runtime.TotalHookCalls++;
                ranAny = true;

                try
                {
                    ExecBlock(hook.Body, env, host, ref budget);
                    int used = MaxInstructionsPerHook - budget;
                    runtime.TotalInstructionsExecuted += used;
                    if (used > runtime.PeakInstructionsPerHook) runtime.PeakInstructionsPerHook = used;
                }
                catch (FuelExhaustedException fex)
                {
                    int used = MaxInstructionsPerHook;
                    runtime.TotalInstructionsExecuted += used;
                    runtime.PeakInstructionsPerHook = MaxInstructionsPerHook;
                    runtime.IsQuarantined = true;
                    runtime.QuarantineReason = fex.Message;
                    diagOut?.Add(new ModDiagnostic
                    {
                        ModId = runtime.ModId,
                        Code = "FUEL_LIMIT",
                        Severity = ModDiagSeverity.Quarantined,
                        FilePath = prog.SourcePath,
                        Line = fex.Line,
                        Message = $"Tier 2 脚本死循环/指令超限已熔断隔离 ({hookName}, 消耗>{MaxInstructionsPerHook} ops): {fex.Message}"
                    });
                    return false;
                }
            }
            return ranAny;
        }

        private sealed class FuelExhaustedException : Exception
        {
            public int Line { get; }
            public FuelExhaustedException(int line, string msg) : base(msg) { Line = line; }
        }

        private static void ConsumeFuel(ref int budget, int line)
        {
            budget--;
            if (budget < 0)
                throw new FuelExhaustedException(line, $"Exceeded instruction fuel cap ({MaxInstructionsPerHook})");
        }

        private static void ExecBlock(List<Stmt> stmts, Dictionary<string, VmVal> env, IVmHostCallback host, ref int budget)
        {
            for (int i = 0; i < stmts.Count; i++)
            {
                Stmt s = stmts[i];
                ConsumeFuel(ref budget, s.Line);
                if (s is LocalStmt ls)
                {
                    env[ls.Name] = EvalExpr(ls.Init, env, host, ref budget);
                }
                else if (s is AssignStmt asg)
                {
                    env[asg.Name] = EvalExpr(asg.Value, env, host, ref budget);
                }
                else if (s is CallStmt cs)
                {
                    EvalCall(cs.Call, env, host, ref budget);
                }
                else if (s is IfStmt ifs)
                {
                    VmVal cv = EvalExpr(ifs.Cond, env, host, ref budget);
                    if (cv.IsTruthy) ExecBlock(ifs.ThenBody, env, host, ref budget);
                    else if (ifs.ElseBody != null) ExecBlock(ifs.ElseBody, env, host, ref budget);
                }
                else if (s is WhileStmt ws)
                {
                    while (true)
                    {
                        ConsumeFuel(ref budget, ws.Line);
                        VmVal cv = EvalExpr(ws.Cond, env, host, ref budget);
                        if (!cv.IsTruthy) break;
                        ExecBlock(ws.Body, env, host, ref budget);
                    }
                }
            }
        }

        private static VmVal EvalExpr(Expr e, Dictionary<string, VmVal> env, IVmHostCallback host, ref int budget)
        {
            ConsumeFuel(ref budget, e.Line);
            if (e is IntExpr ie) return new VmVal(ie.Value);
            if (e is StrExpr se) return new VmVal(se.Value);
            if (e is VarExpr ve) return env.TryGetValue(ve.Name, out var v) ? v : new VmVal(0L);
            if (e is UnaryExpr ue)
            {
                VmVal iv = EvalExpr(ue.Inner, env, host, ref budget);
                return ue.Op == TokKindOp.Neg ? new VmVal(-iv.Num) : new VmVal(iv.IsTruthy ? 0L : 1L);
            }
            if (e is CallExpr ce) return EvalCall(ce, env, host, ref budget);
            if (e is BinaryExpr be)
            {
                if (be.Op == "and")
                {
                    VmVal lv = EvalExpr(be.Left, env, host, ref budget);
                    if (!lv.IsTruthy) return new VmVal(0L);
                    return new VmVal(EvalExpr(be.Right, env, host, ref budget).IsTruthy ? 1L : 0L);
                }
                if (be.Op == "or")
                {
                    VmVal lv = EvalExpr(be.Left, env, host, ref budget);
                    if (lv.IsTruthy) return new VmVal(1L);
                    return new VmVal(EvalExpr(be.Right, env, host, ref budget).IsTruthy ? 1L : 0L);
                }

                VmVal l = EvalExpr(be.Left, env, host, ref budget);
                VmVal r = EvalExpr(be.Right, env, host, ref budget);
                switch (be.Op)
                {
                    case "+": return new VmVal(l.Num + r.Num);
                    case "-": return new VmVal(l.Num - r.Num);
                    case "*": return new VmVal(l.Num * r.Num);
                    case "/": return new VmVal(r.Num == 0 ? 0L : l.Num / r.Num);
                    case "%": return new VmVal(r.Num == 0 ? 0L : l.Num % r.Num);
                    case "==":
                        if (l.IsString || r.IsString)
                            return new VmVal(string.Equals(l.Str ?? "", r.Str ?? "", StringComparison.Ordinal) ? 1L : 0L);
                        return new VmVal(l.Num == r.Num ? 1L : 0L);
                    case "!=":
                        if (l.IsString || r.IsString)
                            return new VmVal(!string.Equals(l.Str ?? "", r.Str ?? "", StringComparison.Ordinal) ? 1L : 0L);
                        return new VmVal(l.Num != r.Num ? 1L : 0L);
                    case "<": return new VmVal(l.Num < r.Num ? 1L : 0L);
                    case "<=": return new VmVal(l.Num <= r.Num ? 1L : 0L);
                    case ">": return new VmVal(l.Num > r.Num ? 1L : 0L);
                    case ">=": return new VmVal(l.Num >= r.Num ? 1L : 0L);
                }
            }
            return new VmVal(0L);
        }

        private static VmVal EvalCall(CallExpr ce, Dictionary<string, VmVal> env, IVmHostCallback host, ref int budget)
        {
            var args = new List<VmVal>(ce.Args.Count);
            for (int i = 0; i < ce.Args.Count; i++)
                args.Add(EvalExpr(ce.Args[i], env, host, ref budget));
            return host.InvokeHostApi(ce.FuncName, args);
        }

        // --- Lexer & Parser ---

        private static List<Tok> Lex(string s)
        {
            var list = new List<Tok>(128);
            int i = 0, line = 1;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == ' ' || c == '\t' || c == '\r') { i++; continue; }
                if (c == '\n') { line++; i++; continue; }
                if (c == '-' && i + 1 < s.Length && s[i + 1] == '-')
                {
                    while (i < s.Length && s[i] != '\n') i++;
                    continue;
                }
                if (c == '(') { list.Add(new Tok { Kind = TokKind.LParen, Text = "(", Line = line }); i++; continue; }
                if (c == ')') { list.Add(new Tok { Kind = TokKind.RParen, Text = ")", Line = line }); i++; continue; }
                if (c == ',') { list.Add(new Tok { Kind = TokKind.Comma, Text = ",", Line = line }); i++; continue; }
                if (c == '+') { list.Add(new Tok { Kind = TokKind.Plus, Text = "+", Line = line }); i++; continue; }
                if (c == '-') { list.Add(new Tok { Kind = TokKind.Minus, Text = "-", Line = line }); i++; continue; }
                if (c == '*') { list.Add(new Tok { Kind = TokKind.Star, Text = "*", Line = line }); i++; continue; }
                if (c == '/') { list.Add(new Tok { Kind = TokKind.Slash, Text = "/", Line = line }); i++; continue; }
                if (c == '%') { list.Add(new Tok { Kind = TokKind.Percent, Text = "%", Line = line }); i++; continue; }
                if (c == '=' && i + 1 < s.Length && s[i + 1] == '=') { list.Add(new Tok { Kind = TokKind.Eq, Text = "==", Line = line }); i += 2; continue; }
                if (c == '=') { list.Add(new Tok { Kind = TokKind.Assign, Text = "=", Line = line }); i++; continue; }
                if (c == '!' && i + 1 < s.Length && s[i + 1] == '=') { list.Add(new Tok { Kind = TokKind.Ne, Text = "!=", Line = line }); i += 2; continue; }
                if (c == '~' && i + 1 < s.Length && s[i + 1] == '=') { list.Add(new Tok { Kind = TokKind.Ne, Text = "!=", Line = line }); i += 2; continue; }
                if (c == '<' && i + 1 < s.Length && s[i + 1] == '=') { list.Add(new Tok { Kind = TokKind.Le, Text = "<=", Line = line }); i += 2; continue; }
                if (c == '<') { list.Add(new Tok { Kind = TokKind.Lt, Text = "<", Line = line }); i++; continue; }
                if (c == '>' && i + 1 < s.Length && s[i + 1] == '=') { list.Add(new Tok { Kind = TokKind.Ge, Text = ">=", Line = line }); i += 2; continue; }
                if (c == '>') { list.Add(new Tok { Kind = TokKind.Gt, Text = ">", Line = line }); i++; continue; }
                if (c == '"')
                {
                    i++;
                    var sb = new StringBuilder();
                    while (i < s.Length && s[i] != '"')
                    {
                        if (s[i] == '\n') throw new Exception($"line {line}: Unterminated string in script");
                        if (s[i] == '\\' && i + 1 < s.Length) { i++; sb.Append(s[i++]); continue; }
                        sb.Append(s[i++]);
                    }
                    if (i >= s.Length) throw new Exception($"line {line}: Unterminated string");
                    i++;
                    list.Add(new Tok { Kind = TokKind.Str, Text = sb.ToString(), Line = line });
                    continue;
                }
                if (c >= '0' && c <= '9')
                {
                    int st = i;
                    while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
                    if (i < s.Length && s[i] == '.')
                        throw new Exception($"line {line}: Float numbers are forbidden in Tier 2 deterministic script; use integer milli-units");
                    long v = long.Parse(s.Substring(st, i - st), System.Globalization.CultureInfo.InvariantCulture);
                    list.Add(new Tok { Kind = TokKind.Int, IntVal = v, Text = s.Substring(st, i - st), Line = line });
                    continue;
                }
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_')
                {
                    int st = i;
                    while (i < s.Length && ((s[i] >= 'a' && s[i] <= 'z') || (s[i] >= 'A' && s[i] <= 'Z') || (s[i] >= '0' && s[i] <= '9') || s[i] == '_')) i++;
                    string w = s.Substring(st, i - st);
                    TokKind k = TokKind.Ident;
                    switch (w)
                    {
                        case "hook": k = TokKind.KwHook; break;
                        case "end": k = TokKind.KwEnd; break;
                        case "local": k = TokKind.KwLocal; break;
                        case "if": k = TokKind.KwIf; break;
                        case "then": k = TokKind.KwThen; break;
                        case "else": k = TokKind.KwElse; break;
                        case "while": k = TokKind.KwWhile; break;
                        case "do": k = TokKind.KwDo; break;
                        case "and": k = TokKind.KwAnd; break;
                        case "or": k = TokKind.KwOr; break;
                        case "not": k = TokKind.KwNot; break;
                    }
                    list.Add(new Tok { Kind = k, Text = w, Line = line });
                    continue;
                }
                throw new Exception($"line {line}: Unexpected char '{c}' in script");
            }
            list.Add(new Tok { Kind = TokKind.Eof, Text = "<EOF>", Line = line });
            return list;
        }

        private static void Expect(List<Tok> toks, ref int idx, TokKind kind, string label)
        {
            if (idx >= toks.Count || toks[idx].Kind != kind)
                throw new Exception($"line {(idx < toks.Count ? toks[idx].Line : -1)}: Expected '{label}', got '{(idx < toks.Count ? toks[idx].Text : "EOF")}'");
            idx++;
        }

        private static List<Stmt> ParseBlock(List<Tok> toks, ref int idx, string modId, string filePath, bool stopOnElse)
        {
            var body = new List<Stmt>();
            while (idx < toks.Count)
            {
                TokKind k = toks[idx].Kind;
                if (k == TokKind.KwEnd || k == TokKind.Eof) break;
                if (stopOnElse && k == TokKind.KwElse) break;

                if (k == TokKind.KwLocal)
                {
                    int ln = toks[idx].Line; idx++;
                    if (toks[idx].Kind != TokKind.Ident) throw new Exception($"line {ln}: Expected variable name");
                    string vn = toks[idx].Text; idx++;
                    Expect(toks, ref idx, TokKind.Assign, "=");
                    Expr init = ParseOr(toks, ref idx);
                    body.Add(new LocalStmt { Line = ln, Name = vn, Init = init });
                }
                else if (k == TokKind.KwIf)
                {
                    int ln = toks[idx].Line; idx++;
                    Expr cond = ParseOr(toks, ref idx);
                    Expect(toks, ref idx, TokKind.KwThen, "then");
                    var thenBody = ParseBlock(toks, ref idx, modId, filePath, stopOnElse: true);
                    List<Stmt> elseBody = null;
                    if (toks[idx].Kind == TokKind.KwElse)
                    {
                        idx++;
                        elseBody = ParseBlock(toks, ref idx, modId, filePath, stopOnElse: false);
                    }
                    Expect(toks, ref idx, TokKind.KwEnd, "end");
                    body.Add(new IfStmt { Line = ln, Cond = cond, ThenBody = thenBody, ElseBody = elseBody });
                }
                else if (k == TokKind.KwWhile)
                {
                    int ln = toks[idx].Line; idx++;
                    Expr cond = ParseOr(toks, ref idx);
                    Expect(toks, ref idx, TokKind.KwDo, "do");
                    var wBody = ParseBlock(toks, ref idx, modId, filePath, stopOnElse: false);
                    Expect(toks, ref idx, TokKind.KwEnd, "end");
                    body.Add(new WhileStmt { Line = ln, Cond = cond, Body = wBody });
                }
                else if (k == TokKind.Ident)
                {
                    int ln = toks[idx].Line;
                    string id = toks[idx].Text;
                    if (idx + 1 < toks.Count && toks[idx + 1].Kind == TokKind.LParen)
                    {
                        CallExpr ce = ParseCall(toks, ref idx);
                        body.Add(new CallStmt { Line = ln, Call = ce });
                    }
                    else if (idx + 1 < toks.Count && toks[idx + 1].Kind == TokKind.Assign)
                    {
                        idx += 2;
                        Expr val = ParseOr(toks, ref idx);
                        body.Add(new AssignStmt { Line = ln, Name = id, Value = val });
                    }
                    else
                        throw new Exception($"line {ln}: Unexpected statement starting with '{id}'");
                }
                else
                {
                    throw new Exception($"line {toks[idx].Line}: Unexpected token '{toks[idx].Text}' inside block");
                }
            }
            return body;
        }

        private static Expr ParseOr(List<Tok> toks, ref int idx)
        {
            Expr left = ParseAnd(toks, ref idx);
            while (toks[idx].Kind == TokKind.KwOr)
            {
                int ln = toks[idx].Line; idx++;
                left = new BinaryExpr { Line = ln, Op = "or", Left = left, Right = ParseAnd(toks, ref idx) };
            }
            return left;
        }

        private static Expr ParseAnd(List<Tok> toks, ref int idx)
        {
            Expr left = ParseCmp(toks, ref idx);
            while (toks[idx].Kind == TokKind.KwAnd)
            {
                int ln = toks[idx].Line; idx++;
                left = new BinaryExpr { Line = ln, Op = "and", Left = left, Right = ParseCmp(toks, ref idx) };
            }
            return left;
        }

        private static Expr ParseCmp(List<Tok> toks, ref int idx)
        {
            Expr left = ParseAdd(toks, ref idx);
            while (true)
            {
                TokKind k = toks[idx].Kind;
                if (k == TokKind.Eq || k == TokKind.Ne || k == TokKind.Lt || k == TokKind.Le || k == TokKind.Gt || k == TokKind.Ge)
                {
                    int ln = toks[idx].Line; string op = toks[idx].Text; idx++;
                    left = new BinaryExpr { Line = ln, Op = op, Left = left, Right = ParseAdd(toks, ref idx) };
                }
                else break;
            }
            return left;
        }

        private static Expr ParseAdd(List<Tok> toks, ref int idx)
        {
            Expr left = ParseMul(toks, ref idx);
            while (toks[idx].Kind == TokKind.Plus || toks[idx].Kind == TokKind.Minus)
            {
                int ln = toks[idx].Line; string op = toks[idx].Text; idx++;
                left = new BinaryExpr { Line = ln, Op = op, Left = left, Right = ParseMul(toks, ref idx) };
            }
            return left;
        }

        private static Expr ParseMul(List<Tok> toks, ref int idx)
        {
            Expr left = ParseUnary(toks, ref idx);
            while (toks[idx].Kind == TokKind.Star || toks[idx].Kind == TokKind.Slash || toks[idx].Kind == TokKind.Percent)
            {
                int ln = toks[idx].Line; string op = toks[idx].Text; idx++;
                left = new BinaryExpr { Line = ln, Op = op, Left = left, Right = ParseUnary(toks, ref idx) };
            }
            return left;
        }

        private static Expr ParseUnary(List<Tok> toks, ref int idx)
        {
            if (toks[idx].Kind == TokKind.Minus)
            {
                int ln = toks[idx].Line; idx++;
                return new UnaryExpr { Line = ln, Op = TokKindOp.Neg, Inner = ParseUnary(toks, ref idx) };
            }
            if (toks[idx].Kind == TokKind.KwNot)
            {
                int ln = toks[idx].Line; idx++;
                return new UnaryExpr { Line = ln, Op = TokKindOp.Not, Inner = ParseUnary(toks, ref idx) };
            }
            return ParsePrimary(toks, ref idx);
        }

        private static Expr ParsePrimary(List<Tok> toks, ref int idx)
        {
            Tok t = toks[idx];
            if (t.Kind == TokKind.Int) { idx++; return new IntExpr { Line = t.Line, Value = t.IntVal }; }
            if (t.Kind == TokKind.Str) { idx++; return new StrExpr { Line = t.Line, Value = t.Text }; }
            if (t.Kind == TokKind.LParen)
            {
                idx++;
                Expr e = ParseOr(toks, ref idx);
                Expect(toks, ref idx, TokKind.RParen, ")");
                return e;
            }
            if (t.Kind == TokKind.Ident)
            {
                if (idx + 1 < toks.Count && toks[idx + 1].Kind == TokKind.LParen)
                    return ParseCall(toks, ref idx);
                idx++;
                return new VarExpr { Line = t.Line, Name = t.Text };
            }
            throw new Exception($"line {t.Line}: Expected expression, got '{t.Text}'");
        }

        private static CallExpr ParseCall(List<Tok> toks, ref int idx)
        {
            int ln = toks[idx].Line;
            string fn = toks[idx].Text;
            if (!AllowedHostApis.Contains(fn))
                throw new SecurityViolationException(ln, $"沙箱拦截未授权API调用: {fn}() (不在白名单内, 禁止IO/网络/反射)");
            idx++;
            Expect(toks, ref idx, TokKind.LParen, "(");
            var args = new List<Expr>();
            if (toks[idx].Kind != TokKind.RParen)
            {
                while (true)
                {
                    args.Add(ParseOr(toks, ref idx));
                    if (toks[idx].Kind == TokKind.Comma) { idx++; continue; }
                    break;
                }
            }
            Expect(toks, ref idx, TokKind.RParen, ")");
            return new CallExpr { Line = ln, FuncName = fn, Args = args };
        }
    }

    // ==================== Tier 3 Compiled Native C# Plugin Contract ====================

    public struct ModUnitSnapshot
    {
        public int Index;
        public string DefId;
        public int Team;
        public int Alive;
        public int PosXMm;
        public int PosZMm;
        public int Hp;
        public int MaxHp;
        public int Shield;
        public int SlowPermille;
    }

    public interface IModBattleHost
    {
        int CurrentTick { get; }
        int UnitCount { get; }
        ModUnitSnapshot GetUnitSnapshot(int idx);
        int FindNearestEnemy(int unitIdx);
        void ApplyDirectDamage(int targetIdx, int damage, string sourceTag);
        void ApplySlow(int targetIdx, int slowPermille, int durationTicks);
        void AddShield(int targetIdx, int amount);
        void HealUnit(int targetIdx, int amount);
        void EmitFx(string fxId, int xMm, int zMm, int radiusMm, int team);
        void LogPluginEvent(string message);
    }

    public interface IDwdNativeModPlugin
    {
        string PluginId { get; }
        string DisplayName { get; }
        string Version { get; }
        void OnInit(IModBattleHost host);
        void OnTick(IModBattleHost host);
        void OnUnitHit(IModBattleHost host, int attackerIdx, int targetIdx, int damage);
        string GetTelemetrySummary();
    }

    public sealed class LoadedTier3PluginEntry
    {
        public string ModId;
        public string DllPath;
        public string Sha256Hex;
        public Assembly AssemblyRef;
        public IDwdNativeModPlugin Instance;
        public bool IsQuarantined;
        public string QuarantineReason;
        public int FaultCount;
        public bool InitializedForWorld;
    }

    public static class Tier3PluginHost
    {
        public static bool LoadFromDiskBytes(
            string modId,
            string dllPath,
            string preferredTypeName,
            out LoadedTier3PluginEntry entry,
            out ModDiagnostic diag)
        {
            entry = null;
            diag = null;
            if (string.IsNullOrEmpty(dllPath) || !File.Exists(dllPath))
            {
                diag = new ModDiagnostic
                {
                    ModId = modId,
                    Code = "PLUGIN_DLL_MISSING",
                    Severity = ModDiagSeverity.Quarantined,
                    FilePath = dllPath ?? "",
                    Line = 0,
                    Message = $"Tier 3 DLL 文件缺失: {dllPath}"
                };
                return false;
            }

            try
            {
                // CRITICAL: Always read bytes and Assembly.Load(byte[]) so the DLL on disk is NEVER file-locked!
                byte[] bytes = File.ReadAllBytes(dllPath);
                string shaHex;
                using (var sha = SHA256.Create())
                {
                    byte[] digest = sha.ComputeHash(bytes);
                    var sb = new StringBuilder(digest.Length * 2);
                    for (int i = 0; i < digest.Length; i++) sb.Append(digest[i].ToString("x2"));
                    shaHex = sb.ToString();
                }

                Assembly asm = Assembly.Load(bytes);
                Type targetType = null;
                Type iface = typeof(IDwdNativeModPlugin);

                if (!string.IsNullOrEmpty(preferredTypeName))
                    targetType = asm.GetType(preferredTypeName, throwOnError: false, ignoreCase: false);

                if (targetType == null)
                {
                    Type[] types = asm.GetExportedTypes();
                    for (int i = 0; i < types.Length; i++)
                    {
                        if (!types[i].IsAbstract && !types[i].IsInterface && iface.IsAssignableFrom(types[i]))
                        {
                            targetType = types[i];
                            break;
                        }
                    }
                }

                if (targetType == null || !iface.IsAssignableFrom(targetType))
                {
                    diag = new ModDiagnostic
                    {
                        ModId = modId,
                        Code = "PLUGIN_ENTRYPOINT_MISSING",
                        Severity = ModDiagSeverity.Quarantined,
                        FilePath = dllPath,
                        Line = 0,
                        Message = $"DLL 中未找到实现 IDwdNativeModPlugin 的类型 ({preferredTypeName})"
                    };
                    return false;
                }

                var plugin = (IDwdNativeModPlugin)Activator.CreateInstance(targetType);
                entry = new LoadedTier3PluginEntry
                {
                    ModId = modId,
                    DllPath = dllPath,
                    Sha256Hex = shaHex,
                    AssemblyRef = asm,
                    Instance = plugin
                };
                diag = new ModDiagnostic
                {
                    ModId = modId,
                    Code = "TIER3_DLL_LOADED",
                    Severity = ModDiagSeverity.Info,
                    FilePath = dllPath,
                    Line = 0,
                    Message = $"已通过字节加载 Tier 3 C# DLL: {plugin.DisplayName} v{plugin.Version} (SHA256={shaHex.Substring(0, 12)}...)"
                };
                return true;
            }
            catch (Exception ex)
            {
                diag = new ModDiagnostic
                {
                    ModId = modId,
                    Code = "PLUGIN_LOAD_ERROR",
                    Severity = ModDiagSeverity.Quarantined,
                    FilePath = dllPath,
                    Line = 0,
                    Message = $"Tier 3 DLL 加载失败已隔离: {ex.GetType().Name}: {ex.Message}"
                };
                return false;
            }
        }
    }

    // ==================== 3-Phase Mod Catalog Baker ====================

    public sealed class ModBakeResult
    {
        public string ModsRootDir;
        public string EffectiveDumpPath;
        public bool AllowUnsafeTier3Dlls;
        public ulong ModSetHash;
        public readonly List<ScannedModEntry> ScannedMods = new List<ScannedModEntry>();
        public readonly List<ModManifest> ResolvedLoadOrder = new List<ModManifest>();
        public readonly List<string> QuarantinedModIds = new List<string>();
        public readonly Dictionary<string, EffectiveUnitDef> UnitsById = new Dictionary<string, EffectiveUnitDef>(StringComparer.Ordinal);
        public readonly List<EffectiveUnitDef> UnitList = new List<EffectiveUnitDef>();
        public readonly List<ModSandboxVm.LoadedModScriptRuntime> ScriptRuntimes = new List<ModSandboxVm.LoadedModScriptRuntime>();
        public readonly List<LoadedTier3PluginEntry> Tier3Plugins = new List<LoadedTier3PluginEntry>();
        public readonly List<ModDiagnostic> Diagnostics = new List<ModDiagnostic>();
        public long LastBakeMicroseconds;

        public EffectiveUnitDef GetUnit(string id) => UnitsById.TryGetValue(id, out var d) ? d : null;
    }

    public static class ModCatalogBaker
    {
        public static List<ScannedModEntry> ScanModsDirectory(string modsRootDir)
        {
            var result = new List<ScannedModEntry>();
            if (string.IsNullOrEmpty(modsRootDir) || !Directory.Exists(modsRootDir))
                return result;

            string[] dirs = Directory.GetDirectories(modsRootDir);
            Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);

            for (int d = 0; d < dirs.Length; d++)
            {
                string dir = dirs[d];
                string folderName = Path.GetFileName(dir);
                if (string.IsNullOrEmpty(folderName) || folderName.StartsWith("_") || folderName.StartsWith("."))
                    continue;

                string manifestPath = Path.Combine(dir, "mod.json");
                if (!File.Exists(manifestPath)) continue;

                var scanned = new ScannedModEntry
                {
                    ModId = folderName,
                    FolderPath = dir,
                    ManifestPath = manifestPath
                };

                try
                {
                    string jsonText = File.ReadAllText(manifestPath, Encoding.UTF8);
                    var root = MiniJson.Parse(jsonText) as Dictionary<string, object>;
                    if (root == null) throw new ModJsonParseException("Root of mod.json must be JSON object", 1, 1);
                    scanned.Manifest = ParseManifest(root, folderName, dir, manifestPath);
                    scanned.ModId = scanned.Manifest.Id;
                }
                catch (ModJsonParseException jex)
                {
                    scanned.ParseFailed = true;
                    scanned.ParseDiagnostic = new ModDiagnostic
                    {
                        ModId = folderName,
                        Code = "PARSE_ERROR",
                        Severity = ModDiagSeverity.Quarantined,
                        FilePath = manifestPath,
                        Line = jex.Line,
                        Message = $"mod.json 语法错误已隔离: {jex.Message}"
                    };
                }
                catch (Exception ex)
                {
                    scanned.ParseFailed = true;
                    scanned.ParseDiagnostic = new ModDiagnostic
                    {
                        ModId = folderName,
                        Code = "MANIFEST_ERROR",
                        Severity = ModDiagSeverity.Quarantined,
                        FilePath = manifestPath,
                        Line = 1,
                        Message = $"mod.json 读取异常已隔离: {ex.Message}"
                    };
                }
                result.Add(scanned);
            }
            return result;
        }

        private static string GetStr(Dictionary<string, object> d, string k, string def = "")
        {
            if (d != null && d.TryGetValue(k, out object v) && v != null) return v.ToString();
            return def;
        }

        private static int GetInt(Dictionary<string, object> d, string k, int def = 0)
        {
            if (d != null && d.TryGetValue(k, out object v) && v != null)
            {
                if (v is long l) return (int)l;
                if (int.TryParse(v.ToString(), out int r)) return r;
            }
            return def;
        }

        private static bool GetBool(Dictionary<string, object> d, string k, bool def = false)
        {
            if (d != null && d.TryGetValue(k, out object v) && v is bool b) return b;
            return def;
        }

        private static ModManifest ParseManifest(Dictionary<string, object> root, string folderName, string dir, string manifestPath)
        {
            var m = new ModManifest
            {
                Id = GetStr(root, "id", folderName),
                Name = GetStr(root, "name", folderName),
                Version = GetStr(root, "version", "1.0.0"),
                Author = GetStr(root, "author", "Unknown"),
                Description = GetStr(root, "description", ""),
                FolderPath = dir,
                ManifestPath = manifestPath,
                LoadOrderHint = GetInt(root, "load_order_hint", 100),
                DefaultEnabled = GetBool(root, "default_enabled", true),
                PluginDllRelPath = GetStr(root, "plugin_dll", ""),
                PluginTypeName = GetStr(root, "plugin_type", "")
            };

            int tVal = GetInt(root, "tier", 1);
            if (tVal == 1) m.TierFlags |= ModTierFlags.Tier1DataAssets;
            else if (tVal == 2) m.TierFlags |= ModTierFlags.Tier2Script;
            else if (tVal == 3) m.TierFlags |= ModTierFlags.Tier3NativeDll;

            if (root.TryGetValue("dependencies", out object depObj) && depObj is List<object> depList)
                for (int i = 0; i < depList.Count; i++) if (depList[i] != null) m.Dependencies.Add(depList[i].ToString());

            if (root.TryGetValue("conflicts", out object confObj) && confObj is List<object> confList)
                for (int i = 0; i < confList.Count; i++) if (confList[i] != null) m.Conflicts.Add(confList[i].ToString());

            if (root.TryGetValue("units", out object uObj) && uObj is List<object> uList)
            {
                for (int i = 0; i < uList.Count; i++)
                {
                    if (!(uList[i] is Dictionary<string, object> ud)) continue;
                    var def = new ModUnitAddDef
                    {
                        Id = GetStr(ud, "id", ""),
                        DisplayName = GetStr(ud, "display_name", GetStr(ud, "id", "ModUnit")),
                        Role = GetStr(ud, "role", "GroundTank"),
                        TeamHint = GetInt(ud, "team_hint", 1),
                        MaxHp = GetInt(ud, "max_hp", 500),
                        ArmorMm = GetInt(ud, "armor_mm", 100),
                        Damage = GetInt(ud, "damage", 100),
                        RangeMm = GetInt(ud, "range_mm", 32000),
                        ReloadTicks = GetInt(ud, "reload_ticks", 24),
                        MoveSpeedMmPerSec = GetInt(ud, "move_speed_mm_s", 8000),
                        WeaponName = GetStr(ud, "weapon_name", "ModCannon"),
                        ModelGlbRelPath = GetStr(ud, "model_glb", ""),
                        SkinPngRelPath = GetStr(ud, "skin_png", "")
                    };
                    if (ud.TryGetValue("tags", out object tgObj) && tgObj is List<object> tgList)
                        for (int t = 0; t < tgList.Count; t++) if (tgList[t] != null) def.Tags.Add(tgList[t].ToString());
                    if (!string.IsNullOrEmpty(def.Id)) m.UnitDefs.Add(def);
                }
                if (m.UnitDefs.Count > 0) m.TierFlags |= ModTierFlags.Tier1DataAssets;
            }

            if (root.TryGetValue("patches", out object pObj) && pObj is List<object> pList)
            {
                for (int i = 0; i < pList.Count; i++)
                {
                    if (!(pList[i] is Dictionary<string, object> pd)) continue;
                    m.Patches.Add(new ModPatchOp
                    {
                        Target = GetStr(pd, "target", "*"),
                        TargetTag = GetStr(pd, "target_tag", ""),
                        Field = GetStr(pd, "field", ""),
                        Op = GetStr(pd, "op", "replace"),
                        IntValue = GetInt(pd, "int_value", 0),
                        StrValue = GetStr(pd, "str_value", "")
                    });
                }
                if (m.Patches.Count > 0) m.TierFlags |= ModTierFlags.Tier1DataAssets;
            }

            if (root.TryGetValue("scripts", out object sObj) && sObj is List<object> sList)
            {
                for (int i = 0; i < sList.Count; i++) if (sList[i] != null) m.ScriptRelPaths.Add(sList[i].ToString());
                if (m.ScriptRelPaths.Count > 0) m.TierFlags |= ModTierFlags.Tier2Script;
            }

            if (!string.IsNullOrEmpty(m.PluginDllRelPath))
                m.TierFlags |= ModTierFlags.Tier3NativeDll;

            return m;
        }

        public static ModBakeResult Bake(
            string modsRootDir,
            HashSet<string> enabledModIds,
            bool allowUnsafeTier3Dlls,
            bool writeEffectiveDump = true)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var bake = new ModBakeResult
            {
                ModsRootDir = modsRootDir,
                AllowUnsafeTier3Dlls = allowUnsafeTier3Dlls
            };

            // Seed Base Unit Catalog
            var baseUnits = BaseUnitCatalog.CreateDefault();
            for (int i = 0; i < baseUnits.Count; i++)
            {
                bake.UnitsById[baseUnits[i].Id] = baseUnits[i];
                bake.UnitList.Add(baseUnits[i]);
            }

            // Phase 1: Discover + Filter + Quarantine Parse Errors + Topological Sort
            var scanned = ScanModsDirectory(modsRootDir);
            bake.ScannedMods.AddRange(scanned);

            var candidates = new Dictionary<string, ModManifest>(StringComparer.Ordinal);
            for (int i = 0; i < scanned.Count; i++)
            {
                var sc = scanned[i];
                bool isEnabled = enabledModIds != null ? enabledModIds.Contains(sc.ModId) : sc.DefaultEnabled;
                if (!isEnabled) continue;

                if (sc.ParseFailed)
                {
                    bake.QuarantinedModIds.Add(sc.ModId);
                    bake.Diagnostics.Add(sc.ParseDiagnostic);
                    continue;
                }
                candidates[sc.ModId] = sc.Manifest;
            }

            // Dependency & Conflict validation
            var quarantinedSet = new HashSet<string>(bake.QuarantinedModIds, StringComparer.Ordinal);
            bool removedAny = true;
            while (removedAny)
            {
                removedAny = false;
                var toRemove = new List<(string id, string reason, string code)>();
                foreach (var kv in candidates)
                {
                    var m = kv.Value;
                    for (int i = 0; i < m.Dependencies.Count; i++)
                    {
                        string dep = m.Dependencies[i];
                        if (!candidates.ContainsKey(dep))
                        {
                            toRemove.Add((m.Id, $"缺少依赖前置 MOD '{dep}'，已隔离", "MISSING_DEPENDENCY"));
                            break;
                        }
                    }
                    for (int i = 0; i < m.Conflicts.Count; i++)
                    {
                        string cf = m.Conflicts[i];
                        if (candidates.ContainsKey(cf))
                        {
                            toRemove.Add((m.Id, $"与已启用 MOD '{cf}' 声明互斥冲突", "CONFLICT_MOD"));
                            break;
                        }
                    }
                }
                for (int i = 0; i < toRemove.Count; i++)
                {
                    candidates.Remove(toRemove[i].id);
                    if (quarantinedSet.Add(toRemove[i].id))
                    {
                        bake.QuarantinedModIds.Add(toRemove[i].id);
                        bake.Diagnostics.Add(new ModDiagnostic
                        {
                            ModId = toRemove[i].id,
                            Code = toRemove[i].code,
                            Severity = ModDiagSeverity.Quarantined,
                            FilePath = "",
                            Line = 0,
                            Message = toRemove[i].reason
                        });
                    }
                    removedAny = true;
                }
            }

            // Kahn's Topological Sort with deterministic priority (LoadOrderHint, Id)
            var inDegree = new Dictionary<string, int>(StringComparer.Ordinal);
            var dependents = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var kv in candidates)
            {
                inDegree[kv.Key] = 0;
                dependents[kv.Key] = new List<string>();
            }
            foreach (var kv in candidates)
            {
                foreach (string dep in kv.Value.Dependencies)
                {
                    inDegree[kv.Key]++;
                    dependents[dep].Add(kv.Key);
                }
            }

            var ready = new List<ModManifest>();
            foreach (var kv in candidates)
                if (inDegree[kv.Key] == 0) ready.Add(kv.Value);

            Comparison<ModManifest> modCmp = (a, b) =>
            {
                int c = a.LoadOrderHint.CompareTo(b.LoadOrderHint);
                return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
            };
            ready.Sort(modCmp);

            var sorted = new List<ModManifest>(candidates.Count);
            while (ready.Count > 0)
            {
                ModManifest cur = ready[0];
                ready.RemoveAt(0);
                sorted.Add(cur);
                var nexts = dependents[cur.Id];
                for (int i = 0; i < nexts.Count; i++)
                {
                    string nid = nexts[i];
                    inDegree[nid]--;
                    if (inDegree[nid] == 0)
                    {
                        ready.Add(candidates[nid]);
                        ready.Sort(modCmp);
                    }
                }
            }

            if (sorted.Count < candidates.Count)
            {
                foreach (var kv in candidates)
                {
                    if (inDegree[kv.Key] > 0 && quarantinedSet.Add(kv.Key))
                    {
                        bake.QuarantinedModIds.Add(kv.Key);
                        bake.Diagnostics.Add(new ModDiagnostic
                        {
                            ModId = kv.Key,
                            Code = "DEP_CYCLE",
                            Severity = ModDiagSeverity.Quarantined,
                            FilePath = kv.Value.ManifestPath,
                            Line = 1,
                            Message = $"检测到循环依赖，已在拓扑排序阶段隔离 MOD '{kv.Key}'"
                        });
                    }
                }
            }

            // Phase 2 & 3: Apply UnitDefs, Patches, Validate Assets, Compile Tier 2 Scripts, Load Tier 3 DLLs
            var rawHashData = new List<string>(32);

            for (int mi = 0; mi < sorted.Count; mi++)
            {
                ModManifest mod = sorted[mi];
                bool modQuarantined = false;

                // Tier 2 script validation first so hostile script mods do not half-apply state
                ModSandboxVm.LoadedModScriptRuntime scriptRt = null;
                if (mod.ScriptRelPaths.Count > 0)
                {
                    scriptRt = new ModSandboxVm.LoadedModScriptRuntime { ModId = mod.Id };
                    for (int si = 0; si < mod.ScriptRelPaths.Count; si++)
                    {
                        string spath = Path.GetFullPath(Path.Combine(mod.FolderPath, mod.ScriptRelPaths[si]));
                        if (!File.Exists(spath))
                        {
                            bake.Diagnostics.Add(new ModDiagnostic
                            {
                                ModId = mod.Id,
                                Code = "SCRIPT_MISSING",
                                Severity = ModDiagSeverity.Quarantined,
                                FilePath = spath,
                                Line = 0,
                                Message = $"缺少脚本文件: {mod.ScriptRelPaths[si]}"
                            });
                            modQuarantined = true;
                            break;
                        }
                        string src = File.ReadAllText(spath, Encoding.UTF8);
                        if (!ModSandboxVm.Compile(mod.Id, spath, src, out var prog, out var cdiag))
                        {
                            bake.Diagnostics.Add(cdiag);
                            modQuarantined = true;
                            break;
                        }
                        scriptRt.Programs.Add(prog);
                        rawHashData.Add($"SCRIPT:{mod.Id}:{mod.ScriptRelPaths[si]}:{src}");
                    }
                }

                if (modQuarantined)
                {
                    if (quarantinedSet.Add(mod.Id)) bake.QuarantinedModIds.Add(mod.Id);
                    continue;
                }

                // Tier 3 DLL Check
                if (!string.IsNullOrEmpty(mod.PluginDllRelPath))
                {
                    string dllPath = Path.GetFullPath(Path.Combine(mod.FolderPath, mod.PluginDllRelPath));
                    if (!allowUnsafeTier3Dlls)
                    {
                        bake.Diagnostics.Add(new ModDiagnostic
                        {
                            ModId = mod.Id,
                            Code = "TIER3_GATE_LOCKED",
                            Severity = ModDiagSeverity.SecurityBlocked,
                            FilePath = dllPath,
                            Line = 0,
                            Message = "Tier 3 安全门禁未开启（需玩家显式勾选允许加载原生 C# DLL）"
                        });
                    }
                    else
                    {
                        if (Tier3PluginHost.LoadFromDiskBytes(mod.Id, dllPath, mod.PluginTypeName, out var plugEntry, out var pDiag))
                        {
                            bake.Tier3Plugins.Add(plugEntry);
                            bake.Diagnostics.Add(pDiag);
                            rawHashData.Add($"DLL:{mod.Id}:{plugEntry.Sha256Hex}");
                        }
                        else
                        {
                            bake.Diagnostics.Add(pDiag);
                            if (quarantinedSet.Add(mod.Id)) bake.QuarantinedModIds.Add(mod.Id);
                            continue;
                        }
                    }
                }

                bake.ResolvedLoadOrder.Add(mod);
                if (scriptRt != null) bake.ScriptRuntimes.Add(scriptRt);

                // Tier 1 New Units
                for (int ui = 0; ui < mod.UnitDefs.Count; ui++)
                {
                    ModUnitAddDef ud = mod.UnitDefs[ui];
                    string glbFull = string.IsNullOrEmpty(ud.ModelGlbRelPath) ? "" : Path.GetFullPath(Path.Combine(mod.FolderPath, ud.ModelGlbRelPath));
                    string pngFull = string.IsNullOrEmpty(ud.SkinPngRelPath) ? "" : Path.GetFullPath(Path.Combine(mod.FolderPath, ud.SkinPngRelPath));
                    bool missingGlb = false;

                    if (!string.IsNullOrEmpty(glbFull) && !File.Exists(glbFull))
                    {
                        missingGlb = true;
                        bake.Diagnostics.Add(new ModDiagnostic
                        {
                            ModId = mod.Id,
                            Code = "ASSET_MISSING",
                            Severity = ModDiagSeverity.Warning,
                            FilePath = glbFull,
                            Line = 0,
                            Message = $"单位 '{ud.Id}' 引用的模型缺失: {ud.ModelGlbRelPath}，已自动回退至安全占位网格"
                        });
                    }
                    if (!string.IsNullOrEmpty(pngFull) && !File.Exists(pngFull))
                    {
                        bake.Diagnostics.Add(new ModDiagnostic
                        {
                            ModId = mod.Id,
                            Code = "ASSET_MISSING",
                            Severity = ModDiagSeverity.Warning,
                            FilePath = pngFull,
                            Line = 0,
                            Message = $"单位 '{ud.Id}' 引用的贴图缺失: {ud.SkinPngRelPath}，将使用默认材质"
                        });
                        pngFull = "";
                    }

                    var eff = new EffectiveUnitDef
                    {
                        Id = ud.Id,
                        DisplayName = ud.DisplayName,
                        Role = ud.Role,
                        TeamHint = ud.TeamHint,
                        MaxHp = ud.MaxHp,
                        ArmorMm = ud.ArmorMm,
                        Damage = ud.Damage,
                        RangeMm = ud.RangeMm,
                        ReloadTicks = ud.ReloadTicks,
                        MoveSpeedMmPerSec = ud.MoveSpeedMmPerSec,
                        WeaponName = ud.WeaponName,
                        ModelGlbPath = missingGlb ? "" : glbFull,
                        SkinPngPath = pngFull,
                        ModelMissingFallback = missingGlb
                    };
                    eff.Tags.AddRange(ud.Tags);
                    eff.InitBaseProvenance(mod.Id);

                    if (bake.UnitsById.TryGetValue(eff.Id, out var existing))
                    {
                        int oldIdx = bake.UnitList.IndexOf(existing);
                        if (oldIdx >= 0) bake.UnitList[oldIdx] = eff;
                    }
                    else
                    {
                        bake.UnitList.Add(eff);
                    }
                    bake.UnitsById[eff.Id] = eff;
                }

                // Tier 1 Patches (wildcard & target_tag)
                for (int pi = 0; pi < mod.Patches.Count; pi++)
                {
                    ModPatchOp op = mod.Patches[pi];
                    for (int ui = 0; ui < bake.UnitList.Count; ui++)
                    {
                        EffectiveUnitDef u = bake.UnitList[ui];
                        if (!MatchesWildcard(u.Id, op.Target)) continue;
                        if (!string.IsNullOrEmpty(op.TargetTag) && !u.HasTag(op.TargetTag)) continue;
                        ApplyPatchOp(u, mod, op, bake.Diagnostics);
                    }
                }
            }

            // Compute deterministic 64-bit FNV-1a ModSetHash
            bake.ModSetHash = ComputeModSetHash(bake, rawHashData);

            // Dump effective_dump.json
            if (writeEffectiveDump && !string.IsNullOrEmpty(modsRootDir))
            {
                try
                {
                    string bakedDir = Path.Combine(modsRootDir, "_baked");
                    Directory.CreateDirectory(bakedDir);
                    string dumpPath = Path.Combine(bakedDir, "effective_dump.json");
                    File.WriteAllText(dumpPath, BuildEffectiveDumpJson(bake), new UTF8Encoding(false));
                    bake.EffectiveDumpPath = dumpPath;
                }
                catch { }
            }

            sw.Stop();
            bake.LastBakeMicroseconds = (sw.ElapsedTicks * 1_000_000L) / Math.Max(1L, System.Diagnostics.Stopwatch.Frequency);
            return bake;
        }

        public static bool VerifyLockstepModHandshake(ModBakeResult hostBake, ModBakeResult clientBake, out string reason)
        {
            if (hostBake == null || clientBake == null)
            {
                reason = "Bake result missing";
                return false;
            }
            if (hostBake.AllowUnsafeTier3Dlls != clientBake.AllowUnsafeTier3Dlls)
            {
                reason = $"Tier3安全门禁开关不一致 (Host={hostBake.AllowUnsafeTier3Dlls}, Client={clientBake.AllowUnsafeTier3Dlls})";
                return false;
            }
            if (hostBake.ModSetHash != clientBake.ModSetHash)
            {
                reason = $"ModSetHash mismatch (Host=0x{hostBake.ModSetHash:X16}, Client=0x{clientBake.ModSetHash:X16})";
                return false;
            }
            if (hostBake.ResolvedLoadOrder.Count != clientBake.ResolvedLoadOrder.Count)
            {
                reason = $"Active mod count mismatch ({hostBake.ResolvedLoadOrder.Count} vs {clientBake.ResolvedLoadOrder.Count})";
                return false;
            }
            for (int i = 0; i < hostBake.ResolvedLoadOrder.Count; i++)
            {
                var hm = hostBake.ResolvedLoadOrder[i];
                var cm = clientBake.ResolvedLoadOrder[i];
                if (!string.Equals(hm.Id, cm.Id, StringComparison.Ordinal) || !string.Equals(hm.Version, cm.Version, StringComparison.Ordinal))
                {
                    reason = $"Mod order/version mismatch at #{i}: {hm.Id}@{hm.Version} vs {cm.Id}@{cm.Version}";
                    return false;
                }
            }
            reason = $"握手一致 (Hash=0x{hostBake.ModSetHash:X16}, Active={hostBake.ResolvedLoadOrder.Count})";
            return true;
        }

        private static bool MatchesWildcard(string text, string pattern)
        {
            if (string.IsNullOrEmpty(pattern) || pattern == "*") return true;
            if (pattern.EndsWith("*"))
            {
                string prefix = pattern.Substring(0, pattern.Length - 1);
                return text.StartsWith(prefix, StringComparison.Ordinal);
            }
            if (pattern.StartsWith("*"))
            {
                string suffix = pattern.Substring(1);
                return text.EndsWith(suffix, StringComparison.Ordinal);
            }
            return string.Equals(text, pattern, StringComparison.Ordinal);
        }

        private static void ApplyPatchOp(EffectiveUnitDef u, ModManifest mod, ModPatchOp op, List<ModDiagnostic> diags)
        {
            switch (op.Field)
            {
                case "max_hp":
                    u.MaxHp = Math.Max(1, ApplyIntOp(u.MaxHp, op.Op, op.IntValue));
                    u.RecordStep("max_hp", mod.Id, op.Op, op.IntValue.ToString(), u.MaxHp.ToString());
                    break;
                case "armor_mm":
                    u.ArmorMm = Math.Max(0, ApplyIntOp(u.ArmorMm, op.Op, op.IntValue));
                    u.RecordStep("armor_mm", mod.Id, op.Op, op.IntValue.ToString(), u.ArmorMm.ToString());
                    break;
                case "damage":
                    u.Damage = Math.Max(1, ApplyIntOp(u.Damage, op.Op, op.IntValue));
                    u.RecordStep("damage", mod.Id, op.Op, op.IntValue.ToString(), u.Damage.ToString());
                    break;
                case "range_mm":
                    u.RangeMm = Math.Max(2000, ApplyIntOp(u.RangeMm, op.Op, op.IntValue));
                    u.RecordStep("range_mm", mod.Id, op.Op, op.IntValue.ToString(), u.RangeMm.ToString());
                    break;
                case "reload_ticks":
                    u.ReloadTicks = Math.Max(4, ApplyIntOp(u.ReloadTicks, op.Op, op.IntValue));
                    u.RecordStep("reload_ticks", mod.Id, op.Op, op.IntValue.ToString(), u.ReloadTicks.ToString());
                    break;
                case "move_speed_mm_s":
                    u.MoveSpeedMmPerSec = Math.Max(1000, ApplyIntOp(u.MoveSpeedMmPerSec, op.Op, op.IntValue));
                    u.RecordStep("move_speed_mm_s", mod.Id, op.Op, op.IntValue.ToString(), u.MoveSpeedMmPerSec.ToString());
                    break;
                case "weapon_name":
                    u.WeaponName = op.StrValue ?? u.WeaponName;
                    u.RecordStep("weapon_name", mod.Id, op.Op, u.WeaponName, u.WeaponName);
                    break;
                case "skin_png":
                    {
                        string p = string.IsNullOrEmpty(op.StrValue) ? "" : Path.GetFullPath(Path.Combine(mod.FolderPath, op.StrValue));
                        if (!string.IsNullOrEmpty(p) && File.Exists(p))
                        {
                            u.SkinPngPath = p;
                            u.RecordStep("skin_png", mod.Id, op.Op, op.StrValue, Path.GetFileName(p));
                        }
                        else
                        {
                            diags.Add(new ModDiagnostic
                            {
                                ModId = mod.Id,
                                Code = "ASSET_MISSING",
                                Severity = ModDiagSeverity.Warning,
                                FilePath = p,
                                Line = 0,
                                Message = $"补丁引用的贴图缺失: {op.StrValue}"
                            });
                        }
                        break;
                    }
                case "tags":
                    if (op.Op == "add_tag" && !string.IsNullOrEmpty(op.StrValue) && !u.HasTag(op.StrValue))
                    {
                        u.Tags.Add(op.StrValue);
                        u.RecordStep("tags", mod.Id, "add_tag", op.StrValue, string.Join(",", u.Tags));
                    }
                    break;
            }
        }

        private static int ApplyIntOp(int cur, string op, int val)
        {
            if (op == "replace") return val;
            if (op == "add") return cur + val;
            if (op == "mul") return (int)((long)cur * val / 1000L);
            return cur;
        }

        private static ulong ComputeModSetHash(ModBakeResult bake, List<string> extraItems)
        {
            const ulong OffsetBasis = 14695981039346656037UL;
            const ulong Prime = 1099511628211UL;
            ulong h = OffsetBasis;

            void FeedStr(string s)
            {
                if (s == null) return;
                for (int i = 0; i < s.Length; i++)
                {
                    h ^= (byte)(s[i] & 0xFF);
                    h *= Prime;
                    h ^= (byte)((s[i] >> 8) & 0xFF);
                    h *= Prime;
                }
                h ^= 0x1F;
                h *= Prime;
            }
            void FeedInt(int v)
            {
                unchecked
                {
                    uint u = (uint)v;
                    h ^= (u & 0xFF); h *= Prime;
                    h ^= ((u >> 8) & 0xFF); h *= Prime;
                    h ^= ((u >> 16) & 0xFF); h *= Prime;
                    h ^= ((u >> 24) & 0xFF); h *= Prime;
                }
            }

            FeedInt(bake.AllowUnsafeTier3Dlls ? 1 : 0);
            for (int i = 0; i < bake.ResolvedLoadOrder.Count; i++)
            {
                FeedStr(bake.ResolvedLoadOrder[i].Id);
                FeedStr(bake.ResolvedLoadOrder[i].Version);
            }
            for (int i = 0; i < bake.UnitList.Count; i++)
            {
                var u = bake.UnitList[i];
                FeedStr(u.Id);
                FeedInt(u.MaxHp);
                FeedInt(u.ArmorMm);
                FeedInt(u.Damage);
                FeedInt(u.RangeMm);
                FeedInt(u.ReloadTicks);
                FeedInt(u.MoveSpeedMmPerSec);
                FeedStr(u.WeaponName);
                for (int t = 0; t < u.Tags.Count; t++) FeedStr(u.Tags[t]);
            }
            for (int i = 0; i < extraItems.Count; i++)
                FeedStr(extraItems[i]);
            return h;
        }

        private static string BuildEffectiveDumpJson(ModBakeResult bake)
        {
            var root = new Dictionary<string, object>();
            root["mod_set_hash"] = $"0x{bake.ModSetHash:X16}";
            root["allow_unsafe_tier3_dlls"] = bake.AllowUnsafeTier3Dlls;

            var loadOrder = new List<object>();
            for (int i = 0; i < bake.ResolvedLoadOrder.Count; i++)
                loadOrder.Add($"{bake.ResolvedLoadOrder[i].Id}@{bake.ResolvedLoadOrder[i].Version}");
            root["load_order"] = loadOrder;

            var unitsObj = new Dictionary<string, object>();
            for (int i = 0; i < bake.UnitList.Count; i++)
            {
                var u = bake.UnitList[i];
                var uDict = new Dictionary<string, object>
                {
                    ["display_name"] = u.DisplayName,
                    ["role"] = u.Role,
                    ["max_hp"] = (long)u.MaxHp,
                    ["armor_mm"] = (long)u.ArmorMm,
                    ["damage"] = (long)u.Damage,
                    ["range_mm"] = (long)u.RangeMm,
                    ["reload_ticks"] = (long)u.ReloadTicks,
                    ["move_speed_mm_s"] = (long)u.MoveSpeedMmPerSec,
                    ["weapon_name"] = u.WeaponName,
                    ["model_glb"] = string.IsNullOrEmpty(u.ModelGlbPath) ? "(builtin)" : Path.GetFileName(u.ModelGlbPath),
                    ["skin_png"] = string.IsNullOrEmpty(u.SkinPngPath) ? "(default)" : Path.GetFileName(u.SkinPngPath)
                };
                var tags = new List<object>();
                for (int t = 0; t < u.Tags.Count; t++) tags.Add(u.Tags[t]);
                uDict["tags"] = tags;

                var prov = new Dictionary<string, object>();
                foreach (var kv in u.Provenance)
                {
                    var steps = new List<object>();
                    for (int s = 0; s < kv.Value.Steps.Count; s++)
                    {
                        var st = kv.Value.Steps[s];
                        steps.Add($"{st.ModId}:{st.Op}({st.RawValue})={st.ResultValue}");
                    }
                    prov[kv.Key] = steps;
                }
                uDict["provenance"] = prov;
                unitsObj[u.Id] = uDict;
            }
            root["units"] = unitsObj;

            var diagList = new List<object>();
            for (int i = 0; i < bake.Diagnostics.Count; i++)
            {
                var d = bake.Diagnostics[i];
                diagList.Add($"[{d.Severity}] {d.ModId} {d.Code} (L{d.Line}): {d.Message}");
            }
            root["diagnostics"] = diagList;

            return MiniJson.FormatIndented(root);
        }
    }

    // ==================== Deterministic 20 Hz Mod Battle Simulation ====================

    public enum ModFxKind : byte
    {
        ShellTracer = 0,
        EmpRing = 1,
        VampPulse = 2,
        OrbitalBeam = 3,
        HitSpark = 4,
        UnitDestroyed = 5
    }

    public struct ModBattleFxEvent
    {
        public ModFxKind Kind;
        public int XMm;
        public int YMm;
        public int ZMm;
        public int TargetXMm;
        public int TargetZMm;
        public int RadiusMm;
        public int Team;
    }

    public struct ModSimUnit
    {
        public int Index;
        public string DefId;
        public int Team; // 1 = Blue, 2 = Red
        public int Alive;
        public int PosXMm;
        public int PosYMm;
        public int PosZMm;
        public int FacingMilliRad;
        public int Hp;
        public int MaxHp;
        public int Shield;
        public int Damage;
        public int RangeMm;
        public int ReloadTicks;
        public int ReloadCd;
        public int MoveSpeedMmPerSec;
        public int SlowPermille;
        public int SlowTicksRemaining;
        public bool IsAirRecon;
        public bool ModelMissingFallback;
    }

    public sealed class ModBattleWorld : IModBattleHost, ModSandboxVm.IVmHostCallback
    {
        public readonly ModBakeResult Bake;
        public readonly List<ModSimUnit> Units = new List<ModSimUnit>(64);
        public readonly List<ModBattleFxEvent> FxEvents = new List<ModBattleFxEvent>(128);
        public readonly List<string> RuntimeLogs = new List<string>(32);
        public int CurrentTick { get; private set; }
        public ulong LastStateHash { get; private set; }
        public long TotalEmpSlowsApplied { get; private set; }
        public long TotalVampShieldsGained { get; private set; }
        public long TotalOrbitalDamageDealt { get; private set; }

        public int UnitCount => Units.Count;

        public ModBattleWorld(ModBakeResult bake, ModScenarioId scenario = ModScenarioId.Tier3OrbitalBeaconDll)
        {
            Bake = bake;
            SetupScenario(scenario);
            InitTier3Plugins();
            LastStateHash = ComputeStateHash();
        }

        private void InitTier3Plugins()
        {
            if (Bake == null) return;
            for (int i = 0; i < Bake.Tier3Plugins.Count; i++)
            {
                var p = Bake.Tier3Plugins[i];
                if (p.IsQuarantined || p.Instance == null) continue;
                try
                {
                    p.Instance.OnInit(this);
                    p.InitializedForWorld = true;
                }
                catch (Exception ex)
                {
                    QuarantinePlugin(p, ex);
                }
            }
        }

        private void QuarantinePlugin(LoadedTier3PluginEntry p, Exception ex)
        {
            p.IsQuarantined = true;
            p.FaultCount++;
            p.QuarantineReason = $"{ex.GetType().Name}: {ex.Message}";
            if (!Bake.QuarantinedModIds.Contains(p.ModId))
                Bake.QuarantinedModIds.Add(p.ModId);
            Bake.Diagnostics.Add(new ModDiagnostic
            {
                ModId = p.ModId,
                Code = "PLUGIN_RUNTIME_FAULT",
                Severity = ModDiagSeverity.Quarantined,
                FilePath = p.DllPath,
                Line = 0,
                Message = $"Tier 3 DLL 运行时异常已隔离: {p.QuarantineReason}"
            });
            RuntimeLogs.Add($"[QUARANTINE] Tier3 {p.ModId}: {p.QuarantineReason}");
        }

        private void SetupScenario(ModScenarioId sc)
        {
            Units.Clear();
            // Blue Western Squadron
            SpawnFromDef("PLA_HeavyTank", 1, -24000, -7000, 0);
            SpawnFromDef("PLA_HeavyTank", 1, -24000,  7000, 0);
            SpawnFromDef("PLA_LightIFV",  1, -29000, -13000, 0);
            SpawnFromDef("PLA_LightIFV",  1, -29000,  13000, 0);

            if (Bake != null && Bake.UnitsById.ContainsKey("PLA_NuclearHeavy"))
                SpawnFromDef("PLA_NuclearHeavy", 1, -17000, 0, 0);

            if (Bake != null && Bake.UnitsById.ContainsKey("PLA_SR71_Recon"))
                SpawnFromDef("PLA_SR71_Recon", 1, 14000, 5000, 1570);

            if (Bake != null && Bake.UnitsById.ContainsKey("FAULT_GhostTank"))
                SpawnFromDef("FAULT_GhostTank", 1, -20000, -14500, 0);

            // Red Eastern Armor Formation
            SpawnFromDef("RED_HeavyTank",  2, 18000,  0,     3141);
            SpawnFromDef("RED_HeavyTank",  2, 24000, -9000, 3141);
            SpawnFromDef("RED_HeavyTank",  2, 24000,  9000, 3141);
            SpawnFromDef("RED_ReconScout", 2, 16000, -13000, 3141);
            SpawnFromDef("RED_ReconScout", 2, 16000,  13000, 3141);
        }

        public void SpawnStressScale(int totalUnits)
        {
            Units.Clear();
            CurrentTick = 0;
            for (int i = 0; i < totalUnits; i++)
            {
                int team = (i & 1) == 0 ? 1 : 2;
                int lane = i / 2;
                int x = team == 1 ? -18000 - (lane % 5) * 4000 : 18000 + (lane % 5) * 4000;
                int z = -45000 + (lane / 5) * 4500;
                string defId = team == 1
                    ? (Bake.UnitsById.ContainsKey("PLA_NuclearHeavy") && (i % 4 == 0) ? "PLA_NuclearHeavy" : "PLA_HeavyTank")
                    : "RED_HeavyTank";
                SpawnFromDef(defId, team, x, z, team == 1 ? 0 : 3141);
            }
            LastStateHash = ComputeStateHash();
        }

        public int SpawnFromDef(string defId, int team, int xMm, int zMm, int facingMilliRad)
        {
            EffectiveUnitDef def = Bake?.GetUnit(defId);
            if (def == null)
            {
                def = BaseUnitCatalog.CreateDefault()[team == 1 ? 0 : 2];
            }
            bool isAir = string.Equals(def.Role, "AirRecon", StringComparison.OrdinalIgnoreCase);
            var u = new ModSimUnit
            {
                Index = Units.Count,
                DefId = def.Id,
                Team = team,
                Alive = 1,
                PosXMm = xMm,
                PosYMm = isAir ? 6800 : 0,
                PosZMm = zMm,
                FacingMilliRad = facingMilliRad,
                Hp = def.MaxHp,
                MaxHp = def.MaxHp,
                Shield = 0,
                Damage = def.Damage,
                RangeMm = def.RangeMm,
                ReloadTicks = def.ReloadTicks,
                ReloadCd = (Units.Count * 3) % Math.Max(4, def.ReloadTicks),
                MoveSpeedMmPerSec = def.MoveSpeedMmPerSec,
                IsAirRecon = isAir,
                ModelMissingFallback = def.ModelMissingFallback
            };
            Units.Add(u);
            return u.Index;
        }

        public void Step()
        {
            CurrentTick++;

            // 1. Move & Slow Decay & Attack
            for (int i = 0; i < Units.Count; i++)
            {
                ModSimUnit u = Units[i];
                if (u.Alive == 0) continue;

                if (u.SlowTicksRemaining > 0)
                {
                    u.SlowTicksRemaining--;
                    if (u.SlowTicksRemaining == 0) u.SlowPermille = 0;
                }
                if (u.ReloadCd > 0) u.ReloadCd--;

                int enemyIdx = FindNearestEnemy(i);
                if (u.IsAirRecon)
                {
                    // Smooth deterministic compact oval pass over battlefield center at Y = 6.8m
                    int angIdx = (CurrentTick * 3 + 45 + i * 17) % 360;
                    long rad = angIdx * 314159L / 180000L;
                    Fix32 fAng = Fix32.FromMilli((int)rad);
                    int tx = (int)((long)Fix32.Cos(fAng).Raw * 16000L / Fix32.OneRaw);
                    int tz = (int)((long)Fix32.Sin(fAng).Raw * 9000L / Fix32.OneRaw);
                    int dx = tx - u.PosXMm;
                    int dz = tz - u.PosZMm;
                    u.PosXMm = tx;
                    u.PosZMm = tz;
                    u.FacingMilliRad = (int)((long)Fix32.Atan2(Fix32.FromMilli(dz), Fix32.FromMilli(dx)).Raw * 1000L / Fix32.OneRaw);
                }
                else if (enemyIdx >= 0)
                {
                    ModSimUnit en = Units[enemyIdx];
                    int dx = en.PosXMm - u.PosXMm;
                    int dz = en.PosZMm - u.PosZMm;
                    long distSq = (long)dx * dx + (long)dz * dz;
                    int distMm = (int)IntSqrt((ulong)distSq);
                    u.FacingMilliRad = (int)((long)Fix32.Atan2(Fix32.FromMilli(dz), Fix32.FromMilli(dx)).Raw * 1000L / Fix32.OneRaw);

                    int engageDist = u.RangeMm * 780 / 1000;
                    if (distMm > engageDist && distMm > 1000)
                    {
                        int spdMult = Math.Max(200, 1000 - u.SlowPermille);
                        int stepMm = (int)((long)u.MoveSpeedMmPerSec * 50L * spdMult / (1000L * 1000L));
                        u.PosXMm += (int)((long)dx * stepMm / distMm);
                        u.PosZMm += (int)((long)dz * stepMm / distMm);
                    }

                    if (distMm <= u.RangeMm && u.ReloadCd == 0)
                    {
                        u.ReloadCd = u.ReloadTicks;
                        Units[i] = u;
                        ResolveAttackHit(i, enemyIdx, u.Damage);
                        u = Units[i];
                    }
                }
                Units[i] = u;
            }

            // 2. Tier 2 on_tick hooks
            if (Bake != null)
            {
                for (int s = 0; s < Bake.ScriptRuntimes.Count; s++)
                {
                    var rt = Bake.ScriptRuntimes[s];
                    if (rt.IsQuarantined) continue;
                    ModSandboxVm.ExecuteHook(rt, "on_tick", new long[] { CurrentTick }, this, Bake.Diagnostics);
                    if (rt.IsQuarantined && !Bake.QuarantinedModIds.Contains(rt.ModId))
                        Bake.QuarantinedModIds.Add(rt.ModId);
                }

                // 3. Tier 3 native plugin OnTick
                for (int p = 0; p < Bake.Tier3Plugins.Count; p++)
                {
                    var pe = Bake.Tier3Plugins[p];
                    if (pe.IsQuarantined || pe.Instance == null) continue;
                    try
                    {
                        pe.Instance.OnTick(this);
                    }
                    catch (Exception ex)
                    {
                        QuarantinePlugin(pe, ex);
                    }
                }
            }

            LastStateHash = ComputeStateHash();
        }

        private void ResolveAttackHit(int attackerIdx, int targetIdx, int baseDamage)
        {
            ModSimUnit atk = Units[attackerIdx];
            ModSimUnit tgt = Units[targetIdx];
            if (tgt.Alive == 0) return;

            FxEvents.Add(new ModBattleFxEvent
            {
                Kind = ModFxKind.ShellTracer,
                XMm = atk.PosXMm,
                YMm = atk.PosYMm + 1800,
                ZMm = atk.PosZMm,
                TargetXMm = tgt.PosXMm,
                TargetZMm = tgt.PosZMm,
                RadiusMm = 800,
                Team = atk.Team
            });

            int effDamage = ApplyDamageInternal(targetIdx, baseDamage, atk.DefId);

            if (Bake != null)
            {
                for (int s = 0; s < Bake.ScriptRuntimes.Count; s++)
                {
                    var rt = Bake.ScriptRuntimes[s];
                    if (rt.IsQuarantined) continue;
                    ModSandboxVm.ExecuteHook(rt, "on_hit", new long[] { attackerIdx, targetIdx, effDamage }, this, Bake.Diagnostics);
                    if (!rt.IsQuarantined && Units[targetIdx].Alive == 0)
                        ModSandboxVm.ExecuteHook(rt, "on_kill", new long[] { attackerIdx, targetIdx }, this, Bake.Diagnostics);
                    if (rt.IsQuarantined && !Bake.QuarantinedModIds.Contains(rt.ModId))
                        Bake.QuarantinedModIds.Add(rt.ModId);
                }

                for (int p = 0; p < Bake.Tier3Plugins.Count; p++)
                {
                    var pe = Bake.Tier3Plugins[p];
                    if (pe.IsQuarantined || pe.Instance == null) continue;
                    try
                    {
                        pe.Instance.OnUnitHit(this, attackerIdx, targetIdx, effDamage);
                    }
                    catch (Exception ex)
                    {
                        QuarantinePlugin(pe, ex);
                    }
                }
            }
        }

        private int ApplyDamageInternal(int targetIdx, int rawDmg, string sourceTag)
        {
            if (targetIdx < 0 || targetIdx >= Units.Count) return 0;
            ModSimUnit u = Units[targetIdx];
            if (u.Alive == 0) return 0;

            EffectiveUnitDef def = Bake?.GetUnit(u.DefId);
            int armorRed = def != null ? Math.Min(rawDmg / 2, def.ArmorMm / 4) : 15;
            int dmg = Math.Max(8, rawDmg - armorRed);

            if (u.Shield > 0)
            {
                int absorbed = Math.Min(u.Shield, dmg);
                u.Shield -= absorbed;
                dmg -= absorbed;
            }
            u.Hp -= dmg;
            FxEvents.Add(new ModBattleFxEvent
            {
                Kind = ModFxKind.HitSpark,
                XMm = u.PosXMm,
                YMm = u.PosYMm + 1500,
                ZMm = u.PosZMm,
                RadiusMm = 1200,
                Team = u.Team
            });

            if (u.Hp <= 0)
            {
                u.Hp = 0;
                u.Alive = 0;
                FxEvents.Add(new ModBattleFxEvent
                {
                    Kind = ModFxKind.UnitDestroyed,
                    XMm = u.PosXMm,
                    YMm = u.PosYMm + 1000,
                    ZMm = u.PosZMm,
                    RadiusMm = 3500,
                    Team = u.Team
                });
            }
            Units[targetIdx] = u;
            return dmg;
        }

        public void DrainFxEvents(List<ModBattleFxEvent> dst)
        {
            dst.Clear();
            dst.AddRange(FxEvents);
            FxEvents.Clear();
        }

        public int CountAlive(int team)
        {
            int c = 0;
            for (int i = 0; i < Units.Count; i++)
                if (Units[i].Alive != 0 && Units[i].Team == team) c++;
            return c;
        }

        public ulong ComputeStateHash()
        {
            ulong h = 14695981039346656037UL;
            void Feed(long v)
            {
                unchecked
                {
                    ulong u = (ulong)v;
                    for (int b = 0; b < 8; b++) { h ^= (byte)(u & 0xFF); h *= 1099511628211UL; u >>= 8; }
                }
            }
            Feed(CurrentTick);
            Feed(Units.Count);
            for (int i = 0; i < Units.Count; i++)
            {
                var u = Units[i];
                Feed(u.Alive); Feed(u.PosXMm); Feed(u.PosZMm);
                Feed(u.Hp); Feed(u.Shield); Feed(u.SlowPermille); Feed(u.SlowTicksRemaining); Feed(u.ReloadCd);
            }
            Feed(TotalEmpSlowsApplied);
            Feed(TotalVampShieldsGained);
            Feed(TotalOrbitalDamageDealt);
            return h;
        }

        public byte[] SerializeDeflate()
        {
            using (var ms = new MemoryStream())
            {
                using (var ds = new DeflateStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                using (var bw = new BinaryWriter(ds, Encoding.UTF8, leaveOpen: true))
                {
                    bw.Write(0x4D4F4435); // "MOD5"
                    bw.Write(CurrentTick);
                    bw.Write(TotalEmpSlowsApplied);
                    bw.Write(TotalVampShieldsGained);
                    bw.Write(TotalOrbitalDamageDealt);
                    bw.Write(Units.Count);
                    for (int i = 0; i < Units.Count; i++)
                    {
                        var u = Units[i];
                        bw.Write(u.DefId ?? "");
                        bw.Write(u.Team);
                        bw.Write(u.Alive);
                        bw.Write(u.PosXMm);
                        bw.Write(u.PosYMm);
                        bw.Write(u.PosZMm);
                        bw.Write(u.FacingMilliRad);
                        bw.Write(u.Hp);
                        bw.Write(u.MaxHp);
                        bw.Write(u.Shield);
                        bw.Write(u.Damage);
                        bw.Write(u.RangeMm);
                        bw.Write(u.ReloadTicks);
                        bw.Write(u.ReloadCd);
                        bw.Write(u.MoveSpeedMmPerSec);
                        bw.Write(u.SlowPermille);
                        bw.Write(u.SlowTicksRemaining);
                        bw.Write(u.IsAirRecon);
                        bw.Write(u.ModelMissingFallback);
                    }
                }
                return ms.ToArray();
            }
        }

        public static ModBattleWorld DeserializeDeflate(byte[] bytes, ModBakeResult bake)
        {
            var w = new ModBattleWorld(bake);
            w.Units.Clear();
            using (var ms = new MemoryStream(bytes))
            using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
            using (var br = new BinaryReader(ds, Encoding.UTF8))
            {
                int magic = br.ReadInt32();
                if (magic != 0x4D4F4435) throw new InvalidDataException("Bad ModBattleWorld snapshot magic");
                w.CurrentTick = br.ReadInt32();
                w.TotalEmpSlowsApplied = br.ReadInt64();
                w.TotalVampShieldsGained = br.ReadInt64();
                w.TotalOrbitalDamageDealt = br.ReadInt64();
                int cnt = br.ReadInt32();
                for (int i = 0; i < cnt; i++)
                {
                    w.Units.Add(new ModSimUnit
                    {
                        Index = i,
                        DefId = br.ReadString(),
                        Team = br.ReadInt32(),
                        Alive = br.ReadInt32(),
                        PosXMm = br.ReadInt32(),
                        PosYMm = br.ReadInt32(),
                        PosZMm = br.ReadInt32(),
                        FacingMilliRad = br.ReadInt32(),
                        Hp = br.ReadInt32(),
                        MaxHp = br.ReadInt32(),
                        Shield = br.ReadInt32(),
                        Damage = br.ReadInt32(),
                        RangeMm = br.ReadInt32(),
                        ReloadTicks = br.ReadInt32(),
                        ReloadCd = br.ReadInt32(),
                        MoveSpeedMmPerSec = br.ReadInt32(),
                        SlowPermille = br.ReadInt32(),
                        SlowTicksRemaining = br.ReadInt32(),
                        IsAirRecon = br.ReadBoolean(),
                        ModelMissingFallback = br.ReadBoolean()
                    });
                }
            }
            w.LastStateHash = w.ComputeStateHash();
            return w;
        }

        // --- Host Interface (Shared by Tier 2 VM and Tier 3 Plugins) ---

        public ModUnitSnapshot GetUnitSnapshot(int idx)
        {
            if (idx < 0 || idx >= Units.Count) return default;
            var u = Units[idx];
            return new ModUnitSnapshot
            {
                Index = u.Index,
                DefId = u.DefId,
                Team = u.Team,
                Alive = u.Alive,
                PosXMm = u.PosXMm,
                PosZMm = u.PosZMm,
                Hp = u.Hp,
                MaxHp = u.MaxHp,
                Shield = u.Shield,
                SlowPermille = u.SlowPermille
            };
        }

        public int FindNearestEnemy(int unitIdx)
        {
            if (unitIdx < 0 || unitIdx >= Units.Count) return -1;
            ModSimUnit self = Units[unitIdx];
            int best = -1;
            long bestD = long.MaxValue;
            for (int j = 0; j < Units.Count; j++)
            {
                if (Units[j].Alive == 0 || Units[j].Team == self.Team) continue;
                long dx = Units[j].PosXMm - self.PosXMm;
                long dz = Units[j].PosZMm - self.PosZMm;
                long d = dx * dx + dz * dz;
                if (d < bestD) { bestD = d; best = j; }
            }
            return best;
        }

        public void ApplyDirectDamage(int targetIdx, int damage, string sourceTag)
        {
            int eff = ApplyDamageInternal(targetIdx, damage, sourceTag);
            if (string.Equals(sourceTag, "orbital_strike", StringComparison.Ordinal))
                TotalOrbitalDamageDealt += eff;
        }

        public void ApplySlow(int targetIdx, int slowPermille, int durationTicks)
        {
            if (targetIdx < 0 || targetIdx >= Units.Count) return;
            var u = Units[targetIdx];
            if (u.Alive == 0) return;
            u.SlowPermille = Math.Max(u.SlowPermille, Math.Min(750, slowPermille));
            u.SlowTicksRemaining = Math.Max(u.SlowTicksRemaining, durationTicks);
            Units[targetIdx] = u;
            TotalEmpSlowsApplied++;
        }

        public void AddShield(int targetIdx, int amount)
        {
            if (targetIdx < 0 || targetIdx >= Units.Count || amount <= 0) return;
            var u = Units[targetIdx];
            if (u.Alive == 0) return;
            u.Shield = Math.Min(u.MaxHp, u.Shield + amount);
            Units[targetIdx] = u;
            TotalVampShieldsGained += amount;
        }

        public void HealUnit(int targetIdx, int amount)
        {
            if (targetIdx < 0 || targetIdx >= Units.Count || amount <= 0) return;
            var u = Units[targetIdx];
            if (u.Alive == 0) return;
            u.Hp = Math.Min(u.MaxHp, u.Hp + amount);
            Units[targetIdx] = u;
        }

        public void EmitFx(string fxId, int xMm, int zMm, int radiusMm, int team)
        {
            ModFxKind k = ModFxKind.HitSpark;
            if (fxId == "emp_ring") k = ModFxKind.EmpRing;
            else if (fxId == "vamp_pulse") k = ModFxKind.VampPulse;
            else if (fxId == "orbital_beam") k = ModFxKind.OrbitalBeam;
            FxEvents.Add(new ModBattleFxEvent
            {
                Kind = k,
                XMm = xMm,
                YMm = 300,
                ZMm = zMm,
                RadiusMm = radiusMm,
                Team = team
            });
        }

        public void LogPluginEvent(string message)
        {
            if (RuntimeLogs.Count < 64) RuntimeLogs.Add(message);
        }

        public ModSandboxVm.VmVal InvokeHostApi(string funcName, List<ModSandboxVm.VmVal> args)
        {
            int ArgInt(int i, int def = 0) => i < args.Count ? (int)args[i].Num : def;
            string ArgStr(int i, string def = "") => i < args.Count ? (args[i].Str ?? def) : def;

            switch (funcName)
            {
                case "has_tag":
                    {
                        int u = ArgInt(0, -1);
                        string tag = ArgStr(1);
                        if (u < 0 || u >= Units.Count || Bake == null) return new ModSandboxVm.VmVal(0L);
                        var def = Bake.GetUnit(Units[u].DefId);
                        return new ModSandboxVm.VmVal(def != null && def.HasTag(tag) ? 1L : 0L);
                    }
                case "get_hp":
                    {
                        int u = ArgInt(0, -1);
                        return new ModSandboxVm.VmVal(u >= 0 && u < Units.Count ? Units[u].Hp : 0L);
                    }
                case "get_max_hp":
                    {
                        int u = ArgInt(0, -1);
                        return new ModSandboxVm.VmVal(u >= 0 && u < Units.Count ? Units[u].MaxHp : 0L);
                    }
                case "get_team":
                    {
                        int u = ArgInt(0, -1);
                        return new ModSandboxVm.VmVal(u >= 0 && u < Units.Count ? Units[u].Team : 0L);
                    }
                case "get_dist_mm":
                    {
                        int a = ArgInt(0, -1), b = ArgInt(1, -1);
                        if (a < 0 || a >= Units.Count || b < 0 || b >= Units.Count) return new ModSandboxVm.VmVal(0L);
                        long dx = Units[a].PosXMm - Units[b].PosXMm;
                        long dz = Units[a].PosZMm - Units[b].PosZMm;
                        return new ModSandboxVm.VmVal((long)IntSqrt((ulong)(dx * dx + dz * dz)));
                    }
                case "find_nearest_enemy":
                    return new ModSandboxVm.VmVal(FindNearestEnemy(ArgInt(0, -1)));
                case "apply_slow":
                    ApplySlow(ArgInt(0, -1), ArgInt(1, 300), ArgInt(2, 30));
                    return new ModSandboxVm.VmVal(1L);
                case "damage_unit":
                    ApplyDirectDamage(ArgInt(0, -1), ArgInt(1, 10), "script_dmg");
                    return new ModSandboxVm.VmVal(1L);
                case "heal_unit":
                    HealUnit(ArgInt(0, -1), ArgInt(1, 20));
                    return new ModSandboxVm.VmVal(1L);
                case "add_shield":
                    AddShield(ArgInt(0, -1), ArgInt(1, 20));
                    return new ModSandboxVm.VmVal(1L);
                case "spawn_fx":
                    {
                        int u = ArgInt(0, -1);
                        string fx = ArgStr(1, "emp_ring");
                        if (u >= 0 && u < Units.Count)
                            EmitFx(fx, Units[u].PosXMm, Units[u].PosZMm, fx == "emp_ring" ? 4200 : 3200, Units[u].Team);
                        return new ModSandboxVm.VmVal(1L);
                    }
                case "log_event":
                    LogPluginEvent(ArgStr(0));
                    return new ModSandboxVm.VmVal(1L);
            }
            return new ModSandboxVm.VmVal(0L);
        }

        private static uint IntSqrt(ulong n)
        {
            if (n == 0) return 0;
            ulong x = n, y = (x + 1) >> 1;
            while (y < x) { x = y; y = (x + n / x) >> 1; }
            return (uint)x;
        }
    }
}
