using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace wxd.files.winforms;

/// <summary>背景图铺放方式（与 WinForms AppBackground 枚举值一致）</summary>
internal enum WallpaperLayout
{
    Fill = 0,     // 等比填满（裁边）
    Fit = 1,      // 等比适应（留边）
    Stretch = 2,  // 拉伸铺满（变形）
    Center = 3,   // 原始尺寸居中
    Tile = 4,     // 原始尺寸平铺
}

/// <summary>
/// WPF 版背景图服务（对齐 WinForms AppBackground）：原图 base64 缓存到 .wxd-work/background.b64，
/// 按窗口尺寸合成「主题底色 + 不透明度图片」，挂到 Wallpaper 窗口背景；
/// 挂接窗口同时把主题色令牌改成半透明 Veil，让窗格/工具条透出壁纸。
/// </summary>
internal static class AppBackground
{
    private const string EnabledKey = "BackgroundImageEnabled";
    private const string LayoutKey = "BackgroundImageLayout";
    private const string OpacityKey = "BackgroundImageOpacity";
    private const string NameKey = "BackgroundImageName";
    private const string CacheFileName = "background.b64";
    private const long MaxImageBytes = 40L * 1024 * 1024;

    private const float CardAlphaMax = 0.92f;
    private const float CardAlphaMin = 0.74f;
    private const float GutterAlphaMax = 0.90f;
    private const float GutterAlphaMin = 0.74f;
    private const float TopBarAlphaMax = 0.90f;
    private const float TopBarAlphaMin = 0.80f;
    private const float StripAlphaMin = 0.88f;
    private const float StripAlphaMax = 0.97f;
    private const double StripContrastFloor = 3.0;

    private static bool _initialized;
    private static BitmapSource? _source;
    private static readonly Dictionary<(int W, int H, string Stamp), BitmapSource> _composites = new();
    private static readonly List<(int W, int H, string Stamp)> _compositeOrder = new();
    private const int MaxComposites = 6;
    private static int _sourceVersion;
    private static readonly Dictionary<(uint Tint, uint Muted, float Min, float Max), float> _alphaCache = new();

    /// <summary>背景图相关设置变化后通知窗体重绘</summary>
    public static event Action? Changed;

    public static bool Enabled { get; private set; }
    public static WallpaperLayout Layout { get; private set; } = WallpaperLayout.Fill;
    public static int Opacity { get; private set; } = 70;
    public static string ImageName { get; private set; } = "";
    // 不透明度 0 等同于关闭
    public static bool IsActive => Enabled && _source != null && Opacity > 0;
    public static bool HasImage => ImageName.Length > 0 || _source != null;

    /// <summary>背景状态戳：铺放/不透明度/图片/主题变化时改变</summary>
    public static string StateStamp => $"{Enabled}|{(int)Layout}|{Opacity}|{_sourceVersion}";

    /// <summary>启动时调用：读取设置与 base64 缓存，缺失/损坏时静默关闭背景图。</summary>
    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        Enabled = CsvSettings.GetStringValue(EnabledKey, "false") == "true";
        int layout = int.TryParse(CsvSettings.GetStringValue(LayoutKey, "0"), out var l) ? l : 0;
        Layout = (WallpaperLayout)Math.Clamp(layout, 0, 4);
        Opacity = int.TryParse(CsvSettings.GetStringValue(OpacityKey, "70"), out var o) ? Math.Clamp(o, 0, 100) : 70;
        ImageName = CsvSettings.GetStringValue(NameKey, "");

        if (Enabled)
        {
            if (!TryLoadCache()) Enabled = false;
        }

        Theme.Changed += OnThemeChanged;
    }

    /// <summary>选一张图并写入缓存；返回 null 表示成功，否则是给用户看的错误信息</summary>
    public static string? TrySetImage(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return "文件不存在";
            if (info.Length > MaxImageBytes) return "图片超过 40MB，请先压缩";

            var bytes = File.ReadAllBytes(path);
            var image = Decode(bytes);
            if (image == null) return "无法识别的图片格式";

            SaveCached(bytes);
            _source = image;
            _sourceVersion++;
            Enabled = true;
            ImageName = info.Name;
            CsvSettings.SetStringValue(NameKey, ImageName);
            CsvSettings.SetStringValue(EnabledKey, "true");
            InvalidateComposite();
            Changed?.Invoke();
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public static void SetEnabled(bool enabled)
    {
        if (!enabled && !Enabled) return;
        // 关闭状态下重启过的话 _source 还没解码：现场从 base64 缓存加载，缓存丢了才拒绝
        if (enabled && _source == null && !TryLoadCache()) return;
        Enabled = enabled;
        CsvSettings.SetStringValue(EnabledKey, enabled ? "true" : "false");
        InvalidateComposite();
        Changed?.Invoke();
    }

    private static bool TryLoadCache()
    {
        var bytes = LoadCached();
        if (bytes == null) return false;
        _source = Decode(bytes);
        if (_source == null) return false;
        _sourceVersion++;
        return true;
    }

    public static void SetLayout(WallpaperLayout layout)
    {
        if (Layout == layout) return;
        Layout = layout;
        CsvSettings.SetStringValue(LayoutKey, ((int)layout).ToString());
        InvalidateComposite();
        Changed?.Invoke();
    }

    public static void SetOpacity(int opacity)
    {
        opacity = Math.Clamp(opacity, 0, 100);
        if (Opacity == opacity) return;
        Opacity = opacity;
        CsvSettings.SetStringValue(OpacityKey, opacity.ToString());
        InvalidateComposite();
        Changed?.Invoke();
    }

    /// <summary>移除背景图：清缓存文件和设置</summary>
    public static void Clear()
    {
        _source = null;
        _sourceVersion++;
        Enabled = false;
        ImageName = "";
        CsvSettings.SetStringValue(EnabledKey, "false");
        CsvSettings.SetStringValue(NameKey, "");
        try { File.Delete(CachePath); } catch { }
        InvalidateComposite();
        Changed?.Invoke();
    }

    /// <summary>确保缓存图已解码（设置页预览/启用前调用）；返回是否有图可用</summary>
    public static bool EnsureImageLoaded()
    {
        if (_source != null) return true;
        return HasImage && TryLoadCache();
    }

    /// <summary>
    /// 给设置页的预览：按当前铺放方式把图片合成到主题底色上，不叠不透明度/遮罩，让用户看清选的是什么图。无图返回 null。
    /// </summary>
    public static BitmapSource? RenderPreview(int width, int height)
    {
        if (width <= 0 || height <= 0) return null;
        if (!EnsureImageLoaded()) return null;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Theme.P.Window), null, new Rect(0, 0, width, height));
            DrawLayout(dc, _source!, width, height);
        }
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    // ==================== 透明度底线（对齐 WinForms AppBackground） ====================

    public static Color Veil(Color tint, float alpha)
        => Color.FromArgb((byte)Math.Clamp((int)Math.Round(alpha * 255), 0, 255), tint.R, tint.G, tint.B);

    public static float StripAlphaFor(Color tint) => GlassAlphaFor(tint, StripAlphaMin, StripAlphaMax);
    public static float CardAlphaFor(Color tint) => GlassAlphaFor(tint, CardAlphaMin, CardAlphaMax);
    public static float GutterAlphaFor(Color tint) => GlassAlphaFor(tint, GutterAlphaMin, GutterAlphaMax);
    public static float TopBarAlphaFor(Color tint) => GlassAlphaFor(tint, TopBarAlphaMin, TopBarAlphaMax);

    private static uint ArgbKey(Color c) => ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;

    private static float GlassAlphaFor(Color tint, float min, float max)
    {
        var muted = Theme.P.Muted;
        var key = (ArgbKey(tint), ArgbKey(muted), min, max);
        if (_alphaCache.TryGetValue(key, out var cached)) return cached;

        float alpha = max;
        for (float a = min; a <= max + 0.0001f; a += 0.005f)
        {
            if (WorstContrastOnTint(muted, tint, a) >= StripContrastFloor)
            {
                alpha = a;
                break;
            }
        }
        _alphaCache[key] = alpha;
        return alpha;
    }

    internal static double WorstContrastOnTint(Color text, Color tint, float alpha)
    {
        int own = Math.Clamp((int)Math.Round(alpha * 255), 0, 255);
        int under = 255 - own;
        double worst = double.MaxValue;
        for (int i = 0; i < 2; i++)
        {
            int wall = i == 0 ? 0 : 255;
            var bg = Color.FromRgb(
                (byte)((tint.R * own + wall * under + 127) / 255),
                (byte)((tint.G * own + wall * under + 127) / 255),
                (byte)((tint.B * own + wall * under + 127) / 255));
            worst = Math.Min(worst, ContrastRatio(text, bg));
        }
        return worst;
    }

    private static double ContrastRatio(Color fg, Color bg)
    {
        static double Channel(int v)
        {
            double s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        double a = 0.2126 * Channel(fg.R) + 0.7152 * Channel(fg.G) + 0.0722 * Channel(fg.B);
        double b = 0.2126 * Channel(bg.R) + 0.7152 * Channel(bg.G) + 0.0722 * Channel(bg.B);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static void OnThemeChanged()
    {
        InvalidateComposite();
        Changed?.Invoke();
    }

    private static void InvalidateComposite()
    {
        _composites.Clear();
        _compositeOrder.Clear();
    }

    // ==================== 合成与布局 ====================

    private static BitmapSource? GetComposite(int width, int height)
    {
        if (_source == null || width <= 0 || height <= 0) return null;

        var key = (width, height, $"{Layout}|{Opacity}|{ArgbKey(Theme.P.Window)}|{_sourceVersion}");
        if (_composites.TryGetValue(key, out var cached))
        {
            _compositeOrder.Remove(key);
            _compositeOrder.Add(key);
            return cached;
        }

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Theme.P.Window), null, new Rect(0, 0, width, height));
            float alpha = Opacity / 100f;
            if (alpha > 0.001f)
            {
                dc.PushOpacity(alpha);
                DrawLayout(dc, _source!, width, height);
                dc.Pop();
            }
        }
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();

        _composites[key] = rtb;
        _compositeOrder.Add(key);
        while (_compositeOrder.Count > MaxComposites)
        {
            var oldest = _compositeOrder[0];
            _compositeOrder.RemoveAt(0);
            _composites.Remove(oldest);
        }
        return rtb;
    }

    private static void DrawLayout(DrawingContext dc, BitmapSource img, double w, double h)
    {
        double iw = img.PixelWidth, ih = img.PixelHeight;
        if (iw <= 0 || ih <= 0) return;

        switch (Layout)
        {
            case WallpaperLayout.Stretch:
                dc.DrawImage(img, new Rect(0, 0, w, h));
                return;

            case WallpaperLayout.Center:
                dc.DrawImage(img, new Rect((w - iw) / 2d, (h - ih) / 2d, iw, ih));
                return;

            case WallpaperLayout.Tile:
            {
                for (double y = 0; y < h; y += ih)
                    for (double x = 0; x < w; x += iw)
                        dc.DrawImage(img, new Rect(x, y, iw, ih));
                return;
            }

            case WallpaperLayout.Fit:
            {
                double scale = Math.Min(w / iw, h / ih);
                double dw = iw * scale, dh = ih * scale;
                dc.DrawImage(img, new Rect((w - dw) / 2d, (h - dh) / 2d, dw, dh));
                return;
            }

            default: // Fill
            {
                double scale = Math.Max(w / iw, h / ih);
                double dw = iw * scale, dh = ih * scale;
                dc.DrawImage(img, new Rect((w - dw) / 2d, (h - dh) / 2d, dw, dh));
                return;
            }
        }
    }

    private static string CachePath
        => Path.Combine(AppContext.BaseDirectory, ".wxd-work", CacheFileName);

    private static byte[]? LoadCached()
    {
        try
        {
            var path = CachePath;
            if (!File.Exists(path)) return null;
            return Convert.FromBase64String(File.ReadAllText(path));
        }
        catch
        {
            return null;
        }
    }

    private static void SaveCached(byte[] bytes)
    {
        try
        {
            var path = CachePath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            AtomicFileWriter.TryWriteAllText(path, Convert.ToBase64String(bytes));
        }
        catch
        {
            // 缓存写失败不影响本次使用，只是重启后可能丢背景图
        }
    }

    private static BitmapSource? Decode(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp.PixelWidth > 0 && bmp.PixelHeight > 0 ? bmp : null;
        }
        catch
        {
            return null;
        }
    }

    // ==================== 窗口挂接（WPF 版 WallpaperForm） ====================

    private sealed class WindowBinding
    {
        public Window Window = null!;
        public bool Active;
        public readonly HashSet<string> Keys = new();
    }

    private static readonly List<WindowBinding> _bindings = new();

    /// <summary>
    /// 挂接到窗口：启用背景图时窗口底色铺整窗壁纸，并把窗口作用域内 Tk.Surface/Chrome/Header 等令牌换成半透明 Veil；
    /// 关闭时恢复主题默认。换肤/换图/改铺放/改透明度/改尺寸都会自动刷新。
    /// </summary>
    public static void AttachWindow(Window window)
    {
        var binding = new WindowBinding { Window = window, Active = IsActive && Theme.Skin != UiSkin.Solid };
        _bindings.Add(binding);
        Action onChanged = () => UpdateWindow(binding);
        window.SizeChanged += (_, _) => UpdateWindow(binding);
        window.Loaded += (_, _) => UpdateWindow(binding);
        window.Closed += (_, _) =>
        {
            Changed -= onChanged;
            _bindings.Remove(binding);
        };
        Changed += onChanged;
        UpdateWindow(binding);
    }

    private static void UpdateWindow(WindowBinding b)
    {
        var w = b.Window;
        if (w.Dispatcher != null && !w.Dispatcher.CheckAccess())
        {
            try { w.Dispatcher.BeginInvoke(new Action(() => UpdateWindow(b))); } catch { }
            return;
        }

        // 纯色皮肤要求整窗纯白/纯黑，不叠壁纸；壁纸设置保留，切回其它皮肤时恢复
        bool apply = IsActive && Theme.Skin != UiSkin.Solid;
        if (!apply)
        {
            if (b.Active)
            {
                w.ClearValue(Control.BackgroundProperty);
                foreach (var key in b.Keys) w.Resources.Remove(key);
                b.Keys.Clear();
                b.Active = false;
            }
            return;
        }

        double pw = w.Content is FrameworkElement fe && fe.ActualWidth > 0 ? fe.ActualWidth : w.ActualWidth;
        double ph = w.Content is FrameworkElement fe2 && fe2.ActualHeight > 0 ? fe2.ActualHeight : w.ActualHeight;
        int iw = Math.Max(1, (int)Math.Ceiling(pw));
        int ih = Math.Max(1, (int)Math.Ceiling(ph));
        var composite = GetComposite(iw, ih);
        if (composite == null) return;

        var brush = new ImageBrush(composite) { Stretch = Stretch.Fill };
        brush.Freeze();
        w.Background = brush;

        var p = Theme.P;
        // 不透明度 = 背景透出的强弱：100% 时面板大幅透出壁纸（veil 压到下限），
        // 越低面板越不透明、壁纸越淡（下限线性回升到可读对比度底线）
        float o = Math.Clamp(Opacity / 100f, 0f, 1f);
        float Mod(float baseAlpha, float floor) => floor + (baseAlpha - floor) * (1f - o);
        SetVeil(b, "Tk.Window", Veil(p.Window, Mod(GutterAlphaFor(p.Window), 0.30f)));
        SetVeil(b, "Tk.Chrome", Veil(p.Chrome, Mod(StripAlphaFor(p.Chrome), 0.42f)));
        SetVeil(b, "Tk.Divider", Veil(p.Divider, Mod(StripAlphaFor(p.Divider), 0.42f)));
        SetVeil(b, "Tk.Surface", Veil(p.Surface, Mod(CardAlphaFor(p.Surface), 0.32f)));
        SetVeil(b, "Tk.Header", Veil(p.Header, Mod(CardAlphaFor(p.Surface), 0.38f)));
        SetVeil(b, "Tk.RowHead", Veil(p.RowHead, Mod(CardAlphaFor(p.RowHead), 0.38f)));
        // Zebra 画在已 veiled 的列表底色之上，低透明度罩色即可保持斑马纹差异
        SetVeil(b, "Tk.Zebra", Veil(p.Zebra, 0.10f + 0.12f * o));
        // 列表/表格内容底：保持 WinForms StyleGrid/LineListView 同档可读性（CardAlphaFor），不随穿透地板降得太低
        SetVeil(b, "Tk.DataSurface", Veil(p.Surface, CardAlphaFor(p.Surface)));
        SetVeil(b, "Tk.DataZebra", Veil(p.Zebra, 0.45f));
        SetVeil(b, "Tk.DataHeader", Veil(p.Header, CardAlphaFor(p.Surface)));
        SetVeil(b, "Tk.DataRowHead", Veil(p.RowHead, CardAlphaFor(p.RowHead)));
        b.Active = true;
    }

    private static void SetVeil(WindowBinding b, string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        b.Window.Resources[key] = brush;
        b.Keys.Add(key);
    }
}
