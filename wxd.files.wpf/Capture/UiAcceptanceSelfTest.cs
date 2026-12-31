using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// UI 总验收：命令行 <c>--ui-acceptance [输出目录]</c> 触发。
    /// 依次打开主要窗口、已安装的工具插件与可离线构造的对话框/面板，做基础交互断言、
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

            /// <summary>前提不成立时记一条跳过，不计入失败（例如插件未安装时不该断言它的入口）。</summary>
            public void Skip(string what) => _log.AppendLine("  [跳过] " + what);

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
                await RunFilePaneSortAsync(r, outDir);
                await RunReaderAsync(r, demoDir);
                await RunLogsAsync(r, demoDir);
                await RunToolPluginsAsync(r);
                await RunTextCompareAsync(r, demoDir);
                await RunThemeAndBackgroundAsync(r, demoDir);
                await RunDbWindowAsync(r);
                await RunDbDialogsAsync(r);
                await RunNotesAsync(r);
                await RunPluginStoreAsync(r);
                await RunMainBadgeAsync(r);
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
                // 工具箱、文本比对、笔记、数据库、阅读器都已迁成插件：顶栏不再有内置动作按钮，入口全部由插件注入
                // 插件现在不预装：装了才断言它的入口，没装就跳过（商店里用户自己装）
                bool textCompareLoaded = Plugins.PluginHost.Instance.Results.Any(x => x.IsLoaded
                    && string.Equals(x.Manifest?.Id, "text-compare", StringComparison.OrdinalIgnoreCase));
                if (textCompareLoaded)
                {
                    r.Check(Plugins.PluginHost.Instance.Contributions(Plugins.UiSlot.TopBarButton)
                                .Any(c => c.Id == "text-compare.open.topbar"),
                            "文本比对插件已注册顶栏入口");
                    r.Check(Plugins.PluginHost.Instance.Contributions(Plugins.UiSlot.TrayMenu)
                                .Any(c => c.Id == "text-compare.open.tray"),
                            "文本比对插件已注册托盘入口");
                }
                else
                {
                    r.Skip("文本比对插件未安装，跳过顶栏/托盘入口检查");
                    r.Check(FindButtonByContent(win, "文本比对") == null, "顶栏已无内置「文本比对」按钮（已迁成插件）");
                }
                bool logAnalysisLoaded = Plugins.PluginHost.Instance.Results.Any(x => x.IsLoaded
                    && string.Equals(x.Manifest?.Id, "log-analysis", StringComparison.OrdinalIgnoreCase));
                if (logAnalysisLoaded)
                    r.Check(Plugins.PluginHost.Instance.Contributions(Plugins.UiSlot.TopBarButton)
                                .Any(c => c.Id == "loganysis.open.topbar"),
                            "日志分析插件已注册顶栏入口");
                else
                    r.Skip("日志分析插件未安装，跳过顶栏入口检查");
                bool notesLoaded = Plugins.PluginHost.Instance.Results.Any(x => x.IsLoaded
                    && string.Equals(x.Manifest?.Id, "notes", StringComparison.OrdinalIgnoreCase));
                if (notesLoaded)
                    r.Check(Plugins.PluginHost.Instance.Contributions(Plugins.UiSlot.TopBarButton)
                                .Any(c => c.Id == "notes.open.topbar"),
                            "笔记插件已注册顶栏入口");
                else
                    r.Skip("笔记插件未安装，跳过顶栏入口检查");
                bool databaseLoaded = Plugins.PluginHost.Instance.Results.Any(x => x.IsLoaded
                    && string.Equals(x.Manifest?.Id, "database", StringComparison.OrdinalIgnoreCase));
                if (databaseLoaded)
                    r.Check(Plugins.PluginHost.Instance.Contributions(Plugins.UiSlot.TopBarButton)
                                .Any(c => c.Id == "database.open.topbar"),
                            "数据库插件已注册顶栏入口");
                else
                    r.Skip("数据库插件未安装，跳过顶栏入口检查");
                bool readerLoaded = Plugins.PluginHost.Instance.Results.Any(x => x.IsLoaded
                    && string.Equals(x.Manifest?.Id, "reader", StringComparison.OrdinalIgnoreCase));
                if (readerLoaded)
                {
                    r.Check(Plugins.PluginHost.Instance.Contributions(Plugins.UiSlot.TopBarButton)
                                .Any(c => c.Id == "reader.open.topbar"),
                            "阅读器插件已注册顶栏入口");
                    r.Check(Plugins.PluginHost.Instance.Contributions(Plugins.UiSlot.PaneBottomButton)
                                .Any(c => c.Id == "reader.open.pane.bottom"),
                            "阅读器插件已注册窗格底栏按钮");
                }
                else
                    r.Skip("阅读器插件未安装，跳过顶栏入口检查");
                // 带 Group 的插件顶栏贡献收成一个下拉按钮（工具插件都归在「工具」组），不逐个渲染
                var grouped = Plugins.PluginHost.Instance.Contributions(Plugins.UiSlot.TopBarButton)
                    .Where(c => !string.IsNullOrWhiteSpace(c.Group))
                    .ToList();
                if (grouped.Count > 0)
                {
                    string groupText = grouped[0].Group + " \u25BE";
                    bool hasGroupButton = FindVisuals<Button>(win).Any(b => (b.Content as string) == groupText);
                    r.Check(hasGroupButton, "顶栏存在插件分组下拉：" + groupText);
                }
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

        // ==================== 文件窗格：自然排序与过滤 ====================

        // 回归：test_3.3.10.zip 曾被排到 test_3.3.3.zip 前面（旧比较器只做整串 double.TryParse，
        // 失败后按字符序比较，'1' < '3'），用户以为文件被过滤掉了。
        private static async Task RunFilePaneSortAsync(Report r, string outDir)
        {
            r.Section("文件窗格：自然排序与过滤");
            try
            {
                // 1) 比较器纯函数：数字段按数值比较，而非字符序
                var asc = new NaturalStringComparer(SortOrder.Ascending);
                var desc = new NaturalStringComparer(SortOrder.Descending);
                r.Check(asc.Compare("test_3.3.9.zip", "test_3.3.10.zip") < 0, "自然排序：test_3.3.9.zip 排在 test_3.3.10.zip 前");
                r.Check(asc.Compare("3.3.2.zip", "3.3.10.zip") < 0, "自然排序：3.3.2.zip 排在 3.3.10.zip 前");
                r.Check(asc.Compare("file2", "file10") < 0, "自然排序：file2 排在 file10 前");
                r.Check(asc.Compare("v1.9", "v1.10") < 0, "自然排序：v1.9 排在 v1.10 前");
                r.Check(asc.Compare("a", "B") < 0 && asc.Compare("A", "a") == 0, "自然排序：非数字段不区分大小写");
                r.Check(desc.Compare("test_3.3.9.zip", "test_3.3.10.zip") > 0, "自然排序：降序时 test_3.3.10.zip 排在 test_3.3.9.zip 前");
                r.Check(asc.Compare(null, "a") < 0 && asc.Compare("a", null) > 0, "自然排序：null 排最前");

                // 2) 真实窗格：按用户截图构造同款文件名与同款过滤表达式，检查列表顺序
                string dir = Path.Combine(outDir, "sort-demo");
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                Directory.CreateDirectory(dir);
                string[] files =
                {
                    "3.0.0.zip", "3.1.0.zip", "3.1.4.zip", "3.2.0.zip", "3.3.0.zip", "3.3.2.zip", "3.3.9.zip", "3.3.10.zip",
                    "test_3.0.1.zip", "test_3.3.0.zip", "test_3.3.3.zip", "test_3.3.9.zip", "test_3.3.10.zip", "other.txt"
                };
                foreach (string n in files) File.WriteAllText(Path.Combine(dir, n), "");

                Window? win = null;
                try
                {
                    var pane = new FilePane();
                    win = new Window
                    {
                        Width = 900, Height = 600, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -3000, Top = -3000, Content = pane
                    };
                    win.Show();
                    await WaitUntilAsync(() => win.IsLoaded);
                    pane.OpenDirectory(dir);
                    await pane.WaitForLoadAsync();
                    await PumpAsync(250);

                    var lv = FindVisuals<ListView>(pane).FirstOrDefault();
                    r.Check(lv != null, "文件窗格已渲染列表");
                    if (lv == null) return;
                    List<string> Names() => lv.Items.Cast<object>()
                        .Select(o => o.GetType().GetProperty("RawName")?.GetValue(o) as string ?? "")
                        .ToList();

                    var all = Names();
                    r.Check(all.Count == files.Length, $"未过滤时显示全部文件（{all.Count}/{files.Length}）");
                    int i339 = all.IndexOf("test_3.3.9.zip"), i3310 = all.IndexOf("test_3.3.10.zip"), i333 = all.IndexOf("test_3.3.3.zip");
                    r.Check(i339 >= 0 && i3310 > i339, $"自然排序：test_3.3.10.zip 排在 test_3.3.9.zip 之后（{i339} → {i3310}）");
                    r.Check(i333 >= 0 && i339 > i333, $"自然排序：test_3.3.9.zip 排在 test_3.3.3.zip 之后（{i333} → {i339}）");
                    int z339 = all.IndexOf("3.3.9.zip"), z3310 = all.IndexOf("3.3.10.zip");
                    r.Check(z339 >= 0 && z3310 > z339, $"自然排序：3.3.10.zip 排在 3.3.9.zip 之后（{z339} → {z3310}）");

                    // 过滤：与截图一致的表达式 3.*||3.1*||test_3*
                    var filter = FindById(pane, "txtFilter") as TextBox;
                    r.Check(filter != null, "文件窗格存在过滤输入框");
                    if (filter == null) return;
                    filter.Text = "3.*||3.1*||test_3*";
                    await WaitUntilAsync(() => Names().Count == 13, 4000);
                    await PumpAsync(120);

                    var shown = Names();
                    r.Check(shown.Count == 13, $"过滤后显示 13 个文件（实际 {shown.Count}）");
                    r.Check(shown.Contains("test_3.3.10.zip"), "过滤结果包含 test_3.3.10.zip");
                    int f339 = shown.IndexOf("test_3.3.9.zip"), f3310 = shown.IndexOf("test_3.3.10.zip");
                    r.Check(f339 >= 0 && f3310 == f339 + 1, $"过滤结果中 test_3.3.10.zip 紧跟在 test_3.3.9.zip 之后（{f339} → {f3310}）");
                    r.Check(shown.Count > 0 && shown[^1] == "test_3.3.10.zip", "过滤结果最后一个为 test_3.3.10.zip");
                }
                finally
                {
                    await CloseAsync(win);
                }
            }
            catch (Exception ex)
            {
                r.Check(false, "文件窗格排序验收异常：" + ex.Message);
            }
        }

        private static Task RunReaderAsync(Report r, string demoDir)
        {
            // 阅读器已迁为插件：窗口、表格面板与全部阅读器对话框都在 wxd.files.wpf.Plugin.Reader 里，
            // 宿主不再引用它们。装了插件才有窗口，宿主自检这里只做条件断言（见 RunMainAsync 的顶栏/底栏检查）。
            r.Section("表格阅读器 ReaderWindow");
            r.Skip("阅读器已迁为插件，窗口由插件提供，宿主不再验收");
            return Task.CompletedTask;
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
                if (contribution == null)
                {
                    r.Skip("日志分析插件未安装，跳过日志分析验收");
                    return;
                }
                r.Check(contribution != null, "日志分析插件已注册窗格菜单入口");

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

        /// <summary>
        /// 工具插件验收：六个工具已拆成独立插件，默认未安装——装了哪个验哪个，没装的记一行跳过。
        /// 走契约路径（找贡献 → PluginInvoker 调起），不引用插件程序集，同时覆盖「加载 → 注册 → 启动」整条链路。
        /// </summary>
        private static async Task RunToolPluginsAsync(Report r)
        {
            r.Section("工具插件（JSON / YAML / 时间戳 / 编码 / HTTP / Cron）");
            (string Id, string Title, string Shot)[] tools =
            {
                ("tool-json.open.pane", "JSON 工具", "04-tool-json"),
                ("tool-yaml.open.pane", "YAML 工具", "05-tool-yaml"),
                ("tool-time.open.pane", "时间戳工具", "06-tool-time"),
                ("tool-encoding.open.pane", "编码工具", "07-tool-encoding"),
                ("tool-http.open.pane", "HTTP 工具", "08-tool-http"),
                ("tool-cron.open.pane", "Cron 工具", "09-tool-cron"),
            };

            int tested = 0;
            foreach (var (id, title, shot) in tools)
            {
                var contribution = Plugins.PluginHost.Instance
                    .Contributions(Plugins.UiSlot.PaneMoreMenu)
                    .FirstOrDefault(c => c.Id == id);
                if (contribution == null)
                {
                    r.Line($"未安装，跳过：{title}（{id}）");
                    continue;
                }

                Window? win = null;
                try
                {
                    Plugins.PluginInvoker.Launch(contribution,
                        new Plugins.PluginLaunchContext { Slot = Plugins.UiSlot.PaneMoreMenu });
                    bool shown = await WaitUntilAsync(() => (win = FindWindowByTitle(title)) != null, 8000);
                    r.Check(shown, $"{title} 窗口已打开");
                    if (win == null) continue;
                    await PumpAsync(250);
                    await CaptureAsync(r, win, shot);

                    switch (id)
                    {
                        case "tool-json.open.pane": await CheckJsonToolAsync(r, win); break;
                        case "tool-yaml.open.pane": await CheckYamlToolAsync(r, win); break;
                        case "tool-time.open.pane": await CheckTimeToolAsync(r, win); break;
                        case "tool-encoding.open.pane": await CheckEncodingToolAsync(r, win); break;
                        case "tool-http.open.pane": await CheckHttpToolAsync(r, win); break;
                        case "tool-cron.open.pane": await CheckCronToolAsync(r, win); break;
                    }
                    tested++;
                }
                catch (Exception ex)
                {
                    r.Check(false, $"{title} 异常：" + ex.Message);
                }
                finally
                {
                    ResetPanelDirty(win);
                    await CloseAsync(win);
                }
            }
            r.Line($"本次验收了 {tested} 个工具插件（未安装的不计入）");
        }

        private static async Task CheckJsonToolAsync(Report r, Window win)
        {
            var src = FindById(win, "jsonSource") as TextBox;
            r.Check(src != null, "JSON 工具存在源码输入框 jsonSource");
            if (src == null) return;

            src.Text = "{\"b\":1,\"a\":[2,3]}";
            var fmt = FindButtonByContent(win, "格式化");
            r.Check(fmt != null, "JSON 工具存在「格式化」按钮");
            if (fmt != null) { ClickButton(fmt); await PumpAsync(300); }
            r.Check(src.Text.Contains('\n') && src.Text.Contains("\"a\""), "JSON 格式化输出多行文本");
            await CaptureAsync(r, win, "04b-tool-json-formatted");
        }

        private static async Task CheckYamlToolAsync(Report r, Window win)
        {
            var editor = FindById(win, "yamlEditor") as TextBox;
            r.Check(editor != null, "YAML 工具存在编辑框 yamlEditor");
            if (editor == null) return;

            editor.Text = "name: demo\nitems:\n  - one\n  - two\n";
            var toJson = FindButtonByContent(win, "YAML → JSON");
            r.Check(toJson != null, "YAML 工具存在「YAML → JSON」按钮");
            if (toJson != null) { ClickButton(toJson); await PumpAsync(200); }
            r.Check(editor.Text.Contains("\"name\"") && editor.Text.Contains("\"demo\""), "YAML → JSON 转换生效");
            await CaptureAsync(r, win, "05b-tool-yaml-converted");
        }

        private static async Task CheckTimeToolAsync(Report r, Window win)
        {
            var secIn = FindById(win, "timeSecInput") as TextBox;
            var secOut = FindById(win, "timeSecResult") as TextBox;
            r.Check(secIn != null && secOut != null, "时间戳工具存在秒输入与结果框");
            if (secIn == null || secOut == null) return;

            secIn.Text = "1700000000";
            var conv = FindVisuals<Button>(win).FirstOrDefault(b => (b.Content as string) == "转换");
            r.Check(conv != null, "时间戳工具存在「转换」按钮");
            if (conv != null) { ClickButton(conv); await PumpAsync(180); }
            r.Check(secOut.Text.Contains("2023"), "时间戳 1700000000 换算为 2023 年（实际：" + secOut.Text + "）");
        }

        private static async Task CheckEncodingToolAsync(Report r, Window win)
        {
            var input = FindById(win, "encInput") as TextBox;
            var output = FindById(win, "encOutput") as TextBox;
            r.Check(input != null && output != null, "编码工具存在左右编辑框");
            if (input == null || output == null) return;

            input.Text = "验收";
            var b64 = FindButtonByContent(win, "Base64 编码");
            r.Check(b64 != null, "编码工具存在「Base64 编码」按钮");
            if (b64 != null) { ClickButton(b64); await PumpAsync(180); }
            string expected = Convert.ToBase64String(Encoding.UTF8.GetBytes("验收"));
            r.Check(output.Text == expected, $"Base64 编码输出正确（实际：{output.Text}）");

            var md5 = FindButtonByContent(win, "MD5");
            r.Check(md5 != null, "编码工具存在「MD5」按钮");
            if (md5 != null) { ClickButton(md5); await PumpAsync(180); }
            r.Check(output.Text.Length == 32, "MD5 输出 32 位十六进制（实际：" + output.Text + "）");
        }

        private static async Task CheckHttpToolAsync(Report r, Window win)
        {
            var method = FindById(win, "httpMethod") as ComboBox;
            r.Check(method != null && method.Items.Count >= 4, "HTTP 工具存在方法下拉（GET/POST/PUT/DELETE）");
            var urlBox = FindById(win, "httpUrl") as TextBox;
            r.Check(urlBox != null, "HTTP 工具存在 URL 输入框");

            // 已保存请求的加载/覆盖保存：选中存档后名称框自动回填，修改完直接点保存即可覆盖，不必重输长名称
            var nameBox = FindById(win, "httpSaveName") as TextBox;
            var save = FindButtonByContent(win, "保存");
            var delete = FindButtonByContent(win, "删除");
            var list = FindVisuals<ListBox>(win).FirstOrDefault();
            r.Check(nameBox != null && urlBox != null && save != null && delete != null && list != null,
                "HTTP 工具存在名称框、保存/删除按钮与已保存列表");
            if (nameBox == null || urlBox == null || save == null || delete == null || list == null) return;

            bool HasStatus(string text) => FindVisuals<TextBlock>(win).Any(t => (t.Text ?? "") == text);
            string name = "验收-长名称保存覆盖测试-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            string copyName = "", renamed = "";
            try
            {
                nameBox.Text = name;
                urlBox.Text = "http://127.0.0.1:9/first";
                ClickButton(save);
                await PumpAsync(200);
                r.Check(list.Items.Contains(name), "输入名称后保存：列表出现新请求");
                r.Check(HasStatus("已保存 " + name), "保存成功状态提示正确");

                // 名称框清空后点击该存档：应自动回填存档名（之前不回填，保存时必须手打一模一样的名字）
                nameBox.Text = "";
                int index = list.Items.IndexOf(name);
                list.SelectedIndex = -1;
                list.SelectedIndex = index;
                await PumpAsync(200);
                r.Check(nameBox.Text == name, $"点击已保存请求后名称框自动回填（实际：{nameBox.Text}）");
                r.Check(urlBox.Text == "http://127.0.0.1:9/first", "加载已保存请求回填 URL");

                // 修改内容后不再输入名字，直接点保存：按原名覆盖，不新增重复条目
                int before = list.Items.Count;
                urlBox.Text = "http://127.0.0.1:9/second";
                ClickButton(save);
                await PumpAsync(200);
                r.Check(HasStatus("已覆盖 " + name), "修改后直接点保存：按原名称覆盖，无需重输名称");
                r.Check(list.Items.Count == before, $"覆盖保存不新增重复条目（列表仍 {list.Items.Count} 条）");
                r.Check(!FindVisuals<TextBlock>(win).Any(t => (t.Text ?? "").Contains("先在左侧名称框")),
                    "不再提示先在名称框输入名称");

                // 名称框被清空但左侧仍选中该条时，保存仍按选中项的名称覆盖
                nameBox.Text = "";
                urlBox.Text = "http://127.0.0.1:9/third";
                ClickButton(save);
                await PumpAsync(200);
                r.Check(HasStatus("已覆盖 " + name), "名称框为空时按左侧选中项名称覆盖保存");
                r.Check(nameBox.Text == name, "覆盖后名称框回显保存名称");

                // 已保存列表：复制一份 + 原地重命名
                var renameBtn = FindById(win, "httpRename") as Button;
                var dupBtn = FindById(win, "httpDuplicate") as Button;
                r.Check(renameBtn != null && dupBtn != null, "已保存列表上方有「重命名」「复制」按钮");
                var menu = list.ContextMenu;
                var menuHeaders = menu?.Items.OfType<MenuItem>().Select(m => m.Header as string).ToList() ?? new List<string>();
                r.Check(menuHeaders.Contains("重命名") && menuHeaders.Contains("复制一份") && menuHeaders.Contains("删除"),
                    "已保存列表右键菜单含重命名/复制一份/删除");

                if (renameBtn != null && dupBtn != null)
                {
                    int beforeDup = list.Items.Count;
                    ClickButton(dupBtn);
                    await PumpAsync(250);
                    copyName = name + " - 副本";
                    r.Check(list.Items.Contains(name) && list.Items.Contains(copyName), "复制：原条目保留且生成副本条目");
                    r.Check(list.Items.Count == beforeDup + 1, $"复制后列表多一条（{list.Items.Count} 条）");
                    r.Check(HasStatus("已复制为 " + copyName + "（原条目保留；修改后保存即覆盖这份副本）"), "复制成功状态提示正确");
                    r.Check(list.SelectedItem as string == copyName && nameBox.Text == copyName, "复制后自动选中并加载副本");
                    r.Check(urlBox.Text == "http://127.0.0.1:9/third", "副本内容与原请求一致");

                    ClickButton(renameBtn);
                    await PumpAsync(200);
                    var renameEdit = FindById(win, "httpRenameEdit") as TextBox;
                    r.Check(renameEdit != null, "点「重命名」后列表项出现名称编辑框");
                    if (renameEdit != null)
                    {
                        renamed = copyName + "-改";
                        renameEdit.Text = renamed;
                        PressKey(renameEdit, Key.Enter);
                        await PumpAsync(200);
                        r.Check(list.Items.Contains(renamed) && !list.Items.Contains(copyName), "回车后列表项原地改名");
                        r.Check(HasStatus("已重命名为 " + renamed), "重命名成功状态提示正确");
                        r.Check(nameBox.Text == renamed, "重命名当前加载项后名称框同步更新");
                        r.Check(urlBox.Text == "http://127.0.0.1:9/third", "重命名不改请求内容");

                        ClickButton(renameBtn);
                        await PumpAsync(200);
                        var renameEdit2 = FindById(win, "httpRenameEdit") as TextBox;
                        if (renameEdit2 != null)
                        {
                            renameEdit2.Text = name;
                            PressKey(renameEdit2, Key.Enter);
                            await PumpAsync(200);
                            r.Check(list.Items.Contains(renamed) && list.Items.Count == beforeDup + 1,
                                "重命名为已存在的名称被拒绝，列表不变");
                            r.Check(HasStatus("名称已存在：" + name + "（未重命名）"), "重名时给出明确提示");
                        }
                        else r.Check(false, "再次重命名未出现编辑框");

                        ClickButton(renameBtn);
                        await PumpAsync(200);
                        var renameEdit3 = FindById(win, "httpRenameEdit") as TextBox;
                        if (renameEdit3 != null)
                        {
                            renameEdit3.Text = "临时名称不应生效";
                            PressKey(renameEdit3, Key.Escape);
                            await PumpAsync(200);
                            r.Check(list.Items.Contains(renamed) && !list.Items.Contains("临时名称不应生效"),
                                "Esc 取消重命名，保留原名");
                        }
                        else r.Check(false, "第三次重命名未出现编辑框");
                    }
                }

                // 发送一次请求：完成后自动切换到「响应」页签
                await CheckHttpAutoSwitchAsync(r, win, urlBox);
            }
            finally
            {
                // 清理验收写入的存档，不污染插件存储
                foreach (string target in new[] { name, copyName, renamed })
                {
                    if (string.IsNullOrEmpty(target)) continue;
                    int i = list.Items.IndexOf(target);
                    if (i < 0) continue;
                    list.SelectedIndex = -1;
                    list.SelectedIndex = i;
                    await PumpAsync(120);
                    ClickButton(delete);
                    await PumpAsync(150);
                }
            }
        }

        /// <summary>本地起一个只回一次的 TCP HTTP 服务，验证发送完成后自动切到「响应」页签。</summary>
        private static async Task CheckHttpAutoSwitchAsync(Report r, Window win, TextBox urlBox)
        {
            var tabs = FindVisuals<TabControl>(win).FirstOrDefault();
            var responseTab = tabs?.Items.OfType<TabItem>().FirstOrDefault(t => AutomationProperties.GetAutomationId(t) == "httpTabResponse")
                ?? tabs?.Items.OfType<TabItem>().FirstOrDefault(t => (t.Header as string) == "响应");
            // 未选中的页签内容不在可视树里，响应内容框直接从页签内容取
            var respBody = FindById(win, "httpRespBody") as TextBox
                ?? (responseTab?.Content as Border)?.Child as TextBox;
            var send = FindButtonByContent(win, "发送");
            r.Check(tabs != null && responseTab != null && respBody != null && send != null,
                "HTTP 工具存在页签、响应内容框与「发送」按钮");
            if (tabs == null || responseTab == null || respBody == null || send == null) return;

            var queryTab = tabs.Items.OfType<TabItem>().FirstOrDefault(t => ((t.Header as string) ?? "").StartsWith("查询"));
            r.Check(queryTab != null, "存在「查询」页签");
            if (queryTab != null) tabs.SelectedItem = queryTab;
            await PumpAsync(100);
            r.Check(queryTab != null && tabs.SelectedItem == queryTab, "发送前位于「查询」页签（非响应页）");

            const string marker = "AUTO-SWITCH-RESPONSE-OK";
            var listener = new TcpListener(IPAddress.Loopback, 0);
            int port;
            try
            {
                listener.Start();
                port = ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            catch (Exception ex)
            {
                r.Check(false, "启动本地测试 HTTP 服务失败：" + ex.Message);
                return;
            }
            var server = Task.Run(async () =>
            {
                try
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    using var stream = client.GetStream();
                    var buf = new byte[4096];
                    int total = 0;
                    while (total < buf.Length)
                    {
                        int n = await stream.ReadAsync(buf, total, buf.Length - total);
                        if (n <= 0) break;
                        total += n;
                        if (Encoding.ASCII.GetString(buf, 0, total).Contains("\r\n\r\n")) break;
                    }
                    byte[] body = Encoding.UTF8.GetBytes(marker);
                    string head = "HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: "
                        + body.Length + "\r\nConnection: close\r\n\r\n";
                    byte[] headBytes = Encoding.ASCII.GetBytes(head);
                    await stream.WriteAsync(headBytes, 0, headBytes.Length);
                    await stream.WriteAsync(body, 0, body.Length);
                    await stream.FlushAsync();
                }
                catch { }
                finally { try { listener.Stop(); } catch { } }
            });
            try
            {
                urlBox.Text = $"http://127.0.0.1:{port}/auto-switch";
                ClickButton(send);
                bool got = await WaitUntilAsync(() => respBody.Text.Contains(marker), 8000);
                await PumpAsync(150);
                r.Check(got, "本地测试请求收到响应内容");
                r.Check(ReferenceEquals(tabs.SelectedItem, responseTab) || ((tabs.SelectedItem as TabItem)?.Header as string) == "响应",
                    $"请求完成后自动切到「响应」页签（当前：{(tabs.SelectedItem as TabItem)?.Header}）");
            }
            finally
            {
                try { await Task.WhenAny(server, Task.Delay(600)); } catch { }
            }
        }

        private static async Task CheckCronToolAsync(Report r, Window win)
        {
            var input = FindById(win, "cronExpression") as TextBox;
            var output = FindById(win, "cronOutput") as TextBox;
            r.Check(input != null && output != null, "Cron 工具存在表达式输入与解析输出");
            if (input == null || output == null) return;

            input.Text = "0 0 12 * * ?";
            await PumpAsync(700);
            r.Check(output.Text.Length > 20 && output.Text.Contains("12"),
                "Cron 表达式解析有输出且包含字段值（长度 " + output.Text.Length + "）");
            await CaptureAsync(r, win, "09b-tool-cron-parsed");
        }

        private static Window? FindWindowByTitle(string title)
        {
            foreach (Window w in Application.Current.Windows)
                if (w.IsLoaded && (w.Title ?? "").Contains(title))
                    return w;
            return null;
        }

        /// <summary>面板被验收操作改脏时，关闭前清掉脏标记，避免弹确认框阻塞验收。</summary>
        private static void ResetPanelDirty(Window? win)
        {
            try
            {
                var panel = win?.Content;
                panel?.GetType().GetField("_dirty", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(panel, false);
            }
            catch { }
        }

        /// <summary>
        /// 文本比对插件验收：走契约路径调起顶栏入口，验证窗口能开、文本与表格两种模式都能比、
        /// 「只保留差异行」能筛、列结构与标题后缀符合规格。宿主不引用插件程序集，
        /// 全部按窗口标题 / 控件类型 / 按钮内容定位。
        /// </summary>
        private static async Task RunTextCompareAsync(Report r, string demoDir)
        {
            r.Section("文本比对插件");

            var contribution = Plugins.PluginHost.Instance
                .Contributions(Plugins.UiSlot.TopBarButton)
                .FirstOrDefault(c => c.Id == "text-compare.open.topbar");
            if (contribution == null)
            {
                r.Skip("文本比对插件未安装，跳过文本比对验收");
                return;
            }

            Window? win = null;
            try
            {
                var utf8 = new UTF8Encoding(false);
                string leftText = Path.Combine(demoDir, "compare-left.txt");
                string rightText = Path.Combine(demoDir, "compare-right.txt");
                File.WriteAllText(leftText, "alpha\nbeta\ngamma\ndelta\n", utf8);
                File.WriteAllText(rightText, "alpha\nBETA\ngamma\nepsilon\ndelta\n", utf8);

                string leftCsv = Path.Combine(demoDir, "compare-left.csv");
                string rightCsv = Path.Combine(demoDir, "compare-right.csv");
                File.WriteAllText(leftCsv, "id,name,hp\r\n1,slime,10\r\n2,goblin,20\r\n", utf8);
                File.WriteAllText(rightCsv, "id,name,hp\r\n1,slime,12\r\n2,goblin,20\r\n3,boss,100\r\n", utf8);

                Plugins.PluginInvoker.Launch(contribution,
                    new Plugins.PluginLaunchContext { Slot = Plugins.UiSlot.TopBarButton });

                bool shown = await WaitUntilAsync(() => (win = FindWindowByTitle("文本比对")) != null, 8000);
                r.Check(shown, "文本比对窗口已打开");
                if (win == null) return;
                await PumpAsync(250);

                var grids = FindVisuals<DataGrid>(win).ToList();
                r.Check(grids.Count == 2, $"左右各一个网格（找到 {grids.Count} 个）");
                if (grids.Count < 2) return;

                // 路径输入框在顶栏，视觉顺序就是左、右；网格单元格是 TextBlock，不会混进来
                var fields = FindVisuals<TextBox>(win).Take(2).ToList();
                r.Check(fields.Count == 2, $"左右各一个路径输入框（找到 {fields.Count} 个）");
                if (fields.Count < 2) return;

                var compare = FindButtonByContent(win, "比对");
                r.Check(compare != null, "存在「比对」按钮");
                if (compare == null) return;

                // ---------- 文本模式 ----------
                fields[0].Text = leftText;
                fields[1].Text = rightText;
                ClickButton(compare);

                bool textDone = await WaitUntilAsync(() => grids.All(g => g.Items.Count > 0), 8000);
                r.Check(textDone, $"文本模式比对出结果（左 {grids[0].Items.Count} 行 / 右 {grids[1].Items.Count} 行）");
                r.Check(grids[0].Items.Count == grids[1].Items.Count, "两侧行数一致（共用同一份对齐结果）");
                r.Check(grids.All(g => g.Columns.Count == 2), $"文本模式列结构：行号 + 内容（实际 {grids[0].Columns.Count} 列）");

                string? status = FindVisuals<TextBlock>(win).Select(t => t.Text ?? "")
                    .FirstOrDefault(t => t.Contains("修改") || t.Contains("新增") || t.Contains("删除"));
                r.Check(!string.IsNullOrEmpty(status), "状态栏给出差异统计：" + status);

                // 内容列必须真的有文字且前景色非空：把 Foreground 绑成 null 会断掉继承链，文字整片看不见
                var contentCells = FindVisuals<DataGridCell>(win)
                    .Where(c => (c.Column?.Header as string) == "内容")
                    .Take(2)
                    .ToList();
                r.Check(contentCells.Count == 2 && contentCells.All(c =>
                            FindVisuals<TextBlock>(c).FirstOrDefault() is { } tb
                            && !string.IsNullOrEmpty(tb.Text)
                            && tb.Foreground is SolidColorBrush { Opacity: > 0 }),
                    "内容列有文字且前景色非空（" + string.Join(" / ",
                        contentCells.Select(c => FindVisuals<TextBlock>(c).FirstOrDefault()?.Text)) + "）");

                // 逐行核对内容：行虚拟化用回收容器时会带上批行的状态，偶发「底色对、文字却是别的行」。
                // 现在网格改成 Standard 虚拟化且列只在结构变化时重建，这里把结果固化成断言防回归。
                static List<string> RowTexts(DataGrid grid) => FindVisuals<DataGridRow>(grid)
                    .Select(row => FindVisuals<DataGridCell>(row).Skip(1).FirstOrDefault())
                    .Select(cell => cell == null ? "?" : FindVisuals<TextBlock>(cell).FirstOrDefault()?.Text ?? "")
                    .ToList();

                var leftTexts = RowTexts(grids[0]);
                var rightTexts = RowTexts(grids[1]);
                r.Check(leftTexts.SequenceEqual(new[] { "alpha", "beta", "gamma", "", "delta" }),
                    "左侧逐行内容正确（" + string.Join(" / ", leftTexts) + "）");
                r.Check(rightTexts.SequenceEqual(new[] { "alpha", "BETA", "gamma", "epsilon", "delta" }),
                    "右侧逐行内容正确（" + string.Join(" / ", rightTexts) + "）");

                // 差异行必须带底色：左侧第 2 行是修改，右侧第 4 行是新增
                bool leftTinted = FindVisuals<DataGridRow>(grids[0]).Skip(1).FirstOrDefault() is { } tintRow
                    && FindVisuals<DataGridCell>(tintRow).Skip(1).FirstOrDefault()?.Background
                        is SolidColorBrush { Color.A: > 0 };
                bool rightTinted = FindVisuals<DataGridRow>(grids[1]).Skip(3).FirstOrDefault() is { } addRow
                    && FindVisuals<DataGridCell>(addRow).Skip(1).FirstOrDefault()?.Background
                        is SolidColorBrush { Color.A: > 0 };
                r.Check(leftTinted && rightTinted, "差异行有底色标记（左侧修改行 / 右侧新增行）");

                await CaptureAsync(r, win, "10-text-compare-text");

                // 交换左右：路径对调并按新方向重新比对，网格内容与左右标题跟着换
                var swap = FindButtonByContent(win, "交换左右");
                r.Check(swap != null, "存在「交换左右」按钮");
                if (swap != null)
                {
                    ClickButton(swap);
                    bool swapped = await WaitUntilAsync(() =>
                        fields[0].Text.EndsWith("compare-right.txt", StringComparison.OrdinalIgnoreCase)
                        && fields[1].Text.EndsWith("compare-left.txt", StringComparison.OrdinalIgnoreCase)
                        && grids[0].Items.Count > 0
                        && RowTexts(grids[0]).SequenceEqual(new[] { "alpha", "BETA", "gamma", "epsilon", "delta" }));
                    r.Check(swapped, "点「交换左右」后路径对调并按新方向重新比对");
                    r.Check(FindVisuals<TextBlock>(win).Any(t => (t.Text ?? "").StartsWith("左：compare-right.txt")),
                        "左侧标题跟随交换更新");
                    await PumpAsync(200);
                }

                // 只保留差异行：行数应减少
                var onlyDiff = FindVisuals<CheckBox>(win).FirstOrDefault(c => (c.Content as string) == "只保留差异行");
                r.Check(onlyDiff != null, "存在「只保留差异行」复选框");
                if (onlyDiff != null)
                {
                    int before = grids[0].Items.Count;
                    onlyDiff.IsChecked = true;
                    await PumpAsync(250);
                    int after = grids[0].Items.Count;
                    r.Check(after > 0 && after < before, $"勾选后只剩差异行（{before} → {after}）");
                    onlyDiff.IsChecked = false;
                    await PumpAsync(200);
                }

                // ---------- 表格模式 ----------
                fields[0].Text = leftCsv;
                fields[1].Text = rightCsv;
                ClickButton(compare);

                bool tableDone = await WaitUntilAsync(() => grids.All(g => g.Columns.Count >= 4), 8000);
                r.Check(tableDone, $"表格模式列结构：行号 + A/B/C（实际 {grids[0].Columns.Count} 列）");
                r.Check(grids.All(g => g.Items.Count == 4), $"表格按行号对齐（左右各 3/4 行 → 4 行，实际 {grids[0].Items.Count} 行）");
                r.Check(FindVisuals<TextBlock>(win).Any(t => (t.Text ?? "").Contains("（表格）")),
                    "两侧标题带「（表格）」后缀");

                await CaptureAsync(r, win, "11-text-compare-table");
            }
            catch (Exception ex)
            {
                r.Check(false, "文本比对插件异常：" + ex.Message);
            }
            finally
            {
                await CloseAsync(win);
            }
        }

        /// <summary>
        /// 主题与背景图对插件是否生效：打开文本比对插件窗口并比对出差异行后切换皮肤/明暗，
        /// 断言插件窗口里由代码算出的画刷（正文色、差异底色）与 DynamicResource 令牌都跟着变；
        /// 再设置背景图，断言插件窗口铺上壁纸、网格底色令牌换成半透明遮罩、纯色皮肤不叠壁纸、移除后恢复。
        /// 主题切换走主窗右键菜单调用的同一个入口 <see cref="Theme.Set"/>，背景图走设置页调用的 <see cref="AppBackground"/> 入口。
        /// </summary>
        private static async Task RunThemeAndBackgroundAsync(Report r, string demoDir)
        {
            r.Section("主题与背景图（对插件生效）");

            var contribution = Plugins.PluginHost.Instance
                .Contributions(Plugins.UiSlot.TopBarButton)
                .FirstOrDefault(c => c.Id == "text-compare.open.topbar");
            if (contribution == null)
            {
                r.Skip("文本比对插件未安装，跳过主题/背景对插件生效的验收");
                return;
            }

            UiSkin originalSkin = Theme.Skin;
            bool originalDark = Theme.Dark;
            bool hadImage = AppBackground.HasImage;
            bool imageSet = false;
            Window? win = null;
            try
            {
                var utf8 = new UTF8Encoding(false);
                string left = Path.Combine(demoDir, "theme-left.txt");
                string right = Path.Combine(demoDir, "theme-right.txt");
                File.WriteAllText(left, "alpha\nbeta\ngamma\ndelta\n", utf8);
                File.WriteAllText(right, "alpha\nBETA\ngamma\nepsilon\ndelta\n", utf8);

                Plugins.PluginInvoker.Launch(contribution,
                    new Plugins.PluginLaunchContext { Slot = Plugins.UiSlot.TopBarButton });
                bool shown = await WaitUntilAsync(() => (win = FindWindowByTitle("文本比对")) != null, 8000);
                r.Check(shown, "文本比对插件窗口已打开");
                if (win == null) return;
                await PumpAsync(250);

                var grids = FindVisuals<DataGrid>(win).ToList();
                var fields = FindVisuals<TextBox>(win).Take(2).ToList();
                var compare = FindButtonByContent(win, "比对");
                if (grids.Count < 2 || fields.Count < 2 || compare == null)
                {
                    r.Check(false, "文本比对窗口缺少必要控件");
                    return;
                }
                fields[0].Text = left;
                fields[1].Text = right;
                ClickButton(compare);
                bool done = await WaitUntilAsync(() => grids.All(g => g.Items.Count > 0), 8000);
                r.Check(done, "比对出差异行（主题切换前）");
                if (!done) return;
                await PumpAsync(200);

                // 切换前基准：正文前景色（插件按 Theme.P.Text 算）、差异底色（插件按 Theme.CellTint 算）、网格底色（DynamicResource Tk.Surface）
                Color? text0 = ContentTextColor(win);
                Color? diff0 = DiffCellColor(win);
                Color? grid0 = GridSurfaceColor(win);
                r.Check(text0 != null && diff0 != null && grid0 != null,
                    $"切换前取到基准颜色（正文 {text0} / 差异底 {diff0} / 网格底 {grid0}）");
                Color? unchanged0 = UnchangedRowBackColor(win);
                r.Check(unchanged0 is { } u0 && !Theme.IsDark(u0), $"浅色主题下未修改行底色为浅色（{unchanged0}）");

                // ---------- 切换主题：德古拉紫 + 深色 ----------
                Theme.Set(UiSkin.Dracula, true);
                await PumpAsync(350);
                r.Check(Theme.Skin == UiSkin.Dracula && Theme.Dark, "主题已切到「德古拉紫」深色");

                bool pluginRepainted = await WaitUntilAsync(() =>
                {
                    Color? t = ContentTextColor(win);
                    Color? d = DiffCellColor(win);
                    return t != null && d != null && t != text0 && d != diff0;
                }, 3000);
                Color? text1 = ContentTextColor(win);
                Color? diff1 = DiffCellColor(win);
                Color? grid1 = GridSurfaceColor(win);
                r.Check(pluginRepainted, $"插件窗口跟随换肤：正文色与差异底色都变了（{text0}→{text1}，{diff0}→{diff1}）");
                r.Check(grid1 == Theme.P.Surface && grid1 != grid0,
                    $"插件网格底色跟随主题令牌 Tk.Surface（{grid0}→{grid1}）");
                r.Check(ContentTextColor(win) is { } tc && DiffCellColor(win) is { } dc && tc != dc,
                    "深色主题下差异行文字与底色仍可区分");
                Color? unchanged1 = UnchangedRowBackColor(win);
                r.Check(unchanged1 is { } u1 && Theme.IsDark(u1),
                    $"深色主题下未修改行底色随主题变深（{unchanged0}→{unchanged1}）");
                await CaptureAsync(r, win, "12-theme-dark-compare");

                // ---------- 背景图 ----------
                if (hadImage)
                {
                    r.Skip("本机已配置背景图，跳过背景图验收（避免改动用户设置）");
                }
                else
                {
                    string wallpaper = MakeTestWallpaper(demoDir);
                    string? error = AppBackground.TrySetImage(wallpaper);
                    r.Check(error == null, "设置测试背景图成功" + (error == null ? "" : "：" + error));
                    if (error == null) imageSet = true;
                    await PumpAsync(350);
                    r.Check(AppBackground.IsActive, "背景图服务进入激活状态");

                    bool bgApplied = await WaitUntilAsync(() =>
                        win.Background is ImageBrush && GridSurfaceColor(win) is { } c && c.A < 255, 3000);
                    r.Check(bgApplied, "插件窗口铺上背景图（Window.Background 为 ImageBrush）");
                    r.Check(GridSurfaceColor(win) is { A: < 255 }, "插件网格底色令牌换成半透明遮罩（透出壁纸）");
                    r.Check(win.Resources.Contains("Tk.Surface") && win.Resources["Tk.Surface"] is SolidColorBrush { Color.A: < 255 },
                        "窗口作用域 Tk.Surface 为半透明 Veil");
                    await CaptureAsync(r, win, "13-bg-compare");

                    // 不透明度联动：调到 100% 时遮罩更透（alpha 更小）
                    byte alpha70 = GridSurfaceColor(win)?.A ?? 255;
                    AppBackground.SetOpacity(100);
                    await PumpAsync(300);
                    byte alpha100 = GridSurfaceColor(win)?.A ?? 255;
                    r.Check(alpha100 < alpha70, $"不透明度调到 100% 后遮罩更透（alpha {alpha70} → {alpha100}）");
                    AppBackground.SetOpacity(70);
                    await PumpAsync(250);

                    // 纯色皮肤不叠壁纸
                    Theme.Set(UiSkin.Solid, true);
                    await PumpAsync(350);
                    bool solidCleared = await WaitUntilAsync(() =>
                        win.Background is not ImageBrush && !win.Resources.Contains("Tk.Surface"), 3000);
                    r.Check(solidCleared, "纯色皮肤不叠背景图（插件窗口恢复纯色底）");
                    r.Check(AppBackground.IsActive, "纯色皮肤下背景图设置保留（切回其他皮肤可恢复）");
                    await CaptureAsync(r, win, "13b-solid-compare");

                    // 切回非纯色皮肤，背景图自动恢复
                    Theme.Set(UiSkin.Dracula, true);
                    await PumpAsync(350);
                    bool bgBack = await WaitUntilAsync(() => win.Background is ImageBrush, 3000);
                    r.Check(bgBack, "切回德古拉紫后插件窗口重新铺上背景图");

                    // 移除背景图
                    AppBackground.Clear();
                    await PumpAsync(350);
                    bool bgCleared = await WaitUntilAsync(() =>
                        win.Background is not ImageBrush && !win.Resources.Contains("Tk.Surface"), 3000);
                    r.Check(bgCleared && !AppBackground.IsActive, "移除背景图后插件窗口恢复主题底色");
                    imageSet = false;
                }
            }
            catch (Exception ex)
            {
                r.Check(false, "主题/背景验收异常：" + ex.Message);
            }
            finally
            {
                if (imageSet && !hadImage)
                {
                    try { AppBackground.Clear(); } catch { }
                }
                try { Theme.Set(originalSkin, originalDark); } catch { }
                await PumpAsync(200);
                r.Check(Theme.Skin == originalSkin && Theme.Dark == originalDark, "验收结束恢复原主题");
                await CloseAsync(win);
            }
        }

        private static Color? ContentTextColor(Window win)
        {
            foreach (var cell in FindVisuals<DataGridCell>(win))
            {
                if ((cell.Column?.Header as string) != "内容") continue;
                if (FindVisuals<TextBlock>(cell).FirstOrDefault()?.Foreground is SolidColorBrush b) return b.Color;
            }
            return null;
        }

        private static Color? DiffCellColor(Window win)
        {
            var grid = FindVisuals<DataGrid>(win).FirstOrDefault();
            if (grid == null) return null;
            // 左侧第 2 行是修改行（beta → BETA），差异底色非透明
            var row = FindVisuals<DataGridRow>(grid).Skip(1).FirstOrDefault();
            var cell = row == null ? null : FindVisuals<DataGridCell>(row).Skip(1).FirstOrDefault();
            return cell?.Background is SolidColorBrush b && b.Color.A > 0 ? b.Color : null;
        }

        private static Color? GridSurfaceColor(Window win)
            => FindVisuals<DataGrid>(win).FirstOrDefault()?.Background is SolidColorBrush b ? b.Color : null;

        /// <summary>未修改行的实际底色：单元格透明时依次取行底色、网格底色（DataGrid 默认行底色是白色，深色主题会露白）。</summary>
        private static Color? UnchangedRowBackColor(Window win)
        {
            var grid = FindVisuals<DataGrid>(win).FirstOrDefault();
            if (grid == null) return null;
            var row = FindVisuals<DataGridRow>(grid).FirstOrDefault();
            var cell = row == null ? null : FindVisuals<DataGridCell>(row).Skip(1).FirstOrDefault();
            if (cell == null) return null;
            if (cell.Background is SolidColorBrush cb && cb.Color.A > 0) return cb.Color;
            if (row!.Background is SolidColorBrush rb && rb.Color.A > 0) return rb.Color;
            return grid.Background is SolidColorBrush gb ? gb.Color : null;
        }

        private static string MakeTestWallpaper(string dir)
        {
            string path = Path.Combine(dir, "wallpaper-test.png");
            const int w = 160, h = 100;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var brush = new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromRgb(0x2B, 0x6C, 0xB0), 0),
                    new GradientStop(Color.FromRgb(0xF2, 0xA9, 0x3B), 0.55),
                    new GradientStop(Color.FromRgb(0xC0, 0x39, 0x2B), 1),
                }, new Point(0, 0), new Point(1, 1));
                dc.DrawRectangle(brush, null, new Rect(0, 0, w, h));
                dc.DrawEllipse(Brushes.White, null, new Point(40, 30), 14, 14);
            }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write)) enc.Save(fs);
            return path;
        }

        private static Task RunDbWindowAsync(Report r)
        {
            r.Section("数据库窗口 DbWindow（空状态 + SQL 页签）");
            // 数据库已迁为插件（database）：窗口类型不在宿主里，宿主自检不再验收它的窗口。
            // 顶栏入口与托盘项改由插件注入，宿主只保证注入容器可用（见「插件商店」与「已加载插件」两节）。
            r.Skip("数据库已迁为插件，窗口由插件提供，宿主不再验收");
            return Task.CompletedTask;
        }

        private static Task RunDbDialogsAsync(Report r)
        {
            r.Section("数据库 · 可离线打开的对话框");
            r.Skip("数据库已迁为插件，对话框由插件提供，宿主不再验收");
            return Task.CompletedTask;
        }

        private static Task RunNotesAsync(Report r)
        {
            r.Section("笔记 NoteWindow");
            // 笔记已迁为插件（notes）：窗口类型不在宿主里，宿主自检不再验收它的窗口。
            // 顶栏入口与托盘项改由插件注入，宿主只保证注入容器可用（见「插件商店」与「已加载插件」两节）。
            r.Skip("笔记已迁为插件，窗口由插件提供，宿主不再验收");
            return Task.CompletedTask;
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

                // 插件不预装：autoFetch 关闭时商店只列本机已装，一个都没装就没有卡片可渲染
                if (Plugins.PluginHost.Instance.Results.Count > 0)
                {
                    var grid = FindVisual<WrapPanel>(win);
                    r.Check(grid != null, "卡片网格存在");
                    r.Check(win.RenderedCardCount >= 1, $"商店至少渲染出一张卡片（当前 {win.RenderedCardCount} 张）");
                    r.Check(Plugins.PluginHost.Instance.Results.Any(x => x.IsLoaded), "存在已成功加载的插件");

                    // 卡片上要能看出当前版本与安装时间（可更新时版本行会带 → 目标版本）
                    var cardTexts = FindVisuals<TextBlock>(win).Select(t => t.Text ?? "").ToList();
                    r.Check(cardTexts.Any(t => t.StartsWith("v") && t.Contains('.')), "卡片显示版本号");
                    r.Check(cardTexts.Any(t => t.Contains("安装于")), "已安装插件卡片显示安装时间");
                }
                else
                {
                    r.Skip("本机没有已装插件：商店只列本机已装，卡片与加载相关检查跳过");
                }
                r.Check(win.DuplicateCardCount == 0, $"同一插件只出现一次（重复 {win.DuplicateCardCount}）");
                await CaptureAsync(r, win, "24-plugin-store");

                // 程序目录带了随包索引时再拉一次本地源：按分类分组、已安装留在原分类里要有仓库数据才真正被验证到（全程不联网）
                if (File.Exists(Plugins.Store.PluginStoreClient.LocalCatalogPath))
                {
                    Plugins.Store.PluginStoreService.Instance.SetSources(new[] { "local" });
                    try
                    {
                        await win.RefreshAsync();
                        await PumpAsync(220);
                        r.Check(win.RenderedCardCount >= 1, $"拉取随包索引后仍渲染出卡片（当前 {win.RenderedCardCount} 张）");
                        r.Check(win.DuplicateCardCount == 0, $"有仓库数据时同一插件只出现一次（重复 {win.DuplicateCardCount}）");
                        await CaptureAsync(r, win, "24c-plugin-store-catalog");
                    }
                    finally
                    {
                        Plugins.Store.PluginStoreService.Instance.SetSources(Array.Empty<string>());
                    }
                }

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

        /// <summary>
        /// 主窗口「插件商店」按钮的更新角标：拉到带新版本的索引后，角标要显示可更新数量、悬停提示列出插件；
        /// 更新全部待生效（可更新数量归零）后角标要收起。全程只读程序目录随包索引，不联网。
        /// </summary>
        private static async Task RunMainBadgeAsync(Report r)
        {
            r.Section("主窗口 · 插件商店更新角标");
            MainWindow? win = null;
            try
            {
                if (!File.Exists(Plugins.Store.PluginStoreClient.LocalCatalogPath))
                {
                    r.Skip("程序目录没有随包索引 plugins.json，跳过角标检查");
                    return;
                }
                var service = Plugins.Store.PluginStoreService.Instance;
                service.SetSources(new[] { "local" });
                Plugins.Store.CatalogFetchResult fetched;
                try { fetched = await service.FetchCatalogAsync(); }
                finally { service.SetSources(Array.Empty<string>()); }
                if (!fetched.Ok)
                {
                    r.Skip("本地随包索引拉取失败，跳过角标检查：" + string.Join("；", fetched.Errors));
                    return;
                }
                int expected = service.UpdateCount;
                if (expected == 0)
                {
                    r.Skip("随包索引里没有比本机更新的插件版本，跳过角标检查");
                    return;
                }
                r.Check(expected >= 1, $"拉到索引后可更新插件数量为 {expected}");

                win = new MainWindow();
                await win.InitializePanesAsync(null);
                win.Show();
                await WaitUntilAsync(() => win.IsLoaded);
                await PumpAsync(300);

                var badge = win.FindName("pluginStoreBadge") as Border;
                var badgeText = win.FindName("pluginStoreBadgeText") as TextBlock;
                var button = win.FindName("btnPluginStore") as Button;
                r.Check(badge != null, "主窗口存在插件商店角标");
                r.Check(button != null, "主窗口存在「插件商店」按钮");
                r.Check(badge != null && badge.Visibility == Visibility.Visible, "有可更新插件时角标可见");
                string expectedText = expected > 99 ? "99+" : expected.ToString();
                r.Check(badgeText != null && badgeText.Text == expectedText,
                    $"角标数量显示为 {expectedText}（实际 {badgeText?.Text}）");
                string tip = button?.ToolTip as string ?? "";
                r.Check(tip.Contains("可更新") && tip.Contains(service.KnownUpdates[0].Entry.Name),
                    "按钮悬停提示列出可更新插件：" + tip);
                await CaptureAsync(r, win, "01b-main-badge");

                // 模拟更新已全部下载待生效：可更新数量归零，角标应随之收起（不真正写盘，只改服务内部状态）
                var publish = typeof(Plugins.Store.PluginStoreService).GetMethod("PublishKnownUpdates",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                var lastFetched = typeof(Plugins.Store.PluginStoreService).GetField("_lastFetched",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                r.Check(publish != null && lastFetched != null, "找到角标刷新入口（PublishKnownUpdates/_lastFetched）");
                if (publish != null && lastFetched != null)
                {
                    lastFetched.SetValue(service, null);
                    publish.Invoke(service, new object?[] { null });
                    await PumpAsync(150);
                    r.Check(service.UpdateCount == 0, "索引清空后可更新数量归零");
                    r.Check(badge != null && badge.Visibility != Visibility.Visible, "没有可更新插件时角标收起");
                    r.Check(!(button?.ToolTip as string ?? "").Contains("可更新"), "没有可更新插件时悬停提示恢复默认文案");
                }
            }
            catch (Exception ex)
            {
                r.Check(false, "插件商店更新角标异常：" + ex.Message);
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
            r.Section("通用对话框");
            await RunWindowCaseAsync<InputDialog>(r, "文本输入对话框", "28-input",
                () => new InputDialog(null, "输入名称", "请输入验收示例文本：", "示例文本"),
                (w, rep) => rep.Check(FindVisuals<TextBox>(w).Any(t => t.Text == "示例文本"), "初始文本已回填"));

            // 单元格编辑对话框宿主与阅读器插件各有一份（宿主「命令管理」还在用），这里验宿主这份
            await RunWindowCaseAsync<CellEditDialog>(r, "单元格编辑对话框", "30-cell-edit",
                () => new CellEditDialog("示例单元格内容\n第二行", 3, 2, "orders.csv", "备注"),
                (w, rep) =>
                {
                    rep.Check(w.Title.Contains("备注"), "标题包含列名");
                    rep.Check(FindVisuals<RichTextBox>(w).Count() >= 1, "包含富文本编辑区");
                });

            // 跳转行号 / 列管理 / 目标列 / 关联表 / 关联模板 / Tips 列关联 / 重复值详情
            // 这七个对话框已随阅读器迁为插件，宿主不再验收。
            r.Skip("阅读器专属对话框已迁为插件（跳转行号/列管理/目标列/关联表/关联模板/Tips 列关联/重复值详情），宿主不再验收");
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

        private static void PressKey(UIElement target, Key key)
        {
            var source = PresentationSource.FromVisual(target);
            if (source == null) return;
            target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
            {
                RoutedEvent = Keyboard.KeyDownEvent
            });
        }

        private static void ClickButton(Button button)
        {
            var peer = new ButtonAutomationPeer(button);
            if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke) invoke.Invoke();
            else button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }
    }
}
