using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace wxd.files.wpf
{
    /// <summary>
    /// UI 黑盒自检：命令行 <c>--ui-selftest [输出目录]</c> 触发。
    /// 在真实 WPF 窗口上按控件 AutomationId 驱动查询构建器：勾选表/列、填别名、选聚合与排序、
    /// DISTINCT / LIMIT、非法输入校验、取消勾选表、切换数据库、插入当前页签 / 新建页签 / 取消。
    /// 只通过界面控件与可见文本断言，不直接调用生成 SQL 的纯逻辑。
    /// 演示库表由 IDbQuerySchemaSource 注入（本机无 MySQL 时也能跑窗口层全流程）；
    /// 连接真实 MySQL 的读取与执行路径需在有数据库的环境另行复核。
    /// </summary>
    internal static class UiBlackBoxSelfTest
    {
        private const string ExpectedFullSql =
            "SELECT DISTINCT\n" +
            "  `o`.`id`,\n" +
            "  SUM(`o`.`amount`) AS `total`,\n" +
            "  `u`.`name`\n" +
            "FROM `shop`.`orders` AS `o`, `shop`.`users` AS `u`\n" +
            "ORDER BY `u`.`name` DESC\n" +
            "LIMIT 50;";

        private const string ExpectedPreselectSql =
            "SELECT\n" +
            "  `orders`.`id`\n" +
            "FROM `shop`.`orders`\n" +
            "LIMIT 10;";

        private sealed class Report
        {
            private readonly StringBuilder _log;
            public readonly List<string> Failures = new();
            public int Checks;

            public Report(StringBuilder log) { _log = log; }

            public void Check(bool ok, string what)
            {
                Checks++;
                _log.AppendLine((ok ? "  [通过] " : "  [失败] ") + what);
                if (!ok) Failures.Add(what);
            }

            public void Line(string text) => _log.AppendLine(text);
        }

        private sealed class DemoQuerySchemaSource : IDbQuerySchemaSource
        {
            private static readonly Dictionary<string, List<DbTableInfo>> Tables = new(StringComparer.OrdinalIgnoreCase)
            {
                ["shop"] = new List<DbTableInfo>
                {
                    new() { Name = "orders", TableType = "BASE TABLE" },
                    new() { Name = "users", TableType = "BASE TABLE" },
                    new() { Name = "v_order_summary", TableType = "VIEW" },
                },
                ["analytics"] = new List<DbTableInfo>
                {
                    new() { Name = "events", TableType = "BASE TABLE" },
                },
            };

            private static readonly Dictionary<string, List<DbColumnInfo>> Columns = new(StringComparer.OrdinalIgnoreCase)
            {
                ["shop.orders"] = new List<DbColumnInfo>
                {
                    new() { Name = "id", ColumnType = "int", Key = "PRI" },
                    new() { Name = "user_id", ColumnType = "int" },
                    new() { Name = "amount", ColumnType = "decimal(10,2)", AllowNull = true },
                    new() { Name = "status", ColumnType = "varchar(20)" },
                },
                ["shop.users"] = new List<DbColumnInfo>
                {
                    new() { Name = "id", ColumnType = "int", Key = "PRI" },
                    new() { Name = "name", ColumnType = "varchar(64)" },
                    new() { Name = "email", ColumnType = "varchar(128)", AllowNull = true },
                },
                ["shop.v_order_summary"] = new List<DbColumnInfo>
                {
                    new() { Name = "order_id", ColumnType = "int" },
                    new() { Name = "total", ColumnType = "decimal(12,2)" },
                },
                ["analytics.events"] = new List<DbColumnInfo>
                {
                    new() { Name = "id", ColumnType = "bigint", Key = "PRI" },
                    new() { Name = "kind", ColumnType = "varchar(32)" },
                },
            };

            public Task<List<DbTableInfo>> GetTablesAsync(string database, CancellationToken ct)
            {
                if (!Tables.TryGetValue(database, out List<DbTableInfo>? list))
                    return Task.FromResult(new List<DbTableInfo>());
                return Task.FromResult(list.Select(t => new DbTableInfo { Name = t.Name, TableType = t.TableType }).ToList());
            }

            public Task<List<DbColumnInfo>> GetColumnsAsync(string database, string table, CancellationToken ct)
            {
                if (!Columns.TryGetValue(database + "." + table, out List<DbColumnInfo>? list))
                    return Task.FromResult(new List<DbColumnInfo>());
                return Task.FromResult(list.Select(c => new DbColumnInfo
                {
                    Name = c.Name,
                    ColumnType = c.ColumnType,
                    AllowNull = c.AllowNull,
                    Key = c.Key
                }).ToList());
            }
        }

        public static string Run(string? outDir)
        {
            outDir = string.IsNullOrWhiteSpace(outDir)
                ? Path.Combine(AppContext.BaseDirectory, ".wxd-work", "ui-selftest")
                : outDir;
            Directory.CreateDirectory(outDir);

            var log = new StringBuilder();
            var report = new Report(log);
            log.AppendLine($"UI 黑盒自检 {DateTime.Now:yyyy-MM-dd HH:mm:ss}  进程 {(Environment.Is64BitProcess ? "x64" : "x86")}");
            log.AppendLine("路径 " + AppContext.BaseDirectory);

            var source = new DemoQuerySchemaSource();
            try
            {
                // 场景 1：完整条件 → 新建页签
                var full = RunDialog(report, source, new[] { "shop", "analytics" }, "shop", null, dlg => DriveFullFlowAsync(dlg, report));
                report.Check(full != null && full.Value.NewTab && full.Value.Sql == ExpectedFullSql,
                    "点击「新建查询页签」返回 (SQL, NewTab=true)，SQL 与预览一致");

                // 场景 2：预选表 → 关闭/开启 LIMIT → 插入当前页签
                var inserted = RunDialog(report, source, new[] { "shop", "analytics" }, "shop", "orders",
                    dlg => DrivePreselectFlowAsync(dlg, report));
                report.Check(inserted != null && !inserted.Value.NewTab && inserted.Value.Sql == ExpectedPreselectSql,
                    "点击「插入当前页签」返回 (SQL, NewTab=false)，SQL 与预览一致");

                // 场景 3：切换数据库 → 取消返回 null
                var cancelled = RunDialog(report, source, new[] { "shop", "analytics" }, "shop", null,
                    dlg => DriveSwitchAndCancelFlowAsync(dlg, report));
                report.Check(cancelled == null, "点击「取消」返回 null（不生成 SQL）");
            }
            catch (Exception ex)
            {
                report.Check(false, "自检异常：" + ex.Message);
            }

            log.AppendLine();
            log.AppendLine(report.Failures.Count == 0
                ? $"结果：全部通过（{report.Checks} 项检查）"
                : $"结果：失败 {report.Failures.Count} 项（共 {report.Checks} 项检查）");
            foreach (string failure in report.Failures) log.AppendLine("  - " + failure);

            string file = Path.Combine(outDir, "ui-blackbox-report.txt");
            try { File.WriteAllText(file, log.ToString()); } catch { }
            Console.WriteLine(log.ToString());
            Console.WriteLine("报告: " + file);
            Environment.ExitCode = report.Failures.Count == 0 ? 0 : 1;
            return file;
        }

        /// <summary>打开模态对话框并异步驱动它；驱动代码在对话框的消息循环里按控件级别操作界面。</summary>
        private static (string Sql, bool NewTab)? RunDialog(Report report, DemoQuerySchemaSource source,
            IReadOnlyList<string> databases, string? currentDatabase, string? initialTable,
            Func<DbQueryBuilderDialog, Task> drive)
        {
            Exception? driveError = null;
            bool driveCompleted = false;
            Application.Current.Dispatcher.BeginInvoke(new Action(async () =>
            {
                DbQueryBuilderDialog? dlg = null;
                try
                {
                    dlg = await WaitForDialogAsync(8000);
                    if (dlg == null)
                    {
                        report.Check(false, "查询构建器对话框应在 8 秒内显示");
                        return;
                    }
                    await drive(dlg);
                }
                catch (Exception ex)
                {
                    driveError = ex;
                }
                finally
                {
                    if (dlg != null)
                    {
                        try { if (dlg.IsVisible) dlg.Close(); } catch { }
                    }
                    driveCompleted = true;
                }
            }), DispatcherPriority.ApplicationIdle);

            (string Sql, bool NewTab)? result = null;
            try
            {
                result = DbQueryBuilderDialog.ShowWithSource(null, source, databases, currentDatabase, initialTable);
            }
            catch (Exception ex)
            {
                driveError ??= ex;
            }
            PumpUntil(() => driveCompleted, 5000);
            if (driveError != null) report.Check(false, "驱动异常：" + driveError.Message);
            return result;
        }

        private static async Task DriveFullFlowAsync(DbQueryBuilderDialog dlg, Report report)
        {
            report.Line("场景 1：选库 / 搜索 / 多表 / 表列别名 / 聚合 / 排序 / DISTINCT / LIMIT → 新建页签");
            report.Check(dlg.Title == "构建查询", "窗口标题为「构建查询」");

            var dbCombo = Require<ComboBox>(dlg, "dbQueryDatabase");
            await WaitUntilAsync(() => dbCombo.Items.Count == 2 && (dbCombo.SelectedItem as string) == "shop");
            report.Check((dbCombo.SelectedItem as string) == "shop", "默认选中当前库 shop");

            var tableList = Require<ListBox>(dlg, "dbQueryTables");
            await WaitUntilAsync(() => tableList.Items.Count == 3 && FindById(dlg, "dbQueryTable_orders") != null);
            report.Check(tableList.Items.Count == 3, "读取到 shop 的 3 张表 / 视图");
            report.Check(FindById(dlg, "dbQueryTable_orders") is CheckBox and { IsChecked: false }, "表列表出现 orders 勾选框（默认未选）");
            report.Check(FindById(dlg, "dbQueryTable_users") is CheckBox, "表列表出现 users 勾选框");
            var viewCheck = FindById(dlg, "dbQueryTable_v_order_summary") as CheckBox;
            report.Check(viewCheck != null && (viewCheck.Content as string ?? "").Contains("（视图）"), "视图项带「（视图）」标记");

            var preview = Require<TextBox>(dlg, "dbQueryPreview");
            var insert = Require<Button>(dlg, "dbQueryInsert");
            var newTab = Require<Button>(dlg, "dbQueryNewTab");
            var status = Require<TextBlock>(dlg, "dbQueryStatus");
            await WaitUntilAsync(() => preview.Text == "-- 请至少选择一张表");
            report.Check(preview.Text == "-- 请至少选择一张表", "未选表时预览给出错误提示");
            report.Check(!insert.IsEnabled && !newTab.IsEnabled, "未选表时「插入当前页签」「新建查询页签」禁用");

            var search = Require<TextBox>(dlg, "dbQuerySearch");
            SetText(search, "user");
            bool filtered = await WaitUntilAsync(() => tableList.Items.Count == 1
                && FindById(dlg, "dbQueryTable_users") != null && FindById(dlg, "dbQueryTable_orders") == null);
            report.Check(filtered, "搜索 user 只保留 users（实际 Items=" + tableList.Items.Count
                + "，users=" + (FindById(dlg, "dbQueryTable_users") != null)
                + "，orders=" + (FindById(dlg, "dbQueryTable_orders") != null) + "）");
            SetText(search, "");
            bool restored = await WaitUntilAsync(() => tableList.Items.Count == 3
                && FindById(dlg, "dbQueryTable_orders") != null
                && FindById(dlg, "dbQueryTable_users") != null
                && FindById(dlg, "dbQueryTable_v_order_summary") != null);
            report.Check(restored, "清空搜索恢复 3 项并可继续勾选");

            Toggle(Require<CheckBox>(dlg, "dbQueryTable_orders"));
            await WaitUntilAsync(() => FindById(dlg, "dbQueryCol_orders_amount") != null);
            report.Check(FindById(dlg, "dbQueryCol_orders_status") != null, "勾选 orders 后读取并显示 4 列");
            report.Check(preview.Text == "SELECT\n  *\nFROM `shop`.`orders`\nLIMIT 100;",
                "单表未选列生成 * 与默认 LIMIT 100（实际：" + Flatten(preview.Text) + "）");
            report.Check(status.Text == "已生成 SQL（1 张表，0 列）", "状态栏汇总 1 张表 0 列（实际：" + status.Text + "）");
            report.Check(insert.IsEnabled && newTab.IsEnabled, "选表后提交按钮可用");

            await WaitUntilAsync(() => FindById(dlg, "dbQueryTable_users") != null);
            Toggle(Require<CheckBox>(dlg, "dbQueryTable_users"));
            await WaitUntilAsync(() => FindById(dlg, "dbQueryCol_users_name") != null);
            report.Check(FindById(dlg, "dbQueryCol_users_email") != null, "勾选 users 后读取并显示 3 列");
            report.Check(preview.Text == "SELECT\n  *\nFROM `shop`.`orders`, `shop`.`users`\nLIMIT 100;",
                "两张表生成逗号分隔 FROM 与 *");

            SetText(Require<TextBox>(dlg, "dbQueryTableAlias_orders"), "o");
            SetText(Require<TextBox>(dlg, "dbQueryTableAlias_users"), "u");
            report.Check(preview.Text == "SELECT\n  *\nFROM `shop`.`orders` AS `o`, `shop`.`users` AS `u`\nLIMIT 100;",
                "表别名写入 FROM ... AS ...");

            Toggle(Require<CheckBox>(dlg, "dbQueryCol_orders_id"));
            Toggle(Require<CheckBox>(dlg, "dbQueryCol_orders_amount"));
            Toggle(Require<CheckBox>(dlg, "dbQueryCol_users_name"));
            SetText(Require<TextBox>(dlg, "dbQueryColAlias_orders_amount"), "total");
            Require<ComboBox>(dlg, "dbQueryColAgg_orders_amount").SelectedIndex = 2; // SUM
            Require<ComboBox>(dlg, "dbQueryColSort_users_name").SelectedIndex = 2;  // DESC
            Toggle(Require<CheckBox>(dlg, "dbQueryDistinct"));
            SetText(Require<TextBox>(dlg, "dbQueryLimit"), "50");
            await WaitUntilAsync(() => preview.Text == ExpectedFullSql);
            report.Check(preview.Text == ExpectedFullSql, "完整条件预览与预期一致（实际：" + Flatten(preview.Text) + "）");
            report.Check(status.Text == "已生成 SQL（2 张表，3 列）", "状态栏汇总 2 张表 3 列（实际：" + status.Text + "）");

            SetText(Require<TextBox>(dlg, "dbQueryLimit"), "0");
            report.Check(preview.Text == "-- 行数上限必须是正整数", "LIMIT 0 时预览给出错误提示");
            report.Check(!insert.IsEnabled && !newTab.IsEnabled, "LIMIT 0 时提交按钮禁用");
            SetText(Require<TextBox>(dlg, "dbQueryLimit"), "50");
            report.Check(preview.Text == ExpectedFullSql && insert.IsEnabled && newTab.IsEnabled, "恢复合法 LIMIT 后预览与按钮恢复");

            var idAlias = Require<TextBox>(dlg, "dbQueryColAlias_orders_id");
            SetText(idAlias, new string('x', 65));
            report.Check(preview.Text == "-- 列别名不能超过 64 个字符" && !insert.IsEnabled,
                "列别名超过 64 字符时预览报错并禁用提交");
            SetText(idAlias, "");
            report.Check(preview.Text == ExpectedFullSql && insert.IsEnabled, "清空超长别名后恢复");

            await WaitUntilAsync(() => FindById(dlg, "dbQueryTable_users") != null);
            Toggle(Require<CheckBox>(dlg, "dbQueryTable_users"));
            const string expectedNoUsers =
                "SELECT DISTINCT\n" +
                "  `o`.`id`,\n" +
                "  SUM(`o`.`amount`) AS `total`\n" +
                "FROM `shop`.`orders` AS `o`\n" +
                "LIMIT 50;";
            await WaitUntilAsync(() => preview.Text == expectedNoUsers);
            report.Check(preview.Text == expectedNoUsers, "取消 users 表后 FROM 与列同步移除");
            report.Check(status.Text == "已生成 SQL（1 张表，2 列）", "取消 users 后状态栏为 1 张表 2 列（实际：" + status.Text + "）");

            await WaitUntilAsync(() => FindById(dlg, "dbQueryTable_users") != null);
            Toggle(Require<CheckBox>(dlg, "dbQueryTable_users"));
            await WaitUntilAsync(() => FindById(dlg, "dbQueryCol_users_name") != null);
            SetText(Require<TextBox>(dlg, "dbQueryTableAlias_users"), "u");
            Toggle(Require<CheckBox>(dlg, "dbQueryCol_users_name"));
            Require<ComboBox>(dlg, "dbQueryColSort_users_name").SelectedIndex = 2;
            await WaitUntilAsync(() => preview.Text == ExpectedFullSql);
            report.Check(preview.Text == ExpectedFullSql, "重新勾选 users 并设置列后恢复完整 SQL");

            Click(newTab);
            await WaitUntilAsync(() => !dlg.IsVisible);
        }

        private static async Task DrivePreselectFlowAsync(DbQueryBuilderDialog dlg, Report report)
        {
            report.Line("场景 2：initialTable 预选表 / 开关 LIMIT / 非法 LIMIT → 插入当前页签");
            await WaitUntilAsync(() => FindById(dlg, "dbQueryCol_orders_id") != null);
            var ordersCheck = FindById(dlg, "dbQueryTable_orders") as CheckBox;
            report.Check(ordersCheck != null && ordersCheck.IsChecked == true, "initialTable 预选 orders 且表勾选框为选中");
            var preview = Require<TextBox>(dlg, "dbQueryPreview");
            report.Check(preview.Text == "SELECT\n  *\nFROM `shop`.`orders`\nLIMIT 100;",
                "预选后即生成 SELECT * ... LIMIT 100（实际：" + Flatten(preview.Text) + "）");

            Toggle(Require<CheckBox>(dlg, "dbQueryCol_orders_id"));
            report.Check(preview.Text == "SELECT\n  `orders`.`id`\nFROM `shop`.`orders`\nLIMIT 100;",
                "未设表别名时用表名限定列");

            Toggle(Require<CheckBox>(dlg, "dbQueryLimitOn"));
            var limitBox = Require<TextBox>(dlg, "dbQueryLimit");
            report.Check(!limitBox.IsEnabled, "取消「限制行数」后 LIMIT 输入框禁用");
            report.Check(preview.Text == "SELECT\n  `orders`.`id`\nFROM `shop`.`orders`;", "取消 LIMIT 后预览不含 LIMIT");

            Toggle(Require<CheckBox>(dlg, "dbQueryLimitOn"));
            report.Check(limitBox.IsEnabled && preview.Text == "SELECT\n  `orders`.`id`\nFROM `shop`.`orders`\nLIMIT 100;",
                "重新勾选「限制行数」恢复 LIMIT 100");

            SetText(limitBox, "abc");
            report.Check(preview.Text == "-- 行数上限必须是正整数", "非数字 LIMIT 时预览报错");
            SetText(limitBox, "10");
            report.Check(preview.Text == ExpectedPreselectSql, "LIMIT 改为 10 后预览更新（实际：" + Flatten(preview.Text) + "）");
            report.Check(Require<Button>(dlg, "dbQueryInsert").IsEnabled, "合法状态下「插入当前页签」可用");

            Click(Require<Button>(dlg, "dbQueryInsert"));
            await WaitUntilAsync(() => !dlg.IsVisible);
        }

        private static async Task DriveSwitchAndCancelFlowAsync(DbQueryBuilderDialog dlg, Report report)
        {
            report.Line("场景 3：切换数据库刷新表列表 / 跨库生成 → 取消");
            var tableList = Require<ListBox>(dlg, "dbQueryTables");
            await WaitUntilAsync(() => tableList.Items.Count == 3 && FindById(dlg, "dbQueryTable_orders") != null);

            var dbCombo = Require<ComboBox>(dlg, "dbQueryDatabase");
            dbCombo.SelectedItem = "analytics";
            await WaitUntilAsync(() => tableList.Items.Count == 1 && FindById(dlg, "dbQueryTable_events") != null);
            report.Check(tableList.Items.Count == 1 && FindById(dlg, "dbQueryTable_events") != null
                && FindById(dlg, "dbQueryTable_orders") == null, "切换数据库到 analytics 后刷新为其表列表");

            Toggle(Require<CheckBox>(dlg, "dbQueryTable_events"));
            await WaitUntilAsync(() => FindById(dlg, "dbQueryCol_events_kind") != null);
            report.Check(FindById(dlg, "dbQueryCol_events_id") != null, "analytics.events 读取列并显示");
            var preview = Require<TextBox>(dlg, "dbQueryPreview");
            report.Check(preview.Text == "SELECT\n  *\nFROM `analytics`.`events`\nLIMIT 100;",
                "切换库后 SQL 库名限定为 analytics（实际：" + Flatten(preview.Text) + "）");

            Click(Require<Button>(dlg, "dbQueryCancel"));
            await WaitUntilAsync(() => !dlg.IsVisible);
        }

        private static async Task<DbQueryBuilderDialog?> WaitForDialogAsync(int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                DbQueryBuilderDialog? dlg = Application.Current.Windows.OfType<DbQueryBuilderDialog>().FirstOrDefault();
                if (dlg != null && FindById(dlg, "dbQueryTables") != null) return dlg;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await Task.Delay(15);
            }
            return Application.Current.Windows.OfType<DbQueryBuilderDialog>().FirstOrDefault();
        }

        private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (condition()) return true;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await Task.Delay(15);
            }
            return condition();
        }

        private static void PumpUntil(Func<bool> condition, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            {
                var frame = new DispatcherFrame();
                Application.Current.Dispatcher.BeginInvoke(new Action(() => frame.Continue = false),
                    DispatcherPriority.Background);
                Dispatcher.PushFrame(frame);
                Thread.Sleep(5);
            }
        }

        private static FrameworkElement? FindById(DependencyObject root, string automationId)
        {
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);
            int guard = 0;
            while (queue.Count > 0 && guard++ < 50000)
            {
                DependencyObject current = queue.Dequeue();
                if (current is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == automationId) return fe;
                if (current is Visual)
                {
                    int count = VisualTreeHelper.GetChildrenCount(current);
                    for (int i = 0; i < count; i++) queue.Enqueue(VisualTreeHelper.GetChild(current, i));
                }
            }
            return null;
        }

        private static T Require<T>(DependencyObject root, string automationId) where T : FrameworkElement
        {
            FrameworkElement? found = FindById(root, automationId);
            if (found is T typed) return typed;
            throw new InvalidOperationException("找不到控件 " + automationId +
                (found == null ? "（未找到）" : "（实际类型 " + found.GetType().Name + "）"));
        }

        private static void Toggle(CheckBox box)
        {
            // 真实点击流程：ToggleButton.OnClick 先翻转 IsChecked 再抛 Click 路由事件（自动化 Toggle 模式只改 IsChecked 不抛 Click）
            box.IsChecked = box.IsChecked != true;
            box.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }

        private static void Click(Button button)
        {
            var peer = new ButtonAutomationPeer(button);
            if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke) invoke.Invoke();
            else throw new InvalidOperationException("按钮不支持 Invoke 模式");
        }

        private static void SetText(TextBox box, string text) => box.Text = text;

        private static string Flatten(string text) => text.Replace("\r", "").Replace("\n", "\\n");
    }
}
