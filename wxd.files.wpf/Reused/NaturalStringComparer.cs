namespace wxd.files.winforms
{
    /// <summary>
    /// 自然字符串比较器，支持数字排序：把名字拆成「非数字段」与「数字段」交替比较，
    /// 数字段按数值大小比较（如 test_3.3.9.zip &lt; test_3.3.10.zip、file2 &lt; file10），
    /// 非数字段按不区分大小写的字符序比较。与资源管理器（StrCmpLogicalW）的排序习惯一致。
    /// </summary>
    public class NaturalStringComparer : IComparer<string?>
    {
        private readonly SortOrder _sortOrder;

        public NaturalStringComparer(SortOrder sortOrder)
        {
            _sortOrder = sortOrder;
        }

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x == null) return _sortOrder == SortOrder.Descending ? 1 : -1;
            if (y == null) return _sortOrder == SortOrder.Descending ? -1 : 1;

            int result = CompareNatural(x, y);
            return _sortOrder == SortOrder.Descending ? -result : result;
        }

        /// <summary>自然升序比较（不处理排序方向）。</summary>
        private static int CompareNatural(string x, string y)
        {
            int i = 0, j = 0;
            int nx = x.Length, ny = y.Length;
            while (i < nx && j < ny)
            {
                bool dx = IsAsciiDigit(x[i]);
                bool dy = IsAsciiDigit(y[j]);
                if (dx && dy)
                {
                    // 数字段：跳过前导零后先比有效位数，位数相同再逐位比
                    int zi = i; while (i < nx && x[i] == '0') i++;
                    int zj = j; while (j < ny && y[j] == '0') j++;
                    int ei = i; while (ei < nx && IsAsciiDigit(x[ei])) ei++;
                    int ej = j; while (ej < ny && IsAsciiDigit(y[ej])) ej++;
                    int lenX = ei - i, lenY = ej - j;
                    if (lenX != lenY) return lenX < lenY ? -1 : 1;
                    for (int k = 0; k < lenX; k++)
                    {
                        if (x[i + k] != y[j + k]) return x[i + k] < y[j + k] ? -1 : 1;
                    }
                    // 数值相等（如 "1" 与 "01"）：前导零少的排前，保证顺序确定
                    int zerosX = i - zi, zerosY = j - zj;
                    if (zerosX != zerosY) return zerosX < zerosY ? -1 : 1;
                    i = ei; j = ej;
                }
                else if (!dx && !dy)
                {
                    char cx = char.ToUpperInvariant(x[i]);
                    char cy = char.ToUpperInvariant(y[j]);
                    if (cx != cy) return cx < cy ? -1 : 1;
                    i++; j++;
                }
                else
                {
                    // 一侧是数字、另一侧不是：按原始字符序决定，保证全序（数字排在字母与符号之前）
                    return x[i] < y[j] ? -1 : 1;
                }
            }
            if (i < nx) return 1;
            if (j < ny) return -1;
            return 0;
        }

        private static bool IsAsciiDigit(char c) => c >= '0' && c <= '9';
    }
}
