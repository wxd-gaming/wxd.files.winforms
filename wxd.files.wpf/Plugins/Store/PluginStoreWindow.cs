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
using System.Windows.Media;
using System.Windows.Media.Imaging;
using wxd.files.winforms;
using wxd.files.wpf.Plugins;
using wxd.files.wpf.Plugins.Store;

namespace wxd.files.wpf;

/// <summary>
/// 插件商店：搜索、浏览、下载安装、更新、卸载、启用/禁用，外加本地导入与仓库源设置。
///
/// 列表是「仓库条目 ∪ 本机已装插件」的并集——仓库拉不到时（断网、没发布索引）本机插件照样能管理。
/// 已加载的插件不能在运行期替换或删除：更新与卸载会登记为待生效，重启后应用（见 PluginStoreService）。
/// </summary>
internal sealed class PluginStoreWindow : Window
{
    /// <summary>列表行。属性必须是 public——WPF 绑定按属性路径反射取值。</summary>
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
        public string SizeText { get; init; } = "";
        public string SourceText { get; init; } = "";
        public string SearchText { get; init; } = "";
        public string StateText { get; init; } = "";
        public string Initial { get; init; } = "";
        public bool UpdateAvailable { get; init; }
        public bool Enabled { get; init; } = true;
        public Brush FallbackBrush { get; init; } = Brushes.Gray;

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
    private readonly ListView _list = new();
    private readonly TextBlock _detailTitle = new();
    private readonly TextBlock _detailMeta = new();
    private readonly TextBlock _detailBody = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _count = new();
    private readonly ThemeProgressBar _progress = new();
    private readonly Button _btnInstall;
    private readonly Button _btnUpdate;
    private readonly Button _btnUninstall;
    private readonly Button _btnToggle;
    private readonly Button _btnOpenDir;
    private readonly Button _btnHomepage;
    private readonly Button _btnRestart;

    private readonly bool _autoFetch;

    private CatalogIndex? _catalog;
    private PluginStoreClient? _client;
    private List<Row> _rows = new();
    private bool _busy;

    public PluginStoreWindow(bool autoFetch = true)
    {
        _autoFetch = autoFetch;

        Title = "插件商店";
        Width = 1100;
        Height = 680;
        MinWidth = 860;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(StyleProperty, "TkWindow");

        var root = new DockPanel { LastChildFill = true };

        // ==================== 顶栏：搜索 + 筛选 + 操作 ====================
        var top = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(10, 8, 10, 8) };
        top.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
        top.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
        DockPanel.SetDock(top, Dock.Top);
        var topStack = new StackPanel();

        var searchRow = new StackPanel { Orientation = Orientation.Horizontal };
        var title = new TextBlock { Text = "插件商店", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        title.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
        title.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
        title.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");

        _search = ToolUi.MakeField("搜索名称、作者、说明、标签", 280, new Thickness(0, 0, 6, 0));

        _category = ToolUi.MakeCombo(140, new Thickness(0, 0, 6, 0), new[] { "全部分类" });
        _category.SelectedIndex = 0;

        _state = ToolUi.MakeCombo(120, new Thickness(0, 0, 6, 0), new[] { "全部", "已安装", "可更新", "未安装" });
        _state.SelectedIndex = 0;

        searchRow.Children.Add(title);
        searchRow.Children.Add(_search);
        searchRow.Children.Add(_category);
        searchRow.Children.Add(_state);

        var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        actionRow.Children.Add(MakeBarButton("刷新", () => _ = RefreshAsync()));
        actionRow.Children.Add(MakeBarButton("仓库设置…", OnSources));
        actionRow.Children.Add(MakeBarButton("导入本地插件…", OnImport));
        actionRow.Children.Add(MakeBarButton("打开插件目录", OnOpenPluginsRoot));
        _btnRestart = MakeBarButton("立即重启", OnRestart);
        _btnRestart.Visibility = Visibility.Collapsed;
        actionRow.Children.Add(_btnRestart);

        topStack.Children.Add(searchRow);
        topStack.Children.Add(actionRow);
        top.Child = topStack;
        root.Children.Add(top);

        // ==================== 底栏：状态 + 进度 ====================
        var bottom = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(10, 6, 10, 6) };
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

        // ==================== 主体：列表 + 详情 ====================
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(390) });

        // 不能套 TkList：它把 ItemContainerStyle 设成 TkListItem，而 TkListItem 的模板是裸
        // ContentPresenter（为 ListBox 设计），GridView 的列会被忽略并退化成显示行对象的 ToString()。
        _list.SetResourceReference(Control.BackgroundProperty, "Tk.DataSurface");
        _list.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
        _list.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
        _list.SetResourceReference(Control.FontSizeProperty, "Tk.FontSizeList");
        _list.ItemContainerStyle = BuildRowStyle();
        _list.SelectionChanged += (_, _) => ShowDetail();
        var view = new GridView();
        view.Columns.Add(NameColumn());
        view.Columns.Add(Column("版本", 110, nameof(Row.Version)));
        view.Columns.Add(Column("分类", 90, nameof(Row.Category)));
        view.Columns.Add(Column("作者", 120, nameof(Row.Author)));
        view.Columns.Add(Column("状态", 110, nameof(Row.StateText)));
        _list.View = view;
        Grid.SetColumn(_list, 0);
        body.Children.Add(_list);

        var detail = new Border { BorderThickness = new Thickness(1, 0, 0, 0), Padding = new Thickness(12, 10, 12, 10) };
        detail.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
        detail.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
        Grid.SetColumn(detail, 1);

        var detailRoot = new DockPanel { LastChildFill = true };

        var actions = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        _btnInstall = MakeBarButton("安装", OnInstallOrUpdate);
        _btnUpdate = MakeBarButton("更新", OnInstallOrUpdate);
        _btnUninstall = MakeBarButton("卸载", OnUninstall);
        _btnToggle = MakeBarButton("禁用", OnToggle);
        _btnOpenDir = MakeBarButton("打开目录", OnOpenDir);
        _btnHomepage = MakeBarButton("主页", OnHomepage);
        actions.Children.Add(_btnInstall);
        actions.Children.Add(_btnUpdate);
        actions.Children.Add(_btnUninstall);
        actions.Children.Add(_btnToggle);
        actions.Children.Add(_btnOpenDir);
        actions.Children.Add(_btnHomepage);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var detailStack = new StackPanel();
        _detailTitle.TextWrapping = TextWrapping.Wrap;
        _detailTitle.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
        _detailTitle.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeLarge");
        _detailTitle.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
        _detailMeta.Margin = new Thickness(0, 8, 0, 0);
        _detailMeta.TextWrapping = TextWrapping.Wrap;
        _detailMeta.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
        _detailMeta.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
        _detailMeta.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
        _detailBody.Margin = new Thickness(0, 10, 0, 0);
        _detailBody.TextWrapping = TextWrapping.Wrap;
        _detailBody.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
        _detailBody.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
        _detailBody.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
        detailStack.Children.Add(_detailTitle);
        detailStack.Children.Add(_detailMeta);
        detailStack.Children.Add(_detailBody);
        scroll.Content = detailStack;

        detailRoot.Children.Add(actions);
        detailRoot.Children.Add(scroll);
        detail.Child = detailRoot;
        body.Children.Add(detail);

        root.Children.Add(body);
        Content = root;
        AppBackground.AttachWindow(this);

        // 筛选事件必须等全部控件建好再挂：ApplyFilter 会刷新详情与按钮状态，
        // 构造中途触发会碰到还没赋值的按钮。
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

    // ==================== 列表构造 ====================

    /// <summary>
    /// 建列。必须用 CellTemplate 而不是 DisplayMemberBinding：
    /// 全局隐式 ListViewItem 样式用裸 GridViewRowPresenter 接管了行模板，
    /// DisplayMemberBinding 在这套模板下会退化成显示行对象的 ToString()。
    /// </summary>
    private static GridViewColumn Column(string header, double width, string property)
    {
        var factory = new FrameworkElementFactory(typeof(TextBlock));
        factory.SetBinding(TextBlock.TextProperty, new Binding(property));
        factory.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        factory.SetValue(MarginProperty, new Thickness(6, 0, 6, 0));
        factory.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        var template = new DataTemplate { VisualTree = factory };
        return new GridViewColumn { Header = header, Width = width, CellTemplate = template };
    }

    /// <summary>名称列：仓库图标（取不到就首字色块）+ 名称。</summary>
    private static GridViewColumn NameColumn()
    {
        var grid = new FrameworkElementFactory(typeof(Grid));
        var stack = new FrameworkElementFactory(typeof(StackPanel));
        stack.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        stack.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        stack.SetValue(MarginProperty, new Thickness(6, 0, 6, 0));

        var image = new FrameworkElementFactory(typeof(Image));
        image.SetValue(WidthProperty, 20.0);
        image.SetValue(HeightProperty, 20.0);
        image.SetValue(Image.StretchProperty, Stretch.UniformToFill);
        image.SetBinding(Image.SourceProperty, new Binding(nameof(Row.Icon)));
        image.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(Row.IconVisibility)));

        var tile = new FrameworkElementFactory(typeof(Border));
        tile.SetValue(WidthProperty, 20.0);
        tile.SetValue(HeightProperty, 20.0);
        tile.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        tile.SetBinding(Border.BackgroundProperty, new Binding(nameof(Row.FallbackBrush)));
        tile.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(Row.FallbackVisibility)));
        var initial = new FrameworkElementFactory(typeof(TextBlock));
        initial.SetBinding(TextBlock.TextProperty, new Binding(nameof(Row.Initial)));
        initial.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        initial.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        initial.SetValue(TextBlock.ForegroundProperty, Brushes.White);
        initial.SetValue(TextBlock.FontSizeProperty, 11.0);
        tile.AppendChild(initial);

        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(Row.Name)));
        name.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        name.SetValue(MarginProperty, new Thickness(8, 0, 0, 0));
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);

        stack.AppendChild(image);
        stack.AppendChild(tile);
        stack.AppendChild(name);
        grid.AppendChild(stack);

        return new GridViewColumn
        {
            Header = "名称",
            Width = 230,
            CellTemplate = new DataTemplate { VisualTree = grid },
        };
    }

    /// <summary>
    /// 行容器样式：Border + GridViewRowPresenter，并补上悬停/选中配色。
    /// 全局隐式 ListViewItem 样式与 TkListItem 都用裸 ContentPresenter，接管不了 GridView 列。
    /// </summary>
    private static Style BuildRowStyle()
    {
        var style = new Style(typeof(ListViewItem));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.ForegroundProperty, FindAppResource("Tk.Text")));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.MarginProperty, new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 28.0));

        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.PaddingProperty, new Thickness(0));
        var presenter = new FrameworkElementFactory(typeof(GridViewRowPresenter));
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        style.Setters.Add(new Setter(Control.TemplateProperty,
            new ControlTemplate(typeof(ListViewItem)) { VisualTree = border }));

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, FindAppResource("Tk.Hover")));
        style.Triggers.Add(hover);

        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, FindAppResource("Tk.Selection")));
        selected.Setters.Add(new Setter(Control.ForegroundProperty, FindAppResource("Tk.SelectionText")));
        style.Triggers.Add(selected);

        return style;
    }

    private static object FindAppResource(string key) => Application.Current.Resources[key];

    private Button MakeBarButton(string text, Action act)
    {
        var btn = ToolUi.MakeButton(text, margin: new Thickness(0, 0, 6, 6));
        btn.Click += (_, _) => act();
        return btn;
    }

    // ==================== 数据 ====================

    private async Task RefreshAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            _status.Text = "正在获取仓库索引…";
            var fetched = await PluginStoreService.Instance.FetchCatalogAsync();

            _catalog = fetched.Index;
            _client = fetched.Client;

            _status.Text = fetched.Ok
                ? $"来源：{fetched.SourceName}，仓库共 {_catalog!.Plugins.Count} 个插件"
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
        ApplyFilter();
    }

    private static Row MakeRow(CatalogEntry? entry, PluginLoadResult? installed)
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

        string category = entry?.Category ?? (installed != null ? "本地导入" : "未分类");
        string author = entry?.Author ?? installed?.Manifest?.Author ?? "";
        string description = entry?.Description ?? installed?.Manifest?.Description ?? "";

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
            SizeText = entry != null && entry.Size > 0 ? FormatSize(entry.Size) : "",
            SourceText = record != null ? record.Source : (installed != null ? "本地导入" : ""),
            SearchText = search.ToString().ToLowerInvariant(),
            StateText = BuildStateText(installed, pending, updateAvailable),
            Initial = string.IsNullOrEmpty(name) ? "?" : name.Substring(0, 1).ToUpperInvariant(),
            UpdateAvailable = updateAvailable,
            Enabled = string.IsNullOrEmpty(id) || PluginStateStore.IsEnabled(id),
            FallbackBrush = PickBrush(id),
        };
    }

    private static string BuildStateText(PluginLoadResult? installed, PendingOp? pending, bool updateAvailable)
    {
        if (installed == null) return "未安装";
        if (pending != null) return pending.Op == "uninstall" ? "待重启卸载" : "已下载，待重启";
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

    private void ApplyFilter()
    {
        string keyword = (_search.Edit.Text ?? "").Trim().ToLowerInvariant();
        string category = ToolUi.ComboText(_category);
        string state = ToolUi.ComboText(_state);

        var rows = _rows.Where(r =>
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

        string? selectedId = (_list.SelectedItem as Row)?.Id;
        _list.ItemsSource = rows;

        if (!string.IsNullOrEmpty(selectedId))
        {
            var match = rows.FirstOrDefault(r => string.Equals(r.Id, selectedId, StringComparison.OrdinalIgnoreCase));
            if (match != null) _list.SelectedItem = match;
        }

        _count.Text = $"共 {rows.Count} 项";
        ShowDetail();
    }

    private async Task LoadIconsAsync()
    {
        if (_client == null) return;
        var client = _client;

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

    // ==================== 详情与按钮 ====================

    private void ShowDetail()
    {
        var row = _list.SelectedItem as Row;
        if (row == null)
        {
            _detailTitle.Text = "未选中插件";
            _detailMeta.Text = "";
            _detailBody.Text = "在左侧搜索或点选插件查看详情。";
            SetActionButtons(null);
            return;
        }

        _detailTitle.Text = row.Name;

        var meta = new StringBuilder();
        meta.AppendLine($"版本：{row.Version}");
        if (!string.IsNullOrEmpty(row.Author)) meta.AppendLine($"作者：{row.Author}");
        meta.AppendLine($"分类：{row.Category}");
        if (!string.IsNullOrEmpty(row.SizeText)) meta.AppendLine($"大小：{row.SizeText}");
        if (!string.IsNullOrEmpty(row.UpdatedAt)) meta.AppendLine($"更新日期：{row.UpdatedAt}");
        if (!string.IsNullOrEmpty(row.SourceText)) meta.AppendLine($"来源：{row.SourceText}");
        meta.AppendLine($"状态：{row.StateText}");
        _detailMeta.Text = meta.ToString().TrimEnd();

        var body = new StringBuilder();
        if (!string.IsNullOrEmpty(row.Description))
        {
            body.AppendLine(row.Description);
            body.AppendLine();
        }
        if (!string.IsNullOrEmpty(row.ReleaseNotes))
        {
            body.AppendLine("更新内容：");
            body.AppendLine(row.ReleaseNotes.Trim());
            body.AppendLine();
        }
        if (row.Installed != null)
        {
            body.AppendLine($"目录：{row.Installed.Directory}");
            if (!string.IsNullOrEmpty(row.Installed.Diagnostic)) body.AppendLine($"诊断：{row.Installed.Diagnostic}");
            if (row.Installed.IsLoaded) body.AppendLine($"已注册 {row.Installed.ContributionCount} 个入口");
        }
        if (row.Pending != null) body.AppendLine($"待生效操作：{row.Pending.Op}（重启后生效）");
        if (row.Entry == null) body.AppendLine("仓库里没有这个插件的记录（本地导入）。");
        _detailBody.Text = body.ToString().TrimEnd();

        SetActionButtons(row);
    }

    private void SetActionButtons(Row? row)
    {
        bool hasClient = _client != null && !_busy;

        _btnInstall.IsEnabled = row != null && row.Entry != null && row.Installed == null && hasClient;
        _btnUpdate.IsEnabled = row != null && row.UpdateAvailable && hasClient;
        _btnUninstall.IsEnabled = row != null && row.Installed != null && !_busy;
        _btnToggle.IsEnabled = row != null && row.Installed != null && !_busy;
        _btnOpenDir.IsEnabled = row?.Installed != null;
        _btnHomepage.IsEnabled = !string.IsNullOrEmpty(row?.Homepage);
        _btnToggle.Content = row != null && row.Installed != null && !row.Enabled ? "启用" : "禁用";
        _btnRestart.Visibility = PluginStoreService.Instance.Pending.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    // ==================== 操作 ====================

    private async void OnInstallOrUpdate()
    {
        var row = _list.SelectedItem as Row;
        if (row?.Entry == null || _client == null || _busy) return;

        _busy = true;
        SetActionButtons(row);
        try
        {
            _status.Text = $"正在下载 {row.Name}…";
            _progress.Value = 0;

            var result = await PluginStoreService.Instance.InstallAsync(row.Entry, _client, p =>
            {
                if (!IsLoaded) return;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (IsLoaded) _progress.Value = p;
                }));
            });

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

    private void OnUninstall()
    {
        var row = _list.SelectedItem as Row;
        if (row?.Installed == null) return;

        string message = $"确定卸载「{row.Name}」？\n\n插件目录及其全部文件会被删除：\n{row.Installed.Directory}"
                         + (row.Installed.IsLoaded ? "\n\n插件本次启动已加载：会登记为待生效，重启后删除。" : "");
        if (Alert.ShowConfirm(this, message, "卸载插件") != MessageBoxResult.Yes) return;

        var result = PluginStoreService.Instance.Uninstall(row.Id);
        _status.Text = result.Message;
        if (!result.Ok) Alert.ShowError(this, result.Message, "卸载插件");
        RebuildRows();
    }

    private void OnToggle()
    {
        var row = _list.SelectedItem as Row;
        if (row?.Installed == null || string.IsNullOrEmpty(row.Id)) return;

        PluginStateStore.SetEnabled(row.Id, !row.Enabled);
        _status.Text = $"已{(row.Enabled ? "禁用" : "启用")}「{row.Name}」，重启后生效";
        RebuildRows();
    }

    private void OnOpenDir()
    {
        var row = _list.SelectedItem as Row;
        if (row?.Installed == null) return;

        try
        {
            Process.Start(new ProcessStartInfo(row.Installed.Directory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Alert.ShowError(this, "无法打开目录：" + ex.Message, "插件商店", ex);
        }
    }

    private void OnHomepage()
    {
        var row = _list.SelectedItem as Row;
        if (string.IsNullOrEmpty(row?.Homepage)) return;

        try
        {
            Process.Start(new ProcessStartInfo(row.Homepage) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Alert.ShowError(this, "无法打开主页：" + ex.Message, "插件商店", ex);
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

    private void OnRestart()
    {
        if (Alert.ShowConfirm(this, "待生效的插件更新/卸载需要重启才生效。\n\n现在重启程序？", "重启程序") != MessageBoxResult.Yes)
            return;

        PluginStoreService.Instance.RestartApp();
    }

    // ==================== 小工具 ====================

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
