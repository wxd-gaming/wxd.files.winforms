using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// JSON 页签（对齐 WinForms JsonToolPanel）：左边原始文本、右边可折叠 JSON 树。
    /// 支持格式化、压缩成一行、递归 key 排序、全部展开/折叠、按 key/值搜索。
    /// </summary>
    internal sealed class JsonToolPanel : UserControl
    {
        private static readonly JsonSerializerOptions PreviewOptions = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private readonly Dictionary<Button, string> _buttonText = new();
        private readonly List<Button> _buttons = new();
        private readonly List<TreeViewItem> _matches = new();
        private readonly DispatcherTimer _parseTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };

        private readonly TextBox _txtSource;
        private readonly TreeView _tree;
        private readonly ToolField _fldSearch;
        private readonly TextBlock _lblStatus;
        private readonly Grid _splitGrid;
        private readonly ColumnDefinition _leftCol;
        private readonly ColumnDefinition _rightCol;

        private string _searchTerm = "";
        private int _matchIndex = -1;
        private string? _currentPath;
        private Encoding? _currentEncoding;
        private bool _dirty;
        private bool _suppressTextChanged;
        private bool _hasComments;
        private JsonNode? _root;
        private string _tabCaption = "JSON";

        /// <summary>页签标题（文件名 / 未保存 *）变化，由工具集外壳刷新页签文字。</summary>
        internal event EventHandler? CaptionChanged;

        internal string TabCaption => _tabCaption;

        internal JsonToolPanel()
        {
            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Stretch;
            ToolUi.ApplyPanelBackdrop(this);
            AllowDrop = true;
            DragEnter += OnDragEnter;
            Drop += OnFileDrop;

            var root = new DockPanel { LastChildFill = true };

            // ==================== 工具条 ====================
            var top = new ToolbarPanel { WrapContents = false };
            var topScroll = new ScrollViewer
            {
                Content = top,
                Height = 46,
                Padding = new Thickness(ToolUi.Edge, 9, 0, 0),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false
            };
            topScroll.SetResourceReference(Control.BackgroundProperty, "Tk.Chrome");
            DockPanel.SetDock(topScroll, Dock.Top);
            root.Children.Add(topScroll);

            AddTopButton(top, "打开文件…", () => OpenFile());
            AddTopButton(top, "保存", () => Save());
            AddTopButton(top, "另存为…", () => SaveAs());
            AddTopButton(top, "格式化", () => FormatJson());
            AddTopButton(top, "压缩", () => MinifyJson());
            AddTopButton(top, "key 排序", () => SortKeys());
            AddTopButton(top, "全部展开", () => SetAllExpanded(true));
            AddTopButton(top, "全部折叠", () => SetAllExpanded(false));
            AddTopButton(top, "复制结果", () => CopyResult());

            _fldSearch = ToolUi.MakeField("搜索 key / 值", 210, new Thickness(ToolUi.Group, 0, ToolUi.Gap, 0));
            System.Windows.Automation.AutomationProperties.SetAutomationId(_fldSearch.Edit, "jsonSearch");
            _fldSearch.Edit.PreviewKeyDown += OnSearchKeyDown;
            top.Children.Add(_fldSearch);

            var btnPrev = AddTopButton(top, "上一个", () => RunSearch(forward: false), new Thickness(ToolUi.Gap, 0, 0, 0));
            var btnNext = AddTopButton(top, "下一个", () => RunSearch(forward: true), new Thickness(ToolUi.Gap, 0, 0, 0));

            // ==================== 左右分栏 ====================
            _txtSource = ToolUi.MakeEditor();
            System.Windows.Automation.AutomationProperties.SetAutomationId(_txtSource, "jsonSource");
            _txtSource.TextChanged += OnSourceTextChanged;
            _txtSource.AllowDrop = true;
            _txtSource.DragEnter += OnDragEnter;
            _txtSource.Drop += OnFileDrop;

            _tree = new TreeView
            {
                BorderThickness = new Thickness(0),
                AllowDrop = true,
                Background = Brushes.Transparent
            };
            _tree.SetResourceReference(FrameworkElement.StyleProperty, "TkTree");
            _tree.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            _tree.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            _tree.SetResourceReference(Control.FontFamilyProperty, "Tk.FontMono");
            _tree.SetResourceReference(Control.FontSizeProperty, "Tk.FontSizeMono");
            var treeStyle = new Style(typeof(TreeViewItem))
            {
                BasedOn = (Style)Application.Current.Resources["TkTreeItem"]
            };
            treeStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, 22.0));
            treeStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 22.0));
            _tree.ItemContainerStyle = treeStyle;
            System.Windows.Automation.AutomationProperties.SetAutomationId(_tree, "jsonTree");
            _tree.DragEnter += OnDragEnter;
            _tree.Drop += OnFileDrop;

            _leftCol = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 25 };
            _rightCol = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 25 };
            _splitGrid = new Grid();
            _splitGrid.ColumnDefinitions.Add(_leftCol);
            _splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            _splitGrid.ColumnDefinitions.Add(_rightCol);
            _splitGrid.SizeChanged += (_, _) => ApplySplitterLayout();

            var sourceBorder = ToolUi.Bordered(_txtSource);
            var treeBorder = new Border
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Child = _tree
            };
            Grid.SetColumn(sourceBorder, 0);
            Grid.SetColumn(treeBorder, 2);
            _splitGrid.Children.Add(sourceBorder);
            _splitGrid.Children.Add(treeBorder);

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
            // ==================== 状态栏 ====================
            var statusHost = new Border { Height = 26, Background = Brushes.Transparent };
            _lblStatus = new TextBlock
            {
                Text = "打开 JSON 文件或直接粘贴内容",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(ToolUi.Edge, 0, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblStatus.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblStatus.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            statusHost.Child = _lblStatus;
            DockPanel.SetDock(statusHost, Dock.Bottom);
            root.Children.Add(statusHost);
            root.Children.Add(_splitGrid);

            Content = root;

            _parseTimer.Tick += (_, _) =>
            {
                _parseTimer.Stop();
                ParseAndRender();
            };

            Loaded += (_, _) =>
            {
                ApplySplitterLayout();
                Theme.Changed -= OnThemeChanged;
                Theme.Changed += OnThemeChanged;
                AppBackground.Changed -= OnBackdropChanged;
                AppBackground.Changed += OnBackdropChanged;
                OnThemeChanged();
                _txtSource.Focus();
            };
            Unloaded += (_, _) =>
            {
                Theme.Changed -= OnThemeChanged;
                AppBackground.Changed -= OnBackdropChanged;
            };
        }

        private Button AddTopButton(ToolbarPanel top, string text, Action onClick, Thickness? margin = null)
        {
            var b = ToolUi.MakeButton(text, primary: false, margin: margin ?? new Thickness(0, 0, ToolUi.Gap, 0));
            b.Click += (_, _) => onClick();
            top.Children.Add(b);
            _buttons.Add(b);
            _buttonText[b] = text;
            return b;
        }

        private void OnBackdropChanged() => ToolUi.ApplyPanelBackdrop(this);

        private void OnThemeChanged()
        {
            ToolUi.ApplyPanelBackdrop(this);
            foreach (var b in _buttons)
            {
                string text = _buttonText[b];
                b.Width = ToolUi.FitWidth(text);
                b.Height = ToolUi.RowH;
            }
        }

        private void ApplySplitterLayout()
        {
            double width = _splitGrid.ActualWidth;
            if (width < 120) return;
            double min = Math.Min(240, Math.Max(25, (width - 6) / 3));
            _leftCol.MinWidth = min;
            _rightCol.MinWidth = min;
        }

        // ==================== 打开 / 解析 ====================

        private void OpenFile()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "打开 JSON 文件",
                CheckFileExists = true,
                Filter = "JSON 文件 (*.json;*.jsonc)|*.json;*.jsonc|所有文件 (*.*)|*.*"
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            LoadFile(dialog.FileName);
        }

        private bool LoadFile(string path)
        {
            if (_dirty
                && !string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase)
                && !ConfirmDiscardChanges())
                return false;

            try
            {
                string text = TextFileReader.ReadAllText(path);
                var result = JsonToolEngine.Parse(text);

                _currentPath = path;
                _currentEncoding = TextFileReader.DetectEncoding(path);
                _hasComments = JsonToolEngine.ContainsComments(text);

                if (result.Success)
                {
                    // 含注释的 JSONC 不能自动格式化：JsonNode 序列化会丢掉注释。
                    string display = _hasComments ? text : JsonToolEngine.Format(result.Root);
                    SetSourceText(display, suppressChanged: true);
                    _dirty = false;
                    UpdateCaption();
                    ParseAndRender(_hasComments
                        ? "已打开 " + Path.GetFileName(path) + " · 含注释，未自动格式化"
                        : "已打开 " + Path.GetFileName(path) + " · 已格式化");
                }
                else
                {
                    SetSourceText(text, suppressChanged: true);
                    _dirty = false;
                    UpdateCaption();
                    ParseAndRender();
                }

                UpdateCaption();
                return true;
            }
            catch (Exception ex)
            {
                SetStatus("读取失败：" + ex.Message, error: true);
                return false;
            }
        }

        private bool ConfirmDiscardChanges()
            => Alert.ShowConfirm(Window.GetWindow(this),
                "当前文件有未保存的修改，打开新文件会丢失，是否继续？",
                "JSON 工具") == MessageBoxResult.Yes;

        /// <summary>保存到当前文件；没打开过文件时退化为"另存为"。</summary>
        private void Save()
        {
            if (string.IsNullOrEmpty(_currentPath))
            {
                SaveAs();
                return;
            }
            WriteToFile(_currentPath, _currentEncoding ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        private void SaveAs()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "保存 JSON",
                Filter = "JSON 文件 (*.json)|*.json|所有文件 (*.*)|*.*",
                FileName = _currentPath == null ? "untitled.json" : Path.GetFileName(_currentPath),
                InitialDirectory = _currentPath == null ? "" : Path.GetDirectoryName(_currentPath) ?? ""
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

            // 新文件统一 UTF-8 无 BOM
            WriteToFile(dialog.FileName, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        private void WriteToFile(string path, Encoding encoding)
        {
            if (!AtomicFileWriter.TryWriteAllText(path, _txtSource.Text, encoding, out string error))
            {
                SetStatus("保存失败（没有写权限或文件被占用）：" + error, error: true);
                return;
            }

            _currentPath = path;
            _currentEncoding = encoding;
            _dirty = false;
            UpdateCaption();
            SetStatus("已保存：" + path);
        }

        /// <summary>工具集外壳关闭前调用：有未保存修改时询问是否丢弃。</summary>
        internal bool ConfirmClose()
        {
            if (!_dirty) return true;
            return Alert.ShowConfirm(Window.GetWindow(this),
                "JSON 页签有未保存的修改，关闭后丢失。确定关闭吗？", "JSON 工具")
                == MessageBoxResult.Yes;
        }

        private void OnSourceTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressTextChanged) return;
            MarkDirty();
            _parseTimer.Stop();
            _parseTimer.Start();
        }

        private void MarkDirty()
        {
            if (_dirty) return;
            _dirty = true;
            UpdateCaption();
        }

        private void UpdateCaption()
        {
            string suffix = _currentPath == null ? "" : " · " + Path.GetFileName(_currentPath);
            string caption = "JSON" + suffix + (_dirty ? " *" : "");
            if (caption == _tabCaption) return;

            _tabCaption = caption;
            CaptionChanged?.Invoke(this, EventArgs.Empty);
        }

        private void SetSourceText(string text, bool suppressChanged)
        {
            _suppressTextChanged = suppressChanged;
            try
            {
                _txtSource.Text = text;
                _txtSource.CaretIndex = 0;
                _txtSource.SelectionLength = 0;
                _txtSource.ScrollToHome();
            }
            finally
            {
                _suppressTextChanged = false;
            }
        }

        private void ParseAndRender(string? successMessage = null)
        {
            var result = JsonToolEngine.Parse(_txtSource.Text);
            _hasComments = JsonToolEngine.ContainsComments(_txtSource.Text);

            _matches.Clear();
            _searchTerm = "";
            _matchIndex = -1;

            if (!result.Success)
            {
                _root = null;
                _tree.Items.Clear();
                SetStatus(result.Error ?? "JSON 解析失败", error: true);
                return;
            }

            _root = result.Root;
            RebuildTree();

            int count = JsonToolEngine.CountNodes(result.Root);
            string message = successMessage == null
                ? $"解析成功 · {count} 个节点"
                : $"{successMessage} · {count} 个节点";
            if (result.NormalizedKeys)
                message += " · 已为数字 key 补引号";
            SetStatus(message);
        }

        // ==================== 树 ====================

        private void RebuildTree()
        {
            _tree.Items.Clear();
            var rootNode = BuildTreeNode("$ " + Preview(_root), _root);
            _tree.Items.Add(rootNode);
            rootNode.IsExpanded = true;
        }

        private static TreeViewItem BuildTreeNode(string label, JsonNode? node)
        {
            var treeNode = new TreeViewItem { Header = label };

            if (node is JsonObject obj)
            {
                foreach (var property in obj)
                {
                    string childLabel = QuoteKey(property.Key) + ": " + Preview(property.Value);
                    treeNode.Items.Add(BuildTreeNode(childLabel, property.Value));
                }
            }
            else if (node is JsonArray array)
            {
                for (int i = 0; i < array.Count; i++)
                {
                    string childLabel = "[" + i + "]: " + Preview(array[i]);
                    treeNode.Items.Add(BuildTreeNode(childLabel, array[i]));
                }
            }

            return treeNode;
        }

        private static string QuoteKey(string key)
            => JsonValue.Create(key)?.ToJsonString(PreviewOptions) ?? key;

        private static string Preview(JsonNode? node)
        {
            switch (node)
            {
                case null:
                    return "null";
                case JsonObject obj:
                    return "{ }" + (obj.Count > 0 ? $" ({obj.Count})" : "");
                case JsonArray array:
                    return "[ ]" + (array.Count > 0 ? $" ({array.Count})" : "");
                case JsonValue value:
                {
                    string text = value.ToJsonString(PreviewOptions);
                    return text.Length > 80 ? text[..77] + "…" : text;
                }
                default:
                    return node.ToJsonString();
            }
        }

        // ==================== 操作 ====================

        private void FormatJson() => ApplyTransform(root => JsonToolEngine.Format(root), "已格式化");

        private void MinifyJson() => ApplyTransform(root => JsonToolEngine.Minify(root), "已压缩为一行");

        private void SortKeys()
        {
            ApplyTransform(root =>
            {
                var sorted = JsonToolEngine.SortKeys(root);
                return JsonToolEngine.Format(sorted);
            }, "已按 key 排序（递归）");
        }

        private void ApplyTransform(Func<JsonNode?, string> transform, string successMessage)
        {
            var result = JsonToolEngine.Parse(_txtSource.Text);
            if (!result.Success)
            {
                SetStatus(result.Error ?? "JSON 解析失败", error: true);
                return;
            }

            if (_hasComments && Alert.ShowConfirm(Window.GetWindow(this),
                    "当前 JSON 包含注释，此操作会移除注释，是否继续？",
                    "JSON 工具") != MessageBoxResult.Yes)
                return;

            string transformed = transform(result.Root);
            if (string.Equals(transformed, _txtSource.Text, StringComparison.Ordinal))
            {
                // 已经是目标格式：不标脏，避免"点一下格式化就被问保存"
                ParseAndRender(successMessage);
                return;
            }

            SetSourceText(transformed, suppressChanged: true);
            MarkDirty();
            ParseAndRender(successMessage);
        }

        private void CopyResult()
        {
            if (string.IsNullOrEmpty(_txtSource.Text))
            {
                SetStatus("没有可复制的内容", error: true);
                return;
            }

            try
            {
                Clipboard.SetText(_txtSource.Text);
                SetStatus($"已复制到剪贴板（{_txtSource.Text.Length} 字符）");
            }
            catch (Exception ex)
            {
                SetStatus("复制失败：" + ex.Message, error: true);
            }
        }

        private void SetAllExpanded(bool expanded)
        {
            SetExpanded(_tree.Items, expanded);
        }

        private static void SetExpanded(ItemCollection nodes, bool expanded)
        {
            foreach (var item in nodes)
            {
                if (item is not TreeViewItem node) continue;
                node.IsExpanded = expanded;
                SetExpanded(node.Items, expanded);
            }
        }

        // ==================== 搜索 ====================

        private void OnSearchKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            RunSearch(forward: (Keyboard.Modifiers & ModifierKeys.Shift) == 0);
        }

        private void RunSearch(bool forward)
        {
            string term = _fldSearch.Edit.Text.Trim();
            if (term.Length == 0)
            {
                ClearSearch();
                return;
            }

            if (!string.Equals(term, _searchTerm, StringComparison.Ordinal))
            {
                _searchTerm = term;
                CollectMatches(term);
                _matchIndex = -1;
            }

            if (_matches.Count == 0)
            {
                SetStatus($"未找到“{term}”", error: true);
                return;
            }

            _matchIndex = forward
                ? (_matchIndex + 1) % _matches.Count
                : (_matchIndex - 1 + _matches.Count) % _matches.Count;

            var node = _matches[_matchIndex];
            ExpandAncestors(node);
            node.IsSelected = true;
            node.BringIntoView();

            SetStatus($"搜索“{term}”：第 {_matchIndex + 1}/{_matches.Count} 处");
        }

        private void CollectMatches(string term)
        {
            _matches.Clear();
            ResetNodeColors(_tree.Items);

            void Walk(ItemCollection nodes)
            {
                foreach (var item in nodes)
                {
                    if (item is not TreeViewItem node) continue;
                    string label = node.Header?.ToString() ?? "";
                    if (label.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _matches.Add(node);
                        node.SetResourceReference(Control.ForegroundProperty, "Tk.DangerFg");
                    }
                    Walk(node.Items);
                }
            }

            Walk(_tree.Items);
        }

        private void ResetNodeColors(ItemCollection nodes)
        {
            foreach (var item in nodes)
            {
                if (item is not TreeViewItem node) continue;
                node.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
                ResetNodeColors(node.Items);
            }
        }

        private static void ExpandAncestors(TreeViewItem node)
        {
            var current = node;
            while (current != null)
            {
                if (ItemsControl.ItemsControlFromItemContainer(current) is TreeViewItem parent)
                {
                    parent.IsExpanded = true;
                    current = parent;
                }
                else break;
            }
        }

        private void ClearSearch()
        {
            _searchTerm = "";
            _matchIndex = -1;
            _matches.Clear();
            ResetNodeColors(_tree.Items);
            SetStatus("搜索已清除");
        }

        // ==================== 快捷键 / 拖放 / 状态 ====================

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Handled) return;
            var mods = Keyboard.Modifiers;
            if (mods == ModifierKeys.Control && e.Key == Key.O)
            {
                OpenFile();
                e.Handled = true;
            }
            else if (mods == ModifierKeys.Control && e.Key == Key.S)
            {
                Save();
                e.Handled = true;
            }
            else if (mods == ModifierKeys.Control && e.Key == Key.F)
            {
                _fldSearch.Edit.Focus();
                _fldSearch.Edit.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.F3 && (mods == ModifierKeys.None || mods == ModifierKeys.Shift))
            {
                RunSearch(forward: mods == ModifierKeys.None);
                e.Handled = true;
            }
        }

        private static void OnDragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
        }

        private void OnFileDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
            LoadFile(files[0]);
        }

        private void SetStatus(string text, bool error = false)
        {
            _lblStatus.Text = text;
            ToolUi.SetErrorText(_lblStatus, error);
        }
    }
}
