using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 表结构设计器：列增删改（名称/类型/可空/主键/自增/默认值/注释）、索引增删改与外键增删改。
    /// 应用前由共享 DDL 构造器生成 ALTER TABLE 预览并确认，执行后从数据库重新加载结构。
    /// </summary>
    internal sealed class DbTableStructureDialog : Window
    {
        private sealed class ColumnEditRow
        {
            public DbColumnInfo? Original;
            public Border RowHost = null!;
            public Border IndexHost = null!;
            public TextBlock IndexText = null!;
            public TextBox NameEdit = null!;
            public ComboBox TypeEdit = null!;
            public CheckBox NullCheck = null!;
            public CheckBox PkCheck = null!;
            public CheckBox AutoCheck = null!;
            public TextBox DefaultEdit = null!;
            public TextBox CommentEdit = null!;
        }

        private sealed class IndexEditRow
        {
            public DbIndexInfo? Original;
            public Border RowHost = null!;
            public Border IndexHost = null!;
            public TextBlock IndexText = null!;
            public TextBox NameEdit = null!;
            public CheckBox UniqueCheck = null!;
            public TextBox ColumnsEdit = null!;
        }

        private sealed class ForeignKeyEditRow
        {
            public DbForeignKeyInfo? Original;
            public Border RowHost = null!;
            public Border IndexHost = null!;
            public TextBlock IndexText = null!;
            public TextBox NameEdit = null!;
            public TextBox ColumnsEdit = null!;
            public TextBox RefDatabaseEdit = null!;
            public TextBox RefTableEdit = null!;
            public TextBox RefColumnsEdit = null!;
            public ComboBox OnDeleteEdit = null!;
            public ComboBox OnUpdateEdit = null!;
        }

        private static readonly double[] ColumnWidths = { 36, 160, 170, 48, 48, 52, 150 };
        private static readonly double[] IndexWidths = { 36, 190, 64 };
        private static readonly double[] ForeignKeyWidths = { 36, 170, 130, 96, 140, 130, 104, 104 };

        private static readonly string[] ReferentialActionValues =
            { "RESTRICT", "CASCADE", "SET NULL", "NO ACTION" };

        private readonly IReadOnlyList<string> _columnTypes;
        private readonly DbSession _session;
        private readonly string _database;
        private readonly string _table;
        private readonly Action<string, bool>? _setStatus;

        private readonly List<DbColumnInfo> _originalColumns = new();
        private readonly List<DbIndexInfo> _originalIndexes = new();
        private readonly List<DbForeignKeyInfo> _originalForeignKeys = new();
        private readonly List<ColumnEditRow> _columnRows = new();
        private readonly List<IndexEditRow> _indexRows = new();
        private readonly List<ForeignKeyEditRow> _fkRows = new();
        private List<DbSchemaSqlItem> _schemaObjects = new();

        private readonly TabControl _tabs = new();
        private readonly StackPanel _colsPanel = new() { Orientation = Orientation.Vertical };
        private readonly StackPanel _indexesPanel = new() { Orientation = Orientation.Vertical };
        private readonly StackPanel _fksPanel = new() { Orientation = Orientation.Vertical };
        private readonly TextBlock _lblStatus = new();
        private readonly Button _btnRefresh;
        private readonly Button _btnViewDdl;
        private Button _btnAddColumn = null!;
        private Button _btnDeleteColumn = null!;
        private Button _btnAddIndex = null!;
        private Button _btnDeleteIndex = null!;
        private Button _btnAddFk = null!;
        private Button _btnDeleteFk = null!;
        private readonly Button _btnApply;
        private readonly Button _btnClose;

        private int _selectedColumn = -1;
        private int _selectedIndex = -1;
        private int _selectedFk = -1;
        private string _fkLoadError = "";
        private bool _busy;
        private bool _loadedOnce;
        private bool _loadStarted;

        public bool Modified { get; private set; }

        public DbTableStructureDialog(DbSession session, string database, string table,
            Action<string, bool>? setStatus = null)
        {
            _session = session;
            _database = database;
            _table = table;
            _setStatus = setStatus;
            _columnTypes = DbTableDdlBuilder.GetColumnTypes(session.Kind);

            Title = $"表结构 - {database}.{table}";
            Width = 1120;
            Height = 720;
            MinWidth = 980;
            MinHeight = 560;
            ResizeMode = ResizeMode.CanResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(StyleProperty, "TkWindow");
            AppBackground.AttachWindow(this);

            var root = new DockPanel { LastChildFill = true };

            // ==================== 顶栏 ====================
            var topBar = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(10, 6, 10, 6)
            };
            topBar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            topBar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var topGrid = new Grid();
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = new TextBlock
            {
                Text = $"{database}.{table}",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 0, 0)
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            title.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            title.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            Grid.SetColumn(title, 0);
            topGrid.Children.Add(title);

            var topButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _btnRefresh = MakeToolButton("刷新");
            _btnViewDdl = MakeToolButton("查看 DDL");
            _btnRefresh.Margin = new Thickness(0, 0, 6, 0);
            AutomationProperties.SetAutomationId(_btnRefresh, "dbStructRefresh");
            AutomationProperties.SetAutomationId(_btnViewDdl, "dbStructViewDdl");
            _btnRefresh.Click += async (_, _) => await OnRefreshClickAsync();
            _btnViewDdl.Click += async (_, _) => await OnViewDdlClickAsync();
            topButtons.Children.Add(_btnRefresh);
            topButtons.Children.Add(_btnViewDdl);
            Grid.SetColumn(topButtons, 1);
            topGrid.Children.Add(topButtons);
            topBar.Child = topGrid;
            DockPanel.SetDock(topBar, Dock.Top);
            root.Children.Add(topBar);

            // ==================== 底部按钮条 ====================
            var bottom = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(14, 8, 14, 8)
            };
            bottom.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            bottom.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var bottomGrid = new Grid();
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _lblStatus.Text = "";
            _lblStatus.VerticalAlignment = VerticalAlignment.Center;
            _lblStatus.TextTrimming = TextTrimming.CharacterEllipsis;
            _lblStatus.Margin = new Thickness(0, 0, 12, 0);
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblStatus.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblStatus.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            Grid.SetColumn(_lblStatus, 0);
            bottomGrid.Children.Add(_lblStatus);

            var bottomButtons = new StackPanel { Orientation = Orientation.Horizontal };
            _btnClose = DialogUi.Btn("关闭");
            _btnClose.MinWidth = 76;
            _btnClose.Margin = new Thickness(0, 0, 8, 0);
            _btnClose.IsCancel = true;
            AutomationProperties.SetAutomationId(_btnClose, "dbStructClose");
            _btnClose.Click += (_, _) => Close();
            bottomButtons.Children.Add(_btnClose);

            _btnApply = DialogUi.Btn("应用修改", primary: true);
            _btnApply.MinWidth = 88;
            AutomationProperties.SetAutomationId(_btnApply, "dbStructApply");
            _btnApply.Click += async (_, _) => await OnApplyClickAsync();
            bottomButtons.Children.Add(_btnApply);
            Grid.SetColumn(bottomButtons, 1);
            bottomGrid.Children.Add(bottomButtons);
            bottom.Child = bottomGrid;
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);

            // ==================== 列 / 索引页签 ====================
            _tabs.SetResourceReference(FrameworkElement.StyleProperty, "TkToolTabs");
            _tabs.SetResourceReference(Control.BackgroundProperty, "Tk.Window");
            AutomationProperties.SetAutomationId(_tabs, "dbStructTabs");
            _tabs.Items.Add(new TabItem
            {
                Header = "列",
                Style = (Style)FindResource("TkToolTabItemLeft"),
                Content = BuildColumnsPage()
            });
            _tabs.Items.Add(new TabItem
            {
                Header = "索引",
                Style = (Style)FindResource("TkToolTabItemLeft"),
                Content = BuildIndexesPage()
            });
            _tabs.Items.Add(new TabItem
            {
                Header = "外键",
                Style = (Style)FindResource("TkToolTabItemLeft"),
                Content = BuildForeignKeysPage()
            });
            _tabs.SelectedIndex = 0;
            root.Children.Add(_tabs);

            Content = root;
            UpdateButtons();
            Loaded += (_, _) =>
            {
                if (_loadStarted) return;
                _loadStarted = true;
                _ = LoadAsync();
            };
            Closing += (_, e) =>
            {
                if (_busy)
                {
                    e.Cancel = true;
                    return;
                }
                if (_loadedOnce && HasPendingChanges() &&
                    Alert.ShowConfirm(this, "有尚未应用的结构修改，关闭会丢弃这些修改。是否继续？", "关闭表设计器")
                    != MessageBoxResult.Yes)
                    e.Cancel = true;
            };
        }

        private Button MakeToolButton(string text)
        {
            var b = DialogUi.Btn(text);
            b.MinWidth = 72;
            b.Margin = new Thickness(0, 0, 6, 0);
            return b;
        }

        private DockPanel BuildColumnsPage()
        {
            var page = new DockPanel { LastChildFill = true };
            var bar = BuildPageBar(
                out _btnAddColumn, "添加列", "dbStructAddColumn",
                out _btnDeleteColumn, "删除选中列", "dbStructDeleteColumn",
                "类型可下拉选择、输入即过滤；取消“可空”即 NOT NULL；默认值留空=无默认，字符串自动加引号；应用前会显示 DDL 预览并确认");
            _btnAddColumn.Click += (_, _) => AddColumnRow();
            _btnDeleteColumn.Click += (_, _) => DeleteSelectedColumn();
            DockPanel.SetDock(bar, Dock.Top);
            page.Children.Add(bar);

            var header = MakeHeader(new[] { "#", "列名", "类型", "可空", "主键", "自增", "默认值", "注释" },
                ColumnGridDefs());
            DockPanel.SetDock(header, Dock.Top);
            page.Children.Add(header);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false
            };
            scroll.SetResourceReference(BackgroundProperty, "Tk.Surface");
            scroll.Content = _colsPanel;
            page.Children.Add(scroll);
            return page;
        }

        private DockPanel BuildIndexesPage()
        {
            var page = new DockPanel { LastChildFill = true };
            var bar = BuildPageBar(
                out _btnAddIndex, "添加索引", "dbStructAddIndex",
                out _btnDeleteIndex, "删除选中索引", "dbStructDeleteIndex",
                "列用逗号分隔，可写 列名(前缀长度)；主键在“列”页签通过勾选维护");
            _btnAddIndex.Click += (_, _) => AddIndexRow();
            _btnDeleteIndex.Click += (_, _) => DeleteSelectedIndex();
            DockPanel.SetDock(bar, Dock.Top);
            page.Children.Add(bar);

            var header = MakeHeader(new[] { "#", "索引名", "唯一", "列（逗号分隔）" }, IndexGridDefs());
            DockPanel.SetDock(header, Dock.Top);
            page.Children.Add(header);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false
            };
            scroll.SetResourceReference(BackgroundProperty, "Tk.Surface");
            scroll.Content = _indexesPanel;
            page.Children.Add(scroll);
            return page;
        }

        private DockPanel BuildForeignKeysPage()
        {
            var page = new DockPanel { LastChildFill = true };
            var bar = BuildPageBar(
                out _btnAddFk, "添加外键", "dbStructAddFk",
                out _btnDeleteFk, "删除选中外键", "dbStructDeleteFk",
                "列用逗号分隔且顺序需与引用列一致；引用库留空=同库；应用前会显示 DDL 预览并确认");
            _btnAddFk.Click += (_, _) => AddFkRow();
            _btnDeleteFk.Click += (_, _) => DeleteSelectedFk();
            DockPanel.SetDock(bar, Dock.Top);
            page.Children.Add(bar);

            var header = MakeHeader(new[]
            { "#", "外键名", "本表列", "引用库", "引用表", "引用列", "ON DELETE", "ON UPDATE" }, FkGridDefs());
            DockPanel.SetDock(header, Dock.Top);
            page.Children.Add(header);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false
            };
            scroll.SetResourceReference(BackgroundProperty, "Tk.Surface");
            scroll.Content = _fksPanel;
            page.Children.Add(scroll);
            return page;
        }

        private Border BuildPageBar(out Button addBtn, string addText, string addId,
            out Button delBtn, string delText, string delId, string hintText)
        {
            var bar = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(8, 6, 8, 6) };
            bar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            bar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            addBtn = MakeToolButton(addText);
            delBtn = MakeToolButton(delText);
            AutomationProperties.SetAutomationId(addBtn, addId);
            AutomationProperties.SetAutomationId(delBtn, delId);
            addBtn.Margin = new Thickness(0, 0, 6, 0);
            sp.Children.Add(addBtn);
            sp.Children.Add(delBtn);
            var hint = ToolUi.MakeHint(hintText, new Thickness(10, 0, 0, 0));
            hint.VerticalAlignment = VerticalAlignment.Center;
            sp.Children.Add(hint);
            var scroll = new ScrollViewer
            {
                Content = sp,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false
            };
            bar.Child = scroll;
            return bar;
        }

        private static GridLength[] ColumnGridDefs()
        {
            var list = new List<GridLength>();
            foreach (double w in ColumnWidths) list.Add(new GridLength(w));
            list.Add(new GridLength(1, GridUnitType.Star));
            return list.ToArray();
        }

        private static GridLength[] IndexGridDefs()
        {
            var list = new List<GridLength>();
            foreach (double w in IndexWidths) list.Add(new GridLength(w));
            list.Add(new GridLength(1, GridUnitType.Star));
            return list.ToArray();
        }

        private static GridLength[] FkGridDefs()
        {
            var list = new List<GridLength>();
            foreach (double w in ForeignKeyWidths) list.Add(new GridLength(w));
            list.Add(new GridLength(1, GridUnitType.Star));
            return list.ToArray();
        }

        private Border MakeHeader(string[] headers, GridLength[] widths)
        {
            var bd = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Height = ToolUi.RowH + 6 };
            bd.SetResourceReference(Border.BackgroundProperty, "Tk.Header");
            bd.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            var grid = new Grid();
            foreach (var w in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            for (int i = 0; i < headers.Length; i++)
            {
                bool center = i == 0 || (widths.Length == ColumnWidths.Length + 1 && (i == 3 || i == 4 || i == 5))
                              || (widths.Length == IndexWidths.Length + 1 && i == 2);
                var cell = new Border { BorderThickness = new Thickness(0, 0, 1, 0) };
                cell.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
                var tb = new TextBlock
                {
                    Text = headers[i],
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Left,
                    Margin = new Thickness(5, 0, 4, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = headers[i]
                };
                tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
                tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
                cell.Child = tb;
                Grid.SetColumn(cell, i);
                grid.Children.Add(cell);
            }
            bd.Child = grid;
            return bd;
        }

        private static TextBox MakeCellEdit(string text, string tooltip)
        {
            var tb = new TextBox
            {
                Text = text ?? "",
                Height = ToolUi.RowH,
                MinHeight = 0,
                Padding = new Thickness(4, 0, 4, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2),
                ToolTip = tooltip,
                TextWrapping = TextWrapping.NoWrap
            };
            tb.SetResourceReference(FrameworkElement.StyleProperty, "TkInput");
            tb.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            tb.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            return tb;
        }

        /// <summary>类型输入框：可下拉候选，输入即过滤；候选里只放基础类型名，长度/精度由用户补在括号里。</summary>
        private ComboBox MakeTypeCombo(string text, string tooltip)
        {
            var cb = new ComboBox
            {
                IsEditable = true,
                IsTextSearchEnabled = false,
                StaysOpenOnEdit = true,
                Height = ToolUi.RowH,
                MinHeight = 0,
                Margin = new Thickness(2),
                ToolTip = tooltip,
                MaxDropDownHeight = 240
            };
            cb.SetResourceReference(FrameworkElement.StyleProperty, "TkCombo");
            cb.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            cb.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            cb.ItemsSource = _columnTypes.ToList();
            cb.Text = text ?? "";
            AttachTypeFilter(cb, text ?? "", _columnTypes);
            return cb;
        }

        private static void AttachTypeFilter(ComboBox cb, string initialText, IReadOnlyList<string> allTypes)
        {
            bool updating = false;
            bool scheduled = false;
            bool lastWasSelection = false;
            bool pickPending = false;
            int pickGeneration = 0;
            string keepText = initialText;

            TextBox? Edit() => cb.Template?.FindName("PART_EditableTextBox", cb) as TextBox;

            void SetItems(IReadOnlyList<string> items)
            {
                if (SameTypes(cb.ItemsSource, items)) return;
                updating = true;
                try { cb.ItemsSource = items.ToList(); }
                finally { updating = false; }
            }

            // 换候选、选中候选都可能改写可编辑文本，只在真的被改掉时还原，并保住用户光标
            void RestoreText(string value, int caret)
            {
                var edit = Edit();
                if (edit == null) return;
                bool textDiffers = !string.Equals(edit.Text, value, StringComparison.Ordinal);
                bool comboDiffers = !string.Equals(cb.Text, value, StringComparison.Ordinal);
                if (!textDiffers && !comboDiffers) return;
                updating = true;
                try
                {
                    // ComboBox.Text 是 DDL 拼装的取值来源，必须与编辑框保持一致
                    if (comboDiffers) cb.Text = value;
                    if (textDiffers) edit.Text = value;
                    edit.CaretIndex = Math.Clamp(caret, 0, value.Length);
                }
                finally { updating = false; }
            }

            void ScheduleFilter()
            {
                if (scheduled) return;
                scheduled = true;
                int generation = pickGeneration;
                // 等本次输入落定后再过滤，TextChanged 里读到的光标还是旧值
                cb.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    scheduled = false;
                    if (updating || generation != pickGeneration) return;
                    var edit = Edit();
                    if (edit == null) return;
                    string typed = edit.Text;
                    int caret = edit.CaretIndex;
                    lastWasSelection = false;
                    keepText = typed;
                    SetItems(MatchColumnTypes(typed, allTypes));
                    RestoreText(typed, caret);
                    if (cb.IsKeyboardFocusWithin) cb.IsDropDownOpen = true;
                }));
            }

            void PickComposed(string picked)
            {
                pickGeneration++;
                string final = ComposeTypeText(picked, keepText);
                lastWasSelection = true;
                keepText = final;
                RestoreText(final, final.Length);
            }

            void RestoreAllTypes()
            {
                if (updating || !lastWasSelection) return;
                SetItems(allTypes);
                RestoreText(keepText, keepText.Length);
            }

            void Hook()
            {
                var edit = Edit();
                if (edit == null) return;

                edit.TextChanged += (_, _) =>
                {
                    if (updating) return;
                    bool wasPick = pickPending;
                    pickPending = false;
                    // 只有紧跟在选中候选之后的那次文本变化才算“选中”，否则会把用户输入当成选中
                    if (wasPick && cb.SelectedItem is string picked
                                 && string.Equals(edit.Text, picked, StringComparison.Ordinal))
                    {
                        PickComposed(picked);
                        return;
                    }
                    ScheduleFilter();
                };

                cb.SelectionChanged += (_, _) =>
                {
                    if (updating || cb.SelectedItem is not string picked) return;
                    pickPending = true;
                    PickComposed(picked);
                };

                // 选完再展开：恢复全量候选，方便改选其它类型
                cb.DropDownOpened += (_, _) => RestoreAllTypes();
                cb.DropDownClosed += (_, _) =>
                {
                    pickPending = false;
                    RestoreAllTypes();
                };
            }

            cb.Loaded += (_, _) =>
            {
                cb.ApplyTemplate();
                Hook();
            };
        }

        private static List<string> MatchColumnTypes(string keyword, IReadOnlyList<string> allTypes)
        {
            if (string.IsNullOrWhiteSpace(keyword)) return allTypes.ToList();
            string kw = keyword.Trim();
            var hit = RankTypes(kw, allTypes);
            if (hit.Count == 0)
            {
                int p = kw.IndexOf('(');
                if (p > 0) hit = RankTypes(kw[..p].Trim(), allTypes);
            }
            // 没有命中时回退全量，避免下拉一片空白
            return hit.Count > 0 ? hit : allTypes.ToList();
        }

        private static List<string> RankTypes(string keyword, IReadOnlyList<string> allTypes)
        {
            var starts = new List<string>();
            var contains = new List<string>();
            foreach (string t in allTypes)
            {
                if (t.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)) starts.Add(t);
                else if (t.Contains(keyword, StringComparison.OrdinalIgnoreCase)) contains.Add(t);
            }
            starts.AddRange(contains);
            return starts;
        }

        private static string ComposeTypeText(string picked, string previous)
        {
            if (string.IsNullOrEmpty(previous)) return picked;
            int p = previous.IndexOf('(');
            if (p <= 0) return picked;
            if (!string.Equals(previous[..p].Trim(), picked, StringComparison.OrdinalIgnoreCase)) return picked;
            return picked + previous[p..];
        }

        private static bool SameTypes(object? source, IReadOnlyList<string> target)
        {
            if (source is not System.Collections.IEnumerable seq) return false;
            int i = 0;
            foreach (object? item in seq)
            {
                if (i >= target.Count) return false;
                if (item is not string s || !string.Equals(s, target[i], StringComparison.Ordinal)) return false;
                i++;
            }
            return i == target.Count;
        }

        private static CheckBox MakeCellCheck(bool value, string tooltip)
        {
            var cb = new CheckBox
            {
                IsChecked = value,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = tooltip
            };
            cb.SetResourceReference(FrameworkElement.StyleProperty, "TkCheck");
            return cb;
        }

        private static Border WrapCell(UIElement child, int col)
        {
            var bd = new Border { BorderThickness = new Thickness(0, 0, 1, 0), Child = child };
            bd.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            Grid.SetColumn(bd, col);
            return bd;
        }

        private ColumnEditRow CreateColumnRow(DbColumnInfo? original)
        {
            var row = new ColumnEditRow { Original = original };
            bool isSqlite = _session.Kind == DbProviderKind.Sqlite;
            string autoTip = _session.Kind switch
            {
                DbProviderKind.Sqlite => "AUTOINCREMENT（仅单列 INTEGER 主键）",
                DbProviderKind.PostgreSql => "自增（GENERATED BY DEFAULT AS IDENTITY，仅整数类型）",
                DbProviderKind.SqlServer => "自增（IDENTITY，仅整数类型且不允许 NULL）",
                _ => "AUTO_INCREMENT"
            };
            row.NameEdit = MakeCellEdit(original?.Name ?? "", "列名");
            string defaultType = _session.Kind == DbProviderKind.Sqlite ? "text" : "varchar(100)";
            row.TypeEdit = MakeTypeCombo(original?.ColumnType ?? defaultType,
                "类型：可下拉选择，输入即过滤；如 int、bigint、varchar(100)、decimal(10,2)、datetime、text");
            row.NullCheck = MakeCellCheck(original?.AllowNull ?? true, "允许 NULL");
            row.PkCheck = MakeCellCheck(original?.IsPrimaryKey ?? false, "主键");
            row.AutoCheck = MakeCellCheck(original?.IsAutoIncrement ?? false, autoTip);
            string defText = original != null && original.HasDefault
                ? (original.DefaultValue.Length == 0 ? "''" : original.DefaultValue)
                : "";
            row.DefaultEdit = MakeCellEdit(defText,
                "默认值：留空=无默认；字符串自动加引号；CURRENT_TIMESTAMP 等函数原样；可用 '' 表示空字符串");
            row.CommentEdit = MakeCellEdit(original?.Comment ?? "", "列注释");
            if (isSqlite)
            {
                // SQLite 没有列注释，禁用输入并忽略该字段，避免误以为会保存
                row.CommentEdit.IsEnabled = false;
                row.CommentEdit.Text = "";
                row.CommentEdit.ToolTip = "SQLite 不支持列注释";
            }

            row.IndexText = new TextBlock
            {
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.IndexText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            row.IndexText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            row.IndexText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            row.IndexHost = new Border { Child = row.IndexText };
            row.IndexHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");

            var grid = new Grid();
            foreach (var w in ColumnGridDefs()) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            Grid.SetColumn(row.IndexHost, 0);
            grid.Children.Add(row.IndexHost);
            grid.Children.Add(WrapCell(row.NameEdit, 1));
            grid.Children.Add(WrapCell(row.TypeEdit, 2));
            grid.Children.Add(WrapCell(row.NullCheck, 3));
            grid.Children.Add(WrapCell(row.PkCheck, 4));
            grid.Children.Add(WrapCell(row.AutoCheck, 5));
            grid.Children.Add(WrapCell(row.DefaultEdit, 6));
            grid.Children.Add(WrapCell(row.CommentEdit, 7));

            row.RowHost = new Border { Child = grid, BorderThickness = new Thickness(0, 0, 0, 1) };
            row.RowHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            row.RowHost.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            row.RowHost.PreviewMouseLeftButtonDown += (_, _) =>
            {
                int idx = _columnRows.IndexOf(row);
                if (idx >= 0) SelectColumnRow(idx);
            };
            KeyboardFocusChangedEventHandler focus = (_, _) =>
            {
                int idx = _columnRows.IndexOf(row);
                if (idx >= 0) SelectColumnRow(idx);
            };
            foreach (var fe in new FrameworkElement[]
                     { row.NameEdit, row.TypeEdit, row.NullCheck, row.PkCheck, row.AutoCheck, row.DefaultEdit, row.CommentEdit })
                fe.GotKeyboardFocus += focus;
            return row;
        }

        private IndexEditRow CreateIndexRow(DbIndexInfo? original)
        {
            var row = new IndexEditRow { Original = original };
            row.NameEdit = MakeCellEdit(original?.Name ?? "", "索引名");
            row.UniqueCheck = MakeCellCheck(original?.Unique ?? false, "唯一索引");
            row.ColumnsEdit = MakeCellEdit(original?.ColumnsText ?? "",
                "索引列，逗号分隔，可写 列名(前缀长度)，如 name, created_at");

            row.IndexText = new TextBlock
            {
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.IndexText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            row.IndexText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            row.IndexText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            row.IndexHost = new Border { Child = row.IndexText };
            row.IndexHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");

            var grid = new Grid();
            foreach (var w in IndexGridDefs()) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            Grid.SetColumn(row.IndexHost, 0);
            grid.Children.Add(row.IndexHost);
            grid.Children.Add(WrapCell(row.NameEdit, 1));
            grid.Children.Add(WrapCell(row.UniqueCheck, 2));
            grid.Children.Add(WrapCell(row.ColumnsEdit, 3));

            row.RowHost = new Border { Child = grid, BorderThickness = new Thickness(0, 0, 0, 1) };
            row.RowHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            row.RowHost.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            row.RowHost.PreviewMouseLeftButtonDown += (_, _) =>
            {
                int idx = _indexRows.IndexOf(row);
                if (idx >= 0) SelectIndexRow(idx);
            };
            KeyboardFocusChangedEventHandler focus = (_, _) =>
            {
                int idx = _indexRows.IndexOf(row);
                if (idx >= 0) SelectIndexRow(idx);
            };
            foreach (var fe in new FrameworkElement[] { row.NameEdit, row.UniqueCheck, row.ColumnsEdit })
                fe.GotKeyboardFocus += focus;
            return row;
        }

        /// <summary>级联动作下拉（不可输入），值统一大写并保证与 DDL 构造器认可的集合一致。</summary>
        private static ComboBox MakeActionCombo(string? value, string tooltip)
        {
            var cb = new ComboBox
            {
                IsEditable = false,
                Height = ToolUi.RowH,
                MinHeight = 0,
                Margin = new Thickness(2),
                ToolTip = tooltip
            };
            cb.SetResourceReference(FrameworkElement.StyleProperty, "TkCombo");
            cb.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            cb.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            foreach (string action in ReferentialActionValues) cb.Items.Add(action);
            string raw = string.Join(" ", (value ?? "").Split(new[] { ' ', '\t' },
                StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
            string normalized = ReferentialActionValues.FirstOrDefault(
                a => string.Equals(a, raw, StringComparison.OrdinalIgnoreCase)) ?? "";
            if (normalized.Length == 0)
            {
                if (raw.Length == 0) normalized = ReferentialActionValues[0];
                else
                {
                    // 服务端返回了候选之外的动作：作为额外项保留，避免应用时被当成修改
                    normalized = raw;
                    cb.Items.Add(raw);
                }
            }
            cb.SelectedItem = normalized;
            return cb;
        }

        private ForeignKeyEditRow CreateForeignKeyRow(DbForeignKeyInfo? original)
        {
            var row = new ForeignKeyEditRow { Original = original };
            row.NameEdit = MakeCellEdit(original?.Name ?? "",
                "外键约束名，留空时无法生成 DDL；建议形如 fk_表名_引用表");
            row.ColumnsEdit = MakeCellEdit(original?.ColumnsText ?? "", "本表列，逗号分隔，顺序需与引用列一致");
            row.RefDatabaseEdit = MakeCellEdit(original?.ReferencedDatabase ?? "",
                "引用库，留空表示同库");
            row.RefTableEdit = MakeCellEdit(original?.ReferencedTable ?? "", "引用表");
            row.RefColumnsEdit = MakeCellEdit(original?.ReferencedColumnsText ?? "", "引用列，逗号分隔");
            row.OnDeleteEdit = MakeActionCombo(original?.OnDelete, "ON DELETE 级联动作");
            row.OnUpdateEdit = MakeActionCombo(original?.OnUpdate, "ON UPDATE 级联动作");

            row.IndexText = new TextBlock
            {
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.IndexText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            row.IndexText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            row.IndexText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            row.IndexHost = new Border { Child = row.IndexText };
            row.IndexHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");

            var grid = new Grid();
            foreach (var w in FkGridDefs()) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            Grid.SetColumn(row.IndexHost, 0);
            grid.Children.Add(row.IndexHost);
            grid.Children.Add(WrapCell(row.NameEdit, 1));
            grid.Children.Add(WrapCell(row.ColumnsEdit, 2));
            grid.Children.Add(WrapCell(row.RefDatabaseEdit, 3));
            grid.Children.Add(WrapCell(row.RefTableEdit, 4));
            grid.Children.Add(WrapCell(row.RefColumnsEdit, 5));
            grid.Children.Add(WrapCell(row.OnDeleteEdit, 6));
            grid.Children.Add(WrapCell(row.OnUpdateEdit, 7));

            row.RowHost = new Border { Child = grid, BorderThickness = new Thickness(0, 0, 0, 1) };
            row.RowHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            row.RowHost.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            row.RowHost.PreviewMouseLeftButtonDown += (_, _) =>
            {
                int idx = _fkRows.IndexOf(row);
                if (idx >= 0) SelectFkRow(idx);
            };
            KeyboardFocusChangedEventHandler focus = (_, _) =>
            {
                int idx = _fkRows.IndexOf(row);
                if (idx >= 0) SelectFkRow(idx);
            };
            foreach (var fe in new FrameworkElement[]
                     { row.NameEdit, row.ColumnsEdit, row.RefDatabaseEdit, row.RefTableEdit, row.RefColumnsEdit,
                       row.OnDeleteEdit, row.OnUpdateEdit })
                fe.GotKeyboardFocus += focus;
            return row;
        }

        private void RebuildColumnRows(IEnumerable<DbColumnInfo> columns)
        {
            _colsPanel.Children.Clear();
            _columnRows.Clear();
            _selectedColumn = -1;
            foreach (var c in columns)
            {
                var row = CreateColumnRow(c);
                _columnRows.Add(row);
                _colsPanel.Children.Add(row.RowHost);
            }
            RenumberColumns();
            UpdateButtons();
        }

        private void RebuildIndexRows(IEnumerable<DbIndexInfo> indexes)
        {
            _indexesPanel.Children.Clear();
            _indexRows.Clear();
            _selectedIndex = -1;
            foreach (var idx in indexes)
            {
                var row = CreateIndexRow(idx);
                _indexRows.Add(row);
                _indexesPanel.Children.Add(row.RowHost);
            }
            RenumberIndexes();
            UpdateButtons();
        }

        private void RenumberColumns()
        {
            for (int i = 0; i < _columnRows.Count; i++)
                _columnRows[i].IndexText.Text = (i + 1).ToString();
        }

        private void RenumberIndexes()
        {
            for (int i = 0; i < _indexRows.Count; i++)
                _indexRows[i].IndexText.Text = (i + 1).ToString();
        }

        private void SelectColumnRow(int index)
        {
            if (index < 0 || index >= _columnRows.Count) return;
            if (_selectedColumn == index) return;
            if (_selectedColumn >= 0 && _selectedColumn < _columnRows.Count)
                SetColumnRowSelected(_columnRows[_selectedColumn], false);
            _selectedColumn = index;
            SetColumnRowSelected(_columnRows[index], true);
            UpdateButtons();
        }

        private void SelectIndexRow(int index)
        {
            if (index < 0 || index >= _indexRows.Count) return;
            if (_selectedIndex == index) return;
            if (_selectedIndex >= 0 && _selectedIndex < _indexRows.Count)
                SetIndexRowSelected(_indexRows[_selectedIndex], false);
            _selectedIndex = index;
            SetIndexRowSelected(_indexRows[index], true);
            UpdateButtons();
        }

        private static void SetColumnRowSelected(ColumnEditRow row, bool selected)
        {
            row.RowHost.SetResourceReference(Border.BackgroundProperty, selected ? "Tk.Selection" : "Tk.Surface");
            row.IndexHost.SetResourceReference(Border.BackgroundProperty, selected ? "Tk.Selection" : "Tk.Surface");
            row.IndexText.SetResourceReference(TextBlock.ForegroundProperty, selected ? "Tk.SelectionText" : "Tk.Muted");
        }

        private static void SetIndexRowSelected(IndexEditRow row, bool selected)
        {
            row.RowHost.SetResourceReference(Border.BackgroundProperty, selected ? "Tk.Selection" : "Tk.Surface");
            row.IndexHost.SetResourceReference(Border.BackgroundProperty, selected ? "Tk.Selection" : "Tk.Surface");
            row.IndexText.SetResourceReference(TextBlock.ForegroundProperty, selected ? "Tk.SelectionText" : "Tk.Muted");
        }

        private void AddColumnRow()
        {
            if (_busy || !_loadedOnce) return;
            var row = CreateColumnRow(null);
            _columnRows.Add(row);
            _colsPanel.Children.Add(row.RowHost);
            RenumberColumns();
            SelectColumnRow(_columnRows.Count - 1);
            row.RowHost.BringIntoView();
            row.NameEdit.Focus();
        }

        private void DeleteSelectedColumn()
        {
            if (_busy || _selectedColumn < 0 || _selectedColumn >= _columnRows.Count) return;
            var row = _columnRows[_selectedColumn];
            if (row.Original != null)
            {
                if (Alert.ShowConfirm(this,
                        $"从设计中移除已有列“{row.Original.Name}”？\n点击“应用修改”后会删除该列及其数据，此操作不可撤销。",
                        "删除列") != MessageBoxResult.Yes)
                    return;
            }
            int idx = _selectedColumn;
            _columnRows.RemoveAt(idx);
            _colsPanel.Children.Remove(row.RowHost);
            RenumberColumns();
            _selectedColumn = -1;
            if (_columnRows.Count > 0)
                SelectColumnRow(Math.Min(idx, _columnRows.Count - 1));
            else
                UpdateButtons();
        }

        private void AddIndexRow()
        {
            if (_busy || !_loadedOnce) return;
            var row = CreateIndexRow(null);
            _indexRows.Add(row);
            _indexesPanel.Children.Add(row.RowHost);
            RenumberIndexes();
            SelectIndexRow(_indexRows.Count - 1);
            row.RowHost.BringIntoView();
            row.NameEdit.Focus();
        }

        private void DeleteSelectedIndex()
        {
            if (_busy || _selectedIndex < 0 || _selectedIndex >= _indexRows.Count) return;
            var row = _indexRows[_selectedIndex];
            if (row.Original != null)
            {
                if (Alert.ShowConfirm(this,
                        $"从设计中移除索引“{row.Original.Name}”？\n点击“应用修改”后将删除该索引（若为约束索引会同时删除对应约束）。",
                        "删除索引") != MessageBoxResult.Yes)
                    return;
            }
            int idx = _selectedIndex;
            _indexRows.RemoveAt(idx);
            _indexesPanel.Children.Remove(row.RowHost);
            RenumberIndexes();
            _selectedIndex = -1;
            if (_indexRows.Count > 0)
                SelectIndexRow(Math.Min(idx, _indexRows.Count - 1));
            else
                UpdateButtons();
        }

        private void RebuildForeignKeyRows(IEnumerable<DbForeignKeyInfo> foreignKeys)
        {
            _fksPanel.Children.Clear();
            _fkRows.Clear();
            _selectedFk = -1;
            foreach (var fk in foreignKeys)
            {
                var row = CreateForeignKeyRow(fk);
                _fkRows.Add(row);
                _fksPanel.Children.Add(row.RowHost);
            }
            RenumberForeignKeys();
            UpdateButtons();
        }

        private void RenumberForeignKeys()
        {
            for (int i = 0; i < _fkRows.Count; i++)
                _fkRows[i].IndexText.Text = (i + 1).ToString();
        }

        private void SelectFkRow(int index)
        {
            if (index < 0 || index >= _fkRows.Count) return;
            if (_selectedFk == index) return;
            if (_selectedFk >= 0 && _selectedFk < _fkRows.Count)
                SetFkRowSelected(_fkRows[_selectedFk], false);
            _selectedFk = index;
            SetFkRowSelected(_fkRows[index], true);
            UpdateButtons();
        }

        private static void SetFkRowSelected(ForeignKeyEditRow row, bool selected)
        {
            row.RowHost.SetResourceReference(Border.BackgroundProperty, selected ? "Tk.Selection" : "Tk.Surface");
            row.IndexHost.SetResourceReference(Border.BackgroundProperty, selected ? "Tk.Selection" : "Tk.Surface");
            row.IndexText.SetResourceReference(TextBlock.ForegroundProperty, selected ? "Tk.SelectionText" : "Tk.Muted");
        }

        private void AddFkRow()
        {
            if (_busy || !_loadedOnce) return;
            var row = CreateForeignKeyRow(null);
            _fkRows.Add(row);
            _fksPanel.Children.Add(row.RowHost);
            RenumberForeignKeys();
            SelectFkRow(_fkRows.Count - 1);
            row.RowHost.BringIntoView();
            row.NameEdit.Focus();
        }

        private void DeleteSelectedFk()
        {
            if (_busy || _selectedFk < 0 || _selectedFk >= _fkRows.Count) return;
            var row = _fkRows[_selectedFk];
            if (row.Original != null)
            {
                if (Alert.ShowConfirm(this,
                        $"从设计中移除外键“{row.Original.Name}”？\n点击“应用修改”后将删除该外键约束。",
                        "删除外键") != MessageBoxResult.Yes)
                    return;
            }
            int idx = _selectedFk;
            _fkRows.RemoveAt(idx);
            _fksPanel.Children.Remove(row.RowHost);
            RenumberForeignKeys();
            _selectedFk = -1;
            if (_fkRows.Count > 0)
                SelectFkRow(Math.Min(idx, _fkRows.Count - 1));
            else
                UpdateButtons();
        }

        private async Task LoadAsync()
        {
            if (_busy) return;
            if (!_session.IsOpen)
            {
                SetDialogStatus("连接已断开", true);
                return;
            }
            _busy = true;
            UpdateButtons();
            SetDialogStatus("正在加载表结构…", false);
            try
            {
                await LoadCoreAsync();
                _loadedOnce = true;
                string fkNote = _fkLoadError.Length > 0
                    ? "外键读取失败（" + _fkLoadError + "）"
                    : $"外键 {_fkRows.Count}";
                SetDialogStatus(
                    $"已加载 {_originalColumns.Count} 列 · 索引 {_indexRows.Count} · {fkNote}（主键在“列”页签维护）",
                    _fkLoadError.Length > 0);
            }
            catch (Exception ex)
            {
                SetDialogStatus("加载失败：" + FirstLine(ex.Message), true, full: ex.Message);
            }
            finally
            {
                _busy = false;
                UpdateButtons();
            }
        }

        private async Task LoadCoreAsync()
        {
            _fkLoadError = "";
            var cols = await _session.GetColumnsAsync(_database, _table);
            var indexes = await _session.GetIndexesAsync(_database, _table);
            List<DbForeignKeyInfo> fks;
            try
            {
                fks = await _session.GetForeignKeysAsync(_database, _table);
            }
            catch (Exception ex)
            {
                // 服务端读不到外键元数据时只让外键页签留空，不阻断列与索引的编辑
                fks = new List<DbForeignKeyInfo>();
                _fkLoadError = FirstLine(ex.Message);
            }
            _originalColumns.Clear();
            _originalColumns.AddRange(cols);
            _originalIndexes.Clear();
            _originalIndexes.AddRange(indexes);
            _originalForeignKeys.Clear();
            _originalForeignKeys.AddRange(fks);
            try
            {
                _schemaObjects = await _session.GetTableSchemaObjectsAsync(_database, _table);
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                // 仅 SQLite 重建表需要建表/索引/触发器 SQL，读取失败不阻断基本编辑
                _schemaObjects = new List<DbSchemaSqlItem>();
            }
            RebuildColumnRows(cols);
            // SQLite 的自动索引（UNIQUE 约束）与主键单独维护，不在索引页签里直接编辑
            RebuildIndexRows(indexes.Where(i => !i.Primary && !i.AutoCreated));
            RebuildForeignKeyRows(fks);
        }

        private async Task OnRefreshClickAsync()
        {
            if (_busy) return;
            if (HasPendingChanges() &&
                Alert.ShowConfirm(this, "刷新会丢弃尚未应用的修改，是否继续？", "刷新表结构") != MessageBoxResult.Yes)
                return;
            await LoadAsync();
        }

        private async Task OnViewDdlClickAsync()
        {
            if (_busy) return;
            try
            {
                var ddl = await _session.GetTableDdlAsync(_database, _table, false);
                if (string.IsNullOrWhiteSpace(ddl))
                {
                    SetDialogStatus("未获取到 DDL（表可能已不存在）", true);
                    return;
                }
                DbDdlDialog.ShowDdl(this, $"DDL - {_database}.{_table}", ddl);
            }
            catch (Exception ex)
            {
                SetDialogStatus("读取 DDL 失败：" + FirstLine(ex.Message), true, full: ex.Message);
                Alert.ShowError(this, "读取 DDL 失败：\n" + ex.Message, "DDL", ex);
            }
        }

        private DbDdlBuildResult BuildDdl()
        {
            var cols = _columnRows.Select(r => new DbColumnEdit
            {
                Original = r.Original,
                Name = r.NameEdit.Text,
                ColumnType = r.TypeEdit.Text,
                AllowNull = r.NullCheck.IsChecked == true,
                PrimaryKey = r.PkCheck.IsChecked == true,
                AutoIncrement = r.AutoCheck.IsChecked == true,
                DefaultValue = r.DefaultEdit.Text,
                Comment = r.CommentEdit.Text
            }).ToList();
            var idxs = _indexRows.Select(r => new DbIndexEdit
            {
                Original = r.Original,
                Name = r.NameEdit.Text,
                Unique = r.UniqueCheck.IsChecked == true,
                ColumnsText = r.ColumnsEdit.Text
            }).ToList();
            return DbTableDdlBuilder.BuildAlterTable(_database, _table, _originalColumns, cols,
                _originalIndexes, idxs, _originalForeignKeys, FkEdits(), new DbTableDesignContext
                {
                    Kind = _session.Kind,
                    ServerVersion = _session.ServerVersion ?? "",
                    SchemaObjects = _schemaObjects
                });
        }

        private List<DbForeignKeyEdit> FkEdits()
        {
            return _fkRows.Select(r => new DbForeignKeyEdit
            {
                Original = r.Original,
                Name = r.NameEdit.Text,
                ColumnsText = r.ColumnsEdit.Text,
                ReferencedDatabase = r.RefDatabaseEdit.Text,
                ReferencedTable = r.RefTableEdit.Text,
                ReferencedColumnsText = r.RefColumnsEdit.Text,
                OnDelete = ToolUi.ComboText(r.OnDeleteEdit),
                OnUpdate = ToolUi.ComboText(r.OnUpdateEdit)
            }).ToList();
        }

        private bool HasPendingChanges()
        {
            var b = BuildDdl();
            return !b.Success || b.HasChanges;
        }

        private async Task OnApplyClickAsync()
        {
            if (_busy || !_loadedOnce) return;
            var build = BuildDdl();
            if (!build.Success)
            {
                SetDialogStatus(build.Error, true);
                Alert.ShowError(this, build.Error, "表结构校验失败");
                return;
            }
            if (!build.HasChanges)
            {
                SetDialogStatus("没有需要应用的修改", false);
                return;
            }
            if (!DbDdlDialog.Confirm(this, $"确认执行表结构修改 - {_database}.{_table}", build.Sql, "执行修改",
                    string.IsNullOrWhiteSpace(build.Note) ? null : build.Note))
                return;

            _busy = true;
            UpdateButtons();
            SetDialogStatus("正在执行 DDL…", false);
            try
            {
                await _session.ExecuteTableDdlAsync(build);
                Modified = true;
                _setStatus?.Invoke($"表结构已更新：{_database}.{_table}", false);
                try
                {
                    await LoadCoreAsync();
                    SetDialogStatus("表结构修改成功，已刷新", false, true);
                }
                catch (Exception reloadEx)
                {
                    SetDialogStatus("DDL 已执行，但刷新结构失败：" + FirstLine(reloadEx.Message), true, full: reloadEx.Message);
                }
            }
            catch (Exception ex)
            {
                SetDialogStatus("执行失败：" + FirstLine(ex.Message), true, full: ex.Message);
                Alert.ShowError(this, "表结构修改失败：\n" + ex.Message, "执行失败", ex);
            }
            finally
            {
                _busy = false;
                UpdateButtons();
            }
        }

        private void UpdateButtons()
        {
            _btnRefresh.IsEnabled = !_busy;
            _btnViewDdl.IsEnabled = !_busy;
            _btnAddColumn.IsEnabled = !_busy && _loadedOnce;
            _btnDeleteColumn.IsEnabled = !_busy && _selectedColumn >= 0 && _selectedColumn < _columnRows.Count;
            _btnAddIndex.IsEnabled = !_busy && _loadedOnce;
            _btnDeleteIndex.IsEnabled = !_busy && _selectedIndex >= 0 && _selectedIndex < _indexRows.Count;
            _btnAddFk.IsEnabled = !_busy && _loadedOnce;
            _btnDeleteFk.IsEnabled = !_busy && _selectedFk >= 0 && _selectedFk < _fkRows.Count;
            _btnApply.IsEnabled = !_busy && _loadedOnce;
            _btnClose.IsEnabled = !_busy;
        }

        private void SetDialogStatus(string text, bool error, bool success = false, string? full = null)
        {
            _lblStatus.Text = text ?? "";
            _lblStatus.ToolTip = full ?? (text ?? "");
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty,
                error ? "Tk.DangerFg" : (success ? "Tk.SuccessFg" : "Tk.Muted"));
        }

        private static string FirstLine(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int idx = text.IndexOfAny(new[] { '\r', '\n' });
            return idx >= 0 ? text[..idx] : text;
        }
    }
}
