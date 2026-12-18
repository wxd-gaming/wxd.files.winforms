using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using wxd.files.winforms;
using wxd.files.wpf;

namespace wxd.files.wpf.TableTests;

/// <summary>
/// VCS 状态回调不得重建列表/重发画刷：重建会让文件列表整列闪一下并丢选中与滚动位置，
/// 每次回调新建 SolidColorBrush 会让所有绑定看到"值变了"，同样触发整列重绘。
/// </summary>
internal static class VcsRefreshTests
{
    public static void Run(List<string> failures)
    {
        var dir = Path.Combine(Path.GetTempPath(), "wxd-vcs-refresh-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            for (int i = 0; i < 60; i++) File.WriteAllText(Path.Combine(dir, "cfg_" + i + ".csv"), "a,b\r\n1,2\r\n");

            var status = new VcsDirectoryStatus { DirectoryPath = dir, VcsType = VcsType.Git, LastRefreshTime = DateTime.UtcNow };
            for (int i = 0; i < 60; i++) status.FileStatuses["cfg_" + i + ".csv"] = i % 3 == 0 ? FileVcsStatus.Modified : FileVcsStatus.Normal;
            SeedCache(dir, status);

            var pane = new FilePane();
            var host = new Window { Content = pane, Width = 760, Height = 620, ShowInTaskbar = false, Left = -4000, Top = 0 };
            host.Show();
            Pump();
            try
            {
                if (Field(pane, "_items") is not IList items) { failures.Add("FilePane._items 取不到，无法验证就地刷新"); return; }

                if (!Navigate(pane, dir, failures)) return;
                // 目录扫描是 async 的，续体排在 Dispatcher 上：边泵消息边等条目出现
                if (!WaitFor(() => items.Count > 0)) { failures.Add("FilePane 导航后列表为空，VCS 就地刷新用例没跑到"); return; }

                int resets = 0, mutations = 0;
                ((INotifyCollectionChanged)items).CollectionChanged += (_, e) =>
                {
                    if (e.Action == NotifyCollectionChangedAction.Reset) resets++;
                    else if (e.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Remove) mutations++;
                };

                var fire = typeof(FilePane).GetMethod("OnVcsRefreshed", BindingFlags.Instance | BindingFlags.NonPublic);
                if (fire == null) { failures.Add("FilePane.OnVcsRefreshed 找不到，VCS 回调没接上"); return; }
                for (int round = 0; round < 5; round++) fire.Invoke(pane, new object?[] { null, status });
                Pump();

                if (resets != 0) failures.Add($"VCS 刷新把文件列表整体重建了 {resets} 次（应就地改条目）");
                if (mutations != 0) failures.Add($"VCS 刷新增删了列表条目 {mutations} 次");

                // 条目必须自带变更通知，否则就地改完属性界面也看不到（以前只能靠整表重建"顺便"刷新）
                if (items[0] is not INotifyPropertyChanged)
                    failures.Add("FilePane 条目没有 INotifyPropertyChanged，就地改属性不会反映到界面");

                var prefix = VcsStatusCache.GetStatusPrefix(FileVcsStatus.Modified);
                int marked = 0;
                foreach (var obj in items)
                {
                    var name = (string?)Prop(obj, "Name") ?? "";
                    if (!string.IsNullOrEmpty(prefix) && name.StartsWith(prefix)) marked++;
                }
                if (marked == 0) failures.Add("VCS 前缀没写进已显示条目，就地刷新等于没生效");
            }
            finally
            {
                host.Close();
            }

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
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>Navigate 有两个私有重载（1 参 / 2 参），按参数个数精确取 1 参那个。</summary>
    static bool Navigate(FilePane pane, string dir, List<string> failures)
    {
        var method = typeof(FilePane)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(m => m.Name == "Navigate" && m.GetParameters() is var ps && ps.Length == 1 && ps[0].ParameterType == typeof(string));
        if (method == null)
        {
            failures.Add("FilePane.Navigate(string) 找不到，无法驱动用例导航");
            return false;
        }
        method.Invoke(pane, new object?[] { dir });
        return true;
    }

    static void SeedCache(string dir, VcsDirectoryStatus status)
    {
        var field = typeof(VcsStatusCache).GetField("_cache", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("VcsStatusCache._cache 不可写，用例无法注入状态");
        var dict = field.GetValue(null) as IDictionary
            ?? throw new InvalidOperationException("VcsStatusCache._cache 不是字典");
        dict[dir.ToLowerInvariant()] = status;
    }

    static bool WaitFor(Func<bool> condition, int timeoutMs = 8000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            Pump();
            if (condition()) return true;
            Thread.Sleep(30);
        }
        return condition();
    }

    static void Pump()
    {
        Application.Current?.Dispatcher.Invoke(DispatcherPriority.Loaded, new Action(() => { }));
        Application.Current?.Dispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
    }

    static object? Field(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(target);

    static object? Prop(object target, string name) =>
        target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(target);
}
