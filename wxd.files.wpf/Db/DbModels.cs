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
        /// <summary>连接树里的标识色（#RRGGBB）；空串表示用主题默认色。</summary>
        public string Color { get; set; } = "";
        /// <summary>追加到连接串的 URL 参数，形如 charset=utf8mb4&amp;connect_timeout=10。</summary>
        public string UrlParameters { get; set; } = "";
        public string Remark { get; set; } = "";
        /// <summary>连接树里置顶显示。</summary>
        public bool Pinned { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime UpdatedAt { get; set; } = DateTime.Now;

        public string DisplayEndpoint
        {
            get
            {
                string host = string.IsNullOrWhiteSpace(Host) ? "localhost" : Host.Trim();
                string db = (Database ?? "").Trim();
                return db.Length == 0 ? $"{host}:{Port}" : $"{host}:{Port}/{db}";
            }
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
                default:
                    return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            }
        }

        public static string QuoteIdentifier(string identifier)
        {
            if (identifier == null) throw new ArgumentNullException(nameof(identifier));
            return "`" + identifier.Replace("`", "``") + "`";
        }

        /// <summary>字符串字面量转义（反斜杠与单引号），供 INSERT 导出与 DML 拼装复用。</summary>
        public static string EscapeSqlString(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text!.Replace("\\", "\\\\").Replace("'", "''");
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
                default:
                    return "'" + EscapeSqlString(Format(value)) + "'";
            }
        }
    }
}
