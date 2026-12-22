using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace wxd.files.winforms
{
    /// <summary>一条保存的查询：名字、SQL、当时用的连接与库。</summary>
    internal sealed class DbSavedQuery
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public string Sql { get; set; } = "";
        public string Connection { get; set; } = "";
        public string Database { get; set; } = "";
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime UpdatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>查询库文件内容。</summary>
    internal sealed class DbSavedQueryFile
    {
        public List<DbSavedQuery> Items { get; set; } = new();
    }

    /// <summary>
    /// 保存的查询存储：.wxd-work/db-saved-queries.json，原子写。
    /// 与执行历史的区别：历史是流水（会淘汰、会被清空），查询库是用户主动留存的内容，只按名字覆盖或显式删除。
    /// 读失败时回退空库，不影响查询本身。
    /// </summary>
    internal sealed class DbSavedQueryStore
    {
        public const int MaxEntries = 500;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        public string FilePath { get; }

        public DbSavedQueryStore(string? filePath = null)
        {
            FilePath = string.IsNullOrWhiteSpace(filePath)
                ? Path.Combine(AppContext.BaseDirectory, ".wxd-work", "db-saved-queries.json")
                : filePath;
        }

        public DbSavedQueryFile Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return new DbSavedQueryFile();
                var file = JsonSerializer.Deserialize<DbSavedQueryFile>(File.ReadAllText(FilePath), JsonOptions);
                if (file == null) return new DbSavedQueryFile();
                file.Items ??= new List<DbSavedQuery>();
                return file;
            }
            catch
            {
                return new DbSavedQueryFile();
            }
        }

        public bool Save(DbSavedQueryFile file, out string error)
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

        /// <summary>
        /// 存入一条查询。名字已存在时覆盖那一条（保留原 Id 与创建时间），overwritten 返回是否发生了覆盖。
        /// 超过上限时淘汰最久没更新的一条。
        /// </summary>
        public bool Add(DbSavedQuery entry, out string error, out bool overwritten)
        {
            overwritten = false;
            var file = Load();
            var existing = file.Items.Find(i =>
                string.Equals(i.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.Sql = entry.Sql;
                existing.Connection = entry.Connection;
                existing.Database = entry.Database;
                existing.UpdatedAt = DateTime.Now;
                overwritten = true;
            }
            else
            {
                file.Items.Insert(0, entry);
                if (file.Items.Count > MaxEntries)
                    file.Items.RemoveRange(MaxEntries, file.Items.Count - MaxEntries);
            }
            return Save(file, out error);
        }

        /// <summary>改名；与别的条目重名时拒绝并返回 false。</summary>
        public bool Rename(string id, string name, out string error)
        {
            var file = Load();
            var target = file.Items.Find(i => string.Equals(i.Id, id, StringComparison.Ordinal));
            if (target == null)
            {
                error = "条目不存在";
                return false;
            }
            if (file.Items.Exists(i =>
                    !string.Equals(i.Id, id, StringComparison.Ordinal) &&
                    string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                error = "已有同名查询";
                return false;
            }
            target.Name = name;
            target.UpdatedAt = DateTime.Now;
            return Save(file, out error);
        }

        public bool Remove(string id, out string error)
        {
            var file = Load();
            file.Items.RemoveAll(i => string.Equals(i.Id, id, StringComparison.Ordinal));
            return Save(file, out error);
        }

        /// <summary>给「存为查询」预填名字：取第一行有效 SQL（跳过空行与注释行），最多 40 个字符。</summary>
        public static string SuggestName(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql)) return "未命名查询";
            foreach (string raw in (sql ?? "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                // 注释行不是 SQL，跳过；否则名字会变成注释内容。
                if (line.StartsWith("--", StringComparison.Ordinal) ||
                    line.StartsWith("#", StringComparison.Ordinal) ||
                    line.StartsWith("/*", StringComparison.Ordinal) ||
                    line.StartsWith("*", StringComparison.Ordinal))
                    continue;
                line = line.Replace('\t', ' ').Replace('\r', ' ');
                while (line.Contains("  ")) line = line.Replace("  ", " ");
                if (line.Length > 40) line = line[..40].TrimEnd() + "…";
                return line;
            }
            return "未命名查询";
        }
    }
}
