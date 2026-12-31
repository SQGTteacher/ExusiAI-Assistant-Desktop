namespace ExusiAI.FileViewer.Core;

public static class SelectionCsv
{
    public static string Encode(IReadOnlyDictionary<(long Row, int Column), string> cells)
    {
        var rows = cells.Keys.Select(k => k.Row).Distinct().Order().ToArray();
        var cols = cells.Keys.Select(k => k.Column).Distinct().Order().ToArray();
        if (cells.Count == 0 || (long)rows.Length * cols.Length != cells.Count ||
            rows[^1] - rows[0] != rows.Length - 1 || cols[^1] - cols[0] != cols.Length - 1)
            throw new InvalidOperationException("请选择连续矩形。");

        static string Field(string value)
        {
            var trimmed = value.TrimStart();
            if (trimmed.Length > 0 && trimmed[0] is '=' or '+' or '-' or '@' &&
                (!double.TryParse(trimmed, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)))
                value = "'" + value;
            return value.Length == 0 ? "\"\"" : ViewerDocumentExporter.EscapeField(value, ',');
        }
        return string.Join("\r\n", rows.Select(r => string.Join(",", cols.Select(c => Field(cells[(r, c)])))));
    }
}
