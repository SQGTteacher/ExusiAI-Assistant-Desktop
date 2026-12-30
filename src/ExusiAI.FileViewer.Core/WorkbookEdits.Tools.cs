using System.Globalization;

namespace ExusiAI.FileViewer.Core;

public sealed partial class WorkbookEdits
{
    public string SelectionSummary(string sheet, IEnumerable<TableCellAddress> selection)
    {
        int budget = 30000;
        bool Spend(int units) => (budget -= units) >= 0;
        int count = 0, numbers = 0;
        double sum = 0, min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (var pos in selection.Distinct())
        {
            if (++count > 50000) return "选区超过 5 万格，暂停统计";
            var cell = Get(sheet, pos.ToString());
            if (!cell.Numeric && cell.Locked != "公式") continue;
            double n;
            if (cell.Locked == "公式")
            {
                try { n = Evaluate(sheet, cell.Address, Spend); }
                catch (FormulaError e) when (e.Message == "#LIMIT!") { return "公式计算量过大，暂停统计"; }
                catch (FormulaError) { continue; }
                catch (InvalidDataException) { continue; }
            }
            else if (!double.TryParse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out n) ||
                !double.IsFinite(n)) continue;
            numbers++;
            sum += n;
            min = Math.Min(min, n);
            max = Math.Max(max, n);
        }
        if (count < 2) return "";
        var label = $"选中 {count} 格 · 数值 {numbers}";
        if (numbers == 0) return label;
        var totals = double.IsFinite(sum) ? $"合计 {sum:G15} · 平均 {sum / numbers:G15}" : "合计超出范围";
        return $"{label} · {totals} · 最小 {min:G15} · 最大 {max:G15}";
    }

    public static (TableCellAddress Start, TableCellAddress End) ParseSelection(string input)
    {
        var parts = input.Trim().Split(':');
        if (parts.Length > 2) throw new InvalidDataException("请输入单元格或区域，如 B2:D10。");
        var a = Parse(parts[0].Trim().ToUpperInvariant());
        var b = Parse(parts[^1].Trim().ToUpperInvariant());
        var width = Math.Abs(a.Column - b.Column) + 1;
        if (width > 128 || (Math.Abs(a.Row - b.Row) + 1) * width > 5000)
            throw new InvalidDataException("一次最多定位 5000 格、128 列。");
        return (new(Math.Min(a.Row, b.Row), Math.Min(a.Column, b.Column)),
            new(Math.Max(a.Row, b.Row), Math.Max(a.Column, b.Column)));
    }

    public void ClearContents(string sheet, IEnumerable<TableCellAddress> selection)
    {
        var targets = selection.Distinct().Take(50001).ToArray();
        if (targets.Length > 50000) throw new InvalidDataException("一次最多清空 5 万格。");
        Apply(sheet, targets.Select(p => Get(sheet, p.ToString()) with { Value = "", Numeric = false }));
    }

    public void FillSelection(string sheet, IEnumerable<TableCellAddress> selection, bool right)
    {
        var cells = selection.Distinct().Take(50001).ToArray();
        if (cells.Length is < 2 or > 50000) throw new InvalidDataException("请选择 2 至 50000 格。");
        var a = new TableCellAddress(cells.Min(p => p.Row), cells.Min(p => p.Column));
        var b = new TableCellAddress(cells.Max(p => p.Row), cells.Max(p => p.Column));
        if ((b.Row - a.Row + 1) * (b.Column - a.Column + 1) != cells.Length)
            throw new InvalidDataException("请选择连续矩形。");
        if (right ? a.Column == b.Column : a.Row == b.Row)
            throw new InvalidDataException(right ? "向右填充至少需要两列。" : "向下填充至少需要两行。");
        Fill(sheet, a, right ? new(b.Row, a.Column) : new(a.Row, b.Column), b);
    }

    private IEnumerable<Cell> SearchCells(string sheet, string query, bool exact, bool matchCase, bool formulas)
    {
        if (query.Length == 0) throw new InvalidDataException("请输入查找内容。");
        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var entries = sheets[sheet].Select(c => changes.GetValueOrDefault((sheet, c.Address)) ?? c)
            .Concat(changes.Where(p => p.Key.Item1 == sheet && !originals.ContainsKey(p.Key)).Select(p => p.Value));
        foreach (var cell in entries)
        {
            if (!formulas && cell.Locked == "公式") continue;
            if (exact ? cell.Value.Equals(query, comparison) : cell.Value.Contains(query, comparison)) yield return cell;
        }
    }

    public TableCellAddress? FindNext(string sheet, string query, TableCellAddress from, bool previous = false,
        bool exact = false, bool matchCase = false, bool formulas = true)
    {
        static long Index(TableCellAddress p) => (p.Row - 1) * 16384L + p.Column - 1;
        long best = long.MaxValue;
        TableCellAddress? result = null;
        foreach (var cell in SearchCells(sheet, query, exact, matchCase, formulas))
        {
            var at = Parse(cell.Address);
            long distance = previous ? Index(from) - Index(at) : Index(at) - Index(from);
            if (distance <= 0) distance += 1048576L * 16384;
            if (distance >= best) continue;
            result = at;
            best = distance;
        }
        return result;
    }

    public int ReplaceText(string sheet, string query, string replacement, bool exact = false, bool matchCase = false,
        TableCellAddress? only = null)
    {
        System.Xml.XmlConvert.VerifyXmlChars(replacement);
        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var edits = new List<Cell>();
        long length = 0;
        foreach (var match in SearchCells(sheet, query, exact, matchCase, false))
        {
            if (only is { } at && match.Address != at.ToString()) continue;
            var cell = Get(sheet, match.Address);
            if (cell.Numeric || cell.Locked != "") continue;
            long size = cell.Value.Length;
            if (replacement.Length > query.Length)
            {
                int offset = 0;
                while ((offset = cell.Value.IndexOf(query, offset, comparison)) >= 0)
                {
                    size += replacement.Length - query.Length;
                    if (size > 32767) throw new InvalidDataException($"{cell.Address} 替换后超过 32767 字符。");
                    offset += query.Length;
                }
            }
            var next = cell.Value.Replace(query, replacement, comparison);
            if (next == cell.Value) continue;
            length += next.Length;
            if (next.Length > 32767 || edits.Count >= 50000 || length > 8000000)
                throw new InvalidDataException("替换内容超出限制，未进行修改。");
            edits.Add(cell with { Value = next });
        }
        Apply(sheet, edits);
        return edits.Count;
    }

    public (string Sheet, TableCellAddress Start, TableCellAddress End) NavigationTarget(string current, string input)
    {
        int split = input.LastIndexOf('!');
        var name = current;
        if (split >= 0)
        {
            var prefix = input[..split].Trim();
            if (prefix.Length >= 2 && prefix.StartsWith('\'') && prefix.EndsWith('\''))
                prefix = prefix[1..^1].Replace("''", "'");
            name = ResolveSheet(prefix);
        }
        var (a, b) = ParseSelection(input[(split + 1)..]);
        return (name, a, b);
    }
}
