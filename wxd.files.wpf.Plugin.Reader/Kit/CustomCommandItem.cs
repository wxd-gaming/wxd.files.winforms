namespace wxd.files.winforms;

/// <summary>
/// 自定义命令的数据模型（插件自带副本）。
///
/// 宿主 <c>Reused/CustomCommandItem.cs</c> 顶部有一行 <c>using System.Drawing;</c>——WPF 侧拿不到
/// System.Drawing.Common，且模型里全是字符串字段、根本没用到绘图类型。这里按同样的字段自带一份，
/// 让链接进来的 <c>CsvSettings</c>（它要序列化命令列表）能在插件里编译。
/// </summary>
public class CustomCommandItem
{
    /// <summary>命令显示名称（按钮上的文字）</summary>
    public string Name { get; set; } = "";

    /// <summary>要执行的命令（exe路径 或 cmd /c xxx）</summary>
    public string Command { get; set; } = "";

    /// <summary>命令执行的工作目录（留空则使用默认目录）</summary>
    public string WorkDir { get; set; } = "";

    /// <summary>是否显示 cmd 窗口（false=后台静默执行，true=弹出窗口可看到输出）</summary>
    public bool ShowWindow { get; set; } = false;

    /// <summary>按钮颜色（ARGB 十六进制字符串，如 "#7B1FA2"），便于分组</summary>
    public string ButtonColor { get; set; } = "#7B1FA2";

    /// <summary>所属分组名称（留空则作为独立按钮显示，填写分组名则归入分组下拉菜单）</summary>
    public string GroupName { get; set; } = "";
}
