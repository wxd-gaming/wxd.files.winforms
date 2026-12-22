using System.Data;
using System.IO;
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

        // 脚本拆批：分号 / DELIMITER / GO；字符串与注释里的分隔符不拆；只有注释的批次不产出
        string dir = Path.Combine(Path.GetTempPath(), "wxd-db-sql-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string script = Path.Combine(dir, "script.sql");
        try
        {
            File.WriteAllText(script,
                "select 1;\n" +
                "select 'a;b';\n" +
                "-- 注释 ; 不拆\n" +
                "DELIMITER $$\n" +
                "create procedure p() begin select 1; select 2; end$$\n" +
                "DELIMITER ;\n" +
                "select 3\n" +
                "GO\n" +
                "select 4;\n");
            var batches = DbSqlScriptReader.ReadBatches(script).ToList();
            Check(failures, batches.Count == 5, "脚本拆批数量应为 5，实际 " + batches.Count);
            if (batches.Count == 5)
            {
                Check(failures, batches[0].Sql == "select 1" && batches[0].Line == 1,
                    "第 1 批不对：" + batches[0].Sql + " @" + batches[0].Line);
                Check(failures, batches[1].Sql == "select 'a;b'" && batches[1].Line == 2,
                    "字符串内的分号被拆开：" + batches[1].Sql);
                Check(failures, batches[2].Line == 5 && batches[2].Sql.Contains("select 1; select 2;"),
                    "DELIMITER 未生效：" + batches[2].Sql + " @" + batches[2].Line);
                Check(failures, batches[3].Sql == "select 3" && batches[3].Line == 7,
                    "GO 未拆批：" + batches[3].Sql + " @" + batches[3].Line);
                Check(failures, batches[4].Sql == "select 4" && batches[4].Line == 9,
                    "末批不对：" + batches[4].Sql + " @" + batches[4].Line);
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
        // 导入 SQL 拼装：库表名与列名反引号转义、空单元格写 NULL、行间逗号分隔
        string head = DbImportSql.BuildInsertHead("db", "t", new[] { "id", "na`me" });
        Check(failures, head == "INSERT INTO `db`.`t` (`id`, `na``me`) VALUES\n",
            "导入语句头不对：" + Escape(head));

        var sb = new System.Text.StringBuilder(head);
        DbImportSql.AppendRow(sb, new[] { "1", "a'b", "" }, new[] { 0, 1, 2 }, true, false);
        DbImportSql.AppendRow(sb, new[] { "2", "c" }, new[] { 0, 1, 2 }, true, true);
        string rows = sb.ToString();
        Check(failures, rows.Contains("('1', 'a''b', NULL)"), "首行字面量或 NULL 不对：" + Escape(rows));
        Check(failures, rows.Contains("),\n('2', 'c', NULL)"), "续行缺逗号或越界列没当空处理：" + Escape(rows));

        var keep = new System.Text.StringBuilder();
        DbImportSql.AppendRow(keep, new[] { "" }, new[] { 0 }, false, false);
        Check(failures, keep.ToString() == "('')", "关闭空转 NULL 时应写空串：" + Escape(keep.ToString()));

        Check(failures, DbImportSql.ToLiteral("a\\b", false) == "'a\\\\b'",
            "反斜杠未转义：" + DbImportSql.ToLiteral("a\\b", false));
        Check(failures, DbImportSql.HasDuplicateTarget(new[] { "a", "A" }),
            "忽略大小写的重复目标列应被识别");
        Check(failures, !DbImportSql.HasDuplicateTarget(new[] { "a", "b" }), "不同列不应判重复");

        // 结果集复制为 INSERT / JSON：表名缺省用占位名，库表名反引号转义，NULL 与数值按类型输出
        var sample = new DbQueryResult
        {
            Columns = new List<DbResultColumn>
            {
                new() { Name = "id" },
                new() { Name = "na`me" }
            },
            Rows = new List<object?[]>
            {
                new object?[] { 1, "a'b" },
                new object?[] { 2, DBNull.Value }
            }
        };

        string insertPlaceholder = DbExport.ToInsert(sample, "");
        Check(failures, insertPlaceholder.Contains("INSERT INTO `table` (`id`, `na``me`) VALUES"),
            "未指定表名时应写占位表名：" + Escape(insertPlaceholder));
        Check(failures, insertPlaceholder.Contains("(1, 'a''b')") && insertPlaceholder.Contains("(2, NULL)"),
            "INSERT 行字面量不对：" + Escape(insertPlaceholder));
        Check(failures, insertPlaceholder.StartsWith("-- 2 行"),
            "INSERT 应带行数注释：" + Escape(insertPlaceholder));

        string insertQualified = DbExport.ToInsert(sample, "db.t");
        Check(failures, insertQualified.Contains("INSERT INTO `db`.`t`"),
            "库表名应分别加反引号：" + Escape(insertQualified));

        string json = DbExport.ToJson(sample);
        Check(failures, json.Contains("\"id\": 1") && json.Contains("\"na`me\": \"a'b\"") &&
                       json.Contains("\"na`me\": null"),
            "JSON 输出不对：" + Escape(json));

        // SQL 片段：模板展开后不能残留 «»，且第一处占位被选中；时区分组要覆盖 UTC 转日期
        bool hasTimezoneGroup = false;
        foreach (var group in DbSqlSnippets.Groups)
        {
            if (group.Name == "时区") hasTimezoneGroup = true;
            foreach (var snippet in group.Items)
            {
                (string text, int start, int length) = DbSqlSnippets.Expand(snippet.Template);
                Check(failures, text.IndexOf('«') < 0 && text.IndexOf('»') < 0,
                    $"片段「{snippet.Label}」展开后仍有占位标记：" + Escape(text));
                Check(failures, start >= 0 && start + length <= text.Length,
                    $"片段「{snippet.Label}」的选中范围越界：" + Escape(text));
            }
        }
        Check(failures, hasTimezoneGroup, "应存在「时区」片段分组");

        (string utcText, int utcStart, int utcLength) =
            DbSqlSnippets.Expand("CONVERT_TZ(«列», '+00:00', «'+08:00'»)");
        Check(failures, utcText == "CONVERT_TZ(列, '+00:00', '+08:00')",
            "UTC 转本地片段展开不对：" + Escape(utcText));
        Check(failures, utcStart == 11 && utcLength == 1,
            $"应选中第一处占位「列」，实际 start={utcStart} length={utcLength}");

        // 查询库：同名覆盖、改名拒绝重名、删除、默认名生成
        string savedDir = Path.Combine(Path.GetTempPath(), "wxd-db-saved-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(savedDir);
        try
        {
            var store = new DbSavedQueryStore(Path.Combine(savedDir, "saved.json"));
            Check(failures, store.Load().Items.Count == 0, "查询库初始应为空");

            Check(failures, store.Add(new DbSavedQuery { Name = "A", Sql = "select 1" },
                    out _, out bool firstOverwritten) && !firstOverwritten,
                "首次保存不应算覆盖");
            Check(failures, store.Add(new DbSavedQuery { Name = "a", Sql = "select 2" },
                    out _, out bool secondOverwritten) && secondOverwritten,
                "忽略大小写的同名保存应覆盖");
            Check(failures, store.Load().Items.Count == 1, "同名覆盖后应仍只有一条");
            Check(failures, store.Load().Items[0].Sql == "select 2", "同名保存应更新 SQL");

            string id = store.Load().Items[0].Id;
            Check(failures, store.Add(new DbSavedQuery { Name = "C", Sql = "select 3" }, out _, out _),
                "第二条保存应成功");
            Check(failures, !store.Rename(id, "c", out string renameError) &&
                           renameError.Contains("同名"),
                "改名撞名应被拒绝：" + renameError);
            Check(failures, store.Rename(id, "B", out _), "改名到未占用的名字应成功");
            Check(failures, store.Load().Items.Exists(i => i.Name == "B"), "改名未落盘");

            Check(failures, store.Remove(id, out _) && store.Load().Items.Count == 1, "删除未生效");
        }
        finally
        {
            try { Directory.Delete(savedDir, true); } catch { }
        }

        Check(failures, DbSavedQueryStore.SuggestName("  -- 注释\nSELECT * FROM t") == "SELECT * FROM t",
            "默认名应取第一行有效 SQL：" + DbSavedQueryStore.SuggestName("  -- 注释\nSELECT * FROM t"));
        Check(failures, DbSavedQueryStore.SuggestName("   \n\n") == "未命名查询", "空 SQL 的默认名不对");

        // 页签快照往返：SQL 文本、表/视图定位、超大文本只记位置、选中下标都要原样读回
        string stateDir = Path.Combine(Path.GetTempPath(), "wxd-db-state-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stateDir);
        try
        {
            var stateStore = new DbUiStateStore(Path.Combine(stateDir, "ui-state.json"));
            var state = new DbUiState
            {
                ActiveTabIndex = 2,
                Tabs = new List<DbTabState>
                {
                    new() { Kind = "sql", Sql = "select 1" },
                    new() { Kind = "table", Database = "db", Table = "t" },
                    new() { Kind = "view", Database = "db", Table = "v", IsView = true },
                    new() { Kind = "sql", Sql = "", SqlOmitted = true },
                    new() { Kind = "list", Database = "db" }
                }
            };
            Check(failures, stateStore.Save(state, out string saveError), "界面状态保存失败：" + saveError);
            DbUiState loaded = stateStore.Load();
            Check(failures, loaded.ActiveTabIndex == 2, $"选中页签下标应读回 2，实际 {loaded.ActiveTabIndex}");
            Check(failures, loaded.Tabs.Count == 5, $"页签快照应读回 5 条，实际 {loaded.Tabs.Count}");
            if (loaded.Tabs.Count == 5)
            {
                Check(failures, loaded.Tabs[0].Sql == "select 1", "SQL 页签文本未读回");
                Check(failures, loaded.Tabs[1].Kind == "table" && loaded.Tabs[1].Table == "t", "表页签定位未读回");
                Check(failures, loaded.Tabs[2].IsView, "视图页签标记未读回");
                Check(failures, loaded.Tabs[3].SqlOmitted && loaded.Tabs[3].Sql.Length == 0,
                    "超大文本应只记位置不记内容");
                Check(failures, loaded.Tabs[4].Kind == "list" && loaded.Tabs[4].Database == "db", "库列表页签未读回");
            }
        }
        finally
        {
            try { Directory.Delete(stateDir, true); } catch { }
        }

        // 语句模板：列清单转义、值用 ? 占位、自增列不出现、有主键按主键定位、无主键给警告
        var cols = new List<DbColumnInfo>
        {
            new() { Name = "id", Key = "PRI", Extra = "auto_increment" },
            new() { Name = "na`me" },
            new() { Name = "age" }
        };

        string tplSelect = DbStatementTemplates.Select("db", "t", cols);
        Check(failures, tplSelect.Contains("SELECT\n  `id`,\n  `na``me`,\n  `age`\nFROM `db`.`t`\nLIMIT 100;"),
            "SELECT 模板不对：" + Escape(tplSelect));

        string tplInsert = DbStatementTemplates.Insert("db", "t", cols);
        Check(failures, tplInsert == "INSERT INTO `db`.`t` (`na``me`, `age`)\nVALUES (?, ?);\n",
            "INSERT 模板不对（自增列应被排除）：" + Escape(tplInsert));

        string tplUpdate = DbStatementTemplates.Update("db", "t", cols);
        Check(failures, tplUpdate.Contains("UPDATE `db`.`t`\nSET\n  `na``me` = ?,\n  `age` = ?\nWHERE\n  `id` = ?;"),
            "UPDATE 模板不对（主键应只在 WHERE 出现）：" + Escape(tplUpdate));
        Check(failures, !tplUpdate.Contains("没有主键"), "有主键时不应带警告：" + Escape(tplUpdate));

        string tplDelete = DbStatementTemplates.Delete("db", "t", cols);
        Check(failures, tplDelete == "DELETE FROM `db`.`t`\nWHERE\n  `id` = ?;\n",
            "DELETE 模板不对：" + Escape(tplDelete));

        var noKey = new List<DbColumnInfo> { new() { Name = "a" }, new() { Name = "b" } };
        string tplNoKey = DbStatementTemplates.Delete("db", "t", noKey);
        Check(failures, tplNoKey.StartsWith("-- 该表没有主键") &&
                       tplNoKey.Contains("WHERE\n  `a` <=> ?\n  AND `b` <=> ?;"),
            "无主键时应给警告并用 <=> 定位：" + Escape(tplNoKey));

        string tplEmpty = DbStatementTemplates.Delete("db", "t", new List<DbColumnInfo>());
        Check(failures, tplEmpty.StartsWith("--") && !tplEmpty.Contains("DELETE FROM"),
            "读不到列时不能生成可执行的 DELETE：" + Escape(tplEmpty));

        // 运维对象：列表 SQL 限定库名并转义，SHOW CREATE 用反引号，定义从 Create 列取
        string triggerList = DbOpsCatalog.ListSql(DbOpsKind.Trigger, "my'db");
        Check(failures, triggerList.Contains("information_schema.TRIGGERS") &&
                       triggerList.Contains("TRIGGER_SCHEMA = 'my''db'"),
            "触发器列表 SQL 不对：" + triggerList);
        string procList = DbOpsCatalog.ListSql(DbOpsKind.Procedure, "db");
        Check(failures, procList.Contains("ROUTINE_TYPE = 'PROCEDURE'"), "存储过程列表未按类型过滤：" + procList);
        string funcList = DbOpsCatalog.ListSql(DbOpsKind.Function, "db");
        Check(failures, funcList.Contains("ROUTINE_TYPE = 'FUNCTION'"), "函数列表未按类型过滤：" + funcList);
        string eventList = DbOpsCatalog.ListSql(DbOpsKind.Event, "db");
        Check(failures, eventList.Contains("information_schema.EVENTS"), "事件列表 SQL 不对：" + eventList);

        Check(failures, DbOpsCatalog.ShowCreateSql(DbOpsKind.Trigger, "db", "trg") == "SHOW CREATE TRIGGER `db`.`trg`;",
            "SHOW CREATE 触发器不对：" + DbOpsCatalog.ShowCreateSql(DbOpsKind.Trigger, "db", "trg"));
        Check(failures, DbOpsCatalog.ShowCreateSql(DbOpsKind.Function, "", "fn") == "SHOW CREATE FUNCTION `fn`;",
            "不限定库时的 SHOW CREATE 不对");

        var showCreate = new DbQueryResult
        {
            Columns = new List<DbResultColumn>
            {
                new() { Name = "Trigger" },
                new() { Name = "sql_mode" },
                new() { Name = "Create Trigger" }
            },
            Rows = new List<object?[]> { new object?[] { "trg", "", "CREATE TRIGGER trg ..." } }
        };
        Check(failures, DbOpsCatalog.ExtractDdl(showCreate) == "CREATE TRIGGER trg ...",
            "定义应从 Create 列取：" + (DbOpsCatalog.ExtractDdl(showCreate) ?? "null"));
        // MariaDB 的 SHOW CREATE TRIGGER 返回 SQL Original Statement 列，没有 Create Trigger 列
        var mariadbTrigger = new DbQueryResult
        {
            Columns = new List<DbResultColumn>
            {
                new() { Name = "Trigger" },
                new() { Name = "sql_mode" },
                new() { Name = "SQL Original Statement" },
                new() { Name = "character_set_client" }
            },
            Rows = new List<object?[]> { new object?[] { "trg", "STRICT_TRANS_TABLES", "CREATE DEFINER=`root`@`localhost` TRIGGER `trg` ...", "utf8mb4" } }
        };
        Check(failures, DbOpsCatalog.ExtractDdl(mariadbTrigger) == "CREATE DEFINER=`root`@`localhost` TRIGGER `trg` ...",
            "MariaDB 触发器定义应从 SQL Original Statement 列取：" + (DbOpsCatalog.ExtractDdl(mariadbTrigger) ?? "null"));
        var noDdlColumn = new DbQueryResult
        {
            Columns = new List<DbResultColumn> { new() { Name = "Trigger" }, new() { Name = "sql_mode" } },
            Rows = new List<object?[]> { new object?[] { "trg", "" } }
        };
        Check(failures, DbOpsCatalog.ExtractDdl(noDdlColumn) == null, "没有定义列时应返回 null");
        // Created（创建时间）列不能当成 Create 定义列
        var mysqlTrigger = new DbQueryResult
        {
            Columns = new List<DbResultColumn>
            {
                new() { Name = "Trigger" },
                new() { Name = "sql_mode" },
                new() { Name = "SQL Original Statement" },
                new() { Name = "Created" }
            },
            Rows = new List<object?[]> { new object?[] { "trg", "", "CREATE TRIGGER trg ...", "2026-12-22 10:00:00" } }
        };
        Check(failures, DbOpsCatalog.ExtractDdl(mysqlTrigger) == "CREATE TRIGGER trg ...",
            "SQL Original Statement 应优先于 Created 列：" + (DbOpsCatalog.ExtractDdl(mysqlTrigger) ?? "null"));
        var onlyCreated = new DbQueryResult
        {
            Columns = new List<DbResultColumn> { new() { Name = "Created" } },
            Rows = new List<object?[]> { new object?[] { "2026-12-22 10:00:00" } }
        };
        Check(failures, DbOpsCatalog.ExtractDdl(onlyCreated) == null, "只有 Created 时间列时不应误返回定义");
        Check(failures, DbOpsCatalog.ExtractDdl(null) == null, "空结果应返回 null");
        var listResult = new DbQueryResult
        {
            Columns = new List<DbResultColumn>
            {
                new() { Name = "name" },
                new() { Name = "timing" },
                new() { Name = "event" },
                new() { Name = "definer" }
            },
            Rows = new List<object?[]> { new object?[] { "trg", "BEFORE", "INSERT", DBNull.Value } }
        };
        Check(failures, DbOpsCatalog.FirstName(listResult) == "trg", "对象名应取第一行第一列");
        Check(failures, DbOpsCatalog.Describe(listResult, listResult.Rows[0]) == "timing=BEFORE  ·  event=INSERT",
            "说明行应跳过对象名与空值：" + DbOpsCatalog.Describe(listResult, listResult.Rows[0]));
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
