using System;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    internal enum DbExportFormat
    {
        Csv,
        Json,
        Markdown,
        Insert
    }

    /// <summary>结果集导出：CSV / JSON / Markdown / SQL INSERT，文本生成与落盘。</summary>
    internal static class DbExport
    {
        /// <summary>导出全部数据时的行数上限；超过会提示已截断。</summary>
        public const int MaxExportRows = 100000;

        public static string ExtensionOf(DbExportFormat format) => format switch
        {
            DbExportFormat.Csv => "csv",
            DbExportFormat.Json => "json",
            DbExportFormat.Markdown => "md",
            _ => "sql"
        };

        public static string LabelOf(DbExportFormat format) => format switch
        {
            DbExportFormat.Csv => "CSV",
            DbExportFormat.Json => "JSON",
            DbExportFormat.Markdown => "Markdown",
            _ => "SQL INSERT"
        };

        /// <summary>往菜单里挂四个格式项；onPick 收到被选中的格式。</summary>
        public static void AddFormatItems(MenuItem parent, Action<DbExportFormat> onPick)
        {
            foreach (DbExportFormat format in new[] { DbExportFormat.Csv, DbExportFormat.Json, DbExportFormat.Markdown, DbExportFormat.Insert })
            {
                DbExportFormat picked = format;
                var item = new MenuItem { Header = LabelOf(picked) };
                item.Click += (_, _) => onPick(picked);
                parent.Items.Add(item);
            }
        }

        public static string Build(DbExportFormat format, DbQueryResult result, string table)
            => format switch
            {
                DbExportFormat.Csv => ToCsv(result),
                DbExportFormat.Json => ToJson(result),
                DbExportFormat.Markdown => ToMarkdown(result),
                _ => ToInsert(result, table)
            };

        /// <summary>弹保存对话框并写盘；用户取消时返回 false 且 path/error 皆空。</summary>
        public static bool TrySave(Window? owner, string baseName, DbExportFormat format, string content,
            out string path, out string error)
        {
            path = "";
            error = "";
            string ext = ExtensionOf(format);
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出结果",
                Filter = $"{LabelOf(format)} 文件 (*.{ext})|*.{ext}|所有文件 (*.*)|*.*",
                FileName = SanitizeFileName(baseName) + "." + ext
            };
            if (dialog.ShowDialog(owner) != true) return false;
            path = dialog.FileName;
            // CSV 带 BOM，Excel 双击不乱码；其余用无 BOM 的 UTF-8
            var encoding = format == DbExportFormat.Csv
                ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)
                : new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            return AtomicFileWriter.TryWriteAllText(path, content, encoding, out error);
        }

        private static string SanitizeFileName(string name)
        {
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
                sb.Append(Array.IndexOf(System.IO.Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
            string text = sb.ToString().Trim();
            return text.Length == 0 ? "export" : text;
        }

        public static string ToCsv(DbQueryResult result)
        {
            var sb = new StringBuilder();
            for (int c = 0; c < result.Columns.Count; c++)
            {
                if (c > 0) sb.Append(',');
                sb.Append(CsvField(result.Columns[c].Name));
            }
            sb.Append("\r\n");
            foreach (object?[] row in result.Rows)
            {
                for (int c = 0; c < result.Columns.Count; c++)
                {
                    if (c > 0) sb.Append(',');
                    object? value = c < row.Length ? row[c] : null;
                    sb.Append(CsvField(DbValueFormatter.IsNull(value) ? "" : DbValueFormatter.Format(value)));
                }
                sb.Append("\r\n");
            }
            return sb.ToString();
        }

        private static string CsvField(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            bool quote = text.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0;
            return quote ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
        }

        public static string ToJson(DbQueryResult result)
        {
            var sb = new StringBuilder();
            sb.Append("[\n");
            for (int r = 0; r < result.Rows.Count; r++)
            {
                object?[] row = result.Rows[r];
                sb.Append("  {");
                for (int c = 0; c < result.Columns.Count; c++)
                {
                    if (c > 0) sb.Append(", ");
                    sb.Append(JsonString(result.Columns[c].Name)).Append(": ");
                    sb.Append(JsonValue(c < row.Length ? row[c] : null));
                }
                sb.Append('}');
                if (r < result.Rows.Count - 1) sb.Append(',');
                sb.Append('\n');
            }
            sb.Append("]\n");
            return sb.ToString();
        }

        private static string JsonValue(object? value)
        {
            if (DbValueFormatter.IsNull(value)) return "null";
            switch (value)
            {
                case bool b:
                    return b ? "true" : "false";
                case byte or sbyte or short or ushort or int or uint or long or ulong:
                    return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0";
                case float f:
                    return f.ToString("R", CultureInfo.InvariantCulture);
                case double d:
                    return d.ToString("R", CultureInfo.InvariantCulture);
                case decimal m:
                    return m.ToString(CultureInfo.InvariantCulture);
                default:
                    return JsonString(DbValueFormatter.Format(value));
            }
        }

        private static string JsonString(string? text)
        {
            var sb = new StringBuilder((text?.Length ?? 0) + 2);
            sb.Append('"');
            foreach (char c in text ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        public static string ToMarkdown(DbQueryResult result)
        {
            var sb = new StringBuilder();
            sb.Append('|');
            foreach (var col in result.Columns) sb.Append(' ').Append(MarkdownCell(col.Name)).Append(" |");
            sb.Append('\n').Append('|');
            foreach (var _ in result.Columns) sb.Append(" --- |");
            sb.Append('\n');
            foreach (object?[] row in result.Rows)
            {
                sb.Append('|');
                for (int c = 0; c < result.Columns.Count; c++)
                {
                    object? value = c < row.Length ? row[c] : null;
                    string text = DbValueFormatter.IsNull(value) ? "NULL" : DbValueFormatter.Format(value);
                    sb.Append(' ').Append(MarkdownCell(text)).Append(" |");
                }
                sb.Append('\n');
            }
            return sb.ToString();
        }

        private static string MarkdownCell(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text!.Replace("|", "\\|").Replace("\r\n", "<br>").Replace("\n", "<br>").Replace("\r", "<br>");
        }

        public static string ToInsert(DbQueryResult result, string table)
        {
            var sb = new StringBuilder();
            sb.Append("-- ").Append(result.Rows.Count.ToString(CultureInfo.InvariantCulture)).Append(" 行\n");
            if (result.Columns.Count == 0) return sb.ToString();
            string target = QuoteQualified(table);
            const int batch = 500;
            for (int start = 0; start < result.Rows.Count; start += batch)
            {
                int end = Math.Min(result.Rows.Count, start + batch);
                sb.Append("INSERT INTO ").Append(target).Append(" (");
                for (int c = 0; c < result.Columns.Count; c++)
                {
                    if (c > 0) sb.Append(", ");
                    sb.Append(DbValueFormatter.QuoteIdentifier(result.Columns[c].Name));
                }
                sb.Append(") VALUES\n");
                for (int r = start; r < end; r++)
                {
                    object?[] row = result.Rows[r];
                    sb.Append('(');
                    for (int c = 0; c < result.Columns.Count; c++)
                    {
                        if (c > 0) sb.Append(", ");
                        sb.Append(DbValueFormatter.ToSqlLiteral(c < row.Length ? row[c] : null));
                    }
                    sb.Append(')');
                    sb.Append(r < end - 1 ? ",\n" : ";\n");
                }
            }
            return sb.ToString();
        }

        private static string QuoteQualified(string table)
        {
            string name = (table ?? "").Trim();
            if (name.Length == 0) return "`table`";
            var parts = name.Split('.', StringSplitOptions.RemoveEmptyEntries);
            var sb = new StringBuilder();
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0) sb.Append('.');
                sb.Append(DbValueFormatter.QuoteIdentifier(parts[i].Trim()));
            }
            return sb.ToString();
        }
    }
}
