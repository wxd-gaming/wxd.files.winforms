using System;
using System.Windows;
using System.Windows.Input;

namespace wxd.files.wpf
{
    /// <summary>
    /// 全局截屏热键，默认 Win+Shift+A，可在设置界面改。挂在主窗口 HWND 上
    /// （主窗收进托盘时 HWND 仍在，热键继续有效）。注册失败只提示，不拦启动。
    /// </summary>
    internal sealed class ShotHotkey
    {
        internal const uint MOD_ALT = 0x0001, MOD_CONTROL = 0x0002, MOD_SHIFT = 0x0004, MOD_WIN = 0x0008;
        private const int WM_HOTKEY = 0x0319;
        private const int HOTKEY_ID = 0xB001;
        private const uint MOD_NOREPEAT = 0x4000;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private readonly IntPtr _hwnd;
        private readonly System.Windows.Interop.HwndSource? _source;
        private readonly Action _fire;
        private bool _registered;

        private ShotHotkey(Window owner, Action fire)
        {
            _hwnd = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
            _fire = fire;
            // 句柄尚未创建或窗口已销毁时 FromHwnd(IntPtr.Zero) 会抛 ArgumentException，
            // 由 TryRegister 统一按"无句柄返回 null + error"处理。
            _source = _hwnd == IntPtr.Zero ? null : System.Windows.Interop.HwndSource.FromHwnd(_hwnd);
            _source?.AddHook(WndProc);
        }

        /// <summary>注册成功返回实例；被占用或无句柄时返回 null，并把原因写进 error。</summary>
        public static ShotHotkey? TryRegister(Window owner, uint mods, uint vk, Action fire, out string? error)
        {
            error = null;
            var hotkey = new ShotHotkey(owner, fire);
            if (hotkey._hwnd == IntPtr.Zero) { error = "主窗口句柄尚未创建"; return null; }
            try
            {
                hotkey._registered = RegisterHotKey(hotkey._hwnd, HOTKEY_ID, mods | MOD_NOREPEAT, vk);
            }
            catch (Exception ex) { error = ex.Message; return null; }
            if (!hotkey._registered)
            {
                error = "该系统组合键已被占用或不允许注册";
                hotkey.Dispose();
                return null;
            }
            return hotkey;
        }

        /// <summary>键码+修饰位 → "Win+Shift+A" 这样的可读文本。</summary>
        public static string Format(uint mods, uint vk)
        {
            var parts = new List<string>();
            if ((mods & MOD_WIN) != 0) parts.Add("Win");
            if ((mods & MOD_CONTROL) != 0) parts.Add("Ctrl");
            if ((mods & MOD_ALT) != 0) parts.Add("Alt");
            if ((mods & MOD_SHIFT) != 0) parts.Add("Shift");
            parts.Add(KeyName(vk));
            return string.Join("+", parts);
        }

        public static string KeyName(uint vk)
        {
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
            if (vk >= 0x60 && vk <= 0x69) return "小键盘" + (vk - 0x60);
            return vk switch
            {
                0x09 => "Tab",
                0x0D => "Enter",
                0x20 => "空格",
                0x2D => "Insert",
                0x2E => "Delete",
                0x24 => "Home",
                0x23 => "End",
                0x21 => "PageUp",
                0x22 => "PageDown",
                0x27 => "→",
                0x28 => "↓",
                0x25 => "←",
                0x26 => "↑",
                0xC0 => "`",
                0xBD => "-",
                0xBB => "=",
                0xDB => "[",
                0xDD => "]",
                0xDC => "\\",
                0xDE => "'",
                0xBC => ",",
                0xBE => ".",
                0xBF => "/",
                _ => "0x" + vk.ToString("X2"),
            };
        }

        /// <summary>WPF Key → 虚拟键码；不支持的组合返回 0。调用方需先把 Key.System 换成 SystemKey。</summary>
        public static uint VkFromKey(Key key)
        {
            if (key >= Key.A && key <= Key.Z) return (uint)(key - Key.A) + 0x41;
            if (key >= Key.D0 && key <= Key.D9) return (uint)(key - Key.D0) + 0x30;
            if (key >= Key.F1 && key <= Key.F24) return (uint)(key - Key.F1) + 0x70;
            if (key >= Key.NumPad0 && key <= Key.NumPad9) return (uint)(key - Key.NumPad0) + 0x60;
            return key switch
            {
                Key.Tab => 0x09,
                Key.Enter => 0x0D,
                Key.Space => 0x20,
                Key.Insert => 0x2D,
                Key.Delete => 0x2E,
                Key.Home => 0x24,
                Key.End => 0x23,
                Key.PageUp => 0x21,
                Key.PageDown => 0x22,
                Key.Right => 0x27,
                Key.Down => 0x28,
                Key.Left => 0x25,
                Key.Up => 0x26,
                Key.OemPlus => 0xBB,
                Key.OemMinus => 0xBD,
                Key.OemTilde => 0xC0,
                Key.OemOpenBrackets => 0xDB,
                Key.OemCloseBrackets => 0xDD,
                Key.OemPipe => 0xDC,
                Key.OemQuotes => 0xDE,
                Key.OemComma => 0xBC,
                Key.OemPeriod => 0xBE,
                Key.OemQuestion => 0xBF,
                Key.Multiply => 0x6A,
                Key.Add => 0x6B,
                Key.Subtract => 0x6D,
                Key.Divide => 0x6F,
                _ => 0,
            };
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID)
            {
                handled = true;
                try { _fire(); } catch (Exception ex) { FatalLog.Log(ex, "截屏热键"); }
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            if (!_registered) return;
            _registered = false;
            try { UnregisterHotKey(_hwnd, HOTKEY_ID); } catch { }
            try { _source?.RemoveHook(WndProc); } catch { }
        }
    }
}
