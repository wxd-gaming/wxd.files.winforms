using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>结果网格列头要展示的列元数据（名称 / 类型 / 是否主键 / 列备注）。</summary>
    internal sealed class DbGridColumn
    {
        public string Name { get; init; } = "";
        public string Type { get; init; } = "";
        public bool IsPrimaryKey { get; init; }
        /// <summary>字段备注/列注释；无备注时为空串。</summary>
        public string Comment { get; init; } = "";
    }

    /// <summary>底部状态栏要显示的上下文信息（当前页签提供）。</summary>
    internal sealed class DbStatusInfo
    {
        public string RowsText { get; init; } = "";
        public string ElapsedText { get; init; } = "";
        public string SqlText { get; init; } = "";
        public bool HasPaging { get; init; }
        public int Page { get; init; }
        public int PageCount { get; init; }
        public int PageSize { get; init; }
        public bool CanExport { get; init; }
    }

    /// <summary>工作区页签（SQL 查询页 / 表数据页）对外的统一契约。</summary>
    internal interface IDbWorkspaceTab : IDisposable
    {
        string TabKey { get; }
        /// <summary>页签类型标记：SQL / 表 / 视图。</summary>
        string TabIcon { get; }
        string TabTitle { get; }
        /// <summary>页签里有未提交/未保存内容时的提示文案，宿主据此在关闭前确认；没有内容可丢时返回 null。</summary>
        string? PendingWorkWarning { get; }
        event Action? StatusChanged;
        DbStatusInfo GetStatus();
        /// <summary>宿主连接/当前库变化后刷新页签内的选择器与标题。</summary>
        void RefreshHostState();
        void RefreshData();
        void GoToPage(int page);
        void SetPageSize(int pageSize);
        void ShowExportMenu(UIElement anchor);
    }

    /// <summary>窗口提供给页签的宿主能力：会话、连接档案、状态栏、宿主窗口。</summary>
    internal interface IDbWorkspaceHost
    {
        Window Owner { get; }
        DbSession? Session { get; }
        DbSessionGate Gate { get; }
        DbConnectionProfile? ActiveProfile { get; }
        string? CurrentDatabase { get; }
        IReadOnlyList<string> Databases { get; }
        IReadOnlyList<DbConnectionProfile> Profiles { get; }
        Task ConnectAsync(DbConnectionProfile profile);
        Task SelectDatabaseAsync(string database);
        /// <summary>新建 SQL 页签并填入 SQL（查询构建器用），不自动执行。</summary>
        void OpenSqlTabWithSql(string sql);
        /// <summary>记下最近一次打开/保存的 SQL 文件，下次启动时恢复到 SQL 页签。</summary>
        void RememberSqlFile(string path);
        void SetStatus(string text, bool error = false, bool success = false, string? full = null);
    }

    /// <summary>单连接串行闸门：会话非线程安全，所有会话调用都必须排队。</summary>
    internal sealed class DbSessionGate    {
        private readonly SemaphoreSlim _gate = new(1, 1);

        public async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
        {
            await _gate.WaitAsync(ct);
            try
            {
                return await work(ct);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task RunAsync(Func<CancellationToken, Task> work, CancellationToken ct)
        {
            await _gate.WaitAsync(ct);
            try
            {
                await work(ct);
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    /// <summary>危险 SQL 判定：DROP/TRUNCATE/FLUSH/GRANT/REVOKE/SHUTDOWN，以及没带 WHERE 的 UPDATE/DELETE。</summary>
    internal static class DbSqlGuard
    {
        private static readonly Regex DangerousRegex = new(
            @"^\s*(DROP|TRUNCATE|FLUSH|GRANT|REVOKE|SHUTDOWN)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex DmlRegex = new(
            @"^\s*(DELETE|UPDATE)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex WhereRegex = new(
            @"\bWHERE\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool IsDangerous(string sql)
        {
            foreach (string raw in SqlScriptSplitter.Split(sql))
            {
                string s = StripLeadingComments(raw);
                if (DangerousRegex.IsMatch(s)) return true;
                if (DmlRegex.IsMatch(s) && !WhereRegex.IsMatch(s)) return true;
            }
            return false;
        }

        private static string StripLeadingComments(string sql)
        {
            string s = sql.TrimStart();
            while (s.Length > 0)
            {
                if (s.StartsWith("--", StringComparison.Ordinal) || s.StartsWith("#", StringComparison.Ordinal))
                {
                    int nl = s.IndexOf('\n');
                    if (nl < 0) return "";
                    s = s[(nl + 1)..].TrimStart();
                    continue;
                }
                if (s.StartsWith("/*", StringComparison.Ordinal))
                {
                    int end = s.IndexOf("*/", StringComparison.Ordinal);
                    if (end < 0) return "";
                    s = s[(end + 2)..].TrimStart();
                    continue;
                }
                break;
            }
            return s;
        }
    }
}
