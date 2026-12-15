using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>同名冲突询问框（对齐 WinForms ConflictDialog）：覆盖 / 跳过 / 重命名 / 取消，可对全部同类冲突应用。</summary>
    public sealed class ConflictDialog : Window
    {
        private readonly ConflictInfo _info;
        private readonly CheckBox _chkApplyAll = new();
        private ConflictAnswer _answer = new(ConflictDecision.Cancel);

        /// <summary>用户的选择；关闭窗口视为取消。</summary>
        public ConflictAnswer Answer => _answer;

        private ConflictDialog(ConflictInfo info)
        {
            _info = info;
            Title = "文件已存在";
            Width = 616;
            Height = 369;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            SetResourceReference(StyleProperty, "TkWindow");
            BuildUi();
        }

        /// <summary>在 UI 线程弹框；没有 owner 时居中屏幕。</summary>
        public static ConflictAnswer Ask(Window? owner, ConflictInfo info)
        {
            var dialog = new ConflictDialog(info);
            if (owner != null) dialog.Owner = owner;
            dialog.ShowDialog();
            return dialog.Answer;
        }

        private void BuildUi()
        {
            var root = new DockPanel();
            var body = new Grid { Margin = new Thickness(12, 6, 12, 4) };
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var title = new TextBlock
            {
                Text = _info.IsDirectory ? "目标位置已存在同名文件夹，继续合并吗？" : "目标位置已存在同名文件",
                Height = 30,
                VerticalAlignment = VerticalAlignment.Center,
                FontWeight = FontWeights.Bold
            };
            title.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            title.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeTitle");
            title.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            Grid.SetRow(title, 0);
            body.Children.Add(title);

            var grid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int r = 0; r < 5; r++)
                grid.RowDefinitions.Add(new RowDefinition { Height = r < 4 ? new GridLength(30) : GridLength.Auto });

            AddRow(grid, 0, "来源", _info.SourcePath);
            AddRow(grid, 1, "目标", _info.TargetPath);
            AddRow(grid, 2, "来源信息", Describe(_info.SourceSize, _info.SourceModifiedUtc));
            AddRow(grid, 3, "目标信息", Describe(_info.TargetSize, _info.TargetModifiedUtc));

            _chkApplyAll.Content = "对全部同类冲突应用此选择";
            _chkApplyAll.Style = (Style)FindResource("TkCheck");
            _chkApplyAll.Margin = new Thickness(0, 6, 0, 0);
            _chkApplyAll.VerticalAlignment = VerticalAlignment.Center;
            _chkApplyAll.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            Grid.SetRow(_chkApplyAll, 4);
            Grid.SetColumn(_chkApplyAll, 1);
            grid.Children.Add(_chkApplyAll);

            Grid.SetRow(grid, 1);
            body.Children.Add(grid);

            var bar = new Border
            {
                Background = (Brush)FindResource("Tk.Chrome"),
                BorderBrush = (Brush)FindResource("Tk.Border"),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(8, 6, 8, 6)
            };
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            Button Make(string text, ConflictDecision decision, bool primary)
            {
                var b = new Button
                {
                    Content = text,
                    MinWidth = 84,
                    Margin = new Thickness(8, 0, 0, 0),
                    Style = (Style)FindResource(primary ? "TkButton" : "TkGhostButton")
                };
                b.Click += (_, _) => Choose(decision);
                return b;
            }
            var btnOverwrite = Make("覆盖", ConflictDecision.Overwrite, false);
            var btnSkip = Make("跳过", ConflictDecision.Skip, false);
            var btnRename = Make("重命名", ConflictDecision.Rename, true);
            var btnCancel = Make("取消", ConflictDecision.Cancel, false);
            btnCancel.IsCancel = true;
            row.Children.Add(btnOverwrite);
            row.Children.Add(btnSkip);
            row.Children.Add(btnRename);
            row.Children.Add(btnCancel);
            bar.Child = row;

            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);
            root.Children.Add(body);
            Content = root;
        }

        private void Choose(ConflictDecision decision)
        {
            ConflictPolicy? applyAll = null;
            if (_chkApplyAll.IsChecked == true)
            {
                applyAll = decision switch
                {
                    ConflictDecision.Overwrite => ConflictPolicy.Overwrite,
                    ConflictDecision.Skip => ConflictPolicy.Skip,
                    ConflictDecision.Rename => ConflictPolicy.Rename,
                    _ => null
                };
            }

            _answer = new ConflictAnswer(decision, applyAll);
            DialogResult = decision != ConflictDecision.Cancel;
        }

        private static void AddRow(Grid grid, int row, string caption, string value)
        {
            var label = new TextBlock { Text = caption, VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            Grid.SetRow(label, row);
            Grid.SetColumn(label, 0);
            grid.Children.Add(label);

            var text = new TextBlock
            {
                Text = value,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
        }

        private static string Describe(long size, DateTime modifiedUtc)
        {
            var when = modifiedUtc == default ? "未知" : modifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            return FormatSize(size) + "  ·  " + when;
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            string[] units = { "KB", "MB", "GB", "TB" };
            double value = bytes;
            int unit = -1;
            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }
            return value.ToString("0.##") + " " + units[unit];
        }
    }
}
