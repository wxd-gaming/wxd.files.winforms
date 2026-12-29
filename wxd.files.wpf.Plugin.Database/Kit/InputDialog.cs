using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace wxd.files.wpf
{
    /// <summary>
    /// 单行文本输入对话框，对应 WinForms 里"新建其他文件"等需要手输名称的场景。
    /// 回车确认、Esc 取消；确定返回非空文本，取消返回 null。
    /// </summary>
    public sealed class InputDialog : Window
    {
        private readonly TextBox _edit;
        private readonly bool _allowEmpty;

        public string ResultText { get; private set; } = "";

        public InputDialog(Window? owner, string title, string prompt, string initial = "", bool allowEmpty = false)
        {
            _allowEmpty = allowEmpty;
            Owner = owner;
            Title = title;
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            SetResourceReference(StyleProperty, "TkWindow");

            var root = new StackPanel { Margin = new Thickness(14) };

            var hint = new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            root.Children.Add(hint);

            _edit = new TextBox
            {
                Style = (Style)FindResource("TkInput"),
                MinWidth = 320,
                Margin = new Thickness(0, 8, 0, 0),
                Text = initial
            };
            _edit.KeyDown += OnEditKeyDown;
            root.Children.Add(_edit);

            var bar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var cancel = new Button { Content = "取消", MinWidth = 76, IsCancel = true, Style = (Style)FindResource("TkGhostButton") };
            cancel.Click += (_, _) => Close();
            var ok = new Button { Content = "确定", MinWidth = 76, Margin = new Thickness(8, 0, 0, 0), IsDefault = true, Style = (Style)FindResource("TkButton") };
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
            var text = _edit.Text.Trim();
            if (text.Length == 0 && !_allowEmpty) { _edit.Focus(); return; }
            ResultText = text;
            DialogResult = true;
        }

        public static string? Prompt(Window? owner, string title, string prompt, string initial = "", bool allowEmpty = false)
        {
            var dlg = new InputDialog(owner, title, prompt, initial, allowEmpty);
            return dlg.ShowDialog() == true ? dlg.ResultText : null;
        }
    }
}
