using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>导出库 / 表：选表（全部或部分）、选内容（结构 / 数据 / 结构+数据）、选格式与输出位置。</summary>
    internal sealed class DbDumpDialog : Window
    {
        private static readonly string[] FormatLabels = { "SQL", "CSV", "JSON", "Excel" };

        private readonly string _database;
        private readonly List<CheckBox> _checks = new();
        private readonly TextBlock _lblCount = new();
        private readonly RadioButton _rbStructure;
        private readonly RadioButton _rbData;
        private readonly RadioButton _rbBoth;
        private readonly ComboBox _format;
        private readonly ToolField _path;
        private readonly TextBlock _lblHint = new();
        private readonly TextBlock _lblStatus = new();
        private bool _autoPath = true;
        private bool _suppressPath;

        public DbDumpRequest Request { get; } = new();

        public DbDumpDialog(string database, IReadOnlyList<DbDumpTable> tables, DbDumpContent content, string title)
        {
            _database = database;

            Title = title;
            Width = 520;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(StyleProperty, "TkWindow");
            AppBackground.AttachWindow(this);

            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var target = ToolUi.MakeLabel($"库 {database}（{tables.Count} 个表/视图）", margin: new Thickness(0));
            AddRow(grid, "对象", target);

            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var headText = ToolUi.MakeLabel("要导出的表", muted: true, margin: new Thickness(0));
            headText.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(headText, 0);
            head.Children.Add(headText);
            var headButtons = new StackPanel { Orientation = Orientation.Horizontal };
            var btnAll = ToolUi.MakeFlatButton("全选", new Thickness(0, 0, 6, 0));
            btnAll.Click += (_, _) => SetAll(true);
            var btnNone = ToolUi.MakeFlatButton("取消全选", new Thickness(0));
            btnNone.Click += (_, _) => SetAll(false);
            headButtons.Children.Add(btnAll);
            headButtons.Children.Add(btnNone);
            Grid.SetColumn(headButtons, 1);
            head.Children.Add(headButtons);
            AddRow(grid, "表", head);

            var list = new StackPanel();
            if (tables.Count == 0)
                list.Children.Add(ToolUi.MakeHint("这个库没有表或视图", new Thickness(0, 4, 0, 4)));
            foreach (DbDumpTable table in tables)
            {
                var check = ToolUi.MakeCheckBox(table.IsView ? table.Name + "（视图）" : table.Name);
                check.Tag = table;
                check.IsChecked = true;
                check.Checked += (_, _) => UpdateCount();
                check.Unchecked += (_, _) => UpdateCount();
                _checks.Add(check);
                list.Children.Add(check);
            }
            var scroll = new ScrollViewer
            {
                Content = list,
                MaxHeight = 190,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            AddRow(grid, "", ToolUi.Bordered(scroll, new Thickness(0)));

            var contentBar = new StackPanel { Orientation = Orientation.Horizontal };
            _rbStructure = ToolUi.MakeRadio("仅结构");
            _rbData = ToolUi.MakeRadio("仅数据");
            _rbBoth = ToolUi.MakeRadio("结构 + 数据");
            AutomationProperties.SetAutomationId(_rbStructure, "dbDumpStructure");
            AutomationProperties.SetAutomationId(_rbData, "dbDumpData");
            AutomationProperties.SetAutomationId(_rbBoth, "dbDumpBoth");
            contentBar.Children.Add(_rbStructure);
            contentBar.Children.Add(_rbData);
            contentBar.Children.Add(_rbBoth);
            AddRow(grid, "内容", contentBar);

            _format = ToolUi.MakeCombo(double.NaN, new Thickness(0), FormatLabels);
            _format.SelectedIndex = 0;
            AutomationProperties.SetAutomationId(_format, "dbDumpFormat");
            _format.SelectionChanged += (_, _) => ApplyFormatRules();
            AddRow(grid, "格式", _format);

            var pathRow = new Grid();
            pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _path = ToolUi.MakeField("导出位置", double.NaN, new Thickness(0, 0, 6, 0));
            AutomationProperties.SetAutomationId(_path.Edit, "dbDumpPath");
            _path.Edit.TextChanged += (_, _) =>
            {
                if (!_suppressPath) _autoPath = false;
                ClearStatus();
            };
            Grid.SetColumn(_path, 0);
            pathRow.Children.Add(_path);
            var browse = ToolUi.MakeButton("浏览…", margin: new Thickness(0));
            AutomationProperties.SetAutomationId(browse, "dbDumpBrowse");
            browse.Click += (_, _) => Browse();
            Grid.SetColumn(browse, 1);
            pathRow.Children.Add(browse);
            AddRow(grid, "输出", pathRow);

            root.Children.Add(grid);

            _lblCount.Margin = new Thickness(0, 6, 0, 0);
            _lblCount.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblCount.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblCount.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            root.Children.Add(_lblCount);

            _lblHint.Margin = new Thickness(0, 4, 0, 0);
            _lblHint.TextWrapping = TextWrapping.Wrap;
            _lblHint.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblHint.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblHint.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            root.Children.Add(_lblHint);

            _lblStatus.Margin = new Thickness(0, 8, 0, 0);
            _lblStatus.TextWrapping = TextWrapping.Wrap;
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblStatus.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblStatus.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            root.Children.Add(_lblStatus);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var cancel = DialogUi.Btn("取消");
            cancel.MinWidth = 76;
            cancel.Margin = new Thickness(0, 0, 8, 0);
            cancel.IsCancel = true;
            AutomationProperties.SetAutomationId(cancel, "dbDumpCancel");
            cancel.Click += (_, _) => Close();
            buttons.Children.Add(cancel);
            var ok = DialogUi.Btn("导出", primary: true);
            ok.MinWidth = 88;
            ok.IsDefault = true;
            AutomationProperties.SetAutomationId(ok, "dbDumpOk");
            ok.Click += (_, _) => OnOkClick();
            buttons.Children.Add(ok);
            root.Children.Add(buttons);

            Content = root;

            switch (content)
            {
                case DbDumpContent.Structure:
                    _rbStructure.IsChecked = true;
                    break;
                case DbDumpContent.Data:
                    _rbData.IsChecked = true;
                    break;
                default:
                    _rbBoth.IsChecked = true;
                    break;
            }
            ApplyFormatRules();
            UpdateCount();
        }

        private void AddRow(Grid grid, string label, FrameworkElement control)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (label.Length > 0)
            {
                var text = ToolUi.MakeLabel(label, muted: true, margin: new Thickness(0, 0, 8, 0));
                text.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetRow(text, row);
                Grid.SetColumn(text, 0);
                grid.Children.Add(text);
            }
            control.Margin = new Thickness(0, 3, 0, 3);
            Grid.SetRow(control, row);
            Grid.SetColumn(control, 1);
            grid.Children.Add(control);
        }

        private DbDumpFormat CurrentFormat()
            => (DbDumpFormat)Math.Clamp(_format.SelectedIndex, 0, FormatLabels.Length - 1);

        private DbDumpContent CurrentContent()
        {
            if (_rbStructure.IsChecked == true) return DbDumpContent.Structure;
            if (_rbData.IsChecked == true) return DbDumpContent.Data;
            return DbDumpContent.StructureAndData;
        }

        private void ApplyFormatRules()
        {
            DbDumpFormat format = CurrentFormat();
            bool sql = format == DbDumpFormat.Sql;
            _rbBoth.IsEnabled = sql;
            if (!sql && _rbBoth.IsChecked == true) _rbData.IsChecked = true;
            _lblHint.Text = sql
                ? "SQL 导出为单个文件：结构取 SHOW CREATE，数据为批量 INSERT（视图只导结构），可直接导入还原。"
                : $"每张表导出一个 {DbDump.LabelOf(format)} 文件（{_database}_表名.{DbDump.ExtensionOf(format)}）；" +
                  "「仅结构」导出字段清单，CSV 带 BOM，Excel 双击不乱码。";
            if (_autoPath) SetPath(DefaultTarget(format));
        }

        private string DefaultTarget(DbDumpFormat format)
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            if (desktop.Length == 0) desktop = AppContext.BaseDirectory;
            return format == DbDumpFormat.Sql
                ? Path.Combine(desktop, _database + ".sql")
                : Path.Combine(desktop, _database + "_" + DbDump.ExtensionOf(format));
        }

        private void SetPath(string text)
        {
            _suppressPath = true;
            _path.Edit.Text = text;
            _suppressPath = false;
        }

        private void SetAll(bool check)
        {
            foreach (CheckBox box in _checks) box.IsChecked = check;
            UpdateCount();
        }

        private void UpdateCount()
        {
            int picked = _checks.Count(c => c.IsChecked == true);
            _lblCount.Text = $"已选 {picked} / 共 {_checks.Count}";
        }

        private void Browse()
        {
            DbDumpFormat format = CurrentFormat();
            if (format == DbDumpFormat.Sql)
            {
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "导出 SQL 文件",
                    Filter = "SQL 文件 (*.sql)|*.sql|所有文件 (*.*)|*.*",
                    DefaultExt = "sql",
                    AddExtension = true,
                    FileName = Path.GetFileName(_path.Edit.Text ?? "")
                };
                if (dialog.ShowDialog(this) == true)
                {
                    _autoPath = false;
                    SetPath(dialog.FileName);
                }
                return;
            }

            var folder = new Microsoft.Win32.OpenFolderDialog { Title = "选择导出文件夹" };
            string current = (_path.Edit.Text ?? "").Trim();
            if (current.Length > 0 && Directory.Exists(current)) folder.InitialDirectory = current;
            if (folder.ShowDialog(this) == true)
            {
                _autoPath = false;
                SetPath(folder.FolderName);
            }
        }

        private void ClearStatus()
        {
            _lblStatus.Text = "";
            ToolUi.SetErrorText(_lblStatus, error: false);
        }

        private void SetError(string text)
        {
            _lblStatus.Text = text;
            ToolUi.SetErrorText(_lblStatus, error: true);
        }

        private void OnOkClick()
        {
            var picked = _checks.Where(c => c.IsChecked == true).ToList();
            if (picked.Count == 0)
            {
                SetError("请至少选择一张表");
                return;
            }
            string target = (_path.Edit.Text ?? "").Trim();
            if (target.Length == 0)
            {
                SetError("请填写导出位置");
                _path.Edit.Focus();
                return;
            }
            DbDumpFormat format = CurrentFormat();
            if (format != DbDumpFormat.Sql && File.Exists(target))
            {
                SetError("CSV / JSON / Excel 需要填写文件夹路径");
                return;
            }

            Request.Database = _database;
            Request.Tables.Clear();
            foreach (CheckBox box in picked)
                Request.Tables.Add((DbDumpTable)box.Tag);
            Request.Content = CurrentContent();
            Request.Format = format;
            Request.Target = target;
            DialogResult = true;
        }
    }
}
