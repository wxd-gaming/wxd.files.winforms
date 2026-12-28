using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf.Plugin.Reader.SelfTest;

/// <summary>
/// 表格阅读器横向列窗口（TableCellText / ColumnWindow）回归（随阅读器插件走，宿主测试工程经别名调用）：47 列宽表浏览态只给视口内列排版，
/// 横滚、纵滚、过滤切换后每个可见格的文本都必须与行数据一致，不能残留旧行文本或漏填；
/// 搜索命中/清空、宿主差异着色、选中/整行高亮、编辑态底色都直接刷新已实例化单元格，不再切换整列模板。
/// </summary>
internal static class TablePaneScrollTests
{
    public static void Run(List<string> failures)
    {
        const int rows = 400;
        const int cols = 47;
        var dt = new System.Data.DataTable();
        for (int c = 0; c < cols; c++) dt.Columns.Add("col_" + c, typeof(string));
        for (int r = 0; r < rows; r++)
        {
            var row = dt.NewRow();
            for (int c = 0; c < cols; c++)
                row[c] = c == 0 ? "row_" + r : c % 5 == 4 ? "" : "v_" + r + "_" + c;
            dt.Rows.Add(row);
        }

        var pane = TablePane.CreateEmbedded(new FileDataCache(), "window.csv", "", 1, 0, -1, -1);
        var win = new Window
        {
            Content = pane,
            Width = 1400,
            Height = 700,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -30000,
            Top = 0
        };
        try
        {
            win.Show();
            Pump();
            pane.SetDataTable(dt, "");
            Pump();
            pane.UpdateLayout();

            // 初始未横滚：第 0 列在视口内必须有文本；最右列（46）在视口外不应排版
            CheckCellText(failures, pane, 0, "row_");
            if (FindCells(pane, col => col == cols - 1).Any(tb => tb.Text.Length > 0))
                failures.Add("47 列宽表未横向滚动时，最右列不应参与文本排版");
            AssertVisibleCellsMatch(failures, pane, "首屏");

            var sv = pane.MainScroll!;
            double maxH = Math.Max(0, sv.ExtentWidth - sv.ViewportWidth);
            sv.ScrollToHorizontalOffset(maxH);
            Pump();
            pane.UpdateLayout();
            if (FindCells(pane, col => col == cols - 1).All(tb => tb.Text.Length == 0))
                failures.Add("横向滚到最右后，最后一列文本应已填入");
            AssertVisibleCellsMatch(failures, pane, "横向滚到最右");

            sv.ScrollToHorizontalOffset(0);
            Pump();
            pane.UpdateLayout();
            CheckCellText(failures, pane, 0, "row_");
            if (FindCells(pane, col => col == cols - 1).Any(tb => tb.Text.Length > 0))
                failures.Add("横向滚回最左后，视口外的最右列应清空文本");

            // 纵向大跳：回收行后可见格文本必须与各自行对象一致
            double maxV = Math.Max(0, sv.ExtentHeight - sv.ViewportHeight);
            sv.ScrollToVerticalOffset(maxV / 2);
            Pump();
            pane.UpdateLayout();
            AssertVisibleCellsMatch(failures, pane, "纵向跳到中部");
            sv.ScrollToVerticalOffset(maxV);
            Pump();
            pane.UpdateLayout();
            AssertVisibleCellsMatch(failures, pane, "纵向跳到底部");

            // 内容过滤只改行/格状态，仍走同一套列窗口轻量单元格（不再切逐格 converter 模板）
            pane.SetContentFilter("row_399");
            Pump();
            pane.UpdateLayout();
            AssertVisibleCellsMatch(failures, pane, "内容过滤态");
            AssertContentHighlightStyles(failures, pane);
            pane.SetContentFilter("");
            Pump();
            pane.UpdateLayout();
            sv.ScrollToVerticalOffset(0);
            Pump();
            pane.UpdateLayout();
            AssertVisibleCellsMatch(failures, pane, "清空过滤回到浏览态");
            AssertNoBoldCells(failures, pane, "清空过滤后");

            // 宿主逐格着色钩子（版本对比差异底色）：可见格底色随钩子变化，清掉钩子后回落透明
            sv.ScrollToVerticalOffset(0);
            Pump();
            pane.UpdateLayout();
            pane.ExternalCellBackground = (displayIndex, col, selected) =>
                displayIndex == 0 && col == 0 ? Brushes.Magenta : null;
            Pump();
            pane.UpdateLayout();
            var hostCell = FindCells(pane, col => col == 0)
                .FirstOrDefault(tb => tb.DataContext is TablePane.RowVm row && row.DisplayIndex == 0);
            if (hostCell?.Parent is not Border hostBorder || !ReferenceEquals(hostBorder.Background, Brushes.Magenta))
                failures.Add("宿主差异着色钩子未作用到可见单元格底色");
            pane.ExternalCellBackground = null;
            Pump();
            pane.UpdateLayout();
            if (hostCell?.Parent is Border clearedBorder && ReferenceEquals(clearedBorder.Background, Brushes.Magenta))
                failures.Add("清空宿主差异着色钩子后单元格底色未回落");
            pane.RefreshDiffColors();

            // 行选中/高亮态直接通知已实例化的单元格刷新前景色，不依赖模板切换或整表 Refresh
            var sampleRow = FindCells(pane, col => col == 1)
                .Select(tb => tb.DataContext).OfType<TablePane.RowVm>().FirstOrDefault();
            if (sampleRow == null) failures.Add("找不到用于前景色校验的可见行");
            else
            {
                var sampleCell = FindCells(pane, col => col == 1)
                    .FirstOrDefault(tb => ReferenceEquals(tb.DataContext, sampleRow));
                if (sampleCell == null) failures.Add("找不到用于前景色校验的可见单元格");
                else
                {
                    sampleRow.IsRowSelected = true;
                    if (!ReferenceEquals(sampleCell.Foreground, pane.CellForeground(sampleRow, 1)))
                        failures.Add("行选中态变化后单元格前景色未刷新");
                    sampleRow.IsRowSelected = false;
                    sampleRow.Highlight = true;
                    if (!ReferenceEquals(sampleCell.Foreground, pane.CellForeground(sampleRow, 1)))
                        failures.Add("整行高亮态变化后单元格前景色未刷新");
                    sampleRow.Highlight = false;
                }
            }

            // 行编辑/未保存底色：直接改行状态，可见格（根 Border）底色应跟着变，退出后回落
            if (sampleRow != null)
            {
                var editCell = FindCells(pane, col => col == 1)
                    .FirstOrDefault(tb => ReferenceEquals(tb.DataContext, sampleRow));
                if (editCell?.Parent is Border editBorder)
                {
                    var before = editBorder.Background;
                    sampleRow.EditRow = true;
                    var expectedEdit = pane.CellBackground(sampleRow, 1);
                    if (!ReferenceEquals(editBorder.Background, expectedEdit))
                        failures.Add("进入编辑态后单元格底色未切换到编辑色");
                    sampleRow.ChangedCols = new HashSet<int> { 1 };
                    if (!ReferenceEquals(editBorder.Background, pane.CellBackground(sampleRow, 1)))
                        failures.Add("编辑中格变更后单元格底色未刷新");
                    sampleRow.EditRow = false;
                    sampleRow.ChangedCols = null;
                    if (ReferenceEquals(editBorder.Background, expectedEdit) && !ReferenceEquals(before, expectedEdit))
                        failures.Add("退出编辑态后单元格底色未回落");
                }
            }
        }
        finally
        {
            win.Close();
            Pump();
        }
    }

    private static void CheckCellText(List<string> failures, FrameworkElement pane, int col, string expectedPrefix)
    {
        var cells = FindCells(pane, c => c == col);
        if (cells.Count == 0) { failures.Add($"找不到列 {col} 的单元格"); return; }
        if (!cells.Any(tb => tb.Text.StartsWith(expectedPrefix, StringComparison.Ordinal)))
            failures.Add($"列 {col} 的可见单元格应包含以 {expectedPrefix} 开头的文本");
    }

    private static void AssertVisibleCellsMatch(List<string> failures, FrameworkElement pane, string stage)
    {
        int checkedCells = 0;
        foreach (var tb in FindCells(pane, col => col >= 0))
        {
            if (tb.DataContext is not TablePane.RowVm row) continue;
            int col = (int)tb.Tag;
            string expected = col < row.Cells.Count ? row.Cells[col] ?? "" : "";
            // 浏览态单元格受横向列窗口控制：窗口内必须显示文本、窗口外必须留空（不能残留旧行文本）
            bool visible = true;
            if (tb is TableCellText cell)
            {
                var window = TableCellText.GetWindow(tb);
                visible = window == null || window.IsVisible(cell.Slot);
            }
            string want = visible ? expected : "";
            if (!string.Equals(tb.Text, want, StringComparison.Ordinal))
            {
                if (failures.Count < 10)
                    failures.Add($"{stage}: 列 {col} 文本 \"{tb.Text}\" 应为 \"{want}\"");
                continue;
            }
            if (want.Length > 0) checkedCells++;
        }
        if (checkedCells == 0) failures.Add($"{stage}: 没有任何带文本的可见单元格");
    }

    private static void AssertContentHighlightStyles(List<string> failures, FrameworkElement pane)
    {
        int matched = 0, unmatched = 0;
        foreach (var tb in FindCells(pane, col => col >= 0))
        {
            if (tb.DataContext is not TablePane.RowVm row) continue;
            int col = (int)tb.Tag;
            if (!row.Cells[col].Contains("row_399", StringComparison.Ordinal))
            {
                if (tb.FontWeight != FontWeights.Normal)
                    failures.Add($"内容过滤：未命中格（行 {row.DisplayIndex} 列 {col}）不应加粗");
                unmatched++;
                continue;
            }
            matched++;
            if (tb.FontWeight != FontWeights.Bold)
                failures.Add($"内容过滤：命中格（行 {row.DisplayIndex} 列 {col}）应加粗");
            var expected = ((TablePane)pane).CellForeground(row, col);
            if (!ReferenceEquals(tb.Foreground, expected))
                failures.Add($"内容过滤：命中格（行 {row.DisplayIndex} 列 {col}）前景色未用命中色");
        }
        if (matched == 0) failures.Add("内容过滤：可见区域没有任何命中格被加粗");
        if (unmatched == 0) failures.Add("内容过滤：可见区域没有任何未命中格");
    }

    private static void AssertNoBoldCells(List<string> failures, FrameworkElement pane, string stage)
    {
        var bold = FindCells(pane, col => col >= 0).Where(tb => tb.FontWeight != FontWeights.Normal).ToList();
        if (bold.Count > 0) failures.Add($"{stage}: 仍有 {bold.Count} 个单元格保持加粗");
    }

    private static List<TextBlock> FindCells(DependencyObject root, Func<int, bool> filter)
    {
        var list = new List<TextBlock>();
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock tb && tb.Tag is int col && tb.DataContext is TablePane.RowVm && filter(col))
                list.Add(tb);
            list.AddRange(FindCells(child, filter));
        }
        return list;
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
