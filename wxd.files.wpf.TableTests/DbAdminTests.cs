using System.IO;
using wxd.files.winforms;

namespace wxd.files.wpf.TableTests;

/// <summary>数据库管理操作纯逻辑回归：会话/进程列表、KILL 语句、用户权限、运维对象源码、备份记录。</summary>
internal static class DbAdminTests
{
    public static void Run(List<string> failures)
    {
        ProcessCatalogTests(failures);
        UserCatalogTests(failures);
        OpsCatalogTests(failures);
        ScriptBatchTests(failures);
        BackupCatalogTests(failures);
        BackupStoreTests(failures);
        ReadOnlyGuardTests(failures);
        QueryBuilderTests(failures);
        DialectTranslatorTests(failures);
        ProviderTests(failures);
    }

    private static void ProcessCatalogTests(List<string> failures)
    {
        // 解析：按列名取；空值、非法 Id 行跳过；Time 转 long
        var result = new DbQueryResult
        {
            Columns = new List<DbResultColumn>
            {
                new() { Name = "Id" },
                new() { Name = "User" },
                new() { Name = "Host" },
                new() { Name = "db" },
                new() { Name = "Command" },
                new() { Name = "Time" },
                new() { Name = "State" },
                new() { Name = "Info" }
            },
            Rows = new List<object?[]>
            {
                new object?[] { 12L, "root", "localhost:5000", "shop", "Query", 3L, "Sending data", "select * from orders" },
                new object?[] { 13L, "app", "10.0.0.8:3306", DBNull.Value, "Sleep", 120L, "", DBNull.Value },
                new object?[] { 0L, "bad", "h", "db", "Query", 1L, "", "ignored" }
            }
        };
        var list = DbProcessCatalog.Parse(result);
        Check(failures, list.Count == 2, "进程解析行数应为 2，实际 " + list.Count);
        if (list.Count == 2)
        {
            Check(failures, list[0].Id == 12 && list[0].Db == "shop" && list[0].TimeSeconds == 3 &&
                            list[0].Info == "select * from orders", "进程解析字段不对：" + list[0].Info);
            Check(failures, list[1].Db == "" && list[1].Info == "" && list[1].IsSleep, "Sleep 连接解析不对");
            Check(failures, !list[0].IsSleep, "Query 不应被判为 Sleep");
        }
        Check(failures, DbProcessCatalog.Parse(null).Count == 0, "空结果应返回空列表");

        // 筛选：关键字命中 Id/用户/库/SQL；隐藏 Sleep；空关键字保留全部
        var kw = DbProcessCatalog.Filter(list, "orders", hideSleep: false);
        Check(failures, kw.Count == 1 && kw[0].Id == 12, "关键字应命中 SQL 文本");
        Check(failures, DbProcessCatalog.Filter(list, "12", false).Count == 1, "关键字应命中 Id");
        Check(failures, DbProcessCatalog.Filter(list, "sleep", false).Count == 1, "关键字应命中 Command");
        Check(failures, DbProcessCatalog.Filter(list, "", true).Count == 1, "隐藏 Sleep 后应只剩 1 条");
        Check(failures, DbProcessCatalog.Filter(list, "", false).Count == 2, "空关键字应保留全部");

        // KILL 语句：仅正整数；KILL QUERY 与 KILL 区分
        Check(failures, DbProcessCatalog.KillSql(42, queryOnly: false) == "KILL 42", "KILL 语句不对");
        Check(failures, DbProcessCatalog.KillSql(42, queryOnly: true) == "KILL QUERY 42", "KILL QUERY 语句不对");
        bool threw = false;
        try { DbProcessCatalog.KillSql(0, false); } catch (ArgumentOutOfRangeException) { threw = true; }
        Check(failures, threw, "非正数会话 Id 应被拒绝");
        Check(failures, DbSession.IsWriteStatement("KILL 42"), "KILL 应被识别为写语句（只读连接需拦截）");
        Check(failures, DbSession.IsWriteStatement("KILL QUERY 42"), "KILL QUERY 应被识别为写语句");
        Check(failures, !DbSession.IsWriteStatement(DbProcessCatalog.ProcessListSql), "SHOW FULL PROCESSLIST 应放行");

        // 展示文本
        var info = list[0];
        Check(failures, DbProcessCatalog.Title(info).Contains("#12") && DbProcessCatalog.Title(info).Contains("shop"),
            "标题行缺少 Id 或库：" + DbProcessCatalog.Title(info));
        Check(failures, DbProcessCatalog.Detail(info).Contains("Sending data") &&
                        DbProcessCatalog.Detail(info).Contains("select * from orders"), "副行缺少状态或 SQL");
        Check(failures, DbProcessCatalog.FormatElapsed(3725).Contains("1 小时") &&
                        DbProcessCatalog.FormatElapsed(90).Contains("1 分"), "耗时格式不对");

        // 列名对不上时按固定列序兜底；非法 Time 记 0；短行缺列记空串
        var positional = new DbQueryResult
        {
            Columns = new List<DbResultColumn>
            {
                new() { Name = "c1" }, new() { Name = "c2" }, new() { Name = "c3" }, new() { Name = "c4" },
                new() { Name = "c5" }, new() { Name = "c6" }, new() { Name = "c7" }, new() { Name = "c8" }
            },
            Rows = new List<object?[]>
            {
                new object?[] { 7L, "u", "h", "db", "Query", "abc", "st", "sql" },
                new object?[] { 8L, "u" }
            }
        };
        var fallback = DbProcessCatalog.Parse(positional);
        Check(failures, fallback.Count == 2 && fallback[0].Id == 7 && fallback[0].Db == "db" &&
                        fallback[0].TimeSeconds == 0 && fallback[0].State == "st" && fallback[0].Info == "sql",
            "缺列名时未按固定列序兜底");
        Check(failures, fallback.Count == 2 && fallback[1].Info == "" && fallback[1].Command == "" &&
                        fallback[1].TimeSeconds == 0, "短行缺少的列应记空串或 0");

        // 标题/副行/耗时的边界
        var noDb = new DbProcessInfo { Id = 5, User = "root", Host = "localhost", Command = "Sleep", TimeSeconds = 0 };
        Check(failures, DbProcessCatalog.Title(noDb).Contains("（未选库）"), "未选库时标题应提示（未选库）");
        var multiLine = new DbProcessInfo
        {
            Id = 6, Command = "Query", State = " Sending data ", Info = "select 1\r\n  from  t"
        };
        Check(failures, DbProcessCatalog.Detail(multiLine) == "Sending data  ·  select 1 from t",
            "副行应折叠换行与多余空格：" + DbProcessCatalog.Detail(multiLine));
        Check(failures, DbProcessCatalog.FormatElapsed(-5) == "0 秒" && DbProcessCatalog.FormatElapsed(60) == "1 分 0 秒" &&
                        DbProcessCatalog.FormatElapsed(3600) == "1 小时 0 分", "耗时边界不对");
    }

    private static void UserCatalogTests(List<string> failures)
    {
        // 解析用户列表：跳过空用户名与缺列行
        var result = new DbQueryResult
        {
            Columns = new List<DbResultColumn> { new() { Name = "User" }, new() { Name = "Host" } },
            Rows = new List<object?[]>
            {
                new object?[] { "root", "localhost" },
                new object?[] { "app", "%" },
                new object?[] { "", "x" },
                new object?[] { "onlyuser" }
            }
        };
        var users = DbUserCatalog.ParseUsers(result);
        Check(failures, users.Count == 2 && users[0].Account == "root@localhost" && users[1].Account == "app@%",
            "用户解析不对：" + users.Count);
        Check(failures, DbUserCatalog.Filter(users, "app").Count == 1, "用户过滤应命中 app");
        Check(failures, DbUserCatalog.Filter(users, "").Count == 2, "空关键字应返回全部用户");

        // SHOW GRANTS：账号转义（单引号与反斜杠）
        Check(failures, DbUserCatalog.ShowGrantsSql("o'brien", "%") == "SHOW GRANTS FOR 'o''brien'@'%';",
            "SHOW GRANTS 转义不对：" + DbUserCatalog.ShowGrantsSql("o'brien", "%"));
        var grantsResult = new DbQueryResult
        {
            Columns = new List<DbResultColumn> { new() { Name = "Grants for app@%" } },
            Rows = new List<object?[]>
            {
                new object?[] { "GRANT USAGE ON *.* TO `app`@`%`" },
                new object?[] { "GRANT SELECT ON `shop`.* TO `app`@`%`" }
            }
        };
        Check(failures, DbUserCatalog.GrantsText(grantsResult) ==
                        "GRANT USAGE ON *.* TO `app`@`%`\nGRANT SELECT ON `shop`.* TO `app`@`%`",
            "授权文本拼接不对：" + DbUserCatalog.GrantsText(grantsResult));

        // 账号与密码校验
        Check(failures, !DbUserCatalog.ValidateAccount("", "%", out _), "空用户名应被拒绝");
        Check(failures, !DbUserCatalog.ValidateAccount("  ", "%", out _), "空白用户名应被拒绝");
        Check(failures, !DbUserCatalog.ValidateAccount("app", "", out _), "空主机应被拒绝");
        Check(failures, !DbUserCatalog.ValidateAccount(new string('a', 33), "%", out _), "超长用户名应被拒绝");
        Check(failures, DbUserCatalog.ValidateAccount("app", "%", out _), "合法账号应通过");
        Check(failures, !DbUserCatalog.ValidatePassword("", out _), "空密码应被拒绝");

        // 建用户 / 改密 / 删用户：密码与账号按字面量转义
        Check(failures, DbUserCatalog.CreateUserSql("app", "%", "p'a\\ss") ==
                        "CREATE USER 'app'@'%' IDENTIFIED BY 'p''a\\\\ss'",
            "建用户 SQL 不对：" + DbUserCatalog.CreateUserSql("app", "%", "p'a\\ss"));
        Check(failures, DbUserCatalog.ChangePasswordSql("app", "localhost", "x") ==
                        "ALTER USER 'app'@'localhost' IDENTIFIED BY 'x'", "改密 SQL 不对");
        Check(failures, DbUserCatalog.DropUserSql("app", "%") == "DROP USER 'app'@'%'", "删用户 SQL 不对");

        // GRANT / REVOKE：范围与权限组合；ALL PRIVILEGES 单独出现
        string global = DbUserCatalog.GrantSql("app", "%", new[] { "select", "insert" },
            DbPrivilegeScope.Global, null, null, false);
        Check(failures, global == "GRANT SELECT, INSERT ON *.* TO 'app'@'%'", "全局授权 SQL 不对：" + global);
        string dbGrant = DbUserCatalog.GrantSql("app", "%", new[] { "SELECT" },
            DbPrivilegeScope.Database, "sh`op", null, withGrantOption: true);
        Check(failures, dbGrant == "GRANT SELECT ON `sh``op`.* TO 'app'@'%' WITH GRANT OPTION",
            "库级授权 SQL 不对：" + dbGrant);
        string tableGrant = DbUserCatalog.GrantSql("app", "%", new[] { "UPDATE" },
            DbPrivilegeScope.Table, "shop", "orders", false);
        Check(failures, tableGrant == "GRANT UPDATE ON `shop`.`orders` TO 'app'@'%'", "表级授权 SQL 不对：" + tableGrant);
        string all = DbUserCatalog.GrantSql("app", "%", new[] { "SELECT", "ALL PRIVILEGES", "DELETE" },
            DbPrivilegeScope.Global, null, null, false);
        Check(failures, all == "GRANT ALL PRIVILEGES ON *.* TO 'app'@'%'", "ALL PRIVILEGES 应独占：" + all);
        string revoke = DbUserCatalog.RevokeSql("app", "%", new[] { "insert" },
            DbPrivilegeScope.Database, "shop", null);
        Check(failures, revoke == "REVOKE INSERT ON `shop`.* FROM 'app'@'%'", "回收 SQL 不对：" + revoke);

        // 白名单：注入式的伪权限必须被拒绝
        bool rejected = !DbUserCatalog.NormalizePrivileges(
            new[] { "SELECT; DROP TABLE mysql.user" }, out _, out string privError);
        Check(failures, rejected && privError.Contains("不支持"), "白名单外权限应被拒绝：" + privError);
        Check(failures, !DbUserCatalog.NormalizePrivileges(Array.Empty<string>(), out _, out _),
            "空权限应被拒绝");
        Check(failures, !DbUserCatalog.ValidateScope(DbPrivilegeScope.Database, "", null, out _),
            "库范围缺库名应被拒绝");
        Check(failures, !DbUserCatalog.ValidateScope(DbPrivilegeScope.Table, "shop", "a.b", out _),
            "表名带点应被拒绝");
        bool threw = false;
        try { DbUserCatalog.GrantSql("app", "%", new[] { "SELECT" }, DbPrivilegeScope.Table, "shop", "", false); }
        catch (ArgumentException) { threw = true; }
        Check(failures, threw, "缺表名时 GrantSql 应抛 ArgumentException");

        // 权限规范化：忽略大小写去重并还原标准写法；null 拒绝
        var deduped = DbUserCatalog.NormalizePrivileges(new[] { "select", "SELECT", " create view ", "" },
            out List<string> normalizedList, out _);
        Check(failures, deduped && normalizedList.Count == 2 && normalizedList[0] == "SELECT" &&
                        normalizedList[1] == "CREATE VIEW",
            "权限去重/规范化不对：" + string.Join(",", normalizedList));
        Check(failures, !DbUserCatalog.NormalizePrivileges(null, out _, out _), "null 权限应被拒绝");

        // 范围与标签
        Check(failures, DbUserCatalog.ValidateScope(DbPrivilegeScope.Global, "", null, out _), "全局范围不应要求库名");
        Check(failures, DbUserCatalog.ScopeSql(DbPrivilegeScope.Global, null, null) == "*.*" &&
                        DbUserCatalog.ScopeSql(DbPrivilegeScope.Database, "sh`op", null) == "`sh``op`.*" &&
                        DbUserCatalog.ScopeSql(DbPrivilegeScope.Table, "shop", "or`ders") == "`shop`.`or``ders`",
            "范围 SQL 不对");
        Check(failures, DbUserCatalog.ScopeLabel(DbPrivilegeScope.Global, null, null) == "全局" &&
                        DbUserCatalog.ScopeLabel(DbPrivilegeScope.Database, "shop", null) == "库 shop" &&
                        DbUserCatalog.ScopeLabel(DbPrivilegeScope.Table, "shop", "orders") == "表 shop.orders",
            "范围标签不对");
        Check(failures, !DbUserCatalog.ValidateScope(DbPrivilegeScope.Table, "shop", "or`ders", out _),
            "表名带反引号应被拒绝");
        Check(failures, !DbUserCatalog.ValidateScope(DbPrivilegeScope.Table, "shop", "", out _),
            "表范围缺表名应被拒绝");

        // 账号与密码边界：NUL 字符、主机与密码长度上限
        Check(failures, !DbUserCatalog.ValidateAccount("a\0b", "%", out _), "用户名含 NUL 应被拒绝");
        Check(failures, !DbUserCatalog.ValidateAccount("app", "h\0", out _), "主机含 NUL 应被拒绝");
        Check(failures, DbUserCatalog.ValidateAccount("app", new string('h', 255), out _), "255 字符主机应通过");
        Check(failures, !DbUserCatalog.ValidateAccount("app", new string('h', 256), out _), "256 字符主机应被拒绝");
        Check(failures, DbUserCatalog.ValidatePassword(new string('p', 256), out _), "256 字符密码应通过");
        Check(failures, !DbUserCatalog.ValidatePassword(new string('p', 257), out _), "257 字符密码应被拒绝");
        Check(failures, !DbUserCatalog.ValidatePassword("a\0b", out _), "密码含 NUL 应被拒绝");

        // 账号与语句：首尾空白裁剪、反斜杠转义、空授权结果、非法权限生成 REVOKE 抛异常
        Check(failures, DbUserCatalog.CreateUserSql(" app ", " % ", "x") == "CREATE USER 'app'@'%' IDENTIFIED BY 'x'",
            "账号首尾空白应被裁掉：" + DbUserCatalog.CreateUserSql(" app ", " % ", "x"));
        Check(failures, DbUserCatalog.ShowGrantsSql("a\\b", "h") == "SHOW GRANTS FOR 'a\\\\b'@'h';",
            "反斜杠账号转义不对：" + DbUserCatalog.ShowGrantsSql("a\\b", "h"));
        Check(failures, DbUserCatalog.GrantsText(null) == "", "空授权结果应返回空串");
        bool revokeThrew = false;
        try { DbUserCatalog.RevokeSql("app", "%", new[] { "SUPER; DROP" }, DbPrivilegeScope.Global, null, null); }
        catch (ArgumentException) { revokeThrew = true; }
        Check(failures, revokeThrew, "非法权限生成 REVOKE 时应抛 ArgumentException");
    }

    private static void OpsCatalogTests(List<string> failures)
    {
        // DROP 语句：四类关键字与库名转义；库名为空时不限定
        Check(failures, DbOpsCatalog.DropSql(DbOpsKind.Trigger, "shop", "trg") == "DROP TRIGGER IF EXISTS `shop`.`trg`",
            "DROP TRIGGER 语句不对：" + DbOpsCatalog.DropSql(DbOpsKind.Trigger, "shop", "trg"));
        Check(failures, DbOpsCatalog.DropSql(DbOpsKind.Procedure, "shop", "p") == "DROP PROCEDURE IF EXISTS `shop`.`p`",
            "DROP PROCEDURE 语句不对");
        Check(failures, DbOpsCatalog.DropSql(DbOpsKind.Function, "shop", "f") == "DROP FUNCTION IF EXISTS `shop`.`f`",
            "DROP FUNCTION 语句不对");
        Check(failures, DbOpsCatalog.DropSql(DbOpsKind.Event, "sh`op", "e") == "DROP EVENT IF EXISTS `sh``op`.`e`",
            "DROP EVENT 转义不对：" + DbOpsCatalog.DropSql(DbOpsKind.Event, "sh`op", "e"));
        Check(failures, DbOpsCatalog.DropSql(DbOpsKind.Procedure, "", "p") == "DROP PROCEDURE IF EXISTS `p`",
            "库名为空时不应限定库：" + DbOpsCatalog.DropSql(DbOpsKind.Procedure, "", "p"));

        // 定义校验：必须以 CREATE 开头，允许前导空白与三类注释
        Check(failures, !DbOpsCatalog.ValidateDefinition(null, out _), "空定义应被拒绝");
        Check(failures, !DbOpsCatalog.ValidateDefinition("   ", out _), "空白定义应被拒绝");
        Check(failures, !DbOpsCatalog.ValidateDefinition("SELECT 1", out _), "非 CREATE 定义应被拒绝");
        Check(failures, !DbOpsCatalog.ValidateDefinition("-- only comment\n/* c */", out _), "只有注释应被拒绝");
        Check(failures, DbOpsCatalog.ValidateDefinition("CREATE PROCEDURE p() BEGIN END", out _), "CREATE 定义应通过");
        Check(failures, DbOpsCatalog.ValidateDefinition("  -- 说明\n# 注释\n/* 块 */\n  create function f() RETURNS INT RETURN 1", out _),
            "带注释与小写 create 的定义应通过");
        Check(failures, !DbOpsCatalog.ValidateDefinition("DROP TABLE t", out _), "DROP 定义应被拒绝");

        // 新建模板：首词为 CREATE，库名/对象名已转义，占位表名存在
        foreach (DbOpsKind kind in new[] { DbOpsKind.Trigger, DbOpsKind.Procedure, DbOpsKind.Function, DbOpsKind.Event })
        {
            string tpl = DbOpsCatalog.NewTemplate(kind, "sh`op", "obj");
            Check(failures, DbOpsCatalog.ValidateDefinition(tpl, out _), DbOpsCatalog.Label(kind) + " 模板应通过校验");
            Check(failures, tpl.Contains("`sh``op`") && tpl.Contains("`obj`"),
                DbOpsCatalog.Label(kind) + " 模板缺少转义后的库名或对象名：" + tpl);
        }
        Check(failures, DbOpsCatalog.NewTemplate(DbOpsKind.Procedure, "shop", "p").StartsWith("CREATE PROCEDURE `shop`.`p`()"),
            "过程模板头不对");

        // 包装 DELIMITER：去掉末尾分号并补 $$ 结束符与还原 ; 指令
        string wrapped = DbOpsCatalog.WrapForEditor("CREATE PROCEDURE `p`()\nBEGIN\n  SELECT 1;\nEND;");
        Check(failures, wrapped == "DELIMITER $$\nCREATE PROCEDURE `p`()\nBEGIN\n  SELECT 1;\nEND\n$$\nDELIMITER ;\n",
            "DELIMITER 包装不对：" + wrapped.Replace("\n", "\\n"));
        Check(failures, DbOpsCatalog.WrapForEditor("").StartsWith("DELIMITER $$"), "空定义也应包出合法结构");

        // 视图源码：转 CREATE OR REPLACE，已含 OR REPLACE 原样，非 CREATE 返回 null
        string viewDdl = "CREATE ALGORITHM=UNDEFINED DEFINER=`root`@`localhost` SQL SECURITY DEFINER VIEW `v` AS select 1";
        Check(failures, DbOpsCatalog.ToCreateOrReplaceView(viewDdl) ==
                        "CREATE OR REPLACE ALGORITHM=UNDEFINED DEFINER=`root`@`localhost` SQL SECURITY DEFINER VIEW `v` AS select 1",
            "视图源码转换不对：" + DbOpsCatalog.ToCreateOrReplaceView(viewDdl));
        string already = "CREATE OR REPLACE VIEW `v` AS select 1";
        Check(failures, DbOpsCatalog.ToCreateOrReplaceView(already) == already, "已有 OR REPLACE 应原样返回");
        Check(failures, DbOpsCatalog.ToCreateOrReplaceView("SELECT 1") == null, "非 CREATE 视图定义应返回 null");
        Check(failures, DbOpsCatalog.ToCreateOrReplaceView(null) == null, "空视图定义应返回 null");
        Check(failures, DbOpsCatalog.ToCreateOrReplaceView("  create view `v` as select 1") ==
                        "CREATE OR REPLACE view `v` as select 1", "小写 create 视图转换不对");

        // 带 DEFINER / SQL SECURITY 的视图定义
        Check(failures, DbOpsCatalog.ToCreateOrReplaceView(
                        "CREATE DEFINER=`root`@`%` SQL SECURITY INVOKER VIEW `v` AS select 1") ==
                        "CREATE OR REPLACE DEFINER=`root`@`%` SQL SECURITY INVOKER VIEW `v` AS select 1",
            "带 DEFINER 的视图定义转换不对");
        Check(failures, !DbOpsCatalog.ValidateDefinition("/* 未闭合", out _), "未闭合注释应被判空并拒绝");

        // 模板经 WrapForEditor 包装后交给脚本拆批器：过程体只有 1 批且不含 DELIMITER 指令
        string wrappedProc = DbOpsCatalog.WrapForEditor(DbOpsCatalog.NewTemplate(DbOpsKind.Procedure, "shop", "p"));
        var wrappedBatches = DbSqlScriptReader.ReadBatchesFromText(wrappedProc).ToList();
        Check(failures, wrappedBatches.Count == 1, "包装后的过程定义应拆成 1 批，实际 " + wrappedBatches.Count);
        if (wrappedBatches.Count == 1)
            Check(failures, wrappedBatches[0].Sql.StartsWith("CREATE PROCEDURE `shop`.`p`()") &&
                            wrappedBatches[0].Sql.EndsWith("END") && !wrappedBatches[0].Sql.Contains("DELIMITER"),
                "包装后的过程批次内容不对：" + wrappedBatches[0].Sql.Replace("\n", "\\n"));
    }

    private static void ScriptBatchTests(List<string> failures)
    {
        // 内存文本拆批：DELIMITER 过程体不被分号切开，DELIMITER 指令行不进批次
        string script =
            "SELECT 1;\n" +
            "DELIMITER $$\n" +
            "CREATE PROCEDURE `p`()\n" +
            "BEGIN\n" +
            "  SELECT 1;\n" +
            "  SELECT 2;\n" +
            "END$$\n" +
            "DELIMITER ;\n" +
            "SELECT 3;";
        var batches = DbSqlScriptReader.ReadBatchesFromText(script).ToList();
        Check(failures, batches.Count == 3, "DELIMITER 脚本应拆出 3 批，实际 " + batches.Count);
        if (batches.Count == 3)
        {
            Check(failures, batches[0].Sql == "SELECT 1", "第 1 批内容不对：" + batches[0].Sql);
            Check(failures, batches[0].Line == 1, "第 1 批行号应为 1，实际 " + batches[0].Line);
            Check(failures, batches[1].Sql.StartsWith("CREATE PROCEDURE") && batches[1].Sql.Contains("SELECT 2;") &&
                            batches[1].Sql.EndsWith("END"),
                "过程批次内容不对：" + batches[1].Sql.Replace("\n", "\\n"));
            Check(failures, batches[1].Line == 3, "过程批次行号应为 3，实际 " + batches[1].Line);
            Check(failures, batches[2].Sql == "SELECT 3", "第 3 批内容不对：" + batches[2].Sql);
            Check(failures, batches[2].Line == 9, "第 3 批行号应为 9，实际 " + batches[2].Line);
        }

        // 字符串与注释里的分号不拆；空文本返回空序列
        var quoted = DbSqlScriptReader.ReadBatchesFromText("SELECT 'a;b'; -- x;y\nSELECT 2").ToList();
        Check(failures, quoted.Count == 2 && quoted[0].Sql == "SELECT 'a;b'",
            "字符串内分号不应拆批：" + quoted.Count);
        Check(failures, DbSqlScriptReader.ReadBatchesFromText(null).ToList().Count == 0, "null 脚本应返回空序列");
        Check(failures, DbSqlScriptReader.ReadBatchesFromText("  -- 只有注释\n").ToList().Count == 0,
            "纯注释脚本不应产出批次");

        // GO 行分隔（SQL Server 风格）
        var goBatches = DbSqlScriptReader.ReadBatchesFromText("SELECT 1\nGO\nSELECT 2\n").ToList();
        Check(failures, goBatches.Count == 2 && goBatches[1].Sql == "SELECT 2", "GO 拆分不对");

        // 块注释、反引号、双引号、转义单引号里的分号都不拆
        Check(failures, DbSqlScriptReader.ReadBatchesFromText("SELECT 1 /* ; */; SELECT 2;").ToList().Count == 2,
            "块注释里的分号不应拆批");
        Check(failures, DbSqlScriptReader.ReadBatchesFromText("SELECT `a;b` FROM t; SELECT 2;").ToList().Count == 2,
            "反引号标识符里的分号不应拆批");
        Check(failures, DbSqlScriptReader.ReadBatchesFromText("SELECT \"a;b\"; SELECT 2;").ToList().Count == 2,
            "双引号字符串里的分号不应拆批");
        Check(failures, DbSqlScriptReader.ReadBatchesFromText("SELECT 'it''s;ok'; SELECT 2;").ToList().Count == 2,
            "转义单引号后的分号不应拆批");

        // 小写 delimiter 与多字符分隔符 //
        string slashScript = "delimiter //\nCREATE PROCEDURE `p`()\nBEGIN\n  SELECT 1;\nEND//\ndelimiter ;\nSELECT 2;";
        var slashBatches = DbSqlScriptReader.ReadBatchesFromText(slashScript).ToList();
        Check(failures, slashBatches.Count == 2 && slashBatches[0].Sql.StartsWith("CREATE PROCEDURE") &&
                        slashBatches[0].Sql.EndsWith("END") && slashBatches[1].Sql == "SELECT 2",
            "小写 delimiter 与 // 分隔符拆分不对：" + slashBatches.Count);
        Check(failures, slashBatches.Count == 2 && slashBatches[1].Line == 7,
            "// 脚本末批行号应为 7，实际 " + (slashBatches.Count == 2 ? slashBatches[1].Line : -1));

        // TextReader 入口与内存文本入口结果一致
        var viaReader = DbSqlScriptReader.ReadBatches(new StringReader("SELECT 1; SELECT 2;")).ToList();
        Check(failures, viaReader.Count == 2 && viaReader[1].Sql == "SELECT 2", "TextReader 拆批结果不对");
    }

    private static void BackupCatalogTests(List<string> failures)
    {
        // 体积与摘要
        Check(failures, DbBackupCatalog.FormatSize(0) == "0 B", "0 字节格式不对");
        Check(failures, DbBackupCatalog.FormatSize(512) == "512 B", "字节格式不对：" + DbBackupCatalog.FormatSize(512));
        Check(failures, DbBackupCatalog.FormatSize(1536) == "1.5 KB", "KB 格式不对：" + DbBackupCatalog.FormatSize(1536));
        Check(failures, DbBackupCatalog.FormatSize(1048576) == "1 MB", "MB 格式不对：" + DbBackupCatalog.FormatSize(1048576));
        var entry = new DbBackupEntry
        {
            Database = "shop",
            Connection = "本地",
            FilePath = @"C:\backup\shop.sql",
            Content = "结构 + 数据",
            Tables = 3,
            Rows = 12345,
            SizeBytes = 2048,
            CreatedAt = new DateTime(2026, 12, 22, 9, 30, 0)
        };
        Check(failures, DbBackupCatalog.Summary(entry) == "shop · 结构 + 数据 · 3 个对象 · 12,345 行 · 2 KB",
            "备份摘要不对：" + DbBackupCatalog.Summary(entry));
        string detail = DbBackupCatalog.Detail(entry);
        Check(failures, detail.Contains("2026-12-22 09:30:00") && detail.Contains("本地") && detail.Contains(@"C:\backup\shop.sql"),
            "备份详情不对：" + detail);

        // 目标库校验
        Check(failures, !DbBackupCatalog.ValidateTargetDatabase("", out _), "空目标库应被拒绝");
        Check(failures, !DbBackupCatalog.ValidateTargetDatabase("  ", out _), "空白目标库应被拒绝");
        Check(failures, !DbBackupCatalog.ValidateTargetDatabase("a.b", out _), "带点的目标库应被拒绝");
        Check(failures, !DbBackupCatalog.ValidateTargetDatabase("a`b", out _), "带反引号的目标库应被拒绝");
        Check(failures, !DbBackupCatalog.ValidateTargetDatabase(new string('a', 65), out _), "超长目标库应被拒绝");
        Check(failures, DbBackupCatalog.ValidateTargetDatabase("shop_2", out _), "合法目标库应通过");

        // USE 改写：只改 USE 语句，其余原样；目标库名转义；非法目标库抛异常
        Check(failures, DbBackupCatalog.UseSql("sh`op") == "USE `sh``op`;", "USE 语句不对");
        bool rewrittenOk = DbBackupCatalog.TryRewriteUse("  use `other`;", "target_db", out string rewritten);
        Check(failures, rewrittenOk && rewritten == "USE `target_db`;", "USE 改写不对：" + rewritten);
        Check(failures, !DbBackupCatalog.TryRewriteUse("SELECT 1", "target_db", out _), "非 USE 语句不应被改写");
        Check(failures, !DbBackupCatalog.TryRewriteUse("USER", "target_db", out _), "USER 不应被误判为 USE");
        Check(failures, !DbBackupCatalog.TryRewriteUse("USE", "target_db", out _), "单独的 USE 不应被改写");
        Check(failures, !DbBackupCatalog.TryRewriteUse(null, "target_db", out _), "空语句不应被改写");
        bool threw = false;
        try { DbBackupCatalog.TryRewriteUse("USE x;", "bad.name", out _); }
        catch (ArgumentException) { threw = true; }
        Check(failures, threw, "非法目标库时 TryRewriteUse 应抛 ArgumentException");

        // 恢复流程模拟：脚本拆批后只改写 USE，其余批次保持原样
        string restoreScript =
            "-- 数据库：src\nSET NAMES utf8mb4;\nUSE `src`;\nDROP TABLE IF EXISTS `t`;\nCREATE TABLE `t` (id INT);\n";
        var restoreBatches = DbSqlScriptReader.ReadBatchesFromText(restoreScript).ToList();
        Check(failures, restoreBatches.Count == 4, "恢复脚本应拆出 4 批，实际 " + restoreBatches.Count);
        int rewrittenCount = 0;
        string? rewrittenUse = null;
        foreach (DbSqlBatch batch in restoreBatches)
        {
            if (DbBackupCatalog.TryRewriteUse(batch.Sql, "dst", out string changed))
            {
                rewrittenCount++;
                rewrittenUse = changed;
            }
        }
        Check(failures, rewrittenCount == 1 && rewrittenUse == "USE `dst`;",
            "恢复时应且只应改写 USE 批次：" + rewrittenCount + " " + rewrittenUse);
        Check(failures, DbBackupCatalog.TryRewriteUse("USE\tx;", "dst", out string tabUse) && tabUse == "USE `dst`;",
            "USE 后接制表符也应识别");

        // 旧版导出脚本里带库名限定的 INSERT：恢复时去掉库名前缀，交给改写后的 USE 决定目标库
        string legacyInsert = "INSERT INTO `wxd_accept`.`orders` (`id`, `user_id`) VALUES\n(1, 1);";
        bool stripped = DbBackupCatalog.TryRewriteQualifiedInsert(legacyInsert, out string unqualified);
        Check(failures, stripped && unqualified == "INSERT INTO `orders` (`id`, `user_id`) VALUES\n(1, 1);",
            "带库名限定的 INSERT 应去掉库名前缀：" + unqualified);
        Check(failures, DbBackupCatalog.TryRewriteQualifiedInsert("  insert into `a-b`.`t``x` VALUES (1)", out string odd) &&
                        odd == "  insert into `t``x` VALUES (1)",
            "带连字符的库名与含反引号的表名应正确去掉前缀：" + odd);
        Check(failures, !DbBackupCatalog.TryRewriteQualifiedInsert("INSERT INTO `orders` (`id`) VALUES (1);", out _),
            "不带库名限定的 INSERT 不应改写");
        Check(failures, !DbBackupCatalog.TryRewriteQualifiedInsert("SELECT * FROM `db`.`t`", out _),
            "非 INSERT 语句不应改写");
        Check(failures, !DbBackupCatalog.TryRewriteQualifiedInsert(null, out _), "空语句不应改写");

        // 体积与摘要边界、目标库名校验边界
        Check(failures, DbBackupCatalog.FormatSize(1023) == "1,023 B" && DbBackupCatalog.FormatSize(1024) == "1 KB" &&
                        DbBackupCatalog.FormatSize(1073741824) == "1 GB", "体积边界格式不对");
        var minimal = new DbBackupEntry
        {
            Database = "a", FilePath = @"C:\x\a.sql", Content = "", Tables = 1, Rows = 0, SizeBytes = 10
        };
        Check(failures, DbBackupCatalog.Summary(minimal) == "a · SQL · 1 个对象 · 0 行 · 10 B",
            "空内容摘要应回退为 SQL：" + DbBackupCatalog.Summary(minimal));
        Check(failures, !DbBackupCatalog.ValidateTargetDatabase("a\nb", out _), "含换行的目标库应被拒绝");
        Check(failures, DbBackupCatalog.ValidateTargetDatabase(new string('a', 64), out _), "64 字符目标库应通过");
    }

    private static void BackupStoreTests(List<string> failures)
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wxd-db-backup-test-" + Guid.NewGuid().ToString("N"));
        string file = System.IO.Path.Combine(dir, "db-backups.json");
        try
        {
            var store = new DbBackupStore(file);
            Check(failures, store.Load().Entries.Count == 0, "不存在的存储应返回空记录");

            Check(failures, store.Append(new DbBackupEntry
            {
                Database = "a", FilePath = @"C:\x\a.sql", Content = "仅结构", Tables = 1, Rows = 0, SizeBytes = 10
            }, out _), "追加第 1 条记录失败");
            Check(failures, store.Append(new DbBackupEntry
            {
                Database = "b", FilePath = @"C:\x\b.sql", Content = "结构 + 数据", Tables = 2, Rows = 5, SizeBytes = 20
            }, out _), "追加第 2 条记录失败");

            var loaded = store.Load().Entries;
            Check(failures, loaded.Count == 2, "应读出 2 条记录，实际 " + loaded.Count);
            if (loaded.Count == 2)
            {
                Check(failures, loaded[0].Database == "b" && loaded[1].Database == "a", "最新记录应排在最前");
                Check(failures, loaded[0].Id.Length > 0 && loaded[0].Id != loaded[1].Id, "记录 Id 不应重复");
            }
            Check(failures, store.Remove(loaded[0].Id, out _), "删除记录失败");
            Check(failures, store.Load().Entries.Count == 1 && store.Load().Entries[0].Database == "a",
                "删除记录后应只剩 a");

            // 字段完整往返
            var fields = store.Load().Entries;
            if (fields.Count == 1)
            {
                Check(failures, fields[0].Database == "a" && fields[0].FilePath == @"C:\x\a.sql" &&
                                fields[0].Content == "仅结构" && fields[0].Tables == 1 && fields[0].Rows == 0 &&
                                fields[0].SizeBytes == 10 && fields[0].Connection == "" &&
                                fields[0].CreatedAt > DateTime.Now.AddMinutes(-5),
                    "备份记录字段往返丢失");
            }

            System.IO.File.WriteAllText(file, "{ not json");
            Check(failures, store.Load().Entries.Count == 0, "损坏的存储文件应回退为空记录");
            Check(failures, store.Clear(out _), "清空记录失败");

            // 超过上限淘汰最旧记录：预置满额后追加一条，最旧一条应被淘汰
            var seed = new DbBackupFile();
            for (int i = 0; i < DbBackupStore.MaxEntries; i++)
                seed.Entries.Add(new DbBackupEntry { Database = "seed-" + i, FilePath = "p" + i });
            Check(failures, store.Save(seed, out _), "预置上限记录失败");
            Check(failures, store.Append(new DbBackupEntry { Database = "newest", FilePath = "p-new" }, out _),
                "追加超上限记录失败");
            var capped = store.Load().Entries;
            Check(failures, capped.Count == DbBackupStore.MaxEntries && capped[0].Database == "newest" &&
                            capped[capped.Count - 1].Database == "seed-" + (DbBackupStore.MaxEntries - 2),
                "超过上限应淘汰最旧记录：count=" + capped.Count + " 末条=" +
                (capped.Count > 0 ? capped[capped.Count - 1].Database : ""));
        }
        catch (Exception ex)
        {
            failures.Add("备份存储测试异常：" + ex.Message);
        }
        finally
        {
            try { if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true); } catch { }
        }
    }

    private static void ReadOnlyGuardTests(List<string> failures)
    {
        // 只读连接白名单：读语句与 USE 放行，写语句与管理语句拦截
        Check(failures, !DbSession.IsWriteStatement("SHOW CREATE VIEW `v`"), "SHOW CREATE 应放行");
        Check(failures, !DbSession.IsWriteStatement("SELECT 1"), "SELECT 应放行");
        Check(failures, !DbSession.IsWriteStatement("  -- 注释\nUSE `db`"), "带注释的 USE 应放行");
        Check(failures, DbSession.IsWriteStatement("CREATE TABLE t (id INT)"), "CREATE 应被拦截");
        Check(failures, DbSession.IsWriteStatement("DROP PROCEDURE IF EXISTS `db`.`p`"), "DROP 应被拦截");
        Check(failures, DbSession.IsWriteStatement("ALTER USER 'a'@'%' IDENTIFIED BY 'x'"), "ALTER USER 应被拦截");
        Check(failures, DbSession.IsWriteStatement("GRANT SELECT ON *.* TO 'a'@'%'"), "GRANT 应被拦截");
        Check(failures, DbSession.IsWriteStatement("REVOKE SELECT ON *.* FROM 'a'@'%'"), "REVOKE 应被拦截");
        Check(failures, DbSession.IsWriteStatement("CREATE USER 'a'@'%' IDENTIFIED BY 'x'"), "CREATE USER 应被拦截");
        Check(failures, DbSession.IsWriteStatement(""), "空语句应按写语句拦截");
        Check(failures, DbSession.IsWriteStatement("   -- 只有注释"), "无关键字应按写语句拦截");
    }

    private static void QueryBuilderTests(List<string> failures)
    {
        // 未勾选列：输出 *
        var star = new DbQuerySpec();
        star.Tables.Add(new DbQueryTable { Database = "shop", Name = "orders" });
        string? starSql = DbQueryBuilderCatalog.BuildSql(star, out _);
        Check(failures, starSql == "SELECT\n  *\nFROM `shop`.`orders`;", "单表无列 SQL 不对：" + starSql);

        // 列、别名转义、聚合、排序、DISTINCT、LIMIT
        var full = new DbQuerySpec { Distinct = true, Limit = 100 };
        full.Tables.Add(new DbQueryTable { Database = "shop", Name = "orders" });
        full.Columns.Add(new DbQueryColumn { Table = "orders", Name = "id", Sort = "desc" });
        full.Columns.Add(new DbQueryColumn { Table = "orders", Name = "nick", Alias = "客户`名" });
        full.Columns.Add(new DbQueryColumn { Table = "orders", Name = "amount", Aggregate = "sum", Alias = "total" });
        string expectedFull =
            "SELECT DISTINCT\n" +
            "  `orders`.`id`,\n" +
            "  `orders`.`nick` AS `客户``名`,\n" +
            "  SUM(`orders`.`amount`) AS `total`\n" +
            "FROM `shop`.`orders`\n" +
            "ORDER BY `orders`.`id` DESC\n" +
            "LIMIT 100;";
        string? fullSql = DbQueryBuilderCatalog.BuildSql(full, out string fullError);
        Check(failures, fullSql == expectedFull, "完整 SELECT 不对：" + (fullSql ?? fullError));

        // 表别名：自定义别名加 AS、按别名限定列；别名与表名相同不加 AS；聚合列按别名排序
        var aliased = new DbQuerySpec();
        aliased.Tables.Add(new DbQueryTable { Database = "shop", Name = "orders", Alias = " o " });
        aliased.Columns.Add(new DbQueryColumn { Table = "orders", Name = "id", Sort = "ASC" });
        string expectedAliased = "SELECT\n  `o`.`id`\nFROM `shop`.`orders` AS `o`\nORDER BY `o`.`id` ASC;";
        string? aliasedSql = DbQueryBuilderCatalog.BuildSql(aliased, out _);
        Check(failures, aliasedSql == expectedAliased, "表别名 SQL 不对：" + aliasedSql);

        var sameAlias = new DbQuerySpec();
        sameAlias.Tables.Add(new DbQueryTable { Database = "shop", Name = "orders", Alias = "orders" });
        sameAlias.Columns.Add(new DbQueryColumn { Table = "orders", Name = "id" });
        Check(failures, DbQueryBuilderCatalog.BuildSql(sameAlias, out _) ==
                        "SELECT\n  `orders`.`id`\nFROM `shop`.`orders`;",
            "别名与表名相同时不应输出 AS");
        sameAlias.Tables.Clear();
        sameAlias.Tables.Add(new DbQueryTable { Database = "", Name = "orders" });
        Check(failures, DbQueryBuilderCatalog.BuildSql(sameAlias, out _) ==
                        "SELECT\n  `orders`.`id`\nFROM `orders`;",
            "库名为空时不应限定库");

        // 多表：FROM 逗号分隔；聚合列带别名时 ORDER BY 引用别名
        var multi = new DbQuerySpec();
        multi.Tables.Add(new DbQueryTable { Database = "shop", Name = "orders" });
        multi.Tables.Add(new DbQueryTable { Database = "shop", Name = "users", Alias = "u" });
        multi.Columns.Add(new DbQueryColumn { Table = "orders", Name = "id" });
        multi.Columns.Add(new DbQueryColumn { Table = "users", Name = "name", Alias = "uname", Sort = "DESC" });
        string expectedMulti =
            "SELECT\n" +
            "  `orders`.`id`,\n" +
            "  `u`.`name` AS `uname`\n" +
            "FROM `shop`.`orders`, `shop`.`users` AS `u`\n" +
            "ORDER BY `uname` DESC;";
        string? multiSql = DbQueryBuilderCatalog.BuildSql(multi, out string multiError);
        Check(failures, multiSql == expectedMulti, "多表 SQL 不对：" + (multiSql ?? multiError));

        // 聚合列无别名排序时用表达式
        var orderExpr = new DbQuerySpec();
        orderExpr.Tables.Add(new DbQueryTable { Database = "shop", Name = "orders" });
        orderExpr.Columns.Add(new DbQueryColumn { Table = "orders", Name = "amount", Aggregate = "COUNT", Sort = "DESC" });
        Check(failures, DbQueryBuilderCatalog.BuildSql(orderExpr, out _) ==
                        "SELECT\n  COUNT(`orders`.`amount`)\nFROM `shop`.`orders`\nORDER BY COUNT(`orders`.`amount`) DESC;",
            "无别名聚合列排序应使用表达式");

        // 校验失败分支
        Check(failures, DbQueryBuilderCatalog.BuildSql(null, out string nullError) == null &&
                        nullError.Contains("为空"), "null 定义应被拒绝");
        Check(failures, DbQueryBuilderCatalog.BuildSql(new DbQuerySpec(), out string emptyError) == null &&
                        emptyError.Contains("至少选择一张表"), "未选表应被拒绝");

        var dupTable = new DbQuerySpec();
        dupTable.Tables.Add(new DbQueryTable { Database = "shop", Name = "orders" });
        dupTable.Tables.Add(new DbQueryTable { Database = "shop", Name = "orders" });
        Check(failures, DbQueryBuilderCatalog.BuildSql(dupTable, out string dupError) == null &&
                        dupError.Contains("表重复"), "重复表应被拒绝");

        var dupAlias = new DbQuerySpec();
        dupAlias.Tables.Add(new DbQueryTable { Database = "shop", Name = "orders", Alias = "x" });
        dupAlias.Tables.Add(new DbQueryTable { Database = "shop", Name = "users", Alias = "X" });
        Check(failures, DbQueryBuilderCatalog.BuildSql(dupAlias, out string dupAliasError) == null &&
                        dupAliasError.Contains("表别名重复"), "重复表别名（忽略大小写）应被拒绝");

        var badColumn = new DbQuerySpec();
        badColumn.Tables.Add(new DbQueryTable { Database = "shop", Name = "orders" });
        badColumn.Columns.Add(new DbQueryColumn { Table = "users", Name = "id" });
        Check(failures, DbQueryBuilderCatalog.BuildSql(badColumn, out string badColumnError) == null &&
                        badColumnError.Contains("未选择的表"), "引用未选表的列应被拒绝");

        var badAgg = new DbQuerySpec();
        badAgg.Tables.Add(new DbQueryTable { Database = "shop", Name = "orders" });
        badAgg.Columns.Add(new DbQueryColumn { Table = "orders", Name = "id", Aggregate = "SUM; DROP TABLE x" });
        Check(failures, DbQueryBuilderCatalog.BuildSql(badAgg, out string badAggError) == null &&
                        badAggError.Contains("不支持的聚合函数"), "非法聚合应被拒绝");

        var badSort = new DbQuerySpec();
        badSort.Tables.Add(new DbQueryTable { Database = "shop", Name = "orders" });
        badSort.Columns.Add(new DbQueryColumn { Table = "orders", Name = "id", Sort = "DOWN" });
        Check(failures, DbQueryBuilderCatalog.BuildSql(badSort, out string badSortError) == null &&
                        badSortError.Contains("排序方向"), "非法排序方向应被拒绝");

        var badLimit = new DbQuerySpec { Limit = 0 };
        badLimit.Tables.Add(new DbQueryTable { Database = "shop", Name = "orders" });
        Check(failures, DbQueryBuilderCatalog.BuildSql(badLimit, out string badLimitError) == null &&
                        badLimitError.Contains("正整数"), "LIMIT 0 应被拒绝");

        var longAlias = new DbQuerySpec();
        longAlias.Tables.Add(new DbQueryTable { Database = "shop", Name = "orders", Alias = new string('a', 65) });
        Check(failures, DbQueryBuilderCatalog.BuildSql(longAlias, out string longAliasError) == null &&
                        longAliasError.Contains("表别名不能超过"), "超长表别名应被拒绝");

        var nulAlias = new DbQuerySpec();
        nulAlias.Tables.Add(new DbQueryTable { Database = "shop", Name = "orders" });
        nulAlias.Columns.Add(new DbQueryColumn { Table = "orders", Name = "id", Alias = "a\0b" });
        Check(failures, DbQueryBuilderCatalog.BuildSql(nulAlias, out string nulAliasError) == null &&
                        nulAliasError.Contains("列别名包含非法字符"), "含 NUL 的列别名应被拒绝");

        var emptyCol = new DbQuerySpec();
        emptyCol.Tables.Add(new DbQueryTable { Database = "shop", Name = "orders" });
        emptyCol.Columns.Add(new DbQueryColumn { Table = "orders", Name = "  " });
        Check(failures, DbQueryBuilderCatalog.BuildSql(emptyCol, out string emptyColError) == null &&
                        emptyColError.Contains("列名不能为空"), "空列名应被拒绝");

        // 辅助判断
        Check(failures, DbQueryBuilderCatalog.IsValidAggregate("") && DbQueryBuilderCatalog.IsValidAggregate(" sum") &&
                        !DbQueryBuilderCatalog.IsValidAggregate("MEDIAN"), "聚合白名单判断不对");
        Check(failures, DbQueryBuilderCatalog.ValidateAlias(" ok ", "别名", out _) &&
                        DbQueryBuilderCatalog.ValidateAlias(new string('a', 64), "别名", out _) &&
                        !DbQueryBuilderCatalog.ValidateAlias(new string('a', 65), "别名", out _),
            "别名长度边界判断不对");
        Check(failures, DbQueryBuilderCatalog.EffectiveAlias(new DbQueryTable { Name = "orders", Alias = " o " }) == "o" &&
                        DbQueryBuilderCatalog.EffectiveAlias(new DbQueryTable { Name = "orders" }) == "orders",
            "EffectiveAlias 判断不对");
    }

    private static void DialectTranslatorTests(List<string> failures)
    {
        var pg = DbSqlDialect.PostgreSql;
        var tsql = DbSqlDialect.SqlServer;
        var oracle = DbSqlDialect.Oracle;
        var sqlite = DbSqlDialect.Sqlite;
        var mysql = DbSqlDialect.MySql;

        DbSqlTranslationResult T(string sql, DbSqlDialect from, DbSqlDialect to)
            => DbSqlDialectTranslator.Translate(sql, from, to);

        // 方言标签与默认目标
        Check(failures, DbSqlDialectTranslator.Label(pg) == "PostgreSQL" &&
                        DbSqlDialectTranslator.Label(tsql) == "SQL Server" &&
                        DbSqlDialectTranslator.Label(DbSqlDialect.MariaDb) == "MariaDB",
            "方言标签输出不对");
        Check(failures, DbSqlDialectTranslator.DefaultTargetFor(mysql) == pg &&
                        DbSqlDialectTranslator.DefaultTargetFor(DbSqlDialect.MariaDb) == pg &&
                        DbSqlDialectTranslator.DefaultTargetFor(pg) == mysql &&
                        DbSqlDialectTranslator.All.Count == 6,
            "默认目标方言或方言清单不对");

        // MySQL → PostgreSQL：标识符、IFNULL、NOW、LIMIT、字符串
        var r = T("SELECT `id`, IFNULL(`name`, 'x') AS `n`, NOW(), \"双引号字符串\" FROM `users` WHERE `id` > 0 LIMIT 10;", mysql, pg);
        Check(failures, r.Sql.Contains("SELECT \"id\", COALESCE(\"name\", 'x') AS \"n\", CURRENT_TIMESTAMP, '双引号字符串' FROM \"users\"") &&
                        r.Sql.Contains("\"id\" > 0") && r.Sql.EndsWith("LIMIT 10", System.StringComparison.Ordinal) &&
                        !r.Sql.Contains("`") && !r.Sql.Contains("IFNULL"),
            "MySQL→PostgreSQL 基础翻译不对：" + r.Sql);

        var rLimit = T("SELECT id FROM t LIMIT 5, 10", mysql, pg);
        Check(failures, rLimit.Sql == "SELECT id FROM t LIMIT 10 OFFSET 5",
            "LIMIT m, n 应改写为 LIMIT n OFFSET m：" + rLimit.Sql);
        var rLimit2 = T("SELECT id FROM t LIMIT 20 OFFSET 30", mysql, pg);
        Check(failures, rLimit2.Sql == "SELECT id FROM t LIMIT 20 OFFSET 30",
            "LIMIT n OFFSET m 应保留：" + rLimit2.Sql);

        // IF → CASE、CONCAT 拼接、CAST 类型
        var rIf = T("SELECT IF(amount > 0, 'pos', 'neg') FROM orders", mysql, pg);
        Check(failures, rIf.Sql == "SELECT CASE WHEN amount > 0 THEN 'pos' ELSE 'neg' END FROM orders",
            "IF() 应转为 CASE WHEN：" + rIf.Sql);
        var rIfNull = T("SELECT IFNULL(a, 0) FROM t", mysql, mysql);
        Check(failures, rIfNull.Sql == "SELECT IFNULL(a, 0) FROM t" && rIfNull.Warnings.Count == 0,
            "同方言应保持原文：" + rIfNull.Sql);

        // MySQL → SQL Server：TOP / OFFSET FETCH、身份列、列注释、表选项、KEY 改独立索引
        var rTop = T("SELECT `id` FROM `users` LIMIT 10", mysql, tsql);
        Check(failures, rTop.Sql == "SELECT TOP (10) [id] FROM [users]", "SQL Server LIMIT→TOP 不对：" + rTop.Sql);
        var rOffset = T("SELECT id FROM users ORDER BY id LIMIT 10 OFFSET 20", mysql, tsql);
        Check(failures, rOffset.Sql == "SELECT id FROM users ORDER BY id OFFSET 20 ROWS FETCH NEXT 10 ROWS ONLY",
            "SQL Server LIMIT/OFFSET→OFFSET FETCH 不对：" + rOffset.Sql);
        var rOffsetNoOrder = T("SELECT id FROM users LIMIT 10 OFFSET 20", mysql, tsql);
        Check(failures, rOffsetNoOrder.Sql.Contains("ORDER BY (SELECT NULL) OFFSET 20 ROWS FETCH NEXT 10 ROWS ONLY") &&
                        rOffsetNoOrder.Warnings.Exists(w => w.Contains("ORDER BY (SELECT NULL)")),
            "SQL Server 无 ORDER BY 的 OFFSET 应补 ORDER BY 并提示：" + rOffsetNoOrder.Sql);

        string mysqlCreate = "CREATE TABLE `orders` (\n  `id` INT UNSIGNED NOT NULL AUTO_INCREMENT COMMENT '主键',\n  `name` VARCHAR(50) NOT NULL DEFAULT '',\n  PRIMARY KEY (`id`),\n  KEY `idx_name` (`name`),\n  UNIQUE KEY `uq_name_name` (`name`)\n) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='订单';";
        var rCreate = T(mysqlCreate, mysql, tsql);
        Check(failures, rCreate.Sql.Contains("CREATE TABLE [orders] ([id] INT IDENTITY(1, 1) NOT NULL, [name] VARCHAR(50) NOT NULL DEFAULT '', PRIMARY KEY ([id]))") &&
                        rCreate.Sql.Contains("CREATE INDEX [idx_name] ON [orders] ([name])") &&
                        rCreate.Sql.Contains("CREATE UNIQUE INDEX [uq_name_name] ON [orders] ([name])") &&
                        !rCreate.Sql.Contains("ENGINE") && !rCreate.Sql.Contains("CHARSET") &&
                        !rCreate.Sql.Contains("COMMENT '主键'") && !rCreate.Sql.Contains("UNSIGNED"),
            "MySQL→SQL Server 建表翻译不对：" + rCreate.Sql);
        Check(failures, rCreate.Warnings.Exists(w => w.Contains("UNSIGNED / ZEROFILL")) &&
                        rCreate.Warnings.Exists(w => w.Contains("列注释 COMMENT")) &&
                        rCreate.Warnings.Exists(w => w.Contains("MySQL 表选项")),
            "建表翻译应给出 UNSIGNED / 列注释 / 表选项提示");

        // MySQL → Oracle：VARCHAR2 / CLOB / 身份列 / FETCH / SYSDATE / CONCAT / GROUP_CONCAT / ENUM
        var rOra = T("SELECT CONCAT(first_name, last_name), NOW() FROM t WHERE id = 1 LIMIT 10 OFFSET 5", mysql, oracle);
        Check(failures, rOra.Sql == "SELECT first_name || last_name, SYSDATE FROM t WHERE id = 1 OFFSET 5 ROWS FETCH NEXT 10 ROWS ONLY",
            "MySQL→Oracle 查询翻译不对：" + rOra.Sql);
        var rOraFetch = T("SELECT id FROM t LIMIT 10", mysql, oracle);
        Check(failures, rOraFetch.Sql == "SELECT id FROM t FETCH FIRST 10 ROWS ONLY", "Oracle 无偏移分页不对：" + rOraFetch.Sql);

        var rOraCreate = T("CREATE TABLE t (id INT AUTO_INCREMENT, name VARCHAR(20), body TEXT, status ENUM('a','b'), created DATETIME) ENGINE=InnoDB;", mysql, oracle);
        Check(failures, rOraCreate.Sql.Contains("CREATE TABLE t(id NUMBER(10) GENERATED BY DEFAULT AS IDENTITY, name VARCHAR2(20), body CLOB, status VARCHAR2(255), created TIMESTAMP)") &&
                        rOraCreate.Warnings.Exists(w => w.Contains("ENUM / SET")),
            "MySQL→Oracle 建表翻译不对：" + rOraCreate.Sql);

        var rGroupPg = T("SELECT GROUP_CONCAT(name ORDER BY id SEPARATOR '|') FROM t", mysql, pg);
        Check(failures, rGroupPg.Sql == "SELECT STRING_AGG(name, '|' ORDER BY id) FROM t",
            "PostgreSQL GROUP_CONCAT 翻译不对：" + rGroupPg.Sql);
        var rGroupOra = T("SELECT GROUP_CONCAT(name SEPARATOR '|') FROM t", mysql, oracle);
        Check(failures, rGroupOra.Sql == "SELECT LISTAGG(name, '|') FROM t",
            "Oracle GROUP_CONCAT 翻译不对：" + rGroupOra.Sql);

        // 日期函数与格式
        var rDate = T("SELECT DATE_FORMAT(created, '%Y-%m-%d %H:%i:%s') FROM t", mysql, pg);
        Check(failures, rDate.Sql == "SELECT TO_CHAR(created, 'YYYY-MM-DD HH24:MI:SS') FROM t",
            "PostgreSQL DATE_FORMAT 翻译不对：" + rDate.Sql);
        var rDateSqlite = T("SELECT DATE_FORMAT(created, '%Y-%m-%d') FROM t", mysql, sqlite);
        Check(failures, rDateSqlite.Sql == "SELECT STRFTIME('%Y-%m-%d', created) FROM t",
            "SQLite DATE_FORMAT 翻译不对：" + rDateSqlite.Sql);
        var rDateTsql = T("SELECT DATE_FORMAT(created, '%Y-%m-%d %H:%i') FROM t", mysql, tsql);
        Check(failures, rDateTsql.Sql == "SELECT FORMAT(created, 'yyyy-MM-dd HH:mm') FROM t",
            "SQL Server DATE_FORMAT 翻译不对：" + rDateTsql.Sql);

        // MySQL → SQLite
        var rSqlite = T("CREATE TABLE t (id INT AUTO_INCREMENT PRIMARY KEY, name VARCHAR(20), raw BLOB) ENGINE=InnoDB;", mysql, sqlite);
        Check(failures, rSqlite.Sql.Contains("CREATE TABLE t(id INTEGER PRIMARY KEY AUTOINCREMENT, name VARCHAR(20), raw BLOB)") &&
                        !rSqlite.Sql.Contains("ENGINE") &&
                        rSqlite.Warnings.Exists(w => w.Contains("INTEGER")),
            "MySQL→SQLite 建表翻译不对：" + rSqlite.Sql);
        var rSqliteShow = T("SHOW TABLES;", mysql, sqlite);
        Check(failures, rSqliteShow.Sql == "SELECT name FROM sqlite_master WHERE type = 'table'",
            "SQLite SHOW TABLES 翻译不对：" + rSqliteShow.Sql);
        var rSqliteTrunc = T("TRUNCATE TABLE `import_target`", mysql, sqlite);
        Check(failures, rSqliteTrunc.Sql == "DELETE FROM \"import_target\"" &&
                        rSqliteTrunc.Warnings.Exists(w => w.Contains("TRUNCATE")),
            "SQLite TRUNCATE 翻译不对：" + rSqliteTrunc.Sql);
        var rSqliteInsert = T("INSERT IGNORE INTO t (a) VALUES (1)", mysql, sqlite);
        Check(failures, rSqliteInsert.Sql == "INSERT OR IGNORE INTO t(a) VALUES (1)",
            "SQLite INSERT IGNORE 翻译不对：" + rSqliteInsert.Sql);

        // PostgreSQL → MySQL：标识符反引号、类型与 CAST
        var rPgToMy = T("SELECT \"id\", CAST(x AS TEXT) FROM \"users\" LIMIT 10", pg, mysql);
        Check(failures, rPgToMy.Sql == "SELECT `id`, CAST(x AS TEXT) FROM `users` LIMIT 10",
            "PostgreSQL→MySQL 翻译不对：" + rPgToMy.Sql);
        var rPgTable = T("CREATE TABLE \"t\" (\"b\" BYTEA, \"c\" CLOB, \"n\" NUMBER(10, 2))", pg, mysql);
        Check(failures, rPgTable.Sql == "CREATE TABLE `t` (`b` LONGBLOB, `c` LONGTEXT, `n` DECIMAL(10, 2))",
            "PostgreSQL→MySQL 类型翻译不对：" + rPgTable.Sql);

        // SQL Server → MySQL：TOP / OFFSET FETCH / ISNULL / GETDATE
        var rTsqlTop = T("SELECT TOP (5) [id] FROM [users]", tsql, mysql);
        Check(failures, rTsqlTop.Sql == "SELECT `id` FROM `users` LIMIT 5", "SQL Server→MySQL TOP 翻译不对：" + rTsqlTop.Sql);
        var rTsqlPage = T("SELECT [id] FROM [users] ORDER BY [id] OFFSET 10 ROWS FETCH NEXT 5 ROWS ONLY", tsql, mysql);
        Check(failures, rTsqlPage.Sql == "SELECT `id` FROM `users` ORDER BY `id` LIMIT 5 OFFSET 10",
            "SQL Server→MySQL OFFSET FETCH 翻译不对：" + rTsqlPage.Sql);
        var rTsqlFn = T("SELECT ISNULL(a, 0), GETDATE(), LEN(name) FROM t", tsql, mysql);
        Check(failures, rTsqlFn.Sql == "SELECT COALESCE(a, 0), NOW(), LEN(name) FROM t",
            "SQL Server→MySQL 函数翻译不对：" + rTsqlFn.Sql);

        // Oracle → MySQL：NVL / SYSDATE / FETCH FIRST
        var rOraToMy = T("SELECT NVL(a, 0), SYSDATE FROM t FETCH FIRST 5 ROWS ONLY", oracle, mysql);
        Check(failures, rOraToMy.Sql == "SELECT COALESCE(a, 0), NOW() FROM t LIMIT 5",
            "Oracle→MySQL 翻译不对：" + rOraToMy.Sql);

        // 字符串转义、注释与多语句
        var rStr = T("SELECT 'it\\'s', 'a\\\\b', \"x\" FROM t # 行尾注释\nWHERE 1 = 0; SELECT 'a;b'", mysql, pg);
        Check(failures, rStr.Sql.Contains("'it''s'") && rStr.Sql.Contains("'a\\b'") &&
                        rStr.Sql.Contains("'x'") && rStr.Sql.Contains("-- 行尾注释") &&
                        rStr.Sql.Contains(";") && rStr.Sql.Contains("'a;b'"),
            "字符串转义 / 注释 / 多语句翻译不对：" + rStr.Sql);
        var rIdent = T("SELECT `we``ird`, /* 保留 */ `select` FROM `t`", mysql, pg);
        Check(failures, rIdent.Sql.Contains("\"we`ird\"") && rIdent.Sql.Contains("\"select\"") &&
                        rIdent.Sql.Contains("/* 保留 */"),
            "标识符转义 / 块注释翻译不对：" + rIdent.Sql);

        // 未能翻译时给出提示
        var rDup = T("INSERT INTO t (id, name) VALUES (1, 'a') ON DUPLICATE KEY UPDATE name = 'b'", mysql, pg);
        Check(failures, rDup.Sql.Contains("ON DUPLICATE KEY UPDATE") &&
                        rDup.Warnings.Exists(w => w.Contains("ON DUPLICATE KEY UPDATE")),
            "MySQL UPSERT 到 PostgreSQL 应保留原文并提示：" + rDup.Sql);
        var rDupSqlite = T("INSERT INTO t (id, name) VALUES (1, 'a') ON DUPLICATE KEY UPDATE name = 'b'", mysql, sqlite);
        Check(failures, rDupSqlite.Sql.Contains("ON CONFLICT DO UPDATE SET name = 'b'"),
            "MySQL UPSERT 到 SQLite 应转为 ON CONFLICT DO UPDATE：" + rDupSqlite.Sql);
        var rShowOra = T("SHOW DATABASES", mysql, oracle);
        Check(failures, rShowOra.Sql.StartsWith("-- 未翻译", System.StringComparison.Ordinal) &&
                        rShowOra.Warnings.Exists(w => w.Contains("SHOW DATABASES")),
            "Oracle SHOW DATABASES 应注释并提示：" + rShowOra.Sql);
        var rUsePg = T("USE `shop`", mysql, pg);
        Check(failures, rUsePg.Sql.Contains("SET search_path TO \"shop\"") &&
                        rUsePg.Warnings.Exists(w => w.Contains("search_path")),
            "PostgreSQL USE 应转为 SET search_path 并提示：" + rUsePg.Sql);
        var rUseOra = T("USE `shop`", mysql, oracle);
        Check(failures, rUseOra.Sql.StartsWith("-- 未翻译", System.StringComparison.Ordinal),
            "Oracle USE 应注释并提示：" + rUseOra.Sql);

        // 空输入与下划线/分号不拆语句
        Check(failures, DbSqlDialectTranslator.Translate("  ", mysql, pg).Sql == "  ", "空输入应原样返回");
        var rTwo = T("SELECT 1; SELECT 2", mysql, pg);
        Check(failures, rTwo.Sql == "SELECT 1;\nSELECT 2", "多条语句应保留分号并分行：" + rTwo.Sql.Replace("\n", "\\n"));
    }

    private static void ProviderTests(List<string> failures)
    {
        // 数据库类型目录与别名
        Check(failures, DbProviderCatalog.All.Count == 5, "数据库类型目录应有 5 种");
        Check(failures, DbProviderCatalog.Get("pgsql").Kind == DbProviderKind.PostgreSql &&
                        DbProviderCatalog.Get("postgres").Kind == DbProviderKind.PostgreSql &&
                        DbProviderCatalog.Get("mssql").Kind == DbProviderKind.SqlServer &&
                        DbProviderCatalog.Get("sqlite3").Kind == DbProviderKind.Sqlite &&
                        DbProviderCatalog.Get("hbase").Kind == DbProviderKind.HBase &&
                        DbProviderCatalog.Get("mariadb").Kind == DbProviderKind.MySql &&
                        DbProviderCatalog.Get("未知").Kind == DbProviderKind.MySql,
            "数据库类型别名映射不对");
        Check(failures, DbProviderCatalog.SqlProviders.Count() == 4, "支持 SQL 的数据库类型应为 4 种（不含 HBase）");
        Check(failures, DbProviderCatalog.HBase.SupportsSql == false && DbProviderCatalog.HBase.SupportsTableEditing == false,
            "HBase 不应开放 SQL 与表编辑");
        Check(failures, DbProviderCatalog.Sqlite.IsFileDatabase && !DbProviderCatalog.MySql.IsFileDatabase &&
                        DbProviderCatalog.Sqlite.DefaultPort == 0 && DbProviderCatalog.PostgreSql.DefaultPort == 5432 &&
                        DbProviderCatalog.SqlServer.DefaultPort == 1433 && DbProviderCatalog.HBase.DefaultPort == 8080,
            "数据库类型默认端口/文件库标记不对");

        // 标识符引用与字符串转义按类型切换
        Check(failures, DbIdentifierQuoting.Quote("a`b", DbIdentifierQuoteStyle.Backtick) == "`a``b`", "反引号转义不对");
        Check(failures, DbIdentifierQuoting.Quote("a\"b", DbIdentifierQuoteStyle.DoubleQuote) == "\"a\"\"b\"", "双引号转义不对");
        Check(failures, DbIdentifierQuoting.Quote("a]b", DbIdentifierQuoteStyle.Bracket) == "[a]]b]", "方括号转义不对");
        Check(failures, DbIdentifierQuoting.EscapeString("a'b\\c", DbProviderKind.MySql) == "a''b\\\\c",
            "MySQL 字符串转义应双写单引号并转义反斜杠");
        Check(failures, DbIdentifierQuoting.EscapeString("a'b\\c", DbProviderKind.PostgreSql) == "a''b\\c",
            "PostgreSQL 字符串转义只应双写单引号");

        // 驱动目录：四个 ADO.NET 驱动都有包清单且 SHA512 为合法 Base64（64 字节）；HBase 无下载驱动
        foreach (var provider in new[]
                 {
                     DbProviderCatalog.MySql, DbProviderCatalog.Sqlite, DbProviderCatalog.PostgreSql, DbProviderCatalog.SqlServer
                 })
        {
            var def = DbDriverCatalog.Find(provider.DriverId);
            Check(failures, def != null && def.Packages.Count > 0 &&
                            def.Packages.All(p => !string.IsNullOrEmpty(p.Id) && !string.IsNullOrEmpty(p.Version) &&
                                                  Convert.FromBase64String(p.Sha512Base64).Length == 64),
                provider.ShortName + " 驱动目录缺少包或 SHA512 非法");
            Check(failures, def != null && !string.IsNullOrEmpty(def.EntryAssemblyName) && !string.IsNullOrEmpty(def.EntryTypeName),
                provider.ShortName + " 驱动目录缺少入口程序集/类型");
        }
        Check(failures, DbDriverCatalog.Find("hbase") == null && DbDriverCatalog.Find("h2") == null,
            "HBase 不应要求下载 NuGet 驱动，且不再内置 H2");

        // 连接串：MySQL
        var mysqlProfile = new DbConnectionProfile
        {
            ProviderId = "mysql", Host = "db.local", Port = 3307, Username = "u", Database = "shop",
            SslMode = "Required", UrlParameters = "Pooling=true&charset=utf8mb4",
            ConnectTimeoutSeconds = 9
        };
        string mysqlCs = DbAdoSession.BuildConnectionString(mysqlProfile, "p@ss");
        var mb = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = mysqlCs };
        Check(failures, mb["Server"] as string == "db.local" && mb["Port"] as string == "3307" &&
                        mb["User ID"] as string == "u" && mb["Password"] as string == "p@ss" &&
                        mb["Database"] as string == "shop" && mb["SslMode"] as string == "Required" &&
                        mb["Connection Timeout"] as string == "9" &&
                        mb["Pooling"] as string == "false" && mb["Allow Load Local Infile"] as string == "false" &&
                        mb["Default Command Timeout"] as string == "0" && mb["charset"] as string == "utf8mb4",
            "MySQL 连接串不对：" + mysqlCs);

        // 连接串：SQLite（只读模式、拒绝被 URL 参数覆盖 Data Source）
        var sqliteProfile = new DbConnectionProfile
        {
            ProviderId = "sqlite", Database = @"C:\data\a.db", ReadOnly = true,
            UrlParameters = "Data Source=evil&Cache=Shared", ConnectTimeoutSeconds = 5
        };
        string sqliteCs = DbAdoSession.BuildConnectionString(sqliteProfile, "");
        var sb = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = sqliteCs };
        Check(failures, sb["Data Source"] as string == @"C:\data\a.db" && sb["Mode"] as string == "ReadOnly" &&
                        sb["Cache"] as string == "Shared" && sb["Default Timeout"] as string == "5",
            "SQLite 连接串不对：" + sqliteCs);

        // 连接串：PostgreSQL（默认端口/库/用户、SSL 模式映射、关键键禁止覆盖）
        var pgProfile = new DbConnectionProfile
        {
            ProviderId = "postgresql", Host = "pg.local", Port = 0, Database = "", Username = "",
            SslMode = "None", UrlParameters = "Host=evil&Application Name=wxd"
        };
        string pgCs = DbAdoSession.BuildConnectionString(pgProfile, "secret");
        var pb = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = pgCs };
        Check(failures, pb["Host"] as string == "pg.local" && pb["Port"] as string == "5432" &&
                        pb["Database"] as string == "postgres" && pb["Username"] as string == "postgres" &&
                        pb["SSL Mode"] as string == "Disable" && pb["Pooling"] as string == "false" &&
                        pb["Command Timeout"] as string == "0" && pb["Application Name"] as string == "wxd",
            "PostgreSQL 连接串不对：" + pgCs);

        // 连接串：SQL Server（host,port、加密与证书信任、默认 master/sa）
        var ssProfile = new DbConnectionProfile
        {
            ProviderId = "sqlserver", Host = "ms.local", Port = 0, Database = "", Username = "",
            SslMode = "None"
        };
        string ssCs = DbAdoSession.BuildConnectionString(ssProfile, "sa-pwd");
        var ssb = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = ssCs };
        Check(failures, ssb["Data Source"] as string == "ms.local,1433" &&
                        ssb["Initial Catalog"] as string == "master" && ssb["User ID"] as string == "sa" &&
                        ssb["Encrypt"] as string == "False" && ssb["TrustServerCertificate"] as string == "True" &&
                        ssb["Pooling"] as string == "false",
            "SQL Server 连接串不对：" + ssCs);
        var ssProfile2 = new DbConnectionProfile { ProviderId = "sqlserver", Host = "ms.local", SslMode = "VerifyFull" };
        var ssb2 = new System.Data.Common.DbConnectionStringBuilder
        {
            ConnectionString = DbAdoSession.BuildConnectionString(ssProfile2, "x")
        };
        Check(failures, ssb2["Encrypt"] as string == "True" && ssb2["TrustServerCertificate"] as string == "False",
            "SQL Server VerifyFull 应启用加密并校验证书");

        // 不再内置 H2（原先只支持 Java 桥接），未知/已移除类型回退 MySQL
        Check(failures, DbProviderCatalog.Get("h2").Kind == DbProviderKind.MySql &&
                        !DbProviderCatalog.All.Any(p => p.ProviderId == "h2"),
            "H2 已移除，应回退默认 MySQL");

        // 按数据库类型生成 SQL 片段（引用符与分页语法）
        try
        {
            DbIdentifierQuoting.SetProvider(DbProviderCatalog.PostgreSql);
            var pgQuery = new DbQuerySpec { Limit = 10 };
            pgQuery.Tables.Add(new DbQueryTable { Database = "public", Name = "orders" });
            pgQuery.Columns.Add(new DbQueryColumn { Table = "orders", Name = "id" });
            string? pgSql = DbQueryBuilderCatalog.BuildSql(pgQuery, out _);
            Check(failures, pgSql == "SELECT\n  \"orders\".\"id\"\nFROM \"public\".\"orders\"\nLIMIT 10;",
                "PostgreSQL 查询构建器 SQL 不对：" + pgSql);
            var pgCols = new List<DbColumnInfo>
            {
                new() { Name = "id", ColumnType = "integer", Key = "PRI" },
                new() { Name = "name", ColumnType = "text" }
            };
            string pgSelect = DbStatementTemplates.Select("public", "orders", pgCols, 50);
            Check(failures, pgSelect.Contains("FROM \"public\".\"orders\"") && pgSelect.Contains("LIMIT 50;"),
                "PostgreSQL SELECT 模板不对：" + pgSelect);
            string pgUpdate = DbStatementTemplates.Update("public", "orders", pgCols);
            Check(failures, pgUpdate.Contains("\"name\" = ?") && pgUpdate.Contains("WHERE\n  \"id\" = ?"),
                "PostgreSQL UPDATE 模板不对：" + pgUpdate);
            string pgDeleteNoPk = DbStatementTemplates.Delete("public", "orders",
                new List<DbColumnInfo> { new() { Name = "name", ColumnType = "text" } });
            Check(failures, pgDeleteNoPk.Contains("\"name\" IS NOT DISTINCT FROM ?"),
                "PostgreSQL 无主键 DELETE 应使用 IS NOT DISTINCT FROM：" + pgDeleteNoPk);

            DbIdentifierQuoting.SetProvider(DbProviderCatalog.SqlServer);
            var ssQuery = new DbQuerySpec { Limit = 10 };
            ssQuery.Tables.Add(new DbQueryTable { Database = "dbo", Name = "orders" });
            ssQuery.Columns.Add(new DbQueryColumn { Table = "orders", Name = "id" });
            string? ssSql = DbQueryBuilderCatalog.BuildSql(ssQuery, out _);
            Check(failures, ssSql == "SELECT TOP (10)\n  [orders].[id]\nFROM [dbo].[orders];",
                "SQL Server 查询构建器应使用 TOP 而非 LIMIT：" + ssSql);
            string ssSelect = DbStatementTemplates.Select("dbo", "orders", pgCols, 20);
            Check(failures, ssSelect.Contains("SELECT TOP (20)") && !ssSelect.Contains("LIMIT") &&
                            ssSelect.Contains("[dbo].[orders]"),
                "SQL Server SELECT 模板不对：" + ssSelect);
            string ssDeleteNoPk = DbStatementTemplates.Delete("dbo", "orders",
                new List<DbColumnInfo> { new() { Name = "name", ColumnType = "nvarchar" } });
            Check(failures, ssDeleteNoPk.Contains("([name] = ? OR ([name] IS NULL AND ? IS NULL))"),
                "SQL Server 无主键 DELETE 模板不对：" + ssDeleteNoPk);

            DbIdentifierQuoting.SetProvider(DbProviderCatalog.Sqlite);
            var sqQuery = new DbQuerySpec { Limit = 5 };
            sqQuery.Tables.Add(new DbQueryTable { Database = "main", Name = "items" });
            sqQuery.Columns.Add(new DbQueryColumn { Table = "items", Name = "id" });
            string? sqSql = DbQueryBuilderCatalog.BuildSql(sqQuery, out _);
            Check(failures, sqSql == "SELECT\n  \"items\".\"id\"\nFROM \"main\".\"items\"\nLIMIT 5;",
                "SQLite 查询构建器 SQL 不对：" + sqSql);
            string sqDeleteNoPk = DbStatementTemplates.Delete("main", "items",
                new List<DbColumnInfo> { new() { Name = "name", ColumnType = "TEXT" } });
            Check(failures, sqDeleteNoPk.Contains("\"name\" IS ?"), "SQLite 无主键 DELETE 应使用 IS：" + sqDeleteNoPk);
        }
        finally
        {
            DbIdentifierQuoting.SetProvider(null);
        }

        // 只读连接白名单：新数据库类型的只读语句放行
        Check(failures, !DbSession.IsWriteStatement("PRAGMA table_info(t)"), "PRAGMA 应放行");
        Check(failures, !DbSession.IsWriteStatement("SET search_path TO public"), "SET 应放行");
        Check(failures, DbSession.IsWriteStatement("ATTACH DATABASE 'x' AS y"), "ATTACH 应被拦截");
        Check(failures, !DbSession.IsWriteStatement("PRAGMA journal_mode"), "PRAGMA 属于只读白名单");
    }

    private static void Check(List<string> failures, bool ok, string message)
    {
        if (!ok) failures.Add(message);
    }
}
