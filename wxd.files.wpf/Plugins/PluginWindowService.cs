using System;
using System.Collections.Generic;
using System.Windows;

namespace wxd.files.wpf.Plugins;

/// <summary>
/// 契约 IWindowService 的宿主实现。封装宿主已经踩过坑的三条规则：
/// 单例窗口复用、主窗隐藏时不设 Owner、主窗真正退出时收掉残留顶层窗口。
/// </summary>
internal sealed class PluginWindowService : IWindowService
{
    public static readonly PluginWindowService Instance = new();

    private readonly Dictionary<string, WeakReference<Window>> _singletons = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<WeakReference<Window>> _tracked = new();

    private PluginWindowService() { }

    public Window? MainWindow => Application.Current?.MainWindow;

    /// <summary>
    /// 主窗可见才返回主窗。主窗收起到托盘时必须返回 null——
    /// 从托盘菜单打开的插件窗口若把隐藏的主窗设成 Owner，会跟着一起被隐藏。
    /// </summary>
    public Window? GetOwner()
    {
        var main = MainWindow;
        return main != null && main.IsVisible ? main : null;
    }

    public void ShowSingleton(string key, Func<Window> factory)
    {
        if (_singletons.TryGetValue(key, out var reference) && reference.TryGetTarget(out var existing) && IsAlive(existing))
        {
            if (existing.WindowState == WindowState.Minimized)
                existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }

        var window = factory();
        _singletons[key] = new WeakReference<Window>(window);
        Show(window);
    }

    public void Show(Window window)
    {
        ApplyOwner(window);
        TrackForExit(window);
        window.Show();
    }

    public void ShowDialog(Window dialog)
    {
        ApplyOwner(dialog);
        dialog.ShowDialog();
    }

    public void TrackForExit(Window window)
    {
        if (window == null) return;
        // 已经登记过就不重复登记，避免同一窗口被关两次
        foreach (var reference in _tracked)
            if (reference.TryGetTarget(out var existing) && ReferenceEquals(existing, window))
                return;
        _tracked.Add(new WeakReference<Window>(window));
    }

    /// <summary>
    /// 主窗真正退出时调用：关掉所有登记过的插件窗口。
    /// 不关的话残留的顶层窗口会挂住进程（主窗隐藏到托盘时不调用这里）。
    /// </summary>
    internal void CloseTracked()
    {
        foreach (var reference in _tracked.ToArray())
        {
            if (!reference.TryGetTarget(out var window) || !IsAlive(window)) continue;
            try { window.Close(); } catch { }
        }
        _tracked.Clear();
        _singletons.Clear();
    }

    private void ApplyOwner(Window window)
    {
        var owner = GetOwner();
        // 自己当自己的 Owner 会抛异常；已经设过 Owner 的窗口不再覆盖
        if (owner == null || ReferenceEquals(owner, window) || window.Owner != null) return;
        try { window.Owner = owner; } catch { }
    }

    private static bool IsAlive(Window window)
    {
        try
        {
            // 已关闭的窗口 IsLoaded 会变 false；用 IsLoaded 判断比维护 Closed 事件更稳
            return window.IsLoaded;
        }
        catch
        {
            return false;
        }
    }
}
