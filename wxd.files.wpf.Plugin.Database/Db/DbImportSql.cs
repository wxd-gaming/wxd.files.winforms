using System.Collections.Generic;
using System.Text;

namespace wxd.files.winforms
{
    /// <summary>
    /// 导入（CSV / Excel → 表）的 SQL 拼装：只生成 INSERT，列名与库表名一律反引号转义，
    /// 单元格按字面量写入，空单元格按选项写 NULL。纯逻辑，不碰连接，方便单测。
    /// </summary>
    internal static class DbImportSql
    {
        /// <summary>单条 INSERT 的列数/行数上限：多值 INSERT 太大时 MySQL 会撞 max_allowed_packet。</summary>
        public const int RowsPerStatement = 200;

        /// <summary>单条语句字符数上限；超过就先收尾当前语句再开下一条。</summary>
        public const int MaxStatementChars = 900_000;

        /// <summary>库表名 + 列清单的前缀，末尾已带 "VALUES\n"，后面直接接 "(...)" 行。</summary>
        public static string BuildInsertHead(string database, string table, IReadOnlyList<string> columns)
        {
            var sb = new StringBuilder();
            sb.Append("INSERT INTO ")
                .Append(DbValueFormatter.QuoteIdentifier(database)).Append('.')
                .Append(DbValueFormatter.QuoteIdentifier(table)).Append(" (");
            for (int i = 0; i < columns.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(DbValueFormatter.QuoteIdentifier(columns[i]));
            }
            sb.Append(") VALUES\n");
            return sb.ToString();
        }

        /// <summary>追加一行 "(v1, v2, ...)"；前面已有行时先补 ",\n"。</summary>
        public static void AppendRow(StringBuilder sb, string[] row, IReadOnlyList<int> sourceIndexes,
            bool emptyAsNull, bool leadingComma)
        {
            if (leadingComma) sb.Append(",\n");
            sb.Append('(');
            for (int i = 0; i < sourceIndexes.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                int index = sourceIndexes[i];
                string cell = index >= 0 && index < row.Length ? row[index] ?? "" : "";
                sb.Append(ToLiteral(cell, emptyAsNull));
            }
            sb.Append(')');
        }

        /// <summary>单元格 → SQL 字面量；空串按选项写 NULL，否则按字符串字面量转义。</summary>
        public static string ToLiteral(string? cell, bool emptyAsNull)
        {
            string text = cell ?? "";
            if (text.Length == 0 && emptyAsNull) return "NULL";
            return DbValueFormatter.ToSqlLiteral(text);
        }

        /// <summary>映射里目标列是否重复（重复会让 INSERT 直接报错，提前拦下更好）。</summary>
        public static bool HasDuplicateTarget(IReadOnlyList<string> columns)
        {
            var seen = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            foreach (string column in columns)
                if (!seen.Add(column)) return true;
            return false;
        }
    }
}
