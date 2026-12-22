using System;
using System.Collections.Generic;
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
    /// 运维对象只读浏览：触发器 / 存储过程 / 函数 / 事件四类，列出对象并用 SHOW CREATE 看定义。
    /// 不提供编辑与权限变更；要改就把定义复制或送到 SQL 页签里自己改。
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
        private readonly Button _btnCopy;
        private readonly Button _btnOpen;
        private DbOpsKind _kind = DbOpsKind.Trigger;
        private DbQueryResult? _listResult;
        private string _ddl = "";
        private bool _loading;

        private DbOpsDialog(DbMysqlSession session, DbSessionGate gate, string database, Action<string>? openInSqlTab)
        {
            _session = session;
            _gate = gate;
            _database = database;
            _openInSqlTab = openInSqlTab;

            Title = "运维对象 · " + database;
            Width = 940;
            Height = 640;
            MinWidth = 620;
            MinHeight = 420;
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
            var btnRefresh = DialogUi.Btn("刷新");
            btnRefresh.MinWidth = 72;
            btnRefresh.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(btnRefresh, "dbOpsRefresh");
            btnRefresh.Click += (_, _) => _ = LoadListAsync();
            buttons.Children.Add(btnRefresh);

            _btnCopy = DialogUi.Btn("复制定义");
            _btnCopy.MinWidth = 88;
            _btnCopy.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnCopy, "dbOpsCopy");
            _btnCopy.Click += (_, _) => CopyDdl();
            buttons.Children.Add(_btnCopy);

            _btnOpen = DialogUi.Btn("在 SQL 页签打开");
            _btnOpen.MinWidth = 128;
            _btnOpen.Margin = new Thickness(0, 0, 8, 0);
            _btnOpen.ToolTip = "把定义送进一个新的 SQL 页签，改完自己执行";
            AutomationProperties.SetAutomationId(_btnOpen, "dbOpsOpen");
            _btnOpen.Click += (_, _) => OpenInSqlTab();
            buttons.Children.Add(_btnOpen);

            var btnClose = DialogUi.Btn("关闭");
            btnClose.MinWidth = 72;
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
            var topPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (DbOpsKind kind in new[] { DbOpsKind.Trigger, DbOpsKind.Procedure, DbOpsKind.Function, DbOpsKind.Event })
            {
                DbOpsKind captured = kind;
                var btn = DialogUi.Btn(DbOpsCatalog.Label(kind));
                btn.MinWidth = 84;
                btn.Margin = new Thickness(0, 0, 6, 0);
                AutomationProperties.SetAutomationId(btn, "dbOpsKind" + kind);
                btn.Click += (_, _) => SwitchKind(captured);
                _kindButtons[kind] = btn;
                topPanel.Children.Add(btn);
            }
            _search = ToolUi.MakeField("搜索名称…", 240, new Thickness(6, 0, 0, 0));
            AutomationProperties.SetAutomationId(_search.Edit, "dbOpsSearch");
            _search.Edit.TextChanged += (_, _) => RebuildList();
            topPanel.Children.Add(_search);
            top.Child = topPanel;
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            // 中部：列表 + 定义预览
            var center = new Grid { Margin = new Thickness(12, 0, 12, 12) };
            center.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 220 });
            center.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            center.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 260 });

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
            _list.SelectionChanged += (_, _) => _ = LoadDdlAsync();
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

            _preview = ToolUi.MakeEditor(readOnly: true);
            _preview.TextWrapping = TextWrapping.NoWrap;
            AutomationProperties.SetAutomationId(_preview, "dbOpsPreview");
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

            UpdateKindButtons();
            Loaded += (_, _) => _ = LoadListAsync();
        }

        private void SwitchKind(DbOpsKind kind)
        {
            if (_kind == kind) return;
            _kind = kind;
            UpdateKindButtons();
            _ = LoadListAsync();
        }

        private void UpdateKindButtons()
        {
            foreach (var kv in _kindButtons)
                kv.Value.SetResourceReference(Control.BackgroundProperty,
                    kv.Key == _kind ? "Tk.Selection" : "Tk.Surface");
        }

        private async Task LoadListAsync()
        {
            if (_loading) return;
            _loading = true;
            _listResult = null;
            _ddl = "";
            _preview.Text = "";
            RebuildList();
            _lblStatus.Text = "正在读取" + DbOpsCatalog.Label(_kind) + "列表…";
            try
            {
                string sql = DbOpsCatalog.ListSql(_kind, _database);
                var execution = await _gate.RunAsync(c => _session.ExecuteSqlAsync(sql, 1000, c),
                    CancellationToken.None);
                var statement = execution.Statements.Count > 0 ? execution.Statements[0] : null;
                if (statement == null)
                {
                    _lblStatus.Text = "没有返回结果";
                }
                else if (statement.Error.Length > 0)
                {
                    _lblStatus.Text = "读取失败：" + FirstLine(statement.Error);
                }
                else
                {
                    _listResult = statement.Result;
                    _lblStatus.Text = DbOpsCatalog.CountText(_listResult?.Rows.Count ?? 0, _kind);
                }
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "读取失败：" + FirstLine(ex.Message);
            }
            finally
            {
                _loading = false;
            }
            RebuildList();
        }

        private void RebuildList()
        {
            _list.Items.Clear();
            if (_listResult == null)
            {
                UpdateButtons();
                return;
            }
            string text = (_search.Edit.Text ?? "").Trim();
            int shown = 0;
            foreach (object?[] row in _listResult.Rows)
            {
                if (row.Length == 0 || DbValueFormatter.IsNull(row[0])) continue;
                string name = DbValueFormatter.Format(row[0]);
                string detail = DbOpsCatalog.Describe(_listResult, row);
                if (text.Length > 0 &&
                    name.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0 &&
                    detail.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0)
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
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    sub.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                    sub.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                    sub.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
                    panel.Children.Add(sub);
                }
                _list.Items.Add(new ListBoxItem { Content = panel, Tag = name, Padding = new Thickness(4, 3, 4, 3) });
                shown++;
            }

            if (_list.Items.Count > 0) _list.SelectedIndex = 0;
            else
            {
                _preview.Text = "";
                _ddl = "";
                UpdateButtons();
            }
            if (_listResult != null && !_loading && _lblStatus.Text.StartsWith("正在读取", StringComparison.Ordinal))
                _lblStatus.Text = DbOpsCatalog.CountText(_listResult.Rows.Count, _kind);
            if (_listResult != null && shown != _listResult.Rows.Count && text.Length > 0)
                _lblStatus.Text = $"筛选出 {shown} / {_listResult.Rows.Count} 个{DbOpsCatalog.Label(_kind)}";
        }

        private string? SelectedName()
            => _list.SelectedItem is ListBoxItem { Tag: string name } ? name : null;

        private async Task LoadDdlAsync()
        {
            string? name = SelectedName();
            UpdateButtons();
            if (name == null || _loading) return;
            _ddl = "";
            _preview.Text = "正在读取定义…";
            try
            {
                string sql = DbOpsCatalog.ShowCreateSql(_kind, _database, name);
                var execution = await _gate.RunAsync(c => _session.ExecuteSqlAsync(sql, 1, c),
                    CancellationToken.None);
                var statement = execution.Statements.Count > 0 ? execution.Statements[0] : null;
                if (statement == null) _preview.Text = "没有返回结果";
                else if (statement.Error.Length > 0) _preview.Text = "读取定义失败：\r\n" + statement.Error;
                else
                {
                    string? ddl = DbOpsCatalog.ExtractDdl(statement.Result);
                    _ddl = ddl ?? "";
                    _preview.Text = ddl ?? "（结果里没有 Create 列，可能权限不足或对象类型不支持）";
                }
            }
            catch (Exception ex)
            {
                _preview.Text = "读取定义失败：\r\n" + ex.Message;
            }
            _preview.CaretIndex = 0;
            _preview.ScrollToHome();
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            bool has = _ddl.Length > 0;
            _btnCopy.IsEnabled = has;
            _btnOpen.IsEnabled = has && _openInSqlTab != null;
        }

        private void CopyDdl()
        {
            if (_ddl.Length == 0) return;
            try
            {
                Clipboard.SetText(_ddl);
                _lblStatus.Text = "已复制定义到剪贴板";
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "复制失败：" + ex.Message;
            }
        }

        private void OpenInSqlTab()
        {
            if (_ddl.Length == 0 || _openInSqlTab == null) return;
            _openInSqlTab(_ddl);
            Close();
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int nl = text.IndexOf('\n');
            return nl < 0 ? text : text[..nl].TrimEnd('\r');
        }

        public static void Show(Window? owner, DbMysqlSession session, DbSessionGate gate, string database,
            Action<string>? openInSqlTab = null)
        {
            var dlg = new DbOpsDialog(session, gate, database, openInSqlTab);
            if (owner != null)
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            dlg.ShowDialog();
        }
    }
}
