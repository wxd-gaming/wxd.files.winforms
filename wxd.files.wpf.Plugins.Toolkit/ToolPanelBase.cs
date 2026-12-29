using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 工具箱页签公共骨架（对齐 WinForms ToolPanelBase）：
    /// 顶部工具条（可横滚/换行）+ 底部状态栏；子类先放内容控件，再 FinishChrome 贴边。
    /// </summary>
    internal abstract class ToolPanelBase : UserControl
    {
        private readonly List<Button> _buttons = new();
        private readonly DockPanel _root = new() { LastChildFill = true };

        protected readonly ScrollViewer TopScroll;
        protected readonly ToolbarPanel Top;
        protected readonly TextBlock StatusText;
        protected readonly Border StatusHost;

        protected ToolPanelBase()
        {
            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Stretch;
            ToolUi.ApplyPanelBackdrop(this);

            Top = new ToolbarPanel { WrapContents = false, AutoScroll = true };
            TopScroll = new ScrollViewer
            {
                Content = Top,
                Height = 46,
                Padding = new Thickness(ToolUi.Edge, 9, 0, 0),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false,
                Focusable = false
            };
            TopScroll.SetResourceReference(Control.BackgroundProperty, "Tk.Chrome");
            DockPanel.SetDock(TopScroll, Dock.Top);

            StatusHost = new Border { Height = 26, Background = Brushes.Transparent };
            StatusText = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(ToolUi.Edge, 0, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            StatusText.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            StatusText.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            StatusHost.Child = StatusText;
            DockPanel.SetDock(StatusHost, Dock.Bottom);

            _root.Children.Add(TopScroll);
            _root.Children.Add(StatusHost);
            Content = _root;

            Loaded += (_, _) =>
            {
                Theme.Changed -= OnThemeChanged;
                Theme.Changed += OnThemeChanged;
                AppBackground.Changed -= OnBackdropChanged;
                AppBackground.Changed += OnBackdropChanged;
                OnThemeChanged();
            };
            Unloaded += (_, _) =>
            {
                Theme.Changed -= OnThemeChanged;
                AppBackground.Changed -= OnBackdropChanged;
            };
        }

        /// <summary>按 Top → 内容 → Bottom 的贴边顺序挂载内容区。</summary>
        protected void FinishChrome(UIElement content)
        {
            _root.Children.Add(content);
        }

        protected Button AddButton(string text, RoutedEventHandler onClick, bool primary = false)
        {
            var button = ToolUi.MakeButton(text, primary);
            button.Click += onClick;
            _buttons.Add(button);
            Top.Children.Add(button);
            return button;
        }

        protected ToolField AddField(string placeholder, double width)
        {
            var field = ToolUi.MakeField(placeholder, width);
            Top.Children.Add(field);
            return field;
        }

        protected CheckBox AddCheckBox(string text)
        {
            var box = ToolUi.MakeCheckBox(text, top: 0);
            Top.Children.Add(box);
            return box;
        }

        protected void SetStatus(string text, bool error = false)
        {
            StatusText.Text = text;
            ToolUi.SetErrorText(StatusText, error);
        }

        protected static TextBox MakeEditor(bool readOnly = false) => ToolUi.MakeEditor(readOnly);

        protected static Border Bordered(UIElement content, Thickness? margin = null)
            => ToolUi.Bordered(content, margin);

        protected void CopyToClipboard(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                SetStatus("没有可复制的内容", error: true);
                return;
            }
            try
            {
                Clipboard.SetText(text);
                SetStatus($"已复制到剪贴板（{text.Length} 字符）");
            }
            catch (Exception ex)
            {
                SetStatus("复制失败：" + ex.Message, error: true);
            }
        }

        protected virtual void OnThemeChangedCore() { }

        private void OnBackdropChanged() => ToolUi.ApplyPanelBackdrop(this);

        private void OnThemeChanged()
        {
            ToolUi.ApplyPanelBackdrop(this);
            foreach (var b in _buttons)
            {
                string text = b.Content as string ?? "";
                b.Width = ToolUi.FitWidth(text);
                b.Height = ToolUi.RowH;
            }
            OnThemeChangedCore();
        }
    }
}
