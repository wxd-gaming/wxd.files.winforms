using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace wxd.files.winforms
{
    /// <summary>界面皮肤：天蓝提质 / 密集工具 / 北欧蓝灰(Nord) / 暖沙护眼(Solarized) / 复古暖棕(Gruvbox) / 德古拉紫(Dracula) / 薄荷绿(Mint) / 淑女粉(Rose)</summary>
    internal enum UiSkin { Sky = 0, Dense = 1, Nord = 2, Solarized = 3, Gruvbox = 4, Dracula = 5, Mint = 6, Rose = 7 }

    /// <summary>
    /// 一套皮肤在一个明暗模式下的全部视觉参数。
    /// 颜色用 WPF 的 <see cref="Color"/>（不需要 GDI 句柄，切换皮肤时不必担心字体/画刷泄漏）。
    /// </summary>
    internal sealed class UiTheme
    {
        public required Color Window;
        public required Color Chrome;
        public required Color Surface;
        public required Color Border;
        public required Color Divider;
        public required Color Header;
        public required Color Text;
        public required Color Muted;
        public required Color Accent;
        public required Color AccentText;
        public required Color Selection;
        public Color SelectionText => Theme.SelectionTextFor(Selection, Text);
        public required Color Hover;
        public required Color Zebra;
        public required Color GridLine;
        public required Color RowHead;
        public required Color Link;
        public required Color Mark;
        public required Color Danger;

        public int RowHeight = 24;
        public int ButtonHeight = 26;
        public int Radius = 4;
        public int CellPadX = 6;
        /// <summary>皮肤基准字号（px，96dpi 下与 WPF FontSize 同单位）</summary>
        public double FontSizePx = 12;
        public bool ShowGridLines = true;
        public bool ZebraOn = true;
        public bool LeftAccent = true;
        public bool HeaderFill = true;
    }

    /// <summary>
    /// 全局主题入口：皮肤 + 明暗。
    /// 与 WinForms 版最大的区别是这里不往控件上刷颜色，而是把令牌写成
    /// <c>Application.Resources</c> 里的画刷（键名 Tk.xxx），界面用 DynamicResource 取。
    /// 换皮肤=换画刷对象，所有已渲染的界面自己跟着变，因此不需要 WinForms 那套
    /// ThemeRecolor/ThemeRefresh 整树遍历，也不存在“某个控件漏改色”的问题。
    /// </summary>
    internal static class Theme
    {
        public static UiSkin Skin { get; private set; } = UiSkin.Sky;
        public static bool Dark { get; private set; }
        public static UiTheme P { get; private set; } = Build(UiSkin.Sky, false);

        private static int _uiFontSize = LoadUiFontSize();
        private static string _uiFontFamily = CsvSettings.UiFontFamily;

        private static int LoadUiFontSize()
        {
            int px = CsvSettings.UiFontSizePx;
            if (px > 0) return px;
            int converted = (int)Math.Round(CsvSettings.UiFontSize * 96f / 72f);
            CsvSettings.UiFontSizePx = converted;
            return converted;
        }

        /// <summary>用户字号覆盖（px），启动时从设置恢复；行高与按钮高度跟着它缩放。</summary>
        public static int UiFontSizePx => _uiFontSize;

        /// <summary>空串 = 跟随默认微软雅黑</summary>
        public static string UiFontFamily => _uiFontFamily;

        public static string ResolvedUiFontFamily
            => string.IsNullOrWhiteSpace(_uiFontFamily) ? "Microsoft YaHei UI" : _uiFontFamily;

        public static FontFamily Ui { get; private set; } = new("Microsoft YaHei UI");
        public static FontFamily Head { get; private set; } = new("Segoe UI Semibold");
        public static FontFamily Mono { get; private set; } = new("Consolas");
        public static FontFamily Code { get; private set; } = new("Consolas");

        /// <summary>正文/列表/标题字号（px，可直接喂给 WPF 的 FontSize）。</summary>
        public static double BodySize { get; private set; }
        public static double ListSize { get; private set; }
        public static double TitleSize { get; private set; }
        public static double CaptionSize { get; private set; }
        public static double MonoSize { get; private set; }
        public static double CodeSize { get; private set; }

        /// <summary>皮肤或明暗变了。WPF 侧画刷走 DynamicResource 会自动跟随，这个事件给需要重建内容的地方（壁纸合成、原生调用）。</summary>
        public static event Action? Changed;

        public static void Set(UiSkin skin, bool dark)
        {
            if (skin == Skin && dark == Dark) return;
            Rebuild(skin, dark);
        }

        public static void SetFontSize(int px)
        {
            px = Math.Clamp(px, 10, 28);
            if (px == _uiFontSize) return;
            _uiFontSize = px;
            CsvSettings.UiFontSizePx = px;
            Rebuild(Skin, Dark);
        }

        public static void SetFontFamily(string family)
        {
            family = string.IsNullOrWhiteSpace(family) ? "" : family;
            if (family == _uiFontFamily) return;
            _uiFontFamily = family;
            CsvSettings.UiFontFamily = family;
            Rebuild(Skin, Dark);
        }

        private static void Rebuild(UiSkin skin, bool dark)
        {
            Skin = skin;
            Dark = dark;
            P = Build(skin, dark);
            ApplyFontSize();
            Publish();
            ApplyCaptions();
            Broadcast();
        }

        /// <summary>从设置档恢复皮肤与明暗（ThemeMode：0=深色、1=浅色，与 WinForms 版 Program 一致）。</summary>
        public static void Initialize()
        {
            // 不能走 Set()：存档值恰好等于默认皮肤时它会提前返回，资源和字号就永远没发布过
            Rebuild((UiSkin)CsvSettings.ThemeSkin, CsvSettings.ThemeMode == 0);
        }

        /// <summary>
        /// 按用户字号缩放行高/按钮高，并换算各档字号。
        /// WinForms 那版要把 px 折成磅再交给 GDI，WPF 的 FontSize 本来就是 px，直接透传。
        /// </summary>
        private static void ApplyFontSize()
        {
            double px = _uiFontSize;
            if (Math.Abs(P.FontSizePx - px) > 0.01)
            {
                double scale = px / P.FontSizePx;
                P.RowHeight = Math.Max(20, (int)Math.Round(P.RowHeight * scale));
                P.ButtonHeight = Math.Max(22, (int)Math.Round(P.ButtonHeight * scale));
                P.FontSizePx = px;
            }
            if (P.Radius < 0) P.Radius = 0;

            Ui = new FontFamily(ResolvedUiFontFamily);
            Head = new FontFamily("Segoe UI Semibold");
            Mono = new FontFamily("Consolas");
            Code = new FontFamily("Consolas");
            BodySize = px;
            // WinForms 的档位按磅定义（List = +0.5pt、Title = +2pt、Mono = -0.5pt、Caption = -1pt、Code = +1pt），
            // WPF FontSize 单位是 px，统一按 96/72 换算，避免两边字号差半档。
            const double ptToPx = 96.0 / 72.0;
            ListSize = px + 0.5 * ptToPx;
            TitleSize = px + 2.0 * ptToPx;
            CaptionSize = Math.Max(7.5 * ptToPx, px - 1.0 * ptToPx);
            MonoSize = Math.Max(8.0 * ptToPx, px - 0.5 * ptToPx);
            CodeSize = px + 1.0 * ptToPx;
        }

        /// <summary>把当前令牌推进应用级资源，XAML 用 {DynamicResource Tk.xxx} 取。</summary>
        private static void Publish()
        {
            var res = Application.Current?.Resources;
            if (res == null) return;

            void Brush(string key, Color c) => res["Tk." + key] = Frozen(c);
            Brush("Window", P.Window);
            Brush("Chrome", P.Chrome);
            Brush("Surface", P.Surface);
            Brush("Border", P.Border);
            Brush("Divider", P.Divider);
            Brush("Header", P.Header);
            Brush("Text", P.Text);
            Brush("Muted", P.Muted);
            Brush("Accent", P.Accent);
            Brush("AccentText", P.AccentText);
            Brush("Selection", P.Selection);
            Brush("SelectionText", P.SelectionText);
            Brush("Hover", P.Hover);
            Brush("Zebra", P.Zebra);
            Brush("GridLine", P.GridLine);
            Brush("RowHead", P.RowHead);
            Brush("Link", P.Link);
            Brush("Mark", P.Mark);
            Brush("Danger", P.Danger);

            // 数据列表/表格内容底：不参与低透明度穿透，壁纸开启时由 AppBackground 换成 WinForms 同档强遮罩
            Brush("DataSurface", P.Surface);
            Brush("DataZebra", P.Zebra);
            Brush("DataHeader", P.Header);
            Brush("DataRowHead", P.RowHead);

            // WPF 的尺寸属性都是 double，这里直接发 double，
            // 否则 {DynamicResource Tk.RowHeight} 赋给 MinHeight 会 InvalidCast
            res["Tk.RowHeight"] = (double)P.RowHeight;
            res["Tk.ButtonHeight"] = (double)P.ButtonHeight;
            res["Tk.CellPadX"] = (double)P.CellPadX;
            res["Tk.Radius"] = new CornerRadius(P.Radius);
            res["Tk.Font"] = Ui;
            res["Tk.FontHead"] = Head;
            res["Tk.FontMono"] = Mono;
            res["Tk.FontCode"] = Code;
            res["Tk.FontSize"] = BodySize;
            res["Tk.FontSizeList"] = ListSize;
            res["Tk.FontSizeTitle"] = TitleSize;
            res["Tk.FontSizeCaption"] = CaptionSize;
            res["Tk.FontSizeMono"] = MonoSize;
            res["Tk.FontSizeCode"] = CodeSize;

            var success = Signal(Color.FromRgb(22, 163, 74));
            res["Tk.Success"] = Frozen(success);
            res["Tk.SuccessText"] = Frozen(IsDark(success) ? Colors.White : (Dark ? P.Window : P.Text));
            res["Tk.BreadcrumbLink"] = Frozen(Signal(Color.FromRgb(0, 102, 204)));
            res["Tk.BreadcrumbBack"] = Frozen(CellTint(Color.FromRgb(234, 243, 252)));
            res["Tk.BreadcrumbHover"] = Frozen(CellTint(Color.FromRgb(210, 230, 250)));

            // 顶栏背景栏（对齐 WinForms ThemeTopBar.ShelfTones / TitleColor）
            var shelfFill = Mix(P.Chrome, P.Accent, Dark ? 0.24 : 0.20);
            var shelfTop = Mix(shelfFill, Colors.White, Dark ? 0.06 : 0.10);
            var shelfBottom = Mix(shelfFill, Colors.Black, Dark ? 0.10 : 0.07);
            res["Tk.ShelfGradient"] = Grad(shelfTop, shelfBottom);
            res["Tk.ShelfBorder"] = Frozen(Mix(shelfFill, P.Text, Dark ? 0.18 : 0.22));
            bool lighten = IsDark(shelfTop);
            var title = P.Text;
            for (int i = 0; i < 40 &&
                Math.Min(AppBackground.WorstContrastOnTint(title, shelfTop, 0.94f),
                         AppBackground.WorstContrastOnTint(title, shelfBottom, 0.94f)) < 4.6; i++)
                title = Mix(title, lighten ? Colors.White : Colors.Black, 0.05);
            res["Tk.TopTitle"] = Frozen(title);

            // 顶栏主操作浮雕按钮渐变色（对齐 WinForms ThemeButton.PaintRaised）
            res["Tk.RaisedGradient"] = Grad(Mix(P.Accent, Colors.White, 0.22), Mix(P.Accent, Colors.Black, 0.09));
            res["Tk.RaisedGradientHover"] = Grad(Mix(P.Accent, Colors.White, 0.32), Mix(P.Accent, Colors.Black, 0.02));
            res["Tk.RaisedGradientPress"] = Grad(Mix(P.Accent, Colors.Black, 0.12), Mix(P.Accent, Colors.White, 0.06));
            res["Tk.RaisedBorder"] = Frozen(Mix(P.Accent, Colors.Black, 0.26));
        }

        private static SolidColorBrush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private static LinearGradientBrush Grad(Color top, Color bottom)
        {
            var b = new LinearGradientBrush(top, bottom, 90);
            b.Freeze();
            return b;
        }

        private static void Broadcast()
        {
            var handlers = Changed;
            if (handlers == null) return;
            foreach (Action handler in handlers.GetInvocationList())
            {
                // 订阅方抛异常不能连带后面的订阅方全不执行（界面会有一半停在旧配色上）
                try { handler(); } catch { }
            }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;   // Win10 1809~1903 上是 19

        /// <summary>
        /// 标题栏明暗：DWM 管的非客户区，WPF 也画不到，只能逐个窗口设属性。
        /// 新建窗口在 SourceInitialized 里补一次，切皮肤时扫一遍已打开的窗口。
        /// </summary>
        public static void ApplyCaptions()
        {
            var app = Application.Current;
            if (app == null) return;
            foreach (Window w in app.Windows)
                if (new WindowInteropHelper(w).Handle != IntPtr.Zero) SetCaption(w);
        }

        public static void ApplyCaption(Window w)
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd != IntPtr.Zero) SetCaption(hwnd, Dark ? 1 : 0);
        }

        private static void SetCaption(Window w)
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd != IntPtr.Zero) SetCaption(hwnd, Dark ? 1 : 0);
        }

        private static void SetCaption(IntPtr hwnd, int on)
        {
            // 老运行库不认 20，退回 19；两个都失败就当系统默认，不影响客户区配色
            if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));
        }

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

        /// <summary>
        /// 语义单元格底色（改过的浅红、重复的浅黄等）：
        /// 浅色模式直接用淡彩；深色模式把它压向表面色，否则浅底配浅字会读不出来。
        /// </summary>
        public static Color CellTint(Color pastel) => Dark ? Mix(pastel, P.Surface, 0.66) : pastel;

        /// <summary>语义前景色（错误红/警告橙/成功绿）：深色模式提亮，保持和底色的对比。</summary>
        public static Color Signal(Color c) => Dark ? Mix(c, Colors.White, 0.45) : c;

        private static UiTheme Build(UiSkin skin, bool dark)
        {
            if (skin == UiSkin.Dense)
            {
                return dark
                    ? new UiTheme
                    {
                        Window = C("1D1F22"), Chrome = C("23262A"), Surface = C("212428"),
                        Border = C("35393F"), Divider = C("2B2F34"), Header = C("262A2F"),
                        Text = C("DCE0E5"), Muted = C("8B929B"), Accent = C("5B8DD0"),
                        AccentText = Colors.White, Selection = C("2C3F5A"), Hover = C("2F343A"), Zebra = C("232629"),
                        GridLine = C("2E3238"), RowHead = C("232629"), Link = C("7FB0E8"), Mark = C("E08366"),
                        Danger = C("F0796B"),
                        RowHeight = 22, ButtonHeight = 24, Radius = 3, CellPadX = 5, FontSizePx = 12,
                    }
                    : new UiTheme
                    {
                        Window = C("F2F3F5"), Chrome = C("E9EBEF"), Surface = C("FFFFFF"),
                        Border = C("D2D6DC"), Divider = C("E4E7EB"), Header = C("EEF0F3"),
                        Text = C("1B1D21"), Muted = C("5F666E"), Accent = C("3A6EA5"),
                        AccentText = Colors.White, Selection = C("D9E6F5"), Hover = C("DDE1E6"), Zebra = C("F8F9FB"),
                        GridLine = C("E7E9ED"), RowHead = C("F2F3F5"), Link = C("2A5FA8"), Mark = C("B4442B"),
                        Danger = C("B03A2E"),
                        RowHeight = 22, ButtonHeight = 24, Radius = 3, CellPadX = 5, FontSizePx = 12,
                    };
            }

            // Nord：官方 Polar Night（深）/ Snow Storm（浅）色板
            if (skin == UiSkin.Nord)
            {
                return dark
                    ? new UiTheme
                    {
                        Window = C("2E3440"), Chrome = C("3B4252"), Surface = C("434C5E"),
                        Border = C("4C566A"), Divider = C("404859"), Header = C("505A6E"),
                        Text = C("ECEFF4"), Muted = C("929CAD"), Accent = C("5E81AC"),
                        AccentText = Colors.White, Selection = C("4A5B78"), Hover = C("4A5364"), Zebra = C("3E4553"),
                        GridLine = C("485162"), RowHead = C("404857"), Link = C("88C0D0"), Mark = C("D08770"),
                        Danger = C("BF616A"),
                        RowHeight = 24, ButtonHeight = 26, Radius = 4, CellPadX = 6, FontSizePx = 12,
                    }
                    : new UiTheme
                    {
                        Window = C("ECEFF4"), Chrome = C("E5E9F0"), Surface = C("FFFFFF"),
                        Border = C("C8D0DD"), Divider = C("D8DEE9"), Header = C("DFE5EE"),
                        Text = C("2E3440"), Muted = C("616E82"), Accent = C("5E81AC"),
                        AccentText = Colors.White, Selection = C("CFDAE8"), Hover = C("E0E6EF"), Zebra = C("F4F6FA"),
                        GridLine = C("E0E5EE"), RowHead = C("EFF2F7"), Link = C("4C74A0"), Mark = C("D08770"),
                        Danger = C("BF616A"),
                        RowHeight = 24, ButtonHeight = 26, Radius = 4, CellPadX = 6, FontSizePx = 12,
                    };
            }

            // Solarized：官方 base03~base3 暖青/米黄色板，低对比护眼是它的设计本意
            if (skin == UiSkin.Solarized)
            {
                return dark
                    ? new UiTheme
                    {
                        Window = C("002B36"), Chrome = C("073642"), Surface = C("04313D"),
                        Border = C("274C56"), Divider = C("0A3E4A"), Header = C("0B4250"),
                        Text = C("93A1A1"), Muted = C("839496"), Accent = C("268BD2"),
                        AccentText = Colors.White, Selection = C("104F6D"), Hover = C("0A4050"), Zebra = C("03303C"),
                        GridLine = C("0D4452"), RowHead = C("053541"), Link = C("2AA198"), Mark = C("B58900"),
                        Danger = C("DC322F"),
                        RowHeight = 24, ButtonHeight = 26, Radius = 4, CellPadX = 6, FontSizePx = 12,
                    }
                    : new UiTheme
                    {
                        Window = C("FDF6E3"), Chrome = C("EEE8D5"), Surface = C("FFFBF0"),
                        Border = C("D8D0B8"), Divider = C("E9E2CB"), Header = C("E7E0C8"),
                        Text = C("586E75"), Muted = C("657B83"), Accent = C("268BD2"),
                        AccentText = Colors.White, Selection = C("E4DCC2"), Hover = C("EAE3CC"), Zebra = C("F7F0DC"),
                        GridLine = C("E6DFC8"), RowHead = C("F5EED8"), Link = C("1E78BE"), Mark = C("CB4B16"),
                        Danger = C("DC322F"),
                        RowHeight = 24, ButtonHeight = 26, Radius = 4, CellPadX = 6, FontSizePx = 12,
                    };
            }

            // Gruvbox：官方 retro 暖棕/米黄色板
            if (skin == UiSkin.Gruvbox)
            {
                return dark
                    ? new UiTheme
                    {
                        Window = C("282828"), Chrome = C("32302F"), Surface = C("3C3836"),
                        Border = C("504945"), Divider = C("4A4440"), Header = C("45403D"),
                        Text = C("EBDBB2"), Muted = C("A89984"), Accent = C("D65D0E"),
                        AccentText = Colors.White, Selection = C("4E463C"), Hover = C("423D3A"), Zebra = C("353230"),
                        GridLine = C("44403C"), RowHead = C("383432"), Link = C("83A598"), Mark = C("FABD2F"),
                        Danger = C("FB4934"),
                        RowHeight = 24, ButtonHeight = 26, Radius = 4, CellPadX = 6, FontSizePx = 12,
                    }
                    : new UiTheme
                    {
                        Window = C("F9F5D7"), Chrome = C("F2E5BC"), Surface = C("FBF1C7"),
                        Border = C("D5C4A1"), Divider = C("E8DAB0"), Header = C("EBDBB2"),
                        Text = C("3C3836"), Muted = C("7C6F64"), Accent = C("AF3A03"),
                        AccentText = Colors.White, Selection = C("E5D5A5"), Hover = C("F0E2B6"), Zebra = C("F5EDC0"),
                        GridLine = C("E6D9AE"), RowHead = C("F6EFC8"), Link = C("076678"), Mark = C("B57614"),
                        Danger = C("9D0006"),
                        RowHeight = 24, ButtonHeight = 26, Radius = 4, CellPadX = 6, FontSizePx = 12,
                    };
            }

            // Dracula：官方深色色板 + Alucard 浅色变体；Accent 用加深的紫（官方 #BD93F9 太亮，白字读不出）
            if (skin == UiSkin.Dracula)
            {
                return dark
                    ? new UiTheme
                    {
                        Window = C("191A21"), Chrome = C("21222C"), Surface = C("282A36"),
                        Border = C("3E4152"), Divider = C("353849"), Header = C("343746"),
                        Text = C("F8F8F2"), Muted = C("818EB6"), Accent = C("8A63D2"),
                        AccentText = Colors.White, Selection = C("44475A"), Hover = C("3A3D4E"), Zebra = C("2C2E3B"),
                        GridLine = C("383B4A"), RowHead = C("262834"), Link = C("8BE9FD"), Mark = C("FFB86C"),
                        Danger = C("FF5555"),
                        RowHeight = 24, ButtonHeight = 26, Radius = 4, CellPadX = 6, FontSizePx = 12,
                    }
                    : new UiTheme
                    {
                        Window = C("F7F2E0"), Chrome = C("F0EAD4"), Surface = C("FFFBEB"),
                        Border = C("D8D2BC"), Divider = C("E5DFC9"), Header = C("ECE7D5"),
                        Text = C("1F1F1F"), Muted = C("635D97"), Accent = C("644AC9"),
                        AccentText = Colors.White, Selection = C("CFCFDE"), Hover = C("EDE7D1"), Zebra = C("FAF6E6"),
                        GridLine = C("E8E2CC"), RowHead = C("F8F4E2"), Link = C("036A96"), Mark = C("A34D14"),
                        Danger = C("CB3A2A"),
                        RowHeight = 24, ButtonHeight = 26, Radius = 4, CellPadX = 6, FontSizePx = 12,
                    };
            }

            // 薄荷绿：自定义清新青绿，浅色薄荷白底 / 深色深茶绿底
            if (skin == UiSkin.Mint)
            {
                return dark
                    ? new UiTheme
                    {
                        Window = C("14201C"), Chrome = C("1A2924"), Surface = C("1E302A"),
                        Border = C("2E4A40"), Divider = C("253C35"), Header = C("28423A"),
                        Text = C("DFF2EA"), Muted = C("8FB5A8"), Accent = C("35A882"),
                        AccentText = Colors.White, Selection = C("2C5245"), Hover = C("264038"), Zebra = C("1B2C26"),
                        GridLine = C("2A453D"), RowHead = C("1D2F28"), Link = C("6FDDB4"), Mark = C("F0A868"),
                        Danger = C("FF7B6B"),
                        RowHeight = 24, ButtonHeight = 26, Radius = 4, CellPadX = 6, FontSizePx = 12,
                    }
                    : new UiTheme
                    {
                        Window = C("EFF7F4"), Chrome = C("E2F0EA"), Surface = C("FFFFFF"),
                        Border = C("C2DED4"), Divider = C("DCEEE7"), Header = C("E6F3EE"),
                        Text = C("1E4D40"), Muted = C("5E8A7C"), Accent = C("2E9E7B"),
                        AccentText = Colors.White, Selection = C("D5EEE4"), Hover = C("E0F1EA"), Zebra = C("F4FAF7"),
                        GridLine = C("DEEFE8"), RowHead = C("EDF7F3"), Link = C("1F7A5E"), Mark = C("E08A3C"),
                        Danger = C("C44536"),
                        RowHeight = 24, ButtonHeight = 26, Radius = 4, CellPadX = 6, FontSizePx = 12,
                    };
            }

            // 淑女粉：自定义柔和玫瑰粉，浅色腮红底 / 深色深梅紫底
            if (skin == UiSkin.Rose)
            {
                return dark
                    ? new UiTheme
                    {
                        Window = C("201419"), Chrome = C("2A1B22"), Surface = C("302028"),
                        Border = C("4A333D"), Divider = C("38252E"), Header = C("402B35"),
                        Text = C("F5E3E9"), Muted = C("B98E9D"), Accent = C("CC6288"),
                        AccentText = Colors.White, Selection = C("543247"), Hover = C("3A2731"), Zebra = C("2B1C24"),
                        GridLine = C("3E2A34"), RowHead = C("2D1E26"), Link = C("F0A0BC"), Mark = C("F0A868"),
                        Danger = C("FF7B8E"),
                        RowHeight = 24, ButtonHeight = 26, Radius = 4, CellPadX = 6, FontSizePx = 12,
                    }
                    : new UiTheme
                    {
                        Window = C("FBF2F4"), Chrome = C("F6E4E8"), Surface = C("FFFFFF"),
                        Border = C("E8C9D1"), Divider = C("F2DDE2"), Header = C("F7E7EB"),
                        Text = C("5C2A3A"), Muted = C("A06B7C"), Accent = C("C2557E"),
                        AccentText = Colors.White, Selection = C("F5DCE3"), Hover = C("F8E6EB"), Zebra = C("FCF5F7"),
                        GridLine = C("F0DCE1"), RowHead = C("F9EEF1"), Link = C("A84466"), Mark = C("D9822B"),
                        Danger = C("C43C50"),
                        RowHeight = 24, ButtonHeight = 26, Radius = 4, CellPadX = 6, FontSizePx = 12,
                    };
            }

            return dark
                ? new UiTheme
                {
                    Window = C("161A20"), Chrome = C("1C222A"), Surface = C("1F2630"),
                    Border = C("2E3947"), Divider = C("263041"), Header = C("232C38"),
                    Text = C("E3EEF9"), Muted = C("92A6BC"), Accent = C("4E9BE8"),
                    AccentText = Colors.White, Selection = C("23384F"), Hover = C("2A3543"), Zebra = C("1D232C"),
                    GridLine = C("28313C"), RowHead = C("1D232C"), Link = C("7FC0F5"), Mark = C("F0A070"),
                    Danger = C("FF6B6B"),
                    RowHeight = 24, ButtonHeight = 26, Radius = 4, CellPadX = 6, FontSizePx = 12,
                }
                : new UiTheme
                {
                    Window = C("F1F7FC"), Chrome = C("E7F2FA"), Surface = C("FFFFFF"),
                    Border = C("C3DCEF"), Divider = C("DCEBF7"), Header = C("EAF4FC"),
                    Text = C("143C64"), Muted = C("5A82AA"), Accent = C("2E8BE0"),
                    AccentText = Colors.White, Selection = C("D8ECFB"), Hover = C("E3EFF9"), Zebra = C("F7FBFE"),
                    GridLine = C("E2EFF8"), RowHead = C("EFF6FC"), Link = C("1565C0"), Mark = C("E07B39"),
                    Danger = C("C43C31"),
                    RowHeight = 24, ButtonHeight = 26, Radius = 4, CellPadX = 6, FontSizePx = 12,
                };
        }

        /// <summary>
        /// 选中行/选中块的文字色。不能直接用 Text：Solarized 的正文偏灰，压在同一皮肤的选中底上
        /// 只有 3.3~3.9:1；更不能沿用 AccentText。所以深色选中底配白字、浅色选中底用加深的正文色。
        /// </summary>
        internal static Color SelectionTextFor(Color selection, Color text)
            => IsDark(selection) ? Colors.White : Mix(text, Colors.Black, 0.2);

    }
}
