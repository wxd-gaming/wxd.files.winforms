using System;
using System.Windows;

namespace wxd.files.wpf
{
    /// <summary>
    /// 单工具窗口外壳：工具箱拆成独立插件后，一个插件一个窗口，这里只负责窗口本身的通用规则
    /// （主题样式、壁纸遮罩挂载、关闭前确认）。工具面板由各插件自己创建后传进来。
    /// 宿主侧由 <see cref="Host"/> 转发到契约服务，插件不引用宿主程序集。
    /// </summary>
    internal sealed class ToolWindow : Window
    {
        /// <param name="title">窗口标题。</param>
        /// <param name="content">工具面板。</param>
        /// <param name="width">初始宽度。</param>
        /// <param name="height">初始高度。</param>
        /// <param name="minWidth">最小宽度。</param>
        /// <param name="minHeight">最小高度。</param>
        /// <param name="confirmClose">关闭前确认；返回 false 时取消关闭（例如有未保存修改）。</param>
        public ToolWindow(string title, UIElement content,
                          double width = 1100, double height = 720,
                          double minWidth = 720, double minHeight = 480,
                          Func<bool>? confirmClose = null)
        {
            Title = title;
            Width = width;
            Height = height;
            MinWidth = minWidth;
            MinHeight = minHeight;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            SetResourceReference(StyleProperty, "TkWindow");
            Content = content;

            AppBackground.AttachWindow(this);

            if (confirmClose != null)
            {
                Closing += (_, e) =>
                {
                    if (e.Cancel) return;
                    if (!confirmClose()) e.Cancel = true;
                };
            }
        }

        /// <summary>面板标题变化时由插件改窗口标题（JSON 工具显示文件名与未保存标记）。</summary>
        public void SetTitle(string title) => Title = title;
    }
}
