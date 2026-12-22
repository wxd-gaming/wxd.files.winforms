using wxd.files.winforms;

namespace wxd.files.wpf.TableTests;

/// <summary>数据库管理操作纯逻辑回归：会话/进程列表、KILL 语句、用户权限、运维对象源码、备份记录。</summary>
internal static class DbAdminTests
{
    public static void Run(List<string> failures)
    {
        ProcessCatalogTests(failures);
        UserCatalogTests(failures);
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
        Check(failures, DbMysqlSession.IsWriteStatement("KILL 42"), "KILL 应被识别为写语句（只读连接需拦截）");
        Check(failures, DbMysqlSession.IsWriteStatement("KILL QUERY 42"), "KILL QUERY 应被识别为写语句");
        Check(failures, !DbMysqlSession.IsWriteStatement(DbProcessCatalog.ProcessListSql), "SHOW FULL PROCESSLIST 应放行");

        // 展示文本
        var info = list[0];
        Check(failures, DbProcessCatalog.Title(info).Contains("#12") && DbProcessCatalog.Title(info).Contains("shop"),
            "标题行缺少 Id 或库：" + DbProcessCatalog.Title(info));
        Check(failures, DbProcessCatalog.Detail(info).Contains("Sending data") &&
                        DbProcessCatalog.Detail(info).Contains("select * from orders"), "副行缺少状态或 SQL");
        Check(failures, DbProcessCatalog.FormatElapsed(3725).Contains("1 小时") &&
                        DbProcessCatalog.FormatElapsed(90).Contains("1 分"), "耗时格式不对");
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
    }

    private static void Check(List<string> failures, bool ok, string message)
    {
        if (!ok) failures.Add(message);
    }
}
