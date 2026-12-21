using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace wxd.files.winforms
{
    /// <summary>一条 SQL 执行历史：时间、连接、库、SQL、耗时与结果摘要。</summary>
    internal sealed class DbHistoryEntry
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public DateTime ExecutedAt { get; set; } = DateTime.Now;
        public string Connection { get; set; } = "";
        public string Database { get; set; } = "";
        public string Sql { get; set; } = "";
        public double ElapsedMs { get; set; }
        public bool Success { get; set; }
        public string Error { get; set; } = "";
        public int StatementCount { get; set; }
        public long Rows { get; set; }
    }

    /// <summary>历史文件内容：条目 + 是否在落盘时把字面量脱敏。</summary>
    internal sealed class DbHistoryFile
    {
        public bool MaskLiterals { get; set; }
        public List<DbHistoryEntry> Entries { get; set; } = new();
    }

    /// <summary>
    /// SQL 执行历史存储：.wxd-work/db-history.json，原子写；超过上限按时间淘汰最旧条目。
    /// 读失败时回退空历史，不影响查询本身。
    /// </summary>
    internal sealed class DbHistoryStore
    {
        public const int MaxEntries = 500;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        public string FilePath { get; }

        public DbHistoryStore(string? filePath = null)
        {
            FilePath = string.IsNullOrWhiteSpace(filePath)
                ? Path.Combine(AppContext.BaseDirectory, ".wxd-work", "db-history.json")
                : filePath;
        }

        public DbHistoryFile Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return new DbHistoryFile();
                var file = JsonSerializer.Deserialize<DbHistoryFile>(File.ReadAllText(FilePath), JsonOptions);
                if (file == null) return new DbHistoryFile();
                file.Entries ??= new List<DbHistoryEntry>();
                return file;
            }
            catch
            {
                return new DbHistoryFile();
            }
        }

        public bool Save(DbHistoryFile file, out string error)
        {
            try
            {
                var dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string json = JsonSerializer.Serialize(file, JsonOptions);
                return AtomicFileWriter.TryWriteAllText(FilePath, json, out error);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>追加一条历史（按文件开关脱敏），超过上限淘汰最旧条目。</summary>
        public bool Append(DbHistoryEntry entry, out string error)
        {
            var file = Load();
            if (file.MaskLiterals) entry.Sql = MaskLiterals(entry.Sql);
            file.Entries.Insert(0, entry);
            if (file.Entries.Count > MaxEntries)
                file.Entries.RemoveRange(MaxEntries, file.Entries.Count - MaxEntries);
            return Save(file, out error);
        }

        public bool Remove(string id, out string error)
        {
            var file = Load();
            file.Entries.RemoveAll(e => string.Equals(e.Id, id, StringComparison.Ordinal));
            return Save(file, out error);
        }

        /// <summary>清空历史但保留脱敏开关。</summary>
        public bool Clear(out string error)
        {
            var file = Load();
            file.Entries = new List<DbHistoryEntry>();
            return Save(file, out error);
        }

        /// <summary>
        /// 把字符串与数字字面量替换成 ?，保留语句结构、注释与标识符（反引号内容原样保留）。
        /// </summary>
        public static string MaskLiterals(string sql)
        {
            if (string.IsNullOrEmpty(sql)) return sql ?? "";
            var sb = new StringBuilder(sql.Length);
            int i = 0;
            while (i < sql.Length)
            {
                char c = sql[i];

                // 行注释：-- 或 #，原样保留到行尾
                if ((c == '-' && i + 1 < sql.Length && sql[i + 1] == '-') || c == '#')
                {
                    int nl = sql.IndexOf('\n', i);
                    if (nl < 0) { sb.Append(sql, i, sql.Length - i); break; }
                    sb.Append(sql, i, nl - i + 1);
                    i = nl + 1;
                    continue;
                }

                // 块注释：/* ... */
                if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
                {
                    int end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (end < 0) { sb.Append(sql, i, sql.Length - i); break; }
                    sb.Append(sql, i, end + 2 - i);
                    i = end + 2;
                    continue;
                }

                // 反引号是标识符，原样保留
                if (c == '`')
                {
                    int end = sql.IndexOf('`', i + 1);
                    if (end < 0) { sb.Append(sql, i, sql.Length - i); break; }
                    sb.Append(sql, i, end + 1 - i);
                    i = end + 1;
                    continue;
                }

                // 单/双引号字符串：整段替换成 '?'
                if (c == '\'' || c == '"')
                {
                    sb.Append(c);
                    i++;
                    while (i < sql.Length)
                    {
                        if (sql[i] == '\\' && i + 1 < sql.Length) { i += 2; continue; }
                        if (sql[i] == c)
                        {
                            if (i + 1 < sql.Length && sql[i + 1] == c) { i += 2; continue; }
                            i++;
                            break;
                        }
                        i++;
                    }
                    sb.Append('?').Append(c);
                    continue;
                }

                // 数字字面量：前面不是标识符字符才算
                if (char.IsDigit(c) &&
                    (i == 0 || !(char.IsLetterOrDigit(sql[i - 1]) || sql[i - 1] == '_' || sql[i - 1] == '$')))
                {
                    while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] == '.')) i++;
                    sb.Append('?');
                    continue;
                }

                sb.Append(c);
                i++;
            }
            return sb.ToString();
        }
    }
}
