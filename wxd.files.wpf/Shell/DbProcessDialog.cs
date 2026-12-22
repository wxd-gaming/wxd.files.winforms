using System;
using System.Collections.Generic;
using System.Globalization;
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
    /// 会话与进程列表：读取 SHOW FULL PROCESSLIST，支持关键字与空闲筛选，可对选中会话执行
    /// KILL QUERY（中断当前语句）或 KILL（断开整个连接）；只读连接与当前会话本身不允许结束。
    /// </summary>
    internal sealed class DbProcessDialog : Window
    {
        private readonly DbMysqlSession _session;
        private readonly DbSessionGate _gate;
        private readonly ToolField _search;
        private readonly CheckBox _chkHideSleep;
        private readonly ListBox _list;
        private readonly TextBlock _lblStatus;
        private readonly TextBlock _lblHint;
        private readonly Button _btnRefresh;
        private readonly Button _btnKillQuery;
        private readonly Button _btnKillConn;
        private readonly Button _btnCopy;
        private List<DbProcessInfo> _all = new();
        private bool _loading;
        private CancellationTokenSource? _cts;

        private DbProcessDialog(DbMysqlSession session, DbSessionGate gate)
        {
            _session = session;
            _gate = gate;

            Title = "会话与进程列表";
            Width = 1040;
            Height = 620;
            MinWidth = 720;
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
            ApplyTextStyle(_lblStatus, "Tk.Muted", caption: false);
            Grid.SetColumn(_lblStatus, 0);
            barGrid.Children.Add(_lblStatus);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            _btnRefresh = DialogUi.Btn("刷新");
            _btnRefresh.MinWidth = 72;
            _btnRefresh.Margin = new Thickness(0, 0, 8, 0);
            _btnRefresh.Click += (_, _) => _ = LoadAsync();
            buttons.Children.Add(_btnRefresh);

            _btnCopy = DialogUi.Btn("复制信息");
            _btnCopy.MinWidth = 88;
            _btnCopy.Margin = new Thickness(0, 0, 8, 0);
            _btnCopy.ToolTip = "复制选中会话的详情（Id / 用户 / 主机 / 库 / 命令 / 状态 / SQL）";
            AutomationProperties.SetAutomationId(_btnCopy, "dbProcessCopy");
            _btnCopy.Click += (_, _) => CopySelected();
            buttons.Children.Add(_btnCopy);

            _btnKillQuery = DialogUi.Btn("结束查询");
            _btnKillQuery.MinWidth = 88;
            _btnKillQuery.Margin = new Thickness(0, 0, 8, 0);
            _btnKillQuery.ToolTip = "KILL QUERY：只中断该会话正在执行的语句，连接保留";
            AutomationProperties.SetAutomationId(_btnKillQuery, "dbProcessKillQuery");
            _btnKillQuery.Click += (_, _) => _ = KillAsync(queryOnly: true);
            buttons.Children.Add(_btnKillQuery);

            _btnKillConn = DialogUi.Btn("结束连接", primary: true);
            _btnKillConn.MinWidth = 88;
            _btnKillConn.Margin = new Thickness(0, 0, 8, 0);
            _btnKillConn.ToolTip = "KILL：断开整个连接；该连接上未提交的事务会被回滚";
            AutomationProperties.SetAutomationId(_btnKillConn, "dbProcessKillConn");
            _btnKillConn.Click += (_, _) => _ = KillAsync(queryOnly: false);
            buttons.Children.Add(_btnKillConn);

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

            // 顶部：搜索 + 隐藏空闲 + 提示
            var top = new Border { Padding = new Thickness(12, 10, 12, 6) };
            var topPanel = new StackPanel { Orientation = Orientation.Vertical };
            var filters = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _search = ToolUi.MakeField("搜索 Id / 用户 / 主机 / 库 / 命令 / 状态 / SQL…", 360, new Thickness(0, 0, 12, 0));
            AutomationProperties.SetAutomationId(_search.Edit, "dbProcessSearch");
            _search.Edit.TextChanged += (_, _) => RebuildList();
            filters.Children.Add(_search);
            _chkHideSleep = ToolUi.MakeCheckBox("隐藏空闲连接（Sleep）");
            AutomationProperties.SetAutomationId(_chkHideSleep, "dbProcessHideSleep");
            _chkHideSleep.Checked += (_, _) => RebuildList();
            _chkHideSleep.Unchecked += (_, _) => RebuildList();
            filters.Children.Add(_chkHideSleep);
            topPanel.Children.Add(filters);

            _lblHint = ToolUi.MakeHint("", new Thickness(0, 6, 0, 0));
            _lblHint.TextWrapping = TextWrapping.Wrap;
            _lblHint.TextTrimming = TextTrimming.None;
            AutomationProperties.SetAutomationId(_lblHint, "dbProcessHint");
            topPanel.Children.Add(_lblHint);
            top.Child = topPanel;
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            // 中部：进程列表
            _list = new ListBox
            {
                BorderThickness = new Thickness(1),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(12, 0, 12, 12)
            };
            AutomationProperties.SetAutomationId(_list, "dbProcessList");
            ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
            _list.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            _list.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            _list.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            _list.SetResourceReference(Control.BorderBrushProperty, "Tk.Border");
            _list.SelectionChanged += (_, _) => UpdateButtons();
            root.Children.Add(_list);

            Content = root;

            string self = session.ConnectionId > 0
                ? "当前会话 ID：" + session.ConnectionId.ToString(CultureInfo.InvariantCulture)
                : "当前会话 ID 未知";
            _lblHint.Text = session.ReadOnly
                ? self + "。只读连接禁止 KILL 会话与语句。"
                : self + "。读取进程列表需要 PROCESS 权限；结束查询只中断当前语句，结束连接会断开整个连接。";

            UpdateButtons();
            Loaded += (_, _) => _ = LoadAsync();
            Closed += (_, _) =>
            {
                try { _cts?.Cancel(); _cts?.Dispose(); } catch { }
            };
        }

        private static void ApplyTextStyle(TextBlock block, string brushKey, bool caption)
        {
            block.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            block.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            block.SetResourceReference(TextBlock.FontSizeProperty, caption ? "Tk.FontSizeCaption" : "Tk.FontSize");
        }

        private async Task LoadAsync()
        {
            if (_loading) return;
            _loading = true;
            _all = new List<DbProcessInfo>();
            _list.Items.Clear();
            _lblStatus.Text = "正在读取进程列表…";
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            UpdateButtons();
            try
            {
                _cts?.Dispose();
                _cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var execution = await _gate.RunAsync(
                    c => _session.ExecuteSqlAsync(DbProcessCatalog.ProcessListSql, 2000, c), _cts.Token);
                var statement = execution.Statements.Count > 0 ? execution.Statements[0] : null;
                if (statement == null)
                {
                    _lblStatus.Text = "没有返回结果";
                }
                else if (statement.Error.Length > 0)
                {
                    _lblStatus.Text = "读取失败：" + FirstLine(statement.Error);
                    _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
                }
                else
                {
                    _all = DbProcessCatalog.Parse(statement.Result);
                }
            }
            catch (OperationCanceledException)
            {
                _lblStatus.Text = "读取超时或被取消";
                _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "读取失败：" + FirstLine(ex.Message);
                _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
                _lblStatus.ToolTip = ex.Message;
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
            bool hideSleep = _chkHideSleep.IsChecked == true;
            List<DbProcessInfo> shown = DbProcessCatalog.Filter(_all, _search.Edit.Text, hideSleep);
            string keyword = (_search.Edit.Text ?? "").Trim();

            foreach (DbProcessInfo info in shown)
            {
                bool isSelf = info.Id == _session.ConnectionId;
                var panel = new StackPanel { Orientation = Orientation.Vertical };
                var title = new TextBlock
                {
                    Text = DbProcessCatalog.Title(info) + (isSelf ? "  ·  当前会话" : ""),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                title.SetResourceReference(TextBlock.ForegroundProperty, isSelf ? "Tk.AccentText" : "Tk.Text");
                title.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                title.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
                panel.Children.Add(title);

                string detailText = DbProcessCatalog.Detail(info);
                if (detailText.Length > 0)
                {
                    var detail = new TextBlock
                    {
                        Text = detailText,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        ToolTip = detailText
                    };
                    ApplyTextStyle(detail, "Tk.Muted", caption: true);
                    panel.Children.Add(detail);
                }

                var item = new ListBoxItem
                {
                    Content = panel,
                    Tag = info,
                    Padding = new Thickness(6, 4, 6, 4),
                    ToolTip = $"Id={info.Id}\n用户={info.User}\n主机={info.Host}\n库={info.Db}\n命令={info.Command}\n" +
                              $"耗时={info.TimeSeconds} 秒\n状态={info.State}\nSQL={info.Info}"
                };
                _list.Items.Add(item);
            }

            if (!_loading)
            {
                if (_all.Count == 0)
                {
                    _lblStatus.Text = _lblStatus.Text.StartsWith("正在读取", StringComparison.Ordinal) ? "进程列表为空" : _lblStatus.Text;
                }
                else if (shown.Count != _all.Count)
                {
                    _lblStatus.Text = $"显示 {shown.Count} / {_all.Count} 个会话" +
                                      (keyword.Length > 0 ? "（关键字筛选）" : "（已隐藏 Sleep）");
                    _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                }
                else
                {
                    _lblStatus.Text = $"共 {_all.Count} 个会话";
                    _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                }
            }
            UpdateButtons();
        }

        private DbProcessInfo? Selected()
            => _list.SelectedItem is ListBoxItem { Tag: DbProcessInfo info } ? info : null;

        private void UpdateButtons()
        {
            DbProcessInfo? selected = Selected();
            bool canOperate = selected != null && !_loading && !_session.ReadOnly &&
                              selected.Id != _session.ConnectionId;
            _btnRefresh.IsEnabled = !_loading;
            _btnKillQuery.IsEnabled = canOperate;
            _btnKillConn.IsEnabled = canOperate;
            _btnCopy.IsEnabled = selected != null;

            string tip = "";
            if (selected == null) tip = "请先选中一个会话";
            else if (_session.ReadOnly) tip = "只读连接不允许结束会话或语句";
            else if (selected.Id == _session.ConnectionId) tip = "不能结束当前正在使用的连接";
            _btnKillQuery.ToolTip = tip.Length > 0
                ? tip
                : "KILL QUERY：只中断该会话正在执行的语句，连接保留";
            _btnKillConn.ToolTip = tip.Length > 0
                ? tip
                : "KILL：断开整个连接；该连接上未提交的事务会被回滚";
        }

        private async Task KillAsync(bool queryOnly)
        {
            DbProcessInfo? info = Selected();
            if (info == null || _loading) return;
            if (_session.ReadOnly)
            {
                SetDangerStatus("只读连接不允许 KILL 会话");
                return;
            }
            if (info.Id == _session.ConnectionId)
            {
                SetDangerStatus("不能结束当前正在使用的连接");
                return;
            }
            string action = queryOnly ? "结束查询（KILL QUERY）" : "结束连接（KILL）";
            string message = $"确定对会话 #{info.Id} 执行{action}？\n\n" +
                             $"用户：{info.User}@{info.Host}\n" +
                             $"库：{(info.Db.Length == 0 ? "（未选库）" : info.Db)}\n" +
                             $"命令 / 耗时：{info.Command} / {DbProcessCatalog.FormatElapsed(info.TimeSeconds)}\n" +
                             $"SQL：{Shorten(info.Info, 200)}\n\n" +
                             (queryOnly ? "只中断当前语句，连接保留。" : "整个连接会被断开，该连接上未提交的事务会回滚。");
            if (Alert.ShowConfirm(this, message, queryOnly ? "结束查询" : "结束连接") != MessageBoxResult.Yes)
            {
                _lblStatus.Text = "已取消";
                return;
            }

            string sql;
            try
            {
                sql = DbProcessCatalog.KillSql(info.Id, queryOnly);
            }
            catch (Exception ex)
            {
                SetDangerStatus(ex.Message);
                return;
            }

            _loading = true;
            UpdateButtons();
            _lblStatus.Text = $"正在执行 {sql}…";
            try
            {
                await _gate.RunAsync(c => _session.ExecuteSqlAsync(sql, 10, c), CancellationToken.None);
                _loading = false;
                await LoadAsync();
                _lblStatus.Text = $"已执行 {sql}（会话 #{info.Id}）";
                _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.SuccessFg");
            }
            catch (Exception ex)
            {
                _loading = false;
                SetDangerStatus($"执行 {sql} 失败：{FirstLine(ex.Message)}");
                _lblStatus.ToolTip = ex.Message;
                UpdateButtons();
            }
        }

        private void CopySelected()
        {
            DbProcessInfo? info = Selected();
            if (info == null) return;
            string text = $"Id={info.Id}\nUser={info.User}\nHost={info.Host}\nDb={info.Db}\nCommand={info.Command}\n" +
                          $"Time={info.TimeSeconds}\nState={info.State}\nInfo={info.Info}";
            try
            {
                Clipboard.SetText(text);
                _lblStatus.Text = $"已复制会话 #{info.Id} 的信息";
                _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.SuccessFg");
            }
            catch (Exception ex)
            {
                SetDangerStatus("复制失败：" + FirstLine(ex.Message));
            }
        }

        private void SetDangerStatus(string text)
        {
            _lblStatus.Text = text;
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
        }

        private static string Shorten(string text, int max)
        {
            string flat = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
            while (flat.Contains("  ")) flat = flat.Replace("  ", " ");
            return flat.Length <= max ? flat : flat[..max] + "…";
        }

        private static string FirstLine(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int idx = text.IndexOfAny(new[] { '\r', '\n' });
            return idx >= 0 ? text[..idx] : text;
        }

        public static void Show(Window? owner, DbMysqlSession session, DbSessionGate gate)
        {
            var dlg = new DbProcessDialog(session, gate);
            if (owner != null)
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            dlg.ShowDialog();
        }
    }
}
