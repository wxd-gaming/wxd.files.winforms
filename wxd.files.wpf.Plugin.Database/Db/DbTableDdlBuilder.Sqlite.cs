using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace wxd.files.winforms
{
    /// <summary>
    /// SQLite 表结构修改：
    /// 1) 简单变更（只新增可 ADD COLUMN 的列 / 重命名列 / 删除不受约束的列 / 索引增删改）直接执行 ALTER TABLE；
    /// 2) 其余（改类型/默认值/可空/主键/自增、外键变更、删除带约束的列等）走官方推荐的重建表流程：
    ///    CREATE TABLE 新表 → INSERT SELECT 复制数据 → DROP 旧表 → RENAME → 重建索引与触发器，
    ///    执行时由 DbAdoSession.ExecuteTableDdlAsync 在事务中处理外键开关与 sqlite_sequence 保留。
    /// SQLite 不支持列注释，设计器里的注释会被忽略。
    /// </summary>
    internal static partial class DbTableDdlBuilder
    {
        private const DbProviderKind LiteKind = DbProviderKind.Sqlite;

        /// <summary>SQLite 表设计器单次重建的内部临时表前缀。</summary>
        private const string SqliteRebuildPrefix = "__wxd_new_";

        private static DbDdlBuildResult BuildSqliteAlterTable(
            string database, string table,
            IReadOnlyList<DbColumnInfo> originalColumns,
            IReadOnlyList<DbColumnEdit> editedColumns,
            IReadOnlyList<DbIndexInfo> originalIndexes,
            IReadOnlyList<DbIndexEdit> editedIndexes,
            IReadOnlyList<DbForeignKeyInfo> originalForeignKeys,
            IReadOnlyList<DbForeignKeyEdit> editedForeignKeys,
            DbTableDesignContext context)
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
            foreach (var col in editedColumns) col.Comment = "";
            if (!PrepareColumnsForDialect(editedColumns, result, LiteKind)) return result;

            // SQLite 自动索引（UNIQUE 约束对应的 sqlite_autoindex_*）不在设计器里直接编辑；
            // 表达式索引（columns 为空）在设计器里也按原 SQL 保留，不参与列清单校验。
            var editableIndexEdits = new List<DbIndexEdit>();
            var opaqueOriginalIndexes = new List<DbIndexInfo>();
            foreach (var idx in editedIndexes)
            {
                if (idx.Original != null && idx.Original.AutoCreated) continue;
                if (idx.Original != null && idx.Original.Columns.Count == 0 &&
                    idx.ColumnsText.Trim().Length == 0 &&
                    string.Equals(idx.Original.Name, (idx.Name ?? "").Trim(), StringComparison.OrdinalIgnoreCase) &&
                    idx.Original.Unique == idx.Unique)
                {
                    opaqueOriginalIndexes.Add(idx.Original);
                    continue;
                }
                editableIndexEdits.Add(idx);
            }
            if (!PrepareIndexEdits(editableIndexEdits, result, LiteKind)) return result;
            if (!PrepareForeignKeyEdits(editedForeignKeys, editedColumns, database, result, LiteKind,
                    allowEmptyReferencedColumns: true)) return result;
            if (!ValidateChangedIndexColumns(editableIndexEdits, editedColumns, result)) return result;

            string Q(string id) => QuoteFor(LiteKind, id);
            string qualified = Q(database) + "." + Q(table);
            var renameMap = BuildRenameMap(editedColumns);

            var keptOriginalCols = new HashSet<string>(
                editedColumns.Where(c => c.Original != null).Select(c => c.Original!.Name),
                StringComparer.OrdinalIgnoreCase);
            var addedCols = editedColumns.Where(c => c.Original == null).ToList();
            var removedCols = originalColumns.Where(o => !keptOriginalCols.Contains(o.Name)).ToList();
            var renamedCols = editedColumns
                .Where(c => c.Original != null && !string.Equals(c.Original.Name, c.Name, StringComparison.Ordinal))
                .ToList();
            bool columnDefChanged = editedColumns.Any(c => c.Original != null && IsSqliteColumnDefinitionChanged(c.Original, c));

            var originalPk = originalColumns.Where(c => c.IsPrimaryKey).Select(c => c.Name).ToList();
            var desiredPkCols = editedColumns.Where(c => c.PrimaryKey).ToList();
            var desiredPk = desiredPkCols.Select(c => c.Name).ToList();
            var desiredPkOldNames = desiredPkCols.Select(c => c.Original?.Name ?? c.Name).ToList();
            bool pkStructureChanged = !SequenceEqualIgnoreCase(originalPk, desiredPkOldNames);

            // ===== 索引差异 =====
            var originalExplicitIndexes = originalIndexes.Where(i => !i.Primary && !i.AutoCreated).ToList();
            var keptOrigIndexNames = new HashSet<string>(
                editableIndexEdits.Where(i => i.Original != null).Select(i => i.Original!.Name),
                StringComparer.OrdinalIgnoreCase);
            foreach (var opaque in opaqueOriginalIndexes) keptOrigIndexNames.Add(opaque.Name);
            var droppedIndexes = new List<DbIndexInfo>();
            foreach (var old in originalExplicitIndexes)
            {
                if (!keptOrigIndexNames.Contains(old.Name))
                    droppedIndexes.Add(old);
            }
            var addedIndexes = new List<DbIndexEdit>();
            foreach (var idx in editableIndexEdits)
            {
                if (idx.Original != null)
                {
                    bool same = string.Equals(idx.Original.Name, idx.Name, StringComparison.OrdinalIgnoreCase)
                                && idx.Original.Unique == idx.Unique
                                && string.Equals(NormalizeIndexColumns(idx.Original.ColumnsText),
                                    NormalizeIndexColumns(idx.ColumnsText), StringComparison.OrdinalIgnoreCase);
                    if (same) continue;
                    droppedIndexes.Add(idx.Original);
                }
                addedIndexes.Add(idx);
            }
            bool hasIndexChanges = droppedIndexes.Count > 0 || addedIndexes.Count > 0;

            // ===== 外键差异（SQLite 约束名不持久化，忽略名称比较） =====
            bool fkChanged = false;
            var keptOrigFkNames = new HashSet<string>(
                editedForeignKeys.Where(f => f.Original != null).Select(f => f.Original!.Name),
                StringComparer.OrdinalIgnoreCase);
            foreach (var oldFk in originalForeignKeys)
            {
                if (!keptOrigFkNames.Contains(oldFk.Name)) fkChanged = true;
            }
            foreach (var fk in editedForeignKeys)
            {
                if (fk.Original == null)
                {
                    fkChanged = true;
                    continue;
                }
                if (!SqliteFkSame(fk.Original, fk, database)) fkChanged = true;
            }

            bool hasColumnChanges = addedCols.Count > 0 || removedCols.Count > 0 || renamedCols.Count > 0 ||
                                    columnDefChanged || pkStructureChanged;
            if (!hasColumnChanges && !hasIndexChanges && !fkChanged)
                return result; // 没有需要应用的修改

            // ===== 新增列的基础校验 =====
            foreach (var col in addedCols)
            {
                string newDef = col.DefaultValue.Trim();
                if (!col.AllowNull && !col.AutoIncrement &&
                    (newDef.Length == 0 || string.Equals(newDef, "NULL", StringComparison.OrdinalIgnoreCase)))
                {
                    result.Error = $"新增列“{col.Name}”为 NOT NULL，必须填写非 NULL 的默认值（SQLite 无法为已有行补值）";
                    return result;
                }
            }

            // ===== 判断能否走原生 ALTER =====
            var version = ParseSqliteVersion(context.ServerVersion);
            bool needsRebuild = columnDefChanged || pkStructureChanged || fkChanged;
            if (!needsRebuild && removedCols.Count > 0)
            {
                if (!AtLeast(version, 3, 35, 0)) needsRebuild = true;
                var droppedIdxNames = new HashSet<string>(droppedIndexes.Select(i => i.Name), StringComparer.OrdinalIgnoreCase);
                foreach (var old in removedCols)
                {
                    if (old.IsPrimaryKey || old.IsAutoIncrement)
                    {
                        needsRebuild = true;
                        break;
                    }
                    bool indexed = originalIndexes.Any(i =>
                        !droppedIdxNames.Contains(i.Name) &&
                        i.Columns.Any(c => string.Equals(c, old.Name, StringComparison.OrdinalIgnoreCase)));
                    bool inFk = originalForeignKeys.Any(f =>
                        f.Columns.Any(c => string.Equals(c, old.Name, StringComparison.OrdinalIgnoreCase)));
                    bool referenced = originalForeignKeys.Any(f =>
                        f.ReferencedColumns.Any(c => string.Equals(c, old.Name, StringComparison.OrdinalIgnoreCase)) &&
                        string.Equals(f.ReferencedTable, table, StringComparison.OrdinalIgnoreCase));
                    if (indexed || inFk || referenced)
                    {
                        needsRebuild = true;
                        break;
                    }
                }
            }
            if (!needsRebuild && renamedCols.Count > 0 && !AtLeast(version, 3, 25, 0))
                needsRebuild = true;
            if (!needsRebuild)
            {
                foreach (var col in addedCols)
                {
                    if (col.PrimaryKey || col.AutoIncrement)
                    {
                        needsRebuild = true;
                        break;
                    }
                    string newDef = col.DefaultValue.Trim();
                    if (newDef.Length == 0) continue;
                    string? defSql = FormatDefaultFor(LiteKind, newDef, out string defErr);
                    if (defErr.Length > 0)
                    {
                        result.Error = $"列“{col.Name}”：{defErr}";
                        return result;
                    }
                    if (defSql == null || !IsSqliteConstantDefault(defSql))
                    {
                        // ADD COLUMN 不允许 CURRENT_TIMESTAMP / 括号表达式等非常量默认值，改走重建
                        needsRebuild = true;
                        break;
                    }
                }
            }

            return needsRebuild
                ? BuildSqliteRebuild(database, table, originalColumns, editedColumns, originalIndexes,
                    originalExplicitIndexes, opaqueOriginalIndexes, editableIndexEdits, editedForeignKeys,
                    addedCols, removedCols, renamedCols, desiredPkCols, addedIndexes, droppedIndexes, renameMap,
                    context, result)
                : BuildSqliteNative(database, table, renamedCols, addedCols, removedCols, addedIndexes,
                    droppedIndexes, renameMap, result);
        }

        // ==================== 原生 ALTER ====================

        private static DbDdlBuildResult BuildSqliteNative(
            string database, string table,
            List<DbColumnEdit> renamedCols,
            List<DbColumnEdit> addedCols,
            List<DbColumnInfo> removedCols,
            List<DbIndexEdit> addedIndexes,
            List<DbIndexInfo> droppedIndexes,
            Dictionary<string, string> renameMap,
            DbDdlBuildResult result)
        {
            string Q(string id) => QuoteFor(LiteKind, id);
            string qualified = Q(database) + "." + Q(table);
            var stmts = new List<string>();
            foreach (var oldIdx in droppedIndexes)
                stmts.Add("DROP INDEX " + Q(database) + "." + Q(oldIdx.Name) + ";");
            foreach (var col in renamedCols)
            {
                stmts.Add("ALTER TABLE " + qualified + " RENAME COLUMN " +
                          Q(col.Original!.Name) + " TO " + Q(col.Name) + ";");
            }
            foreach (var col in addedCols)
            {
                var def = new StringBuilder();
                def.Append(Q(col.Name)).Append(' ').Append(col.ColumnType);
                if (!col.AllowNull) def.Append(" NOT NULL");
                string newDef = col.DefaultValue.Trim();
                if (newDef.Length > 0)
                {
                    string? defSql = FormatDefaultFor(LiteKind, newDef, out string defErr);
                    if (defErr.Length > 0)
                    {
                        result.Error = $"列“{col.Name}”：{defErr}";
                        return result;
                    }
                    if (!string.IsNullOrEmpty(defSql)) def.Append(" DEFAULT ").Append(defSql);
                }
                stmts.Add("ALTER TABLE " + qualified + " ADD COLUMN " + def + ";");
            }
            foreach (var old in removedCols)
                stmts.Add("ALTER TABLE " + qualified + " DROP COLUMN " + Q(old.Name) + ";");
            foreach (var idx in addedIndexes)
            {
                string mappedCols = MapColumnNames(idx.ColumnsText, renameMap);
                string? formatted = FormatIndexColumns(mappedCols, LiteKind, out string colErr);
                if (formatted == null)
                {
                    result.Error = $"索引“{idx.Name}”：{colErr}";
                    return result;
                }
                stmts.Add("CREATE " + (idx.Unique ? "UNIQUE " : "") + "INDEX " + Q(database) + "." + Q(idx.Name) +
                          " ON " + Q(table) + " (" + formatted + ");");
            }
            if (stmts.Count == 0) return result;
            result.Sql = string.Join("\n", stmts);
            result.Note = "确认后将执行以上 DDL；SQLite 不支持 DDL 回滚，建议先备份数据库文件。";
            return result;
        }

        // ==================== 重建表 ====================

        private static DbDdlBuildResult BuildSqliteRebuild(
            string database, string table,
            IReadOnlyList<DbColumnInfo> originalColumns,
            IReadOnlyList<DbColumnEdit> editedColumns,
            IReadOnlyList<DbIndexInfo> originalIndexes,
            List<DbIndexInfo> originalExplicitIndexes,
            List<DbIndexInfo> opaqueOriginalIndexes,
            List<DbIndexEdit> editableIndexEdits,
            IReadOnlyList<DbForeignKeyEdit> editedForeignKeys,
            List<DbColumnEdit> addedCols,
            List<DbColumnInfo> removedCols,
            List<DbColumnEdit> renamedCols,
            List<DbColumnEdit> desiredPkCols,
            List<DbIndexEdit> addedIndexes,
            List<DbIndexInfo> droppedIndexes,
            Dictionary<string, string> renameMap,
            DbTableDesignContext context,
            DbDdlBuildResult result)
        {
            string Q(string id) => QuoteFor(LiteKind, id);
            string qualified = Q(database) + "." + Q(table);
            string newTable = SqliteRebuildPrefix + table;
            string qualifiedNew = Q(database) + "." + Q(newTable);

            // ===== 原表建表 SQL：检查生成列并提取表选项 =====
            string origTableSql = context.SchemaObjects
                .FirstOrDefault(o => string.Equals(o.Type, "table", StringComparison.OrdinalIgnoreCase))?.Sql ?? "";
            if (Regex.IsMatch(origTableSql, @"\bGENERATED\s+(?:ALWAYS\s+)?AS\s*\(", RegexOptions.IgnoreCase))
            {
                result.Error = "原表包含生成列（GENERATED AS），表设计器暂不支持重建该表；请在 SQL 页签修改";
                return result;
            }
            string tableOptions = ExtractSqliteTableOptions(origTableSql);
            bool hasCheck = Regex.IsMatch(origTableSql, @"\bCHECK\s*\(", RegexOptions.IgnoreCase);

            // ===== 自增主键校验 =====
            var keywordAutoCols = editedColumns.Where(SqliteWantsAutoIncrementKeyword).ToList();
            foreach (var col in keywordAutoCols)
            {
                if (desiredPkCols.Count != 1 || !col.PrimaryKey)
                {
                    result.Error = $"列“{col.Name}”勾选自增（AUTOINCREMENT）时必须是单列主键";
                    return result;
                }
                if (!string.Equals(col.ColumnType.Trim(), "INTEGER", StringComparison.OrdinalIgnoreCase))
                {
                    result.Error = $"列“{col.Name}”为自增主键时类型必须是 INTEGER（AUTOINCREMENT 只能用于 INTEGER PRIMARY KEY）";
                    return result;
                }
                if (col.DefaultValue.Trim().Length > 0)
                {
                    result.Error = $"列“{col.Name}”为自增主键，不能同时设置默认值";
                    return result;
                }
            }
            foreach (var col in editedColumns)
            {
                if (col.AutoIncrement && !col.PrimaryKey)
                {
                    result.Error = $"列“{col.Name}”勾选自增时必须是主键";
                    return result;
                }
                if (col.Original != null && col.Original.IsAutoIncrement && !col.Original.AutoIncrementExplicit &&
                    !col.AutoIncrement && col.PrimaryKey)
                {
                    result.Error = $"SQLite 的 INTEGER 主键始终由 rowid 自动生成，无法关闭自增（“{col.Name}”）；如需取消请修改主键或类型";
                    return result;
                }
            }

            // ===== 列定义 =====
            var columnLines = new List<string>();
            foreach (var col in editedColumns)
            {
                var sb = new StringBuilder("  ").Append(Q(col.Name)).Append(' ').Append(col.ColumnType);
                if (desiredPkCols.Count == 1 && col.PrimaryKey)
                {
                    sb.Append(" PRIMARY KEY");
                    if (SqliteWantsAutoIncrementKeyword(col)) sb.Append(" AUTOINCREMENT");
                }
                if (!col.AllowNull) sb.Append(" NOT NULL");
                string defSql = ColumnDefaultForOutput(col, LiteKind, out string defErr);
                if (defErr.Length > 0)
                {
                    result.Error = defErr;
                    return result;
                }
                if (defSql.Length > 0) sb.Append(" DEFAULT ").Append(defSql);
                columnLines.Add(sb.ToString());
            }

            var extraLines = new List<string>();
            if (desiredPkCols.Count > 1)
            {
                extraLines.Add("  PRIMARY KEY (" + string.Join(", ", desiredPkCols.Select(c => Q(c.Name))) + ")");
            }

            // 保留原表 UNIQUE 约束（SQLite 以自动索引形式保存，重建后需重新写进建表语句）
            var existingUniqueSignatures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var idx in editableIndexEdits.Where(i => i.Unique))
            {
                var mapped = SplitColumns(MapColumnNames(idx.ColumnsText, renameMap));
                existingUniqueSignatures.Add(string.Join(",", mapped).ToLowerInvariant());
            }
            foreach (var autoIdx in originalIndexes.Where(i => i.AutoCreated && !i.Primary))
            {
                var mappedCols = autoIdx.Columns
                    .Select(c => renameMap.TryGetValue(c, out string? mapped) ? mapped : c)
                    .ToList();
                if (mappedCols.Count == 0) continue;
                if (mappedCols.Any(c => !editedColumns.Any(ec => string.Equals(ec.Name, c, StringComparison.OrdinalIgnoreCase))))
                    continue; // 涉及的列已删除，约束随列一起移除
                string signature = string.Join(",", mappedCols).ToLowerInvariant();
                if (!existingUniqueSignatures.Add(signature)) continue;
                extraLines.Add("  UNIQUE (" + string.Join(", ", mappedCols.Select(Q)) + ")");
            }

            // 外键（列名按重命名映射；引用本表的引用列同样映射）
            foreach (var fk in editedForeignKeys)
            {
                string localColsText = MapColumnNames(fk.ColumnsText, renameMap);
                string? localCols = FormatIndexColumns(localColsText, LiteKind, out string fkErr);
                if (localCols == null)
                {
                    result.Error = $"外键“{fk.Name}”本表列：{fkErr}";
                    return result;
                }
                string refCols = "";
                if (fk.ReferencedColumnsText.Length > 0)
                {
                    string refText = string.Equals(fk.ReferencedTable, table, StringComparison.OrdinalIgnoreCase)
                        ? MapColumnNames(fk.ReferencedColumnsText, renameMap)
                        : fk.ReferencedColumnsText;
                    string? formattedRef = FormatIndexColumns(refText, LiteKind, out fkErr);
                    if (formattedRef == null)
                    {
                        result.Error = $"外键“{fk.Name}”引用列：{fkErr}";
                        return result;
                    }
                    refCols = formattedRef;
                }
                var fkSb = new StringBuilder("  CONSTRAINT ").Append(Q(fk.Name))
                    .Append(" FOREIGN KEY (").Append(localCols).Append(") REFERENCES ")
                    .Append(Q(fk.ReferencedTable));
                if (refCols.Length > 0) fkSb.Append(" (").Append(refCols).Append(')');
                if (fk.OnDelete.Length > 0) fkSb.Append(" ON DELETE ").Append(fk.OnDelete);
                if (fk.OnUpdate.Length > 0) fkSb.Append(" ON UPDATE ").Append(fk.OnUpdate);
                extraLines.Add(fkSb.ToString());
            }

            var allLines = new List<string>(columnLines);
            allLines.AddRange(extraLines);

            var createTableSql = new StringBuilder();
            createTableSql.Append("CREATE TABLE ").Append(qualifiedNew).Append(" (\n")
                .Append(string.Join(",\n", allLines)).Append("\n)");
            if (tableOptions.Length > 0) createTableSql.Append(' ').Append(tableOptions);
            createTableSql.Append(';');

            // ===== 复制数据（新增列不写入，交给默认值 / NULL；保留列按新列名 → 旧列名映射） =====
            var keptCols = editedColumns.Where(c => c.Original != null).ToList();
            if (keptCols.Count == 0)
            {
                result.Error = "重建表至少需要保留一列原有列（不能把所有列都删除后重建）";
                return result;
            }
            var insertSql = "INSERT INTO " + qualifiedNew + " (" +
                            string.Join(", ", keptCols.Select(c => Q(c.Name))) + ")\nSELECT " +
                            string.Join(", ", keptCols.Select(c => Q(c.Original!.Name))) + "\nFROM " +
                            qualified + ";";

            var statements = new List<string>();
            statements.Add(createTableSql.ToString());
            statements.Add(insertSql);
            statements.Add("DROP TABLE " + qualified + ";");
            statements.Add("ALTER TABLE " + qualifiedNew + " RENAME TO " + Q(table) + ";");

            // ===== 触发器：按原 SQL 重建 =====
            var triggerStatements = new List<string>();
            foreach (var item in context.SchemaObjects
                         .Where(o => string.Equals(o.Type, "trigger", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase))
            {
                string sql = (item.Sql ?? "").Trim();
                if (sql.Length == 0) continue;
                if (!sql.EndsWith(";", StringComparison.Ordinal)) sql += ";";
                triggerStatements.Add(sql);
                statements.Add(sql);
            }

            // ===== 索引：未改动且不涉及列重命名的直接沿用原 SQL（保留部分索引 / 表达式索引），其余按定义重建 =====
            var originalIndexSql = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in context.SchemaObjects.Where(o =>
                         string.Equals(o.Type, "index", StringComparison.OrdinalIgnoreCase)))
            {
                if (item.Name.Length > 0 && !string.IsNullOrWhiteSpace(item.Sql))
                    originalIndexSql[item.Name] = item.Sql.Trim();
            }
            var indexStatements = new List<string>();
            foreach (var opaque in opaqueOriginalIndexes)
            {
                if (originalIndexSql.TryGetValue(opaque.Name, out string? sql) && sql.Length > 0)
                {
                    if (!sql.EndsWith(";", StringComparison.Ordinal)) sql += ";";
                    indexStatements.Add(sql);
                }
            }
            foreach (var idx in editableIndexEdits)
            {
                bool unchanged = idx.Original != null &&
                                 string.Equals(idx.Original.Name, idx.Name, StringComparison.OrdinalIgnoreCase) &&
                                 idx.Original.Unique == idx.Unique &&
                                 string.Equals(NormalizeIndexColumns(idx.Original.ColumnsText),
                                     NormalizeIndexColumns(idx.ColumnsText), StringComparison.OrdinalIgnoreCase);
                string? sql = null;
                if (unchanged && originalIndexSql.TryGetValue(idx.Name, out string? originalSql) &&
                    originalSql.Length > 0 && renameMap.Count == 0)
                {
                    sql = originalSql.EndsWith(";", StringComparison.Ordinal) ? originalSql : originalSql + ";";
                }
                else
                {
                    string mappedCols = MapColumnNames(idx.ColumnsText, renameMap);
                    string? formatted = FormatIndexColumns(mappedCols, LiteKind, out string idxErr);
                    if (formatted == null)
                    {
                        if (unchanged && originalIndexSql.TryGetValue(idx.Name, out string? fallback) && fallback.Length > 0)
                        {
                            sql = fallback.EndsWith(";", StringComparison.Ordinal) ? fallback : fallback + ";";
                        }
                        else
                        {
                            result.Error = $"索引“{idx.Name}”：{idxErr}";
                            return result;
                        }
                    }
                    else
                    {
                        sql = "CREATE " + (idx.Unique ? "UNIQUE " : "") + "INDEX " + Q(database) + "." +
                              Q(idx.Name) + " ON " + Q(table) + " (" + formatted + ");";
                    }
                }
                if (!string.IsNullOrEmpty(sql)) indexStatements.Add(sql);
            }
            statements.AddRange(indexStatements);

            // ===== 预览与提示 =====
            var warnings = new List<string>();
            if (hasCheck) warnings.Add("原表含 CHECK 约束，重建表不会保留，请在重建后用 SQL 手动补回");
            if (renamedCols.Count > 0 && triggerStatements.Count > 0)
                warnings.Add("触发器按原 SQL 重建，若涉及被重命名的列请检查触发器定义");
            var preview = new StringBuilder();
            preview.Append("-- SQLite 重建表：").Append(database).Append('.').Append(table)
                .Append(" → ").Append(newTable).Append(" → 重命名回原表\n");
            preview.Append("-- 执行时自动关闭/恢复外键检查，整组语句在事务内完成，失败自动回滚\n");
            foreach (string warning in warnings)
                preview.Append("-- 注意：").Append(warning).Append('\n');
            preview.Append('\n').Append(string.Join("\n\n", statements));

            result.Sql = preview.ToString();
            result.Statements.AddRange(statements);
            result.Mode = DbDdlExecutionMode.SqliteRebuild;
            result.SqliteDatabase = database;
            result.SqliteTable = table;
            result.SqliteAutoIncrement = keywordAutoCols.Count > 0;
            var note = new StringBuilder();
            note.Append("SQLite 将通过重建表完成本次修改（新建表 → 复制数据 → 删除旧表 → 重命名 → 重建索引/触发器）。\n");
            note.Append("建议先在 SQL 页签执行 VACUUM INTO '备份文件.db' 备份数据库；执行期间会短暂关闭外键检查，失败自动回滚。");
            foreach (string warning in warnings) note.Append('\n').Append("注意：").Append(warning).Append('。');
            result.Note = note.ToString();
            return result;
        }

        // ==================== SQLite 辅助 ====================

        private static bool IsSqliteColumnDefinitionChanged(DbColumnInfo orig, DbColumnEdit col)
        {
            if (!string.Equals((orig.ColumnType ?? "").Trim(), col.ColumnType.Trim(), StringComparison.OrdinalIgnoreCase))
                return true;
            if (orig.AllowNull != col.AllowNull) return true;
            if (orig.IsPrimaryKey != col.PrimaryKey) return true;
            if (orig.IsAutoIncrement != col.AutoIncrement) return true;
            string origDef = orig.HasDefault ? (orig.DefaultValue ?? "").Trim() : "";
            string newDef = (col.DefaultValue ?? "").Trim();
            return !string.Equals(origDef, newDef, StringComparison.Ordinal);
        }

        private static bool SqliteWantsAutoIncrementKeyword(DbColumnEdit col)
        {
            if (!col.AutoIncrement) return false;
            // 原表是单列 INTEGER PRIMARY KEY（隐式 rowid 自增）时，保持隐式行为，不主动加上 AUTOINCREMENT
            if (col.Original != null && col.Original.IsAutoIncrement && !col.Original.AutoIncrementExplicit)
                return false;
            return true;
        }

        private static bool SqliteFkSame(DbForeignKeyInfo orig, DbForeignKeyEdit edit, string database)
        {
            string origRefDb = string.Equals(orig.ReferencedDatabase, database, StringComparison.OrdinalIgnoreCase)
                ? ""
                : (orig.ReferencedDatabase ?? "").Trim();
            return string.Equals(NormalizeIndexColumns(orig.ColumnsText),
                       NormalizeIndexColumns(edit.ColumnsText), StringComparison.OrdinalIgnoreCase)
                   && string.Equals(origRefDb, edit.ReferencedDatabase, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(orig.ReferencedTable, edit.ReferencedTable, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(NormalizeIndexColumns(orig.ReferencedColumnsText),
                       NormalizeIndexColumns(edit.ReferencedColumnsText), StringComparison.OrdinalIgnoreCase)
                   && string.Equals(NormalizeReferAction(orig.OnDelete), edit.OnDelete, StringComparison.Ordinal)
                   && string.Equals(NormalizeReferAction(orig.OnUpdate), edit.OnUpdate, StringComparison.Ordinal);
        }

        private static bool IsSqliteConstantDefault(string defSql)
        {
            string s = (defSql ?? "").Trim();
            if (s.Length == 0) return true;
            if (string.Equals(s, "NULL", StringComparison.OrdinalIgnoreCase)) return true;
            if (s.Length >= 2 && s[0] == '\'' && s[^1] == '\'') return true;
            if (NumericDefaultRegex.IsMatch(s)) return true;
            string upper = s.ToUpperInvariant();
            if (upper is "TRUE" or "FALSE") return true;
            return false;
        }

        private static Version ParseSqliteVersion(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                Match m = Regex.Match(text ?? "", @"(\d+)\.(\d+)(?:\.(\d+))?");
                if (m.Success)
                {
                    int major = int.Parse(m.Groups[1].Value);
                    int minor = int.Parse(m.Groups[2].Value);
                    int patch = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
                    return new Version(major, minor, patch);
                }
            }
            // 读取不到版本时按随包驱动的版本（>= 3.35）处理，允许原生重命名/删列
            return new Version(3, 35, 0);
        }

        private static bool AtLeast(Version version, int major, int minor, int patch)
        {
            var target = new Version(major, minor, patch);
            return version.CompareTo(target) >= 0;
        }

        private static string ExtractSqliteTableOptions(string createSql)
        {
            if (string.IsNullOrWhiteSpace(createSql)) return "";
            string s = createSql.Trim().TrimEnd(';').TrimEnd();
            Match m = Regex.Match(s,
                @"\)\s*((?:WITHOUT\s+ROWID|STRICT)(?:\s*,\s*(?:WITHOUT\s+ROWID|STRICT))?)\s*$",
                RegexOptions.IgnoreCase);
            if (!m.Success) return "";
            return Regex.Replace(m.Groups[1].Value, @"\s+", " ").ToUpperInvariant();
        }
    }
}
