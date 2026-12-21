using wxd.files.winforms;

namespace wxd.files.wpf.TableTests;

/// <summary>数据库工具纯逻辑回归：SQL 格式化与历史脱敏。</summary>
internal static class DbSqlTests
{
    public static void Run(List<string> failures)
    {
        // 关键字大写 + 子句换行 + 逗号间距
        string basic = DbSqlFormatter.Format("select a,b from t where a=1 and b>2 order by a");
        Check(failures, basic.Contains("SELECT") && basic.Contains("FROM") && basic.Contains("WHERE"),
            "格式化未把关键字大写：" + Escape(basic));
        Check(failures, basic.Contains("a, b"), "逗号后应补空格：" + Escape(basic));
        Check(failures, basic.Contains("\nFROM") && basic.Contains("\nWHERE") && basic.Contains("\nORDER BY"),
            "子句应换行：" + Escape(basic));

        // 字符串、注释、反引号标识符原样保留
        string literals = DbSqlFormatter.Format("select 'a  b',\"c\",`my col` from t -- tail\n");
        Check(failures, literals.Contains("'a  b'") && literals.Contains("\"c\"") && literals.Contains("`my col`"),
            "字面量或反引号标识符被改动：" + Escape(literals));
        Check(failures, literals.Contains("-- tail"), "行注释丢失：" + Escape(literals));

        // 运算符之间必须留空，避免拼出新的记号
        string minus = DbSqlFormatter.Format("select 1 - -2");
        Check(failures, minus.Contains("- -2"), "一元负号被合并：" + Escape(minus));

        // 科学计数法不能拆开
        string exp = DbSqlFormatter.Format("select 1e-5");
        Check(failures, exp.Contains("1e-5"), "科学计数法被拆开：" + Escape(exp));

        // 函数调用紧贴左括号
        string func = DbSqlFormatter.Format("select count(*) , left(name,3) from t");
        Check(failures, func.Contains("count(*)"), "函数名与左括号之间多了空格：" + Escape(func));

        // 幂等：再格式化一次结果不变
        string once = DbSqlFormatter.Format(basic);
        string twice = DbSqlFormatter.Format(once);
        Check(failures, once == twice, "格式化不幂等：" + Escape(once) + " => " + Escape(twice));

        // 空输入原样返回
        Check(failures, DbSqlFormatter.Format("") == "", "空串应原样返回");

        // 历史脱敏：字符串与数字替换成 ?，注释与反引号保留
        string masked = DbHistoryStore.MaskLiterals(
            "select * from `t` where name='abc' and id=123 -- keep 'x'");
        Check(failures, masked.Contains("`t`"), "反引号标识符被脱敏：" + masked);
        Check(failures, masked.Contains("name='?'"), "字符串未脱敏：" + masked);
        Check(failures, masked.Contains("id=?"), "数字未脱敏：" + masked);
        Check(failures, masked.Contains("-- keep 'x'"), "注释内容被脱敏：" + masked);
    }

    private static void Check(List<string> failures, bool ok, string message)
    {
        if (!ok) failures.Add(message);
    }

    private static string Escape(string? value)
    {
        var builder = new System.Text.StringBuilder("\"");
        foreach (char c in value ?? "")
        {
            if (c == '\r') builder.Append("\\r");
            else if (c == '\n') builder.Append("\\n");
            else builder.Append(c);
        }
        return builder.Append('"').ToString();
    }
}
