using System;
using System.Collections.Generic;
using System.Globalization;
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
    /// MySQL 连接对话框（对齐 DBX「新建/编辑连接」）：连接信息 / TLS·SSL / 高级 三页签，
    /// 字段顺序为 URL（可选）+解析、名称、类型、颜色、主机+端口、用户名、密码、数据库、
    /// URL 参数、数据库信息、备注；底部 测试 / 保存 / 保存并连接。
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

        private readonly DbConnectionProfile? _existing;
        private readonly ToolField _url;
        private readonly ToolField _name;
        private readonly ToolField _host;
        private readonly ToolField _port;
        private readonly ToolField _username;
        private readonly PasswordBox _passwordBox;
        private readonly TextBox _passwordText;
        private readonly Button _btnPasswordToggle;
        private readonly ToolField _database;
        private readonly ToolField _urlParameters;
        private readonly TextBox _remark;
        private readonly TextBlock _remarkPlaceholder;
        private readonly ComboBox _ssl;
        private readonly ToolField _timeout;
        private readonly CheckBox _chkReadOnly;
        private readonly TextBlock _lblDbInfo;
        private readonly TextBlock _lblTestStatus;
        private readonly Button _btnTest;
        private readonly Button _btnSave;
        private readonly Button _btnSaveConnect;
        private readonly Button _btnCancel;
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
            Width = 660;
            Height = 640;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(StyleProperty, "TkWindow");
            AppBackground.AttachWindow(this);

            _url = ToolUi.MakeField("mysql://user:password@host:port/database", double.NaN, new Thickness(0));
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
            _timeout = ToolUi.MakeField("15", 120, new Thickness(0));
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
            AutomationProperties.SetAutomationId(_lblDbInfo, "dbConnDbInfo");

            // 底部按钮条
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

            var tabs = new TabControl();
            tabs.SetResourceReference(FrameworkElement.StyleProperty, "TkToolTabs");
            tabs.SetResourceReference(Control.BackgroundProperty, "Tk.Window");
            AutomationProperties.SetAutomationId(tabs, "dbConnTabs");
            tabs.Items.Add(new TabItem
            {
                Header = "连接信息",
                Style = (Style)FindResource("TkToolTabItemLeft"),
                Content = BuildInfoPage()
            });
            tabs.Items.Add(new TabItem
            {
                Header = "TLS/SSL",
                Style = (Style)FindResource("TkToolTabItemLeft"),
                Content = BuildSslPage()
            });
            tabs.Items.Add(new TabItem
            {
                Header = "高级",
                Style = (Style)FindResource("TkToolTabItemLeft"),
                Content = BuildAdvancedPage()
            });
            tabs.SelectedIndex = 0;

            var root = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);
            root.Children.Add(tabs);
            Content = root;

            if (existing != null)
            {
                _name.Edit.Text = existing.Name;
                _host.Edit.Text = existing.Host;
                _port.Edit.Text = existing.Port.ToString(CultureInfo.InvariantCulture);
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
            else
            {
                _host.Edit.Text = "127.0.0.1";
                _port.Edit.Text = "3306";
                _username.Edit.Text = "root";
                _timeout.Edit.Text = "15";
                _ssl.SelectedIndex = 0;
            }
            SelectColor(_color);

            Loaded += (_, _) =>
            {
                _name.Edit.Focus();
                _name.Edit.SelectAll();
            };
            Closed += (_, _) =>
            {
                try { _testCts?.Cancel(); _testCts?.Dispose(); } catch { }
            };
        }

        // ==================== 页面 ====================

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
            AddRow(grid, ref row, "URL（可选）", urlRow);

            AddRow(grid, ref row, "名称", _name);

            var typeCombo = ToolUi.MakeCombo(300, new Thickness(0), new object[] { "MySQL" });
            typeCombo.SelectedIndex = 0;
            typeCombo.IsEnabled = false;
            typeCombo.HorizontalAlignment = HorizontalAlignment.Left;
            AutomationProperties.SetAutomationId(typeCombo, "dbConnType");
            AddRow(grid, ref row, "类型", typeCombo);

            AddRow(grid, ref row, "颜色", BuildColorPicker());

            // 主机 + 端口
            var hostRow = new Grid();
            hostRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hostRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_host, 0);
            hostRow.Children.Add(_host);
            Grid.SetColumn(_port, 1);
            _port.Margin = new Thickness(6, 0, 0, 0);
            hostRow.Children.Add(_port);
            AddRow(grid, ref row, "主机 / 端口", hostRow);

            AddRow(grid, ref row, "用户名", _username);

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
            AddRow(grid, ref row, "密码", pwdRow);

            AddRow(grid, ref row, "数据库", _database);

            var urlParamsHost = new StackPanel { Orientation = Orientation.Vertical };
            urlParamsHost.Children.Add(_urlParameters);
            var urlParamsHint = new TextBlock
            {
                Text = "多个参数用 & 连接，例如 charset=utf8mb4&connect_timeout=10；" +
                       "Allow Load Local Infile、Default Command Timeout、Pooling 不允许被覆盖。",
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            urlParamsHint.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            urlParamsHint.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            urlParamsHint.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            urlParamsHost.Children.Add(urlParamsHint);
            AddRow(grid, ref row, "URL 参数", urlParamsHost);

            AddRow(grid, ref row, "数据库信息", _lblDbInfo);

            var remarkHost = new Grid { Height = 64 };
            remarkHost.Children.Add(_remark);
            remarkHost.Children.Add(_remarkPlaceholder);
            AddRow(grid, ref row, "备注", remarkHost);

            return WrapPage(grid);
        }

        private UIElement BuildSslPage()
        {
            var grid = NewFormGrid();
            int row = 0;
            _ssl.HorizontalAlignment = HorizontalAlignment.Left;
            AddRow(grid, ref row, "SSL 模式", _ssl);
            var hint = new TextBlock
            {
                Text = "证书校验由驱动内置策略完成；选择 VerifyCA / VerifyFull 时需要服务端提供可校验的证书链。",
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            hint.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            hint.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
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
            AddRow(grid, ref row, "只读", _chkReadOnly);
            var hint = new TextBlock
            {
                Text = "会话固定使用：命令超时=不限制、连接池关闭、禁止 LOAD DATA LOCAL INFILE；" +
                       "超过 64KB 的 BLOB 在结果里显示为占位文本。",
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            hint.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            hint.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            Grid.SetRow(hint, row);
            Grid.SetColumn(hint, 1);
            grid.Children.Add(hint);
            return WrapPage(grid);
        }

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

        private static void AddRow(Grid grid, ref int row, string label, UIElement content)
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

        private void ParseUrl()
        {
            string raw = (_url.Edit.Text ?? "").Trim();
            if (raw.Length == 0)
            {
                SetTestStatus("请先粘贴连接 URL", true);
                return;
            }
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) ||
                (!string.Equals(uri.Scheme, "mysql", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(uri.Scheme, "mariadb", StringComparison.OrdinalIgnoreCase)))
            {
                SetTestStatus("URL 需形如 mysql://user:password@host:port/database", true);
                return;
            }
            if (!string.IsNullOrEmpty(uri.Host)) _host.Edit.Text = uri.Host;
            _port.Edit.Text = (uri.IsDefaultPort || uri.Port <= 0 ? 3306 : uri.Port)
                .ToString(CultureInfo.InvariantCulture);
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
            string database = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/'));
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
                ProviderId = "mysql"
            };
            password = CurrentPassword() ?? "";
            error = "";
            string host = (_host.Edit.Text ?? "").Trim();
            if (host.Length == 0)
            {
                error = "请输入主机地址";
                return false;
            }
            if (!int.TryParse((_port.Edit.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int port) ||
                port < 1 || port > 65535)
            {
                error = "端口必须是 1～65535 的整数";
                return false;
            }
            if (!int.TryParse((_timeout.Edit.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int timeout) ||
                timeout < 1 || timeout > 300)
            {
                error = "连接超时必须是 1～300 秒的整数";
                return false;
            }
            profile.Host = host;
            profile.Port = port;
            profile.Database = (_database.Edit.Text ?? "").Trim();
            profile.Username = (_username.Edit.Text ?? "").Trim();
            profile.SslMode = SslValues[Math.Clamp(_ssl.SelectedIndex, 0, SslValues.Length - 1)];
            profile.ConnectTimeoutSeconds = timeout;
            profile.Color = _color;
            profile.UrlParameters = (_urlParameters.Edit.Text ?? "").Trim();
            profile.Remark = (_remark.Text ?? "").Trim();
            profile.Pinned = _existing?.Pinned ?? false;
            profile.ReadOnly = _chkReadOnly.IsChecked == true;
            profile.PasswordCipher = DbCredentialProtector.Protect(password);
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
            if (!DbDriverDialog.EnsureMysqlDriver(this))
            {
                SetTestStatus("MySQL 驱动未安装", true);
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
                string version = await DbMysqlSession.TestConnectionAsync(profile, password, _testCts.Token);
                SetTestStatus($"连接成功：MySQL {version}", false, success: true);
                _lblDbInfo.Text = $"已测试 MySQL {version} · {profile.DisplayEndpoint}";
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
