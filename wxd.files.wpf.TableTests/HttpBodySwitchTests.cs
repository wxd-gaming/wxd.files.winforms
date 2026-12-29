extern alias httpplugin;

using System.Reflection;
using System.Windows.Controls;
using wxd.files.winforms;
using HttpBodyType = httpplugin::wxd.files.winforms.HttpBodyType;
using HttpToolPanel = httpplugin::wxd.files.wpf.HttpToolPanel;
using KeyValueGrid = httpplugin::wxd.files.wpf.KeyValueGrid;

namespace wxd.files.wpf.TableTests;

/// <summary>
/// 请求体形态来回切换的回归。切换链是「表格行 → 按新形态重排 → 回填原文框」，
/// 而原文框在 none / multipart 下放的是空串和自动预览；只要有一次把生成内容当用户正文回收，
/// 表格就会被塞进一个整段预览当键名的怪行，再切几次就完全乱套（实际踩过）。
/// </summary>
internal static class HttpBodySwitchTests
{
    private const BindingFlags Priv = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Run(List<string> failures)
    {
        var panel = new HttpToolPanel();
        var grid = Field<KeyValueGrid>(panel, "_params");
        var box = Field<TextBox>(panel, "_bodyText");
        var radios = Field<RadioButton[]>(panel, "_bodyType");

        // 场景：POST + json，表格里只有一行 a=我是测试
        Field<ComboBox>(panel, "_method").SelectedIndex = 1;   // POST
        TypeRows(panel, grid, ("a", "我是测试"));
        Eq(failures, "json 首轮渲染", box.Text, """{"a":"我是测试"}""");

        // 断言：四种形态来回切 3 轮，表格始终是那一行，原文框始终是该形态的渲染结果
        HttpBodyType[] order = { HttpBodyType.Multipart, HttpBodyType.Form, HttpBodyType.None, HttpBodyType.Json };
        for (int round = 1; round <= 3; round++)
        {
            foreach (var kind in order)
            {
                Click(radios, kind);
                string rows = Keys(grid);
                if (rows != "a=我是测试@0")
                    failures.Add($"第 {round} 轮切到 {kind} 后表格变成 [{rows}]，切换过程把参数改坏了");
                switch (kind)
                {
                    case HttpBodyType.Json:
                        Eq(failures, $"第 {round} 轮 json 原文", box.Text, """{"a":"我是测试"}""");
                        break;
                    case HttpBodyType.Form:
                        Eq(failures, $"第 {round} 轮 form 原文", box.Text, "a=%E6%88%91%E6%98%AF%E6%B5%8B%E8%AF%95");
                        break;
                    case HttpBodyType.None:
                        Eq(failures, $"第 {round} 轮 none 原文", box.Text, "");
                        True(failures, $"第 {round} 轮 none 原文框应只读", box.IsReadOnly);
                        break;
                    default:
                        True(failures, $"第 {round} 轮多段式预览缺段名", box.Text.Contains("name=\"a\""));
                        True(failures, $"第 {round} 轮多段式原文框应只读", box.IsReadOnly);
                        break;
                }
                // 预览文本一旦被当成正文回收，下一轮就会冒出带 boundary 的键
                if (kind != HttpBodyType.Multipart && box.Text.Contains("wxdBoundary"))
                    failures.Add($"第 {round} 轮切到 {kind} 后原文框还留着 multipart 预览");
            }
        }

        // 场景：表单下粘进多行文本（表单本来就不可能有换行），切多段式时不许拆成怪行，要暂存
        Click(radios, HttpBodyType.Form);
        box.Text = "------wxdBoundary\r\nContent-Disposition: form-data; name=\"------wxdBoundary\r\n我是测试\r\n------wxdBoundary--";
        Click(radios, HttpBodyType.Multipart);
        Eq(failures, "多行原文切多段式后的表格", Keys(grid), "a=我是测试@0");
        True(failures, "多行原文切多段式后没地方放，应暂存", Field<string?>(panel, "_rawStash") != null);
        True(failures, "暂存后原文框换成表格的预览", box.Text.Contains("name=\"a\""));
        True(failures, "预览里不许出现被当成正文的整段文本", !box.Text.Contains("name=\"------wxdBoundary"));
        Click(radios, HttpBodyType.Form);
        True(failures, "切回表单要把暂存的原文放回框里", box.Text.Contains("name=\"------wxdBoundary"));

        // 场景：none 只清框不动表；切回来还能按行重排
        Click(radios, HttpBodyType.None);
        Click(radios, HttpBodyType.Multipart);
        Eq(failures, "none 切多段式后表格保留", Keys(grid), "a=我是测试@0");

        // 场景：查询表不参与请求体切换，切类型不能把查询参数卷进请求体
        var query = Field<KeyValueGrid>(panel, "_query");
        query.SetRows(new List<KeyValueGrid.RowData> { new("trace", "1") });
        Click(radios, HttpBodyType.Json);
        Eq(failures, "切类型后请求体表格", Keys(grid), "a=我是测试@0");
        Eq(failures, "切类型后查询表格", Keys(query), "trace=1@0");

        ParseRaw(failures, panel, grid, box, radios);
    }

    /// <summary>「解析成参数」：从别处粘来的整段原文要能一键拆成上面的键值行，坏输入不许动已有行。</summary>
    private static void ParseRaw(List<string> failures, object panel, KeyValueGrid grid, TextBox box, RadioButton[] radios)
    {
        True(failures, "原文工具条缺「解析成参数」按钮",
            Field<StackPanel>(panel, "_rawTools").Children.OfType<Button>()
                .Any(b => (b.Content as string) == "解析成参数"));

        // 粘一段带缩进的 JSON：解析成行，缩进原文保留不动
        Click(radios, HttpBodyType.Json);
        box.Text = "{\n    \"a\": \"测试\",\n    \"b\": \"3\",\n    \"c\": \"加\"\n}";
        Call(panel, "ParseRawIntoRows");
        Eq(failures, "缩进 JSON 解析成行", Keys(grid), "a=测试@0|b=3@0|c=加@0");
        Eq(failures, "解析后原文框保留缩进", box.Text, "{\n    \"a\": \"测试\",\n    \"b\": \"3\",\n    \"c\": \"加\"\n}");
        True(failures, "解析成功后不再以原文为准", !Field<bool>(panel, "_rawWins"));
        True(failures, "解析成功的状态提示", Status(panel).Contains("已把原文解析成 3 行参数"));

        // 在 JSON 形态下粘表单串：照样拆得开，并把框里的写法换成当前形态
        box.Text = "a=1&b=%E4%B8%AD";
        Call(panel, "ParseRawIntoRows");
        Eq(failures, "表单串在 json 形态下解析成行", Keys(grid), "a=1@0|b=中@0");
        Eq(failures, "跨形态解析后换成 json 写法", box.Text, """{"a":"1","b":"中"}""");

        // 解析不出等价键值（重名键）：保持原文优先，已有行不许被动掉
        box.Text = """{"a":1,"a":2}""";
        Call(panel, "ParseRawIntoRows");
        Eq(failures, "坏输入不许覆盖表格", Keys(grid), "a=1@0|b=中@0");
        True(failures, "坏输入保持原文优先", Field<bool>(panel, "_rawWins"));
        True(failures, "坏输入给出解析失败提示", Status(panel).Contains("解析不出"));

        // 多段式的框是自动预览，没有可解析的正文
        Click(radios, HttpBodyType.Multipart);
        Call(panel, "ParseRawIntoRows");
        True(failures, "多段式点解析要有提示", Status(panel).Contains("没有整段原文可解析"));
        Eq(failures, "多段式点解析不动表格", Keys(grid), "a=1@0|b=中@0");
    }

    /// <summary>走真实的单选钮事件链，不直接调内部方法，免得漏掉 Checked 顺序带来的副作用。</summary>
    private static void Click(RadioButton[] radios, HttpBodyType kind)
    {
        if (radios[(int)kind].IsChecked == true) return;
        radios[(int)kind].IsChecked = true;
    }

    /// <summary>
    /// 填行后按面板自己的约定重排原文：SetRows 属于程序回填、故意不触发 RowsChanged，
    /// 读档路径也是这么补一次 RenderBodyText 的，测试照同一条约定走。
    /// </summary>
    private static void TypeRows(object panel, KeyValueGrid grid, params (string Key, string Value)[] rows)
    {
        grid.SetRows(rows.Select(r => new KeyValueGrid.RowData(r.Key, r.Value)).ToList());
        panel.GetType().GetMethod("RenderBodyText", Priv)!.Invoke(panel, null);
    }

    private static string Keys(KeyValueGrid grid)
        => string.Join("|", grid.GetRows().Select(r => $"{r.Key}={r.Value}@{r.Depth}"));

    private static void Call(object panel, string method)
        => panel.GetType().GetMethod(method, Priv)!.Invoke(panel, null);

    /// <summary>状态栏文本（StatusText 声明在 ToolPanelBase，得沿继承链找）。</summary>
    private static string Status(object panel)
    {
        for (Type? t = panel.GetType(); t != null; t = t.BaseType)
            if (t.GetField("StatusText", Priv) is FieldInfo field)
                return ((TextBlock)field.GetValue(panel)!).Text;
        throw new InvalidOperationException("找不到 StatusText，状态提示没法断言");
    }

    private static T Field<T>(object target, string name)
    {
        for (Type? t = target.GetType(); t != null; t = t.BaseType)
            if (t.GetField(name, Priv)?.GetValue(target) is T typed) return typed;
        throw new InvalidOperationException($"{target.GetType().Name}.{name} 取不到");
    }

    private static void Eq(List<string> failures, string what, string actual, string expected)
    {
        if (actual != expected) failures.Add($"HTTP {what}：实际 [{Shorten(actual)}]，期望 [{Shorten(expected)}]");
    }

    private static void True(List<string> failures, string what, bool ok)
    {
        if (!ok) failures.Add("HTTP " + what);
    }

    private static string Shorten(string text)
        => text.Length <= 60 ? text : text[..30] + "…" + text[^10..];
}
