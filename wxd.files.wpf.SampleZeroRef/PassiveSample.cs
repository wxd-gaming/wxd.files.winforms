namespace ZeroRefSample;

/// <summary>
/// 没有注入点的零引用插件：只有 Initialize 与 Shutdown，**不需要 Run**。
/// 清单里不声明 Contributions 时宿主照样加载它——用于验证「Run 只在声明了注入点时才必需」。
/// </summary>
public sealed class PassiveSample
{
    private dynamic? _host;

    public void Initialize(object host)
    {
        _host = host;
        _host.SaveText("initialized.txt", "passive");
    }

    public void Shutdown()
    {
        if (_host == null) return;
        _host.SaveText("shutdown.txt", "passive");
    }
}
