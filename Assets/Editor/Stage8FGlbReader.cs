using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

public static class Stage8FMiniJson
{
    public static object Deserialize(string json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        int idx = 0;
        return ParseValue(json, ref idx);
    }

    static void SkipWs(string s, ref int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
    }

    static object ParseValue(string s, ref int i)
    {
        SkipWs(s, ref i);
        if (i >= s.Length) return null;
        char c = s[i];
        if (c == '{') return ParseObj(s, ref i);
        if (c == '[') return ParseArr(s, ref i);
        if (c == '"') return ParseStr(s, ref i);
        if (c == 't') { i += 4; return true; }
        if (c == 'f') { i += 5; return false; }
        if (c == 'n') { i += 4; return null; }
        return ParseNum(s, ref i);
    }

    static Dictionary<string, object> ParseObj(string s, ref int i)
    {
        var dict = new Dictionary<string, object>(StringComparer.Ordinal);
        i++; // '{'
        while (true)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) break;
            if (s[i] == '}') { i++; break; }
            string key = ParseStr(s, ref i);
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ':') i++;
            object val = ParseValue(s, ref i);
            dict[key] = val;
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ',') i++;
        }
        return dict;
    }

    static List<object> ParseArr(string s, ref int i)
    {
        var list = new List<object>();
        i++; // '['
        while (true)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) break;
            if (s[i] == ']') { i++; break; }
            list.Add(ParseValue(s, ref i));
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ',') i++;
        }
        return list;
    }

    static string ParseStr(string s, ref int i)
    {
        i++; // '"'
        var sb = new StringBuilder();
        while (i < s.Length)
        {
            char c = s[i++];
            if (c == '"') break;
            if (c == '\\' && i < s.Length)
            {
                char esc = s[i++];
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
                        if (i + 4 <= s.Length)
                        {
                            sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16));
                            i += 4;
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
        return sb.ToString();
    }

    static object ParseNum(string s, ref int i)
    {
        int start = i;
        bool isFloat = false;
        while (i < s.Length)
        {
            char c = s[i];
            if ((c >= '0' && c <= '9') || c == '-' || c == '+') { i++; }
            else if (c == '.' || c == 'e' || c == 'E') { isFloat = true; i++; }
            else break;
        }
        string sub = s.Substring(start, i - start);
        if (isFloat)
        {
            if (double.TryParse(sub, NumberStyles.Float, CultureInfo.InvariantCulture, out double dv)) return dv;
        }
        else
        {
            if (long.TryParse(sub, NumberStyles.Integer, CultureInfo.InvariantCulture, out long lv)) return lv;
        }
        return 0.0;
    }

    public static string Serialize(object obj, bool pretty = true)
    {
        var sb = new StringBuilder();
        WriteVal(sb, obj, pretty ? 0 : -1);
        return sb.ToString();
    }

    static void WriteVal(StringBuilder sb, object obj, int indent)
    {
        if (obj == null) { sb.Append("null"); return; }
        if (obj is bool b) { sb.Append(b ? "true" : "false"); return; }
        if (obj is string s) { WriteStr(sb, s); return; }
        if (obj is int iv) { sb.Append(iv.ToString(CultureInfo.InvariantCulture)); return; }
        if (obj is long lv) { sb.Append(lv.ToString(CultureInfo.InvariantCulture)); return; }
        if (obj is float fv) { sb.Append(fv.ToString("0.######", CultureInfo.InvariantCulture)); return; }
        if (obj is double dv) { sb.Append(dv.ToString("0.######", CultureInfo.InvariantCulture)); return; }
        if (obj is IDictionary<string, object> dict)
        {
            sb.Append('{');
            bool first = true;
            foreach (var kv in dict)
            {
                if (!first) sb.Append(',');
                first = false;
                if (indent >= 0) { sb.Append('\n').Append(' ', (indent + 1) * 2); }
                WriteStr(sb, kv.Key);
                sb.Append(indent >= 0 ? ": " : ":");
                WriteVal(sb, kv.Value, indent >= 0 ? indent + 1 : -1);
            }
            if (!first && indent >= 0) sb.Append('\n').Append(' ', indent * 2);
            sb.Append('}');
            return;
        }
        if (obj is System.Collections.IEnumerable arr)
        {
            sb.Append('[');
            bool first = true;
            foreach (var item in arr)
            {
                if (!first) sb.Append(',');
                first = false;
                if (indent >= 0 && (item is IDictionary<string, object> || item is System.Collections.IList))
                    sb.Append('\n').Append(' ', (indent + 1) * 2);
                else if (!first && indent >= 0)
                    sb.Append(' ');
                WriteVal(sb, item, indent >= 0 ? indent + 1 : -1);
            }
            if (!first && indent >= 0 && sb[sb.Length - 1] == '}')
                sb.Append('\n').Append(' ', indent * 2);
            sb.Append(']');
            return;
        }
        WriteStr(sb, obj.ToString());
    }

    static void WriteStr(StringBuilder sb, string s)
    {
        sb.Append('"');
        foreach (char c in s)
        {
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
                    if (c < 32) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }

    public static float AsFloat(object o, float def = 0f) => o is IConvertible c ? Convert.ToSingle(c, CultureInfo.InvariantCulture) : def;
    public static int AsInt(object o, int def = 0) => o is IConvertible c ? Convert.ToInt32(c, CultureInfo.InvariantCulture) : def;
    public static string AsStr(object o, string def = "") => o as string ?? def;
    public static Dictionary<string, object> AsDict(object o) => o as Dictionary<string, object>;
    public static List<object> AsList(object o) => o as List<object>;
    public static Vector3 AsVec3(object o)
    {
        var l = AsList(o);
        if (l == null || l.Count < 3) return Vector3.zero;
        return new Vector3(AsFloat(l[0]), AsFloat(l[1]), AsFloat(l[2]));
    }
    public static Vector3 BlenderPosToUnity(object o)
    {
        var l = AsList(o);
        if (l == null || l.Count < 3) return Vector3.zero;
        return new Vector3(AsFloat(l[0]), AsFloat(l[2]), AsFloat(l[1]));
    }
}

public class Stage8FGlbData
{
    public class PrimitiveData
    {
        public Vector3[] positions;
        public Vector3[] normals;
        public Vector2[] uv0;
        public Color[] color0;
        public Color[] color1;
        public int[] indices;
        public int materialIndex = -1;
        public string materialName = "";
        public bool hasColor0;
        public bool hasColor1;
    }

    public class MeshData
    {
        public string name;
        public List<PrimitiveData> primitives = new List<PrimitiveData>();
    }

    public class NodeData
    {
        public int index;
        public string name;
        public int meshIndex = -1;
        public int parentIndex = -1;
        public List<int> children = new List<int>();
        public Vector3 localPosition = Vector3.zero;
        public Quaternion localRotation = Quaternion.identity;
        public Vector3 localScale = Vector3.one;
        public Vector3 rawGltfPosition = Vector3.zero;
    }

    public class MaterialData
    {
        public string name;
        public Color baseColorLinear = Color.white;
        public float metallic = 0f;
        public float roughness = 0.5f;
        public Color emissiveLinear = Color.black;
        public bool isTransparent;
    }

    public List<string> materialNames = new List<string>();
    public List<MaterialData> materials = new List<MaterialData>();
    public List<MeshData> meshes = new List<MeshData>();
    public List<NodeData> nodes = new List<NodeData>();

    public static Stage8FGlbData Load(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length < 20) throw new InvalidDataException($"Invalid GLB: {path}");
        uint magic = BitConverter.ToUInt32(bytes, 0);
        if (magic != 0x46546C67) throw new InvalidDataException($"Not binary glTF: {path}");

        int pos = 12;
        string jsonStr = null;
        byte[] binChunk = null;
        while (pos + 8 <= bytes.Length)
        {
            uint chunkLen = BitConverter.ToUInt32(bytes, pos);
            uint chunkType = BitConverter.ToUInt32(bytes, pos + 4);
            pos += 8;
            if (chunkType == 0x4E4F534A) // JSON
                jsonStr = Encoding.UTF8.GetString(bytes, pos, (int)chunkLen);
            else if (chunkType == 0x004E4942) // BIN
            {
                binChunk = new byte[chunkLen];
                Buffer.BlockCopy(bytes, pos, binChunk, 0, (int)chunkLen);
            }
            pos += (int)chunkLen;
        }

        var root = Stage8FMiniJson.AsDict(Stage8FMiniJson.Deserialize(jsonStr));
        var bufferViews = Stage8FMiniJson.AsList(root["bufferViews"]);
        var accessors = Stage8FMiniJson.AsList(root["accessors"]);
        var gltfMaterials = root.TryGetValue("materials", out var matsObj) ? Stage8FMiniJson.AsList(matsObj) : new List<object>();
        var gltfMeshes = root.TryGetValue("meshes", out var meshesObj) ? Stage8FMiniJson.AsList(meshesObj) : new List<object>();
        var gltfNodes = root.TryGetValue("nodes", out var nodesObj) ? Stage8FMiniJson.AsList(nodesObj) : new List<object>();

        var data = new Stage8FGlbData();
        foreach (var mObj in gltfMaterials)
        {
            var md = Stage8FMiniJson.AsDict(mObj);
            string mName = md != null && md.TryGetValue("name", out var n) ? Stage8FMiniJson.AsStr(n, "DefaultMat") : "DefaultMat";
            data.materialNames.Add(mName);

            var matData = new MaterialData { name = mName };
            if (md != null)
            {
                if (md.TryGetValue("pbrMetallicRoughness", out var pbrObj))
                {
                    var pbr = Stage8FMiniJson.AsDict(pbrObj);
                    if (pbr != null)
                    {
                        if (pbr.TryGetValue("baseColorFactor", out var bcObj))
                        {
                            var bcl = Stage8FMiniJson.AsList(bcObj);
                            if (bcl != null && bcl.Count >= 3)
                            {
                                float a = bcl.Count >= 4 ? Stage8FMiniJson.AsFloat(bcl[3], 1f) : 1f;
                                matData.baseColorLinear = new Color(
                                    Stage8FMiniJson.AsFloat(bcl[0], 1f),
                                    Stage8FMiniJson.AsFloat(bcl[1], 1f),
                                    Stage8FMiniJson.AsFloat(bcl[2], 1f),
                                    a);
                            }
                        }
                        if (pbr.TryGetValue("metallicFactor", out var mfObj))
                            matData.metallic = Stage8FMiniJson.AsFloat(mfObj, 0f);
                        if (pbr.TryGetValue("roughnessFactor", out var rfObj))
                            matData.roughness = Stage8FMiniJson.AsFloat(rfObj, 0.5f);
                    }
                }
                if (md.TryGetValue("emissiveFactor", out var emObj))
                {
                    var eml = Stage8FMiniJson.AsList(emObj);
                    if (eml != null && eml.Count >= 3)
                    {
                        matData.emissiveLinear = new Color(
                            Stage8FMiniJson.AsFloat(eml[0], 0f),
                            Stage8FMiniJson.AsFloat(eml[1], 0f),
                            Stage8FMiniJson.AsFloat(eml[2], 0f),
                            1f);
                    }
                }
                string alphaMode = md.TryGetValue("alphaMode", out var amObj) ? Stage8FMiniJson.AsStr(amObj, "OPAQUE") : "OPAQUE";
                matData.isTransparent = string.Equals(alphaMode, "BLEND", StringComparison.OrdinalIgnoreCase) || matData.baseColorLinear.a < 0.95f;
            }
            data.materials.Add(matData);
        }

        for (int mi = 0; mi < gltfMeshes.Count; mi++)
        {
            var mDict = Stage8FMiniJson.AsDict(gltfMeshes[mi]);
            var meshData = new MeshData { name = mDict.TryGetValue("name", out var mn) ? Stage8FMiniJson.AsStr(mn, $"Mesh_{mi}") : $"Mesh_{mi}" };
            var primList = Stage8FMiniJson.AsList(mDict["primitives"]);
            foreach (var pObj in primList)
            {
                var pDict = Stage8FMiniJson.AsDict(pObj);
                var attrs = Stage8FMiniJson.AsDict(pDict["attributes"]);
                var prim = new PrimitiveData();
                prim.materialIndex = pDict.TryGetValue("material", out var matI) ? Stage8FMiniJson.AsInt(matI, -1) : -1;
                prim.materialName = (prim.materialIndex >= 0 && prim.materialIndex < data.materialNames.Count) ? data.materialNames[prim.materialIndex] : "Default";

                int posAcc = Stage8FMiniJson.AsInt(attrs["POSITION"], -1);
                var rawPos = ReadVec3(posAcc, accessors, bufferViews, binChunk);
                prim.positions = new Vector3[rawPos.Length];
                for (int v = 0; v < rawPos.Length; v++)
                    prim.positions[v] = new Vector3(rawPos[v].x, rawPos[v].y, -rawPos[v].z);

                if (attrs.TryGetValue("NORMAL", out var normObj))
                {
                    var rawNorm = ReadVec3(Stage8FMiniJson.AsInt(normObj, -1), accessors, bufferViews, binChunk);
                    prim.normals = new Vector3[rawNorm.Length];
                    for (int v = 0; v < rawNorm.Length; v++)
                        prim.normals[v] = new Vector3(rawNorm[v].x, rawNorm[v].y, -rawNorm[v].z);
                }

                if (attrs.TryGetValue("TEXCOORD_0", out var uvObj))
                {
                    var rawUv = ReadVec2(Stage8FMiniJson.AsInt(uvObj, -1), accessors, bufferViews, binChunk);
                    prim.uv0 = new Vector2[rawUv.Length];
                    for (int v = 0; v < rawUv.Length; v++)
                        prim.uv0[v] = new Vector2(rawUv[v].x, 1.0f - rawUv[v].y);
                }

                if (attrs.TryGetValue("COLOR_0", out var c0Obj))
                {
                    prim.hasColor0 = true;
                    prim.color0 = ReadColor(Stage8FMiniJson.AsInt(c0Obj, -1), accessors, bufferViews, binChunk);
                }

                if (attrs.TryGetValue("COLOR_1", out var c1Obj))
                {
                    prim.hasColor1 = true;
                    prim.color1 = ReadColor(Stage8FMiniJson.AsInt(c1Obj, -1), accessors, bufferViews, binChunk);
                }

                if (pDict.TryGetValue("indices", out var idxObj))
                {
                    var rawIdx = ReadIndices(Stage8FMiniJson.AsInt(idxObj, -1), accessors, bufferViews, binChunk);
                    prim.indices = new int[rawIdx.Length];
                    for (int t = 0; t + 2 < rawIdx.Length; t += 3)
                    {
                        prim.indices[t] = rawIdx[t];
                        prim.indices[t + 1] = rawIdx[t + 2];
                        prim.indices[t + 2] = rawIdx[t + 1];
                    }
                }
                else
                {
                    prim.indices = new int[prim.positions.Length];
                    for (int t = 0; t + 2 < prim.positions.Length; t += 3)
                    {
                        prim.indices[t] = t;
                        prim.indices[t + 1] = t + 2;
                        prim.indices[t + 2] = t + 1;
                    }
                }

                meshData.primitives.Add(prim);
            }
            data.meshes.Add(meshData);
        }

        for (int ni = 0; ni < gltfNodes.Count; ni++)
        {
            var nDict = Stage8FMiniJson.AsDict(gltfNodes[ni]);
            var nd = new NodeData
            {
                index = ni,
                name = nDict.TryGetValue("name", out var nn) ? Stage8FMiniJson.AsStr(nn, $"Node_{ni}") : $"Node_{ni}",
                meshIndex = nDict.TryGetValue("mesh", out var mi) ? Stage8FMiniJson.AsInt(mi, -1) : -1
            };
            if (nDict.TryGetValue("translation", out var tObj))
            {
                var tl = Stage8FMiniJson.AsList(tObj);
                var gp = new Vector3(Stage8FMiniJson.AsFloat(tl[0]), Stage8FMiniJson.AsFloat(tl[1]), Stage8FMiniJson.AsFloat(tl[2]));
                nd.rawGltfPosition = gp;
                nd.localPosition = new Vector3(gp.x, gp.y, -gp.z);
            }
            if (nDict.TryGetValue("rotation", out var rObj))
            {
                var rl = Stage8FMiniJson.AsList(rObj);
                // RH (x, y, z, w) mirrored across Z => (-x, -y, z, w)
                nd.localRotation = new Quaternion(
                    -Stage8FMiniJson.AsFloat(rl[0]),
                    -Stage8FMiniJson.AsFloat(rl[1]),
                    Stage8FMiniJson.AsFloat(rl[2]),
                    Stage8FMiniJson.AsFloat(rl[3]));
            }
            if (nDict.TryGetValue("scale", out var sObj))
            {
                var sl = Stage8FMiniJson.AsList(sObj);
                nd.localScale = new Vector3(Stage8FMiniJson.AsFloat(sl[0], 1f), Stage8FMiniJson.AsFloat(sl[1], 1f), Stage8FMiniJson.AsFloat(sl[2], 1f));
            }
            if (nDict.TryGetValue("children", out var cObj))
            {
                foreach (var ch in Stage8FMiniJson.AsList(cObj))
                    nd.children.Add(Stage8FMiniJson.AsInt(ch, -1));
            }
            data.nodes.Add(nd);
        }

        foreach (var nd in data.nodes)
            foreach (int ch in nd.children)
                if (ch >= 0 && ch < data.nodes.Count)
                    data.nodes[ch].parentIndex = nd.index;

        return data;
    }

    static void GetAccessorSpan(int accIdx, List<object> accessors, List<object> bufferViews, out int count, out int compType, out string typeStr, out bool normalized, out int offset, out int stride)
    {
        var acc = Stage8FMiniJson.AsDict(accessors[accIdx]);
        int bvIdx = Stage8FMiniJson.AsInt(acc["bufferView"], 0);
        var bv = Stage8FMiniJson.AsDict(bufferViews[bvIdx]);
        count = Stage8FMiniJson.AsInt(acc["count"], 0);
        compType = Stage8FMiniJson.AsInt(acc["componentType"], 5126);
        typeStr = Stage8FMiniJson.AsStr(acc["type"], "SCALAR");
        normalized = acc.TryGetValue("normalized", out var nObj) && nObj is bool nb && nb;
        int bvOffset = bv.TryGetValue("byteOffset", out var bvo) ? Stage8FMiniJson.AsInt(bvo, 0) : 0;
        int accOffset = acc.TryGetValue("byteOffset", out var ao) ? Stage8FMiniJson.AsInt(ao, 0) : 0;
        offset = bvOffset + accOffset;
        int elemSize = ComponentSize(compType) * NumComponents(typeStr);
        int bvStride = bv.TryGetValue("byteStride", out var bvs) ? Stage8FMiniJson.AsInt(bvs, 0) : 0;
        stride = bvStride > 0 ? bvStride : elemSize;
    }

    static int ComponentSize(int ct) => ct switch { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => 4 };
    static int NumComponents(string t) => t switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, _ => 1 };

    static float ReadCompAsFloat(byte[] bin, int ptr, int compType, bool normalized)
    {
        switch (compType)
        {
            case 5126: return BitConverter.ToSingle(bin, ptr);
            case 5121: return normalized ? bin[ptr] / 255f : bin[ptr];
            case 5123: { ushort u = BitConverter.ToUInt16(bin, ptr); return normalized ? u / 65535f : u; }
            case 5120: { sbyte s = (sbyte)bin[ptr]; return normalized ? Mathf.Max(s / 127f, -1f) : s; }
            case 5122: { short s = BitConverter.ToInt16(bin, ptr); return normalized ? Mathf.Max(s / 32767f, -1f) : s; }
            default: return 0f;
        }
    }

    static Vector2[] ReadVec2(int accIdx, List<object> accessors, List<object> bufferViews, byte[] bin)
    {
        GetAccessorSpan(accIdx, accessors, bufferViews, out int count, out int ct, out _, out bool norm, out int off, out int stride);
        int csz = ComponentSize(ct);
        var res = new Vector2[count];
        for (int i = 0; i < count; i++)
        {
            int p = off + i * stride;
            res[i] = new Vector2(ReadCompAsFloat(bin, p, ct, norm), ReadCompAsFloat(bin, p + csz, ct, norm));
        }
        return res;
    }

    static Vector3[] ReadVec3(int accIdx, List<object> accessors, List<object> bufferViews, byte[] bin)
    {
        GetAccessorSpan(accIdx, accessors, bufferViews, out int count, out int ct, out _, out bool norm, out int off, out int stride);
        int csz = ComponentSize(ct);
        var res = new Vector3[count];
        for (int i = 0; i < count; i++)
        {
            int p = off + i * stride;
            res[i] = new Vector3(
                ReadCompAsFloat(bin, p, ct, norm),
                ReadCompAsFloat(bin, p + csz, ct, norm),
                ReadCompAsFloat(bin, p + 2 * csz, ct, norm));
        }
        return res;
    }

    static Color[] ReadColor(int accIdx, List<object> accessors, List<object> bufferViews, byte[] bin)
    {
        GetAccessorSpan(accIdx, accessors, bufferViews, out int count, out int ct, out string ts, out bool norm, out int off, out int stride);
        int csz = ComponentSize(ct);
        int nc = NumComponents(ts);
        bool forceNorm = norm || ct == 5121 || ct == 5123;
        var res = new Color[count];
        for (int i = 0; i < count; i++)
        {
            int p = off + i * stride;
            float r = ReadCompAsFloat(bin, p, ct, forceNorm);
            float g = nc >= 2 ? ReadCompAsFloat(bin, p + csz, ct, forceNorm) : r;
            float b = nc >= 3 ? ReadCompAsFloat(bin, p + 2 * csz, ct, forceNorm) : r;
            float a = nc >= 4 ? ReadCompAsFloat(bin, p + 3 * csz, ct, forceNorm) : 1f;
            res[i] = new Color(r, g, b, a);
        }
        return res;
    }

    static int[] ReadIndices(int accIdx, List<object> accessors, List<object> bufferViews, byte[] bin)
    {
        GetAccessorSpan(accIdx, accessors, bufferViews, out int count, out int ct, out _, out _, out int off, out int stride);
        var res = new int[count];
        for (int i = 0; i < count; i++)
        {
            int p = off + i * stride;
            res[i] = ct switch
            {
                5121 => bin[p],
                5123 => BitConverter.ToUInt16(bin, p),
                5125 => (int)BitConverter.ToUInt32(bin, p),
                _ => 0
            };
        }
        return res;
    }
}
