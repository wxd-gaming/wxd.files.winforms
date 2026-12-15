using System;
using System.Collections.Generic;
using wxd.files.winforms;

namespace wxd.files.winforms.RegressionTests
{
    /// <summary>高级过滤表达式引擎的离线回归（WinForms 与 WPF 共用同一份实现）。</summary>
    internal static partial class Program
    {
        private static readonly string[] FilterCols = { "id", "name", "quality", "level", "color" };
        private static readonly List<int> FilterAllCols = new() { 0, 1, 2, 3, 4 };

        private static void RunTableFilterTests()
        {
            Console.WriteLine("--- 高级过滤表达式 ---");
            Run("过滤 单条件数值比较", Test_FilterNumericCompare);
            Run("过滤 and 组合", Test_FilterAnd);
            Run("过滤 or 与括号优先级", Test_FilterOrAndParentheses);
            Run("过滤 like 通配与子串", Test_FilterLike);
            Run("过滤 无操作符走全列模糊", Test_FilterFuzzyAllColumns);
            Run("过滤 @line 虚拟列", Test_FilterLineColumn);
            Run("过滤 引号值与不等号", Test_FilterQuotedValueAndNe);
            Run("过滤 列名不存在可检出", Test_FilterUnknownColumn);
            Run("过滤 关键词不误切列名", Test_FilterKeywordBoundary);
            Run("过滤 空表达式视为不过滤", Test_FilterEmpty);
            Run("过滤 隐藏列不参与全列模糊", Test_FilterSkipsHiddenColumns);
            Run("命中列 指定列逐格验值", Test_MatchColsByColumn);
            Run("命中列 and/or 两侧都收", Test_MatchColsBothSides);
            Run("命中列 全列模糊按含词列", Test_MatchColsFuzzy);
            Run("命中列 隐藏列不标色", Test_MatchColsHiddenColumns);
            Run("命中列 @line 不落单元格", Test_MatchColsLineFilter);
            Run("匹配单元格 两份字典合并", Test_MatchCellsMerge);
        }

        private static bool Match(string expr, List<string> cells, int? line = null)
        {
            var parsed = TableFilterExpression.Parse(expr);
            Assert(parsed != null, "表达式解析为空: " + expr);
            return parsed!.Matches(cells, line, ResolveFilterColumn, FilterAllCols);
        }

        private static int ResolveFilterColumn(string name)
        {
            for (int i = 0; i < FilterCols.Length; i++)
                if (string.Equals(FilterCols[i], name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        private static List<string> Row(string id, string name, string quality, string level, string color)
            => new() { id, name, quality, level, color };

        private static void Test_FilterNumericCompare()
        {
            var row = Row("1001", "强化礼包", "6", "45", "blue");
            Assert(Match("level>=30", row), "45 应满足 level>=30");
            Assert(!Match("level>45", row), "45 不应满足 level>45");
            Assert(Match("level>45", Row("1", "x", "1", "45.5", "a")), "45.5 应满足 level>45");
            Assert(Match("quality=6", row), "quality 应等于 6");
            Assert(Match("quality=06", row), "06 与 6 数值相等");
            Assert(!Match("quality=7", row), "quality 不应等于 7");
        }

        private static void Test_FilterAnd()
        {
            var row = Row("1001", "强化礼包", "6", "45", "blue");
            Assert(Match("quality=6 and name like 强化", row), "两个条件都命中");
            Assert(!Match("quality=6 and name=高级礼包", row), "第二个条件不命中");
            Assert(!Match("quality=5 and name like 强化", row), "第一个条件不命中即短路");
        }

        private static void Test_FilterOrAndParentheses()
        {
            var row = Row("1001", "强化礼包", "6", "45", "blue");
            Assert(Match("quality=1 or quality=6", row), "or 命中后者");
            Assert(!Match("quality=1 or quality=2", row), "or 两边都不命中");
            Assert(Match("(id=1001 or id=9) and color=blue", row), "括号内先算 or 再 and");
            Assert(!Match("(id=1002 or id=9) and color=blue", row), "括号整体不成立");
            Assert(Match("id=1001 and (color=red or color=blue)", row), "and 右侧括号命中");
            // or 优先级最低：a and b or c 等价于 (a and b) or c
            Assert(Match("quality=9 and level=1 or color=blue", row), "and 应比 or 先结合");
        }

        private static void Test_FilterLike()
        {
            var row = Row("1001", "强化礼包", "6", "45", "blue");
            Assert(Match("name like 强化", row), "like 无通配按子串");
            Assert(Match("name like 强化*", row), "like 星号后缀通配");
            Assert(Match("name like *礼包", row), "like 星号前缀通配");
            Assert(Match("name like *化礼*", row), "like 两头通配");
            Assert(!Match("name like 高级*", row), "like 前缀不匹配");
            Assert(!Match("name like 礼包*", row), "like 带通配是整体匹配，不等同子串包含");
            Assert(Match("color like BLUE", row), "like 忽略大小写");
        }

        private static void Test_FilterFuzzyAllColumns()
        {
            var row = Row("1001", "强化礼包", "6", "45", "blue");
            Assert(Match("强化", row), "裸词应命中任一可见列");
            Assert(Match("45", row), "数字裸词按子串命中");
            Assert(!Match("不存在", row), "无命中应过滤掉");
            // 带操作符但没写列名：WinForms 实际是按子串扫全列（提示语里的“任意列大于”并未如此实现）
            Assert(Match(">100", row), "无列名时按子串扫全列");
            Assert(!Match("=9999", row), "无列名时不匹配应过滤掉");
        }

        private static void Test_FilterLineColumn()
        {
            var row = Row("1001", "强化礼包", "6", "45", "blue");
            Assert(Match("@line>=100 and @line<200", row, 128), "行号落在区间内");
            Assert(!Match("@line>=100 and @line<200", row, 250), "行号超出区间");
            Assert(Match("@line=7", row, 7), "行号等值");
            Assert(Match("@line!=7", row, 8), "行号不等");
            Assert(!Match("@line!=7", row, null), "占位行没有行号，不参与 @line 匹配");
            Assert(Match("@line>50 and name like 强化", row, 128), "行号与内容组合");
        }

        private static void Test_FilterQuotedValueAndNe()
        {
            var row = Row("1001", "强化礼包", "6", "45", "blue");
            Assert(Match("name = '强化礼包'", row), "单引号值应去引号后比较");
            Assert(Match("name = \"强化礼包\"", row), "双引号值应去引号后比较");
            Assert(Match("color!=red", row), "= 不应抢在 != 前面解析");
            Assert(Match("color<>red", row), "<> 等价于 !=");
            Assert(!Match("color<>blue", row), "相等时 <> 不成立");
            Assert(Match("name>=a", row), "非数值走文本比较");
        }

        private static void Test_FilterUnknownColumn()
        {
            var expr = TableFilterExpression.Parse("quality=6 and hp>10");
            Assert(expr != null, "表达式解析为空");
            var missing = expr!.CollectUnknownColumns(name => ResolveFilterColumn(name) >= 0);
            AssertSeq(new[] { "hp" }, missing, "只应报出未知列 hp");

            var ok = TableFilterExpression.Parse("quality=6 and level>10");
            Assert(ok!.CollectUnknownColumns(name => ResolveFilterColumn(name) >= 0).Count == 0, "已知列不应报错");

            var lineOnly = TableFilterExpression.Parse("@line>=10");
            Assert(lineOnly!.CollectUnknownColumns(name => ResolveFilterColumn(name) >= 0).Count == 0, "@line 是虚拟列不该算未知");
        }

        private static void Test_FilterKeywordBoundary()
        {
            var row = Row("1001", "word", "6", "45", "blue");
            // color / word / order 里都含 or 或 and，不能被当连接词切开
            Assert(Match("color=blue", Row("1", "x", "1", "1", "blue")), "color 含 or 仍应整体当列名");
            Assert(Match("name=word", row), "值里的 or 不应被切");
            Assert(!Match("name=word and color=red", row), "and 仍应正常切分");
        }

        private static void Test_FilterEmpty()
        {
            Assert(TableFilterExpression.Parse("") == null, "空串应返回 null");
            Assert(TableFilterExpression.Parse("   ") == null, "空白应返回 null");
            Assert(TableFilterExpression.Parse(null) == null, "null 应返回 null");
        }

        private static void Test_FilterSkipsHiddenColumns()
        {
            var parsed = TableFilterExpression.Parse("礼包");
            var row = Row("1001", "强化礼包", "6", "45", "blue");
            // 只留 id/quality 两列可见时，写在隐藏列里的关键词不应命中
            Assert(!parsed!.Matches(row, null, ResolveFilterColumn, new List<int> { 0, 2 }), "隐藏列不参与全列模糊");
            Assert(parsed.Matches(row, null, ResolveFilterColumn, new List<int> { 0, 1, 2 }), "列可见时应命中");
        }

        // ==================== 过滤命中单元格收集 ====================

        /// <summary>按列号升序返回命中的原始列，方便断言。</summary>
        private static List<int> Hits(string expr, List<string> cells, IList<int>? cols = null)
        {
            var parsed = TableFilterExpression.Parse(expr);
            Assert(parsed != null, "表达式解析为空: " + expr);
            var set = new HashSet<int>();
            parsed!.CollectMatchCols(cells, ResolveFilterColumn, cols ?? FilterAllCols, set);
            var list = new List<int>(set);
            list.Sort();
            return list;
        }

        private static void Test_MatchColsByColumn()
        {
            var row = Row("1001", "强化礼包", "6", "45", "blue");
            AssertEq("[2]", Fmt(Hits("quality=6", row)), "命中的那一列要标色");
            AssertEq("[]", Fmt(Hits("quality=7", row)), "同列不匹配就一格都不标");
            AssertEq("[3]", Fmt(Hits("level>40", row)), "数值比较按该列取值判断");
            AssertEq("[]", Fmt(Hits("name=礼包", row)), "等号是整串比较，不是包含");
        }

        private static void Test_MatchColsBothSides()
        {
            var row = Row("1001", "强化礼包", "6", "45", "blue");
            AssertEq("[2,3]", Fmt(Hits("quality=6 and level>=30", row)), "and 两侧命中都要标");
            AssertEq("[1,4]", Fmt(Hits("name like 强化 or color=blue", row)), "or 命中分支都要标");
            AssertEq("[1]", Fmt(Hits("quality=7 and name like 强化", row)), "整行不匹配时只标真正满足的条件列");
        }

        private static void Test_MatchColsFuzzy()
        {
            var row = Row("1001", "强化礼包", "6", "45", "blue");
            AssertEq("[1]", Fmt(Hits("强化", row)), "无操作符时标包含该词的列");
            AssertEq("[3]", Fmt(Hits("45", row)), "只标真正含词的列");
            AssertEq("[0,1]", Fmt(Hits("1001", Row("1001", "礼包1001", "6", "45", "blue"))), "多列含词时都标");
            AssertEq("[0,1,2,3,4]", Fmt(Hits("1", Row("1001", "1包", "1", "41", "b1ue"))), "全列含词时全标");
        }

        private static void Test_MatchColsHiddenColumns()
        {
            var row = Row("1001", "强化礼包", "6", "45", "blue");
            // name 被隐藏后，全列模糊不再扫它
            AssertEq("[]", Fmt(Hits("强化", row, new List<int> { 0, 2 })), "隐藏列不标色");
            AssertEq("[2]", Fmt(Hits("quality=6", row, new List<int> { 0, 2 })), "指定列不受可见性影响");
        }

        private static void Test_MatchColsLineFilter()
        {
            var row = Row("1001", "强化礼包", "6", "45", "blue");
            AssertEq("[]", Fmt(Hits("@line>=10", row)), "@line 比的是行号，落不到单元格");
            AssertEq("[0]", Fmt(Hits("@line like 1001", row)), "@line 配 like 退化成全列模糊");
        }

        private static void Test_MatchCellsMerge()
        {
            var a = new Dictionary<int, HashSet<int>> { [3] = new() { 1, 2 } };
            var b = new Dictionary<int, HashSet<int>> { [3] = new() { 2, 5 }, [7] = new() { 0 } };
            var a2 = new Dictionary<int, HashSet<int>> { [3] = new() { 1, 2 } };
            var merged = TableIndexMapper.Merge(a, b);
            AssertEq("[1,2,5]", Fmt(new List<int>(merged[3])), "同行取并集");
            Assert(merged.ContainsKey(7), "另一行的集合要保留");
            AssertEq("[0]", Fmt(new List<int>(merged[7])), "别把两行的列混在一起");
            AssertEq("[2,5]", Fmt(new List<int>(TableIndexMapper.Merge(new(), b)[3])), "第一份为空直接返回第二份");
            AssertEq("[0]", Fmt(new List<int>(TableIndexMapper.Merge(new(), b)[7])), "另一行原样带过来");
            AssertEq("[1,2]", Fmt(new List<int>(a[3])), "合并不能改到入参的集合");
            AssertEq("[1,2]", Fmt(new List<int>(TableIndexMapper.Merge(a2, new())[3])), "第二份为空也不能污染第一份");
            AssertEq("[1,2]", Fmt(new List<int>(TableIndexMapper.Merge(a, new())[3])), "第二份为空直接返回第一份");
        }

        private static string Fmt(List<int> cols) => "[" + string.Join(",", cols) + "]";
    }
}
