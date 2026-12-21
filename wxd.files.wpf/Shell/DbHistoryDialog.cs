using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// SQL 执行历史：按关键字过滤、双击或按钮回填到编辑器、复制、删除单条、清空；
    /// 勾选「脱敏保存」后，新记录落盘时把字符串与数字字面量替换成 ?。
    /// </summary>
    internal sealed class DbHistoryDialog : Window
    {
        private readonly DbHistoryStore _store = new();
        private readonly ToolField _search;
        private readonly CheckBox _chkMask;
        private readonly ListBox _list;
        private readonly TextBox _preview;
        private readonly TextBlock _lblStatus;
        private readonly Button _btnFill;
        private readonly Button _btnInsert;
        private readonly Button _btnCopy;
        private readonly Button _btnDelete;
        private List<DbHistoryEntry> _entries = new();

        public string? ResultSql { get; private set; }
        public bool InsertAtCaret { get; private set; }

        private DbHistoryDialog()
        {
            Title = "SQL 执行历史";
            Width = 880;
            Height = 600;
            MinWidth = 560;
            MinHeight = 380;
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
            _btnCopy = DialogUi.Btn("复制");
            _btnCopy.MinWidth = 72;
            _btnCopy.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnCopy, "dbHistoryCopy");
            _btnCopy.Click += (_, _) => CopySelected();
            buttons.Children.Add(_btnCopy);

            _btnDelete = DialogUi.Btn("删除");
            _btnDelete.MinWidth = 72;
            _btnDelete.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnDelete, "dbHistoryDelete");
            _btnDelete.Click += (_, _) => DeleteSelected();
            buttons.Children.Add(_btnDelete);

            var btnClear = DialogUi.Btn("清空历史");
            btnClear.MinWidth = 88;
            btnClear.Margin = new Thickness(0, 0, 16, 0);
            AutomationProperties.SetAutomationId(btnClear, "dbHistoryClear");
            btnClear.Click += (_, _) => ClearAll();
            buttons.Children.Add(btnClear);

            var btnClose = DialogUi.Btn("关闭");
            btnClose.MinWidth = 72;
            btnClose.Margin = new Thickness(0, 0, 8, 0);
            btnClose.IsCancel = true;
            btnClose.Click += (_, _) => Close();
            buttons.Children.Add(btnClose);

            _btnInsert = DialogUi.Btn("插入到光标");
            _btnInsert.MinWidth = 96;
            _btnInsert.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnInsert, "dbHistoryInsert");
            _btnInsert.Click += (_, _) => Pick(insertAtCaret: true);
            buttons.Children.Add(_btnInsert);

            _btnFill = DialogUi.Btn("回填到编辑器", primary: true);
            _btnFill.MinWidth = 112;
            _btnFill.IsDefault = true;
            AutomationProperties.SetAutomationId(_btnFill, "dbHistoryFill");
            _btnFill.Click += (_, _) => Pick(insertAtCaret: false);
            buttons.Children.Add(_btnFill);

            Grid.SetColumn(buttons, 1);
            barGrid.Children.Add(buttons);
            bar.Child = barGrid;
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);

            // 顶部：搜索 + 脱敏开关
            var top = new Border { Padding = new Thickness(12, 10, 12, 6) };
            var topPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _search = ToolUi.MakeField("搜索 SQL / 连接 / 库…", 320, new Thickness(0, 0, 12, 0));
            AutomationProperties.SetAutomationId(_search.Edit, "dbHistorySearch");
            _search.Edit.TextChanged += (_, _) => Reload();
            topPanel.Children.Add(_search);
            _chkMask = ToolUi.MakeCheckBox("保存时脱敏字面量");
            AutomationProperties.SetAutomationId(_chkMask, "dbHistoryMask");
            _chkMask.ToolTip = "勾选后，新记录落盘时把字符串与数字字面量替换成 ?（已有记录不变）";
            _chkMask.Checked += (_, _) => SaveMaskFlag();
            _chkMask.Unchecked += (_, _) => SaveMaskFlag();
            topPanel.Children.Add(_chkMask);
            top.Child = topPanel;
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            // 中部：列表 + 预览
            var center = new Grid { Margin = new Thickness(12, 0, 12, 12) };
            center.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
            center.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
            center.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 90 });

            _list = new ListBox
            {
                BorderThickness = new Thickness(1),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetAutomationId(_list, "dbHistoryList");
            _list.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            _list.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            _list.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            _list.SetResourceReference(Control.BorderBrushProperty, "Tk.Border");
            _list.SelectionChanged += (_, _) => ShowSelected();
            _list.MouseDoubleClick += (_, _) => Pick(insertAtCaret: false);
            Grid.SetRow(_list, 0);
            center.Children.Add(_list);

            var splitter = new GridSplitter
            {
                Height = 8,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                Background = Brushes.Transparent
            };
            Grid.SetRow(splitter, 1);
            center.Children.Add(splitter);

            _preview = ToolUi.MakeEditor(readOnly: true);
            _preview.TextWrapping = TextWrapping.Wrap;
            _preview.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            AutomationProperties.SetAutomationId(_preview, "dbHistoryPreview");
            var previewHost = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Child = _preview
            };
            previewHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            previewHost.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            Grid.SetRow(previewHost, 2);
            center.Children.Add(previewHost);

            root.Children.Add(center);
            Content = root;

            var file = _store.Load();
            _chkMask.IsChecked = file.MaskLiterals;
            _entries = file.Entries;
            Reload();
            Loaded += (_, _) => { try { _search.Edit.Focus(); } catch { } };
        }

        private DbHistoryEntry? Selected()
            => _list.SelectedItem is ListBoxItem { Tag: DbHistoryEntry entry } ? entry : null;

        private void Reload()
        {
            string text = (_search.Edit.Text ?? "").Trim();
            _list.Items.Clear();
            int shown = 0;
            foreach (var entry in _entries)
            {
                if (text.Length > 0 &&
                    entry.Sql.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0 &&
                    entry.Connection.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0 &&
                    entry.Database.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                var line = new TextBlock
                {
                    Text = Describe(entry),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                line.SetResourceReference(TextBlock.ForegroundProperty,
                    entry.Success ? "Tk.Text" : "Tk.DangerFg");
                line.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                line.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
                var item = new ListBoxItem { Content = line, Tag = entry, Padding = new Thickness(4, 3, 4, 3) };
                _list.Items.Add(item);
                shown++;
            }

            if (_list.Items.Count > 0) _list.SelectedIndex = 0;
            else
            {
                _preview.Text = "";
                UpdateButtons();
            }
            _lblStatus.Text = shown == _entries.Count
                ? $"共 {_entries.Count} 条（上限 {DbHistoryStore.MaxEntries} 条）"
                : $"筛选出 {shown} / {_entries.Count} 条";
        }

        private static string Describe(DbHistoryEntry entry)
        {
            string sql = (entry.Sql ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            if (sql.Length > 120) sql = sql[..120] + "…";
            string where = string.IsNullOrEmpty(entry.Database)
                ? entry.Connection
                : entry.Connection + "/" + entry.Database;
            string result = entry.Success
                ? $"{entry.ElapsedMs:0} ms · {entry.Rows:N0} 行"
                : "失败";
            return $"{entry.ExecutedAt.ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}  ·  {where}  ·  {result}  ·  {sql}";
        }

        private void ShowSelected()
        {
            var entry = Selected();
            if (entry == null)
            {
                _preview.Text = "";
                UpdateButtons();
                return;
            }
            _preview.Text = entry.Success
                ? entry.Sql
                : entry.Sql + "\r\n\r\n-- 错误：\r\n" + entry.Error;
            _preview.CaretIndex = 0;
            _preview.ScrollToHome();
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            bool has = Selected() != null;
            _btnFill.IsEnabled = has;
            _btnInsert.IsEnabled = has;
            _btnCopy.IsEnabled = has;
            _btnDelete.IsEnabled = has;
        }

        private void Pick(bool insertAtCaret)
        {
            var entry = Selected();
            if (entry == null) return;
            ResultSql = entry.Sql;
            InsertAtCaret = insertAtCaret;
            DialogResult = true;
        }

        private void CopySelected()
        {
            var entry = Selected();
            if (entry == null) return;
            try
            {
                Clipboard.SetText(entry.Sql ?? "");
                _lblStatus.Text = "已复制 SQL 到剪贴板";
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "复制失败：" + ex.Message;
            }
        }

        private void DeleteSelected()
        {
            var entry = Selected();
            if (entry == null) return;
            if (!_store.Remove(entry.Id, out string error))
            {
                _lblStatus.Text = "删除失败：" + error;
                return;
            }
            _entries = _store.Load().Entries;
            Reload();
        }

        private void ClearAll()
        {
            if (_entries.Count == 0) return;
            if (Alert.ShowConfirm(this, $"确定清空全部 {_entries.Count} 条执行历史吗？", "清空历史") != MessageBoxResult.Yes)
                return;
            if (!_store.Clear(out string error))
            {
                _lblStatus.Text = "清空失败：" + error;
                return;
            }
            _entries = _store.Load().Entries;
            Reload();
        }

        private void SaveMaskFlag()
        {
            var file = _store.Load();
            file.MaskLiterals = _chkMask.IsChecked == true;
            if (!_store.Save(file, out string error))
                _lblStatus.Text = "保存设置失败：" + error;
        }

        /// <summary>打开历史对话框；返回要回填的 SQL 与回填方式，取消时返回 null。</summary>
        public static (string Sql, bool InsertAtCaret)? Show(Window? owner)
        {
            var dlg = new DbHistoryDialog();
            if (owner != null)
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            if (dlg.ShowDialog() != true || dlg.ResultSql == null) return null;
            return (dlg.ResultSql, dlg.InsertAtCaret);
        }
    }
}
