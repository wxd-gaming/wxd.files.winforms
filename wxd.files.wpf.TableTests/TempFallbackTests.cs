using System.IO;
using System.Reflection;

namespace wxd.files.wpf.TableTests;

/// <summary>
/// 进程被降到低完整性时 %TEMP% 写不进去，WPF 的列头调整光标要在临时文件里落地，
/// 于是首次 Measure 直接抛 UnauthorizedAccessException（启动弹异常框 + 列头拖不动）。
/// 启动兜底必须自己找一个真能写的目录，并且探测通过时不许动正常机器的环境变量。
/// </summary>
internal static class TempFallbackTests
{
    public static void Run(List<string> failures)
    {
        var ensure = typeof(App).GetMethod("EnsureWritableTemp", BindingFlags.NonPublic | BindingFlags.Static);
        if (ensure == null)
        {
            failures.Add("App.EnsureWritableTemp 找不到，临时目录兜底没接上启动流程");
            return;
        }

        var origTmp = Environment.GetEnvironmentVariable("TMP");
        var origTemp = Environment.GetEnvironmentVariable("TEMP");
        var writable = Path.Combine(Path.GetDirectoryName(AppContext.BaseDirectory) ?? ".", "wxd-temp-probe");
        Directory.CreateDirectory(writable);
        // 路径里塞一个普通文件当目录用，Directory.CreateDirectory 必定失败，等价于"系统临时目录不可写"
        var decoy = Path.Combine(writable, "blocker.txt");
        File.WriteAllBytes(decoy, Array.Empty<byte>());
        var unwritable = Path.Combine(decoy, "sub");

        try
        {
            Environment.SetEnvironmentVariable("TMP", unwritable);
            Environment.SetEnvironmentVariable("TEMP", unwritable);
            ensure.Invoke(null, null);

            var after = Path.GetTempPath();
            if (string.Equals(after.TrimEnd('\\'), unwritable, StringComparison.OrdinalIgnoreCase))
                failures.Add("临时目录不可写时没有切换 TMP/TEMP，WPF 列头光标会在 Measure 里抛异常");
            if (!IsWritable(after)) failures.Add("兜底后的 TMP/TEMP 仍然不可写：" + after);

            // 已经可写时必须原样保留，不能把正常机器改到程序目录
            Environment.SetEnvironmentVariable("TMP", writable);
            Environment.SetEnvironmentVariable("TEMP", writable);
            ensure.Invoke(null, null);
            if (!string.Equals(Path.GetTempPath().TrimEnd('\\'), Path.GetFullPath(writable).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                failures.Add("临时目录本来可写却被改走：" + Path.GetTempPath());
        }
        finally
        {
            Environment.SetEnvironmentVariable("TMP", origTmp);
            Environment.SetEnvironmentVariable("TEMP", origTemp);
            try { Directory.Delete(writable, true); } catch { }
        }
    }

    static bool IsWritable(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, "wxd-probe-" + Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllBytes(probe, Array.Empty<byte>());
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }
}
