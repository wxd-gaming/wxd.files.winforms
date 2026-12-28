using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace wxd.files.wpf
{
    /// <summary>
    /// 行号跳转输入框，对应 WinForms 的 LineNumberJumpDialog。
    /// 输入的是行号区显示的源文件物理行号，回车跳转、Esc 取消。
    /// </summary>
    public sealed class JumpDialog : Window
    {
        private readonly TextBox _edit;
        private readonly TextBlock _hint;
        private readonly int _maxLine;

        /// <summary>确认后的行号；取消时为 -1。</summary>
        public long LineNumber { get; private set; } = -1;

        public JumpDialog(Window? owner, int maxLine, long initialLine = 1)
        {
            _maxLine = maxLine;
            Owner = owner;
            Title = "跳转到行号";
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            SetResourceReference(StyleProperty, "TkWindow");

            var root = new StackPanel { Margin = new Thickness(14) };

            _hint = new TextBlock { Text = $"有效行号：1–{maxLine}" };
            _hint.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            root.Children.Add(_hint);

            _edit = new TextBox
            {
                Style = (Style)FindResource("TkInput"),
                MinWidth = 240,
                Margin = new Thickness(0, 8, 0, 0),
                Text = initialLine.ToString(CultureInfo.CurrentCulture)
            };
            _edit.KeyDown += OnEditKeyDown;
            root.Children.Add(_edit);

            var bar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var cancel = new Button
            {
                Content = "取消",
                MinWidth = 76,
                IsCancel = true,
                Style = (Style)FindResource("TkGhostButton")
            };
            cancel.Click += (_, _) => Close();
            var ok = new Button
            {
                Content = "跳转",
                MinWidth = 76,
                Margin = new Thickness(8, 0, 0, 0),
                IsDefault = true,
                Style = (Style)FindResource("TkButton")
            };
            ok.Click += (_, _) => Submit();
            bar.Children.Add(cancel);
            bar.Children.Add(ok);
            root.Children.Add(bar);

            Content = root;
            Loaded += (_, _) => { _edit.Focus(); _edit.SelectAll(); };
        }

        private void OnEditKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Submit();
        }

        private void Submit()
        {
            if (!long.TryParse(_edit.Text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out long line)
                || line < 1 || line > _maxLine)
            {
                _hint.Text = $"请填 1–{_maxLine} 之间的整数行号";
                _hint.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
                _edit.Focus();
                _edit.SelectAll();
                return;
            }
            LineNumber = line;
            DialogResult = true;
        }
    }
}
