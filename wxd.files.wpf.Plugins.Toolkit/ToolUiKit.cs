using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace wxd.files.wpf
{
    /// <summary>
    /// 工具面板的控件工厂垫片：能转发到契约 <c>IUiFactory</c> 的一律转发（外观与宿主完全一致），
    /// 契约里没有的小常量与两三个纯函数在本地补齐。
    /// 调用形状与宿主 <c>ToolUi</c> 相同，迁过来的面板代码不用改。
    /// </summary>
    internal static class ToolUi
    {
        public const int Edge = 10;
        public const int Gap = 6;
        public const int Group = 14;
        public const int RowPad = 8;

        public static int RowH => Host.Services.Ui.RowHeight;

        public static Style Style(string key) => Host.Services.Ui.Style(key);

        public static double FitWidth(string text, double minWidth = 52) => Host.Services.Ui.FitWidth(text, minWidth);

        public static Button MakeButton(string text, bool primary = false, Thickness? margin = null)
            => Host.Services.Ui.MakeButton(text, primary, margin);

        public static Button MakeFlatButton(string text, Thickness? margin = null)
            => Host.Services.Ui.MakeFlatButton(text, margin);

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

        public static CheckBox MakeCheckBox(string text, double top = 0) => Host.Services.Ui.MakeCheckBox(text, top);

        public static RadioButton MakeRadio(string text) => Host.Services.Ui.MakeRadio(text);

        public static ComboBox MakeCombo(double width, Thickness? margin = null, System.Collections.IEnumerable? items = null)
            => Host.Services.Ui.MakeCombo(width, margin, items);

        public static string ComboText(ComboBox combo) => combo.SelectedItem?.ToString() ?? "";

        public static TextBox MakeEditor(bool readOnly = false) => Host.Services.Ui.MakeEditor(readOnly);

        public static Border Bordered(UIElement content, Thickness? margin = null) => Host.Services.Ui.Bordered(content, margin);

        public static TextBlock MakeHint(string text, Thickness? margin = null) => Host.Services.Ui.MakeHint(text, margin);

        public static TextBlock MakeLabel(string text, bool muted = false, bool bold = false, Thickness? margin = null)
            => Host.Services.Ui.MakeLabel(text, muted, bold, margin);

        public static void SetErrorText(TextBlock tb, bool error) => Host.Services.Ui.SetErrorText(tb, error);

        /// <summary>面板内容区底：宿主实现里含壁纸遮罩规则，插件不自绘。</summary>
        public static void ApplyPanelBackdrop(Control target) => Host.Services.Ui.ApplyPanelBackdrop(target);

        public static string FormatOffset(TimeSpan offset) =>
            (offset < TimeSpan.Zero ? "-" : "+")
            + Math.Abs(offset.Hours).ToString("D2", CultureInfo.InvariantCulture)
            + ":" + Math.Abs(offset.Minutes).ToString("D2", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 圆角输入框：TkInput 模板 + 占位文案，Edit 直接供调用方挂事件/读写。
    /// 与宿主 ToolField 同构——宿主那份是 internal，插件只能自带一份（样式资源键是宿主全局的，外观一致）。
    /// </summary>
    internal sealed class ToolField : Grid
    {
        private readonly TextBlock _placeholder;
        private string _placeholderText = "";

        public TextBox Edit { get; }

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

    /// <summary>可横向排列或换行的工具栏面板（宿主同名控件的插件副本）。</summary>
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
