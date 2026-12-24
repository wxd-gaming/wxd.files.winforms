using System;
using System.Collections.Generic;

namespace wxd.files.winforms
{
    /// <summary>内置数据库类型。连接档案的 ProviderId 与这里的 ProviderId 对应。</summary>
    internal enum DbProviderKind
    {
        MySql,
        Sqlite,
        PostgreSql,
        SqlServer,
        HBase
    }

    internal enum DbIdentifierQuoteStyle
    {
        Backtick,
        DoubleQuote,
        Bracket
    }

    /// <summary>数据库类型的界面/连接/能力元数据。</summary>
    internal sealed class DbProviderDefinition
    {
        public DbProviderKind Kind { get; init; }
        public string ProviderId { get; init; } = "mysql";
        public string DisplayName { get; init; } = "MySQL / MariaDB";
        public string ShortName { get; init; } = "MySQL";
        public string DriverId { get; init; } = "mysql";
        public string DriverLabel { get; init; } = "";
        public int DefaultPort { get; init; }
        public string DefaultUser { get; init; } = "";
        public string DefaultDatabase { get; init; } = "";
        public string DefaultSslMode { get; init; } = "Preferred";
        public string UrlScheme { get; init; } = "mysql";
        public string UrlExample { get; init; } = "mysql://user:password@host:3306/database";
        public string DatabaseLabel { get; init; } = "数据库";
        public string DatabasePlaceholder { get; init; } = "可选";
        public string UrlParametersPlaceholder { get; init; } = "charset=utf8mb4";
        public string UrlParametersHint { get; init; } = "";
        public string DriverHint { get; init; } = "";
        public string ConnectionHint { get; init; } = "";
        public bool NeedsServer { get; init; } = true;
        public bool NeedsCredentials { get; init; } = true;
        public bool NeedsDatabase { get; init; }
        public bool IsFileDatabase { get; init; }
        public bool SupportsSsl { get; init; } = true;
        public DbIdentifierQuoteStyle QuoteStyle { get; init; } = DbIdentifierQuoteStyle.Backtick;
        public DbSqlDialect Dialect { get; init; } = DbSqlDialect.MySql;

        // ===== 能力开关：MySQL 完整支持；其它数据库按已实现范围开放 =====
        public bool SupportsSql { get; init; } = true;
        public bool SupportsTableEditing { get; init; } = true;
        public bool SupportsTableDesign { get; init; }
        /// <summary>能否在界面里把视图定义改写为 CREATE OR REPLACE VIEW（目前仅 MySQL/MariaDB 语法可用）。</summary>
        public bool SupportsViewSourceEdit { get; init; }
        public bool SupportsUsers { get; init; }
        public bool SupportsProcessList { get; init; }
        public bool SupportsBackup { get; init; }
        public bool SupportsOpsObjects { get; init; }
        public bool SupportsImport { get; init; }
        public bool SupportsDump { get; init; }
        public bool SupportsCharsetOptions { get; init; }
        public bool SupportsCreateNamespace { get; init; } = true;
        public bool SupportsDropNamespace { get; init; } = true;
        public bool SupportsServerStatus { get; init; } = true;
        public bool SupportsQueryBuilder { get; init; } = true;
        public bool SupportsTransactions { get; init; } = true;

        public string DriverDisplay => DriverLabel.Length == 0
            ? (DriverId.Length == 0 ? "无需驱动" : DriverId)
            : DriverLabel;
    }

    /// <summary>数据库类型注册表与当前连接标识符引用规则。</summary>
    internal static class DbProviderCatalog
    {
        public static readonly DbProviderDefinition MySql = new()
        {
            Kind = DbProviderKind.MySql,
            ProviderId = "mysql",
            DisplayName = "MySQL / MariaDB",
            ShortName = "MySQL",
            DriverId = "mysql",
            DriverLabel = "MySqlConnector 2.3.7",
            DefaultPort = 3306,
            DefaultUser = "root",
            DefaultDatabase = "",
            DefaultSslMode = "Preferred",
            UrlScheme = "mysql",
            UrlExample = "mysql://user:password@host:3306/database",
            DatabaseLabel = "数据库",
            DatabasePlaceholder = "可选",
            UrlParametersPlaceholder = "charset=utf8mb4",
            UrlParametersHint = "多个参数用 & 连接，例如 charset=utf8mb4&connect_timeout=10；Allow Load Local Infile、Default Command Timeout、Pooling 不允许被覆盖。",
            ConnectionHint = "MySQL 连接：主机 / 端口 / 用户名 / 密码 / 数据库。",
            QuoteStyle = DbIdentifierQuoteStyle.Backtick,
            Dialect = DbSqlDialect.MySql,
            SupportsTableDesign = true,
            SupportsViewSourceEdit = true,
            SupportsUsers = true,
            SupportsProcessList = true,
            SupportsBackup = true,
            SupportsOpsObjects = true,
            SupportsImport = true,
            SupportsDump = true,
            SupportsCharsetOptions = true
        };

        public static readonly DbProviderDefinition Sqlite = new()
        {
            Kind = DbProviderKind.Sqlite,
            ProviderId = "sqlite",
            DisplayName = "SQLite",
            ShortName = "SQLite",
            DriverId = "sqlite",
            DriverLabel = "Microsoft.Data.Sqlite 8.0.10 + SQLitePCLRaw 2.1.6",
            DefaultPort = 0,
            DefaultUser = "",
            DefaultDatabase = "",
            DefaultSslMode = "",
            UrlScheme = "sqlite",
            UrlExample = "sqlite:///C:/data/app.db 或 :memory:",
            DatabaseLabel = "数据库文件",
            DatabasePlaceholder = "C:\\data\\app.db 或 :memory:",
            UrlParametersPlaceholder = "Cache=Shared",
            UrlParametersHint = "SQLite 追加连接参数用 & 分隔，例如 Cache=Shared&Foreign Keys=True；Data Source、Mode、Pooling 不允许被覆盖。",
            ConnectionHint = "SQLite 单文件数据库：填写 .db 文件路径，或 :memory: 创建内存库；写操作需要文件可写。",
            NeedsServer = false,
            NeedsCredentials = false,
            NeedsDatabase = true,
            IsFileDatabase = true,
            SupportsSsl = false,
            QuoteStyle = DbIdentifierQuoteStyle.DoubleQuote,
            Dialect = DbSqlDialect.Sqlite,
            SupportsTableEditing = true,
            SupportsTableDesign = true,
            SupportsCreateNamespace = false,
            SupportsDropNamespace = false,
            SupportsCharsetOptions = false,
            SupportsServerStatus = false,
            SupportsDump = false,
            SupportsImport = false
        };

        public static readonly DbProviderDefinition PostgreSql = new()
        {
            Kind = DbProviderKind.PostgreSql,
            ProviderId = "postgresql",
            DisplayName = "PostgreSQL",
            ShortName = "PostgreSQL",
            DriverId = "postgresql",
            DriverLabel = "Npgsql 8.0.5",
            DefaultPort = 5432,
            DefaultUser = "postgres",
            DefaultDatabase = "postgres",
            DefaultSslMode = "Preferred",
            UrlScheme = "postgresql",
            UrlExample = "postgresql://user:password@host:5432/database",
            DatabaseLabel = "数据库",
            DatabasePlaceholder = "postgres",
            UrlParametersPlaceholder = "Search Path=public",
            UrlParametersHint = "追加 Npgsql 连接参数用 & 分隔，例如 Application Name=wxd；Host、Port、Database、Username、Password、Pooling、Timeout 不允许被覆盖。",
            ConnectionHint = "PostgreSQL 连接：对象树把当前数据库中的模式（Schema）当作命名空间列出。",
            QuoteStyle = DbIdentifierQuoteStyle.DoubleQuote,
            Dialect = DbSqlDialect.PostgreSql,
            SupportsTableEditing = true,
            SupportsTableDesign = true,
            SupportsCreateNamespace = true,
            SupportsDropNamespace = true,
            SupportsCharsetOptions = false,
            SupportsServerStatus = true,
            SupportsDump = false,
            SupportsImport = false
        };

        public static readonly DbProviderDefinition SqlServer = new()
        {
            Kind = DbProviderKind.SqlServer,
            ProviderId = "sqlserver",
            DisplayName = "SQL Server",
            ShortName = "SQL Server",
            DriverId = "sqlserver",
            DriverLabel = "System.Data.SqlClient 4.9.0",
            DefaultPort = 1433,
            DefaultUser = "sa",
            DefaultDatabase = "master",
            DefaultSslMode = "Preferred",
            UrlScheme = "sqlserver",
            UrlExample = "sqlserver://user:password@host:1433/database",
            DatabaseLabel = "数据库",
            DatabasePlaceholder = "master",
            UrlParametersPlaceholder = "Application Name=wxd",
            UrlParametersHint = "追加 SqlClient 连接参数用 & 分隔，例如 Application Name=wxd；Data Source、Initial Catalog、User ID、Password、Pooling、Connect Timeout 不允许被覆盖。",
            ConnectionHint = "SQL Server 连接：对象树把当前数据库中的架构（Schema，如 dbo）当作命名空间列出。",
            QuoteStyle = DbIdentifierQuoteStyle.Bracket,
            Dialect = DbSqlDialect.SqlServer,
            SupportsTableEditing = true,
            SupportsTableDesign = true,
            SupportsCreateNamespace = true,
            SupportsDropNamespace = true,
            SupportsCharsetOptions = false,
            SupportsServerStatus = true,
            SupportsDump = false,
            SupportsImport = false
        };

        public static readonly DbProviderDefinition HBase = new()
        {
            Kind = DbProviderKind.HBase,
            ProviderId = "hbase",
            DisplayName = "HBase（REST 网关）",
            ShortName = "HBase",
            DriverId = "",
            DriverLabel = "内置 HBase REST 客户端",
            DefaultPort = 8080,
            DefaultUser = "",
            DefaultDatabase = "default",
            DefaultSslMode = "",
            UrlScheme = "hbase",
            UrlExample = "hbase://host:8080",
            DatabaseLabel = "命名空间",
            DatabasePlaceholder = "default",
            UrlParametersPlaceholder = "",
            UrlParametersHint = "HBase 通过 REST 网关（hbase rest start，默认端口 8080）连接，不需要 SQL 驱动。",
            ConnectionHint = "HBase 为列族 NoSQL 数据库：对象树按命名空间 → 表 → 列族展示，表数据页通过 REST Scanner 读取；不支持 SQL 语句。",
            NeedsServer = true,
            NeedsCredentials = false,
            NeedsDatabase = false,
            SupportsSsl = false,
            QuoteStyle = DbIdentifierQuoteStyle.DoubleQuote,
            Dialect = DbSqlDialect.MySql,
            SupportsSql = false,
            SupportsTableEditing = false,
            SupportsTableDesign = false,
            SupportsUsers = false,
            SupportsProcessList = false,
            SupportsBackup = false,
            SupportsOpsObjects = false,
            SupportsImport = false,
            SupportsDump = false,
            SupportsCharsetOptions = false,
            SupportsCreateNamespace = false,
            SupportsDropNamespace = false,
            SupportsServerStatus = false,
            SupportsQueryBuilder = false,
            SupportsTransactions = false
        };

        public static IReadOnlyList<DbProviderDefinition> All { get; } = new[]
        {
            MySql, Sqlite, PostgreSql, SqlServer, HBase
        };

        public static DbProviderDefinition ByKind(DbProviderKind kind) => kind switch
        {
            DbProviderKind.Sqlite => Sqlite,
            DbProviderKind.PostgreSql => PostgreSql,
            DbProviderKind.SqlServer => SqlServer,
            DbProviderKind.HBase => HBase,
            _ => MySql
        };

        /// <summary>按连接档案/数据库类型标识取定义（兼容常见别名）；无法识别时回退 MySQL。</summary>
        public static DbProviderDefinition Get(string? providerId)
        {
            string id = (providerId ?? "").Trim().ToLowerInvariant();
            return id switch
            {
                "" or "mysql" or "mariadb" => MySql,
                "sqlite" or "sqlite3" => Sqlite,
                "postgresql" or "postgres" or "pgsql" or "pg" => PostgreSql,
                "sqlserver" or "mssql" or "sqlserver2019" or "sqlserver2022" => SqlServer,
                "hbase" or "apachehbase" => HBase,
                _ => MySql
            };
        }

        public static DbProviderKind ParseKind(string? providerId) => Get(providerId).Kind;

        public static IEnumerable<DbProviderDefinition> SqlProviders
        {
            get
            {
                foreach (var p in All)
                    if (p.SupportsSql) yield return p;
            }
        }
    }

    /// <summary>
    /// 当前活动连接的标识符引用/字符串转义规则；界面层构建 SQL 时统一经 DbValueFormatter 使用。
    /// 默认 MySQL（反引号），连接其它数据库时由宿主切换。
    /// </summary>
    internal static class DbIdentifierQuoting
    {
        public static DbProviderKind Kind { get; set; } = DbProviderKind.MySql;

        public static DbIdentifierQuoteStyle Style => DbProviderCatalog.ByKind(Kind).QuoteStyle;

        public static void SetProvider(DbProviderDefinition? provider)
        {
            Kind = provider?.Kind ?? DbProviderKind.MySql;
        }

        public static string Quote(string identifier, DbIdentifierQuoteStyle style)
        {
            if (identifier == null) throw new ArgumentNullException(nameof(identifier));
            return style switch
            {
                DbIdentifierQuoteStyle.Bracket => "[" + identifier.Replace("]", "]]") + "]",
                DbIdentifierQuoteStyle.DoubleQuote => "\"" + identifier.Replace("\"", "\"\"") + "\"",
                _ => "`" + identifier.Replace("`", "``") + "`"
            };
        }

        public static string Quote(string identifier) => Quote(identifier, Style);

        /// <summary>MySQL 默认启用反斜杠转义；其它数据库（PostgreSQL/SQLite/SQL Server）只用双写单引号。</summary>
        public static string EscapeString(string? text, DbProviderKind kind)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string s = text!.Replace("'", "''");
            if (kind == DbProviderKind.MySql) s = s.Replace("\\", "\\\\");
            return s;
        }

        public static string EscapeString(string? text) => EscapeString(text, Kind);
    }
}
