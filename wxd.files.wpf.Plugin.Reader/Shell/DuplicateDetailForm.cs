using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>重复值详情窗体（对齐 WinForms DuplicateDetailForm）：可搜索、可复制、可双击跳转到行。</summary>
    public sealed class DuplicateDetailForm : Window
    {
        private sealed class DupRow
        {
            public string Value { get; set; } = "";
            public string Count { get; set; } = "";
            public string Rows { get; set; } = "";
        }

        private readonly List<(string Value, int Count, List<int> RowIndices)> _duplicates;
        private readonly FileTableData _fileData;
        private readonly Action<int> _navigateToRow;
        private readonly ListView _grid;
        private readonly GridView _gridView;
        private readonly GridViewColumn[] _cols;
        private readonly List<DupRow> _allRows = new();
        private readonly TextBox _search;
        private readonly TextBlock _summary;
        private readonly Border _summaryBar;

        public DuplicateDetailForm(
            List<(string Value, int Count, List<int> RowIndices)> duplicates,
            FileTableData fileData,
            Action<int> navigateToRow)
        {
            _duplicates = duplicates;
            _fileData = fileData;
            _navigateToRow = navigateToRow;

            Title = "重复值详情";
            Width = 766;
            Height = 589;
            MinWidth = 500;
            MinHeight = 350;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResize;
            ShowInTaskbar = false;
            SetResourceReference(StyleProperty, "TkWindow");

            var totalRedundant = _duplicates.Sum(d => d.Count - 1);
            _summary = new TextBlock
            {
                Text = $"共 {_duplicates.Count} 个重复值，{totalRedundant} 处冗余  |  双击某行可跳转到对应位置",
                Height = 30,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _summary.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            _summaryBar = new Border
            {
                Height = 30,
                BorderBrush = (Brush)FindResource("Tk.Border"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = _summary
            };

            var lblSearch = new TextBlock { Text = "搜索:", VerticalAlignment = VerticalAlignment.Center };
            lblSearch.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            var (searchHost, searchEdit) = DialogUi.Field("按重复值或行号筛选...");
            _search = searchEdit;
            _search.TextChanged += (_, _) => ApplyFilter();
            var topGrid = new Grid { Margin = new Thickness(8, 5, 8, 5) };
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(lblSearch, 0);
            topGrid.Children.Add(lblSearch);
            searchHost.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(searchHost, 1);
            topGrid.Children.Add(searchHost);
            var topBar = new Border
            {
                Background = (Brush)FindResource("Tk.Chrome"),
                BorderBrush = (Brush)FindResource("Tk.Divider"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = topGrid
            };

            _gridView = new GridView();
            _cols = new[]
            {
                MakeColumn("重复值", "Value", false),
                MakeColumn("次数", "Count", true),
                MakeColumn("所在行号", "Rows", false)
            };
            foreach (var c in _cols) _gridView.Columns.Add(c);
            _grid = new ListView
            {
                BorderThickness = new Thickness(0),
                SelectionMode = SelectionMode.Single,
                View = _gridView
            };
            _grid.SizeChanged += (_, e) => SizeColumns(e.NewSize.Width);
            _grid.MouseDoubleClick += OnGridDoubleClick;
            StyleGrid();

            var bar = new Border
            {
                Background = (Brush)FindResource("Tk.Chrome"),
                BorderBrush = (Brush)FindResource("Tk.Divider"),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(8, 6, 8, 6)
            };
            var barRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var btnClose = DialogUi.Btn("关闭");
            btnClose.MinWidth = 84;
            btnClose.Margin = new Thickness(8, 0, 0, 0);
            btnClose.Click += (_, _) => Close();
            var btnCopy = DialogUi.Btn("复制到剪贴板", primary: true);
            btnCopy.MinWidth = 84;
            btnCopy.Margin = new Thickness(8, 0, 0, 0);
            btnCopy.Click += (_, _) => CopyToClipboard();
            barRow.Children.Add(btnClose);
            barRow.Children.Add(btnCopy);
            bar.Child = barRow;

            var root = new DockPanel();
            DockPanel.SetDock(_summaryBar, Dock.Top);
            root.Children.Add(_summaryBar);
            DockPanel.SetDock(topBar, Dock.Top);
            root.Children.Add(topBar);
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);
            root.Children.Add(_grid);
            Content = root;

            ApplyTheme();
            Theme.Changed += ApplyTheme;
            Closed += (_, _) => Theme.Changed -= ApplyTheme;
            PopulateGrid();
        }

        private static GridViewColumn MakeColumn(string header, string path, bool center)
        {
            var root = new FrameworkElementFactory(typeof(Grid));
            root.SetValue(FrameworkElement.MarginProperty, new Thickness(-6, 0, -6, 0));

            var line = new FrameworkElementFactory(typeof(Border));
            line.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 1));
            line.SetValue(Border.BorderBrushProperty, new DynamicResourceExtension("Tk.GridLine"));
            line.SetValue(UIElement.IsHitTestVisibleProperty, false);
            root.AppendChild(line);

            var tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new Binding(path));
            tb.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            tb.SetValue(TextBlock.PaddingProperty, new Thickness(2, 0, 2, 0));
            tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            if (center) tb.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
            root.AppendChild(tb);

            var template = new DataTemplate { VisualTree = root };
            template.Seal();
            return new GridViewColumn { Header = header, Width = 120, CellTemplate = template };
        }

        private void SizeColumns(double totalWidth)
        {
            if (double.IsNaN(totalWidth) || totalWidth <= 0) return;
            double avail = Math.Max(150, totalWidth - SystemParameters.VerticalScrollBarWidth - 2);
            double[] weights = { 0.40, 0.10, 0.50 };
            for (int i = 0; i < _cols.Length; i++)
                _cols[i].Width = Math.Max(40, avail * weights[i]);
        }

        private void ApplyTheme()
        {
            var p = Theme.P;
            var signal = Theme.Signal(Color.FromRgb(180, 50, 30));
            var barBg = Theme.Mix(signal, p.Surface, 0.88);
            _summaryBar.Background = Freeze(barBg);
            _summary.Foreground = Freeze(Theme.EnsureContrast(signal, barBg));
            StyleGrid();
        }

        private static SolidColorBrush Freeze(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private void StyleGrid()
        {
            var p = Theme.P;
            _grid.Background = Freeze(p.Surface);
            _grid.Foreground = Freeze(p.Text);
            var headerStyle = new Style(typeof(GridViewColumnHeader));
            headerStyle.Setters.Add(new Setter(Control.BackgroundProperty, Freeze(p.Header)));
            headerStyle.Setters.Add(new Setter(Control.ForegroundProperty, Freeze(p.Text)));
            headerStyle.Setters.Add(new Setter(Control.BorderBrushProperty, Freeze(p.GridLine)));
            headerStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
            headerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 4, 6, 4)));
            headerStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));
            headerStyle.Setters.Add(new Setter(Control.FontFamilyProperty, Theme.Head));
            _gridView.ColumnHeaderContainerStyle = headerStyle;

            var itemStyle = new Style(typeof(ListViewItem));
            double rowH = (double)FindResource("Tk.RowHeight");
            itemStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, rowH));
            itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            itemStyle.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Stretch));
            itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, Freeze(p.Text)));
            itemStyle.Setters.Add(new Setter(Control.FontFamilyProperty, Theme.Ui));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            bd.SetValue(Border.PaddingProperty, new Thickness(0));
            bd.SetValue(Border.MarginProperty, new Thickness(0));
            var presenter = new FrameworkElementFactory(typeof(GridViewRowPresenter));
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Stretch);
            bd.AppendChild(presenter);
            itemStyle.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListViewItem)) { VisualTree = bd }));

            var trZebra = new Trigger { Property = ItemsControl.AlternationIndexProperty, Value = 1 };
            trZebra.Setters.Add(new Setter(Control.BackgroundProperty, Freeze(p.Zebra)));
            itemStyle.Triggers.Add(trZebra);
            var trHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            trHover.Setters.Add(new Setter(Control.BackgroundProperty, Freeze(p.Hover)));
            itemStyle.Triggers.Add(trHover);
            var trSel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            trSel.Setters.Add(new Setter(Control.BackgroundProperty, Freeze(p.Selection)));
            trSel.Setters.Add(new Setter(Control.ForegroundProperty, Freeze(p.SelectionText)));
            itemStyle.Triggers.Add(trSel);
            _grid.ItemContainerStyle = itemStyle;
        }

        private void PopulateGrid()
        {
            _allRows.Clear();
            foreach (var d in _duplicates.OrderByDescending(d => d.Count))
            {
                var rowNums = d.RowIndices
                    .Take(20)
                    .Select(idx => idx < _fileData.Rows.Count
                        ? (_fileData.Rows[idx].DisplayLineNumber ?? idx + 1).ToString()
                        : (idx + 1).ToString());
                var rowsStr = string.Join(", ", rowNums);
                if (d.RowIndices.Count > 20)
                    rowsStr += $" ... 还有 {d.RowIndices.Count - 20} 行";

                _allRows.Add(new DupRow { Value = d.Value, Count = d.Count.ToString(), Rows = rowsStr });
            }
            _grid.ItemsSource = _allRows;
        }

        private void ApplyFilter()
        {
            var filter = _search.Text.Trim();
            if (string.IsNullOrEmpty(filter))
            {
                _grid.ItemsSource = _allRows;
                return;
            }
            var filtered = _allRows
                .Where(r => r.Value.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                         || r.Rows.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
            _grid.ItemsSource = filtered;
        }

        private void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_grid.SelectedItem is not DupRow row) return;
            var dup = _duplicates.FirstOrDefault(d => d.Value == row.Value);
            if (dup.RowIndices.Count > 0)
            {
                _navigateToRow(dup.RowIndices[0]);
                Close();
            }
        }

        private void CopyToClipboard()
        {
            var sb = new StringBuilder();
            sb.AppendLine("重复值\t出现次数\t所在行号");
            foreach (var d in _duplicates.OrderByDescending(d => d.Count))
            {
                var rowNums = string.Join(", ", d.RowIndices.Take(50).Select(idx =>
                    idx < _fileData.Rows.Count
                        ? (_fileData.Rows[idx].DisplayLineNumber ?? idx + 1).ToString()
                        : (idx + 1).ToString()));
                if (d.RowIndices.Count > 50)
                    rowNums += $" ... 还有 {d.RowIndices.Count - 50} 行";
                sb.AppendLine($"{d.Value}\t{d.Count}\t{rowNums}");
            }
            try { Clipboard.SetText(sb.ToString()); } catch { }
            Alert.Show(this, "已复制到剪贴板", "提示");
        }
    }
}
