using System;
using System.Windows;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf.Plugins;

/// <summary>
/// 契约 IThemeService 的宿主实现：把 internal 的 Theme / AppBackground 包成插件可用的接口。
/// 插件的 XAML 一律用 {DynamicResource Tk.xxx}，所以这里只需要照顾代码里取色与字体度量的场景。
/// </summary>
internal sealed class PluginThemeService : IThemeService
{
    public static readonly PluginThemeService Instance = new();

    private event Action? _changed;

    private PluginThemeService()
    {
        // 宿主自己把皮肤变化与壁纸遮罩变化分成两个事件；插件只需要一个"外观变了"的信号，
        // 这里合并转发，插件不必知道宿主内部把外观拆成了几路。
        Theme.Changed += RaiseChanged;
        AppBackground.Changed += RaiseChanged;
    }

    private void RaiseChanged() => _changed?.Invoke();

    public bool IsDark => Theme.Dark;

    public int Revision => Theme.Revision;

    public FontFamily UiFont => Theme.Ui;

    public FontFamily HeadFont => Theme.Head;

    public FontFamily MonoFont => Theme.Mono;

    public FontFamily CodeFont => Theme.Code;

    public double BodySize => Theme.BodySize;

    public double ListSize => Theme.ListSize;

    public double TitleSize => Theme.TitleSize;

    public double CaptionSize => Theme.CaptionSize;

    public double MonoSize => Theme.MonoSize;

    public double CodeSize => Theme.CodeSize;

    public bool IsDenseSkin => Theme.Skin == UiSkin.Dense;

    public int RowHeight => Theme.P.RowHeight;

    public int ButtonHeight => Theme.P.ButtonHeight;

    public ThemePalette Palette => new()
    {
        Window = Theme.P.Window,
        Chrome = Theme.P.Chrome,
        Surface = Theme.P.Surface,
        Border = Theme.P.Border,
        Divider = Theme.P.Divider,
        Header = Theme.P.Header,
        Text = Theme.P.Text,
        Muted = Theme.P.Muted,
        Accent = Theme.P.Accent,
        Selection = Theme.P.Selection,
        SelectionText = Theme.P.SelectionText,
        Hover = Theme.P.Hover,
        Zebra = Theme.P.Zebra,
        GridLine = Theme.P.GridLine,
        Danger = Theme.P.Danger,
        Radius = Theme.P.Radius,
        ShowGridLines = Theme.P.ShowGridLines,
        ZebraOn = Theme.P.ZebraOn,
        AccentText = Theme.P.AccentText,
        AccentFg = Theme.P.AccentFg,
        DangerFg = Theme.P.DangerFg,
        RowHead = Theme.P.RowHead,
        Link = Theme.P.Link,
        Mark = Theme.P.Mark,
        CellPadX = Theme.P.CellPadX,
        FontSizePx = Theme.P.FontSizePx,
        LeftAccent = Theme.P.LeftAccent,
        HeaderFill = Theme.P.HeaderFill,
    };

    /// <summary>转发宿主外观事件。插件退订时直接 -= 即可，不需要经过宿主。</summary>
    public event Action? Changed
    {
        add => _changed += value;
        remove => _changed -= value;
    }

    public Color BestTextOn(Color background) => Theme.BestTextOn(background);

    public Color EnsureContrast(Color foreground, Color background, double min = 4.6)
        => Theme.EnsureContrast(foreground, background, min);

    public Color Signal(Color color) => Theme.Signal(color);

    public Color CellTint(Color pastel) => Theme.CellTint(pastel);

    public void AttachWindow(Window window)
    {
        Theme.ApplyCaption(window);
        AppBackground.AttachWindow(window);
    }

    public void ApplyCaption(Window window) => Theme.ApplyCaption(window);
}
