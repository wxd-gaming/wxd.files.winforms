using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 筛选构建器（Navicat 式）：多行条件（连接方式 / 字段 / 运算符 / 值），行间 AND/OR，
    /// 实时预览生成的 WHERE 片段；确定后由调用方保存成可勾选的筛选。
    /// </summary>
    internal sealed class DbFilterDialog : Window
    {
        private sealed class ConditionRow
        {
            public DbFilterCondition Model = null!;
            public Border Host = null!;
            public ComboBox Join = null!;
            public ComboBox Field = null!;
            public ComboBox Operator = null!;
            public ToolField Value = null!;
            public ToolField Value2 = null!;
        }

        private static readonly double[] ColumnWidths = { 72, 190, 132 };

        private readonly IReadOnlyList<string> _columns;
        private readonly List<ConditionRow> _rows = new();
        private readonly StackPanel _rowsPanel = new() { Orientation = Orientation.Vertical };
        private readonly ToolField _name;
        private readonly TextBox _preview;
        private readonly TextBlock _lblStatus = new();
        private readonly Button _btnOk;

        /// <summary>确定后的筛选（新建时 Id 由调用方保留/生成）。</summary>
        public DbSavedFilter? Result { get; private set; }

        public DbFilterDialog(string database, string table, IReadOnlyList<string> columns,
            DbSavedFilter? existing, string suggestedName)
        {
            _columns = columns;

            Title = $"筛选 - {database}.{table}";
            Width = 900;
            Height = 560;
            MinWidth = 760;
            MinHeight = 420;
            ResizeMode = ResizeMode.CanResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(StyleProperty, "TkWindow");
            AppBackground.AttachWindow(this);

            var root = new DockPanel { LastChildFill = true };

            // ==================== 顶栏：名称 ====================
            var topBar = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(10, 6, 10, 6)
            };
            topBar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            topBar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var topPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            topPanel.Children.Add(ToolUi.MakeLabel("名称", muted: true, margin: new Thickness(2, 0, 8, 0)));
            _name = ToolUi.MakeField("筛选名称，例如 只看未完成", 260, new Thickness(0, 0, 12, 0));
            _name.Edit.Text = existing?.Name ?? suggestedName;
            AutomationProperties.SetAutomationId(_name.Edit, "dbFilterName");
            _name.Edit.TextChanged += (_, _) => ClearStatus();
            topPanel.Children.Add(_name);
            var topHint = ToolUi.MakeHint("保存后可在工具条的「筛选」里勾选是否生效；与手写 WHERE 条件按 AND 叠加",
                new Thickness(0));
            topHint.VerticalAlignment = VerticalAlignment.Center;
            topPanel.Children.Add(topHint);
            topBar.Child = topPanel;
            DockPanel.SetDock(topBar, Dock.Top);
            root.Children.Add(topBar);

            // ==================== 底部按钮条 ====================
            var bottom = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(14, 8, 14, 8)
            };
            bottom.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            bottom.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var bottomGrid = new Grid();
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _lblStatus.Text = "";
            _lblStatus.VerticalAlignment = VerticalAlignment.Center;
            _lblStatus.TextTrimming = TextTrimming.CharacterEllipsis;
            _lblStatus.Margin = new Thickness(0, 0, 12, 0);
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblStatus.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblStatus.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            Grid.SetColumn(_lblStatus, 0);
            bottomGrid.Children.Add(_lblStatus);

            var bottomButtons = new StackPanel { Orientation = Orientation.Horizontal };
            var btnCancel = DialogUi.Btn("取消");
            btnCancel.MinWidth = 76;
            btnCancel.Margin = new Thickness(0, 0, 8, 0);
            btnCancel.IsCancel = true;
            AutomationProperties.SetAutomationId(btnCancel, "dbFilterCancel");
            btnCancel.Click += (_, _) => Close();
            bottomButtons.Children.Add(btnCancel);

            _btnOk = DialogUi.Btn("保存", primary: true);
            _btnOk.MinWidth = 88;
            AutomationProperties.SetAutomationId(_btnOk, "dbFilterOk");
            _btnOk.Click += (_, _) => OnOkClick();
            bottomButtons.Children.Add(_btnOk);
            Grid.SetColumn(bottomButtons, 1);
            bottomGrid.Children.Add(bottomButtons);
            bottom.Child = bottomGrid;
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);

            // ==================== 条件区 ====================
            var body = new DockPanel { LastChildFill = true };

            var actionBar = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 6, 8, 6)
            };
            actionBar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            actionBar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var actionPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var btnAdd = DialogUi.Btn("添加条件");
            btnAdd.MinWidth = 84;
            btnAdd.Margin = new Thickness(0, 0, 6, 0);
            AutomationProperties.SetAutomationId(btnAdd, "dbFilterAdd");
            btnAdd.Click += (_, _) => AddCondition(new DbFilterCondition());
            actionPanel.Children.Add(btnAdd);
            var actionHint = ToolUi.MakeHint(
                "字段可选列名，也可写表达式（如 LOWER(name)）；IN 用逗号分隔多个值；值按数字/字符串自动加引号",
                new Thickness(6, 0, 0, 0));
            actionHint.VerticalAlignment = VerticalAlignment.Center;
            actionPanel.Children.Add(actionHint);
            actionBar.Child = actionPanel;
            DockPanel.SetDock(actionBar, Dock.Top);
            body.Children.Add(actionBar);

            var header = MakeHeader();
            DockPanel.SetDock(header, Dock.Top);
            body.Children.Add(header);

            var previewBox = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(10, 6, 10, 8)
            };
            previewBox.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            previewBox.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var previewPanel = new StackPanel { Orientation = Orientation.Vertical };
            previewPanel.Children.Add(ToolUi.MakeLabel("生成的 WHERE 片段", muted: true,
                margin: new Thickness(0, 0, 0, 4)));
            _preview = ToolUi.MakeEditor(readOnly: true);
            _preview.Height = 76;
            _preview.MinHeight = 40;
            AutomationProperties.SetAutomationId(_preview, "dbFilterPreview");
            previewPanel.Children.Add(ToolUi.Bordered(_preview));
            previewBox.Child = previewPanel;
            DockPanel.SetDock(previewBox, Dock.Bottom);
            body.Children.Add(previewBox);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false
            };
            scroll.SetResourceReference(BackgroundProperty, "Tk.Surface");
            scroll.Content = _rowsPanel;
            body.Children.Add(scroll);

            root.Children.Add(body);
            Content = root;

            foreach (var condition in existing?.Conditions ?? new List<DbFilterCondition>())
                AddCondition(CloneCondition(condition), rebuild: false);
            if (_rows.Count == 0) AddCondition(new DbFilterCondition(), rebuild: false);
            RebuildRows();
            UpdatePreview();

            Loaded += (_, _) => _name.Edit.Focus();
        }

        private static DbFilterCondition CloneCondition(DbFilterCondition condition) => new()
        {
            Join = condition.Join,
            Field = condition.Field,
            Operator = condition.Operator,
            Value = condition.Value,
            Value2 = condition.Value2
        };

        private Border MakeHeader()
        {
            var border = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Height = ToolUi.RowH + 6 };
            border.SetResourceReference(Border.BackgroundProperty, "Tk.Header");
            border.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            var grid = new Grid();
            foreach (double width in ColumnWidths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            string[] headers = { "连接", "字段", "运算符", "值", "值2（BETWEEN）", "" };
            for (int i = 0; i < headers.Length; i++)
            {
                var cell = new Border { BorderThickness = new Thickness(0, 0, 1, 0) };
                cell.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
                var text = new TextBlock
                {
                    Text = headers[i],
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(5, 0, 4, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                text.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
                text.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
                text.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
                cell.Child = text;
                Grid.SetColumn(cell, i);
                grid.Children.Add(cell);
            }
            border.Child = grid;
            return border;
        }

        private void AddCondition(DbFilterCondition condition, bool rebuild = true)
        {
            _rows.Add(new ConditionRow { Model = condition });
            if (rebuild) RebuildRows();
        }

        private void RemoveCondition(ConditionRow row)
        {
            _rows.Remove(row);
            if (_rows.Count == 0) _rows.Add(new ConditionRow { Model = new DbFilterCondition() });
            RebuildRows();
        }

        private void RebuildRows()
        {
            _rowsPanel.Children.Clear();
            for (int i = 0; i < _rows.Count; i++)
            {
                var row = _rows[i];
                row.Host = BuildRow(row, i);
                _rowsPanel.Children.Add(row.Host);
            }
            UpdatePreview();
        }

        private Border BuildRow(ConditionRow row, int index)
        {
            var host = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(6, 4, 6, 4) };
            host.SetResourceReference(Border.BorderBrushProperty, "Tk.GridLine");
            var grid = new Grid();
            foreach (double width in ColumnWidths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });

            row.Join = ToolUi.MakeCombo(double.NaN, new Thickness(0, 0, 6, 0), new[] { "AND", "OR" });
            row.Join.SelectedItem = DbFilterSql.NormalizeJoin(row.Model.Join);
            row.Join.IsEnabled = index > 0;
            row.Join.ToolTip = index == 0 ? "第一行没有连接方式" : "与上一行条件的连接方式";
            row.Join.SelectionChanged += (_, _) =>
            {
                row.Model.Join = DbFilterSql.NormalizeJoin(ToolUi.ComboText(row.Join));
                UpdatePreview();
            };
            Grid.SetColumn(row.Join, 0);
            grid.Children.Add(row.Join);

            row.Field = ToolUi.MakeCombo(double.NaN, new Thickness(0, 0, 6, 0), _columns);
            row.Field.IsEditable = true;
            row.Field.Text = row.Model.Field;
            row.Field.ToolTip = "列名，或表达式（如 LOWER(name)）";
            // 可编辑下拉的文本变化只发生在内部 PART_EditableTextBox 上，ComboBox 本身没有 TextChanged
            row.Field.Loaded += (_, _) =>
            {
                row.Field.ApplyTemplate();
                if (row.Field.Template?.FindName("PART_EditableTextBox", row.Field) is TextBox edit)
                {
                    edit.TextChanged += (_, _) =>
                    {
                        row.Model.Field = row.Field.Text ?? "";
                        UpdatePreview();
                    };
                }
            };
            Grid.SetColumn(row.Field, 1);
            grid.Children.Add(row.Field);

            row.Operator = ToolUi.MakeCombo(double.NaN, new Thickness(0, 0, 6, 0), DbFilterSql.Operators);
            row.Operator.SelectedItem = DbFilterSql.NormalizeOperator(row.Model.Operator);
            row.Operator.SelectionChanged += (_, _) =>
            {
                row.Model.Operator = DbFilterSql.NormalizeOperator(ToolUi.ComboText(row.Operator));
                ApplyOperatorState(row);
                UpdatePreview();
            };
            Grid.SetColumn(row.Operator, 2);
            grid.Children.Add(row.Operator);

            row.Value = ToolUi.MakeField("值", double.NaN, new Thickness(0, 0, 6, 0));
            row.Value.Edit.Text = row.Model.Value;
            row.Value.Edit.TextChanged += (_, _) =>
            {
                row.Model.Value = row.Value.Edit.Text ?? "";
                UpdatePreview();
            };
            Grid.SetColumn(row.Value, 3);
            grid.Children.Add(row.Value);

            row.Value2 = ToolUi.MakeField("值2", double.NaN, new Thickness(0, 0, 6, 0));
            row.Value2.Edit.Text = row.Model.Value2;
            row.Value2.Edit.TextChanged += (_, _) =>
            {
                row.Model.Value2 = row.Value2.Edit.Text ?? "";
                UpdatePreview();
            };
            Grid.SetColumn(row.Value2, 4);
            grid.Children.Add(row.Value2);

            var btnDelete = DialogUi.Btn("删除");
            btnDelete.MinWidth = 46;
            btnDelete.Height = ToolUi.RowH;
            btnDelete.Margin = new Thickness(0);
            btnDelete.Click += (_, _) => RemoveCondition(row);
            Grid.SetColumn(btnDelete, 5);
            grid.Children.Add(btnDelete);

            host.Child = grid;
            ApplyOperatorState(row);
            return host;
        }

        private static void ApplyOperatorState(ConditionRow row)
        {
            bool needsValue = !DbFilterSql.IsNullOperator(row.Model.Operator);
            bool range = DbFilterSql.IsRangeOperator(row.Model.Operator);
            bool list = DbFilterSql.IsListOperator(row.Model.Operator);
            row.Value.IsEnabled = needsValue;
            row.Value2.IsEnabled = range;
            row.Value.Placeholder = !needsValue
                ? "（无需填）"
                : list ? "多个值用逗号分隔" : range ? "起始值" : "值";
            row.Value2.Placeholder = "结束值";
        }

        private DbSavedFilter CurrentFilter()
        {
            var filter = new DbSavedFilter { Name = (_name.Edit.Text ?? "").Trim() };
            foreach (var row in _rows) filter.Conditions.Add(CloneCondition(row.Model));
            return filter;
        }

        private void UpdatePreview()
        {
            string sql = DbFilterSql.Build(CurrentFilter());
            _preview.Text = sql.Length == 0 ? "（没有有效条件）" : sql;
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
            var filter = CurrentFilter();
            if (filter.Name.Length == 0)
            {
                SetError("请填写筛选名称");
                _name.Edit.Focus();
                return;
            }
            if (DbFilterSql.Build(filter).Length == 0)
            {
                SetError("至少要有一行填好字段和值的条件");
                return;
            }
            Result = filter;
            DialogResult = true;
        }
    }
}
