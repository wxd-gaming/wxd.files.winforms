using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace wxd.files.winforms
{
    /// <summary>
    /// PostgreSQL 表结构修改 DDL：列增删改/重命名、主键、唯一约束与普通索引、外键、列注释。
    /// 全部逐条生成 ALTER TABLE / CREATE INDEX / COMMENT ON COLUMN，便于预览与定位失败语句。
    /// 本项目中 database 参数代表模式（schema），identifier 用双引号引用。
    /// </summary>
    internal static partial class DbTableDdlBuilder
    {
        private const DbProviderKind PgKind = DbProviderKind.PostgreSql;

        private static DbDdlBuildResult BuildPostgreSqlAlterTable(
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
                Note = "确认后将逐条执行以上 DDL；PostgreSQL 的 DDL 失败时不会自动回滚已执行部分，建议先备份。"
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
            if (!PrepareColumnsForDialect(editedColumns, result, PgKind)) return result;
            // 表达式索引（列清单为空）在设计器里只读保留：未改动的不参与校验与增删
            var editableIndexEdits = new List<DbIndexEdit>();
            foreach (var idx in editedIndexes)
            {
                if (idx.Original != null && idx.Original.Columns.Count == 0 &&
                    (idx.ColumnsText ?? "").Trim().Length == 0 &&
                    string.Equals(idx.Original.Name, (idx.Name ?? "").Trim(), StringComparison.OrdinalIgnoreCase) &&
                    idx.Original.Unique == idx.Unique)
                    continue;
                editableIndexEdits.Add(idx);
            }
            if (!PrepareIndexEdits(editableIndexEdits, result, PgKind)) return result;
            if (!PrepareForeignKeyEdits(editedForeignKeys, editedColumns, database, result, PgKind)) return result;
            if (!ValidateChangedIndexColumns(editableIndexEdits, editedColumns, result)) return result;

            string Q(string id) => QuoteFor(PgKind, id);
            string qualified = Q(database) + "." + Q(table);
            var renameMap = BuildRenameMap(editedColumns);

            // ===== 主键信息 =====
            var originalPk = originalColumns.Where(c => c.IsPrimaryKey).Select(c => c.Name).ToList();
            var desiredPk = editedColumns.Where(c => c.PrimaryKey).Select(c => c.Name).ToList();
            bool pkChanged = !SequenceEqualIgnoreCase(originalPk, desiredPk);
            var primaryIndex = originalIndexes.FirstOrDefault(i => i.Primary);
            string pkName = primaryIndex != null && primaryIndex.ConstraintName.Length > 0
                ? primaryIndex.ConstraintName
                : table + "_pkey";

            // ===== 前置：删除被移除/改动的约束与索引（放在改列之前，避免依赖阻塞） =====
            var dropStatements = new List<string>();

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

            // 索引 / 唯一约束删除与重建
            var originalNonPrimary = originalIndexes.Where(i => !i.Primary).ToList();
            var keptOriginalIdx = new HashSet<string>(
                editedIndexes.Where(i => i.Original != null).Select(i => i.Original!.Name),
                StringComparer.OrdinalIgnoreCase);
            foreach (var oldIdx in originalNonPrimary)
            {
                if (keptOriginalIdx.Contains(oldIdx.Name)) continue;
                dropStatements.Add(oldIdx.ConstraintName.Length > 0
                    ? "ALTER TABLE " + qualified + " DROP CONSTRAINT " + Q(oldIdx.ConstraintName) + ";"
                    : "DROP INDEX " + Q(database) + "." + Q(oldIdx.Name) + ";");
            }

            var indexStatements = new List<string>();
            foreach (var idx in editableIndexEdits)
            {
                string mappedCols = MapColumnNames(idx.ColumnsText, renameMap);
                string? formattedCols = FormatIndexColumns(mappedCols, PgKind, out string colErr);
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
                        : "DROP INDEX " + Q(database) + "." + Q(idx.Original.Name) + ";");
                }
                if (originalWasConstraint && idx.Unique)
                {
                    // 原为唯一约束的索引改成新定义时继续用约束形态（外键可引用唯一约束）
                    indexStatements.Add("ALTER TABLE " + qualified + " ADD CONSTRAINT " + Q(idx.Name) +
                                        " UNIQUE (" + formattedCols + ");");
                }
                else
                {
                    indexStatements.Add("CREATE " + (idx.Unique ? "UNIQUE " : "") + "INDEX " +
                                        Q(database) + "." + Q(idx.Name) + " ON " + qualified +
                                        " (" + formattedCols + ");");
                }
            }

            // ===== 列操作 =====
            var keptOriginalNames = new HashSet<string>(
                editedColumns.Where(c => c.Original != null).Select(c => c.Original!.Name),
                StringComparer.OrdinalIgnoreCase);
            var dropColumnStatements = new List<string>();
            foreach (var old in originalColumns)
            {
                if (!keptOriginalNames.Contains(old.Name))
                    dropColumnStatements.Add("ALTER TABLE " + qualified + " DROP COLUMN " + Q(old.Name) + ";");
            }

            var renameStatements = new List<string>();
            var alterStatements = new List<string>();
            var commentStatements = new List<string>();
            var addColumnStatements = new List<string>();

            foreach (var col in editedColumns)
            {
                if (col.Original != null)
                {
                    var orig = col.Original;
                    string origName = orig.Name;
                    if (!string.Equals(origName, col.Name, StringComparison.Ordinal))
                    {
                        renameStatements.Add("ALTER TABLE " + qualified + " RENAME COLUMN " +
                                             Q(origName) + " TO " + Q(col.Name) + ";");
                    }

                    var actions = new List<string>();
                    string qCol = Q(col.Name);

                    // 类型
                    string origType = (orig.ColumnType ?? "").Trim();
                    if (!string.Equals(origType, col.ColumnType, StringComparison.OrdinalIgnoreCase))
                    {
                        actions.Add("ALTER COLUMN " + qCol + " TYPE " + col.ColumnType +
                                    " USING " + qCol + "::" + col.ColumnType);
                    }

                    // 可空
                    if (orig.AllowNull != col.AllowNull)
                    {
                        actions.Add("ALTER COLUMN " + qCol + (col.AllowNull ? " DROP NOT NULL" : " SET NOT NULL"));
                    }

                    // 自增 / 默认值
                    bool origAuto = orig.IsAutoIncrement;
                    bool newAuto = col.AutoIncrement;
                    string origDefaultRaw = orig.HasDefault ? (orig.DefaultValue ?? "").Trim() : "";
                    string newDefaultRaw = (col.DefaultValue ?? "").Trim();
                    bool origIsSerial = origAuto && orig.HasDefault &&
                                        origDefaultRaw.StartsWith("nextval(", StringComparison.OrdinalIgnoreCase);

                    if (newAuto)
                    {
                        if (!IsPgIdentityType(col.ColumnType))
                        {
                            result.Error = $"列“{col.Name}”的自增（IDENTITY）仅支持 smallint / integer / bigint 类型";
                            return result;
                        }
                        if (!origAuto)
                        {
                            if (orig.HasDefault)
                                actions.Add("ALTER COLUMN " + qCol + " DROP DEFAULT");
                            if (newDefaultRaw.Length > 0)
                            {
                                result.Error = $"列“{col.Name}”勾选自增时不能再填写默认值，请清空默认值";
                                return result;
                            }
                            actions.Add("ALTER COLUMN " + qCol + " ADD GENERATED BY DEFAULT AS IDENTITY");
                        }
                        else
                        {
                            // 原来已是自增（serial / identity），保持原有机制；不允许同时改写默认值
                            if (!string.Equals(origDefaultRaw, newDefaultRaw, StringComparison.Ordinal) &&
                                newDefaultRaw.Length > 0)
                            {
                                result.Error = $"列“{col.Name}”为自增列，不能同时修改默认值；如需自定义默认值请先取消“自增”";
                                return result;
                            }
                        }
                    }
                    else if (origAuto)
                    {
                        // 关闭自增
                        if (origIsSerial)
                        {
                            actions.Add("ALTER COLUMN " + qCol + " DROP DEFAULT");
                            if (newDefaultRaw.Length > 0 &&
                                !string.Equals(newDefaultRaw, origDefaultRaw, StringComparison.Ordinal))
                            {
                                string? defSql = FormatDefaultFor(PgKind, newDefaultRaw, out string defErr);
                                if (defErr.Length > 0)
                                {
                                    result.Error = $"列“{col.Name}”：{defErr}";
                                    return result;
                                }
                                actions.Add("ALTER COLUMN " + qCol + " SET DEFAULT " + defSql);
                            }
                        }
                        else
                        {
                            actions.Add("ALTER COLUMN " + qCol + " DROP IDENTITY IF EXISTS");
                            if (newDefaultRaw.Length > 0)
                            {
                                string? defSql = FormatDefaultFor(PgKind, newDefaultRaw, out string defErr);
                                if (defErr.Length > 0)
                                {
                                    result.Error = $"列“{col.Name}”：{defErr}";
                                    return result;
                                }
                                actions.Add("ALTER COLUMN " + qCol + " SET DEFAULT " + defSql);
                            }
                        }
                    }
                    else
                    {
                        string origDefText = orig.HasDefault ? origDefaultRaw : "";
                        if (!string.Equals(origDefText, newDefaultRaw, StringComparison.Ordinal))
                        {
                            if (newDefaultRaw.Length == 0)
                            {
                                if (orig.HasDefault)
                                    actions.Add("ALTER COLUMN " + qCol + " DROP DEFAULT");
                            }
                            else
                            {
                                string? defSql = FormatDefaultFor(PgKind, newDefaultRaw, out string defErr);
                                if (defErr.Length > 0)
                                {
                                    result.Error = $"列“{col.Name}”：{defErr}";
                                    return result;
                                }
                                actions.Add("ALTER COLUMN " + qCol + " SET DEFAULT " + defSql);
                            }
                        }
                    }

                    if (actions.Count > 0)
                    {
                        alterStatements.Add("ALTER TABLE " + qualified + "\n  " +
                                            string.Join(",\n  ", actions) + ";");
                    }

                    // 列注释
                    string origComment = (orig.Comment ?? "").Trim();
                    string newComment = col.Comment.Trim();
                    if (!string.Equals(origComment, newComment, StringComparison.Ordinal))
                    {
                        commentStatements.Add(newComment.Length == 0
                            ? "COMMENT ON COLUMN " + qualified + "." + Q(col.Name) + " IS NULL;"
                            : "COMMENT ON COLUMN " + qualified + "." + Q(col.Name) + " IS '" +
                              EscapeFor(PgKind, newComment) + "';");
                    }
                }
                else
                {
                    // 新增列
                    var def = new StringBuilder();
                    def.Append(Q(col.Name)).Append(' ').Append(col.ColumnType);
                    if (!col.AllowNull) def.Append(" NOT NULL");
                    if (col.AutoIncrement)
                    {
                        if (!IsPgIdentityType(col.ColumnType))
                        {
                            result.Error = $"列“{col.Name}”的自增（IDENTITY）仅支持 smallint / integer / bigint 类型";
                            return result;
                        }
                        if (col.DefaultValue.Length > 0)
                        {
                            result.Error = $"列“{col.Name}”勾选自增时不能再填写默认值，请清空默认值";
                            return result;
                        }
                        def.Append(" GENERATED BY DEFAULT AS IDENTITY");
                    }
                    else
                    {
                        string? defSql = FormatDefaultFor(PgKind, col.DefaultValue, out string defErr);
                        if (defErr.Length > 0)
                        {
                            result.Error = $"列“{col.Name}”：{defErr}";
                            return result;
                        }
                        if (!string.IsNullOrEmpty(defSql)) def.Append(" DEFAULT ").Append(defSql);
                    }
                    addColumnStatements.Add("ALTER TABLE " + qualified + " ADD COLUMN " + def + ";");
                    if (col.Comment.Length > 0)
                    {
                        commentStatements.Add("COMMENT ON COLUMN " + qualified + "." + Q(col.Name) + " IS '" +
                                              EscapeFor(PgKind, col.Comment) + "';");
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
                                && string.Equals(NormalizeReferAction(fk.Original.OnDelete), fk.OnDelete, StringComparison.Ordinal)
                                && string.Equals(NormalizeReferAction(fk.Original.OnUpdate), fk.OnUpdate, StringComparison.Ordinal);
                    if (same) continue;
                    dropStatements.Add("ALTER TABLE " + qualified + " DROP CONSTRAINT " + Q(fk.Original.Name) + ";");
                }
                string localColsText = MapColumnNames(fk.ColumnsText, renameMap);
                string? localCols = FormatIndexColumns(localColsText, PgKind, out string fkErr);
                if (localCols == null)
                {
                    result.Error = $"外键“{fk.Name}”本表列：{fkErr}";
                    return result;
                }
                string refColsText = fk.ReferencedColumnsText;
                string refSchema = fk.ReferencedDatabase.Length > 0 ? fk.ReferencedDatabase : database;
                if (string.Equals(refSchema, database, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(fk.ReferencedTable, table, StringComparison.OrdinalIgnoreCase))
                    refColsText = MapColumnNames(refColsText, renameMap);
                string? refCols = FormatIndexColumns(refColsText, PgKind, out fkErr);
                if (refCols == null)
                {
                    result.Error = $"外键“{fk.Name}”引用列：{fkErr}";
                    return result;
                }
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
            stmts.AddRange(alterStatements);
            stmts.AddRange(addColumnStatements);
            stmts.AddRange(pkStatements);
            stmts.AddRange(indexStatements);
            stmts.AddRange(fkAddStatements);
            stmts.AddRange(commentStatements);

            if (stmts.Count == 0) return result;
            result.Sql = string.Join("\n\n", stmts);
            return result;
        }

        private static bool IsPgIdentityType(string columnType)
        {
            string t = (columnType ?? "").Trim().ToLowerInvariant();
            return t is "smallint" or "integer" or "int" or "int2" or "int4" or "bigint" or "int8";
        }
    }
}
