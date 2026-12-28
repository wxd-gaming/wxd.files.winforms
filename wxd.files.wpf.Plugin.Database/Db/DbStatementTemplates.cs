using System.Collections.Generic;
using System.Text;

namespace wxd.files.winforms
{
    /// <summary>单表语句模板的种类。</summary>
    internal enum DbStatementKind
    {
        Select,
        Insert,
        Update,
        Delete
    }

    /// <summary>
    /// 从对象树生成单表语句模板：列清单来自元数据，标识符一律反引号转义，值一律用 ? 占位（不拼任何真实值）。
    /// UPDATE / DELETE 默认按主键定位；没有主键时退化成"全部列 + &lt;=&gt;"，并在语句前写明风险。
    /// </summary>
    internal static class DbStatementTemplates
    {
        /// <summary>SELECT 默认带上的行数上限，避免生成一句就把大表全拉下来。</summary>
        public const int DefaultLimit = 100;

        public static string Build(DbStatementKind kind, string database, string table,
            IReadOnlyList<DbColumnInfo> columns, int limit = DefaultLimit)
            => kind switch
            {
                DbStatementKind.Insert => Insert(database, table, columns),
                DbStatementKind.Update => Update(database, table, columns),
                DbStatementKind.Delete => Delete(database, table, columns),
                _ => Select(database, table, columns, limit)
            };

        public static string Select(string database, string table, IReadOnlyList<DbColumnInfo> columns,
            int limit = DefaultLimit)
        {
            var kind = DbIdentifierQuoting.Kind;
            bool sqlServer = kind == DbProviderKind.SqlServer;
            var sb = new StringBuilder();
            sb.Append("SELECT");
            if (sqlServer) sb.Append(" TOP (").Append(limit.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(')');
            sb.Append('\n');
            if (columns == null || columns.Count == 0)
            {
                sb.Append("  *\n");
            }
            else
            {
                for (int i = 0; i < columns.Count; i++)
                    sb.Append("  ").Append(Quote(columns[i].Name)).Append(i < columns.Count - 1 ? ",\n" : "\n");
            }
            sb.Append("FROM ").Append(Qualified(database, table)).Append('\n');
            if (!sqlServer)
                sb.Append("LIMIT ").Append(limit.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(";\n");
            else
                sb.Append(";\n");
            return sb.ToString();
        }

        public static string Insert(string database, string table, IReadOnlyList<DbColumnInfo> columns)
        {
            // 自增列交给数据库，模板里不出现，值也不用手填。
            var targets = new List<DbColumnInfo>();
            if (columns != null)
                foreach (var c in columns)
                    if (!c.IsAutoIncrement) targets.Add(c);

            var sb = new StringBuilder();
            sb.Append("INSERT INTO ").Append(Qualified(database, table)).Append(" (");
            for (int i = 0; i < targets.Count; i++)
                sb.Append(i > 0 ? ", " : "").Append(Quote(targets[i].Name));
            sb.Append(")\nVALUES (");
            for (int i = 0; i < targets.Count; i++)
                sb.Append(i > 0 ? ", ?" : "?");
            sb.Append(");\n");
            return sb.ToString();
        }

        public static string Update(string database, string table, IReadOnlyList<DbColumnInfo> columns)
        {
            var all = columns ?? new List<DbColumnInfo>();
            if (all.Count == 0) return MissingColumns();
            var keys = PrimaryKeys(all);
            var sb = new StringBuilder();
            AppendKeyWarning(sb, keys.Count > 0);
            sb.Append("UPDATE ").Append(Qualified(database, table)).Append('\n');
            sb.Append("SET\n");

            var settable = new List<DbColumnInfo>();
            foreach (var c in all)
                if (keys.Count == 0 || !IsKey(c, keys)) settable.Add(c);
            if (settable.Count == 0)
            {
                // 只有主键列的表没法生成有意义的 SET，退回全部列，语句仍然合法但要人工改。
                foreach (var c in all) settable.Add(c);
            }
            for (int i = 0; i < settable.Count; i++)
                sb.Append("  ").Append(Quote(settable[i].Name)).Append(" = ?")
                    .Append(i < settable.Count - 1 ? ",\n" : "\n");
            AppendWhere(sb, keys.Count > 0 ? keys : all, nullSafe: keys.Count == 0);
            return sb.ToString();
        }

        public static string Delete(string database, string table, IReadOnlyList<DbColumnInfo> columns)
        {
            var all = columns ?? new List<DbColumnInfo>();
            if (all.Count == 0) return MissingColumns();
            var keys = PrimaryKeys(all);
            var sb = new StringBuilder();
            AppendKeyWarning(sb, keys.Count > 0);
            sb.Append("DELETE FROM ").Append(Qualified(database, table)).Append('\n');
            AppendWhere(sb, keys.Count > 0 ? keys : all, nullSafe: keys.Count == 0);
            return sb.ToString();
        }

        /// <summary>读不到列信息时不生成任何可执行语句——宁可不生成，也不能生成一条没有 WHERE 的 DELETE。</summary>
        private static string MissingColumns()
            => "-- 读取不到该表的列信息，未生成语句；请刷新对象树后重试。\n";

        private static void AppendKeyWarning(StringBuilder sb, bool hasKey)
        {
            if (hasKey) return;
            string op = NullSafeOperator(out _);
            sb.Append("-- 该表没有主键：WHERE 用全部列做 NULL 安全比较（").Append(op).Append("），\n")
                .Append("-- 内容相同的重复行会被一并修改/删除，执行前请先 SELECT 确认。\n");
        }

        private static string NullSafeOperator(out bool duplicateParameter)
        {
            duplicateParameter = false;
            switch (DbIdentifierQuoting.Kind)
            {
                case DbProviderKind.PostgreSql:
                    return " IS NOT DISTINCT FROM";
                case DbProviderKind.Sqlite:
                    return " IS";
                case DbProviderKind.SqlServer:
                    duplicateParameter = true;
                    return " =";
                default:
                    return " <=>";
            }
        }

        private static void AppendWhere(StringBuilder sb, IReadOnlyList<DbColumnInfo> keys, bool nullSafe)
        {
            sb.Append("WHERE\n");
            if (!nullSafe)
            {
                for (int i = 0; i < keys.Count; i++)
                    sb.Append(i == 0 ? "  " : "\n  AND ").Append(Quote(keys[i].Name)).Append(" = ?");
                sb.Append(";\n");
                return;
            }
            if (DbIdentifierQuoting.Kind == DbProviderKind.SqlServer)
            {
                // SQL Server 没有 NULL 安全等号，拆成 (col = ? OR (col IS NULL AND ? IS NULL))
                for (int i = 0; i < keys.Count; i++)
                {
                    string col = Quote(keys[i].Name);
                    sb.Append(i == 0 ? "  " : "\n  AND ")
                        .Append('(').Append(col).Append(" = ? OR (").Append(col).Append(" IS NULL AND ? IS NULL))");
                }
                sb.Append(";\n");
                return;
            }
            string op = NullSafeOperator(out _) + " ?";
            for (int i = 0; i < keys.Count; i++)
                sb.Append(i == 0 ? "  " : "\n  AND ").Append(Quote(keys[i].Name)).Append(op);
            sb.Append(";\n");
        }

        private static List<DbColumnInfo> PrimaryKeys(IReadOnlyList<DbColumnInfo> columns)
        {
            var keys = new List<DbColumnInfo>();
            foreach (var c in columns)
                if (c.IsPrimaryKey) keys.Add(c);
            return keys;
        }

        private static bool IsKey(DbColumnInfo column, List<DbColumnInfo> keys)
        {
            foreach (var k in keys)
                if (string.Equals(k.Name, column.Name, System.StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string Qualified(string database, string table)
            => string.IsNullOrWhiteSpace(database)
                ? Quote(table)
                : Quote(database) + "." + Quote(table);

        private static string Quote(string identifier) => DbValueFormatter.QuoteIdentifier(identifier ?? "");
    }
}
