using System.IO;
using System.Text;
using wxd.files.winforms;

namespace wxd.files.wpf.TableTests;

/// <summary>
/// 多数据库真实联调（环境变量 WXD_LIVE_DB=1 时启用）：SQLite 走本机 NuGet 驱动与临时数据库文件；
/// HBase 用本地模拟的 REST 网关验证 HTTP 客户端、Scanner 分页与列族解析。
/// 需要 PostgreSQL / SQL Server 服务端的场景不在此处伪造。
/// </summary>
internal static class DbProviderLiveTests
{
    public static bool Requested =>
        string.Equals(Environment.GetEnvironmentVariable("WXD_LIVE_DB"), "1", StringComparison.Ordinal);

    public static void Run(List<string> failures)
    {
        string repoRoot = FindRepoRoot();
        string temp = Path.Combine(Path.GetTempPath(), "wxd-live-db-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            RunAsync(repoRoot, temp, failures).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            failures.Add("多数据库联调异常：" + ex.GetType().Name + "：" + ex.Message);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "wxd.files.wpf", "wxd.files.wpf.csproj"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("找不到仓库根目录（wxd.files.wpf/wxd.files.wpf.csproj）");
    }

    private static async Task RunAsync(string repoRoot, string temp, List<string> failures)
    {
        await SqliteAsync(repoRoot, temp, failures).ConfigureAwait(false);
        await HBaseMockAsync(failures).ConfigureAwait(false);
    }

    // ==================== SQLite ====================

    private static async Task SqliteAsync(string repoRoot, string temp, List<string> failures)
    {
        // 把随包离线 nupkg 放进测试程序的 .wxd-work/db-driver-packages，再走驱动管理安装
        string bundled = DbDriverManager.BundledPackagesDirectory;
        Directory.CreateDirectory(bundled);
        string source = Path.Combine(repoRoot, "wxd.files.wpf", "db-driver-packages");
        foreach (string pkg in Directory.GetFiles(source, "*.nupkg"))
            File.Copy(pkg, Path.Combine(bundled, Path.GetFileName(pkg)), overwrite: true);

        var manager = new DbDriverManager(DbDriverCatalog.Sqlite);
        bool installed = manager.IsInstalled || await manager.TryInstallFromLocalPackagesAsync().ConfigureAwait(false);
        if (!installed)
        {
            failures.Add("SQLite 驱动离线安装失败（缺少 nupkg 或哈希不匹配）");
            return;
        }

        // 数据库文件放在尚不存在的子目录里：连接时应自动创建目录与数据库文件
        string dbPath = Path.Combine(temp, "nested", "live.sqlite");
        var profile = new DbConnectionProfile
        {
            Name = "联调 SQLite",
            ProviderId = "sqlite",
            Database = dbPath
        };

        try
        {
            Check(failures, !File.Exists(dbPath), "SQLite 测试前数据库文件不应已存在");
            await using var session = await DbSession.OpenAsync(profile, "").ConfigureAwait(false);
            Check(failures, File.Exists(dbPath), "SQLite 连接不存在的数据库文件时应自动创建文件");
            Check(failures, session.Kind == DbProviderKind.Sqlite, "SQLite 会话类型不对");
            Check(failures, session.ServerVersion.Length > 0, "SQLite 版本号为空");
            Check(failures, string.Equals(session.CurrentDatabase, "main", StringComparison.OrdinalIgnoreCase),
                "SQLite 初始库应为 main：" + session.CurrentDatabase);
            Check(failures, session.SupportsSql && session.SupportsTableEditing && session.SupportsTableDesign &&
                            !session.SupportsViewSourceEdit && !session.SupportsUsers && !session.SupportsProcessList &&
                            !session.SupportsDump,
                "SQLite 能力开关不对");

            var ddl = await session.ExecuteSqlAsync(
                "CREATE TABLE customers (id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE);" +
                "CREATE TABLE orders (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, " +
                "amount REAL DEFAULT 0, customer_id INTEGER REFERENCES customers(id) ON DELETE CASCADE);" +
                "CREATE INDEX idx_orders_name ON orders(name);" +
                "CREATE VIEW v_orders AS SELECT id, name, amount FROM orders;" +
                "INSERT INTO customers (id, name) VALUES (1, '甲'), (2, '乙');" +
                "INSERT INTO orders (name, amount, customer_id) VALUES " +
                "('alpha', 10.5, 1), ('beta', 20, 2), ('alpha two', 30.25, 1);", 500).ConfigureAwait(false);
            Check(failures, ddl.Statements.All(s => s.Error.Length == 0),
                "SQLite 建表/插入失败：" + string.Join(" | ", ddl.Statements.Where(s => s.Error.Length > 0).Select(s => s.Error)));

            var select = await session.ExecuteSqlAsync(
                "SELECT id, name, amount FROM orders WHERE name LIKE 'alpha%' ORDER BY id DESC", 50).ConfigureAwait(false);
            var st = select.Statements[0];
            Check(failures, st.Error.Length == 0 && st.Result.Rows.Count == 2 &&
                            Convert.ToString(st.Result.Rows[0][1]) == "alpha two",
                "SQLite 查询结果不对：" + st.Error + " / 行数 " + st.Result.Rows.Count);
            Check(failures, st.Result.Rows.Count == 0 || st.Result.Rows[0][2] is double or float or decimal or long,
                "SQLite REAL 列应返回数值类型：" + (st.Result.Rows.Count > 0 ? st.Result.Rows[0][2]?.GetType().Name : ""));

            var dbs = await session.GetDatabasesAsync().ConfigureAwait(false);
            Check(failures, dbs.Contains("main", StringComparer.OrdinalIgnoreCase), "SQLite 库列表应包含 main");

            var tables = await session.GetTablesAsync("main").ConfigureAwait(false);
            string tableNames = string.Join(",", tables.Select(t => t.Name + ":" + t.TableType));
            Check(failures, tables.Any(t => t.Name == "orders" && !t.IsView) &&
                            tables.Any(t => t.Name == "customers" && !t.IsView) &&
                            tables.Any(t => t.Name == "v_orders" && t.IsView),
                "SQLite 表列表不对：" + tableNames);

            var columns = await session.GetColumnsAsync("main", "orders").ConfigureAwait(false);
            var idCol = columns.FirstOrDefault(c => c.Name == "id");
            var nameCol = columns.FirstOrDefault(c => c.Name == "name");
            Check(failures, columns.Count == 4 && idCol != null && idCol.Key == "PRI" && idCol.IsAutoIncrement &&
                            nameCol != null && !nameCol.AllowNull,
                "SQLite 列元数据不对：" + string.Join(",", columns.Select(c => c.Name + "/" + c.Key + "/" + c.Extra)));

            var indexes = await session.GetIndexesAsync("main", "orders").ConfigureAwait(false);
            Check(failures, indexes.Any(i => i.Primary && i.Columns.Contains("id")) &&
                            indexes.Any(i => !i.Primary && i.Name == "idx_orders_name" && i.Columns.Contains("name")),
                "SQLite 索引元数据不对：" + string.Join(";", indexes.Select(i => i.Name + "(" + i.ColumnsText + ")")));

            var fks = await session.GetForeignKeysAsync("main", "orders").ConfigureAwait(false);
            Check(failures, fks.Any(f => f.Columns.Contains("customer_id") &&
                                         string.Equals(f.ReferencedTable, "customers", StringComparison.OrdinalIgnoreCase) &&
                                         f.ReferencedColumns.Contains("id")),
                "SQLite 外键元数据不对：" + string.Join(";", fks.Select(f => f.Name + ":" + f.ColumnsText + "->" + f.ReferencedTable)));

            string tableDdl = await session.GetTableDdlAsync("main", "orders", false).ConfigureAwait(false);
            Check(failures, tableDdl.IndexOf("CREATE TABLE", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            tableDdl.Contains("orders") && tableDdl.IndexOf("customer_id", StringComparison.OrdinalIgnoreCase) >= 0,
                "SQLite 建表 DDL 不对：" + tableDdl);
            string viewDdl = await session.GetTableDdlAsync("main", "v_orders", true).ConfigureAwait(false);
            Check(failures, viewDdl.IndexOf("CREATE VIEW", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            viewDdl.Contains("v_orders") && viewDdl.IndexOf("SELECT", StringComparison.OrdinalIgnoreCase) >= 0,
                "SQLite 视图 DDL 不对：" + viewDdl);

            var page = await session.QueryTableAsync("main", "orders", null, null, "id DESC", 1, 2).ConfigureAwait(false);
            var page2 = await session.QueryTableAsync("main", "orders", null, null, "id DESC", 2, 2).ConfigureAwait(false);
            Check(failures, page.Rows.Count == 2 && page2.Rows.Count == 1 &&
                            Convert.ToInt64(page.Rows[0][0]) == 3 && Convert.ToInt64(page2.Rows[0][0]) == 1,
                $"SQLite 分页扫描不对：第 1 页 {page.Rows.Count} 行，第 2 页 {page2.Rows.Count} 行");
            Check(failures, await session.CountRowsAsync("main", "orders").ConfigureAwait(false) == 3,
                "SQLite CountRows 应为 3");
            Check(failures, await session.CountRowsAsync("main", "orders", "amount >= 20").ConfigureAwait(false) == 2,
                "SQLite 带条件 CountRows 应为 2");

            // 手动事务回滚与提交
            await session.BeginManualTransactionAsync().ConfigureAwait(false);
            await session.ExecuteRawAsync("INSERT INTO orders (name, amount) VALUES ('rolled-back', 1)", 1).ConfigureAwait(false);
            await session.RollbackManualTransactionAsync().ConfigureAwait(false);
            Check(failures, await session.CountRowsAsync("main", "orders").ConfigureAwait(false) == 3,
                "SQLite 手动事务回滚后行数应保持 3");
            await session.BeginManualTransactionAsync().ConfigureAwait(false);
            await session.ExecuteRawAsync("INSERT INTO orders (name, amount) VALUES ('committed', 2)", 1).ConfigureAwait(false);
            await session.CommitManualTransactionAsync().ConfigureAwait(false);
            Check(failures, await session.CountRowsAsync("main", "orders").ConfigureAwait(false) == 4,
                "SQLite 手动事务提交后行数应为 4");

            // 批量事务失败回滚
            bool batchFailed = false;
            try
            {
                await session.ExecuteTransactionAsync(new[]
                {
                    "INSERT INTO orders (name, amount) VALUES ('tx-ok', 3)",
                    "INSERT INTO orders (id, name, amount) VALUES (1, 'dup-pk', 4)"
                }).ConfigureAwait(false);
            }
            catch
            {
                batchFailed = true;
            }
            Check(failures, batchFailed && await session.CountRowsAsync("main", "orders").ConfigureAwait(false) == 4,
                "SQLite 批量事务失败应整批回滚，行数保持 4");

            string badMessage = "";
            try
            {
                await session.ExecuteSqlAsync("SELECT * FROM table_not_exists", 10).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                badMessage = ex.Message;
            }
            Check(failures, badMessage.Contains("第 1 条语句执行失败"),
                "SQLite 错误语句应包装为中文失败信息：" + badMessage);

            // ===== SQLite 表结构设计：原生 ALTER 与重建表 =====
            await session.ExecuteRawAsync("DROP TABLE IF EXISTS audit", 1).ConfigureAwait(false);
            await session.ExecuteSqlAsync(
                "CREATE TABLE customers2 (id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE);" +
                "CREATE TABLE audit (msg TEXT);" +
                "CREATE TABLE design_orders (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL UNIQUE, " +
                "amount REAL DEFAULT 0, customer_id INTEGER REFERENCES customers2(id) ON DELETE CASCADE);" +
                "CREATE INDEX idx_design_orders_name ON design_orders(name);" +
                "INSERT INTO customers2 (id, name) VALUES (1, '甲');" +
                "INSERT INTO design_orders (name, amount, customer_id) VALUES ('alpha', 10.5, 1), ('beta', 20, 1), ('gamma', 30, 1);" +
                "DELETE FROM design_orders WHERE id = 3;", 500).ConfigureAwait(false);
            await session.ExecuteRawAsync(
                "CREATE TRIGGER trg_design_orders_ai AFTER INSERT ON design_orders " +
                "BEGIN INSERT INTO audit(msg) VALUES ('inserted'); END", 1).ConfigureAwait(false);

            var dcols = await session.GetColumnsAsync("main", "design_orders").ConfigureAwait(false);
            var didx = await session.GetIndexesAsync("main", "design_orders").ConfigureAwait(false);
            var dfk = await session.GetForeignKeysAsync("main", "design_orders").ConfigureAwait(false);
            var dschema = await session.GetTableSchemaObjectsAsync("main", "design_orders").ConfigureAwait(false);
            var dedits = dcols.Select(c =>
            {
                var e = new DbColumnEdit
                {
                    Original = c,
                    Name = c.Name,
                    ColumnType = c.ColumnType,
                    AllowNull = c.AllowNull,
                    PrimaryKey = c.IsPrimaryKey,
                    AutoIncrement = c.IsAutoIncrement,
                    DefaultValue = c.HasDefault ? c.DefaultValue : "",
                    Comment = ""
                };
                if (c.Name == "name") e.Name = "title";
                if (c.Name == "amount")
                {
                    e.ColumnType = "NUMERIC";
                    e.DefaultValue = "1.5";
                }
                return e;
            }).ToList();
            dedits.Add(new DbColumnEdit { Name = "note", ColumnType = "TEXT", AllowNull = true, DefaultValue = "" });
            var didxEdits = didx.Where(i => !i.Primary && !i.AutoCreated).Select(i => new DbIndexEdit
            {
                Original = i, Name = i.Name, Unique = i.Unique, ColumnsText = i.ColumnsText
            }).ToList();
            var dfkEdits = dfk.Select(f => new DbForeignKeyEdit
            {
                Original = f, Name = f.Name, ColumnsText = f.ColumnsText,
                ReferencedDatabase = f.ReferencedDatabase, ReferencedTable = f.ReferencedTable,
                ReferencedColumnsText = f.ReferencedColumnsText, OnDelete = f.OnDelete, OnUpdate = f.OnUpdate
            }).ToList();
            var rebuild = DbTableDdlBuilder.BuildAlterTable("main", "design_orders", dcols, dedits,
                didx, didxEdits, dfk, dfkEdits, new DbTableDesignContext
                {
                    Kind = DbProviderKind.Sqlite, ServerVersion = session.ServerVersion, SchemaObjects = dschema
                });
            Check(failures, rebuild.Success && rebuild.Mode == DbDdlExecutionMode.SqliteRebuild,
                "SQLite 联调生成重建 DDL 失败：" + rebuild.Error);
            if (rebuild.Success)
            {
                await session.ExecuteTableDdlAsync(rebuild).ConfigureAwait(false);
                var afterCols = await session.GetColumnsAsync("main", "design_orders").ConfigureAwait(false);
                Check(failures, afterCols.Any(c => c.Name == "title") && !afterCols.Any(c => c.Name == "name") &&
                                afterCols.Any(c => c.Name == "note") && afterCols.Count == 5,
                    "SQLite 重建后列不对：" + string.Join(",", afterCols.Select(c => c.Name + ":" + c.ColumnType)));
                var amountCol = afterCols.FirstOrDefault(c => c.Name == "amount");
                Check(failures, amountCol != null &&
                                string.Equals(amountCol.ColumnType, "NUMERIC", StringComparison.OrdinalIgnoreCase) &&
                                amountCol.HasDefault && amountCol.DefaultValue == "1.5",
                    "SQLite 重建后 amount 定义不对：" +
                    (amountCol == null ? "null" : amountCol.ColumnType + "/" + amountCol.DefaultValue));
                var afterIdx = await session.GetIndexesAsync("main", "design_orders").ConfigureAwait(false);
                Check(failures, afterIdx.Any(i => i.Name == "idx_design_orders_name" && i.Columns.Contains("title")),
                    "SQLite 重建后索引未映射到新列名：" +
                    string.Join(";", afterIdx.Select(i => i.Name + "(" + i.ColumnsText + ")")));
                var afterFk = await session.GetForeignKeysAsync("main", "design_orders").ConfigureAwait(false);
                Check(failures, afterFk.Any(f => f.Columns.Contains("customer_id") && f.ReferencedTable == "customers2"),
                    "SQLite 重建后外键丢失：" + string.Join(";", afterFk.Select(f => f.Name + ":" + f.ColumnsText)));
                var afterSchema = await session.GetTableSchemaObjectsAsync("main", "design_orders").ConfigureAwait(false);
                Check(failures, afterSchema.Any(o => o.Type == "trigger" && o.Name == "trg_design_orders_ai"),
                    "SQLite 重建后触发器丢失");
                var rows = await session.ExecuteSqlAsync(
                    "SELECT id, title, amount FROM design_orders ORDER BY id", 10).ConfigureAwait(false);
                Check(failures, rows.Statements[0].Result.Rows.Count == 2 &&
                                Convert.ToString(rows.Statements[0].Result.Rows[0][1]) == "alpha" &&
                                Convert.ToInt64(rows.Statements[0].Result.Rows[1][0]) == 2,
                    "SQLite 重建后数据丢失或列映射不对");

                // 自增序列保留：原最大 id=3 已删除，重建后新插入应为 4
                await session.ExecuteRawAsync(
                    "INSERT INTO design_orders (title, amount, customer_id) VALUES ('delta', 1, 1)", 1).ConfigureAwait(false);
                var newId = await session.ExecuteSqlAsync("SELECT MAX(id) FROM design_orders", 1).ConfigureAwait(false);
                Check(failures, Convert.ToInt64(newId.Statements[0].Result.Rows[0][0]) == 4,
                    "SQLite 重建后 sqlite_sequence 未保留，新 id=" + newId.Statements[0].Result.Rows[0][0]);

                // 唯一约束保留
                bool uniqueKept = false;
                try
                {
                    await session.ExecuteRawAsync("INSERT INTO design_orders (title) VALUES ('alpha')", 1).ConfigureAwait(false);
                }
                catch
                {
                    uniqueKept = true;
                }
                Check(failures, uniqueKept, "SQLite 重建后 UNIQUE 约束应保留（重复 title 应失败）");

                // 触发器保留且可用：delta 插入后 audit 应有记录
                var auditCount = await session.ExecuteSqlAsync("SELECT COUNT(*) FROM audit", 1).ConfigureAwait(false);
                Check(failures, Convert.ToInt64(auditCount.Statements[0].Result.Rows[0][0]) >= 1,
                    "SQLite 重建后触发器未生效");

                // 原生简单加列
                var simpleCols = await session.GetColumnsAsync("main", "customers2").ConfigureAwait(false);
                var simpleEdits = simpleCols.Select(c => new DbColumnEdit
                {
                    Original = c, Name = c.Name, ColumnType = c.ColumnType, AllowNull = c.AllowNull,
                    PrimaryKey = c.IsPrimaryKey, AutoIncrement = c.IsAutoIncrement,
                    DefaultValue = c.HasDefault ? c.DefaultValue : ""
                }).ToList();
                simpleEdits.Add(new DbColumnEdit { Name = "memo", ColumnType = "TEXT", AllowNull = true });
                var simple = DbTableDdlBuilder.BuildAlterTable("main", "customers2", simpleCols, simpleEdits,
                    new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(),
                    new List<DbForeignKeyEdit>(), new DbTableDesignContext
                    {
                        Kind = DbProviderKind.Sqlite, ServerVersion = session.ServerVersion
                    });
                Check(failures, simple.Success && simple.Mode == DbDdlExecutionMode.SplitSql &&
                                simple.Sql.Contains("ADD COLUMN"),
                    "SQLite 联调简单加列应走原生 ALTER：" + simple.Error + " / " + simple.Sql);
                if (simple.Success)
                {
                    await session.ExecuteTableDdlAsync(simple).ConfigureAwait(false);
                    var simpleAfter = await session.GetColumnsAsync("main", "customers2").ConfigureAwait(false);
                    Check(failures, simpleAfter.Any(c => c.Name == "memo"), "SQLite 原生加列未生效");
                }
            }
        }
        catch (Exception ex)
        {
            failures.Add("SQLite 会话联调异常：" + ex.GetType().Name + "：" + ex.Message);
            return;
        }

        // 重新打开文件库：数据持久化 + 只读连接拦截写语句
        var reopen = new DbConnectionProfile { ProviderId = "sqlite", Database = dbPath };
        await using (var session = await DbSession.OpenAsync(reopen, "").ConfigureAwait(false))
        {
            Check(failures, await session.CountRowsAsync("main", "orders").ConfigureAwait(false) == 4,
                "SQLite 重启后应仍有 4 行");
        }

        var readOnly = new DbConnectionProfile { ProviderId = "sqlite", Database = dbPath, ReadOnly = true };
        await using (var session = await DbSession.OpenAsync(readOnly, "").ConfigureAwait(false))
        {
            Check(failures, session.ReadOnly, "SQLite 只读连接标记未生效");
            await session.ExecuteRawAsync("SELECT COUNT(*) FROM orders", 1).ConfigureAwait(false);
            bool blocked = false;
            try
            {
                await session.ExecuteRawAsync("INSERT INTO orders (name, amount) VALUES ('ro', 0)", 1).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                blocked = ex.Message.Contains("只读");
            }
            Check(failures, blocked, "SQLite 只读连接应拦截 INSERT");
        }
    }

    // ==================== HBase（本地模拟 REST 网关） ====================

    private sealed class MockHBaseServer : IDisposable
    {
        private readonly System.Net.Sockets.TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private volatile bool _scannerServed;

        public int Port { get; }

        public MockHBaseServer()
        {
            _listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                System.Net.Sockets.TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

        private async Task HandleAsync(System.Net.Sockets.TcpClient client)
        {
            try
            {
                using (client)
                using (var stream = client.GetStream())
                {
                    var buffer = new MemoryStream();
                    var chunk = new byte[4096];
                    int headerEnd = -1;
                    while (headerEnd < 0)
                    {
                        int read = await stream.ReadAsync(chunk, 0, chunk.Length).ConfigureAwait(false);
                        if (read <= 0) return;
                        buffer.Write(chunk, 0, read);
                        headerEnd = IndexOfHeaderEnd(buffer.GetBuffer(), (int)buffer.Length);
                    }
                    byte[] raw = buffer.GetBuffer();
                    int total = (int)buffer.Length;
                    string head = Encoding.ASCII.GetString(raw, 0, headerEnd);
                    string[] lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
                    string[] first = lines[0].Split(' ');
                    string method = first[0];
                    string path = first.Length > 1 ? first[1] : "/";
                    int query = path.IndexOf('?');
                    if (query >= 0) path = path[..query];
                    int contentLength = 0;
                    foreach (string line in lines.Skip(1))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            int.TryParse(line["Content-Length:".Length..].Trim(), out contentLength);
                    }
                    int bodyStart = headerEnd + 4;
                    while (total - bodyStart < contentLength)
                    {
                        int read = await stream.ReadAsync(chunk, 0, chunk.Length).ConfigureAwait(false);
                        if (read <= 0) break;
                        buffer.Write(chunk, 0, read);
                        raw = buffer.GetBuffer();
                        total = (int)buffer.Length;
                    }

                    int status = 200;
                    string reason = "OK";
                    string contentType = "application/json";
                    string extra = "";
                    string body;
                    switch (method + " " + path)
                    {
                        case "GET /version":
                            contentType = "text/plain";
                            body = "2.4.17";
                            break;
                        case "GET /namespaces":
                            body = "[\"default\",\"ns1\"]";
                            break;
                        case "GET /namespaces/default/tables":
                            body = "[\"default:users\",\"default:orders\"]";
                            break;
                        case "GET /namespaces/ns1/tables":
                            body = "[\"ns1:events\"]";
                            break;
                        case "GET /users/schema":
                            body = "{\"name\":\"users\",\"columns\":[{\"name\":\"cf1\"},{\"name\":\"cf2\"}]}";
                            break;
                        case "PUT /users/scanner":
                            _scannerServed = false;
                            status = 201;
                            reason = "Created";
                            body = "{\"id\":\"s1\"}";
                            extra = "Location: /users/scanner/s1\r\n";
                            break;
                        case "GET /users/scanner/s1":
                            if (_scannerServed)
                            {
                                body = "[]";
                            }
                            else
                            {
                                _scannerServed = true;
                                body = "[{\"Row\":[{\"key\":\"" + B64("row1") + "\",\"cell\":[" +
                                       "{\"column\":\"" + B64("cf1:name") + "\",\"$\":\"" + B64("张三") + "\"}," +
                                       "{\"column\":\"" + B64("cf2:age") + "\",\"$\":\"" + B64("30") + "\"}]}]}," +
                                       "{\"Row\":[{\"key\":\"" + B64("row2") + "\",\"cell\":[" +
                                       "{\"column\":\"" + B64("cf1:name") + "\",\"$\":\"" + B64("李四") + "\"}," +
                                       "{\"column\":\"" + B64("cf1:bin") + "\",\"$\":\"AAECAw==\"}]}]}]";
                            }
                            break;
                        case "DELETE /users/scanner/s1":
                            body = "";
                            break;
                        default:
                            status = 404;
                            reason = "Not Found";
                            body = "not found";
                            break;
                    }
                    byte[] payload = Encoding.UTF8.GetBytes(body);
                    string response = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {contentType}\r\n" +
                                      $"Content-Length: {payload.Length}\r\n{extra}Connection: close\r\n\r\n";
                    byte[] headerBytes = Encoding.ASCII.GetBytes(response);
                    await stream.WriteAsync(headerBytes, 0, headerBytes.Length).ConfigureAwait(false);
                    if (payload.Length > 0)
                        await stream.WriteAsync(payload, 0, payload.Length).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                }
            }
            catch
            {
                // 模拟服务端忽略单次连接错误
            }
        }

        private static int IndexOfHeaderEnd(byte[] data, int length)
        {
            for (int i = 0; i + 3 < length; i++)
            {
                if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10) return i;
            }
            return -1;
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
        }
    }

    private static async Task HBaseMockAsync(List<string> failures)
    {
        using var server = new MockHBaseServer();
        var profile = new DbConnectionProfile
        {
            Name = "联调 HBase（模拟 REST）",
            ProviderId = "hbase",
            Host = "127.0.0.1",
            Port = server.Port,
            Database = "default",
            ConnectTimeoutSeconds = 5
        };
        try
        {
            await using var session = await DbSession.OpenAsync(profile, "").ConfigureAwait(false);
            Check(failures, session.Kind == DbProviderKind.HBase, "HBase 会话类型不对");
            Check(failures, session.ServerVersion == "2.4.17", "HBase 版本号不对：" + session.ServerVersion);
            Check(failures, session.CurrentDatabase == "default", "HBase 默认命名空间不对：" + session.CurrentDatabase);
            Check(failures, session.SupportsSql == false && session.SupportsTableEditing == false &&
                            session.SupportsTransactions == false && session.SupportsQueryBuilder == false,
                "HBase 能力开关应全部关闭");

            var namespaces = await session.GetDatabasesAsync().ConfigureAwait(false);
            Check(failures, namespaces.Contains("default") && namespaces.Contains("ns1"),
                "HBase 命名空间列表不对：" + string.Join(",", namespaces));
            var tables = await session.GetTablesAsync("default").ConfigureAwait(false);
            Check(failures, tables.Any(t => t.Name == "users") && tables.Any(t => t.Name == "orders"),
                "HBase 表列表不对：" + string.Join(",", tables.Select(t => t.Name)));
            var nsTables = await session.GetTablesAsync("ns1").ConfigureAwait(false);
            Check(failures, nsTables.Count == 1 && nsTables[0].Name == "events",
                "HBase 命名空间 ns1 的表列表不对：" + string.Join(",", nsTables.Select(t => t.Name)));

            var columns = await session.GetColumnsAsync("default", "users").ConfigureAwait(false);
            Check(failures, columns.Count == 2 && columns[0].Name == "cf1" && columns[1].Name == "cf2",
                "HBase 列族元数据不对：" + string.Join(",", columns.Select(c => c.Name)));
            string ddl = await session.GetTableDdlAsync("default", "users", false).ConfigureAwait(false);
            Check(failures, ddl.Contains("cf1") && ddl.Contains("columns"), "HBase 表结构文本不对：" + ddl);

            var data = await session.QueryTableAsync("default", "users", null, null, null, 1, 10).ConfigureAwait(false);
            string cols = string.Join(",", data.Columns.Select(c => c.Name));
            Check(failures, cols == "__rowkey__,cf1:name,cf2:age,cf1:bin", "HBase 扫描列不对：" + cols);
            Check(failures, data.Rows.Count == 2 &&
                            Convert.ToString(data.Rows[0][0]) == "row1" &&
                            Convert.ToString(data.Rows[0][1]) == "张三" &&
                            Convert.ToString(data.Rows[0][2]) == "30" &&
                            Convert.ToString(data.Rows[1][1]) == "李四" &&
                            Convert.ToString(data.Rows[1][3])!.StartsWith("0x00010203", StringComparison.Ordinal),
                "HBase 扫描行数据不对：" + string.Join(" | ", data.Rows.Select(r => string.Join(",", r))));
            Check(failures, !data.Truncated, "HBase 扫描 2 行不应标记截断");

            var filtered = await session.QueryTableAsync("default", "users", new[] { "cf1" }, null, null, 1, 10)
                .ConfigureAwait(false);
            string filteredCols = string.Join(",", filtered.Columns.Select(c => c.Name));
            Check(failures, filteredCols == "__rowkey__,cf1:name,cf1:bin",
                "HBase 按列族筛选列不对：" + filteredCols);

            var page1 = await session.QueryTableAsync("default", "users", null, null, null, 1, 1).ConfigureAwait(false);
            var page2 = await session.QueryTableAsync("default", "users", null, null, null, 2, 1).ConfigureAwait(false);
            Check(failures, page1.Rows.Count == 1 && Convert.ToString(page1.Rows[0][0]) == "row1" && page1.Truncated &&
                            page2.Rows.Count == 1 && Convert.ToString(page2.Rows[0][0]) == "row2",
                "HBase 分页扫描不对");

            bool whereRejected = false;
            try { await session.QueryTableAsync("default", "users", null, "age > 1", null, 1, 10).ConfigureAwait(false); }
            catch (NotSupportedException) { whereRejected = true; }
            Check(failures, whereRejected, "HBase 应拒绝 WHERE 条件");

            bool sqlRejected = false;
            try { await session.ExecuteSqlAsync("SELECT * FROM users", 10).ConfigureAwait(false); }
            catch (NotSupportedException) { sqlRejected = true; }
            Check(failures, sqlRejected, "HBase 应拒绝 SQL 执行");
        }
        catch (Exception ex)
        {
            failures.Add("HBase 模拟联调异常：" + ex.GetType().Name + "：" + ex.Message);
        }
    }

    private static void Check(List<string> failures, bool ok, string message)
    {
        if (!ok) failures.Add(message);
    }
}
