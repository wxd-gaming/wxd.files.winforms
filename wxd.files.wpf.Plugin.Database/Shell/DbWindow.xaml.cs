using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 数据库窗口（MySQL）：顶栏 新建连接 / 新建查询 / 驱动管理，左侧单根连接树
    /// （连接 → 库 → 表 N / 视图 N → 表 → 字段 N / 索引 N），右侧多页签工作区
    /// （SQL 查询页 / 表数据页），底部随活动页签切换的上下文状态栏。
    /// </summary>
    public partial class DbWindow : Window, IDbWorkspaceHost
    {
        private enum DbNodeKind { Connection, Folder, Database, Group, Table, Column, Index, Message, QueryGroup, QueryFile }

        /// <summary>树节点左侧的类型标识：分组 / 库 / 表 / 视图 / 字段 / 主键 / 索引 / 查询文件。</summary>
        private enum TreeGlyph { Folder, Database, Table, View, Column, PrimaryKey, Index, Query }

        private sealed class DbNodeTag
        {
            public DbNodeKind Kind;
            public string Label = "";
            public string ProfileId = "";
            /// <summary>连接分组节点的完整路径（"傲视天雄:内网"），只有 Folder 节点用。</summary>
            public string GroupPath = "";
            public string Database = "";
            public string Table = "";
            public string Column = "";
            public bool IsView;
            public bool Loaded;
            public bool Loading;
            public Func<Task>? Action;
            public bool ExpanderTriggers;
        }

        private static readonly string[] PageSizeLabels = { "100 行/页", "200 行/页", "500 行/页", "1000 行/页" };

        private sealed class RightTarget
        {
            public string Kind = ""; // table | database
            public string Database = "";
            public string Table = "";
            public bool IsView;

            public string Key => Kind == "table"
                ? "table:" + Database + "." + Table
                : (Kind == "database" ? "db:" + Database : "");
            public string Title => Kind == "table" ? Database + "." + Table : Database;
        }

        private readonly DbProfileStore _store = new();
        private readonly DbUiStateStore _stateStore = new();
        private readonly DbBackupStore _backupStore = new();
        private readonly DbUiState _uiState;
        private readonly List<DbConnectionProfile> _profiles;
        private readonly List<string> _databases = new();
        private readonly DbSessionGate _gate = new();
        private readonly ToolField _treeSearch;
        private DbSession? _session;
        private DbConnectionProfile? _activeProfile;
        private string? _currentDb;
        private string _lastSqlFile = "";
        private CancellationTokenSource? _treeCts;
        private bool _connecting;
        /// <summary>正在建立连接的连接 Id（只用于连接树显示"连接中"图标；null 表示当前没有连接在途）。</summary>
        private string? _connectingProfileId;
        /// <summary>用户手动收起的分组路径；整树重建后据此还原折叠状态。</summary>
        private readonly HashSet<string> _collapsedFolders = new(StringComparer.OrdinalIgnoreCase);
        private bool _sidebarVisible = true;
        private bool _suppressPageSize;

        // 右栏（基础信息 / DDL）
        private readonly TextBlock _rightTitle = new();
        private readonly Button _btnRightInfo = new();
        private readonly Button _btnRightDdl = new();
        private readonly Button _btnRightCopy = new();
        private readonly StackPanel _rightInfoPanel = new();
        private readonly ScrollViewer _rightInfoScroll = new();
        private readonly TextBox _rightDdlBox = new();
        private readonly Border _rightDdlArea = new();
        private readonly TextBlock _rightMessage = new();
        private CancellationTokenSource? _rightCts;
        private RightTarget? _rightOverride;
        private string _rightLoadedKey = "";
        private string _rightMode = "info";
        private bool _rightVisible = true;

        public DbWindow()
        {
            InitializeComponent();
            AppBackground.AttachWindow(this);
            tabsMain.SizeChanged += (_, _) => EnsureSelectedTabVisible();

            _uiState = _stateStore.Load();
            _sidebarVisible = _uiState.SidebarVisible;
            _rightVisible = _uiState.RightPanelVisible;
            _rightMode = string.Equals(_uiState.RightPanelMode, "ddl", StringComparison.OrdinalIgnoreCase)
                ? "ddl"
                : "info";

            _treeSearch = ToolUi.MakeField("搜索…", double.NaN, new Thickness(0));
            _treeSearch.HorizontalAlignment = HorizontalAlignment.Stretch;
            AutomationProperties.SetAutomationId(_treeSearch.Edit, "dbTreeSearch");
            _treeSearch.Edit.TextChanged += (_, _) => ApplyTreeFilter();
            pnlSearchHost.Children.Add(_treeSearch);

            foreach (string label in PageSizeLabels) cboPageSize.Items.Add(label);
            cboPageSize.SelectedIndex = 1;

            treeObjects.SelectedItemChanged += OnTreeSelectedItemChanged;
            PreviewKeyDown += OnWindowPreviewKeyDown;

            BuildRightPanel();
            ApplySidebarVisibility();
            ApplyRightPanelVisibility();

            _profiles = _store.Load();
            BuildTree();
            UpdateDriverButton();
            UpdateConnInfo();
            // 不再自动连接：打开即全部显示未连接，连接由用户手动触发（双击节点 / 右键"连接"）。
            SetStatus(_profiles.Count == 0
                ? "点击“新建连接”添加数据库连接（MySQL / SQLite / PostgreSQL / SQL Server / HBase）"
                : "未连接：双击左侧连接节点（或右键“连接”）手动连接", false);
            RestoreTabs();

            Theme.Changed += OnThemeChanged;
            Closing += (_, e) =>
            {
                int dirty = AllTabs().Count(v => !string.IsNullOrEmpty(v.PendingWorkWarning));
                if (dirty > 0 && Alert.ShowConfirm(this,
                        $"有 {dirty} 个页签存在未提交/未保存的修改，关闭会丢弃这些修改。是否继续？",
                        "关闭数据库窗口") != MessageBoxResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
                try { _treeCts?.Cancel(); } catch { }
                try { _rightCts?.Cancel(); } catch { }
                SaveUiState();
            };
            Closed += async (_, _) =>
            {
                Theme.Changed -= OnThemeChanged;
                foreach (var view in AllTabs())
                {
                    try { view.Dispose(); } catch { }
                }
                var session = _session;
                _session = null;
                _activeProfile = null;
                if (session != null)
                {
                    try { await session.DisposeAsync(); } catch { }
                }
                try { _treeCts?.Dispose(); } catch { }
                try { _rightCts?.Dispose(); } catch { }
            };
        }

        // ==================== IDbWorkspaceHost ====================

        Window IDbWorkspaceHost.Owner => this;
        DbSession? IDbWorkspaceHost.Session => _session;
        DbSessionGate IDbWorkspaceHost.Gate => _gate;
        DbConnectionProfile? IDbWorkspaceHost.ActiveProfile => _activeProfile;
        string? IDbWorkspaceHost.CurrentDatabase => _currentDb;
        IReadOnlyList<string> IDbWorkspaceHost.Databases => _databases;
        IReadOnlyList<DbConnectionProfile> IDbWorkspaceHost.Profiles => _profiles;
        Task IDbWorkspaceHost.ConnectAsync(DbConnectionProfile profile) => ConnectProfileAsync(profile);
        Task IDbWorkspaceHost.SelectDatabaseAsync(string database) => SelectDatabaseAsync(database);
        void IDbWorkspaceHost.OpenSqlTabWithSql(string sql)
        {
            var view = OpenSqlTab();
            view.SetSql(sql);
            view.FocusEditor();
        }
        void IDbWorkspaceHost.RememberSqlFile(string path)
        {
            _lastSqlFile = path ?? "";
            RefreshQueryGroups();
        }
        void IDbWorkspaceHost.SetStatus(string text, bool error, bool success, string? full)
            => SetStatus(text, error, success, full);

        private void OnThemeChanged()
        {
            UpdateDriverButton();
            UpdateConnInfo();
        }

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            switch (e.Key)
            {
                case Key.B:
                    e.Handled = true;
                    ToggleSidebar();
                    break;
                case Key.T:
                    e.Handled = true;
                    NewSqlTab();
                    break;
                case Key.W:
                    e.Handled = true;
                    if (tabsMain.SelectedItem is TabItem tab) CloseTab(tab);
                    break;
                case Key.R:
                    e.Handled = true;
                    ToggleRightPanel();
                    break;
            }
        }

        // ==================== 顶栏 ====================

        private void OnNewConnectionClick(object sender, RoutedEventArgs e) => NewConnection(null);

        /// <summary>新建连接；presetGroup 非空时预填归属分组（从分组节点右键发起）。</summary>
        private void NewConnection(string? presetGroup)
        {
            if (_connecting) return;
            var dlg = new DbConnectionDialog(null, presetGroup) { Owner = this };
            if (dlg.ShowDialog() != true || dlg.Profile == null) return;
            _profiles.Add(dlg.Profile);
            if (!SaveProfiles())
            {
                _profiles.Remove(dlg.Profile);
                return;
            }
            _ = RebuildTreePreservingExpansionAsync();
            SetStatus("已保存连接：" + dlg.Profile.Name);
            if (dlg.ConnectAfterSave) _ = ConnectProfileAsync(dlg.Profile);
        }

        private void OnNewQueryClick(object sender, RoutedEventArgs e) => NewSqlTab();

        private static DbDriverManager? DriverManagerFor(DbProviderDefinition provider)
        {
            if (string.IsNullOrEmpty(provider.DriverId)) return null;
            var def = DbDriverCatalog.Find(provider.DriverId);
            return def == null ? null : new DbDriverManager(def);
        }

        private void OnDriverClick(object sender, RoutedEventArgs e)
        {
            var before = DbDriverCatalog.All.ToDictionary(d => d.ProviderId, d => new DbDriverManager(d).IsInstalled);
            var activeProvider = _activeProfile != null ? DbProviderCatalog.Get(_activeProfile.ProviderId) : DbProviderCatalog.MySql;
            var initial = string.IsNullOrEmpty(activeProvider.DriverId) ? DbProviderCatalog.MySql : activeProvider;
            var dlg = new DbDriverDialog(initial) { Owner = this };
            dlg.ShowDialog();
            var installedNow = DbDriverCatalog.All
                .Where(d => new DbDriverManager(d).IsInstalled).Select(d => d.DisplayName).ToList();
            int total = DbDriverCatalog.All.Count;
            SetStatus(installedNow.Count == 0
                    ? "当前未安装任何数据库驱动；HBase 无需下载驱动"
                    : $"已安装驱动：{string.Join("、", installedNow)}（{installedNow.Count}/{total}）",
                false, installedNow.Count > 0);
            UpdateDriverButton();
        }

        private void OnToggleSidebarClick(object sender, RoutedEventArgs e) => ToggleSidebar();

        private void OnToggleRightPanelClick(object sender, RoutedEventArgs e) => ToggleRightPanel();

        private void ToggleSidebar()
        {
            _sidebarVisible = !_sidebarVisible;
            ApplySidebarVisibility();
            SaveUiState();
        }

        private void ApplySidebarVisibility()
        {
            colSidebar.Width = _sidebarVisible ? new GridLength(260) : new GridLength(0);
            colSidebar.MinWidth = _sidebarVisible ? 180 : 0;
            colSplitter.Width = _sidebarVisible ? new GridLength(4) : new GridLength(0);
            gridSplitter.Visibility = _sidebarVisible ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateDriverButton()
        {
            int installed = 0;
            var lines = new List<string>();
            foreach (var def in DbDriverCatalog.All)
            {
                var st = new DbDriverManager(def).GetStatus();
                if (st.Installed) installed++;
                lines.Add($"{def.DisplayName}：{(st.Installed ? "已安装 v" + st.Version : "未安装（需要 v" + st.Version + "）")}");
            }
            int total = DbDriverCatalog.All.Count;
            btnDriver.Content = installed == total ? "驱动管理（已全部安装）" : $"驱动管理（{installed}/{total}）";
            btnDriver.ToolTip = "数据库驱动按需下载，不随主程序发布；HBase 无需下载驱动。\n" +
                                string.Join("\n", lines);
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
            string readOnly = _activeProfile.ReadOnly ? " · 只读" : "";
            lblConnInfo.Text = $"{_session.Provider.ShortName} {_session.ServerVersion} · " +
                               $"{_activeProfile.DisplayEndpoint}{db}{readOnly}";
            lblConnInfo.ToolTip = _activeProfile.Name;
        }

        // ==================== 连接档案 ====================

        private bool SaveProfiles()
        {
            if (_store.Save(_profiles, out string error)) return true;
            Alert.ShowError(this, "保存连接配置失败：" + error, "保存失败");
            return false;
        }

        private DbConnectionProfile? FindProfile(string id)
            => _profiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));

        private void EditConnection(DbConnectionProfile profile) => _ = EditConnectionAsync(profile);

        private async Task EditConnectionAsync(DbConnectionProfile profile)
        {
            if (_connecting) return;
            var dlg = new DbConnectionDialog(profile) { Owner = this };
            if (dlg.ShowDialog() != true || dlg.Profile == null) return;
            int index = _profiles.FindIndex(p => string.Equals(p.Id, profile.Id, StringComparison.Ordinal));
            if (index < 0) return;
            bool wasActive = _session != null && _activeProfile?.Id == profile.Id;
            bool groupChanged = !string.Equals(DbConnectionProfile.NormalizeGroup(profile.Group),
                DbConnectionProfile.NormalizeGroup(dlg.Profile.Group), StringComparison.Ordinal);
            _profiles[index] = dlg.Profile;
            if (!SaveProfiles()) return;

            if (wasActive && !dlg.ConnectAfterSave)
            {
                if (groupChanged)
                {
                    // 归属分组变了，节点位置跟着变，必须整树重建
                    _activeProfile = dlg.Profile;
                    await RebuildTreePreservingExpansionAsync();
                }
                else
                {
                    UpdateConnectionNodeHeader(dlg.Profile);
                }
                SetStatus("已更新连接配置：" + dlg.Profile.Name + "（重新连接后生效）");
                return;
            }
            if (_session != null) await DisconnectAsync();
            await RebuildTreePreservingExpansionAsync();
            SetStatus("已更新连接：" + dlg.Profile.Name);
            if (dlg.ConnectAfterSave) await ConnectProfileAsync(dlg.Profile);
        }

        private void DeleteConnection(DbConnectionProfile profile)
        {
            if (_connecting) return;
            if (_session != null && _activeProfile?.Id == profile.Id)
            {
                SetStatus("请先断开该连接再删除", true);
                return;
            }
            if (Alert.ShowConfirm(this,
                    $"确定删除连接“{profile.Name}”吗？\n该操作只删除本机保存的连接配置，不会影响数据库。",
                    "删除连接") != MessageBoxResult.Yes)
                return;
            _profiles.RemoveAll(p => string.Equals(p.Id, profile.Id, StringComparison.Ordinal));
            if (!SaveProfiles()) return;
            RebuildTree();
            SetStatus("已删除连接：" + profile.Name);
        }

        private void TogglePin(DbConnectionProfile profile)
        {
            profile.Pinned = !profile.Pinned;
            if (!SaveProfiles()) return;
            _ = RebuildTreePreservingExpansionAsync();
            SetStatus(profile.Pinned ? $"已置顶：{profile.Name}" : $"已取消置顶：{profile.Name}");
        }

        // ==================== 连接 / 断开 ====================

        private async Task ToggleConnectionAsync(DbConnectionProfile profile)
        {
            if (_connecting) return;
            if (_session != null && _activeProfile?.Id == profile.Id)
            {
                await DisconnectAsync();
                return;
            }
            if (_session != null) await DisconnectAsync();
            await ConnectProfileAsync(profile);
        }

        private Task ConnectProfileAsync(DbConnectionProfile profile) => ConnectProfileCoreAsync(profile);

        private async Task ConnectProfileCoreAsync(DbConnectionProfile profile)
        {
            if (_connecting) return;
            var provider = DbProviderCatalog.Get(profile.ProviderId);
            var driverManager = DriverManagerFor(provider);
            if (driverManager != null && !driverManager.IsInstalled && !DbDriverDialog.EnsureDriver(provider, this))
            {
                SetStatus($"{provider.ShortName} 驱动未安装，无法连接。请点击“驱动管理”下载或导入驱动。", true);
                return;
            }

            _connecting = true;
            _connectingProfileId = profile.Id;
            UpdateConnectionNodeHeader(profile);   // 立刻把图标换成"连接中"，避免连接耗时期间一直显示红 X
            SetStatus($"正在连接 {profile.DisplayEndpoint} …");
            try
            {
                string password = DbCredentialProtector.Unprotect(profile.PasswordCipher);
                using var cts = new CancellationTokenSource(
                    TimeSpan.FromSeconds(Math.Max(10, profile.ConnectTimeoutSeconds + 5)));
                var session = await DbSession.OpenAsync(profile, password, cts.Token);
                _session = session;
                _activeProfile = profile;
                DbIdentifierQuoting.SetProvider(session.Provider);
                _currentDb = session.CurrentDatabase;
                if (string.IsNullOrWhiteSpace(_currentDb) && !string.IsNullOrWhiteSpace(profile.Database))
                    _currentDb = profile.Database.Trim();
                _databases.Clear();
                InvalidateRightPanel();
                BuildTree();
                UpdateConnInfo();
                RefreshWorkspace();
                _uiState.LastProfileId = profile.Id;
                SaveUiState();
                SetStatus($"连接成功：{profile.Name} · {session.Provider.ShortName} {session.ServerVersion}", false, true);
                ExpandActiveConnection();
                // 手动连接同样要补齐上次遗留的数据页签（启动时不再自动连接，待恢复队列就一直等着）
                await RestorePendingSessionTabsAsync();
            }
            catch (OperationCanceledException)
            {
                SetStatus("连接超时或被取消", true);
            }
            catch (Exception ex)
            {
                SetStatus("连接失败：" + FirstLine(ex.Message), true, full: ex.Message);
                Alert.ShowError(this, $"连接 {provider.DisplayName} 失败：\n" + ex.Message, "连接失败", ex);
            }
            finally
            {
                _connecting = false;
                _connectingProfileId = null;
                // 成功路径已整树重建；这里兜底把失败/超时节点的"连接中"图标收回成红 X
                UpdateConnectionNodeHeader(profile);
            }
        }

        private async Task DisconnectAsync()
        {
            try { _treeCts?.Cancel(); } catch { }
            CloseAllDataTabs();
            var session = _session;
            _session = null;
            _activeProfile = null;
            _currentDb = null;
            _databases.Clear();
            DbIdentifierQuoting.SetProvider(null);
            InvalidateRightPanel();
            if (session != null)
            {
                try { await session.DisposeAsync(); } catch { }
            }
            BuildTree();
            UpdateConnInfo();
            RefreshWorkspace();
            SetStatus("已断开连接");
        }

        private void ExpandActiveConnection()
        {
            if (_activeProfile == null) return;
            // 连接可能藏在任意层级的分组下，必须按逻辑树递归找
            foreach (var node in EnumerateLogicalTreeItems(treeObjects))
            {
                if (node.Tag is DbNodeTag tag && tag.Kind == DbNodeKind.Connection &&
                    string.Equals(tag.ProfileId, _activeProfile.Id, StringComparison.Ordinal))
                {
                    node.IsExpanded = true;
                    return;
                }
            }
        }

        // ==================== 连接树 ====================

        private IEnumerable<DbConnectionProfile> OrderedProfiles()
            => _profiles.OrderByDescending(p => p.Pinned);

        /// <summary>分组层级构建用的中间节点：分组文件夹 + 直属连接。</summary>
        private sealed class FolderBuilder
        {
            public string Name = "";
            public string Path = "";
            public readonly Dictionary<string, FolderBuilder> Folders = new(StringComparer.OrdinalIgnoreCase);
            public readonly List<DbConnectionProfile> Profiles = new();

            /// <summary>本分组（含各级子分组）下的连接总数，显示在分组名后面。</summary>
            public int Count => Profiles.Count + Folders.Values.Sum(f => f.Count);
        }

        private void BuildTree()
        {
            treeObjects.Items.Clear();
            txtTreeEmpty.Visibility = _profiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            var root = new FolderBuilder();
            foreach (var profile in OrderedProfiles())
            {
                var folder = root;
                foreach (string segment in DbConnectionProfile.GroupSegments(profile.Group))
                {
                    if (!folder.Folders.TryGetValue(segment, out var child))
                    {
                        child = new FolderBuilder
                        {
                            Name = segment,
                            Path = folder.Path.Length == 0 ? segment : folder.Path + ":" + segment
                        };
                        folder.Folders[segment] = child;
                    }
                    folder = child;
                }
                folder.Profiles.Add(profile);
            }

            foreach (var node in BuildFolderLevel(root))
                treeObjects.Items.Add(node);
            ApplyTreeFilter();
        }

        /// <summary>同级里分组在前（按名称排序），连接在后（保持置顶优先的原有顺序）。</summary>
        private IEnumerable<TreeViewItem> BuildFolderLevel(FolderBuilder folder)
        {
            foreach (var child in folder.Folders.Values.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            {
                var node = CreateFolderNode(child.Name, child.Path, child.Count);
                foreach (var sub in BuildFolderLevel(child)) node.Items.Add(sub);
                yield return node;
            }
            foreach (var profile in folder.Profiles)
                yield return CreateConnectionNode(profile);
        }

        private TreeViewItem CreateFolderNode(string name, string path, int count)
        {
            var tag = new DbNodeTag { Kind = DbNodeKind.Folder, Label = name, GroupPath = path };
            var header = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            header.Children.Add(MakeTreeGlyph(TreeGlyph.Folder));
            header.Children.Add(MakeTreeText(name, false, path));
            var counter = MakeTreeText($"（{count}）", muted: true, "该分组下的连接数（含子分组）");
            counter.Margin = new Thickness(4, 0, 0, 0);
            header.Children.Add(counter);

            var item = new TreeViewItem { Header = header, Tag = tag, IsExpanded = !_collapsedFolders.Contains(path) };
            // 分组折叠状态记在字段里：连库/断开/增删连接都会整树重建，不能每次都弹回全展开
            item.Expanded += (_, _) => _collapsedFolders.Remove(path);
            item.Collapsed += (_, _) => _collapsedFolders.Add(path);
            AutomationProperties.SetAutomationId(item, "dbNodeFolder_" + path);
            return item;
        }

        /// <summary>重建连接树并让当前连接重新展开（已连接时避免树变成空壳）。</summary>
        private void RebuildTree()
        {
            BuildTree();
            ExpandActiveConnection();
        }

        /// <summary>节点身份键：重建后据此找回展开状态；计数会变的分组只取标签首词。</summary>
        private static string? TreeNodeKey(DbNodeTag tag)
        {
            switch (tag.Kind)
            {
                case DbNodeKind.Connection: return "c:" + tag.ProfileId;
                case DbNodeKind.Folder: return "F:" + tag.GroupPath;
                case DbNodeKind.Database: return "d:" + tag.Database;
                case DbNodeKind.Group:
                    {
                        string head = (tag.Label ?? "").Split(' ')[0];
                        return "g:" + tag.Database + "/" + tag.Table + "/" + (tag.IsView ? "v" : "t") + "/" + head;
                    }
                case DbNodeKind.Table: return "t:" + tag.Database + "/" + tag.Table;
                case DbNodeKind.QueryGroup: return "q:" + tag.Database;
                case DbNodeKind.QueryFile: return "f:" + tag.Database + "/" + tag.Table;
                default: return null;
            }
        }

        private HashSet<string> CaptureExpandedTreeKeys()
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in EnumerateLogicalTreeItems(treeObjects))
            {
                if (!node.IsExpanded || node.Tag is not DbNodeTag tag) continue;
                if (TreeNodeKey(tag) is string key) keys.Add(key);
            }
            return keys;
        }

        /// <summary>按层级恢复展开状态：先加载子节点再展开，展开事件因已加载直接返回。</summary>
        private async Task RestoreExpandedTreeAsync(IReadOnlyList<TreeViewItem> nodes, HashSet<string> keys)
        {
            foreach (var node in nodes)
            {
                if (node.Tag is not DbNodeTag tag) continue;
                if (TreeNodeKey(tag) is not string key) continue;
                bool wasExpanded = keys.Contains(key);
                // 分组节点没有异步加载，但默认是展开的：重建后要把用户手动收起的分组还原成收起
                if (tag.Kind == DbNodeKind.Folder)
                {
                    node.IsExpanded = wasExpanded;
                    await RestoreExpandedTreeAsync(node.Items.OfType<TreeViewItem>().ToList(), keys);
                    continue;
                }
                if (!wasExpanded) continue;
                switch (tag.Kind)
                {
                    case DbNodeKind.Connection:
                        await EnsureConnectionChildrenAsync(node, tag);
                        break;
                    case DbNodeKind.Database:
                        // 恢复展开不切当前库，避免把用户正在用的库顶掉
                        await EnsureDatabaseChildrenAsync(node, tag, switchDatabase: false);
                        break;
                    case DbNodeKind.Table:
                        await EnsureTableChildrenAsync(node, tag);
                        break;
                }
                node.IsExpanded = true;
                await RestoreExpandedTreeAsync(node.Items.OfType<TreeViewItem>().ToList(), keys);
            }
        }

        /// <summary>重建连接树并恢复重建前的展开状态（连接/库/分组/表/查询组都不收起）。</summary>
        private async Task RebuildTreePreservingExpansionAsync()
        {
            var keys = CaptureExpandedTreeKeys();
            BuildTree();
            await RestoreExpandedTreeAsync(treeObjects.Items.OfType<TreeViewItem>().ToList(), keys);
        }

        private TextBlock MakeTreeText(string text, bool muted = false, string? tooltip = null)
        {
            var tb = new TextBlock { Text = text, Style = (Style)FindResource("DbTreeTextStyle") };
            if (muted) tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            if (!string.IsNullOrEmpty(tooltip)) tb.ToolTip = tooltip;
            return tb;
        }

        /// <summary>带类型标识的节点头：左侧一个小几何标记，右侧文字；只用 Shapes 与主题资源，不依赖图标文件。</summary>
        private UIElement MakeNodeHeader(TreeGlyph glyph, string text, bool muted = false, string? tooltip = null)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            panel.Children.Add(MakeTreeGlyph(glyph));
            panel.Children.Add(MakeTreeText(text, muted, tooltip));
            return panel;
        }

        private static Shape MakeTreeGlyph(TreeGlyph glyph)
        {
            string tone;
            bool hollow = false;
            Shape shape;
            switch (glyph)
            {
                case TreeGlyph.Folder:
                    shape = new Rectangle { Width = 11, Height = 9, RadiusX = 1.5, RadiusY = 1.5 };
                    tone = "Tk.Muted";
                    break;
                case TreeGlyph.Database:
                    shape = new Rectangle { Width = 9, Height = 10, RadiusX = 2, RadiusY = 2 };
                    tone = "Tk.Accent";
                    break;
                case TreeGlyph.Table:
                    shape = new Rectangle { Width = 10, Height = 8 };
                    tone = "Tk.Link";
                    break;
                case TreeGlyph.View:
                    shape = new Ellipse { Width = 10, Height = 10 };
                    tone = "Tk.Link";
                    hollow = true;
                    break;
                case TreeGlyph.PrimaryKey:
                    shape = new Ellipse { Width = 7, Height = 7 };
                    tone = "Tk.Mark";
                    break;
                case TreeGlyph.Index:
                    shape = new Rectangle { Width = 7, Height = 7, LayoutTransform = new RotateTransform(45) };
                    tone = "Tk.Muted";
                    break;
                case TreeGlyph.Query:
                    shape = new Rectangle { Width = 7, Height = 10 };
                    tone = "Tk.Muted";
                    hollow = true;
                    break;
                default:
                    shape = new Ellipse { Width = 6, Height = 6 };
                    tone = "Tk.Muted";
                    break;
            }
            shape.Margin = new Thickness(0, 0, 6, 0);
            shape.VerticalAlignment = VerticalAlignment.Center;
            if (hollow)
            {
                shape.SetResourceReference(Shape.FillProperty, "Tk.Surface");
                shape.SetResourceReference(Shape.StrokeProperty, tone);
                shape.StrokeThickness = 1.5;
            }
            else
            {
                shape.SetResourceReference(Shape.FillProperty, tone);
            }
            return shape;
        }

        private TreeViewItem MakePlaceholderNode()
            => new()
            {
                Header = MakeTreeText("加载中…", muted: true),
                Tag = new DbNodeTag { Kind = DbNodeKind.Message }
            };

        private TreeViewItem MakeMessageNode(string text)
            => new()
            {
                Header = MakeTreeText(text, muted: true),
                Tag = new DbNodeTag { Kind = DbNodeKind.Message }
            };

        private TreeViewItem CreateConnectionNode(DbConnectionProfile profile)
        {
            bool active = _session != null && _activeProfile?.Id == profile.Id;
            var tag = new DbNodeTag
            {
                Kind = DbNodeKind.Connection,
                ProfileId = profile.Id,
                Label = profile.Name
            };
            var item = new TreeViewItem { Header = BuildConnectionHeader(profile, active), Tag = tag };
            tag.Action = () => ToggleConnectionAsync(profile);
            AutomationProperties.SetAutomationId(item, "dbNodeConnection_" + profile.Name);
            item.Items.Add(active ? MakePlaceholderNode() : MakeMessageNode("未连接（双击连接）"));
            item.Expanded += OnTreeItemExpanded;
            item.KeyDown += async (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                await ToggleConnectionAsync(profile);
            };
            return item;
        }

        private UIElement BuildConnectionHeader(DbConnectionProfile profile, bool active)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            header.Children.Add(BuildConnectionStateGlyph(profile, active));
            header.Children.Add(MakeTreeText(profile.Name, false, profile.Remark));
            var endpoint = new TextBlock
            {
                Text = profile.DisplayEndpoint,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            endpoint.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            endpoint.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            endpoint.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            header.Children.Add(endpoint);
            if (profile.ReadOnly)
            {
                var readOnly = MakeTreeText("只读", muted: true, "只读连接：写语句会被会话层拦截");
                readOnly.Margin = new Thickness(6, 0, 0, 0);
                header.Children.Add(readOnly);
            }
            return header;
        }

        /// <summary>
        /// 连接节点前的状态图标：未连接红 X、连接中空心圈、已连接绿块。
        /// 状态只来自会话本身（_session / _activeProfile / _connectingProfileId），与连接配置的标识色无关。
        /// </summary>
        private UIElement BuildConnectionStateGlyph(DbConnectionProfile profile, bool active)
        {
            const double size = 10;
            var margin = new Thickness(0, 0, 6, 0);

            if (active)
            {
                var dot = new Ellipse
                {
                    Width = size,
                    Height = size,
                    Margin = margin,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "已连接"
                };
                dot.SetResourceReference(Shape.FillProperty, "Tk.SuccessFg");
                return dot;
            }

            if (string.Equals(_connectingProfileId, profile.Id, StringComparison.Ordinal))
            {
                var ring = new Ellipse
                {
                    Width = size - 2,
                    Height = size - 2,
                    Margin = margin,
                    VerticalAlignment = VerticalAlignment.Center,
                    StrokeThickness = 1.5,
                    ToolTip = "正在连接…"
                };
                ring.SetResourceReference(Shape.StrokeProperty, "Tk.Muted");
                return ring;
            }

            var cross = new System.Windows.Shapes.Path
            {
                Width = size,
                Height = size,
                Margin = margin,
                VerticalAlignment = VerticalAlignment.Center,
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Data = Geometry.Parse("M1.5,1.5 L8.5,8.5 M8.5,1.5 L1.5,8.5"),
                ToolTip = "未连接（双击连接）"
            };
            cross.SetResourceReference(Shape.StrokeProperty, "Tk.DangerFg");
            return cross;
        }

        private void UpdateConnectionNodeHeader(DbConnectionProfile profile)
        {
            foreach (var node in EnumerateLogicalTreeItems(treeObjects))
            {
                if (node.Tag is not DbNodeTag tag || tag.Kind != DbNodeKind.Connection) continue;
                if (!string.Equals(tag.ProfileId, profile.Id, StringComparison.Ordinal)) continue;
                bool active = _session != null && _activeProfile?.Id == profile.Id;
                node.Header = BuildConnectionHeader(profile, active);
                tag.Label = profile.Name;
                AutomationProperties.SetAutomationId(node, "dbNodeConnection_" + profile.Name);
            }
        }

        private TreeViewItem CreateDatabaseNode(string database)
        {
            var tag = new DbNodeTag { Kind = DbNodeKind.Database, Database = database, Label = database };
            var item = new TreeViewItem
            {
                Header = MakeNodeHeader(TreeGlyph.Database, database, false,
                    "双击或回车切换当前数据库，并在中间打开表/视图清单；展开查看表/视图与已保存查询"),
                Tag = tag
            };
            AutomationProperties.SetAutomationId(item, "dbNodeDatabase_" + database);
            tag.Action = () => ShowDatabaseTablesAsync(database);
            tag.ExpanderTriggers = true;
            item.Items.Add(MakePlaceholderNode());
            item.Expanded += OnTreeItemExpanded;
            item.KeyDown += async (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                await ShowDatabaseTablesAsync(database);
            };
            return item;
        }

        private TreeViewItem CreateGroupNode(string text, string database, string table = "", bool isView = false)
        {
            var tag = new DbNodeTag
            {
                Kind = DbNodeKind.Group,
                Database = database,
                Table = table,
                IsView = isView,
                Label = text
            };
            return new TreeViewItem { Header = MakeTreeText(text, muted: true), Tag = tag };
        }

        private TreeViewItem CreateTableNode(string database, DbTableInfo table)
        {
            var tag = new DbNodeTag
            {
                Kind = DbNodeKind.Table,
                Database = database,
                Table = table.Name,
                IsView = table.IsView,
                Label = table.Name
            };
            string tip = table.IsView ? "视图（双击打开数据）" : "表（双击打开数据）";
            if (!string.IsNullOrEmpty(table.Engine)) tip += "\n引擎：" + table.Engine;
            if (!table.IsView) tip += $"\n估算行数：{table.RowsEstimate:N0}";
            if (!string.IsNullOrEmpty(table.Comment)) tip += "\n注释：" + table.Comment;
            var item = new TreeViewItem
            {
                Header = MakeNodeHeader(table.IsView ? TreeGlyph.View : TreeGlyph.Table, table.Name, false, tip),
                Tag = tag
            };
            tag.Action = () => OpenTableTabAsync(database, table.Name, table.IsView);
            tag.ExpanderTriggers = true;
            AutomationProperties.SetAutomationId(item, "dbNodeTable_" + table.Name);
            item.Items.Add(MakePlaceholderNode());
            item.Expanded += OnTreeItemExpanded;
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
                Column = column.Name,
                Label = column.Name
            };
            string flags = "";
            if (column.IsPrimaryKey) flags += "  [PK]";
            if (!column.AllowNull) flags += "  NOT NULL";
            if (column.IsAutoIncrement) flags += "  AUTO_INCREMENT";
            string headerText = $"{column.Name}  :  {column.ColumnType}{flags}";
            string? tip = null;
            if (!string.IsNullOrEmpty(column.Comment)) tip = "注释：" + column.Comment;
            if (!string.IsNullOrEmpty(column.DefaultValue))
                tip = (tip == null ? "" : tip + "\n") + "默认值：" + column.DefaultValue;
            return new TreeViewItem
            {
                Header = MakeNodeHeader(column.IsPrimaryKey ? TreeGlyph.PrimaryKey : TreeGlyph.Column,
                    headerText, false, tip),
                Tag = tag
            };
        }

        private TreeViewItem CreateIndexNode(string database, string table, DbIndexInfo index)
        {
            var tag = new DbNodeTag
            {
                Kind = DbNodeKind.Index,
                Database = database,
                Table = table,
                Label = index.Name
            };
            string flags = index.Primary ? "  [PRIMARY]" : (index.Unique ? "  [UNIQUE]" : "");
            string text = $"{index.Name}  ({index.ColumnsText}){flags}";
            string tip = string.IsNullOrEmpty(index.IndexType) ? null : "类型：" + index.IndexType;
            return new TreeViewItem { Header = MakeNodeHeader(TreeGlyph.Index, text, false, tip), Tag = tag };
        }

        /// <summary>「查询 N」分组：列出 .wxd-work\db-sql\连接名\库名\ 下保存过的 SQL 文件。</summary>
        private TreeViewItem CreateQueryGroupNode(string database)
        {
            var tag = new DbNodeTag { Kind = DbNodeKind.QueryGroup, Database = database, Label = "查询" };
            var item = new TreeViewItem { Header = MakeTreeText("查询 0", muted: true), Tag = tag };
            item.Expanded += (_, _) => FillQueryGroup(item, tag);
            FillQueryGroup(item, tag);
            return item;
        }

        private void FillQueryGroup(TreeViewItem item, DbNodeTag tag)
        {
            var files = DbSqlTabView.SavedSqlFiles(_activeProfile?.Name, tag.Database);
            item.Header = MakeTreeText($"查询 {files.Count}", muted: true);
            item.Items.Clear();
            if (files.Count == 0)
            {
                item.Items.Add(MakeMessageNode("（在查询页签保存 SQL 后会出现在这里）"));
                return;
            }
            foreach (string path in files) item.Items.Add(CreateQueryFileNode(tag.Database, path));
        }

        private TreeViewItem CreateQueryFileNode(string database, string path)
        {
            string name = System.IO.Path.GetFileName(path);
            var tag = new DbNodeTag
            {
                Kind = DbNodeKind.QueryFile,
                Database = database,
                Table = path,
                Label = name
            };
            DateTime modified = DateTime.MinValue;
            try { modified = File.GetLastWriteTime(path); } catch { }
            string tip = path + (modified > DateTime.MinValue
                ? "\n修改时间：" + modified.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                : "") + "\n双击在查询页签打开";
            var item = new TreeViewItem { Header = MakeNodeHeader(TreeGlyph.Query, name, false, tip), Tag = tag };
            tag.Action = () => OpenQueryFileTabAsync(path);
            tag.ExpanderTriggers = true;
            AutomationProperties.SetAutomationId(item, "dbNodeQuery_" + name);
            item.KeyDown += async (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                await OpenQueryFileTabAsync(path);
            };
            return item;
        }

        /// <summary>打开保存过的 SQL 文件：已有页签就切过去，否则新开页签载入。</summary>
        private Task OpenQueryFileTabAsync(string path)
        {
            foreach (var obj in tabsMain.Items)
            {
                if (obj is not TabItem tab) continue;
                if (tab.Content is DbSqlTabView sql && string.Equals(sql.FilePath, path, StringComparison.OrdinalIgnoreCase))
                {
                    tabsMain.SelectedItem = tab;
                    SetStatus("已切到页签 " + System.IO.Path.GetFileName(path), false, true);
                    return Task.CompletedTask;
                }
            }
            var view = OpenSqlTab();
            if (!view.LoadFile(path, out string error))
            {
                SetStatus("打开失败：" + error, true, full: error);
                return Task.CompletedTask;
            }
            _lastSqlFile = path;
            SetStatus("已打开 " + path, false, true);
            return Task.CompletedTask;
        }

        /// <summary>保存/打开 SQL 后刷新树里的「查询」分组，让新文件立刻出现。</summary>
        private void RefreshQueryGroups()
        {
            bool changed = false;
            foreach (var item in EnumerateLogicalTreeItems(treeObjects).ToList())
            {
                if (item.Tag is not DbNodeTag tag || tag.Kind != DbNodeKind.QueryGroup) continue;
                FillQueryGroup(item, tag);
                changed = true;
            }
            if (changed) ApplyTreeFilter();
        }

        /// <summary>
        /// 双击整行都算数：表头文字、展开箭头、以及文字右侧的空白都按所在行解析。
        /// 库/表节点连展开箭头一起吞掉第二次点击（节点只展开一次）；连接节点不认箭头，避免误连/误断。
        /// </summary>
        private async void OnTreePreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var position = e.GetPosition(treeObjects);
            // 单击先记下拖动起点；只有连接节点可拖（分组整棵拖动暂不支持）
            _dragStart = position;
            _dragSource = e.ClickCount == 1 ? (FindNodeAt(position) ?? FindRowAt(position)) : null;
            if (e.ClickCount != 2) return;
            var direct = FindNodeAt(position);
            var item = direct ?? FindRowAt(position);
            if (item?.Tag is not DbNodeTag tag || tag.Action == null) return;
            if (direct != null && !tag.ExpanderTriggers &&
                IsInsideExpander(e.OriginalSource as DependencyObject, item)) return;
            e.Handled = true;
            try { await tag.Action(); }
            catch (Exception ex) { SetStatus("操作失败：" + FirstLine(ex.Message), true, full: ex.Message); }
        }

        // ==================== 拖动改归属分组 ====================

        private const string ConnectionDragFormat = "wxd.db.connection";
        private Point _dragStart;
        private TreeViewItem? _dragSource;
        private string? _dragHint;

        private void OnTreePreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_dragSource == null) return;
            if (e.LeftButton != MouseButtonState.Pressed) { _dragSource = null; return; }
            if (_dragSource.Tag is not DbNodeTag tag || tag.Kind != DbNodeKind.Connection)
            {
                _dragSource = null;
                return;
            }
            Point now = e.GetPosition(treeObjects);
            if (Math.Abs(now.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(now.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

            var source = _dragSource;
            _dragSource = null;
            if (FindProfile(tag.ProfileId) == null) return;
            _dragHint = null;
            DragDrop.DoDragDrop(treeObjects, new DataObject(ConnectionDragFormat, tag.ProfileId), DragDropEffects.Move);
        }

        private void OnTreeDragOver(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (!e.Data.GetDataPresent(ConnectionDragFormat))
            {
                e.Effects = DragDropEffects.None;
                return;
            }
            string group = ResolveDropGroup(e.GetPosition(treeObjects));
            e.Effects = DragDropEffects.Move;
            // 拖动过程中只在目标分组变化时刷状态栏，避免每帧重排文字
            string hint = group.Length == 0 ? "松开鼠标：移出分组（放到根目录）" : "松开鼠标：移动到分组 " + group;
            if (!string.Equals(hint, _dragHint, StringComparison.Ordinal))
            {
                _dragHint = hint;
                SetStatus(hint);
            }
        }

        private async void OnTreeDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            _dragHint = null;
            if (!e.Data.GetDataPresent(ConnectionDragFormat)) return;
            if (e.Data.GetData(ConnectionDragFormat) is not string id) return;
            var profile = FindProfile(id);
            if (profile == null) return;
            await MoveProfileToGroupAsync(profile, ResolveDropGroup(e.GetPosition(treeObjects)));
        }

        /// <summary>改连接的归属分组并落盘；分组不变时只提示，不重建树。</summary>
        private async Task MoveProfileToGroupAsync(DbConnectionProfile profile, string group)
        {
            group = DbConnectionProfile.NormalizeGroup(group);
            if (string.Equals(group, DbConnectionProfile.NormalizeGroup(profile.Group), StringComparison.Ordinal))
            {
                SetStatus(group.Length == 0 ? $"连接已在根目录：{profile.Name}" : $"连接已在分组 {group}：{profile.Name}");
                return;
            }
            string before = DbConnectionProfile.NormalizeGroup(profile.Group);
            profile.Group = group;
            if (!SaveProfiles())
            {
                profile.Group = before;
                return;
            }
            await RebuildTreePreservingExpansionAsync();
            SetStatus(group.Length == 0
                ? $"已移出分组：{profile.Name}"
                : $"已移动到分组 {group}：{profile.Name}", false, true);
        }

        /// <summary>重命名某一层分组：改的是这一层的名字，子分组与连接整体跟着走。</summary>
        private async Task RenameGroupAsync(string path)
        {
            string normalized = DbConnectionProfile.NormalizeGroup(path);
            if (normalized.Length == 0) return;
            string[] segments = normalized.Split(':');
            string name = segments[^1];
            string? input = InputDialog.Prompt(this, "重命名分组", $"把分组“{name}”改成（只填这一层的名字，不要带 :）：", name);
            if (input == null) return;
            string newName = input.Trim();
            if (newName.Length == 0 || newName.Contains(':') || newName.Contains('：'))
            {
                SetStatus("分组名不能为空，也不能包含冒号；要建子分组请在连接的分组里填 父:子", true);
                return;
            }
            if (string.Equals(newName, name, StringComparison.Ordinal)) return;

            string prefix = normalized + ":";
            int changed = 0;
            foreach (var profile in _profiles)
            {
                string group = DbConnectionProfile.NormalizeGroup(profile.Group);
                if (group.Length == 0) continue;
                if (!string.Equals(group, normalized, StringComparison.OrdinalIgnoreCase) &&
                    !group.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                profile.Group = newName + group.Substring(normalized.Length);
                changed++;
            }
            if (changed == 0)
            {
                SetStatus("该分组下没有连接，无需重命名", true);
                return;
            }
            if (!SaveProfiles()) return;
            await RebuildTreePreservingExpansionAsync();
            SetStatus($"已重命名分组 {normalized} → {newName}（{changed} 个连接）", false, true);
        }

        /// <summary>
        /// 落点解析成目标分组路径：落在分组节点上取该分组，落在连接（含其下库/表）上取那条连接的分组，
        /// 落在空白处取根目录（未分组）。返回规整后的路径，空串表示未分组。
        /// </summary>
        private string ResolveDropGroup(Point position)
        {
            TreeViewItem? item = FindNodeAt(position) ?? FindRowAt(position);
            while (item != null)
            {
                if (item.Tag is DbNodeTag tag)
                {
                    if (tag.Kind == DbNodeKind.Folder) return DbConnectionProfile.NormalizeGroup(tag.GroupPath);
                    if (tag.Kind == DbNodeKind.Connection)
                        return DbConnectionProfile.NormalizeGroup(FindProfile(tag.ProfileId)?.Group);
                }
                item = ParentTreeItem(item);
            }
            return "";
        }

        private static TreeViewItem? ParentTreeItem(TreeViewItem item)
            => ItemsControl.ItemsControlFromItemContainer(item) as TreeViewItem;

        private static bool IsInsideExpander(DependencyObject? source, TreeViewItem item)
        {
            while (source != null && !ReferenceEquals(source, item))
            {
                if (source is ToggleButton) return true;
                source = ParentOf(source);
            }
            return false;
        }

        private static DependencyObject? ParentOf(DependencyObject source)
        {
            if (source is Visual or System.Windows.Media.Media3D.Visual3D)
            {
                var parent = VisualTreeHelper.GetParent(source);
                if (parent != null) return parent;
            }
            return source is FrameworkElement fe ? fe.Parent : (source as FrameworkContentElement)?.Parent;
        }

        /// <summary>点在节点右侧空白处时命中测试拿不到节点，改按行的矩形找最里层的那一行。</summary>
        private TreeViewItem? FindRowAt(Point position)
        {
            TreeViewItem? best = null;
            double bestArea = double.MaxValue;
            foreach (var item in EnumerateTreeItems(treeObjects))
            {
                if (!item.IsVisible || item.ActualWidth <= 0 || item.ActualHeight <= 0) continue;
                Point origin;
                try { origin = item.TransformToAncestor(treeObjects).Transform(new Point(0, 0)); }
                catch { continue; }
                var rect = new Rect(origin, new Size(item.ActualWidth, item.ActualHeight));
                if (!rect.Contains(position)) continue;
                double area = rect.Width * rect.Height;
                if (area >= bestArea) continue;
                bestArea = area;
                best = item;
            }
            return best;
        }

        private static IEnumerable<TreeViewItem> EnumerateTreeItems(DependencyObject root)
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is TreeViewItem item) yield return item;
                foreach (var sub in EnumerateTreeItems(child)) yield return sub;
            }
        }

        // 按逻辑 Items 遍历，不受 TreeView 虚拟化影响，能找到未进入可视树但已创建的表节点。
        private static IEnumerable<TreeViewItem> EnumerateLogicalTreeItems(ItemsControl root)
        {
            foreach (object obj in root.Items)
            {
                if (obj is not TreeViewItem item) continue;
                yield return item;
                foreach (var sub in EnumerateLogicalTreeItems(item)) yield return sub;
            }
        }

        private async void OnTreeItemExpanded(object sender, RoutedEventArgs e)
        {
            if (sender is not TreeViewItem item || item.Tag is not DbNodeTag tag) return;
            switch (tag.Kind)
            {
                case DbNodeKind.Connection:
                    await EnsureConnectionChildrenAsync(item, tag);
                    break;
                case DbNodeKind.Database:
                    await EnsureDatabaseChildrenAsync(item, tag);
                    break;
                case DbNodeKind.Table:
                    await EnsureTableChildrenAsync(item, tag);
                    break;
            }
        }

        private CancellationToken CurrentTreeToken()
        {
            try { return _treeCts?.Token ?? CancellationToken.None; }
            catch { return CancellationToken.None; }
        }

        private async Task EnsureConnectionChildrenAsync(TreeViewItem item, DbNodeTag tag)
        {
            if (tag.Loading || tag.Loaded) return;
            var session = _session;
            if (session == null || _activeProfile?.Id != tag.ProfileId)
            {
                item.Items.Clear();
                item.Items.Add(MakeMessageNode("未连接（双击连接）"));
                return;
            }
            tag.Loading = true;
            item.Items.Clear();
            item.Items.Add(MakePlaceholderNode());
            var ct = CurrentTreeToken();
            try
            {
                var dbs = await _gate.RunAsync(c => session.GetDatabasesAsync(c), ct);
                if (!ReferenceEquals(_session, session) || ct.IsCancellationRequested) return;
                _databases.Clear();
                _databases.AddRange(dbs);
                item.Items.Clear();
                if (dbs.Count == 0)
                {
                    item.Items.Add(MakeMessageNode("（无可用数据库）"));
                }
                else
                {
                    foreach (string db in dbs)
                        item.Items.Add(CreateDatabaseNode(db));
                }
                tag.Loaded = true;
                RefreshWorkspace();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!ReferenceEquals(_session, session)) return;
                item.Items.Clear();
                item.Items.Add(MakeMessageNode("加载失败：" + FirstLine(ex.Message)));
                SetStatus("加载数据库列表失败：" + FirstLine(ex.Message), true, full: ex.Message);
            }
            finally
            {
                tag.Loading = false;
                ApplyTreeFilter();
            }
        }

        private async Task EnsureDatabaseChildrenAsync(TreeViewItem item, DbNodeTag tag, bool switchDatabase = true)
        {
            if (tag.Loading || tag.Loaded) return;
            var session = _session;
            if (session == null)
            {
                item.Items.Clear();
                item.Items.Add(MakeMessageNode("未连接"));
                return;
            }
            // 展开库时顺带切到该库，避免随后执行未带 USE 的 SQL 报 No database selected
            if (switchDatabase) await SelectDatabaseAsync(tag.Database);
            if (!ReferenceEquals(_session, session)) return;
            tag.Loading = true;
            item.Items.Clear();
            item.Items.Add(MakePlaceholderNode());
            var ct = CurrentTreeToken();
            try
            {
                var tables = await _gate.RunAsync(c => session.GetTablesAsync(tag.Database, c), ct);
                if (!ReferenceEquals(_session, session) || ct.IsCancellationRequested) return;
                item.Items.Clear();
                var bases = tables.Where(t => !t.IsView).ToList();
                var views = tables.Where(t => t.IsView).ToList();
                if (bases.Count > 0)
                {
                    var group = CreateGroupNode($"表 {bases.Count}", tag.Database);
                    foreach (var t in bases) group.Items.Add(CreateTableNode(tag.Database, t));
                    item.Items.Add(group);
                }
                if (views.Count > 0)
                {
                    var group = CreateGroupNode($"视图 {views.Count}", tag.Database, isView: true);
                    foreach (var t in views) group.Items.Add(CreateTableNode(tag.Database, t));
                    item.Items.Add(group);
                }
                if (tables.Count == 0) item.Items.Add(MakeMessageNode("（无表）"));
                item.Items.Add(CreateQueryGroupNode(tag.Database));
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
                ApplyTreeFilter();
            }
        }

        private async Task EnsureTableChildrenAsync(TreeViewItem item, DbNodeTag tag)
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
                var columns = await _gate.RunAsync(c => session.GetColumnsAsync(tag.Database, tag.Table, c), ct);
                if (!ReferenceEquals(_session, session) || ct.IsCancellationRequested) return;
                var indexes = await _gate.RunAsync(c => session.GetIndexesAsync(tag.Database, tag.Table, c), ct);
                if (!ReferenceEquals(_session, session) || ct.IsCancellationRequested) return;
                item.Items.Clear();
                if (columns.Count > 0)
                {
                    var group = CreateGroupNode($"字段 {columns.Count}", tag.Database, tag.Table);
                    foreach (var c in columns) group.Items.Add(CreateColumnNode(tag.Database, tag.Table, c));
                    item.Items.Add(group);
                }
                if (indexes.Count > 0)
                {
                    var group = CreateGroupNode($"索引 {indexes.Count}", tag.Database, tag.Table);
                    foreach (var ix in indexes) group.Items.Add(CreateIndexNode(tag.Database, tag.Table, ix));
                    item.Items.Add(group);
                }
                if (columns.Count == 0 && indexes.Count == 0) item.Items.Add(MakeMessageNode("（无字段）"));
                tag.Loaded = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!ReferenceEquals(_session, session)) return;
                item.Items.Clear();
                item.Items.Add(MakeMessageNode("加载失败：" + FirstLine(ex.Message)));
                SetStatus($"加载 {tag.Table} 的结构失败：" + FirstLine(ex.Message), true, full: ex.Message);
            }
            finally
            {
                tag.Loading = false;
                ApplyTreeFilter();
            }
        }

        private void OnTreeSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (_session == null) return;
            if (e.NewValue is TreeViewItem item && item.Tag is DbNodeTag tag &&
                tag.Kind == DbNodeKind.Database && !string.IsNullOrEmpty(tag.Database))
            {
                _ = SelectDatabaseAsync(tag.Database);
            }
        }

        private void ApplyTreeFilter()
        {
            string text = (_treeSearch.Edit.Text ?? "").Trim();
            bool filtering = text.Length > 0;
            foreach (var root in treeObjects.Items.OfType<TreeViewItem>())
                ApplyFilterToNode(root, text, filtering);
        }

        private static bool ApplyFilterToNode(TreeViewItem item, string text, bool filtering)
        {
            string label = item.Tag is DbNodeTag tag ? tag.Label : "";
            bool selfMatch = !filtering || label.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
            bool childMatch = false;
            foreach (var child in item.Items.OfType<TreeViewItem>())
                if (ApplyFilterToNode(child, text, filtering)) childMatch = true;
            bool visible = !filtering || selfMatch || childMatch;
            item.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (filtering && childMatch && !item.IsExpanded) item.IsExpanded = true;
            return visible;
        }

        private TreeViewItem? FindNodeAt(Point position)
        {
            var hit = treeObjects.InputHitTest(position) as DependencyObject;
            while (hit != null)
            {
                if (hit is TreeViewItem item) return item;
                hit = VisualTreeHelper.GetParent(hit);
            }
            return null;
        }

        private void OnTreeContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var item = FindNodeAt(Mouse.GetPosition(treeObjects));
            if (item == null || item.Tag is not DbNodeTag tag || tag.Kind == DbNodeKind.Message)
            {
                e.Handled = true;
                return;
            }
            item.IsSelected = true;
            var menu = new ContextMenu { FontFamily = Theme.Ui, FontSize = Theme.ListSize };
            switch (tag.Kind)
            {
                case DbNodeKind.Connection:
                {
                    var profile = FindProfile(tag.ProfileId);
                    if (profile == null) { e.Handled = true; return; }
                    var activeSession = _session;
                    bool active = activeSession != null && _activeProfile?.Id == profile.Id;
                    menu.Items.Add(ActionItem(active ? "断开" : "连接", () => _ = ToggleConnectionAsync(profile)));
                    menu.Items.Add(ActionItem("刷新", () => _ = RefreshConnectionAsync(profile)));
                    menu.Items.Add(ActionItem("新建查询", NewSqlTab));
                    if (active && activeSession!.SupportsCreateNamespace)
                        menu.Items.Add(ActionItem("新建数据库…", () => _ = CreateDatabaseAsync()));
                    if (active && activeSession!.SupportsProcessList)
                        menu.Items.Add(ActionItem("会话与进程列表", ShowProcessList));
                    if (active && activeSession!.SupportsUsers)
                        menu.Items.Add(ActionItem("用户与权限…", () => _ = ShowUsersAsync()));
                    if (active && activeSession!.SupportsBackup)
                        menu.Items.Add(ActionItem("备份历史与恢复…", () => _ = ShowBackupsAsync()));
                    menu.Items.Add(new Separator());
                    menu.Items.Add(ActionItem("编辑连接…", () => EditConnection(profile)));
                    menu.Items.Add(ActionItem("删除连接…", () => DeleteConnection(profile)));
                    menu.Items.Add(ActionItem(profile.Pinned ? "取消置顶" : "置顶", () => TogglePin(profile)));
                    if (DbConnectionProfile.NormalizeGroup(profile.Group).Length > 0)
                        menu.Items.Add(ActionItem("移出分组", () => _ = MoveProfileToGroupAsync(profile, "")));
                    break;
                }
                case DbNodeKind.Folder:
                {
                    menu.Items.Add(ActionItem("在此分组新建连接…", () => NewConnection(tag.GroupPath)));
                    menu.Items.Add(ActionItem("重命名分组…", () => _ = RenameGroupAsync(tag.GroupPath)));
                    menu.Items.Add(new Separator());
                    menu.Items.Add(ActionItem("复制分组路径", () => CopyText(tag.GroupPath)));
                    break;
                }
                case DbNodeKind.Database:
                {
                    var dbSession = _session;
                    bool canSql = dbSession != null && dbSession.SupportsSql;
                    menu.Items.Add(ActionItem("设为当前库", () => _ = SelectDatabaseAsync(tag.Database)));
                    menu.Items.Add(ActionItem("显示建库 DDL", () => _ = ShowDatabaseDdlAsync(tag.Database)));
                    menu.Items.Add(ActionItem("复制库名", () => CopyText(tag.Database)));
                    if (canSql)
                    {
                        menu.Items.Add(new Separator());
                        menu.Items.Add(ActionItem("新建表…", () => _ = NewObjectTemplateAsync(tag.Database, isView: false)));
                        menu.Items.Add(ActionItem("新建视图…", () => _ = NewObjectTemplateAsync(tag.Database, isView: true)));
                    }
                    menu.Items.Add(ActionItem("新建查询", () => _ = NewQueryForDatabaseAsync(tag.Database)));
                    if (dbSession != null && dbSession.SupportsQueryBuilder)
                        menu.Items.Add(ActionItem("查询构建器…", () => ShowQueryBuilder(tag.Database)));
                    if (canSql)
                        menu.Items.Add(ActionItem("执行 SQL 文件…", () => _ = ExecuteSqlFileAsync(tag.Database)));
                    if (dbSession != null && dbSession.SupportsOpsObjects)
                    {
                        menu.Items.Add(new Separator());
                        menu.Items.Add(BuildOpsMenu(tag.Database));
                    }
                    if (dbSession != null && dbSession.SupportsDump)
                    {
                        menu.Items.Add(new Separator());
                        menu.Items.Add(ActionItem("导出数据库…", () => _ = ExportDatabaseAsync(tag.Database)));
                    }
                    if (dbSession != null && (dbSession.SupportsCharsetOptions || dbSession.SupportsDropNamespace))
                    {
                        menu.Items.Add(new Separator());
                        if (dbSession.SupportsCharsetOptions)
                            menu.Items.Add(ActionItem("编辑数据库…", () => _ = EditDatabaseAsync(tag.Database)));
                        if (dbSession.SupportsDropNamespace)
                            menu.Items.Add(ActionItem("删除数据库…", () => _ = DropDatabaseAsync(tag.Database)));
                    }
                    menu.Items.Add(new Separator());
                    menu.Items.Add(ActionItem("刷新", () => ReloadNode(item, tag)));
                    break;
                }
                case DbNodeKind.Group:
                    menu.Items.Add(ActionItem("刷新", () => ReloadNode(item, tag)));
                    break;
                case DbNodeKind.Table:
                {
                    var tableSession = _session;
                    menu.Items.Add(ActionItem("打开数据",
                        () => _ = OpenTableTabAsync(tag.Database, tag.Table, tag.IsView)));
                    if (!tag.IsView && tableSession != null && tableSession.SupportsTableDesign)
                        menu.Items.Add(ActionItem("设计表…", () => _ = OpenTableStructureAsync(tag.Database, tag.Table)));
                    menu.Items.Add(ActionItem(tag.IsView ? "查看视图 DDL" : "查看建表 DDL",
                        () => _ = ShowTableDdlAsync(tag.Database, tag.Table, tag.IsView)));
                    if (tag.IsView && tableSession != null && tableSession.SupportsViewSourceEdit)
                        menu.Items.Add(ActionItem("编辑视图源码…",
                            () => _ = EditViewSourceAsync(tag.Database, tag.Table)));
                    if (tableSession != null && tableSession.SupportsSql)
                        menu.Items.Add(BuildStatementMenu(tag.Database, tag.Table, tag.IsView));
                    if (tableSession != null && tableSession.SupportsQueryBuilder)
                        menu.Items.Add(ActionItem("用查询构建器打开…", () => ShowQueryBuilder(tag.Database, tag.Table)));
                    if (tableSession != null && tableSession.SupportsDump)
                    {
                        menu.Items.Add(new Separator());
                        menu.Items.Add(ActionItem("导出表结构…",
                            () => _ = ExportTableAsync(tag.Database, tag.Table, tag.IsView, DbDumpContent.Structure)));
                        menu.Items.Add(ActionItem("导出表结构和数据…",
                            () => _ = ExportTableAsync(tag.Database, tag.Table, tag.IsView, DbDumpContent.StructureAndData)));
                    }
                    if (!tag.IsView && tableSession != null && tableSession.SupportsImport)
                        menu.Items.Add(ActionItem("导入数据（CSV / Excel）…",
                            () => _ = ImportTableDataAsync(tag.Database, tag.Table)));
                    menu.Items.Add(new Separator());
                    menu.Items.Add(ActionItem("复制表名", () => CopyText(tag.Table)));
                    menu.Items.Add(ActionItem("复制全限定名", () => CopyText(
                        DbValueFormatter.QuoteIdentifier(tag.Database) + "." +
                        DbValueFormatter.QuoteIdentifier(tag.Table))));
                    if (!tag.IsView && tableSession != null && tableSession.SupportsTableEditing)
                    {
                        menu.Items.Add(new Separator());
                        menu.Items.Add(ActionItem("复制表…", () => _ = CopyTableAsync(tag.Database, tag.Table)));
                        menu.Items.Add(ActionItem("重命名表…", () => _ = RenameTableAsync(tag.Database, tag.Table)));
                        menu.Items.Add(ActionItem("清空表…", () => _ = TruncateTableAsync(tag.Database, tag.Table)));
                    }
                    if (tableSession != null && tableSession.SupportsTableEditing)
                        menu.Items.Add(ActionItem(tag.IsView ? "删除视图…" : "删除表…",
                            () => _ = DropTableAsync(tag.Database, tag.Table, tag.IsView)));
                    menu.Items.Add(new Separator());
                    menu.Items.Add(ActionItem("刷新", () => ReloadNode(item, tag)));
                    break;
                }
                case DbNodeKind.Column:
                    menu.Items.Add(ActionItem("复制列名", () => CopyText(tag.Column)));
                    break;
                case DbNodeKind.Index:
                    menu.Items.Add(ActionItem("复制索引名", () => CopyText(tag.Label)));
                    break;
                default:
                    e.Handled = true;
                    return;
            }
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

        /// <summary>库右键的「运维对象」子菜单：触发器 / 存储过程 / 函数 / 事件，支持查看、编辑、新建与删除。</summary>
        private MenuItem BuildOpsMenu(string database)
        {
            var root = new MenuItem { Header = "运维对象" };
            foreach (DbOpsKind kind in new[] { DbOpsKind.Trigger, DbOpsKind.Procedure, DbOpsKind.Function, DbOpsKind.Event })
            {
                DbOpsKind captured = kind;
                root.Items.Add(ActionItem(DbOpsCatalog.Label(kind) + "…",
                    () => ShowOpsDialog(database, captured)));
            }
            return root;
        }

        private void ShowOpsDialog(string database, DbOpsKind kind)
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            if (!session.SupportsOpsObjects)
            {
                SetStatus("当前数据库类型不支持运维对象（触发器 / 存储过程 / 函数 / 事件）管理", true);
                return;
            }
            DbOpsDialog.Show(this, session, _gate, database, sql =>
            {
                var view = OpenSqlTab();
                view.SetSql(sql);
                view.FocusEditor();
                SetStatus("已把对象定义送进新的 SQL 页签，改完自行执行", false, true);
            }, kind);
            SetStatus($"已关闭 {database} 的{DbOpsCatalog.Label(kind)}管理", false, true);
        }

        /// <summary>编辑视图源码：读 SHOW CREATE VIEW，转为 CREATE OR REPLACE VIEW 送进新的 SQL 页签，执行即生效。</summary>
        private async Task EditViewSourceAsync(string database, string table)
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            if (!session.SupportsViewSourceEdit)
            {
                SetStatus("当前数据库类型不支持在界面里编辑视图源码", true);
                return;
            }
            try
            {
                string ddl = await _gate.RunAsync(c => session.GetTableDdlAsync(database, table, true, c), CancellationToken.None);
                if (!ReferenceEquals(_session, session)) return;
                string? sql = DbOpsCatalog.ToCreateOrReplaceView(ddl);
                if (string.IsNullOrEmpty(sql))
                {
                    SetStatus("未能读取视图定义：" + table, true);
                    return;
                }
                await SelectDatabaseAsync(database);
                if (!ReferenceEquals(_session, session)) return;
                var view = OpenSqlTab();
                view.SetSql("USE " + DbValueFormatter.QuoteIdentifier(database) + ";\n" + sql + ";");
                view.FocusEditor();
                SetStatus("已载入视图源码（CREATE OR REPLACE VIEW），修改后点“执行”生效", false, true);
            }
            catch (Exception ex)
            {
                SetStatus("读取视图源码失败：" + FirstLine(ex.Message), true, full: ex.Message);
            }
        }

        /// <summary>服务器级会话/进程列表：打开独立窗口，可筛选并 KILL 查询或连接（需要 PROCESS / 相应权限）。</summary>
        private void ShowProcessList()
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            if (!session.SupportsProcessList)
            {
                SetStatus("当前数据库类型不支持会话与进程列表", true);
                return;
            }
            DbProcessDialog.Show(this, session, _gate);
            SetStatus("已关闭会话与进程列表", false, true);
        }

        /// <summary>用户与权限管理：先读一遍库列表（授权范围的库下拉用），再打开对话框。</summary>
        private async Task ShowUsersAsync()
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            if (!session.SupportsUsers)
            {
                SetStatus("当前数据库类型不支持用户与权限管理", true);
                return;
            }
            List<string> databases;
            try
            {
                databases = await _gate.RunAsync(c => session.GetDatabasesAsync(c), CancellationToken.None);
                if (!ReferenceEquals(_session, session)) return;
            }
            catch
            {
                databases = new List<string>();
            }
            DbUserDialog.Show(this, session, _gate, databases);
            SetStatus("已关闭用户与权限", false, true);
        }

        /// <summary>备份历史与恢复：先读库列表（恢复目标库下拉用），再打开对话框；恢复过的库在关闭后刷新对象树。</summary>
        private async Task ShowBackupsAsync()
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            if (!session.SupportsBackup)
            {
                SetStatus("当前数据库类型不支持备份与恢复", true);
                return;
            }
            List<string> databases;
            try
            {
                databases = await _gate.RunAsync(c => session.GetDatabasesAsync(c), CancellationToken.None);
                if (!ReferenceEquals(_session, session)) return;
            }
            catch
            {
                databases = new List<string>();
            }
            string connectionName = _activeProfile?.Name ?? "";
            IReadOnlyList<string> restored = DbBackupDialog.Show(
                this, session, _gate, connectionName, databases, _currentDb);
            if (!ReferenceEquals(_session, session)) return;
            if (restored.Count > 0)
            {
                InvalidateRightPanel();
                await RebuildTreePreservingExpansionAsync();
                RefreshWorkspace();
                SetStatus("恢复结束，已刷新对象树：" + string.Join("、", restored), false, true);
            }
            else
            {
                SetStatus("已关闭备份历史与恢复", false, true);
            }
        }

        /// <summary>表/视图右键的「生成语句」子菜单：SELECT 走列清单，写操作走占位符，不拼任何真实值。</summary>
        private MenuItem BuildStatementMenu(string database, string table, bool isView)
        {
            var root = new MenuItem { Header = "生成语句" };
            root.Items.Add(ActionItem("SELECT（列清单 + LIMIT）",
                () => _ = GenerateStatementAsync(database, table, DbStatementKind.Select)));
            if (isView) return root;
            root.Items.Add(ActionItem("INSERT（? 占位）",
                () => _ = GenerateStatementAsync(database, table, DbStatementKind.Insert)));
            root.Items.Add(ActionItem("UPDATE（按主键定位）",
                () => _ = GenerateStatementAsync(database, table, DbStatementKind.Update)));
            root.Items.Add(ActionItem("DELETE（按主键定位）",
                () => _ = GenerateStatementAsync(database, table, DbStatementKind.Delete)));
            return root;
        }

        /// <summary>读列元数据 → 生成模板 → 插到当前 SQL 页签光标处；当前不是 SQL 页签就开一个新页签。</summary>
        private async Task GenerateStatementAsync(string database, string table, DbStatementKind kind)
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            List<DbColumnInfo> columns;
            try
            {
                columns = await _gate.RunAsync(c => session.GetColumnsAsync(database, table, c),
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                SetStatus("读取列信息失败：" + FirstLine(ex.Message), true, full: ex.Message);
                return;
            }
            if (!ReferenceEquals(_session, session)) return;

            string sql = DbStatementTemplates.Build(kind, database, table, columns);
            string label = kind switch
            {
                DbStatementKind.Insert => "INSERT",
                DbStatementKind.Update => "UPDATE",
                DbStatementKind.Delete => "DELETE",
                _ => "SELECT"
            };
            if (CurrentTab() is DbSqlTabView current)
            {
                current.InsertSqlAtCaret(sql);
                SetStatus($"已把 {database}.{table} 的 {label} 模板插到光标处（值用 ? 占位）", false, true);
                return;
            }
            var view = OpenSqlTab();
            view.SetSql(sql);
            view.FocusEditor();
            SetStatus($"已生成 {database}.{table} 的 {label} 模板（值用 ? 占位）", false, true);
        }

        /// <summary>查询构建器：选表 / 列生成 SELECT，只填入不执行；initialTable 为从表右键进入时预选的表。</summary>
        private void ShowQueryBuilder(string? database = null, string? initialTable = null)
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            if (!session.SupportsQueryBuilder)
            {
                SetStatus("当前数据库类型不支持查询构建器", true);
                return;
            }
            var result = DbQueryBuilderDialog.Show(this, session, _gate, _databases, database ?? _currentDb, initialTable);
            if (result == null) return;
            if (!ReferenceEquals(_session, session)) return;
            var (sql, newTab) = result.Value;
            if (newTab || CurrentTab() is not DbSqlTabView current)
            {
                var view = OpenSqlTab();
                view.SetSql(sql);
                view.FocusEditor();
            }
            else
            {
                current.InsertSqlAtCaret(sql);
            }
            SetStatus("已填入查询构建器生成的 SQL（未执行）", false, true);
        }

        private void ReloadNode(TreeViewItem item, DbNodeTag tag)
        {
            tag.Loaded = false;
            item.Items.Clear();
            item.Items.Add(MakePlaceholderNode());
            if (item.IsExpanded) item.IsExpanded = false;
            item.IsExpanded = true;
        }

        private void CopyText(string text)
        {
            try
            {
                Clipboard.SetText(text ?? "");
                SetStatus("已复制：" + (text ?? ""));
            }
            catch (Exception ex)
            {
                SetStatus("复制失败：" + ex.Message, true);
            }
        }

        private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = RefreshTreeAsync();

        private async Task RefreshTreeAsync()
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            SetStatus("正在刷新连接树…");
            try { _treeCts?.Cancel(); } catch { }
            try { _treeCts?.Dispose(); } catch { }
            _treeCts = new CancellationTokenSource();
            await RebuildTreePreservingExpansionAsync();
            SetStatus("连接树已刷新", false, true);
            await Task.CompletedTask;
        }

        /// <summary>
        /// 连接节点右键「刷新」：重建连接树并恢复展开状态，重新从服务端拉取库/表清单
        /// （已连接的连接下，别的客户端新建的表/库会在这里出现；未连接时只重绘节点）。
        /// </summary>
        private async Task RefreshConnectionAsync(DbConnectionProfile profile)
        {
            bool active = _session != null && _activeProfile?.Id == profile.Id;
            if (active)
            {
                await RefreshTreeAsync();
                return;
            }
            await RebuildTreePreservingExpansionAsync();
            SetStatus($"已刷新 {profile.Name}", false, true);
        }

        // ==================== 当前库 ====================

        private async Task SelectDatabaseAsync(string database)
        {
            var session = _session;
            if (session == null) return;
            try
            {
                if (!string.Equals(session.CurrentDatabase, database, StringComparison.OrdinalIgnoreCase))
                    await _gate.RunAsync(async ct => { await session.ChangeDatabaseAsync(database, ct); },
                        CancellationToken.None);
                if (!ReferenceEquals(_session, session)) return;
                if (!string.Equals(_currentDb, database, StringComparison.Ordinal))
                {
                    _currentDb = database;
                    UpdateConnInfo();
                    RefreshWorkspace();
                }
            }
            catch (Exception ex)
            {
                SetStatus("切换数据库失败：" + FirstLine(ex.Message), true, full: ex.Message);
            }
        }

        // ==================== DDL / 表结构 / 表管理 ====================

        private Task ShowTableDdlAsync(string database, string table, bool isView)
        {
            if (_session == null)
            {
                SetStatus("请先连接数据库", true);
                return Task.CompletedTask;
            }
            _rightOverride = new RightTarget
            {
                Kind = "table",
                Database = database,
                Table = table,
                IsView = isView
            };
            ShowRightPanel("ddl");
            return Task.CompletedTask;
        }

        private Task ShowDatabaseDdlAsync(string database)
        {
            if (_session == null)
            {
                SetStatus("请先连接数据库", true);
                return Task.CompletedTask;
            }
            _rightOverride = new RightTarget { Kind = "database", Database = database };
            ShowRightPanel("ddl");
            return Task.CompletedTask;
        }

        /// <summary>双击库节点：切到该库，并在右栏列出表/视图及其基础信息。</summary>
        private async Task ShowDatabaseTablesAsync(string database)
        {
            await SelectDatabaseAsync(database);
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            _rightOverride = new RightTarget { Kind = "database", Database = database };
            ShowRightPanel("info");
            OpenDatabaseTab(database, session);
        }

        /// <summary>库对象页签：表与视图的网格清单，同一个库只开一个页签。</summary>
        private void OpenDatabaseTab(string database, DbSession session)
        {
            string key = "db:" + database;
            foreach (var obj in tabsMain.Items)
            {
                if (obj is TabItem existing && string.Equals(existing.Tag as string, key, StringComparison.Ordinal))
                {
                    tabsMain.SelectedItem = existing;
                    return;
                }
            }

            var view = new DbTableListView(this, session, database,
                (table, isView) => _ = OpenTableTabAsync(database, table, isView),
                table => _ = CopyTableAsync(database, table));
            var tab = new TabItem
            {
                Style = (Style)FindResource("TkToolTabItemLeft"),
                Content = view,
                Tag = view.TabKey
            };
            tab.Header = BuildTabHeader(view, tab);
            view.StatusChanged += OnTabStatusChanged;
            tabsMain.Items.Add(tab);
            tabsMain.SelectedItem = tab;
            RefreshStatusBar();
        }

        private async Task OpenTableStructureAsync(string database, string table)
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            if (!session.SupportsTableDesign)
            {
                SetStatus("当前数据库类型不支持可视化表结构设计（可在 SQL 页签用 ALTER TABLE 修改）", true);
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

        /// <summary>
        /// 只重建指定表的字段/索引子树。结构对话框只改列和索引，整棵树重建会丢失其他节点的展开状态。
        /// </summary>
        private async Task ReloadTableSubtreeAsync(string database, string table)
        {
            foreach (var node in EnumerateLogicalTreeItems(treeObjects))
            {
                if (node.Tag is not DbNodeTag tag || tag.Kind != DbNodeKind.Table) continue;
                if (!string.Equals(tag.Database, database, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(tag.Table, table, StringComparison.OrdinalIgnoreCase)) continue;

                bool wasExpanded = node.IsExpanded;
                tag.Loaded = false;
                tag.Loading = false;
                node.Items.Clear();
                node.Items.Add(MakePlaceholderNode());
                if (wasExpanded)
                    await EnsureTableChildrenAsync(node, tag);
                return;
            }
        }

        private async Task RefreshAfterStructureChangeAsync(DbSession session, string database, string table)
        {
            if (!ReferenceEquals(_session, session)) return;
            InvalidateRightPanel();
            ReloadDataTabsForTable(database, table);
            await ReloadTableSubtreeAsync(database, table);
            SetStatus($"表结构已更新：{database}.{table}", false, true);
        }

        /// <summary>复制表：结构走 CREATE TABLE … LIKE，数据走 INSERT … SELECT；中途失败会把建了一半的新表删掉。</summary>
        private async Task CopyTableAsync(string database, string table)
        {
            var session = _session;
            if (session == null) return;
            if (!session.SupportsTableEditing)
            {
                SetStatus("当前数据库类型不支持复制表", true);
                return;
            }
            string? input = InputDialog.Prompt(this, "复制表",
                $"把表 {database}.{table} 复制为（结构 + 数据）：", table + "_bak");
            if (input == null) return;
            string newName = input.Trim();
            if (newName.Length == 0) return;
            if (newName.Length > 64)
            {
                SetStatus("表名过长（最多 64 字符）", true);
                return;
            }
            if (string.Equals(newName, table, StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("新表名不能与原表相同", true);
                return;
            }

            var copyStatements = session.BuildCopyTableStatements(database, table, newName);
            string qualifiedNew = DbValueFormatter.QuoteIdentifier(database) + "." +
                                  DbValueFormatter.QuoteIdentifier(newName);
            bool created = false;
            long rows = 0;
            try
            {
                var tables = await _gate.RunAsync(c => session.GetTablesAsync(database, c), CancellationToken.None);
                if (!ReferenceEquals(_session, session)) return;
                if (tables.Any(t => string.Equals(t.Name, newName, StringComparison.OrdinalIgnoreCase)))
                {
                    SetStatus($"表 {newName} 已存在，未复制", true);
                    return;
                }

                SetStatus($"正在复制表：{table} → {newName}…");
                for (int i = 0; i < copyStatements.Count; i++)
                {
                    string statement = copyStatements[i];
                    var exec = await _gate.RunAsync(c => session.ExecuteSqlAsync(statement, 10, c), CancellationToken.None);
                    if (i == 0) created = true;
                    if (i == copyStatements.Count - 1 && exec.Statements.Count > 0)
                        rows = exec.Statements[^1].Result.AffectedRows;
                }
                if (!ReferenceEquals(_session, session)) return;
                await RebuildTreePreservingExpansionAsync();
                await ReloadListTabsForDatabaseAsync(database);
                if (!ReferenceEquals(_session, session)) return;
                SetStatus($"已复制：{database}.{table} → {newName}" + (rows > 0 ? $"（{rows} 行）" : ""), false, true);
            }
            catch (Exception ex)
            {
                if (created)
                {
                    try
                    {
                        string dropSql = session.BuildDropTableSql(database, newName, false);
                        await _gate.RunAsync(c => session.ExecuteSqlAsync(dropSql, 10, c), CancellationToken.None);
                    }
                    catch { }
                }
                SetStatus("复制表失败：" + FirstLine(ex.Message), true, full: ex.Message);
                Alert.ShowError(this, "复制表失败：\n" + ex.Message, "复制表失败", ex);
            }
        }

        private async Task RenameTableAsync(string database, string table)
        {
            var session = _session;
            if (session == null) return;
            if (!session.SupportsTableEditing)
            {
                SetStatus("当前数据库类型不支持重命名表", true);
                return;
            }
            string? input = InputDialog.Prompt(this, "重命名表", $"将表 {database}.{table} 重命名为：", table);
            if (input == null) return;
            string newName = input.Trim();
            if (newName.Length == 0 || string.Equals(newName, table, StringComparison.Ordinal)) return;
            if (newName.Length > 64)
            {
                SetStatus("表名过长（最多 64 字符）", true);
                return;
            }
            string sql = session.BuildRenameTableSql(database, table, newName);
            try
            {
                SetStatus($"正在重命名表：{table} → {newName}…");
                await _gate.RunAsync(c => session.ExecuteSqlAsync(sql, 10, c), CancellationToken.None);
                if (!ReferenceEquals(_session, session)) return;
                CloseDataTabsForTable(database, table);
                SetStatus($"已重命名：{database}.{table} → {newName}", false, true);
                await RebuildTreePreservingExpansionAsync();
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
            if (!session.SupportsTableEditing)
            {
                SetStatus("当前数据库类型不支持清空表", true);
                return;
            }
            if (Alert.ShowConfirm(this, $"确定清空表 {database}.{table} 的全部数据吗？\n此操作不可恢复。",
                    "清空表") != MessageBoxResult.Yes)
                return;
            string sql = session.BuildTruncateTableSql(database, table);
            try
            {
                SetStatus($"正在清空表：{database}.{table}…");
                await _gate.RunAsync(c => session.ExecuteSqlAsync(sql, 10, c), CancellationToken.None);
                if (!ReferenceEquals(_session, session)) return;
                ReloadDataTabsForTable(database, table);
                SetStatus($"已清空表：{database}.{table}", false, true);
            }
            catch (Exception ex)
            {
                SetStatus("清空失败：" + FirstLine(ex.Message), true, full: ex.Message);
                Alert.ShowError(this, "清空表失败：\n" + ex.Message, "清空表失败", ex);
            }
        }

        private async Task DropTableAsync(string database, string table, bool isView)
        {
            var session = _session;
            if (session == null) return;
            if (!session.SupportsTableEditing)
            {
                SetStatus("当前数据库类型不支持删除表/视图", true);
                return;
            }
            string kind = isView ? "视图" : "表";
            string? input = InputDialog.Prompt(this, "删除" + kind,
                $"删除{kind} {database}.{table} 不可恢复。\n请输入{kind}名确认：", "");
            if (input == null)
            {
                SetStatus("已取消删除");
                return;
            }
            if (!string.Equals(input.Trim(), table, StringComparison.Ordinal))
            {
                SetStatus("输入名称不匹配，已取消删除", true);
                return;
            }
            string sql = session.BuildDropTableSql(database, table, isView);
            try
            {
                SetStatus($"正在删除{kind}：{database}.{table}…");
                await _gate.RunAsync(c => session.ExecuteSqlAsync(sql, 10, c), CancellationToken.None);
                if (!ReferenceEquals(_session, session)) return;
                CloseDataTabsForTable(database, table);
                SetStatus($"已删除{kind}：{database}.{table}", false, true);
                await RebuildTreePreservingExpansionAsync();
            }
            catch (Exception ex)
            {
                SetStatus("删除失败：" + FirstLine(ex.Message), true, full: ex.Message);
                Alert.ShowError(this, $"删除{kind}失败：\n" + ex.Message, "删除失败", ex);
            }
        }

        // ==================== 库管理 ====================

        private async Task<(List<DbCharsetInfo> Charsets, List<DbCollationInfo> Collations)?> LoadCharsetOptionsAsync(
            DbSession session)
        {
            try
            {
                SetStatus("正在读取字符集与排序规则…");
                var charsets = await _gate.RunAsync(c => session.GetCharsetsAsync(c), CancellationToken.None);
                var collations = await _gate.RunAsync(c => session.GetCollationsAsync(c), CancellationToken.None);
                if (!ReferenceEquals(_session, session)) return null;
                return (charsets, collations);
            }
            catch (Exception ex)
            {
                SetStatus("读取字符集失败：" + FirstLine(ex.Message), true, full: ex.Message);
                return null;
            }
        }

        private async Task CreateDatabaseAsync()
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            if (!session.SupportsCreateNamespace)
            {
                SetStatus("当前数据库类型不支持新建数据库/模式", true);
                return;
            }
            var options = await LoadCharsetOptionsAsync(session);
            if (options == null) return;

            List<string> existing;
            try
            {
                existing = await _gate.RunAsync(c => session.GetDatabasesAsync(c), CancellationToken.None);
                if (!ReferenceEquals(_session, session)) return;
            }
            catch (Exception ex)
            {
                SetStatus("读取数据库列表失败：" + FirstLine(ex.Message), true, full: ex.Message);
                return;
            }

            var dialog = new DbDatabaseDialog(null, existing, options.Value.Charsets, options.Value.Collations)
            {
                Owner = this
            };
            if (dialog.ShowDialog() != true)
            {
                SetStatus("已取消新建数据库");
                return;
            }

            string sql = session.BuildCreateDatabaseSql(dialog.Name, dialog.Charset, dialog.Collation);
            try
            {
                SetStatus($"正在新建数据库：{dialog.Name}…");
                await _gate.RunAsync(c => session.ExecuteSqlAsync(sql, 10, c), CancellationToken.None);
                if (!ReferenceEquals(_session, session)) return;
                SetStatus($"已新建数据库：{dialog.Name}", false, true);
                await RebuildTreePreservingExpansionAsync();
            }
            catch (Exception ex)
            {
                SetStatus("新建数据库失败：" + FirstLine(ex.Message), true, full: ex.Message);
                Alert.ShowError(this, "新建数据库失败：\n" + ex.Message, "新建数据库失败", ex);
            }
        }

        private async Task EditDatabaseAsync(string database)
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            if (!session.SupportsCharsetOptions)
            {
                SetStatus("当前数据库类型不支持修改库字符集/排序规则", true);
                return;
            }
            var options = await LoadCharsetOptionsAsync(session);
            if (options == null) return;

            string charset = "", collation = "";
            try
            {
                var infos = await _gate.RunAsync(c => session.GetDatabaseInfosAsync(c), CancellationToken.None);
                if (!ReferenceEquals(_session, session)) return;
                var info = infos.FirstOrDefault(d =>
                    string.Equals(d.Name, database, StringComparison.OrdinalIgnoreCase));
                if (info != null)
                {
                    charset = info.Charset;
                    collation = info.Collation;
                }
            }
            catch (Exception ex)
            {
                SetStatus("读取数据库信息失败：" + FirstLine(ex.Message), true, full: ex.Message);
                return;
            }

            var dialog = new DbDatabaseDialog(database, new List<string>(), options.Value.Charsets,
                options.Value.Collations, charset, collation)
            {
                Owner = this
            };
            if (dialog.ShowDialog() != true)
            {
                SetStatus("已取消编辑数据库");
                return;
            }
            if (string.Equals(dialog.Charset, charset, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(dialog.Collation, collation, StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("字符集与排序规则没有变化");
                return;
            }

            string sql = session.BuildAlterDatabaseSql(database, dialog.Charset, dialog.Collation);
            try
            {
                SetStatus($"正在修改数据库：{database}…");
                await _gate.RunAsync(c => session.ExecuteSqlAsync(sql, 10, c), CancellationToken.None);
                if (!ReferenceEquals(_session, session)) return;
                SetStatus($"已修改数据库：{database}", false, true);
                var keepTarget = _rightOverride;
                InvalidateRightPanel();
                _rightOverride = keepTarget;
                RefreshRightPanel();
            }
            catch (Exception ex)
            {
                SetStatus("修改数据库失败：" + FirstLine(ex.Message), true, full: ex.Message);
                Alert.ShowError(this, "修改数据库失败：\n" + ex.Message, "修改数据库失败", ex);
            }
        }

        private async Task DropDatabaseAsync(string database)
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            if (!session.SupportsDropNamespace)
            {
                SetStatus("当前数据库类型不支持删除数据库/模式", true);
                return;
            }
            string? input = InputDialog.Prompt(this, "删除数据库",
                $"删除数据库 {database} 会连同其中所有表与视图一起删除，不可恢复。\n请输入库名确认：", "");
            if (input == null)
            {
                SetStatus("已取消删除");
                return;
            }
            if (!string.Equals(input.Trim(), database, StringComparison.Ordinal))
            {
                SetStatus("输入名称不匹配，已取消删除", true);
                return;
            }

            string sql = session.BuildDropDatabaseSql(database);
            try
            {
                SetStatus($"正在删除数据库：{database}…");
                await _gate.RunAsync(c => session.ExecuteSqlAsync(sql, 10, c), CancellationToken.None);
                if (!ReferenceEquals(_session, session)) return;
                CloseDataTabsForDatabase(database);
                if (string.Equals(_currentDb, database, StringComparison.OrdinalIgnoreCase))
                {
                    _currentDb = null;
                    session.ForgetCurrentDatabase();
                    UpdateConnInfo();
                }
                SetStatus($"已删除数据库：{database}", false, true);
                InvalidateRightPanel();
                await RebuildTreePreservingExpansionAsync();
                RefreshWorkspace();
            }
            catch (Exception ex)
            {
                SetStatus("删除数据库失败：" + FirstLine(ex.Message), true, full: ex.Message);
                Alert.ShowError(this, "删除数据库失败：\n" + ex.Message, "删除数据库失败", ex);
            }
        }

        // ==================== 导出 ====================

        private async Task ExportDatabaseAsync(string database)
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            if (!session.SupportsDump)
            {
                SetStatus("当前数据库类型不支持导出 SQL（MySQL / MariaDB 专属功能）", true);
                return;
            }
            List<DbTableInfo> tables;
            try
            {
                tables = await _gate.RunAsync(c => session.GetTablesAsync(database, c), CancellationToken.None);
                if (!ReferenceEquals(_session, session)) return;
            }
            catch (Exception ex)
            {
                SetStatus("读取表列表失败：" + FirstLine(ex.Message), true, full: ex.Message);
                return;
            }

            var items = tables.Select(t => new DbDumpTable { Name = t.Name, IsView = t.IsView }).ToList();
            var dialog = new DbDumpDialog(database, items, DbDumpContent.StructureAndData, "导出数据库 - " + database)
            {
                Owner = this
            };
            if (dialog.ShowDialog() != true)
            {
                SetStatus("已取消导出");
                return;
            }
            await RunDumpAsync(session, dialog.Request);
        }

        private Task ExportTableAsync(string database, string table, bool isView, DbDumpContent content)
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return Task.CompletedTask;
            }
            if (!session.SupportsDump)
            {
                SetStatus("当前数据库类型不支持导出 SQL（MySQL / MariaDB 专属功能）", true);
                return Task.CompletedTask;
            }
            var items = new List<DbDumpTable> { new() { Name = table, IsView = isView } };
            string title = (content == DbDumpContent.Structure ? "导出表结构 - " : "导出表结构和数据 - ") +
                           database + "." + table;
            var dialog = new DbDumpDialog(database, items, content, title) { Owner = this };
            if (dialog.ShowDialog() != true)
            {
                SetStatus("已取消导出");
                return Task.CompletedTask;
            }
            return RunDumpAsync(session, dialog.Request);
        }

        private async Task RunDumpAsync(DbSession session, DbDumpRequest request)
        {
            string connectionName = _activeProfile?.Name ?? "";
            var progress = new DbDumpProgressWindow { Owner = this };
            progress.Show();
            try
            {
                DbDumpResult result = await _gate.RunAsync(
                    c => DbDump.RunAsync(session, request, progress.Report, c), progress.Token);
                progress.CloseSafely();
                if (request.Format == DbDumpFormat.Sql)
                {
                    // SQL 导出成功后自动登记备份记录（写记录失败不影响导出结果）
                    try
                    {
                        var info = new FileInfo(request.Target);
                        if (info.Exists)
                        {
                            _backupStore.Append(new DbBackupEntry
                            {
                                Connection = connectionName,
                                Database = request.Database,
                                FilePath = info.FullName,
                                Content = DbDump.ContentLabel(request.Content),
                                Tables = result.Tables,
                                Rows = result.Rows,
                                SizeBytes = info.Length
                            }, out _);
                        }
                    }
                    catch { }
                }
                if (!ReferenceEquals(_session, session)) return;
                SetStatus($"已导出 {result.Tables} 个对象、{result.Rows:N0} 行到 {request.Target}", false, true);
            }
            catch (OperationCanceledException)
            {
                progress.CloseSafely();
                SetStatus("导出已取消");
            }
            catch (Exception ex)
            {
                progress.CloseSafely();
                SetStatus("导出失败：" + FirstLine(ex.Message), true, full: ex.Message);
                Alert.ShowError(this, "导出失败：\n" + ex.Message, "导出失败", ex);
            }
        }

        // ==================== 工作区页签 ====================

        private IEnumerable<IDbWorkspaceTab> AllTabs()
        {
            foreach (var obj in tabsMain.Items)
                if (obj is TabItem tab && tab.Content is IDbWorkspaceTab view)
                    yield return view;
        }

        private IDbWorkspaceTab? CurrentTab()
            => tabsMain.SelectedItem is TabItem item && item.Content is IDbWorkspaceTab view ? view : null;

        private void NewSqlTab() => OpenSqlTab();

        private DbSqlTabView OpenSqlTab()
        {
            var view = new DbSqlTabView(this);
            var tab = new TabItem
            {
                Style = (Style)FindResource("TkToolTabItemLeft"),
                Content = view,
                Tag = view.TabKey
            };
            tab.Header = BuildTabHeader(view, tab);
            view.StatusChanged += OnTabStatusChanged;
            tabsMain.Items.Add(tab);
            tabsMain.SelectedItem = tab;
            RefreshStatusBar();
            return view;
        }

        /// <summary>库节点的新建查询：先切到该库，再开一个空 SQL 页签。</summary>
        private async Task NewQueryForDatabaseAsync(string database)
        {
            if (_session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            await SelectDatabaseAsync(database);
            OpenSqlTab().FocusEditor();
        }

        /// <summary>新建表/视图：在 SQL 页签里预填建表或建视图模板，库名已限定，执行后即真正建出来。</summary>
        private async Task NewObjectTemplateAsync(string database, bool isView)
        {
            if (_session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            await SelectDatabaseAsync(database);
            var view = OpenSqlTab();
            view.SetSql(isView ? BuildCreateViewTemplate(database) : BuildCreateTableTemplate(database));
            view.FocusEditor();
            SetStatus(isView ? "已填入建视图模板，改完点“执行”" : "已填入建表模板，改完点“执行”");
        }

        /// <summary>执行 SQL 文件：选一个 .sql 载入新页签，并在该库立刻执行。</summary>
        private async Task ExecuteSqlFileAsync(string database)
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            await SelectDatabaseAsync(database);
            if (!ReferenceEquals(_session, session)) return;
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "执行 SQL 文件",
                Filter = "SQL 脚本 (*.sql)|*.sql|所有文件 (*.*)|*.*"
            };
            if (dialog.ShowDialog(this) != true) return;
            DbSqlFileRunDialog.Show(this, session, _gate, dialog.FileName, database);
            SetStatus("SQL 文件执行结束：" + dialog.FileName, false, true);
        }

        /// <summary>把 CSV / Excel 导入到指定表；成功后刷新该表已打开的数据页签。</summary>
        private async Task ImportTableDataAsync(string database, string table)
        {
            var session = _session;
            if (session == null)
            {
                SetStatus("请先连接数据库", true);
                return;
            }
            if (!session.SupportsImport)
            {
                SetStatus("当前数据库类型不支持从 CSV / Excel 导入（MySQL / MariaDB 专属功能）", true);
                return;
            }
            long inserted = DbImportDialog.Show(this, session, _gate, database, table);
            if (inserted <= 0) return;
            if (!ReferenceEquals(_session, session)) return;
            ReloadDataTabsForTable(database, table);
            SetStatus($"已导入 {inserted:N0} 行到 {database}.{table}", false, true);
        }

        private string BuildCreateTableTemplate(string database)
        {
            string db = DbValueFormatter.QuoteIdentifier(database);
            if (_session == null || _session.Kind == DbProviderKind.MySql)
            {
                return "CREATE TABLE " + db + "." + DbValueFormatter.QuoteIdentifier("new_table") + " (\n"
                    + "  `id` BIGINT NOT NULL AUTO_INCREMENT,\n"
                    + "  `name` VARCHAR(255) NOT NULL,\n"
                    + "  `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,\n"
                    + "  PRIMARY KEY (`id`)\n"
                    + ") ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='';\n";
            }
            string q(string name) => DbValueFormatter.QuoteIdentifier(name);
            string idType;
            string createdType;
            switch (_session.Kind)
            {
                case DbProviderKind.Sqlite:
                    idType = "INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT";
                    createdType = "TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP";
                    break;
                case DbProviderKind.SqlServer:
                    idType = "BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY";
                    createdType = "DATETIME2 NOT NULL DEFAULT CURRENT_TIMESTAMP";
                    break;
                default:
                    idType = "BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY";
                    createdType = "TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP";
                    break;
            }
            string table = db + "." + q("new_table");
            var sb = new System.Text.StringBuilder();
            sb.Append("CREATE TABLE ").Append(table).Append(" (\n");
            sb.Append("  ").Append(q("id")).Append(' ').Append(idType).Append(",\n");
            sb.Append("  ").Append(q("name")).Append(" VARCHAR(255) NOT NULL,\n");
            sb.Append("  ").Append(q("created_at")).Append(' ').Append(createdType);
            sb.Append("\n);\n");
            return sb.ToString();
        }

        private static string BuildCreateViewTemplate(string database)
        {
            string db = DbValueFormatter.QuoteIdentifier(database);
            return "CREATE VIEW " + db + "." + DbValueFormatter.QuoteIdentifier("new_view") + " AS\n"
                + "SELECT *\n"
                + "FROM " + db + "." + DbValueFormatter.QuoteIdentifier("some_table") + ";\n";
        }

        /// <summary>上次保存/打开的 SQL 文件还在，就载入到启动时新建的 SQL 页签。</summary>
        private void RestoreLastSqlFile()
        {
            _lastSqlFile = _uiState.LastSqlFile ?? "";
            if (_lastSqlFile.Length == 0 || !File.Exists(_lastSqlFile)) return;
            if (CurrentTab() is not DbSqlTabView view) return;
            if (!view.LoadFile(_lastSqlFile, out string error))
                SetStatus("上次保存的 SQL 载入失败：" + error, true, full: error);
        }

        // ==================== 页签恢复 ====================

        /// <summary>落盘的页签数上限：超出的页签不记，下次启动少几个页签比写一个巨大的状态文件划算。</summary>
        private const int MaxSavedTabs = 30;

        /// <summary>单个 SQL 页签的文本落盘上限：超过就只记页签位置，不记内容。</summary>
        private const int MaxSavedSqlChars = 200_000;

        private readonly List<DbTabState> _pendingSessionTabs = new();
        private int _pendingActiveTab = -1;

        /// <summary>
        /// 恢复上次关闭时的页签：SQL 页签立刻重建；表/视图/库列表页签依赖连接，记进待恢复队列，
        /// 等用户手动连上库之后补。没有快照时退回老行为（一个空 SQL 页签 + 上次的 SQL 文件）。
        /// </summary>
        private void RestoreTabs()
        {
            _lastSqlFile = _uiState.LastSqlFile ?? "";
            List<DbTabState> saved = _uiState.Tabs ?? new List<DbTabState>();
            if (saved.Count == 0)
            {
                NewSqlTab();
                RestoreLastSqlFile();
                return;
            }

            int restored = 0;
            foreach (var state in saved.Take(MaxSavedTabs))
            {
                if (string.Equals(state.Kind, "sql", StringComparison.OrdinalIgnoreCase))
                {
                    var view = OpenSqlTab();
                    if (!state.SqlOmitted && !string.IsNullOrEmpty(state.Sql)) view.SetSql(state.Sql);
                    restored++;
                }
                else if (state.Database.Length > 0)
                {
                    _pendingSessionTabs.Add(state);
                }
            }

            if (restored == 0) NewSqlTab();
            _pendingActiveTab = _uiState.ActiveTabIndex;
            if (_pendingSessionTabs.Count > 0)
                SetStatus($"已恢复 {restored} 个 SQL 页签，{_pendingSessionTabs.Count} 个数据页签等连接后打开");
        }

        /// <summary>连接建立后补齐待恢复的数据页签，并把选中页签还原到上次那一个。</summary>
        private async Task RestorePendingSessionTabsAsync()
        {
            if (_pendingSessionTabs.Count == 0 || _session == null) return;
            var pending = _pendingSessionTabs.ToList();
            _pendingSessionTabs.Clear();
            var session = _session;
            foreach (var state in pending)
            {
                if (!ReferenceEquals(_session, session)) break;
                try
                {
                    if (string.Equals(state.Kind, "list", StringComparison.OrdinalIgnoreCase))
                    {
                        await SelectDatabaseAsync(state.Database);
                        if (ReferenceEquals(_session, session)) OpenDatabaseTab(state.Database, session);
                    }
                    else
                    {
                        await OpenTableTabAsync(state.Database, state.Table, state.IsView);
                    }
                }
                catch
                {
                    // 单个页签恢复失败（库表已删、权限不足）不影响其他页签。
                }
            }
            SelectTabByIndex(_pendingActiveTab);
            _pendingActiveTab = -1;
        }

        private void SelectTabByIndex(int index)
        {
            if (index < 0 || index >= tabsMain.Items.Count) return;
            if (tabsMain.Items[index] is TabItem tab) tabsMain.SelectedItem = tab;
        }

        /// <summary>当前打开的页签快照：SQL 存文本，其余存库表定位。</summary>
        private List<DbTabState> CaptureTabs()
        {
            var list = new List<DbTabState>();
            foreach (var view in AllTabs())
            {
                if (list.Count >= MaxSavedTabs) break;
                if (view is DbSqlTabView sql)
                {
                    string text = sql.EditorFullText;
                    bool omitted = text.Length > MaxSavedSqlChars;
                    list.Add(new DbTabState
                    {
                        Kind = "sql",
                        Sql = omitted ? "" : text,
                        SqlOmitted = omitted
                    });
                }
                else if (view is DbTableDataView data)
                {
                    list.Add(new DbTabState
                    {
                        Kind = data.IsView ? "view" : "table",
                        Database = data.Database,
                        Table = data.Table,
                        IsView = data.IsView
                    });
                }
                else if (view is DbTableListView listView)
                {
                    list.Add(new DbTabState { Kind = "list", Database = listView.Database });
                }
            }
            return list;
        }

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
                if (obj is TabItem existing && string.Equals(existing.Tag as string, "table:" + key, StringComparison.Ordinal))
                {
                    tabsMain.SelectedItem = existing;
                    return;
                }
            }

            var view = new DbTableDataView(this, session, database, table, isView,
                () => _ = OpenTableStructureAsync(database, table),
                () => _ = ShowTableDdlAsync(database, table, isView));
            var tab = new TabItem
            {
                Style = (Style)FindResource("TkToolTabItemLeft"),
                Content = view,
                Tag = view.TabKey
            };
            tab.Header = BuildTabHeader(view, tab);
            view.StatusChanged += OnTabStatusChanged;
            tabsMain.Items.Add(tab);
            tabsMain.SelectedItem = tab;
            RefreshStatusBar();
        }

        private object BuildTabHeader(IDbWorkspaceTab view, TabItem tab)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var badge = new TextBlock
            {
                Text = view.TabIcon,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.75
            };
            badge.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            badge.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            var title = new TextBlock { Text = view.TabTitle, VerticalAlignment = VerticalAlignment.Center };
            title.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            title.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            var close = new Button
            {
                Content = "×",
                Style = (Style)FindResource("DbTabCloseStyle"),
                ToolTip = "关闭页签（Ctrl+W）"
            };
            close.Click += (_, _) => CloseTab(tab);
            sp.Children.Add(badge);
            sp.Children.Add(title);
            sp.Children.Add(close);
            return sp;
        }

        private void RefreshTabHeaders()
        {
            foreach (var obj in tabsMain.Items)
            {
                if (obj is not TabItem tab || tab.Content is not IDbWorkspaceTab view) continue;
                if (tab.Header is StackPanel sp && sp.Children.Count >= 2 && sp.Children[1] is TextBlock title)
                    title.Text = view.TabTitle;
            }
            EnsureSelectedTabVisible();
        }

        private void CloseTab(TabItem tab)
        {
            if (!ConfirmTabDiscard(tab)) return;
            if (tab.Content is IDisposable d)
            {
                try { d.Dispose(); } catch { }
            }
            int index = tabsMain.Items.IndexOf(tab);
            if (index >= 0) tabsMain.Items.RemoveAt(index);
            if (tabsMain.Items.Count == 0) NewSqlTab();
            else RefreshStatusBar();
        }

        /// <summary>页签里有未提交/未保存内容时先确认，避免误关丢改动。</summary>
        private bool ConfirmTabDiscard(TabItem tab)
        {
            string? warn = (tab.Content as IDbWorkspaceTab)?.PendingWorkWarning;
            if (string.IsNullOrEmpty(warn)) return true;
            return Alert.ShowConfirm(this, warn!, "关闭页签") == MessageBoxResult.Yes;
        }

        private void CloseAllDataTabs()
        {
            int dirty = 0;
            foreach (var obj in tabsMain.Items)
                if (obj is TabItem t && t.Content is IDbWorkspaceTab v && !string.IsNullOrEmpty(v.PendingWorkWarning)) dirty++;
            if (dirty > 0 && Alert.ShowConfirm(this,
                    $"有 {dirty} 个页签存在未提交的修改，关闭会丢弃这些修改。是否继续？", "关闭数据页签") != MessageBoxResult.Yes)
                return;
            for (int i = tabsMain.Items.Count - 1; i >= 0; i--)
            {
                if (tabsMain.Items[i] is TabItem tab && tab.Content is DbTableDataView view)
                {
                    try { view.Dispose(); } catch { }
                    tabsMain.Items.RemoveAt(i);
                }
            }
            if (tabsMain.Items.Count == 0) NewSqlTab();
        }

        private void ReloadDataTabsForTable(string database, string table)
        {
            string key = database + "." + table;
            foreach (var view in AllTabs())
            {
                if (view is DbTableDataView data && string.Equals(data.TableKey, key, StringComparison.OrdinalIgnoreCase))
                    data.RefreshData();
            }
        }

        private async Task ReloadListTabsForDatabaseAsync(string database)
        {
            foreach (var view in AllTabs())
            {
                if (view is DbTableListView list &&
                    string.Equals(list.Database, database, StringComparison.OrdinalIgnoreCase))
                    await list.ReloadAsync();
            }
        }

        private void CloseDataTabsForTable(string database, string table)
        {
            string key = database + "." + table;
            for (int i = tabsMain.Items.Count - 1; i >= 0; i--)
            {
                if (tabsMain.Items[i] is TabItem tab && tab.Content is DbTableDataView view &&
                    string.Equals(view.TableKey, key, StringComparison.OrdinalIgnoreCase))
                {
                    try { view.Dispose(); } catch { }
                    tabsMain.Items.RemoveAt(i);
                }
            }
            if (tabsMain.Items.Count == 0) NewSqlTab();
            else RefreshStatusBar();
        }

        private void CloseDataTabsForDatabase(string database)
        {
            for (int i = tabsMain.Items.Count - 1; i >= 0; i--)
            {
                if (tabsMain.Items[i] is not TabItem tab) continue;
                bool match = tab.Content switch
                {
                    DbTableDataView view => string.Equals(view.Database, database, StringComparison.OrdinalIgnoreCase),
                    DbTableListView list => string.Equals(list.Database, database, StringComparison.OrdinalIgnoreCase),
                    _ => false
                };
                if (!match) continue;
                if (tab.Content is IDisposable d)
                {
                    try { d.Dispose(); } catch { }
                }
                tabsMain.Items.RemoveAt(i);
            }
            if (tabsMain.Items.Count == 0) NewSqlTab();
            else RefreshStatusBar();
        }

        private void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            // 页签内容里的下拉/表格也会冒泡 SelectionChanged，这里只认页签自身的切换
            if (!ReferenceEquals(e.OriginalSource, tabsMain)) return;
            // 双击库/表选中的右栏目标要留住，直到切到能自己解析目标的页签才交还给页签
            if (CurrentTab() is DbTableDataView or DbTableListView) _rightOverride = null;
            RefreshStatusBar();
            RefreshRightPanel();
            EnsureSelectedTabVisible();
        }

        /// <summary>
        /// 页签条空间不足（或右上角留了叠加按钮位）时，水平滚动让当前选中页签完整露出，
        /// 避免激活页签被裁掉或压在「▾ / +」按钮下面。
        /// </summary>
        private void EnsureSelectedTabVisible()
        {
            if (tabsMain.SelectedItem is not TabItem tab) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    tabsMain.ApplyTemplate();
                    if (tabsMain.Template?.FindName("PART_HeaderScroll", tabsMain) is not ScrollViewer sv) return;
                    if (!tab.IsLoaded || tab.ActualWidth <= 0 || sv.ViewportWidth <= 0) return;
                    Point p = tab.TranslatePoint(new Point(0, 0), sv);
                    double left = sv.HorizontalOffset + p.X;
                    double right = left + tab.ActualWidth;
                    if (left < sv.HorizontalOffset)
                        sv.ScrollToHorizontalOffset(Math.Max(0, left));
                    else if (right > sv.HorizontalOffset + sv.ViewportWidth)
                        sv.ScrollToHorizontalOffset(Math.Min(sv.ScrollableWidth, right - sv.ViewportWidth));
                }
                catch { }
            }), DispatcherPriority.Loaded);
        }

        private void OnTabListClick(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu
            {
                PlacementTarget = btnTabList,
                Placement = PlacementMode.Bottom
            };
            int index = 0;
            foreach (var obj in tabsMain.Items)
            {
                if (obj is not TabItem tab || tab.Content is not IDbWorkspaceTab view) continue;
                int current = index++;
                var item = new MenuItem { Header = $"{view.TabIcon}  {view.TabTitle}" };
                item.Click += (_, _) => tabsMain.SelectedIndex = current;
                menu.Items.Add(item);
            }
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            var closeAll = new MenuItem { Header = "关闭全部页签" };
            closeAll.Click += (_, _) =>
            {
                for (int i = tabsMain.Items.Count - 1; i >= 0; i--)
                {
                    if (tabsMain.Items[i] is TabItem tab)
                    {
                        if (tab.Content is IDisposable d)
                        {
                            try { d.Dispose(); } catch { }
                        }
                        tabsMain.Items.RemoveAt(i);
                    }
                }
                NewSqlTab();
            };
            menu.Items.Add(closeAll);
            menu.IsOpen = true;
        }

        private void RefreshWorkspace()
        {
            foreach (var view in AllTabs())
            {
                try { view.RefreshHostState(); } catch { }
            }
            RefreshTabHeaders();
            RefreshStatusBar();
            RefreshRightPanel();
        }

        private void SaveUiState()
        {
            _uiState.SidebarVisible = _sidebarVisible;
            _uiState.RightPanelVisible = _rightVisible;
            _uiState.RightPanelMode = _rightMode;
            _uiState.LastSqlFile = _lastSqlFile;
            _uiState.Tabs = CaptureTabs();
            _uiState.ActiveTabIndex = tabsMain.SelectedIndex;
            if (_rightVisible && colRightPanel.ActualWidth > 200) _uiState.RightPanelWidth = colRightPanel.ActualWidth;
            _stateStore.Save(_uiState, out _);
        }

        // ==================== 右栏（基础信息 / DDL） ====================

        private void BuildRightPanel()
        {
            var root = new DockPanel { LastChildFill = true };

            var header = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(10, 6, 8, 6)
            };
            header.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            header.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _rightTitle.Text = "对象信息";
            _rightTitle.VerticalAlignment = VerticalAlignment.Center;
            _rightTitle.TextTrimming = TextTrimming.CharacterEllipsis;
            _rightTitle.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            _rightTitle.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            _rightTitle.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            AutomationProperties.SetAutomationId(_rightTitle, "dbRightTitle");
            Grid.SetColumn(_rightTitle, 0);
            headerGrid.Children.Add(_rightTitle);

            var modes = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _btnRightInfo.Content = "基础信息";
            _btnRightDdl.Content = "DDL";
            foreach (var button in new[] { _btnRightInfo, _btnRightDdl })
            {
                button.Height = 22;
                button.Padding = new Thickness(8, 0, 8, 0);
                button.Margin = new Thickness(6, 0, 0, 0);
            }
            AutomationProperties.SetAutomationId(_btnRightInfo, "dbRightInfo");
            AutomationProperties.SetAutomationId(_btnRightDdl, "dbRightDdlMode");
            _btnRightInfo.Click += (_, _) => SetRightMode("info");
            _btnRightDdl.Click += (_, _) => SetRightMode("ddl");
            modes.Children.Add(_btnRightInfo);
            modes.Children.Add(_btnRightDdl);
            Grid.SetColumn(modes, 1);
            headerGrid.Children.Add(modes);
            header.Child = headerGrid;
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            var body = new Grid();
            _rightInfoScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _rightInfoScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _rightInfoScroll.Padding = new Thickness(10, 8, 10, 10);
            _rightInfoScroll.Content = _rightInfoPanel;
            AutomationProperties.SetAutomationId(_rightInfoScroll, "dbRightInfoPanel");
            body.Children.Add(_rightInfoScroll);

            var ddlGrid = new Grid();
            ddlGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            ddlGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var ddlBar = new Border
            {
                Padding = new Thickness(8, 4, 8, 4),
                BorderThickness = new Thickness(0, 0, 0, 1)
            };
            ddlBar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            _btnRightCopy.Content = "复制 DDL";
            _btnRightCopy.Height = 22;
            _btnRightCopy.Padding = new Thickness(8, 0, 8, 0);
            _btnRightCopy.HorizontalAlignment = HorizontalAlignment.Right;
            _btnRightCopy.SetResourceReference(FrameworkElement.StyleProperty, "TkGhostButton");
            AutomationProperties.SetAutomationId(_btnRightCopy, "dbRightCopy");
            _btnRightCopy.Click += (_, _) => CopyText(_rightDdlBox.Text);
            ddlBar.Child = _btnRightCopy;
            Grid.SetRow(ddlBar, 0);
            ddlGrid.Children.Add(ddlBar);

            _rightDdlBox.IsReadOnly = true;
            _rightDdlBox.AcceptsReturn = true;
            _rightDdlBox.TextWrapping = TextWrapping.NoWrap;
            _rightDdlBox.BorderThickness = new Thickness(0);
            _rightDdlBox.Padding = new Thickness(10, 8, 10, 8);
            _rightDdlBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _rightDdlBox.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _rightDdlBox.SetResourceReference(TextBox.BackgroundProperty, "Tk.Surface");
            _rightDdlBox.SetResourceReference(TextBox.ForegroundProperty, "Tk.Text");
            _rightDdlBox.SetResourceReference(TextBox.FontFamilyProperty, "Tk.FontMono");
            _rightDdlBox.SetResourceReference(TextBox.FontSizeProperty, "Tk.FontSizeCaption");
            AutomationProperties.SetAutomationId(_rightDdlBox, "dbRightDdl");
            Grid.SetRow(_rightDdlBox, 1);
            ddlGrid.Children.Add(_rightDdlBox);

            _rightDdlArea.Child = ddlGrid;
            body.Children.Add(_rightDdlArea);

            _rightMessage.HorizontalAlignment = HorizontalAlignment.Center;
            _rightMessage.VerticalAlignment = VerticalAlignment.Center;
            _rightMessage.TextWrapping = TextWrapping.Wrap;
            _rightMessage.Margin = new Thickness(16);
            _rightMessage.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _rightMessage.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _rightMessage.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            AutomationProperties.SetAutomationId(_rightMessage, "dbRightMessage");
            body.Children.Add(_rightMessage);

            root.Children.Add(body);
            rightPanelHost.Child = root;
        }

        private void ToggleRightPanel()
        {
            _rightVisible = !_rightVisible;
            ApplyRightPanelVisibility();
            SaveUiState();
            if (_rightVisible) RefreshRightPanel();
        }

        private void ApplyRightPanelVisibility()
        {
            if (_rightVisible)
            {
                double width = _uiState.RightPanelWidth > 0 ? _uiState.RightPanelWidth : 360;
                colRightPanel.Width = new GridLength(Math.Clamp(width, 240, 720));
                colRightPanel.MinWidth = 240;
                colRightSplitter.Width = new GridLength(4);
                rightSplitter.Visibility = Visibility.Visible;
                rightPanelHost.Visibility = Visibility.Visible;
            }
            else
            {
                colRightPanel.Width = new GridLength(0);
                colRightPanel.MinWidth = 0;
                colRightSplitter.Width = new GridLength(0);
                rightSplitter.Visibility = Visibility.Collapsed;
                rightPanelHost.Visibility = Visibility.Collapsed;
            }
            btnRightPanel.ToolTip = _rightVisible
                ? "隐藏右侧信息栏（基础信息 / DDL，Ctrl+R）"
                : "显示右侧信息栏（基础信息 / DDL，Ctrl+R）";
        }

        private void InvalidateRightPanel()
        {
            _rightLoadedKey = "";
            _rightOverride = null;
            try { _rightCts?.Cancel(); } catch { }
        }

        private void SetRightMode(string mode)
        {
            if (string.Equals(_rightMode, mode, StringComparison.Ordinal)) return;
            _rightMode = mode;
            SaveUiState();
            RefreshRightPanel();
        }

        private void ShowRightPanel(string mode)
        {
            _rightMode = mode;
            if (!_rightVisible)
            {
                _rightVisible = true;
                ApplyRightPanelVisibility();
            }
            SaveUiState();
            RefreshRightPanel();
        }

        private RightTarget? ResolveRightTarget()
        {
            if (_rightOverride != null) return _rightOverride;
            if (CurrentTab() is DbTableListView list)
                return new RightTarget { Kind = "database", Database = list.Database };
            if (CurrentTab() is DbTableDataView view)
            {
                return new RightTarget
                {
                    Kind = "table",
                    Database = view.Database,
                    Table = view.Table,
                    IsView = view.IsView
                };
            }
            return null;
        }

        private CancellationToken BeginRightLoad()
        {
            try { _rightCts?.Cancel(); } catch { }
            try { _rightCts?.Dispose(); } catch { }
            _rightCts = new CancellationTokenSource();
            return _rightCts.Token;
        }

        private void RefreshRightPanel()
        {
            if (!_rightVisible) return;
            var target = ResolveRightTarget();
            if (target == null)
            {
                _rightLoadedKey = "";
                var ct = BeginRightLoad();
                _rightTitle.Text = _activeProfile?.Name ?? "对象信息";
                _rightTitle.ToolTip = null;
                ApplyRightModeButtons(ddlAvailable: false);
                RenderConnectionInfo(ct);
                _rightDdlBox.Text = "";
                _rightMessage.Text = "";
                _rightMessage.Visibility = Visibility.Collapsed;
                _rightInfoScroll.Visibility = Visibility.Visible;
                _rightDdlArea.Visibility = Visibility.Collapsed;
                return;
            }
            _rightTitle.Text = target.Title;
            _rightTitle.ToolTip = target.Title;
            ApplyRightModeButtons(ddlAvailable: true);
            if (string.Equals(_rightLoadedKey, target.Key, StringComparison.OrdinalIgnoreCase))
            {
                ApplyRightVisibility(hasContent: true);
                return;
            }
            _ = LoadRightPanelAsync(target);
        }

        private void ApplyRightModeButtons(bool ddlAvailable)
        {
            bool ddl = ddlAvailable && _rightMode == "ddl";
            _btnRightInfo.SetResourceReference(FrameworkElement.StyleProperty, ddl ? "TkGhostButton" : "TkButton");
            _btnRightDdl.SetResourceReference(FrameworkElement.StyleProperty, ddl ? "TkButton" : "TkGhostButton");
            _btnRightDdl.IsEnabled = ddlAvailable;
        }

        private void ApplyRightVisibility(bool hasContent)
        {
            _rightMessage.Visibility = hasContent ? Visibility.Collapsed : Visibility.Visible;
            _rightInfoScroll.Visibility = hasContent && _rightMode != "ddl" ? Visibility.Visible : Visibility.Collapsed;
            _rightDdlArea.Visibility = hasContent && _rightMode == "ddl" ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowRightMessage(string text)
        {
            _rightMessage.Text = text;
            ApplyRightVisibility(hasContent: false);
        }

        private async Task LoadRightPanelAsync(RightTarget target)
        {
            var ct = BeginRightLoad();
            var session = _session;
            if (session == null)
            {
                ShowRightMessage("未连接");
                return;
            }
            _rightLoadedKey = "";
            ShowRightMessage("正在加载…");
            try
            {
                if (target.Kind == "table")
                {
                    var tables = await _gate.RunAsync(c => session.GetTablesAsync(target.Database, c), ct);
                    var columns = await _gate.RunAsync(c => session.GetColumnsAsync(target.Database, target.Table, c), ct);
                    var indexes = await _gate.RunAsync(c => session.GetIndexesAsync(target.Database, target.Table, c), ct);
                    string ddl = await _gate.RunAsync(
                        c => session.GetTableDdlAsync(target.Database, target.Table, target.IsView, c), ct);
                    if (ct.IsCancellationRequested || !ReferenceEquals(_session, session)) return;
                    var info = tables.FirstOrDefault(t =>
                        string.Equals(t.Name, target.Table, StringComparison.OrdinalIgnoreCase));
                    RenderTableInfo(target, info, columns, indexes, ddl);
                }
                else
                {
                    var tables = await _gate.RunAsync(c => session.GetTablesAsync(target.Database, c), ct);
                    var databases = await _gate.RunAsync(c => session.GetDatabaseInfosAsync(c), ct);
                    string ddl = await _gate.RunAsync(c => session.GetDatabaseDdlAsync(target.Database, c), ct);
                    if (ct.IsCancellationRequested || !ReferenceEquals(_session, session)) return;
                    var database = databases.FirstOrDefault(d =>
                        string.Equals(d.Name, target.Database, StringComparison.OrdinalIgnoreCase));
                    RenderDatabaseInfo(target, tables, database, ddl);
                }
                _rightLoadedKey = target.Key;
                ApplyRightVisibility(hasContent: true);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!ReferenceEquals(_session, session)) return;
                ShowRightMessage("加载失败：" + ex.Message);
            }
        }

        private void RenderTableInfo(RightTarget target, DbTableInfo? info,
            List<DbColumnInfo> columns, List<DbIndexInfo> indexes, string ddl)
        {
            _rightInfoPanel.Children.Clear();
            AddInfoRows(new List<(string Label, string Value)>
            {
                ("对象", target.Database + "." + target.Table),
                ("类型", target.IsView ? "视图" : "表"),
                ("连接", ConnectionText()),
                ("服务端", _session?.ServerVersion ?? ""),
                ("引擎", string.IsNullOrEmpty(info?.Engine) ? "—" : info!.Engine),
                ("估算行数", info == null ? "—" : info.RowsEstimate.ToString("N0")),
                ("注释", string.IsNullOrEmpty(info?.Comment) ? "—" : info!.Comment),
                ("字段", columns.Count.ToString()),
                ("索引", indexes.Count.ToString()),
                ("主键", JoinNames(columns.Where(c => c.IsPrimaryKey).Select(c => c.Name))),
                ("自增列", JoinNames(columns.Where(c => c.IsAutoIncrement).Select(c => c.Name)))
            });
            if (columns.Count > 0)
            {
                _rightInfoPanel.Children.Add(MakeSectionTitle($"字段（{columns.Count}）"));
                foreach (var column in columns)
                    _rightInfoPanel.Children.Add(MakeDetailLine(column.Name, column.ColumnType, DescribeColumn(column)));
            }
            if (indexes.Count > 0)
            {
                _rightInfoPanel.Children.Add(MakeSectionTitle($"索引（{indexes.Count}）"));
                foreach (var index in indexes)
                    _rightInfoPanel.Children.Add(MakeDetailLine(index.Name, "(" + index.ColumnsText + ")", DescribeIndex(index)));
            }
            _rightDdlBox.Text = ddl;
        }

        private void RenderDatabaseInfo(RightTarget target, List<DbTableInfo> tables, DbDatabaseInfo? database, string ddl)
        {
            _rightInfoPanel.Children.Clear();
            AddInfoRows(new List<(string Label, string Value)>
            {
                ("对象", target.Database),
                ("类型", "数据库"),
                ("连接", ConnectionText()),
                ("服务端", _session?.ServerVersion ?? ""),
                ("表", tables.Count(t => !t.IsView).ToString()),
                ("视图", tables.Count(t => t.IsView).ToString()),
                ("字符集", string.IsNullOrEmpty(database?.Charset) ? "—" : database!.Charset),
                ("排序规则", string.IsNullOrEmpty(database?.Collation) ? "—" : database!.Collation),
                ("预估大小", database == null
                    ? "—"
                    : $"{FormatBytes(database.TotalBytes)}（数据 {FormatBytes(database.DataBytes)} · 索引 {FormatBytes(database.IndexBytes)}）"),
                ("碎片空间", database == null ? "—" : FormatBytes(database.FreeBytes))
            });

            if (tables.Count == 0) _rightInfoPanel.Children.Add(MakeHint("这个库还没有表或视图（双击库节点在中间打开清单）"));
            _rightDdlBox.Text = ddl;
        }

        private string ConnectionText()
            => _activeProfile == null ? "—" : $"{_activeProfile.Name}（{_activeProfile.DisplayEndpoint}）";

        private void RenderConnectionInfo(CancellationToken ct)
        {
            _rightInfoPanel.Children.Clear();
            if (_session == null)
            {
                AddInfoRows(new List<(string Label, string Value)> { ("状态", "未连接") });
                _rightInfoPanel.Children.Add(MakeHint("连接后这里显示连接数、各库预估大小与基础信息"));
                return;
            }
            AddInfoRows(new List<(string Label, string Value)>
            {
                ("连接", ConnectionText()),
                ("当前库", string.IsNullOrEmpty(_currentDb) ? "—" : _currentDb!),
                ("服务端", _session.ServerVersion),
                ("数据库", _databases.Count.ToString()),
                ("驱动", string.IsNullOrEmpty(_session.Provider.DriverLabel) ? "—" : _session.Provider.DriverLabel)
            });
            var host = new StackPanel();
            host.Children.Add(MakeHint("正在读取连接数与各库大小…"));
            _rightInfoPanel.Children.Add(host);
            _rightInfoPanel.Children.Add(MakeHint("打开表或视图页签后，这里显示该对象的基础信息与 DDL"));
            _ = LoadServerOverviewAsync(host, ct);
        }

        /// <summary>连接数与各库大小是动态值，每次刷新右栏都重新读一遍。</summary>
        private async Task LoadServerOverviewAsync(StackPanel host, CancellationToken ct)
        {
            var session = _session;
            if (session == null) return;
            try
            {
                DbServerStatus? status = null;
                if (session.SupportsServerStatus)
                    status = await _gate.RunAsync(c => session.GetServerStatusAsync(c), ct);
                var databases = await _gate.RunAsync(c => session.GetDatabaseInfosAsync(c), ct);
                if (ct.IsCancellationRequested || !ReferenceEquals(_session, session)) return;
                host.Children.Clear();
                if (!session.SupportsServerStatus)
                {
                    host.Children.Add(MakeHint("当前数据库类型不提供连接数与容量统计"));
                }
                else if (status != null)
                {
                    var current = string.IsNullOrEmpty(_currentDb)
                        ? null
                        : databases.FirstOrDefault(d =>
                            string.Equals(d.Name, _currentDb, StringComparison.OrdinalIgnoreCase));
                    if (current != null)
                    {
                        AddInfoRows(host, new List<(string Label, string Value)>
                        {
                            ("当前库大小", $"{FormatBytes(current.TotalBytes)}（数据 {FormatBytes(current.DataBytes)} · 索引 {FormatBytes(current.IndexBytes)}）")
                        });
                    }
                    host.Children.Add(MakeSectionTitle("连接数"));
                    AddInfoRows(host, new List<(string Label, string Value)>
                    {
                        ("当前连接数", status.ThreadsConnected.ToString("N0")),
                        ("最大连接数", status.MaxConnections > 0
                            ? $"{status.MaxConnections:N0}（max_connections）"
                            : "—"),
                        ("历史峰值", status.MaxUsedConnections.ToString("N0")),
                        ("运行线程", status.ThreadsRunning.ToString("N0")),
                        ("占用率", status.MaxConnections > 0
                            ? (status.ThreadsConnected * 100.0 / status.MaxConnections)
                                .ToString("0.0", CultureInfo.InvariantCulture) + "%"
                            : "—"),
                        ("用户上限", status.MaxUserConnections > 0
                            ? status.MaxUserConnections.ToString("N0")
                            : "不限"),
                        ("运行时长", FormatUptime(status.UptimeSeconds))
                    });
                }
                long total = databases.Sum(d => d.TotalBytes);
                host.Children.Add(MakeSectionTitle($"数据库（{databases.Count} 个 · 合计 {FormatBytes(total)}）"));
                foreach (var database in databases)
                {
                    host.Children.Add(MakeDetailLine(database.Name, FormatBytes(database.TotalBytes),
                        DescribeDatabase(database)));
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!ReferenceEquals(_session, session)) return;
                host.Children.Clear();
                host.Children.Add(MakeHint("读取连接数与各库大小失败：" + ex.Message));
            }
        }

        private string DescribeDatabase(DbDatabaseInfo database)
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(_currentDb) &&
                string.Equals(_currentDb, database.Name, StringComparison.OrdinalIgnoreCase))
                parts.Add("当前库");
            parts.Add(database.TableCount > 0 ? $"表 {database.TableCount:N0}" : "无表");
            if (database.ViewCount > 0) parts.Add($"视图 {database.ViewCount:N0}");
            if (!string.IsNullOrEmpty(database.Charset)) parts.Add(database.Charset);
            if (!string.IsNullOrEmpty(database.Collation)) parts.Add(database.Collation);
            parts.Add($"数据 {FormatBytes(database.DataBytes)}");
            parts.Add($"索引 {FormatBytes(database.IndexBytes)}");
            if (database.FreeBytes > 0) parts.Add($"碎片 {FormatBytes(database.FreeBytes)}");
            return string.Join(" · ", parts);
        }

        internal static string FormatBytes(long bytes)
        {
            if (bytes <= 0) return "0 B";
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }
            return unit == 0
                ? $"{bytes:N0} {units[unit]}"
                : value.ToString("0.##", CultureInfo.InvariantCulture) + " " + units[unit];
        }

        private static string FormatUptime(long seconds)
        {
            if (seconds <= 0) return "—";
            var span = TimeSpan.FromSeconds(seconds);
            if (span.TotalDays >= 1) return $"{(int)span.TotalDays} 天 {span.Hours} 小时";
            if (span.TotalHours >= 1) return $"{(int)span.TotalHours} 小时 {span.Minutes} 分";
            return $"{(int)span.TotalMinutes} 分 {span.Seconds} 秒";
        }

        private TextBlock MakeHint(string text)
        {
            var block = new TextBlock
            {
                Text = text,
                Margin = new Thickness(0, 12, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            block.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            block.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            block.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            return block;
        }

        private static string JoinNames(IEnumerable<string> names)
        {
            var list = names.ToList();
            return list.Count == 0 ? "—" : string.Join(", ", list);
        }

        private static string DescribeColumn(DbColumnInfo column)
        {
            var parts = new List<string>();
            if (column.IsPrimaryKey) parts.Add("主键");
            if (!column.AllowNull) parts.Add("NOT NULL");
            if (column.IsAutoIncrement) parts.Add("自增");
            if (column.HasDefault) parts.Add("默认 " + column.DefaultValue);
            if (!string.IsNullOrEmpty(column.Comment)) parts.Add(column.Comment);
            return string.Join(" · ", parts);
        }

        private static string DescribeIndex(DbIndexInfo index)
        {
            var parts = new List<string>();
            if (index.Primary) parts.Add("主键索引");
            else if (index.Unique) parts.Add("唯一");
            if (!string.IsNullOrEmpty(index.IndexType)) parts.Add(index.IndexType);
            return string.Join(" · ", parts);
        }

        private void AddInfoRows(List<(string Label, string Value)> rows) => AddInfoRows(_rightInfoPanel, rows);

        private static void AddInfoRows(Panel host, List<(string Label, string Value)> rows)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int index = 0;
            foreach (var (label, value) in rows)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var labelBlock = new TextBlock
                {
                    Text = label,
                    Margin = new Thickness(0, 3, 8, 3),
                    VerticalAlignment = VerticalAlignment.Top
                };
                labelBlock.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                labelBlock.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                labelBlock.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
                Grid.SetRow(labelBlock, index);
                Grid.SetColumn(labelBlock, 0);
                grid.Children.Add(labelBlock);

                var valueBlock = new TextBlock
                {
                    Text = value,
                    Margin = new Thickness(0, 3, 0, 3),
                    TextWrapping = TextWrapping.Wrap
                };
                valueBlock.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
                valueBlock.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                valueBlock.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
                Grid.SetRow(valueBlock, index);
                Grid.SetColumn(valueBlock, 1);
                grid.Children.Add(valueBlock);
                index++;
            }
            host.Children.Add(grid);
        }

        private TextBlock MakeSectionTitle(string text)
        {
            var block = new TextBlock { Text = text, Margin = new Thickness(0, 12, 0, 4) };
            block.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            block.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            block.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            return block;
        }

        private static UIElement MakeDetailLine(string name, string type, string flags)
        {
            var stack = new StackPanel { Margin = new Thickness(0, 2, 0, 3) };
            var head = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var nameRun = new System.Windows.Documents.Run(name);
            nameRun.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Tk.Text");
            nameRun.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "Tk.Font");
            nameRun.SetResourceReference(System.Windows.Documents.TextElement.FontSizeProperty, "Tk.FontSize");
            var typeRun = new System.Windows.Documents.Run("  " + type);
            typeRun.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Tk.Muted");
            typeRun.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "Tk.FontMono");
            typeRun.SetResourceReference(System.Windows.Documents.TextElement.FontSizeProperty, "Tk.FontSizeCaption");
            head.Inlines.Add(nameRun);
            head.Inlines.Add(typeRun);
            stack.Children.Add(head);
            if (!string.IsNullOrEmpty(flags))
            {
                var flagBlock = new TextBlock { Text = flags, TextWrapping = TextWrapping.Wrap };
                flagBlock.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                flagBlock.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                flagBlock.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
                stack.Children.Add(flagBlock);
            }
            return stack;
        }

        // ==================== 状态栏 ====================

        private void OnTabStatusChanged()
        {
            RefreshTabHeaders();
            RefreshStatusBar();
        }

        private void SetStatus(string text, bool error = false, bool success = false, string? full = null)
        {
            lblStatus.Text = text ?? "";
            lblStatus.ToolTip = full ?? (text ?? "");
            lblStatus.SetResourceReference(TextBlock.ForegroundProperty,
                error ? "Tk.DangerFg" : (success ? "Tk.SuccessFg" : "Tk.Muted"));
            lblStatus.Visibility = Visibility.Visible;
            pnlTabInfo.Visibility = Visibility.Collapsed;
        }

        private void RefreshStatusBar()
        {
            var tab = CurrentTab();
            if (tab == null)
            {
                pnlTabInfo.Visibility = Visibility.Collapsed;
                lblStatus.Visibility = Visibility.Visible;
                return;
            }
            DbStatusInfo info;
            try { info = tab.GetStatus(); }
            catch { return; }

            bool hasInfo = !string.IsNullOrEmpty(info.RowsText) || !string.IsNullOrEmpty(info.ElapsedText) ||
                           !string.IsNullOrEmpty(info.SqlText) || info.HasPaging;
            if (!hasInfo)
            {
                pnlTabInfo.Visibility = Visibility.Collapsed;
                lblStatus.Visibility = Visibility.Visible;
                return;
            }

            lblStatus.Visibility = Visibility.Collapsed;
            pnlTabInfo.Visibility = Visibility.Visible;
            lblRows.Text = info.RowsText;
            lblElapsed.Text = info.ElapsedText;
            lblElapsed.Visibility = string.IsNullOrEmpty(info.ElapsedText) ? Visibility.Collapsed : Visibility.Visible;
            lblSql.Text = info.SqlText.Replace('\r', ' ').Replace('\n', ' ');
            lblSql.ToolTip = info.SqlText;
            lblSql.Visibility = string.IsNullOrEmpty(info.SqlText) ? Visibility.Collapsed : Visibility.Visible;

            cboPageSize.Visibility = info.HasPaging ? Visibility.Visible : Visibility.Collapsed;
            pnlPager.Visibility = info.HasPaging ? Visibility.Visible : Visibility.Collapsed;
            if (info.HasPaging)
            {
                _suppressPageSize = true;
                try
                {
                    int index = Array.FindIndex(PageSizeLabels, l => l.StartsWith(info.PageSize.ToString(), StringComparison.Ordinal));
                    if (index >= 0 && cboPageSize.SelectedIndex != index) cboPageSize.SelectedIndex = index;
                }
                finally
                {
                    _suppressPageSize = false;
                }
                lblPage.Text = info.Page.ToString();
                btnFirstPage.IsEnabled = info.Page > 1;
                btnPrevPage.IsEnabled = info.Page > 1;
                btnNextPage.IsEnabled = info.Page < info.PageCount;
                btnLastPage.IsEnabled = info.Page < info.PageCount;
            }
            btnExport.IsEnabled = info.CanExport;
        }

        private void OnPageSizeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressPageSize) return;
            var tab = CurrentTab();
            if (tab == null || cboPageSize.SelectedItem is not string label) return;
            int space = label.IndexOf(' ');
            if (space <= 0 || !int.TryParse(label[..space], out int size)) return;
            tab.SetPageSize(size);
        }

        private void OnFirstPageClick(object sender, RoutedEventArgs e) => CurrentTab()?.GoToPage(1);

        private void OnPrevPageClick(object sender, RoutedEventArgs e)
        {
            var tab = CurrentTab();
            if (tab == null) return;
            tab.GoToPage(Math.Max(1, tab.GetStatus().Page - 1));
        }

        private void OnNextPageClick(object sender, RoutedEventArgs e)
        {
            var tab = CurrentTab();
            if (tab == null) return;
            tab.GoToPage(tab.GetStatus().Page + 1);
        }

        private void OnLastPageClick(object sender, RoutedEventArgs e)
        {
            var tab = CurrentTab();
            if (tab == null) return;
            tab.GoToPage(Math.Max(1, tab.GetStatus().PageCount));
        }

        /// <summary>跳页输入框：回车跳到指定页，越界时夹到有效范围内。</summary>
        private void OnPageJumpKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            var tab = CurrentTab();
            if (tab == null) return;
            string text = (txtPageJump.Text ?? "").Trim();
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int page))
            {
                SetStatus("页码必须是整数", true);
                return;
            }
            var info = tab.GetStatus();
            page = info.PageCount > 0 ? Math.Min(Math.Max(1, page), info.PageCount) : Math.Max(1, page);
            tab.GoToPage(page);
            txtPageJump.Text = "";
        }

        private void OnExportClick(object sender, RoutedEventArgs e) => CurrentTab()?.ShowExportMenu(btnExport);

        private static string FirstLine(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int idx = text.IndexOfAny(new[] { '\r', '\n' });
            return idx >= 0 ? text[..idx] : text;
        }
    }
}
