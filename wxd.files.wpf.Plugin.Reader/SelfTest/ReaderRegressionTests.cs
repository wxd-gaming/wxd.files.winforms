using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows.Media;

namespace wxd.files.wpf.Plugin.Reader.SelfTest;

/// <summary>
/// 阅读器插件自带的回归用例（原先散在宿主测试工程 TableTests 里）：
///   1. CSV 读写往返：多行单元格写盘/回读不丢换行、行数不变；
///   2. 保存失败提示分类：占用 / 权限 / 路径 / 磁盘满四类要分清，且带文件名与原始异常；
///   3. VCS 画刷复用：同色、同状态必须返回同一个画刷实例，否则每次状态回调都会让整列重绘。
///
/// 这三块都依赖已迁进插件的类型（FileDataCache / ReaderWindow），所以跟着插件走；
/// 宿主测试工程经程序集别名调用 <see cref="Run"/>，插件没参与编译时不会拖累宿主。
/// </summary>
internal static class ReaderRegressionTests
{
    public static void Run(List<string> failures)
    {
        RunCsvRoundtrip(failures);
        RunWriteFailureMessages(failures);
        RunBrushReuse(failures);
    }

    private static void RunCsvRoundtrip(List<string> failures)
    {
        // D 盘可能是没插媒体的设备，取到就绪盘就用它，否则退回测试程序目录
        string tempRoot = System.IO.DriveInfo.GetDrives().FirstOrDefault(d =>
            d.Name.Equals(@"D:\", StringComparison.OrdinalIgnoreCase) && d.IsReady)?.Name
            ?? Path.Combine(AppContext.BaseDirectory, "table-tests-temp");
        Directory.CreateDirectory(tempRoot);
        var directory = Path.Combine(tempRoot, "wxd-wpf-reader-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var csvPath = Path.Combine(directory, "roundtrip.csv");
        try
        {
            File.WriteAllText(csvPath, "id,text\r\n1,abc\r\n2,\"a\r\nb\"\r\n", new System.Text.UTF8Encoding(false));
            var loaded = FileDataCache.LoadFileDirect(csvPath);

            loaded.Item1.Rows[1][1] = Normalize((string)loaded.Item1.Rows[1][1]);
            loaded.Item1.Rows[2][1] = Normalize((string)loaded.Item1.Rows[2][1]);
            if (!FileDataCache.SaveFileDirect(csvPath, loaded.Item1))
                failures.Add("FileDataCache.SaveFileDirect returned false");

            var savedRaw = File.ReadAllText(csvPath);
            const string expectedRaw = "id,text\r\n1,abc\r\n2,\"a\nb\"\r\n";
            if (savedRaw != expectedRaw)
                failures.Add($"CSV raw {Escape(savedRaw)}, expected {Escape(expectedRaw)}");

            var reloaded = FileDataCache.LoadFileDirect(csvPath);
            if (reloaded.Item1.Rows.Count != 3)
                failures.Add($"CSV reload produced {reloaded.Item1.Rows.Count} rows, expected 3");
            if ((string)reloaded.Item1.Rows[1][1] != "abc")
                failures.Add($"CSV reload single-line value became {Escape((string)reloaded.Item1.Rows[1][1])}");
            if ((string)reloaded.Item1.Rows[2][1] != "a\nb")
                failures.Add($"CSV reload multiline value became {Escape((string)reloaded.Item1.Rows[2][1])}");
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch { }
        }
    }

    private static void RunWriteFailureMessages(List<string> failures)
    {
        // 分类要准、要带文件名和原始异常，且不能把权限/路径问题说成"被 Excel 占用"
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
    }

    private static void RunBrushReuse(List<string> failures)
    {
        // 画刷必须按颜色复用，否则每次状态回调都会让整列重绘
        var brushOf = typeof(ReaderWindow).GetMethod("BrushOf", BindingFlags.Static | BindingFlags.NonPublic);
        if (brushOf == null) failures.Add("ReaderWindow.BrushOf 找不到，画刷复用没接上");
        else
        {
            var c = Color.FromRgb(12, 34, 56);
            var a = (Brush?)brushOf.Invoke(null, new object[] { c });
            var b = (Brush?)brushOf.Invoke(null, new object[] { c });
            if (!ReferenceEquals(a, b)) failures.Add("ReaderWindow.BrushOf 同色返回了新画刷，VCS 刷新会误报内容变化");
        }

        var vcsBrush = typeof(ReaderWindow).GetMethod("VcsTextBrush", BindingFlags.Static | BindingFlags.NonPublic);
        if (vcsBrush == null) failures.Add("ReaderWindow.VcsTextBrush 找不到");
        else
        {
            var first = (Brush?)vcsBrush.Invoke(null, new object[] { FileVcsStatus.Modified });
            var again = (Brush?)vcsBrush.Invoke(null, new object[] { FileVcsStatus.Modified });
            if (!ReferenceEquals(first, again)) failures.Add("同一 VCS 状态每次新建画刷，树节点会被判定为已变更并重绘");
        }
    }

    private static string Normalize(string value) => value.Replace("\r\n", "\n").Replace("\r", "\n");

    private static string Escape(string? value)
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
