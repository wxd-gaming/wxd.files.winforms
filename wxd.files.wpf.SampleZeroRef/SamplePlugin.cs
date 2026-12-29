using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ZeroRefSample;

/// <summary>
/// 零引用插件示例。
///
/// 这个工程**不引用宿主，也不引用契约程序集**（csproj 里没有任何 ProjectReference / Reference），
/// 宿主只在运行时靠反射驱动它：
/// <list type="bullet">
///   <item><c>public void Initialize(object host)</c>（必需）：宿主把能力门面传进来——
///   一个 ExpandoObject，成员全是 BCL 委托或 WPF 类型，用 <c>dynamic</c> 取用；其中 <c>host.Theme</c> 按清单的
///   <c>Theme</c> 段构建，只含点名的调色板键。</item>
///   <item><c>public void Run(string id, string? directory, string[] selected)</c>（清单声明了注入点时必需）：
///   点击注入点时调用，<c>id</c> 是清单里那条贡献的 Id。</item>
///   <item><c>public void OnThemeChanged(object theme)</c>（清单声明 <c>Theme.Subscribe</c> 时必需）：
///   外观变化后宿主重建主题对象并回调它。</item>
///   <item><c>public void Shutdown()</c>（可选）：主窗退出时调用。</item>
/// </list>
/// 注入点不在代码里注册，全部写在 <c>plugin.json</c> 的 <c>Contributions</c> 里；主题信息写在 <c>Theme</c> 段里。
/// </summary>
public sealed class SamplePlugin
{
    private dynamic? _host;
    private dynamic? _theme;

    public void Initialize(object host)
    {
        // 形参是 object，成员访问必须先落到 dynamic 上（契约规定入口签名就是 object）
        dynamic facade = host;
        _host = facade;
        _theme = facade.Theme;
        _host.Log("info", "零引用示例已初始化");
        _host.SaveText("initialized.txt", "ok");
        _host.SaveText("theme-initial.txt", DescribeTheme(_theme));
    }

    public void Run(string id, string? directory, string[] selected)
    {
        if (_host == null) return;

        string record = id + "|" + (directory ?? "") + "|" + string.Join(";", selected ?? Array.Empty<string>());
        AppendRecord("invocations.txt", record);
        _host.Log("info", "零引用示例响应：" + record);

        if (id.EndsWith(".window", StringComparison.OrdinalIgnoreCase))
            OpenWindow();
    }

    /// <summary>宿主在外观变化后回调这里，并传入重新构建的主题对象（颜色是最新调色板）。</summary>
    public void OnThemeChanged(object theme)
    {
        _theme = theme;
        AppendRecord("theme-changed.txt", DescribeTheme(theme));
        if (_host == null) return;
        _host.Log("info", "零引用示例收到主题变化：" + DescribeTheme(theme));
    }

    public void Shutdown()
    {
        if (_host == null) return;
        _host.SaveText("shutdown.txt", "ok");
    }

    /// <summary>把收到的主题信息摊成一行，便于自检断言。</summary>
    private static string DescribeTheme(dynamic theme)
    {
        var parts = new List<string>
        {
            "IsDark=" + theme.IsDark,
            "Revision=" + theme.Revision,
        };

        // 度量受清单的 Theme.Metrics 控制：没声明就没有这个成员，dynamic 取不到会抛，这里兜住
        try { parts.Add("BodySize=" + theme.BodySize); }
        catch { parts.Add("BodySize=<未注入>"); }

        IDictionary<string, Color> colors = theme.Colors;
        foreach (var pair in colors)
            parts.Add(pair.Key + "=" + pair.Value);

        // 清单里没点名的键取不到：宿主只注入声明过的颜色，避免插件误以为拿到了全部调色板
        parts.Add("Undeclared=" + theme.GetColor("Border"));
        return string.Join(";", parts);
    }

    private void AppendRecord(string file, string line)
    {
        if (_host == null) return;
        string? old = _host.LoadText(file);
        _host.SaveText(file, (old ?? "") + line + Environment.NewLine);
    }

    /// <summary>演示用宿主控件工厂拼一个窗口：外观与宿主一致，插件不带任何样式。</summary>
    private void OpenWindow()
    {
        dynamic host = _host!;

        var panel = new StackPanel { Margin = new Thickness(12) };
        TextBlock title = host.MakeLabel("零引用插件示例", false, true);
        panel.Children.Add(title);
        panel.Children.Add(host.MakeHint("这里的控件全部由宿主工厂创建，插件不需要自带样式。"));

        Grid field = host.MakeField("在这里输入点什么", 260);
        TextBox? edit = host.GetFieldEdit(field);
        panel.Children.Add(field);

        Button button = host.MakeButton("点我", true);
        button.Click += (_, _) => host.Toast("你输入了：" + (edit?.Text ?? ""), "info");
        panel.Children.Add(button);

        // 用清单里点名注入的强调色给标题上色；没点名的颜色走 GetColor 会拿到透明色
        if (_theme != null)
        {
            Color accent = _theme.GetColor("Accent");
            if (accent.A > 0) title.Foreground = new SolidColorBrush(accent);
        }

        var window = new Window
        {
            Title = "零引用示例",
            Width = 520,
            Height = 320,
            Content = host.Bordered(panel),
        };

        host.AttachWindow(window);
        // 传委托给 dynamic 调用时必须先落成强类型变量：lambda 不能直接作为 dynamic 调用的实参
        Func<Window> factory = () => window;
        host.ShowSingleton("sample-zeroref.window", factory);
    }
}
