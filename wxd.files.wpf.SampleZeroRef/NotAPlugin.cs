namespace ZeroRefSample;

/// <summary>
/// 既没实现 IPlugin、也不满足零引用约定的类型：没有 <c>Initialize(object host)</c>。
/// 宿主扫到它时必须拒绝加载并给出诊断，而不是崩在启动流程里。
/// </summary>
public sealed class NotAPlugin
{
    public void Run(string id)
    {
        // 签名也不对：零引用约定要求 Run(string id, string? directory, string[] selected)
    }
}
