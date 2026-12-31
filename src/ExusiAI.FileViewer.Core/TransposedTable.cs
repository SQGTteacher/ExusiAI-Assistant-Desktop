namespace ExusiAI.FileViewer.Core;

public sealed class TransposedTable
{
    public static string Copy(IReadOnlyDictionary<(long Row, int Column), string> cells)
    {
        var rows = cells.Keys.Select(k => k.Row).Distinct().Order().ToArray();
        var columns = cells.Keys.Select(k => k.Column).Distinct().Order().ToArray();
        if (cells.Count == 0 || (long)rows.Length * columns.Length != cells.Count ||
            rows[^1] - rows[0] != rows.Length - 1 || columns[^1] - columns[0] != columns.Length - 1)
            throw new InvalidOperationException("请选择一个连续的矩形区域。");
        if (cells.Values.Any(v => v.IndexOfAny(['\r', '\n', '\t', '\0']) >= 0))
            throw new InvalidOperationException("无法转置含换行、制表符或空字符的内容。");
        return string.Join("\r\n", columns.Select(c => string.Join("\t", rows.Select(r => cells[(r, c)]))));
    }
}
