using System.Collections.Immutable;
using System.Globalization;
using System.Xml.Linq;

namespace ExusiAI.FileViewer.Core;

public sealed partial class WorkbookEdits
{
    private readonly record struct Axis(string Sheet, bool Column, int Index);
    private sealed record Snapshot(ImmutableDictionary<(string, string), Cell> Cells, ImmutableDictionary<Axis, double> Sizes,
        ImmutableDictionary<string, ImmutableHashSet<Region>> Regions);
    private ImmutableDictionary<Axis, double> sizes = ImmutableDictionary<Axis, double>.Empty;
    private readonly Dictionary<Axis, double> initial = new();

    public IEnumerable<(TableCellAddress Start, TableCellAddress End)> Merges(string sheet) =>
        Active(sheet).Select(r => (r.Start, r.End));

    private void ReadSizes(string sheet, XElement root)
    {
        var defaults = root.Element(Ns + "sheetFormatPr");
        if ((double?)defaults?.Attribute("defaultColWidth") is double w && double.IsFinite(w))
            initial[new(sheet, true, 0)] = w;
        if ((double?)defaults?.Attribute("defaultRowHeight") is double h && double.IsFinite(h))
            initial[new(sheet, false, 0)] = h;
        foreach (var c in root.Elements(Ns + "cols").Elements(Ns + "col"))
        {
            if ((double?)c.Attribute("width") is not double width || !double.IsFinite(width)) continue;
            var start = (int)c.Attribute("min")!;
            var end = (int)c.Attribute("max")!;
            if (start < 1 || end > 16384) throw new InvalidDataException("异常列宽范围。");
            for (int i = start; i <= end; i++) initial[new(sheet, true, i)] = width;
        }
        int index = 0;
        foreach (var row in root.Element(Ns + "sheetData")!.Elements(Ns + "row"))
        {
            index = (int?)row.Attribute("r") ?? index + 1;
            if ((double?)row.Attribute("ht") is double height && double.IsFinite(height))
                initial[new(sheet, false, index)] = height;
        }
    }

    public double Dimension(string sheet, bool column, int index)
    {
        var axis = new Axis(sheet, column, index);
        return sizes.TryGetValue(axis, out var size) ? size : initial.GetValueOrDefault(axis,
            initial.GetValueOrDefault(new Axis(sheet, column, 0), column ? 16d : 24d));
    }

    public void Resize(string sheet, bool column, IEnumerable<int> indices, double value)
    {
        if (guards[sheet] != "") throw new InvalidOperationException(guards[sheet]);
        if (!double.IsFinite(value) || value < 1 || value > (column ? 255 : 409))
            throw new InvalidDataException(column ? "列宽范围 1–255 字符" : "行高范围 1–409 磅");
        var next = sizes;
        foreach (var i in indices.Distinct())
        {
            if (i < 1 || i > (column ? 16384 : 1048576)) throw new InvalidDataException("超出表格范围。");
            if (sizes.TryGetValue(new(sheet, column, i), out var existing) && existing == value) continue;
            if (!sizes.ContainsKey(new(sheet, column, i)) && initial.TryGetValue(new(sheet, column, i), out var original) && original == value) continue;
            var key = new Axis(sheet, column, i);
            next = initial.TryGetValue(key, out var old) && old == value ? next.Remove(key) : next.SetItem(key, value);
        }
        if (next == sizes) return;
        Remember();
        sizes = next;
    }

    private void WriteSizes(string sheet, XDocument doc)
    {
        var edits = sizes.Where(p => p.Key.Sheet == sheet).OrderBy(p => p.Key.Index).ToArray();
        if (edits.Length == 0) return;
        var data = doc.Root!.Element(Ns + "sheetData")!;
        if (edits.Any(p => p.Key.Column))
        {
            var cols = doc.Root!.Element(Ns + "cols");
            if (cols == null) data.AddBeforeSelf(cols = new XElement(Ns + "cols"));
            foreach (var p in edits.Where(p => p.Key.Column))
            {
                var i = p.Key.Index;
                var old = cols.Elements(Ns + "col").FirstOrDefault(c => (int)c.Attribute("min")! <= i && (int)c.Attribute("max")! >= i);
                var col = old == null ? new XElement(Ns + "col") : new XElement(old);
                if (old != null)
                {
                    if ((int)old.Attribute("min")! < i)
                    {
                        var left = new XElement(old);
                        left.SetAttributeValue("max", i - 1);
                        old.AddBeforeSelf(left);
                    }
                    if ((int)old.Attribute("max")! > i)
                    {
                        var right = new XElement(old);
                        right.SetAttributeValue("min", i + 1);
                        old.AddAfterSelf(right);
                    }
                    old.ReplaceWith(col);
                }
                else cols.Add(col);
                col.SetAttributeValue("min", i);
                col.SetAttributeValue("max", i);
                col.SetAttributeValue("width", p.Value);
                col.SetAttributeValue("customWidth", 1);
                col.Attribute("bestFit")?.Remove();
            }
            var ordered = cols.Elements(Ns + "col").OrderBy(c => (int)c.Attribute("min")!).ToArray();
            cols.ReplaceNodes(ordered);
        }
        if (!edits.Any(p => !p.Key.Column)) return;
        var rows = new SortedDictionary<int, XElement>();
        int number = 0;
        foreach (var row in data.Elements(Ns + "row"))
        {
            number = (int?)row.Attribute("r") ?? number + 1;
            rows.Add(number, row);
        }
        foreach (var p in edits.Where(p => !p.Key.Column))
        {
            var i = p.Key.Index;
            if (!rows.TryGetValue(i, out var row)) rows[i] = row = new XElement(Ns + "row", new XAttribute("r", i));
            row.SetAttributeValue("ht", p.Value);
            row.SetAttributeValue("customHeight", 1);
        }
        data.Elements(Ns + "row").Remove();
        data.AddFirst(rows.Values);
    }

    public void Fill(string sheet, TableCellAddress start, TableCellAddress end, TableCellAddress target)
    {
        var horizontal = target.Column < start.Column || target.Column > end.Column;
        long first = horizontal ? start.Column : start.Row;
        long last = horizontal ? end.Column : end.Row;
        long to = horizontal ? target.Column : target.Row;
        if (first > last || (to >= first && to <= last)) return;
        var dir = to < first ? -1 : 1;
        var edge = dir < 0 ? first : last;
        var width = horizontal ? end.Row - start.Row + 1 : end.Column - start.Column + 1;
        if (width < 1 || Math.Abs(to - edge) * width > 50000) throw new InvalidDataException("一次最多填充 5 万格。");
        var edits = new List<Cell>();
        for (long k = 0; k < width; k++)
        {
            Cell At(long n) => Get(sheet, (horizontal ? new TableCellAddress(start.Row + k, (int)n) :
                new TableCellAddress(n, start.Column + (int)k)).ToString());
            var a = At(first);
            var b = At(last);
            var series = last == first + 1 && a.Numeric && b.Numeric && a.Locked != "公式" && b.Locked != "公式";
            double x = 0, y = 0;
            if (series && (!double.TryParse(a.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out x) ||
                !double.TryParse(b.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out y) ||
                !double.IsFinite(x) || !double.IsFinite(y))) throw new InvalidDataException("填充数值超出范围。");
            if (series && (a.Locked != "" || b.Locked != "")) throw new InvalidOperationException("不能使用受保护单元格生成序列。");
            for (long i = edge + dir; dir > 0 ? i <= to : i >= to; i += dir)
            {
                var period = last - first + 1;
                var src = At(first + ((i - first) % period + period) % period);
                if (src.Locked == "公式" && CanEditFormula(sheet, src.Address))
                {
                    var destination = At(i);
                    var from = Parse(src.Address);
                    var toCell = Parse(destination.Address);
                    var translated = new Expression(src.Value[1..], null, resolveSheet: ResolveSheet)
                        .Translate(toCell.Row - from.Row, toCell.Column - from.Column);
                    edits.Add(destination with { Value = translated, Numeric = false, Locked = "公式" });
                    continue;
                }
                if (src.Locked != "") throw new InvalidOperationException("无法从受保护单元格填充。");
                var value = src.Value;
                if (series)
                {
                    var next = x + (i - first) * (y - x);
                    if (!double.IsFinite(next)) throw new InvalidDataException("填充数值超出范围。");
                    value = next.ToString("G15", CultureInfo.InvariantCulture);
                }
                edits.Add(At(i) with { Value = value, Numeric = src.Numeric });
            }
        }
        Apply(sheet, edits);
    }
}
