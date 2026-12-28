extern alias httpplugin;

using System.Text;
using wxd.files.winforms;
using HttpBodyType = httpplugin::wxd.files.winforms.HttpBodyType;
using HttpParamKind = httpplugin::wxd.files.winforms.HttpParamKind;
using HttpParamRow = httpplugin::wxd.files.winforms.HttpParamRow;
using HttpToolEngine = httpplugin::wxd.files.winforms.HttpToolEngine;
using SavedHttpRequest = httpplugin::wxd.files.winforms.SavedHttpRequest;

namespace wxd.files.wpf.TableTests;

/// <summary>
/// HTTP 参数换算的回归。切类型、原文回填表格都建立在「解析 → 重组 → 比对」这条无损链上，
/// 任何一环松了都会把用户写的东西偷偷改掉，所以每条断言都直接看最终报文文本。
/// </summary>
internal static class HttpParamTests
{
    private static readonly Encoding Utf8 = Encoding.UTF8;
    private static readonly Encoding Gbk = HttpToolEngine.GetEncoding("GBK");

    public static void Run(List<string> failures)
    {
        FormRows(failures);
        JsonNesting(failures);
        LosslessParse(failures);
        PercentCodec(failures);
        UrlQuery(failures);
        ArchiveShape(failures);
    }

    /// <summary>表单/查询串：解析要还原 + 与 %XX，重组要按所选编码自动转义（防「form-data 没 urlencode」）。</summary>
    private static void FormRows(List<string> failures)
    {
        var flat = HttpToolEngine.ParseForm("a=1&b=%E4%B8%AD&c=d+e", Utf8);
        Eq(failures, "表单解析行", Rows(flat), "a=1@0|b=中@0|c=d e@0");
        Eq(failures, "表单重组自动转义", HttpToolEngine.BuildFormBody(flat, Utf8), "a=1&b=%E4%B8%AD&c=d%20e");

        var nested = HttpToolEngine.ParseForm("user[name]=x&user[age]=1&top=2", Utf8);
        Eq(failures, "括号键归组", Rows(nested), "user=@0|name=x@1|age=1@1|top=2@0");
        Eq(failures, "组行还原成括号键", HttpToolEngine.BuildFormBody(nested, Utf8),
            "user%5Bname%5D=x&user%5Bage%5D=1&top=2");

        // 中文键值走 GBK 时不能按 UTF-8 转义，否则老游戏服解出来是乱码
        var cn = new List<HttpParamRow> { new("k", "中文") };
        Eq(failures, "GBK 表单转义", HttpToolEngine.BuildFormBody(cn, Gbk), "k=%D6%D0%CE%C4");
        Eq(failures, "UTF-8 表单转义", HttpToolEngine.BuildBody(HttpBodyType.Form, cn, Utf8), "k=%E4%B8%AD%E6%96%87");

        // 同名键要保留多份，表单允许重复字段
        var dup = HttpToolEngine.ParseForm("tag=1&tag=2", Utf8);
        Eq(failures, "同名键保留多份", HttpToolEngine.BuildFormBody(dup, Utf8), "tag=1&tag=2");
    }

    /// <summary>JSON：平铺括号键与解析出的缩进行都得嵌一层，值类型按原类型写回（防 1 变 "1"）。</summary>
    private static void JsonNesting(List<string> failures)
    {
        Eq(failures, "平铺括号键嵌套",
            HttpToolEngine.BuildJsonBody(new List<HttpParamRow> { new("user[addr][city]", "杭州") }),
            """{"user":{"addr":{"city":"杭州"}}}""");

        var rows = HttpToolEngine.ParseJsonBody("""{"u":{"n":"x"},"k":1,"b":true,"z":null,"arr":[1,2],"e":{}}""");
        if (rows == null)
        {
            failures.Add("JSON 对象解析返回 null，切类型时表格会空掉");
            return;
        }
        Eq(failures, "JSON 拆行", Rows(rows), "u=@0|n=x@1|k=1@0#Number|b=true@0#Bool|z=@0#Null|arr=[1,2]@0#Json|e={}@0#Json");
        Eq(failures, "JSON 原类型还原", HttpToolEngine.BuildJsonBody(rows),
            """{"u":{"n":"x"},"k":1,"b":true,"z":null,"arr":[1,2],"e":{}}""");

        // 手填的行没有类型，一律按字符串发，不能把订单号 007 猜成数字
        Eq(failures, "手填值按字符串", HttpToolEngine.BuildJsonBody(new List<HttpParamRow> { new("a", "1") }), """{"a":"1"}""");
        // 同层重名 JSON 本来就不该有，按最后一次写，不留两份
        Eq(failures, "重名后者覆盖", HttpToolEngine.BuildJsonBody(new List<HttpParamRow> { new("a", "1"), new("a", "2") }), """{"a":"2"}""");
        Eq(failures, "数组写法整串当键", HttpToolEngine.BuildJsonBody(new List<HttpParamRow> { new("a[]", "1") }), """{"a[]":"1"}""");
        Eq(failures, "键名拆段", string.Join("/", HttpToolEngine.SplitKey("user[addr][city]")), "user/addr/city");
    }

    /// <summary>无损判定：换得回去才回填表格，换不回去保持原文优先（防「自动转换」吃掉手写内容）。</summary>
    private static void LosslessParse(List<string> failures)
    {
        True(failures, "合法 JSON 判为可无损转换",
            HttpToolEngine.TryParseBody("""{"a":1,"b":"x"}""", HttpBodyType.Json, Utf8, out var json) && json.Count == 2);
        // 重名键在表格里只能留一份，换成表格就少一个键，这种原文宁可原样发
        True(failures, "重名键 JSON 不换进表格",
            !HttpToolEngine.TryParseBody("""{"a":1,"a":2}""", HttpBodyType.Json, Utf8, out _));
        // 切类型时也不许退而去按表单拆 JSON：整串会变成一个怪键
        True(failures, "换键失败的 JSON 不许按表单拆",
            !HttpToolEngine.TryParseBodyAny("""{"a":1,"a":2}""", Utf8, out _));
        True(failures, "合法 JSON 切表单仍按 JSON 拆行",
            HttpToolEngine.TryParseBodyAny("""{"a":1,"b":"x"}""", Utf8, out var cross) && cross.Count == 2);
        True(failures, "表单 + 与 %20 等价可转换",
            HttpToolEngine.TryParseBody("c=d+e", HttpBodyType.Form, Utf8, out var sp) && HttpToolEngine.BuildFormBody(sp, Utf8) == "c=d%20e");
        True(failures, "空原文等价于无参数",
            HttpToolEngine.TryParseBody("   ", HttpBodyType.Json, Utf8, out var empty) && empty.Count == 0);

        True(failures, "坏 JSON 必须判为不可转换",
            !HttpToolEngine.TryParseBody("""{"a":1""", HttpBodyType.Json, Utf8, out _));
        True(failures, "非对象根必须判为不可转换",
            !HttpToolEngine.TryParseBody("[1,2]", HttpBodyType.Json, Utf8, out _));
        True(failures, "多段式没有原文解析，只能由键值行表达",
            !HttpToolEngine.TryParseBody("a=1", HttpBodyType.Multipart, Utf8, out _));

        // 切类型时原文形态未知：JSON、表单各试一次，谁无损用谁
        True(failures, "任意形态识别 JSON",
            HttpToolEngine.TryParseBodyAny("""{"a":1}""", Utf8, out var anyJson) && anyJson.Count == 1);
        True(failures, "任意形态识别表单",
            HttpToolEngine.TryParseBodyAny("a=1&b=%E4%B8%AD", Utf8, out var anyForm) && Rows(anyForm) == "a=1@0|b=中@0");
        True(failures, "无键名的片段不许被静默丢弃",
            !HttpToolEngine.TryParseBody("=1&b=2", HttpBodyType.Form, Utf8, out _));
        True(failures, "只转义不丢内容的签名串可转换",
            HttpToolEngine.TryParseBody("sign=%", HttpBodyType.Form, Utf8, out var sign) && sign.Count == 1);
        Eq(failures, "百分号转义还原", HttpToolEngine.BuildFormBody(sign, Utf8), "sign=%25");
    }

    /// <summary>转义/反解：多字节必须整段按编码转字节，逐字符会把 GBK 双字节拆坏。</summary>
    private static void PercentCodec(List<string> failures)
    {
        Eq(failures, "保留字符不转义", HttpToolEngine.PercentEncode("a-Z_0.~", Utf8), "a-Z_0.~");
        Eq(failures, "保留字符之外的转义", HttpToolEngine.PercentEncode("a b&=中", Utf8), "a%20b%26%3D%E4%B8%AD");
        Eq(failures, "反解 + 当空格", HttpToolEngine.PercentDecode("a+b%20c", Utf8), "a b c");
        Eq(failures, "UTF-8 往返", HttpToolEngine.PercentDecode(HttpToolEngine.PercentEncode("参数=值&x", Utf8), Utf8), "参数=值&x");
        Eq(failures, "GBK 往返", HttpToolEngine.PercentDecode(HttpToolEngine.PercentEncode("中文值", Gbk), Gbk), "中文值");
        Eq(failures, "残缺 % 不当转义吃字符", HttpToolEngine.PercentDecode("100%ok", Utf8), "100%ok");
    }

    /// <summary>查询表拼 URL：已有 ? 续接、# 片段留在末尾、拆回去要能对得上。</summary>
    private static void UrlQuery(List<string> failures)
    {
        var rows = new List<HttpParamRow> { new("a", "1"), new("b", "中") };
        Eq(failures, "无查询串时补 ?", HttpToolEngine.BuildUrl("https://x/api", rows, Utf8), "https://x/api?a=1&b=%E4%B8%AD");
        Eq(failures, "已有查询串续 &", HttpToolEngine.BuildUrl("https://x/api?t=9", rows, Utf8), "https://x/api?t=9&a=1&b=%E4%B8%AD");
        Eq(failures, "片段留在末尾", HttpToolEngine.BuildUrl("https://x/api?p=1#/tab", rows, Utf8), "https://x/api?p=1&a=1&b=%E4%B8%AD#/tab");
        True(failures, "无参数不动 URL", HttpToolEngine.BuildUrl("https://x/api#/tab", new List<HttpParamRow>(), Utf8) == "https://x/api#/tab");

        var split = HttpToolEngine.SplitQuery("https://x/api?a=1&b=%E4%B8%AD#/f", Utf8);
        Eq(failures, "拆走查询串后的 URL", split.Key, "https://x/api#/f");
        Eq(failures, "拆出的参数行", Rows(split.Value), "a=1@0|b=中@0");
        Eq(failures, "拆完再拼回去", HttpToolEngine.BuildUrl(split.Key, split.Value, Utf8), "https://x/api?a=1&b=%E4%B8%AD#/f");
        var bare = HttpToolEngine.SplitQuery("https://x/api", Utf8);
        Eq(failures, "无查询串拆出不改 URL", bare.Key, "https://x/api");
        True(failures, "无查询串拆出空表", bare.Value.Count == 0);
    }

    /// <summary>存档：新字段要能往返，旧档只有 ContentType / BodyFormat 时也得落到正确的单选态。</summary>
    private static void ArchiveShape(List<string> failures)
    {
        foreach (HttpBodyType type in Enum.GetValues<HttpBodyType>())
            Eq(failures, $"形态短名往返 {type}",
                HttpToolEngine.ResolveBodyType(HttpToolEngine.BodyTypeKey(type), null, null).ToString(), type.ToString());

        Eq(failures, "旧档按 ContentType 认表单",
            HttpToolEngine.ResolveBodyType(null, "application/x-www-form-urlencoded", "JSON").ToString(), HttpBodyType.Form.ToString());
        Eq(failures, "旧档无 ContentType 按 BodyFormat",
            HttpToolEngine.ResolveBodyType(null, "", "Form").ToString(), HttpBodyType.Form.ToString());
        Eq(failures, "旧档 GET 无类型落 JSON 单选",
            HttpToolEngine.ResolveBodyType(null, null, null).ToString(), HttpBodyType.Json.ToString());
        Eq(failures, "自定义 Content-Type 不算内置形态",
            HttpToolEngine.ResolveBodyType(null, "text/xml", null).ToString(), HttpBodyType.None.ToString());

        var entry = new SavedHttpRequest
        {
            Name = "登录",
            Method = "POST",
            Url = "https://x/api",
            ContentType = "application/json",
            BodyType = HttpToolEngine.BodyTypeKey(HttpBodyType.Json),
            BodyIsRaw = true,
            Encoding = "GBK",
            QueryParams = new[] { new[] { "trace", "1" } },
            BodyParams = new[] { new[] { "user", "", "0", "Text", "text" }, new[] { "name", "小明", "1", "Text", "text" } },
            Body = """{"user":{"name":"小明"}}"""
        };
        var loaded = HttpToolEngine.DeserializeRequests(HttpToolEngine.SerializeRequests(new[] { entry }));
        True(failures, "存档往返丢条目", loaded.Count == 1);
        var back = loaded[0];
        Eq(failures, "存档形态", back.BodyType ?? "", "json");
        Eq(failures, "存档原文优先标记", (back.BodyIsRaw ?? false).ToString(), "True");
        Eq(failures, "存档编码", back.Encoding ?? "", "GBK");
        Eq(failures, "存档查询行", back.QueryParams is { Length: > 0 } ? back.QueryParams[0][1] : "", "1");
        Eq(failures, "存档请求体层级", Rows2(back.BodyParams), "user=@0|name=小明@1");
        Eq(failures, "存档原文", back.Body ?? "", """{"user":{"name":"小明"}}""");

        // 旧档：只有 Params + ContentType，读回来不能是 null 引用
        var legacy = HttpToolEngine.DeserializeRequests(
            """[{"Name":"旧档","Method":"POST","Url":"https://x","ContentType":"application/x-www-form-urlencoded","BodyFormat":"Form","Params":[["a","1"]]}]""")[0];
        Eq(failures, "旧档形态推断",
            HttpToolEngine.ResolveBodyType(legacy.BodyType, legacy.ContentType, legacy.BodyFormat).ToString(), HttpBodyType.Form.ToString());
        Eq(failures, "旧档参数回落 Params", Rows2(legacy.Params), "a=1@0");
        True(failures, "旧档新字段为空不报错", legacy.QueryParams == null && legacy.BodyType == null && legacy.BodyIsRaw == null);
    }

    private static string Rows(IEnumerable<HttpParamRow> rows)
        => string.Join("|", rows.Select(r => $"{r.Key}={r.Value}@{r.Depth}"
            + (r.Kind == HttpParamKind.Text ? "" : "#" + r.Kind)
            + (r.IsFile ? "#file" : "")));

    private static string Rows2(string[][]? rows)
        => rows == null ? "" : string.Join("|", rows.Select(r => $"{r[0]}={r.GetValue(1) as string ?? ""}@{(r.Length > 2 && int.TryParse(r[2], out int d) ? d : 0)}"));

    private static void Eq(List<string> failures, string what, string actual, string expected)
    {
        if (actual != expected) failures.Add($"HTTP {what}：实际 [{actual}]，期望 [{expected}]");
    }

    private static void True(List<string> failures, string what, bool ok)
    {
        if (!ok) failures.Add("HTTP " + what + " 断言未通过");
    }
}
