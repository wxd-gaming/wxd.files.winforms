using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 保存的查询库：按名字或 SQL 过滤、双击或按钮回填到编辑器、插入到光标、复制、改名、删除。
    /// 与执行历史的区别是这里的内容由用户主动保存，删除是显式操作，没有自动淘汰。
    /// </summary>
    internal sealed class DbSavedQueryDialog : Window
    {
        private readonly DbSavedQueryStore _store = new();
        private readonly ToolField _search;
        private readonly ListBox _list;
        private readonly TextBox _preview;
        private readonly TextBlock _lblStatus;
        private readonly Button _btnFill;
        private readonly Button _btnInsert;
        private readonly Button _btnCopy;
        private readonly Button _btnRename;
        private readonly Button _btnDelete;
        private List<DbSavedQuery> _items = new();

        public string? ResultSql { get; private set; }
        public bool InsertAtCaret { get; private set; }

        private DbSavedQueryDialog()
        {
            Title = "保存的查询";
            Width = 900;
            Height = 620;
            MinWidth = 580;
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
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblStatus.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblStatus.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            Grid.SetColumn(_lblStatus, 0);
            barGrid.Children.Add(_lblStatus);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            _btnCopy = DialogUi.Btn("复制");
            _btnCopy.MinWidth = 72;
            _btnCopy.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnCopy, "dbSavedCopy");
            _btnCopy.Click += (_, _) => CopySelected();
            buttons.Children.Add(_btnCopy);

            _btnRename = DialogUi.Btn("改名…");
            _btnRename.MinWidth = 80;
            _btnRename.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnRename, "dbSavedRename");
            _btnRename.Click += (_, _) => RenameSelected();
            buttons.Children.Add(_btnRename);

            _btnDelete = DialogUi.Btn("删除");
            _btnDelete.MinWidth = 72;
            _btnDelete.Margin = new Thickness(0, 0, 16, 0);
            AutomationProperties.SetAutomationId(_btnDelete, "dbSavedDelete");
            _btnDelete.Click += (_, _) => DeleteSelected();
            buttons.Children.Add(_btnDelete);

            var btnClose = DialogUi.Btn("关闭");
            btnClose.MinWidth = 72;
            btnClose.Margin = new Thickness(0, 0, 8, 0);
            btnClose.IsCancel = true;
            btnClose.Click += (_, _) => Close();
            buttons.Children.Add(btnClose);

            _btnInsert = DialogUi.Btn("插入到光标");
            _btnInsert.MinWidth = 96;
            _btnInsert.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnInsert, "dbSavedInsert");
            _btnInsert.Click += (_, _) => Pick(insertAtCaret: true);
            buttons.Children.Add(_btnInsert);

            _btnFill = DialogUi.Btn("回填到编辑器", primary: true);
            _btnFill.MinWidth = 112;
            _btnFill.IsDefault = true;
            AutomationProperties.SetAutomationId(_btnFill, "dbSavedFill");
            _btnFill.Click += (_, _) => Pick(insertAtCaret: false);
            buttons.Children.Add(_btnFill);

            Grid.SetColumn(buttons, 1);
            barGrid.Children.Add(buttons);
            bar.Child = barGrid;
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);

            // 顶部：搜索
            var top = new Border { Padding = new Thickness(12, 10, 12, 6) };
            var topPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _search = ToolUi.MakeField("搜索名称 / SQL / 库…", 360, new Thickness(0, 0, 12, 0));
            AutomationProperties.SetAutomationId(_search.Edit, "dbSavedSearch");
            _search.Edit.TextChanged += (_, _) => Reload();
            topPanel.Children.Add(_search);
            var hint = new TextBlock
            {
                Text = "在 SQL 页签用「存为查询」把当前 SQL 存进来；同名保存会覆盖。",
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            hint.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            hint.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            topPanel.Children.Add(hint);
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
            AutomationProperties.SetAutomationId(_list, "dbSavedList");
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
            AutomationProperties.SetAutomationId(_preview, "dbSavedPreview");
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

            _items = _store.Load().Items;
            Reload();
            Loaded += (_, _) => { try { _search.Edit.Focus(); } catch { } };
        }

        private DbSavedQuery? Selected()
            => _list.SelectedItem is ListBoxItem { Tag: DbSavedQuery item } ? item : null;

        private void Reload()
        {
            string text = (_search.Edit.Text ?? "").Trim();
            _list.Items.Clear();
            int shown = 0;
            foreach (var item in _items)
            {
                if (text.Length > 0 &&
                    item.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0 &&
                    item.Sql.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0 &&
                    item.Database.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                var line = new TextBlock
                {
                    Text = Describe(item),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                line.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
                line.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                line.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
                var row = new ListBoxItem { Content = line, Tag = item, Padding = new Thickness(4, 3, 4, 3) };
                _list.Items.Add(row);
                shown++;
            }

            if (_list.Items.Count > 0) _list.SelectedIndex = 0;
            else
            {
                _preview.Text = "";
                UpdateButtons();
            }
            _lblStatus.Text = shown == _items.Count
                ? $"共 {_items.Count} 条（上限 {DbSavedQueryStore.MaxEntries} 条）"
                : $"筛选出 {shown} / {_items.Count} 条";
        }

        private static string Describe(DbSavedQuery item)
        {
            string sql = (item.Sql ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            if (sql.Length > 90) sql = sql[..90] + "…";
            string where = string.IsNullOrEmpty(item.Database) ? item.Connection : item.Connection + "/" + item.Database;
            return $"{item.Name}  ·  {where}  ·  {item.UpdatedAt.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)}  ·  {sql}";
        }

        private void ShowSelected()
        {
            var item = Selected();
            if (item == null)
            {
                _preview.Text = "";
                UpdateButtons();
                return;
            }
            _preview.Text = item.Sql;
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
            _btnRename.IsEnabled = has;
            _btnDelete.IsEnabled = has;
        }

        private void Pick(bool insertAtCaret)
        {
            var item = Selected();
            if (item == null) return;
            ResultSql = item.Sql;
            InsertAtCaret = insertAtCaret;
            DialogResult = true;
        }

        private void CopySelected()
        {
            var item = Selected();
            if (item == null) return;
            try
            {
                Clipboard.SetText(item.Sql ?? "");
                _lblStatus.Text = "已复制 SQL 到剪贴板";
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "复制失败：" + ex.Message;
            }
        }

        private void RenameSelected()
        {
            var item = Selected();
            if (item == null) return;
            string? name = InputDialog.Prompt(this, "改名", "新的查询名称（不能与已有查询重名）：", item.Name);
            if (string.IsNullOrWhiteSpace(name)) return;
            if (!_store.Rename(item.Id, name, out string error))
            {
                _lblStatus.Text = "改名失败：" + error;
                return;
            }
            string id = item.Id;
            _items = _store.Load().Items;
            Reload();
            SelectById(id);
            _lblStatus.Text = $"已改名为「{name}」";
        }

        private void DeleteSelected()
        {
            var item = Selected();
            if (item == null) return;
            if (Alert.ShowConfirm(this, $"确定删除保存的查询「{item.Name}」吗？", "删除查询") != MessageBoxResult.Yes)
                return;
            if (!_store.Remove(item.Id, out string error))
            {
                _lblStatus.Text = "删除失败：" + error;
                return;
            }
            _items = _store.Load().Items;
            Reload();
        }

        private void SelectById(string id)
        {
            foreach (object? entry in _list.Items)
                if (entry is ListBoxItem { Tag: DbSavedQuery item } && string.Equals(item.Id, id, StringComparison.Ordinal))
                {
                    _list.SelectedItem = entry;
                    return;
                }
        }

        /// <summary>打开查询库；返回要回填的 SQL 与回填方式，取消时返回 null。</summary>
        public static (string Sql, bool InsertAtCaret)? Show(Window? owner)
        {
            var dlg = new DbSavedQueryDialog();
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
