using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>对话框通用小件：带占位符的输入框、描边/实心按钮（对齐 WinForms ThemeField / DialogButtonBar.Make）。</summary>
    internal static class DialogUi
    {
        /// <summary>按正文字体量文字宽度（WPF 独立进程沿用同一口径，避免按钮宽度算小裁字）。</summary>
        public static double MeasureText(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            try
            {
                var tf = new Typeface(Theme.Ui, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                var ft = new FormattedText(text, CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, tf, Theme.BodySize, Brushes.Black, 1.0);
                return Math.Ceiling(ft.WidthIncludingTrailingWhitespace);
            }
            catch { return 0; }
        }

        // TkButton 水平内边距 12×2 + 边框 2 + 字体渲染余量，避免按钮文字末尾被裁掉
        public static double FitWidth(string text, double minWidth = 52)
            => Math.Max(minWidth, MeasureText(text) + 30);

        public static (Grid Host, TextBox Edit) Field(string placeholder, double width = 0)
        {
            var edit = new TextBox { Style = (Style)Application.Current.Resources["TkInput"] };
            var ph = new TextBlock
            {
                Text = placeholder,
                IsHitTestVisible = false,
                Margin = new Thickness(7, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            ph.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            var host = new Grid();
            if (width > 0) host.Width = width;
            host.Children.Add(edit);
            host.Children.Add(ph);
            edit.TextChanged += (_, _) =>
                ph.Visibility = string.IsNullOrEmpty(edit.Text) ? Visibility.Visible : Visibility.Collapsed;
            return (host, edit);
        }

        public static Button Btn(string text, bool primary = false)
            => new()
            {
                Content = text,
                MinWidth = primary ? 76 : 0,
                Style = (Style)Application.Current.Resources[primary ? "TkButton" : "TkGhostButton"]
            };

        public static Border ChromeBar(UIElement child, bool top)
        {
            var bd = new Border
            {
                BorderThickness = top ? new Thickness(0, 0, 0, 1) : new Thickness(0, 1, 0, 0),
                Padding = new Thickness(8, 6, 8, 6),
                Child = child
            };
            bd.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            bd.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            return bd;
        }

        public static TextBlock Label(string text, bool muted = false)
        {
            var tb = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            tb.SetResourceReference(TextBlock.ForegroundProperty, muted ? "Tk.Muted" : "Tk.Text");
            return tb;
        }
    }
}