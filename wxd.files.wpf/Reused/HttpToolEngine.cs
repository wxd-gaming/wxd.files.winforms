using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace wxd.files.winforms
{
    /// <summary>参数行的值类型。手工填的一律 Text（按字符串发，行为不变），识别粘贴来的才带原类型。</summary>
    internal enum HttpParamKind { Text, Number, Bool, Null, Json }

    /// <summary>
    /// 请求体形态。面板上的四个单选按这个顺序排，索引即枚举值；
    /// None 不发体，Multipart 只能由键值行表达（原文框对它只作预览）。
    /// </summary>
    internal enum HttpBodyType { None = 0, Json = 1, Form = 2, Multipart = 3 }

    /// <summary>
    /// 一行 HTTP 参数。Depth=1 表示属于上一行的子字段，组体时嵌一层：
    /// JSON 变成嵌套对象，查询串/表单变成 parent[child]=v。
    /// IsFile 只给 multipart 用：值是本机文件路径，按文件段上传。
    /// </summary>
    internal readonly struct HttpParamRow
    {
        internal HttpParamRow(string key, string value, int depth = 0, HttpParamKind kind = HttpParamKind.Text, bool isFile = false)
        {
            Key = key;
            Value = value;
            Depth = depth;
            Kind = kind;
            IsFile = isFile;
        }

        internal string Key { get; }
        internal string Value { get; }
        internal int Depth { get; }
        internal HttpParamKind Kind { get; }
        internal bool IsFile { get; }
    }

    /// <summary>
    /// HTTP 页的纯逻辑：键值对按 Content-Type 组装（URL 查询串 / JSON / 表单 / 原样拼接），
    /// 响应字节按 charset 解码（回退到面板选的编码），已保存请求的序列化往返。
    /// 发请求本身用自带 HttpClient，在面板里做。
    /// </summary>
    internal static class HttpToolEngine
    {
        static HttpToolEngine()
        {
            // 响应可能带 GBK 等旧编码的 charset，不注册代码页就解不出来
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        /// <summary>中文不转义成 \uXXXX，语义不变，抓包好看。</summary>
        private static readonly JsonSerializerOptions JsonText = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        /// <summary>把键值对拼成查询串追加到 URL；URL 已带 ? 就用 & 续接，子字段拼成 parent[child]。</summary>
        internal static string BuildUrl(string url, IReadOnlyList<HttpParamRow> rows, Encoding encoding)
        {
            if (rows.Count == 0) return url;
            string query = EncodePairs(rows, encoding, escape: true);
            // # 之后的片段必须留在末尾，否则参数被塞进锚点里发不出去
            int hash = url.IndexOf('#');
            string core = hash < 0 ? url : url[..hash];
            string tail = hash < 0 ? "" : url[hash..];
            return core + (core.Contains('?') ? "&" : "?") + query + tail;
        }

        /// <summary>
        /// 拆出 URL 里已写的查询串：返回不含 query 的 URL 与解码后的参数行。
        /// 面板用它把用户手写的 ?a=1&amp;b=2 搬进查询表，避免同一份参数两处维护。
        /// </summary>
        internal static KeyValuePair<string, List<HttpParamRow>> SplitQuery(string url, Encoding encoding)
        {
            int hash = url.IndexOf('#');
            string core = hash < 0 ? url : url[..hash];
            string tail = hash < 0 ? "" : url[hash..];
            int mark = core.IndexOf('?');
            if (mark < 0) return new KeyValuePair<string, List<HttpParamRow>>(url, new List<HttpParamRow>());
            string basePart = core[..mark] + tail;
            return new KeyValuePair<string, List<HttpParamRow>>(basePart, ParseForm(core[(mark + 1)..], encoding));
        }

        /// <summary>按形态组请求体；None / Multipart 不走这里（一个没体，一个由分段器组装）。</summary>
        internal static string BuildBody(HttpBodyType type, IReadOnlyList<HttpParamRow> rows, Encoding encoding)
            => type switch
            {
                HttpBodyType.Json => BuildJsonBody(rows),
                HttpBodyType.Form => BuildFormBody(rows, encoding),
                _ => BuildRawBody(rows)
            };

        /// <summary>
        /// 整段原文能否无损换成键值行：解析后必须能组回语义一致的原文才算数。
        /// 通不过就保持原文优先，把用户写的东西原样发出去，不能让"自动转换"偷偷改内容。
        /// </summary>
        internal static bool TryParseBody(string raw, HttpBodyType type, Encoding encoding, out List<HttpParamRow> rows)
        {
            rows = new List<HttpParamRow>();
            string text = raw.Trim();
            // 表单/查询串是单行报文：带换行的原文（粘进来的 multipart 预览、pretty JSON）拆不出字段，别硬凑一个怪键
            if (type == HttpBodyType.Form && (text.Contains('\n') || text.Contains('\r'))) return false;
            var parsed = ParseBody(text, type, encoding);
            if (parsed == null) return false;
            rows = parsed;
            if (rows.Count == 0) return text.Length == 0;
            return SameBody(text, BuildBody(type, rows, encoding), type, encoding);
        }

        /// <summary>
        /// 原文形态未知时（从别的类型切过来）按 JSON、表单各试一次。
        /// 看着像 JSON 的原文不试表单：整串会被拆成一个怪键，不如让调用方保留原文。
        /// </summary>
        internal static bool TryParseBodyAny(string raw, Encoding encoding, out List<HttpParamRow> rows)
        {
            string text = raw.Trim();
            if (TryParseBody(text, HttpBodyType.Json, encoding, out rows)) return true;
            rows = new List<HttpParamRow>();
            if (text.StartsWith('{') || text.StartsWith('[')) return false;
            return TryParseBody(text, HttpBodyType.Form, encoding, out rows);
        }

        /// <summary>解析不出就返回 null（调用方保持原文优先），不让坏输入变成空表格。</summary>
        private static List<HttpParamRow>? ParseBody(string raw, HttpBodyType type, Encoding encoding)
        {
            if (string.IsNullOrWhiteSpace(raw)) return new List<HttpParamRow>();
            return type == HttpBodyType.Json ? ParseJsonBody(raw) : type == HttpBodyType.Form ? ParseForm(raw, encoding) : null;
        }

        private static bool SameBody(string raw, string rebuilt, HttpBodyType type, Encoding encoding)
        {
            if (type == HttpBodyType.Json)
            {
                string? a = CompactJson(raw), b = CompactJson(rebuilt);
                return a != null && b != null && a == b;
            }
            // 分段数也要比：解析会跳过没有键名的片段，只比行数的话 "=1&b=2" 会被当成等价而丢掉一段
            if (FormChunks(raw) != FormChunks(rebuilt)) return false;
            var left = ParseForm(raw, encoding);
            var right = ParseForm(rebuilt, encoding);
            if (left.Count != right.Count) return false;
            for (int i = 0; i < left.Count; i++)
            {
                if (left[i].Key != right[i].Key || left[i].Value != right[i].Value || left[i].Depth != right[i].Depth) return false;
            }
            return true;
        }

        private static int FormChunks(string text)
            => text.Split('&', StringSplitOptions.RemoveEmptyEntries).Count(p => p.Trim().Length > 0);

        private static string? CompactJson(string text)
        {
            try
            {
                var node = JsonNode.Parse(text);
                return node?.ToJsonString(new JsonSerializerOptions
                {
                    WriteIndented = false,
                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                });
            }
            catch (JsonException) { return null; }
        }

        /// <summary>
        /// a=1&amp;b=%E4%B8%AD 解析成键值行；+ 按表单惯例当空格，parent[child] 归成组行 + 缩进子行，
        /// 这样查询串换成表格后再生成，字段名和顺序都对得上。
        /// </summary>
        internal static List<HttpParamRow> ParseForm(string text, Encoding encoding)
        {
            var rows = new List<HttpParamRow>();
            if (string.IsNullOrWhiteSpace(text)) return rows;
            string? openGroup = null;
            foreach (string chunk in text.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                string part = chunk.Trim();
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                string key = PercentDecode(eq < 0 ? part : part[..eq], encoding);
                string value = eq < 0 ? "" : PercentDecode(part[(eq + 1)..], encoding);
                if (key.Length == 0) continue;
                var path = SplitKey(key);
                if (path.Count == 1)
                {
                    openGroup = null;
                    rows.Add(new HttpParamRow(key, value));
                    continue;
                }
                // user[name] 这类括号键：父键相同就连到同一个组行下面，否则新起一组
                string group = path[0];
                if (openGroup != group)
                {
                    rows.Add(new HttpParamRow(group, "", 0));
                    openGroup = group;
                }
                for (int i = 1; i < path.Count; i++)
                {
                    bool leaf = i == path.Count - 1;
                    rows.Add(leaf ? new HttpParamRow(path[i], value, i) : new HttpParamRow(path[i], "", i));
                }
            }
            return rows;
        }

        /// <summary>
        /// JSON 对象拆成键值行：嵌套对象变成组行 + 子行，标量按原类型记下 Kind 以便还原成 1 / true / null。
        /// 数组、非对象根、空对象值一律当 Json 字面量整段存，来回切类型不丢内容。
        /// </summary>
        internal static List<HttpParamRow>? ParseJsonBody(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return new List<HttpParamRow>();
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
                var rows = new List<HttpParamRow>();
                CollectJsonRows(doc.RootElement, 0, rows);
                return rows;
            }
            catch (JsonException) { return null; }
        }

        private static void CollectJsonRows(JsonElement obj, int depth, List<HttpParamRow> rows)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                switch (prop.Value.ValueKind)
                {
                    case JsonValueKind.Object when prop.Value.EnumerateObject().Any():
                        rows.Add(new HttpParamRow(prop.Name, "", depth));
                        CollectJsonRows(prop.Value, depth + 1, rows);
                        break;
                    case JsonValueKind.Number:
                        rows.Add(new HttpParamRow(prop.Name, prop.Value.GetRawText(), depth, HttpParamKind.Number));
                        break;
                    case JsonValueKind.True:
                    case JsonValueKind.False:
                        rows.Add(new HttpParamRow(prop.Name, prop.Value.GetRawText(), depth, HttpParamKind.Bool));
                        break;
                    case JsonValueKind.Null:
                        rows.Add(new HttpParamRow(prop.Name, "", depth, HttpParamKind.Null));
                        break;
                    case JsonValueKind.String:
                        rows.Add(new HttpParamRow(prop.Name, prop.Value.GetString() ?? "", depth));
                        break;
                    default:
                        rows.Add(new HttpParamRow(prop.Name, prop.Value.GetRawText(), depth, HttpParamKind.Json));
                        break;
                }
            }
        }

        /// <summary>
        /// 键值对组装成 JSON 对象，保持填写的顺序。两种写法都认：缩进的子行挂到上一组行下，
        /// 平铺写的括号键 user[addr][city] 按括号拆成同样层级——手工在表格里敲 a[b]=1 也能出嵌套。
        /// 同一层重名以最后一次为准（JSON 对象不该出现同名键两次）。
        /// </summary>
        internal static string BuildJsonBody(IReadOnlyList<HttpParamRow> rows)
        {
            var root = new List<JsonMember>();
            int i = 0;
            while (i < rows.Count)
            {
                int end = i + 1;
                while (end < rows.Count && rows[end].Depth > rows[i].Depth) end++;
                AddMember(root, rows, i, end);
                i = end;
            }
            var sb = new StringBuilder("{");
            WriteMembers(root, sb);
            return sb.Append('}').ToString();
        }

        /// <summary>一行（连同它后面更深的那截）落到成员树上；路径段缺的节点补成对象。</summary>
        private static void AddMember(List<JsonMember> level, IReadOnlyList<HttpParamRow> rows, int from, int to)
        {
            var row = rows[from];
            var path = SplitKey(row.Key);
            var current = level;
            JsonMember? member = null;
            foreach (string name in path)
            {
                member = FindOrCreate(current, name);
                current = member.Object!;
            }
            if (member == null) return;

            if (to > from + 1)
            {
                member.Object ??= new List<JsonMember>();
                member.HasLeaf = false;
                int childDepth = row.Depth + 1;
                int i = from + 1;
                while (i < to)
                {
                    int end = i + 1;
                    while (end < to && rows[end].Depth > childDepth) end++;
                    AddMember(member.Object, rows, i, end);
                    i = end;
                }
            }
            else
            {
                // 叶子覆盖：重名的后写赢，之前拆出来的子对象一并丢掉
                member.Object = null;
                member.Leaf = row;
                member.HasLeaf = true;
            }
        }

        private static JsonMember FindOrCreate(List<JsonMember> level, string name)
        {
            foreach (var m in level)
                if (m.Name == name)
                {
                    m.Object ??= new List<JsonMember>();
                    return m;
                }
            var fresh = new JsonMember { Name = name, Object = new List<JsonMember>() };
            level.Add(fresh);
            return fresh;
        }

        private static void WriteMembers(List<JsonMember> members, StringBuilder sb)
        {
            for (int i = 0; i < members.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var m = members[i];
                sb.Append(JsonSerializer.Serialize(m.Name, JsonText)).Append(':');
                if (m.Object is { Count: > 0 })
                {
                    sb.Append('{');
                    WriteMembers(m.Object, sb);
                    sb.Append('}');
                }
                else if (m.HasLeaf) sb.Append(ValueToJson(m.Leaf));
                else sb.Append("{}");
            }
        }

        /// <summary>JSON 成员：要么是个叶子值，要么挂着下层对象。重名合并，后写的赢。</summary>
        private sealed class JsonMember
        {
            internal string Name = "";
            internal HttpParamRow Leaf;
            internal bool HasLeaf;
            internal List<JsonMember>? Object;
        }

        /// <summary>
        /// 键名按 PHP 式括号拆成路径：user[addr][city] → user/addr/city。
        /// 括号里是空段（a[] 这种数组写法）或整体不合格式，就整串当普通键，不猜数组。
        /// </summary>
        internal static List<string> SplitKey(string key)
        {
            var match = BracketKey.Match(key.Trim());
            if (!match.Success) return new List<string> { key };
            var parts = new List<string> { match.Groups[1].Value };
            foreach (string chunk in match.Groups[2].Value.Split('[').Skip(1))
            {
                string name = chunk[..^1];
                if (name.Length == 0) return new List<string> { key };
                parts.Add(name);
            }
            return parts;
        }

        private static readonly Regex BracketKey = new(@"^([^\[\]]+)((?:\[[^\[\]]*\])+)$", RegexOptions.Compiled);

        /// <summary>键值对组装成 x-www-form-urlencoded 请求体，按所选编码做 %XX 转义，同名键保留多份。</summary>
        internal static string BuildFormBody(IReadOnlyList<HttpParamRow> rows, Encoding encoding)
            => EncodePairs(rows, encoding, escape: true);

        /// <summary>自定义 Content-Type 的兜底：原样 k=v&amp;k=v 拼接不转义（游戏服常按原始串手写解析）。</summary>
        internal static string BuildRawBody(IReadOnlyList<HttpParamRow> rows)
            => string.Join("&", SendablePairs(rows).Select(p => p.Key + "=" + p.Value.Value));

        /// <summary>
        /// 真正发出去的行及其字段名（子字段已带上父键，形如 user[name]）。
        /// 分组父行（自己没值、下面挂着子行）不单独发，只留 parent[child]=v；
        /// 名字要在过滤前算，否则子行会挂到再上面一个有值的键去。
        /// JSON 体靠这些父行嵌套，不走本方法。
        /// </summary>
        internal static List<KeyValuePair<string, HttpParamRow>> SendablePairs(IReadOnlyList<HttpParamRow> rows)
        {
            var list = new List<KeyValuePair<string, HttpParamRow>>(rows.Count);
            string parent = "";
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.Depth == 0) parent = row.Key;
                if (IsGroupRow(rows, i)) continue;
                string name = row.Depth == 0 || parent.Length == 0 ? row.Key : parent + "[" + row.Key + "]";
                list.Add(new KeyValuePair<string, HttpParamRow>(name, row));
            }
            return list;
        }

        /// <summary>分组父行：顶层、值为空、紧接着有缩进子行——只用于表达层级，本身不参与查询串/表单。</summary>
        private static bool IsGroupRow(IReadOnlyList<HttpParamRow> rows, int index)
            => rows[index].Depth == 0 && rows[index].Value.Length == 0
                && index + 1 < rows.Count && rows[index + 1].Depth > 0;

        private static string EncodePairs(IReadOnlyList<HttpParamRow> rows, Encoding encoding, bool escape)
        {
            var parts = new List<string>(rows.Count);
            foreach (var pair in SendablePairs(rows))
                parts.Add(escape
                    ? PercentEncode(pair.Key, encoding) + "=" + PercentEncode(pair.Value.Value, encoding)
                    : pair.Key + "=" + pair.Value.Value);
            return string.Join("&", parts);
        }

        /// <summary>单值写成 JSON 字面量；类型不合（例如识别后又被改成非数字）就退回字符串，不猜。</summary>
        private static string ValueToJson(HttpParamRow row)
        {
            switch (row.Kind)
            {
                case HttpParamKind.Number when IsNumberText(row.Value):
                    return row.Value.Trim();
                case HttpParamKind.Bool when bool.TryParse(row.Value.Trim(), out bool flag):
                    return flag ? "true" : "false";
                case HttpParamKind.Null when row.Value.Trim().Length == 0:
                    return "null";
                case HttpParamKind.Json when IsValidJson(row.Value):
                    return row.Value;
                default:
                    return JsonSerializer.Serialize(row.Value, JsonText);
            }
        }

        private static bool IsNumberText(string text)
            => double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _);

        internal static bool IsValidJson(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            try
            {
                using var _ = JsonDocument.Parse(text);
                return true;
            }
            catch (JsonException) { return false; }
        }

        /// <summary>按名称取编码；未知或空名称回退 UTF-8（GBK/GB18030 需要代码页提供程序，静态构造里已注册）。</summary>
        internal static Encoding GetEncoding(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return Encoding.UTF8;
            try { return Encoding.GetEncoding(name.Trim()); }
            catch (ArgumentException) { return Encoding.UTF8; }
        }

        /// <summary>响应实际采用的解码编码名：Content-Type 里的 charset 命中就用它，否则回退到面板选的编码。</summary>
        internal static string ResolveCharset(string? contentType, Encoding fallback)
            => ResolveEncoding(contentType, fallback).WebName;

        /// <summary>
        /// 响应字节按 Content-Type 的 charset 解码；charset 没给或认不出就按面板选的编码兜底，
        /// 图片/二进制内容返回 null（面板显示占位提示）。
        /// </summary>
        internal static string? DecodeBody(byte[] data, string? contentType, Encoding fallback)
        {
            if (data.Length == 0) return "";
            var media = contentType ?? "";
            if (media.StartsWith("image/") || media.StartsWith("audio/") || media.StartsWith("video/")
                || media.Contains("octet-stream"))
                return null;
            return ResolveEncoding(media, fallback).GetString(data);
        }

        private static string ExtractCharset(string media)
        {
            int index = media.IndexOf("charset=", StringComparison.OrdinalIgnoreCase);
            if (index < 0) return "";
            int start = index + "charset=".Length;
            int end = media.IndexOf(';', start);
            return (end < 0 ? media[start..] : media[start..end]).Trim().Trim('"');
        }

        private static Encoding ResolveEncoding(string? contentType, Encoding fallback)
        {
            string name = ExtractCharset(contentType ?? "");
            if (name.Length == 0) return fallback;
            try { return Encoding.GetEncoding(name); }
            catch (ArgumentException) { return fallback; }
        }

        /// <summary>按所选编码做 %XX 转义（表单/查询串用；面板上的「URL 编码」按钮也用它）。</summary>
        internal static string PercentEncode(string text, Encoding encoding)
        {
            var sb = new StringBuilder();
            foreach (byte b in encoding.GetBytes(text))
            {
                if ((b >= 'a' && b <= 'z') || (b >= 'A' && b <= 'Z') || (b >= '0' && b <= '9')
                    || b == '-' || b == '_' || b == '.' || b == '~')
                    sb.Append((char)b);
                else
                    sb.Append('%').Append(b.ToString("X2"));
            }
            return sb.ToString();
        }

        /// <summary>
        /// %XX 反解；表单惯例里的 + 当空格。连续字面量整段按编码转字节再拼，
        /// 逐个字符转会把 GBK 双字节和代理对拆坏。
        /// </summary>
        internal static string PercentDecode(string text, Encoding encoding)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var bytes = new List<byte>(text.Length);
            int i = 0;
            while (i < text.Length)
            {
                if (IsEscapeAt(text, i))
                {
                    bytes.Add((byte)((HexVal(text[i + 1]) << 4) | HexVal(text[i + 2])));
                    i += 3;
                    continue;
                }
                int start = i;
                while (i < text.Length && !IsEscapeAt(text, i)) i++;
                bytes.AddRange(encoding.GetBytes(text[start..i].Replace('+', ' ')));
            }
            return encoding.GetString(bytes.ToArray());
        }

        private static bool IsEscapeAt(string text, int index)
            => text[index] == '%' && index + 2 < text.Length && IsHex(text[index + 1]) && IsHex(text[index + 2]);

        private static bool IsHex(char c) => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

        private static int HexVal(char c) => c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'f' => c - 'a' + 10,
            _ => c - 'A' + 10
        };

        /// <summary>存档里请求体形态的短名。</summary>
        internal static string BodyTypeKey(HttpBodyType type)
            => type switch
            {
                HttpBodyType.Json => "json",
                HttpBodyType.Form => "form",
                HttpBodyType.Multipart => "multipart",
                _ => "none"
            };

        /// <summary>
        /// 读档时定形态：新档看 BodyType，旧档没有就按 ContentType 关键字、再按 BodyFormat 兜底。
        /// 认不出的自定义 Content-Type（text/xml 之类）算 none，原文仍会从 ContentType 写回请求头。
        /// </summary>
        internal static HttpBodyType ResolveBodyType(string? key, string? contentType, string? legacyFormat)
        {
            if (!string.IsNullOrWhiteSpace(key))
            {
                string k = key.Trim().ToLowerInvariant();
                if (k == "json") return HttpBodyType.Json;
                if (k == "form") return HttpBodyType.Form;
                if (k == "multipart") return HttpBodyType.Multipart;
                if (k == "none") return HttpBodyType.None;
            }
            string ct = contentType ?? "";
            if (ct.Contains("multipart", StringComparison.OrdinalIgnoreCase)) return HttpBodyType.Multipart;
            if (ct.Contains("urlencoded", StringComparison.OrdinalIgnoreCase)) return HttpBodyType.Form;
            if (ct.Contains("json", StringComparison.OrdinalIgnoreCase)) return HttpBodyType.Json;
            if (ct.Length == 0) return legacyFormat == "Form" ? HttpBodyType.Form : HttpBodyType.Json;
            return HttpBodyType.None;
        }

        internal static string SerializeRequests(IReadOnlyList<SavedHttpRequest> requests)
            => JsonSerializer.Serialize(requests, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });

        internal static List<SavedHttpRequest> DeserializeRequests(string json)
            => JsonSerializer.Deserialize<List<SavedHttpRequest>>(json) ?? new List<SavedHttpRequest>();
    }

    /// <summary>一条已保存的 HTTP 请求（名称 + 完整输入状态），存 .wxd-work/http-requests.json。</summary>
    internal sealed class SavedHttpRequest
    {
        public string Name { get; set; } = "";
        public string Method { get; set; } = "GET";
        public string Url { get; set; } = "";
        /// <summary>实际发送用的 Content-Type；BodyFormat 是旧版字段的兼容兜底（JSON/Form），新档不再依赖。</summary>
        public string? ContentType { get; set; }
        public string BodyFormat { get; set; } = "JSON";
        /// <summary>旧版字段：当时查询参数和请求体共用一张表。新档只写 QueryParams / BodyParams。</summary>
        public string[][] Params { get; set; } = Array.Empty<string[]>();
        /// <summary>查询参数行，发送时自动转义拼到 URL 上。旧档没有此字段，按 Method 回落到 Params。</summary>
        public string[][]? QueryParams { get; set; }
        /// <summary>请求体键值（Body 页签）。旧档没有此字段：POST 老档的 Params 就是请求体。</summary>
        public string[][]? BodyParams { get; set; }
        /// <summary>JSON / 表单的整段请求体原文。旧档没有此字段，按 BodyParams 组体还原。</summary>
        public string? Body { get; set; }
        /// <summary>none / json / form / multipart。旧档没有此字段，从 ContentType、BodyFormat 推断。</summary>
        public string? BodyType { get; set; }
        /// <summary>请求体以原文框为准（原文解析不成键值时的兜底态）。null 表示旧档，按有没有键值行推断。</summary>
        public bool? BodyIsRaw { get; set; }
        /// <summary>面板所选请求编码名；旧档没存，加载时保留界面当前编码。</summary>
        public string? Encoding { get; set; }
        public string[][] Headers { get; set; } = Array.Empty<string[]>();
        public int Count { get; set; } = 1;
        public int Threads { get; set; } = 1;
    }
}
