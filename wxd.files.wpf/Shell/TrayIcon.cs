using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;

namespace wxd.files.wpf
{
    /// <summary>
    /// 系统托盘图标（WPF 版 NotifyIcon 替代）：Shell_NotifyIcon 注册、单击恢复主窗、右键主题菜单。
    /// </summary>
    internal sealed class TrayIcon : IDisposable
    {
        private const uint WM_TRAYICON = 0x0400 + 200;
        private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
        private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 0x10;
        private const uint NIIF_INFO = 1;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONUP = 0x0205;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATAW
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
            public uint uVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
            public uint dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATAW data);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconExW(string file, int index, out IntPtr large, out IntPtr small, uint count);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadIconW(IntPtr instance, IntPtr name);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private readonly Window _window;
        private readonly IntPtr _hwnd;
        private readonly HwndSource? _source;
        private readonly IntPtr _hIcon;
        private readonly bool _ownIcon;
        private readonly Action _showMain;
        private readonly Action _openReader;
        private readonly Action _openLogs;
        private readonly Action _openCompare;
        private readonly Action _openToolbox;
        private readonly Action _openDatabase;
        private readonly Action _openNotes;
        private readonly Action _openShot;
        private readonly Action _exit;
        private bool _disposed;
        private bool _hintShown;

        public TrayIcon(Window window, Action showMain, Action openReader, Action openLogs,
            Action openCompare, Action openToolbox, Action openDatabase, Action openNotes, Action openShot, Action exit)
        {
            _window = window;
            _showMain = showMain;
            _openReader = openReader;
            _openLogs = openLogs;
            _openCompare = openCompare;
            _openToolbox = openToolbox;
            _openDatabase = openDatabase;
            _openNotes = openNotes;
            _openShot = openShot;
            _exit = exit;
            _hwnd = new WindowInteropHelper(window).Handle;
            if (_hwnd == IntPtr.Zero) throw new InvalidOperationException("主窗口句柄尚未创建");
            _source = HwndSource.FromHwnd(_hwnd);
            _source?.AddHook(WndProc);

            _hIcon = IntPtr.Zero;
            try
            {
                string? exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe) && ExtractIconExW(exe, 0, out var large, out _, 1) > 0 && large != IntPtr.Zero)
                {
                    _hIcon = large;
                    _ownIcon = true;
                }
            }
            catch { }
            if (_hIcon == IntPtr.Zero)
            {
                _hIcon = LoadIconW(IntPtr.Zero, new IntPtr(32512));
                _ownIcon = false;
            }

            var data = MakeData(NIF_MESSAGE | NIF_ICON | NIF_TIP);
            data.uCallbackMessage = WM_TRAYICON;
            data.hIcon = _hIcon;
            data.szTip = "多窗格文件管理";
            if (!Shell_NotifyIconW(NIM_ADD, ref data))
            {
                try { _source?.RemoveHook(WndProc); } catch { }
                if (_ownIcon && _hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
                throw new InvalidOperationException("Shell_NotifyIcon 注册托盘图标失败");
            }
        }

        private NOTIFYICONDATAW MakeData(uint flags) => new()
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = flags,
            szTip = "",
            szInfo = "",
            szInfoTitle = ""
        };

        /// <summary>首次收起到托盘时提示一次（对齐 WinForms HideToTray 的气泡提示）。</summary>
        public void ShowHideBalloon()
        {
            if (_disposed || _hintShown) return;
            _hintShown = true;
            var data = MakeData(NIF_INFO);
            data.szInfoTitle = "程序仍在运行";
            data.szInfo = "已收起到托盘：单击图标恢复窗口，右键菜单可退出。";
            data.dwInfoFlags = NIIF_INFO;
            data.uVersion = 0;
            Shell_NotifyIconW(NIM_MODIFY, ref data);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == (int)WM_TRAYICON)
            {
                int ev = (int)(lParam.ToInt64() & 0xFFFF);
                if (ev == WM_LBUTTONUP)
                {
                    handled = true;
                    _window.Dispatcher.BeginInvoke(new Action(() => _showMain()));
                }
                else if (ev == WM_RBUTTONUP)
                {
                    handled = true;
                    _window.Dispatcher.BeginInvoke(new Action(ShowMenu));
                }
            }
            return IntPtr.Zero;
        }

        private void ShowMenu()
        {
            if (_disposed) return;
            var menu = new ContextMenu { Placement = PlacementMode.MousePoint, PlacementTarget = _window };
            var show = new MenuItem { Header = "显示主界面", FontWeight = FontWeights.Bold };
            show.Click += (_, _) => _showMain();
            menu.Items.Add(show);
            menu.Items.Add(new Separator());
            menu.Items.Add(ActionItem("打开阅读器", _openReader));
            menu.Items.Add(ActionItem("日志分析", _openLogs));
            menu.Items.Add(ActionItem("文本比对", _openCompare));
            menu.Items.Add(ActionItem("工具箱", _openToolbox));
            menu.Items.Add(ActionItem("数据库", _openDatabase));
            menu.Items.Add(ActionItem("笔记", _openNotes));
            menu.Items.Add(ActionItem("截屏标注", _openShot));

            // 插件项：托盘是全局槽位，不注入目录与选中项，Owner 恒为 null
            // （主窗可能已收起到托盘，此时设 Owner 会让插件窗口跟着被隐藏）
            var pluginItems = Plugins.PluginHost.Instance.Contributions(Plugins.UiSlot.TrayMenu);
            if (pluginItems.Count > 0)
            {
                menu.Items.Add(new Separator());
                foreach (var contribution in pluginItems)
                {
                    Plugins.PluginLaunchContext Context()
                        => new() { Slot = Plugins.UiSlot.TrayMenu, Owner = null };
                    if (!Plugins.PluginInvoker.CanShow(contribution, Context())) continue;
                    menu.Items.Add(Plugins.PluginInvoker.MakeMenuItem(contribution, Context));
                }
            }

            menu.Items.Add(new Separator());
            menu.Items.Add(ActionItem("退出", () =>
            {
                Dispose();
                _exit();
            }));
            menu.IsOpen = true;
        }

        private static MenuItem ActionItem(string text, Action act)
        {
            var mi = new MenuItem { Header = text };
            mi.Click += (_, _) => act();
            return mi;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            var data = MakeData(0);
            Shell_NotifyIconW(NIM_DELETE, ref data);
            try { _source?.RemoveHook(WndProc); } catch { }
            if (_ownIcon && _hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
        }
    }
}
