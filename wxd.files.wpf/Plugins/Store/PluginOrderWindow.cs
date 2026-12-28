using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using wxd.files.winforms;
using wxd.files.wpf.Plugins;

namespace wxd.files.wpf;

/// <summary>
/// 调整插件在各注入点里的显示顺序：直接拖条目，保存后立即生效。
///
/// 覆盖五个入口：主窗顶栏按钮、窗格底栏按钮、窗格「···」更多菜单、窗格列表右键菜单、托盘右键菜单。
///
/// 顺序按**插件**记录（见 <see cref="PluginOrderStore"/>）：一个插件在同一处注册了多条贡献时，
/// 拖动其中任意一条会带着它同插件的其它条目一起走，插件内部仍按各自声明的 Order 相对排列。
/// 只列出当前已安装并加载的插件——没装的插件装上之后会落在已排好的位置（如果排过）或默认位置。
/// </summary>
internal sealed class PluginOrderWindow : Window
{
    /// <summary>一个可拖拽排序的列表。排序规则在 <see cref="PluginOrderArranger"/>，这里只管鼠标事件。</summary>
    private sealed class SortableList
    {
        public ListBox Box { get; }
        public ObservableCollection<PluginOrderItem> Items { get; } = new();

        private Point _start;
        private PluginOrderItem? _dragging;

        public SortableList(ListBox box)
        {
            Box = box;
            box.AllowDrop = true;
            box.ItemTemplate = CreateItemTemplate();
            box.ItemsSource = Items;
            // 整行都能拖，光标就整块都给移动光标：只放在手柄上的话，用户得先瞄准那小格子才会出现
            box.Cursor = Cursors.SizeAll;
            box.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
            box.PreviewMouseMove += OnPreviewMouseMove;
            box.Drop += OnDrop;
            box.DragOver += (_, e) => { e.Effects = DragDropEffects.Move; e.Handled = true; };
        }

        /// <summary>
        /// 条目模板：最左侧 2×2 四个小圆点作为拖动手柄——光靠说明文字用户看不出条目能拖，
        /// 手柄是「可拖动」的通用视觉暗示；文字仍绑定 <see cref="PluginOrderItem.Display"/>。
        /// 整行都可拖，手柄只是暗示（按下位置在条目任意处都能拖起来）。
        /// </summary>
        private static DataTemplate CreateItemTemplate()
        {
            const string dot = "<Ellipse Width='3' Height='3' Fill='{DynamicResource Tk.Muted}' " +
                               "HorizontalAlignment='Center' VerticalAlignment='Center'/>";
            string xaml =
                "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
                "<StackPanel Orientation='Horizontal' Background='Transparent'>" +
                // 四个点排成 2×2，手柄区 14×14，圆点之间留出间距
                "<UniformGrid Rows='2' Columns='2' Width='14' Height='14' Margin='0,0,6,0' " +
                "VerticalAlignment='Center' Cursor='SizeAll' ToolTip='按住拖动调整顺序'>" +
                dot + dot + dot + dot +
                "</UniformGrid>" +
                "<TextBlock Text='{Binding Display}' VerticalAlignment='Center'/>" +
                "</StackPanel></DataTemplate>";
            return (DataTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
        }

        private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _start = e.GetPosition(null);
            _dragging = HitItem(e.OriginalSource as DependencyObject).Item;
        }

        private void OnPreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragging == null) return;
            Point now = e.GetPosition(null);
            if (Math.Abs(now.X - _start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(now.Y - _start.Y) < SystemParameters.MinimumVerticalDragDistance) return;

            var item = _dragging;
            _dragging = null;
            DragDrop.DoDragDrop(Box, new DataObject(typeof(PluginOrderItem), item), DragDropEffects.Move);
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(typeof(PluginOrderItem)) is not PluginOrderItem dragged) return;
            if (!Items.Contains(dragged)) return;

            // 命中条目上半 → 整组插到它前面，下半 → 插到它后面；拖到空白处 → 整组移到末尾
            var (target, after) = HitItem(e.OriginalSource as DependencyObject);
            Apply(PluginOrderArranger.MoveGroup(Items.ToList(), dragged, target, after));
            e.Handled = true;
        }

        private void Apply(List<PluginOrderItem> arranged)
        {
            if (arranged.SequenceEqual(Items)) return;
            Items.Clear();
            foreach (var item in arranged) Items.Add(item);
        }

        /// <summary>命中的条目，以及落点是否在它的下半区；没命中任何条目时 Item 为 null。</summary>
        private (PluginOrderItem? Item, bool After) HitItem(DependencyObject? source)
        {
            for (var node = source; node != null; node = VisualTreeHelper.GetParent(node))
            {
                if (node is not ListBoxItem container || container.DataContext is not PluginOrderItem item) continue;
                if (!Items.Contains(item)) return (null, false);
                if (!container.IsVisible || container.ActualHeight <= 0) return (item, true);
                double middle = container.TranslatePoint(new Point(0, container.ActualHeight / 2), Box).Y;
                return (item, Mouse.GetPosition(Box).Y >= middle);
            }
            return (null, false);
        }
    }

    private sealed class Section
    {
        public UiSlot Slot { get; init; }
        public SortableList List { get; init; } = null!;
        public TextBlock Empty { get; init; } = null!;
    }

    private readonly List<Section> _sections = new();

    public PluginOrderWindow()
    {
        Title = "调整插件显示顺序";
        Width = 520;
        Height = 660;
        MinWidth = 420;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(StyleProperty, "TkWindow");

        var root = new DockPanel { LastChildFill = true };

        // 顶栏说明
        var top = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(16, 12, 16, 10) };
        top.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
        top.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
        DockPanel.SetDock(top, Dock.Top);
        var topStack = new StackPanel();
        var title = new TextBlock { Text = "调整插件显示顺序", Margin = new Thickness(0, 0, 0, 4) };
        title.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
        title.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeTitle");
        title.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
        var hint = ToolUi.MakeHint("拖动条目左侧的小方格即可调整先后；保存后顶栏与窗格菜单立即重排，不用重启。\n" +
                                   "同一插件的多个入口会一起移动；只列出已安装并加载的插件。",
                                   new Thickness(0));
        hint.TextWrapping = TextWrapping.Wrap;
        hint.TextTrimming = TextTrimming.None;
        topStack.Children.Add(title);
        topStack.Children.Add(hint);
        top.Child = topStack;
        root.Children.Add(top);

        // 底栏按钮
        var bottom = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(16, 10, 16, 10) };
        bottom.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
        bottom.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
        DockPanel.SetDock(bottom, Dock.Bottom);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var btnReset = ToolUi.MakeFlatButton("恢复默认", new Thickness(0, 0, 8, 0));
        btnReset.ToolTip = "把列表恢复成插件自己声明的顺序，点「保存」后才生效";
        btnReset.Click += (_, _) => ResetToDefault();
        var btnCancel = ToolUi.MakeFlatButton("取消", new Thickness(0, 0, 8, 0));
        btnCancel.Click += (_, _) => Close();
        var btnSave = ToolUi.MakeButton("保存", primary: true, margin: new Thickness(0));
        btnSave.Click += (_, _) => Save();
        buttons.Children.Add(btnReset);
        buttons.Children.Add(btnCancel);
        buttons.Children.Add(btnSave);
        bottom.Child = buttons;
        root.Children.Add(bottom);

        // 主体：各注入点一块
        var body = new Border { Padding = new Thickness(16, 10, 16, 12) };
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var stack = new StackPanel();

        AddSection(stack, UiSlot.TopBarButton, "主窗顶栏按钮（从左到右）");
        AddSection(stack, UiSlot.PaneBottomButton, "窗格底栏按钮（从左到右）");
        AddSection(stack, UiSlot.PaneMoreMenu, "窗格「···」更多菜单（从上到下）");
        AddSection(stack, UiSlot.PaneContextMenu, "窗格列表右键菜单（从上到下）");
        AddSection(stack, UiSlot.TrayMenu, "托盘右键菜单（从上到下）");

        scroll.Content = stack;
        body.Child = scroll;
        root.Children.Add(body);

        Content = root;
        AppBackground.AttachWindow(this);

        Reload();
    }

    private void AddSection(Panel host, UiSlot slot, string title)
    {
        var header = ToolUi.MakeLabel(title, bold: true);
        header.Margin = new Thickness(0, 0, 0, 4);
        host.Children.Add(header);

        var box = new ListBox
        {
            MinHeight = 44,
            MaxHeight = 160,
            Margin = new Thickness(0, 0, 0, 12),
        };
        box.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
        box.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
        box.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
        box.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
        box.SetResourceReference(Control.BorderBrushProperty, "Tk.Border");
        host.Children.Add(box);

        var list = new SortableList(box);

        var empty = ToolUi.MakeHint("（此处还没有插件入口）", new Thickness(0, 0, 0, 12));
        host.Children.Add(empty);

        _sections.Add(new Section { Slot = slot, List = list, Empty = empty });
    }

    /// <summary>按当前生效的顺序重填各列表；<paramref name="ignoreUserOrder"/> 时按插件自己声明的 Order 重填。</summary>
    private void Reload(bool ignoreUserOrder = false)
    {
        var names = PluginHost.Instance.Results
            .Where(r => r.Manifest != null)
            .GroupBy(r => r.Manifest!.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Manifest!.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var section in _sections)
        {
            section.List.Items.Clear();
            foreach (var contribution in PluginHost.Instance.Contributions(section.Slot, applyUserOrder: !ignoreUserOrder))
            {
                string pluginId = PluginHost.Instance.OwnerOf(contribution.Id) ?? "";
                names.TryGetValue(pluginId, out string? pluginName);
                section.List.Items.Add(new PluginOrderItem
                {
                    ContributionId = contribution.Id,
                    PluginId = pluginId,
                    Title = contribution.Title,
                    PluginName = pluginName ?? pluginId,
                });
            }

            // 空态提示：有条目就隐藏
            section.Empty.Visibility = section.List.Items.Count > 0
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
    }

    private void Save()
    {
        foreach (var section in _sections)
            PluginOrderStore.Instance.Save(section.Slot, PluginOrderArranger.PluginIds(section.List.Items));

        PluginHost.Instance.NotifyOrderChanged();
        Close();
    }

    /// <summary>
    /// 恢复默认：只把窗口里的列表重排成插件自己声明的 Order，**不落盘**——
    /// 点「保存」才生效，点「取消」则什么都没改，避免「点了恢复默认又不想改了」时无法回退。
    /// </summary>
    private void ResetToDefault() => Reload(ignoreUserOrder: true);

    /// <summary>自检用：各区块当前显示的条目数与空态提示是否可见。</summary>
    internal IReadOnlyList<(UiSlot Slot, int Count, bool EmptyVisible)> SnapshotForSelfTest()
        => _sections.Select(s => (s.Slot, s.List.Items.Count, s.Empty.Visibility == Visibility.Visible)).ToList();
}
