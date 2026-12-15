using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace wxd.files.wpf
{
    /// <summary>命令按钮颜色解析/格式化（对齐 WinForms ColorTranslator.FromHtml/ToHtml 的使用口径）。</summary>
    internal static class CommandColorUtil
    {
        public const string DefaultHex = "#7B1FA2";

        public static Color Parse(string? text, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(text)) return fallback;
            var s = text!.Trim();
            try
            {
                if (s.StartsWith("#"))
                {
                    var hex = s.Substring(1);
                    if (hex.Length == 3)
                        hex = new string(new[] { hex[0], hex[0], hex[1], hex[1], hex[2], hex[2] });
                    if (hex.Length == 6 &&
                        byte.TryParse(hex.Substring(0, 2), System.Globalization.NumberStyles.HexNumber, null, out var r) &&
                        byte.TryParse(hex.Substring(2, 2), System.Globalization.NumberStyles.HexNumber, null, out var g) &&
                        byte.TryParse(hex.Substring(4, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
                        return Color.FromRgb(r, g, b);
                }
                if (ColorConverter.ConvertFromString(s) is Color c) return c;
            }
            catch { }
            return fallback;
        }

        public static string ToHtml(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

        public static SolidColorBrush BrushOf(string? text, Color fallback)
        {
            var brush = new SolidColorBrush(Parse(text, fallback));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>系统取色对话框（comdlg32 ChooseColor），对应 WinForms ColorDialog。</summary>
    internal static class NativeColorPicker
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct CHOOSECOLOR
        {
            public int lStructSize;
            public IntPtr hwndOwner;
            public IntPtr hInstance;
            public uint rgbResult;
            public IntPtr lpCustColors;
            public uint Flags;
            public IntPtr lCustData;
            public IntPtr lpfnHook;
            public IntPtr lpTemplateName;
        }

        private const uint CC_RGBINIT = 0x00000001;
        private const uint CC_FULLOPEN = 0x00000002;

        [DllImport("comdlg32.dll", SetLastError = true)]
        private static extern bool ChooseColor([In, Out] ref CHOOSECOLOR cc);

        private static readonly uint[] CustomColors = new uint[16];

        static NativeColorPicker()
        {
            for (int i = 0; i < CustomColors.Length; i++) CustomColors[i] = 0x00FFFFFF;
        }

        public static bool Pick(Window owner, Color initial, out Color chosen)
        {
            chosen = initial;
            int bytes = CustomColors.Length * sizeof(uint);
            IntPtr colorsPtr = Marshal.AllocHGlobal(bytes);
            try
            {
                for (int i = 0; i < CustomColors.Length; i++)
                    Marshal.WriteInt32(colorsPtr, i * sizeof(uint), unchecked((int)CustomColors[i]));
                uint rgb = (uint)(initial.R | (initial.G << 8) | (initial.B << 16));
                var cc = new CHOOSECOLOR
                {
                    lStructSize = Marshal.SizeOf<CHOOSECOLOR>(),
                    hwndOwner = owner != null ? new WindowInteropHelper(owner).Handle : IntPtr.Zero,
                    rgbResult = rgb,
                    lpCustColors = colorsPtr,
                    Flags = CC_RGBINIT | CC_FULLOPEN
                };
                if (!ChooseColor(ref cc)) return false;
                for (int i = 0; i < CustomColors.Length; i++)
                    CustomColors[i] = unchecked((uint)Marshal.ReadInt32(colorsPtr, i * sizeof(uint)));
                uint result = cc.rgbResult;
                chosen = Color.FromRgb((byte)(result & 0xFF), (byte)((result >> 8) & 0xFF), (byte)((result >> 16) & 0xFF));
                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(colorsPtr);
            }
        }
    }
}
