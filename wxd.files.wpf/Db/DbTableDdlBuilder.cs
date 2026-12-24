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

    /// <summary>外键编辑状态；Original 指向加载时的原始外键，null 表示新增外键。</summary>
    internal sealed class DbForeignKeyEdit
    {
        public DbForeignKeyInfo? Original { get; set; }
        public string Name { get; set; } = "";
        public string ColumnsText { get; set; } = "";
        public string ReferencedDatabase { get; set; } = "";
        public string ReferencedTable { get; set; } = "";
        public string ReferencedColumnsText { get; set; } = "";
        public string OnDelete { get; set; } = "RESTRICT";
        public string OnUpdate { get; set; } = "RESTRICT";
    }

    internal sealed class DbDdlBuildResult
    {
        public string Sql { get; set; } = "";
        public string Error { get; set; } = "";
        /// <summary>确认框提示（备份提醒、重建表说明等）；为空时由确认框使用默认提示。</summary>
        public string Note { get; set; } = "";
        /// <summary>结构化语句列表；非空时由会话层逐条执行（SQLite 重建表会走事务 + 外键开关 + 自增值保留），不能按分号拆分。</summary>
        public List<string> Statements { get; } = new();
        public DbDdlExecutionMode Mode { get; set; } = DbDdlExecutionMode.SplitSql;
        public string SqliteDatabase { get; set; } = "";
        public string SqliteTable { get; set; } = "";
        public bool SqliteAutoIncrement { get; set; }
        public bool Success => Error.Length == 0;
        public bool HasChanges => Sql.Length > 0;
    }

    internal enum DbDdlExecutionMode
    {
        /// <summary>按分号拆分后逐条执行（MySQL / PostgreSQL / SQL Server / SQLite 简单 ALTER）。</summary>
        SplitSql,
        /// <summary>SQLite 整表重建：结构化语句 + 事务 + 外键检查开关 + 序列保留。</summary>
        SqliteRebuild
    }

    /// <summary>表结构设计器的方言与附加元数据。</summary>
    internal sealed class DbTableDesignContext
    {
        public DbProviderKind Kind { get; set; } = DbProviderKind.MySql;
        public string ServerVersion { get; set; } = "";
        public IReadOnlyList<DbSchemaSqlItem> SchemaObjects { get; set; } = Array.Empty<DbSchemaSqlItem>();
    }

    /// <summary>
    /// 由原始元数据与编辑结果生成各数据库方言的表结构修改 DDL（列 / 主键 / 索引 / 外键）。
    /// MySQL 沿用合并 ALTER + 外键分条；PostgreSQL / SQL Server 逐条生成；SQLite 简单变更直接 ALTER，
    /// 复杂变更生成官方推荐的重建表流程（由 DbSession.ExecuteTableDdlAsync 在事务中执行）。
    /// </summary>
    internal static partial class DbTableDdlBuilder
    {
        private static readonly Regex NumericDefaultRegex =
            new(@"^[+-]?\d+(\.\d+)?$", RegexOptions.CultureInvariant);

        /// <summary>服务端返回但候选列表没有的级联动作（两个以内的英文词），允许原样保留。</summary>
        private static readonly Regex ReferActionWordRegex =
            new(@"^[A-Z]{2,12}( [A-Z]{2,12})?$", RegexOptions.CultureInvariant);

        private static readonly string[] ReferentialAction =
            { "RESTRICT", "CASCADE", "SET NULL", "NO ACTION" };

        /// <summary>函数/表达式默认值：如 getdate()、now()、nextval('seq'::regclass)。</summary>
        private static readonly Regex FunctionDefaultRegex =
            new(@"^[A-Za-z_][A-Za-z0-9_]*\s*\([^;]*\)$", RegexOptions.CultureInvariant);

        private static readonly string[] MySqlColumnTypes =
        {
            "int", "bigint", "smallint", "tinyint", "mediumint", "bit", "bool",
            "decimal", "float", "double",
            "varchar", "char", "text", "tinytext", "mediumtext", "longtext",
            "varbinary", "binary", "blob", "tinyblob", "mediumblob", "longblob",
            "enum", "set", "json", "uuid",
            "date", "datetime", "timestamp", "time", "year"
        };

        private static readonly string[] SqliteColumnTypes =
        {
            "integer", "bigint", "smallint", "tinyint", "int",
            "text", "varchar(100)", "char(10)", "clob",
            "real", "double", "float", "numeric", "decimal(10,2)",
            "blob", "boolean", "date", "datetime", "timestamp", "json"
        };

        private static readonly string[] PostgreSqlColumnTypes =
        {
            "integer", "bigint", "smallint", "boolean",
            "numeric(10,2)", "real", "double precision",
            "character varying(100)", "varchar(100)", "character(10)", "char(10)", "text",
            "bytea", "uuid", "json", "jsonb",
            "date", "time", "timestamp", "timestamp with time zone", "interval"
        };

        private static readonly string[] SqlServerColumnTypes =
        {
            "int", "bigint", "smallint", "tinyint", "bit",
            "decimal(10,2)", "numeric(10,2)", "float", "real", "money",
            "varchar(100)", "nvarchar(100)", "char(10)", "nchar(10)", "text",
            "varbinary(100)", "binary(10)", "image", "uniqueidentifier",
            "date", "datetime", "datetime2", "smalldatetime", "time", "xml"
        };

        public static IReadOnlyList<string> GetColumnTypes(DbProviderKind kind) => kind switch
        {
            DbProviderKind.Sqlite => SqliteColumnTypes,
            DbProviderKind.PostgreSql => PostgreSqlColumnTypes,
            DbProviderKind.SqlServer => SqlServerColumnTypes,
            _ => MySqlColumnTypes
        };

        public static DbDdlBuildResult BuildAlterTable(
            string database, string table,
            IReadOnlyList<DbColumnInfo> originalColumns,
            IReadOnlyList<DbColumnEdit> editedColumns,
            IReadOnlyList<DbIndexInfo> originalIndexes,
            IReadOnlyList<DbIndexEdit> editedIndexes,
            IReadOnlyList<DbForeignKeyInfo> originalForeignKeys,
            IReadOnlyList<DbForeignKeyEdit> editedForeignKeys,
            DbTableDesignContext? context = null)
        {
            var ctx = context ?? new DbTableDesignContext();
            return ctx.Kind switch
            {
                DbProviderKind.Sqlite => BuildSqliteAlterTable(database, table, originalColumns, editedColumns,
                    originalIndexes, editedIndexes, originalForeignKeys, editedForeignKeys, ctx),
                DbProviderKind.PostgreSql => BuildPostgreSqlAlterTable(database, table, originalColumns, editedColumns,
                    originalIndexes, editedIndexes, originalForeignKeys, editedForeignKeys),
                DbProviderKind.SqlServer => BuildSqlServerAlterTable(database, table, originalColumns, editedColumns,
                    originalIndexes, editedIndexes, originalForeignKeys, editedForeignKeys),
                _ => BuildMySqlAlterTable(database, table, originalColumns, editedColumns,
                    originalIndexes, editedIndexes, originalForeignKeys, editedForeignKeys)
            };
        }

        private static DbDdlBuildResult BuildMySqlAlterTable(
            string database, string table,
            IReadOnlyList<DbColumnInfo> originalColumns,
            IReadOnlyList<DbColumnEdit> editedColumns,
            IReadOnlyList<DbIndexInfo> originalIndexes,
            IReadOnlyList<DbIndexEdit> editedIndexes,
            IReadOnlyList<DbForeignKeyInfo> originalForeignKeys,
            IReadOnlyList<DbForeignKeyEdit> editedForeignKeys)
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

            // ===== 外键校验（依赖列名，放在列变更前） =====
            var dropFkClauses = new List<string>();
            var addFkClauses = new List<string>();
            var keptOriginalFks = new HashSet<string>(
                editedForeignKeys.Where(f => f.Original != null).Select(f => f.Original!.Name),
                StringComparer.OrdinalIgnoreCase);
            foreach (var oldFk in originalForeignKeys)
            {
                if (!keptOriginalFks.Contains(oldFk.Name))
                    dropFkClauses.Add("DROP FOREIGN KEY " + Quote(oldFk.Name));
            }

            var seenFkNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var fk in editedForeignKeys)
            {
                fk.Name = (fk.Name ?? "").Trim();
                fk.ColumnsText = (fk.ColumnsText ?? "").Trim();
                fk.ReferencedDatabase = (fk.ReferencedDatabase ?? "").Trim();
                fk.ReferencedTable = (fk.ReferencedTable ?? "").Trim();
                fk.ReferencedColumnsText = (fk.ReferencedColumnsText ?? "").Trim();
                fk.OnDelete = NormalizeReferAction(fk.OnDelete);
                fk.OnUpdate = NormalizeReferAction(fk.OnUpdate);
                if (fk.Name.Length == 0)
                {
                    result.Error = "存在未填写名的外键";
                    return result;
                }
                if (fk.ColumnsText.Length == 0)
                {
                    result.Error = $"外键“{fk.Name}”未填写本表列";
                    return result;
                }
                if (fk.ReferencedTable.Length == 0)
                {
                    result.Error = $"外键“{fk.Name}”未填写引用表";
                    return result;
                }
                if (fk.ReferencedColumnsText.Length == 0)
                {
                    result.Error = $"外键“{fk.Name}”未填写引用列";
                    return result;
                }
                if (fk.OnDelete.Length == 0 || fk.OnUpdate.Length == 0)
                {
                    result.Error = $"外键“{fk.Name}”的级联动作只支持 {string.Join(" / ", ReferentialAction)}";
                    return result;
                }
                if (!seenFkNames.Add(fk.Name))
                {
                    result.Error = $"外键名重复：{fk.Name}";
                    return result;
                }
                if (string.Equals(fk.ReferencedDatabase, database, StringComparison.OrdinalIgnoreCase))
                    fk.ReferencedDatabase = "";
                if (fk.ReferencedDatabase.Length > 0 && !IsPlainIdentifier(fk.ReferencedDatabase))
                {
                    result.Error = $"外键“{fk.Name}”的引用库名不合法：{fk.ReferencedDatabase}";
                    return result;
                }
                string? localCols = FormatIndexColumns(fk.ColumnsText, out string fkErr);
                if (localCols == null)
                {
                    result.Error = $"外键“{fk.Name}”本表列：{fkErr}";
                    return result;
                }
                string? refCols = FormatIndexColumns(fk.ReferencedColumnsText, out fkErr);
                if (refCols == null)
                {
                    result.Error = $"外键“{fk.Name}”引用列：{fkErr}";
                    return result;
                }
                if (fk.ColumnsText.Split(',', StringSplitOptions.RemoveEmptyEntries).Length !=
                    fk.ReferencedColumnsText.Split(',', StringSplitOptions.RemoveEmptyEntries).Length)
                {
                    result.Error = $"外键“{fk.Name}”的本表列数与引用列数不一致";
                    return result;
                }
                foreach (string part in SplitColumns(fk.ColumnsText))
                {
                    bool exists = editedColumns.Any(c => string.Equals(c.Name, part, StringComparison.OrdinalIgnoreCase));
                    if (!exists)
                    {
                        result.Error = $"外键“{fk.Name}”引用了不存在的列：{part}";
                        return result;
                    }
                }

                if (fk.Original != null)
                {
                    string origRefDb = string.Equals(fk.Original.ReferencedDatabase, database, StringComparison.OrdinalIgnoreCase)
                        ? ""
                        : (fk.Original.ReferencedDatabase ?? "").Trim();
                    bool same = string.Equals(fk.Original.Name, fk.Name, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(NormalizeIndexColumns(fk.Original.ColumnsText), NormalizeIndexColumns(fk.ColumnsText), StringComparison.OrdinalIgnoreCase)
                                && string.Equals(origRefDb, fk.ReferencedDatabase, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(fk.Original.ReferencedTable, fk.ReferencedTable, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(NormalizeIndexColumns(fk.Original.ReferencedColumnsText), NormalizeIndexColumns(fk.ReferencedColumnsText), StringComparison.OrdinalIgnoreCase)
                                && string.Equals(NormalizeReferAction(fk.Original.OnDelete), fk.OnDelete, StringComparison.Ordinal)
                                && string.Equals(NormalizeReferAction(fk.Original.OnUpdate), fk.OnUpdate, StringComparison.Ordinal);
                    if (same) continue;
                    dropFkClauses.Add("DROP FOREIGN KEY " + Quote(fk.Original.Name));
                }
                var fkSql = new StringBuilder("ADD CONSTRAINT ").Append(Quote(fk.Name))
                    .Append(" FOREIGN KEY (").Append(localCols).Append(") REFERENCES ");
                fkSql.Append(fk.ReferencedDatabase.Length > 0 ? Quote(fk.ReferencedDatabase) + "." : "")
                      .Append(Quote(fk.ReferencedTable)).Append(" (").Append(refCols).Append(")");
                if (fk.OnDelete.Length > 0) fkSql.Append(" ON DELETE ").Append(fk.OnDelete);
                if (fk.OnUpdate.Length > 0) fkSql.Append(" ON UPDATE ").Append(fk.OnUpdate);
                addFkClauses.Add(fkSql.ToString());
            }

            // 1) 外键先摘掉，否则其依赖的主键/索引无法删除
            clauses.AddRange(dropFkClauses);

            // 2) 主键变更：先移除旧主键，最后再加新主键
            if (pkChanged && originalPk.Count > 0)
                clauses.Add("DROP PRIMARY KEY");

            // 3) 删除索引（放在删列之前，避免被删列上的索引约束干扰）
            clauses.AddRange(dropIndexClauses);

            // 4) 删除列
            foreach (var old in originalColumns)
            {
                if (!keptOriginalNames.Contains(old.Name))
                    clauses.Add("DROP COLUMN " + Quote(old.Name));
            }

            // 5) 修改/重命名已有列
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

            // 6) 新增列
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

            // 7) 新主键
            if (pkChanged && desiredPk.Count > 0)
                clauses.Add("ADD PRIMARY KEY (" + string.Join(", ", desiredPk.Select(Quote)) + ")");

            // 8) 新增/重建索引
            clauses.AddRange(addIndexClauses);

            if (clauses.Count == 0 && addFkClauses.Count == 0) return result;

            string head = "ALTER TABLE " + Quote(database) + "." + Quote(table);
            var sql = new StringBuilder();
            if (clauses.Count > 0)
                sql.Append(head).Append("\n  ").Append(string.Join(",\n  ", clauses)).Append(';');
            if (addFkClauses.Count > 0)
            {
                // 外键重建必须另起一条：MariaDB 在同一条 ALTER 里先 DROP 再 ADD 同名外键会报 errno 121
                if (sql.Length > 0) sql.Append("\n\n");
                sql.Append(head).Append("\n  ").Append(string.Join(",\n  ", addFkClauses)).Append(';');
            }
            result.Sql = sql.ToString();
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

        private static string NormalizeReferAction(string? raw)
        {
            string s = Regex.Replace((raw ?? "").Trim(), @"\s+", " ").ToUpperInvariant();
            if (s.Length == 0) return "RESTRICT";
            // 服务端元数据里的少见动作（如 SET DEFAULT）原样保留，避免无意义的 DROP+ADD
            return ReferentialAction.Contains(s) || ReferActionWordRegex.IsMatch(s) ? s : "";
        }

        private static bool IsPlainIdentifier(string value)
            => value.IndexOfAny(new[] { ';', '\n', '\r', '`' }) < 0;

        /// <summary>逗号列清单 → 纯列名（去掉前缀长度与空白）。</summary>
        private static List<string> SplitColumns(string text)
        {
            var list = new List<string>();
            foreach (string raw in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string part = raw.Trim();
                int cut = part.IndexOfAny(new[] { '(', ' ' });
                string name = cut > 0 ? part[..cut].Trim() : part;
                if (name.Length > 0) list.Add(name);
            }
            return list;
        }

        private static string NormalizeIndexColumns(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            return string.Join(",", (text ?? "").Split(',').Select(p => p.Trim()).Where(p => p.Length > 0));
        }

        private static string? FormatIndexColumns(string columnsText, out string error)
            => FormatIndexColumnsCore(columnsText, Quote, null, out error);

        private static string? FormatIndexColumns(string columnsText, DbProviderKind kind, out string error)
            => FormatIndexColumnsCore(columnsText, id => QuoteFor(kind, id), null, out error);

        private static string? FormatIndexColumns(string columnsText, DbProviderKind kind,
            IReadOnlyDictionary<string, string>? renameMap, out string error)
            => FormatIndexColumnsCore(columnsText, id => QuoteFor(kind, id), renameMap, out error);

        private static string? FormatIndexColumnsCore(string columnsText, Func<string, string> quote,
            IReadOnlyDictionary<string, string>? renameMap, out string error)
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
                if (renameMap != null && renameMap.TryGetValue(name, out string? mapped) && mapped.Length > 0)
                    name = mapped;
                formatted.Add(quote(name) + suffix);
            }
            if (formatted.Count == 0)
            {
                error = "未填写列";
                return null;
            }
            return string.Join(", ", formatted);
        }

        // ==================== 多方言共享辅助 ====================

        private static string QuoteFor(DbProviderKind kind, string identifier)
            => DbIdentifierQuoting.Quote(identifier, DbProviderCatalog.ByKind(kind).QuoteStyle);

        private static string EscapeFor(DbProviderKind kind, string text)
            => DbIdentifierQuoting.EscapeString(text, kind);

        private static int MaxIdentifierLength(DbProviderKind kind) => kind switch
        {
            DbProviderKind.PostgreSql => 63,
            DbProviderKind.SqlServer => 128,
            _ => 64
        };

        private static bool HasIllegalTypeChars(string text)
            => text.Contains(';') || text.Contains('\n') || text.Contains('\r');

        /// <summary>新方言共用的列校验与规范化；MySQL 保持原有校验逻辑不动。</summary>
        private static bool PrepareColumnsForDialect(IReadOnlyList<DbColumnEdit> editedColumns,
            DbDdlBuildResult result, DbProviderKind kind)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int autoCount = 0;
            int maxLen = MaxIdentifierLength(kind);
            foreach (var col in editedColumns)
            {
                col.Name = (col.Name ?? "").Trim();
                col.ColumnType = (col.ColumnType ?? "").Trim();
                col.DefaultValue = (col.DefaultValue ?? "").Trim();
                col.Comment = (col.Comment ?? "").Trim();
                if (col.Name.Length == 0)
                {
                    result.Error = "存在未填写列名的列";
                    return false;
                }
                if (col.Name.Length > maxLen)
                {
                    result.Error = $"列名过长（最多 {maxLen} 字符）：{col.Name}";
                    return false;
                }
                if (col.ColumnType.Length == 0)
                {
                    result.Error = $"列“{col.Name}”未填写类型";
                    return false;
                }
                if (HasIllegalTypeChars(col.ColumnType))
                {
                    result.Error = $"列“{col.Name}”的类型包含非法字符（分号/换行）";
                    return false;
                }
                if (col.ColumnType.Contains("--") || col.ColumnType.Contains("/*") || col.ColumnType.Contains("*/"))
                {
                    result.Error = $"列“{col.Name}”的类型包含非法注释符号";
                    return false;
                }
                if (!seen.Add(col.Name))
                {
                    result.Error = $"列名重复：{col.Name}";
                    return false;
                }
                if (col.AutoIncrement) autoCount++;
            }
            if (autoCount > 1)
            {
                result.Error = "一张表只能有一列自增/标识列";
                return false;
            }
            return true;
        }

        /// <summary>新方言共用的索引编辑校验与规范化。</summary>
        private static bool PrepareIndexEdits(IReadOnlyList<DbIndexEdit> editedIndexes, DbDdlBuildResult result,
            DbProviderKind kind)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var idx in editedIndexes)
            {
                idx.Name = (idx.Name ?? "").Trim();
                idx.ColumnsText = (idx.ColumnsText ?? "").Trim();
                if (idx.Name.Length == 0)
                {
                    result.Error = "存在未填写索引名的索引";
                    return false;
                }
                if (idx.Name.Length > MaxIdentifierLength(kind))
                {
                    result.Error = $"索引名过长（最多 {MaxIdentifierLength(kind)} 字符）：{idx.Name}";
                    return false;
                }
                if (string.Equals(idx.Name, "PRIMARY", StringComparison.OrdinalIgnoreCase))
                {
                    result.Error = "索引名 PRIMARY 由主键管理，请在“列”页签勾选主键";
                    return false;
                }
                if (kind == DbProviderKind.Sqlite &&
                    idx.Name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase))
                {
                    result.Error = $"索引名“{idx.Name}”使用了 SQLite 保留前缀 sqlite_";
                    return false;
                }
                if (idx.ColumnsText.Length == 0)
                {
                    result.Error = $"索引“{idx.Name}”未填写列";
                    return false;
                }
                if (idx.ColumnsText.Contains(';') || idx.ColumnsText.Contains('\n') || idx.ColumnsText.Contains('\r'))
                {
                    result.Error = $"索引“{idx.Name}”的列包含非法字符（分号/换行）";
                    return false;
                }
                if (!seen.Add(idx.Name))
                {
                    result.Error = $"索引名重复：{idx.Name}";
                    return false;
                }
                string? formatted = FormatIndexColumns(idx.ColumnsText, kind, out string colErr);
                if (formatted == null)
                {
                    result.Error = $"索引“{idx.Name}”：{colErr}";
                    return false;
                }
            }
            return true;
        }

        /// <summary>新方言共用的外键编辑校验与规范化。</summary>
        private static bool PrepareForeignKeyEdits(IReadOnlyList<DbForeignKeyEdit> editedForeignKeys,
            IReadOnlyList<DbColumnEdit> editedColumns, string database, DbDdlBuildResult result,
            DbProviderKind kind, bool allowEmptyReferencedColumns = false)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var fk in editedForeignKeys)
            {
                fk.Name = (fk.Name ?? "").Trim();
                fk.ColumnsText = (fk.ColumnsText ?? "").Trim();
                fk.ReferencedDatabase = (fk.ReferencedDatabase ?? "").Trim();
                fk.ReferencedTable = (fk.ReferencedTable ?? "").Trim();
                fk.ReferencedColumnsText = (fk.ReferencedColumnsText ?? "").Trim();
                fk.OnDelete = NormalizeReferAction(fk.OnDelete);
                fk.OnUpdate = NormalizeReferAction(fk.OnUpdate);
                if (fk.Name.Length == 0)
                {
                    result.Error = "存在未填写名的外键";
                    return false;
                }
                if (fk.Name.Length > MaxIdentifierLength(kind))
                {
                    result.Error = $"外键名过长（最多 {MaxIdentifierLength(kind)} 字符）：{fk.Name}";
                    return false;
                }
                if (fk.ColumnsText.Length == 0)
                {
                    result.Error = $"外键“{fk.Name}”未填写本表列";
                    return false;
                }
                if (fk.ReferencedTable.Length == 0)
                {
                    result.Error = $"外键“{fk.Name}”未填写引用表";
                    return false;
                }
                if (!allowEmptyReferencedColumns && fk.ReferencedColumnsText.Length == 0)
                {
                    result.Error = $"外键“{fk.Name}”未填写引用列";
                    return false;
                }
                if (fk.OnDelete.Length == 0 || fk.OnUpdate.Length == 0)
                {
                    result.Error = $"外键“{fk.Name}”的级联动作只支持 {string.Join(" / ", ReferentialAction)}";
                    return false;
                }
                if (!seen.Add(fk.Name))
                {
                    result.Error = $"外键名重复：{fk.Name}";
                    return false;
                }
                if (string.Equals(fk.ReferencedDatabase, database, StringComparison.OrdinalIgnoreCase))
                    fk.ReferencedDatabase = "";
                if (kind == DbProviderKind.Sqlite && fk.ReferencedDatabase.Length > 0)
                {
                    result.Error = $"SQLite 外键“{fk.Name}”只能引用当前数据库内的表";
                    return false;
                }
                if (fk.ReferencedDatabase.Length > 0 && !IsPlainIdentifier(fk.ReferencedDatabase))
                {
                    result.Error = $"外键“{fk.Name}”的引用库名不合法：{fk.ReferencedDatabase}";
                    return false;
                }
                string? localCols = FormatIndexColumns(fk.ColumnsText, kind, out string fkErr);
                if (localCols == null)
                {
                    result.Error = $"外键“{fk.Name}”本表列：{fkErr}";
                    return false;
                }
                if (fk.ReferencedColumnsText.Length > 0)
                {
                    string? refCols = FormatIndexColumns(fk.ReferencedColumnsText, kind, out fkErr);
                    if (refCols == null)
                    {
                        result.Error = $"外键“{fk.Name}”引用列：{fkErr}";
                        return false;
                    }
                    if (SplitColumns(fk.ColumnsText).Count != SplitColumns(fk.ReferencedColumnsText).Count)
                    {
                        result.Error = $"外键“{fk.Name}”的本表列数与引用列数不一致";
                        return false;
                    }
                }
                foreach (string part in SplitColumns(fk.ColumnsText))
                {
                    if (!editedColumns.Any(c => string.Equals(c.Name, part, StringComparison.OrdinalIgnoreCase) ||
                                                (c.Original != null && string.Equals(c.Original.Name, part, StringComparison.OrdinalIgnoreCase))))
                    {
                        result.Error = $"外键“{fk.Name}”引用了不存在的列：{part}";
                        return false;
                    }
                }
            }
            return true;
        }

        /// <summary>校验新增或已改动的索引列在编辑后的表中存在；未改动的索引交给数据库在列重命名时自动维护。</summary>
        private static bool ValidateChangedIndexColumns(IReadOnlyList<DbIndexEdit> editedIndexes,
            IReadOnlyList<DbColumnEdit> editedColumns, DbDdlBuildResult result)
        {
            foreach (var idx in editedIndexes)
            {
                bool unchanged = idx.Original != null &&
                                 string.Equals(idx.Original.Name, idx.Name, StringComparison.OrdinalIgnoreCase) &&
                                 idx.Original.Unique == idx.Unique &&
                                 string.Equals(NormalizeIndexColumns(idx.Original.ColumnsText),
                                     NormalizeIndexColumns(idx.ColumnsText), StringComparison.OrdinalIgnoreCase);
                if (unchanged) continue;
                foreach (string part in SplitColumns(idx.ColumnsText))
                {
                    if (!editedColumns.Any(c => string.Equals(c.Name, part, StringComparison.OrdinalIgnoreCase) ||
                                                (c.Original != null && string.Equals(c.Original.Name, part, StringComparison.OrdinalIgnoreCase))))
                    {
                        result.Error = $"索引“{idx.Name}”引用了不存在的列：{part}";
                        return false;
                    }
                }
            }
            return true;
        }

        /// <summary>把列清单里的旧列名按重命名映射换新名（保留 (前缀长度) / DESC 等后缀）。</summary>
        private static string MapColumnNames(string columnsText, IReadOnlyDictionary<string, string>? renameMap)
        {
            if (renameMap == null || renameMap.Count == 0 || string.IsNullOrWhiteSpace(columnsText))
                return columnsText;
            var parts = columnsText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                int cut = part.IndexOfAny(new[] { '(', ' ' });
                string name = cut > 0 ? part[..cut].Trim() : part;
                string suffix = cut > 0 ? part[cut..].Trim() : "";
                if (renameMap.TryGetValue(name, out string? mapped) && mapped.Length > 0)
                    name = mapped;
                parts[i] = suffix.Length > 0 ? name + suffix : name;
            }
            return string.Join(", ", parts);
        }

        private static Dictionary<string, string> BuildRenameMap(IReadOnlyList<DbColumnEdit> editedColumns)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var col in editedColumns)
            {
                if (col.Original == null) continue;
                if (!string.Equals(col.Original.Name, col.Name, StringComparison.Ordinal))
                    map[col.Original.Name] = col.Name;
            }
            return map;
        }

        /// <summary>新方言默认值格式化：按方言处理字符串转义与常用函数/关键字表达式。</summary>
        private static string? FormatDefaultFor(DbProviderKind kind, string? raw, out string error)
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
            if (IsQuotedLiteral(s, kind)) return s;
            if (NumericDefaultRegex.IsMatch(s)) return s;
            string upper = s.ToUpperInvariant();
            if (upper is "TRUE" or "FALSE")
                return s;
            if (upper is "CURRENT_TIMESTAMP" or "CURRENT_DATE" or "CURRENT_TIME" or
                "LOCALTIME" or "LOCALTIMESTAMP")
                return kind == DbProviderKind.SqlServer ? "CURRENT_TIMESTAMP" : s;
            if (kind == DbProviderKind.PostgreSql &&
                upper is "CURRENT_USER" or "SESSION_USER" or "USER")
                return s;
            if (FunctionDefaultRegex.IsMatch(s)) return s;
            if (s.StartsWith("(", StringComparison.Ordinal) && s.EndsWith(")", StringComparison.Ordinal))
                return s;
            if (kind == DbProviderKind.PostgreSql && s.Contains("::", StringComparison.Ordinal) &&
                s.StartsWith("'", StringComparison.Ordinal))
                return s;
            return "'" + EscapeFor(kind, s) + "'";
        }

        private static bool IsQuotedLiteral(string s, DbProviderKind kind)
        {
            if (s.Length < 2) return false;
            int start = 0;
            if (kind == DbProviderKind.SqlServer && (s[0] == 'N' || s[0] == 'n') && s.Length >= 3 && s[1] == '\'')
                start = 1;
            if (s[start] != '\'' || s[^1] != '\'') return false;
            for (int i = start + 1; i < s.Length - 1; i++)
            {
                if (s[i] != '\'') continue;
                if (i + 1 < s.Length - 1 && s[i + 1] == '\'')
                {
                    i++;
                    continue;
                }
                return false; // 字符串内部出现未转义的单引号，说明不是单一字符串字面量
            }
            return true;
        }

        private static string ColumnDefaultForOutput(DbColumnEdit col, DbProviderKind kind, out string error)
        {
            error = "";
            if (col.Original != null)
            {
                string origRaw = col.Original.HasDefault ? (col.Original.DefaultValue ?? "").Trim() : "";
                string newRaw = (col.DefaultValue ?? "").Trim();
                if (string.Equals(origRaw, newRaw, StringComparison.Ordinal))
                {
                    if (!col.Original.HasDefault) return "";
                    // 原默认值直接沿用服务端返回文本，避免改变已有表达式语义
                    return string.Equals(origRaw, "NULL", StringComparison.OrdinalIgnoreCase) ? "" : origRaw;
                }
            }
            string? formatted = FormatDefaultFor(kind, col.DefaultValue, out string fmtErr);
            if (fmtErr.Length > 0)
            {
                error = $"列“{col.Name}”：{fmtErr}";
                return "";
            }
            return formatted ?? "";
        }
    }
}
