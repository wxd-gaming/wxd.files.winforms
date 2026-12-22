using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 备份历史与恢复：列出 SQL 导出自动登记的备份文件，可打开位置、复制路径、删除记录；
    /// 「恢复备份…」选择目标库后按恢复模式执行脚本（脚本中的 USE 改写到目标库）。
    /// 只读连接禁止恢复；删除记录不会删除磁盘上的备份文件。
    /// </summary>
    internal sealed class DbBackupDialog : Window
    {
        private readonly DbMysqlSession _session;
        private readonly DbSessionGate _gate;
        private readonly DbBackupStore _store;
        private readonly IReadOnlyList<string> _databases;
        private readonly string _currentDatabase;
        private readonly ListBox _list;
        private readonly TextBlock _lblStatus;
        private readonly Button _btnRestore;
        private readonly Button _btnOpenFolder;
        private readonly Button _btnCopy;
        private readonly Button _btnDelete;
        private readonly Button _btnRefresh;
        private readonly List<string> _restored = new();
        private List<DbBackupEntry> _entries = new();

        public IReadOnlyList<string> RestoredDatabases => _restored;

        private DbBackupDialog(DbMysqlSession session, DbSessionGate gate, DbBackupStore store,
            string connectionName, IReadOnlyList<string> databases, string currentDatabase)
        {
            _session = session;
            _gate = gate;
            _store = store;
            _databases = databases ?? Array.Empty<string>();
            _currentDatabase = currentDatabase ?? "";

            Title = string.IsNullOrWhiteSpace(connectionName) ? "备份历史与恢复" : "备份历史与恢复 · " + connectionName;
            Width = 940;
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
            ApplyTextStyle(_lblStatus, "Tk.Muted");
            Grid.SetColumn(_lblStatus, 0);
            barGrid.Children.Add(_lblStatus);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            _btnRefresh = DialogUi.Btn("刷新");
            _btnRefresh.MinWidth = 60;
            _btnRefresh.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnRefresh, "dbBackupRefresh");
            _btnRefresh.Click += (_, _) => { LoadEntries(); SetMuted("已刷新备份记录"); };
            buttons.Children.Add(_btnRefresh);

            _btnOpenFolder = DialogUi.Btn("打开所在位置");
            _btnOpenFolder.MinWidth = 104;
            _btnOpenFolder.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnOpenFolder, "dbBackupOpenFolder");
            _btnOpenFolder.Click += (_, _) => OpenFolder();
            buttons.Children.Add(_btnOpenFolder);

            _btnCopy = DialogUi.Btn("复制路径");
            _btnCopy.MinWidth = 76;
            _btnCopy.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnCopy, "dbBackupCopyPath");
            _btnCopy.Click += (_, _) => CopyPath();
            buttons.Children.Add(_btnCopy);

            _btnDelete = DialogUi.Btn("删除记录");
            _btnDelete.MinWidth = 76;
            _btnDelete.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnDelete, "dbBackupDelete");
            _btnDelete.Click += (_, _) => DeleteSelected();
            buttons.Children.Add(_btnDelete);

            _btnRestore = DialogUi.Btn("恢复备份…", primary: true);
            _btnRestore.MinWidth = 96;
            _btnRestore.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnRestore, "dbBackupRestore");
            _btnRestore.Click += (_, _) => RestoreSelected();
            buttons.Children.Add(_btnRestore);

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

            // 顶部提示
            var top = new Border { Padding = new Thickness(12, 10, 12, 6) };
            var hint = ToolUi.MakeHint(
                (session.ReadOnly
                    ? "只读连接：可以查看、打开与复制备份文件，不能恢复。"
                    : "恢复会把脚本执行到所选目标库：脚本中的 USE 会改写到目标库，DROP … IF EXISTS 会覆盖同名对象，请先核对目标库。") +
                " 备份记录由 SQL 格式的「导出数据库 / 导出表」自动登记；删除记录不会删除磁盘上的文件。",
                new Thickness(0));
            hint.TextWrapping = TextWrapping.Wrap;
            hint.TextTrimming = TextTrimming.None;
            top.Child = hint;
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            // 中部：备份记录列表
            _list = new ListBox
            {
                BorderThickness = new Thickness(1),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(12, 0, 12, 12)
            };
            AutomationProperties.SetAutomationId(_list, "dbBackupList");
            _list.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            _list.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            _list.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            _list.SetResourceReference(Control.BorderBrushProperty, "Tk.Border");
            _list.SelectionChanged += (_, _) => UpdateButtons();
            root.Children.Add(_list);

            Content = root;
            UpdateButtons();
            Loaded += (_, _) => LoadEntries();
        }

        private static void ApplyTextStyle(TextBlock block, string brushKey)
        {
            block.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            block.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            block.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
        }

        private void LoadEntries()
        {
            string? keepId = Selected()?.Id;
            _entries = _store.Load().Entries;
            _entries.Sort((a, b) => b.CreatedAt.CompareTo(a.CreatedAt));
            RebuildList(keepId);
        }

        private void RebuildList(string? selectId)
        {
            _list.Items.Clear();
            ListBoxItem? pick = null;
            foreach (DbBackupEntry entry in _entries)
            {
                bool exists = File.Exists(entry.FilePath);
                var panel = new StackPanel();
                var title = new TextBlock
                {
                    Text = DbBackupCatalog.Summary(entry),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                title.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
                title.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                title.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
                panel.Children.Add(title);
                var detail = new TextBlock
                {
                    Text = exists ? DbBackupCatalog.Detail(entry) : "（文件不存在）" + DbBackupCatalog.Detail(entry),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 2, 0, 0),
                    ToolTip = entry.FilePath
                };
                detail.SetResourceReference(TextBlock.ForegroundProperty, exists ? "Tk.Muted" : "Tk.DangerFg");
                detail.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                detail.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
                panel.Children.Add(detail);

                var item = new ListBoxItem
                {
                    Content = panel,
                    Tag = entry,
                    Padding = new Thickness(8, 6, 8, 6)
                };
                _list.Items.Add(item);
                if (selectId != null && string.Equals(entry.Id, selectId, StringComparison.Ordinal))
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

            if (_entries.Count == 0)
                SetMuted("暂无备份记录：对数据库或表执行「导出」并选择 SQL 格式后会自动登记");
            else
                SetMuted($"共 {_entries.Count} 条备份记录");
            UpdateButtons();
        }

        private DbBackupEntry? Selected()
            => _list.SelectedItem is ListBoxItem { Tag: DbBackupEntry entry } ? entry : null;

        private void UpdateButtons()
        {
            DbBackupEntry? entry = Selected();
            bool has = entry != null;
            bool exists = has && File.Exists(entry!.FilePath);
            _btnRestore.IsEnabled = has && exists && !_session.ReadOnly;
            _btnOpenFolder.IsEnabled = has;
            _btnCopy.IsEnabled = has;
            _btnDelete.IsEnabled = has;
            _btnRefresh.IsEnabled = true;
            string tip = _session.ReadOnly
                ? "只读连接不允许恢复备份"
                : (entry == null ? "请先选中一条备份记录" : (exists ? "" : "备份文件不存在，无法恢复"));
            if (tip.Length > 0)
            {
                _btnRestore.ToolTip = tip;
                _btnOpenFolder.ToolTip = entry == null ? "请先选中一条备份记录" : "";
                _btnCopy.ToolTip = entry == null ? "请先选中一条备份记录" : "";
                _btnDelete.ToolTip = entry == null ? "请先选中一条备份记录" : "";
            }
            else
            {
                _btnRestore.ClearValue(ToolTipProperty);
                _btnOpenFolder.ClearValue(ToolTipProperty);
                _btnCopy.ClearValue(ToolTipProperty);
                _btnDelete.ClearValue(ToolTipProperty);
            }
        }

        private void RestoreSelected()
        {
            if (_session.ReadOnly)
            {
                SetDanger("只读连接：不能恢复备份");
                return;
            }
            DbBackupEntry? entry = Selected();
            if (entry == null) return;
            if (!File.Exists(entry.FilePath))
            {
                SetDanger("备份文件不存在：" + entry.FilePath);
                return;
            }
            var dlg = new DbRestoreTargetDialog(entry, _databases, _currentDatabase) { Owner = this };
            if (dlg.ShowDialog() != true) return;
            string target = dlg.TargetDatabase;
            if (Alert.ShowConfirm(this,
                    $"将把备份文件恢复到目标库 {target}：\n{entry.FilePath}\n\n" +
                    "脚本以“恢复模式”执行：其中的 USE 会改写到目标库，DROP … IF EXISTS 会删除目标库中的同名对象，DDL 会隐式提交。\n确认继续？",
                    "恢复备份") != MessageBoxResult.Yes)
            {
                SetMuted("已取消恢复");
                return;
            }
            try
            {
                DbSqlFileRunDialog.Show(this, _session, _gate, entry.FilePath, _currentDatabase, target);
                if (!_restored.Contains(target)) _restored.Add(target);
                SetSuccess($"已结束恢复到目标库：{target}（关闭本窗口后自动刷新对象树）");
            }
            catch (Exception ex)
            {
                SetDanger("恢复失败：" + FirstLine(ex.Message));
                Alert.ShowError(this, "恢复备份失败：\n" + ex.Message, "恢复备份失败", ex);
            }
        }

        private void OpenFolder()
        {
            DbBackupEntry? entry = Selected();
            if (entry == null) return;
            try
            {
                if (File.Exists(entry.FilePath))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + entry.FilePath + "\"")
                    {
                        UseShellExecute = true
                    });
                    return;
                }
                string? dir = Path.GetDirectoryName(entry.FilePath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"")
                    {
                        UseShellExecute = true
                    });
                    return;
                }
                SetDanger("备份文件与所在目录都不存在");
            }
            catch (Exception ex)
            {
                SetDanger("打开位置失败：" + FirstLine(ex.Message));
            }
        }

        private void CopyPath()
        {
            DbBackupEntry? entry = Selected();
            if (entry == null) return;
            try
            {
                Clipboard.SetText(entry.FilePath);
                SetSuccess("已复制备份文件路径");
            }
            catch (Exception ex)
            {
                SetDanger("复制失败：" + FirstLine(ex.Message));
            }
        }

        private void DeleteSelected()
        {
            DbBackupEntry? entry = Selected();
            if (entry == null) return;
            string when = entry.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            if (Alert.ShowConfirm(this,
                    $"删除备份记录 {entry.Database}（{when}）？\n只删除记录，不会删除磁盘上的备份文件：\n{entry.FilePath}",
                    "删除备份记录") != MessageBoxResult.Yes)
            {
                SetMuted("已取消删除");
                return;
            }
            if (_store.Remove(entry.Id, out string error))
            {
                LoadEntries();
                SetSuccess("已删除备份记录（备份文件仍保留在磁盘上）");
            }
            else
            {
                SetDanger("删除记录失败：" + FirstLine(error));
            }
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
            int idx = text.IndexOfAny(new[] { '\r', '\n' });
            return idx >= 0 ? text[..idx] : text;
        }

        public static IReadOnlyList<string> Show(Window? owner, DbMysqlSession session, DbSessionGate gate,
            string connectionName, IReadOnlyList<string> databases, string? currentDatabase)
        {
            var store = new DbBackupStore();
            var dlg = new DbBackupDialog(session, gate, store, connectionName, databases, currentDatabase ?? "");
            if (owner != null)
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            dlg.ShowDialog();
            return dlg.RestoredDatabases;
        }
    }

    /// <summary>恢复备份的目标库选择：可直接输入库名，默认填备份来源库。</summary>
    internal sealed class DbRestoreTargetDialog : Window
    {
        private readonly ComboBox _target;
        private readonly TextBlock _lblError = new();

        public string TargetDatabase { get; private set; } = "";

        public DbRestoreTargetDialog(DbBackupEntry entry, IReadOnlyList<string> databases, string currentDatabase)
        {
            Title = "恢复备份 · 选择目标库";
            Width = 500;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(StyleProperty, "TkWindow");
            AppBackground.AttachWindow(this);

            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };

            var info = new TextBlock
            {
                Text = $"备份来源：{entry.Database} · {(string.IsNullOrWhiteSpace(entry.Content) ? "SQL" : entry.Content)} · " +
                       $"{entry.Tables} 个对象 · {entry.Rows.ToString("N0", CultureInfo.InvariantCulture)} 行\n" +
                       $"文件：{entry.FilePath}",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            };
            info.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            info.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            info.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            root.Children.Add(info);

            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var label = ToolUi.MakeLabel("目标库", muted: true, margin: new Thickness(0, 0, 10, 0));
            label.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(label);
            _target = ToolUi.MakeCombo(double.NaN, new Thickness(0), databases);
            _target.Width = 240;
            _target.IsEditable = true;
            string initial = string.IsNullOrWhiteSpace(entry.Database) ? currentDatabase : entry.Database;
            _target.Text = initial;
            AutomationProperties.SetAutomationId(_target, "dbBackupRestoreTarget");
            row.Children.Add(_target);
            root.Children.Add(row);

            var hint = ToolUi.MakeHint(
                "恢复会把脚本执行到目标库，脚本中的 USE 会改写到目标库；目标库需已存在，脚本里的 DROP … IF EXISTS 会覆盖同名对象。",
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
            var ok = DialogUi.Btn("继续恢复…", primary: true);
            ok.MinWidth = 96;
            ok.IsDefault = true;
            AutomationProperties.SetAutomationId(ok, "dbBackupRestoreOk");
            ok.Click += (_, _) => Submit();
            buttons.Children.Add(ok);
            root.Children.Add(buttons);

            Content = root;
            Loaded += (_, _) => { try { _target.Focus(); } catch { } };
        }

        private void Submit()
        {
            string text = (_target.Text ?? "").Trim();
            if (!DbBackupCatalog.ValidateTargetDatabase(text, out string error))
            {
                _lblError.Text = error;
                return;
            }
            TargetDatabase = text;
            DialogResult = true;
        }
    }
}
