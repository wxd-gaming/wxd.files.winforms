using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// SQL 编辑器：左侧自绘行号槽 + 关键字着色。
    /// TextBox 前景透明（保留原生输入/撤销/选区/滚动），文字由下层按 token 逐段绘制，
    /// 每个 token 的落点取自 TextBox 自己的 GetRectFromCharacterIndex，保证与原生排版逐像素对齐。
    /// </summary>
    internal sealed class DbSqlEditor : UserControl
    {
        private readonly TextBox _editor;
        private readonly TextBlock _placeholder;
        private readonly SqlTokenLayer _tokenLayer;
        private readonly LineNumberGutter _gutter;
        private List<SqlToken> _tokens = new();
        private string _tokenSource = "";
        private bool _themeHooked;

        public DbSqlEditor()
        {
            var root = new Grid();
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _gutter = new LineNumberGutter(this);
            Grid.SetColumn(_gutter, 0);
            root.Children.Add(_gutter);

            var host = new Grid();
            _tokenLayer = new SqlTokenLayer(this);
            host.Children.Add(_tokenLayer);

            _editor = new TextBox
            {
                AcceptsReturn = true,
                AcceptsTab = true,
                TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalContentAlignment = VerticalAlignment.Top,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(8, 6, 8, 6)
            };
            _editor.SetResourceReference(Control.FontFamilyProperty, "Tk.FontMono");
            _editor.SetResourceReference(Control.FontSizeProperty, "Tk.FontSizeMono");
            _editor.SetResourceReference(TextBoxBase.CaretBrushProperty, "Tk.Text");
            _editor.SetResourceReference(TextBoxBase.SelectionBrushProperty, "Tk.Selection");
            // 文字由下层绘制：前景透明，选区仍靠选区底色表达
            _editor.Foreground = Brushes.Transparent;
            _editor.TextChanged += (_, e) =>
            {
                InvalidateTokens();
                UpdatePlaceholder();
                TextChanged?.Invoke(this, e);
            };
            _editor.PreviewKeyDown += (_, e) => EditorPreviewKeyDown?.Invoke(this, e);
            _editor.Loaded += (_, _) => HookEditorScroll();
            host.Children.Add(_editor);

            _placeholder = new TextBlock
            {
                IsHitTestVisible = false,
                Margin = new Thickness(10, 8, 0, 0),
                VerticalAlignment = VerticalAlignment.Top
            };
            _placeholder.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _placeholder.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _placeholder.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            host.Children.Add(_placeholder);

            Grid.SetColumn(host, 1);
            root.Children.Add(host);

            Content = root;
            Loaded += (_, _) => HookTheme();
            Unloaded += (_, _) => UnhookTheme();
            SizeChanged += (_, _) => InvalidateVisualLayers();
        }

        /// <summary>内部 TextBox：宿主需要挂 AutomationId 或额外按键处理时用。</summary>
        public TextBox Editor => _editor;

        public string Text
        {
            get => _editor.Text;
            set => _editor.Text = value ?? "";
        }

        public string SelectedText => _editor.SelectedText;
        public int SelectionStart => _editor.SelectionStart;
        public int SelectionLength => _editor.SelectionLength;

        public string Placeholder
        {
            get => _placeholder.Text;
            set { _placeholder.Text = value ?? ""; UpdatePlaceholder(); }
        }

        public event TextChangedEventHandler? TextChanged;
        public event KeyEventHandler? EditorPreviewKeyDown;

        public new bool Focus() => _editor.Focus();

        private void HookTheme()
        {
            if (_themeHooked) return;
            _themeHooked = true;
            Theme.Changed += OnThemeChanged;
        }

        private void UnhookTheme()
        {
            if (!_themeHooked) return;
            _themeHooked = false;
            Theme.Changed -= OnThemeChanged;
        }

        private void OnThemeChanged() => InvalidateVisualLayers();

        /// <summary>TextBox 内部滚动条滚动时重画行号与着色层（文字落点已含滚动偏移）。</summary>
        private void HookEditorScroll()
        {
            var scroll = FindScrollViewer(_editor);
            if (scroll == null) return;
            scroll.ScrollChanged += (_, _) => InvalidateVisualLayers();
        }

        private static ScrollViewer? FindScrollViewer(DependencyObject root)
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is ScrollViewer sv) return sv;
                var found = FindScrollViewer(child);
                if (found != null) return found;
            }
            return null;
        }

        private void UpdatePlaceholder()
            => _placeholder.Visibility = string.IsNullOrEmpty(_editor.Text) ? Visibility.Visible : Visibility.Collapsed;

        private void InvalidateTokens()
        {
            _tokenSource = "";
            InvalidateVisualLayers();
        }

        private void InvalidateVisualLayers()
        {
            _tokenLayer.InvalidateVisual();
            _gutter.InvalidateVisual();
            _gutter.InvalidateMeasure();
        }

        // ==================== 排版度量 ====================

        /// <summary>行数与首行顶边、行高；TextBox 尚未排版时返回 false。</summary>
        internal bool TryGetLineMetrics(out int lineCount, out double firstTop, out double lineHeight)
        {
            string text = _editor.Text ?? "";
            lineCount = 1;
            for (int i = 0; i < text.Length; i++)
                if (text[i] == '\n') lineCount++;

            firstTop = 0;
            lineHeight = 0;
            Rect first = SafeRect(0);
            if (first.IsEmpty) return false;
            firstTop = first.Top;
            lineHeight = first.Height;

            if (lineCount > 1)
            {
                int lastStart = text.LastIndexOf('\n') + 1;
                Rect last = SafeRect(lastStart);
                if (!last.IsEmpty && last.Top > first.Top)
                    lineHeight = (last.Top - first.Top) / (lineCount - 1);
            }
            if (lineHeight <= 0) lineHeight = first.Height > 0 ? first.Height : _editor.FontSize * 1.4;
            return true;
        }

        internal Rect SafeRect(int index)
        {
            try
            {
                if (index < 0 || index > _editor.Text.Length) return Rect.Empty;
                Rect r = _editor.GetRectFromCharacterIndex(index);
                if (double.IsNaN(r.Top) || double.IsNaN(r.Left)) return Rect.Empty;
                return r;
            }
            catch
            {
                return Rect.Empty;
            }
        }

        internal double CharWidth
        {
            get
            {
                Rect a = SafeRect(0);
                Rect b = SafeRect(1);
                if (!a.IsEmpty && !b.IsEmpty && b.Left > a.Left) return b.Left - a.Left;
                return _editor.FontSize * 0.6;
            }
        }

        // ==================== 词法 ====================

        private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
        {
            "SELECT","FROM","WHERE","GROUP","BY","ORDER","HAVING","LIMIT","OFFSET","JOIN","INNER","LEFT","RIGHT",
            "FULL","OUTER","CROSS","ON","USING","AS","AND","OR","NOT","IN","EXISTS","BETWEEN","LIKE","IS","NULL",
            "INSERT","INTO","VALUES","UPDATE","SET","DELETE","CREATE","ALTER","DROP","TRUNCATE","RENAME","TABLE",
            "VIEW","INDEX","UNIQUE","PRIMARY","KEY","FOREIGN","REFERENCES","CONSTRAINT","DEFAULT","AUTO_INCREMENT",
            "ENGINE","CHARSET","COLLATE","COMMENT","ADD","MODIFY","CHANGE","COLUMN","IF","CASE","WHEN","THEN","ELSE",
            "END","UNION","ALL","DISTINCT","ASC","DESC","WITH","RECURSIVE","OVER","PARTITION","ROWS","RANGE",
            "BEGIN","COMMIT","ROLLBACK","START","TRANSACTION","SAVEPOINT","LOCK","UNLOCK","TABLES","DATABASE",
            "DATABASES","SHOW","DESCRIBE","EXPLAIN","USE","GRANT","REVOKE","PRIVILEGES","TO","FOR","DUPLICATE",
            "REPLACE","LOW_PRIORITY","QUICK","DELAYED","HIGH_PRIORITY","STRAIGHT_JOIN","FORCE","NATURAL","IGNORE"
        };

        private static readonly HashSet<string> Functions = new(StringComparer.Ordinal)
        {
            "COUNT","SUM","AVG","MIN","MAX","NOW","CURDATE","CURTIME","DATE","YEAR","MONTH","DAY","HOUR","MINUTE",
            "SECOND","CONCAT","CONCAT_WS","SUBSTRING","SUBSTR","LENGTH","CHAR_LENGTH","UPPER","LOWER","TRIM","LTRIM",
            "RTRIM","COALESCE","IFNULL","NULLIF","CAST","CONVERT","ROUND","FLOOR","CEIL","CEILING","ABS","MOD","RAND",
            "UUID","VERSION","DATABASE","USER","CURRENT_USER","CURRENT_TIMESTAMP","LOCALTIME","DATE_FORMAT","DATEDIFF",
            "DATE_ADD","DATE_SUB","TIMESTAMPDIFF","GROUP_CONCAT","JSON_EXTRACT","JSON_OBJECT","JSON_ARRAY",
            "ROW_NUMBER","RANK","DENSE_RANK","LAG","LEAD","INSTR","LOCATE"
        };

        internal enum SqlTokenKind { Plain, Keyword, Function, String, Number, Comment }

        internal readonly struct SqlToken
        {
            public SqlToken(int start, int length, SqlTokenKind kind)
            {
                Start = start;
                Length = length;
                Kind = kind;
            }

            public int Start { get; }
            public int Length { get; }
            public SqlTokenKind Kind { get; }
        }

        internal List<SqlToken> EnsureTokens(string text)
        {
            if (string.Equals(_tokenSource, text, StringComparison.Ordinal)) return _tokens;
            _tokenSource = text;
            _tokens = Tokenize(text);
            return _tokens;
        }

        private static List<SqlToken> Tokenize(string text)
        {
            var list = new List<SqlToken>();
            int i = 0;
            int n = text.Length;
            while (i < n)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }

                // 注释：-- / # 到行尾；/* */ 可跨行
                if ((c == '-' && i + 1 < n && text[i + 1] == '-') || c == '#')
                {
                    int start = i;
                    while (i < n && text[i] != '\n' && text[i] != '\r') i++;
                    list.Add(new SqlToken(start, i - start, SqlTokenKind.Comment));
                    continue;
                }
                if (c == '/' && i + 1 < n && text[i + 1] == '*')
                {
                    int start = i;
                    i += 2;
                    while (i + 1 < n && !(text[i] == '*' && text[i + 1] == '/')) i++;
                    i = i + 1 < n ? i + 2 : n;
                    list.Add(new SqlToken(start, i - start, SqlTokenKind.Comment));
                    continue;
                }

                // 字符串：'...'（'' 与 \' 转义）、"..."（"" 转义）
                if (c == '\'' || c == '"')
                {
                    char quote = c;
                    int start = i;
                    i++;
                    while (i < n)
                    {
                        if (text[i] == '\\' && i + 1 < n) { i += 2; continue; }
                        if (text[i] == quote)
                        {
                            if (i + 1 < n && text[i + 1] == quote) { i += 2; continue; }
                            i++;
                            break;
                        }
                        i++;
                    }
                    list.Add(new SqlToken(start, i - start, SqlTokenKind.String));
                    continue;
                }

                // 反引号标识符：按正文色画
                if (c == '`')
                {
                    int start = i;
                    i++;
                    while (i < n && text[i] != '`') i++;
                    if (i < n) i++;
                    list.Add(new SqlToken(start, i - start, SqlTokenKind.Plain));
                    continue;
                }

                if (char.IsDigit(c) || (c == '.' && i + 1 < n && char.IsDigit(text[i + 1])))
                {
                    int start = i;
                    while (i < n && (char.IsDigit(text[i]) || text[i] == '.' || text[i] == 'x' || text[i] == 'X' ||
                                     (text[i] >= 'a' && text[i] <= 'f') || (text[i] >= 'A' && text[i] <= 'F') ||
                                     text[i] == 'e' || text[i] == 'E'))
                        i++;
                    list.Add(new SqlToken(start, i - start, SqlTokenKind.Number));
                    continue;
                }

                if (char.IsLetter(c) || c == '_' || c == '@' || c == '$')
                {
                    int start = i;
                    while (i < n && (char.IsLetterOrDigit(text[i]) || text[i] == '_' || text[i] == '@' ||
                                     text[i] == '$' || text[i] == '.')) i++;
                    string word = text[start..i];
                    string upper = word.ToUpperInvariant();
                    int after = i;
                    while (after < n && char.IsWhiteSpace(text[after])) after++;
                    bool call = after < n && text[after] == '(';
                    SqlTokenKind kind = Keywords.Contains(upper)
                        ? SqlTokenKind.Keyword
                        : (Functions.Contains(upper) || call ? SqlTokenKind.Function : SqlTokenKind.Plain);
                    list.Add(new SqlToken(start, i - start, kind));
                    continue;
                }

                list.Add(new SqlToken(i, 1, SqlTokenKind.Plain));
                i++;
            }
            return list;
        }

        internal Brush BrushFor(SqlTokenKind kind)
        {
            string key = kind switch
            {
                SqlTokenKind.Keyword => "Tk.SqlKeyword",
                SqlTokenKind.Function => "Tk.SqlFunction",
                SqlTokenKind.String => "Tk.SqlString",
                SqlTokenKind.Number => "Tk.SqlNumber",
                SqlTokenKind.Comment => "Tk.Muted",
                _ => "Tk.Text"
            };
            return Application.Current?.TryFindResource(key) as Brush ?? Brushes.Black;
        }

        // ==================== 绘制层 ====================

        private sealed class SqlTokenLayer : FrameworkElement
        {
            private readonly DbSqlEditor _owner;

            public SqlTokenLayer(DbSqlEditor owner)
            {
                _owner = owner;
                IsHitTestVisible = false;
            }

            protected override void OnRender(DrawingContext dc)
            {
                TextBox editor = _owner._editor;
                if (editor == null) return;
                string text = editor.Text;
                if (string.IsNullOrEmpty(text)) return;

                List<SqlToken> tokens = _owner.EnsureTokens(text);
                double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                var typeface = new Typeface(editor.FontFamily, FontStyles.Normal, editor.FontWeight, editor.FontStretch);
                double fontSize = editor.FontSize;
                double height = ActualHeight;
                if (height <= 0) return;

                var brushes = new Dictionary<SqlTokenKind, Brush>();
                Brush Brush(SqlTokenKind kind)
                {
                    if (!brushes.TryGetValue(kind, out var b))
                    {
                        b = _owner.BrushFor(kind);
                        brushes[kind] = b;
                    }
                    return b;
                }

                foreach (SqlToken token in tokens)
                {
                    int segStart = token.Start;
                    int end = token.Start + token.Length;
                    while (segStart < end)
                    {
                        int nl = text.IndexOfAny(new[] { '\r', '\n' }, segStart, end - segStart);
                        int segEnd = nl < 0 ? end : nl;
                        if (segEnd > segStart)
                        {
                            Rect r = _owner.SafeRect(segStart);
                            if (!r.IsEmpty && r.Top > -fontSize * 3 && r.Top < height + fontSize)
                            {
                                string seg = text.Substring(segStart, segEnd - segStart);
                                var ft = new FormattedText(seg, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                                    typeface, fontSize, Brush(token.Kind), dpi);
                                dc.DrawText(ft, new Point(r.Left, r.Top));
                            }
                        }
                        segStart = nl < 0 ? end : nl + 1;
                    }
                }
            }
        }

        private sealed class LineNumberGutter : FrameworkElement
        {
            private const double PadLeft = 8;
            private const double PadRight = 8;

            private readonly DbSqlEditor _owner;

            public LineNumberGutter(DbSqlEditor owner)
            {
                _owner = owner;
                IsHitTestVisible = false;
            }

            protected override Size MeasureOverride(Size availableSize)
            {
                TextBox editor = _owner._editor;
                double fontSize = editor?.FontSize ?? 12;
                double charWidth = editor != null ? _owner.CharWidth : fontSize * 0.6;
                string text = editor?.Text ?? "";
                int lines = 1;
                for (int i = 0; i < text.Length; i++)
                    if (text[i] == '\n') lines++;
                int digits = Math.Max(2, lines);
                int width = (int)Math.Ceiling(digits * charWidth + PadLeft + PadRight);
                return new Size(width, 0);
            }

            protected override void OnRender(DrawingContext dc)
            {
                TextBox editor = _owner._editor;
                if (editor == null) return;
                if (!_owner.TryGetLineMetrics(out int lineCount, out double firstTop, out double lineHeight)) return;

                double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                var typeface = new Typeface(editor.FontFamily, FontStyles.Normal, editor.FontWeight, editor.FontStretch);
                double fontSize = editor.FontSize;
                Brush brush = Application.Current?.TryFindResource("Tk.Muted") as Brush ?? Brushes.Gray;
                double width = ActualWidth;
                double height = ActualHeight;

                for (int i = 0; i < lineCount; i++)
                {
                    double top = firstTop + i * lineHeight;
                    if (top < -lineHeight || top > height) continue;
                    string label = (i + 1).ToString(CultureInfo.InvariantCulture);
                    var ft = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        typeface, fontSize, brush, dpi);
                    double x = Math.Max(PadLeft, width - PadRight - ft.WidthIncludingTrailingWhitespace);
                    dc.DrawText(ft, new Point(x, top));
                }
            }
        }
    }
}
