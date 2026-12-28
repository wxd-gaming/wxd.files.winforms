using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 编码页签（对齐 WinForms EncodingToolPanel）：左输入右输出，
    /// Unicode/UTF-8 Hex/Base64/URL/HTML 编解码 + MD5/SHA256 哈希 + 文件/文件夹 MD5。
    /// </summary>
    internal sealed class EncodingToolPanel : ToolPanelBase
    {
        private readonly TextBox _input = MakeEditor();
        private readonly TextBox _output = MakeEditor(readOnly: true);
        private readonly CheckBox _asciiOnly;
        private readonly CheckBox _upper;
        private readonly Button _swap;
        private readonly Grid _splitGrid;
        private readonly ColumnDefinition _leftCol;
        private readonly ColumnDefinition _rightCol;
        private bool _folderHashing;

        internal EncodingToolPanel()
        {
            System.Windows.Automation.AutomationProperties.SetAutomationId(_input, "encInput");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_output, "encOutput");
            TopScroll.Height = 84;
            Top.WrapContents = true;
            TopScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            TopScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;

            AddButton("Unicode 转义", (_, _) => Run(text => TextToolResult.Ok(
                EncodingToolEngine.EscapeUnicode(text, _asciiOnly.IsChecked == true)), "Unicode 转义"), primary: true);
            AddButton("Unicode 还原", (_, _) =>
                Run(EncodingToolEngine.UnescapeUnicode, "Unicode 还原"));
            _asciiOnly = AddCheckBox("仅转义非 ASCII");

            AddButton("UTF-8 Hex", (_, _) => Run(text => TextToolResult.Ok(
                EncodingToolEngine.ToUtf8Hex(text)), "UTF-8 Hex"));
            AddButton("Hex → 文本", (_, _) =>
                Run(EncodingToolEngine.FromUtf8Hex, "Hex 转文本"));
            AddButton("Base64 编码", (_, _) => Run(text => TextToolResult.Ok(
                EncodingToolEngine.ToBase64(text)), "Base64 编码"));
            AddButton("Base64 解码", (_, _) =>
                Run(EncodingToolEngine.FromBase64, "Base64 解码"));
            AddButton("URL 编码", (_, _) => Run(text => TextToolResult.Ok(
                EncodingToolEngine.UrlEncode(text)), "URL 编码"));
            AddButton("URL 解码", (_, _) => Run(text => TextToolResult.Ok(
                EncodingToolEngine.UrlDecode(text)), "URL 解码"));
            AddButton("HTML 编码", (_, _) => Run(text => TextToolResult.Ok(
                EncodingToolEngine.HtmlEncode(text)), "HTML 编码"));
            AddButton("HTML 解码", (_, _) => Run(text => TextToolResult.Ok(
                EncodingToolEngine.HtmlDecode(text)), "HTML 解码"));
            AddButton("MD5", (_, _) =>
                RunHash(text => HashToolEngine.Md5Hex(text, _upper.IsChecked == true), "MD5"));
            AddButton("SHA256", (_, _) =>
                RunHash(text => HashToolEngine.Sha256Hex(text, _upper.IsChecked == true), "SHA256"));
            _upper = AddCheckBox("大写输出");
            AddButton("文件 MD5", (_, _) => PickFileMd5());
            AddButton("文件夹 MD5", (_, _) => PickFolderMd5());
            AddButton("复制结果", (_, _) => CopyToClipboard(_output.Text));

            _swap = new Button
            {
                Content = "⇄",
                Width = 30,
                Height = 30,
                Padding = new Thickness(0),
                MinHeight = 0,
                MinWidth = 0,
                FontFamily = new FontFamily("Segoe UI Symbol"),
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "左右交换"
            };
            _swap.SetResourceReference(FrameworkElement.StyleProperty, "TkButton");
            _swap.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            _swap.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            _swap.SetResourceReference(Control.BorderBrushProperty, "Tk.Border");
            _swap.Click += (_, _) =>
            {
                string input = _input.Text;
                _input.Text = _output.Text;
                _output.Text = input;
                SetStatus("已交换左右两侧内容");
            };

            _leftCol = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 25 };
            _rightCol = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 25 };
            _splitGrid = new Grid();
            _splitGrid.ColumnDefinitions.Add(_leftCol);
            _splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            _splitGrid.ColumnDefinitions.Add(_rightCol);
            _splitGrid.SizeChanged += (_, _) => ApplySplitterLayout();

            var leftBorder = Bordered(_input);
            var rightBorder = Bordered(_output);
            Grid.SetColumn(leftBorder, 0);
            Grid.SetColumn(rightBorder, 2);
            _splitGrid.Children.Add(leftBorder);
            _splitGrid.Children.Add(rightBorder);

            var splitter = new GridSplitter
            {
                Width = 6,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                ResizeDirection = GridResizeDirection.Columns,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext
            };
            splitter.SetResourceReference(Control.BackgroundProperty, "Tk.Divider");
            Grid.SetColumn(splitter, 1);
            _splitGrid.Children.Add(splitter);

            Panel.SetZIndex(_swap, 1);
            Grid.SetColumnSpan(_swap, 3);
            _splitGrid.Children.Add(_swap);

            FinishChrome(_splitGrid);
            Loaded += (_, _) => ApplySplitterLayout();

            SetStatus("左边输入、右边输出；中间按钮可左右交换，MD5 / SHA256 按 UTF-8 取字节");
        }

        private void ApplySplitterLayout()
        {
            double width = _splitGrid.ActualWidth;
            if (width < 120) return;
            double min = Math.Min(180, Math.Max(25, (width - 6) / 3));
            _leftCol.MinWidth = min;
            _rightCol.MinWidth = min;
        }

        protected override void OnThemeChangedCore()
        {
            _swap.Width = 30;
            _swap.Height = 30;
        }

        private void Run(Func<string, TextToolResult> transform, string action)
        {
            if (_input.Text.Length == 0)
            {
                SetStatus("请先在左侧输入内容", error: true);
                return;
            }

            var result = transform(_input.Text);
            if (!result.Success)
            {
                SetStatus(result.Error ?? "转换失败", error: true);
                return;
            }

            _output.Text = result.Text;
            _output.CaretIndex = 0;
            _output.SelectionLength = 0;
            _output.ScrollToHome();
            SetStatus($"{action} · 输出 {result.Text.Length} 字符");
        }

        // 哈希和编码不同：空文本也有摘要（UTF-8 0 字节），不做非空校验
        private void RunHash(Func<string, string> hash, string label)
        {
            string text = _input.Text;
            string result = hash(text);
            _output.Text = result;
            _output.CaretIndex = 0;
            _output.SelectionLength = 0;
            _output.ScrollToHome();
            SetStatus(text.Length == 0
                ? $"空文本也有{label}（UTF-8 0 字节）"
                : $"{label} · 输出 {result.Length} 字符");
        }

        private void PickFileMd5()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "选择文件计算 MD5" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

            try
            {
                string hex = HashToolEngine.FileMd5Hex(dialog.FileName, _upper.IsChecked == true);
                var info = new FileInfo(dialog.FileName);
                _output.Text = string.Join(Environment.NewLine,
                    "文件   : " + dialog.FileName,
                    "MD5    : " + hex,
                    $"大小   : {info.Length:N0} 字节");
                _output.CaretIndex = 0;
                _output.SelectionLength = 0;
                _output.ScrollToHome();
                SetStatus("已计算文件 MD5");
            }
            catch (Exception ex)
            {
                SetStatus("读取失败：" + ex.Message, error: true);
            }
        }

        private async void PickFolderMd5()
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "选择文件夹计算 MD5" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

            if (_folderHashing)
            {
                SetStatus("上一次文件夹计算还在进行，请稍等", error: true);
                return;
            }
            _folderHashing = true;
            string root = dialog.FolderName;
            bool upper = _upper.IsChecked == true;
            SetStatus("正在逐个文件计算 MD5…");
            try
            {
                // 后台线程逐文件流式计算，避免大文件夹卡住界面；无权限的文件跳过并计数
                var (lines, files, totalBytes, failed) = await Task.Run(() =>
                {
                    var list = new List<string>();
                    int count = 0;
                    long bytes = 0;
                    int errors = 0;
                    var options = new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        IgnoreInaccessible = true
                    };
                    foreach (string path in Directory.EnumerateFiles(root, "*", options))
                    {
                        string rel = Path.GetRelativePath(root, path);
                        string hex;
                        try
                        {
                            hex = HashToolEngine.FileMd5Hex(path, upper);
                            bytes += new FileInfo(path).Length;
                        }
                        catch (Exception)
                        {
                            list.Add(rel + " : 读取失败");
                            errors++;
                            continue;
                        }
                        list.Add(rel + " : " + hex);
                        count++;
                    }
                    list.Sort(StringComparer.OrdinalIgnoreCase);
                    return (list, count, bytes, errors);
                });

                var all = new List<string>
                {
                    "文件夹 : " + root,
                    $"共 {files} 个文件，{totalBytes:N0} 字节"
                        + (failed > 0 ? $"，{failed} 个读取失败" : ""),
                    ""
                };
                all.AddRange(lines);
                _output.Text = string.Join(Environment.NewLine, all);
                _output.CaretIndex = 0;
                _output.SelectionLength = 0;
                _output.ScrollToHome();
                SetStatus(files == 0
                    ? "文件夹里没有文件"
                    : $"文件夹 MD5 完成 · {files} 个文件" + (failed > 0 ? $"，{failed} 个失败" : ""));
            }
            catch (Exception ex)
            {
                SetStatus("文件夹读取失败：" + ex.Message, error: true);
            }
            finally
            {
                _folderHashing = false;
            }
        }
    }
}
