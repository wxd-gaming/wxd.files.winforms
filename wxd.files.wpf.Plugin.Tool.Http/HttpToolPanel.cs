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
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// HTTP 页签（对齐 WinForms HttpToolPanel）：左已保存请求列表 + 右请求详情，
    /// 六页签 查询/请求体/请求头/响应/请求/响应头，支持单次请求与并发压测。
    /// 参数以键值表为真源，整段原文双向同步；切换请求体类型时现有参数自动换算。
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

        /// <summary>预览里用的占位 boundary：真实发送每次随机，界面不需要跟着变。</summary>
        private const string PreviewBoundary = "----wxdBoundary";

        private readonly ComboBox _method;
        private readonly ComboBox _encoding;
        private readonly ToolField _url;
        private readonly ToolField _count;
        private readonly ToolField _threads;
        private readonly ListBox _savedList = new();
        private readonly TextBox _saveName = new();
        private readonly List<SavedHttpRequest> _saved = new();
        private readonly TabControl _inputTabs = new();
        private readonly TabItem _responseTab;
        private readonly RadioButton[] _bodyType = new RadioButton[4];
        private readonly StackPanel _bodyTypeRow = new() { Orientation = Orientation.Horizontal };
        private readonly Grid _queryPane = new();
        private readonly Grid _bodyPane = new();
        private readonly Grid _bodyHost = new();
        private readonly KeyValueGrid _query = new(editable: true, automationPrefix: "httpQuery");
        private readonly KeyValueGrid _params = new(editable: true, automationPrefix: "httpParam", allowFile: true);
        private readonly KeyValueGrid _headers = new(editable: true, suggestHeaders: true, automationPrefix: "httpHeader");
        private readonly KeyValueGrid _reqHeaders = new(editable: false, automationPrefix: "httpReqHeader");
        private readonly KeyValueGrid _respHeaders = new(editable: false, automationPrefix: "httpRespHeader");
        private readonly TextBox _bodyText = ToolUi.MakeEditor();
        private readonly Border _bodyBorder;
        private readonly Border _paramsBorder;
        private readonly Border _queryBorder;
        private readonly TextBlock _queryHint;
        private readonly TextBlock _bodyHint;
        private TextBlock _queryCounter = new();
        private readonly StackPanel _queryTools = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(ToolUi.Edge, 0, 0, ToolUi.Gap)
        };
        private readonly StackPanel _rawTools = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(ToolUi.Edge, 0, 0, 2)
        };
        private readonly TextBlock _respMeta;
        private readonly TextBox _reqLine = MakeEditor(readOnly: true);
        private readonly TextBox _reqBody = MakeEditor(readOnly: true);
        private readonly TextBox _respBody = MakeEditor(readOnly: true);
        private readonly Button _sendButton;
        private readonly Button _saveButton;
        private readonly Button _deleteButton;
        private readonly Button _renameButton;
        private readonly Button _duplicateButton;
        private bool _sending;
        private bool _savedUpdating;
        /// <summary>正在列表里原地重命名：此时列表项是编辑框而不是字符串。</summary>
        private bool _renaming;
        private int _renameIndex = -1;
        /// <summary>当前加载到右侧编辑区的存档下标；-1 表示没有对应存档。</summary>
        private int _currentSavedIndex = -1;
        /// <summary>程序回填表格或原文框期间压掉事件，避免宿主自己把自己改回去。</summary>
        private bool _syncing;
        /// <summary>读档中：单选钮的 Checked 事件此时只做状态赋值，不能触发参数转换。</summary>
        private bool _applying;
        private HttpBodyType _bodyKind = HttpBodyType.Json;
        /// <summary>原文框的内容无法换成键值行，发送时以原文为准。</summary>
        private bool _rawWins;
        /// <summary>切到 none 时收起来的原文，切回其他形态再放回去，不静默吃掉用户写的东西。</summary>
        private string? _rawStash;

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
            _renameButton = MakeSavedHeadButton("重命名", "重命名选中的已保存请求（F2，或右键列表）", "httpRename", BeginRename);
            _duplicateButton = MakeSavedHeadButton("复制", "复制选中的已保存请求为一份副本，原条目保留", "httpDuplicate", DuplicateSaved);

            _bodyBorder = ToolUi.Bordered(_bodyText, new Thickness(ToolUi.Edge, 0, ToolUi.Edge, ToolUi.Gap));
            _paramsBorder = ToolUi.Bordered(_params, new Thickness(ToolUi.Edge, 0, ToolUi.Edge, 2));
            _queryBorder = ToolUi.Bordered(_query, new Thickness(ToolUi.Edge, 0, ToolUi.Edge, ToolUi.Gap));

            // ==================== 左侧：已保存列表 ====================
            _savedList.BorderThickness = new Thickness(0);
            _savedList.Background = Brushes.Transparent;
            _savedList.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            _savedList.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            _savedList.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            _savedList.ItemContainerStyle = BuildSavedItemStyle();
            _savedList.SelectionChanged += (_, _) => LoadSavedSelection();
            _savedList.ContextMenu = BuildSavedMenu();
            _savedList.ContextMenuOpening += OnSavedMenuOpening;
            _savedList.PreviewKeyDown += OnSavedListKeyDown;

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
            _saveName.ToolTip = "选中左侧已保存请求时自动填入名称：修改后直接点「保存」覆盖；改成别的名称则另存为新请求";

            var savedPane = new Grid();
            savedPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24) });
            savedPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            savedPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ToolUi.RowH + ToolUi.Gap) });
            var savedHint = ToolUi.MakeHint("已保存（点击加载）", new Thickness(0, 0, ToolUi.Gap, 0));
            savedHint.VerticalAlignment = VerticalAlignment.Center;
            savedHint.ToolTip = "点击加载已保存请求；修改后直接点「保存」覆盖；要保留原条目请点「复制」；点「重命名」原地改名";
            var savedHead = new Grid { Margin = new Thickness(ToolUi.Edge, 0, ToolUi.Gap, 0) };
            savedHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            savedHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            savedHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(savedHint, 0);
            savedHead.Children.Add(savedHint);
            Grid.SetColumn(_renameButton, 1);
            savedHead.Children.Add(_renameButton);
            Grid.SetColumn(_duplicateButton, 2);
            savedHead.Children.Add(_duplicateButton);
            Grid.SetRow(savedHead, 0);
            savedPane.Children.Add(savedHead);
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

            // ==================== 右侧：六页签 ====================
            _inputTabs.SetResourceReference(FrameworkElement.StyleProperty, "TkToolTabs");
            _inputTabs.SetResourceReference(Control.BackgroundProperty, "Tk.Window");

            // 查询页：独立一张键值表，发送时自动转义拼到 URL 上
            _queryPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
            _queryPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ToolUi.RowH + ToolUi.Gap) });
            _queryPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _queryHint = MakeHint("查询参数发送时自动转义拼到 URL；子字段写 user[name]，与请求体互不影响");
            _queryHint.Margin = new Thickness(ToolUi.Edge, 0, ToolUi.Edge, 0);
            Grid.SetRow(_queryHint, 0);
            _queryPane.Children.Add(_queryHint);

            var splitBtn = ToolUi.MakeButton("从 URL 拆出参数", false, new Thickness(0, 0, ToolUi.Gap, 0));
            splitBtn.Click += (_, _) => SplitUrlQuery();
            _queryTools.Children.Add(splitBtn);
            var mergeBtn = ToolUi.MakeButton("拼回 URL", false, new Thickness(0, 0, ToolUi.Gap, 0));
            mergeBtn.Click += (_, _) => MergeQueryIntoUrl();
            _queryTools.Children.Add(mergeBtn);
            var queryCount = MakeHint("");
            queryCount.Margin = new Thickness(ToolUi.Gap, 0, 0, 0);
            _queryTools.Children.Add(queryCount);
            _queryCounter = queryCount;
            _query.RowsChanged += () => { if (!_syncing) UpdateQueryCounter(); };
            Grid.SetRow(_queryTools, 1);
            _queryPane.Children.Add(_queryTools);
            Grid.SetRow(_queryBorder, 2);
            _queryPane.Children.Add(_queryBorder);

            // 请求体页：上面键值表、下面整段原文，两边双向同步
            _bodyPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
            _bodyPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _bodyHint = MakeHint("");
            _bodyHint.Margin = new Thickness(ToolUi.Edge, 0, ToolUi.Edge, 0);
            _bodyHint.TextWrapping = TextWrapping.NoWrap;
            Grid.SetRow(_bodyHint, 0);
            _bodyPane.Children.Add(_bodyHint);

            _bodyHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ToolUi.RowH + 10) });
            _bodyHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5, GridUnitType.Star) });
            _bodyHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            _bodyHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ToolUi.RowH + 2) });
            _bodyHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(4, GridUnitType.Star) });

            string[] bodyTypeLabels = { "none", "application/json", "x-www-form-urlencoded", "multipart/form-data" };
            _bodyTypeRow.Margin = new Thickness(ToolUi.Edge, 6, 0, 0);
            _bodyTypeRow.VerticalAlignment = VerticalAlignment.Top;
            for (int i = 0; i < bodyTypeLabels.Length; i++)
            {
                int index = i;
                var radio = ToolUi.MakeRadio(bodyTypeLabels[i]);
                radio.GroupName = "httpBodyType";
                radio.Margin = new Thickness(0, 0, 14, 0);
                _bodyType[i] = radio;
                _bodyTypeRow.Children.Add(radio);
                radio.Checked += (_, _) => OnBodyTypeChecked((HttpBodyType)index);
            }
            _bodyType[(int)HttpBodyType.Json].IsChecked = true;
            Grid.SetRow(_bodyTypeRow, 0);
            _bodyHost.Children.Add(_bodyTypeRow);

            Grid.SetRow(_paramsBorder, 1);
            _bodyHost.Children.Add(_paramsBorder);

            var bodySplitter = new GridSplitter
            {
                Height = 6,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                ResizeDirection = GridResizeDirection.Rows,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext
            };
            bodySplitter.SetResourceReference(Control.BackgroundProperty, "Tk.Window");
            Grid.SetRow(bodySplitter, 2);
            _bodyHost.Children.Add(bodySplitter);

            var rawLabel = MakeHint("整段原文");
            rawLabel.Margin = new Thickness(0, 0, ToolUi.Gap, 0);
            _rawTools.Children.Add(rawLabel);
            AddRawButton(_rawTools, "URL 编码", (_, _) => TransformBodyText(encode: true));
            AddRawButton(_rawTools, "URL 解码", (_, _) => TransformBodyText(encode: false));
            AddRawButton(_rawTools, "JSON 格式化", (_, _) => FormatBodyJson());
            AddRawButton(_rawTools, "解析成参数", (_, _) => ParseRawIntoRows());
            Grid.SetRow(_rawTools, 3);
            _bodyHost.Children.Add(_rawTools);
            Grid.SetRow(_bodyBorder, 4);
            _bodyHost.Children.Add(_bodyBorder);
            Grid.SetRow(_bodyHost, 1);
            _bodyPane.Children.Add(_bodyHost);

            System.Windows.Automation.AutomationProperties.SetAutomationId(_bodyText, "httpBodyText");
            _bodyText.LostFocus += (_, _) => SyncRawToRows(quiet: true);
            _bodyText.TextChanged += (_, _) =>
            {
                if (_syncing || _bodyText.IsReadOnly) return;
                _rawWins = true;
                UpdateBodyHint();
            };
            _params.RowsChanged += () =>
            {
                if (_syncing) return;
                _rawWins = false;
                RenderBodyText();
            };
            UpdateBodyTypeControls();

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

            var queryTab = MakeTab("查询 (Query)", _queryPane);
            var bodyTab = MakeTab("请求体 (Body)", _bodyPane);
            var headersTab = MakeTab("请求头 (Headers)", headersPane);
            _inputTabs.Items.Add(queryTab);
            _inputTabs.Items.Add(bodyTab);
            _inputTabs.Items.Add(headersTab);
            _method.SelectionChanged += (_, _) => UpdateBodyTypeControls();
            UpdateBodyTypeControls();

            // 响应页
            _respBody.Text = "";
            var respBorder = ToolUi.Bordered(_respBody, new Thickness(ToolUi.Edge, 0, ToolUi.Edge, ToolUi.Edge));
            var responseTab = MakeTab("响应", respBorder);
            System.Windows.Automation.AutomationProperties.SetAutomationId(responseTab, "httpTabResponse");
            _responseTab = responseTab;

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

            SetStatus("查询页参数自动转义拼 URL，请求体切类型时现有参数自动换算；次数 > 1 按线程并发统计 QPS，30 秒超时");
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

        /// <summary>列表上方的小按钮：重命名 / 复制。</summary>
        private static Button MakeSavedHeadButton(string text, string tip, string automationId, Action act)
        {
            var b = new Button
            {
                Content = text,
                Style = ToolUi.Style("TkIconButton"),
                Height = 22,
                MinWidth = 0,
                Padding = new Thickness(4, 0, 4, 0),
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = tip,
                Focusable = false,
            };
            b.SetResourceReference(Control.FontSizeProperty, "Tk.FontSizeCaption");
            System.Windows.Automation.AutomationProperties.SetAutomationId(b, automationId);
            b.Click += (_, _) => act();
            return b;
        }

        private ContextMenu BuildSavedMenu()
        {
            var menu = new ContextMenu();
            var rename = new MenuItem { Header = "重命名" };
            System.Windows.Automation.AutomationProperties.SetAutomationId(rename, "httpMenuRename");
            rename.Click += (_, _) => BeginRename();
            var duplicate = new MenuItem { Header = "复制一份" };
            System.Windows.Automation.AutomationProperties.SetAutomationId(duplicate, "httpMenuDuplicate");
            duplicate.Click += (_, _) => DuplicateSaved();
            var delete = new MenuItem { Header = "删除" };
            System.Windows.Automation.AutomationProperties.SetAutomationId(delete, "httpMenuDelete");
            delete.Click += (_, _) => DeleteSaved();
            menu.Items.Add(rename);
            menu.Items.Add(duplicate);
            menu.Items.Add(new Separator());
            menu.Items.Add(delete);
            return menu;
        }

        /// <summary>右键点在列表项上时先把那一项选中，菜单里的操作才有明确目标。</summary>
        private void OnSavedMenuOpening(object? sender, ContextMenuEventArgs e)
        {
            if (_renaming) { e.Handled = true; return; }
            DependencyObject? hit = e.OriginalSource as DependencyObject;
            while (hit != null && hit is not ListBoxItem) hit = VisualTreeHelper.GetParent(hit);
            if (hit is ListBoxItem item)
                _savedList.SelectedIndex = _savedList.ItemContainerGenerator.IndexFromContainer(item);
        }

        private void OnSavedListKeyDown(object sender, KeyEventArgs e)
        {
            if (_renaming) return;
            if (e.Key == Key.F2) { BeginRename(); e.Handled = true; }
            else if (e.Key == Key.D && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                DuplicateSaved();
                e.Handled = true;
            }
        }

        /// <summary>
        /// 在列表里原地重命名选中项：列表项换成编辑框，回车/失焦提交，Esc 取消；
        /// 只改名字不动内容；要保留原条目另存一份请用「复制」。
        /// </summary>
        private void BeginRename()
        {
            if (_renaming) return;
            int index = _savedList.SelectedIndex;
            if (index < 0 || index >= _saved.Count)
            {
                SetStatus("先在左侧列表里选中要重命名的请求", error: true);
                return;
            }
            string original = _saved[index].Name;
            var box = new TextBox
            {
                Text = original,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(2, 0, 2, 0),
                Height = 22,
                MinHeight = 0,
                VerticalContentAlignment = VerticalAlignment.Center,
                Focusable = true,
            };
            box.SetResourceReference(FrameworkElement.StyleProperty, "TkInput");
            box.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            box.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            box.SetResourceReference(Control.FontSizeProperty, "Tk.FontSize");
            System.Windows.Automation.AutomationProperties.SetAutomationId(box, "httpRenameEdit");
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { CommitRename(box); e.Handled = true; }
                else if (e.Key == Key.Escape) { CancelRename(box); e.Handled = true; }
            };
            box.LostKeyboardFocus += (_, _) =>
            {
                if (_renaming && _renameIndex >= 0 && _renameIndex < _savedList.Items.Count
                    && ReferenceEquals(_savedList.Items[_renameIndex], box))
                    CommitRename(box);
            };

            _renaming = true;
            _renameIndex = index;
            _savedUpdating = true;
            try
            {
                _savedList.Items[index] = box;
                _savedList.SelectedIndex = index;
            }
            finally { _savedUpdating = false; }
            box.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_renaming) return;
                try { box.Focus(); box.SelectAll(); } catch { }
            }), DispatcherPriority.Input);
            SetStatus("输入新名称，回车确认，Esc 取消");
        }

        private void CommitRename(TextBox box)
        {
            if (!_renaming) return;
            int index = _renameIndex;
            _renaming = false;
            _renameIndex = -1;
            if (index < 0 || index >= _saved.Count) return;
            string original = _saved[index].Name;
            string name = (box.Text ?? "").Trim();
            if (name.Length == 0)
            {
                RestoreSavedItem(index, original);
                SetStatus("名称不能为空，已恢复原名", error: true);
                return;
            }
            if (name == original)
            {
                RestoreSavedItem(index, original);
                return;
            }
            int conflict = _saved.FindIndex(r => r.Name == name);
            if (conflict >= 0 && conflict != index)
            {
                RestoreSavedItem(index, original);
                SetStatus($"名称已存在：{name}（未重命名）", error: true);
                return;
            }
            _saved[index].Name = name;
            if (!PersistSaved())
            {
                _saved[index].Name = original;
                RestoreSavedItem(index, original);
                return;
            }
            RestoreSavedItem(index, name);
            if (_currentSavedIndex == index) _saveName.Text = name;
            SetStatus($"已重命名为 {name}");
        }

        private void CancelRename(TextBox box)
        {
            if (!_renaming) return;
            int index = _renameIndex;
            _renaming = false;
            _renameIndex = -1;
            if (index >= 0 && index < _saved.Count) RestoreSavedItem(index, _saved[index].Name);
        }

        private void RestoreSavedItem(int index, string text)
        {
            _savedUpdating = true;
            try
            {
                if (index >= 0 && index < _savedList.Items.Count)
                {
                    _savedList.Items[index] = text;
                    _savedList.SelectedIndex = index;
                }
            }
            finally { _savedUpdating = false; }
        }

        /// <summary>复制选中的已保存请求为一份副本（原条目保留），自动起不重名的名字并选中加载。</summary>
        private void DuplicateSaved()
        {
            if (_renaming) return;
            int index = _savedList.SelectedIndex;
            if (index < 0 || index >= _saved.Count)
            {
                SetStatus("先在左侧列表里选中要复制的请求", error: true);
                return;
            }
            var source = _saved[index];
            string baseName = source.Name + " - 副本";
            string name = baseName;
            int n = 2;
            while (_saved.Any(r => r.Name == name)) name = baseName + " " + n++;
            _saved.Insert(index + 1, CloneSaved(source, name));
            if (!PersistSaved())
            {
                _saved.RemoveAt(index + 1);
                return;
            }
            RefreshSavedList();
            _savedList.SelectedIndex = index + 1;
            SetStatus($"已复制为 {name}（原条目保留；修改后保存即覆盖这份副本）");
        }

        private static SavedHttpRequest CloneSaved(SavedHttpRequest s, string name) => new()
        {
            Name = name,
            Method = s.Method,
            Url = s.Url,
            ContentType = s.ContentType,
            BodyFormat = s.BodyFormat,
            Params = CloneRows(s.Params),
            QueryParams = s.QueryParams == null ? null : CloneRows(s.QueryParams),
            BodyParams = s.BodyParams == null ? null : CloneRows(s.BodyParams),
            Body = s.Body,
            BodyType = s.BodyType,
            BodyIsRaw = s.BodyIsRaw,
            Encoding = s.Encoding,
            Headers = CloneRows(s.Headers),
            Count = s.Count,
            Threads = s.Threads,
        };

        private static string[][] CloneRows(string[][] rows) => rows.Select(r => r.ToArray()).ToArray();

        protected override void OnThemeChangedCore()
        {
            foreach (var b in new[] { _saveButton, _deleteButton })
            {
                string text = b.Content as string ?? "";
                b.Width = ToolUi.FitWidth(text);
                b.Height = ToolUi.RowH;
            }
            // 工具条按钮宽度按字量，字体缩放后重新量一遍
            foreach (var panel in new[] { _queryTools, _rawTools })
                foreach (var child in panel.Children)
                    if (child is Button b)
                    {
                        b.Width = ToolUi.FitWidth(b.Content as string ?? "");
                        b.Height = ToolUi.RowH;
                    }
            _queryPane.RowDefinitions[1].Height = new GridLength(ToolUi.RowH + ToolUi.Gap);
            _bodyHost.RowDefinitions[0].Height = new GridLength(ToolUi.RowH + 10);
            _bodyHost.RowDefinitions[3].Height = new GridLength(ToolUi.RowH + 2);
        }

        private static Button AddRawButton(Panel host, string text, RoutedEventHandler onClick)
        {
            var button = ToolUi.MakeButton(text, false, new Thickness(0, 0, ToolUi.Gap, 0));
            button.Click += onClick;
            host.Children.Add(button);
            return button;
        }

        private Encoding CurrentEncoding() => HttpToolEngine.GetEncoding(ToolUi.ComboText(_encoding));

        /// <summary>键值表当前行，手填的行 Kind 为空按字符串发；查询表没有文件段。</summary>
        private List<HttpParamRow> BodyRows() => ToParamRows(_params.GetRows());

        private List<HttpParamRow> QueryRows() => ToParamRows(_query.GetRows());

        private static List<HttpParamRow> ToParamRows(IEnumerable<KeyValueGrid.RowData> rows)
            => rows.Select(r => new HttpParamRow(r.Key, r.Value, r.Depth,
                r.Tag is HttpParamKind kind ? kind : HttpParamKind.Text, r.IsFile)).ToList();

        private static List<KeyValueGrid.RowData> ToGridRows(IEnumerable<HttpParamRow> rows)
            => rows.Select(r => new KeyValueGrid.RowData(r.Key, r.Value, r.Depth, r.Kind, r.IsFile)).ToList();

        private static string BodyTypeLabel(HttpBodyType type) => type switch
        {
            HttpBodyType.Json => "JSON",
            HttpBodyType.Form => "x-www-form-urlencoded",
            HttpBodyType.Multipart => "multipart/form-data",
            _ => "none"
        };

        private bool IsBodyMethod() => ToolUi.ComboText(_method) is "POST" or "PUT";

        /// <summary>方法切换只影响请求体页可见性与提示，参数本身不动。</summary>
        private void UpdateBodyTypeControls()
        {
            _bodyHost.Visibility = IsBodyMethod() ? Visibility.Visible : Visibility.Collapsed;
            _params.SetTypeColumnVisible(_bodyKind == HttpBodyType.Multipart);
            UpdateBodyHint();
        }

        /// <summary>换请求体形态：先把当前输入收敛成键值行，再按新形态重排原文。</summary>
        private void OnBodyTypeChecked(HttpBodyType next)
        {
            if (_applying) { _bodyKind = next; return; }
            var prev = _bodyKind;
            if (prev == next) return;

            var encoding = CurrentEncoding();
            var rows = BodyRows();
            string raw = (_bodyText.Text ?? "").Trim();
            // 只有 json / form 的框里是用户正文；none 是空框、multipart 是自动预览，都不能当正文回收
            bool verbatim = _rawWins && raw.Length > 0 && prev is HttpBodyType.Json or HttpBodyType.Form;
            bool rescued = false;
            if (verbatim && HttpToolEngine.TryParseBodyAny(raw, encoding, out var parsed))
            {
                rows = parsed;
                rescued = true;
            }

            bool carriesText = next is HttpBodyType.Json or HttpBodyType.Form;
            _syncing = true;
            try
            {
                _params.SetRows(ToGridRows(rows));
                _bodyKind = next;
                if (verbatim && !rescued && !carriesText)
                {
                    // 换不成键值、新形态又没有原文可放：暂存起来，切回 json / form 再放回框里，不静默吃字
                    _rawStash = raw;
                    _rawWins = false;
                    RenderBodyText();
                }
                else if (carriesText && _rawStash != null && _rawStash.Trim().Length > 0)
                {
                    _bodyText.IsReadOnly = false;
                    _bodyText.Text = _rawStash;
                    _rawStash = null;
                    _rawWins = true;
                }
                else RenderBodyText();
            }
            finally { _syncing = false; }
            UpdateBodyTypeControls();

            if (rescued) SetStatus($"原文已换成 {rows.Count} 行参数，并按 {BodyTypeLabel(next)} 重排");
            else if (_rawStash != null) SetStatus("原文拆不成键值，已暂存；切回 JSON / 表单时放回原文框，本次按表格里 " + rows.Count + " 行发送", error: true);
            else if (verbatim) SetStatus("原文无法解析成键值，已保留原样，只换 Content-Type 为 " + BodyTypeLabel(next), error: true);
            else if (rows.Count > 0 && next != HttpBodyType.None) SetStatus($"已按 {BodyTypeLabel(next)} 重排 {rows.Count} 个参数");
            UpdateQueryCounter();
        }

        /// <summary>表格 → 原文：按当前形态组一段文本回填，multipart 给只读预览。</summary>
        private void RenderBodyText()
        {
            var encoding = CurrentEncoding();
            var rows = BodyRows();
            _syncing = true;
            try
            {
                switch (_bodyKind)
                {
                    case HttpBodyType.None:
                        _bodyText.IsReadOnly = true;
                        _bodyText.Text = "";
                        _rawWins = false;
                        break;
                    case HttpBodyType.Multipart:
                        _bodyText.IsReadOnly = true;
                        _bodyText.Text = rows.Count == 0 ? ""
                            : MultipartPreview(HttpToolEngine.SendablePairs(rows), PreviewBoundary);
                        // 预览是自动生成的，绝不能被当成用户正文再解析回表格
                        _rawWins = false;
                        break;
                    default:
                        _bodyText.IsReadOnly = false;
                        // _rawWins：原文拆不成等价键值（或存档就是以原文发的），别拿表格把它盖掉
                        if (!_rawWins)
                        {
                            _bodyText.Text = rows.Count == 0 ? "" : HttpToolEngine.BuildBody(_bodyKind, rows, encoding);
                            _rawWins = false;
                        }
                        break;
                }
            }
            finally { _syncing = false; }
            _params.SetTypeColumnVisible(_bodyKind == HttpBodyType.Multipart);
            UpdateBodyHint();
        }

        /// <summary>原文 → 表格：只有解析结果能等价还原时才回填，否则原文优先按原样发。</summary>
        private void SyncRawToRows(bool quiet)
        {
            // 只有用户真改过原文框才需要回收：none / multipart 的框是空的或自动预览，
            // 而表格刚渲染出去的文本本来就等价于行，再解析一遍只会把生成内容当正文吃回去
            if (_syncing || !_rawWins) return;
            if (_bodyKind is HttpBodyType.None or HttpBodyType.Multipart) { _rawWins = false; return; }
            string raw = (_bodyText.Text ?? "").Trim();
            var encoding = CurrentEncoding();
            _syncing = true;
            try
            {
                if (raw.Length == 0)
                {
                    _params.SetRows(new List<KeyValueGrid.RowData>());
                    _rawWins = false;
                    return;
                }
                if (HttpToolEngine.TryParseBody(raw, _bodyKind, encoding, out var rows))
                {
                    _params.SetRows(ToGridRows(rows));
                    _rawWins = false;
                    _bodyText.Text = HttpToolEngine.BuildBody(_bodyKind, rows, encoding);
                    return;
                }
            }
            finally { _syncing = false; }
            _rawWins = true;
            UpdateBodyHint();
            if (!quiet) SetStatus("原文不是合法的 " + BodyTypeLabel(_bodyKind) + "，将按原文发送", error: true);
        }

        private void UpdateBodyHint()
        {
            if (!IsBodyMethod())
            {
                _bodyHint.Text = "GET / DELETE 不发送请求体；参数写在「查询」页拼进 URL";
                return;
            }
            string hint = _bodyKind switch
            {
                HttpBodyType.None => "none：不发送请求体，表格与参数都留着；请求头里手写 Content-Type 时改按原样 k=v&k=v 发送",
                HttpBodyType.Json => "表格与下方 JSON 双向同步；粘一段原文后点「解析成参数」拆成行，子字段写 user[name]，值留类型则按原类型写",
                HttpBodyType.Form => "表格按所选编码自动 URL 转义成 a=%E4%B8%AD&b=1；粘进来的表单串点「解析成参数」拆回行",
                HttpBodyType.Multipart => "多段表单：段类型选「文件」按文件上传；文本段按 RFC 原样发送，不做 URL 转义",
                _ => ""
            };
            if (_rawWins) hint += "｜当前以原文框内容为准（点「解析成参数」可回填表格）";
            _bodyHint.Text = hint;
        }

        private void UpdateQueryCounter()
        {
            int n = _query.GetRows().Count;
            _queryCounter.Text = n == 0 ? "" : $"{n} 个查询参数";
        }

        /// <summary>把 URL 里手写的 ?a=1&amp;b=2 拆进查询表：URL 只留到 path，参数在表格里可见可改。</summary>
        private void SplitUrlQuery()
        {
            string url = _url.Edit.Text.Trim();
            var split = HttpToolEngine.SplitQuery(url, CurrentEncoding());
            if (split.Value.Count == 0)
            {
                SetStatus("URL 里没有查询串", error: true);
                return;
            }
            var rows = _query.GetRows();
            int added = 0;
            foreach (var r in split.Value)
            {
                if (rows.Any(x => x.Depth == 0 && x.Key == r.Key)) continue;
                rows.Add(new KeyValueGrid.RowData(r.Key, r.Value, r.Depth, r.Kind, r.IsFile));
                added++;
            }
            _syncing = true;
            try { _query.SetRows(rows); }
            finally { _syncing = false; }
            _url.Edit.Text = split.Key;
            UpdateQueryCounter();
            SetStatus($"已从 URL 拆出 {added} 个查询参数（同名键保留表格里的原值）");
        }

        /// <summary>反向操作：查询表内容拼回 URL 并清空表格，方便整段复制或喂给别处。</summary>
        private void MergeQueryIntoUrl()
        {
            var rows = QueryRows();
            if (rows.Count == 0)
            {
                SetStatus("查询表是空的", error: true);
                return;
            }
            _url.Edit.Text = HttpToolEngine.BuildUrl(_url.Edit.Text.Trim(), rows, CurrentEncoding());
            _syncing = true;
            try { _query.SetRows(new List<KeyValueGrid.RowData>()); }
            finally { _syncing = false; }
            UpdateQueryCounter();
            SetStatus($"已把 {rows.Count} 个查询参数拼回 URL 并转义，表格已清空");
        }

        /// <summary>对原文框整段（有选区则只对选区）做 URL 编码 / 解码。</summary>
        private void TransformBodyText(bool encode)
        {
            if (_bodyText.IsReadOnly)
            {
                SetStatus("当前形态的原文是自动生成的，改不了", error: true);
                return;
            }
            var encoding = CurrentEncoding();
            int start = _bodyText.SelectionLength > 0 ? _bodyText.SelectionStart : 0;
            int len = _bodyText.SelectionLength > 0 ? _bodyText.SelectionLength : _bodyText.Text.Length;
            string slice = _bodyText.Text.Substring(start, len);
            string done = encode ? HttpToolEngine.PercentEncode(slice, encoding) : HttpToolEngine.PercentDecode(slice, encoding);
            _bodyText.Text = _bodyText.Text.Remove(start, len).Insert(start, done);
            _bodyText.Select(start, done.Length);
            SetStatus(encode ? "已按 " + encoding.WebName + " 做 URL 编码" : "已按 " + encoding.WebName + " 做 URL 解码");
        }

        private void FormatBodyJson()
        {
            if (_bodyText.IsReadOnly)
            {
                SetStatus("当前形态没有可格式化的原文", error: true);
                return;
            }
            try
            {
                var node = JsonNode.Parse(_bodyText.Text);
                // 缩进只是换个写法，不算用户改了正文：压掉 TextChanged，免得被标成"原文优先"
                _syncing = true;
                try
                {
                    _bodyText.Text = node!.ToJsonString(new JsonSerializerOptions
                    {
                        WriteIndented = true,
                        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                    });
                }
                finally { _syncing = false; }
                SetStatus("请求体 JSON 已格式化（发送时按表格里的参数重排，不保留缩进）");
            }
            catch
            {
                SetStatus("请求体不是 JSON，保持原样", error: true);
            }
        }

        /// <summary>
        /// 把原文框（多半是从别处整段粘来的）解析成上面的键值行：先按当前形态解，
        /// 解不动再按另一种写法试一次，解析成功前不动表格，坏输入不会把已有参数清掉。
        /// </summary>
        private void ParseRawIntoRows()
        {
            if (_bodyKind is HttpBodyType.None or HttpBodyType.Multipart)
            {
                SetStatus("none / 多段式没有整段原文可解析，多段请在上面的表格里逐段填", error: true);
                return;
            }
            string raw = (_bodyText.Text ?? "").Trim();
            if (raw.Length == 0)
            {
                SetStatus("原文框是空的", error: true);
                return;
            }
            var encoding = CurrentEncoding();
            bool sameKind = HttpToolEngine.TryParseBody(raw, _bodyKind, encoding, out var rows);
            if (!sameKind && !HttpToolEngine.TryParseBodyAny(raw, encoding, out rows))
            {
                _rawWins = true;
                UpdateBodyHint();
                SetStatus("原文解析不出等价的键值行，保持按原文发送", error: true);
                return;
            }
            _syncing = true;
            try
            {
                _params.SetRows(ToGridRows(rows));
                _rawStash = null;
                _rawWins = false;
                // 同形态解出来的，缩进/换行照用户原样留着；跨形态解的才换成当前写法的文本
                if (!sameKind) _bodyText.Text = HttpToolEngine.BuildBody(_bodyKind, rows, encoding);
            }
            finally { _syncing = false; }
            UpdateBodyHint();
            SetStatus($"已把原文解析成 {rows.Count} 行参数");
        }

        // ==================== 请求 ====================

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
        private static List<Segment>? BuildSegments(List<HttpParamRow> rows, out string? error)
        {
            error = null;
            var segments = new List<Segment>();
            foreach (var pair in HttpToolEngine.SendablePairs(rows))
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

        /// <summary>
        /// multipart 预览：文本段照原样，文件段只报文件名与大小（不读字节），
        /// boundary 用固定占位串，真实发送时每次随机。
        /// </summary>
        private static string MultipartPreview(List<KeyValuePair<string, HttpParamRow>> pairs, string boundary)
        {
            var sb = new StringBuilder();
            foreach (var pair in pairs)
            {
                bool file = pair.Value.IsFile;
                string path = file ? pair.Value.Value.Trim().Trim('"') : "";
                sb.Append("--").Append(boundary).Append("\r\n");
                // 段名按 multipart 原样写，不做 URL 转义，否则预览和真实报文对不上
                sb.Append("Content-Disposition: form-data; name=\"").Append(pair.Key).Append('"');
                if (file) sb.Append("; filename=\"").Append(Path.GetFileName(path)).Append('"');
                sb.Append("\r\n");
                if (file) sb.Append("Content-Type: ").Append(MimeOf(path)).Append("\r\n");
                sb.Append("\r\n");
                sb.Append(file ? FileText(path) : pair.Value.Value);
                sb.Append("\r\n");
            }
            return sb.Append("--").Append(boundary).Append("--").ToString();
        }

        /// <summary>文件段的预览文案：stat 一下拿到大小，读不到也不报错（预览而已）。</summary>
        private static string FileText(string path)
        {
            if (path.Length == 0) return "<未选择文件>";
            try
            {
                var info = new FileInfo(path);
                return info.Exists ? $"<文件 {info.Name}，{info.Length:N0} 字节>" : $"<文件不存在：{path}>";
            }
            catch (Exception) { return $"<文件读不到：{path}>"; }
        }

        /// <summary>发出去那份的预览：用真实 boundary，和「请求」页要显示的内容一致。</summary>
        private static string SentMultipartPreview(List<Segment> segments, string boundary)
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
            string radioCt = BodyTypeValues[(int)_bodyKind];
            string manualCt = headerPairs.FirstOrDefault(kv =>
                kv.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value?.Trim() ?? "";

            Encoding encoding = HttpToolEngine.GetEncoding(ToolUi.ComboText(_encoding));
            if (isBodyMethod) SyncRawToRows(quiet: true);

            // 查询表里的参数发送时才拼到 URL 上，按所选编码转义
            var queryRows = QueryRows();
            if (queryRows.Count > 0) url = HttpToolEngine.BuildUrl(url, queryRows, encoding);

            string? bodyText = null;
            bool multipart = false;
            string boundary = "";
            string? bodyPreview = null;
            string? sentContentType = null;
            List<Segment> segments = new();
            if (isBodyMethod && _bodyKind != HttpBodyType.None)
            {
                if (_bodyKind == HttpBodyType.Multipart)
                {
                    segments = BuildSegments(BodyRows(), out string? fileError) ?? new List<Segment>();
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
                    bodyPreview = SentMultipartPreview(segments, boundary);
                }
                else
                {
                    var rows = BodyRows();
                    string body = _rawWins ? (_bodyText.Text ?? "").TrimEnd('\r', '\n')
                        : rows.Count > 0 ? HttpToolEngine.BuildBody(_bodyKind, rows, encoding) : "";
                    if (body.Length > 0)
                    {
                        bodyText = body;
                        bodyPreview = body;
                        sentContentType = manualCt.Length > 0 ? manualCt : radioCt;
                    }
                }
            }
            else if (isBodyMethod && manualCt.Length > 0)
            {
                // 选 none 但请求头手写了 Content-Type：按原样 k=v&k=v 组体，留给游戏服那种自己解析原始串的通道
                var rows = BodyRows();
                string body = HttpToolEngine.BuildRawBody(rows);
                if (body.Length > 0)
                {
                    bodyText = body;
                    bodyPreview = body;
                    sentContentType = manualCt;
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
                    SwitchToResponseTab();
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
                    SwitchToResponseTab();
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

        /// <summary>请求完成后自动切到「响应」页签，不用再手动点过去看结果。</summary>
        private void SwitchToResponseTab()
        {
            if (!ReferenceEquals(_inputTabs.SelectedItem, _responseTab)) _inputTabs.SelectedItem = _responseTab;
        }

        private static int ParseBounded(string text, int fallback, int min, int max)
        {
            if (!int.TryParse(text.Trim(), out int value)) value = fallback;
            return Math.Clamp(value, min, max);
        }

        // ==================== 保存档 ====================

        /// <summary>存档放在插件自己的存储目录里（.wxd-work\plugins\tool-http\）。</summary>
        private static string SavedFilePath
        {
            get
            {
                try { return Host.Services.Storage.Resolve("http-requests.json"); }
                catch { return Path.Combine(Path.GetTempPath(), "wxd-http-requests.json"); }
            }
        }

        /// <summary>工具箱时代存档放在宿主的 .wxd-work\http-requests.json，插件化后首次启动时迁过来。</summary>
        private static string LegacySavedFilePath
        {
            get
            {
                try { return Path.Combine(AppContext.BaseDirectory, ".wxd-work", "http-requests.json"); }
                catch { return ""; }
            }
        }

        private void LoadSavedFile()
        {
            try
            {
                string file = SavedFilePath;
                if (!File.Exists(file))
                {
                    string legacy = LegacySavedFilePath;
                    if (!string.IsNullOrEmpty(legacy) && File.Exists(legacy))
                    {
                        _saved.AddRange(HttpToolEngine.DeserializeRequests(File.ReadAllText(legacy)));
                        PersistSaved();   // 迁到插件目录；旧文件保留不动，卸载插件不丢数据
                        RefreshSavedList();
                        return;
                    }
                }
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
            _renaming = false;
            _renameIndex = -1;
            _currentSavedIndex = -1;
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
            if (_savedUpdating || _renaming) return;
            int index = _savedList.SelectedIndex;
            if (index < 0 || index >= _saved.Count) return;
            _currentSavedIndex = index;
            ApplySaved(_saved[index]);
            // 名称框回填当前加载的存档名：改完直接点「保存」就覆盖，不必再手打一遍长名字；
            // 想另存为新请求，改这里的名称再保存即可。
            _saveName.Text = _saved[index].Name;
            SetStatus($"已加载 {_saved[index].Name}");
        }

        /// <summary>读一条存档：形态、两张参数表、原文、请求头一次性回填，全程不做类型转换。</summary>
        private void ApplySaved(SavedHttpRequest saved)
        {
            string[] methods = { "GET", "POST", "PUT", "DELETE" };
            _applying = true;
            try
            {
                int methodIndex = Array.IndexOf(methods, saved.Method);
                _method.SelectedIndex = methodIndex >= 0 ? methodIndex : 0;
                bool bodyMethod = saved.Method is "POST" or "PUT";
                int encIndex = -1;
                for (int i = 0; i < _encoding.Items.Count; i++)
                {
                    if (string.Equals(_encoding.Items[i]?.ToString(), saved.Encoding, StringComparison.OrdinalIgnoreCase))
                    {
                        encIndex = i;
                        break;
                    }
                }
                if (encIndex >= 0) _encoding.SelectedIndex = encIndex;

                var bodyType = HttpToolEngine.ResolveBodyType(saved.BodyType, saved.ContentType, saved.BodyFormat);
                _bodyType[(int)bodyType].IsChecked = true;
                _bodyKind = bodyType;
                _url.Edit.Text = saved.Url;

                // 旧档没分查询/请求体：GET 的行是当年拼 URL 用的，POST 的行是请求体
                var queryRows = RowsFromSaved(saved.QueryParams ?? (bodyMethod ? null : saved.Params));
                var bodyRows = RowsFromSaved(bodyMethod ? saved.BodyParams ?? saved.Params : null);
                _query.SetRows(queryRows);
                _params.SetRows(bodyRows);

                string body = saved.Body ?? "";
                _rawWins = saved.BodyIsRaw
                    ?? (bodyMethod && body.Length > 0 && bodyRows.Count == 0
                        && bodyType is HttpBodyType.Json or HttpBodyType.Form);
                _rawStash = null;
                if (_rawWins)
                {
                    if (bodyType == HttpBodyType.None) _rawStash = body;
                    else if (bodyType is HttpBodyType.Json or HttpBodyType.Form) _bodyText.Text = body;
                }
                RenderBodyText();
                UpdateBodyTypeControls();
                UpdateQueryCounter();

                var headerRows = new List<string[]>(saved.Headers ?? Array.Empty<string[]>());
                // 认不出的自定义 Content-Type 落在 none 上，得写回请求头，否则"手写 CT 发原样串"这条通道读档就断了
                if (bodyType == HttpBodyType.None && !string.IsNullOrWhiteSpace(saved.ContentType)
                    && !headerRows.Any(r => r.Length > 0 && r[0].Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
                    headerRows.Add(new[] { "Content-Type", saved.ContentType! });
                _headers.SetPairs(headerRows);
                _count.Edit.Text = saved.Count.ToString();
                _threads.Edit.Text = saved.Threads.ToString();
            }
            finally { _applying = false; }
        }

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

        private static string[][] SerializeRows(IEnumerable<KeyValueGrid.RowData> rows)
            => rows.Select(r => new[]
            {
                r.Key,
                r.Value,
                r.Depth.ToString(),
                r.Tag is HttpParamKind kind ? kind.ToString() : nameof(HttpParamKind.Text),
                r.IsFile ? "file" : "text"
            }).ToArray();

        private void SaveCurrent()
        {
            string name = _saveName.Text.Trim();
            // 名称框被清空但左侧还选着某条存档：按那条的名字覆盖保存，不让用户卡在「重新输一遍名字」
            if (name.Length == 0)
            {
                int selected = _savedList.SelectedIndex;
                if (selected >= 0 && selected < _saved.Count) name = _saved[selected].Name;
            }
            if (name.Length == 0)
            {
                SetStatus("先在左侧名称框里输入一个名称再保存", error: true);
                return;
            }
            if (_saveName.Text.Trim() != name) _saveName.Text = name;

            SyncRawToRows(quiet: true);   // 原文能收回表格就先收回，存档里两份内容才对得上
            var headerPairs = _headers.GetPairs();
            string manualCt = headerPairs.FirstOrDefault(kv =>
                kv.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value?.Trim() ?? "";
            string contentType = manualCt.Length > 0 ? manualCt : BodyTypeValues[(int)_bodyKind];
            string method = ToolUi.ComboText(_method);
            if (method.Length == 0) method = "GET";
            // 多段式的报文每次重新组，不存整段；none 的正文没地方显示，寄存在 stash 里
            string raw = _bodyKind switch
            {
                HttpBodyType.None => _rawStash ?? "",
                HttpBodyType.Multipart => "",
                _ => (_bodyText.Text ?? "").TrimEnd('\r', '\n')
            };
            var entry = new SavedHttpRequest
            {
                Name = name,
                Method = method,
                Url = _url.Edit.Text.Trim(),
                ContentType = contentType.Length > 0 ? contentType : "",
                BodyType = HttpToolEngine.BodyTypeKey(_bodyKind),
                BodyIsRaw = _rawWins,
                BodyFormat = contentType.Contains("urlencoded", StringComparison.OrdinalIgnoreCase) ? "Form" : "JSON",
                QueryParams = SerializeRows(_query.GetRows()),
                Params = Array.Empty<string[]>(),
                BodyParams = SerializeRows(_params.GetRows()),
                Body = raw,
                Encoding = ToolUi.ComboText(_encoding),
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
                    _currentSavedIndex = overwritten ? index : _saved.Count - 1;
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
