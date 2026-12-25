using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using wxd.files.winforms;
using wxd.files.wpf.Plugins;

namespace wxd.files.wpf;

/// <summary>
/// 插件中心：列出已装插件、启用/禁用、导入本地插件、打开插件目录、卸载。
/// 启用状态与导入都只写磁盘，运行期不卸载——已加载的插件要重启才真正生效。
/// </summary>
internal sealed class PluginCenterWindow : Window
{
    /// <summary>列表行。属性必须是 public——WPF 绑定按属性路径反射取值。</summary>
    internal sealed class Row
    {
        public required PluginLoadResult Result { get; init; }
        public string Name => Result.DisplayName;
        public string Version => Result.Manifest?.Version ?? "-";
        public string Api => Result.Manifest == null ? "-" : $"v{Result.Manifest.ApiVersion}";
        public string State => Result.State switch
        {
            PluginLoadState.Loaded => "已加载",
            PluginLoadState.Disabled => "已禁用",
            PluginLoadState.PendingRestart => "待重启",
            PluginLoadState.IncompatibleApi => "契约不兼容",
            PluginLoadState.EntryNotFound => "入口缺失",
            PluginLoadState.ManifestInvalid => "清单无效",
            _ => "加载失败",
        };
        public string Contributions => Result.IsLoaded ? Result.ContributionCount.ToString() : "-";
        public string Source => Result.Manifest?.BuiltIn == true ? "默认插件" : "本地导入";
        public string Id => Result.Manifest?.Id ?? "";
        public bool Enabled => string.IsNullOrEmpty(Id) || PluginStateStore.IsEnabled(Id);
        public string EnabledText => Enabled ? "是" : "否";
    }

    private readonly ListView _list = new();
    private readonly TextBlock _detail = new();
    private readonly TextBlock _status = new();
    private List<Row> _rows = new();

    public PluginCenterWindow()
    {
        Title = "插件中心";
        Width = 980;
        Height = 620;
        MinWidth = 760;
        MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(StyleProperty, "TkWindow");

        var root = new DockPanel { LastChildFill = true };

        var top = new Border();
        top.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
        top.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
        top.BorderThickness = new Thickness(0, 0, 0, 1);
        DockPanel.SetDock(top, Dock.Top);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 8, 10, 8) };
        bar.Children.Add(MakeBarButton("启用/禁用", ToggleSelected));
        bar.Children.Add(MakeBarButton("导入本地插件…", ImportPlugin));
        bar.Children.Add(MakeBarButton("打开插件目录", OpenPluginsRoot));
        bar.Children.Add(MakeBarButton("卸载", UninstallSelected));
        bar.Children.Add(MakeBarButton("刷新", Refresh));
        top.Child = bar;
        root.Children.Add(top);

        var bottom = new Border { Height = 74 };
        bottom.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
        bottom.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
        bottom.BorderThickness = new Thickness(0, 1, 0, 0);
        DockPanel.SetDock(bottom, Dock.Bottom);
        var bottomStack = new StackPanel { Margin = new Thickness(10, 6, 10, 6) };
        _detail.TextWrapping = TextWrapping.Wrap;
        _detail.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
        _detail.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
        _detail.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
        _detail.Text = "选中插件查看详情";
        _status.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
        _status.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
        _status.Margin = new Thickness(0, 4, 0, 0);
        bottomStack.Children.Add(_detail);
        bottomStack.Children.Add(_status);
        bottom.Child = bottomStack;
        root.Children.Add(bottom);

        // 不能套 TkList：它把 ItemContainerStyle 设成 TkListItem，而 TkListItem 的模板是裸
        // ContentPresenter（为 ListBox 设计），GridView 的列会被忽略并退化成显示行对象的 ToString()。
        // 这里按宿主 DuplicateDetailForm 的做法自建行容器模板：Border + GridViewRowPresenter。
        _list.SetResourceReference(Control.BackgroundProperty, "Tk.DataSurface");
        _list.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
        _list.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
        _list.SetResourceReference(Control.FontSizeProperty, "Tk.FontSizeList");
        _list.ItemContainerStyle = BuildRowStyle();
        _list.SelectionChanged += (_, _) => ShowDetail();
        var view = new GridView();
        view.Columns.Add(Column("名称", 220, nameof(Row.Name)));
        view.Columns.Add(Column("版本", 90, nameof(Row.Version)));
        view.Columns.Add(Column("契约", 70, nameof(Row.Api)));
        view.Columns.Add(Column("状态", 110, nameof(Row.State)));
        view.Columns.Add(Column("入口数", 70, nameof(Row.Contributions)));
        view.Columns.Add(Column("来源", 100, nameof(Row.Source)));
        view.Columns.Add(Column("启用", 70, nameof(Row.EnabledText)));
        _list.View = view;
        root.Children.Add(_list);

        Content = root;
        AppBackground.AttachWindow(this);
        Refresh();
    }

    /// <summary>
    /// 建列。必须用 CellTemplate 而不是 DisplayMemberBinding：
    /// 全局隐式 ListViewItem 样式用裸 GridViewRowPresenter 接管了行模板，
    /// DisplayMemberBinding 在这套模板下会退化成显示行对象的 ToString()。
    /// </summary>
    private static GridViewColumn Column(string header, double width, string property)
    {
        var factory = new FrameworkElementFactory(typeof(TextBlock));
        factory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(property));
        factory.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        factory.SetValue(MarginProperty, new Thickness(6, 0, 6, 0));
        var template = new DataTemplate { VisualTree = factory };
        return new GridViewColumn { Header = header, Width = width, CellTemplate = template };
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
        style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 24.0));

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
        var btn = ToolUi.MakeButton(text);
        btn.Margin = new Thickness(0, 0, 6, 0);
        btn.Click += (_, _) => act();
        return btn;
    }

    private void Refresh()
    {
        _rows = PluginHost.Instance.Snapshot().Select(r => new Row { Result = r }).ToList();
        _list.ItemsSource = _rows;
        _status.Text = $"共 {_rows.Count} 个插件；启用状态与导入的插件在重启后生效";
        ShowDetail();
    }

    private Row? Selected => _list.SelectedItem as Row;

    private void ShowDetail()
    {
        var row = Selected;
        if (row == null)
        {
            _detail.Text = "选中插件查看详情";
            return;
        }
        var r = row.Result;
        string desc = string.IsNullOrEmpty(r.Manifest?.Description) ? "" : r.Manifest!.Description + Environment.NewLine;
        string diag = string.IsNullOrEmpty(r.Diagnostic) ? "" : "诊断：" + r.Diagnostic + Environment.NewLine;
        _detail.Text = $"{desc}目录：{r.Directory}{Environment.NewLine}{diag}".TrimEnd();
    }

    private void ToggleSelected()
    {
        var row = Selected;
        if (row == null || string.IsNullOrEmpty(row.Id))
        {
            _status.Text = "请先选中一个插件";
            return;
        }
        PluginStateStore.SetEnabled(row.Id, !row.Enabled);
        _status.Text = $"已{(row.Enabled ? "禁用" : "启用")} {row.Name}，重启后生效";
        Refresh();
    }

    private void OpenPluginsRoot()
    {
        string root = PluginHost.PluginsRoot;
        try
        {
            Directory.CreateDirectory(root);
            Process.Start(new ProcessStartInfo(root) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Alert.ShowError(this, "无法打开插件目录：" + ex.Message, "插件中心", ex);
        }
    }

    private void ImportPlugin()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择插件目录（目录内须含 plugin.json）",
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != true) return;

        string source = dialog.FolderName;
        if (!File.Exists(Path.Combine(source, "plugin.json")))
        {
            Alert.Show(this, "所选目录里没有 plugin.json，不是有效的插件目录。", "导入插件");
            return;
        }

        string name = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string target = Path.Combine(PluginHost.PluginsRoot, name);
        if (Directory.Exists(target))
        {
            Alert.Show(this, $"插件目录已存在：{target}", "导入插件");
            return;
        }

        try
        {
            Directory.CreateDirectory(PluginHost.PluginsRoot);
            CopyDirectory(source, target);
            _status.Text = $"已导入到 {target}，重启后生效";
            Refresh();
        }
        catch (Exception ex)
        {
            Alert.ShowError(this, "导入失败：" + ex.Message, "导入插件", ex);
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (string file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        foreach (string dir in Directory.GetDirectories(source))
            CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
    }

    private void UninstallSelected()
    {
        var row = Selected;
        if (row == null)
        {
            _status.Text = "请先选中一个插件";
            return;
        }
        if (row.Result.IsLoaded)
        {
            Alert.Show(this, $"「{row.Name}」本次启动已加载，运行期不能卸载。\n\n请先禁用它，重启后再卸载。", "卸载插件");
            return;
        }

        string dir = row.Result.Directory;
        string root = Path.GetFullPath(PluginHost.PluginsRoot);
        if (!Path.GetFullPath(dir).StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            Alert.Show(this, "只能卸载插件目录内的插件。", "卸载插件");
            return;
        }

        if (Alert.ShowConfirm(this, $"确定删除插件目录及其全部文件？\n\n{dir}", "卸载插件") != MessageBoxResult.Yes)
            return;

        try
        {
            Directory.Delete(dir, recursive: true);
            _status.Text = $"已卸载 {row.Name}，重启后生效";
            Refresh();
        }
        catch (Exception ex)
        {
            Alert.ShowError(this, "卸载失败：" + ex.Message, "卸载插件", ex);
        }
    }
}
