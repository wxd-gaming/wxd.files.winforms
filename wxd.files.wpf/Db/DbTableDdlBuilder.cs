using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace wxd.files.winforms
{
    /// <summary>表结构设计器中的列编辑状态；Original 指向加载时的原始列，null 表示新增列。</summary>
    internal sealed class DbColumnEdit
    {
        public DbColumnInfo? Original { get; set; }
        public string Name { get; set; } = "";
        public string ColumnType { get; set; } = "";
        public bool AllowNull { get; set; } = true;
        public bool PrimaryKey { get; set; }
        public bool AutoIncrement { get; set; }
        public string DefaultValue { get; set; } = "";
        public string Comment { get; set; } = "";
    }

    /// <summary>索引编辑状态；Original 指向加载时的原始索引，null 表示新增索引。</summary>
    internal sealed class DbIndexEdit
    {
        public DbIndexInfo? Original { get; set; }
        public string Name { get; set; } = "";
        public bool Unique { get; set; }
        public string ColumnsText { get; set; } = "";
    }

    internal sealed class DbDdlBuildResult
    {
        public string Sql { get; set; } = "";
        public string Error { get; set; } = "";
        public bool Success => Error.Length == 0;
        public bool HasChanges => Sql.Length > 0;
    }

    /// <summary>
    /// 由原始元数据与编辑结果生成 MySQL ALTER TABLE DDL（列增删改 / 主键 / 普通索引）。
    /// 全部子句合并为一条 ALTER TABLE，保证预览与实际执行一致。
    /// </summary>
    internal static class DbTableDdlBuilder
    {
        private static readonly Regex NumericDefaultRegex =
            new(@"^[+-]?\d+(\.\d+)?$", RegexOptions.CultureInvariant);

        public static DbDdlBuildResult BuildAlterTable(
            string database, string table,
            IReadOnlyList<DbColumnInfo> originalColumns,
            IReadOnlyList<DbColumnEdit> editedColumns,
            IReadOnlyList<DbIndexInfo> originalIndexes,
            IReadOnlyList<DbIndexEdit> editedIndexes)
        {
            var result = new DbDdlBuildResult();
            if (string.IsNullOrWhiteSpace(database) || string.IsNullOrWhiteSpace(table))
            {
                result.Error = "数据库名或表名不能为空";
                return result;
            }
            if (editedColumns.Count == 0)
            {
                result.Error = "表至少需要保留一列";
                return result;
            }

            // ===== 校验列 =====
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int autoIncCount = 0;
            foreach (var col in editedColumns)
            {
                col.Name = (col.Name ?? "").Trim();
                col.ColumnType = (col.ColumnType ?? "").Trim();
                if (col.Name.Length == 0)
                {
                    result.Error = "存在未填写列名的列";
                    return result;
                }
                if (col.Name.Length > 64)
                {
                    result.Error = $"列名过长（最多 64 字符）：{col.Name}";
                    return result;
                }
                if (col.ColumnType.Length == 0)
                {
                    result.Error = $"列“{col.Name}”未填写类型";
                    return result;
                }
                if (col.ColumnType.Contains(';') || col.ColumnType.Contains('\n') || col.ColumnType.Contains('\r'))
                {
                    result.Error = $"列“{col.Name}”的类型包含非法字符（分号/换行）";
                    return result;
                }
                if (!seenNames.Add(col.Name))
                {
                    result.Error = $"列名重复：{col.Name}";
                    return result;
                }
                if (col.AutoIncrement) autoIncCount++;
            }
            if (autoIncCount > 1)
            {
                result.Error = "一张表只能有一列 AUTO_INCREMENT";
                return result;
            }

            // ===== 收集列子句 =====
            var clauses = new List<string>();
            var originalPk = originalColumns.Where(c => c.IsPrimaryKey).Select(c => c.Name).ToList();
            var desiredPk = editedColumns.Where(c => c.PrimaryKey).Select(c => c.Name).ToList();
            bool pkChanged = !SequenceEqualIgnoreCase(originalPk, desiredPk);

            var keptOriginalNames = new HashSet<string>(
                editedColumns.Where(c => c.Original != null).Select(c => c.Original!.Name),
                StringComparer.OrdinalIgnoreCase);

            var dropIndexClauses = new List<string>();
            var addIndexClauses = new List<string>();

            // 索引校验在列变更前完成（依赖列名）
            var originalNonPrimaryIndexes = originalIndexes.Where(i => !i.Primary).ToList();
            var keptOriginalIndexes = new HashSet<string>(
                editedIndexes.Where(i => i.Original != null).Select(i => i.Original!.Name),
                StringComparer.OrdinalIgnoreCase);
            foreach (var oldIdx in originalNonPrimaryIndexes)
            {
                if (!keptOriginalIndexes.Contains(oldIdx.Name))
                    dropIndexClauses.Add("DROP INDEX " + Quote(oldIdx.Name));
            }

            var seenIndexNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var idx in editedIndexes)
            {
                idx.Name = (idx.Name ?? "").Trim();
                idx.ColumnsText = (idx.ColumnsText ?? "").Trim();
                if (idx.Name.Length == 0)
                {
                    result.Error = "存在未填写索引名的索引";
                    return result;
                }
                if (string.Equals(idx.Name, "PRIMARY", StringComparison.OrdinalIgnoreCase))
                {
                    result.Error = "索引名 PRIMARY 由主键管理，请在“列”页签勾选主键";
                    return result;
                }
                if (idx.ColumnsText.Length == 0)
                {
                    result.Error = $"索引“{idx.Name}”未填写列";
                    return result;
                }
                if (idx.ColumnsText.Contains(';') || idx.ColumnsText.Contains('\n') || idx.ColumnsText.Contains('\r'))
                {
                    result.Error = $"索引“{idx.Name}”的列包含非法字符（分号/换行）";
                    return result;
                }
                if (!seenIndexNames.Add(idx.Name))
                {
                    result.Error = $"索引名重复：{idx.Name}";
                    return result;
                }
                string? formattedCols = FormatIndexColumns(idx.ColumnsText, out string colErr);
                if (formattedCols == null)
                {
                    result.Error = $"索引“{idx.Name}”：{colErr}";
                    return result;
                }

                if (idx.Original != null)
                {
                    bool same = string.Equals(idx.Original.Name, idx.Name, StringComparison.OrdinalIgnoreCase)
                                && idx.Original.Unique == idx.Unique
                                && string.Equals(NormalizeIndexColumns(idx.Original.ColumnsText), NormalizeIndexColumns(idx.ColumnsText), StringComparison.OrdinalIgnoreCase);
                    if (same) continue;
                    dropIndexClauses.Add("DROP INDEX " + Quote(idx.Original.Name));
                }
                addIndexClauses.Add((idx.Unique ? "ADD UNIQUE INDEX " : "ADD INDEX ") +
                                    Quote(idx.Name) + " (" + formattedCols + ")");
            }

            // 1) 主键变更：先移除旧主键，最后再加新主键
            if (pkChanged && originalPk.Count > 0)
                clauses.Add("DROP PRIMARY KEY");

            // 2) 删除索引（放在删列之前，避免被删列上的索引约束干扰）
            clauses.AddRange(dropIndexClauses);

            // 3) 删除列
            foreach (var old in originalColumns)
            {
                if (!keptOriginalNames.Contains(old.Name))
                    clauses.Add("DROP COLUMN " + Quote(old.Name));
            }

            // 4) 修改/重命名已有列
            foreach (var col in editedColumns)
            {
                if (col.Original == null) continue;
                var orig = col.Original;
                string origDefault = orig.HasDefault
                    ? (orig.DefaultValue.Length == 0 ? "''" : orig.DefaultValue)
                    : "";
                bool changed = !string.Equals(orig.Name, col.Name, StringComparison.Ordinal)
                               || !string.Equals((orig.ColumnType ?? "").Trim(), col.ColumnType, StringComparison.OrdinalIgnoreCase)
                               || orig.AllowNull != col.AllowNull
                               || orig.IsAutoIncrement != col.AutoIncrement
                               || !string.Equals(origDefault, (col.DefaultValue ?? "").Trim(), StringComparison.Ordinal)
                               || !string.Equals((orig.Comment ?? "").Trim(), (col.Comment ?? "").Trim(), StringComparison.Ordinal);
                if (!changed) continue;
                string definition = BuildColumnDefinition(col, out string colErr);
                if (colErr.Length > 0)
                {
                    result.Error = colErr;
                    return result;
                }
                if (!string.Equals(orig.Name, col.Name, StringComparison.Ordinal))
                    clauses.Add("CHANGE COLUMN " + Quote(orig.Name) + " " + definition);
                else
                    clauses.Add("MODIFY COLUMN " + definition);
            }

            // 5) 新增列
            foreach (var col in editedColumns)
            {
                if (col.Original != null) continue;
                string definition = BuildColumnDefinition(col, out string colErr);
                if (colErr.Length > 0)
                {
                    result.Error = colErr;
                    return result;
                }
                clauses.Add("ADD COLUMN " + definition);
            }

            // 6) 新主键
            if (pkChanged && desiredPk.Count > 0)
                clauses.Add("ADD PRIMARY KEY (" + string.Join(", ", desiredPk.Select(Quote)) + ")");

            // 7) 新增/重建索引
            clauses.AddRange(addIndexClauses);

            if (clauses.Count == 0) return result;

            result.Sql = "ALTER TABLE " + Quote(database) + "." + Quote(table) + "\n  " +
                         string.Join(",\n  ", clauses) + ";";
            return result;
        }

        private static string BuildColumnDefinition(DbColumnEdit col, out string error)
        {
            error = "";
            var sb = new StringBuilder();
            sb.Append(Quote(col.Name)).Append(' ').Append(col.ColumnType);
            sb.Append(col.AllowNull ? " NULL" : " NOT NULL");
            string? defaultSql = FormatDefault(col.DefaultValue, out string defErr);
            if (defErr.Length > 0)
            {
                error = $"列“{col.Name}”：{defErr}";
                return "";
            }
            if (defaultSql != null) sb.Append(" DEFAULT ").Append(defaultSql);
            if (col.AutoIncrement) sb.Append(" AUTO_INCREMENT");
            if (col.Original != null &&
                (col.Original.Extra ?? "").IndexOf("on update", StringComparison.OrdinalIgnoreCase) >= 0)
                sb.Append(" ON UPDATE CURRENT_TIMESTAMP");
            if (!string.IsNullOrWhiteSpace(col.Comment))
                sb.Append(" COMMENT '").Append(EscapeSqlString(col.Comment.Trim())).Append('\'');
            return sb.ToString();
        }

        private static string? FormatDefault(string? raw, out string error)
        {
            error = "";
            string s = (raw ?? "").Trim();
            if (s.Length == 0) return null;
            if (s.Contains(';') || s.Contains('\n') || s.Contains('\r'))
            {
                error = "默认值包含非法字符（分号/换行）";
                return null;
            }
            if (s.Equals("NULL", StringComparison.OrdinalIgnoreCase)) return "NULL";
            if (s.Length >= 2 && s[0] == '\'' && s[^1] == '\'') return s;
            if (NumericDefaultRegex.IsMatch(s)) return s;
            string upper = s.ToUpperInvariant();
            if (upper is "TRUE" or "FALSE" or "CURRENT_TIMESTAMP" or "CURRENT_TIMESTAMP()"
                or "CURRENT_DATE" or "CURRENT_DATE()" or "CURRENT_TIME" or "CURRENT_TIME()"
                or "LOCALTIME" or "LOCALTIME()" or "LOCALTIMESTAMP" or "LOCALTIMESTAMP()")
                return s;
            if (upper.StartsWith("CURRENT_TIMESTAMP(", StringComparison.Ordinal) ||
                upper.StartsWith("NOW(", StringComparison.Ordinal) ||
                upper.StartsWith("UUID(", StringComparison.Ordinal) ||
                (s.StartsWith("(", StringComparison.Ordinal) && s.EndsWith(")", StringComparison.Ordinal)))
                return s;
            return "'" + EscapeSqlString(s) + "'";
        }

        private static string EscapeSqlString(string text)
            => (text ?? "").Replace("\\", "\\\\").Replace("'", "''");

        private static string Quote(string identifier) => DbValueFormatter.QuoteIdentifier(identifier);

        private static bool SequenceEqualIgnoreCase(List<string> a, List<string> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!string.Equals(a[i], b[i], StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        private static string NormalizeIndexColumns(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            return string.Join(",", (text ?? "").Split(',').Select(p => p.Trim()).Where(p => p.Length > 0));
        }

        private static string? FormatIndexColumns(string columnsText, out string error)
        {
            error = "";
            var parts = columnsText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0)
            {
                error = "未填写列";
                return null;
            }
            var formatted = new List<string>(parts.Length);
            foreach (var rawPart in parts)
            {
                string part = rawPart.Trim();
                if (part.Length == 0) continue;
                int cut = part.IndexOfAny(new[] { '(', ' ' });
                string name;
                string suffix;
                if (cut <= 0)
                {
                    name = part.Trim();
                    suffix = "";
                }
                else
                {
                    name = part[..cut].Trim();
                    suffix = part[cut..].Trim();
                }
                if (name.Length == 0)
                {
                    error = "索引列名为空";
                    return null;
                }
                if (suffix.Contains(';') || suffix.Contains('\n') || suffix.Contains('\r'))
                {
                    error = "索引列后缀包含非法字符";
                    return null;
                }
                formatted.Add(Quote(name) + suffix);
            }
            if (formatted.Count == 0)
            {
                error = "未填写列";
                return null;
            }
            return string.Join(", ", formatted);
        }
    }
}
