extern alias httpplugin;
extern alias readerplugin;

using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf.TableTests;

internal static class Program
{
    [STAThread]
    static int Main()
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

        // 不跑 app.Run 时当前线程没有同步上下文，async 续体会掉到线程池上触碰 UI 而静默失败
        if (SynchronizationContext.Current is not DispatcherSynchronizationContext)
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

        var resources = app.Resources;
        resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/wxd.files.winforms;component/Theme/Styles.xaml")
        });

        var theme = typeof(App).Assembly.GetType("wxd.files.winforms.Theme")
            ?? throw new InvalidOperationException("Theme type not found.");
        var initialize = theme.GetMethod("Initialize", BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("Theme.Initialize not found.");
        initialize.Invoke(null, null);

        var failures = new List<string>();
        string[] inputs =
        {
            "",
            "abc",
            "a\nb",
            "a\n",
            "a\n\n",
            "a\r\nb\r\n"
        };

        foreach (var input in inputs)
        {
            var expected = Normalize(input);
            var output = ReadDialogValue(input);
            if (output != expected)
            {
                failures.Add($"dialog {Escape(input)} => {Escape(output)}, expected {Escape(expected)}");
            }

            var current = output;
            for (int round = 0; round < 3; round++)
            {
                current = ReadDialogValue(current);
                if (current != output)
                {
                    failures.Add($"dialog repeated save changed {Escape(output)} to {Escape(current)} on round {round + 1}");
                    break;
                }
            }
        }

        VcsRefreshTests.Run(failures);
        TempFallbackTests.Run(failures);
        // HTTP 工具已拆成独立插件：面板经插件自己的转发层取宿主能力，先绑上真实宿主服务再跑
        httpplugin::wxd.files.wpf.Host.Bind(wxd.files.wpf.Plugins.HostServices.For("tool-http"));
        HttpParamTests.Run(failures);
        HttpBodySwitchTests.Run(failures);
        DbSqlTests.Run(failures);
        DbAdminTests.Run(failures);
        DbTableDdlTests.Run(failures);
        DbGridVirtualTests.Run(failures);
        DbConnectionDialogTests.Run(failures);
        DbGroupTests.Run(failures);
        // 阅读器已拆成独立插件：先绑上真实宿主服务（插件的主题/提示/存储都经契约转发），再跑插件自带的回归
        readerplugin::wxd.files.wpf.Host.Bind(wxd.files.wpf.Plugins.HostServices.For("reader"));
        readerplugin::wxd.files.wpf.Plugin.Reader.SelfTest.ReaderRegressionTests.Run(failures);
        readerplugin::wxd.files.wpf.Plugin.Reader.SelfTest.TablePaneScrollTests.Run(failures);
        if (DbProviderLiveTests.Requested)
        {
            // WXD_LIVE_DB=1 时额外跑 SQLite 真实联调（线程池线程执行，避免与 UI 同步上下文互锁）
            Task.Run(() => DbProviderLiveTests.Run(failures)).GetAwaiter().GetResult();
        }

        if (failures.Count == 0)
        {
            Console.WriteLine("PASS: WPF cell editor newline, VCS 就地刷新, 临时目录兜底, HTTP 参数换算, HTTP 形态切换, 数据库 SQL 逻辑（格式化/脱敏/拆批/导入/导出）, 数据库管理逻辑（进程/KILL、用户权限、运维对象、脚本拆批、备份恢复、查询构建器）, 结果网格窗口化渲染, 阅读器列窗口（插件自带）");
            return 0;
        }

        Console.WriteLine($"FAILURES ({failures.Count}):");
        foreach (var failure in failures) Console.WriteLine("  " + failure);
        return 1;
    }

    static string ReadDialogValue(string? initialValue)
    {
        var dialog = new CellEditDialog(initialValue ?? "", 0, 0, "roundtrip.csv", "text");
        return dialog.CellValue;
    }

    static string Normalize(string value) => value.Replace("\r\n", "\n").Replace("\r", "\n");

    static string Escape(string? value)
    {
        var builder = new System.Text.StringBuilder("\"");
        foreach (var c in value ?? "")
        {
            if (c == '\r') builder.Append("\\r");
            else if (c == '\n') builder.Append("\\n");
            else builder.Append(c);
        }
        return builder.Append('"').ToString();
    }
}
