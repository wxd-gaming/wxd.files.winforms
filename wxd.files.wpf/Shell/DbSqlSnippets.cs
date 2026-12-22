using System;
using System.Windows.Controls;

namespace wxd.files.wpf
{
    internal sealed class DbSqlSnippet
    {
        public string Label { get; init; } = "";
        /// <summary>模板正文，«…» 标出的部分插入后会被选中，直接打字即可替换。</summary>
        public string Template { get; init; } = "";
    }

    internal sealed class DbSqlSnippetGroup
    {
        public string Name { get; init; } = "";
        public DbSqlSnippet[] Items { get; init; } = Array.Empty<DbSqlSnippet>();
    }

    /// <summary>SQL 常用片段：字符串、时间、时区（UTC 与本地互换）、空值条件、查询、写入、表操作七类。</summary>
    internal static class DbSqlSnippets
    {
        public static readonly DbSqlSnippetGroup[] Groups =
        {
            new()
            {
                Name = "字符串",
                Items = new[]
                {
                    Sn("模糊匹配（包含）", "«列» LIKE '%«关键字»%'"),
                    Sn("模糊匹配（前缀）", "«列» LIKE '«关键字»%'"),
                    Sn("CONCAT 拼接", "CONCAT(«a», ' ', b)"),
                    Sn("去首尾空格", "TRIM(«列»)")
                }
            },
            new()
            {
                Name = "字符串",
                Items = new[]
                {
                    Sn("替换文本", "REPLACE(«列», «'旧值'», '新值')"),
                    Sn("补零定长", "LPAD(«列», «4», '0')"),
                    Sn("分组拼接", "GROUP_CONCAT(«列» SEPARATOR ', ')"),
                    Sn("取子串", "SUBSTRING(«列», 1, «20»)")
                }
            },
            new()
            {
                Name = "时间",
                Items = new[]
                {
                    Sn("DATE_FORMAT 到日", "DATE_FORMAT(«列», '%Y-%m-%d')"),
                    Sn("DATE_FORMAT 到分", "DATE_FORMAT(«列», '%Y-%m-%d %H:%i')"),
                    Sn("DATE_FORMAT 到秒", "DATE_FORMAT(«列», '%Y-%m-%d %H:%i:%s')"),
                    Sn("日期紧凑串", "DATE_FORMAT(«列», '%Y%m%d%H%i%s')"),
                    Sn("文本转日期", "STR_TO_DATE(«'2026-01-01'», '%Y-%m-%d')")
                }
            },
            new()
            {
                Name = "时间",
                Items = new[]
                {
                    Sn("相差天数", "DATEDIFF(«a», «b»)")
                }
            },
            new()
            {
                Name = "时间",
                Items = new[]
                {
                    Sn("相差秒", "TIMESTAMPDIFF(SECOND, «a», «b»)")
                }
            },
            new()
            {
                Name = "时间",
                Items = new[]
                {
                    Sn("加减天数", "DATE_ADD(«NOW()», INTERVAL «7» DAY)"),
                    Sn("当天日期", "CURDATE()"),
                    Sn("当前时间", "NOW()"),
                    Sn("今天之内", "«列» >= CURDATE() AND «列» < CURDATE() + INTERVAL 1 DAY"),
                    Sn("取到年月", "DATE_FORMAT(«列», '%Y-%m')")
                }
            },
            new()
            {
                Name = "时区",
                Items = new[]
                {
                    // CONVERT_TZ 用具名时区（如 'Asia/Shanghai'）需要先导入 mysql 时区表；
                    // 偏移量写法（'+08:00'）不依赖时区表，所以默认给偏移量。
                    Sn("UTC 转本地（固定偏移）", "CONVERT_TZ(«列», '+00:00', «'+08:00'»)"),
                    Sn("UTC 转本地（按会话时区）", "CONVERT_TZ(«列», '+00:00', @@session.time_zone)"),
                    Sn("设置会话时区（偏移）", "SET time_zone = «'+08:00'»;"),
                    Sn("设置会话时区（具名，需时区表）", "SET time_zone = «'Asia/Shanghai'»;"),
                    Sn("UTC 转本地日期", "DATE(CONVERT_TZ(«列», '+00:00', «'+08:00'»))"),
                    Sn("UTC 转本地日期时间文本",
                        "DATE_FORMAT(CONVERT_TZ(«列», '+00:00', «'+08:00'»), '%Y-%m-%d %H:%i:%s')"),
                    Sn("本地转 UTC（写库用）", "CONVERT_TZ(«列», @@session.time_zone, '+00:00')"),
                    Sn("UTC 按天分组计数",
                        "SELECT DATE(CONVERT_TZ(«列», '+00:00', «'+08:00'»)) AS d, COUNT(*) AS cnt\nFROM «表»\nGROUP BY d\nORDER BY d;"),
                    Sn("UTC 落在某天之内",
                        "CONVERT_TZ(«列», '+00:00', «'+08:00'») >= «CURDATE()»\nAND CONVERT_TZ(«列», '+00:00', «'+08:00'») < «CURDATE()» + INTERVAL 1 DAY"),
                    Sn("Unix 秒转本地时间", "FROM_UNIXTIME(«列»)"),
                    Sn("Unix 毫秒转本地时间", "FROM_UNIXTIME(«列» / 1000)"),
                    Sn("Unix 秒转 UTC 时间", "TIMESTAMPADD(SECOND, «列», '1970-01-01 00:00:00')"),
                    Sn("ISO8601（UTC）文本转日期",
                        "STR_TO_DATE(«'2026-01-01T08:30:00Z'», '%Y-%m-%dT%H:%i:%sZ')"),
                    Sn("查时区与当前时间",
                        "SELECT @@global.time_zone AS global_tz, @@session.time_zone AS session_tz,\n       NOW() AS local_now, UTC_TIMESTAMP() AS utc_now;"),
                    Sn("查时区表是否已导入", "SELECT COUNT(*) AS tz_names FROM mysql.time_zone_name;")
                }
            },
            new()
            {
                Name = "条件",
                Items = new[]
                {
                    Sn("IFNULL 兜底", "IFNULL(«列», «''»)")
                }
            },
            new()
            {
                Name = "条件",
                Items = new[]
                {
                    Sn("COALESCE 多兜底", "COALESCE(«a», «b», '')"),
                    Sn("NULLIF 置空", "NULLIF(«列», '')"),
                    Sn("CASE 二分", "CASE WHEN «条件» THEN 1 ELSE 0 END"),
                    Sn("CASE 枚举映射", "CASE «列»\n    WHEN «1» THEN '一'\n    WHEN 2 THEN '二'\n    ELSE '其他'\nEND"),
                    Sn("IS NOT NULL", "«列» IS NOT NULL"),
                    Sn("IN 列表", "«列» IN («1», 2, 3)"),
                    Sn("BETWEEN 区间", "«列» BETWEEN «'起'» AND '止'")
                }
            },
            new()
            {
                Name = "查询",
                Items = new[]
                {
                    Sn("分页查询", "SELECT * FROM «表» ORDER BY id LIMIT 100 OFFSET 0;")
                }
            },
            new()
            {
                Name = "查询",
                Items = new[]
                {
                    Sn("统计行数", "SELECT COUNT(*) AS cnt FROM «表»;"),
                    Sn("分组计数", "SELECT «列», COUNT(*) AS cnt\nFROM «表»\nGROUP BY «列»\nHAVING COUNT(*) > 1\nORDER BY cnt DESC;"),
                    Sn("两表左连", "SELECT a.*, b.*\nFROM «表1» a\nLEFT JOIN «表2» b ON a.«列» = b.列;"),
                    Sn("IN 子查询", "SELECT *\nFROM «表»\nWHERE «列» IN (SELECT «列» FROM «另一表»);"),
                    Sn("执行计划", "EXPLAIN SELECT * FROM «表» WHERE «条件»;")
                }
            },
            new()
            {
                Name = "写入",
                Items = new[]
                {
                    Sn("INSERT 一行", "INSERT INTO «表» (`«列1»`, `«列2»`) VALUES (1, 'x');")
                }
            },
            new()
            {
                Name = "写入",
                Items = new[]
                {
                    Sn("UPDATE（带 WHERE）", "UPDATE «表» SET «列» = «值» WHERE id = 1;"),
                    Sn("DELETE（带 WHERE）", "DELETE FROM «表» WHERE id = 1;"),
                    Sn("INSERT ... SELECT", "INSERT INTO «目标表» (`«列1»`)\nSELECT «列1»\nFROM «来源表»;")
                }
            },
            new()
            {
                Name = "表操作",
                Items = new[]
                {
                    Sn("查看建表语句", "SHOW CREATE TABLE «表»;"),
                    Sn("查看列", "DESC «表»;"),
                    Sn("加列", "ALTER TABLE «表» ADD COLUMN `«列»` VARCHAR(255) NULL COMMENT '';"),
                    Sn("改列", "ALTER TABLE «表» MODIFY COLUMN `«列»` VARCHAR(255) NOT NULL;"),
                    Sn("加索引", "ALTER TABLE «表» ADD INDEX `«idx_列»` (`«列»`);"),
                    Sn("复制表（结构+数据）", "CREATE TABLE «新表» LIKE «表»;\nINSERT INTO «新表» SELECT * FROM «表»;")
                }
            }
        };

        private static DbSqlSnippet Sn(string label, string template)
            => new() { Label = label, Template = template };

        /// <summary>去掉 «» 标记，返回插入文本和第一段要选中的范围（没有标记时长度为 0）。</summary>
        public static (string Text, int SelectStart, int SelectLength) Expand(string template)
        {
            var buffer = new System.Text.StringBuilder((template ?? "").Length);
            int selectStart = -1;
            int selectEnd = -1;
            foreach (char ch in template ?? "")
            {
                if (ch == '«')
                {
                    if (selectStart < 0) selectStart = buffer.Length;
                    continue;
                }
                if (ch == '»')
                {
                    if (selectStart >= 0 && selectEnd < 0) selectEnd = buffer.Length;
                    continue;
                }
                buffer.Append(ch);
            }
            if (selectStart < 0) return (buffer.ToString(), 0, 0);
            if (selectEnd < selectStart) selectEnd = selectStart;
            return (buffer.ToString(), selectStart, selectEnd - selectStart);
        }

        /// <summary>
        /// 生成「插入片段」菜单项：同名分类合并成一个子菜单，条目按声明顺序排列。
        /// 每次调用都建新对象，工具栏与右键可以各拿一份。
        /// </summary>
        public static MenuItem BuildMenu(DbSqlEditor editor)
        {
            var root = new MenuItem { Header = "插入片段" };
            MenuItem? current = null;
            foreach (var group in Groups)
            {
                if (current == null || (string)current.Header != group.Name)
                {
                    current = new MenuItem { Header = group.Name };
                    root.Items.Add(current);
                }
                foreach (var snippet in group.Items)
                {
                    var leaf = new MenuItem { Header = snippet.Label, ToolTip = snippet.Template };
                    string template = snippet.Template;
                    leaf.Click += (_, _) => editor.InsertSnippet(template);
                    current.Items.Add(leaf);
                }
            }
            return root;
        }
    }
}
