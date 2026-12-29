using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace wxd.files.winforms
{
    /// <summary>查询构建器选中的一张表（或视图）。</summary>
    internal sealed class DbQueryTable
    {
        public string Database { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>用户填写的表别名；为空时用表名限定列。</summary>
        public string Alias { get; set; } = "";
        public bool IsView { get; set; }
    }

    /// <summary>查询构建器勾选的一列（可带别名、聚合与排序方向）。</summary>
    internal sealed class DbQueryColumn
    {
        public string Table { get; set; } = "";
        public string Name { get; set; } = "";
        public string Alias { get; set; } = "";
        /// <summary>空或 COUNT / SUM / AVG / MIN / MAX。</summary>
        public string Aggregate { get; set; } = "";
        /// <summary>空、ASC 或 DESC。</summary>
        public string Sort { get; set; } = "";
    }

    internal sealed class DbQuerySpec
    {
        public List<DbQueryTable> Tables { get; } = new();
        public List<DbQueryColumn> Columns { get; } = new();
        public bool Distinct { get; set; }
        public int? Limit { get; set; }
    }

    /// <summary>
    /// 查询构建器的纯逻辑：按选中的表、列、聚合、排序与 LIMIT 生成 SELECT 语句。
    /// 标识符统一反引号转义，别名与输入在这里校验；输入不合法时返回 null 并给出原因，UI 不拼 SQL。
    /// </summary>
    internal static class DbQueryBuilderCatalog
    {
        public static readonly string[] Aggregates = { "COUNT", "SUM", "AVG", "MIN", "MAX" };
        public const int MaxAliasLength = 64;

        /// <summary>表在 SQL 里实际使用的限定名：用户填了别名用别名，否则用表名。</summary>
        public static string EffectiveAlias(DbQueryTable table)
        {
            string alias = (table.Alias ?? "").Trim();
            return alias.Length > 0 ? alias : table.Name;
        }

        public static bool IsValidAggregate(string? aggregate)
        {
            string text = (aggregate ?? "").Trim();
            if (text.Length == 0) return true;
            foreach (string item in Aggregates)
            {
                if (string.Equals(item, text, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>别名校验：允许为空；非空时不超过 64 字符且不含 NUL。</summary>
        public static bool ValidateAlias(string? alias, string label, out string error)
        {
            error = "";
            string text = (alias ?? "").Trim();
            if (text.Length == 0) return true;
            if (text.Length > MaxAliasLength)
            {
                error = label + "不能超过 " + MaxAliasLength.ToString(CultureInfo.InvariantCulture) + " 个字符";
                return false;
            }
            if (text.IndexOf('\0') >= 0)
            {
                error = label + "包含非法字符";
                return false;
            }
            return true;
        }

        /// <summary>
        /// 生成 SELECT 语句（末尾带分号）；不合法时返回 null，error 为可直接展示的原因。
        /// 未勾选任何列时输出 *；多表以 FROM `db`.`a`, `db`.`b` 形式生成，JOIN 条件由用户插入后自行补充。
        /// </summary>
        public static string? BuildSql(DbQuerySpec? spec, out string error)
        {
            error = "";
            if (spec == null)
            {
                error = "查询定义为空";
                return null;
            }
            if (spec.Tables.Count == 0)
            {
                error = "请至少选择一张表";
                return null;
            }

            var tableByName = new Dictionary<string, DbQueryTable>(StringComparer.OrdinalIgnoreCase);
            var usedAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var fromParts = new List<string>();
            foreach (DbQueryTable table in spec.Tables)
            {
                if (table == null || string.IsNullOrWhiteSpace(table.Name))
                {
                    error = "表名不能为空";
                    return null;
                }
                string name = table.Name.Trim();
                if (tableByName.ContainsKey(name))
                {
                    error = "表重复：" + name;
                    return null;
                }
                if (!ValidateAlias(table.Alias, "表别名", out string aliasError))
                {
                    error = aliasError;
                    return null;
                }
                string effective = EffectiveAlias(table);
                if (!usedAliases.Add(effective))
                {
                    error = "表别名重复：" + effective;
                    return null;
                }
                tableByName[name] = table;

                string db = (table.Database ?? "").Trim();
                string qualified = db.Length == 0
                    ? DbValueFormatter.QuoteIdentifier(name)
                    : DbValueFormatter.QuoteIdentifier(db) + "." + DbValueFormatter.QuoteIdentifier(name);
                string custom = (table.Alias ?? "").Trim();
                fromParts.Add(custom.Length > 0 && !string.Equals(custom, name, StringComparison.Ordinal)
                    ? qualified + " AS " + DbValueFormatter.QuoteIdentifier(custom)
                    : qualified);
            }

            var selectItems = new List<string>();
            var orderItems = new List<string>();
            foreach (DbQueryColumn column in spec.Columns)
            {
                if (column == null || string.IsNullOrWhiteSpace(column.Name))
                {
                    error = "列名不能为空";
                    return null;
                }
                string columnName = column.Name.Trim();
                string tableName = (column.Table ?? "").Trim();
                if (!tableByName.TryGetValue(tableName, out DbQueryTable? ownerTable))
                {
                    error = "列引用了未选择的表：" + columnName;
                    return null;
                }
                if (!ValidateAlias(column.Alias, "列别名", out string columnAliasError))
                {
                    error = columnAliasError;
                    return null;
                }
                string aggregate = (column.Aggregate ?? "").Trim().ToUpperInvariant();
                if (!IsValidAggregate(aggregate))
                {
                    error = "不支持的聚合函数：" + column.Aggregate;
                    return null;
                }
                string sort = (column.Sort ?? "").Trim().ToUpperInvariant();
                if (sort.Length > 0 && sort != "ASC" && sort != "DESC")
                {
                    error = "排序方向只能是 ASC 或 DESC";
                    return null;
                }

                string reference = DbValueFormatter.QuoteIdentifier(EffectiveAlias(ownerTable)) + "." +
                                   DbValueFormatter.QuoteIdentifier(columnName);
                string expression = aggregate.Length == 0 ? reference : aggregate + "(" + reference + ")";
                string columnAlias = (column.Alias ?? "").Trim();
                selectItems.Add(columnAlias.Length == 0
                    ? expression
                    : expression + " AS " + DbValueFormatter.QuoteIdentifier(columnAlias));
                if (sort.Length > 0)
                {
                    orderItems.Add((columnAlias.Length == 0
                        ? expression
                        : DbValueFormatter.QuoteIdentifier(columnAlias)) + " " + sort);
                }
            }

            if (spec.Limit.HasValue && spec.Limit.Value <= 0)
            {
                error = "行数上限必须是正整数";
                return null;
            }

            var sql = new StringBuilder();
            bool sqlServer = DbIdentifierQuoting.Kind == DbProviderKind.SqlServer;
            sql.Append("SELECT");
            if (spec.Distinct) sql.Append(" DISTINCT");
            if (sqlServer && spec.Limit.HasValue)
                sql.Append(" TOP (").Append(spec.Limit.Value.ToString(CultureInfo.InvariantCulture)).Append(')');
            sql.Append('\n');
            if (selectItems.Count == 0) sql.Append("  *");
            else sql.Append("  ").Append(string.Join(",\n  ", selectItems));
            sql.Append('\n').Append("FROM ").Append(string.Join(", ", fromParts));
            if (orderItems.Count > 0)
                sql.Append('\n').Append("ORDER BY ").Append(string.Join(", ", orderItems));
            if (spec.Limit.HasValue && !sqlServer)
                sql.Append('\n').Append("LIMIT ").Append(spec.Limit.Value.ToString(CultureInfo.InvariantCulture));
            sql.Append(';');
            return sql.ToString();
        }
    }
}
