using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using wxd.files.winforms;

namespace wxd.files.winforms.RegressionTests
{
    internal static partial class Program
    {
        private static void RunDbToolTests()
        {
            Run("DB SQL拆分 字符串/注释/反引号内分号不拆", Test_DbSqlSplitter);
            Run("DB SQL拆分 空输入与多语句", Test_DbSqlSplitterEdges);
            Run("DB 凭据 DPAPI 往返与无效密文", Test_DbCredentialProtector);
            Run("DB 连接档案 保存读取与密码不落明文", Test_DbProfileStore);
            Run("DB 值格式化 NULL/二进制/日期/标识符转义", Test_DbValueFormatter);
            Run("DB 驱动目录 固定版本与SHA512格式", Test_DbDriverCatalog);
            Run("DB DDL构造 列增删改/注释/默认值", Test_DbDdlAlterColumns);
            Run("DB DDL构造 主键与索引变动", Test_DbDdlPkAndIndexes);
            Run("DB DDL构造 校验（重复列/空类型/保留索引名）", Test_DbDdlValidation);
            Run("DB DDL构造 无改动返回空", Test_DbDdlNoChanges);
        }

        private static void Test_DbSqlSplitter()
        {
            string sql = "SELECT 'a;b' AS s; -- comment; not split\n" +
                         "SELECT 1 /* ; */;\n" +
                         "# line; comment\n" +
                         "SELECT `weird;name` FROM t;";
            var parts = SqlScriptSplitter.Split(sql);
            AssertEq(3, parts.Count, "语句数量");
            Assert(parts[0].Contains("'a;b'"), "单引号内分号不应拆分");
            Assert(parts[1].Contains("SELECT 1") && parts[1].Contains("/* ; */"), "块注释内分号不应拆分");
            Assert(parts[2].Contains("`weird;name`"), "反引号内分号不应拆分");

            var escaped = SqlScriptSplitter.Split("SELECT 'it''s; ok', \"x;y\";SELECT 2");
            AssertEq(2, escaped.Count, "双引号与转义单引号");
            Assert(escaped[0].Contains("it''s; ok"), "转义单引号保留");
            AssertEq("SELECT 2", escaped[1], "尾语句去空白");
        }

        private static void Test_DbSqlSplitterEdges()
        {
            AssertEq(0, SqlScriptSplitter.Split("").Count, "空串");
            AssertEq(0, SqlScriptSplitter.Split("   ;  ;; ").Count, "仅分号空白");
            var list = SqlScriptSplitter.Split("UPDATE t SET a=1; DELETE FROM t WHERE id=2;");
            AssertEq(2, list.Count, "两条语句");
            AssertEq("UPDATE t SET a=1", list[0], "第一句");
            AssertEq("DELETE FROM t WHERE id=2", list[1], "第二句");
        }

        private static void Test_DbCredentialProtector()
        {
            string plain = "p@ss中文;\"'";
            string cipher = DbCredentialProtector.Protect(plain);
            Assert(cipher.Length > 0, "密文不能为空");
            Assert(cipher != plain, "密文不能等于明文");
            Assert(!cipher.Contains("p@ss"), "密文不应包含明文片段");
            AssertEq(plain, DbCredentialProtector.Unprotect(cipher), "DPAPI 往返");
            AssertEq("", DbCredentialProtector.Protect(""), "空密码");
            AssertEq("", DbCredentialProtector.Unprotect(""), "空密文");
            AssertEq("", DbCredentialProtector.Unprotect("not-base64"), "非法密文不崩溃");
        }

        private static void Test_DbProfileStore()
        {
            string dir = NewTempDir();
            try
            {
                string path = Path.Combine(dir, "db-connections.json");
                var store = new DbProfileStore(path);
                var profile = new DbConnectionProfile
                {
                    Name = "本地测试",
                    Host = "127.0.0.1",
                    Port = 3307,
                    Database = "demo_db",
                    Username = "root",
                    PasswordCipher = DbCredentialProtector.Protect("secret123"),
                    SslMode = "Required",
                    ConnectTimeoutSeconds = 8
                };
                Assert(store.Save(new List<DbConnectionProfile> { profile }, out string err), "保存失败: " + err);
                string raw = File.ReadAllText(path);
                Assert(!raw.Contains("secret123"), "配置文件不能出现明文密码");
                Assert(raw.Contains(profile.Id), "配置文件包含连接 ID");

                var loaded = store.Load();
                AssertEq(1, loaded.Count, "读取数量");
                AssertEq("本地测试", loaded[0].Name, "名称");
                AssertEq(3307, loaded[0].Port, "端口");
                AssertEq("demo_db", loaded[0].Database, "默认库");
                AssertEq("Required", loaded[0].SslMode, "SSL 模式");
                AssertEq(8, loaded[0].ConnectTimeoutSeconds, "连接超时");
                AssertEq("secret123", DbCredentialProtector.Unprotect(loaded[0].PasswordCipher), "密码解密");
                AssertEq("127.0.0.1:3307/demo_db", loaded[0].DisplayEndpoint, "端点显示");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void Test_DbValueFormatter()
        {
            AssertEq("NULL", DbValueFormatter.Format(null), "null");
            AssertEq("NULL", DbValueFormatter.Format(DBNull.Value), "DBNull");
            Assert(DbValueFormatter.IsNull(DBNull.Value), "DBNull 判定");
            AssertEq("", DbValueFormatter.Format(""), "空串与 NULL 区分");
            AssertEq("0x0102FF", DbValueFormatter.Format(new byte[] { 1, 2, 255 }), "二进制预览");
            Assert(DbValueFormatter.Format(new byte[20]).Contains("20 字节"), "大二进制含长度");
            AssertEq("2026-12-01 10:20:30", DbValueFormatter.Format(new DateTime(2026, 12, 1, 10, 20, 30)), "日期时间");
            AssertEq("2026-12-01", DbValueFormatter.Format(new DateTime(2026, 12, 1)), "纯日期");
            AssertEq("`a``b`", DbValueFormatter.QuoteIdentifier("a`b"), "反引号转义");
        }

        private static void Test_DbDriverCatalog()
        {
            var def = DbDriverCatalog.Mysql;
            AssertEq("mysql", def.ProviderId, "provider");
            AssertEq("2.3.7", def.Version, "固定驱动版本");
            AssertEq("MySqlConnector", def.EntryAssemblyName, "入口程序集");
            AssertEq("MySqlConnector.MySqlConnection", def.EntryTypeName, "入口类型");
            AssertEq(2, def.Packages.Count, "MySQL 根包+依赖包");
            Assert(def.Packages.Any(p => p.Id == "MySqlConnector" && p.Version == "2.3.7"), "包含 MySqlConnector");
            Assert(def.Packages.Any(p => p.Id == "Microsoft.Extensions.Logging.Abstractions" && p.Version == "7.0.1"), "包含日志依赖");
            foreach (var p in def.Packages)
            {
                byte[] hash = Convert.FromBase64String(p.Sha512Base64);
                AssertEq(64, hash.Length, p.Id + " SHA512 长度");
                Assert(p.Sha512Base64 != p.Sha512Hex, "Base64 与 Hex 应不同");
            }
        }

        private static List<DbColumnInfo> SampleColumns() => new()
        {
            new DbColumnInfo { Name = "id", ColumnType = "int(11)", AllowNull = false, Key = "PRI", Extra = "auto_increment" },
            new DbColumnInfo { Name = "name", ColumnType = "varchar(50)", AllowNull = false },
            new DbColumnInfo { Name = "old_col", ColumnType = "text", AllowNull = true }
        };

        private static List<DbIndexInfo> SampleIndexes() => new()
        {
            new DbIndexInfo { Name = "PRIMARY", Primary = true, Unique = true, Columns = { "id" } },
            new DbIndexInfo { Name = "idx_name", Unique = false, Columns = { "name" } }
        };

        private static void Test_DbDdlAlterColumns()
        {
            var cols = SampleColumns();
            var idxs = SampleIndexes();
            var edits = new List<DbColumnEdit>
            {
                new()
                {
                    Original = cols[0], Name = "id", ColumnType = "int(11)", AllowNull = false,
                    PrimaryKey = true, AutoIncrement = true
                },
                new()
                {
                    Original = cols[1], Name = "name", ColumnType = "varchar(100)", AllowNull = true,
                    DefaultValue = "abc", Comment = "姓名's"
                },
                new()
                {
                    Original = null, Name = "email", ColumnType = "varchar(200)", AllowNull = false,
                    DefaultValue = "''"
                }
            };
            var r = DbTableDdlBuilder.BuildAlterTable("demo", "users", cols, edits, idxs,
                new List<DbIndexEdit>());
            Assert(r.Success, "构造应成功: " + r.Error);
            Assert(r.HasChanges, "应有变更");
            Assert(r.Sql.StartsWith("ALTER TABLE `demo`.`users`"), "ALTER 表名: " + r.Sql);
            Assert(r.Sql.Contains("DROP COLUMN `old_col`"), "删除列");
            Assert(r.Sql.Contains("MODIFY COLUMN `name` varchar(100) NULL DEFAULT 'abc' COMMENT '姓名''s'"), "修改列: " + r.Sql);
            Assert(r.Sql.Contains("ADD COLUMN `email` varchar(200) NOT NULL DEFAULT ''"), "新增列: " + r.Sql);
            Assert(!r.Sql.Contains("MODIFY COLUMN `id`"), "未改动列不应出现: " + r.Sql);
        }

        private static void Test_DbDdlPkAndIndexes()
        {
            var cols = SampleColumns();
            var idxs = SampleIndexes();
            var edits = new List<DbColumnEdit>
            {
                new() { Original = cols[0], Name = "id", ColumnType = "int(11)", AllowNull = false, AutoIncrement = true }, // 取消主键
                new() { Original = cols[1], Name = "name", ColumnType = "varchar(50)", AllowNull = false, PrimaryKey = true },
                new() { Original = null, Name = "code", ColumnType = "varchar(20)", AllowNull = false, PrimaryKey = true }
            };
            var idxEdits = new List<DbIndexEdit>
            {
                // 原 idx_name 被删除；新增唯一索引；新增含前缀列的普通索引
                new() { Original = null, Name = "uk_name", Unique = true, ColumnsText = "name, code" },
                new() { Original = null, Name = "idx_prefix", Unique = false, ColumnsText = "name(10)" }
            };
            var r = DbTableDdlBuilder.BuildAlterTable("demo", "users", cols, edits, idxs, idxEdits);
            Assert(r.Success, "构造应成功: " + r.Error);
            Assert(r.Sql.Contains("DROP PRIMARY KEY"), "旧主键删除");
            Assert(r.Sql.Contains("DROP COLUMN `old_col`"), "删除列仍在");
            Assert(r.Sql.Contains("ADD PRIMARY KEY (`name`, `code`)"), "复合主键: " + r.Sql);
            Assert(r.Sql.Contains("DROP INDEX `idx_name`"), "删除旧索引");
            Assert(r.Sql.Contains("ADD UNIQUE INDEX `uk_name` (`name`, `code`)"), "唯一索引: " + r.Sql);
            Assert(r.Sql.Contains("ADD INDEX `idx_prefix` (`name`(10))"), "前缀索引: " + r.Sql);
            int dropPk = r.Sql.IndexOf("DROP PRIMARY KEY", StringComparison.Ordinal);
            int addPk = r.Sql.IndexOf("ADD PRIMARY KEY", StringComparison.Ordinal);
            Assert(dropPk >= 0 && addPk > dropPk, "主键先删后加");
        }

        private static void Test_DbDdlValidation()
        {
            var cols = SampleColumns();
            var idxs = SampleIndexes();
            var dup = new List<DbColumnEdit>
            {
                new() { Original = cols[0], Name = "id", ColumnType = "int", AllowNull = false },
                new() { Original = null, Name = "ID", ColumnType = "int", AllowNull = true }
            };
            var r1 = DbTableDdlBuilder.BuildAlterTable("demo", "t", cols, dup, idxs, new List<DbIndexEdit>());
            Assert(!r1.Success && r1.Error.Contains("重复"), "重复列名");

            var noType = new List<DbColumnEdit>
            {
                new() { Original = cols[0], Name = "id", ColumnType = " ", AllowNull = false }
            };
            var r2 = DbTableDdlBuilder.BuildAlterTable("demo", "t", cols, noType, idxs, new List<DbIndexEdit>());
            Assert(!r2.Success && r2.Error.Contains("类型"), "空类型");

            var badIdx = new List<DbIndexEdit>
            {
                new() { Name = "primary", ColumnsText = "id" }
            };
            var r3 = DbTableDdlBuilder.BuildAlterTable("demo", "t", cols,
                new List<DbColumnEdit> { new() { Original = cols[0], Name = "id", ColumnType = "int", AllowNull = false } },
                idxs, badIdx);
            Assert(!r3.Success && r3.Error.Contains("PRIMARY"), "保留索引名");

            var twoAuto = new List<DbColumnEdit>
            {
                new() { Original = cols[0], Name = "id", ColumnType = "int", AllowNull = false, AutoIncrement = true },
                new() { Original = null, Name = "id2", ColumnType = "int", AllowNull = false, AutoIncrement = true }
            };
            var r4 = DbTableDdlBuilder.BuildAlterTable("demo", "t", cols, twoAuto, idxs, new List<DbIndexEdit>());
            Assert(!r4.Success && r4.Error.Contains("AUTO_INCREMENT"), "多自增列");

            var noCols = DbTableDdlBuilder.BuildAlterTable("demo", "t", cols, new List<DbColumnEdit>(), idxs, new List<DbIndexEdit>());
            Assert(!noCols.Success, "至少保留一列");
        }

        private static void Test_DbDdlNoChanges()
        {
            var cols = SampleColumns();
            var idxs = SampleIndexes();
            var edits = cols.Select(c => new DbColumnEdit
            {
                Original = c,
                Name = c.Name,
                ColumnType = c.ColumnType,
                AllowNull = c.AllowNull,
                PrimaryKey = c.IsPrimaryKey,
                AutoIncrement = c.IsAutoIncrement,
                DefaultValue = c.HasDefault ? c.DefaultValue : "",
                Comment = c.Comment
            }).ToList();
            var idxEdits = idxs.Where(i => !i.Primary).Select(i => new DbIndexEdit
            {
                Original = i, Name = i.Name, Unique = i.Unique, ColumnsText = i.ColumnsText
            }).ToList();
            var r = DbTableDdlBuilder.BuildAlterTable("demo", "t", cols, edits, idxs, idxEdits);
            Assert(r.Success, "构造应成功: " + r.Error);
            Assert(!r.HasChanges, "无改动不应生成 SQL: " + r.Sql);
        }
    }
}
