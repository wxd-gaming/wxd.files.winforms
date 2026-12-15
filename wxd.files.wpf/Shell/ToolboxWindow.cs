using System;
using System.Windows;
using System.Windows.Controls;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 工具集窗口（对齐 WinForms ToolboxForm）：JSON / YAML / 时间戳 / 编码 / HTTP / Cron 六个页签。
    /// 页签尺寸与自绘外观对齐 WinForms（固定 160 宽，高度随字体缩放）；窗口大小/位置/页签均不持久化。
    /// </summary>
    public sealed class ToolboxWindow : Window
    {
        private readonly TabControl _tabs = new();
        private readonly JsonToolPanel _json = new();
        private TabItem? _jsonTab;

        public ToolboxWindow()
        {
            Title = "工具箱";
            Width = 1320;
            Height = 820;
            MinWidth = 1000;
            MinHeight = 620;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            SetResourceReference(StyleProperty, "TkWindow");

            _tabs.SetResourceReference(FrameworkElement.StyleProperty, "TkToolTabs");
            _tabs.SetResourceReference(Control.BackgroundProperty, "Tk.Window");

            _json.CaptionChanged += (_, _) => UpdateJsonCaption();
            _jsonTab = AddTab("JSON", _json);
            AddTab("YAML", new YamlToolPanel());
            AddTab("时间戳", new TimeToolPanel());
            AddTab("编码", new EncodingToolPanel());
            AddTab("HTTP", new HttpToolPanel());
            AddTab("Cron", new CronToolPanel());

            _tabs.SelectedIndex = 0;
            Content = _tabs;
            AppBackground.AttachWindow(this);

            Loaded += (_, _) => ApplyTabSizes();
            Theme.Changed += OnThemeChanged;
            Closed += (_, _) => Theme.Changed -= OnThemeChanged;
            Closing += (_, e) =>
            {
                if (!_json.ConfirmClose()) e.Cancel = true;
            };
            ApplyTabSizes();
        }

        private TabItem AddTab(string text, object content)
        {
            var tab = new TabItem
            {
                Header = text,
                Content = content,
                Width = 160,
                Height = Theme.P.ButtonHeight + 8
            };
            tab.SetResourceReference(FrameworkElement.StyleProperty, "TkToolTabItem");
            _tabs.Items.Add(tab);
            return tab;
        }

        private void UpdateJsonCaption()
        {
            if (_jsonTab != null) _jsonTab.Header = _json.TabCaption;
        }

        private void OnThemeChanged()
        {
            ApplyTabSizes();
        }

        private void ApplyTabSizes()
        {
            double h = Theme.P.ButtonHeight + 8;
            foreach (var item in _tabs.Items)
                if (item is TabItem tab)
                {
                    tab.Width = 160;
                    tab.Height = h;
                }
            UpdateJsonCaption();
        }
    }
}
