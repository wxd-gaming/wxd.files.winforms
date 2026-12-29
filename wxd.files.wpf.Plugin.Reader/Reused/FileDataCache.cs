using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ExcelDataReader;

namespace wxd.files.winforms
{
    /// <summary>
    /// 表格数据缓存（实例级，由目录阅读器窗体持有）。
    /// key = 全小写绝对路径（如 "c:\work\a.csv"）。
    ///
    /// 生命周期：一个 CsvReaderForm（一个目录的阅读器窗口）持有一个实例，
    /// 窗口关闭时 Dispose，缓存里的 DataTable / FileTableData / LinkLookup 一起失去引用被回收。
    /// A 目录窗口和 B 目录窗口各持一份，互不干扰；同一文件被两个窗口打开时各自解析一份，
    /// 另一窗口写入磁盘后，本窗口下次访问会因 LastWriteTime/FileSize 不符自动重建。
    ///
    /// 释放后的行为：不抛异常，读请求退化为"直接解析、不进字典"，写请求只落盘，
    /// 这样窗口关闭时仍在跑的后台任务（关联 lookup 构建、内容搜索）只会白跑一次，不会崩溃也不会留内存。
    ///
    /// 并发设计（同一实例内）：
    /// - 不同文件使用独立锁（_fileLocks），可并行加载/访问
    /// - 同一文件的并发请求通过 per-file lock + double-check 保证只加载一次
    /// - _entries 使用 ConcurrentDictionary，字典操作本身线程安全
    /// - LinkLookup 相关操作使用独立的 _linkLock，与文件缓存互不干扰
    ///
    /// 无状态部分（解析/写盘/克隆）保持静态：调用方只需要"读一份磁盘文件"时不必扯上缓存归属。
    /// </summary>
    public class FileDataCache : IDisposable
    {
        /// <summary>缓存条目（key = NormalizePath(fullPath)）</summary>
        private readonly ConcurrentDictionary<string, CacheEntry> _entries =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>关联查找缓存（key 沿用现有格式："sourceRel|srcCol->targetRel:targetCol"）</summary>
        private readonly Dictionary<string, LinkLookupEntry> _linkLookups =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>LinkLookup 专用锁（跨文件关联，但作用域只到本实例）</summary>
        private readonly object _linkLock = new();

        /// <summary>每个文件的独立锁对象（保证同一文件的 load 不重入）</summary>
        private readonly ConcurrentDictionary<string, object> _fileLocks =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>正在后台构建关联 lookup 的源文件相对路径集合（防重入）</summary>
        private readonly HashSet<string> _buildingLinkLookups = new(StringComparer.OrdinalIgnoreCase);

        private bool _disposed;

        /// <summary>当前缓存是否已释放（调用方可据此放弃后台工作）</summary>
        public bool IsDisposed => _disposed;

        /// <summary>将绝对路径标准化为 key</summary>
        private static string NormalizePath(string path)
            => Path.GetFullPath(path).ToLowerInvariant();

        /// <summary>从绝对路径获取相对路径</summary>
        private static string GetRelativePath(string fullPath, string rootDir)
        {
            if (fullPath.StartsWith(rootDir, StringComparison.OrdinalIgnoreCase))
                return fullPath.Substring(rootDir.Length).TrimStart(Path.DirectorySeparatorChar);
            return Path.GetFileName(fullPath);
        }

        // ============ 公共 API：读取（走本实例缓存） ============

        /// <summary>读取文件（走缓存）。自动判断 CSV/Excel。返回深拷贝副本。</summary>
        public (DataTable, FileTableData) LoadFile(string filePath)
        {
            var entry = GetOrLoadEntry(NormalizePath(filePath), filePath);
            return (entry.MasterDataTable.Copy(), CloneFileData(entry.MasterFileData));
        }

        /// <summary>获取只读 DataTable（走缓存，返回引用，调用方不应修改）</summary>
        public DataTable GetDataTableReadOnly(string filePath)
        {
            return GetOrLoadEntry(NormalizePath(filePath), filePath).MasterDataTable;
        }

        /// <summary>确保文件已加载到缓存（预加载用）</summary>
        public void EnsureLoaded(string filePath)
        {
            GetOrLoadEntry(NormalizePath(filePath), filePath);
        }

        /// <summary>清除指定文件的缓存（本实例内）</summary>
        public void InvalidateFile(string filePath)
        {
            if (_disposed) return;
            var key = NormalizePath(filePath);
            _entries.TryRemove(key, out _);
            _fileLocks.TryRemove(key, out _);
            ClearLinkLookupsForFile(key);
        }

        // ============ 公共 API：写入 ============

        /// <summary>
        /// 写入文件并更新本实例缓存。自动判断 CSV/Excel。
        /// ★ 缓存条目用"重新解析磁盘文件"的结果，不从 DataTable 反推：
        ///   只有磁盘解析才能拿到每条记录的物理起止行号，行号区才不会退化。
        /// </summary>
        public bool SaveFile(string filePath, DataTable dataTable, char delimiter = ',')
        {
            if (!WriteToDisk(filePath, dataTable, delimiter)) return false;

            if (!_disposed)
            {
                var key = NormalizePath(filePath);
                var fileLock = _fileLocks.GetOrAdd(key, _ => new object());
                lock (fileLock)
                {
                    _entries[key] = LoadAndParseFile(key, filePath);
                    // 清除该文件相关的旧 linkLookup（下次访问时懒重建）
                    ClearLinkLookupsForFile(key);
                }
            }
            return true;
        }

        /// <summary>写入文件（不碰任何缓存）。自动判断 CSV/Excel。</summary>
        public static bool SaveFileDirect(string filePath, DataTable dataTable, char delimiter = ',')
            => WriteToDisk(filePath, dataTable, delimiter);

        /// <summary>
        /// 把写盘异常翻译成分门别类的失败原因，并保留原始异常文本。
        /// 以前 IOException/UnauthorizedAccessException 一律说成"被 Excel 占用"，
        /// 只读属性、路径失效、磁盘满都被同一句话盖掉，用户和排障都看不到真原因。
        /// </summary>
        public static string DescribeWriteFailure(Exception ex, string filePath, string? extra = null)
        {
            int win32 = System.Runtime.InteropServices.Marshal.GetHRForException(ex) & 0xFFFF;
            string reason = ex switch
            {
                DirectoryNotFoundException or PathTooLongException or System.IO.DriveNotFoundException => PathUnavailableReason,
                UnauthorizedAccessException => PermissionReason,
                IOException when win32 is 32 or 33 => OccupiedReason,
                IOException when win32 == 5 => PermissionReason,
                IOException when win32 == 112 => DiskFullReason,
                IOException when win32 is 2 or 3 or 21 or 22 or 53 or 67 or 1200 or 161 => PathUnavailableReason,
                IOException => OccupiedReason,
                _ => $"{ex.GetType().Name}"
            };

            var sb = new StringBuilder();
            sb.Append("无法保存 ").Append(Path.GetFileName(filePath)).Append(GlobalConst.NewLine);
            sb.Append("原因：").Append(reason).Append(GlobalConst.NewLine);
            sb.Append("详情：").Append(ex.Message).Append(GlobalConst.NewLine);
            sb.Append("位置：").Append(filePath);
            if (!string.IsNullOrEmpty(extra))
                sb.Append(GlobalConst.NewLine).Append(extra);
            return sb.ToString();
        }

        private const string OccupiedReason = "文件正被其他程序占用（如 Excel 打开并锁定），写入被拒绝。";
        private const string PermissionReason = "没有写入该位置的权限（文件被设为只读、目录权限限制，或程序以低完整性运行）。";
        private const string PathUnavailableReason = "目标路径不可用（文件已改名或移动，或所在磁盘、网络位置已断开）。";
        private const string DiskFullReason = "目标磁盘空间不足，写入未完成。";

        /// <summary>统一落盘逻辑（无状态）</summary>
        private static bool WriteToDisk(string fullPath, DataTable dataTable, char delimiter)
        {
            var ext = Path.GetExtension(fullPath).ToLowerInvariant();
            if (ext == ".csv")
                return WriteCsvToDisk(fullPath, dataTable, delimiter);
            return WriteExcelToDisk(fullPath, dataTable);
        }

        /// <summary>
        /// 本实例内某个文件保存到磁盘后触发（参数为保存的绝对路径）。
        /// 同窗口/同缓存的其他页签据此重算关联着色与 ToolTip。
        /// </summary>
        public event Action<string>? FileSaved;

        /// <summary>由写盘方通知：指定文件已保存（事件回调异常不影响保存流程）</summary>
        public void NotifyFileSaved(string filePath)
        {
            if (_disposed) return;
            try { FileSaved?.Invoke(filePath); } catch { }
        }

        // ============ 关联查找（LinkLookup，key 保持相对路径格式） ============

        /// <summary>获取所有已缓存的关联查找条目（本实例）</summary>
        public Dictionary<string, LinkLookupEntry> GetLookups()
        {
            lock (_linkLock)
            {
                return new Dictionary<string, LinkLookupEntry>(_linkLookups, StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// 按 Key 前缀取关联条目（不复制整个字典）。
        /// CellFormatting / ToolTip 是逐单元格高频调用，不能每次都复制全量 lookup。
        /// 返回的条目对象在构建后不再修改，可以在锁外安全使用。
        /// </summary>
        public List<LinkLookupEntry> GetLookupsByPrefix(string prefix)
        {
            var list = new List<LinkLookupEntry>();
            if (string.IsNullOrEmpty(prefix)) return list;
            lock (_linkLock)
            {
                foreach (var kvp in _linkLookups)
                {
                    if (kvp.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        list.Add(kvp.Value);
                }
            }
            return list;
        }

        /// <summary>异步构建所有关联配置的 lookup</summary>
        public async Task BuildLinkLookupsAsync(
            string rootDir, List<ColumnLinkConfig> columnLinks, string sourceFilePath,
            CancellationToken cancellationToken = default)
        {
            if (_disposed) return;

            string sourceRel = GetRelativePath(sourceFilePath, rootDir);

            // ★ 防重入检查
            lock (_linkLock)
            {
                if (_buildingLinkLookups.Contains(sourceRel))
                    return;

                _buildingLinkLookups.Add(sourceRel);

                string prefix = sourceRel + "|";
                var keysToRemove = _linkLookups.Keys
                    .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                foreach (var k in keysToRemove)
                    _linkLookups.Remove(k);
            }

            try
            {
                var relevantLinks = columnLinks
                    .Where(l => LinkSourceMatcher.Matches(l.SourceFile, sourceRel,
                        Path.GetFileName(sourceFilePath)))
                    .ToList();

                foreach (var link in relevantLinks)
                {
                    if (_disposed) return;

                    if (link.FieldLinks == null || link.FieldLinks.Count == 0)
                        continue;

                    foreach (var fl in link.FieldLinks)
                    {
                        if (_disposed) return;

                        if (string.IsNullOrEmpty(fl.TargetFile) || fl.TargetColumnIndex < 0)
                            continue;

                        cancellationToken.ThrowIfCancellationRequested();

                        string targetFullPath = Path.Combine(rootDir, fl.TargetFile);
                        if (!File.Exists(targetFullPath)) continue;

                        var targetKey = NormalizePath(targetFullPath);
                        CacheEntry entry = await Task.Run(() =>
                        {
                            return GetOrLoadEntry(targetKey, targetFullPath);
                        }, cancellationToken);

                        string key = BuildLinkKey(sourceRel, link.SourceColumnIndex,
                            fl.TargetFile, fl.TargetColumnIndex, link, fl.FieldIndex);

                        var lookup = await Task.Run(() =>
                            BuildLinkLookupFromMaster(entry.MasterFileData,
                                fl.TargetColumnIndex, fl), cancellationToken);

                        lock (_linkLock)
                        {
                            if (!_disposed && !_linkLookups.ContainsKey(key))
                                _linkLookups[key] = lookup;
                        }
                    }
                }
            }
            finally
            {
                lock (_linkLock) { _buildingLinkLookups.Remove(sourceRel); }
            }
        }

        // ============ 释放 ============

        /// <summary>
        /// 释放本实例缓存：清空所有字典，让缓存的 DataTable / FileTableData / LinkLookup 被回收。
        /// 只断引用、不 DataTable.Dispose()——可能还有后台线程正在读同一份引用，
        /// 提前 Dispose 会让它抛 ObjectDisposedException；断引用后 GC 自然回收。
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _entries.Clear();
            _fileLocks.Clear();
            lock (_linkLock)
            {
                _linkLookups.Clear();
                _buildingLinkLookups.Clear();
            }
        }

        // ============ 内部实现 ============

        /// <summary>
        /// 获取或加载条目（并发安全）。
        /// 快速路径：缓存命中且文件未变 → 直接返回（无锁）。
        /// 慢路径：获取该文件独立锁 → double-check → 加载解析。
        /// 已释放的实例：每次现场解析一份临时条目，不进字典，不留数据。
        /// </summary>
        private CacheEntry GetOrLoadEntry(string key, string fullPath)
        {
            if (_disposed)
            {
                var (tempDt, tempFd) = ParseFile(fullPath);
                return new CacheEntry { MasterDataTable = tempDt, MasterFileData = tempFd };
            }

            // 1. 快速路径：缓存已存在，直接返回（ConcurrentDictionary.TryGetValue 无锁）
            if (_entries.TryGetValue(key, out var entry))
            {
                var fi = new FileInfo(fullPath);
                if (fi.Exists &&
                    (fi.LastWriteTimeUtc != entry.LastWriteTime || fi.Length != entry.FileSize))
                {
                    // 文件被外部修改，需失效重建 → 进入慢路径
                }
                else
                {
                    return entry;
                }
            }

            // 2. 慢路径：获取该文件的独立锁，保证同一文件的 load 不重入
            var fileLock = _fileLocks.GetOrAdd(key, _ => new object());
            lock (fileLock)
            {
                // double-check：在等待锁期间，其他线程可能已加载该文件
                if (_entries.TryGetValue(key, out entry))
                {
                    var fi2 = new FileInfo(fullPath);
                    if (fi2.Exists &&
                        (fi2.LastWriteTimeUtc != entry.LastWriteTime || fi2.Length != entry.FileSize))
                    {
                        // 文件仍已变更，需重建
                        _entries.TryRemove(key, out _);
                        ClearLinkLookupsForFile(key);
                    }
                    else
                    {
                        return entry;
                    }
                }

                // 确实需要加载
                entry = LoadAndParseFile(key, fullPath);
                _entries[key] = entry;
                return entry;
            }
        }

        /// <summary>解析文件并构建 CacheEntry</summary>
        private static CacheEntry LoadAndParseFile(string key, string fullPath)
        {
            var (dt, fd) = ParseFile(fullPath);
            var fi = new FileInfo(fullPath);
            return new CacheEntry
            {
                MasterDataTable = dt,
                MasterFileData = fd,
                LastWriteTime = fi.LastWriteTimeUtc,
                FileSize = fi.Length
            };
        }

        // ============ 无状态：读取 / 解析 ============

        /// <summary>读取文件（不走缓存）。自动判断 CSV/Excel。返回深拷贝副本。</summary>
        public static (DataTable, FileTableData) LoadFileDirect(string filePath)
        {
            return ParseFile(filePath);
        }

        /// <summary>统一的文件解析（不涉及缓存），根据扩展名自动路由</summary>
        private static (DataTable, FileTableData) ParseFile(string fullPath)
        {
            var ext = Path.GetExtension(fullPath).ToLowerInvariant();
            if (ext == ".csv")
                return ParseCsvFile(fullPath);
            else
                return ParseExcelFile(fullPath);
        }

        /// <summary>统一的 CSV 解析（不涉及缓存）</summary>
        internal static (DataTable, FileTableData) ParseCsvFile(string fullPath)
        {
            string content;
            using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var sr = new StreamReader(fs, Encoding.UTF8, true))
            {
                content = sr.ReadToEnd();
            }

            var delimiter = DetectDelimiter(content);
            var records = SplitCsvRecords(content);
            var dataTable = new DataTable();
            var fileData = new FileTableData
            {
                FilePath = fullPath,
                Type = TableFileType.Csv,
                Delimiter = delimiter
            };

            if (records.Count == 0)
                return (dataTable, fileData);

            var headers = ParseCsvLine(records[0].Text, delimiter);
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in headers)
            {
                var columnName = header;
                int suffix = 1;
                while (usedNames.Contains(columnName)) { columnName = $"{header}_{suffix}"; suffix++; }
                usedNames.Add(columnName);
                dataTable.Columns.Add(columnName, typeof(string));
            }

            // ★ ColumnNames 只需赋值一次（修复循环内 5 万次重复赋值的 bug）
            fileData.ColumnNames = new List<string>(headers);

            for (int i = 0; i < records.Count; i++)
            {
                var values = ParseCsvLine(records[i].Text, delimiter);
                var row = dataTable.NewRow();
                for (int j = 0; j < Math.Min(values.Length, headers.Length); j++)
                    row[j] = values[j];
                dataTable.Rows.Add(row);

                var tableRow = new TableRow
                {
                    Cells = new List<string>(values),
                    OriginalRowIndex = i,
                    PhysicalStartLine = records[i].StartLine,
                    PhysicalEndLine = records[i].EndLine
                };
                fileData.Rows.Add(tableRow);
            }

            return (dataTable, fileData);
        }

        /// <summary>统一的 Excel 解析（不涉及缓存），UseHeaderRow=false</summary>
        internal static (DataTable, FileTableData) ParseExcelFile(string fullPath)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = ExcelReaderFactory.CreateReader(fs);
            var dataSet = reader.AsDataSet(new ExcelDataSetConfiguration
            {
                ConfigureDataTable = _ => new ExcelDataTableConfiguration { UseHeaderRow = false }
            });

            var dataTable = new DataTable();
            var fileData = new FileTableData
            {
                FilePath = fullPath,
                Type = TableFileType.Excel
            };

            if (dataSet.Tables.Count == 0)
                return (dataTable, fileData);

            var sheet = dataSet.Tables[0];
            int maxCols = sheet.Columns.Count;

            for (int i = 0; i < maxCols; i++)
            {
                var colName = GetExcelColumnName(i);
                dataTable.Columns.Add(colName, typeof(string));
                // 版本对比/冲突解决按 ColumnNames.Count 克隆冻结行，留空会让表头行/类型行整行变空白
                fileData.ColumnNames.Add(colName);
            }

            for (int r = 0; r < sheet.Rows.Count; r++)
            {
                var newRow = dataTable.NewRow();
                var cells = new List<string>();
                for (int c = 0; c < maxCols; c++)
                {
                    var val = sheet.Rows[r][c]?.ToString() ?? "";
                    newRow[c] = val;
                    cells.Add(val);
                }
                dataTable.Rows.Add(newRow);

                var tableRow = new TableRow
                {
                    Cells = cells,
                    OriginalRowIndex = r,
                    // ExcelDataReader 不暴露源表行的真实行号，只能给到"数据区第 r+1 行"；
                    // 配置表数据区基本都从 A1 起，等高于物理行号。
                    PhysicalStartLine = r + 1,
                    PhysicalEndLine = r + 1
                };
                fileData.Rows.Add(tableRow);
            }

            return (dataTable, fileData);
        }

        // ============ 无状态：写盘 ============

        /// <summary>写入 CSV 到磁盘（不写列名，有重试）</summary>
        private static bool WriteCsvToDisk(string fullPath, DataTable dataTable, char delimiter)
        {
            int retries = 3;
            while (retries > 0)
            {
                try
                {
                    WriteCsvRows(fullPath, dataTable, delimiter);
                    return true;
                }
                catch (IOException)
                {
                    retries--;
                    if (retries > 0)
                        System.Threading.Thread.Sleep(300);
                }
            }
            return false;
        }

        /// <summary>
        /// 逐行流式写 CSV。
        /// 旧实现先把整表拼成一个字符串、再 GetBytes，大表峰值内存约等于文件的 3 倍；
        /// 这里直接写流，字节格式保持不变（UTF-8 无 BOM、CRLF、逐格转义）。
        /// </summary>
        internal static void WriteCsvRows(string fullPath, DataTable dataTable, char delimiter)
        {
            // 先写同目录临时文件，写完再替换：中途失败不会把原 CSV 截断成半截
            var dir = Path.GetDirectoryName(fullPath);
            if (string.IsNullOrEmpty(dir)) dir = ".";
            var tempPath = Path.Combine(dir, $"{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
                {
                    writer.NewLine = GlobalConst.NewLine;

                    var sb = new StringBuilder(256);
                    int columnCount = dataTable.Columns.Count;
                    foreach (DataRow row in dataTable.Rows)
                    {
                        sb.Clear();
                        for (int c = 0; c < columnCount; c++)
                        {
                            if (c > 0) sb.Append(delimiter);

                            var value = row[c]?.ToString() ?? "";
                            if (value.Contains(delimiter) || value.Contains('"')
                                || value.Contains(GlobalConst.LfChar) || value.Contains(GlobalConst.CrChar))
                            {
                                sb.Append('"').Append(value.Replace("\"", "\"\"")).Append('"');
                            }
                            else
                            {
                                sb.Append(value);
                            }
                        }
                        writer.WriteLine(sb.ToString());
                    }
                }

                File.Move(tempPath, fullPath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }
        }

        /// <summary>写入 Excel 到磁盘（不写列名，有备份还原+重试）</summary>
        private static bool WriteExcelToDisk(string fullPath, DataTable dataTable)
        {
            var backupPath = fullPath + "." + DateTime.Now.ToString("yyyyMMddHHmmssfff") + ".bak";
            int retries = 3;
            while (retries > 0)
            {
                try
                {
                    if (File.Exists(fullPath))
                    {
                        File.Copy(fullPath, backupPath, overwrite: true);
                        File.Delete(fullPath);
                    }

                    MiniExcelLibs.MiniExcel.SaveAs(fullPath, dataTable, printHeader: false);

                    if (File.Exists(backupPath))
                        File.Delete(backupPath);

                    return true;
                }
                catch (IOException)
                {
                    retries--;
                    if (retries > 0)
                        System.Threading.Thread.Sleep(300);
                }
                catch
                {
                    if (File.Exists(backupPath))
                    {
                        try
                        {
                            if (File.Exists(fullPath))
                                File.Delete(fullPath);
                            File.Move(backupPath, fullPath);
                        }
                        catch { }
                    }
                    return false;
                }
            }
            return false;
        }

        // ============ 辅助方法 ============

        private static char DetectDelimiter(string content)
        {
            var records = SplitCsvRecords(content);
            if (records.Count == 0) return ',';
            var firstLine = records[0].Text;
            var counts = new Dictionary<char, int>
            {
                { ',', firstLine.Count(c => c == ',') },
                { GlobalConst.TabChar, firstLine.Count(c => c == GlobalConst.TabChar) },
                { ';', firstLine.Count(c => c == ';') },
                { '|', firstLine.Count(c => c == '|') }
            };
            return counts.OrderByDescending(kv => kv.Value).First().Key;
        }

        internal static List<(string Text, int StartLine, int EndLine)> SplitCsvRecords(string content)
        {
            var records = new List<(string Text, int StartLine, int EndLine)>();
            var sb = new StringBuilder();
            bool inQuotes = false;
            int lineNo = 1;       // 正在扫描的物理行号（1-based）
            int recordStart = 1;  // 当前记录的起始物理行号
            for (int i = 0; i < content.Length; i++)
            {
                char c = content[i];
                if (c == '"')
                {
                    if (inQuotes && i + 1 < content.Length && content[i + 1] == '"')
                    {
                        sb.Append('"');
                        i++;
                        continue;
                    }
                    inQuotes = !inQuotes;
                    sb.Append(c);
                }
                else if (!inQuotes && (c == GlobalConst.LfChar || c == GlobalConst.CrChar))
                {
                    if (c == GlobalConst.CrChar && i + 1 < content.Length && content[i + 1] == GlobalConst.LfChar) i++;
                    records.Add((sb.ToString(), recordStart, lineNo));
                    sb.Clear();
                    lineNo++;
                    recordStart = lineNo;
                }
                else
                {
                    sb.Append(c);
                    // 引号内的换行属于字段内容，不做分割，但它是真实存在的一行物理文本
                    if (inQuotes && (c == GlobalConst.LfChar ||
                        (c == GlobalConst.CrChar && (i + 1 >= content.Length || content[i + 1] != GlobalConst.LfChar))))
                    {
                        lineNo++;
                    }
                }
            }
            if (sb.Length > 0) records.Add((sb.ToString(), recordStart, lineNo));
            return records;
        }

        private static string[] ParseCsvLine(string line, char delimiter)
        {
            var result = new List<string>();
            var sb = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                    {
                        sb.Append('"');
                        i++;
                    }
                    else inQuotes = !inQuotes;
                }
                else if (c == delimiter && !inQuotes)
                {
                    result.Add(sb.ToString().Trim());
                    sb.Clear();
                }
                else sb.Append(c);
            }
            result.Add(sb.ToString().Trim());
            return result.ToArray();
        }

        private static string GetExcelColumnName(int columnIndex)
        {
            var result = new StringBuilder();
            int index = columnIndex;
            do { result.Insert(0, (char)('A' + (index % 26))); index = index / 26 - 1; } while (index >= 0);
            return result.ToString();
        }

        private static LinkLookupEntry BuildLinkLookupFromMaster(
            FileTableData fileData, int targetColIndex, FieldLinkConfig? fieldLink)
        {
            var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var displayNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool hasDisplayCol = fieldLink != null
                && fieldLink.TargetDisplayColumnIndex >= 0
                && fieldLink.TargetDisplayColumnIndex != targetColIndex;

            var columnNames = new List<string>();
            if (fileData.ColumnNames.Count > 0)
                columnNames = fileData.ColumnNames;

            // ★ 只构建红色高亮必需的 Values + DisplayNames
            //    RowData / RowRawStrings 不再立即构建（实测 tooltip 不读取这两个字段，
            //    且大表场景下会拷贝整行导致内存浪费 ~60MB）
            //    保留空字典以保持 LinkLookupEntry 字段兼容性
            foreach (var row in fileData.Rows)
            {
                if (targetColIndex >= 0 && targetColIndex < row.Cells.Count)
                {
                    var idVal = row.Cells[targetColIndex].Trim();
                    if (!string.IsNullOrEmpty(idVal))
                    {
                        values.Add(idVal);
                        if (hasDisplayCol && fieldLink!.TargetDisplayColumnIndex < row.Cells.Count)
                        {
                            var displayVal = row.Cells[fieldLink.TargetDisplayColumnIndex].Trim();
                            if (!string.IsNullOrEmpty(displayVal) && !displayNames.ContainsKey(idVal))
                                displayNames[idVal] = displayVal;
                        }
                    }
                }
            }

            return new LinkLookupEntry
            {
                Values = values,
                DisplayNames = displayNames,
                TargetFile = fieldLink?.TargetFile ?? "",
                TargetColumnName = fieldLink?.TargetColumnName ?? "",
                DisplayColumnName = fieldLink?.TargetDisplayColumnName ?? "",
                RowData = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase),
                RowRawStrings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                ColumnNames = columnNames
            };
        }

        private static string BuildLinkKey(
            string sourceRel, int sourceColIndex,
            string targetRel, int targetColIndex,
            ColumnLinkConfig? linkConfig, int fieldIndex = -1)
        {
            string key = $"{sourceRel}|{sourceColIndex}->field{fieldIndex}->{targetRel}:{targetColIndex}";
            if (linkConfig != null && linkConfig.ValueExtractionEnabled)
            {
                key += "|extract:";
                if (linkConfig.ExtractSteps.Count > 0)
                {
                    key += string.Join("_", linkConfig.ExtractSteps
                        .Select(s => $"{s.Delimiter}:{s.PartIndex}"));
                }
                else
                {
                    key += "_default";
                }
            }
            return key;
        }

        private void ClearLinkLookupsForFile(string fileKey)
        {
            var fileName = Path.GetFileName(fileKey);
            if (string.IsNullOrEmpty(fileName)) return;

            // key 形如 "源相对路径|列->fieldN->目标相对路径:列"，
            // 取最后一个 -> 之后、: 之前的部分作为目标相对路径，
            // 这样 In\cfg.xlsx 这类子目录目标也能被正确清除
            var keysToRemove = _linkLookups.Keys
                .Where(k =>
                {
                    int arrow = k.LastIndexOf("->", StringComparison.Ordinal);
                    if (arrow < 0) return false;
                    string rest = k[(arrow + 2)..];
                    int colon = rest.IndexOf(':');
                    string targetRel = colon >= 0 ? rest[..colon] : rest;
                    return string.Equals(Path.GetFileName(targetRel), fileName,
                        StringComparison.OrdinalIgnoreCase);
                })
                .ToList();
            foreach (var k in keysToRemove)
                _linkLookups.Remove(k);
        }

        /// <summary>深拷贝 FileTableData（版本对比用：交给视图前克隆，避免差异标记写回污染缓存）</summary>
        internal static FileTableData CloneFileData(FileTableData source)
        {
            var clone = new FileTableData
            {
                FilePath = source.FilePath,
                Type = source.Type,
                Delimiter = source.Delimiter,
                ColumnNames = new List<string>(source.ColumnNames)
            };
            foreach (var row in source.Rows)
            {
                clone.Rows.Add(new TableRow
                {
                    Cells = new List<string>(row.Cells),
                    OriginalRowIndex = row.OriginalRowIndex,
                    PhysicalStartLine = row.PhysicalStartLine,
                    PhysicalEndLine = row.PhysicalEndLine,
                    IsDiffRow = row.IsDiffRow,
                    DiffColumns = row.DiffColumns != null ? new HashSet<int>(row.DiffColumns) : null,
                    DiffType = row.DiffType,
                    IsBlankRow = row.IsBlankRow
                });
            }
            return clone;
        }

        // ============ 内部数据类 ============

        private class CacheEntry
        {
            public DataTable MasterDataTable { get; set; } = null!;
            public FileTableData MasterFileData { get; set; } = null!;
            public DateTime LastWriteTime { get; set; }
            public long FileSize { get; set; }
        }
    }
}
