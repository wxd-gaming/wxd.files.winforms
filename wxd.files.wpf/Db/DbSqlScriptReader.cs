using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace wxd.files.winforms
{
    /// <summary>脚本批次：一段可独立执行的 SQL + 它在文件里的起始行号（从 1 开始）。</summary>
    internal sealed class DbSqlBatch
    {
        public string Sql { get; init; } = "";
        public int Line { get; init; }
    }

    /// <summary>
    /// SQL 脚本流式拆批：逐行读取，不把整个文件读进内存；支持 MySQL 的 DELIMITER 切换与
    /// SQL Server 的 GO 行分隔；字符串、反引号与注释里的分隔符不拆。每批带起始行号，供执行日志定位。
    /// </summary>
    internal static class DbSqlScriptReader
    {
        public static IEnumerable<DbSqlBatch> ReadBatches(string path)
        {
            using var reader = new StreamReader(path, detectEncodingFromByteOrderMarks: true);
            foreach (DbSqlBatch batch in ReadBatches(reader)) yield return batch;
        }

        /// <summary>从内存文本拆批（SQL 编辑器执行用）；规则与文件一致，支持 DELIMITER 与 GO。</summary>
        public static IEnumerable<DbSqlBatch> ReadBatchesFromText(string? sql)
        {
            if (string.IsNullOrEmpty(sql)) yield break;
            using var reader = new StringReader(sql);
            foreach (DbSqlBatch batch in ReadBatches(reader)) yield return batch;
        }

        public static IEnumerable<DbSqlBatch> ReadBatches(TextReader reader)
        {
            var buffer = new StringBuilder();
            string delimiter = ";";
            int lineNo = 0;
            int statementStart = 1;
            bool inSingle = false, inDouble = false, inBacktick = false, inBlock = false;

            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                lineNo++;
                string trimmed = line.Trim();
                bool inLiteral = inSingle || inDouble || inBacktick || inBlock;

                if (!inLiteral && trimmed.Length > 0)
                {
                    if (IsDelimiterDirective(trimmed, out string? nextDelimiter))
                    {
                        if (HasContent(buffer)) yield return Make(buffer, statementStart);
                        buffer.Clear();
                        delimiter = nextDelimiter!;
                        continue;
                    }
                    if (string.Equals(trimmed, "GO", StringComparison.OrdinalIgnoreCase))
                    {
                        if (HasContent(buffer)) yield return Make(buffer, statementStart);
                        buffer.Clear();
                        continue;
                    }
                }

                if (buffer.ToString().Trim().Length == 0)
                {
                    buffer.Clear();
                    statementStart = lineNo;
                }

                int i = 0;
                while (i < line.Length)
                {
                    char c = line[i];
                    char next = i + 1 < line.Length ? line[i + 1] : '\0';

                    if (inBlock)
                    {
                        if (c == '*' && next == '/')
                        {
                            buffer.Append("*/");
                            inBlock = false;
                            i += 2;
                            continue;
                        }
                        buffer.Append(c);
                        i++;
                        continue;
                    }

                    if (inSingle || inDouble || inBacktick)
                    {
                        char quote = inSingle ? '\'' : (inDouble ? '"' : '`');
                        buffer.Append(c);
                        if (inSingle && c == '\\' && i + 1 < line.Length)
                        {
                            buffer.Append(next);
                            i += 2;
                            continue;
                        }
                        if (c == quote)
                        {
                            if (next == quote)
                            {
                                buffer.Append(next);
                                i += 2;
                                continue;
                            }
                            inSingle = inDouble = inBacktick = false;
                        }
                        i++;
                        continue;
                    }

                    if (c == '\'') { inSingle = true; buffer.Append(c); i++; continue; }
                    if (c == '"') { inDouble = true; buffer.Append(c); i++; continue; }
                    if (c == '`') { inBacktick = true; buffer.Append(c); i++; continue; }

                    // 行注释：本行剩余内容原样收进缓冲，但不再参与分隔符判断
                    if ((c == '-' && next == '-') || c == '#')
                    {
                        buffer.Append(line, i, line.Length - i);
                        i = line.Length;
                        continue;
                    }

                    if (c == '/' && next == '*')
                    {
                        inBlock = true;
                        buffer.Append("/*");
                        i += 2;
                        continue;
                    }

                    if (MatchesDelimiter(line, i, delimiter))
                    {
                        if (HasContent(buffer)) yield return Make(buffer, statementStart);
                        buffer.Clear();
                        i += delimiter.Length;
                        statementStart = lineNo;
                        continue;
                    }

                    buffer.Append(c);
                    i++;
                }

                buffer.Append('\n');
            }

            if (HasContent(buffer)) yield return Make(buffer, statementStart);
        }

        private static bool HasContent(StringBuilder buffer) => !IsCommentOnly(buffer.ToString());

        /// <summary>整段只有空白与注释时返回 true；这种批次不该送去执行。</summary>
        private static bool IsCommentOnly(string sql)
        {
            int i = 0;
            while (i < sql.Length)
            {
                char c = sql[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if ((c == '-' && i + 1 < sql.Length && sql[i + 1] == '-') || c == '#')
                {
                    int nl = sql.IndexOf('\n', i);
                    if (nl < 0) return true;
                    i = nl + 1;
                    continue;
                }
                if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
                {
                    int end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (end < 0) return true;
                    i = end + 2;
                    continue;
                }
                return false;
            }
            return true;
        }

        private static DbSqlBatch Make(StringBuilder buffer, int line)
            => new() { Sql = buffer.ToString().Trim(), Line = line };

        private static bool MatchesDelimiter(string line, int index, string delimiter)
            => delimiter.Length > 0 && index + delimiter.Length <= line.Length &&
               string.CompareOrdinal(line, index, delimiter, 0, delimiter.Length) == 0;

        private static bool IsDelimiterDirective(string trimmed, out string? delimiter)
        {
            delimiter = null;
            const string key = "DELIMITER";
            if (!trimmed.StartsWith(key, StringComparison.OrdinalIgnoreCase)) return false;
            if (trimmed.Length == key.Length || !char.IsWhiteSpace(trimmed[key.Length])) return false;
            string rest = trimmed[key.Length..].Trim();
            if (rest.Length == 0) return false;
            delimiter = rest;
            return true;
        }
    }
}
