using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace wxd.files.winforms;

/// <summary>背景图铺放方式</summary>
internal enum WallpaperLayout
{
    Fill = 0,     // 等比填满（裁边）
    Fit = 1,      // 等比适应（留边）
    Stretch = 2,  // 拉伸铺满（变形）
    Center = 3,   // 原始尺寸居中
    Tile = 4,     // 原始尺寸平铺
}

/// <summary>
/// 主窗体背景图服务：原图以 base64 缓存到 .wxd-work/background.b64，
/// 原文件删除后仍可恢复。按窗口尺寸预合成「主题底色 + 透明度图」一张位图，
/// 各玻璃面板取自己区域的切片绘制，保证整窗是一张连续壁纸。
/// 透明度只作用在图片上，界面文字与列表内容保持原有对比度。
/// </summary>
internal static class AppBackground
{
    private const string EnabledKey = "BackgroundImageEnabled";
    private const string LayoutKey = "BackgroundImageLayout";
    private const string OpacityKey = "BackgroundImageOpacity";
    private const string NameKey = "BackgroundImageName";
    private const string CacheFileName = "background.b64";
    private const long MaxImageBytes = 40L * 1024 * 1024;

    // 玻璃面片（卡片/留白/顶栏）的底色不透明度按主题求值：Muted 文字压在
    // 「tint 按 alpha 盖住纯黑/纯白壁纸」上不低于 3:1（底线同工具条），只是下限更低。
    // 浅色主题 Surface 近白，固定 0.92 只透出 ~8% 壁纸、肉眼几乎看不到；
    // 放开下限后浅色主题一般落到 0.74~0.85，深色主题由对比度自然落点（约 0.84~0.92）。
    private const float CardAlphaMax = 0.92f;    // 窗格卡片底
    private const float CardAlphaMin = 0.74f;
    private const float GutterAlphaMax = 0.90f;  // 窗格之间的留白
    private const float GutterAlphaMin = 0.74f;
    private const float TopBarAlphaMax = 0.90f;  // 顶栏
    private const float TopBarAlphaMin = 0.80f;

    // 工具条/页签条的不透明度按主题求值，范围与可读底线见 StripAlphaFor
    private const float StripAlphaMin = 0.88f;
    private const float StripAlphaMax = 0.97f;
    private const double StripContrastFloor = 3.0;

    private static bool _initialized;
    private static Image? _source;
    // 多窗口共用：每个窗体尺寸一张合成图，超过上限淘汰最久未用的，避免主窗/阅读器来回切时反复重采样
    private static readonly Dictionary<(Size Size, string Stamp), Bitmap> _composites = new();
    private static readonly List<(Size Size, string Stamp)> _compositeOrder = new();
    private const int MaxComposites = 6;
    private static int _sourceVersion;
    private static readonly Dictionary<(uint Tint, uint Muted, float Min, float Max), float> _alphaCache = new();

    /// <summary>背景图相关设置变化后通知窗体重绘</summary>
    public static event Action? Changed;

    public static bool Enabled { get; private set; }
    public static WallpaperLayout Layout { get; private set; } = WallpaperLayout.Fill;
    public static int Opacity { get; private set; } = 70;
    public static string ImageName { get; private set; } = "";
    // 不透明度 0 等同于关闭：否则玻璃面板仍会透出主题底色的微小色差
    public static bool IsActive => Enabled && _source != null && Opacity > 0;
    // 只要有图（含已缓存未启用）就算有：设置页的开关/预览以它为准，
    // 否则关掉背景重启后 _source 还是 null，开关会被禁用、永远开不回来
    public static bool HasImage => ImageName.Length > 0 || _source != null;

    /// <summary>背景状态戳：铺放/不透明度/图片/主题变化时改变，控件可据此判断缓存位图失效</summary>
    public static string StateStamp => $"{Enabled}|{(int)Layout}|{Opacity}|{_sourceVersion}";

    /// <summary>启动时调用：读取设置与 base64 缓存。缓存缺失/损坏时静默关闭背景图。</summary>
    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        Enabled = CsvSettings.GetStringValue(EnabledKey, "false") == "true";
        int layout = int.TryParse(CsvSettings.GetStringValue(LayoutKey, "0"), out var l) ? l : 0;
        Layout = (WallpaperLayout)Math.Clamp(layout, 0, 4);
        Opacity = int.TryParse(CsvSettings.GetStringValue(OpacityKey, "70"), out var o) ? Math.Clamp(o, 0, 100) : 70;
        ImageName = CsvSettings.GetStringValue(NameKey, "");

        // 只在启用时才解码缓存：关着的时候留给 SetEnabled 现场加载，省一次大图解码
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
            _source?.Dispose();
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

    /// <summary>从 base64 缓存解码原图到 _source；缓存缺失/损坏返回 false</summary>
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
        _source?.Dispose();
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

    /// <summary>把整窗背景位图中控件所在区域的切片画到 g 上；背景图未启用返回 false</summary>
    public static bool PaintSlice(Control control, Graphics g)
    {
        if (!IsActive) return false;
        var form = control.FindForm();
        if (form == null || !form.IsHandleCreated) return false;

        var composite = GetComposite(form.ClientSize);
        if (composite == null) return false;

        Point inForm;
        if (ReferenceEquals(control, form))
        {
            inForm = Point.Empty;
        }
        else
        {
            try { inForm = form.PointToClient(control.PointToScreen(Point.Empty)); }
            catch { return false; }
        }

        g.DrawImageUnscaled(composite, -inForm.X, -inForm.Y);
        return true;
    }

    /// <summary>给底色加上玻璃透明度</summary>
    public static Color Veil(Color tint, float alpha)
        => Color.FromArgb(Math.Clamp((int)Math.Round(alpha * 255), 0, 255), tint.R, tint.G, tint.B);

    /// <summary>
    /// 在 rect 区域内画「壁纸切片 + tint 遮罩」，供自绘的条带/边角复用；
    /// 启用背景图并画成功返回 true，调用方未启用时退回自己的实色填充。
    /// </summary>
    public static bool FillGlass(Control control, Graphics g, Rectangle rect, Color tint, float alpha)
    {
        if (!IsActive || rect.Width <= 0 || rect.Height <= 0) return false;

        var state = g.Save();
        try
        {
            g.SetClip(rect, CombineMode.Intersect);
            if (!PaintSlice(control, g)) return false;
            using var veil = new SolidBrush(Veil(tint, alpha));
            g.FillRectangle(veil, rect);
            return true;
        }
        finally
        {
            g.Restore(state);
        }
    }

    /// <summary>确保缓存图已解码（设置页预览/启用前调用）；返回是否有图可用</summary>
    public static bool EnsureImageLoaded()
    {
        if (_source != null) return true;
        return HasImage && TryLoadCache();
    }

    /// <summary>
    /// 给设置页的预览：按当前铺放方式把图片合成到主题底色上，不叠玻璃遮罩，
    /// 让用户看清选的是什么图。无图返回 null。
    /// </summary>
    public static Bitmap? RenderPreview(int width, int height)
    {
        if (width <= 0 || height <= 0) return null;
        if (!EnsureImageLoaded()) return null;
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Theme.P.Window);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            DrawLayout(g, _source, new Size(width, height));
        }
        return bmp;
    }

    /// <summary>
    /// 工具条/页签条的底色不透明度：说明文字（Muted，8pt）压在条上，
    /// 壁纸透进来后（按纯黑/纯白最坏像素算）对比度不能低于 3:1。
    /// 浅色主题的 Muted 与底色本就接近，只能把条子加实一点来保住可读性。
    /// </summary>
    public static float StripAlphaFor(Color tint)
        => GlassAlphaFor(tint, StripAlphaMin, StripAlphaMax);

    /// <summary>卡片/留白/顶栏玻璃的底色不透明度：可读底线与工具条相同，只放宽下限让壁纸透出来</summary>
    public static float CardAlphaFor(Color tint) => GlassAlphaFor(tint, CardAlphaMin, CardAlphaMax);

    public static float GutterAlphaFor(Color tint) => GlassAlphaFor(tint, GutterAlphaMin, GutterAlphaMax);

    public static float TopBarAlphaFor(Color tint) => GlassAlphaFor(tint, TopBarAlphaMin, TopBarAlphaMax);

    private static float GlassAlphaFor(Color tint, float min, float max)
    {
        var muted = Theme.P.Muted;
        var key = ((uint)tint.ToArgb(), (uint)muted.ToArgb(), min, max);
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

    /// <summary>文字压在「tint 按 alpha 盖住任意壁纸」上，对纯黑/纯白最坏像素的最小对比度</summary>
    internal static double WorstContrastOnTint(Color text, Color tint, float alpha)
    {
        int own = Math.Clamp((int)Math.Round(alpha * 255), 0, 255);
        int under = 255 - own;
        double worst = double.MaxValue;
        for (int i = 0; i < 2; i++)
        {
            int wall = i == 0 ? 0 : 255;
            var bg = Color.FromArgb(
                (tint.R * own + wall * under + 127) / 255,
                (tint.G * own + wall * under + 127) / 255,
                (tint.B * own + wall * under + 127) / 255);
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
        // 合成位图里带了主题底色，切肤后必须重做
        InvalidateComposite();
        Changed?.Invoke();
    }

    private static void InvalidateComposite()
    {
        foreach (var bmp in _composites.Values) bmp.Dispose();
        _composites.Clear();
        _compositeOrder.Clear();
    }

    private static Bitmap? GetComposite(Size size)
    {
        if (_source == null || size.Width <= 0 || size.Height <= 0) return null;

        var key = (size, $"{Layout}|{Opacity}|{Theme.P.Window.ToArgb()}|{_sourceVersion}");
        if (_composites.TryGetValue(key, out var cached))
        {
            // LRU：命中挪到队尾
            _compositeOrder.Remove(key);
            _compositeOrder.Add(key);
            return cached;
        }

        var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Theme.P.Window);
            float alpha = Opacity / 100f;
            if (alpha > 0.001f) DrawScaled(g, size, alpha);
        }

        _composites[key] = bmp;
        _compositeOrder.Add(key);
        while (_compositeOrder.Count > MaxComposites)
        {
            var oldest = _compositeOrder[0];
            _compositeOrder.RemoveAt(0);
            if (_composites.Remove(oldest, out var stale)) stale.Dispose();
        }
        return bmp;
    }

    private static void DrawScaled(Graphics g, Size size, float alpha)
    {
        // 先按铺放方式把原图画到透明层，再整体按透明度叠到主题底色上，
        // 这样平铺/裁切都能用同一套 alpha 合成
        using var layer = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        using (var lg = Graphics.FromImage(layer))
        {
            lg.Clear(Color.Transparent);
            lg.InterpolationMode = InterpolationMode.HighQualityBicubic;
            lg.PixelOffsetMode = PixelOffsetMode.HighQuality;
            lg.SmoothingMode = SmoothingMode.HighQuality;
            DrawLayout(lg, _source!, size);
        }

        using var attributes = new ImageAttributes();
        attributes.SetColorMatrix(new ColorMatrix { Matrix33 = alpha });
        g.DrawImage(layer, new Rectangle(Point.Empty, size), 0, 0, size.Width, size.Height,
            GraphicsUnit.Pixel, attributes);
    }

    private static void DrawLayout(Graphics g, Image img, Size size)
    {
        float iw = img.Width, ih = img.Height;
        if (iw <= 0 || ih <= 0) return;

        switch (Layout)
        {
            case WallpaperLayout.Stretch:
                g.DrawImage(img, new RectangleF(0, 0, size.Width, size.Height));
                return;

            case WallpaperLayout.Center:
                g.DrawImage(img, (size.Width - iw) / 2f, (size.Height - ih) / 2f, iw, ih);
                return;

            case WallpaperLayout.Tile:
                for (float y = 0; y < size.Height; y += ih)
                    for (float x = 0; x < size.Width; x += iw)
                        g.DrawImage(img, x, y, iw, ih);
                return;

            case WallpaperLayout.Fit:
            {
                float scale = Math.Min(size.Width / iw, size.Height / ih);
                float w = iw * scale, h = ih * scale;
                g.DrawImage(img, (size.Width - w) / 2f, (size.Height - h) / 2f, w, h);
                return;
            }

            default: // Fill
            {
                float scale = Math.Max(size.Width / iw, size.Height / ih);
                float w = iw * scale, h = ih * scale;
                g.DrawImage(img, (size.Width - w) / 2f, (size.Height - h) / 2f, w, h);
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

    private static Image? Decode(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            using var img = Image.FromStream(ms);
            // 复制一份，脱离流生命周期
            return new Bitmap(img);
        }
        catch
        {
            return null;
        }
    }
}
