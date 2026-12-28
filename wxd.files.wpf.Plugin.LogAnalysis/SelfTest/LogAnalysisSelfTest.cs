using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace wxd.files.wpf.Plugin.LogAnalysis.SelfTest;

/// <summary>
/// 日志分析插件自检：验证大文件行索引在关闭窗口后真正释放。
///
/// 背景：8GB 日志的行偏移数组（long[]）约 1.1GB，是 LOH 大对象。关闭窗口时只把字段置 null
/// 只是让它变成垃圾；不触发 Gen2 回收/不归还工作集的话，任务管理器里进程仍占着 1GB 左右。
/// 另外索引构建在后台跑，关窗后如果还有块结果写回控件，也会拖住内存。
///
/// 宿主经类型全名反射调用 <see cref="Run"/>（宿主不引用插件）。
/// </summary>
internal static class LogAnalysisSelfTest
{
    /// <summary>测试日志大小：200MB 约 290 万行，行索引（long[]）约 23MB，足以触发大索引释放阈值。</summary>
    private const long TestFileBytes = 200L * 1024 * 1024;
    /// <summary>关闭后允许残留的堆内存（其它对象/缓存噪声）。</summary>
    private const long AllowedResidualBytes = 8L * 1024 * 1024;

    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    public static int Run(string? outDir)
    {
        var lines = new List<string>();
        int failures = 0;

        void Check(bool ok, string message)
        {
            lines.Add((ok ? "[通过] " : "[失败] ") + message);
            if (!ok) failures++;
        }

        void Note(string message) => lines.Add("  " + message);

        string workDir = Path.Combine(Path.GetTempPath(), "wxd-log-analysis-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(workDir);
            string file = Path.Combine(workDir, "big.log");
            BuildBigFile(file);
            long size = new FileInfo(file).Length;
            Check(size >= TestFileBytes, $"生成测试日志（{FormatSize(size)}）");

            CheckIndexRelease(file, Check, Note);
            CheckEarlyClose(file, Check, Note);
        }
        catch (Exception ex)
        {
            Check(false, "自检过程中抛出异常：" + ex);
        }
        finally
        {
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, true); }
            catch { }
        }

        int checkedCount = lines.Count(l => l.StartsWith("[通过]") || l.StartsWith("[失败]"));
        lines.Add($"日志分析自检完成：检查 {checkedCount} 项，失败 {failures} 项");
        string report = string.Join(Environment.NewLine, lines);
        Console.WriteLine(report);

        if (!string.IsNullOrEmpty(outDir))
        {
            try
            {
                Directory.CreateDirectory(outDir);
                File.WriteAllText(Path.Combine(outDir, "log-analysis-selftest.txt"), report, Encoding.UTF8);
            }
            catch { }
        }

        return failures == 0 ? 0 : 1;
    }

    // ==================== 场景 1：索引建完再关窗，内存应归还 ====================

    private static void CheckIndexRelease(string file, Action<bool, string> check, Action<string> note)
    {
        long baseline = GC.GetTotalMemory(true);

        long indexBytes;
        long loadedDelta;
        WeakReference weak;
        bool cleanupCleared;
        bool ready;

        // 单独一层作用域：让窗口/控件局部变量在测内存之前就出作用域，避免被 JIT 根住
        OpenViewerAndClose(file, out ready, out indexBytes, out loadedDelta, out cleanupCleared, out weak, check, note);

        check(ready, "行索引构建完成");
        check(cleanupCleared, "关闭窗口后行偏移数组已置空");
        check(loadedDelta >= indexBytes / 2, $"索引驻留内存（堆增长 {FormatSize(loadedDelta)}，索引 {FormatSize(indexBytes)}）");

        // 不主动 GC：等插件自己的释放逻辑把内存还回来
        bool released = WaitUntil(() => GC.GetTotalMemory(false) <= baseline + AllowedResidualBytes, 15000);
        long after = GC.GetTotalMemory(false);
        if (!released)
        {
            long beforeGc = GC.GetTotalMemory(false);
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            long afterGc = GC.GetTotalMemory(false);
            note($"[诊断] 轮询超时：{FormatSize(beforeGc)} → 测试侧强制 GC 后 {FormatSize(afterGc)}（基线 {FormatSize(baseline)}）");
        }
        check(released, $"关闭窗口后堆内存回落（基线 {FormatSize(baseline)}，索引驻留 {FormatSize(loadedDelta)}，残留 {FormatSize(Math.Max(0, after - baseline))}）");

        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        check(!weak.IsAlive, "关闭后的窗口/控件可被回收（没有静态事件把它吊住）");
    }

    private static void OpenViewerAndClose(string file, out bool ready, out long indexBytes, out long loadedDelta,
        out bool cleanupCleared, out WeakReference weak, Action<bool, string> check, Action<string> note)
    {
        long baseline = GC.GetTotalMemory(true);
        var viewer = new LargeFileViewer(Path.GetDirectoryName(file))
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowState = WindowState.Normal,
            Width = 960,
            Height = 640,
        };
        viewer.Show();
        Pump(120);

        var openFile = typeof(LargeFileViewer).GetMethod("OpenFile", PrivateInstance)
            ?? throw new InvalidOperationException("找不到 LargeFileViewer.OpenFile");
        openFile.Invoke(viewer, new object[] { file });
        Pump(80);

        var tabsField = typeof(LargeFileViewer).GetField("_tabs", PrivateInstance);
        var tabs = tabsField?.GetValue(viewer) as TabControl;
        var reader = (tabs?.SelectedItem as TabItem)?.Content as LargeFileReaderControl;
        check(reader != null, "文件已在页签中打开");
        if (reader == null)
        {
            ready = false; indexBytes = 0; loadedDelta = 0; cleanupCleared = false;
            weak = new WeakReference(viewer);
            viewer.Close();
            return;
        }

        var offsetsField = typeof(LargeFileReaderControl).GetField("_lineOffsets", PrivateInstance);
        var readyField = typeof(LargeFileReaderControl).GetField("_indexReady", PrivateInstance);

        var sw = Stopwatch.StartNew();
        ready = false;
        while (sw.ElapsedMilliseconds < 120000)
        {
            if (readyField?.GetValue(reader) is true) { ready = true; break; }
            Pump(60);
        }
        var offsets = offsetsField?.GetValue(reader) as long[];
        indexBytes = offsets == null ? 0 : (long)offsets.Length * sizeof(long);
        check(offsets != null && offsets.Length > 100_000, $"索引已建立（{offsets?.Length:N0} 行，long[] 约 {FormatSize(indexBytes)}）");

        long loaded = GC.GetTotalMemory(true);
        loadedDelta = loaded - baseline;

        // 测试自己不能再捏着这个数组：否则关闭时的后台回收跑起来数组还被测试根着，测出来就是「没释放」
        offsets = null;

        weak = new WeakReference(reader);
        viewer.Close();
        Pump(120);

        offsets = offsetsField?.GetValue(reader) as long[];
        cleanupCleared = offsets == null;
    }

    // ==================== 场景 2：索引构建中途关窗，取消后不能再写回 ====================

    private static void CheckEarlyClose(string file, Action<bool, string> check, Action<string> note)
    {
        var viewer = new LargeFileViewer(Path.GetDirectoryName(file))
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowState = WindowState.Normal,
            Width = 960,
            Height = 640,
        };
        viewer.Show();
        Pump(100);
        var openFile = typeof(LargeFileViewer).GetMethod("OpenFile", PrivateInstance);
        openFile?.Invoke(viewer, new object[] { file });
        Pump(30);

        var tabs = typeof(LargeFileViewer).GetField("_tabs", PrivateInstance)?.GetValue(viewer) as TabControl;
        var reader = (tabs?.SelectedItem as TabItem)?.Content as LargeFileReaderControl;
        check(reader != null, "中途关窗：文件已在页签中打开");
        if (reader == null)
        {
            viewer.Close();
            return;
        }

        // 刚点开就关：索引任务还在后台跑
        viewer.Close();
        Pump(1500);

        var offsetsField = typeof(LargeFileReaderControl).GetField("_lineOffsets", PrivateInstance);
        var readyField = typeof(LargeFileReaderControl).GetField("_indexReady", PrivateInstance);
        var blockField = typeof(LargeFileReaderControl).GetField("_blockResults", PrivateInstance);
        bool offsetsNull = offsetsField?.GetValue(reader) == null;
        bool readyFalse = readyField?.GetValue(reader) is not true;
        bool blocksEmpty = blockField?.GetValue(reader) is System.Collections.ICollection c && c.Count == 0;
        check(offsetsNull && readyFalse && blocksEmpty,
            $"构建中途关窗后没有索引结果写回控件（偏移置空 {offsetsNull} / 未就绪 {readyFalse} / 块结果清空 {blocksEmpty}）");
    }

    // ==================== 工具 ====================

    private static void BuildBigFile(string path)
    {
        byte[] line = Encoding.ASCII.GetBytes("2026-12-28 12:00:00 INFO  id=0000000000000000 payload=abcdefghijklmnop\n");
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
        var buf = new byte[1 << 20];
        int pos = 0;
        long written = 0;
        while (written < TestFileBytes)
        {
            if (pos + line.Length > buf.Length)
            {
                fs.Write(buf, 0, pos);
                written += pos;
                pos = 0;
            }
            Buffer.BlockCopy(line, 0, buf, pos, line.Length);
            pos += line.Length;
        }
        if (pos > 0) fs.Write(buf, 0, pos);
    }

    private static bool WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            Pump(100);
        }
        return condition();
    }

    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + "B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("F1") + "KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / (1024.0 * 1024)).ToString("F1") + "MB";
        return (bytes / (1024.0 * 1024 * 1024)).ToString("F2") + "GB";
    }
}
