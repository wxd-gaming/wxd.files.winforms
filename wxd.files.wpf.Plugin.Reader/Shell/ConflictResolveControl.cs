using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 冲突解决控件（对齐 WinForms ConflictResolveControl）：顶部工具栏 + 上半左右对比（远程/本地）+ 下半合并结果（可编辑）。
    /// </summary>
    public sealed class ConflictResolveControl : UserControl
    {
        // ==================== 布局控件 ====================
        private readonly Grid _compareGrid;
        private readonly ColumnDefinition _colRemote;
        private readonly ColumnDefinition _colLocal;
        private readonly Border _remoteHost;
        private readonly Border _localHost;
        private readonly Border _mergedHost;
        private readonly Border _remoteHeaderBorder;
        private readonly Border _localHeaderBorder;
        private readonly TextBlock _txtRemoteHeader;
        private readonly TextBlock _txtLocalHeader;
        private readonly TextBlock _lblInfo;

        // ==================== 对比视图 ====================
        private TablePane? _remoteView;
        private TablePane? _localView;
        private readonly FileDataCache? _ownerCache;

        // ==================== 合并结果 ====================
        private readonly TablePane _mergedView;
        private DataTable _mergedTable = new();

        // ==================== 数据 ====================
        private readonly string _filePath;
        private readonly VcsType _vcsType;
        private readonly DataTable _remoteData;
        private readonly DataTable _localData;
        private readonly FileTableData? _remoteFileData;
        private readonly FileTableData? _localFileData;
        private readonly int _frozenRows;
        private readonly int _headerRowIndex;
        private readonly int _mappingRowIndex;
        private readonly int _uniqueColumnIndex;
        private int _idColumnIndex = -1;

        // ==================== 差异数据 ====================
        private readonly HashSet<int> _remoteDiffRows = new();
        private readonly HashSet<int> _localDiffRows = new();
        private readonly HashSet<int> _remoteDiffCells = new();
        private readonly HashSet<int> _localDiffCells = new();
        private readonly HashSet<int> _conflictCells = new();

        private List<int> _remoteRowToOriginal = new();
        private List<int> _localRowToOriginal = new();
        private List<int> _remoteColToOriginal = new();
        private List<int> _localColToOriginal = new();

        private List<(DiffRowType diffType, bool isBlankRow)> _remoteRowProps = new();
        private List<(DiffRowType diffType, bool isBlankRow)> _localRowProps = new();

        // ID对齐数据
        private bool _useIdAlign = false;
        private readonly HashSet<int> _remoteDeletedRows = new();
        private readonly HashSet<int> _localAddedRows = new();

        // ==================== 选择状态 ====================
        private bool _selectionFromRemote = false;
        private readonly HashSet<int> _selectedRemoteRows = new();
        private readonly HashSet<int> _selectedLocalRows = new();
        private (int row, int col)? _selectedRemoteCell;
        private (int row, int col)? _selectedLocalCell;

        // ==================== 滚动同步 ====================
        private bool _syncingScroll = false;

        // ==================== 画刷缓存 ====================
        private readonly Dictionary<Color, SolidColorBrush> _brushCache = new();

        private SolidColorBrush Brush(Color c)
        {
            if (!_brushCache.TryGetValue(c, out var b))
            {
                b = new SolidColorBrush(c);
                b.Freeze();
                _brushCache[c] = b;
            }
            return b;
        }

        // ==================== 事件 ====================
        /// <summary>保存完成事件（保存成功后触发）</summary>
        public event EventHandler? SaveCompleted;

        public string FilePath => _filePath;

        // ==================== 构造函数 ====================
        public ConflictResolveControl(string filePath, VcsType vcsType,
            DataTable remoteData, DataTable localData,
            int frozenRows, int headerRowIndex,
            string? rootDir = null,
            int uniqueColumnIndex = -1,
            int mappingRowIndex = -1,
            FileTableData? remoteFileData = null,
            FileTableData? localFileData = null,
            FileDataCache? cache = null)
        {
            _filePath = filePath;
            _vcsType = vcsType;
            _ownerCache = cache;
            _remoteData = remoteData;
            _localData = localData;
            _remoteFileData = remoteFileData;
            _localFileData = localFileData;
            _frozenRows = frozenRows;
            _headerRowIndex = headerRowIndex;
            _uniqueColumnIndex = uniqueColumnIndex;
            _mappingRowIndex = mappingRowIndex;

            // === 顶部工具栏 ===
            var flowToolbar = new WrapPanel { Orientation = Orientation.Horizontal };
            Button FlowBtn(string text, bool primary, Action click, string? tip = null)
            {
                var b = new Button
                {
                    Content = text,
                    Style = (Style)FindResource(primary ? "TkButton" : "TkGhostButton"),
                    Margin = new Thickness(2, 2, 2, 2)
                };
                if (tip != null) b.ToolTip = tip;
                b.Click += (_, _) => click();
                return b;
            }
            flowToolbar.Children.Add(FlowBtn("← 使用远程此行", false, UseRemoteSelected, "将远程版本选中行/单元格复制到合并结果"));
            flowToolbar.Children.Add(FlowBtn("使用本地此行 →", false, UseLocalSelected, "将本地版本选中行/单元格复制到合并结果"));
            flowToolbar.Children.Add(FlowBtn("保存", true, SaveMergedResult));
            flowToolbar.Children.Add(FlowBtn("另存为...", false, SaveMergedResultAs));
            flowToolbar.Children.Add(FlowBtn("全部使用远程", false, UseAllRemote, "将远程版本所有差异行复制到合并结果"));
            flowToolbar.Children.Add(FlowBtn("全部使用本地", false, UseAllLocal, "将本地版本所有差异行复制到合并结果"));
            flowToolbar.Children.Add(FlowBtn("全选远程", false, SelectAllRemoteRows, "选中远程版本所有差异行"));
            flowToolbar.Children.Add(FlowBtn("全选本地", false, SelectAllLocalRows, "选中本地版本所有差异行"));
            _lblInfo = new TextBlock { Margin = new Thickness(8, 6, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            _lblInfo.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            flowToolbar.Children.Add(_lblInfo);
            var toolbar = new Border
            {
                Background = (Brush)FindResource("Tk.Chrome"),
                BorderBrush = (Brush)FindResource("Tk.Border"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 4, 8, 4),
                MinHeight = 48,
                Child = flowToolbar
            };

            // === 上半部分：左右对比 ===
            _colRemote = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
            _colLocal = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
            _compareGrid = new Grid();
            _compareGrid.ColumnDefinitions.Add(_colRemote);
            _compareGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _compareGrid.ColumnDefinitions.Add(_colLocal);
            _compareGrid.SizeChanged += (_, _) =>
            {
                if (_compareGrid.ActualWidth > 0)
                {
                    _colRemote.Width = new GridLength(1, GridUnitType.Star);
                    _colLocal.Width = new GridLength(1, GridUnitType.Star);
                }
            };
            var splitCompare = new GridSplitter
            {
                Width = 3,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Stretch,
                ResizeDirection = GridResizeDirection.Columns,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext
            };
            splitCompare.SetResourceReference(Control.BackgroundProperty, "Tk.Window");
            Grid.SetColumn(splitCompare, 1);
            _compareGrid.Children.Add(splitCompare);

            _txtRemoteHeader = new TextBlock
            {
                Text = "远程版本 (服务器)",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _txtRemoteHeader.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            _remoteHeaderBorder = new Border
            {
                Height = 28,
                BorderBrush = (Brush)FindResource("Tk.GridLine"),
                BorderThickness = new Thickness(1),
                Child = _txtRemoteHeader
            };
            _remoteHost = new Border();
            var remotePanel = new Grid();
            remotePanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
            remotePanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(_remoteHeaderBorder, 0);
            remotePanel.Children.Add(_remoteHeaderBorder);
            Grid.SetRow(_remoteHost, 1);
            remotePanel.Children.Add(_remoteHost);
            Grid.SetColumn(remotePanel, 0);
            _compareGrid.Children.Add(remotePanel);

            _txtLocalHeader = new TextBlock
            {
                Text = "本地版本 (工作区)",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _txtLocalHeader.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            _localHeaderBorder = new Border
            {
                Height = 28,
                BorderBrush = (Brush)FindResource("Tk.GridLine"),
                BorderThickness = new Thickness(1),
                Child = _txtLocalHeader
            };
            _localHost = new Border();
            var localPanel = new Grid();
            localPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
            localPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(_localHeaderBorder, 0);
            localPanel.Children.Add(_localHeaderBorder);
            Grid.SetRow(_localHost, 1);
            localPanel.Children.Add(_localHost);
            Grid.SetColumn(localPanel, 2);
            _compareGrid.Children.Add(localPanel);

            // === 下半部分：合并结果 ===
            var mergedHeaderText = new TextBlock
            {
                Text = "合并结果 (可编辑)",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            mergedHeaderText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            mergedHeaderText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.AccentFg");
            var mergedHeader = new Border
            {
                Height = 30,
                BorderBrush = (Brush)FindResource("Tk.GridLine"),
                BorderThickness = new Thickness(1),
                Child = mergedHeaderText
            };
            mergedHeader.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");

            _mergedView = TablePane.CreateEmbedded(_ownerCache, _filePath, Path.GetDirectoryName(_filePath) ?? "",
                _frozenRows, _headerRowIndex, _uniqueColumnIndex, _mappingRowIndex, minimalUi: true);
            _mergedView.ExternalCellBackground = (row, col, selected) => MergedCellBrush(row, col, selected);
            _mergedView.ExternalCellContextMenu = (menu, row, col, text) => menu.Items.Clear(); // 口径同 WinForms ContextMenuMode.None
            _mergedView.ExternalCellEdited = (origRow, col) =>
            {
                int cellKey = (origRow << 16) | col;
                _conflictCells.Remove(cellKey);
                _mergedView.RefreshDiffColors();
                _lblInfo.Text = "合并结果已手动编辑";
            };
            _mergedView.PreviewKeyDown += (_, e) =>
            {
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key == Key.S)
                {
                    SaveMergedResult();
                    e.Handled = true;
                }
            };
            _mergedHost = new Border { Child = _mergedView };
            var mergePanel = new Grid();
            mergePanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
            mergePanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(mergedHeader, 0);
            mergePanel.Children.Add(mergedHeader);
            Grid.SetRow(_mergedHost, 1);
            mergePanel.Children.Add(_mergedHost);

            // === 上下分割 ===
            var mainGrid = new Grid();
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 150 });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 150 });
            Grid.SetRow(_compareGrid, 0);
            mainGrid.Children.Add(_compareGrid);
            var splitMain = new GridSplitter
            {
                Height = 3,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                ResizeDirection = GridResizeDirection.Rows,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext
            };
            splitMain.SetResourceReference(Control.BackgroundProperty, "Tk.Window");
            Grid.SetRow(splitMain, 1);
            mainGrid.Children.Add(splitMain);
            Grid.SetRow(mergePanel, 2);
            mainGrid.Children.Add(mergePanel);

            var root = new DockPanel();
            DockPanel.SetDock(toolbar, Dock.Top);
            root.Children.Add(toolbar);
            root.Children.Add(mainGrid);
            Content = root;

            ApplyTheme();
            Theme.Changed += ApplyTheme;
            Unloaded += (_, _) => Theme.Changed -= ApplyTheme;
        }

        /// <summary>容器自身配色：远程/本地标题按皮肤重算，表格内部由 TablePane 自己管。</summary>
        private void ApplyTheme()
        {
            _brushCache.Clear();
            var remoteBg = Theme.CellTint(Color.FromRgb(255, 245, 245));
            var localBg = Theme.CellTint(Color.FromRgb(245, 255, 245));
            _remoteHeaderBorder.Background = Brush(remoteBg);
            _txtRemoteHeader.Foreground = Brush(Theme.EnsureContrast(Theme.Signal(Color.FromRgb(200, 50, 50)), remoteBg));
            _localHeaderBorder.Background = Brush(localBg);
            _txtLocalHeader.Foreground = Brush(Theme.EnsureContrast(Theme.Signal(Color.FromRgb(50, 160, 50)), localBg));
            _remoteView?.RefreshDiffColors();
            _localView?.RefreshDiffColors();
            _mergedView.RefreshDiffColors();
        }

        // ==================== 新增/删除/修改行处理映射 ====================
        /// <summary>将远程新增行（本地无对应ID）的行索引集合</summary>
        private readonly HashSet<int> _remoteNewRowOriginalIndices = new();
        /// <summary>将本地删除行（远程无对应ID）的行索引集合</summary>
        private readonly HashSet<int> _localDeletedRowOriginalIndices = new();

        // ==================== 加载对比数据 ====================
        public async Task LoadComparisonAsync()
        {
            _lblInfo.Text = "正在计算差异...";

            try
            {
                EnsureViewsCreated();

                // 阶段1：后台计算差异（只做差异标记）
                await ComputeDiffAsync();

                // 阶段2：构建对齐后的 FileTableData（双指针归并，空白行插入到正确位置）
                var (alignedRemoteFd, alignedLocalFd) = BuildAlignedTables();

                // 阶段3：构建对齐后的DataTable，设置到视图
                var remoteDt = BuildDataTableFromFileData(alignedRemoteFd);
                var localDt = BuildDataTableFromFileData(alignedLocalFd);

                _remoteView!.SetDataTable(remoteDt, $"远程版本 | 行数: {remoteDt.Rows.Count}", alignedRemoteFd);
                _localView!.SetDataTable(localDt, $"本地版本 | 行数: {localDt.Rows.Count}", alignedLocalFd);

                // 阶段4：构建行/列索引映射（跳过前 _frozenRows 行，确保 rowProps.Count == 内容行数）
                _remoteRowToOriginal = BuildRowIndexMap(alignedRemoteFd, out _remoteRowProps);
                _localRowToOriginal = BuildRowIndexMap(alignedLocalFd, out _localRowProps);

                // 阶段5：重新绑定差异高亮钩子与滚动同步
                ApplyDiffHighlight();

                // 阶段6：初始化合并结果表（包含所有行）
                InitializeMergedTable();

                _colRemote.Width = new GridLength(1, GridUnitType.Star);
                _colLocal.Width = new GridLength(1, GridUnitType.Star);

                int totalDiffRows = _remoteDiffRows.Count + _localDiffRows.Count;
                _lblInfo.Text = $"差异行: {totalDiffRows}  |  冲突单元格: {_conflictCells.Count}  |  提示: 点击远程/本地行头选中行，然后点击工具栏按钮合并";
            }
            catch (Exception ex)
            {
                _lblInfo.Text = $"加载失败: {ex.Message}";
                Alert.ShowError(Window.GetWindow(this), $"加载失败: {ex.Message}", "错误", ex);
            }
        }

        private void EnsureViewsCreated()
        {
            var rootDir = Path.GetDirectoryName(_filePath) ?? "";
            if (_remoteView == null)
            {
                _remoteView = TablePane.CreateEmbedded(_ownerCache, _filePath, rootDir,
                    _frozenRows, _headerRowIndex, _uniqueColumnIndex, _mappingRowIndex, minimalUi: true);
                _remoteHost.Child = _remoteView;
                WireConflictView(_remoteView, isRemote: true);
            }
            if (_localView == null)
            {
                _localView = TablePane.CreateEmbedded(_ownerCache, _filePath, rootDir,
                    _frozenRows, _headerRowIndex, _uniqueColumnIndex, _mappingRowIndex, minimalUi: true);
                _localHost.Child = _localView;
                WireConflictView(_localView, isRemote: false);
            }
        }

        private void WireConflictView(TablePane view, bool isRemote)
        {
            view.ExternalCellBackground = (row, col, selected) => DiffCellBrush(isRemote, row, col, selected);
            view.ExternalCellClick = (displayRow, col) =>
            {
                if (isRemote) OnRemoteCellClick(displayRow, col);
                else OnLocalCellClick(displayRow, col);
            };
            view.ExternalGutterClick = displayRow =>
            {
                if (isRemote) OnRemoteRowHeaderClick(displayRow);
                else OnLocalRowHeaderClick(displayRow);
            };
            view.ExternalCellContextMenu = (menu, displayRow, col, cellText) =>
                ShowConflictContextMenu(menu, isRemote, displayRow, col);
        }

        // ==================== 差异计算（只做差异标记，不构建对齐） ====================
        private async Task ComputeDiffAsync()
        {
            _remoteDiffRows.Clear();
            _localDiffRows.Clear();
            _remoteDiffCells.Clear();
            _localDiffCells.Clear();
            _conflictCells.Clear();
            _remoteDeletedRows.Clear();
            _localAddedRows.Clear();
            _remoteNewRowOriginalIndices.Clear();
            _localDeletedRowOriginalIndices.Clear();

            if (_remoteData == null || _localData == null) return;

            int maxCols = Math.Max(_remoteData.Columns.Count, _localData.Columns.Count);
            _useIdAlign = DetectIdColumn();
            int dataStartRow = _frozenRows;

            await Task.Run(() =>
            {
                if (_useIdAlign && _idColumnIndex >= 0)
                {
                    int idCol = _idColumnIndex;

                    var remoteIdMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    var localIdMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                    for (int r = dataStartRow; r < _remoteData.Rows.Count; r++)
                    {
                        string id = _remoteData.Rows[r][idCol]?.ToString()?.Trim() ?? "";
                        if (!string.IsNullOrEmpty(id) && !remoteIdMap.ContainsKey(id))
                            remoteIdMap[id] = r;
                    }
                    for (int r = dataStartRow; r < _localData.Rows.Count; r++)
                    {
                        string id = _localData.Rows[r][idCol]?.ToString()?.Trim() ?? "";
                        if (!string.IsNullOrEmpty(id) && !localIdMap.ContainsKey(id))
                            localIdMap[id] = r;
                    }

                    var allIds = new HashSet<string>(remoteIdMap.Keys, StringComparer.OrdinalIgnoreCase);
                    allIds.UnionWith(localIdMap.Keys);

                    foreach (var id in allIds)
                    {
                        bool remoteExists = remoteIdMap.TryGetValue(id, out int remoteRow);
                        bool localExists = localIdMap.TryGetValue(id, out int localRow);

                        if (remoteExists && !localExists)
                        {
                            _remoteDiffRows.Add(remoteRow);
                            _remoteNewRowOriginalIndices.Add(remoteRow);
                            for (int c = 0; c < _remoteData.Columns.Count; c++)
                                _remoteDiffCells.Add((remoteRow << 16) | c);
                        }
                        else if (!remoteExists && localExists)
                        {
                            _localDiffRows.Add(localRow);
                            _localDeletedRowOriginalIndices.Add(localRow);
                            for (int c = 0; c < _localData.Columns.Count; c++)
                                _localDiffCells.Add((localRow << 16) | c);
                        }
                        else
                        {
                            bool rowHasDiff = false;
                            var remoteDiffCols = new HashSet<int>();
                            var localDiffCols = new HashSet<int>();

                            for (int col = 0; col < maxCols; col++)
                            {
                                string? remoteVal = (col < _remoteData.Columns.Count)
                                    ? _remoteData.Rows[remoteRow][col]?.ToString() : null;
                                string? localVal = (col < _localData.Columns.Count)
                                    ? _localData.Rows[localRow][col]?.ToString() : null;

                                if (remoteVal != localVal)
                                {
                                    rowHasDiff = true;
                                    remoteDiffCols.Add(col);
                                    localDiffCols.Add(col);
                                }
                            }

                            if (rowHasDiff)
                            {
                                _remoteDiffRows.Add(remoteRow);
                                foreach (var c in remoteDiffCols)
                                    _remoteDiffCells.Add((remoteRow << 16) | c);
                                _localDiffRows.Add(localRow);
                                foreach (var c in localDiffCols)
                                    _localDiffCells.Add((localRow << 16) | c);

                                var commonCols = remoteDiffCols.Intersect(localDiffCols);
                                foreach (var c in commonCols)
                                    _conflictCells.Add((remoteRow << 16) | c);
                            }
                        }
                    }
                }
                else
                {
                    int maxRows = Math.Max(_remoteData.Rows.Count, _localData.Rows.Count);

                    for (int row = dataStartRow; row < maxRows; row++)
                    {
                        bool rowHasDiff = false;
                        HashSet<int> remoteDiffCols = new();
                        HashSet<int> localDiffCols = new();

                        for (int col = 0; col < maxCols; col++)
                        {
                            string? remoteVal = (row < _remoteData.Rows.Count && col < _remoteData.Columns.Count)
                                ? _remoteData.Rows[row][col]?.ToString() : null;
                            string? localVal = (row < _localData.Rows.Count && col < _localData.Columns.Count)
                                ? _localData.Rows[row][col]?.ToString() : null;

                            if (remoteVal != localVal)
                            {
                                rowHasDiff = true;
                                if (row < _remoteData.Rows.Count) remoteDiffCols.Add(col);
                                if (row < _localData.Rows.Count) localDiffCols.Add(col);
                            }
                        }

                        if (rowHasDiff)
                        {
                            if (row < _remoteData.Rows.Count)
                            {
                                _remoteDiffRows.Add(row);
                                foreach (var c in remoteDiffCols)
                                    _remoteDiffCells.Add((row << 16) | c);
                            }
                            if (row < _localData.Rows.Count)
                            {
                                _localDiffRows.Add(row);
                                foreach (var c in localDiffCols)
                                    _localDiffCells.Add((row << 16) | c);
                            }
                        }
                    }
                }
            });
        }

        // ==================== 构建对齐后的 FileTableData ====================
        private (FileTableData remoteAligned, FileTableData localAligned) BuildAlignedTables()
        {
            int dataStartRow = _frozenRows;
            int idCol = _idColumnIndex;

            var tempRemoteFd = ResolveVersionFileData(_remoteData, _remoteFileData);
            var tempLocalFd = ResolveVersionFileData(_localData, _localFileData);

            var remoteIdMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var localIdMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < tempRemoteFd.Rows.Count; i++)
            {
                var row = tempRemoteFd.Rows[i];
                if (row.OriginalRowIndex < dataStartRow) continue;
                string? id = idCol < row.Cells.Count ? row.Cells[idCol]?.Trim() : null;
                if (!string.IsNullOrEmpty(id) && !remoteIdMap.ContainsKey(id))
                    remoteIdMap[id] = i;
            }
            for (int i = 0; i < tempLocalFd.Rows.Count; i++)
            {
                var row = tempLocalFd.Rows[i];
                if (row.OriginalRowIndex < dataStartRow) continue;
                string? id = idCol < row.Cells.Count ? row.Cells[idCol]?.Trim() : null;
                if (!string.IsNullOrEmpty(id) && !localIdMap.ContainsKey(id))
                    localIdMap[id] = i;
            }

            var remoteAligned = new FileTableData();
            var localAligned = new FileTableData();

            for (int c = 0; c < _remoteData.Columns.Count; c++)
                remoteAligned.ColumnNames.Add(_remoteData.Columns[c].ColumnName);
            for (int c = 0; c < _localData.Columns.Count; c++)
                localAligned.ColumnNames.Add(_localData.Columns[c].ColumnName);

            for (int i = 0; i < tempRemoteFd.Rows.Count; i++)
            {
                if (tempRemoteFd.Rows[i].OriginalRowIndex < dataStartRow)
                    remoteAligned.Rows.Add(CloneRow(tempRemoteFd.Rows[i], tempRemoteFd.ColumnNames.Count));
            }
            for (int i = 0; i < tempLocalFd.Rows.Count; i++)
            {
                if (tempLocalFd.Rows[i].OriginalRowIndex < dataStartRow)
                    localAligned.Rows.Add(CloneRow(tempLocalFd.Rows[i], tempLocalFd.ColumnNames.Count));
            }

            var remoteIdsOrdered = SortIds(remoteIdMap.Keys);
            var localIdsOrdered = SortIds(localIdMap.Keys);
            var allIdsOrdered = new List<string>();
            int rp = 0, lp = 0;
            while (rp < remoteIdsOrdered.Count || lp < localIdsOrdered.Count)
            {
                if (rp >= remoteIdsOrdered.Count)
                    allIdsOrdered.Add(localIdsOrdered[lp++]);
                else if (lp >= localIdsOrdered.Count)
                    allIdsOrdered.Add(remoteIdsOrdered[rp++]);
                else
                {
                    int cmp = string.Compare(remoteIdsOrdered[rp], localIdsOrdered[lp], StringComparison.OrdinalIgnoreCase);
                    if (cmp == 0) { allIdsOrdered.Add(remoteIdsOrdered[rp]); rp++; lp++; }
                    else if (cmp < 0) allIdsOrdered.Add(remoteIdsOrdered[rp++]);
                    else allIdsOrdered.Add(localIdsOrdered[lp++]);
                }
            }

            int colCount = Math.Max(_remoteData.Columns.Count, _localData.Columns.Count);

            foreach (var id in allIdsOrdered)
            {
                bool remoteHas = remoteIdMap.ContainsKey(id);
                bool localHas = localIdMap.ContainsKey(id);

                if (remoteHas && localHas)
                {
                    int remoteFdIdx = remoteIdMap[id];
                    int localFdIdx = localIdMap[id];
                    remoteAligned.Rows.Add(CloneRow(tempRemoteFd.Rows[remoteFdIdx], colCount));
                    localAligned.Rows.Add(CloneRow(tempLocalFd.Rows[localFdIdx], colCount));
                }
                else if (remoteHas)
                {
                    int remoteFdIdx = remoteIdMap[id];
                    var remoteRow = CloneRow(tempRemoteFd.Rows[remoteFdIdx], colCount);
                    remoteRow.DiffType = DiffRowType.Added;
                    remoteRow.IsDiffRow = true;
                    remoteAligned.Rows.Add(remoteRow);
                    localAligned.Rows.Add(CreateBlankRow(tempRemoteFd.Rows[remoteFdIdx].OriginalRowIndex, colCount, DiffRowType.Added));
                }
                else
                {
                    int localFdIdx = localIdMap[id];
                    remoteAligned.Rows.Add(CreateBlankRow(tempLocalFd.Rows[localFdIdx].OriginalRowIndex, colCount, DiffRowType.Deleted));
                    var localRow = CloneRow(tempLocalFd.Rows[localFdIdx], colCount);
                    localRow.DiffType = DiffRowType.Deleted;
                    localRow.IsDiffRow = true;
                    localAligned.Rows.Add(localRow);
                }
            }

            return (remoteAligned, localAligned);
        }

        /// <summary>按数值或字典序对ID列表排序</summary>
        private static List<string> SortIds(IEnumerable<string> ids)
        {
            var list = ids.ToList();
            if (list.Count == 0) return list;
            if (list.All(id => int.TryParse(id, out _)))
                return list.OrderBy(id => int.Parse(id)).ToList();
            return list.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static FileTableData ResolveVersionFileData(DataTable dt, FileTableData? fileData)
            => fileData != null && fileData.Rows.Count == dt.Rows.Count ? fileData : BuildTempFileDataFromDataTable(dt);

        private static FileTableData BuildTempFileDataFromDataTable(DataTable dt)
        {
            var fd = new FileTableData();
            foreach (DataColumn col in dt.Columns)
                fd.ColumnNames.Add(col.ColumnName);
            for (int r = 0; r < dt.Rows.Count; r++)
            {
                var row = new TableRow { OriginalRowIndex = r };
                for (int c = 0; c < dt.Columns.Count; c++)
                    row.Cells.Add(dt.Rows[r][c]?.ToString() ?? "");
                fd.Rows.Add(row);
            }
            return fd;
        }

        private static TableRow CloneRow(TableRow src, int colCount)
        {
            var row = new TableRow
            {
                OriginalRowIndex = src.OriginalRowIndex,
                PhysicalStartLine = src.PhysicalStartLine,
                PhysicalEndLine = src.PhysicalEndLine,
                IsDiffRow = src.IsDiffRow,
                DiffType = src.DiffType,
                IsBlankRow = src.IsBlankRow,
                DiffColumns = src.DiffColumns != null ? new HashSet<int>(src.DiffColumns) : null
            };
            for (int i = 0; i < colCount; i++)
                row.Cells.Add(i < src.Cells.Count ? src.Cells[i] : "");
            return row;
        }

        private static TableRow CreateBlankRow(int originalRowIndex, int colCount, DiffRowType oppositeDiffType)
        {
            var row = new TableRow
            {
                OriginalRowIndex = -1,
                IsDiffRow = false,
                DiffType = oppositeDiffType,
                IsBlankRow = true
            };
            for (int i = 0; i < colCount; i++)
                row.Cells.Add("");
            return row;
        }

        private List<int> BuildRowIndexMap(FileTableData fd, out List<(DiffRowType diffType, bool isBlankRow)> rowProps)
        {
            var map = new List<int>();
            rowProps = new List<(DiffRowType, bool)>();
            for (int i = _frozenRows; i < fd.Rows.Count; i++)
            {
                int origIdx = fd.Rows[i].OriginalRowIndex;
                map.Add(origIdx);
                rowProps.Add((fd.Rows[i].DiffType, fd.Rows[i].IsBlankRow));
            }
            return map;
        }

        private static DataTable BuildDataTableFromFileData(FileTableData fd)
        {
            var dt = new DataTable();
            foreach (var colName in fd.ColumnNames)
                dt.Columns.Add(colName, typeof(string));
            foreach (var row in fd.Rows)
            {
                var dr = dt.NewRow();
                for (int c = 0; c < Math.Min(row.Cells.Count, dt.Columns.Count); c++)
                    dr[c] = row.Cells[c];
                dt.Rows.Add(dr);
            }
            return dt;
        }

        private int GetOriginalRowIndex(int alignedRowIndex, bool isRemote)
        {
            var map = isRemote ? _remoteRowToOriginal : _localRowToOriginal;
            if (alignedRowIndex < map.Count)
                return map[alignedRowIndex];
            return -1;
        }

        private bool DetectIdColumn()
        {
            if (_uniqueColumnIndex >= 0 && _uniqueColumnIndex < Math.Min(_remoteData.Columns.Count, _localData.Columns.Count))
            {
                _idColumnIndex = _uniqueColumnIndex;
                return true;
            }

            if (_remoteData.Columns.Count > 0 && _localData.Columns.Count > 0)
            {
                _idColumnIndex = 0;
                return true;
            }

            string[] idKeywords = { "id", "编号", "序号", "key", "code", "编码" };
            int maxCols = Math.Min(_remoteData.Columns.Count, _localData.Columns.Count);

            for (int c = 0; c < maxCols; c++)
            {
                string remoteName = (_headerRowIndex >= 0 && _headerRowIndex < _remoteData.Rows.Count)
                    ? _remoteData.Rows[_headerRowIndex][c]?.ToString()?.Trim()?.ToLowerInvariant() ?? ""
                    : "";
                string localName = (_headerRowIndex >= 0 && _headerRowIndex < _localData.Rows.Count)
                    ? _localData.Rows[_headerRowIndex][c]?.ToString()?.Trim()?.ToLowerInvariant() ?? ""
                    : "";

                if (string.IsNullOrEmpty(remoteName) || remoteName != localName) continue;
                if (idKeywords.Any(k => remoteName.Contains(k)))
                {
                    _idColumnIndex = c;
                    return true;
                }
            }

            _idColumnIndex = -1;
            return false;
        }

        // ==================== 差异高亮绑定 ====================
        private void ApplyDiffHighlight()
        {
            if (_remoteView != null) DiffCellBrushRefresh(_remoteView);
            if (_localView != null) DiffCellBrushRefresh(_localView);
            SetupSyncScroll();
        }

        private void DiffCellBrushRefresh(TablePane pane)
        {
            // 钩子在 WireConflictView 已挂好；SetDataTable 重建后重画所有可见格底色
            pane.RefreshDiffColors();
        }

        // ==================== 滚动同步（三个视图联动） ====================
        private void SetupSyncScroll()
        {
            HookScroll(_remoteView);
            HookScroll(_localView);
            HookScroll(_mergedView);
        }

        private void HookScroll(TablePane? pane)
        {
            if (pane == null) return;
            ScrollChangedEventHandler handler = OnAnyGridScroll;
            pane.RemoveHandler(ScrollViewer.ScrollChangedEvent, handler);
            pane.AddHandler(ScrollViewer.ScrollChangedEvent, handler);
        }

        private void OnAnyGridScroll(object sender, ScrollChangedEventArgs e)
        {
            if (_syncingScroll) return;
            if (sender is not TablePane source) return;
            var sourceSv = source.MainScroll;
            if (sourceSv == null || !ReferenceEquals(e.OriginalSource, sourceSv)) return;
            SyncScrollToOthers(source, sourceSv, e);
        }

        private void SyncScrollToOthers(TablePane source, ScrollViewer sourceSv, ScrollChangedEventArgs e)
        {
            var targets = new[] { _remoteView, _localView, _mergedView };
            _syncingScroll = true;
            try
            {
                foreach (var dgv in targets)
                {
                    if (dgv == null || ReferenceEquals(dgv, source)) continue;
                    var sv = dgv.MainScroll;
                    if (sv == null) continue;

                    if (Math.Abs(e.VerticalChange) > 0.0001)
                    {
                        // 垂直滚动：仅远程和本地视图行数对齐，同步有意义
                        if (ReferenceEquals(dgv, _remoteView) || ReferenceEquals(dgv, _localView))
                        {
                            int idx = (int)Math.Round(sourceSv.VerticalOffset);
                            if (dgv.ContentRowCount > 0)
                                sv.ScrollToVerticalOffset(Math.Min(idx, dgv.ContentRowCount - 1));
                        }
                    }
                    if (Math.Abs(e.HorizontalChange) > 0.0001)
                    {
                        // 水平滚动：三个表列结构基本一致，全部同步
                        sv.ScrollToHorizontalOffset(sourceSv.HorizontalOffset);
                    }
                }
            }
            finally
            {
                _syncingScroll = false;
            }
        }

        // ==================== 右键菜单（冲突解决模式） ====================
        private void ShowConflictContextMenu(ContextMenu cms, bool isRemote, int rowIndex, int colIndex)
        {
            var rowProps = isRemote ? _remoteRowProps : _localRowProps;
            var rowMap = isRemote ? _remoteRowToOriginal : _localRowToOriginal;

            if (rowIndex >= rowProps.Count) return;
            if (rowIndex >= rowMap.Count) return;
            if (rowProps[rowIndex].isBlankRow) return;

            int originalRow = rowMap[rowIndex];
            if (originalRow < _frozenRows && originalRow >= 0) return;

            // 选中该行/单元格
            if (isRemote) OnRemoteCellClick(rowIndex, colIndex);
            else OnLocalCellClick(rowIndex, colIndex);

            cms.Items.Clear();

            var useCellItem = new MenuItem { Header = "使用此单元格" };
            useCellItem.Click += (_, _) =>
            {
                if (isRemote)
                {
                    _selectedRemoteCell = (originalRow, colIndex);
                    _selectedRemoteRows.Clear();
                    UseRemoteSelected();
                }
                else
                {
                    _selectedLocalCell = (originalRow, colIndex);
                    _selectedLocalRows.Clear();
                    UseLocalSelected();
                }
            };
            cms.Items.Add(useCellItem);

            var useRowItem = new MenuItem { Header = "使用此行" };
            useRowItem.Click += (_, _) =>
            {
                if (isRemote)
                {
                    _selectedRemoteRows.Clear();
                    _selectedRemoteRows.Add(originalRow);
                    _selectedRemoteCell = null;
                    UseRemoteSelected();
                }
                else
                {
                    _selectedLocalRows.Clear();
                    _selectedLocalRows.Add(originalRow);
                    _selectedLocalCell = null;
                    UseLocalSelected();
                }
            };
            cms.Items.Add(useRowItem);

            cms.Items.Add(new Separator());

            var deleteRowItem = new MenuItem { Header = "删除此行" };
            deleteRowItem.SetResourceReference(Control.ForegroundProperty, "Tk.DangerFg");
            deleteRowItem.Click += (_, _) => DeleteMergedRow(originalRow, isRemote);
            cms.Items.Add(deleteRowItem);
        }

        /// <summary>从合并结果中删除指定行</summary>
        private void DeleteMergedRow(int originalRow, bool isRemote)
        {
            var sourceTable = isRemote ? _remoteData : _localData;
            int mergedRow = FindMergedRowById(originalRow, sourceTable);

            if (mergedRow < 0)
            {
                if (originalRow < _mergedTable.Rows.Count)
                    mergedRow = originalRow;
                else
                {
                    Alert.Show(Window.GetWindow(this), "无法在合并结果中找到对应的行。", "提示");
                    return;
                }
            }

            if (mergedRow >= 0 && mergedRow < _mergedTable.Rows.Count)
            {
                _mergedTable.Rows.RemoveAt(mergedRow);
                RefreshMergedView();
                _lblInfo.Text = $"已从合并结果中删除行 (原始行 {originalRow})";
            }
        }

        // ==================== 差异配色 ====================
        private Brush? DiffCellBrush(bool isRemote, int rowIndex, int colIndex, bool selected)
        {
            if (rowIndex < 0) return null;
            var rowProps = isRemote ? _remoteRowProps : _localRowProps;
            var rowMap = isRemote ? _remoteRowToOriginal : _localRowToOriginal;
            var diffCells = isRemote ? _remoteDiffCells : _localDiffCells;
            var diffRows = isRemote ? _remoteDiffRows : _localDiffRows;

            if (rowIndex >= rowProps.Count) return null;
            var (diffType, isBlankRow) = rowProps[rowIndex];

            if (isBlankRow)
            {
                if (diffType == DiffRowType.Added)
                    return selected ? Brush(Theme.CellTint(Color.FromRgb(210, 240, 225))) : Brush(Theme.CellTint(Color.FromRgb(232, 250, 240)));
                if (diffType == DiffRowType.Deleted)
                    return selected ? Brush(Theme.CellTint(Color.FromRgb(245, 225, 220))) : Brush(Theme.CellTint(Color.FromRgb(253, 235, 233)));
                return selected ? Brush(Theme.P.Hover) : Brush(Theme.P.Surface);
            }

            if (diffType == DiffRowType.Added)
                return selected ? Brush(Theme.CellTint(Color.FromRgb(190, 230, 200))) : Brush(Theme.CellTint(Color.FromRgb(213, 245, 227)));

            if (diffType == DiffRowType.Deleted)
                return selected ? Brush(Theme.CellTint(Color.FromRgb(240, 200, 190))) : Brush(Theme.CellTint(Color.FromRgb(250, 219, 216)));

            if (diffType != DiffRowType.Modified && diffType != DiffRowType.None) return null;

            if (rowIndex >= rowMap.Count) return null;
            int originalRow = rowMap[rowIndex];
            if (!diffRows.Contains(originalRow)) return null;

            int cellKey = (originalRow << 16) | colIndex;
            bool isDiffCell = diffCells.Contains(cellKey);
            bool isConflict = _conflictCells.Contains(cellKey);

            if (isConflict)
                return selected ? Brush(Theme.CellTint(Color.FromRgb(255, 140, 140))) : Brush(Theme.CellTint(Color.FromRgb(255, 180, 180)));
            if (isDiffCell)
                return selected ? Brush(Theme.CellTint(Color.FromRgb(255, 170, 170))) : Brush(Theme.CellTint(Color.FromRgb(255, 200, 200)));
            return selected ? Brush(Theme.CellTint(Color.FromRgb(240, 230, 180))) : Brush(Theme.CellTint(Color.FromRgb(255, 253, 220)));
        }

        private Brush? MergedCellBrush(int rowIndex, int col, bool selected)
        {
            if (rowIndex < 0 || col < 0) return null;
            if (_remoteData == null || _localData == null) return null;

            int originalRow = rowIndex + _frozenRows;
            int cellKey = (originalRow << 16) | col;
            if (_conflictCells.Contains(cellKey))
                return selected ? Brush(Theme.CellTint(Color.FromRgb(255, 140, 140))) : Brush(Theme.CellTint(Color.FromRgb(255, 180, 180)));

            bool isRemoteDiff = _remoteDiffRows.Contains(originalRow);
            bool isLocalDiff = _localDiffRows.Contains(originalRow);

            if (isRemoteDiff || isLocalDiff)
            {
                bool isDiffCell = _remoteDiffCells.Contains(cellKey) || _localDiffCells.Contains(cellKey);
                if (isDiffCell)
                    return selected ? Brush(Theme.CellTint(Color.FromRgb(255, 220, 180))) : Brush(Theme.CellTint(Color.FromRgb(255, 240, 200)));
                // WinForms 只设 BackColor 不改 SelectionBackColor → 选中态走默认选中底色
                return selected ? Brush(Theme.P.Selection) : Brush(Theme.CellTint(Color.FromRgb(255, 250, 235)));
            }
            return null;
        }

        // ==================== 行选择处理 ====================
        private void OnRemoteRowHeaderClick(int displayRow)
        {
            if (displayRow < 0) return;
            if (displayRow >= _remoteRowToOriginal.Count) return;
            int originalRow = _remoteRowToOriginal[displayRow];
            if (originalRow < _frozenRows && originalRow >= 0) return;
            if (displayRow < _remoteRowProps.Count && _remoteRowProps[displayRow].isBlankRow) return;

            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (!_selectedRemoteRows.Remove(originalRow))
                    _selectedRemoteRows.Add(originalRow);
            }
            else if (Keyboard.Modifiers == ModifierKeys.Shift)
            {
                if (_selectedRemoteRows.Count > 0)
                {
                    int last = _selectedRemoteRows.Last();
                    int min = Math.Min(last, originalRow);
                    int max = Math.Max(last, originalRow);
                    for (int r = min; r <= max; r++)
                        if (r >= 0) _selectedRemoteRows.Add(r);
                }
                else
                    _selectedRemoteRows.Add(originalRow);
            }
            else
            {
                _selectedRemoteRows.Clear();
                _selectedRemoteRows.Add(originalRow);
            }

            _selectionFromRemote = true;
            _selectedRemoteCell = null;
            HighlightSelectedRows();
            UpdateInfoLabel();
        }

        private void OnLocalRowHeaderClick(int displayRow)
        {
            if (displayRow < 0) return;
            if (displayRow >= _localRowToOriginal.Count) return;
            int originalRow = _localRowToOriginal[displayRow];
            if (originalRow < _frozenRows && originalRow >= 0) return;
            if (displayRow < _localRowProps.Count && _localRowProps[displayRow].isBlankRow) return;

            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (!_selectedLocalRows.Remove(originalRow))
                    _selectedLocalRows.Add(originalRow);
            }
            else if (Keyboard.Modifiers == ModifierKeys.Shift)
            {
                if (_selectedLocalRows.Count > 0)
                {
                    int last = _selectedLocalRows.Last();
                    int min = Math.Min(last, originalRow);
                    int max = Math.Max(last, originalRow);
                    for (int r = min; r <= max; r++)
                        if (r >= 0) _selectedLocalRows.Add(r);
                }
                else
                    _selectedLocalRows.Add(originalRow);
            }
            else
            {
                _selectedLocalRows.Clear();
                _selectedLocalRows.Add(originalRow);
            }

            _selectionFromRemote = false;
            _selectedLocalCell = null;
            HighlightSelectedRows();
            UpdateInfoLabel();
        }

        private void OnRemoteCellClick(int displayRow, int col)
        {
            if (displayRow < 0 || col < 0) return;
            if (displayRow >= _remoteRowToOriginal.Count) return;
            if (displayRow < _remoteRowProps.Count && _remoteRowProps[displayRow].isBlankRow) return;

            int originalRow = _remoteRowToOriginal[displayRow];
            if (originalRow < _frozenRows && originalRow >= 0) return;

            _selectedRemoteRows.Clear();
            _selectedRemoteRows.Add(originalRow);
            _selectedRemoteCell = (originalRow, col);
            _selectionFromRemote = true;
            _selectedLocalCell = null;
            _selectedLocalRows.Clear();

            HighlightSelectedRows();
            UpdateInfoLabel();
        }

        private void OnLocalCellClick(int displayRow, int col)
        {
            if (displayRow < 0 || col < 0) return;
            if (displayRow >= _localRowToOriginal.Count) return;
            if (displayRow < _localRowProps.Count && _localRowProps[displayRow].isBlankRow) return;

            int originalRow = _localRowToOriginal[displayRow];
            if (originalRow < _frozenRows && originalRow >= 0) return;

            _selectedLocalRows.Clear();
            _selectedLocalRows.Add(originalRow);
            _selectedLocalCell = (originalRow, col);
            _selectionFromRemote = false;
            _selectedRemoteCell = null;
            _selectedRemoteRows.Clear();

            HighlightSelectedRows();
            UpdateInfoLabel();
        }

        private void HighlightSelectedRows()
        {
            _remoteView?.RefreshDiffColors();
            _localView?.RefreshDiffColors();
        }

        private void UpdateInfoLabel()
        {
            if (_selectionFromRemote)
            {
                if (_selectedRemoteCell.HasValue)
                    _lblInfo.Text = $"已选择远程单元格 [行{_selectedRemoteCell.Value.row}, 列{_selectedRemoteCell.Value.col}]";
                else if (_selectedRemoteRows.Count > 0)
                    _lblInfo.Text = $"已选择远程 {_selectedRemoteRows.Count} 行";
            }
            else
            {
                if (_selectedLocalCell.HasValue)
                    _lblInfo.Text = $"已选择本地单元格 [行{_selectedLocalCell.Value.row}, 列{_selectedLocalCell.Value.col}]";
                else if (_selectedLocalRows.Count > 0)
                    _lblInfo.Text = $"已选择本地 {_selectedLocalRows.Count} 行";
            }
        }

        // ==================== 合并操作 ====================
        private int FindMergedRowById(int originalRow, DataTable originalTable)
        {
            if (_idColumnIndex < 0) return -1;
            if (_idColumnIndex >= originalTable.Columns.Count) return -1;
            if (_idColumnIndex >= _mergedTable.Columns.Count) return -1;

            string id = originalTable.Rows[originalRow][_idColumnIndex]?.ToString()?.Trim() ?? "";
            if (string.IsNullOrEmpty(id)) return -1;

            for (int mr = 0; mr < _mergedTable.Rows.Count; mr++)
            {
                string mergedId = _mergedTable.Rows[mr][_idColumnIndex]?.ToString()?.Trim() ?? "";
                if (string.Equals(id, mergedId, StringComparison.OrdinalIgnoreCase))
                    return mr;
            }
            return -1;
        }

        private void UseRemoteSelected()
        {
            if (_selectedRemoteCell.HasValue)
            {
                var (row, col) = _selectedRemoteCell.Value;
                int mergedRow = FindMergedRowById(row, _remoteData);
                if (mergedRow < 0) mergedRow = row;
                if (row >= 0 && row < _remoteData.Rows.Count && col < _remoteData.Columns.Count &&
                    mergedRow >= 0 && mergedRow < _mergedTable.Rows.Count && col < _mergedTable.Columns.Count)
                {
                    _mergedTable.Rows[mergedRow][col] = _remoteData.Rows[row][col]?.ToString() ?? "";
                }
                _selectedRemoteCell = null;
            }
            else if (_selectedRemoteRows.Count > 0)
            {
                foreach (var row in _selectedRemoteRows.OrderBy(r => r))
                {
                    if (row < 0 || row >= _remoteData.Rows.Count) continue;

                    int mergedRow = FindMergedRowById(row, _remoteData);

                    if (mergedRow >= 0)
                    {
                        for (int c = 0; c < Math.Min(_remoteData.Columns.Count, _mergedTable.Columns.Count); c++)
                            _mergedTable.Rows[mergedRow][c] = _remoteData.Rows[row][c]?.ToString() ?? "";
                    }
                    else if (row < _mergedTable.Rows.Count)
                    {
                        for (int c = 0; c < Math.Min(_remoteData.Columns.Count, _mergedTable.Columns.Count); c++)
                            _mergedTable.Rows[row][c] = _remoteData.Rows[row][c]?.ToString() ?? "";
                    }
                    else
                    {
                        var newRow = _mergedTable.NewRow();
                        for (int c = 0; c < Math.Min(_remoteData.Columns.Count, _mergedTable.Columns.Count); c++)
                            newRow[c] = _remoteData.Rows[row][c]?.ToString() ?? "";
                        _mergedTable.Rows.Add(newRow);
                    }
                }
                _selectedRemoteRows.Clear();
            }

            RefreshMergedView();
            _lblInfo.Text = "已应用远程版本选择内容到合并结果";
        }

        private void UseLocalSelected()
        {
            if (_selectedLocalCell.HasValue)
            {
                var (row, col) = _selectedLocalCell.Value;
                int mergedRow = FindMergedRowById(row, _localData);
                if (mergedRow < 0) mergedRow = row;
                if (row >= 0 && row < _localData.Rows.Count && col < _localData.Columns.Count &&
                    mergedRow >= 0 && mergedRow < _mergedTable.Rows.Count && col < _mergedTable.Columns.Count)
                {
                    _mergedTable.Rows[mergedRow][col] = _localData.Rows[row][col]?.ToString() ?? "";
                }
                _selectedLocalCell = null;
            }
            else if (_selectedLocalRows.Count > 0)
            {
                foreach (var row in _selectedLocalRows.OrderBy(r => r))
                {
                    if (row < 0 || row >= _localData.Rows.Count) continue;

                    int mergedRow = FindMergedRowById(row, _localData);

                    if (mergedRow >= 0)
                    {
                        for (int c = 0; c < Math.Min(_localData.Columns.Count, _mergedTable.Columns.Count); c++)
                            _mergedTable.Rows[mergedRow][c] = _localData.Rows[row][c]?.ToString() ?? "";
                    }
                    else if (row < _mergedTable.Rows.Count)
                    {
                        for (int c = 0; c < Math.Min(_localData.Columns.Count, _mergedTable.Columns.Count); c++)
                            _mergedTable.Rows[row][c] = _localData.Rows[row][c]?.ToString() ?? "";
                    }
                    else
                    {
                        var newRow = _mergedTable.NewRow();
                        for (int c = 0; c < Math.Min(_localData.Columns.Count, _mergedTable.Columns.Count); c++)
                            newRow[c] = _localData.Rows[row][c]?.ToString() ?? "";
                        _mergedTable.Rows.Add(newRow);
                    }
                }
                _selectedLocalRows.Clear();
            }

            RefreshMergedView();
            _lblInfo.Text = "已应用本地版本选择内容到合并结果";
        }

        private void UseAllRemote()
        {
            _mergedTable = _remoteData.Copy();
            RefreshMergedView();
            _lblInfo.Text = $"已全部使用远程版本 ({_remoteData.Rows.Count} 行)";
        }

        private void UseAllLocal()
        {
            _mergedTable = _localData.Copy();
            RefreshMergedView();
            _lblInfo.Text = $"已全部使用本地版本 ({_localData.Rows.Count} 行)";
        }

        private void SelectAllRemoteRows()
        {
            _selectedRemoteRows.Clear();
            int dataStartRow = _frozenRows;
            foreach (int r in _remoteDiffRows)
            {
                if (r >= dataStartRow)
                    _selectedRemoteRows.Add(r);
            }
            _selectionFromRemote = true;
            _selectedRemoteCell = null;
            HighlightSelectedRows();
            _lblInfo.Text = $"已全选远程 {_selectedRemoteRows.Count} 差异行";
        }

        private void SelectAllLocalRows()
        {
            _selectedLocalRows.Clear();
            int dataStartRow = _frozenRows;
            foreach (int r in _localDiffRows)
            {
                if (r >= dataStartRow)
                    _selectedLocalRows.Add(r);
            }
            _selectionFromRemote = false;
            _selectedLocalCell = null;
            HighlightSelectedRows();
            _lblInfo.Text = $"已全选本地 {_selectedLocalRows.Count} 差异行";
        }

        private void RefreshMergedView()
        {
            _mergedView.SetDataTable(_mergedTable, $"合并结果 | 行数: {_mergedTable.Rows.Count}", BuildMergedFileData());
            _mergedView.SetEmbeddedMode(false);
        }

        /// <summary>为合并表构建带源文件物理行号的 FileTableData（口径同 WinForms BuildMergedFileData）。</summary>
        private FileTableData? BuildMergedFileData()
        {
            if (_mergedTable == null) return null;
            if (_localFileData == null && _remoteFileData == null) return null;

            var localLineById = new Dictionary<string, (int Start, int End)>(StringComparer.OrdinalIgnoreCase);
            int idCol = _idColumnIndex;
            if (_localFileData != null && idCol >= 0)
            {
                for (int i = _frozenRows; i < _localFileData.Rows.Count; i++)
                {
                    var src = _localFileData.Rows[i];
                    if (src.PhysicalStartLine <= 0) continue;
                    string? id = idCol < src.Cells.Count ? src.Cells[idCol]?.Trim() : null;
                    if (!string.IsNullOrEmpty(id) && !localLineById.ContainsKey(id))
                        localLineById[id] = (src.PhysicalStartLine, src.PhysicalEndLine);
                }
            }

            var frozenSource = _localFileData ?? _remoteFileData;

            var fd = new FileTableData();
            foreach (DataColumn col in _mergedTable.Columns)
                fd.ColumnNames.Add(col.ColumnName);

            for (int r = 0; r < _mergedTable.Rows.Count; r++)
            {
                var row = new TableRow { OriginalRowIndex = r };
                for (int c = 0; c < _mergedTable.Columns.Count; c++)
                    row.Cells.Add(_mergedTable.Rows[r][c]?.ToString() ?? "");

                if (r < _frozenRows)
                {
                    if (frozenSource != null && r < frozenSource.Rows.Count)
                    {
                        row.PhysicalStartLine = frozenSource.Rows[r].PhysicalStartLine;
                        row.PhysicalEndLine = frozenSource.Rows[r].PhysicalEndLine;
                    }
                }
                else if (localLineById.Count > 0)
                {
                    string id = _mergedTable.Rows[r][idCol]?.ToString()?.Trim() ?? "";
                    if (localLineById.TryGetValue(id, out var line))
                    {
                        row.PhysicalStartLine = line.Start;
                        row.PhysicalEndLine = line.End;
                    }
                    else
                    {
                        row.IsBlankRow = true;
                    }
                }
                fd.Rows.Add(row);
            }
            return fd;
        }

        // ==================== 合并结果表格初始化 ====================
        private void InitializeMergedTable()
        {
            if (_localData == null && _remoteData == null) return;

            _mergedTable = _localData != null ? _localData.Copy() : _remoteData.Copy();

            if (_remoteData == null) { RefreshMergedView(); return; }

            if (_useIdAlign && _idColumnIndex >= 0)
            {
                foreach (int r in _remoteNewRowOriginalIndices.OrderBy(r => r))
                {
                    if (r >= 0 && r < _remoteData.Rows.Count)
                    {
                        var newRow = _mergedTable.NewRow();
                        for (int c = 0; c < Math.Min(_remoteData.Columns.Count, _mergedTable.Columns.Count); c++)
                            newRow[c] = _remoteData.Rows[r][c]?.ToString() ?? "";
                        _mergedTable.Rows.Add(newRow);
                    }
                }
            }
            else if (_idColumnIndex >= 0)
            {
                var localIdSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int idCol = _idColumnIndex;
                for (int r = 0; r < _mergedTable.Rows.Count; r++)
                {
                    string id = _mergedTable.Rows[r][idCol]?.ToString()?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(id)) localIdSet.Add(id);
                }
                for (int r = 0; r < _remoteData.Rows.Count; r++)
                {
                    string id = _remoteData.Rows[r][idCol]?.ToString()?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(id) && !localIdSet.Contains(id))
                    {
                        var newRow = _mergedTable.NewRow();
                        for (int c = 0; c < Math.Min(_remoteData.Columns.Count, _mergedTable.Columns.Count); c++)
                            newRow[c] = _remoteData.Rows[r][c]?.ToString() ?? "";
                        _mergedTable.Rows.Add(newRow);
                        localIdSet.Add(id);
                    }
                }
            }
            else
            {
                if (_localData != null && _remoteData.Rows.Count > _localData.Rows.Count)
                {
                    for (int r = _localData.Rows.Count; r < _remoteData.Rows.Count; r++)
                    {
                        var newRow = _mergedTable.NewRow();
                        for (int c = 0; c < Math.Min(_remoteData.Columns.Count, _mergedTable.Columns.Count); c++)
                            newRow[c] = _remoteData.Rows[r][c]?.ToString() ?? "";
                        _mergedTable.Rows.Add(newRow);
                    }
                }
            }

            // 对数据行按 ID 排序，确保合并表行顺序与 ID 排序一致（跳过固定行）
            if (_idColumnIndex >= 0 && _idColumnIndex < _mergedTable.Columns.Count && _mergedTable.Rows.Count > 1)
            {
                try
                {
                    int dataStartRow = _frozenRows;
                    if (dataStartRow > 0 && dataStartRow < _mergedTable.Rows.Count)
                    {
                        var fixedRows = _mergedTable.AsEnumerable().Take(dataStartRow).ToList();
                        var dataRows = _mergedTable.AsEnumerable().Skip(dataStartRow)
                            .OrderBy(r =>
                            {
                                var idStr = r[_idColumnIndex]?.ToString()?.Trim() ?? "";
                                return int.TryParse(idStr, out int id) ? id : int.MaxValue;
                            })
                            .ThenBy(r =>
                            {
                                var idStr = r[_idColumnIndex]?.ToString()?.Trim() ?? "";
                                return idStr;
                            })
                            .ToList();

                        if (dataRows.Count > 0)
                        {
                            _mergedTable = fixedRows.Concat(dataRows).CopyToDataTable();
                        }
                    }
                }
                catch
                {
                    // 排序失败不阻塞，使用未排序的 _mergedTable
                }
            }

            RefreshMergedView();
        }

        // ==================== 保存 ====================
        private void SaveMergedResult()
        {
            var owner = Window.GetWindow(this);
            try
            {
                if (_mergedTable == null || _mergedTable.Rows.Count == 0)
                {
                    Alert.Show(owner, "合并结果为空，无法保存。", "提示");
                    return;
                }

                bool targetExists = File.Exists(_filePath);
                string backupPath = targetExists ? GetConflictBackupPath(_filePath) : "";

                var ext = Path.GetExtension(_filePath);
                var dir = Path.GetDirectoryName(_filePath) ?? ".";
                var tempPath = Path.Combine(dir,
                    $"{Path.GetFileNameWithoutExtension(_filePath)}.{Guid.NewGuid():N}.tmp{ext}");
                try
                {
                    if (!FileDataCache.SaveFileDirect(tempPath, _mergedTable))
                        throw new IOException("写入临时文件失败");

                    if (!File.Exists(tempPath) || new FileInfo(tempPath).Length == 0)
                        throw new IOException("写入的临时文件为空");

                    ReplaceFileSafely(tempPath, _filePath,
                        string.IsNullOrEmpty(backupPath) ? null : backupPath);
                }
                catch
                {
                    TryDeleteFile(tempPath);
                    throw;
                }

                try
                {
                    VersionControlHelper.MarkConflictResolved(_filePath, _vcsType);
                }
                catch { }

                _ownerCache?.InvalidateFile(_filePath);
                _ownerCache?.NotifyFileSaved(_filePath);

                var backupInfo = string.IsNullOrEmpty(backupPath) ? "无备份" : $"备份: {backupPath}";
                _lblInfo.Text = $"已保存到 {Path.GetFileName(_filePath)} ({backupInfo})";
                Alert.Show(owner, "合并结果已保存。" + GlobalConst.NewLine + backupInfo, "保存成功");

                SaveCompleted?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                Alert.ShowError(owner, "保存失败，原文件未改动：" + GlobalConst.NewLine + ex.Message, "错误", ex);
            }
        }

        /// <summary>冲突合并备份路径：配置目录\.wxd-work\backup\原文件名_时间戳.bak</summary>
        private static string GetConflictBackupPath(string filePath)
        {
            try
            {
                var dir = Path.GetDirectoryName(filePath) ?? ".";
                var bakDir = Path.Combine(dir, ".wxd-work", "backup");
                Directory.CreateDirectory(bakDir);
                var name = Path.GetFileNameWithoutExtension(filePath);
                var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                return Path.Combine(bakDir, $"{name}_{stamp}{Path.GetExtension(filePath)}.bak");
            }
            catch
            {
                return "";
            }
        }

        /// <summary>用临时文件原子替换目标文件；备份失败时退化为复制后覆盖</summary>
        private static void ReplaceFileSafely(string tempPath, string targetPath, string? backupPath)
        {
            if (!File.Exists(targetPath))
            {
                File.Move(tempPath, targetPath);
                return;
            }

            if (!string.IsNullOrEmpty(backupPath))
            {
                try
                {
                    File.Replace(tempPath, targetPath, backupPath, ignoreMetadataErrors: true);
                    return;
                }
                catch (PlatformNotSupportedException) { }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }

                File.Copy(targetPath, backupPath, overwrite: true);
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private void SaveMergedResultAs()
        {
            var owner = Window.GetWindow(this);
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "另存为合并结果",
                Filter = "CSV 文件 (*.csv)|*.csv|Excel 文件 (*.xlsx)|*.xlsx",
                FileName = Path.GetFileNameWithoutExtension(_filePath) + "_merged.csv"
            };

            if (dialog.ShowDialog(owner) == true)
            {
                try
                {
                    var delimiter = ',';
                    var ext = Path.GetExtension(dialog.FileName).ToLowerInvariant();
                    if (ext == ".csv")
                    {
                        if (!FileDataCache.SaveFileDirect(dialog.FileName, _mergedTable, delimiter))
                            throw new IOException("写入CSV文件失败");
                    }
                    else
                    {
                        if (!FileDataCache.SaveFileDirect(dialog.FileName, _mergedTable))
                            throw new IOException("写入Excel文件失败");
                    }

                    _lblInfo.Text = $"已另存为: {dialog.FileName}";
                    Alert.Show(owner, "合并结果已另存。", "保存成功");
                }
                catch (Exception ex)
                {
                    Alert.ShowError(owner, $"保存失败: {ex.Message}", "错误", ex);
                }
            }
        }

        /// <summary>加载配置文件，同时返回带源文件物理行号的解析结果（冲突解决入口用）。
        /// CSV 若带 Git/SVN 冲突标记，按“本地(ours)”一侧解析并剔除标记行 → 合并结果/保存文件不再残留冲突标记。</summary>
        public static (DataTable? Data, FileTableData? FullData) LoadDataTableFromFile(string filePath)
        {
            if (!File.Exists(filePath)) return (null, null);

            try
            {
                if (string.Equals(Path.GetExtension(filePath), ".csv", StringComparison.OrdinalIgnoreCase))
                {
                    var stripped = TryLoadCsvOursSide(filePath);
                    if (stripped != null) return stripped.Value;
                }
                var (dataTable, fileData) = FileDataCache.LoadFileDirect(filePath);
                return (dataTable, fileData);
            }
            catch { return (null, null); }
        }

        /// <summary>冲突标记行判定：1=<<<<<<< 本地段开始，2=||||||| base 段，3======= 切远端，4=>>>>>>> 结束，0=普通记录。</summary>
        private static int ConflictMarkerKind(string text)
        {
            var t = text.Trim();
            if (t.StartsWith("<<<<<<<")) return 1;
            if (t.StartsWith("|||||||")) return 2;
            if (t.StartsWith("=======") && t.Trim('=', ' ', '\t').Length == 0) return 3;
            if (t.StartsWith(">>>>>>>")) return 4;
            return 0;
        }

        /// <summary>CSV 带冲突标记时，仅取本地(ours)一侧并剔除标记行（保留原物理行号）；无标记返回 null 走常规解析。</summary>
        private static (DataTable Data, FileTableData FullData)? TryLoadCsvOursSide(string filePath)
        {
            string content;
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var sr = new StreamReader(fs, Encoding.UTF8, true))
                content = sr.ReadToEnd();

            var records = FileDataCache.SplitCsvRecords(content);
            if (records.Count == 0) return null;

            bool hasMarker = false;
            foreach (var rec in records)
                if (ConflictMarkerKind(rec.Text) != 0) { hasMarker = true; break; }
            if (!hasMarker) return null;

            var kept = new List<(string Text, int StartLine, int EndLine)>();
            int state = 0; // 0 普通 1 本地段(保留) 2 base段(丢弃) 3 远端段(丢弃)
            foreach (var rec in records)
            {
                int kind = ConflictMarkerKind(rec.Text);
                if (kind == 1) { state = 1; continue; }
                if (kind == 2) { if (state == 1) state = 2; continue; }
                if (kind == 3) { if (state != 0) state = 3; continue; }
                if (kind == 4) { state = 0; continue; }
                if (state == 0 || state == 1) kept.Add(rec);
            }
            if (kept.Count == 0) return null;

            var first = kept[0].Text;
            var counts = new Dictionary<char, int>
            {
                { ',', first.Count(c => c == ',') },
                { '\t', first.Count(c => c == '\t') },
                { ';', first.Count(c => c == ';') },
                { '|', first.Count(c => c == '|') }
            };
            var delimiter = counts.OrderByDescending(kv => kv.Value).First().Key;

            var dataTable = new DataTable();
            var fileData = new FileTableData
            {
                FilePath = filePath,
                Type = TableFileType.Csv,
                Delimiter = delimiter
            };
            var headers = ParseCsvLine(kept[0].Text, delimiter);
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in headers)
            {
                string columnName = header;
                int suffix = 1;
                while (usedNames.Contains(columnName)) { columnName = $"{header}_{suffix}"; suffix++; }
                usedNames.Add(columnName);
                dataTable.Columns.Add(columnName, typeof(string));
            }
            fileData.ColumnNames = new List<string>(headers);

            for (int i = 0; i < kept.Count; i++)
            {
                var values = ParseCsvLine(kept[i].Text, delimiter);
                var row = dataTable.NewRow();
                for (int j = 0; j < Math.Min(values.Length, headers.Length); j++)
                    row[j] = values[j];
                dataTable.Rows.Add(row);
                fileData.Rows.Add(new TableRow
                {
                    Cells = new List<string>(values),
                    OriginalRowIndex = i,
                    PhysicalStartLine = kept[i].StartLine,
                    PhysicalEndLine = kept[i].EndLine
                });
            }
            return (dataTable, fileData);
        }

        /// <summary>与 FileDataCache.ParseCsvLine 同口径的 CSV 单行解析。</summary>
        private static string[] ParseCsvLine(string line, char delimiter)
        {
            var result = new List<string>();
            var sb = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    if (inQuotes && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else inQuotes = !inQuotes;
                }
                else if (c == delimiter && !inQuotes) { result.Add(sb.ToString().Trim()); sb.Clear(); }
                else sb.Append(c);
            }
            result.Add(sb.ToString().Trim());
            return result.ToArray();
        }
    }
}
