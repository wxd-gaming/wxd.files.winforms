using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Controls;
using wxd.files.winforms;

namespace wxd.files.wpf.TableTests;

/// <summary>
/// 连接分组回归：分组串规整（Redis 键写法）、对话框写入、以及连接树按层级生成文件夹节点。
/// 树结构用真实 DbWindow 构建后按逻辑树读取，不连任何数据库。
/// </summary>
internal static class DbGroupTests
{
    private const BindingFlags Priv = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Run(List<string> failures)
    {
        NormalizeCases(failures);
        DialogRoundTrip(failures);
        TreeHierarchy(failures);
    }

    private static void NormalizeCases(List<string> failures)
    {
        Check(failures, DbConnectionProfile.NormalizeGroup(null) == "", "空分组应规整为空串");
        Check(failures, DbConnectionProfile.NormalizeGroup("   ") == "", "全空白分组应规整为空串");
        Check(failures, DbConnectionProfile.NormalizeGroup("傲视天雄:内网:备份") == "傲视天雄:内网:备份",
            "标准分组串应原样保留");
        Check(failures, DbConnectionProfile.NormalizeGroup(" 傲视天雄 ： 内网 ： 备份 ") == "傲视天雄:内网:备份",
            "全角冒号与首尾空白应被规整：" + DbConnectionProfile.NormalizeGroup(" 傲视天雄 ： 内网 ： 备份 "));
        Check(failures, DbConnectionProfile.NormalizeGroup("::a::b::") == "a:b",
            "空层级应被丢弃：" + DbConnectionProfile.NormalizeGroup("::a::b::"));

        string[] segments = DbConnectionProfile.GroupSegments("游戏:傲视天雄:内外");
        Check(failures, segments.Length == 3 && segments[0] == "游戏" && segments[2] == "内外",
            "分组层级拆分不对：" + string.Join("/", segments));
        Check(failures, DbConnectionProfile.GroupSegments("").Length == 0, "未分组应返回空层级数组");
    }

    private static void DialogRoundTrip(List<string> failures)
    {
        string temp = Path.Combine(Path.GetTempPath(), "wxd-conn-group-" + Guid.NewGuid().ToString("N"));
        try
        {
            var dlg = new DbConnectionDialog();
            SetField(dlg, "_pickerSelection", DbProviderCatalog.Sqlite);
            Invoke(dlg, "ConfirmPicker");

            Directory.CreateDirectory(temp);
            var database = GetField(dlg, "_database") as ToolField;
            var name = GetField(dlg, "_name") as ToolField;
            var group = GetField(dlg, "_group") as ToolField;
            Check(failures, database != null && name != null && group != null, "新建连接对话框缺少分组输入字段");
            if (database == null || name == null || group == null) return;

            database.Edit.Text = Path.Combine(temp, "aa.db");
            name.Edit.Text = "grouptest";
            group.Edit.Text = " 傲视天雄 ： 内网 : 备份 ";

            object?[] args = { null, null, null };
            var tryBuild = typeof(DbConnectionDialog).GetMethod("TryBuildProfile", Priv);
            bool ok = tryBuild != null && (bool)(tryBuild.Invoke(dlg, args) ?? false);
            Check(failures, ok, "带分组的连接应能通过保存校验，实际错误：" + (args[2] ?? "(none)"));
            if (!ok) return;

            var profile = args[0] as DbConnectionProfile;
            Check(failures, profile != null && profile.Group == "傲视天雄:内网:备份",
                "对话框写入的分组应已规整，实际：" + (profile?.Group ?? "(null)"));
        }
        catch (Exception ex)
        {
            failures.Add("连接对话框分组往返异常：" + ex.GetType().Name + "：" + ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
        }
    }

    private static void TreeHierarchy(List<string> failures)
    {
        DbWindow? win = null;
        try
        {
            // 构造函数只读本机连接配置（写回发生在 Closing），这里不关闭窗口，不会落盘
            win = new DbWindow();
            var profiles = typeof(DbWindow).GetField("_profiles", Priv)?.GetValue(win) as List<DbConnectionProfile>;
            var tree = typeof(DbWindow).GetField("treeObjects", Priv)?.GetValue(win) as ItemsControl;
            var build = typeof(DbWindow).GetMethod("BuildTree", Priv);
            Check(failures, profiles != null && tree != null && build != null, "连接树构建所需成员缺失");
            if (profiles == null || tree == null || build == null) return;

            profiles.Clear();
            profiles.Add(Profile("北方1服", "游戏:傲视天雄:内外:北方"));
            profiles.Add(Profile("内外1服", "游戏:傲视天雄:内外"));
            profiles.Add(Profile("外网1服", "游戏:傲视天雄:外网"));
            profiles.Add(Profile("冰雪1服", "冰雪奇缘:内网"));
            profiles.Add(Profile("本地", ""));
            build.Invoke(win, null);

            const string expected =
                "Folder|冰雪奇缘|冰雪奇缘\n" +
                "  Folder|内网|冰雪奇缘:内网\n" +
                "    Connection|冰雪1服\n" +
                "Folder|游戏|游戏\n" +
                "  Folder|傲视天雄|游戏:傲视天雄\n" +
                "    Folder|内外|游戏:傲视天雄:内外\n" +
                "      Folder|北方|游戏:傲视天雄:内外:北方\n" +
                "        Connection|北方1服\n" +
                "      Connection|内外1服\n" +
                "    Folder|外网|游戏:傲视天雄:外网\n" +
                "      Connection|外网1服\n" +
                "Connection|本地\n";
            string actual = Describe(tree);
            Check(failures, actual == expected, "连接树分组层级不对：\n" + actual);

            // 手动收起的分组在整树重建后要保持收起（连库/断开/增删连接都会重建）
            var game = FindFolder(tree, "游戏");
            Check(failures, game != null && game.IsExpanded, "分组节点默认应展开");
            if (game != null)
            {
                game.IsExpanded = false;
                var collapsed = typeof(DbWindow).GetField("_collapsedFolders", Priv)?.GetValue(win) as HashSet<string>;
                Check(failures, collapsed != null && collapsed.Contains("游戏"), "收起分组后应记入折叠集合");
                build.Invoke(win, null);
                var again = FindFolder(tree, "游戏");
                Check(failures, again != null && !again.IsExpanded, "整树重建后分组应保持收起");
            }
        }
        catch (Exception ex)
        {
            failures.Add("连接树分组层级异常：" + ex.GetType().Name + "：" + ex.Message);
        }
    }

    private static DbConnectionProfile Profile(string name, string group) => new()
    {
        Name = name,
        ProviderId = "mysql",
        Host = "127.0.0.1",
        Port = 3306,
        Group = group
    };

    /// <summary>把连接树按层级摊平成可比对的文本，只保留分组与连接节点。</summary>
    private static string Describe(ItemsControl root)
    {
        var sb = new StringBuilder();
        Walk(root, 0, sb);
        return sb.ToString();
    }

    private static void Walk(ItemsControl control, int depth, StringBuilder sb)
    {
        foreach (object obj in control.Items)
        {
            if (obj is not TreeViewItem item || item.Tag == null) continue;
            Type tagType = item.Tag.GetType();
            string kind = tagType.GetField("Kind")?.GetValue(item.Tag)?.ToString() ?? "?";
            if (kind != "Folder" && kind != "Connection") continue;
            string label = tagType.GetField("Label")?.GetValue(item.Tag) as string ?? "";
            string path = tagType.GetField("GroupPath")?.GetValue(item.Tag) as string ?? "";
            sb.Append(new string(' ', depth * 2)).Append(kind).Append('|').Append(label);
            if (path.Length > 0) sb.Append('|').Append(path);
            sb.Append('\n');
            Walk(item, depth + 1, sb);
        }
    }

    private static TreeViewItem? FindFolder(ItemsControl root, string path)
    {
        foreach (object obj in root.Items)
        {
            if (obj is not TreeViewItem item || item.Tag == null) continue;
            Type tagType = item.Tag.GetType();
            string kind = tagType.GetField("Kind")?.GetValue(item.Tag)?.ToString() ?? "";
            string itemPath = tagType.GetField("GroupPath")?.GetValue(item.Tag) as string ?? "";
            if (kind == "Folder" && itemPath == path) return item;
            var found = FindFolder(item, path);
            if (found != null) return found;
        }
        return null;
    }

    private static void Check(List<string> failures, bool ok, string message)
    {
        if (!ok) failures.Add(message);
    }

    private static object? GetField(object target, string name)
        => target.GetType().GetField(name, Priv)?.GetValue(target);

    private static void SetField(object target, string name, object? value)
    {
        var field = target.GetType().GetField(name, Priv);
        if (field == null) throw new InvalidOperationException("字段不存在：" + name);
        field.SetValue(target, value);
    }

    private static void Invoke(object target, string name)
    {
        var method = target.GetType().GetMethod(name, Priv);
        if (method == null) throw new InvalidOperationException("方法不存在：" + name);
        method.Invoke(target, null);
    }
}
