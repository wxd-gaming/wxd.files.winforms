using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    internal enum ToastKind { Info, Warning, Error }

    /// <summary>
    /// 右下角飘窗提示：多实例向上叠加、默认 2 秒后淡出、不抢焦点。
    /// WinForms 版靠 WS_EX_NOACTIVATE + 手动把焦点还回去；WPF 用 ShowActivated=false，
    /// 但顶层窗口仍可能被系统激活，所以同样保留兜底的 foreground 还原。
    /// </summary>
    internal sealed class Toast : Window
    {
        private const int FadeDurationMs = 260;
        private const int StackGap = 8;
        private const int ScreenMargin = 16;
        private const int MaxVisible = 6;

        private static readonly List<Toast> Active = new();

        private readonly ToastKind _kind;
        private readonly System.Windows.Threading.DispatcherTimer _lifeTimer;
        private bool _closing;

        private Toast(string message, ToastKind kind, int durationMs)
        {
            _kind = kind;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            Background = (System.Windows.Media.Brush)Application.Current.Resources["Tk.Surface"];
            Foreground = (System.Windows.Media.Brush)Application.Current.Resources["Tk.Text"];
            FontFamily = Theme.Ui;
            FontSize = Theme.BodySize;

            var accent = new System.Windows.Controls.Border
            {
                Width = 4,
                Background = new System.Windows.Media.SolidColorBrush(AccentColor())
            };
            var label = new System.Windows.Controls.TextBlock
            {
                Text = message,
                Margin = new Thickness(12, 9, 12, 9),
                MaxWidth = 340,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (System.Windows.Media.Brush)Application.Current.Resources["Tk.Text"]
            };
            var grid = new System.Windows.Controls.Grid();
            grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition());
            System.Windows.Controls.Grid.SetColumn(accent, 0);
            System.Windows.Controls.Grid.SetColumn(label, 1);
            grid.Children.Add(accent);
            grid.Children.Add(label);
            Content = grid;

            MouseDown += (_, _) => BeginFade();
            Theme.Changed += OnThemeChanged;

            Closed += (_, _) =>
            {
                Theme.Changed -= OnThemeChanged;
                _lifeTimer.Stop();
                Active.Remove(this);
                RepositionAll();
            };

            _lifeTimer = new System.Windows.Threading.DispatcherTimer
            { Interval = TimeSpan.FromMilliseconds(Math.Max(500, durationMs)) };
            _lifeTimer.Tick += (_, _) => BeginFade();
        }

        private void OnThemeChanged()
        {
            Background = (System.Windows.Media.Brush)Application.Current.Resources["Tk.Surface"];
            Foreground = (System.Windows.Media.Brush)Application.Current.Resources["Tk.Text"];
            FontFamily = Theme.Ui;
            FontSize = Theme.BodySize;
            if (((System.Windows.Controls.Grid)Content).Children[0] is System.Windows.Controls.Border accent)
                accent.Background = new System.Windows.Media.SolidColorBrush(AccentColor());
            if (((System.Windows.Controls.Grid)Content).Children[1] is System.Windows.Controls.TextBlock label)
                label.Foreground = (System.Windows.Media.Brush)Application.Current.Resources["Tk.Text"];
        }

        private System.Windows.Media.Color AccentColor() => _kind switch
        {
            ToastKind.Error => System.Windows.Media.Color.FromRgb(196, 43, 43),
            ToastKind.Warning => System.Windows.Media.Color.FromRgb(210, 120, 30),
            _ => Theme.P.Accent
        };

        public static string Shorten(string? text, int max = 160)
        {
            var line = (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault() ?? "";
            return line.Length <= max ? line : line[..max] + "…";
        }

        public static void ShowToast(string message, ToastKind kind = ToastKind.Warning, int durationMs = 2000)
        {
            IntPtr foreground = IntPtr.Zero;
            try
            {
                foreground = GetForegroundWindow();

                while (Active.Count >= MaxVisible)
                {
                    var oldest = Active[0];
                    Active.RemoveAt(0);
                    oldest.Close();
                }

                var toast = new Toast(message, kind, durationMs);
                Active.Add(toast);
                toast.Show();
                // 叠放要量真实尺寸，SizeToContent 的窗口得先过一轮布局
                toast.UpdateLayout();
                RepositionAll();
                toast._lifeTimer.Start();
            }
            catch
            {
                // 提示失败不影响主流程
            }
            finally
            {
                if (foreground != IntPtr.Zero && GetForegroundWindow() != foreground)
                {
                    try { SetForegroundWindow(foreground); } catch { }
                }
            }
        }

        private static void RepositionAll()
        {
            if (Active.Count == 0) return;

            var area = SystemParameters.WorkArea;
            double y = area.Bottom - ScreenMargin;

            // 最新的在最下面，旧的依次往上叠
            for (int i = Active.Count - 1; i >= 0; i--)
            {
                var toast = Active[i];
                y -= toast.ActualHeight;
                double x = area.Right - toast.ActualWidth - ScreenMargin;
                if (y < area.Top) y = area.Top;
                toast.Left = x;
                toast.Top = y;
                y -= StackGap;
            }
        }

        private void BeginFade()
        {
            if (_closing) return;
            _closing = true;
            _lifeTimer.Stop();

            var fade = new DoubleAnimation(Opacity, 0d, TimeSpan.FromMilliseconds(FadeDurationMs));
            fade.Completed += (_, _) => Close();
            BeginAnimation(OpacityProperty, fade);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var hwnd = new WindowInteropHelper(this).Handle;
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        }

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    }
}
