using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using wxd.files.winforms;
using wxd.files.wpf.Plugins;

namespace wxd.files.wpf
{
    /// <summary>工具箱通用控件工厂与小常量（对齐 WinForms ToolPanelBase / ThemeField）。</summary>
    internal static class ToolUi
    {
        public const int Edge = 10;
        public const int Gap = 6;
        public const int Group = 14;
        public const int RowPad = 8;

        public static int RowH => Math.Max(20, Theme.P.ButtonHeight);

        public static Style Style(string key) => (Style)Application.Current.Resources[key];

        public static double FitWidth(string text, double minWidth = 52) => DialogUi.FitWidth(text, minWidth);

        /// <summary>按文字量宽的圆角按钮。</summary>
        public static Button MakeButton(string text, bool primary = false, Thickness? margin = null)
        {
            var b = new Button
            {
                Content = text,
                Width = FitWidth(text),
                Height = RowH,
                Margin = margin ?? new Thickness(0, 0, Gap, Gap),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            b.SetResourceReference(FrameworkElement.StyleProperty, primary ? "TkButton" : "TkGhostButton");
            return b;
        }

        public static Button MakeFlatButton(string text, Thickness? margin = null)
        {
            var b = MakeButton(text, primary: false, margin: margin);
            b.Padding = new Thickness(8, 0, 8, 0);
            return b;
        }

        public static ToolField MakeField(string placeholder, double width, Thickness? margin = null, double? height = null)
        {
            var f = new ToolField
            {
                Width = width,
                Height = height ?? RowH,
                Margin = margin ?? new Thickness(0, 0, Gap, Gap)
            };
            f.Placeholder = placeholder;
            return f;
        }

        public static CheckBox MakeCheckBox(string text, double top = 0)
        {
            var c = new CheckBox
            {
                Content = text,
                Margin = new Thickness(0, top, Gap, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            c.SetResourceReference(FrameworkElement.StyleProperty, "TkCheck");
            return c;
        }

        public static RadioButton MakeRadio(string text)
        {
            var r = new RadioButton
            {
                Content = text,
                Margin = new Thickness(0, 4, 14, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            r.SetResourceReference(FrameworkElement.StyleProperty, "TkRadio");
            return r;
        }

        public static ComboBox MakeCombo(double width, Thickness? margin = null, System.Collections.IEnumerable? items = null)
        {
            var combo = new ComboBox
            {
                Width = width,
                Height = RowH,
                MinHeight = RowH,
                Margin = margin ?? new Thickness(0, 0, Gap, Gap),
                VerticalAlignment = VerticalAlignment.Center
            };
            combo.SetResourceReference(FrameworkElement.StyleProperty, "TkCombo");
            if (items != null)
                foreach (var item in items) combo.Items.Add(item);
            return combo;
        }

        public static string ComboText(ComboBox combo) => combo.SelectedItem?.ToString() ?? "";

        /// <summary>等宽多行编辑器（BorderStyle=None：边框由外层 Bordered 提供）。</summary>
        public static TextBox MakeEditor(bool readOnly = false)
        {
            var box = new TextBox
            {
                AcceptsReturn = true,
                AcceptsTab = true,
                TextWrapping = TextWrapping.NoWrap,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(4),
                IsReadOnly = readOnly,
                MinHeight = 0,
                VerticalContentAlignment = VerticalAlignment.Top
            };
            box.SetResourceReference(FrameworkElement.StyleProperty, "TkInput");
            box.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            box.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            box.SetResourceReference(Control.FontFamilyProperty, "Tk.FontMono");
            box.SetResourceReference(Control.FontSizeProperty, "Tk.FontSizeMono");
            box.SetResourceReference(TextBoxBase.CaretBrushProperty, "Tk.Text");
            box.SetResourceReference(TextBoxBase.SelectionBrushProperty, "Tk.Selection");
            box.SetResourceReference(TextBoxBase.SelectionTextBrushProperty, "Tk.SelectionText");
            return box;
        }

        public static Border Bordered(UIElement content, Thickness? margin = null)
        {
            var bd = new Border
            {
                BorderThickness = new Thickness(1),
                Child = content,
                Margin = margin ?? new Thickness(0)
            };
            bd.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            bd.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            return bd;
        }

        public static TextBlock MakeHint(string text, Thickness? margin = null)
        {
            var tb = new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = margin ?? new Thickness(Edge, 0, Edge, 0)
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            return tb;
        }

        public static TextBlock MakeLabel(string text, bool muted = false, bool bold = false, Thickness? margin = null)
        {
            var tb = new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = margin ?? new Thickness(0)
            };
            if (bold) tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            else tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            tb.SetResourceReference(TextBlock.ForegroundProperty, muted ? "Tk.Muted" : "Tk.Text");
            return tb;
        }

        public static void SetErrorText(TextBlock tb, bool error)
        {
            tb.SetResourceReference(TextBlock.ForegroundProperty, error ? "Tk.DangerFg" : "Tk.Muted");
        }


        /// <summary>工具面板内容区底：壁纸开启时按 WinForms CardAlphaFor 叠较强窗色遮罩，避免整页透出壁纸看不清。</summary>
        public static void ApplyPanelBackdrop(Control target)
        {
            if (AppBackground.IsActive && Theme.Skin != UiSkin.Solid)
            {
                var c = AppBackground.Veil(Theme.P.Window, AppBackground.CardAlphaFor(Theme.P.Window));
                var b = new SolidColorBrush(c);
                b.Freeze();
                target.Background = b;
            }
            else
            {
                target.SetResourceReference(Control.BackgroundProperty, "Tk.Window");
            }
        }
        public static string FormatOffset(TimeSpan offset) =>
            (offset < TimeSpan.Zero ? "-" : "+")
            + Math.Abs(offset.Hours).ToString("D2", CultureInfo.InvariantCulture)
            + ":" + Math.Abs(offset.Minutes).ToString("D2", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 圆角输入框（对齐 WinForms ThemeField）：TkInput 模板 + 占位文案，Edit 直接供调用方挂事件/读写。
    /// 同时实现插件契约的 IPluginField，插件经 IUiFactory 拿到的是这个接口而不是宿主内部类型。
    /// </summary>
    internal sealed class ToolField : Grid, IPluginField
    {
        private readonly TextBlock _placeholder;
        private string _placeholderText = "";

        public TextBox Edit { get; }

        /// <summary>契约要求：承载输入框与占位文字的容器（就是自身）。</summary>
        public Grid Host => this;

        public string Placeholder
        {
            get => _placeholderText;
            set
            {
                _placeholderText = value ?? "";
                _placeholder.Text = _placeholderText;
                UpdatePlaceholder();
            }
        }

        public ToolField()
        {
            Edit = new TextBox
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(2, 0, 2, 0),
                MinHeight = 0,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            Edit.SetResourceReference(FrameworkElement.StyleProperty, "TkInput");
            Edit.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            Edit.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            Edit.SetResourceReference(TextBoxBase.CaretBrushProperty, "Tk.Text");
            Edit.SetResourceReference(TextBoxBase.SelectionBrushProperty, "Tk.Selection");
            Edit.SetResourceReference(TextBoxBase.SelectionTextBrushProperty, "Tk.SelectionText");
            Children.Add(Edit);

            _placeholder = new TextBlock
            {
                IsHitTestVisible = false,
                Margin = new Thickness(9, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _placeholder.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _placeholder.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _placeholder.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            Children.Add(_placeholder);

            Edit.TextChanged += (_, _) => UpdatePlaceholder();
        }

        private void UpdatePlaceholder()
            => _placeholder.Visibility = string.IsNullOrEmpty(Edit.Text) && _placeholderText.Length > 0
                ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>可横向排列或换行的工具栏面板（对齐 WinForms FlowLayoutPanel + WrapContents/AutoScroll）。</summary>
    internal sealed class ToolbarPanel : Panel
    {
        public bool WrapContents { get; set; }
        public bool AutoScroll { get; set; } = true;

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = 0, height = 0;
            if (!WrapContents)
            {
                foreach (UIElement child in InternalChildren)
                {
                    child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    width += child.DesiredSize.Width;
                    height = Math.Max(height, child.DesiredSize.Height);
                }
                return new Size(width, height);
            }

            double lineW = 0, lineH = 0, maxW = 0;
            double availW = double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : availableSize.Width;
            foreach (UIElement child in InternalChildren)
            {
                child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double cw = child.DesiredSize.Width;
                double ch = child.DesiredSize.Height;
                if (lineW > 0 && lineW + cw > availW)
                {
                    maxW = Math.Max(maxW, lineW);
                    height += lineH;
                    lineW = 0;
                    lineH = 0;
                }
                lineW += cw;
                lineH = Math.Max(lineH, ch);
            }
            maxW = Math.Max(maxW, lineW);
            height += lineH;
            return new Size(maxW, height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double x = 0, y = 0, lineH = 0;
            double width = finalSize.Width;
            foreach (UIElement child in InternalChildren)
            {
                var desired = child.DesiredSize;
                if (WrapContents && width > 0 && x > 0 && x + desired.Width > width)
                {
                    x = 0;
                    y += lineH;
                    lineH = 0;
                }
                child.Arrange(new Rect(x, y, desired.Width, desired.Height));
                x += desired.Width;
                lineH = Math.Max(lineH, desired.Height);
            }
            return finalSize;
        }
    }
}
