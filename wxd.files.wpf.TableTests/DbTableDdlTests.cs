using wxd.files.winforms;

namespace wxd.files.wpf.TableTests;

/// <summary>表结构设计 DDL 构造回归：MySQL 兼容、PostgreSQL / SQL Server 方言、SQLite 原生 ALTER 与重建表。</summary>
internal static class DbTableDdlTests
{
    public static void Run(List<string> failures)
    {
        MySqlTests(failures);
        PostgreSqlTests(failures);
        SqlServerTests(failures);
        SqliteTests(failures);
        ProviderCapabilityTests(failures);
    }

    private static void ProviderCapabilityTests(List<string> failures)
    {
        Check(failures, DbProviderCatalog.MySql.SupportsTableDesign && DbProviderCatalog.MySql.SupportsViewSourceEdit,
            "MySQL 应支持表设计与视图源码编辑");
        Check(failures, DbProviderCatalog.Sqlite.SupportsTableDesign && !DbProviderCatalog.Sqlite.SupportsViewSourceEdit,
            "SQLite 应支持表设计且不支持 MySQL 风格的视图源码编辑");
        Check(failures, DbProviderCatalog.PostgreSql.SupportsTableDesign && !DbProviderCatalog.PostgreSql.SupportsViewSourceEdit,
            "PostgreSQL 应支持表设计");
        Check(failures, DbProviderCatalog.SqlServer.SupportsTableDesign && !DbProviderCatalog.SqlServer.SupportsViewSourceEdit,
            "SQL Server 应支持表设计");
        Check(failures, !DbProviderCatalog.HBase.SupportsTableDesign, "HBase 不支持表设计");
        Check(failures, DbTableDdlBuilder.GetColumnTypes(DbProviderKind.PostgreSql).Contains("jsonb") &&
                        DbTableDdlBuilder.GetColumnTypes(DbProviderKind.SqlServer).Contains("nvarchar(100)") &&
                        DbTableDdlBuilder.GetColumnTypes(DbProviderKind.Sqlite).Contains("integer") &&
                        DbTableDdlBuilder.GetColumnTypes(DbProviderKind.MySql).Contains("tinyint"),
            "各方言列类型候选不对");
    }

    // ==================== MySQL ====================

    private static void MySqlTests(List<string> failures)
    {
        var originals = new List<DbColumnInfo>
        {
            Col("id", "int", false, pk: true, autoInc: true),
            Col("name", "varchar(50)", false)
        };
        var edits = new List<DbColumnEdit>
        {
            Edit(originals[0], primaryKey: true, autoInc: true, allowNull: false),
            Edit(originals[1], allowNull: false),
            new() { Name = "title", ColumnType = "varchar(100)", AllowNull = true, Comment = "标题" }
        };
        var r = DbTableDdlBuilder.BuildAlterTable("shop", "orders", originals, edits,
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>());
        Check(failures, r.Success && r.Sql.Contains("ALTER TABLE `shop`.`orders`") &&
                        r.Sql.Contains("ADD COLUMN `title` varchar(100) NULL COMMENT '标题'"),
            "MySQL 方言应保持原有反引号 ALTER 语法：" + r.Sql + " / " + r.Error);
    }

    // ==================== PostgreSQL ====================

    private static void PostgreSqlTests(List<string> failures)
    {
        var originals = new List<DbColumnInfo>
        {
            Col("id", "integer", false, pk: true),
            Col("name", "character varying(50)", false),
            Col("old_col", "text", true),
            Col("customer_id", "integer", true)
        };
        originals[1].Comment = "旧名";
        var indexOriginals = new List<DbIndexInfo>
        {
            new() { Name = "orders_pkey", Primary = true, Unique = true, ConstraintName = "orders_pkey", Columns = { "id" } },
            new() { Name = "orders_name_key", Unique = true, ConstraintName = "orders_name_key", Columns = { "name" } }
        };
        var fkOriginals = new List<DbForeignKeyInfo>
        {
            new()
            {
                Name = "fk_orders_customer", Columns = { "customer_id" }, ReferencedDatabase = "public",
                ReferencedTable = "customers", ReferencedColumns = { "id" }, OnDelete = "NO ACTION", OnUpdate = "NO ACTION"
            }
        };
        var edits = new List<DbColumnEdit>
        {
            Edit(originals[0], primaryKey: true, allowNull: false),
            Edit(originals[1], name: "title", type: "character varying(100)", allowNull: true, comment: "标题"),
            Edit(originals[3], allowNull: true),
            new() { Name = "amount", ColumnType = "numeric(10,2)", AllowNull = false, DefaultValue = "0", Comment = "金额" },
            new() { Name = "seq", ColumnType = "bigint", AllowNull = false, AutoIncrement = true }
        };
        var indexEdits = new List<DbIndexEdit>
        {
            new() { Name = "idx_title", Unique = true, ColumnsText = "title" },
            new() { Name = "idx_amount", Unique = false, ColumnsText = "amount" }
        };
        var fkEdits = new List<DbForeignKeyEdit>
        {
            new()
            {
                Original = fkOriginals[0], Name = "fk_orders_customer", ColumnsText = "customer_id",
                ReferencedDatabase = "public", ReferencedTable = "customers", ReferencedColumnsText = "id",
                OnDelete = "NO ACTION", OnUpdate = "NO ACTION"
            },
            new()
            {
                Name = "fk_orders_amount", ColumnsText = "id", ReferencedDatabase = "public",
                ReferencedTable = "customers", ReferencedColumnsText = "id", OnDelete = "CASCADE", OnUpdate = "NO ACTION"
            }
        };
        // 上面新增 FK 引用了不存在的本表列 id 之外？id 存在
        var r = DbTableDdlBuilder.BuildAlterTable("public", "orders", originals, edits,
            indexOriginals, indexEdits, fkOriginals, fkEdits,
            new DbTableDesignContext { Kind = DbProviderKind.PostgreSql, ServerVersion = "16.0" });
        Check(failures, r.Success, "PostgreSQL DDL 生成失败：" + r.Error);
        if (r.Success)
        {
            string sql = r.Sql;
            Check(failures, sql.Contains("ALTER TABLE \"public\".\"orders\" RENAME COLUMN \"name\" TO \"title\";"),
                "PG 缺少重命名列：" + sql);
            Check(failures, sql.Contains("ALTER COLUMN \"title\" TYPE character varying(100) USING \"title\"::character varying(100)"),
                "PG 缺少改类型 USING：" + sql);
            Check(failures, sql.Contains("ALTER COLUMN \"title\" DROP NOT NULL"),
                "PG 缺少取消 NOT NULL：" + sql);
            Check(failures, sql.Contains("ALTER TABLE \"public\".\"orders\" DROP COLUMN \"old_col\";"),
                "PG 缺少删除列：" + sql);
            Check(failures, sql.Contains("ADD COLUMN \"amount\" numeric(10,2) NOT NULL DEFAULT 0;"),
                "PG 缺少新增列默认值：" + sql);
            Check(failures, sql.Contains("ADD COLUMN \"seq\" bigint NOT NULL GENERATED BY DEFAULT AS IDENTITY;"),
                "PG 缺少 IDENTITY 新增列：" + sql);
            Check(failures, sql.Contains("ALTER TABLE \"public\".\"orders\" DROP CONSTRAINT \"orders_name_key\";"),
                "PG 缺少删除唯一约束：" + sql);
            Check(failures, sql.Contains("CREATE UNIQUE INDEX \"public\".\"idx_title\" ON \"public\".\"orders\" (\"title\");"),
                "PG 缺少创建唯一索引：" + sql);
            Check(failures, sql.Contains("CREATE INDEX \"public\".\"idx_amount\" ON \"public\".\"orders\" (\"amount\");"),
                "PG 缺少创建普通索引：" + sql);
            Check(failures, sql.Contains("COMMENT ON COLUMN \"public\".\"orders\".\"title\" IS '标题';") &&
                            sql.Contains("COMMENT ON COLUMN \"public\".\"orders\".\"amount\" IS '金额';"),
                "PG 缺少列注释：" + sql);
            Check(failures, sql.Contains("ADD CONSTRAINT \"fk_orders_amount\" FOREIGN KEY (\"id\") REFERENCES \"public\".\"customers\" (\"id\") ON DELETE CASCADE ON UPDATE NO ACTION;"),
                "PG 缺少新增外键：" + sql);
            Check(failures, !sql.Contains("DROP CONSTRAINT \"fk_orders_customer\""),
                "PG 未变化的外键不应重建：" + sql);
        }

        // serial 关闭自增：DROP DEFAULT
        var serialCol = Col("id", "integer", false, pk: true, autoInc: true);
        serialCol.HasDefault = true;
        serialCol.DefaultValue = "nextval('orders_id_seq'::regclass)";
        var serialEdits = new List<DbColumnEdit>
        {
            Edit(serialCol, primaryKey: true, allowNull: false, autoInc: false,
                defaultValue: "nextval('orders_id_seq'::regclass)")
        };
        var serialResult = DbTableDdlBuilder.BuildAlterTable("public", "orders",
            new List<DbColumnInfo> { serialCol }, serialEdits,
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>(),
            new DbTableDesignContext { Kind = DbProviderKind.PostgreSql });
        Check(failures, serialResult.Success &&
                        serialResult.Sql.Contains("ALTER COLUMN \"id\" DROP DEFAULT") &&
                        !serialResult.Sql.Contains("SET DEFAULT nextval"),
            "PG serial 关闭自增应只 DROP DEFAULT：" + serialResult.Sql + " / " + serialResult.Error);

        // 注释清空 → IS NULL
        var commentCol = Col("name", "text", true);
        commentCol.Comment = "旧注释";
        var commentResult = DbTableDdlBuilder.BuildAlterTable("public", "orders",
            new List<DbColumnInfo> { commentCol },
            new List<DbColumnEdit> { Edit(commentCol, allowNull: true, comment: "") },
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>(),
            new DbTableDesignContext { Kind = DbProviderKind.PostgreSql });
        Check(failures, commentResult.Success &&
                        commentResult.Sql.Contains("COMMENT ON COLUMN \"public\".\"orders\".\"name\" IS NULL;"),
            "PG 清空注释应生成 IS NULL：" + commentResult.Sql + " / " + commentResult.Error);

        // IDENTITY 非整数类型报错
        var badAuto = DbTableDdlBuilder.BuildAlterTable("public", "orders",
            new List<DbColumnInfo>(),
            new List<DbColumnEdit> { new() { Name = "code", ColumnType = "text", AutoIncrement = true } },
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>(),
            new DbTableDesignContext { Kind = DbProviderKind.PostgreSql });
        Check(failures, !badAuto.Success && badAuto.Error.Contains("IDENTITY"),
            "PG 非整数列自增应报错：" + badAuto.Error);

        // 字符串默认值转义：标准 SQL 单引号双写，不转义反斜杠
        var defCol = Col("path", "text", true);
        var defResult = DbTableDdlBuilder.BuildAlterTable("public", "t",
            new List<DbColumnInfo> { defCol },
            new List<DbColumnEdit> { Edit(defCol, allowNull: true, defaultValue: @"a'b\c") },
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>(),
            new DbTableDesignContext { Kind = DbProviderKind.PostgreSql });
        Check(failures, defResult.Success &&
                        defResult.Sql.Contains("SET DEFAULT 'a''b\\c'"),
            "PG 字符串默认值转义不对：" + defResult.Sql + " / " + defResult.Error);
    }

    // ==================== SQL Server ====================

    private static void SqlServerTests(List<string> failures)
    {
        var id = Col("id", "int", false, pk: true, autoInc: true);
        var name = Col("name", "nvarchar(50)", false);
        name.Comment = "旧名";
        var status = Col("status", "int", false);
        status.HasDefault = true;
        status.DefaultValue = "((0))";
        status.DefaultConstraintName = "DF_orders_status";
        var old = Col("old", "text", true);
        var originals = new List<DbColumnInfo> { id, name, status, old };
        var indexOriginals = new List<DbIndexInfo>
        {
            new() { Name = "PK_orders", Primary = true, Unique = true, ConstraintName = "PK_orders", Columns = { "id" } },
            new() { Name = "UQ_orders_code", Unique = true, ConstraintName = "UQ_orders_code", Columns = { "status" } }
        };
        var fkOriginals = new List<DbForeignKeyInfo>
        {
            new()
            {
                Name = "fk_orders_customer", Columns = { "id" }, ReferencedDatabase = "dbo",
                ReferencedTable = "customers", ReferencedColumns = { "id" }, OnDelete = "CASCADE", OnUpdate = "NO ACTION"
            }
        };
        var edits = new List<DbColumnEdit>
        {
            Edit(id, primaryKey: true, autoInc: true, allowNull: false),
            Edit(name, name: "title", allowNull: false, comment: "标题"),
            Edit(status, type: "bigint", allowNull: false, defaultValue: "1"),
            new() { Name = "created", ColumnType = "datetime2", AllowNull = false, DefaultValue = "getdate()" },
            new() { Name = "note", ColumnType = "nvarchar(200)", AllowNull = true, Comment = "备注" }
        };
        var indexEdits = new List<DbIndexEdit>
        {
            new() { Name = "idx_title", Unique = false, ColumnsText = "title" }
        };
        var fkEdits = new List<DbForeignKeyEdit>
        {
            new()
            {
                Original = fkOriginals[0], Name = "fk_orders_customer", ColumnsText = "id",
                ReferencedDatabase = "dbo", ReferencedTable = "customers", ReferencedColumnsText = "id",
                OnDelete = "CASCADE", OnUpdate = "NO ACTION"
            },
            new()
            {
                Name = "fk_orders_created", ColumnsText = "id", ReferencedDatabase = "dbo",
                ReferencedTable = "customers", ReferencedColumnsText = "id", OnDelete = "RESTRICT", OnUpdate = "RESTRICT"
            }
        };
        var r = DbTableDdlBuilder.BuildAlterTable("dbo", "orders", originals, edits,
            indexOriginals, indexEdits, fkOriginals, fkEdits,
            new DbTableDesignContext { Kind = DbProviderKind.SqlServer, ServerVersion = "16.0" });
        Check(failures, r.Success, "SQL Server DDL 生成失败：" + r.Error);
        if (r.Success)
        {
            string sql = r.Sql;
            Check(failures, sql.Contains("EXEC sp_rename N'[dbo].[orders].[name]', N'title', N'COLUMN';"),
                "SQL Server 缺少 sp_rename：" + sql);
            Check(failures, sql.Contains("ALTER TABLE [dbo].[orders] ALTER COLUMN [status] bigint NOT NULL;"),
                "SQL Server 缺少 ALTER COLUMN：" + sql);
            Check(failures, sql.Contains("ALTER TABLE [dbo].[orders] DROP CONSTRAINT [DF_orders_status];") &&
                            sql.Contains("ALTER TABLE [dbo].[orders] ADD CONSTRAINT [DF_orders_status] DEFAULT 1 FOR [status];"),
                "SQL Server 改类型/默认值应重建默认约束：" + sql);
            Check(failures, sql.Contains("ALTER TABLE [dbo].[orders] ADD [created] datetime2 NOT NULL;") &&
                            sql.Contains("ALTER TABLE [dbo].[orders] ADD CONSTRAINT [DF_orders_created] DEFAULT getdate() FOR [created];"),
                "SQL Server 新增列与默认约束不对：" + sql);
            Check(failures, sql.Contains("ALTER TABLE [dbo].[orders] ADD [note] nvarchar(200) NULL;"),
                "SQL Server 新增可空列不对：" + sql);
            Check(failures, sql.Contains("ALTER TABLE [dbo].[orders] DROP CONSTRAINT [UQ_orders_code];"),
                "SQL Server 删除唯一约束索引应以 DROP CONSTRAINT：" + sql);
            Check(failures, sql.Contains("CREATE INDEX [idx_title] ON [dbo].[orders] ([title]);"),
                "SQL Server 创建索引不对：" + sql);
            Check(failures, sql.Contains("EXEC sp_updateextendedproperty N'MS_Description', N'标题', N'SCHEMA', N'dbo', N'TABLE', N'orders', N'COLUMN', N'title';"),
                "SQL Server 列注释更新不对：" + sql);
            Check(failures, sql.Contains("EXEC sp_addextendedproperty N'MS_Description', N'备注', N'SCHEMA', N'dbo', N'TABLE', N'orders', N'COLUMN', N'note';"),
                "SQL Server 新增列注释不对：" + sql);
            Check(failures, sql.Contains("ADD CONSTRAINT \"fk_orders_created\"") == false &&
                            sql.Contains("ADD CONSTRAINT [fk_orders_created] FOREIGN KEY ([id]) REFERENCES [dbo].[customers] ([id]) ON DELETE NO ACTION ON UPDATE NO ACTION;"),
                "SQL Server 外键 RESTRICT 应映射为 NO ACTION：" + sql);
            Check(failures, !sql.Contains("DROP CONSTRAINT [fk_orders_customer]"),
                "SQL Server 未变化的外键不应重建：" + sql);
        }

        // 修改已有列的 IDENTITY 报错
        var identityCol = Col("id", "int", false, pk: true, autoInc: true);
        var badToggle = DbTableDdlBuilder.BuildAlterTable("dbo", "orders",
            new List<DbColumnInfo> { identityCol },
            new List<DbColumnEdit> { Edit(identityCol, primaryKey: true, autoInc: false, allowNull: false) },
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>(),
            new DbTableDesignContext { Kind = DbProviderKind.SqlServer });
        Check(failures, !badToggle.Success && badToggle.Error.Contains("IDENTITY"),
            "SQL Server 开关已有列 IDENTITY 应报错：" + badToggle.Error);

        // 新增 IDENTITY 列允许 NULL 报错
        var badIdentityNull = DbTableDdlBuilder.BuildAlterTable("dbo", "orders",
            new List<DbColumnInfo>(),
            new List<DbColumnEdit> { new() { Name = "seq", ColumnType = "bigint", AutoIncrement = true, AllowNull = true } },
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>(),
            new DbTableDesignContext { Kind = DbProviderKind.SqlServer });
        Check(failures, !badIdentityNull.Success && badIdentityNull.Error.Contains("NULL"),
            "SQL Server 新增 IDENTITY 列允许 NULL 应报错：" + badIdentityNull.Error);

        // 删除带默认约束的列：先删约束
        var dropCol = DbTableDdlBuilder.BuildAlterTable("dbo", "orders",
            new List<DbColumnInfo> { status },
            new List<DbColumnEdit>(),
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>(),
            new DbTableDesignContext { Kind = DbProviderKind.SqlServer });
        Check(failures, !dropCol.Success && dropCol.Error.Contains("至少需要保留一列"),
            "全删列应报错：" + dropCol.Error);
        var dropCol2 = DbTableDdlBuilder.BuildAlterTable("dbo", "orders",
            new List<DbColumnInfo> { status, id },
            new List<DbColumnEdit> { Edit(id, primaryKey: true, autoInc: true, allowNull: false) },
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>(),
            new DbTableDesignContext { Kind = DbProviderKind.SqlServer });
        Check(failures, dropCol2.Success &&
                        dropCol2.Sql.Contains("DROP CONSTRAINT [DF_orders_status];") &&
                        dropCol2.Sql.Contains("DROP COLUMN [status];") &&
                        dropCol2.Sql.IndexOf("DROP CONSTRAINT [DF_orders_status]", StringComparison.Ordinal) <
                        dropCol2.Sql.IndexOf("DROP COLUMN [status]", StringComparison.Ordinal),
            "SQL Server 删列前应先摘默认约束：" + dropCol2.Sql + " / " + dropCol2.Error);
    }

    // ==================== SQLite ====================

    private static void SqliteTests(List<string> failures)
    {
        var id = Col("id", "INTEGER", false, pk: true, autoInc: true);
        id.AutoIncrementExplicit = true;
        var name = Col("name", "TEXT", false);
        var amount = Col("amount", "REAL", true);
        amount.HasDefault = true;
        amount.DefaultValue = "0";
        var originals = new List<DbColumnInfo> { id, name, amount };
        var ctx = new DbTableDesignContext { Kind = DbProviderKind.Sqlite, ServerVersion = "3.37.2" };

        // 1) 简单新增列 → 原生 ALTER
        var addEdits = new List<DbColumnEdit>
        {
            Edit(id, primaryKey: true, autoInc: true, allowNull: false),
            Edit(name, allowNull: false),
            Edit(amount, allowNull: true, defaultValue: "0"),
            new() { Name = "note", ColumnType = "TEXT", AllowNull = true }
        };
        var addResult = DbTableDdlBuilder.BuildAlterTable("main", "orders", originals, addEdits,
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>(), ctx);
        Check(failures, addResult.Success && addResult.Mode == DbDdlExecutionMode.SplitSql &&
                        addResult.Statements.Count == 0 &&
                        addResult.Sql.Contains("ALTER TABLE \"main\".\"orders\" ADD COLUMN \"note\" TEXT;"),
            "SQLite 简单加列应走原生 ALTER：" + addResult.Sql + " / " + addResult.Error);

        // 2) 简单重命名列 → 原生 ALTER
        var renameEdits = new List<DbColumnEdit>
        {
            Edit(id, primaryKey: true, autoInc: true, allowNull: false),
            Edit(name, name: "title", allowNull: false),
            Edit(amount, allowNull: true, defaultValue: "0")
        };
        var renameResult = DbTableDdlBuilder.BuildAlterTable("main", "orders", originals, renameEdits,
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>(), ctx);
        Check(failures, renameResult.Success && renameResult.Mode == DbDdlExecutionMode.SplitSql &&
                        renameResult.Sql.Contains("ALTER TABLE \"main\".\"orders\" RENAME COLUMN \"name\" TO \"title\";"),
            "SQLite 简单重命名应走原生 RENAME COLUMN：" + renameResult.Sql + " / " + renameResult.Error);

        // 3) 简单删列（无约束/索引）→ 原生 DROP COLUMN；低版本或带索引则重建
        var dropEdits = new List<DbColumnEdit>
        {
            Edit(id, primaryKey: true, autoInc: true, allowNull: false),
            Edit(name, allowNull: false)
        };
        var dropResult = DbTableDdlBuilder.BuildAlterTable("main", "orders", originals, dropEdits,
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>(), ctx);
        Check(failures, dropResult.Success && dropResult.Mode == DbDdlExecutionMode.SplitSql &&
                        dropResult.Sql.Contains("ALTER TABLE \"main\".\"orders\" DROP COLUMN \"amount\";"),
            "SQLite 简单删列应走原生 DROP COLUMN：" + dropResult.Sql + " / " + dropResult.Error);
        var oldCtx = new DbTableDesignContext { Kind = DbProviderKind.Sqlite, ServerVersion = "3.30.0" };
        var oldDrop = DbTableDdlBuilder.BuildAlterTable("main", "orders", originals, dropEdits,
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>(), oldCtx);
        Check(failures, oldDrop.Success && oldDrop.Mode == DbDdlExecutionMode.SqliteRebuild,
            "SQLite 低版本不支持 DROP COLUMN 时应重建表");

        // 4) 改类型/默认值 → 重建表
        var changeEdits = new List<DbColumnEdit>
        {
            Edit(id, primaryKey: true, autoInc: true, allowNull: false),
            Edit(name, allowNull: false),
            Edit(amount, type: "NUMERIC", allowNull: true, defaultValue: "1.5")
        };
        var changeResult = DbTableDdlBuilder.BuildAlterTable("main", "orders", originals, changeEdits,
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>(), ctx);
        Check(failures, changeResult.Success && changeResult.Mode == DbDdlExecutionMode.SqliteRebuild &&
                        changeResult.SqliteAutoIncrement && changeResult.Statements.Count >= 4,
            "SQLite 改类型应重建表：" + changeResult.Error + " / " + changeResult.Sql);
        if (changeResult.Success)
        {
            string first = changeResult.Statements[0];
            Check(failures, first.Contains("CREATE TABLE \"main\".\"__wxd_new_orders\"") &&
                            first.Contains("\"id\" INTEGER PRIMARY KEY AUTOINCREMENT") &&
                            first.Contains("\"amount\" NUMERIC DEFAULT 1.5"),
                "SQLite 重建建表语句不对：" + first);
            Check(failures, changeResult.Statements.Any(s => s.Contains("INSERT INTO \"main\".\"__wxd_new_orders\"") &&
                                                             s.Contains("SELECT \"id\", \"name\", \"amount\"") &&
                                                             s.Contains("FROM \"main\".\"orders\"")),
                "SQLite 重建数据复制语句不对：" + string.Join(" | ", changeResult.Statements));
            Check(failures, changeResult.Statements.Contains("DROP TABLE \"main\".\"orders\";") &&
                            changeResult.Statements.Contains("ALTER TABLE \"main\".\"__wxd_new_orders\" RENAME TO \"orders\";"),
                "SQLite 重建删除旧表/重命名语句不对：" + string.Join(" | ", changeResult.Statements));
            Check(failures, changeResult.Note.Contains("VACUUM INTO"),
                "SQLite 重建提示应包含备份建议：" + changeResult.Note);
        }

        // 5) 重建时保留 UNIQUE 约束、索引、触发器，并映射重命名列
        var ucols = new List<DbColumnInfo>
        {
            Col("id", "INTEGER", false, pk: true, autoInc: true),
            Col("name", "TEXT", false),
            Col("qty", "INTEGER", true),
            Col("customer_id", "INTEGER", true)
        };
        ucols[0].AutoIncrementExplicit = true;
        var origIndexes = new List<DbIndexInfo>
        {
            new() { Name = "PRIMARY", Primary = true, Unique = true, Columns = { "id" } },
            new() { Name = "sqlite_autoindex_orders_1", Unique = true, AutoCreated = true, Columns = { "name" } },
            new() { Name = "idx_qty", Unique = false, Columns = { "qty" } }
        };
        var origFk = new DbForeignKeyInfo
        {
            Name = "fk_0", Columns = { "customer_id" }, ReferencedDatabase = "main",
            ReferencedTable = "customers", ReferencedColumns = { "id" }, OnDelete = "CASCADE", OnUpdate = "NO ACTION"
        };
        var idxEdit = new DbIndexEdit { Original = origIndexes[2], Name = "idx_qty", Unique = false, ColumnsText = "qty" };
        var fkEdit = new DbForeignKeyEdit
        {
            Original = origFk, Name = "fk_0", ColumnsText = "customer_id", ReferencedDatabase = "main",
            ReferencedTable = "customers", ReferencedColumnsText = "id", OnDelete = "CASCADE", OnUpdate = "NO ACTION"
        };
        var rebuildEdits = new List<DbColumnEdit>
        {
            Edit(ucols[0], primaryKey: true, autoInc: true, allowNull: false),
            Edit(ucols[1], name: "title", allowNull: false),
            Edit(ucols[2], type: "BIGINT", allowNull: true),
            Edit(ucols[3], allowNull: true),
            new() { Name = "note", ColumnType = "TEXT", AllowNull = true }
        };
        var schemaObjects = new List<DbSchemaSqlItem>
        {
            new()
            {
                Type = "table", Name = "orders",
                Sql = "CREATE TABLE orders (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL UNIQUE, qty INTEGER, customer_id INTEGER REFERENCES customers(id))"
            },
            new() { Type = "index", Name = "idx_qty", Sql = "CREATE INDEX idx_qty ON orders(qty)" },
            new() { Type = "trigger", Name = "trg_orders_ai", Sql = "CREATE TRIGGER trg_orders_ai AFTER INSERT ON orders BEGIN INSERT INTO audit(msg) VALUES ('ok'); END" }
        };
        var rebuildCtx = new DbTableDesignContext
        {
            Kind = DbProviderKind.Sqlite, ServerVersion = "3.37.2", SchemaObjects = schemaObjects
        };
        var rebuildResult = DbTableDdlBuilder.BuildAlterTable("main", "orders", ucols, rebuildEdits,
            origIndexes, new List<DbIndexEdit> { idxEdit }, new List<DbForeignKeyInfo> { origFk },
            new List<DbForeignKeyEdit> { fkEdit }, rebuildCtx);
        Check(failures, rebuildResult.Success && rebuildResult.Mode == DbDdlExecutionMode.SqliteRebuild,
            "SQLite 重命名重建失败：" + rebuildResult.Error);
        if (rebuildResult.Success)
        {
            string create = rebuildResult.Statements[0];
            Check(failures, create.Contains("\"id\" INTEGER PRIMARY KEY AUTOINCREMENT") &&
                            create.Contains("UNIQUE (\"title\")") &&
                            create.Contains("FOREIGN KEY (\"customer_id\") REFERENCES \"customers\" (\"id\") ON DELETE CASCADE ON UPDATE NO ACTION"),
                "SQLite 重建建表语句应保留约束并映射重命名列：" + create);
            Check(failures, rebuildResult.Statements.Any(s => s.Contains("INSERT INTO \"main\".\"__wxd_new_orders\"")) &&
                            !rebuildResult.Statements[1].Contains("\"note\""),
                "SQLite 重建复制数据不应写入新增列：" + rebuildResult.Statements[1]);
            Check(failures, rebuildResult.Statements.Any(s => s.Contains("CREATE TRIGGER trg_orders_ai") && s.Contains("BEGIN") && s.Contains("END;")),
                "SQLite 重建应保留触发器整条 SQL：" + string.Join(" | ", rebuildResult.Statements));
            Check(failures, rebuildResult.Statements.Any(s => s.Contains("CREATE INDEX \"main\".\"idx_qty\" ON \"orders\" (\"qty\");")),
                "SQLite 重建应重建索引：" + string.Join(" | ", rebuildResult.Statements));
        }

        // 隐式 INTEGER PRIMARY KEY 保持隐式（不主动加 AUTOINCREMENT）
        var implicitId = Col("id", "INTEGER", false, pk: true, autoInc: true);
        // AutoIncrementExplicit 默认 false
        var implicitEdits = new List<DbColumnEdit>
        {
            Edit(implicitId, primaryKey: true, autoInc: true, allowNull: false),
            Edit(amount, type: "NUMERIC", allowNull: true, defaultValue: "0")
        };
        var implicitResult = DbTableDdlBuilder.BuildAlterTable("main", "orders",
            new List<DbColumnInfo> { implicitId, amount }, implicitEdits,
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>(), ctx);
        Check(failures, implicitResult.Success && implicitResult.Mode == DbDdlExecutionMode.SqliteRebuild &&
                        implicitResult.Statements[0].Contains("\"id\" INTEGER PRIMARY KEY") &&
                        !implicitResult.Statements[0].Contains("AUTOINCREMENT"),
            "SQLite 隐式 INTEGER PRIMARY KEY 重建不应加 AUTOINCREMENT：" + implicitResult.Statements.FirstOrDefault());
        Check(failures, !implicitResult.SqliteAutoIncrement, "隐式主键重建不应保留 sqlite_sequence");

        // 仅改注释 → SQLite 忽略注释，无变更
        var commentCol = Col("name", "TEXT", true);
        var commentResult = DbTableDdlBuilder.BuildAlterTable("main", "orders",
            new List<DbColumnInfo> { commentCol },
            new List<DbColumnEdit> { Edit(commentCol, allowNull: true, comment: "不会保存") },
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>(), ctx);
        Check(failures, commentResult.Success && !commentResult.HasChanges,
            "SQLite 列注释应被忽略且不产生 DDL：" + commentResult.Sql + " / " + commentResult.Error);

        // 校验：新增 NOT NULL 无默认值
        var badNotNull = DbTableDdlBuilder.BuildAlterTable("main", "orders",
            new List<DbColumnInfo> { id },
            new List<DbColumnEdit>
            {
                Edit(id, primaryKey: true, autoInc: true, allowNull: false),
                new() { Name = "must", ColumnType = "TEXT", AllowNull = false }
            },
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>(), ctx);
        Check(failures, !badNotNull.Success && badNotNull.Error.Contains("NOT NULL"),
            "SQLite 新增 NOT NULL 无默认值应报错：" + badNotNull.Error);

        // 校验：AUTOINCREMENT 类型必须 INTEGER
        var idPlain = Col("id", "INTEGER", true);
        var badAutoType = DbTableDdlBuilder.BuildAlterTable("main", "orders",
            new List<DbColumnInfo> { idPlain },
            new List<DbColumnEdit>
            {
                Edit(idPlain, allowNull: true),
                new() { Name = "code", ColumnType = "TEXT", PrimaryKey = true, AutoIncrement = true, AllowNull = false }
            },
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>(), ctx);
        Check(failures, !badAutoType.Success && badAutoType.Error.Contains("INTEGER"),
            "SQLite AUTOINCREMENT 非 INTEGER 应报错：" + badAutoType.Error);

        // 校验：外键不能跨库
        var badFk = DbTableDdlBuilder.BuildAlterTable("main", "orders",
            new List<DbColumnInfo> { id },
            new List<DbColumnEdit> { Edit(id, primaryKey: true, autoInc: true, allowNull: false) },
            new List<DbIndexInfo>(), new List<DbIndexEdit>(), new List<DbForeignKeyInfo>(),
            new List<DbForeignKeyEdit>
            {
                new()
                {
                    Name = "fk_x", ColumnsText = "id", ReferencedDatabase = "other", ReferencedTable = "t",
                    ReferencedColumnsText = "id", OnDelete = "NO ACTION", OnUpdate = "NO ACTION"
                }
            }, ctx);
        Check(failures, !badFk.Success && badFk.Error.Contains("只能引用当前数据库"),
            "SQLite 跨库外键应报错：" + badFk.Error);

        // 校验：索引不能使用 sqlite_ 前缀
        var badIdx = DbTableDdlBuilder.BuildAlterTable("main", "orders",
            new List<DbColumnInfo> { id, name },
            new List<DbColumnEdit> { Edit(id, primaryKey: true, autoInc: true, allowNull: false), Edit(name, allowNull: false) },
            new List<DbIndexInfo>(), new List<DbIndexEdit> { new() { Name = "sqlite_bad", ColumnsText = "name" } },
            new List<DbForeignKeyInfo>(), new List<DbForeignKeyEdit>(), ctx);
        Check(failures, !badIdx.Success && badIdx.Error.Contains("sqlite_"),
            "SQLite 索引名 sqlite_ 前缀应报错：" + badIdx.Error);
    }

    // ==================== 构造辅助 ====================

    private static DbColumnInfo Col(string name, string type, bool allowNull, bool pk = false, bool autoInc = false)
    {
        return new DbColumnInfo
        {
            Name = name,
            ColumnType = type,
            AllowNull = allowNull,
            Key = pk ? "PRI" : "",
            Extra = autoInc ? "auto_increment" : ""
        };
    }

    private static DbColumnEdit Edit(DbColumnInfo origin, string? name = null, string? type = null,
        bool? allowNull = null, bool? primaryKey = null, bool? autoInc = null,
        string? defaultValue = null, string? comment = null)
    {
        return new DbColumnEdit
        {
            Original = origin,
            Name = name ?? origin.Name,
            ColumnType = type ?? origin.ColumnType,
            AllowNull = allowNull ?? origin.AllowNull,
            PrimaryKey = primaryKey ?? origin.IsPrimaryKey,
            AutoIncrement = autoInc ?? origin.IsAutoIncrement,
            DefaultValue = defaultValue ?? (origin.HasDefault ? origin.DefaultValue : ""),
            Comment = comment ?? origin.Comment
        };
    }

    private static void Check(List<string> failures, bool condition, string message)
    {
        if (!condition) failures.Add(message);
    }
}
