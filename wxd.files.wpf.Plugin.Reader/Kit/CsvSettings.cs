using System;
using System.Configuration;
using System.IO;

namespace wxd.files.winforms
{
    /// <summary>
    /// 全局设置管理类 - 使用ConfigurationManager统一存储
    /// </summary>
    public static class CsvSettings
    {
        internal const int DefaultValue = 2;

        #region 主题设置

        private const string ThemeModeKey = "ThemeMode";

        /// <summary>
        /// 主题模式: 0=深色, 1=浅色
        /// </summary>
        public static int ThemeMode
        {
            get => GetIntValue(ThemeModeKey, 1, 0, 1);
            set => SetIntValue(ThemeModeKey, Math.Max(0, Math.Min(1, value)));
        }

        private const string ThemeSkinKey = "ThemeSkin";

        /// <summary>
        /// 界面皮肤: 0=天蓝提质, 1=密集工具, 2=北欧蓝灰, 3=暖沙护眼, 4=复古暖棕, 5=德古拉紫, 6=薄荷绿, 7=淑女粉
        /// </summary>
        public static int ThemeSkin
        {
            get => GetIntValue(ThemeSkinKey, 0, 0, 7);
            set => SetIntValue(ThemeSkinKey, Math.Max(0, Math.Min(7, value)));
        }

        #endregion

        #region 窗格设置

        private const string PaneCountKey = "PaneCount";
        private const string LayoutIndexKey = "LayoutIndex";

        /// <summary>
        /// 窗格数量
        /// </summary>
        public static int PaneCount
        {
            get => GetIntValue(PaneCountKey, 7, 1, 10);
            set => SetIntValue(PaneCountKey, Math.Max(1, Math.Min(10, value)));
        }

        /// <summary>
        /// 布局索引: 0=横向, 1=纵向, 2=流式
        /// </summary>
        public static int LayoutIndex
        {
            get => GetIntValue(LayoutIndexKey, 2, 0, 2);
            set => SetIntValue(LayoutIndexKey, Math.Max(0, Math.Min(2, value)));
        }

        #endregion



        #region 显示隐藏文件夹设置

        private const string ShowHiddenFilesKey = "ShowHiddenFiles";

        /// <summary>
        /// 是否显示隐藏文件夹和文件，默认 false
        /// </summary>
        public static bool ShowHiddenFiles
        {
            get => GetStringValue(ShowHiddenFilesKey, "false") == "true";
            set => SetStringValue(ShowHiddenFilesKey, value ? "true" : "false");
        }

        #endregion

        #region 界面设置（设置对话框）

        private const string UiFontSizeKey = "UiFontSize";

        /// <summary>
        /// 旧版界面字号（磅），8~12，默认 9。仅作迁移源：新设置读 UiFontSizePx。
        /// </summary>
        public static int UiFontSize
        {
            get => GetIntValue(UiFontSizeKey, 9, 8, 12);
            set => SetIntValue(UiFontSizeKey, Math.Max(8, Math.Min(12, value)));
        }

        private const string UiFontSizePxKey = "UiFontSizePx";

        /// <summary>界面字号（px），10~28，0 = 未写入过（迁移时按旧磅值换算）。</summary>
        public static int UiFontSizePx
        {
            get => GetIntValue(UiFontSizePxKey, 0, 0, 99);
            set => SetIntValue(UiFontSizePxKey, Math.Max(0, Math.Min(99, value)));
        }

        private const string UiFontFamilyKey = "UiFontFamily";

        /// <summary>界面字体族名，空 = 默认微软雅黑。</summary>
        public static string UiFontFamily
        {
            get => GetStringValue(UiFontFamilyKey, "");
            set => SetStringValue(UiFontFamilyKey, value ?? "");
        }

        private const string TrayIconEnabledKey = "TrayIconEnabled";

        /// <summary>
        /// 是否启用托盘图标，默认 false。关闭后不再建托盘图标，点 × 直接退出。
        /// </summary>
        public static bool TrayIconEnabled
        {
            get => GetStringValue(TrayIconEnabledKey, "false") == "true";
            set => SetStringValue(TrayIconEnabledKey, value ? "true" : "false");
        }

        #endregion

        #region 截屏设置

        private const string ShotHotkeyEnabledKey = "ShotHotkeyEnabled";

        /// <summary>全局截屏热键开关，默认开启。</summary>
        public static bool ShotHotkeyEnabled
        {
            get => GetStringValue(ShotHotkeyEnabledKey, "true") == "true";
            set => SetStringValue(ShotHotkeyEnabledKey, value ? "true" : "false");
        }

        private const string ShotHotkeyModsKey = "ShotHotkeyMods";
        private const string ShotHotkeyVkKey = "ShotHotkeyVk";

        /// <summary>热键修饰位：MOD_ALT=1 / MOD_CONTROL=2 / MOD_SHIFT=4 / MOD_WIN=8，默认 12（Win+Shift）。</summary>
        public static int ShotHotkeyMods
        {
            get => GetIntValue(ShotHotkeyModsKey, 12, 0, 15);
            set => SetIntValue(ShotHotkeyModsKey, value);
        }

        /// <summary>热键主键虚拟键码，默认 0x41（A），即 Win+Shift+A。</summary>
        public static int ShotHotkeyVk
        {
            get => GetIntValue(ShotHotkeyVkKey, 0x41, 0, 254);
            set => SetIntValue(ShotHotkeyVkKey, value);
        }

        private const string ShotSkipOverlayKey = "ShotSkipOverlayLayers";

        /// <summary>
        /// 自动跳过疑似水印/桌面叠加层（分层 + 点击穿透 + 置顶 + 铺满屏），
        /// 让这类区域退回原始屏幕抓取。关掉后水印层会当普通窗口一起抓。
        /// </summary>
        public static bool ShotSkipOverlayLayers
        {
            get => GetStringValue(ShotSkipOverlayKey, "true") == "true";
            set => SetStringValue(ShotSkipOverlayKey, value ? "true" : "false");
        }

        private const string ShotSkipWindowsKey = "ShotSkipWindows";

        /// <summary>强制跳过的窗口名单：分号分隔，可用 class:/title:/proc: 前缀限定，默认子串匹配。</summary>
        public static string ShotSkipWindows
        {
            get => GetStringValue(ShotSkipWindowsKey, "");
            set => SetStringValue(ShotSkipWindowsKey, value ?? "");
        }

        private const string ShotKeepWindowsKey = "ShotKeepWindows";

        /// <summary>强制保留的窗口名单（格式同上），用于救回被启发式误判成水印层的正常窗口。</summary>
        public static string ShotKeepWindows
        {
            get => GetStringValue(ShotKeepWindowsKey, "");
            set => SetStringValue(ShotKeepWindowsKey, value ?? "");
        }

        private const string ShotSaveDirectoryKey = "ShotSaveDirectory";

        /// <summary>截屏另存的最近目录。</summary>
        public static string ShotSaveDirectory
        {
            get => GetStringValue(ShotSaveDirectoryKey, "");
            set => SetStringValue(ShotSaveDirectoryKey, value ?? "");
        }

        private const string ShotPenColorKey = "ShotPenColor";
        private const string ShotPenWidthKey = "ShotPenWidth";

        /// <summary>标注画笔颜色索引与线宽档位（编辑器记忆上次选择）。</summary>
        public static int ShotPenColor
        {
            get => GetIntValue(ShotPenColorKey, 0, 0, 5);
            set => SetIntValue(ShotPenColorKey, value);
        }

        public static int ShotPenWidth
        {
            get => GetIntValue(ShotPenWidthKey, 1, 0, 2);
            set => SetIntValue(ShotPenWidthKey, value);
        }

        #endregion

        #region 文件夹感知数据（.wxd-work/config.json 文件存储，可随文件夹移植）

        private const string WxdWorkDirName = ".wxd-work";
        private const string WxdConfigFileName = "config.json";
        private const int MaxDirConfigs = 50;

        /// <summary>.wxd-work 配置文件夹路径</summary>
        private static string GetWxdWorkDir(string directoryPath)
        {
            return Path.Combine(directoryPath, WxdWorkDirName);
        }

        /// <summary>.wxd-work/config.json 文件路径</summary>
        private static string GetWxdConfigFilePath(string directoryPath)
        {
            return Path.Combine(GetWxdWorkDir(directoryPath), WxdConfigFileName);
        }

        /// <summary>确保 .wxd-work 隐藏文件夹存在</summary>
        private static void EnsureWxdWorkDir(string directoryPath)
        {
            var dir = GetWxdWorkDir(directoryPath);
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
                // 设为隐藏文件夹
                File.SetAttributes(dir, File.GetAttributes(dir) | FileAttributes.Hidden);
            }
        }

        /// <summary>从 .wxd-work/config.json 读取配置</summary>
        private static DirectoryFrozenConfig? ReadDirConfigFromFile(string directoryPath)
        {
            var configPath = GetWxdConfigFilePath(directoryPath);
            if (!File.Exists(configPath)) return null;
            try
            {
                var json = File.ReadAllText(configPath);
                var cfg = System.Text.Json.JsonSerializer.Deserialize<DirectoryFrozenConfig>(json);
                if (cfg == null) return null;
                cfg.DirectoryPath = directoryPath;
                cfg.LastAccessed = DateTime.UtcNow;
                return cfg;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>将配置写入 .wxd-work/config.json（序列化前清除运行时字段，保持文件干净）</summary>
        private static void WriteDirConfigToFile(string directoryPath, DirectoryFrozenConfig cfg)
        {
            try
            {
                EnsureWxdWorkDir(directoryPath);
                var configPath = GetWxdConfigFilePath(directoryPath);
                // 复制一份用于序列化，清除运行时字段，避免绝对路径写入文件
                var fileCfg = new DirectoryFrozenConfig
                {
                    CsvFrozenRows = cfg.CsvFrozenRows,
                    ExcelFrozenRows = cfg.ExcelFrozenRows,
                    CsvHeaderRowIndex = cfg.CsvHeaderRowIndex,
                    ExcelHeaderRowIndex = cfg.ExcelHeaderRowIndex,
                    CsvUniqueColumnIndex = cfg.CsvUniqueColumnIndex,
                    ExcelUniqueColumnIndex = cfg.ExcelUniqueColumnIndex,
                    CsvMappingRowIndex = cfg.CsvMappingRowIndex,
                    ExcelMappingRowIndex = cfg.ExcelMappingRowIndex,
                    FileSettings = cfg.FileSettings,
                    LinkTemplates = cfg.LinkTemplates,
                };
                var json = System.Text.Json.JsonSerializer.Serialize(fileCfg, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                // 原子写：配置丢失会导致冻结行/表头行/关联模板整批回退
                AtomicFileWriter.TryWriteAllText(configPath, json);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"CsvSettings.WriteDirConfigToFile Error: {ex.Message}");
                System.Diagnostics.Trace.WriteLine($"CsvSettings.WriteDirConfigToFile Error: {ex.Message}");
            }
        }

        /// <summary>删除 .wxd-work/config.json（回退到默认值时调用）</summary>
        private static void DeleteDirConfigFile(string directoryPath)
        {
            try
            {
                var configPath = GetWxdConfigFilePath(directoryPath);
                if (File.Exists(configPath))
                    File.Delete(configPath);
            }
            catch { }
        }

        // ---- 以下方法向后兼容 ConfigurationManager（旧数据），但优先使用文件 ----

        /// <summary>读取所有目录配置列表（仅从 ConfigurationManager，作为回退）</summary>
        private static List<DirectoryFrozenConfig> GetDirConfigsFromConfigManager()
        {
            var json = GetStringValue("DirFrozenConfigs", "[]");
            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<List<DirectoryFrozenConfig>>(json)
                       ?? new List<DirectoryFrozenConfig>();
            }
            catch
            {
                return new List<DirectoryFrozenConfig>();
            }
        }

        /// <summary>保存目录配置列表到 ConfigurationManager（作为回退/缓存）</summary>
        private static void SetDirConfigsToConfigManager(List<DirectoryFrozenConfig> configs)
        {
            configs.Sort((a, b) => b.LastAccessed.CompareTo(a.LastAccessed));
            if (configs.Count > MaxDirConfigs)
                configs.RemoveRange(MaxDirConfigs, configs.Count - MaxDirConfigs);
            var json = System.Text.Json.JsonSerializer.Serialize(configs);
            SetStringValue("DirFrozenConfigs", json);
        }

        /// <summary>
        /// 获取目录配置：优先从 .wxd-work/config.json 读取，
        /// 不存在则从 ConfigurationManager 读取（旧数据兼容），
        /// 仍不存在则返回默认值。
        /// </summary>
        internal static DirectoryFrozenConfig? TryGetDirConfigInternal(string directoryPath)
        {
            return TryGetDirConfig(directoryPath);
        }

        private static DirectoryFrozenConfig? TryGetDirConfig(string directoryPath)
        {
            if (string.IsNullOrEmpty(directoryPath)) return null;

            // 1. 优先从文件读取
            var fileCfg = ReadDirConfigFromFile(directoryPath);
            if (fileCfg != null)
            {
                // ★ 自动迁移旧数据
                MigrateLegacyData(fileCfg);
                return fileCfg;
            }

            // 2. 回退到 ConfigurationManager（旧数据兼容）
            var configs = GetDirConfigsFromConfigManager();
            var cfg = configs.Find(c => c.DirectoryPath.Equals(directoryPath, StringComparison.OrdinalIgnoreCase));
            if (cfg != null)
            {
                cfg.LastAccessed = DateTime.UtcNow;
                // 同步写到文件，下次直接读文件
                WriteDirConfigToFile(directoryPath, cfg);
                SetDirConfigsToConfigManager(configs);
                return cfg;
            }

            return null;
        }

        /// <summary>
        /// 获取或创建目录配置：优先从文件读取，不存在则创建默认值并写回文件。
        /// </summary>
        private static DirectoryFrozenConfig GetOrCreateDirConfig(string directoryPath)
        {
            var cfg = TryGetDirConfig(directoryPath);
            if (cfg != null) return cfg;

            // 3. 创建默认配置
            cfg = new DirectoryFrozenConfig
            {
                DirectoryPath = directoryPath,
                CsvFrozenRows = DefaultValue,
                ExcelFrozenRows = DefaultValue,
                CsvHeaderRowIndex = -1,
                ExcelHeaderRowIndex = -1,
                FileSettings = new(),
                LastModified = DateTime.UtcNow,
                LastAccessed = DateTime.UtcNow
            };
            // 写入文件
            WriteDirConfigToFile(directoryPath, cfg);
            // 也写入 ConfigurationManager 缓存
            var configs = GetDirConfigsFromConfigManager();
            configs.Add(cfg);
            SetDirConfigsToConfigManager(configs);
            return cfg;
        }

        /// <summary>
        /// 保存目录配置：写入 .wxd-work/config.json 并同步到 ConfigurationManager 缓存。
        /// </summary>
        internal static void SaveDirConfigInternal(string directoryPath, Action<DirectoryFrozenConfig> updateAction)
        {
            SaveDirConfig(directoryPath, updateAction);
        }

        private static void SaveDirConfig(string directoryPath, Action<DirectoryFrozenConfig> updateAction)
        {
            if (string.IsNullOrEmpty(directoryPath)) return;
            var cfg = GetOrCreateDirConfig(directoryPath);
            updateAction(cfg);
            cfg.LastModified = DateTime.UtcNow;
            cfg.LastAccessed = DateTime.UtcNow;
            // 写入文件
            WriteDirConfigToFile(directoryPath, cfg);
            // 同步到 ConfigurationManager 缓存
            var configs = GetDirConfigsFromConfigManager();
            var idx = configs.FindIndex(c => c.DirectoryPath.Equals(directoryPath, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
                configs[idx] = cfg;
            else
                configs.Add(cfg);
            SetDirConfigsToConfigManager(configs);
        }

        /// <summary>获取指定目录的CSV冻结行数</summary>
        public static int GetCsvFrozenRowsByDirectory(string directoryPath)
        {
            var cfg = TryGetDirConfig(directoryPath);
            return cfg?.CsvFrozenRows ?? DefaultValue;
        }

        /// <summary>设置指定目录的CSV冻结行数</summary>
        public static void SetCsvFrozenRowsByDirectory(string directoryPath, int value)
        {
            SaveDirConfig(directoryPath, cfg => cfg.CsvFrozenRows = Math.Max(0, Math.Min(8, value)));
        }

        /// <summary>获取指定目录的Excel冻结行数</summary>
        public static int GetExcelFrozenRowsByDirectory(string directoryPath)
        {
            var cfg = TryGetDirConfig(directoryPath);
            return cfg?.ExcelFrozenRows ?? DefaultValue;
        }

        /// <summary>设置指定目录的Excel冻结行数</summary>
        public static void SetExcelFrozenRowsByDirectory(string directoryPath, int value)
        {
            SaveDirConfig(directoryPath, cfg => cfg.ExcelFrozenRows = Math.Max(0, Math.Min(8, value)));
        }

        /// <summary>获取指定目录的列关联列表（从 FileSettings 聚合所有文件的 ColumnLinks）</summary>
        public static List<ColumnLinkConfig> GetColumnLinksByDirectory(string directoryPath)
        {
            var cfg = TryGetDirConfig(directoryPath);
            if (cfg == null) return new();
            return cfg.FileSettings.Values
                .Where(fc => fc.ColumnLinks != null)
                .SelectMany(fc => fc.ColumnLinks!)
                .ToList();
        }

        /// <summary>设置指定目录的列关联列表（按 SourceFile 分组写入 FileSettings）</summary>
        public static void SetColumnLinksByDirectory(string directoryPath, List<ColumnLinkConfig> links)
        {
            if (string.IsNullOrEmpty(directoryPath)) return;
            var dirCfg = GetOrCreateDirConfig(directoryPath);

            // 清除所有文件的旧 ColumnLinks
            foreach (var fc in dirCfg.FileSettings.Values)
                fc.ColumnLinks = null;

            // 按 SourceFile 分组写入
            if (links != null && links.Count > 0)
            {
                foreach (var g in links.GroupBy(l => l.SourceFile))
                    GetOrCreateFileConfig(dirCfg, g.Key).ColumnLinks = g.ToList();
            }

            // 清理空条目
            var emptyKeys = dirCfg.FileSettings
                .Where(kv => kv.Value.IsEmpty)
                .Select(kv => kv.Key).ToList();
            foreach (var key in emptyKeys)
                dirCfg.FileSettings.Remove(key);

            dirCfg.LastModified = DateTime.UtcNow;
            dirCfg.LastAccessed = DateTime.UtcNow;
            WriteDirConfigToFile(directoryPath, dirCfg);
        }

        /// <summary>获取指定目录的文件备注映射表（从 FileSettings 提取 Remark）</summary>
        public static Dictionary<string, string> GetFileRemarksByDirectory(string directoryPath)
        {
            var cfg = TryGetDirConfig(directoryPath);
            if (cfg == null) return new();
            return cfg.FileSettings
                .Where(kv => !string.IsNullOrEmpty(kv.Value.Remark))
                .ToDictionary(kv => kv.Key, kv => kv.Value.Remark!);
        }

        /// <summary>设置指定目录中某个文件的备注名</summary>
        public static void SetFileRemark(string directoryPath, string relativePath, string remark)
        {
            SaveDirConfig(directoryPath, cfg =>
            {
                var fc = GetOrCreateFileConfig(cfg, relativePath);
                fc.Remark = string.IsNullOrEmpty(remark) ? null : remark;
                CleanupFileConfig(cfg, relativePath);
            });
        }

        /// <summary>获取指定目录中某个文件的列可见性配置（从 HiddenColumns 还原 bool[]）</summary>
        public static bool[]? GetColumnVisibility(string directoryPath, string relativePath, int columnCount = 0)
        {
            if (string.IsNullOrEmpty(directoryPath) || string.IsNullOrEmpty(relativePath)) return null;
            var cfg = TryGetDirConfig(directoryPath);
            if (cfg == null || !cfg.FileSettings.TryGetValue(relativePath, out var fileCfg))
                return null;
            if (fileCfg.HiddenColumns == null || fileCfg.HiddenColumns.Count == 0)
                return null; // 全部显示

            // columnCount 为 0 时从隐藏列索引推断（取最大索引+1）
            int count = columnCount > 0 ? columnCount : (fileCfg.HiddenColumns.Any() ? fileCfg.HiddenColumns.Max() + 1 : 0);
            if (count <= 0) return null;

            var states = new bool[count];
            for (int i = 0; i < count; i++)
                states[i] = !fileCfg.HiddenColumns.Contains(i);
            return states;
        }

        /// <summary>设置指定目录中某个文件的列可见性配置（只存隐藏列索引）</summary>
        public static void SetColumnVisibility(string directoryPath, string relativePath, bool[] states)
        {
            if (string.IsNullOrEmpty(directoryPath) || string.IsNullOrEmpty(relativePath) || states == null) return;
            var hiddenCols = new HashSet<int>();
            for (int i = 1; i < states.Length; i++) // 第0列永远可见，不记录
            {
                if (!states[i]) hiddenCols.Add(i);
            }

            SaveDirConfig(directoryPath, cfg =>
            {
                var fc = GetOrCreateFileConfig(cfg, relativePath);
                fc.HiddenColumns = hiddenCols.Count > 0 ? hiddenCols : null;
                CleanupFileConfig(cfg, relativePath);
            });
        }

        /// <summary>获取指定目录的CSV表头行索引</summary>
        public static int GetCsvHeaderRowIndexByDirectory(string directoryPath)
        {
            var cfg = TryGetDirConfig(directoryPath);
            return cfg?.CsvHeaderRowIndex ?? -1;
        }

        /// <summary>设置指定目录的CSV表头行索引</summary>
        public static void SetCsvHeaderRowIndexByDirectory(string directoryPath, int value)
        {
            SaveDirConfig(directoryPath, cfg => cfg.CsvHeaderRowIndex = value);
        }

        /// <summary>获取指定目录的Excel表头行索引</summary>
        public static int GetExcelHeaderRowIndexByDirectory(string directoryPath)
        {
            var cfg = TryGetDirConfig(directoryPath);
            return cfg?.ExcelHeaderRowIndex ?? -1;
        }

        /// <summary>设置指定目录的Excel表头行索引</summary>
        public static void SetExcelHeaderRowIndexByDirectory(string directoryPath, int value)
        {
            SaveDirConfig(directoryPath, cfg => cfg.ExcelHeaderRowIndex = value);
        }

        /// <summary>获取指定目录的CSV唯一列索引</summary>
        public static int GetCsvUniqueColumnIndexByDirectory(string directoryPath)
        {
            var cfg = TryGetDirConfig(directoryPath);
            return cfg?.CsvUniqueColumnIndex ?? -1;
        }

        /// <summary>设置指定目录的CSV唯一列索引</summary>
        public static void SetCsvUniqueColumnIndexByDirectory(string directoryPath, int value)
        {
            SaveDirConfig(directoryPath, cfg => cfg.CsvUniqueColumnIndex = value);
        }

        /// <summary>获取指定目录的Excel唯一列索引</summary>
        public static int GetExcelUniqueColumnIndexByDirectory(string directoryPath)
        {
            var cfg = TryGetDirConfig(directoryPath);
            return cfg?.ExcelUniqueColumnIndex ?? -1;
        }

        /// <summary>设置指定目录的Excel唯一列索引</summary>
        public static void SetExcelUniqueColumnIndexByDirectory(string directoryPath, int value)
        {
            SaveDirConfig(directoryPath, cfg => cfg.ExcelUniqueColumnIndex = value);
        }

        /// <summary>获取指定目录的CSV映射行索引</summary>
        public static int GetCsvMappingRowIndexByDirectory(string directoryPath)
        {
            var cfg = TryGetDirConfig(directoryPath);
            return cfg?.CsvMappingRowIndex ?? -1;
        }

        /// <summary>设置指定目录的CSV映射行索引</summary>
        public static void SetCsvMappingRowIndexByDirectory(string directoryPath, int value)
        {
            SaveDirConfig(directoryPath, cfg => cfg.CsvMappingRowIndex = value);
        }

        /// <summary>获取指定目录的Excel映射行索引</summary>
        public static int GetExcelMappingRowIndexByDirectory(string directoryPath)
        {
            var cfg = TryGetDirConfig(directoryPath);
            return cfg?.ExcelMappingRowIndex ?? -1;
        }

        /// <summary>设置指定目录的Excel映射行索引</summary>
        public static void SetExcelMappingRowIndexByDirectory(string directoryPath, int value)
        {
            SaveDirConfig(directoryPath, cfg => cfg.ExcelMappingRowIndex = value);
        }

        /// <summary>获取指定文件的唯一列索引（文件级优先，否则回退目录级）</summary>
        public static int GetFileUniqueColumn(string directoryPath, string relativePath, TableFileType fileType)
        {
            if (string.IsNullOrEmpty(directoryPath) || string.IsNullOrEmpty(relativePath)) return -1;
            var cfg = TryGetDirConfig(directoryPath);
            if (cfg == null) return -1;

            // 优先文件级
            if (cfg.FileSettings.TryGetValue(relativePath, out var fileCfg)
                && fileCfg.UniqueColumnIndex.HasValue)
                return fileCfg.UniqueColumnIndex.Value;

            // 回退目录级
            return fileType == TableFileType.Csv
                ? cfg.CsvUniqueColumnIndex
                : cfg.ExcelUniqueColumnIndex;
        }

        /// <summary>设置指定文件的唯一列索引</summary>
        public static void SetFileUniqueColumn(string directoryPath, string relativePath, int columnIndex)
        {
            if (string.IsNullOrEmpty(directoryPath) || string.IsNullOrEmpty(relativePath)) return;
            SaveDirConfig(directoryPath, cfg =>
            {
                var fc = GetOrCreateFileConfig(cfg, relativePath);
                fc.UniqueColumnIndex = columnIndex;
                CleanupFileConfig(cfg, relativePath);
            });
        }

        /// <summary>获取指定文件的冻结列数（显示列口径，0 = 不冻结）</summary>
        public static int GetFileFrozenColumnCount(string directoryPath, string relativePath)
        {
            if (string.IsNullOrEmpty(directoryPath) || string.IsNullOrEmpty(relativePath)) return 0;
            var cfg = TryGetDirConfig(directoryPath);
            if (cfg == null || !cfg.FileSettings.TryGetValue(relativePath, out var fileCfg))
                return 0;
            return fileCfg.FrozenColumnCount is > 0 ? fileCfg.FrozenColumnCount.Value : 0;
        }

        /// <summary>设置指定文件的冻结列数（0 表示取消冻结）</summary>
        public static void SetFileFrozenColumnCount(string directoryPath, string relativePath, int columnCount)
        {
            if (string.IsNullOrEmpty(directoryPath) || string.IsNullOrEmpty(relativePath)) return;
            columnCount = Math.Max(0, columnCount);  // 上传值只允许非负，越界上限由调用方按实际列数钳制
            SaveDirConfig(directoryPath, cfg =>
            {
                var fc = GetOrCreateFileConfig(cfg, relativePath);
                fc.FrozenColumnCount = columnCount > 0 ? columnCount : null;
                CleanupFileConfig(cfg, relativePath);
            });
        }

        #endregion

        #region 全局关联模板存储

        private const string LinkTemplatesKey = "LinkTemplates";

        /// <summary>获取所有关联配置模板（全局存储）</summary>
        public static List<LinkTemplate> GetLinkTemplates()
        {
            var json = GetStringValue(LinkTemplatesKey, "[]");
            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<List<LinkTemplate>>(json)
                       ?? new List<LinkTemplate>();
            }
            catch
            {
                return new List<LinkTemplate>();
            }
        }

        /// <summary>保存所有关联配置模板（全局存储）</summary>
        public static void SetLinkTemplates(List<LinkTemplate> templates)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(templates);
            SetStringValue(LinkTemplatesKey, json);
        }

        #endregion

        #region 基础配置方法

        // 全局设置的写入不再走 ConfigurationManager：本机实测 ConfigurationManager.Save
        // 单次要 ~11 秒，导致"选个文件/切个主题"都像卡死。
        // 现在：内存字典 + .wxd-work/settings.json + 后台合并写；ConfigurationManager 只作为旧数据只读兜底。
        private static Dictionary<string, string>? _settingsCache;
        private static bool _settingsLoaded;
        private static int _settingsVersion;
        private static readonly object _settingsLock = new();
        private static readonly object _settingsSaveLock = new();
        private static bool _settingsSaveRunning;
        private static Task? _settingsSaveTask;

        private static string SettingsFilePath
        {
            get
            {
                try
                {
                    return Path.Combine(AppContext.BaseDirectory, ".wxd-work", "settings.json");
                }
                catch
                {
                    return Path.Combine(Path.GetTempPath(), "wxd-settings.json");
                }
            }
        }

        private static void EnsureSettingsLoaded()
        {
            if (_settingsLoaded) return;
            _settingsLoaded = true;

            try
            {
                var file = SettingsFilePath;
                if (File.Exists(file))
                {
                    var json = File.ReadAllText(file);
                    _settingsCache = System.Text.Json.JsonSerializer
                        .Deserialize<Dictionary<string, string>>(json);
                }
            }
            catch
            {
                // 文件存在但读不出来（损坏/占用）：先留一份备份，避免后续写入把它彻底覆盖
                try
                {
                    var file = SettingsFilePath;
                    if (File.Exists(file))
                        File.Copy(file, file + ".bad", overwrite: true);
                }
                catch { }
            }

            _settingsCache ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private static int GetIntValue(string key, int defaultValue, int minValue, int maxValue)
        {
            var raw = GetStringValue(key, "");
            if (int.TryParse(raw, out int result))
                return Math.Max(minValue, Math.Min(maxValue, result));
            return defaultValue;
        }

        private static void SetIntValue(string key, int value) => SetStringValue(key, value.ToString());

        internal static string GetStringValue(string key, string defaultValue)
        {
            lock (_settingsLock)
            {
                EnsureSettingsLoaded();
                if (_settingsCache!.TryGetValue(key, out var cached))
                    return cached;
            }

            // 旧配置只读兜底（读取很快，实测 <1ms）
            try
            {
                var legacy = ConfigurationManager.AppSettings[key];
                if (legacy != null)
                {
                    lock (_settingsLock) { _settingsCache![key] = legacy; }
                    return legacy;
                }
            }
            catch { }

            return defaultValue;
        }

        internal static void SetStringValue(string key, string value)
        {
            lock (_settingsLock)
            {
                EnsureSettingsLoaded();
                if (_settingsCache!.TryGetValue(key, out var existing)
                    && string.Equals(existing, value, StringComparison.Ordinal))
                    return;   // 值没变就不写盘

                _settingsCache[key] = value;
                _settingsVersion++;
            }

            ScheduleSettingsSave();
        }

        /// <summary>
        /// 同步落盘：关窗/退出前调用。settings 的常规写入是 300ms 防抖的后台任务，
        /// 进程退出会把还没跑完的任务带走，导致关窗前的主题/窗格/页签状态丢失。
        /// 这里直接按当前缓存写一次（JSON 文件，毫秒级），不依赖后台任务。
        /// </summary>
        internal static void FlushSettings()
        {
            try
            {
                // 先等后台防抖任务跑完，避免它拿着旧快照在 Flush 之后又把旧内容写回去
                Task? pending;
                lock (_settingsSaveLock) { pending = _settingsSaveTask; }
                if (pending != null && !pending.IsCompleted)
                {
                    try { pending.Wait(2000); } catch { }
                }

                string json;
                lock (_settingsLock)
                {
                    if (!_settingsLoaded || _settingsCache == null) return;
                    json = System.Text.Json.JsonSerializer.Serialize(_settingsCache);
                }

                var file = SettingsFilePath;
                var dir = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                AtomicFileWriter.TryWriteAllText(file, json);
            }
            catch { }
        }

        /// <summary>同步落盘最近访问路径（关窗前调用，避免最后一条路径丢失）。</summary>
        internal static void FlushRecentPaths()
        {
            try
            {
                Task? pending;
                lock (_recentPathsSaveLock) { pending = _recentPathsSaveTask; }
                if (pending != null && !pending.IsCompleted)
                {
                    try { pending.Wait(2000); } catch { }
                }

                string json;
                lock (_recentPathsLock)
                {
                    if (!_recentPathsLoaded || _recentPathsCache == null) return;
                    json = System.Text.Json.JsonSerializer.Serialize(_recentPathsCache);
                }

                var file = RecentPathsFilePath;
                var dir = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                AtomicFileWriter.TryWriteAllText(file, json);
            }
            catch { }
        }

        private static void ScheduleSettingsSave()
        {
            lock (_settingsSaveLock)
            {
                if (_settingsSaveRunning) return;
                _settingsSaveRunning = true;
            }

            _settingsSaveTask = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(300).ConfigureAwait(false);   // 合并同一批设置变更

                    int savedVersion;
                    while (true)
                    {
                        string json;
                        int version;
                        lock (_settingsLock)
                        {
                            version = _settingsVersion;
                            json = System.Text.Json.JsonSerializer.Serialize(
                                _settingsCache ?? new Dictionary<string, string>());
                        }

                        var file = SettingsFilePath;
                        var dir = Path.GetDirectoryName(file);
                        if (!string.IsNullOrEmpty(dir))
                            Directory.CreateDirectory(dir);
                        AtomicFileWriter.TryWriteAllText(file, json);
                        savedVersion = version;

                        lock (_settingsLock)
                        {
                            if (version == _settingsVersion) break;
                        }
                    }

                    lock (_settingsSaveLock)
                    {
                        _settingsSaveRunning = false;
                    }

                    bool changed;
                    lock (_settingsLock)
                    {
                        changed = savedVersion != _settingsVersion;
                    }
                    if (changed) ScheduleSettingsSave();
                }
                catch
                {
                    lock (_settingsSaveLock) { _settingsSaveRunning = false; }
                }
            });
        }

        #endregion

        #region 阅读器记忆目录

        private const string CsvReaderDirKey = "CsvReaderLastDirectory";
        private const string LargeFileViewerDirKey = "LargeFileViewerLastDirectory";

        /// <summary>
        /// 阅读器（CSV/Excel）上次选择的目录
        /// </summary>
        public static string CsvReaderLastDirectory
        {
            get => GetStringValue(CsvReaderDirKey, "");
            set => SetStringValue(CsvReaderDirKey, value);
        }

        /// <summary>
        /// 大文件阅读器上次选择的目录
        /// </summary>
        public static string LargeFileViewerLastDirectory
        {
            get => GetStringValue(LargeFileViewerDirKey, "");
            set => SetStringValue(LargeFileViewerDirKey, value);
        }

        private const string TextCompareDirKey = "TextCompareLastDirectory";

        /// <summary>
        /// 文本比对上次选择文件的目录
        /// </summary>
        public static string TextCompareLastDirectory
        {
            get => GetStringValue(TextCompareDirKey, "");
            set => SetStringValue(TextCompareDirKey, value);
        }

        #endregion

        #region 自定义命令列表

        private const string CustomCommandsKey = "CustomCommands";

        /// <summary>获取所有自定义命令列表</summary>
        public static List<CustomCommandItem> GetCustomCommands()
        {
            var json = GetStringValue(CustomCommandsKey, "[]");
            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<List<CustomCommandItem>>(json)
                       ?? new List<CustomCommandItem>();
            }
            catch
            {
                return new List<CustomCommandItem>();
            }
        }

        /// <summary>保存自定义命令列表</summary>
        public static void SetCustomCommands(List<CustomCommandItem> commands)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(commands);
            SetStringValue(CustomCommandsKey, json);
        }

        #endregion

        #region 最近访问路径历史

        private const string RecentPathsKey = "RecentPaths";

        // 最近路径走"内存缓存 + 后台合并写"。
        // ConfigurationManager.Save 在这台机器上单次要 ~11 秒，启动时 5 个窗格各写一次
        // 会把主界面卡住近一分钟；现在同一批导航只落一次配置，而且不占 UI 线程。
        private static List<string>? _recentPathsCache;
        private static bool _recentPathsLoaded;
        private static int _recentPathsVersion;
        private static readonly object _recentPathsLock = new();
        private static readonly object _recentPathsSaveLock = new();
        private static bool _recentPathsSaveRunning;
        private static Task? _recentPathsSaveTask;

        /// <summary>
        /// 最近路径单独存一个 JSON 文件：不走 ConfigurationManager。
        /// 这台机器上 ConfigurationManager.Save 单次要 ~11 秒，启动时写它会把 UI 卡住。
        /// </summary>
        private static string RecentPathsFilePath
        {
            get
            {
                try
                {
                    return Path.Combine(AppContext.BaseDirectory, ".wxd-work", "recent-paths.json");
                }
                catch
                {
                    return Path.Combine(Path.GetTempPath(), "wxd-recent-paths.json");
                }
            }
        }

        /// <summary>获取最近访问的路径列表（最多15条）</summary>
        public static List<string> GetRecentPaths()
        {
            lock (_recentPathsLock)
            {
                EnsureRecentPathsLoaded();
                return new List<string>(_recentPathsCache!);
            }
        }

        /// <summary>添加一条路径到最近访问记录，保留最近15条；落盘在后台合并执行</summary>
        public static void AddRecentPath(string path)
        {
            lock (_recentPathsLock)
            {
                EnsureRecentPathsLoaded();

                // 已经在最前面就不用改，也就不触发配置写入
                if (_recentPathsCache!.Count > 0
                    && string.Equals(_recentPathsCache[0], path, StringComparison.OrdinalIgnoreCase))
                    return;

                _recentPathsCache.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));
                _recentPathsCache.Insert(0, path);
                if (_recentPathsCache.Count > 15)
                    _recentPathsCache.RemoveRange(15, _recentPathsCache.Count - 15);
                _recentPathsVersion++;
            }

            ScheduleRecentPathsSave();
        }

        private static void EnsureRecentPathsLoaded()
        {
            if (_recentPathsLoaded) return;
            _recentPathsLoaded = true;

            try
            {
                string? json = null;
                var file = RecentPathsFilePath;
                if (File.Exists(file))
                    json = File.ReadAllText(file);

                // 兼容旧版本：第一次从 ConfigurationManager 里迁移出来
                if (json == null)
                    json = GetStringValue(RecentPathsKey, "[]");

                _recentPathsCache = System.Text.Json.JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
            }
            catch
            {
                _recentPathsCache = new List<string>();
            }
        }

        private static void ScheduleRecentPathsSave()
        {
            lock (_recentPathsSaveLock)
            {
                if (_recentPathsSaveRunning) return;
                _recentPathsSaveRunning = true;
            }

            _recentPathsSaveTask = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(600).ConfigureAwait(false);   // 合并同一批导航

                    int savedVersion;
                    while (true)
                    {
                        string json;
                        int version;
                        lock (_recentPathsLock)
                        {
                            version = _recentPathsVersion;
                            json = System.Text.Json.JsonSerializer.Serialize(_recentPathsCache ?? new List<string>());
                        }

                        var file = RecentPathsFilePath;
                        var dir = Path.GetDirectoryName(file);
                        if (!string.IsNullOrEmpty(dir))
                            Directory.CreateDirectory(dir);
                        AtomicFileWriter.TryWriteAllText(file, json);
                        savedVersion = version;

                        lock (_recentPathsLock)
                        {
                            if (version == _recentPathsVersion) break;
                        }
                    }

                    lock (_recentPathsSaveLock)
                    {
                        _recentPathsSaveRunning = false;
                    }

                    // 收尾窗口里又有新路径：再排一次
                    bool changed;
                    lock (_recentPathsLock)
                    {
                        changed = savedVersion != _recentPathsVersion;
                    }
                    if (changed) ScheduleRecentPathsSave();
                }
                catch
                {
                    lock (_recentPathsSaveLock) { _recentPathsSaveRunning = false; }
                }
            });
        }

        #endregion

        /// <summary>
        /// 保存设置（兼容性方法）
        /// </summary>
        public static void Save()
        {
            // 设置已经在属性setter中保存，这里是为了兼容之前的调用
        }

        #region 文件级配置辅助方法

        /// <summary>获取或创建文件配置条目</summary>
        private static FileConfig GetOrCreateFileConfig(DirectoryFrozenConfig cfg, string relativePath)
        {
            if (!cfg.FileSettings.TryGetValue(relativePath, out var fileCfg))
            {
                fileCfg = new FileConfig();
                cfg.FileSettings[relativePath] = fileCfg;
            }
            return fileCfg;
        }

        /// <summary>清理空配置条目（所有字段都为默认值时删除）</summary>
        private static void CleanupFileConfig(DirectoryFrozenConfig cfg, string relativePath)
        {
            if (cfg.FileSettings.TryGetValue(relativePath, out var fileCfg) && fileCfg.IsEmpty)
                cfg.FileSettings.Remove(relativePath);
        }

        /// <summary>自动迁移旧数据到新 FileSettings 结构</summary>
        private static void MigrateLegacyData(DirectoryFrozenConfig cfg)
        {
            bool migrated = false;

            // 1. ColumnLinks → 按 SourceFile 分组写入 FileSettings
            if (cfg.ColumnLinks != null && cfg.ColumnLinks.Count > 0)
            {
                foreach (var g in cfg.ColumnLinks.GroupBy(l => l.SourceFile))
                    GetOrCreateFileConfig(cfg, g.Key).ColumnLinks = g.ToList();
                cfg.ColumnLinks = null;
                migrated = true;
            }

            // 2. FileRemarks → FileSettings[relPath].Remark
            if (cfg.FileRemarks != null && cfg.FileRemarks.Count > 0)
            {
                foreach (var kv in cfg.FileRemarks)
                {
                    if (!string.IsNullOrEmpty(kv.Value))
                        GetOrCreateFileConfig(cfg, kv.Key).Remark = kv.Value;
                }
                cfg.FileRemarks = null;
                migrated = true;
            }

            // 3. ColumnVisibility → FileSettings[relPath].HiddenColumns
            if (cfg.ColumnVisibility != null && cfg.ColumnVisibility.Count > 0)
            {
                foreach (var kv in cfg.ColumnVisibility)
                {
                    var parts = kv.Value.Split(',');
                    var hidden = new HashSet<int>();
                    for (int i = 1; i < parts.Length; i++) // 跳过第0列
                        if (parts[i] == "false") hidden.Add(i);
                    if (hidden.Count > 0)
                        GetOrCreateFileConfig(cfg, kv.Key).HiddenColumns = hidden;
                }
                cfg.ColumnVisibility = null;
                migrated = true;
            }

            if (migrated)
                WriteDirConfigToFile(cfg.DirectoryPath, cfg);
        }

        #endregion
    }
}
