using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace wxd.files.wpf
{
    /// <summary>
    /// 截图钉桌面自检：命令行 <c>--shot-pin-selftest [输出目录]</c> 触发。
    /// 走一遍「编辑器点钉在桌面 → 无边框置顶钉图 → 悬停出编辑/关闭图标 → 抓屏能截到钉图（多张）→
    /// 编辑回来再钉更新 → 关闭丢弃」全流程，并用真实屏幕抓取验证后续截图确实包含钉图。
    /// </summary>
    internal static class ShotPinSelfTest
    {
        public static async Task<int> RunAsync(string? outDir)
        {
            outDir = string.IsNullOrWhiteSpace(outDir)
                ? Path.Combine(AppContext.BaseDirectory, ".wxd-work", "shot-pin-selftest")
                : outDir;
            Directory.CreateDirectory(outDir);
            var log = new StringBuilder();
            int checks = 0, failures = 0;
            void Check(bool ok, string what)
            {
                checks++;
                if (!ok) failures++;
                log.AppendLine((ok ? "  [通过] " : "  [失败] ") + what);
            }

            var (vl, vt, vw, vh) = ShotNative.VirtualBounds();
            log.AppendLine($"虚拟桌面 {vl},{vt} {vw}x{vh}");

            const byte B1 = 0x30, G1 = 0x60, R1 = 0x90;
            const byte B2 = 0x20, G2 = 0xC0, R2 = 0x50;
            var bits1 = Solid(300, 180, B1, G1, R1);
            var bits2 = Solid(200, 120, B2, G2, R2);
            var origin1 = new ShotRect(vl + 40, vt + 40, 300, 180);
            var origin2 = new ShotRect(vl + 380, vt + 40, 200, 120);

            ShotPinWindow? pin1 = null, pin2 = null;
            Window? underWin = null;
            try
            {
                // 1) 编辑器点「钉在桌面」→ 钉图出现
                var ed = new ShotEditorWindow(bits1, new ShotReport(), origin1);
                ed.Show();
                await PumpAsync(220);
                var pinBtn = FindButtonByContent(ed, "钉在桌面");
                Check(pinBtn != null, "编辑器工具条有「钉在桌面」按钮");
                if (pinBtn == null) return Finish(outDir, log, checks, failures);

                ed.LoadDemoShapes();
                Click(pinBtn);
                await PumpAsync(350);

                Check(!ed.IsVisible, "点「钉在桌面」后编辑器关闭");
                Check(ShotPinManager.Count == 1, $"钉图管理器登记 1 张（实际 {ShotPinManager.Count}）");
                pin1 = ShotPinManager.All.FirstOrDefault();
                if (pin1 == null) return Finish(outDir, log, checks, failures);

                Check(pin1.WindowStyle == WindowStyle.None, "钉图无边框（WindowStyle.None）");
                Check(pin1.Topmost && pin1.ShowInTaskbar, "钉图置顶显示且出现在任务栏（忘删的钉图能在任务栏看到）");
                Check(pin1.Title.StartsWith("截图钉图"), $"钉图有可识别的任务栏标题（{pin1.Title}）");
                Check(pin1.Shapes.Count == 6, $"钉图带上了编辑器的标注（{pin1.Shapes.Count} 条）");
                Check(pin1.ImageSource != null && pin1.ImageSource!.PixelWidth == 300 && pin1.ImageSource!.PixelHeight == 180,
                    $"钉图内容为导出后的 1:1 位图（{pin1.ImageSource?.PixelWidth}x{pin1.ImageSource?.PixelHeight}）");

                var hwnd1 = new WindowInteropHelper(pin1).Handle;
                Check(!ShotService.IsOwnHwnd(hwnd1) && ShotPinManager.IsPinnedHwnd(hwnd1),
                    "钉图不登记为自身排除窗口，而是登记为钉图（参与窗口枚举与 z 序合成）");
                var bounds = ShotNative.WindowBounds(hwnd1);
                Check(Math.Abs(bounds.X - origin1.X) <= 2 && Math.Abs(bounds.Y - origin1.Y) <= 2
                      && Math.Abs(bounds.W - origin1.W) <= 2 && Math.Abs(bounds.H - origin1.H) <= 2,
                    $"钉图出现在截图原位置且尺寸 1:1（{bounds.X},{bounds.Y} {bounds.W}x{bounds.H}，期望 {origin1.X},{origin1.Y} 300x180）");

                // 2) 悬停图标：默认隐藏，悬停浮出编辑/关闭两个按钮
                Check(!pin1.ChromeVisible, "鼠标未移入时悬停图标隐藏");
                pin1.ShowChrome();
                await PumpAsync(180);
                var editBtn = FindById(pin1, "shotPinEdit") as Button;
                var closeBtn = FindById(pin1, "shotPinClose") as Button;
                Check(pin1.ChromeVisible && editBtn != null && closeBtn != null,
                    "悬停后边缘浮出「编辑」「关闭」两个图标");
                SaveWindow(pin1, Path.Combine(outDir, "pin-hover.png"));

                // 3) 抓屏前自动收起悬停按钮，且钉图本身确实出现在真实屏幕抓取里
                ShotPinManager.PrepareCapture();
                await PumpAsync(160);
                Check(!pin1.ChromeVisible, "开始截图前自动收起悬停按钮");
                ShotNative.FlushComposition();
                await PumpAsync(180);

                var grab1 = ShotNative.GrabScreen(bounds.X, bounds.Y, bounds.W, bounds.H);
                Check(grab1 != null && PixelNear(grab1!, 6, 6, B1, G1, R1),
                    "真实屏幕抓取包含钉图内容（后续截图会截到它）");
                Check(grab1 != null && PixelNear(grab1!, bounds.W - 20, 18, B1, G1, R1),
                    "悬停按钮未被截进画面（右上角仍是钉图原色）");

                // 4) 多张钉图同时存在，都能被截到
                pin2 = new ShotPinWindow(bits2, new List<ShotShape>(), bits2.ToSource(), origin2);
                pin2.Show();
                await PumpAsync(300);
                Check(ShotPinManager.Count == 2, $"可同时钉多张截图（当前 {ShotPinManager.Count} 张）");
                Check(pin2.Title != pin1.Title, $"多张钉图任务栏标题互不相同（{pin1.Title} / {pin2.Title}）");
                var b2 = ShotNative.WindowBounds(new WindowInteropHelper(pin2).Handle);
                ShotNative.FlushComposition();
                await PumpAsync(160);
                var grab2 = ShotNative.GrabScreen(b2.X, b2.Y, b2.W, b2.H);
                Check(grab2 != null && PixelNear(grab2!, 10, 10, B2, G2, R2), "第二张钉图同样出现在屏幕抓取里");
                var grab1b = ShotNative.GrabScreen(bounds.X, bounds.Y, bounds.W, bounds.H);
                Check(grab1b != null && PixelNear(grab1b!, 6, 6, B1, G1, R1), "多张钉图并存时第一张仍在");

                // 4b) 真实二次截图合成：钉图下面压着一个普通窗口，合成结果必须仍保留钉图内容
                underWin = new Window
                {
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = 0, Top = 0, Width = 300, Height = 180,
                    Background = new SolidColorBrush(Color.FromRgb(0x00, 0xFF, 0x00)),
                };
                underWin.Show();
                await PumpAsync(220);
                var underHwnd = new WindowInteropHelper(underWin).Handle;
                ShotNative.SetPhysicalBounds(underHwnd, origin1.X, origin1.Y, origin1.W, origin1.H, topmost: false);
                await PumpAsync(280);
                ShotNative.FlushComposition();

                var (vx, vy, vw2, vh2) = ShotNative.VirtualBounds();
                var rawFull = ShotNative.GrabScreen(vx, vy, vw2, vh2);
                var wins = ShotNative.EnumerateWindows(vx, vy, vw2, vh2, new HashSet<IntPtr>());
                ShotNative.SnapshotClean(wins);
                var pinInfo = wins.FirstOrDefault(w => w.Hwnd == hwnd1);
                Check(pinInfo != null && pinInfo.Reject == "钉图" && !pinInfo.Strip,
                    "窗口枚举把钉图标记为「钉图」按冻结帧原图保留");
                var underInfo = wins.FirstOrDefault(w => w.Hwnd == underHwnd);
                Check(underInfo != null && underInfo.Clean != null, "钉图下面的普通窗口已抓到干净图（构成真实回归场景）");
                if (rawFull != null)
                {
                    var frame = new ShotFrame { Bounds = new ShotRect(vx, vy, vw2, vh2), Bits = rawFull, Windows = wins };
                    var (comp, _) = ShotCompositor.Composite(frame, origin1);
                    Check(PixelNear(comp, 6, 6, B1, G1, R1), "二次截图合成结果保留钉图内容（未被下层窗口干净图抹掉）");
                    Check(!PixelNear(comp, 6, 6, 0x00, 0xFF, 0x00), "合成结果不是下层窗口的绿色干净图");
                }
                else Check(false, "整屏抓取失败");

                // 5) 点编辑：钉图立即关闭并打开编辑器（带回原标注）；直接关闭编辑器则不再保留旧钉图
                Click(editBtn!);
                await PumpAsync(320);
                var editor = Application.Current.Windows.OfType<ShotEditorWindow>().FirstOrDefault(w => w.IsVisible);
                Check(editor != null, "点钉图上的「编辑」重新打开截图标注界面");
                Check(pin1 != null && !pin1.IsVisible && ShotPinManager.Count == 1 && !ShotPinManager.All.Contains(pin1),
                    $"点编辑时原钉图同时关闭（剩余 {ShotPinManager.Count} 张）");
                if (editor == null) return Finish(outDir, log, checks, failures);
                Check(editor.ShapeCount == 6, $"编辑器带回原有标注（{editor.ShapeCount} 条）");
                var closeEditor = FindButtonByContent(editor, "关闭");
                Check(closeEditor != null, "编辑器仍有「关闭」按钮");
                if (closeEditor != null) Click(closeEditor);
                await PumpAsync(300);
                Check(ShotPinManager.Count == 1 && !ShotPinManager.All.Contains(pin1!),
                    "编辑器直接关闭：原钉图已随编辑关闭，不再恢复");
                Check(pin2!.IsVisible, "关闭一张不影响其他钉图");

                // 6) 编辑另一张钉图后点「钉在桌面」→ 在原位置新钉一张，带最新标注
                pin2.ShowChrome();
                await PumpAsync(150);
                var editBtn2 = FindById(pin2, "shotPinEdit") as Button;
                Click(editBtn2!);
                await PumpAsync(320);
                Check(!pin2.IsVisible && ShotPinManager.Count == 0, "编辑第二张时它也同时关闭");
                var editor2 = Application.Current.Windows.OfType<ShotEditorWindow>().FirstOrDefault(w => w.IsVisible);
                Check(editor2 != null, "再次进入编辑界面");
                if (editor2 != null)
                {
                    Check(editor2.ShapeCount == 0, "从无标注的钉图进入编辑：编辑器标注为空");
                    editor2.LoadDemoShapes();
                    var pinBtn2 = FindButtonByContent(editor2, "钉在桌面");
                    Check(pinBtn2 != null, "编辑界面仍有「钉在桌面」按钮");
                    if (pinBtn2 != null) Click(pinBtn2);
                    await PumpAsync(350);
                    var pin3 = ShotPinManager.All.FirstOrDefault();
                    Check(pin3 != null && pin3.Shapes.Count == 6, $"编辑后钉在桌面：新钉图带最新标注（{pin3?.Shapes.Count} 条）");
                    Check(ShotPinManager.Count == 1, $"重新钉回只保留新钉图（当前 {ShotPinManager.Count} 张）");
                    if (pin3 != null)
                    {
                        var b3 = ShotNative.WindowBounds(new WindowInteropHelper(pin3).Handle);
                        Check(Math.Abs(b3.X - origin2.X) <= 2 && Math.Abs(b3.Y - origin2.Y) <= 2
                              && Math.Abs(b3.W - origin2.W) <= 2 && Math.Abs(b3.H - origin2.H) <= 2,
                            $"新钉图出现在原钉图位置（{b3.X},{b3.Y} {b3.W}x{b3.H}，期望 {origin2.X},{origin2.Y} {origin2.W}x{origin2.H}）");

                        pin3.ShowChrome();
                        await PumpAsync(150);
                        var closePin3 = FindById(pin3, "shotPinClose") as Button;
                        Check(closePin3 != null, "新钉图悬停有关闭图标");
                        if (closePin3 != null) Click(closePin3);
                        await PumpAsync(250);
                        Check(!pin3.IsVisible && ShotPinManager.Count == 0, "点钉图「关闭」直接丢弃该钉图");
                    }
                }
            }
            catch (Exception ex)
            {
                Check(false, "钉图自检异常：" + ex.GetType().Name + "：" + ex.Message);
            }
            finally
            {
                try { underWin?.Close(); } catch { }
                try { ShotPinManager.CloseAll(); } catch { }
                await PumpAsync(120);
                Check(ShotPinManager.Count == 0, "全部关闭后钉图清空");
            }

            return Finish(outDir, log, checks, failures);
        }

        private static int Finish(string outDir, StringBuilder log, int checks, int failures)
        {
            log.AppendLine($"钉图自检：检查 {checks} 项，失败 {failures} 项");
            string file = Path.Combine(outDir, "pin-report.txt");
            try { File.WriteAllText(file, log.ToString()); } catch { }
            Console.WriteLine(log.ToString());
            Console.WriteLine("报告: " + file);
            return failures == 0 ? 0 : 1;
        }

        private static ShotBits Solid(int w, int h, byte b, byte g, byte r)
        {
            var buf = new byte[w * h * 4];
            for (int i = 0; i < buf.Length; i += 4)
            {
                buf[i] = b; buf[i + 1] = g; buf[i + 2] = r; buf[i + 3] = 255;
            }
            return new ShotBits(buf, w, h);
        }

        private static bool PixelNear(ShotBits bits, int x, int y, byte b, byte g, byte r, int tol = 5)
        {
            if (x < 0 || y < 0 || x >= bits.Width || y >= bits.Height) return false;
            int i = y * bits.Stride + x * 4;
            return Math.Abs(bits.Pixels[i] - b) <= tol
                && Math.Abs(bits.Pixels[i + 1] - g) <= tol
                && Math.Abs(bits.Pixels[i + 2] - r) <= tol;
        }

        private static async Task PumpAsync(int ms = 120)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(ms);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Dispatcher.Yield(DispatcherPriority.Loaded);
        }

        private static void Click(Button button)
            => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, button));

        private static IEnumerable<T> FindVisuals<T>(DependencyObject root) where T : DependencyObject
        {
            var stack = new Stack<DependencyObject>();
            stack.Push(root);
            int guard = 0;
            while (stack.Count > 0 && guard++ < 50000)
            {
                DependencyObject cur = stack.Pop();
                if (cur is T t) yield return t;
                if (cur is not Visual) continue;
                int n = VisualTreeHelper.GetChildrenCount(cur);
                for (int i = n - 1; i >= 0; i--) stack.Push(VisualTreeHelper.GetChild(cur, i));
            }
        }

        private static FrameworkElement? FindById(DependencyObject root, string automationId)
        {
            foreach (FrameworkElement fe in FindVisuals<FrameworkElement>(root))
            {
                if (AutomationProperties.GetAutomationId(fe) == automationId) return fe;
            }
            return null;
        }

        private static Button? FindButtonByContent(DependencyObject root, string text)
        {
            foreach (Button b in FindVisuals<Button>(root))
                if (b.Content is string s && s == text) return b;
            return null;
        }

        private static void SaveWindow(Window win, string file)
        {
            try
            {
                win.UpdateLayout();
                int w = Math.Max(1, (int)Math.Ceiling(win.ActualWidth));
                int h = Math.Max(1, (int)Math.Ceiling(win.ActualHeight));
                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(win);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using var fs = new FileStream(file, FileMode.Create, FileAccess.Write);
                enc.Save(fs);
            }
            catch { }
        }
    }
}
