using System;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace wxd.files.wpf.Plugins;

/// <summary>
/// 零引用插件（约定模式）的宿主适配。
///
/// 这类插件**不引用宿主，也不引用契约程序集**：入口类型只要满足下面几条约定，宿主就用反射驱动它——
/// <list type="bullet">
///   <item><c>public void Initialize(object host)</c>（必需）：<c>host</c> 是宿主传进来的能力门面，见 <see cref="PluginConventionHost"/>。</item>
///   <item><c>public void Shutdown()</c>（可选）：主窗退出时调用。</item>
///   <item><c>public void Run(string id, string? directory, string[] selected)</c>（清单声明了注入点时必需）：
///   点击注入点时调用，<c>id</c> 是清单里那条贡献的 Id。</item>
///   <item><c>public void OnThemeChanged(object theme)</c>（清单声明 <c>Theme.Subscribe</c> 时必需）：
///   外观变化后宿主重建主题对象并回调它。</item>
/// </list>
///
/// 注入点不在代码里注册，而是写在 <c>plugin.json</c> 的 <c>Contributions</c> 里，由宿主生成 <see cref="PluginUiContribution"/>；
/// 主题信息同样按清单的 <c>Theme</c> 段注入（只给点名的调色板键）。
/// 实现了 <see cref="IPlugin"/> 的插件仍走强类型通道，不经过这里。
/// </summary>
internal sealed class ConventionPlugin
{
    private readonly object _instance;
    private readonly MethodInfo _initialize;
    private readonly MethodInfo? _shutdown;
    private readonly MethodInfo? _run;
    private readonly MethodInfo? _onThemeChanged;
    private readonly PluginManifestTheme _themeDeclaration;

    private IHostServices? _host;
    private Action? _themeHandler;
    private int _lastThemeRevision = -1;

    private ConventionPlugin(
        string id,
        object instance,
        MethodInfo initialize,
        MethodInfo? shutdown,
        MethodInfo? run,
        MethodInfo? onThemeChanged,
        PluginManifestTheme themeDeclaration)
    {
        Id = id;
        _instance = instance;
        _initialize = initialize;
        _shutdown = shutdown;
        _run = run;
        _onThemeChanged = onThemeChanged;
        _themeDeclaration = themeDeclaration;
    }

    /// <summary>插件 Id，用于日志前缀。</summary>
    public string Id { get; }

    /// <summary>
    /// 按约定探测入口类型并实例化。不满足约定时返回 false 并给出诊断（宿主据此拒绝加载，不会崩在运行期）。
    /// </summary>
    public static bool TryCreate(Type type, PluginManifest manifest, out ConventionPlugin? plugin, out string diagnostic)
    {
        plugin = null;
        diagnostic = "";

        if (type.IsAbstract || type.IsGenericTypeDefinition || type.GetConstructor(Type.EmptyTypes) == null)
        {
            diagnostic = $"入口类型无法实例化（需要 public 无参构造函数）：{manifest.EntryType}";
            return false;
        }

        object instance;
        try
        {
            instance = Activator.CreateInstance(type)!;
        }
        catch (Exception ex)
        {
            diagnostic = $"入口类型无法实例化：{manifest.EntryType}（{ex.Message}）";
            return false;
        }

        var initialize = FindMethod(type, "Initialize", ps => ps.Length == 1 && IsHostParameter(ps[0].ParameterType));
        if (initialize == null)
        {
            diagnostic = $"入口类型既未实现 IPlugin，也不符合零引用约定（缺少 public void Initialize(object host)）：{manifest.EntryType}";
            return false;
        }

        var run = FindMethod(type, "Run", ps => ps.Length == 3
            && ps[0].ParameterType == typeof(string)
            && ps[1].ParameterType == typeof(string)
            && ps[2].ParameterType == typeof(string[]));

        if (manifest.Contributions.Count > 0 && run == null)
        {
            diagnostic = "清单声明了注入点，但入口类型缺少 public void Run(string id, string? directory, string[] selected)";
            return false;
        }

        var shutdown = FindMethod(type, "Shutdown", ps => ps.Length == 0);

        // 主题：清单点名的调色板键必须都认识；声明订阅时入口类型必须提供 OnThemeChanged
        if (!PluginConventionHost.TryResolveColorKeys(manifest.Theme, out _, out string themeDiagnostic))
        {
            diagnostic = themeDiagnostic;
            return false;
        }

        var onThemeChanged = FindMethod(type, "OnThemeChanged", ps => ps.Length == 1 && IsHostParameter(ps[0].ParameterType));
        if (manifest.Theme.Subscribe && onThemeChanged == null)
        {
            diagnostic = "清单声明了主题订阅（Theme.Subscribe），但入口类型缺少 public void OnThemeChanged(object theme)";
            return false;
        }

        plugin = new ConventionPlugin(manifest.Id, instance, initialize, shutdown, run, onThemeChanged, manifest.Theme);
        return true;
    }

    /// <summary>把宿主能力门面交给插件。门面里的 <c>Theme</c> 成员按清单的声明构建。</summary>
    public void Initialize(IHostServices host)
    {
        _host = host;
        Invoke(_initialize, PluginConventionHost.Build(host, _themeDeclaration));
    }

    /// <summary>
    /// 清单声明订阅主题时，宿主在外观变化后重建主题对象并回调入口类型的 <c>OnThemeChanged</c>。
    /// 插件在这个回调里抛异常只记日志，不能拖垮宿主（外观变化是广播给所有订阅者的）。
    /// </summary>
    public void StartThemeSubscription()
    {
        if (_onThemeChanged == null || _host == null || _themeHandler != null) return;

        // 初始主题已经在 Initialize 的门面里给过插件了，之后只推变化
        _lastThemeRevision = _host.Theme.Revision;
        _themeHandler = OnHostThemeChanged;
        _host.Theme.Changed += _themeHandler;
    }

    private void OnHostThemeChanged()
    {
        if (_onThemeChanged == null || _host == null) return;

        // 宿主把「皮肤变化」与「壁纸遮罩变化」两路信号合并成一次外观事件，两路都触发时主题并没有再变。
        // 主题修订号没动就不重复推——插件重建界面是有代价的，不能因为两路信号推两次。
        int revision = _host.Theme.Revision;
        if (revision == _lastThemeRevision) return;
        _lastThemeRevision = revision;

        try
        {
            Invoke(_onThemeChanged, PluginConventionHost.BuildTheme(_host, _themeDeclaration));
        }
        catch (Exception ex)
        {
            PluginLog.Write($"[{Id}] OnThemeChanged 失败：{ex.Message}");
        }
    }

    /// <summary>主窗退出时调用；先退订主题，再让插件落盘。插件没写 Shutdown 就什么都不做。</summary>
    public void Shutdown()
    {
        if (_themeHandler != null && _host != null)
        {
            _host.Theme.Changed -= _themeHandler;
            _themeHandler = null;
        }

        if (_shutdown == null) return;
        try { Invoke(_shutdown); }
        catch (Exception ex) { PluginLog.Write($"[{Id}] Shutdown 失败：{ex.Message}"); }
    }

    /// <summary>点击注入点时调用。</summary>
    public void Run(string contributionId, string? directory, string[] selected)
    {
        if (_run == null)
            throw new InvalidOperationException($"[{Id}] 入口类型没有 Run 方法，无法响应注入点 {contributionId}");
        Invoke(_run, contributionId, directory, selected);
    }

    private void Invoke(MethodInfo method, params object?[] args)
    {
        try
        {
            method.Invoke(_instance, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            // 反射会把插件真正的异常包一层；原样抛回去，宿主的统一收口才能给出准确提示
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
        }
    }

    private static bool IsHostParameter(Type type)
        => type == typeof(object) || type == typeof(ExpandoObject) || type == typeof(IDictionary<string, object>);

    private static MethodInfo? FindMethod(Type type, string name, Func<ParameterInfo[], bool> signatureOk)
    {
        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!string.Equals(method.Name, name, StringComparison.Ordinal)) continue;
            if (method.IsGenericMethodDefinition || method.ReturnType != typeof(void)) continue;
            if (signatureOk(method.GetParameters())) return method;
        }
        return null;
    }
}

/// <summary>
/// 零引用插件的能力门面：把宿主七项服务摊平成一个 <see cref="ExpandoObject"/>，
/// 成员全是 BCL 委托或 WPF 类型——插件不需要引用任何宿主类型就能用 <c>dynamic</c> 取用。
///
/// 为什么不能直接传 <see cref="IHostServices"/>：<c>dynamic</c> 的绑定器遵守访问级别，
/// 契约类型来自另一个程序集，插件没有它就绑不上；ExpandoObject + BCL 委托没有这个问题。
/// 需要完整能力（带默认参数、泛型存储读写等）的插件请走强类型契约。
///
/// 成员分两类：**初始化时的快照值**（字号、字体、是否深色——插件拿不到契约类型，无法自己再读一次）
/// 与**实时委托**（取色、控件工厂、窗口、存储、日志）。
///
/// 主题另有一套**按清单声明注入**的口径：门面的 <c>Theme</c> 成员（见 <see cref="BuildTheme"/>）只含清单点名的调色板键，
/// 声明订阅时由宿主在外观变化后重建并回调 <c>OnThemeChanged</c>。
/// 顶层的快照成员是兼容早期写法留下的，新插件请用 <c>host.Theme</c>。
/// </summary>
internal static class PluginConventionHost
{
    /// <summary>输入框容器 → 契约字段对象。零引用插件只拿得到 Grid，取输入框时回查这张表。</summary>
    private static readonly ConditionalWeakTable<Grid, IPluginField> Fields = new();

    /// <summary>调色板键 → 取值。大小写不敏感；清单里写了表外的键一律拒绝加载。</summary>
    private static readonly Dictionary<string, Func<ThemePalette, Color>> ColorAccessors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Window"] = p => p.Window,
        ["Chrome"] = p => p.Chrome,
        ["Surface"] = p => p.Surface,
        ["Border"] = p => p.Border,
        ["Divider"] = p => p.Divider,
        ["Header"] = p => p.Header,
        ["Text"] = p => p.Text,
        ["Muted"] = p => p.Muted,
        ["Accent"] = p => p.Accent,
        ["Selection"] = p => p.Selection,
        ["SelectionText"] = p => p.SelectionText,
        ["Hover"] = p => p.Hover,
        ["Zebra"] = p => p.Zebra,
        ["GridLine"] = p => p.GridLine,
        ["Danger"] = p => p.Danger,
    };

    public static ExpandoObject Build(IHostServices host, PluginManifestTheme themeDeclaration)
    {
        var facade = new ExpandoObject();
        var members = (IDictionary<string, object?>)facade;

        var theme = host.Theme;
        var ui = host.Ui;

        // ── 主题 ──
        // 标量与字体是**初始化时的快照**：零引用插件拿不到契约类型，没法自己再去读一次，
        // 所以宿主在 Initialize 之后不再改这些值；需要跟着皮肤走的颜色一律走 GetColor（实时读调色板）。
        members["IsDark"] = theme.IsDark;
        members["IsDenseSkin"] = theme.IsDenseSkin;
        members["BodySize"] = theme.BodySize;
        members["ListSize"] = theme.ListSize;
        members["TitleSize"] = theme.TitleSize;
        members["CaptionSize"] = theme.CaptionSize;
        members["MonoSize"] = theme.MonoSize;
        members["CodeSize"] = theme.CodeSize;
        members["RowHeight"] = theme.RowHeight;
        members["ButtonHeight"] = theme.ButtonHeight;
        members["UiFont"] = theme.UiFont;
        members["HeadFont"] = theme.HeadFont;
        members["MonoFont"] = theme.MonoFont;
        members["CodeFont"] = theme.CodeFont;
        members["GetColor"] = (Func<string, Color>)(key => ResolveColor(theme.Palette, key));
        members["BestTextOn"] = (Func<Color, Color>)(background => theme.BestTextOn(background));
        members["EnsureContrast"] = (Func<Color, Color, double, Color>)((foreground, background, min) => theme.EnsureContrast(foreground, background, min));
        members["Signal"] = (Func<Color, Color>)(color => theme.Signal(color));
        members["AttachWindow"] = (Action<Window>)(theme.AttachWindow);
        members["SubscribeThemeChanged"] = (Action<Action>)(handler => theme.Changed += handler);
        members["UnsubscribeThemeChanged"] = (Action<Action>)(handler => theme.Changed -= handler);

        // ── 主题（按清单声明注入）──
        members["Theme"] = BuildTheme(host, themeDeclaration);

        // ── 控件工厂（外观与宿主一致）──
        members["MakeButton"] = (Func<string, bool, Button>)((text, primary) => ui.MakeButton(text, primary));
        members["MakeFlatButton"] = (Func<string, Button>)(text => ui.MakeFlatButton(text));
        members["MakeCheckBox"] = (Func<string, CheckBox>)(text => ui.MakeCheckBox(text));
        members["MakeRadio"] = (Func<string, RadioButton>)(text => ui.MakeRadio(text));
        members["MakeCombo"] = (Func<double, ComboBox>)(width => ui.MakeCombo(width));
        members["MakeEditor"] = (Func<bool, TextBox>)(readOnly => ui.MakeEditor(readOnly));
        members["Bordered"] = (Func<UIElement, Border>)(content => ui.Bordered(content));
        members["MakeHint"] = (Func<string, TextBlock>)(text => ui.MakeHint(text));
        members["MakeLabel"] = (Func<string, bool, bool, TextBlock>)((text, muted, bold) => ui.MakeLabel(text, muted, bold));
        members["SetErrorText"] = (Action<TextBlock, bool>)((target, error) => ui.SetErrorText(target, error));
        members["FitWidth"] = (Func<string, double>)(text => ui.FitWidth(text));
        members["MeasureText"] = (Func<string, double>)(text => ui.MeasureText(text));
        members["Style"] = (Func<string, Style>)(key => ui.Style(key));
        members["ApplyPanelBackdrop"] = (Action<Control>)(target => ui.ApplyPanelBackdrop(target));

        // ── 带占位符的输入框 ──
        // 契约里 MakeField 返回 IPluginField，零引用插件拿不到这个接口类型，dynamic 也绑不上（宿主实现类是 internal），
        // 所以这里拆成「拿容器 + 取输入框 + 设占位符」三个 BCL 类型的成员。
        members["MakeField"] = (Func<string, double, Grid>)((placeholder, width) =>
        {
            IPluginField field = ui.MakeField(placeholder, width);
            Fields.AddOrUpdate(field.Host, field);
            return field.Host;
        });
        members["GetFieldEdit"] = (Func<Grid, TextBox?>)(host =>
            Fields.TryGetValue(host, out IPluginField? field) ? field.Edit : null);
        members["SetFieldPlaceholder"] = (Action<Grid, string>)((host, placeholder) =>
        {
            if (Fields.TryGetValue(host, out IPluginField? field)) field.Placeholder = placeholder;
        });

        // ── 对话框 / 轻提示 ──
        members["ShowAlert"] = (Action<string, string>)((message, title) => host.Alert.Show(message, title, host.Windows.GetOwner()));
        members["ShowError"] = (Action<string, string>)((message, title) => host.Alert.ShowError(message, title, null, host.Windows.GetOwner()));
        members["Confirm"] = (Func<string, string, bool>)((message, title) => host.Alert.Confirm(message, title, host.Windows.GetOwner()));
        members["Toast"] = (Action<string, string>)((message, kind) => host.Toast.Show(message, ParseToastKind(kind)));

        // ── 窗口 ──
        members["MainWindow"] = (Func<Window?>)(() => host.Windows.MainWindow);
        members["ShowWindow"] = (Action<Window>)(host.Windows.Show);
        members["ShowDialog"] = (Action<Window>)(host.Windows.ShowDialog);
        members["ShowSingleton"] = (Action<string, Func<Window>>)(host.Windows.ShowSingleton);
        members["GetOwner"] = (Func<Window?>)(host.Windows.GetOwner);
        members["TrackForExit"] = (Action<Window>)(host.Windows.TrackForExit);

        // ── 存储（插件自己的目录）──
        members["StorageDirectory"] = host.Storage.Directory;
        members["ResolveStorageFile"] = (Func<string, string>)(host.Storage.Resolve);
        members["LoadText"] = (Func<string, string?>)(file =>
        {
            try
            {
                string path = host.Storage.Resolve(file);
                return File.Exists(path) ? File.ReadAllText(path) : null;
            }
            catch { return null; }
        });
        members["SaveText"] = (Func<string, string, bool>)((file, content) =>
        {
            try
            {
                string path = host.Storage.Resolve(file);
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, content);
                return true;
            }
            catch { return false; }
        });
        members["FlushStorage"] = (Action)(host.Storage.Flush);

        // ── 日志 / 设置 ──
        members["Log"] = (Action<string, string>)((level, message) =>
        {
            switch ((level ?? "").Trim().ToLowerInvariant())
            {
                case "warn":
                case "warning":
                    host.Log.Warn(message);
                    break;
                case "error":
                    host.Log.Error(message);
                    break;
                default:
                    host.Log.Info(message);
                    break;
            }
        });
        members["ShowHiddenFiles"] = host.Settings.ShowHiddenFiles;

        return facade;
    }

    private static PluginToastKind ParseToastKind(string? kind) => (kind ?? "").Trim().ToLowerInvariant() switch
    {
        "info" => PluginToastKind.Info,
        "error" => PluginToastKind.Error,
        _ => PluginToastKind.Warning,
    };

    /// <summary>
    /// 按清单声明构建主题对象。调色板**只含点名的键**，每次构建都实时读当前调色板——
    /// 所以外观变化后宿主重建一个对象推给插件即可，插件不必自己再取一次。
    /// </summary>
    public static ExpandoObject BuildTheme(IHostServices host, PluginManifestTheme declaration)
    {
        var themeObject = new ExpandoObject();
        var members = (IDictionary<string, object?>)themeObject;
        var service = host.Theme;

        members["IsDark"] = service.IsDark;
        members["Revision"] = service.Revision;

        if (declaration.Metrics)
        {
            members["IsDenseSkin"] = service.IsDenseSkin;
            members["BodySize"] = service.BodySize;
            members["ListSize"] = service.ListSize;
            members["TitleSize"] = service.TitleSize;
            members["CaptionSize"] = service.CaptionSize;
            members["MonoSize"] = service.MonoSize;
            members["CodeSize"] = service.CodeSize;
            members["RowHeight"] = service.RowHeight;
            members["ButtonHeight"] = service.ButtonHeight;
            members["Radius"] = service.Palette.Radius;
            members["UiFont"] = service.UiFont;
            members["HeadFont"] = service.HeadFont;
            members["MonoFont"] = service.MonoFont;
            members["CodeFont"] = service.CodeFont;
        }

        var colors = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);
        if (TryResolveColorKeys(declaration, out List<string> keys, out _))
        {
            ThemePalette palette = service.Palette;
            foreach (string key in keys)
                colors[key] = ColorAccessors[key](palette);
        }

        members["Colors"] = colors;
        members["GetColor"] = (Func<string, Color>)(name =>
            name != null && colors.TryGetValue(name.Trim(), out Color color) ? color : Colors.Transparent);
        members["BestTextOn"] = (Func<Color, Color>)(background => service.BestTextOn(background));
        members["EnsureContrast"] = (Func<Color, Color, double, Color>)((foreground, background, min) => service.EnsureContrast(foreground, background, min));
        members["Signal"] = (Func<Color, Color>)(color => service.Signal(color));

        return themeObject;
    }

    /// <summary>
    /// 校验清单里点名的调色板键并去重。出现表外的键时返回 false——
    /// 与注入点名称同一口径：宁可启动时说清楚，也不要让插件拿到一个透明色还以为自己拿到了主题色。
    /// </summary>
    public static bool TryResolveColorKeys(PluginManifestTheme declaration, out List<string> keys, out string diagnostic)
    {
        keys = new List<string>();
        diagnostic = "";

        foreach (string raw in declaration.Colors)
        {
            string key = (raw ?? "").Trim();
            if (key.Length == 0) continue;

            if (!ColorAccessors.ContainsKey(key))
            {
                diagnostic = $"清单里声明的主题颜色名无效：{raw}（可用：{string.Join(" / ", ColorAccessors.Keys)}）";
                return false;
            }

            if (!keys.Contains(key, StringComparer.OrdinalIgnoreCase))
                keys.Add(key);
        }

        return true;
    }

    /// <summary>按调色板字段名取色（大小写不敏感）。名字不认识时返回透明色，插件自己决定怎么兜底。</summary>
    private static Color ResolveColor(ThemePalette palette, string? key)
        => key != null && ColorAccessors.TryGetValue(key.Trim(), out var accessor) ? accessor(palette) : Colors.Transparent;
}
