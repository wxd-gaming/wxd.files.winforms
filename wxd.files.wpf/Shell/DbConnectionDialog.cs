using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 数据库连接对话框：新建连接分两步——先选择数据库类型（MySQL / SQLite / PostgreSQL / SQL Server / HBase），
    /// 再填写该类型的连接信息；编辑已有连接直接进入连接信息页。
    /// 连接信息 / TLS·SSL / 高级 三页签按数据库类型动态显示（SQLite 无主机与密码，HBase 仅主机/端口/命名空间等）。
    /// 底部 测试 / 保存 / 保存并连接。
    /// </summary>
    internal sealed class DbConnectionDialog : Window
    {
        private static readonly string[] SslValues = { "Preferred", "None", "Required", "VerifyCA", "VerifyFull" };
        private static readonly string[] SslLabels =
        {
            "Preferred（优先 SSL，默认）",
            "None（不使用 SSL）",
            "Required（要求 SSL）",
            "VerifyCA（校验证书）",
            "VerifyFull（校验证书与主机名）"
        };
        private static readonly string[] ColorValues =
        {
            "#9CA3AF", "#22C55E", "#EAB308", "#F97316", "#EF4444", "#3B82F6", "#A855F7", "#06B6D4"
        };
        private static readonly string[] Categories = { "常用", "关系型数据库", "嵌入式数据库", "列族数据库" };
        private static readonly Dictionary<DbProviderKind, string> ProviderBadgeColors = new()
        {
            [DbProviderKind.MySql] = "#0EA5E9",
            [DbProviderKind.PostgreSql] = "#3B82F6",
            [DbProviderKind.SqlServer] = "#EF4444",
            [DbProviderKind.Sqlite] = "#22C55E",
            [DbProviderKind.HBase] = "#A855F7"
        };
        private static readonly Dictionary<DbProviderKind, string> ProviderBadgeText = new()
        {
            [DbProviderKind.MySql] = "My",
            [DbProviderKind.PostgreSql] = "Pg",
            [DbProviderKind.SqlServer] = "MS",
            [DbProviderKind.Sqlite] = "SL",
            [DbProviderKind.HBase] = "HB"
        };

        private sealed class FormRow
        {
            public TextBlock Label { get; init; } = new();
            public FrameworkElement Content { get; init; } = new();
            public bool Visible { get; set; } = true;
        }

        private readonly DbConnectionProfile? _existing;
        private DbProviderDefinition _provider = DbProviderCatalog.MySql;

        // 连接信息页字段
        private ToolField _url = new();
        private ToolField _name = new();
        private ToolField _host = new();
        private ToolField _port = new();
        private ToolField _username = new();
        private PasswordBox _passwordBox = new();
        private TextBox _passwordText = new();
        private Button _btnPasswordToggle = new();
        private ToolField _database = new();
        private Button _btnBrowseDb = new();
        private ToolField _urlParameters = new();
        private TextBox _remark = new();
        private TextBlock _remarkPlaceholder = new();
        private ComboBox _ssl = new();
        private ToolField _timeout = new();
        private CheckBox _chkReadOnly = new();
        private TextBlock _lblDbInfo = new();
        private TextBlock _lblTestStatus = new();
        private Button _btnTest = new();
        private Button _btnSave = new();
        private Button _btnSaveConnect = new();
        private Button _btnCancel = new();
        private TabControl _tabs = new();
        private TabItem _sslTab = new();
        private ComboBox _typeCombo = new();
        private TextBlock _urlParamsHint = new();
        private TextBlock _advancedHint = new();
        private readonly Dictionary<string, FormRow> _rows = new(StringComparer.OrdinalIgnoreCase);
        private bool _suppressTypeChange;

        // 选类型页
        private ToolField _typeSearch = new();
        private ListBox _categoryList = new();
        private WrapPanel _cardsPanel = new();
        private TextBlock _lblSelectedType = new();
        private DbProviderDefinition _pickerSelection = DbProviderCatalog.MySql;
        private UIElement? _pickerRoot;
        private UIElement? _detailsRoot;

        private readonly List<Border> _colorRings = new();
        private string _color = "";
        private CancellationTokenSource? _testCts;
        private bool _testing;
        private bool _showPassword;
        private DbConnectionProfile? _resultProfile;

        public DbConnectionProfile? Profile => _resultProfile;

        /// <summary>底部「保存并连接」触发；「保存」为 false。</summary>
        public bool ConnectAfterSave { get; private set; }

        public DbConnectionDialog(DbConnectionProfile? existing = null)
        {
            _existing = existing;
            Title = existing == null ? "新建连接" : "编辑连接";
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            SetResourceReference(StyleProperty, "TkWindow");
            AppBackground.AttachWindow(this);

            BuildFields();
            _detailsRoot = BuildDetailsRoot();
            _pickerRoot = BuildPickerRoot();

            if (existing != null)
            {
                _provider = DbProviderCatalog.Get(existing.ProviderId);
                Width = 660;
                Height = 640;
                Content = _detailsRoot;
                ApplyProvider(_provider, resetDefaults: false);
                LoadExisting(existing);
                _typeCombo.IsEnabled = false;
            }
            else
            {
                _provider = DbProviderCatalog.MySql;
                _pickerSelection = _provider;
                Width = 740;
                Height = 600;
                Content = _pickerRoot;
                SelectCard(_provider, rebuild: false);
                BuildCards();
            }
            SelectColor(_color);

            Loaded += (_, _) =>
            {
                if (existing == null && ReferenceEquals(Content, _pickerRoot))
                    _typeSearch.Edit.Focus();
                else
                {
                    _name.Edit.Focus();
                    _name.Edit.SelectAll();
                }
            };
            Closed += (_, _) =>
            {
                try { _testCts?.Cancel(); _testCts?.Dispose(); } catch { }
            };
        }

        // ==================== 字段与页面初始化 ====================

        private void BuildFields()
        {
            _url = ToolUi.MakeField("mysql://user:password@host:3306/database", double.NaN, new Thickness(0));
            AutomationProperties.SetAutomationId(_url.Edit, "dbConnUrl");
            _name = ToolUi.MakeField("连接名称，留空时自动生成", double.NaN, new Thickness(0));
            AutomationProperties.SetAutomationId(_name.Edit, "dbConnName");
            _host = ToolUi.MakeField("127.0.0.1", double.NaN, new Thickness(0));
            AutomationProperties.SetAutomationId(_host.Edit, "dbConnHost");
            _port = ToolUi.MakeField("3306", 96, new Thickness(0));
            AutomationProperties.SetAutomationId(_port.Edit, "dbConnPort");
            _username = ToolUi.MakeField("root", double.NaN, new Thickness(0));
            AutomationProperties.SetAutomationId(_username.Edit, "dbConnUser");
            _database = ToolUi.MakeField("可选", double.NaN, new Thickness(0));
            AutomationProperties.SetAutomationId(_database.Edit, "dbConnDatabase");
            _urlParameters = ToolUi.MakeField("charset=utf8mb4", double.NaN, new Thickness(0));
            AutomationProperties.SetAutomationId(_urlParameters.Edit, "dbConnUrlParams");
            _timeout = ToolUi.MakeField("1～300", 120, new Thickness(0));
            _timeout.Edit.Text = "15";
            AutomationProperties.SetAutomationId(_timeout.Edit, "dbConnTimeout");
            _chkReadOnly = ToolUi.MakeCheckBox("只读连接（拦截所有写语句）");
            AutomationProperties.SetAutomationId(_chkReadOnly, "dbConnReadOnly");
            _chkReadOnly.ToolTip = "只读连接下 SELECT / SHOW / EXPLAIN 等照常执行，其余语句会被会话层拦截";

            _passwordBox = MakePasswordBox();
            _passwordText = MakePasswordTextBox();
            _btnPasswordToggle = DialogUi.Btn("显示");
            _btnPasswordToggle.MinWidth = 56;
            _btnPasswordToggle.Height = ToolUi.RowH;
            _btnPasswordToggle.Margin = new Thickness(6, 0, 0, 0);
            AutomationProperties.SetAutomationId(_btnPasswordToggle, "dbConnPasswordToggle");
            _btnPasswordToggle.Click += (_, _) => TogglePassword();

            _btnBrowseDb = DialogUi.Btn("浏览…");
            _btnBrowseDb.MinWidth = 64;
            _btnBrowseDb.Height = ToolUi.RowH;
            _btnBrowseDb.Margin = new Thickness(6, 0, 0, 0);
            _btnBrowseDb.ToolTip = "选择已有的 SQLite 数据库文件（不存在的文件在连接时自动创建）";
            AutomationProperties.SetAutomationId(_btnBrowseDb, "dbConnBrowseFile");
            _btnBrowseDb.Click += (_, _) => BrowseSqliteFile();

            _remark = ToolUi.MakeEditor();
            _remark.Height = 64;
            _remark.AcceptsReturn = true;
            _remark.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            AutomationProperties.SetAutomationId(_remark, "dbConnRemark");
            _remarkPlaceholder = new TextBlock
            {
                Text = "请勿在备注中明文保存密码",
                IsHitTestVisible = false,
                Margin = new Thickness(8, 6, 0, 0),
                VerticalAlignment = VerticalAlignment.Top
            };
            _remarkPlaceholder.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _remarkPlaceholder.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _remarkPlaceholder.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            _remark.TextChanged += (_, _) =>
                _remarkPlaceholder.Visibility = string.IsNullOrEmpty(_remark.Text)
                    ? Visibility.Visible : Visibility.Collapsed;

            _ssl = ToolUi.MakeCombo(300, new Thickness(0), SslLabels);
            AutomationProperties.SetAutomationId(_ssl, "dbConnSsl");

            _lblDbInfo = MakeInfoText("当前配置 MySQL");

            _lblTestStatus = new TextBlock
            {
                Text = "",
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 12, 0)
            };
            _lblTestStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblTestStatus.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblTestStatus.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            AutomationProperties.SetAutomationId(_lblTestStatus, "dbConnTestStatus");

            _typeCombo = ToolUi.MakeCombo(280, new Thickness(0),
                DbProviderCatalog.All.Select(p => (object)p.DisplayName).ToArray());
            _typeCombo.HorizontalAlignment = HorizontalAlignment.Left;
            AutomationProperties.SetAutomationId(_typeCombo, "dbConnType");
            _typeCombo.SelectionChanged += (_, _) =>
            {
                if (_suppressTypeChange || _existing != null) return;
                int index = _typeCombo.SelectedIndex;
                if (index < 0 || index >= DbProviderCatalog.All.Count) return;
                var selected = DbProviderCatalog.All[index];
                if (selected.Kind == _provider.Kind) return;
                ApplyProvider(selected, resetDefaults: true);
            };

            _urlParamsHint = MakeCaptionText("");
            _advancedHint = MakeCaptionText("");
        }

        private UIElement BuildDetailsRoot()
        {
            var bar = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 8, 16, 8)
            };
            bar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            bar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_lblTestStatus, 0);
            barGrid.Children.Add(_lblTestStatus);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            _btnTest = DialogUi.Btn("测试");
            _btnSave = DialogUi.Btn("保存");
            _btnSaveConnect = DialogUi.Btn("保存并连接", primary: true);
            _btnCancel = DialogUi.Btn("取消");
            _btnTest.MinWidth = 72;
            _btnSave.MinWidth = 72;
            _btnSaveConnect.MinWidth = 104;
            _btnCancel.MinWidth = 72;
            _btnTest.Margin = new Thickness(0, 0, 8, 0);
            _btnCancel.Margin = new Thickness(0, 0, 8, 0);
            _btnSave.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnTest, "dbConnTest");
            AutomationProperties.SetAutomationId(_btnSave, "dbConnSave");
            AutomationProperties.SetAutomationId(_btnSaveConnect, "dbConnSaveConnect");
            AutomationProperties.SetAutomationId(_btnCancel, "dbConnCancel");
            _btnTest.Click += OnTestClick;
            _btnSave.Click += (_, _) => Save(connect: false);
            _btnSaveConnect.Click += (_, _) => Save(connect: true);
            _btnCancel.IsCancel = true;
            _btnCancel.Click += (_, _) => Close();
            buttons.Children.Add(_btnTest);
            buttons.Children.Add(_btnCancel);
            buttons.Children.Add(_btnSave);
            buttons.Children.Add(_btnSaveConnect);
            Grid.SetColumn(buttons, 1);
            barGrid.Children.Add(buttons);
            bar.Child = barGrid;

            _tabs = new TabControl();
            _tabs.SetResourceReference(FrameworkElement.StyleProperty, "TkToolTabs");
            _tabs.SetResourceReference(Control.BackgroundProperty, "Tk.Window");
            AutomationProperties.SetAutomationId(_tabs, "dbConnTabs");
            _tabs.Items.Add(new TabItem
            {
                Header = "连接信息",
                Style = (Style)FindResource("TkToolTabItemLeft"),
                Content = BuildInfoPage()
            });
            _sslTab = new TabItem
            {
                Header = "TLS/SSL",
                Style = (Style)FindResource("TkToolTabItemLeft"),
                Content = BuildSslPage()
            };
            _tabs.Items.Add(_sslTab);
            _tabs.Items.Add(new TabItem
            {
                Header = "高级",
                Style = (Style)FindResource("TkToolTabItemLeft"),
                Content = BuildAdvancedPage()
            });
            _tabs.SelectedIndex = 0;

            var root = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);
            root.Children.Add(_tabs);
            return root;
        }

        private UIElement BuildInfoPage()
        {
            var grid = NewFormGrid();
            int row = 0;

            // URL（可选）+ 解析
            var urlRow = new Grid();
            urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_url, 0);
            urlRow.Children.Add(_url);
            var btnParse = DialogUi.Btn("↔");
            btnParse.MinWidth = 40;
            btnParse.Height = ToolUi.RowH;
            btnParse.Margin = new Thickness(6, 0, 0, 0);
            btnParse.ToolTip = "解析连接 URL 并填充下面的字段";
            AutomationProperties.SetAutomationId(btnParse, "dbConnUrlParse");
            btnParse.Click += (_, _) => ParseUrl();
            Grid.SetColumn(btnParse, 1);
            urlRow.Children.Add(btnParse);
            AddFormRow(grid, ref row, "url", "URL（可选）", urlRow);

            AddFormRow(grid, ref row, "name", "名称", _name);

            AddFormRow(grid, ref row, "type", "类型", _typeCombo);

            AddFormRow(grid, ref row, "color", "颜色", BuildColorPicker());

            // 主机 + 端口
            var hostRow = new Grid();
            hostRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hostRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_host, 0);
            hostRow.Children.Add(_host);
            Grid.SetColumn(_port, 1);
            _port.Margin = new Thickness(6, 0, 0, 0);
            hostRow.Children.Add(_port);
            AddFormRow(grid, ref row, "host", "主机 / 端口", hostRow);

            AddFormRow(grid, ref row, "user", "用户名", _username);

            // 密码 + 显示开关
            var pwdRow = new Grid();
            pwdRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pwdRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_passwordBox, 0);
            pwdRow.Children.Add(_passwordBox);
            Grid.SetColumn(_passwordText, 0);
            _passwordText.Visibility = Visibility.Collapsed;
            pwdRow.Children.Add(_passwordText);
            Grid.SetColumn(_btnPasswordToggle, 1);
            pwdRow.Children.Add(_btnPasswordToggle);
            AddFormRow(grid, ref row, "password", "密码", pwdRow);

            // 数据库 / 文件 / 命名空间 + 浏览按钮（SQLite）
            var dbRow = new Grid();
            dbRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dbRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_database, 0);
            dbRow.Children.Add(_database);
            Grid.SetColumn(_btnBrowseDb, 1);
            dbRow.Children.Add(_btnBrowseDb);
            AddFormRow(grid, ref row, "database", "数据库", dbRow);

            var urlParamsHost = new StackPanel { Orientation = Orientation.Vertical };
            urlParamsHost.Children.Add(_urlParameters);
            urlParamsHost.Children.Add(_urlParamsHint);
            AddFormRow(grid, ref row, "urlparams", "URL 参数", urlParamsHost);

            AddFormRow(grid, ref row, "dbinfo", "数据库信息", _lblDbInfo);

            var remarkHost = new Grid { Height = 64 };
            remarkHost.Children.Add(_remark);
            remarkHost.Children.Add(_remarkPlaceholder);
            AddFormRow(grid, ref row, "remark", "备注", remarkHost);

            return WrapPage(grid);
        }

        private UIElement BuildSslPage()
        {
            var grid = NewFormGrid();
            int row = 0;
            _ssl.HorizontalAlignment = HorizontalAlignment.Left;
            AddRow(grid, ref row, "SSL 模式", _ssl);
            var hint = MakeCaptionText("证书校验由驱动内置策略完成；选择 VerifyCA / VerifyFull 时需要服务端提供可校验的证书链。");
            Grid.SetRow(hint, row);
            Grid.SetColumn(hint, 1);
            grid.Children.Add(hint);
            return WrapPage(grid);
        }

        private UIElement BuildAdvancedPage()
        {
            var grid = NewFormGrid();
            int row = 0;
            _timeout.HorizontalAlignment = HorizontalAlignment.Left;
            AddRow(grid, ref row, "连接超时（秒）", _timeout);
            _chkReadOnly.HorizontalAlignment = HorizontalAlignment.Left;
            AddFormRow(grid, ref row, "readonly", "只读", _chkReadOnly);
            Grid.SetRow(_advancedHint, row);
            Grid.SetColumn(_advancedHint, 1);
            grid.Children.Add(_advancedHint);
            return WrapPage(grid);
        }

        private UIElement BuildPickerRoot()
        {
            var root = new DockPanel { LastChildFill = true };

            var bar = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 8, 16, 8)
            };
            bar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            bar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _lblSelectedType.Text = "已选择: MySQL";
            _lblSelectedType.VerticalAlignment = VerticalAlignment.Center;
            _lblSelectedType.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            _lblSelectedType.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblSelectedType.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            AutomationProperties.SetAutomationId(_lblSelectedType, "dbTypeSelected");
            Grid.SetColumn(_lblSelectedType, 0);
            barGrid.Children.Add(_lblSelectedType);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            var btnCancel = DialogUi.Btn("取消");
            btnCancel.MinWidth = 76;
            btnCancel.IsCancel = true;
            AutomationProperties.SetAutomationId(btnCancel, "dbTypeCancel");
            btnCancel.Click += (_, _) => Close();
            var btnNext = DialogUi.Btn("下一步 ›", primary: true);
            btnNext.MinWidth = 96;
            btnNext.Margin = new Thickness(8, 0, 0, 0);
            AutomationProperties.SetAutomationId(btnNext, "dbTypeNext");
            btnNext.Click += (_, _) => ConfirmPicker();
            buttons.Children.Add(btnCancel);
            buttons.Children.Add(btnNext);
            Grid.SetColumn(buttons, 1);
            barGrid.Children.Add(buttons);
            bar.Child = barGrid;
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);

            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(156) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // 左侧分类
            var left = new Border
            {
                BorderThickness = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(10, 12, 8, 12)
            };
            left.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            _categoryList = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Focusable = true
            };
            _categoryList.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            _categoryList.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            _categoryList.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            AutomationProperties.SetAutomationId(_categoryList, "dbTypeCategory");
            foreach (string category in Categories) _categoryList.Items.Add(category);
            _categoryList.SelectedIndex = 0;
            _categoryList.SelectionChanged += (_, _) => BuildCards();
            left.Child = _categoryList;
            Grid.SetColumn(left, 0);
            body.Children.Add(left);

            // 右侧：搜索 + 类型卡片
            var right = new DockPanel { LastChildFill = true };
            var top = new Grid { Margin = new Thickness(14, 12, 14, 4) };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _typeSearch = ToolUi.MakeField("搜索数据库类型", double.NaN, new Thickness(0));
            AutomationProperties.SetAutomationId(_typeSearch.Edit, "dbTypeSearch");
            _typeSearch.Edit.TextChanged += (_, _) => BuildCards();
            _typeSearch.Edit.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    ConfirmPicker();
                }
            };
            Grid.SetColumn(_typeSearch, 0);
            top.Children.Add(_typeSearch);
            var countHint = new TextBlock
            {
                Text = $"内置 {DbProviderCatalog.All.Count} 种数据库类型",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0)
            };
            countHint.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            countHint.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            countHint.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            Grid.SetColumn(countHint, 1);
            top.Children.Add(countHint);
            DockPanel.SetDock(top, Dock.Top);
            right.Children.Add(top);

            _cardsPanel = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 4, 6, 8) };
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _cardsPanel
            };
            scroll.SetResourceReference(Control.BackgroundProperty, "Tk.Window");
            right.Children.Add(scroll);
            Grid.SetColumn(right, 1);
            body.Children.Add(right);

            root.Children.Add(body);
            return root;
        }

        private static TextBlock MakeCaptionText(string text)
        {
            var tb = new TextBlock
            {
                Text = text,
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            return tb;
        }

        // ==================== 选择数据库类型 ====================

        private static IEnumerable<DbProviderDefinition> ProvidersForCategory(string category)
        {
            switch (category)
            {
                case "关系型数据库":
                    return new[]
                    {
                        DbProviderCatalog.MySql, DbProviderCatalog.PostgreSql, DbProviderCatalog.SqlServer
                    };
                case "嵌入式数据库":
                    return new[] { DbProviderCatalog.Sqlite };
                case "列族数据库":
                    return new[] { DbProviderCatalog.HBase };
                default:
                    return DbProviderCatalog.All;
            }
        }

        private static bool MatchesSearch(DbProviderDefinition provider, string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return true;
            string q = query.Trim();
            string[] names =
            {
                provider.ShortName, provider.DisplayName, provider.ProviderId,
                provider.Kind == DbProviderKind.MySql ? "mariadb" : "",
                provider.Kind == DbProviderKind.PostgreSql ? "pgsql postgres pg" : "",
                provider.Kind == DbProviderKind.SqlServer ? "mssql sqlserver" : "",
                provider.Kind == DbProviderKind.Sqlite ? "sqlite3" : "",
                provider.Kind == DbProviderKind.HBase ? "apachehbase" : ""
            };
            foreach (string name in names)
            {
                if (!string.IsNullOrEmpty(name) &&
                    name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private void BuildCards()
        {
            if (_cardsPanel == null) return;
            _cardsPanel.Children.Clear();
            string query = (_typeSearch.Edit.Text ?? "").Trim();
            IEnumerable<DbProviderDefinition> source;
            if (query.Length > 0)
            {
                source = DbProviderCatalog.All.Where(p => MatchesSearch(p, query));
            }
            else
            {
                string category = _categoryList.SelectedItem as string ?? "常用";
                source = ProvidersForCategory(category);
            }
            foreach (var provider in source)
                _cardsPanel.Children.Add(BuildProviderCard(provider));
            if (_cardsPanel.Children.Count == 0)
            {
                var none = new TextBlock
                {
                    Text = "没有匹配的数据库类型",
                    Margin = new Thickness(12, 16, 0, 0)
                };
                none.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                none.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                none.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
                _cardsPanel.Children.Add(none);
            }
        }

        private Border BuildProviderCard(DbProviderDefinition provider)
        {
            var badge = new Border
            {
                Width = 44,
                Height = 44,
                CornerRadius = new CornerRadius(10),
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = FreezeBrush(ProviderBadgeColors.TryGetValue(provider.Kind, out string? hex) ? hex : "#64748B"),
                Child = new TextBlock
                {
                    Text = ProviderBadgeText.TryGetValue(provider.Kind, out string? mark) ? mark : "DB",
                    Foreground = Brushes.White,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 16,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            var name = new TextBlock
            {
                Text = provider.ShortName,
                Margin = new Thickness(0, 8, 0, 0),
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            name.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            name.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            name.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(badge);
            stack.Children.Add(name);

            var card = new Border
            {
                Width = 128,
                Height = 112,
                Margin = new Thickness(7),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Focusable = true,
                Tag = provider,
                Child = stack
            };
            card.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            card.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            card.ToolTip = provider.DisplayName + "：" + provider.ConnectionHint;
            AutomationProperties.SetAutomationId(card, "dbTypeCard_" + provider.ProviderId);
            AutomationProperties.SetName(card, provider.ShortName);
            card.MouseLeftButtonDown += (_, e) =>
            {
                SelectCard(provider, rebuild: false);
                if (e.ClickCount >= 2)
                {
                    e.Handled = true;
                    ConfirmPicker();
                }
            };
            card.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    SelectCard(provider, rebuild: false);
                    ConfirmPicker();
                }
            };
            UpdateCardVisual(card, provider.Kind == _pickerSelection.Kind);
            return card;
        }

        private void SelectCard(DbProviderDefinition provider, bool rebuild)
        {
            _pickerSelection = provider;
            _lblSelectedType.Text = "已选择: " + provider.ShortName;
            if (rebuild) BuildCards();
            else
            {
                foreach (var child in _cardsPanel.Children.OfType<Border>())
                {
                    if (child.Tag is DbProviderDefinition p)
                        UpdateCardVisual(child, p.Kind == provider.Kind);
                }
            }
        }

        private static void UpdateCardVisual(Border card, bool selected)
        {
            if (selected)
            {
                card.BorderThickness = new Thickness(2);
                card.SetResourceReference(Border.BorderBrushProperty, "Tk.Accent");
            }
            else
            {
                card.BorderThickness = new Thickness(1);
                card.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            }
        }

        private void ConfirmPicker()
        {
            if (_detailsRoot == null) return;
            ApplyProvider(_pickerSelection, resetDefaults: true);
            Content = _detailsRoot;
            Width = 660;
            Height = 640;
            SetTestStatus("", false);
            _name.Edit.Focus();
        }

        // ==================== 按数据库类型切换字段 ====================

        private void ApplyProvider(DbProviderDefinition provider, bool resetDefaults)
        {
            _provider = provider;
            _suppressTypeChange = true;
            try
            {
                int typeIndex = DbProviderCatalog.All.ToList().FindIndex(p => p.Kind == provider.Kind);
                _typeCombo.SelectedIndex = typeIndex >= 0 ? typeIndex : 0;
            }
            finally
            {
                _suppressTypeChange = false;
            }

            _url.Placeholder = provider.UrlExample;
            _host.Placeholder = provider.Kind == DbProviderKind.HBase ? "127.0.0.1（REST 网关）" : "127.0.0.1";
            _database.Placeholder = provider.DatabasePlaceholder;
            _urlParameters.Placeholder = provider.UrlParametersPlaceholder;
            _urlParameters.ToolTip = provider.UrlParametersHint;

            if (_rows.TryGetValue("database", out var dbRow)) dbRow.Label.Text = provider.DatabaseLabel;
            if (_rows.TryGetValue("host", out var hostRow)) hostRow.Label.Text = "主机 / 端口";
            if (_rows.TryGetValue("url", out var urlRow)) urlRow.Visible = true;

            SetRowVisible("host", !provider.IsFileDatabase);
            SetRowVisible("user", provider.NeedsCredentials);
            SetRowVisible("password", provider.NeedsCredentials);
            SetRowVisible("urlparams", provider.Kind != DbProviderKind.HBase);
            SetRowVisible("readonly", provider.SupportsSql);
            _btnBrowseDb.Visibility = provider.Kind == DbProviderKind.Sqlite ? Visibility.Visible : Visibility.Collapsed;
            if (_chkReadOnly != null) _chkReadOnly.Content = provider.Kind == DbProviderKind.Sqlite
                ? "只读连接（以只读方式打开数据库文件）"
                : "只读连接（拦截所有写语句）";

            _sslTab.Visibility = provider.SupportsSsl ? Visibility.Visible : Visibility.Collapsed;
            if (!provider.SupportsSsl && _tabs.SelectedIndex == 1) _tabs.SelectedIndex = 0;

            _urlParamsHint.Text = provider.UrlParametersHint;
            if (provider.Kind == DbProviderKind.Sqlite)
                _advancedHint.Text = "会话固定使用：命令超时=不限制、连接池关闭；只读连接以只读模式打开数据库文件；超过 64KB 的 BLOB 在结果里显示为占位文本。";
            else if (provider.Kind == DbProviderKind.HBase)
                _advancedHint.Text = "HBase 通过 REST 网关访问，仅支持浏览命名空间 / 表 / 列族与分页扫描，不支持 SQL、事务与数据修改。";
            else
                _advancedHint.Text = "会话固定使用：命令超时=不限制、连接池关闭；超过 64KB 的 BLOB 在结果里显示为占位文本。";
            _lblDbInfo.Text = "当前配置：" + provider.DisplayName;

            if (resetDefaults)
            {
                _url.Edit.Text = "";
                _host.Edit.Text = provider.IsFileDatabase ? "" : "127.0.0.1";
                _port.Edit.Text = provider.DefaultPort > 0
                    ? provider.DefaultPort.ToString(CultureInfo.InvariantCulture)
                    : "";
                _username.Edit.Text = provider.DefaultUser;
                _database.Edit.Text = provider.DefaultDatabase;
                _passwordBox.Password = "";
                _passwordText.Text = "";
                _urlParameters.Edit.Text = "";
                // 超时输入框在「高级」页签，但默认值必须真正写进 Text，否则新连接保存时会被校验拦下。
                _timeout.Edit.Text = "15";
                int sslIndex = Array.FindIndex(SslValues,
                    v => string.Equals(v, provider.DefaultSslMode, StringComparison.OrdinalIgnoreCase));
                _ssl.SelectedIndex = sslIndex >= 0 ? sslIndex : 0;
            }
        }

        private void SetRowVisible(string key, bool visible)
        {
            if (!_rows.TryGetValue(key, out var row)) return;
            row.Visible = visible;
            var v = visible ? Visibility.Visible : Visibility.Collapsed;
            row.Label.Visibility = v;
            row.Content.Visibility = v;
        }

        private void LoadExisting(DbConnectionProfile existing)
        {
            _name.Edit.Text = existing.Name;
            _host.Edit.Text = existing.Host;
            _port.Edit.Text = existing.Port > 0 ? existing.Port.ToString(CultureInfo.InvariantCulture) : "";
            _username.Edit.Text = existing.Username;
            _database.Edit.Text = existing.Database;
            _urlParameters.Edit.Text = existing.UrlParameters;
            _remark.Text = existing.Remark;
            _timeout.Edit.Text = Math.Max(1, existing.ConnectTimeoutSeconds).ToString(CultureInfo.InvariantCulture);
            _chkReadOnly.IsChecked = existing.ReadOnly;
            string password = DbCredentialProtector.Unprotect(existing.PasswordCipher);
            _passwordBox.Password = password;
            _passwordText.Text = password;
            int sslIndex = Array.FindIndex(SslValues,
                v => string.Equals(v, existing.SslMode, StringComparison.OrdinalIgnoreCase));
            _ssl.SelectedIndex = sslIndex >= 0 ? sslIndex : 0;
            _color = existing.Color ?? "";
        }

        private void BrowseSqliteFile()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择 SQLite 数据库文件",
                Filter = "SQLite 数据库 (*.db;*.sqlite;*.sqlite3)|*.db;*.sqlite;*.sqlite3|所有文件 (*.*)|*.*",
                CheckFileExists = true
            };
            if (dlg.ShowDialog(this) == true)
            {
                _database.Edit.Text = dlg.FileName;
                _database.Edit.Focus();
            }
        }

        // ==================== 页面辅助 ====================

        private static Grid NewFormGrid()
        {
            var grid = new Grid { Margin = new Thickness(16, 12, 16, 12) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            return grid;
        }

        private static UIElement WrapPage(Grid grid)
        {
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = grid
            };
            scroll.SetResourceReference(Control.BackgroundProperty, "Tk.Window");
            return scroll;
        }

        private void AddFormRow(Grid grid, ref int row, string key, string label, UIElement content)
        {
            var tb = AddRowCore(grid, ref row, label, content);
            if (content is FrameworkElement fe)
                _rows[key] = new FormRow { Label = tb, Content = fe };
        }

        private static void AddRow(Grid grid, ref int row, string label, UIElement content)
            => AddRowCore(grid, ref row, label, content);

        private static TextBlock AddRowCore(Grid grid, ref int row, string label, UIElement content)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var tb = new TextBlock
            {
                Text = label,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 10)
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            Grid.SetRow(tb, row);
            Grid.SetColumn(tb, 0);
            grid.Children.Add(tb);
            if (content is FrameworkElement fe)
                fe.Margin = new Thickness(fe.Margin.Left, fe.Margin.Top, fe.Margin.Right,
                    Math.Max(fe.Margin.Bottom, 10));
            Grid.SetRow(content, row);
            Grid.SetColumn(content, 1);
            grid.Children.Add(content);
            row++;
            return tb;
        }

        private static TextBlock MakeInfoText(string text)
        {
            var tb = new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            return tb;
        }

        private PasswordBox MakePasswordBox()
        {
            var box = new PasswordBox
            {
                Height = ToolUi.RowH,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 6, 0)
            };
            box.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            box.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            box.SetResourceReference(Control.BorderBrushProperty, "Tk.Border");
            box.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            box.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            AutomationProperties.SetAutomationId(box, "dbConnPassword");
            return box;
        }

        private TextBox MakePasswordTextBox()
        {
            var box = new TextBox
            {
                Height = ToolUi.RowH,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 6, 0)
            };
            box.SetResourceReference(FrameworkElement.StyleProperty, "TkInput");
            box.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            box.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            box.SetResourceReference(Control.BorderBrushProperty, "Tk.Border");
            box.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            box.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            return box;
        }

        private void TogglePassword()
        {
            _showPassword = !_showPassword;
            if (_showPassword)
            {
                _passwordText.Text = _passwordBox.Password;
                _passwordBox.Visibility = Visibility.Collapsed;
                _passwordText.Visibility = Visibility.Visible;
                _btnPasswordToggle.Content = "隐藏";
                _passwordText.Focus();
            }
            else
            {
                _passwordBox.Password = _passwordText.Text;
                _passwordText.Visibility = Visibility.Collapsed;
                _passwordBox.Visibility = Visibility.Visible;
                _btnPasswordToggle.Content = "显示";
                _passwordBox.Focus();
            }
        }

        private string CurrentPassword() => _showPassword ? _passwordText.Text : _passwordBox.Password;

        private UIElement BuildColorPicker()
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (string hex in ColorValues)
            {
                var dot = new Ellipse { Width = 14, Height = 14, Fill = FreezeBrush(hex) };
                var ring = new Border
                {
                    Width = 22,
                    Height = 22,
                    CornerRadius = new CornerRadius(11),
                    BorderThickness = new Thickness(1),
                    Background = Brushes.Transparent,
                    Margin = new Thickness(0, 0, 6, 0),
                    Child = dot,
                    Cursor = Cursors.Hand,
                    Tag = hex
                };
                ring.MouseLeftButtonDown += (_, e) =>
                {
                    e.Handled = true;
                    SelectColor(hex);
                };
                AutomationProperties.SetAutomationId(ring, "dbConnColor_" + hex.TrimStart('#'));
                _colorRings.Add(ring);
                sp.Children.Add(ring);
            }
            var clear = DialogUi.Btn("默认");
            clear.MinWidth = 56;
            clear.Height = ToolUi.RowH;
            clear.Click += (_, _) => SelectColor("");
            sp.Children.Add(clear);
            return sp;
        }

        private void SelectColor(string hex)
        {
            _color = hex ?? "";
            foreach (var ring in _colorRings)
            {
                bool selected = string.Equals(ring.Tag as string, _color, StringComparison.OrdinalIgnoreCase);
                if (selected) ring.SetResourceReference(Border.BorderBrushProperty, "Tk.Text");
                else ring.BorderBrush = Brushes.Transparent;
            }
        }

        private static Brush FreezeBrush(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        // ==================== URL 解析 ====================

        private static string StripDriveSlash(string path)
        {
            if (path.Length >= 3 && path[0] == '/' && char.IsLetter(path[1]) && path[2] == ':')
                return path[1..];
            return path;
        }

        private void ParseUrl()
        {
            string raw = (_url.Edit.Text ?? "").Trim();
            if (raw.Length == 0)
            {
                SetTestStatus("请先粘贴连接 URL", true);
                return;
            }
            if (_provider.Kind == DbProviderKind.Sqlite && raw.IndexOf("://", StringComparison.Ordinal) < 0)
            {
                _database.Edit.Text = raw;
                SetTestStatus("已解析 SQLite 文件路径", false, success: true);
                return;
            }
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
            {
                SetTestStatus("URL 格式不正确，需形如 " + _provider.UrlExample, true);
                return;
            }
            string scheme = (uri.Scheme ?? "").ToLowerInvariant();
            bool schemeOk = _provider.Kind switch
            {
                DbProviderKind.MySql => scheme is "mysql" or "mariadb",
                DbProviderKind.Sqlite => scheme == "sqlite",
                DbProviderKind.PostgreSql => scheme is "postgresql" or "postgres" or "pgsql",
                DbProviderKind.SqlServer => scheme is "sqlserver" or "mssql",
                DbProviderKind.HBase => scheme == "hbase",
                _ => false
            };
            if (!schemeOk)
            {
                SetTestStatus("URL 需形如 " + _provider.UrlExample, true);
                return;
            }

            string database = Uri.UnescapeDataString(uri.AbsolutePath ?? "").Trim('/');
            if (_provider.Kind == DbProviderKind.Sqlite)
            {
                string path = Uri.UnescapeDataString(uri.AbsolutePath ?? "");
                path = StripDriveSlash(path);
                if (path.Length > 0) _database.Edit.Text = path;
                SetTestStatus("已解析 URL", false, success: true);
                return;
            }

            if (!string.IsNullOrEmpty(uri.Host)) _host.Edit.Text = uri.Host;
            if (_provider.Kind == DbProviderKind.HBase)
            {
                if (database.Length > 0) _database.Edit.Text = database;
                int hbasePort = uri.IsDefaultPort || uri.Port <= 0 ? _provider.DefaultPort : uri.Port;
                if (hbasePort > 0) _port.Edit.Text = hbasePort.ToString(CultureInfo.InvariantCulture);
                SetTestStatus("已解析 URL", false, success: true);
                return;
            }

            int port = uri.IsDefaultPort || uri.Port <= 0 ? _provider.DefaultPort : uri.Port;
            if (port > 0) _port.Edit.Text = port.ToString(CultureInfo.InvariantCulture);
            string userInfo = Uri.UnescapeDataString(uri.UserInfo ?? "");
            int colon = userInfo.IndexOf(':');
            if (colon >= 0)
            {
                _username.Edit.Text = userInfo[..colon];
                string password = userInfo[(colon + 1)..];
                _passwordBox.Password = password;
                _passwordText.Text = password;
            }
            else if (userInfo.Length > 0)
            {
                _username.Edit.Text = userInfo;
            }
            if (database.Length > 0) _database.Edit.Text = database;
            string query = uri.Query.TrimStart('?');
            if (query.Length > 0) _urlParameters.Edit.Text = query;
            SetTestStatus("已解析 URL", false, success: true);
        }

        // ==================== 保存 / 测试 ====================

        private bool TryBuildProfile(out DbConnectionProfile profile, out string password, out string error)
        {
            profile = new DbConnectionProfile
            {
                Id = _existing?.Id ?? Guid.NewGuid().ToString("N"),
                CreatedAt = _existing?.CreatedAt ?? DateTime.Now,
                UpdatedAt = DateTime.Now,
                ProviderId = _provider.ProviderId
            };
            password = CurrentPassword() ?? "";
            error = "";
            if (!int.TryParse((_timeout.Edit.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out int timeout) || timeout < 1 || timeout > 300)
            {
                error = "连接超时必须是 1～300 秒的整数";
                return false;
            }

            string host = (_host.Edit.Text ?? "").Trim();
            string portText = (_port.Edit.Text ?? "").Trim();
            int port = _provider.DefaultPort;

            if (_provider.Kind == DbProviderKind.Sqlite)
            {
                string file = (_database.Edit.Text ?? "").Trim();
                if (file.Length == 0)
                {
                    error = "请输入 SQLite 数据库文件路径（或 :memory:）";
                    return false;
                }
                host = "";
                port = 0;
            }
            else
            {
                if (host.Length == 0)
                {
                    error = "请输入主机地址";
                    return false;
                }
                if (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out port) ||
                    port < 1 || port > 65535)
                {
                    error = "端口必须是 1～65535 的整数";
                    return false;
                }
            }

            profile.Host = host;
            profile.Port = port;
            profile.Database = (_database.Edit.Text ?? "").Trim();
            profile.Username = _provider.NeedsCredentials ? (_username.Edit.Text ?? "").Trim() : "";
            profile.SslMode = _provider.SupportsSsl
                ? SslValues[Math.Clamp(_ssl.SelectedIndex, 0, SslValues.Length - 1)]
                : _provider.DefaultSslMode;
            profile.ConnectTimeoutSeconds = timeout;
            profile.Color = _color;
            profile.UrlParameters = _provider.Kind == DbProviderKind.HBase
                ? ""
                : (_urlParameters.Edit.Text ?? "").Trim();
            profile.Remark = (_remark.Text ?? "").Trim();
            profile.Pinned = _existing?.Pinned ?? false;
            profile.ReadOnly = _provider.SupportsSql && _chkReadOnly.IsChecked == true;
            profile.PasswordCipher = DbCredentialProtector.Protect(_provider.NeedsCredentials ? password : "");
            string name = (_name.Edit.Text ?? "").Trim();
            profile.Name = name.Length > 0 ? name : profile.DisplayEndpoint;
            return true;
        }

        private void Save(bool connect)
        {
            if (_testing) return;
            if (!TryBuildProfile(out var profile, out _, out string error))
            {
                SetTestStatus(error, true);
                return;
            }
            _resultProfile = profile;
            ConnectAfterSave = connect;
            DialogResult = true;
        }

        private void SetTestStatus(string text, bool error, bool success = false, string? full = null)
        {
            _lblTestStatus.Text = text;
            _lblTestStatus.ToolTip = full ?? text;
            _lblTestStatus.SetResourceReference(TextBlock.ForegroundProperty,
                error ? "Tk.DangerFg" : (success ? "Tk.SuccessFg" : "Tk.Muted"));
        }

        private static string FirstLine(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int idx = text.IndexOfAny(new[] { '\r', '\n' });
            return idx >= 0 ? text[..idx] : text;
        }

        private async void OnTestClick(object sender, RoutedEventArgs e)
        {
            if (_testing) return;
            if (!TryBuildProfile(out var profile, out var password, out string error))
            {
                SetTestStatus(error, true);
                return;
            }
            if (!DbDriverDialog.EnsureDriver(_provider, this))
            {
                SetTestStatus($"{_provider.ShortName} 驱动未安装", true);
                return;
            }
            _testing = true;
            _btnTest.IsEnabled = false;
            _btnSave.IsEnabled = false;
            _btnSaveConnect.IsEnabled = false;
            SetTestStatus("正在测试连接…", false);
            _testCts?.Dispose();
            _testCts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(8, profile.ConnectTimeoutSeconds + 5)));
            try
            {
                string version = await DbSession.TestConnectionAsync(profile, password, _testCts.Token);
                SetTestStatus($"连接成功：{_provider.ShortName} {version}", false, success: true);
                _lblDbInfo.Text = $"已测试 {_provider.ShortName} {version} · {profile.DisplayEndpoint}";
            }
            catch (OperationCanceledException)
            {
                SetTestStatus("连接超时或被取消", true);
            }
            catch (Exception ex)
            {
                SetTestStatus("连接失败：" + FirstLine(ex.Message), true, full: ex.Message);
            }
            finally
            {
                _testing = false;
                _btnTest.IsEnabled = true;
                _btnSave.IsEnabled = true;
                _btnSaveConnect.IsEnabled = true;
            }
        }
    }
}
