using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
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
        private readonly KeyValueGrid _params = new(editable: true, automationPrefix: "httpParam");
        private readonly KeyValueGrid _headers = new(editable: true, suggestHeaders: true, automationPrefix: "httpHeader");
        private readonly KeyValueGrid _reqHeaders = new(editable: false, automationPrefix: "httpReqHeader");
        private readonly KeyValueGrid _respHeaders = new(editable: false, automationPrefix: "httpRespHeader");
        private readonly TextBlock _noneHint;
        private readonly TextBlock _respMeta;
        private readonly TextBox _reqLine = MakeEditor(readOnly: true);
        private readonly TextBox _reqBody = MakeEditor(readOnly: true);
        private readonly TextBox _respBody = MakeEditor(readOnly: true);
        private readonly Button _sendButton;
        private readonly Button _saveButton;
        private readonly Button _deleteButton;
        private bool _sending;
        private bool _savedUpdating;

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

            // 参数页
            _paramsPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
            _paramsPane.RowDefinitions.Add(_bodyTypeRowDef);
            _paramsPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var paramsHint = ToolUi.MakeHint("参数（GET / DELETE 拼到 URL；POST / PUT 按下方类型组请求体）");
            paramsHint.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(paramsHint, 0);
            _paramsPane.Children.Add(paramsHint);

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
            _bodyType[3].IsChecked = true;
            foreach (var radio in _bodyType)
                radio.Checked += (_, _) => UpdateBodyEditor();
            Grid.SetRow(_bodyTypeRow, 1);
            _paramsPane.Children.Add(_bodyTypeRow);

            var paramsHost = new Grid();
            var paramsBorder = ToolUi.Bordered(_params, new Thickness(ToolUi.Edge, 0, ToolUi.Edge, ToolUi.Gap));
            paramsHost.Children.Add(paramsBorder);
            _noneHint = MakeHint("none：无请求体。请求头里手写 Content-Type 时，参数会按原样 k=v&k=v 组体（游戏服手写解析用）");
            _noneHint.TextAlignment = TextAlignment.Center;
            _noneHint.TextWrapping = TextWrapping.Wrap;
            _noneHint.HorizontalAlignment = HorizontalAlignment.Stretch;
            _noneHint.VerticalAlignment = VerticalAlignment.Center;
            _noneHint.Visibility = Visibility.Collapsed;
            paramsHost.Children.Add(_noneHint);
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

            SetStatus("GET 参数拼 URL，POST / PUT 按 Content-Type 组请求体；次数 > 1 按线程数并发并统计 QPS，30 秒超时");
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

        /// <summary>单选 none 时隐藏键值网格，露出说明文字。</summary>
        private void UpdateBodyEditor()
        {
            bool isBodyMethod = ToolUi.ComboText(_method) is "POST" or "PUT";
            _bodyTypeRow.Visibility = isBodyMethod ? Visibility.Visible : Visibility.Collapsed;
            _bodyTypeRowDef.Height = new GridLength(isBodyMethod ? 30 : 0);
            bool none = isBodyMethod && BodyTypeIndex() == 0;
            _noneHint.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
            foreach (var child in ((Grid)_noneHint.Parent).Children)
                if (child is Border border) border.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
        }

        // ==================== 请求 ====================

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
            var pairs = _params.GetPairs();
            string radioCt = BodyTypeValues[BodyTypeIndex()];
            string manualCt = headerPairs.FirstOrDefault(kv =>
                kv.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value?.Trim() ?? "";
            bool wantBody = isBodyMethod && pairs.Count > 0 && (radioCt.Length > 0 || manualCt.Length > 0);
            string assembleCt = radioCt.Length > 0 ? radioCt : manualCt;

            Encoding encoding = HttpToolEngine.GetEncoding(ToolUi.ComboText(_encoding));

            string? bodyText = null;
            bool multipart = false;
            string boundary = "";
            string? bodyPreview = null;
            string? sentContentType = null;
            if (wantBody)
            {
                if (assembleCt.Contains("multipart", StringComparison.OrdinalIgnoreCase))
                {
                    multipart = true;
                    boundary = "----wxd" + Guid.NewGuid().ToString("N");
                    using var sample = new MultipartFormDataContent(boundary);
                    foreach (var kv in pairs) sample.Add(new StringContent(kv.Value, encoding), kv.Key);
                    bodyPreview = await sample.ReadAsStringAsync();
                    sentContentType = sample.Headers.ContentType!.ToString();
                }
                else
                {
                    bodyText = assembleCt.Contains("urlencoded", StringComparison.OrdinalIgnoreCase)
                        ? HttpToolEngine.BuildFormBody(pairs, encoding)
                        : assembleCt.Contains("json", StringComparison.OrdinalIgnoreCase)
                            ? HttpToolEngine.BuildJsonBody(pairs)
                            : HttpToolEngine.BuildRawBody(pairs);
                    bodyPreview = bodyText;
                    sentContentType = manualCt.Length > 0 ? manualCt
                        : radioCt.Length > 0 ? radioCt
                        : null;
                }
            }
            else if (!isBodyMethod && pairs.Count > 0)
            {
                url = HttpToolEngine.BuildUrl(url, pairs);
            }

            Func<HttpRequestMessage> makeRequest = () =>
            {
                var request = new HttpRequestMessage(new HttpMethod(method), url);
                if (multipart)
                {
                    var content = new MultipartFormDataContent(boundary);
                    foreach (var kv in pairs) content.Add(new StringContent(kv.Value, encoding), kv.Key);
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
            _url.Edit.Text = saved.Url;
            var rows = bodyMethod ? (saved.BodyParams ?? saved.Params) : saved.Params;
            _params.SetPairs(rows ?? Array.Empty<string[]>());
            string contentType;
            if (saved.ContentType == null)
                contentType = bodyMethod
                    ? (saved.BodyFormat == "Form" ? "application/x-www-form-urlencoded" : "application/json")
                    : "";
            else
                contentType = saved.ContentType;
            int radioIndex =
                contentType.Contains("multipart", StringComparison.OrdinalIgnoreCase) ? 3 :
                contentType.Contains("urlencoded", StringComparison.OrdinalIgnoreCase) ? 2 :
                contentType.Contains("json", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            var headerRows = new List<string[]>(saved.Headers ?? Array.Empty<string[]>());
            if (radioIndex == 0 && contentType.Length > 0)
                headerRows.Add(new[] { "Content-Type", contentType });
            _headers.SetPairs(headerRows);
            _bodyType[radioIndex].IsChecked = true;
            _count.Edit.Text = saved.Count.ToString();
            _threads.Edit.Text = saved.Threads.ToString();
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
            var rows = _params.GetPairs().Select(kv => new[] { kv.Key, kv.Value }).ToArray();
            var entry = new SavedHttpRequest
            {
                Name = name,
                Method = method,
                Url = _url.Edit.Text.Trim(),
                ContentType = contentType.Length > 0 ? contentType : "",
                BodyFormat = contentType.Contains("urlencoded", StringComparison.OrdinalIgnoreCase) ? "Form" : "JSON",
                Params = bodyMethod ? Array.Empty<string[]>() : rows,
                BodyParams = bodyMethod ? rows : Array.Empty<string[]>(),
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
