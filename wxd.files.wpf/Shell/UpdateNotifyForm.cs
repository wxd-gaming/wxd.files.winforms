using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>更新提示窗体：发现更新 → 下载进度 → 完成退出（对齐 WinForms UpdateNotifyForm）。</summary>
    public sealed class UpdateNotifyForm : Window
    {
        private readonly CheckResult _result;

        /// <summary>用户选择：0=未选, 1=立即更新, 2=跳过版本, 3=取消</summary>
        public int UserChoice { get; private set; }

        private const int Edge = 10;
        private const int Gap = 6;
        private const int Group = 14;
        private const int RowPad = 8;

        private static int RowH => Theme.P.ButtonHeight;
        private static int BarH => RowH + RowPad * 2;

        private readonly Border _topBar;
        private readonly Border _body;
        private readonly Border _progressRow;
        private readonly Border _bar;
        private readonly Canvas _progressCanvas;
        private readonly Canvas _barCanvas;
        private readonly TextBlock _lblTitle;
        private readonly TextBlock _lblMsg;
        private readonly TextBlock? _lblNotesTitle;
        private readonly TextBlock? _lblNoNotes;
        private readonly TextBlock _lblProgressText;
        private readonly ThemeProgressBar _progressBar;
        private readonly RichTextBox? _rtbReleaseNotes;
        private readonly Button _btnUpdate;
        private readonly Button _btnSkip;
        private readonly Button _btnCancel;
        private bool _closed;

        public UpdateNotifyForm(CheckResult result)
        {
            _result = result;
            UserChoice = 0;

            bool hasNotes = !string.IsNullOrEmpty(result.ReleaseNotes);

            Title = "发现更新";
            Width = 600;
            Height = hasNotes ? 520 : 200;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            Topmost = true;
            SetResourceReference(StyleProperty, "TkWindow");

            var root = new DockPanel { LastChildFill = true };

            // ==================== 页眉 ====================
            _topBar = new Border { BorderThickness = new Thickness(0, 0, 0, 1) };
            _topBar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            _topBar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            _lblTitle = new TextBlock
            {
                Text = "发现新版本",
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
            _btnSkip = MakeButton("跳过版本", false);
            _btnCancel = MakeButton("取消", false);
            _btnUpdate = MakeButton("立即更新", true);
            _btnUpdate.IsDefault = true;
            _btnSkip.Click += (_, _) => { UserChoice = 2; Close(); };
            _btnCancel.Click += (_, _) => { UserChoice = 3; Close(); };
            _btnUpdate.Click += OnUpdateClick;
            _barCanvas.Children.Add(_btnSkip);
            _barCanvas.Children.Add(_btnCancel);
            _barCanvas.Children.Add(_btnUpdate);
            _bar.Child = _barCanvas;
            _bar.SizeChanged += (_, _) => LayoutBar();
            DockPanel.SetDock(_bar, Dock.Bottom);
            root.Children.Add(_bar);

            // ==================== 进度行（下载开始才显示） ====================
            _progressRow = new Border { Visibility = Visibility.Collapsed };
            _progressRow.SetResourceReference(Border.BackgroundProperty, "Tk.Window");
            _progressCanvas = new Canvas();
            _progressBar = new ThemeProgressBar();
            _lblProgressText = new TextBlock { TextAlignment = TextAlignment.Right };
            _lblProgressText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblProgressText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblProgressText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            _progressCanvas.Children.Add(_progressBar);
            _progressCanvas.Children.Add(_lblProgressText);
            _progressRow.Child = _progressCanvas;
            _progressRow.SizeChanged += (_, _) => LayoutProgressRow();
            DockPanel.SetDock(_progressRow, Dock.Bottom);
            root.Children.Add(_progressRow);

            // ==================== 正文 ====================
            _body = new Border();
            var bodyGrid = new Grid { Margin = new Thickness(Edge + 6, Group, Edge + 6, RowPad) };
            bodyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bodyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bodyGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            _lblMsg = new TextBlock
            {
                Text = $"当前版本：v{result.CurrentVersion}\n最新版本：v{result.RemoteVersion}",
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            _lblMsg.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            _lblMsg.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblMsg.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            Grid.SetRow(_lblMsg, 0);
            bodyGrid.Children.Add(_lblMsg);

            if (hasNotes)
            {
                _lblNotesTitle = new TextBlock
                {
                    Text = "更新内容：",
                    Margin = new Thickness(0, Group, 0, Gap)
                };
                _lblNotesTitle.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                _lblNotesTitle.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
                _lblNotesTitle.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
                Grid.SetRow(_lblNotesTitle, 1);
                bodyGrid.Children.Add(_lblNotesTitle);

                _rtbReleaseNotes = new RichTextBox
                {
                    IsReadOnly = true,
                    BorderThickness = new Thickness(0),
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    IsTabStop = false,
                    Padding = new Thickness(4)
                };
                _rtbReleaseNotes.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
                _rtbReleaseNotes.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
                _rtbReleaseNotes.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
                _rtbReleaseNotes.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
                SetPlainText(_rtbReleaseNotes, result.ReleaseNotes);

                var notesHost = new Border
                {
                    BorderThickness = new Thickness(1),
                    Child = _rtbReleaseNotes
                };
                notesHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
                notesHost.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
                Grid.SetRow(notesHost, 2);
                bodyGrid.Children.Add(notesHost);
            }
            else
            {
                _lblNoNotes = new TextBlock
                {
                    Text = "暂无更新记录",
                    Margin = new Thickness(0, Group, 0, 0)
                };
                _lblNoNotes.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
                _lblNoNotes.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                _lblNoNotes.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
                Grid.SetRow(_lblNoNotes, 1);
                bodyGrid.Children.Add(_lblNoNotes);
            }

            _body.Child = bodyGrid;
            root.Children.Add(_body);

            Content = root;

            ApplyMetrics();
            SizeChanged += (_, _) => { LayoutBody(); LayoutBar(); LayoutProgressRow(); };
            Theme.Changed += OnThemeChanged;
            Closed += (_, _) =>
            {
                _closed = true;
                Theme.Changed -= OnThemeChanged;
            };
            Loaded += (_, _) =>
            {
                LayoutBody();
                LayoutBar();
                LayoutProgressRow();
            };
        }

        private static Button MakeButton(string text, bool primary)
        {
            var b = new Button { Content = text };
            b.SetResourceReference(StyleProperty, primary ? "TkButton" : "TkGhostButton");
            return b;
        }

        private void OnThemeChanged()
        {
            ApplyMetrics();
            LayoutBody();
            LayoutBar();
            LayoutProgressRow();
        }

        private void ApplyMetrics()
        {
            _topBar.Height = BarH;
            _bar.Height = BarH;
            _progressRow.Height = RowH + Gap;
            _lblMsg.Height = RowH * 2;
            double barHeight = Math.Max(10, RowH - 8);
            _progressBar.Height = barHeight;
            _progressBar.Width = 300;
            _lblProgressText.Height = barHeight;
        }

        private static void SetPlainText(RichTextBox rtb, string text)
        {
            rtb.Document.Blocks.Clear();
            if (string.IsNullOrEmpty(text)) return;
            var range = new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd);
            range.Text = text;
            rtb.CaretPosition = rtb.Document.ContentStart;
            rtb.ScrollToHome();
        }

        private void LayoutBody()
        {
            // 正文区高度随窗口/进度行变化，无需手工定位子控件
        }

        private void LayoutBar()
        {
            // 必须用按钮条客户区宽度；Window.ActualWidth 含边框，会让整组按钮右移并被右边缘裁边
            double width = _barCanvas.ActualWidth > 0 ? _barCanvas.ActualWidth : _bar.ActualWidth;
            if (width <= 0) width = Math.Max(0, Width - 16);
            double x = width - Edge;
            int y = RowPad;
            foreach (var b in new[] { _btnUpdate, _btnCancel, _btnSkip })
            {
                string text = b.Content as string ?? "";
                double w = DialogUi.FitWidth(text);
                b.Width = w;
                b.Height = RowH;
                Canvas.SetLeft(b, Math.Max(0, x - w));
                Canvas.SetTop(b, y);
                x -= w + Gap;
            }
        }

        private void LayoutProgressRow()
        {
            double width = _progressRow.ActualWidth > 0 ? _progressRow.ActualWidth : Width;
            const double textW = 44;
            double barH = Math.Max(10, RowH - 8);
            double height = _progressRow.Height > 0 ? _progressRow.Height : RowH + Gap;
            double y = (height - barH) / 2;
            _lblProgressText.Width = textW;
            _lblProgressText.Height = barH;
            Canvas.SetLeft(_lblProgressText, Math.Max(0, width - textW));
            Canvas.SetTop(_lblProgressText, y);
            _progressBar.Width = Math.Max(1, width - textW - Gap);
            _progressBar.Height = barH;
            Canvas.SetLeft(_progressBar, 0);
            Canvas.SetTop(_progressBar, y);
        }

        private async void OnUpdateClick(object sender, RoutedEventArgs e)
        {
            UserChoice = 1;

            // 禁用按钮，显示进度条
            _btnUpdate.IsEnabled = false;
            _btnSkip.IsEnabled = false;
            _btnCancel.IsEnabled = false;
            _btnUpdate.Content = "下载中...";
            _progressRow.Visibility = Visibility.Visible;
            LayoutProgressRow();
            LayoutBar();

            try
            {
                // ★ 在后台线程执行下载，通过 Dispatcher 安全更新 UI
                //    使用 Action<int> 而非 Progress<T>，避免 Progress 内部的回调合并机制
                //    导致进度条跳过中间值（只显示 0% → 100%）
                await Task.Run(async () =>
                {
                    await UpdateHelper.DoUpdateAsync(_result.RemoteVersion, _result.RemoteMd5, _result.DownloadUrl, p =>
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (!_closed)
                            {
                                _progressBar.Value = p;
                                _lblProgressText.Text = $"{p}%";
                            }
                        }));
                    });
                });

                // DoUpdateAsync 会执行 Environment.Exit(0)，不会执行到这里
            }
            catch (Exception ex)
            {
                _progressRow.Visibility = Visibility.Collapsed;
                _lblProgressText.Text = "";

                Alert.ShowError(null, $"更新失败：{ex.Message}", "更新错误", ex);

                // 失败后这颗按钮的作用变成关掉窗口，实心留给它，不用再改层级
                _btnUpdate.Content = "关闭";
                _btnUpdate.IsEnabled = true;
                _btnUpdate.Click -= OnUpdateClick;
                _btnUpdate.Click += (_, _) => Close();
                _btnUpdate.IsDefault = true;
                LayoutBar();
            }
        }
    }
}
