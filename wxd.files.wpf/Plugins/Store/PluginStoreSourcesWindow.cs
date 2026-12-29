using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using wxd.files.winforms;
using wxd.files.wpf.Plugins;
using wxd.files.wpf.Plugins.Store;

namespace wxd.files.wpf;

/// <summary>
/// 仓库源设置：每行一个源（release / release:镜像 / local / plugins.json 的地址），按顺序尝试，第一个能拉到索引的胜出。
/// 口径同主程序的双镜像——整包地址与校验值始终取自命中的那个源。
/// </summary>
internal sealed class PluginStoreSourcesWindow : Window
{
    private readonly TextBox _editor;
    private readonly CheckBox _checkOnStartup;

    public PluginStoreSourcesWindow()
    {
        Title = "仓库设置";
        Width = 680;
        Height = 420;
        MinWidth = 520;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(StyleProperty, "TkWindow");

        var root = new DockPanel { LastChildFill = true };

        var top = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(12, 10, 12, 10) };
        top.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
        top.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
        DockPanel.SetDock(top, Dock.Top);
        var hint = new TextBlock
        {
            Text = "每行一个仓库源，按顺序尝试，第一个能拉到索引的胜出；整包 plugins.zip 与索引始终同源。\n" +
                   "可填：release（Gitee + GitHub 的 Release 附件）、release:gitee、release:github、local（随主程序附带的那份），\n" +
                   "也可以直接写 plugins.json 的 http(s) 地址或本地路径。留空则用默认顺序。",
            TextWrapping = TextWrapping.Wrap,
        };
        hint.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
        hint.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
        top.Child = hint;
        root.Children.Add(top);

        var bar = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 8, 12, 8) };
        bar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
        bar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
        DockPanel.SetDock(bar, Dock.Bottom);
        var barGrid = new Grid();
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _checkOnStartup = ToolUi.MakeCheckBox("启动时检查插件更新（跨天一次）");
        _checkOnStartup.IsChecked = PluginStoreService.Instance.Config.CheckOnStartup;
        _checkOnStartup.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_checkOnStartup, 0);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var btnDefault = ToolUi.MakeButton("恢复默认", margin: new Thickness(0, 0, 6, 0));
        var btnCancel = ToolUi.MakeButton("取消", margin: new Thickness(0, 0, 6, 0));
        var btnSave = ToolUi.MakeButton("保存", primary: true, margin: new Thickness(0));
        btnDefault.Click += (_, _) => FillDefault();
        btnCancel.Click += (_, _) => Close();
        btnSave.Click += (_, _) => Save();
        buttons.Children.Add(btnDefault);
        buttons.Children.Add(btnCancel);
        buttons.Children.Add(btnSave);
        Grid.SetColumn(buttons, 1);

        barGrid.Children.Add(_checkOnStartup);
        barGrid.Children.Add(buttons);
        bar.Child = barGrid;
        root.Children.Add(bar);

        var body = new Border { Margin = new Thickness(12, 10, 12, 10) };
        _editor = ToolUi.MakeEditor();
        _editor.Text = string.Join(Environment.NewLine, PluginStoreService.Instance.EffectiveSources);
        body.Child = ToolUi.Bordered(_editor);
        root.Children.Add(body);

        Content = root;
        AppBackground.AttachWindow(this);
    }

    private void FillDefault()
        => _editor.Text = string.Join(Environment.NewLine, PluginStoreService.DefaultSources);

    private void Save()
    {
        var lines = _editor.Text
            .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0);

        PluginStoreService.Instance.SetSources(lines);
        PluginStoreService.Instance.SetCheckOnStartup(_checkOnStartup.IsChecked == true);
        Close();
    }
}
