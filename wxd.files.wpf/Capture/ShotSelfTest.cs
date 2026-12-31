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

            // 纯函数自检先跑：不依赖真实屏幕，任何环境都能复现合成器的越界/混色问题
            log.AppendLine("== 合成器单元检查 ==");
            RunCompositorChecks(log);
            log.AppendLine("== 屏幕实测 ==");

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

        /// <summary>
        /// 合成器纯函数自检：分层窗口的 alpha 叠加必须按源位图自身坐标取色。
        /// 这里用远小于选区的分层窗口复现旧缺陷——目标缓冲下标被当成源下标，越界抛 IndexOutOfRangeException
        /// （截图选区内有别的进程弹出的自定义菜单/分层弹层时就会触发「合成失败」）。
        /// </summary>
        private static int RunCompositorChecks(StringBuilder log)
        {
            int checks = 0, failures = 0;
            void Check(bool ok, string what)
            {
                checks++;
                if (!ok) failures++;
                log.AppendLine((ok ? "  [通过] " : "  [失败] ") + what);
            }

            // 底图 200x100：整片 BGRA(10,20,30,255)
            var raw = new byte[200 * 100 * 4];
            for (int i = 0; i < raw.Length; i += 4) { raw[i] = 10; raw[i + 1] = 20; raw[i + 2] = 30; raw[i + 3] = 255; }

            static ShotBits MakeClean(byte b, byte g, byte r, byte a)
            {
                var buf = new byte[8 * 8 * 4];
                for (int i = 0; i < buf.Length; i += 4) { buf[i] = b; buf[i + 1] = g; buf[i + 2] = r; buf[i + 3] = a; }
                return new ShotBits(buf, 8, 8);
            }

            static ShotWindowInfo MakeWindow(ShotBits clean, bool layered) => new()
            {
                X = 10, Y = 10, W = 8, H = 8, RawX = 10, RawY = 10, RawW = 8, RawH = 8,
                Class = "TestLayered", Title = "测试分层窗口", Layered = layered, Clean = clean,
            };

            static ShotFrame MakeFrame(ShotWindowInfo w, byte[] raw) => new()
            {
                Bounds = new ShotRect(0, 0, 200, 100), Bits = new ShotBits(raw, 200, 100),
                Windows = new List<ShotWindowInfo> { w },
            };

            var sel = new ShotRect(0, 0, 200, 100);

            // 1) 不透明分层窗口：窗口位图 8x8 远小于选区，目标下标会超出源位图长度
            try
            {
                var (bits, report) = ShotCompositor.Composite(MakeFrame(MakeWindow(MakeClean(50, 100, 200, 255), true), raw), sel);
                int i = (10 * 200 + 10) * 4;
                Check(bits.Pixels[i] == 50 && bits.Pixels[i + 1] == 100 && bits.Pixels[i + 2] == 200 && bits.Pixels[i + 3] == 255,
                    $"分层窗口不透明像素按源坐标叠入（得到 {bits.Pixels[i]},{bits.Pixels[i + 1]},{bits.Pixels[i + 2]}）");
                int o = (9 * 200 + 9) * 4;
                Check(bits.Pixels[o] == 10 && bits.Pixels[o + 1] == 20 && bits.Pixels[o + 2] == 30, "窗口外区域保持冻结帧原图");
                Check(report.CleanWindows == 1 && report.KeptRaw.Count == 0, "分层窗口计入干净合成");
            }
            catch (Exception ex)
            {
                Check(false, "分层窗口不透明像素合成抛异常：" + ex.GetType().Name + "：" + ex.Message);
            }

            // 2) 半透明分层窗口：按 alpha 与底图混合
            try
            {
                var (bits, _) = ShotCompositor.Composite(MakeFrame(MakeWindow(MakeClean(50, 100, 200, 128), true), raw), sel);
                int i = (10 * 200 + 10) * 4;
                int expB = (50 * 128 + 10 * 127) / 255, expG = (100 * 128 + 20 * 127) / 255, expR = (200 * 128 + 30 * 127) / 255;
                Check(Math.Abs(bits.Pixels[i] - expB) <= 1 && Math.Abs(bits.Pixels[i + 1] - expG) <= 1 && Math.Abs(bits.Pixels[i + 2] - expR) <= 1,
                    $"半透明像素按 alpha 混合（得到 {bits.Pixels[i]},{bits.Pixels[i + 1]},{bits.Pixels[i + 2]}，期望 {expB},{expG},{expR}）");
            }
            catch (Exception ex)
            {
                Check(false, "半透明像素合成抛异常：" + ex.GetType().Name + "：" + ex.Message);
            }

            // 3) 全透明像素跳过，底图不变
            try
            {
                var (bits, _) = ShotCompositor.Composite(MakeFrame(MakeWindow(MakeClean(50, 100, 200, 0), true), raw), sel);
                int i = (10 * 200 + 10) * 4;
                Check(bits.Pixels[i] == 10 && bits.Pixels[i + 1] == 20 && bits.Pixels[i + 2] == 30, "全透明像素不改变底图");
            }
            catch (Exception ex)
            {
                Check(false, "全透明像素合成抛异常：" + ex.GetType().Name + "：" + ex.Message);
            }

            // 4) 非分层窗口走整块拷贝
            try
            {
                var (bits, _) = ShotCompositor.Composite(MakeFrame(MakeWindow(MakeClean(1, 2, 3, 255), false), raw), sel);
                int i = (10 * 200 + 10) * 4;
                Check(bits.Pixels[i] == 1 && bits.Pixels[i + 1] == 2 && bits.Pixels[i + 2] == 3, "非分层窗口整块覆盖（不做 alpha 混合）");
            }
            catch (Exception ex)
            {
                Check(false, "非分层窗口合成抛异常：" + ex.GetType().Name + "：" + ex.Message);
            }

            // 5) 钉图压在普通窗口之上：钉图按冻结帧原图盖回，不能被下面窗口的干净图抹掉
            try
            {
                static ShotBits SolidBits(int w, int h, byte b, byte g, byte r)
                {
                    var buf = new byte[w * h * 4];
                    for (int i = 0; i < buf.Length; i += 4) { buf[i] = b; buf[i + 1] = g; buf[i + 2] = r; buf[i + 3] = 255; }
                    return new ShotBits(buf, w, h);
                }
                var frameRaw = new byte[200 * 100 * 4];
                for (int i = 0; i < frameRaw.Length; i += 4) { frameRaw[i] = 10; frameRaw[i + 1] = 20; frameRaw[i + 2] = 30; frameRaw[i + 3] = 255; }
                // 冻结帧里钉图区域 (40,20) 60x40 是钉图颜色
                for (int y = 20; y < 60; y++)
                    for (int x = 40; x < 100; x++)
                    {
                        int i = (y * 200 + x) * 4;
                        frameRaw[i] = 0x30; frameRaw[i + 1] = 0x60; frameRaw[i + 2] = 0x90; frameRaw[i + 3] = 255;
                    }
                var under = new ShotWindowInfo
                {
                    X = 0, Y = 0, W = 200, H = 100, RawX = 0, RawY = 0, RawW = 200, RawH = 100,
                    Class = "Under", Title = "底层窗口", Clean = SolidBits(200, 100, 1, 2, 3),
                };
                var pin = new ShotWindowInfo
                {
                    X = 40, Y = 20, W = 60, H = 40, RawX = 40, RawY = 20, RawW = 60, RawH = 40,
                    Class = "Pin", Title = "截图钉图", Reject = "钉图",
                };
                var frame = new ShotFrame
                {
                    Bounds = new ShotRect(0, 0, 200, 100), Bits = new ShotBits(frameRaw, 200, 100),
                    Windows = new List<ShotWindowInfo> { pin, under }, // z 序自上而下：钉图在上
                };
                var (bits, rep) = ShotCompositor.Composite(frame, sel);
                int pinI = (30 * 200 + 50) * 4;
                Check(bits.Pixels[pinI] == 0x30 && bits.Pixels[pinI + 1] == 0x60 && bits.Pixels[pinI + 2] == 0x90,
                    "钉图区域保留冻结帧原图（不被下层窗口干净图抹掉）");
                int underI = (5 * 200 + 5) * 4;
                Check(bits.Pixels[underI] == 1 && bits.Pixels[underI + 1] == 2 && bits.Pixels[underI + 2] == 3,
                    "钉图外区域仍由下层窗口干净图覆盖");
                Check(rep.CleanWindows == 1 && rep.KeptRaw.Exists(k => k.Contains("钉图")),
                    "合成报告把钉图记为保留原图");
            }
            catch (Exception ex)
            {
                Check(false, "钉图叠在普通窗口上的合成抛异常：" + ex.GetType().Name + "：" + ex.Message);
            }

            log.AppendLine($"合成器单元检查：{checks} 项，失败 {failures} 项");
            return failures;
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
