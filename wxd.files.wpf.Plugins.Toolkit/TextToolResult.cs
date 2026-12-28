namespace wxd.files.winforms
{
    /// <summary>
    /// 文本转换结果：成功时 Text 有值，失败时 Error 是给状态栏的中文提示。
    /// 原先定义在 EncodingToolEngine.cs 里，编码与 YAML 两个工具都要用，抽到共享工具包。
    /// </summary>
    internal readonly struct TextToolResult
    {
        public bool Success { get; init; }
        public string Text { get; init; }
        public string? Error { get; init; }

        internal static TextToolResult Ok(string text) => new() { Success = true, Text = text };
        internal static TextToolResult Fail(string error) => new() { Success = false, Text = "", Error = error };
    }
}
