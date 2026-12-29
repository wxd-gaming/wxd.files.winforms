using System;
using System.Windows.Controls;
using wxd.files.winforms;

namespace wxd.files.wpf.Plugins;

/// <summary>
/// 插件调用的统一入口。宿主各容器（顶栏、窗格、托盘）都走这里，
/// 保证"插件抛异常不拖垮宿主"这条规则只有一处实现。
/// </summary>
internal static class PluginInvoker
{
    /// <summary>判断贡献是否应显示。CanShow 抛异常时按不显示处理。</summary>
    public static bool CanShow(PluginUiContribution contribution, PluginLaunchContext context)
    {
        if (contribution.CanShow == null) return true;
        try
        {
            return contribution.CanShow(context);
        }
        catch (Exception ex)
        {
            PluginLog.Write($"[{contribution.Id}] CanShow 异常：{ex.Message}");
            return false;
        }
    }

    /// <summary>执行贡献。异常记录日志并提示，不向外抛。</summary>
    public static void Launch(PluginUiContribution contribution, PluginLaunchContext context)
    {
        try
        {
            contribution.Launch(context);
        }
        catch (Exception ex)
        {
            PluginLog.Write($"[{contribution.Id}] 执行失败：{ex}");
            Toast.ShowToast($"插件「{contribution.Title}」执行失败：" + Toast.Shorten(ex.Message), ToastKind.Error, 5000);
        }
    }

    /// <summary>
    /// 生成菜单项。上下文在点击时才组装——窗格的当前目录与选中项随时会变，
    /// 注册时算好的上下文到点击时可能已经过期。
    /// </summary>
    public static MenuItem MakeMenuItem(PluginUiContribution contribution, Func<PluginLaunchContext> contextFactory)
    {
        var item = new MenuItem { Header = contribution.Title };
        if (!string.IsNullOrEmpty(contribution.Tooltip))
        {
            item.ToolTip = contribution.Tooltip;
            ToolTipService.SetInitialShowDelay(item, 300);
            ToolTipService.SetShowDuration(item, 10000);
        }
        item.Click += (_, _) => Launch(contribution, contextFactory());
        return item;
    }
}
