using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;

namespace wxd.files.winforms
{
    /// <summary>
    /// MySQL 会话：通过反射在独立可回收 ALC 中加载 MySqlConnector，所有操作只经 System.Data.Common 基类，
    /// 共享层/UI 不引用任何 MySqlConnector 强类型。当前阶段仅实现 MySQL 基础能力。
    /// </summary>
    internal sealed class DbMysqlSession : IAsyncDisposable
    {
        private AssemblyLoadContext? _loadContext;
        private DbConnection? _connection;
        private bool _disposed;

        public string ServerVersion { get; }
        public string? CurrentDatabase { get; private set; }
        /// <summary>本会话在服务端的连接 ID（SELECT CONNECTION_ID()）；读取失败时保持 0。</summary>
        public long ConnectionId { get; }
        /// <summary>只读连接：执行写语句会被会话层拦截。</summary>
        public bool ReadOnly { get; }
        public bool IsOpen => !_disposed && _connection != null && _connection.State == ConnectionState.Open;
        private DbConnection Connection => _connection ?? throw new ObjectDisposedException(nameof(DbMysqlSession));

        private DbTransaction? _manualTx;

        /// <summary>是否有未提交的手动事务；手动事务挂在连接上，同一连接的所有页签共用。</summary>
        public bool HasManualTransaction => _manualTx != null;

        private DbMysqlSession(AssemblyLoadContext loadContext, DbConnection connection, string serverVersion,
            string? currentDatabase, bool readOnly, long connectionId)
        {
            _loadContext = loadContext;
            _connection = connection;
            ServerVersion = serverVersion;
            CurrentDatabase = currentDatabase;
            ReadOnly = readOnly;
            ConnectionId = connectionId;
        }

        public static async Task<DbMysqlSession> OpenAsync(DbConnectionProfile profile, string password,
            CancellationToken ct = default)
        {
            var manager = new DbDriverManager(DbDriverCatalog.Mysql);
            var status = manager.GetStatus();
            if (!status.Installed)
                throw new InvalidOperationException("MySQL 驱动尚未安装。请先在数据库窗口点击“驱动管理”，下载或导入 nupkg 后重试。");

            string dir = manager.InstallDirectory;
            string entryPath = Path.Combine(dir, "MySqlConnector.dll");
            if (!File.Exists(entryPath))
                throw new InvalidOperationException("MySQL 驱动文件缺失，请重新安装驱动。");

            var alc = new DbDriverLoadContext(dir);
            try
            {
                Assembly assembly = alc.LoadFromAssemblyPath(entryPath);
                Type? type = assembly.GetType(DbDriverCatalog.Mysql.EntryTypeName, throwOnError: false);
                if (type == null || !typeof(DbConnection).IsAssignableFrom(type))
                    throw new InvalidOperationException("MySQL 驱动入口类型不正确：" + DbDriverCatalog.Mysql.EntryTypeName);

                string connectionString = BuildConnectionString(profile, password);
                object? instance = Activator.CreateInstance(type, new object?[] { connectionString });
                var conn = instance as DbConnection
                    ?? throw new InvalidOperationException("无法创建 MySqlConnection 实例");

                try
                {
                    await conn.OpenAsync(ct).ConfigureAwait(false);
                    string version = "";
                    try { version = conn.ServerVersion ?? ""; } catch { }
                    long connectionId = 0;
                    try
                    {
                        using DbCommand idCmd = conn.CreateCommand();
                        idCmd.CommandText = "SELECT CONNECTION_ID()";
                        object? idValue = await idCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                        if (idValue != null && idValue is not DBNull)
                            connectionId = Convert.ToInt64(idValue, CultureInfo.InvariantCulture);
                    }
                    catch
                    {
                        // 取不到连接 ID 不影响使用，进程列表里只是不能标记当前会话
                    }
                    string db = (profile.Database ?? "").Trim();
                    return new DbMysqlSession(alc, conn, version, db.Length == 0 ? null : db, profile.ReadOnly, connectionId);
                }
                catch
                {
                    try { conn.Dispose(); } catch { }
                    throw;
                }
            }
            catch (OperationCanceledException)
            {
                try { alc.Unload(); } catch { }
                throw;
            }
            catch (Exception ex)
            {
                try { alc.Unload(); } catch { }
                throw new InvalidOperationException(ex.Message, ex);
            }
        }

        public static async Task<string> TestConnectionAsync(DbConnectionProfile profile, string password,
            CancellationToken ct = default)
        {
            await using var session = await OpenAsync(profile, password, ct).ConfigureAwait(false);
            string version = session.ServerVersion;
            if (string.IsNullOrWhiteSpace(version))
            {
                using var cmd = session.CreateCommand("SELECT VERSION()");
                object? v = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                version = DbValueFormatter.IsNull(v) ? "" : Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
            }
            return version.Length == 0 ? "MySQL" : version;
        }

        private static string BuildConnectionString(DbConnectionProfile profile, string password)
        {
            string host = (profile.Host ?? "").Trim();
            if (host.Length == 0) host = "localhost";
            var b = new DbConnectionStringBuilder
            {
                ["Server"] = host,
                ["Port"] = (profile.Port > 0 && profile.Port <= 65535 ? profile.Port : 3306)
                    .ToString(CultureInfo.InvariantCulture),
                ["User ID"] = profile.Username ?? "",
                ["Password"] = password ?? "",
                ["SslMode"] = string.IsNullOrWhiteSpace(profile.SslMode) ? "Preferred" : profile.SslMode.Trim(),
                ["Connection Timeout"] = Math.Max(1, profile.ConnectTimeoutSeconds).ToString(CultureInfo.InvariantCulture),
                ["Default Command Timeout"] = "0",
                ["Allow User Variables"] = "true",
                ["Allow Load Local Infile"] = "false",
                ["Pooling"] = "false"
            };
            string database = (profile.Database ?? "").Trim();
            if (database.Length > 0) b["Database"] = database;
            AppendUrlParameters(b, profile.UrlParameters);
            return b.ConnectionString;
        }

        /// <summary>这些键决定取消语义与本地文件读取安全策略，不允许被 URL 参数覆盖。</summary>
        private static readonly string[] BlockedUrlParameterKeys =
        {
            "Allow Load Local Infile", "Default Command Timeout", "Pooling"
        };

        private static void AppendUrlParameters(DbConnectionStringBuilder builder, string? urlParameters)
        {
            string extra = (urlParameters ?? "").Trim();
            if (extra.Length == 0) return;
            foreach (string raw in extra.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = raw.IndexOf('=');
                if (eq <= 0) continue;
                string key = raw[..eq].Trim();
                string value = raw[(eq + 1)..].Trim();
                if (key.Length == 0) continue;
                if (Array.Exists(BlockedUrlParameterKeys,
                        k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)))
                    continue;
                builder[key] = value;
            }
        }

        private DbCommand CreateCommand(string sql)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DbMysqlSession));
            DbCommand cmd = Connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.CommandTimeout = 0;
            if (_manualTx != null) cmd.Transaction = _manualTx;
            return cmd;
        }

        private static DbParameter AddParameter(DbCommand cmd, string name, object value)
        {
            DbParameter p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = value ?? DBNull.Value;
            cmd.Parameters.Add(p);
            return p;
        }

        public async Task ChangeDatabaseAsync(string database, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(database)) throw new ArgumentException("数据库名不能为空", nameof(database));
            using var cmd = CreateCommand("USE " + DbValueFormatter.QuoteIdentifier(database.Trim()));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            CurrentDatabase = database.Trim();
        }

        public async Task<List<string>> GetDatabasesAsync(CancellationToken ct = default)
        {
            var list = new List<string>();
            using var cmd = CreateCommand("SHOW DATABASES");
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (!reader.IsDBNull(0))
                    list.Add(reader.GetString(0));
            }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        /// <summary>服务端连接数、线程与连接上限；无权限或变量缺失时对应项为 0。</summary>
        public async Task<DbServerStatus> GetServerStatusAsync(CancellationToken ct = default)
        {
            var status = new DbServerStatus();
            var values = await ReadVariablesAsync(
                "SHOW GLOBAL STATUS WHERE Variable_name IN " +
                "('Threads_connected','Threads_running','Max_used_connections','Uptime','Aborted_connects')", ct)
                .ConfigureAwait(false);
            status.ThreadsConnected = ReadLong(values, "Threads_connected");
            status.ThreadsRunning = ReadLong(values, "Threads_running");
            status.MaxUsedConnections = ReadLong(values, "Max_used_connections");
            status.UptimeSeconds = ReadLong(values, "Uptime");
            status.AbortedConnects = ReadLong(values, "Aborted_connects");

            var variables = await ReadVariablesAsync(
                "SHOW GLOBAL VARIABLES WHERE Variable_name IN ('max_connections','max_user_connections')", ct)
                .ConfigureAwait(false);
            status.MaxConnections = ReadLong(variables, "max_connections");
            status.MaxUserConnections = ReadLong(variables, "max_user_connections");
            return status;
        }

        /// <summary>当前库被删除后清掉缓存（服务端已无当前库）。</summary>
        public void ForgetCurrentDatabase() => CurrentDatabase = null;

        public async Task<List<DbCharsetInfo>> GetCharsetsAsync(CancellationToken ct = default)
        {
            var list = new List<DbCharsetInfo>();
            const string sql =
                "SELECT CHARACTER_SET_NAME, DEFAULT_COLLATE_NAME FROM information_schema.CHARACTER_SETS " +
                "ORDER BY CHARACTER_SET_NAME";
            using var cmd = CreateCommand(sql);
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (reader.IsDBNull(0)) continue;
                list.Add(new DbCharsetInfo
                {
                    Name = reader.GetString(0),
                    DefaultCollation = reader.IsDBNull(1) ? "" : reader.GetString(1)
                });
            }
            return list;
        }

        public async Task<List<DbCollationInfo>> GetCollationsAsync(CancellationToken ct = default)
        {
            var list = new List<DbCollationInfo>();
            const string sql =
                "SELECT CHARACTER_SET_NAME, COLLATION_NAME FROM information_schema.COLLATIONS " +
                "ORDER BY CHARACTER_SET_NAME, COLLATION_NAME";
            using var cmd = CreateCommand(sql);
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (reader.IsDBNull(0) || reader.IsDBNull(1)) continue;
                list.Add(new DbCollationInfo
                {
                    Charset = reader.GetString(0),
                    Name = reader.GetString(1)
                });
            }
            return list;
        }

        /// <summary>各数据库预估大小（数据+索引）与基础信息，按大小降序。</summary>
        public async Task<List<DbDatabaseInfo>> GetDatabaseInfosAsync(CancellationToken ct = default)
        {
            var list = new List<DbDatabaseInfo>();
            const string sql =
                "SELECT s.SCHEMA_NAME, IFNULL(s.DEFAULT_CHARACTER_SET_NAME, ''), IFNULL(s.DEFAULT_COLLATION_NAME, ''), " +
                "IFNULL(t.table_count, 0), IFNULL(t.view_count, 0), " +
                "IFNULL(t.data_bytes, 0), IFNULL(t.index_bytes, 0), IFNULL(t.free_bytes, 0) " +
                "FROM information_schema.SCHEMATA s LEFT JOIN (" +
                "SELECT TABLE_SCHEMA, " +
                "SUM(CASE WHEN TABLE_TYPE IN ('VIEW', 'SYSTEM VIEW') THEN 0 ELSE 1 END) AS table_count, " +
                "SUM(CASE WHEN TABLE_TYPE IN ('VIEW', 'SYSTEM VIEW') THEN 1 ELSE 0 END) AS view_count, " +
                "SUM(IFNULL(DATA_LENGTH, 0)) AS data_bytes, SUM(IFNULL(INDEX_LENGTH, 0)) AS index_bytes, " +
                "SUM(IFNULL(DATA_FREE, 0)) AS free_bytes " +
                "FROM information_schema.TABLES GROUP BY TABLE_SCHEMA) t ON t.TABLE_SCHEMA = s.SCHEMA_NAME " +
                "ORDER BY (IFNULL(t.data_bytes, 0) + IFNULL(t.index_bytes, 0)) DESC, s.SCHEMA_NAME";
            using var cmd = CreateCommand(sql);
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var info = new DbDatabaseInfo
                {
                    Name = reader.IsDBNull(0) ? "" : reader.GetString(0),
                    Charset = reader.IsDBNull(1) ? "" : reader.GetString(1),
                    Collation = reader.IsDBNull(2) ? "" : reader.GetString(2),
                    TableCount = reader.IsDBNull(3) ? 0 : Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture),
                    ViewCount = reader.IsDBNull(4) ? 0 : Convert.ToInt64(reader.GetValue(4), CultureInfo.InvariantCulture),
                    DataBytes = reader.IsDBNull(5) ? 0 : Convert.ToInt64(reader.GetValue(5), CultureInfo.InvariantCulture),
                    IndexBytes = reader.IsDBNull(6) ? 0 : Convert.ToInt64(reader.GetValue(6), CultureInfo.InvariantCulture),
                    FreeBytes = reader.IsDBNull(7) ? 0 : Convert.ToInt64(reader.GetValue(7), CultureInfo.InvariantCulture)
                };
                if (info.Name.Length > 0) list.Add(info);
            }
            return list;
        }

        private async Task<Dictionary<string, string>> ReadVariablesAsync(string sql, CancellationToken ct)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using var cmd = CreateCommand(sql);
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (reader.IsDBNull(0)) continue;
                string name = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "";
                if (name.Length == 0) continue;
                map[name] = reader.IsDBNull(1)
                    ? ""
                    : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? "";
            }
            return map;
        }

        private static long ReadLong(Dictionary<string, string> values, string name)
            => values.TryGetValue(name, out string? text) &&
               long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)
                ? value
                : 0;

        public async Task<List<DbTableInfo>> GetTablesAsync(string database, CancellationToken ct = default)
        {
            var list = new List<DbTableInfo>();
            const string sql =
                "SELECT t.TABLE_NAME, t.TABLE_TYPE, IFNULL(t.ENGINE, ''), IFNULL(t.TABLE_ROWS, 0), IFNULL(t.TABLE_COMMENT, ''), " +
                "IFNULL(c.CHARACTER_SET_NAME, ''), IFNULL(t.TABLE_COLLATION, ''), " +
                "IFNULL(t.DATA_LENGTH, 0), IFNULL(t.INDEX_LENGTH, 0), IFNULL(t.DATA_FREE, 0), " +
                "t.CREATE_TIME, t.UPDATE_TIME " +
                "FROM information_schema.TABLES t " +
                "LEFT JOIN information_schema.COLLATIONS c ON c.COLLATION_NAME = t.TABLE_COLLATION " +
                "WHERE t.TABLE_SCHEMA = @db ORDER BY t.TABLE_NAME";
            using var cmd = CreateCommand(sql);
            AddParameter(cmd, "@db", database);
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var info = new DbTableInfo
                {
                    Name = reader.IsDBNull(0) ? "" : reader.GetString(0),
                    TableType = reader.IsDBNull(1) ? "BASE TABLE" : reader.GetString(1),
                    Engine = reader.IsDBNull(2) ? "" : reader.GetString(2),
                    RowsEstimate = reader.IsDBNull(3) ? 0 : Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture),
                    Comment = reader.IsDBNull(4) ? "" : reader.GetString(4),
                    Charset = reader.IsDBNull(5) ? "" : reader.GetString(5),
                    Collation = reader.IsDBNull(6) ? "" : reader.GetString(6),
                    DataBytes = reader.IsDBNull(7) ? 0 : Convert.ToInt64(reader.GetValue(7), CultureInfo.InvariantCulture),
                    IndexBytes = reader.IsDBNull(8) ? 0 : Convert.ToInt64(reader.GetValue(8), CultureInfo.InvariantCulture),
                    FreeBytes = reader.IsDBNull(9) ? 0 : Convert.ToInt64(reader.GetValue(9), CultureInfo.InvariantCulture),
                    CreateTime = ReadDateTime(reader, 10),
                    UpdateTime = ReadDateTime(reader, 11)
                };
                if (info.Name.Length > 0) list.Add(info);
            }
            return list;
        }

        private static DateTime? ReadDateTime(DbDataReader reader, int ordinal)
        {
            if (reader.IsDBNull(ordinal)) return null;
            object value = reader.GetValue(ordinal);
            if (value is DateTime time) return time;
            string text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed)
                ? parsed
                : null;
        }

        public async Task<List<DbColumnInfo>> GetColumnsAsync(string database, string table,
            CancellationToken ct = default)
        {
            var list = new List<DbColumnInfo>();
            const string sql =
                "SELECT COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE, IFNULL(COLUMN_KEY, ''), " +
                "COLUMN_DEFAULT, IFNULL(EXTRA, ''), IFNULL(COLUMN_COMMENT, '') " +
                "FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = @db AND TABLE_NAME = @table " +
                "ORDER BY ORDINAL_POSITION";
            using var cmd = CreateCommand(sql);
            AddParameter(cmd, "@db", database);
            AddParameter(cmd, "@table", table);
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var info = new DbColumnInfo
                {
                    Name = reader.IsDBNull(0) ? "" : reader.GetString(0),
                    ColumnType = reader.IsDBNull(1) ? "" : reader.GetString(1),
                    AllowNull = !reader.IsDBNull(2) &&
                                string.Equals(reader.GetString(2), "YES", StringComparison.OrdinalIgnoreCase),
                    Key = reader.IsDBNull(3) ? "" : reader.GetString(3),
                    HasDefault = !reader.IsDBNull(4),
                    DefaultValue = reader.IsDBNull(4) ? "" : Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture) ?? "",
                    Extra = reader.IsDBNull(5) ? "" : reader.GetString(5),
                    Comment = reader.IsDBNull(6) ? "" : reader.GetString(6)
                };
                if (info.Name.Length > 0) list.Add(info);
            }
            return list;
        }

        public async Task<List<DbIndexInfo>> GetIndexesAsync(string database, string table,
            CancellationToken ct = default)
        {
            var map = new Dictionary<string, DbIndexInfo>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            const string sql =
                "SELECT INDEX_NAME, NON_UNIQUE, COLUMN_NAME, IFNULL(INDEX_TYPE, '') " +
                "FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = @db AND TABLE_NAME = @table " +
                "AND COLUMN_NAME IS NOT NULL ORDER BY INDEX_NAME, SEQ_IN_INDEX";
            using var cmd = CreateCommand(sql);
            AddParameter(cmd, "@db", database);
            AddParameter(cmd, "@table", table);
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                string name = reader.IsDBNull(0) ? "" : reader.GetString(0);
                if (name.Length == 0) continue;
                if (!map.TryGetValue(name, out var info))
                {
                    info = new DbIndexInfo
                    {
                        Name = name,
                        Primary = string.Equals(name, "PRIMARY", StringComparison.OrdinalIgnoreCase),
                        Unique = !reader.IsDBNull(1) &&
                                 Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture) == 0,
                        IndexType = reader.IsDBNull(3) ? "" : reader.GetString(3)
                    };
                    map[name] = info;
                    order.Add(name);
                }
                if (!reader.IsDBNull(2)) info.Columns.Add(reader.GetString(2));
            }
            return order.Select(n => map[n])
                .OrderBy(i => i.Primary ? 0 : 1)
                .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>表的外键（含引用列与级联动作）；同一外键的多列按 ORDINAL_POSITION 合并。</summary>
        public async Task<List<DbForeignKeyInfo>> GetForeignKeysAsync(string database, string table,
            CancellationToken ct = default)
        {
            var map = new Dictionary<string, DbForeignKeyInfo>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            const string sql =
                "SELECT k.CONSTRAINT_NAME, k.COLUMN_NAME, IFNULL(k.REFERENCED_TABLE_SCHEMA, ''), " +
                "k.REFERENCED_TABLE_NAME, IFNULL(k.REFERENCED_COLUMN_NAME, ''), " +
                "IFNULL(r.DELETE_RULE, ''), IFNULL(r.UPDATE_RULE, '') " +
                "FROM information_schema.KEY_COLUMN_USAGE k " +
                "LEFT JOIN information_schema.REFERENTIAL_CONSTRAINTS r " +
                "ON r.CONSTRAINT_SCHEMA = k.TABLE_SCHEMA AND r.CONSTRAINT_NAME = k.CONSTRAINT_NAME " +
                "WHERE k.TABLE_SCHEMA = @db AND k.TABLE_NAME = @table AND k.REFERENCED_TABLE_NAME IS NOT NULL " +
                "ORDER BY k.CONSTRAINT_NAME, k.ORDINAL_POSITION";
            using var cmd = CreateCommand(sql);
            AddParameter(cmd, "@db", database);
            AddParameter(cmd, "@table", table);
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                string name = reader.IsDBNull(0) ? "" : reader.GetString(0);
                if (name.Length == 0) continue;
                if (!map.TryGetValue(name, out var info))
                {
                    info = new DbForeignKeyInfo
                    {
                        Name = name,
                        ReferencedDatabase = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        ReferencedTable = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        OnDelete = reader.IsDBNull(5) ? "" : reader.GetString(5),
                        OnUpdate = reader.IsDBNull(6) ? "" : reader.GetString(6)
                    };
                    map[name] = info;
                    order.Add(name);
                }
                if (!reader.IsDBNull(1)) info.Columns.Add(reader.GetString(1));
                if (!reader.IsDBNull(4)) info.ReferencedColumns.Add(reader.GetString(4));
            }
            return order.Select(n => map[n]).ToList();
        }

        public async Task<string> GetTableDdlAsync(string database, string table, bool isView,
            CancellationToken ct = default)
        {
            string sql = (isView ? "SHOW CREATE VIEW " : "SHOW CREATE TABLE ") +
                         DbValueFormatter.QuoteIdentifier(database) + "." + DbValueFormatter.QuoteIdentifier(table);
            return await ShowCreateAsync(sql, ct).ConfigureAwait(false);
        }

        public async Task<string> GetDatabaseDdlAsync(string database, CancellationToken ct = default)
        {
            string sql = "SHOW CREATE DATABASE " + DbValueFormatter.QuoteIdentifier(database);
            return await ShowCreateAsync(sql, ct).ConfigureAwait(false);
        }

        private async Task<string> ShowCreateAsync(string sql, CancellationToken ct)
        {
            using var cmd = CreateCommand(sql);
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return "";
            int col = -1;
            for (int i = 0; i < reader.FieldCount; i++)
            {
                string name = reader.GetName(i) ?? "";
                if (name.StartsWith("Create ", StringComparison.OrdinalIgnoreCase))
                {
                    col = i;
                    break;
                }
            }
            if (col < 0) col = Math.Max(0, reader.FieldCount - 1);
            if (reader.IsDBNull(col)) return "";
            return Convert.ToString(reader.GetValue(col), CultureInfo.InvariantCulture) ?? "";
        }

        public async Task<DbQueryResult> GetTablePageAsync(string database, string table, int page, int pageSize,
            CancellationToken ct = default)
        {
            return await QueryTableAsync(database, table, null, null, null, page, pageSize, ct).ConfigureAwait(false);
        }

        /// <summary>表数据分页查询：可指定列白名单、WHERE、ORDER BY（均为用户输入的 SQL 片段）。</summary>
        public async Task<DbQueryResult> QueryTableAsync(string database, string table,
            IReadOnlyList<string>? columns, string? where, string? orderBy, int page, int pageSize,
            CancellationToken ct = default)
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 5000);
            long offset = (long)(page - 1) * pageSize;
            string sql = "SELECT " + BuildSelectList(columns) +
                         " FROM " + DbValueFormatter.QuoteIdentifier(database) + "." +
                         DbValueFormatter.QuoteIdentifier(table) +
                         BuildWhereClause(where, nameof(where)) +
                         BuildOrderByClause(orderBy, nameof(orderBy)) +
                         " LIMIT " + pageSize.ToString(CultureInfo.InvariantCulture) +
                         " OFFSET " + offset.ToString(CultureInfo.InvariantCulture);
            using var cmd = CreateCommand(sql);
            return await ReadResultAsync(cmd, pageSize, ct).ConfigureAwait(false);
        }

        /// <summary>拼装当前 WHERE/ORDER BY 用的 SQL（供状态栏展示与导出复用）。</summary>
        public static string BuildTableSql(string database, string table, IReadOnlyList<string>? columns,
            string? where, string? orderBy)
        {
            return "SELECT " + BuildSelectList(columns) +
                   " FROM " + DbValueFormatter.QuoteIdentifier(database) + "." +
                   DbValueFormatter.QuoteIdentifier(table) +
                   BuildWhereClause(where, nameof(where)) +
                   BuildOrderByClause(orderBy, nameof(orderBy));
        }

        private static string BuildSelectList(IReadOnlyList<string>? columns)
        {
            if (columns == null || columns.Count == 0) return "*";
            var parts = new List<string>(columns.Count);
            foreach (string column in columns)
            {
                string name = (column ?? "").Trim();
                if (name.Length == 0) continue;
                parts.Add(DbValueFormatter.QuoteIdentifier(name));
            }
            return parts.Count == 0 ? "*" : string.Join(", ", parts);
        }

        private static string BuildWhereClause(string? where, string paramName)
        {
            string text = (where ?? "").Trim();
            if (text.Length == 0) return "";
            ValidateFragment(text, paramName);
            return " WHERE " + text;
        }

        private static string BuildOrderByClause(string? orderBy, string paramName)
        {
            string text = (orderBy ?? "").Trim();
            if (text.Length == 0) return "";
            ValidateFragment(text, paramName);
            return " ORDER BY " + text;
        }

        /// <summary>WHERE/ORDER BY 是直接拼进语句的用户片段：禁分号与注释，免得吞掉后面的 LIMIT。</summary>
        private static void ValidateFragment(string text, string paramName)
        {
            if (text.IndexOf(';') >= 0 || text.Contains("--") || text.Contains("#") ||
                text.Contains("/*") || text.Contains("*/"))
                throw new ArgumentException("条件里不能包含分号或注释符号", paramName);
        }

        public async Task<long> CountRowsAsync(string database, string table, CancellationToken ct = default)
        {
            return await CountRowsAsync(database, table, null, ct).ConfigureAwait(false);
        }

        public async Task<long> CountRowsAsync(string database, string table, string? where,
            CancellationToken ct = default)
        {
            string sql = "SELECT COUNT(*) FROM " + DbValueFormatter.QuoteIdentifier(database) + "." +
                         DbValueFormatter.QuoteIdentifier(table) + BuildWhereClause(where, nameof(where));
            using var cmd = CreateCommand(sql);
            object? value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (DbValueFormatter.IsNull(value)) return 0;
            return Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        /// <summary>流式读取查询结果：先回调列名，再逐行回调，导出时不把整表载入内存。</summary>
        public async Task<long> StreamRowsAsync(string sql, Action<IReadOnlyList<string>> onColumns,
            Action<object?[]> onRow, CancellationToken ct = default)
        {
            using var cmd = CreateCommand(sql);
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            var names = new List<string>(reader.FieldCount);
            for (int i = 0; i < reader.FieldCount; i++) names.Add(reader.GetName(i) ?? "");
            onColumns(names);
            long count = 0;
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var row = new object?[reader.FieldCount];
                for (int i = 0; i < row.Length; i++)
                    row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                onRow(row);
                count++;
                if ((count & 0x3FF) == 0) ct.ThrowIfCancellationRequested();
            }
            return count;
        }

        public async Task<DbExecutionResult> ExecuteSqlAsync(string sql, int maxRows = 500,
            CancellationToken ct = default)
        {
            var parts = SqlScriptSplitter.Split(sql);
            if (parts.Count == 0) throw new InvalidOperationException("请输入要执行的 SQL 语句");
            return await ExecuteStatementsAsync(parts, maxRows, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// 执行 SQL 脚本：按流式拆批规则（分号 / DELIMITER / GO，字符串与注释里的分隔符不拆）逐批执行，
        /// 供 SQL 编辑器使用；过程/函数/触发器体里的分号不会再被切开。
        /// </summary>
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

        /// <summary>
        /// 整段文本作为一条语句执行（不拆批），供 SQL 文件批次与运维对象定义保存使用；
        /// 同样经过只读检查。
        /// </summary>
        public async Task<DbExecutionResult> ExecuteRawAsync(string sql, int maxRows = 1,
            CancellationToken ct = default)
        {
            string text = (sql ?? "").Trim();
            if (text.Length == 0) throw new InvalidOperationException("请输入要执行的 SQL 语句");
            return await ExecuteStatementsAsync(new[] { text }, maxRows, ct).ConfigureAwait(false);
        }

        private async Task<DbExecutionResult> ExecuteStatementsAsync(IReadOnlyList<string> parts, int maxRows,
            CancellationToken ct)
        {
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
                    using var cmd = CreateCommand(statement);
                    if (ReturnsResultSet(statement))
                    {
                        statementResult.Result = await ReadResultAsync(cmd, Math.Max(1, maxRows), ct).ConfigureAwait(false);
                    }
                    else
                    {
                        long affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                        statementResult.Result = new DbQueryResult { AffectedRows = affected };
                    }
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

        /// <summary>开启手动事务；之后经本会话执行的语句都落在该事务里，直到提交或回滚。</summary>
        public Task BeginManualTransactionAsync(CancellationToken ct = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DbMysqlSession));
            if (_manualTx != null) throw new InvalidOperationException("已有未提交的手动事务");
            _manualTx = Connection.BeginTransaction();
            return Task.CompletedTask;
        }

        public async Task CommitManualTransactionAsync(CancellationToken ct = default)
        {
            var tx = _manualTx ?? throw new InvalidOperationException("当前没有手动事务");
            _manualTx = null;
            try
            {
                await tx.CommitAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                tx.Dispose();
            }
        }

        public async Task RollbackManualTransactionAsync(CancellationToken ct = default)
        {
            var tx = _manualTx ?? throw new InvalidOperationException("当前没有手动事务");
            _manualTx = null;
            try
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                tx.Dispose();
            }
        }

        /// <summary>
        /// 在一个事务里按顺序执行多条 DML；任一条失败即整体回滚并抛出原异常。返回每条语句的影响行数。
        /// </summary>
        public async Task<List<long>> ExecuteTransactionAsync(IReadOnlyList<string> statements,
            CancellationToken ct = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DbMysqlSession));
            if (ReadOnly) throw new InvalidOperationException("当前连接为只读连接，禁止提交数据修改");
            if (_manualTx != null) throw new InvalidOperationException("请先提交或回滚当前手动事务");
            var affected = new List<long>(statements.Count);
            if (statements.Count == 0) return affected;

            using DbTransaction tx = Connection.BeginTransaction();
            try
            {
                foreach (string sql in statements)
                {
                    ct.ThrowIfCancellationRequested();
                    using var cmd = CreateCommand(sql);
                    cmd.Transaction = tx;
                    affected.Add(await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false));
                }
                await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                try { await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
                throw;
            }
            return affected;
        }

        /// <summary>只读连接放行的首关键字白名单；白名单之外一律按写语句拦截。</summary>
        private static readonly HashSet<string> ReadOnlyKeywords = new(StringComparer.Ordinal)
        {
            "SELECT", "SHOW", "DESCRIBE", "DESC", "EXPLAIN", "WITH", "ANALYZE", "CHECK",
            "CHECKSUM", "HELP", "TABLE", "VALUES", "USE"
        };

        /// <summary>按首个关键字判断是否写语句；取不到关键字时按写语句处理，避免漏拦。</summary>
        public static bool IsWriteStatement(string sql)
        {
            string word = FirstKeyword(sql);
            return word.Length == 0 || !ReadOnlyKeywords.Contains(word);
        }

        /// <summary>跳过前导空白与注释后取出首个关键字（大写）；取不到返回空串。</summary>
        private static string FirstKeyword(string sql)
        {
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

        private static bool ReturnsResultSet(string sql)
        {
            string word = FirstKeyword(sql);
            return word is "SELECT" or "SHOW" or "DESCRIBE" or "DESC" or "EXPLAIN" or "WITH"
                or "ANALYZE" or "CHECK" or "CHECKSUM" or "HELP" or "TABLE" or "VALUES" or "CALL";
        }

        private static async Task<DbQueryResult> ReadResultAsync(DbCommand cmd, int maxRows, CancellationToken ct)
        {
            var result = new DbQueryResult();
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            int fieldCount = reader.FieldCount;
            for (int i = 0; i < fieldCount; i++)
            {
                string name = "";
                string type = "";
                try { name = reader.GetName(i); } catch { }
                try { type = reader.GetDataTypeName(i); } catch { }
                result.Columns.Add(new DbResultColumn { Name = name, DataType = type });
            }
            if (fieldCount == 0)
            {
                result.AffectedRows = reader.RecordsAffected;
                return result;
            }
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (result.Rows.Count >= maxRows)
                {
                    result.Truncated = true;
                    break;
                }
                var row = new object?[fieldCount];
                for (int i = 0; i < fieldCount; i++)
                {
                    if (reader.IsDBNull(i))
                    {
                        row[i] = null;
                        continue;
                    }
                    object? value = reader.GetValue(i);
                    if (value is byte[] bytes && bytes.Length > 65536)
                        row[i] = $"<BLOB {bytes.Length:N0} 字节>";
                    else
                        row[i] = value;
                }
                result.Rows.Add(row);
            }
            return result;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            var manualTx = _manualTx;
            _manualTx = null;
            if (manualTx != null)
            {
                // 连接关闭前把未提交的手动事务回滚掉，避免服务端挂着半截事务
                try { await manualTx.RollbackAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
                try { manualTx.Dispose(); } catch { }
            }
            var connection = _connection;
            _connection = null;
            var loadContext = _loadContext;
            _loadContext = null;
            if (connection != null)
            {
                try { await connection.DisposeAsync().ConfigureAwait(false); } catch { }
            }
            if (loadContext != null)
            {
                try { loadContext.Unload(); } catch { }
            }
        }

        private sealed class DbDriverLoadContext : AssemblyLoadContext
        {
            private readonly string _directory;

            public DbDriverLoadContext(string directory)
                : base("wxd-db-driver-" + Guid.NewGuid().ToString("N"), isCollectible: true)
            {
                _directory = directory;
            }

            protected override Assembly? Load(AssemblyName assemblyName)
            {
                if (string.IsNullOrEmpty(assemblyName.Name)) return null;
                string path = Path.Combine(_directory, assemblyName.Name + ".dll");
                if (File.Exists(path)) return LoadFromAssemblyPath(path);
                return null;
            }

            protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
            {
                string name = unmanagedDllName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                    ? unmanagedDllName
                    : unmanagedDllName + ".dll";
                foreach (string candidate in new[]
                         {
                             Path.Combine(_directory, name),
                             Path.Combine(_directory, "native", name)
                         })
                {
                    if (File.Exists(candidate)) return LoadUnmanagedDllFromPath(candidate);
                }
                return IntPtr.Zero;
            }
        }
    }
}
