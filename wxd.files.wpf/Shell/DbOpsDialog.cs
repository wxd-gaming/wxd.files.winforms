using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 运维对象：触发器 / 存储过程 / 函数 / 事件四类，列出对象并读取 SHOW CREATE 定义。
    /// 支持编辑保存（MySQL 不支持 CREATE OR REPLACE 过程类对象，保存为先 DROP 再 CREATE，失败时尝试恢复原定义）、
    /// 新建与删除；只读连接只能查看。修改前请确认定义风险，失败保留数据库原文。
    /// </summary>
    internal sealed class DbOpsDialog : Window
    {
        private readonly DbMysqlSession _session;
        private readonly DbSessionGate _gate;
        private readonly string _database;
        private readonly Action<string>? _openInSqlTab;
        private readonly Dictionary<DbOpsKind, Button> _kindButtons = new();
        private readonly ToolField _search;
        private readonly ListBox _list;
        private readonly TextBox _preview;
        private readonly TextBlock _lblStatus;
        private readonly Button _btnRefresh;
        private readonly Button _btnNew;
        private readonly Button _btnSave;
        private readonly Button _btnDelete;
        private readonly Button _btnCopy;
        private readonly Button _btnOpen;
        private DbOpsKind _kind = DbOpsKind.Trigger;
        private DbQueryResult? _listResult;
        private ListBoxItem? _previewItem;
        private string _originalDdl = "";
        private string _currentName = "";
        private bool _isNew;
        private bool _loading;
        private bool _loadingDdl;
        private bool _suppressSelection;

        private DbOpsDialog(DbMysqlSession session, DbSessionGate gate, string database, Action<string>? openInSqlTab,
            DbOpsKind initialKind = DbOpsKind.Trigger)
        {
            _session = session;
            _gate = gate;
            _database = database;
            _openInSqlTab = openInSqlTab;
            _kind = initialKind;

            Title = "运维对象 · " + database;
            Width = 1080;
            Height = 660;
            MinWidth = 720;
            MinHeight = 440;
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
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblStatus.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblStatus.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            Grid.SetColumn(_lblStatus, 0);
            barGrid.Children.Add(_lblStatus);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            _btnRefresh = DialogUi.Btn("刷新");
            _btnRefresh.MinWidth = 60;
            _btnRefresh.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnRefresh, "dbOpsRefresh");
            _btnRefresh.Click += (_, _) => _ = LoadListAsync(_currentName);
            buttons.Children.Add(_btnRefresh);

            _btnNew = DialogUi.Btn("新建…");
            _btnNew.MinWidth = 68;
            _btnNew.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnNew, "dbOpsNew");
            _btnNew.Click += (_, _) => OnNewClick();
            buttons.Children.Add(_btnNew);

            _btnSave = DialogUi.Btn("保存", primary: true);
            _btnSave.MinWidth = 68;
            _btnSave.Margin = new Thickness(0, 0, 8, 0);
            _btnSave.ToolTip = "Ctrl+S：按当前编辑器内容保存（现有对象先 DROP 再 CREATE）";
            AutomationProperties.SetAutomationId(_btnSave, "dbOpsSave");
            _btnSave.Click += (_, _) => _ = OnSaveClickAsync();
            buttons.Children.Add(_btnSave);

            _btnDelete = DialogUi.Btn("删除");
            _btnDelete.MinWidth = 60;
            _btnDelete.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnDelete, "dbOpsDelete");
            _btnDelete.Click += (_, _) => _ = OnDeleteClickAsync();
            buttons.Children.Add(_btnDelete);

            _btnCopy = DialogUi.Btn("复制定义");
            _btnCopy.MinWidth = 82;
            _btnCopy.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnCopy, "dbOpsCopy");
            _btnCopy.Click += (_, _) => CopyDdl();
            buttons.Children.Add(_btnCopy);

            _btnOpen = DialogUi.Btn("在 SQL 页签打开");
            _btnOpen.MinWidth = 122;
            _btnOpen.Margin = new Thickness(0, 0, 8, 0);
            _btnOpen.ToolTip = "把定义（自动补 DELIMITER）送进一个新的 SQL 页签，改完自己执行";
            AutomationProperties.SetAutomationId(_btnOpen, "dbOpsOpen");
            _btnOpen.Click += (_, _) => OpenInSqlTab();
            buttons.Children.Add(_btnOpen);

            var btnClose = DialogUi.Btn("关闭");
            btnClose.MinWidth = 60;
            btnClose.IsCancel = true;
            btnClose.Click += (_, _) => Close();
            buttons.Children.Add(btnClose);

            Grid.SetColumn(buttons, 1);
            barGrid.Children.Add(buttons);
            bar.Child = barGrid;
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);

            // 顶部：类别切换 + 搜索
            var top = new Border { Padding = new Thickness(12, 10, 12, 6) };
            var topPanel = new StackPanel { Orientation = Orientation.Vertical };
            var filterRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (DbOpsKind kind in new[] { DbOpsKind.Trigger, DbOpsKind.Procedure, DbOpsKind.Function, DbOpsKind.Event })
            {
                DbOpsKind captured = kind;
                var btn = DialogUi.Btn(DbOpsCatalog.Label(kind));
                btn.MinWidth = 84;
                btn.Margin = new Thickness(0, 0, 6, 0);
                AutomationProperties.SetAutomationId(btn, "dbOpsKind" + kind);
                btn.Click += (_, _) => SwitchKind(captured);
                _kindButtons[kind] = btn;
                filterRow.Children.Add(btn);
            }
            _search = ToolUi.MakeField("搜索名称…", 240, new Thickness(6, 0, 0, 0));
            AutomationProperties.SetAutomationId(_search.Edit, "dbOpsSearch");
            _search.Edit.TextChanged += (_, _) => RebuildList(null);
            filterRow.Children.Add(_search);
            topPanel.Children.Add(filterRow);

            var hint = ToolUi.MakeHint(session.ReadOnly
                    ? "只读连接：可以查看定义，不能新建、保存或删除运维对象。"
                    : "SHOW CREATE 得到的是库里的当前定义；修改后点「保存」会先 DROP 再 CREATE（MySQL 不支持 CREATE OR REPLACE 过程类对象），失败时尝试用原定义重建。",
                new Thickness(0, 6, 0, 0));
            hint.TextWrapping = TextWrapping.Wrap;
            hint.TextTrimming = TextTrimming.None;
            topPanel.Children.Add(hint);
            top.Child = topPanel;
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            // 中部：列表 + 定义编辑
            var center = new Grid { Margin = new Thickness(12, 0, 12, 12) };
            center.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 220 });
            center.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            center.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 300 });

            _list = new ListBox
            {
                BorderThickness = new Thickness(1),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetAutomationId(_list, "dbOpsList");
            _list.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            _list.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            _list.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            _list.SetResourceReference(Control.BorderBrushProperty, "Tk.Border");
            _list.SelectionChanged += OnListSelectionChanged;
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

            _preview = ToolUi.MakeEditor(readOnly: false);
            _preview.TextWrapping = TextWrapping.NoWrap;
            _preview.IsReadOnly = session.ReadOnly;
            AutomationProperties.SetAutomationId(_preview, "dbOpsPreview");
            _preview.SetResourceReference(Control.FontFamilyProperty, "Tk.FontMono");
            _preview.SetResourceReference(Control.FontSizeProperty, "Tk.FontSizeMono");
            _preview.TextChanged += (_, _) => UpdateButtons();
            var previewHost = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Child = _preview
            };
            previewHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            previewHost.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            Grid.SetColumn(previewHost, 2);
            center.Children.Add(previewHost);

            root.Children.Add(center);
            Content = root;

            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    if (_btnSave.IsEnabled) OnSaveClickAsync().ContinueWith(_ => { });
                    e.Handled = true;
                }
            };
            Closing += (_, e) =>
            {
                if (IsDirty && Alert.ShowConfirm(this, "当前对象有未保存的修改，关闭后会丢弃。确定关闭？", "未保存的修改")
                    != MessageBoxResult.Yes)
                    e.Cancel = true;
            };

            UpdateKindButtons();
            UpdateButtons();
            Loaded += (_, _) => _ = LoadListAsync(null);
        }

        private bool IsDirty => _isNew || _preview.Text != _originalDdl;

        private void OnListSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelection) return;
            if (!ReferenceEquals(_list.SelectedItem, _previewItem) && IsDirty)
            {
                if (Alert.ShowConfirm(this, "当前对象有未保存的修改，切换后会丢弃。是否继续？", "未保存的修改")
                    != MessageBoxResult.Yes)
                {
                    _suppressSelection = true;
                    _list.SelectedItem = _previewItem;
                    _suppressSelection = false;
                    UpdateButtons();
                    return;
                }
            }
            if (_list.SelectedItem is ListBoxItem item)
                _ = LoadDdlForAsync(item);
            else
                ClearEditor();
        }

        private void ClearEditor()
        {
            _previewItem = null;
            _currentName = "";
            _originalDdl = "";
            _isNew = false;
            _preview.Text = "";
            UpdateButtons();
        }

        private void SwitchKind(DbOpsKind kind)
        {
            if (_kind == kind) return;
            if (IsDirty &&
                Alert.ShowConfirm(this, "当前对象有未保存的修改，切换类型后会丢弃。是否继续？", "未保存的修改")
                != MessageBoxResult.Yes)
                return;
            _kind = kind;
            _isNew = false;
            _originalDdl = "";
            _currentName = "";
            _previewItem = null;
            _preview.Text = "";
            UpdateKindButtons();
            UpdateButtons();
            _ = LoadListAsync(null);
        }

        private void UpdateKindButtons()
        {
            foreach (var kv in _kindButtons)
                kv.Value.SetResourceReference(Control.BackgroundProperty,
                    kv.Key == _kind ? "Tk.Selection" : "Tk.Surface");
        }

        private async Task LoadListAsync(string? selectName)
        {
            if (_loading) return;
            _loading = true;
            _listResult = null;
            SetMuted("正在读取" + DbOpsCatalog.Label(_kind) + "列表…");
            UpdateButtons();
            try
            {
                string sql = DbOpsCatalog.ListSql(_kind, _database);
                var execution = await _gate.RunAsync(c => _session.ExecuteSqlAsync(sql, 1000, c),
                    CancellationToken.None);
                var statement = execution.Statements.Count > 0 ? execution.Statements[0] : null;
                if (statement == null)
                {
                    SetDanger("读取失败：没有返回结果");
                }
                else if (statement.Error.Length > 0)
                {
                    SetDanger("读取失败：" + FirstLine(statement.Error));
                    _lblStatus.ToolTip = statement.Error;
                }
                else
                {
                    _listResult = statement.Result;
                }
            }
            catch (Exception ex)
            {
                SetDanger("读取失败：" + FirstLine(ex.Message));
                _lblStatus.ToolTip = ex.Message;
            }
            finally
            {
                _loading = false;
            }
            RebuildList(selectName);
        }

        private void RebuildList(string? selectName)
        {
            string keyword = (_search.Edit.Text ?? "").Trim();
            _suppressSelection = true;
            _list.Items.Clear();
            ListBoxItem? first = null;
            ListBoxItem? pick = null;
            int shown = 0;
            if (_listResult != null)
            {
                foreach (object?[] row in _listResult.Rows)
                {
                    if (row.Length == 0 || DbValueFormatter.IsNull(row[0])) continue;
                    string name = DbValueFormatter.Format(row[0]);
                    string detail = DbOpsCatalog.Describe(_listResult, row);
                    if (keyword.Length > 0 &&
                        name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0 &&
                        detail.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    var panel = new StackPanel { Orientation = Orientation.Vertical };
                    var title = new TextBlock
                    {
                        Text = name,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    title.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
                    title.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                    title.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
                    panel.Children.Add(title);
                    if (detail.Length > 0)
                    {
                        var sub = new TextBlock
                        {
                            Text = detail,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            ToolTip = detail
                        };
                        sub.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                        sub.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                        sub.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
                        panel.Children.Add(sub);
                    }
                    var item = new ListBoxItem
                    {
                        Content = panel,
                        Tag = name,
                        Padding = new Thickness(4, 3, 4, 3)
                    };
                    _list.Items.Add(item);
                    if (first == null) first = item;
                    if (selectName != null &&
                        string.Equals(name, selectName, StringComparison.OrdinalIgnoreCase))
                        pick = item;
                    shown++;
                }
            }
            ListBoxItem? target = pick ?? first;
            _list.SelectedItem = target;
            _suppressSelection = false;
            UpdateListStatus(shown, keyword.Length > 0);
            UpdateButtons();
            if (target != null)
            {
                _previewItem = target;
                _ = LoadDdlForAsync(target);
            }
            else
            {
                ClearEditor();
            }
        }

        private void UpdateListStatus(int shown, bool filtered)
        {
            if (_loading || _listResult == null) return;
            int total = _listResult.Rows.Count;
            if (total == 0)
            {
                SetMuted("没有" + DbOpsCatalog.Label(_kind));
            }
            else if (filtered && shown != total)
            {
                SetMuted($"筛选出 {shown} / {total} 个{DbOpsCatalog.Label(_kind)}");
            }
            else
            {
                SetMuted($"共 {total} 个{DbOpsCatalog.Label(_kind)}");
            }
        }

        private async Task LoadDdlForAsync(ListBoxItem item)
        {
            if (item.Tag is not string name) return;
            if (_loadingDdl) return;
            _loadingDdl = true;
            _previewItem = item;
            _currentName = name;
            _isNew = false;
            _originalDdl = "";
            _preview.IsReadOnly = true;
            _preview.Text = "";
            UpdateButtons();
            string error = "";
            string? ddl = null;
            try
            {
                string sql = DbOpsCatalog.ShowCreateSql(_kind, _database, name);
                var execution = await _gate.RunAsync(c => _session.ExecuteSqlAsync(sql, 1, c),
                    CancellationToken.None);
                var statement = execution.Statements.Count > 0 ? execution.Statements[0] : null;
                if (statement == null) error = "没有返回结果";
                else if (statement.Error.Length > 0) error = statement.Error;
                else ddl = DbOpsCatalog.ExtractDdl(statement.Result);
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            if (!ReferenceEquals(_previewItem, item))
            {
                _loadingDdl = false;
                return;
            }
            if (error.Length > 0)
            {
                _originalDdl = "";
                _preview.Text = "读取定义失败：\r\n" + error;
                SetDanger("读取定义失败：" + FirstLine(error));
                _lblStatus.ToolTip = error;
            }
            else
            {
                _originalDdl = ddl ?? "";
                _preview.Text = _originalDdl.Length > 0
                    ? _originalDdl
                    : "（结果里没有定义列（Create … 或 SQL Original Statement），可能权限不足或对象类型不支持；可直接在此输入定义后保存）";
                if (_originalDdl.Length == 0)
                    SetMuted("未读取到定义文本，可直接编辑后保存");
                else
                    UpdateListStatus(ShownCount(), (_search.Edit.Text ?? "").Trim().Length > 0);
            }
            _preview.CaretIndex = 0;
            _preview.ScrollToHome();
            _preview.IsReadOnly = _session.ReadOnly;
            _loadingDdl = false;
            UpdateButtons();
        }

        private int ShownCount()
        {
            int count = 0;
            foreach (object item in _list.Items)
                if (item is ListBoxItem) count++;
            return count;
        }

        private void UpdateButtons()
        {
            bool readOnly = _session.ReadOnly;
            bool busy = _loading || _loadingDdl;
            bool hasName = _currentName.Length > 0;
            bool dirty = IsDirty;
            _btnRefresh.IsEnabled = !_loading;
            _btnNew.IsEnabled = !busy && !readOnly;
            _btnSave.IsEnabled = !busy && !readOnly && dirty && hasName && _preview.Text.Trim().Length > 0;
            _btnDelete.IsEnabled = !busy && !readOnly && !_isNew && hasName;
            _btnCopy.IsEnabled = !_loadingDdl && _preview.Text.Length > 0;
            _btnOpen.IsEnabled = !_loadingDdl && _preview.Text.Trim().Length > 0 && _openInSqlTab != null;

            string tip = readOnly ? "只读连接不允许新建、保存或删除运维对象" : "";
            _btnNew.ToolTip = tip.Length > 0 ? tip : "新建" + DbOpsCatalog.Label(_kind) + "：填入模板后点「保存」创建";
            if (tip.Length > 0)
            {
                _btnSave.ToolTip = tip;
                _btnDelete.ToolTip = tip;
            }
            else
            {
                _btnSave.ToolTip = "Ctrl+S：按当前编辑器内容保存（现有对象先 DROP 再 CREATE）";
                _btnDelete.ToolTip = "删除选中的" + DbOpsCatalog.Label(_kind);
            }
        }

        private bool EnsureWritable()
        {
            if (_session.ReadOnly)
            {
                SetDanger("只读连接不允许修改运维对象");
                return false;
            }
            return true;
        }

        private void OnNewClick()
        {
            if (!EnsureWritable() || _loading || _loadingDdl) return;
            if (IsDirty && Alert.ShowConfirm(this, "当前对象有未保存的修改，新建后会丢弃。是否继续？", "未保存的修改")
                != MessageBoxResult.Yes)
                return;
            string kindLabel = DbOpsCatalog.Label(_kind);
            string? input = InputDialog.Prompt(this, "新建" + kindLabel,
                $"在库 {_database} 中新建{kindLabel}，请输入对象名称：", "");
            if (input == null) return;
            string name = input.Trim();
            if (name.Length == 0)
            {
                SetDanger("对象名称不能为空");
                return;
            }
            if (name.Length > 64)
            {
                SetDanger("对象名称最长 64 个字符");
                return;
            }
            if (name.IndexOfAny(new[] { '.', '`', '\0' }) >= 0)
            {
                SetDanger("对象名称不能包含 . 或反引号");
                return;
            }
            if (ExistsInList(name))
            {
                SetDanger($"已存在同名{kindLabel}：{name}");
                return;
            }

            _suppressSelection = true;
            _list.SelectedItem = null;
            _suppressSelection = false;
            _previewItem = null;
            _isNew = true;
            _originalDdl = "";
            _currentName = name;
            _preview.IsReadOnly = false;
            _preview.Text = DbOpsCatalog.NewTemplate(_kind, _database, name);
            _preview.CaretIndex = 0;
            _preview.ScrollToHome();
            _preview.Focus();
            SetMuted($"新建{kindLabel} {name}：已填入模板，改完点「保存」创建");
            UpdateButtons();
        }

        private bool ExistsInList(string name)
        {
            if (_listResult == null) return false;
            foreach (object?[] row in _listResult.Rows)
            {
                if (row.Length == 0 || DbValueFormatter.IsNull(row[0])) continue;
                if (string.Equals(DbValueFormatter.Format(row[0]), name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private async Task OnSaveClickAsync()
        {
            if (!EnsureWritable() || _loading || _loadingDdl) return;
            string definition = (_preview.Text ?? "").Trim();
            if (!DbOpsCatalog.ValidateDefinition(definition, out string validationError))
            {
                SetDanger(validationError);
                return;
            }
            if (_currentName.Length == 0)
            {
                SetDanger("请先选中一个对象，或点「新建…」");
                return;
            }
            string kindLabel = DbOpsCatalog.Label(_kind);
            string target = _database + "." + _currentName;

            if (_isNew)
            {
                try
                {
                    _loadingDdl = true;
                    UpdateButtons();
                    await _gate.RunAsync(c => _session.ExecuteRawAsync(definition, 1, c), CancellationToken.None);
                    _isNew = false;
                    _originalDdl = definition;
                    SetSuccess($"已创建{kindLabel}：{target}");
                    _loadingDdl = false;
                    await LoadListAsync(_currentName);
                }
                catch (Exception ex)
                {
                    _loadingDdl = false;
                    SetDanger($"创建{kindLabel}失败：" + FirstLine(ex.Message));
                    _lblStatus.ToolTip = ex.Message;
                    Alert.ShowError(this, $"创建{kindLabel}失败：\n" + ex.Message, "创建失败", ex);
                    UpdateButtons();
                }
                return;
            }

            string original = _originalDdl;
            string dropSql = DbOpsCatalog.DropSql(_kind, _database, _currentName);
            if (Alert.ShowConfirm(this,
                    $"保存将先删除再重建 {kindLabel} {target}（MySQL 不支持 CREATE OR REPLACE 过程类对象）。\n\n" +
                    "若创建失败，会自动尝试用原定义重建；是否继续？",
                    "保存" + kindLabel) != MessageBoxResult.Yes)
            {
                SetMuted("已取消保存");
                return;
            }

            bool restored = false;
            string restoreError = "";
            _loadingDdl = true;
            UpdateButtons();
            SetMuted($"正在保存{kindLabel} {target}…");
            try
            {
                await _gate.RunAsync(async c =>
                {
                    await _session.ExecuteRawAsync(dropSql, 1, c);
                    try
                    {
                        await _session.ExecuteRawAsync(definition, 1, c);
                    }
                    catch (Exception createEx)
                    {
                        if (original.Length > 0)
                        {
                            try
                            {
                                await _session.ExecuteRawAsync(original, 1, c);
                                restored = true;
                            }
                            catch (Exception restoreEx)
                            {
                                restoreError = "自动恢复原定义失败：" + FirstLine(restoreEx.Message);
                            }
                        }
                        throw new DbQueryException("创建失败：" + createEx.Message, createEx);
                    }
                }, CancellationToken.None);
                _loadingDdl = false;
                _originalDdl = definition;
                _isNew = false;
                SetSuccess($"已保存{kindLabel}：{target}（已删除并重建）");
                await LoadListAsync(_currentName);
            }
            catch (Exception ex)
            {
                _loadingDdl = false;
                string detail = FirstLine(ex.Message);
                if (restored) SetDanger($"保存失败（已自动恢复原定义）：{detail}");
                else if (restoreError.Length > 0) SetDanger($"保存失败，且{restoreError}");
                else SetDanger($"保存失败：{detail}");
                _lblStatus.ToolTip = ex.Message;
                string extra = restored ? "\n\n已自动尝试用原定义恢复。" :
                    restoreError.Length > 0 ? "\n\n" + restoreError : "";
                Alert.ShowError(this, $"保存{kindLabel}失败：\n" + ex.Message + extra, "保存失败", ex);
                UpdateButtons();
            }
        }

        private async Task OnDeleteClickAsync()
        {
            if (!EnsureWritable() || _loading || _loadingDdl || _isNew || _currentName.Length == 0) return;
            string kindLabel = DbOpsCatalog.Label(_kind);
            string target = _database + "." + _currentName;
            if (Alert.ShowConfirm(this, $"确定删除{kindLabel} {target}？此操作不可恢复。", "删除" + kindLabel)
                != MessageBoxResult.Yes)
            {
                SetMuted("已取消删除");
                return;
            }
            string sql = DbOpsCatalog.DropSql(_kind, _database, _currentName);
            _loadingDdl = true;
            UpdateButtons();
            try
            {
                await _gate.RunAsync(c => _session.ExecuteRawAsync(sql, 1, c), CancellationToken.None);
                _loadingDdl = false;
                _isNew = false;
                _currentName = "";
                _originalDdl = "";
                _previewItem = null;
                _preview.Text = "";
                SetSuccess($"已删除{kindLabel}：{target}");
                await LoadListAsync(null);
            }
            catch (Exception ex)
            {
                _loadingDdl = false;
                SetDanger($"删除{kindLabel}失败：" + FirstLine(ex.Message));
                _lblStatus.ToolTip = ex.Message;
                Alert.ShowError(this, $"删除{kindLabel}失败：\n" + ex.Message, "删除失败", ex);
                UpdateButtons();
            }
        }

        private void CopyDdl()
        {
            string text = _preview.Text ?? "";
            if (text.Length == 0) return;
            try
            {
                Clipboard.SetText(text);
                SetSuccess("已复制当前定义文本到剪贴板");
            }
            catch (Exception ex)
            {
                SetDanger("复制失败：" + FirstLine(ex.Message));
            }
        }

        private void OpenInSqlTab()
        {
            string text = (_preview.Text ?? "").Trim();
            if (text.Length == 0 || _openInSqlTab == null) return;
            _openInSqlTab(DbOpsCatalog.WrapForEditor(text));
            Close();
        }

        private void SetMuted(string text)
        {
            _lblStatus.Text = text;
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
        }

        private void SetSuccess(string text)
        {
            _lblStatus.Text = text;
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.SuccessFg");
        }

        private void SetDanger(string text)
        {
            _lblStatus.Text = text;
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
        }

        private static string FirstLine(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int nl = text.IndexOfAny(new[] { '\r', '\n' });
            return nl < 0 ? text : text[..nl].TrimEnd('\r');
        }

        public static void Show(Window? owner, DbMysqlSession session, DbSessionGate gate, string database,
            Action<string>? openInSqlTab = null, DbOpsKind kind = DbOpsKind.Trigger)
        {
            var dlg = new DbOpsDialog(session, gate, database, openInSqlTab, kind);
            if (owner != null)
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            dlg.ShowDialog();
        }
    }
}
