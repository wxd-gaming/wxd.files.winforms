using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace wxd.files.winforms
{
    /// <summary>
    /// SQL Server 表结构修改 DDL：列增删改/重命名、IDENTITY、默认值约束、主键/唯一约束/普通索引、外键、
    /// 列注释（MS_Description 扩展属性）。本项目中 database 参数代表架构（schema），标识符用方括号引用。
    /// </summary>
    internal static partial class DbTableDdlBuilder
    {
        private const DbProviderKind MsKind = DbProviderKind.SqlServer;

        private static DbDdlBuildResult BuildSqlServerAlterTable(
            string database, string table,
            IReadOnlyList<DbColumnInfo> originalColumns,
            IReadOnlyList<DbColumnEdit> editedColumns,
            IReadOnlyList<DbIndexInfo> originalIndexes,
            IReadOnlyList<DbIndexEdit> editedIndexes,
            IReadOnlyList<DbForeignKeyInfo> originalForeignKeys,
            IReadOnlyList<DbForeignKeyEdit> editedForeignKeys)
        {
            var result = new DbDdlBuildResult
            {
                Note = "确认后将逐条执行以上 DDL；SQL Server 的 DDL 不可回滚，建议先备份或确认表可重建。"
            };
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
            if (!PrepareColumnsForDialect(editedColumns, result, MsKind)) return result;
            if (!PrepareIndexEdits(editedIndexes, result, MsKind)) return result;
            if (!PrepareForeignKeyEdits(editedForeignKeys, editedColumns, database, result, MsKind)) return result;
            if (!ValidateChangedIndexColumns(editedIndexes, editedColumns, result)) return result;

            string Q(string id) => QuoteFor(MsKind, id);
            string qualified = Q(database) + "." + Q(table);
            var renameMap = BuildRenameMap(editedColumns);

            // ===== 列校验（IDENTITY 限制） =====
            foreach (var col in editedColumns)
            {
                if (col.AutoIncrement)
                {
                    if (col.AllowNull)
                    {
                        result.Error = $"列“{col.Name}”为自增（IDENTITY），不允许 NULL，请取消“可空”勾选";
                        return result;
                    }
                    if (!IsSqlServerIdentityType(col.ColumnType))
                    {
                        result.Error = $"列“{col.Name}”的 IDENTITY 仅支持整数类型（tinyint/smallint/int/bigint/decimal/numeric）";
                        return result;
                    }
                    if (col.DefaultValue.Length > 0)
                    {
                        result.Error = $"列“{col.Name}”为自增（IDENTITY），不能同时设置默认值";
                        return result;
                    }
                }
                if (col.Original != null && col.Original.IsAutoIncrement != col.AutoIncrement)
                {
                    result.Error = $"SQL Server 不支持通过 ALTER 修改已有列的 IDENTITY 属性（列“{col.Name}”），需要重建表";
                    return result;
                }
            }

            // ===== 主键信息 =====
            var originalPk = originalColumns.Where(c => c.IsPrimaryKey).Select(c => c.Name).ToList();
            var desiredPk = editedColumns.Where(c => c.PrimaryKey).Select(c => c.Name).ToList();
            bool pkChanged = !SequenceEqualIgnoreCase(originalPk, desiredPk);
            var primaryIndex = originalIndexes.FirstOrDefault(i => i.Primary);
            string origPkName = primaryIndex != null && primaryIndex.ConstraintName.Length > 0
                ? primaryIndex.ConstraintName
                : "";
            string pkName = origPkName.Length > 0 ? origPkName : "PK_" + table;

            // ===== 前置：删除约束（默认值 / 外键 / 主键 / 索引） =====
            var dropStatements = new List<string>();
            var addDefaultStatements = new List<string>();
            var createIndexStatements = new List<string>();
            var extraPropertyStatements = new List<string>();

            // 已删除列的默认值约束要先摘掉
            var keptOriginalNames = new HashSet<string>(
                editedColumns.Where(c => c.Original != null).Select(c => c.Original!.Name),
                StringComparer.OrdinalIgnoreCase);
            foreach (var old in originalColumns)
            {
                if (keptOriginalNames.Contains(old.Name)) continue;
                if (old.HasDefault && old.DefaultConstraintName.Length > 0)
                    dropStatements.Add("ALTER TABLE " + qualified + " DROP CONSTRAINT " +
                                       Q(old.DefaultConstraintName) + ";");
            }

            // 外键删除
            var keptOriginalFks = new HashSet<string>(
                editedForeignKeys.Where(f => f.Original != null).Select(f => f.Original!.Name),
                StringComparer.OrdinalIgnoreCase);
            foreach (var oldFk in originalForeignKeys)
            {
                if (!keptOriginalFks.Contains(oldFk.Name))
                    dropStatements.Add("ALTER TABLE " + qualified + " DROP CONSTRAINT " + Q(oldFk.Name) + ";");
            }

            // 主键删除
            if (pkChanged && originalPk.Count > 0)
                dropStatements.Add("ALTER TABLE " + qualified + " DROP CONSTRAINT " + Q(pkName) + ";");

            // 索引 / 唯一约束删除
            var originalNonPrimary = originalIndexes.Where(i => !i.Primary).ToList();
            var keptOriginalIdx = new HashSet<string>(
                editedIndexes.Where(i => i.Original != null).Select(i => i.Original!.Name),
                StringComparer.OrdinalIgnoreCase);
            foreach (var oldIdx in originalNonPrimary)
            {
                if (keptOriginalIdx.Contains(oldIdx.Name)) continue;
                dropStatements.Add(oldIdx.ConstraintName.Length > 0
                    ? "ALTER TABLE " + qualified + " DROP CONSTRAINT " + Q(oldIdx.ConstraintName) + ";"
                    : "DROP INDEX " + Q(oldIdx.Name) + " ON " + qualified + ";");
            }

            foreach (var idx in editedIndexes)
            {
                string mappedCols = MapColumnNames(idx.ColumnsText, renameMap);
                string? formattedCols = FormatIndexColumns(mappedCols, MsKind, out string colErr);
                if (formattedCols == null)
                {
                    result.Error = $"索引“{idx.Name}”：{colErr}";
                    return result;
                }
                bool originalWasConstraint = idx.Original != null && idx.Original.ConstraintName.Length > 0;
                if (idx.Original != null)
                {
                    bool same = string.Equals(idx.Original.Name, idx.Name, StringComparison.OrdinalIgnoreCase)
                                && idx.Original.Unique == idx.Unique
                                && string.Equals(NormalizeIndexColumns(idx.Original.ColumnsText),
                                    NormalizeIndexColumns(idx.ColumnsText), StringComparison.OrdinalIgnoreCase);
                    if (same) continue;
                    dropStatements.Add(originalWasConstraint
                        ? "ALTER TABLE " + qualified + " DROP CONSTRAINT " + Q(idx.Original.ConstraintName) + ";"
                        : "DROP INDEX " + Q(idx.Original.Name) + " ON " + qualified + ";");
                }
                if (originalWasConstraint && idx.Unique)
                {
                    createIndexStatements.Add("ALTER TABLE " + qualified + " ADD CONSTRAINT " + Q(idx.Name) +
                                              " UNIQUE (" + formattedCols + ");");
                }
                else
                {
                    createIndexStatements.Add("CREATE " + (idx.Unique ? "UNIQUE " : "") + "INDEX " + Q(idx.Name) +
                                              " ON " + qualified + " (" + formattedCols + ");");
                }
            }

            // ===== 列操作 =====
            var dropColumnStatements = new List<string>();
            foreach (var old in originalColumns)
            {
                if (!keptOriginalNames.Contains(old.Name))
                    dropColumnStatements.Add("ALTER TABLE " + qualified + " DROP COLUMN " + Q(old.Name) + ";");
            }

            var renameStatements = new List<string>();
            var alterColumnStatements = new List<string>();
            var addColumnStatements = new List<string>();

            foreach (var col in editedColumns)
            {
                if (col.Original != null)
                {
                    var orig = col.Original;
                    string qCol = Q(col.Name);
                    if (!string.Equals(orig.Name, col.Name, StringComparison.Ordinal))
                    {
                        string objName = Q(database) + "." + Q(table) + "." + Q(orig.Name);
                        renameStatements.Add("EXEC sp_rename " + SqlServerN(objName) + ", " +
                                             SqlServerN(col.Name) + ", N'COLUMN';");
                    }

                    string origType = (orig.ColumnType ?? "").Trim();
                    bool typeChanged = !string.Equals(origType, col.ColumnType, StringComparison.OrdinalIgnoreCase);
                    bool nullChanged = orig.AllowNull != col.AllowNull;
                    if (typeChanged || nullChanged)
                    {
                        alterColumnStatements.Add("ALTER TABLE " + qualified + " ALTER COLUMN " + qCol +
                                                  " " + col.ColumnType + (col.AllowNull ? " NULL" : " NOT NULL") + ";");
                    }

                    if (!col.AutoIncrement)
                    {
                        string origDefRaw = orig.HasDefault ? (orig.DefaultValue ?? "").Trim() : "";
                        string newDefRaw = col.DefaultValue.Trim();
                        bool defaultChanged = !string.Equals(origDefRaw, newDefRaw, StringComparison.Ordinal);
                        bool mustRecycleDefault = orig.HasDefault && (typeChanged || nullChanged || defaultChanged);
                        string? defName = orig.DefaultConstraintName.Length > 0
                            ? orig.DefaultConstraintName
                            : MakeDefaultConstraintName(table, orig.Name);
                        if (mustRecycleDefault && orig.DefaultConstraintName.Length > 0)
                        {
                            dropStatements.Add("ALTER TABLE " + qualified + " DROP CONSTRAINT " +
                                               Q(orig.DefaultConstraintName) + ";");
                        }
                        if (newDefRaw.Length > 0 && (!orig.HasDefault || mustRecycleDefault))
                        {
                            // 保持默认值内容不变时沿用服务端原文，避免改写表达式语义
                            string defSql;
                            if (orig.HasDefault && !defaultChanged)
                            {
                                defSql = origDefRaw;
                            }
                            else
                            {
                                string? formatted = FormatDefaultFor(MsKind, newDefRaw, out string defErr);
                                if (defErr.Length > 0)
                                {
                                    result.Error = $"列“{col.Name}”：{defErr}";
                                    return result;
                                }
                                defSql = formatted ?? "";
                            }
                            if (defSql.Length > 0)
                            {
                                addDefaultStatements.Add("ALTER TABLE " + qualified + " ADD CONSTRAINT " +
                                                         Q(defName!) + " DEFAULT " + defSql + " FOR " + qCol + ";");
                            }
                        }
                    }

                    // 列注释（扩展属性）
                    string origComment = (orig.Comment ?? "").Trim();
                    string newComment = col.Comment.Trim();
                    if (!string.Equals(origComment, newComment, StringComparison.Ordinal))
                    {
                        if (newComment.Length == 0)
                        {
                            if (origComment.Length > 0)
                            {
                                extraPropertyStatements.Add("EXEC sp_dropextendedproperty N'MS_Description', " +
                                    SqlServerN("SCHEMA") + ", " + SqlServerN(database) + ", " +
                                    SqlServerN("TABLE") + ", " + SqlServerN(table) + ", " +
                                    SqlServerN("COLUMN") + ", " + SqlServerN(col.Name) + ";");
                            }
                        }
                        else
                        {
                            string proc = origComment.Length > 0
                                ? "sp_updateextendedproperty"
                                : "sp_addextendedproperty";
                            extraPropertyStatements.Add("EXEC " + proc + " N'MS_Description', " +
                                SqlServerN(newComment) + ", " +
                                SqlServerN("SCHEMA") + ", " + SqlServerN(database) + ", " +
                                SqlServerN("TABLE") + ", " + SqlServerN(table) + ", " +
                                SqlServerN("COLUMN") + ", " + SqlServerN(col.Name) + ";");
                        }
                    }
                }
                else
                {
                    // 新增列
                    var def = new StringBuilder();
                    def.Append(Q(col.Name)).Append(' ').Append(col.ColumnType);
                    if (col.AutoIncrement)
                        def.Append(" IDENTITY(1,1) NOT NULL");
                    else
                        def.Append(col.AllowNull ? " NULL" : " NOT NULL");
                    addColumnStatements.Add("ALTER TABLE " + qualified + " ADD " + def + ";");

                    if (!col.AutoIncrement && col.DefaultValue.Length > 0)
                    {
                        string? formatted = FormatDefaultFor(MsKind, col.DefaultValue, out string defErr);
                        if (defErr.Length > 0)
                        {
                            result.Error = $"列“{col.Name}”：{defErr}";
                            return result;
                        }
                        string defName = MakeDefaultConstraintName(table, col.Name);
                        addDefaultStatements.Add("ALTER TABLE " + qualified + " ADD CONSTRAINT " +
                                                 Q(defName) + " DEFAULT " + formatted + " FOR " + Q(col.Name) + ";");
                    }
                    if (col.Comment.Length > 0)
                    {
                        extraPropertyStatements.Add("EXEC sp_addextendedproperty N'MS_Description', " +
                            SqlServerN(col.Comment) + ", " +
                            SqlServerN("SCHEMA") + ", " + SqlServerN(database) + ", " +
                            SqlServerN("TABLE") + ", " + SqlServerN(table) + ", " +
                            SqlServerN("COLUMN") + ", " + SqlServerN(col.Name) + ";");
                    }
                }
            }

            // ===== 主键新增 =====
            var pkStatements = new List<string>();
            if (pkChanged && desiredPk.Count > 0)
            {
                foreach (var pkCol in editedColumns.Where(c => c.PrimaryKey))
                {
                    if (pkCol.AllowNull)
                    {
                        result.Error = $"主键列“{pkCol.Name}”不能允许 NULL，请取消“可空”勾选";
                        return result;
                    }
                }
                pkStatements.Add("ALTER TABLE " + qualified + " ADD CONSTRAINT " + Q(pkName) +
                                 " PRIMARY KEY (" + string.Join(", ", desiredPk.Select(Q)) + ");");
            }

            // ===== 外键新增 / 变更 =====
            var fkAddStatements = new List<string>();
            foreach (var fk in editedForeignKeys)
            {
                fk.OnDelete = NormalizeSqlServerAction(fk.OnDelete);
                fk.OnUpdate = NormalizeSqlServerAction(fk.OnUpdate);
                if (fk.Original != null)
                {
                    string origRefDb = string.Equals(fk.Original.ReferencedDatabase, database, StringComparison.OrdinalIgnoreCase)
                        ? ""
                        : (fk.Original.ReferencedDatabase ?? "").Trim();
                    bool same = string.Equals(fk.Original.Name, fk.Name, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(NormalizeIndexColumns(fk.Original.ColumnsText),
                                    NormalizeIndexColumns(fk.ColumnsText), StringComparison.OrdinalIgnoreCase)
                                && string.Equals(origRefDb, fk.ReferencedDatabase, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(fk.Original.ReferencedTable, fk.ReferencedTable, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(NormalizeIndexColumns(fk.Original.ReferencedColumnsText),
                                    NormalizeIndexColumns(fk.ReferencedColumnsText), StringComparison.OrdinalIgnoreCase)
                                && string.Equals(NormalizeSqlServerAction(fk.Original.OnDelete), fk.OnDelete, StringComparison.Ordinal)
                                && string.Equals(NormalizeSqlServerAction(fk.Original.OnUpdate), fk.OnUpdate, StringComparison.Ordinal);
                    if (same) continue;
                    dropStatements.Add("ALTER TABLE " + qualified + " DROP CONSTRAINT " + Q(fk.Original.Name) + ";");
                }
                string localColsText = MapColumnNames(fk.ColumnsText, renameMap);
                string? localCols = FormatIndexColumns(localColsText, MsKind, out string fkErr);
                if (localCols == null)
                {
                    result.Error = $"外键“{fk.Name}”本表列：{fkErr}";
                    return result;
                }
                string? refCols = FormatIndexColumns(fk.ReferencedColumnsText, MsKind, out fkErr);
                if (refCols == null)
                {
                    result.Error = $"外键“{fk.Name}”引用列：{fkErr}";
                    return result;
                }
                string refSchema = fk.ReferencedDatabase.Length > 0 ? fk.ReferencedDatabase : database;
                var sb = new StringBuilder("ALTER TABLE ").Append(qualified)
                    .Append(" ADD CONSTRAINT ").Append(Q(fk.Name))
                    .Append(" FOREIGN KEY (").Append(localCols).Append(") REFERENCES ")
                    .Append(Q(refSchema)).Append('.').Append(Q(fk.ReferencedTable))
                    .Append(" (").Append(refCols).Append(')');
                if (fk.OnDelete.Length > 0) sb.Append(" ON DELETE ").Append(fk.OnDelete);
                if (fk.OnUpdate.Length > 0) sb.Append(" ON UPDATE ").Append(fk.OnUpdate);
                sb.Append(';');
                fkAddStatements.Add(sb.ToString());
            }

            var stmts = new List<string>();
            stmts.AddRange(dropStatements);
            stmts.AddRange(dropColumnStatements);
            stmts.AddRange(renameStatements);
            stmts.AddRange(alterColumnStatements);
            stmts.AddRange(addColumnStatements);
            stmts.AddRange(addDefaultStatements);
            stmts.AddRange(pkStatements);
            stmts.AddRange(createIndexStatements);
            stmts.AddRange(fkAddStatements);
            stmts.AddRange(extraPropertyStatements);

            if (stmts.Count == 0) return result;
            result.Sql = string.Join("\n", stmts);
            return result;
        }

        private static string NormalizeSqlServerAction(string? raw)
        {
            string action = NormalizeReferAction(raw);
            if (action.Length == 0) return "";
            return action == "RESTRICT" ? "NO ACTION" : action;
        }

        private static bool IsSqlServerIdentityType(string columnType)
        {
            string t = (columnType ?? "").Trim().ToLowerInvariant();
            int paren = t.IndexOf('(');
            if (paren > 0) t = t[..paren].Trim();
            return t is "tinyint" or "smallint" or "int" or "bigint" or "decimal" or "numeric";
        }

        private static string MakeDefaultConstraintName(string table, string column)
        {
            string name = "DF_" + table + "_" + column;
            if (name.Length > 128) name = name[..128];
            return name;
        }

        private static string SqlServerN(string text)
            => "N'" + (text ?? "").Replace("'", "''") + "'";
    }
}
