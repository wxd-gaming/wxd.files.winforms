using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace wxd.files.wpf
{
    public sealed class GroupOption
    {
        public string Value { get; }
        public string Label { get; }
        public GroupOption(string value, string label)
        {
            Value = value;
            Label = label;
        }
    }

    /// <summary>
    /// 自定义命令管理（对齐 WinForms CustomCommandManagerForm）：
    /// 表格列：命令名(可编辑) / 执行的命令(双击或右键弹 CellEditDialog) / 工作目录(双击选目录) /
    /// 显示窗口(复选) / 分组(可输入新组名的下拉) / 按钮颜色(点击取色)；底部新增/复制/删除/上移/下移/取消/确定。
    /// </summary>
    public partial class CustomCommandManagerForm : Window
    {
        private sealed class RowVm : INotifyPropertyChanged
        {
            private readonly CustomCommandItem _m;
            private Brush _colorBrush;

            public RowVm(CustomCommandItem m)
            {
                _m = m;
                _colorBrush = CommandColorUtil.BrushOf(m.ButtonColor, Theme.P.Accent);
            }

            public CustomCommandItem Model => _m;

            public string Name
            {
                get => _m.Name;
                set
                {
                    value ??= "";
                    if (_m.Name == value) return;
                    _m.Name = value;
                    Raise(nameof(Name));
                }
            }

            public string Command
            {
                get => _m.Command;
                set
                {
                    value ??= "";
                    if (_m.Command == value) return;
                    _m.Command = value;
                    Raise(nameof(Command));
                    Raise(nameof(RowHeight));
                }
            }

            public string WorkDir
            {
                get => _m.WorkDir;
                set
                {
                    value ??= "";
                    if (_m.WorkDir == value) return;
                    _m.WorkDir = value;
                    Raise(nameof(WorkDir));
                }
            }

            public bool ShowWindow
            {
                get => _m.ShowWindow;
                set
                {
                    if (_m.ShowWindow == value) return;
                    _m.ShowWindow = value;
                    Raise(nameof(ShowWindow));
                }
            }

            public string GroupName
            {
                get => _m.GroupName;
                set
                {
                    value ??= "";
                    if (_m.GroupName == value) return;
                    _m.GroupName = value;
                    Raise(nameof(GroupName));
                }
            }

            public string ButtonColor
            {
                get => _m.ButtonColor;
                set
                {
                    value ??= CommandColorUtil.DefaultHex;
                    if (_m.ButtonColor == value) return;
                    _m.ButtonColor = value;
                    _colorBrush = CommandColorUtil.BrushOf(_m.ButtonColor, Theme.P.Accent);
                    Raise(nameof(ButtonColor));
                    Raise(nameof(ColorBrush));
                }
            }

            public Brush ColorBrush => _colorBrush;

            public double RowHeight => CalcRowHeight(Command);

            public static double CalcRowHeight(string? command)
            {
                if (string.IsNullOrEmpty(command)) return 52;
                int lines = command!.Split('\n').Length;
                double estimate = Math.Max(lines * 16.0, 60.0) + 30.0;
                return Math.Min(estimate, 230.0);
            }

            public event PropertyChangedEventHandler? PropertyChanged;
            private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        private readonly ObservableCollection<RowVm> _rows = new();
        private readonly ObservableCollection<GroupOption> _groupOptions = new();

        public ObservableCollection<GroupOption> GroupOptions => _groupOptions;

        public CustomCommandManagerForm()
        {
            InitializeComponent();
            DataContext = this;

            _groupOptions.Add(new GroupOption("", "(独立按钮)"));

            var list = CsvSettings.GetCustomCommands();
            var groups = list
                .Select(c => c.GroupName)
                .Where(g => !string.IsNullOrWhiteSpace(g))
                .Distinct()
                .OrderBy(g => g, StringComparer.Ordinal)
                .ToList();
            foreach (var g in groups) _groupOptions.Add(new GroupOption(g, g));

            foreach (var item in list) _rows.Add(new RowVm(item));
            grid.ItemsSource = _rows;

            Loaded += (_, _) =>
            {
                ApplyColumnWidths();
                if (_rows.Count > 0) grid.SelectedIndex = 0;
                grid.Focus();
            };
        }

        // ==================== 列宽（Fill 权重 25/40/30/10/15/12） ====================

        private void OnGridSizeChanged(object sender, SizeChangedEventArgs e) => ApplyColumnWidths();

        private void ApplyColumnWidths()
        {
            if (grid.ActualWidth <= 0) return;
            double avail = Math.Max(300, grid.ActualWidth - SystemParameters.VerticalScrollBarWidth - 2);
            double[] weights = { 25, 40, 30, 10, 15, 12 };
            GridViewColumn[] cols = { colName, colCmd, colWorkDir, colShowWindow, colGroup, colColor };
            double total = weights.Sum();
            for (int i = 0; i < cols.Length; i++)
                cols[i].Width = Math.Max(30, avail * weights[i] / total);
        }

        // ==================== 表格交互 ====================

        private static ListViewItem? ItemFromSource(object source)
        {
            var dep = source as DependencyObject;
            while (dep != null && dep is not ListViewItem)
                dep = dep is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(dep)
                    : LogicalTreeHelper.GetParent(dep);
            return dep as ListViewItem;
        }

        private void OnGridPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            var item = ItemFromSource(e.OriginalSource);
            if (item != null && !item.IsSelected) grid.SelectedItem = item.DataContext;
        }

        private void OnGridPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Delete) return;
            if (Keyboard.FocusedElement is TextBoxBase or ComboBox) return;
            DeleteSelectedRow();
            e.Handled = true;
        }

        private void OnCommandCellMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount < 2) return;
            if (sender is FrameworkElement fe && fe.DataContext is RowVm row)
            {
                grid.SelectedItem = row;
                EditCommand(row);
                e.Handled = true;
            }
        }

        private void OnCommandCellMouseRightDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is RowVm row)
            {
                grid.SelectedItem = row;
                EditCommand(row);
                e.Handled = true;
            }
        }

        private void EditCommand(RowVm row)
        {
            int rowIndex = _rows.IndexOf(row);
            var dlg = new CellEditDialog(row.Command, rowIndex, 1, "", "执行的命令",
                closeOnSave: true, customTitle: $"编辑命令 — {row.Name}") { Owner = this };
            if (dlg.ShowDialog() == true)
                row.Command = dlg.CellValue;
        }

        private void OnWorkDirCellMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount < 2) return;
            if (sender is not FrameworkElement fe || fe.DataContext is not RowVm row) return;
            e.Handled = true;
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "选择工作目录",
                Multiselect = false
            };
            if (!string.IsNullOrEmpty(row.WorkDir) && System.IO.Directory.Exists(row.WorkDir))
                dlg.InitialDirectory = row.WorkDir;
            if (dlg.ShowDialog(this) != true) return;
            var dir = dlg.FolderName;
            if (!string.IsNullOrEmpty(dir)) row.WorkDir = dir;
        }

        private void OnColorCellMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement fe || fe.DataContext is not RowVm row) return;
            e.Handled = true;
            grid.SelectedItem = row;
            var fallback = Color.FromRgb(123, 31, 162);
            var initial = CommandColorUtil.Parse(row.ButtonColor, fallback);
            if (NativeColorPicker.Pick(this, initial, out var chosen))
                row.ButtonColor = CommandColorUtil.ToHtml(chosen);
        }

        private void EnsureGroupOption(string group)
        {
            if (string.IsNullOrWhiteSpace(group)) return;
            if (_groupOptions.Any(o => o.Value == group)) return;
            int insertAt = 1;
            while (insertAt < _groupOptions.Count &&
                   string.Compare(_groupOptions[insertAt].Value, group, StringComparison.Ordinal) <= 0)
                insertAt++;
            _groupOptions.Insert(insertAt, new GroupOption(group, group));
        }

        private void CommitGroupCombo(ComboBox cb)
        {
            if (cb.DataContext is not RowVm row) return;
            string text = (cb.Text ?? "").Trim();
            if (text == "(独立按钮)" || text.Length == 0)
            {
                row.GroupName = "";
                return;
            }
            EnsureGroupOption(text);
            row.GroupName = text;
        }

        private void OnGroupComboLostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is ComboBox cb) CommitGroupCombo(cb);
        }

        private void OnGroupComboPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (sender is ComboBox cb) CommitGroupCombo(cb);
            grid.Focus();
        }

        // ==================== 行操作 ====================

        private RowVm? SelectedRow => grid.SelectedItem as RowVm;

        private void OnAdd(object sender, RoutedEventArgs e)
        {
            var item = new CustomCommandItem
            {
                Name = "新命令",
                Command = "",
                WorkDir = "",
                ShowWindow = false,
                ButtonColor = CommandColorUtil.DefaultHex,
                GroupName = ""
            };
            var row = new RowVm(item);
            _rows.Add(row);
            SelectAndEditName(row);
        }

        private void OnCopy(object sender, RoutedEventArgs e)
        {
            var source = SelectedRow;
            if (source == null) return;
            var copy = new CustomCommandItem
            {
                Name = source.Name + " (副本)",
                Command = source.Command,
                WorkDir = source.WorkDir,
                ShowWindow = source.ShowWindow,
                ButtonColor = source.ButtonColor,
                GroupName = source.GroupName
            };
            var row = new RowVm(copy);
            int idx = _rows.IndexOf(source);
            _rows.Insert(idx + 1, row);
            SelectAndEditName(row);
        }

        private void OnDelete(object sender, RoutedEventArgs e) => DeleteSelectedRow();

        private void DeleteSelectedRow()
        {
            var row = SelectedRow;
            if (row == null) return;
            int idx = _rows.IndexOf(row);
            _rows.Remove(row);
            if (_rows.Count > 0) grid.SelectedIndex = Math.Min(idx, _rows.Count - 1);
        }

        private void OnMoveUp(object sender, RoutedEventArgs e) => MoveRow(-1);

        private void OnMoveDown(object sender, RoutedEventArgs e) => MoveRow(1);

        private void MoveRow(int direction)
        {
            var row = SelectedRow;
            if (row == null) return;
            int idx = _rows.IndexOf(row);
            int newIdx = idx + direction;
            if (newIdx < 0 || newIdx >= _rows.Count) return;
            _rows.Move(idx, newIdx);
            grid.SelectedItem = row;
            grid.ScrollIntoView(row);
        }

        private void SelectAndEditName(RowVm row)
        {
            grid.SelectedItem = row;
            grid.ScrollIntoView(row);
            grid.UpdateLayout();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (grid.ItemContainerGenerator.ContainerFromItem(row) is not ListViewItem container) return;
                var tb = FindNameBox(container);
                if (tb == null) return;
                tb.Focus();
                tb.SelectAll();
            }), DispatcherPriority.Input);
        }

        private static TextBox? FindNameBox(DependencyObject root)
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is TextBox tb && (tb.Tag as string) == "NameBox") return tb;
                var found = FindNameBox(child);
                if (found != null) return found;
            }
            return null;
        }

        // ==================== 确定 / 取消 ====================

        private void OnOk(object sender, RoutedEventArgs e)
        {
            if (Keyboard.FocusedElement is ComboBox cb) CommitGroupCombo(cb);
            var list = _rows.Select(r => r.Model).ToList();
            CsvSettings.SetCustomCommands(list);
            DialogResult = true;
        }

        private void OnCancel(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
