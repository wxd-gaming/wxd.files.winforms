using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf.TableTests;

/// <summary>
/// 表格阅读器横向列窗口（TableCellText / ColumnWindow）回归：47 列宽表浏览态只给视口内列排版，
/// 横滚、纵滚、过滤切换后每个可见格的文本都必须与行数据一致，不能残留旧行文本或漏填。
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

            // 内容过滤会把模板切到逐格 converter（装饰模式，不受列窗口限制），清空后要切回窗口模式
            pane.SetContentFilter("row_399");
            Pump();
            pane.UpdateLayout();
            AssertVisibleCellsMatch(failures, pane, "内容过滤态");
            pane.SetContentFilter("");
            Pump();
            pane.UpdateLayout();
            sv.ScrollToVerticalOffset(0);
            Pump();
            pane.UpdateLayout();
            AssertVisibleCellsMatch(failures, pane, "清空过滤回到浏览态");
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
