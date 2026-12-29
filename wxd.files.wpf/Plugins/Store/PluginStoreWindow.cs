using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using wxd.files.winforms;
using wxd.files.wpf.Plugins;
using wxd.files.wpf.Plugins.Store;

namespace wxd.files.wpf;

/// <summary>
/// 插件商店：卡片网格 + 按分类分组（已安装/可更新的插件留在原分类里，状态标在卡片上），搜索与筛选实时生效。
///
/// 数据是「仓库条目 ∪ 本机已装插件」的并集——仓库拉不到时（断网、没发布索引）本机插件照样能管理。
/// 卡片右侧按钮直接装或更新；点卡片本身打开详情（卸载、启用/禁用、目录、主页都在详情里）。
/// 已加载的插件不能在运行期替换或删除：更新与卸载会登记为待生效，重启后应用（见 PluginStoreService）。
/// </summary>
internal sealed class PluginStoreWindow : Window
{
    /// <summary>卡片行。属性必须是 public——WPF 绑定按属性路径反射取值。</summary>
    internal sealed class Row : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public string Id { get; init; } = "";
        public CatalogEntry? Entry { get; init; }
        public PluginLoadResult? Installed { get; init; }
        public InstallRecord? Record { get; init; }
        public PendingOp? Pending { get; init; }

        public string Name { get; init; } = "";
        public string Version { get; init; } = "";
        public string Category { get; init; } = "";
        public string Author { get; init; } = "";
        public string Description { get; init; } = "";
        public string ReleaseNotes { get; init; } = "";
        public string Homepage { get; init; } = "";
        public string UpdatedAt { get; init; } = "";
        public string BundleText { get; init; } = "";
        public string SourceText { get; init; } = "";
        public string SearchText { get; init; } = "";
        public string StateText { get; init; } = "";
        public string Initial { get; init; } = "";
        public bool UpdateAvailable { get; init; }

        /// <summary>仓库有更新版本且还没下载待重启——需要用户点「更新」的行。</summary>
        public bool NeedsUpdate => UpdateAvailable && Pending == null;
        public bool Enabled { get; init; } = true;

        /// <summary>基础组件：随主程序附带、宿主强依赖，商店不提供卸载与禁用。</summary>
        public bool Required { get; init; }

        public Brush FallbackBrush { get; init; } = Brushes.Gray;

        /// <summary>名称右侧的小标签（内置 / 本地导入 / 已禁用 / 待重启…），空则不显示。</summary>
        public string TagText { get; init; } = "";

        /// <summary>版本与安装时间：v1.0.0 · 安装于 2026-12-28 16:29；可更新时 v1.0.0 → v1.2.0。</summary>
        public string MetaText { get; init; } = "";

        /// <summary>卡片右侧按钮：未安装是「+」，可更新是「更新」，已装最新是「✓」（不可点）。</summary>
        public string ActionText { get; init; } = "";

        public double ActionWidth { get; init; } = 28;

        public bool ActionEnabled { get; init; }

        private ImageSource? _icon;

        /// <summary>仓库图标；没取到时用首字色块顶替。</summary>
        public ImageSource? Icon
        {
            get => _icon;
            set
            {
                _icon = value;
                Raise(nameof(Icon));
                Raise(nameof(IconVisibility));
                Raise(nameof(FallbackVisibility));
            }
        }

        public Visibility IconVisibility => _icon != null ? Visibility.Visible : Visibility.Collapsed;

        public Visibility FallbackVisibility => _icon != null ? Visibility.Collapsed : Visibility.Visible;

        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>一个分组：标题 + 卡片。</summary>
    private sealed class Section
    {
        public string Title { get; init; } = "";
        public List<Row> Rows { get; init; } = new();
    }

    private const double CardWidth = 360;
    private const int SectionPreviewCount = 6;

    private static readonly Color[] Palette =
    {
        Color.FromRgb(0x4C, 0x8B, 0xF5),
        Color.FromRgb(0x34, 0xA8, 0x53),
        Color.FromRgb(0xF2, 0x9B, 0x38),
        Color.FromRgb(0xAB, 0x47, 0xBC),
        Color.FromRgb(0xE5, 0x73, 0x73),
        Color.FromRgb(0x26, 0xA6, 0x9A),
    };

    private readonly ToolField _search;
    private readonly ComboBox _category;
    private readonly ComboBox _state;
    private readonly StackPanel _sectionsHost = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _count = new();
    private readonly Border _updateBanner;
    private readonly TextBlock _updateBannerText;
    private readonly ThemeProgressBar _progress = new();
    private readonly Button _btnRestart;

    private readonly bool _autoFetch;
    private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);

    private CatalogIndex? _catalog;
    private StoreSource? _source;
    private List<Row> _rows = new();
    private bool _busy;

    /// <summary>自检用：当前渲染出来的卡片数。</summary>
    internal int RenderedCardCount { get; private set; }

    /// <summary>自检用：同一条插件被放进多个分组的次数，必须恒为 0。</summary>
    internal int DuplicateCardCount { get; private set; }

    /// <summary>自检用：按第一行造一个详情窗（不弹模态，方便离屏截图）。</summary>
    internal PluginDetailWindow? CreateDetailForSelfTest()
    {
        var row = _rows.FirstOrDefault();
        return row == null ? null : new PluginDetailWindow(row, _catalog, _source);
    }

    public PluginStoreWindow(bool autoFetch = true)
    {
        _autoFetch = autoFetch;

        Title = "插件商店";
        Width = 1200;
        Height = 720;
        MinWidth = 900;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(StyleProperty, "TkWindow");

        var root = new DockPanel { LastChildFill = true };

        // ==================== 顶栏：搜索 + 筛选 + 操作 ====================
        var top = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(16, 10, 16, 8) };
        top.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
        top.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
        DockPanel.SetDock(top, Dock.Top);
        var topStack = new StackPanel();

        var searchRow = new StackPanel { Orientation = Orientation.Horizontal };
        var title = new TextBlock { Text = "插件商店", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        title.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
        title.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeLarge");
        title.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");

        _search = ToolUi.MakeField("搜索名称、作者、说明、标签", 320, new Thickness(0, 0, 8, 0));
        _category = ToolUi.MakeCombo(150, new Thickness(0, 0, 8, 0), new[] { "全部分类" });
        _category.SelectedIndex = 0;
        _state = ToolUi.MakeCombo(120, new Thickness(0, 0, 8, 0), new[] { "全部", "已安装", "可更新", "未安装" });
        _state.SelectedIndex = 0;

        searchRow.Children.Add(title);
        searchRow.Children.Add(_search);
        searchRow.Children.Add(_category);
        searchRow.Children.Add(_state);

        var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        actionRow.Children.Add(MakeBarButton("刷新", () => _ = RefreshAsync()));
        actionRow.Children.Add(MakeBarButton("仓库设置…", OnSources));
        actionRow.Children.Add(MakeBarButton("导入本地插件…", OnImport));
        actionRow.Children.Add(MakeBarButton("打开插件目录", OnOpenPluginsRoot));
        var btnOrder = MakeBarButton("调整顺序…", OnOrder);
        btnOrder.ToolTip = "拖拽调整插件在顶栏、窗格底栏、窗格菜单与托盘菜单里的先后顺序";
        actionRow.Children.Add(btnOrder);
        _btnRestart = MakeBarButton("重启程序", OnRestart);
        // 常驻显示：刚安装/刚启用禁用的插件同样是「待重启」，但它们不进待生效队列
        // （本次启动没加载过，不存在运行期替换问题），只看队列的话按钮会一直不出现。
        _btnRestart.ToolTip = "重启主程序，让新安装、更新、卸载或启用/禁用的插件生效";
        actionRow.Children.Add(_btnRestart);

        topStack.Children.Add(searchRow);
        topStack.Children.Add(actionRow);
        top.Child = topStack;
        root.Children.Add(top);

        // ==================== 更新提示条：有可更新插件时常驻在顶栏下方 ====================
        // 卡片本身也在原分类里，但「有没有更新」要一眼能看到：提示条列出数量与插件名，并提供一键全部更新
        _updateBanner = new Border
        {
            Visibility = Visibility.Collapsed,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(16, 7, 16, 7),
        };
        _updateBanner.SetResourceReference(Border.BackgroundProperty, "Tk.Selection");
        _updateBanner.SetResourceReference(Border.BorderBrushProperty, "Tk.Accent");
        DockPanel.SetDock(_updateBanner, Dock.Top);

        var bannerGrid = new Grid();
        bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _updateBannerText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 12, 0),
        };
        _updateBannerText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
        _updateBannerText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
        _updateBannerText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.SelectionText");
        Grid.SetColumn(_updateBannerText, 0);

        var bannerButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var btnUpdateAll = ToolUi.MakeButton("全部更新", primary: true, margin: new Thickness(0, 0, 6, 0));
        btnUpdateAll.ToolTip = "依次下载并校验所有可更新插件的整包，重启后生效";
        btnUpdateAll.Click += (_, _) => _ = UpdateAllAsync();
        var btnOnlyUpdates = ToolUi.MakeButton("只看可更新", margin: new Thickness(0));
        btnOnlyUpdates.ToolTip = "把列表筛选为「可更新」";
        btnOnlyUpdates.Click += (_, _) => ShowOnlyUpdates();
        bannerButtons.Children.Add(btnUpdateAll);
        bannerButtons.Children.Add(btnOnlyUpdates);
        Grid.SetColumn(bannerButtons, 1);

        bannerGrid.Children.Add(_updateBannerText);
        bannerGrid.Children.Add(bannerButtons);
        _updateBanner.Child = bannerGrid;
        root.Children.Add(_updateBanner);

        // ==================== 底栏：状态 + 进度 ====================
        var bottom = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(16, 8, 16, 8) };
        bottom.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
        bottom.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
        DockPanel.SetDock(bottom, Dock.Bottom);
        var bottomGrid = new Grid();
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _status.TextWrapping = TextWrapping.Wrap;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
        _status.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
        _status.Text = "正在准备…";
        Grid.SetColumn(_status, 0);

        _progress.Width = 160;
        _progress.Height = 10;
        _progress.Margin = new Thickness(12, 0, 0, 0);
        _progress.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_progress, 1);

        _count.Margin = new Thickness(12, 0, 0, 0);
        _count.VerticalAlignment = VerticalAlignment.Center;
        _count.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
        _count.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
        _count.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
        Grid.SetColumn(_count, 2);

        bottomGrid.Children.Add(_status);
        bottomGrid.Children.Add(_progress);
        bottomGrid.Children.Add(_count);
        bottom.Child = bottomGrid;
        root.Children.Add(bottom);

        // ==================== 主体：分组卡片网格 ====================
        var body = new Border { Padding = new Thickness(16, 8, 16, 12) };
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        scroll.Content = _sectionsHost;
        body.Child = scroll;
        root.Children.Add(body);

        Content = root;
        AppBackground.AttachWindow(this);

        // 筛选事件必须等全部控件建好再挂：ApplyFilter 会重建卡片，构造中途触发会碰到还没赋值的控件。
        _search.Edit.TextChanged += (_, _) => ApplyFilter();
        _category.SelectionChanged += (_, _) => ApplyFilter();
        _state.SelectionChanged += (_, _) => ApplyFilter();

        Loaded += async (_, _) =>
        {
            RebuildRows();
            if (_autoFetch) await RefreshAsync();
            else _status.Text = "未获取仓库索引：本机已装插件仍可管理（点「刷新」重试）";
        };
    }

    private Button MakeBarButton(string text, Action act)
    {
        var btn = ToolUi.MakeButton(text, margin: new Thickness(0, 0, 6, 0));
        btn.Click += (_, _) => act();
        return btn;
    }

    // ==================== 数据 ====================

    /// <summary>拉仓库索引并重建卡片。自检也会直接调它（配合只留本地源，全程不联网）。</summary>
    internal async Task RefreshAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            _status.Text = "正在获取仓库索引…";
            var fetched = await PluginStoreService.Instance.FetchCatalogAsync();

            _catalog = fetched.Index;
            _source = fetched.Source;

            _status.Text = fetched.Ok
                ? $"来源：{fetched.SourceName}，仓库共 {_catalog!.Plugins.Count} 个插件{BuildBundleNote(_catalog)}"
                : "未能获取仓库索引（仍可管理本机已装插件）：" + string.Join("；", fetched.Errors);
        }
        catch (Exception ex)
        {
            _status.Text = "获取仓库索引失败：" + ex.Message;
        }
        finally
        {
            _busy = false;
        }

        RebuildRows();
        _ = LoadIconsAsync();
    }

    private void RebuildRows()
    {
        var snapshot = PluginHost.Instance.Snapshot();

        var installedById = new Dictionary<string, PluginLoadResult>(StringComparer.OrdinalIgnoreCase);
        foreach (var result in snapshot)
        {
            string? id = result.Manifest?.Id;
            if (string.IsNullOrWhiteSpace(id)) continue;
            if (!installedById.ContainsKey(id)) installedById[id] = result;
        }

        var rows = new List<Row>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (_catalog != null)
        {
            foreach (var entry in _catalog.Plugins)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Id)) continue;
                if (!seen.Add(entry.Id)) continue;
                installedById.TryGetValue(entry.Id, out var installed);
                rows.Add(MakeRow(entry, installed));
            }
        }

        // 仓库里没有的本机插件（手工导入）也要能管
        foreach (var pair in installedById)
        {
            if (!seen.Add(pair.Key)) continue;
            rows.Add(MakeRow(null, pair.Value));
        }

        _rows = rows;
        RebuildCategories();
        UpdateBanner();
        ApplyFilter();
    }

    /// <summary>更新提示条：只统计还没下载待重启的可更新插件，隐藏时整条不占位。</summary>
    private void UpdateBanner()
    {
        var updates = _rows.Where(r => r.NeedsUpdate).ToList();
        if (updates.Count == 0)
        {
            _updateBanner.Visibility = Visibility.Collapsed;
            _updateBanner.ToolTip = null;
            return;
        }

        var parts = updates.Take(3).Select(r =>
            $"{r.Name} v{r.Installed?.Manifest?.Version} → v{r.Entry?.Version}");
        string list = string.Join("、", parts) + (updates.Count > 3 ? $" 等 {updates.Count} 个" : "");
        _updateBannerText.Text = $"有 {updates.Count} 个插件可更新：{list}";
        _updateBanner.ToolTip = string.Join("\n", updates.Select(r =>
            $"{r.Name}：v{r.Installed?.Manifest?.Version} → v{r.Entry?.Version}"));
        _updateBanner.Visibility = Visibility.Visible;
    }

    /// <summary>把筛选切到「可更新」，同时清掉搜索与分类过滤，免得其它条件把更新项挡掉。</summary>
    private void ShowOnlyUpdates()
    {
        if ((_search.Edit.Text ?? "").Length > 0) _search.Edit.Text = "";
        if (_category.SelectedIndex > 0) _category.SelectedIndex = 0;
        _state.SelectedItem = "可更新";
    }

    private Row MakeRow(CatalogEntry? entry, PluginLoadResult? installed)
    {
        var service = PluginStoreService.Instance;
        string id = entry?.Id ?? installed?.Manifest?.Id ?? "";
        var record = service.FindRecord(id);
        var pending = service.FindPending(id);

        bool updateAvailable = entry != null
                               && installed?.Manifest != null
                               && PluginStoreService.IsNewer(entry.Version, installed.Manifest.Version);

        string name = entry?.Name ?? installed?.Manifest?.Name ?? installed?.DisplayName ?? id;
        string installedVersion = installed?.Manifest?.Version ?? "";
        string version = updateAvailable
            ? $"{installedVersion} → {entry!.Version}"
            : (installedVersion.Length > 0 ? installedVersion : entry?.Version ?? "-");

        // 卡片上的版本行：当前版本（已装取清单版本，未装取仓库版本）；可更新时带上目标版本
        string currentVersion = installedVersion.Length > 0 ? installedVersion : entry?.Version ?? "";
        string versionPart = currentVersion.Length == 0
            ? ""
            : updateAvailable ? $"v{currentVersion} → v{entry!.Version}" : $"v{currentVersion}";
        string installedAt = BuildInstalledAt(record, installed);
        string metaText = versionPart
                          + (versionPart.Length > 0 && installedAt.Length > 0 ? " · " : "")
                          + (installedAt.Length > 0 ? "安装于 " + installedAt : "");

        string category = entry?.Category ?? (installed != null ? "本地导入" : "未分类");
        string author = entry?.Author ?? installed?.Manifest?.Author ?? "";
        string description = entry?.Description ?? installed?.Manifest?.Description ?? "";
        bool required = installed?.Manifest?.Required == true;
        bool enabled = required || string.IsNullOrEmpty(id) || PluginStateStore.IsEnabled(id);

        var search = new StringBuilder();
        search.Append(name).Append(' ').Append(author).Append(' ').Append(description)
              .Append(' ').Append(category).Append(' ').Append(id);
        if (entry != null) search.Append(' ').Append(string.Join(' ', entry.Tags));

        return new Row
        {
            Id = id,
            Entry = entry,
            Installed = installed,
            Record = record,
            Pending = pending,
            Name = name,
            Version = version,
            Category = category,
            Author = author,
            Description = description,
            ReleaseNotes = entry?.ReleaseNotes ?? "",
            Homepage = entry?.Homepage ?? "",
            UpdatedAt = entry?.UpdatedAt ?? "",
            BundleText = entry != null ? BuildBundleNote(_catalog) : "",
            SourceText = record != null ? record.Source : (installed != null ? "本地导入" : ""),
            SearchText = search.ToString().ToLowerInvariant(),
            StateText = BuildStateText(installed, pending, updateAvailable, enabled),
            Initial = string.IsNullOrEmpty(name) ? "?" : name.Substring(0, 1).ToUpperInvariant(),
            UpdateAvailable = updateAvailable,
            Enabled = enabled,
            Required = required,
            FallbackBrush = PickBrush(id),
            TagText = BuildTagText(entry, installed, pending, enabled, required, updateAvailable),
            MetaText = metaText,
            ActionText = pending != null
                ? (pending.Op == "uninstall" ? "待卸载" : "待重启")
                : (installed == null ? "+" : (updateAvailable ? "更新" : "✓")),
            ActionWidth = pending != null ? 56 : (installed == null || !updateAvailable ? 28 : 56),
            ActionEnabled = pending == null && entry != null && (installed == null || updateAvailable),
        };
    }

    private static string BuildStateText(PluginLoadResult? installed, PendingOp? pending, bool updateAvailable, bool enabled)
    {
        if (installed == null) return "未安装";
        if (pending != null) return pending.Op == "uninstall" ? "待重启卸载" : "已下载，待重启";
        if (!enabled) return "已禁用，重启后生效";
        if (updateAvailable) return "可更新";
        return installed.State switch
        {
            PluginLoadState.Loaded => "已启用",
            PluginLoadState.Disabled => "已禁用",
            PluginLoadState.PendingRestart => "待重启",
            PluginLoadState.IncompatibleApi => "契约不兼容",
            PluginLoadState.EntryNotFound => "入口缺失",
            PluginLoadState.ManifestInvalid => "清单无效",
            _ => "加载失败",
        };
    }

    private static string BuildTagText(CatalogEntry? entry, PluginLoadResult? installed, PendingOp? pending, bool enabled, bool required, bool updateAvailable)
    {
        if (installed == null) return "";
        if (!enabled) return "已禁用";
        if (pending != null) return pending.Op == "uninstall" ? "待重启卸载" : "待重启更新";
        if (installed.State == PluginLoadState.PendingRestart) return "待重启";
        if (installed.State is PluginLoadState.IncompatibleApi
            or PluginLoadState.EntryNotFound
            or PluginLoadState.ManifestInvalid
            or PluginLoadState.Failed) return "异常";
        if (updateAvailable) return "可更新";
        if (required) return "基础组件";
        if (entry == null) return "本地导入";
        return installed.Manifest?.BuiltIn == true ? "内置" : "已安装";
    }

    /// <summary>
    /// 安装时间：取安装记录里的 InstalledAt；内置与本地导入没有安装记录，
    /// 用插件目录的创建时间兜底。输出到分钟（yyyy-MM-dd HH:mm），拿不到返回空。
    /// </summary>
    private static string BuildInstalledAt(InstallRecord? record, PluginLoadResult? installed)
    {
        string raw = record?.InstalledAt ?? "";
        if (raw.Length == 0 && installed != null && !string.IsNullOrEmpty(installed.Directory))
        {
            try
            {
                if (Directory.Exists(installed.Directory))
                    raw = Directory.GetCreationTime(installed.Directory).ToString("yyyy-MM-dd HH:mm:ss");
            }
            catch
            {
                raw = "";
            }
        }
        return raw.Length >= 16 ? raw.Substring(0, 16) : "";
    }

    private void RebuildCategories()
    {
        string current = ToolUi.ComboText(_category);

        var categories = _rows
            .Select(r => r.Category)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _category.Items.Clear();
        _category.Items.Add("全部分类");
        foreach (string category in categories) _category.Items.Add(category);

        int index = current.Length > 0 ? _category.Items.IndexOf(current) : 0;
        _category.SelectedIndex = index >= 0 ? index : 0;
    }

    private List<Row> FilteredRows()
    {
        string keyword = (_search.Edit.Text ?? "").Trim().ToLowerInvariant();
        string category = ToolUi.ComboText(_category);
        string state = ToolUi.ComboText(_state);

        return _rows.Where(r =>
        {
            if (keyword.Length > 0 && !r.SearchText.Contains(keyword)) return false;
            if (category.Length > 0
                && category != "全部分类"
                && !string.Equals(r.Category, category, StringComparison.OrdinalIgnoreCase)) return false;
            return state switch
            {
                "已安装" => r.Installed != null,
                "可更新" => r.UpdateAvailable,
                "未安装" => r.Installed == null,
                _ => true,
            };
        }).ToList();
    }

    private void ApplyFilter()
    {
        var rows = FilteredRows();
        _count.Text = $"共 {rows.Count} 项";
        RenderSections(rows);
    }

    // ==================== 分组与卡片 ====================

    /// <summary>
    /// 只按分类分组：已安装、可更新的插件都留在它本来的分类里，安装与更新状态标在卡片上。
    /// 不再单列「可更新」「已安装」「新品推荐」这些汇总分组——同一个插件在汇总组和分类组
    /// 各出现一次，会被读成两个插件。
    /// </summary>
    private static List<Section> BuildSections(List<Row> rows)
    {
        return rows
            .GroupBy(r => string.IsNullOrWhiteSpace(r.Category) ? "未分类" : r.Category, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new Section { Title = g.Key, Rows = g.ToList() })
            .ToList();
    }

    private void RenderSections(List<Row> rows)
    {
        _sectionsHost.Children.Clear();
        RenderedCardCount = 0;

        if (rows.Count == 0)
        {
            DuplicateCardCount = 0;
            var empty = new TextBlock { Text = "没有匹配的插件", Margin = new Thickness(0, 28, 0, 0) };
            empty.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            empty.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _sectionsHost.Children.Add(empty);
            return;
        }

        var sections = BuildSections(rows);
        DuplicateCardCount = sections.Sum(s => s.Rows.Count) - sections.SelectMany(s => s.Rows).Distinct().Count();

        foreach (var section in sections)
        {
            bool expanded = _expanded.Contains(section.Title);
            bool truncated = !expanded && section.Rows.Count > SectionPreviewCount;
            var visible = truncated ? section.Rows.Take(SectionPreviewCount).ToList() : section.Rows;

            _sectionsHost.Children.Add(MakeSectionHeader(section.Title, section.Rows.Count));
            _sectionsHost.Children.Add(MakeCardGrid(visible));
            RenderedCardCount += visible.Count;

            if (truncated)
            {
                var more = ToolUi.MakeFlatButton($"查看更多（{section.Rows.Count}）", new Thickness(0, 2, 0, 6));
                more.Click += (_, _) =>
                {
                    _expanded.Add(section.Title);
                    ApplyFilter();
                };
                _sectionsHost.Children.Add(more);
            }
        }
    }

    private UIElement MakeSectionHeader(string title, int count)
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 10) };

        var text = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold };
        text.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
        text.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
        text.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");

        var number = new TextBlock
        {
            Text = count.ToString(),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        number.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
        number.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
        number.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");

        stack.Children.Add(text);
        stack.Children.Add(number);
        return stack;
    }

    private WrapPanel MakeCardGrid(IEnumerable<Row> rows)
    {
        var panel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var row in rows) panel.Children.Add(MakeCard(row));
        return panel;
    }

    /// <summary>
    /// 一张卡片：图标 + 名称/标签 + 一行说明 + 右侧操作按钮。
    /// 用代码直接建元素而不是 DataTemplate：Grid 的列定义在 FrameworkElementFactory 里加不进去，
    /// 而名称需要「星号列 + 省略号」才不会把标签挤出卡片。
    /// </summary>
    private Border MakeCard(Row row)
    {
        var card = new Border
        {
            Width = CardWidth,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 10, 8),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            // 卡片是代码建的，没有 ItemsControl 帮忙塞 DataContext：图标、名称、说明的绑定全靠它
            DataContext = row,
        };
        card.MouseEnter += (_, _) => card.SetResourceReference(Border.BackgroundProperty, "Tk.Hover");
        card.MouseLeave += (_, _) => card.Background = Brushes.Transparent;
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (!e.Handled) OpenDetail(row);
        };
        if (row.UpdateAvailable)
        {
            // 可更新的卡片加一圈强调色边框，和普通已安装卡片区分开
            card.BorderThickness = new Thickness(1);
            card.SetResourceReference(Border.BorderBrushProperty, "Tk.Accent");
        }

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 图标：仓库图标优先，取不到用首字色块
        var iconHost = new Grid { Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Center };
        var image = new Image { Stretch = Stretch.UniformToFill };
        image.SetBinding(Image.SourceProperty, new Binding(nameof(Row.Icon)));
        image.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(Row.IconVisibility)));

        var tile = new Border { CornerRadius = new CornerRadius(8) };
        tile.SetBinding(Border.BackgroundProperty, new Binding(nameof(Row.FallbackBrush)));
        tile.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(Row.FallbackVisibility)));
        var initial = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brushes.White,
            FontSize = 16,
            FontWeight = FontWeights.Bold,
        };
        initial.SetBinding(TextBlock.TextProperty, new Binding(nameof(Row.Initial)));
        tile.Child = initial;

        iconHost.Children.Add(image);
        iconHost.Children.Add(tile);
        Grid.SetColumn(iconHost, 0);

        // 文本：名称行（名称省略号 + 标签）+ 一行说明
        var textStack = new StackPanel { Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };

        var nameGrid = new Grid();
        nameGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nameGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var name = new TextBlock
        {
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        name.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
        name.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
        name.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(Row.Name)));
        Grid.SetColumn(name, 0);
        nameGrid.Children.Add(name);

        if (!string.IsNullOrEmpty(row.TagText))
        {
            var tag = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            tag.SetResourceReference(Border.BackgroundProperty, "Tk.Selection");
            var tagText = new TextBlock { Text = row.TagText, FontSize = 10 };
            tagText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            tagText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.SelectionText");
            // 「可更新」「待重启更新」用强调色实底标签，扫一眼就能看到
            bool highlightTag = row.TagText is "可更新" or "待重启更新";
            if (highlightTag)
            {
                tag.SetResourceReference(Border.BackgroundProperty, "Tk.Accent");
                tagText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.AccentText");
                tagText.FontWeight = FontWeights.SemiBold;
            }
            tag.Child = tagText;
            Grid.SetColumn(tag, 1);
            nameGrid.Children.Add(tag);
        }

        var description = new TextBlock
        {
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 3, 0, 0),
        };
        description.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
        description.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
        description.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
        description.SetBinding(TextBlock.TextProperty, new Binding(nameof(Row.Description)));

        // 版本与安装时间一行：v1.0.0 · 安装于 2026-12-28 16:29（可更新时 v1.0.0 → v1.2.0）
        var meta = new TextBlock
        {
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0),
        };
        meta.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
        meta.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
        meta.SetResourceReference(TextBlock.ForegroundProperty, row.UpdateAvailable ? "Tk.AccentFg" : "Tk.Muted");
        if (row.UpdateAvailable) meta.FontWeight = FontWeights.SemiBold;
        meta.SetBinding(TextBlock.TextProperty, new Binding(nameof(Row.MetaText)));

        textStack.Children.Add(nameGrid);
        textStack.Children.Add(meta);
        textStack.Children.Add(description);
        Grid.SetColumn(textStack, 1);

        // 操作按钮：+ / 更新 / ✓
        var action = new Button
        {
            Content = row.ActionText,
            Width = row.ActionWidth,
            Height = 26,
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = row.ActionEnabled,
            Padding = new Thickness(0),
        };
        action.SetResourceReference(FrameworkElement.StyleProperty, row.NeedsUpdate ? "TkButton" : "TkGhostButton");
        action.Click += (_, e) =>
        {
            e.Handled = true; // 别让卡片再弹详情
            OnCardAction(row);
        };
        Grid.SetColumn(action, 2);

        grid.Children.Add(iconHost);
        grid.Children.Add(textStack);
        grid.Children.Add(action);
        card.Child = grid;
        return card;
    }

    // ==================== 操作 ====================

    private void OpenDetail(Row row)
    {
        var window = new PluginDetailWindow(row, _catalog, _source) { Owner = this };
        window.ShowDialog();
        RebuildRows();
    }

    /// <summary>卡片右侧按钮：未安装直接装，可更新直接更新，已装最新则开详情。</summary>
    private async void OnCardAction(Row row)
    {
        if (_busy) return;
        if (row.Entry == null || _catalog == null || _source == null || !row.ActionEnabled)
        {
            OpenDetail(row);
            return;
        }

        _busy = true;
        try
        {
            _status.Text = $"正在下载 {row.Name}…";
            _progress.Value = 0;

            var result = await PluginStoreService.Instance.InstallAsync(_catalog, row.Entry, _source, ReportProgress);

            _status.Text = result.Message;
            if (!result.Ok) Alert.ShowError(this, result.Message, "安装插件");
        }
        catch (Exception ex)
        {
            _status.Text = "安装失败：" + ex.Message;
            Alert.ShowError(this, "安装失败：" + ex.Message, "安装插件", ex);
        }
        finally
        {
            _busy = false;
            _progress.Value = 0;
            RebuildRows();
        }
    }

    /// <summary>提示条上的「全部更新」：依次安装所有可更新插件，单个失败不影响其余。</summary>
    internal async Task UpdateAllAsync()
    {
        if (_busy || _catalog == null || _source == null) return;
        var targets = _rows.Where(r => r.NeedsUpdate && r.Entry != null).ToList();
        if (targets.Count == 0) return;

        _busy = true;
        var done = new List<string>();
        var failed = new List<string>();
        try
        {
            for (int i = 0; i < targets.Count; i++)
            {
                var row = targets[i];
                _status.Text = $"正在更新 {row.Name}（{i + 1}/{targets.Count}）…";
                _progress.Value = 0;
                var result = await PluginStoreService.Instance.InstallAsync(_catalog, row.Entry!, _source, ReportProgress);
                if (result.Ok) done.Add($"{row.Name} v{row.Entry!.Version}");
                else failed.Add($"{row.Name}：{result.Message}");
            }
        }
        catch (Exception ex)
        {
            failed.Add("更新过程异常：" + ex.Message);
        }
        finally
        {
            _busy = false;
            _progress.Value = 0;
            RebuildRows();
        }

        var sb = new StringBuilder();
        if (done.Count > 0) sb.Append($"已下载并校验通过，重启后生效：{string.Join("、", done)}");
        if (failed.Count > 0) sb.Append((sb.Length > 0 ? "；" : "") + "未完成：" + string.Join("；", failed));
        _status.Text = sb.ToString();
        if (failed.Count > 0) Alert.ShowError(this, _status.Text, "更新插件");
    }

    /// <summary>
    /// 安装进度回调。服务内部用了 ConfigureAwait(false)，回调很可能来自后台线程，
    /// 而 IsLoaded 这类 UI 成员只能在 UI 线程读——先判线程再碰 UI，窗口已关就丢弃。
    /// </summary>
    private void ReportProgress(int percent)
    {
        try
        {
            if (!Dispatcher.CheckAccess())
            {
                if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
                Dispatcher.BeginInvoke(new Action(() => ReportProgress(percent)));
                return;
            }
            if (!IsLoaded) return;
            _progress.Value = percent;
        }
        catch (TaskCanceledException)
        {
            // 窗口已关闭、调度器已停：进度条不必再更新，不影响安装本身
        }
    }

    private void OnOpenPluginsRoot()
    {
        try
        {
            Directory.CreateDirectory(PluginHost.PluginsRoot);
            Process.Start(new ProcessStartInfo(PluginHost.PluginsRoot) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Alert.ShowError(this, "无法打开插件目录：" + ex.Message, "插件商店", ex);
        }
    }

    private void OnImport()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择插件目录（目录内须含 plugin.json）",
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != true) return;

        var result = PluginStoreService.Instance.ImportLocal(dialog.FolderName);
        _status.Text = result.Message;
        if (!result.Ok) Alert.ShowError(this, result.Message, "导入插件");
        RebuildRows();
    }

    private void OnSources()
    {
        var window = new PluginStoreSourcesWindow { Owner = this };
        window.ShowDialog();
        _ = RefreshAsync();
    }

    /// <summary>调整插件在各注入点里的显示顺序。保存后宿主立即重排，不需要重启。</summary>
    private void OnOrder()
    {
        var window = new PluginOrderWindow { Owner = this };
        window.ShowDialog();
    }

    private void OnRestart()
    {
        // 有待生效的操作就说明为什么要重启；没有也允许重启（插件加载状态异常时用户往往就想重启一次）
        bool needsRestart = PluginStoreService.Instance.Pending.Count > 0
                            || _rows.Any(r => r.Pending != null
                                              || r.Installed?.State == PluginLoadState.PendingRestart
                                              || r.StateText.Contains("重启"));
        string message = needsRestart
            ? "有插件操作要重启后才生效（安装、更新、卸载或启用/禁用）。\n\n现在重启程序？"
            : "当前没有待生效的插件操作。\n\n仍然重启程序？";
        if (Alert.ShowConfirm(this, message, "重启程序") != MessageBoxResult.Yes)
            return;

        PluginStoreService.Instance.RestartApp();
    }

    // ==================== 图标 ====================

    private async Task LoadIconsAsync()
    {
        if (_source == null) return;
        var client = new PluginStoreClient(_source);

        foreach (var row in _rows.ToList())
        {
            string? iconUrl = row.Entry?.IconUrl;
            if (string.IsNullOrWhiteSpace(iconUrl)) continue;

            try
            {
                var bytes = await client.TryFetchIconAsync(iconUrl);
                var image = ToImage(bytes);
                if (image != null) row.Icon = image;
            }
            catch
            {
                // 图标取不到就用首字色块，不影响其它功能
            }
        }
    }

    private static ImageSource? ToImage(byte[]? bytes)
    {
        if (bytes == null || bytes.Length == 0) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    // ==================== 小工具 ====================

    /// <summary>整包说明：装任一插件都要下整包，所以把整包的文件名、大小、版本说清楚。</summary>
    private static string BuildBundleNote(CatalogIndex? index)
    {
        var bundle = index?.Bundle;
        if (bundle == null) return "";

        string file = string.IsNullOrWhiteSpace(bundle.File) ? PluginStoreClient.BundleAssetName : bundle.File;
        var parts = new List<string> { "整包 " + file };
        if (bundle.Size > 0) parts.Add(FormatSize(bundle.Size));
        if (!string.IsNullOrWhiteSpace(bundle.Version)) parts.Add("v" + bundle.Version.Trim().TrimStart('v', 'V'));
        return string.Join(" ", parts);
    }

    private static string FormatSize(long bytes)
    {
        if (bytes >= 1024 * 1024) return $"{bytes / 1024.0 / 1024.0:0.0} MB";
        if (bytes >= 1024) return $"{bytes / 1024.0:0.0} KB";
        return bytes + " B";
    }

    private static Brush PickBrush(string id)
    {
        int hash = 0;
        foreach (char c in id) hash = hash * 31 + c;
        var brush = new SolidColorBrush(Palette[(hash & 0x7FFFFFFF) % Palette.Length]);
        brush.Freeze();
        return brush;
    }
}
