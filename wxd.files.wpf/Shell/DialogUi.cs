using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace wxd.files.wpf
{
    /// <summary>对话框通用小件：带占位符的输入框、描边/实心按钮（对齐 WinForms ThemeField / DialogButtonBar.Make）。</summary>
    internal static class DialogUi
    {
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