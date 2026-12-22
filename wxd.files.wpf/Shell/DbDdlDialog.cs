using System;
using System.Windows;
using System.Windows.Controls;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>SQL 预览/确认对话框：只读等宽 SQL + 复制；Confirm 模式带主按钮，note 可替换底部提示（DDL/DML 通用）。</summary>
    internal sealed class DbDdlDialog : Window
    {
        private readonly TextBox _editor;
        private readonly TextBlock _lblStatus;
        private readonly Button _btnCopy;
        private readonly Button _btnPrimary;
        private readonly Button _btnCancel;
        private bool _confirmed;

        private DbDdlDialog(string title, string ddl, string? confirmText, string? note, string? copyLabel = null)
        {
            Title = title;
            Width = 780;
            Height = 540;
            MinWidth = 520;
            MinHeight = 360;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            SetResourceReference(StyleProperty, "TkWindow");
            AppBackground.AttachWindow(this);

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
                Text = note ?? (confirmText != null
                    ? "确认后将执行以上 DDL；MySQL DDL 不可回滚。"
                    : "只读预览，可复制后到 SQL 查询页签修改执行。"),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 12, 0)
            };
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblStatus.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblStatus.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            Grid.SetColumn(_lblStatus, 0);
            barGrid.Children.Add(_lblStatus);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            _btnCopy = DialogUi.Btn(copyLabel ?? (note != null ? "复制 SQL" : "复制 DDL"));
            _btnCopy.MinWidth = 88;
            _btnCopy.Margin = new Thickness(0, 0, 8, 0);
            System.Windows.Automation.AutomationProperties.SetAutomationId(_btnCopy, "dbDdlCopy");
            _btnCopy.Click += (_, _) => CopyDdl();
            buttons.Children.Add(_btnCopy);

            if (confirmText != null)
            {
                _btnCancel = DialogUi.Btn("取消");
                _btnCancel.MinWidth = 76;
                _btnCancel.Margin = new Thickness(0, 0, 8, 0);
                _btnCancel.IsCancel = true;
                _btnCancel.Click += (_, _) => Close();
                buttons.Children.Add(_btnCancel);

                _btnPrimary = DialogUi.Btn(confirmText, primary: true);
                _btnPrimary.MinWidth = Math.Max(84, DialogUi.FitWidth(confirmText));
                _btnPrimary.IsDefault = true;
                System.Windows.Automation.AutomationProperties.SetAutomationId(_btnPrimary, "dbDdlConfirm");
                _btnPrimary.Click += (_, _) => { _confirmed = true; DialogResult = true; };
                buttons.Children.Add(_btnPrimary);
            }
            else
            {
                _btnCancel = DialogUi.Btn("关闭", primary: true);
                _btnCancel.MinWidth = 76;
                _btnCancel.IsDefault = true;
                _btnCancel.IsCancel = true;
                _btnCancel.Click += (_, _) => Close();
                buttons.Children.Add(_btnCancel);
                _btnPrimary = _btnCancel;
            }
            Grid.SetColumn(buttons, 1);
            barGrid.Children.Add(buttons);
            bar.Child = barGrid;
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);

            // DDL 只读区域
            _editor = ToolUi.MakeEditor(readOnly: true);
            // 预览要能一眼看完整条语句，长行折行比横向滚动好用
            _editor.TextWrapping = TextWrapping.Wrap;
            _editor.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _editor.Text = (ddl ?? "").Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
            _editor.CaretIndex = 0;
            _editor.SelectionLength = 0;
            _editor.ScrollToHome();
            System.Windows.Automation.AutomationProperties.SetAutomationId(_editor, "dbDdlEditor");
            var host = new Border
            {
                Margin = new Thickness(12),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Child = _editor
            };
            host.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            host.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            root.Children.Add(host);

            Content = root;
            Loaded += (_, _) =>
            {
                try { _editor.Focus(); } catch { }
            };
        }

        private void CopyDdl()
        {
            try
            {
                Clipboard.SetText(_editor.Text ?? "");
                _lblStatus.Text = "已复制到剪贴板";
                _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.SuccessFg");
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "复制失败：" + ex.Message;
                _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.DangerFg");
            }
        }

        public static void ShowDdl(Window? owner, string title, string ddl)
        {
            var dlg = new DbDdlDialog(title, ddl, null, null);
            if (owner != null)
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            dlg.ShowDialog();
        }

        /// <summary>只读文本预览（单元格完整内容等）：标题 + 文本 + 复制按钮，不带确认动作。</summary>
        public static void ShowText(Window? owner, string title, string text, string copyLabel = "复制",
            string? note = null)
        {
            var dlg = new DbDdlDialog(title, text, null, note ?? "只读预览，可复制。", copyLabel);
            if (owner != null)
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            dlg.ShowDialog();
        }

        public static bool Confirm(Window? owner, string title, string ddl, string confirmText = "执行修改",
            string? note = null)
        {
            var dlg = new DbDdlDialog(title, ddl, confirmText, note);
            if (owner != null)
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            return dlg.ShowDialog() == true && dlg._confirmed;
        }
    }
}
