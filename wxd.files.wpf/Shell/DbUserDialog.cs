using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 用户与权限管理：列出 mysql.user 账号，查看 SHOW GRANTS 授权文本；
    /// 支持新建用户、修改密码、授权 / 回收权限（按全局 / 库 / 表范围）与删除用户。
    /// 只读连接禁用全部写操作；错误保留服务端原文。
    /// </summary>
    internal sealed class DbUserDialog : Window
    {
        private readonly DbSession _session;
        private readonly DbSessionGate _gate;
        private readonly IReadOnlyList<string> _databases;
        private readonly ToolField _search;
        private readonly ListBox _list;
        private readonly TextBox _grants;
        private readonly TextBlock _lblStatus;
        private readonly Button _btnAdd;
        private readonly Button _btnPassword;
        private readonly Button _btnPrivileges;
        private readonly Button _btnDelete;
        private readonly Button _btnRefresh;
        private List<DbUserInfo> _users = new();
        private bool _loading;
        private bool _loadingGrants;
        private bool _grantsPending;

        private DbUserDialog(DbSession session, DbSessionGate gate, IReadOnlyList<string> databases)
        {
            _session = session;
            _gate = gate;
            _databases = databases ?? Array.Empty<string>();

            Title = "用户与权限";
            Width = 960;
            Height = 600;
            MinWidth = 640;
            MinHeight = 400;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            SetResourceReference(StyleProperty, "TkWindow");
            AppBackground.AttachWindow(this);

            var root = new DockPanel { LastChildFill = true };

            // 底部按钮条
            var bar = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(14, 8, 14, 8)
            };
            bar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            bar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _lblStatus = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 12, 0)
            };
            ApplyTextStyle(_lblStatus, "Tk.Muted", caption: false);
            Grid.SetColumn(_lblStatus, 0);
            barGrid.Children.Add(_lblStatus);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            _btnRefresh = DialogUi.Btn("刷新");
            _btnRefresh.MinWidth = 64;
            _btnRefresh.Margin = new Thickness(0, 0, 8, 0);
            _btnRefresh.Click += (_, _) => _ = LoadUsersAsync(null);
            buttons.Children.Add(_btnRefresh);

            _btnAdd = DialogUi.Btn("新建用户…");
            _btnAdd.MinWidth = 96;
            _btnAdd.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnAdd, "dbUserAdd");
            _btnAdd.Click += (_, _) => _ = AddUserAsync();
            buttons.Children.Add(_btnAdd);

            _btnPassword = DialogUi.Btn("修改密码…");
            _btnPassword.MinWidth = 96;
            _btnPassword.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnPassword, "dbUserPassword");
            _btnPassword.Click += (_, _) => _ = ChangePasswordAsync();
            buttons.Children.Add(_btnPassword);

            _btnPrivileges = DialogUi.Btn("权限设置…");
            _btnPrivileges.MinWidth = 96;
            _btnPrivileges.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnPrivileges, "dbUserPrivileges");
            _btnPrivileges.Click += (_, _) => ShowPrivileges();
            buttons.Children.Add(_btnPrivileges);

            _btnDelete = DialogUi.Btn("删除用户…");
            _btnDelete.MinWidth = 96;
            _btnDelete.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnDelete, "dbUserDelete");
            _btnDelete.Click += (_, _) => _ = DeleteUserAsync();
            buttons.Children.Add(_btnDelete);

            var btnClose = DialogUi.Btn("关闭");
            btnClose.MinWidth = 64;
            btnClose.IsCancel = true;
            btnClose.Click += (_, _) => Close();
            buttons.Children.Add(btnClose);

            Grid.SetColumn(buttons, 1);
            barGrid.Children.Add(buttons);
            bar.Child = barGrid;
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);

            // 顶部：搜索 + 只读提示
            var top = new Border { Padding = new Thickness(12, 10, 12, 6) };
            var topPanel = new StackPanel { Orientation = Orientation.Vertical };
            var filters = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _search = ToolUi.MakeField("搜索 用户名 / 主机…", 300, new Thickness(0, 0, 12, 0));
            AutomationProperties.SetAutomationId(_search.Edit, "dbUserSearch");
            _search.Edit.TextChanged += (_, _) => RebuildList();
            filters.Children.Add(_search);
            var hint = ToolUi.MakeHint(
                session.ReadOnly
                    ? "只读连接：可以查看，不能新建、改密、授权或删除用户。"
                    : "账号列表来自 mysql.user，需要 SELECT 权限；授权与回收会立即执行，请先核对下方 SQL 预览。",
                new Thickness(0));
            hint.TextTrimming = TextTrimming.None;
            filters.Children.Add(hint);
            topPanel.Children.Add(filters);
            top.Child = topPanel;
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            // 中部：用户列表 + 授权文本
            var center = new Grid { Margin = new Thickness(12, 0, 12, 12) };
            center.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220, GridUnitType.Pixel), MinWidth = 160 });
            center.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            center.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 260 });

            _list = new ListBox
            {
                BorderThickness = new Thickness(1),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetAutomationId(_list, "dbUserList");
            _list.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            _list.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            _list.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            _list.SetResourceReference(Control.BorderBrushProperty, "Tk.Border");
            _list.SelectionChanged += (_, _) => { UpdateButtons(); _ = LoadGrantsAsync(); };
            Grid.SetColumn(_list, 0);
            center.Children.Add(_list);

            var splitter = new GridSplitter
            {
                Width = 8,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Background = Brushes.Transparent
            };
            Grid.SetColumn(splitter, 1);
            center.Children.Add(splitter);

            _grants = ToolUi.MakeEditor(readOnly: true);
            _grants.TextWrapping = TextWrapping.Wrap;
            _grants.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _grants.IsReadOnly = true;
            AutomationProperties.SetAutomationId(_grants, "dbUserGrants");
            _grants.SetResourceReference(Control.FontFamilyProperty, "Tk.FontMono");
            _grants.SetResourceReference(Control.FontSizeProperty, "Tk.FontSizeMono");
            var grantsHost = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Child = _grants
            };
            grantsHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            grantsHost.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            Grid.SetColumn(grantsHost, 2);
            center.Children.Add(grantsHost);

            root.Children.Add(center);
            Content = root;

            UpdateButtons();
            Loaded += (_, _) =>
            {
                try { _search.Edit.Focus(); } catch { }
                _ = LoadUsersAsync(null);
            };
        }

        private static void ApplyTextStyle(TextBlock block, string brushKey, bool caption)
        {
            block.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            block.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            block.SetResourceReference(TextBlock.FontSizeProperty, caption ? "Tk.FontSizeCaption" : "Tk.FontSize");
        }

        private async Task LoadUsersAsync(string? selectAccount)
        {
            if (_loading) return;
            string? keep = selectAccount ?? Selected()?.Account;
            _loading = true;
            _lblStatus.Text = "正在读取用户列表…";
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            UpdateButtons();
            try
            {
                var execution = await _gate.RunAsync(
                    c => _session.ExecuteSqlAsync(DbUserCatalog.ListUsersSql, 2000, c), CancellationToken.None);
                var statement = execution.Statements.Count > 0 ? execution.Statements[0] : null;
                if (statement == null)
                {
                    SetDangerStatus("没有返回结果");
                }
                else if (statement.Error.Length > 0)
                {
                    SetDangerStatus("读取用户列表失败：" + FirstLine(statement.Error));
                    _lblStatus.ToolTip = statement.Error;
                }
                else
                {
                    _users = DbUserCatalog.ParseUsers(statement.Result);
                }
            }
            catch (Exception ex)
            {
                SetDangerStatus("读取用户列表失败：" + FirstLine(ex.Message));
                _lblStatus.ToolTip = ex.Message;
            }
            finally
            {
                _loading = false;
            }
            RebuildList(keep);
        }

        private void RebuildList(string? selectAccount = null)
        {
            if (selectAccount == null) selectAccount = Selected()?.Account;
            string keyword = (_search.Edit.Text ?? "").Trim();
            List<DbUserInfo> shown = DbUserCatalog.Filter(_users, keyword);
            _list.Items.Clear();
            ListBoxItem? pick = null;
            foreach (DbUserInfo user in shown)
            {
                var title = new TextBlock
                {
                    Text = user.Account,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                title.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
                title.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                title.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
                var item = new ListBoxItem
                {
                    Content = title,
                    Tag = user,
                    Padding = new Thickness(6, 4, 6, 4)
                };
                _list.Items.Add(item);
                if (selectAccount != null &&
                    string.Equals(user.Account, selectAccount, StringComparison.OrdinalIgnoreCase))
                    pick = item;
            }
            if (pick != null)
            {
                _list.SelectedItem = pick;
                pick.BringIntoView();
            }
            else if (_list.Items.Count > 0 && _list.SelectedItem == null)
            {
                _list.SelectedIndex = 0;
            }

            if (!_loading)
            {
                if (_users.Count == 0)
                {
                    if (!_lblStatus.Text.StartsWith("读取用户列表失败", StringComparison.Ordinal))
                        _lblStatus.Text = "没有读取到用户（可能权限不足或尚未连接）";
                }
                else if (shown.Count != _users.Count && keyword.Length > 0)
                {
                    _lblStatus.Text = $"筛选出 {shown.Count} / {_users.Count} 个用户";
                    _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                }
                else
                {
                    _lblStatus.Text = $"共 {_users.Count} 个用户";
                    _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                }
            }
            UpdateButtons();
            _ = LoadGrantsAsync();
        }

        private DbUserInfo? Selected()
            => _list.SelectedItem is ListBoxItem { Tag: DbUserInfo user } ? user : null;

        private async Task LoadGrantsAsync()
        {
            if (_loadingGrants)
            {
                // 正在读取时又触发了刷新（如授权/回收完成）：记下待刷新标记，读完后自动补读一次，避免界面停留在旧授权
                _grantsPending = true;
                return;
            }
            DbUserInfo? user = Selected();
            if (user == null)
            {
                _grants.Text = "请选择一个用户查看授权";
                return;
            }
            _loadingGrants = true;
            _grants.Text = "正在读取 " + user.Account + " 的授权…";
            try
            {
                string sql = DbUserCatalog.ShowGrantsSql(user.User, user.Host);
                var execution = await _gate.RunAsync(c => _session.ExecuteSqlAsync(sql, 500, c), CancellationToken.None);
                if (!ReferenceEquals(Selected(), user)) return;
                var statement = execution.Statements.Count > 0 ? execution.Statements[0] : null;
                if (statement == null) _grants.Text = "没有返回结果";
                else if (statement.Error.Length > 0) _grants.Text = "读取授权失败：\r\n" + statement.Error;
                else
                {
                    string text = DbUserCatalog.GrantsText(statement.Result);
                    _grants.Text = text.Length == 0 ? "（没有授权记录）" : text;
                }
            }
            catch (Exception ex)
            {
                if (ReferenceEquals(Selected(), user))
                    _grants.Text = "读取授权失败：\r\n" + ex.Message;
            }
            finally
            {
                _loadingGrants = false;
                if (_grantsPending)
                {
                    _grantsPending = false;
                    _ = LoadGrantsAsync();
                }
            }
        }

        private void UpdateButtons()
        {
            DbUserInfo? user = Selected();
            bool canWrite = !_session.ReadOnly && !_loading;
            _btnAdd.IsEnabled = canWrite;
            _btnRefresh.IsEnabled = !_loading;
            _btnPassword.IsEnabled = canWrite && user != null;
            _btnPrivileges.IsEnabled = canWrite && user != null;
            _btnDelete.IsEnabled = canWrite && user != null;
            string tip = _session.ReadOnly ? "只读连接不允许修改用户与权限" : (user == null ? "请先选中一个用户" : "");
            foreach (Button button in new[] { _btnAdd, _btnPassword, _btnPrivileges, _btnDelete })
            {
                if (tip.Length > 0) button.ToolTip = tip;
                else button.ClearValue(ToolTipProperty);
            }
        }

        private bool EnsureWritable()
        {
            if (_session.ReadOnly)
            {
                SetDangerStatus("只读连接：用户与权限管理只允许查看");
                return false;
            }
            return true;
        }

        private async Task AddUserAsync()
        {
            if (!EnsureWritable() || _loading) return;
            var dlg = new DbAddUserDialog { Owner = this };
            if (dlg.ShowDialog() != true) return;
            string sql = DbUserCatalog.CreateUserSql(dlg.UserName, dlg.HostName, dlg.Password);
            try
            {
                await _gate.RunAsync(c => _session.ExecuteSqlAsync(sql, 10, c), CancellationToken.None);
                SetSuccessStatus("已创建用户 " + dlg.UserName + "@" + dlg.HostName);
                _users.Add(new DbUserInfo { User = dlg.UserName, Host = dlg.HostName });
                RebuildList(dlg.UserName + "@" + dlg.HostName);
            }
            catch (Exception ex)
            {
                SetDangerStatus("创建用户失败：" + FirstLine(ex.Message));
                Alert.ShowError(this, "创建用户失败：\n" + ex.Message, "创建用户失败", ex);
            }
        }

        private async Task ChangePasswordAsync()
        {
            if (!EnsureWritable() || _loading) return;
            DbUserInfo? user = Selected();
            if (user == null) return;
            var dlg = new DbChangePasswordDialog(user.Account) { Owner = this };
            if (dlg.ShowDialog() != true) return;
            string sql = DbUserCatalog.ChangePasswordSql(user.User, user.Host, dlg.NewPassword);
            try
            {
                await _gate.RunAsync(c => _session.ExecuteSqlAsync(sql, 10, c), CancellationToken.None);
                SetSuccessStatus("已修改 " + user.Account + " 的密码");
            }
            catch (Exception ex)
            {
                SetDangerStatus("修改密码失败：" + FirstLine(ex.Message));
                Alert.ShowError(this, "修改密码失败：\n" + ex.Message, "修改密码失败", ex);
            }
        }

        private void ShowPrivileges()
        {
            if (!EnsureWritable() || _loading) return;
            DbUserInfo? user = Selected();
            if (user == null) return;
            var dlg = new DbGrantDialog(_session, _gate, user, _databases) { Owner = this };
            dlg.ShowDialog();
            if (dlg.Executed)
            {
                SetSuccessStatus("已执行：" + dlg.LastSql);
                _ = LoadGrantsAsync();
            }
        }

        private async Task DeleteUserAsync()
        {
            if (!EnsureWritable() || _loading) return;
            DbUserInfo? user = Selected();
            if (user == null) return;
            string? input = InputDialog.Prompt(this, "删除用户",
                $"删除用户 {user.Account} 不可恢复。\n请输入 {user.Account} 确认：", "");
            if (input == null) return;
            if (!string.Equals(input.Trim(), user.Account, StringComparison.OrdinalIgnoreCase))
            {
                SetDangerStatus("输入账号不匹配，已取消删除");
                return;
            }
            string sql = DbUserCatalog.DropUserSql(user.User, user.Host);
            try
            {
                await _gate.RunAsync(c => _session.ExecuteSqlAsync(sql, 10, c), CancellationToken.None);
                _users.RemoveAll(u => string.Equals(u.Account, user.Account, StringComparison.OrdinalIgnoreCase));
                SetSuccessStatus("已删除用户 " + user.Account);
                RebuildList(null);
            }
            catch (Exception ex)
            {
                SetDangerStatus("删除用户失败：" + FirstLine(ex.Message));
                Alert.ShowError(this, "删除用户失败：\n" + ex.Message, "删除用户失败", ex);
            }
        }

        private void SetDangerStatus(string text)
        {
            _lblStatus.Text = text;
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
        }

        private void SetSuccessStatus(string text)
        {
            _lblStatus.Text = text;
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.SuccessFg");
        }

        private static string FirstLine(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int idx = text.IndexOfAny(new[] { '\r', '\n' });
            return idx >= 0 ? text[..idx] : text;
        }

        public static void Show(Window? owner, DbSession session, DbSessionGate gate,
            IReadOnlyList<string> databases)
        {
            var dlg = new DbUserDialog(session, gate, databases);
            if (owner != null)
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            dlg.ShowDialog();
        }
    }

    /// <summary>新建用户：用户名、主机（默认 % 任意主机）、密码与确认密码。</summary>
    internal sealed class DbAddUserDialog : Window
    {
        private readonly ToolField _user;
        private readonly ToolField _host;
        private readonly PasswordBox _password;
        private readonly PasswordBox _confirm;
        private readonly TextBlock _lblError = new();

        public string UserName { get; private set; } = "";
        public string HostName { get; private set; } = "";
        public string Password { get; private set; } = "";

        public DbAddUserDialog()
        {
            Title = "新建用户";
            Width = 430;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(StyleProperty, "TkWindow");
            AppBackground.AttachWindow(this);

            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _user = ToolUi.MakeField("例如 app_readonly", double.NaN, new Thickness(0));
            AutomationProperties.SetAutomationId(_user.Edit, "dbUserNewName");
            AddRow(grid, "用户名", _user);

            _host = ToolUi.MakeField("% 表示任意主机；localhost 仅本机", double.NaN, new Thickness(0));
            _host.Edit.Text = "%";
            AutomationProperties.SetAutomationId(_host.Edit, "dbUserNewHost");
            AddRow(grid, "主机", _host);

            _password = MakePasswordBox("dbUserNewPassword");
            AddRow(grid, "密码", _password);

            _confirm = MakePasswordBox("dbUserNewPasswordConfirm");
            AddRow(grid, "确认密码", _confirm);

            root.Children.Add(grid);
            var hint = ToolUi.MakeHint("密码只用于本次 CREATE USER，不会落盘；创建后可在「权限设置…」里授权。",
                new Thickness(0, 8, 0, 0));
            hint.TextWrapping = TextWrapping.Wrap;
            hint.TextTrimming = TextTrimming.None;
            root.Children.Add(hint);

            _lblError.Margin = new Thickness(0, 8, 0, 0);
            _lblError.TextWrapping = TextWrapping.Wrap;
            _lblError.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
            _lblError.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblError.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            root.Children.Add(_lblError);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var cancel = DialogUi.Btn("取消");
            cancel.MinWidth = 76;
            cancel.Margin = new Thickness(0, 0, 8, 0);
            cancel.IsCancel = true;
            cancel.Click += (_, _) => Close();
            buttons.Children.Add(cancel);
            var ok = DialogUi.Btn("创建", primary: true);
            ok.MinWidth = 88;
            ok.IsDefault = true;
            AutomationProperties.SetAutomationId(ok, "dbUserNewOk");
            ok.Click += (_, _) => Submit();
            buttons.Children.Add(ok);
            root.Children.Add(buttons);

            Content = root;
            Loaded += (_, _) => { try { _user.Edit.Focus(); _user.Edit.SelectAll(); } catch { } };
        }

        private static PasswordBox MakePasswordBox(string automationId)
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
            AutomationProperties.SetAutomationId(box, automationId);
            return box;
        }

        private static void AddRow(Grid grid, string label, FrameworkElement control)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var text = ToolUi.MakeLabel(label, muted: true, margin: new Thickness(0, 0, 8, 0));
            text.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 0);
            grid.Children.Add(text);
            control.Margin = new Thickness(0, 3, 0, 3);
            Grid.SetRow(control, row);
            Grid.SetColumn(control, 1);
            grid.Children.Add(control);
        }

        private void Submit()
        {
            string user = (_user.Edit.Text ?? "").Trim();
            string host = (_host.Edit.Text ?? "").Trim();
            string password = _password.Password ?? "";
            if (!DbUserCatalog.ValidateAccount(user, host, out string error) ||
                !DbUserCatalog.ValidatePassword(password, out error))
            {
                _lblError.Text = error;
                return;
            }
            if (!string.Equals(password, _confirm.Password ?? "", StringComparison.Ordinal))
            {
                _lblError.Text = "两次输入的密码不一致";
                _confirm.Focus();
                return;
            }
            UserName = user;
            HostName = host;
            Password = password;
            DialogResult = true;
        }
    }

    /// <summary>修改密码：新密码 + 确认密码。</summary>
    internal sealed class DbChangePasswordDialog : Window
    {
        private readonly PasswordBox _password;
        private readonly PasswordBox _confirm;
        private readonly TextBlock _lblError = new();

        public string NewPassword { get; private set; } = "";

        public DbChangePasswordDialog(string account)
        {
            Title = "修改密码 - " + account;
            Width = 400;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(StyleProperty, "TkWindow");
            AppBackground.AttachWindow(this);

            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _password = MakePasswordBox("dbUserPwdNew");
            AddRow(grid, "新密码", _password);
            _confirm = MakePasswordBox("dbUserPwdConfirm");
            AddRow(grid, "确认密码", _confirm);
            root.Children.Add(grid);

            var hint = ToolUi.MakeHint("执行 ALTER USER … IDENTIFIED BY，密码不会落盘。", new Thickness(0, 8, 0, 0));
            hint.TextWrapping = TextWrapping.Wrap;
            hint.TextTrimming = TextTrimming.None;
            root.Children.Add(hint);

            _lblError.Margin = new Thickness(0, 8, 0, 0);
            _lblError.TextWrapping = TextWrapping.Wrap;
            _lblError.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
            _lblError.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblError.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            root.Children.Add(_lblError);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var cancel = DialogUi.Btn("取消");
            cancel.MinWidth = 76;
            cancel.Margin = new Thickness(0, 0, 8, 0);
            cancel.IsCancel = true;
            cancel.Click += (_, _) => Close();
            buttons.Children.Add(cancel);
            var ok = DialogUi.Btn("保存", primary: true);
            ok.MinWidth = 88;
            ok.IsDefault = true;
            AutomationProperties.SetAutomationId(ok, "dbUserPwdOk");
            ok.Click += (_, _) => Submit();
            buttons.Children.Add(ok);
            root.Children.Add(buttons);

            Content = root;
            Loaded += (_, _) => { try { _password.Focus(); } catch { } };
        }

        private static PasswordBox MakePasswordBox(string automationId)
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
            AutomationProperties.SetAutomationId(box, automationId);
            return box;
        }

        private static void AddRow(Grid grid, string label, FrameworkElement control)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var text = ToolUi.MakeLabel(label, muted: true, margin: new Thickness(0, 0, 8, 0));
            text.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 0);
            grid.Children.Add(text);
            control.Margin = new Thickness(0, 3, 0, 3);
            Grid.SetRow(control, row);
            Grid.SetColumn(control, 1);
            grid.Children.Add(control);
        }

        private void Submit()
        {
            string password = _password.Password ?? "";
            if (!DbUserCatalog.ValidatePassword(password, out string error))
            {
                _lblError.Text = error;
                _password.Focus();
                return;
            }
            if (!string.Equals(password, _confirm.Password ?? "", StringComparison.Ordinal))
            {
                _lblError.Text = "两次输入的密码不一致";
                _confirm.Focus();
                return;
            }
            NewPassword = password;
            DialogResult = true;
        }
    }

    /// <summary>
    /// 权限设置：选择范围（全局 / 库 / 库表）与权限组合，实时预览 GRANT 与 REVOKE，
    /// 确认后立即执行；失败保留服务端原文并留在窗口里。
    /// </summary>
    internal sealed class DbGrantDialog : Window
    {
        private readonly DbSession _session;
        private readonly DbSessionGate _gate;
        private readonly DbUserInfo _user;
        private readonly ComboBox _scope;
        private readonly ComboBox _db;
        private readonly ToolField _table;
        private readonly CheckBox _chkAll;
        private readonly CheckBox _chkGrantOption;
        private readonly TextBox _preview;
        private readonly TextBlock _lblStatus;
        private readonly Button _btnGrant;
        private readonly Button _btnRevoke;
        private readonly List<CheckBox> _privilegeChecks = new();
        private bool _ready;
        private bool _running;

        public bool Executed { get; private set; }
        public string LastSql { get; private set; } = "";

        public DbGrantDialog(DbSession session, DbSessionGate gate, DbUserInfo user,
            IReadOnlyList<string> databases)
        {
            _session = session;
            _gate = gate;
            _user = user;

            Title = "权限设置 - " + user.Account;
            Width = 640;
            Height = 640;
            MinWidth = 520;
            MinHeight = 480;
            ResizeMode = ResizeMode.CanResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(StyleProperty, "TkWindow");
            AppBackground.AttachWindow(this);

            var root = new DockPanel { LastChildFill = true };

            var bar = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(14, 8, 14, 8)
            };
            bar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            bar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _lblStatus = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 12, 0)
            };
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblStatus.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblStatus.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            _lblStatus.Text = "账号 " + user.Account;
            Grid.SetColumn(_lblStatus, 0);
            barGrid.Children.Add(_lblStatus);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            var cancel = DialogUi.Btn("关闭");
            cancel.MinWidth = 68;
            cancel.Margin = new Thickness(0, 0, 8, 0);
            cancel.IsCancel = true;
            cancel.Click += (_, _) => Close();
            buttons.Children.Add(cancel);

            _btnRevoke = DialogUi.Btn("回收权限");
            _btnRevoke.MinWidth = 88;
            _btnRevoke.Margin = new Thickness(0, 0, 8, 0);
            _btnRevoke.ToolTip = "执行 REVOKE：从该账号收回所选权限";
            AutomationProperties.SetAutomationId(_btnRevoke, "dbGrantRevoke");
            _btnRevoke.Click += (_, _) => _ = RunAsync(isGrant: false);
            buttons.Children.Add(_btnRevoke);

            _btnGrant = DialogUi.Btn("授权", primary: true);
            _btnGrant.MinWidth = 88;
            _btnGrant.ToolTip = "执行 GRANT：把所选权限授予该账号";
            AutomationProperties.SetAutomationId(_btnGrant, "dbGrantOk");
            _btnGrant.Click += (_, _) => _ = RunAsync(isGrant: true);
            buttons.Children.Add(_btnGrant);
            Grid.SetColumn(buttons, 1);
            barGrid.Children.Add(buttons);
            bar.Child = barGrid;
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);

            // 上部：范围与选项
            var top = new Border { Padding = new Thickness(14, 12, 14, 8) };
            var topPanel = new StackPanel { Orientation = Orientation.Vertical };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _scope = ToolUi.MakeCombo(double.NaN, new Thickness(0), new object[]
            {
                "全局（*.*）", "指定库（db.*）", "指定库表（db.table）"
            });
            _scope.SelectedIndex = 0;
            AutomationProperties.SetAutomationId(_scope, "dbGrantScope");
            var scopeLabel = ToolUi.MakeLabel("范围", muted: true, margin: new Thickness(0, 0, 8, 0));
            scopeLabel.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(scopeLabel, 0);
            grid.Children.Add(scopeLabel);
            Grid.SetColumn(_scope, 1);
            grid.Children.Add(_scope);

            _db = ToolUi.MakeCombo(double.NaN, new Thickness(0), databases);
            _db.IsEditable = true;
            _db.IsEnabled = false;
            AutomationProperties.SetAutomationId(_db, "dbGrantDatabase");
            var dbLabel = ToolUi.MakeLabel("库", muted: true, margin: new Thickness(0, 0, 8, 0));
            dbLabel.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(dbLabel, 3);
            grid.Children.Add(dbLabel);
            Grid.SetColumn(_db, 4);
            grid.Children.Add(_db);
            topPanel.Children.Add(grid);

            _table = ToolUi.MakeField("表名（指定库表范围时填写）", double.NaN, new Thickness(0, 6, 0, 0));
            _table.Edit.IsEnabled = false;
            AutomationProperties.SetAutomationId(_table.Edit, "dbGrantTable");
            topPanel.Children.Add(_table);

            _chkGrantOption = ToolUi.MakeCheckBox("允许转授权限（WITH GRANT OPTION）", 8);
            _chkGrantOption.IsEnabled = false;
            AutomationProperties.SetAutomationId(_chkGrantOption, "dbGrantWithGrantOption");
            topPanel.Children.Add(_chkGrantOption);

            var privHeader = ToolUi.MakeLabel("权限（勾选 ALL PRIVILEGES 时忽略其余项）",
                muted: true, margin: new Thickness(0, 10, 0, 4));
            topPanel.Children.Add(privHeader);

            var privWrap = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (string privilege in DbUserCatalog.Privileges)
            {
                var check = ToolUi.MakeCheckBox(privilege, 0);
                check.Margin = new Thickness(0, 0, 14, 6);
                privilegeChecksAdd(check);
                privWrap.Children.Add(check);
            }
            var allCheck = ToolUi.MakeCheckBox(DbUserCatalog.AllPrivileges, 0);
            allCheck.Margin = new Thickness(0, 0, 14, 6);
            _chkAll = allCheck;
            privWrap.Children.Add(_chkAll);

            var privScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = 190,
                Content = privWrap
            };
            topPanel.Children.Add(privScroll);

            top.Child = topPanel;
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            // 下部：SQL 预览
            var previewHost = new Border
            {
                Margin = new Thickness(14, 0, 14, 12),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius)
            };
            previewHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            previewHost.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            var previewDock = new DockPanel();
            var previewTitle = ToolUi.MakeLabel("SQL 预览", muted: true, margin: new Thickness(10, 6, 0, 4));
            DockPanel.SetDock(previewTitle, Dock.Top);
            previewDock.Children.Add(previewTitle);
            _preview = ToolUi.MakeEditor(readOnly: true);
            _preview.TextWrapping = TextWrapping.Wrap;
            _preview.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _preview.BorderThickness = new Thickness(0);
            AutomationProperties.SetAutomationId(_preview, "dbGrantPreview");
            _preview.SetResourceReference(Control.FontFamilyProperty, "Tk.FontMono");
            _preview.SetResourceReference(Control.FontSizeProperty, "Tk.FontSizeMono");
            previewDock.Children.Add(_preview);
            previewHost.Child = previewDock;
            root.Children.Add(previewHost);

            Content = root;

            _scope.SelectionChanged += (_, _) => OnScopeChanged();
            _db.SelectionChanged += (_, _) => UpdatePreview();
            _db.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => UpdatePreview()));
            _table.Edit.TextChanged += (_, _) => UpdatePreview();
            _chkAll.Checked += (_, _) => { SyncPrivilegeChecks(); UpdatePreview(); };
            _chkAll.Unchecked += (_, _) => { SyncPrivilegeChecks(); UpdatePreview(); };
            _chkGrantOption.Checked += (_, _) => UpdatePreview();
            _chkGrantOption.Unchecked += (_, _) => UpdatePreview();
            _ready = true;
            OnScopeChanged();
        }

        private void privilegeChecksAdd(CheckBox check)
        {
            _privilegeChecks.Add(check);
            check.Checked += (_, _) => UpdatePreview();
            check.Unchecked += (_, _) => UpdatePreview();
        }

        private void OnScopeChanged()
        {
            int index = Math.Clamp(_scope.SelectedIndex, 0, 2);
            _db.IsEnabled = index >= 1;
            _table.Edit.IsEnabled = index == 2;
            _chkGrantOption.IsEnabled = !_session.ReadOnly && !_running;
            _btnGrant.IsEnabled = !_session.ReadOnly && !_running;
            _btnRevoke.IsEnabled = !_session.ReadOnly && !_running;
            UpdatePreview();
        }

        private DbPrivilegeScope CurrentScope()
        {
            int index = Math.Clamp(_scope.SelectedIndex, 0, 2);
            return index == 0 ? DbPrivilegeScope.Global
                : index == 1 ? DbPrivilegeScope.Database
                : DbPrivilegeScope.Table;
        }

        private List<string> SelectedPrivileges()
        {
            var list = new List<string>();
            if (_chkAll.IsChecked == true)
            {
                list.Add(DbUserCatalog.AllPrivileges);
                return list;
            }
            foreach (CheckBox check in _privilegeChecks)
                if (check.IsChecked == true && check.Content is string text) list.Add(text);
            return list;
        }

        private void SyncPrivilegeChecks()
        {
            bool all = _chkAll.IsChecked == true;
            foreach (CheckBox check in _privilegeChecks)
            {
                check.IsEnabled = !all;
                if (all) check.IsChecked = false;
            }
        }

        private void UpdatePreview()
        {
            if (!_ready) return;
            DbPrivilegeScope scope = CurrentScope();
            string? db = _db.IsEnabled ? ToolUi.ComboText(_db) : "";
            string? table = _table.Edit.IsEnabled ? (_table.Edit.Text ?? "").Trim() : "";
            List<string> privileges = SelectedPrivileges();
            if (privileges.Count == 0)
            {
                _preview.Text = "请至少勾选一项权限";
                return;
            }
            try
            {
                string grant = DbUserCatalog.GrantSql(_user.User, _user.Host, privileges, scope, db, table,
                    _chkGrantOption.IsChecked == true && _chkGrantOption.IsEnabled);
                string revoke = DbUserCatalog.RevokeSql(_user.User, _user.Host, privileges, scope, db, table);
                _preview.Text = "-- 授权（GRANT）\n" + grant + ";\n\n-- 回收（REVOKE）\n" + revoke + ";";
            }
            catch (ArgumentException ex)
            {
                _preview.Text = "无法生成 SQL：" + ex.Message;
            }
        }

        private async Task RunAsync(bool isGrant)
        {
            if (_running) return;
            if (_session.ReadOnly)
            {
                SetStatus("只读连接不允许修改权限", true);
                return;
            }
            DbPrivilegeScope scope = CurrentScope();
            string? db = _db.IsEnabled ? ToolUi.ComboText(_db) : "";
            string? table = _table.Edit.IsEnabled ? (_table.Edit.Text ?? "").Trim() : "";
            List<string> privileges = SelectedPrivileges();
            string sql;
            try
            {
                sql = isGrant
                    ? DbUserCatalog.GrantSql(_user.User, _user.Host, privileges, scope, db, table,
                        _chkGrantOption.IsChecked == true)
                    : DbUserCatalog.RevokeSql(_user.User, _user.Host, privileges, scope, db, table);
            }
            catch (ArgumentException ex)
            {
                SetStatus(ex.Message, true);
                return;
            }

            string action = isGrant ? "授权" : "回收权限";
            if (Alert.ShowConfirm(this,
                    $"确定对 {_user.Account} 执行{action}？\n\n范围：{DbUserCatalog.ScopeLabel(scope, db, table)}\n\n{sql}",
                    action) != MessageBoxResult.Yes)
            {
                _lblStatus.Text = "已取消";
                _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                return;
            }

            _running = true;
            OnScopeChanged();
            _lblStatus.Text = "正在执行…";
            try
            {
                await _gate.RunAsync(c => _session.ExecuteSqlAsync(sql, 10, c), CancellationToken.None);
                Executed = true;
                LastSql = sql;
                _lblStatus.Text = "已执行：" + sql;
                _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.SuccessFg");
                _lblStatus.ToolTip = sql;
                DialogResult = true;
            }
            catch (Exception ex)
            {
                SetStatus("执行失败：" + FirstLine(ex.Message), true);
                _lblStatus.ToolTip = ex.Message;
                Alert.ShowError(this, action + "失败：\n" + ex.Message, action + "失败", ex);
            }
            finally
            {
                _running = false;
                OnScopeChanged();
            }
        }

        private void SetStatus(string text, bool error)
        {
            _lblStatus.Text = text;
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, error ? "Tk.DangerFg" : "Tk.Muted");
        }

        private static string FirstLine(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int idx = text.IndexOfAny(new[] { '\r', '\n' });
            return idx >= 0 ? text[..idx] : text;
        }
    }
}
