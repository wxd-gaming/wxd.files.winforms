using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace wxd.files.wpf
{
    /// <summary>
    /// 钉在桌面上的截图集合。钉图窗口在 ShotService 里登记为自己的 HWND：
    /// 窗口枚举会把它们跳过，而冻结帧的原始抓屏本身已经包含它们，所以后续截图天然把钉图截进去
    /// （且不会被"干净合成"覆盖掉）。多个钉图各自独立存在，互不影响。
    /// </summary>
    internal static class ShotPinManager
    {
        private static readonly List<ShotPinWindow> Active = new();

        public static int Count => Active.Count;

        public static IReadOnlyList<ShotPinWindow> All => Active;

        public static void Register(ShotPinWindow pin)
        {
            if (!Active.Contains(pin)) Active.Add(pin);
        }

        public static void Unregister(ShotPinWindow pin) => Active.Remove(pin);

        public static void CloseAll()
        {
            foreach (var p in Active.ToArray())
            {
                try { p.Close(); } catch { }
            }
            Active.Clear();
        }

        /// <summary>
        /// 抓屏前把全部钉图上悬停显示的编辑/关闭按钮收起来并等一帧画完，
        /// 否则鼠标恰好停在钉图上时按截屏键，按钮会被一起截进冻结帧。
        /// </summary>
        public static void PrepareCapture()
        {
            bool any = false;
            foreach (var p in Active.ToArray())
                if (p.HideChrome()) any = true;
            if (!any) return;
            try { Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Render, new Action(() => { })); } catch { }
            ShotNative.FlushComposition();
        }
    }

    /// <summary>
    /// 钉在桌面上的截图：无边框、置顶、1:1 物理像素显示；按住图面可拖动。
    /// 鼠标移上去时右上角浮出「编辑」「关闭」两个图标：
    /// 编辑回到截图标注界面（关闭编辑器不改内容，再点钉在桌面才更新这张钉图），关闭直接丢弃。
    /// </summary>
    internal sealed class ShotPinWindow : Window
    {
        private readonly ShotBits _bits;
        private List<ShotShape> _shapes;
        private readonly Image _image = new();
        private readonly Grid _root = new();
        private readonly StackPanel _chrome = new();
        private readonly int _placeX, _placeY;

        public IReadOnlyList<ShotShape> Shapes => _shapes;

        public BitmapSource? ImageSource => _image.Source as BitmapSource;

        internal bool ChromeVisible => _chrome.Visibility == Visibility.Visible;

        public ShotPinWindow(ShotBits bits, List<ShotShape> shapes, BitmapSource image, ShotRect? origin)
        {
            _bits = bits;
            _shapes = shapes;

            Title = "截图钉图";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            AllowsTransparency = false;
            Background = Brushes.Black;
            WindowStartupLocation = WindowStartupLocation.Manual;

            var (vl, vt, vw, vh) = ShotNative.VirtualBounds();
            int w = bits.Width, h = bits.Height;
            int x = origin?.X ?? vl + Math.Max(0, (vw - w) / 2);
            int y = origin?.Y ?? vt + Math.Max(0, (vh - h) / 2);
            // 至少留一截在虚拟桌面里，别钉到看不见的地方
            x = Math.Clamp(x, vl - w + 80, vl + vw - 80);
            y = Math.Clamp(y, vt - h + 80, vt + vh - 80);
            _placeX = x;
            _placeY = y;

            BuildUi(image);
            Width = w;
            Height = h;
            ShotPinManager.Register(this);

            SourceInitialized += (_, _) =>
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                ShotService.RegisterOwnHwnd(hwnd);
                var dpi = VisualTreeHelper.GetDpi(this);
                Width = _bits.Width / dpi.DpiScaleX;
                Height = _bits.Height / dpi.DpiScaleY;
                // 物理像素定位，跨屏/缩放时保证 1:1 且和截屏坐标对齐
                ShotNative.SetPhysicalBounds(hwnd, _placeX, _placeY, _bits.Width, _bits.Height);
            };
            Closed += (_, _) =>
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero) ShotService.UnregisterOwnHwnd(hwnd);
                ShotPinManager.Unregister(this);
            };

            MouseEnter += (_, _) => ShowChrome();
            MouseMove += (_, _) => ShowChrome();
            MouseLeave += (_, _) => HideChrome();
        }

        private void BuildUi(BitmapSource image)
        {
            _root.Background = Brushes.Black;
            _image.Source = image;
            _image.Stretch = Stretch.Fill;
            _image.SnapsToDevicePixels = true;
            RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
            _image.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ButtonState != MouseButtonState.Pressed) return;
                try { DragMove(); } catch { }
            };
            _root.Children.Add(_image);

            _chrome.Orientation = Orientation.Horizontal;
            _chrome.HorizontalAlignment = HorizontalAlignment.Right;
            _chrome.VerticalAlignment = VerticalAlignment.Top;
            _chrome.Margin = new Thickness(0, 6, 6, 0);
            _chrome.Visibility = Visibility.Collapsed;
            _chrome.Children.Add(ChromeButton("\uE70F", "编辑", "shotPinEdit", Edit));
            _chrome.Children.Add(ChromeButton("\uE711", "关闭", "shotPinClose", Close));
            _root.Children.Add(_chrome);

            Content = _root;
        }

        private static Button ChromeButton(string glyph, string tip, string automationId, Action act)
        {
            var hover = new SolidColorBrush(Color.FromArgb(0xEE, 0x00, 0x00, 0x00));
            hover.Freeze();
            var btn = new Button
            {
                Content = glyph,
                Width = 28,
                Height = 28,
                Margin = new Thickness(4, 0, 0, 0),
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 12,
                Foreground = Brushes.White,
                Background = Frozen(Color.FromArgb(0xB0, 0x18, 0x18, 0x18)),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Focusable = false,
                ToolTip = tip,
            };
            AutomationProperties.SetAutomationId(btn, automationId);
            AutomationProperties.SetName(btn, tip);

            var tpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border), "bd");
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(14));
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            cp.SetValue(TextElement.ForegroundProperty, new TemplateBindingExtension(Control.ForegroundProperty));
            bd.AppendChild(cp);
            tpl.VisualTree = bd;
            var trigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            trigger.Setters.Add(new Setter(Border.BackgroundProperty, hover, "bd"));
            tpl.Triggers.Add(trigger);
            btn.Template = tpl;

            btn.Click += (_, _) => act();
            return btn;
        }

        private static SolidColorBrush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        /// <summary>鼠标移入/悬停时浮出编辑与关闭按钮。</summary>
        internal void ShowChrome()
        {
            if (_chrome.Visibility != Visibility.Visible) _chrome.Visibility = Visibility.Visible;
        }

        /// <summary>收起悬停按钮；返回之前是否可见（抓屏前据此决定要不要等一帧）。</summary>
        internal bool HideChrome()
        {
            if (_chrome.Visibility != Visibility.Visible) return false;
            _chrome.Visibility = Visibility.Collapsed;
            return true;
        }

        /// <summary>标注编辑器里点「钉在桌面」后更新这张钉图的内容，位置与窗口不变。</summary>
        internal void Update(List<ShotShape> shapes, BitmapSource image)
        {
            _shapes = shapes;
            _image.Source = image;
        }

        /// <summary>点「编辑」：藏起钉图，打开同一个标注编辑器继续改。</summary>
        internal void Edit()
        {
            Hide();
            var editor = new ShotEditorWindow(_bits, new ShotReport(), _shapes, this);
            editor.Show();
            editor.Activate();
        }
    }
}
