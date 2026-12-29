using System;
using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace wxd.files.wpf.Plugins;

/// <summary>
/// 契约 IUiFactory 的宿主实现：转发到 internal 的 ToolUi / DialogUi。
/// 插件因此拿到与宿主完全一致的控件外观，不需要自带样式，也不允许自带样式。
/// </summary>
internal sealed class PluginUiFactory : IUiFactory
{
    public static readonly PluginUiFactory Instance = new();

    private PluginUiFactory() { }

    public int RowHeight => ToolUi.RowH;

    public Button MakeButton(string text, bool primary = false, Thickness? margin = null)
        => ToolUi.MakeButton(text, primary, margin);

    public Button MakeFlatButton(string text, Thickness? margin = null)
        => ToolUi.MakeFlatButton(text, margin);

    public IPluginField MakeField(string placeholder, double width, Thickness? margin = null, double? height = null)
        => ToolUi.MakeField(placeholder, width, margin, height);

    public CheckBox MakeCheckBox(string text, double top = 0)
        => ToolUi.MakeCheckBox(text, top);

    public RadioButton MakeRadio(string text)
        => ToolUi.MakeRadio(text);

    public ComboBox MakeCombo(double width, Thickness? margin = null, IEnumerable? items = null)
        => ToolUi.MakeCombo(width, margin, items);

    public TextBox MakeEditor(bool readOnly = false)
        => ToolUi.MakeEditor(readOnly);

    public Border Bordered(UIElement content, Thickness? margin = null)
        => ToolUi.Bordered(content, margin);

    public TextBlock MakeHint(string text, Thickness? margin = null)
        => ToolUi.MakeHint(text, margin);

    public TextBlock MakeLabel(string text, bool muted = false, bool bold = false, Thickness? margin = null)
        => ToolUi.MakeLabel(text, muted, bold, margin);

    public void SetErrorText(TextBlock target, bool error)
        => ToolUi.SetErrorText(target, error);

    public double MeasureText(string text) => DialogUi.MeasureText(text);

    public double FitWidth(string text, double minWidth = 52) => ToolUi.FitWidth(text, minWidth);

    public Style Style(string key) => ToolUi.Style(key);

    public void ApplyPanelBackdrop(Control target) => ToolUi.ApplyPanelBackdrop(target);
}
