using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace wxd.files.wpf
{
    internal readonly struct DbCompletionItem
    {
        public DbCompletionItem(string text, string kind, string detail, int priority)
        {
            Text = text;
            Kind = kind;
            Detail = detail;
            Priority = priority;
        }

        /// <summary>要插入的文本。</summary>
        public string Text { get; }
        /// <summary>类别标签：库 / 表 / 列 / 函数 / 关键字。</summary>
        public string Kind { get; }
        /// <summary>右侧说明（列的类型、表是否视图）。</summary>
        public string Detail { get; }
        /// <summary>同类前缀匹配时的展示次序，小的靠前。</summary>
        public int Priority { get; }
    }

    internal sealed class DbCompletionContext
    {
        /// <summary>被替换片段的起点（只覆盖最后一个点号之后的部分）。</summary>
        public int Start { get; set; }
        public List<DbCompletionItem> Items { get; } = new();
    }

    /// <summary>
    /// SQL 补全的上下文分析：按光标前的词法判断该给表名、列名还是函数关键字，
    /// 并识别 FROM/JOIN/UPDATE 之后的表与别名，让 users.name 这种限定写法能出列。
    /// </summary>
    internal static class DbSqlCompletion
    {
        private const int MaxItems = 60;

        private static readonly HashSet<string> TableKeywords = new(StringComparer.OrdinalIgnoreCase)
        {
            "FROM", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "CROSS", "NATURAL", "OUTER",
            "UPDATE", "INTO", "TABLE", "USE", "DATABASE", "DATABASES", "SHOW"
        };

        private static readonly HashSet<string> NotTables = new(StringComparer.OrdinalIgnoreCase)
        {
            "SELECT", "WHERE", "SET", "VALUES", "AND", "OR", "ON", "AS", "BY", "GROUP", "ORDER",
            "HAVING", "LIMIT", "OFFSET", "JOIN", "UNION", "ALL", "DISTINCT", "IF", "EXISTS"
        };

        private sealed class Refs
        {
            /// <summary>别名或表名 → "库\t表"。</summary>
            public readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase);
            public readonly List<(string Db, string Table)> Ordered = new();
        }

        /// <summary>高频词排在同类前面：打「SE」想要的是 SELECT 而不是 SET，靠长度排不出来。</summary>
        private static readonly HashSet<string> HotWords = new(System.StringComparer.OrdinalIgnoreCase)
        {
            "SELECT", "FROM", "WHERE", "ORDER", "GROUP", "LIMIT", "OFFSET", "JOIN", "LEFT", "RIGHT", "INNER",
            "ON", "AND", "OR", "NOT", "NULL", "AS", "BY", "ASC", "DESC", "DISTINCT", "LIKE", "IN", "IS",
            "INSERT", "UPDATE", "DELETE", "VALUES", "INTO", "TABLE", "COUNT", "SUM", "AVG", "MAX", "MIN"
        };

        /// <summary>自动弹出所需的最小输入长度：限定写法（点号后）立刻弹，普通词要两个字符。</summary>
        public static int MinAutoLength(string word) => word.IndexOf('.') >= 0 ? 0 : 2;

        public static DbCompletionContext? Build(string text, int caret, DbSchemaCatalog catalog, string? currentDb)
        {
            if (caret < 0 || caret > text.Length) return null;
            string head = text[..caret];
            var tokens = DbSqlEditor.Tokenize(head);
            foreach (var token in tokens)
            {
                if (token.Kind != DbSqlEditor.SqlTokenKind.String && token.Kind != DbSqlEditor.SqlTokenKind.Comment)
                    continue;
                if (caret > token.Start && caret <= token.Start + token.Length) return null;
            }

            int start = caret;
            while (start > 0 && IsWordChar(head[start - 1])) start--;
            string word = head[start..];
            if (word == ".")
            {
                start = caret;
                word = "";
            }

            var refs = CollectRefs(head, tokens, currentDb);
            var items = new List<DbCompletionItem>();
            string prefix;
            int dot = word.LastIndexOf('.');
            if (dot > 0)
            {
                prefix = word[(dot + 1)..];
                start = caret - prefix.Length;
                AddQualified(items, word[..dot], refs, catalog, currentDb);
            }
            else
            {
                prefix = word;
                AddOpen(items, head, tokens, refs, catalog, currentDb);
            }

            var ranked = Rank(items, prefix);
            if (ranked.Count == 0) return null;
            var ctx = new DbCompletionContext { Start = start };
            ctx.Items.AddRange(ranked);
            return ctx;
        }

        private static void AddQualified(List<DbCompletionItem> items, string qualifier, Refs refs,
            DbSchemaCatalog catalog, string? currentDb)
        {
            string[] parts = qualifier.Split('.');
            if (parts.Length >= 2)
            {
                AddColumns(items, catalog.Columns(parts[^2], parts[^1]));
                return;
            }
            string q = parts[0];
            if (catalog.IsDatabase(q))
            {
                foreach (var table in catalog.Tables(q))
                    items.Add(new DbCompletionItem(table.Name, "表", table.IsView ? "视图" : "", 0));
                return;
            }
            if (refs.Map.TryGetValue(q, out string? key))
            {
                string[] kp = key.Split('\t');
                AddColumns(items, catalog.Columns(kp[0], kp[1]));
                return;
            }
            if (!string.IsNullOrEmpty(currentDb)) AddColumns(items, catalog.Columns(currentDb!, q));
        }

        private static void AddOpen(List<DbCompletionItem> items, string head, List<DbSqlEditor.SqlToken> tokens,
            Refs refs, DbSchemaCatalog catalog, string? currentDb)
        {
            string keyword = LastWordBefore(tokens, head);
            if (TableKeywords.Contains(keyword))
            {
                if (!string.IsNullOrEmpty(currentDb))
                {
                    foreach (var table in catalog.Tables(currentDb!))
                        items.Add(new DbCompletionItem(table.Name, "表", table.IsView ? "视图" : "", 0));
                }
                if (keyword.Equals("USE", StringComparison.OrdinalIgnoreCase) ||
                    keyword.Equals("DATABASE", StringComparison.OrdinalIgnoreCase) ||
                    keyword.Equals("DATABASES", StringComparison.OrdinalIgnoreCase) ||
                    keyword.Equals("SHOW", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (string db in catalog.Databases())
                        items.Add(new DbCompletionItem(db, "库", "", 1));
                }
                return;
            }

            foreach ((string db, string table) in refs.Ordered) AddColumns(items, catalog.Columns(db, table));
            // 句首更可能是要写关键字（SE→SELECT），句中（SELECT CO→COUNT）才优先函数
            bool stmtStart = keyword.Length == 0;
            int functionPriority = stmtStart ? 3 : 2;
            int keywordPriority = stmtStart ? 2 : 3;
            foreach (string name in DbSqlEditor.Functions)
                items.Add(new DbCompletionItem(name, "函数", "",
                    HotWords.Contains(name) ? 1 : functionPriority));
            foreach (string name in DbSqlEditor.Keywords)
                items.Add(new DbCompletionItem(name, "关键字", "",
                    HotWords.Contains(name) ? 1 : keywordPriority));
            if (!string.IsNullOrEmpty(currentDb))
            {
                foreach (var table in catalog.Tables(currentDb!))
                    items.Add(new DbCompletionItem(table.Name, "表", table.IsView ? "视图" : "", 4));
            }
        }

        private static void AddColumns(List<DbCompletionItem> items, IReadOnlyList<DbSchemaColumn> columns)
        {
            foreach (var column in columns)
                items.Add(new DbCompletionItem(column.Name, "列",
                    column.IsPrimaryKey ? column.Type + " · 主键" : column.Type, 0));
        }

        /// <summary>扫光标前的语句，收集表引用与别名。</summary>
        private static Refs CollectRefs(string head, List<DbSqlEditor.SqlToken> tokens, string? currentDb)
        {
            var refs = new Refs();
            for (int i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];
                if (!IsWordToken(token)) continue;
                string word = head.Substring(token.Start, token.Length);
                if (!TableKeywords.Contains(word) || word.Equals("SHOW", StringComparison.OrdinalIgnoreCase)) continue;
                int next = NextWord(head, tokens, i + 1);
                if (next < 0) continue;
                string refWord = head.Substring(tokens[next].Start, tokens[next].Length);
                if (NotTables.Contains(refWord)) continue;
                string[] parts = refWord.Split('.');
                string table = parts[^1];
                string db = parts.Length > 1 ? parts[^2] : currentDb ?? "";
                if (db.Length == 0 || table.Length == 0) continue;
                string key = db + "\t" + table;
                if (!refs.Map.ContainsKey(table)) refs.Map[table] = key;
                if (parts.Length > 1 && !refs.Map.ContainsKey(refWord)) refs.Map[refWord] = key;
                refs.Ordered.Add((db, table));

                int alias = NextWord(head, tokens, next + 1);
                if (alias >= 0)
                {
                    string after = head.Substring(tokens[alias].Start, tokens[alias].Length);
                    if (after.Equals("AS", StringComparison.OrdinalIgnoreCase))
                    {
                        int name = NextWord(head, tokens, alias + 1);
                        if (name >= 0) AddAlias(refs, head, tokens[name], key);
                    }
                    else if (tokens[alias].Kind == DbSqlEditor.SqlTokenKind.Plain)
                    {
                        AddAlias(refs, head, tokens[alias], key);
                    }
                }
            }
            return refs;
        }

        private static void AddAlias(Refs refs, string head, DbSqlEditor.SqlToken token, string key)
        {
            string alias = head.Substring(token.Start, token.Length);
            if (alias.Length == 0 || NotTables.Contains(alias) || TableKeywords.Contains(alias)) return;
            refs.Map[alias] = key;
        }

        private static int NextWord(string head, List<DbSqlEditor.SqlToken> tokens, int from)
        {
            for (int i = from; i < tokens.Count; i++)
                if (IsWordToken(tokens[i])) return i;
            return -1;
        }

        private static string LastWordBefore(List<DbSqlEditor.SqlToken> tokens, string head)
        {
            for (int i = tokens.Count - 1; i >= 0; i--)
            {
                var token = tokens[i];
                if (!IsWordToken(token)) continue;
                int end = token.Start + token.Length;
                if (end >= head.Length) continue;
                return head.Substring(token.Start, token.Length);
            }
            return "";
        }

        private static bool IsWordToken(DbSqlEditor.SqlToken token)
        {
            if (token.Kind != DbSqlEditor.SqlTokenKind.Plain && token.Kind != DbSqlEditor.SqlTokenKind.Keyword &&
                token.Kind != DbSqlEditor.SqlTokenKind.Function) return false;
            return token.Length > 0;
        }

        private static bool IsWordChar(char c)
            => char.IsLetterOrDigit(c) || c == '_' || c == '$' || c == '@' || c == '.';

        private static List<DbCompletionItem> Rank(List<DbCompletionItem> items, string prefix)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var scored = new List<(int Rank, int Exact, DbCompletionItem Item)>();
            foreach (var item in items)
            {
                if (!seen.Add(item.Text)) continue;
                int rank;
                if (prefix.Length == 0) rank = 0;
                else if (item.Text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) rank = 0;
                else if (item.Text.IndexOf(prefix, StringComparison.OrdinalIgnoreCase) >= 0) rank = 1;
                else continue;
                int exact = item.Text.Equals(prefix, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                scored.Add((rank, exact, item));
            }
            return scored
                .OrderBy(x => x.Rank)
                .ThenBy(x => x.Exact)
                .ThenBy(x => x.Item.Priority)
                .ThenBy(x => x.Item.Text.Length)
                .ThenBy(x => x.Item.Text, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Item)
                .Take(MaxItems)
                .ToList();
        }
    }

    /// <summary>
    /// SQL 补全下拉框：Popup 里自绘等宽行（类别 / 名称 / 说明），选中态沿用结果网格的 Tk.Selection 配色。
    /// 焦点始终留在编辑器里，键盘事件由 DbSqlEditor 转发过来。
    /// </summary>
    internal sealed class DbCompletionPopup
    {
        private const double RowHeight = 22;
        private const int VisibleRows = 12;

        private readonly DbSqlEditor _owner;
        private readonly Popup _popup;
        private readonly ItemsControl _list;
        private readonly ScrollViewer _scroll;
        private readonly List<DbCompletionItem> _items = new();
        private readonly List<Border> _rows = new();
        private int _selected = -1;
        private int _start = -1;
        private int _length;
        private string _lastWord = "";
        private string _acceptedWord = "";

        public DbCompletionPopup(DbSqlEditor owner)
        {
            _owner = owner;
            _list = new ItemsControl { Focusable = false };
            _scroll = new ScrollViewer
            {
                Focusable = false,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = VisibleRows * RowHeight,
                Content = _list
            };
            var border = new Border
            {
                BorderThickness = new Thickness(1),
                Child = _scroll,
                MinWidth = 260,
                MaxWidth = 460
            };
            border.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            border.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            // AllowsTransparency 关掉：低完整性/远程桌面下层窗口不稳，直角面板反而更可靠
            _popup = new Popup
            {
                Child = border,
                PlacementTarget = owner.Editor,
                Placement = PlacementMode.Relative,
                StaysOpen = true,
                AllowsTransparency = false,
                Focusable = false
            };
        }

        public bool IsOpen => _popup.IsOpen;

        /// <summary>编辑器滚动或换行后把列表挪回光标下方。</summary>
        public void Reposition()
        {
            if (_popup.IsOpen) Place();
        }

        /// <summary>重新算候选并刷新列表；force 为 true 时无视最小长度门槛（Ctrl+Space）。</summary>
        public void Refresh(bool force)
        {
            string text = _owner.EditorText;
            int caret = _owner.CaretIndex;
            string word = WordAt(text, caret);
            if (!force)
            {
                if (word == _acceptedWord) return;
                if (_popup.IsOpen && word == _lastWord)
                {
                    Place();
                    return;
                }
                if (word.Length < DbSqlCompletion.MinAutoLength(word))
                {
                    Close();
                    return;
                }
            }

            var ctx = _owner.BuildCompletion(text, caret);
            if (ctx == null || ctx.Items.Count == 0)
            {
                Close();
                return;
            }
            _items.Clear();
            _items.AddRange(ctx.Items);
            _start = ctx.Start;
            _length = caret - ctx.Start;
            _acceptedWord = "";
            _lastWord = word;
            RebuildRows();
            Select(0);
            Place();
            _popup.IsOpen = true;
        }

        public void Close()
        {
            if (!_popup.IsOpen) return;
            _popup.IsOpen = false;
            _items.Clear();
            _rows.Clear();
            _list.Items.Clear();
            _selected = -1;
            _start = -1;
            _length = 0;
            _lastWord = "";
        }

        /// <summary>Esc 关闭：同一个词内不再自动弹出，改动词后再恢复。</summary>
        public void CloseByUser()
        {
            _acceptedWord = WordAt(_owner.EditorText, _owner.CaretIndex);
            Close();
        }

        public void Move(int delta)
        {
            if (!_popup.IsOpen || _items.Count == 0) return;
            int index = _selected < 0 ? (delta > 0 ? 0 : _items.Count - 1) : _selected + delta;
            Select(Math.Max(0, Math.Min(_items.Count - 1, index)));
        }

        public bool AcceptSelected()
        {
            if (!_popup.IsOpen || _selected < 0 || _selected >= _items.Count) return false;
            Accept(_items[_selected]);
            return true;
        }

        private void Accept(DbCompletionItem item)
        {
            string insert = item.Text;
            int caretBack = 0;
            if (item.Kind == "函数" && !_owner.NextCharIs('('))
            {
                insert += "()";
                caretBack = 1;
            }
            // Close() 会清掉 _start/_length，必须先取快照，否则替换落到无效区间上
            int start = _start;
            int length = Math.Max(0, _length);
            _acceptedWord = item.Text;
            Close();
            _owner.ReplaceRange(start, length, insert, caretBack);
        }

        private void RebuildRows()
        {
            _list.Items.Clear();
            _rows.Clear();
            // 行是新建的，旧的选中下标会让随后的 Select(0) 提前返回，第一项就没了高亮
            _selected = -1;
            for (int i = 0; i < _items.Count; i++)
            {
                int index = i;
                var row = BuildRow(_items[i]);
                row.PreviewMouseLeftButtonDown += (_, e) =>
                {
                    if (e.ButtonState != MouseButtonState.Pressed || index >= _items.Count) return;
                    e.Handled = true;
                    Accept(_items[index]);
                };
                row.MouseMove += (_, e) =>
                {
                    if (e.LeftButton != MouseButtonState.Pressed && index != _selected) Select(index);
                };
                _rows.Add(row);
                _list.Items.Add(row);
            }
        }

        private Border BuildRow(DbCompletionItem item)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var kind = new TextBlock
            {
                Text = item.Kind,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                TextTrimming = System.Windows.TextTrimming.CharacterEllipsis,
                FontSize = FontSize()
            };
            kind.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            Grid.SetColumn(kind, 0);
            grid.Children.Add(kind);

            var name = new TextBlock
            {
                Text = item.Text,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                TextTrimming = System.Windows.TextTrimming.CharacterEllipsis,
                FontSize = FontSize()
            };
            name.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontMono");
            Grid.SetColumn(name, 1);
            grid.Children.Add(name);

            var detail = new TextBlock
            {
                Text = item.Detail,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = FontSize()
            };
            detail.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            Grid.SetColumn(detail, 2);
            grid.Children.Add(detail);

            var row = new Border
            {
                Height = RowHeight,
                Padding = new Thickness(8, 0, 8, 0),
                Child = grid,
                Background = System.Windows.Media.Brushes.Transparent,
                Tag = (kind, name, detail)
            };
            Paint(row, false);
            return row;
        }

        private static double FontSize()
            => Application.Current?.TryFindResource("Tk.FontSizeMono") is double size ? size : 12.5;

        private void Paint(Border row, bool selected)
        {
            row.SetResourceReference(Border.BackgroundProperty, selected ? "Tk.Selection" : "Tk.Surface");
            if (row.Tag is not (TextBlock kind, TextBlock name, TextBlock detail)) return;
            name.SetResourceReference(TextBlock.ForegroundProperty, selected ? "Tk.SelectionText" : "Tk.Text");
            kind.SetResourceReference(TextBlock.ForegroundProperty, selected ? "Tk.SelectionText" : "Tk.Muted");
            detail.SetResourceReference(TextBlock.ForegroundProperty, selected ? "Tk.SelectionText" : "Tk.Muted");
        }

        private void Select(int index)
        {
            if (index == _selected || _rows.Count == 0) return;
            if (_selected >= 0 && _selected < _rows.Count) Paint(_rows[_selected], false);
            _selected = index;
            Paint(_rows[_selected], true);
            EnsureVisible();
        }

        private void EnsureVisible()
        {
            double top = _selected * RowHeight;
            double offset = _scroll.VerticalOffset;
            double viewport = _scroll.ViewportHeight > 0 ? _scroll.ViewportHeight : VisibleRows * RowHeight;
            if (top < offset) _scroll.ScrollToVerticalOffset(top);
            else if (top + RowHeight > offset + viewport) _scroll.ScrollToVerticalOffset(top + RowHeight - viewport);
        }

        private void Place()
        {
            Rect rect = _owner.CaretRect();
            if (rect.IsEmpty)
            {
                Close();
                return;
            }
            var target = _owner.Editor;
            double full = Math.Min(Math.Max(_items.Count, 1), VisibleRows) * RowHeight + 2;
            double width = _popup.Child is FrameworkElement fe && fe.ActualWidth > 0 ? fe.ActualWidth : 260;

            // 偏移是相对编辑器的，可用空间却要看整个窗口：SQL 面板常常比列表矮，
            // 只按编辑器视口判断会得出「上下都放不下」，再往下就伸出窗口外。
            var win = Window.GetWindow(target);
            double originX = 0, originY = 0;
            if (win != null)
            {
                try
                {
                    Point p = target.TransformToAncestor(win).Transform(new Point(0, 0));
                    originX = p.X;
                    originY = p.Y;
                }
                catch
                {
                    win = null;
                }
            }
            double winHeight = win?.ActualHeight ?? 0;
            double spaceBelow = winHeight > 0 ? winHeight - originY - rect.Bottom - 6 : full;
            double spaceAbove = winHeight > 0 ? originY + rect.Top - 6 : 0;

            bool above = false;
            double height = full;
            if (full > spaceBelow)
            {
                if (spaceAbove > spaceBelow)
                {
                    above = true;
                    height = Math.Min(full, spaceAbove);
                }
                else
                {
                    height = Math.Min(full, Math.Max(spaceBelow, 3 * RowHeight));
                }
            }
            if (above && height < 3 * RowHeight)
            {
                above = false;
                height = Math.Max(full, 3 * RowHeight);
            }

            _scroll.MaxHeight = height;
            _popup.VerticalOffset = above ? rect.Top - height - 2 : rect.Bottom + 2;

            double left = rect.Left;
            double winWidth = win?.ActualWidth ?? 0;
            if (winWidth > 0 && originX + left + width > winWidth)
                left = Math.Max(0, winWidth - originX - width);
            _popup.HorizontalOffset = left;
        }

        private static string WordAt(string text, int caret)
        {
            if (caret < 0 || caret > text.Length) return "";
            int start = caret;
            while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_' ||
                                 text[start - 1] == '$' || text[start - 1] == '@' || text[start - 1] == '.'))
                start--;
            return text[start..caret];
        }
    }
}
