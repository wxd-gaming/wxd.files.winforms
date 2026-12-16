using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>MySQL 连接编辑/测试对话框：保存到 .wxd-work/db-connections.json，密码 DPAPI 加密。</summary>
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

        private readonly DbConnectionProfile? _existing;
        private readonly ToolField _name;
        private readonly ToolField _host;
        private readonly ToolField _port;
        private readonly ToolField _database;
        private readonly ToolField _username;
        private readonly PasswordBox _password;
        private readonly ComboBox _ssl;
        private readonly ToolField _timeout;
        private readonly TextBlock _lblTestStatus;
        private readonly Button _btnTest;
        private readonly Button _btnSave;
        private readonly Button _btnCancel;
        private CancellationTokenSource? _testCts;
        private bool _testing;
        private DbConnectionProfile? _resultProfile;

        public DbConnectionProfile? Profile => _resultProfile;

        public DbConnectionDialog(DbConnectionProfile? existing = null)
        {
            _existing = existing;
            Title = existing == null ? "新建 MySQL 连接" : "编辑 MySQL 连接";
            Width = 520;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(StyleProperty, "TkWindow");
            AppBackground.AttachWindow(this);

            var root = new DockPanel { LastChildFill = true };
            var form = new Grid { Margin = new Thickness(16, 14, 16, 12) };
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int row = 0;

            _name = AddTextField(form, ref row, "连接名称", "例如：本地 MySQL", existing?.Name ?? "本地 MySQL", "dbConnName");
            _host = AddTextField(form, ref row, "主机", "localhost", existing?.Host ?? "localhost", "dbConnHost");
            _port = AddTextField(form, ref row, "端口", "3306", (existing?.Port ?? 3306).ToString(CultureInfo.InvariantCulture), "dbConnPort");
            _database = AddTextField(form, ref row, "数据库（可选）", "留空则连接后选择", existing?.Database ?? "", "dbConnDatabase");
            _username = AddTextField(form, ref row, "用户名", "root", existing?.Username ?? "root", "dbConnUser");

            // 密码框
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddLabel(form, row, "密码");
            _password = new PasswordBox
            {
                Height = ToolUi.RowH,
                Margin = new Thickness(0, 0, 0, 8),
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 6, 0)
            };
            _password.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            _password.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            _password.SetResourceReference(Control.BorderBrushProperty, "Tk.Border");
            _password.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            _password.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            if (existing != null)
                _password.Password = DbCredentialProtector.Unprotect(existing.PasswordCipher);
            System.Windows.Automation.AutomationProperties.SetAutomationId(_password, "dbConnPassword");
            Grid.SetRow(_password, row);
            Grid.SetColumn(_password, 1);
            form.Children.Add(_password);
            row++;

            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddLabel(form, row, "SSL 模式");
            _ssl = ToolUi.MakeCombo(330, new Thickness(0, 0, 0, 8), SslLabels);
            _ssl.HorizontalAlignment = HorizontalAlignment.Left;
            _ssl.Width = 330;
            string existingSsl = existing?.SslMode ?? "Preferred";
            int sslIndex = Array.FindIndex(SslValues, v => string.Equals(v, existingSsl, StringComparison.OrdinalIgnoreCase));
            _ssl.SelectedIndex = sslIndex >= 0 ? sslIndex : 0;
            System.Windows.Automation.AutomationProperties.SetAutomationId(_ssl, "dbConnSsl");
            Grid.SetRow(_ssl, row);
            Grid.SetColumn(_ssl, 1);
            form.Children.Add(_ssl);
            row++;

            _timeout = AddTextField(form, ref row, "连接超时(秒)", "15",
                Math.Max(1, existing?.ConnectTimeoutSeconds ?? 15).ToString(CultureInfo.InvariantCulture), "dbConnTimeout");
            _timeout.Edit.Width = 100;
            _timeout.Width = 100;
            _timeout.HorizontalAlignment = HorizontalAlignment.Left;

            // 底部状态 + 按钮条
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
                Text = "驱动：MySQL（按需下载）",
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 12, 0)
            };
            _lblTestStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblTestStatus.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblTestStatus.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_lblTestStatus, "dbConnTestStatus");
            Grid.SetColumn(_lblTestStatus, 0);
            barGrid.Children.Add(_lblTestStatus);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            _btnTest = DialogUi.Btn("测试连接");
            _btnSave = DialogUi.Btn("保存", primary: true);
            _btnCancel = DialogUi.Btn("取消");
            _btnTest.MinWidth = 84;
            _btnSave.MinWidth = 76;
            _btnCancel.MinWidth = 76;
            _btnTest.Margin = new Thickness(0, 0, 8, 0);
            _btnSave.Margin = new Thickness(0, 0, 8, 0);
            System.Windows.Automation.AutomationProperties.SetAutomationId(_btnTest, "dbConnTest");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_btnSave, "dbConnSave");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_btnCancel, "dbConnCancel");
            _btnTest.Click += OnTestClick;
            _btnSave.Click += OnSaveClick;
            _btnCancel.IsCancel = true;
            _btnCancel.Click += (_, _) => Close();
            _btnSave.IsDefault = true;
            buttons.Children.Add(_btnTest);
            buttons.Children.Add(_btnSave);
            buttons.Children.Add(_btnCancel);
            Grid.SetColumn(buttons, 1);
            barGrid.Children.Add(buttons);
            bar.Child = barGrid;
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);
            root.Children.Add(form);

            Content = root;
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

        private static TextBlock AddLabel(Grid grid, int row, string text)
        {
            var tb = new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 8)
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            Grid.SetRow(tb, row);
            Grid.SetColumn(tb, 0);
            grid.Children.Add(tb);
            return tb;
        }

        private static ToolField AddTextField(Grid grid, ref int row, string label, string placeholder,
            string initial, string automationId)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddLabel(grid, row, label);
            var field = ToolUi.MakeField(placeholder, 330, new Thickness(0, 0, 0, 8));
            field.Width = 330;
            field.HorizontalAlignment = HorizontalAlignment.Left;
            field.Edit.Text = initial ?? "";
            System.Windows.Automation.AutomationProperties.SetAutomationId(field.Edit, automationId);
            Grid.SetRow(field, row);
            Grid.SetColumn(field, 1);
            grid.Children.Add(field);
            row++;
            return field;
        }

        private bool TryBuildProfile(out DbConnectionProfile profile, out string password, out string error)
        {
            profile = new DbConnectionProfile
            {
                Id = _existing?.Id ?? Guid.NewGuid().ToString("N"),
                CreatedAt = _existing?.CreatedAt ?? DateTime.Now,
                UpdatedAt = DateTime.Now,
                ProviderId = "mysql"
            };
            password = _password.Password ?? "";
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
            string name = (_name.Edit.Text ?? "").Trim();
            if (name.Length == 0) name = host + ":" + port;
            string db = (_database.Edit.Text ?? "").Trim();
            profile.Name = name;
            profile.Host = host;
            profile.Port = port;
            profile.Database = db;
            profile.Username = (_username.Edit.Text ?? "").Trim();
            profile.SslMode = SslValues[Math.Clamp(_ssl.SelectedIndex, 0, SslValues.Length - 1)];
            profile.ConnectTimeoutSeconds = timeout;
            profile.PasswordCipher = DbCredentialProtector.Protect(password);
            return true;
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
            SetTestStatus("正在测试连接…", false);
            _testCts?.Dispose();
            _testCts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(8, profile.ConnectTimeoutSeconds + 5)));
            try
            {
                string version = await DbMysqlSession.TestConnectionAsync(profile, password, _testCts.Token);
                SetTestStatus($"连接成功：MySQL {version}", false, success: true);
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
            }
        }

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            if (!TryBuildProfile(out var profile, out _, out string error))
            {
                SetTestStatus(error, true);
                return;
            }
            _resultProfile = profile;
            DialogResult = true;
        }
    }
}
