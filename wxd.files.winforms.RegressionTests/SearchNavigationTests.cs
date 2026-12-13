using System;
using wxd.files.winforms;

namespace wxd.files.winforms.RegressionTests;

/// <summary>
/// 搜索定位回归：
/// 1. 大文件搜索锚定当前视口，不能被上一次跳转留下的选中行带回文件顶部；
/// 2. 并行搜索先到的远处结果不能触发自动跳转；
/// 3. 表格高亮搜索后首个匹配行要能算出居中位置。
/// </summary>
internal static partial class Program
{
    private static void RunSearchNavigationTests()
    {
        Console.WriteLine("--- 搜索定位 ---");
        Run("锚点 选中行在视口内用它", Test_AnchorUsesVisibleSelection);
        Run("锚点 滚走后不认旧选中行", Test_AnchorIgnoresStaleSelection);
        Run("锚点 无选中用视口中心", Test_AnchorUsesViewportCenter);
        Run("锚点 视口参数兜底", Test_AnchorDefensive);
        Run("自动跳转 只跟随锚点附近结果", Test_AutoJumpProximity);
        Run("结果集 最近匹配（等距偏好下方）", Test_IndexOfClosest);
        Run("表格 首个匹配行居中首行计算", Test_CenteredTopRow);
    }

    private static void Test_AnchorUsesVisibleSelection()
    {
        // 视口 [500000, 500040)，选中行是上一次搜索跳到的匹配且仍在屏幕内
        AssertEq(500002L, LargeFileReaderControl.ResolveSearchAnchor(500000, 40, 500002), "视口内选中行应作为锚点");
        AssertEq(500000L, LargeFileReaderControl.ResolveSearchAnchor(500000, 40, 500000), "视口首行选中");
        AssertEq(500039L, LargeFileReaderControl.ResolveSearchAnchor(500000, 40, 500039), "视口末行选中");
    }

    private static void Test_AnchorIgnoresStaleSelection()
    {
        // 回归：第一次搜索后选中了第 100 行，用户滚到 50w 行再搜索。
        // 旧实现拿选中行做锚点 → IndexOfNearest(100) → 一跳就回顶部。
        AssertEq(500020L, LargeFileReaderControl.ResolveSearchAnchor(500000, 40, 100), "视口外的旧选中行不能把锚点带回顶部");
        AssertEq(500020L, LargeFileReaderControl.ResolveSearchAnchor(500000, 40, 500040), "视口下方紧邻的选中也算视口外");
        AssertEq(500020L, LargeFileReaderControl.ResolveSearchAnchor(500000, 40, -1), "无选中时用视口中心");
    }

    private static void Test_AnchorUsesViewportCenter()
    {
        AssertEq(20L, LargeFileReaderControl.ResolveSearchAnchor(0, 40, -1), "文件头部无选中：视口中心");
        AssertEq(1L, LargeFileReaderControl.ResolveSearchAnchor(0, 3, -1), "奇数行视口中心向下取整");
    }

    private static void Test_AnchorDefensive()
    {
        AssertEq(0L, LargeFileReaderControl.ResolveSearchAnchor(0, 0, -1), "visibleRows=0 兜底 1");
        AssertEq(5L, LargeFileReaderControl.ResolveSearchAnchor(5, -3, -1), "负 visibleRows 兜底 1 → 5+0");
        AssertEq(20L, LargeFileReaderControl.ResolveSearchAnchor(-10, 40, -1), "负 topLine 归零后取中心");
    }

    private static void Test_AutoJumpProximity()
    {
        Assert(LargeFileReaderControl.IsAutoJumpNear(500000, 500000), "锚点本身应可跳");
        Assert(LargeFileReaderControl.IsAutoJumpNear(499000, 500000), "下方 1000 行内应可跳");
        Assert(LargeFileReaderControl.IsAutoJumpNear(501000, 500000), "上方 1000 行内应可跳");
        Assert(!LargeFileReaderControl.IsAutoJumpNear(498999, 500000), "超过 1000 行不跳");
        Assert(!LargeFileReaderControl.IsAutoJumpNear(0, 500000), "先到的块在文件顶部时不能自动跳回顶部");
    }

    private static void Test_IndexOfClosest()
    {
        var set = new SearchResultSet();
        set.Publish(0, new long[] { 200_000, 499_990, 900_000 });
        set.Seal();
        // 回归：视口中心 499985 在匹配 499990 上方 5 行，旧 at-or-below 语义
        // 会跳过它、落到 20 万行外的上一个匹配
        AssertEq(1L, set.IndexOfClosest(499_985), "锚点略高于最近匹配时应取下方那个");
        AssertEq(1L, set.IndexOfClosest(499_990), "精确命中");
        AssertEq(0L, set.IndexOfClosest(0), "锚点在全部匹配上方取首个");
        AssertEq(2L, set.IndexOfClosest(2_000_000), "锚点在全部匹配下方取末个");
        AssertEq(-1L, new SearchResultSet().IndexOfClosest(42), "空集返回 -1");

        var tie = new SearchResultSet();
        tie.Publish(0, new long[] { 10, 20 });
        AssertEq(1L, tie.IndexOfClosest(15), "等距偏好下方（下一个）");
    }

    private static void Test_CenteredTopRow()
    {
        AssertEq(480, TableBrowserControl.ComputeCenteredTopRow(500, 40), "匹配行 500、可视 40 行 → 首行 480");
        AssertEq(0, TableBrowserControl.ComputeCenteredTopRow(3, 40), "靠前的匹配行不应算出负首行");
        AssertEq(0, TableBrowserControl.ComputeCenteredTopRow(0, 40), "首行匹配仍在顶部");
        AssertEq(15, TableBrowserControl.ComputeCenteredTopRow(20, 10), "居中按可视行数折半");
        AssertEq(10, TableBrowserControl.ComputeCenteredTopRow(10, 0), "可视行数 0 兜底 1");
        AssertEq(0, TableBrowserControl.ComputeCenteredTopRow(-5, 40), "负行号兜底 0");
    }
}
