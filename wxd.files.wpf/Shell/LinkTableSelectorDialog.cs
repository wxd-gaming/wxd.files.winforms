using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace wxd.files.wpf
{
    /// <summary>关联表选择对话框（对齐 WinForms LinkTableSelectorDialog）— 已加载文件列表 + 关键字筛选，双击/确定选中。</summary>
    public sealed class LinkTableSelectorDialog : Window
    {
        private readonly List<(string display, string fullPath)> _fileEntries;
        private readonly ListBox _lst = new();
        private readonly TextBox _filter;

        public string SelectedFilePath { get; private set; } = "";

        public LinkTableSelectorDialog(List<(string display, string fullPath)> fileEntries)
        {
            _fileEntries = fileEntries;
            Title = "选择关联表";
            Width = 500; Height = 400;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResize;
            ShowInTaskbar = false;
            SetResourceReference(StyleProperty, "TkWindow");

            var (filterHost, filterEdit) = DialogUi.Field("输入关键字筛选文件...");
            _filter = filterEdit;
            _filter.TextChanged += (_, _) => PopulateList(_filter.Text.Trim());
            var top = DialogUi.ChromeBar(filterHost, top: true);

            _lst.SetResourceReference(StyleProperty, "TkList");
            _lst.BorderThickness = new Thickness(0);
            _lst.SelectionMode = SelectionMode.Single;
            _lst.MouseDoubleClick += (_, _) => AcceptSelection();

            var bar = new DockPanel();
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            var btnClear = DialogUi.Btn("清除");
            btnClear.IsCancel = true;
            btnClear.Click += (_, _) => { SelectedFilePath = ""; DialogResult = false; };
            var btnOk = DialogUi.Btn("确定", primary: true);
            btnOk.IsDefault = true;
            btnOk.Margin = new Thickness(8, 0, 0, 0);
            btnOk.Click += (_, _) => AcceptSelection();
            right.Children.Add(btnClear);
            right.Children.Add(btnOk);
            DockPanel.SetDock(right, Dock.Right);
            bar.Children.Add(right);
            var bottom = DialogUi.ChromeBar(bar, top: false);

            var root = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(top);
            root.Children.Add(bottom);
            root.Children.Add(_lst);
            Content = root;

            PopulateList("");
            Loaded += (_, _) => _filter.Focus();
        }

        private void PopulateList(string filter)
        {
            _lst.Items.Clear();
            var query = string.IsNullOrEmpty(filter)
                ? _fileEntries
                : _fileEntries.Where(f => f.display.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
            foreach (var entry in query.OrderBy(f => f.display))
            {
                _lst.Items.Add(new ListBoxItem
                {
                    Content = entry.display,
                    Tag = entry.fullPath,
                    ToolTip = entry.fullPath
                });
            }
        }

        private void AcceptSelection()
        {
            if (_lst.SelectedItem is not ListBoxItem item) return;
            SelectedFilePath = item.Tag as string ?? "";
            DialogResult = true;
        }
    }
}