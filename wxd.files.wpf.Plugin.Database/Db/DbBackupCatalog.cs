using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace wxd.files.winforms
{
    /// <summary>备份与恢复的纯逻辑：体积/摘要展示、目标库名校验、恢复时改写脚本里的 USE 语句。</summary>
    internal static class DbBackupCatalog
    {
        private static readonly string[] SizeUnits = { "B", "KB", "MB", "GB", "TB" };

        /// <summary>把字节数格式化成 0 B / 1.2 KB / 3.4 MB 这类短文本。</summary>
        public static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "0 B";
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < SizeUnits.Length - 1)
            {
                value /= 1024;
                unit++;
            }
            return unit == 0
                ? bytes.ToString("N0", CultureInfo.InvariantCulture) + " B"
                : value.ToString("0.#", CultureInfo.InvariantCulture) + " " + SizeUnits[unit];
        }

        /// <summary>列表里的一行摘要：库 · 内容 · 对象数 · 行数 · 体积。</summary>
        public static string Summary(DbBackupEntry entry)
        {
            string content = string.IsNullOrWhiteSpace(entry.Content) ? "SQL" : entry.Content;
            return entry.Database + " · " + content +
                   " · " + entry.Tables.ToString(CultureInfo.InvariantCulture) + " 个对象" +
                   " · " + entry.Rows.ToString("N0", CultureInfo.InvariantCulture) + " 行" +
                   " · " + FormatSize(entry.SizeBytes);
        }

        /// <summary>列表里的第二行：时间 · 连接 · 文件路径。</summary>
        public static string Detail(DbBackupEntry entry)
        {
            string time = entry.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            string conn = string.IsNullOrWhiteSpace(entry.Connection) ? "" : entry.Connection + " · ";
            return time + " · " + conn + entry.FilePath;
        }

        /// <summary>目标库名校验：非空、不超过 64 字符、不含点 / 反引号 / 控制字符。</summary>
        public static bool ValidateTargetDatabase(string? name, out string error)
        {
            string text = (name ?? "").Trim();
            if (text.Length == 0)
            {
                error = "目标库名不能为空";
                return false;
            }
            if (text.Length > 64)
            {
                error = "目标库名不能超过 64 个字符";
                return false;
            }
            foreach (char c in text)
            {
                if (c == '.' || c == '`' || char.IsControl(c))
                {
                    error = "目标库名不能包含点、反引号或控制字符";
                    return false;
                }
            }
            error = "";
            return true;
        }

        public static string UseSql(string database)
            => "USE " + DbValueFormatter.QuoteIdentifier(database) + ";";

        /// <summary>
        /// 恢复脚本里的 USE 语句改写到目标库（不区分大小写，忽略前导空白）；
        /// 不是 USE 语句时返回 false 且 rewritten 为空。
        /// </summary>
        public static bool TryRewriteUse(string? sql, string targetDatabase, out string rewritten)
        {
            rewritten = "";
            if (!ValidateTargetDatabase(targetDatabase, out string error))
                throw new ArgumentException(error, nameof(targetDatabase));
            string text = (sql ?? "").TrimStart();
            if (text.Length <= 3) return false;
            if (!text.StartsWith("USE", StringComparison.OrdinalIgnoreCase)) return false;
            if (!char.IsWhiteSpace(text[3])) return false;
            rewritten = UseSql(targetDatabase.Trim());
            return true;
        }

        private static readonly Regex QualifiedInsert = new(
            @"^(?<lead>\s*INSERT\s+INTO\s+)`(?:[^`]|``)+`\s*\.\s*(?<rest>`.*)$",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

        /// <summary>
        /// 旧版导出脚本里的写入语句带库名限定（INSERT INTO `库`.`表` ...）；恢复时去掉库名前缀，
        /// 交给当前的 USE（已改写到目标库）决定落库，避免数据仍写回原库。不是这种语句时返回 false。
        /// </summary>
        public static bool TryRewriteQualifiedInsert(string? sql, out string rewritten)
        {
            rewritten = "";
            if (string.IsNullOrEmpty(sql)) return false;
            Match match = QualifiedInsert.Match(sql);
            if (!match.Success) return false;
            rewritten = match.Groups["lead"].Value + match.Groups["rest"].Value;
            return true;
        }
    }
}
