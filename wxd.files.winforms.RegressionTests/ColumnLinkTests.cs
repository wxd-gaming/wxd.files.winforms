using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using wxd.files.winforms;

namespace wxd.files.winforms.RegressionTests
{
    /// <summary>
    /// 列关联判定与提示内容的离线回归（WinForms 染色/Tips 与 WPF 染色/Tips 共用同一份实现）。
    /// </summary>
    internal static partial class Program
    {
        private static void RunColumnLinkTests()
        {
            Console.WriteLine("--- 列关联判定 ---");
            Run("关联计划 只收当前文件的配置", Test_LinkPlan);
            Run("关联判定 未配关联的列直接跳过", Test_LinkNotConfigured);
            Run("关联判定 命中与缺失", Test_LinkOkAndMissing);
            Run("关联判定 多段逐段校验", Test_LinkMultiSegment);
            Run("关联提示 无配置回落到列名行号", Test_LinkTipFallback);
            Run("关联提示 格式模式按切割成表", Test_LinkTipFormatOnly);
            Run("关联提示 未找到置顶并标注", Test_LinkTipWarning);
        }

        // ==================== 夹具 ====================

        private static ColumnLinkConfig Link(string sourceFile, int sourceCol, params FieldLinkConfig[] fields)
            => new()
            {
                SourceFile = sourceFile,
                SourceColumnIndex = sourceCol,
                FieldLinks = fields.ToList()
            };

        private static FieldLinkConfig Field(int fieldIndex, string targetFile, int targetCol)
            => new()
            {
                FieldIndex = fieldIndex,
                TargetFile = targetFile,
                TargetColumnIndex = targetCol
            };

        /// <summary>建一个最小关联场景：cfg_drop.items 的第 0 段引用 cfg_item.id。</summary>
        private static string MakeLinkRoot(out string sourcePath)
        {
            var root = NewTempDir();
            File.WriteAllText(Path.Combine(root, "cfg_item.csv"), "id,name\n1001,剑\n1002,盾\n");
            sourcePath = Path.Combine(root, "cfg_drop.csv");
            File.WriteAllText(sourcePath, "id,items\n1,1001|1002\n2,1001|9999\n");
            return root;
        }

        private static ColumnLinkConfig DropItemLink() => new()
        {
            SourceFile = "cfg_drop.csv",
            SourceColumnIndex = 1,
            ValueExtractionEnabled = true,
            ExtractSteps = new List<ExtractStep> { new() { Delimiter = "|", PartIndex = -1 } },
            FieldLinks = new List<FieldLinkConfig> { Field(0, "cfg_item.csv", 0) }
        };

        private static FileDataCache BuildCache(string root, string sourcePath, ColumnLinkConfig cfg)
        {
            var cache = new FileDataCache();
            var links = new List<ColumnLinkConfig> { cfg };
            // lookup 构建是异步的，回归里同步等完
            cache.BuildLinkLookupsAsync(root, links, sourcePath).GetAwaiter().GetResult();
            return cache;
        }

        // ==================== 用例 ====================

        private static void Test_LinkPlan()
        {
            var links = new List<ColumnLinkConfig>
            {
                Link("cfg_drop.csv", 1, Field(0, "cfg_item.csv", 0)),
                Link("other.csv", 0, Field(0, "cfg_item.csv", 0)),
                new() { SourceFile = "cfg_drop.csv", SourceColumnIndex = 3 },   // 没有 FieldLinks
            };
            var plan = ColumnLinkChecker.BuildPlan(links, "cfg_drop.csv", "cfg_drop.csv", 5);

            AssertEq(1, plan.Relevant.Count, "只应留下当前文件且有目标段的配置");
            Assert(plan.ColumnFlags.Length == 5 && plan.ColumnFlags[1], "第 1 列应标记为有关联");
            Assert(!plan.ColumnFlags[0] && !plan.ColumnFlags[3], "其余列不该标记");
            Assert(!ColumnLinkChecker.BuildPlan(null, "cfg_drop.csv", "cfg_drop.csv", 3).Any, "空配置不该有计划");
        }

        private static void Test_LinkNotConfigured()
        {
            var root = MakeLinkRoot(out var source);
            try
            {
                var cache = BuildCache(root, source, DropItemLink());
                var plan = ColumnLinkChecker.BuildPlan(new List<ColumnLinkConfig> { DropItemLink() },
                    "cfg_drop.csv", "cfg_drop.csv", 2);

                AssertEq(LinkCellState.NotConfigured,
                    ColumnLinkChecker.CheckCell(cache, plan, "cfg_drop.csv", 0, "1001"), "id 列没配关联");
                AssertEq(LinkCellState.NotConfigured,
                    ColumnLinkChecker.CheckCell(cache, plan, "cfg_drop.csv", 1, ""), "空单元格不判定");
                AssertEq(LinkCellState.NotConfigured,
                    ColumnLinkChecker.CheckCell(cache, new ColumnLinkPlan(), "cfg_drop.csv", 1, "1001"),
                    "没有计划时整列跳过");
            }
            finally { DeleteTempDir(root); }
        }

        private static void Test_LinkOkAndMissing()
        {
            var root = MakeLinkRoot(out var source);
            try
            {
                var cache = BuildCache(root, source, DropItemLink());
                var plan = ColumnLinkChecker.BuildPlan(new List<ColumnLinkConfig> { DropItemLink() },
                    "cfg_drop.csv", "cfg_drop.csv", 2);

                // 单步切割 = 按列拆，所以第 0 段是 1001/9999 这类值本身
                AssertEq(LinkCellState.Ok,
                    ColumnLinkChecker.CheckCell(cache, plan, "cfg_drop.csv", 1, "1001|3"), "第 0 段命中");
                AssertEq(LinkCellState.Missing,
                    ColumnLinkChecker.CheckCell(cache, plan, "cfg_drop.csv", 1, "9999|3"), "第 0 段查不到就染红");
                Assert(ColumnLinkChecker.IsLinkValueValid(cache, source, root, 1, "1001",
                    new List<ColumnLinkConfig> { DropItemLink() }), "IsLinkValueValid 命中");
                Assert(!ColumnLinkChecker.IsLinkValueValid(cache, source, root, 1, "9999",
                    new List<ColumnLinkConfig> { DropItemLink() }), "IsLinkValueValid 未命中");
            }
            finally { DeleteTempDir(root); }
        }

        private static void Test_LinkMultiSegment()
        {
            var root = MakeLinkRoot(out var source);
            try
            {
                // 第 1 段再关联 cfg_item.name：两段各自查各自的列
                var cfg = DropItemLink();
                cfg.FieldLinks.Add(Field(1, "cfg_item.csv", 1));
                var cache = BuildCache(root, source, cfg);
                var plan = ColumnLinkChecker.BuildPlan(new List<ColumnLinkConfig> { cfg },
                    "cfg_drop.csv", "cfg_drop.csv", 2);

                AssertEq(LinkCellState.Ok,
                    ColumnLinkChecker.CheckCell(cache, plan, "cfg_drop.csv", 1, "1001|盾"), "两段各自命中");
                AssertEq(LinkCellState.Missing,
                    ColumnLinkChecker.CheckCell(cache, plan, "cfg_drop.csv", 1, "1001|9999"), "第 1 段落在 name 列查不到");
                AssertEq(LinkCellState.Missing,
                    ColumnLinkChecker.CheckCell(cache, plan, "cfg_drop.csv", 1, "9999|盾"), "第 0 段查不到也算缺失");
            }
            finally { DeleteTempDir(root); }
        }

        private static void Test_LinkTipFallback()
        {
            var tip = ColumnLinkTips.Build(new FileDataCache(), new List<ColumnLinkConfig>(),
                "cfg_drop.csv", "cfg_drop.csv", 1, "1001|1002", "掉落物品", 128);

            Assert(tip != null, "无关联配置也该有提示");
            AssertEq("掉落物品  --  第128行", tip!.Title, "标题用列名与行号");
            AssertEq(1, tip.Lines.Count, "只有一行原值");
            AssertEq("1001|1002", tip.Lines[0].Text, "原值不切割");
            Assert(ColumnLinkTips.Build(new FileDataCache(), new List<ColumnLinkConfig>(),
                "cfg_drop.csv", "cfg_drop.csv", 1, "  ", "掉落物品", 1) == null, "空值不该弹提示");
        }

        private static void Test_LinkTipFormatOnly()
        {
            var cfg = DropItemLink();
            cfg.FieldLinks.Clear();                       // 只有切割规则，没有关联目标
            cfg.DisplayColumnHeaders = "道具|数量|权重";     // 表头按最后一步的分隔符拆（这里是 |）

            var tip = ColumnLinkTips.Build(new FileDataCache(), new List<ColumnLinkConfig> { cfg },
                "cfg_drop.csv", "cfg_drop.csv", 1, "1001|3|1002", "掉落", 7);
            Assert(tip != null, "格式模式也该有提示");
            AssertEq("掉落  --  第7行", tip!.Title, "标题用列名与行号");
            AssertEq(1, tip.Lines.Count, "单步切割按列拆，仍是一行");
            AssertEq(3, tip.Lines[0].Cells.Count, "拆出三列: " + string.Join("/", tip.Lines[0].Cells));
            AssertEq("1001", tip.Lines[0].Cells[0], "第一列");
            AssertEq("数量", tip.Headers![1], "表头按分隔符拆开");

            var shortRow = ColumnLinkTips.Build(new FileDataCache(), new List<ColumnLinkConfig> { cfg },
                "cfg_drop.csv", "cfg_drop.csv", 1, "1001|3", "掉落", 7);
            AssertEq("-", shortRow!.Lines[0].Cells[2], "缺列用 - 填充");
        }

        private static void Test_LinkTipWarning()
        {
            var root = MakeLinkRoot(out var source);
            try
            {
                var cfg = DropItemLink();
                var cache = BuildCache(root, source, cfg);
                var links = new List<ColumnLinkConfig> { cfg };

                var bad = ColumnLinkTips.Build(cache, links, "cfg_drop.csv", "cfg_drop.csv", 1, "9999|1001", "掉落", 3);
                Assert(bad != null, "未命中也该有提示");
                Assert(bad!.Title!.StartsWith("关联: cfg_item.csv"), "标题应带关联表名: " + bad.Title);
                AssertEq(1, bad.Lines.Count, "切成一行两列");
                Assert(bad.Lines[0].IsWarning, "未命中应标警告");
                AssertEq("9999(未找到)", bad.Lines[0].Cells[0], "未命中的段带标记");
                AssertEq("1001", bad.Lines[0].Cells[1], "没配关联的段原样显示");

                var good = ColumnLinkTips.Build(cache, links, "cfg_drop.csv", "cfg_drop.csv", 1, "1001|9999", "掉落", 2);
                Assert(good != null && !good.Lines.Any(l => l.IsWarning), "命中的段不该有警告");
            }
            finally { DeleteTempDir(root); }
        }
    }
}
