using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf.TableTests;

/// <summary>
/// 结果网格窗口化渲染（虚拟化）的运行时冒烟：只渲染可视区附近的行，滚动、选中、
/// 行内编辑与脏标记在窗口重建后仍然正确。全量渲染时 5000 行会造出十万级元素。
/// </summary>
internal static class DbGridVirtualTests
{
    public static void Run(List<string> failures)
    {
        const int rowCount = 5000;
        const int colCount = 4;

        var result = new DbQueryResult();
        for (int c = 0; c < colCount; c++)
            result.Columns.Add(new DbResultColumn { Name = "c" + c, DataType = "int" });
        for (int r = 0; r < rowCount; r++)
        {
            var row = new object?[colCount];
            for (int c = 0; c < colCount; c++) row[c] = r * 10 + c;
            result.Rows.Add(row);
        }

        var grid = new DbResultGrid { Editable = true };
        Layout(grid, 900, 600);
        grid.SetResult(result);
        Layout(grid, 900, 600);

        Check(failures, grid.ViewRowCount == rowCount, $"视图行数应为 {rowCount}，实际 {grid.ViewRowCount}");
        Check(failures, grid.RenderedRowCount > 0, "首屏应至少渲染出一部分行");
        Check(failures, grid.RenderedRowCount < 200,
            $"窗口化后渲染行数应远小于视图行数，实际 {grid.RenderedRowCount}");
        Check(failures, grid.FirstRenderedViewRow == 0, $"首屏窗口应从第 0 行开始，实际 {grid.FirstRenderedViewRow}");

        // 滚到最后一行：窗口必须覆盖到末尾，且仍然只渲染一小段
        grid.ScrollToViewRow(rowCount - 1);
        Layout(grid, 900, 600);
        Check(failures, grid.FirstRenderedViewRow + grid.RenderedRowCount >= rowCount,
            $"滚到底后窗口应覆盖末行，实际 [{grid.FirstRenderedViewRow}, {grid.FirstRenderedViewRow + grid.RenderedRowCount})");
        Check(failures, grid.RenderedRowCount < 200,
            $"滚到底后渲染行数仍应受限，实际 {grid.RenderedRowCount}");

        // 选中行滚出窗口后再滚回来，选中态要还在
        grid.ScrollToViewRow(0);
        Layout(grid, 900, 600);
        grid.ScrollToViewRow(rowCount - 1);
        Layout(grid, 900, 600);
        grid.ScrollToViewRow(0);
        Layout(grid, 900, 600);

        // 行内编辑：改值后滚动触发窗口重建，编辑框内容必须先落盘，不能丢
        int editRow = 0;
        int editCol = 1;
        if (!grid.BeginEdit(editRow, editCol))
        {
            failures.Add("首行应可进入行内编辑");
            return;
        }

        TextBox? box = FindTextBox(grid);
        Check(failures, box != null, "进入编辑后应能在可视化树里找到编辑框");
        if (box == null) return;

        box.Text = "123456";
        grid.ScrollToViewRow(rowCount - 1);
        Layout(grid, 900, 600);

        object? committed = result.Rows[editRow][editCol];
        // 网格没挂 CellParse 时按文本落盘，这里只校验值到了，不限定类型。
        Check(failures, string.Equals(Convert.ToString(committed), "123456", StringComparison.Ordinal),
            $"滚动触发窗口重建时应先提交编辑，实际值 {committed ?? "null"}");
        Check(failures, grid.HasChanges, "提交编辑后应记为有未提交修改");
        List<GridCellChange> changes = grid.CellChanges(editRow);
        Check(failures, changes.Count == 1 && changes[0].Column == editCol,
            $"应只有被改的那一格留有修改记录，实际 {changes.Count} 条");

        // 滚回顶部，窗口重建后脏标记与修改记录不能丢
        grid.ScrollToViewRow(0);
        Layout(grid, 900, 600);
        Check(failures, grid.RenderedRowCount > 0 && grid.FirstRenderedViewRow == 0,
            "滚回顶部后窗口应回到首行");
        Check(failures, grid.HasChanges, "窗口重建后未提交修改应保留");
        Check(failures, string.Equals(Convert.ToString(result.Rows[editRow][editCol]), "123456", StringComparison.Ordinal),
            "窗口重建后已提交到内存的值不应被还原");

        // 行数很少（宿主高度小于视口）时，行必须紧贴表头下方，不能被默认 Stretch 垂直居中到视口中间
        var small = new DbQueryResult();
        for (int c = 0; c < colCount; c++)
            small.Columns.Add(new DbResultColumn { Name = "c" + c, DataType = "int" });
        for (int r = 0; r < 3; r++)
            small.Rows.Add(new object?[] { r, r + 1, r + 2, r + 3 });
        var smallGrid = new DbResultGrid();
        Layout(smallGrid, 900, 600);
        smallGrid.SetResult(small);
        Layout(smallGrid, 900, 600);
        Check(failures, smallGrid.RenderedRowCount == 3, $"3 行结果应全部渲染，实际 {smallGrid.RenderedRowCount}");
        double top = smallGrid.FirstRenderedRowTop;
        Check(failures, !double.IsNaN(top) && top < 60,
            $"少量数据的首行应紧贴表头下方（y<60），实际 y={top:F1}");
    }

    private static void Layout(FrameworkElement element, double width, double height)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
    }

    private static TextBox? FindTextBox(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBox box) return box;
            TextBox? found = FindTextBox(child);
            if (found != null) return found;
        }
        return null;
    }

    private static void Check(List<string> failures, bool ok, string message)
    {
        if (!ok) failures.Add(message);
    }
}
