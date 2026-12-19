using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>导出进度：显示当前正在处理的对象，可随时取消。</summary>
    internal sealed class DbDumpProgressWindow : Window
    {
        private readonly TextBlock _text = new();
        private readonly CancellationTokenSource _cts = new();

        public CancellationToken Token => _cts.Token;

        public DbDumpProgressWindow()
        {
            Title = "正在导出";
            Width = 380;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(StyleProperty, "TkWindow");
            AppBackground.AttachWindow(this);

            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
            _text.Text = "正在准备…";
            _text.TextWrapping = TextWrapping.Wrap;
            _text.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            _text.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _text.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            root.Children.Add(_text);

            var bar = new ProgressBar
            {
                IsIndeterminate = true,
                Height = 6,
                Margin = new Thickness(0, 10, 0, 0)
            };
            bar.SetResourceReference(ForegroundProperty, "Tk.Accent");
            root.Children.Add(bar);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var cancel = DialogUi.Btn("取消");
            cancel.MinWidth = 76;
            cancel.IsCancel = true;
            cancel.Click += (_, _) =>
            {
                _cts.Cancel();
                _text.Text = "正在取消…";
            };
            buttons.Children.Add(cancel);
            root.Children.Add(buttons);

            Content = root;
            Closed += (_, _) => _cts.Cancel();
        }

        /// <summary>导出在后台线程回调，这里切回 UI 线程更新文字。</summary>
        public void Report(string message)
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (IsLoaded) _text.Text = message;
                }));
            }
            catch
            {
                // 窗口已关闭时忽略
            }
        }

        public void CloseSafely()
        {
            try
            {
                if (!Dispatcher.CheckAccess())
                {
                    Dispatcher.BeginInvoke(new Action(CloseSafely));
                    return;
                }
                if (IsLoaded) Close();
            }
            catch
            {
                // 已关闭
            }
        }
    }
}
