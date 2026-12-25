using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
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
    /// UI 总验收：命令行 <c>--ui-acceptance [输出目录]</c> 触发。
    /// 依次打开主要窗口、工具箱六个页签与可离线构造的对话框/面板，做基础交互断言、
    /// 渲染 PNG 留档并检查画面非纯色/控件树非空；同时收集 UI 线程未处理异常。
    /// 需要真实 MySQL 会话或联网的窗口（运维对象、用户权限、进程列表、备份恢复、导入、表结构、更新记录、更新弹窗等）不在本自检内。
    /// </summary>
    internal static class UiAcceptanceSelfTest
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
                _log.AppendLine($"UI 总验收 {DateTime.Now:yyyy-MM-dd HH:mm:ss}  进程 {(Environment.Is64BitProcess ? "x64" : "x86")}");
                _log.AppendLine("路径 " + AppContext.BaseDirectory);
            }

            public void Section(string title) => _log.AppendLine().AppendLine("## " + title);
            public void Line(string text) => _log.AppendLine("  " + text);

            public void Check(bool ok, string what)
            {
                Checks++;
                _log.AppendLine((ok ? "  [通过] " : "  [失败] ") + what);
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
                sb.AppendLine("# UI 验收报告");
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
                string file = Path.Combine(OutDir, "ui-acceptance-report.md");
                File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
                return file;
            }
        }

        private sealed class AcceptanceSchemaSource : IDbQuerySchemaSource
        {
            public Task<List<DbTableInfo>> GetTablesAsync(string database, CancellationToken ct)
            {
                var list = new List<DbTableInfo>();
                if (string.Equals(database, "shop", StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(new DbTableInfo { Name = "orders", TableType = "BASE TABLE" });
                    list.Add(new DbTableInfo { Name = "users", TableType = "BASE TABLE" });
                    list.Add(new DbTableInfo { Name = "v_order_summary", TableType = "VIEW" });
                }
                else if (string.Equals(database, "analytics", StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(new DbTableInfo { Name = "events", TableType = "BASE TABLE" });
                }
                return Task.FromResult(list);
            }

            public Task<List<DbColumnInfo>> GetColumnsAsync(string database, string table, CancellationToken ct)
            {
                var list = new List<DbColumnInfo>();
                if (string.Equals(table, "orders", StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(new DbColumnInfo { Name = "id", ColumnType = "int", Key = "PRI" });
                    list.Add(new DbColumnInfo { Name = "user_id", ColumnType = "int" });
                    list.Add(new DbColumnInfo { Name = "amount", ColumnType = "decimal(10,2)", AllowNull = true });
                    list.Add(new DbColumnInfo { Name = "status", ColumnType = "varchar(20)" });
                }
                else if (string.Equals(table, "users", StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(new DbColumnInfo { Name = "id", ColumnType = "int", Key = "PRI" });
                    list.Add(new DbColumnInfo { Name = "name", ColumnType = "varchar(64)" });
                    list.Add(new DbColumnInfo { Name = "email", ColumnType = "varchar(128)", AllowNull = true });
                }
                else if (string.Equals(table, "events", StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(new DbColumnInfo { Name = "id", ColumnType = "bigint", Key = "PRI" });
                    list.Add(new DbColumnInfo { Name = "kind", ColumnType = "varchar(32)" });
                }
                return Task.FromResult(list);
            }
        }

        private static Report? _active;

        public static async Task<string> RunAsync(string? outDir)
        {
            outDir = string.IsNullOrWhiteSpace(outDir)
                ? Path.Combine(AppContext.BaseDirectory, ".wxd-work", "ui-acceptance")
                : outDir;
            Directory.CreateDirectory(outDir);
            var r = new Report(outDir);
            _active = r;
            Application.Current.DispatcherUnhandledException += OnDispatcherException;
            try
            {
                string demoDir = PrepareDemoData(outDir);

                await RunMainAsync(r);
                await RunReaderAsync(r, demoDir);
                await RunLogsAsync(r, demoDir);
                await RunToolboxAsync(r);
                await RunDbWindowAsync(r);
                await RunDbDialogsAsync(r);
                await RunNotesAsync(r);
                await RunPluginStoreAsync(r);
                await RunSettingsAsync(r);
                await RunCustomCommandsAsync(r);
                await RunHelpAndAboutAsync(r);
                await RunSmallDialogsAsync(r, demoDir);
            }
            catch (Exception ex)
            {
                r.Check(false, "验收执行异常：" + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                Application.Current.DispatcherUnhandledException -= OnDispatcherException;
                _active = null;
            }

            string file = r.Write();
            Console.WriteLine($"UI 验收完成：检查 {r.Checks} 项，失败 {r.Failures.Count} 项，截图 {r.Screens} 张");
            foreach (string f in r.Failures) Console.WriteLine("  [失败] " + f);
            Console.WriteLine("报告: " + file);
            Environment.ExitCode = r.Failures.Count == 0 ? 0 : 1;
            return file;
        }

        private static void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            e.Handled = true;
            if (_active != null) _active.LogException(e.Exception);
            else Environment.ExitCode = 1;
        }

        private static string PrepareDemoData(string outDir)
        {
            string dir = Path.Combine(outDir, "demo");
            Directory.CreateDirectory(dir);
            var utf8 = new UTF8Encoding(false);
            File.WriteAllText(Path.Combine(dir, "orders.csv"),
                "id,名称,金额,状态\r\n1,张三,120.50,已支付\r\n2,李四,88.00,待支付\r\n3,王五,120.50,已支付\r\n4,赵六,45.00,已取消\r\n5,钱七,300.00,已支付\r\n", utf8);
            File.WriteAllText(Path.Combine(dir, "products.csv"),
                "sku,title,price\r\nA-001,机械键盘,199.00\r\nA-002,无线鼠标,89.00\r\nA-003,显示器,1299.00\r\n", utf8);
            File.WriteAllText(Path.Combine(dir, "app.log"),
                "2026-12-22 09:00:01 INFO  service started\r\n2026-12-22 09:00:02 DEBUG config loaded\r\n2026-12-22 09:00:03 WARN  slow request 1200ms\r\n2026-12-22 09:00:04 ERROR request failed: timeout\r\n", utf8);
            File.WriteAllText(Path.Combine(dir, "config.json"), "{\"name\":\"demo\",\"items\":[1,2,3]}\r\n", utf8);
            return dir;
        }

        // ==================== 各窗口验收 ====================

        private static async Task RunMainAsync(Report r)
        {
            r.Section("主窗口 MainWindow");
            MainWindow? win = null;
            try
            {
                win = new MainWindow();
                await win.InitializePanesAsync(null);
                win.Show();
                await WaitUntilAsync(() => win.IsLoaded);
                await PumpAsync(300);

                int panes = FindVisuals<FilePane>(win).Count();
                r.Check(panes >= 1, $"主窗口窗格已创建（{panes} 个）");
                // 日志分析已迁为插件，顶栏不再有内置 btnLogs；改为断言插件贡献已注册
                foreach (string id in new[] { "btnReader", "btnCompare", "btnToolbox", "btnDatabase", "btnNotes" })
                    r.Check(FindById(win, id) is Button, "顶栏入口存在：" + id);
                r.Check(Plugins.PluginHost.Instance.Contributions(Plugins.UiSlot.TopBarButton)
                            .Any(c => c.Id == "loganysis.open.topbar"),
                        "日志分析插件已注册顶栏入口");
                r.Check(FindButtonByContent(win, "设置") != null, "顶栏存在「设置」按钮");
                r.Check(FindButtonByContent(win, "命令管理") != null, "顶栏存在「命令管理」按钮");
                r.Check(FindButtonByContent(win, "关于") != null, "顶栏存在「关于」按钮");
                await CaptureAsync(r, win, "01-main");
            }
            catch (Exception ex)
            {
                r.Check(false, "MainWindow 异常：" + ex.Message);
            }
            finally
            {
                await CloseAsync(win);
            }
        }

        private static async Task RunReaderAsync(Report r, string demoDir)
        {
            r.Section("表格阅读器 ReaderWindow");
            ReaderWindow? win = null;
            Window? dummyOwner = null;
            try
            {
                string csv = Path.Combine(demoDir, "orders.csv");
                // 用一个真实显示过的窗口充当 owner，验证阅读器不会被设成从属窗（否则会始终压在 owner 之上）
                dummyOwner = new Window
                {
                    Width = 240,
                    Height = 160,
                    Left = -32000,
                    Top = -32000,
                    Opacity = 0,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Title = "reader-owner-probe"
                };
                dummyOwner.Show();
                win = ReaderWindow.Show(dummyOwner, demoDir, csv);
                r.Check(win.Owner == null, "阅读器为独立顶层窗口（传入 owner 也不建立从属关系）");
                win.ShowActivated = false;
                await WaitUntilAsync(() => win.IsLoaded && FindVisual<TablePane>(win) != null);
                bool loaded = await WaitUntilAsync(() =>
                {
                    TablePane? pane = FindVisual<TablePane>(win);
                    if (pane == null) return false;
                    var grid = pane.FindName("gridRight") as ListView;
                    return grid != null && grid.Items.Count > 1;
                }, 12000);
                r.Check(loaded, "打开 orders.csv 并加载表格数据行");
                var tabs = win.FindName("tabs") as TabControl;
                r.Check(tabs != null && tabs.Items.Count >= 1, $"阅读器页签已创建（{(tabs?.Items.Count ?? 0)} 个）");
                var tree = win.FindName("tree") as TreeView;
                r.Check(tree != null && tree.Items.Count >= 1, "左侧目录树已加载根节点");
                await PumpAsync(300);
                await CaptureAsync(r, win, "02-reader");

                // 打开第二个文件，确认多页签切换
                win.OpenFile(Path.Combine(demoDir, "products.csv"));
                bool second = await WaitUntilAsync(() =>
                {
                    var t = win.FindName("tabs") as TabControl;
                    if (t == null || t.Items.Count < 2) return false;
                    if (t.SelectedItem is TabItem ti && ti.Content is TablePane p)
                    {
                        var grid = p.FindName("gridRight") as ListView;
                        return grid != null && grid.Items.Count > 1;
                    }
                    return false;
                }, 10000);
                r.Check(second, "打开第二个文件生成新页签并加载数据");
                await PumpAsync(250);
                await CaptureAsync(r, win, "02b-reader-second-tab");
            }
            catch (Exception ex)
            {
                r.Check(false, "ReaderWindow 异常：" + ex.Message);
            }
            finally
            {
                await CloseAsync(win);
                await CloseAsync(dummyOwner);
            }
        }

        private static async Task RunLogsAsync(Report r, string demoDir)
        {
            r.Section("日志分析插件");
            Window? win = null;
            try
            {
                // 自检不能引用插件程序集，所以按契约 Id 找贡献并经 PluginInvoker 调起——
                // 这条路径同时验证了「加载 → 注册 → 上下文注入 → 启动」整条插件链路。
                var contribution = Plugins.PluginHost.Instance
                    .Contributions(Plugins.UiSlot.PaneMoreMenu)
                    .FirstOrDefault(c => c.Id == "loganysis.open.pane");
                r.Check(contribution != null, "日志分析插件已注册窗格菜单入口");
                if (contribution == null) return;

                var context = new Plugins.PluginLaunchContext
                {
                    Slot = Plugins.UiSlot.PaneMoreMenu,
                    CurrentDirectory = demoDir,
                };
                r.Check(Plugins.PluginInvoker.CanShow(contribution, context), "入口在有效目录下可显示");
                Plugins.PluginInvoker.Launch(contribution, context);

                bool shown = await WaitUntilAsync(() => (win = FindLogWindow()) != null, 8000);
                r.Check(shown, "日志分析窗口已打开");
                if (win == null) return;

                bool files = await WaitUntilAsync(() =>
                {
                    var lv = FindVisuals<ListView>(win).FirstOrDefault();
                    return lv != null && lv.Items.Count >= 1;
                }, 8000);
                r.Check(files, "日志分析扫描到演示目录的文本文件");
                await PumpAsync(250);
                await CaptureAsync(r, win, "03-logs");
            }
            catch (Exception ex)
            {
                r.Check(false, "日志分析插件异常：" + ex.Message);
            }
            finally
            {
                await CloseAsync(win);
            }
        }

        /// <summary>按标题找日志分析窗口（宿主不认识插件里的窗口类型）。</summary>
        private static Window? FindLogWindow()
        {
            foreach (Window w in Application.Current.Windows)
                if (w.IsLoaded && (w.Title ?? "").Contains("日志分析"))
                    return w;
            return null;
        }

        private static async Task RunToolboxAsync(Report r)
        {
            r.Section("工具箱 ToolboxWindow（六个页签）");
            ToolboxWindow? win = null;
            try
            {
                win = new ToolboxWindow { ShowActivated = false };
                win.Show();
                await WaitUntilAsync(() => win.IsLoaded);
                await PumpAsync(200);
                var tabs = FindVisuals<TabControl>(win).FirstOrDefault(t => t.Items.Count == 6);
                r.Check(tabs != null, "工具箱存在 6 个页签");
                if (tabs == null) return;
                string[] expected = { "JSON", "YAML", "时间戳", "编码", "HTTP", "Cron" };
                string[] headers = tabs.Items.OfType<TabItem>().Select(t => t.Header as string ?? "").ToArray();
                r.Check(headers.SequenceEqual(expected), "页签顺序正确：" + string.Join(" / ", headers));

                // JSON
                tabs.SelectedIndex = 0;
                await PumpAsync(220);
                await CaptureAsync(r, win, "04-toolbox-json");
                var jsonSrc = FindById(win, "jsonSource") as TextBox;
                r.Check(jsonSrc != null, "JSON 页签存在源码输入框 jsonSource");
                if (jsonSrc != null)
                {
                    jsonSrc.Text = "{\"b\":1,\"a\":[2,3]}";
                    var fmt = FindButtonByContent(win, "格式化");
                    r.Check(fmt != null, "JSON 页签存在「格式化」按钮");
                    if (fmt != null) { ClickButton(fmt); await PumpAsync(300); }
                    r.Check(jsonSrc.Text.Contains('\n') && jsonSrc.Text.Contains("\"a\""), "JSON 格式化输出多行文本");
                    await CaptureAsync(r, win, "04b-toolbox-json-formatted");
                }

                // YAML
                tabs.SelectedIndex = 1;
                await PumpAsync(220);
                await CaptureAsync(r, win, "05-toolbox-yaml");
                var yamlEd = FindById(win, "yamlEditor") as TextBox;
                r.Check(yamlEd != null, "YAML 页签存在编辑框 yamlEditor");
                if (yamlEd != null)
                {
                    yamlEd.Text = "name: demo\nitems:\n  - one\n  - two\n";
                    var y2j = FindButtonByContent(win, "YAML → JSON");
                    r.Check(y2j != null, "YAML 页签存在「YAML → JSON」按钮");
                    if (y2j != null) { ClickButton(y2j); await PumpAsync(200); }
                    r.Check(yamlEd.Text.Contains("\"name\"") && yamlEd.Text.Contains("\"demo\""), "YAML → JSON 转换生效");
                    await CaptureAsync(r, win, "05b-toolbox-yaml-converted");
                }

                // 时间戳
                tabs.SelectedIndex = 2;
                await PumpAsync(250);
                await CaptureAsync(r, win, "06-toolbox-time");
                var secIn = FindById(win, "timeSecInput") as TextBox;
                var secOut = FindById(win, "timeSecResult") as TextBox;
                r.Check(secIn != null && secOut != null, "时间戳页签存在秒输入与结果框");
                if (secIn != null && secOut != null)
                {
                    secIn.Text = "1700000000";
                    var conv = FindVisuals<Button>(win).FirstOrDefault(b => (b.Content as string) == "转换");
                    r.Check(conv != null, "时间戳页签存在「转换」按钮");
                    if (conv != null) { ClickButton(conv); await PumpAsync(180); }
                    r.Check(secOut.Text.Contains("2023"), "时间戳 1700000000 换算为 2023 年（实际：" + secOut.Text + "）");
                }

                // 编码
                tabs.SelectedIndex = 3;
                await PumpAsync(250);
                await CaptureAsync(r, win, "07-toolbox-encoding");
                var encIn = FindById(win, "encInput") as TextBox;
                var encOut = FindById(win, "encOutput") as TextBox;
                r.Check(encIn != null && encOut != null, "编码页签存在左右编辑框");
                if (encIn != null && encOut != null)
                {
                    encIn.Text = "验收";
                    var b64 = FindButtonByContent(win, "Base64 编码");
                    r.Check(b64 != null, "编码页签存在「Base64 编码」按钮");
                    if (b64 != null) { ClickButton(b64); await PumpAsync(180); }
                    string expectedB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("验收"));
                    r.Check(encOut.Text == expectedB64, $"Base64 编码输出正确（实际：{encOut.Text}）");
                    var md5 = FindButtonByContent(win, "MD5");
                    r.Check(md5 != null, "编码页签存在「MD5」按钮");
                    if (md5 != null) { ClickButton(md5); await PumpAsync(180); }
                    r.Check(encOut.Text.Length == 32, "MD5 输出 32 位十六进制（实际：" + encOut.Text + "）");
                }

                // HTTP
                tabs.SelectedIndex = 4;
                await PumpAsync(250);
                await CaptureAsync(r, win, "08-toolbox-http");
                var method = FindById(win, "httpMethod") as ComboBox;
                r.Check(method != null && method.Items.Count >= 4, "HTTP 页签存在方法下拉（GET/POST/PUT/DELETE）");
                r.Check(FindById(win, "httpUrl") is TextBox, "HTTP 页签存在 URL 输入框");

                // Cron
                tabs.SelectedIndex = 5;
                await PumpAsync(250);
                await CaptureAsync(r, win, "09-toolbox-cron");
                var cronIn = FindById(win, "cronExpression") as TextBox;
                var cronOut = FindById(win, "cronOutput") as TextBox;
                r.Check(cronIn != null && cronOut != null, "Cron 页签存在表达式输入与解析输出");
                if (cronIn != null && cronOut != null)
                {
                    cronIn.Text = "0 0 12 * * ?";
                    await PumpAsync(700);
                    r.Check(cronOut.Text.Length > 20 && cronOut.Text.Contains("12"),
                        "Cron 表达式解析有输出且包含字段值（长度 " + cronOut.Text.Length + "）");
                    await CaptureAsync(r, win, "09b-toolbox-cron-parsed");
                }
            }
            catch (Exception ex)
            {
                r.Check(false, "ToolboxWindow 异常：" + ex.Message);
            }
            finally
            {
                // JSON 面板被修改过会标脏，关闭前清掉脏标记以免弹确认框阻塞验收
                if (win != null)
                {
                    try
                    {
                        object? json = typeof(ToolboxWindow)
                            .GetField("_json", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(win);
                        json?.GetType().GetField("_dirty", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(json, false);
                    }
                    catch { }
                }
                await CloseAsync(win);
            }
        }

        private static async Task RunDbWindowAsync(Report r)
        {
            r.Section("数据库窗口 DbWindow（空状态 + SQL 页签）");
            DbWindow? win = null;
            try
            {
                win = new DbWindow { ShowActivated = false };
                win.Show();
                await WaitUntilAsync(() => win.IsLoaded);
                await PumpAsync(200);
                r.Check(FindById(win, "dbNewConnection") is Button, "顶栏「新建连接」按钮存在");
                r.Check(FindById(win, "dbNewQuery") is Button, "顶栏「新建查询」按钮存在");
                r.Check(FindById(win, "dbDriverManager") is Button, "顶栏「驱动管理」按钮存在");
                var status = FindById(win, "dbStatus") as TextBlock;
                r.Check(status != null && !string.IsNullOrWhiteSpace(status.Text), "状态栏有初始提示：" + (status?.Text ?? ""));
                await CaptureAsync(r, win, "10-db-empty");

                var newQuery = FindById(win, "dbNewQuery") as Button;
                if (newQuery != null)
                {
                    ClickButton(newQuery);
                    bool toolbar = await WaitUntilAsync(() => FindById(win, "dbSqlQueryBuilder") != null, 5000);
                    r.Check(toolbar, "新建查询后 SQL 页签工具栏出现「构建查询」");
                    r.Check(FindById(win, "dbSqlFormat") != null, "SQL 页签工具栏存在「格式化」");
                    r.Check(FindById(win, "dbSqlDialect") != null, "SQL 页签工具栏存在「方言翻译」");
                    await PumpAsync(250);
                    await CaptureAsync(r, win, "11-db-sql-tab");
                    var tabs = FindById(win, "dbMainTabs") as TabControl;
                    var tabListBtn = FindById(win, "dbTabList") as Button;
                    if (tabs != null && tabListBtn != null && newQuery != null)
                    {
                        for (int i = 0; i < 4; i++) ClickButton(newQuery);
                        await WaitUntilAsync(() => tabs.Items.Count >= 5, 4000);
                        await PumpAsync(350);
                        if (tabs.SelectedItem is TabItem selectedTab && selectedTab.IsLoaded)
                        {
                            Point tabRight = selectedTab.TranslatePoint(new Point(selectedTab.ActualWidth, 0), win);
                            Point btnLeft = tabListBtn.TranslatePoint(new Point(0, 0), win);
                            r.Check(tabRight.X <= btnLeft.X + 0.5,
                                $"页签拥挤时激活页签不压住右上角页签按钮（tabRight={tabRight.X:F0}, btnLeft={btnLeft.X:F0}）");
                        }
                        r.Check(FindById(win, "dbSqlConnection") is ComboBox && FindById(win, "dbSqlExecute") is Button,
                            "SQL 工具栏连接选择器与执行按钮各自可见");
                    }
                }
            }
            catch (Exception ex)
            {
                r.Check(false, "DbWindow 异常：" + ex.Message);
            }
            finally
            {
                await CloseAsync(win);
            }
        }

        private static async Task RunDbDialogsAsync(Report r)
        {
            r.Section("数据库 · 可离线打开的对话框");
            await RunWindowCaseAsync<DbConnectionDialog>(r, "连接对话框", "12-db-connection",
                () => new DbConnectionDialog(), (w, rep) =>
                {
                    rep.Check(w.Title == "新建连接", "标题为「新建连接」");
                    rep.Check(FindById(w, "dbTypeCard_mysql") != null && FindById(w, "dbTypeCard_sqlite") != null &&
                              FindById(w, "dbTypeCard_postgresql") != null && FindById(w, "dbTypeCard_sqlserver") != null &&
                              FindById(w, "dbTypeCard_hbase") != null && FindById(w, "dbTypeCard_h2") == null,
                        "新建连接先显示数据库类型选择页（5 种数据库卡片，H2 已移除）");
                    rep.Check(FindById(w, "dbTypeSearch") is TextBox && FindById(w, "dbTypeNext") is Button,
                        "类型选择页包含搜索框与「下一步」按钮");
                });

            await RunWindowCaseAsync<DbDriverDialog>(r, "驱动管理对话框", "13-db-driver",
                () => new DbDriverDialog(), (w, rep) =>
                {
                    rep.Check(w.Title == "MySQL 驱动管理", "标题为「MySQL 驱动管理」");
                    var list = FindById(w, "dbDriverList") as ListBox;
                    rep.Check(list != null && list.Items.Count == 4, "驱动管理以列表展示 4 种数据库驱动");
                    rep.Check(list?.SelectedIndex == 0, "默认选中当前连接的 MySQL 驱动");
                    var summary = FindById(w, "dbDriverSummary") as TextBlock;
                    rep.Check(summary?.Text.StartsWith("已安装 ") == true, "列表右上角显示已安装数量汇总");
                    if (list != null && list.Items.Count >= 2)
                    {
                        list.SelectedIndex = 1;
                        rep.Check(w.Title == "SQLite 驱动管理", "列表切换到 SQLite 后详情与标题同步");
                        var state = FindById(w, "dbDriverState") as TextBlock;
                        rep.Check(state?.Text.Contains("8.0.10") == true, "SQLite 详情显示所需驱动版本");
                        list.SelectedIndex = 0;
                    }
                });

            await RunWindowCaseAsync<DbDatabaseDialog>(r, "新建数据库对话框", "14-db-database",
                () => new DbDatabaseDialog(null,
                    new[] { "shop", "analytics" },
                    new List<DbCharsetInfo>
                    {
                        new() { Name = "utf8mb4", DefaultCollation = "utf8mb4_0900_ai_ci" },
                        new() { Name = "latin1", DefaultCollation = "latin1_swedish_ci" },
                    },
                    new List<DbCollationInfo>
                    {
                        new() { Charset = "utf8mb4", Name = "utf8mb4_0900_ai_ci" },
                        new() { Charset = "utf8mb4", Name = "utf8mb4_general_ci" },
                        new() { Charset = "latin1", Name = "latin1_swedish_ci" },
                    }),
                (w, rep) =>
                {
                    rep.Check(w.Title == "新建数据库", "标题为「新建数据库」");
                    rep.Check(FindById(w, "dbDatabaseName") is TextBox, "包含数据库名称输入框");
                    rep.Check(FindById(w, "dbDatabaseCharset") is ComboBox, "包含字符集下拉");
                });

            await RunWindowCaseAsync<DbDumpDialog>(r, "导出 SQL 对话框", "15-db-dump",
                () => new DbDumpDialog("shop",
                    new List<DbDumpTable>
                    {
                        new() { Name = "orders" },
                        new() { Name = "users" },
                        new() { Name = "v_order_summary", IsView = true },
                    },
                    DbDumpContent.StructureAndData, "导出 SQL"),
                (w, rep) =>
                {
                    rep.Check(w.Title == "导出 SQL", "标题为「导出 SQL」");
                    rep.Check(FindVisuals<CheckBox>(w).Count() >= 2, "包含导出对象勾选项");
                });

            await RunWindowCaseAsync<DbFilterDialog>(r, "筛选对话框", "16-db-filter",
                () => new DbFilterDialog("shop", "orders", new[] { "id", "user_id", "amount", "status" }, null, "只看大额"),
                (w, rep) =>
                {
                    rep.Check(w.Title == "筛选 - shop.orders", "标题包含库表名");
                    rep.Check(FindById(w, "dbFilterName") is TextBox, "包含筛选名称输入框");
                });

            await RunWindowCaseAsync<DbAddUserDialog>(r, "新建用户对话框", "17-db-add-user",
                () => new DbAddUserDialog(), (w, rep) =>
                {
                    rep.Check(w.Title == "新建用户", "标题为「新建用户」");
                    rep.Check(FindById(w, "dbUserNewName") is TextBox, "包含用户名输入框");
                });

            await RunWindowCaseAsync<DbChangePasswordDialog>(r, "修改密码对话框", "18-db-change-password",
                () => new DbChangePasswordDialog("app@%"), (w, rep) =>
                {
                    rep.Check(w.Title == "修改密码 - app@%", "标题包含账号");
                    rep.Check(FindVisuals<PasswordBox>(w).Count() >= 2, "包含新密码与确认密码框");
                });

            await RunWindowCaseAsync<DbDumpProgressWindow>(r, "导出进度窗口", "19-db-dump-progress",
                () => new DbDumpProgressWindow(), (w, rep) =>
                {
                    rep.Check(w.Title == "正在导出", "标题为「正在导出」");
                });

            await RunWindowCaseAsync<DbSavedQueryDialog>(r, "保存的查询对话框", "20-db-saved-query",
                () => (DbSavedQueryDialog)Activator.CreateInstance(typeof(DbSavedQueryDialog), true)!,
                (w, rep) => rep.Check(w.Title == "保存的查询", "标题为「保存的查询」"));

            await RunWindowCaseAsync<DbHistoryDialog>(r, "SQL 执行历史对话框", "21-db-history",
                () => (DbHistoryDialog)Activator.CreateInstance(typeof(DbHistoryDialog), true)!,
                (w, rep) => rep.Check(w.Title == "SQL 执行历史", "标题为「SQL 执行历史」"));

            await RunWindowCaseAsync<DbDialectDialog>(r, "SQL 方言翻译对话框", "22b-db-dialect",
                () => DbDialectDialog.CreateForTest(
                    "SELECT `id`, IFNULL(`name`, 'x') AS `n`, NOW() FROM `users` WHERE `id` > 0 LIMIT 10;",
                    DbSqlDialect.MySql, DbSqlDialect.PostgreSql),
                (w, rep) =>
                {
                    rep.Check(w.Title == "SQL 方言翻译", "标题为「SQL 方言翻译」");
                    rep.Check(FindById(w, "dbDialectSource") is ComboBox && FindById(w, "dbDialectTarget") is ComboBox,
                        "包含源方言与目标方言下拉框");
                    var output = FindById(w, "dbDialectOutput") as TextBox;
                    var warnings = FindById(w, "dbDialectWarnings") as TextBox;
                    rep.Check(output != null && output.Text.Contains("COALESCE(\"name\", 'x') AS \"n\"") &&
                              output.Text.Contains("CURRENT_TIMESTAMP") && output.Text.Contains("FROM \"users\""),
                        "MySQL→PostgreSQL 实时翻译结果正确");
                    rep.Check(warnings != null && warnings.Text.Contains("无"), "无注意项时提示区显示「无」");
                    rep.Check(FindById(w, "dbDialectInsert") is Button && FindById(w, "dbDialectNewTab") is Button &&
                              FindById(w, "dbDialectCopy") is Button, "包含插入 / 新建页签 / 复制按钮");
                    // 切换目标方言后实时重译
                    if (FindById(w, "dbDialectTarget") is ComboBox target) target.SelectedIndex = 3;
                    rep.Check(output != null && output.Text.Contains("TOP (10)") && output.Text.Contains("[users]"),
                        "切换目标方言为 SQL Server 后实时重译");
                });

            // 查询构建器：模态窗口，在对话框消息循环里截图后点取消
            r.Section("数据库 · 查询构建器 DbQueryBuilderDialog");
            await RunQueryBuilderCaptureAsync(r);
        }

        private static async Task RunQueryBuilderCaptureAsync(Report r)
        {
            Exception? driveError = null;
            bool completed = false;
            Application.Current.Dispatcher.BeginInvoke(new Action(async () =>
            {
                DbQueryBuilderDialog? dlg = null;
                try
                {
                    var sw = Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < 8000 && dlg == null)
                    {
                        dlg = Application.Current.Windows.OfType<DbQueryBuilderDialog>().FirstOrDefault();
                        if (dlg == null)
                        {
                            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                            await Task.Delay(25);
                        }
                    }
                    if (dlg == null)
                    {
                        r.Check(false, "查询构建器对话框未显示");
                        return;
                    }
                    await WaitUntilAsync(() => FindById(dlg, "dbQueryTable_orders") != null, 5000);
                    r.Check(FindById(dlg, "dbQueryTable_orders") != null, "查询构建器加载演示表列表");
                    await PumpAsync(150);
                    await CaptureAsync(r, dlg, "22-db-query-builder");
                    var cancel = FindById(dlg, "dbQueryCancel") as Button;
                    if (cancel != null) ClickButton(cancel);
                    else dlg.Close();
                    await WaitUntilAsync(() => !dlg.IsVisible, 3000);
                }
                catch (Exception ex)
                {
                    driveError = ex;
                }
                finally
                {
                    try
                    {
                        if (dlg != null && dlg.IsVisible) dlg.Close();
                    }
                    catch { }
                    completed = true;
                }
            }), DispatcherPriority.ApplicationIdle);

            var result = DbQueryBuilderDialog.ShowWithSource(null, new AcceptanceSchemaSource(),
                new[] { "shop", "analytics" }, "shop");
            var wait = Stopwatch.StartNew();
            while (!completed && wait.ElapsedMilliseconds < 5000) await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (driveError != null) r.Check(false, "查询构建器驱动异常：" + driveError.Message);
            r.Check(result == null, "查询构建器点击取消返回 null");
        }

        private static async Task RunNotesAsync(Report r)
        {
            r.Section("笔记 NoteWindow");
            NoteWindow? win = null;
            try
            {
                win = new NoteWindow { ShowActivated = false };
                win.Show();
                await WaitUntilAsync(() => win.IsLoaded);
                await PumpAsync(220);
                r.Check(win.Title.Contains("笔记"), "窗口标题包含「笔记」");
                r.Check(win.FindName("txtTitle") is TextBox, "标题输入框存在");
                r.Check(win.FindName("listNotes") is ListBox, "左侧笔记列表存在");
                r.Check(win.FindName("rtbContent") is RichTextBox, "富文本编辑区存在");
                r.Check(win.FindName("btnNew") is Button && win.FindName("btnDelete") is Button, "新建/删除按钮存在");
                await CaptureAsync(r, win, "23-notes");
            }
            catch (Exception ex)
            {
                r.Check(false, "NoteWindow 异常：" + ex.Message);
            }
            finally
            {
                await CloseAsync(win);
            }
        }

        private static async Task RunPluginStoreAsync(Report r)
        {
            r.Section("插件商店 PluginStoreWindow");
            PluginStoreWindow? win = null;
            try
            {
                // 自检不联网：商店拉不到索引时仍要能列出并管理本机已装插件
                win = new PluginStoreWindow(autoFetch: false) { ShowActivated = false };
                win.Show();
                await WaitUntilAsync(() => win.IsLoaded);
                await PumpAsync(220);
                r.Check(win.Title.Contains("插件"), "窗口标题包含「插件」");

                var grid = FindVisual<WrapPanel>(win);
                r.Check(grid != null, "卡片网格存在");
                r.Check(win.RenderedCardCount >= 1, $"商店至少渲染出一张卡片（当前 {win.RenderedCardCount} 张）");
                r.Check(Plugins.PluginHost.Instance.Results.Any(x => x.IsLoaded), "存在已成功加载的插件");
                await CaptureAsync(r, win, "24-plugin-store");

                // 详情窗：卸载、启用/禁用、打开目录、主页都收在这里
                var detail = win.CreateDetailForSelfTest();
                if (detail != null)
                {
                    detail.ShowActivated = false;
                    detail.Show();
                    await WaitUntilAsync(() => detail.IsLoaded);
                    await PumpAsync(220);
                    r.Check(detail.Title.Length > 0, "详情窗标题为插件名");
                    await CaptureAsync(r, detail, "24b-plugin-detail");
                    await CloseAsync(detail);
                }
            }
            catch (Exception ex)
            {
                r.Check(false, "插件商店异常：" + ex.Message);
            }
            finally
            {
                await CloseAsync(win);
            }
        }

        private static async Task RunSettingsAsync(Report r)
        {
            r.Section("设置 SettingsForm");
            SettingsForm? win = null;
            try
            {
                win = new SettingsForm { ShowActivated = false };
                win.Show();
                await WaitUntilAsync(() => win.IsLoaded);
                await PumpAsync(220);
                r.Check(win.Title == "设置", "标题为「设置」");
                var tabBg = FindButtonByContent(win, "背景图");
                r.Check(tabBg != null, "存在「背景图」页签按钮");
                await CaptureAsync(r, win, "24-settings-ui");
                if (tabBg != null)
                {
                    ClickButton(tabBg);
                    await PumpAsync(220);
                    bool hasBgText = FindVisuals<TextBlock>(win).Any(t => (t.Text ?? "").Contains("不透明度"));
                    r.Check(hasBgText, "切换到「背景图」页后显示背景图选项");
                    await CaptureAsync(r, win, "24b-settings-bg");
                }
            }
            catch (Exception ex)
            {
                r.Check(false, "SettingsForm 异常：" + ex.Message);
            }
            finally
            {
                await CloseAsync(win);
            }
        }

        private static async Task RunCustomCommandsAsync(Report r)
        {
            r.Section("自定义命令管理 CustomCommandManagerForm");
            CustomCommandManagerForm? win = null;
            try
            {
                win = new CustomCommandManagerForm { ShowActivated = false };
                win.Show();
                await WaitUntilAsync(() => win.IsLoaded);
                await PumpAsync(220);
                r.Check(win.Title.Contains("命令"), "标题包含「命令」：" + win.Title);
                r.Check(FindButtonByContent(win, "新增") != null, "存在「新增」按钮");
                r.Check(FindButtonByContent(win, "取消") != null, "存在「取消」按钮");
                await CaptureAsync(r, win, "25-custom-commands");
            }
            catch (Exception ex)
            {
                r.Check(false, "CustomCommandManagerForm 异常：" + ex.Message);
            }
            finally
            {
                await CloseAsync(win);
            }
        }

        private static async Task RunHelpAndAboutAsync(Report r)
        {
            r.Section("帮助与关于");
            await RunWindowCaseAsync<HelpWindow>(r, "帮助窗口", "26-help",
                () => new HelpWindow("使用说明",
                    "这是帮助窗口的验收示例内容。\n\n1. 支持多行文本与滚动。\n2. 配色跟随当前主题。\n3. 右上角可关闭窗口。"),
                (w, rep) => rep.Check(w.Title == "使用说明", "帮助窗口标题正确"));

            await RunWindowCaseAsync<UpdateForm>(r, "关于窗口", "27-about",
                () => new UpdateForm(),
                (w, rep) =>
                {
                    rep.Check(w.Title.StartsWith("关于"), "关于窗口标题正确：" + w.Title);
                    rep.Check(FindButtonByContent(w, "关闭") != null, "存在「关闭」按钮");
                });
        }

        private static async Task RunSmallDialogsAsync(Report r, string demoDir)
        {
            r.Section("通用对话框与阅读器对话框");
            await RunWindowCaseAsync<InputDialog>(r, "文本输入对话框", "28-input",
                () => new InputDialog(null, "输入名称", "请输入验收示例文本：", "示例文本"),
                (w, rep) => rep.Check(FindVisuals<TextBox>(w).Any(t => t.Text == "示例文本"), "初始文本已回填"));

            await RunWindowCaseAsync<JumpDialog>(r, "跳转行号对话框", "29-jump",
                () => new JumpDialog(null, 1000, 42),
                (w, rep) => rep.Check(FindVisuals<TextBox>(w).Any(t => t.Text == "42"), "初始行号已回填"));

            await RunWindowCaseAsync<CellEditDialog>(r, "单元格编辑对话框", "30-cell-edit",
                () => new CellEditDialog("示例单元格内容\n第二行", 3, 2, "orders.csv", "备注"),
                (w, rep) =>
                {
                    rep.Check(w.Title.Contains("备注"), "标题包含列名");
                    rep.Check(FindVisuals<RichTextBox>(w).Count() >= 1, "包含富文本编辑区");
                });

            string csv = Path.Combine(demoDir, "orders.csv");
            var entries = new List<(string display, string fullPath)>
            {
                ("orders.csv", csv),
                ("products.csv", Path.Combine(demoDir, "products.csv")),
                ("app.log", Path.Combine(demoDir, "app.log")),
            };

            await RunWindowCaseAsync<ColumnManagerDialog>(r, "列管理对话框", "31-column-manager",
                () => new ColumnManagerDialog(BuildDemoTable(), new[] { true, true, true, false }, 1, 0,
                    demoDir, csv, "orders.csv", 0, 0, null, entries),
                (w, rep) =>
                {
                    rep.Check(w.Title == "列管理", "标题为「列管理」");
                    rep.Check(FindButtonByContent(w, "全选") != null, "存在「全选」按钮");
                });

            await RunWindowCaseAsync<TargetColumnSelectDialog>(r, "选择目标列对话框", "32-target-column",
                () => new TargetColumnSelectDialog(BuildDemoTable(), 2, 0, 0, "选择目标列"),
                (w, rep) =>
                {
                    rep.Check(w.Title == "选择目标列", "标题为「选择目标列」");
                    rep.Check(FindVisuals<ListView>(w).Any(l => l.Items.Count >= 1), "列选项列表已填充");
                });

            await RunWindowCaseAsync<LinkTableSelectorDialog>(r, "选择关联表对话框", "33-link-selector",
                () => new LinkTableSelectorDialog(entries),
                (w, rep) =>
                {
                    rep.Check(w.Title == "选择关联表", "标题为「选择关联表」");
                    rep.Check(FindVisuals<ListBox>(w).Any(l => l.Items.Count == 3), "文件列表有 3 项");
                });

            await RunWindowCaseAsync<LinkTemplateDialog>(r, "关联配置模板对话框", "34-link-template",
                () => new LinkTemplateDialog(false, entries, 0, -1, demoDir),
                (w, rep) => rep.Check(w.Title.Contains("模板"), "标题包含「模板」：" + w.Title));

            await RunWindowCaseAsync<ColumnLinkSetupDialog>(r, "Tips 列关联设置对话框", "35-column-link",
                () => new ColumnLinkSetupDialog(entries, csv, 1, demoDir, 0, null),
                (w, rep) => rep.Check(w.Title.StartsWith("Tips"), "标题为 Tips 显示设置：" + w.Title));

            await RunWindowCaseAsync<DuplicateDetailForm>(r, "重复值详情对话框", "36-duplicate-detail",
                () => new DuplicateDetailForm(
                    new List<(string Value, int Count, List<int> RowIndices)>
                    {
                        ("已支付", 3, new List<int> { 0, 2, 4 }),
                        ("120.50", 2, new List<int> { 0, 2 }),
                    },
                    BuildFileTableData(csv), _ => { }),
                (w, rep) =>
                {
                    rep.Check(w.Title == "重复值详情", "标题为「重复值详情」");
                    rep.Check(FindVisuals<ListView>(w).Any(l => l.Items.Count >= 1), "重复值列表已填充");
                });
        }

        private static DataTable BuildDemoTable()
        {
            var dt = new DataTable();
            dt.Columns.Add("id");
            dt.Columns.Add("名称");
            dt.Columns.Add("金额");
            dt.Columns.Add("状态");
            dt.Rows.Add("1", "张三", "120.50", "已支付");
            dt.Rows.Add("2", "李四", "88.00", "待支付");
            dt.Rows.Add("3", "王五", "120.50", "已支付");
            return dt;
        }

        private static FileTableData BuildFileTableData(string csv)
        {
            var data = new FileTableData { FilePath = csv, Type = TableFileType.Csv, Delimiter = ',' };
            data.ColumnNames.AddRange(new[] { "id", "名称", "金额", "状态" });
            foreach (string[] cells in new[]
            {
                new[] { "1", "张三", "120.50", "已支付" },
                new[] { "2", "李四", "88.00", "待支付" },
                new[] { "3", "王五", "120.50", "已支付" },
            })
            {
                data.Rows.Add(new TableRow { Cells = cells.ToList(), OriginalRowIndex = data.Rows.Count });
            }
            return data;
        }

        private static async Task RunWindowCaseAsync<T>(Report r, string name, string screen, Func<T> create,
            Action<T, Report>? checks = null, Action<T>? beforeClose = null) where T : Window
        {
            r.Section(name);
            T? win = null;
            try
            {
                win = create();
                win.ShowActivated = false;
                win.Show();
                await WaitUntilAsync(() => win.IsLoaded, 6000);
                await PumpAsync(200);
                checks?.Invoke(win, r);
                await CaptureAsync(r, win, screen);
            }
            catch (Exception ex)
            {
                r.Check(false, $"{name} 打开/渲染异常：{ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                if (win != null)
                {
                    try { beforeClose?.Invoke(win); } catch { }
                    await CloseAsync(win);
                }
            }
        }

        // ==================== 截图与断言工具 ====================

        private static async Task CaptureAsync(Report r, Window win, string name, bool requireContent = true)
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
                if (requireContent)
                {
                    r.Check(colors >= 6, $"{name}：画面非纯色（量化色数 {colors}）");
                    r.Check(nonBg >= 0.004, $"{name}：存在可见内容（非主色占比 {nonBg:P2}）");
                }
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
            for (int i = 0; i + 3 < pixels.Length; i += 16) // 每 4 个像素采样一次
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
                try
                {
                    if (condition()) return true;
                }
                catch { }
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await Task.Delay(25);
            }
            try { return condition(); } catch { return false; }
        }

        private static async Task CloseAsync(Window? win)
        {
            if (win == null) return;
            try
            {
                if (win is MainWindow)
                {
                    typeof(MainWindow).GetField("_allowExit", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.SetValue(win, true);
                }
                if (win.IsVisible) win.Close();
            }
            catch { }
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

        private static T? FindVisual<T>(DependencyObject root) where T : DependencyObject
            => FindVisuals<T>(root).FirstOrDefault();

        private static FrameworkElement? FindById(DependencyObject root, string automationId)
        {
            foreach (FrameworkElement fe in FindVisuals<FrameworkElement>(root))
            {
                string id = AutomationProperties.GetAutomationId(fe);
                if (id.Length == 0) id = fe.Name; // WPF 无 AutomationId 时以 x:Name 兜底
                if (id == automationId) return fe;
            }
            return null;
        }

        private static Button? FindButtonByContent(DependencyObject root, string text)
        {
            foreach (Button button in FindVisuals<Button>(root))
            {
                if (button.Content is string s && s == text) return button;
            }
            return null;
        }

        private static void ClickButton(Button button)
        {
            var peer = new ButtonAutomationPeer(button);
            if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke) invoke.Invoke();
            else button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }
    }
}
