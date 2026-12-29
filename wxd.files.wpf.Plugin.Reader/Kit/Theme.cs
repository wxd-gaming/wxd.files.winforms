using System;
using System.Windows;
using System.Windows.Media;
using wxd.files.wpf;

namespace wxd.files.winforms
{
    /// <summary>界面皮肤档位（与宿主枚举同名同值；阅读器本身不切皮肤，保留是为了形状一致）。</summary>
    internal enum UiSkin { Sky = 0, Dense = 1, Nord = 2, Solarized = 3, Gruvbox = 4, Dracula = 5, Mint = 6, Rose = 7, Solid = 8 }

    /// <summary>
    /// 一套皮肤在一个明暗模式下的全部视觉参数。字段与宿主 <c>UiTheme</c> 一一对应，
    /// 值全部来自契约 <c>IThemeService.Palette</c>——插件不自带主题状态，宿主换肤后下一次访问就是新值。
    /// </summary>
    internal sealed class UiTheme
    {
        public Color Window;
        public Color Chrome;
        public Color Surface;
        public Color Border;
        public Color Divider;
        public Color Header;
        public Color Text;
        public Color Muted;
        public Color Accent;
        public Color AccentText;
        public Color AccentFg;
        public Color DangerFg;
        public Color Selection;
        public Color SelectionText => Theme.SelectionTextFor(Selection, Text);
        public Color Hover;
        public Color Zebra;
        public Color GridLine;
        public Color RowHead;
        public Color Link;
        public Color Mark;
        public Color Danger;

        public int RowHeight = 24;
        public int ButtonHeight = 26;
        public int Radius = 4;
        public int CellPadX = 6;
        public double FontSizePx = 12;
        public bool ShowGridLines = true;
        public bool ZebraOn = true;
        public bool LeftAccent = true;
        public bool HeaderFill = true;
    }

    /// <summary>
    /// 主题适配层：状态一律转发到契约 <c>IThemeService</c>，纯函数（混色、对比度、单元格底色校准）
    /// 自带一份与宿主逐行一致的实现。
    ///
    /// 为什么不用链接宿主 Theme.cs：那份是带静态状态的全局主题（自己读设置、自己往
    /// <c>Application.Resources</c> 推 Tk.* 画刷、自己发 Changed）。插件链接一份就等于自带第二份主题状态，
    /// 宿主换肤时插件这份不会跟着变——阅读器会停在旧皮肤上。转发到契约则永远与宿主同步。
    /// </summary>
    internal static class Theme
    {
        /// <summary>每次访问都按当前主题重建快照——皮肤切换后无需额外通知。</summary>
        public static UiTheme P
        {
            get
            {
                var p = Host.Services.Theme.Palette;
                return new UiTheme
                {
                    Window = p.Window,
                    Chrome = p.Chrome,
                    Surface = p.Surface,
                    Border = p.Border,
                    Divider = p.Divider,
                    Header = p.Header,
                    Text = p.Text,
                    Muted = p.Muted,
                    Accent = p.Accent,
                    AccentText = p.AccentText,
                    AccentFg = p.AccentFg,
                    DangerFg = p.DangerFg,
                    Selection = p.Selection,
                    Hover = p.Hover,
                    Zebra = p.Zebra,
                    GridLine = p.GridLine,
                    RowHead = p.RowHead,
                    Link = p.Link,
                    Mark = p.Mark,
                    Danger = p.Danger,
                    RowHeight = Host.Services.Theme.RowHeight,
                    ButtonHeight = Host.Services.Theme.ButtonHeight,
                    Radius = p.Radius,
                    CellPadX = p.CellPadX,
                    FontSizePx = p.FontSizePx,
                    ShowGridLines = p.ShowGridLines,
                    ZebraOn = p.ZebraOn,
                    LeftAccent = p.LeftAccent,
                    HeaderFill = p.HeaderFill,
                };
            }
        }

        public static bool Dark => Host.Services.Theme.IsDark;

        public static UiSkin Skin => Host.Services.Theme.IsDenseSkin ? UiSkin.Dense : UiSkin.Sky;

        /// <summary>主题发布代次：隐藏页签重新显示时据此判断是否需要刷新缓存画刷。</summary>
        public static int Revision => Host.Services.Theme.Revision;

        public static FontFamily Ui => Host.Services.Theme.UiFont;

        public static FontFamily Head => Host.Services.Theme.HeadFont;

        public static FontFamily Mono => Host.Services.Theme.MonoFont;

        public static FontFamily Code => Host.Services.Theme.CodeFont;

        public static double BodySize => Host.Services.Theme.BodySize;

        public static double ListSize => Host.Services.Theme.ListSize;

        public static double TitleSize => Host.Services.Theme.TitleSize;

        public static double CaptionSize => Host.Services.Theme.CaptionSize;

        public static double MonoSize => Host.Services.Theme.MonoSize;

        public static double CodeSize => Host.Services.Theme.CodeSize;

        /// <summary>宿主已把皮肤变化与壁纸遮罩变化合并成一个事件。</summary>
        public static event Action? Changed
        {
            add => Host.Services.Theme.Changed += value;
            remove => Host.Services.Theme.Changed -= value;
        }

        /// <summary>只套深色标题栏：窗口句柄在 SourceInitialized 之后才有，所以单独留一个入口。</summary>
        public static void ApplyCaption(Window w) => Host.Services.Theme.ApplyCaption(w);

        public static Color C(string rgb) => Color.FromArgb(
            255,
            (byte)Convert.ToInt32(rgb.Substring(0, 2), 16),
            (byte)Convert.ToInt32(rgb.Substring(2, 2), 16),
            (byte)Convert.ToInt32(rgb.Substring(4, 2), 16));

        /// <summary>按比例混合两个颜色，t=0 全取 a，t=1 全取 b。</summary>
        public static Color Mix(Color a, Color b, double t)
        {
            t = Math.Clamp(t, 0d, 1d);
            return Color.FromArgb(
                255,
                (byte)(a.R + (b.R - a.R) * t),
                (byte)(a.G + (b.G - a.G) * t),
                (byte)(a.B + (b.B - a.B) * t));
        }

        /// <summary>颜色是否偏暗，用来决定压在其上的文字该用白还是用墨。</summary>
        public static bool IsDark(Color c) => (c.R * 299 + c.G * 587 + c.B * 114) / 1000 < 145;

        private static double ChannelLum(byte v)
        {
            double s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        private static double Luminance(Color c)
            => 0.2126 * ChannelLum(c.R) + 0.7152 * ChannelLum(c.G) + 0.0722 * ChannelLum(c.B);

        /// <summary>WCAG 2.x 相对亮度对比度，返回值 1~21。</summary>
        internal static double ContrastRatio(Color a, Color b)
        {
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        /// <summary>把前景色沿黑/白方向按需微调，保证压在 bg 上达到 min 对比度；已达标则原样返回。</summary>
        internal static Color EnsureContrast(Color fg, Color bg, double min = 4.6)
        {
            if (ContrastRatio(fg, bg) >= min) return fg;
            // 沿远离底色的一侧走（浅字向右、深字向左），避免穿过底色先变糊再变清
            Color target = Luminance(fg) >= Luminance(bg) ? Colors.White : Colors.Black;
            if (ContrastRatio(target, bg) < min)
                target = target == Colors.White ? Colors.Black : Colors.White;
            for (int i = 1; i <= 100; i++)
            {
                var c = Mix(fg, target, i / 100.0);
                if (ContrastRatio(c, bg) >= min) return c;
            }
            return target;
        }

        internal static Color EnsureContrast(Color fg, Color[] bgs, double min = 4.6)
        {
            for (int pass = 0; pass < 3; pass++)
                foreach (var bg in bgs) fg = EnsureContrast(fg, bg, min);
            return fg;
        }

        /// <summary>在任意底色上挑一个对比度更高的文字色（白或黑，二者中至少一个 ≥4.5:1）。</summary>
        internal static Color BestTextOn(Color bg, double min = 4.6)
        {
            double w = ContrastRatio(Colors.White, bg);
            double b = ContrastRatio(Colors.Black, bg);
            return w >= b ? Colors.White : Colors.Black;
        }

        /// <summary>把语义色（VCS 状态、命中红字等）微调到在所有常规界面底色上都可读。</summary>
        internal static Color ReadableOnSurfaces(Color c, double min = 4.6)
        {
            var p = P;
            return EnsureContrast(c, new[] { p.Window, p.Chrome, p.Surface, p.Header, p.Hover, p.Zebra, p.RowHead, p.Divider }, min);
        }

        /// <summary>表格单元格文字/命中红字等按需微调，保证在普通底、斑马、悬停、选中及改色格上都能读。</summary>
        internal static Color ReadableOnCellBgs(Color c, double min = 4.6)
        {
            var p = P;
            return EnsureContrast(c, new[]
            {
                p.Surface, p.Zebra, p.Hover, p.Selection,
                CellTint(Color.FromRgb(255, 253, 210)), CellTint(Color.FromRgb(255, 180, 180))
            }, min);
        }

        /// <summary>
        /// 语义单元格底色（改过的浅红、重复的浅黄等）：
        /// 向表面色靠拢，直到压在其上的正文/选中文字都达到 AA 4.6:1（浅色提亮、深色压暗）。
        /// </summary>
        public static Color CellTint(Color pastel)
        {
            var p = P;
            for (int i = 0; i <= 20; i++)
            {
                var c = i == 0 ? pastel : Mix(pastel, p.Surface, i * 0.05);
                if (ContrastRatio(p.Text, c) >= 4.6 && ContrastRatio(p.SelectionText, c) >= 4.6)
                    return c;
            }
            return p.Surface;
        }

        /// <summary>语义前景色（错误红/警告橙/成功绿）：深色模式提亮，保持和底色的对比。</summary>
        public static Color Signal(Color c) => Dark ? Mix(c, Colors.White, 0.45) : c;

        /// <summary>
        /// 选中行/选中块的文字色。不能直接用 Text：Solarized 的正文偏灰，压在同一皮肤的选中底上
        /// 只有 3.3~3.9:1；更不能沿用 AccentText。所以深色选中底配白字、浅色选中底用加深的正文色。
        /// </summary>
        internal static Color SelectionTextFor(Color selection, Color text)
            => IsDark(selection) ? Colors.White : Mix(text, Colors.Black, 0.2);
    }

    /// <summary>
    /// 壁纸遮罩适配：宿主已把它并入外观事件，这里只保留窗口挂载入口。
    /// 与 <see cref="Theme.ApplyCaption"/> 分开，是为了对齐宿主里「建窗时挂背景、句柄就绪后补标题栏」的顺序。
    /// </summary>
    internal static class AppBackground
    {
        /// <summary>与 <see cref="Theme.Changed"/> 是同一个事件，订阅两边会收到两次回调（幂等，无害）。</summary>
        public static event Action? Changed
        {
            add => Host.Services.Theme.Changed += value;
            remove => Host.Services.Theme.Changed -= value;
        }

        public static void AttachWindow(Window window) => Host.Services.Theme.AttachWindow(window);
    }
}
