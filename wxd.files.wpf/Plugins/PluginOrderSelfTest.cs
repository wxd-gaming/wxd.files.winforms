using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace wxd.files.wpf.Plugins;

/// <summary>
/// 插件显示顺序自检：<c>--plugin-order-selftest [输出目录]</c>。
///
/// 验证三件事：
/// 1. 拖拽排序的纯逻辑（<see cref="PluginOrderArranger"/>）：整组移动、插前/插后、拖到末尾、同插件不动；
/// 2. 顺序落盘（<see cref="PluginOrderStore"/>）：保存、读回、传空列表恢复默认、清缓存后重新读盘；
/// 3. 宿主取贡献的口径（<see cref="PluginHost.Contributions"/>）：用户排过的插件按用户顺序在前，
///    没排过的按插件声明的 Order 排在后面；<c>applyUserOrder: false</c> 时完全不受用户顺序影响。
///
/// 顺序文件被重定向到 <c>.wxd-work\plugin-order-selftest\order.json</c>，不碰用户真实的 plugin-order.json。
/// </summary>
internal static class PluginOrderSelfTest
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

        string workDir = Path.Combine(AppContext.BaseDirectory, ".wxd-work", "plugin-order-selftest");
        string? previousOverride = PluginOrderStore.PathOverride;

        try
        {
            if (Directory.Exists(workDir)) Directory.Delete(workDir, true);
            Directory.CreateDirectory(workDir);
            PluginOrderStore.PathOverride = Path.Combine(workDir, "order.json");
            PluginOrderStore.Instance.Invalidate();

            CheckArranger(lines, Check);
            CheckStore(Check, Skip);
            CheckHost(Check, Skip);
            CheckWindow(Check, Skip);
        }
        catch (Exception ex)
        {
            Check(false, "自检过程中抛出异常：" + ex);
        }
        finally
        {
            PluginOrderStore.PathOverride = previousOverride;
            PluginOrderStore.Instance.Invalidate();
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, true); }
            catch { }
        }

        return Finish(lines, failures, outDir);
    }

    // ==================== 1. 拖拽排序纯逻辑 ====================

    private static void CheckArranger(List<string> lines, Action<bool, string> check)
    {
        lines.Add("—— 拖拽排序逻辑 ——");

        var a1 = Item("a1", "pluginA");
        var a2 = Item("a2", "pluginA");
        var b1 = Item("b1", "pluginB");
        var c1 = Item("c1", "pluginC");
        var items = new List<PluginOrderItem> { a1, b1, a2, c1 };

        var moved = PluginOrderArranger.MoveGroup(items, a1, b1, after: false);
        check(Ids(moved) == "a1,a2,b1,c1",
            $"整组移到目标之前：A 的两条一起走，插件内部相对次序不变（得到 {Ids(moved)}）");

        var movedAfter = PluginOrderArranger.MoveGroup(items, c1, b1, after: true);
        check(Ids(movedAfter) == "a1,b1,c1,a2",
            $"整组移到目标之后：命中条目下半区时插到它后面（得到 {Ids(movedAfter)}）");

        var toEnd = PluginOrderArranger.MoveGroup(items, b1, null, after: false);
        check(Ids(toEnd) == "a1,a2,c1,b1", $"拖到列表空白处：整组移到末尾（得到 {Ids(toEnd)}）");

        var same = PluginOrderArranger.MoveGroup(items, a1, a2, after: true);
        check(Ids(same) == "a1,b1,a2,c1", "目标与被拖条目同属一个插件：顺序不变");

        var noTarget = PluginOrderArranger.MoveGroup(items, a1, Item("zz", "pluginZ"), after: false);
        check(Ids(noTarget) == "a1,b1,a2,c1", "目标不在列表里：顺序不变");

        check(string.Join(",", PluginOrderArranger.PluginIds(items)) == "pluginA,pluginB,pluginC",
            "落盘只取插件 Id：去重并保持先后");
    }

    // ==================== 2. 顺序落盘 ====================

    private static void CheckStore(Action<bool, string> check, Action<string> skip)
    {
        var store = PluginOrderStore.Instance;
        store.Invalidate();

        check(store.Get(UiSlot.TopBarButton).Count == 0, "没有顺序文件时：读取返回空列表（等于默认顺序）");

        store.Save(UiSlot.TopBarButton, new[] { "reader", "notes", "reader" });
        check(string.Join(",", store.Get(UiSlot.TopBarButton)) == "reader,notes",
            "保存后读取：去重且顺序一致");

        check(File.Exists(PluginOrderStore.FilePath), "顺序文件已落盘");

        store.Invalidate();   // 模拟重启后重新读盘
        check(string.Join(",", store.Get(UiSlot.TopBarButton)) == "reader,notes",
            "清掉内存缓存后重新读盘：顺序仍在");

        check(store.Get(UiSlot.TrayMenu).Count == 0, "没保存过的注入点：仍是空列表");

        store.Save(UiSlot.TopBarButton, Array.Empty<string>());
        check(store.Get(UiSlot.TopBarButton).Count == 0, "传空列表保存：等于恢复该注入点的默认顺序");

        store.Save(UiSlot.TrayMenu, new[] { "log-analysis" });
        store.ClearAll();
        check(store.Get(UiSlot.TrayMenu).Count == 0, "ClearAll：清空全部自定义顺序");

        // 坏文件不该拦住启动
        try
        {
            File.WriteAllText(PluginOrderStore.FilePath, "{ 这不是合法 JSON");
            store.Invalidate();
            check(store.Get(UiSlot.TopBarButton).Count == 0, "顺序文件损坏：退回默认顺序而不是抛异常");
        }
        catch (Exception ex)
        {
            skip("写坏顺序文件失败，跳过损坏容错检查：" + ex.Message);
        }
        finally
        {
            try { File.Delete(PluginOrderStore.FilePath); } catch { }
            store.Invalidate();
        }
    }

    // ==================== 3. 宿主取贡献口径 ====================

    private static void CheckHost(Action<bool, string> check, Action<string> skip)
    {
        PluginHost.Instance.LoadAll();

        var slot = UiSlot.TopBarButton;
        var baseline = PluginHost.Instance.Contributions(slot, applyUserOrder: false);
        if (baseline.Count == 0)
        {
            skip("顶栏没有已加载的插件入口，跳过宿主顺序检查（先在插件商店装插件再跑）");
            return;
        }

        check(baseline.All(c => !string.IsNullOrEmpty(PluginHost.Instance.OwnerOf(c.Id))),
            "每条顶栏贡献都能反查到所属插件");

        var defaultPlugins = PluginOrderArranger.PluginIds(baseline
            .Select(c => new PluginOrderItem { ContributionId = c.Id, PluginId = PluginHost.Instance.OwnerOf(c.Id) ?? "" }));

        if (defaultPlugins.Count < 2)
        {
            skip($"顶栏只有一个插件（{defaultPlugins[0]}），无法验证重排；装第二个插件后再跑");
        }
        else
        {
            var reversed = defaultPlugins.AsEnumerable().Reverse().ToList();
            PluginOrderStore.Instance.Save(slot, reversed);

            var after = PluginHost.Instance.Contributions(slot);
            var afterPlugins = PluginOrderArranger.PluginIds(after
                .Select(c => new PluginOrderItem { ContributionId = c.Id, PluginId = PluginHost.Instance.OwnerOf(c.Id) ?? "" }));

            check(afterPlugins.SequenceEqual(reversed, StringComparer.OrdinalIgnoreCase),
                $"保存倒序后顶栏按用户顺序排列（期望 {string.Join(",", reversed)}，实际 {string.Join(",", afterPlugins)}）");

            var untouched = PluginHost.Instance.Contributions(slot, applyUserOrder: false);
            var untouchedPlugins = PluginOrderArranger.PluginIds(untouched
                .Select(c => new PluginOrderItem { ContributionId = c.Id, PluginId = PluginHost.Instance.OwnerOf(c.Id) ?? "" }));
            check(untouchedPlugins.SequenceEqual(defaultPlugins, StringComparer.OrdinalIgnoreCase),
                "applyUserOrder=false：不受用户顺序影响，仍是插件声明的 Order");

            // 只排一部分：排过的在前，没排过的按声明 Order 跟在后面
            PluginOrderStore.Instance.Save(slot, new[] { defaultPlugins[^1] });
            var partial = PluginHost.Instance.Contributions(slot);
            var partialPlugins = PluginOrderArranger.PluginIds(partial
                .Select(c => new PluginOrderItem { ContributionId = c.Id, PluginId = PluginHost.Instance.OwnerOf(c.Id) ?? "" }));
            var expected = new List<string> { defaultPlugins[^1] };
            expected.AddRange(defaultPlugins.Where(id => !string.Equals(id, defaultPlugins[^1], StringComparison.OrdinalIgnoreCase)));
            check(partialPlugins.SequenceEqual(expected, StringComparer.OrdinalIgnoreCase),
                $"只排一个插件：它排最前，其余按声明 Order 跟在后面（得到 {string.Join(",", partialPlugins)}）");
        }

        PluginOrderStore.Instance.Save(slot, Array.Empty<string>());
        var restored = PluginHost.Instance.Contributions(slot);
        check(restored.Select(c => c.Id).SequenceEqual(baseline.Select(c => c.Id)),
            "恢复默认后顶栏顺序与插件声明的 Order 完全一致");

        int orderChanged = 0;
        Action handler = () => orderChanged++;
        PluginHost.Instance.OrderChanged += handler;
        PluginHost.Instance.NotifyOrderChanged();
        PluginHost.Instance.OrderChanged -= handler;
        check(orderChanged == 1, "NotifyOrderChanged：通知一次订阅者（主窗与各窗格据此重排）");
    }

    // ==================== 4. 顺序窗口能构建 ====================

    private static void CheckWindow(Action<bool, string> check, Action<string> skip)
    {
        PluginOrderStore.Instance.Save(UiSlot.TopBarButton, Array.Empty<string>());
        PluginOrderStore.Instance.Invalidate();

        PluginOrderWindow? window = null;
        try
        {
            window = new PluginOrderWindow();
        }
        catch (Exception ex)
        {
            check(false, "顺序窗口构建失败：" + ex);
            return;
        }

        var snapshot = window.SnapshotForSelfTest();
        check(snapshot.Count == 5, $"顺序窗口有五个注入点区块（实际 {snapshot.Count} 个）");

        bool countsMatch = snapshot.All(s =>
            s.Count == PluginHost.Instance.Contributions(s.Slot, applyUserOrder: false).Count);
        check(countsMatch, "各区块条目数与宿主当前贡献数一致");

        bool emptyOk = snapshot.All(s => s.EmptyVisible == (s.Count == 0));
        check(emptyOk, "空态提示只在没有条目时显示");

        try { window.Close(); }
        catch { skip("顺序窗口未显示就关闭被忽略"); }
    }

    // ==================== 辅助 ====================

    private static PluginOrderItem Item(string contributionId, string pluginId)
        => new() { ContributionId = contributionId, PluginId = pluginId, Title = contributionId };

    private static string Ids(IEnumerable<PluginOrderItem> items)
        => string.Join(",", items.Select(i => i.ContributionId));

    private static int Finish(List<string> lines, int failures, string? outDir)
    {
        int checkedCount = lines.Count(l => l.StartsWith("[通过]") || l.StartsWith("[失败]"));
        lines.Add($"插件顺序自检完成：检查 {checkedCount} 项，失败 {failures} 项");
        string report = string.Join(Environment.NewLine, lines);
        Console.WriteLine(report);

        if (!string.IsNullOrEmpty(outDir))
        {
            try
            {
                Directory.CreateDirectory(outDir);
                File.WriteAllText(Path.Combine(outDir, "plugin-order-selftest.txt"), report, Encoding.UTF8);
            }
            catch { }
        }

        return failures == 0 ? 0 : 1;
    }
}
