using System;
using System.IO;

namespace wxd.files.wpf.Plugin.LogAnalysis
{
    /// <summary>
    /// 全局常量定义（换行符、分隔符等），避免代码中硬编码特殊字符。
    /// 宿主 Reused/GlobalConst 的插件内副本——纯常量、零依赖、无漂移风险。
    /// </summary>
    internal static class GlobalConst
    {
        /// <summary>Windows 换行符 \r\n</summary>
        public const string NewLine = "\r\n";

        /// <summary>Unix/Linux 换行符 \n</summary>
        public const string Lf = "\n";

        /// <summary>回车符 \r（旧版 Mac 使用）</summary>
        public const string Cr = "\r";

        /// <summary>显式的 CRLF 换行符 \r\n</summary>
        public const string CrLf = "\r\n";

        /// <summary>制表符 \t</summary>
        public const string Tab = "\t";

        /// <summary>空格</summary>
        public const string Space = " ";

        /// <summary>空字符串</summary>
        public const string Empty = "";

        // ========== char 类型常量 ==========

        /// <summary>换行符 LF \n（Unix/Linux 换行）</summary>
        public const char LfChar = '\n';

        /// <summary>回车符 CR \r（旧版 Mac 使用）</summary>
        public const char CrChar = '\r';

        /// <summary>制表符 \t</summary>
        public const char TabChar = '\t';

        /// <summary>空格</summary>
        public const char SpaceChar = ' ';
    }

    /// <summary>
    /// 小文件原子写：先写同目录临时文件，再替换目标文件。
    /// 避免进程在写盘中途退出或两次后台写交叉时留下半截 JSON。
    /// 宿主 Reused/AtomicFileWriter 的插件内副本——插件不引用宿主内部类型。
    /// </summary>
    internal static class AtomicFileWriter
    {
        private static readonly object _lock = new();

        public static bool TryWriteAllText(string path, string content)
            => TryWriteAllText(path, content, out _);

        /// <summary>按指定编码原子写（JSON 保存用，保留原文件编码）。</summary>
        public static bool TryWriteAllText(string path, string content, System.Text.Encoding encoding, out string error)
        {
            error = "";
            var dir = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir)) dir = ".";
            var tempPath = Path.Combine(dir, $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
            try
            {
                lock (_lock)
                {
                    File.WriteAllText(tempPath, content, encoding);
                    File.Move(tempPath, path, overwrite: true);
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                return false;
            }
        }

        public static bool TryWriteAllText(string path, string content, out string error)
        {
            error = "";
            var dir = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir)) dir = ".";
            var tempPath = Path.Combine(dir, $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
            try
            {
                lock (_lock)
                {
                    File.WriteAllText(tempPath, content);
                    File.Move(tempPath, path, overwrite: true);
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                return false;
            }
        }
    }
}
