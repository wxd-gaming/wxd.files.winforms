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

        // D 盘可能是没插媒体的设备，取到就绪盘就用它，否则退回测试程序目录，别让整条套件崩在建目录上
        string tempRoot = DriveInfo.GetDrives().FirstOrDefault(d =>
            d.Name.Equals(@"D:\", StringComparison.OrdinalIgnoreCase) && d.IsReady)?.Name
            ?? Path.Combine(AppContext.BaseDirectory, "table-tests-temp");
        Directory.CreateDirectory(tempRoot);
        var directory = Path.Combine(tempRoot, "wxd-wpf-table-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var csvPath = Path.Combine(directory, "roundtrip.csv");
        try
        {
            File.WriteAllText(csvPath, "id,text\r\n1,abc\r\n2,\"a\r\nb\"\r\n", new System.Text.UTF8Encoding(false));
            var loaded = FileDataCache.LoadFileDirect(csvPath);
            var dialogValue = ReadDialogValue((string)loaded.Item1.Rows[1][1]);

            loaded.Item1.Rows[1][1] = dialogValue;
            loaded.Item1.Rows[2][1] = ReadDialogValue((string)loaded.Item1.Rows[2][1]);
            if (!FileDataCache.SaveFileDirect(csvPath, loaded.Item1))
            {
                failures.Add("FileDataCache.SaveFileDirect returned false");
            }

            var savedRaw = File.ReadAllText(csvPath);
            const string expectedRaw = "id,text\r\n1,abc\r\n2,\"a\nb\"\r\n";
            if (savedRaw != expectedRaw)
            {
                failures.Add($"CSV raw {Escape(savedRaw)}, expected {Escape(expectedRaw)}");
            }

            var reloaded = FileDataCache.LoadFileDirect(csvPath);
            if (reloaded.Item1.Rows.Count != 3)
            {
                failures.Add($"CSV reload produced {reloaded.Item1.Rows.Count} rows, expected 3");
            }
            if ((string)reloaded.Item1.Rows[1][1] != "abc")
            {
                failures.Add($"CSV reload single-line value became {Escape((string)reloaded.Item1.Rows[1][1])}");
            }
            if ((string)reloaded.Item1.Rows[2][1] != "a\nb")
            {
                failures.Add($"CSV reload multiline value became {Escape((string)reloaded.Item1.Rows[2][1])}");
            }
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch { }
        }

        // 保存失败提示：分类要准、要带文件名和原始异常，且不能把权限/路径问题说成"被 Excel 占用"
        string occupied = FileDataCache.DescribeWriteFailure(
            new IOException("The process cannot access the file because it is being used by another process.", unchecked((int)0x80070020)),
            @"D:\cfg\cfg_buff.csv");
        if (!occupied.Contains("无法保存 cfg_buff.csv") || !occupied.Contains("占用") || !occupied.Contains("used by another process"))
            failures.Add("占用类失败提示缺少文件名/占用原因/原始详情：" + occupied);
        if (!occupied.Contains(@"D:\cfg\cfg_buff.csv")) failures.Add("占用类失败提示缺少完整路径：" + occupied);

        string denied = FileDataCache.DescribeWriteFailure(new UnauthorizedAccessException("Access to the path is denied."), @"D:\cfg\cfg_buff.csv");
        if (denied.Contains("占用")) failures.Add("权限异常被误报为文件占用：" + denied);
        if (!denied.Contains("权限")) failures.Add("权限类失败提示未说明权限：" + denied);

        string missing = FileDataCache.DescribeWriteFailure(new DirectoryNotFoundException("Could not find a part of the path."), @"D:\gone\cfg_buff.csv");
        if (missing.Contains("占用")) failures.Add("路径异常被误报为文件占用：" + missing);
        if (!missing.Contains("路径")) failures.Add("路径类失败提示未说明路径：" + missing);

        string full = FileDataCache.DescribeWriteFailure(
            new IOException("There is not enough space on the disk.", unchecked((int)0x80070070)), @"D:\cfg\cfg_buff.csv", "备份文件已保留在：x.bak");
        if (full.Contains("占用")) failures.Add("磁盘满被误报为文件占用：" + full);
        if (!full.Contains("空间不足") || !full.Contains("备份文件已保留在")) failures.Add("磁盘满提示或补充行缺失：" + full);

        VcsRefreshTests.Run(failures);
        TempFallbackTests.Run(failures);
        HttpParamTests.Run(failures);
        HttpBodySwitchTests.Run(failures);
        DbSqlTests.Run(failures);
        DbAdminTests.Run(failures);
        DbTableDdlTests.Run(failures);
        DbGridVirtualTests.Run(failures);
        DbConnectionDialogTests.Run(failures);
        DbGroupTests.Run(failures);
        TablePaneScrollTests.Run(failures);
        if (DbProviderLiveTests.Requested)
        {
            // WXD_LIVE_DB=1 时额外跑 SQLite 真实联调（线程池线程执行，避免与 UI 同步上下文互锁）
            Task.Run(() => DbProviderLiveTests.Run(failures)).GetAwaiter().GetResult();
        }

        if (failures.Count == 0)
        {
            Console.WriteLine("PASS: WPF cell editor newline, CSV roundtrip, VCS 就地刷新, 临时目录兜底, HTTP 参数换算, HTTP 形态切换, 数据库 SQL 逻辑（格式化/脱敏/拆批/导入/导出）, 数据库管理逻辑（进程/KILL、用户权限、运维对象、脚本拆批、备份恢复、查询构建器）, 结果网格窗口化渲染, 表格阅读器列窗口");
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
