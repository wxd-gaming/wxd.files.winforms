using System;
using System.Windows;
using System.Windows.Media;
using wxd.files.wpf.Plugins;

namespace wxd.files.wpf.Plugin.LogAnalysis;

/// <summary>
/// 宿主服务持有者。插件入口在 Initialize 里绑定一次，之后迁移过来的窗口代码通过它取宿主能力。
/// </summary>
internal static class Host
{
    public static IHostServices Services { get; private set; } = null!;

    public static void Bind(IHostServices services)
        => Services = services ?? throw new ArgumentNullException(nameof(services));
}

// ─────────────────────────────────────────────────────────────────────────────
// 以下是迁移适配层：把宿主内部静态类的调用形状原样保留，内部转成契约接口。
// 这样四千多行日志分析代码只需改命名空间，不必逐处改写调用点，
// 迁移的 diff 保持可审查；后续要清理时可按文件逐步换成契约接口的直接调用。
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>皮肤枚举（只保留日志分析用得到的档位）。</summary>
internal enum UiSkin
{
    Sky = 0,
    Dense = 1,
}

/// <summary>主题调色板快照，字段与宿主 UiTheme 同名。</summary>
internal sealed class UiTheme
{
    public Color Window { get; init; }
    public Color Chrome { get; init; }
    public Color Surface { get; init; }
    public Color Border { get; init; }
    public Color Divider { get; init; }
    public Color Header { get; init; }
    public Color Text { get; init; }
    public Color Muted { get; init; }
    public Color Accent { get; init; }
    public Color Selection { get; init; }
    public Color SelectionText { get; init; }
    public Color Hover { get; init; }
    public Color Zebra { get; init; }
    public Color GridLine { get; init; }
    public Color Danger { get; init; }
    public int Radius { get; init; }
    public int RowHeight { get; init; }
    public int ButtonHeight { get; init; }
}

/// <summary>主题适配：转发到契约 IThemeService。</summary>
internal static class Theme
{
    public static FontFamily Ui => Host.Services.Theme.UiFont;

    public static FontFamily Head => Host.Services.Theme.HeadFont;

    public static FontFamily Mono => Host.Services.Theme.MonoFont;

    public static FontFamily Code => Host.Services.Theme.CodeFont;

    public static double BodySize => Host.Services.Theme.BodySize;

    public static double ListSize => Host.Services.Theme.ListSize;

    public static double CaptionSize => Host.Services.Theme.CaptionSize;

    public static double MonoSize => Host.Services.Theme.MonoSize;

    public static double CodeSize => Host.Services.Theme.CodeSize;

    public static UiSkin Skin => Host.Services.Theme.IsDenseSkin ? UiSkin.Dense : UiSkin.Sky;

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
                Selection = p.Selection,
                SelectionText = p.SelectionText,
                Hover = p.Hover,
                Zebra = p.Zebra,
                GridLine = p.GridLine,
                Danger = p.Danger,
                Radius = p.Radius,
                RowHeight = Host.Services.Theme.RowHeight,
                ButtonHeight = Host.Services.Theme.ButtonHeight,
            };
        }
    }

    /// <summary>宿主已把皮肤变化与壁纸遮罩变化合并成一个事件。</summary>
    public static event Action? Changed
    {
        add => Host.Services.Theme.Changed += value;
        remove => Host.Services.Theme.Changed -= value;
    }

    public static Color EnsureContrast(Color fg, Color bg, double min = 4.6)
        => Host.Services.Theme.EnsureContrast(fg, bg, min);

    public static Color Signal(Color c) => Host.Services.Theme.Signal(c);

    public static Color BestTextOn(Color bg) => Host.Services.Theme.BestTextOn(bg);
}

/// <summary>壁纸遮罩适配：宿主已把它并入外观事件，这里只保留窗口挂载入口。</summary>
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

/// <summary>对话框适配：转发到契约 IAlertService。</summary>
internal static class Alert
{
    public static MessageBoxResult Show(Window? owner, string message, string title = "提示")
    {
        Host.Services.Alert.Show(message, title, owner);
        return MessageBoxResult.OK;
    }

    public static MessageBoxResult ShowError(Window? owner, string message, string title = "错误", Exception? exception = null)
    {
        Host.Services.Alert.ShowError(message, title, exception, owner);
        return MessageBoxResult.OK;
    }

    public static MessageBoxResult ShowConfirm(Window? owner, string message, string title = "确认")
        => Host.Services.Alert.Confirm(message, title, owner) ? MessageBoxResult.Yes : MessageBoxResult.No;
}

/// <summary>宿主全局设置适配：只取日志分析需要与宿主保持一致的那一项。</summary>
internal static class CsvSettings
{
    public static bool ShowHiddenFiles => Host.Services.Settings.ShowHiddenFiles;
}
