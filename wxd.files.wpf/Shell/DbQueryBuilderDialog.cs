using System;
using System.Collections.Generic;
using System.Globalization;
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
    /// <summary>查询构建器读取库表与列的数据来源；生产走 DbMysqlSession，UI 自检可注入演示数据。</summary>
    internal interface IDbQuerySchemaSource
    {
        Task<List<DbTableInfo>> GetTablesAsync(string database, CancellationToken ct);
        Task<List<DbColumnInfo>> GetColumnsAsync(string database, string table, CancellationToken ct);
    }

    /// <summary>
    /// 查询构建器：选择数据库 → 勾选表 / 视图 → 勾选列（可设别名、聚合、排序）→ 实时预览 SELECT，
    /// 可插入当前 SQL 页签或新建页签。只生成 SQL，不自动执行；只读连接同样可用。
    /// 多表按 FROM `db`.`a`, `db`.`b` 生成，JOIN 条件由用户插入后自行补充。
    /// </summary>
    internal sealed class DbQueryBuilderDialog : Window
    {
        private sealed class ColumnRow
        {
            public DbColumnInfo Info = new();
            public bool Selected;
            public string Alias = "";
            public string Aggregate = "";
            public string Sort = "";
        }

        private sealed class SelectedTable
        {
            public DbTableInfo Info = new();
            public string Alias = "";
            public List<ColumnRow> Columns = new();
        }

        private sealed class SessionSchemaSource : IDbQuerySchemaSource
        {
            private readonly DbMysqlSession _session;
            private readonly DbSessionGate _gate;

            public SessionSchemaSource(DbMysqlSession session, DbSessionGate gate)
            {
                _session = session;
                _gate = gate;
            }

            public Task<List<DbTableInfo>> GetTablesAsync(string database, CancellationToken ct)
                => _gate.RunAsync(c => _session.GetTablesAsync(database, c), ct);

            public Task<List<DbColumnInfo>> GetColumnsAsync(string database, string table, CancellationToken ct)
                => _gate.RunAsync(c => _session.GetColumnsAsync(database, table, c), ct);
        }

        private readonly IDbQuerySchemaSource _source;
        private readonly ComboBox _dbCombo;
        private readonly ToolField _search;
        private readonly ListBox _tableList;
        private readonly StackPanel _columnsPanel;
        private readonly TextBox _preview;
        private readonly TextBlock _lblStatus;
        private readonly Button _btnInsert;
        private readonly Button _btnNewTab;
        private readonly CheckBox _chkDistinct;
        private readonly CheckBox _chkLimit;
        private readonly ToolField _limitField;
        private readonly List<SelectedTable> _selected = new();
        private List<DbTableInfo> _tables = new();
        private int _loadVersion;
        private string? _pendingPreselect;
        private bool _suppressDbChange;
        private string _sql = "";

        public string ResultSql => _sql;
        public bool ResultNewTab { get; private set; }

        private DbQueryBuilderDialog(IDbQuerySchemaSource source, IReadOnlyList<string> databases,
            string? currentDatabase, string? initialTable)
        {
            _source = source;
            _pendingPreselect = string.IsNullOrWhiteSpace(initialTable) ? null : initialTable!.Trim();

            Title = "构建查询";
            Width = 1040;
            Height = 660;
            MinWidth = 720;
            MinHeight = 460;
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
            ApplyText(_lblStatus, "Tk.Muted");
            AutomationProperties.SetAutomationId(_lblStatus, "dbQueryStatus");
            Grid.SetColumn(_lblStatus, 0);
            barGrid.Children.Add(_lblStatus);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            var btnCancel = DialogUi.Btn("取消");
            btnCancel.MinWidth = 64;
            btnCancel.Margin = new Thickness(0, 0, 8, 0);
            btnCancel.IsCancel = true;
            AutomationProperties.SetAutomationId(btnCancel, "dbQueryCancel");
            btnCancel.Click += (_, _) => Close();
            buttons.Children.Add(btnCancel);

            _btnNewTab = DialogUi.Btn("新建查询页签");
            _btnNewTab.MinWidth = 108;
            _btnNewTab.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnNewTab, "dbQueryNewTab");
            _btnNewTab.Click += (_, _) => Submit(newTab: true);
            buttons.Children.Add(_btnNewTab);

            _btnInsert = DialogUi.Btn("插入当前页签", primary: true);
            _btnInsert.MinWidth = 108;
            AutomationProperties.SetAutomationId(_btnInsert, "dbQueryInsert");
            _btnInsert.Click += (_, _) => Submit(newTab: false);
            buttons.Children.Add(_btnInsert);

            Grid.SetColumn(buttons, 1);
            barGrid.Children.Add(buttons);
            bar.Child = barGrid;
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);

            // 顶部：数据库与搜索
            var top = new Border { Padding = new Thickness(12, 10, 12, 6) };
            var filters = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var dbLabel = ToolUi.MakeLabel("数据库", muted: true, margin: new Thickness(0, 0, 8, 0));
            dbLabel.VerticalAlignment = VerticalAlignment.Center;
            filters.Children.Add(dbLabel);
            _dbCombo = ToolUi.MakeCombo(220, new Thickness(0, 0, 12, 0), databases ?? Array.Empty<string>());
            AutomationProperties.SetAutomationId(_dbCombo, "dbQueryDatabase");
            _dbCombo.SelectionChanged += (_, _) =>
            {
                if (_suppressDbChange) return;
                _pendingPreselect = null;
                _ = LoadTablesAsync();
            };
            filters.Children.Add(_dbCombo);

            _search = ToolUi.MakeField("搜索表 / 视图…", 220, new Thickness(0, 0, 12, 0));
            AutomationProperties.SetAutomationId(_search.Edit, "dbQuerySearch");
            _search.Edit.TextChanged += (_, _) => RebuildTableList();
            filters.Children.Add(_search);

            var hint = ToolUi.MakeHint("勾选表与列即可生成 SELECT，只生成不执行；查询限定在所选数据库", new Thickness(0));
            filters.Children.Add(hint);
            top.Child = filters;
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            // 中部：左表右列 + 预览
            var center = new Grid { Margin = new Thickness(12, 0, 12, 12) };
            center.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250, GridUnitType.Pixel), MinWidth = 180 });
            center.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            center.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 380 });

            var leftPanel = new DockPanel { LastChildFill = true };
            var leftTitle = ToolUi.MakeLabel("表 / 视图", muted: true, margin: new Thickness(0, 0, 0, 6));
            DockPanel.SetDock(leftTitle, Dock.Top);
            leftPanel.Children.Add(leftTitle);
            _tableList = new ListBox
            {
                BorderThickness = new Thickness(1),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetAutomationId(_tableList, "dbQueryTables");
            _tableList.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            _tableList.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            _tableList.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            _tableList.SetResourceReference(Control.BorderBrushProperty, "Tk.Border");
            leftPanel.Children.Add(_tableList);
            Grid.SetColumn(leftPanel, 0);
            center.Children.Add(leftPanel);

            var splitter = new GridSplitter
            {
                Width = 8,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Background = Brushes.Transparent
            };
            Grid.SetColumn(splitter, 1);
            center.Children.Add(splitter);

            var rightGrid = new Grid();
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 });
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(170) });

            var options = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6)
            };
            _chkDistinct = ToolUi.MakeCheckBox("DISTINCT");
            AutomationProperties.SetAutomationId(_chkDistinct, "dbQueryDistinct");
            _chkDistinct.Click += (_, _) => UpdatePreview();
            options.Children.Add(_chkDistinct);

            _chkLimit = ToolUi.MakeCheckBox("限制行数");
            _chkLimit.IsChecked = true;
            _chkLimit.Margin = new Thickness(6, 0, 6, 0);
            AutomationProperties.SetAutomationId(_chkLimit, "dbQueryLimitOn");
            _chkLimit.Click += (_, _) => { UpdateLimitEnabled(); UpdatePreview(); };
            options.Children.Add(_chkLimit);

            _limitField = ToolUi.MakeField("100", 80, new Thickness(0, 0, 8, 0));
            _limitField.Edit.Text = "100";
            AutomationProperties.SetAutomationId(_limitField.Edit, "dbQueryLimit");
            _limitField.Edit.TextChanged += (_, _) => UpdatePreview();
            options.Children.Add(_limitField);

            var optionsHint = ToolUi.MakeHint("列右侧可选择聚合与排序；未勾选列时生成 *", new Thickness(0));
            options.Children.Add(optionsHint);
            Grid.SetRow(options, 0);
            rightGrid.Children.Add(options);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            _columnsPanel = new StackPanel();
            scroll.Content = _columnsPanel;
            var columnsHost = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Padding = new Thickness(8),
                Child = scroll
            };
            columnsHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            columnsHost.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            Grid.SetRow(columnsHost, 1);
            rightGrid.Children.Add(columnsHost);

            var previewLabel = ToolUi.MakeLabel("SQL 预览（插入后仍需自行核对；多表请补充 JOIN 条件）", muted: true,
                margin: new Thickness(0, 8, 0, 4));
            Grid.SetRow(previewLabel, 2);
            rightGrid.Children.Add(previewLabel);

            _preview = ToolUi.MakeEditor(readOnly: true);
            _preview.TextWrapping = TextWrapping.NoWrap;
            AutomationProperties.SetAutomationId(_preview, "dbQueryPreview");
            var previewHost = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Child = _preview
            };
            previewHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            previewHost.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            Grid.SetRow(previewHost, 3);
            rightGrid.Children.Add(previewHost);

            Grid.SetColumn(rightGrid, 2);
            center.Children.Add(rightGrid);
            root.Children.Add(center);

            Content = root;
            UpdateLimitEnabled();
            UpdatePreview();
            RebuildColumns();

            Loaded += (_, _) =>
            {
                if (_dbCombo.Items.Count == 0)
                {
                    SetDanger("没有可用的数据库，请先连接并选择数据库");
                    return;
                }
                object? initial = null;
                string preferred = (currentDatabase ?? "").Trim();
                if (preferred.Length > 0)
                {
                    foreach (object item in _dbCombo.Items)
                    {
                        if (string.Equals(item as string, preferred, StringComparison.OrdinalIgnoreCase))
                        {
                            initial = item;
                            break;
                        }
                    }
                }
                if (initial == null) initial = _dbCombo.Items[0];
                _suppressDbChange = true;
                _dbCombo.SelectedItem = initial;
                _suppressDbChange = false;
                _ = LoadTablesAsync();
            };
        }

        private string? SelectedDatabase() => _dbCombo.SelectedItem as string;

        private async Task LoadTablesAsync()
        {
            string? database = SelectedDatabase();
            int version = ++_loadVersion;
            _selected.Clear();
            _tables = new List<DbTableInfo>();
            RebuildTableList();
            RebuildColumns();
            UpdatePreview();
            if (string.IsNullOrEmpty(database))
            {
                SetMuted("请选择数据库");
                return;
            }
            SetMuted("正在读取表列表…");
            try
            {
                List<DbTableInfo> tables = await _source.GetTablesAsync(database!, CancellationToken.None);
                if (version != _loadVersion) return;
                _tables = tables;
                RebuildTableList();
                SetMuted(tables.Count == 0 ? "该库没有表或视图" : $"共 {tables.Count} 张表 / 视图；勾选表后读取列");
                string? preselect = _pendingPreselect;
                _pendingPreselect = null;
                if (preselect != null)
                {
                    DbTableInfo? match = _tables.Find(
                        t => string.Equals(t.Name, preselect, StringComparison.OrdinalIgnoreCase));
                    if (match != null) await AddTableAsync(match, version);
                }
            }
            catch (Exception ex)
            {
                if (version != _loadVersion) return;
                SetDanger("读取表列表失败：" + FirstLine(ex.Message));
            }
        }

        private async Task AddTableAsync(DbTableInfo info, int version)
        {
            string? database = SelectedDatabase();
            if (string.IsNullOrEmpty(database)) return;
            if (_selected.Any(s => string.Equals(s.Info.Name, info.Name, StringComparison.OrdinalIgnoreCase))) return;

            var selected = new SelectedTable { Info = info };
            _selected.Add(selected);
            RebuildTableList();
            RebuildColumns();
            UpdatePreview();
            SetMuted("正在读取 " + info.Name + " 的列…");
            try
            {
                List<DbColumnInfo> columns = await _source.GetColumnsAsync(database!, info.Name, CancellationToken.None);
                if (version != _loadVersion || !_selected.Contains(selected)) return;
                selected.Columns = columns.Select(c => new ColumnRow { Info = c }).ToList();
                RebuildColumns();
                UpdatePreview();
                UpdateStatusSummary();
            }
            catch (Exception ex)
            {
                if (version != _loadVersion || !_selected.Contains(selected)) return;
                RebuildColumns();
                UpdatePreview();
                SetDanger($"读取 {info.Name} 的列失败：" + FirstLine(ex.Message));
            }
        }

        private void RemoveTable(string name)
        {
            _selected.RemoveAll(s => string.Equals(s.Info.Name, name, StringComparison.OrdinalIgnoreCase));
            RebuildTableList();
            RebuildColumns();
            UpdatePreview();
            UpdateStatusSummary();
        }

        private void RebuildTableList()
        {
            string keyword = (_search.Edit.Text ?? "").Trim();
            _tableList.Items.Clear();
            foreach (DbTableInfo info in _tables)
            {
                if (keyword.Length > 0 && info.Name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0) continue;
                DbTableInfo captured = info;
                bool isSelected = _selected.Any(
                    s => string.Equals(s.Info.Name, info.Name, StringComparison.OrdinalIgnoreCase));
                var check = ToolUi.MakeCheckBox(info.IsView ? info.Name + "（视图）" : info.Name);
                check.IsChecked = isSelected;
                AutomationProperties.SetAutomationId(check, "dbQueryTable_" + info.Name);
                check.Click += (_, _) =>
                {
                    if (check.IsChecked == true) _ = AddTableAsync(captured, _loadVersion);
                    else RemoveTable(captured.Name);
                };
                _tableList.Items.Add(new ListBoxItem
                {
                    Content = check,
                    Tag = info,
                    Padding = new Thickness(6, 3, 6, 3)
                });
            }
        }

        private void RebuildColumns()
        {
            _columnsPanel.Children.Clear();
            if (_selected.Count == 0)
            {
                _columnsPanel.Children.Add(ToolUi.MakeLabel("从左侧勾选表或视图，列会按表分组显示", muted: true,
                    margin: new Thickness(0, 4, 0, 4)));
                return;
            }
            foreach (SelectedTable selected in _selected)
            {
                var stack = new StackPanel();
                var header = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 6)
                };
                header.Children.Add(ToolUi.MakeLabel(
                    (selected.Info.IsView ? "视图 " : "表 ") + selected.Info.Name,
                    bold: true, margin: new Thickness(0, 0, 10, 0)));
                var aliasLabel = ToolUi.MakeLabel("别名", muted: true, margin: new Thickness(0, 0, 6, 0));
                header.Children.Add(aliasLabel);
                var tableAlias = ToolUi.MakeField("可选", 100, new Thickness(0));
                tableAlias.Edit.Text = selected.Alias;
                AutomationProperties.SetAutomationId(tableAlias.Edit, "dbQueryTableAlias_" + selected.Info.Name);
                tableAlias.Edit.TextChanged += (_, _) =>
                {
                    selected.Alias = (tableAlias.Edit.Text ?? "").Trim();
                    UpdatePreview();
                };
                header.Children.Add(tableAlias);
                stack.Children.Add(header);

                if (selected.Columns.Count == 0)
                {
                    stack.Children.Add(ToolUi.MakeLabel("（正在读取列，或该表没有列）", muted: true,
                        margin: new Thickness(0, 2, 0, 2)));
                }
                else
                {
                    foreach (ColumnRow row in selected.Columns)
                    {
                        ColumnRow captured = row;
                        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(126) });
                        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(102) });
                        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(94) });

                        var check = ToolUi.MakeCheckBox(row.Info.Name);
                        check.ToolTip = string.IsNullOrEmpty(row.Info.ColumnType)
                            ? row.Info.Name
                            : row.Info.ColumnType + (row.Info.AllowNull ? " NULL" : " NOT NULL");
                        check.IsChecked = row.Selected;
                        AutomationProperties.SetAutomationId(check,
                            "dbQueryCol_" + selected.Info.Name + "_" + row.Info.Name);
                        check.Click += (_, _) =>
                        {
                            captured.Selected = check.IsChecked == true;
                            UpdatePreview();
                        };
                        Grid.SetColumn(check, 0);
                        grid.Children.Add(check);

                        var aliasField = ToolUi.MakeField("别名", 100, new Thickness(0, 0, 6, 0));
                        aliasField.Edit.Text = row.Alias;
                        AutomationProperties.SetAutomationId(aliasField.Edit,
                            "dbQueryColAlias_" + selected.Info.Name + "_" + row.Info.Name);
                        aliasField.Edit.TextChanged += (_, _) =>
                        {
                            captured.Alias = (aliasField.Edit.Text ?? "").Trim();
                            UpdatePreview();
                        };
                        Grid.SetColumn(aliasField, 1);
                        grid.Children.Add(aliasField);

                        var aggregate = ToolUi.MakeCombo(96, new Thickness(0, 0, 6, 0),
                            new[] { "（无）", "COUNT", "SUM", "AVG", "MIN", "MAX" });
                        aggregate.SelectedIndex = AggregateIndex(row.Aggregate);
                        AutomationProperties.SetAutomationId(aggregate,
                            "dbQueryColAgg_" + selected.Info.Name + "_" + row.Info.Name);
                        aggregate.SelectionChanged += (_, _) =>
                        {
                            captured.Aggregate = aggregate.SelectedIndex <= 0
                                ? ""
                                : DbQueryBuilderCatalog.Aggregates[aggregate.SelectedIndex - 1];
                            UpdatePreview();
                        };
                        Grid.SetColumn(aggregate, 2);
                        grid.Children.Add(aggregate);

                        var sort = ToolUi.MakeCombo(88, new Thickness(0), new[] { "不排序", "ASC", "DESC" });
                        sort.SelectedIndex = SortIndex(row.Sort);
                        AutomationProperties.SetAutomationId(sort,
                            "dbQueryColSort_" + selected.Info.Name + "_" + row.Info.Name);
                        sort.SelectionChanged += (_, _) =>
                        {
                            captured.Sort = sort.SelectedIndex == 1 ? "ASC" : (sort.SelectedIndex == 2 ? "DESC" : "");
                            UpdatePreview();
                        };
                        Grid.SetColumn(sort, 3);
                        grid.Children.Add(sort);

                        stack.Children.Add(grid);
                    }
                }

                var group = new Border
                {
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(Theme.P.Radius),
                    Margin = new Thickness(0, 0, 0, 8),
                    Padding = new Thickness(8),
                    Child = stack
                };
                group.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
                group.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
                _columnsPanel.Children.Add(group);
            }
        }

        private static int AggregateIndex(string aggregate)
        {
            if (string.IsNullOrEmpty(aggregate)) return 0;
            for (int i = 0; i < DbQueryBuilderCatalog.Aggregates.Length; i++)
            {
                if (string.Equals(DbQueryBuilderCatalog.Aggregates[i], aggregate, StringComparison.OrdinalIgnoreCase))
                    return i + 1;
            }
            return 0;
        }

        private static int SortIndex(string sort)
        {
            if (string.Equals(sort, "ASC", StringComparison.OrdinalIgnoreCase)) return 1;
            if (string.Equals(sort, "DESC", StringComparison.OrdinalIgnoreCase)) return 2;
            return 0;
        }

        private void UpdateLimitEnabled() => _limitField.IsEnabled = _chkLimit.IsChecked == true;

        private void UpdatePreview()
        {
            string? database = SelectedDatabase();
            var spec = new DbQuerySpec { Distinct = _chkDistinct.IsChecked == true };
            foreach (SelectedTable selected in _selected)
            {
                spec.Tables.Add(new DbQueryTable
                {
                    Database = database ?? "",
                    Name = selected.Info.Name,
                    Alias = selected.Alias,
                    IsView = selected.Info.IsView
                });
                foreach (ColumnRow row in selected.Columns)
                {
                    if (!row.Selected) continue;
                    spec.Columns.Add(new DbQueryColumn
                    {
                        Table = selected.Info.Name,
                        Name = row.Info.Name,
                        Alias = row.Alias,
                        Aggregate = row.Aggregate,
                        Sort = row.Sort
                    });
                }
            }
            if (_chkLimit.IsChecked == true)
            {
                string limitText = (_limitField.Edit.Text ?? "").Trim();
                if (!int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out int limit))
                {
                    ShowPreviewError("行数上限必须是正整数");
                    return;
                }
                spec.Limit = limit;
            }

            string? sql = DbQueryBuilderCatalog.BuildSql(spec, out string error);
            if (sql == null)
            {
                ShowPreviewError(error);
                return;
            }
            _sql = sql;
            _preview.Text = sql;
            _btnInsert.IsEnabled = true;
            _btnNewTab.IsEnabled = true;
            UpdateStatusSummary();
        }

        private void UpdateStatusSummary()
        {
            if (_sql.Length == 0) return;
            int columnCount = _selected.Sum(s => s.Columns.Count(r => r.Selected));
            _lblStatus.Text = $"已生成 SQL（{_selected.Count} 张表，{columnCount} 列）";
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblStatus.ToolTip = null;
        }

        private void ShowPreviewError(string message)
        {
            _sql = "";
            _preview.Text = "-- " + message;
            _lblStatus.Text = message;
            _lblStatus.ToolTip = null;
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
            _btnInsert.IsEnabled = false;
            _btnNewTab.IsEnabled = false;
        }

        private void Submit(bool newTab)
        {
            UpdatePreview();
            if (_sql.Length == 0) return;
            ResultNewTab = newTab;
            DialogResult = true;
        }

        private void SetMuted(string text)
        {
            _lblStatus.Text = text;
            _lblStatus.ToolTip = null;
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
        }

        private void SetDanger(string text)
        {
            _lblStatus.Text = text;
            _lblStatus.ToolTip = null;
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
        }

        private static void ApplyText(TextBlock block, string brushKey)
        {
            block.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            block.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            block.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
        }

        private static string FirstLine(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int idx = text.IndexOfAny(new[] { '\r', '\n' });
            return idx >= 0 ? text[..idx] : text;
        }

        /// <summary>打开查询构建器；取消时返回 null，确认后返回要填入的 SQL 以及是否新建页签。</summary>
        public static (string Sql, bool NewTab)? Show(Window? owner, DbMysqlSession session, DbSessionGate gate,
            IReadOnlyList<string> databases, string? currentDatabase, string? initialTable = null)
            => ShowWithSource(owner, new SessionSchemaSource(session, gate), databases, currentDatabase, initialTable);

        /// <summary>从任意数据来源打开查询构建器（UI 自检注入演示数据用）。</summary>
        internal static (string Sql, bool NewTab)? ShowWithSource(Window? owner, IDbQuerySchemaSource source,
            IReadOnlyList<string> databases, string? currentDatabase, string? initialTable = null)
        {
            var dlg = new DbQueryBuilderDialog(source, databases, currentDatabase, initialTable);
            if (owner != null)
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            if (dlg.ShowDialog() != true || dlg.ResultSql.Length == 0) return null;
            return (dlg.ResultSql, dlg.ResultNewTab);
        }
    }
}
