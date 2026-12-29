using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 主题化提示框：对应 WinForms 的 AlertForm。
    /// 颜色/字体全取主题资源，所以切皮肤时不需要额外刷色；
    /// 异常详情用等宽只读框 + 复制按钮，方便直接贴给用户反馈。
    /// </summary>
    internal static class Alert
    {
        public static MessageBoxResult Show(Window? owner, string message, string title = "提示")
            => ShowCore(owner, message, title, null, MessageBoxButtons.OK);

        public static MessageBoxResult ShowError(Window? owner, string message, string title = "错误", Exception? exception = null)
            => ShowCore(owner, message, title, exception, MessageBoxButtons.OK);

        public static MessageBoxResult ShowException(Window? owner, Exception ex, string title = "异常")
            => ShowCore(owner, ex.Message, title, ex, MessageBoxButtons.OK);

        public static MessageBoxResult ShowConfirm(Window? owner, string message, string title = "确认")
            => ShowCore(owner, message, title, null, MessageBoxButtons.YesNo);

        /// <summary>三按钮确认（对齐 WinForms AlertForm.ShowConfirmThreeButton）：左→右 继续编辑/放弃/保存，主操作在最右。</summary>
        public static MessageBoxResult ShowConfirmThreeButton(Window? owner, string message, string title,
            string yesText = "确定", string noText = "取消", string cancelText = "继续编辑")
            => ShowCore(owner, message, title, null, MessageBoxButtons.Three, (yesText, noText, cancelText));

        private enum MessageBoxButtons { OK, YesNo, Three }

        private static MessageBoxResult ShowCore(Window? owner, string message, string title, Exception? ex, MessageBoxButtons buttons,
            (string yes, string no, string cancel) threeTexts = default)
        {
            var dlg = new Window
            {
                Title = title,
                Owner = owner ?? GetActiveWindowSafe(),
                SizeToContent = SizeToContent.WidthAndHeight,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                MinWidth = 380,
                MaxWidth = 720,
                Background = (Brush)Application.Current.Resources["Tk.Window"],
                Foreground = (Brush)Application.Current.Resources["Tk.Text"],
                FontFamily = Theme.Ui,
                FontSize = Theme.BodySize,
                WindowStyle = WindowStyle.SingleBorderWindow
            };

            var stack = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
            var messageTb = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            };
            messageTb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            stack.Children.Add(messageTb);

            if (ex != null)
            {
                var detail = new TextBox
                {
                    Text = ex.ToString(),
                    IsReadOnly = true,
                    TextWrapping = TextWrapping.NoWrap,
                    MaxHeight = 240,
                    Margin = new Thickness(0, 0, 0, 10),
                    Style = (Style)Application.Current.Resources["TkInput"]
                };
                detail.SetResourceReference(Control.FontFamilyProperty, "Tk.FontCode");
                detail.SetResourceReference(Control.FontSizeProperty, "Tk.FontSizeCode");
                stack.Children.Add(detail);
            }

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            MessageBoxResult result = MessageBoxResult.None;

            Button Make(string text, MessageBoxValue value, string styleKey)
            {
                var b = new Button
                {
                    Content = text,
                    MinWidth = 84,
                    Margin = new Thickness(8, 0, 0, 0),
                    Style = (Style)Application.Current.Resources[styleKey]
                };
                b.Click += (_, _) => { result = (MessageBoxResult)value; dlg.Close(); };
                return b;
            }

            // 异常场景多一个复制按钮，避免用户手抄堆栈
            if (ex != null)
            {
                var copy = new Button
                {
                    Content = "复制详情",
                    MinWidth = 84,
                    Margin = new Thickness(0, 0, 8, 0),
                    Style = (Style)Application.Current.Resources["TkGhostButton"],
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                copy.Click += (_, _) =>
                {
                    try { Clipboard.SetText(ex.ToString()); } catch { }
                };
                row.Children.Add(copy);
            }

            if (buttons == MessageBoxButtons.Three)
            {
                row.Children.Add(Make(threeTexts.cancel, MessageBoxValue.Cancel, "TkGhostButton"));
                row.Children.Add(Make(threeTexts.no, MessageBoxValue.No, "TkGhostButton"));
                row.Children.Add(Make(threeTexts.yes, MessageBoxValue.Yes, "TkButton"));
            }
            else if (buttons == MessageBoxButtons.YesNo)
            {
                row.Children.Add(Make("取消", MessageBoxValue.No, "TkGhostButton"));
                row.Children.Add(Make("确定", MessageBoxValue.Yes, "TkButton"));
            }
            else
            {
                row.Children.Add(Make("确定", MessageBoxValue.OK, "TkButton"));
            }
            stack.Children.Add(row);

            dlg.Content = stack;
            dlg.ShowDialog();
            return result;
        }

        // 枚举名和 MessageBoxResult 对齐，按钮回调里直接转
        private enum MessageBoxValue { OK = 1, Cancel = 2, Yes = 6, No = 7 }

        private static Window? GetActiveWindowSafe()
        {
            foreach (Window w in System.Windows.Application.Current.Windows)
                if (w.IsActive) return w;
            return System.Windows.Application.Current.MainWindow;
        }
    }
}
