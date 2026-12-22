using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// SQL 方言翻译对话框：选择源方言与目标方言，左侧输入 / 右侧输出实时翻译，
    /// 下方列出未能自动翻译的注意项；结果可复制、插入当前 SQL 页签或新建页签。
    /// 只做确定性方言改写，不连接数据库、不执行 SQL。
    /// </summary>
    internal sealed class DbDialectDialog : Window
    {
        private static readonly DbSqlDialect[] Dialects =
        {
            DbSqlDialect.MySql, DbSqlDialect.MariaDb, DbSqlDialect.PostgreSql,
            DbSqlDialect.SqlServer, DbSqlDialect.Oracle, DbSqlDialect.Sqlite
        };

        private readonly ComboBox _source;
        private readonly ComboBox _target;
        private readonly TextBox _input;
        private readonly TextBox _output;
        private readonly TextBox _warnings;
        private readonly TextBlock _lblStatus;
        private readonly Button _btnCopy;
        private readonly Button _btnInsert;
        private readonly Button _btnNewTab;
        private bool _suppress;

        public string ResultSql { get; private set; } = "";
        public bool ResultNewTab { get; private set; }

        private DbDialectDialog(string initialSql, DbSqlDialect initialSource, DbSqlDialect initialTarget)
        {
            Title = "SQL 方言翻译";
            Width = 980;
            Height = 700;
            MinWidth = 720;
            MinHeight = 480;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            SetResourceReference(StyleProperty, "TkWindow");
            AppBackground.AttachWindow(this);
            _suppress = true;

            var root = new DockPanel { LastChildFill = true };

            // 底部按钮条
            var bar = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(14, 8, 14, 8)
            };
            bar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            bar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _lblStatus = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 12, 0)
            };
            ApplyText(_lblStatus, "Tk.Muted");
            AutomationProperties.SetAutomationId(_lblStatus, "dbDialectStatus");
            Grid.SetColumn(_lblStatus, 0);
            barGrid.Children.Add(_lblStatus);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            var btnClose = DialogUi.Btn("关闭");
            btnClose.MinWidth = 68;
            btnClose.Margin = new Thickness(0, 0, 8, 0);
            btnClose.IsCancel = true;
            AutomationProperties.SetAutomationId(btnClose, "dbDialectClose");
            btnClose.Click += (_, _) => Close();
            buttons.Children.Add(btnClose);

            _btnCopy = DialogUi.Btn("复制结果");
            _btnCopy.MinWidth = 88;
            _btnCopy.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnCopy, "dbDialectCopy");
            _btnCopy.Click += (_, _) => CopyResult();
            buttons.Children.Add(_btnCopy);

            _btnNewTab = DialogUi.Btn("新建查询页签");
            _btnNewTab.MinWidth = 108;
            _btnNewTab.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_btnNewTab, "dbDialectNewTab");
            _btnNewTab.Click += (_, _) => Submit(newTab: true);
            buttons.Children.Add(_btnNewTab);

            _btnInsert = DialogUi.Btn("插入当前页签", primary: true);
            _btnInsert.MinWidth = 108;
            AutomationProperties.SetAutomationId(_btnInsert, "dbDialectInsert");
            _btnInsert.Click += (_, _) => Submit(newTab: false);
            buttons.Children.Add(_btnInsert);

            Grid.SetColumn(buttons, 1);
            barGrid.Children.Add(buttons);
            bar.Child = barGrid;
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);

            // 顶部：源方言 → 目标方言
            var top = new Border { Padding = new Thickness(12, 10, 12, 6) };
            var filters = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var srcLabel = ToolUi.MakeLabel("源方言", muted: true, margin: new Thickness(0, 0, 6, 0));
            srcLabel.VerticalAlignment = VerticalAlignment.Center;
            filters.Children.Add(srcLabel);

            _source = ToolUi.MakeCombo(130, new Thickness(0, 0, 8, 0), Dialects.Select(DbSqlDialectTranslator.Label));
            AutomationProperties.SetAutomationId(_source, "dbDialectSource");
            _source.SelectionChanged += (_, _) => UpdateTranslation();
            filters.Children.Add(_source);

            var swap = ToolUi.MakeButton("⇄", margin: new Thickness(0, 0, 8, 0));
            swap.Width = 36;
            swap.ToolTip = "交换源方言与目标方言";
            AutomationProperties.SetAutomationId(swap, "dbDialectSwap");
            swap.Click += (_, _) => SwapDialects();
            filters.Children.Add(swap);

            var dstLabel = ToolUi.MakeLabel("目标方言", muted: true, margin: new Thickness(0, 0, 6, 0));
            dstLabel.VerticalAlignment = VerticalAlignment.Center;
            filters.Children.Add(dstLabel);

            _target = ToolUi.MakeCombo(130, new Thickness(0, 0, 12, 0), Dialects.Select(DbSqlDialectTranslator.Label));
            AutomationProperties.SetAutomationId(_target, "dbDialectTarget");
            _target.SelectionChanged += (_, _) => UpdateTranslation();
            filters.Children.Add(_target);

            filters.Children.Add(ToolUi.MakeHint("只翻译方言，不连接数据库、不执行 SQL；未能自动识别的写法会列在下方提示中", new Thickness(0)));
            top.Child = filters;
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            // 中部：输入 / 输出 / 提示
            var center = new Grid { Margin = new Thickness(12, 0, 12, 12) };
            center.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            center.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 });
            center.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            center.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 });
            center.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            center.RowDefinitions.Add(new RowDefinition { Height = new GridLength(64) });

            var inputLabel = ToolUi.MakeLabel("源 SQL（当前选区或全文，可继续修改）", muted: true, margin: new Thickness(0, 0, 0, 4));
            Grid.SetRow(inputLabel, 0);
            center.Children.Add(inputLabel);

            _input = MakeCodeEditor(editable: true);
            AutomationProperties.SetAutomationId(_input, "dbDialectInput");
            _input.Text = (initialSql ?? "").Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
            _input.TextChanged += (_, _) => UpdateTranslation();
            var inputHost = MakeEditorHost(_input);
            Grid.SetRow(inputHost, 1);
            center.Children.Add(inputHost);

            var outputLabel = ToolUi.MakeLabel("翻译结果（可继续编辑后再插入）", muted: true, margin: new Thickness(0, 8, 0, 4));
            Grid.SetRow(outputLabel, 2);
            center.Children.Add(outputLabel);

            _output = MakeCodeEditor(editable: true);
            AutomationProperties.SetAutomationId(_output, "dbDialectOutput");
            var outputHost = MakeEditorHost(_output);
            Grid.SetRow(outputHost, 3);
            center.Children.Add(outputHost);

            var warnLabel = ToolUi.MakeLabel("提示与未翻译项", muted: true, margin: new Thickness(0, 8, 0, 4));
            Grid.SetRow(warnLabel, 4);
            center.Children.Add(warnLabel);

            _warnings = new TextBox
            {
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8, 4, 8, 4),
                FontSize = 12
            };
            _warnings.SetResourceReference(Control.BackgroundProperty, "Tk.Surface");
            _warnings.SetResourceReference(Control.ForegroundProperty, "Tk.Muted");
            _warnings.SetResourceReference(Control.FontFamilyProperty, "Tk.Font");
            AutomationProperties.SetAutomationId(_warnings, "dbDialectWarnings");
            var warnHost = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Child = _warnings
            };
            warnHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            warnHost.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            Grid.SetRow(warnHost, 5);
            center.Children.Add(warnHost);

            root.Children.Add(center);
            Content = root;

            _suppress = true;
            _source.SelectedIndex = Math.Max(0, Array.IndexOf(Dialects, initialSource));
            _target.SelectedIndex = Math.Max(0, Array.IndexOf(Dialects, initialTarget));
            _suppress = false;
            UpdateTranslation();

            Loaded += (_, _) =>
            {
                try { _input.Focus(); } catch { }
            };
        }

        private static TextBox MakeCodeEditor(bool editable)
        {
            var box = ToolUi.MakeEditor(readOnly: !editable);
            box.AcceptsReturn = true;
            box.AcceptsTab = true;
            box.TextWrapping = TextWrapping.NoWrap;
            box.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            box.FontFamily = new FontFamily("Consolas");
            box.FontSize = 12;
            return box;
        }

        private static Border MakeEditorHost(TextBox editor)
        {
            var host = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Child = editor
            };
            host.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            host.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            return host;
        }

        private static void ApplyText(TextBlock tb, string brushKey)
        {
            tb.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
        }

        public DbSqlDialect SourceDialect
        {
            get => Dialects[Math.Max(0, _source.SelectedIndex)];
            set => _source.SelectedIndex = Math.Max(0, Array.IndexOf(Dialects, value));
        }

        public DbSqlDialect TargetDialect
        {
            get => Dialects[Math.Max(0, _target.SelectedIndex)];
            set => _target.SelectedIndex = Math.Max(0, Array.IndexOf(Dialects, value));
        }

        private void SwapDialects()
        {
            int a = _source.SelectedIndex;
            int b = _target.SelectedIndex;
            _suppress = true;
            _source.SelectedIndex = b;
            _target.SelectedIndex = a;
            _suppress = false;
            UpdateTranslation();
        }

        private void UpdateTranslation()
        {
            if (_suppress) return;
            DbSqlDialect from = SourceDialect;
            DbSqlDialect to = TargetDialect;
            string input = _input.Text ?? "";
            if (input.Trim().Length == 0)
            {
                _output.Text = "";
                _warnings.Text = "";
                SetStatus("请输入要翻译的 SQL", "Tk.Muted");
                return;
            }
            if (from == to)
            {
                _output.Text = input;
                _warnings.Text = "";
                SetStatus($"{DbSqlDialectTranslator.Label(from)} → {DbSqlDialectTranslator.Label(to)}（同方言，保持原文）", "Tk.Muted");
                return;
            }
            try
            {
                var result = DbSqlDialectTranslator.Translate(input, from, to);
                _output.Text = result.Sql.Replace("\n", "\r\n");
                _warnings.Text = result.Warnings.Count == 0
                    ? "无"
                    : string.Join("\r\n", result.Warnings.Select(w => "· " + w));
                string label = $"{DbSqlDialectTranslator.Label(from)} → {DbSqlDialectTranslator.Label(to)}";
                SetStatus(result.Warnings.Count == 0
                    ? $"已翻译：{label} · 无注意项"
                    : $"已翻译：{label} · {result.Warnings.Count} 条注意项", "Tk.Muted");
            }
            catch (Exception ex)
            {
                _output.Text = "";
                _warnings.Text = "";
                SetStatus("翻译失败：" + ex.Message, "Tk.DangerFg");
            }
        }

        private void SetStatus(string text, string brushKey)
        {
            _lblStatus.Text = text;
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        }

        private void CopyResult()
        {
            string sql = _output.Text ?? "";
            if (sql.Trim().Length == 0)
            {
                SetStatus("没有可复制的翻译结果", "Tk.DangerFg");
                return;
            }
            try
            {
                Clipboard.SetText(sql);
                SetStatus("已复制翻译结果", "Tk.SuccessFg");
            }
            catch (Exception ex)
            {
                SetStatus("复制失败：" + ex.Message, "Tk.DangerFg");
            }
        }

        private void Submit(bool newTab)
        {
            string sql = (_output.Text ?? "").Trim();
            if (sql.Length == 0)
            {
                SetStatus("没有可插入的 SQL，请先输入并翻译", "Tk.DangerFg");
                return;
            }
            ResultSql = sql;
            ResultNewTab = newTab;
            DialogResult = true;
        }

        private static DbDialectDialog Create(string? sql, DbSqlDialect? source, DbSqlDialect? target)
        {
            DbSqlDialect from = source ?? DbSqlDialect.MySql;
            DbSqlDialect to = target ?? DbSqlDialectTranslator.DefaultTargetFor(from);
            return new DbDialectDialog(sql ?? "", from, to);
        }

        /// <summary>显示模态对话框；返回翻译后的 SQL 与是否新建页签，取消时返回 null。</summary>
        public static (string Sql, bool NewTab)? Show(Window? owner, string? sql,
            DbSqlDialect? source = null, DbSqlDialect? target = null)
        {
            var dlg = Create(sql, source, target);
            if (owner != null)
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            if (dlg.ShowDialog() == true && dlg.ResultSql.Length > 0)
                return (dlg.ResultSql, dlg.ResultNewTab);
            return null;
        }

        /// <summary>供离屏验收创建非模态实例。</summary>
        internal static DbDialectDialog CreateForTest(string? sql = null,
            DbSqlDialect? source = null, DbSqlDialect? target = null)
            => Create(sql, source, target);
    }
}
