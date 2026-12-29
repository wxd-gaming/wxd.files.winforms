using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 数据库实时验收：命令行 <c>--db-acceptance &lt;输出目录&gt; &lt;主机&gt; &lt;端口&gt; &lt;用户&gt; &lt;密码&gt; &lt;库名&gt;</c> 触发。
    /// 面向真实 MariaDB / MySQL 服务：
    /// 1) 直接通过会话层执行元数据/查询/事务/用户权限/进程 KILL 等读写校验；
    /// 2) 在真实 DbWindow 上手动触发连接、展开对象树、打开表数据与 SQL 页签执行查询、查询构建器、
    ///    导出与备份记录、按恢复模式把备份恢复到目标库、执行 SQL 文件、运维对象四类读取编辑、
    ///    会话进程列表、用户与权限（含授权预览）、表结构、CSV 导入，并逐窗截图留档。
    /// 运行前会备份并在结束时还原 .wxd-work 下的 db-*.json 状态文件；演示库与账号由外部脚本准备。
    /// </summary>
    internal static class DbLiveAcceptanceSelfTest
    {
        private sealed class Report
        {
            public readonly string OutDir;
            public readonly string ScreenDir;
            public readonly List<string> Failures = new();
            public readonly List<string> ScreenRows = new();
            private readonly StringBuilder _log = new();
            public int Checks;
            public int Screens;

            public Report(string outDir)
            {
                OutDir = outDir;
                ScreenDir = Path.Combine(outDir, "screens");
                Directory.CreateDirectory(ScreenDir);
                string progress = Path.Combine(outDir, "progress.log");
                try { File.WriteAllText(progress, $"start {DateTime.Now:HH:mm:ss}\r\n"); } catch { }
                _log.AppendLine($"数据库实时验收 {DateTime.Now:yyyy-MM-dd HH:mm:ss}  进程 {(Environment.Is64BitProcess ? "x64" : "x86")}");
                _log.AppendLine("路径 " + AppContext.BaseDirectory);
            }

            public void Section(string title)
            {
                _log.AppendLine().AppendLine("## " + title);
                try { File.AppendAllText(Path.Combine(OutDir, "progress.log"), "## " + title + "\r\n"); } catch { }
            }
            public void Line(string text) => _log.AppendLine("  " + text);

            public void Check(bool ok, string what)
            {
                Checks++;
                _log.AppendLine((ok ? "  [通过] " : "  [失败] ") + what);
                try { File.AppendAllText(Path.Combine(OutDir, "progress.log"), (ok ? "[通过] " : "[失败] ") + what + "\r\n"); } catch { }
                if (!ok) Failures.Add(what);
            }

            public void AddScreen(string name, string title, int w, int h, int visuals, int colors, double nonBg)
                => ScreenRows.Add($"| {name} | {title} | {w}x{h} | {visuals} | {colors} | {nonBg:P1} |");

            public void LogException(Exception ex)
            {
                Failures.Add("UI 线程未处理异常：" + ex.Message);
                _log.AppendLine("  [失败] UI 线程未处理异常：" + ex);
            }

            public string Write()
            {
                var sb = new StringBuilder();
                sb.AppendLine("# 数据库实时验收报告（MariaDB / MySQL）");
                sb.AppendLine();
                sb.AppendLine($"- 时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                sb.AppendLine($"- 检查项：{Checks} 项，失败 {Failures.Count} 项");
                sb.AppendLine($"- 截图：{Screens} 张（screens/ 目录）");
                sb.AppendLine();
                sb.AppendLine("| 截图 | 窗口标题 | 尺寸 | 可视元素 | 量化色数 | 非主色占比 |");
                sb.AppendLine("| --- | --- | --- | --- | --- | --- |");
                foreach (string row in ScreenRows) sb.AppendLine(row);
                sb.AppendLine();
                sb.AppendLine("## 细节");
                sb.AppendLine();
                sb.AppendLine("```");
                sb.AppendLine(_log.ToString());
                sb.AppendLine("```");
                if (Failures.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("## 失败清单");
                    sb.AppendLine();
                    foreach (string f in Failures) sb.AppendLine("- " + f);
                }
                string file = Path.Combine(OutDir, "db-acceptance-report.md");
                File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
                return file;
            }
        }

        private sealed class TreeNodeTag
        {
            public string Kind = "";
            public string Database = "";
            public string Table = "";
            public string Column = "";
            public string Label = "";
        }

        private static bool _hooked;

        public static async Task<string> RunAsync(string? outDir, string host, int port, string user,
            string password, string database)
        {
            outDir = string.IsNullOrWhiteSpace(outDir)
                ? Path.Combine(AppContext.BaseDirectory, ".wxd-work", "db-acceptance")
                : outDir;
            Directory.CreateDirectory(outDir);
            var r = new Report(outDir);
            r.Section("环境");
            r.Line($"目标 {host}:{port} 用户 {user} 库 {database}");
            r.Line("输出目录 " + outDir);

            string workDir = Path.Combine(AppContext.BaseDirectory, ".wxd-work");
            var snapshot = SnapshotDbState(workDir);
            Exception? threadError = null;
            void OnException(object sender, DispatcherUnhandledExceptionEventArgs e)
            {
                threadError = e.Exception;
                r.LogException(e.Exception);
                e.Handled = true;
            }
            if (!_hooked)
            {
                Application.Current.DispatcherUnhandledException += OnException;
                _hooked = true;
            }

            var profile = new DbConnectionProfile
            {
                Name = "验收 MariaDB",
                ProviderId = "mysql",
                Host = host,
                Port = port,
                Database = database,
                Username = user,
                PasswordCipher = DbCredentialProtector.Protect(password),
                SslMode = "Disabled",
                ConnectTimeoutSeconds = 10,
                Remark = "数据库实时验收自动创建，结束后还原"
            };

            try
            {
                var manager = new DbDriverManager(DbDriverCatalog.Mysql);
                bool driverReady = manager.IsInstalled || await manager.TryInstallFromLocalPackagesAsync();
                r.Check(driverReady, "MySQL / MariaDB 驱动已就绪：" + manager.InstallDirectory);

                if (driverReady)
                {
                    await RunDataLayerAsync(r, profile, password, database);
                    await RunUiAsync(r, profile, password, database);
                    await RunConnectionDialogAsync(r, profile, password, database);
                }
            }
            catch (Exception ex)
            {
                r.Check(false, "验收异常：" + ex.GetType().Name + "：" + ex.Message);
            }
            finally
            {
                try { await CleanupDatabaseAsync(profile, password, database); }
                catch (Exception ex) { r.Line("清理演示库时忽略：" + ex.Message); }
                RestoreDbState(workDir, snapshot);
                if (_hooked)
                {
                    Application.Current.DispatcherUnhandledException -= OnException;
                    _hooked = false;
                }
                if (threadError != null) r.Line("最后捕获的 UI 线程异常：" + threadError.Message);
            }

            string file = r.Write();
            Console.WriteLine($"数据库实时验收完成：检查 {r.Checks} 项，失败 {r.Failures.Count} 项，截图 {r.Screens} 张");
            Console.WriteLine("报告: " + file);
            Environment.ExitCode = r.Failures.Count == 0 ? 0 : 1;
            return file;
        }

        // ==================== 第一层：会话层直连校验 ====================

        private static async Task RunDataLayerAsync(Report r, DbConnectionProfile profile, string password, string database)
        {
            r.Section("会话层 · 连接与元数据");
            await using var session = await DbSession.OpenAsync(profile, password);
            r.Check(session.IsOpen, "DbSession.OpenAsync 连接成功");
            r.Check(session.ServerVersion.IndexOf("MariaDB", StringComparison.OrdinalIgnoreCase) >= 0,
                "服务端为 MariaDB：" + session.ServerVersion);
            r.Check(session.ConnectionId > 0, "取得当前连接 ID：" + session.ConnectionId);
            r.Check(string.Equals(session.CurrentDatabase, database, StringComparison.OrdinalIgnoreCase),
                "会话当前库为 " + database);

            var databases = await session.GetDatabasesAsync();
            r.Check(databases.Contains(database), "数据库列表包含 " + database);
            r.Check(databases.Contains("wxd_accept2"), "数据库列表包含第二库 wxd_accept2");

            var tables = await session.GetTablesAsync(database);
            string[] names = tables.Select(t => t.Name).ToArray();
            r.Check(names.Contains("users") && names.Contains("orders") && names.Contains("import_target"),
                "表清单包含 users / orders / import_target（" + string.Join(",", names) + "）");
            var summaryView = tables.FirstOrDefault(t => t.Name == "v_order_summary");
            r.Check(summaryView != null && summaryView.IsView, "视图 v_order_summary 被识别为 VIEW");
            var ordersTable = tables.FirstOrDefault(t => t.Name == "orders");
            r.Check(ordersTable != null && ordersTable.Engine.Equals("InnoDB", StringComparison.OrdinalIgnoreCase),
                "orders 引擎为 InnoDB");
            r.Check(ordersTable != null && ordersTable.Comment.Contains("验收订单表"), "orders 表注释读回正确");

            var cols = await session.GetColumnsAsync(database, "orders");
            r.Check(cols.Count == 6, "orders 读取到 6 列（实际 " + cols.Count + "）");
            var idCol = cols.FirstOrDefault(c => c.Name == "id");
            r.Check(idCol != null && idCol.IsPrimaryKey && idCol.IsAutoIncrement, "id 列为主键且自增");
            var amountCol = cols.FirstOrDefault(c => c.Name == "amount");
            r.Check(amountCol != null && !amountCol.AllowNull && amountCol.ColumnType.StartsWith("decimal"),
                "amount 列 decimal 且非空：" + amountCol?.ColumnType);
            var remarkCol = cols.FirstOrDefault(c => c.Name == "remark");
            r.Check(remarkCol != null && remarkCol.AllowNull, "remark 列允许 NULL");

            var indexes = await session.GetIndexesAsync(database, "orders");
            r.Check(indexes.Any(i => i.Primary), "orders 存在主键索引");
            r.Check(indexes.Any(i => i.Name == "idx_orders_user" && !i.Unique), "orders 存在普通索引 idx_orders_user");
            r.Check(indexes.Any(i => i.Name == "idx_orders_status_amount"), "orders 存在联合索引 idx_orders_status_amount");

            var fks = await session.GetForeignKeysAsync(database, "orders");
            var fk = fks.FirstOrDefault(f => f.Name == "fk_orders_user");
            r.Check(fk != null, "orders 外键 fk_orders_user 已读回");
            r.Check(fk != null && fk.ReferencedTable == "users" && fk.ReferencedColumns.Contains("id"),
                "外键指向 users(id)");
            r.Check(fk != null && fk.OnDelete.Contains("CASCADE", StringComparison.OrdinalIgnoreCase),
                "外键 ON DELETE CASCADE");

            string ordersDdl = await session.GetTableDdlAsync(database, "orders", false);
            r.Check(ordersDdl.Contains("CREATE TABLE") && ordersDdl.Contains("fk_orders_user"),
                "SHOW CREATE TABLE 返回 orders 完整 DDL");
            string viewDdl = await session.GetTableDdlAsync(database, "v_order_summary", true);
            r.Check(viewDdl.Contains("VIEW") && viewDdl.Contains("v_order_summary"), "SHOW CREATE VIEW 返回视图定义");
            string dbDdl = await session.GetDatabaseDdlAsync(database);
            r.Check(dbDdl.Contains("CREATE DATABASE") && dbDdl.Contains(database), "SHOW CREATE DATABASE 正常");

            var charsets = await session.GetCharsetsAsync();
            r.Check(charsets.Any(c => c.Name == "utf8mb4"), "字符集列表包含 utf8mb4");
            var collations = await session.GetCollationsAsync();
            r.Check(collations.Any(c => c.Name == "utf8mb4_general_ci"), "排序规则列表包含 utf8mb4_general_ci");

            var infos = await session.GetDatabaseInfosAsync();
            var dbInfo = infos.FirstOrDefault(i => i.Name == database);
            r.Check(dbInfo != null && dbInfo.TableCount >= 3 && dbInfo.ViewCount >= 2,
                $"库明细统计表 {dbInfo?.TableCount} / 视图 {dbInfo?.ViewCount}");
            var status = await session.GetServerStatusAsync();
            r.Check(status.ThreadsConnected >= 1 && status.MaxConnections > 0 && status.UptimeSeconds > 0,
                $"服务器状态：连接 {status.ThreadsConnected}，上限 {status.MaxConnections}，运行 {status.UptimeSeconds}s");

            r.Section("会话层 · 查询 / 事务 / 只读 / 管理 SQL");
            var query = await session.ExecuteSqlAsync(
                "SELECT u.name, COUNT(o.id) AS cnt, SUM(o.amount) AS total " +
                "FROM wxd_accept.orders o JOIN wxd_accept.users u ON u.id = o.user_id " +
                "GROUP BY u.name ORDER BY total DESC");
            var stmt = query.Statements.FirstOrDefault();
            r.Check(stmt != null && stmt.Result.Rows.Count == 3, "聚合查询返回 3 行");
            r.Check(stmt != null && stmt.Result.Rows[0].Length >= 3 &&
                    Convert.ToString(stmt.Result.Rows[0][0]) == "李四" &&
                    Math.Abs(Convert.ToDecimal(stmt.Result.Rows[0][2]) - 1044.99m) < 0.001m,
                "首行中文姓名与金额正确（李四 / 1044.99）");
            r.Check(stmt != null && stmt.Result.Columns.Count == 3 && stmt.StatementType == "SELECT",
                "结果列元数据与语句类型正确");

            var script = await session.ExecuteScriptAsync("SELECT 1 AS a;\nSELECT 2 AS b;");
            r.Check(script.Statements.Count == 2 && Convert.ToInt32(script.Statements[1].Result.Rows[0][0]) == 2,
                "多语句脚本按批执行并返回 2 个结果集");

            bool errorCaught = false;
            try { await session.ExecuteSqlAsync("SELECT * FROM wxd_accept.no_such_table"); }
            catch (DbQueryException ex)
            {
                errorCaught = ex.Partial != null && ex.Partial.Statements.Any(s => s.Error.Length > 0);
            }
            r.Check(errorCaught, "查询不存在的表抛出 DbQueryException 并保留服务端错误");

            try
            {
                await session.ExecuteSqlAsync("DROP TABLE IF EXISTS wxd_accept.acc_scratch");
                await session.ExecuteSqlAsync(
                    "CREATE TABLE wxd_accept.acc_scratch (id INT NOT NULL PRIMARY KEY, note VARCHAR(50) NOT NULL) ENGINE=InnoDB");
                var tx = await session.ExecuteTransactionAsync(new[]
                {
                    "INSERT INTO wxd_accept.acc_scratch VALUES (1, 'a')",
                    "INSERT INTO wxd_accept.acc_scratch VALUES (2, 'b')"
                });
                r.Check(tx.Count == 2 && tx[0] == 1 && tx[1] == 1, "ExecuteTransactionAsync 提交两条 INSERT，影响行数各 1");

                await session.BeginManualTransactionAsync();
                r.Check(session.HasManualTransaction, "手动事务已开启");
                await session.ExecuteSqlAsync("INSERT INTO wxd_accept.acc_scratch VALUES (99, 'rollback')");
                await session.RollbackManualTransactionAsync();
                r.Check(!session.HasManualTransaction, "手动事务已回滚并清除状态");
                var countAfter = await session.ExecuteSqlAsync("SELECT COUNT(*) FROM wxd_accept.acc_scratch");
                r.Check(Convert.ToInt64(countAfter.Statements[0].Result.Rows[0][0]) == 2,
                    "回滚后表内仍为 2 行（未提交数据未生效）");
            }
            finally
            {
                try { await session.ExecuteSqlAsync("DROP TABLE IF EXISTS wxd_accept.acc_scratch"); } catch { }
            }

            // 只读连接拦截写语句、放行 SELECT
            var readOnlyProfile = new DbConnectionProfile
            {
                Name = profile.Name,
                Host = profile.Host,
                Port = profile.Port,
                Database = profile.Database,
                Username = profile.Username,
                PasswordCipher = profile.PasswordCipher,
                SslMode = profile.SslMode,
                ConnectTimeoutSeconds = profile.ConnectTimeoutSeconds,
                ReadOnly = true
            };
            await using (var ro = await DbSession.OpenAsync(readOnlyProfile, password))
            {
                r.Check(ro.ReadOnly, "只读连接标记生效");
                var roSelect = await ro.ExecuteSqlAsync("SELECT COUNT(*) FROM wxd_accept.orders");
                r.Check(Convert.ToInt64(roSelect.Statements[0].Result.Rows[0][0]) == 5, "只读连接允许 SELECT");
                bool blocked = false;
                try { await ro.ExecuteSqlAsync("DELETE FROM wxd_accept.orders WHERE id = 1"); }
                catch (InvalidOperationException) { blocked = true; }
                r.Check(blocked, "只读连接拦截 DELETE 写语句");
            }

            // 用户权限目录 SQL 在真实服务端执行
            string grants = await ShowGrantsAsync(session, "wxd_app", "%");
            r.Check(grants.Contains("GRANT") && grants.Contains("wxd_accept"), "SHOW GRANTS 返回 wxd_app 授权");
            try
            {
                await session.ExecuteSqlAsync(DbUserCatalog.CreateUserSql("wxd_acc_tmp", "%", "Tmp#2026"));
                await session.ExecuteSqlAsync(DbUserCatalog.ChangePasswordSql("wxd_acc_tmp", "%", "Tmp#2027"));
                await session.ExecuteSqlAsync(DbUserCatalog.GrantSql("wxd_acc_tmp", "%", new[] { "SELECT" },
                    DbPrivilegeScope.Database, database, null, false));
                string tmpGrants = await ShowGrantsAsync(session, "wxd_acc_tmp", "%");
                r.Check(tmpGrants.Contains("SELECT") && tmpGrants.Contains("`" + database + "`.*"),
                    "临时账号授权后 SHOW GRANTS 含库级 SELECT");
                await session.ExecuteSqlAsync(DbUserCatalog.RevokeSql("wxd_acc_tmp", "%", new[] { "SELECT" },
                    DbPrivilegeScope.Database, database, null));
                string tmpGrants2 = await ShowGrantsAsync(session, "wxd_acc_tmp", "%");
                r.Check(!tmpGrants2.Contains("SELECT ON `" + database + "`"),
                    "临时账号回收后已无库级 SELECT");
            }
            finally
            {
                try { await session.ExecuteSqlAsync(DbUserCatalog.DropUserSql("wxd_acc_tmp", "%")); } catch { }
            }

            // 运维对象目录：四类对象在真实服务端读取定义
            r.Check(await OpsReadableAsync(session, "Trigger", database, "trg_orders_bi"), "运维对象：触发器 trg_orders_bi 可列出并读取定义");
            r.Check(await OpsReadableAsync(session, "Procedure", database, "sp_user_total"), "运维对象：存储过程 sp_user_total 可列出并读取定义");
            r.Check(await OpsReadableAsync(session, "Function", database, "fn_order_count"), "运维对象：函数 fn_order_count 可列出并读取定义");
            r.Check(await OpsReadableAsync(session, "Event", database, "ev_noop"), "运维对象：事件 ev_noop 可列出并读取定义");

            // 进程列表与 KILL
            await using var helper = await DbSession.OpenAsync(new DbConnectionProfile
            {
                Name = "验收辅助会话",
                Host = profile.Host,
                Port = profile.Port,
                Database = profile.Database,
                Username = profile.Username,
                PasswordCipher = profile.PasswordCipher,
                SslMode = profile.SslMode,
                ConnectTimeoutSeconds = profile.ConnectTimeoutSeconds
            }, password);
            var processResult = await session.ExecuteSqlAsync("SHOW FULL PROCESSLIST");
            var processes = DbProcessCatalog.Parse(processResult.Statements[0].Result);
            r.Check(processes.Any(p => p.Id == session.ConnectionId), "进程列表包含当前会话 ID");
            r.Check(processes.Any(p => p.Id == helper.ConnectionId), "进程列表包含辅助会话 ID");
            await session.ExecuteSqlAsync(DbProcessCatalog.KillSql(helper.ConnectionId, queryOnly: false));
            bool helperDead = false;
            try
            {
                for (int i = 0; i < 20 && !helperDead; i++)
                {
                    await Task.Delay(100);
                    try { await helper.ExecuteSqlAsync("SELECT 1"); } catch { helperDead = true; }
                }
            }
            catch { helperDead = true; }
            r.Check(helperDead, "KILL 辅助会话后该会话无法继续查询");
        }

        private static async Task<string> ShowGrantsAsync(DbSession session, string user, string host)
        {
            var result = await session.ExecuteSqlAsync(DbUserCatalog.ShowGrantsSql(user, host));
            return DbUserCatalog.GrantsText(result.Statements[0].Result);
        }

        private static async Task<bool> OpsReadableAsync(DbSession session, string kindName, string database, string objectName)
        {
            DbOpsKind kind = (DbOpsKind)Enum.Parse(typeof(DbOpsKind), kindName);
            var list = await session.ExecuteSqlAsync(DbOpsCatalog.ListSql(kind, database));
            if (list.Statements.Count == 0 || list.Statements[0].Error.Length > 0) return false;
            var result = list.Statements[0].Result;
            if (DbOpsCatalog.FirstName(result) == null) return false;
            bool listed = result.Rows.Any(r => r.Length > 0 && Convert.ToString(r[0]) == objectName);
            if (!listed) return false;
            var show = await session.ExecuteSqlAsync(DbOpsCatalog.ShowCreateSql(kind, database, objectName));
            if (show.Statements.Count == 0 || show.Statements[0].Error.Length > 0) return false;
            string? ddl = DbOpsCatalog.ExtractDdl(show.Statements[0].Result);
            return !string.IsNullOrWhiteSpace(ddl) && ddl!.IndexOf("CREATE", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ==================== 第二层：真实 DbWindow 与对话框 ====================

        private static async Task RunUiAsync(Report r, DbConnectionProfile profile, string password, string database)
        {
            r.Section("数据库窗口 · 真实连接与对象树");
            string workDir = Path.Combine(AppContext.BaseDirectory, ".wxd-work");
            Directory.CreateDirectory(workDir);
            var store = new DbProfileStore();
            string error = "";
            r.Check(store.Save(new List<DbConnectionProfile> { profile }, out error), "写入验收连接配置" + (error.Length > 0 ? "：" + error : ""));
            foreach (string f in new[] { "db-ui-state.json", "db-backups.json", "db-sql-history.json" })
                TryDelete(Path.Combine(workDir, f));

            DbWindow? win = null;
            try
            {
                win = new DbWindow { ShowActivated = false };
                win.Show();
                await WaitUntilAsync(() => win.IsLoaded);
                var host = (IDbWorkspaceHost)win;
                await PumpAsync(300);
                r.Check(host.Session == null, "打开窗口后不自动连接（连接由用户手动触发）");
                // 窗口已不再自动连接：这里显式触发一次，等价于用户双击连接节点
                var target = host.Profiles.FirstOrDefault(p => string.Equals(p.Id, profile.Id, StringComparison.Ordinal)) ?? profile;
                await host.ConnectAsync(target);
                bool connected = await WaitUntilAsync(() => host.Session != null, 20000);
                r.Check(connected, "手动触发连接 MariaDB 成功");
                var session = host.Session;
                if (session == null)
                {
                    var st = FindById(win, "dbStatus") as TextBlock;
                    r.Line("连接失败状态：" + st?.Text);
                    return;
                }
                var connInfo = FindById(win, "dbConnInfo") as TextBlock;
                r.Check(connInfo != null && connInfo.Text.Contains("MariaDB"),
                    "连接信息栏显示 MariaDB 版本：" + connInfo?.Text);
                r.Check(connInfo != null && connInfo.Text.Contains(":" + profile.Port),
                    "连接信息栏显示端口 " + profile.Port);
                r.Check(connInfo != null && connInfo.Text.Contains("当前库 " + database),
                    "连接信息栏显示当前库 " + database);
                r.Check(win.Title.Contains("数据库"), "窗口标题：" + win.Title);
                await PumpAsync(300);
                await CaptureAsync(r, win, "db-live-01-connected");

                bool dbsLoaded = await WaitUntilAsync(() => FindTreeNode(win, t => t.Kind == "Database" && t.Database == database) != null, 10000);
                r.Check(dbsLoaded, "连接节点自动展开并加载数据库列表");
                var dbNode = FindTreeNode(win, t => t.Kind == "Database" && t.Database == database);
                if (dbNode != null) dbNode.IsExpanded = true;
                bool tablesLoaded = await WaitUntilAsync(() => FindTreeNode(win, t => t.Kind == "Table" && t.Table == "orders") != null, 10000);
                r.Check(tablesLoaded, "展开库节点读取真实表清单");
                r.Check(FindTreeNode(win, t => t.Kind == "Table" && t.Table == "users") != null, "树包含表 users");
                r.Check(FindTreeNode(win, t => t.Kind == "Table" && t.Table == "import_target") != null, "树包含表 import_target");
                r.Check(FindTreeNode(win, t => t.Kind == "Table" && t.Table == "v_order_summary") != null, "树包含视图 v_order_summary");
                r.Check(FindTreeNode(win, t => t.Kind == "Table" && t.Table == "v_big_orders") != null, "树包含视图 v_big_orders");
                var ordersNode = FindTreeNode(win, t => t.Kind == "Table" && t.Table == "orders");
                if (ordersNode != null) ordersNode.IsExpanded = true;
                bool colsLoaded = await WaitUntilAsync(() => FindTreeNode(win, t => t.Kind == "Column" && t.Table == "orders" && t.Column == "amount") != null, 8000);
                r.Check(colsLoaded, "展开 orders 读取真实列（含 amount）");
                r.Check(FindTreeNode(win, t => t.Kind == "Index" && t.Table == "orders" && t.Label == "PRIMARY") != null, "orders 子节点包含主键索引 PRIMARY");
                await PumpAsync(250);
                await CaptureAsync(r, win, "db-live-02-tree");

                // 连接节点右键「刷新」：别的客户端新建/删除表后，不必断开重连就能在树里看到
                r.Section("数据库窗口 · 连接节点刷新");
                string probeTable = "acc_refresh_probe";
                try
                {
                    await session.ExecuteSqlAsync($"DROP TABLE IF EXISTS `{database}`.`{probeTable}`");
                    await session.ExecuteSqlAsync($"CREATE TABLE `{database}`.`{probeTable}` (id INT PRIMARY KEY)");
                    r.Check(FindTreeNode(win, t => t.Kind == "Table" && t.Table == probeTable) == null,
                        "刷新前树里没有外部新建的表 " + probeTable);
                    await (Task)InvokePrivate(win, "RefreshConnectionAsync", target)!;
                    bool probeShown = await WaitUntilAsync(() =>
                        FindTreeNode(win, t => t.Kind == "Table" && t.Table == probeTable) != null, 10000);
                    r.Check(probeShown, "连接刷新后树里出现外部新建的表 " + probeTable);
                    r.Check(FindTreeNode(win, t => t.Kind == "Table" && t.Table == "orders") != null, "刷新后原有表 orders 仍在");
                    var refreshedOrders = FindTreeNode(win, t => t.Kind == "Table" && t.Table == "orders");
                    if (refreshedOrders != null) refreshedOrders.IsExpanded = true;
                    bool colsStill = await WaitUntilAsync(() =>
                        FindTreeNode(win, t => t.Kind == "Column" && t.Table == "orders" && t.Column == "amount") != null, 8000);
                    r.Check(colsStill, "刷新后已展开的表仍保留列节点");
                    await session.ExecuteSqlAsync($"DROP TABLE IF EXISTS `{database}`.`{probeTable}`");
                    await (Task)InvokePrivate(win, "RefreshConnectionAsync", target)!;
                    bool probeGone = await WaitUntilAsync(() =>
                        FindTreeNode(win, t => t.Kind == "Table" && t.Table == probeTable) == null, 10000);
                    r.Check(probeGone, "再次刷新后已删除的表从树里消失");
                }
                finally
                {
                    try { await session.ExecuteSqlAsync($"DROP TABLE IF EXISTS `{database}`.`{probeTable}`"); } catch { }
                }

                // 表数据页签
                r.Section("数据库窗口 · 表数据与 SQL 页签");
                await (Task)InvokePrivate(win, "OpenTableTabAsync", database, "orders", false)!;
                var current = InvokePrivate(win, "CurrentTab") as IDbWorkspaceTab;
                r.Check(current is DbTableDataView, "打开 orders 数据页签");
                bool dataLoaded = await WaitUntilAsync(() => current != null && current.GetStatus().RowsText.Contains("5 行"), 10000);
                r.Check(dataLoaded, "表数据读取到 5 行：" + current?.GetStatus().RowsText);
                r.Check(current != null && current.GetStatus().SqlText.Contains("orders"), "数据页查询指向 orders");
                await PumpAsync(250);
                await CaptureAsync(r, win, "db-live-03-table-data");

                var sqlView = (DbSqlTabView)InvokePrivate(win, "OpenSqlTab")!;
                sqlView.SetSql(
                    "SELECT u.name, COUNT(*) AS order_count, SUM(o.amount) AS total\n" +
                    "FROM wxd_accept.orders o\n" +
                    "JOIN wxd_accept.users u ON u.id = o.user_id\n" +
                    "GROUP BY u.name\n" +
                    "ORDER BY total DESC;");
                await sqlView.RunAsync();
                var sqlStatus = sqlView.GetStatus();
                r.Check(sqlStatus.RowsText.Contains("返回 3 行"), "SQL 页签执行聚合查询返回 3 行：" + sqlStatus.RowsText);
                r.Check(!string.IsNullOrEmpty(sqlStatus.ElapsedText), "SQL 页签显示执行耗时：" + sqlStatus.ElapsedText);
                r.Check(sqlStatus.HasPaging == false && sqlStatus.CanExport, "SQL 结果可导出且非分页");
                await PumpAsync(250);
                await CaptureAsync(r, win, "db-live-04-sql-result");

                // 查询构建器（真实库）
                r.Section("数据库窗口 · 查询构建器（真实库）");
                var qbDrive = DriveModalAsync<DbQueryBuilderDialog>(r, "查询构建器", async dlg =>
                {
                    var dbCombo = FindById(dlg, "dbQueryDatabase") as ComboBox;
                    bool comboReady = await WaitUntilAsync(() =>
                        dbCombo != null && dbCombo.Items.Count >= 2 && (dbCombo.SelectedItem as string) == database, 8000);
                    r.Check(comboReady, "查询构建器读取到真实数据库列表并默认选中 " + database);
                    bool tableCheck = await WaitUntilAsync(() => FindById(dlg, "dbQueryTable_orders") is CheckBox, 8000);
                    r.Check(tableCheck, "查询构建器列出真实表 orders");
                    r.Check(FindById(dlg, "dbQueryTable_v_order_summary") is CheckBox, "查询构建器列出真实视图 v_order_summary");
                    var check = FindById(dlg, "dbQueryTable_orders") as CheckBox;
                    if (check != null)
                    {
                        Toggle(check);
                        bool colReady = await WaitUntilAsync(() => FindById(dlg, "dbQueryCol_orders_amount") is CheckBox, 8000);
                        r.Check(colReady, "勾选表后读取真实列（含 amount）");
                        var preview = FindById(dlg, "dbQueryPreview") as TextBox;
                        await WaitUntilAsync(() => preview != null && preview.Text.Contains("orders"), 4000);
                        r.Check(preview != null && preview.Text.Contains("`orders`"), "实时预览 SQL 含真实表 identifier");
                    }
                    await PumpAsync(200);
                    await CaptureAsync(r, dlg, "db-live-05-query-builder");
                    if (FindById(dlg, "dbQueryCancel") is Button cancel) ClickButton(cancel);
                });
                InvokePrivate(win, "ShowQueryBuilder", database, null);
                await qbDrive;

                // 导出数据库（真实 SQL 文件 + 备份登记）
                r.Section("数据库窗口 · 导出 / 备份记录 / 恢复 / 执行 SQL 文件");
                string artifactDir = Path.Combine(r.OutDir, "artifacts");
                Directory.CreateDirectory(artifactDir);
                string backupFile = Path.Combine(artifactDir, "wxd_accept_backup.sql");
                TryDelete(backupFile);
                TryDelete(backupFile + ".part");
                var dumpDrive = DriveModalAsync<DbDumpDialog>(r, "导出对话框", async dlg =>
                {
                    var pathBox = FindById(dlg, "dbDumpPath") as TextBox;
                    await WaitUntilAsync(() => pathBox != null, 4000);
                    if (pathBox != null) pathBox.Text = backupFile;
                    r.Check(FindById(dlg, "dbDumpBoth") is RadioButton { IsChecked: true }, "导出内容默认结构 + 数据");
                    r.Check(FindById(dlg, "dbDumpFormat") is ComboBox { SelectedIndex: 0 }, "导出格式默认 SQL");
                    await PumpAsync(120);
                    if (FindById(dlg, "dbDumpOk") is Button ok) ClickButton(ok);
                });
                await (Task)InvokePrivate(win, "ExportDatabaseAsync", database)!;
                await dumpDrive;
                bool exported = await WaitUntilAsync(() => File.Exists(backupFile) && new FileInfo(backupFile).Length > 100, 12000);
                r.Check(exported, "SQL 导出文件已生成：" + backupFile);
                string dumpText = exported ? File.ReadAllText(backupFile) : "";
                r.Check(dumpText.Contains("USE `" + database + "`;") && dumpText.Contains("CREATE TABLE `orders`"),
                    "导出脚本包含 USE 与 CREATE TABLE `orders`");
                r.Check(dumpText.Contains("INSERT INTO `orders`"), "导出脚本包含 orders 数据 INSERT（不带库名限定，随 USE 落库）");
                r.Check(!dumpText.Contains("INSERT INTO `" + database + "`."), "导出脚本的 INSERT 不带原库名限定，才能恢复到目标库");
                r.Check(dumpText.Contains("CREATE") && dumpText.Contains("v_order_summary"), "导出脚本包含视图 v_order_summary 定义");
                r.Check(!File.Exists(backupFile + ".part"), "导出无 .part 残留");
                var entry = new DbBackupStore().Load().Entries
                    .FirstOrDefault(e => string.Equals(e.Database, database, StringComparison.OrdinalIgnoreCase) &&
                                         string.Equals(e.FilePath, Path.GetFullPath(backupFile), StringComparison.OrdinalIgnoreCase));
                r.Check(entry != null, "SQL 导出成功后自动登记备份记录");
                var exportStatus = FindById(win, "dbStatus") as TextBlock;
                r.Check(exportStatus != null && exportStatus.Text.Contains("已导出"), "状态栏显示导出结果：" + exportStatus?.Text);
                await PumpAsync(200);
                await CaptureAsync(r, win, "db-live-06-export-done");

                var backupDrive = DriveModalAsync<DbBackupDialog>(r, "备份历史对话框", async dlg =>
                {
                    var list = FindById(dlg, "dbBackupList") as ListBox;
                    bool loadedList = await WaitUntilAsync(() => list != null && list.Items.Count >= 1, 6000);
                    r.Check(loadedList, "备份历史列表加载到导出记录");
                    var restoreBtn = FindById(dlg, "dbBackupRestore") as Button;
                    r.Check(restoreBtn != null && restoreBtn.IsEnabled, "备份记录选中后「恢复备份…」可用");
                    r.Check(FindById(dlg, "dbBackupOpenFolder") is Button, "存在「打开所在位置」按钮");
                    await PumpAsync(200);
                    await CaptureAsync(r, dlg, "db-live-07-backups");
                });
                await (Task)InvokePrivate(win, "ShowBackupsAsync")!;
                await backupDrive;

                // 恢复模式：把备份恢复到 wxd_restore（脚本中的 USE 应改写到目标库）
                await ResetDatabaseAsync(session, "wxd_restore");
                string currentDb = session.CurrentDatabase ?? database;
                var restoreDrive = DriveModalAsync<DbSqlFileRunDialog>(r, "恢复执行窗口", async dlg =>
                {
                    var log = FindById(dlg, "dbSqlFileLog") as TextBox;
                    var start = FindById(dlg, "dbSqlFileStart") as Button;
                    r.Check(dlg.Title == "恢复备份", "恢复窗口标题为「恢复备份」：" + dlg.Title);
                    await PumpAsync(150);
                    if (start != null) ClickButton(start);
                    bool done = await WaitUntilAsync(() => log != null && log.Text.Contains("结束："), 20000);
                    r.Check(done, "恢复脚本执行结束");
                    string text = log?.Text ?? "";
                    r.Check(text.Contains("恢复目标库：wxd_restore"), "日志提示恢复目标库 wxd_restore");
                    r.Check(text.Contains("失败 0"), "恢复执行失败 0 批");
                    await PumpAsync(150);
                    await CaptureAsync(r, dlg, "db-live-08-restore-run");
                });
                DbSqlFileRunDialog.Show(win, session, host.Gate, backupFile, currentDb, "wxd_restore");
                await restoreDrive;
                await PumpAsync(200);
                var restoreCount = await host.Gate.RunAsync(c => session.ExecuteSqlAsync("SELECT COUNT(*) FROM wxd_restore.orders", 1, c), CancellationToken.None);
                r.Check(Convert.ToInt64(restoreCount.Statements[0].Result.Rows[0][0]) == 5,
                    "恢复到 wxd_restore 后 orders 行数为 5");
                var restoreView = await host.Gate.RunAsync(c => session.ExecuteSqlAsync(
                    "SELECT COUNT(*) FROM information_schema.views WHERE table_schema='wxd_restore' AND table_name='v_order_summary'", 1, c), CancellationToken.None);
                r.Check(Convert.ToInt64(restoreView.Statements[0].Result.Rows[0][0]) == 1, "恢复后视图 v_order_summary 存在");
                var dbAfter = await host.Gate.RunAsync(c => session.ExecuteSqlAsync("SELECT DATABASE()", 1, c), CancellationToken.None);
                r.Check(string.Equals(Convert.ToString(dbAfter.Statements[0].Result.Rows[0][0]), currentDb, StringComparison.OrdinalIgnoreCase),
                    "恢复结束后会话切回原当前库 " + currentDb);

                // 执行 SQL 文件（普通模式）
                string scriptFile = Path.Combine(artifactDir, "accept-script.sql");
                await host.Gate.RunAsync(async c =>
                {
                    await session.ExecuteRawAsync("DELETE FROM `wxd_accept2`.`audit_log` WHERE note = '脚本执行验收'", 1, c);
                }, CancellationToken.None);
                File.WriteAllText(scriptFile,
                    "-- 验收执行脚本\nUSE `wxd_accept2`;\nINSERT INTO `audit_log` (`note`) VALUES ('脚本执行验收');\n",
                    new UTF8Encoding(false));
                var scriptDrive = DriveModalAsync<DbSqlFileRunDialog>(r, "执行 SQL 文件窗口", async dlg =>
                {
                    var log = FindById(dlg, "dbSqlFileLog") as TextBox;
                    var start = FindById(dlg, "dbSqlFileStart") as Button;
                    r.Check(dlg.Title == "执行 SQL 文件", "窗口标题为「执行 SQL 文件」：" + dlg.Title);
                    await PumpAsync(150);
                    if (start != null) ClickButton(start);
                    bool done = await WaitUntilAsync(() => log != null && log.Text.Contains("结束："), 15000);
                    r.Check(done, "SQL 文件执行结束");
                    string text = log?.Text ?? "";
                    r.Check(text.Contains("成功 2") && text.Contains("失败 0"), "SQL 文件成功 2 批、失败 0 批");
                    await WaitUntilAsync(() => !FieldBool(dlg, "_running"), 3000);
                    await PumpAsync(150);
                    await CaptureAsync(r, dlg, "db-live-09-sqlfile-run");
                });
                DbSqlFileRunDialog.Show(win, session, host.Gate, scriptFile, database);
                await scriptDrive;
                await PumpAsync(200);
                var scriptRows = await host.Gate.RunAsync(c => session.ExecuteSqlAsync(
                    "SELECT COUNT(*) FROM wxd_accept2.audit_log WHERE note='脚本执行验收'", 1, c), CancellationToken.None);
                r.Check(Convert.ToInt64(scriptRows.Statements[0].Result.Rows[0][0]) == 1, "SQL 文件内 INSERT 在 MariaDB 生效");
                await host.Gate.RunAsync(c => session.ChangeDatabaseAsync(currentDb, c), CancellationToken.None);

                // 运维对象（四类真实对象）
                r.Section("数据库窗口 · 运维对象（真实四类对象）");
                var opsDrive = DriveModalAsync<DbOpsDialog>(r, "运维对象对话框", async dlg =>
                {
                    var list = FindById(dlg, "dbOpsList") as ListBox;
                    var preview = FindById(dlg, "dbOpsPreview") as TextBox;
                    var cases = new[]
                    {
                        (Id: "dbOpsKindTrigger", Name: "trg_orders_bi", Keyword: "TRIGGER", Screen: "db-live-10-ops-trigger"),
                        (Id: "dbOpsKindProcedure", Name: "sp_user_total", Keyword: "PROCEDURE", Screen: "db-live-11-ops-procedure"),
                        (Id: "dbOpsKindFunction", Name: "fn_order_count", Keyword: "FUNCTION", Screen: "db-live-12-ops-function"),
                        (Id: "dbOpsKindEvent", Name: "ev_noop", Keyword: "EVENT", Screen: "db-live-13-ops-event")
                    };
                    foreach (var c in cases)
                    {
                        var btn = FindById(dlg, c.Id) as Button;
                        r.Check(btn != null, "存在类别按钮 " + c.Id);
                        if (btn != null) ClickButton(btn);
                        bool listed = await WaitUntilAsync(() => list != null &&
                            list.Items.OfType<ListBoxItem>().Any(i => string.Equals(i.Tag as string, c.Name, StringComparison.OrdinalIgnoreCase)), 8000);
                        r.Check(listed, c.Id + " 列表包含 " + c.Name);
                        bool ddl = await WaitUntilAsync(() => preview != null &&
                            preview.Text.Contains(c.Keyword) && preview.Text.Contains(c.Name), 8000);
                        r.Check(ddl, c.Name + " 定义加载成功（含 " + c.Keyword + "）");
                        await PumpAsync(150);
                        await CaptureAsync(r, dlg, c.Screen);
                    }
                    r.Check(FindById(dlg, "dbOpsSave") is Button, "运维对象窗口包含保存按钮");
                    r.Check(FindById(dlg, "dbOpsNew") is Button, "运维对象窗口包含新建按钮");
                });
                InvokePrivate(win, "ShowOpsDialog", database, DbOpsKind.Trigger);
                await opsDrive;

                // 会话与进程列表
                r.Section("数据库窗口 · 会话与进程 / 用户与权限 / 表结构 / 导入");
                var procDrive = DriveModalAsync<DbProcessDialog>(r, "会话与进程列表", async dlg =>
                {
                    var list = FindById(dlg, "dbProcessList") as ListBox;
                    bool loaded = await WaitUntilAsync(() => list != null && list.Items.Count >= 1, 8000);
                    r.Check(loaded, "进程列表加载到会话");
                    bool currentListed = false;
                    if (typeof(DbProcessDialog).GetField("_all", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(dlg) is IEnumerable all)
                    {
                        foreach (object? item in all)
                        {
                            var id = item?.GetType().GetProperty("Id")?.GetValue(item);
                            if (id != null && Convert.ToInt64(id) == session.ConnectionId) { currentListed = true; break; }
                        }
                    }
                    r.Check(currentListed, "进程列表包含当前会话 ID " + session.ConnectionId);
                    r.Check(FindById(dlg, "dbProcessKillQuery") is Button && FindById(dlg, "dbProcessKillConn") is Button,
                        "存在 KILL QUERY / KILL 连接按钮");
                    r.Check(FindById(dlg, "dbProcessHideSleep") is CheckBox, "存在隐藏 Sleep 筛选");
                    await PumpAsync(200);
                    await CaptureAsync(r, dlg, "db-live-14-process-list");
                });
                InvokePrivate(win, "ShowProcessList");
                await procDrive;

                var usersDrive = DriveModalAsync<DbUserDialog>(r, "用户与权限对话框", async dlg =>
                {
                    var list = FindById(dlg, "dbUserList") as ListBox;
                    var grants = FindById(dlg, "dbUserGrants") as TextBox;
                    bool loaded = await WaitUntilAsync(() => list != null && list.Items.Count >= 2, 8000);
                    r.Check(loaded, "用户列表加载（" + (list?.Items.Count ?? 0) + " 个账号）");
                    ListBoxItem? target = null;
                    if (list != null)
                    {
                        foreach (var item in list.Items.OfType<ListBoxItem>())
                        {
                            string account = item.Tag?.GetType().GetProperty("Account")?.GetValue(item.Tag) as string ?? "";
                            if (string.Equals(account, "wxd_app@%", StringComparison.OrdinalIgnoreCase)) { target = item; break; }
                        }
                    }
                    r.Check(target != null, "用户列表包含验收账号 wxd_app@%");
                    if (list != null && target != null) list.SelectedItem = target;
                    bool grantsLoaded = await WaitUntilAsync(() => grants != null &&
                        grants.Text.Contains("GRANT") && grants.Text.Contains("wxd_accept"), 8000);
                    r.Check(grantsLoaded, "选中 wxd_app@% 后显示真实 SHOW GRANTS 文本");
                    var privBtn = FindById(dlg, "dbUserPrivileges") as Button;
                    r.Check(privBtn != null && privBtn.IsEnabled, "选中用户后权限设置按钮可用");
                    await PumpAsync(200);
                    await CaptureAsync(r, dlg, "db-live-15-users");
                });
                await (Task)InvokePrivate(win, "ShowUsersAsync")!;
                await usersDrive;

                var grantDlg = new DbGrantDialog(session, host.Gate, new DbUserInfo { User = "wxd_app", Host = "%" }, host.Databases);
                var grantDrive = DriveModalAsync<DbGrantDialog>(r, "权限设置对话框", async dlg =>
                {
                    var scope = FindById(dlg, "dbGrantScope") as ComboBox;
                    await WaitUntilAsync(() => scope != null, 4000);
                    if (scope != null) scope.SelectedIndex = 1;
                    await PumpAsync(100);
                    var dbCombo = FindById(dlg, "dbGrantDatabase") as ComboBox;
                    if (dbCombo != null)
                    {
                        dbCombo.SelectedItem = database;
                        if (!Equals(dbCombo.SelectedItem, database)) dbCombo.Text = database;
                    }
                    var select = FindVisuals<CheckBox>(dlg).FirstOrDefault(c => string.Equals(c.Content as string, "SELECT", StringComparison.OrdinalIgnoreCase));
                    r.Check(select != null, "权限列表包含 SELECT 勾选框");
                    if (select != null) select.IsChecked = true;
                    var preview = FindById(dlg, "dbGrantPreview") as TextBox;
                    bool previewOk = await WaitUntilAsync(() => preview != null &&
                        preview.Text.Contains("GRANT SELECT ON `" + database + "`.* TO 'wxd_app'@'%'"), 5000);
                    r.Check(previewOk, "权限预览生成正确的库级 GRANT SQL");
                    r.Check(preview != null && preview.Text.Contains("REVOKE SELECT ON `" + database + "`.*"),
                        "权限预览同时生成 REVOKE SQL");
                    await PumpAsync(150);
                    await CaptureAsync(r, dlg, "db-live-16-grant-dialog");
                });
                grantDlg.ShowDialog();
                await grantDrive;

                var structDrive = DriveModalAsync<DbTableStructureDialog>(r, "表结构对话框", async dlg =>
                {
                    var tabs = FindById(dlg, "dbStructTabs") as TabControl;
                    r.Check(tabs != null && tabs.Items.Count == 3, "表结构对话框包含列 / 索引 / 外键 3 个页签");
                    var status = typeof(DbTableStructureDialog)
                        .GetField("_lblStatus", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(dlg) as TextBlock;
                    bool loaded = await WaitUntilAsync(() => status != null &&
                        status.Text.Contains("已加载 6 列") && status.Text.Contains("索引 2") && status.Text.Contains("外键 1"), 10000);
                    r.Check(loaded, "读取 orders 真实结构：6 列 / 2 个非主键索引 / 1 个外键（" + status?.Text + "）");
                    var applyBtn = FindById(dlg, "dbStructApply") as Button;
                    r.Check(applyBtn != null && applyBtn.IsEnabled, "加载完成后「应用修改」可用");
                    r.Check(!dlg.Modified, "未做修改时 Modified 为 false");
                    if (applyBtn != null) ClickButton(applyBtn);
                    bool noChangeHint = await WaitUntilAsync(() => status != null && status.Text.Contains("没有需要应用的修改"), 4000);
                    r.Check(noChangeHint, "无改动点击「应用修改」提示没有需要应用的修改（" + status?.Text + "）");
                    await PumpAsync(200);
                    await CaptureAsync(r, dlg, "db-live-17-table-structure");
                    if (FindById(dlg, "dbStructClose") is Button close) ClickButton(close);
                });
                await (Task)InvokePrivate(win, "OpenTableStructureAsync", database, "orders")!;
                await structDrive;

                string csvFile = Path.Combine(artifactDir, "import_target.csv");
                File.WriteAllText(csvFile,
                    "id,name,amount\r\n1,验收导入一,12.50\r\n2,验收导入二,30.00\r\n3,验收导入三,7.25\r\n",
                    new UTF8Encoding(false));
                await session.ExecuteRawAsync("DELETE FROM wxd_accept.import_target", 1);
                var importDrive = DriveModalAsync<DbImportDialog>(r, "导入数据对话框", async dlg =>
                {
                    bool columnsLoaded = await WaitUntilAsync(() =>
                    {
                        var cols = typeof(DbImportDialog).GetField("_columns", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(dlg) as System.Collections.ICollection;
                        return cols != null && cols.Count > 0;
                    }, 8000);
                    r.Check(columnsLoaded, "导入对话框读取到目标表列信息");
                    await dlg.LoadFileAsync(csvFile);
                    bool mapReady = await WaitUntilAsync(() => FindById(dlg, "dbImportMap0") is ComboBox, 4000);
                    r.Check(mapReady, "载入 CSV 后生成列映射下拉");
                    var start = FindById(dlg, "dbImportStart") as Button;
                    bool ready = await WaitUntilAsync(() => start != null && start.IsEnabled, 5000);
                    r.Check(ready, "载入 CSV 后「开始导入」可用");
                    var log = FindById(dlg, "dbImportLog") as TextBox;
                    r.Check(log != null && log.Text.Contains("预览前 3 行"), "导入预览列出 3 行数据");
                    r.Check(FindById(dlg, "dbImportTruncate") is CheckBox { IsChecked: false }, "默认不勾选清空目标表");
                    await PumpAsync(200);
                    await CaptureAsync(r, dlg, "db-live-18-import-dialog");
                    if (start != null) ClickButton(start);
                    bool done = await WaitUntilAsync(() => dlg.InsertedRows == 3, 12000);
                    r.Check(done, "导入完成并写入 3 行（实际 " + dlg.InsertedRows + "）");
                    r.Check(log != null && log.Text.Contains("导入完成：写入 3 行"), "日志显示「导入完成：写入 3 行」");
                    await PumpAsync(200);
                    await CaptureAsync(r, dlg, "db-live-19-import-done");
                });
                await (Task)InvokePrivate(win, "ImportTableDataAsync", database, "import_target")!;
                await importDrive;
                var importStatus = FindById(win, "dbStatus") as TextBlock;
                r.Check(importStatus != null && importStatus.Text.Contains("已导入 3 行"),
                    "主窗状态栏提示已导入 3 行：" + importStatus?.Text);
                var imported = await session.ExecuteSqlAsync("SELECT COUNT(*) FROM wxd_accept.import_target");
                r.Check(Convert.ToInt64(imported.Statements[0].Result.Rows[0][0]) == 3, "import_target 实际写入 3 行");

                // ==================== 运维对象写操作：新建 / 保存（DROP 再 CREATE）/ 删除 ====================
                r.Section("数据库窗口 · 运维对象写操作（新建 / 保存 / 删除）");
                await session.ExecuteRawAsync("DROP PROCEDURE IF EXISTS `wxd_accept`.`sp_acc_ui`", 1);
                var opsWriteDrive = DriveModalAsync<DbOpsDialog>(r, "运维对象写操作对话框", async dlg =>
                {
                    r.Check(string.Equals(FieldValue<object>(dlg, "_kind")?.ToString(), "Procedure", StringComparison.Ordinal),
                        "按右键所选类型直接打开存储过程页签（不落到默认触发器）");
                    var list = FindById(dlg, "dbOpsList") as ListBox;
                    var preview = FindById(dlg, "dbOpsPreview") as TextBox;
                    var newBtn = FindById(dlg, "dbOpsNew") as Button;
                    var saveBtn = FindById(dlg, "dbOpsSave") as Button;
                    var deleteBtn = FindById(dlg, "dbOpsDelete") as Button;
                    bool listReady = await WaitUntilAsync(() => list != null &&
                        list.Items.OfType<ListBoxItem>().Any(i => string.Equals(i.Tag as string, "sp_user_total", StringComparison.OrdinalIgnoreCase)), 8000);
                    r.Check(listReady, "存储过程列表加载包含 sp_user_total");

                    var nameDrive = DriveModalAsync<InputDialog>(r, "新建对象名称输入框", async inp =>
                    {
                        var box = FindVisuals<TextBox>(inp).FirstOrDefault();
                        r.Check(box != null, "新建对象输入框可见");
                        if (box != null) box.Text = "sp_acc_ui";
                        await PumpAsync(100);
                        var ok = FindButtonByContent(inp, "确定");
                        if (ok != null) ClickButton(ok);
                    });
                    if (newBtn != null) ClickButton(newBtn);
                    await nameDrive;
                    bool templateReady = await WaitUntilAsync(() => preview != null &&
                        preview.Text.Contains("CREATE PROCEDURE") && preview.Text.Contains("sp_acc_ui"), 5000);
                    r.Check(templateReady, "新建后编辑器填入 CREATE PROCEDURE 模板");
                    r.Check(saveBtn != null && saveBtn.IsEnabled, "新建模板后「保存」可用");
                    await PumpAsync(150);
                    await CaptureAsync(r, dlg, "db-live-20-ops-new-template");
                    if (saveBtn != null) ClickButton(saveBtn);
                    bool created = await WaitUntilAsync(() => list != null &&
                        list.Items.OfType<ListBoxItem>().Any(i => string.Equals(i.Tag as string, "sp_acc_ui", StringComparison.OrdinalIgnoreCase)), 8000);
                    r.Check(created, "保存后新建的 sp_acc_ui 出现在列表");
                    var createdDb = await session.ExecuteSqlAsync(
                        "SELECT COUNT(*) FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA='wxd_accept' AND ROUTINE_NAME='sp_acc_ui' AND ROUTINE_TYPE='PROCEDURE'");
                    r.Check(Convert.ToInt64(createdDb.Statements[0].Result.Rows[0][0]) == 1, "数据库中已真实创建存储过程 sp_acc_ui");
                    bool loadedDdl = await WaitUntilAsync(() => preview != null && preview.Text.Contains("CREATE") && preview.Text.Contains("sp_acc_ui"), 8000);
                    r.Check(loadedDdl, "新建后自动选中并加载定义");

                    if (preview != null)
                        preview.Text = "CREATE PROCEDURE `wxd_accept`.`sp_acc_ui`()\nBEGIN\n  SELECT 42;\nEND";
                    await PumpAsync(150);
                    r.Check(saveBtn != null && saveBtn.IsEnabled, "修改定义后「保存」可用");
                    var saveConfirm = DrivePopupAsync(r, "保存存储过程确认框", async popup =>
                    {
                        r.Check(popup.Title == "保存存储过程", "保存确认框标题为「保存存储过程」：" + popup.Title);
                        await PumpAsync(120);
                        await CaptureAsync(r, popup, "db-live-21-ops-save-confirm");
                        var ok = FindButtonByContent(popup, "确定");
                        if (ok != null) ClickButton(ok);
                    });
                    if (saveBtn != null) ClickButton(saveBtn);
                    await saveConfirm;
                    bool savedDdl = false;
                    for (int i = 0; i < 60 && !savedDdl; i++)
                    {
                        await Task.Delay(100);
                        var show = await session.ExecuteSqlAsync("SHOW CREATE PROCEDURE `wxd_accept`.`sp_acc_ui`");
                        string savedText = DbOpsCatalog.ExtractDdl(show.Statements[0].Result) ?? "";
                        if (savedText.Contains("SELECT 42")) savedDdl = true;
                    }
                    r.Check(savedDdl, "确认后数据库定义已更新为 SELECT 42");
                    await PumpAsync(250);
                    await CaptureAsync(r, dlg, "db-live-22-ops-saved");

                    r.Check(deleteBtn != null && deleteBtn.IsEnabled, "选中已保存对象后「删除」可用");
                    var deleteConfirm = DrivePopupAsync(r, "删除存储过程确认框", async popup =>
                    {
                        r.Check(popup.Title == "删除存储过程", "删除确认框标题为「删除存储过程」：" + popup.Title);
                        await PumpAsync(120);
                        var ok = FindButtonByContent(popup, "确定");
                        if (ok != null) ClickButton(ok);
                    });
                    if (deleteBtn != null) ClickButton(deleteBtn);
                    await deleteConfirm;
                    bool removedFromList = await WaitUntilAsync(() => list != null &&
                        !list.Items.OfType<ListBoxItem>().Any(i => string.Equals(i.Tag as string, "sp_acc_ui", StringComparison.OrdinalIgnoreCase)), 8000);
                    r.Check(removedFromList, "删除后列表中不再包含 sp_acc_ui");
                });
                InvokePrivate(win, "ShowOpsDialog", database, DbOpsKind.Procedure);
                await opsWriteDrive;
                var procGone = await session.ExecuteSqlAsync(
                    "SELECT COUNT(*) FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA='wxd_accept' AND ROUTINE_NAME='sp_acc_ui'");
                r.Check(Convert.ToInt64(procGone.Statements[0].Result.Rows[0][0]) == 0, "数据库中 sp_acc_ui 已真实删除");

                // ==================== 进程列表 KILL QUERY / KILL 连接 ====================
                r.Section("数据库窗口 · 会话与进程 KILL（KILL QUERY / KILL 连接）");
                await using (var helper = await DbSession.OpenAsync(CloneProfile(profile), password))
                {
                    var sleepTask = Task.Run(async () =>
                    {
                        try { await helper.ExecuteSqlAsync("SELECT SLEEP(30)"); return ""; }
                        catch (Exception ex) { return ex.Message; }
                    });
                    await Task.Delay(400);
                    var procKillDrive = DriveModalAsync<DbProcessDialog>(r, "进程列表 KILL 交互", async dlg =>
                    {
                        var list = FindById(dlg, "dbProcessList") as ListBox;
                        var status = FieldValue<TextBlock>(dlg, "_lblStatus");
                        ListBoxItem? HelperItem() => list?.Items.OfType<ListBoxItem>()
                            .FirstOrDefault(i => i.Tag is DbProcessInfo p && p.Id == helper.ConnectionId);
                        bool listed = await WaitUntilAsync(() => HelperItem() != null, 8000);
                        r.Check(listed, "进程列表包含辅助会话 #" + helper.ConnectionId);
                        var item = HelperItem();
                        if (item == null) return;
                        list!.SelectedItem = item;
                        await PumpAsync(150);
                        var killQuery = FindById(dlg, "dbProcessKillQuery") as Button;
                        var killConn = FindById(dlg, "dbProcessKillConn") as Button;
                        r.Check(killQuery != null && killQuery.IsEnabled && killConn != null && killConn.IsEnabled,
                            "选中辅助会话后「结束查询」「结束连接」可用");

                        var queryConfirm = DrivePopupAsync(r, "KILL QUERY 确认框", async popup =>
                        {
                            r.Check(popup.Title == "结束查询", "KILL QUERY 确认框标题：" + popup.Title);
                            await PumpAsync(100);
                            var msg = FindVisuals<TextBlock>(popup).FirstOrDefault()?.Text ?? "";
                            r.Check(msg.Contains("KILL QUERY") && msg.Contains("#" + helper.ConnectionId), "确认框说明包含目标会话与 KILL QUERY");
                            var ok = FindButtonByContent(popup, "确定");
                            if (ok != null) ClickButton(ok);
                        });
                        if (killQuery != null) ClickButton(killQuery);
                        await queryConfirm;
                        bool queryKilled = await WaitUntilAsync(() => status != null &&
                            status.Text.Contains("KILL QUERY " + helper.ConnectionId), 8000);
                        r.Check(queryKilled, "执行 KILL QUERY 后状态栏提示：" + status?.Text);
                        bool sleepEnded = false;
                        for (int i = 0; i < 60 && !sleepEnded; i++)
                        {
                            await Task.Delay(100);
                            if (sleepTask.IsCompleted) sleepEnded = true;
                        }
                        r.Check(sleepEnded, "辅助会话的 SLEEP 查询已被中断");
                        bool alive = false; string aliveError = "";
                        try
                        {
                            var one = await helper.ExecuteSqlAsync("SELECT 1");
                            alive = one.Statements.Count > 0 && one.Statements[0].Error.Length == 0;
                        }
                        catch (Exception ex) { aliveError = ex.Message; }
                        r.Check(alive, "KILL QUERY 后连接保留仍可查询" + (aliveError.Length > 0 ? "：" + aliveError : ""));

                        bool listedAgain = await WaitUntilAsync(() =>
                        {
                            var again = HelperItem();
                            return again != null && !ReferenceEquals(again, item);
                        }, 6000);
                        var item2 = HelperItem();
                        if (item2 == null) return;
                        list.SelectedItem = item2;
                        await PumpAsync(150);
                        var connConfirm = DrivePopupAsync(r, "KILL 连接确认框", async popup =>
                        {
                            r.Check(popup.Title == "结束连接", "KILL 连接确认框标题：" + popup.Title);
                            await PumpAsync(100);
                            await CaptureAsync(r, popup, "db-live-23-kill-connect-confirm");
                            var ok = FindButtonByContent(popup, "确定");
                            if (ok != null) ClickButton(ok);
                        });
                        var killConnBtn = FindById(dlg, "dbProcessKillConn") as Button;
                        if (killConnBtn != null) ClickButton(killConnBtn);
                        await connConfirm;
                        bool connKilled = await WaitUntilAsync(() => status != null &&
                            status.Text.Contains("KILL " + helper.ConnectionId), 8000);
                        r.Check(connKilled, "执行 KILL 连接后状态栏提示：" + status?.Text);
                    });
                    InvokePrivate(win, "ShowProcessList");
                    await procKillDrive;
                    bool helperDead = false;
                    for (int i = 0; i < 30 && !helperDead; i++)
                    {
                        await Task.Delay(100);
                        try { await helper.ExecuteSqlAsync("SELECT 1"); }
                        catch { helperDead = true; }
                    }
                    r.Check(helperDead, "KILL 连接后辅助会话无法继续查询");
                }

                // ==================== 用户管理写操作：新建 / 改密 / 授权 / 回收 / 删除 ====================
                r.Section("数据库窗口 · 用户管理写操作（新建 / 改密 / 授权 / 回收 / 删除）");
                await session.ExecuteRawAsync("DROP USER IF EXISTS 'wxd_ui_user'@'%'", 1);
                const string uiUser = "wxd_ui_user";
                const string uiInitialPwd = "WxdUi#2026";
                const string uiNewPwd = "WxdUi#2027";
                var userWriteDrive = DriveModalAsync<DbUserDialog>(r, "用户与权限写操作", async dlg =>
                {
                    var list = FindById(dlg, "dbUserList") as ListBox;
                    var grants = FindById(dlg, "dbUserGrants") as TextBox;
                    var status = FieldValue<TextBlock>(dlg, "_lblStatus");
                    bool loaded = await WaitUntilAsync(() => list != null && list.Items.Count >= 2, 8000);
                    r.Check(loaded, "用户列表加载");
                    ListBoxItem? FindUserItem() => list?.Items.OfType<ListBoxItem>().FirstOrDefault(i =>
                        string.Equals(i.Tag?.GetType().GetProperty("Account")?.GetValue(i.Tag) as string, uiUser + "@%", StringComparison.OrdinalIgnoreCase));

                    var addDrive = DriveModalAsync<DbAddUserDialog>(r, "新建用户对话框", async ad =>
                    {
                        var nameBox = FindById(ad, "dbUserNewName") as TextBox;
                        var hostBox = FindById(ad, "dbUserNewHost") as TextBox;
                        var pwdBox = FindById(ad, "dbUserNewPassword") as PasswordBox;
                        var confirmBox = FindById(ad, "dbUserNewPasswordConfirm") as PasswordBox;
                        r.Check(nameBox != null && hostBox != null && pwdBox != null && confirmBox != null, "新建用户对话框控件齐全");
                        if (nameBox != null) nameBox.Text = uiUser;
                        if (hostBox != null) hostBox.Text = "%";
                        if (pwdBox != null) pwdBox.Password = uiInitialPwd;
                        if (confirmBox != null) confirmBox.Password = uiInitialPwd;
                        await PumpAsync(120);
                        await CaptureAsync(r, ad, "db-live-24-add-user");
                        var ok = FindById(ad, "dbUserNewOk") as Button;
                        if (ok != null) ClickButton(ok);
                    });
                    var addBtn = FindById(dlg, "dbUserAdd") as Button;
                    if (addBtn != null) ClickButton(addBtn);
                    await addDrive;
                    bool userListed = await WaitUntilAsync(() => FindUserItem() != null, 8000);
                    r.Check(userListed, "新建后列表出现 " + uiUser + "@%");
                    var userExists = await session.ExecuteSqlAsync(
                        "SELECT COUNT(*) FROM mysql.user WHERE User='" + uiUser + "' AND Host='%'");
                    r.Check(Convert.ToInt64(userExists.Statements[0].Result.Rows[0][0]) == 1, "mysql.user 已创建 " + uiUser + "@%");

                    var item = FindUserItem();
                    if (item != null && list != null) list.SelectedItem = item;
                    await PumpAsync(200);
                    var pwdBtn = FindById(dlg, "dbUserPassword") as Button;
                    r.Check(pwdBtn != null && pwdBtn.IsEnabled, "选中新用户后「修改密码…」可用");
                    var pwdDrive = DriveModalAsync<DbChangePasswordDialog>(r, "修改密码对话框", async pd =>
                    {
                        r.Check(pd.Title == "修改密码 - " + uiUser + "@%", "修改密码窗口标题：" + pd.Title);
                        var newBox = FindById(pd, "dbUserPwdNew") as PasswordBox;
                        var confirmBox = FindById(pd, "dbUserPwdConfirm") as PasswordBox;
                        if (newBox != null) newBox.Password = uiNewPwd;
                        if (confirmBox != null) confirmBox.Password = uiNewPwd;
                        await PumpAsync(120);
                        await CaptureAsync(r, pd, "db-live-25-change-password");
                        var ok = FindById(pd, "dbUserPwdOk") as Button;
                        if (ok != null) ClickButton(ok);
                    });
                    if (pwdBtn != null) ClickButton(pwdBtn);
                    await pwdDrive;
                    bool pwdChanged = await WaitUntilAsync(() => status != null &&
                        status.Text.Contains("已修改 " + uiUser + "@% 的密码"), 8000);
                    r.Check(pwdChanged, "修改密码后状态栏提示：" + status?.Text);
                    bool oldLoginFails = false;
                    try { await using var bad = await DbSession.OpenAsync(CloneProfile(profile, uiUser, ""), uiInitialPwd); }
                    catch { oldLoginFails = true; }
                    r.Check(oldLoginFails, "改密后旧密码无法登录");
                    bool newLoginOk = false;
                    try
                    {
                        await using var fresh = await DbSession.OpenAsync(CloneProfile(profile, uiUser, ""), uiNewPwd);
                        var r1 = await fresh.ExecuteSqlAsync("SELECT 1");
                        newLoginOk = r1.Statements.Count > 0 && r1.Statements[0].Error.Length == 0;
                    }
                    catch { }
                    r.Check(newLoginOk, "改密后新密码可登录并执行 SELECT 1");

                    var privBtn = FindById(dlg, "dbUserPrivileges") as Button;
                    r.Check(privBtn != null && privBtn.IsEnabled, "选中用户后「权限设置…」可用");
                    var grantUi = DriveModalAsync<DbGrantDialog>(r, "权限设置（授权）", async g =>
                    {
                        bool previewOk = await PrepareDatabaseSelectAsync(g, database, uiUser);
                        r.Check(previewOk, "权限设置对话框生成库级 SELECT 授权预览");
                        await PumpAsync(100);
                        await CaptureAsync(r, g, "db-live-26-grant-execute");
                        var confirm = DrivePopupAsync(r, "授权确认框", async popup =>
                        {
                            r.Check(popup.Title == "授权", "授权确认框标题：「" + popup.Title + "」");
                            await PumpAsync(100);
                            var msg = FindVisuals<TextBlock>(popup).FirstOrDefault()?.Text ?? "";
                            r.Check(msg.Contains("GRANT SELECT ON `" + database + "`.*"), "授权确认信息包含实际 GRANT 语句");
                            var ok = FindButtonByContent(popup, "确定");
                            if (ok != null) ClickButton(ok);
                        });
                        var ok = FindById(g, "dbGrantOk") as Button;
                        r.Check(ok != null && ok.IsEnabled, "「授权」按钮可用");
                        if (ok != null) ClickButton(ok);
                        await confirm;
                    });
                    if (privBtn != null) ClickButton(privBtn);
                    await grantUi;
                    bool grantApplied = await WaitUntilAsync(() => grants != null &&
                        grants.Text.Contains("SELECT ON `" + database + "`.*"), 8000);
                    r.Check(grantApplied, "授权后 SHOW GRANTS 包含库级 SELECT");
                    var grantLive = await session.ExecuteSqlAsync("SHOW GRANTS FOR '" + uiUser + "'@'%'");
                    string grantText = DbUserCatalog.GrantsText(grantLive.Statements[0].Result);
                    r.Check(grantText.Contains("GRANT SELECT ON `" + database + "`.*"), "服务端已存在 GRANT SELECT ON `" + database + "`.*");
                    bool canRead = false;
                    try
                    {
                        await using var granted = await DbSession.OpenAsync(CloneProfile(profile, uiUser, database), uiNewPwd);
                        var q = await granted.ExecuteSqlAsync("SELECT COUNT(*) FROM `wxd_accept`.`users`");
                        canRead = q.Statements.Count > 0 && q.Statements[0].Error.Length == 0;
                    }
                    catch { }
                    r.Check(canRead, "授权后新用户可读取 wxd_accept.users");

                    privBtn = FindById(dlg, "dbUserPrivileges") as Button;
                    var revokeUi = DriveModalAsync<DbGrantDialog>(r, "权限设置（回收）", async g =>
                    {
                        bool previewOk = await PrepareDatabaseSelectAsync(g, database, uiUser);
                        r.Check(previewOk, "权限设置对话框生成库级 SELECT 授权预览（回收前）");
                        var confirm = DrivePopupAsync(r, "回收权限确认框", async popup =>
                        {
                            r.Check(popup.Title == "回收权限", "回收确认框标题：「" + popup.Title + "」");
                            await PumpAsync(100);
                            var msg = FindVisuals<TextBlock>(popup).FirstOrDefault()?.Text ?? "";
                            r.Check(msg.Contains("REVOKE SELECT ON `" + database + "`.*"), "回收确认信息包含实际 REVOKE 语句");
                            var ok = FindButtonByContent(popup, "确定");
                            if (ok != null) ClickButton(ok);
                        });
                        var revokeBtn = FindById(g, "dbGrantRevoke") as Button;
                        r.Check(revokeBtn != null && revokeBtn.IsEnabled, "「回收权限」按钮可用");
                        if (revokeBtn != null) ClickButton(revokeBtn);
                        await confirm;
                    });
                    if (privBtn != null) ClickButton(privBtn);
                    await revokeUi;
                    bool revoked = await WaitUntilAsync(() => grants != null &&
                        !grants.Text.Contains("SELECT ON `" + database + "`.*"), 8000);
                    r.Check(revoked, "回收后 SHOW GRANTS 不再包含库级 SELECT");
                    var revokeLive = await session.ExecuteSqlAsync("SHOW GRANTS FOR '" + uiUser + "'@'%'");
                    string revokeText = DbUserCatalog.GrantsText(revokeLive.Statements[0].Result);
                    r.Check(!revokeText.Contains("GRANT SELECT ON `" + database + "`.*"), "服务端已回收库级 SELECT 权限");

                    var itemForDelete = FindUserItem();
                    if (itemForDelete != null && list != null) list.SelectedItem = itemForDelete;
                    await PumpAsync(200);
                    var delBtn = FindById(dlg, "dbUserDelete") as Button;
                    r.Check(delBtn != null && delBtn.IsEnabled, "选中用户后「删除用户…」可用");
                    var delInput = DriveModalAsync<InputDialog>(r, "删除用户确认输入框", async inp =>
                    {
                        var box = FindVisuals<TextBox>(inp).FirstOrDefault();
                        r.Check(box != null, "删除确认输入框可见");
                        if (box != null) box.Text = uiUser + "@%";
                        await PumpAsync(100);
                        await CaptureAsync(r, inp, "db-live-27-delete-user");
                        var ok = FindButtonByContent(inp, "确定");
                        if (ok != null) ClickButton(ok);
                    });
                    if (delBtn != null) ClickButton(delBtn);
                    await delInput;
                    bool userRemoved = await WaitUntilAsync(() => FindUserItem() == null, 8000);
                    r.Check(userRemoved, "删除后列表中不再包含 " + uiUser + "@%");
                    var userGone = await session.ExecuteSqlAsync(
                        "SELECT COUNT(*) FROM mysql.user WHERE User='" + uiUser + "' AND Host='%'");
                    r.Check(Convert.ToInt64(userGone.Statements[0].Result.Rows[0][0]) == 0, "mysql.user 中已删除 " + uiUser + "@%");
                });
                await (Task)InvokePrivate(win, "ShowUsersAsync")!;
                await userWriteDrive;

                // ==================== 表结构应用 DDL ====================
                r.Section("数据库窗口 · 表结构应用 DDL（新增列并真实执行）");
                await session.ExecuteRawAsync("DROP TABLE IF EXISTS `wxd_accept`.`acc_struct`", 1);
                await session.ExecuteRawAsync(
                    "CREATE TABLE `wxd_accept`.`acc_struct` (`id` INT NOT NULL, `name` VARCHAR(20) NOT NULL, PRIMARY KEY (`id`)) ENGINE=InnoDB", 1);
                var structApplyDrive = DriveModalAsync<DbTableStructureDialog>(r, "表结构应用对话框", async dlg =>
                {
                    var status = FieldValue<TextBlock>(dlg, "_lblStatus");
                    var apply = FindById(dlg, "dbStructApply") as Button;
                    bool loaded = await WaitUntilAsync(() => status != null && status.Text.Contains("已加载 2 列"), 10000);
                    r.Check(loaded, "acc_struct 读取到 2 列（" + status?.Text + "）");
                    var addCol = FindById(dlg, "dbStructAddColumn") as Button;
                    r.Check(addCol != null && addCol.IsEnabled, "「添加列」按钮可用");
                    if (addCol != null) ClickButton(addCol);
                    bool rowAdded = await WaitUntilAsync(() => (FieldValue<System.Collections.IList>(dlg, "_columnRows")?.Count ?? 0) == 3, 4000);
                    r.Check(rowAdded, "点击「添加列」后编辑行增加到 3 行");
                    var rowsList = FieldValue<System.Collections.IList>(dlg, "_columnRows");
                    if (rowsList != null && rowsList.Count == 3)
                    {
                        object row = rowsList[2]!;
                        var nameEdit = FieldValue<TextBox>(row, "NameEdit");
                        var typeEdit = FieldValue<ComboBox>(row, "TypeEdit");
                        var nullCheck = FieldValue<CheckBox>(row, "NullCheck");
                        var commentEdit = FieldValue<TextBox>(row, "CommentEdit");
                        if (nameEdit != null) nameEdit.Text = "ui_col";
                        if (typeEdit != null) typeEdit.Text = "varchar(50)";
                        if (nullCheck != null) nullCheck.IsChecked = true;
                        if (commentEdit != null) commentEdit.Text = "验收新增列";
                    }
                    await PumpAsync(200);
                    r.Check(!dlg.Modified && apply != null && apply.IsEnabled, "修改列定义后「应用修改」可用且尚未执行");
                    var ddlConfirm = DriveModalAsync<DbDdlDialog>(r, "表结构 DDL 确认框", async dd =>
                    {
                        var editor = FindById(dd, "dbDdlEditor") as TextBox;
                        bool shown = await WaitUntilAsync(() => editor != null && editor.Text.Contains("ALTER TABLE"), 4000);
                        r.Check(shown, "DDL 预览显示 ALTER TABLE");
                        string ddlText = editor?.Text ?? "";
                        r.Check(ddlText.Contains("ADD COLUMN") && ddlText.Contains("`ui_col`") && ddlText.Contains("varchar(50)"),
                            "DDL 预览包含新增列 ui_col varchar(50)：" + ddlText.Replace("\r", " ").Replace("\n", " "));
                        r.Check(dd.Title.Contains("acc_struct"), "DDL 确认窗口标题包含表名：" + dd.Title);
                        await PumpAsync(120);
                        await CaptureAsync(r, dd, "db-live-28-ddl-confirm");
                        var ok = FindById(dd, "dbDdlConfirm") as Button;
                        if (ok != null) ClickButton(ok);
                    });
                    if (apply != null) ClickButton(apply);
                    await ddlConfirm;
                    bool applied = await WaitUntilAsync(() => dlg.Modified && status != null &&
                        status.Text.Contains("表结构修改成功"), 10000);
                    r.Check(applied, "确认后应用 DDL 并刷新结构（" + status?.Text + "）");
                    bool threeCols = (FieldValue<System.Collections.IList>(dlg, "_columnRows")?.Count ?? 0) == 3;
                    r.Check(threeCols, "应用后编辑行刷新为 3 列");
                    await PumpAsync(200);
                    await CaptureAsync(r, dlg, "db-live-29-table-structure-applied");
                    if (FindById(dlg, "dbStructClose") is Button close) ClickButton(close);
                });
                await (Task)InvokePrivate(win, "OpenTableStructureAsync", database, "acc_struct")!;
                await structApplyDrive;
                var colCheck = await session.ExecuteSqlAsync(
                    "SELECT COLUMN_TYPE, COLUMN_COMMENT FROM information_schema.COLUMNS WHERE TABLE_SCHEMA='" + database +
                    "' AND TABLE_NAME='acc_struct' AND COLUMN_NAME='ui_col'");
                string colType = colCheck.Statements.Count > 0 && colCheck.Statements[0].Result.Rows.Count > 0
                    ? Convert.ToString(colCheck.Statements[0].Result.Rows[0][0]) ?? "" : "";
                string colComment = colCheck.Statements.Count > 0 && colCheck.Statements[0].Result.Rows.Count > 0
                    ? Convert.ToString(colCheck.Statements[0].Result.Rows[0][1]) ?? "" : "";
                r.Check(string.Equals(colType, "varchar(50)", StringComparison.OrdinalIgnoreCase) && colComment == "验收新增列",
                    "数据库中 acc_struct.ui_col 已存在且为 varchar(50) COMMENT '验收新增列'（" + colType + " / " + colComment + "）");

                // ==================== 导出 CSV / JSON / Excel ====================
                r.Section("数据库窗口 · 导出 CSV / JSON / Excel");
                var formatCases = new[]
                {
                    (Index: 1, Name: "CSV", Ext: "csv", Dir: "dump_csv"),
                    (Index: 2, Name: "JSON", Ext: "json", Dir: "dump_json"),
                    (Index: 3, Name: "Excel", Ext: "xlsx", Dir: "dump_excel")
                };
                foreach (var fc in formatCases)
                {
                    string outFolder = Path.Combine(artifactDir, fc.Dir);
                    TryDeleteDir(outFolder);
                    var fmtDrive = DriveModalAsync<DbDumpDialog>(r, "导出 " + fc.Name + " 对话框", async dlg =>
                    {
                        var format = FindById(dlg, "dbDumpFormat") as ComboBox;
                        bool fmtReady = await WaitUntilAsync(() => format != null, 4000);
                        r.Check(fmtReady, fc.Name + "：导出格式下拉存在");
                        if (format != null) format.SelectedIndex = fc.Index;
                        await PumpAsync(80);
                        var pathBox = FindById(dlg, "dbDumpPath") as TextBox;
                        if (pathBox != null) pathBox.Text = outFolder;
                        r.Check(FindById(dlg, "dbDumpBoth") is RadioButton { IsEnabled: false }, fc.Name + "：非 SQL 格式禁用「结构+数据」");
                        r.Check(FindById(dlg, "dbDumpData") is RadioButton { IsChecked: true }, fc.Name + "：非 SQL 格式自动切到「仅数据」");
                        await PumpAsync(100);
                        if (fc.Index == 1) await CaptureAsync(r, dlg, "db-live-30-dump-csv-dialog");
                        var ok = FindById(dlg, "dbDumpOk") as Button;
                        if (ok != null) ClickButton(ok);
                    });
                    await (Task)InvokePrivate(win, "ExportDatabaseAsync", database)!;
                    await fmtDrive;
                    string ordersFile = Path.Combine(outFolder, database + "_orders." + fc.Ext);
                    bool fileReady = await WaitUntilAsync(() => File.Exists(ordersFile) && new FileInfo(ordersFile).Length > 20, 10000);
                    r.Check(fileReady, fc.Name + "：生成 " + Path.GetFileName(ordersFile));
                    string viewFile = Path.Combine(outFolder, database + "_v_order_summary." + fc.Ext);
                    r.Check(File.Exists(viewFile), fc.Name + "：视图也按表导出为 " + Path.GetFileName(viewFile));
                    if (fileReady)
                    {
                        if (fc.Ext == "csv")
                        {
                            string csv = File.ReadAllText(ordersFile, Encoding.UTF8);
                            r.Check(csv.Contains("id,user_id,amount") && csv.Contains("pending"),
                                "CSV 文件包含表头与订单数据");
                        }
                        else if (fc.Ext == "json")
                        {
                            string json = File.ReadAllText(ordersFile);
                            r.Check(json.TrimStart().StartsWith("[") && json.Contains("\"amount\"") && json.Contains("\"pending\""),
                                "JSON 文件为对象数组并包含订单字段");
                        }
                        else
                        {
                            byte[] xlsx = File.ReadAllBytes(ordersFile);
                            string sig = Encoding.ASCII.GetString(xlsx, 0, Math.Min(2, xlsx.Length));
                            r.Check(sig == "PK" && new FileInfo(ordersFile).Length > 300, "Excel 文件为有效 xlsx 容器（PK 开头）");
                        }
                    }
                    var dumpStatus = FindById(win, "dbStatus") as TextBlock;
                    bool statusOk = await WaitUntilAsync(() => dumpStatus != null && dumpStatus.Text.Contains("已导出"), 4000);
                    r.Check(statusOk, fc.Name + "：状态栏提示已导出（" + dumpStatus?.Text + "）");
                }

                // ==================== 导入前清空（TRUNCATE 确认） ====================
                r.Section("数据库窗口 · 导入前清空（TRUNCATE 确认）");
                await session.ExecuteRawAsync(
                    "INSERT INTO `wxd_accept`.`import_target` (`id`, `name`, `amount`) VALUES (99, '待清空旧数据', 1.00)", 1);
                var importTruncateDrive = DriveModalAsync<DbImportDialog>(r, "导入 TRUNCATE 对话框", async dlg =>
                {
                    var status = FieldValue<TextBlock>(dlg, "_lblStatus");
                    bool colsLoaded = await WaitUntilAsync(() =>
                        (FieldValue<System.Collections.IList>(dlg, "_columns")?.Count ?? 0) > 0, 8000);
                    r.Check(colsLoaded, "导入对话框读取到目标表列");
                    await dlg.LoadFileAsync(csvFile);
                    var start = FindById(dlg, "dbImportStart") as Button;
                    bool ready = await WaitUntilAsync(() => start != null && start.IsEnabled, 5000);
                    r.Check(ready, "CSV 载入后「开始导入」可用");
                    var truncate = FindById(dlg, "dbImportTruncate") as CheckBox;
                    r.Check(truncate != null && truncate.IsChecked == false, "清空目标表默认不勾选");
                    if (truncate != null) Toggle(truncate);
                    r.Check(truncate != null && truncate.IsChecked == true, "勾选「导入前清空目标表（TRUNCATE）」");
                    await PumpAsync(150);
                    var confirmDrive = DriveModalAsync<DbDdlDialog>(r, "清空目标表确认框", async dd =>
                    {
                        var editor = FindById(dd, "dbDdlEditor") as TextBox;
                        bool shown = await WaitUntilAsync(() => editor != null && editor.Text.Contains("TRUNCATE TABLE"), 4000);
                        r.Check(shown, "TRUNCATE 确认框显示 TRUNCATE TABLE 语句");
                        r.Check(dd.Title == "清空目标表", "TRUNCATE 确认框标题为「清空目标表」：" + dd.Title);
                        r.Check(editor != null && editor.Text.Contains("`import_target`"), "TRUNCATE 语句限定目标表 import_target");
                        await PumpAsync(100);
                        await CaptureAsync(r, dd, "db-live-32-import-truncate-confirm");
                        var ok = FindById(dd, "dbDdlConfirm") as Button;
                        if (ok != null) ClickButton(ok);
                    });
                    if (start != null) ClickButton(start);
                    await confirmDrive;
                    bool done = await WaitUntilAsync(() => dlg.InsertedRows == 3, 12000);
                    r.Check(done, "TRUNCATE 后导入完成写入 3 行（实际 " + dlg.InsertedRows + "）");
                    var log = FindById(dlg, "dbImportLog") as TextBox;
                    string logText = log?.Text ?? "";
                    r.Check(logText.Contains("已确认清空目标表（TRUNCATE，不可回滚）") && logText.Contains("目标表已清空"),
                        "导入日志记录已确认清空并执行 TRUNCATE");
                    r.Check(logText.Contains("导入完成：写入 3 行"), "导入日志显示完成写入 3 行");
                    r.Check(status != null && status.Text.Contains("导入完成：写入 3 行"), "状态栏显示导入完成：" + status?.Text);
                    await PumpAsync(150);
                    await CaptureAsync(r, dlg, "db-live-33-import-truncate-done");
                });
                await (Task)InvokePrivate(win, "ImportTableDataAsync", database, "import_target")!;
                await importTruncateDrive;
                var afterTruncate = await session.ExecuteSqlAsync(
                    "SELECT COUNT(*), SUM(id = 99) FROM `wxd_accept`.`import_target`");
                long countAfter = Convert.ToInt64(afterTruncate.Statements[0].Result.Rows[0][0]);
                long sentinelLeft = Convert.ToInt64(afterTruncate.Statements[0].Result.Rows[0][1] ?? 0L);
                r.Check(countAfter == 3 && sentinelLeft == 0,
                    "TRUNCATE 后旧数据 id=99 已清除且仅剩导入的 3 行（count=" + countAfter + "）");

                // ==================== 备份历史向导恢复 + 删除记录 ====================
                r.Section("数据库窗口 · 备份历史向导恢复（目标库 / 确认）与删除记录");
                await ResetDatabaseAsync(session, "wxd_restore");
                var wizardDrive = DriveModalAsync<DbBackupDialog>(r, "备份历史与恢复向导", async dlg =>
                {
                    var list = FindById(dlg, "dbBackupList") as ListBox;
                    var status = FieldValue<TextBlock>(dlg, "_lblStatus");
                    bool loadedList = await WaitUntilAsync(() => list != null && list.Items.Count >= 1, 6000);
                    r.Check(loadedList, "备份历史列表包含 SQL 导出记录");
                    if (list != null && list.Items.Count > 0) list.SelectedIndex = 0;
                    await PumpAsync(150);
                    var restoreBtn = FindById(dlg, "dbBackupRestore") as Button;
                    r.Check(restoreBtn != null && restoreBtn.IsEnabled, "选中记录后「恢复备份…」可用");
                    var targetDrive = DriveModalAsync<DbRestoreTargetDialog>(r, "恢复目标库选择框", async td =>
                    {
                        r.Check(td.Title == "恢复备份 · 选择目标库", "目标库选择标题：" + td.Title);
                        var target = FindById(td, "dbBackupRestoreTarget") as ComboBox;
                        bool ready = await WaitUntilAsync(() => target != null, 4000);
                        r.Check(ready, "目标库输入控件存在");
                        if (target != null)
                        {
                            target.Text = "wxd_restore";
                            await PumpAsync(100);
                        }
                        await CaptureAsync(r, td, "db-live-34-restore-target");
                        var ok = FindById(td, "dbBackupRestoreOk") as Button;
                        if (ok != null) ClickButton(ok);
                    });
                    var restoreConfirm = DrivePopupAsync(r, "恢复备份确认框", async popup =>
                    {
                        r.Check(popup.Title == "恢复备份", "恢复确认框标题：" + popup.Title);
                        var msg = FindVisuals<TextBlock>(popup).FirstOrDefault()?.Text ?? "";
                        r.Check(msg.Contains("wxd_restore") && msg.Contains("恢复模式"), "恢复确认框说明目标库与恢复模式");
                        await PumpAsync(100);
                        var ok = FindButtonByContent(popup, "确定");
                        if (ok != null) ClickButton(ok);
                    });
                    var wizardRun = DriveModalAsync<DbSqlFileRunDialog>(r, "向导恢复执行窗口", async f =>
                    {
                        var log = FindById(f, "dbSqlFileLog") as TextBox;
                        var start = FindById(f, "dbSqlFileStart") as Button;
                        r.Check(f.Title == "恢复备份", "向导打开的恢复窗口标题：" + f.Title);
                        await PumpAsync(150);
                        if (start != null) ClickButton(start);
                        bool done = await WaitUntilAsync(() => log != null && log.Text.Contains("结束："), 20000);
                        r.Check(done, "向导恢复脚本执行结束");
                        string text = log?.Text ?? "";
                        r.Check(text.Contains("恢复目标库：wxd_restore") && text.Contains("失败 0"), "向导恢复日志显示目标库与失败 0");
                        await WaitUntilAsync(() => !FieldBool(f, "_running"), 3000);
                        await PumpAsync(150);
                        await CaptureAsync(r, f, "db-live-35-wizard-restore-run");
                        await PumpAsync(150);
                    });
                    if (restoreBtn != null) ClickButton(restoreBtn);
                    await Task.WhenAll(targetDrive, restoreConfirm, wizardRun);
                    bool restored = await WaitUntilAsync(() => status != null &&
                        status.Text.Contains("已结束恢复到目标库：wxd_restore"), 8000);
                    r.Check(restored, "向导恢复结束提示已恢复到 wxd_restore：" + status?.Text);
                    await PumpAsync(200);
                    await CaptureAsync(r, dlg, "db-live-36-backup-restored");

                    var delConfirm = DrivePopupAsync(r, "删除备份记录确认框", async popup =>
                    {
                        r.Check(popup.Title == "删除备份记录", "删除记录确认框标题：" + popup.Title);
                        var msg = FindVisuals<TextBlock>(popup).FirstOrDefault()?.Text ?? "";
                        r.Check(msg.Contains("不会删除磁盘上的备份文件"), "删除确认说明只删记录不删文件");
                        await PumpAsync(100);
                        var ok = FindButtonByContent(popup, "确定");
                        if (ok != null) ClickButton(ok);
                    });
                    var delBtn = FindById(dlg, "dbBackupDelete") as Button;
                    r.Check(delBtn != null && delBtn.IsEnabled, "选中记录后「删除记录」可用");
                    if (delBtn != null) ClickButton(delBtn);
                    await delConfirm;
                    bool empty = await WaitUntilAsync(() => list != null && list.Items.Count == 0, 5000);
                    r.Check(empty, "删除后备份历史列表为空");
                    bool recordRemoved = await WaitUntilAsync(() => new DbBackupStore().Load().Entries.Count == 0, 5000);
                    r.Check(recordRemoved, "db-backups.json 中记录已删除");
                    r.Check(File.Exists(backupFile), "删除记录后磁盘上的备份 SQL 文件仍保留");
                    bool deletedHint = await WaitUntilAsync(() => status != null &&
                        status.Text.Contains("已删除备份记录"), 4000);
                    r.Check(deletedHint, "删除后状态栏提示已删除备份记录：" + status?.Text);
                    await PumpAsync(150);
                    await CaptureAsync(r, dlg, "db-live-37-backup-deleted");
                });
                await (Task)InvokePrivate(win, "ShowBackupsAsync")!;
                await wizardDrive;
                await PumpAsync(200);
                var wizCount = await host.Gate.RunAsync(c => session.ExecuteSqlAsync(
                    "SELECT COUNT(*) FROM wxd_restore.orders", 1, c), CancellationToken.None);
                r.Check(Convert.ToInt64(wizCount.Statements[0].Result.Rows[0][0]) == 5, "向导恢复后 wxd_restore.orders 有 5 行");
                var wizView = await host.Gate.RunAsync(c => session.ExecuteSqlAsync(
                    "SELECT COUNT(*) FROM information_schema.VIEWS WHERE TABLE_SCHEMA='wxd_restore' AND TABLE_NAME='v_order_summary'", 1, c), CancellationToken.None);
                r.Check(Convert.ToInt64(wizView.Statements[0].Result.Rows[0][0]) == 1, "向导恢复后 wxd_restore 包含视图 v_order_summary");
            }
            catch (Exception ex)
            {
                r.Check(false, "数据库窗口驱动异常：" + ex.GetType().Name + "：" + ex.Message);
            }
            finally
            {
                await CloseAsync(win);
            }
        }

        // ==================== 连接对话框：真实测试连接与保存 ====================

        private static async Task RunConnectionDialogAsync(Report r, DbConnectionProfile profile, string password, string database)
        {
            r.Section("连接对话框 · 真实连接测试与保存");
            DbConnectionDialog dlg;
            try
            {
                dlg = new DbConnectionDialog();
            }
            catch (Exception ex)
            {
                r.Check(false, "创建连接对话框失败：" + ex.GetType().Name + "：" + ex.Message);
                return;
            }
            var drive = DriveModalAsync<DbConnectionDialog>(r, "连接对话框", async w =>
            {
                // 新建连接先进入数据库类型选择页：默认选中 MySQL，点击「下一步」进入连接信息表单
                var nextBtn = FindById(w, "dbTypeNext") as Button;
                r.Check(nextBtn != null && FindById(w, "dbTypeCard_mysql") != null,
                    "新建连接先显示数据库类型选择页（默认 MySQL）");
                if (nextBtn != null) ClickButton(nextBtn);
                await PumpAsync(250);
                var nameBox = FindById(w, "dbConnName") as TextBox;
                var hostBox = FindById(w, "dbConnHost") as TextBox;
                var portBox = FindById(w, "dbConnPort") as TextBox;
                var userBox = FindById(w, "dbConnUser") as TextBox;
                var dbBox = FindById(w, "dbConnDatabase") as TextBox;
                var pwdBox = FindById(w, "dbConnPassword") as PasswordBox;
                r.Check(nameBox != null && hostBox != null && portBox != null && userBox != null &&
                        dbBox != null && pwdBox != null, "连接对话框控件齐全");
                if (nameBox != null) nameBox.Text = "验收连接对话框";
                if (hostBox != null) hostBox.Text = profile.Host;
                if (portBox != null) portBox.Text = profile.Port.ToString();
                if (userBox != null) userBox.Text = profile.Username;
                if (dbBox != null) dbBox.Text = database;
                if (pwdBox != null) pwdBox.Password = password;
                // 连接超时在「高级」页签，切过去填入后再切回连接信息页
                var tabs = FindById(w, "dbConnTabs") as TabControl;
                TextBox? timeoutBox = null;
                if (tabs != null)
                {
                    tabs.SelectedIndex = 2;
                    await PumpAsync(150);
                    timeoutBox = FindById(w, "dbConnTimeout") as TextBox;
                    r.Check(timeoutBox != null, "「高级」页签包含连接超时输入框");
                    if (timeoutBox != null) timeoutBox.Text = "10";
                    tabs.SelectedIndex = 0;
                    await PumpAsync(150);
                }
                else
                {
                    r.Check(false, "缺少页签控件 dbConnTabs");
                }
                var testBtn = FindById(w, "dbConnTest") as Button;
                r.Check(testBtn != null, "存在「测试」按钮");
                if (testBtn != null) ClickButton(testBtn);
                var testStatus = FindById(w, "dbConnTestStatus") as TextBlock;
                bool tested = await WaitUntilAsync(() => testStatus != null &&
                    testStatus.Text.Contains("连接成功") && testStatus.Text.Contains("MariaDB"), 12000);
                r.Check(tested, "连接测试成功并显示 MariaDB 版本：" + testStatus?.Text);
                await PumpAsync(150);
                await CaptureAsync(r, w, "db-live-38-connection-test");
                var saveBtn = FindById(w, "dbConnSave") as Button;
                if (saveBtn != null) ClickButton(saveBtn);
            });
            dlg.ShowDialog();
            await drive;
            var saved = dlg.Profile;
            r.Check(saved != null, "点击「保存」后返回连接档案");
            if (saved != null)
            {
                r.Check(saved.Name == "验收连接对话框" && saved.Host == profile.Host && saved.Port == profile.Port &&
                        saved.Username == profile.Username && saved.Database == database &&
                        saved.ConnectTimeoutSeconds == 10,
                    $"保存档案字段正确：{saved.Name} · {saved.Host}:{saved.Port} · {saved.Username} · {saved.Database} · 超时 {saved.ConnectTimeoutSeconds}s");
                r.Check(DbCredentialProtector.Unprotect(saved.PasswordCipher) == password, "保存档案内密码可正确解密");
                r.Check(!dlg.ConnectAfterSave, "「保存」不触发连接（ConnectAfterSave=false）");
            }
        }

        private static async Task<bool> PrepareDatabaseSelectAsync(DbGrantDialog dlg, string database, string user)
        {
            var scope = FindById(dlg, "dbGrantScope") as ComboBox;
            await WaitUntilAsync(() => scope != null, 4000);
            if (scope != null) scope.SelectedIndex = 1;
            await PumpAsync(100);
            var dbCombo = FindById(dlg, "dbGrantDatabase") as ComboBox;
            if (dbCombo != null)
            {
                dbCombo.SelectedItem = database;
                if (!Equals(dbCombo.SelectedItem, database)) dbCombo.Text = database;
            }
            var select = FindVisuals<CheckBox>(dlg).FirstOrDefault(c =>
                string.Equals(c.Content as string, "SELECT", StringComparison.OrdinalIgnoreCase));
            if (select != null) select.IsChecked = true;
            var preview = FindById(dlg, "dbGrantPreview") as TextBox;
            return await WaitUntilAsync(() => preview != null &&
                preview.Text.Contains("GRANT SELECT ON `" + database + "`.* TO '" + user + "'@'%'"), 5000);
        }

        // ==================== 清理与状态还原 ====================

        private static async Task CleanupDatabaseAsync(DbConnectionProfile profile, string password, string database)
        {
            await using var session = await DbSession.OpenAsync(profile, password);
            await session.ExecuteRawAsync("DROP TABLE IF EXISTS `wxd_accept`.`acc_scratch`", 1);
            await session.ExecuteRawAsync("DROP TABLE IF EXISTS `wxd_accept`.`acc_struct`", 1);
            await session.ExecuteRawAsync("DROP PROCEDURE IF EXISTS `wxd_accept`.`sp_acc_ui`", 1);
            await session.ExecuteRawAsync("DROP USER IF EXISTS 'wxd_ui_user'@'%'", 1);
            await session.ExecuteRawAsync("DELETE FROM `wxd_accept`.`import_target` WHERE id IN (1, 2, 3, 99)", 1);
            await session.ExecuteRawAsync("DELETE FROM `wxd_accept2`.`audit_log` WHERE note = '脚本执行验收'", 1);
            await session.ExecuteRawAsync("DROP DATABASE IF EXISTS `wxd_restore`", 1);
            await session.ExecuteRawAsync("CREATE DATABASE `wxd_restore` CHARACTER SET utf8mb4 COLLATE utf8mb4_general_ci", 1);
        }

        private static async Task ResetDatabaseAsync(DbSession session, string database)
        {
            string quoted = DbValueFormatter.QuoteIdentifier(database);
            await session.ExecuteRawAsync("DROP DATABASE IF EXISTS " + quoted, 1);
            await session.ExecuteRawAsync("CREATE DATABASE " + quoted + " CHARACTER SET utf8mb4 COLLATE utf8mb4_general_ci", 1);
            if (session.CurrentDatabase != null && string.Equals(session.CurrentDatabase, database, StringComparison.OrdinalIgnoreCase))
                await session.ChangeDatabaseAsync(database);
        }

        private static Dictionary<string, byte[]> SnapshotDbState(string workDir)
        {
            var map = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!Directory.Exists(workDir)) return map;
                foreach (string file in Directory.GetFiles(workDir, "db-*.json"))
                    map[Path.GetFileName(file)] = File.ReadAllBytes(file);
            }
            catch { }
            return map;
        }

        private static void RestoreDbState(string workDir, Dictionary<string, byte[]> snapshot)
        {
            try
            {
                if (Directory.Exists(workDir))
                {
                    foreach (string file in Directory.GetFiles(workDir, "db-*.json"))
                    {
                        if (!snapshot.ContainsKey(Path.GetFileName(file))) TryDelete(file);
                    }
                }
                Directory.CreateDirectory(workDir);
                foreach (var kv in snapshot)
                    File.WriteAllBytes(Path.Combine(workDir, kv.Key), kv.Value);
            }
            catch { }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        // ==================== 模态窗口驱动 ====================

        private static Task DriveModalAsync<T>(Report r, string what, Func<T, Task> drive, int timeoutMs = 15000) where T : Window
        {
            var tcs = new TaskCompletionSource<bool>();
            Application.Current.Dispatcher.BeginInvoke(new Action(async () =>
            {
                T? win = null;
                try
                {
                    var sw = Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < timeoutMs)
                    {
                        win = Application.Current.Windows.OfType<T>().FirstOrDefault(w => w.IsVisible);
                        if (win != null) break;
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        await Task.Delay(30);
                    }
                    if (win == null)
                    {
                        r.Check(false, what + "：窗口未在 " + timeoutMs + "ms 内显示");
                        return;
                    }
                    await WaitUntilAsync(() => win.IsLoaded, 5000);
                    await drive(win);
                }
                catch (Exception ex)
                {
                    r.Check(false, what + "：驱动异常 " + ex.GetType().Name + "：" + ex.Message);
                }
                finally
                {
                    try { if (win != null && win.IsVisible) win.Close(); } catch { }
                    tcs.TrySetResult(true);
                }
            }), DispatcherPriority.ApplicationIdle);
            return tcs.Task;
        }

        /// <summary>驱动 Alert 提示/确认框（运行时创建的原生 Window，无 AutomationId，按按钮文案点击）。</summary>
        private static Task DrivePopupAsync(Report r, string what, Func<Window, Task> drive, int timeoutMs = 8000)
        {
            var tcs = new TaskCompletionSource<bool>();
            Application.Current.Dispatcher.BeginInvoke(new Action(async () =>
            {
                Window? win = null;
                try
                {
                    var sw = Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < timeoutMs)
                    {
                        win = Application.Current.Windows.OfType<Window>()
                            .FirstOrDefault(w => w.IsVisible && w.GetType() == typeof(Window));
                        if (win != null) break;
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        await Task.Delay(25);
                    }
                    if (win == null)
                    {
                        r.Check(false, what + "：弹窗未在 " + timeoutMs + "ms 内显示");
                        return;
                    }
                    await WaitUntilAsync(() => win.IsLoaded, 3000);
                    await drive(win);
                }
                catch (Exception ex)
                {
                    r.Check(false, what + "：驱动异常 " + ex.GetType().Name + "：" + ex.Message);
                }
                finally
                {
                    try { if (win != null && win.IsVisible) win.Close(); } catch { }
                    tcs.TrySetResult(true);
                }
            }), DispatcherPriority.ApplicationIdle);
            return tcs.Task;
        }

        private static T? FieldValue<T>(object target, string name) where T : class
            => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                ?.GetValue(target) as T;

        private static bool FieldBool(object target, string name)
        {
            object? value = target.GetType()
                .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(target);
            return value is bool b && b;
        }

        private static DbConnectionProfile CloneProfile(DbConnectionProfile source, string? username = null,
            string? database = null)
        {
            return new DbConnectionProfile
            {
                Name = source.Name,
                ProviderId = source.ProviderId,
                Host = source.Host,
                Port = source.Port,
                Database = database ?? source.Database,
                Username = username ?? source.Username,
                PasswordCipher = source.PasswordCipher,
                SslMode = source.SslMode,
                ConnectTimeoutSeconds = source.ConnectTimeoutSeconds
            };
        }

        private static void TryDeleteDir(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
        }

        // ==================== 反射与视觉树工具 ====================

        private static object? InvokePrivate(object target, string name, params object?[] args)
        {
            Type type = target.GetType();
            MethodInfo? method = type
                .GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                .Where(m => m.Name == name && m.GetParameters().Length == args.Length)
                .FirstOrDefault();
            if (method == null) throw new MissingMethodException(type.Name, name);
            return method.Invoke(target, args);
        }

        private static TreeNodeTag? ReadTag(object? tag)
        {
            if (tag == null) return null;
            Type type = tag.GetType();
            string Get(string field) => type.GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.GetValue(tag)?.ToString() ?? "";
            return new TreeNodeTag
            {
                Kind = Get("Kind"),
                Database = Get("Database"),
                Table = Get("Table"),
                Column = Get("Column"),
                Label = Get("Label")
            };
        }

        private static IEnumerable<TreeViewItem> EnumerateTreeItems(ItemsControl parent)
        {
            foreach (object item in parent.Items)
            {
                if (item is TreeViewItem tvi)
                {
                    yield return tvi;
                    foreach (var child in EnumerateTreeItems(tvi)) yield return child;
                }
            }
        }

        private static TreeViewItem? FindTreeNode(DbWindow win, Func<TreeNodeTag, bool> predicate)
        {
            if (win.FindName("treeObjects") is not TreeView tree) return null;
            foreach (var item in EnumerateTreeItems(tree))
            {
                var tag = ReadTag(item.Tag);
                if (tag != null && predicate(tag)) return item;
            }
            return null;
        }

        private static void Toggle(CheckBox box)
        {
            box.IsChecked = !(box.IsChecked == true);
            box.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        // ==================== 截图与断言工具 ====================

        private static async Task CaptureAsync(Report r, Window win, string name)
        {
            try
            {
                win.UpdateLayout();
                await PumpAsync(120);
                win.UpdateLayout();
                int w = Math.Max(1, (int)Math.Ceiling(win.ActualWidth));
                int h = Math.Max(1, (int)Math.Ceiling(win.ActualHeight));
                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(win);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                string file = Path.Combine(r.ScreenDir, name + ".png");
                using (var fs = new FileStream(file, FileMode.Create, FileAccess.Write)) enc.Save(fs);

                var pixels = new byte[w * h * 4];
                rtb.CopyPixels(pixels, w * 4, 0);
                var (colors, nonBg) = AnalyzePixels(pixels);
                int visuals = CountVisuals(win);
                r.Screens++;
                r.AddScreen(name, win.Title, w, h, visuals, colors, nonBg);
                r.Check(win.IsVisible, $"{name}：窗口可见");
                r.Check(w >= 120 && h >= 60, $"{name}：窗口尺寸有效（{w}x{h}）");
                r.Check(visuals >= 8, $"{name}：控件树已构建（可视元素 {visuals} 个）");
                r.Check(colors >= 6, $"{name}：画面非纯色（量化色数 {colors}）");
                r.Check(nonBg >= 0.004, $"{name}：存在可见内容（非主色占比 {nonBg:P2}）");
            }
            catch (Exception ex)
            {
                r.Check(false, $"{name}：渲染/截图失败 {ex.Message}");
            }
        }

        private static (int colors, double nonBg) AnalyzePixels(byte[] pixels)
        {
            var counts = new Dictionary<int, int>();
            int total = 0;
            for (int i = 0; i + 3 < pixels.Length; i += 16)
            {
                int key = (pixels[i] >> 3) | ((pixels[i + 1] >> 3) << 5) | ((pixels[i + 2] >> 3) << 10);
                counts.TryGetValue(key, out int count);
                counts[key] = count + 1;
                total++;
            }
            if (total == 0) return (0, 0);
            int dominant = counts.Values.Max();
            return (counts.Count, 1.0 - (double)dominant / total);
        }

        private static int CountVisuals(DependencyObject root)
        {
            int count = 0;
            var stack = new Stack<DependencyObject>();
            stack.Push(root);
            while (stack.Count > 0 && count < 50000)
            {
                DependencyObject cur = stack.Pop();
                count++;
                if (cur is not Visual) continue;
                int n = VisualTreeHelper.GetChildrenCount(cur);
                for (int i = 0; i < n; i++) stack.Push(VisualTreeHelper.GetChild(cur, i));
            }
            return count;
        }

        private static async Task PumpAsync(int delayMs = 120)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(delayMs);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Dispatcher.Yield(DispatcherPriority.Loaded);
        }

        private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 8000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                try { if (condition()) return true; } catch { }
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await Task.Delay(25);
            }
            try { return condition(); } catch { return false; }
        }

        private static async Task CloseAsync(Window? win)
        {
            if (win == null) return;
            try { if (win.IsVisible) win.Close(); } catch { }
            await PumpAsync(140);
        }

        private static IEnumerable<T> FindVisuals<T>(DependencyObject root) where T : DependencyObject
        {
            var stack = new Stack<DependencyObject>();
            stack.Push(root);
            int guard = 0;
            while (stack.Count > 0 && guard++ < 50000)
            {
                DependencyObject cur = stack.Pop();
                if (cur is T t) yield return t;
                if (cur is not Visual) continue;
                int n = VisualTreeHelper.GetChildrenCount(cur);
                for (int i = n - 1; i >= 0; i--) stack.Push(VisualTreeHelper.GetChild(cur, i));
            }
        }

        private static FrameworkElement? FindById(DependencyObject root, string automationId)
        {
            foreach (FrameworkElement fe in FindVisuals<FrameworkElement>(root))
            {
                string id = AutomationProperties.GetAutomationId(fe);
                if (id.Length == 0) id = fe.Name;
                if (id == automationId) return fe;
            }
            return null;
        }

        private static Button? FindButtonByContent(DependencyObject root, string text)
            => FindVisuals<Button>(root).FirstOrDefault(b => (b.Content as string) == text);

        private static void ClickButton(Button button)
        {
            // 不能走 ButtonAutomationPeer.Invoke：它把 Click 投递到 Input 优先级的异步操作，
            // 而弹窗驱动在回调返回后立刻 Close 窗口——确认框的「确定」还没跑窗口就关了，
            // 弹窗结果变成取消（保存/删除都会失败，后续关窗还会被未保存确认框卡住）。
            // 直接 RaiseEvent 同步触发 Click，结果在回调返回前就确定。
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }
    }
}
