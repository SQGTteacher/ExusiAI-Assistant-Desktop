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
}
