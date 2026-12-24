using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace wxd.files.winforms
{
    /// <summary>
    /// 多数据库会话基类：统一 SQL 执行/只读拦截/分页与 DDL 拼装；具体数据库由子类实现
    /// （DbAdoSession 基于 ADO.NET 驱动，DbHBaseSession 走 REST）。
    /// </summary>
    internal abstract class DbSession : IAsyncDisposable
    {
        private bool _disposed;

        protected DbSession(DbProviderDefinition provider, bool readOnly)
        {
            Provider = provider;
            ReadOnly = readOnly;
        }

        public DbProviderDefinition Provider { get; }
        public DbProviderKind Kind => Provider.Kind;
        public string ServerVersion { get; protected set; } = "";
        public string? CurrentDatabase { get; protected set; }
        /// <summary>本会话在服务端的连接 ID；不支持或读取失败时为 0。</summary>
        public long ConnectionId { get; protected set; }
        public bool ReadOnly { get; }
        public abstract bool IsOpen { get; }
        public abstract bool HasManualTransaction { get; }
        protected bool Disposed => _disposed;

        // ===== 能力开关（供界面层决定是否展示 MySQL 专属功能） =====
        public bool SupportsSql => Provider.SupportsSql;
        public bool SupportsTableEditing => Provider.SupportsTableEditing;
        public bool SupportsTableDesign => Provider.SupportsTableDesign;
        public bool SupportsViewSourceEdit => Provider.SupportsViewSourceEdit;
        public bool SupportsUsers => Provider.SupportsUsers;
        public bool SupportsProcessList => Provider.SupportsProcessList;
        public bool SupportsBackup => Provider.SupportsBackup;
        public bool SupportsOpsObjects => Provider.SupportsOpsObjects;
        public bool SupportsImport => Provider.SupportsImport;
        public bool SupportsDump => Provider.SupportsDump;
        public bool SupportsCharsetOptions => Provider.SupportsCharsetOptions;
        public bool SupportsCreateNamespace => Provider.SupportsCreateNamespace;
        public bool SupportsDropNamespace => Provider.SupportsDropNamespace;
        public bool SupportsServerStatus => Provider.SupportsServerStatus;
        public bool SupportsQueryBuilder => Provider.SupportsQueryBuilder;
        public bool SupportsTransactions => Provider.SupportsTransactions;

        // ==================== 打开 / 测试 ====================

        public static async Task<DbSession> OpenAsync(DbConnectionProfile profile, string password,
            CancellationToken ct = default)
        {
            var provider = DbProviderCatalog.Get(profile.ProviderId);
            switch (provider.Kind)
            {
                case DbProviderKind.HBase:
                    return await DbHBaseSession.OpenAsync(profile, provider, password, ct).ConfigureAwait(false);
                default:
                    return await DbAdoSession.OpenAsync(profile, provider, password, ct).ConfigureAwait(false);
            }
        }

        public static async Task<string> TestConnectionAsync(DbConnectionProfile profile, string password,
            CancellationToken ct = default)
        {
            await using var session = await OpenAsync(profile, password, ct).ConfigureAwait(false);
            string version = session.ServerVersion;
            return string.IsNullOrWhiteSpace(version) ? session.Provider.ShortName : version;
        }

        // ==================== 元数据（由各数据库实现） ====================

        public abstract Task ChangeDatabaseAsync(string database, CancellationToken ct = default);
        /// <summary>当前库（MySQL 的 database / PostgreSQL 的 schema）被删除后清掉缓存。</summary>
        public virtual void ForgetCurrentDatabase() => CurrentDatabase = null;
        public abstract Task<List<string>> GetDatabasesAsync(CancellationToken ct = default);
        public abstract Task<DbServerStatus> GetServerStatusAsync(CancellationToken ct = default);
        public abstract Task<List<DbCharsetInfo>> GetCharsetsAsync(CancellationToken ct = default);
        public abstract Task<List<DbCollationInfo>> GetCollationsAsync(CancellationToken ct = default);
        public abstract Task<List<DbDatabaseInfo>> GetDatabaseInfosAsync(CancellationToken ct = default);
        public abstract Task<List<DbTableInfo>> GetTablesAsync(string database, CancellationToken ct = default);
        public abstract Task<List<DbColumnInfo>> GetColumnsAsync(string database, string table,
            CancellationToken ct = default);
        public abstract Task<List<DbIndexInfo>> GetIndexesAsync(string database, string table,
            CancellationToken ct = default);
        public abstract Task<List<DbForeignKeyInfo>> GetForeignKeysAsync(string database, string table,
            CancellationToken ct = default);
        public abstract Task<string> GetTableDdlAsync(string database, string table, bool isView,
            CancellationToken ct = default);
        /// <summary>与表关联的建表 / 索引 / 触发器 SQL（SQLite 重建表时用于保留索引与触发器）；其它数据库返回空表。</summary>
        public virtual Task<List<DbSchemaSqlItem>> GetTableSchemaObjectsAsync(string database, string table,
            CancellationToken ct = default)
            => Task.FromResult(new List<DbSchemaSqlItem>());
        public abstract Task<string> GetDatabaseDdlAsync(string database, CancellationToken ct = default);
        public abstract Task<DbQueryResult> QueryTableAsync(string database, string table,
            IReadOnlyList<string>? columns, string? where, string? orderBy, int page, int pageSize,
            CancellationToken ct = default);
        public abstract Task<long> CountRowsAsync(string database, string table, string? where,
            CancellationToken ct = default);
        public abstract Task<long> StreamRowsAsync(string sql, Action<IReadOnlyList<string>> onColumns,
            Action<object?[]> onRow, CancellationToken ct = default);

        public virtual async Task<DbQueryResult> GetTablePageAsync(string database, string table, int page,
            int pageSize, CancellationToken ct = default)
            => await QueryTableAsync(database, table, null, null, null, page, pageSize, ct).ConfigureAwait(false);

        public virtual async Task<long> CountRowsAsync(string database, string table, CancellationToken ct = default)
            => await CountRowsAsync(database, table, null, ct).ConfigureAwait(false);

        // ==================== SQL 执行 ====================

        /// <summary>执行单条语句：返回结果集或影响行数。失败时抛异常，由基类包装成 DbQueryException。</summary>
        protected abstract Task<DbQueryResult> ExecuteStatementCoreAsync(string statement, int maxRows,
            CancellationToken ct);

        public async Task<DbExecutionResult> ExecuteSqlAsync(string sql, int maxRows = 500,
            CancellationToken ct = default)
        {
            var parts = SqlScriptSplitter.Split(sql);
            if (parts.Count == 0) throw new InvalidOperationException("请输入要执行的 SQL 语句");
            return await ExecuteStatementsAsync(parts, maxRows, ct).ConfigureAwait(false);
        }

        public async Task<DbExecutionResult> ExecuteScriptAsync(string sql, int maxRows = 500,
            CancellationToken ct = default)
        {
            var parts = new List<string>();
            foreach (DbSqlBatch batch in DbSqlScriptReader.ReadBatchesFromText(sql))
            {
                string text = batch.Sql.Trim();
                if (text.Length > 0) parts.Add(text);
            }
            if (parts.Count == 0) throw new InvalidOperationException("请输入要执行的 SQL 语句");
            return await ExecuteStatementsAsync(parts, maxRows, ct).ConfigureAwait(false);
        }

        public async Task<DbExecutionResult> ExecuteRawAsync(string sql, int maxRows = 1,
            CancellationToken ct = default)
        {
            string text = (sql ?? "").Trim();
            if (text.Length == 0) throw new InvalidOperationException("请输入要执行的 SQL 语句");
            return await ExecuteStatementsAsync(new[] { text }, maxRows, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// 执行表结构设计器生成的 DDL：默认按语句拆分执行；SQLite 重建表由 DbAdoSession 覆盖，
        /// 负责关闭/恢复外键检查、事务包裹、自增值保留与外键一致性校验。
        /// </summary>
        public virtual async Task ExecuteTableDdlAsync(DbDdlBuildResult build, CancellationToken ct = default)
        {
            if (!build.Success) throw new InvalidOperationException(build.Error);
            if (build.Statements.Count == 0)
            {
                await ExecuteSqlAsync(build.Sql, 10, ct).ConfigureAwait(false);
                return;
            }
            // 结构化语句（如触发器内部含分号）必须整条执行，不能再按分号拆分
            foreach (string statement in build.Statements)
                await ExecuteRawAsync(statement, 10, ct).ConfigureAwait(false);
        }

        private async Task<DbExecutionResult> ExecuteStatementsAsync(IReadOnlyList<string> parts, int maxRows,
            CancellationToken ct)
        {
            if (!SupportsSql)
                throw new NotSupportedException($"{Provider.DisplayName} 不支持 SQL 语句执行");
            if (ReadOnly)
            {
                foreach (string statement in parts)
                {
                    if (IsWriteStatement(statement))
                        throw new InvalidOperationException(
                            "当前连接为只读连接，已拦截写语句（" + FirstKeyword(statement) + "）");
                }
            }

            var sw = Stopwatch.StartNew();
            var result = new DbExecutionResult();
            for (int i = 0; i < parts.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string statement = parts[i];
                var statementResult = new DbStatementResult
                {
                    Sql = statement,
                    StatementType = FirstKeyword(statement)
                };
                var statementWatch = Stopwatch.StartNew();
                try
                {
                    statementResult.Result = await ExecuteStatementCoreAsync(statement, Math.Max(1, maxRows), ct)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    statementWatch.Stop();
                    statementResult.Elapsed = statementWatch.Elapsed;
                    statementResult.Error = ex.Message;
                    result.Statements.Add(statementResult);
                    throw new DbQueryException($"第 {i + 1} 条语句执行失败：{ex.Message}", ex)
                    {
                        Partial = result,
                        FailedIndex = i
                    };
                }
                statementWatch.Stop();
                statementResult.Elapsed = statementWatch.Elapsed;
                result.Statements.Add(statementResult);
            }
            sw.Stop();
            result.Elapsed = sw.Elapsed;
            return result;
        }

        public abstract Task BeginManualTransactionAsync(CancellationToken ct = default);
        public abstract Task CommitManualTransactionAsync(CancellationToken ct = default);
        public abstract Task RollbackManualTransactionAsync(CancellationToken ct = default);
        public abstract Task<List<long>> ExecuteTransactionAsync(IReadOnlyList<string> statements,
            CancellationToken ct = default);

        // ==================== 只读判定 ====================

        private static readonly HashSet<string> ReadOnlyKeywords = new(StringComparer.Ordinal)
        {
            "SELECT", "SHOW", "DESCRIBE", "DESC", "EXPLAIN", "WITH", "ANALYZE", "CHECK",
            "CHECKSUM", "HELP", "TABLE", "VALUES", "USE", "PRAGMA", "SET", "RESET"
        };

        /// <summary>按首个关键字判断是否写语句；取不到关键字时按写语句处理，避免漏拦。</summary>
        public static bool IsWriteStatement(string sql)
        {
            string word = FirstKeyword(sql);
            return word.Length == 0 || !ReadOnlyKeywords.Contains(word);
        }

        /// <summary>跳过前导空白与注释后取出首个关键字（大写）；取不到返回空串。</summary>
        internal static string FirstKeyword(string sql)
        {
            if (string.IsNullOrEmpty(sql)) return "";
            int i = 0;
            int n = sql.Length;
            while (i < n)
            {
                char c = sql[i];
                if (char.IsWhiteSpace(c) || c == '(')
                {
                    i++;
                    continue;
                }
                if (c == '-' && i + 1 < n && sql[i + 1] == '-')
                {
                    i += 2;
                    while (i < n && sql[i] != '\n' && sql[i] != '\r') i++;
                    continue;
                }
                if (c == '#')
                {
                    i++;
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

        protected static bool ReturnsResultSet(string statement)
        {
            string word = FirstKeyword(statement);
            return word is "SELECT" or "SHOW" or "DESCRIBE" or "DESC" or "EXPLAIN" or "WITH"
                or "ANALYZE" or "CHECK" or "CHECKSUM" or "HELP" or "TABLE" or "VALUES" or "CALL"
                or "PRAGMA";
        }

        // ==================== 标识符 / SQL 拼装 ====================

        public string Quote(string identifier) => DbIdentifierQuoting.Quote(identifier, Provider.QuoteStyle);

        public static string BuildSelectList(IReadOnlyList<string>? columns, Func<string, string> quote)
        {
            if (columns == null || columns.Count == 0) return "*";
            var parts = new List<string>(columns.Count);
            foreach (string column in columns)
            {
                string name = (column ?? "").Trim();
                if (name.Length == 0) continue;
                parts.Add(quote(name));
            }
            return parts.Count == 0 ? "*" : string.Join(", ", parts);
        }

        protected static string BuildWhereClause(string? where, string paramName)
        {
            string text = (where ?? "").Trim();
            if (text.Length == 0) return "";
            ValidateFragment(text, paramName);
            return " WHERE " + text;
        }

        protected static string BuildOrderByClause(string? orderBy, string paramName)
        {
            string text = (orderBy ?? "").Trim();
            if (text.Length == 0) return "";
            ValidateFragment(text, paramName);
            return " ORDER BY " + text;
        }

        protected static void ValidateFragment(string text, string paramName)
        {
            if (text.IndexOf(';') >= 0 || text.Contains("--") || text.Contains("#") ||
                text.Contains("/*") || text.Contains("*/"))
                throw new ArgumentException("条件里不能包含分号或注释符号", paramName);
        }

        /// <summary>拼装当前 WHERE/ORDER BY 用的 SQL（供状态栏展示与导出复用）。</summary>
        public virtual string BuildTableSql(string database, string table, IReadOnlyList<string>? columns,
            string? where, string? orderBy)
        {
            return "SELECT " + BuildSelectList(columns, Quote) +
                   " FROM " + Quote(database) + "." + Quote(table) +
                   BuildWhereClause(where, nameof(where)) +
                   BuildOrderByClause(orderBy, nameof(orderBy));
        }

        /// <summary>表数据分页 SQL：SQL Server 用 OFFSET/FETCH，其余用 LIMIT/OFFSET。</summary>
        public virtual string BuildTablePageSql(string database, string table, IReadOnlyList<string>? columns,
            string? where, string? orderBy, int page, int pageSize)
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 5000);
            long offset = (long)(page - 1) * pageSize;
            string baseSql = BuildTableSql(database, table, columns, where, orderBy);
            if (Kind == DbProviderKind.SqlServer)
            {
                string order = string.IsNullOrWhiteSpace(orderBy) ? " ORDER BY (SELECT NULL)" : BuildOrderByClause(orderBy, nameof(orderBy));
                return baseSql + order +
                       " OFFSET " + offset.ToString(CultureInfo.InvariantCulture) +
                       " ROWS FETCH NEXT " + pageSize.ToString(CultureInfo.InvariantCulture) + " ROWS ONLY";
            }
            return baseSql +
                   " LIMIT " + pageSize.ToString(CultureInfo.InvariantCulture) +
                   " OFFSET " + offset.ToString(CultureInfo.InvariantCulture);
        }

        public virtual string BuildCreateDatabaseSql(string name, string charset, string collation)
        {
            string q = Quote(name);
            return Kind switch
            {
                DbProviderKind.MySql => "CREATE DATABASE " + q + " CHARACTER SET " + charset + " COLLATE " + collation + ";",
                DbProviderKind.PostgreSql or DbProviderKind.SqlServer => "CREATE SCHEMA " + q + ";",
                _ => throw new NotSupportedException($"{Provider.DisplayName} 不支持新建数据库/模式")
            };
        }

        public virtual string BuildAlterDatabaseSql(string name, string charset, string collation)
        {
            if (Kind != DbProviderKind.MySql)
                throw new NotSupportedException($"{Provider.DisplayName} 不支持修改库字符集/排序规则");
            return "ALTER DATABASE " + Quote(name) + " CHARACTER SET " + charset + " COLLATE " + collation + ";";
        }

        public virtual string BuildDropDatabaseSql(string name)
        {
            return Kind switch
            {
                DbProviderKind.MySql => "DROP DATABASE " + Quote(name) + ";",
                DbProviderKind.PostgreSql => "DROP SCHEMA " + Quote(name) + " CASCADE;",
                DbProviderKind.SqlServer => "DROP SCHEMA " + Quote(name) + ";",
                _ => throw new NotSupportedException($"{Provider.DisplayName} 不支持删除数据库/模式")
            };
        }

        public virtual string BuildRenameTableSql(string database, string table, string newName)
        {
            string qualified = Quote(database) + "." + Quote(table);
            if (Kind == DbProviderKind.MySql)
                return "RENAME TABLE " + qualified + " TO " + Quote(database) + "." + Quote(newName) + ";";
            if (Kind == DbProviderKind.SqlServer)
            {
                string full = (database + "." + table).Replace("'", "''");
                return "EXEC sp_rename N'" + full + "', N'" + newName.Replace("'", "''") + "';";
            }
            if (Kind is DbProviderKind.PostgreSql or DbProviderKind.Sqlite)
                return "ALTER TABLE " + qualified + " RENAME TO " + Quote(newName) + ";";
            throw new NotSupportedException($"{Provider.DisplayName} 不支持重命名表");
        }

        public virtual string BuildTruncateTableSql(string database, string table)
        {
            string qualified = Quote(database) + "." + Quote(table);
            if (Kind == DbProviderKind.Sqlite) return "DELETE FROM " + qualified + ";";
            if (Kind is DbProviderKind.MySql or DbProviderKind.PostgreSql or DbProviderKind.SqlServer)
                return "TRUNCATE TABLE " + qualified + ";";
            throw new NotSupportedException($"{Provider.DisplayName} 不支持清空表");
        }

        public virtual string BuildDropTableSql(string database, string table, bool isView)
        {
            string qualified = Quote(database) + "." + Quote(table);
            if (Kind is DbProviderKind.MySql or DbProviderKind.PostgreSql or DbProviderKind.Sqlite
                or DbProviderKind.SqlServer)
                return (isView ? "DROP VIEW " : "DROP TABLE ") + qualified + ";";
            throw new NotSupportedException($"{Provider.DisplayName} 不支持删除表/视图");
        }

        public virtual List<string> BuildCopyTableStatements(string database, string table, string newName)
        {
            string oldQualified = Quote(database) + "." + Quote(table);
            string newQualified = Quote(database) + "." + Quote(newName);
            return Kind switch
            {
                DbProviderKind.MySql => new List<string>
                {
                    "CREATE TABLE " + newQualified + " LIKE " + oldQualified,
                    "INSERT INTO " + newQualified + " SELECT * FROM " + oldQualified
                },
                DbProviderKind.PostgreSql or DbProviderKind.Sqlite => new List<string>
                {
                    "CREATE TABLE " + newQualified + " AS SELECT * FROM " + oldQualified
                },
                DbProviderKind.SqlServer => new List<string>
                {
                    "SELECT * INTO " + newQualified + " FROM " + oldQualified
                },
                _ => throw new NotSupportedException($"{Provider.DisplayName} 不支持复制表")
            };
        }

        // ==================== 通用表 DDL 构建（PG / SQL Server） ====================

        protected async Task<string> BuildGenericTableDdlAsync(string database, string table, bool isView,
            CancellationToken ct)
        {
            if (isView)
            {
                string? viewDefinition = await TryGetViewDefinitionAsync(database, table, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(viewDefinition))
                    return "CREATE VIEW " + Quote(database) + "." + Quote(table) + " AS\n" + viewDefinition!.Trim() + ";";
                return "-- 视图 " + database + "." + table + "（当前数据库未返回视图定义）";
            }
            var columns = await GetColumnsAsync(database, table, ct).ConfigureAwait(false);
            var indexes = await GetIndexesAsync(database, table, ct).ConfigureAwait(false);
            var fks = await GetForeignKeysAsync(database, table, ct).ConfigureAwait(false);
            var sb = new System.Text.StringBuilder();
            sb.Append("CREATE TABLE ").Append(Quote(database)).Append('.').Append(Quote(table)).Append(" (\n");
            var pkCols = columns.Where(c => c.IsPrimaryKey).Select(c => c.Name).ToList();
            var lines = new List<string>();
            foreach (var col in columns)
            {
                var line = new System.Text.StringBuilder();
                line.Append("  ").Append(Quote(col.Name)).Append(' ').Append(string.IsNullOrWhiteSpace(col.ColumnType) ? "TEXT" : col.ColumnType);
                if (!col.AllowNull) line.Append(" NOT NULL");
                if (col.HasDefault && !string.IsNullOrWhiteSpace(col.DefaultValue))
                    line.Append(" DEFAULT ").Append(col.DefaultValue);
                lines.Add(line.ToString());
            }
            if (pkCols.Count > 0)
                lines.Add("  PRIMARY KEY (" + string.Join(", ", pkCols.Select(Quote)) + ")");
            foreach (var fk in fks)
            {
                if (fk.Columns.Count == 0 || string.IsNullOrEmpty(fk.ReferencedTable)) continue;
                var fkLine = new System.Text.StringBuilder();
                fkLine.Append("  CONSTRAINT ").Append(Quote(fk.Name)).Append(" FOREIGN KEY (")
                    .Append(string.Join(", ", fk.Columns.Select(Quote))).Append(") REFERENCES ")
                    .Append(Quote(string.IsNullOrEmpty(fk.ReferencedDatabase) ? database : fk.ReferencedDatabase))
                    .Append('.').Append(Quote(fk.ReferencedTable));
                if (fk.ReferencedColumns.Count > 0)
                    fkLine.Append(" (").Append(string.Join(", ", fk.ReferencedColumns.Select(Quote))).Append(')');
                if (!string.IsNullOrWhiteSpace(fk.OnDelete)) fkLine.Append(" ON DELETE ").Append(fk.OnDelete);
                if (!string.IsNullOrWhiteSpace(fk.OnUpdate)) fkLine.Append(" ON UPDATE ").Append(fk.OnUpdate);
                lines.Add(fkLine.ToString());
            }
            sb.Append(string.Join(",\n", lines)).Append("\n);\n");
            foreach (var idx in indexes)
            {
                if (idx.Primary || idx.Columns.Count == 0) continue;
                sb.Append("CREATE ").Append(idx.Unique ? "UNIQUE " : "").Append("INDEX ")
                    .Append(Quote(idx.Name)).Append(" ON ").Append(Quote(database)).Append('.').Append(Quote(table))
                    .Append(" (").Append(string.Join(", ", idx.Columns.Select(Quote))).Append(");\n");
            }
            return sb.ToString().TrimEnd();
        }

        protected virtual Task<string?> TryGetViewDefinitionAsync(string database, string table, CancellationToken ct)
            => Task.FromResult<string?>(null);

        // ==================== 释放 ====================

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                await DisposeCoreAsync().ConfigureAwait(false);
            }
            catch
            {
                // 释放失败不影响调用方
            }
        }

        protected abstract ValueTask DisposeCoreAsync();
    }
}
