using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace wxd.files.winforms
{
    /// <summary>筛选里的一行条件：与上一行的连接方式、字段、运算符、值（BETWEEN 用值2）。</summary>
    internal sealed class DbFilterCondition
    {
        /// <summary>与上一行条件的连接：AND / OR；第一行忽略。</summary>
        public string Join { get; set; } = "AND";
        /// <summary>列名；写成表达式（如 LOWER(name)）时按原样拼进 SQL。</summary>
        public string Field { get; set; } = "";
        public string Operator { get; set; } = "=";
        public string Value { get; set; } = "";
        public string Value2 { get; set; } = "";
    }

    /// <summary>保存下来的一个筛选：勾选后参与查询，勾选状态随表记忆。</summary>
    internal sealed class DbSavedFilter
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        /// <summary>是否生效（工具条里勾选）。</summary>
        public bool Enabled { get; set; }
        public List<DbFilterCondition> Conditions { get; set; } = new();
    }

    /// <summary>某张表的筛选集合：按 连接档案 + 库 + 表 记忆。</summary>
    internal sealed class DbTableFilters
    {
        public string ProfileId { get; set; } = "";
        public string Database { get; set; } = "";
        public string Table { get; set; } = "";
        /// <summary>多个生效筛选之间的合并方式：AND / OR。</summary>
        public string Combine { get; set; } = "AND";
        public List<DbSavedFilter> Filters { get; set; } = new();
    }

    internal sealed class DbFilterDocument
    {
        public List<DbTableFilters> Tables { get; set; } = new();
    }

    /// <summary>筛选存储：.wxd-work/db-filters.json，原子写；读失败时回退空集合。</summary>
    internal sealed class DbFilterStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        public string FilePath { get; }

        public DbFilterStore(string? filePath = null)
        {
            FilePath = string.IsNullOrWhiteSpace(filePath)
                ? Path.Combine(AppContext.BaseDirectory, ".wxd-work", "db-filters.json")
                : filePath;
        }

        public DbTableFilters Load(string profileId, string database, string table)
        {
            var set = Read().Tables.FirstOrDefault(t => IsSame(t, profileId, database, table))
                      ?? new DbTableFilters { ProfileId = profileId, Database = database, Table = table };
            set.ProfileId = profileId;
            set.Database = database;
            set.Table = table;
            set.Combine = DbFilterSql.NormalizeJoin(set.Combine);
            set.Filters ??= new List<DbSavedFilter>();
            foreach (var filter in set.Filters)
            {
                if (string.IsNullOrWhiteSpace(filter.Id)) filter.Id = Guid.NewGuid().ToString("N");
                filter.Name ??= "";
                filter.Conditions ??= new List<DbFilterCondition>();
            }
            return set;
        }

        public bool Save(DbTableFilters filters, out string error)
        {
            try
            {
                var document = Read();
                int index = document.Tables.FindIndex(t => IsSame(t, filters.ProfileId, filters.Database, filters.Table));
                if (filters.Filters.Count == 0)
                {
                    if (index >= 0) document.Tables.RemoveAt(index);
                }
                else if (index >= 0)
                {
                    document.Tables[index] = filters;
                }
                else
                {
                    document.Tables.Add(filters);
                }
                var dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string json = JsonSerializer.Serialize(document, JsonOptions);
                return AtomicFileWriter.TryWriteAllText(FilePath, json, out error);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private DbFilterDocument Read()
        {
            try
            {
                if (!File.Exists(FilePath)) return new DbFilterDocument();
                var document = JsonSerializer.Deserialize<DbFilterDocument>(File.ReadAllText(FilePath), JsonOptions);
                if (document?.Tables == null) return new DbFilterDocument();
                document.Tables.RemoveAll(t => t == null);
                return document;
            }
            catch
            {
                return new DbFilterDocument();
            }
        }

        private static bool IsSame(DbTableFilters? set, string profileId, string database, string table)
            => set != null &&
               string.Equals(set.ProfileId, profileId, StringComparison.Ordinal) &&
               string.Equals(set.Database, database, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(set.Table, table, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>筛选条件 → WHERE 片段：字段是纯标识符时加反引号，数字原样、其余按字符串字面量转义。</summary>
    internal static class DbFilterSql
    {
        public static readonly string[] Operators =
        {
            "=", "<>", ">", ">=", "<", "<=",
            "LIKE", "NOT LIKE",
            "IS NULL", "IS NOT NULL",
            "IN", "NOT IN",
            "BETWEEN", "NOT BETWEEN"
        };

        private static readonly Regex PlainIdentifier = new(@"^[A-Za-z_$][A-Za-z0-9_$]*$", RegexOptions.CultureInvariant);
        private static readonly Regex NumberLiteral =
            new(@"^[+-]?(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?$", RegexOptions.CultureInvariant);

        public static string NormalizeJoin(string? join)
            => string.Equals((join ?? "").Trim(), "OR", StringComparison.OrdinalIgnoreCase) ? "OR" : "AND";

        public static string NormalizeOperator(string? op)
        {
            string text = (op ?? "").Trim();
            foreach (string candidate in Operators)
                if (string.Equals(candidate, text, StringComparison.OrdinalIgnoreCase)) return candidate;
            return "=";
        }

        public static bool IsNullOperator(string op)
        {
            string normalized = NormalizeOperator(op);
            return normalized is "IS NULL" or "IS NOT NULL";
        }

        public static bool IsListOperator(string op)
        {
            string normalized = NormalizeOperator(op);
            return normalized is "IN" or "NOT IN";
        }

        public static bool IsRangeOperator(string op)
        {
            string normalized = NormalizeOperator(op);
            return normalized is "BETWEEN" or "NOT BETWEEN";
        }

        /// <summary>单行条件；字段或值缺失时返回空串（该行不参与拼接）。</summary>
        public static string BuildCondition(DbFilterCondition condition)
        {
            string field = (condition.Field ?? "").Trim();
            if (field.Length == 0) return "";
            string target = PlainIdentifier.IsMatch(field) ? DbValueFormatter.QuoteIdentifier(field) : field;
            string op = NormalizeOperator(condition.Operator);

            if (op is "IS NULL" or "IS NOT NULL") return $"{target} {op}";

            if (op is "IN" or "NOT IN")
            {
                var items = SplitList(condition.Value);
                if (items.Count == 0) return "";
                return $"{target} {op} (" + string.Join(", ", items.Select(Literal)) + ")";
            }

            if (op is "BETWEEN" or "NOT BETWEEN")
            {
                string from = Literal(condition.Value);
                string to = Literal(condition.Value2);
                if (from.Length == 0 || to.Length == 0) return "";
                return $"{target} {op} {from} AND {to}";
            }

            string value = Literal(condition.Value);
            return value.Length == 0 ? "" : $"{target} {op} {value}";
        }

        /// <summary>单个筛选的 WHERE 片段；每个条件各自加括号，行间按该行的连接方式拼接，多条件时整体再包一层。</summary>
        public static string Build(DbSavedFilter? filter)
        {
            if (filter?.Conditions == null) return "";
            var parts = new List<string>();
            foreach (var condition in filter.Conditions)
            {
                string sql = BuildCondition(condition);
                if (sql.Length == 0) continue;
                parts.Add(parts.Count == 0
                    ? "(" + sql + ")"
                    : NormalizeJoin(condition.Join) + " (" + sql + ")");
            }
            if (parts.Count == 0) return "";
            return parts.Count == 1 ? parts[0] : "(" + string.Join(" ", parts) + ")";
        }

        /// <summary>把生效的筛选按 AND / OR 合并成一个片段；没有有效条件时返回空串。</summary>
        public static string Combine(IEnumerable<DbSavedFilter>? filters, string? combine)
        {
            if (filters == null) return "";
            var parts = filters.Select(Build).Where(s => s.Length > 0).ToList();
            if (parts.Count == 0) return "";
            if (parts.Count == 1) return parts[0];
            return "(" + string.Join(" " + NormalizeJoin(combine) + " ", parts) + ")";
        }

        private static List<string> SplitList(string? raw)
            => (raw ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(s => s.Length > 0)
                .ToList();

        private static string Literal(string? raw)
        {
            string text = (raw ?? "").Trim();
            if (text.Length == 0) return "";
            if (NumberLiteral.IsMatch(text)) return text;
            return "'" + DbValueFormatter.EscapeSqlString(text) + "'";
        }
    }
}
