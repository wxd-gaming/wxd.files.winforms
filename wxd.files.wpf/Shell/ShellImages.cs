using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace wxd.files.wpf
{
    /// <summary>
    /// Shell 图标 / 缩略图取图（对齐 WinForms FileBrowserPanel 的 InitImageList / GetFileIconKey / TryGetShellThumbnail）。
    /// 关键点：小图标按「扩展名 + SHGFI_USEFILEATTRIBUTES」取，避免逐文件锁定；结果按 key 缓存，切目录不重复取。
    /// WinForms 用 ImageList，WPF 无对应物，改成 ImageSource 字典，Details 用 16px、大图标/平铺用 48px（图片走缩略图）。
    /// </summary>
    internal static class ShellImages
    {
        private const uint SHGFI_ICON = 0x100;
        private const uint SHGFI_SMALLICON = 0x1;
        private const uint SHGFI_LARGEICON = 0x0;
        private const uint SHGFI_USEFILEATTRIBUTES = 0x10;
        private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;

        // 多窗格并发加载会同时进这里，字典必须串行；取图失败时回退但不污染缓存（否则 "folder" 被写进文件图标，之后整片目录变白纸）。
        private static readonly object _sync = new();
        private static readonly Dictionary<string, ImageSource> _small = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, ImageSource> _large = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, ImageSource?> _thumb = new(StringComparer.OrdinalIgnoreCase);
        private const int ThumbSize = 48;

        private static readonly HashSet<string> _imageExt = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tiff", ".tif", ".webp", ".ico", ".wdp"
        };

        public static bool IsImage(string path)
        {
            var ext = Path.GetExtension(path);
            return !string.IsNullOrEmpty(ext) && _imageExt.Contains(ext);
        }

        private static string KeyOf(string path, bool isDir)
            => isDir ? "folder" : (Path.GetExtension(path) ?? "").ToLowerInvariant();

        /// <summary>小图标（16px）：目录走 folder key，文件按扩展名 key。取不到回退到系统默认文件图标。</summary>
        public static ImageSource? Small(string path, bool isDir)
        {
            var key = KeyOf(path, isDir);
            lock (_sync)
            {
                if (_small.TryGetValue(key, out var hit)) return hit;
                var got = isDir ? ExtractFolder(small: true) : ExtractByExt(key, small: true);
                if (got == null) return ExtractByExt(".txt", small: true); // 失败不缓存，下次重试
                _small[key] = got;
                return got;
            }
        }

        /// <summary>大图标（48px）；图片文件优先返回缩略图（对齐 WinForms LargeIcon/Tile 的 thumb key 逻辑）。</summary>
        public static ImageSource? Large(string path, bool isDir)
        {
            if (!isDir && IsImage(path))
            {
                lock (_sync) { if (_thumb.TryGetValue(path, out var ct) && ct != null) return ct; }
                var t = Thumbnail(path, ThumbSize); // 缩略图较慢，放到锁外，避免阻塞其他窗格取图标
                if (t != null) { lock (_sync) { _thumb[path] = t; } return t; }
            }
            var key = KeyOf(path, isDir);
            lock (_sync)
            {
                if (_large.TryGetValue(key, out var hit)) return hit;
                var got = isDir ? ExtractFolder(small: false) : ExtractByExt(key, small: false);
                if (got == null) return ExtractByExt(".txt", small: false);
                _large[key] = got;
                return got;
            }
        }

        private static ImageSource? ExtractByExt(string ext, bool small)
        {
            if (string.IsNullOrEmpty(ext)) ext = ".txt";
            return Extract(ext, false, small);
        }

        private static ImageSource? ExtractFolder(bool small) => Extract("C:\\Windows", true, small);

        private static ImageSource? Extract(string path, bool dir, bool small)
        {
            var shfi = default(SHFILEINFO);
            uint flags = SHGFI_ICON | SHGFI_USEFILEATTRIBUTES | (small ? SHGFI_SMALLICON : SHGFI_LARGEICON);
            SHGetFileInfo(dir ? @"C:\Windows" : path, dir ? FILE_ATTRIBUTE_DIRECTORY : 0,
                out shfi, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
            if (shfi.hIcon == IntPtr.Zero) return null;
            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(shfi.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            catch { return null; }
            finally { DestroyIcon(shfi.hIcon); }
        }

        // ---- 缩略图（IShellItemImageFactory）----
        private static ImageSource? Thumbnail(string path, int size)
        {
            try
            {
                Guid iid = typeof(IShellItemImageFactory).GUID;
                int hr = SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out IntPtr ppv);
                if (hr != 0 || ppv == IntPtr.Zero) return null;
                try
                {
                    var factory = (IShellItemImageFactory)Marshal.GetObjectForIUnknown(ppv);
                    var sz = new shellSize { cx = size, cy = size };
                    IntPtr hb = factory.GetImage(ref sz, 0x08 | 0x01);
                    if (hb == IntPtr.Zero) return null;
                    try
                    {
                        var src = Imaging.CreateBitmapSourceFromHBitmap(hb, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                        return src;
                    }
                    finally { DeleteObject(hb); }
                }
                finally { Marshal.Release(ppv); }
            }
            catch { return null; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct shellSize { public int cx, cy; }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig]
            IntPtr GetImage(ref shellSize size, int flags);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath, IntPtr pbc, ref Guid riid, out IntPtr ppv);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes,
            out SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }
    }
}
