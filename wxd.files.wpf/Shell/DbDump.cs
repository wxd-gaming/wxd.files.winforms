using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    internal enum DbDumpFormat
    {
        Sql,
        Csv,
        Json,
        Excel
    }

    internal enum DbDumpContent
    {
        Structure,
        Data,
        StructureAndData
    }

    internal sealed class DbDumpTable
    {
        public string Name { get; set; } = "";
        public bool IsView { get; set; }
    }

    internal sealed class DbDumpRequest
    {
        public string Database { get; set; } = "";
        public List<DbDumpTable> Tables { get; } = new();
        public DbDumpContent Content { get; set; } = DbDumpContent.StructureAndData;
        public DbDumpFormat Format { get; set; } = DbDumpFormat.Sql;
        /// <summary>SQL 为目标文件路径；其余格式为存放每表一个文件的文件夹。</summary>
        public string Target { get; set; } = "";
    }

    internal sealed class DbDumpResult
    {
        public int Tables { get; set; }
        public long Rows { get; set; }
        public List<string> Files { get; } = new();
    }

    /// <summary>库 / 表导出：SQL 合并成一个文件，CSV / JSON / Excel 每表一个文件。</summary>
    internal static class DbDump
    {
        private const int InsertBatch = 500;
        private const int MaxInsertBytes = 1 << 20;

        public static string ExtensionOf(DbDumpFormat format) => format switch
        {
            DbDumpFormat.Csv => "csv",
            DbDumpFormat.Json => "json",
            DbDumpFormat.Excel => "xlsx",
            _ => "sql"
        };

        public static string LabelOf(DbDumpFormat format) => format switch
        {
            DbDumpFormat.Csv => "CSV",
            DbDumpFormat.Json => "JSON",
            DbDumpFormat.Excel => "Excel",
            _ => "SQL"
        };

        public static string ContentLabel(DbDumpContent content) => content switch
        {
            DbDumpContent.Structure => "仅结构",
            DbDumpContent.Data => "仅数据",
            _ => "结构 + 数据"
        };

        public static async Task<DbDumpResult> RunAsync(DbMysqlSession session, DbDumpRequest request,
            Action<string> progress, CancellationToken ct)
        {
            var result = new DbDumpResult();
            if (request.Tables.Count == 0) return result;
            if (request.Format == DbDumpFormat.Sql)
                await WriteSqlFileAsync(session, request, result, progress, ct).ConfigureAwait(false);
            else
                await WriteTableFilesAsync(session, request, result, progress, ct).ConfigureAwait(false);
            return result;
        }

        // ==================== SQL ====================

        private static async Task WriteSqlFileAsync(DbMysqlSession session, DbDumpRequest request,
            DbDumpResult result, Action<string> progress, CancellationToken ct)
        {
            string path = request.Target;
            string part = path + ".part";
            try
            {
                using (var stream = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                {
                    writer.WriteLine("-- 数据库：" + request.Database);
                    writer.WriteLine("-- 导出时间：" +
                                     DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                    writer.WriteLine("-- 内容：" + ContentLabel(request.Content));
                    writer.WriteLine("SET NAMES utf8mb4;");
                    writer.WriteLine("SET FOREIGN_KEY_CHECKS = 0;");
                    writer.WriteLine("USE " + DbValueFormatter.QuoteIdentifier(request.Database) + ";");
                    writer.WriteLine();

                    // 视图必须排在表之后，否则导入时引用的基表还不存在
                    List<DbDumpTable> ordered = request.Tables.OrderBy(t => t.IsView ? 1 : 0).ToList();
                    for (int i = 0; i < ordered.Count; i++)
                    {
                        DbDumpTable table = ordered[i];
                        ct.ThrowIfCancellationRequested();
                        progress($"正在导出 {table.Name}（{i + 1}/{ordered.Count}）…");

                        if (request.Content != DbDumpContent.Data)
                        {
                            string ddl = await session
                                .GetTableDdlAsync(request.Database, table.Name, table.IsView, ct)
                                .ConfigureAwait(false);
                            writer.WriteLine("-- ----------------------------");
                            writer.WriteLine("-- " + (table.IsView ? "视图：" : "表：") + table.Name);
                            writer.WriteLine("-- ----------------------------");
                            writer.WriteLine("DROP " + (table.IsView ? "VIEW" : "TABLE") + " IF EXISTS " +
                                             DbValueFormatter.QuoteIdentifier(table.Name) + ";");
                            writer.WriteLine(ddl.TrimEnd().TrimEnd(';') + ";");
                            writer.WriteLine();
                        }

                        if (request.Content != DbDumpContent.Structure)
                        {
                            if (table.IsView)
                                writer.WriteLine("-- 视图不导出数据");
                            else
                                result.Rows += await WriteInsertAsync(writer, session, request.Database, table.Name, ct)
                                    .ConfigureAwait(false);
                        }
                        result.Tables++;
                    }

                    writer.WriteLine("SET FOREIGN_KEY_CHECKS = 1;");
                }
                File.Move(part, path, true);
            }
            catch
            {
                TryDelete(part);
                throw;
            }
            result.Files.Add(path);
        }

        private static async Task<long> WriteInsertAsync(StreamWriter writer, DbMysqlSession session,
            string database, string table, CancellationToken ct)
        {
            var buffer = new List<string>(InsertBatch);
            int buffered = 0;
            IReadOnlyList<string> columns = Array.Empty<string>();
            long rows = await session.StreamRowsAsync(
                "SELECT * FROM " + DbValueFormatter.QuoteIdentifier(database) + "." +
                DbValueFormatter.QuoteIdentifier(table),
                names => columns = names,
                row =>
                {
                    if (columns.Count == 0) return;
                    var line = new StringBuilder("(");
                    for (int c = 0; c < columns.Count; c++)
                    {
                        if (c > 0) line.Append(", ");
                        line.Append(DbValueFormatter.ToSqlLiteral(c < row.Length ? row[c] : null));
                    }
                    line.Append(')');
                    string text = line.ToString();
                    buffer.Add(text);
                    buffered += text.Length;
                    // 宽表按字节数提前收口，避免单条 INSERT 超过 max_allowed_packet
                    if (buffer.Count >= InsertBatch || buffered >= MaxInsertBytes)
                    {
                        WriteInsertStatement(writer, database, table, columns, buffer);
                        buffer.Clear();
                        buffered = 0;
                    }
                },
                ct).ConfigureAwait(false);
            if (buffer.Count > 0) WriteInsertStatement(writer, database, table, columns, buffer);
            return rows;
        }

        private static void WriteInsertStatement(StreamWriter writer, string database, string table,
            IReadOnlyList<string> columns, List<string> rows)
        {
            var head = new StringBuilder("INSERT INTO ")
                .Append(DbValueFormatter.QuoteIdentifier(database)).Append('.')
                .Append(DbValueFormatter.QuoteIdentifier(table)).Append(" (");
            for (int c = 0; c < columns.Count; c++)
            {
                if (c > 0) head.Append(", ");
                head.Append(DbValueFormatter.QuoteIdentifier(columns[c]));
            }
            head.Append(") VALUES");
            writer.WriteLine(head.ToString());
            writer.WriteLine(string.Join(",\n", rows) + ";");
            writer.WriteLine();
        }

        // ==================== 每表一个文件 ====================

        private static async Task WriteTableFilesAsync(DbMysqlSession session, DbDumpRequest request,
            DbDumpResult result, Action<string> progress, CancellationToken ct)
        {
            Directory.CreateDirectory(request.Target);
            for (int i = 0; i < request.Tables.Count; i++)
            {
                DbDumpTable table = request.Tables[i];
                ct.ThrowIfCancellationRequested();
                progress($"正在导出 {table.Name}（{i + 1}/{request.Tables.Count}）…");

                string path = Path.Combine(request.Target,
                    FileNameOf(request.Database, table.Name, request.Format));
                if (request.Content == DbDumpContent.Structure)
                {
                    DbQueryResult structure = await BuildStructureResultAsync(session, request.Database, table.Name, ct)
                        .ConfigureAwait(false);
                    WriteResultFile(request.Format, path, structure, table.Name);
                }
                else
                {
                    result.Rows += await StreamDataFileAsync(request.Format, path, session, request.Database,
                        table.Name, ct).ConfigureAwait(false);
                }
                result.Files.Add(path);
                result.Tables++;
            }
        }

        private static async Task<DbQueryResult> BuildStructureResultAsync(DbMysqlSession session, string database,
            string table, CancellationToken ct)
        {
            List<DbColumnInfo> columns = await session.GetColumnsAsync(database, table, ct).ConfigureAwait(false);
            var result = new DbQueryResult();
            foreach (string name in new[] { "字段名", "类型", "允许空", "键", "默认值", "额外", "注释" })
                result.Columns.Add(new DbResultColumn { Name = name });
            foreach (DbColumnInfo column in columns)
            {
                result.Rows.Add(new object?[]
                {
                    column.Name,
                    column.ColumnType,
                    column.AllowNull ? "是" : "否",
                    column.Key,
                    column.HasDefault ? column.DefaultValue : "",
                    column.Extra,
                    column.Comment
                });
            }
            return result;
        }

        private static void WriteResultFile(DbDumpFormat format, string path, DbQueryResult result, string table)
        {
            if (format == DbDumpFormat.Excel)
            {
                WriteExcel(path, ToDataTable(result), table);
                return;
            }
            string content = format == DbDumpFormat.Csv ? DbExport.ToCsv(result) : DbExport.ToJson(result);
            var encoding = format == DbDumpFormat.Csv
                ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)
                : new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            if (!AtomicFileWriter.TryWriteAllText(path, content, encoding, out string error))
                throw new IOException(error);
        }

        private static async Task<long> StreamDataFileAsync(DbDumpFormat format, string path,
            DbMysqlSession session, string database, string table, CancellationToken ct)
        {
            string sql = "SELECT * FROM " + DbValueFormatter.QuoteIdentifier(database) + "." +
                         DbValueFormatter.QuoteIdentifier(table);
            if (format == DbDumpFormat.Excel)
            {
                var data = new DataTable();
                long excelRows = await session.StreamRowsAsync(sql,
                    names =>
                    {
                        foreach (string name in names) data.Columns.Add(name, typeof(object));
                    },
                    row =>
                    {
                        var line = data.NewRow();
                        for (int i = 0; i < row.Length && i < data.Columns.Count; i++)
                            line[i] = ExcelValue(row[i]);
                        data.Rows.Add(line);
                    },
                    ct).ConfigureAwait(false);
                WriteExcel(path, data, table);
                return excelRows;
            }

            string part = path + ".part";
            try
            {
                long rows;
                using (var stream = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                using (var writer = new StreamWriter(stream, format == DbDumpFormat.Csv
                             ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)
                             : new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
                {
                    IReadOnlyList<string> columns = Array.Empty<string>();
                    bool first = true;
                    rows = await session.StreamRowsAsync(sql,
                        names =>
                        {
                            columns = names;
                            if (format == DbDumpFormat.Csv)
                                writer.WriteLine(string.Join(",", names.Select(DbExport.CsvField)));
                            else
                                writer.Write("[\n");
                        },
                        row =>
                        {
                            var line = new StringBuilder();
                            if (format == DbDumpFormat.Csv)
                            {
                                for (int c = 0; c < columns.Count; c++)
                                {
                                    if (c > 0) line.Append(',');
                                    object? value = c < row.Length ? row[c] : null;
                                    line.Append(DbExport.CsvField(
                                        DbValueFormatter.IsNull(value) ? "" : DbValueFormatter.Format(value)));
                                }
                                writer.WriteLine(line.ToString());
                                return;
                            }
                            if (!first) writer.Write(",\n");
                            first = false;
                            line.Append("  {");
                            for (int c = 0; c < columns.Count; c++)
                            {
                                if (c > 0) line.Append(", ");
                                line.Append(DbExport.JsonString(columns[c])).Append(": ")
                                    .Append(DbExport.JsonValue(c < row.Length ? row[c] : null));
                            }
                            line.Append('}');
                            writer.Write(line.ToString());
                        },
                        ct).ConfigureAwait(false);
                    if (format == DbDumpFormat.Json) writer.Write("\n]\n");
                }
                File.Move(part, path, true);
                return rows;
            }
            catch
            {
                TryDelete(part);
                throw;
            }
        }

        private static DataTable ToDataTable(DbQueryResult result)
        {
            var data = new DataTable();
            foreach (DbResultColumn column in result.Columns) data.Columns.Add(column.Name, typeof(object));
            foreach (object?[] row in result.Rows)
            {
                var line = data.NewRow();
                for (int i = 0; i < result.Columns.Count; i++)
                    line[i] = ExcelValue(i < row.Length ? row[i] : null);
                data.Rows.Add(line);
            }
            return data;
        }

        private static object ExcelValue(object? value)
        {
            if (DbValueFormatter.IsNull(value)) return DBNull.Value;
            return value is byte[] ? DbValueFormatter.Format(value) : value!;
        }

        private static void WriteExcel(string path, DataTable data, string table)
        {
            string directory = Path.GetDirectoryName(path) ?? "";
            if (directory.Length > 0) Directory.CreateDirectory(directory);
            string temp = Path.Combine(directory, Path.GetFileNameWithoutExtension(path) + ".tmp.xlsx");
            try
            {
                MiniExcelLibs.MiniExcel.SaveAs(temp, data, printHeader: true, sheetName: SheetNameOf(table));
                File.Move(temp, path, true);
            }
            catch
            {
                TryDelete(temp);
                throw;
            }
        }

        private static readonly char[] SheetInvalidChars = { ':', '\\', '/', '?', '*', '[', ']' };

        private static string SheetNameOf(string table)
        {
            var sb = new StringBuilder();
            foreach (char c in table)
                sb.Append(Array.IndexOf(SheetInvalidChars, c) >= 0 ? '_' : c);
            string name = sb.ToString().Trim();
            if (name.Length == 0) name = "Sheet1";
            return name.Length > 31 ? name[..31] : name;
        }

        private static string FileNameOf(string database, string table, DbDumpFormat format)
        {
            return Sanitize(database) + "_" + Sanitize(table) + "." + ExtensionOf(format);
        }

        private static string Sanitize(string name)
        {
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
                sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
            string text = sb.ToString().Trim();
            return text.Length == 0 ? "export" : text;
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // 临时文件删不掉不影响导出结果
            }
        }
    }
}
