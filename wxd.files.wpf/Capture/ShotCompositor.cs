using System;
using System.Collections.Generic;

namespace wxd.files.wpf
{
    /// <summary>物理像素矩形。</summary>
    internal readonly struct ShotRect
    {
        public readonly int X, Y, W, H;
        public ShotRect(int x, int y, int w, int h) { X = x; Y = y; W = w; H = h; }
        public int Right => X + W;
        public int Bottom => Y + H;

        /// <summary>与另一矩形的交集，不相交返回 null。</summary>
        public ShotRect? Intersect(ShotRect o)
        {
            int x = Math.Max(X, o.X), y = Math.Max(Y, o.Y);
            int r = Math.Min(Right, o.Right), b = Math.Min(Bottom, o.Bottom);
            return r > x && b > y ? new ShotRect(x, y, r - x, b - y) : null;
        }
    }

    /// <summary>按下截屏键那一刻冻结的一帧：原始屏幕位图 + z 序窗口清单。</summary>
    internal sealed class ShotFrame
    {
        public ShotRect Bounds;
        public ShotBits Bits = null!;
        /// <summary>z 序自上而下。</summary>
        public List<ShotWindowInfo> Windows = new();
    }

    /// <summary>合成结果说明，用于在编辑器里交代"哪几块是干净抓取、哪几块退回原图"。</summary>
    internal sealed class ShotReport
    {
        public int CleanWindows;
        public readonly List<string> KeptRaw = new();

        public string Summary()
        {
            if (KeptRaw.Count == 0) return CleanWindows > 0
                ? $"已按窗口干净合成 {CleanWindows} 个区域"
                : "选区内没有可抓取的窗口，使用原始屏幕抓取";
            string head = CleanWindows > 0 ? $"干净合成 {CleanWindows} 个窗口" : "未做任何窗口合成";
            return $"{head}；{KeptRaw.Count} 个区域保留原图：" + string.Join("、", KeptRaw.Take(3))
                   + (KeptRaw.Count > 3 ? " 等" : "");
        }
    }

    /// <summary>
    /// 区域合成：底图是带水印的原始屏幕抓取，再把每个能干净抓到的窗口自己的位图按 z 序盖回去。
    /// 水印叠加层永远不参与，所以窗口区域拿到的是无水印像素；抓不到的窗口（GPU 全黑、最小化、
    /// 桌面层）保留原图像素，效果最多是"那块还有水印"，不会出现黑块或空洞。
    /// </summary>
    internal static class ShotCompositor
    {
        public static (ShotBits Bits, ShotReport Report) Composite(ShotFrame frame, ShotRect sel)
        {
            var target = CopyRegion(frame, sel);
            var report = new ShotReport();

            // frame.Windows 是 z 序自上而下，盖图要从最底层往上画，上层才不会被下层盖掉
            for (int i = frame.Windows.Count - 1; i >= 0; i--)
            {
                var win = frame.Windows[i];
                var hit = sel.Intersect(new ShotRect(win.X, win.Y, win.W, win.H));
                if (hit == null) continue;
                if (win.Reject != null)
                {
                    report.KeptRaw.Add(Label(win) + "·" + win.Reject);
                    continue;
                }

                ShotBits? bits = null;
                try { bits = ShotNative.GrabWindow(win.Hwnd, win.W, win.H); }
                catch { }
                if (bits == null || bits.IsBlankOutput())
                {
                    report.KeptRaw.Add(Label(win) + "·抓不到");
                    continue;
                }

                BlendInto(target, hit.Value.X - sel.X, hit.Value.Y - sel.Y, bits,
                    hit.Value.X - win.X, hit.Value.Y - win.Y, win.Layered);
                report.CleanWindows++;
            }
            return (target, report);
        }

        private static string Label(ShotWindowInfo win)
        {
            string t = win.Title.Length > 0 ? win.Title : win.Class;
            if (t.Length > 18) t = t.Substring(0, 18) + "…";
            return t;
        }

        private static ShotBits CopyRegion(ShotFrame frame, ShotRect sel)
        {
            int w = Math.Max(1, sel.W), h = Math.Max(1, sel.H);
            var buf = new byte[w * h * 4];
            int srcStride = frame.Bits.Stride;
            int srcX = (sel.X - frame.Bounds.X) * 4;
            int srcY = sel.Y - frame.Bounds.Y;
            int rowBytes = Math.Min(w, Math.Max(0, frame.Bounds.W - (sel.X - frame.Bounds.X))) * 4;
            for (int y = 0; y < h; y++)
            {
                int sy = srcY + y;
                if (sy < 0 || sy >= frame.Bounds.H || rowBytes <= 0) continue;
                int s = sy * srcStride + srcX;
                if (s < 0 || s + rowBytes > frame.Bits.Pixels.Length) continue;
                System.Buffer.BlockCopy(frame.Bits.Pixels, s, buf, y * w * 4, rowBytes);
            }
            return new ShotBits(buf, w, h);
        }

        /// <summary>把源位图（窗口全图，偏移 ox/oy 处对齐目标）画进目标缓冲。分层窗口做 alpha 叠加。</summary>
        private static void BlendInto(ShotBits dst, int dx, int dy, ShotBits src, int ox, int oy, bool alphaBlend)
        {
            int cols = Math.Min(src.Width - ox, dst.Width - dx);
            int rows = Math.Min(src.Height - oy, dst.Height - dy);
            if (cols <= 0 || rows <= 0) return;

            for (int y = 0; y < rows; y++)
            {
                int sRow = (y + oy) * src.Stride + ox * 4;
                int dRow = (y + dy) * dst.Stride + dx * 4;
                if (!alphaBlend)
                {
                    System.Buffer.BlockCopy(src.Pixels, sRow, dst.Pixels, dRow, cols * 4);
                    continue;
                }
                for (int x = 0; x < cols; x++)
                {
                    int si = sRow + x * 4, di = dRow + x * 4;
                    int a = src.Pixels[si + 3];
                    if (a == 255)
                    {
                        dst.Pixels[di] = src.Pixels[si];
                        dst.Pixels[di + 1] = src.Pixels[di + 1];
                        dst.Pixels[di + 2] = src.Pixels[di + 2];
                        dst.Pixels[di + 3] = 255;
                        continue;
                    }
                    if (a == 0) continue;
                    int ia = 255 - a;
                    for (int c = 0; c < 3; c++)
                        dst.Pixels[di + c] = (byte)((src.Pixels[si + c] * a + dst.Pixels[di + c] * ia) / 255);
                    dst.Pixels[di + 3] = 255;
                }
            }
        }
    }
}
