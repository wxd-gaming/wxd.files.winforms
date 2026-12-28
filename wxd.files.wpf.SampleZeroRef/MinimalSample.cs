namespace ZeroRefSample;

/// <summary>
/// 最小零引用插件：只有 Initialize，Shutdown 也省掉。
/// 宿主退出时找不到 Shutdown 方法就什么都不做，不能因此报错。
/// </summary>
public sealed class MinimalSample
{
    private dynamic? _host;

    public void Initialize(object host)
    {
        _host = host;
        _host.SaveText("initialized.txt", "minimal");
    }
}
