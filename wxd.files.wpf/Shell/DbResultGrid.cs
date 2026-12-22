using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>单元格文本转值的结论：Ok=false 时 Error 为提示文本。</summary>
    internal sealed class GridEditValue
    {
        private GridEditValue(bool ok, object? value, string error)
        {
            Ok = ok;
            Value = value;
            Error = error;
        }

        public bool Ok { get; }
        public object? Value { get; }
        public string Error { get; }

        public static GridEditValue Good(object? value) => new(true, value, "");
        public static GridEditValue Bad(string error) => new(false, null, error);
    }

    /// <summary>一个格的修改记录（行号是结果集下标，不受排序/过滤影响）。</summary>
    internal sealed class GridCellChange
    {
        public int Row { get; init; }
        public int Column { get; init; }
        public object? Original { get; init; }
        public object? Current { get; init; }
    }

    /// <summary>
    /// 数据库结果网格：表头与数据行分离，横向滚动同步；整行纯色平铺选中（无斑马纹/渐变），
    /// NULL 以斜体 Muted 显示，长文本截断并用 ToolTip 展示全文；首列固定为 # 行号列，
    /// 列头显示列名与类型；支持本地搜索过滤、排序（本地或交给宿主走服务端）与复制。
    /// Editable=true 时额外提供行内编辑：双击/F2 改值、新增/克隆/标记删除/还原，并记录修改供宿主生成 DML。
    /// </summary>
    public sealed class DbResultGrid : UserControl
    {
        private const double MinColWidth = 72;
        private const double MaxColWidth = 380;
        private const double RowNumberColWidth = 46;

        /// <summary>可视区上下各多渲染的行数：滚动时不必每移动一行就重建窗口。</summary>
        private const int OverscanRows = 12;

        /// <summary>视口高度未知（首次布局前）时先渲染的行数。</summary>
        private const int FallbackWindowRows = 40;

        private readonly Border _headerHost;
        private readonly ScrollViewer _headerScroll;
        private readonly StackPanel _headerPanel;
        private readonly ScrollViewer _bodyScroll;
        /// <summary>撑开滚动范围的空壳：高度 = 视图行数 × 行高，与实际渲染了多少行无关。</summary>
        private readonly Grid _rowsHost;
        private readonly StackPanel _rowsPanel;
        private readonly Border _messageHost;
        private readonly TextBlock _messageText;
        private readonly List<Border> _rowBorders = new();
        private readonly List<List<TextBlock>> _rowCells = new();
        private readonly List<List<Border>> _rowCellBorders = new();
        private readonly List<Border> _headerCells = new();
        private readonly List<TextBlock> _headerIndicators = new();
        private readonly List<TextBlock?> _headerComments = new();
        private readonly List<int> _view = new();
        private readonly Dictionary<int, Dictionary<int, object?>> _originalValues = new();
        private readonly HashSet<int> _newRows = new();
        private readonly HashSet<int> _deletedRows = new();
        private DbQueryResult? _result;
        private List<DbGridColumn> _columns = new();
        private double[] _columnWidths = Array.Empty<double>();
        private int _selectedRow = -1;
        private int _contextColumn = -1;
        private int _contextRowIndex = -1;
        private int _sortColumn = -1;
        private bool _sortAscending = true;
        private string _filter = "";
        private bool _themeHooked;
        private TextBox? _editBox;
        private Border? _editCell;
        private UIElement? _editHost;
        private int _editRow = -1;
        private int _editCol = -1;
        private int _editView = -1;
        private int _focusRow = -1;
        private int _focusCol = -1;
        private Border? _focusCell;
        /// <summary>当前渲染窗口的起始视图行号；_rowBorders/_rowCells/_rowCellBorders 只装窗口内的行。</summary>
        private int _firstView;
        /// <summary>本轮渲染用的行高（视口与滚动偏移都按它换算成行号）。</summary>
        private double _rowHeight;
        /// <summary>窗口重建中：期间忽略滚动回调，避免重建触发的滚动事件再进一次。</summary>
        private bool _renderingWindow;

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
            // 宿主高度 = 视图行数 × 行高（可能小于视口）：必须顶对齐，否则默认 Stretch 在显式高度下会把内容垂直居中，
            // 行数少时表格行就会悬在空白中间，和表头之间出现大片空白。
            _rowsHost = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            };
            _rowsPanel = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            };
            _rowsHost.Children.Add(_rowsPanel);
            _bodyScroll.Content = _rowsHost;
            _bodyScroll.ScrollChanged += OnBodyScrollChanged;
            _bodyScroll.SizeChanged += (_, _) => UpdateWindow(force: false);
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
            ContextMenuOpening += OnContextMenuOpening;
            PreviewMouseRightButtonDown += (_, _) =>
            {
                _contextColumn = -1;
                _contextRowIndex = -1;
            };
            PreviewKeyDown += OnPreviewKeyDown;
            Loaded += (_, _) => HookTheme();
            Unloaded += (_, _) => UnhookTheme();
        }

        /// <summary>当前结果集（即使没有数据行也保留，供导出使用）。</summary>
        internal DbQueryResult? Result => _result;

        /// <summary># 行号列的起始值（表数据分页时传当前页首行序号）。</summary>
        internal int RowNumberBase { get; set; } = 1;

        /// <summary>「复制为 INSERT」用的目标表名（库.表）；留空时 INSERT 里用占位表名。</summary>
        internal string? InsertTableName { get; set; }

        /// <summary>true：列头点击在本地排序；false：列头点击只抛 HeaderClicked，由宿主走服务端排序。</summary>
        internal bool ClientSort { get; set; }

        internal int SelectedRowIndex => _selectedRow;

        // ---- 以下几项只给回归测试观察窗口化渲染状态用，界面逻辑不依赖它们 ----

        /// <summary>当前视图行数（过滤与排序之后）。</summary>
        internal int ViewRowCount => _view.Count;

        /// <summary>当前实际渲染出来的行数（窗口化后远小于视图行数）。</summary>
        internal int RenderedRowCount => _rowBorders.Count;

        /// <summary>渲染窗口的起始视图行号。</summary>
        internal int FirstRenderedViewRow => _firstView;

        /// <summary>首行相对于本控件的纵向位置，供回归测试校验行紧贴表头下方（不被垂直居中）。</summary>
        internal double FirstRenderedRowTop => _rowBorders.Count > 0
            ? _rowBorders[0].TranslatePoint(new Point(0, 0), this).Y
            : double.NaN;

        /// <summary>第 column 列（从 0 起，不含行号列）表头显示的备注文本，供回归测试观察。</summary>
        internal string HeaderCommentText(int column) => column >= 0 && column < _headerComments.Count
            ? _headerComments[column]?.Text ?? ""
            : "";

        /// <summary>第 column 列表头 ToolTip，供回归测试观察。</summary>
        internal string HeaderToolTipText(int column) => column >= 0 && column < _headerCells.Count
            ? _headerCells[column].ToolTip as string ?? ""
            : "";

        /// <summary>当前表头区高度，供回归测试观察备注是否撑高了表头。</summary>
        internal double HeaderHostHeight => _headerHost.Height;

        /// <summary>把某个视图行滚进可视区并补齐窗口。</summary>
        internal void ScrollToViewRow(int viewIndex) => EnsureViewRowVisible(viewIndex);

        internal object?[]? SelectedRow
        {
            get
            {
                if (_result == null || _selectedRow < 0 || _selectedRow >= _view.Count) return null;
                int index = _view[_selectedRow];
                return index >= 0 && index < _result.Rows.Count ? _result.Rows[index] : null;
            }
        }

        /// <summary>列头被点击（仅在 ClientSort=false 时抛给宿主）。</summary>
        internal event Action<int>? HeaderClicked;

        /// <summary>右键菜单请求按列排序（仅在 ClientSort=false 时抛给宿主）。</summary>
        internal event Action<int, bool>? SortRequested;

        /// <summary>行被双击；参数是结果集行号（与 Result.Rows 下标一致，不受排序与过滤影响）。</summary>
        internal event Action<int>? RowDoubleClicked;

        /// <summary>复制类操作的结果回执（文案、是否失败），宿主可转发到状态栏。</summary>
        internal event Action<string, bool>? CopyFinished;

        /// <summary>行提示文本；参数是结果集行号，返回 null 表示这一行不显示提示。</summary>
        internal Func<int, string?>? RowToolTip { get; set; }

        /// <summary>右键某一行时追加的菜单项；参数是结果集行号，返回 null 表示不加。</summary>
        internal Func<int, IEnumerable<MenuItem>>? RowMenuItems { get; set; }

        /// <summary>本地搜索：按格式化后的单元格文本做不区分大小写的子串匹配。</summary>
        internal string Filter
        {
            get => _filter;
            set
            {
                string text = value ?? "";
                if (string.Equals(_filter, text, StringComparison.Ordinal)) return;
                _filter = text;
                if (_result != null && _result.HasResultSet && _result.Rows.Count > 0)
                    RenderResult();
            }
        }

        // ==================== 编辑模式 ====================

        /// <summary>true：允许行内改值与新增/克隆/标记删除；false 时网格保持只读。</summary>
        internal bool Editable { get; set; }

        /// <summary>判断某个格是否可编辑（参数：结果集行号、列号）；null 表示所有格都可编辑。</summary>
        internal Func<int, int, bool>? CellEditable { get; set; }

        /// <summary>把编辑框文本转成要写进结果集的值（参数：列号、文本）；null 表示空文本=NULL、其余按字符串。</summary>
        internal Func<int, string, GridEditValue>? CellParse { get; set; }

        /// <summary>修改集合发生变化（含新增/删除标记）。</summary>
        internal event Action? EditStateChanged;

        /// <summary>文本转换失败时的提示，交给宿主显示。</summary>
        internal event Action<string>? EditError;

        /// <summary>解析后的列元数据（含类型与主键标记），供宿主生成 SQL。</summary>
        internal IReadOnlyList<DbGridColumn> ColumnMetas => _columns;

        internal bool HasChanges => _originalValues.Count > 0 || _newRows.Count > 0 || _deletedRows.Count > 0;

        /// <summary>待提交的修改条数（按行计，与最终语句数一致）。</summary>
        internal int ChangeCount
        {
            get
            {
                int n = _newRows.Count + _deletedRows.Count;
                foreach (var kv in _originalValues)
                {
                    if (_newRows.Contains(kv.Key) || _deletedRows.Contains(kv.Key)) continue;
                    if (kv.Value.Count > 0) n++;
                }
                return n;
            }
        }

        internal IReadOnlyCollection<int> InsertedRows => _newRows;
        internal IReadOnlyCollection<int> DeletedRows => _deletedRows;

        /// <summary>被改过格的行号（不含新增/删除行）。</summary>
        internal IEnumerable<int> ModifiedRows()
        {
            foreach (var kv in _originalValues)
            {
                if (kv.Value.Count == 0) continue;
                if (_newRows.Contains(kv.Key) || _deletedRows.Contains(kv.Key)) continue;
                yield return kv.Key;
            }
        }

        /// <summary>某一行的逐格修改记录（按列号升序）。</summary>
        internal List<GridCellChange> CellChanges(int row)
        {
            var list = new List<GridCellChange>();
            if (!_originalValues.TryGetValue(row, out var map) || _result == null) return list;
            object?[] values = row >= 0 && row < _result.Rows.Count ? _result.Rows[row] : Array.Empty<object?>();
            foreach (int col in map.Keys.OrderBy(c => c))
                list.Add(new GridCellChange { Row = row, Column = col, Original = map[col], Current = ValueAt(values, col) });
            return list;
        }

        /// <summary>某格的原始值：未改过就是当前值。</summary>
        internal object? OriginalValue(int row, int col)
        {
            if (_originalValues.TryGetValue(row, out var map) && map.TryGetValue(col, out var original)) return original;
            if (_result == null || row < 0 || row >= _result.Rows.Count) return DBNull.Value;
            return ValueAt(_result.Rows[row], col);
        }

        /// <summary>某格的当前值。</summary>
        internal object? CurrentValue(int row, int col)
        {
            if (_result == null || row < 0 || row >= _result.Rows.Count) return DBNull.Value;
            return ValueAt(_result.Rows[row], col);
        }

        /// <summary>这一行是不是新增行（提交时走 INSERT）。</summary>
        internal bool IsInsertedRow(int row) => _newRows.Contains(row);

        /// <summary>这一行是不是被标记删除（提交时走 DELETE）。</summary>
        internal bool IsDeletedRow(int row) => _deletedRows.Contains(row);

        private bool CanEditCell(int row, int col)
        {
            if (!Editable || _result == null) return false;
            if (row < 0 || row >= _result.Rows.Count) return false;
            if (_deletedRows.Contains(row)) return false;
            if (CellEditable == null) return true;
            return CellEditable(row, col);
        }

        private void RaiseEditChanged() => EditStateChanged?.Invoke();

        private static readonly Geometry DirtyMarker = Geometry.Parse("M 0,0 L 8,0 L 0,8 Z");

        /// <summary>在当前结果集末尾追加一行空白新行并进入编辑。</summary>
        internal void AddRow()
        {
            if (!Editable || _result == null || !_result.HasResultSet) return;
            CloseEdit(cancel: true);
            InsertRowAt(_result.Rows.Count, NewRowValues(), markNew: true);
            int row = _result.Rows.Count - 1;
            int col = FirstEditableColumn(row);
            FocusRow(row, col);
            if (col >= 0) BeginEdit(row, col);
        }

        /// <summary>把某一行复制成紧随其后的新行。</summary>
        internal void CloneRow(int row)
        {
            if (!Editable || _result == null) return;
            if (row < 0 || row >= _result.Rows.Count) return;
            CloseEdit(cancel: true);
            InsertRowAt(row + 1, (object?[])_result.Rows[row].Clone(), markNew: true);
            int col = FirstEditableColumn(row + 1);
            FocusRow(row + 1, col);
            if (col >= 0) BeginEdit(row + 1, col);
        }

        /// <summary>标记删除一行（只加标记，提交时才生成 DELETE）；新增行则直接移除。</summary>
        internal void MarkRowDeleted(int row)
        {
            if (!Editable || _result == null) return;
            if (row < 0 || row >= _result.Rows.Count) return;
            CloseEdit(cancel: true);
            if (_newRows.Contains(row))
            {
                RemoveRowAt(row);
                return;
            }
            if (_deletedRows.Add(row))
            {
                RenderResult();
                RaiseEditChanged();
            }
        }

        /// <summary>还原一行：撤销删除标记、撤销新增、清掉本行的格修改记录。</summary>
        internal void RestoreRow(int row)
        {
            if (_result == null) return;
            if (row < 0 || row >= _result.Rows.Count) return;
            CloseEdit(cancel: true);
            if (_newRows.Contains(row))
            {
                RemoveRowAt(row);
                return;
            }
            bool changed = _deletedRows.Remove(row) | _originalValues.Remove(row);
            if (!changed) return;
            RenderResult();
            RaiseEditChanged();
        }

        /// <summary>放弃全部修改：还原改过的格、移除新增行、撤销删除标记。</summary>
        internal void RevertAll()
        {
            if (!HasChanges) return;
            CloseEdit(cancel: true);
            if (_result != null)
            {
                foreach (var kv in _originalValues)
                {
                    if (kv.Key < 0 || kv.Key >= _result.Rows.Count) continue;
                    object?[] values = _result.Rows[kv.Key];
                    foreach (var cell in kv.Value)
                        if (cell.Key >= 0 && cell.Key < values.Length) values[cell.Key] = cell.Value;
                }
                var removes = _newRows.OrderByDescending(r => r).ToList();
                foreach (int row in removes)
                    if (row >= 0 && row < _result.Rows.Count) _result.Rows.RemoveAt(row);
            }
            _originalValues.Clear();
            _newRows.Clear();
            _deletedRows.Clear();
            _focusRow = -1;
            _focusCol = -1;
            RenderResult();
            RaiseEditChanged();
        }

        private object?[] NewRowValues()
        {
            var values = new object?[_result?.Columns.Count ?? 0];
            Array.Fill(values, DBNull.Value);
            return values;
        }

        private int FirstEditableColumn(int row)
        {
            if (_result == null) return -1;
            for (int c = 0; c < _columns.Count; c++)
                if (CanEditCell(row, c)) return c;
            return -1;
        }

        private void FocusRow(int row, int col)
        {
            _focusRow = row;
            _focusCol = col;
            int view = _view.IndexOf(row);
            if (view >= 0)
            {
                SelectRow(view);
                EnsureViewRowVisible(view);
            }
        }

        private void InsertRowAt(int index, object?[] values, bool markNew)
        {
            if (_result == null) return;
            index = Math.Clamp(index, 0, _result.Rows.Count);
            // 行号整体后移，修改记录与标记都要跟着挪
            foreach (int key in _originalValues.Keys.Where(k => k >= index).OrderByDescending(k => k).ToList())
            {
                var map = _originalValues[key];
                _originalValues.Remove(key);
                _originalValues[key + 1] = map;
            }
            ShiftFlags(_newRows, index);
            ShiftFlags(_deletedRows, index);
            _result.Rows.Insert(index, values);
            if (markNew) _newRows.Add(index);
            RenderResult();
            RaiseEditChanged();
        }

        private static void ShiftFlags(HashSet<int> set, int from)
        {
            if (!set.Any(v => v >= from)) return;
            var moved = set.Where(v => v >= from).OrderByDescending(v => v).ToList();
            foreach (int v in moved) set.Remove(v);
            foreach (int v in moved) set.Add(v + 1);
        }

        private void RemoveRowAt(int index)
        {
            if (_result == null || index < 0 || index >= _result.Rows.Count) return;
            _result.Rows.RemoveAt(index);
            var maps = _originalValues.Where(kv => kv.Key != index)
                .ToDictionary(kv => kv.Key > index ? kv.Key - 1 : kv.Key, kv => kv.Value);
            _originalValues.Clear();
            foreach (var kv in maps) _originalValues[kv.Key] = kv.Value;
            ShrinkFlags(_newRows, index);
            ShrinkFlags(_deletedRows, index);
            RenderResult();
            RaiseEditChanged();
        }

        private static void ShrinkFlags(HashSet<int> set, int removed)
        {
            var moved = set.Where(v => v > removed).OrderBy(v => v).ToList();
            foreach (int v in moved)
            {
                set.Remove(v);
                set.Add(v - 1);
            }
            set.Remove(removed);
        }

        private void ResetEditState()
        {
            CloseEdit(cancel: true);
            _originalValues.Clear();
            _newRows.Clear();
            _deletedRows.Clear();
            _focusRow = -1;
            _focusCol = -1;
            _focusCell = null;
            RaiseEditChanged();
        }

        /// <summary>进入某格的行内编辑；不可编辑时返回 false。</summary>
        internal bool BeginEdit(int row, int col)
        {
            if (!CanEditCell(row, col)) return false;
            int view = _view.IndexOf(row);
            if (view < 0) return false;
            if (_editCell != null && _editRow == row && _editCol == col) return true;
            CloseEdit(cancel: true);
            // 目标行可能还没渲染（滚出窗口），先滚进可视区并补窗口。
            EnsureViewRowVisible(view);
            int local = LocalIndex(view);
            if (local < 0 || col < 0 || col >= _rowCellBorders[local].Count) return false;

            object? value = CurrentValue(row, col);
            var box = new TextBox
            {
                Text = DbValueFormatter.IsNull(value) ? "" : DbValueFormatter.Format(value),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(4, 0, 4, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                MaxLength = 0
            };
            box.SetResourceReference(StyleProperty, "TkInput");
            box.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontMono");
            box.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeMono");
            box.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            box.PreviewKeyDown += OnEditKeyDown;
            // 换编辑框时旧框的失焦回调会延后触发，届时 _editBox 已是新框，必须忽略，否则会重入提交把新框关掉
            box.LostFocus += (_, _) => { if (ReferenceEquals(_editBox, box)) CommitEdit(reopenOnError: false); };

            _editBox = box;
            _editCell = _rowCellBorders[local][col];
            _editHost = _editCell.Child as UIElement;
            _editRow = row;
            _editCol = col;
            _editView = view;
            _focusRow = row;
            _focusCol = col;
            _editCell.Child = box;
            ApplyFocusVisual();
            box.Focus();
            box.SelectAll();
            return true;
        }

        private void OnEditKeyDown(object sender, KeyEventArgs e)
        {
            if (_editBox == null) return;
            switch (e.Key)
            {
                case Key.Escape:
                    e.Handled = true;
                    CloseEdit(cancel: true);
                    break;
                case Key.Enter:
                    e.Handled = true;
                    CommitEdit(reopenOnError: true);
                    break;
                case Key.Tab:
                    e.Handled = true;
                    MoveEdit(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
                    break;
            }
        }

        private void MoveEdit(int step)
        {
            if (_result == null) return;
            int row = _editRow;
            int col = _editCol;
            CommitEdit(reopenOnError: false);
            if (_result.Rows.Count == 0) return;
            int target = col + step;
            while (target >= 0 && target < _columns.Count && !CanEditCell(row, target)) target += step;
            if (target < 0 || target >= _columns.Count) return;
            BeginEdit(row, target);
        }

        /// <summary>结束编辑并写回文本；reopenOnError=true 时转换失败会重新打开编辑框保住输入。</summary>
        private void CommitEdit(bool reopenOnError)
        {
            if (_editBox == null || _editCell == null) return;
            TextBox box = _editBox;
            Border cell = _editCell;
            int row = _editRow;
            int col = _editCol;
            int view = _editView;
            string text = box.Text ?? "";
            _editBox = null;
            _editCell = null;
            _editRow = -1;
            _editCol = -1;
            _editView = -1;

            bool sameAsNow = string.Equals(text, CellText(row, col), StringComparison.Ordinal);
            bool ok = true;
            object? parsed = null;
            string error = "";
            if (!sameAsNow)
            {
                GridEditValue result = CellParse != null
                    ? CellParse(col, text)
                    : GridEditValue.Good(text.Length == 0 ? DBNull.Value : (object)text);
                ok = result.Ok;
                parsed = result.Value;
                error = result.Error;
            }

            if (!ok)
            {
                RestoreCellHost(cell, view, col);
                EditError?.Invoke(error.Length == 0 ? "该值无法转换为列类型" : error);
                if (!reopenOnError) return;
                if (BeginEdit(row, col) && _editBox is TextBox editor)
                {
                    editor.Text = text;
                    editor.CaretIndex = text.Length;
                    editor.SetResourceReference(Control.BorderBrushProperty, "Tk.Danger");
                }
                return;
            }

            RestoreCellHost(cell, view, col);
            if (!sameAsNow) WriteCell(row, col, parsed);
            RefreshCellVisual(view, row, col);
            RaiseEditChanged();
        }

        private void CloseEdit(bool cancel)
        {
            if (_editBox == null) return;
            if (!cancel) { CommitEdit(reopenOnError: false); return; }
            int view = _editView;
            int row = _editRow;
            int col = _editCol;
            Border? cell = _editCell;
            _editBox = null;
            _editCell = null;
            _editRow = -1;
            _editCol = -1;
            _editView = -1;
            if (cell != null) RestoreCellHost(cell, view, col);
        }

        private string CellText(int row, int col)
        {
            object? value = CurrentValue(row, col);
            return DbValueFormatter.IsNull(value) ? "" : DbValueFormatter.Format(value);
        }

        private void RestoreCellHost(Border cell, int view, int col)
        {
            if (_editHost != null)
            {
                cell.Child = _editHost;
                _editHost = null;
                return;
            }
            int local = LocalIndex(view);
            if (local >= 0 && col >= 0 && col < _rowCells[local].Count)
                cell.Child = _rowCells[local][col];
            else
                cell.Child = null;
        }

        private void WriteCell(int row, int col, object? value)
        {
            if (_result == null || row < 0 || row >= _result.Rows.Count) return;
            object?[] values = _result.Rows[row];
            if (col < 0 || col >= values.Length) return;
            if (!_originalValues.TryGetValue(row, out var map))
            {
                map = new Dictionary<int, object?>();
                _originalValues[row] = map;
            }
            if (!map.ContainsKey(col)) map[col] = values[col];
            values[col] = value ?? DBNull.Value;
            if (SameCellValue(map[col], values[col]))
            {
                // 改回原值就不算修改，否则预览里会出现无意义的 SET，待提交行数也会虚高
                map.Remove(col);
                if (map.Count == 0) _originalValues.Remove(row);
            }
        }

        /// <summary>两格值是否等价。只额外放宽数值精度，避免把二进制/日期的真实差异判成相同。</summary>
        private static bool SameCellValue(object? a, object? b)
        {
            bool an = DbValueFormatter.IsNull(a);
            bool bn = DbValueFormatter.IsNull(b);
            if (an || bn) return an && bn;
            if (Equals(a, b)) return true;
            if (a is IConvertible ca && b is IConvertible cb && IsNumeric(a) && IsNumeric(b))
            {
                try { return ca.ToDecimal(null) == cb.ToDecimal(null); }
                catch { return false; }
            }
            return false;
        }

        private ContextMenu BuildContextMenu()
        {
            var menu = new ContextMenu();
            menu.Items.Add(MakeMenuItem("降序排序", () => RequestSort(ascending: false)));
            menu.Items.Add(new Separator());
            menu.Items.Add(MakeMenuItem("复制单元格", CopyContextCell));
            menu.Items.Add(MakeMenuItem("查看单元格内容", ShowContextCell));
            menu.Items.Add(MakeMenuItem("复制选中行", CopySelectedRow));
            menu.Items.Add(MakeMenuItem("复制当前全部", CopyAllRows));
            menu.Items.Add(new Separator());
            menu.Items.Add(MakeMenuItem("复制为 INSERT", CopyAsInsert));
            menu.Items.Add(MakeMenuItem("复制为 JSON", CopyAsJson));
            return menu;
        }

        private static MenuItem MakeMenuItem(string text, Action run)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => run();
            return item;
        }

        private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (ContextMenu == null) return;
            int contextRow = _contextRowIndex;
            bool editRow = Editable && contextRow >= 0 && _result != null &&
                           contextRow < _result.Rows.Count;
            if (RowMenuItems != null || editRow)
            {
                ContextMenu.Items.Clear();
                ContextMenu.Items.Add(MakeMenuItem("升序排序", () => RequestSort(ascending: true)));
                ContextMenu.Items.Add(MakeMenuItem("降序排序", () => RequestSort(ascending: false)));
                ContextMenu.Items.Add(new Separator());
                ContextMenu.Items.Add(MakeMenuItem("复制单元格", CopyContextCell));
                ContextMenu.Items.Add(MakeMenuItem("查看单元格内容", ShowContextCell));
                ContextMenu.Items.Add(MakeMenuItem("复制选中行", CopySelectedRow));
                ContextMenu.Items.Add(MakeMenuItem("复制当前全部", CopyAllRows));
                ContextMenu.Items.Add(new Separator());
                ContextMenu.Items.Add(MakeMenuItem("复制为 INSERT", CopyAsInsert));
                ContextMenu.Items.Add(MakeMenuItem("复制为 JSON", CopyAsJson));
                if (editRow) AddEditMenuItems(contextRow);
                if (RowMenuItems != null && contextRow >= 0)
                {
                    var extra = RowMenuItems(contextRow);
                    if (extra != null)
                    {
                        ContextMenu.Items.Add(new Separator());
                        foreach (var item in extra) ContextMenu.Items.Add(item);
                    }
                }
            }
            foreach (object? item in ContextMenu.Items)
            {
                if (item is not MenuItem mi) continue;
                if (Equals(mi.Header, "升序排序") || Equals(mi.Header, "降序排序"))
                    mi.IsEnabled = _contextColumn >= 0;
                else if (Equals(mi.Header, "复制单元格") || Equals(mi.Header, "查看单元格内容"))
                    mi.IsEnabled = _contextColumn >= 0 && _contextRowIndex >= 0;
            }
        }

        /// <summary>编辑模式下追加的行级动作：置 NULL、克隆、标记删除/撤销、还原本行。</summary>
        private void AddEditMenuItems(int row)
        {
            ContextMenu!.Items.Add(new Separator());
            bool deleted = _deletedRows.Contains(row);
            int col = _contextColumn;
            if (col >= 0 && CanEditCell(row, col))
            {
                var nullItem = MakeMenuItem("把该格置为 NULL", () =>
                {
                    if (DbValueFormatter.IsNull(CurrentValue(row, col))) return;
                    WriteCell(row, col, DBNull.Value);
                    RefreshCellVisual(_view.IndexOf(row), row, col);
                    RaiseEditChanged();
                });
                ContextMenu.Items.Add(nullItem);
            }
            var cloneItem = MakeMenuItem("克隆为新行", () => CloneRow(row));
            cloneItem.IsEnabled = !deleted;
            ContextMenu.Items.Add(cloneItem);
            ContextMenu.Items.Add(MakeMenuItem(deleted ? "撤销删除标记" : "删除该行",
                () => { if (deleted) RestoreRow(row); else MarkRowDeleted(row); }));
            var revertItem = MakeMenuItem("还原该行修改", () => RestoreRow(row));
            revertItem.IsEnabled = _originalValues.ContainsKey(row) || deleted || _newRows.Contains(row);
            ContextMenu.Items.Add(revertItem);
        }

        private void RequestSort(bool ascending)
        {
            if (_contextColumn < 0) return;
            if (ClientSort)
            {
                _sortColumn = _contextColumn;
                _sortAscending = ascending;
                RenderResult();
                return;
            }
            SortRequested?.Invoke(_contextColumn, ascending);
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
            // 纵向滚动只换渲染窗口，滚动范围由 _rowsHost.Height 撑住，偏移不会因为重建而跳。
            if (e.VerticalChange != 0 || e.ViewportHeightChange != 0 || e.ExtentHeightChange != 0)
                UpdateWindow(force: false);
        }

        internal void ShowMessage(string text) => ShowMessageCore(text, keepResult: false);

        private void ShowMessageCore(string text, bool keepResult)
        {
            if (!keepResult)
            {
                ResetEditState();
                _result = null;
                _columns = new List<DbGridColumn>();
            }
            _selectedRow = -1;
            _contextColumn = -1;
            _contextRowIndex = -1;
            _headerHost.Visibility = Visibility.Collapsed;
            _bodyScroll.Visibility = Visibility.Collapsed;
            _rowsPanel.Children.Clear();
            _headerPanel.Children.Clear();
            _headerCells.Clear();
            _headerIndicators.Clear();
            _headerComments.Clear();
            _rowBorders.Clear();
            _rowCells.Clear();
            _rowCellBorders.Clear();
            _firstView = 0;
            _rowHeight = 0;
            _rowsHost.Height = 0;
            _focusCell = null;
            _view.Clear();
            _columnWidths = Array.Empty<double>();
            _messageText.Text = text ?? "";
            UpdateMessageMetrics();
            _messageHost.Visibility = Visibility.Visible;
        }

        internal void SetResult(DbQueryResult? result, IReadOnlyList<DbGridColumn>? columns = null)
        {
            ResetEditState();
            _result = result;
            _sortColumn = -1;
            _sortAscending = true;
            if (result == null || !result.HasResultSet)
            {
                ShowMessageCore(result != null && result.AffectedRows >= 0
                    ? "执行成功，未返回结果集"
                    : "暂无结果", keepResult: true);
                return;
            }
            _columns = BuildColumns(result, columns);
            if (result.Rows.Count == 0)
            {
                ShowMessageCore("查询成功，无数据", keepResult: true);
                return;
            }
            RenderResult(resetScroll: true);
        }

        private static List<DbGridColumn> BuildColumns(DbQueryResult result, IReadOnlyList<DbGridColumn>? columns)
        {
            var list = new List<DbGridColumn>(result.Columns.Count);
            for (int c = 0; c < result.Columns.Count; c++)
            {
                string name = result.Columns[c].Name;
                string type = result.Columns[c].DataType ?? "";
                bool pk = false;
                string comment = "";
                if (columns != null)
                {
                    foreach (var meta in columns)
                    {
                        if (!string.Equals(meta.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!string.IsNullOrEmpty(meta.Type)) type = meta.Type;
                        pk = meta.IsPrimaryKey;
                        comment = meta.Comment ?? "";
                        break;
                    }
                }
                list.Add(new DbGridColumn { Name = name, Type = type, IsPrimaryKey = pk, Comment = comment });
            }
            return list;
        }

        internal void SetSortIndicator(int column, bool ascending)
        {
            _sortColumn = column;
            _sortAscending = ascending;
            UpdateHeaderIndicators();
        }

        internal void ClearSortIndicator()
        {
            _sortColumn = -1;
            UpdateHeaderIndicators();
        }

        private void UpdateHeaderIndicators()
        {
            for (int c = 0; c < _headerIndicators.Count && c < _columns.Count; c++)
            {
                bool active = c == _sortColumn;
                _headerIndicators[c].Text = active ? (_sortAscending ? "▲" : "▼") : "";
                _headerIndicators[c].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void BuildView()
        {
            _view.Clear();
            if (_result == null) return;
            string filter = _filter.Trim();
            for (int r = 0; r < _result.Rows.Count; r++)
            {
                if (filter.Length == 0 || RowMatches(_result.Rows[r], filter))
                    _view.Add(r);
            }
            if (ClientSort && _sortColumn >= 0 && _sortColumn < _columns.Count)
            {
                int column = _sortColumn;
                bool ascending = _sortAscending;
                _view.Sort((a, b) =>
                {
                    int cmp = CompareValues(ValueAt(_result.Rows[a], column), ValueAt(_result.Rows[b], column));
                    return ascending ? cmp : -cmp;
                });
            }
        }

        private bool RowMatches(object?[] row, string filter)
        {
            if (_result == null) return false;
            for (int c = 0; c < _result.Columns.Count; c++)
            {
                object? value = ValueAt(row, c);
                string text = DbValueFormatter.IsNull(value) ? "NULL" : DbValueFormatter.Format(value);
                if (text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static object? ValueAt(object?[] row, int column)
            => column >= 0 && column < row.Length ? row[column] : null;

        private static int CompareValues(object? a, object? b)
        {
            bool aNull = DbValueFormatter.IsNull(a);
            bool bNull = DbValueFormatter.IsNull(b);
            if (aNull || bNull) return aNull && bNull ? 0 : (aNull ? -1 : 1);
            if (a is byte[] ba && b is byte[] bb)
            {
                int len = Math.Min(ba.Length, bb.Length);
                for (int i = 0; i < len; i++)
                {
                    int cmp = ba[i].CompareTo(bb[i]);
                    if (cmp != 0) return cmp;
                }
                return ba.Length.CompareTo(bb.Length);
            }
            if (IsNumeric(a) && IsNumeric(b))
            {
                try
                {
                    return Convert.ToDecimal(a, CultureInfo.InvariantCulture)
                        .CompareTo(Convert.ToDecimal(b, CultureInfo.InvariantCulture));
                }
                catch { }
            }
            if (a is DateTime da && b is DateTime db) return da.CompareTo(db);
            if (a is bool boola && b is bool boolb) return boola.CompareTo(boolb);
            return string.Compare(DbValueFormatter.Format(a), DbValueFormatter.Format(b),
                StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsNumeric(object? value)
            => value is byte or sbyte or short or ushort or int or uint or long or ulong
                or float or double or decimal;

        /// <summary>重建表头、列宽与滚动范围，再按视口渲染窗口行。resetScroll=true 时回到左上角。</summary>
        private void RenderResult(bool resetScroll = false)
        {
            if (_result == null || !_result.HasResultSet) return;
            CloseEdit(cancel: true);
            BuildView();
            if (_view.Count == 0)
            {
                ShowMessageCore(_filter.Trim().Length > 0 ? "没有匹配搜索条件的行" : "查询成功，无数据", keepResult: true);
                return;
            }
            _headerHost.Visibility = Visibility.Visible;
            _bodyScroll.Visibility = Visibility.Visible;
            _messageHost.Visibility = Visibility.Collapsed;
            _headerPanel.Children.Clear();
            _rowsPanel.Children.Clear();
            _headerCells.Clear();
            _headerIndicators.Clear();
            _headerComments.Clear();
            _rowBorders.Clear();
            _rowCells.Clear();
            _rowCellBorders.Clear();
            _firstView = 0;
            _focusCell = null;
            _selectedRow = -1;
            _contextColumn = -1;
            _contextRowIndex = -1;

            _rowHeight = Theme.P.RowHeight + 4;
            bool hasTypes = false;
            bool hasComments = false;
            foreach (var col in _columns)
            {
                if (!hasTypes && !string.IsNullOrEmpty(col.Type)) hasTypes = true;
                if (!hasComments && !string.IsNullOrWhiteSpace(col.Comment)) hasComments = true;
            }
            double headerHeight = Theme.P.RowHeight + 6 + (hasTypes ? 10 : 0) + (hasComments ? 16 : 0);
            _headerHost.Height = headerHeight;
            _columnWidths = ComputeColumnWidths(_result);

            double totalWidth = RowNumberColWidth;
            foreach (double w in _columnWidths) totalWidth += w;
            _headerPanel.Width = totalWidth;
            _rowsPanel.Width = totalWidth;
            _rowsHost.Width = totalWidth;
            // 滚动范围只由视图行数决定，与当前渲染了哪些行无关，滚动时偏移才不会跳。
            _rowsHost.Height = _view.Count * _rowHeight;

            _headerPanel.Children.Add(MakeHeaderCell("#", null, null, false, RowNumberColWidth, headerHeight, -1));
            for (int c = 0; c < _columns.Count; c++)
                _headerPanel.Children.Add(MakeHeaderCell(_columns[c].Name,
                    _columns[c].IsPrimaryKey && !string.IsNullOrEmpty(_columns[c].Type)
                        ? _columns[c].Type + " · PK"
                        : _columns[c].Type,
                    _columns[c].Comment,
                    _columns[c].IsPrimaryKey, _columnWidths[c], headerHeight, c));
            UpdateHeaderIndicators();

            if (resetScroll)
            {
                _bodyScroll.ScrollToVerticalOffset(0);
                _headerScroll.ScrollToHorizontalOffset(0);
            }
            UpdateWindow(force: true);
        }

        /// <summary>视图行是否落在当前渲染窗口内。</summary>
        private bool IsRendered(int viewIndex)
            => viewIndex >= _firstView && viewIndex - _firstView < _rowBorders.Count;

        /// <summary>视图行在窗口列表里的下标；未渲染时返回 -1。</summary>
        private int LocalIndex(int viewIndex) => IsRendered(viewIndex) ? viewIndex - _firstView : -1;

        /// <summary>按滚动位置补齐窗口：可视区上下各留 OverscanRows 行，够用就不动。</summary>
        private void UpdateWindow(bool force)
        {
            if (_renderingWindow) return;
            if (_result == null || _view.Count == 0 || _rowHeight <= 0) return;
            double viewport = _bodyScroll.ViewportHeight;
            double offset = _bodyScroll.VerticalOffset;
            double span = viewport > 0 ? viewport : FallbackWindowRows * _rowHeight;
            int needFirst = Math.Max(0, (int)Math.Floor(offset / _rowHeight) - OverscanRows);
            int needLast = Math.Min(_view.Count - 1,
                (int)Math.Floor((offset + span) / _rowHeight) + OverscanRows);
            if (needLast < needFirst) needLast = needFirst;
            if (!force && needFirst >= _firstView && needLast < _firstView + _rowBorders.Count) return;
            RenderWindow(needFirst, needLast - needFirst + 1);
        }

        /// <summary>只渲染 [first, first+count) 这段视图行；选中与焦点视觉在重建后补上。</summary>
        private void RenderWindow(int first, int count)
        {
            if (_result == null || _view.Count == 0 || _renderingWindow) return;
            // 滚走之前先把编辑框里的值落盘，否则窗口重建会把输入丢掉。
            if (_editBox != null) CommitEdit(reopenOnError: false);
            first = Math.Clamp(first, 0, _view.Count - 1);
            count = Math.Clamp(count, 0, _view.Count - first);

            _renderingWindow = true;
            try
            {
                _rowsPanel.Children.Clear();
                _rowBorders.Clear();
                _rowCells.Clear();
                _rowCellBorders.Clear();
                _firstView = first;
                _focusCell = null;
                _rowsPanel.Margin = new Thickness(0, first * _rowHeight, 0, 0);

                for (int v = first; v < first + count; v++) BuildRow(v);
            }
            finally
            {
                _renderingWindow = false;
            }

            if (IsRendered(_selectedRow)) ApplyRowSelected(_selectedRow, true);
            ApplyFocusVisual();
        }

        /// <summary>把某一视图行滚进可视区；行还没渲染出来就补窗口。</summary>
        private void EnsureViewRowVisible(int viewIndex)
        {
            if (viewIndex < 0 || viewIndex >= _view.Count) return;
            double height = _rowHeight > 0 ? _rowHeight : Theme.P.RowHeight + 4;
            double top = viewIndex * height;
            double bottom = top + height;
            double offset = _bodyScroll.VerticalOffset;
            double viewport = _bodyScroll.ViewportHeight;
            if (viewport > 0)
            {
                if (top < offset) _bodyScroll.ScrollToVerticalOffset(top);
                else if (bottom > offset + viewport) _bodyScroll.ScrollToVerticalOffset(bottom - viewport);
            }
            if (!IsRendered(viewIndex)) UpdateWindow(force: true);
        }

        /// <summary>构建一行（行号列 + 各列单元格）并挂进窗口列表。</summary>
        private void BuildRow(int viewIndex)
        {
            if (_result == null || viewIndex < 0 || viewIndex >= _view.Count) return;
            double rowHeight = _rowHeight > 0 ? _rowHeight : Theme.P.RowHeight + 4;
            // 原来整表渲染时的循环体，现在由窗口按需逐行调用。
            {
                int rowIndex = _view[viewIndex];
                object?[] row = _result.Rows[rowIndex];
                bool isNew = _newRows.Contains(rowIndex);
                bool isDeleted = _deletedRows.Contains(rowIndex);
                var rowBorder = new Border
                {
                    Height = rowHeight,
                    BorderThickness = Theme.P.ShowGridLines ? new Thickness(0, 0, 0, 1) : new Thickness(0),
                    Cursor = Cursors.Arrow
                };
                rowBorder.SetResourceReference(Border.BackgroundProperty, RowBackgroundKey(viewIndex));
                rowBorder.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
                rowBorder.MouseEnter += (_, _) =>
                {
                    if (_selectedRow != viewIndex)
                        rowBorder.SetResourceReference(Border.BackgroundProperty, "Tk.Hover");
                };
                rowBorder.MouseLeave += (_, _) =>
                {
                    if (_selectedRow != viewIndex)
                        rowBorder.SetResourceReference(Border.BackgroundProperty, RowBackgroundKey(viewIndex));
                };
                rowBorder.MouseLeftButtonDown += (_, e) =>
                {
                    SelectRow(viewIndex);
                    if (e.ClickCount != 2) return;
                    e.Handled = true;
                    RowDoubleClicked?.Invoke(rowIndex);
                };
                rowBorder.MouseRightButtonDown += (_, _) =>
                {
                    _contextRowIndex = rowIndex;
                    SelectRow(viewIndex);
                };
                if (RowToolTip != null)
                {
                    string? tip = RowToolTip(rowIndex);
                    if (!string.IsNullOrEmpty(tip)) rowBorder.ToolTip = tip;
                }
                var cellsPanel = new StackPanel { Orientation = Orientation.Horizontal };
                var texts = new List<TextBlock>(_columns.Count);
                var borders = new List<Border>(_columns.Count);

                var numberCell = new Border
                {
                    Width = RowNumberColWidth,
                    BorderThickness = Theme.P.ShowGridLines ? new Thickness(0, 0, 1, 0) : new Thickness(0)
                };
                numberCell.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
                numberCell.SetResourceReference(Border.BackgroundProperty, "Tk.RowHead");
                if (isNew || isDeleted)
                {
                    numberCell.SetResourceReference(Border.BackgroundProperty, isDeleted ? "Tk.Danger" : "Tk.Success");
                    numberCell.ToolTip = isDeleted ? "已标记删除，提交时执行 DELETE" : "新增行，提交时执行 INSERT";
                }
                var numberText = new TextBlock
                {
                    Text = (isNew ? "+" : isDeleted ? "−" : "") + (RowNumberBase + rowIndex).ToString(CultureInfo.InvariantCulture),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(4, 0, 8, 0)
                };
                numberText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                numberText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
                numberText.SetResourceReference(TextBlock.ForegroundProperty,
                    isNew || isDeleted ? "Tk.SuccessText" : "Tk.Muted");
                if (isDeleted) numberText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
                numberCell.Child = numberText;
                numberCell.MouseRightButtonDown += (_, e) =>
                {
                    _contextColumn = -1;
                    _contextRowIndex = rowIndex;
                    SelectRow(viewIndex);
                    e.Handled = false;
                };
                cellsPanel.Children.Add(numberCell);

                for (int c = 0; c < _columns.Count; c++)
                {
                    int column = c;
                    object? value = ValueAt(row, c);
                    bool isNull = DbValueFormatter.IsNull(value);
                    string formatted = isNull ? "NULL" : DbValueFormatter.Format(value);
                    bool dirty = _originalValues.TryGetValue(rowIndex, out var changed) && changed.ContainsKey(c);
                    var cell = new Border
                    {
                        Width = _columnWidths[c],
                        BorderThickness = Theme.P.ShowGridLines ? new Thickness(0, 0, 1, 0) : new Thickness(0)
                    };
                    cell.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
                    if (dirty) cell.SetResourceReference(Border.BackgroundProperty, "Tk.HighlightBg");
                    cell.MouseLeftButtonDown += (_, e) =>
                    {
                        _focusRow = rowIndex;
                        _focusCol = column;
                        SelectRow(viewIndex);
                        ApplyFocusVisual();
                        Focus();
                        if (e.ClickCount != 2 || !CanEditCell(rowIndex, column)) return;
                        e.Handled = true;
                        BeginEdit(rowIndex, column);
                    };
                    cell.MouseRightButtonDown += (_, e) =>
                    {
                        _contextColumn = column;
                        _contextRowIndex = rowIndex;
                        SelectRow(viewIndex);
                        e.Handled = false;
                    };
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
                    if (isDeleted)
                    {
                        tb.TextDecorations = TextDecorations.Strikethrough;
                        tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                    }
                    cell.Child = MakeCellHost(tb, dirty);
                    cellsPanel.Children.Add(cell);
                    texts.Add(tb);
                    borders.Add(cell);
                }
                rowBorder.Child = cellsPanel;
                _rowsPanel.Children.Add(rowBorder);
                _rowBorders.Add(rowBorder);
                _rowCells.Add(texts);
                _rowCellBorders.Add(borders);
            }
        }

        private Border MakeHeaderCell(string name, string? type, string? comment, bool isPrimaryKey,
            double width, double height, int column)
        {
            var cell = new Border
            {
                Width = width,
                Height = height,
                BorderThickness = Theme.P.ShowGridLines ? new Thickness(0, 0, 1, 0) : new Thickness(0),
                Background = Brushes.Transparent
            };
            cell.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            var host = new Grid();
            var stack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0)
            };
            var nameRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            var nameText = new TextBlock
            {
                Text = name,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            nameText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            nameText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            nameText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            nameRow.Children.Add(nameText);

            TextBlock? indicator = null;
            if (column >= 0)
            {
                // 排序箭头单独占位，不拼进列名文本，避免点排序时列名文字来回跳
                indicator = new TextBlock
                {
                    Text = "",
                    Margin = new Thickness(4, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Visibility = Visibility.Collapsed
                };
                indicator.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                indicator.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                indicator.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
                nameRow.Children.Add(indicator);
            }

            stack.Children.Add(nameRow);
            if (!string.IsNullOrEmpty(type))
            {
                var typeText = new TextBlock
                {
                    Text = type,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                typeText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                typeText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                typeText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
                stack.Children.Add(typeText);
            }
            host.Children.Add(stack);
            TextBlock? commentText = null;
            string shownComment = SingleLineComment(comment);
            if (shownComment.Length > 0)
            {
                commentText = new TextBlock
                {
                    Text = shownComment,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                commentText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                commentText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                commentText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
                stack.Children.Add(commentText);
            }
            if (column >= 0)
            {
                _headerComments.Add(commentText);
                // 列宽拖拽手柄：贴右边缘，拖动时只改这一列并同步表头与所有行
                var grip = new Thumb
                {
                    Width = 6,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Cursor = Cursors.SizeWE,
                    Background = Brushes.Transparent,
                    Opacity = 0
                };
                grip.DragDelta += (_, e) => ResizeColumn(column, e.HorizontalChange);
                grip.MouseLeftButtonUp += (_, e) => e.Handled = true;
                host.Children.Add(grip);
            }
            cell.Child = host;
            if (column >= 0)
            {
                _headerCells.Add(cell);
                _headerIndicators.Add(indicator!);
                bool clickable = ClientSort || HeaderClicked != null;
                if (clickable)
                {
                    cell.Cursor = Cursors.Hand;
                    cell.MouseLeftButtonUp += (_, e) =>
                    {
                        e.Handled = true;
                        OnHeaderClick(column);
                    };
                }
                cell.MouseRightButtonDown += (_, _) => { _contextColumn = column; _contextRowIndex = -1; };
                string tip = string.IsNullOrEmpty(type) ? name : $"{name} ({type})";
                if (isPrimaryKey) tip += " · 主键";
                if (!string.IsNullOrWhiteSpace(comment)) tip += "\n注释：" + comment.Trim();
                cell.ToolTip = tip;
            }
            else
            {
                nameText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            }
            return cell;
        }

        /// <summary>拖拽表头右边缘调列宽：夹在最小/最大宽度之间，并同步表头与全部行单元格。</summary>
        private void ResizeColumn(int column, double delta)
        {
            if (column < 0 || column >= _columnWidths.Length) return;
            double width = Math.Clamp(_columnWidths[column] + delta, MinColWidth, 1200);
            if (Math.Abs(width - _columnWidths[column]) < 0.5) return;
            _columnWidths[column] = width;
            if (column < _headerCells.Count) _headerCells[column].Width = width;
            foreach (var row in _rowCellBorders)
                if (column < row.Count) row[column].Width = width;
            double total = RowNumberColWidth;
            foreach (double w in _columnWidths) total += w;
            _headerPanel.Width = total;
            _rowsPanel.Width = total;
            _rowsHost.Width = total;
        }

        private void OnHeaderClick(int column)
        {
            if (ClientSort)
            {
                if (_sortColumn == column)
                {
                    if (_sortAscending) _sortAscending = false;
                    else _sortColumn = -1;
                }
                else
                {
                    _sortColumn = column;
                    _sortAscending = true;
                }
                RenderResult();
                return;
            }
            HeaderClicked?.Invoke(column);
        }

        private double[] ComputeColumnWidths(DbQueryResult result)
        {
            int cols = result.Columns.Count;
            var widths = new double[cols];
            int sampleRows = Math.Min(result.Rows.Count, 60);
            for (int c = 0; c < cols; c++)
            {
                double max = Math.Max(MinColWidth,
                    MeasureUi(_columns[c].Name, bold: true) + 26 + IndicatorReserve());
                if (!string.IsNullOrEmpty(_columns[c].Type))
                    max = Math.Max(max, MeasureUi(_columns[c].Type, bold: false) + 26);
                string comment = SingleLineComment(_columns[c].Comment);
                if (comment.Length > 0)
                    max = Math.Max(max, Math.Min(MaxColWidth, MeasureUi(comment, bold: false) + 26));
                for (int r = 0; r < sampleRows; r++)
                {
                    object? value = ValueAt(result.Rows[r], c);
                    if (DbValueFormatter.IsNull(value)) continue;
                    string text = DbValueFormatter.Format(value);
                    if (text.Length > 80) text = text[..80];
                    int nl = text.IndexOfAny(new[] { '\r', '\n' });
                    if (nl >= 0) text = text[..nl];
                    double w = MeasureMono(text) + 22;
                    if (w > max) max = w;
                    if (max >= MaxColWidth) { max = MaxColWidth; break; }
                }
                widths[c] = Math.Clamp(Math.Ceiling(max), MinColWidth, MaxColWidth);
            }
            return widths;
        }

        private double IndicatorReserve() => ClientSort || HeaderClicked != null ? 16 : 0;

        /// <summary>列备注在表头只占一行：把换行/连续空白压成单个空格，过长由 CharacterEllipsis 截断。</summary>
        private static string SingleLineComment(string? comment)
        {
            if (string.IsNullOrWhiteSpace(comment)) return "";
            var sb = new StringBuilder(comment.Length);
            bool pendingSpace = false;
            foreach (char ch in comment.Trim())
            {
                if (char.IsWhiteSpace(ch))
                {
                    pendingSpace = sb.Length > 0;
                    continue;
                }
                if (pendingSpace)
                {
                    sb.Append(' ');
                    pendingSpace = false;
                }
                sb.Append(ch);
            }
            return sb.ToString();
        }

        private static double MeasureMono(string? text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            try
            {
                var tf = new Typeface(Theme.Mono, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    tf, Theme.MonoSize, Brushes.Black, 1.0);
                return ft.WidthIncludingTrailingWhitespace;
            }
            catch
            {
                return text.Length * 7.5;
            }
        }

        private static double MeasureUi(string? text, bool bold)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            try
            {
                var tf = new Typeface(Theme.Ui, FontStyles.Normal,
                    bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal);
                var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    tf, Theme.BodySize, Brushes.Black, 1.0);
                return ft.WidthIncludingTrailingWhitespace;
            }
            catch
            {
                return text.Length * 8.0;
            }
        }

        /// <summary>格内容 = 文本 + 左上角脏标记（默认隐藏）。整块常驻，编辑时才被编辑框顶掉，避免反复改逻辑父级。</summary>
        private Grid MakeCellHost(TextBlock tb, bool dirty)
        {
            var host = new Grid();
            host.Children.Add(tb);
            var mark = new System.Windows.Shapes.Path
            {
                Data = DirtyMarker,
                Width = 8,
                Height = 8,
                Visibility = dirty ? Visibility.Visible : Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false
            };
            mark.SetResourceReference(Shape.FillProperty, "Tk.Mark");
            host.Children.Add(mark);
            return host;
        }

        /// <summary>只重画一格：文本、NULL 斜体、修改底色与三角标记。行不在渲染窗口内时跳过（窗口重建会重画）。</summary>
        private void RefreshCellVisual(int viewIndex, int rowIndex, int col)
        {
            int local = LocalIndex(viewIndex);
            if (local < 0) return;
            if (col < 0 || col >= _rowCells[local].Count) return;
            TextBlock tb = _rowCells[local][col];
            Border cell = _rowCellBorders[local][col];
            object? value = CurrentValue(rowIndex, col);
            bool isNull = DbValueFormatter.IsNull(value);
            string formatted = isNull ? "NULL" : DbValueFormatter.Format(value);
            bool selected = _selectedRow == viewIndex;
            bool dirty = _originalValues.TryGetValue(rowIndex, out var changed) && changed.ContainsKey(col);

            tb.Text = formatted;
            tb.FontStyle = isNull ? FontStyles.Italic : FontStyles.Normal;
            tb.Tag = isNull;
            tb.ToolTip = formatted.Length > 60 ? formatted : null;
            if (!selected)
                tb.SetResourceReference(TextBlock.ForegroundProperty, isNull ? "Tk.Muted" : "Tk.Text");
            if (dirty) cell.SetResourceReference(Border.BackgroundProperty, "Tk.HighlightBg");
            else cell.ClearValue(Border.BackgroundProperty);
            if (cell.Child is Grid cellHost && cellHost.Children.Count > 1)
                cellHost.Children[1].Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SelectRow(int index)
        {
            if (index < 0 || index >= _view.Count) return;
            if (_selectedRow == index) return;
            int previous = _selectedRow;
            _selectedRow = index;
            if (IsRendered(previous)) ApplyRowSelected(previous, false);
            if (IsRendered(index)) ApplyRowSelected(index, true);
        }

        /// <summary>行底色资源键：皮肤开了斑马纹就隔行用 Tk.Zebra，否则统一 Tk.Surface。</summary>
        private static string RowBackgroundKey(int viewIndex)
            => Theme.P.ZebraOn && (viewIndex & 1) == 1 ? "Tk.Zebra" : "Tk.Surface";

        private void ApplyRowSelected(int index, bool selected)
        {
            int local = LocalIndex(index);
            if (local < 0) return;
            _rowBorders[local].SetResourceReference(Border.BackgroundProperty,
                selected ? "Tk.Selection" : RowBackgroundKey(index));
            var texts = _rowCells[local];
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
            if (_editBox != null) return;
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                if (_selectedRow >= 0) CopySelectedRow();
                else CopyAllRows();
                return;
            }

            // 键盘导航：上下/翻页/Home/End 移动选中行，左右移动焦点列（只读网格同样可用）
            if (Keyboard.Modifiers == ModifierKeys.None && _view.Count > 0)
            {
                int current = _selectedRow;
                int target = e.Key switch
                {
                    Key.Down => current < 0 ? 0 : Math.Min(_view.Count - 1, current + 1),
                    Key.Up => current <= 0 ? 0 : current - 1,
                    Key.PageDown => current < 0 ? 0 : Math.Min(_view.Count - 1, current + PageStep()),
                    Key.PageUp => current <= 0 ? 0 : Math.Max(0, current - PageStep()),
                    Key.Home => 0,
                    Key.End => _view.Count - 1,
                    _ => -1
                };
                if (target >= 0)
                {
                    e.Handled = true;
                    MoveToViewRow(target);
                    return;
                }
                if (e.Key == Key.Left || e.Key == Key.Right)
                {
                    e.Handled = true;
                    MoveFocusColumn(e.Key == Key.Left ? -1 : 1);
                    return;
                }
            }

            if (!Editable) return;
            if (e.Key == Key.F2)
            {
                if (_focusRow < 0) return;
                int col = _focusCol >= 0 ? _focusCol : FirstEditableColumn(_focusRow);
                if (col < 0) return;
                e.Handled = true;
                BeginEdit(_focusRow, col);
                return;
            }
            if (e.Key == Key.Delete && _focusRow >= 0 && _focusCol >= 0 && CanEditCell(_focusRow, _focusCol))
            {
                if (DbValueFormatter.IsNull(CurrentValue(_focusRow, _focusCol))) return;
                e.Handled = true;
                WriteCell(_focusRow, _focusCol, DBNull.Value);
                RefreshCellVisual(_view.IndexOf(_focusRow), _focusRow, _focusCol);
                RaiseEditChanged();
            }
        }

        /// <summary>一屏能放下的行数（至少 1），用于 PageUp / PageDown 的步长。</summary>
        private int PageStep()
        {
            double rowHeight = _rowHeight > 0 ? _rowHeight : Theme.P.RowHeight + 4;
            if (rowHeight <= 0 || _bodyScroll.ViewportHeight <= 0) return 10;
            return Math.Max(1, (int)(_bodyScroll.ViewportHeight / rowHeight) - 1);
        }

        /// <summary>把选中行移到指定视图行，并让这一行滚进可视区；焦点行同步到结果集行号。</summary>
        private void MoveToViewRow(int viewIndex)
        {
            if (viewIndex < 0 || viewIndex >= _view.Count) return;
            SelectRow(viewIndex);
            _focusRow = _view[viewIndex];
            if (_focusCol < 0 && _columns.Count > 0) _focusCol = 0;
            EnsureViewRowVisible(viewIndex);
            ApplyFocusVisual();
        }

        /// <summary>左右键移动焦点列，并把该列滚进可视区（选中行内定位，不改选中行）。</summary>
        private void MoveFocusColumn(int step)
        {
            if (_columns.Count == 0) return;
            int col = _focusCol < 0 ? 0 : Math.Clamp(_focusCol + step, 0, _columns.Count - 1);
            _focusCol = col;
            int local = LocalIndex(_selectedRow);
            if (local >= 0)
            {
                var cells = _rowCellBorders[local];
                if (col < cells.Count) cells[col].BringIntoView();
            }
            ApplyFocusVisual();
        }

        /// <summary>给焦点单元格描一圈强调色边框；旧焦点恢复成普通网格线，键盘移动焦点列时才看得见落点。</summary>
        private void ApplyFocusVisual()
        {
            if (_focusCell != null)
            {
                _focusCell.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
                _focusCell.BorderThickness = Theme.P.ShowGridLines ? new Thickness(0, 0, 1, 0) : new Thickness(0);
                _focusCell = null;
            }
            if (_focusRow < 0 || _focusCol < 0) return;
            int viewIndex = _view.IndexOf(_focusRow);
            int local = LocalIndex(viewIndex);
            if (local < 0) return;
            var cells = _rowCellBorders[local];
            if (_focusCol >= cells.Count) return;
            _focusCell = cells[_focusCol];
            _focusCell.SetResourceReference(Border.BorderBrushProperty, "Tk.Accent");
            _focusCell.BorderThickness = new Thickness(1);
        }

        private void CopySelectedRow()
        {
            if (_result == null || _selectedRow < 0 || _selectedRow >= _view.Count) return;
            CopyText(RowToTsv(_result.Rows[_view[_selectedRow]]), "选中行");
        }

        private void CopyContextCell()
        {
            if (_result == null) return;
            if (_contextRowIndex < 0 || _contextRowIndex >= _result.Rows.Count) return;
            if (_contextColumn < 0 || _contextColumn >= _result.Columns.Count) return;
            object? value = ValueAt(_result.Rows[_contextRowIndex], _contextColumn);
            CopyText(DbValueFormatter.IsNull(value) ? "" : DbValueFormatter.Format(value), "单元格内容");
        }

        /// <summary>弹只读窗口看单元格完整内容：长文本在网格里被截断，只读网格又没有编辑框可展开。</summary>
        private void ShowContextCell()
        {
            if (_result == null) return;
            if (_contextRowIndex < 0 || _contextRowIndex >= _result.Rows.Count) return;
            if (_contextColumn < 0 || _contextColumn >= _result.Columns.Count) return;
            object? value = ValueAt(_result.Rows[_contextRowIndex], _contextColumn);
            bool isNull = DbValueFormatter.IsNull(value);
            string text = isNull ? "NULL" : DbValueFormatter.Format(value);
            string title = $"{_result.Columns[_contextColumn].Name} · 第 " +
                           $"{(RowNumberBase + _contextRowIndex).ToString(CultureInfo.InvariantCulture)} 行";
            string note = isNull
                ? "该单元格为 NULL。"
                : $"共 {text.Length.ToString("N0", CultureInfo.InvariantCulture)} 个字符；只读预览，可复制。";
            DbDdlDialog.ShowText(Window.GetWindow(this), title, text, "复制内容", note);
        }

        private void CopyAllRows()
        {
            if (_result == null || !_result.HasResultSet) return;
            var sb = new StringBuilder();
            sb.AppendLine(string.Join("\t", _result.Columns.ConvertAll(c => SanitizeTsv(c.Name))));
            foreach (int index in _view)
                sb.AppendLine(RowToTsv(_result.Rows[index]));
            CopyText(sb.ToString().TrimEnd(),
                _view.Count.ToString("N0", CultureInfo.InvariantCulture) + " 行（TSV，含表头）");
        }

        /// <summary>当前可见行（搜索过滤 + 排序后的视图）组成的结果集，供「复制为 INSERT / JSON」用。</summary>
        private DbQueryResult BuildVisibleResult()
        {
            var visible = new DbQueryResult { Columns = _result?.Columns ?? new List<DbResultColumn>() };
            if (_result == null) return visible;
            foreach (int index in _view)
                if (index >= 0 && index < _result.Rows.Count)
                    visible.Rows.Add(_result.Rows[index]);
            return visible;
        }

        private void CopyAsInsert()
        {
            if (_result == null || !_result.HasResultSet) return;
            DbQueryResult visible = BuildVisibleResult();
            bool placeholder = string.IsNullOrWhiteSpace(InsertTableName);
            string rows = visible.Rows.Count.ToString("N0", CultureInfo.InvariantCulture);
            CopyText(DbExport.ToInsert(visible, InsertTableName ?? ""),
                placeholder
                    ? rows + " 行 INSERT（未指定表名，语句里用占位表名 `table`，请自行替换）"
                    : rows + " 行 INSERT（" + InsertTableName!.Trim() + "）");
        }

        private void CopyAsJson()
        {
            if (_result == null || !_result.HasResultSet) return;
            DbQueryResult visible = BuildVisibleResult();
            CopyText(DbExport.ToJson(visible),
                visible.Rows.Count.ToString("N0", CultureInfo.InvariantCulture) + " 行 JSON");
        }

        private string RowToTsv(object?[] row)
        {
            var cells = new string[_result?.Columns.Count ?? 0];
            for (int c = 0; c < cells.Length; c++)
            {
                object? value = ValueAt(row, c);
                cells[c] = SanitizeTsv(DbValueFormatter.IsNull(value) ? "" : DbValueFormatter.Format(value));
            }
            return string.Join("\t", cells);
        }

        private static string SanitizeTsv(string? s)
            => (s ?? "").Replace("\t", " ").Replace("\r", " ").Replace("\n", " ");

        private void CopyText(string text, string what)
        {
            try
            {
                if (string.IsNullOrEmpty(text))
                {
                    Clipboard.Clear();
                    CopyFinished?.Invoke("已复制" + what + "（内容为空，剪贴板已清空）", false);
                    return;
                }
                Clipboard.SetText(text);
                CopyFinished?.Invoke("已复制" + what + "到剪贴板", false);
            }
            catch (Exception ex)
            {
                // 剪贴板被其他进程占用或被策略禁用时 SetText 会抛，这里只回报不中断。
                CopyFinished?.Invoke("复制失败：" + ex.Message, true);
            }
        }
    }
}
