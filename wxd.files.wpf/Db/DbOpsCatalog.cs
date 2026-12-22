using System;
using System.Globalization;
using System.Text.RegularExpressions;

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

        /// <summary>
        /// 从 SHOW CREATE 的结果里取出定义文本；取不到时返回 null。
        /// MySQL / MariaDB 的过程、函数、事件返回以 Create 开头的列；MariaDB 的触发器返回
        /// SQL Original Statement 列，这里两种都兼容。
        /// </summary>
        public static string? ExtractDdl(DbQueryResult? result)
        {
            if (result == null || result.Rows.Count == 0) return null;
            int column = -1;
            int fallback = -1;
            for (int c = 0; c < result.Columns.Count; c++)
            {
                string name = result.Columns[c].Name ?? "";
                // 只认 Create / Create Xxx 这类定义列；MariaDB 触发器结果里的 Created（创建时间）不能误当定义
                if (name.Equals("Create", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("Create ", StringComparison.OrdinalIgnoreCase))
                {
                    column = c;
                    break;
                }
                if (name.Equals("SQL Original Statement", StringComparison.OrdinalIgnoreCase))
                    fallback = c;
            }
            if (column < 0) column = fallback;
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

        /// <summary>DROP 语句（含 IF EXISTS）；database 为空时不限定库。</summary>
        public static string DropSql(DbOpsKind kind, string database, string name)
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
            return "DROP " + keyword + " IF EXISTS " + qualified;
        }

        /// <summary>校验对象定义：必须非空且以 CREATE 开头（允许前导空白与注释），防止误执行别的语句。</summary>
        public static bool ValidateDefinition(string? definition, out string error)
        {
            string text = (definition ?? "").Trim();
            if (text.Length == 0)
            {
                error = "对象定义不能为空";
                return false;
            }
            string word = FirstWord(text);
            if (!string.Equals(word, "CREATE", StringComparison.OrdinalIgnoreCase))
            {
                error = "对象定义必须以 CREATE 开头（当前首词：" + (word.Length == 0 ? "空" : word) + "）";
                return false;
            }
            error = "";
            return true;
        }

        /// <summary>跳过前导空白与注释后取首个关键字（大写）；取不到返回空串。</summary>
        private static string FirstWord(string sql)
        {
            int i = 0;
            int n = sql.Length;
            while (i < n)
            {
                char c = sql[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == '-' && i + 1 < n && sql[i + 1] == '-')
                {
                    while (i < n && sql[i] != '\n' && sql[i] != '\r') i++;
                    continue;
                }
                if (c == '#')
                {
                    while (i < n && sql[i] != '\n' && sql[i] != '\r') i++;
                    continue;
                }
                if (c == '/' && i + 1 < n && sql[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < n && !(sql[i] == '*' && sql[i + 1] == '/')) i++;
                    if (i + 1 < n) i += 2;
                    continue;
                }
                break;
            }
            if (i >= n) return "";
            int start = i;
            while (i < n && (char.IsLetter(sql[i]) || sql[i] == '_')) i++;
            return sql[start..i].ToUpperInvariant();
        }

        /// <summary>新建对象的模板源码（名称与库已转义）；保存前由用户改写。</summary>
        public static string NewTemplate(DbOpsKind kind, string database, string name)
        {
            string db = DbValueFormatter.QuoteIdentifier(database);
            string qualified = db + "." + DbValueFormatter.QuoteIdentifier(name);
            return kind switch
            {
                DbOpsKind.Trigger =>
                    "CREATE TRIGGER " + qualified + "\n" +
                    "BEFORE INSERT ON " + db + ".`some_table`\n" +
                    "FOR EACH ROW\n" +
                    "BEGIN\n" +
                    "  -- 在这里写触发逻辑，例如：SET NEW.created_at = NOW();\n" +
                    "END",
                DbOpsKind.Procedure =>
                    "CREATE PROCEDURE " + qualified + "()\n" +
                    "BEGIN\n" +
                    "  SELECT 1;\n" +
                    "END",
                DbOpsKind.Function =>
                    "CREATE FUNCTION " + qualified + "(v INT)\n" +
                    "RETURNS INT\n" +
                    "DETERMINISTIC\n" +
                    "BEGIN\n" +
                    "  RETURN v;\n" +
                    "END",
                _ =>
                    "CREATE EVENT " + qualified + "\n" +
                    "ON SCHEDULE EVERY 1 DAY\n" +
                    "DISABLE\n" +
                    "DO\n" +
                    "BEGIN\n" +
                    "  -- 在这里写事件逻辑\n" +
                    "END"
            };
        }

        /// <summary>
        /// 把定义包装成可直接粘进 SQL 编辑器执行的脚本：MySQL 编辑器需要 DELIMITER 才能把
        /// 过程体里的分号与语句结束分开；这里自动补 DELIMITER $$ … $$ 并还原为 ;。
        /// </summary>
        public static string WrapForEditor(string definition)
        {
            string text = (definition ?? "").Trim();
            if (text.Length > 0 && text.EndsWith(';')) text = text[..^1].TrimEnd();
            return "DELIMITER $$\n" + text + "\n$$\nDELIMITER ;\n";
        }

        private static readonly Regex CreateViewPrefix = new(
            @"^CREATE\s+(?:(OR)\s+(REPLACE)\s+)?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// 把 SHOW CREATE VIEW 的定义改成可执行的 CREATE OR REPLACE VIEW；
        /// 已有 OR REPLACE 时原样返回；不是以 CREATE 开头时返回 null。
        /// </summary>
        public static string? ToCreateOrReplaceView(string? createViewDdl)
        {
            string text = (createViewDdl ?? "").Trim();
            if (text.Length == 0) return null;
            Match match = CreateViewPrefix.Match(text);
            if (!match.Success) return null;
            if (match.Groups[1].Success) return text;
            return "CREATE OR REPLACE " + text[match.Length..];
        }
    }
}
