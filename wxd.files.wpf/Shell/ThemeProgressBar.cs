using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 主题进度条（对齐 WinForms ThemeProgressBar）：Surface 底 + Border 描边 + Accent 填充，
    /// 支持 0~100 百分比和来回扫的 Marquee 不确定态。
    /// </summary>
    internal sealed class ThemeProgressBar : FrameworkElement
    {
        private const int MarqueeInterval = 40;
        private const float MarqueeSweepSpeed = 0.012f;

        private readonly DispatcherTimer _marqueeTimer;
        private int _value;
        private bool _marquee;
        private float _marqueePos;
        private float _marqueeDir = 1f;

        public ThemeProgressBar()
        {
            _marqueeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(MarqueeInterval) };
            _marqueeTimer.Tick += (_, _) =>
            {
                _marqueePos += MarqueeSweepSpeed * _marqueeDir;
                if (_marqueePos > 1f) { _marqueePos = 1f; _marqueeDir = -1f; }
                if (_marqueePos < 0f) { _marqueePos = 0f; _marqueeDir = 1f; }
                InvalidateVisual();
            };
            Loaded += (_, _) =>
            {
                Theme.Changed += OnThemeChanged;
                if (_marquee) _marqueeTimer.Start();
                InvalidateVisual();
            };
            Unloaded += (_, _) =>
            {
                Theme.Changed -= OnThemeChanged;
                _marqueeTimer.Stop();
            };
        }

        private void OnThemeChanged() => InvalidateVisual();

        public int Value
        {
            get => _value;
            set
            {
                _value = Math.Clamp(value, 0, 100);
                InvalidateVisual();
            }
        }

        public bool Marquee
        {
            get => _marquee;
            set
            {
                if (_marquee == value) return;
                _marquee = value;
                if (_marquee) _marqueeTimer.Start();
                else _marqueeTimer.Stop();
                InvalidateVisual();
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;
            var p = Theme.P;

            var rect = new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1));
            double radius = Math.Min(p.Radius, h / 2f);
            var surface = new SolidColorBrush(p.Surface);
            surface.Freeze();
            var border = new SolidColorBrush(p.Border);
            border.Freeze();
            dc.DrawRoundedRectangle(surface, new Pen(border, 1f), rect, radius, radius);

            // 色块往里缩一点，免得顶到端头的弧上
            var inner = Rect.Inflate(rect, -2, -2);
            if (inner.Width <= 2 || inner.Height <= 2) return;
            double fillRadius = Math.Max(1, radius - 2);
            var accent = new SolidColorBrush(p.Accent);
            accent.Freeze();

            if (_marquee)
            {
                const double span = 0.28;
                double start = _marqueePos * (1 - span);
                dc.DrawRoundedRectangle(accent, null,
                    new Rect(inner.X + start * inner.Width, inner.Y, span * inner.Width, inner.Height),
                    fillRadius, fillRadius);
                return;
            }

            double ratio = _value / 100.0;
            if (ratio <= 0) return;
            dc.DrawRoundedRectangle(accent, null,
                new Rect(inner.X, inner.Y, inner.Width * ratio, inner.Height),
                fillRadius, fillRadius);
        }
    }
}
