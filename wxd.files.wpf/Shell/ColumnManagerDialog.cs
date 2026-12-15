using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 列管理对话框（对齐 WinForms ColumnManagerDialog）：
    /// 顶部 全选/取消全选 + 搜索列；列表 选择(复选)/字段名(行N)/映射名(行N)/其它冻结行/关联；
    /// 底部 管理模板/引用模板/关联设置 + 取消/确定。第 0 列锁定恒选。
    /// </summary>
    public sealed class ColumnManagerDialog : Window
    {
        private sealed class ColRow : INotifyPropertyChanged
        {
            public int Col { get; set; }
            public List<string> Values { get; set; } = new();
            public bool CanEdit { get; set; } = true;

            private string _linkText = "";
            public string LinkText
            {
                get => _linkText;
                set { if (_linkText == value) return; _linkText = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LinkText))); }
            }

            private bool _checked;
            public bool IsChecked
            {
                get => _checked;
                set { if (_checked == value) return; _checked = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked))); }
            }
            public event PropertyChangedEventHandler? PropertyChanged;
        }

        private readonly List<ColRow> _rows = new();
        private readonly bool[] _states;
        private readonly int _lockedColumn;
        private readonly ListView _lv = new() { BorderThickness = new Thickness(0) };
        private readonly TextBox _search = new();
        private readonly List<ColumnLinkConfig> _links;
        private readonly string _rootDir;
        private readonly string _currentFilePath;
        private readonly int _frozenRows;
        private readonly int _headerRowIndex;
        private readonly List<(string display, string fullPath)> _fileEntries;

        public ColumnManagerDialog(DataTable dt, bool[] checkedStates, int frozenRows, int lockedColumnIndex,
            string rootDir, string currentFilePath, string fileRel,
            int headerRowIndex, int mappingRowIndex,
            List<ColumnLinkConfig>? columnLinks,
            List<(string display, string fullPath)>? fileEntries = null)
        {
            Title = "列管理";
            Width = 980; Height = 520; MinWidth = 600; MinHeight = 300;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResize;
            SetResourceReference(StyleProperty, "TkWindow");

            _lockedColumn = lockedColumnIndex;
            _rootDir = rootDir;
            _currentFilePath = currentFilePath;
            _frozenRows = frozenRows;
            _headerRowIndex = headerRowIndex;
            _fileEntries = fileEntries ?? new();
            _links = columnLinks != null ? new List<ColumnLinkConfig>(columnLinks) : new();
            int colCount = dt.Columns.Count;
            _states = new bool[colCount];
            if (checkedStates != null)
                for (int i = 0; i < colCount && i < checkedStates.Length; i++) _states[i] = checkedStates[i];
            if (colCount > 0) _states[Math.Max(0, lockedColumnIndex)] = true;

            BuildRows(dt, frozenRows, headerRowIndex, mappingRowIndex, fileRel);

            // 顶部工具条
            var top = new Border
            {
                Background = (Brush)FindResource("Tk.Chrome"),
                BorderBrush = (Brush)FindResource("Tk.Border"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 6, 8, 6)
            };
            var topPanel = new StackPanel { Orientation = Orientation.Horizontal };
            var btnAll = new Button { Content = "全选", Style = (Style)FindResource("TkGhostButton") };
            btnAll.Click += (_, _) => SetAll(true);
            var btnNone = new Button { Content = "取消全选", Style = (Style)FindResource("TkGhostButton"), Margin = new Thickness(6, 0, 0, 0) };
            btnNone.Click += (_, _) => SetAll(false);
            _search.Style = (Style)FindResource("TkInput");
            _search.Width = 220; _search.Margin = new Thickness(10, 0, 0, 0);
            _search.ToolTip = "搜索列...";
            var ph = new TextBlock { Text = "搜索列...", IsHitTestVisible = false, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            _search.TextChanged += (_, _) =>
            {
                ph.Visibility = string.IsNullOrEmpty(_search.Text) ? Visibility.Visible : Visibility.Collapsed;
                ApplyFilter(_search.Text.Trim());
            };
            ph.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            var searchGrid = new Grid { Margin = new Thickness(10, 0, 0, 0), Width = 220 };
            _search.Margin = new Thickness(0);
            searchGrid.Children.Add(_search);
            searchGrid.Children.Add(ph);
            topPanel.Children.Add(btnAll);
            topPanel.Children.Add(btnNone);
            topPanel.Children.Add(searchGrid);
            top.Child = topPanel;

            // 底部按钮条
            var bottom = new Border
            {
                Background = (Brush)FindResource("Tk.Chrome"),
                BorderBrush = (Brush)FindResource("Tk.Border"),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(8, 6, 8, 6)
            };
            var bar = new DockPanel();
            var leftBtns = new StackPanel { Orientation = Orientation.Horizontal };
            var btnTplManage = new Button { Content = "管理模板", Style = (Style)FindResource("TkGhostButton") };
            btnTplManage.Click += (_, _) => OnTemplateManageClick();
            var btnTplRef = new Button { Content = "引用模板", Style = (Style)FindResource("TkGhostButton"), Margin = new Thickness(6, 0, 0, 0) };
            btnTplRef.Click += (_, _) => OnTemplateRefClick();
            var btnLink = new Button { Content = "关联设置", Style = (Style)FindResource("TkGhostButton"), Margin = new Thickness(6, 0, 0, 0) };
            btnLink.Click += (_, _) => OnLinkManageClick();
            leftBtns.Children.Add(btnTplManage);
            leftBtns.Children.Add(btnTplRef);
            leftBtns.Children.Add(btnLink);
            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
            var btnCancel = new Button { Content = "取消", Style = (Style)FindResource("TkGhostButton"), MinWidth = 76, IsCancel = true };
            btnCancel.Click += (_, _) => { DialogResult = false; };
            var btnOk = new Button { Content = "确定", Style = (Style)FindResource("TkButton"), MinWidth = 76, Margin = new Thickness(8, 0, 0, 0), IsDefault = true };
            btnOk.Click += (_, _) => { CollectStates(); DialogResult = true; };
            rightBtns.Children.Add(btnCancel);
            rightBtns.Children.Add(btnOk);
            DockPanel.SetDock(rightBtns, Dock.Right);
            bar.Children.Add(rightBtns);
            bar.Children.Add(leftBtns);
            bottom.Child = bar;

            BuildColumns(dt, frozenRows, headerRowIndex, mappingRowIndex);
            _lv.ItemsSource = _rows;

            var root = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(top);
            root.Children.Add(bottom);
            root.Children.Add(_lv);
            Content = root;

            Loaded += (_, _) => _lv.Focus();
        }

        public bool[] GetCheckedStates() => _states;
        public List<ColumnLinkConfig> GetColumnLinks() => _links;

        private string GetRelativePath(string fullPath)
        {
            if (string.IsNullOrEmpty(_rootDir) || string.IsNullOrEmpty(fullPath))
                return System.IO.Path.GetFileName(fullPath);
            if (fullPath.StartsWith(_rootDir, StringComparison.OrdinalIgnoreCase))
                return fullPath.Substring(_rootDir.Length).TrimStart(System.IO.Path.DirectorySeparatorChar);
            return System.IO.Path.GetFileName(fullPath);
        }

        private void OnTemplateManageClick()
        {
            if (string.IsNullOrEmpty(_rootDir))
            {
                Alert.Show(this, "未设置目录路径，无法管理模板");
                return;
            }
            var dialog = new LinkTemplateDialog(mode: false, _fileEntries, _frozenRows, _headerRowIndex, _rootDir) { Owner = this };
            dialog.ShowDialog();
            if (dialog.TemplatesChanged)
                UpdateLinkColumnInListView();
        }

        private void OnLinkManageClick()
        {
            if (_lv.SelectedItem is not ColRow sel)
            {
                Alert.Show(this, "请先在列表中选择要设置关联的列（点击行选中）");
                return;
            }
            int colIndex = sel.Col;
            string currentRelPath = GetRelativePath(_currentFilePath);

            var existingLink = _links.Find(l =>
                l.SourceFile.Equals(currentRelPath, StringComparison.OrdinalIgnoreCase) &&
                l.SourceColumnIndex == colIndex);
            var linkCopy = existingLink?.DeepClone();

            var setupDialog = new ColumnLinkSetupDialog(
                _fileEntries, currentRelPath, colIndex, _rootDir, _frozenRows,
                linkCopy, _headerRowIndex)
            { Owner = this };
            if (setupDialog.ShowDialog() == true)
            {
                var newLink = setupDialog.GetResult();
                _links.RemoveAll(l =>
                    l.SourceFile.Equals(currentRelPath, StringComparison.OrdinalIgnoreCase) &&
                    l.SourceColumnIndex == colIndex);
                if (newLink != null)
                    _links.Add(newLink);
                UpdateLinkColumnInListView();
            }
        }

        private void OnTemplateRefClick()
        {
            if (_lv.SelectedItem is not ColRow sel)
            {
                Alert.Show(this, "请先在列表中选择要引用模板的列（点击行选中）");
                return;
            }
            if (string.IsNullOrEmpty(_rootDir))
            {
                Alert.Show(this, "未设置目录路径，无法管理模板");
                return;
            }

            var dialog = new LinkTemplateDialog(mode: true, _fileEntries, _frozenRows, _headerRowIndex, _rootDir) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.IsTemplateSelected)
            {
                int colIndex = sel.Col;
                string currentRelPath = GetRelativePath(_currentFilePath);

                var template = LinkTemplateManager.GetTemplate(dialog.SelectedTemplateUid!);
                if (template == null) return;

                _links.RemoveAll(l =>
                    l.SourceFile.Equals(currentRelPath, StringComparison.OrdinalIgnoreCase) &&
                    l.SourceColumnIndex == colIndex);
                // 只记 TemplateUid，不复制配置，运行时从模板实时读取（口径同 WinForms）
                _links.Add(new ColumnLinkConfig
                {
                    SourceFile = currentRelPath,
                    SourceColumnIndex = colIndex,
                    TemplateUid = template.Uid
                });
                UpdateLinkColumnInListView();
            }
        }

        private void UpdateLinkColumnInListView()
        {
            string currentRelPath = GetRelativePath(_currentFilePath);
            foreach (var row in _rows)
            {
                var link = _links.Find(l =>
                    l.SourceFile.Equals(currentRelPath, StringComparison.OrdinalIgnoreCase) &&
                    l.SourceColumnIndex == row.Col);
                row.LinkText = LinkDisplay(link);
            }
        }

        private void BuildRows(DataTable dt, int frozenRows, int headerRowIndex, int mappingRowIndex, string fileRel)
        {
            int frozenCount = Math.Min(frozenRows, dt.Rows.Count);
            void AddVal(ColRow row, int r, int col) => row.Values.Add(r < dt.Rows.Count && col < dt.Columns.Count ? (dt.Rows[r][col]?.ToString() ?? "") : "");
            for (int col = 0; col < dt.Columns.Count; col++)
            {
                var row = new ColRow { Col = col, IsChecked = _states[col], CanEdit = col != _lockedColumn };
                if (headerRowIndex >= 0 && headerRowIndex < dt.Rows.Count && headerRowIndex < frozenCount) AddVal(row, headerRowIndex, col);
                if (mappingRowIndex >= 0 && mappingRowIndex < dt.Rows.Count && mappingRowIndex < frozenCount && mappingRowIndex != headerRowIndex) AddVal(row, mappingRowIndex, col);
                for (int r = 0; r < frozenCount; r++)
                {
                    if (r == headerRowIndex || r == mappingRowIndex) continue;
                    AddVal(row, r, col);
                }
                var link = _links.Find(l =>
                    l.SourceFile.Equals(GetRelativePath(_currentFilePath), StringComparison.OrdinalIgnoreCase) &&
                    l.SourceColumnIndex == col);
                row.LinkText = LinkDisplay(link);
                _rows.Add(row);
            }
        }

        private static string LinkDisplay(ColumnLinkConfig? link)
        {
            if (link == null) return "";
            if (!string.IsNullOrEmpty(link.TemplateUid))
            {
                var template = LinkTemplateManager.GetTemplate(link.TemplateUid);
                return template != null ? $"📋{template.Name}" : "📋(模板已删除)";
            }
            int n = link.FieldLinks?.Count(f => !string.IsNullOrEmpty(f.TargetFile)) ?? 0;
            return n > 0 ? $"⚡{n}字段" : "📋格式";
        }

        private void BuildColumns(DataTable dt, int frozenRows, int headerRowIndex, int mappingRowIndex)
        {
            int frozenCount = Math.Min(frozenRows, dt.Rows.Count);
            var gv = new GridView();
            gv.ColumnHeaderContainerStyle = new Style(typeof(GridViewColumnHeader))
            {
                Setters =
                {
                    new Setter(Control.BackgroundProperty, FindResource("Tk.Header")),
                    new Setter(Control.ForegroundProperty, FindResource("Tk.Text")),
                    new Setter(Control.FontFamilyProperty, Theme.Head),
                    new Setter(Control.PaddingProperty, new Thickness(6, 4, 6, 4))
                }
            };

            // 选择（复选）
            var checkRoot = new FrameworkElementFactory(typeof(CheckBox));
            checkRoot.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            checkRoot.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
                new Binding("IsChecked") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
            checkRoot.SetBinding(UIElement.IsEnabledProperty, new Binding("CanEdit"));
            var checkTpl = new DataTemplate { VisualTree = checkRoot };
            gv.Columns.Add(new GridViewColumn { Header = "选择", Width = 50, CellTemplate = checkTpl });

            int vi = 0;
            if (headerRowIndex >= 0 && headerRowIndex < dt.Rows.Count && headerRowIndex < frozenCount)
                gv.Columns.Add(TextCol($"字段名(行{headerRowIndex + 1})", 140, vi++));
            if (mappingRowIndex >= 0 && mappingRowIndex < dt.Rows.Count && mappingRowIndex < frozenCount && mappingRowIndex != headerRowIndex)
                gv.Columns.Add(TextCol($"映射名(行{mappingRowIndex + 1})", 140, vi++));
            for (int r = 0; r < frozenCount; r++)
            {
                if (r == headerRowIndex || r == mappingRowIndex) continue;
                gv.Columns.Add(TextCol($"行{r + 1}", 130, vi++));
            }
            var linkRoot = new FrameworkElementFactory(typeof(TextBlock));
            linkRoot.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            linkRoot.SetBinding(TextBlock.TextProperty, new Binding("LinkText"));
            var linkTpl = new DataTemplate { VisualTree = linkRoot };
            gv.Columns.Add(new GridViewColumn { Header = "关联", Width = 100, CellTemplate = linkTpl });

            _lv.View = gv;
            _lv.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            _lv.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            _lv.SelectionMode = SelectionMode.Single;
        }

        private static GridViewColumn TextCol(string header, double width, int valueIndex)
        {
            var tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new Binding($"Values[{valueIndex}]"));
            tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            var tpl = new DataTemplate { VisualTree = tb };
            return new GridViewColumn { Header = header, Width = width, CellTemplate = tpl };
        }

        private void ApplyFilter(string filter)
        {
            if (string.IsNullOrEmpty(filter)) { _lv.ItemsSource = _rows; return; }
            var filtered = _rows.Where(r =>
                r.Values.Any(v => v.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                || r.LinkText.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            _lv.ItemsSource = filtered;
        }

        private void SetAll(bool check)
        {
            foreach (var row in _rows)
            {
                if (row.Col == _lockedColumn) { row.IsChecked = true; continue; }
                row.IsChecked = check;
            }
        }

        private void CollectStates()
        {
            foreach (var row in _rows)
            {
                if (row.Col >= 0 && row.Col < _states.Length) _states[row.Col] = row.Col == _lockedColumn || row.IsChecked;
            }
            if (_states.Length > 0) _states[Math.Max(0, _lockedColumn)] = true;
        }
    }
}
