using System;
using wxd.files.wpf.Plugins;

namespace wxd.files.wpf
{
    /// <summary>
    /// 宿主服务持有者。插件入口在 <c>Initialize</c> 里绑定一次，之后迁过来的窗口代码通过它取宿主能力。
    ///
    /// 阅读器插件不导入 Toolkit 的 HostKit：那里的 Theme / AppBackground / Alert 是「按需裁剪」的适配垫片，
    /// 覆盖不到阅读器要用的 CellTint / ReadableOnCellBgs / ApplyCaption / ShowException 等成员。
    /// 这里自带一份完整的转发层，形状与宿主同名类型一致，迁过来的几千行代码一行不用改。
    /// </summary>
    internal static class Host
    {
        public static IHostServices Services { get; private set; } = null!;

        public static void Bind(IHostServices services)
            => Services = services ?? throw new ArgumentNullException(nameof(services));
    }
}
