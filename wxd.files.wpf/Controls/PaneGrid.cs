using System;
using System.Windows;
using System.Windows.Controls;

namespace wxd.files.wpf
{
    /// <summary>
    /// 窗格排布面板：1:1 复刻 WinForms Form1 的 DoHorizontal/DoVertical/DoFlow。
    /// 整数除法、最后一格吃剩余消除舍入误差、流式 gap=4、3/5/7 特例（右侧占 1/3 宽且满高）、
    /// 其余数量走固定网格表。容器 Padding=6 由宿主 Margin 提供，这里直接把 finalSize 当可用区。
    /// 窗口尺寸变化时 WPF 自动重排（对应 WinForms OnResize→ApplyLayout）。
    /// Measure 与 Arrange 共用同一套格子矩形：每个子控件按自己那格的尺寸测量，
    /// 否则子控件会按整窗尺寸布局、底部行的顶栏被压扁（窗格显示不完整的根因）。
    /// </summary>
    public sealed class PaneGrid : Panel
    {
        public static readonly DependencyProperty LayoutIndexProperty =
            DependencyProperty.Register(nameof(LayoutIndex), typeof(int), typeof(PaneGrid),
                new FrameworkPropertyMetadata(2, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

        /// <summary>0=横向、1=纵向、2=流式。</summary>
        public int LayoutIndex
        {
            get => (int)GetValue(LayoutIndexProperty);
            set => SetValue(LayoutIndexProperty, value);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var (w, h) = Constrain(availableSize);
            Rect[] rects = ComputeRects(InternalChildren.Count, w, h);
            for (int i = 0; i < InternalChildren.Count; i++)
                InternalChildren[i].Measure(new Size(Math.Max(0, rects[i].Width), Math.Max(0, rects[i].Height)));
            // 面板本身吃满可用区（DockPanel Fill 会给到实际尺寸；Infinity 时回退 desired）。
            return new Size(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width,
                            double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var (w, h) = Constrain(finalSize);
            Rect[] rects = ComputeRects(InternalChildren.Count, w, h);
            for (int i = 0; i < InternalChildren.Count; i++)
                InternalChildren[i].Arrange(rects[i]);
            return finalSize;
        }

        // 与 WinForms 一致：可用区小于 50 时钳到 50（min-50）。
        private static (int w, int h) Constrain(Size size)
        {
            int w = (int)size.Width, h = (int)size.Height;
            if (w < 50) w = 50;
            if (h < 50) h = 50;
            return (w, h);
        }

        private Rect[] ComputeRects(int count, int w, int h)
        {
            var rects = new Rect[count];
            if (count == 0) return rects;
            switch (LayoutIndex)
            {
                case 0: Horizontal(rects, count, w, h); break;
                case 1: Vertical(rects, count, w, h); break;
                default: Flow(rects, count, w, h); break;
            }
            return rects;
        }

        private static void Horizontal(Rect[] r, int count, int w, int h)
        {
            int panelW = w / count;
            for (int i = 0; i < count; i++)
            {
                int x = i * panelW;
                int pw = i == count - 1 ? w - i * panelW : panelW;
                r[i] = new Rect(x, 0, pw, h);
            }
        }

        private static void Vertical(Rect[] r, int count, int w, int h)
        {
            int panelH = h / count;
            for (int i = 0; i < count; i++)
            {
                int y = i * panelH;
                int ph = i == count - 1 ? h - i * panelH : panelH;
                r[i] = new Rect(0, y, w, ph);
            }
        }

        private static void Flow(Rect[] r, int count, int w, int h)
        {
            const int gap = 4;

            if (count == 3 || count == 5 || count == 7)
            {
                int leftCount = count - 1;
                int leftCols = leftCount <= 2 ? 1 : 2;
                int leftRows = (leftCount + leftCols - 1) / leftCols;
                int rightW = (w - gap) / 3;
                int leftW = w - gap - rightW;
                int cellW = (leftW - gap * (leftCols - 1)) / leftCols;
                int cellH = (h - gap * (leftRows - 1)) / leftRows;

                for (int i = 0; i < leftCount; i++)
                {
                    int row = i / leftCols, col = i % leftCols;
                    bool lastRow = row == leftRows - 1, lastCol = col == leftCols - 1;
                    int x = col * (cellW + gap), y = row * (cellH + gap);
                    int cw = lastCol ? leftW - col * (cellW + gap) : cellW;
                    int ch = lastRow ? h - row * (cellH + gap) : cellH;
                    r[i] = new Rect(x, y, cw, ch);
                }

                r[leftCount] = new Rect(leftW + gap, 0, rightW, h);
                return;
            }

            int cols, rows;
            if (count <= 1) { cols = 1; rows = 1; }
            else if (count == 2) { cols = 2; rows = 1; }
            else if (count == 4) { cols = 2; rows = 2; }
            else if (count == 6) { cols = 3; rows = 2; }
            else if (count == 8) { cols = 4; rows = 2; }
            else if (count == 9) { cols = 3; rows = 3; }
            else { cols = 5; rows = 2; }

            int gridW = (w - gap * (cols - 1)) / cols;
            int gridH = (h - gap * (rows - 1)) / rows;
            for (int i = 0; i < count; i++)
            {
                int row = i / cols, col = i % cols;
                bool lastCol = col == cols - 1, lastRow = row == rows - 1;
                int x = col * (gridW + gap), y = row * (gridH + gap);
                int cw = lastCol ? w - col * (gridW + gap) : gridW;
                int ch = lastRow ? h - row * (gridH + gap) : gridH;
                r[i] = new Rect(x, y, cw, ch);
            }
        }
    }
}
