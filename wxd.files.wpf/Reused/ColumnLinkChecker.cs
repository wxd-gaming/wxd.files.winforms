using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace wxd.files.winforms
{
    /// <summary>单元格关联校验结果。</summary>
    public enum LinkCellState
    {
        /// <summary>该列没配关联，或单元格为空：保持默认底色</summary>
        NotConfigured = 0,
        /// <summary>配了关联且全部命中</summary>
        Ok = 1,
        /// <summary>配了关联但有值在关联表里找不到（界面层染红）</summary>
        Missing = 2,
    }

    /// <summary>
    /// 当前文件的关联计划：把"哪些配置属于本文件、哪些列有链接"预先算好，
    /// 逐格判断只做一次数组下标比较（宽表里绝大多数单元格走这条快路径）。
    /// </summary>
    public sealed class ColumnLinkPlan
    {
        public List<ColumnLinkConfig> Relevant { get; } = new();
        /// <summary>原始列索引 → 该列是否配置了关联</summary>
        public bool[] ColumnFlags { get; set; } = Array.Empty<bool>();

        public bool Any => Relevant.Count > 0;
    }

    /// <summary>
    /// 列关联检查器 — 按跨文件列关联规则判断单元格值在关联表里是否存在。
    /// 这里只做纯判定（不碰 Control / Color / EventArgs），染色由各界面自己按
    /// <see cref="LinkCellState"/> 决定：WinForms 写 CellStyle.BackColor，
    /// WPF 由列样式取画刷，两边共用同一套匹配与切割口径。
    /// </summary>
    public static class ColumnLinkChecker
    {
        public static string GetRelativePath(string fullPath, string rootDir)
        {
            if (fullPath.StartsWith(rootDir, StringComparison.OrdinalIgnoreCase))
                return fullPath.Substring(rootDir.Length).TrimStart(Path.DirectorySeparatorChar);
            return Path.GetFileName(fullPath);
        }

        /// <summary>读目录级关联配置，并把引用模板的列刷新到模板最新内容。</summary>
        public static List<ColumnLinkConfig> LoadLinks(string rootDir)
        {
            var links = CsvSettings.GetColumnLinksByDirectory(rootDir);
            if (links == null) return new List<ColumnLinkConfig>();
            foreach (var link in links)
            {
                try { link.RefreshFromTemplate(); }
                catch { /* 模板缺失不该让整个表格打不开 */ }
            }
            return links;
        }

        /// <summary>筛出属于当前文件的配置，并标记哪些原始列有链接。</summary>
        public static ColumnLinkPlan BuildPlan(List<ColumnLinkConfig>? columnLinks,
            string currentRel, string fileName, int columnCount)
        {
            var plan = new ColumnLinkPlan();
            if (columnLinks == null || columnLinks.Count == 0) return plan;

            plan.ColumnFlags = new bool[Math.Max(0, columnCount)];
            foreach (var link in columnLinks)
            {
                if (link.FieldLinks == null || link.FieldLinks.Count == 0) continue;
                if (!LinkSourceMatcher.Matches(link.SourceFile, currentRel, fileName)) continue;

                plan.Relevant.Add(link);
                if ((uint)link.SourceColumnIndex < (uint)plan.ColumnFlags.Length)
                    plan.ColumnFlags[link.SourceColumnIndex] = true;
            }
            return plan;
        }

        /// <summary>逐格判定。originalColIndex 是隐藏列换算后的原始列索引。</summary>
        public static LinkCellState CheckCell(FileDataCache cache, ColumnLinkPlan plan,
            string currentRel, int originalColIndex, string? cellValue)
        {
            if (string.IsNullOrEmpty(currentRel)) return LinkCellState.NotConfigured;

            // ★ 快路径：该列没有关联配置
            if ((uint)originalColIndex < (uint)plan.ColumnFlags.Length
                && !plan.ColumnFlags[originalColIndex]) return LinkCellState.NotConfigured;

            var linkConfig = plan.Relevant.FirstOrDefault(l => l.SourceColumnIndex == originalColIndex);
            if (linkConfig?.FieldLinks == null || linkConfig.FieldLinks.Count == 0)
                return LinkCellState.NotConfigured;

            var cellText = (cellValue ?? "").Trim();
            if (cellText.Length == 0) return LinkCellState.NotConfigured;

            return HasMissing(cache, linkConfig, currentRel, originalColIndex, cellText)
                ? LinkCellState.Missing
                : LinkCellState.Ok;
        }

        /// <summary>检查指定值在目标表中是否存在（检查所有有关联的字段）</summary>
        /// <param name="cache">关联 lookup 所在的缓存实例（由调用方的阅读器窗口持有）</param>
        public static bool IsLinkValueValid(FileDataCache cache, string filePath, string rootDir,
            int originalColumnIndex, string cellValue, List<ColumnLinkConfig>? columnLinks = null)
        {
            if (string.IsNullOrEmpty(cellValue) || string.IsNullOrEmpty(rootDir)) return false;

            string currentRel = GetRelativePath(filePath, rootDir);
            var linkConfig = columnLinks?.FirstOrDefault(l =>
                LinkSourceMatcher.Matches(l.SourceFile, currentRel, Path.GetFileName(filePath)) &&
                l.SourceColumnIndex == originalColumnIndex);

            if (linkConfig?.FieldLinks == null || linkConfig.FieldLinks.Count == 0) return false;

            var fieldRows = linkConfig.ExtractRows(cellValue);
            foreach (var fl in linkConfig.FieldLinks)
            {
                if (string.IsNullOrEmpty(fl.TargetFile)) continue;

                string fieldPrefix = $"{currentRel}|{originalColumnIndex}->field{fl.FieldIndex}->";
                foreach (var entry in cache.GetLookupsByPrefix(fieldPrefix))
                {
                    // 任一段的任一值能在 lookup 里查到就算有效
                    foreach (var fieldValues in fieldRows)
                    {
                        string fieldVal = fl.FieldIndex < fieldValues.Count ? fieldValues[fl.FieldIndex] : "";
                        if (!string.IsNullOrEmpty(fieldVal) && entry.Values.Contains(fieldVal)) return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// 只要有任何一段有任何一个值在关联表里查不到就算缺失（逐个 lookup 都查，
        /// 命中一条不代表其它关联表也命中）；lookup 为空时不报错，与现网口径一致。
        /// 切割口径与 tooltip 完全一致：前 N-1 步按行拆、最后一步按列拆。
        /// </summary>
        private static bool HasMissing(FileDataCache cache, ColumnLinkConfig linkConfig,
            string currentRel, int originalColIndex, string cellValue)
        {
            var fieldRows = linkConfig.ExtractRows(cellValue);

            foreach (var fl in linkConfig.FieldLinks)
            {
                if (string.IsNullOrEmpty(fl.TargetFile)) continue;

                string fieldPrefix = $"{currentRel}|{originalColIndex}->field{fl.FieldIndex}->";
                foreach (var entry in cache.GetLookupsByPrefix(fieldPrefix))
                {
                    foreach (var fieldValues in fieldRows)
                    {
                        string fieldVal = fl.FieldIndex < fieldValues.Count ? fieldValues[fl.FieldIndex] : "";
                        if (!string.IsNullOrEmpty(fieldVal) && !entry.Values.Contains(fieldVal))
                            return true;
                    }
                }
            }
            return false;
        }
    }
}
