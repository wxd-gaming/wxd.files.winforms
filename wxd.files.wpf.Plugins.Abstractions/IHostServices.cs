using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace wxd.files.wpf.Plugins;

/// <summary>
/// 宿主提供给插件的全部能力。插件不引用宿主程序集，只能通过这里的服务访问宿主——
/// 这是"只发插件不更新主程序"能成立的前提：宿主内部实现可以自由重构，只要这些接口不变。
/// </summary>
public interface IHostServices
{
    /// <summary>主题服务：读取当前皮肤令牌、订阅主题变化。</summary>
    IThemeService Theme { get; }

    /// <summary>控件工厂：按宿主视觉规范创建按钮/输入框/编辑器等，保证插件与宿主外观一致。</summary>
    IUiFactory Ui { get; }

    /// <summary>轻提示服务。</summary>
    IToastService Toast { get; }

    /// <summary>模态对话框服务。</summary>
    IAlertService Alert { get; }

    /// <summary>窗口服务：单例窗口复用、Owner 规则、注册随主窗退出的窗口。</summary>
    IWindowService Windows { get; }

    /// <summary>插件专属存储：读写插件自己的配置文件与数据。</summary>
    IPluginStorage Storage { get; }

    /// <summary>宿主全局设置（只读视图），插件需要与宿主保持一致的那几项。</summary>
    IHostSettings Settings { get; }

    /// <summary>日志服务：写入宿主的插件日志，便于排查加载与运行问题。</summary>
    IPluginLog Log { get; }
}

/// <summary>提示级别。</summary>
public enum PluginToastKind
{
    /// <summary>普通信息。</summary>
    Info,

    /// <summary>警告。</summary>
    Warning,

    /// <summary>错误。</summary>
    Error,
}

/// <summary>轻提示服务。</summary>
public interface IToastService
{
    /// <summary>在屏幕右下角弹出轻提示。</summary>
    void Show(string message, PluginToastKind kind = PluginToastKind.Warning, int durationMs = 2000);

    /// <summary>把多行文本压成单行并截断，用于提示框里的异常消息。</summary>
    string Shorten(string? text, int max = 160);
}

/// <summary>模态对话框服务。宿主统一实现，插件不要自己弹 MessageBox。</summary>
public interface IAlertService
{
    /// <summary>提示框。</summary>
    void Show(string message, string title = "提示", Window? owner = null);

    /// <summary>错误框，可附带异常详情。</summary>
    void ShowError(string message, string title = "错误", Exception? exception = null, Window? owner = null);

    /// <summary>确认框，返回用户是否点了确定。</summary>
    bool Confirm(string message, string title = "确认", Window? owner = null);
}

/// <summary>窗口服务。封装宿主已经踩过坑的三条规则：单例复用、Owner 规则、退出收尾。</summary>
public interface IWindowService
{
    /// <summary>主窗口。主窗收起到托盘时仍非 null，但其 IsVisible 为 false。</summary>
    Window? MainWindow { get; }

    /// <summary>
    /// 取得可用的 Owner。宿主主窗可见时返回主窗，否则返回 null——
    /// 插件把 null 赋给 <see cref="Window.Owner"/> 是安全的，但绝不能在主窗隐藏时强行设置 Owner，
    /// 否则从托盘打开的插件窗口会跟着被隐藏。
    /// </summary>
    Window? GetOwner();

    /// <summary>
    /// 显示单例窗口：同 <paramref name="key"/> 的窗口已存在时激活它（必要时从最小化恢复）而非新建。
    /// 宿主按 key 记账，窗口关闭后自动解除。
    /// </summary>
    void ShowSingleton(string key, Func<Window> factory);

    /// <summary>显示普通窗口，自动套用 Owner 规则与主题。</summary>
    void Show(Window window);

    /// <summary>模态显示对话框，自动套用 Owner 规则与主题。</summary>
    void ShowDialog(Window dialog);

    /// <summary>
    /// 登记一个需随主窗退出而关闭的窗口。宿主主窗真正退出时会关闭所有登记窗口，
    /// 否则残留的顶层窗口会挂住进程。隐藏到托盘不会触发。
    /// </summary>
    void TrackForExit(Window window);
}

/// <summary>宿主全局设置的只读视图。只暴露插件确实需要与宿主保持一致的那几项。</summary>
public interface IHostSettings
{
    /// <summary>是否显示隐藏文件与文件夹。插件的文件列表应遵循同一口径。</summary>
    bool ShowHiddenFiles { get; }
}

/// <summary>插件日志服务。写入宿主的插件日志文件。</summary>
public interface IPluginLog
{
    /// <summary>记录普通信息。</summary>
    void Info(string message);

    /// <summary>记录警告。</summary>
    void Warn(string message);

    /// <summary>记录错误，可附带异常。</summary>
    void Error(string message, Exception? ex = null);
}

/// <summary>主题服务。插件的 XAML 一律用 <c>{DynamicResource Tk.xxx}</c> 取色，即可自动跟随皮肤与明暗切换。</summary>
public interface IThemeService
{
    /// <summary>当前是否深色。</summary>
    bool IsDark { get; }

    /// <summary>主题修订号，每次主题变化递增。插件可用于判断是否需要重算缓存。</summary>
    int Revision { get; }

    /// <summary>界面字体。</summary>
    FontFamily UiFont { get; }

    /// <summary>标题字体。</summary>
    FontFamily HeadFont { get; }

    /// <summary>等宽字体。</summary>
    FontFamily MonoFont { get; }

    /// <summary>代码字体（与等宽同族，语法着色场景用）。</summary>
    FontFamily CodeFont { get; }

    /// <summary>正文字号（px）。</summary>
    double BodySize { get; }

    /// <summary>列表字号（px）。</summary>
    double ListSize { get; }

    /// <summary>标题字号（px）。</summary>
    double TitleSize { get; }

    /// <summary>说明文字字号（px）。</summary>
    double CaptionSize { get; }

    /// <summary>等宽字号（px）。</summary>
    double MonoSize { get; }

    /// <summary>代码字号（px）。</summary>
    double CodeSize { get; }

    /// <summary>当前皮肤是否为「密集工具」档（行内边距更小）。</summary>
    bool IsDenseSkin { get; }

    /// <summary>标准行高（px），随用户字号档位缩放。</summary>
    int RowHeight { get; }

    /// <summary>标准按钮高（px），随用户字号档位缩放。</summary>
    int ButtonHeight { get; }

    /// <summary>当前主题的调色板快照。</summary>
    ThemePalette Palette { get; }

    /// <summary>
    /// 外观变化后触发：皮肤、明暗、字号档位，以及壁纸遮罩开关。
    /// 插件必须成对订阅与退订（窗口 Closed 时退订），否则窗口关了仍会被回调。
    /// </summary>
    event Action? Changed;

    /// <summary>按调色板颜色选出可读的前景色（黑或白）。</summary>
    Color BestTextOn(Color background);

    /// <summary>
    /// 把前景色沿黑/白方向按需微调，保证压在 <paramref name="background"/> 上达到最低对比度；已达标则原样返回。
    /// 插件自己做语法着色时必须过这一道，否则换皮肤后文字会糊在底色上。
    /// </summary>
    Color EnsureContrast(Color foreground, Color background, double min = 4.6);

    /// <summary>语义前景色：深色模式下提亮，保持和底色的对比。</summary>
    Color Signal(Color color);

    /// <summary>
    /// 语义单元格底色：把一个「浅色皮肤下好看」的高亮色（改过的浅红、重复的浅黄等）
    /// 向当前表面色靠拢，直到压在其上的正文与选中文字都达到 AA 4.6:1（浅色提亮、深色压暗）。
    /// 插件自己做差异着色、标记底色时一律过这一道，不要写死颜色——否则换皮肤后文字会糊在底色上。
    /// </summary>
    Color CellTint(Color pastel);

    /// <summary>给窗口套用宿主的深色标题栏与背景规则。插件窗口创建后应调用一次。</summary>
    void AttachWindow(Window window);

    /// <summary>
    /// 只给窗口套用宿主的深色标题栏（不改背景）。窗口句柄要在 <c>OnSourceInitialized</c> 之后才有，
    /// 所以需要「先建窗、后补标题栏」的窗口用这个，而不是再调一次 <see cref="AttachWindow"/>——
    /// 后者会重复登记壁纸遮罩绑定。
    /// </summary>
    void ApplyCaption(Window window);
}

/// <summary>主题调色板快照。字段名与宿主 <c>Tk.*</c> 资源键一一对应，便于插件在代码里取色。</summary>
public sealed class ThemePalette
{
    /// <summary>窗口底色（<c>Tk.Window</c>）。</summary>
    public required Color Window { get; init; }

    /// <summary>顶栏/底栏底色（<c>Tk.Chrome</c>）。</summary>
    public required Color Chrome { get; init; }

    /// <summary>卡片/面板底色（<c>Tk.Surface</c>）。</summary>
    public required Color Surface { get; init; }

    /// <summary>边框色（<c>Tk.Border</c>）。</summary>
    public required Color Border { get; init; }

    /// <summary>分隔线色（<c>Tk.Divider</c>）。</summary>
    public required Color Divider { get; init; }

    /// <summary>表头底色（<c>Tk.Header</c>）。</summary>
    public required Color Header { get; init; }

    /// <summary>正文文字色（<c>Tk.Text</c>）。</summary>
    public required Color Text { get; init; }

    /// <summary>次要文字色（<c>Tk.Muted</c>）。</summary>
    public required Color Muted { get; init; }

    /// <summary>强调色（<c>Tk.Accent</c>）。</summary>
    public required Color Accent { get; init; }

    /// <summary>选中底色（<c>Tk.Selection</c>）。</summary>
    public required Color Selection { get; init; }

    /// <summary>选中项文字色（<c>Tk.SelectionText</c>）。</summary>
    public required Color SelectionText { get; init; }

    /// <summary>悬停底色（<c>Tk.Hover</c>）。</summary>
    public required Color Hover { get; init; }

    /// <summary>斑马纹底色（<c>Tk.Zebra</c>）。</summary>
    public required Color Zebra { get; init; }

    /// <summary>网格线色（<c>Tk.GridLine</c>）。</summary>
    public required Color GridLine { get; init; }

    /// <summary>危险/错误色（<c>Tk.Danger</c>）。</summary>
    public required Color Danger { get; init; }

    /// <summary>通用圆角半径（px）。自绘控件用。</summary>
    public required int Radius { get; init; }

    /// <summary>当前皮肤是否绘制表格网格线。宿主皮肤可关掉它，插件的表格应遵循同一口径。</summary>
    public bool ShowGridLines { get; init; } = true;

    /// <summary>当前皮肤是否启用斑马纹底色。宿主皮肤可关掉它，插件的表格应遵循同一口径。</summary>
    public bool ZebraOn { get; init; } = true;

    /// <summary>强调色做填充（按钮/选中页签底）时压在其上的文字色，宿主统一用白。</summary>
    public Color AccentText { get; init; }

    /// <summary>强调色做文字前景时用的版本（与填充底色分开校准）。</summary>
    public Color AccentFg { get; init; }

    /// <summary>危险色做文字前景时用的版本（与填充底色分开校准）。</summary>
    public Color DangerFg { get; init; }

    /// <summary>行号/行头底色。</summary>
    public Color RowHead { get; init; }

    /// <summary>链接文字色。</summary>
    public Color Link { get; init; }

    /// <summary>标记（命中、书签等）底色。</summary>
    public Color Mark { get; init; }

    /// <summary>单元格左右内边距（px）。自绘表格用。</summary>
    public int CellPadX { get; init; } = 6;

    /// <summary>皮肤基准字号（px）。插件按它与用户字号档位换算行高。</summary>
    public double FontSizePx { get; init; } = 12;

    /// <summary>当前皮肤是否在行首画强调色竖条。</summary>
    public bool LeftAccent { get; init; } = true;

    /// <summary>当前皮肤表头是否填底色。</summary>
    public bool HeaderFill { get; init; } = true;
}

/// <summary>控件工厂。所有控件都套用宿主主题样式，插件不要自己写样式。</summary>
public interface IUiFactory
{
    /// <summary>标准行高（px）。</summary>
    int RowHeight { get; }

    /// <summary>按文字量宽的圆角按钮。</summary>
    Button MakeButton(string text, bool primary = false, Thickness? margin = null);

    /// <summary>扁平按钮（内边距更小）。</summary>
    Button MakeFlatButton(string text, Thickness? margin = null);

    /// <summary>带占位符的圆角输入框。</summary>
    IPluginField MakeField(string placeholder, double width, Thickness? margin = null, double? height = null);

    /// <summary>复选框。</summary>
    CheckBox MakeCheckBox(string text, double top = 0);

    /// <summary>单选框。</summary>
    RadioButton MakeRadio(string text);

    /// <summary>下拉框。</summary>
    ComboBox MakeCombo(double width, Thickness? margin = null, System.Collections.IEnumerable? items = null);

    /// <summary>等宽多行编辑器。</summary>
    TextBox MakeEditor(bool readOnly = false);

    /// <summary>给内容加描边底板。</summary>
    Border Bordered(UIElement content, Thickness? margin = null);

    /// <summary>次要说明文字。</summary>
    TextBlock MakeHint(string text, Thickness? margin = null);

    /// <summary>标签文字。</summary>
    TextBlock MakeLabel(string text, bool muted = false, bool bold = false, Thickness? margin = null);

    /// <summary>把文字切成错误态或常态配色。</summary>
    void SetErrorText(TextBlock target, bool error);

    /// <summary>按正文字体量文字宽度（px）。</summary>
    double MeasureText(string text);

    /// <summary>按文字量出按钮宽度（px），留足内边距避免裁字。</summary>
    double FitWidth(string text, double minWidth = 52);

    /// <summary>取宿主样式资源。</summary>
    Style Style(string key);

    /// <summary>给面板套用内容区底色（含壁纸遮罩规则）。</summary>
    void ApplyPanelBackdrop(Control target);
}

/// <summary>带占位符的输入框。宿主返回的实现已套好主题样式。</summary>
public interface IPluginField
{
    /// <summary>承载输入框与占位文字的容器。</summary>
    Grid Host { get; }

    /// <summary>实际输入框，插件直接挂事件与读写。</summary>
    TextBox Edit { get; }

    /// <summary>占位文字。</summary>
    string Placeholder { get; set; }
}
