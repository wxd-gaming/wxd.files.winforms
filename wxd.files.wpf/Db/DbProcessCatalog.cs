using System;
using System.Collections.Generic;
using System.Globalization;

namespace wxd.files.winforms
{
    /// <summary>一条 SHOW FULL PROCESSLIST 记录。</summary>
    internal sealed class DbProcessInfo
    {
        public long Id { get; set; }
        public string User { get; set; } = "";
        public string Host { get; set; } = "";
        public string Db { get; set; } = "";
        public string Command { get; set; } = "";
        public long TimeSeconds { get; set; }
        public string State { get; set; } = "";
        public string Info { get; set; } = "";

        /// <summary>空闲连接（Command=Sleep）；结束这类连接多用于清理泄漏连接。</summary>
        public bool IsSleep => string.Equals(Command, "Sleep", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 会话/进程列表的纯逻辑：解析 SHOW FULL PROCESSLIST、关键字与空闲筛选、KILL 语句生成。
    /// KILL 是写语句（不在只读白名单），只读连接会在会话层被拦截。
    /// </summary>
    internal static class DbProcessCatalog
    {
        public const string ProcessListSql = "SHOW FULL PROCESSLIST;";

        /// <summary>把 SHOW FULL PROCESSLIST 结果按列名转成进程列表；缺列或空结果返回空表。</summary>
        public static List<DbProcessInfo> Parse(DbQueryResult? result)
        {
            var list = new List<DbProcessInfo>();
            if (result == null || result.Rows.Count == 0) return list;

            int idCol = FindColumn(result, "Id");
            int userCol = FindColumn(result, "User");
            int hostCol = FindColumn(result, "Host");
            int dbCol = FindColumn(result, "db");
            int commandCol = FindColumn(result, "Command");
            int timeCol = FindColumn(result, "Time");
            int stateCol = FindColumn(result, "State");
            int infoCol = FindColumn(result, "Info");

            // 列名对不上时按 MySQL 固定列序兜底：Id, User, Host, db, Command, Time, State, Info
            if (idCol < 0) { idCol = 0; userCol = 1; hostCol = 2; dbCol = 3; commandCol = 4; timeCol = 5; stateCol = 6; infoCol = 7; }

            foreach (object?[] row in result.Rows)
            {
                long id = ReadLong(row, idCol);
                if (id <= 0) continue;
                list.Add(new DbProcessInfo
                {
                    Id = id,
                    User = ReadText(row, userCol),
                    Host = ReadText(row, hostCol),
                    Db = ReadText(row, dbCol),
                    Command = ReadText(row, commandCol),
                    TimeSeconds = ReadLong(row, timeCol),
                    State = ReadText(row, stateCol),
                    Info = ReadText(row, infoCol)
                });
            }
            return list;
        }

        private static int FindColumn(DbQueryResult result, string name)
        {
            for (int i = 0; i < result.Columns.Count; i++)
            {
                if (string.Equals(result.Columns[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        private static string ReadText(object?[] row, int column)
        {
            if (column < 0 || column >= row.Length) return "";
            object? value = row[column];
            return DbValueFormatter.IsNull(value) ? "" : DbValueFormatter.Format(value);
        }

        private static long ReadLong(object?[] row, int column)
        {
            if (column < 0 || column >= row.Length) return 0;
            object? value = row[column];
            if (DbValueFormatter.IsNull(value)) return 0;
            try
            {
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            }
            catch
            {
                return 0;
            }
        }

        public static bool IsValidId(long id) => id > 0;

        /// <summary>生成 KILL 语句：queryOnly 为 true 只中断当前语句（KILL QUERY），否则断开整个连接（KILL）。</summary>
        public static string KillSql(long id, bool queryOnly)
        {
            if (!IsValidId(id))
                throw new ArgumentOutOfRangeException(nameof(id), "会话 ID 必须是正整数");
            return (queryOnly ? "KILL QUERY " : "KILL ") + id.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>按关键字（Id/用户/主机/库/命令/状态/SQL）筛选；hideSleep 为 true 时隐藏 Command=Sleep 的空闲连接。</summary>
        public static List<DbProcessInfo> Filter(IReadOnlyList<DbProcessInfo> items, string? keyword, bool hideSleep)
        {
            var result = new List<DbProcessInfo>(items.Count);
            string text = (keyword ?? "").Trim();
            foreach (DbProcessInfo item in items)
            {
                if (hideSleep && item.IsSleep) continue;
                if (text.Length > 0 && !Matches(item, text)) continue;
                result.Add(item);
            }
            return result;
        }

        private static bool Matches(DbProcessInfo item, string text)
        {
            return item.Id.ToString(CultureInfo.InvariantCulture).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   item.User.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   item.Host.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   item.Db.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   item.Command.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   item.State.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   item.Info.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>列表标题行：#Id · User@Host · 库 · Command · 耗时。</summary>
        public static string Title(DbProcessInfo info)
        {
            string db = info.Db.Length == 0 ? "（未选库）" : info.Db;
            return "#" + info.Id.ToString(CultureInfo.InvariantCulture) + "  " + info.User + "@" + info.Host +
                   "  ·  " + db + "  ·  " + info.Command + "  ·  " + FormatElapsed(info.TimeSeconds);
        }

        /// <summary>列表副行：State + Info（单行，避免过长撑乱列表）。</summary>
        public static string Detail(DbProcessInfo info)
        {
            string state = info.State.Trim();
            string infoText = info.Info.Replace('\r', ' ').Replace('\n', ' ').Trim();
            while (infoText.Contains("  ")) infoText = infoText.Replace("  ", " ");
            if (state.Length == 0) return infoText;
            if (infoText.Length == 0) return state;
            return state + "  ·  " + infoText;
        }

        public static string FormatElapsed(long seconds)
        {
            if (seconds <= 0) return "0 秒";
            long hours = seconds / 3600;
            long minutes = (seconds % 3600) / 60;
            long secs = seconds % 60;
            if (hours > 0) return $"{hours} 小时 {minutes} 分";
            if (minutes > 0) return $"{minutes} 分 {secs} 秒";
            return secs + " 秒";
        }
    }
}
