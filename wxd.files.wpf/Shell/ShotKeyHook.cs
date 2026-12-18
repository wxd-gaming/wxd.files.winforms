using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace wxd.files.wpf
{
    /// <summary>
    /// 全局按键监听（WH_KEYBOARD_LL）。远程桌面/串流客户端（如网易 GameViewer）把按键注入进会话，
    /// 这种注入键不会触发 RegisterHotKey，但一定会经过底层钩子链，所以热键在这里再挂一份。
    /// 只匹配不拦截，按键原样放行；命中后丢回 Dispatcher 执行，钩子回调里绝不做耗时事。
    /// </summary>
    internal sealed class ShotKeyHook
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr extraInfo;
        }

        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookExW(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string? lpModuleName);

        private readonly uint _mods;
        private readonly uint _vk;
        private readonly Action _fire;
        private readonly Dispatcher _dispatcher;

        // 委托必须被字段持有，否则会被 GC 回收，回调进来就是野指针
        private HookProc? _proc;
        private IntPtr _hook;
        private bool _keyDown;

        private ShotKeyHook(Window owner, uint mods, uint vk, Action fire)
        {
            _mods = mods;
            _vk = vk;
            _fire = fire;
            _dispatcher = owner.Dispatcher;
            _proc = OnKey;
        }

        /// <summary>安装成功返回实例；失败返回 null 并给出原因。</summary>
        public static ShotKeyHook? TryInstall(Window owner, uint mods, uint vk, Action fire, out string? error)
        {
            error = null;
            var hook = new ShotKeyHook(owner, mods, vk, fire);
            try
            {
                hook._hook = SetWindowsHookExW(WH_KEYBOARD_LL, hook._proc!, GetModuleHandleW(null), 0);
            }
            catch (Exception ex) { error = ex.Message; return null; }
            if (hook._hook == IntPtr.Zero)
            {
                error = "底层键盘钩子安装失败";
                hook.Dispose();
                return null;
            }
            return hook;
        }

        private IntPtr OnKey(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try
                {
                    var k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                    if (k.vkCode == _vk)
                    {
                        int msg = (int)wParam.ToInt64();
                        if (msg == WM_KEYUP || msg == WM_SYSKEYUP) _keyDown = false;
                        else if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                        {
                            // 按住不放会连续重发 keydown，只认第一次
                            if (!_keyDown)
                            {
                                _keyDown = true;
                                if (ModsMatch()) _dispatcher.BeginInvoke(_fire, DispatcherPriority.Input);
                            }
                        }
                    }
                }
                catch { FatalLog.Log(null, "截屏按键钩子"); }
            }
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        /// <summary>和 RegisterHotKey 一样按"修饰键精确匹配"，多按或少按都不触发，避免误伤正常输入。</summary>
        private bool ModsMatch()
        {
            bool ctrl = IsDown(0x11);
            bool alt = IsDown(0x12);
            bool shift = IsDown(0x10);
            bool win = IsDown(0x5B) || IsDown(0x5C);
            return ctrl == ((_mods & ShotHotkey.MOD_CONTROL) != 0)
                && alt == ((_mods & ShotHotkey.MOD_ALT) != 0)
                && shift == ((_mods & ShotHotkey.MOD_SHIFT) != 0)
                && win == ((_mods & ShotHotkey.MOD_WIN) != 0);
        }

        private static bool IsDown(int vk) => ((int)GetAsyncKeyState(vk) & 0x8000) != 0;

        public void Dispose()
        {
            if (_hook == IntPtr.Zero) return;
            var h = _hook;
            _hook = IntPtr.Zero;
            _proc = null;
            try { UnhookWindowsHookEx(h); } catch { }
        }
    }
}
