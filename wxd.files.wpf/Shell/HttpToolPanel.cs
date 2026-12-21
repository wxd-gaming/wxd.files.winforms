using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// HTTP 页签（对齐 WinForms HttpToolPanel）：左已保存请求列表 + 右请求详情，
    /// 五页签 参数/请求头/响应/请求/响应头，支持单次请求与并发压测。
    /// </summary>
    internal sealed class HttpToolPanel : ToolPanelBase
    {
        private static readonly HttpClient Client = new(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        })
        { Timeout = TimeSpan.FromSeconds(30) };

        internal static readonly string[] CommonHeaderKeys =
        {
            "Accept", "Accept-Encoding", "Accept-Language", "Authorization", "Cache-Control",
            "Connection", "Content-Encoding", "Content-Length", "Content-Type", "Cookie",
            "Host", "If-None-Match", "Origin", "Referer", "User-Agent",
            "X-Forwarded-For", "X-Requested-With"
        };

        private static readonly Dictionary<string, string[]> ValueSuggestions = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Content-Type"] = new[] { "multipart/form-data", "application/x-www-form-urlencoded", "application/json", "text/plain", "application/xml" },
            ["User-Agent"] = new[] { "Mozilla/5.0 (Windows NT 10.0; Win64; x64)", "PostmanRuntime/7.42.0" },
            ["Accept"] = new[] { "*/*", "application/json", "text/html" },
            ["Accept-Language"] = new[] { "zh-CN", "en-US" },
            ["Accept-Encoding"] = new[] { "gzip, deflate", "identity" },
        };

        private static readonly string[] BodyTypeValues =
            { "", "application/json", "application/x-www-form-urlencoded", "multipart/form-data" };

        private readonly ComboBox _method;
        private readonly ComboBox _encoding;
        private readonly ToolField _url;
        private readonly ToolField _count;
        private readonly ToolField _threads;
        private readonly ListBox _savedList = new();
        private readonly TextBox _saveName = new();
        private readonly List<SavedHttpRequest> _saved = new();
        private readonly TabControl _inputTabs = new();
        private readonly RadioButton[] _bodyType = new RadioButton[4];
        private readonly StackPanel _bodyTypeRow = new() { Orientation = Orientation.Horizontal };
        private readonly RowDefinition _bodyTypeRowDef = new() { Height = new GridLength(30) };
        private readonly Grid _paramsPane = new();
        private readonly KeyValueGrid _params = new(editable: true, automationPrefix: "httpParam", allowFile: true);
        private readonly KeyValueGrid _headers = new(editable: true, suggestHeaders: true, automationPrefix: "httpHeader");
        private readonly KeyValueGrid _reqHeaders = new(editable: false, automationPrefix: "httpReqHeader");
        private readonly KeyValueGrid _respHeaders = new(editable: false, automationPrefix: "httpRespHeader");
        private readonly TextBox _bodyText = ToolUi.MakeEditor();
        private readonly Border _bodyBorder;
        private readonly Border _paramsBorder;
        private readonly TextBlock _noneHint;
        private readonly TextBlock _noBodyHint;
        private readonly TextBlock _respMeta;
        private readonly TextBox _reqLine = MakeEditor(readOnly: true);
        private readonly TextBox _reqBody = MakeEditor(readOnly: true);
        private readonly TextBox _respBody = MakeEditor(readOnly: true);
        private readonly Button _sendButton;
        private readonly Button _saveButton;
        private readonly Button _deleteButton;
        private bool _sending;
        private bool _savedUpdating;
        private bool _loadingSaved;

        internal HttpToolPanel()
        {
            _method = ToolUi.MakeCombo(86, new Thickness(0, 0, ToolUi.Gap, 0),
                new object[] { "GET", "POST", "PUT", "DELETE" });
            _method.SelectedIndex = 0;
            System.Windows.Automation.AutomationProperties.SetAutomationId(_method, "httpMethod");
            Top.Children.Add(_method);

            _url = AddField("https://example.com/api", 400);

            Top.Children.Add(MakeTopLabel("次数"));
            System.Windows.Automation.AutomationProperties.SetAutomationId(_url.Edit, "httpUrl");
            _count = AddField("1", 44);
            System.Windows.Automation.AutomationProperties.SetAutomationId(_count.Edit, "httpCount");
            _count.Edit.Text = "1";
            Top.Children.Add(MakeTopLabel("线程"));
            _threads = AddField("1", 44);
            System.Windows.Automation.AutomationProperties.SetAutomationId(_threads.Edit, "httpThreads");
            _threads.Edit.Text = "1";

            _encoding = ToolUi.MakeCombo(76, new Thickness(0), new object[] { "UTF-8", "GBK", "GB18030" });
            _encoding.SelectedIndex = 0;
            System.Windows.Automation.AutomationProperties.SetAutomationId(_encoding, "httpEncoding");

            _sendButton = AddButton("发送", (_, _) => SendRequest(), primary: true);
            AddButton("格式化响应", (_, _) => PrettyPrintResponse());
            AddButton("复制结果", (_, _) => CopyToClipboard(_respBody.Text));

            _saveButton = ToolUi.MakeButton("保存", false, new Thickness(0, 0, ToolUi.Gap, ToolUi.Gap));
            _deleteButton = ToolUi.MakeButton("删除", false, new Thickness(0, 0, ToolUi.Gap, ToolUi.Gap));
            _saveButton.Click += (_, _) => SaveCurrent();
            _deleteButton.Click += (_, _) => DeleteSaved();

            _bodyBorder = ToolUi.Bordered(_bodyText, new Thickness(ToolUi.Edge, 0, ToolUi.Edge, ToolUi.Gap));
            _paramsBorder = ToolUi.Bordered(_params, new Thickness(ToolUi.Edge, 0, ToolUi.Edge, ToolUi.Gap));

            // ==================== 左侧：已保存列表 ====================
            _savedList.BorderThickness = new Thickness(0);
            _savedList.Background = Brushes.Transparent;
            _savedList.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            _savedList.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            _savedList.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            _savedList.ItemContainerStyle = BuildSavedItemStyle();
            _savedList.SelectionChanged += (_, _) => LoadSavedSelection();

            System.Windows.Automation.AutomationProperties.SetAutomationId(_saveName, "httpSaveName");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_respBody, "httpRespBody");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_reqLine, "httpReqLine");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_reqBody, "httpReqBody");
            _saveName.BorderThickness = new Thickness(0);
            _saveName.Padding = new Thickness(4, 0, 4, 0);
            _saveName.MinHeight = 0;
            _saveName.VerticalContentAlignment = VerticalAlignment.Center;
            _saveName.SetResourceReference(FrameworkElement.StyleProperty, "TkInput");
            _saveName.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            _saveName.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            _saveName.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            _saveName.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");

            var savedPane = new Grid();
            savedPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
            savedPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            savedPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ToolUi.RowH + ToolUi.Gap) });
            var savedHint = ToolUi.MakeHint("已保存（点击加载；输入名称后保存）", new Thickness(ToolUi.Edge, 4, ToolUi.Edge, 0));
            savedHint.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(savedHint, 0);
            savedPane.Children.Add(savedHint);
            var savedBorder = ToolUi.Bordered(_savedList, new Thickness(ToolUi.Edge, 0, ToolUi.Gap, ToolUi.Gap));
            Grid.SetRow(savedBorder, 1);
            savedPane.Children.Add(savedBorder);

            var saveRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(ToolUi.Edge, 0, 0, 0)
            };
            var nameBorder = ToolUi.Bordered(_saveName, new Thickness(0, 0, ToolUi.Gap, ToolUi.Gap));
            nameBorder.Width = 80;
            nameBorder.Height = ToolUi.RowH;
            saveRow.Children.Add(nameBorder);
            saveRow.Children.Add(_saveButton);
            saveRow.Children.Add(_deleteButton);
            Grid.SetRow(saveRow, 2);
            savedPane.Children.Add(saveRow);

            // ==================== 右侧：五页签 ====================
            _inputTabs.SetResourceReference(FrameworkElement.StyleProperty, "TkToolTabs");
            _inputTabs.SetResourceReference(Control.BackgroundProperty, "Tk.Window");

            // 参数页：请求体按类型给对应编辑器，只有 multipart 用键值网格
            _paramsPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
            _paramsPane.RowDefinitions.Add(_bodyTypeRowDef);
            _paramsPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var paramsHint = ToolUi.MakeHint("请求体整段编辑、按原文发送；查询参数直接写在上面的 URL 里");
            paramsHint.VerticalAlignment = VerticalAlignment.Center;
            paramsHint.Margin = new Thickness(ToolUi.Edge, 0, ToolUi.Edge, 0);
            Grid.SetRow(paramsHint, 0);
            _paramsPane.Children.Add(paramsHint);
            System.Windows.Automation.AutomationProperties.SetAutomationId(_bodyText, "httpBodyText");

            string[] bodyTypeLabels = { "none", "application/json", "x-www-form-urlencoded", "multipart/form-data" };
            _bodyTypeRow.Margin = new Thickness(ToolUi.Edge, 6, 0, 0);
            _bodyTypeRow.VerticalAlignment = VerticalAlignment.Top;
            for (int i = 0; i < bodyTypeLabels.Length; i++)
            {
                var radio = ToolUi.MakeRadio(bodyTypeLabels[i]);
                radio.GroupName = "httpBodyType";
                radio.Margin = new Thickness(0, 0, 14, 0);
                _bodyType[i] = radio;
                _bodyTypeRow.Children.Add(radio);
            }
            _bodyType[1].IsChecked = true;
            foreach (var radio in _bodyType)
                radio.Checked += (_, _) => UpdateBodyEditor();
            Grid.SetRow(_bodyTypeRow, 1);
            _paramsPane.Children.Add(_bodyTypeRow);

            var paramsHost = new Grid();
            paramsHost.Children.Add(_bodyBorder);
            paramsHost.Children.Add(_paramsBorder);
            _noneHint = MakeHint("none：不带请求体。要发原文就切 x-www-form-urlencoded，并在请求头里手写 Content-Type");
            _noneHint.TextAlignment = TextAlignment.Center;
            _noneHint.TextWrapping = TextWrapping.Wrap;
            _noneHint.HorizontalAlignment = HorizontalAlignment.Stretch;
            _noneHint.VerticalAlignment = VerticalAlignment.Center;
            _noneHint.Visibility = Visibility.Collapsed;
            paramsHost.Children.Add(_noneHint);
            _noBodyHint = MakeHint("GET / DELETE 不组请求体，参数直接写在 URL 的 ? 后面");
            _noBodyHint.TextAlignment = TextAlignment.Center;
            _noBodyHint.TextWrapping = TextWrapping.Wrap;
            _noBodyHint.HorizontalAlignment = HorizontalAlignment.Stretch;
            _noBodyHint.VerticalAlignment = VerticalAlignment.Center;
            _noBodyHint.Visibility = Visibility.Collapsed;
            paramsHost.Children.Add(_noBodyHint);
            Grid.SetRow(paramsHost, 2);
            _paramsPane.Children.Add(paramsHost);

            // 请求头页
            var headersPane = new Grid();
            headersPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
            headersPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var headersHintRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            var headersHint = MakeHint("请求头（键、值可下拉选择，也可自定义）");
            headersHint.Margin = new Thickness(ToolUi.Edge, 0, ToolUi.Gap, 0);
            headersHintRow.Children.Add(headersHint);
            var encHint = MakeHint("编码");
            encHint.Margin = new Thickness(0, 0, ToolUi.Gap, 0);
            headersHintRow.Children.Add(encHint);
            headersHintRow.Children.Add(_encoding);
            Grid.SetRow(headersHintRow, 0);
            headersPane.Children.Add(headersHintRow);
            var headersBorder = ToolUi.Bordered(_headers, new Thickness(ToolUi.Edge, 0, ToolUi.Edge, ToolUi.Gap));
            Grid.SetRow(headersBorder, 1);
            headersPane.Children.Add(headersBorder);

            var paramsTab = MakeTab("参数 (Params)", _paramsPane);
            var headersTab = MakeTab("请求头 (Headers)", headersPane);
            _inputTabs.Items.Add(paramsTab);
            _inputTabs.Items.Add(headersTab);
            _method.SelectionChanged += (_, _) => UpdateBodyEditor();
            UpdateBodyEditor();

            // 响应页
            _respBody.Text = "";
            var respBorder = ToolUi.Bordered(_respBody, new Thickness(ToolUi.Edge, 0, ToolUi.Edge, ToolUi.Edge));
            var responseTab = MakeTab("响应", respBorder);

            // 请求页
            var reqLayout = new Grid();
            reqLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
            reqLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
            reqLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(110) });
            reqLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
            reqLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var reqLineBorder = ToolUi.Bordered(_reqLine, new Thickness(ToolUi.Edge, 0, ToolUi.Edge, ToolUi.Gap));
            Grid.SetRow(reqLineBorder, 0);
            reqLayout.Children.Add(reqLineBorder);
            var reqHeadHint = MakeHint("发送的请求头（Content-Type 为实际发送值，multipart 含 boundary）");
            reqHeadHint.Margin = new Thickness(ToolUi.Edge, 0, ToolUi.Edge, 0);
            Grid.SetRow(reqHeadHint, 1);
            reqLayout.Children.Add(reqHeadHint);
            _reqHeaders.Margin = new Thickness(ToolUi.Edge, 2, ToolUi.Edge, ToolUi.Gap);
            Grid.SetRow(_reqHeaders, 2);
            reqLayout.Children.Add(_reqHeaders);
            var reqBodyHint = MakeHint("请求体");
            reqBodyHint.Margin = new Thickness(ToolUi.Edge, 0, ToolUi.Edge, 0);
            Grid.SetRow(reqBodyHint, 3);
            reqLayout.Children.Add(reqBodyHint);
            var reqBodyBorder = ToolUi.Bordered(_reqBody, new Thickness(ToolUi.Edge, 0, ToolUi.Edge, ToolUi.Edge));
            Grid.SetRow(reqBodyBorder, 4);
            reqLayout.Children.Add(reqBodyBorder);
            var requestTab = MakeTab("请求", reqLayout);

            // 响应头页
            var respHeadLayout = new Grid();
            respHeadLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
            respHeadLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _respMeta = MakeHint("");
            _respMeta.Margin = new Thickness(ToolUi.Edge, 4, ToolUi.Edge, 0);
            Grid.SetRow(_respMeta, 0);
            respHeadLayout.Children.Add(_respMeta);
            _respHeaders.Margin = new Thickness(ToolUi.Edge, 2, ToolUi.Edge, ToolUi.Gap);
            Grid.SetRow(_respHeaders, 1);
            respHeadLayout.Children.Add(_respHeaders);
            var respHeadTab = MakeTab("响应头", respHeadLayout);

            _inputTabs.Items.Add(responseTab);
            _inputTabs.Items.Add(requestTab);
            _inputTabs.Items.Add(respHeadTab);

            var content = new Grid { Margin = new Thickness(ToolUi.Edge, 0, ToolUi.Edge, ToolUi.Gap) };
            content.Children.Add(_inputTabs);

            // ==================== 左右分栏 ====================
            var rootGrid = new Grid();
            rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(218), MinWidth = 170 });
            rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(savedPane, 0);
            rootGrid.Children.Add(savedPane);
            var splitter = new GridSplitter
            {
                Width = 4,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                ResizeDirection = GridResizeDirection.Columns,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext
            };
            splitter.SetResourceReference(Control.BackgroundProperty, "Tk.Border");
            Grid.SetColumn(splitter, 1);
            rootGrid.Children.Add(splitter);
            Grid.SetColumn(content, 2);
            rootGrid.Children.Add(content);

            FinishChrome(rootGrid);

            LoadSavedFile();

            SetStatus("GET 参数拼 URL，POST / PUT 按 Content-Type 组请求体；次数 > 1 按线程数并发并统计 QPS，30 秒超时；「识别输入」可把 a=1&b=2 或两层 JSON 拆成参数行");
        }

        private static TextBlock MakeTopLabel(string text)
        {
            var tb = ToolUi.MakeLabel(text, muted: true, margin: new Thickness(ToolUi.Gap, 0, 2, ToolUi.Gap));
            tb.Height = ToolUi.RowH;
            tb.TextTrimming = TextTrimming.None;
            return tb;
        }

        private static TextBlock MakeHint(string text)
        {
            var tb = new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            return tb;
        }

        private static TabItem MakeTab(string header, object content)
        {
            var tab = new TabItem
            {
                Header = header,
                Content = content,
                Width = 132,
                Height = 26
            };
            tab.SetResourceReference(FrameworkElement.StyleProperty, "TkToolTabItemLeft");
            return tab;
        }

        private static Style BuildSavedItemStyle()
        {
            var style = new Style(typeof(ListBoxItem));
            style.Setters.Add(new Setter(FrameworkElement.HeightProperty, 24.0));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4, 0, 4, 0)));
            style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Tk.Text")));
            var template = new ControlTemplate(typeof(ListBoxItem));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            template.VisualTree = bd;
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            var trSel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            trSel.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Tk.Selection")));
            trSel.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Tk.SelectionText")));
            style.Triggers.Add(trSel);
            return style;
        }

        protected override void OnThemeChangedCore()
        {
            foreach (var b in new[] { _saveButton, _deleteButton })
            {
                string text = b.Content as string ?? "";
                b.Width = ToolUi.FitWidth(text);
                b.Height = ToolUi.RowH;
            }
        }

        private int BodyTypeIndex()
        {
            for (int i = 0; i < _bodyType.Length; i++)
                if (_bodyType[i].IsChecked == true) return i;
            return 0;
        }

        /// <summary>按方法 + 请求体类型切换编辑器：JSON / 表单用整段文本框，multipart 用键值网格。</summary>
        private void UpdateBodyEditor()
        {
            bool isBodyMethod = ToolUi.ComboText(_method) is "POST" or "PUT";
            _bodyTypeRow.Visibility = isBodyMethod ? Visibility.Visible : Visibility.Collapsed;
            _bodyTypeRowDef.Height = new GridLength(isBodyMethod ? 30 : 0);
            int index = BodyTypeIndex();
            _noBodyHint.Visibility = isBodyMethod ? Visibility.Collapsed : Visibility.Visible;
            _noneHint.Visibility = isBodyMethod && index == 0 ? Visibility.Visible : Visibility.Collapsed;
            _bodyBorder.Visibility = isBodyMethod && (index == 1 || index == 2) ? Visibility.Visible : Visibility.Collapsed;
            _paramsBorder.Visibility = isBodyMethod && index == 3 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ==================== 请求 ====================


        /// <summary>参数网格当前行转成组体用的行：手填的行 Kind 为空，按字符串发（行为与旧版一致）。</summary>
        private List<HttpParamRow> HttpParamRows()
        {
            var rows = new List<HttpParamRow>();
            foreach (var r in _params.GetRows())
                rows.Add(new HttpParamRow(r.Key, r.Value, r.Depth, r.Tag is HttpParamKind kind ? kind : HttpParamKind.Text, r.IsFile));
            return rows;
        }

        /// <summary>multipart 的段：来自键值网格，文本段直接取值，文件段取路径读字节。</summary>
        private sealed class Segment
        {
            internal string Name = "";
            internal string Text = "";
            internal bool IsFile;
            internal string FileName = "";
            internal string FileMime = "";
            internal byte[]? FileBytes;
        }

        /// <summary>一段 multipart 的字段名 + 内容；文件段缺文件时返回 null 并给出原因。</summary>
        private List<Segment>? BuildSegments(out string? error)
        {
            error = null;
            var segments = new List<Segment>();
            foreach (var pair in HttpToolEngine.SendablePairs(HttpParamRows()))
            {
                var segment = new Segment { Name = pair.Key, IsFile = pair.Value.IsFile };
                if (segment.IsFile)
                {
                    string path = pair.Value.Value.Trim().Trim('"');
                    if (path.Length == 0 || !File.Exists(path))
                    {
                        error = $"文件段 {pair.Key} 的路径不存在：{(path.Length == 0 ? "(空)" : path)}";
                        return null;
                    }
                    try { segment.FileBytes = File.ReadAllBytes(path); }
                    catch (Exception ex)
                    {
                        error = $"文件段 {pair.Key} 读不出来：{ex.Message}";
                        return null;
                    }
                    segment.FileName = Path.GetFileName(path);
                    segment.FileMime = MimeOf(path);
                }
                else segment.Text = pair.Value.Value;
                segments.Add(segment);
            }
            return segments;
        }

        private static string MimeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".txt" or ".log" => "text/plain",
            ".json" => "application/json",
            ".csv" => "text/csv",
            ".xml" => "application/xml",
            ".zip" => "application/zip",
            ".gz" => "application/gzip",
            ".pdf" => "application/pdf",
            _ => "application/octet-stream"
        };

        /// <summary>把段塞进 multipart 内容：文本段按所选编码，文件段带文件名与 MIME。</summary>
        private static void AddSegments(MultipartFormDataContent content, List<Segment> segments, Encoding encoding)
        {
            foreach (var s in segments)
            {
                if (s.IsFile)
                {
                    var file = new ByteArrayContent(s.FileBytes ?? Array.Empty<byte>());
                    file.Headers.ContentType = new MediaTypeHeaderValue(s.FileMime);
                    content.Add(file, s.Name, s.FileName);
                }
                else content.Add(new StringContent(s.Text, encoding), s.Name);
            }
        }

        /// <summary>multipart 预览：文本段照原样，文件段只写名字与字节数，不把二进制贴进界面。</summary>
        private static string MultipartPreview(List<Segment> segments, string boundary)
        {
            var sb = new StringBuilder();
            foreach (var s in segments)
            {
                sb.Append("--").Append(boundary).Append("\r\n");
                sb.Append("Content-Disposition: form-data; name=\"").Append(s.Name).Append('"');
                if (s.IsFile) sb.Append("; filename=\"").Append(s.FileName).Append('"');
                sb.Append("\r\n");
                if (s.IsFile) sb.Append("Content-Type: ").Append(s.FileMime).Append("\r\n");
                sb.Append("\r\n");
                sb.Append(s.IsFile ? $"<文件 {s.FileName}，{s.FileBytes?.Length ?? 0} 字节>" : s.Text);
                sb.Append("\r\n");
            }
            return sb.Append("--").Append(boundary).Append("--").ToString();
        }

        private async void SendRequest()
        {
            string url = _url.Edit.Text.Trim();
            if (url.Length == 0)
            {
                SetStatus("请先填 URL", error: true);
                return;
            }
            if (_sending)
            {
                SetStatus("上一个请求还在进行…", error: true);
                return;
            }

            string method = ToolUi.ComboText(_method);
            if (method.Length == 0) method = "GET";
            var headerPairs = _headers.GetPairs();

            bool isBodyMethod = method is "POST" or "PUT";
            int bodyIndex = BodyTypeIndex();
            string radioCt = BodyTypeValues[bodyIndex];
            string manualCt = headerPairs.FirstOrDefault(kv =>
                kv.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value?.Trim() ?? "";

            Encoding encoding = HttpToolEngine.GetEncoding(ToolUi.ComboText(_encoding));

            string? bodyText = null;
            bool multipart = false;
            string boundary = "";
            string? bodyPreview = null;
            string? sentContentType = null;
            List<Segment> segments = new();
            if (isBodyMethod && bodyIndex != 0)
            {
                if (bodyIndex == 3)
                {
                    segments = BuildSegments(out string? fileError) ?? new List<Segment>();
                    if (fileError != null)
                    {
                        SetStatus(fileError, error: true);
                        return;
                    }
                    if (segments.Count == 0)
                    {
                        SetStatus("multipart/form-data 至少要填一段", error: true);
                        return;
                    }
                    multipart = true;
                    boundary = "----wxd" + Guid.NewGuid().ToString("N");
                    using (var sample = new MultipartFormDataContent(boundary))
                    {
                        AddSegments(sample, segments, encoding);
                        sentContentType = sample.Headers.ContentType!.ToString();
                    }
                    bodyPreview = MultipartPreview(segments, boundary);
                }
                else
                {
                    string raw = (_bodyText.Text ?? "").TrimEnd('\r', '\n');
                    if (raw.Length > 0)
                    {
                        bodyText = raw;
                        bodyPreview = raw;
                        sentContentType = manualCt.Length > 0 ? manualCt : radioCt;
                    }
                }
            }

            Func<HttpRequestMessage> makeRequest = () =>
            {
                var request = new HttpRequestMessage(new HttpMethod(method), url);
                if (multipart)
                {
                    var content = new MultipartFormDataContent(boundary);
                    AddSegments(content, segments, encoding);
                    request.Content = content;
                }
                else if (bodyText != null)
                {
                    var content = new ByteArrayContent(encoding.GetBytes(bodyText));
                    if (sentContentType != null)
                        content.Headers.TryAddWithoutValidation("Content-Type", sentContentType);
                    request.Content = content;
                }
                foreach (var kv in headerPairs)
                {
                    if (kv.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                    request.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                }
                return request;
            };

            int count = ParseBounded(_count.Edit.Text, fallback: 1, min: 1, max: 500);
            int threads = Math.Clamp(ParseBounded(_threads.Edit.Text, fallback: 1, min: 1, max: 64), 1, count);

            _sending = true;
            _sendButton.IsEnabled = false;
            SetStatus(count > 1 ? $"压测中… {count} 次 / {threads} 线程" : "请求中…");
            try
            {
                if (count == 1)
                {
                    var watch = Stopwatch.StartNew();
                    using var response = await Client.SendAsync(makeRequest(), HttpCompletionOption.ResponseHeadersRead);
                    byte[] data = await response.Content.ReadAsByteArrayAsync();
                    watch.Stop();

                    string responseCharset = HttpToolEngine.ResolveCharset(response.Content.Headers.ContentType?.ToString(), encoding);
                    FillRequestView(method, url, headerPairs, sentContentType, bodyPreview);
                    FillResponseView(response, watch.ElapsedMilliseconds, data.Length, responseCharset);

                    string text = HttpToolEngine.DecodeBody(data, response.Content.Headers.ContentType?.ToString(), encoding)
                        ?? "(二进制响应，未显示)";
                    _respBody.Text = text;
                    _respBody.CaretIndex = 0;
                    _respBody.SelectionLength = 0;
                    _respBody.ScrollToHome();
                    SetStatus($"HTTP {(int)response.StatusCode} {response.ReasonPhrase} · {watch.ElapsedMilliseconds} ms · {data.Length:N0} 字节",
                        error: (int)response.StatusCode >= 400);
                }
                else
                {
                    var watch = Stopwatch.StartNew();
                    var latencies = new long[count];
                    int ok = 0, fail = 0;
                    string? firstError = null;
                    string[][]? lastRespHeads = null;
                    int lastStatus = 0, lastBytes = 0;
                    long lastMs = 0;
                    string lastCharset = "";

                    var workers = Enumerable.Range(0, threads).Select(t => Task.Run(async () =>
                    {
                        for (int i = t; i < count; i += threads)
                        {
                            var sw = Stopwatch.StartNew();
                            try
                            {
                                using var request = makeRequest();
                                using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                                byte[] data = await response.Content.ReadAsByteArrayAsync();
                                sw.Stop();
                                Interlocked.Increment(ref ok);
                                lastRespHeads = response.Headers.Select(h => new[] { h.Key, string.Join("; ", h.Value) })
                                    .Concat(response.Content.Headers.Select(h => new[] { h.Key, string.Join("; ", h.Value) }))
                                    .ToArray();
                                lastStatus = (int)response.StatusCode;
                                lastBytes = data.Length;
                                lastMs = sw.ElapsedMilliseconds;
                                lastCharset = HttpToolEngine.ResolveCharset(response.Content.Headers.ContentType?.ToString(), encoding);
                            }
                            catch (Exception ex)
                            {
                                Interlocked.Increment(ref fail);
                                firstError ??= ex.Message;
                            }
                            sw.Stop();
                            latencies[i] = sw.ElapsedMilliseconds;
                        }
                    })).ToArray();
                    await Task.WhenAll(workers);
                    watch.Stop();

                    FillRequestView(method, url, headerPairs, sentContentType, bodyPreview);
                    if (lastRespHeads != null)
                    {
                        _respMeta.Text = $"最后一次响应：HTTP {lastStatus} · {lastMs} ms · {lastBytes:N0} 字节 · {lastCharset}";
                        _respHeaders.SetPairs(lastRespHeads);
                    }
                    else
                    {
                        _respMeta.Text = "全部请求失败，没有响应头可显示";
                        _respHeaders.SetPairs(Array.Empty<string[]>());
                    }

                    double seconds = watch.Elapsed.TotalSeconds;
                    double qps = seconds > 0 ? count / seconds : 0;
                    string summary =
                        $"总请求 {count} · 线程 {threads} · 成功 {ok} / 失败 {fail}\r\n" +
                        $"总耗时 {seconds:F2} 秒 · QPS ≈ {qps:F1}\r\n" +
                        $"平均 {latencies.Average():N0} ms · 最快 {latencies.Min():N0} ms · 最慢 {latencies.Max():N0} ms";
                    if (firstError != null) summary += "\r\n首个错误：" + firstError;
                    _respBody.Text = summary;
                    _respBody.CaretIndex = 0;
                    _respBody.SelectionLength = 0;
                    _respBody.ScrollToHome();
                    SetStatus($"{count} 次 / {threads} 线程 · 成功 {ok} 失败 {fail} · QPS ≈ {qps:F1}",
                        error: ok == 0);
                }
            }
            catch (TaskCanceledException)
            {
                SetStatus("请求超时（30 秒）", error: true);
            }
            catch (Exception ex)
            {
                SetStatus("请求失败：" + ex.Message, error: true);
            }
            finally
            {
                _sending = false;
                _sendButton.IsEnabled = true;
            }
        }

        private static int ParseBounded(string text, int fallback, int min, int max)
        {
            if (!int.TryParse(text.Trim(), out int value)) value = fallback;
            return Math.Clamp(value, min, max);
        }

        // ==================== 保存档 ====================

        private static string SavedFilePath
        {
            get
            {
                try { return Path.Combine(AppContext.BaseDirectory, ".wxd-work", "http-requests.json"); }
                catch { return Path.Combine(Path.GetTempPath(), "wxd-http-requests.json"); }
            }
        }

        private void LoadSavedFile()
        {
            try
            {
                string file = SavedFilePath;
                if (File.Exists(file))
                    _saved.AddRange(HttpToolEngine.DeserializeRequests(File.ReadAllText(file)));
            }
            catch
            {
                try
                {
                    string file = SavedFilePath;
                    if (File.Exists(file)) File.Copy(file, file + ".bad", overwrite: true);
                }
                catch { }
            }
            RefreshSavedList();
        }

        private void RefreshSavedList()
        {
            _savedUpdating = true;
            try
            {
                _savedList.Items.Clear();
                foreach (var request in _saved) _savedList.Items.Add(request.Name);
                _savedList.SelectedIndex = -1;
                _saveName.Text = "";
            }
            finally { _savedUpdating = false; }
        }

        private void LoadSavedSelection()
        {
            if (_savedUpdating) return;
            int index = _savedList.SelectedIndex;
            if (index < 0 || index >= _saved.Count) return;
            ApplySaved(_saved[index]);
            SetStatus($"已加载 {_saved[index].Name}");
        }

        private void ApplySaved(SavedHttpRequest saved)
        {
            string[] methods = { "GET", "POST", "PUT", "DELETE" };
            int methodIndex = Array.IndexOf(methods, saved.Method);
            _method.SelectedIndex = methodIndex >= 0 ? methodIndex : 0;
            bool bodyMethod = saved.Method is "POST" or "PUT";
            string contentType = saved.ContentType ?? (bodyMethod
                ? (saved.BodyFormat == "Form" ? "application/x-www-form-urlencoded" : "application/json")
                : "");
            int radioIndex =
                contentType.Contains("multipart", StringComparison.OrdinalIgnoreCase) ? 3 :
                contentType.Contains("urlencoded", StringComparison.OrdinalIgnoreCase) ? 2 :
                contentType.Contains("json", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            _bodyType[radioIndex].IsChecked = true;
            _url.Edit.Text = saved.Url;

            var encoding = HttpToolEngine.GetEncoding(ToolUi.ComboText(_encoding));
            var rows = RowsFromSaved(bodyMethod ? (saved.BodyParams ?? saved.Params) : saved.Params);
            if (radioIndex == 3)
            {
                // 多段式只认键值行；整段框里放的是另一种写法，不能拿行拼成查询串塞回去
                _params.SetRows(rows);
                _bodyText.Text = saved.Body ?? "";
            }
            else
            {
                _params.SetRows(new List<KeyValueGrid.RowData>());
                if (saved.Body != null) _bodyText.Text = saved.Body;
                else if (rows.Count > 0 && bodyMethod)
                    _bodyText.Text = BodyFromRows(radioIndex, rows, encoding);   // 旧档只有键值行，按当年组体的样子还原成整段
                else
                {
                    _bodyText.Text = "";
                    if (rows.Count > 0)
                        _url.Edit.Text = HttpToolEngine.BuildUrl(saved.Url, ToParamRows(rows), encoding);   // 旧档 GET 的参数是发时拼进 URL 的
                }
            }
            var headerRows = new List<string[]>(saved.Headers ?? Array.Empty<string[]>());
            if (radioIndex == 0 && contentType.Length > 0)
                headerRows.Add(new[] { "Content-Type", contentType });
            _headers.SetPairs(headerRows);
            _count.Edit.Text = saved.Count.ToString();
            _threads.Edit.Text = saved.Threads.ToString();
        }

        /// <summary>旧档的键值行转成整段请求体文本，保持当时真正发出去的写法。</summary>
        private static string BodyFromRows(int radioIndex, List<KeyValueGrid.RowData> rows, Encoding encoding)
        {
            var pairs = ToParamRows(rows);
            return radioIndex == 1 ? HttpToolEngine.BuildJsonBody(pairs)
                : radioIndex == 2 ? HttpToolEngine.BuildFormBody(pairs, encoding)
                : HttpToolEngine.BuildRawBody(pairs);
        }

        private static List<HttpParamRow> ToParamRows(IEnumerable<KeyValueGrid.RowData> rows)
            => rows.Select(r => new HttpParamRow(r.Key, r.Value, r.Depth,
                r.Tag is HttpParamKind kind ? kind : HttpParamKind.Text, r.IsFile)).ToList();

        /// <summary>存档行 [key, value, depth, kind, file]；旧档只有两列时按普通字符串行读回。</summary>
        private static List<KeyValueGrid.RowData> RowsFromSaved(string[][]? saved)
        {
            var rows = new List<KeyValueGrid.RowData>();
            if (saved == null) return rows;
            foreach (var r in saved)
            {
                if (r == null || r.Length == 0) continue;
                int depth = r.Length > 2 && int.TryParse(r[2], out int d) ? Math.Max(0, d) : 0;
                HttpParamKind kind = r.Length > 3 && Enum.TryParse(r[3], out HttpParamKind k) ? k : HttpParamKind.Text;
                bool isFile = r.Length > 4 && r[4].Equals("file", StringComparison.OrdinalIgnoreCase);
                rows.Add(new KeyValueGrid.RowData(r[0] ?? "", r.Length > 1 ? r[1] ?? "" : "", depth, kind, isFile));
            }
            return rows;
        }

        private void SaveCurrent()
        {
            string name = _saveName.Text.Trim();
            if (name.Length == 0)
            {
                SetStatus("先在左侧名称框里输入一个名称再保存", error: true);
                return;
            }

            var headerPairs = _headers.GetPairs();
            string manualCt = headerPairs.FirstOrDefault(kv =>
                kv.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value?.Trim() ?? "";
            string contentType = manualCt.Length > 0 ? manualCt : BodyTypeValues[BodyTypeIndex()];
            string method = ToolUi.ComboText(_method);
            if (method.Length == 0) method = "GET";
            bool bodyMethod = method is "POST" or "PUT";
            bool multipart = BodyTypeIndex() == 3;
            // 只有多段式提交存键值行（含文件段标记），JSON / 表单存整段原文
            var rows = multipart ? _params.GetRows().Select(r => new[]
            {
                r.Key,
                r.Value,
                r.Depth.ToString(),
                r.Tag is HttpParamKind kind ? kind.ToString() : nameof(HttpParamKind.Text),
                r.IsFile ? "file" : "text"
            }).ToArray() : Array.Empty<string[]>();
            var entry = new SavedHttpRequest
            {
                Name = name,
                Method = method,
                Url = _url.Edit.Text.Trim(),
                ContentType = contentType.Length > 0 ? contentType : "",
                BodyFormat = contentType.Contains("urlencoded", StringComparison.OrdinalIgnoreCase) ? "Form" : "JSON",
                Params = Array.Empty<string[]>(),
                BodyParams = rows,
                Body = bodyMethod ? (_bodyText.Text ?? "").TrimEnd('\r', '\n') : null,
                Headers = headerPairs.Select(kv => new[] { kv.Key, kv.Value }).ToArray(),
                Count = ParseBounded(_count.Edit.Text, fallback: 1, min: 1, max: 500),
                Threads = ParseBounded(_threads.Edit.Text, fallback: 1, min: 1, max: 64),
            };

            int index = _saved.FindIndex(r => r.Name == name);
            bool overwritten = index >= 0;
            if (overwritten) _saved[index] = entry;
            else _saved.Add(entry);

            if (PersistSaved())
            {
                _savedUpdating = true;
                try
                {
                    if (!overwritten) _savedList.Items.Add(name);
                    _savedList.SelectedIndex = overwritten ? index : _savedList.Items.Count - 1;
                }
                finally { _savedUpdating = false; }
                SetStatus(overwritten ? $"已覆盖 {name}" : $"已保存 {name}");
            }
        }

        private void DeleteSaved()
        {
            int index = _savedList.SelectedIndex;
            if (index < 0 || index >= _saved.Count)
            {
                SetStatus("先在左侧列表里选中要删除的请求", error: true);
                return;
            }
            string name = _saved[index].Name;
            _saved.RemoveAt(index);
            if (PersistSaved())
            {
                RefreshSavedList();
                SetStatus($"已删除 {name}");
            }
        }

        private bool PersistSaved()
        {
            try
            {
                string file = SavedFilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                string temp = file + ".tmp";
                File.WriteAllText(temp, HttpToolEngine.SerializeRequests(_saved));
                File.Move(temp, file, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                SetStatus("保存失败：" + ex.Message, error: true);
                return false;
            }
        }

        private void FillRequestView(string method, string url,
            List<KeyValuePair<string, string>> headers, string? contentType, string? body)
        {
            _reqLine.Text = method + " " + url;
            _reqLine.CaretIndex = 0;
            _reqLine.ScrollToHome();
            var rows = new List<string[]>();
            foreach (var kv in headers)
            {
                if (kv.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                rows.Add(new[] { kv.Key, kv.Value });
            }
            if (body != null && !string.IsNullOrEmpty(contentType))
                rows.Add(new[] { "Content-Type", contentType });
            _reqHeaders.SetPairs(rows);
            _reqBody.Text = body ?? "";
            _reqBody.CaretIndex = 0;
            _reqBody.ScrollToHome();
        }

        private void FillResponseView(HttpResponseMessage response, long ms, int bytes, string charset)
        {
            _respMeta.Text = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase} · {ms} ms · {bytes:N0} 字节 · {charset}";
            var rows = new List<string[]>();
            foreach (var header in response.Headers)
                rows.Add(new[] { header.Key, string.Join("; ", header.Value) });
            foreach (var header in response.Content.Headers)
                rows.Add(new[] { header.Key, string.Join("; ", header.Value) });
            _respHeaders.SetPairs(rows);
        }

        private void PrettyPrintResponse()
        {
            string text = _respBody.Text;
            if (text.Length == 0)
            {
                SetStatus("还没有响应内容", error: true);
                return;
            }
            try
            {
                var node = JsonNode.Parse(text);
                _respBody.Text = node!.ToJsonString(new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                });
                _respBody.CaretIndex = 0;
                _respBody.SelectionLength = 0;
                _respBody.ScrollToHome();
                SetStatus("响应 JSON 已格式化");
            }
            catch
            {
                SetStatus("响应不是 JSON，保持原样", error: true);
            }
        }
    }
}
