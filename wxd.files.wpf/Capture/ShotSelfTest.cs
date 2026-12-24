using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 截屏自检：命令行 <c>--shot-selftest [输出目录]</c> 触发。冻一帧屏幕、列窗口清单、
    /// 对每个候选窗口分别做"原始抓取"和"按窗口合成"，各存一张 PNG 并给出像素差异率。
    /// 用来判定水印叠加层到底属于哪一种实现，以及合成有没有真的把它换掉。
    /// </summary>
    internal static class ShotSelfTest
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        public static string Run(string? outDir)
        {
            outDir = string.IsNullOrWhiteSpace(outDir)
                ? System.IO.Path.Combine(AppContext.BaseDirectory, ".wxd-work", "shot-selftest")
                : outDir;
            Directory.CreateDirectory(outDir);
            var log = new StringBuilder();
            log.AppendLine($"时间 {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            log.AppendLine($"进程 {(Environment.Is64BitProcess ? "x64" : "x86")}  路径 {AppContext.BaseDirectory}");

            var (bx, by, bw, bh) = ShotNative.VirtualBounds();
            log.AppendLine($"虚拟桌面（物理像素） {bx},{by} {bw}x{bh}");
            if (bw <= 0 || bh <= 0) { return Finish(outDir, log, null); }

            var raw = ShotNative.GrabScreen(bx, by, bw, bh);
            if (raw == null) { log.AppendLine("屏幕抓取失败：GrabScreen 返回 null"); return Finish(outDir, log, null); }
            Save(raw, System.IO.Path.Combine(outDir, "00-raw-full.png"));
            log.AppendLine("已存 00-raw-full.png（原始屏幕整帧，含一切叠加层）");

            var wins = ShotNative.EnumerateWindows(bx, by, bw, bh, new HashSet<IntPtr>());
            // 干净位图必须紧跟枚举抓完：合成是纯函数，只读快照，不会再抓
            ShotNative.SnapshotClean(wins);
            log.AppendLine($"可见顶层窗口 {wins.Count} 个（z 序自上而下）：");
            for (int i = 0; i < wins.Count; i++)
            {
                var w = wins[i];
                log.AppendLine($"  [{i}] {w.X},{w.Y} {w.W}x{w.H}  layered={(w.Layered ? 1 : 0)}"
                    + $"  pid={w.Pid}/{ShotNative.ProcessNameOf(w.Pid)}"
                    + $"  class=\"{w.Class}\"  title=\"{Truncate(w.Title, 40)}\""
                    + (w.Reject == null ? "" : $"  → 跳过:{w.Reject}")
                    + (w.Clean != null ? "  干净图=有" : $"  干净图=无({w.CleanNote ?? "未抓"})"));
            }

            int probed = 0;
            foreach (var w in wins)
            {
                if (probed >= 6) break;
                var sel = new ShotRect(w.X, w.Y, w.W, w.H).Intersect(new ShotRect(bx, by, bw, bh));
                if (sel == null || sel.Value.W < 40 || sel.Value.H < 40) continue;
                var r = sel.Value;

                var baseBits = ShotCompositor.Composite(new ShotFrame
                {
                    Bounds = new ShotRect(bx, by, bw, bh),
                    Bits = raw,
                    Windows = wins,
                }, r);

                string tag = $"{++probed:d2}-{Sanitize(Truncate(w.Title.Length > 0 ? w.Title : w.Class, 22))}";
                Save(raw.SubRegion(r), System.IO.Path.Combine(outDir, tag + "-raw.png"));
                Save(baseBits.Bits, System.IO.Path.Combine(outDir, tag + "-composited.png"));

                var stats = Diff(raw, baseBits.Bits, r);
                log.AppendLine($"[{tag}] 窗口 {r.W}x{r.H}  跳过窗口数={baseBits.Report.KeptRaw.Count}"
                    + $"  干净合成={baseBits.Report.CleanWindows}"
                    + $"  改动像素={stats.changed:P2}  平均色差={stats.mean:F2}  峰值={stats.max}");
                log.AppendLine($"      {baseBits.Report.Summary()}");
            }

            log.AppendLine($"设置档：跳过叠加层={CsvSettings.ShotSkipOverlayLayers}"
                + $"  排除名单=\"{CsvSettings.ShotSkipWindows}\"  保留名单=\"{CsvSettings.ShotKeepWindows}\"");
            return Finish(outDir, log, raw);
        }

        /// <summary>
        /// 编辑器界面验收：拿一小块真实屏幕内容当底图，塞入 6 种示例标注，
        /// 把窗口本体和导出结果各渲染成 PNG。窗口只在渲染瞬间存在，不抢焦点。
        /// </summary>
        public static string UiPreview(string? outDir)
        {
            outDir = string.IsNullOrWhiteSpace(outDir)
                ? System.IO.Path.Combine(AppContext.BaseDirectory, ".wxd-work", "shot-selftest")
                : outDir;
            Directory.CreateDirectory(outDir);
            var log = new StringBuilder();

            var (bx, by, bw, bh) = ShotNative.VirtualBounds();
            var r = new ShotRect(bx + bw / 6, by + bh / 6,
                Math.Min(1000, bw * 2 / 3), Math.Min(640, bh * 2 / 3));
            var bits = ShotNative.GrabScreen(r.X, r.Y, r.W, r.H);
            if (bits == null) { log.AppendLine("底图抓取失败"); return Finish(outDir, log, null, "ui-report.txt"); }
            log.AppendLine($"底图 {r.W}x{r.H}");

            var report = new ShotReport { CleanWindows = 3 };
            report.KeptRaw.Add("Shell_TrayWnd·桌面/系统外壳");
            report.KeptRaw.Add("某窗口·抓不到");

            var ed = new ShotEditorWindow(bits, report);
            ed.ShowActivated = false;
            ed.LoadDemoShapes();
            ed.Show();
            ed.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
            ed.UpdateLayout();
            log.AppendLine($"窗口实际 {(int)ed.ActualWidth}x{(int)ed.ActualHeight}");

            var winPng = System.IO.Path.Combine(outDir, "editor-window.png");
            try
            {
                var rtb = new RenderTargetBitmap(Math.Max(1, (int)ed.ActualWidth),
                    Math.Max(1, (int)ed.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                rtb.Render(ed);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using var fs = new FileStream(winPng, FileMode.Create, FileAccess.Write);
                enc.Save(fs);
                log.AppendLine("已存 editor-window.png（窗口本体）");
            }
            catch (Exception ex) { log.AppendLine("渲染窗口失败：" + ex.Message); }

            var expPng = System.IO.Path.Combine(outDir, "editor-export.png");
            try
            {
                var src = ed.Export();
                log.AppendLine($"导出 {src.PixelWidth}x{src.PixelHeight}（底图 {r.W}x{r.H}，应等尺寸）");
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(src));
                using var fs = new FileStream(expPng, FileMode.Create, FileAccess.Write);
                enc.Save(fs);
                log.AppendLine("已存 editor-export.png（原尺寸导出）");
            }
            catch (Exception ex) { log.AppendLine("导出失败：" + ex.Message); }

            ed.Close();

            // 框选遮罩：整屏冻结帧 + 一个示例选区。窗口以近乎全透明显示，避免挡住用户屏幕
            var full = ShotNative.GrabScreen(bx, by, bw, bh);
            if (full == null) { log.AppendLine("遮罩验收跳过：整屏抓取失败"); return Finish(outDir, log, bits, "ui-report.txt"); }
            var wins = ShotNative.EnumerateWindows(bx, by, bw, bh, new HashSet<IntPtr>());
            var ov = new ShotOverlayWindow(new ShotFrame { Bounds = new ShotRect(bx, by, bw, bh), Bits = full, Windows = wins }, wins);
            try
            {
                ov.Opacity = 0.01;
                ov.ShowActivated = false;
                ov.PreviewSelect(new ShotRect(bx + bw / 4, by + bh / 3, bw / 3, bh / 4));
                ov.Show();
                ov.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
                ov.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                ov.UpdateLayout();
                var pw = Math.Max(1, (int)ov.ActualWidth);
                var ph = Math.Max(1, (int)ov.ActualHeight);
                var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(ov.PreviewVisual);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using var fs = new FileStream(System.IO.Path.Combine(outDir, "overlay.png"), FileMode.Create, FileAccess.Write);
                enc.Save(fs);
                log.AppendLine($"已存 overlay.png（遮罩 {pw}x{ph}，选区 {bw / 3}x{bh / 4}）");
            }
            catch (Exception ex) { log.AppendLine("渲染遮罩失败：" + ex.Message); }
            finally { try { ov.Close(); } catch { } }

            return Finish(outDir, log, bits, "ui-report.txt");
        }

        private static string Finish(string outDir, StringBuilder log, ShotBits? raw, string name = "report.txt")
        {
            var file = System.IO.Path.Combine(outDir, name);
            try { File.WriteAllText(file, log.ToString()); } catch (Exception ex) { log.AppendLine("写报告失败：" + ex.Message); }
            Console.WriteLine(log);
            Console.WriteLine("报告: " + file);
            return file;
        }

        /// <summary>合成图与原始抓取逐像素比较：差异越大说明窗口通路换掉的内容越多（水印被替换即是其中之一）。</summary>
        private static (double mean, int max, double changed) Diff(ShotBits a, ShotBits b, ShotRect region)
        {
            long sum = 0;
            int max = 0, changed = 0, n = 0;
            int bStride = b.Stride;
            for (int y = 0; y < region.H; y++)
            {
                int ai = ((y + region.Y) * a.Stride) + region.X * 4;
                int bi = y * bStride;
                for (int x = 0; x < region.W; x++, ai += 4, bi += 4)
                {
                    int d = Math.Abs(a.Pixels[ai] - b.Pixels[bi])
                          + Math.Abs(a.Pixels[ai + 1] - b.Pixels[bi + 1])
                          + Math.Abs(a.Pixels[ai + 2] - b.Pixels[bi + 2]);
                    sum += d;
                    n++;
                    int m = Math.Max(Math.Abs(a.Pixels[ai] - b.Pixels[bi]),
                        Math.Max(Math.Abs(a.Pixels[ai + 1] - b.Pixels[bi + 1]), Math.Abs(a.Pixels[ai + 2] - b.Pixels[bi + 2])));
                    if (m > max) max = m;
                    if (d > 12) changed++;
                }
            }
            return (n == 0 ? 0 : (double)sum / n / 3, max, n == 0 ? 0 : (double)changed / n);
        }

        private static void Save(this ShotBits bits, string file)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bits.ToSource()));
            using var fs = new FileStream(file, FileMode.Create, FileAccess.Write);
            enc.Save(fs);
        }

        /// <summary>从整帧里裁出一块，用于和合成结果同尺寸对比。</summary>
        private static ShotBits SubRegion(this ShotBits src, ShotRect r)
        {
            var buf = new byte[r.W * r.H * 4];
            for (int y = 0; y < r.H; y++)
                System.Buffer.BlockCopy(src.Pixels, (r.Y + y) * src.Stride + r.X * 4, buf, y * r.W * 4, r.W * 4);
            return new ShotBits(buf, r.W, r.H);
        }

        private static string Truncate(string s, int n) => s.Length <= n ? s : s.Substring(0, n);

        private static string Sanitize(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s)
                sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            return sb.Length == 0 ? "window" : sb.ToString();
        }
    }
}
