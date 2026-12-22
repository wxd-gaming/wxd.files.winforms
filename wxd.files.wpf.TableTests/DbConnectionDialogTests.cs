using System.IO;
using System.Reflection;
using wxd.files.winforms;

namespace wxd.files.wpf.TableTests;

/// <summary>
/// 新建连接对话框回归：SQLite 走新建流程时「连接超时」在高级页签，默认值必须真正写入输入框，
/// 不能只有占位符，否则保存/连接会被超时校验拦下，表现为 SQLite 不创建数据库文件。
/// </summary>
internal static class DbConnectionDialogTests
{
    private const BindingFlags Priv = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Run(List<string> failures)
    {
        string temp = Path.Combine(Path.GetTempPath(), "wxd-conn-dialog-" + Guid.NewGuid().ToString("N"));
        try
        {
            var dlg = new DbConnectionDialog();
            SetField(dlg, "_pickerSelection", DbProviderCatalog.Sqlite);
            Invoke(dlg, "ConfirmPicker");

            var timeout = GetField(dlg, "_timeout") as ToolField;
            Check(failures, timeout != null && timeout.Edit.Text == "15",
                $"新建连接默认超时应为 15 秒，实际「{timeout?.Edit.Text ?? "(null)"}」");

            Directory.CreateDirectory(temp);
            string dbPath = Path.Combine(temp, "nested", "aa.db");
            var database = GetField(dlg, "_database") as ToolField;
            var name = GetField(dlg, "_name") as ToolField;
            var urlParams = GetField(dlg, "_urlParameters") as ToolField;
            Check(failures, database != null && name != null && urlParams != null, "新建连接对话框缺少 SQLite 输入字段");
            if (database != null) database.Edit.Text = dbPath;
            if (name != null) name.Edit.Text = "sqlitetest";
            if (urlParams != null) urlParams.Edit.Text = "";

            object?[] args = { null, null, null };
            var tryBuild = typeof(DbConnectionDialog).GetMethod("TryBuildProfile", Priv);
            bool ok = tryBuild != null && (bool)(tryBuild.Invoke(dlg, args) ?? false);
            Check(failures, ok, "SQLite 新连接用默认超时应通过保存校验，实际错误：" + (args[2] ?? "(none)"));
            if (!ok) return;

            var profile = args[0] as DbConnectionProfile;
            Check(failures, profile != null && profile.ProviderId == "sqlite" &&
                            profile.Database == dbPath && profile.ConnectTimeoutSeconds == 15,
                $"SQLite 连接档案字段不对：{profile?.ProviderId} / {profile?.Database} / {profile?.ConnectTimeoutSeconds}s");

            if (profile != null)
            {
                string cs = DbAdoSession.BuildConnectionString(profile, "");
                Check(failures, cs.IndexOf("ReadWriteCreate", StringComparison.OrdinalIgnoreCase) >= 0,
                    "SQLite 非只读连接串应使用 ReadWriteCreate 以自动创建文件：" + cs);
            }

            // 路径上级目录缺失时连接前应自动创建目录
            var ensureDir = typeof(DbAdoSession).GetMethod("EnsureSqliteParentDirectory",
                BindingFlags.Static | BindingFlags.NonPublic);
            Check(failures, ensureDir != null, "未找到 SQLite 目录准备方法");
            if (ensureDir != null)
            {
                ensureDir.Invoke(null, new object?[] { dbPath });
                Check(failures, Directory.Exists(Path.GetDirectoryName(dbPath)),
                    "SQLite 数据库文件所在目录不存在时应自动创建：" + Path.GetDirectoryName(dbPath));
            }
        }
        catch (Exception ex)
        {
            failures.Add("新建连接对话框回归异常：" + ex.GetType().Name + "：" + ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
        }
    }

    private static object? GetField(object target, string name)
        => target.GetType().GetField(name, Priv)?.GetValue(target);

    private static void SetField(object target, string name, object? value)
        => target.GetType().GetField(name, Priv)?.SetValue(target, value);

    private static void Invoke(object target, string name)
        => target.GetType().GetMethod(name, Priv)?.Invoke(target, null);

    private static void Check(List<string> failures, bool ok, string message)
    {
        if (!ok) failures.Add(message);
    }
}
