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

    private PluginThemeService() { }

    public bool IsDark => Theme.Dark;

    public int Revision => Theme.Revision;

    public FontFamily UiFont => Theme.Ui;

    public FontFamily HeadFont => Theme.Head;

    public FontFamily MonoFont => Theme.Mono;

    public double BodySize => Theme.BodySize;

    public double ListSize => Theme.ListSize;

    public double TitleSize => Theme.TitleSize;

    public double CaptionSize => Theme.CaptionSize;

    public double MonoSize => Theme.MonoSize;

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
        Hover = Theme.P.Hover,
        Zebra = Theme.P.Zebra,
        GridLine = Theme.P.GridLine,
        Danger = Theme.P.Danger,
    };

    /// <summary>转发宿主主题事件。插件退订时直接 -= 即可，不需要经过宿主。</summary>
    public event Action? Changed
    {
        add => Theme.Changed += value;
        remove => Theme.Changed -= value;
    }

    public Color BestTextOn(Color background) => Theme.BestTextOn(background);

    public void AttachWindow(Window window)
    {
        Theme.ApplyCaption(window);
        AppBackground.AttachWindow(window);
    }
}
