using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace wxd.files.wpf
{
    /// <summary>
    /// 调用 Windows 系统原生右键菜单（COM IContextMenu/2/3 + TrackPopupMenuEx）。
    /// 对应 WinForms 的 WindowsShellContextMenu：菜单项、图标、SVN/Git 等 shell 扩展都来自系统。
    /// WPF 差异：用 HwndSource.AddHook 转发菜单消息（替代 WinForms 的 NativeWindow 子类化），
    /// 并修正了 ICaddMenu 的 vtable 顺序（QueryInterface 由 IUnknown 槽隐式提供，不再手写）。
    /// </summary>
    internal static class ShellContextMenu
    {
        private static readonly Guid IID_IShellFolder = new("000214E6-0000-0000-C000-000000000046");
        private static readonly Guid IID_IContextMenu = new("000214E4-0000-0000-C000-000000000046");

        private const int CMF_NORMAL = 0x00000000;
        private const int TPM_RETURNCMD = 0x0100;
        private const int TPM_RIGHTBUTTON = 0x0002;
        private const int WM_INITMENUPOPUP = 0x0117;
        private const int WM_DRAWITEM = 0x002B;
        private const int WM_MEASUREITEM = 0x002C;
        private const int WM_MENUCHAR = 0x0120;
        private const int SW_SHOWNORMAL = 1;

        public static void ShowAtCursor(Window? owner, string path)
        {
            var hwnd = owner == null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle;
            if (hwnd == IntPtr.Zero) return;
            if (!NativeMethods.GetCursorPos(out var pt)) return;
            Show(path, hwnd, pt.x, pt.y);
        }

        public static void Show(string path, IntPtr hwndOwner, int screenX, int screenY)
        {
            if (hwndOwner == IntPtr.Zero) return;
            bool isFile = File.Exists(path);
            bool isDir = Directory.Exists(path);
            if (!isFile && !isDir) return;

            IShellFolder? desktopFolder = null;
            IShellFolder? parentFolder = null;
            IContextMenu? contextMenu = null;
            IContextMenu2? contextMenu2 = null;
            IContextMenu3? contextMenu3 = null;
            IntPtr parentPidl = IntPtr.Zero;
            IntPtr childPidl = IntPtr.Zero;
            IntPtr hMenu = IntPtr.Zero;
            IntPtr cmPtr = IntPtr.Zero;

            try
            {
                if (NativeMethods.SHGetDesktopFolder(out IntPtr desktopPtr) != 0 || desktopPtr == IntPtr.Zero) return;
                desktopFolder = (IShellFolder)Marshal.GetObjectForIUnknown(desktopPtr);

                string? parentPath = Path.GetDirectoryName(path);
                string fileName = Path.GetFileName(path);

                if (string.IsNullOrEmpty(parentPath))
                {
                    parentFolder = desktopFolder;
                    if (isDir) fileName = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }
                else
                {
                    desktopFolder.ParseDisplayName(hwndOwner, IntPtr.Zero, parentPath, out _, out parentPidl, IntPtr.Zero);
                    if (parentPidl == IntPtr.Zero) return;
                    Guid iidShell = IID_IShellFolder;
                    desktopFolder.BindToObject(parentPidl, IntPtr.Zero, ref iidShell, out IntPtr parentPtr);
                    if (parentPtr == IntPtr.Zero) return;
                    parentFolder = (IShellFolder)Marshal.GetObjectForIUnknown(parentPtr);
                }

                parentFolder.ParseDisplayName(hwndOwner, IntPtr.Zero, fileName, out _, out childPidl, IntPtr.Zero);
                if (childPidl == IntPtr.Zero) return;

                IntPtr apidl = Marshal.AllocCoTaskMem(IntPtr.Size);
                try
                {
                    Marshal.WriteIntPtr(apidl, childPidl);
                    Guid iidCm = IID_IContextMenu;
                    parentFolder.GetUIObjectOf(hwndOwner, 1, apidl, ref iidCm, IntPtr.Zero, out cmPtr);
                }
                finally { Marshal.FreeCoTaskMem(apidl); }
                if (cmPtr == IntPtr.Zero) return;

                contextMenu = (IContextMenu)Marshal.GetObjectForIUnknown(cmPtr);
                // 同一 RCW 上直接 QI 出 IContextMenu3/2（避免手动 QueryInterface 的引用计数坑）
                contextMenu3 = contextMenu as IContextMenu3;
                if (contextMenu3 == null) contextMenu2 = contextMenu as IContextMenu2;

                hMenu = NativeMethods.CreatePopupMenu();
                if (hMenu == IntPtr.Zero) return;
                if (contextMenu.QueryContextMenu(hMenu, 0, 1, 0x7FFF, CMF_NORMAL) < 0) return;

                // 菜单打开期间，把消息转发给 IContextMenu2/3（owner 即 WPF 顶层窗口）。
                HwndSource? source = HwndSource.FromHwnd(hwndOwner);
                HwndSourceHook? hook = null;
                if (source != null && (contextMenu3 != null || contextMenu2 != null))
                {
                    hook = (IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                    {
                        if (msg == WM_INITMENUPOPUP || msg == WM_DRAWITEM || msg == WM_MEASUREITEM || msg == WM_MENUCHAR)
                        {
                            try
                            {
                                if (contextMenu3 != null)
                                {
                                    IntPtr result = IntPtr.Zero;
                                    if (contextMenu3.HandleMenuMsg2((uint)msg, wParam, lParam, ref result) == 0)
                                    { handled = true; return result; }
                                }
                                else if (contextMenu2 != null && contextMenu2.HandleMenuMsg((uint)msg, wParam, lParam) == 0)
                                    handled = true;
                            }
                            catch { }
                        }
                        return IntPtr.Zero;
                    };
                    source.AddHook(hook);
                }

                uint commandId;
                try
                {
                    commandId = NativeMethods.TrackPopupMenuEx(hMenu,
                        TPM_RETURNCMD | TPM_RIGHTBUTTON, screenX, screenY, hwndOwner, IntPtr.Zero);
                }
                finally
                {
                    if (source != null && hook != null) source.RemoveHook(hook);
                }

                if (commandId > 0)
                {
                    var invokeInfo = new CMINVOKECOMMANDINFOEX
                    {
                        cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
                        hwnd = hwndOwner,
                        lpVerb = (IntPtr)(commandId - 1),
                        nShow = SW_SHOWNORMAL
                    };
                    contextMenu.InvokeCommand(ref invokeInfo);
                }
            }
            catch { /* 原生菜单失败不致命，等同于 WinForms 仅记录 */ }
            finally
            {
                if (hMenu != IntPtr.Zero) NativeMethods.DestroyMenu(hMenu);
                if (contextMenu3 != null) Marshal.ReleaseComObject(contextMenu3);
                if (contextMenu2 != null) Marshal.ReleaseComObject(contextMenu2);
                if (contextMenu != null) Marshal.ReleaseComObject(contextMenu);
                if (parentFolder != null && !ReferenceEquals(parentFolder, desktopFolder)) Marshal.ReleaseComObject(parentFolder);
                if (desktopFolder != null) Marshal.ReleaseComObject(desktopFolder);
                if (parentPidl != IntPtr.Zero) Marshal.FreeCoTaskMem(parentPidl);
                if (childPidl != IntPtr.Zero) Marshal.FreeCoTaskMem(childPidl);
            }
        }

        private static class NativeMethods
        {
            [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
            public static extern int SHGetDesktopFolder(out IntPtr ppshf);

            [DllImport("user32.dll")]
            public static extern IntPtr CreatePopupMenu();

            [DllImport("user32.dll")]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool DestroyMenu(IntPtr hMenu);

            [DllImport("user32.dll")]
            public static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hWnd, IntPtr lptpm);

            [DllImport("user32.dll")]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool GetCursorPos(out POINT pt);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x; public int y; }

        [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu
        {
            [PreserveSig] int QueryContextMenu(IntPtr hMenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
            [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX lpici);
            [PreserveSig] int GetCommandString(uint idCmd, uint uType, IntPtr pReserved,
                [MarshalAs(UnmanagedType.LPStr)] out string pszName, uint cchMax);
        }

        [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu2
        {
            [PreserveSig] int QueryContextMenu(IntPtr hMenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
            [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX lpici);
            [PreserveSig] int GetCommandString(uint idCmd, uint uType, IntPtr pReserved,
                [MarshalAs(UnmanagedType.LPStr)] out string pszName, uint cchMax);
            [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
        }

        [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu3
        {
            [PreserveSig] int QueryContextMenu(IntPtr hMenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
            [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX lpici);
            [PreserveSig] int GetCommandString(uint idCmd, uint uType, IntPtr pReserved,
                [MarshalAs(UnmanagedType.LPStr)] out string pszName, uint cchMax);
            [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
            [PreserveSig] int HandleMenuMsg2(uint uMsg, IntPtr wParam, IntPtr lParam, ref IntPtr lpResult);
        }

        [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellFolder
        {
            void ParseDisplayName(IntPtr hwnd, IntPtr pbc,
                [MarshalAs(UnmanagedType.LPWStr)] string pszDisplayName,
                out uint pchEaten, out IntPtr ppidl, IntPtr pdwAttributes);
            void EnumObjects(IntPtr hwnd, uint grfFlags, out IntPtr enumIDList);
            void BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
            void BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
            void CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
            void CreateViewObject(IntPtr hwndOwner, ref Guid riid, out IntPtr ppv);
            void GetAttributesOf(uint cidl, IntPtr apidl, ref uint rgfInOut);
            void GetUIObjectOf(IntPtr hwndOwner, uint cidl, IntPtr apidl, ref Guid riid, IntPtr rgfReserved, out IntPtr ppv);
            void GetDisplayNameOf(IntPtr pidl, uint uFlags, out IntPtr pName);
            void SetNameOf(IntPtr hwnd, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string pszName, uint uFlags, out IntPtr ppidlOut);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CMINVOKECOMMANDINFOEX
        {
            public int cbSize;
            public int fMask;
            public IntPtr hwnd;
            public IntPtr lpVerb;
            [MarshalAs(UnmanagedType.LPStr)] public string? lpParameters;
            [MarshalAs(UnmanagedType.LPStr)] public string? lpDirectory;
            public int nShow;
            public int dwHotKey;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.LPStr)] public string? lpTitle;
            [MarshalAs(UnmanagedType.LPWStr)] public string? lpVerbW;
            [MarshalAs(UnmanagedType.LPWStr)] public string? lpParametersW;
            [MarshalAs(UnmanagedType.LPWStr)] public string? lpDirectoryW;
            [MarshalAs(UnmanagedType.LPWStr)] public string? lpTitleW;
            public POINT ptInvoke;
        }
    }
}
