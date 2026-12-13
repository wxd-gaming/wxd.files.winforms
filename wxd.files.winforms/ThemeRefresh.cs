using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace wxd.files.winforms
{
    /// <summary>
    /// 主题切换后的深度刷新。
    /// 应用级明暗模式（Application.SetColorMode）在运行时切换后，已经创建的窗口句柄不会重新取主题：
    /// ListView 的列头和滚动条、TreeView 的展开图标、DataGridView 的滚动条都停在旧明暗上，
    /// 只有重启程序（在首个窗口创建前设好模式）才恢复。这里在主题广播结束后重建这些控件的句柄，
    /// 并保存/恢复滚动与选中状态，让运行时切肤得到和重启一致的渲染。
    /// </summary>
    internal static class ThemeRefresh
    {
        private static readonly MethodInfo? RecreateHandleMethod =
            typeof(Control).GetMethod("RecreateHandle", BindingFlags.Instance | BindingFlags.NonPublic);

        /// <summary>
        /// 让所有已打开窗口重新取色重绘；明暗模式变了才重建原生控件句柄（纯换皮肤时句柄不用动，
        /// 避免白丢滚动/选中状态）。
        /// </summary>
        public static void ApplyToOpenForms(bool recreateNativeHandles)
        {
            // 字号变更时，各窗体 ApplyTheme 里没重新赋值的控件还挂着旧字号字体，
            // 按角色对照表整树平移一次；字号没变时这张表是空的。
            var fontMap = Theme.FontMigrationMap();
            foreach (Form form in Application.OpenForms)
            {
                if (form.IsDisposed || !form.IsHandleCreated) continue;
                try
                {
                    if (fontMap.Count > 0) ApplyFontMap(form, fontMap);
                    if (recreateNativeHandles) Walk(form);
                    form.Invalidate(true);
                }
                catch
                {
                    // 单个窗口刷新失败不能拖累其它窗口
                }
            }
        }

        private static void ApplyFontMap(Control parent, Dictionary<Theme.FontRole, Font> map)
        {
            var role = Theme.FontRole.Of(parent.Font);
            if (map.TryGetValue(role, out var font) && !ReferenceEquals(parent.Font, font))
                parent.Font = font;
            foreach (Control child in parent.Controls)
            {
                if (child.IsDisposed) continue;
                ApplyFontMap(child, map);
            }
        }

        private static void Walk(Control parent)
        {
            if (RecreateHandleMethod == null) return;
            foreach (Control child in parent.Controls)
            {
                if (child.IsDisposed) continue;
                if (child.IsHandleCreated)
                {
                    switch (child)
                    {
                        case ListView listView: RefreshListView(listView); break;
                        case TreeView treeView: RefreshTreeView(treeView); break;
                        case DataGridView grid: RefreshDataGridView(grid); break;
                    }
                }
                Walk(child);
            }
        }

        private static void Recreate(Control control)
            => RecreateHandleMethod!.Invoke(control, null);

        private static void RefreshListView(ListView listView)
        {
            var selected = new List<int>(listView.SelectedIndices.Count);
            foreach (int index in listView.SelectedIndices) selected.Add(index);
            int focused = listView.FocusedItem?.Index ?? -1;
            int top = listView.TopItem?.Index ?? -1;

            Recreate(listView);

            if (listView.Items.Count == 0) return;
            listView.BeginUpdate();
            try
            {
                foreach (int index in selected)
                    if (index >= 0 && index < listView.Items.Count)
                        listView.Items[index].Selected = true;
                if (focused >= 0 && focused < listView.Items.Count)
                    listView.Items[focused].Focused = true;
                // TopItem 只支持 Details 视图，且要在选中/焦点恢复之后再定位，避免被 Focused 带回顶部
                if (top >= 0 && top < listView.Items.Count)
                {
                    try { listView.TopItem = listView.Items[top]; } catch { }
                }
            }
            finally
            {
                listView.EndUpdate();
            }
        }

        private static void RefreshTreeView(TreeView treeView)
        {
            var expanded = new List<TreeNode>();
            CollectExpanded(treeView.Nodes, expanded);
            var top = treeView.TopNode;
            var selected = treeView.SelectedNode;

            Recreate(treeView);

            treeView.BeginUpdate();
            try
            {
                // 展开状态随 TreeNode 管理对象保留；句柄重建后逐一补齐
                foreach (var node in expanded)
                    if (!node.IsExpanded) node.Expand();
                if (selected != null) treeView.SelectedNode = selected;
                if (top != null)
                {
                    try { treeView.TopNode = top; } catch { }
                }
            }
            finally
            {
                treeView.EndUpdate();
            }
        }

        private static void CollectExpanded(TreeNodeCollection nodes, List<TreeNode> expanded)
        {
            foreach (TreeNode node in nodes)
            {
                if (node.IsExpanded) expanded.Add(node);
                CollectExpanded(node.Nodes, expanded);
            }
        }

        private static void RefreshDataGridView(DataGridView grid)
        {
            if (grid.Rows.Count == 0) { Recreate(grid); return; }

            int firstRow = -1, firstCol = -1;
            try { firstRow = grid.FirstDisplayedScrollingRowIndex; } catch { }
            try { firstCol = grid.FirstDisplayedScrollingColumnIndex; } catch { }

            var current = grid.CurrentCell;
            int curRow = current?.RowIndex ?? -1;
            int curCol = current?.ColumnIndex ?? -1;

            // 选中集合可能有几十万个单元格（全选大表），超过阈值就不恢复，避免切肤卡顿
            var selected = new List<(int Row, int Col)>();
            if (grid.SelectedCells.Count <= 4096)
                foreach (DataGridViewCell cell in grid.SelectedCells)
                    selected.Add((cell.RowIndex, cell.ColumnIndex));

            Recreate(grid);

            try
            {
                if (curRow >= 0 && curRow < grid.Rows.Count && curCol >= 0 && curCol < grid.Columns.Count)
                {
                    var cell = grid.Rows[curRow].Cells[curCol];
                    grid.CurrentCell = cell;
                }
                foreach (var (row, col) in selected)
                {
                    if (row < 0 || row >= grid.Rows.Count || col < 0 || col >= grid.Columns.Count) continue;
                    grid.Rows[row].Cells[col].Selected = true;
                }
                if (firstRow >= 0)
                    grid.FirstDisplayedScrollingRowIndex = Math.Min(firstRow, grid.Rows.Count - 1);
                if (firstCol >= 0)
                    grid.FirstDisplayedScrollingColumnIndex = Math.Min(firstCol, grid.Columns.Count - 1);
            }
            catch
            {
                // 行/列集合在切肤期间变化（后台加载）时放弃精确还原，交给默认滚动位置
            }
        }
    }

    /// <summary>
    /// 右键菜单/托盘菜单的主题渲染器。系统渲染器在深色皮肤下仍是浅色菜单，
    /// 安装到 ToolStripManager.Renderer 后全局生效（之后新建的菜单也自动跟随）。
    /// </summary>
    internal sealed class ThemeMenuRenderer : ToolStripProfessionalRenderer
    {
        public ThemeMenuRenderer() : base(new ThemeMenuColorTable())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.P.Text : Theme.P.Muted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item.Enabled ? Theme.P.Text : Theme.P.Muted;
            base.OnRenderArrow(e);
        }
    }

    internal sealed class ThemeMenuColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.P.Surface;
        public override Color ImageMarginGradientBegin => Theme.P.Surface;
        public override Color ImageMarginGradientMiddle => Theme.P.Surface;
        public override Color ImageMarginGradientEnd => Theme.P.Surface;
        public override Color MenuBorder => Theme.P.Border;
        public override Color MenuItemBorder => Theme.P.Selection;
        public override Color MenuItemSelected => Theme.P.Selection;
        public override Color MenuItemSelectedGradientBegin => Theme.P.Selection;
        public override Color MenuItemSelectedGradientEnd => Theme.P.Selection;
        public override Color MenuItemPressedGradientBegin => Theme.P.Hover;
        public override Color MenuItemPressedGradientEnd => Theme.P.Hover;
        public override Color SeparatorDark => Theme.P.Divider;
        public override Color SeparatorLight => Theme.P.Divider;
        public override Color ToolStripBorder => Theme.P.Border;
        public override Color CheckBackground => Theme.P.Surface;
        public override Color CheckSelectedBackground => Theme.P.Selection;
        public override Color CheckPressedBackground => Theme.P.Hover;
    }
}
