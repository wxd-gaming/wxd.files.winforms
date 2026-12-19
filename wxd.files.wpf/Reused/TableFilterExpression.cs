using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace wxd.files.winforms
{
    /// <summary>
    /// 表格高级过滤表达式：and / or / 括号 +「列名 操作符 值」+ @line 虚拟列。
    /// 语法与求值口径从 TableBrowserControl 的私有实现搬出来，WinForms 和 WPF 共用一份，
    /// 因此这里只允许纯逻辑（不得出现 Control / Color / Font 之类界面类型）。
    /// 表达式解析一次、逐行复用；列索引在首次求值时解析并缓存，列名校验走 CollectUnknownColumns。
    /// </summary>
    public sealed class TableFilterExpression
    {
        private abstract class Node { }

        private sealed class BinNode : Node
        {
            public string Op = "";          // "and" / "or"
            public Node Left = null!;
            public Node Right = null!;
        }

        private sealed class CondNode : Node
        {
            public string? ColumnName;      // 原始列名；null 表示未指定列（全列模糊）
            public int ColumnIndex = -1;    // 缓存的列索引，-1 = 未解析或解析失败
            public bool Resolved;
            public string CompareOp = "";   // "=", "!=", "<>", ">", "<", ">=", "<=", "like", ""（全列模糊）
            public string Value = "";
            public bool IsLineFilter;       // @line 比的是行号区显示的物理行号，不是数据列
        }

        private readonly Node _root;

        private TableFilterExpression(Node root) => _root = root;

        /// <summary>解析表达式；空串返回 null（调用方按“不过滤”处理）。</summary>
        public static TableFilterExpression? Parse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            return new TableFilterExpression(Compile(text.Trim()));
        }

        /// <summary>
        /// 对一行求值。resolveColumn 把列名换成原始列索引（-1 = 不存在），
        /// searchColumns 是未指定列时要扫的可见列索引。
        /// </summary>
        public bool Matches(IList<string> cells, int? lineNumber, Func<string, int> resolveColumn, IList<int> searchColumns)
            => Evaluate(_root, cells, lineNumber, resolveColumn, searchColumns);

        /// <summary>表达式里引用到但表内不存在的列名（编译期提示用，不影响缓存）。</summary>
        public IReadOnlyList<string> CollectUnknownColumns(Func<string, bool> columnExists)
        {
            var missing = new List<string>();
            Collect(_root, columnExists, missing);
            return missing;
        }

        /// <summary>
        /// 收集这一行里真正命中条件的原始列索引（过滤命中高亮用）。
        /// 与 Matches 不同：这里左右两侧都走，不做短路，否则 and 的右半边永远不标色。
        /// </summary>
        public void CollectMatchCols(IList<string> cells, Func<string, int> resolveColumn,
            IList<int> searchColumns, HashSet<int> result)
            => CollectMatch(_root, cells, resolveColumn, searchColumns, result);

        private static void CollectMatch(Node node, IList<string> cells, Func<string, int> resolveColumn,
            IList<int> searchColumns, HashSet<int> result)
        {
            switch (node)
            {
                case BinNode bin:
                    CollectMatch(bin.Left, cells, resolveColumn, searchColumns, result);
                    CollectMatch(bin.Right, cells, resolveColumn, searchColumns, result);
                    break;

                case CondNode cond:
                    CollectMatchCondition(cond, cells, resolveColumn, searchColumns, result);
                    break;
            }
        }

        private static void CollectMatchCondition(CondNode cond, IList<string> cells, Func<string, int> resolveColumn,
            IList<int> searchColumns, HashSet<int> result)
        {
            if (cond.IsLineFilter) return;      // @line 比的是行号，落不到单元格上

            if (string.IsNullOrEmpty(cond.CompareOp))
            {
                FuzzyCollect(cond.Value, cells, searchColumns, result);
                return;
            }

            if (!cond.Resolved)
            {
                cond.Resolved = true;
                if (!string.IsNullOrEmpty(cond.ColumnName)) cond.ColumnIndex = resolveColumn(cond.ColumnName);
            }

            if (string.IsNullOrEmpty(cond.ColumnName))
            {
                FuzzyCollect(cond.Value, cells, searchColumns, result);
                return;
            }

            // 有操作符时必须逐格验值，只按列名整列标色会把不匹配的行也点亮
            if (cond.ColumnIndex >= 0 && cond.ColumnIndex < cells.Count
                && CompareValue(cells[cond.ColumnIndex], cond.Value, cond.CompareOp))
                result.Add(cond.ColumnIndex);
        }

        private static void FuzzyCollect(string value, IList<string> cells, IList<int> searchColumns, HashSet<int> result)
        {
            for (int i = 0; i < searchColumns.Count; i++)
            {
                int col = searchColumns[i];
                if (col < cells.Count && cells[col].IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0)
                    result.Add(col);
            }
        }

        private static void Collect(Node node, Func<string, bool> columnExists, List<string> missing)
        {
            switch (node)
            {
                case BinNode bin:
                    Collect(bin.Left, columnExists, missing);
                    Collect(bin.Right, columnExists, missing);
                    break;
                case CondNode cond when !string.IsNullOrEmpty(cond.ColumnName) && !columnExists(cond.ColumnName):
                    missing.Add(cond.ColumnName!);
                    break;
            }
        }

        private static bool Evaluate(Node node, IList<string> cells, int? lineNumber,
            Func<string, int> resolveColumn, IList<int> searchColumns)
        {
            switch (node)
            {
                case BinNode bin:
                    bool left = Evaluate(bin.Left, cells, lineNumber, resolveColumn, searchColumns);
                    if (bin.Op == "or" && left) return true;    // 短路，和 WinForms 一致
                    if (bin.Op == "and" && !left) return false;
                    return Evaluate(bin.Right, cells, lineNumber, resolveColumn, searchColumns);

                case CondNode cond:
                    return EvaluateCondition(cond, cells, lineNumber, resolveColumn, searchColumns);
            }
            return true;
        }

        private static bool EvaluateCondition(CondNode cond, IList<string> cells, int? lineNumber,
            Func<string, int> resolveColumn, IList<int> searchColumns)
        {
            if (cond.IsLineFilter)
            {
                // 占位行没有行号，不参与 @line 匹配（口径同行号区）
                return lineNumber.HasValue
                    && CompareValue(lineNumber.Value.ToString(CultureInfo.CurrentCulture), cond.Value, cond.CompareOp);
            }

            if (string.IsNullOrEmpty(cond.CompareOp)) return FuzzyAny(cond.Value, cells, searchColumns);

            if (!cond.Resolved)
            {
                cond.Resolved = true;
                if (!string.IsNullOrEmpty(cond.ColumnName)) cond.ColumnIndex = resolveColumn(cond.ColumnName);
            }

            if (string.IsNullOrEmpty(cond.ColumnName)) return FuzzyAny(cond.Value, cells, searchColumns);
            if (cond.ColumnIndex < 0 || cond.ColumnIndex >= cells.Count) return false;
            return CompareValue(cells[cond.ColumnIndex], cond.Value, cond.CompareOp);
        }

        private static bool FuzzyAny(string value, IList<string> cells, IList<int> searchColumns)
        {
            for (int i = 0; i < searchColumns.Count; i++)
            {
                int col = searchColumns[i];
                if (col < cells.Count && cells[col].IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static Node Compile(string expr)
        {
            while (expr.Length > 1 && expr[0] == '(' && expr[expr.Length - 1] == ')' && IsBalanced(expr))
                expr = expr.Substring(1, expr.Length - 2).Trim();

            int parenDepth = 0, orPos = -1, andPos = -1;
            for (int i = 0; i < expr.Length; i++)
            {
                if (expr[i] == '(') { parenDepth++; continue; }
                if (expr[i] == ')') { parenDepth--; continue; }
                if (parenDepth != 0) continue;

                if (MatchesWord(expr, i, "or"))
                {
                    orPos = i;
                    break;                      // or 优先级最低，先按它切
                }
                if (andPos < 0 && MatchesWord(expr, i, "and"))
                {
                    andPos = i;
                    i += 2;
                }
            }

            if (orPos >= 0)
                return new BinNode { Op = "or", Left = Compile(Cut(expr, 0, orPos)), Right = Compile(Cut(expr, orPos + 2, expr.Length)) };
            if (andPos >= 0)
                return new BinNode { Op = "and", Left = Compile(Cut(expr, 0, andPos)), Right = Compile(Cut(expr, andPos + 3, expr.Length)) };

            return CompileCondition(expr);
        }

        private static string Cut(string expr, int from, int to)
            => expr.Substring(from, Math.Max(0, to - from)).Trim();

        /// <summary>关键词两侧不能贴着字母数字，避免把 "color=red" 里的 or 当连接词。</summary>
        private static bool MatchesWord(string s, int i, string word)
        {
            if (i + word.Length > s.Length) return false;
            for (int k = 0; k < word.Length; k++)
                if (char.ToLowerInvariant(s[i + k]) != word[k]) return false;
            if (i > 0 && char.IsLetterOrDigit(s[i - 1])) return false;
            int after = i + word.Length;
            return after >= s.Length || !char.IsLetterOrDigit(s[after]);
        }

        private static CondNode CompileCondition(string condition)
        {
            condition = condition.Trim();
            string op = "";
            int opPos = -1;
            int opLen = 0;

            int likeIdx = condition.IndexOf(" like ", StringComparison.OrdinalIgnoreCase);
            if (likeIdx >= 0)
            {
                op = "like";
                opPos = likeIdx;
                opLen = " like ".Length;
            }
            else
            {
                // 先长后短，免得 >= 被 > 抢走
                foreach (string candidate in new[] { ">=", "<=", "!=", "<>", ">", "<", "=" })
                {
                    int idx = FindOperator(condition, candidate);
                    if (idx < 0) continue;
                    op = candidate;
                    opPos = idx;
                    opLen = candidate.Length;
                    break;
                }
            }

            if (opPos < 0) return new CondNode { CompareOp = "", Value = condition };

            string columnName = condition.Substring(0, opPos).Trim();
            string value = condition.Substring(opPos + opLen).Trim();
            if ((value.Length >= 2 && value[0] == '\'' && value[value.Length - 1] == '\'')
                || (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"'))
                value = value.Substring(1, value.Length - 2);

            bool isLineFilter = op != "like" && columnName.Equals("@line", StringComparison.OrdinalIgnoreCase);
            return new CondNode
            {
                // 只有像标识符（首字符是字母）的才当列名，否则退回全列模糊
                ColumnName = !isLineFilter && columnName.Length > 0 && char.IsLetter(columnName[0]) ? columnName : null,
                CompareOp = op,
                Value = value,
                IsLineFilter = isLineFilter
            };
        }

        /// <summary>单字符比较符后面紧跟 = 时属于双字符符，跳过这个位置继续找。</summary>
        private static int FindOperator(string s, string op)
        {
            int idx = s.IndexOf(op, StringComparison.Ordinal);
            while (idx >= 0)
            {
                int next = idx + op.Length;
                if (op.Length == 1 && next < s.Length && s[next] == '='
                    && (op[0] == '>' || op[0] == '<' || op[0] == '!'))
                {
                    idx = s.IndexOf(op, next + 1, StringComparison.Ordinal);
                    continue;
                }
                return idx;
            }
            return -1;
        }

        private static bool IsBalanced(string s)
        {
            int d = 0;
            foreach (char c in s)
            {
                if (c == '(') d++;
                else if (c == ')') d--;
                if (d < 0) return false;
            }
            return d == 0;
        }

        /// <summary>两边都能转成数字就按数值比，否则按文本比；like 支持 * 和 % 通配。</summary>
        private static bool CompareValue(string cellValue, string filterValue, string op)
        {
            bool numeric = false;
            double cellNum = 0, filterNum = 0;
            if (op != "like"
                && double.TryParse(cellValue, NumberStyles.Any, CultureInfo.InvariantCulture, out cellNum)
                && double.TryParse(filterValue, NumberStyles.Any, CultureInfo.InvariantCulture, out filterNum))
                numeric = true;

            switch (op.ToLowerInvariant())
            {
                case "like":
                    // 通配只认 *：Regex.Escape 不会给 % 加转义，下面那条 % 替换永远不命中，
                    // 和 WinForms 现网行为一致（帮助文案里也只写了 *），先保持口径不动。
                    if (filterValue.IndexOf('*') >= 0 || filterValue.IndexOf('%') >= 0)
                    {
                        string pattern = Regex.Escape(filterValue).Replace("\\*", ".*").Replace("\\%", ".*");
                        return Regex.IsMatch(cellValue, "^" + pattern + "$", RegexOptions.IgnoreCase);
                    }
                    return cellValue.IndexOf(filterValue, StringComparison.OrdinalIgnoreCase) >= 0;
                case "=":
                    return numeric ? Math.Abs(cellNum - filterNum) < 0.000001
                                   : cellValue.Equals(filterValue, StringComparison.OrdinalIgnoreCase);
                case "!=":
                case "<>":
                    return numeric ? Math.Abs(cellNum - filterNum) >= 0.000001
                                   : !cellValue.Equals(filterValue, StringComparison.OrdinalIgnoreCase);
                case ">":
                    return numeric ? cellNum > filterNum
                                   : string.Compare(cellValue, filterValue, StringComparison.OrdinalIgnoreCase) > 0;
                case ">=":
                    return numeric ? cellNum >= filterNum
                                   : string.Compare(cellValue, filterValue, StringComparison.OrdinalIgnoreCase) >= 0;
                case "<":
                    return numeric ? cellNum < filterNum
                                   : string.Compare(cellValue, filterValue, StringComparison.OrdinalIgnoreCase) < 0;
                case "<=":
                    return numeric ? cellNum <= filterNum
                                   : string.Compare(cellValue, filterValue, StringComparison.OrdinalIgnoreCase) <= 0;
                default:
                    return cellValue.IndexOf(filterValue, StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }
    }
}
