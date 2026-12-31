using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// WPF 入口。与 WinForms 版的 Program.Main 一一对应：
    /// 异常兜底 → 同目录单实例 → 恢复主题 → 开主窗。
    /// </summary>
    public partial class App : Application
    {
        private int _handlingFatal;

        /// <summary>
        /// 查询构建器黑盒自检入口。这个自检整体就是数据库查询构建器的界面驱动，
        /// 数据库迁成插件后它跟着进了插件程序集——宿主不引用插件，按类型全名反射调用。
        /// </summary>
        private static void RunPluginUiSelfTest(string? dir)
        {
            bool loaded = Plugins.PluginHost.Instance.Results.Any(r => r.IsLoaded
                && string.Equals(r.Manifest?.Id, "database", StringComparison.OrdinalIgnoreCase));
            if (!loaded)
            {
                Console.WriteLine("数据库插件未安装，无法运行 --ui-selftest：先在插件商店安装「数据库」再试。");
                return;
            }

            Type? type = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                type = asm.GetType("wxd.files.wpf.UiBlackBoxSelfTest", throwOnError: false);
                if (type != null) break;
            }

            var run = type?.GetMethod("Run",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (run == null)
            {
                Console.WriteLine("数据库插件里没有找到 UiBlackBoxSelfTest.Run。");
                return;
            }

            if (run.Invoke(null, new object?[] { dir }) is string report && !string.IsNullOrEmpty(report))
                Console.WriteLine("报告: " + report);
        }

        /// <summary>
        /// 数据库实时验收入口。数据库已迁为插件（database），自检类型在插件程序集里，
        /// 宿主不引用插件——按类型全名反射找到后调用；插件没装或找不到入口就提示并返回。
        /// </summary>
        private static async Task RunPluginDbAcceptanceAsync(string? dir, string host, int port,
            string user, string password, string database)
        {
            bool loaded = Plugins.PluginHost.Instance.Results.Any(r => r.IsLoaded
                && string.Equals(r.Manifest?.Id, "database", StringComparison.OrdinalIgnoreCase));
            if (!loaded)
            {
                Console.WriteLine("数据库插件未安装，无法运行 --db-acceptance：先在插件商店安装「数据库」再试。");
                return;
            }

            Type? type = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                type = asm.GetType("wxd.files.wpf.DbLiveAcceptanceSelfTest", throwOnError: false);
                if (type != null) break;
            }

            var run = type?.GetMethod("RunAsync",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (run == null)
            {
                Console.WriteLine("数据库插件里没有找到 DbLiveAcceptanceSelfTest.RunAsync。");
                return;
            }

            object? result = run.Invoke(null, new object?[] { dir, host, port, user, password, database });
            if (result is Task task) await task;
        }

        /// <summary>
        /// 文本比对插件自检入口。比对引擎与窗口里的纯函数都迁进了插件（text-compare），
        /// 宿主不引用插件——按类型全名反射找到 <c>TextCompareSelfTest.Run</c> 后调用；
        /// 插件没装或找不到入口就提示并返回 1。
        /// </summary>
        private static int RunPluginTextCompareSelfTest(string? dir)
        {
            bool loaded = Plugins.PluginHost.Instance.Results.Any(r => r.IsLoaded
                && string.Equals(r.Manifest?.Id, "text-compare", StringComparison.OrdinalIgnoreCase));
            if (!loaded)
            {
                Console.WriteLine("文本比对插件未安装，无法运行 --text-compare-selftest：先在插件商店安装「文本比对」再试。");
                return 1;
            }

            Type? type = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                type = asm.GetType("wxd.files.wpf.Plugin.TextCompare.SelfTest.TextCompareSelfTest", throwOnError: false);
                if (type != null) break;
            }

            var run = type?.GetMethod("Run",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (run == null)
            {
                Console.WriteLine("文本比对插件里没有找到 TextCompareSelfTest.Run。");
                return 1;
            }

            return run.Invoke(null, new object?[] { dir }) is int code ? code : 1;
        }

        /// <summary>日志分析插件自检：按类型全名反射调用插件里的 LogAnalysisSelfTest.Run（宿主不引用插件）。</summary>
        private static int RunPluginLogAnalysisSelfTest(string? dir)
        {
            bool loaded = Plugins.PluginHost.Instance.Results.Any(r => r.IsLoaded
                && string.Equals(r.Manifest?.Id, "log-analysis", StringComparison.OrdinalIgnoreCase));
            if (!loaded)
            {
                Console.WriteLine("日志分析插件未安装，无法运行 --log-analysis-selftest：先在插件商店安装「日志分析」再试。");
                return 1;
            }

            Type? type = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                type = asm.GetType("wxd.files.wpf.Plugin.LogAnalysis.SelfTest.LogAnalysisSelfTest", throwOnError: false);
                if (type != null) break;
            }

            var run = type?.GetMethod("Run",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (run == null)
            {
                Console.WriteLine("日志分析插件里没有找到 LogAnalysisSelfTest.Run。");
                return 1;
            }

            return run.Invoke(null, new object?[] { dir }) is int code ? code : 1;
        }

        protected override async void OnStartup(StartupEventArgs e)
        {
            EnsureWritableTemp();

            // 截屏自检：不建主窗、不走单实例，跑完直接退出
            string[] argv = Environment.GetCommandLineArgs();
            for (int i = 0; i < argv.Length; i++)
            {
                if (!argv[i].Equals("--shot-selftest", StringComparison.OrdinalIgnoreCase)) continue;
                string dir = i + 1 < argv.Length && !argv[i + 1].StartsWith("-") ? argv[i + 1] : null!;
                ShotSelfTest.Run(dir);
                Shutdown();
                return;
            }

            // 截图钉桌面自检：走完钉图创建/悬停/抓屏包含/编辑写回/关闭丢弃全流程，跑完直接退出
            for (int i = 0; i < argv.Length; i++)
            {
                if (!argv[i].Equals("--shot-pin-selftest", StringComparison.OrdinalIgnoreCase)) continue;
                string dir = i + 1 < argv.Length && !argv[i + 1].StartsWith("-") ? argv[i + 1] : null!;
                ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
                Theme.Initialize();
                AppBackground.Initialize();
                Environment.ExitCode = await ShotPinSelfTest.RunAsync(dir);
                Shutdown();
                return;
            }

            // 编辑器界面像素验收：离屏渲染带示例标注的编辑器窗口，存 PNG 后退出
            for (int i = 0; i < argv.Length; i++)
            {
                if (!argv[i].Equals("--shot-ui-preview", StringComparison.OrdinalIgnoreCase)) continue;
                string dir = i + 1 < argv.Length && !argv[i + 1].StartsWith("-") ? argv[i + 1] : null!;
                // 验收里会先关掉编辑器再弹遮罩，默认 OnLastWindowClose 会中途关进程导致窗口来不及排版
                ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
                Theme.Initialize();
                AppBackground.Initialize();
                ShotSelfTest.UiPreview(dir);
                Shutdown();
                return;
            }

            // UI 黑盒自检：在真实窗口上按控件驱动查询构建器并断言预览/按钮/返回值，跑完直接退出
            for (int i = 0; i < argv.Length; i++)
            {
                if (!argv[i].Equals("--ui-selftest", StringComparison.OrdinalIgnoreCase)) continue;
                string dir = i + 1 < argv.Length && !argv[i + 1].StartsWith("-") ? argv[i + 1] : null!;
                ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
                Theme.Initialize();
                AppBackground.Initialize();
                Plugins.PluginHost.Instance.LoadAll(); // 自检要用的类型在插件程序集里，先把插件加载起来
                RunPluginUiSelfTest(dir);
                Shutdown();
                return;
            }

            // UI 总验收：逐个打开主要窗口与对话框，断言、巡查并留存截图，跑完直接退出
            for (int i = 0; i < argv.Length; i++)
            {
                if (!argv[i].Equals("--ui-acceptance", StringComparison.OrdinalIgnoreCase)) continue;
                string dir = i + 1 < argv.Length && !argv[i + 1].StartsWith("-") ? argv[i + 1] : null!;
                ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
                Theme.Initialize();
                AppBackground.Initialize();
                // 自检分支在主流程之前就返回，这里得自己把插件加载起来
                Plugins.Store.PluginStoreService.Instance.MigrateLegacyPlugins();
                Plugins.Store.PluginStoreService.Instance.ApplyPending();
                Plugins.PluginHost.Instance.LoadAll();
                await UiAcceptanceSelfTest.RunAsync(dir);
                Shutdown();
                return;
            }

            // 插件商店端到端自检：会临时改动 .wxd-work 下的插件目录、商店配置与一个临时仓库，
            // 必须在构建输出的临时副本里跑；加 --keep-pending 保留待生效记录供 --apply-pending 二次验证
            for (int i = 0; i < argv.Length; i++)
            {
                if (!argv[i].Equals("--plugin-store-selftest", StringComparison.OrdinalIgnoreCase)) continue;
                string dir = i + 1 < argv.Length && !argv[i + 1].StartsWith("-") ? argv[i + 1] : null!;
                bool applyOnly = argv.Any(a => a.Equals("--apply-pending", StringComparison.OrdinalIgnoreCase));
                bool keepPending = argv.Any(a => a.Equals("--keep-pending", StringComparison.OrdinalIgnoreCase));
                ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
                Theme.Initialize();
                AppBackground.Initialize();
                Environment.ExitCode = await Plugins.Store.PluginStoreSelfTest.RunAsync(dir, applyOnly, keepPending);
                Shutdown();
                return;
            }

            // 零引用（约定模式）插件自检：会临时造几个插件目录并写示例插件的存储目录，
            // 要在构建输出的副本里跑，不要在正式安装目录跑
            for (int i = 0; i < argv.Length; i++)
            {
                if (!argv[i].Equals("--plugin-convention-selftest", StringComparison.OrdinalIgnoreCase)) continue;
                string dir = i + 1 < argv.Length && !argv[i + 1].StartsWith("-") ? argv[i + 1] : null!;
                ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
                Theme.Initialize();
                AppBackground.Initialize();
                Environment.ExitCode = Plugins.PluginConventionSelfTest.Run(dir);
                Shutdown();
                return;
            }

            // 插件显示顺序自检：顺序文件被重定向到自检目录，不碰用户真实的 plugin-order.json
            for (int i = 0; i < argv.Length; i++)
            {
                if (!argv[i].Equals("--plugin-order-selftest", StringComparison.OrdinalIgnoreCase)) continue;
                string dir = i + 1 < argv.Length && !argv[i + 1].StartsWith("-") ? argv[i + 1] : null!;
                ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
                Theme.Initialize();
                AppBackground.Initialize();
                Environment.ExitCode = Plugins.PluginOrderSelfTest.Run(dir);
                Shutdown();
                return;
            }

            // 文本比对插件自检：引擎与窗口纯函数的回归用例在插件程序集里，
            // 宿主不引用插件——先加载插件，再按类型全名反射调用
            for (int i = 0; i < argv.Length; i++)
            {
                if (!argv[i].Equals("--text-compare-selftest", StringComparison.OrdinalIgnoreCase)) continue;
                string dir = i + 1 < argv.Length && !argv[i + 1].StartsWith("-") ? argv[i + 1] : null!;
                ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
                Theme.Initialize();
                AppBackground.Initialize();
                Plugins.PluginHost.Instance.LoadAll(); // 自检要用的类型在插件程序集里，先把插件加载起来
                Environment.ExitCode = RunPluginTextCompareSelfTest(dir);
                Shutdown();
                return;
            }

            // 日志分析插件自检：大文件行索引关闭后是否真正释放（8GB 日志关闭后残留 1.1GB 的回归）
            for (int i = 0; i < argv.Length; i++)
            {
                if (!argv[i].Equals("--log-analysis-selftest", StringComparison.OrdinalIgnoreCase)) continue;
                string dir = i + 1 < argv.Length && !argv[i + 1].StartsWith("-") ? argv[i + 1] : null!;
                ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
                Theme.Initialize();
                AppBackground.Initialize();
                Plugins.PluginHost.Instance.LoadAll(); // 自检要用的类型在插件程序集里，先把插件加载起来
                Environment.ExitCode = RunPluginLogAnalysisSelfTest(dir);
                Shutdown();
                return;
            }

            // 数据库实时验收：连真实 MariaDB / MySQL 走会话层与数据库窗口/对话框，跑完直接退出。
            // 数据库已迁为插件（database），自检类型在插件程序集里：宿主不引用插件，按类型全名反射调用。
            for (int i = 0; i < argv.Length; i++)
            {
                if (!argv[i].Equals("--db-acceptance", StringComparison.OrdinalIgnoreCase)) continue;
                string dir = i + 1 < argv.Length && !argv[i + 1].StartsWith("-") ? argv[i + 1] : null!;
                string host = i + 2 < argv.Length ? argv[i + 2] : "127.0.0.1";
                int port = i + 3 < argv.Length && int.TryParse(argv[i + 3], out int parsedPort) ? parsedPort : 3306;
                string user = i + 4 < argv.Length ? argv[i + 4] : "root";
                string password = i + 5 < argv.Length ? argv[i + 5] : "";
                string database = i + 6 < argv.Length ? argv[i + 6] : "wxd_accept";
                ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
                Theme.Initialize();
                AppBackground.Initialize();
                Plugins.PluginHost.Instance.LoadAll(); // 自检要用的类型在插件程序集里，先把插件加载起来
                await RunPluginDbAcceptanceAsync(dir, host, port, user, password, database);
                Shutdown();
                return;
            }

            // 所有 Window（含之后新建的对话框）在 Loaded 后统一下发深色标题栏，避免漏调 Theme.ApplyCaption
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((s, _) =>
                {
                    if (s is Window w) Theme.ApplyCaption(w);
                }));

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                FatalLog.Log(args.ExceptionObject as Exception, "非 UI 线程未处理异常");
            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                FatalLog.Log(args.Exception, "Task 未处理异常");
                args.SetObserved();
            };

            // settings.json 是整文件读改写，同目录双开会互相覆盖，所以仍然只允许一个实例
            if (!SingleInstanceGuard.TryAcquire())
            {
                // 重启流程里最容易踩到这一支：新实例比旧进程早到一步抢锁失败，唤起信号发给正在退出的旧实例，
                // 然后自己悄悄退出——用户看到的就是「点了重启，窗口关了，程序没起来」。留一行日志便于定位。
                Plugins.PluginLog.Write("启动被单实例锁挡住：已有同目录实例在运行，本次启动放弃");
                if (!SingleInstanceGuard.SignalRunningInstance())
                    MessageBox.Show(
                        "同一目录已经有一个实例在运行，但没能唤起它的窗口。\n\n" +
                        "请从任务栏或右下角托盘手动打开；如需多开，请使用另一个目录的程序副本。",
                        "wxd-gaming", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            base.OnStartup(e);

            Theme.Initialize();
            AppBackground.Initialize();

            // 与 WinForms Form1 一致：启动前加载已保存的窗格页签/目录状态，否则每次重启都回落默认目录
            AppStateStore.Load();

            // 插件在主窗创建前加载完：窗格与顶栏构造时就要拿到全部 UI 贡献。
            // 单个插件加载失败只记诊断（见 PluginHost），不会中断启动。
            // 先把旧 plugins/ 搬进 .wxd-work/plugins，再把上次登记的更新/卸载落到磁盘——
            // 此刻插件程序集还没加载，目录可以自由替换。
            Plugins.Store.PluginStoreService.Instance.MigrateLegacyPlugins();
            Plugins.Store.PluginStoreService.Instance.ApplyPending();
            Plugins.PluginHost.Instance.LoadAll();

            // 先显示启动加载动画窗（独立顶层半透明窗），再创建主窗与异步初始化窗格，避免首屏白屏卡顿
            StartupLoadingWindow? loading = null;
            try
            {
                loading = new StartupLoadingWindow();
                loading.Show();
            }
            catch { loading = null; }
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            var window = new MainWindow();
            MainWindow = window;
            // 主窗先不显示：在隐藏状态初始化完全部窗格再一次性显示，避免启动期间看到窗格逐个加载闪烁
            await Dispatcher.Yield(DispatcherPriority.Background);
            try
            {
                await window.InitializePanesAsync((percent, detail) => loading?.UpdateProgress(percent, detail));
                loading?.UpdateProgress(100, "初始化完成！");
                await Task.Delay(180);
            }
            catch { }
            window.Show();
            window.Activate();
            if (loading != null)
            {
                try { await loading.FadeOutAsync(); }
                catch { try { loading.Close(); } catch { } }
            }
            window.Activate();

            // 同目录再次双击 exe：第二个实例通过按目录命名的进程间事件通知这里，
            // 把已收起到托盘/最小化的主窗口重新显示并激活（对齐 WinForms Form1.OnShown）。
            SingleInstanceGuard.StartListener(() =>
            {
                try
                {
                    if (window.Dispatcher.HasShutdownStarted) return;
                    window.Dispatcher.BeginInvoke(new Action(() => window.ActivateFromSecondLaunch()));
                }
                catch { /* 唤起失败不影响已有实例 */ }
            });

            // 界面完全就绪后，延迟 3 秒再触发更新检查（口径同 WinForms Form1）
            var updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            updateTimer.Tick += async (_, _) =>
            {
                updateTimer.Stop();
                try { await UpdateHelper.CheckSilentAsync(); }
                catch { /* 静默 */ }

                // 主程序更新提示窗是模态的：它关掉之后再查插件，两边不会同时弹两个框
                try { await Plugins.Store.PluginStoreService.Instance.CheckSilentAsync(); }
                catch { /* 静默 */ }
            };
            updateTimer.Start();
        }

        /// <summary>
        /// 从低完整性的宿主（如被标记为 Low 的目录里的进程）启动时，本进程会被降到低完整性，
        /// 而 %TEMP% 是中完整性、没有 Low 写权限，普通写入全部抛 UnauthorizedAccessException。
        /// WPF 的列头调整光标必须先把 .cur 写进临时文件再加载（Cursor.LoadFromStream →
        /// FileHelper.CreateAndOpenTemporaryFile），于是首列 GridViewColumnHeader 在首次 Measure 里
        /// 直接抛异常，表现为启动时弹一次异常框、列头拖拽不可用。
        /// 这里在窗口创建前把进程级 TMP/TEMP 顶到一个探测过真能写的同级目录，探测不到就保持系统默认。
        /// 只影响本进程，不改系统环境变量，也不动任何文件权限。
        /// </summary>
        private static void EnsureWritableTemp()
        {
            var systemTemp = Path.GetTempPath();
            if (IsWritableDir(systemTemp)) return; // 正常情况一律不动

            var baseDir = AppContext.BaseDirectory;
            foreach (var dir in new[]
            {
                Path.Combine(baseDir, ".wxd-work", "tmp"),
                Path.Combine(baseDir, "wxd-tmp")
            })
            {
                if (!IsWritableDir(dir)) continue;
                Environment.SetEnvironmentVariable("TMP", dir);
                Environment.SetEnvironmentVariable("TEMP", dir);
                return;
            }
        }

        private static bool IsWritableDir(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                var probe = Path.Combine(dir, "wxd-probe-" + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllBytes(probe, Array.Empty<byte>());
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>UI 线程异常：记录并提示后继续运行，不直接杀进程（和 WinForms 版语义一致）。</summary>
        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            FatalLog.Log(e.Exception, "UI 线程异常");
            if (Interlocked.Exchange(ref _handlingFatal, 1) == 0)
            {
                try
                {
                    Alert.ShowException(null, e.Exception, "UI 线程异常");
                }
                catch (Exception alertEx)
                {
                    FatalLog.Log(alertEx, "显示 UI 异常对话框失败");
                }
                finally
                {
                    Interlocked.Exchange(ref _handlingFatal, 0);
                }
            }
            e.Handled = true;
        }
    }

    /// <summary>未处理异常落盘：先 .wxd-work/logs，目录不可写时退回临时目录。</summary>
    internal static class FatalLog
    {
        public static void Log(Exception? ex, string source)
        {
            try
            {
                var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
                var content = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {source} (wpf v1.0.0){Environment.NewLine}" +
                              $"{ex}{Environment.NewLine}{Environment.NewLine}";
                foreach (var dir in new[]
                {
                    Path.Combine(AppContext.BaseDirectory, ".wxd-work", "logs"),
                    Path.Combine(Path.GetTempPath(), "wxd.files.wpf-logs")
                })
                {
                    try
                    {
                        Directory.CreateDirectory(dir);
                        File.AppendAllText(Path.Combine(dir, $"crash_{stamp}.log"), content);
                        return;
                    }
                    catch { }
                }
            }
            catch { }
        }
    }
}
