using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace wxd.files.winforms
{
    /// <summary>独立表格查看窗体（用于关联打开，不包含左侧文件列表和目录树）</summary>
    public class CsvReaderStandaloneForm : Form
    {
        /// <summary>使用配置对象构造（推荐）</summary>
        public CsvReaderStandaloneForm(TableBrowserOptions options, LinkOpenOptions? linkOptions = null)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));

            var linkOpt = linkOptions ?? new LinkOpenOptions();
            Text = string.IsNullOrEmpty(linkOpt.DisplayName) ? Path.GetFileName(options.FilePath) : linkOpt.DisplayName;
            if (linkOpt.IsLinkedFromCell)
            {
                ClientSize = new Size(1300, 350);
                MinimumSize = new Size(300, 200);
            }
            else
            {
                ClientSize = new Size(1060, 620);
                MinimumSize = new Size(560, 350);
            }
            StartPosition = FormStartPosition.CenterScreen;
            Font = Theme.Body;
            // 标题栏统一用本程序的阅读器图标；关联表来自哪种扩展名，看标签页就够了
            Icon = WindowIcons.Reader;
            BackColor = Theme.P.Window;
            // 内容区由 TableBrowserControl 自己跟随主题，窗体边缘色和字体这里补上
            Theme.Changed += ApplyTheme;
            Disposed += (_, _) => Theme.Changed -= ApplyTheme;

            // 如果是单元格关联打开模式，隐藏工具栏和状态栏，只显示表格
            if (linkOpt.IsLinkedFromCell)
                options.ShowMinimalUI = true;

            var viewer = new TableBrowserControl(options) { Dock = DockStyle.Fill };
            viewer.SetHighlight(linkOpt.HighlightColumnIndex, linkOpt.HighlightValue, linkOpt.HighlightColumnName, linkOpt.LinkConfig);
            Controls.Add(viewer);
        }

        private void ApplyTheme()
        {
            if (IsDisposed) return;
            Font = Theme.Body;
            BackColor = Theme.P.Window;
        }

        /// <summary>旧构造函数（已废弃，委托给新构造函数）</summary>
        [Obsolete("请使用 CsvReaderStandaloneForm(TableBrowserOptions, LinkOpenOptions?) 代替")]
        public CsvReaderStandaloneForm(string filePath, int highlightColumnIndex = -1, string highlightValue = "", int frozenRows = -1, string highlightColumnName = "", int headerRowIndex = -1, bool isLinkedFromCell = false, ColumnLinkConfig? linkConfig = null, string displayName = "")
            : this(
                new TableBrowserOptions(filePath)
                {
                    RootDir = Path.GetDirectoryName(filePath) ?? "",
                    FrozenRows = frozenRows,
                    HeaderRowIndex = headerRowIndex,
                },
                new LinkOpenOptions
                {
                    HighlightColumnIndex = highlightColumnIndex,
                    HighlightValue = highlightValue,
                    HighlightColumnName = highlightColumnName,
                    LinkConfig = linkConfig,
                    DisplayName = displayName,
                    IsLinkedFromCell = isLinkedFromCell,
                })
        { }
    }
}
