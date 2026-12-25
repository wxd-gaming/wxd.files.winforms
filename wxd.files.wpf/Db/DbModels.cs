using System;
using System.Collections.Generic;
using System.Globalization;

namespace wxd.files.winforms
{
    /// <summary>数据库连接档案。密码只存 DPAPI 密文，不存明文。</summary>
    internal sealed class DbConnectionProfile
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public string ProviderId { get; set; } = "mysql";
        public string Host { get; set; } = "localhost";
        public int Port { get; set; } = 3306;
        public string Database { get; set; } = "";
        public string Username { get; set; } = "root";
        public string PasswordCipher { get; set; } = "";
        public string SslMode { get; set; } = "Preferred";
        public int ConnectTimeoutSeconds { get; set; } = 15;
        /// <summary>归属分组路径，层级用 ':' 分隔（如 "傲视天雄:内网:北方"）；空串表示未分组。</summary>
        public string Group { get; set; } = "";
        /// <summary>追加到连接串的 URL 参数，形如 charset=utf8mb4&amp;connect_timeout=10。</summary>
        public string UrlParameters { get; set; } = "";
        public string Remark { get; set; } = "";
        /// <summary>连接树里置顶显示。</summary>
        public bool Pinned { get; set; }
        /// <summary>只读连接：会话层拦截所有写语句（SELECT/SHOW/EXPLAIN 等只读语句放行）。</summary>
        public bool ReadOnly { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime UpdatedAt { get; set; } = DateTime.Now;

        public string DisplayEndpoint
        {
            get
            {
                var provider = DbProviderCatalog.Get(ProviderId);
                if (provider.Kind == DbProviderKind.Sqlite)
                {
                    string file = (Database ?? "").Trim();
                    return file.Length == 0 ? "(未指定数据库文件)" : file;
                }
                string host = string.IsNullOrWhiteSpace(Host) ? "localhost" : Host.Trim();
                int port = Port > 0 && Port <= 65535 ? Port : provider.DefaultPort;
                string db = (Database ?? "").Trim();
                return db.Length == 0 ? $"{host}:{port}" : $"{host}:{port}/{db}";
            }
        }

        /// <summary>
        /// 把用户填的分组串规整成 "A:B:C"：全角冒号按半角算，逐层去首尾空白，丢弃空层级。
        /// 写法与 Redis 键一致（傲视天雄:内网:备份），树里按层级逐级展开。
        /// </summary>
        public static string NormalizeGroup(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string[] parts = raw.Replace('：', ':').Split(':');
            var kept = new List<string>(parts.Length);
            foreach (string part in parts)
            {
                string trimmed = part.Trim();
                if (trimmed.Length > 0) kept.Add(trimmed);
            }
            return string.Join(":", kept);
        }

        /// <summary>分组层级数组；未分组返回空数组。</summary>
        public static string[] GroupSegments(string? raw)
        {
            string normalized = NormalizeGroup(raw);
            return normalized.Length == 0 ? Array.Empty<string>() : normalized.Split(':');
        }
    }

    internal sealed class DbResultColumn
    {
        public string Name { get; set; } = "";
        public string DataType { get; set; } = "";
    }

    internal sealed class DbQueryResult
    {
        public List<DbResultColumn> Columns { get; set; } = new();
        public List<object?[]> Rows { get; set; } = new();
        public long AffectedRows { get; set; }
        public bool Truncated { get; set; }
        public bool HasResultSet => Columns.Count > 0;
    }

    internal sealed class DbStatementResult
    {
        public string Sql { get; set; } = "";
        public DbQueryResult Result { get; set; } = new();
        /// <summary>语句类型（首个关键字大写，如 SELECT/UPDATE）；识别不出时为空串。</summary>
        public string StatementType { get; set; } = "";
        public TimeSpan Elapsed { get; set; }
        /// <summary>执行失败时的错误文本；成功为空串。</summary>
        public string Error { get; set; } = "";
    }

    internal sealed class DbExecutionResult
    {
        public List<DbStatementResult> Statements { get; set; } = new();
        public TimeSpan Elapsed { get; set; }
    }

    internal sealed class DbTableInfo
    {
        public string Name { get; set; } = "";
        public string TableType { get; set; } = "BASE TABLE";
        public string Engine { get; set; } = "";
        public long RowsEstimate { get; set; }
        public string Comment { get; set; } = "";
        /// <summary>表级字符集；视图为空。</summary>
        public string Charset { get; set; } = "";
        public string Collation { get; set; } = "";
        public long DataBytes { get; set; }
        public long IndexBytes { get; set; }
        /// <summary>可回收的碎片空间（DATA_FREE）。</summary>
        public long FreeBytes { get; set; }
        public long TotalBytes => DataBytes + IndexBytes;
        public DateTime? CreateTime { get; set; }
        /// <summary>最后更新时间；InnoDB 未记录时为空。</summary>
        public DateTime? UpdateTime { get; set; }
        public bool IsView => TableType.Contains("VIEW", StringComparison.OrdinalIgnoreCase);
    }

    internal sealed class DbColumnInfo
    {
        public string Name { get; set; } = "";
        public string ColumnType { get; set; } = "";
        public bool AllowNull { get; set; }
        public string Key { get; set; } = "";
        public bool HasDefault { get; set; }
        public string DefaultValue { get; set; } = "";
        public string Extra { get; set; } = "";
        public string Comment { get; set; } = "";
        /// <summary>SQL Server 默认值约束名；其它数据库为空。</summary>
        public string DefaultConstraintName { get; set; } = "";
        /// <summary>SQLite 建表 SQL 中显式写了 AUTOINCREMENT（区别于 INTEGER PRIMARY KEY 的隐式自增）。</summary>
        public bool AutoIncrementExplicit { get; set; }

        public bool IsPrimaryKey => string.Equals(Key, "PRI", StringComparison.OrdinalIgnoreCase);
        public bool IsAutoIncrement => (Extra ?? "").IndexOf("auto_increment", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    internal sealed class DbIndexInfo
    {
        public string Name { get; set; } = "";
        public bool Unique { get; set; }
        public bool Primary { get; set; }
        public string IndexType { get; set; } = "";
        public List<string> Columns { get; set; } = new();
        public string ColumnsText => string.Join(", ", Columns);
        /// <summary>由约束生成的索引对应的约束名（PostgreSQL / SQL Server）；普通索引为空。</summary>
        public string ConstraintName { get; set; } = "";
        /// <summary>SQLite 自动索引（UNIQUE 约束对应的 sqlite_autoindex_*），不可直接 DROP/CREATE。</summary>
        public bool AutoCreated { get; set; }
    }

    /// <summary>sqlite_master 里与某张表关联的建表/索引/触发器 SQL。</summary>
    internal sealed class DbSchemaSqlItem
    {
        public string Type { get; set; } = "";
        public string Name { get; set; } = "";
        public string Sql { get; set; } = "";
    }

    /// <summary>表的一个外键：本表列 → 引用库.引用表(引用列)，含级联动作。</summary>
    internal sealed class DbForeignKeyInfo
    {
        public string Name { get; set; } = "";
        public List<string> Columns { get; set; } = new();
        public string ColumnsText => string.Join(", ", Columns);
        public string ReferencedDatabase { get; set; } = "";
        public string ReferencedTable { get; set; } = "";
        public List<string> ReferencedColumns { get; set; } = new();
        public string ReferencedColumnsText => string.Join(", ", ReferencedColumns);
        public string OnDelete { get; set; } = "";
        public string OnUpdate { get; set; } = "";
    }

    /// <summary>服务端连接与线程状态：当前连接数、历史峰值与配置上限。</summary>
    internal sealed class DbServerStatus
    {
        public long ThreadsConnected { get; set; }
        public long ThreadsRunning { get; set; }
        public long MaxUsedConnections { get; set; }
        /// <summary>max_connections：服务端连接上限。</summary>
        public long MaxConnections { get; set; }
        /// <summary>max_user_connections：单用户连接上限，0 表示不限制。</summary>
        public long MaxUserConnections { get; set; }
        public long UptimeSeconds { get; set; }
        public long AbortedConnects { get; set; }
    }

    /// <summary>单个数据库的预估大小与基础信息（information_schema 聚合值）。</summary>
    internal sealed class DbDatabaseInfo
    {
        public string Name { get; set; } = "";
        public string Charset { get; set; } = "";
        public string Collation { get; set; } = "";
        public long TableCount { get; set; }
        public long ViewCount { get; set; }
        public long DataBytes { get; set; }
        public long IndexBytes { get; set; }
        /// <summary>可回收的碎片空间（DATA_FREE）。</summary>
        public long FreeBytes { get; set; }
        public long TotalBytes => DataBytes + IndexBytes;
    }

    /// <summary>原样写进 SQL 的表达式（如 CURRENT_TIMESTAMP），不加引号。</summary>
    internal sealed class DbRawSqlLiteral
    {
        public DbRawSqlLiteral(string text) { Text = text ?? ""; }
        public string Text { get; }
    }

    /// <summary>服务端字符集及其默认排序规则。</summary>
    internal sealed class DbCharsetInfo
    {
        public string Name { get; set; } = "";
        public string DefaultCollation { get; set; } = "";
    }

    /// <summary>服务端排序规则及其所属字符集。</summary>
    internal sealed class DbCollationInfo
    {
        public string Charset { get; set; } = "";
        public string Name { get; set; } = "";
    }

    internal sealed class DbQueryException : Exception
    {
        public DbQueryException(string message, Exception inner) : base(message, inner) { }

        /// <summary>已执行过的语句（含失败的那条，其 Error 非空），失败之前的语句都排在前面。</summary>
        public DbExecutionResult? Partial { get; internal set; }
        /// <summary>失败语句在脚本里的序号（0 基）；未知时为 -1。</summary>
        public int FailedIndex { get; internal set; } = -1;
    }

    /// <summary>结果网格/导出的统一值格式化：NULL 单独识别，避免和空串混淆。</summary>
    internal static class DbValueFormatter
    {
        public static bool IsNull(object? value) => value == null || value is DBNull;

        public static string Format(object? value)
        {
            if (IsNull(value)) return "NULL";
            switch (value)
            {
                case string s:
                    return s;
                case byte[] bytes:
                    {
                        int n = Math.Min(bytes.Length, 16);
                        string hex = Convert.ToHexString(bytes, 0, n);
                        return bytes.Length <= 16
                            ? $"0x{hex}"
                            : $"0x{hex}… ({bytes.Length:N0} 字节)";
                    }
                case DateTime dt:
                    return dt.TimeOfDay == TimeSpan.Zero
                        ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        : dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                case DateTimeOffset dto:
                    return dto.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
                case TimeSpan ts:
                    return ts.ToString();
                case bool b:
                    return b ? "True" : "False";
                case float f:
                    return f.ToString("G", CultureInfo.InvariantCulture);
                case double d:
                    return d.ToString("G", CultureInfo.InvariantCulture);
                case decimal m:
                    return m.ToString(CultureInfo.InvariantCulture);
                case Guid g:
                    return g.ToString();
                case DbRawSqlLiteral raw:
                    return raw.Text;
                default:
                    return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            }
        }

        public static string QuoteIdentifier(string identifier)
            => DbIdentifierQuoting.Quote(identifier);

        /// <summary>字符串字面量转义（反斜杠与单引号），供 INSERT 导出与 DML 拼装复用。</summary>
        public static string EscapeSqlString(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return DbIdentifierQuoting.EscapeString(text);
        }

        /// <summary>值 → 可直接写进 SQL 的字面量；NULL 输出 NULL，数字不加引号。</summary>
        public static string ToSqlLiteral(object? value)
        {
            if (IsNull(value)) return "NULL";
            switch (value)
            {
                case bool b:
                    return b ? "TRUE" : "FALSE";
                case byte or sbyte or short or ushort or int or uint or long or ulong:
                    return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0";
                case float f:
                    return f.ToString("R", CultureInfo.InvariantCulture);
                case double d:
                    return d.ToString("R", CultureInfo.InvariantCulture);
                case decimal m:
                    return m.ToString(CultureInfo.InvariantCulture);
                case byte[] bytes:
                    return "0x" + Convert.ToHexString(bytes);
                case DateTime dt:
                    return "'" + dt.ToString(dt.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss",
                        CultureInfo.InvariantCulture) + "'";
                case DateTimeOffset dto:
                    return "'" + dto.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture) + "'";
                case TimeSpan ts:
                    return "'" + EscapeSqlString(ts.ToString()) + "'";
                case DbRawSqlLiteral raw:
                    return raw.Text;
                default:
                    return "'" + EscapeSqlString(Format(value)) + "'";
            }
        }
    }
}
