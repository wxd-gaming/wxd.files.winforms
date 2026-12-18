using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>通用帮助信息展示窗体，配色跟随当前皮肤（对齐 WinForms HelpForm）。</summary>
    internal class HelpWindow : Window
    {
        private const int Edge = 10;
        private const int Gap = 6;
        private const int RowPad = 8;

        private static int RowH => Theme.P.ButtonHeight;
        private static int BarH => RowH + RowPad * 2;

        private readonly Border _topBar;
        private readonly Border _bar;
        private readonly Border _bodyBorder;
        private readonly TextBlock _lblTitle;
        private readonly RichTextBox _rtbContent;
        private readonly Canvas _barCanvas;
        private readonly Button _btnClose;

        protected RichTextBox ContentBox => _rtbContent;

        public HelpWindow(string title, string content)
        {
            Title = title;
            Width = 700;
            Height = 560;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(StyleProperty, "TkWindow");

            var root = new DockPanel { LastChildFill = true };

            // ==================== 页眉 ====================
            _topBar = new Border { BorderThickness = new Thickness(0, 0, 0, 1) };
            _topBar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            _topBar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            _lblTitle = new TextBlock
            {
                Text = title,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(Edge, 0, Edge, 0)
            };
            _lblTitle.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            _lblTitle.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            _lblTitle.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            _topBar.Child = _lblTitle;
            DockPanel.SetDock(_topBar, Dock.Top);
            root.Children.Add(_topBar);

            // ==================== 按钮条 ====================
            _bar = new Border { BorderThickness = new Thickness(0, 1, 0, 0) };
            _bar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            _bar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            _barCanvas = new Canvas();
            _btnClose = new Button { Content = "关闭", IsDefault = true, IsCancel = true };
            _btnClose.SetResourceReference(StyleProperty, "TkButton");
            _btnClose.Click += (_, _) => Close();
            _barCanvas.Children.Add(_btnClose);
            _bar.Child = _barCanvas;
            _bar.SizeChanged += (_, _) => LayoutBar();
            DockPanel.SetDock(_bar, Dock.Bottom);
            root.Children.Add(_bar);

            // ==================== 正文 ====================
            _rtbContent = new RichTextBox
            {
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                IsTabStop = false,
                Padding = new Thickness(4)
            };
            _rtbContent.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            _rtbContent.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            _rtbContent.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            _rtbContent.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            SetContent(content);

            _bodyBorder = new Border
            {
                BorderThickness = new Thickness(1),
                Margin = new Thickness(Edge + 6, Gap, Edge + 6, RowPad),
                Child = _rtbContent
            };
            _bodyBorder.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            _bodyBorder.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            root.Children.Add(_bodyBorder);

            Content = root;

            ApplyMetrics();
            Theme.Changed += OnThemeChanged;
            Loaded += (_, _) => OnWindowLoaded();
            Closed += (_, _) => Theme.Changed -= OnThemeChanged;
        }

        private void OnThemeChanged()
        {
            ApplyMetrics();
            LayoutBar();
        }

        private void ApplyMetrics()
        {
            _topBar.Height = BarH;
            _bar.Height = BarH;
        }

        private void LayoutBar()
        {
            double width = _barCanvas.ActualWidth > 0 ? _barCanvas.ActualWidth : _bar.ActualWidth;
            if (width <= 0) width = Math.Max(0, Width - 16);
            string text = _btnClose.Content as string ?? "";
            double w = DialogUi.FitWidth(text);
            _btnClose.Width = w;
            _btnClose.Height = RowH;
            Canvas.SetLeft(_btnClose, Math.Max(0, width - Edge - w));
            Canvas.SetTop(_btnClose, RowPad);
        }

        protected void SetContent(string text)
        {
            _rtbContent.Document.Blocks.Clear();
            if (!string.IsNullOrEmpty(text))
            {
                var range = new TextRange(_rtbContent.Document.ContentStart, _rtbContent.Document.ContentEnd);
                range.Text = text;
            }
            ScrollToTop();
        }

        protected void ScrollToTop()
        {
            try
            {
                _rtbContent.CaretPosition = _rtbContent.Document.ContentStart;
                _rtbContent.ScrollToHome();
            }
            catch { }
        }

        /// <summary>子类（更新记录）可重写，在窗体加载后异步填充正文。</summary>
        protected virtual void OnWindowLoaded()
        {
            ScrollToTop();
            _btnClose.Focus();
        }

        /// <summary>便捷方法：显示帮助窗体</summary>
        public static void ShowHelp(Window? owner, string title, string content)
        {
            var form = new HelpWindow(title, content);
            if (owner != null) form.Owner = owner;
            form.ShowDialog();
        }
    }
}
