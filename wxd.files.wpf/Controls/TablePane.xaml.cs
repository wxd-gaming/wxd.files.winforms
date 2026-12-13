using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 单个表格页签：把 FileDataCache 解析出的 FileTableData 铺成 ListView/GridView。
    /// 列是运行期按数据生成的，GridView 只认反射属性、不认 ITypedList，
    /// 所以每格用 [i] 索引器绑定、行号用 LineText，避免为每列合成属性。
    /// </summary>
    public partial class TablePane : UserControl
    {
        private const double DataColWidth = 120;
        private const double LineColWidth = 62;

        /// <summary>一行。只持有源行引用，行号口径与 WinForms 一致（优先物理行号）。</summary>
        private sealed class RowVm
        {
            public TableRow Data { get; set; } = null!;
            public string LineText => Data.DisplayLineNumber?.ToString() ?? "—";
            public List<string> Cells => Data.Cells;
        }

        private readonly FileDataCache _cache;
        private readonly string _filePath;
        private readonly string _rootDir;
        private readonly DispatcherTimer _debounce;

        private FileTableData? _data;
        private RowVm[] _all = Array.Empty<RowVm>();
        private int[] _order = Array.Empty<int>();
        private bool[] _visibleCols = Array.Empty<bool>();
        private int _sortColumn = -1;
        private bool _sortAscending = true;
        private int _headerRowIndex = -1;
        private int _frozenRows = 0;

        public TablePane(FileDataCache cache, string filePath, string rootDir)
        {
            InitializeComponent();
            _cache = cache;
            _filePath = filePath;
            _rootDir = rootDir;
            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _debounce.Tick += (_, _) => { _debounce.Stop(); Rebuild(); };
            Theme.Changed += OnThemeChanged;
            AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnGridScroll));
            Unloaded += (_, _) => { Theme.Changed -= OnThemeChanged; _debounce.Stop(); };
            Load();
        }

        public string FilePath => _filePath;
        public string Title => Path.GetFileName(_filePath);

        private string RelativePath =>
            !string.IsNullOrEmpty(_rootDir) && _filePath.StartsWith(_rootDir, StringComparison.OrdinalIgnoreCase)
                ? _filePath.Substring(_rootDir.Length).TrimStart(Path.DirectorySeparatorChar)
                : Path.GetFileName(_filePath);

        private void Load()
        {
            FileTableData data;
            try
            {
                (_, data) = _cache.LoadFile(_filePath);
            }
            catch (Exception ex)
            {
                txtStatus.Text = "读取失败";
                Toast.ShowToast("读取表格失败: " + Toast.Shorten(ex.Message), ToastKind.Error);
                return;
            }

            _data = data;
            var rows = data.Rows;
            _all = new RowVm[rows.Count];
            for (int i = 0; i < rows.Count; i++) _all[i] = new RowVm { Data = rows[i] };

            int cols = Math.Max(data.ColumnNames.Count, MaxCellWidth(rows));
            _visibleCols = new bool[cols];
            for (int i = 0; i < cols; i++) _visibleCols[i] = true;
            var saved = CsvSettings.GetColumnVisibility(_rootDir, RelativePath, cols);
            if (saved != null)
                for (int i = 0; i < cols && i < saved.Length; i++) _visibleCols[i] = saved[i];

            ResolveDirOptions();
            BuildColumns(cols);
            BuildFrozenRows();
            Rebuild();
        }

        /// <summary>表头行与冻结行都按“文件所在目录”的设置走，和 WinForms CsvReaderForm 同一口径。</summary>
        private void ResolveDirOptions()
        {
            string dir = Path.GetDirectoryName(_filePath) ?? "";
            bool csv = string.Equals(Path.GetExtension(_filePath), ".csv", StringComparison.OrdinalIgnoreCase);
            _headerRowIndex = csv ? CsvSettings.GetCsvHeaderRowIndexByDirectory(dir)
                                  : CsvSettings.GetExcelHeaderRowIndexByDirectory(dir);
            _frozenRows = csv ? CsvSettings.GetCsvFrozenRowsByDirectory(dir)
                              : CsvSettings.GetExcelFrozenRowsByDirectory(dir);
            if (_headerRowIndex >= _all.Length) _headerRowIndex = -1;
            _frozenRows = Math.Clamp(_frozenRows, 0, _all.Length);
        }

        /// <summary>冻结面板：前 N 行（字段名/类型）不参与过滤和排序，横向跟随主表。</summary>
        private void BuildFrozenRows()
        {
            if (_frozenRows <= 0)
            {
                frozenHost.Visibility = Visibility.Collapsed;
                frozen.ItemsSource = null;
                return;
            }
            var shown = new RowVm[_frozenRows];
            Array.Copy(_all, shown, _frozenRows);
            frozen.ItemsSource = shown;
            frozenHost.Visibility = Visibility.Visible;
        }

        /// <summary>列名：优先设置指定的表头行，退回解析器给的第一行列名，再退回“列N”。</summary>
        private string HeaderName(int index)
        {
            if (_headerRowIndex >= 0 && _headerRowIndex < _all.Length)
            {
                var cells = _all[_headerRowIndex].Data.Cells;
                if (index < cells.Count && !string.IsNullOrWhiteSpace(cells[index]))
                    return cells[index].Trim();
            }
            var names = _data?.ColumnNames;
            if (names != null && index < names.Count && !string.IsNullOrWhiteSpace(names[index])) return names[index];
            return "列" + (index + 1);
        }

        private static int MaxCellWidth(List<TableRow> rows)
        {
            int max = 0;
            int scan = Math.Min(rows.Count, 200);
            for (int i = 0; i < scan; i++) max = Math.Max(max, rows[i].Cells.Count);
            return max;
        }

        private void BuildColumns(int columnCount)
        {
            view.Columns.Clear();
            view.Columns.Add(new GridViewColumn
            {
                Header = "#",
                Width = LineColWidth,
                DisplayMemberBinding = new System.Windows.Data.Binding("LineText")
            });

            for (int i = 0; i < columnCount; i++)
            {
                if (!_visibleCols[i]) continue;
                string header = HeaderName(i);
                view.Columns.Add(new GridViewColumn
                {
                    Header = new GridViewColumnHeader { Content = header, Tag = i },
                    Width = DataColWidth,
                    DisplayMemberBinding = new System.Windows.Data.Binding("Cells[" + i + "]")
                });
            }
        }

        /// <summary>过滤 + 排序：只重建索引数组，不动行对象，120k 行也在毫秒级。</summary>
        private void Rebuild()
        {
            var data = _data;
            if (data == null) return;

            var matcher = ContentFilterMatcher.Parse(txtFilter.Text);
            bool filtering = !string.IsNullOrEmpty(txtFilter.Text);
            int body = data.Rows.Count - _frozenRows;
            var kept = new List<int>(Math.Max(0, body));
            for (int i = _frozenRows; i < data.Rows.Count; i++)
            {
                if (!filtering) { kept.Add(i); continue; }
                var cells = data.Rows[i].Cells;
                bool hit = false;
                for (int c = 0; c < cells.Count && c < _visibleCols.Length; c++)
                {
                    if (!_visibleCols[c]) continue;
                    if (matcher.Matches(cells[c])) { hit = true; break; }
                }
                if (hit) kept.Add(i);
            }

            if (_sortColumn >= 0) SortIndices(kept, _sortColumn, _sortAscending);
            _order = kept.ToArray();

            var shown = new RowVm[_order.Length];
            for (int i = 0; i < _order.Length; i++) shown[i] = _all[_order[i]];
            grid.ItemsSource = shown;

            txtStatus.Text = filtering
                ? $"命中 {_order.Length} / {body} 行 · {ColCount()} 列"
                : $"{body} 行 · {ColCount()} 列";
        }

        /// <summary>主表横向滚动时，冻结行跟着平移，列就能一直对齐。</summary>
        private void OnGridScroll(object sender, ScrollChangedEventArgs e)
        {
            if (_frozenRows <= 0) return;
            frozenShift.X = -e.HorizontalOffset;
        }

        private int ColCount()
        {
            int n = 0;
            for (int i = 0; i < _visibleCols.Length; i++) if (_visibleCols[i]) n++;
            return n;
        }

        /// <summary>排序键先算一次再排，和 WinForms 的 SortRowIndices 同一套口径：数值优先、同键稳定。</summary>
        private void SortIndices(List<int> indices, int column, bool ascending)
        {
            var rows = _data!.Rows;
            int count = indices.Count;
            var keys = new SortKey[count];
            for (int i = 0; i < count; i++)
            {
                var cells = rows[indices[i]].Cells;
                string text = column < cells.Count ? cells[column] : "";
                keys[i] = new SortKey(text, i);
            }
            Array.Sort(keys, (x, y) =>
            {
                int cmp = x.IsNumber && y.IsNumber
                    ? x.Number.CompareTo(y.Number)
                    : string.Compare(x.Text, y.Text, StringComparison.OrdinalIgnoreCase);
                if (cmp == 0) return x.Order.CompareTo(y.Order);
                return ascending ? cmp : -cmp;
            });
            for (int i = 0; i < count; i++) indices[i] = indices[keys[i].Order];
        }

        private readonly struct SortKey
        {
            public SortKey(string text, int order)
            {
                Text = text;
                Order = order;
                IsNumber = double.TryParse(text,
                    NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out double n);
                Number = IsNumber ? n : 0;
            }
            public string Text { get; }
            public int Order { get; }
            public bool IsNumber { get; }
            public double Number { get; }
        }

        private void OnThemeChanged()
        {
            // 画刷走 DynamicResource，这里只需要让列头重新取一次字号
            grid.Items.Refresh();
        }

        private void OnFilterChanged(object sender, TextChangedEventArgs e)
        {
            _debounce.Stop();
            _debounce.Start();
        }

        private void OnHeaderClick(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is not GridViewColumnHeader header || header.Column == null) return;
            if (header.Tag is not int col) return;

            if (_sortColumn == col) _sortAscending = !_sortAscending;
            else { _sortColumn = col; _sortAscending = true; }
            UpdateSortGlyphs();
            Rebuild();
        }

        private void UpdateSortGlyphs()
        {
            foreach (var c in view.Columns)
            {
                if (c.Header is not GridViewColumnHeader h || h.Tag is not int col) continue;
                string name = h.Content as string ?? "";
                if (name.EndsWith(" ▲", StringComparison.Ordinal) || name.EndsWith(" ▼", StringComparison.Ordinal))
                    name = name.Substring(0, name.Length - 2);
                h.Content = _sortColumn == col ? name + (_sortAscending ? " ▲" : " ▼") : name;
            }
        }

        private void OnColumnMenu(object sender, RoutedEventArgs e)
        {
            var data = _data;
            if (data == null) return;
            var menu = new ContextMenu { PlacementTarget = (Button)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            for (int i = 0; i < _visibleCols.Length; i++)
            {
                int col = i;
                string name = i < data.ColumnNames.Count && !string.IsNullOrWhiteSpace(data.ColumnNames[i])
                    ? data.ColumnNames[i] : "列" + (col + 1);
                var item = new MenuItem
                {
                    Header = name,
                    IsCheckable = true,
                    IsChecked = _visibleCols[col]
                };
                item.Click += (_, _) =>
                {
                    _visibleCols[col] = item.IsChecked;
                    CsvSettings.SetColumnVisibility(_rootDir, RelativePath, _visibleCols);
                    BuildColumns(_visibleCols.Length);
                    UpdateSortGlyphs();
                    Rebuild();
                };
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }

        private void OnCellActivate(object sender, MouseButtonEventArgs e)
        {
            if (grid.SelectedItem is RowVm row)
            {
                Clipboard.SetText(string.Join("\t", row.Data.Cells));
                Toast.ShowToast("已复制整行", ToastKind.Info, 1200);
            }
        }

        /// <summary>Ctrl+C 复制选中行（制表符分隔，粘回表格软件即用）。</summary>
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Key != Key.C || (Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            if (grid.SelectedItems.Count == 0) return;
            var sb = new StringBuilder();
            foreach (var obj in grid.SelectedItems)
            {
                if (obj is not RowVm row) continue;
                sb.AppendLine(string.Join("\t", row.Data.Cells));
            }
            try { Clipboard.SetText(sb.ToString()); } catch { }
            e.Handled = true;
        }
    }
}
