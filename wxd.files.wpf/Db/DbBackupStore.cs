using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace wxd.files.winforms
{
    /// <summary>一条备份记录：哪次导出、哪个库、导出成什么文件、多少对象与行、文件大小。</summary>
    internal sealed class DbBackupEntry
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public string Connection { get; set; } = "";
        public string Database { get; set; } = "";
        public string FilePath { get; set; } = "";
        public string Content { get; set; } = "";
        public int Tables { get; set; }
        public long Rows { get; set; }
        public long SizeBytes { get; set; }
    }

    internal sealed class DbBackupFile
    {
        public List<DbBackupEntry> Entries { get; set; } = new();
    }

    /// <summary>
    /// 备份历史存储：.wxd-work/db-backups.json，原子写；只登记 SQL 导出生成的备份文件，
    /// 删除记录不会删除磁盘上的文件。超过上限按时间淘汰最旧记录。
    /// </summary>
    internal sealed class DbBackupStore
    {
        public const int MaxEntries = 200;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        public string FilePath { get; }

        public DbBackupStore(string? filePath = null)
        {
            FilePath = string.IsNullOrWhiteSpace(filePath)
                ? Path.Combine(AppContext.BaseDirectory, ".wxd-work", "db-backups.json")
                : filePath;
        }

        public DbBackupFile Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return new DbBackupFile();
                var file = JsonSerializer.Deserialize<DbBackupFile>(File.ReadAllText(FilePath), JsonOptions);
                if (file == null) return new DbBackupFile();
                file.Entries ??= new List<DbBackupEntry>();
                return file;
            }
            catch
            {
                return new DbBackupFile();
            }
        }

        public bool Save(DbBackupFile file, out string error)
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

        /// <summary>追加一条备份记录到最前面，超过上限淘汰最旧记录。</summary>
        public bool Append(DbBackupEntry entry, out string error)
        {
            var file = Load();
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

        public bool Clear(out string error)
        {
            var file = Load();
            file.Entries = new List<DbBackupEntry>();
            return Save(file, out error);
        }
    }
}
