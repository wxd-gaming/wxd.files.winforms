namespace wxd.files.winforms
{
    // 链接进来的逻辑层里有几个类型原本定义在 WinForms 工程被排除的文件里
    // （NaturalStringComparer 用了 WinForms 的 SortOrder，FileDataCache 用了
    // ColumnLinkChecker.cs 里的 LinkLookupEntry）。这里补上等价定义，
    // 让同一份逻辑源码在 WPF 工程里不用改 using 就能编译。

    /// <summary>排序方向。原 WinForms 版直接复用 System.Windows.Forms.SortOrder，这里换成自带枚举。</summary>
    public enum SortOrder
    {
        None = 0,
        Ascending = 1,
        Descending = 2
    }
}
