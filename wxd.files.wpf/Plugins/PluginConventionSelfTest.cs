using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media;

namespace wxd.files.wpf.Plugins;

/// <summary>
/// 零引用（约定模式）插件自检：<c>--plugin-convention-selftest [输出目录]</c>。
///
/// 验证的是「插件不引用宿主、也不引用契约程序集」这条路线是否真的成立：
/// 清单里声明注入点、宿主按约定反射调用 <c>Initialize(object)</c> / <c>Run(string, string?, string[])</c> / <c>Shutdown()</c>。
/// 被测对象是随仓库提供的示例工程 <c>wxd.files.wpf.SampleZeroRef</c>（csproj 里没有任何 ProjectReference）。
///
/// 自检会在 <c>.wxd-work\plugin-convention-selftest\</c> 下造若干临时插件目录，插件存储也一并重定向到那里
/// （<see cref="PluginStorage.RootOverride"/>），不往真实插件目录写任何东西——请在构建输出的副本里跑。
/// </summary>
internal static class PluginConventionSelfTest
{
    private const string SampleAssembly = "Wxd.Sample.ZeroRef.dll";

    /// <summary>四个注入点：顶栏两条、窗格「···」一条（要目录）、列表右键一条（要选中项）。</summary>
    private const string FullContributions = """
        [
          { "Id": "sample-zeroref.hello", "Slot": "TopBarButton", "Title": "零引用示例", "Group": "工具", "Order": 900 },
          { "Id": "sample-zeroref.pane", "Slot": "PaneMoreMenu", "Title": "零引用示例（当前目录）", "RequireDirectory": true, "Order": 900 },
          { "Id": "sample-zeroref.sel", "Slot": "PaneContextMenu", "Title": "零引用示例（选中项）", "RequireSelection": true, "Order": 900 },
          { "Id": "sample-zeroref.window", "Slot": "TopBarButton", "Title": "零引用窗口", "Order": 901 }
        ]
        """;

    private const string BadSlotContributions = """
        [
          { "Id": "sample-zeroref.bad", "Slot": "NoSuchSlot", "Title": "坏注入点" }
        ]
        """;

    /// <summary>清单里声明的主题需求：点名六个调色板键（故意不点 Border，用来验证没点名的键取不到）并订阅变化。</summary>
    private const string ThemeDeclaration = """
        { "Colors": ["Window", "Surface", "Text", "Muted", "Accent", "Danger"], "Subscribe": true, "Metrics": true }
        """;

    private const string BadColorTheme = """
        { "Colors": ["NoSuchColor"], "Subscribe": false, "Metrics": true }
        """;

    private const string SubscribeOnlyTheme = """
        { "Colors": [], "Subscribe": true, "Metrics": true }
        """;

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

        string baseDir = AppContext.BaseDirectory;
        string sampleDll = Path.Combine(baseDir, "sample-zeroref", SampleAssembly);
        string workDir = Path.Combine(baseDir, ".wxd-work", "plugin-convention-selftest");

        try
        {
            if (!File.Exists(sampleDll))
            {
                Skip($"宿主输出目录没有示例插件（{sampleDll}），先构建 wxd.files.wpf.SampleZeroRef");
                return Finish(lines, failures, outDir);
            }

            if (Directory.Exists(workDir)) Directory.Delete(workDir, true);
            Directory.CreateDirectory(workDir);

            // 插件存储目录与插件目录本来是同一个根：自检从临时目录加载插件，存储必须跟着走自检目录，
            // 否则会在 .wxd-work\plugins 下多出几个没有 plugin.json 的坏条目
            string storageRoot = Path.Combine(workDir, "storage");
            Directory.CreateDirectory(storageRoot);
            PluginStorage.RootOverride = storageRoot;

            // 上一轮自检（还没有隔离存储时）可能在插件根目录留下过示例存储目录，顺手清掉
            ResetStraySampleDirs();

            // 同一个程序集只从**一个路径**加载：重复 LoadFrom 同一身份的不同路径会被默认上下文拒绝
            string sharedDir = Path.Combine(workDir, "shared");
            Directory.CreateDirectory(sharedDir);
            string sharedDll = Path.Combine(sharedDir, SampleAssembly);
            File.Copy(sampleDll, sharedDll, true);
            string entryAssembly = "../shared/" + SampleAssembly;

            // ==================== 1. 零引用插件可加载，注入点全部来自清单 ====================
            string loadDir = MakeCase(workDir, "load", "sample-zeroref", "ZeroRefSample.SamplePlugin", entryAssembly, FullContributions, ThemeDeclaration);
            var loaded = PluginHost.Instance.LoadDirectory(loadDir);
            Check(loaded.State == PluginLoadState.Loaded,
                $"零引用插件可加载（{loaded.State}：{loaded.Diagnostic}）");
            Check(loaded.ContributionCount == 4,
                $"清单声明的 4 条注入点全部注册（实际 {loaded.ContributionCount}）");

            var hello = Find(UiSlot.TopBarButton, "sample-zeroref.hello");
            var pane = Find(UiSlot.PaneMoreMenu, "sample-zeroref.pane");
            var sel = Find(UiSlot.PaneContextMenu, "sample-zeroref.sel");
            Check(hello != null, "顶栏出现清单声明的注入点 sample-zeroref.hello");
            Check(pane != null, "窗格「···」菜单出现清单声明的注入点 sample-zeroref.pane");
            Check(sel != null, "列表右键菜单出现清单声明的注入点 sample-zeroref.sel");

            if (hello != null)
            {
                Check(hello.CanShow == null, "未声明显示条件的注入点不设 CanShow（始终显示）");
                Check(hello.Group == "工具" && hello.Order == 900 && hello.Title == "零引用示例",
                    "清单里的 Group / Order / Title 原样落到贡献上");
            }

            string validDir = Path.Combine(workDir, "ctx-dir");
            Directory.CreateDirectory(validDir);
            var emptyCtx = new PluginLaunchContext { Slot = UiSlot.PaneMoreMenu };
            var dirCtx = new PluginLaunchContext { Slot = UiSlot.PaneMoreMenu, CurrentDirectory = validDir };
            var selCtx = new PluginLaunchContext
            {
                Slot = UiSlot.PaneContextMenu,
                CurrentDirectory = validDir,
                SelectedPaths = new[] { "a.txt", "b.txt" },
            };

            Check(pane?.CanShow != null && !pane.CanShow(emptyCtx) && pane.CanShow(dirCtx),
                "RequireDirectory 只在上下文带有效目录时显示");
            Check(sel?.CanShow != null && !sel.CanShow(emptyCtx) && sel.CanShow(selCtx),
                "RequireSelection 只在上下文带选中项时显示");

            // ==================== 2. 门面真的能用：Initialize 与 Run 都写进了插件自己的存储目录 ====================
            string storageDir = Path.Combine(storageRoot, "sample-zeroref");
            Check(File.Exists(Path.Combine(storageDir, "initialized.txt")),
                "Initialize 收到宿主能力门面，并写进了插件自己的存储目录");

            hello?.Launch(new PluginLaunchContext { Slot = UiSlot.TopBarButton });
            pane?.Launch(selCtx);

            string invocations = ReadAllTextOrEmpty(Path.Combine(storageDir, "invocations.txt"));
            Check(invocations.Contains("sample-zeroref.hello|"),
                "点击注入点时按约定反射调用了 Run，并收到清单里那条贡献的 Id");
            Check(invocations.Contains("sample-zeroref.pane|" + validDir + "|a.txt;b.txt"),
                "Run 收到了宿主注入的当前目录与选中项");

            // ==================== 3. 主题信息按清单声明注入 ====================
            bool originalDark = Theme.Dark;
            string themeInitial = ReadAllTextOrEmpty(Path.Combine(storageDir, "theme-initial.txt"));
            ThemePalette palette = PluginThemeService.Instance.Palette;
            Check(themeInitial.Contains("IsDark=" + originalDark),
                "Initialize 收到的 Theme 带着当前明暗状态");
            Check(themeInitial.Contains("Accent=" + palette.Accent) && themeInitial.Contains("Text=" + palette.Text),
                "清单点名的调色板键被注入，值与宿主当前调色板一致");
            Check(themeInitial.Contains("Undeclared=" + Colors.Transparent),
                "清单没点名的颜色键取不到（返回透明色），插件不会误以为拿到了全部调色板");
            Check(themeInitial.Contains("BodySize=") && !themeInitial.Contains("BodySize=<未注入>"),
                "声明 Metrics 时字号等度量一并注入");

            // 外观变化：宿主重建主题对象并按约定回调 OnThemeChanged
            Theme.Set(Theme.Skin, !originalDark);
            string themeChanged = ReadAllTextOrEmpty(Path.Combine(storageDir, "theme-changed.txt"));
            int changedLines = themeChanged.Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries).Length;
            Check(themeChanged.Contains("IsDark=" + (!originalDark)),
                "外观变化后宿主按约定回调 OnThemeChanged，并传入重建后的主题对象");
            Check(themeChanged.Contains("Accent=" + PluginThemeService.Instance.Palette.Accent),
                "回调里的主题对象带着最新调色板（不是初始化时的旧快照）");
            Check(changedLines == 1,
                $"同一次外观变化只回调一次（皮肤与壁纸遮罩两路信号已去重，实际 {changedLines} 次）");
            Theme.Set(Theme.Skin, originalDark);

            // ==================== 4. 真的零引用 ====================
            var sampleAsm = Assembly.LoadFrom(sharedDll);
            var referenced = sampleAsm.GetReferencedAssemblies().Select(a => a.Name ?? "").ToList();
            Check(!referenced.Any(n => n.StartsWith("wxd.files", StringComparison.OrdinalIgnoreCase)),
                "示例程序集确实零引用宿主与契约（引用列表：" + string.Join(", ", referenced) + "）");

            // ==================== 5. 没有注入点的零引用插件：不需要 Run ====================
            string passiveDir = MakeCase(workDir, "passive", "sample-zeroref-passive", "ZeroRefSample.PassiveSample", entryAssembly, "[]");
            var passive = PluginHost.Instance.LoadDirectory(passiveDir);
            Check(passive.State == PluginLoadState.Loaded && passive.ContributionCount == 0,
                $"没有注入点的零引用插件可加载，不需要 Run（{passive.State}：{passive.Diagnostic}）");

            // ==================== 6. 只有 Initialize 的插件：Shutdown 可选 ====================
            string minimalDir = MakeCase(workDir, "minimal", "sample-zeroref-minimal", "ZeroRefSample.MinimalSample", entryAssembly, "[]");
            var minimal = PluginHost.Instance.LoadDirectory(minimalDir);
            Check(minimal.State == PluginLoadState.Loaded,
                $"只有 Initialize 的零引用插件可加载，Shutdown 可选（{minimal.State}：{minimal.Diagnostic}）");

            // ==================== 7. 声明了注入点却没有 Run：拒绝加载 ====================
            string missingRunDir = MakeCase(workDir, "missing-run", "sample-zeroref-missing-run", "ZeroRefSample.PassiveSample", entryAssembly, FullContributions);
            var missingRun = PluginHost.Instance.LoadDirectory(missingRunDir);
            Check(missingRun.State == PluginLoadState.EntryNotFound && (missingRun.Diagnostic ?? "").Contains("Run"),
                $"清单声明了注入点但入口没有 Run 时拒绝加载并说明原因（{missingRun.Diagnostic}）");

            // ==================== 8. 注入点名称无效：整只插件拒绝加载 ====================
            string badSlotDir = MakeCase(workDir, "bad-slot", "sample-zeroref-bad-slot", "ZeroRefSample.SamplePlugin", entryAssembly, BadSlotContributions);
            var badSlot = PluginHost.Instance.LoadDirectory(badSlotDir);
            Check(badSlot.State == PluginLoadState.EntryNotFound && (badSlot.Diagnostic ?? "").Contains("注入点名称无效"),
                $"注入点名称无效时整只插件拒绝加载，不留一个点了没反应的按钮（{badSlot.Diagnostic}）");

            // ==================== 9. 主题声明无效：拒绝加载 ====================
            string badColorDir = MakeCase(workDir, "bad-color", "sample-zeroref-bad-color", "ZeroRefSample.SamplePlugin", entryAssembly, "[]", BadColorTheme);
            var badColor = PluginHost.Instance.LoadDirectory(badColorDir);
            Check(badColor.State == PluginLoadState.EntryNotFound && (badColor.Diagnostic ?? "").Contains("主题颜色名无效"),
                $"清单点名的颜色键不存在时拒绝加载并说明原因（{badColor.Diagnostic}）");

            string noHookDir = MakeCase(workDir, "no-theme-hook", "sample-zeroref-no-theme-hook", "ZeroRefSample.PassiveSample", entryAssembly, "[]", SubscribeOnlyTheme);
            var noHook = PluginHost.Instance.LoadDirectory(noHookDir);
            Check(noHook.State == PluginLoadState.EntryNotFound && (noHook.Diagnostic ?? "").Contains("OnThemeChanged"),
                $"清单声明订阅主题但入口没有 OnThemeChanged 时拒绝加载（{noHook.Diagnostic}）");

            // ==================== 10. 既不实现 IPlugin 也不符合约定：拒绝加载 ====================
            string notPluginDir = MakeCase(workDir, "not-plugin", "sample-zeroref-not-plugin", "ZeroRefSample.NotAPlugin", entryAssembly, "[]");
            var notPlugin = PluginHost.Instance.LoadDirectory(notPluginDir);
            Check(notPlugin.State == PluginLoadState.EntryNotFound && (notPlugin.Diagnostic ?? "").Contains("零引用约定"),
                $"既不实现 IPlugin 也不符合约定时拒绝加载并说明原因（{notPlugin.Diagnostic}）");

            // ==================== 11. 强类型插件仍走代码注册，清单里的注入点被忽略 ====================
            const string markerId = "selftest.manifest-only";
            string? strongDir = PrepareStrongPluginCase(workDir, markerId);
            if (strongDir == null)
            {
                Skip("本机没有已安装的强类型插件，跳过「IPlugin 插件忽略清单注入点」检查");
            }
            else
            {
                var strong = PluginHost.Instance.LoadDirectory(strongDir);
                if (strong.State != PluginLoadState.Loaded)
                {
                    Skip($"强类型插件从临时目录重新加载未成功（{strong.State}：{strong.Diagnostic}），跳过清单注入点检查");
                }
                else
                {
                    bool markerFound = Enum.GetValues<UiSlot>()
                        .SelectMany(slot => PluginHost.Instance.Contributions(slot))
                        .Any(c => string.Equals(c.Id, markerId, StringComparison.OrdinalIgnoreCase));
                    Check(!markerFound, "实现了 IPlugin 的插件仍走代码注册，清单里声明的注入点被忽略（不会注册两次）");
                }
            }

            // ==================== 12. 基础组件：忽略禁用状态强制加载 ====================
            PluginStateStore.SetEnabled("sample-zeroref-required", false);
            string requiredDir = MakeCase(workDir, "required", "sample-zeroref-required", "ZeroRefSample.MinimalSample", entryAssembly, "[]", null, required: true);
            var required = PluginHost.Instance.LoadDirectory(requiredDir);
            Check(required.State == PluginLoadState.Loaded,
                $"基础组件忽略禁用状态强制加载（{required.State}：{required.Diagnostic}）");
            PluginStateStore.SetEnabled("sample-zeroref-required", true);

            // ==================== 13. 退出时调用 Shutdown；没有 Shutdown 的插件不受影响 ====================
            PluginHost.Instance.Shutdown();
            Check(File.Exists(Path.Combine(storageDir, "shutdown.txt")),
                "主窗退出时调用了零引用插件的 Shutdown");
            Check(!File.Exists(Path.Combine(storageRoot, "sample-zeroref-minimal", "shutdown.txt")),
                "没有 Shutdown 方法的插件退出时不报错");

            // 退出后宿主已退订主题事件：再变一次外观，插件不该再收到回调
            string changedBefore = ReadAllTextOrEmpty(Path.Combine(storageDir, "theme-changed.txt"));
            Theme.Set(Theme.Skin, !Theme.Dark);
            string changedAfter = ReadAllTextOrEmpty(Path.Combine(storageDir, "theme-changed.txt"));
            Check(changedBefore == changedAfter, "退出后宿主已退订主题事件，插件不再收到 OnThemeChanged");
            Theme.Set(Theme.Skin, originalDark);
        }
        catch (Exception ex)
        {
            Check(false, "自检过程异常：" + ex);
        }

        return Finish(lines, failures, outDir);
    }

    private static PluginUiContribution? Find(UiSlot slot, string id)
        => PluginHost.Instance.Contributions(slot)
            .FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>造一个只含 plugin.json 的插件目录；程序集统一指向 shared 目录，避免同一身份被重复加载。</summary>
    private static string MakeCase(
        string workDir,
        string name,
        string pluginId,
        string entryType,
        string entryAssembly,
        string contributionsJson,
        string? themeJson = null,
        bool required = false)
    {
        string dir = Path.Combine(workDir, name);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);

        // Theme 段缺省时宿主按「不注入调色板、不订阅」处理；写了就必须合法
        string themeLine = themeJson == null ? "" : $"  \"Theme\": {themeJson},\n";
        string requiredLine = required ? "  \"Required\": true,\n" : "";
        string json =
            "{\n" +
            $"  \"Id\": \"{pluginId}\",\n" +
            $"  \"Name\": \"零引用自检 {name}\",\n" +
            "  \"Version\": \"1.0.0\",\n" +
            $"  \"EntryAssembly\": \"{entryAssembly}\",\n" +
            $"  \"EntryType\": \"{entryType}\",\n" +
            "  \"ApiVersion\": 1,\n" +
            "  \"Enabled\": true,\n" +
            requiredLine +
            themeLine +
            $"  \"Contributions\": {contributionsJson}\n" +
            "}";
        File.WriteAllText(Path.Combine(dir, "plugin.json"), json, Encoding.UTF8);
        return dir;
    }

    /// <summary>
    /// 找一个已安装的强类型插件，整目录复制到自检目录，并在它的清单里塞一条只有零引用插件才会认的注入点。
    /// 找不到时返回 null。
    /// </summary>
    private static string? PrepareStrongPluginCase(string workDir, string markerId)
    {
        string root = PluginHost.PluginsRoot;
        if (!Directory.Exists(root)) return null;

        foreach (string dir in Directory.GetDirectories(root))
        {
            string manifestPath = Path.Combine(dir, "plugin.json");
            if (!File.Exists(manifestPath)) continue;

            PluginManifest? manifest;
            try { manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(manifestPath), PluginHost.ManifestJsonOptions); }
            catch { continue; }
            if (manifest == null
                || string.IsNullOrWhiteSpace(manifest.Id)
                || string.IsNullOrWhiteSpace(manifest.EntryAssembly)
                || string.IsNullOrWhiteSpace(manifest.EntryType))
                continue;

            string dll = Path.Combine(dir, manifest.EntryAssembly);
            if (!File.Exists(dll)) continue;

            try
            {
                var asm = Assembly.LoadFrom(dll);
                var type = asm.GetType(manifest.EntryType, throwOnError: false);
                if (type == null || !typeof(IPlugin).IsAssignableFrom(type)) continue;
            }
            catch { continue; }

            if (JsonNode.Parse(File.ReadAllText(manifestPath)) is not JsonObject node) continue;
            node["Contributions"] = new JsonArray
            {
                new JsonObject
                {
                    ["Id"] = markerId,
                    ["Slot"] = "TopBarButton",
                    ["Title"] = "清单专用注入点",
                },
            };

            string target = Path.Combine(workDir, "strong");
            if (Directory.Exists(target)) Directory.Delete(target, true);
            CopyDirectory(dir, target);
            File.WriteAllText(
                Path.Combine(target, "plugin.json"),
                node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
                Encoding.UTF8);
            return target;
        }

        return null;
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (string file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
        foreach (string sub in Directory.GetDirectories(source))
            CopyDirectory(sub, Path.Combine(target, Path.GetFileName(sub)));
    }

    /// <summary>清掉插件根目录下可能残留的示例目录（只动 sample-zeroref*，不碰真实插件）。</summary>
    private static void ResetStraySampleDirs()
    {
        string root = PluginHost.PluginsRoot;
        if (!Directory.Exists(root)) return;
        foreach (string dir in Directory.GetDirectories(root, "sample-zeroref*"))
        {
            try { Directory.Delete(dir, true); }
            catch { }
        }
    }

    private static string ReadAllTextOrEmpty(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : ""; }
        catch { return ""; }
    }

    private static int Finish(List<string> lines, int failures, string? outDir)
    {
        int checkedCount = lines.Count(l => l.StartsWith("[通过]") || l.StartsWith("[失败]"));
        lines.Add($"零引用插件自检完成：检查 {checkedCount} 项，失败 {failures} 项");
        string report = string.Join(Environment.NewLine, lines);
        Console.WriteLine(report);

        if (!string.IsNullOrEmpty(outDir))
        {
            try
            {
                Directory.CreateDirectory(outDir);
                File.WriteAllText(Path.Combine(outDir, "plugin-convention-selftest.txt"), report, Encoding.UTF8);
            }
            catch { }
        }

        return failures == 0 ? 0 : 1;
    }
}
