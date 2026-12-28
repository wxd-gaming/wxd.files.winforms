using System;
using System.IO;
using System.Text.Json;

namespace wxd.files.winforms
{
    /// <summary>一个已打开页签的快照：SQL 页签存文本，表/视图/库列表页签存定位信息。</summary>
    internal sealed class DbTabState
    {
        /// <summary>sql / table / view / list。</summary>
        public string Kind { get; set; } = "sql";
        public string Sql { get; set; } = "";
        /// <summary>SQL 文本超过落盘上限时置 true：页签照常恢复成空页签，不写超大文本。</summary>
        public bool SqlOmitted { get; set; }
        public string Database { get; set; } = "";
        public string Table { get; set; } = "";
        public bool IsView { get; set; }
    }

    /// <summary>数据库窗口界面状态：上次连接的档案、左右栏开关与右栏模式/宽度，下次打开时恢复。</summary>
    internal sealed class DbUiState
    {
        public string LastProfileId { get; set; } = "";
        /// <summary>最近一次打开/保存的 SQL 文件；下次启动时载入第一个 SQL 页签。</summary>
        public string LastSqlFile { get; set; } = "";
        public bool SidebarVisible { get; set; } = true;
        public bool RightPanelVisible { get; set; } = true;
        public string RightPanelMode { get; set; } = "info";
        public double RightPanelWidth { get; set; } = 360;
        /// <summary>上次关闭时的页签快照；为空时按老行为只开一个 SQL 页签。</summary>
        public List<DbTabState> Tabs { get; set; } = new();
        /// <summary>上次关闭时的选中页签下标；越界时保持默认选中。</summary>
        public int ActiveTabIndex { get; set; } = -1;
    }

    /// <summary>界面状态存储：.wxd-work/db-ui-state.json，原子写；读失败时回退默认值。</summary>
    internal sealed class DbUiStateStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        public string FilePath { get; }

        public DbUiStateStore(string? filePath = null)
        {
            FilePath = string.IsNullOrWhiteSpace(filePath)
                ? Path.Combine(AppContext.BaseDirectory, ".wxd-work", "db-ui-state.json")
                : filePath;
        }

        public DbUiState Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return new DbUiState();
                var state = JsonSerializer.Deserialize<DbUiState>(File.ReadAllText(FilePath), JsonOptions);
                return state ?? new DbUiState();
            }
            catch
            {
                return new DbUiState();
            }
        }

        public bool Save(DbUiState state, out string error)
        {
            try
            {
                var dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string json = JsonSerializer.Serialize(state, JsonOptions);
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
