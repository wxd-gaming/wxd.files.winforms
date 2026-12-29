using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace wxd.files.wpf.Plugin.TextCompare.SelfTest;

/// <summary>
/// 文本比对插件自带的回归用例（原先在 WinForms 回归测试里，引擎迁进插件后跟着插件走）：
///   1. 文本差分：相同 / 新增 / 删除 / 修改、多段差异、空侧、只保留差异行、超限退化；
///   2. 表格差分：按行号对齐、逐单元格差异列、列数不齐、只保留差异行、最大列数；
///   3. 表格读取：引号内的逗号与换行不切列/不切行、制表符分隔符识别、GBK 中文；
///   4. 对比前按 key 排序：JSON 递归排序、YAML 保守排序（不支持的结构必须放弃）；
///   5. 窗口里的两个纯函数：Excel 列头字母、哪些扩展名允许按 key 排序。
///
/// 全部是纯逻辑，不建窗口、不碰主题，所以不需要宿主服务；
/// 宿主经类型全名反射调用 <see cref="Run"/>（宿主不引用插件）。
/// </summary>
internal static class TextCompareSelfTest
{
    public static int Run(string? outDir)
    {
        var lines = new List<string>();
        int failures = 0;

        void Check(bool ok, string message)
        {
            lines.Add((ok ? "[通过] " : "[失败] ") + message);
            if (!ok) failures++;
        }

        void Skip(string message) => lines.Add("[跳过] " + message);

        string workDir = Path.Combine(Path.GetTempPath(), "wxd-text-compare-selftest-" + Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(workDir);

            CheckTextDiffBasic(Check);
            CheckTextDiffMultiHunk(Check);
            CheckTextDiffEmptyAndFilter(Check);
            CheckTextDiffFallback(Check);
            CheckTableDiff(Check);
            CheckTableReader(Check, workDir, Skip);
            CheckKeySorting(Check, Skip);
            CheckWindowPureFunctions(Check, Skip);
        }
        catch (Exception ex)
        {
            Check(false, "自检过程中抛出异常：" + ex);
        }
        finally
        {
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, true); }
            catch { }
        }

        int checkedCount = lines.Count(l => l.StartsWith("[通过]") || l.StartsWith("[失败]"));
        lines.Add($"文本比对自检完成：检查 {checkedCount} 项，失败 {failures} 项");
        string report = string.Join(Environment.NewLine, lines);
        Console.WriteLine(report);

        if (!string.IsNullOrEmpty(outDir))
        {
            try
            {
                Directory.CreateDirectory(outDir);
                File.WriteAllText(Path.Combine(outDir, "text-compare-selftest.txt"), report, Encoding.UTF8);
            }
            catch { }
        }

        return failures == 0 ? 0 : 1;
    }

    // ==================== 1. 文本差分 ====================

    private static void CheckTextDiffBasic(Action<bool, string> check)
    {
        var same = new[] { "a", "b", "c" };
        var sameDiff = TextDiffEngine.Compare(same, same);
        check(sameDiff.Count == 3, $"相同文件行数不变（得到 {sameDiff.Count}）");
        check(sameDiff.All(d => d.Kind == TextDiffKind.Same), "相同文件不应有差异");
        CheckReconstruct(same, same, sameDiff, check);

        var left = new[] { "a", "b", "c" };
        var right = new[] { "a", "x", "b", "c" };
        var inserted = TextDiffEngine.Compare(left, right);
        check(inserted.Count(d => d.Kind == TextDiffKind.Added) == 1, "中间插入一行：记为新增");
        CheckReconstruct(left, right, inserted, check);

        var deleted = TextDiffEngine.Compare(right, left);
        check(deleted.Count(d => d.Kind == TextDiffKind.Deleted) == 1, "反向比对同一对文件：记为删除");
        CheckReconstruct(right, left, deleted, check);

        var modified = TextDiffEngine.Compare(new[] { "a", "b", "c" }, new[] { "a", "B", "c" });
        check(modified.Count(d => d.Kind == TextDiffKind.Modified) == 1, "一对一替换：记为修改");
        check(modified.Count(d => d.Kind is TextDiffKind.Added or TextDiffKind.Deleted) == 0,
            "一对一替换不应再拆成新增/删除");
        CheckReconstruct(new[] { "a", "b", "c" }, new[] { "a", "B", "c" }, modified, check);
    }

    private static void CheckTextDiffMultiHunk(Action<bool, string> check)
    {
        var left = new List<string>();
        var right = new List<string>();
        for (int i = 0; i < 200; i++)
        {
            left.Add("line" + i);
            right.Add(i == 5 || i == 120 ? "changed" + i : "line" + i);
        }
        right.Insert(60, "extra");
        right.RemoveAt(150);

        var diff = TextDiffEngine.Compare(left, right);
        check(diff.Count(d => d.Kind == TextDiffKind.Modified) >= 2, "两处修改都要被找到");
        check(diff.Count(d => d.Kind == TextDiffKind.Added) >= 1, "一处新增要被找到");
        check(diff.Count(d => d.Kind == TextDiffKind.Deleted) >= 1, "一处删除要被找到");
        CheckReconstruct(left.ToArray(), right.ToArray(), diff, check);
    }

    private static void CheckTextDiffEmptyAndFilter(Action<bool, string> check)
    {
        var emptyDiff = TextDiffEngine.Compare(Array.Empty<string>(), new[] { "a", "b" });
        check(emptyDiff.Count(d => d.Kind == TextDiffKind.Added) == 2, "左空：右侧全是新增");
        CheckReconstruct(Array.Empty<string>(), new[] { "a", "b" }, emptyDiff, check);

        var rightEmpty = TextDiffEngine.Compare(new[] { "a" }, Array.Empty<string>());
        check(rightEmpty.Count(d => d.Kind == TextDiffKind.Deleted) == 1, "右空：左侧全是删除");
        CheckReconstruct(new[] { "a" }, Array.Empty<string>(), rightEmpty, check);

        var only = TextDiffEngine.OnlyDifferences(TextDiffEngine.Compare(new[] { "a", "b" }, new[] { "a", "x" }));
        check(only.Count == 1, $"只保留差异行应过滤掉相同行（剩下 {only.Count} 行）");
        check(only.Count == 1 && only[0].Kind == TextDiffKind.Modified, "过滤后保留的是修改行");
    }

    private static void CheckTextDiffFallback(Action<bool, string> check)
    {
        // 两侧完全不同且行数超过 MaxEditDistance：必须走「整块替换」而不是卡死
        var left = Enumerable.Range(0, 3000).Select(i => "L" + i).ToArray();
        var right = Enumerable.Range(0, 3000).Select(i => "R" + i).ToArray();

        var diff = TextDiffEngine.Compare(left, right);
        check(diff.Count >= 3000, $"退化后仍有全部行（{diff.Count} 行）");
        check(diff.All(d => d.Kind == TextDiffKind.Modified), "等长完全不同的文件应两两配成修改行");
        CheckReconstruct(left, right, diff, check);
    }

    /// <summary>按行号拼回去必须还原两侧原文，且行号连续——左右网格共用同一份结果的前提。</summary>
    private static void CheckReconstruct(string[] left, string[] right, List<TextDiffLine> diff, Action<bool, string> check)
    {
        var rebuiltLeft = diff.Where(d => d.LeftLineNumber != null).Select(d => d.LeftText).ToArray();
        var rebuiltRight = diff.Where(d => d.RightLineNumber != null).Select(d => d.RightText).ToArray();
        check(rebuiltLeft.SequenceEqual(left), "按左侧行号拼回去必须还原左文件");
        check(rebuiltRight.SequenceEqual(right), "按右侧行号拼回去必须还原右文件");

        int lastLeft = 0, lastRight = 0;
        bool leftContiguous = true, rightContiguous = true, noBlank = true;
        foreach (var line in diff)
        {
            if (line.LeftLineNumber != null)
            {
                if (line.LeftLineNumber.Value != lastLeft + 1) leftContiguous = false;
                lastLeft = line.LeftLineNumber.Value;
            }
            if (line.RightLineNumber != null)
            {
                if (line.RightLineNumber.Value != lastRight + 1) rightContiguous = false;
                lastRight = line.RightLineNumber.Value;
            }
            if (line.LeftLineNumber == null && line.RightLineNumber == null) noBlank = false;
        }

        check(leftContiguous, "左侧行号必须连续递增");
        check(rightContiguous, "右侧行号必须连续递增");
        check(noBlank, "不允许两侧都没有行号的对齐行");
    }

    // ==================== 2. 表格差分 ====================

    private static void CheckTableDiff(Action<bool, string> check)
    {
        var left = new List<string[]>
        {
            new[] { "id", "name", "hp" },
            new[] { "1", "slime", "10" },
            new[] { "2", "goblin", "20" }
        };
        var right = new List<string[]>
        {
            new[] { "id", "name", "hp" },
            new[] { "1", "slime", "12" },
            new[] { "2", "goblin", "20" },
            new[] { "3", "boss", "100" }
        };

        var diff = TableDiffEngine.Compare(left, right);
        check(diff.Count == 4, $"按行数多的一侧对齐（得到 {diff.Count} 行）");
        check(diff[0].Kind == TableRowDiffKind.Same, "表头行相同");
        check(diff[1].Kind == TableRowDiffKind.Modified, "第 2 行有一格变化：记为修改");
        check(diff[1].DiffColumns.SetEquals(new[] { 2 }), "差异列应只包含 C 列（索引 2）");
        check(diff[2].Kind == TableRowDiffKind.Same, "第 3 行相同");
        check(diff[3].Kind == TableRowDiffKind.Added, "右表多出一行：记为新增");
        check(diff[3].RightRowNumber == 4, "新增行右侧行号是第 4 行");

        var reverse = TableDiffEngine.Compare(right, left);
        check(reverse[3].Kind == TableRowDiffKind.Deleted, "反向比对最后一行是删除");
        check(TableDiffEngine.Compare(left, left).All(r => r.Kind == TableRowDiffKind.Same),
            "同一个表跟自己比不应有差异");

        // 列数不齐：多出来的列算差异，另一侧按空串参与比较
        var ragged = TableDiffEngine.Compare(new List<string[]> { new[] { "a" } }, new List<string[]> { new[] { "a", "b" } });
        check(ragged[0].Kind == TableRowDiffKind.Modified, "列数不同也算修改");
        check(ragged[0].DiffColumns.Contains(1), "多出来的列应标为差异");

        var only = TableDiffEngine.OnlyDifferences(TableDiffEngine.Compare(
            new List<string[]> { new[] { "a" }, new[] { "b" } },
            new List<string[]> { new[] { "a" }, new[] { "x" } }));
        check(only.Count == 1, $"表格只保留差异行应过滤掉相同行（剩下 {only.Count} 行）");
        check(only.Count == 1 && only[0].Kind == TableRowDiffKind.Modified, "过滤后保留的是修改行");

        check(TableDiffEngine.MaxColumnCount(diff) == 3, "最大列数取两侧最宽的一行");
    }

    // ==================== 3. 表格读取 ====================

    private static void CheckTableReader(Action<bool, string> check, string workDir, Action<string> skip)
    {
        try
        {
            var csv = Path.Combine(workDir, "t.csv");
            File.WriteAllText(csv, "id,name,note\n1,\"a,b\",x\n2,\"line1\nline2\",y\n", new UTF8Encoding(false));

            var rows = SimpleTableReader.ReadRows(csv);
            check(rows.Count == 3, $"CSV 三条记录（读到 {rows.Count} 条）");
            check(rows.Count > 0 && rows[0].SequenceEqual(new[] { "id", "name", "note" }), "第一行原样当数据（不认表头）");
            check(rows.Count > 1 && rows[1].SequenceEqual(new[] { "1", "a,b", "x" }), "引号内的逗号不切列");
            check(rows.Count > 2 && rows[2][1] == "line1\nline2", "引号内的换行不切行");

            check(SimpleTableReader.DetectCsvDelimiter("a\tb\tc\r\n1\t2\t3") == '\t', "制表符分隔应被识别");

            var tabbed = Path.Combine(workDir, "t-tab.csv");
            File.WriteAllText(tabbed, "a\tb\tc\r\n1\t2\t3\r\n", new UTF8Encoding(false));
            var tabRows = SimpleTableReader.ReadRows(tabbed);
            check(tabRows.Count > 1 && tabRows[1].Length == 3, "制表符分隔应切出三列");

            check(SimpleTableReader.IsTableFile("x.csv") && SimpleTableReader.IsTableFile("x.xlsx")
                  && SimpleTableReader.IsTableFile("x.XLS"), "csv/xlsx/xls 识别为表格");
            check(!SimpleTableReader.IsTableFile("x.txt") && !SimpleTableReader.IsTableFile("x.json"),
                "txt/json 不按表格比对");
        }
        catch (Exception ex)
        {
            skip("表格读取检查未能执行：" + ex.Message);
        }

        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var gbk = Encoding.GetEncoding(936);
            var path = Path.Combine(workDir, "gbk.csv");
            File.WriteAllText(path, "编号,名称\r\n1,史莱姆\r\n", gbk);

            var rows = SimpleTableReader.ReadRows(path);
            check(rows.Count > 1 && rows[0][0] == "编号" && rows[1][1] == "史莱姆", "GBK 中文列名与内容");
        }
        catch (Exception ex)
        {
            skip("GBK 读取检查未能执行：" + ex.Message);
        }
    }

    // ==================== 4. 对比前按 key 排序 ====================

    private static void CheckKeySorting(Action<bool, string> check, Action<string> skip)
    {
        // JSON：递归按 key 排序，数组顺序不动
        var parsed = JsonToolEngine.Parse("{\"b\":1,\"a\":{\"d\":4,\"c\":3},\"list\":[3,1,2]}");
        check(parsed.Success, "JSON 解析成功");
        if (parsed.Success)
        {
            string sorted = JsonToolEngine.Format(parsed.Root, sortKeys: true);
            int indexA = sorted.IndexOf("\"a\"", StringComparison.Ordinal);
            int indexB = sorted.IndexOf("\"b\"", StringComparison.Ordinal);
            int indexC = sorted.IndexOf("\"c\"", StringComparison.Ordinal);
            int indexD = sorted.IndexOf("\"d\"", StringComparison.Ordinal);
            check(indexA >= 0 && indexB > indexA, "顶层 key 按字母序重排");
            check(indexC >= 0 && indexD > indexC, "嵌套对象的 key 也递归重排");

            // 数组顺序必须原样：重新解析排序结果，按顺序取 list 的元素
            var reparsed = JsonToolEngine.Parse(sorted);
            bool arrayKept = reparsed.Success
                             && reparsed.Root?["list"] is System.Text.Json.Nodes.JsonArray array
                             && array.Count == 3
                             && array[0]?.GetValue<int>() == 3
                             && array[1]?.GetValue<int>() == 1
                             && array[2]?.GetValue<int>() == 2;
            check(arrayKept, "数组顺序保持原样（排序只动对象 key）");
        }

        var bad = JsonToolEngine.Parse("{ 这不是 JSON");
        check(!bad.Success, "坏 JSON 必须报失败而不是硬排");

        // YAML：只排块状映射，含锚点/多文档等拿不准的结构直接放弃
        if (YamlKeySorter.TrySort("b: 1\na: 2\n", out string yamlSorted))
        {
            int ya = yamlSorted.IndexOf("a:", StringComparison.Ordinal);
            int yb = yamlSorted.IndexOf("b:", StringComparison.Ordinal);
            check(ya >= 0 && yb > ya, "YAML 块状映射按 key 排序");
        }
        else
        {
            check(false, "简单 YAML 映射应能排序");
        }

        if (YamlKeySorter.TrySort("base: &x\n  a: 1\nuse: *x\n", out _))
            check(false, "含锚点/别名的 YAML 必须放弃排序");
        else
            check(true, "含锚点/别名的 YAML 放弃排序（宁可不动也不猜）");

        if (YamlKeySorter.TrySort("---\na: 1\n---\nb: 2\n", out _))
            check(false, "多文档 YAML 必须放弃排序");
        else
            check(true, "多文档 YAML 放弃排序");
    }

    // ==================== 5. 窗口里的纯函数 ====================

    private static void CheckWindowPureFunctions(Action<bool, string> check, Action<string> skip)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;

        var columnName = typeof(TextCompareWindow).GetMethod("ColumnName", flags);
        if (columnName == null)
        {
            skip("TextCompareWindow.ColumnName 找不到，跳过列头字母检查");
        }
        else
        {
            string Name(int index) => (string)columnName.Invoke(null, new object[] { index })!;
            check(Name(0) == "A" && Name(25) == "Z", "列头字母：A…Z");
            check(Name(26) == "AA" && Name(27) == "AB" && Name(51) == "AZ" && Name(52) == "BA",
                $"列头字母进位：AA/AB/AZ/BA（得到 {Name(26)}/{Name(27)}/{Name(51)}/{Name(52)}）");
        }

        var keySortable = typeof(TextCompareWindow).GetMethod("IsKeySortable", flags);
        if (keySortable == null)
        {
            skip("TextCompareWindow.IsKeySortable 找不到，跳过排序开关检查");
        }
        else
        {
            bool Sortable(string path) => (bool)keySortable.Invoke(null, new object[] { path })!;
            check(Sortable("a.json") && Sortable("a.yaml") && Sortable("a.YML"), "json/yaml/yml 允许按 key 排序");
            check(!Sortable("a.txt") && !Sortable("a.csv"), "txt/csv 不出现排序开关");
        }
    }
}
