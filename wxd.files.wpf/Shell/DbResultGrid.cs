using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 数据库结果网格：表头与数据行分离，横向滚动同步；整行纯色平铺选中（无斑马纹/渐变），
    /// NULL 以斜体 Muted 显示，长文本截断并用 ToolTip 展示全文；支持复制选中行/全部结果。
    /// </summary>
    public sealed class DbResultGrid : UserControl
    {
        private const double MinColWidth = 72;
        private const double MaxColWidth = 380;

        private readonly Border _headerHost;
        private readonly ScrollViewer _headerScroll;
        private readonly StackPanel _headerPanel;
        private readonly ScrollViewer _bodyScroll;
        private readonly StackPanel _rowsPanel;
        private readonly Border _messageHost;
        private readonly TextBlock _messageText;
        private readonly List<Border> _rowBorders = new();
        private readonly List<List<TextBlock>> _rowCells = new();
        private DbQueryResult? _result;
        private double[] _columnWidths = Array.Empty<double>();
        private int _selectedRow = -1;
        private bool _themeHooked;

        public DbResultGrid()
        {
            SetResourceReference(BackgroundProperty, "Tk.Surface");
            Focusable = true;
            SnapsToDevicePixels = true;

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            _headerHost = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                ClipToBounds = true,
                Visibility = Visibility.Collapsed
            };
            _headerHost.SetResourceReference(Border.BackgroundProperty, "Tk.Header");
            _headerHost.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            _headerScroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false,
                Focusable = false
            };
            _headerPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            _headerScroll.Content = _headerPanel;
            _headerHost.Child = _headerScroll;
            Grid.SetRow(_headerHost, 0);
            root.Children.Add(_headerHost);

            var bodyArea = new Grid();
            Grid.SetRow(bodyArea, 1);
            root.Children.Add(bodyArea);

            _bodyScroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                CanContentScroll = false,
                Focusable = false
            };
            _bodyScroll.SetResourceReference(BackgroundProperty, "Tk.Surface");
            _rowsPanel = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            _bodyScroll.Content = _rowsPanel;
            _bodyScroll.ScrollChanged += OnBodyScrollChanged;
            bodyArea.Children.Add(_bodyScroll);

            _messageHost = new Border
            {
                Background = Brushes.Transparent,
                IsHitTestVisible = false,
                Visibility = Visibility.Visible
            };
            _messageText = new TextBlock
            {
                Text = "暂无结果",
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(24)
            };
            _messageText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _messageText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _messageText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            _messageHost.Child = _messageText;
            bodyArea.Children.Add(_messageHost);

            Content = root;

            ContextMenu = BuildContextMenu();
            PreviewKeyDown += OnPreviewKeyDown;
            Loaded += (_, _) => HookTheme();
            Unloaded += (_, _) => UnhookTheme();
        }

        private ContextMenu BuildContextMenu()
        {
            var menu = new ContextMenu();
            var copyRow = new MenuItem { Header = "复制选中行" };
            copyRow.Click += (_, _) => CopySelectedRow();
            var copyAll = new MenuItem { Header = "复制当前全部" };
            copyAll.Click += (_, _) => CopyAllRows();
            menu.Items.Add(copyRow);
            menu.Items.Add(copyAll);
            return menu;
        }

        private void HookTheme()
        {
            if (_themeHooked) return;
            _themeHooked = true;
            Theme.Changed += OnThemeChanged;
        }

        private void UnhookTheme()
        {
            if (!_themeHooked) return;
            _themeHooked = false;
            Theme.Changed -= OnThemeChanged;
        }

        private void OnThemeChanged()
        {
            if (_result != null && _result.HasResultSet && _result.Rows.Count > 0)
                RenderResult();
            else
                UpdateMessageMetrics();
        }

        private void UpdateMessageMetrics()
        {
            if (_messageText != null)
                _messageText.FontSize = Theme.BodySize;
        }

        private void OnBodyScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (Math.Abs(_headerScroll.HorizontalOffset - _bodyScroll.HorizontalOffset) > 0.1)
                _headerScroll.ScrollToHorizontalOffset(_bodyScroll.HorizontalOffset);
        }

        internal void ShowMessage(string text)
        {
            _result = null;
            _selectedRow = -1;
            _headerHost.Visibility = Visibility.Collapsed;
            _bodyScroll.Visibility = Visibility.Collapsed;
            _rowsPanel.Children.Clear();
            _headerPanel.Children.Clear();
            _rowBorders.Clear();
            _rowCells.Clear();
            _columnWidths = Array.Empty<double>();
            _messageText.Text = text ?? "";
            UpdateMessageMetrics();
            _messageHost.Visibility = Visibility.Visible;
        }

        internal void SetResult(DbQueryResult? result)
        {
            _result = result;
            if (result == null || !result.HasResultSet)
            {
                ShowMessage(result != null && result.AffectedRows >= 0
                    ? "执行成功，未返回结果集"
                    : "暂无结果");
                return;
            }
            if (result.Rows.Count == 0)
            {
                ShowMessage("查询成功，无数据");
                return;
            }
            RenderResult();
        }

        private void RenderResult()
        {
            if (_result == null || !_result.HasResultSet) return;
            _headerHost.Visibility = Visibility.Visible;
            _bodyScroll.Visibility = Visibility.Visible;
            _messageHost.Visibility = Visibility.Collapsed;
            _headerPanel.Children.Clear();
            _rowsPanel.Children.Clear();
            _rowBorders.Clear();
            _rowCells.Clear();
            _selectedRow = -1;

            double rowHeight = Theme.P.RowHeight + 4;
            double headerHeight = Theme.P.RowHeight + 6;
            _headerHost.Height = headerHeight;
            _columnWidths = ComputeColumnWidths(_result);

            double totalWidth = 0;
            foreach (double w in _columnWidths) totalWidth += w;
            _headerPanel.Width = totalWidth;
            _rowsPanel.Width = totalWidth;

            for (int c = 0; c < _result.Columns.Count; c++)
            {
                var col = _result.Columns[c];
                var cell = new Border
                {
                    Width = _columnWidths[c],
                    Height = headerHeight,
                    BorderThickness = new Thickness(0, 0, 1, 0),
                    Background = Brushes.Transparent
                };
                cell.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
                var text = new TextBlock
                {
                    Text = col.Name,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(6, 0, 6, 0)
                };
                text.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
                text.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                text.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
                text.ToolTip = string.IsNullOrEmpty(col.DataType) ? col.Name : $"{col.Name} ({col.DataType})";
                cell.Child = text;
                _headerPanel.Children.Add(cell);
            }

            for (int r = 0; r < _result.Rows.Count; r++)
            {
                int rowIndex = r;
                object?[] row = _result.Rows[r];
                var rowBorder = new Border
                {
                    Height = rowHeight,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Cursor = Cursors.Arrow
                };
                rowBorder.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
                rowBorder.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
                rowBorder.MouseLeftButtonDown += (_, _) => SelectRow(rowIndex);
                var cellsPanel = new StackPanel { Orientation = Orientation.Horizontal };
                var texts = new List<TextBlock>(_result.Columns.Count);
                for (int c = 0; c < _result.Columns.Count; c++)
                {
                    object? value = c < row.Length ? row[c] : null;
                    bool isNull = DbValueFormatter.IsNull(value);
                    string formatted = isNull ? "NULL" : DbValueFormatter.Format(value);
                    var cell = new Border
                    {
                        Width = _columnWidths[c],
                        BorderThickness = new Thickness(0, 0, 1, 0)
                    };
                    cell.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
                    var tb = new TextBlock
                    {
                        Text = formatted,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        TextWrapping = TextWrapping.NoWrap,
                        FontStyle = isNull ? FontStyles.Italic : FontStyles.Normal,
                        Margin = new Thickness(6, 0, 6, 0),
                        Tag = isNull
                    };
                    tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontMono");
                    tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeMono");
                    tb.SetResourceReference(TextBlock.ForegroundProperty, isNull ? "Tk.Muted" : "Tk.Text");
                    if (formatted.Length > 60) tb.ToolTip = formatted;
                    cell.Child = tb;
                    cellsPanel.Children.Add(cell);
                    texts.Add(tb);
                }
                rowBorder.Child = cellsPanel;
                _rowsPanel.Children.Add(rowBorder);
                _rowBorders.Add(rowBorder);
                _rowCells.Add(texts);
            }

            _bodyScroll.ScrollToHome();
            _headerScroll.ScrollToHorizontalOffset(0);
        }

        private static double[] ComputeColumnWidths(DbQueryResult result)
        {
            int cols = result.Columns.Count;
            var widths = new double[cols];
            int sampleRows = Math.Min(result.Rows.Count, 60);
            for (int c = 0; c < cols; c++)
            {
                double max = Math.Max(MinColWidth, MeasureMono(result.Columns[c].Name, bold: true) + 26);
                for (int r = 0; r < sampleRows; r++)
                {
                    object? value = c < result.Rows[r].Length ? result.Rows[r][c] : null;
                    if (DbValueFormatter.IsNull(value)) continue;
                    string text = DbValueFormatter.Format(value);
                    if (text.Length > 80) text = text[..80];
                    int nl = text.IndexOfAny(new[] { '\r', '\n' });
                    if (nl >= 0) text = text[..nl];
                    double w = MeasureMono(text, bold: false) + 22;
                    if (w > max) max = w;
                    if (max >= MaxColWidth) { max = MaxColWidth; break; }
                }
                widths[c] = Math.Clamp(Math.Ceiling(max), MinColWidth, MaxColWidth);
            }
            return widths;
        }

        private static double MeasureMono(string? text, bool bold)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            try
            {
                var tf = new Typeface(Theme.Mono, FontStyles.Normal,
                    bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal);
                var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    tf, Theme.MonoSize, Brushes.Black, 1.0);
                return ft.WidthIncludingTrailingWhitespace;
            }
            catch
            {
                return text.Length * 7.5;
            }
        }

        private void SelectRow(int index)
        {
            if (index < 0 || index >= _rowBorders.Count) return;
            if (_selectedRow == index) return;
            if (_selectedRow >= 0 && _selectedRow < _rowBorders.Count)
                ApplyRowSelected(_selectedRow, false);
            _selectedRow = index;
            ApplyRowSelected(index, true);
        }

        private void ApplyRowSelected(int index, bool selected)
        {
            if (index < 0 || index >= _rowBorders.Count) return;
            _rowBorders[index].SetResourceReference(Border.BackgroundProperty,
                selected ? "Tk.Selection" : "Tk.Surface");
            var texts = _rowCells[index];
            foreach (var tb in texts)
            {
                if (selected)
                {
                    tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.SelectionText");
                }
                else
                {
                    bool isNull = tb.Tag is bool b && b;
                    tb.SetResourceReference(TextBlock.ForegroundProperty, isNull ? "Tk.Muted" : "Tk.Text");
                }
            }
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                if (_selectedRow >= 0) CopySelectedRow();
                else CopyAllRows();
            }
        }

        private void CopySelectedRow()
        {
            if (_result == null || _selectedRow < 0 || _selectedRow >= _result.Rows.Count) return;
            CopyText(RowToTsv(_result, _selectedRow));
        }

        private void CopyAllRows()
        {
            if (_result == null || !_result.HasResultSet) return;
            var sb = new StringBuilder();
            sb.AppendLine(string.Join("\t", _result.Columns.ConvertAll(c => SanitizeTsv(c.Name))));
            for (int r = 0; r < _result.Rows.Count; r++)
                sb.AppendLine(RowToTsv(_result, r));
            CopyText(sb.ToString().TrimEnd());
        }

        private static string RowToTsv(DbQueryResult result, int rowIndex)
        {
            object?[] row = result.Rows[rowIndex];
            var cells = new string[result.Columns.Count];
            for (int c = 0; c < cells.Length; c++)
            {
                object? value = c < row.Length ? row[c] : null;
                cells[c] = SanitizeTsv(DbValueFormatter.IsNull(value) ? "" : DbValueFormatter.Format(value));
            }
            return string.Join("\t", cells);
        }

        private static string SanitizeTsv(string? s)
            => (s ?? "").Replace("\t", " ").Replace("\r", " ").Replace("\n", " ");

        private void CopyText(string text)
        {
            try { Clipboard.SetText(text ?? ""); } catch { }
        }
    }
}
