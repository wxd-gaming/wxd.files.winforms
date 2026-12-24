using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;

namespace wxd.files.winforms
{
    /// <summary>
    /// 基于 ADO.NET 驱动的会话：MySQL / SQLite / PostgreSQL / SQL Server。
    /// 驱动由独立可回收 ALC 从驱动目录加载，所有操作只经 System.Data.Common 基类。
    /// 命名空间约定：MySQL 用数据库，SQLite 用 main/附加库，PostgreSQL/SQL Server 用当前数据库下的模式（Schema）。
    /// </summary>
    internal sealed class DbAdoSession : DbSession
    {
        private AssemblyLoadContext? _loadContext;
        private DbConnection? _connection;
        private DbTransaction? _manualTx;

        private DbAdoSession(AssemblyLoadContext loadContext, DbConnection connection,
            DbProviderDefinition provider, string serverVersion, string? currentDatabase, bool readOnly,
            long connectionId)
            : base(provider, readOnly)
        {
            _loadContext = loadContext;
            _connection = connection;
            ServerVersion = serverVersion;
            CurrentDatabase = currentDatabase;
            ConnectionId = connectionId;
        }

        public string? Version => ServerVersion;
        public override bool IsOpen => !Disposed && _connection != null && _connection.State == ConnectionState.Open;
        public override bool HasManualTransaction => _manualTx != null;
        private DbConnection Connection => _connection ?? throw new ObjectDisposedException(nameof(DbAdoSession));

        // ==================== 打开 / 连接串 ====================

        internal static async Task<DbAdoSession> OpenAsync(DbConnectionProfile profile, DbProviderDefinition provider,
            string password, CancellationToken ct)
        {
            DbDriverDefinition? driver = provider.Kind switch
            {
                DbProviderKind.MySql => DbDriverCatalog.Mysql,
                DbProviderKind.Sqlite => DbDriverCatalog.Sqlite,
                DbProviderKind.PostgreSql => DbDriverCatalog.PostgreSql,
                DbProviderKind.SqlServer => DbDriverCatalog.SqlServer,
                _ => null
            };
            if (driver == null)
                throw new InvalidOperationException($"{provider.DisplayName} 不支持 ADO.NET 驱动连接");

            var manager = new DbDriverManager(driver);
            var status = manager.GetStatus();
            if (!status.Installed)
                throw new InvalidOperationException(
                    $"{provider.ShortName} 驱动尚未安装。请先在数据库窗口点击“驱动管理”，下载或导入 nupkg 后重试。");

            string dir = manager.InstallDirectory;
            string entryPath = Path.Combine(dir, driver.EntryAssemblyName + ".dll");
            if (!File.Exists(entryPath))
                throw new InvalidOperationException($"{provider.ShortName} 驱动文件缺失，请重新安装驱动。");

            var alc = new DbDriverLoadContext(dir);
            try
            {
                Assembly assembly = alc.LoadFromAssemblyPath(entryPath);
                if (provider.Kind == DbProviderKind.Sqlite) InitializeSqlite(alc, dir);
                Type? type = assembly.GetType(driver.EntryTypeName, throwOnError: false);
                if (type == null || !typeof(DbConnection).IsAssignableFrom(type))
                    throw new InvalidOperationException($"{provider.ShortName} 驱动入口类型不正确：" + driver.EntryTypeName);

                string connectionString = BuildConnectionString(profile, password);
                if (provider.Kind == DbProviderKind.Sqlite && !profile.ReadOnly)
                    EnsureSqliteParentDirectory(profile.Database);
                object? instance = Activator.CreateInstance(type, new object?[] { connectionString });
                var conn = instance as DbConnection
                    ?? throw new InvalidOperationException($"无法创建 {provider.ShortName} 连接实例");

                try
                {
                    await conn.OpenAsync(ct).ConfigureAwait(false);
                    string version = await ReadServerVersionAsync(conn, provider, ct).ConfigureAwait(false);
                    long connectionId = await ReadConnectionIdAsync(conn, provider, ct).ConfigureAwait(false);
                    string? current = await ReadInitialNamespaceAsync(conn, profile, provider, ct).ConfigureAwait(false);
                    return new DbAdoSession(alc, conn, provider, version, current, profile.ReadOnly, connectionId);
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

        private static void InitializeSqlite(AssemblyLoadContext alc, string dir)
        {
            string batteriesPath = Path.Combine(dir, "SQLitePCLRaw.batteries_v2.dll");
            if (!File.Exists(batteriesPath)) return;
            Assembly batteries = alc.LoadFromAssemblyPath(batteriesPath);
            Type? initType = batteries.GetType("SQLitePCL.Batteries_V2");
            MethodInfo? init = initType?.GetMethod("Init", BindingFlags.Public | BindingFlags.Static,
                binder: null, types: Type.EmptyTypes, modifiers: null);
            if (init == null)
                throw new InvalidOperationException("SQLite 驱动缺少 SQLitePCL.Batteries_V2.Init 入口");
            try
            {
                init.Invoke(null, null);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                throw new InvalidOperationException("初始化 SQLite 原生库失败：" + ex.InnerException.Message,
                    ex.InnerException);
            }
        }

        private static async Task<string> ReadServerVersionAsync(DbConnection conn, DbProviderDefinition provider,
            CancellationToken ct)
        {
            switch (provider.Kind)
            {
                case DbProviderKind.Sqlite:
                    return await TryScalarStringAsync(conn, "SELECT sqlite_version()", ct).ConfigureAwait(false) ?? "";
                case DbProviderKind.MySql:
                case DbProviderKind.PostgreSql:
                case DbProviderKind.SqlServer:
                    try { return conn.ServerVersion ?? ""; } catch { return ""; }
                default:
                    return "";
            }
        }

        private static async Task<long> ReadConnectionIdAsync(DbConnection conn, DbProviderDefinition provider,
            CancellationToken ct)
        {
            string? sql = provider.Kind switch
            {
                DbProviderKind.MySql => "SELECT CONNECTION_ID()",
                DbProviderKind.PostgreSql => "SELECT pg_backend_pid()",
                DbProviderKind.SqlServer => "SELECT @@SPID",
                _ => null
            };
            if (sql == null) return 0;
            try
            {
                using DbCommand cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                object? value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                if (value == null || value is DBNull) return 0;
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            }
            catch
            {
                return 0;
            }
        }

        private static async Task<string?> ReadInitialNamespaceAsync(DbConnection conn, DbConnectionProfile profile,
            DbProviderDefinition provider, CancellationToken ct)
        {
            switch (provider.Kind)
            {
                case DbProviderKind.MySql:
                    {
                        string db = (profile.Database ?? "").Trim();
                        return db.Length == 0 ? null : db;
                    }
                case DbProviderKind.Sqlite:
                    return "main";
                case DbProviderKind.PostgreSql:
                    {
                        string? schema = await TryScalarStringAsync(conn, "SELECT current_schema()", ct).ConfigureAwait(false);
                        return string.IsNullOrWhiteSpace(schema) ? "public" : schema;
                    }
                case DbProviderKind.SqlServer:
                    {
                        string? schema = await TryScalarStringAsync(conn, "SELECT SCHEMA_NAME()", ct).ConfigureAwait(false);
                        return string.IsNullOrWhiteSpace(schema) ? "dbo" : schema;
                    }
                default:
                    return null;
            }
        }

        private static async Task<string?> TryScalarStringAsync(DbConnection conn, string sql, CancellationToken ct)
        {
            try
            {
                using DbCommand cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                object? value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                if (value == null || value is DBNull) return null;
                return Convert.ToString(value, CultureInfo.InvariantCulture);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>按数据库类型拼装连接字符串（测试可见，不包含超时/安全策略之外的意外键）。</summary>
        internal static string BuildConnectionString(DbConnectionProfile profile, string password)
        {
            var provider = DbProviderCatalog.Get(profile.ProviderId);
            return provider.Kind switch
            {
                DbProviderKind.Sqlite => BuildSqliteConnectionString(profile, provider),
                DbProviderKind.PostgreSql => BuildPostgresConnectionString(profile, provider, password),
                DbProviderKind.SqlServer => BuildSqlServerConnectionString(profile, provider, password),
                _ => BuildMySqlConnectionString(profile, password)
            };
        }

        private static string BuildMySqlConnectionString(DbConnectionProfile profile, string password)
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
            AppendUrlParameters(b, profile.UrlParameters, MySqlBlockedKeys);
            return b.ConnectionString;
        }

        /// <summary>
        /// SQLite 打开不存在的文件时会自动建库文件（Mode=ReadWriteCreate），但不会创建上级目录；
        /// 用户填写的路径目录不存在时先建目录，避免报 "unable to open database file"。
        /// </summary>
        private static void EnsureSqliteParentDirectory(string? database)
        {
            string source = (database ?? "").Trim();
            if (source.Length == 0 || string.Equals(source, ":memory:", StringComparison.OrdinalIgnoreCase) ||
                source.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                return;
            string fullPath;
            try { fullPath = Path.GetFullPath(source); }
            catch { return; } // 非法路径交给 SQLite 报错，保留驱动原始错误
            string? dir = Path.GetDirectoryName(fullPath);
            if (string.IsNullOrEmpty(dir) || Directory.Exists(dir)) return;
            try
            {
                Directory.CreateDirectory(dir);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"无法创建 SQLite 数据库目录：{dir}（{ex.Message}）", ex);
            }
        }

        private static string BuildSqliteConnectionString(DbConnectionProfile profile, DbProviderDefinition provider)
        {
            string source = (profile.Database ?? "").Trim();
            if (source.Length == 0) source = ":memory:";
            var b = new DbConnectionStringBuilder
            {
                ["Data Source"] = source,
                ["Mode"] = profile.ReadOnly ? "ReadOnly" : "ReadWriteCreate",
                ["Default Timeout"] = Math.Max(1, profile.ConnectTimeoutSeconds).ToString(CultureInfo.InvariantCulture)
            };
            AppendUrlParameters(b, profile.UrlParameters, SqliteBlockedKeys);
            return b.ConnectionString;
        }

        private static string BuildPostgresConnectionString(DbConnectionProfile profile, DbProviderDefinition provider,
            string password)
        {
            string host = (profile.Host ?? "").Trim();
            if (host.Length == 0) host = "localhost";
            int port = profile.Port > 0 && profile.Port <= 65535 ? profile.Port : provider.DefaultPort;
            string database = (profile.Database ?? "").Trim();
            if (database.Length == 0) database = provider.DefaultDatabase;
            string username = (profile.Username ?? "").Trim();
            if (username.Length == 0) username = provider.DefaultUser;
            var b = new DbConnectionStringBuilder
            {
                ["Host"] = host,
                ["Port"] = port.ToString(CultureInfo.InvariantCulture),
                ["Database"] = database,
                ["Username"] = username,
                ["Password"] = password ?? "",
                ["SSL Mode"] = MapPostgresSslMode(profile.SslMode),
                ["Timeout"] = Math.Max(1, profile.ConnectTimeoutSeconds).ToString(CultureInfo.InvariantCulture),
                ["Command Timeout"] = "0",
                ["Pooling"] = "false",
                ["Include Error Detail"] = "true"
            };
            AppendUrlParameters(b, profile.UrlParameters, PostgresBlockedKeys);
            return b.ConnectionString;
        }

        private static string MapPostgresSslMode(string? mode)
        {
            switch ((mode ?? "").Trim().ToLowerInvariant())
            {
                case "":
                case "preferred":
                case "prefer":
                    return "Prefer";
                case "none":
                case "disable":
                    return "Disable";
                case "required":
                case "require":
                    return "Require";
                case "verifyca":
                    return "VerifyCA";
                case "verifyfull":
                    return "VerifyFull";
                default:
                    return "Prefer";
            }
        }

        private static string BuildSqlServerConnectionString(DbConnectionProfile profile, DbProviderDefinition provider,
            string password)
        {
            string host = (profile.Host ?? "").Trim();
            if (host.Length == 0) host = "localhost";
            int port = profile.Port > 0 && profile.Port <= 65535 ? profile.Port : provider.DefaultPort;
            string dataSource = port > 0 ? host + "," + port.ToString(CultureInfo.InvariantCulture) : host;
            string database = (profile.Database ?? "").Trim();
            if (database.Length == 0) database = provider.DefaultDatabase;
            string username = (profile.Username ?? "").Trim();
            if (username.Length == 0) username = provider.DefaultUser;
            string ssl = (profile.SslMode ?? "").Trim();
            bool noSsl = string.Equals(ssl, "None", StringComparison.OrdinalIgnoreCase);
            bool verify = string.Equals(ssl, "VerifyCA", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(ssl, "VerifyFull", StringComparison.OrdinalIgnoreCase);
            var b = new DbConnectionStringBuilder
            {
                ["Data Source"] = dataSource,
                ["Initial Catalog"] = database,
                ["User ID"] = username,
                ["Password"] = password ?? "",
                ["Connect Timeout"] = Math.Max(1, profile.ConnectTimeoutSeconds).ToString(CultureInfo.InvariantCulture),
                ["Encrypt"] = noSsl ? "False" : "True",
                ["TrustServerCertificate"] = verify ? "False" : "True",
                ["Pooling"] = "false"
            };
            AppendUrlParameters(b, profile.UrlParameters, SqlServerBlockedKeys);
            return b.ConnectionString;
        }

        private static readonly string[] MySqlBlockedKeys =
            { "Allow Load Local Infile", "Default Command Timeout", "Pooling" };
        private static readonly string[] SqliteBlockedKeys = { "Data Source", "Mode", "Pooling" };
        private static readonly string[] PostgresBlockedKeys =
        {
            "Host", "Port", "Database", "Username", "Password", "Pooling", "Timeout", "Command Timeout", "SSL Mode"
        };
        private static readonly string[] SqlServerBlockedKeys =
        {
            "Data Source", "Initial Catalog", "User ID", "Password", "Pooling", "Connect Timeout", "Encrypt", "TrustServerCertificate"
        };

        /// <summary>这些键决定取消语义与安全策略，不允许被 URL 参数覆盖。</summary>
        private static void AppendUrlParameters(DbConnectionStringBuilder builder, string? urlParameters,
            string[] blockedKeys)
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
                if (Array.Exists(blockedKeys, k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)))
                    continue;
                builder[key] = value;
            }
        }

        // ==================== 命令 / 参数 ====================

        private DbCommand CreateCommand(string sql)
        {
            if (Disposed) throw new ObjectDisposedException(nameof(DbAdoSession));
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

        // ==================== 命名空间 / 库 ====================

        public override async Task ChangeDatabaseAsync(string database, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(database)) throw new ArgumentException("数据库名不能为空", nameof(database));
            string name = database.Trim();
            switch (Kind)
            {
                case DbProviderKind.MySql:
                    using (var cmd = CreateCommand("USE " + Quote(name)))
                        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    break;
                case DbProviderKind.Sqlite:
                    break; // 单文件库由附加数据库名限定；无需切换语句
                case DbProviderKind.PostgreSql:
                    using (var cmd = CreateCommand("SET search_path TO " + Quote(name)))
                        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    break;
                case DbProviderKind.SqlServer:
                    {
                        using var check = CreateCommand("SELECT COUNT(*) FROM sys.schemas WHERE name = @schema");
                        AddParameter(check, "@schema", name);
                        object? count = await check.ExecuteScalarAsync(ct).ConfigureAwait(false);
                        if (count == null || count is DBNull || Convert.ToInt64(count, CultureInfo.InvariantCulture) == 0)
                            throw new InvalidOperationException("架构不存在：" + name);
                        break;
                    }
            }
            CurrentDatabase = name;
        }

        public override async Task<List<string>> GetDatabasesAsync(CancellationToken ct = default)
        {
            var list = new List<string>();
            switch (Kind)
            {
                case DbProviderKind.MySql:
                    using (var cmd = CreateCommand("SHOW DATABASES"))
                    using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(ct).ConfigureAwait(false))
                            if (!reader.IsDBNull(0)) list.Add(reader.GetString(0));
                    }
                    break;
                case DbProviderKind.Sqlite:
                    using (var cmd = CreateCommand("PRAGMA database_list"))
                    using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(ct).ConfigureAwait(false))
                        {
                            if (reader.FieldCount < 2 || reader.IsDBNull(1)) continue;
                            string name = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? "";
                            if (name.Length == 0 || string.Equals(name, "temp", StringComparison.OrdinalIgnoreCase)) continue;
                            list.Add(name);
                        }
                    }
                    if (list.Count == 0) list.Add("main");
                    break;
                case DbProviderKind.PostgreSql:
                    using (var cmd = CreateCommand(
                        "SELECT schema_name FROM information_schema.schemata " +
                        "WHERE schema_name NOT IN ('pg_catalog', 'information_schema') " +
                        "AND schema_name NOT LIKE 'pg_toast%' AND schema_name NOT LIKE 'pg_temp%' " +
                        "ORDER BY schema_name"))
                    using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(ct).ConfigureAwait(false))
                            if (!reader.IsDBNull(0)) list.Add(reader.GetString(0));
                    }
                    break;
                case DbProviderKind.SqlServer:
                    using (var cmd = CreateCommand(
                        "SELECT name FROM sys.schemas WHERE name NOT IN ('sys', 'INFORMATION_SCHEMA', 'guest') " +
                        "AND schema_id < 16384 ORDER BY name"))
                    using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(ct).ConfigureAwait(false))
                            if (!reader.IsDBNull(0)) list.Add(reader.GetString(0));
                    }
                    break;
            }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        public override async Task<DbServerStatus> GetServerStatusAsync(CancellationToken ct = default)
        {
            var status = new DbServerStatus();
            if (Kind == DbProviderKind.MySql)
            {
                var values = await ReadVariablesAsync(
                    "SHOW GLOBAL STATUS WHERE Variable_name IN " +
                    "('Threads_connected','Threads_running','Max_used_connections','Uptime','Aborted_connects')",
                    ct).ConfigureAwait(false);
                status.ThreadsConnected = ReadLong(values, "Threads_connected");
                status.ThreadsRunning = ReadLong(values, "Threads_running");
                status.MaxUsedConnections = ReadLong(values, "Max_used_connections");
                status.UptimeSeconds = ReadLong(values, "Uptime");
                status.AbortedConnects = ReadLong(values, "Aborted_connects");
                var variables = await ReadVariablesAsync(
                    "SHOW GLOBAL VARIABLES WHERE Variable_name IN ('max_connections','max_user_connections')",
                    ct).ConfigureAwait(false);
                status.MaxConnections = ReadLong(variables, "max_connections");
                status.MaxUserConnections = ReadLong(variables, "max_user_connections");
                return status;
            }
            if (Kind == DbProviderKind.PostgreSql)
            {
                status.ThreadsConnected = await TryScalarLongAsync("SELECT count(*) FROM pg_stat_activity", ct)
                    .ConfigureAwait(false);
                status.ThreadsRunning = await TryScalarLongAsync(
                    "SELECT count(*) FROM pg_stat_activity WHERE state = 'active'", ct).ConfigureAwait(false);
                status.MaxConnections = await TryScalarLongAsync(
                    "SELECT setting::bigint FROM pg_settings WHERE name = 'max_connections'", ct).ConfigureAwait(false);
                status.UptimeSeconds = await TryScalarLongAsync(
                    "SELECT EXTRACT(EPOCH FROM (now() - pg_postmaster_start_time()))::bigint", ct).ConfigureAwait(false);
                return status;
            }
            if (Kind == DbProviderKind.SqlServer)
            {
                status.ThreadsConnected = await TryScalarLongAsync(
                    "SELECT COUNT(*) FROM sys.dm_exec_sessions", ct).ConfigureAwait(false);
                status.ThreadsRunning = await TryScalarLongAsync(
                    "SELECT COUNT(*) FROM sys.dm_exec_requests WHERE session_id > 50 AND status <> 'background'", ct)
                    .ConfigureAwait(false);
                status.UptimeSeconds = await TryScalarLongAsync(
                    "SELECT DATEDIFF(SECOND, sqlserver_start_time, GETDATE()) FROM sys.dm_os_sys_info", ct)
                    .ConfigureAwait(false);
                return status;
            }
            return status;
        }

        private async Task<long> TryScalarLongAsync(string sql, CancellationToken ct)
        {
            try
            {
                using var cmd = CreateCommand(sql);
                object? value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                if (value == null || value is DBNull) return 0;
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return 0;
            }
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

        public override async Task<List<DbCharsetInfo>> GetCharsetsAsync(CancellationToken ct = default)
        {
            var list = new List<DbCharsetInfo>();
            if (Kind != DbProviderKind.MySql) return list;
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

        public override async Task<List<DbCollationInfo>> GetCollationsAsync(CancellationToken ct = default)
        {
            var list = new List<DbCollationInfo>();
            if (Kind != DbProviderKind.MySql) return list;
            const string sql =
                "SELECT CHARACTER_SET_NAME, COLLATION_NAME FROM information_schema.COLLATIONS " +
                "ORDER BY CHARACTER_SET_NAME, COLLATION_NAME";
            using var cmd = CreateCommand(sql);
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (reader.IsDBNull(0) || reader.IsDBNull(1)) continue;
                list.Add(new DbCollationInfo { Charset = reader.GetString(0), Name = reader.GetString(1) });
            }
            return list;
        }

        public override async Task<List<DbDatabaseInfo>> GetDatabaseInfosAsync(CancellationToken ct = default)
        {
            if (Kind != DbProviderKind.MySql)
            {
                var infos = new List<DbDatabaseInfo>();
                foreach (string schema in await GetDatabasesAsync(ct).ConfigureAwait(false))
                {
                    var info = new DbDatabaseInfo { Name = schema };
                    try
                    {
                        var tables = await GetTablesAsync(schema, ct).ConfigureAwait(false);
                        info.TableCount = tables.Count(t => !t.IsView);
                        info.ViewCount = tables.Count(t => t.IsView);
                        info.DataBytes = tables.Sum(t => t.DataBytes);
                        info.IndexBytes = tables.Sum(t => t.IndexBytes);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { /* 无权限/对象已删时保留基础信息 */ }
                    infos.Add(info);
                }
                return infos.OrderByDescending(d => d.TotalBytes)
                    .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }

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
            using (var cmd = CreateCommand(sql))
            using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            {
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
            }
            return list;
        }

        // ==================== 表 / 列 / 索引 / 外键 ====================

        public override async Task<List<DbTableInfo>> GetTablesAsync(string database, CancellationToken ct = default)
        {
            var list = new List<DbTableInfo>();
            string sql;
            switch (Kind)
            {
                case DbProviderKind.MySql:
                    sql =
                        "SELECT t.TABLE_NAME, t.TABLE_TYPE, IFNULL(t.ENGINE, ''), IFNULL(t.TABLE_ROWS, 0), IFNULL(t.TABLE_COMMENT, ''), " +
                        "IFNULL(c.CHARACTER_SET_NAME, ''), IFNULL(t.TABLE_COLLATION, ''), " +
                        "IFNULL(t.DATA_LENGTH, 0), IFNULL(t.INDEX_LENGTH, 0), IFNULL(t.DATA_FREE, 0), " +
                        "t.CREATE_TIME, t.UPDATE_TIME " +
                        "FROM information_schema.TABLES t " +
                        "LEFT JOIN information_schema.COLLATIONS c ON c.COLLATION_NAME = t.TABLE_COLLATION " +
                        "WHERE t.TABLE_SCHEMA = @db ORDER BY t.TABLE_NAME";
                    break;
                case DbProviderKind.Sqlite:
                    sql =
                        "SELECT name, CASE type WHEN 'view' THEN 'VIEW' ELSE 'BASE TABLE' END, 'sqlite', 0, '', '', '', " +
                        "0, 0, 0, NULL, NULL FROM " + Quote(database) +
                        ".sqlite_master WHERE type IN ('table','view') AND name NOT LIKE 'sqlite_%' ORDER BY name";
                    break;
                case DbProviderKind.PostgreSql:
                    sql =
                        "SELECT c.relname, " +
                        "CASE WHEN c.relkind IN ('v','m') THEN 'VIEW' ELSE 'BASE TABLE' END, '', " +
                        "CASE WHEN c.relkind IN ('r','p','m') THEN GREATEST(c.reltuples, 0)::bigint ELSE 0 END, " +
                        "COALESCE(obj_description(c.oid, 'pg_class'), ''), '', '', " +
                        "CASE WHEN c.relkind IN ('r','p','m') THEN pg_table_size(c.oid) ELSE 0 END, " +
                        "CASE WHEN c.relkind IN ('r','p','m') THEN pg_indexes_size(c.oid) ELSE 0 END, " +
                        "0, NULL::timestamp, NULL::timestamp " +
                        "FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace " +
                        "WHERE n.nspname = @db AND c.relkind IN ('r','p','v','m','f') ORDER BY c.relname";
                    break;
                default:
                    sql =
                        "SELECT o.name, CASE WHEN o.type = 'V' THEN 'VIEW' ELSE 'BASE TABLE' END, '', " +
                        "ISNULL(SUM(CASE WHEN i.index_id IN (0, 1) THEN p.rows ELSE 0 END), 0), " +
                        "ISNULL(CAST(ep.value AS nvarchar(4000)), ''), '', '', 0, 0, 0, NULL, NULL " +
                        "FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id " +
                        "LEFT JOIN sys.indexes i ON i.object_id = o.object_id " +
                        "LEFT JOIN sys.partitions p ON p.object_id = o.object_id AND p.index_id = i.index_id " +
                        "LEFT JOIN sys.extended_properties ep ON ep.major_id = o.object_id AND ep.minor_id = 0 AND ep.name = 'MS_Description' " +
                        "WHERE s.name = @db AND o.type IN ('U', 'V') AND o.is_ms_shipped = 0 " +
                        "GROUP BY o.name, o.type, ep.value ORDER BY o.name";
                    break;
            }
            using var cmd = CreateCommand(sql);
            if (Kind != DbProviderKind.Sqlite) AddParameter(cmd, "@db", database);
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var info = new DbTableInfo
                {
                    Name = reader.IsDBNull(0) ? "" : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "",
                    TableType = reader.IsDBNull(1) ? "BASE TABLE" : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? "BASE TABLE",
                    Engine = reader.IsDBNull(2) ? "" : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? "",
                    RowsEstimate = reader.IsDBNull(3) ? 0 : Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture),
                    Comment = reader.IsDBNull(4) ? "" : Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture) ?? "",
                    Charset = reader.IsDBNull(5) ? "" : Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture) ?? "",
                    Collation = reader.IsDBNull(6) ? "" : Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture) ?? "",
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

        public override async Task<List<DbColumnInfo>> GetColumnsAsync(string database, string table,
            CancellationToken ct = default)
        {
            var list = new List<DbColumnInfo>();
            if (Kind == DbProviderKind.Sqlite)
            {
                using (var cmd = CreateCommand("PRAGMA " + Quote(database) + ".table_info(" + Quote(table) + ")"))
                using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        // cid, name, type, notnull, dflt_value, pk
                        int pk = reader.FieldCount > 5 && !reader.IsDBNull(5)
                            ? Convert.ToInt32(reader.GetValue(5), CultureInfo.InvariantCulture)
                            : 0;
                        var info = new DbColumnInfo
                        {
                            Name = reader.IsDBNull(1) ? "" : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? "",
                            ColumnType = reader.FieldCount > 2 && !reader.IsDBNull(2)
                                ? Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? ""
                                : "",
                            AllowNull = reader.FieldCount > 3 && !reader.IsDBNull(3) &&
                                        Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture) == 0,
                            Key = pk > 0 ? "PRI" : "",
                            HasDefault = reader.FieldCount > 4 && !reader.IsDBNull(4),
                            DefaultValue = reader.FieldCount > 4 && !reader.IsDBNull(4)
                                ? Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture) ?? ""
                                : "",
                            Extra = "",
                            Comment = ""
                        };
                        if (info.Name.Length > 0) list.Add(info);
                    }
                }
                // SQLite 的自增写在建表 SQL 里（AUTOINCREMENT），table_info 不直接给出；
                // 单列 INTEGER PRIMARY KEY 本身就是 rowid 别名，插入时可自动生成。
                if (list.Count(c => c.Key == "PRI") == 1)
                {
                    var pkColumn = list.First(c => c.Key == "PRI");
                    string type = pkColumn.ColumnType.Replace(" ", "").ToUpperInvariant();
                    bool integerPk = type.Contains("INT", StringComparison.Ordinal);
                    bool explicitAuto = false;
                    if (integerPk)
                    {
                        try
                        {
                            using var sqlCmd = CreateCommand(
                                "SELECT sql FROM " + Quote(database) +
                                ".sqlite_master WHERE type = 'table' AND name = @table");
                            AddParameter(sqlCmd, "@table", table);
                            object? value = await sqlCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                            string createSql = value == null || value == DBNull.Value
                                ? ""
                                : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
                            explicitAuto = createSql.IndexOf("AUTOINCREMENT", StringComparison.OrdinalIgnoreCase) >= 0;
                        }
                        catch (OperationCanceledException) { throw; }
                        catch { /* 读取建表 SQL 失败时按类型推断 */ }
                    }
                    if (explicitAuto || integerPk) pkColumn.Extra = "auto_increment";
                    pkColumn.AutoIncrementExplicit = explicitAuto;
                }
                return list;
            }

            string sql = Kind switch
            {
                DbProviderKind.MySql =>
                    "SELECT COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE, IFNULL(COLUMN_KEY, ''), " +
                    "COLUMN_DEFAULT, IFNULL(EXTRA, ''), IFNULL(COLUMN_COMMENT, '') " +
                    "FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = @db AND TABLE_NAME = @table " +
                    "ORDER BY ORDINAL_POSITION",
                DbProviderKind.PostgreSql =>
                    "SELECT a.attname, format_type(a.atttypid, a.atttypmod), " +
                    "CASE WHEN a.attnotnull THEN 'NO' ELSE 'YES' END, " +
                    "CASE WHEN pk.attnum IS NOT NULL THEN 'PRI' ELSE '' END, " +
                    "pg_get_expr(d.adbin, d.adrelid), " +
                    "CASE WHEN a.attidentity <> '' OR COALESCE(pg_get_expr(d.adbin, d.adrelid), '') LIKE 'nextval(%' " +
                    "THEN 'auto_increment' ELSE '' END, " +
                    "COALESCE(col_description(a.attrelid, a.attnum), '') " +
                    "FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid " +
                    "JOIN pg_namespace n ON n.oid = c.relnamespace " +
                    "LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum " +
                    "LEFT JOIN (SELECT con.conrelid, unnest(con.conkey) AS attnum FROM pg_constraint con " +
                    "WHERE con.contype = 'p') pk ON pk.conrelid = a.attrelid AND pk.attnum = a.attnum " +
                    "WHERE n.nspname = @db AND c.relname = @table AND a.attnum > 0 AND NOT a.attisdropped " +
                    "ORDER BY a.attnum",
                _ =>
                    "SELECT c.name, TYPE_NAME(c.user_type_id) + " +
                    "CASE WHEN TYPE_NAME(c.user_type_id) IN ('varchar','char','varbinary','binary') THEN " +
                    "'(' + CASE WHEN c.max_length = -1 THEN 'max' ELSE CAST(c.max_length AS varchar(10)) END + ')' " +
                    "WHEN TYPE_NAME(c.user_type_id) IN ('nvarchar','nchar') THEN " +
                    "'(' + CASE WHEN c.max_length = -1 THEN 'max' ELSE CAST(c.max_length / 2 AS varchar(10)) END + ')' " +
                    "WHEN TYPE_NAME(c.user_type_id) IN ('decimal','numeric') THEN " +
                    "'(' + CAST(c.precision AS varchar(10)) + ',' + CAST(c.scale AS varchar(10)) + ')' ELSE '' END, " +
                    "CASE WHEN c.is_nullable = 0 THEN 'NO' ELSE 'YES' END, " +
                    "CASE WHEN EXISTS (SELECT 1 FROM sys.index_columns ic " +
                    "JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id " +
                    "WHERE i.is_primary_key = 1 AND ic.object_id = c.object_id AND ic.column_id = c.column_id) " +
                    "THEN 'PRI' ELSE '' END, " +
                    "CASE WHEN c.default_object_id <> 0 THEN dc.definition ELSE NULL END, " +
                    "CASE WHEN c.is_identity = 1 THEN 'auto_increment' ELSE '' END, " +
                    "ISNULL(CAST(ep.value AS nvarchar(4000)), ''), ISNULL(dc.name, '') " +
                    "FROM sys.columns c JOIN sys.objects o ON o.object_id = c.object_id " +
                    "JOIN sys.schemas s ON s.schema_id = o.schema_id " +
                    "LEFT JOIN sys.default_constraints dc ON dc.object_id = c.default_object_id " +
                    "LEFT JOIN sys.extended_properties ep ON ep.major_id = c.object_id AND ep.minor_id = c.column_id AND ep.name = 'MS_Description' " +
                    "WHERE s.name = @db AND o.name = @table AND o.type IN ('U','V') ORDER BY c.column_id"
            };
            using (var cmd = CreateCommand(sql))
            {
                AddParameter(cmd, "@db", database);
                AddParameter(cmd, "@table", table);
                using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    var info = new DbColumnInfo
                    {
                        Name = reader.IsDBNull(0) ? "" : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "",
                        ColumnType = reader.IsDBNull(1) ? "" : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? "",
                        AllowNull = !reader.IsDBNull(2) &&
                                    string.Equals(Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture), "YES",
                                        StringComparison.OrdinalIgnoreCase),
                        Key = reader.IsDBNull(3) ? "" : Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? "",
                        HasDefault = !reader.IsDBNull(4),
                        DefaultValue = reader.IsDBNull(4)
                            ? ""
                            : Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture) ?? "",
                        Extra = reader.IsDBNull(5) ? "" : Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture) ?? "",
                        Comment = reader.IsDBNull(6) ? "" : Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture) ?? ""
                    };
                    if (reader.FieldCount > 7 && !reader.IsDBNull(7))
                        info.DefaultConstraintName = Convert.ToString(reader.GetValue(7), CultureInfo.InvariantCulture) ?? "";
                    if (info.Name.Length > 0) list.Add(info);
                }
            }
            return list;
        }

        public override async Task<List<DbIndexInfo>> GetIndexesAsync(string database, string table,
            CancellationToken ct = default)
        {
            var map = new Dictionary<string, DbIndexInfo>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            if (Kind == DbProviderKind.Sqlite)
            {
                // 主键列（按 pk 顺序）先合成 PRIMARY，再读 index_list 中显式索引
                var pk = new List<(int Ord, string Name)>();
                using (var cmd = CreateCommand("PRAGMA " + Quote(database) + ".table_info(" + Quote(table) + ")"))
                using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        int pkOrd = reader.FieldCount > 5 && !reader.IsDBNull(5)
                            ? Convert.ToInt32(reader.GetValue(5), CultureInfo.InvariantCulture)
                            : 0;
                        if (pkOrd > 0)
                            pk.Add((pkOrd, reader.IsDBNull(1) ? "" : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? ""));
                    }
                }
                if (pk.Count > 0)
                {
                    var primary = new DbIndexInfo { Name = "PRIMARY", Primary = true, Unique = true, IndexType = "" };
                    foreach (var col in pk.OrderBy(p => p.Ord))
                        if (col.Name.Length > 0) primary.Columns.Add(col.Name);
                    map["PRIMARY"] = primary;
                    order.Add("PRIMARY");
                }
                var indexEntries = new List<(string Name, bool Unique, bool AutoCreated)>();
                using (var cmd = CreateCommand("PRAGMA " + Quote(database) + ".index_list(" + Quote(table) + ")"))
                using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        // seq, name, unique, origin, partial
                        string name = reader.IsDBNull(1) ? "" : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? "";
                        string origin = reader.FieldCount > 3 && !reader.IsDBNull(3)
                            ? Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? ""
                            : "";
                        if (name.Length == 0 || string.Equals(origin, "pk", StringComparison.OrdinalIgnoreCase)) continue;
                        bool unique = reader.FieldCount > 2 && !reader.IsDBNull(2) &&
                                      Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture) != 0;
                        // origin = 'c' 由 CREATE INDEX 创建；'u' 是 UNIQUE 约束产生的自动索引，不能直接 DROP/CREATE
                        bool autoCreated = !string.Equals(origin, "c", StringComparison.OrdinalIgnoreCase);
                        indexEntries.Add((name, unique, autoCreated));
                    }
                }
                foreach (var (name, unique, autoCreated) in indexEntries)
                {
                    var info = new DbIndexInfo
                    {
                        Name = name, Unique = unique, Primary = false, IndexType = "", AutoCreated = autoCreated
                    };
                    using var cmd = CreateCommand("PRAGMA " + Quote(database) + ".index_info(" + Quote(name) + ")");
                    using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        if (reader.FieldCount > 2 && !reader.IsDBNull(2))
                            info.Columns.Add(Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? "");
                    }
                    map[name] = info;
                    order.Add(name);
                }
                return order.Select(n => map[n]).OrderBy(i => i.Primary ? 0 : 1)
                    .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }

            string sql = Kind switch
            {
                DbProviderKind.MySql =>
                    "SELECT INDEX_NAME, NON_UNIQUE, COLUMN_NAME, IFNULL(INDEX_TYPE, ''), INDEX_NAME = 'PRIMARY' " +
                    "FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = @db AND TABLE_NAME = @table " +
                    "AND COLUMN_NAME IS NOT NULL ORDER BY INDEX_NAME, SEQ_IN_INDEX",
                DbProviderKind.PostgreSql =>
                    "SELECT i.relname, NOT ix.indisunique, COALESCE(a.attname, ''), am.amname, ix.indisprimary, " +
                    "COALESCE(con.conname, '') " +
                    "FROM pg_index ix JOIN pg_class t ON t.oid = ix.indrelid " +
                    "JOIN pg_namespace n ON n.oid = t.relnamespace " +
                    "JOIN pg_class i ON i.oid = ix.indexrelid JOIN pg_am am ON am.oid = i.relam " +
                    "LEFT JOIN pg_constraint con ON con.conindid = ix.indexrelid AND con.contype IN ('p','u') " +
                    "JOIN LATERAL unnest(ix.indkey) WITH ORDINALITY AS k(attnum, ord) ON true " +
                    "LEFT JOIN pg_attribute a ON a.attrelid = ix.indrelid AND a.attnum = k.attnum " +
                    "WHERE n.nspname = @db AND t.relname = @table ORDER BY i.relname, k.ord",
                _ =>
                    "SELECT i.name, i.is_unique, c.name, i.type_desc, i.is_primary_key, ISNULL(kc.name, '') " +
                    "FROM sys.indexes i JOIN sys.objects o ON o.object_id = i.object_id " +
                    "JOIN sys.schemas s ON s.schema_id = o.schema_id " +
                    "LEFT JOIN sys.key_constraints kc ON kc.parent_object_id = i.object_id AND kc.unique_index_id = i.index_id " +
                    "JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0 " +
                    "JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id " +
                    "WHERE s.name = @db AND o.name = @table AND i.name IS NOT NULL ORDER BY i.name, ic.key_ordinal"
            };
            using (var cmd = CreateCommand(sql))
            {
                AddParameter(cmd, "@db", database);
                AddParameter(cmd, "@table", table);
                using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    string name = reader.IsDBNull(0) ? "" : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "";
                    if (name.Length == 0) continue;
                    if (!map.TryGetValue(name, out var info))
                    {
                        bool nonUnique = !reader.IsDBNull(1) && ToBool(reader.GetValue(1));
                        bool primary = reader.FieldCount > 4 && !reader.IsDBNull(4) && ToBool(reader.GetValue(4));
                        if (Kind == DbProviderKind.MySql)
                            primary = primary || string.Equals(name, "PRIMARY", StringComparison.OrdinalIgnoreCase);
                        info = new DbIndexInfo
                        {
                            Name = name,
                            Primary = primary,
                            Unique = !nonUnique || primary,
                            IndexType = reader.IsDBNull(3) ? "" : Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? ""
                        };
                        if (reader.FieldCount > 5 && !reader.IsDBNull(5))
                            info.ConstraintName = Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture) ?? "";
                        map[name] = info;
                        order.Add(name);
                    }
                    if (!reader.IsDBNull(2))
                    {
                        string col = Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? "";
                        if (col.Length > 0) info.Columns.Add(col);
                    }
                }
            }
            return order.Select(n => map[n]).OrderBy(i => i.Primary ? 0 : 1)
                .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static bool ToBool(object value)
        {
            if (value is bool b) return b;
            if (value is byte[] bytes) return bytes.Length > 0 && bytes[0] != 0;
            try { return Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0; }
            catch { return false; }
        }

        public override async Task<List<DbForeignKeyInfo>> GetForeignKeysAsync(string database, string table,
            CancellationToken ct = default)
        {
            var map = new Dictionary<string, DbForeignKeyInfo>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            if (Kind == DbProviderKind.Sqlite)
            {
                var missingRef = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = CreateCommand("PRAGMA " + Quote(database) + ".foreign_key_list(" + Quote(table) + ")"))
                using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        // id, seq, table, from, to, on_update, on_delete, match
                        string id = reader.IsDBNull(0) ? "0" : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "0";
                        string name = "fk_" + id;
                        if (!map.TryGetValue(name, out var info))
                        {
                            info = new DbForeignKeyInfo
                            {
                                Name = name,
                                ReferencedDatabase = database,
                                ReferencedTable = reader.IsDBNull(2) ? "" : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? "",
                                OnUpdate = reader.FieldCount > 5 && !reader.IsDBNull(5) ? Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture) ?? "" : "",
                                OnDelete = reader.FieldCount > 6 && !reader.IsDBNull(6) ? Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture) ?? "" : ""
                            };
                            map[name] = info;
                            order.Add(name);
                        }
                        if (!reader.IsDBNull(3))
                            info.Columns.Add(Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? "");
                        if (reader.FieldCount > 4 && !reader.IsDBNull(4))
                            info.ReferencedColumns.Add(Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture) ?? "");
                        else
                            missingRef.Add(name);
                    }
                }
                // 外键省略引用列（REFERENCES 父表）时 PRAGMA 的 to 为 NULL，用父表主键列补齐，便于设计器展示与校验
                foreach (var name in missingRef)
                {
                    if (!map.TryGetValue(name, out var info) || info.ReferencedColumns.Count > 0) continue;
                    if (string.IsNullOrWhiteSpace(info.ReferencedTable)) continue;
                    var pkCols = new List<(int Ord, string Name)>();
                    try
                    {
                        using var pkCmd = CreateCommand(
                            "PRAGMA " + Quote(database) + ".table_info(" + Quote(info.ReferencedTable) + ")");
                        using var pkReader = await pkCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                        while (await pkReader.ReadAsync(ct).ConfigureAwait(false))
                        {
                            int pkOrd = pkReader.FieldCount > 5 && !pkReader.IsDBNull(5)
                                ? Convert.ToInt32(pkReader.GetValue(5), CultureInfo.InvariantCulture)
                                : 0;
                            if (pkOrd > 0)
                                pkCols.Add((pkOrd, pkReader.IsDBNull(1)
                                    ? ""
                                    : Convert.ToString(pkReader.GetValue(1), CultureInfo.InvariantCulture) ?? ""));
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                    foreach (var col in pkCols.OrderBy(p => p.Ord))
                        if (col.Name.Length > 0) info.ReferencedColumns.Add(col.Name);
                }
                return order.Select(n => map[n]).ToList();
            }

            string sql = Kind switch
            {
                DbProviderKind.MySql =>
                    "SELECT k.CONSTRAINT_NAME, k.COLUMN_NAME, IFNULL(k.REFERENCED_TABLE_SCHEMA, ''), " +
                    "k.REFERENCED_TABLE_NAME, IFNULL(k.REFERENCED_COLUMN_NAME, ''), " +
                    "IFNULL(r.DELETE_RULE, ''), IFNULL(r.UPDATE_RULE, '') " +
                    "FROM information_schema.KEY_COLUMN_USAGE k " +
                    "LEFT JOIN information_schema.REFERENTIAL_CONSTRAINTS r " +
                    "ON r.CONSTRAINT_SCHEMA = k.TABLE_SCHEMA AND r.CONSTRAINT_NAME = k.CONSTRAINT_NAME " +
                    "WHERE k.TABLE_SCHEMA = @db AND k.TABLE_NAME = @table AND k.REFERENCED_TABLE_NAME IS NOT NULL " +
                    "ORDER BY k.CONSTRAINT_NAME, k.ORDINAL_POSITION",
                DbProviderKind.PostgreSql =>
                    "SELECT con.conname, a.attname, fn.nspname, fc.relname, fa.attname, " +
                    "CASE con.confdeltype WHEN 'c' THEN 'CASCADE' WHEN 'n' THEN 'SET NULL' " +
                    "WHEN 'd' THEN 'SET DEFAULT' WHEN 'r' THEN 'RESTRICT' ELSE 'NO ACTION' END, " +
                    "CASE con.confupdtype WHEN 'c' THEN 'CASCADE' WHEN 'n' THEN 'SET NULL' " +
                    "WHEN 'd' THEN 'SET DEFAULT' WHEN 'r' THEN 'RESTRICT' ELSE 'NO ACTION' END " +
                    "FROM pg_constraint con JOIN pg_class c ON c.oid = con.conrelid " +
                    "JOIN pg_namespace n ON n.oid = c.relnamespace " +
                    "JOIN pg_class fc ON fc.oid = con.confrelid JOIN pg_namespace fn ON fn.oid = fc.relnamespace " +
                    "JOIN LATERAL unnest(con.conkey) WITH ORDINALITY AS k(attnum, ord) ON true " +
                    "JOIN LATERAL unnest(con.confkey) WITH ORDINALITY AS fk(attnum, ord) ON fk.ord = k.ord " +
                    "JOIN pg_attribute a ON a.attrelid = con.conrelid AND a.attnum = k.attnum " +
                    "JOIN pg_attribute fa ON fa.attrelid = con.confrelid AND fa.attnum = fk.attnum " +
                    "WHERE con.contype = 'f' AND n.nspname = @db AND c.relname = @table ORDER BY con.conname, k.ord",
                _ =>
                    "SELECT fk.name, c.name, SCHEMA_NAME(rt.schema_id), rt.name, rc.name, " +
                    "fk.delete_referential_action_desc, fk.update_referential_action_desc " +
                    "FROM sys.foreign_keys fk " +
                    "JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id " +
                    "JOIN sys.objects ot ON ot.object_id = fk.parent_object_id " +
                    "JOIN sys.schemas s ON s.schema_id = ot.schema_id " +
                    "JOIN sys.columns c ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id " +
                    "JOIN sys.objects rt ON rt.object_id = fk.referenced_object_id " +
                    "JOIN sys.columns rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id " +
                    "WHERE s.name = @db AND ot.name = @table ORDER BY fk.name, fkc.constraint_column_id"
            };
            using var command = CreateCommand(sql);
            AddParameter(command, "@db", database);
            AddParameter(command, "@table", table);
            using var dbReader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await dbReader.ReadAsync(ct).ConfigureAwait(false))
            {
                string name = dbReader.IsDBNull(0) ? "" : Convert.ToString(dbReader.GetValue(0), CultureInfo.InvariantCulture) ?? "";
                if (name.Length == 0) continue;
                if (!map.TryGetValue(name, out var info))
                {
                    info = new DbForeignKeyInfo
                    {
                        Name = name,
                        ReferencedDatabase = dbReader.IsDBNull(2) ? "" : Convert.ToString(dbReader.GetValue(2), CultureInfo.InvariantCulture) ?? "",
                        ReferencedTable = dbReader.IsDBNull(3) ? "" : Convert.ToString(dbReader.GetValue(3), CultureInfo.InvariantCulture) ?? "",
                        OnDelete = dbReader.IsDBNull(5)
                            ? ""
                            : (Convert.ToString(dbReader.GetValue(5), CultureInfo.InvariantCulture) ?? "").Replace('_', ' '),
                        OnUpdate = dbReader.IsDBNull(6)
                            ? ""
                            : (Convert.ToString(dbReader.GetValue(6), CultureInfo.InvariantCulture) ?? "").Replace('_', ' ')
                    };
                    map[name] = info;
                    order.Add(name);
                }
                if (!dbReader.IsDBNull(1))
                    info.Columns.Add(Convert.ToString(dbReader.GetValue(1), CultureInfo.InvariantCulture) ?? "");
                if (!dbReader.IsDBNull(4))
                    info.ReferencedColumns.Add(Convert.ToString(dbReader.GetValue(4), CultureInfo.InvariantCulture) ?? "");
            }
            return order.Select(n => map[n]).ToList();
        }

        // ==================== DDL ====================

        public override async Task<string> GetTableDdlAsync(string database, string table, bool isView,
            CancellationToken ct = default)
        {
            switch (Kind)
            {
                case DbProviderKind.MySql:
                    {
                        string sql = (isView ? "SHOW CREATE VIEW " : "SHOW CREATE TABLE ") + Quote(database) + "." + Quote(table);
                        return await ShowCreateAsync(sql, ct).ConfigureAwait(false);
                    }
                case DbProviderKind.Sqlite:
                    {
                        using var cmd = CreateCommand(
                            "SELECT sql FROM " + Quote(database) + ".sqlite_master WHERE type IN ('table','view') AND name = @table");
                        AddParameter(cmd, "@table", table);
                        object? value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                        string text = DbValueFormatter.IsNull(value) ? "" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
                        if (text.Length == 0) return "";
                        return text.TrimEnd().EndsWith(";", StringComparison.Ordinal) ? text : text + ";";
                    }
                default:
                    return await BuildGenericTableDdlAsync(database, table, isView, ct).ConfigureAwait(false);
            }
        }

        public override async Task<List<DbSchemaSqlItem>> GetTableSchemaObjectsAsync(string database, string table,
            CancellationToken ct = default)
        {
            var list = new List<DbSchemaSqlItem>();
            if (Kind != DbProviderKind.Sqlite) return list;
            using var cmd = CreateCommand(
                "SELECT type, name, sql FROM " + Quote(database) +
                ".sqlite_master WHERE tbl_name = @table AND type IN ('table','index','trigger') " +
                "AND sql IS NOT NULL ORDER BY CASE type WHEN 'table' THEN 0 WHEN 'index' THEN 1 ELSE 2 END, name");
            AddParameter(cmd, "@table", table);
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                list.Add(new DbSchemaSqlItem
                {
                    Type = reader.IsDBNull(0) ? "" : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "",
                    Name = reader.IsDBNull(1) ? "" : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? "",
                    Sql = reader.IsDBNull(2) ? "" : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? ""
                });
            }
            return list;
        }

        public override async Task<string> GetDatabaseDdlAsync(string database, CancellationToken ct = default)
        {
            switch (Kind)
            {
                case DbProviderKind.MySql:
                    return await ShowCreateAsync("SHOW CREATE DATABASE " + Quote(database), ct).ConfigureAwait(false);
                case DbProviderKind.Sqlite:
                    {
                        string file = "";
                        try
                        {
                            using var cmd = CreateCommand("PRAGMA database_list");
                            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                            {
                                string name = reader.FieldCount > 1 && !reader.IsDBNull(1)
                                    ? Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? ""
                                    : "";
                                if (!string.Equals(name, database, StringComparison.OrdinalIgnoreCase)) continue;
                                file = reader.FieldCount > 2 && !reader.IsDBNull(2)
                                    ? Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? ""
                                    : "";
                                break;
                            }
                        }
                        catch { }
                        return "-- SQLite 数据库（单文件）：" + (file.Length == 0 ? "(内存库)" : file) + "\n-- 命名空间：" + database;
                    }
                case DbProviderKind.PostgreSql:
                    return "CREATE SCHEMA " + Quote(database) + ";";
                default:
                    return "CREATE SCHEMA " + Quote(database) + ";";
            }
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

        protected override async Task<string?> TryGetViewDefinitionAsync(string database, string table,
            CancellationToken ct)
        {
            try
            {
                if (Kind == DbProviderKind.PostgreSql)
                {
                    using var cmd = CreateCommand(
                        "SELECT pg_get_viewdef(format('%I.%I', @db, @table)::regclass, true)");
                    AddParameter(cmd, "@db", database);
                    AddParameter(cmd, "@table", table);
                    object? value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                    return DbValueFormatter.IsNull(value) ? null : DbValueFormatter.Format(value);
                }
                if (Kind == DbProviderKind.SqlServer)
                {
                    using var cmd = CreateCommand("SELECT OBJECT_DEFINITION(OBJECT_ID(@full))");
                    string full = "[" + database.Replace("]", "]]") + "].[" + table.Replace("]", "]]") + "]";
                    AddParameter(cmd, "@full", full);
                    object? value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                    return DbValueFormatter.IsNull(value) ? null : DbValueFormatter.Format(value);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                // 视图定义只是附加信息，读不到时退回通用说明
            }
            return null;
        }

        // ==================== 数据查询 / 执行 ====================

        public override async Task<DbQueryResult> QueryTableAsync(string database, string table,
            IReadOnlyList<string>? columns, string? where, string? orderBy, int page, int pageSize,
            CancellationToken ct = default)
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 5000);
            string sql = BuildTablePageSql(database, table, columns, where, orderBy, page, pageSize);
            using var cmd = CreateCommand(sql);
            return await ReadResultAsync(cmd, pageSize, ct).ConfigureAwait(false);
        }

        public override async Task<long> CountRowsAsync(string database, string table, string? where,
            CancellationToken ct = default)
        {
            string sql = "SELECT COUNT(*) FROM " + Quote(database) + "." + Quote(table) +
                         BuildWhereClause(where, nameof(where));
            using var cmd = CreateCommand(sql);
            object? value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (DbValueFormatter.IsNull(value)) return 0;
            return Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        public override async Task<long> StreamRowsAsync(string sql, Action<IReadOnlyList<string>> onColumns,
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

        protected override async Task<DbQueryResult> ExecuteStatementCoreAsync(string statement, int maxRows,
            CancellationToken ct)
        {
            using var cmd = CreateCommand(statement);
            if (ReturnsResultSet(statement))
                return await ReadResultAsync(cmd, maxRows, ct).ConfigureAwait(false);
            long affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return new DbQueryResult { AffectedRows = affected };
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

        // ==================== 事务 ====================

        public override Task BeginManualTransactionAsync(CancellationToken ct = default)
        {
            if (Disposed) throw new ObjectDisposedException(nameof(DbAdoSession));
            if (!SupportsTransactions) throw new NotSupportedException("当前数据库类型不支持事务");
            if (_manualTx != null) throw new InvalidOperationException("已有未提交的手动事务");
            _manualTx = Connection.BeginTransaction();
            return Task.CompletedTask;
        }

        public override async Task CommitManualTransactionAsync(CancellationToken ct = default)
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

        public override async Task RollbackManualTransactionAsync(CancellationToken ct = default)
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

        public override async Task<List<long>> ExecuteTransactionAsync(IReadOnlyList<string> statements,
            CancellationToken ct = default)
        {
            if (Disposed) throw new ObjectDisposedException(nameof(DbAdoSession));
            if (!SupportsTransactions) throw new NotSupportedException("当前数据库类型不支持事务");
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

        /// <summary>
        /// SQLite 重建表：在事务内执行全部语句，并在事务外关闭/恢复外键检查（PRAGMA foreign_keys 不能在事务中生效），
        /// 同时保留 sqlite_sequence 自增值并在提交前做外键一致性校验。
        /// </summary>
        public override async Task ExecuteTableDdlAsync(DbDdlBuildResult build, CancellationToken ct = default)
        {
            if (Kind != DbProviderKind.Sqlite || build.Statements.Count == 0)
            {
                await base.ExecuteTableDdlAsync(build, ct).ConfigureAwait(false);
                return;
            }
            if (!build.Success) throw new InvalidOperationException(build.Error);
            if (Disposed) throw new ObjectDisposedException(nameof(DbAdoSession));
            if (ReadOnly) throw new InvalidOperationException("当前连接为只读连接，禁止修改表结构");
            if (!IsOpen) throw new InvalidOperationException("连接已断开，无法修改表结构");
            if (_manualTx != null) throw new InvalidOperationException("请先提交或回滚当前手动事务");

            string db = string.IsNullOrWhiteSpace(build.SqliteDatabase) ? "main" : build.SqliteDatabase;
            string table = build.SqliteTable;

            bool fkWasOn = false;
            try
            {
                using var fkCmd = CreateCommand("PRAGMA foreign_keys");
                object? fkValue = await fkCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                fkWasOn = fkValue != null && fkValue is not DBNull &&
                          Convert.ToInt64(fkValue, CultureInfo.InvariantCulture) != 0;
            }
            catch (OperationCanceledException) { throw; }
            catch { /* 读取失败按关闭处理，不阻断重建 */ }

            long? oldSeq = null;
            if (build.SqliteAutoIncrement)
            {
                try
                {
                    using var seqCmd = CreateCommand(
                        "SELECT seq FROM " + Quote(db) + ".sqlite_sequence WHERE name = @t");
                    AddParameter(seqCmd, "@t", table);
                    object? value = await seqCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                    if (value != null && value is not DBNull &&
                        long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
                            System.Globalization.NumberStyles.Integer, CultureInfo.InvariantCulture, out long seq))
                        oldSeq = seq;
                }
                catch (OperationCanceledException) { throw; }
                catch { /* 旧表没有 sqlite_sequence 记录 */ }
            }

            try
            {
                if (fkWasOn)
                {
                    using var offCmd = CreateCommand("PRAGMA foreign_keys = OFF");
                    await offCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
                using DbTransaction tx = Connection.BeginTransaction();
                try
                {
                    foreach (string statement in build.Statements)
                    {
                        ct.ThrowIfCancellationRequested();
                        using var cmd = CreateCommand(statement);
                        cmd.Transaction = tx;
                        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }

                    if (oldSeq.HasValue && build.SqliteAutoIncrement)
                    {
                        long? currentSeq = null;
                        using (var checkCmd = CreateCommand(
                                   "SELECT seq FROM " + Quote(db) + ".sqlite_sequence WHERE name = @t"))
                        {
                            checkCmd.Transaction = tx;
                            AddParameter(checkCmd, "@t", table);
                            object? value = await checkCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                            if (value != null && value is not DBNull &&
                                long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
                                    System.Globalization.NumberStyles.Integer, CultureInfo.InvariantCulture, out long cur))
                                currentSeq = cur;
                        }
                        if (!currentSeq.HasValue)
                        {
                            using var ins = CreateCommand(
                                "INSERT INTO " + Quote(db) + ".sqlite_sequence (name, seq) VALUES (@t, @s)");
                            ins.Transaction = tx;
                            AddParameter(ins, "@t", table);
                            AddParameter(ins, "@s", oldSeq.Value);
                            await ins.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                        }
                        else if (currentSeq.Value < oldSeq.Value)
                        {
                            using var upd = CreateCommand(
                                "UPDATE " + Quote(db) + ".sqlite_sequence SET seq = @s WHERE name = @t");
                            upd.Transaction = tx;
                            AddParameter(upd, "@t", table);
                            AddParameter(upd, "@s", oldSeq.Value);
                            await upd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                        }
                    }

                    bool fkViolation = false;
                    string badTable = table;
                    string badRow = "";
                    using (var chkCmd = CreateCommand(
                               "PRAGMA " + Quote(db) + ".foreign_key_check(" + Quote(table) + ")"))
                    {
                        chkCmd.Transaction = tx;
                        using var reader = await chkCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                        if (await reader.ReadAsync(ct).ConfigureAwait(false))
                        {
                            fkViolation = true;
                            if (reader.FieldCount > 0 && !reader.IsDBNull(0))
                                badTable = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? table;
                            if (reader.FieldCount > 2 && !reader.IsDBNull(2))
                                badRow = Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? "";
                        }
                    }
                    if (fkViolation)
                        throw new InvalidOperationException(
                            $"重建后外键一致性检查未通过（表 {badTable}，rowid={badRow}），已回滚本次修改");

                    await tx.CommitAsync(ct).ConfigureAwait(false);
                }
                catch
                {
                    try { await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
                    throw;
                }
            }
            finally
            {
                if (fkWasOn)
                {
                    try
                    {
                        using var onCmd = CreateCommand("PRAGMA foreign_keys = ON");
                        await onCmd.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    catch { /* 恢复失败不影响本次已提交结果 */ }
                }
            }
        }

        // ==================== 释放 ====================

        protected override async ValueTask DisposeCoreAsync()
        {
            var manualTx = _manualTx;
            _manualTx = null;
            if (manualTx != null)
            {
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
