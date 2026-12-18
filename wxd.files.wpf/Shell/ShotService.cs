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

        public static void Start(Window? host)
        {
            if (_busy) return;
            _busy = true;
            ShotFrame? frame = null;
            try
            {
                var (x, y, w, h) = ShotNative.VirtualBounds();
                if (w <= 0 || h <= 0) { Fail("取不到屏幕范围"); return; }
                var bits = ShotNative.GrabScreen(x, y, w, h);
                if (bits == null) { Fail("屏幕抓取失败（BitBlt 返回空）"); return; }

                HashSet<IntPtr> own;
                lock (OwnHwnds) own = new HashSet<IntPtr>(OwnHwnds);
                frame = new ShotFrame
                {
                    Bounds = new ShotRect(x, y, w, h),
                    Bits = bits,
                    Windows = ShotNative.EnumerateWindows(x, y, w, h, own),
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
                        new ShotEditorWindow(crop, report).Show();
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
