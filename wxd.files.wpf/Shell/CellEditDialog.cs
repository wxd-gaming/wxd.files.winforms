using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;

namespace wxd.files.wpf
{
    /// <summary>
    /// 单元格编辑对话框（对齐 WinForms CellEditDialog）：非模态、800×600、RichTextBox、
    /// 顶部「默认格式/自动换行」分段、底部「保存（不关闭，显示已保存 HH:mm:ss）/关闭」、只读提示。
    /// </summary>
    public sealed class CellEditDialog : Window
    {
        private readonly RichTextBox _txt = new();
        private readonly TextBlock _lblSaveTime = new();
        private readonly TextBlock _lblReadOnly = new();
        private readonly ToggleButton _segDefault = new();
        private readonly ToggleButton _segWrap = new();
        private readonly Func<string, bool>? _onSave;
        private readonly bool _closeOnSave;

        public string CellValue
        {
            get
            {
                var text = new StringBuilder();
                bool firstBlock = true;
                foreach (Block block in _txt.Document.Blocks)
                {
                    if (!firstBlock) text.Append('\n');
                    firstBlock = false;
                    var blockText = new TextRange(block.ContentStart, block.ContentEnd).Text;
                    text.Append(blockText.Replace("\r\n", "\n").Replace("\r", "\n"));
                }
                return text.ToString();
            }
        }

        public CellEditDialog(string initialValue, int row, int col, string fileName = "", string colName = "",
            Func<string, bool>? onSave = null, bool readOnly = false, string readOnlyMessage = "",
            bool closeOnSave = false, string? customTitle = null)
        {
            _onSave = onSave;
            _closeOnSave = closeOnSave;

            Width = 800; Height = 600; MinWidth = 400; MinHeight = 300;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResize;
            ShowInTaskbar = false;
            SetResourceReference(StyleProperty, "TkWindow");

            // 标题
            if (!string.IsNullOrEmpty(customTitle))
            {
                Title = customTitle;
            }
            else
            {
                string colDisplay = string.IsNullOrEmpty(colName)
                    ? (col >= 0 && col < 26 ? ((char)('A' + col)).ToString() : $"Col{col}")
                    : colName;
                Title = !string.IsNullOrEmpty(fileName)
                    ? $"单元格编辑 — {Path.GetFileName(fileName)} — 列：{colDisplay}，第 {row + 1} 行"
                    : $"编辑单元格 — 行 {row + 1}  列 {colDisplay}({col})";
            }

            // 顶部：默认格式 / 自动换行 分段
            var top = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 4, 8, 4)
            };
            top.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            top.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            var seg = new StackPanel { Orientation = Orientation.Horizontal };
            _segDefault.Content = "默认格式";
            _segDefault.Style = (Style)FindResource("TkSegmentButton");
            _segWrap.Content = "自动换行";
            _segWrap.Style = (Style)FindResource("TkSegmentButton");
            _segDefault.IsChecked = true;
            _segDefault.Click += (_, _) => SetWrap(false);
            _segWrap.Click += (_, _) => SetWrap(true);
            seg.Children.Add(_segDefault);
            seg.Children.Add(_segWrap);
            top.Child = seg;

            // 编辑区：RichTextBox
            _txt.BorderThickness = new Thickness(0);
            _txt.AcceptsTab = true;
            _txt.IsReadOnly = readOnly;
            _txt.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _txt.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _txt.Document.PageWidth = 10000; // 默认不自动换行（宽页宽）
            _txt.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            _txt.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            _txt.SetResourceReference(Control.FontFamilyProperty, "Tk.FontCode");
            _txt.SetResourceReference(Control.FontSizeProperty, "Tk.FontSizeCode");
            _txt.SetResourceReference(TextBoxBase.CaretBrushProperty, "Tk.Text");
            _txt.SetResourceReference(TextBoxBase.SelectionBrushProperty, "Tk.Selection");
            _txt.SetResourceReference(TextBoxBase.SelectionTextBrushProperty, "Tk.SelectionText");
            SetDocumentText(_txt, initialValue);

            // 底部按钮条
            var bottom = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(8, 6, 8, 6)
            };
            bottom.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            bottom.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            var bar = new DockPanel();
            var btns = new StackPanel { Orientation = Orientation.Horizontal };
            _lblSaveTime.VerticalAlignment = VerticalAlignment.Center;
            _lblSaveTime.Margin = new Thickness(0, 0, 8, 0);
            _lblSaveTime.SetResourceReference(TextBlock.ForegroundProperty, "Tk.SuccessFg");
            var btnSave = new Button { Content = "保存", Style = (Style)FindResource("TkButton"), MinWidth = 76, IsEnabled = !readOnly };
            btnSave.Click += (_, _) =>
            {
                if (_closeOnSave)
                {
                    _onSave?.Invoke(CellValue);
                    DialogResult = true;
                    Close();
                }
                else
                {
                    bool saved = _onSave?.Invoke(CellValue) ?? false;
                    _lblSaveTime.Text = saved
                        ? $"已保存 {DateTime.Now:HH:mm:ss}"
                        : $"未保存 {DateTime.Now:HH:mm:ss}";
                    _lblSaveTime.SetResourceReference(TextBlock.ForegroundProperty, saved ? "Tk.SuccessFg" : "Tk.DangerFg");
                }
            };
            var btnClose = new Button { Content = closeOnSave && !string.IsNullOrEmpty(customTitle) ? "取消" : "关闭", Style = (Style)FindResource("TkGhostButton"), MinWidth = 76, Margin = new Thickness(8, 0, 0, 0) };
            btnClose.Click += (_, _) => Close();
            btns.Children.Add(_lblSaveTime);
            btns.Children.Add(btnSave);
            btns.Children.Add(btnClose);
            DockPanel.SetDock(btns, Dock.Right);

            _lblReadOnly.Text = readOnly ? readOnlyMessage : "";
            _lblReadOnly.VerticalAlignment = VerticalAlignment.Center;
            _lblReadOnly.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
            bar.Children.Add(btns);
            bar.Children.Add(_lblReadOnly);
            bottom.Child = bar;

            var root = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(top);
            root.Children.Add(bottom);
            root.Children.Add(_txt);
            Content = root;

            Loaded += (_, _) =>
            {
                _txt.Focus();
                if (!readOnly)
                {
                    var end = _txt.Document.ContentEnd;
                    _txt.Selection.Select(end, end);
                    _txt.ScrollToEnd();
                }
            };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            Theme.ApplyCaption(this);
        }

        private static void SetDocumentText(RichTextBox richTextBox, string? text)
        {
            var normalized = (text ?? "").Replace("\r\n", "\n").Replace("\r", "\n");
            richTextBox.Document.Blocks.Clear();
            foreach (var line in normalized.Split('\n'))
            {
                richTextBox.Document.Blocks.Add(string.IsNullOrEmpty(line)
                    ? new Paragraph()
                    : new Paragraph(new Run(line)));
            }
        }

        private void SetWrap(bool wrap)
        {
            _segDefault.IsChecked = !wrap;
            _segWrap.IsChecked = wrap;
            _txt.Document.PageWidth = wrap ? double.NaN : 10000;
            _txt.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _txt.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
    }
}
