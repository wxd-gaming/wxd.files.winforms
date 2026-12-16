using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 数据库窗口（当前阶段仅实现 MySQL 基础能力）：连接档案管理、对象树（库/表/视图/列）、
    /// SQL 编辑执行与结果网格、表数据分页浏览；驱动按需从 NuGet 下载并由独立 ALC 加载。
    /// </summary>
    public partial class DbWindow : Window
    {
        private sealed class ProfileVm : INotifyPropertyChanged
        {
            public DbConnectionProfile Profile { get; }
            public ProfileVm(DbConnectionProfile profile) => Profile = profile;
            public string Name => Profile.Name;
            public string Endpoint => Profile.DisplayEndpoint;
            public event PropertyChangedEventHandler? PropertyChanged;

            public void RaiseAll()
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Endpoint)));
            }
        }

        private enum DbNodeKind { Database, Table, Column, Message }

        private sealed class DbNodeTag
        {
            public DbNodeKind Kind;
            public string Database = "";
            public string Table = "";
            public string Column = "";
            public bool IsView;
            public bool Loaded;
            public bool Loading;
        }

        private static readonly Regex DangerousSqlRegex = new(
            @"^\s*(DROP|TRUNCATE|FLUSH|GRANT|REVOKE|SHUTDOWN)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex DmlSqlRegex = new(
            @"^\s*(DELETE|UPDATE)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex WhereRegex = new(
            @"\bWHERE\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private readonly DbProfileStore _store = new();
        private readonly DbDriverManager _driverManager = new(DbDriverCatalog.Mysql);
        private readonly List<DbConnectionProfile> _profiles;
        private readonly ObservableCollection<ProfileVm> _profileVms = new();
        private DbMysqlSession? _session;
        private DbConnectionProfile? _activeProfile;
        private string? _currentDb;
        private CancellationTokenSource? _treeCts;
        private CancellationTokenSource? _sqlCts;
        private bool _connecting;
        private bool _sqlBusy;
        private readonly System.Threading.SemaphoreSlim _selectDbLock = new(1, 1);

        public DbWindow()
        {
            InitializeComponent();
            AppBackground.AttachWindow(this);
            listProfiles.ItemsSource = _profileVms;
            treeObjects.SelectedItemChanged += OnTreeSelectedItemChanged;

            _profiles = _store.Load();
            ReloadProfileList(null);
            UpdateDriverButton();
            UpdateConnInfo();
            sqlResultGrid.ShowMessage("输入 SQL 并选择连接后点击“执行”\n支持 Ctrl+Enter / F5；选中文本时仅执行选区");
            SetStatus(_profiles.Count == 0
                ? (_driverManager.IsInstalled
                    ? "点击“新建连接”添加 MySQL 连接"
                    : "点击“新建连接”添加 MySQL 连接；首次连接前需在“驱动管理”下载 MySQL 驱动")
                : "选择连接并点击“连接”；双击连接可快速连接/断开", false);

            Theme.Changed += OnThemeChanged;
            Closing += (_, _) =>
            {
                try { _sqlCts?.Cancel(); } catch { }
                try { _treeCts?.Cancel(); } catch { }
            };
            Closed += async (_, _) =>
            {
                Theme.Changed -= OnThemeChanged;
                CloseAllDataTabs();
                var session = _session;
                _session = null;
                _activeProfile = null;
                if (session != null)
                {
                    try { await session.DisposeAsync(); } catch { }
                }
                try { _sqlCts?.Dispose(); } catch { }
                try { _treeCts?.Dispose(); } catch { }
            };
        }

        private void OnThemeChanged()
        {
            UpdateDriverButton();
            UpdateConnInfo();
        }

        // ==================== 连接档案列表 ====================

        private void ReloadProfileList(string? selectId)
        {
            string? target = selectId ?? (listProfiles.SelectedItem as ProfileVm)?.Profile.Id;
            _profileVms.Clear();
            foreach (var p in _profiles) _profileVms.Add(new ProfileVm(p));
            ProfileVm? selected = null;
            if (!string.IsNullOrEmpty(target))
                selected = _profileVms.FirstOrDefault(v => string.Equals(v.Profile.Id, target, StringComparison.Ordinal));
            if (selected != null)
                listProfiles.SelectedItem = selected;
            else if (_profileVms.Count > 0)
                listProfiles.SelectedIndex = 0;
            RefreshCommands();
        }

        private void OnProfileSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            RefreshCommands();
        }

        private void OnProfileDoubleClick(object sender, MouseButtonEventArgs e)
        {
            _ = ConnectSelectedAsync();
        }

        private void OnNewConnectionClick(object sender, RoutedEventArgs e)
        {
            if (_connecting) return;
            var dlg = new DbConnectionDialog { Owner = this };
            if (dlg.ShowDialog() != true || dlg.Profile == null) return;
            _profiles.Add(dlg.Profile);
            if (!SaveProfiles()) return;
            ReloadProfileList(dlg.Profile.Id);
            SetStatus("已保存连接：" + dlg.Profile.Name, false);
        }

        private void OnEditConnectionClick(object sender, RoutedEventArgs e)
        {
            if (_connecting) return;
            if (_session != null)
            {
                SetStatus("请先断开当前连接再编辑连接配置", true);
                return;
            }
            var vm = listProfiles.SelectedItem as ProfileVm;
            if (vm == null)
            {
                SetStatus("请先选择一个连接", true);
                return;
            }
            var dlg = new DbConnectionDialog(vm.Profile) { Owner = this };
            if (dlg.ShowDialog() != true || dlg.Profile == null) return;
            int index = _profiles.FindIndex(p => string.Equals(p.Id, vm.Profile.Id, StringComparison.Ordinal));
            if (index < 0) return;
            _profiles[index] = dlg.Profile;
            if (!SaveProfiles()) return;
            ReloadProfileList(dlg.Profile.Id);
            SetStatus("已更新连接：" + dlg.Profile.Name, false);
        }

        private void OnDeleteConnectionClick(object sender, RoutedEventArgs e)
        {
            if (_connecting) return;
            if (_session != null)
            {
                SetStatus("请先断开当前连接再删除连接", true);
                return;
            }
            var vm = listProfiles.SelectedItem as ProfileVm;
            if (vm == null)
            {
                SetStatus("请先选择一个连接", true);
                return;
            }
            if (Alert.ShowConfirm(this, $"确定删除连接“{vm.Profile.Name}”吗？\n该操作只删除本机保存的连接配置，不会影响数据库。", "删除连接") != MessageBoxResult.Yes)
                return;
            _profiles.RemoveAll(p => string.Equals(p.Id, vm.Profile.Id, StringComparison.Ordinal));
            if (!SaveProfiles()) return;
            ReloadProfileList(null);
            SetStatus("已删除连接：" + vm.Profile.Name, false);
        }

        private bool SaveProfiles()
        {
            if (_store.Save(_profiles, out string error)) return true;
            Alert.ShowError(this, "保存连接配置失败：" + error, "保存失败");
            return false;
        }

        // ==================== 连接 / 断开 ====================

        private async void OnConnectClick(object sender, RoutedEventArgs e)
        {
            await ConnectSelectedAsync();
        }

        private async Task ConnectSelectedAsync()
        {
            if (_connecting) return;
            var vm = listProfiles.SelectedItem as ProfileVm;
            if (vm == null)
            {
                SetStatus("请选择或新建一个连接", true);
                return;
            }
            if (_session != null && _activeProfile?.Id == vm.Profile.Id)
            {
                await DisconnectAsync();
                return;
            }
            if (_session != null) await DisconnectAsync();
            await ConnectProfileAsync(vm.Profile);
        }

        private async Task ConnectProfileAsync(DbConnectionProfile profile)
        {
            if (_connecting) return;
            if (!DbDriverDialog.EnsureMysqlDriver(this))
            {
                SetStatus("MySQL 驱动未安装，无法连接。请点击“驱动管理”下载或导入驱动。", true);
                return;
            }

            _connecting = true;
            RefreshCommands();
            UpdateConnInfo();
            SetStatus($"正在连接 {profile.DisplayEndpoint} …", false);
            try
            {
                string password = DbCredentialProtector.Unprotect(profile.PasswordCipher);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(10, profile.ConnectTimeoutSeconds + 5)));
                var session = await DbMysqlSession.OpenAsync(profile, password, cts.Token);
                _session = session;
                _activeProfile = profile;
                _currentDb = string.IsNullOrWhiteSpace(profile.Database) ? null : profile.Database.Trim();
                RefreshCommands();
                UpdateConnInfo();
                SetStatus($"连接成功：{profile.Name} · MySQL {session.ServerVersion}", false, true);
                await LoadTreeAsync(session);
            }
            catch (OperationCanceledException)
            {
                SetStatus("连接超时或被取消", true);
            }
            catch (Exception ex)
            {
                SetStatus("连接失败：" + FirstLine(ex.Message), true, full: ex.Message);
                Alert.ShowError(this, "连接 MySQL 失败：\n" + ex.Message, "连接失败", ex);
            }
            finally
            {
                _connecting = false;
                RefreshCommands();
                UpdateConnInfo();
            }
        }

        private async Task DisconnectAsync()
        {
            try { _sqlCts?.Cancel(); } catch { }
            try { _treeCts?.Cancel(); } catch { }
            CloseAllDataTabs();
            treeObjects.Items.Clear();
            var session = _session;
            _session = null;
            _activeProfile = null;
            _currentDb = null;
            if (session != null)
            {
                try { await session.DisposeAsync(); } catch { }
                session = null;
            }
            sqlResultGrid.ShowMessage("已断开连接\n请选择连接并点击“连接”");
            SetStatus("已断开连接", false);
            RefreshCommands();
            UpdateConnInfo();
        }

        private void RefreshCommands()
        {
            var vm = listProfiles.SelectedItem as ProfileVm;
            bool hasSel = vm != null;
            bool connected = _session != null;
            bool isActive = connected && vm != null && _activeProfile?.Id == vm.Profile.Id;
            btnNew.IsEnabled = !_connecting;
            btnEdit.IsEnabled = hasSel && !connected && !_connecting;
            btnDelete.IsEnabled = hasSel && !connected && !_connecting;
            btnConnect.IsEnabled = hasSel && !_connecting;
            btnConnect.Content = isActive ? "断开" : "连接";
            btnRefresh.IsEnabled = connected && !_connecting;
            UpdateDriverButton();
        }

        private void UpdateDriverButton()
        {
            var st = _driverManager.GetStatus();
            btnDriver.Content = st.Installed ? $"驱动：已安装 v{st.Version}" : "驱动管理（未安装）";
            btnDriver.ToolTip = st.Installed
                ? $"MySQL 驱动 v{st.Version} 已安装\n{st.Directory}\n许可：{st.License}"
                : "MySQL 驱动未安装，点击下载或导入 nupkg";
        }

        private void UpdateConnInfo()
        {
            if (_session == null || _activeProfile == null)
            {
                lblConnInfo.Text = "未连接";
                lblConnInfo.ToolTip = null;
                return;
            }
            string db = string.IsNullOrEmpty(_currentDb) ? "" : $" · 当前库 {_currentDb}";
            lblConnInfo.Text = $"MySQL {_session.ServerVersion} · {_activeProfile.Host}:{_activeProfile.Port}{db}";
            lblConnInfo.ToolTip = _activeProfile.Name;
        }

        private void OnRefreshClick(object sender, RoutedEventArgs e)
        {
            _ = RefreshTreeAsync();
        }

        private async Task RefreshTreeAsync()
        {
            var session = _session;
            if (session == null) return;
            SetStatus("正在刷新对象树…", false);
            if (await LoadTreeAsync(session))
                SetStatus("对象树已刷新", false);
        }

        private void OnDriverClick(object sender, RoutedEventArgs e)
        {
            bool wasInstalled = _driverManager.IsInstalled;
            var dlg = new DbDriverDialog { Owner = this };
            dlg.ShowDialog();
            var st = _driverManager.GetStatus();
            if (st.Installed && !wasInstalled)
                SetStatus($"MySQL 驱动 v{st.Version} 已安装，可连接数据库", false, true);
            else if (!st.Installed && wasInstalled)
                SetStatus("MySQL 驱动已移除", false);
            RefreshCommands();
        }

        // ==================== 对象树 ====================

        private TextBlock MakeTreeText(string text, bool muted = false, string? tooltip = null)
        {
            var tb = new TextBlock { Text = text, Style = (Style)FindResource("DbTreeTextStyle") };
            if (muted) tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            if (!string.IsNullOrEmpty(tooltip)) tb.ToolTip = tooltip;
            return tb;
        }

        private TreeViewItem MakePlaceholderNode()
        {
            return new TreeViewItem
            {
                Header = MakeTreeText("加载中…", muted: true),
                Tag = new DbNodeTag { Kind = DbNodeKind.Message }
            };
        }

        private TreeViewItem MakeMessageNode(string text)
        {
            return new TreeViewItem
            {
                Header = MakeTreeText(text, muted: true),
                Tag = new DbNodeTag { Kind = DbNodeKind.Message }
            };
        }

        private TreeViewItem CreateDatabaseNode(string database)
        {
            var tag = new DbNodeTag { Kind = DbNodeKind.Database, Database = database };
            var item = new TreeViewItem
            {
                Header = MakeTreeText(database, false, "双击或回车切换当前数据库；展开查看表/视图"),
                Tag = tag
            };
            AutomationProperties.SetAutomationId(item, "dbNodeDatabase_" + database);
            item.Items.Add(MakePlaceholderNode());
            item.Expanded += OnTreeItemExpanded;
            AttachHeaderDoubleClick(item, () => SelectDatabaseAsync(database));
            item.KeyDown += async (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                await SelectDatabaseAsync(database);
            };
            return item;
        }

        private TreeViewItem CreateTableNode(string database, DbTableInfo table)
        {
            var tag = new DbNodeTag
            {
                Kind = DbNodeKind.Table,
                Database = database,
                Table = table.Name,
                IsView = table.IsView
            };
            string headerText = table.IsView ? table.Name + "  · 视图" : table.Name;
            string tip = table.IsView ? "视图（双击打开数据）" : "表（双击打开数据）";
            if (!string.IsNullOrEmpty(table.Engine)) tip += "\n引擎：" + table.Engine;
            if (!table.IsView) tip += $"\n估算行数：{table.RowsEstimate:N0}";
            if (!string.IsNullOrEmpty(table.Comment)) tip += "\n注释：" + table.Comment;
            var item = new TreeViewItem
            {
                Header = MakeTreeText(headerText, false, tip),
                Tag = tag
            };
            AutomationProperties.SetAutomationId(item, "dbNodeTable_" + table.Name);
            item.Items.Add(MakePlaceholderNode());
            item.Expanded += OnTreeItemExpanded;
            AttachHeaderDoubleClick(item, () => OpenTableTabAsync(database, table.Name, table.IsView));
            item.KeyDown += async (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                await OpenTableTabAsync(database, table.Name, table.IsView);
            };
            return item;
        }

        private TreeViewItem CreateColumnNode(string database, string table, DbColumnInfo column)
        {
            var tag = new DbNodeTag
            {
                Kind = DbNodeKind.Column,
                Database = database,
                Table = table,
                Column = column.Name
            };
            string flags = "";
            if (column.IsPrimaryKey) flags += "  [PK]";
            if (!column.AllowNull) flags += "  NOT NULL";
            if (!string.IsNullOrWhiteSpace(column.Extra) &&
                column.Extra.IndexOf("auto_increment", StringComparison.OrdinalIgnoreCase) >= 0)
                flags += "  AUTO_INCREMENT";
            string headerText = $"{column.Name}  :  {column.ColumnType}{flags}";
            string? tip = null;
            if (!string.IsNullOrEmpty(column.Comment)) tip = "注释：" + column.Comment;
            if (!string.IsNullOrEmpty(column.DefaultValue)) tip = (tip == null ? "" : tip + "\n") + "默认值：" + column.DefaultValue;
            return new TreeViewItem
            {
                Header = MakeTreeText(headerText, false, tip),
                Tag = tag
            };
        }

        private static void AttachHeaderDoubleClick(TreeViewItem item, Func<Task> action)
        {
            if (item.Header is not FrameworkElement fe) return;
            fe.MouseLeftButtonDown += async (_, e) =>
            {
                if (e.ClickCount != 2) return;
                e.Handled = true;
                try { await action(); } catch { }
            };
        }

        private async void OnTreeItemExpanded(object sender, RoutedEventArgs e)
        {
            if (sender is not TreeViewItem item || item.Tag is not DbNodeTag tag) return;
            if (tag.Loading) return;
            if (tag.Kind == DbNodeKind.Database)
                await EnsureDatabaseChildrenAsync(item, tag);
            else if (tag.Kind == DbNodeKind.Table)
                await EnsureTableColumnsAsync(item, tag);
        }

        private CancellationToken CurrentTreeToken()
        {
            try { return _treeCts?.Token ?? CancellationToken.None; }
            catch { return CancellationToken.None; }
        }

        private async Task EnsureDatabaseChildrenAsync(TreeViewItem item, DbNodeTag tag)
        {
            if (tag.Loading || tag.Loaded) return;
            var session = _session;
            if (session == null) return;
            // 展开数据库时同时切换当前库，避免随后直接执行未带 USE 的 SQL 报 No database selected
            await SelectDatabaseAsync(tag.Database);
            if (!ReferenceEquals(_session, session)) return;
            tag.Loading = true;
            item.Items.Clear();
            item.Items.Add(MakePlaceholderNode());
            var ct = CurrentTreeToken();
            try
            {
                var tables = await session.GetTablesAsync(tag.Database, ct);
                if (!ReferenceEquals(_session, session) || ct.IsCancellationRequested) return;
                item.Items.Clear();
                if (tables.Count == 0)
                    item.Items.Add(MakeMessageNode("（无表）"));
                else
                    foreach (var t in tables)
                        item.Items.Add(CreateTableNode(tag.Database, t));
                tag.Loaded = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!ReferenceEquals(_session, session)) return;
                item.Items.Clear();
                item.Items.Add(MakeMessageNode("加载失败：" + FirstLine(ex.Message)));
                SetStatus($"加载 {tag.Database} 的表失败：" + FirstLine(ex.Message), true, full: ex.Message);
            }
            finally
            {
                tag.Loading = false;
            }
        }

        private async Task EnsureTableColumnsAsync(TreeViewItem item, DbNodeTag tag)
        {
            if (tag.Loading || tag.Loaded) return;
            var session = _session;
            if (session == null) return;
            tag.Loading = true;
            item.Items.Clear();
            item.Items.Add(MakePlaceholderNode());
            var ct = CurrentTreeToken();
            try
            {
                var columns = await session.GetColumnsAsync(tag.Database, tag.Table, ct);
                if (!ReferenceEquals(_session, session) || ct.IsCancellationRequested) return;
                item.Items.Clear();
                if (columns.Count == 0)
                    item.Items.Add(MakeMessageNode("（无列）"));
                else
                    foreach (var c in columns)
                        item.Items.Add(CreateColumnNode(tag.Database, tag.Table, c));
                tag.Loaded = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!ReferenceEquals(_session, session)) return;
                item.Items.Clear();
                item.Items.Add(MakeMessageNode("加载失败：" + FirstLine(ex.Message)));
                SetStatus($"加载 {tag.Table} 的列失败：" + FirstLine(ex.Message), true, full: ex.Message);
            }
            finally
            {
                tag.Loading = false;
            }
        }

        private async Task<bool> LoadTreeAsync(DbMysqlSession session)
        {
            try { _treeCts?.Cancel(); } catch { }
            try { _treeCts?.Dispose(); } catch { }
            _treeCts = new CancellationTokenSource();
            var ct = _treeCts.Token;
            treeObjects.Items.Clear();
            try
            {
                var dbs = await session.GetDatabasesAsync(ct);
                if (!ReferenceEquals(_session, session) || ct.IsCancellationRequested) return false;
                if (dbs.Count == 0)
                {
                    treeObjects.Items.Add(MakeMessageNode("（无可用数据库）"));
                    return true;
                }
                TreeViewItem? currentItem = null;
                foreach (var db in dbs)
                {
                    var node = CreateDatabaseNode(db);
                    treeObjects.Items.Add(node);
                    if (!string.IsNullOrEmpty(_currentDb) &&
                        string.Equals(db, _currentDb, StringComparison.OrdinalIgnoreCase))
                        currentItem = node;
                }
                if (currentItem != null) currentItem.IsExpanded = true;
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                if (ReferenceEquals(_session, session))
                    SetStatus("加载数据库列表失败：" + FirstLine(ex.Message), true, full: ex.Message);
                return false;
            }
        }

        private void OnTreeSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (_session == null) return;
            if (e.NewValue is TreeViewItem item && item.Tag is DbNodeTag tag &&
                tag.Kind != DbNodeKind.Message && !string.IsNullOrEmpty(tag.Database))
            {
                _ = SelectDatabaseAsync(tag.Database);
            }
        }

        private async Task SelectDatabaseAsync(string database)
        {
            var session = _session;
            if (session == null) return;
            try
            {
                await _selectDbLock.WaitAsync();
                try
                {
                    if (!ReferenceEquals(_session, session)) return;
                    if (string.Equals(session.CurrentDatabase, database, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.Equals(_currentDb, database, StringComparison.Ordinal))
                        {
                            _currentDb = database;
                            UpdateConnInfo();
                        }
                        return;
                    }
                    await session.ChangeDatabaseAsync(database);
                    if (!ReferenceEquals(_session, session)) return;
                    _currentDb = database;
                    UpdateConnInfo();
                    SetStatus("当前数据库：" + database, false);
                }
                finally
                {
                    _selectDbLock.Release();
                }
            }
            catch (Exception ex)
            {
                SetStatus("切换数据库失败：" + FirstLine(ex.Message), true, full: ex.Message);
            }
        }

        private void OnTreeContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (_session == null)
            {
                e.Handled = true;
                return;
            }
            if (treeObjects.SelectedItem is not TreeViewItem item || item.Tag is not DbNodeTag tag)
            {
                e.Handled = true;
                return;
            }
            var menu = new ContextMenu { FontFamily = Theme.Ui, FontSize = Theme.ListSize };
            if (tag.Kind == DbNodeKind.Table)
            {
                menu.Items.Add(ActionItem("打开数据", () => _ = OpenTableTabAsync(tag.Database, tag.Table, tag.IsView)));
                if (!tag.IsView)
                    menu.Items.Add(ActionItem("设计表…", () => _ = OpenTableStructureAsync(tag.Database, tag.Table)));
                menu.Items.Add(ActionItem(tag.IsView ? "查看视图 DDL" : "查看建表 DDL",
                    () => _ = ShowTableDdlAsync(tag.Database, tag.Table, tag.IsView)));
                menu.Items.Add(new Separator());
                menu.Items.Add(ActionItem("复制表名", () => CopyText(tag.Table)));
                menu.Items.Add(ActionItem("复制全限定名", () => CopyText(
                    DbValueFormatter.QuoteIdentifier(tag.Database) + "." + DbValueFormatter.QuoteIdentifier(tag.Table))));
                if (!tag.IsView)
                {
                    menu.Items.Add(new Separator());
                    menu.Items.Add(ActionItem("重命名表…", () => _ = RenameTableAsync(tag.Database, tag.Table)));
                    menu.Items.Add(ActionItem("清空表…", () => _ = TruncateTableAsync(tag.Database, tag.Table)));
                }
                menu.Items.Add(ActionItem(tag.IsView ? "删除视图…" : "删除表…",
                    () => _ = DropTableAsync(tag.Database, tag.Table, tag.IsView)));
                menu.Items.Add(new Separator());
                menu.Items.Add(ActionItem("刷新列", () => ReloadTableNode(item, tag)));
            }
            else if (tag.Kind == DbNodeKind.Database)
            {
                menu.Items.Add(ActionItem("显示建库 DDL", () => _ = ShowDatabaseDdlAsync(tag.Database)));
                menu.Items.Add(ActionItem("设为当前库", () => _ = SelectDatabaseAsync(tag.Database)));
                menu.Items.Add(ActionItem("复制库名", () => CopyText(tag.Database)));
                menu.Items.Add(new Separator());
                menu.Items.Add(ActionItem("刷新", () => ReloadDatabaseNode(item, tag)));
            }
            else if (tag.Kind == DbNodeKind.Column)
            {
                menu.Items.Add(ActionItem("复制列名", () => CopyText(tag.Column)));
            }
            else
            {
                e.Handled = true;
                return;
            }
            menu.Items.Add(new Separator());
            menu.Items.Add(ActionItem("刷新连接", () => _ = RefreshTreeAsync()));
            treeObjects.ContextMenu = menu;
            menu.PlacementTarget = treeObjects;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private static MenuItem ActionItem(string text, Action run)
        {
            var mi = new MenuItem { Header = text };
            mi.Click += (_, _) => run();
            return mi;
        }

        private void ReloadDatabaseNode(TreeViewItem item, DbNodeTag tag)
        {
            tag.Loaded = false;
            item.Items.Clear();
            item.Items.Add(MakePlaceholderNode());
            if (item.IsExpanded)
                _ = EnsureDatabaseChildrenAsync(item, tag);
            else
                item.IsExpanded = true;
        }

        private void ReloadTableNode(TreeViewItem item, DbNodeTag tag)
        {
            tag.Loaded = false;
            item.Items.Clear();
            item.Items.Add(MakePlaceholderNode());
            if (item.IsExpanded)
                _ = EnsureTableColumnsAsync(item, tag);
            else
                item.IsExpanded = true;
        }

        private void CopyText(string text)
        {
            try
            {
                Clipboard.SetText(text ?? "");
                SetStatus("已复制：" + (text ?? ""), false);
            }
            catch (Exception ex)
            {
                SetStatus("复制失败：" + ex.Message, true);
            }
        }

        // ==================== DDL 查看 / 表结构修改 / 表管理 ====================

        private async Task ShowTableDdlAsync(string database, string table, bool isView)
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            try
            {
                SetStatus("正在读取 DDL…", false);
                string ddl = await session.GetTableDdlAsync(database, table, isView);
                if (!ReferenceEquals(_session, session)) return;
                if (string.IsNullOrWhiteSpace(ddl))
                {
                    SetStatus("未获取到 DDL（对象可能已不存在）", true);
                    return;
                }
                SetStatus($"DDL 已加载：{database}.{table}", false);
                DbDdlDialog.ShowDdl(this, $"DDL - {database}.{table}", ddl);
            }
            catch (Exception ex)
            {
                SetStatus("读取 DDL 失败：" + FirstLine(ex.Message), true, full: ex.Message);
                Alert.ShowError(this, "读取 DDL 失败：\n" + ex.Message, "DDL", ex);
            }
        }

        private async Task ShowDatabaseDdlAsync(string database)
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            try
            {
                SetStatus("正在读取建库 DDL…", false);
                string ddl = await session.GetDatabaseDdlAsync(database);
                if (!ReferenceEquals(_session, session)) return;
                if (string.IsNullOrWhiteSpace(ddl))
                {
                    SetStatus("未获取到建库 DDL", true);
                    return;
                }
                SetStatus($"建库 DDL 已加载：{database}", false);
                DbDdlDialog.ShowDdl(this, $"DDL - {database}", ddl);
            }
            catch (Exception ex)
            {
                SetStatus("读取建库 DDL 失败：" + FirstLine(ex.Message), true, full: ex.Message);
                Alert.ShowError(this, "读取建库 DDL 失败：\n" + ex.Message, "DDL", ex);
            }
        }

        private async Task OpenTableStructureAsync(string database, string table)
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            var dlg = new DbTableStructureDialog(session, database, table, (msg, err) => SetStatus(msg, err))
            {
                Owner = this
            };
            dlg.ShowDialog();
            if (!ReferenceEquals(_session, session)) return;
            if (dlg.Modified)
                await RefreshAfterStructureChangeAsync(session, database, table);
        }

        private async Task RefreshAfterStructureChangeAsync(DbMysqlSession session, string database, string table)
        {
            if (!ReferenceEquals(_session, session)) return;
            ReloadDataTabsForTable(database, table);
            await LoadTreeAsync(session);
            SetStatus($"表结构已更新：{database}.{table}", false, true);
        }

        private void ReloadDataTabsForTable(string database, string table)
        {
            string key = database + "." + table;
            foreach (var obj in tabsMain.Items)
            {
                if (obj is TabItem tab && tab.Content is DbTableDataView view &&
                    string.Equals(view.TableKey, key, StringComparison.OrdinalIgnoreCase))
                    view.Reload();
            }
        }

        private void CloseDataTabsForTable(string database, string table)
        {
            string key = database + "." + table;
            bool removedSelected = false;
            for (int i = tabsMain.Items.Count - 1; i >= 1; i--)
            {
                if (tabsMain.Items[i] is TabItem tab && tab.Content is DbTableDataView view &&
                    string.Equals(view.TableKey, key, StringComparison.OrdinalIgnoreCase))
                {
                    if (ReferenceEquals(tabsMain.SelectedItem, tab)) removedSelected = true;
                    try { view.Dispose(); } catch { }
                    tabsMain.Items.RemoveAt(i);
                }
            }
            if (removedSelected && tabsMain.Items.Count > 0)
                tabsMain.SelectedIndex = 0;
        }

        private async Task RenameTableAsync(string database, string table)
        {
            var session = _session;
            if (session == null) return;
            string? input = InputDialog.Prompt(this, "重命名表", $"将表 {database}.{table} 重命名为：", table);
            if (input == null) return;
            string newName = input.Trim();
            if (newName.Length == 0 || string.Equals(newName, table, StringComparison.Ordinal)) return;
            if (newName.Length > 64)
            {
                SetStatus("表名过长（最多 64 字符）", true);
                return;
            }
            string sql = "RENAME TABLE " + DbValueFormatter.QuoteIdentifier(database) + "." +
                         DbValueFormatter.QuoteIdentifier(table) + " TO " +
                         DbValueFormatter.QuoteIdentifier(database) + "." +
                         DbValueFormatter.QuoteIdentifier(newName) + ";";
            try
            {
                SetStatus($"正在重命名表：{table} → {newName}…", false);
                await session.ExecuteSqlAsync(sql, 10);
                if (!ReferenceEquals(_session, session)) return;
                CloseDataTabsForTable(database, table);
                SetStatus($"已重命名：{database}.{table} → {newName}", false, true);
                await LoadTreeAsync(session);
            }
            catch (Exception ex)
            {
                SetStatus("重命名失败：" + FirstLine(ex.Message), true, full: ex.Message);
                Alert.ShowError(this, "重命名表失败：\n" + ex.Message, "重命名失败", ex);
            }
        }

        private async Task TruncateTableAsync(string database, string table)
        {
            var session = _session;
            if (session == null) return;
            if (Alert.ShowConfirm(this, $"确定清空表 {database}.{table} 的全部数据吗？\n此操作不可恢复。", "清空表") != MessageBoxResult.Yes)
                return;
            string sql = "TRUNCATE TABLE " + DbValueFormatter.QuoteIdentifier(database) + "." +
                         DbValueFormatter.QuoteIdentifier(table) + ";";
            try
            {
                SetStatus($"正在清空表：{database}.{table}…", false);
                await session.ExecuteSqlAsync(sql, 10);
                if (!ReferenceEquals(_session, session)) return;
                ReloadDataTabsForTable(database, table);
                SetStatus($"已清空表：{database}.{table}", false, true);
            }
            catch (Exception ex)
            {
                SetStatus("清空表失败：" + FirstLine(ex.Message), true, full: ex.Message);
                Alert.ShowError(this, "清空表失败：\n" + ex.Message, "清空表失败", ex);
            }
        }

        private async Task DropTableAsync(string database, string table, bool isView)
        {
            var session = _session;
            if (session == null) return;
            string kind = isView ? "视图" : "表";
            string? input = InputDialog.Prompt(this, "删除" + kind,
                $"删除{kind} {database}.{table} 不可恢复。\n请输入{kind}名确认：", "");
            if (input == null)
            {
                SetStatus("已取消删除", false);
                return;
            }
            if (!string.Equals(input.Trim(), table, StringComparison.Ordinal))
            {
                SetStatus("输入名称不匹配，已取消删除", true);
                return;
            }
            string sql = (isView ? "DROP VIEW " : "DROP TABLE ") +
                         DbValueFormatter.QuoteIdentifier(database) + "." +
                         DbValueFormatter.QuoteIdentifier(table) + ";";
            try
            {
                SetStatus($"正在删除{kind}：{database}.{table}…", false);
                await session.ExecuteSqlAsync(sql, 10);
                if (!ReferenceEquals(_session, session)) return;
                CloseDataTabsForTable(database, table);
                SetStatus($"已删除{kind}：{database}.{table}", false, true);
                await LoadTreeAsync(session);
            }
            catch (Exception ex)
            {
                SetStatus($"删除{kind}失败：" + FirstLine(ex.Message), true, full: ex.Message);
                Alert.ShowError(this, $"删除{kind}失败：\n" + ex.Message, "删除失败", ex);
            }
        }

        // ==================== 数据页签 ====================

        private async Task OpenTableTabAsync(string database, string table, bool isView = false)
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            await SelectDatabaseAsync(database);
            if (!ReferenceEquals(_session, session)) return;

            string key = database + "." + table;
            foreach (var obj in tabsMain.Items)
            {
                if (obj is TabItem existing && string.Equals(existing.Tag as string, key, StringComparison.Ordinal))
                {
                    tabsMain.SelectedItem = existing;
                    return;
                }
            }

            var view = new DbTableDataView(session, database, table, (msg, err) => SetStatus(msg, err),
                isView,
                () => _ = OpenTableStructureAsync(database, table),
                () => _ = ShowTableDdlAsync(database, table, isView));
            var tab = new TabItem
            {
                Style = (Style)FindResource("TkToolTabItemLeft"),
                Content = view,
                Tag = key
            };
            tab.Header = BuildDataTabHeader(key, tab);
            tabsMain.Items.Add(tab);
            tabsMain.SelectedItem = tab;
        }

        private object BuildDataTabHeader(string title, TabItem tab)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var text = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center };
            var close = new Button
            {
                Content = "×",
                Style = (Style)FindResource("DbTabCloseStyle"),
                ToolTip = "关闭页签"
            };
            close.Click += (_, _) => CloseDataTab(tab);
            sp.Children.Add(text);
            sp.Children.Add(close);
            return sp;
        }

        private void CloseDataTab(TabItem tab)
        {
            if (tab.Content is IDisposable d)
                try { d.Dispose(); } catch { }
            int index = tabsMain.Items.IndexOf(tab);
            if (index >= 0) tabsMain.Items.RemoveAt(index);
            if (tabsMain.SelectedIndex < 0 && tabsMain.Items.Count > 0)
                tabsMain.SelectedIndex = 0;
        }

        private void CloseAllDataTabs()
        {
            for (int i = tabsMain.Items.Count - 1; i >= 1; i--)
            {
                if (tabsMain.Items[i] is TabItem tab)
                {
                    if (tab.Content is IDisposable d)
                        try { d.Dispose(); } catch { }
                    tabsMain.Items.RemoveAt(i);
                }
            }
            tabsMain.SelectedIndex = 0;
        }

        // ==================== SQL 编辑器 ====================

        private void OnSqlTextChanged(object sender, TextChangedEventArgs e)
        {
            sqlPlaceholder.Visibility = string.IsNullOrEmpty(txtSqlEditor.Text) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnSqlEditorPreviewKeyDown(object sender, KeyEventArgs e)
        {
            bool ctrlEnter = e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control;
            if (ctrlEnter || e.Key == Key.F5)
            {
                e.Handled = true;
                _ = ExecuteSqlAsync();
            }
        }

        private void OnExecuteSqlClick(object sender, RoutedEventArgs e)
        {
            _ = ExecuteSqlAsync();
        }

        private void OnCancelSqlClick(object sender, RoutedEventArgs e)
        {
            try { _sqlCts?.Cancel(); } catch { }
            if (_sqlBusy) SetStatus("正在取消 SQL 执行…", false);
        }

        private void OnClearSqlClick(object sender, RoutedEventArgs e)
        {
            if (_sqlBusy) return;
            txtSqlEditor.Clear();
            sqlResultGrid.ShowMessage("输入 SQL 并选择连接后点击“执行”\n支持 Ctrl+Enter / F5；选中文本时仅执行选区");
            SetStatus("已清空 SQL 与结果", false);
        }

        private async Task ExecuteSqlAsync()
        {
            if (_sqlBusy) return;
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            string sql = txtSqlEditor.SelectedText.Trim().Length > 0
                ? txtSqlEditor.SelectedText
                : txtSqlEditor.Text;
            if (string.IsNullOrWhiteSpace(sql))
            {
                SetStatus("请输入要执行的 SQL", true);
                return;
            }
            if (IsDangerousSql(sql) &&
                Alert.ShowConfirm(this, "检测到危险 SQL（DROP/TRUNCATE/无 WHERE 的 UPDATE/DELETE 等），是否继续执行？", "确认执行") != MessageBoxResult.Yes)
            {
                SetStatus("已取消执行", false);
                return;
            }

            _sqlBusy = true;
            btnExecute.IsEnabled = false;
            btnCancel.IsEnabled = true;
            try { _sqlCts?.Dispose(); } catch { }
            _sqlCts = new CancellationTokenSource();
            SetStatus("正在执行 SQL…", false);
            try
            {
                var exec = await session.ExecuteSqlAsync(sql, 500, _sqlCts.Token);
                if (!ReferenceEquals(_session, session)) return;

                var display = exec.Statements.LastOrDefault(s => s.Result.HasResultSet)?.Result
                              ?? exec.Statements.LastOrDefault()?.Result;
                if (display != null && display.HasResultSet)
                    sqlResultGrid.SetResult(display);
                else if (display != null)
                    sqlResultGrid.ShowMessage($"执行成功，影响 {display.AffectedRows} 行");
                else
                    sqlResultGrid.ShowMessage("执行完成");

                long affected = exec.Statements
                    .Where(s => !s.Result.HasResultSet)
                    .Sum(s => Math.Max(0, s.Result.AffectedRows));
                int rowCount = display != null && display.HasResultSet ? display.Rows.Count : 0;
                string summary = exec.Statements.Count > 1 ? $"执行 {exec.Statements.Count} 条语句 · " : "";
                if (display != null && display.HasResultSet)
                    summary += $"返回 {rowCount} 行" + (display.Truncated ? "（已截断到 500 行）" : "");
                else if (affected > 0)
                    summary += $"影响 {affected} 行";
                else
                    summary += "执行成功";
                summary += $" · {exec.Elapsed.TotalMilliseconds:0} ms";
                SetStatus(summary, false, true);
            }
            catch (OperationCanceledException)
            {
                SetStatus("已取消执行", false);
            }
            catch (Exception ex)
            {
                string msg = ex.Message;
                sqlResultGrid.ShowMessage("执行失败\n" + msg);
                SetStatus("执行失败：" + FirstLine(msg), true, full: msg);
            }
            finally
            {
                _sqlBusy = false;
                btnExecute.IsEnabled = true;
                btnCancel.IsEnabled = false;
            }
        }

        private static bool IsDangerousSql(string sql)
        {
            foreach (var raw in SqlScriptSplitter.Split(sql))
            {
                string s = StripLeadingComments(raw);
                if (DangerousSqlRegex.IsMatch(s)) return true;
                if (DmlSqlRegex.IsMatch(s) && !WhereRegex.IsMatch(s)) return true;
            }
            return false;
        }

        private static string StripLeadingComments(string sql)
        {
            string s = sql.TrimStart();
            while (s.Length > 0)
            {
                if (s.StartsWith("--", StringComparison.Ordinal) || s.StartsWith("#", StringComparison.Ordinal))
                {
                    int nl = s.IndexOf('\n');
                    if (nl < 0) return "";
                    s = s[(nl + 1)..].TrimStart();
                    continue;
                }
                if (s.StartsWith("/*", StringComparison.Ordinal))
                {
                    int end = s.IndexOf("*/", StringComparison.Ordinal);
                    if (end < 0) return "";
                    s = s[(end + 2)..].TrimStart();
                    continue;
                }
                break;
            }
            return s;
        }

        private void SetStatus(string text, bool error = false, bool success = false, string? full = null)
        {
            lblStatus.Text = text ?? "";
            lblStatus.ToolTip = full ?? (text ?? "");
            lblStatus.SetResourceReference(TextBlock.ForegroundProperty,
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
