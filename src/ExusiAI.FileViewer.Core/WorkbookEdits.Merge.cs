using System.Collections.Immutable;
using System.Xml.Linq;

namespace ExusiAI.FileViewer.Core;

public sealed partial class WorkbookEdits
{
    private readonly record struct Region(TableCellAddress Start, TableCellAddress End)
    {
        public bool Intersects(Region other) =>
            Start.Row <= other.End.Row && End.Row >= other.Start.Row &&
            Start.Column <= other.End.Column && End.Column >= other.Start.Column;
    }

    private ImmutableDictionary<string, ImmutableHashSet<Region>> regions =
        ImmutableDictionary<string, ImmutableHashSet<Region>>.Empty;

    private ImmutableHashSet<Region> Active(string sheet) =>
        regions.TryGetValue(sheet, out var current) ? current : merged[sheet];

    private void ChangeRegions(string sheet, ImmutableHashSet<Region> next)
    {
        Remember();
        regions = next.SetEquals(merged[sheet]) ? regions.Remove(sheet) : regions.SetItem(sheet, next);
    }

    private void CheckLayout(string sheet)
    {
        if (guards[sheet].Length != 0) throw new InvalidOperationException(guards[sheet]);
    }

    public void Merge(string sheet, TableCellAddress start, TableCellAddress end)
    {
        CheckLayout(sheet);
        if (start.Row < 1 || start.Column < 1 || end.Row > 1048576 || end.Column > 16384 ||
            start.Row > end.Row || start.Column > end.Column || start == end)
            throw new InvalidDataException("请选择至少两个相邻单元格组成的矩形。");
        if ((end.Row - start.Row + 1) * (end.Column - start.Column + 1) > 50000)
            throw new InvalidDataException("一次最多合并 5 万格。");
        var range = new Region(start, end);
        var active = Active(sheet);
        if (active.Any(range.Intersects)) throw new InvalidOperationException("选区与已有合并区域重叠，请先拆分。");
        for (long row = start.Row; row <= end.Row; row++)
        for (int col = start.Column; col <= end.Column; col++)
        {
            var pos = new TableCellAddress(row, col);
            var key = (sheet, pos.ToString());
            var cell = changes.GetValueOrDefault(key) ?? originals.GetValueOrDefault(key);
            if (cell == null) continue;
            if (cell.Locked.Length != 0) throw new InvalidOperationException($"{pos}：{cell.Locked}，无法合并。");
            if (pos != start && cell.Value.Length != 0)
                throw new InvalidOperationException($"{pos} 有内容，请先移动或清空该格。");
        }
        ChangeRegions(sheet, active.Add(range));
    }

    public void Unmerge(string sheet, TableCellAddress position)
    {
        CheckLayout(sheet);
        var active = Active(sheet);
        var point = new Region(position, position);
        var match = active.FirstOrDefault(point.Intersects);
        if (match == default) throw new InvalidOperationException("当前单元格不在合并区域内。");
        ChangeRegions(sheet, active.Remove(match));
    }

    private void WriteMerges(string sheet, XDocument doc)
    {
        var root = doc.Root!;
        var ranges = Active(sheet);
        if (regions.ContainsKey(sheet))
        {
            var group = root.Element(Ns + "mergeCells");
            if (ranges.Count == 0) group?.Remove();
            else
            {
                if (group == null)
                {
                    group = new XElement(Ns + "mergeCells");
                    // CT_Worksheet places mergeCells after customSheetViews and before phoneticPr.
                    var previous = root.Elements().Last(e => e.Name.Namespace == Ns && e.Name.LocalName is
                        "sheetData" or "sheetCalcPr" or "sheetProtection" or "protectedRanges" or "scenarios" or
                        "autoFilter" or "sortState" or "dataConsolidate" or "customSheetViews");
                    previous.AddAfterSelf(group);
                }
                group.SetAttributeValue("count", ranges.Count);
                group.ReplaceNodes(ranges.OrderBy(r => r.Start.Row).ThenBy(r => r.Start.Column)
                    .Select(r => new XElement(Ns + "mergeCell", new XAttribute("ref", $"{r.Start}:{r.End}"))));
            }
        }
        // InsertMissing can also recalculate the used range after a later edit.
        if (ranges.Count == 0 || root.Element(Ns + "dimension")?.Attribute("ref") is not { } dimension) return;
        var ends = dimension.Value.Split(':').Select(Parse).ToArray();
        var first = new TableCellAddress(Math.Min(ends[0].Row, ranges.Min(r => r.Start.Row)),
            Math.Min(ends[0].Column, ranges.Min(r => r.Start.Column)));
        var last = new TableCellAddress(Math.Max(ends[^1].Row, ranges.Max(r => r.End.Row)),
            Math.Max(ends[^1].Column, ranges.Max(r => r.End.Column)));
        dimension.Value = $"{first}:{last}";
    }
}
