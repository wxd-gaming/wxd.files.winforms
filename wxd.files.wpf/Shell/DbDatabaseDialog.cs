using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>新建 / 编辑数据库：名称 + 字符集 + 排序规则。MySQL 不支持改库名，编辑时名称只读。</summary>
    internal sealed class DbDatabaseDialog : Window
    {
        private static readonly Regex SafeIdentifier = new(@"^[A-Za-z0-9_]+$", RegexOptions.CultureInvariant);

        private readonly bool _edit;
        private readonly IReadOnlyList<string> _existingNames;
        private readonly IReadOnlyList<DbCharsetInfo> _charsets;
        private readonly IReadOnlyList<DbCollationInfo> _collations;
        private readonly ToolField _name;
        private readonly ComboBox _charset;
        private readonly ComboBox _collation;
        private readonly TextBlock _lblStatus = new();

        public string Name { get; private set; } = "";
        public string Charset { get; private set; } = "";
        public string Collation { get; private set; } = "";

        public DbDatabaseDialog(string? existingName, IReadOnlyList<string> existingNames,
            IReadOnlyList<DbCharsetInfo> charsets, IReadOnlyList<DbCollationInfo> collations,
            string currentCharset = "", string currentCollation = "")
        {
            _edit = !string.IsNullOrEmpty(existingName);
            _existingNames = existingNames;
            _charsets = charsets;
            _collations = collations;

            Title = _edit ? "编辑数据库 - " + existingName : "新建数据库";
            Width = 470;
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

            _name = ToolUi.MakeField("数据库名称", double.NaN, new Thickness(0));
            _name.Edit.Text = existingName ?? "";
            _name.Edit.IsReadOnly = _edit;
            AutomationProperties.SetAutomationId(_name.Edit, "dbDatabaseName");
            _name.Edit.TextChanged += (_, _) => ClearStatus();
            AddRow(grid, "名称", _name);

            _charset = ToolUi.MakeCombo(double.NaN, new Thickness(0), _charsets.Select(c => c.Name).ToList());
            AutomationProperties.SetAutomationId(_charset, "dbDatabaseCharset");
            _charset.SelectionChanged += (_, _) =>
            {
                FillCollations(ToolUi.ComboText(_charset), "");
                ClearStatus();
            };
            AddRow(grid, "字符集", _charset);

            _collation = ToolUi.MakeCombo(double.NaN, new Thickness(0));
            AutomationProperties.SetAutomationId(_collation, "dbDatabaseCollation");
            _collation.SelectionChanged += (_, _) => ClearStatus();
            AddRow(grid, "排序规则", _collation);

            root.Children.Add(grid);
            var hint = ToolUi.MakeHint(_edit
                    ? "MySQL 不支持直接改库名；字符集与排序规则只影响之后新建的表，已有表需要单独 ALTER。"
                    : "名称不能包含 . / \\ ；字符集与排序规则作为这个库的默认值。",
                new Thickness(0, 10, 0, 0));
            hint.TextWrapping = TextWrapping.Wrap;
            hint.TextTrimming = TextTrimming.None;
            root.Children.Add(hint);

            _lblStatus.Text = "";
            _lblStatus.Margin = new Thickness(0, 10, 0, 0);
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
            AutomationProperties.SetAutomationId(cancel, "dbDatabaseCancel");
            cancel.Click += (_, _) => Close();
            buttons.Children.Add(cancel);
            var ok = DialogUi.Btn(_edit ? "保存" : "创建", primary: true);
            ok.MinWidth = 88;
            ok.IsDefault = true;
            AutomationProperties.SetAutomationId(ok, "dbDatabaseOk");
            ok.Click += (_, _) => OnOkClick();
            buttons.Children.Add(ok);
            root.Children.Add(buttons);

            Content = root;

            string charset = string.IsNullOrEmpty(currentCharset) ? DefaultCharset() : currentCharset;
            _charset.SelectedItem = _charsets.Any(c => c.Name == charset) ? charset : DefaultCharset();
            FillCollations(ToolUi.ComboText(_charset), currentCollation);

            Loaded += (_, _) =>
            {
                if (_edit) _charset.Focus();
                else
                {
                    _name.Edit.Focus();
                    _name.Edit.SelectAll();
                }
            };
        }

        private static void AddRow(Grid grid, string label, FrameworkElement control)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var text = ToolUi.MakeLabel(label, muted: true, margin: new Thickness(0, 0, 8, 0));
            text.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 0);
            grid.Children.Add(text);
            control.Margin = new Thickness(0, 3, 0, 3);
            Grid.SetRow(control, row);
            Grid.SetColumn(control, 1);
            grid.Children.Add(control);
        }

        private string DefaultCharset()
        {
            string? preferred = _charsets.FirstOrDefault(c => c.Name == "utf8mb4")?.Name;
            return preferred ?? _charsets.FirstOrDefault()?.Name ?? "";
        }

        private void FillCollations(string charset, string preferred)
        {
            var names = _collations
                .Where(c => string.Equals(c.Charset, charset, StringComparison.OrdinalIgnoreCase))
                .Select(c => c.Name)
                .ToList();
            _collation.Items.Clear();
            foreach (string name in names) _collation.Items.Add(name);

            string fallback = _charsets
                .FirstOrDefault(c => string.Equals(c.Name, charset, StringComparison.OrdinalIgnoreCase))
                ?.DefaultCollation ?? "";
            string pick = !string.IsNullOrEmpty(preferred) && names.Contains(preferred) ? preferred
                : names.Contains(fallback) ? fallback
                : names.FirstOrDefault() ?? "";
            _collation.SelectedItem = pick;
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
            string name = (_name.Edit.Text ?? "").Trim();
            if (name.Length == 0)
            {
                SetError("请填写数据库名称");
                _name.Edit.Focus();
                return;
            }
            if (name.Length > 64)
            {
                SetError("数据库名最长 64 个字符");
                return;
            }
            if (name.IndexOfAny(new[] { '.', '/', '\\' }) >= 0 || name.Any(char.IsControl))
            {
                SetError("数据库名不能包含 . / \\ 或控制字符");
                return;
            }
            if (!_edit && _existingNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
            {
                SetError("已存在同名数据库");
                return;
            }

            string charset = ToolUi.ComboText(_charset);
            string collation = ToolUi.ComboText(_collation);
            if (!SafeIdentifier.IsMatch(charset) || !SafeIdentifier.IsMatch(collation))
            {
                SetError("请选择字符集与排序规则");
                return;
            }

            Name = name;
            Charset = charset;
            Collation = collation;
            DialogResult = true;
        }
    }
}
