using System;
using System.Collections.Generic;
using System.Windows;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 截屏流程：冻结一帧 → 框选 → 按窗口干净合成 → 交给编辑器。
    /// 遮罩/编辑窗的 HWND 登记在这里，窗口枚举据此排除自己，避免把上一帧冻进新截图。
    /// </summary>
    internal static class ShotService
    {
        private static readonly HashSet<IntPtr> OwnHwnds = new();
        private static bool _busy;

        public static void RegisterOwnHwnd(IntPtr hwnd)
        {
            lock (OwnHwnds) OwnHwnds.Add(hwnd);
        }

        public static void UnregisterOwnHwnd(IntPtr hwnd)
        {
            lock (OwnHwnds) OwnHwnds.Remove(hwnd);
        }

        internal static bool IsOwnHwnd(IntPtr hwnd)
        {
            lock (OwnHwnds) return OwnHwnds.Contains(hwnd);
        }

        public static void Start(Window? host)
        {
            if (_busy) return;
            _busy = true;
            ShotFrame? frame = null;
            try
            {
                // 钉在桌面上的截图是本次要截进去的内容，但它们悬停时才出现的编辑/关闭按钮不能进画面
                ShotPinManager.PrepareCapture();

                var (x, y, w, h) = ShotNative.VirtualBounds();
                if (w <= 0 || h <= 0) { Fail("取不到屏幕范围"); return; }

                // 顺序要紧：先枚举窗口，再抓屏，最后抓干净图。
                // 枚举在前 → 窗口清单是原始帧的"安全超集"：飘字若在枚举后消失，它仍留在清单里，
                // 干净图抓不到就退回冻结帧原图（用户看到的那一帧）；若先抓屏后枚举，飘字只存在于
                // 原始帧里、不在清单中，合成时会被下层窗口的干净图覆盖掉。
                HashSet<IntPtr> own;
                lock (OwnHwnds) own = new HashSet<IntPtr>(OwnHwnds);
                var windows = ShotNative.EnumerateWindows(x, y, w, h, own);

                var bits = ShotNative.GrabScreen(x, y, w, h);
                if (bits == null) { Fail("屏幕抓取失败（BitBlt 返回空）"); return; }

                // 干净位图必须在遮罩弹出前一次抓完：遮罩一 Activate() 菜单/提示就销毁，
                // 而合成发生在框选确认之后（T1），那时视频已播到下一帧、飘字已消失。
                // 全部前置到 T0，合成阶段才是纯函数，结果才和遮罩里看到的冻结帧一致。
                ShotNative.SnapshotClean(windows);

                frame = new ShotFrame
                {
                    Bounds = new ShotRect(x, y, w, h),
                    Bits = bits,
                    Windows = windows,
                };
            }
            catch (Exception ex)
            {
                FatalLog.Log(ex, "截屏冻结帧");
                Fail("截屏初始化失败：" + Toast.Shorten(ex.Message));
                return;
            }

            try
            {
                var overlay = new ShotOverlayWindow(frame, frame.Windows);
                overlay.Closed += (_, _) =>
                {
                    _busy = false;
                    var sel = overlay.Result;
                    if (sel == null) return;
                    try
                    {
                        var (crop, report) = ShotCompositor.Composite(frame, sel.Value);
                        new ShotEditorWindow(crop, report, sel.Value).Show();
                    }
                    catch (Exception ex)
                    {
                        FatalLog.Log(ex, "截屏合成");
                        Fail("合成失败：" + Toast.Shorten(ex.Message));
                    }
                };
                overlay.Show();
                overlay.Activate();
            }
            catch (Exception ex)
            {
                _busy = false;
                FatalLog.Log(ex, "截屏遮罩");
                Fail("打开框选遮罩失败：" + Toast.Shorten(ex.Message));
            }

            void Fail(string msg)
            {
                _busy = false;
                Toast.ShowToast(msg, ToastKind.Error, 4000);
            }
        }
    }
}
