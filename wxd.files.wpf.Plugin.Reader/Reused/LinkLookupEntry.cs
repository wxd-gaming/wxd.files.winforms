using System.Collections.Generic;

namespace wxd.files.winforms
{
    /// <summary>关联查找条目（包含ID集合和ID→显示名映射）</summary>
    public class LinkLookupEntry
    {
        /// <summary>关联列的值集合（用于快速查找）</summary>
        public HashSet<string> Values { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>ID → 显示名映射（当配置了显示列时填充）</summary>
        public Dictionary<string, string> DisplayNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>目标文件的相对路径</summary>
        public string TargetFile { get; set; } = "";
        /// <summary>目标列的表头名称</summary>
        public string TargetColumnName { get; set; } = "";
        /// <summary>显示列的表头名称</summary>
        public string DisplayColumnName { get; set; } = "";

        /// <summary>ID → 完整行数据（表模式使用：ID → 该行所有单元格值列表）</summary>
        public Dictionary<string, List<string>> RowData { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>目标文件的列名列表（表模式使用：用于自动生成列头）</summary>
        public List<string> ColumnNames { get; set; } = new();

        /// <summary>ID → 行原始数据字符串（未切割的整行）</summary>
        public Dictionary<string, string> RowRawStrings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
