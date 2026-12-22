using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace wxd.files.winforms
{
    /// <summary>
    /// HBase 会话：通过 HBase REST 网关（hbase rest start，默认 8080）的 HTTP/JSON 接口访问，
    /// 不依赖任何 .NET 驱动。命名空间 = HBase namespace，表 = namespace:table，列 = 列族 / 列族:限定符。
    /// 不支持 SQL、事务与表数据编辑，仅提供对象浏览、表结构查看与分页扫描。
    /// </summary>
    internal sealed class DbHBaseSession : DbSession
    {
        private const string RowKeyColumn = "__rowkey__";

        private HttpClient? _http;
        private string _baseUrl = "";

        private DbHBaseSession(DbProviderDefinition provider, bool readOnly, HttpClient http, string baseUrl)
            : base(provider, readOnly)
        {
            _http = http;
            _baseUrl = baseUrl;
        }

        public override bool IsOpen => !Disposed && _http != null;
        public override bool HasManualTransaction => false;

        // ==================== 打开 ====================

        internal static async Task<DbHBaseSession> OpenAsync(DbConnectionProfile profile,
            DbProviderDefinition provider, string password, CancellationToken ct)
        {
            string host = (profile.Host ?? "").Trim();
            if (host.Length == 0) host = "localhost";
            if (host.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                host.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                host = host[(host.IndexOf("://", StringComparison.Ordinal) + 3)..];
            host = host.TrimEnd('/');
            int port = profile.Port > 0 && profile.Port <= 65535 ? profile.Port : provider.DefaultPort;
            string ssl = (profile.SslMode ?? "").Trim();
            bool useHttps = string.Equals(ssl, "Required", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(ssl, "VerifyCA", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(ssl, "VerifyFull", StringComparison.OrdinalIgnoreCase);
            string baseUrl = (useHttps ? "https://" : "http://") + host + ":" +
                             port.ToString(CultureInfo.InvariantCulture);

            var http = new HttpClient
            {
                BaseAddress = new Uri(baseUrl + "/"),
                Timeout = TimeSpan.FromSeconds(Math.Max(1, profile.ConnectTimeoutSeconds))
            };
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "wxd-hbase/1.0");

            var session = new DbHBaseSession(provider, profile.ReadOnly, http, baseUrl);
            try
            {
                string version = await session.ReadVersionAsync(ct).ConfigureAwait(false);
                if (version.Length == 0)
                {
                    // /version 不可用时退而求其次：/namespaces 能通就认为网关可用
                    await session.GetTextAsync("/namespaces", "application/json", ct).ConfigureAwait(false);
                    version = "HBase（REST 网关）";
                }
                session.ServerVersion = version;
                string ns = (profile.Database ?? "").Trim();
                session.CurrentDatabase = ns.Length == 0 ? "default" : ns;
                return session;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                try { http.Dispose(); } catch { }
                throw new InvalidOperationException(
                    "连接 HBase REST 网关失败（" + baseUrl + "）：" + ex.Message +
                    "\n请确认已启动 HBase REST 服务（hbase rest start，默认端口 8080）。", ex);
            }
        }

        private async Task<string> ReadVersionAsync(CancellationToken ct)
        {
            try
            {
                string text = (await GetTextAsync("/version", "text/plain, application/json, */*", ct)
                    .ConfigureAwait(false)).Trim();
                if (text.Length > 0 && text.Length < 300 && !text.StartsWith("<", StringComparison.Ordinal))
                    return NormalizeVersion(text);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // 尝试 /version/cluster
            }
            try
            {
                string json = await GetTextAsync("/version/cluster", "application/json", ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                foreach (string key in new[] { "Version", "version", "ReleaseVersion" })
                {
                    if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                        doc.RootElement.TryGetProperty(key, out var value))
                    {
                        string? s = value.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) return s!.Trim();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // 交由调用方决定是否回退
            }
            return "";
        }

        private static string NormalizeVersion(string text)
        {
            string s = text.Trim().Trim('"');
            if (s.StartsWith("{", StringComparison.Ordinal))
            {
                try
                {
                    using var doc = JsonDocument.Parse(s);
                    foreach (string key in new[] { "Version", "version" })
                    {
                        if (doc.RootElement.TryGetProperty(key, out var value))
                        {
                            string? v = value.GetString();
                            if (!string.IsNullOrWhiteSpace(v)) return v!.Trim();
                        }
                    }
                }
                catch (JsonException)
                {
                    // 原样返回
                }
            }
            return s;
        }

        // ==================== HTTP 基础设施 ====================

        private HttpClient Client => _http ?? throw new ObjectDisposedException(nameof(DbHBaseSession));

        private async Task<string> GetTextAsync(string path, string accept, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BuildUri(path));
            request.Headers.Accept.ParseAdd(accept);
            using HttpResponseMessage response = await Client.SendAsync(request, ct).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(
                    "HBase REST 请求失败（" + (int)response.StatusCode + " " + response.ReasonPhrase + "）：" +
                    Truncate(body, 300));
            return body;
        }

        private static string BuildUri(string path)
        {
            return path.StartsWith("/", StringComparison.Ordinal) ? path : "/" + path;
        }

        private static string Truncate(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return "";
            text = text.Trim();
            return text.Length <= max ? text : text[..max] + "…";
        }

        private static string TablePath(string ns, string table)
        {
            string qualified = string.Equals(ns, "default", StringComparison.OrdinalIgnoreCase) || ns.Length == 0
                ? Uri.EscapeDataString(table)
                : Uri.EscapeDataString(ns) + ":" + Uri.EscapeDataString(table);
            return "/" + qualified;
        }

        // ==================== 命名空间 / 库 ====================

        public override Task ChangeDatabaseAsync(string database, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(database)) throw new ArgumentException("命名空间不能为空", nameof(database));
            CurrentDatabase = database.Trim();
            return Task.CompletedTask;
        }

        public override async Task<List<string>> GetDatabasesAsync(CancellationToken ct = default)
        {
            string text;
            try
            {
                text = await GetTextAsync("/namespaces", "application/json", ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (InvalidOperationException)
            {
                // 老版本或受限网关：至少返回 default
                return new List<string> { "default" };
            }
            var names = ParseNameList(text);
            if (names.Count == 0) names.Add("default");
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }

        private static List<string> ParseNameList(string text)
        {
            var names = new List<string>();
            string trimmed = (text ?? "").Trim();
            if (trimmed.Length == 0) return names;
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                CollectJsonNames(doc.RootElement, names);
                if (names.Count > 0) return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (JsonException)
            {
                // 非 JSON，按 XML 处理
            }
            try
            {
                var doc = XDocument.Parse(trimmed);
                foreach (var element in doc.Descendants())
                {
                    if (!string.Equals(element.Name.LocalName, "Name", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(element.Name.LocalName, "Namespace", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(element.Name.LocalName, "Table", StringComparison.OrdinalIgnoreCase))
                        continue;
                    string? name = element.Attribute("name")?.Value ?? element.Value?.Trim();
                    if (!string.IsNullOrWhiteSpace(name)) names.Add(name!.Trim());
                }
            }
            catch
            {
                // 不是 XML 时忽略
            }
            if (names.Count == 0)
            {
                // 纯文本列表（每行一个）
                foreach (string line in trimmed.Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string name = line.Trim().Trim('"', '[', ']');
                    if (name.Length > 0 && !name.StartsWith("<", StringComparison.Ordinal)) names.Add(name);
                }
            }
            return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static void CollectJsonNames(JsonElement root, List<string> names)
        {
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        string? s = item.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) names.Add(s!.Trim());
                    }
                    else if (item.ValueKind == JsonValueKind.Object)
                    {
                        CollectJsonNames(item, names);
                    }
                }
                return;
            }
            if (root.ValueKind != JsonValueKind.Object) return;
            foreach (string key in new[] { "name", "Name", "namespace", "Namespace" })
            {
                if (root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String)
                {
                    string? s = value.GetString();
                    if (!string.IsNullOrWhiteSpace(s))
                    {
                        names.Add(s!.Trim());
                        return;
                    }
                }
            }
            foreach (string key in new[] { "namespaces", "Namespaces", "items", "Items" })
            {
                if (root.TryGetProperty(key, out var value) &&
                    (value.ValueKind == JsonValueKind.Array || value.ValueKind == JsonValueKind.Object))
                {
                    CollectJsonNames(value, names);
                    return;
                }
            }
        }

        public override Task<DbServerStatus> GetServerStatusAsync(CancellationToken ct = default)
            => Task.FromResult(new DbServerStatus());

        public override Task<List<DbCharsetInfo>> GetCharsetsAsync(CancellationToken ct = default)
            => Task.FromResult(new List<DbCharsetInfo>());

        public override Task<List<DbCollationInfo>> GetCollationsAsync(CancellationToken ct = default)
            => Task.FromResult(new List<DbCollationInfo>());

        public override async Task<List<DbDatabaseInfo>> GetDatabaseInfosAsync(CancellationToken ct = default)
        {
            var list = new List<DbDatabaseInfo>();
            foreach (string ns in await GetDatabasesAsync(ct).ConfigureAwait(false))
            {
                var info = new DbDatabaseInfo { Name = ns };
                try
                {
                    var tables = await GetTablesAsync(ns, ct).ConfigureAwait(false);
                    info.TableCount = tables.Count;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // 单个命名空间读取失败不影响其它项
                }
                list.Add(info);
            }
            return list;
        }

        // ==================== 元数据 ====================

        public override async Task<List<DbTableInfo>> GetTablesAsync(string database, CancellationToken ct = default)
        {
            string ns = string.IsNullOrWhiteSpace(database) ? "default" : database.Trim();
            string text = await GetTextAsync("/namespaces/" + Uri.EscapeDataString(ns) + "/tables",
                "application/json", ct).ConfigureAwait(false);
            var list = new List<DbTableInfo>();
            foreach (string raw in ParseNameList(text))
            {
                string name = raw;
                string prefix = ns + ":";
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    name = name[prefix.Length..];
                if (name.Length == 0) continue;
                list.Add(new DbTableInfo
                {
                    Name = name,
                    TableType = "TABLE",
                    Engine = "HBase"
                });
            }
            return list.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private async Task<string> GetSchemaJsonAsync(string database, string table, CancellationToken ct)
        {
            string ns = string.IsNullOrWhiteSpace(database) ? "default" : database.Trim();
            return await GetTextAsync(TablePath(ns, table) + "/schema", "application/json", ct)
                .ConfigureAwait(false);
        }

        private static List<string> ParseFamilies(string schemaJson)
        {
            var families = new List<string>();
            try
            {
                using var doc = JsonDocument.Parse(schemaJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return families;
                if (!doc.RootElement.TryGetProperty("columns", out var columns) ||
                    columns.ValueKind != JsonValueKind.Array)
                    return families;
                foreach (var col in columns.EnumerateArray())
                {
                    if (col.ValueKind == JsonValueKind.Object &&
                        col.TryGetProperty("name", out var name) &&
                        name.ValueKind == JsonValueKind.String)
                    {
                        string? n = name.GetString();
                        if (!string.IsNullOrWhiteSpace(n)) families.Add(n!.Trim());
                    }
                    else if (col.ValueKind == JsonValueKind.String)
                    {
                        string? n = col.GetString();
                        if (!string.IsNullOrWhiteSpace(n)) families.Add(n!.Trim());
                    }
                }
            }
            catch (JsonException)
            {
                // schema 无法解析时按没有列族处理
            }
            return families;
        }

        public override async Task<List<DbColumnInfo>> GetColumnsAsync(string database, string table,
            CancellationToken ct = default)
        {
            string schema = await GetSchemaJsonAsync(database, table, ct).ConfigureAwait(false);
            return ParseFamilies(schema).Select(f => new DbColumnInfo
            {
                Name = f,
                ColumnType = "列族",
                AllowNull = true
            }).ToList();
        }

        public override Task<List<DbIndexInfo>> GetIndexesAsync(string database, string table,
            CancellationToken ct = default)
            => Task.FromResult(new List<DbIndexInfo>());

        public override Task<List<DbForeignKeyInfo>> GetForeignKeysAsync(string database, string table,
            CancellationToken ct = default)
            => Task.FromResult(new List<DbForeignKeyInfo>());

        public override async Task<string> GetTableDdlAsync(string database, string table, bool isView,
            CancellationToken ct = default)
        {
            string schema = await GetSchemaJsonAsync(database, table, ct).ConfigureAwait(false);
            return "-- HBase 表结构（REST schema，表 " + database + ":" + table + "）\n" + schema.Trim();
        }

        public override Task<string> GetDatabaseDdlAsync(string database, CancellationToken ct = default)
            => Task.FromResult("-- HBase 命名空间 " + database + "（由 HBase Admin 管理，不支持 SQL DDL）");

        // ==================== 表数据（REST Scanner） ====================

        public override async Task<DbQueryResult> QueryTableAsync(string database, string table,
            IReadOnlyList<string>? columns, string? where, string? orderBy, int page, int pageSize,
            CancellationToken ct = default)
        {
            if (!string.IsNullOrWhiteSpace(where))
                throw new NotSupportedException("HBase 表数据仅支持分页浏览，不支持 WHERE 条件过滤");
            if (!string.IsNullOrWhiteSpace(orderBy))
                throw new NotSupportedException("HBase 表数据按 RowKey 排序，不支持 ORDER BY");

            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 5000);
            int skip = (int)Math.Min(int.MaxValue, (long)(page - 1) * pageSize);
            int need = skip + pageSize;
            string ns = string.IsNullOrWhiteSpace(database) ? "default" : database.Trim();
            string tablePath = TablePath(ns, table);
            var selected = (columns ?? Array.Empty<string>())
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c.Trim())
                .ToList();

            var rows = await ScanAsync(tablePath, need, ct).ConfigureAwait(false);

            // 汇总列：__rowkey__ + 出现过的 cf:qualifier（按首次出现顺序）
            var columnNames = new List<string> { RowKeyColumn };
            var columnIndex = new Dictionary<string, int>(StringComparer.Ordinal) { [RowKeyColumn] = 0 };
            foreach (var row in rows)
            {
                foreach (var cell in row.Cells)
                {
                    if (!MatchesSelection(cell.Column, selected)) continue;
                    if (columnIndex.ContainsKey(cell.Column)) continue;
                    columnIndex[cell.Column] = columnNames.Count;
                    columnNames.Add(cell.Column);
                }
            }

            var result = new DbQueryResult();
            foreach (string name in columnNames)
                result.Columns.Add(new DbResultColumn { Name = name, DataType = "STRING" });

            int end = Math.Min(rows.Count, need);
            for (int r = skip; r < end; r++)
            {
                var source = rows[r];
                var values = new object?[columnNames.Count];
                values[0] = DecodeBytes(source.RowKeyBase64);
                foreach (var cell in source.Cells)
                {
                    if (!MatchesSelection(cell.Column, selected)) continue;
                    if (!columnIndex.TryGetValue(cell.Column, out int index)) continue;
                    if (values[index] != null) continue; // 同一列多版本只保留首个（最新）
                    values[index] = DecodeBytes(cell.ValueBase64);
                }
                result.Rows.Add(values);
            }
            if (rows.Count > end) result.Truncated = true;
            return result;
        }

        private static bool MatchesSelection(string column, List<string> selected)
        {
            if (selected.Count == 0) return true;
            foreach (string want in selected)
            {
                if (string.Equals(want, column, StringComparison.Ordinal)) return true;
                if (string.Equals(want, RowKeyColumn, StringComparison.OrdinalIgnoreCase)) return true;
                int colon = column.IndexOf(':');
                if (colon > 0 && string.Equals(want, column[..colon], StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private sealed class ScannedCell
        {
            public string Column { get; set; } = "";
            public string? ValueBase64 { get; set; }
        }

        private sealed class ScannedRow
        {
            public string RowKeyBase64 { get; set; } = "";
            public List<ScannedCell> Cells { get; } = new();
        }

        private async Task<List<ScannedRow>> ScanAsync(string tablePath, int limit, CancellationToken ct)
        {
            var rows = new List<ScannedRow>();
            string scannerId = await CreateScannerAsync(tablePath, limit, ct).ConfigureAwait(false);
            if (scannerId.Length == 0) return rows;
            try
            {
                while (rows.Count < limit)
                {
                    string path = tablePath + "/scanner/" + Uri.EscapeDataString(scannerId);
                    string text = await GetTextAsync(path, "application/json", ct).ConfigureAwait(false);
                    string trimmed = text.Trim();
                    if (trimmed.Length == 0 || trimmed == "[]" || trimmed == "{}") break;
                    int added = ParseScannerRows(trimmed, rows);
                    if (added == 0) break;
                }
            }
            finally
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Delete,
                        BuildUri(tablePath + "/scanner/" + Uri.EscapeDataString(scannerId)));
                    using HttpResponseMessage response = await Client.SendAsync(request, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch
                {
                    // 删除 scanner 失败不影响结果
                }
            }
            return rows;
        }

        private async Task<string> CreateScannerAsync(string tablePath, int limit, CancellationToken ct)
        {
            var spec = new Dictionary<string, object>
            {
                ["batch"] = Math.Min(Math.Max(limit, 1), 1000),
                ["limit"] = limit
            };
            string json = JsonSerializer.Serialize(spec);
            using var request = new HttpRequestMessage(HttpMethod.Put, BuildUri(tablePath + "/scanner"));
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            request.Headers.Accept.ParseAdd("application/json, text/plain, */*");
            using HttpResponseMessage response = await Client.SendAsync(request, ct).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(
                    "创建 HBase Scanner 失败（" + (int)response.StatusCode + "）：" + Truncate(body, 300));

            // 优先从 Location 头解析 scanner id，其次用响应体
            string? location = response.Headers.Location?.ToString();
            if (!string.IsNullOrWhiteSpace(location))
            {
                string path = location!.TrimEnd('/');
                int slash = path.LastIndexOf('/');
                if (slash >= 0 && slash < path.Length - 1)
                {
                    string candidate = Uri.UnescapeDataString(path[(slash + 1)..]);
                    if (candidate.Length > 0) return candidate;
                }
            }
            string text = body.Trim().Trim('"');
            if (text.StartsWith("{", StringComparison.Ordinal))
            {
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    foreach (string key in new[] { "id", "scannerId", "ScannerId" })
                    {
                        if (doc.RootElement.TryGetProperty(key, out var value) &&
                            value.ValueKind == JsonValueKind.String)
                            return value.GetString() ?? "";
                    }
                }
                catch (JsonException)
                {
                    // 落到文本解析
                }
            }
            return text;
        }

        private static int ParseScannerRows(string json, List<ScannedRow> rows)
        {
            int added = 0;
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return 0;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (!item.TryGetProperty("Row", out var rowElement) || rowElement.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var cellGroup in rowElement.EnumerateArray())
                {
                    if (cellGroup.ValueKind != JsonValueKind.Object) continue;
                    var scanned = new ScannedRow();
                    if (cellGroup.TryGetProperty("key", out var key) && key.ValueKind == JsonValueKind.String)
                        scanned.RowKeyBase64 = key.GetString() ?? "";
                    if (cellGroup.TryGetProperty("cell", out var cells) && cells.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var cell in cells.EnumerateArray())
                        {
                            if (cell.ValueKind != JsonValueKind.Object) continue;
                            string columnBase64 = cell.TryGetProperty("column", out var col) &&
                                                  col.ValueKind == JsonValueKind.String
                                ? col.GetString() ?? ""
                                : "";
                            string? valueBase64 = null;
                            if (cell.TryGetProperty("$", out var val) && val.ValueKind == JsonValueKind.String)
                                valueBase64 = val.GetString();
                            string column = DecodeBytes(columnBase64) ?? "";
                            scanned.Cells.Add(new ScannedCell { Column = column, ValueBase64 = valueBase64 });
                        }
                    }
                    rows.Add(scanned);
                    added++;
                }
            }
            return added;
        }

        private static byte[] DecodeBase64(string? text)
        {
            if (string.IsNullOrEmpty(text)) return Array.Empty<byte>();
            string s = text!.Trim().Replace(' ', '+');
            switch (s.Length % 4)
            {
                case 2: s += "=="; break;
                case 3: s += "="; break;
            }
            try
            {
                return Convert.FromBase64String(s);
            }
            catch (FormatException)
            {
                return Encoding.UTF8.GetBytes(text);
            }
        }

        private static string DecodeBytes(string? base64)
        {
            if (string.IsNullOrEmpty(base64)) return "";
            byte[] bytes = DecodeBase64(base64);
            if (bytes.Length == 0) return "";
            if (bytes.Length > 65536) return $"<BLOB {bytes.Length:N0} 字节>";
            try
            {
                string text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
                foreach (char c in text)
                {
                    if (char.IsControl(c) && c != '\r' && c != '\n' && c != '\t')
                        throw new FormatException("二进制内容");
                }
                return text;
            }
            catch (Exception ex) when (ex is FormatException or DecoderFallbackException)
            {
                int shown = Math.Min(bytes.Length, 64);
                string hex = Convert.ToHexString(bytes.AsSpan(0, shown)).ToLowerInvariant();
                return "0x" + hex + (bytes.Length > shown ? "…" : "");
            }
        }

        public override Task<long> CountRowsAsync(string database, string table, string? where,
            CancellationToken ct = default)
            => throw new NotSupportedException("HBase 不支持 COUNT(*) 行数统计（无 SQL 引擎，全表扫描代价过高）");

        public override Task<long> StreamRowsAsync(string sql, Action<IReadOnlyList<string>> onColumns,
            Action<object?[]> onRow, CancellationToken ct = default)
            => throw new NotSupportedException("HBase 不支持 SQL 流式导出");

        protected override Task<DbQueryResult> ExecuteStatementCoreAsync(string statement, int maxRows,
            CancellationToken ct)
            => throw new NotSupportedException("HBase（REST 网关）不支持 SQL 语句执行");

        // ==================== 事务（不支持） ====================

        public override Task BeginManualTransactionAsync(CancellationToken ct = default)
            => throw new NotSupportedException("HBase 不支持事务");

        public override Task CommitManualTransactionAsync(CancellationToken ct = default)
            => throw new NotSupportedException("HBase 不支持事务");

        public override Task RollbackManualTransactionAsync(CancellationToken ct = default)
            => throw new NotSupportedException("HBase 不支持事务");

        public override Task<List<long>> ExecuteTransactionAsync(IReadOnlyList<string> statements,
            CancellationToken ct = default)
            => throw new NotSupportedException("HBase 不支持事务");

        // ==================== 释放 ====================

        protected override ValueTask DisposeCoreAsync()
        {
            var http = _http;
            _http = null;
            try { http?.Dispose(); } catch { }
            return ValueTask.CompletedTask;
        }
    }
}
