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
}
