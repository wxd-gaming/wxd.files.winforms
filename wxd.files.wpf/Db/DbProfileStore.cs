using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace wxd.files.winforms
{
    /// <summary>连接档案存储：.wxd-work/db-connections.json，原子写；密码字段已是 DPAPI 密文。</summary>
    internal sealed class DbProfileStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        public string FilePath { get; }

        public DbProfileStore(string? filePath = null)
        {
            FilePath = string.IsNullOrWhiteSpace(filePath)
                ? Path.Combine(AppContext.BaseDirectory, ".wxd-work", "db-connections.json")
                : filePath;
        }

        public List<DbConnectionProfile> Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return new List<DbConnectionProfile>();
                string json = File.ReadAllText(FilePath);
                var list = JsonSerializer.Deserialize<List<DbConnectionProfile>>(json, JsonOptions);
                if (list == null) return new List<DbConnectionProfile>();
                foreach (var p in list)
                {
                    if (string.IsNullOrWhiteSpace(p.Id)) p.Id = Guid.NewGuid().ToString("N");
                    if (string.IsNullOrWhiteSpace(p.ProviderId)) p.ProviderId = "mysql";
                    var provider = DbProviderCatalog.Get(p.ProviderId);
                    p.ProviderId = provider.ProviderId;
                    if (p.Port <= 0 || p.Port > 65535) p.Port = provider.DefaultPort;
                    if (string.IsNullOrWhiteSpace(p.SslMode)) p.SslMode = provider.DefaultSslMode;
                    if (p.ConnectTimeoutSeconds <= 0) p.ConnectTimeoutSeconds = 15;
                    // 手工改过的配置文件里分组串可能带全角冒号或空层级，统一规整
                    p.Group = DbConnectionProfile.NormalizeGroup(p.Group);
                }
                return list;
            }
            catch
            {
                return new List<DbConnectionProfile>();
            }
        }

        public bool Save(List<DbConnectionProfile> profiles, out string error)
        {
            try
            {
                var dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string json = JsonSerializer.Serialize(profiles, JsonOptions);
                return AtomicFileWriter.TryWriteAllText(FilePath, json, out error);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }
}
