using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace wxd.files.wpf
{
    /// <summary>目标列选择对话框（对齐 WinForms TargetColumnSelectDialog）— 冻结行数据单选面板，支持表头行显示与搜索。</summary>
    public sealed class TargetColumnSelectDialog : Window
    {
        private sealed class ColRow
        {
            public int Col { get; set; }
            public List<string> Values { get; set; } = new();
        }

        private readonly ListView _lv = new() { BorderThickness = new Thickness(0) };
        private readonly DataTable _frozenData;
        private readonly int _frozenRows;
        private readonly int _headerRowIndex;
        private readonly TextBox _search;
        private int _selectedIndex;
        private string _selectedColumnName = "";

        public int SelectedColumnIndex => _selectedIndex;
        public string SelectedColumnName => _selectedColumnName ?? "";

        public TargetColumnSelectDialog(DataTable frozenData, int frozenRows, int initialSelection,
            int headerRowIndex = -1, string title = "选择目标列")
        {
            _frozenData = frozenData;
            _frozenRows = frozenRows;
            _headerRowIndex = headerRowIndex;
            _selectedIndex = initialSelection;
            Title = title;
            Width = 780; Height = 520; MinWidth = 560; MinHeight = 400;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResize;
            ShowInTaskbar = false;
            SetResourceReference(StyleProperty, "TkWindow");

            var topPanel = new DockPanel();
            var hint = DialogUi.Label("请点击行选择目标关联列（单选）:", muted: true);
            var (searchHost, searchEdit) = DialogUi.Field("搜索列...", 220);
            _search = searchEdit;
            _search.TextChanged += (_, _) => PopulateList(_search.Text.Trim());
            DockPanel.SetDock(searchHost, Dock.Right);
            topPanel.Children.Add(searchHost);
            topPanel.Children.Add(hint);
            var top = DialogUi.ChromeBar(topPanel, top: true);

            _lv.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            _lv.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            _lv.SelectionMode = SelectionMode.Single;
            _lv.SelectionChanged += (_, _) =>
            {
                if (_lv.SelectedItem is ColRow row)
                {
                    _selectedIndex = row.Col;
                    _selectedColumnName = row.Values.Count > 0 ? row.Values[0] : "";
                }
            };

            var bar = new DockPanel();
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            var btnCancel = DialogUi.Btn("取消");
            btnCancel.IsCancel = true;
            btnCancel.Click += (_, _) => DialogResult = false;
            var btnOk = DialogUi.Btn("确定", primary: true);
            btnOk.IsDefault = true;
            btnOk.Margin = new Thickness(8, 0, 0, 0);
            btnOk.Click += (_, _) => DialogResult = true;
            right.Children.Add(btnCancel);
            right.Children.Add(btnOk);
            DockPanel.SetDock(right, Dock.Right);
            bar.Children.Add(right);
            var bottom = DialogUi.ChromeBar(bar, top: false);

            var root = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(top);
            root.Children.Add(bottom);
            root.Children.Add(_lv);
            Content = root;

            PopulateList("");
            Loaded += (_, _) => _lv.Focus();
        }

        private void PopulateList(string filter)
        {
            int frozenCount = Math.Min(_frozenRows > 0 ? _frozenRows : 2, _frozenData.Rows.Count);
            bool hasHeaderRow = _headerRowIndex >= 0 && _headerRowIndex < _frozenData.Rows.Count && _headerRowIndex < frozenCount;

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
            var emptyRoot = new FrameworkElementFactory(typeof(TextBlock));
            gv.Columns.Add(new GridViewColumn
            {
                Header = "选择",
                Width = 50,
                CellTemplate = new DataTemplate { VisualTree = emptyRoot }
            });
            int vi = 0;
            if (hasHeaderRow)
                gv.Columns.Add(TextCol($"字段名(行{_headerRowIndex + 1})", 160, vi++));
            for (int r = 0; r < frozenCount; r++)
            {
                if (r == _headerRowIndex) continue;
                gv.Columns.Add(TextCol($"行{r + 1}", 140, vi++));
            }
            _lv.View = gv;

            var rows = new List<ColRow>();
            for (int col = 0; col < _frozenData.Columns.Count; col++)
            {
                var row = new ColRow { Col = col };
                if (hasHeaderRow)
                    row.Values.Add(_frozenData.Rows[_headerRowIndex][col]?.ToString() ?? "");
                for (int r = 0; r < frozenCount; r++)
                {
                    if (r == _headerRowIndex) continue;
                    row.Values.Add(_frozenData.Rows[r][col]?.ToString() ?? "");
                }
                if (!string.IsNullOrEmpty(filter) &&
                    !row.Values.Any(v => v.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0))
                    continue;
                rows.Add(row);
            }
            _lv.ItemsSource = rows;

            if (_selectedIndex >= 0)
            {
                var hit = rows.FirstOrDefault(r => r.Col == _selectedIndex);
                if (hit != null)
                {
                    _lv.SelectedItem = hit;
                    _lv.ScrollIntoView(hit);
                }
            }
        }

        private static GridViewColumn TextCol(string header, double width, int valueIndex)
        {
            // 单元格带右下网格线（对齐 WinForms GridLines=true）
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            border.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 1, 1));
            var tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new Binding($"Values[{valueIndex}]"));
            tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            tb.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 2, 6, 2));
            border.AppendChild(tb);
            return new GridViewColumn
            {
                Header = header,
                Width = width,
                CellTemplate = new DataTemplate { VisualTree = border }
            };
        }
    }
}