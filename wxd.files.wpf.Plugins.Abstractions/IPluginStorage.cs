namespace wxd.files.wpf.Plugins;

/// <summary>
/// 插件专属存储。每个插件拿到一个独立目录（<c>.wxd-work/plugins/&lt;插件 Id&gt;/</c>），
/// 插件自己的配置与数据只写在这里。
/// 宿主全局设置（<c>settings.json</c>）是整文件读改写，插件绝不能往里写——
/// 否则会与宿主的写入互相覆盖。
/// </summary>
public interface IPluginStorage
{
    /// <summary>插件存储目录的绝对路径。目录不存在时由宿主创建。</summary>
    string Directory { get; }

    /// <summary>拼出插件目录下某个文件的绝对路径。文件名不允许越出插件目录。</summary>
    string Resolve(string fileName);

    /// <summary>读取 JSON 文件并反序列化。文件不存在或解析失败时返回 null，不抛异常。</summary>
    T? Load<T>(string fileName) where T : class;

    /// <summary>序列化为 JSON 并原子写入（先写临时文件再替换），避免写一半损坏。</summary>
    void Save<T>(string fileName, T value) where T : class;

    /// <summary>把防抖中的写盘操作立即落盘。宿主退出前会调用。</summary>
    void Flush();
}
