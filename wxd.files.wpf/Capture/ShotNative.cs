using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace wxd.files.wpf
{
    /// <summary>
    /// 一帧物理像素位图：BGRA（非预乘）缓冲 + 尺寸。截屏链路里的坐标一律是物理像素，
    /// 不用 WPF 的 DIP，避免多屏不同缩放时抓取与选区错位。
    /// </summary>
    internal sealed class ShotBits
    {
        public byte[] Pixels;
        public readonly int Width;
        public readonly int Height;
        public readonly int Stride;

        public ShotBits(byte[] pixels, int width, int height)
        {
            Pixels = pixels;
            Width = width;
            Height = height;
            Stride = width * 4;
        }

        public BitmapSource ToSource()
        {
            var bs = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Pbgra32, null, Pixels, Stride);
            bs.Freeze();
            return bs;
        }

        /// <summary>GDI 写位图时不动 alpha 字节，留 0 会让 WPF 把整帧当全透明，必须补成不透明。</summary>
        public void OpaqueAll()
        {
            for (int i = 3; i < Pixels.Length; i += 4) Pixels[i] = 0xFF;
        }

        /// <summary>
        /// 采样判断抓回来的是不是一片纯黑。硬件加速窗口用 PrintWindow 常返回全黑，
        /// 这种结果贴上去反而盖掉真实内容，所以按"抓不到"处理，保留原始屏幕抓取。
        /// </summary>
        public bool IsBlankOutput()
        {
            int stepY = Math.Max(1, Height / 24);
            int stepX = Math.Max(1, Width / 24);
            for (int y = 0; y < Height; y += stepY)
            {
                int row = y * Stride;
                for (int x = 0; x < Width; x += stepX)
                {
                    int i = row + x * 4;
                    if (Pixels[i] != 0 || Pixels[i + 1] != 0 || Pixels[i + 2] != 0) return false;
                }
            }
            return true;
        }
    }

    /// <summary>参与合成的候选顶层窗口（z 序自上而下枚举得到）。</summary>
    internal sealed class ShotWindowInfo
    {
        public IntPtr Hwnd;
        public int X, Y, W, H;
        /// <summary>GetWindowRect 原始矩形（含 DWM 阴影/透明边）。回填冻结帧原图时用它，范围才够。</summary>
        public int RawX, RawY, RawW, RawH;
        public string Class = "";
        public string Title = "";
        public int Pid;
        public bool Layered;
        /// <summary>非空 = 这个窗口不做干净抓取，该区域保留原始屏幕内容。</summary>
        public string? Reject;
        /// <summary>
        /// 真·剥离：既不干净抓取，也不回填冻结帧原图，让下层窗口的干净像素露出来。
        /// 只有"疑似水印层"走这条路——回填原图等于把水印又画回去。
        /// </summary>
        public bool Strip;
        /// <summary>
        /// 按键瞬间（T0）抓下的干净位图。合成阶段只用它，不再重新 PrintWindow——
        /// 合成发生在框选确认之后（T1，可能隔了几秒），那时视频已播到下一帧、飘字已消失，
        /// 重新抓必然和遮罩里看到的冻结帧对不上。
        /// </summary>
        public ShotBits? Clean;
        /// <summary>Clean 为空的原因，进合成报告。</summary>
        public string? CleanNote;
    }

    /// <summary>
    /// 截屏用的原生互操作。刻意只用 user32/gdi32/dwmapi：WGC 要动 TFM 开 WinRT 投影，
    /// System.Drawing 在 WPF 工程里没有引用，两者都留到后面按需再评估。
    /// </summary>
    internal static class ShotNative
    {
        private const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77;
        private const int SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;
        private const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
        private const long WS_VISIBLE = 0x10000000L, WS_MINIMIZE = 0x20000000L;
        private const long WS_EX_LAYERED = 0x00080000L, WS_EX_TRANSPARENT = 0x00000020L;
        private const long WS_EX_TOPMOST = 0x00000008L, WS_EX_TOOLWINDOW = 0x00000080L;
        private const long WS_EX_APPWINDOW = 0x00040000L;
        private const uint SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;
        private const uint DIB_RGB_COLORS = 0, BI_RGB = 0;
        private const int PW_RENDERFULLCONTENT = 0x00000002;
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9, DWMWA_CLOAKED = 14;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder buf, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder buf, int max);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(
            IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040;

        public static (int X, int Y, int W, int H) WindowBounds(IntPtr hwnd)
        {
            using (new DpiScope())
            {
                if (!GetWindowRect(hwnd, out var r)) return (0, 0, 0, 0);
                return (r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
            }
        }

        /// <summary>按物理像素摆放窗口。遮罩窗跨多屏时，用 DIP 算 Left/Top 会串屏，必须走原生坐标。</summary>
        public static void SetPhysicalBounds(IntPtr hwnd, int x, int y, int w, int h, bool topmost = true)
        {
            using (new DpiScope())
            {
                SetWindowPos(hwnd, topmost ? HWND_TOPMOST : IntPtr.Zero, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
        }

        private static readonly IntPtr DPI_PER_MONITOR_AWARE_V2 = new(-4);

        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(
            IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(
            IntPtr hdc, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint op);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attr, out RECT value, int size);
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attr, out int value, int size);
        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();

        /// <summary>等桌面合成器把刚改过的窗口内容真正画上屏，抓屏前调用才拿得到最新画面。</summary>
        public static void FlushComposition()
        {
            try { DwmFlush(); } catch { }
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        /// <summary>
        /// 窗口枚举与 BitBlt 要在同一套坐标含义下才拼得齐，所以整段调用临时把线程切到
        /// Per-Monitor V2 感知、结束还原——不改工程全局 DPI 口径，也不影响 WPF 自己的布局度量。
        /// </summary>
        private struct DpiScope : IDisposable
        {
            private readonly IntPtr _prev;
            public DpiScope() { _prev = SetThreadDpiAwarenessContext(DPI_PER_MONITOR_AWARE_V2); }
            public void Dispose() { if (_prev != IntPtr.Zero) SetThreadDpiAwarenessContext(_prev); }
        }

        public static (int X, int Y, int W, int H) VirtualBounds()
        {
            using (new DpiScope())
            {
                return (GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN),
                        GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));
            }
        }

        private static (int X, int Y, int W, int H) MonitorBoundsOf(IntPtr hwnd)
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(MonitorFromWindow(hwnd, 0), ref mi))
                return (mi.rcMonitor.Left, mi.rcMonitor.Top,
                        mi.rcMonitor.Right - mi.rcMonitor.Left, mi.rcMonitor.Bottom - mi.rcMonitor.Top);
            return (0, 0, 0, 0);
        }

        private static EnumWindowsProc? _enumSink;

        /// <summary>z 序自上而下枚举可见顶层窗口，附带水印层/桌面层判定。</summary>
        public static List<ShotWindowInfo> EnumerateWindows(int vl, int vt, int vw, int vh, HashSet<IntPtr> ownHwnds)
        {
            var list = new List<ShotWindowInfo>();
            _enumSink = (hwnd, _) =>
            {
                var info = Describe(hwnd, vl, vt, vw, vh, ownHwnds);
                if (info != null) list.Add(info);
                return true;
            };
            using (new DpiScope())
            {
                EnumWindows(_enumSink, IntPtr.Zero);
            }
            _enumSink = null;
            return list;
        }

        private static ShotWindowInfo? Describe(IntPtr hwnd, int vl, int vt, int vw, int vh, HashSet<IntPtr> ownHwnds)
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || IsCloaked(hwnd)) return null;
            if (!GetWindowRect(hwnd, out var raw)) return null;
            var r = raw;
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            if (w <= 1 || h <= 1) return null;

            long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
            long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            if ((style & WS_VISIBLE) == 0) return null;
            if ((style & WS_MINIMIZE) != 0) return null;

            GetWindowThreadProcessId(hwnd, out uint pidRaw);
            int pid = (int)pidRaw;
            string cls = Query(hwnd, GetClassName, 256);
            string title = Query(hwnd, GetWindowText, 512);
            if (string.IsNullOrEmpty(cls) && string.IsNullOrEmpty(title)) return null;
            if (JunkClasses.Contains(cls)) return null;

            // DWM 圆角/不可见边框：GetWindowRect 含透明边，直接贴会整幅偏移，优先取扩展边界。
            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT ext, Marshal.SizeOf<RECT>()) == 0
                && ext.Right > ext.Left && ext.Bottom > ext.Top)
            {
                r = ext;
                w = r.Right - r.Left;
                h = r.Bottom - r.Top;
            }

            var info = new ShotWindowInfo
            {
                Hwnd = hwnd,
                X = r.Left, Y = r.Top, W = w, H = h,
                RawX = raw.Left, RawY = raw.Top, RawW = raw.Right - raw.Left, RawH = raw.Bottom - raw.Top,
                Class = cls, Title = title, Pid = pid,
                Layered = (ex & WS_EX_LAYERED) != 0,
            };

            if (ownHwnds.Contains(hwnd)) return null;

            // 钉在桌面上的截图：不抓干净图、保留冻结帧原图（原图里本来就有它），
            // 但要留在窗口清单里按 z 序参与合成——否则它下面那个窗口的干净图会把它整块盖掉。
            if (ShotPinManager.IsPinnedHwnd(hwnd))
            {
                info.Reject = "钉图";
                info.Strip = false;
                return info;
            }

            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Button" or "NotifyIconOverflowWindow")
            {
                info.Reject = "桌面/系统外壳";
                return info;
            }

            // 水印层特征：分层 + 点击穿透 + 置顶 + 铺满整块屏或整片虚拟桌面。
            var (_, _, mw, mh) = MonitorBoundsOf(hwnd);
            bool clickThrough = (ex & WS_EX_TRANSPARENT) != 0;
            bool topmost = (ex & WS_EX_TOPMOST) != 0;
            long area = (long)w * h;
            bool coversAll = area >= (long)vw * vh * 82 / 100
                || (mw > 0 && area >= (long)mw * mh * 82 / 100);
            if (CsvSettings.ShotSkipOverlayLayers && info.Layered && clickThrough && topmost && coversAll)
            {
                info.Reject = "疑似水印层";
                info.Strip = true;
            }
            ApplySettingsFilters(info, cls, title, pid);
            // 手工"保留"名单优先于启发式，用来救回被误判成水印层的全屏透明窗口
            if (info.Reject == "疑似水印层" && ForceKept(info)) { info.Reject = null; info.Strip = false; }

            // 菜单/提示这类弹出层在遮罩窗弹出后必然销毁，合成时 PrintWindow 拿到的是空图，
            // 甚至可能撞上被复用的 HWND 抓回别的内容，所以一律按"保留冻结帧原图"处理。
            if (info.Reject == null && PopupClasses.Contains(cls))
            {
                info.Reject = "菜单/弹出层";
                info.Strip = false;
            }

            return info;
        }

        /// <summary>设置档里的手工名单：分号分隔，按 类名/标题/进程名 子串匹配（前缀 class: title: proc: 可限定）。</summary>
        private static void ApplySettingsFilters(ShotWindowInfo info, string cls, string title, int pid)
        {
            string skip = CsvSettings.ShotSkipWindows;
            if (!string.IsNullOrWhiteSpace(skip) && Matches(skip, cls, title, pid)) info.Reject = "设置排除";
        }

        public static bool ForceKept(ShotWindowInfo info)
        {
            string keep = CsvSettings.ShotKeepWindows;
            return !string.IsNullOrWhiteSpace(keep) && Matches(keep, info.Class, info.Title, info.Pid);
        }

        private static bool Matches(string spec, string cls, string title, int pid)
        {
            string proc = ProcessNameOf(pid);
            foreach (var raw in spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string token = raw;
                string field = "";
                int colon = token.IndexOf(':');
                if (colon > 0) { field = token.Substring(0, colon).ToLowerInvariant(); token = token.Substring(colon + 1); }
                if (token.Length == 0) continue;
                bool hit = field switch
                {
                    "class" => cls.Contains(token, StringComparison.OrdinalIgnoreCase),
                    "title" => title.Contains(token, StringComparison.OrdinalIgnoreCase),
                    "proc" => proc.Contains(token, StringComparison.OrdinalIgnoreCase),
                    _ => cls.Contains(token, StringComparison.OrdinalIgnoreCase)
                        || title.Contains(token, StringComparison.OrdinalIgnoreCase)
                        || proc.Contains(token, StringComparison.OrdinalIgnoreCase),
                };
                if (hit) return true;
            }
            return false;
        }

        private static bool IsCloaked(IntPtr hwnd)
        {
            try
            {
                if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0) return cloaked != 0;
            }
            catch { }
            return false;
        }

        private static string Query(IntPtr hwnd, Func<IntPtr, System.Text.StringBuilder, int, int> fn, int cap)
        {
            var sb = new System.Text.StringBuilder(cap);
            try { fn(hwnd, sb, cap); } catch { }
            return sb.ToString();
        }

        private static readonly HashSet<string> JunkClasses = new(StringComparer.OrdinalIgnoreCase)
        {
            "Default IME", "MSCTFIME UI", "IME", "Windows.UI.Input.InputSite.WindowClass",
            "MouseMessageWindowClass", "ToastWindow", "EdgeShadowWnd",
        };

        /// <summary>
        /// 菜单/提示这类弹出层窗口。遮罩窗一激活它们就销毁，合成时既抓不到也容易撞上被复用的 HWND，
        /// 所以不参与干净抓取，直接保留冻结帧里那一块原图。
        /// 只列确定会被销毁的类名；其余靠 <see cref="StillMatches"/> 在合成时兜住。
        /// </summary>
        private static readonly HashSet<string> PopupClasses = new(StringComparer.OrdinalIgnoreCase)
        {
            "#32768",            // Win32 菜单
            "tooltips_class32",  // 通用提示
        };

        /// <summary>
        /// 合成发生在框选确认之后，这期间窗口可能已销毁、HWND 可能被别的窗口复用。
        /// 只有"句柄还在 + 类名没变 + 尺寸没变"才允许 PrintWindow，否则必须退回冻结帧原图，
        /// 否则会把一个毫不相干的新窗口内容贴到截图里。
        /// </summary>
        public static bool StillMatches(ShotWindowInfo info)
        {
            try
            {
                if (info.Hwnd == IntPtr.Zero || !IsWindow(info.Hwnd) || !IsWindowVisible(info.Hwnd)) return false;
                string cls = Query(info.Hwnd, GetClassName, 256);
                if (!string.Equals(cls, info.Class, StringComparison.Ordinal)) return false;
                if (!GetWindowRect(info.Hwnd, out var r)) return false;
                return Math.Abs((r.Right - r.Left) - info.RawW) <= 2
                    && Math.Abs((r.Bottom - r.Top) - info.RawH) <= 2;
            }
            catch { return false; }
        }

        private static readonly Dictionary<int, string> ProcNames = new();

        public static string ProcessNameOf(int pid)
        {
            if (ProcNames.TryGetValue(pid, out var cached)) return cached;
            string name = "";
            try { name = Process.GetProcessById(pid).ProcessName; } catch { }
            ProcNames[pid] = name;
            return name;
        }

        /// <summary>建 32bpp DIB 段、交给 paint 往上画，读完像素立即释放全部 GDI 对象。</summary>
        private static ShotBits? BitsFromDib(int w, int h, Func<IntPtr, IntPtr, bool> paint)
        {
            IntPtr screen = GetDC(IntPtr.Zero);
            IntPtr mem = screen == IntPtr.Zero ? IntPtr.Zero : CreateCompatibleDC(screen);
            IntPtr dib = IntPtr.Zero;
            try
            {
                if (mem == IntPtr.Zero) return null;
                var bmi = new BITMAPINFOHEADER
                {
                    biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = (int)BI_RGB,
                };
                dib = CreateDIBSection(screen, ref bmi, DIB_RGB_COLORS, out IntPtr bits, IntPtr.Zero, 0);
                if (dib == IntPtr.Zero || bits == IntPtr.Zero) return null;
                IntPtr old = SelectObject(mem, dib);
                bool ok = paint(mem, screen);
                if (old != IntPtr.Zero) SelectObject(mem, old);
                if (!ok) return null;
                var buf = new byte[checked(w * h * 4)];
                Marshal.Copy(bits, buf, 0, buf.Length);
                return new ShotBits(buf, w, h);
            }
            finally
            {
                if (dib != IntPtr.Zero) DeleteObject(dib);
                if (mem != IntPtr.Zero) DeleteDC(mem);
                if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
            }
        }

        /// <summary>BitBlt 屏幕指定区域（CAPTUREBLT 含分层窗口），得到带水印的"原始抓取"底图。</summary>
        public static ShotBits? GrabScreen(int x, int y, int w, int h)
        {
            if (w <= 0 || h <= 0) return null;
            using (new DpiScope())
            {
                var bits = BitsFromDib(w, h,
                    (mem, screen) => BitBlt(mem, 0, 0, w, h, screen, x, y, SRCCOPY | CAPTUREBLT));
                if (bits == null) return null;
                bits.OpaqueAll();
                return bits;
            }
        }

        /// <summary>PrintWindow 抓单个窗口自己的合成面；叠在它上面的水印层不参与，所以通常是干净图。</summary>
        public static ShotBits? GrabWindow(IntPtr hwnd, int w, int h)
        {
            if (w <= 0 || h <= 0) return null;
            using (new DpiScope())
            {
                var bits = BitsFromDib(w, h,
                    (mem, _) => PrintWindow(hwnd, mem, PW_RENDERFULLCONTENT));
                if (bits == null) return null;
                // 非分层窗口的 alpha 是 GDI 留的 0，不补会让 WPF 当全透明
                bool hasAlpha = false;
                for (int i = 3; i < bits.Pixels.Length; i += 4) if (bits.Pixels[i] != 0) { hasAlpha = true; break; }
                if (!hasAlpha) bits.OpaqueAll();
                return bits;
            }
        }

        /// <summary>
        /// 按键瞬间（T0）把所有候选窗口的干净位图一次抓完存进 info.Clean。
        /// 合成发生在框选确认之后（T1，可能隔了几秒），那时视频已播到下一帧、飘字已消失——
        /// 合成阶段再抓一次必然和遮罩里看到的冻结帧对不上。所以抓取必须全部前置到 T0，
        /// 合成阶段退化成纯函数，只读快照，不再碰任何窗口 API。
        /// </summary>
        public static void SnapshotClean(List<ShotWindowInfo> windows)
        {
            // 快照要一直留到合成，内存峰值随窗口数线性增长。超预算后停止抓取，
            // 剩下的窗口退回冻结帧原图——那本来就是 T0 的画面，不会引入时序错位，只是去不了水印。
            long budget = SnapshotBudgetBytes;
            long used = 0;

            foreach (var win in windows)
            {
                if (win.Strip || win.Reject != null) continue;   // 本来就不要干净图
                long need = (long)win.W * win.H * 4;
                if (used + need > budget) { win.CleanNote = "超内存预算"; continue; }
                if (!StillMatches(win)) { win.CleanNote = "已消失"; continue; }

                ShotBits? bits = null;
                try { bits = GrabWindow(win.Hwnd, win.W, win.H); }
                catch { }
                if (bits == null || bits.IsBlankOutput()) { win.CleanNote = "抓不到"; continue; }
                win.Clean = bits;
                used += need;
            }
        }

        /// <summary>T0 快照的内存预算：够覆盖常见的全屏窗口组合，又不至于把大屏多窗场景撑爆。</summary>
        private const long SnapshotBudgetBytes = 768L * 1024 * 1024;

        public static bool Intersects(ShotWindowInfo w, int x, int y, int ww, int hh)
            => w.X < x + ww && w.X + w.W > x && w.Y < y + hh && w.Y + w.H > y;
    }
}
