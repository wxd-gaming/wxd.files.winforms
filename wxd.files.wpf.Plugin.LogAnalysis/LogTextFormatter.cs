using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Windows.Media;

namespace wxd.files.wpf.Plugin.LogAnalysis
{
    /// <summary>日志行格式化与 RTF 高亮引擎（从 WinForms LargeFileReaderControl 平移，逐行保真）。</summary>
    internal static class LogTextFormatter
    {
        /// <summary>超时截止检查器，防止复杂内容格式化导致卡死</summary>
        internal readonly struct Deadline
        {
            private readonly long _limitTicks;
            private Deadline(long limitTicks) { _limitTicks = limitTicks; }
            public static Deadline FromSeconds(double seconds) => new(DateTime.UtcNow.Ticks + (long)(seconds * TimeSpan.TicksPerSecond));
            public static Deadline Default => FromSeconds(2.0);
            public bool IsExpired => DateTime.UtcNow.Ticks >= _limitTicks;
            public void ThrowIfExpired()
            {
                if (IsExpired) throw new InvalidOperationException("__DEADLINE_EXPIRED__");
            }
        }

        /// <summary>构建格式化文本：JSON 缩进换行，其余内容按逗号换行</summary>
        internal static string BuildFormattedText(string line)
        {
            Deadline deadline = Deadline.Default;
            try
            {
                return BuildFormattedTextImpl(line, ref deadline);
            }
            catch (InvalidOperationException ex) when (ex.Message == "__DEADLINE_EXPIRED__")
            {
                return line; // 超时保底：返回原始文本
            }
            catch
            {
                return line; // 解析异常保底：返回原始文本
            }
        }

        /// <summary>内容片段类型</summary>
        private enum ContentSegType { JsonObject, JsonArray, BracketBlock, PlainText }

        /// <summary>内容片段</summary>
        private readonly struct ContentSegment
        {
            public readonly ContentSegType Type;
            public readonly int Start;
            public readonly int End; // inclusive

            public ContentSegment(ContentSegType type, int start, int end)
            {
                Type = type; Start = start; End = end;
            }
        }

        private static string BuildFormattedTextImpl(string line, ref Deadline deadline)
        {
            deadline.ThrowIfExpired();

            // Phase 1: 提取所有顶层片段：JSON对象、JSON数组、【】块、纯文本
            var segments = ExtractTopLevelSegments(line, deadline);
            if (segments.Count == 0) return line;

            // Phase 2: 格式化每个片段
            var sb = new StringBuilder();
            foreach (var seg in segments)
            {
                deadline.ThrowIfExpired();
                string raw = line.Substring(seg.Start, seg.End - seg.Start + 1);

                switch (seg.Type)
                {
                    case ContentSegType.JsonObject:
                        AppendFormattedJson(sb, raw, deadline);
                        break;
                    case ContentSegType.JsonArray:
                        AppendFormattedJson(sb, raw, deadline);
                        break;
                    case ContentSegType.BracketBlock:
                        AppendFormattedBracketBlock(sb, raw, deadline);
                        break;
                    case ContentSegType.PlainText:
                        AppendFormattedPlainText(sb, raw, deadline);
                        break;
                }
            }
            return sb.ToString();
        }

        /// <summary>将一行文本拆分成顶层片段序列</summary>
        private static List<ContentSegment> ExtractTopLevelSegments(string line, Deadline deadline)
        {
            var result = new List<ContentSegment>();
            int i = 0;
            // 记录括号深度，用于在【】内跳过嵌套的{}/[]
            int bracketDepth = -1; // -1 表示不在【】内
            int bracketStart = -1;

            while (i < line.Length)
            {
                deadline.ThrowIfExpired();

                if (bracketDepth >= 0)
                {
                    // 在【】内部，需要找到闭合的】
                    if (line[i] == '】')
                    {
                        bracketDepth--;
                        if (bracketDepth < 0)
                        {
                            result.Add(new ContentSegment(ContentSegType.BracketBlock, bracketStart, i));
                            bracketDepth = -1;
                            bracketStart = -1;
                            i++;
                            continue;
                        }
                    }
                    // 嵌套的【只计数不分割
                    else if (line[i] == '【')
                    {
                        bracketDepth++;
                    }
                    i++;
                    continue;
                }

                char c = line[i];

                // JSON 对象 { ... }
                if (c == '{')
                {
                    int end = FindJsonEnd(line, i, '{', '}', deadline);
                    if (end > 0)
                    {
                        // 先把之前的纯文本收尾
                        FlushPlainSegments(result, line, i, deadline);
                        result.Add(new ContentSegment(ContentSegType.JsonObject, i, end));
                        i = end + 1;
                        continue;
                    }
                }

                // JSON 数组 [ ... ] — 仅当内容可解析为有效 JSON 时才识别
                if (c == '[')
                {
                    int end = FindJsonEnd(line, i, '[', ']', deadline);
                    if (end > 0)
                    {
                        string candidate = line.Substring(i, end - i + 1);
                        if (IsValidJsonArray(candidate, deadline))
                        {
                            FlushPlainSegments(result, line, i, deadline);
                            result.Add(new ContentSegment(ContentSegType.JsonArray, i, end));
                            i = end + 1;
                            continue;
                        }
                        // 不是有效 JSON，当作普通文本继续
                    }
                }

                // 【 块开始
                if (c == '【')
                {
                    bracketDepth = 0;
                    bracketStart = i;
                    i++;
                    continue;
                }

                // 普通字符 → 累积到纯文本段
                // 但纯文本段由 FlushPlainSegments 在处理完特殊段落时创建
                // 所以我们先跳过特殊字符，在 FlushPlainSegments 中取前面的纯文本
                i++;
            }

            // 最后的纯文本
            FlushPlainSegments(result, line, line.Length, deadline);
            return result;
        }

        /// <summary>将 [prevStart, currStart) 范围的纯文本加入片段列表</summary>
        private static void FlushPlainSegments(List<ContentSegment> segments, string line, int currStart, Deadline deadline)
        {
            if (segments.Count == 0 && currStart <= 0) return;
            int prevEnd = -1;
            if (segments.Count > 0)
                prevEnd = segments[^1].End;

            int pStart = prevEnd + 1;
            if (pStart >= currStart) return;

            // 跳过纯空白
            string chunk = line.Substring(pStart, currStart - pStart);
            if (string.IsNullOrWhiteSpace(chunk)) return;

            segments.Add(new ContentSegment(ContentSegType.PlainText, pStart, currStart - 1));
        }

        /// <summary>检查字符串是否可解析为有效的 JSON 数组</summary>
        private static bool IsValidJsonArray(string text, Deadline deadline)
        {
            if (text.Length < 2 || text[0] != '[' || text[^1] != ']') return false;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(text);
                return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array;
            }
            catch { return false; }
        }

        /// <summary>格式化 JSON 对象/数组（美化缩进）</summary>
        private static void AppendFormattedJson(StringBuilder sb, string raw, Deadline deadline)
        {
            // 尝试标准 JSON 美化
            string? beautified = TryBeautifyJson(raw, deadline);
            if (beautified != null)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.Append(beautified);
                return;
            }

            // 尝试 key=value → JSON 转换
            if (raw[0] == '{')
            {
                string? kvJson = TryConvertEqualsToJson(raw, deadline);
                if (kvJson != null)
                {
                    if (sb.Length > 0) sb.AppendLine();
                    sb.Append(kvJson);
                    return;
                }
            }

            // 数组：尝试转换 key=value 对象数组
            if (raw[0] == '[')
            {
                string? kvArrayJson = TryConvertArrayToJson(raw, deadline);
                if (kvArrayJson != null)
                {
                    if (sb.Length > 0) sb.AppendLine();
                    sb.Append(kvArrayJson);
                    return;
                }
            }

            // 都失败 → 原样保留
            if (sb.Length > 0) sb.AppendLine();
            sb.Append(raw);
        }

        /// <summary>格式化【】块：提取内部 JSON 美化，其余按逗号分行</summary>
        private static void AppendFormattedBracketBlock(StringBuilder sb, string raw, Deadline deadline)
        {
            // 去掉最外层【】
            string inner = raw;
            if (inner.Length >= 2 && inner[0] == '【' && inner[^1] == '】')
                inner = inner.Substring(1, inner.Length - 2);

            if (string.IsNullOrWhiteSpace(inner))
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.Append(raw);
                return;
            }

            // 查找内部是否有 JSON { } 或 [ ] 块
            int jsonStart = -1;
            char jsonOpen = '\0';
            char jsonClose = '\0';
            for (int i = 0; i < inner.Length; i++)
            {
                if (i % 64 == 0) deadline.ThrowIfExpired();
                if (inner[i] == '{') { jsonStart = i; jsonOpen = '{'; jsonClose = '}'; break; }
                if (inner[i] == '[') { jsonStart = i; jsonOpen = '['; jsonClose = ']'; break; }
            }

            if (jsonStart >= 0)
            {
                int jsonEnd = FindJsonEnd(inner, jsonStart, jsonOpen, jsonClose, deadline);
                if (jsonEnd > jsonStart)
                {
                    // 提取 JSON 前的文本（可能是 ClassName）
                    string prefix = jsonStart > 0 ? inner[..jsonStart].Trim() : "";
                    string jsonRaw = inner.Substring(jsonStart, jsonEnd - jsonStart + 1);
                    string? beautified = TryBeautifyJson(jsonRaw, deadline);

                    // 提取 JSON 后的文本
                    string suffix = jsonEnd + 1 < inner.Length ? inner[(jsonEnd + 1)..].Trim() : "";

                    if (sb.Length > 0) sb.AppendLine();

                    // 输出前缀（过滤出标识符字符）
                    if (!string.IsNullOrEmpty(prefix))
                    {
                        int nameEnd = 0;
                        while (nameEnd < prefix.Length && (char.IsLetterOrDigit(prefix[nameEnd]) || prefix[nameEnd] == '_')) nameEnd++;
                        if (nameEnd > 0)
                        {
                            sb.Append(prefix[..nameEnd]);
                            sb.AppendLine();
                        }
                    }

                    if (beautified != null)
                    {
                        sb.Append(beautified);
                    }
                    else
                    {
                        sb.Append(jsonRaw);
                    }

                    if (!string.IsNullOrEmpty(suffix))
                    {
                        sb.AppendLine();
                        sb.Append("剩余: " + suffix);
                    }
                    return;
                }
            }

            // 内部没有 JSON → 按逗号分离
            if (sb.Length > 0) sb.AppendLine();
            var parts = inner.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0) sb.AppendLine();
                sb.Append(parts[i].Trim());
            }
        }

        /// <summary>格式化纯文本：不盲目拆分</summary>
        private static void AppendFormattedPlainText(StringBuilder sb, string raw, Deadline deadline)
        {
            string text = raw.Trim().TrimStart(',').TrimEnd(',');
            if (string.IsNullOrEmpty(text)) return;

            // 判断是否为 Java 栈跟踪（包含 <= 符号）
            bool isStackTrace = text.Contains("<=") || text.Contains("->");
            // 判断是否包含中文
            bool hasChinese = text.Any(c => c >= 0x4E00 && c <= 0x9FFF);

            if (isStackTrace)
            {
                // 堆栈跟踪：按 <= 分割换行，保持可读性
                var stackParts = text.Split(new[] { "<=" }, StringSplitOptions.None);
                for (int i = 0; i < stackParts.Length; i++)
                {
                    var sp = stackParts[i].Trim().TrimEnd("<= ".ToCharArray()).Trim();
                    if (string.IsNullOrEmpty(sp)) continue;
                    if (sb.Length > 0) sb.AppendLine();
                    if (i > 0) sb.Append("  ");
                    sb.Append(sp);
                }
            }
            else if (hasChinese)
            {
                // 含中文的日志行：保留整行，不做逗号拆分（防止拆分包含 = 的混合内容）
                if (sb.Length > 0) sb.AppendLine();
                sb.Append(text);
            }
            else
            {
                // 通用文本（无中文）：包含 key=value 的对按逗号拆分，否则整段保留
                bool hasKeyValue = text.Contains('=') || text.Contains("：");
                if (hasKeyValue)
                {
                    var kvParts = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    foreach (var part in kvParts)
                    {
                        var tp = part.Trim();
                        if (string.IsNullOrEmpty(tp)) continue;
                        if (sb.Length > 0) sb.AppendLine();
                        sb.Append(tp);
                    }
                }
                else
                {
                    if (sb.Length > 0) sb.AppendLine();
                    sb.Append(text);
                }
            }
        }

        /// <summary>按中文标点拆分段</summary>
        private static List<string> SplitChineseText(string text)
        {
            var result = new List<string>();
            var sb = new StringBuilder();
            foreach (char c in text)
            {
                if (c is '，' or '；' or '。' or ',' or ';')
                {
                    if (sb.Length > 0)
                    {
                        result.Add(sb.ToString());
                        sb.Clear();
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            if (sb.Length > 0) result.Add(sb.ToString());
            return result;
        }

        /// <summary>在逗号分隔的字符串中按顶层（忽略嵌套 {}[]）拆分成条目</summary>
        private static List<string> SplitTopLevelEntries(string s, Deadline deadline)
        {
            var result = new List<string>();
            int depth = 0;
            int start = 0;
            for (int i = 0; i < s.Length; i++)
            {
                if (i % 256 == 0) deadline.ThrowIfExpired();
                char c = s[i];
                if (c is '{' or '[') depth++;
                else if (c is '}' or ']') depth--;
                else if (c == ',' && depth == 0)
                {
                    result.Add(s.Substring(start, i - start));
                    start = i + 1;
                }
            }
            if (start < s.Length)
                result.Add(s.Substring(start));
            return result;
        }

        /// <summary>给多行文本每行添加缩进</summary>
        private static string IndentBlock(string text, string indent)
        {
            var lines = text.Split('\n');
            return string.Join("\n", lines.Select(l => indent + l));
        }

        /// <summary>尝试美化 JSON，失败先修复未引号 key 再试，还失败返回 null</summary>
        private static string? TryBeautifyJson(string json, Deadline deadline)
        {
            // 第一次尝试原样解析
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                return System.Text.Json.JsonSerializer.Serialize(doc.RootElement,
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            }
            catch { }

            // 修复未引号的 key 后再试
            string fixedJson = FixUnquotedKeys(json, deadline);
            if (fixedJson != json)
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(fixedJson);
                    return System.Text.Json.JsonSerializer.Serialize(doc.RootElement,
                        new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
                }
                catch { }
            }
            return null;
        }

        /// <summary>将 JSON 中未加引号的 key（如 {1:..., key:...}）加上引号，带超时检查</summary>
        private static string FixUnquotedKeys(string json, Deadline deadline)
        {
            var sb = new StringBuilder(json.Length + 32);
            bool inStr = false;
            char strChar = '\0';

            for (int i = 0; i < json.Length; i++)
            {
                if (i % 256 == 0) deadline.ThrowIfExpired();
                char c = json[i];

                // 字符串内：原样复制
                if (inStr)
                {
                    if (c == '\\') { sb.Append(c); i++; if (i < json.Length) sb.Append(json[i]); continue; }
                    sb.Append(c);
                    if (c == strChar) inStr = false;
                    continue;
                }

                if (c is '"' or '\'') { inStr = true; strChar = c; sb.Append(c); continue; }

                // 遇到 { 或 , 时，检查后面是否跟着一个未引号的 key (word/digits : )
                if (c is '{' or '[' or ',')
                {
                    sb.Append(c);
                    int j = i + 1;
                    while (j < json.Length && char.IsWhiteSpace(json[j])) j++;
                    if (j < json.Length && (char.IsLetterOrDigit(json[j]) || json[j] == '_'))
                    {
                        int k = j;
                        while (k < json.Length && (char.IsLetterOrDigit(json[k]) || json[k] is '_' or '.' or '#' or '@' or '-')) k++;
                        int l = k;
                        while (l < json.Length && char.IsWhiteSpace(json[l])) l++;
                        if (l < json.Length && json[l] is ':' or '=')
                        {
                            // 这是未引号的 key → 加双引号
                            sb.Append('"');
                            sb.Append(json, j, k - j);
                            sb.Append("\":");
                            i = k; // 跳到 : 或 =，循环 i++ 会再跳一位
                            continue;
                        }
                    }
                    continue;
                }

                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>将 key=value 格式的 { id=123, name=abc } 转换为标准 JSON</summary>
        private static string? TryConvertEqualsToJson(string text, Deadline deadline)
        {
            if (text.Length < 2 || text[0] != '{' || text[^1] != '}') return null;
            string inner = text.Substring(1, text.Length - 2).Trim();
            if (string.IsNullOrEmpty(inner)) return null;
            // 如果包含标准 JSON 的引号格式（"key": val 或 'key': val），交由 FixUnquotedKeys 处理
            if (inner.Contains("\":")) return null;
            // 检查是否大部分条目是 key=value 格式
            int eqCount = 0, colonCount = 0, totalEntries = 0;
            var entries = SplitTopLevelEntries(inner, deadline);
            foreach (var entry in entries)
            {
                var t = entry.Trim();
                if (string.IsNullOrEmpty(t)) continue;
                totalEntries++;
                if (t.Contains('=')) eqCount++;
                if (t.Contains(':')) colonCount++;
            }
            if (totalEntries == 0) return null;
            // 超过一半是 = 格式才转换
            if (eqCount < totalEntries / 2.0) return null;

            var jsonSb = new StringBuilder();
            jsonSb.AppendLine("{");
            for (int idx = 0; idx < entries.Count; idx++)
            {
                var entry = entries[idx].Trim();
                if (string.IsNullOrEmpty(entry)) continue;
                int eqPos = entry.IndexOf('=');
                if (eqPos > 0)
                {
                    string key = entry[..eqPos].Trim();
                    string val = entry[(eqPos + 1)..].Trim();
                    jsonSb.Append($"  \"{key}\": ");
                    AppendJsonValue(jsonSb, val);
                }
                else
                {
                    jsonSb.Append("  ");
                    AppendJsonValue(jsonSb, entry);
                }
                jsonSb.AppendLine(idx < entries.Count - 1 ? "," : "");
            }
            jsonSb.Append("}");
            return jsonSb.ToString();
        }

        /// <summary>尝试将数组内容从 key=value 对象格式转为 JSON 数组</summary>
        private static string? TryConvertArrayToJson(string text, Deadline deadline)
        {
            if (text.Length < 2 || text[0] != '[' || text[^1] != ']') return null;
            string inner = text.Substring(1, text.Length - 2).Trim();
            if (string.IsNullOrEmpty(inner)) return null;
            // 已包含标准 JSON 结构则跳过
            if (inner.TrimStart().StartsWith("{")) return null;
            // 按顶层逗号拆分条目
            var items = SplitTopLevelEntries(inner, deadline);
            if (items.Count == 0) return null;
            // 检查是否每个条目都包含 {...}
            bool allHaveBrace = items.All(i => i.Contains('{'));
            if (!allHaveBrace) return null;

            var jsonSb = new StringBuilder();
            var convertedItems = new List<string>();
            foreach (string item in items)
            {
                deadline.ThrowIfExpired();
                string trimmed = item.Trim();
                if (string.IsNullOrEmpty(trimmed)) continue;
                int braceStart = trimmed.IndexOf('{');
                if (braceStart < 0) { convertedItems.Add($"  {trimmed}"); continue; }
                string prefix = braceStart > 0 ? trimmed[..braceStart].Trim() : "";
                string braceContent = trimmed[braceStart..].Trim();
                string? objJson = TryBeautifyJson(braceContent, deadline);
                if (objJson == null)
                    objJson = TryConvertEqualsToJson(braceContent, deadline);
                if (objJson != null)
                {
                    // 合并 prefix 和 JSON 对象
                    if (!string.IsNullOrEmpty(prefix))
                    {
                        var lines = objJson.Split('\n');
                        for (int li = 0; li < lines.Length; li++)
                        {
                            if (li == 0)
                                objJson = $"  {prefix} {lines[li]}";
                            else
                                objJson += $"\n  {lines[li]}";
                        }
                    }
                    else
                    {
                        objJson = "  " + objJson.Replace("\n", "\n  ");
                    }
                    convertedItems.Add(objJson);
                }
                else
                {
                    convertedItems.Add($"  {trimmed}");
                }
            }
            jsonSb.AppendLine("[");
            jsonSb.Append(string.Join(",\n", convertedItems));
            jsonSb.Append("\n]");
            return jsonSb.ToString();
        }

        /// <summary>转义 JSON 字符串中的特殊字符</summary>
        private static string EscapeJsonString(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '\"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        /// <summary>将值智能处理：数字不加引号，其他加引号（显示用，不转义引号）</summary>
        private static void AppendJsonValue(StringBuilder sb, string val)
        {
            if (string.IsNullOrEmpty(val)) { sb.Append("\"\""); return; }
            // true/false/null
            if (val == "true" || val == "false" || val == "null") { sb.Append(val); return; }
            // 纯数字
            if (long.TryParse(val, out _) || double.TryParse(val, out _)) { sb.Append(val); return; }
            // 有 { 或 [ 的内容原样输出
            if (val.Contains('{') || val.Contains('[')) { sb.Append(val); return; }
            sb.Append('\"');
            sb.Append(val);
            sb.Append('\"');
        }

        // ==================== 混合内容格式化引擎 ====================

        /// <summary>片段类型</summary>
        private enum SegType { JsonBlock, KeyValuePair, QuotedString, Number, BooleanNull, PlainText }

        /// <summary>将已格式化文本（多行）渲染为带语法高亮的 RTF</summary>
        internal static string? BuildRtfForLine(string formattedText) => BuildRtfForLine(formattedText, Deadline.Default);

        internal static string? BuildRtfForLine(string formattedText, Deadline deadline)
        {
            // 超大文本跳过 RTF 着色，返回 null 表示用纯文本
            if (formattedText.Length > 512 * 1024) return null;

            var lines = formattedText.Split('\n');
            var sb = new StringBuilder();
            sb.AppendLine($@"{{\rtf1\ansi\ansicpg{Encoding.Default.CodePage}\deff0");
            sb.AppendLine($@"{{\fonttbl{{\f0\fnil\fcharset{Encoding.Default.CodePage} Consolas;}}}}");
            sb.AppendLine(BuildRtfColorTable());
            sb.Append(@"\f0\fs20 ");

            int lineIdx = 0;
            bool inJson = false;
            foreach (var rawLine in lines)
            {
                if (lineIdx++ % 256 == 0) deadline.ThrowIfExpired();

                sb.Append(@"\par ");
                string rl = rawLine.TrimEnd('\r');
                if (rl.Length == 0) { sb.Append(' '); continue; }

                string trimmed = rl.TrimStart();
                // 判断 JSON 块的开始/结束
                if (!inJson && trimmed.Length > 0 && (trimmed[0] is '{' or '['))
                    inJson = true;

                if (inJson)
                {
                    // JSON 块整体蓝色
                    sb.Append(@"\cf1 ");
                    sb.Append(EscapeRtf(rl));
                    if (trimmed.Length > 0 && (trimmed[^1] is '}' or ']'))
                        inJson = false;
                }
                else
                {
                    // 非 JSON 行 → 逐 token 语法着色
                    var tokens = TokenizeLine(rl, deadline);
                    foreach (var (type, text) in tokens)
                    {
                        string escaped = EscapeRtf(text);
                        switch (type)
                        {
                            case SegType.JsonBlock:
                                sb.Append(@"\cf1 ").Append(escaped.Replace("\n", @"\par "));
                                break;
                            case SegType.KeyValuePair:
                                int eqIdx = text.IndexOf('=');
                                if (eqIdx > 0)
                                {
                                    sb.Append(@"\cf5 ").Append(EscapeRtf(text[..eqIdx].TrimEnd()));
                                    sb.Append(@"\cf7 = ");
                                    sb.Append(@"\cf6 ").Append(EscapeRtf(text[(eqIdx + 1)..].TrimStart()));
                                }
                                else { sb.Append(@"\cf5 ").Append(escaped); }
                                break;
                            case SegType.QuotedString:
                                sb.Append(@"\cf2 ").Append(escaped);
                                break;
                            case SegType.Number:
                                sb.Append(@"\cf3 ").Append(escaped);
                                break;
                            case SegType.BooleanNull:
                                sb.Append(@"\b\cf4 ").Append(escaped).Append(@"\b0");
                                break;
                            default:
                                sb.Append(@"\cf7 ").Append(escaped);
                                break;
                        }
                    }
                }
            }
            sb.AppendLine("}");
            return sb.ToString();
        }

        /// <summary>按当前主题动态生成 RTF 色表：每个语法色都按 RichTextBox 底色(Surface)做 AA 对比校正，深色模式不会黑字压黑底。</summary>
        private static string BuildRtfColorTable()
        {
            var p = Theme.P;
            var c1 = Theme.EnsureContrast(Color.FromRgb(0, 122, 204), p.Surface);   // JSON 块
            var c2 = Theme.EnsureContrast(Color.FromRgb(22, 138, 8), p.Surface);     // 字符串
            var c3 = Theme.EnsureContrast(Color.FromRgb(156, 39, 176), p.Surface);   // 数字
            var c4 = p.Muted;                                                        // 布尔/null
            var c5 = Theme.EnsureContrast(Color.FromRgb(216, 67, 21), p.Surface);    // 键
            var c6 = Theme.EnsureContrast(Color.FromRgb(0, 121, 203), p.Surface);    // 值
            var c7 = p.Text;                                                         // 普通文本/分隔符
            return @"{\colortbl ;" +
                $"\\red{c1.R}\\green{c1.G}\\blue{c1.B};" +
                $"\\red{c2.R}\\green{c2.G}\\blue{c2.B};" +
                $"\\red{c3.R}\\green{c3.G}\\blue{c3.B};" +
                $"\\red{c4.R}\\green{c4.G}\\blue{c4.B};" +
                $"\\red{c5.R}\\green{c5.G}\\blue{c5.B};" +
                $"\\red{c6.R}\\green{c6.G}\\blue{c6.B};" +
                $"\\red{c7.R}\\green{c7.G}\\blue{c7.B};}}}}";
        }

        /// <summary>RTF 转义（WPF 的 RichTextBox 用 Unicode 转义显示非 ASCII 字符，避免中文乱码）</summary>
        private static string EscapeRtf(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var sb = new StringBuilder(text.Length * 2);
            foreach (char c in text)
            {
                switch (c)
                {
                    case '\\': sb.Append(@"\\"); break;
                    case '{': sb.Append(@"\{ "); break;
                    case '}': sb.Append(@"\} "); break;
                    case '\n': sb.Append(@"\par "); break;
                    case '\r': break;
                    default:
                        if (c < 128) sb.Append(c);
                        else sb.Append(@"\u").Append((short)c).Append('?');
                        break;
                }
            }
            return sb.ToString();
        }

        private static List<(SegType Type, string Text)> TokenizeLine(string line) => TokenizeLine(line, Deadline.Default);

        private static List<(SegType Type, string Text)> TokenizeLine(string line, Deadline deadline)
        {
            var result = new List<(SegType, string)>();
            int i = 0;
            while (i < line.Length)
            {
                if (i % 256 == 0) deadline.ThrowIfExpired();

                // 1) JSON 对象 { ... }
                if (line[i] == '{')
                {
                    int end = FindJsonEnd(line, i, '{', '}', deadline);
                    if (end > 0)
                    {
                        string raw = line.Substring(i, end - i + 1);
                        string beautified;
                        try { beautified = BeautifyJson(raw, deadline); }
                        catch { beautified = raw; }
                        result.Add((SegType.JsonBlock, beautified));
                        i = end + 1;
                        continue;
                    }
                }

                // 2) JSON 数组 [ ... ]
                if (line[i] == '[')
                {
                    int end = FindJsonEnd(line, i, '[', ']', deadline);
                    if (end > 0)
                    {
                        string raw = line.Substring(i, end - i + 1);
                        string beautified;
                        try { beautified = BeautifyJson(raw, deadline); }
                        catch { beautified = raw; }
                        result.Add((SegType.JsonBlock, beautified));
                        i = end + 1;
                        continue;
                    }
                }

                // 3) 键值对 key=value
                var rest = line.AsSpan(i);
                var kvM = System.Text.RegularExpressions.Regex.Match(rest.ToString(), @"^([\w.@\-]+)\s*=\s*([^,\s;\]\}\)]+)");
                if (kvM.Success && kvM.Groups[1].Value.Length > 0)
                {
                    result.Add((SegType.KeyValuePair, kvM.Value));
                    i += kvM.Length;
                    continue;
                }

                // 4) 引号字符串
                if (line[i] is '"' or '\'')
                {
                    char quote = line[i];
                    int end = i + 1;
                    while (end < line.Length && line[end] != quote)
                    {
                        if (line[end] == '\\') end++; // 跳过转义
                        end++;
                    }
                    if (end < line.Length) end++; // 闭合引号
                    result.Add((SegType.QuotedString, line.Substring(i, end - i)));
                    i = end;
                    continue;
                }

                // 5) 数字
                int numStart = i;
                if (line[i] == '-' && i + 1 < line.Length && char.IsDigit(line[i + 1])) i++;
                if (i < line.Length && char.IsDigit(line[i]))
                {
                    while (i < line.Length && (char.IsDigit(line[i]) || line[i] is '.' or 'e' or 'E' or '+' or '-' || line[i] == 'f' || line[i] == 'd' || line[i] == 'm'))
                    {
                        if ((line[i] is '+' or '-') && i > numStart && line[i - 1] is not 'e' and not 'E')
                        {
                            // +/- not preceded by scientific notation → end of number
                            break;
                        }
                        i++;
                    }
                    // 回退: 纯数字不应该包含字母后缀（除了 e/E/f/d/m）
                    while (i > numStart + 1 && !char.IsDigit(line[i - 1]) && line[i - 1] is not '.' and not 'f' and not 'd' and not 'm')
                        i--;
                    result.Add((SegType.Number, line.Substring(numStart, i - numStart)));
                    continue;
                }
                i = numStart; // 不是数字，回退

                // 6) true / false / null
                if (i + 3 <= line.Length)
                {
                    var sub = line.AsSpan(i);
                    if (sub.StartsWith("true") || sub.StartsWith("null") ||
                        (sub.Length >= 5 && sub.StartsWith("false")))
                    {
                        int kwLen = sub.StartsWith("false") ? 5 : 4;
                        result.Add((SegType.BooleanNull, line.Substring(i, kwLen)));
                        i += kwLen;
                        continue;
                    }
                }

                // 7) 普通文本 — 累积到遇到特殊字符为止
                int ps = i;
                while (i < line.Length)
                {
                    char c = line[i];
                    if (c is '{' or '[' or '"' or '\'') break;
                    // 检查是否是 KV 起始: word 后跟 =
                    if (char.IsLetterOrDigit(c) || c is '-' or '.' or '@' or '_')
                    {
                        int j = i;
                        while (j < line.Length && (char.IsLetterOrDigit(line[j]) || line[j] is '.' or '-' or '@' or '_')) j++;
                        if (j < line.Length && line[j] == '=')
                        {
                            // 后面有 =，让 KV 匹配器处理
                            break;
                        }
                    }
                    // 检查是否是数字/关键词起始
                    if (char.IsDigit(c)) break;
                    if (c == '-' && i + 1 < line.Length && char.IsDigit(line[i + 1])) break;
                    if ((c == 't' && i + 3 < line.Length && line.AsSpan(i, 4).SequenceEqual("true")) ||
                        (c == 'f' && i + 4 < line.Length && line.AsSpan(i, 5).SequenceEqual("false")) ||
                        (c == 'n' && i + 3 < line.Length && line.AsSpan(i, 4).SequenceEqual("null")))
                        break;
                    i++;
                }
                if (i > ps)
                    result.Add((SegType.PlainText, line.Substring(ps, i - ps)));
            }
            return result;
        }

        /// <summary>找到匹配的括号结束位置，支持嵌套（无超时版本，供 TokenizeLine 等调用）</summary>
        private static int FindJsonEnd(string s, int start, char open, char close) => FindJsonEnd(s, start, open, close, Deadline.Default);

        /// <summary>找到匹配的括号结束位置，支持嵌套，带超时检查</summary>
        private static int FindJsonEnd(string s, int start, char open, char close, Deadline deadline)
        {
            if (start >= s.Length || s[start] != open) return -1;
            int depth = 1;
            bool inString = false;
            char stringChar = '\0';
            for (int i = start + 1; i < s.Length; i++)
            {
                if (i % 512 == 0) deadline.ThrowIfExpired();
                if (inString)
                {
                    if (s[i] == '\\') { i++; continue; }
                    if (s[i] == stringChar) inString = false;
                    continue;
                }
                if (s[i] is '"' or '\'') { inString = true; stringChar = s[i]; continue; }
                if (s[i] == open) { depth++; continue; }
                if (s[i] == close) { depth--; if (depth == 0) return i; }
            }
            return -1;
        }

        /// <summary>美化 JSON 片段（缩进展开）</summary>
        private static string BeautifyJson(string json) => BeautifyJson(json, Deadline.Default);

        private static string BeautifyJson(string json, Deadline deadline)
        {
            deadline.ThrowIfExpired();
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                return System.Text.Json.JsonSerializer.Serialize(doc.RootElement,
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            }
            catch
            {
                return json; // 解析失败则原样保留
            }
        }
    }
}
