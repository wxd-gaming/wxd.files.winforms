using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace wxd.files.winforms
{
    /// <summary>提示框里的一行。Cells 用于表格式渲染，Text 是制表符拼接的纯文本兜底。</summary>
    public sealed class LinkTipLine
    {
        public string Text { get; set; } = "";
        public bool IsWarning { get; set; }
        public List<string> Cells { get; } = new();
    }

    /// <summary>单元格关联提示的内容：标题 + 行 + 可选表头。</summary>
    public sealed class LinkTipContent
    {
        public string? Title { get; set; }
        public List<LinkTipLine> Lines { get; } = new();
        public List<string>? Headers { get; set; }
        /// <summary>无关联配置时的纯文本提示（列标题悬停用）</summary>
        public string? PlainText { get; set; }
    }

    /// <summary>
    /// 关联单元格的提示内容生成（纯逻辑，不含界面类型）。
    /// 切割、查表、命名口径与 WinForms TableBrowserControl 的 tooltip 一致，
    /// 界面层只负责把 Title / Headers / Lines 画出来。
    /// </summary>
    public static class ColumnLinkTips
    {
        /// <summary>无关联配置的单元格也给出「列名 — 第N行 + 原值」，与现网一致。</summary>
        public static LinkTipContent CellFallback(string headerName, int lineLabel, string cellValue)
        {
            var tip = new LinkTipContent { Title = $"{headerName}  --  第{lineLabel}行" };
            tip.Lines.Add(new LinkTipLine { Text = cellValue, Cells = { cellValue } });
            return tip;
        }

        /// <summary>
        /// 生成单元格提示。columnLinks 用目录级原始列表而不是 ColumnLinkPlan：
        /// 计划里只留了有关联目标的配置，而“只切割不关联”的格式模式同样要出提示。
        /// </summary>
        public static LinkTipContent? Build(FileDataCache cache, List<ColumnLinkConfig>? columnLinks,
            string currentRel, string fileName, int originalColIndex, string cellValue,
            string headerName, int lineLabel, Dictionary<string, string>? fileRemarks = null)
        {
            var text = (cellValue ?? "").Trim();
            if (text.Length == 0 || string.IsNullOrEmpty(currentRel)) return null;

            var cfg = columnLinks?.FirstOrDefault(l =>
                LinkSourceMatcher.Matches(l.SourceFile, currentRel, fileName) &&
                l.SourceColumnIndex == originalColIndex);
            if (cfg == null) return CellFallback(headerName, lineLabel, text);

            bool hasFieldLinks = cfg.FieldLinks.Any(f => !string.IsNullOrEmpty(f.TargetFile));
            return hasFieldLinks
                ? BuildFieldLinked(cache, cfg, currentRel, originalColIndex, text, headerName, lineLabel, fileRemarks)
                : BuildFormatOnly(cfg, text, headerName, lineLabel);
        }

        /// <summary>有关联目标：逐段查关联表，命中显示「值(显示名)」，未命中显示「值(未找到)」并置顶。</summary>
        private static LinkTipContent BuildFieldLinked(FileDataCache cache, ColumnLinkConfig cfg,
            string currentRel, int originalColIndex, string cellValue,
            string headerName, int lineLabel, Dictionary<string, string>? fileRemarks)
        {
            var headers = SplitHeaders(cfg);

            var descs = cfg.FieldLinks
                .Where(f => !string.IsNullOrEmpty(f.TargetFile))
                .Select(f =>
                {
                    string file = DisplayFileName(f.TargetFile, fileRemarks);
                    string col = !string.IsNullOrEmpty(f.TargetColumnName) ? $"[{f.TargetColumnName}]" : $"[列{f.TargetColumnIndex}]";
                    return file + col;
                })
                .ToList();

            var tip = new LinkTipContent
            {
                Title = $"关联: {string.Join(", ", descs)}{GlobalConst.LfChar}来自: {headerName} — 第{lineLabel}行",
                Headers = headers
            };

            var rows = cfg.ExtractRows(cellValue);
            int totalCols = rows.Count > 0 ? rows.Max(r => r.Count) : 1;
            if (headers != null && headers.Count > totalCols) totalCols = headers.Count;

            foreach (var rowCells in rows)
            {
                var line = new LinkTipLine();
                bool warning = false;

                for (int col = 0; col < totalCols; col++)
                {
                    string fieldVal = col < rowCells.Count ? rowCells[col] : "";
                    var fl = cfg.FieldLinks.FirstOrDefault(f => f.FieldIndex == col);
                    if (fl == null || string.IsNullOrEmpty(fl.TargetFile) || string.IsNullOrEmpty(fieldVal))
                    {
                        line.Cells.Add(fieldVal);
                        continue;
                    }

                    string prefix = $"{currentRel}|{originalColIndex}->field{fl.FieldIndex}->{fl.TargetFile}:{fl.TargetColumnIndex}";
                    var lookup = cache.GetLookupsByPrefix(prefix).FirstOrDefault();
                    if (lookup == null)
                    {
                        // lookup 还没建好（后台构建中）：原样显示，不谎报未找到
                        line.Cells.Add(fieldVal);
                        continue;
                    }
                    if (lookup.Values.Contains(fieldVal))
                    {
                        string name = lookup.DisplayNames.TryGetValue(fieldVal, out var dn) && !string.IsNullOrEmpty(dn)
                            ? $"{fieldVal}({dn})" : fieldVal;
                        line.Cells.Add(name);
                    }
                    else
                    {
                        line.Cells.Add($"{fieldVal}(未找到)");
                        warning = true;
                    }
                }

                line.IsWarning = warning;
                line.Text = string.Join("\t", line.Cells);
                tip.Lines.Add(line);
            }

            OrderWarningsFirst(tip, headers);
            return tip;
        }

        /// <summary>只有切割规则、没有关联目标：把单元格按规则切成小表格展示。</summary>
        private static LinkTipContent BuildFormatOnly(ColumnLinkConfig cfg, string cellValue,
            string headerName, int lineLabel)
        {
            var headers = SplitHeaders(cfg);
            var tip = new LinkTipContent
            {
                Title = $"{headerName}  --  第{lineLabel}行",
                Headers = headers
            };

            var rows = cfg.ExtractRows(cellValue);
            int totalCols = rows.Count > 0 ? rows.Max(r => r.Count) : 1;
            if (headers != null && headers.Count > totalCols) totalCols = headers.Count;

            foreach (var rowCells in rows)
            {
                var line = new LinkTipLine();
                for (int col = 0; col < totalCols; col++)
                    line.Cells.Add(col < rowCells.Count ? rowCells[col] : "-");
                line.Text = string.Join("\t", line.Cells);
                tip.Lines.Add(line);
            }

            OrderWarningsFirst(tip, headers);
            return tip;
        }

        private static List<string>? SplitHeaders(ColumnLinkConfig cfg)
        {
            if (string.IsNullOrEmpty(cfg.DisplayColumnHeaders)) return null;
            return cfg.DisplayColumnHeaders
                .Split(new[] { cfg.EffectiveDisplayDelimiter }, StringSplitOptions.None)
                .Select(h => h.Trim())
                .ToList();
        }

        private static void OrderWarningsFirst(LinkTipContent tip, List<string>? headers)
        {
            var ordered = tip.Lines.Where(l => l.IsWarning).Concat(tip.Lines.Where(l => !l.IsWarning)).ToList();
            tip.Lines.Clear();
            tip.Lines.AddRange(ordered);

            // 用户写的表头比实际列少时补齐，免得表格渲染少一列
            if (headers != null && ordered.Count > 0)
            {
                int actual = ordered.Max(l => l.Cells.Count);
                while (headers.Count < actual) headers.Add("列" + headers.Count);
            }
        }

        private static string DisplayFileName(string targetFile, Dictionary<string, string>? fileRemarks)
        {
            string name = Path.GetFileName(targetFile);
            if (fileRemarks != null && fileRemarks.TryGetValue(targetFile, out var remark) && !string.IsNullOrEmpty(remark))
                return $"{remark} ({name})";
            return name;
        }
    }
}
