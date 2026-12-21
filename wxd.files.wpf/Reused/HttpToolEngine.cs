using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace wxd.files.winforms
{
    /// <summary>参数行的值类型。手工填的一律 Text（按字符串发，行为不变），识别粘贴来的才带原类型。</summary>
    internal enum HttpParamKind { Text, Number, Bool, Null, Json }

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
            return url + (url.Contains('?') ? "&" : "?") + EncodePairs(rows, encoding, escape: true);
        }

        /// <summary>
        /// 键值对组装成 JSON 对象，保持填写的顺序；Depth=1 的行并进上一个键作为嵌套对象。
        /// 手工填的值仍是字符串，只有识别来的 Number/Bool/Null/Json 按原类型写出。
        /// </summary>
        internal static string BuildJsonBody(IReadOnlyList<HttpParamRow> rows)
        {
            var dup = DroppedDuplicates(rows);
            var sb = new StringBuilder("{");
            bool first = true;
            for (int i = 0; i < rows.Count; i++)
            {
                if (dup[i]) continue;
                if (!first) sb.Append(',');
                first = false;
                sb.Append(JsonSerializer.Serialize(rows[i].Key, JsonText)).Append(':');
                int end = i + 1;
                while (end < rows.Count && rows[end].Depth > rows[i].Depth) end++;
                if (end > i + 1)
                {
                    var children = new List<HttpParamRow>(end - i - 1);
                    for (int c = i + 1; c < end; c++) children.Add(rows[c]);
                    sb.Append(BuildJsonBody(children));
                    i = end - 1;
                }
                else sb.Append(ValueToJson(rows[i]));
            }
            return sb.Append('}').ToString();
        }

        /// <summary>
        /// 同一层重复填的键（多见于「识别输入」追加）只留最后一次：JSON 对象不该出现同名键两次。
        /// 只判没有子块的单值行，带子字段的分组行交给追加时的合并处理，跳过会拆散子行。
        /// </summary>
        private static bool[] DroppedDuplicates(IReadOnlyList<HttpParamRow> rows)
        {
            var dropped = new bool[rows.Count];
            for (int i = 0; i < rows.Count; i++)
            {
                if (i + 1 < rows.Count && rows[i + 1].Depth > rows[i].Depth) continue;
                for (int j = i + 1; j < rows.Count; j++)
                {
                    if (rows[j].Depth < rows[i].Depth) break;
                    if (rows[j].Depth == rows[i].Depth && rows[j].Key == rows[i].Key)
                    {
                        dropped[i] = true;
                        break;
                    }
                }
            }
            return dropped;
        }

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

        private static string PercentEncode(string text, Encoding encoding)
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
        public string[][] Params { get; set; } = Array.Empty<string[]>();
        /// <summary>请求体键值（Body 页签）。旧档没有此字段：POST 老档的 Params 就是请求体。</summary>
        public string[][]? BodyParams { get; set; }
        /// <summary>JSON / 表单的整段请求体原文。旧档没有此字段，按 BodyParams 组体还原。</summary>
        public string? Body { get; set; }
        public string[][] Headers { get; set; } = Array.Empty<string[]>();
        public int Count { get; set; } = 1;
        public int Threads { get; set; } = 1;
    }
}
