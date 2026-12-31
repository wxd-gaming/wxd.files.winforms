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
                Check(pin1.Topmost && !pin1.ShowInTaskbar, "钉图置顶显示且不进任务栏");
                Check(pin1.Shapes.Count == 6, $"钉图带上了编辑器的标注（{pin1.Shapes.Count} 条）");
                Check(pin1.ImageSource != null && pin1.ImageSource!.PixelWidth == 300 && pin1.ImageSource!.PixelHeight == 180,
                    $"钉图内容为导出后的 1:1 位图（{pin1.ImageSource?.PixelWidth}x{pin1.ImageSource?.PixelHeight}）");

                var hwnd1 = new WindowInteropHelper(pin1).Handle;
                Check(ShotService.IsOwnHwnd(hwnd1), "钉图窗口登记为自己的 HWND（后续截图窗口枚举会跳过、保留原始像素）");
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
                var b2 = ShotNative.WindowBounds(new WindowInteropHelper(pin2).Handle);
                ShotNative.FlushComposition();
                await PumpAsync(160);
                var grab2 = ShotNative.GrabScreen(b2.X, b2.Y, b2.W, b2.H);
                Check(grab2 != null && PixelNear(grab2!, 10, 10, B2, G2, R2), "第二张钉图同样出现在屏幕抓取里");
                var grab1b = ShotNative.GrabScreen(bounds.X, bounds.Y, bounds.W, bounds.H);
                Check(grab1b != null && PixelNear(grab1b!, 6, 6, B1, G1, R1), "多张钉图并存时第一张仍在");

                // 5) 点编辑回到编辑器；不点钉在桌面直接关闭 → 钉图原样恢复
                Click(editBtn!);
                await PumpAsync(320);
                var editor = Application.Current.Windows.OfType<ShotEditorWindow>().FirstOrDefault(w => w.IsVisible);
                Check(editor != null, "点钉图上的「编辑」重新打开截图标注界面");
                Check(pin1 != null && !pin1.IsVisible, "编辑期间原钉图暂时隐藏");
                if (editor == null) return Finish(outDir, log, checks, failures);
                Check(editor.ShapeCount == 6, $"编辑器带回原有标注（{editor.ShapeCount} 条）");
                var closeEditor = FindButtonByContent(editor, "关闭");
                Check(closeEditor != null, "编辑器仍有「关闭」按钮");
                if (closeEditor != null) Click(closeEditor);
                await PumpAsync(300);
                Check(pin1!.IsVisible && pin1.Shapes.Count == 6, "编辑器直接关闭：钉图原样放回，标注未被改动");

                // 6) 编辑后点「钉在桌面」→ 写回原钉图，不新增钉图
                pin1.ShowChrome();
                await PumpAsync(150);
                var editBtn2 = FindById(pin1, "shotPinEdit") as Button;
                Click(editBtn2!);
                await PumpAsync(320);
                var editor2 = Application.Current.Windows.OfType<ShotEditorWindow>().FirstOrDefault(w => w.IsVisible);
                Check(editor2 != null, "再次进入编辑界面");
                if (editor2 != null)
                {
                    editor2.LoadDemoShapes();
                    var pinBtn2 = FindButtonByContent(editor2, "钉在桌面");
                    Check(pinBtn2 != null, "编辑界面仍有「钉在桌面」按钮");
                    if (pinBtn2 != null) Click(pinBtn2);
                    await PumpAsync(320);
                    Check(pin1.IsVisible && pin1.Shapes.Count == 12, $"编辑后钉在桌面：原钉图内容更新（{pin1.Shapes.Count} 条标注）");
                    Check(ShotPinManager.Count == 2, $"写回原钉图不新增窗口（当前 {ShotPinManager.Count} 张）");
                }

                // 7) 点关闭直接丢弃
                pin2.ShowChrome();
                await PumpAsync(150);
                var closePin2 = FindById(pin2, "shotPinClose") as Button;
                Check(closePin2 != null, "第二张钉图悬停有关闭图标");
                if (closePin2 != null) Click(closePin2);
                await PumpAsync(250);
                Check(!pin2.IsVisible && ShotPinManager.Count == 1, "点钉图「关闭」直接丢弃该钉图");
                Check(pin1.IsVisible, "关闭一张不影响其他钉图");
            }
            catch (Exception ex)
            {
                Check(false, "钉图自检异常：" + ex.GetType().Name + "：" + ex.Message);
            }
            finally
            {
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
