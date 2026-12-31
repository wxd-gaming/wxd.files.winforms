using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace wxd.files.wpf
{
    internal enum ShotTool { Rect, Arrow, Line, Text, Number, Mosaic }

    /// <summary>
    /// 一条标注。坐标全部用截图自身的物理像素，显示层只是整体缩放，
    /// 这样导出时按 1:1 画一遍就是全分辨率成品，不会二次采样发糊。
    /// </summary>
    internal sealed class ShotShape
    {
        public ShotTool Kind;
        public readonly List<Point> Points = new();
        public string Text = "";
        public Color Color;
        public double Thickness = 4;
        public double FontSize = 24;
        public int Number;
    }

    /// <summary>截图标注编辑器：矩形/箭头/直线/文字/序号/马赛克 + 撤销重做 + 复制/另存。</summary>
    internal sealed class ShotEditorWindow : Window
    {
        private static readonly Color[] Palette =
        {
            Color.FromRgb(0xE5, 0x3E, 0x3E),
            Color.FromRgb(0xFF, 0x9F, 0x1A),
            Color.FromRgb(0x2F, 0xB3, 0x4A),
            Color.FromRgb(0x2B, 0x7C, 0xF6),
            Color.FromRgb(0xFF, 0xFF, 0xFF),
            Color.FromRgb(0x14, 0x14, 0x14),
        };
        private static readonly double[] Widths = { 3, 5, 8 };

        private readonly ShotBits _bits;
        private readonly BitmapSource _image;
        private readonly ShotReport _report;
        private readonly List<ShotShape> _shapes = new();
        private readonly List<ShotShape> _redo = new();
        /// <summary>从钉图进入编辑时指向那张钉图：点「钉在桌面」更新它，直接关闭则还原原样。</summary>
        private readonly ShotPinWindow? _pin;
        /// <summary>首次钉在桌面时的原始屏幕位置（物理像素），让钉图出现在截图原来的位置。</summary>
        private readonly ShotRect? _origin;
        private bool _pinned;

        private readonly Canvas _layer = new();
        private readonly Image _base = new();
        private readonly Grid _host = new();
        private readonly ScrollViewer _scroller = new();
        private readonly TextBlock _status = new();

        private ShotTool _tool = ShotTool.Rect;
        private int _colorIdx, _widthIdx;
        private int _nextNumber = 1;
        private double _zoom = 1, _fit = 1;
        private ShotShape? _draft;
        private TextBox? _textEditor;
        private BitmapSource? _pixelated;

        private readonly Dictionary<ShotTool, Button> _toolButtons = new();
        private readonly List<Border> _swatches = new();

        public ShotEditorWindow(ShotBits bits, ShotReport report, ShotRect? origin = null)
            : this(bits, report, null, null, origin) { }

        /// <summary>从钉图进入编辑：带上原有标注，点「钉在桌面」写回这张钉图。</summary>
        public ShotEditorWindow(ShotBits bits, ShotReport report, IReadOnlyList<ShotShape> shapes, ShotPinWindow pin)
            : this(bits, report, shapes, pin, null) { }

        private ShotEditorWindow(ShotBits bits, ShotReport report, IReadOnlyList<ShotShape>? shapes,
            ShotPinWindow? pin, ShotRect? origin)
        {
            _bits = bits;
            _image = bits.ToSource();
            _report = report;
            _pin = pin;
            _origin = origin;
            if (shapes != null)
            {
                foreach (var s in shapes) _shapes.Add(CloneShape(s));
                _nextNumber = _shapes.Where(s => s.Kind == ShotTool.Number).Select(s => s.Number)
                    .DefaultIfEmpty(0).Max() + 1;
            }

            Title = "截图标注";
            Width = 900; Height = 700;
            MinWidth = 560; MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            SetResourceReference(StyleProperty, "TkWindow");
            _colorIdx = Math.Clamp(CsvSettings.ShotPenColor, 0, Palette.Length - 1);
            _widthIdx = Math.Clamp(CsvSettings.ShotPenWidth, 0, Widths.Length - 1);

            BuildUi();
            SourceInitialized += (_, _) =>
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                ShotService.RegisterOwnHwnd(hwnd);
                Closed += (_, _) => ShotService.UnregisterOwnHwnd(hwnd);
            };
            if (_pin != null)
            {
                // 从钉图进来编辑：没点「钉在桌面」就关掉编辑器的话，把原钉图原样放回去
                Closed += (_, _) =>
                {
                    if (_pinned) return;
                    try { _pin.Show(); } catch { }
                };
            }
        }

        internal static ShotShape CloneShape(ShotShape s)
        {
            var c = new ShotShape
            {
                Kind = s.Kind,
                Text = s.Text,
                Color = s.Color,
                Thickness = s.Thickness,
                FontSize = s.FontSize,
                Number = s.Number,
            };
            c.Points.AddRange(s.Points);
            return c;
        }

        internal static List<ShotShape> CloneShapes(IEnumerable<ShotShape> shapes)
            => shapes.Select(CloneShape).ToList();

        private Color Current => Palette[_colorIdx];
        private double CurrentWidth => Widths[_widthIdx];
        internal int ShapeCount => _shapes.Count;

        /// <summary>自检用：塞一组示例标注并重建画布，供离屏渲染验收工具条与绘制效果。</summary>
        internal void LoadDemoShapes()
        {
            _shapes.Add(new ShotShape
            {
                Kind = ShotTool.Rect, Color = Palette[0], Thickness = CurrentWidth,
                Points = { new Point(40, 40), new Point(320, 190) }
            });
            _shapes.Add(new ShotShape
            {
                Kind = ShotTool.Arrow, Color = Palette[3], Thickness = CurrentWidth,
                Points = { new Point(340, 230), new Point(620, 400) }
            });
            _shapes.Add(new ShotShape
            {
                Kind = ShotTool.Line, Color = Palette[2], Thickness = CurrentWidth,
                Points = { new Point(60, 470), new Point(420, 470) }
            });
            _shapes.Add(new ShotShape
            {
                Kind = ShotTool.Text, Color = Palette[1], FontSize = 34, Text = "文字标注 sample",
                Points = { new Point(60, 500) }
            });
            _shapes.Add(new ShotShape
            {
                Kind = ShotTool.Number, Color = Palette[0], FontSize = 26, Number = 1,
                Points = { new Point(700, 150) }
            });
            var mosaic = new ShotShape { Kind = ShotTool.Mosaic, Thickness = 6 };
            for (int i = 0; i < 26; i++) mosaic.Points.Add(new Point(480 + i * 8, 90 + (i % 5) * 10));
            _shapes.Add(mosaic);
            RebuildLayer();
        }

        // ==================== 布局 ====================

        private void BuildUi()
        {
            var root = new DockPanel();

            var bar = new Border
            {
                Padding = new Thickness(8, 6, 8, 6),
                BorderThickness = new Thickness(0, 0, 0, 1),
            };
            bar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            bar.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            var toolRow = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            toolRow.Children.Add(ToolButton(ShotTool.Rect, "矩形"));
            toolRow.Children.Add(ToolButton(ShotTool.Arrow, "箭头"));
            toolRow.Children.Add(ToolButton(ShotTool.Line, "直线"));
            toolRow.Children.Add(ToolButton(ShotTool.Text, "文字"));
            toolRow.Children.Add(ToolButton(ShotTool.Number, "序号"));
            toolRow.Children.Add(ToolButton(ShotTool.Mosaic, "马赛克"));
            toolRow.Children.Add(Sep());
            for (int i = 0; i < Palette.Length; i++) toolRow.Children.Add(Swatch(i));
            toolRow.Children.Add(Sep());
            toolRow.Children.Add(WidthButton(0, "细"));
            toolRow.Children.Add(WidthButton(1, "中"));
            toolRow.Children.Add(WidthButton(2, "粗"));
            toolRow.Children.Add(Sep());
            toolRow.Children.Add(ActionButton("撤销", Undo, "Ctrl+Z"));
            toolRow.Children.Add(ActionButton("重做", Redo, "Ctrl+Y"));
            toolRow.Children.Add(Sep());
            toolRow.Children.Add(ActionButton("适应", () => SetZoom(_fit)));
            toolRow.Children.Add(ActionButton("1:1", () => SetZoom(1)));
            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            right.Children.Add(ActionButton("钉在桌面", Pin, null, true, "钉在桌面：无边框置顶显示，可拖动；鼠标移上去显示编辑和关闭"));
            right.Children.Add(ActionButton("复制", () => Copy(), "Ctrl+C", true));
            right.Children.Add(ActionButton("保存…", Save, "Ctrl+S", true));
            right.Children.Add(ActionButton("关闭", Close));

            var outer = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(right, Dock.Right);
            outer.Children.Add(right);
            outer.Children.Add(toolRow);
            bar.Child = outer;
            DockPanel.SetDock(bar, Dock.Top);
            root.Children.Add(bar);

            var foot = new Border { Padding = new Thickness(10, 4, 10, 4) };
            foot.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            _status.FontSize = 12;
            _status.Text = "准备";
            _status.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            foot.Child = _status;
            DockPanel.SetDock(foot, Dock.Bottom);
            root.Children.Add(foot);

            _host.Background = Brushes.Transparent;
            _host.ClipToBounds = true;
            _base.Source = _image;
            _base.Stretch = Stretch.Fill;
            RenderOptions.SetBitmapScalingMode(_base, BitmapScalingMode.Fant);
            _base.SnapsToDevicePixels = true;
            _layer.Background = Brushes.Transparent;
            _host.Children.Add(_base);
            _host.Children.Add(_layer);

            _scroller.Content = _host;
            _scroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _scroller.Background = FrozenBrush(Theme.IsDark(Theme.P.Window)
                ? Color.FromRgb(0x20, 0x20, 0x24)
                : Color.FromRgb(0xC9, 0xCD, 0xD6));
            root.Children.Add(_scroller);

            Content = root;

            _host.MouseLeftButtonDown += OnDown;
            _host.MouseMove += OnMove;
            _host.MouseLeftButtonUp += OnUp;
            PreviewKeyDown += OnKey;
            SizeChanged += (_, _) => { if (_fitPending) { _fitPending = false; _fit = ComputeFit(); SetZoom(_fit); } };

            _fit = ComputeFit();
            _fitPending = true;
            ApplyZoom();
            SelectTool(ShotTool.Rect);
        }

        private bool _fitPending;

        private double ComputeFit()
        {
            var wa = SystemParameters.WorkArea;
            double availW = Math.Max(200, Width - 40);
            double availH = Math.Max(160, Height - 140);
            if (IsLoaded) { availW = Math.Max(200, wa.Width - 120); availH = Math.Max(160, wa.Height - 220); }
            double k = Math.Min(availW / _bits.Width, availH / _bits.Height);
            return Math.Clamp(k, 0.1, 1);
        }

        private static Border Sep() => new()
        {
            Width = 1,
            Height = 18,
            Margin = new Thickness(7, 0, 7, 0),
            Background = FrozenBrush(Color.FromArgb(0x33, 0x80, 0x80, 0x80))
        };

        private static SolidColorBrush FrozenBrush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private Button ToolButton(ShotTool tool, string text)
        {
            var b = new Button
            {
                Content = text,
                MinWidth = 52,
                Margin = new Thickness(0, 0, 4, 0),
                Tag = tool,
            };
            b.Click += (_, _) => SelectTool(tool);
            _toolButtons[tool] = b;
            return b;
        }

        private Border Swatch(int index)
        {
            var inner = new Border
            {
                Width = 15,
                Height = 15,
                Background = FrozenBrush(Palette[index]),
                BorderThickness = new Thickness(1),
            };
            inner.SetResourceReference(BorderBrushProperty, "Tk.Border");
            var box = new Border { Child = inner, Margin = new Thickness(0, 0, 4, 0), Padding = new Thickness(2) };
            box.MouseLeftButtonUp += (_, _) => { _colorIdx = index; CsvSettings.ShotPenColor = index; RefreshSwatches(); };
            _swatches.Add(box);
            return box;
        }

        private void RefreshSwatches()
        {
            for (int i = 0; i < _swatches.Count; i++)
            {
                _swatches[i].BorderBrush = i == _colorIdx
                    ? (Brush)FindResource("Tk.Accent") : Brushes.Transparent;
                _swatches[i].BorderThickness = new Thickness(i == _colorIdx ? 2 : 0);
            }
        }

        private Button WidthButton(int index, string text)
        {
            var b = new Button { Content = text, MinWidth = 34, Margin = new Thickness(0, 0, 4, 0), Tag = index };
            b.Click += (_, _) => { _widthIdx = index; CsvSettings.ShotPenWidth = index; RefreshWidths(); };
            _widthButtons[index] = b;
            return b;
        }

        private readonly Dictionary<int, Button> _widthButtons = new();

        private void RefreshWidths()
        {
            foreach (var kv in _widthButtons)
                kv.Value.Style = (Style)FindResource(kv.Key == _widthIdx ? "TkButton" : "TkGhostButton");
        }

        private Button ActionButton(string text, Action act, string? gesture = null, bool primary = false, string? tip = null)
        {
            var b = new Button
            {
                Content = text,
                MinWidth = 56,
                Margin = new Thickness(0, 0, 4, 0),
                Style = (Style)FindResource(primary ? "TkButton" : "TkGhostButton"),
                ToolTip = tip ?? (gesture == null ? text : $"{text}  ({gesture})"),
            };
            b.Click += (_, _) => act();
            return b;
        }

        private void SelectTool(ShotTool tool)
        {
            _tool = tool;
            CommitText();
            foreach (var kv in _toolButtons)
                kv.Value.Style = (Style)FindResource(kv.Key == tool ? "TkButton" : "TkGhostButton");
            RefreshWidths();
            RefreshSwatches();
            _status.Text = tool switch
            {
                ShotTool.Text => "文字：在图上点一下输入，回车确认",
                ShotTool.Number => "序号：在图上依次点击，自动累加",
                ShotTool.Mosaic => "马赛克：按住拖动作画",
                _ => "按住拖动作图",
            };
        }

        // ==================== 画布 ====================

        private void ApplyZoom()
        {
            double w = _bits.Width * _zoom, h = _bits.Height * _zoom;
            _base.Width = w; _base.Height = h;
            _host.Width = w; _host.Height = h;
            _layer.Width = _bits.Width; _layer.Height = _bits.Height;
            _layer.LayoutTransform = new ScaleTransform(_zoom, _zoom);
            RebuildLayer();
        }

        private void SetZoom(double k)
        {
            _zoom = Math.Clamp(k, 0.1, 4);
            ApplyZoom();
            _status.Text = $"{_bits.Width} × {_bits.Height} px　缩放 {(_zoom * 100):0}%";
        }

        /// <summary>标注元素统一按像素坐标重建，显示和导出走同一份工厂，避免两边跑偏。</summary>
        private UIElement Build(ShotShape s)
        {
            var stroke = FrozenBrush(s.Color);
            switch (s.Kind)
            {
                case ShotTool.Rect:
                {
                    var r = new Rectangle
                    {
                        Stroke = stroke,
                        StrokeThickness = s.Thickness,
                        Fill = Brushes.Transparent,
                        Width = Math.Abs(s.Points[1].X - s.Points[0].X),
                        Height = Math.Abs(s.Points[1].Y - s.Points[0].Y),
                    };
                    Canvas.SetLeft(r, Math.Min(s.Points[0].X, s.Points[1].X));
                    Canvas.SetTop(r, Math.Min(s.Points[0].Y, s.Points[1].Y));
                    return r;
                }
                case ShotTool.Line:
                {
                    var l = new Line
                    {
                        X1 = s.Points[0].X, Y1 = s.Points[0].Y,
                        X2 = s.Points[1].X, Y2 = s.Points[1].Y,
                        Stroke = stroke,
                        StrokeThickness = s.Thickness,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round,
                    };
                    return l;
                }
                case ShotTool.Arrow:
                    return BuildArrow(s, stroke);
                case ShotTool.Text:
                {
                    var t = new TextBlock
                    {
                        Text = s.Text,
                        Foreground = stroke,
                        FontFamily = Theme.Ui,
                        FontSize = s.FontSize,
                        FontWeight = FontWeights.Bold,
                        Effect = new System.Windows.Media.Effects.DropShadowEffect
                        {
                            Color = Colors.White, BlurRadius = 3, ShadowDepth = 0, Opacity = 0.9
                        },
                    };
                    Canvas.SetLeft(t, s.Points[0].X);
                    Canvas.SetTop(t, s.Points[0].Y);
                    return t;
                }
                case ShotTool.Number:
                {
                    double d = s.FontSize * 1.35;
                    var g = new Grid { Width = d, Height = d };
                    var ell = new Ellipse { Fill = stroke, Stroke = FrozenBrush(Colors.White), StrokeThickness = Math.Max(1, d * 0.06) };
                    var num = new TextBlock
                    {
                        Text = s.Number.ToString(),
                        Foreground = Brushes.White,
                        FontFamily = Theme.Head,
                        FontSize = d * 0.62,
                        FontWeight = FontWeights.Bold,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    g.Children.Add(ell);
                    g.Children.Add(num);
                    Canvas.SetLeft(g, s.Points[0].X - d / 2);
                    Canvas.SetTop(g, s.Points[0].Y - d / 2);
                    return g;
                }
                default:
                {
                    var img = new Image
                    {
                        Source = Pixelated(),
                        Width = _bits.Width,
                        Height = _bits.Height,
                        Stretch = Stretch.Fill,
                        Clip = MosaicClip(s),
                    };
                    return img;
                }
            }
        }

        private UIElement BuildArrow(ShotShape s, Brush stroke)
        {
            var a = s.Points[0];
            var b = s.Points[^1];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1) len = 1;
            double head = Math.Max(s.Thickness * 3.2, len * 0.16);
            if (head > len * 0.6) head = len * 0.6;
            double ux = dx / len, uy = dy / len;
            var tip = b;
            var back = new Point(b.X - ux * head, b.Y - uy * head);
            double px = -uy, py = ux;
            var c1 = new Point(back.X + px * head * 0.45, back.Y + py * head * 0.45);
            var c2 = new Point(back.X - px * head * 0.45, back.Y - py * head * 0.45);

            var geo = new GeometryGroup { FillRule = FillRule.Nonzero };
            geo.Children.Add(new LineGeometry(a, back));
            var fig = new PathFigure { StartPoint = tip, IsClosed = true };
            fig.Segments.Add(new LineSegment(c1, true));
            fig.Segments.Add(new LineSegment(c2, true));
            var tri = new PathGeometry();
            tri.Figures.Add(fig);
            geo.Children.Add(tri);

            return new System.Windows.Shapes.Path
            {
                Data = geo,
                Stroke = stroke,
                Fill = stroke,
                StrokeThickness = s.Thickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
            };
        }

        /// <summary>马赛克笔迹用"圆点并集"做裁剪区域，整张打码图只在裁剪内可见，边缘自然连成一条。</summary>
        private static Geometry MosaicClip(ShotShape s)
        {
            var group = new GeometryGroup { FillRule = FillRule.Nonzero };
            double r = Math.Max(6, s.Thickness * 3);
            foreach (var p in s.Points)
                group.Children.Add(new EllipseGeometry(p, r, r));
            if (group.Children.Count == 0) group.Children.Add(new EllipseGeometry(new Point(0, 0), 0, 0));
            return group;
        }

        private BitmapSource Pixelated()
        {
            if (_pixelated != null) return _pixelated;
            const int block = 14;
            int w = _bits.Width, h = _bits.Height, stride = _bits.Stride;
            var src = _bits.Pixels;
            var dst = new byte[src.Length];
            for (int by = 0; by < h; by += block)
            {
                int eh = Math.Min(block, h - by);
                for (int bx = 0; bx < w; bx += block)
                {
                    int ew = Math.Min(block, w - bx);
                    int ar = 0, ag = 0, ab = 0;
                    for (int y = by; y < by + eh; y += 2)
                    {
                        int row = y * stride + bx * 4;
                        for (int x = 0; x < ew; x += 2)
                        {
                            ab += src[row + x * 4];
                            ag += src[row + x * 4 + 1];
                            ar += src[row + x * 4 + 2];
                        }
                    }
                    int n = Math.Max(1, ((eh + 1) / 2) * ((ew + 1) / 2));
                    byte B = (byte)(ab / n), G = (byte)(ag / n), R = (byte)(ar / n);
                    for (int y = by; y < by + eh; y++)
                    {
                        int row = y * stride + bx * 4;
                        for (int x = 0; x < ew; x++)
                        {
                            int i = row + x * 4;
                            dst[i] = B; dst[i + 1] = G; dst[i + 2] = R; dst[i + 3] = 255;
                        }
                    }
                }
            }
            var bs = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, dst, stride);
            bs.Freeze();
            _pixelated = bs;
            return bs;
        }

        private void RebuildLayer()
        {
            _layer.Children.Clear();
            foreach (var s in _shapes) _layer.Children.Add(Build(s));
            if (_draft != null) _layer.Children.Add(Build(_draft));
        }

        // ==================== 交互 ====================

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            CommitText();
            var p = e.GetPosition(_layer);
            if (_tool == ShotTool.Number)
            {
                Push(new ShotShape
                {
                    Kind = ShotTool.Number,
                    Color = Current,
                    FontSize = Math.Max(16, CurrentWidth * 6),
                    Number = _nextNumber++,
                    Points = { p }
                });
                return;
            }
            if (_tool == ShotTool.Text)
            {
                OpenTextEditor(p);
                return;
            }
            _draft = new ShotShape { Kind = _tool, Color = Current, Thickness = CurrentWidth };
            _draft.Points.Add(p);
            if (_tool == ShotTool.Mosaic) _draft.Points.Add(p);
            _host.CaptureMouse();
            RebuildLayer();
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (_draft == null) return;
            var p = e.GetPosition(_layer);
            if (_draft.Kind == ShotTool.Mosaic)
            {
                var last = _draft.Points[^1];
                if ((p - last).Length > Math.Max(4, CurrentWidth * 1.2)) _draft.Points.Add(p);
            }
            else if (_draft.Points.Count < 2) _draft.Points.Add(p);
            else _draft.Points[1] = p;
            RebuildLayer();
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            if (_draft == null) return;
            _host.ReleaseMouseCapture();
            var s = _draft;
            _draft = null;
            if (s.Points.Count < 2) { RebuildLayer(); return; }
            double len = (s.Points[1] - s.Points[0]).Length;
            if (s.Kind != ShotTool.Mosaic && len < 6) { RebuildLayer(); return; }
            Push(s);
        }

        private void Push(ShotShape s)
        {
            _shapes.Add(s);
            _redo.Clear();
            RebuildLayer();
        }

        private void OpenTextEditor(Point p)
        {
            double fs = Math.Max(16, CurrentWidth * 6);
            var box = new TextBox
            {
                Text = "",
                MinWidth = 120,
                FontFamily = Theme.Ui,
                FontSize = fs,
                FontWeight = FontWeights.Bold,
                Foreground = FrozenBrush(Current),
                Background = FrozenBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
            };
            box.SetResourceReference(BorderBrushProperty, "Tk.Border");
            Canvas.SetLeft(box, p.X);
            Canvas.SetTop(box, p.Y);
            box.KeyDown += (_, ke) =>
            {
                if (ke.Key == Key.Enter) { CommitText(); ke.Handled = true; }
                else if (ke.Key == Key.Escape) { CancelText(); ke.Handled = true; }
            };
            box.LostFocus += (_, _) => CommitText();
            _layer.Children.Add(box);
            _textEditor = box;
            box.Focus();
            Keyboard.Focus(box);
        }

        private void CommitText()
        {
            var box = _textEditor;
            if (box == null) return;
            _textEditor = null;
            var text = box.Text.Trim();
            double x = Canvas.GetLeft(box), y = Canvas.GetTop(box);
            double fs = box.FontSize;
            _layer.Children.Remove(box);
            if (text.Length == 0) return;
            Push(new ShotShape
            {
                Kind = ShotTool.Text,
                Text = text,
                Color = Current,
                FontSize = fs,
                Points = { new Point(x, y) }
            });
        }

        private void CancelText()
        {
            var box = _textEditor;
            if (box == null) return;
            _textEditor = null;
            _layer.Children.Remove(box);
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (_textEditor != null) return;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (ctrl && e.Key == Key.Z && !shift) { Undo(); e.Handled = true; }
            else if (ctrl && (e.Key == Key.Y || (e.Key == Key.Z && shift))) { Redo(); e.Handled = true; }
            else if (ctrl && e.Key == Key.C) { Copy(); e.Handled = true; }
            else if (ctrl && e.Key == Key.S) { Save(); e.Handled = true; }
            else if (e.Key == Key.Delete && _shapes.Count > 0) { _redo.Add(_shapes[^1]); _shapes.RemoveAt(_shapes.Count - 1); RebuildLayer(); }
        }

        private void Undo()
        {
            if (_shapes.Count == 0) return;
            _redo.Add(_shapes[^1]);
            _shapes.RemoveAt(_shapes.Count - 1);
            if (_shapes.Count == 0) _nextNumber = 1;
            RebuildLayer();
        }

        private void Redo()
        {
            if (_redo.Count == 0) return;
            var s = _redo[^1];
            _redo.RemoveAt(_redo.Count - 1);
            if (s.Kind == ShotTool.Number) _nextNumber = Math.Max(_nextNumber, s.Number + 1);
            _shapes.Add(s);
            RebuildLayer();
        }

        // ==================== 导出 ====================

        /// <summary>把底图与标注按原始像素尺寸重画一遍：底图 1:1 不重采样，矢量标注按全分辨率出。</summary>
        internal BitmapSource Export()
        {
            if (_shapes.Count == 0) return _image;
            int w = _bits.Width, h = _bits.Height;
            var grid = new Grid { Width = w, Height = h };
            var img = new Image
            {
                Source = _image,
                Width = w,
                Height = h,
                Stretch = Stretch.Fill,
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            grid.Children.Add(img);
            var layer = new Canvas { Width = w, Height = h, Background = Brushes.Transparent };
            foreach (var s in _shapes) layer.Children.Add(Build(s));
            grid.Children.Add(layer);
            grid.Measure(new Size(w, h));
            grid.Arrange(new Rect(0, 0, w, h));
            layer.Measure(new Size(w, h));
            layer.Arrange(new Rect(0, 0, w, h));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(grid);
            rtb.Freeze();
            return rtb;
        }

        /// <summary>
        /// 钉在桌面：把当前标注成果导出成钉图窗口；从钉图进入编辑时写回原钉图（位置不变）。
        /// 钉图窗口不登记进窗口枚举，原始抓屏里天然包含它，后续截图会把它一起截进去。
        /// </summary>
        private void Pin()
        {
            CommitText();
            try
            {
                var shapes = CloneShapes(_shapes);
                var image = Export();
                if (_pin != null)
                {
                    _pin.Update(shapes, image);
                    _pinned = true;
                    _pin.Show();
                    Close();
                    return;
                }
                var pin = new ShotPinWindow(_bits, shapes, image, _origin);
                _pinned = true;
                pin.Show();
                Close();
            }
            catch (Exception ex)
            {
                Toast.ShowToast("钉在桌面失败：" + Toast.Shorten(ex.Message), ToastKind.Error, 4000);
            }
        }

        private void Copy()
        {
            try
            {
                var outp = Export();
                var data = new DataObject();
                data.SetData(DataFormats.Bitmap, outp);
                using (var ms = new MemoryStream())
                {
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(outp));
                    enc.Save(ms);
                    data.SetData("PNG", new MemoryStream(ms.ToArray()));
                }
                Clipboard.SetDataObject(data, true);
                Toast.ShowToast("已复制到剪贴板", ToastKind.Info, 1400);
            }
            catch (Exception ex)
            {
                try { Clipboard.SetImage(Export()); Toast.ShowToast("已复制到剪贴板", ToastKind.Info, 1400); }
                catch (Exception ex2) { Toast.ShowToast("复制失败：" + Toast.Shorten(ex2.Message), ToastKind.Error, 4000); }
                FatalLog.Log(ex, "截屏复制(增强格式)");
            }
        }

        private void Save()
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "保存截图",
                FileName = DateTime.Now.ToString("yyyy-MM-dd_HHmmss"),
                DefaultExt = ".png",
                Filter = "PNG 图片|*.png|JPEG 图片|*.jpg",
            };
            try
            {
                string last = CsvSettings.ShotSaveDirectory;
                if (!string.IsNullOrEmpty(last) && Directory.Exists(last)) dlg.InitialDirectory = last;
            }
            catch { }
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                var outp = Export();
                BitmapEncoder enc = dlg.FileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                    || dlg.FileName.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                    ? new JpegBitmapEncoder { QualityLevel = 95 }
                    : new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(outp));
                using (var fs = new FileStream(dlg.FileName, FileMode.Create, FileAccess.Write))
                    enc.Save(fs);
                CsvSettings.ShotSaveDirectory = System.IO.Path.GetDirectoryName(dlg.FileName) ?? "";
                Toast.ShowToast("已保存 " + System.IO.Path.GetFileName(dlg.FileName), ToastKind.Info, 1600);
            }
            catch (Exception ex)
            {
                Toast.ShowToast("保存失败：" + Toast.Shorten(ex.Message), ToastKind.Error, 5000);
            }
        }
    }
}
