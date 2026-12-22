using System;
using System.Globalization;

namespace wxd.files.winforms
{
    /// <summary>运维对象种类：触发器 / 存储过程 / 函数 / 事件。全部只读浏览，不提供编辑。</summary>
    internal enum DbOpsKind
    {
        Trigger,
        Procedure,
        Function,
        Event
    }

    /// <summary>
    /// 运维对象的只读查询拼装：列表走 information_schema，定义走 SHOW CREATE。
    /// 全部是读语句，只读连接下同样可用；权限不足时由数据库报错，不在这里吞掉。
    /// </summary>
    internal static class DbOpsCatalog
    {
        /// <summary>会话/进程列表（服务器级，不是某个库的）。</summary>
        public const string ProcessListSql = "SHOW FULL PROCESSLIST;";

        public static string Label(DbOpsKind kind) => kind switch
        {
            DbOpsKind.Trigger => "触发器",
            DbOpsKind.Procedure => "存储过程",
            DbOpsKind.Function => "函数",
            DbOpsKind.Event => "事件",
            _ => "对象"
        };

        /// <summary>列出某个库里的这类对象；第一列固定是对象名。</summary>
        public static string ListSql(DbOpsKind kind, string database)
        {
            string db = Literal(database);
            return kind switch
            {
                DbOpsKind.Trigger =>
                    "SELECT TRIGGER_NAME AS name, ACTION_TIMING AS timing, EVENT_MANIPULATION AS event, " +
                    "EVENT_OBJECT_TABLE AS on_table, DEFINER, CREATED " +
                    "FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = " + db + " ORDER BY TRIGGER_NAME;",
                DbOpsKind.Procedure =>
                    "SELECT ROUTINE_NAME AS name, ROUTINE_TYPE AS type, DEFINER, CREATED, LAST_ALTERED AS altered " +
                    "FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = " + db +
                    " AND ROUTINE_TYPE = 'PROCEDURE' ORDER BY ROUTINE_NAME;",
                DbOpsKind.Function =>
                    "SELECT ROUTINE_NAME AS name, ROUTINE_TYPE AS type, DEFINER, CREATED, LAST_ALTERED AS altered " +
                    "FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = " + db +
                    " AND ROUTINE_TYPE = 'FUNCTION' ORDER BY ROUTINE_NAME;",
                _ =>
                    "SELECT EVENT_NAME AS name, STATUS AS status, EVENT_TYPE AS type, " +
                    "INTERVAL_VALUE, INTERVAL_FIELD, STARTS, ENDS, DEFINER " +
                    "FROM information_schema.EVENTS WHERE EVENT_SCHEMA = " + db + " ORDER BY EVENT_NAME;"
            };
        }

        /// <summary>取对象定义；SHOW CREATE 的结果里定义在以 Create 开头的列。</summary>
        public static string ShowCreateSql(DbOpsKind kind, string database, string name)
        {
            string keyword = kind switch
            {
                DbOpsKind.Trigger => "TRIGGER",
                DbOpsKind.Procedure => "PROCEDURE",
                DbOpsKind.Function => "FUNCTION",
                _ => "EVENT"
            };
            string qualified = string.IsNullOrWhiteSpace(database)
                ? DbValueFormatter.QuoteIdentifier(name)
                : DbValueFormatter.QuoteIdentifier(database) + "." + DbValueFormatter.QuoteIdentifier(name);
            return "SHOW CREATE " + keyword + " " + qualified + ";";
        }

        /// <summary>从 SHOW CREATE 的结果里取出定义文本；取不到时返回 null。</summary>
        public static string? ExtractDdl(DbQueryResult? result)
        {
            if (result == null || result.Rows.Count == 0) return null;
            int column = -1;
            for (int c = 0; c < result.Columns.Count; c++)
            {
                string name = result.Columns[c].Name ?? "";
                if (name.StartsWith("Create", StringComparison.OrdinalIgnoreCase))
                {
                    column = c;
                    break;
                }
            }
            if (column < 0) return null;
            object?[] row = result.Rows[0];
            if (column >= row.Length) return null;
            object? value = row[column];
            return DbValueFormatter.IsNull(value) ? null : DbValueFormatter.Format(value);
        }

        /// <summary>取列表结果第一行第一列（对象名）；没有行时返回 null。</summary>
        public static string? FirstName(DbQueryResult? result)
        {
            if (result == null || result.Rows.Count == 0 || result.Columns.Count == 0) return null;
            object?[] row = result.Rows[0];
            if (row.Length == 0 || DbValueFormatter.IsNull(row[0])) return null;
            return DbValueFormatter.Format(row[0]);
        }

        private static string Literal(string value)
            => "'" + (value ?? "").Replace("\\", "\\\\").Replace("'", "''") + "'";

        /// <summary>把列表里除对象名外的列拼成一行说明（列名=值）。</summary>
        public static string Describe(DbQueryResult result, object?[] row)
        {
            var parts = new System.Text.StringBuilder();
            for (int c = 1; c < result.Columns.Count && c < row.Length; c++)
            {
                if (DbValueFormatter.IsNull(row[c])) continue;
                string text = DbValueFormatter.Format(row[c]);
                if (text.Length == 0) continue;
                if (parts.Length > 0) parts.Append("  ·  ");
                parts.Append(result.Columns[c].Name).Append('=').Append(text);
            }
            return parts.ToString();
        }

        internal static string CountText(int count, DbOpsKind kind)
            => count.ToString(CultureInfo.InvariantCulture) + " 个" + Label(kind);
    }
}
